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
/// <item><b>Files.</b> A scratch directory of the job's own, made for it under a name that ends with the job's
/// identifier as 32 digits, and holding a copy of the input. The child reads
/// <see cref="ExtractionProgram.Runtime"/>, <see cref="ExtractionProgram.Binaries"/> and that directory,
/// writes in that directory alone, and can open no other path. When <see cref="RunAsync"/> returns, however the
/// job ended, the directory is gone, or was named before as set aside (<see cref="ExtractionJob.SetAside"/>).</item>
/// <item><b>Network.</b> None: loopback, sockets in the file system and named endpoints included.</item>
/// <item><b>Inheritance.</b> Standard output and standard error, standard input closed, the environment
/// block of the contract and nothing of the worker's, no other handle.</item>
/// <item><b>Resources.</b> The limits of the job, and the memory and processes of the configuration. When
/// <see cref="RunAsync"/> returns, whatever ended the job, no process of the job is left, and the return
/// waits for nothing that a process of the job holds open.</item>
/// <item><b>Other jobs.</b> No access of any kind to another job's child or directory, at the same time
/// or afterwards; the worker counts as another job. Each of several fixed identities serves one job at a time,
/// until that job's directory is cleared or named as set aside. Several calls of <see cref="RunAsync"/> may be in progress at once.</item>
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
    /// Finds out whether the sandbox can be built on this machine, and clears what an earlier run of the worker may
    /// have left: it ends every process of a job that is still there, by the same means as at the end of a
    /// job, since the worker may not be allowed to, and removes the directories. A process that cannot be ended makes the
    /// sandbox unavailable. Called before every self-test, when no job is running.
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
    /// How many bytes of room a job may take in its scratch directory, which the system enforces where it can: a
    /// file that was removed and is still open counts, as does all that no listing shows. The limit is for the whole of a
    /// job, whatever number of files holds it. Where the system has no such limit, the launcher ends a child that is
    /// seen to go beyond the lower of this and <see cref="ExtractionLimits.ScratchBytes"/>, by a count that misses
    /// nothing. Where the directory lies in memory, this has to be well below <see cref="MemoryBytes"/>.
    /// </summary>
    public required long ScratchBytes { get; init => field = Positive(value); }

    /// <summary>Whom the jobs run as. The self-test tries each that is fixed, and the parent looks at every child.</summary>
    public required SandboxIdentities Identities { get; init; }

    /// <summary>What the platform adds to a child's environment or changes in it: see <see cref="Extraction.PlatformVariables"/>.</summary>
    public PlatformVariables PlatformVariables { get; init; } = PlatformVariables.None;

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
/// <param name="Bytes">What the files in them hold, as far as the worker may look.</param>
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
