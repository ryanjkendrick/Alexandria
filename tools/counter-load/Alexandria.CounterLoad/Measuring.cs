using System.Diagnostics;
using Alexandria.Core.Storage;

namespace Alexandria.CounterLoad;

/// <summary>What happened to one write the tool issued, in ticks of <see cref="Stopwatch"/>.</summary>
public sealed class WriteRecord
{
    public required WriteKind Kind { get; init; }

    /// <summary>When the write was due: the arrival's scheduled time in an open loop, the moment it was issued in a closed one.</summary>
    public required long Scheduled { get; init; }

    /// <summary>When the tool began to issue the write, which is late by however long the tool itself was.</summary>
    public long Issued { get; set; }

    /// <summary>When the write was handed to the allocator; zero if it never was.</summary>
    public long Entered { get; set; }

    /// <summary>Time spent inside the transaction's own <c>Prepare</c>, which is not waiting.</summary>
    public long InPrepare { get; set; }

    /// <summary>When the part under the exclusion began; zero if it never did.</summary>
    public long ExclusionStart { get; set; }

    /// <summary>When the part under the exclusion ended.</summary>
    public long ExclusionEnd { get; set; }

    /// <summary>When the caller got its answer.</summary>
    public long Completed { get; set; }

    public WriteOutcome Outcome { get; set; }

    /// <summary>For a refusal or an error, what it was.</summary>
    public string? Detail { get; set; }

    public bool Reached => ExclusionStart != 0;

    /// <summary>The wait for the counter, measured from the scheduled time, so that a write the tool could not issue on time still counts the delay.</summary>
    public double WaitFromScheduleMs => ToMs(ExclusionStart - Scheduled - InPrepare);

    /// <summary>The wait for the counter, measured from the moment the allocator was handed the transaction.</summary>
    public double WaitFromEntryMs => ToMs(ExclusionStart - Entered - InPrepare);

    /// <summary>
    /// The tick at which the write stopped, whatever became of it: its answer or its error, or, if it has
    /// neither, the tick the run ended at, which is as long as it is known to have waited.
    /// </summary>
    public long StoppedAt(long runEnd) => Completed == 0 || Outcome == WriteOutcome.Pending ? runEnd : Completed;

    /// <summary>
    /// The wait for the counter from the scheduled time of a write whatever became of it, so that a
    /// percentile of waits can only be too low if the run is too short and never because the slowest writes
    /// were left out: a write that reached the exclusion waited until it did; one that failed first waited
    /// until it failed; one never answered waited until the run ended.
    /// </summary>
    public double WaitFromScheduleAt(long runEnd) =>
        Reached ? WaitFromScheduleMs : Math.Max(0, ToMs(StoppedAt(runEnd) - Scheduled - InPrepare));

    /// <summary>As <see cref="WaitFromScheduleAt"/>, from the moment the allocator was handed the transaction (from the schedule if it never was).</summary>
    public double WaitFromEntryAt(long runEnd) =>
        Reached ? WaitFromEntryMs : Entered == 0 ? WaitFromScheduleAt(runEnd) : Math.Max(0, ToMs(StoppedAt(runEnd) - Entered - InPrepare));

    /// <summary>The whole write from its scheduled time to its answer, its error, or the end of the run.</summary>
    public double TotalAt(long runEnd) => Math.Max(0, ToMs(StoppedAt(runEnd) - Scheduled));

    /// <summary>How late the tool began to issue the write: a check on the tool, not on the system measured.</summary>
    public double IssueLatenessMs => ToMs(Issued - Scheduled);

    /// <summary>From the start of the product's procedure to the moment it handed its transaction to the allocator.</summary>
    public double BeforeAllocatorMs => ToMs(Entered - Issued);

    /// <summary>The whole write, from its scheduled time to its answer.</summary>
    public double TotalMs => ToMs(Completed - Scheduled);

    /// <summary>The part under the exclusion, as the transaction ran it.</summary>
    public double UnderExclusionMs => ToMs(ExclusionEnd - ExclusionStart);

    /// <summary>From the end of the part under the exclusion to the answer: saving, the commit and its flush, and for the committer the rest of the batch.</summary>
    public double AfterExclusionMs => ToMs(Completed - ExclusionEnd);

    public static double ToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
}

public enum WriteKind
{
    Small,
    Bulky,

    /// <summary>A write the product refuses, which is undone: it commits nothing.</summary>
    Refused,
}

public enum WriteOutcome
{
    /// <summary>Still running.</summary>
    Pending,
    Committed,

    /// <summary>The product refused it under its rules; a decision, not a failure.</summary>
    Refused,
    Failed,
}

/// <summary>
/// The write being issued on this flow of control, for the measuring allocator to attach what it sees
/// to. The tool's decorator is the only thing that reads it; the product knows nothing of it.
/// </summary>
public static class Probe
{
    private static readonly AsyncLocal<WriteRecord?> Slot = new();

    public static WriteRecord? Current
    {
        get => Slot.Value;
        set => Slot.Value = value;
    }
}

/// <summary>
/// A decorator around the store's allocator that times each transaction as it passes: when it was
/// handed over, how long its own <c>Prepare</c> took, and when its part under the exclusion began and
/// ended. The product has no hook for this and is given none.
/// </summary>
public sealed class MeasuringAllocator(ISequenceAllocator inner) : ISequenceAllocator
{
    public Task<T> Run<T>(ISiteTransaction<T> transaction, CancellationToken cancellationToken)
    {
        var record = Probe.Current;
        if (record is null)
        {
            return inner.Run(transaction, cancellationToken);
        }

        record.Entered = Stopwatch.GetTimestamp();
        return inner.Run(new Measured<T>(transaction, record), cancellationToken);
    }

    private sealed class Measured<T>(ISiteTransaction<T> transaction, WriteRecord record) : ISiteTransaction<T>
    {
        public async Task Prepare(ISiteWriter writer, CancellationToken cancellationToken)
        {
            var begun = Stopwatch.GetTimestamp();
            try
            {
                await transaction.Prepare(writer, cancellationToken);
            }
            finally
            {
                record.InPrepare += Stopwatch.GetTimestamp() - begun;
            }
        }

        public async Task<TransactionEnd<T>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            record.ExclusionStart = Stopwatch.GetTimestamp();
            try
            {
                return await transaction.UnderExclusion(writer, counter, cancellationToken);
            }
            finally
            {
                record.ExclusionEnd = Stopwatch.GetTimestamp();
            }
        }
    }
}

/// <summary>The store as the product sees it, with its allocator measured; everything else passes through.</summary>
public sealed class MeasuredStore(ISiteStore inner) : ISiteStore, IAsyncDisposable
{
    public ISequenceAllocator Transactions { get; } = new MeasuringAllocator(inner.Transactions);

    public Task CreateSchema(CancellationToken cancellationToken) => inner.CreateSchema(cancellationToken);

    public Task<LogTruncation> TruncateLog(CancellationToken cancellationToken) => inner.TruncateLog(cancellationToken);

    public Task<T> Read<T>(Func<ISiteReader, Task<T>> read, CancellationToken cancellationToken) => inner.Read(read, cancellationToken);

    public Task<T> ReadConsistent<T>(Func<ISiteReader, Task<T>> read, CancellationToken cancellationToken) => inner.ReadConsistent(read, cancellationToken);

    public ValueTask DisposeAsync() => inner is IAsyncDisposable disposable ? disposable.DisposeAsync() : ValueTask.CompletedTask;
}
