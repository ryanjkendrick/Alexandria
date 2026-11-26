using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Alexandria.Fuzzing;

/// <summary>
/// The fixed seeds of the ordinary suite (deliverable 6): each history drawn from one of them runs
/// against the product and the reference model in lockstep with every comparison, once per test run
/// (the fixture), and each seed is a test of its own that fails with the finding. The coverage
/// counters over all of them are held to their floors. Budget: about a minute on SQLite on a
/// developer's machine (docs/implementation/fuzzer.md gives the measured time).
/// </summary>
public sealed class FixedSeedRuns : IAsyncLifetime
{
    /// <summary>
    /// The seeds, with the weights below, chosen again in round six from the histories of 1 to 150 that
    /// run clean against both implementations with the named excuses. The first seven hold between them
    /// every mode of restore (rejoining and isolated, through and stopped before the replay and completed
    /// later, replacing the instance and beside it), seeds, backups under a day, up to 90 days and over 90
    /// days old, retention and pruning run after a restore or a seed, an instance opened degraded and one
    /// refused by the pruned-history check (docs/implementation/fuzzer.md says which holds what). The next
    /// seven were added in round seven: 42 finds the fault C1, 67 the fault D2, and 75, 7, 73, 48 and 137
    /// reach the uncorroborated clock, a stopped puller, a change buffered as unknown, a no-op for a
    /// purged scope and an embedding set deferred before judgement. The others, the cheaper of round
    /// one's set, hold the content, purge, derived and clock families.
    /// </summary>
    public static readonly ulong[] Seeds = [93, 24, 8, 89, 37, 35, 32, 42, 67, 75, 7, 73, 48, 137, 5, 13, 20, 23, 31, 33, 36, 41, 69, 70, 78, 84, 87, 90, 106, 117];

    public static readonly Weights Weights = new() { Steps = 40, ConvergeEvery = 20 };

    public Dictionary<ulong, RunReport> Reports { get; } = [];

    public Coverage Coverage { get; } = new();

    public Coverage ModelCoverage { get; } = new();

    public TimeSpan Elapsed { get; private set; }

    public async ValueTask InitializeAsync()
    {
        var clock = Stopwatch.StartNew();
        foreach (var seed in Seeds)
        {
            var report = await Oracle.Run(Generator.Draw(seed, Weights));
            Reports[seed] = report;
            Coverage.Add(report.Coverage);
            ModelCoverage.Add(report.ModelCoverage);
        }

        Elapsed = clock.Elapsed;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class FixedSeedTests(FixedSeedRuns runs, ITestOutputHelper output) : IClassFixture<FixedSeedRuns>
{
    public static TheoryData<ulong> Seeds => [.. FixedSeedRuns.Seeds];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void A_fixed_seed_finds_nothing_but_the_known_disagreements(ulong seed)
    {
        var report = runs.Reports[seed];
        output.WriteLine(report.Summary());
        Assert.False(report.Failed, report.Summary() + Environment.NewLine + "The history, to replay or reduce:" + Environment.NewLine + report.History.ToJson());
    }

    /// <summary>Deliverable 5: every counter is at or above its floor over the fixed seeds.</summary>
    [Fact]
    public void Every_counter_reaches_its_floor_over_the_fixed_seeds()
    {
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{FixedSeedRuns.Seeds.Length} fixed seeds in {runs.Elapsed.TotalSeconds:0} s"));
        output.WriteLine(runs.Coverage.Describe(Floors.All));
        var below = Floors.All.Where(f => runs.Coverage[f.Key] < f.Value).Select(f => $"{f.Key}: {runs.Coverage[f.Key]} < {f.Value}").ToList();
        Assert.True(below.Count == 0, "Counters below their floors: " + string.Join("; ", below));
    }

    /// <summary>The two proofs that a clean run searched something: the floors above, and the seeded faults (tools/fuzz).</summary>
    [Fact]
    public void The_fixed_seeds_compared_product_and_model_and_reached_every_family()
    {
        var text = new StringBuilder();
        foreach (var family in Enum.GetValues<Family>())
        {
            text.Append(family).Append(' ');
        }

        Assert.All(runs.Reports.Values, r => Assert.True(r.StepsPerformed > 10, $"seed {r.History.Seed} performed only {r.StepsPerformed} steps"));
        Assert.True(runs.Reports.Values.Count(r => r.CrossStopped is null) >= FixedSeedRuns.Seeds.Length / 2,
            "Most fixed seeds compare product and model to their end.");
        foreach (var step in new[]
        {
            "CreatePage", "AddRevision", "Expunge", "PublishGeneration", "PublishEmbeddings", "AddMessage", "TakeBackup", "RestoreBackup",
            "CompleteRestore", "EnableReplication", "ExportSeed", "SeedSite", "Pull", "Settle", "Race", "SetBuild", "Forge", "Converge",
        })
        {
            Assert.True(runs.Coverage["Step " + step] > 0, $"No fixed seed performed {step}. {text}");
        }

        // Every mode of restore, with and without replacing the instance (round six).
        foreach (var rejoin in new[] { "rejoining", "isolated" })
        {
            foreach (var stop in new[] { "through", "stopped before the replay" })
            {
                foreach (var where in new[] { "replacing", "beside" })
                {
                    var key = $"Restore mode {rejoin}, {stop}, {where}";
                    Assert.True(runs.Coverage[key] > 0, $"No fixed seed made a restore: {key}.");
                }
            }
        }
    }
}
