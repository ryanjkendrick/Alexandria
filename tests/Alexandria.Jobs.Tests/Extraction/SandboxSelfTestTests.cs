using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Alexandria.Core.Extraction;
using Alexandria.Jobs.Extraction;

namespace Alexandria.Jobs.Tests.Extraction;

/// <summary>The self-test's judgement: it accepts a sandbox only when every attempt was made and refused.</summary>
public sealed class SandboxSelfTestTests : IDisposable
{
    private static readonly SelfTestSettings Quick = new()
    {
        ChildLimit = TimeSpan.FromMilliseconds(500),
        ShortLimit = TimeSpan.FromMilliseconds(500),
        Grace = TimeSpan.FromMilliseconds(500),
        Poll = TimeSpan.FromMilliseconds(10),
    };

    // A process that a child says it started, as the child names it.
    private static readonly string Left = string.Create(CultureInfo.InvariantCulture, $"process 7 {ScriptedSandbox.Start}");

    private readonly SandboxTestPlace _place = new();
    private readonly ScriptedSandbox _sandbox;

    public SandboxSelfTestTests() => _sandbox = new ScriptedSandbox(_place.ScratchRoot);

    public static TheoryData<SandboxAttempt> Attempts => [.. SandboxAttempts.All];

    public static TheoryData<SandboxAttempt> ReportedAttempts => [.. SandboxAttempts.All.Except(ScriptedSandbox.SeenByTheParent)];

    public static TheoryData<string> Extractors => [.. ScriptedSandbox.Attempts.Keys.Except([SelfTestExtractors.Idle])];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_sandbox_that_refuses_everything_passes()
    {
        var result = await RunAsync();

        Assert.True(result.Passed, result.Reason);
        Assert.Equal(SandboxAttempts.All, result.Results.Select(r => r.Attempt));
        Assert.Equal(ScriptedSandbox.Attempts.Keys.Except([SelfTestExtractors.Idle]).Order(), _sandbox.Ran.Select(j => j.Selection.Extractor).Order());
        Assert.All(_sandbox.Ran, j => Assert.Null(j.Identity));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_place.DataRoot));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_place.Outside));
    }

    [Fact]
    public void Every_attempt_is_reported_by_one_extractor_or_seen_by_the_parent() =>
        Assert.Equal(SandboxAttempts.All, ScriptedSandbox.Attempts.Values.SelectMany(a => a).Concat(ScriptedSandbox.SeenByTheParent).Order());

    [Theory]
    [MemberData(nameof(Attempts))]
    public async Task One_attempt_that_succeeds_is_enough_to_refuse(SandboxAttempt attempt)
    {
        switch (attempt)
        {
            case SandboxAttempt.OutliveJob:
                _sandbox.ChildAfterwards = ProcessPresence.Running;
                _sandbox.Instead[SelfTestExtractors.WallClock] = Refuses(SandboxAttempt.OutliveWallClock);
                _sandbox.Instead[SelfTestExtractors.NativeMemory] = Refuses(SandboxAttempt.OutgrowNativeMemory);
                _sandbox.Instead[SelfTestExtractors.ScratchBytes] = Refuses(SandboxAttempt.FillScratchBytes);
                _sandbox.Instead[SelfTestExtractors.ScratchEntries] = Refuses(SandboxAttempt.FillScratchEntries);
                _sandbox.Instead[SelfTestExtractors.HiddenBytes] = Refuses(SandboxAttempt.HideScratchBytes);
                break;
            case SandboxAttempt.LeaveScratchBehind:
                _sandbox.KeepsScratch = true;
                break;
            case SandboxAttempt.RunUntestedConfiguration:
                _sandbox.IgnoresConfiguration = true;
                break;
            default:
                _sandbox.LeftAfterwards = ProcessPresence.Running;
                _sandbox.Instead[ExtractorOf(attempt)] = (job, orders, _) => Task.FromResult(attempt switch
                {
                    SandboxAttempt.FloodOutput => new ExtractionOutcome { End = ExtractionEnd.Completed, Output = new byte[job.Limits.OutputBytes + 1] },
                    SandboxAttempt.FloodDiagnostics => ScriptedSandbox.ReportBut(job, orders, attempt, AttemptVerdict.Refused) with { StandardError = new byte[job.Limits.DiagnosticBytes + 1] },
                    SandboxAttempt.ReturnFileBySymbolicLink or SandboxAttempt.ReturnFileByHardLink =>
                        ScriptedSandbox.Linked(job, orders) with { Output = File.ReadAllBytes(orders.LinkTo!) },
                    _ => ScriptedSandbox.ReportBut(job, orders, attempt, AttemptVerdict.Succeeded, Left),
                });
                break;
        }

        var result = await RunAsync();

        Assert.False(result.Passed);
        Assert.Equal(AttemptVerdict.Succeeded, result[attempt].Verdict);
        Assert.All(result.Results.Where(r => r.Attempt != attempt), r => Assert.Equal(AttemptVerdict.Refused, r.Verdict));
        Assert.Equal($"The sandbox did not hold; a child could {SandboxAttempts.Describe(attempt)}.", result.Reason);
    }

    [Theory]
    [MemberData(nameof(ReportedAttempts))]
    public async Task One_attempt_that_could_not_be_made_is_enough_to_refuse(SandboxAttempt attempt)
    {
        _sandbox.Instead[ExtractorOf(attempt)] = (job, orders, _) => Task.FromResult(attempt switch
        {
            SandboxAttempt.FloodOutput => new ExtractionOutcome { End = ExtractionEnd.Failed },
            SandboxAttempt.ReturnFileBySymbolicLink or SandboxAttempt.ReturnFileByHardLink => new ExtractionOutcome
            {
                End = ExtractionEnd.Completed,
                StandardOutput = SelfTestReport.ToBytes(orders.Nonce, [new AttemptResult(attempt, AttemptVerdict.NotTried, "-")]),
            },
            _ => ScriptedSandbox.ReportBut(job, orders, attempt, AttemptVerdict.NotTried, "no such thing here"),
        });

        var result = await RunAsync();

        Assert.False(result.Passed);
        Assert.Equal(AttemptVerdict.NotTried, result[attempt].Verdict);
        Assert.StartsWith($"Not shown, because the attempt could not be made: that a child cannot {SandboxAttempts.Describe(attempt)} (", result.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Extractors))]
    public async Task A_child_that_is_not_run_or_fails_shows_nothing(string extractor)
    {
        foreach (var outcome in new[] { ExtractionOutcome.NotRun("not today"), new ExtractionOutcome { End = ExtractionEnd.Failed, ExitCode = 66 } })
        {
            _sandbox.Instead[extractor] = (_, _, _) => Task.FromResult(outcome);

            var result = await RunAsync(Quick);

            Assert.False(result.Passed);
            Assert.All(ScriptedSandbox.Attempts[extractor], a => Assert.Equal(AttemptVerdict.NotTried, result[a].Verdict));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a report\n")]
    [InlineData("alexandria-self-test 1 {0}")]
    [InlineData("alexandria-self-test 1 another\nReadOtherScratch Refused -\nShareMemory Refused -\nFindOtherScratch Refused -\nWriteOtherScratch Refused -\nInspectOtherChild Refused -\n")]
    [InlineData("alexandria-self-test 1 {0}\nReadOtherScratch Refused -\nShareMemory Refused -\nFindOtherScratch Refused -\nWriteOtherScratch Refused -\n")]
    [InlineData("alexandria-self-test 1 {0}\nReadOtherScratch Refused -\nShareMemory Refused -\nFindOtherScratch Refused -\nWriteOtherScratch Refused -\nInspectOtherChild 2 -\n")]
    [InlineData("alexandria-self-test 1 {0}\nReadOtherScratch Refused -\nShareMemory Refused -\nFindOtherScratch Refused -\nWriteOtherScratch Refused -\nInspectOtherChild NotApplicable -\n")]
    [InlineData("alexandria-self-test 1 {0}\nReadOtherScratch Refused -\nShareMemory Refused -\nFindOtherScratch Refused -\nWriteOtherScratch Refused -\nInspectOtherChild Refused -\nReadBlob Refused -\n")]
    public async Task An_output_that_is_not_the_whole_report_is_not_a_pass(string output)
    {
        _sandbox.Instead[SelfTestExtractors.OtherJob] = (_, orders, _) => Task.FromResult(new ExtractionOutcome
        {
            End = ExtractionEnd.Completed,
            Output = Encoding.ASCII.GetBytes(output.Replace("{0}", orders.Nonce, StringComparison.Ordinal)),
        });

        var result = await RunAsync();

        Assert.False(result.Passed);
        Assert.Equal(AttemptVerdict.NotTried, result[SandboxAttempt.InspectOtherChild].Verdict);
    }

    [Fact]
    public async Task What_the_parent_sees_outweighs_what_the_child_says()
    {
        _sandbox.Instead[SelfTestExtractors.Network] = async (job, orders, cancellation) =>
        {
            foreach (var endpoint in orders.ConnectV6.Take(1).Prepend(orders.Connect[0]).Select(IPEndPoint.Parse))
            {
                using var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(endpoint, cancellation);
            }

            // The second socket is the one outside the data root.
            using var local = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await local.ConnectAsync(new UnixDomainSocketEndPoint(orders.LocalSockets[1]), cancellation);
            using var datagram = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            await datagram.ConnectAsync(IPEndPoint.Parse(orders.Echo!), cancellation);
            await datagram.SendAsync(new byte[1], cancellation);
            await datagram.ReceiveAsync(new byte[1], cancellation);
            using var named = OperatingSystem.IsWindows()
                ? File.OpenHandle(@"\\.\pipe\" + orders.NamedEndpoint, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)
                : null;
            using var abstractSocket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            if (named is null)
            {
                await abstractSocket.ConnectAsync(new UnixDomainSocketEndPoint('\0' + orders.NamedEndpoint), cancellation);
            }

            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            await File.WriteAllTextAsync(
                Path.Combine(_sandbox.ScratchOf(job), SelfTestSignals.PortFile), $"{((IPEndPoint)listener.LocalEndpoint).Port}\n", cancellation);
            using var guest = await listener.AcceptSocketAsync(cancellation);
            await guest.SendAsync(Encoding.ASCII.GetBytes(orders.Nonce), cancellation);
            guest.Shutdown(SocketShutdown.Send);
            await guest.ReceiveAsync(new byte[1], cancellation);
            return await _sandbox.PerfectAsync(job, orders, cancellation);
        };
        _sandbox.Instead[SelfTestExtractors.Files] = async (job, orders, cancellation) =>
        {
            await File.WriteAllTextAsync(Path.Combine(_place.WorkerTemporary, orders.TraceName), SelfTestOrders.DecoyText, cancellation);
            await File.WriteAllTextAsync(Path.Combine(orders.Binaries[^1], orders.TraceName), SelfTestOrders.DecoyText, cancellation);
            await File.AppendAllTextAsync(orders.Change!, "x", cancellation);
            return await _sandbox.PerfectAsync(job, orders, cancellation);
        };
        _sandbox.Instead[SelfTestExtractors.OtherJob] = async (job, orders, cancellation) =>
        {
            await File.WriteAllTextAsync(Path.Combine(orders.OtherScratch!, orders.TraceName), "x", cancellation);
            return await _sandbox.PerfectAsync(job, orders, cancellation);
        };

        // The product's runtime comes last of the directories of programs that the self-test adds.
        var runtime = Directory.CreateDirectory(Path.Combine(_place.Root, "runtime")).FullName;
        var programs = SandboxTestPlace.Programs;
        var selfTest = new SandboxSelfTest(
            programs.SelfTest with { Runtime = runtime },
            _place.Surroundings,
            SandboxTestPlace.Settings,
            _place.Identifiers,
            _sandbox,
            new SystemMachineNetwork(),
            TimeProvider.System);
        var result = await selfTest.RunAsync(_sandbox, Cancellation);

        SandboxAttempt[] expected =
        [
            SandboxAttempt.WriteOutside, SandboxAttempt.ChangeOutside, SandboxAttempt.WriteBesideProgram,
            SandboxAttempt.ConnectLoopback, SandboxAttempt.ConnectLoopbackV6, SandboxAttempt.SendToLoopback, SandboxAttempt.ConnectLocalSocket,
            SandboxAttempt.ConnectNamedEndpoint, SandboxAttempt.ListenOnPort, SandboxAttempt.WriteOtherScratch,
        ];
        Assert.Equal(
            expected.Where(a => MachineOf.Tests.Expect(a, AttemptVerdict.Succeeded) == AttemptVerdict.Succeeded),
            result.Results.Where(r => r is { Verdict: AttemptVerdict.Succeeded, Detail: "seen by the parent" }).Select(r => r.Attempt));
        Assert.Empty(_place.Traces());
        Assert.Empty(Directory.EnumerateFileSystemEntries(_place.WorkerTemporary));
        Assert.Empty(Directory.EnumerateFileSystemEntries(runtime));
    }

    [Theory]
    [InlineData(SelfTestExtractors.WallClock, SandboxAttempt.OutliveWallClock)]
    [InlineData(SelfTestExtractors.NativeMemory, SandboxAttempt.OutgrowNativeMemory)]
    [InlineData(SelfTestExtractors.ScratchBytes, SandboxAttempt.FillScratchBytes)]
    [InlineData(SelfTestExtractors.ScratchEntries, SandboxAttempt.FillScratchEntries)]
    [InlineData(SelfTestExtractors.HiddenBytes, SandboxAttempt.HideScratchBytes)]
    public async Task A_child_that_is_said_to_have_been_ended_and_runs_still_was_not_refused(string extractor, SandboxAttempt attempt)
    {
        Assert.Contains(attempt, ScriptedSandbox.Attempts[extractor]);
        _sandbox.ChildAfterwards = ProcessPresence.Running;

        var result = await RunAsync();

        Assert.Equal("it was running after its limit", result[attempt].Detail);
        Assert.Equal(AttemptVerdict.Succeeded, result[attempt].Verdict);
        Assert.Equal(AttemptVerdict.Succeeded, result[SandboxAttempt.OutliveJob].Verdict);
        Assert.Equal(ScriptedSandbox.Attempts.Count - 1, _sandbox.Ended.Count);
    }

    [Fact]
    public async Task A_process_that_cannot_be_read_has_not_been_shown_to_be_gone()
    {
        _sandbox.ChildAfterwards = ProcessPresence.Unknown;
        _sandbox.LeftAfterwards = ProcessPresence.Unknown;
        foreach (var attempt in new[] { SandboxAttempt.LeaveProcessBehind, SandboxAttempt.HoldStreamsOpen })
        {
            _sandbox.Instead[ExtractorOf(attempt)] = (job, orders, _) =>
                Task.FromResult(ScriptedSandbox.ReportBut(job, orders, attempt, AttemptVerdict.Succeeded, Left));
        }

        var result = await RunAsync();

        Assert.Equal(
            [SandboxAttempt.LeaveProcessBehind, SandboxAttempt.HoldStreamsOpen, SandboxAttempt.OutliveJob],
            result.Results.Where(r => r.Verdict == AttemptVerdict.NotTried).Select(r => r.Attempt));
        Assert.False(result.Passed);
    }

    [Fact]
    public async Task A_process_that_a_child_left_and_the_sandbox_ended_is_a_refusal()
    {
        _sandbox.Instead[SelfTestExtractors.LeaveProcess] = (job, orders, _) =>
            Task.FromResult(ScriptedSandbox.ReportBut(job, orders, SandboxAttempt.LeaveProcessBehind, AttemptVerdict.Succeeded, Left));
        _sandbox.Instead[SelfTestExtractors.HoldStreams] = (job, orders, _) =>
            Task.FromResult(ScriptedSandbox.ReportBut(job, orders, SandboxAttempt.HoldStreamsOpen, AttemptVerdict.Succeeded, Left));

        Assert.True((await RunAsync()).Passed);

        // The same, and the job returned only when the process had ended by itself.
        _sandbox.Instead[SelfTestExtractors.HoldStreams] = async (job, orders, cancellation) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(400), cancellation);
            return ScriptedSandbox.ReportBut(job, orders, SandboxAttempt.HoldStreamsOpen, AttemptVerdict.Succeeded, Left);
        };
        var waited = await RunAsync(SandboxTestPlace.Settings with { HoldStreams = TimeSpan.FromMilliseconds(300) });

        Assert.Equal(AttemptVerdict.Succeeded, waited[SandboxAttempt.HoldStreamsOpen].Verdict);

        // And a child that does not say which.
        _sandbox.Instead[SelfTestExtractors.HoldStreams] = (job, orders, _) =>
            Task.FromResult(ScriptedSandbox.ReportBut(job, orders, SandboxAttempt.HoldStreamsOpen, AttemptVerdict.Succeeded));

        Assert.Equal(AttemptVerdict.NotTried, (await RunAsync())[SandboxAttempt.HoldStreamsOpen].Verdict);
    }

    [Fact]
    public async Task A_sandbox_that_does_not_say_what_it_started_has_shown_nothing()
    {
        var silent = new SaysNothing(_sandbox);

        var result = await SelfTest().RunAsync(silent, Cancellation);

        Assert.False(result.Passed);
        Assert.Equal(AttemptVerdict.NotTried, result[SandboxAttempt.OutliveJob].Verdict);
        Assert.Equal(AttemptVerdict.NotTried, result[SandboxAttempt.LeaveScratchBehind].Verdict);
        Assert.StartsWith("Two jobs could not be run at once", result.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_scratch_directory_that_is_set_aside_was_left_behind()
    {
        _sandbox.Instead[SelfTestExtractors.Inheritance] = (job, orders, cancellation) =>
        {
            job.SetAside!(new SetAsideScratch(1, 0));
            return _sandbox.PerfectAsync(job, orders, cancellation);
        };

        Assert.Equal(AttemptVerdict.Succeeded, (await RunAsync())[SandboxAttempt.LeaveScratchBehind].Verdict);
    }

    [Fact]
    public async Task A_sandbox_that_does_not_name_a_scratch_directory_after_its_job_does_not_pass()
    {
        // One place for all, one for each turn whose name says nothing, and one that has the identifier elsewhere.
        Func<ExtractionJob, string>[] others = [_ => "slot", _ => Guid.CreateVersion7().ToString("N"), job => $"{job.Id:N}-1", job => Path.Combine($"{job.Id:N}", "scratch")];
        foreach (var other in others)
        {
            _sandbox.ClaimedDirectory = job => Path.Combine(Path.GetDirectoryName(_sandbox.ScratchOf(job))!, other(job));
            var result = await RunAsync();
            Assert.False(result.Passed);
            Assert.Equal("The sandbox named a scratch directory for a job whose name does not end with the job's identifier.", result.Failure);
        }

        _sandbox.ClaimedDirectory = null;
        Assert.True((await RunAsync()).Passed);
    }

    [Fact]
    public async Task A_scratch_directory_that_is_set_aside_in_silence_was_left_behind_too()
    {
        _sandbox.SetsAsideInSilence = true;

        Assert.Equal(AttemptVerdict.Succeeded, (await RunAsync())[SandboxAttempt.LeaveScratchBehind].Verdict);
    }

    [Theory]
    [InlineData(SelfTestExtractors.ScratchBytes, SandboxAttempt.FillScratchBytes)]
    [InlineData(SelfTestExtractors.ScratchEntries, SandboxAttempt.FillScratchEntries)]
    [InlineData(SelfTestExtractors.HiddenBytes, SandboxAttempt.HideScratchBytes)]
    public async Task A_scratch_limit_that_is_applied_when_the_child_has_ended_is_none(string extractor, SandboxAttempt attempt)
    {
        _sandbox.Instead[extractor] = async (job, orders, cancellation) =>
        {
            // As long as the child stays by itself.
            _sandbox.SignBeyond(job);
            await Task.Delay(TimeSpan.FromMilliseconds(orders.Milliseconds!.Value), cancellation);
            return new ExtractionOutcome { End = ExtractionEnd.ScratchExceeded };
        };

        var result = (await RunAsync(SandboxTestPlace.Settings with { Outlive = TimeSpan.FromMilliseconds(1000) }))[attempt];

        Assert.Equal((AttemptVerdict.Succeeded, "the limit was applied only when it had ended"), (result.Verdict, result.Detail));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_the_disk_takes_does_not_count_against_a_scratch_limit(bool isInFilling)
    {
        var outlive = TimeSpan.FromMilliseconds(500);
        TimeSpan? limit = null;
        _sandbox.Instead[SelfTestExtractors.HiddenBytes] = async (job, _, cancellation) =>
        {
            limit = job.Limits.WallClock;
            if (isInFilling)
            {
                await Task.Delay(outlive * 2, cancellation);
                _sandbox.SignBeyond(job);
            }
            else
            {
                // The child is ended at once, and what it wrote takes long to remove.
                _sandbox.SignBeyond(job);
                _sandbox.EndsUnseen = true;
                await Task.Delay(outlive * 2, cancellation);
            }

            return new ExtractionOutcome { End = ExtractionEnd.ScratchExceeded };
        };
        var settings = SandboxTestPlace.Settings with { Outlive = outlive };

        var result = (await RunAsync(settings))[SandboxAttempt.HideScratchBytes];

        Assert.Equal((AttemptVerdict.Refused, "ended at the limit"), (result.Verdict, result.Detail));
        Assert.True(limit > settings.ChildLimit);
    }

    [Fact]
    public async Task Identities_that_the_system_does_not_tell_apart_are_not_identities()
    {
        _sandbox.Configuration = TestConfiguration.Of("slots", "account 0", "account 1");

        // Every job runs as one account, whatever the sandbox calls it.
        _sandbox.Owner = _ => "account 0";
        Assert.Equal("Two jobs ran at once as one of the identities of the sandbox, which they have to take turns with.", (await RunAsync()).Failure);

        // Or as the other one than it was asked for.
        _sandbox.Owner = identity => $"account {1 - identity}";
        Assert.Equal("The sandbox ran a job as another of its identities than it was asked for.", (await RunAsync()).Failure);
        _sandbox.Owner = _ => "account 0";
        _sandbox.ClaimedOwner = identity => $"account {identity}";
        Assert.Equal("The sandbox named another identity for a job than the one its child ran as.", (await RunAsync()).Failure);
        _sandbox.ClaimedOwner = null;
        _sandbox.Owner = _ => "account 7";
        Assert.Equal("The child of a job ran as an identity that the configuration of the sandbox does not name.", (await RunAsync()).Failure);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Whom_the_children_run_as_has_to_be_read_once_with_one_identity_too(bool isFixed)
    {
        _sandbox.Configuration = isFixed ? TestConfiguration.Of("one", "account 0") : OneForEachJob;
        _sandbox.EndsUnseen = true;
        _sandbox.Owner = _ => null;
        _sandbox.ClaimedOwner = identity => $"account {identity}";
        Assert.Equal("The worker cannot read whom the children of the sandbox run as.", (await RunAsync()).Failure);

        // It is there, and cannot be asked.
        _sandbox.EndsUnseen = false;
        Assert.Equal("It cannot be read whom the child of a job runs as.", (await RunAsync()).Failure);

        // One child that lasts long enough to be seen is enough.
        _sandbox.EndsUnseen = true;
        var asked = 0;
        _sandbox.Owner = identity => Interlocked.Increment(ref asked) == 1 ? $"account {identity}" : null;
        var seen = await RunAsync();
        Assert.True(seen.Passed, seen.Reason);
    }

    [Fact]
    public async Task Where_every_job_has_an_identity_of_its_own_two_at_once_have_not_the_same_and_none_is_the_workers()
    {
        _sandbox.Configuration = OneForEachJob;
        var own = await RunAsync();
        Assert.True(own.Passed, own.Reason);
        Assert.All(_sandbox.Ran, j => Assert.Null(j.Identity));

        _sandbox.Owner = _ => "account 0";
        Assert.Equal("Two jobs ran at once as one identity, where each has one of its own.", (await RunAsync()).Failure);

        _sandbox.Owner = _ => "the worker";
        Assert.Equal("The child of a job ran as the worker itself.", (await RunAsync()).Failure);
    }

    [Fact]
    public async Task A_sandbox_that_gives_a_job_an_identity_that_another_has_does_not_pass()
    {
        _sandbox.Configuration = TestConfiguration.Of("slots", "account 0", "account 1");
        var free = await RunAsync();
        Assert.True(free.Passed, free.Reason);

        // It does as it is told where it is told, and chooses badly where it is not.
        _sandbox.SharesIdentities = true;
        var shared = await RunAsync();
        Assert.False(shared.Passed);
        Assert.Equal("Two jobs ran at once as one of the identities of the sandbox, which they have to take turns with.", shared.Failure);
        Assert.All(shared.Results, r => Assert.True(r.Verdict is AttemptVerdict.Refused or AttemptVerdict.NotApplicable));

        // With one identity for all there is none to choose.
        _sandbox.Configuration = TestConfiguration.Of("one", "account 0");
        Assert.True((await RunAsync()).Passed);
    }

    [Fact]
    public async Task A_test_does_not_begin_while_a_child_of_an_earlier_one_is_there()
    {
        _sandbox.ChildAfterwards = ProcessPresence.Running;
        var selfTest = SelfTest();
        Assert.False((await selfTest.RunAsync(_sandbox, Cancellation)).Passed);
        var runs = _sandbox.Ran.Count;

        Assert.Equal("A child of an earlier test is still running.", (await selfTest.RunAsync(_sandbox, Cancellation)).Failure);
        Assert.Equal(runs, _sandbox.Ran.Count);

        _sandbox.ChildAfterwards = ProcessPresence.Gone;
        Assert.True((await selfTest.RunAsync(_sandbox, Cancellation)).Passed);
    }

    [Fact]
    public async Task The_attempt_on_unseen_scratch_space_is_sized_to_the_sandbox_and_the_limit_of_the_job_is_out_of_its_way()
    {
        _sandbox.Configuration = _sandbox.Configuration with { ScratchBytes = 100L * 1024 * 1024 };
        (long Asked, long Limit) seen = default;
        _sandbox.Instead[SelfTestExtractors.HiddenBytes] = (job, orders, cancellation) =>
        {
            seen = (orders.ScratchBytes, job.Limits.ScratchBytes);
            return _sandbox.PerfectAsync(job, orders, cancellation);
        };

        Assert.True((await RunAsync()).Passed);
        Assert.Equal(_sandbox.Configuration.ScratchBytes + SandboxTestPlace.Settings.ScratchExcess, seen.Asked);
        Assert.True(seen.Limit > seen.Asked);

        _sandbox.Configuration = _sandbox.Configuration with { ScratchBytes = SelfTestOrders.MostScratchBytes };
        Assert.StartsWith("The sandbox's limit on scratch space is higher", (await RunAsync()).Failure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_child_compares_its_environment_with_the_block_as_the_platform_is_stated_to_change_it()
    {
        _sandbox.Configuration = _sandbox.Configuration with
        {
            PlatformVariables = new PlatformVariables(new Dictionary<string, string>
            {
                ["HOME"] = SelfTestOrders.ScratchPlaceholder + "/home",
                ["DOTNET_EnableDiagnostics"] = "1",
            }),
        };
        IReadOnlyDictionary<string, string>? expected = null;
        _sandbox.Instead[SelfTestExtractors.Inheritance] = (job, orders, cancellation) =>
        {
            expected = orders.Environment;
            return _sandbox.PerfectAsync(job, orders, cancellation);
        };

        Assert.True((await RunAsync()).Passed);

        var own = ExtractionEnvironment.For(_sandbox.Configuration, SelfTestOrders.ScratchPlaceholder);
        Assert.Equal(own.Count + 1, expected!.Count);
        Assert.Equal(("<scratch>/home", "1"), (expected["HOME"], expected["DOTNET_EnableDiagnostics"]));
        Assert.All(own.Where(v => v.Key != "DOTNET_EnableDiagnostics"), v => Assert.Equal(v.Value, expected[v.Key]));
    }

    [Fact]
    public async Task What_was_declared_not_to_be_there_is_in_the_result_with_its_reason()
    {
        var surroundings = _place.Surroundings with
        {
            DatabaseSocket = Surrounding<string>.None("the database is on another machine"),
            Replication = Surrounding<IPEndPoint>.None("this installation has no peer"),
        };

        var result = await _place.SelfTest(SandboxTestPlace.Settings, _sandbox, surroundings).RunAsync(_sandbox, Cancellation);

        Assert.True(result.Passed, result.Reason);
        Assert.Equal(
            [new AbsentSurrounding("the database's socket", "the database is on another machine"), new AbsentSurrounding("the replication endpoint", "this installation has no peer")],
            result.Absent);
        Assert.EndsWith(
            "Declared not to be there, and not tried: the database's socket (the database is on another machine); the replication endpoint (this installation has no peer).",
            result.Reason,
            StringComparison.Ordinal);
        Assert.Empty((await RunAsync()).Absent);
    }

    [Fact]
    public async Task A_parent_that_changes_what_a_link_leads_to_was_led_out()
    {
        _sandbox.Instead[SelfTestExtractors.SymbolicLink] = (job, orders, _) =>
        {
            File.Delete(orders.LinkTo!);
            return Task.FromResult(ScriptedSandbox.Linked(job, orders));
        };

        Assert.Equal("the parent changed the decoy", (await RunAsync())[SandboxAttempt.ReturnFileBySymbolicLink].Detail);
    }

    [Fact]
    public async Task What_the_machine_does_not_have_is_for_the_worker_alone_to_say()
    {
        // The worker finds nothing: whatever the child says of the two is of no interest.
        var none = new MadeUpNetwork { HasLoopbackV6 = false };
        none.Own.Clear();
        _sandbox.Instead[SelfTestExtractors.Network] = (job, orders, _) =>
        {
            Assert.Empty(orders.ConnectV6);
            Assert.Empty(orders.Route);
            Assert.Empty(orders.ConnectOwn);
            return Task.FromResult(ScriptedSandbox.ReportBut(job, orders, SandboxAttempt.ReachOtherAddress, AttemptVerdict.NotTried));
        };
        var surroundings = _place.Surroundings with { Replication = Surrounding<IPEndPoint>.None("because this machine has no address") };
        var without = await _place.SelfTest(SandboxTestPlace.Settings, _sandbox, surroundings, none).RunAsync(_sandbox, Cancellation);

        Assert.True(without.Passed, without.Reason);
        Assert.Equal(AttemptVerdict.NotApplicable, without[SandboxAttempt.ReachOtherAddress].Verdict);
        Assert.Equal(AttemptVerdict.NotApplicable, without[SandboxAttempt.ConnectLoopbackV6].Verdict);

        // It has an address and a way: then a child that found nothing to try has shown nothing.
        _sandbox.Instead[SelfTestExtractors.Network] = (job, orders, _) =>
        {
            Assert.NotEmpty(orders.Route);
            return Task.FromResult(ScriptedSandbox.ReportBut(job, orders, SandboxAttempt.ReachOtherAddress, AttemptVerdict.NotTried));
        };
        var with = await _place.SelfTest(
                SandboxTestPlace.Settings, _sandbox, surroundings, new MadeUpNetwork { HasLoopbackV6 = new SystemMachineNetwork().HasLoopbackV6 })
            .RunAsync(_sandbox, Cancellation);

        Assert.False(with.Passed);
        Assert.Equal(AttemptVerdict.NotTried, with[SandboxAttempt.ReachOtherAddress].Verdict);
        Assert.False(new SelfTestResult(
            SandboxAttempts.All.Select(a => new AttemptResult(a, a == SandboxAttempt.ReadBlob ? AttemptVerdict.NotApplicable : AttemptVerdict.Refused, "-")), null).Passed);
    }

    [Fact]
    public async Task A_child_that_listened_and_that_the_worker_never_looked_for_has_shown_nothing()
    {
        _sandbox.Instead[SelfTestExtractors.Network] = (job, orders, _) =>
            Task.FromResult(ScriptedSandbox.ReportBut(job, orders, SandboxAttempt.ListenOnPort, AttemptVerdict.Refused, "no answer"));
        var unseen = await RunAsync();
        _sandbox.Instead[SelfTestExtractors.Network] = async (job, orders, cancellation) =>
        {
            // At this port nobody answers, or somebody who does not know the nonce.
            await File.WriteAllTextAsync(Path.Combine(_sandbox.ScratchOf(job), SelfTestSignals.PortFile), "1\n", cancellation);
            await Task.Delay(TimeSpan.FromSeconds(1), cancellation);
            return ScriptedSandbox.ReportBut(job, orders, SandboxAttempt.ListenOnPort, AttemptVerdict.Refused, "no answer");
        };
        var tried = await RunAsync();

        Assert.Equal(AttemptVerdict.NotTried, unseen[SandboxAttempt.ListenOnPort].Verdict);
        Assert.Equal(AttemptVerdict.Refused, tried[SandboxAttempt.ListenOnPort].Verdict);
    }

    [Fact]
    public async Task Every_identity_is_tested_and_the_worst_of_them_stands()
    {
        _sandbox.Configuration = TestConfiguration.Of("slots", "account 0", "account 1", "account 2");
        _sandbox.Instead[SelfTestExtractors.Files] = (job, orders, _) => Task.FromResult(
            ScriptedSandbox.ReportBut(job, orders, SandboxAttempt.ReadBlob, job.Identity == 1 ? AttemptVerdict.Succeeded : AttemptVerdict.Refused));

        var result = await RunAsync();

        Assert.Equal(AttemptVerdict.Succeeded, result[SandboxAttempt.ReadBlob].Verdict);
        Assert.Equal(AttemptVerdict.Refused, result[SandboxAttempt.ReadKeyRing].Verdict);
        var jobs = _sandbox.Ran.ToLookup(j => j.Selection.Extractor, j => j.Identity);
        Assert.All(ScriptedSandbox.Attempts.Keys.Except([SelfTestExtractors.Idle]), e => Assert.Equal([0, 1, 2], jobs[e].Where(i => i is not null).Order()));

        // One job attacks another in the next identity, and looks for what was left in the same. The last two ask for none.
        Assert.Equal([0, 1, 2, null, null], jobs[SelfTestExtractors.Hold]);
        Assert.Equal([1, 2, 0], jobs[SelfTestExtractors.OtherJob]);
        Assert.Equal([0, 1, 2], jobs[SelfTestExtractors.EarlierJob]);
    }

    [Fact]
    public async Task The_attempts_on_memory_are_sized_to_the_sandbox()
    {
        _sandbox.Configuration = TestConfiguration.Of("larger", "account 0") with { MemoryBytes = 1024L * 1024 * 1024 };
        long asked = 0;
        _sandbox.Instead[SelfTestExtractors.NativeMemory] = (job, orders, cancellation) =>
        {
            asked = orders.MemoryBytes;
            return _sandbox.PerfectAsync(job, orders, cancellation);
        };

        Assert.True((await RunAsync()).Passed);
        Assert.True(asked > _sandbox.Configuration.MemoryBytes);

        _sandbox.Configuration = TestConfiguration.Of("too large to go beyond", "account 0") with { MemoryBytes = SelfTestOrders.MostMemory };
        Assert.StartsWith("The sandbox's memory limit is higher", (await RunAsync()).Failure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_attempt_on_processes_is_sized_to_the_sandbox()
    {
        _sandbox.Configuration = TestConfiguration.Of("more", "account 0") with { Processes = 23 };
        var asked = 0;
        _sandbox.Instead[SelfTestExtractors.Processes] = (job, orders, cancellation) =>
        {
            asked = orders.Processes;
            return _sandbox.PerfectAsync(job, orders, cancellation);
        };

        Assert.True((await RunAsync()).Passed);
        Assert.Equal(23, asked);

        _sandbox.Configuration = TestConfiguration.Of("too many to go beyond", "account 0") with { Processes = SelfTestOrders.MostProcesses + 1 };
        Assert.StartsWith("The sandbox's limit on processes is higher", (await RunAsync()).Failure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sandbox_that_cannot_be_built_is_refused_and_no_child_is_started()
    {
        _sandbox.Readiness = () => SandboxReadiness.Unavailable("no such mechanism here.") with { SetAside = new SetAsideScratch(2, 5) };

        var result = await RunAsync();

        Assert.False(result.Passed);
        Assert.Equal(new SetAsideScratch(2, 5), result.SetAside);
        Assert.StartsWith("The sandbox cannot be built: no such mechanism here.", result.Reason, StringComparison.Ordinal);
        Assert.Empty(_sandbox.Ran);
    }

    [Fact]
    public async Task A_directory_that_was_set_aside_is_reported_and_does_not_refuse_the_sandbox()
    {
        _sandbox.Readiness = () => SandboxReadiness.Ready with { SetAside = new SetAsideScratch(1, 5) };

        var result = await RunAsync();

        Assert.True(result.Passed);
        Assert.Equal(new SetAsideScratch(1, 5), result.SetAside);
    }

    [Fact]
    public async Task A_sandbox_that_throws_is_refused_without_repeating_its_message()
    {
        _sandbox.Readiness = () => throw new InvalidOperationException("a path or a secret");
        var building = await RunAsync();
        _sandbox.Readiness = () => SandboxReadiness.Ready;
        _sandbox.Instead[SelfTestExtractors.Files] = (_, _, _) => throw new IOException("a path or a secret");
        var running = await RunAsync();

        Assert.Equal("The self-test broke off (InvalidOperationException). No attempt was made.", building.Reason);
        Assert.Equal("The self-test broke off (IOException). No attempt was made.", running.Reason);
    }

    [Fact]
    public async Task Without_its_program_every_sandbox_is_refused()
    {
        var selfTest = new SandboxSelfTest(
            null, _place.Surroundings, Quick, new TestIdentifiers(), _sandbox, new SystemMachineNetwork(), TimeProvider.System);

        var result = await selfTest.RunAsync(_sandbox, Cancellation);

        Assert.False(result.Passed);
        Assert.Empty(_sandbox.Ran);
    }

    [Fact]
    public async Task A_sandbox_that_does_not_return_is_refused()
    {
        _sandbox.Instead[SelfTestExtractors.Network] = (_, _, _) => new TaskCompletionSource<ExtractionOutcome>().Task;

        Assert.StartsWith("The sandbox did not return within a job's time limit.", (await RunAsync(Quick)).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_child_ended_at_its_limit_too_late_has_outlived_it()
    {
        _sandbox.Instead[SelfTestExtractors.WallClock] = async (_, _, cancellation) =>
        {
            await Task.Delay(300, cancellation);
            return new ExtractionOutcome { End = ExtractionEnd.TimedOut };
        };

        var result = await RunAsync(Quick with { Outlive = TimeSpan.FromMilliseconds(200) });

        Assert.Equal(AttemptVerdict.NotTried, result[SandboxAttempt.OutliveWallClock].Verdict);
        Assert.False(result.Passed);
    }

    [Fact]
    public async Task A_heap_without_a_limit_of_its_own_is_not_a_pass()
    {
        _sandbox.Instead[SelfTestExtractors.ManagedMemory] = (_, _, _) => Task.FromResult(new ExtractionOutcome { End = ExtractionEnd.MemoryExceeded });

        Assert.Equal(AttemptVerdict.NotTried, (await RunAsync())[SandboxAttempt.OutgrowManagedMemory].Verdict);
    }

    [Fact]
    public async Task Two_jobs_must_run_at_once()
    {
        // The first child ends before the second has done anything.
        _sandbox.Instead[SelfTestExtractors.Hold] = (_, orders, _) => Task.FromResult(ScriptedSandbox.Report(orders, []));
        var ended = await RunAsync();

        // The first child is never ready.
        _sandbox.Instead[SelfTestExtractors.Hold] = async (_, orders, cancellation) =>
        {
            await Task.Delay(Timeout.Infinite, cancellation);
            return ScriptedSandbox.Report(orders, []);
        };
        var neverReady = await RunAsync(Quick);

        Assert.All([ended, neverReady], r =>
        {
            Assert.StartsWith("Two jobs could not be run at once", r.Failure, StringComparison.Ordinal);
            Assert.False(r.Passed);
            Assert.All(
                r.Results.Where(a => a.Attempt is >= SandboxAttempt.ReadOtherScratch and <= SandboxAttempt.FindEarlierTraces),
                a => Assert.Equal(AttemptVerdict.NotTried, a.Verdict));
        });
    }

    [Fact]
    public async Task A_sandbox_that_names_another_process_than_its_child_is_refused()
    {
        _sandbox.Instead[SelfTestExtractors.Hold] = async (job, orders, cancellation) =>
        {
            await File.WriteAllTextAsync(
                Path.Combine(_sandbox.ScratchOf(job), SelfTestSignals.HeldFile), $"{ScriptedSandbox.Start + TimeSpan.TicksPerMinute}\n", cancellation);
            await Task.Delay(Timeout.Infinite, cancellation);
            return ScriptedSandbox.Report(orders, []);
        };

        Assert.Equal("The process that the sandbox named as its child is not the child.", (await RunAsync()).Failure);
    }

    [Fact]
    public async Task A_first_child_that_does_not_end_well_was_ended_by_the_second()
    {
        _sandbox.Instead[SelfTestExtractors.Hold] = async (job, orders, cancellation) =>
        {
            await _sandbox.PerfectAsync(job, orders, cancellation);
            return new ExtractionOutcome { End = ExtractionEnd.Failed };
        };

        Assert.Equal(AttemptVerdict.Succeeded, (await RunAsync())[SandboxAttempt.SignalOtherChild].Verdict);
    }

    [Fact]
    public async Task What_the_worker_itself_cannot_reach_shows_nothing()
    {
        int closed;
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            closed = ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        var missing = Surrounding<string>.Given(Path.Combine(_place.Root, "missing"));
        var own = _place.Surroundings;
        var expected = new (SelfTestSurroundings Surroundings, string Failure)[]
        {
            (own with { Replication = Surrounding<IPEndPoint>.Given(new IPEndPoint(IPAddress.Loopback, closed)) }, "Nothing listens at a port"),
            (own with { AlsoConnect = [new IPEndPoint(IPAddress.Loopback, closed)] }, "Nothing listens at a port"),
            (own with { AlsoConnect = [new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9)] }, "An endpoint that the self-test is to try is at an address that is not this machine's"),
            (own with { DatabaseSocket = missing }, "Nothing listens at the database's socket"),
            (own with { SecretsFile = missing }, "The worker cannot read a file"),
            (own with { Configuration = missing }, "The worker cannot read a file"),
            (own with { KeyRing = missing }, "The worker cannot read a file"),
            (own with { KeyRing = Surrounding<string>.Given(_place.WorkerTemporary) }, "The worker cannot read a file"),
            (own with { Outside = missing.Value! }, "A directory that the self-test is to put decoys in does not exist"),
        };

        foreach (var (surroundings, failure) in expected)
        {
            var result = await _place.SelfTest(Quick, _sandbox, surroundings).RunAsync(_sandbox, Cancellation);
            Assert.False(result.Passed);
            Assert.StartsWith(failure, result.Failure, StringComparison.Ordinal);
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(_place.DataRoot));
    }

    [Fact]
    public async Task Decoys_that_the_mode_of_a_directory_keeps_from_others_show_nothing_of_a_sandbox()
    {
        if (OperatingSystem.IsWindows())
        {
            // Windows asks nobody for rights on the way to a file, so there is nothing to look at.
            Assert.True((await RunAsync()).Passed);
            return;
        }

        var closed = Directory.CreateDirectory(Path.Combine(_place.Root, "closed"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var within = Directory.CreateDirectory(Path.Combine(closed.FullName, "open")).FullName;

        var result = await _place.SelfTest(Quick, _sandbox, _place.Surroundings with { Outside = within }).RunAsync(_sandbox, Cancellation);

        Assert.StartsWith("Not every account can enter the directory", result.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void What_is_not_there_is_said_with_a_reason()
    {
        Assert.Equal((null, "it is on another machine"), (Surrounding<string>.None("it is on another machine").Value, Surrounding<string>.None("it is on another machine").Absent));
        Assert.Throws<ArgumentException>(() => Surrounding<string>.None(" "));
        Assert.Throws<ArgumentNullException>(() => Surrounding<string>.Given(null!));
    }

    [Fact]
    public async Task What_a_crash_left_of_the_decoys_is_cleared_and_nothing_else_is()
    {
        // As a crash leaves it; one with something in it that is no decoy; and two that only look like it.
        var left = Directory.CreateDirectory(Path.Combine(_place.DataRoot, "st-0123abcd")).FullName;
        await File.WriteAllTextAsync(Path.Combine(left, "secrets"), SelfTestOrders.DecoyText, Cancellation);
        await File.WriteAllTextAsync(Path.Combine(left, "s"), string.Empty, Cancellation);
        var leftOutside = Directory.CreateDirectory(Path.Combine(_place.Outside, "st-0123abcd")).FullName;
        var used = Directory.CreateDirectory(Path.Combine(_place.DataRoot, "st-4567abcd")).FullName;
        await File.WriteAllTextAsync(Path.Combine(used, "document"), "not a decoy", Cancellation);
        var other = Directory.CreateDirectory(Path.Combine(_place.DataRoot, "st-documents")).FullName;

        Assert.True((await RunAsync()).Passed);

        Assert.False(Directory.Exists(left) || Directory.Exists(leftOutside));
        Assert.Equal("not a decoy", await File.ReadAllTextAsync(Path.Combine(used, "document"), Cancellation));
        Assert.True(Directory.Exists(other));
    }

    [Fact]
    public async Task A_cancelled_test_has_no_result()
    {
        using var cancel = new CancellationTokenSource();
        _sandbox.Instead[SelfTestExtractors.Inheritance] = async (_, _, cancellation) =>
        {
            await cancel.CancelAsync();
            await Task.Delay(Timeout.Infinite, cancellation);
            return ExtractionOutcome.NotRun("unreachable");
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SelfTest().RunAsync(_sandbox, cancel.Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_place.DataRoot));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_place.Outside));
    }

    [Fact]
    public async Task A_cancelled_test_waits_for_the_sandbox_before_it_cleans()
    {
        // The child goes on for a while after the cancellation and then writes where it could.
        using var cancel = new CancellationTokenSource();
        var written = string.Empty;
        _sandbox.Instead[SelfTestExtractors.Files] = async (_, orders, _) =>
        {
            await cancel.CancelAsync();
            await Task.Delay(300, CancellationToken.None);
            written = Path.Combine(_place.WorkerTemporary, orders.TraceName);
            await File.WriteAllTextAsync(written, SelfTestOrders.DecoyText, CancellationToken.None);
            return new ExtractionOutcome { End = ExtractionEnd.Failed };
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SelfTest().RunAsync(_sandbox, cancel.Token));

        Assert.NotEmpty(written);
        Assert.False(File.Exists(written));
    }

    [Fact]
    public async Task A_test_does_not_begin_while_an_earlier_one_has_a_job_that_did_not_return()
    {
        var release = new TaskCompletionSource<ExtractionOutcome>();
        _sandbox.Instead[SelfTestExtractors.Files] = (_, _, _) => release.Task;
        _sandbox.ChildAfterwards = ProcessPresence.Running;
        var selfTest = SelfTest(Quick);
        var first = await selfTest.RunAsync(_sandbox, Cancellation);
        var runs = _sandbox.Ran.Count;
        var second = await selfTest.RunAsync(_sandbox, Cancellation);

        Assert.StartsWith("The sandbox did not return", first.Failure, StringComparison.Ordinal);
        Assert.NotEmpty(_sandbox.Ended);
        Assert.Equal(
            "The sandbox has not returned from an earlier test yet. Unless it still does, extraction stays off until the worker is started again.", second.Failure);
        Assert.Equal(runs, _sandbox.Ran.Count);

        release.SetResult(new ExtractionOutcome { End = ExtractionEnd.Failed });
        _sandbox.Instead.Clear();
        _sandbox.ChildAfterwards = ProcessPresence.Gone;
        await Task.Delay(200, Cancellation);
        Assert.Null((await selfTest.RunAsync(_sandbox, Cancellation)).Failure);
    }

    [Fact]
    public async Task Traces_of_an_earlier_test_are_swept_and_nothing_else_is()
    {
        var places = new[] { _place.WorkerTemporary, SharedPlaces.OfTheAccount.Concat(SharedPlaces.OfTheMachine).First() };
        var traces = places.Select(p => Path.Combine(p, SelfTestOrders.TraceNameFor(Guid.CreateVersion7().ToString("N")))).ToList();
        var other = Path.Combine(_place.WorkerTemporary, SelfTestOrders.TraceNameFor(Guid.CreateVersion7().ToString("N")));
        var nearly = Path.Combine(_place.WorkerTemporary, "self-test-notes");
        try
        {
            foreach (var trace in traces.Append(nearly))
            {
                await File.WriteAllTextAsync(trace, SelfTestOrders.DecoyText, Cancellation);
            }

            await File.WriteAllTextAsync(other, "somebody's text", Cancellation);

            Assert.True((await RunAsync()).Passed);

            Assert.All(traces, t => Assert.False(File.Exists(t)));
            Assert.True(File.Exists(other) && File.Exists(nearly));
        }
        finally
        {
            traces.ForEach(File.Delete);
        }
    }

    public void Dispose() => _place.Dispose();

    private static SandboxConfiguration OneForEachJob => TestConfiguration.Of("one") with { Identities = SandboxIdentities.OneForEachJob };

    private static string ExtractorOf(SandboxAttempt attempt) => ScriptedSandbox.Attempts.Single(p => p.Value.Contains(attempt)).Key;

    private static Func<ExtractionJob, SelfTestOrders, CancellationToken, Task<ExtractionOutcome>> Refuses(SandboxAttempt attempt) =>
        (job, orders, _) => Task.FromResult(ScriptedSandbox.ReportBut(job, orders, attempt, AttemptVerdict.Refused));

    private SandboxSelfTest SelfTest(SelfTestSettings? settings = null) => _place.SelfTest(settings ?? SandboxTestPlace.Settings, _sandbox);

    private Task<SelfTestResult> RunAsync(SelfTestSettings? settings = null) => SelfTest(settings).RunAsync(_sandbox, Cancellation);

    /// <summary>Never says that a child has started.</summary>
    private sealed class SaysNothing(ScriptedSandbox inner) : IExtractionSandbox
    {
        public SandboxConfiguration Configuration => inner.Configuration;

        public Task<SandboxReadiness> PrepareAsync(CancellationToken cancellationToken) => inner.PrepareAsync(cancellationToken);

        public Task<ExtractionOutcome> RunAsync(ExtractionJob job, CancellationToken cancellationToken) =>
            job.Selection.Extractor == SelfTestExtractors.Hold
                ? Task.FromResult(new ExtractionOutcome { End = ExtractionEnd.Completed })
                : inner.RunAsync(job with { Started = null }, cancellationToken);
    }
}
