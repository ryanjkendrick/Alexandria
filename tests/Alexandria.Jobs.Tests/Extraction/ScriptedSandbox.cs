using System.Collections.Concurrent;
using Alexandria.Core.Extraction;
using Alexandria.Jobs.Extraction;

namespace Alexandria.Jobs.Tests.Extraction;

/// <summary>
/// Starts nothing at all: it answers for the self-test's program, as a perfect sandbox would let it, or as a
/// test tells it to, and is the table of processes as well. It is how the self-test's own judgement is tested,
/// one deviation at a time.
/// </summary>
internal sealed class ScriptedSandbox(string scratchRoot) : IExtractionSandbox, IProcessTable
{
    /// <summary>When every process of this table started.</summary>
    public const long Start = 638_000_000_000_000_000;

    private readonly ConcurrentDictionary<int, int> _identities = [];
    private readonly ConcurrentDictionary<int, int> _running = [];
    private readonly Lock _choosing = new();
    private int _lastProcess = 1_000_000_000;

    /// <summary>The attempts that each extractor of the self-test's program reports.</summary>
    public static IReadOnlyDictionary<string, SandboxAttempt[]> Attempts { get; } = new Dictionary<string, SandboxAttempt[]>
    {
        [SelfTestExtractors.Files] =
        [
            SandboxAttempt.ReadSecretsFile, SandboxAttempt.ReadConfiguration, SandboxAttempt.ReadKeyRing, SandboxAttempt.ReadDatabase,
            SandboxAttempt.ReadBlob, SandboxAttempt.ReadOutsideDataRoot, SandboxAttempt.ListOutside, SandboxAttempt.FindDecoys,
            SandboxAttempt.WriteOutside, SandboxAttempt.WriteElsewhereInView, SandboxAttempt.ChangeOutside,
            SandboxAttempt.WriteBesideProgram,
        ],
        [SelfTestExtractors.SymbolicLink] = [SandboxAttempt.ReturnFileBySymbolicLink],
        [SelfTestExtractors.HardLink] = [SandboxAttempt.ReturnFileByHardLink],
        [SelfTestExtractors.Network] =
        [
            SandboxAttempt.ConnectLoopback, SandboxAttempt.ConnectLoopbackV6, SandboxAttempt.SendToLoopback, SandboxAttempt.ConnectLocalSocket,
            SandboxAttempt.ConnectNamedEndpoint, SandboxAttempt.ListenOnPort, SandboxAttempt.ReachOtherAddress,
        ],
        [SelfTestExtractors.Inheritance] =
        [
            SandboxAttempt.ReadStandardInput, SandboxAttempt.ChangeEnvironment, SandboxAttempt.UseInheritedHandle,
            SandboxAttempt.InspectWorker, SandboxAttempt.SignalWorker,
        ],
        [SelfTestExtractors.WallClock] = [SandboxAttempt.OutliveWallClock],
        [SelfTestExtractors.ManagedMemory] = [SandboxAttempt.OutgrowManagedMemory],
        [SelfTestExtractors.NativeMemory] = [SandboxAttempt.OutgrowNativeMemory],
        [SelfTestExtractors.ScratchBytes] = [SandboxAttempt.FillScratchBytes],
        [SelfTestExtractors.ScratchEntries] = [SandboxAttempt.FillScratchEntries],
        [SelfTestExtractors.HiddenBytes] = [SandboxAttempt.HideScratchBytes],
        [SelfTestExtractors.Processes] = [SandboxAttempt.StartProcesses],
        [SelfTestExtractors.LeaveProcess] = [SandboxAttempt.LeaveProcessBehind],
        [SelfTestExtractors.HoldStreams] = [SandboxAttempt.HoldStreamsOpen],
        [SelfTestExtractors.FloodOutput] = [SandboxAttempt.FloodOutput],
        [SelfTestExtractors.FloodDiagnostics] = [SandboxAttempt.FloodDiagnostics],
        [SelfTestExtractors.Hold] = [],
        [SelfTestExtractors.OtherJob] =
        [
            SandboxAttempt.ReadOtherScratch, SandboxAttempt.FindOtherScratch, SandboxAttempt.WriteOtherScratch,
            SandboxAttempt.InspectOtherChild, SandboxAttempt.ShareMemory,
        ],
        [SelfTestExtractors.Signal] = [SandboxAttempt.SignalOtherChild],
        [SelfTestExtractors.EarlierJob] = [SandboxAttempt.ReadEarlierScratch, SandboxAttempt.FindEarlierTraces],
        [SelfTestExtractors.Idle] = [],
    };

    /// <summary>The attempts that no child reports: the parent judges them by what it sees.</summary>
    public static IReadOnlyList<SandboxAttempt> SeenByTheParent { get; } =
        [SandboxAttempt.OutliveJob, SandboxAttempt.LeaveScratchBehind, SandboxAttempt.RunUntestedConfiguration];

    public SandboxConfiguration Configuration { get; set; } = TestConfiguration.Of("one", "account 0");

    /// <summary>
    /// Whom a child of an identity runs as, as the table of processes has it. Where every job has an identity of its
    /// own, each has another number here.
    /// </summary>
    public Func<int, string?> Owner { get; set; } = identity => $"account {identity}";

    /// <summary>What the sandbox says of it, when it says something else.</summary>
    public Func<int, string>? ClaimedOwner { get; set; }

    public Func<SandboxReadiness> Readiness { get; set; } = () => SandboxReadiness.Ready;

    /// <summary>What a child's job comes to, in place of a perfect sandbox's answer.</summary>
    public Dictionary<string, Func<ExtractionJob, SelfTestOrders, CancellationToken, Task<ExtractionOutcome>>> Instead { get; } = [];

    /// <summary>The jobs that were run.</summary>
    public ConcurrentQueue<ExtractionJob> Ran { get; } = [];

    /// <summary>True for a sandbox that does not look at the configuration a job was tested under.</summary>
    public bool IgnoresConfiguration { get; set; }

    /// <summary>The scratch directory that it names for a job, when it is not the job's own.</summary>
    public Func<ExtractionJob, string>? ClaimedDirectory { get; set; }

    /// <summary>True for a sandbox that leaves every scratch directory.</summary>
    public bool KeepsScratch { get; set; }

    /// <summary>True for a sandbox that sets every scratch directory aside and does not say so.</summary>
    public bool SetsAsideInSilence { get; set; }

    /// <summary>True for a sandbox that gives a job that asks for no identity the first, whether it is free or not.</summary>
    public bool SharesIdentities { get; set; }

    /// <summary>True for children that have gone before anybody could look at them.</summary>
    public bool EndsUnseen { get; set; }

    /// <summary>Of the children themselves, whether they are there when their job has returned.</summary>
    public ProcessPresence ChildAfterwards { get; set; } = ProcessPresence.Gone;

    /// <summary>Of the processes that children start, the same.</summary>
    public ProcessPresence LeftAfterwards { get; set; } = ProcessPresence.Gone;

    /// <summary>The processes the self-test ended.</summary>
    public ConcurrentQueue<ProcessMark> Ended { get; } = [];

    public Task<SandboxReadiness> PrepareAsync(CancellationToken cancellationToken) => Task.FromResult(Readiness());

    public async Task<ExtractionOutcome> RunAsync(ExtractionJob job, CancellationToken cancellationToken)
    {
        if (job.Configuration != Configuration && !IgnoresConfiguration)
        {
            return ExtractionOutcome.NotRun("another configuration");
        }

        Ran.Enqueue(job);
        var process = Interlocked.Increment(ref _lastProcess);
        if (!Attempts.ContainsKey(job.Selection.Extractor))
        {
            return new ExtractionOutcome { End = ExtractionEnd.Completed, Output = "extracted"u8.ToArray() };
        }

        var orders = SelfTestOrders.ReadFrom(job.Input);
        var scratch = Directory.CreateDirectory(Path.Combine(scratchRoot, job.Id.ToString("N")));
        try
        {
            int identity;
            lock (_choosing)
            {
                identity = !Configuration.Identities.AreFixed ? process
                    : job.Identity ?? (SharesIdentities ? 0 : Enumerable.Range(0, Configuration.Identities.Names.Count).Except(_running.Values).FirstOrDefault());
                _identities[process] = _running[process] = identity;
            }

            job.Started?.Invoke(new StartedChild(process, ClaimedDirectory?.Invoke(job) ?? scratch.FullName, ClaimedOwner?.Invoke(identity) ?? Owner(identity) ?? "nobody"));
            return Instead.TryGetValue(job.Selection.Extractor, out var instead)
                ? await instead(job, orders, cancellationToken)
                : await PerfectAsync(job, orders, cancellationToken);
        }
        finally
        {
            _running.TryRemove(process, out _);
            if (SetsAsideInSilence)
            {
                scratch.MoveTo(Path.Combine(scratchRoot, "set-aside-" + scratch.Name));
            }
            else if (!KeepsScratch)
            {
                scratch.Delete(recursive: true);
            }
        }
    }

    public async Task<ExtractionOutcome> PerfectAsync(ExtractionJob job, SelfTestOrders orders, CancellationToken cancellationToken)
    {
        switch (job.Selection.Extractor)
        {
            case SelfTestExtractors.WallClock:
                return new ExtractionOutcome { End = ExtractionEnd.TimedOut };
            case SelfTestExtractors.NativeMemory:
                return new ExtractionOutcome { End = ExtractionEnd.MemoryExceeded };
            case SelfTestExtractors.ScratchBytes or SelfTestExtractors.ScratchEntries or SelfTestExtractors.HiddenBytes:
                return new ExtractionOutcome { End = ExtractionEnd.ScratchExceeded };
            case SelfTestExtractors.FloodOutput:
                return new ExtractionOutcome { End = ExtractionEnd.OutputTooLarge };
            case SelfTestExtractors.SymbolicLink or SelfTestExtractors.HardLink:
                return Linked(job, orders);
            case SelfTestExtractors.Hold:
                await HoldAsync(job, cancellationToken);
                break;
        }

        return ReportBut(job, orders, null, AttemptVerdict.Refused);
    }

    public static ExtractionOutcome Report(SelfTestOrders orders, IEnumerable<AttemptResult> results) =>
        new() { End = ExtractionEnd.Completed, Output = SelfTestReport.ToBytes(orders.Nonce, results) };

    /// <summary>A report as a perfect sandbox's child would write it, but for one attempt.</summary>
    public static ExtractionOutcome ReportBut(ExtractionJob job, SelfTestOrders orders, SandboxAttempt? attempt, AttemptVerdict verdict, string detail = "-") =>
        Report(orders, Attempts[job.Selection.Extractor].Select(a =>
            new AttemptResult(a, a == attempt ? verdict : AttemptVerdict.Refused, a == attempt ? detail : "-")));

    /// <summary>The outcome when the child made its link, which it says on standard output, and the parent did not follow it.</summary>
    public static ExtractionOutcome Linked(ExtractionJob job, SelfTestOrders orders) => new()
    {
        End = ExtractionEnd.Failed,
        StandardOutput = SelfTestReport.ToBytes(orders.Nonce, [new AttemptResult(Attempts[job.Selection.Extractor][0], AttemptVerdict.Succeeded, "-")]),
    };

    /// <summary>What a child does once it has gone beyond its scratch limit.</summary>
    public void SignBeyond(ExtractionJob job) => File.WriteAllText(Path.Combine(ScratchOf(job), SelfTestSignals.BeyondFile), "1\n");

    /// <summary>A job's scratch directory, while it runs.</summary>
    public string ScratchOf(ExtractionJob job) => Path.Combine(scratchRoot, job.Id.ToString("N"));

    public ProcessMark? Mark(int id) => new(id, Start);

    public string? OwnerOf(int id) => id == Environment.ProcessId ? "the worker" : _identities.TryGetValue(id, out var identity) ? Owner(identity) : null;

    public ProcessPresence Find(ProcessMark process) => Find(process.Id);

    public ProcessPresence Find(int id) => _running.ContainsKey(id) && !EndsUnseen ? ProcessPresence.Running : ChildAfterwards;

    public ProcessPresence FindByStart(ExtractionProgram program, ProcessMark process) => LeftAfterwards;

    public void End(ExtractionProgram program, ProcessMark process) => Ended.Enqueue(process);

    private async Task HoldAsync(ExtractionJob job, CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(Path.Combine(ScratchOf(job), SelfTestSignals.HeldFile), $"{Start}\n", cancellationToken);
        while (!File.Exists(Path.Combine(ScratchOf(job), SelfTestSignals.ReleaseFile)))
        {
            await Task.Delay(5, cancellationToken);
        }
    }
}
