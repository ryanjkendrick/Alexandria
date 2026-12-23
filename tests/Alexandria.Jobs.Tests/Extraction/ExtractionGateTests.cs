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

    private readonly StubSandbox _sandbox = new();
    private readonly StubSelfTest _selfTest = new();
    private readonly MadeUpNetwork _network = new();
    private readonly ManualTime _time = new();
    private readonly StubProcesses _processes = new();
    private readonly ExtractionGate _gate;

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

        _sandbox.Instead = _ => new ExtractionOutcome { End = ExtractionEnd.Completed, SetAside = new SetAsideScratch(1, 5) };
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
        _selfTest.SetAside = SetAsideScratch.None;
        Assert.Equal((true, SetAsideScratch.None), ((await _gate.CheckAsync(Cancellation)).IsEnabled, _gate.Status.SetAside));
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
    [InlineData(ProcessPresence.Running, "A child was still running when its job had returned.")]
    [InlineData(ProcessPresence.Unknown, "It cannot be told whether the child of a job has gone.")]
    public async Task A_child_that_has_not_gone_with_its_job_closes_the_gate_and_is_ended(ProcessPresence presence, string reason)
    {
        await _gate.CheckAsync(Cancellation);
        _processes.Afterwards = presence;

        Assert.Equal(ExtractionGate.NotExtracted, (await ExtractAsync()).Reason);

        Assert.Equal((false, reason), (_gate.Status.IsEnabled, _gate.Status.Reason));
        Assert.Equal(new ProcessMark(StubSandbox.Child, StubProcesses.Start), Assert.Single(_processes.Ended));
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
    public async Task A_child_that_ran_as_another_than_the_sandbox_says_closes_the_gate()
    {
        // Where the system does not say, there is nothing to compare.
        _processes.Owner = null;
        Assert.Equal(ExtractionEnd.Completed, (await ExtractAsync()).End);

        _processes.Owner = "somebody";
        Assert.Equal(ExtractionEnd.NotRun, (await ExtractAsync()).End);
        Assert.Equal("The sandbox named another identity for a job than the one its child ran as.", _gate.Status.Reason);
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
        Assert.Equal("The sandbox did not return within a job's time limit.", gate.Status.Reason);
        Assert.Single(_processes.Ended);
        Assert.True(_sandbox.WasCancelled);

        // While that job is out no test can run alone. It says so and does not wait.
        var refused = await gate.CheckAsync(Cancellation).WaitAsync(TimeSpan.FromSeconds(20), Cancellation);
        Assert.Equal("The sandbox has still not returned from a job that was given up.", refused.Reason);
        Assert.NotNull(refused.NextCheck);
        Assert.Equal(1, _selfTest.Runs);

        release.SetResult();
        await UntilAsync(() => _sandbox.Running == 0);
        await Task.Delay(100, Cancellation);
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

    private ExtractionGate Gate(TimeSpan grace, TimeProvider? time = null) =>
        new(_sandbox, _selfTest, SandboxTestPlace.Programs.Product, _processes, _network, time ?? _time) { Grace = grace };

    private Task<ExtractionOutcome> ExtractAsync(Stream? input = null) =>
        _gate.ExtractAsync(Guid.CreateVersion7(), "text", "txt", input ?? Stream.Null, Limits, Cancellation);

    private sealed class StubSandbox : IExtractionSandbox, IDisposable
    {
        public const int Child = 4711;

        private readonly CancellationTokenSource _givenUp = new();
        private int _running;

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

        public Task Until { get; set; } = Task.CompletedTask;

        public int Running => _running;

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
            if (!IsSilent)
            {
                job.Started?.Invoke(new StartedChild(Child, "scratch", "nobody"));
            }

            Interlocked.Increment(ref _running);
            try
            {
                await Until;
            }
            finally
            {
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

        public ProcessPresence Afterwards { get; set; } = ProcessPresence.Gone;

        public bool CanMark { get; set; } = true;

        public System.Collections.Concurrent.ConcurrentQueue<ProcessMark> Ended { get; } = [];

        public ProcessMark? Mark(int id) => CanMark ? new ProcessMark(id, Start) : null;

        public string? Owner { get; set; } = "nobody";

        public string? OwnerOf(int id) => Owner;

        public ProcessPresence Find(ProcessMark process) => Afterwards;

        public ProcessPresence Find(int id) => Afterwards;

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
