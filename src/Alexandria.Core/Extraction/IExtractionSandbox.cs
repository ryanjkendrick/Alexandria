using System.Security.Cryptography;
using System.Text;

namespace Alexandria.Core.Extraction;

/// <summary>
/// The operating-system sandbox of ADR-0015: the only way an extraction child is started. The worker
/// asks for a job and gets back a bounded output and an outcome; how the child is confined is the
/// implementation's business and appears nowhere in this interface.
/// </summary>
/// <remarks>
/// What an implementation must provide for every job, clause by clause of the contract:
/// <list type="bullet">
/// <item><b>Files.</b> A scratch directory of the job's own, holding a copy of the input. The child reads
/// <see cref="ExtractionProgram.Runtime"/>, <see cref="ExtractionProgram.Binaries"/> and that directory,
/// writes in that directory alone, and can open no other path. The directory is gone when
/// <see cref="RunAsync"/> returns, however the job ended.</item>
/// <item><b>Network.</b> None: loopback, sockets in the file system and named endpoints included.</item>
/// <item><b>Inheritance.</b> Standard output and standard error, standard input closed, the environment
/// block of the contract and nothing of the worker's, no other handle.</item>
/// <item><b>Resources.</b> The limits of the job, and the memory and processes of the configuration. When
/// <see cref="RunAsync"/> returns, whatever ended the job, no process of the job is left, and the return
/// waits for nothing that a process of the job holds open.</item>
/// <item><b>Other jobs.</b> No access of any kind to another job's child or directory, at the same time
/// or afterwards; the worker counts as another job. Several calls of <see cref="RunAsync"/> may be in
/// progress at once.</item>
/// <item><b>Refusal.</b> A job that cannot be confined, or that carries another configuration than the one
/// in effect, is not run: the outcome is <see cref="ExtractionEnd.NotRun"/> with a reason. There is no other
/// mode, and no setting for one.</item>
/// </list>
/// Nothing calls <see cref="RunAsync"/> for an uploaded file but the gate that has seen the adversarial
/// self-test pass.
/// </remarks>
public interface IExtractionSandbox
{
    /// <summary>The configuration in effect. When it changes, the self-test runs again.</summary>
    SandboxConfiguration Configuration { get; }

    /// <summary>
    /// Finds out whether the sandbox can be built on this machine, and clears what a crash may have left
    /// of earlier jobs. Called before every self-test, when no job is running.
    /// </summary>
    Task<SandboxReadiness> PrepareAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Runs one job to its end. Cancelling ends the child, clears the job away as at any other end, and
    /// throws <see cref="OperationCanceledException"/>.
    /// </summary>
    Task<ExtractionOutcome> RunAsync(ExtractionJob job, CancellationToken cancellationToken);
}

/// <summary>
/// What was tested when the self-test passed. Two equal values mean that nothing changed. Each part is a
/// fact the sandbox finds out anew when it is asked, not a note of what somebody meant to set.
/// </summary>
/// <remarks>
/// The limits here are those that belong to the way the sandbox is set up and are the same for every job. The
/// others come with each job (<see cref="ExtractionLimits"/>).
/// </remarks>
public sealed record SandboxConfiguration
{
    /// <summary>What confines the child, and the program or call that starts it with its version, such as <c>unshare 2.39</c>.</summary>
    public required string Launcher { get; init => field = Named(value); }

    /// <summary>
    /// A digest of all the settings by which the child is confined: the text of the unit, the arguments of the
    /// launcher, the profile and its grants. Made with <see cref="DigestOf"/>, of what is in effect.
    /// </summary>
    public required string SettingsDigest
    {
        get;
        init => field = value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower)
            ? value
            : throw new ArgumentException("A digest is 64 lower-case hexadecimal digits.", nameof(value));
    }

    /// <summary>The version of the operating system, down to the build of its kernel.</summary>
    public required string SystemVersion { get; init => field = Named(value); }

    /// <summary>The memory of a job, which the operating system enforces.</summary>
    public required long MemoryBytes { get; init => field = Positive(value); }

    /// <summary>
    /// How many processes a job may have at once, the child included, which the operating system enforces. Linux
    /// counts tasks, so every thread is one, and the runtime alone has a dozen or more.
    /// </summary>
    public required int Processes { get; init => field = (int)Positive(value); }

    /// <summary>
    /// How many fixed identities the jobs take turns with, such as slot accounts; one where every job gets an
    /// identity of its own. The self-test tries each.
    /// </summary>
    public required int Identities { get; init => field = (int)Positive(value); }

    /// <summary>How much may be set aside before extraction stops: see <see cref="SetAsideScratch"/>.</summary>
    public required SetAsideScratch MostSetAside { get; init; }

    /// <summary>
    /// The limit of the child's garbage-collected heap: three quarters of <see cref="MemoryBytes"/>, so that
    /// the collector fails cleanly before the operating system ends the child.
    /// </summary>
    public long ManagedHeapBytes => Math.Max(1, MemoryBytes / 4 * 3);

    /// <summary>The digest of settings, in the form <see cref="SettingsDigest"/> takes.</summary>
    public static string DigestOf(string settings) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(settings)));

    private static string Named(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return value;
    }

    private static long Positive(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        return value;
    }
}

/// <summary>
/// Scratch directories that could not be removed and were set aside, out of every child's reach. They need an
/// administrator. A few do not keep extraction off; more than the configuration allows do.
/// </summary>
/// <param name="Directories">How many there are.</param>
/// <param name="Bytes">What the files in them hold, as far as it can be measured: a file whose name cannot be spelled counts for nothing here.</param>
public sealed record SetAsideScratch(int Directories, long Bytes)
{
    public static SetAsideScratch None { get; } = new(0, 0);

    public bool IsMoreThan(SetAsideScratch most)
    {
        ArgumentNullException.ThrowIfNull(most);
        return Directories > most.Directories || Bytes > most.Bytes;
    }

    public SetAsideScratch And(SetAsideScratch other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(Directories + other.Directories, Bytes + other.Bytes);
    }
}

/// <summary>Whether the sandbox can be built here, and what was found on the way.</summary>
public sealed record SandboxReadiness
{
    private SandboxReadiness(string? reason) => Reason = reason;

    /// <summary>The sandbox can be built.</summary>
    public static SandboxReadiness Ready { get; } = new((string?)null);

    /// <summary>Why the sandbox cannot be built; null when it can.</summary>
    public string? Reason { get; }

    public bool IsReady => Reason is null;

    /// <summary>What earlier jobs left that could not be removed, all of it that is there now.</summary>
    public SetAsideScratch SetAside { get; init; } = SetAsideScratch.None;

    /// <summary>The sandbox cannot be built, for this reason, which is shown to the administrator.</summary>
    public static SandboxReadiness Unavailable(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new SandboxReadiness(reason);
    }
}
