using System.Globalization;
using System.Text;

namespace Alexandria.Simulation.Engine;

/// <summary>
/// How one repetition of a race runs on a provider whose writers run concurrently (PostgreSQL): each
/// action on a thread of its own, against one database server, with the server's locks deciding what
/// waits for what (engine.md, "Races on two threads").
/// </summary>
/// <remarks>
/// <para>
/// <b>What is forced.</b> No transaction begins without the scheduler's leave: an action that reaches a
/// transaction's start (the interleaving point) waits there, as under the cooperative scheduler, and the
/// scheduler chooses from the repetition's seed which waiting action goes next. A granted action runs
/// until it next waits at a transaction's start, ends, waits for an instance's lifecycle that the other
/// action holds, or holds the exclusion (the statement that takes the counter has returned). When it holds
/// the exclusion the seed decides again: either the turn is <i>serial</i>, and nothing else is let through
/// until the action's transaction has ended (as SQLite gives it), or the turn is <i>overlapped</i>, and the
/// other action may begin a transaction at once while this one holds the counter.
/// </para>
/// <para>
/// <b>What is left to the database.</b> Everything after the leave. In an overlapped turn the second
/// transaction's start, every statement it sends before the counter, its wait for the counter (a row lock
/// held by the first, which only the first's commit or rollback ends), and what its statements see once it
/// holds the counter (read committed: what the first committed) are the server's. So are all reads outside
/// a transaction, which never wait here, and every statement's timing.
/// </para>
/// <para>
/// <b>What it observes.</b> Every time an action holds the exclusion or begins a consistent read, at which
/// site, in the order it happened. The order of a repetition is which action entered first at the first site
/// both entered, or, where they entered no common site, which was given the first turn.
/// </para>
/// </remarks>
internal sealed class ThreadedRace
{
    private readonly Lock _gate = new();
    private readonly List<RaceEntry> _entries = [];
    private ThreadedParticipant[] _participants = [];
    private TaskCompletionSource _changed = NewSignal();

    private ThreadedRace()
    {
    }

    /// <summary>Runs one repetition. Throws <see cref="RaceStalledException"/> when nothing moves within <paramref name="watchdog"/>.</summary>
    public static async Task<(T1 First, T2 Second, string Schedule, RaceOrder Order)> Run<T1, T2>(
        Func<Task<T1>> first,
        Func<Task<T2>> second,
        ulong seed,
        TimeSpan watchdog,
        Func<IReadOnlyCollection<int>, Task<string?>> describeSessions)
    {
        var race = new ThreadedRace();

        // The turns are drawn as the cooperative scheduler draws them, from the same seed and at the same
        // moments, so that a serial repetition runs the schedule SQLite runs for that seed; whether a turn
        // overlaps is drawn from a stream of its own, so that it moves none of those draws.
        var random = new SeededRandom(seed);
        var coin = new SeededRandom(SeededRandom.Derive(seed, "overlap"));
        var f = new ThreadedParticipant("F", race);
        var s = new ThreadedParticipant("S", race);
        var participants = new[] { f, s };
        race._participants = participants;
        var firstTask = Task.Run(() => f.Run(first));
        var secondTask = Task.Run(() => s.Run(second));

        var turns = new List<string>();
        var since = DateTime.UtcNow;
        ThreadedParticipant? pending = null;
        while (true)
        {
            Task changed;
            ThreadedParticipant? granted = null;
            lock (race._gate)
            {
                changed = race._changed.Task;
                if (participants.All(p => p.State == ParticipantState.Ended))
                {
                    break;
                }

                // A holder of the exclusion waits, holding it, for the scheduler's decision, which is made at
                // once. The next turn is drawn now, as it would be when the holder's transaction ends and it waits
                // again. If it is the other's, and the other waits at a transaction's start, the coin decides
                // whether it begins now, while the holder holds the counter (overlapped), or once the holder's
                // transaction has ended (serial). In an overlapped turn the holder goes on only once the other has
                // sent its first statement, asked for the counter or stopped, so that the two really meet.
                foreach (var holder in participants.Where(p => p.State == ParticipantState.Holding).ToList())
                {
                    var other = participants.Single(p => !ReferenceEquals(p, holder));
                    if (pending is null && granted is null && other.State == ParticipantState.Parked && other.AtTransaction)
                    {
                        var pick = participants[random.Next(2)];
                        if (ReferenceEquals(pick, other) && coin.Next(2) == 0)
                        {
                            holder.State = ParticipantState.HoldingOverlapped;
                            holder.Overlap(other);
                            turns[holder.LastTurn] += "+";
                            granted = other;
                            continue;
                        }

                        pending = pick;
                    }

                    holder.State = ParticipantState.Running;
                    holder.Serial();
                }

                // Both start by waiting at their start; nothing is decided until both are there, and nothing
                // while an action runs towards its next stop.
                if (granted is null && participants.All(p => p.Started) && !participants.Any(p => p.State == ParticipantState.Running))
                {
                    var parked = participants.Where(p => p.State == ParticipantState.Parked).ToList();
                    var settling = participants.Any(p => p.State is ParticipantState.Running or ParticipantState.HoldingOverlapped);
                    if (granted is null && !settling && parked.Count > 0)
                    {
                        var waiting = participants.Where(p => p.State != ParticipantState.Ended).ToList();
                        if (pending is not null)
                        {
                            granted = pending.State == ParticipantState.Parked ? pending : parked[0];
                            pending = null;
                        }
                        else if (waiting.Count == 2 && parked.Count == 2)
                        {
                            granted = waiting[random.Next(2)];
                        }
                        else
                        {
                            // One waits; the other has ended, or waits for a lock of the engine's own that the
                            // waiting one holds.
                            granted = parked[0];
                        }
                    }

                }

                if (granted is not null)
                {
                    granted.State = ParticipantState.Running;
                    granted.LastTurn = turns.Count;
                    turns.Add(granted.Name);
                }
            }

            if (granted is not null)
            {
                race.Record(granted, null, "turn");
                granted.Resume();
                since = DateTime.UtcNow;
                continue;
            }

            using var cancel = new CancellationTokenSource();
            var timeout = Task.Delay(watchdog, cancel.Token);
            var done = await Task.WhenAny(changed, timeout);
            await cancel.CancelAsync();
            if (done == timeout)
            {
                var stalled = new RaceStalledException(await race.Report(participants, turns, DateTime.UtcNow - since, describeSessions));
                foreach (var p in participants)
                {
                    p.Abandon(stalled);
                }

                throw stalled;
            }
        }

        return (await firstTask, await secondTask, string.Join(' ', turns), race.Order(turns));
    }

    /// <summary>Every entry so far: who held the exclusion, or began a consistent read, where, in order.</summary>
    public IReadOnlyList<RaceEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    internal void Changed(ThreadedParticipant participant, ParticipantState state)
    {
        TaskCompletionSource changed;
        lock (_gate)
        {
            participant.State = state;
            if (state == ParticipantState.Parked)
            {
                participant.Started = true;
            }

            Progressed(participant);

            changed = _changed;
            _changed = NewSignal();
        }

        changed.TrySetResult();
    }

    /// <summary>
    /// A holder of the exclusion reports it and waits, holding it, for the scheduler's decision; in an
    /// overlapped turn it then waits, for ten seconds at most, until the other action has made progress.
    /// </summary>
    internal async ValueTask Holding(ThreadedParticipant participant, SiteRef site)
    {
        Record(participant, site, "holds");
        TaskCompletionSource changed;
        Task<bool> decision;
        lock (_gate)
        {
            Progressed(participant);
            if (participant.State != ParticipantState.Running)
            {
                return;
            }

            participant.State = ParticipantState.Holding;
            decision = participant.AwaitDecision();
            changed = _changed;
            _changed = NewSignal();
        }

        changed.TrySetResult();
        if (await decision)
        {
            await participant.OtherMoved();
        }
    }

    /// <summary>An action made progress: the holder of an overlapped turn that waits for it goes on. Under the race's lock.</summary>
    private void Progressed(ThreadedParticipant participant)
    {
        foreach (var p in _participants)
        {
            p.Moved(participant);
        }
    }

    /// <summary>An action sent a statement: progress for an overlapped turn.</summary>
    internal void Sent(ThreadedParticipant participant)
    {
        lock (_gate)
        {
            Progressed(participant);
        }
    }

    /// <summary>A request for the counter at a site where the other action's transaction holds it is a real wait for its lock.</summary>
    internal void Requested(ThreadedParticipant participant, SiteRef site)
    {
        var contended = _participants.Any(p => !ReferenceEquals(p, participant) && p.HoldsAt == site);
        Record(participant, site, contended ? "waits" : "requests");
        lock (_gate)
        {
            Progressed(participant);
        }
    }

    internal void Record(ThreadedParticipant participant, SiteRef? site, string kind)
    {
        lock (_gate)
        {
            _entries.Add(new RaceEntry(participant.Name, site, kind));
        }
    }

    private RaceOrder Order(List<string> turns)
    {
        List<RaceEntry> entries;
        bool contended;
        lock (_gate)
        {
            entries = [.. _entries.Where(e => e.Site is not null && e.Kind is "holds" or "snapshot")];
            contended = _entries.Any(e => e.Kind == "waits");
        }

        var first = new Dictionary<(string Who, SiteRef Site), int>();
        for (var i = 0; i < entries.Count; i++)
        {
            first.TryAdd((entries[i].Who, entries[i].Site!), i);
        }

        var common = entries
            .Select(e => e.Site!)
            .Distinct()
            .Where(site => first.ContainsKey(("F", site)) && first.ContainsKey(("S", site)))
            .Select(site => (Site: site, At: Math.Max(first[("F", site)], first[("S", site)]), FirstIn: first[("F", site)] < first[("S", site)] ? "F" : "S"))
            .OrderBy(c => c.At)
            .ToList();
        var overlapped = turns.Any(t => t.EndsWith('+'));
        return common.Count > 0
            ? new RaceOrder(common[0].FirstIn, common[0].Site, overlapped, contended)
            : new RaceOrder(turns.Count > 0 ? turns[0].TrimEnd('+') : "F", null, overlapped, contended);
    }

    private async Task<string> Report(
        ThreadedParticipant[] participants,
        List<string> turns,
        TimeSpan stalledFor,
        Func<IReadOnlyCollection<int>, Task<string?>> describeSessions)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"The race on two threads made no progress for {stalledFor.TotalSeconds:0.###} s. Schedule so far: ");
        text.Append(turns.Count == 0 ? "(no turn given)" : string.Join(' ', turns)).Append('.');
        var sessions = new List<int>();
        foreach (var p in participants)
        {
            text.AppendLine().Append(p.Describe());
            if (p.InFlight is { Session: { } session })
            {
                sessions.Add(session);
            }
        }

        if (sessions.Count > 0)
        {
            var server = await describeSessions(sessions);
            if (server is not null)
            {
                text.AppendLine().Append("The server says:").AppendLine().Append(server);
            }
        }

        return text.ToString();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>Where an action of a race on two threads stands, for the scheduler.</summary>
internal enum ParticipantState
{
    /// <summary>Waiting at its start or at a transaction's start for a turn.</summary>
    Parked,

    /// <summary>Given a turn, or running without one outside any transaction.</summary>
    Running,

    /// <summary>Its transaction holds the exclusion; the scheduler has not yet decided whether the turn overlaps.</summary>
    Holding,

    /// <summary>Its transaction holds the exclusion and the other action may begin a transaction meanwhile.</summary>
    HoldingOverlapped,

    /// <summary>Waiting for a lock of the engine's own (an instance's lifecycle) that the other action may hold.</summary>
    Blocked,

    Ended,
}

/// <summary>One thing an action did that the order of a race is read from.</summary>
internal sealed record RaceEntry(string Who, SiteRef? Site, string Kind);

/// <summary>
/// The order one repetition ran in: which action (F or S) entered first at <see cref="Site"/>, the first site
/// both entered (held the exclusion, or began a consistent read, there); with no such site, which action was
/// given the first turn. <see cref="Overlapped"/> says whether any turn let the other begin while it held the
/// counter, and <see cref="Contended"/> whether an action then asked for the counter at a site where the other
/// held it, and so waited for its lock in the database.
/// </summary>
public sealed record RaceOrder(string FirstIn, SiteRef? Site, bool Overlapped, bool Contended);

/// <summary>One of the two actions of a race on two threads.</summary>
internal sealed class ThreadedParticipant(string name, ThreadedRace race)
{
    private static readonly AsyncLocal<ThreadedParticipant?> s_current = new();

    private readonly ThreadedRace _race = race;

    private TaskCompletionSource _resume = NewSignal();
    private int _yielding;
    private volatile string? _blockedOn;
    private volatile InFlightStatement? _inFlight;
    private volatile SiteRef? _holdsAt;
    private volatile bool _atTransaction;
    private TaskCompletionSource<bool>? _decision;
    private TaskCompletionSource? _otherMoved;
    private ThreadedParticipant? _waitsFor;

    public static ThreadedParticipant? Current => s_current.Value;

    public string Name { get; } = name;

    /// <summary>Under the race's lock.</summary>
    public ParticipantState State { get; set; } = ParticipantState.Running;

    /// <summary>Whether it has reached its start, under the race's lock.</summary>
    public bool Started { get; set; }

    /// <summary>The index of its latest turn in the schedule, under the race's lock.</summary>
    public int LastTurn { get; set; }

    /// <summary>Whether it waits at a transaction's start, rather than at its own start.</summary>
    public bool AtTransaction => _atTransaction;

    public InFlightStatement? InFlight => _inFlight;

    public async Task<T> Run<T>(Func<Task<T>> action)
    {
        s_current.Value = this;
        try
        {
            await Park();
            return await action();
        }
        finally
        {
            _holdsAt = null;
            _race.Changed(this, ParticipantState.Ended);
        }
    }

    public async ValueTask Yield()
    {
        if (Interlocked.Exchange(ref _yielding, 1) == 1)
        {
            throw new InvalidOperationException(
                $"Parallel work inside a race action: action {Name} yielded again while already waiting for its turn. One "
                + "action yields from one piece of work at a time.");
        }

        try
        {
            _holdsAt = null;
            _atTransaction = true;
            await Park();
        }
        finally
        {
            Volatile.Write(ref _yielding, 0);
        }
    }

    public void Resume() => _resume.TrySetResult();

    public void Sending(SiteRef site, string statement, int? session)
    {
        _inFlight = new InFlightStatement(site, statement, session, DateTime.UtcNow);
        _race.Sent(this);
    }

    public void Sent() => _inFlight = null;

    /// <summary>Where its transaction holds the counter now, if it does.</summary>
    public SiteRef? HoldsAt => _holdsAt;

    public void Requests(SiteRef site) => _race.Requested(this, site);

    /// <summary>Its transaction at <paramref name="site"/> has ended, and with it any hold of the counter there.</summary>
    public void Released(SiteRef site)
    {
        if (_holdsAt == site)
        {
            _holdsAt = null;
        }
    }

    public ValueTask Holds(SiteRef site)
    {
        _holdsAt = site;
        return _race.Holding(this, site);
    }

    /// <summary>The scheduler's decision on the turn in which it holds the exclusion: true for overlapped. Under the race's lock.</summary>
    public Task<bool> AwaitDecision()
    {
        _decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _decision.Task;
    }

    /// <summary>The turn is serial. Under the race's lock.</summary>
    public void Serial() => _decision?.TrySetResult(false);

    /// <summary>The turn overlaps the next transaction of <paramref name="other"/>. Under the race's lock.</summary>
    public void Overlap(ThreadedParticipant other)
    {
        _waitsFor = other;
        _otherMoved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _decision?.TrySetResult(true);
    }

    /// <summary><paramref name="participant"/> made progress. Under the race's lock.</summary>
    public void Moved(ThreadedParticipant participant)
    {
        if (ReferenceEquals(_waitsFor, participant))
        {
            _waitsFor = null;
            _otherMoved?.TrySetResult();
        }
    }

    /// <summary>Completes when the other action of the overlapped turn has made progress, or after ten seconds.</summary>
    public async Task OtherMoved()
    {
        if (_otherMoved is { } moved)
        {
            await Task.WhenAny(moved.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        }
    }

    public void Snapshot(SiteRef site) => _race.Record(this, site, "snapshot");

    /// <summary>Marks the action as waiting for a lock of the engine's own until the returned value is disposed.</summary>
    public IDisposable Blocking(string what)
    {
        _blockedOn = what;
        _race.Changed(this, ParticipantState.Blocked);
        return new Unblock(this);
    }

    public string Describe()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Action {Name}: ");
        text.Append(State switch
        {
            ParticipantState.Parked => "waiting for its turn, at its start or at a transaction's start",
            ParticipantState.Running => "running its turn",
            ParticipantState.Holding or ParticipantState.HoldingOverlapped => "holding the exclusion",
            ParticipantState.Blocked => $"waiting for {_blockedOn}",
            ParticipantState.Ended => "ended",
            _ => State.ToString(),
        });
        if (_holdsAt is { } holds && State != ParticipantState.Ended)
        {
            text.Append(CultureInfo.InvariantCulture, $"; its transaction at {holds} holds the counter");
        }

        if (_inFlight is { } statement)
        {
            text.Append(CultureInfo.InvariantCulture, $"; waiting {(DateTime.UtcNow - statement.Since).TotalSeconds:0.###} s for a statement at {statement.Site}");
            if (statement.Session is { } session)
            {
                text.Append(CultureInfo.InvariantCulture, $" (server session {session})");
            }

            text.Append(": ").Append(OneLine(statement.Text));
        }

        return text.ToString();
    }

    private async Task Park()
    {
        var resume = NewSignal();
        _resume = resume;
        _race.Changed(this, ParticipantState.Parked);
        await resume.Task;
    }

    /// <summary>Fails the wait of an action that waits for its turn, so that a stalled race leaves no action behind it.</summary>
    public void Abandon(Exception reason) => _resume.TrySetException(reason);

    private static string OneLine(string text)
    {
        var line = string.Join(' ', text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return line.Length <= 300 ? line : line[..300] + "...";
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Unblock(ThreadedParticipant participant) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                participant._blockedOn = null;
                participant._race.Changed(participant, ParticipantState.Running);
            }
        }
    }
}

/// <summary>A statement an action has sent and that has not returned.</summary>
internal sealed record InFlightStatement(SiteRef Site, string Text, int? Session, DateTime Since);
