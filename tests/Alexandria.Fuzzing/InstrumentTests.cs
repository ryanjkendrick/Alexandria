using System.Globalization;
using System.Text.RegularExpressions;

namespace Alexandria.Fuzzing;

/// <summary>Tests of the fuzzer's own instruments, on short histories built by hand.</summary>
public sealed partial class InstrumentTests(ITestOutputHelper output)
{
    /// <summary>
    /// Round thirteen: the trace shows a change released from the buffer in the transaction that released
    /// it, with the transaction that brought what it waited for. B's site is the lower, so a pull takes
    /// B's stream first: A, restored from a backup taken before its page, receives B's revision of that
    /// page before its own old stream brings the page and its first revision, and B's revision waits for
    /// them. Decision 59 (D-5) has it judged again at the end of the transaction that brings what it waits
    /// for; the trace must let a reader check that in each implementation from what each committed, not
    /// from the order of the outcome's two lists, which put every release after every delivery. With
    /// batches of one change the release happens in the middle of the exchange: two more changes of A's
    /// old stream (a second page) follow it in transactions of their own.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task The_trace_shows_a_release_from_the_buffer_in_the_transaction_that_made_it(int? batchSize)
    {
        var history = new History(1UL, false,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "A", "b4"),
            new CreatePageStep(5, "A", "g5", "r5", "p2", null, "text 5"),
            new SettleStep(6, 20),
            new AddRevisionStep(7, "B", "r7", "g5", "r5", [], false, "text 7"),
            new CreatePageStep(8, "A", "g8", "r8", "p2", null, "text 8"),
            new SettleStep(9, 20),
            new RestoreBackupStep(10, "b4", true, true, true, false, null),
            new CompleteRestoreStep(11, "A"),
            new PullStep(12, "A#2", "B", "Everything", [], 0, 0L, batchSize, false, null),
            new CompleteRestoreStep(13, "A"),
        ]);

        var report = await Oracle.Run(history, new OracleOptions { Trace = true });
        var trace = report.Trace.ToString();
        output.WriteLine(report.Summary());
        output.WriteLine(trace);

        Assert.False(report.Failed, report.Summary());
        var pull = trace[trace.IndexOf("== step 12:", StringComparison.Ordinal)..trace.IndexOf("== step 13:", StringComparison.Ordinal)];
        foreach (var side in new[] { "product", "model" })
        {
            // B's revision is released in the transaction that brought the last of what it waited for.
            var release = Assert.Single(Release().Matches(pull), m => m.Groups["side"].Value == side);
            var brought = release.Groups["brought"].Captures.Select(c => int.Parse(c.Value, CultureInfo.InvariantCulture)).ToList();
            Assert.Equal(batchSize is null ? 2 : 1, brought.Count); // with batches of one the page came first and it waited for the revision only
            Assert.Equal(int.Parse(release.Groups["tx"].Value, CultureInfo.InvariantCulture), brought.Max());

            // With batches of one, the second page comes after it in transactions of its own.
            var later = Transaction().Matches(pull).Count(m => m.Groups["side"].Value == side
                && int.Parse(m.Groups["tx"].Value, CultureInfo.InvariantCulture) > brought.Max());
            Assert.Equal(batchSize is null ? 0 : 2, later);
        }
    }

    /// <summary>
    /// Round fifteen (ruling F1): with the world's ordered identifiers, identifiers minted in one millisecond by two
    /// instances, each with its own random source, order as they were minted, and each is a valid version 7.
    /// </summary>
    [Fact]
    public void Identifiers_of_one_millisecond_order_across_the_world_as_minted()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var counter = new Simulation.Engine.WorldIdentifierCounter();
        var a = new Simulation.Engine.WorldOrderedIdentifierSource(clock, new Simulation.Engine.SeededRandom(1), counter);
        var b = new Simulation.Engine.WorldOrderedIdentifierSource(clock, new Simulation.Engine.SeededRandom(2), counter);
        var minted = Enumerable.Range(0, 64).Select(i => (i % 3 == 0 ? b : a).NewVersion7()).ToList();
        Assert.Equal(minted, minted.Order(Comparer<Guid>.Create((x, y) => string.CompareOrdinal(x.ToString("D"), y.ToString("D")))));
        Assert.All(minted, g => Assert.Equal(7, g.Version));
        Assert.All(minted, g => Assert.Equal(0b10, g.Variant >> 2));
        Assert.All(minted, g => Assert.StartsWith("019b76da-a800-", g.ToString("D"), StringComparison.Ordinal));
        output.WriteLine(minted[0].ToString("D") + " .. " + minted[^1].ToString("D"));
    }

    /// <summary>
    /// Ruling V1 of the second review: with the option to fall, identifiers minted in one millisecond by two instances
    /// order falling as they were minted, each still a valid version 7, and identifiers of a later millisecond still
    /// sort higher than those of an earlier one.
    /// </summary>
    [Fact]
    public void Identifiers_of_one_millisecond_fall_as_minted_where_the_world_says_so()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var counter = new Simulation.Engine.WorldIdentifierCounter();
        var a = new Simulation.Engine.WorldOrderedIdentifierSource(clock, new Simulation.Engine.SeededRandom(1), counter, falling: true);
        var b = new Simulation.Engine.WorldOrderedIdentifierSource(clock, new Simulation.Engine.SeededRandom(2), counter, falling: true);
        var ordinal = Comparer<Guid>.Create((x, y) => string.CompareOrdinal(x.ToString("D"), y.ToString("D")));
        var minted = Enumerable.Range(0, 64).Select(i => (i % 3 == 0 ? b : a).NewVersion7()).ToList();
        Assert.Equal(minted, minted.OrderDescending(ordinal));
        Assert.All(minted, g => Assert.Equal(7, g.Version));
        Assert.All(minted, g => Assert.Equal(0b10, g.Variant >> 2));
        Assert.All(minted, g => Assert.StartsWith("019b76da-a800-", g.ToString("D"), StringComparison.Ordinal));

        var laterClock = new FixedClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, 1, TimeSpan.Zero));
        var later = new Simulation.Engine.WorldOrderedIdentifierSource(laterClock, new Simulation.Engine.SeededRandom(3), counter, falling: true).NewVersion7();
        Assert.True(minted.All(g => ordinal.Compare(g, later) < 0), "an identifier of a later millisecond sorts higher");
        output.WriteLine(minted[0].ToString("D") + " .. " + minted[^1].ToString("D") + ", then " + later.ToString("D"));
    }

    /// <summary>
    /// Ruling V6 of the second review: an exclusion at its ceiling passes; one above it, or one with no ceiling named
    /// that is counted at all, is reported.
    /// </summary>
    [Fact]
    public void An_exclusion_above_its_ceiling_is_reported()
    {
        var atCeiling = new Coverage();
        atCeiling.Count("Excluded F63: two restores would wait on each other");
        atCeiling.Count("Excluded F63: two restores would wait on each other");
        Assert.Empty(Floors.AboveCeilings(atCeiling));

        var above = new Coverage();
        foreach (var _ in Enumerable.Range(0, 3))
        {
            above.Count("Excluded F63: two restores would wait on each other");
        }

        above.Count("Excluded: a pair of sites left out while one holds skew on an acceptance the counter cannot stamp");
        above.Count("Excluded: an exclusion with no ceiling named");
        Assert.Equal(3, Floors.AboveCeilings(above).Count);
    }

    /// <summary>
    /// Ruling V1 of the second review: the identifier order is drawn from the seed apart from the incarnation order, so
    /// all four pairings occur among seeds 1 to 64; a history that names its order is run so, whatever its seed; and the
    /// world's spec carries it.
    /// </summary>
    [Fact]
    public void The_identifier_order_is_drawn_from_the_seed_apart_from_the_incarnation_order()
    {
        var pairs = Enumerable.Range(1, 64).Select(s => (WorldRun.IncarnationsFall((ulong)s), WorldRun.IdentifiersFall((ulong)s))).Distinct().Count();
        Assert.Equal(4, pairs);
        var history = new History(1UL, true, []);
        Assert.Equal(WorldRun.IdentifiersFall(1UL), WorldRun.SpecFor(history).OrderedIdentifiersFall);
        Assert.True(WorldRun.SpecFor(history with { IdentifiersFall = true }).OrderedIdentifiersFall);
        Assert.False(WorldRun.SpecFor(history with { IdentifiersFall = false }).OrderedIdentifiersFall);
        Assert.Null(History.FromJson(history.ToJson()).IdentifiersFall);
        Assert.True(History.FromJson((history with { IdentifiersFall = true }).ToJson()).IdentifiersFall);
    }

    /// <summary>
    /// Ruling V1 of the second review: among the core seeds, and among the fixed histories built by hand, identifiers of
    /// one millisecond rise in some runs and fall in others. Prints which run has which (both orders, identifiers then
    /// incarnations), for the write-up.
    /// </summary>
    [Fact]
    public void The_fixed_seeds_and_the_fixed_histories_run_both_identifier_orders()
    {
        static string Order(bool falls) => falls ? "falling" : "rising";
        var seeds = FixedSeedRuns.Seeds.Concat(FixedSeedRuns.ExtendedSeeds)
            .Select(s => (Name: "seed " + s.ToString(CultureInfo.InvariantCulture), Core: FixedSeedRuns.Seeds.Contains(s), Identifiers: WorldRun.IdentifiersFall(s), Incarnations: WorldRun.IncarnationsFall(s)))
            .ToList();
        var histories = FixedSeedRuns.Histories
            .Select(h => (Name: h.Name, Core: true, Identifiers: WorldRun.IdentifiersFall(h.History), Incarnations: WorldRun.IncarnationsFall(h.History.Seed)))
            .ToList();
        foreach (var run in seeds.Concat(histories))
        {
            output.WriteLine($"{run.Name}: identifiers {Order(run.Identifiers)}, incarnations {Order(run.Incarnations)}");
        }

        Assert.Equal(2, seeds.Where(s => s.Core).Select(s => s.Identifiers).Distinct().Count());
        Assert.Equal(2, histories.Select(h => h.Identifiers).Distinct().Count());
    }

    /// <summary>
    /// Round fifteen (ruling F5): the assumption the ordered incarnations rest on, held for both hosts. Each world's
    /// sites initialise, then B is backed up and restored isolated beside, so B#2 adopts an incarnation after B#1's: the
    /// two order as the seed's option says, rising or falling, in the product's world and in the model's, and each
    /// carries the world's counter in its leading bytes. It fails if either implementation stops drawing an incarnation
    /// identifier as one random fill of 16 bytes. Seeds of both options are run.
    /// </summary>
    [Theory]
    [InlineData(Implementation.Product)]
    [InlineData(Implementation.Model)]
    public async Task Incarnations_adopted_in_turn_order_as_the_worlds_option_says(Implementation implementation)
    {
        var seeds = Enumerable.Range(1, 64).Select(s => (ulong)s).ToList();
        var chosen = seeds.Where(WorldRun.IncarnationsFall).Take(2).Concat(seeds.Where(s => !WorldRun.IncarnationsFall(s)).Take(2)).ToList();
        Assert.Equal(4, chosen.Count);
        foreach (var seed in chosen)
        {
            var falling = WorldRun.IncarnationsFall(seed);
            await using var world = await WorldRun.Create(implementation, new History(seed, false,
            [
                new TakeBackupStep(1, "B", "b1"),
                new RestoreBackupStep(2, "b1", false, false, false, false, null),
                new CompleteRestoreStep(3, "B"),
            ]));
            var first = (await world.Observe.Replication(world.Site("B")!)).CurrentIncarnation;
            foreach (var step in new Step[] { new TakeBackupStep(1, "B", "b1"), new RestoreBackupStep(2, "b1", false, false, false, false, null), new CompleteRestoreStep(3, "B") })
            {
                var result = await world.Execute(step);
                Assert.True(result.Error is null && (result.Skipped is null || step is CompleteRestoreStep), $"step {step.Id}: {result.Skipped} {result.Error}");
            }

            var site = world.Site("B")!;
            Assert.Equal(2, site.Instance);
            var second = (await world.Observe.Replication(site)).CurrentIncarnation;
            var (a, b) = (first.Value.ToString("D"), second.Value.ToString("D"));
            output.WriteLine($"{implementation} seed {seed} falling {falling}: B#1 {a}, B#2 {b}");
            Assert.Equal(falling ? 1 : -1, Math.Sign(string.CompareOrdinal(a, b)));
            Assert.All(new[] { a, b }, id => Assert.StartsWith(falling ? "ffffffff-" : "00000000-", id, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// Round fifteen (ruling F6, l62): the convergence point completes a restore whose adoption was refused because
    /// the logical counter could not stamp it, as an operator would, once the clock has moved past the counter's
    /// millisecond, so that the adoption decision 61 attempts again at each completion is made. B takes a forged copy
    /// of A's page at the largest counter, is backed up, and is restored rejoining beside, stopped, degraded: B#2's
    /// adoption is refused for the counter. A second passes, then the convergence point. Without F6 the convergence
    /// point leaves B#2 unadopted and the invariant reports it left replaying.
    /// </summary>
    [Fact]
    public async Task The_convergence_point_completes_a_restore_refused_for_the_counter_once_the_clock_has_moved()
    {
        var history = new History(1UL, false,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new CreatePageStep(4, "A", "g4", "r4", "p2", null, "text 4"),
            new PullStep(5, "B", "A", "Through", ["c4.0"], 0, 0L, null, false, null),
            new ForgeStep(6, "B", "c4.0", "MaximalCounter"),
            new TakeBackupStep(7, "B", "b7"),
            new RestoreBackupStep(8, "b7", true, true, false, true, null),
            new ClockChangeStep(9, null, "Elapse", 1L, false, 0L),
            new ConvergeStep(10),
        ]);

        var report = await Oracle.Run(history, new OracleOptions { Trace = true });
        var trace = report.Trace.ToString();
        output.WriteLine(report.Summary());
        output.WriteLine(trace);

        Assert.False(report.Failed, report.Summary());
        var restore = trace[trace.IndexOf("== step 8:", StringComparison.Ordinal)..trace.IndexOf("== step 9:", StringComparison.Ordinal)];
        var converge = trace[trace.IndexOf("== step 10:", StringComparison.Ordinal)..];
        foreach (var side in new[] { "product", "model" })
        {
            Assert.Matches($@"(?m)^  {side} outcome: .*ReadOnlyReason = LogicalCounterExhausted", restore);
            Assert.Matches($@"(?m)^  {side} outcome: .*action CompleteRestore\{{Site=SiteRef\{{Instance=2, Name=""B""\}}\}}", converge);
        }
    }

    /// <summary>
    /// Round eighteen, part nine (seed 1233): the search of R1 reads, without running it, the order a seed gives the
    /// model's points, as the cooperative scheduler draws turns. Seeds the trace of seed 1233 ran the model's race under,
    /// with its schedules there (a pull of four points first, an expunge of five second); and the number of orders.
    /// </summary>
    [Theory]
    [InlineData(838UL, "SFSSFSSFF")]
    [InlineData(18191216273989562255UL, "SSSSFSFFF")]
    [InlineData(3991235372060557415UL, "FFSSSFSSF")]
    [InlineData(67UL, "SSSSFFFSF")]
    public void The_search_of_a_race_reads_the_order_a_seed_gives_the_models_points(ulong seed, string order)
    {
        Assert.Equal(order, Oracle.OrderOf(seed, 4, 5));
        Assert.Equal(126, Oracle.Orders(4, 5));
        Assert.Equal(252, Oracle.Orders(5, 5));
        Assert.Equal(1, Oracle.Orders(0, 3));
    }

    /// <summary>
    /// Decision 148's round: a search tries each distinct order of the model's points once, and counts the points as the most that a schedule has shown. The first pull here ends after one turn in the
    /// first schedule, its instance found gone back, and takes six where nothing comes between; the search goes on to all 210 orders of six and four, and does not stop at the five of one and four.
    /// </summary>
    [Fact]
    public void The_search_of_a_race_goes_on_where_a_later_schedule_shows_more_points()
    {
        var orders = new RaceOrders();
        orders.Ran([5553654369933242915UL], "S S S S F");
        Assert.Equal("1 distinct order(s) of 5", orders.ToString());
        Assert.False(orders.Wants(5553654369933242915UL));
        orders.Ran([5417097031008819315UL], "F F F F F F S S S S");
        Assert.Equal("2 distinct order(s) of 210", orders.ToString());

        for (var seed = 0UL; orders.GoesOn; seed++)
        {
            if (orders.Wants(seed))
            {
                orders.Ran([seed], "F F F F F F S S S S");
            }
        }

        Assert.Equal("210 distinct order(s) of 210, all of them", orders.ToString());
    }

    /// <summary>The same for more orders than are covered, for two repetitions run together, and for tries that show no race: each search ends.</summary>
    [Fact]
    public void The_search_of_a_race_ends()
    {
        var many = new RaceOrders();
        many.Ran([1UL], "F F F F F F F S S S S S S S");
        var two = new RaceOrders();
        two.Ran([1UL, 2UL], "F F S S", "F F S S");
        Assert.Equal("1 distinct order(s) of 36", two.ToString());
        var lost = new RaceOrders();
        for (var seed = 2UL; many.GoesOn || two.GoesOn || lost.GoesOn; seed++)
        {
            if (many.GoesOn && many.Wants(seed))
            {
                many.Ran([seed], "F F F F F F F S S S S S S S");
            }

            if (two.GoesOn && two.Wants(seed, seed * 31))
            {
                two.Ran([seed, seed * 31], "F F S S", "F F S S");
            }

            if (lost.GoesOn && lost.Wants(seed))
            {
                lost.Lost();
            }
        }

        Assert.Equal("24 distinct order(s) of 3432", many.ToString());
        Assert.Equal("36 distinct order(s) of 36, all of them", two.ToString());
    }

    /// <summary>The same for numbers of turns whose orders a <see cref="long"/> does not hold, of one repetition or of two together: they are counted to a most, and the search still tries its 24.</summary>
    [Theory]
    [InlineData(20, 40, 2)]
    [InlineData(12, 60, 2)]
    [InlineData(31, 31, 1)]
    [InlineData(34, 34, 1)]
    [InlineData(400, 400, 3)]
    public void The_search_of_a_race_counts_its_orders_to_a_most(int first, int second, int repetitions)
    {
        Assert.Equal(int.MaxValue, Oracle.Orders(first, second));
        string[] schedules = [.. Enumerable.Repeat(new string('F', first) + new string('S', second), repetitions)];
        ulong[] Seeds(ulong n) => [.. Enumerable.Range(0, repetitions).Select(r => (n * 31) + (ulong)r)];
        var orders = new RaceOrders();
        orders.Ran(Seeds(1UL), schedules);
        Assert.Equal("1 distinct order(s) of 2147483647 or more", orders.ToString());
        for (var n = 2UL; orders.GoesOn; n++)
        {
            if (orders.Wants(Seeds(n)))
            {
                orders.Ran(Seeds(n), schedules);
            }
        }

        Assert.Equal("24 distinct order(s) of 2147483647 or more", orders.ToString());
    }

    /// <summary>A search whose time is spent runs its 24 schedules all the same, then ends and says why; one that has tried every order says that.</summary>
    [Fact]
    public void The_search_of_a_race_ends_once_its_time_is_spent()
    {
        var spent = false;
        var late = new RaceOrders(() => spent);
        var early = new RaceOrders(() => true);
        var few = new RaceOrders(() => true);
        few.Ran([0UL], "F S");
        for (var seed = 1UL; late.GoesOn || early.GoesOn || few.GoesOn; seed++)
        {
            if (late.GoesOn && late.Wants(seed))
            {
                late.Ran([seed], "F F F F F S S S S S");
                spent = late.ToString().StartsWith("40 ", StringComparison.Ordinal);
            }

            if (early.GoesOn && early.Wants(seed))
            {
                early.Ran([seed], "F F F F F S S S S S");
            }

            if (few.GoesOn && few.Wants(seed))
            {
                few.Ran([seed], "F S");
            }
        }

        Assert.Equal("40 distinct order(s) of 252, stopped by its limit of time", late.ToString());
        Assert.Equal("24 distinct order(s) of 252, stopped by its limit of time", early.ToString());
        Assert.Equal("2 distinct order(s) of 2, all of them", few.ToString());
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [GeneratedRegex(@"^  (?<side>product|model) tx (?<tx>\d+) at A#2: .*released [^|]*PageRevision AddRevision[^|]*?(?:brought by [^;|]* in tx (?<brought>\d+)[^|]*?)+$", RegexOptions.Multiline)]
    private static partial Regex Release();

    [GeneratedRegex(@"^  (?<side>product|model) tx (?<tx>\d+) at A#2: ", RegexOptions.Multiline)]
    private static partial Regex Transaction();
}
