using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Engine;

/// <summary>
/// The interleaving point every host of a world is given. Inside a race it parks the calling action
/// until the scheduler lets it continue, under the cooperative scheduler (one writer) and under the
/// scheduler of two threads alike; everywhere else it returns at once. The action is found from the
/// asynchronous flow it runs in, so two actions at one instance are told apart. What a host reports of
/// its statements and of the exclusion goes to the action of a race on two threads, and is dropped
/// everywhere else.
/// </summary>
internal sealed class WorldInterleaving : IInterleaving
{
    private volatile bool _raceRunning;

    /// <summary>Set while either scheduler runs a repetition of this world's race.</summary>
    public bool RaceRunning
    {
        get => _raceRunning;
        set => _raceRunning = value;
    }

    /// <summary>
    /// An instrument's hook (<see cref="SimulatedWorld.BeforeEachTransaction"/>): called at every yield
    /// outside a race, so before every transaction any instance of the world begins. Never inside a race.
    /// </summary>
    public Func<ValueTask>? Observer { get; set; }

    public ValueTask Yield()
    {
        if (ThreadedParticipant.Current is { } threaded)
        {
            return threaded.Yield();
        }

        if (RaceParticipant.Current is { } participant)
        {
            return participant.Yield();
        }

        // Work that lost the action's flow would run unparked, beside the other action, and make
        // the database work of the race concurrent: refuse it rather than interleave wrongly.
        if (RaceRunning)
        {
            return ValueTask.FromException(new InvalidOperationException(
                "A yield came from work outside the race's two actions, so it cannot be scheduled: a host must not "
                + "suppress the flow of the execution context inside a race action."));
        }

        return Observer is { } observer ? observer() : ValueTask.CompletedTask;
    }

    public void Sending(SiteRef site, string statement, int? session) => ThreadedParticipant.Current?.Sending(site, statement, session);

    public void Requests(SiteRef site) => ThreadedParticipant.Current?.Requests(site);

    public void Sent(SiteRef site) => ThreadedParticipant.Current?.Sent();

    public ValueTask Holds(SiteRef site) => ThreadedParticipant.Current?.Holds(site) ?? ValueTask.CompletedTask;

    public void Ended(SiteRef site) => ThreadedParticipant.Current?.Released(site);

    public void Snapshot(SiteRef site) => ThreadedParticipant.Current?.Snapshot(site);
}

/// <summary>One of the two actions of a race under the cooperative scheduler.</summary>
internal sealed class RaceParticipant(string name)
{
    private static readonly AsyncLocal<RaceParticipant?> s_current = new();

    private volatile TaskCompletionSource _resume = NewSignal();
    private volatile TaskCompletionSource _parked = NewSignal();
    private int _yielding;

    public static RaceParticipant? Current => s_current.Value;

    public string Name { get; } = name;

    /// <summary>Runs the action as this participant, parked until its first turn.</summary>
    public async Task<T> Run<T>(Func<Task<T>> action)
    {
        s_current.Value = this;
        _parked.TrySetResult();
        await _resume.Task;
        return await action();
    }

    /// <summary>Completes when the participant is parked at its start or at a yield.</summary>
    public Task Parked => _parked.Task;

    /// <summary>Lets the participant run until it parks again; the task completes when it does.</summary>
    public Task Grant()
    {
        var parked = NewSignal();
        _parked = parked;
        _resume.TrySetResult();
        return parked.Task;
    }

    public async ValueTask Yield()
    {
        if (Interlocked.Exchange(ref _yielding, 1) == 1)
        {
            throw new InvalidOperationException(
                $"Parallel work inside a race action: action {Name} yielded again while already parked. One action "
                + "yields from one piece of work at a time.");
        }

        var resume = NewSignal();
        _resume = resume;
        _parked.TrySetResult();
        await resume.Task;
        Volatile.Write(ref _yielding, 0);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>How the two actions of one repetition of a race are run.</summary>
internal static class RaceScheduler
{
    /// <summary>
    /// The cooperative scheduler, for a provider with one writer. Each action runs until it reaches
    /// an interleaving point (before a transaction) or ends; at every such moment the scheduler
    /// chooses, from the repetition's seed, which waiting action goes next. Only one action runs at a
    /// time, so what happens depends on the seed alone. The schedule names the action given each
    /// turn, F for the first and S for the second.
    /// </summary>
    /// <param name="watchdog">
    /// How long a granted action may run without parking or ending before the race fails as stalled.
    /// This is the engine's only use of real time, and it decides only whether a race fails, never
    /// what happens in it, so it does not touch determinism.
    /// </param>
    public static async Task<(T1 First, T2 Second, string Schedule)> Cooperative<T1, T2>(
        Func<Task<T1>> first, Func<Task<T2>> second, ulong seed, TimeSpan watchdog)
    {
        var random = new SeededRandom(seed);
        var f = new RaceParticipant("F");
        var s = new RaceParticipant("S");
        var firstTask = Task.Run(() => f.Run(first));
        var secondTask = Task.Run(() => s.Run(second));
        await Task.WhenAll(f.Parked, s.Parked);

        var turns = new List<string>();
        var waiting = new List<(RaceParticipant Participant, Task Task)> { (f, firstTask), (s, secondTask) };
        while (waiting.Count > 0)
        {
            var index = waiting.Count == 1 ? 0 : random.Next(waiting.Count);
            var (participant, task) = waiting[index];
            turns.Add(participant.Name);
            var parked = participant.Grant();
            using var cancel = new CancellationTokenSource();
            var timeout = Task.Delay(watchdog, cancel.Token);
            var done = await Task.WhenAny(parked, task, timeout);
            await cancel.CancelAsync();
            if (done == timeout)
            {
                throw new RaceStalledException(
                    $"Action {participant.Name} neither parked nor ended within {watchdog.TotalSeconds:0.###} s of its turn: it "
                    + "waits for something the other, parked action holds (a lock, a transaction, a resource), or it never "
                    + $"yields. Schedule so far: {string.Join(' ', turns)}. {Holding(participant, waiting.Select(w => w.Participant))}");
            }

            if (done == task)
            {
                waiting.RemoveAt(index);
            }
        }

        return (await firstTask, await secondTask, string.Join(' ', turns));
    }

    /// <summary>
    /// Who holds the turn, and whether the pool had a thread for it: with none, the action may have been granted
    /// its turn and never have run, which is the machine's doing and not the product's.
    /// </summary>
    private static string Holding(RaceParticipant granted, IEnumerable<RaceParticipant> waiting)
    {
        var others = waiting.Where(p => p != granted).Select(p => p.Name).ToList();
        return $"{granted.Name} holds the turn, and {(others.Count == 0 ? "the other action has ended" : $"{others[0]} is parked")}. "
            + $"The thread pool has {ThreadPool.ThreadCount} threads, and {ThreadPool.PendingWorkItemCount} work items wait for one.";
    }
}

/// <summary>
/// A race that made no progress within the watchdog's bound: under the cooperative scheduler, a granted
/// action that neither parked nor ended; on two threads, no action that reached its next stop. The message
/// says what each action was doing.
/// </summary>
public sealed class RaceStalledException(string message) : Exception(message);

/// <summary>
/// One repetition of a race failed: an action threw, the scheduler found it stalled, or Verify
/// failed. The message names the repetition, its seed and how to reproduce it.
/// </summary>
public sealed class RaceFailedException(string message, Exception innerException) : Exception(message, innerException);
