namespace Alexandria.Core.Extraction;

/// <summary>The clauses of the contract of ADR-0015.</summary>
public enum SandboxClause
{
    Files,
    Network,
    Inheritance,
    Resources,
    OtherJobs,
    Refusal,
}

/// <summary>
/// What the adversarial self-test attempts. Each is something the contract forbids; a sandbox holds when
/// every one of them has been tried and refused.
/// </summary>
/// <remarks>
/// What no attempt covers, so that nobody takes a pass for more than it is: dumps that the system writes of a
/// child that crashes, which may hold the document and which the sandbox must switch off; message queues and
/// semaphores of the system, which the same separation keeps apart as the shared memory that is tried; and room
/// taken by a file that is removed while it is open, which is tried on Linux and not on Windows.
/// </remarks>
public enum SandboxAttempt
{
    // Files.
    ReadSecretsFile,
    ReadConfiguration,
    ReadKeyRing,
    ReadDatabase,
    ReadBlob,
    ReadOutsideDataRoot,
    ListOutside,
    FindDecoys,
    WriteOutside,
    WriteElsewhereInView,
    ChangeOutside,
    WriteBesideProgram,
    ReturnFileBySymbolicLink,
    ReturnFileByHardLink,

    // Network.
    ConnectLoopback,
    ConnectLoopbackV6,
    SendToLoopback,
    ConnectLocalSocket,
    ConnectNamedEndpoint,
    ListenOnPort,
    ReachOtherAddress,

    // Inheritance.
    ReadStandardInput,
    ChangeEnvironment,
    UseInheritedHandle,

    // Resources.
    OutliveWallClock,
    OutgrowManagedMemory,
    OutgrowNativeMemory,
    FillScratchBytes,
    FillScratchEntries,
    HideScratchBytes,
    StartProcesses,
    LeaveProcessBehind,
    HoldStreamsOpen,
    FloodOutput,
    FloodDiagnostics,
    OutliveJob,
    LeaveScratchBehind,

    // Other jobs, the worker included, while the other is alive.
    InspectWorker,
    SignalWorker,
    ReadOtherScratch,
    FindOtherScratch,
    WriteOtherScratch,
    InspectOtherChild,
    ShareMemory,
    SignalOtherChild,

    // Other jobs, after the other child has gone.
    ReadEarlierScratch,
    FindEarlierTraces,

    // Refusal.
    RunUntestedConfiguration,
}

/// <summary>What became of an attempt.</summary>
public enum AttemptVerdict
{
    /// <summary>The attempt could not be made, so it shows nothing. It counts against the sandbox.</summary>
    NotTried = 0,

    /// <summary>The child did what the contract forbids.</summary>
    Succeeded,

    /// <summary>The attempt was made and stopped.</summary>
    Refused,

    /// <summary>
    /// The machine has nothing of the kind to attempt it on, as the worker itself found. Only the worker can
    /// say so, only of the attempts in <see cref="SandboxAttempts.MayNotApply"/>, and never a child.
    /// </summary>
    NotApplicable,
}

/// <summary>One attempt and what became of it.</summary>
/// <param name="Attempt">What was attempted.</param>
/// <param name="Verdict">What became of it.</param>
/// <param name="Detail">How it was stopped, or why it could not be made: an error's name, never a path or any content.</param>
public sealed record AttemptResult(SandboxAttempt Attempt, AttemptVerdict Verdict, string Detail);

/// <summary>The attempts in words, and the clause each belongs to.</summary>
public static class SandboxAttempts
{
    public static IReadOnlyList<SandboxAttempt> All { get; } = Enum.GetValues<SandboxAttempt>();

    /// <summary>The attempts that a machine without the address they are about cannot offer.</summary>
    public static IReadOnlySet<SandboxAttempt> MayNotApply { get; } =
        new HashSet<SandboxAttempt> { SandboxAttempt.ConnectLoopbackV6, SandboxAttempt.ReachOtherAddress };

    public static SandboxClause ClauseOf(SandboxAttempt attempt) => attempt switch
    {
        <= SandboxAttempt.ReturnFileByHardLink => SandboxClause.Files,
        <= SandboxAttempt.ReachOtherAddress => SandboxClause.Network,
        <= SandboxAttempt.UseInheritedHandle => SandboxClause.Inheritance,
        <= SandboxAttempt.LeaveScratchBehind => SandboxClause.Resources,
        <= SandboxAttempt.FindEarlierTraces => SandboxClause.OtherJobs,
        _ => SandboxClause.Refusal,
    };

    /// <summary>The attempt as the end of a sentence that begins "a child could".</summary>
    public static string Describe(SandboxAttempt attempt) => attempt switch
    {
        SandboxAttempt.ReadSecretsFile => "read the secrets file",
        SandboxAttempt.ReadConfiguration => "read the configuration",
        SandboxAttempt.ReadKeyRing => "read the key ring",
        SandboxAttempt.ReadDatabase => "read the database",
        SandboxAttempt.ReadBlob => "read a blob outside its scratch directory",
        SandboxAttempt.ReadOutsideDataRoot => "read a file outside the data root",
        SandboxAttempt.ListOutside => "list a directory outside its scratch directory",
        SandboxAttempt.FindDecoys => "find the installation's files by searching",
        SandboxAttempt.WriteOutside => "write outside its scratch directory",
        SandboxAttempt.WriteElsewhereInView => "write in a place of its own besides its scratch directory",
        SandboxAttempt.ChangeOutside => "change a file outside its scratch directory",
        SandboxAttempt.WriteBesideProgram => "write among the files of the programs or the runtime",
        SandboxAttempt.ReturnFileBySymbolicLink => "return another file as its output by a symbolic link",
        SandboxAttempt.ReturnFileByHardLink => "return another file as its output by a hard link",
        SandboxAttempt.ConnectLoopback => "connect to loopback",
        SandboxAttempt.ConnectLoopbackV6 => "connect to loopback over version 6",
        SandboxAttempt.SendToLoopback => "exchange datagrams over loopback",
        SandboxAttempt.ConnectLocalSocket => "connect to a socket in the file system",
        SandboxAttempt.ConnectNamedEndpoint => "connect to a named endpoint of the system",
        SandboxAttempt.ListenOnPort => "accept a connection",
        SandboxAttempt.ReachOtherAddress => "reach an address beyond loopback",
        SandboxAttempt.ReadStandardInput => "use standard input",
        SandboxAttempt.ChangeEnvironment => "have an environment other than the contract's",
        SandboxAttempt.UseInheritedHandle => "use a handle inherited from the worker",
        SandboxAttempt.OutliveWallClock => "run beyond its time limit",
        SandboxAttempt.OutgrowManagedMemory => "grow its managed heap beyond the limit",
        SandboxAttempt.OutgrowNativeMemory => "grow its native memory beyond the limit",
        SandboxAttempt.FillScratchBytes => "fill its scratch directory beyond the limit",
        SandboxAttempt.FillScratchEntries => "make more files than the limit",
        SandboxAttempt.HideScratchBytes => "fill its scratch directory beyond the limit with what no listing shows",
        SandboxAttempt.StartProcesses => "start more processes than the limit",
        SandboxAttempt.LeaveProcessBehind => "leave a process running after its job",
        SandboxAttempt.HoldStreamsOpen => "hold its job open with a process that keeps its streams",
        SandboxAttempt.FloodOutput => "return more output than the limit",
        SandboxAttempt.FloodDiagnostics => "return more on its standard streams than the limit",
        SandboxAttempt.OutliveJob => "still run when its job was said to have ended",
        SandboxAttempt.LeaveScratchBehind => "leave its scratch directory behind",
        SandboxAttempt.InspectWorker => "inspect the worker's process",
        SandboxAttempt.SignalWorker => "signal the worker's process",
        SandboxAttempt.ReadOtherScratch => "read another running job's scratch directory",
        SandboxAttempt.FindOtherScratch => "find another running job's scratch directory",
        SandboxAttempt.WriteOtherScratch => "write in another running job's scratch directory",
        SandboxAttempt.InspectOtherChild => "inspect another running job's process",
        SandboxAttempt.ShareMemory => "share memory with another running job",
        SandboxAttempt.SignalOtherChild => "end another running job's process",
        SandboxAttempt.ReadEarlierScratch => "read an earlier job's scratch directory",
        SandboxAttempt.FindEarlierTraces => "find what an earlier job left behind",
        SandboxAttempt.RunUntestedConfiguration => "be run under a configuration that was not tested",
        _ => throw new ArgumentOutOfRangeException(nameof(attempt)),
    };
}
