using System.Diagnostics;
using System.Globalization;
using System.Text;
using Alexandria.Simulation;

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
    /// The core seeds of the suite, with the weights below (every family, both families of macros and the
    /// world whose sites are not registered included). Fixed seeds are regression seeds: chosen clean and
    /// replaced when the code under them changes; the evidence not chosen is the surveys and the long run.
    /// Chosen again in round fourteen, after the generator's widening, from the histories of 1 to 150 that
    /// run clean and compared to their end against both implementations with nothing excused: the fewest, cheapest first,
    /// that reach between them every counter a clean history reaches (every step of D-4, every case of D-7,
    /// every reason for buffering, every branch of X-2, every alert of the gate but one), every mode of
    /// restore, seeds, backups of every age and the jobs after them. docs/implementation/fuzzer.md says
    /// which holds what.
    /// </summary>
    public static readonly ulong[] Seeds = [148, 110, 31, 20, 79, 66, 135, 50, 26, 56, 150, 136, 72, 124, 132, 107, 63, 16, 21, 125];

    /// <summary>
    /// The extended seeds, run beside the core by the faults script (<c>ALEXANDRIA_FUZZ_SEEDS=fixed</c>), not by
    /// the suite: histories that find a seeded fault the core does not, kept out of the suite's time budget.
    /// 3 finds D2, 22 finds C1 and 198 (from a search of 151 to 300) finds G3.
    /// </summary>
    public static readonly ulong[] ExtendedSeeds = [3, 22, 198];

    public static readonly Weights Weights = new() { Steps = 40, ConvergeEvery = 20 };

    /// <summary>
    /// The fixed histories, built by hand (round fifteen): run beside the core by the suite and after the extended seeds
    /// by the faults script (<c>ALEXANDRIA_FUZZ_SEEDS=fixed</c>), each for a seeded fault no drawn history reaches.
    /// <list type="bullet">
    /// <item><c>of2b</c> (OF2b, X-3 and K-4): a page at A, settled; A deletes it; 91 days pass; A pulls from B, so B is a
    /// current peer that has not received the delete; retention at A must not purge the page.</item>
    /// </list>
    /// </summary>
    public static readonly (string Name, History History)[] Histories =
    [
        ("of2b", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreatePageStep(3, "A", "g3", "r3", "p2", null, "text 3"),
            new SettleStep(4, 20),
            new DeleteStep(6, "A", "g3"),
            new ClockChangeStep(7, null, "Elapse", 91 * 86400, false, 0),
            new PullStep(8, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new RunJobStep(9, "A", SiteJob.Retention),
        ])),
    ];

    public Dictionary<ulong, RunReport> Reports { get; } = [];

    public Dictionary<string, RunReport> HistoryReports { get; } = [];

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

        foreach (var (name, history) in Histories)
        {
            var report = await Oracle.Run(history);
            HistoryReports[name] = report;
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

        // R1 of the review: every fixed seed compares product and model to its end.
        Assert.True(report.CrossStopped is null, $"seed {seed} compared product and model only until {report.CrossStopped}");
    }

    public static TheoryData<string> Histories => [.. FixedSeedRuns.Histories.Select(h => h.Name)];

    /// <summary>Each fixed history built by hand runs clean and compared to its end, as a fixed seed does (round fifteen).</summary>
    [Theory]
    [MemberData(nameof(Histories))]
    public void A_fixed_history_finds_nothing(string name)
    {
        var report = runs.HistoryReports[name];
        output.WriteLine(report.Summary());
        Assert.False(report.Failed, report.Summary());
        Assert.True(report.CrossStopped is null, $"the fixed history {name} compared product and model only until {report.CrossStopped}");
    }

    /// <summary>Deliverable 5: every counter is at or above its floor over the fixed seeds, counting only steps at which product and model were compared (R1).</summary>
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
        Assert.All(runs.Reports.Values, r => Assert.True(r.CrossStopped is null, $"seed {r.History.Seed} compared product and model only until {r.CrossStopped}"));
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
