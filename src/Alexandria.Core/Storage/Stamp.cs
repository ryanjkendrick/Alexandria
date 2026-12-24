using Alexandria.Core.Clocks;

namespace Alexandria.Core.Storage;

/// <summary>Why a transaction may not be stamped now.</summary>
public enum StampRefusal
{
    /// <summary>The instance has no incarnation adopted yet (I-9).</summary>
    NotAdopted,

    /// <summary>T-5: the wall clock jumped ahead.</summary>
    ClockJumped,

    /// <summary>T-5: after a reboot, a time beyond the bound awaits corroboration.</summary>
    ClockUncorroborated,

    /// <summary>T-5: the logical counter would overflow.</summary>
    LogicalCounterExhausted,
}

/// <summary>What <see cref="Stamp.Decide"/> decided: a stamp, or why there is none.</summary>
public sealed record StampDecision(Stamp? Stamp, StampRefusal? Refusal);

/// <summary>
/// The one HLC of a transaction and the sequences it takes, decided under the exclusion from the
/// counter as it stands (T-1, T-2, T-3, T-5). Pure: the decision is a function of the counter, the
/// clocks read now and the configuration; <see cref="Complete"/> gives the counter to store. A
/// refused or rolled-back transaction stores nothing, so it takes no sequence and leaves the clock
/// where it was. Every change the transaction logs takes the next sequence with <see cref="Take"/>
/// and is stamped with <see cref="Hlc"/>.
/// </summary>
public sealed class Stamp
{
    private readonly SiteCounter _counter;
    private readonly ClockNow _now;
    private readonly Hlc _hlc;
    private long _next;
    private bool _issued;

    private Stamp(SiteCounter counter, ClockNow now, Hlc hlc, CorroborationSource? corroborated)
    {
        _counter = counter;
        _now = now;
        _next = counter.NextSequence.Value;
        _hlc = hlc;
        Corroborated = corroborated;
        Stream = new OriginStream(counter.Site, hlc.Incarnation);
    }

    /// <summary>
    /// The transaction's HLC, the same on every change, register and field it writes (T-2). Once it
    /// has been handed out, the counter stores it when the transaction commits, whether or not a
    /// change was logged, so that no later transaction can be stamped with it again (T-3).
    /// </summary>
    public Hlc Hlc
    {
        get
        {
            _issued = true;
            return _hlc;
        }
    }

    /// <summary>The counter the stamp was decided from, as it stood under the exclusion.</summary>
    public SiteCounter Counter => _counter;

    /// <summary>The wall clock when the stamp was taken: the <c>CreatedAt</c> of the transaction's changes.</summary>
    public DateTimeOffset WallClock => _now.WallClock;

    /// <summary>The stream the transaction writes.</summary>
    public OriginStream Stream { get; }

    /// <summary>Set when the guard's judgement was a corroboration, whose readings the counter keeps.</summary>
    public CorroborationSource? Corroborated { get; }

    /// <summary>How many sequences the transaction has taken.</summary>
    public int Taken => (int)(_next - _counter.NextSequence.Value);

    /// <summary>The coordinates of the transaction's next change: gap-free, in the order taken (T-1).</summary>
    public Coordinates Take() => new(Stream.Site, Stream.Incarnation, new Sequence(_next++));

    /// <summary>
    /// The coordinates the next change will take, without taking them: for a change whose payload
    /// names its own sequence, as a project's delete record does for its site's own stream (P-6).
    /// </summary>
    public Coordinates Next => new(Stream.Site, Stream.Incarnation, new Sequence(_next));

    /// <summary>
    /// Judges the guard and takes the HLC (T-5, T-3). The site's state other than its clock (a
    /// restore in progress, a fenced incarnation) is the caller's to judge first.
    /// </summary>
    public static StampDecision Decide(
        SiteCounter counter,
        ClockNow now,
        TimeSpan skewBound,
        Func<bool> operatingSystemSynchronised,
        bool hasPeer,
        Func<bool>? peerClockAgrees = null)
    {
        ArgumentNullException.ThrowIfNull(counter);
        ArgumentNullException.ThrowIfNull(now);
        if (counter.Incarnation is not { } incarnation)
        {
            return new StampDecision(null, StampRefusal.NotAdopted);
        }

        var verdict = ClockGuard.Judge(counter.Evidence, now, skewBound, operatingSystemSynchronised, hasPeer, peerClockAgrees);
        switch (verdict.Refusal)
        {
            case ClockRefusal.Jumped:
                return new StampDecision(null, StampRefusal.ClockJumped);
            case ClockRefusal.Uncorroborated:
                return new StampDecision(null, StampRefusal.ClockUncorroborated);
            case ClockRefusal.LogicalCounterExhausted:
                return new StampDecision(null, StampRefusal.LogicalCounterExhausted);
        }

        return HlcClock.Next(counter.LastHlc, now.WallClock, counter.Site, incarnation) is { } hlc
            ? new StampDecision(new Stamp(counter, now, hlc, verdict.Corroborated), null)
            : new StampDecision(null, StampRefusal.LogicalCounterExhausted);
    }

    /// <summary>
    /// The counter to store when the transaction commits: the next sequence after those taken, the
    /// HLC with the monotonic reading beside it, the accepted time and its readings if the judgement
    /// accepted the time a boot begins with, and the running time, which never falls (K-2). A transaction that neither took a
    /// sequence nor handed out its HLC stamped nothing, and leaves the clock and the sequence as they
    /// were.
    /// </summary>
    public SiteCounter Complete(RunningTime runTime)
    {
        var counter = Corroborated is null ? _counter : _counter.Accepted(_now);
        var kept = RunningTime.Greater(counter.RunTime, runTime);
        if (Taken == 0 && !_issued)
        {
            return counter with { RunTime = kept };
        }

        return counter with
        {
            NextSequence = new Sequence(_next),
            ClockAheadOrigin = counter.OriginAfter(_hlc, _now.WallClock),
            LastHlc = _hlc,
            LastStampedHlc = _hlc,
            LastHlcBoot = _now.Monotonic.Boot,
            LastHlcBootClock = _now.Monotonic.SinceBoot,
            RunTime = kept,
        };
    }
}
