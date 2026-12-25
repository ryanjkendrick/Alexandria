using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Engine;

// What happens to an instance between two of its transactions (Interrupted). The engine watches what the
// instance has committed at the point the host passes before each transaction, and acts there itself.
public sealed partial class SimulatedWorld
{
    private async Task<InterruptedOutcome<T>> Interrupt<T>(Interrupted<T> interrupted)
    {
        ArgumentNullException.ThrowIfNull(interrupted.Action);
        ArgumentNullException.ThrowIfNull(interrupted.At);
        if (_interleaving.RaceRunning)
        {
            throw new InvalidOperationException("An action of a race is not interrupted: the race's own seed says where the other action runs.");
        }

        if (interrupted.Does is Interruption.Clock { Step: ClockStep.RestartService or ClockStep.Reboot })
        {
            throw new InvalidOperationException("A step that starts the service is no step of an instance at work: stop it, and start it afterwards.");
        }

        var instance = RequireRunning(interrupted.Site, nameof(Interrupted<T>));
        var reached = await Watch(instance, interrupted.At);
        if (await reached())
        {
            throw new InvalidOperationException($"{instance} shows {interrupted.At} before the action begins, so it cannot mark a place in it.");
        }

        var moment = MomentReached.Never;
        var (stopped, answered) = (false, false);
        StoreFailedException? failure = null;
        T? answer = default;
        using var place = instance.Interleaving.BeforeEachTransaction(async () =>
        {
            if (stopped)
            {
                throw new InstanceStoppedException(instance.Ref);
            }

            if (moment != MomentReached.Never || !await reached())
            {
                return;
            }

            moment = MomentReached.BetweenTransactions;
            Record($"{instance} shows {interrupted.At}, between two transactions: {interrupted.Does}");
            switch (interrupted.Does)
            {
                case Interruption.Stop:
                    stopped = true;
                    throw new InstanceStoppedException(instance.Ref);
                case Interruption.Failure:
                    throw failure = new StoreFailedException(instance.Ref);
                case Interruption.Clock clock:
                    await ChangeClock(new ChangeClock(instance.Ref, clock.Step));
                    break;
            }
        });
        try
        {
            answer = await Perform(interrupted.Action);
            answered = true;
        }
        catch (Exception e) when (stopped || (failure is not null && CameFrom(e, failure)))
        {
            Record($"the action ended in {e.GetType().Name}");
        }
        finally
        {
            place.Dispose();
        }

        if (moment == MomentReached.Never && await reached())
        {
            moment = MomentReached.AtTheEnd;
            Record($"{instance} shows {interrupted.At}, at the end of the action: {interrupted.Does}");
            stopped = interrupted.Does is Interruption.Stop;
            if (interrupted.Does is Interruption.Clock clock)
            {
                await ChangeClock(new ChangeClock(instance.Ref, clock.Step));
            }
        }

        if (!stopped)
        {
            return new InterruptedOutcome<T>(moment, answered, answer);
        }

        await StopHost(instance);
        return new InterruptedOutcome<T>(moment, false, default);
    }

    /// <summary>Whether an instance shows the moment now, asked of what it has committed.</summary>
    private static async Task<Func<Task<bool>>> Watch(Instance instance, Moment at)
    {
        var host = instance.RequireHost;
        switch (at)
        {
            case Moment.Settled settled:
                return async () => await Stored(settled.Change) is { Disposition: not null };
            case Moment.Held held:
                return async () => await Stored(held.Change) is not null;
            case Moment.OwnChange:
                var own = new OriginStream(instance.Site, (await host.Replication()).CurrentIncarnation);
                var before = await Written(own);
                return async () => await Written(own) > before;
            case Moment.ClockReached clock:
                return async () => (await host.Replication()).LastHlc is { } last && last.CompareTo(clock.Hlc) >= 0;
            default:
                throw new NotSupportedException($"The engine does not know the moment {at.GetType().Name}.");
        }

        async Task<StoredChange?> Stored(ChangeRef change) => (await host.Log()).Changes.FirstOrDefault(c => c.Ref.Id == change.Id);

        async Task<long> Written(OriginStream own) => (await host.Log()).Changes
            .Where(c => c.Ref.Coordinates.Stream == own)
            .Select(c => c.Ref.Coordinates.Sequence.Value)
            .DefaultIfEmpty(0)
            .Max();
    }

    private static bool CameFrom(Exception thrown, Exception cause) =>
        ReferenceEquals(thrown, cause)
        || (thrown is AggregateException several && several.InnerExceptions.Any(e => CameFrom(e, cause)))
        || (thrown.InnerException is { } inner && CameFrom(inner, cause));
}

/// <summary>
/// What one instance's host is given as its interleaving: the world's, with a place before it at which the engine may
/// act on this instance alone (<see cref="Interrupted{TResult}"/>). An interrupted action may itself be interrupted,
/// so there may be several who act there; the innermost goes first.
/// </summary>
internal sealed class InstanceInterleaving(IInterleaving world) : IInterleaving
{
    private readonly List<Func<ValueTask>> _acts = [];
    private bool _acting;

    /// <summary>
    /// Has <paramref name="act"/> awaited before every transaction the instance begins, until what is returned is
    /// disposed; it may throw. What it observes of the instance may itself begin transactions, before which nobody acts.
    /// </summary>
    public IDisposable BeforeEachTransaction(Func<ValueTask> act)
    {
        _acts.Insert(0, act);
        return new Place(_acts, act);
    }

    public ValueTask Yield() => _acts.Count > 0 && !_acting ? Both() : world.Yield();

    public void Sending(SiteRef site, string statement, int? session) => world.Sending(site, statement, session);

    public void Requests(SiteRef site) => world.Requests(site);

    public void Sent(SiteRef site) => world.Sent(site);

    public ValueTask Holds(SiteRef site) => world.Holds(site);

    public void Ended(SiteRef site) => world.Ended(site);

    public void Snapshot(SiteRef site) => world.Snapshot(site);

    private async ValueTask Both()
    {
        _acting = true;
        try
        {
            foreach (var act in _acts.ToArray())
            {
                await act();
            }
        }
        finally
        {
            _acting = false;
        }

        await world.Yield();
    }

    private sealed class Place(List<Func<ValueTask>> acts, Func<ValueTask> act) : IDisposable
    {
        public void Dispose() => acts.Remove(act);
    }
}
