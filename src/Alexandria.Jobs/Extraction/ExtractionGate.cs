using System.Net;
using Alexandria.Core.Extraction;

namespace Alexandria.Jobs.Extraction;

/// <summary>Whether extraction runs on this machine and, when it does not, why: for the administrator.</summary>
/// <param name="IsEnabled">True when jobs are run.</param>
/// <param name="Reason">In words.</param>
public sealed record ExtractionStatus(bool IsEnabled, string Reason)
{
    /// <summary>What earlier jobs left that could not be removed and is set aside. It needs an administrator.</summary>
    public SetAsideScratch SetAside { get; init; } = SetAsideScratch.None;

    /// <summary>When a sandbox that was refused is tested again; null when it was not refused.</summary>
    public DateTimeOffset? NextCheck { get; init; }
}

/// <summary>
/// The one way to an extraction. It lets a job through to the sandbox only while the adversarial self-test
/// has passed for the configuration in effect: the sandbox's own, and the addresses of the machine. Otherwise
/// the job is not run, its outcome says so, and the document stays stored and downloadable. Nothing here, and
/// no setting, runs a job without the sandbox.
/// </summary>
/// <remarks>
/// Jobs run side by side. The self-test runs alone, since it clears away what jobs left; it is the gate's own,
/// and a caller that is cancelled only stops waiting for it. A sandbox that was refused is tested again by the
/// first job, or the first <see cref="CheckIfDueAsync"/>, that comes when a while has passed; the while
/// doubles each time, and starts anew once a job has run.
/// <para>
/// Having passed the test does not end the parent's own look at a sandbox: after every job, a cancelled one
/// and one that was given up included, the gate looks whether the child has gone and ran as whom it may. It closes when that is
/// not so, when a child may still be started, and when more is set aside than the configuration allows. It keeps every
/// child that it did not see go, and has nothing tested while one is there. What a child does to its own job closes
/// nothing, and neither does a sandbox that is slow before a child starts or after it has gone: that is an outcome of the one job.
/// </para>
/// </remarks>
public sealed class ExtractionGate : IAsyncDisposable
{
    /// <summary>What an outcome gives as its reason when the job was not run. The detail is in <see cref="Status"/>, for the administrator alone.</summary>
    public const string NotExtracted = "not extracted: sandbox unavailable";

    /// <summary>The reason of a job that was given up before its child had started. Nothing is wrong with the document.</summary>
    public const string NotStartedInTime = "not extracted: the sandbox did not start the job in time";

    /// <summary>The reason of a job whose child had gone, and from which the sandbox did not return in time.</summary>
    public const string NotClearedInTime = "not extracted: the sandbox did not clear the job away in time";

    /// <summary>The reason of a job whose child had gone before the worker could see whom it ran as.</summary>
    public const string NotSeen = "not extracted: the child had gone before the worker could look at it";

    private const string UntilRestart = "Unless it still does, extraction stays off until the worker is started again.";

    // How often one job may find a configuration that has just changed again before it is given up.
    private const int MostTests = 3;

    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongestDelay = TimeSpan.FromHours(1);

    private readonly IExtractionSandbox _sandbox;
    private readonly ISandboxSelfTest _selfTest;
    private readonly ExtractionProgram _program;
    private readonly StartedChildren _children;
    private readonly IMachineNetwork _network;
    private readonly TimeProvider _time;
    private readonly SharedExclusiveLock _lock = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _changing = new();

    // Jobs that were given up and from which the sandbox has not returned.
    private readonly List<Task> _unreturned = [];

    // Of each job that a sandbox has, ends when its child has started or the job has ended without one.
    private readonly List<Task> _starting = [];
    private Task<ExtractionStatus>? _test;
    private volatile State _state = new(null, new ExtractionStatus(false, "The sandbox has not been tested yet."));
    private SetAsideScratch _setAsideDuringTest = SetAsideScratch.None;
    private int _refusals;
    private int _isDisposed;

    /// <param name="sandbox">The sandbox that is tested and then used: the same one.</param>
    /// <param name="selfTest">The adversarial self-test.</param>
    /// <param name="program">The product's own program, which every job that passes the gate runs.</param>
    /// <param name="processes">Says whether the child of a job has gone.</param>
    /// <param name="network">The machine's addresses, which are part of what was tested.</param>
    /// <param name="time">Says when a refused sandbox is due to be tested again, and how long a job takes.</param>
    public ExtractionGate(
        IExtractionSandbox sandbox,
        ISandboxSelfTest selfTest,
        ExtractionProgram program,
        IProcessTable processes,
        IMachineNetwork network,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentNullException.ThrowIfNull(selfTest);
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(time);
        _sandbox = sandbox;
        _selfTest = selfTest;
        _program = program;
        _children = new StartedChildren(processes);
        _network = network;
        _time = time;
    }

    public ExtractionStatus Status => _state.Status;

    /// <summary>
    /// How long after its time limit, which counts from its start, a child may still be there; and how long the
    /// sandbox may take to return when it was told to give a job up.
    /// </summary>
    public TimeSpan Grace { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How long a job may take before its child starts: it may have to wait for a slot that others use, and its
    /// input is copied. Nothing of that is the child's doing.
    /// </summary>
    public TimeSpan MostBeforeStart { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How long the sandbox may take to clear a job away when its child has gone.</summary>
    public TimeSpan MostClearing { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Runs the self-test now, whatever was found before, once the jobs that are running have ended; or waits
    /// for the one that is running. The worker calls it at start-up, and an administrator may.
    /// </summary>
    public Task<ExtractionStatus> CheckAsync(CancellationToken cancellationToken) => TestOnceAsync(always: true).WaitAsync(cancellationToken);

    /// <summary>
    /// Runs the self-test if there is reason to: nothing was tested, something changed, or a refused sandbox
    /// is due. The worker calls it now and then, so that extraction comes back without a job to ask for it.
    /// </summary>
    public Task<ExtractionStatus> CheckIfDueAsync(CancellationToken cancellationToken) => TestOnceAsync(always: false).WaitAsync(cancellationToken);

    /// <summary>
    /// Runs one job, or does not. What is wrong with <paramref name="input"/> itself is thrown as it is;
    /// everything that goes wrong with the sandbox is an outcome.
    /// </summary>
    public async Task<ExtractionOutcome> ExtractAsync(
        Guid id, string extractor, string format, Stream input, ExtractionLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(limits);
        _ = new ExtractorSelection(extractor, format);
        using var watched = new WatchedInput(input);
        for (var tests = 0; ; tests++)
        {
            using (await _lock.ShareAsync(cancellationToken).ConfigureAwait(false))
            {
                // The state changes only when nobody shares the lock, but for being closed.
                var state = _state;
                if (state.Status.IsEnabled && Covers(state.Tested))
                {
                    var job = new ExtractionJob(id, state.Tested!.Sandbox, _program, extractor, format, watched, limits);
                    var outcome = await RunAsync(job, watched, cancellationToken).ConfigureAwait(false);
                    if (outcome is not null)
                    {
                        return outcome;
                    }
                }
            }

            if (tests == MostTests || !(await CheckIfDueAsync(cancellationToken).ConfigureAwait(false)).IsEnabled)
            {
                return ExtractionOutcome.NotRun(NotExtracted);
            }
        }
    }

    /// <summary>Ends a test that is running, and waits for its end and for the jobs that are running.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
        {
            return;
        }

        await _lifetime.CancelAsync().ConfigureAwait(false);
        Task? test;
        lock (_changing)
        {
            test = _test;
        }

        if (test is not null)
        {
            await test.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        (await _lock.TakeAloneAsync(CancellationToken.None).ConfigureAwait(false)).Dispose();
        _lock.Dispose();
        _lifetime.Dispose();
    }

    /// <summary>The outcome of the job; null when it was not run because what is in effect is no longer what was tested, and it can be tried again.</summary>
    private async Task<ExtractionOutcome?> RunAsync(ExtractionJob job, WatchedInput input, CancellationToken cancellationToken)
    {
        var started = new TaskCompletionSource<WatchedChild>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_changing)
        {
            _starting.RemoveAll(t => t.IsCompleted);
            _starting.Add(Task.WhenAny(started.Task, ended.Task));
        }

        var identities = job.Configuration.Identities;
        var mostSetAside = job.Configuration.MostSetAside;
        job = job with
        {
            Started = c => started.TrySetResult(_children.Add(c, identities)),

            // At once, however the job ends and whether anybody still waits for it.
            SetAside = s =>
            {
                if (s.Directories > 0 && started.Task is { IsCompletedSuccessfully: true, Result: var c })
                {
                    c.IsSetAside = true;
                }

                AddSetAside(s, mostSetAside);
            },
        };
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = giveUp.Token;

        // Not on this thread, so that a sandbox that never comes to its first wait is given up on too.
        var running = Task.Run(() => _sandbox.RunAsync(job, token), CancellationToken.None);
        _ = running.ContinueWith(_ => ended.TrySetResult(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        var hasOutlived = await OutlivesAsync(running, started.Task, job.Limits.WallClock, cancellationToken).ConfigureAwait(false);
        var isInTime = running.IsCompleted;
        if (!isInTime)
        {
            await GiveUpAsync(job.Id, running, started.Task, giveUp).ConfigureAwait(false);
        }

        // Whatever became of the job, its child is looked at, and ended if it is there.
        var child = started.Task.IsCompletedSuccessfully ? await started.Task.ConfigureAwait(false) : null;
        var fault = child is null ? null : FaultOf(child);
        fault = hasOutlived ? "A child was still running after its job's time limit."
            : fault is null && child is null && !running.IsCompleted ? $"The sandbox did not return from a job that it had not started. {UntilRestart}"
            : fault;
        if (child is not null && running.IsCompleted)
        {
            fault ??= await LeftByAsync(job.Id, child, cancellationToken).ConfigureAwait(false);
            child.IsOver = true;
        }

        if (fault is not null)
        {
            Close(fault);
        }

        if (!isInTime || !running.IsCompletedSuccessfully)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (!isInTime)
        {
            return fault is not null ? ExtractionOutcome.NotRun(NotExtracted) : GivenUp(child is null ? NotStartedInTime : NotClearedInTime);
        }

        ExtractionOutcome outcome;
        try
        {
            outcome = await running.ConfigureAwait(false);
        }
        catch (Exception e)
        {
            input.ThrowIfFailed();

            // The type alone: a message may name a path, and this text is shown.
            Close($"The sandbox broke off a job ({e.GetType().Name}).");
            return ExtractionOutcome.NotRun(NotExtracted);
        }

        if (outcome.End == ExtractionEnd.NotRun)
        {
            if (fault is null && !input.WasRead && !Covers(_state.Tested))
            {
                return null;
            }

            // The sandbox could be built when it was tested and cannot be now. The next job is not sent to find
            // out again; the next check does.
            Close($"The sandbox could not be built for a job: {outcome.Reason}");
            return ExtractionOutcome.NotRun(NotExtracted);
        }

        if (fault is not null)
        {
            return ExtractionOutcome.NotRun(NotExtracted);
        }

        // Only a job that ended before its child started has none. For every other the sandbox has to say which it was.
        if (child is null && outcome.End is not (ExtractionEnd.InputTooLarge or ExtractionEnd.GivenUp))
        {
            Close("The sandbox did not say which process it started for a job.");
            return ExtractionOutcome.NotRun(NotExtracted);
        }

        if (child is { Owner: null })
        {
            return GivenUp(NotSeen);
        }

        // A gate that closed meanwhile, for this job or another, keeps count of how often it did.
        if (_state.Status.IsEnabled)
        {
            Interlocked.Exchange(ref _refusals, 0);
        }

        return outcome;
    }

    private static ExtractionOutcome GivenUp(string reason) => new() { End = ExtractionEnd.GivenUp, Reason = reason };

    /// <summary>
    /// Waits for a job no longer than each part of it may take: what comes before the child, the child from its
    /// start, and the clearing away. Returns true when it was the child that took longer.
    /// </summary>
    private async Task<bool> OutlivesAsync(Task running, Task<WatchedChild> started, TimeSpan wallClock, CancellationToken cancellationToken)
    {
        if (!await IsDoneAsync(Task.WhenAny(running, started), MostBeforeStart, cancellationToken).ConfigureAwait(false)
            || running.IsCompleted
            || await IsDoneAsync(running, wallClock + Grace, cancellationToken).ConfigureAwait(false)
            || cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        if (_children.Look(await started.ConfigureAwait(false)) != ProcessPresence.Gone)
        {
            return true;
        }

        await IsDoneAsync(running, MostClearing, cancellationToken).ConfigureAwait(false);
        return false;
    }

    private async Task<bool> IsDoneAsync(Task task, TimeSpan most, CancellationToken cancellationToken)
    {
        await task.WaitAsync(most, _time, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return task.IsCompleted;
    }

    /// <summary>Tells the sandbox to give the job up, and waits for it once more. One that still does not return is kept in mind.</summary>
    private async Task GiveUpAsync(Guid id, Task running, Task<WatchedChild> started, CancellationTokenSource giveUp)
    {
        await giveUp.CancelAsync().ConfigureAwait(false);
        if (await IsDoneAsync(running, Grace, CancellationToken.None).ConfigureAwait(false))
        {
            return;
        }

        _ = running.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        lock (_changing)
        {
            _unreturned.Add(LookWhenDoneAsync(id, running, started));
        }
    }

    /// <summary>A job from which the sandbox returns after all is looked at then, though nobody waits for it any more.</summary>
    private async Task LookWhenDoneAsync(Guid id, Task running, Task<WatchedChild> started)
    {
        await running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!started.IsCompletedSuccessfully)
        {
            return;
        }

        var child = await started.ConfigureAwait(false);
        if (await LeftByAsync(id, child, CancellationToken.None).ConfigureAwait(false) is { } left)
        {
            Close(left);
        }

        child.IsOver = true;
    }

    /// <summary>
    /// What is wrong with the scratch directory of a job from which the sandbox has returned: it is there, and nothing was
    /// said of it. The self-test looks too, but its own directories may be easier to remove than those of an upload.
    /// </summary>
    private async Task<string?> LeftByAsync(Guid id, WatchedChild child, CancellationToken cancellationToken)
    {
        // Where the name is made from the job's identifier no other job has it, and it is known under a longer one too.
        var isOwn = Path.TrimEndingDirectorySeparator(child.Child.ScratchDirectory).EndsWith(id.ToString("N"), StringComparison.OrdinalIgnoreCase);
        var isThere = child.IsSetAside ? false : child.IsDirectoryThere(orUnderALongerName: isOwn);
        if (isThere == true && !isOwn)
        {
            // It may be the next job's, which has the same place: that is known when its child has started.
            Task[] starting;
            lock (_changing)
            {
                starting = [.. _starting];
            }

            await Task.WhenAll(starting).WaitAsync(MostBeforeStart + Grace, _time, cancellationToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            isThere = child.IsDirectoryReused || starting.Any(t => !t.IsCompleted) ? false : child.IsDirectoryThere();
        }

        return isThere switch
        {
            false => null,
            true => "The scratch directory of a job was still there when the job was over, and the sandbox had not said that it was set aside.",
            _ => "It cannot be told whether the scratch directory of a job has gone.",
        };
    }

    /// <summary>What is wrong with the child of a job that is over: it is there still, or ran as whom it may not.</summary>
    private string? FaultOf(WatchedChild child) => _children.LookAndEnd(child, _program) switch
    {
        ProcessPresence.Gone => child.Fault,
        ProcessPresence.Running => "A child was still running when its job was over.",
        _ => "It cannot be told whether the child of a job has gone.",
    };

    private void Close(string reason)
    {
        // Of several jobs that fail together the first closes the gate; the others say the same.
        lock (_changing)
        {
            if (_state.Status.IsEnabled)
            {
                _state = _state with { Status = Refused(reason, _state.Status.SetAside) };
            }
        }
    }

    // Whatever became of the job itself, it is the next one that may not be run.
    private void AddSetAside(SetAsideScratch more, SetAsideScratch most)
    {
        if (more.Directories == 0)
        {
            return;
        }

        SetAsideScratch all;
        lock (_changing)
        {
            all = _state.Status.SetAside.And(more);
            _state = _state with { Status = _state.Status with { SetAside = all } };
            _setAsideDuringTest = _setAsideDuringTest.And(more);
        }

        if (all.IsMoreThan(most))
        {
            Close(TooMuch(all));
        }
    }

    private static string TooMuch(SetAsideScratch all) =>
        $"More scratch directories could not be removed than the configuration allows: {all.Directories} are set aside, with {all.Bytes} bytes. An administrator has to remove them.";

    private ExtractionStatus Refused(string reason, SetAsideScratch setAside)
    {
        var refusals = Interlocked.Increment(ref _refusals);
        var delay = refusals > 7 ? LongestDelay : FirstDelay * Math.Pow(2, refusals - 1);
        return new ExtractionStatus(false, reason) { SetAside = setAside, NextCheck = _time.GetUtcNow() + (delay < LongestDelay ? delay : LongestDelay) };
    }

    private bool IsDue()
    {
        var state = _state;
        var isTime = state.Status.NextCheck is { } next && _time.GetUtcNow() >= next;
        return isTime || (state.Tested is null ? state.Status.NextCheck is null : !Covers(state.Tested));
    }

    // An address that has gone takes nothing from what was tested; one that is new was not tested.
    private bool Covers(Tested? tested)
    {
        try
        {
            return tested is not null && tested.Sandbox == _sandbox.Configuration && _network.Addresses().IsSubsetOf(tested.Addresses);
        }
        catch (Exception)
        {
            // What is in effect is not known, so it is not what was tested. The test that follows says why.
            return false;
        }
    }

    /// <summary>The test that is running, or a new one if there is to be one. It belongs to the gate, not to who asks.</summary>
    private Task<ExtractionStatus> TestOnceAsync(bool always)
    {
        lock (_changing)
        {
            ObjectDisposedException.ThrowIf(_lifetime.IsCancellationRequested, this);
            if (_test is { IsCompleted: false })
            {
                return _test;
            }

            if (!always && !IsDue())
            {
                return Task.FromResult(Status);
            }

            // It takes its place in the line here, before any job that comes later.
            var alone = _lock.TakeAloneAsync(_lifetime.Token);
            return _test = Task.Run(() => TestAloneAsync(alone));
        }
    }

    private async Task<ExtractionStatus> TestAloneAsync(Task<IDisposable> taken)
    {
        using var alone = await taken.ConfigureAwait(false);
        bool isAlone;
        lock (_changing)
        {
            _unreturned.RemoveAll(t => t.IsCompleted);
            isAlone = _unreturned.Count == 0;
        }

        // The test clears away what jobs left, and neither may still be using it.
        if (!isAlone)
        {
            return Set(null, Refused($"The sandbox has still not returned from a job that was given up. {UntilRestart}", Status.SetAside));
        }

        if (_children.AreAnyLeft(_program))
        {
            return Set(null, Refused(
                "A child of an earlier job is still running. Nothing is tested and extraction stays off until it has gone; the worker, when it is started again, has the sandbox end it.",
                Status.SetAside));
        }

        return await TestAsync(_lifetime.Token).ConfigureAwait(false);
    }

    private async Task<ExtractionStatus> TestAsync(CancellationToken cancellationToken)
    {
        // Closed while the test runs, so that a test cut short leaves it closed and untested.
        lock (_changing)
        {
            _setAsideDuringTest = SetAsideScratch.None;
            Set(null, new ExtractionStatus(false, "The sandbox is being tested.") { SetAside = Status.SetAside });
        }

        try
        {
            var tested = new Tested(_sandbox.Configuration, _network.Addresses());
            var result = await _selfTest.RunAsync(_sandbox, cancellationToken).ConfigureAwait(false);
            var isCovered = Covers(tested);
            lock (_changing)
            {
                // The test counted all there was, but for what a sandbox said of an earlier job meanwhile.
                var setAside = result.SetAside.And(_setAsideDuringTest);
                if (!isCovered)
                {
                    // Neither what was tested nor what is in effect now is known to hold.
                    return Set(null, Refused("The configuration of the sandbox or the machine's addresses changed during the test.", setAside));
                }

                return Set(tested, !result.Passed ? Refused(result.Reason, setAside)
                    : setAside.IsMoreThan(tested.Sandbox.MostSetAside) ? Refused(TooMuch(setAside), setAside)
                    : new ExtractionStatus(true, result.Reason) { SetAside = setAside });
            }
        }
        catch (Exception e) when (!(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            return Set(null, Refused($"The sandbox could not be tested ({e.GetType().Name}).", Status.SetAside));
        }
    }

    private ExtractionStatus Set(Tested? tested, ExtractionStatus status)
    {
        lock (_changing)
        {
            _state = new State(tested, status);
        }

        return status;
    }

    private sealed record Tested(SandboxConfiguration Sandbox, IReadOnlySet<IPAddress> Addresses);

    private sealed record State(Tested? Tested, ExtractionStatus Status);
}
