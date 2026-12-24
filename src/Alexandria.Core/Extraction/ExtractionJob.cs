namespace Alexandria.Core.Extraction;

/// <summary>
/// The program that runs as the child. It is chosen by the worker when it is composed, never from
/// anything an uploaded file says.
/// </summary>
/// <param name="FileName">The absolute path of the executable.</param>
/// <param name="LeadingArguments">Arguments that come before the <c>extract</c> verb, such as the program's assembly when the executable is the runtime's host.</param>
/// <param name="Binaries">The directory of the program's own files, which the child may read and not write.</param>
/// <param name="Runtime">The directory of the .NET runtime, which the child may read and not write; null when it lies in <paramref name="Binaries"/>.</param>
public sealed record ExtractionProgram(string FileName, IReadOnlyList<string> LeadingArguments, string Binaries, string? Runtime);

/// <summary>
/// The limits of one job. Each is a bound the parent enforces, not a wish. Memory and processes are not among
/// them: they belong to the sandbox's configuration, so that what was tested is what is used.
/// </summary>
public sealed record ExtractionLimits
{
    /// <summary>
    /// How long the child may run, from the moment it is said to have started (<see cref="ExtractionJob.Started"/>). What
    /// comes before, such as waiting for a slot and copying the input, is not the child's doing and does not count, nor
    /// does the clearing away afterwards.
    /// </summary>
    public required TimeSpan WallClock { get; init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value)); }

    /// <summary>The largest input that is copied in.</summary>
    public required long InputBytes { get; init => field = Positive(value); }

    /// <summary>The largest output that is read; a larger one is no output.</summary>
    public required int OutputBytes { get; init => field = (int)Positive(value); }

    /// <summary>How much is kept of each of standard output and standard error; the rest is thrown away.</summary>
    public required int DiagnosticBytes { get; init => field = (int)Positive(value); }

    /// <summary>
    /// How much the scratch directory may hold, the input included. A child is ended when it is seen to hold
    /// more, and returns no output if it ends by itself with more.
    /// </summary>
    public required long ScratchBytes { get; init => field = Positive(value); }

    /// <summary>How many files and directories the scratch directory may hold.</summary>
    public required int ScratchEntries { get; init => field = (int)Positive(value); }

    private static long Positive(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        return value;
    }
}

/// <summary>A child that has started: what the self-test needs to look for it itself, and to point one job at another.</summary>
/// <param name="ProcessId">The child's process as this machine numbers it, whatever number the child sees.</param>
/// <param name="ScratchDirectory">
/// The job's scratch directory as the worker sees it. Its name ends with the job's identifier as 32 digits in small
/// letters (<see cref="ExtractionJob.Id"/>), and no two jobs have the same. The worker looks for it by that ending when the job
/// is over, and one that is named otherwise closes extraction.
/// </param>
/// <param name="Identity">
/// Whom the child runs as, in the system's own terms and as seen from outside: on Linux the number of the user, on
/// Windows the identifier (SID) of the container or, without one, of the user. The parent looks for itself.
/// </param>
public sealed record StartedChild(int ProcessId, string ScratchDirectory, string Identity);

/// <summary>One job for the sandbox.</summary>
public sealed record ExtractionJob
{
    public ExtractionJob(
        Guid id,
        SandboxConfiguration configuration,
        ExtractionProgram program,
        string extractor,
        string format,
        Stream input,
        ExtractionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(limits);
        Selection = new ExtractorSelection(extractor, format);
        Id = id;
        Configuration = configuration;
        Program = program;
        Input = input;
        Limits = limits;
    }

    /// <summary>Identifies this run and no other; names derived from it are never used twice.</summary>
    public Guid Id { get; }

    /// <summary>
    /// The configuration that was tested. A sandbox whose own is another now does not run the job, and says
    /// so before it reads the input.
    /// </summary>
    public SandboxConfiguration Configuration { get; }

    public ExtractionProgram Program { get; }

    /// <summary>The extractor and the format hint, which reach the child in a file beside the input.</summary>
    public ExtractorSelection Selection { get; }

    /// <summary>The input, read once by the parent and copied into the scratch directory. The caller closes it.</summary>
    public Stream Input { get; }

    public ExtractionLimits Limits { get; }

    /// <summary>
    /// The identity to run under, from zero, where the sandbox has several; null for any that is free. Only
    /// the self-test asks for one, and makes sure that it got it.
    /// </summary>
    public int? Identity { get; init; }

    /// <summary>
    /// Called once, before <see cref="IExtractionSandbox.RunAsync"/> returns, when the child has started and runs
    /// under its final identity, not while a helper still has to change to it. The wall clock starts here. An
    /// implementation must call it for every child, and calls it while the child cannot be gone yet where it can:
    /// whoever runs a job looks whom the process runs as, and afterwards whether it has gone, and counts what it
    /// could not see as a failure.
    /// </summary>
    public Action<StartedChild>? Started { get; init; }

    /// <summary>
    /// Called with what this one job could not remove and set aside, out of every child's reach, before
    /// <see cref="IExtractionSandbox.RunAsync"/> returns or throws and before another job is given the same identity. It
    /// needs an administrator. It is said here and not in the outcome, since a job that is cancelled or broken off has
    /// none and may leave as much.
    /// </summary>
    /// <remarks>
    /// Once for a job is enough. A second call for the same job adds to the first and does not replace it, so it names only
    /// what the first did not. A call that comes after the return is counted as well; one that comes while the self-test
    /// runs is added to what the test finds, and so may count twice until the next test.
    /// </remarks>
    public Action<SetAsideScratch>? SetAside { get; init; }
}

/// <summary>How a job ended.</summary>
public enum ExtractionEnd
{
    /// <summary>The child was not started, or was not confined and was ended before it read anything. See the reason.</summary>
    NotRun = 0,

    /// <summary>The child ended by itself with success, and its output was within the limit.</summary>
    Completed,

    /// <summary>The child ended by itself without success, or left no output that can be read.</summary>
    Failed,

    /// <summary>The parent ended the child at the wall-clock limit.</summary>
    TimedOut,

    /// <summary>The operating system or the collector stopped the child at the memory limit.</summary>
    MemoryExceeded,

    /// <summary>
    /// The scratch directory held more than its limits, or the system stopped the child for going beyond them, such as
    /// with the signal for a file that is too large. None of the output is returned.
    /// </summary>
    ScratchExceeded,

    /// <summary>The input was larger than the limit, and the child was not started.</summary>
    InputTooLarge,

    /// <summary>The child wrote more output than the limit. None of it is returned.</summary>
    OutputTooLarge,

    /// <summary>
    /// The sandbox took too long before the child started or after it had ended, or the parent could not see the
    /// child before it had gone. See the reason. It says nothing of the document, which may be tried again.
    /// </summary>
    GivenUp,
}

/// <summary>
/// What came out of a job. Every byte in it was written by a child that is not trusted: the sizes were
/// limited before anything was read, and nothing has been parsed.
/// </summary>
public sealed record ExtractionOutcome
{
    public required ExtractionEnd End { get; init; }

    /// <summary>For <see cref="ExtractionEnd.NotRun"/> and <see cref="ExtractionEnd.GivenUp"/>, why; the text is the worker's own and never the child's.</summary>
    public string? Reason { get; init; }

    /// <summary>The child's exit code, where it had one. The child chose it, so it explains and proves nothing.</summary>
    public int? ExitCode { get; init; }

    /// <summary>The output file, empty unless the job is <see cref="ExtractionEnd.Completed"/>.</summary>
    public ReadOnlyMemory<byte> Output { get; init; }

    /// <summary>The start of the child's standard output. It may hold fragments of the document: never logged.</summary>
    public ReadOnlyMemory<byte> StandardOutput { get; init; }

    /// <summary>The start of the child's standard error. It may hold fragments of the document: never logged.</summary>
    public ReadOnlyMemory<byte> StandardError { get; init; }

    public static ExtractionOutcome NotRun(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new ExtractionOutcome { End = ExtractionEnd.NotRun, Reason = reason };
    }
}
