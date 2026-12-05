using System.Globalization;
using Xunit.Sdk;

namespace Alexandria.Simulation.Hosting;

/// <summary>
/// Which tests of a run hold databases on a PostgreSQL server, and the judgement of when a test that
/// waits for room should stop waiting (engine.md, "Connections"). A test is admitted at its first
/// database while the run's admitted tests are fewer than its share of the server allows, and leaves
/// when its last database is released.
/// </summary>
/// <remarks>
/// <para>
/// <b>Progress.</b> An admission and a release are the run's progress. A test that waits for room
/// waits while there is progress, up to <see cref="LongestWait"/>. When nothing has been admitted or
/// released for <see cref="NoProgressBound"/> while a test waits, the run can no longer make progress
/// on its own: every test it admitted is stuck, or the server has had no room for it for that long. The
/// run is then judged stalled, once: the waiting test is told why, naming each test that holds
/// databases and for how long, and those tests are named so that their databases can be taken back;
/// and from then on every test of the run that is not yet admitted fails at once with the same reason
/// rather than waiting, so that one stuck test cannot keep the rest of the run waiting for half an hour
/// each.
/// </para>
/// <para>
/// <b>Idle holders.</b> Before that, while a test waits, the provider takes back the databases of a test
/// that has sent nothing to any of them for <see cref="DefaultIdleBound"/> (a test that ended without
/// disposing them, or is stuck outside any statement); that release is progress like any other.
/// </para>
/// </remarks>
public sealed class RunAdmission
{
    /// <summary>How long a run may go without an admission or a release while a test waits before it is judged stalled.</summary>
    public static readonly TimeSpan DefaultNoProgressBound = TimeSpan.FromMinutes(5);

    /// <summary>How long one test waits for room at most, even while the run makes progress.</summary>
    public static readonly TimeSpan DefaultLongestWait = TimeSpan.FromMinutes(30);

    /// <summary>
    /// How long a test may hold databases to which nothing has been sent while another test waits for room,
    /// before they are taken back: a test that ended without disposing them, or is stuck outside any
    /// statement.
    /// </summary>
    public static readonly TimeSpan DefaultIdleBound = TimeSpan.FromMinutes(2);

    private readonly Func<DateTime> _now;
    private readonly Lock _gate = new();
    private readonly Dictionary<object, Holding> _admitted = new(ReferenceEqualityComparer.Instance);
    private DateTime _lastProgress;
    private string? _stalled;

    /// <summary>Admission with the given bounds, read against <paramref name="now"/> (UTC) or the system's clock.</summary>
    public RunAdmission(TimeSpan noProgressBound, TimeSpan longestWait, Func<DateTime>? now = null)
    {
        NoProgressBound = noProgressBound;
        LongestWait = longestWait;
        _now = now ?? (() => DateTime.UtcNow);
        _lastProgress = _now();
    }

    public TimeSpan NoProgressBound { get; }

    public TimeSpan LongestWait { get; }

    /// <summary>How many tests hold databases now.</summary>
    public int Admitted
    {
        get
        {
            lock (_gate)
            {
                return _admitted.Count;
            }
        }
    }

    /// <summary>The tests that hold databases now.</summary>
    public IReadOnlyList<object> Holders()
    {
        lock (_gate)
        {
            return [.. _admitted.Keys];
        }
    }

    /// <summary>Why the run was judged stalled, once it has been; null before.</summary>
    public string? Stalled
    {
        get
        {
            lock (_gate)
            {
                return _stalled;
            }
        }
    }

    /// <summary>
    /// One look by <paramref name="owner"/>, which has waited since <paramref name="waitingSince"/>, at a run
    /// whose share of the server holds <paramref name="capacity"/> tests now. A test that already holds a
    /// database is always admitted again, so that no test waits on another that waits on it.
    /// </summary>
    public AdmissionVerdict TryAdmit(object owner, int capacity, DateTime waitingSince)
    {
        ArgumentNullException.ThrowIfNull(owner);
        lock (_gate)
        {
            var now = _now();
            if (_admitted.TryGetValue(owner, out var held))
            {
                _admitted[owner] = held with { Databases = held.Databases + 1 };
                _lastProgress = now;
                return AdmissionVerdict.Admit;
            }

            if (_stalled is { } reason)
            {
                return AdmissionVerdict.Stall(reason, []);
            }

            if (_admitted.Count < capacity)
            {
                _admitted[owner] = new Holding(1, now);
                _lastProgress = now;
                return AdmissionVerdict.Admit;
            }

            var quietSince = waitingSince > _lastProgress ? waitingSince : _lastProgress;
            if (now - quietSince >= NoProgressBound)
            {
                var holders = _admitted.Keys.ToList();
                _stalled = StalledReason(capacity, now);
                return AdmissionVerdict.Stall(_stalled, holders);
            }

            if (now - waitingSince >= LongestWait)
            {
                return AdmissionVerdict.GiveUp(string.Format(
                    CultureInfo.InvariantCulture,
                    "A test waited {0:0} minutes for room on the PostgreSQL server: the run admits {1} tests at once from its share of the server's "
                    + "connection limit, and though its tests were admitted and released meanwhile, none of that room came to this one.",
                    LongestWait.TotalMinutes,
                    capacity));
            }

            return AdmissionVerdict.Wait;
        }
    }

    /// <summary>One database of <paramref name="owner"/> was released: when it was its last, the test leaves.</summary>
    public void Leave(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        lock (_gate)
        {
            if (_admitted.TryGetValue(owner, out var held))
            {
                if (held.Databases <= 1)
                {
                    _admitted.Remove(owner);
                }
                else
                {
                    _admitted[owner] = held with { Databases = held.Databases - 1 };
                }

                _lastProgress = _now();
            }
        }
    }

    /// <summary>A test's name, as a failure names it.</summary>
    public static string NameOf(object owner) => owner switch
    {
        ITest test => test.TestDisplayName,
        null => "nothing",
        _ => "a database made outside any test",
    };

    private string StalledReason(int capacity, DateTime now)
    {
        var holders = _admitted.Count == 0
            ? "none of its tests holds a database, so the server has had no room for this run: other runs, or other clients, hold its share"
            : $"{_admitted.Count} of its tests hold databases: " + string.Join(
                "; ",
                _admitted.Select(a => string.Create(
                    CultureInfo.InvariantCulture,
                    $"{NameOf(a.Key)} ({a.Value.Databases} database{(a.Value.Databases == 1 ? string.Empty : "s")}, admitted {(now - a.Value.Since).TotalSeconds:0} s ago)")));
        return string.Format(
            CultureInfo.InvariantCulture,
            "No test of this run was admitted to the PostgreSQL server or released a database for {0:0} s while a test waited for room, so the "
            + "run can no longer make progress. It admits {1} tests at once, and {2}. The databases of the tests that hold them are taken back "
            + "(their sessions are ended, so a test stuck in a statement fails), and every test of the run that is not yet admitted fails at "
            + "once from now on instead of waiting.",
            NoProgressBound.TotalSeconds,
            capacity,
            holders);
    }

    private sealed record Holding(int Databases, DateTime Since);
}

/// <summary>What one look at admission decided.</summary>
/// <param name="Kind">Admitted, to wait, stalled, or waited too long.</param>
/// <param name="Reason">Why the test is not admitted, when it fails.</param>
/// <param name="TakeBack">The tests whose databases are to be taken back: those that held them when the run was judged stalled.</param>
public sealed record AdmissionVerdict(AdmissionKind Kind, string? Reason, IReadOnlyList<object> TakeBack)
{
    public static readonly AdmissionVerdict Admit = new(AdmissionKind.Admitted, null, []);

    public static readonly AdmissionVerdict Wait = new(AdmissionKind.Wait, null, []);

    public static AdmissionVerdict Stall(string reason, IReadOnlyList<object> takeBack) => new(AdmissionKind.Stalled, reason, takeBack);

    public static AdmissionVerdict GiveUp(string reason) => new(AdmissionKind.WaitedTooLong, reason, []);
}

/// <summary>The kinds of <see cref="AdmissionVerdict"/>.</summary>
public enum AdmissionKind
{
    Admitted,
    Wait,
    Stalled,
    WaitedTooLong,
}
