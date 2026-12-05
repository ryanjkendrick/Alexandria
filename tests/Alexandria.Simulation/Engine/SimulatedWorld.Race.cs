using System.Globalization;

namespace Alexandria.Simulation.Engine;

public sealed partial class SimulatedWorld
{
    /// <summary>
    /// The environment variable that names a file to which every race appends one line: the provider, the
    /// race, the test, and the orders its repetitions ran in (engine.md, "Races on two threads").
    /// </summary>
    public const string RaceLogVariable = "ALEXANDRIA_TEST_RACE_LOG";

    private static readonly Lock s_raceLog = new();

    /// <summary>
    /// Repetitions of two actions run against each other. Each repetition is prepared by the spec,
    /// in this world as it stands, then run: on a provider with one writer by the cooperative
    /// scheduler from the repetition's seed, otherwise on two threads (<see cref="ThreadedRace"/>). The
    /// first repetition's seed is the spec's and each next one is derived from the one before. A
    /// repetition that fails (its Prepare, an action, a stall, or Verify) fails the race with a
    /// <see cref="RaceFailedException"/> naming its index and seed; "not implemented" passes through
    /// unchanged. Verify may only observe. On two threads a race of more than one repetition whose
    /// repetitions all ran in one order fails too: the race did not race.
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
        var orders = new List<RaceOrder>();
        var seed = spec.Seed;
        for (var repetition = 0; repetition < spec.Repetitions; repetition++)
        {
            try
            {
                var (run, order) = await Repetition(spec, repetition, seed);
                runs.Add(run);
                if (order is not null)
                {
                    orders.Add(order);
                }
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

        LogRace(spec.Name, runs.Select(r => r.Schedule).ToList(), orders);
        if (orders.Count > 1 && orders.Select(o => o.FirstIn).Distinct().Count() == 1)
        {
            Record($"race {spec.Name} ran in one order only");
            throw new RaceFailedException(
                $"The race '{spec.Name}' ran in one order only on two threads: in all {orders.Count} repetitions action "
                + $"{orders[0].FirstIn} entered first ({Describe(orders)}). Each repetition's order is drawn from its seed, so a "
                + "race of many repetitions runs in both; one that cannot has actions that never meet.",
                new InvalidOperationException("One order only."));
        }

        return new RaceReport<TFirst, TSecond>(new ValueList<RaceRun<TFirst, TSecond>>(runs));
    }

    /// <summary>How the repetitions of a race ran: how many in each order, where it was read, and how many overlapped.</summary>
    internal static string Describe(IReadOnlyCollection<RaceOrder> orders) => string.Create(
        CultureInfo.InvariantCulture,
        $"F first {orders.Count(o => o.FirstIn == "F")}, S first {orders.Count(o => o.FirstIn == "S")}; read at a site both entered in "
        + $"{orders.Count(o => o.Site is not null)}, from the first turn in {orders.Count(o => o.Site is null)}; "
        + $"{orders.Count(o => o.Overlapped)} with a turn overlapped, {orders.Count(o => o.Contended)} in which an action waited for the "
        + $"counter the other held");

    private void LogRace(string name, IReadOnlyCollection<string> schedules, IReadOnlyCollection<RaceOrder> orders)
    {
        if (Environment.GetEnvironmentVariable(RaceLogVariable) is not { Length: > 0 } path)
        {
            return;
        }

        var test = Xunit.TestContext.Current.Test?.TestDisplayName ?? "(no test)";
        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"{_databases.Name}\t{name}\t{test}\t{schedules.Count}\t{orders.Count(o => o.FirstIn == "F")}\t{orders.Count(o => o.FirstIn == "S")}\t"
            + $"{orders.Count(o => o.Site is not null)}\t{orders.Count(o => o.Overlapped)}\t{orders.Count(o => o.Contended)}\t{schedules.Distinct(StringComparer.Ordinal).Count()}\t"
            + $"{string.Join(" | ", schedules.Distinct(StringComparer.Ordinal).Take(6))}");
        lock (s_raceLog)
        {
            File.AppendAllLines(path, [line]);
        }
    }

    private async Task<(RaceRun<TFirst, TSecond> Run, RaceOrder? Order)> Repetition<TFirst, TSecond>(
        RaceSpec<TFirst, TSecond> spec, int repetition, ulong seed)
    {
        var pair = await spec.Prepare(this, repetition)
            ?? throw new InvalidOperationException($"The race {spec.Name} prepared no actions.");
        Record($"race {spec.Name} repetition {repetition} seed {seed}");
        var (first, second, schedule, order) = await RunPair(pair, seed);
        Record($"race {spec.Name} repetition {repetition} schedule {schedule}");
        if (order is not null)
        {
            var where = order.Site is { } site ? " at " + site : " by the first turn";
            var overlapped = order.Overlapped ? ", overlapped" : string.Empty;
            var contended = order.Contended ? ", one waited for the counter the other held" : string.Empty;
            Record($"race {spec.Name} repetition {repetition} order {order.FirstIn} first{where}{overlapped}{contended}");
        }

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

        return (run, order);
    }

    private async Task<(TFirst First, TSecond Second, string Schedule, RaceOrder? Order)> RunPair<TFirst, TSecond>(
        RacePair<TFirst, TSecond> pair, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(pair.First);
        ArgumentNullException.ThrowIfNull(pair.Second);
        if (Interlocked.CompareExchange(ref _acting, 1, 0) != 0)
        {
            throw new InvalidOperationException("The world runs one action at a time outside a race.");
        }

        _interleaving.RaceRunning = true;
        try
        {
            if (_databases.RunsWritersConcurrently)
            {
                return await ThreadedRace.Run(
                    () => Traced(pair.First), () => Traced(pair.Second), seed, _threadedRaceWatchdog, _databases.DescribeSessions);
            }

            var (first, second, schedule) = await RaceScheduler.Cooperative(() => Traced(pair.First), () => Traced(pair.Second), seed, _raceWatchdog);
            return (first, second, schedule, null);
        }
        finally
        {
            _interleaving.RaceRunning = false;
            Volatile.Write(ref _acting, 0);
        }
    }
}
