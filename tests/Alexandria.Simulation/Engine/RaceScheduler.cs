using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Engine;

/// <summary>
/// The interleaving point every host of a world is given. Inside a race on a provider with one
/// writer, it parks the calling action until the scheduler lets it continue; everywhere else it
/// returns at once. The action is found from the asynchronous flow it runs in, so two actions at
/// one instance are told apart.
/// </summary>
internal sealed class WorldInterleaving : IInterleaving
{
    public ValueTask Yield() => RaceParticipant.Current is { } participant ? participant.Yield() : ValueTask.CompletedTask;
}

/// <summary>One of the two actions of a race under the cooperative scheduler.</summary>
internal sealed class RaceParticipant(string name)
{
    private static readonly AsyncLocal<RaceParticipant?> s_current = new();

    private volatile TaskCompletionSource _resume = NewSignal();
    private volatile TaskCompletionSource _parked = NewSignal();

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
        var resume = NewSignal();
        _resume = resume;
        _parked.TrySetResult();
        await resume.Task;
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
    public static async Task<(T1 First, T2 Second, string Schedule)> Cooperative<T1, T2>(
        Func<Task<T1>> first, Func<Task<T2>> second, ulong seed)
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
            if (await Task.WhenAny(parked, task) == task)
            {
                waiting.RemoveAt(index);
            }
        }

        return (await firstTask, await secondTask, string.Join(' ', turns));
    }

    /// <summary>
    /// For a provider whose writers run concurrently: both actions on threads of their own, with the
    /// interleaving points returning at once. The order is the database's, not the seed's.
    /// </summary>
    public static async Task<(T1 First, T2 Second, string Schedule)> Concurrent<T1, T2>(
        Func<Task<T1>> first, Func<Task<T2>> second)
    {
        var firstTask = Task.Run(first);
        var secondTask = Task.Run(second);
        await Task.WhenAll(firstTask, secondTask);
        return (await firstTask, await secondTask, "concurrent");
    }
}
