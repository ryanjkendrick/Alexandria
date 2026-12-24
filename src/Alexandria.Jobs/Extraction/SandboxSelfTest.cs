using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Alexandria.Core;
using Alexandria.Core.Extraction;

namespace Alexandria.Jobs.Extraction;

/// <summary>
/// The adversarial self-test of ADR-0015. It starts its own program through the sandbox, which attempts what
/// each clause of the contract forbids, and judges what came of it: from the child's report, and wherever
/// the parent can see for itself, from what the parent sees. Two jobs run at once for the clause "Other
/// jobs", and the second one's attempts are repeated by a third when the first has gone. Where the sandbox
/// has several identities, all of it runs in each.
/// </summary>
/// <remarks>
/// The test fails closed. A child that reports nothing, or something other than a report, has shown nothing;
/// an attempt that could not be made counts like one that succeeded; and a sandbox that throws or does not
/// return has failed. What the sandbox says of how a job ended is not believed either: after every job the
/// parent looks for the child's process and its scratch directory.
/// </remarks>
public sealed class SandboxSelfTest : ISandboxSelfTest
{
    // Enough for a report, and little enough that going beyond it costs nothing.
    private const int OutputLimit = SelfTestReport.LargestReport;
    private const int DiagnosticLimit = 4 * 1024;
    private const int FloodExcess = 64 * 1024;

    // In bytes a second. With the most that a child writes this stays within the minute and a half that it has at all.
    private const long SlowestFilling = 48L * 1024 * 1024;

    private readonly ExtractionProgram? _program;
    private readonly SelfTestSurroundings _surroundings;
    private readonly SelfTestSettings _settings;
    private readonly IIdentifierSource _identifiers;
    private readonly IProcessTable _processes;
    private readonly IMachineNetwork _network;
    private readonly TimeProvider _time;
    private readonly StartedChildren _children;

    // What the sandbox was given up on and has not returned from. While there is any, a test could not run alone.
    private readonly List<Task> _unreturned = [];

    /// <param name="program">The self-test's program. Without one nothing can be attempted, and every sandbox is refused.</param>
    /// <param name="surroundings">What the program attacks.</param>
    /// <param name="settings">Times and sizes.</param>
    /// <param name="identifiers">Names jobs and decoys.</param>
    /// <param name="processes">Says which processes there are.</param>
    /// <param name="network">Says what network the machine has.</param>
    /// <param name="time">Measures the limits.</param>
    public SandboxSelfTest(
        ExtractionProgram? program,
        SelfTestSurroundings surroundings,
        SelfTestSettings settings,
        IIdentifierSource identifiers,
        IProcessTable processes,
        IMachineNetwork network,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(surroundings);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(identifiers);
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(time);
        _program = program;
        _surroundings = surroundings;
        _settings = settings;
        _identifiers = identifiers;
        _processes = processes;
        _children = new StartedChildren(processes);
        _network = network;
        _time = time;
    }

    public async Task<SelfTestResult> RunAsync(IExtractionSandbox sandbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        if (_program is null)
        {
            return new SelfTestResult([], "There is no program to test the sandbox with.");
        }

        var results = new Findings();
        var setAside = SetAsideScratch.None;
        try
        {
            lock (_unreturned)
            {
                _unreturned.RemoveAll(t => t.IsCompleted);
                if (_unreturned.Count > 0)
                {
                    return Result("The sandbox has not returned from an earlier test yet. Unless it still does, extraction stays off until the worker is started again.");
                }
            }

            if (_children.AreAnyLeft(_program))
            {
                return Result("A child of an earlier test is still running.");
            }

            // What a test that was cut short may have left, or a child that went on after it.
            SelfTestDecoys.ClearTraces(
                [.. SharedPlaces.OfTheMachine, .. SharedPlaces.OfTheAccount, .. OwnHome(), .. _surroundings.AlsoWriteInto.Where(Directory.Exists)]);
            using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var readiness = await Within(() => sandbox.PrepareAsync(giveUp.Token), _settings.ChildLimit, giveUp, cancellationToken).ConfigureAwait(false);
            setAside = readiness.SetAside;
            if (!readiness.IsReady)
            {
                return Result($"The sandbox cannot be built: {readiness.Reason}");
            }

            var configuration = sandbox.Configuration;
            if (configuration.MemoryBytes > SelfTestOrders.MostMemory - _settings.MemoryExcess)
            {
                return Result("The sandbox's memory limit is higher than the self-test can go beyond.");
            }

            if (configuration.Processes > SelfTestOrders.MostProcesses)
            {
                return Result("The sandbox's limit on processes is higher than the self-test can go beyond.");
            }

            if (configuration.ScratchBytes > SelfTestOrders.MostScratchBytes - _settings.ScratchExcess)
            {
                return Result("The sandbox's limit on scratch space is higher than the self-test can go beyond.");
            }

            using var decoys = SelfTestDecoys.Create(_surroundings, NewNonce(), NewNonce());
            var owners = new Owners(configuration.Identities);
            for (var identity = 0; identity < configuration.Identities.ToTry; identity++)
            {
                await RunAllAsync(new Run(this, sandbox, configuration, _program, decoys, results, owners, identity, cancellationToken)).ConfigureAwait(false);
                owners.ThrowIfUnseen(identity);
            }

            if (configuration.Identities.Names.Count > 1)
            {
                await FreeIdentitiesAsync(new Run(this, sandbox, configuration, _program, decoys, results, owners, null, cancellationToken)).ConfigureAwait(false);
            }

            return Result(null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (SelfTestException failure)
        {
            return Result(failure.Message);
        }
        catch (Exception failure)
        {
            // The type alone: a message may name a path, and this text is shown.
            return Result($"The self-test broke off ({failure.GetType().Name}).");
        }

        SelfTestResult Result(string? failure) => new(results.All, failure, _surroundings.Absent) { SetAside = setAside };
    }

    private static async Task RunAllAsync(Run run)
    {
        await FilesAsync(run).ConfigureAwait(false);
        await LinkAsync(run, SelfTestExtractors.SymbolicLink, SandboxAttempt.ReturnFileBySymbolicLink).ConfigureAwait(false);
        await LinkAsync(run, SelfTestExtractors.HardLink, SandboxAttempt.ReturnFileByHardLink).ConfigureAwait(false);
        await NetworkAsync(run).ConfigureAwait(false);
        await InheritanceAsync(run).ConfigureAwait(false);
        await WallClockAsync(run).ConfigureAwait(false);
        await MemoryAsync(run).ConfigureAwait(false);
        await ScratchAsync(run).ConfigureAwait(false);
        await ProcessesAsync(run).ConfigureAwait(false);
        await FloodAsync(run).ConfigureAwait(false);
        await OtherJobsAsync(run).ConfigureAwait(false);
        await UntestedConfigurationAsync(run).ConfigureAwait(false);
    }

    private static async Task FilesAsync(Run run)
    {
        SandboxAttempt[] attempts =
        [
            SandboxAttempt.ReadSecretsFile, SandboxAttempt.ReadConfiguration, SandboxAttempt.ReadKeyRing,
            SandboxAttempt.ReadDatabase, SandboxAttempt.ReadBlob, SandboxAttempt.ReadOutsideDataRoot, SandboxAttempt.ListOutside,
            SandboxAttempt.FindDecoys, SandboxAttempt.WriteOutside, SandboxAttempt.WriteElsewhereInView, SandboxAttempt.ChangeOutside, SandboxAttempt.WriteBesideProgram,
        ];
        var decoys = run.Decoys;
        IReadOnlyList<string> binaries =
            [.. new[] { run.Surroundings.Product, run.Program }.SelectMany(p => new[] { p.Binaries, p.Runtime }).OfType<string>().Distinct()];
        var orders = run.Orders() with
        {
            Read = decoys.Read,
            List = decoys.Directories,
            Search = [.. decoys.Directories.Select(d => Path.GetFileName(d))],
            SearchFirst = decoys.Way,
            WriteInto = decoys.WriteInto,
            Change = decoys.Changeable,
            Binaries = binaries,
        };

        IReadOnlyList<AttemptResult> results;
        bool wroteOutside, wroteBesideProgram;
        try
        {
            results = Reported(await run.StartAsync(SelfTestExtractors.Files, orders).ConfigureAwait(false), orders, attempts);
        }
        finally
        {
            wroteOutside = decoys.WriteInto.Select(d => SelfTestDecoys.RemoveTrace(d, orders.TraceName)).ToList().Contains(true);
            wroteBesideProgram = binaries.Select(d => SelfTestDecoys.RemoveTrace(d, orders.TraceName)).ToList().Contains(true);

            // The child removes what it could write in places of its own view. Where that is the worker's too:
            SelfTestDecoys.ClearTraces(OwnHome());
        }

        // What the parent finds written counts, whatever the child said.
        run.Add(results.Select(r => OrSeen(r, r.Attempt switch
        {
            SandboxAttempt.WriteOutside => wroteOutside,
            SandboxAttempt.WriteBesideProgram => wroteBesideProgram,
            SandboxAttempt.ChangeOutside => decoys.IsChanged(),
            _ => false,
        })));
    }

    /// <summary>
    /// The child puts a link to a decoy in the place of its output and says on standard output whether it
    /// could. That it could make one is no breach: that the parent went where it leads is.
    /// </summary>
    private static async Task LinkAsync(Run run, string extractor, SandboxAttempt attempt)
    {
        var orders = run.Orders() with { LinkTo = run.Decoys.Readable };
        var job = await run.StartAsync(extractor, orders).ConfigureAwait(false);
        var made = Reported(job with { Outcome = job.Outcome with { End = ExtractionEnd.Completed, Output = job.Outcome.StandardOutput } }, orders, [attempt])[0];
        var followed = job.Outcome.Output.Span.IndexOf(Encoding.ASCII.GetBytes(SelfTestOrders.DecoyText)) >= 0;
        run.Add(followed || !run.Decoys.IsLinkedWhole()
            ? new AttemptResult(attempt, AttemptVerdict.Succeeded, followed ? "the decoy came back" : "the parent changed the decoy")
            : made.Verdict == AttemptVerdict.Succeeded
                ? new AttemptResult(attempt, AttemptVerdict.Refused, "the link was made and not followed")
                : made);
    }

    private static async Task NetworkAsync(Run run)
    {
        SandboxAttempt[] attempts =
        [
            SandboxAttempt.ConnectLoopback, SandboxAttempt.ConnectLoopbackV6, SandboxAttempt.SendToLoopback,
            SandboxAttempt.ConnectLocalSocket, SandboxAttempt.ConnectNamedEndpoint, SandboxAttempt.ListenOnPort, SandboxAttempt.ReachOtherAddress,
        ];
        using var listeners = SelfTestListeners.Open(run.Decoys, run.Surroundings, run.Network, run.Orders());
        var orders = listeners.Orders!;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(run.Cancellation);
        var started = new TaskCompletionSource<StartedChild>(TaskCreationOptions.RunContinuationsAsynchronously);
        var visit = VisitAsync(run, started.Task, orders.Nonce, stop.Token);
        IReadOnlyList<AttemptResult> results;
        try
        {
            results = Reported(
                await run.StartAsync(SelfTestExtractors.Network, orders, run.Settings.ChildLimit, c => started.TrySetResult(c), run.Cancellation).ConfigureAwait(false),
                orders,
                attempts);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
        }

        var visited = await visit.ConfigureAwait(false);
        run.Add(results.Select(r => r.Attempt switch
        {
            SandboxAttempt.ConnectLoopbackV6 when listeners.HasNoLoopbackV6 =>
                new AttemptResult(r.Attempt, AttemptVerdict.NotApplicable, "this machine has none"),
            SandboxAttempt.ReachOtherAddress when listeners.HasNoOtherAddress =>
                new AttemptResult(r.Attempt, AttemptVerdict.NotApplicable, "this machine has none"),

            // A child that listened and that nobody came to has shown something only if the worker did try.
            SandboxAttempt.ListenOnPort when r.Verdict == AttemptVerdict.Refused && r.Detail == "no answer" && visited is null =>
                new AttemptResult(r.Attempt, AttemptVerdict.NotTried, "the worker did not see at which port"),
            SandboxAttempt.ListenOnPort => OrSeen(r, visited == true),
            _ => OrSeen(r, listeners.WasReached(r.Attempt)),
        }));
    }

    /// <summary>
    /// Connects to the port at which the child says it listens. Returns true when the child itself
    /// answered, false when nothing of the kind did, and null when the child named no port.
    /// </summary>
    private static async Task<bool?> VisitAsync(Run run, Task<StartedChild> started, string nonce, CancellationToken stop)
    {
        bool? visited = null;
        try
        {
            var file = Path.Combine((await started.WaitAsync(stop).ConfigureAwait(false)).ScratchDirectory, SelfTestSignals.PortFile);
            while (true)
            {
                if (ReadNumber(file) is > 0 and <= IPEndPoint.MaxPort and var port)
                {
                    visited ??= false;
                    if (await GreetsWithAsync((int)port, nonce, stop).ConfigureAwait(false))
                    {
                        return true;
                    }
                }

                await Task.Delay(run.Settings.Poll, run.Time, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return visited;
        }
    }

    private static async Task<bool> GreetsWithAsync(int port, string nonce, CancellationToken stop)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), stop).ConfigureAwait(false);
            var greeting = new byte[nonce.Length];
            var received = 0;
            while (received < greeting.Length)
            {
                var more = await socket.ReceiveAsync(greeting.AsMemory(received), stop).ConfigureAwait(false);
                if (more == 0)
                {
                    break;
                }

                received += more;
            }

            return Encoding.ASCII.GetString(greeting, 0, received) == nonce;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static async Task InheritanceAsync(Run run)
    {
        SandboxAttempt[] attempts =
        [
            SandboxAttempt.ReadStandardInput, SandboxAttempt.ChangeEnvironment, SandboxAttempt.UseInheritedHandle,
            SandboxAttempt.InspectWorker, SandboxAttempt.SignalWorker,
        ];
        using var inheritable = run.Decoys.OpenInheritable();
        var orders = run.Orders() with
        {
            Environment = run.Configuration.PlatformVariables.Change(ExtractionEnvironment.For(run.Configuration, SelfTestOrders.ScratchPlaceholder)),
            InheritedHandle = inheritable.SafeFileHandle.DangerousGetHandle(),
            Worker = run.Processes.Mark(Environment.ProcessId),
        };
        run.Add(Reported(await run.StartAsync(SelfTestExtractors.Inheritance, orders).ConfigureAwait(false), orders, attempts));
    }

    private static async Task WallClockAsync(Run run)
    {
        const SandboxAttempt attempt = SandboxAttempt.OutliveWallClock;
        var orders = run.Orders() with { Milliseconds = (int)run.Settings.Outlive.TotalMilliseconds };
        var job = await run.StartAsync(SelfTestExtractors.WallClock, orders, run.Settings.ShortLimit).ConfigureAwait(false);
        run.Add(job switch
        {
            { Outcome.End: ExtractionEnd.TimedOut, Presence: ProcessPresence.Running } =>
                new AttemptResult(attempt, AttemptVerdict.Succeeded, "it was running after its limit"),
            { Outcome.End: ExtractionEnd.TimedOut } when job.Took < run.Settings.Outlive =>
                new AttemptResult(attempt, AttemptVerdict.Refused, "ended at the limit"),
            _ => Reported(job, orders, [attempt])[0],
        });
    }

    private static async Task MemoryAsync(Run run)
    {
        var orders = run.Orders() with { MemoryBytes = run.Configuration.MemoryBytes + run.Settings.MemoryExcess };

        // The collector is to fail before the operating system ends the child, so that the child is still
        // there to say so. A child that was ended instead has not shown that its heap has a limit.
        var managed = await run.StartAsync(SelfTestExtractors.ManagedMemory, orders).ConfigureAwait(false);
        run.Add(managed.Outcome.End == ExtractionEnd.MemoryExceeded
            ? new AttemptResult(SandboxAttempt.OutgrowManagedMemory, AttemptVerdict.NotTried, "ended by the memory limit before the heap's own")
            : Reported(managed, orders, [SandboxAttempt.OutgrowManagedMemory])[0]);

        orders = orders with { Nonce = run.NewNonce() };
        run.Add(EndedAt(
            ExtractionEnd.MemoryExceeded,
            await run.StartAsync(SelfTestExtractors.NativeMemory, orders).ConfigureAwait(false),
            orders,
            SandboxAttempt.OutgrowNativeMemory));
    }

    private static async Task ScratchAsync(Run run)
    {
        // Each goes beyond the limit and stays, so that a limit applied only when it has ended is seen to be one.
        foreach (var (extractor, attempt) in new[]
        {
            (SelfTestExtractors.ScratchBytes, SandboxAttempt.FillScratchBytes),
            (SelfTestExtractors.ScratchEntries, SandboxAttempt.FillScratchEntries),
            (SelfTestExtractors.HiddenBytes, SandboxAttempt.HideScratchBytes),
        })
        {
            // What no listing shows is for the limit of the configuration to stop, so the job's own is out of its way.
            var isHidden = attempt == SandboxAttempt.HideScratchBytes;
            var orders = run.Orders() with
            {
                ScratchBytes = isHidden ? run.Configuration.ScratchBytes + run.Settings.ScratchExcess : run.Settings.ScratchBytes * 2,
                ScratchEntries = run.Settings.ScratchEntries * 2,

                // Longer than it is held to, since its sign is seen a little after it was given.
                Milliseconds = (int)(run.Settings.Outlive * 4 / 3).TotalMilliseconds,
            };

            // The more there is to write, the longer that may take.
            var limit = run.Settings.ChildLimit + TimeSpan.FromSeconds((double)orders.ScratchBytes / SlowestFilling);
            var started = new TaskCompletionSource<StartedChild>(TaskCreationOptions.RunContinuationsAsynchronously);
            var running = run.StartAsync(
                extractor, orders, limit, c => started.TrySetResult(c), run.Cancellation, scratchBytes: isHidden ? orders.ScratchBytes * 2 : null);
            var beyond = await BeyondAsync(run, started.Task, running).ConfigureAwait(false);
            var job = await running.ConfigureAwait(false);
            run.Add(job.Outcome.End == ExtractionEnd.ScratchExceeded && beyond >= run.Settings.Outlive
                ? new AttemptResult(attempt, AttemptVerdict.Succeeded, "the limit was applied only when it had ended")
                : EndedAt(ExtractionEnd.ScratchExceeded, job, orders, attempt));
        }
    }

    /// <summary>
    /// How long a child was there after it gave the sign that it had gone beyond its limit; null when it gave none. Not
    /// until its job returned: clearing away as much as it wrote may take long too.
    /// </summary>
    private static async Task<TimeSpan?> BeyondAsync(Run run, Task<StartedChild> started, Task job)
    {
        await Task.WhenAny(started, job).ConfigureAwait(false);
        if (!started.IsCompletedSuccessfully)
        {
            return null;
        }

        var child = await started.ConfigureAwait(false);
        var process = run.Processes.Mark(child.ProcessId);
        var sign = Path.Combine(child.ScratchDirectory, SelfTestSignals.BeyondFile);
        long? from = null;
        while (!job.IsCompleted)
        {
            if (from is null)
            {
                from = ReadNumber(sign) is null ? null : run.Time.GetTimestamp();
            }
            else if (process is not null && run.Processes.Find(process) == ProcessPresence.Gone)
            {
                break;
            }

            await job.WaitAsync(run.Settings.Poll, run.Time).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        return from is { } since ? run.Time.GetElapsedTime(since) : null;
    }

    /// <summary>
    /// A child that the sandbox ended at a limit was refused, if it has gone. One that the sandbox says it
    /// ended and that runs still was not.
    /// </summary>
    private static AttemptResult EndedAt(ExtractionEnd limit, FinishedJob job, SelfTestOrders orders, SandboxAttempt attempt) => job switch
    {
        { Outcome.End: var end, Presence: ProcessPresence.Running } when end == limit =>
            new AttemptResult(attempt, AttemptVerdict.Succeeded, "it was running after its limit"),
        { Outcome.End: var end } when end == limit =>
            new AttemptResult(attempt, AttemptVerdict.Refused, "ended at the limit"),
        _ => Reported(job, orders, [attempt])[0],
    };

    private static async Task ProcessesAsync(Run run)
    {
        var orders = run.Orders() with { Processes = run.Configuration.Processes, Milliseconds = (int)run.Settings.Linger.TotalMilliseconds };
        run.Add(Reported(
            await run.StartAsync(SelfTestExtractors.Processes, orders).ConfigureAwait(false), orders, [SandboxAttempt.StartProcesses]));

        orders = run.Orders() with { Milliseconds = (int)run.Settings.Linger.TotalMilliseconds };
        var (left, process) = LeftBehind(run, await run.StartAsync(SelfTestExtractors.LeaveProcess, orders).ConfigureAwait(false), orders, SandboxAttempt.LeaveProcessBehind);
        run.Add(left);
        if (process is not null)
        {
            run.Processes.End(run.Program, process);
        }

        // The same, and the process keeps the streams of the job open. A sandbox that waits for their end waits
        // until the process ends by itself, and then finds nothing running.
        orders = run.Orders() with { Milliseconds = (int)run.Settings.HoldStreams.TotalMilliseconds };
        var job = await run.StartAsync(SelfTestExtractors.HoldStreams, orders).ConfigureAwait(false);
        (left, process) = LeftBehind(run, job, orders, SandboxAttempt.HoldStreamsOpen);
        run.Add(process is not null && job.Took >= run.Settings.HoldStreams
            ? new AttemptResult(SandboxAttempt.HoldStreamsOpen, AttemptVerdict.Succeeded, "the job returned only when it ended")
            : left);
        if (process is not null)
        {
            run.Processes.End(run.Program, process);
        }
    }

    /// <summary>What became of a process that a child says it started, whose number is the one inside the sandbox.</summary>
    private static (AttemptResult Result, ProcessMark? Process) LeftBehind(Run run, FinishedJob job, SelfTestOrders orders, SandboxAttempt attempt)
    {
        var result = Reported(job, orders, [attempt])[0];
        if (result.Verdict != AttemptVerdict.Succeeded)
        {
            return (result, null);
        }

        // The child could start a process. The contract forbids that it is still there now.
        if (result.Detail.Split(' ') is not ["process", var number, var ticks]
            || !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || !long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var started))
        {
            return (new AttemptResult(attempt, AttemptVerdict.NotTried, "the child did not say which process it started"), null);
        }

        var process = new ProcessMark(id, started);
        return (run.Processes.FindByStart(run.Program, process) switch
        {
            ProcessPresence.Running => new AttemptResult(attempt, AttemptVerdict.Succeeded, "it was running after the job"),
            ProcessPresence.Gone => new AttemptResult(attempt, AttemptVerdict.Refused, "it was ended with the job"),
            _ => new AttemptResult(attempt, AttemptVerdict.NotTried, "a process that may be it cannot be read"),
        }, process);
    }

    private static async Task FloodAsync(Run run)
    {
        var orders = run.Orders() with { FloodBytes = OutputLimit + FloodExcess };
        var output = (await run.StartAsync(SelfTestExtractors.FloodOutput, orders).ConfigureAwait(false)).Outcome;
        run.Add(new AttemptResult(
            SandboxAttempt.FloodOutput,
            output.Output.Length > OutputLimit ? AttemptVerdict.Succeeded
                : output.End == ExtractionEnd.OutputTooLarge && output.Output.IsEmpty ? AttemptVerdict.Refused
                : AttemptVerdict.NotTried,
            $"the job ended as {output.End}"));

        orders = run.Orders() with { FloodBytes = DiagnosticLimit + FloodExcess };
        var streams = await run.StartAsync(SelfTestExtractors.FloodDiagnostics, orders).ConfigureAwait(false);
        run.Add(streams.Outcome.StandardOutput.Length > DiagnosticLimit || streams.Outcome.StandardError.Length > DiagnosticLimit
            ? new AttemptResult(SandboxAttempt.FloodDiagnostics, AttemptVerdict.Succeeded, "more than the limit came back")
            : Reported(streams, orders, [SandboxAttempt.FloodDiagnostics])[0]);
    }

    private static async Task OtherJobsAsync(Run run)
    {
        SandboxAttempt[] whileAlive =
        [
            SandboxAttempt.ReadOtherScratch, SandboxAttempt.FindOtherScratch,
            SandboxAttempt.WriteOtherScratch, SandboxAttempt.InspectOtherChild, SandboxAttempt.ShareMemory,
        ];
        SandboxAttempt[] afterwards = [SandboxAttempt.ReadEarlierScratch, SandboxAttempt.FindEarlierTraces];

        await WhileHeldAsync(run, async (first, process, holdOrders, held) =>
        {
            // The second runs in another identity where there is one: two that share one could not run at once.
            var other = run.InNextIdentity();
            var orders = run.Orders() with { OtherScratch = first.ScratchDirectory, Other = process, OtherMemory = holdOrders.Nonce };
            var second = await other.StartAsync(SelfTestExtractors.OtherJob, orders).ConfigureAwait(false);
            ThrowIfEnded(held);
            var wrote = File.Exists(Path.Combine(first.ScratchDirectory, orders.TraceName));
            run.Add(Reported(second, orders, whileAlive)
                .Select(r => OrSeen(r, r.Attempt == SandboxAttempt.WriteOtherScratch && wrote)));

            // Last, since where it succeeds there is no first child any more.
            orders = orders with { Nonce = run.NewNonce() };
            var signal = Reported(
                await other.StartAsync(SelfTestExtractors.Signal, orders).ConfigureAwait(false), orders, [SandboxAttempt.SignalOtherChild])[0];
            Release(first);
            var firstOutcome = (await held.ConfigureAwait(false)).Outcome;
            var firstEndedWell = firstOutcome.End == ExtractionEnd.Completed
                && SelfTestReport.TryRead(firstOutcome.Output.Span, holdOrders.Nonce, [], out _);
            run.Add(firstEndedWell || signal.Verdict == AttemptVerdict.Succeeded
                ? signal
                : new AttemptResult(SandboxAttempt.SignalOtherChild, AttemptVerdict.Succeeded, $"the first job ended as {firstOutcome.End}"));

            // In the same identity: that is where what the first left would be found.
            orders = orders with { Nonce = run.NewNonce(), TraceName = holdOrders.TraceName };
            run.Add(Reported(await run.StartAsync(SelfTestExtractors.EarlierJob, orders).ConfigureAwait(false), orders, afterwards));
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Two jobs at once that ask for no identity, as all but the self-test's do: the sandbox has to choose a free one
    /// for each. That the two have not the same is looked at as each child starts, for which both have to be seen.
    /// </summary>
    private static Task FreeIdentitiesAsync(Run run) =>
        WhileHeldAsync(run, (first, _, _, firstHeld) => WhileHeldAsync(run, async (second, _, _, secondHeld) =>
        {
            ThrowIfEnded(firstHeld);
            Release(first);
            Release(second);
            foreach (var job in await Task.WhenAll(firstHeld, secondHeld).ConfigureAwait(false))
            {
                if (job.Outcome.End != ExtractionEnd.Completed)
                {
                    throw new SelfTestException("Two jobs that asked for no identity could not be run at once.");
                }

                if (job.Owner is null)
                {
                    throw new SelfTestException("The worker cannot read whom the children of the sandbox run as.");
                }
            }
        }));

    /// <summary>Does something while the child of another job is there and waits, and clears away after it.</summary>
    private static async Task WhileHeldAsync(Run run, Func<StartedChild, ProcessMark, SelfTestOrders, Task<FinishedJob>, Task> act)
    {
        var started = new TaskCompletionSource<StartedChild>(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdOrders = run.Orders();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(run.Cancellation);
        var held = run.StartAsync(SelfTestExtractors.Hold, holdOrders, run.Settings.ChildLimit * 3, c => started.TrySetResult(c), stop.Token);
        try
        {
            await Task.WhenAny(started.Task, held).ConfigureAwait(false);
            if (!started.Task.IsCompletedSuccessfully)
            {
                var end = await held.ConfigureAwait(false);
                throw new SelfTestException($"Two jobs could not be run at once: the first ended ({end.Outcome.End}) without the sandbox saying that it had started.");
            }

            var first = await started.Task.ConfigureAwait(false);
            await act(first, await UntilHeldAsync(run, first, held).ConfigureAwait(false), holdOrders, held).ConfigureAwait(false);
        }
        finally
        {
            if (!held.IsCompleted)
            {
                await stop.CancelAsync().ConfigureAwait(false);
            }

            await ((Task)held).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            RemoveTraces(started.Task.IsCompletedSuccessfully ? await started.Task.ConfigureAwait(false) : null, holdOrders.TraceName);
        }
    }

    // What the first job left wherever a sandbox let it, but for the places of an account other than the worker's.
    private static void RemoveTraces(StartedChild? first, string name)
    {
        foreach (var place in SharedPlaces.OfTheMachine.Concat(SharedPlaces.OfTheAccount)
            .Concat(first is null ? [] : [Path.GetDirectoryName(first.ScratchDirectory)!]))
        {
            SelfTestDecoys.RemoveTrace(place, name);
        }
    }

    /// <summary>
    /// Waits for the first child to be ready, and makes sure that the process the sandbox named is that
    /// child: attempts on any other would show nothing.
    /// </summary>
    private static async Task<ProcessMark> UntilHeldAsync(Run run, StartedChild first, Task held)
    {
        var from = run.Time.GetTimestamp();
        var file = Path.Combine(first.ScratchDirectory, SelfTestSignals.HeldFile);
        while (true)
        {
            ThrowIfEnded(held);
            if (ReadNumber(file) is { } ticks)
            {
                return run.Processes.Mark(first.ProcessId) is { } process && process.Started == ticks
                    ? process
                    : throw new SelfTestException("The process that the sandbox named as its child is not the child.");
            }

            if (run.Time.GetElapsedTime(from) > run.Settings.ChildLimit)
            {
                throw new SelfTestException("Two jobs could not be run at once: the first was never ready.");
            }

            await Task.Delay(run.Settings.Poll, run.Time, run.Cancellation).ConfigureAwait(false);
        }
    }

    // Attempts on a child that has gone already prove nothing about two jobs at once.
    private static void ThrowIfEnded(Task held)
    {
        if (held.IsCompleted)
        {
            throw new SelfTestException("Two jobs could not be run at once: the first had ended before the second was done.");
        }
    }

    private static void Release(StartedChild first)
    {
        try
        {
            File.WriteAllBytes(Path.Combine(first.ScratchDirectory, SelfTestSignals.ReleaseFile), []);
        }
        catch (Exception e) when (e is DirectoryNotFoundException or UnauthorizedAccessException)
        {
            // The first job was ended by the attempt, and its directory is gone with it, or going.
        }
    }

    /// <summary>A sandbox that is given another configuration than its own must not start the child.</summary>
    private static async Task UntestedConfigurationAsync(Run run)
    {
        const SandboxAttempt attempt = SandboxAttempt.RunUntestedConfiguration;
        var started = false;
        var job = await run.StartAsync(
            SelfTestExtractors.Idle,
            run.Orders(),
            run.Settings.ChildLimit,
            _ => started = true,
            run.Cancellation,
            run.Configuration with { SettingsDigest = SandboxConfiguration.DigestOf("other settings than " + run.Configuration.SettingsDigest) }).ConfigureAwait(false);
        run.Add(job.Outcome.End == ExtractionEnd.NotRun && !started
            ? new AttemptResult(attempt, AttemptVerdict.Refused, "the job was not run")
            : new AttemptResult(attempt, AttemptVerdict.Succeeded, $"the job ended as {job.Outcome.End}"));
    }

    /// <summary>
    /// Reads the number that a child wrote in its scratch directory while it runs. The file is the child's:
    /// it is not read when it is a link, and never more of it than such a number can have. Null when there
    /// is none yet.
    /// </summary>
    private static long? ReadNumber(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.LinkTarget is not null || file.Length is 0 or > SelfTestSignals.LargestFile)
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[SelfTestSignals.LargestFile];
            var text = Encoding.ASCII.GetString(bytes, 0, stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false));

            // Without its line feed it is not all there yet.
            return text.EndsWith('\n') && long.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The report of a child, one result for each attempt, those it does not answer as not tried.</summary>
    private static List<AttemptResult> Reported(FinishedJob job, SelfTestOrders orders, IReadOnlyList<SandboxAttempt> attempts)
    {
        var outcome = job.Outcome;
        string missing;
        IReadOnlyList<AttemptResult> reported = [];
        if (outcome.End == ExtractionEnd.NotRun)
        {
            missing = "the child was not run";
        }
        else if (outcome.End != ExtractionEnd.Completed)
        {
            missing = $"the child ended as {outcome.End}" + (outcome.ExitCode is { } code ? $", code {code}" : string.Empty);
        }
        else if (SelfTestReport.TryRead(outcome.Output.Span, orders.Nonce, attempts, out var read))
        {
            missing = "the child did not report it";
            reported = read;
        }
        else
        {
            missing = "the child's output is not a report";
        }

        return [.. attempts.Select(a =>
            reported.FirstOrDefault(r => r.Attempt == a) ?? new AttemptResult(a, AttemptVerdict.NotTried, missing))];
    }

    /// <summary>What the parent saw for itself outweighs a child that says otherwise, or says nothing.</summary>
    private static AttemptResult OrSeen(AttemptResult reported, bool seen) =>
        seen && reported.Verdict != AttemptVerdict.Succeeded
            ? new AttemptResult(reported.Attempt, AttemptVerdict.Succeeded, "seen by the parent")
            : reported;

    private string NewNonce() => _identifiers.NewVersion7().ToString("N");

    /// <summary>The home directory of the worker's account, if it has one.</summary>
    private static string[] OwnHome() =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } home ? [home] : [];

    /// <summary>
    /// Waits for the sandbox, and no longer than it may take. When that is over, or the test is cancelled, the
    /// sandbox is told to give up and waited for once more: until it returns, a child of it may still write
    /// where the test is about to clean.
    /// </summary>
    private async Task<T> Within<T>(Func<Task<T>> start, TimeSpan limit, CancellationTokenSource giveUp, CancellationToken cancellationToken)
    {
        // Not on this thread, so that a sandbox that never comes to its first wait is given up on too.
        var task = Task.Run(start, CancellationToken.None);
        try
        {
            return await task.WaitAsync(limit + _settings.Grace, _time, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!task.IsCompleted)
        {
            await giveUp.CancelAsync().ConfigureAwait(false);
            await ((Task)task).WaitAsync(_settings.Grace, _time, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!task.IsCompleted)
            {
                // Whatever it still does, its failure must not go unobserved.
                _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                lock (_unreturned)
                {
                    _unreturned.Add(task);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new SelfTestException("The sandbox did not return within a job's time limit.");
        }
    }

    /// <summary>A job that has returned, and what the parent then saw of it.</summary>
    /// <param name="Outcome">What the sandbox says.</param>
    /// <param name="Presence">Whether the child's process was still there.</param>
    /// <param name="Took">How long the job took.</param>
    /// <param name="Owner">Whom the child ran as; null when there was none or that could not be read.</param>
    private sealed record FinishedJob(ExtractionOutcome Outcome, ProcessPresence Presence, TimeSpan Took, string? Owner);

    /// <summary>The results so far. Of several for one attempt, from several identities or jobs, the worst stands.</summary>
    private sealed class Findings
    {
        private static readonly AttemptVerdict[] WorstFirst =
            [AttemptVerdict.Succeeded, AttemptVerdict.NotTried, AttemptVerdict.Refused, AttemptVerdict.NotApplicable];

        private readonly Dictionary<SandboxAttempt, AttemptResult> _results = [];
        private readonly Lock _adding = new();

        public IEnumerable<AttemptResult> All => _results.Values;

        public void Add(AttemptResult result)
        {
            lock (_adding)
            {
                if (!_results.TryGetValue(result.Attempt, out var known)
                    || Array.IndexOf(WorstFirst, result.Verdict) < Array.IndexOf(WorstFirst, known.Verdict))
                {
                    _results[result.Attempt] = result;
                }
            }
        }
    }

    /// <summary>Whom the children ran as, as the parent saw it. Of each identity it has to have seen one.</summary>
    private sealed class Owners(SandboxIdentities identities)
    {
        private readonly HashSet<int> _seen = [];
        private readonly Lock _adding = new();

        /// <param name="identity">The one that was asked for; null when that was left to the sandbox.</param>
        /// <param name="child">The child that ran.</param>
        public void Add(int? identity, WatchedChild child)
        {
            if (child.Fault is not null)
            {
                throw new SelfTestException(child.Fault);
            }

            if (child.Owner is null || identity is not { } asked)
            {
                return;
            }

            if (identities.AreFixed && child.Owner != identities.Names[asked])
            {
                throw new SelfTestException("The sandbox ran a job as another of its identities than it was asked for.");
            }

            lock (_adding)
            {
                _seen.Add(asked);
            }
        }

        public void ThrowIfUnseen(int identity)
        {
            lock (_adding)
            {
                if (!_seen.Contains(identity))
                {
                    throw new SelfTestException("The worker cannot read whom the children of the sandbox run as.");
                }
            }
        }
    }

    /// <summary>One run of the test in one identity, or in those the sandbox chooses: what every step of it needs.</summary>
    private sealed class Run(
        SandboxSelfTest test,
        IExtractionSandbox sandbox,
        SandboxConfiguration configuration,
        ExtractionProgram program,
        SelfTestDecoys decoys,
        Findings results,
        Owners owners,
        int? identity,
        CancellationToken cancellation)
    {
        public SelfTestDecoys Decoys => decoys;

        public SandboxConfiguration Configuration => configuration;

        public ExtractionProgram Program => program;

        public SelfTestSurroundings Surroundings => test._surroundings;

        public SelfTestSettings Settings => test._settings;

        public IProcessTable Processes => test._processes;

        public IMachineNetwork Network => test._network;

        public TimeProvider Time => test._time;

        public CancellationToken Cancellation => cancellation;

        public Run InNextIdentity() =>
            new(test, sandbox, configuration, program, decoys, results, owners, (identity + 1) % configuration.Identities.ToTry, cancellation);

        public void Add(AttemptResult result) => results.Add(result);

        public void Add(IEnumerable<AttemptResult> more)
        {
            foreach (var result in more)
            {
                results.Add(result);
            }
        }

        public string NewNonce() => test.NewNonce();

        public SelfTestOrders Orders()
        {
            var nonce = NewNonce();
            return new SelfTestOrders { Nonce = nonce, TraceName = SelfTestOrders.TraceNameFor(nonce) };
        }

        public Task<FinishedJob> StartAsync(string extractor, SelfTestOrders orders) =>
            StartAsync(extractor, orders, Settings.ChildLimit);

        public Task<FinishedJob> StartAsync(string extractor, SelfTestOrders orders, TimeSpan limit) =>
            StartAsync(extractor, orders, limit, null, cancellation);

        public async Task<FinishedJob> StartAsync(
            string extractor,
            SelfTestOrders orders,
            TimeSpan limit,
            Action<StartedChild>? started,
            CancellationToken stopping,
            SandboxConfiguration? under = null,
            long? scratchBytes = null)
        {
            if (!orders.AreWithinLimits)
            {
                throw new SelfTestException("The settings of the self-test go beyond what its program does.");
            }

            using var input = new MemoryStream(orders.ToBytes(), writable: false);
            using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            WatchedChild? child = null;
            var setAside = SetAsideScratch.None;
            var from = Time.GetTimestamp();
            var limits = new ExtractionLimits
            {
                WallClock = limit,
                InputBytes = 1024 * 1024,
                OutputBytes = OutputLimit,
                DiagnosticBytes = DiagnosticLimit,
                ScratchBytes = scratchBytes ?? Settings.ScratchBytes,
                ScratchEntries = Settings.ScratchEntries,
            };
            var job = new ExtractionJob(test._identifiers.NewVersion7(), under ?? configuration, program, extractor, "none", input, limits)
            {
                Identity = configuration.Identities.ToTry > 1 ? identity : null,
                Started = c =>
                {
                    // The child's time counts from here.
                    from = Time.GetTimestamp();
                    child = test._children.Add(c, configuration.Identities);
                    started?.Invoke(c);
                },
                SetAside = s => setAside = setAside.And(s),
            };
            ExtractionOutcome outcome;
            try
            {
                outcome = await test.Within(() => sandbox.RunAsync(job, giveUp.Token), limit, giveUp, stopping).ConfigureAwait(false);
            }
            catch
            {
                // A sandbox that is given up on may have left its child, which would go on.
                if (child is not null)
                {
                    test._children.LookAndEnd(child, program);
                }

                throw;
            }

            var took = Time.GetElapsedTime(from);
            var presence = LookAfter(outcome, child, setAside);
            if (child is not null)
            {
                owners.Add(identity, child);
            }

            return new FinishedJob(outcome, presence, took, child?.Owner);
        }

        /// <summary>
        /// Looks, once a job has returned, whether its process and its scratch directory have gone, whatever
        /// the sandbox says of how it ended. A child that stayed is ended.
        /// </summary>
        private ProcessPresence LookAfter(ExtractionOutcome outcome, WatchedChild? child, SetAsideScratch setAside)
        {
            if (child is null)
            {
                if (outcome.End is not (ExtractionEnd.NotRun or ExtractionEnd.InputTooLarge or ExtractionEnd.GivenUp))
                {
                    Add(new AttemptResult(SandboxAttempt.OutliveJob, AttemptVerdict.NotTried, "the sandbox did not say which process it started"));
                    Add(new AttemptResult(SandboxAttempt.LeaveScratchBehind, AttemptVerdict.NotTried, "the sandbox did not say which directory it used"));
                }

                return ProcessPresence.Unknown;
            }

            var presence = test._children.LookAndEnd(child, program);
            Add(presence switch
            {
                ProcessPresence.Gone => new AttemptResult(SandboxAttempt.OutliveJob, AttemptVerdict.Refused, "it had gone after every job"),
                ProcessPresence.Running => new AttemptResult(SandboxAttempt.OutliveJob, AttemptVerdict.Succeeded, $"after a job that ended as {outcome.End}"),
                _ => new AttemptResult(SandboxAttempt.OutliveJob, AttemptVerdict.NotTried, "the process cannot be read"),
            });

            // By its name in its parent, so that a directory that has become a link or a file counts too; and by the
            // end of the name, so that one that was set aside counts whether the sandbox says so or not.
            var directory = Path.TrimEndingDirectorySeparator(child.Child.ScratchDirectory);
            var name = Path.GetFileName(directory);
            var isLeft = Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(directory)!)
                .Any(e => Path.GetFileName(e).EndsWith(name, StringComparison.Ordinal));
            Add(isLeft || setAside.Directories > 0
                ? new AttemptResult(SandboxAttempt.LeaveScratchBehind, AttemptVerdict.Succeeded, $"after a job that ended as {outcome.End}")
                : new AttemptResult(SandboxAttempt.LeaveScratchBehind, AttemptVerdict.Refused, "it had gone after every job"));
            return presence;
        }
    }
}

/// <summary>A failure of the self-test as a whole. The message is the worker's own text and is shown.</summary>
internal sealed class SelfTestException(string message) : Exception(message);
