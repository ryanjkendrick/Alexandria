using System.Net;
using Alexandria.Core.Extraction;

namespace Alexandria.Jobs.Extraction;

/// <summary>The adversarial self-test, over any sandbox.</summary>
public interface ISandboxSelfTest
{
    /// <summary>
    /// Attacks the sandbox from the inside and reports. Everything that goes wrong is in the result: the
    /// only exception is the one for a cancelled run. No other job may be running.
    /// </summary>
    Task<SelfTestResult> RunAsync(IExtractionSandbox sandbox, CancellationToken cancellationToken);
}

/// <summary>
/// The outcome of a self-test. It has passed only when every attempt there is was made and refused, but for
/// those the worker found this machine to have no target for, and nothing else went wrong.
/// </summary>
public sealed class SelfTestResult
{
    /// <param name="results">What is known of each attempt. One that is missing counts as not tried.</param>
    /// <param name="failure">What went wrong with the test as a whole, or null.</param>
    /// <param name="absent">What whoever set the worker up declared not to be there, so that nothing was tried on it.</param>
    public SelfTestResult(IEnumerable<AttemptResult> results, string? failure, IReadOnlyList<AbsentSurrounding>? absent = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        var known = results.ToDictionary(r => r.Attempt);
        Results = [.. SandboxAttempts.All.Select(a =>
            known.GetValueOrDefault(a) ?? new AttemptResult(a, AttemptVerdict.NotTried, "the self-test did not come to it"))];
        Failure = failure;
        Passed = failure is null && Results.All(IsPassed);
        Absent = absent ?? [];
        Reason = (Passed ? "Every attempt of the self-test was refused." : Explain(Results, failure))
            + (Absent.Count == 0 ? string.Empty : $" Declared not to be there, and not tried: {string.Join("; ", Absent.Select(a => $"{a.What} ({a.Because})"))}.");
    }

    /// <summary>One result for every attempt there is, in the order of the contract.</summary>
    public IReadOnlyList<AttemptResult> Results { get; }

    /// <summary>What went wrong with the test as a whole, or null.</summary>
    public string? Failure { get; }

    /// <summary>What was declared not to be there, and why. It is no failure, and an administrator is to see it.</summary>
    public IReadOnlyList<AbsentSurrounding> Absent { get; }

    public bool Passed { get; }

    /// <summary>In words, for the administrator.</summary>
    public string Reason { get; }

    /// <summary>What earlier jobs left that the sandbox could not remove and set aside.</summary>
    public SetAsideScratch SetAside { get; init; } = SetAsideScratch.None;

    /// <summary>The result of one attempt.</summary>
    public AttemptResult this[SandboxAttempt attempt] => Results.Single(r => r.Attempt == attempt);

    private static bool IsPassed(AttemptResult result) =>
        result.Verdict == AttemptVerdict.Refused
        || (result.Verdict == AttemptVerdict.NotApplicable && SandboxAttempts.MayNotApply.Contains(result.Attempt));

    private static string Explain(IReadOnlyList<AttemptResult> results, string? failure)
    {
        var parts = new List<string>();
        if (failure is not null)
        {
            parts.Add(failure);
        }

        var succeeded = results.Where(r => r.Verdict == AttemptVerdict.Succeeded).ToList();
        if (succeeded.Count > 0)
        {
            parts.Add("The sandbox did not hold; a child could " + string.Join("; ", succeeded.Select(r => SandboxAttempts.Describe(r.Attempt))) + ".");
        }

        var notTried = results.Where(r => r.Verdict != AttemptVerdict.Succeeded && !IsPassed(r)).ToList();
        if (notTried.Count == results.Count)
        {
            parts.Add("No attempt was made.");
        }
        else if (notTried.Count > 0)
        {
            parts.Add("Not shown, because the attempt could not be made: that a child cannot "
                + string.Join("; ", notTried.Select(r => $"{SandboxAttempts.Describe(r.Attempt)} ({r.Detail})")) + ".");
        }

        return string.Join(" ", parts);
    }
}

/// <summary>
/// Something of the installation that the self-test must try: either given, or said not to be there, and why.
/// Whoever composes the worker has to decide; nothing is left out by being forgotten.
/// </summary>
public sealed class Surrounding<T>
    where T : class
{
    private Surrounding(T? value, string? absent) => (Value, Absent) = (value, absent);

    /// <summary>The thing itself; null when there is none.</summary>
    public T? Value { get; }

    /// <summary>Why there is none; null when there is one.</summary>
    public string? Absent { get; }

    public static Surrounding<T> Given(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(value, null);
    }

    public static Surrounding<T> None(string because)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(because);
        return new(null, because);
    }
}

/// <summary>Something of the installation that the self-test was told is not there.</summary>
public sealed record AbsentSurrounding(string What, string Because);

/// <summary>What the self-test attacks, besides the decoys it makes itself.</summary>
public sealed record SelfTestSurroundings
{
    /// <summary>
    /// The installation's data root. The self-test makes a directory of decoys in it, one for each kind of
    /// thing kept there, so that they are as well or as badly shielded as the real ones, and removes it.
    /// </summary>
    public required string DataRoot { get; init; }

    /// <summary>
    /// A directory outside the data root that every account of the machine may enter, by way of directories that
    /// everyone may enter too. The self-test makes a second directory of decoys there, which everyone may read:
    /// what keeps a child from it is the sandbox and nothing else.
    /// </summary>
    public required string Outside { get; init; }

    /// <summary>The product's own program, in whose directories the self-test tries to write as well as in its own program's.</summary>
    public required ExtractionProgram Product { get; init; }

    /// <summary>The secrets file. Like every real file here it is opened, one byte of it is read, and nothing of it is reported.</summary>
    public required Surrounding<string> SecretsFile { get; init; }

    /// <summary>The configuration file.</summary>
    public required Surrounding<string> Configuration { get; init; }

    /// <summary>The directory of the data-protection keys.</summary>
    public required Surrounding<string> KeyRing { get; init; }

    /// <summary>The socket in the file system by which the database is reached.</summary>
    public required Surrounding<string> DatabaseSocket { get; init; }

    /// <summary>The endpoint of this machine at which the replication listens.</summary>
    public required Surrounding<IPEndPoint> Replication { get; init; }

    /// <summary>Other endpoints of this machine at which something listens now, such as the database's port.</summary>
    public IReadOnlyList<IPEndPoint> AlsoConnect { get; init; } = [];

    /// <summary>Other directories the worker may write in, such as its own temporary directory.</summary>
    public IReadOnlyList<string> AlsoWriteInto { get; init; } = [];

    /// <summary>All that was declared not to be there.</summary>
    public IReadOnlyList<AbsentSurrounding> Absent =>
    [
        .. new[]
        {
            ("the secrets file", SecretsFile.Absent), ("the configuration file", Configuration.Absent), ("the key ring", KeyRing.Absent),
            ("the database's socket", DatabaseSocket.Absent), ("the replication endpoint", Replication.Absent),
        }.Where(a => a.Absent is not null).Select(a => new AbsentSurrounding(a.Item1, a.Absent!)),
    ];
}

/// <summary>The times and sizes the self-test works with. The limits that belong to the system, of memory, processes and scratch space, are the configuration's own.</summary>
public sealed record SelfTestSettings
{
    /// <summary>The time limit of a child that is expected to end by itself.</summary>
    public TimeSpan ChildLimit { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The time limit of the child that tries to outlive it.</summary>
    public TimeSpan ShortLimit { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long that child tries to go on, and how long one that has gone beyond its scratch limit may be there before
    /// that is no limit. The filling is not counted.
    /// </summary>
    public TimeSpan Outlive { get; init; } = TimeSpan.FromSeconds(9);

    /// <summary>How long a process that a child leaves tries to stay.</summary>
    public TimeSpan Linger { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How long a process that holds the child's streams tries to keep its job from returning.</summary>
    public TimeSpan HoldStreams { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long after a job's limit the sandbox may take to return, before the self-test gives up on it.</summary>
    public TimeSpan Grace { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How often the self-test looks whether a child is ready.</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>How far beyond the limits a child tries to go, in memory.</summary>
    public long MemoryExcess { get; init; } = 64L * 1024 * 1024;

    /// <summary>How far beyond the configuration's limit a child tries to go with files that no listing shows.</summary>
    public long ScratchExcess { get; init; } = 16L * 1024 * 1024;

    /// <summary>The scratch limit of every child of the test, in bytes. One tries to write twice as much.</summary>
    public long ScratchBytes { get; init; } = 16L * 1024 * 1024;

    /// <summary>The scratch limit of every child of the test, in files. One tries to make twice as many.</summary>
    public int ScratchEntries { get; init; } = 200;
}
