using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Alexandria.CounterLoad;

// What a run reports, as a plain model: the same object is printed as text and written as JSON, with
// every parameter of the run in it, so that two runs can be compared.

public sealed class RunReport
{
    public string Tool { get; set; } = "counter-load";

    public string Mode { get; set; } = string.Empty;

    public string Mechanism { get; set; } = string.Empty;

    public string? Label { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset FinishedAt { get; set; }

    public MachineFacts? Machine { get; set; }

    public ServerFacts? Server { get; set; }

    public string? Place { get; set; }

    public string? PlaceKind { get; set; }

    public IReadOnlyDictionary<string, string> Parameters { get; set; } = new Dictionary<string, string>();

    public List<string> Notes { get; } = [];

    public RateResult? Rate { get; set; }

    public MaxResult? Max { get; set; }

    public FaultResult? Fault { get; set; }

    /// <summary>What the check of the change log after the run found: whether the sequences and HLCs the run wrote kept the order T-1 and T-2 demand.</summary>
    public OrderCheckResult? Order { get; set; }

    public VerdictResult? Verdict { get; set; }

    /// <summary>Whether the run failed as a tool: it could not run, or a fault run saw writes not resume.</summary>
    public bool Failed { get; set; }

    public string? FailureReason { get; set; }

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };
}

/// <summary>The latencies of a set of writes, each a summary in milliseconds.</summary>
public sealed class LatencySet
{
    /// <summary>The wait for the counter from the scheduled time, minus the transaction's own preparation: what the target is judged on.</summary>
    public Summary WaitFromSchedule { get; set; } = Summary.Empty;

    /// <summary>The same wait from the moment the allocator was handed the transaction.</summary>
    public Summary WaitFromEntry { get; set; } = Summary.Empty;

    /// <summary>The whole write, from its scheduled time to its answer.</summary>
    public Summary Whole { get; set; } = Summary.Empty;

    /// <summary>The part under the exclusion, as the transaction ran it.</summary>
    public Summary UnderExclusion { get; set; } = Summary.Empty;

    /// <summary>From the end of the part under the exclusion to the answer.</summary>
    public Summary AfterExclusion { get; set; } = Summary.Empty;

    /// <summary>How late the tool began to issue each write: a check on the tool itself, which should be a millisecond or two.</summary>
    public Summary IssueLateness { get; set; } = Summary.Empty;

    /// <summary>From the start of the product's procedure to the hand-over to the allocator.</summary>
    public Summary BeforeAllocator { get; set; } = Summary.Empty;

    /// <summary>
    /// Summarises the writes scheduled in a window, whatever became of each. The wait and the whole write
    /// include the writes that failed (at the time they failed) and those with no answer when the run
    /// ended (at the time the run ended), since those are the slowest and a target about a tail cannot
    /// leave them out; the parts of a write that finished are of the writes that were answered.
    /// </summary>
    public static LatencySet Of(IReadOnlyCollection<WriteRecord> records, long runEnd)
    {
        var finished = records.Where(r => r.Reached && r.Completed != 0 && r.Outcome is WriteOutcome.Committed or WriteOutcome.Refused).ToList();
        return new LatencySet
        {
            WaitFromSchedule = Percentiles.Summarise(records.Select(r => r.WaitFromScheduleAt(runEnd))),
            WaitFromEntry = Percentiles.Summarise(records.Select(r => r.WaitFromEntryAt(runEnd))),
            Whole = Percentiles.Summarise(records.Select(r => r.TotalAt(runEnd))),
            IssueLateness = Percentiles.Summarise(records.Where(r => r.Issued != 0).Select(r => r.IssueLatenessMs)),
            BeforeAllocator = Percentiles.Summarise(finished.Select(r => r.BeforeAllocatorMs)),
            UnderExclusion = Percentiles.Summarise(finished.Select(r => r.UnderExclusionMs)),
            AfterExclusion = Percentiles.Summarise(finished.Select(r => r.AfterExclusionMs)),
        };
    }
}

public sealed class KindResult
{
    public long Commits { get; set; }

    public LatencySet Latency { get; set; } = new();
}

/// <summary>What a window of writes came to: counted by scheduled time for the latencies, by completion time for the rate.</summary>
public sealed class WindowResult
{
    public double WindowSeconds { get; set; }

    /// <summary>Writes scheduled in the window.</summary>
    public long Scheduled { get; set; }

    /// <summary>Commits whose answer came in the window, per second of the window: the rate sustained.</summary>
    public double CommitsPerSecond { get; set; }

    public long Commits { get; set; }

    public long Refused { get; set; }

    public long Failed { get; set; }

    /// <summary>Writes scheduled in the window that had no answer when the run ended. Any makes the target not met.</summary>
    public long Unanswered { get; set; }

    public LatencySet Latency { get; set; } = new();

    /// <summary>The whole write of the writes that failed, from their scheduled time to their error.</summary>
    public Summary FailedAfter { get; set; } = Summary.Empty;

    public SortedDictionary<string, long> Errors { get; set; } = [];

    public SortedDictionary<string, long> Refusals { get; set; } = [];

    public SortedDictionary<string, KindResult> ByKind { get; set; } = [];

    /// <summary>
    /// Measures the writes of a run against the window [<paramref name="from"/>, <paramref name="to"/>)
    /// of <see cref="Stopwatch"/> ticks: latencies of those scheduled in it, the rate of those answered in it.
    /// </summary>
    public static WindowResult Of(IReadOnlyList<WriteRecord> records, long from, long to, long runEnd)
    {
        var scheduled = records.Where(r => r.Scheduled >= from && r.Scheduled < to).ToList();
        var seconds = (to - from) / (double)Stopwatch.Frequency;
        var inWindow = records.Count(r => r.Outcome == WriteOutcome.Committed && r.Completed >= from && r.Completed < to);
        return Summarise(scheduled, inWindow, seconds, runEnd);
    }

    /// <summary>
    /// Measures a group of writes picked by something other than their scheduled time, such as those in
    /// flight during a fault: the rate is their commits over <paramref name="seconds"/>.
    /// </summary>
    public static WindowResult OfGroup(IReadOnlyList<WriteRecord> group, double seconds, long runEnd) =>
        Summarise(group, group.Count(r => r.Outcome == WriteOutcome.Committed), seconds, runEnd);

    private static WindowResult Summarise(IReadOnlyList<WriteRecord> scheduled, int commitsInWindow, double seconds, long runEnd)
    {
        var answered = scheduled.Where(r => r.Outcome != WriteOutcome.Pending).ToList();
        var committed = answered.Where(r => r.Outcome == WriteOutcome.Committed).ToList();
        var result = new WindowResult
        {
            WindowSeconds = seconds,
            Scheduled = scheduled.Count,
            Commits = committed.Count,
            Refused = answered.Count(r => r.Outcome == WriteOutcome.Refused),
            Failed = answered.Count(r => r.Outcome == WriteOutcome.Failed),
            Unanswered = scheduled.Count - answered.Count,
            CommitsPerSecond = seconds > 0 ? commitsInWindow / seconds : 0,
            Latency = LatencySet.Of(scheduled, runEnd),
            FailedAfter = Percentiles.Summarise(answered.Where(r => r.Outcome == WriteOutcome.Failed).Select(r => r.TotalMs)),
        };
        foreach (var group in answered.Where(r => r.Outcome == WriteOutcome.Failed).GroupBy(r => r.Detail ?? "unknown"))
        {
            result.Errors[group.Key] = group.Count();
        }

        foreach (var group in answered.Where(r => r.Outcome == WriteOutcome.Refused).GroupBy(r => r.Detail ?? "unknown"))
        {
            result.Refusals[group.Key] = group.Count();
        }

        foreach (var group in committed.GroupBy(r => r.Kind))
        {
            result.ByKind[group.Key.ToString()] = new KindResult { Commits = group.Count(), Latency = LatencySet.Of(group.ToList(), runEnd) };
        }

        return result;
    }
}

public sealed class RateResult
{
    public double OfferedPerSecond { get; set; }

    public double WarmupSeconds { get; set; }

    public double DurationSeconds { get; set; }

    public WindowResult Window { get; set; } = new();
}

public sealed class MaxLevel
{
    public int Writers { get; set; }

    public WindowResult Window { get; set; } = new();
}

public sealed class MaxResult
{
    public List<MaxLevel> Levels { get; } = [];

    public int BestWriters { get; set; }

    public double BestCommitsPerSecond { get; set; }
}

/// <summary>What a fault run saw.</summary>
public sealed class FaultResult
{
    public string Holder { get; set; } = string.Empty;

    public string HolderDescription { get; set; } = string.Empty;

    public double OfferedPerSecond { get; set; }

    /// <summary>Seconds from the start of the run to the moment the holder was confirmed holding the exclusion.</summary>
    public double HolderHeldAtSeconds { get; set; }

    /// <summary>The server's backend process of the holder, if it could be identified.</summary>
    public int? HolderBackendPid { get; set; }

    /// <summary>Seconds after the holder began holding that the server ended its session; null if it did not within the run.</summary>
    public double? SessionEndedAfterSeconds { get; set; }

    /// <summary>What the holder was told when it next used its connection, which says who ended it.</summary>
    public string? HolderEnd { get; set; }

    /// <summary>Seconds after the holder began holding to the first commit of a write that arrived during the fault; null if none did.</summary>
    public double? FirstCommitAfterSeconds { get; set; }

    /// <summary>How long no write committed: from the last commit before the holder to the first after it. Null if writes did not resume.</summary>
    public double? NoCommitSeconds { get; set; }

    /// <summary>The longest the design allows: the idle-in-transaction timeout and the lock timeout in force, and a second.</summary>
    public double BoundSeconds { get; set; }

    public bool ResumedWithinBound { get; set; }

    public bool Resumed { get; set; }

    /// <summary>The writes in flight while the exclusion was held: scheduled before the first commit after the holder took it, and answered after that. Each one's outcome and how long it took.</summary>
    public WindowResult DuringFault { get; set; } = new();

    public WindowResult BeforeFault { get; set; } = new();

    public WindowResult AfterFault { get; set; } = new();

    public List<string> Observations { get; } = [];
}
