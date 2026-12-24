using System.Net;
using Alexandria.Core.Extraction;
using Alexandria.Jobs.Extraction;

namespace Alexandria.Jobs.Tests.Extraction;

/// <summary>Nothing passes the gate unless the self-test has passed for the configuration in effect.</summary>
public sealed class ExtractionGateTests : IAsyncDisposable
{
    internal static readonly ExtractionLimits Limits = new()
    {
        WallClock = TimeSpan.FromSeconds(30),
        InputBytes = 1 << 20,
        OutputBytes = SelfTestReport.LargestReport,
        DiagnosticBytes = 4096,
        ScratchBytes = 1 << 22,
        ScratchEntries = 100,
    };

    private const string StillOut =
        "The sandbox has still not returned from a job that was given up. Unless it still does, extraction stays off until the worker is started again.";

    private const string LeftBehind =
        "The scratch directory of a job was still there when the job was over, and the sandbox had not said that it was set aside.";

    private readonly StubSandbox _sandbox = new();
    private readonly StubSelfTest _selfTest = new();
    private readonly MadeUpNetwork _network = new();
    private readonly ManualTime _time = new();
    private readonly StubProcesses _processes = new();
    private readonly ExtractionGate _gate;

    // Where the jobs of the tests that need it have their scratch directories.
    private readonly Lazy<DirectoryInfo> _directories = new(() => Directory.CreateTempSubdirectory("alx-"));

    public ExtractionGateTests() => _gate = Gate(TimeSpan.FromSeconds(20));

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void It_is_closed_before_the_first_test()
    {
        Assert.False(_gate.Status.IsEnabled);
        Assert.NotEmpty(_gate.Status.Reason);
    }

    [Fact]
    public async Task A_job_runs_when_the_test_has_passed_and_the_test_is_not_repeated()
    {
        Assert.True((await _gate.CheckAsync(Cancellation)).IsEnabled);

        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        Assert.Equal(1, _selfTest.Runs);
        Assert.All(_sandbox.Ran, j => Assert.Equal((_sandbox.Configuration, SandboxTestPlace.Programs.Product, null), (j.Configuration, j.Program, j.Identity)));
    }

    [Fact]
    public async Task A_job_that_comes_before_the_first_test_waits_for_it()
    {
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        Assert.Equal(1, _selfTest.Runs);
    }

    [Fact]
    public async Task No_job_reaches_a_sandbox_that_failed_and_only_the_status_says_why()
    {
        _selfTest.Failure = "it leaks.";

        var outcome = await ExtractAsync();
        await ExtractAsync();

        Assert.Equal((ExtractionEnd.NotRun, "not extracted: sandbox unavailable"), (outcome.End, outcome.Reason));
        Assert.StartsWith("it leaks.", _gate.Status.Reason, StringComparison.Ordinal);
        Assert.Empty(_sandbox.Ran);
        Assert.Equal(1, _selfTest.Runs);
    }

    [Fact]
    public async Task A_changed_configuration_is_tested_before_the_next_job()
    {
        await _gate.CheckAsync(Cancellation);
        _sandbox.Configuration = Named("two");
        _selfTest.Failure = "it leaks now.";

        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);
        Assert.Equal(2, _selfTest.Runs);

        _sandbox.Configuration = _sandbox.Configuration with { SystemVersion = "three" };
        _selfTest.Failure = null;

        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        Assert.Equal(3, _selfTest.Runs);
    }

    [Fact]
    public async Task A_new_address_of_the_machine_is_tested_and_one_that_has_gone_is_not_missed()
    {
        await _gate.CheckAsync(Cancellation);
        var address = IPAddress.Parse("198.51.100.8");

        _network.Own.Add(address);
        await ExtractAsync();
        Assert.Equal(2, _selfTest.Runs);

        _network.Own.Remove(address);
        await ExtractAsync();
        _network.Own.Add(address);
        await ExtractAsync();
        Assert.Equal(2, _selfTest.Runs);
    }

    [Fact]
    public async Task A_configuration_that_changes_during_the_test_was_not_tested()
    {
        _selfTest.During = () => _sandbox.Configuration = Named("changed");
        Assert.False((await _gate.CheckAsync(Cancellation)).IsEnabled);

        _selfTest.During = () => _network.Own.Add(IPAddress.Parse("198.51.100.9"));
        Assert.False((await _gate.CheckAsync(Cancellation)).IsEnabled);

        // It is tried again after a while, and not by every job that comes.
        _selfTest.During = null;
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromMinutes(2), _gate.Status.NextCheck);
        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);
        Assert.Equal(2, _selfTest.Runs);
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        Assert.Equal(3, _selfTest.Runs);
    }

    [Fact]
    public async Task A_configuration_that_changes_between_the_check_and_the_run_is_tested_first()
    {
        await _gate.CheckAsync(Cancellation);

        // As the job comes to it, the sandbox has another configuration than the one the gate looked at.
        _sandbox.BeforeRunning = () =>
        {
            _sandbox.BeforeRunning = null;
            _sandbox.Configuration = Named("changed");
        };

        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);

        Assert.Equal(2, _selfTest.Runs);
        Assert.Equal("changed", Assert.Single(_sandbox.Ran).Configuration.Launcher);
    }

    [Fact]
    public async Task A_configuration_that_cannot_be_read_after_a_job_was_refused_goes_nowhere()
    {
        await _gate.CheckAsync(Cancellation);
        _sandbox.BeforeRunning = () => _sandbox.ConfigurationFailure = new InvalidOperationException("a path or a secret");

        Assert.Equal(ExtractionGate.NotExtracted, (await ExtractAsync()).Reason);
        Assert.Equal("The sandbox could not be tested (InvalidOperationException).", _gate.Status.Reason);
    }

    [Fact]
    public async Task A_configuration_that_never_stays_runs_no_job_and_does_not_keep_it_for_ever()
    {
        var number = 0;
        _sandbox.BeforeRunning = () => _sandbox.Configuration = Named($"number {number++}");

        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);
        Assert.Empty(_sandbox.Ran);
    }

    [Fact]
    public async Task A_sandbox_that_cannot_be_built_for_a_job_closes_the_gate_for_a_while_that_grows()
    {
        await _gate.CheckAsync(Cancellation);
        _sandbox.Instead = _ => ExtractionOutcome.NotRun("gone");

        TimeSpan[] delays = [.. new[] { 1, 2, 4, 8, 16, 32, 60, 60, 60 }.Select(m => TimeSpan.FromMinutes(m))];
        var runs = 1;
        foreach (var delay in delays)
        {
            var outcome = await ExtractAsync();
            Assert.Equal((ExtractionEnd.NotRun, ExtractionGate.NotExtracted), (outcome.End, outcome.Reason));
            Assert.Equal("The sandbox could not be built for a job: gone", _gate.Status.Reason);
            Assert.Equal(_time.GetUtcNow() + delay, _gate.Status.NextCheck);

            // Until then nobody asks the sandbox again.
            _time.Advance(delay - TimeSpan.FromSeconds(1));
            await ExtractAsync();
            Assert.False((await _gate.CheckIfDueAsync(Cancellation)).IsEnabled);
            Assert.Equal(runs, _selfTest.Runs);
            _time.Advance(TimeSpan.FromSeconds(1));
            Assert.True((await _gate.CheckIfDueAsync(Cancellation)).IsEnabled);
            Assert.Equal(++runs, _selfTest.Runs);
        }

        // One job that runs, and the next failure is the first again.
        _sandbox.Instead = null;
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        _sandbox.Instead = _ => ExtractionOutcome.NotRun("gone");
        await ExtractAsync();
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromMinutes(1), _gate.Status.NextCheck);
    }

    [Fact]
    public async Task A_refused_sandbox_is_tested_again_by_the_first_job_that_comes_when_it_is_due()
    {
        _selfTest.Failure = "not yet.";
        await _gate.CheckAsync(Cancellation);
        _selfTest.Failure = null;
        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);

        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
    }

    [Fact]
    public async Task A_sandbox_that_throws_runs_no_job_and_its_message_goes_nowhere()
    {
        await _gate.CheckAsync(Cancellation);
        _sandbox.Instead = _ => throw new InvalidOperationException("a path or a secret");

        Assert.Equal(ExtractionGate.NotExtracted, (await ExtractAsync()).Reason);
        Assert.Equal("The sandbox broke off a job (InvalidOperationException).", _gate.Status.Reason);
        Assert.False(_gate.Status.IsEnabled);

        // An operation that somebody else cancelled is a failure like any other.
        _sandbox.Instead = _ => throw new OperationCanceledException();
        await _gate.CheckAsync(Cancellation);
        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);
    }

    [Fact]
    public async Task A_machine_that_cannot_be_looked_at_is_not_what_was_tested()
    {
        await _gate.CheckAsync(Cancellation);
        _network.Failure = new InvalidOperationException("a path or a secret");

        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);
        Assert.Equal("The sandbox could not be tested (InvalidOperationException).", _gate.Status.Reason);
        Assert.NotNull(_gate.Status.NextCheck);
        Assert.Equal(1, _selfTest.Runs);
    }

    [Fact]
    public async Task An_input_that_cannot_be_read_is_the_callers_and_leaves_the_gate_open()
    {
        await _gate.CheckAsync(Cancellation);
        _sandbox.Instead = job => throw new InvalidOperationException("wrapped", Record.Exception(() => job.Input.ReadExactly(new byte[1])));

        var failure = await Assert.ThrowsAsync<IOException>(() => ExtractAsync(new Unreadable()));

        Assert.Equal("the blob is gone", failure.Message);
        Assert.True(_gate.Status.IsEnabled);
    }

    [Fact]
    public async Task A_test_belongs_to_the_gate_and_goes_on_when_the_job_that_asked_for_it_is_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        var release = new TaskCompletionSource();
        _selfTest.Until = release.Task;
        var job = _gate.ExtractAsync(Guid.CreateVersion7(), "text", "txt", Stream.Null, Limits, cancel.Token);
        await UntilAsync(() => _selfTest.Runs == 1);

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job);
        release.SetResult();

        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        Assert.Equal(1, _selfTest.Runs);
    }

    [Fact]
    public async Task A_gate_that_is_disposed_ends_its_test_and_stays_closed()
    {
        _selfTest.Until = Task.Delay(Timeout.Infinite, Cancellation);
        var check = _gate.CheckAsync(Cancellation);
        await UntilAsync(() => _selfTest.Runs == 1);

        await _gate.DisposeAsync();
        await _gate.DisposeAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check);
        Assert.False(_gate.Status.IsEnabled);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => _gate.CheckAsync(Cancellation));
    }

    [Fact]
    public async Task Jobs_that_come_together_wait_for_one_test()
    {
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => ExtractAsync(), Cancellation)));

        Assert.All(outcomes, o => Assert.Equal(ExtractionEnd.Completed, o.End));
        Assert.Equal(1, _selfTest.Runs);
    }

    [Fact]
    public async Task Jobs_run_side_by_side_and_a_test_waits_for_them_and_keeps_new_ones_out()
    {
        await _gate.CheckAsync(Cancellation);
        var release = new TaskCompletionSource();
        _sandbox.Until = release.Task;
        var jobs = Enumerable.Range(0, 3).Select(_ => ExtractAsync()).ToList();
        await UntilAsync(() => _sandbox.Running == 3);

        var running = -1;
        _selfTest.During = () => running = _sandbox.Running;
        var check = _gate.CheckAsync(Cancellation);
        var late = ExtractAsync();
        await Task.Delay(100, Cancellation);
        Assert.False(check.IsCompleted);
        Assert.Equal(1, _selfTest.Runs);
        Assert.Equal(3, _sandbox.Running);

        release.SetResult();
        await Task.WhenAll([.. jobs, late, check]);

        Assert.Equal(0, running);
        Assert.Equal(2, _selfTest.Runs);
    }

    [Fact]
    public async Task What_was_set_aside_is_in_the_status_and_what_jobs_add_to_it()
    {
        _selfTest.SetAside = new SetAsideScratch(1, 10);
        var status = await _gate.CheckAsync(Cancellation);
        Assert.Equal((true, _selfTest.SetAside), (status.IsEnabled, status.SetAside));

        _sandbox.Instead = SetsAside(() => new ExtractionOutcome { End = ExtractionEnd.Completed });
        await ExtractAsync();
        await ExtractAsync();
        Assert.Equal((true, new SetAsideScratch(3, 20)), (_gate.Status.IsEnabled, _gate.Status.SetAside));

        // One more than the configuration allows. The job itself is done all the same.
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        Assert.False(_gate.Status.IsEnabled);
        Assert.StartsWith("More scratch directories could not be removed than the configuration allows: 4 are set aside, with 25 bytes.", _gate.Status.Reason, StringComparison.Ordinal);
        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);

        // A test that finds them still there changes nothing; one that finds them gone does.
        _selfTest.SetAside = new SetAsideScratch(1, 1001);
        Assert.StartsWith("More scratch directories", (await _gate.CheckAsync(Cancellation)).Reason, StringComparison.Ordinal);

        // It is the second refusal in a row: the job that closed the gate was no reason to count from the start.
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromMinutes(2), _gate.Status.NextCheck);
        _selfTest.SetAside = SetAsideScratch.None;
        Assert.Equal((true, SetAsideScratch.None), ((await _gate.CheckAsync(Cancellation)).IsEnabled, _gate.Status.SetAside));
    }

    [Fact]
    public async Task What_a_job_sets_aside_in_two_parts_or_says_too_late_is_added()
    {
        await _gate.CheckAsync(Cancellation);
        ExtractionJob? last = null;
        _sandbox.Instead = job =>
        {
            last = job;
            job.SetAside!(new SetAsideScratch(1, 5));
            job.SetAside!(new SetAsideScratch(1, 7));
            return new ExtractionOutcome { End = ExtractionEnd.Completed };
        };
        await ExtractAsync();
        Assert.Equal((true, new SetAsideScratch(2, 12)), (_gate.Status.IsEnabled, _gate.Status.SetAside));

        // After the return, and while a test runs that has its own count.
        last!.SetAside!(new SetAsideScratch(1, 1));
        Assert.Equal(new SetAsideScratch(3, 13), _gate.Status.SetAside);
        _selfTest.SetAside = new SetAsideScratch(1, 10);
        _selfTest.During = () => last.SetAside!(new SetAsideScratch(1, 2));
        Assert.Equal((true, new SetAsideScratch(2, 12)), ((await _gate.CheckAsync(Cancellation)).IsEnabled, _gate.Status.SetAside));

        // It counts against the bound like any other, and not again in the next test.
        _selfTest.SetAside = new SetAsideScratch(3, 10);
        Assert.StartsWith("More scratch directories could not be removed", (await _gate.CheckAsync(Cancellation)).Reason, StringComparison.Ordinal);
        _selfTest.During = null;
        Assert.Equal((true, _selfTest.SetAside), ((await _gate.CheckAsync(Cancellation)).IsEnabled, _gate.Status.SetAside));

        // A test that breaks off has found nothing, so all that was known stays.
        _selfTest.During = () =>
        {
            last.SetAside!(new SetAsideScratch(1, 2));
            throw new InvalidOperationException();
        };
        Assert.Equal((false, new SetAsideScratch(4, 12)), ((await _gate.CheckAsync(Cancellation)).IsEnabled, _gate.Status.SetAside));
    }

    [Fact]
    public async Task What_a_job_that_was_cancelled_or_broken_off_sets_aside_is_counted_at_once()
    {
        var aside = new SetAsideScratch(1, 5);
        await _gate.CheckAsync(Cancellation);

        // Cancelled, whether the sandbox throws then or returns. One that returns may still have been in time.
        await CancelAsync(() => throw new OperationCanceledException());
        await CancelAsync(() => new ExtractionOutcome { End = ExtractionEnd.Failed });
        Assert.Equal((true, aside.And(aside)), (_gate.Status.IsEnabled, _gate.Status.SetAside));

        // Broken off, which closes the gate by itself.
        _sandbox.Instead = SetsAside(() => throw new InvalidOperationException());
        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);
        Assert.Equal((false, new SetAsideScratch(3, 15)), (_gate.Status.IsEnabled, _gate.Status.SetAside));

        // One more than is allowed closes it, also when nobody waits for the job any more.
        _selfTest.SetAside = new SetAsideScratch(3, 15);
        Assert.True((await _gate.CheckAsync(Cancellation)).IsEnabled);
        await CancelAsync(() => throw new OperationCanceledException());
        Assert.StartsWith("More scratch directories could not be removed", _gate.Status.Reason, StringComparison.Ordinal);

        async Task CancelAsync(Func<ExtractionOutcome> then)
        {
            using var cancel = new CancellationTokenSource();
            var release = new TaskCompletionSource();
            _sandbox.Until = release.Task;
            _sandbox.Instead = SetsAside(then);
            var job = _gate.ExtractAsync(Guid.CreateVersion7(), "text", "txt", Stream.Null, Limits, cancel.Token);
            await UntilAsync(() => _sandbox.Running == 1);
            await cancel.CancelAsync();
            release.SetResult();
            Assert.True(await Record.ExceptionAsync(() => job) is null or OperationCanceledException);
        }
    }

    [Theory]
    [InlineData(ExtractionEnd.Failed)]
    [InlineData(ExtractionEnd.TimedOut)]
    [InlineData(ExtractionEnd.MemoryExceeded)]
    [InlineData(ExtractionEnd.ScratchExceeded)]
    [InlineData(ExtractionEnd.OutputTooLarge)]
    public async Task What_a_child_does_to_its_own_job_closes_nothing(ExtractionEnd end)
    {
        _sandbox.Instead = _ => new ExtractionOutcome { End = end };

        Assert.Equal(end, (await ExtractAsync()).End);

        Assert.True(_gate.Status.IsEnabled);
        Assert.Equal(1, _selfTest.Runs);
    }

    [Theory]
    [InlineData(ProcessPresence.Running, "A child was still running when its job was over.")]
    [InlineData(ProcessPresence.Unknown, "It cannot be told whether the child of a job has gone.")]
    public async Task A_child_that_has_not_gone_with_its_job_closes_the_gate_and_is_ended(ProcessPresence presence, string reason)
    {
        await _gate.CheckAsync(Cancellation);
        _processes.Afterwards = presence;

        Assert.Equal(ExtractionGate.NotExtracted, (await ExtractAsync()).Reason);

        Assert.Equal((false, reason), (_gate.Status.IsEnabled, _gate.Status.Reason));
        Assert.Equal(new ProcessMark(StubSandbox.Child, StubProcesses.Start), Assert.Single(_processes.Ended));

        // As long as it is there, or may be, the gate has nothing tested, however often it is asked.
        await StaysClosedWhileAChildIsThereAsync(_gate);
    }

    [Fact]
    public async Task A_child_whose_start_was_not_seen_has_gone_only_when_its_number_has()
    {
        await _gate.CheckAsync(Cancellation);
        _processes.CanMark = false;
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);

        _processes.Afterwards = ProcessPresence.Running;
        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);
        Assert.Empty(_processes.Ended);
    }

    [Fact]
    public async Task A_child_that_was_seen_to_have_gone_is_not_back_when_a_stranger_has_its_number()
    {
        _sandbox.Configuration = _sandbox.Configuration with { Identities = SandboxIdentities.Fixed("nobody", "somebody") };
        await _gate.CheckAsync(Cancellation);

        // It had gone before its start or its owner could be read, so that it is known by its number alone.
        _processes.CanMark = false;
        _processes.Owner = null;
        Assert.Equal(ExtractionGate.NotSeen, (await ExtractAsync()).Reason);
        _processes.CanMark = true;
        _processes.Owner = "nobody";
        _processes.Strangers.Add(StubSandbox.Child);

        // Neither the next job under the same identity nor a test takes the stranger for it.
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        Assert.True(_gate.Status.IsEnabled);
        _processes.CanMark = false;
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        _processes.Strangers.Add(StubSandbox.Child + 2);
        Assert.True((await _gate.CheckAsync(Cancellation)).IsEnabled);
        Assert.Empty(_processes.Ended);
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("failed")]
    [InlineData("broken off")]
    [InlineData("cancelled")]
    [InlineData("under another name")]
    public async Task A_directory_that_a_job_leaves_without_a_word_closes_the_gate_however_the_job_ends(string how)
    {
        await _gate.CheckAsync(Cancellation);
        _sandbox.MakeDirectory = MakeOwn;
        _sandbox.LeavesDirectories = true;
        using var cancel = new CancellationTokenSource();
        _sandbox.Instead = job =>
        {
            switch (how)
            {
                case "broken off":
                    throw new InvalidOperationException();
                case "cancelled":
                    cancel.Cancel();
                    throw new OperationCanceledException();
                case "under another name":
                    Directory.Move(OwnOf(job), Path.Combine(_directories.Value.FullName, "set-aside-" + job.Id.ToString("N")));
                    break;
            }

            return new ExtractionOutcome { End = how == "failed" ? ExtractionEnd.Failed : ExtractionEnd.Completed };
        };

        var run = _gate.ExtractAsync(Guid.CreateVersion7(), "text", "txt", Stream.Null, Limits, cancel.Token);
        if (how == "cancelled")
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        }
        else
        {
            Assert.Equal((ExtractionEnd.NotRun, ExtractionGate.NotExtracted), ((await run).End, (await run).Reason));
        }

        Assert.Equal((false, LeftBehind), (_gate.Status.IsEnabled, _gate.Status.Reason));
    }

    [Fact]
    public async Task A_directory_that_the_sandbox_said_it_set_aside_is_counted_once_and_no_reason_to_close()
    {
        await _gate.CheckAsync(Cancellation);
        _sandbox.MakeDirectory = MakeOwn;
        _sandbox.LeavesDirectories = true;
        _sandbox.Instead = SetsAside(() => new ExtractionOutcome { End = ExtractionEnd.Completed });

        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        Assert.Equal((true, new SetAsideScratch(1, 5)), (_gate.Status.IsEnabled, _gate.Status.SetAside));
    }

    [Fact]
    public async Task What_a_job_leaves_that_was_given_up_is_looked_for_when_the_sandbox_returns()
    {
        await using var gate = Gate(TimeSpan.FromMilliseconds(100), TimeProvider.System, clearing: TimeSpan.FromMilliseconds(100));
        await gate.CheckAsync(Cancellation);
        var release = new TaskCompletionSource();
        _sandbox.Until = release.Task;
        _sandbox.MakeDirectory = MakeOwn;
        _sandbox.LeavesDirectories = true;

        // It may still be clearing.
        Assert.Equal(ExtractionGate.NotClearedInTime, (await ExtractAsync(gate, TimeSpan.FromMilliseconds(100))).Reason);
        Assert.True(gate.Status.IsEnabled);

        release.SetResult();
        await UntilAsync(() => !gate.Status.IsEnabled);
        Assert.Equal(LeftBehind, gate.Status.Reason);
    }

    [Fact]
    public async Task A_directory_that_the_next_job_made_anew_is_not_left_by_the_last()
    {
        await _gate.CheckAsync(Cancellation);
        var slot = Path.Combine(_directories.Value.FullName, "slot");
        _sandbox.MakeDirectory = (_, _) => Directory.CreateDirectory(slot).FullName;

        // The next job is given the place as the first returns, and its child has not started yet.
        var starts = new TaskCompletionSource();
        var ends = new TaskCompletionSource();
        Task<ExtractionOutcome>? next = null;
        _sandbox.Instead = _ =>
        {
            _sandbox.Instead = null;
            _sandbox.BeforeStart = starts.Task;
            _sandbox.Until = ends.Task;
            next = ExtractAsync();
            SpinWait.SpinUntil(() => _sandbox.Waiting == 1, TimeSpan.FromSeconds(20));
            Directory.CreateDirectory(slot);
            return new ExtractionOutcome { End = ExtractionEnd.Completed };
        };
        var first = ExtractAsync();
        await Task.Delay(100, Cancellation);
        var hasWaited = !first.IsCompleted;
        starts.SetResult();
        var end = (await first).End;
        var isEnabled = _gate.Status.IsEnabled;

        // And with nobody after it, it is what the job left.
        _sandbox.LeavesDirectories = true;
        ends.SetResult();
        var nextEnd = (await next!).End;
        Assert.Equal((true, ExtractionEnd.Completed, true), (hasWaited, end, isEnabled));
        Assert.Equal(ExtractionEnd.NotRun, nextEnd);
        Assert.Equal(LeftBehind, _gate.Status.Reason);
    }

    [Fact]
    public async Task An_identity_is_free_only_when_the_directory_of_its_last_job_has_been_cleared()
    {
        _sandbox.Configuration = _sandbox.Configuration with { Identities = SandboxIdentities.Fixed("one", "two") };
        await _gate.CheckAsync(Cancellation);

        // Both jobs run as the same, and the child of whichever is first has gone when the other starts.
        _sandbox.Identity = _ => "one";
        _processes.Owner = "one";
        _sandbox.MakeDirectory = (_, child) => Directory.CreateDirectory(Path.Combine(_directories.Value.FullName, $"job-{child}")).FullName;

        // Cleared first, or said to be out of reach.
        _sandbox.WhileClearing = (_, directory) => Directory.Delete(directory);
        Assert.All(await RunTwoAsync(), o => Assert.Equal(ExtractionEnd.Completed, o.End));
        _sandbox.WhileClearing = (job, _) => job.SetAside!(new SetAsideScratch(1, 0));
        Assert.All(await RunTwoAsync(), o => Assert.Equal(ExtractionEnd.Completed, o.End));

        // The place of a slot: cleared, and made anew for the second job before its child starts.
        _sandbox.WhileClearing = (_, directory) => Directory.Delete(directory);
        _sandbox.MakeDirectory = (_, _) => Directory.CreateDirectory(Path.Combine(_directories.Value.FullName, "slot")).FullName;
        Assert.All(await RunTwoAsync(), o => Assert.Equal(ExtractionEnd.Completed, o.End));
        Assert.True(_gate.Status.IsEnabled);

        // Freed first, and cleared then.
        _sandbox.WhileClearing = null;
        _sandbox.MakeDirectory = (_, child) => Directory.CreateDirectory(Path.Combine(_directories.Value.FullName, $"job-{child}")).FullName;
        Assert.All(await RunTwoAsync(), o => Assert.Equal(ExtractionEnd.NotRun, o.End));
        Assert.Equal("A job was given the identity of another before the directory of that one had been cleared.", _gate.Status.Reason);

        // One after the other is as it should be.
        await _gate.CheckAsync(Cancellation);
        _sandbox.Until = Task.CompletedTask;
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);

        async Task<ExtractionOutcome[]> RunTwoAsync()
        {
            var release = new TaskCompletionSource();
            _sandbox.Until = release.Task;
            var first = ExtractAsync();
            await UntilAsync(() => _sandbox.Running == 1);
            var jobs = new[] { first, ExtractAsync() };
            await UntilAsync(() => _sandbox.Running == 2);
            release.SetResult();
            return await Task.WhenAll(jobs);
        }
    }

    [Fact]
    public async Task A_child_that_ran_as_another_than_the_sandbox_says_closes_the_gate()
    {
        await _gate.CheckAsync(Cancellation);
        _processes.Owner = "somebody";
        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);
        Assert.Equal("The sandbox named another identity for a job than the one its child ran as.", _gate.Status.Reason);
    }

    [Fact]
    public async Task A_child_that_ran_as_nobody_the_configuration_names_closes_the_gate()
    {
        await _gate.CheckAsync(Cancellation);
        _processes.Owner = "somebody";
        _sandbox.Identity = _ => "somebody";
        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);
        Assert.Equal("The child of a job ran as an identity that the configuration of the sandbox does not name.", _gate.Status.Reason);
    }

    [Fact]
    public async Task Whom_a_child_runs_as_has_to_be_read_and_one_that_had_gone_before_ends_its_own_job_alone()
    {
        await _gate.CheckAsync(Cancellation);
        _processes.Owner = null;
        var outcome = await ExtractAsync();
        Assert.Equal((ExtractionEnd.GivenUp, ExtractionGate.NotSeen), (outcome.End, outcome.Reason));
        Assert.True(_gate.Status.IsEnabled);

        // It is there and cannot be asked, and has gone when its job returns.
        _processes.Afterwards = ProcessPresence.Running;
        _sandbox.Instead = _ =>
        {
            _processes.Afterwards = ProcessPresence.Gone;
            return new ExtractionOutcome { End = ExtractionEnd.Completed };
        };
        Assert.Equal((ExtractionEnd.NotRun, ExtractionGate.NotExtracted), ((outcome = await ExtractAsync()).End, outcome.Reason));
        Assert.Equal("It cannot be read whom the child of a job runs as.", _gate.Status.Reason);
    }

    [Fact]
    public async Task Where_every_job_has_an_identity_of_its_own_none_is_the_workers_or_that_of_another_job()
    {
        _sandbox.Configuration = _sandbox.Configuration with { Identities = SandboxIdentities.OneForEachJob };
        _sandbox.Identity = child => $"account {child}";
        _processes.OwnerOfChild = child => $"account {child}";
        Assert.All(await RunTwoAsync(), o => Assert.Equal(ExtractionEnd.Completed, o.End));
        Assert.True(_gate.Status.IsEnabled);

        // One after the other they may have the same: nobody is there any more.
        _sandbox.Identity = _ => "account";
        _processes.OwnerOfChild = _ => "account";
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);
        Assert.All(await RunTwoAsync(), o => Assert.Equal(ExtractionEnd.NotRun, o.End));
        Assert.Equal("Two jobs ran at once as one identity, where each has one of its own.", _gate.Status.Reason);

        await _gate.CheckAsync(Cancellation);
        _sandbox.Identity = _ => StubProcesses.Worker;
        _processes.OwnerOfChild = _ => StubProcesses.Worker;
        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);
        Assert.Equal("The child of a job ran as the worker itself.", _gate.Status.Reason);

        async Task<ExtractionOutcome[]> RunTwoAsync()
        {
            var release = new TaskCompletionSource();
            _sandbox.Until = release.Task;
            _processes.Afterwards = ProcessPresence.Running;
            var jobs = new[] { ExtractAsync(), ExtractAsync() };
            await UntilAsync(() => _sandbox.Running == 2);
            _processes.Afterwards = ProcessPresence.Gone;
            release.SetResult();
            return await Task.WhenAll(jobs);
        }
    }

    [Fact]
    public async Task Of_several_fixed_identities_one_is_used_by_one_job_at_a_time()
    {
        _sandbox.Configuration = _sandbox.Configuration with { Identities = SandboxIdentities.Fixed("one", "two") };
        await _gate.CheckAsync(Cancellation);
        _sandbox.Identity = child => child % 2 == 0 ? "one" : "two";
        _processes.OwnerOfChild = _sandbox.Identity;
        Assert.All(await RunTwoAsync(ProcessPresence.Running), o => Assert.Equal(ExtractionEnd.Completed, o.End));

        // The first child has gone and its job has not returned: the identity is free again.
        _sandbox.Identity = _ => "one";
        _processes.OwnerOfChild = _sandbox.Identity;
        Assert.All(await RunTwoAsync(ProcessPresence.Gone), o => Assert.Equal(ExtractionEnd.Completed, o.End));
        Assert.True(_gate.Status.IsEnabled);

        Assert.All(await RunTwoAsync(ProcessPresence.Running), o => Assert.Equal(ExtractionEnd.NotRun, o.End));
        Assert.Equal("Two jobs ran at once as one of the identities of the sandbox, which they have to take turns with.", _gate.Status.Reason);

        // Where all jobs run as one, nobody takes turns.
        _sandbox.Configuration = _sandbox.Configuration with { Identities = SandboxIdentities.Fixed("one") };
        await _gate.CheckAsync(Cancellation);
        Assert.All(await RunTwoAsync(ProcessPresence.Running), o => Assert.Equal(ExtractionEnd.Completed, o.End));

        async Task<ExtractionOutcome[]> RunTwoAsync(ProcessPresence whileRunning)
        {
            var release = new TaskCompletionSource();
            _sandbox.Until = release.Task;
            _processes.Afterwards = whileRunning;
            var jobs = new[] { ExtractAsync(), ExtractAsync() };
            await UntilAsync(() => _sandbox.Running == 2);
            _processes.Afterwards = ProcessPresence.Gone;
            release.SetResult();
            return await Task.WhenAll(jobs);
        }
    }

    [Fact]
    public async Task A_sandbox_that_does_not_say_what_it_started_for_a_job_closes_the_gate()
    {
        await _gate.CheckAsync(Cancellation);
        _sandbox.IsSilent = true;
        _sandbox.Instead = _ => new ExtractionOutcome { End = ExtractionEnd.InputTooLarge };
        Assert.Equal(ExtractionEnd.InputTooLarge, (await ExtractAsync()).End);
        Assert.True(_gate.Status.IsEnabled);

        _sandbox.Instead = null;
        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);
        Assert.Equal("The sandbox did not say which process it started for a job.", _gate.Status.Reason);
    }

    [Fact]
    public async Task A_sandbox_that_does_not_return_from_a_job_closes_the_gate_and_holds_up_nobody()
    {
        await using var gate = Gate(TimeSpan.FromMilliseconds(200), TimeProvider.System);
        await gate.CheckAsync(Cancellation);
        var release = new TaskCompletionSource();
        _sandbox.Until = release.Task;
        _processes.Afterwards = ProcessPresence.Running;

        var outcome = await gate.ExtractAsync(
            Guid.CreateVersion7(), "text", "txt", Stream.Null, Limits with { WallClock = TimeSpan.FromMilliseconds(100) }, Cancellation);

        Assert.Equal((ExtractionEnd.NotRun, ExtractionGate.NotExtracted), (outcome.End, outcome.Reason));
        Assert.Equal("A child was still running after its job's time limit.", gate.Status.Reason);
        Assert.NotEmpty(_processes.Ended);
        Assert.True(_sandbox.WasCancelled);

        // While that job is out no test can run alone. It says so and does not wait.
        var refused = await gate.CheckAsync(Cancellation).WaitAsync(TimeSpan.FromSeconds(20), Cancellation);
        Assert.Equal(StillOut, refused.Reason);
        Assert.NotNull(refused.NextCheck);
        Assert.Equal(1, _selfTest.Runs);

        release.SetResult();
        await UntilAsync(() => _sandbox.Running == 0);
        await Task.Delay(100, Cancellation);
        await StaysClosedWhileAChildIsThereAsync(gate);
        Assert.True((await gate.CheckAsync(Cancellation)).IsEnabled);
    }

    [Fact]
    public async Task A_job_that_is_cancelled_is_waited_for_and_closes_nothing()
    {
        await _gate.CheckAsync(Cancellation);
        using var cancel = new CancellationTokenSource();
        _sandbox.Until = Task.Delay(Timeout.Infinite, _sandbox.GivenUp);
        var job = _gate.ExtractAsync(Guid.CreateVersion7(), "text", "txt", Stream.Null, Limits, cancel.Token);
        await UntilAsync(() => _sandbox.Running == 1);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job);
        Assert.True(_sandbox.WasCancelled);
        Assert.True(_gate.Status.IsEnabled);
    }

    [Fact]
    public async Task The_child_of_a_cancelled_job_is_looked_for_like_any_other()
    {
        await _gate.CheckAsync(Cancellation);
        using var cancel = new CancellationTokenSource();
        _sandbox.Until = Task.Delay(Timeout.Infinite, _sandbox.GivenUp);
        _processes.Afterwards = ProcessPresence.Running;
        var job = _gate.ExtractAsync(Guid.CreateVersion7(), "text", "txt", Stream.Null, Limits, cancel.Token);
        await UntilAsync(() => _sandbox.Running == 1);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job);
        Assert.Equal((false, "A child was still running when its job was over."), (_gate.Status.IsEnabled, _gate.Status.Reason));
        Assert.NotEmpty(_processes.Ended);
        await StaysClosedWhileAChildIsThereAsync(_gate);
    }

    [Fact]
    public async Task A_child_that_starts_when_its_job_was_given_up_already_is_looked_for_too()
    {
        await using var gate = Gate(TimeSpan.FromMilliseconds(100), TimeProvider.System, beforeStart: TimeSpan.FromMilliseconds(100));
        await gate.CheckAsync(Cancellation);
        var release = new TaskCompletionSource();
        _sandbox.BeforeStart = release.Task;
        _processes.Afterwards = ProcessPresence.Running;

        Assert.Equal(ExtractionGate.NotExtracted, (await ExtractAsync(gate)).Reason);
        Assert.Equal(
            "The sandbox did not return from a job that it had not started. Unless it still does, extraction stays off until the worker is started again.",
            gate.Status.Reason);
        Assert.Equal(StillOut, (await gate.CheckAsync(Cancellation)).Reason);

        // Now it starts the child after all, and returns.
        release.SetResult();
        await UntilAsync(() => !_sandbox.Ran.IsEmpty);
        await Task.Delay(100, Cancellation);
        await StaysClosedWhileAChildIsThereAsync(gate);
    }

    [Fact]
    public async Task What_comes_before_the_start_of_a_child_does_not_count_against_it()
    {
        await using var gate = Gate(TimeSpan.FromMilliseconds(200), TimeProvider.System);
        await gate.CheckAsync(Cancellation);

        // Longer than the child and the grace together.
        _sandbox.BeforeStart = Task.Delay(TimeSpan.FromSeconds(1), Cancellation);

        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync(gate, TimeSpan.FromMilliseconds(100))).End);
        Assert.True(gate.Status.IsEnabled);
        Assert.False(_sandbox.WasCancelled);
    }

    [Fact]
    public async Task A_job_that_is_not_started_in_time_is_given_up_and_closes_nothing()
    {
        await using var gate = Gate(TimeSpan.FromSeconds(20), TimeProvider.System, beforeStart: TimeSpan.FromMilliseconds(100));
        await gate.CheckAsync(Cancellation);
        _sandbox.BeforeStart = Task.Delay(Timeout.Infinite, _sandbox.GivenUp);

        var outcome = await ExtractAsync(gate);

        Assert.Equal((ExtractionEnd.GivenUp, ExtractionGate.NotStartedInTime), (outcome.End, outcome.Reason));
        Assert.True(_sandbox.WasCancelled);
        Assert.True(gate.Status.IsEnabled);
    }

    [Fact]
    public async Task A_job_that_is_not_cleared_away_in_time_is_given_up_and_closes_nothing()
    {
        await using var gate = Gate(TimeSpan.FromMilliseconds(100), TimeProvider.System, clearing: TimeSpan.FromMilliseconds(100));
        await gate.CheckAsync(Cancellation);
        var release = new TaskCompletionSource();
        _sandbox.Until = release.Task;

        // Its child has gone.
        var outcome = await ExtractAsync(gate, TimeSpan.FromMilliseconds(100));

        Assert.Equal((ExtractionEnd.GivenUp, ExtractionGate.NotClearedInTime), (outcome.End, outcome.Reason));
        Assert.True(gate.Status.IsEnabled);
        _sandbox.Until = Task.CompletedTask;
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync(gate)).End);

        // But nothing can be tested while the sandbox may still be clearing.
        Assert.Equal(StillOut, (await gate.CheckAsync(Cancellation)).Reason);
        release.SetResult();
    }

    [Fact]
    public async Task A_sandbox_may_take_its_time_to_clear_a_job_away()
    {
        await using var gate = Gate(TimeSpan.FromMilliseconds(100), TimeProvider.System);
        await gate.CheckAsync(Cancellation);
        _sandbox.Until = Task.Delay(TimeSpan.FromSeconds(1), Cancellation);

        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync(gate, TimeSpan.FromMilliseconds(100))).End);
        Assert.True(gate.Status.IsEnabled);
    }

    [Fact]
    public async Task A_sandbox_that_gives_a_job_up_itself_before_a_child_started_closes_nothing()
    {
        await _gate.CheckAsync(Cancellation);
        _sandbox.IsSilent = true;
        _sandbox.Instead = _ => new ExtractionOutcome { End = ExtractionEnd.GivenUp, Reason = "no slot" };

        Assert.Equal("no slot", (await ExtractAsync()).Reason);
        Assert.True(_gate.Status.IsEnabled);
    }

    [Fact]
    public async Task An_input_is_not_read_any_more_when_its_job_has_been_given_up()
    {
        await _gate.CheckAsync(Cancellation);
        ExtractionJob? given = null;
        _sandbox.Instead = job =>
        {
            given = job;
            return new ExtractionOutcome { End = ExtractionEnd.Completed };
        };

        await ExtractAsync(new MemoryStream([1, 2, 3]));

        Assert.Throws<ObjectDisposedException>(() => given!.Input.ReadByte());
    }

    [Fact]
    public Task A_job_with_a_name_that_is_no_token_is_the_callers_mistake() =>
        Assert.ThrowsAsync<ArgumentException>(() => _gate.ExtractAsync(Guid.Empty, "../text", "txt", Stream.Null, Limits, Cancellation));

    public async ValueTask DisposeAsync()
    {
        _sandbox.Dispose();
        await _gate.DisposeAsync();
        if (_directories.IsValueCreated)
        {
            _directories.Value.Delete(recursive: true);
        }
    }

    private static SandboxConfiguration Named(string name) => TestConfiguration.Of(name);

    private static async Task UntilAsync(Func<bool> isSo)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (!isSo())
        {
            await Task.Delay(10, limit.Token);
        }
    }

    private string OwnOf(ExtractionJob job) => Path.Combine(_directories.Value.FullName, job.Id.ToString("N"));

    private string MakeOwn(ExtractionJob job, int child) => Directory.CreateDirectory(OwnOf(job)).FullName;

    private static Func<ExtractionJob, ExtractionOutcome> SetsAside(Func<ExtractionOutcome> then) => job =>
    {
        job.SetAside!(new SetAsideScratch(1, 5));
        return then();
    };

    /// <summary>Asks for a test while the process of a child is there, and then when it has gone.</summary>
    private async Task StaysClosedWhileAChildIsThereAsync(ExtractionGate gate)
    {
        var runs = _selfTest.Runs;
        var ended = _processes.Ended.Count;
        for (var i = 0; i < 2; i++)
        {
            var status = await gate.CheckAsync(Cancellation);
            Assert.False(status.IsEnabled);
            Assert.StartsWith("A child of an earlier job is still running. Nothing is tested and extraction stays off until it has gone;", status.Reason, StringComparison.Ordinal);
            Assert.NotNull(status.NextCheck);
        }

        Assert.Equal(runs, _selfTest.Runs);
        Assert.True(_processes.Ended.Count > ended);
        _processes.Afterwards = ProcessPresence.Gone;
        Assert.True((await gate.CheckAsync(Cancellation)).IsEnabled);
    }

    private ExtractionGate Gate(TimeSpan grace, TimeProvider? time = null, TimeSpan? beforeStart = null, TimeSpan? clearing = null) =>
        new(_sandbox, _selfTest, SandboxTestPlace.Programs.Product, _processes, _network, time ?? _time)
        {
            Grace = grace,
            MostBeforeStart = beforeStart ?? TimeSpan.FromMinutes(1),
            MostClearing = clearing ?? TimeSpan.FromMinutes(1),
        };

    private static Task<ExtractionOutcome> ExtractAsync(ExtractionGate gate, TimeSpan? wallClock = null) => gate.ExtractAsync(
        Guid.CreateVersion7(), "text", "txt", Stream.Null, Limits with { WallClock = wallClock ?? Limits.WallClock }, Cancellation);

    private Task<ExtractionOutcome> ExtractAsync(Stream? input = null) =>
        _gate.ExtractAsync(Guid.CreateVersion7(), "text", "txt", input ?? Stream.Null, Limits, Cancellation);

    private sealed class StubSandbox : IExtractionSandbox, IDisposable
    {
        // Beyond every number that a process has.
        public const int Child = 2_000_000_000;

        private readonly CancellationTokenSource _givenUp = new();
        private int _children;
        private int _running;
        private int _waiting;

        /// <summary>Cancelled with the first job that is.</summary>
        public CancellationToken GivenUp => _givenUp.Token;

        public bool WasCancelled => _givenUp.IsCancellationRequested;

        /// <summary>True for a sandbox that names no child.</summary>
        public bool IsSilent { get; set; }

        public SandboxConfiguration Configuration
        {
            get => ConfigurationFailure is null ? field : throw ConfigurationFailure;
            set;
        } = Named("one");

        public Exception? ConfigurationFailure { get; set; }

        public Action? BeforeRunning { get; set; }

        public Func<ExtractionJob, ExtractionOutcome>? Instead { get; set; }

        /// <summary>What the sandbox says of whom a child runs as.</summary>
        public Func<int, string> Identity { get; set; } = _ => "nobody";

        /// <summary>Makes the scratch directory of a job, by the number of its child. Without it there is none.</summary>
        public Func<ExtractionJob, int, string>? MakeDirectory { get; set; }

        /// <summary>What becomes of the directory while the job has not returned yet and its child may have gone.</summary>
        public Action<ExtractionJob, string>? WhileClearing { get; set; }

        /// <summary>True for a sandbox that leaves the directories where they are.</summary>
        public bool LeavesDirectories { get; set; }

        /// <summary>What it waits for before it starts a child.</summary>
        public Task BeforeStart { get; set; } = Task.CompletedTask;

        public Task Until { get; set; } = Task.CompletedTask;

        public int Running => _running;

        /// <summary>The jobs whose child has not started.</summary>
        public int Waiting => _waiting;

        public System.Collections.Concurrent.ConcurrentQueue<ExtractionJob> Ran { get; } = [];

        public Task<SandboxReadiness> PrepareAsync(CancellationToken cancellationToken) => Task.FromResult(SandboxReadiness.Ready);

        public async Task<ExtractionOutcome> RunAsync(ExtractionJob job, CancellationToken cancellationToken)
        {
            BeforeRunning?.Invoke();
            if (ConfigurationFailure is not null || job.Configuration != Configuration)
            {
                return ExtractionOutcome.NotRun("another configuration");
            }

            await using var given = cancellationToken.Register(_givenUp.Cancel);
            Interlocked.Increment(ref _waiting);
            await BeforeStart;
            Interlocked.Decrement(ref _waiting);
            var directory = "scratch";
            if (!IsSilent)
            {
                var child = Child + Interlocked.Increment(ref _children) - 1;
                job.Started?.Invoke(new StartedChild(child, directory = MakeDirectory?.Invoke(job, child) ?? directory, Identity(child)));
                WhileClearing?.Invoke(job, directory);
            }

            Interlocked.Increment(ref _running);
            try
            {
                await Until;
            }
            finally
            {
                if (!LeavesDirectories && System.IO.Directory.Exists(directory))
                {
                    System.IO.Directory.Delete(directory);
                }

                Interlocked.Decrement(ref _running);
            }

            Ran.Enqueue(job);
            return Instead?.Invoke(job) ?? new ExtractionOutcome { End = ExtractionEnd.Completed };
        }

        public void Dispose() => _givenUp.Dispose();
    }

    private sealed class StubProcesses : IProcessTable
    {
        public const long Start = 5;
        public const string Worker = "the worker";

        public ProcessPresence Afterwards { get; set; } = ProcessPresence.Gone;

        public bool CanMark { get; set; } = true;

        public System.Collections.Concurrent.ConcurrentQueue<ProcessMark> Ended { get; } = [];

        public ProcessMark? Mark(int id) => CanMark ? new ProcessMark(id, Start) : null;

        public string? Owner { get; set; } = "nobody";

        /// <summary>The same where each child has another.</summary>
        public Func<int, string>? OwnerOfChild { get; set; }

        public string? OwnerOf(int id) => id == Environment.ProcessId ? Worker : OwnerOfChild?.Invoke(id) ?? Owner;

        public ProcessPresence Find(ProcessMark process) => Afterwards;

        /// <summary>The numbers that other processes have by now.</summary>
        public HashSet<int> Strangers { get; } = [];

        public ProcessPresence Find(int id) => Strangers.Contains(id) ? ProcessPresence.Running : Afterwards;

        public ProcessPresence FindByStart(ExtractionProgram program, ProcessMark process) => Afterwards;

        public void End(ExtractionProgram program, ProcessMark process) => Ended.Enqueue(process);
    }

    private sealed class StubSelfTest : ISandboxSelfTest
    {
        public int Runs { get; private set; }

        public string? Failure { get; set; }

        public SetAsideScratch SetAside { get; set; } = SetAsideScratch.None;

        public Task Until { get; set; } = Task.CompletedTask;

        public Action? During { get; set; }

        public async Task<SelfTestResult> RunAsync(IExtractionSandbox sandbox, CancellationToken cancellationToken)
        {
            Runs++;
            await Task.Yield();
            During?.Invoke();
            await Until.WaitAsync(cancellationToken);
            return new SelfTestResult(SandboxAttempts.All.Select(a => new AttemptResult(a, AttemptVerdict.Refused, "-")), Failure) { SetAside = SetAside };
        }
    }

    private sealed class Unreadable : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("the blob is gone");
    }
}
