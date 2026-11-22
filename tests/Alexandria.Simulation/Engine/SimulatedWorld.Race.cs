namespace Alexandria.Simulation.Engine;

public sealed partial class SimulatedWorld
{
    /// <summary>
    /// Repetitions of two actions run against each other. Each repetition is prepared by the spec,
    /// in this world as it stands, then run: on a provider with one writer by the cooperative
    /// scheduler from the repetition's seed, otherwise on two threads. The first repetition's seed is
    /// the spec's and each next one is derived from the one before. A repetition that fails (its
    /// Prepare, an action, a stall, or Verify) fails the race with a <see cref="RaceFailedException"/>
    /// naming its index and seed; "not implemented" passes through unchanged. Verify may only observe.
    /// </summary>
    public async Task<RaceReport<TFirst, TSecond>> Race<TFirst, TSecond>(RaceSpec<TFirst, TSecond> spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(spec.Repetitions);
        if (_verifying || Volatile.Read(ref _acting) != 0)
        {
            throw new InvalidOperationException("A race cannot start while an action or a Verify is running.");
        }

        var runs = new List<RaceRun<TFirst, TSecond>>();
        var seed = spec.Seed;
        for (var repetition = 0; repetition < spec.Repetitions; repetition++)
        {
            try
            {
                runs.Add(await Repetition(spec, repetition, seed));
            }
            catch (Exception e) when (e is not NotImplementedException and not RaceFailedException)
            {
                Record($"race {spec.Name} repetition {repetition} seed {seed} failed: {e.GetType().Name}");
                throw new RaceFailedException(
                    $"The race '{spec.Name}' failed at repetition {repetition} (seed {seed}): {e.Message} To reproduce it "
                    + $"faithfully, run the race again in the same test with Seed = {spec.Seed} and Repetitions = "
                    + $"{repetition + 1}. With Seed = {seed} and Repetitions = 1 it replays the same schedule, but on a world "
                    + "without the earlier repetitions' effects, and Prepare receives 0.",
                    e);
            }

            seed = SeededRandom.Following(seed);
        }

        return new RaceReport<TFirst, TSecond>(new ValueList<RaceRun<TFirst, TSecond>>(runs));
    }

    private async Task<RaceRun<TFirst, TSecond>> Repetition<TFirst, TSecond>(
        RaceSpec<TFirst, TSecond> spec, int repetition, ulong seed)
    {
        var pair = await spec.Prepare(this, repetition)
            ?? throw new InvalidOperationException($"The race {spec.Name} prepared no actions.");
        Record($"race {spec.Name} repetition {repetition} seed {seed}");
        var (first, second, schedule) = await RunPair(pair, seed);
        Record($"race {spec.Name} repetition {repetition} schedule {schedule}");
        var run = new RaceRun<TFirst, TSecond>(repetition, seed, schedule, first, second);
        if (spec.Verify is { } verify)
        {
            _verifying = true;
            try
            {
                await verify(this, run);
            }
            finally
            {
                _verifying = false;
            }
        }

        return run;
    }

    private async Task<(TFirst First, TSecond Second, string Schedule)> RunPair<TFirst, TSecond>(
        RacePair<TFirst, TSecond> pair, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(pair.First);
        ArgumentNullException.ThrowIfNull(pair.Second);
        if (Interlocked.CompareExchange(ref _acting, 1, 0) != 0)
        {
            throw new InvalidOperationException("The world runs one action at a time outside a race.");
        }

        try
        {
            if (_databases.RunsWritersConcurrently)
            {
                return await RaceScheduler.Concurrent(() => Traced(pair.First), () => Traced(pair.Second));
            }

            _interleaving.CooperativeRaceRunning = true;
            try
            {
                return await RaceScheduler.Cooperative(() => Traced(pair.First), () => Traced(pair.Second), seed, _raceWatchdog);
            }
            finally
            {
                _interleaving.CooperativeRaceRunning = false;
            }
        }
        finally
        {
            Volatile.Write(ref _acting, 0);
        }
    }
}
