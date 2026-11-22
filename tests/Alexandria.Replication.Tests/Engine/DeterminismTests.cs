using Alexandria.Core;
using System.Globalization;
using Alexandria.Simulation;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Engine;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-5): a run is reproducible from its seed alone. They name no rule and
// no case.
public class DeterminismTests
{
    /// <summary>A run that touches every mechanism of the engine, returning its trace and the fake's journal.</summary>
    private static async Task<(IReadOnlyList<string> Trace, IReadOnlyList<string> Journal)> Run(ulong seed)
    {
        var (world, site) = await Create(WorldSpec.TwoSites with { Seed = seed }, host =>
        {
            host.TransactionsPerWrite = 2;
            host.Selection = h =>
            {
                var stream = new OriginStream(h.Context.Directory.IdOf("B"), new IncarnationId(new Guid("00000000-0000-4000-8000-0000000000b1")));
                return h.Me.Name == "A" ? [new StreamExtent(stream, new Sequence(h.Held(stream)), new Sequence(4))] : [];
            };
        });
        await using var _ = world;

        await world.Act(Project(world, A, "one"));
        await world.Act(new ChangeClock(null, new ClockStep.Elapse(TimeSpan.FromSeconds(1))));
        await world.Act(Project(world, B, "two"));
        await world.Act(new ChangeClock(A, new ClockStep.Reboot(TimeSpan.FromMinutes(1), true) { WallClockError = TimeSpan.FromSeconds(3) }));
        await world.Act(new Pull(A, B, new PullSelection.RandomOrder(7)) { BatchSize = 1 });
        await world.Act(new Settle());
        var backup = await world.Act(new TakeBackup(A));
        await world.Act(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        await world.Race(new RaceSpec<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(
            "two writes",
            (w, i) => Task.FromResult(new RacePair<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(
                Project(w, A, $"f{i}"), Project(w, A, $"s{i}"))))
        { Repetitions = 5, Seed = seed });
        return (world.Trace, site.Journal);
    }

    [Fact]
    public async Task Two_runs_with_the_same_seed_have_the_same_trace()
    {
        var first = await Run(42);
        var second = await Run(42);

        Assert.Equal(first.Trace, second.Trace);
        Assert.Equal(first.Journal, second.Journal);
    }

    [Fact]
    public async Task Another_seed_gives_other_identifiers()
    {
        var first = await Run(42);
        var other = await Run(43);

        Assert.NotEqual(first.Trace, other.Trace);
    }

    [Fact]
    public async Task The_trace_does_not_depend_on_the_culture_of_the_machine()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var german = await Run(5);
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            var arabic = await Run(5);

            Assert.Equal(german.Trace, arabic.Trace);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void Seeds_derived_for_a_purpose_are_the_same_on_every_platform()
    {
        // Fixed values: they would change if a derivation came to depend on the process or platform.
        Assert.Equal(0x4659562A010FD9D0UL, SeededRandom.Derive(1, "engine")); // FNV-1a of the name, mixed by SplitMix64
        Assert.NotEqual(SeededRandom.Derive(1, "engine"), SeededRandom.Derive(1, "site identifiers"));
        Assert.Equal(0xE220A8397B1DCDAFUL, new SeededRandom(0).NextUInt64()); // SplitMix64's published first value
    }
}
