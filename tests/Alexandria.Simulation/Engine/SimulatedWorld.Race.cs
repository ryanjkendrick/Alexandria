namespace Alexandria.Simulation.Engine;

public sealed partial class SimulatedWorld
{
    /// <summary>
    /// Repetitions of two actions run against each other. Each repetition is prepared by the spec,
    /// in this world as it stands, then run: on a provider with one writer by the cooperative
    /// scheduler from the repetition's seed, otherwise on two threads. The first repetition's seed is
    /// the spec's and each next one is derived from the one before, so a repetition replays alone
    /// with <c>Repetitions = 1</c> and its seed. Verify may only observe.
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

            runs.Add(run);
            seed = SeededRandom.Following(seed);
        }

        return new RaceReport<TFirst, TSecond>(new ValueList<RaceRun<TFirst, TSecond>>(runs));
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
            return _databases.RunsWritersConcurrently
                ? await RaceScheduler.Concurrent(() => Traced(pair.First), () => Traced(pair.Second))
                : await RaceScheduler.Cooperative(() => Traced(pair.First), () => Traced(pair.Second), seed);
        }
        finally
        {
            Volatile.Write(ref _acting, 0);
        }
    }
}
