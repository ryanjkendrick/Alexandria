using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rules T-1 (the sequence follows commit order), T-2 (the HLC follows commit order) and T-3 (an
// HLC is total), case C-001, which passes at P0-8: these tests create only projects and read only
// the log, the replication state and the alerts, and none pulls. C-001 is honest only with real
// concurrency: its race runs at transaction boundaries on SQLite and on two threads on PostgreSQL
// (package P0-19). The race of a write against a pull asserts what the received cursor of D-5 may
// pass, and is attached to C-017 (D-5), whose package first has the exchange.
//
// What cannot be shown here:
// - T-1's clause that a reader never sees a sequence before every lower one is visible. It needs two
//   writers and a reader at once, and a race has two actions; it is left to the PostgreSQL proofs of
//   package P0-19.
// - The overflow of the logical counter (T-5): no contract step reaches 2^32 stamps in a millisecond.
// - The tie-break of T-3 between rows of one transaction: no write stamps two rows that a rule
//   compares with one HLC, and two transactions never share one.
public sealed class CommitOrderTests
{
    // ---- C-001 ------------------------------------------------------------------------------

    [CaseFact("C-001", "T-1", "T-2")]
    public async Task C001_writes_that_commit_against_each_other_take_gap_free_sequences_whose_order_is_the_order_of_their_hlcs()
    {
        await using var w = await SpecWorld.TwoSites();
        var written = new List<ValueList<ChangeRef>>();
        var firstBelow = 0;
        var firstAbove = 0;

        var report = await w.Race<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(
            "two project creations at one site",
            (world, repetition) => Task.FromResult(new RacePair<WriteOutcome<EntityRef>, WriteOutcome<EntityRef>>(
                new CreateProject(world.A, world.Admin, $"p{repetition}", $"P {repetition}"),
                new CreateProject(world.A, world.Admin, $"q{repetition}", $"Q {repetition}"))),
            (_, run) =>
            {
                run.First.AssertCommitted("the first creation");
                run.Second.AssertCommitted("the second creation");
                var first = Assert.Single(run.First.Changes);
                var second = Assert.Single(run.Second.Changes);
                Assert.NotEqual(first.Hlc, second.Hlc);
                Assert.NotEqual(first.Coordinates.Sequence, second.Coordinates.Sequence);
                Assert.True(
                    first.Coordinates.Sequence < second.Coordinates.Sequence == first.Hlc < second.Hlc,
                    $"T-2: the HLC is taken under the exclusion that allocates the sequence, so their orders agree (schedule {run.Schedule}).");
                if (first.Coordinates.Sequence < second.Coordinates.Sequence)
                {
                    firstBelow++;
                }
                else
                {
                    firstAbove++;
                }

                return Task.CompletedTask;
            });

        Assert.Equal(100, report.Runs.Count);

        // On the in-memory engine the scheduler draws the order from the race's fixed seed, so both
        // orders are certain to occur; on PostgreSQL the database decides the order, and package P0-19
        // decides whether this assertion applies there.
        Assert.True(firstBelow > 0 && firstAbove > 0, $"The race exercised one order only ({firstBelow} with the first action committed first, {firstAbove} with the second).");
        foreach (var run in report.Runs)
        {
            written.Add(run.First.Changes);
            written.Add(run.Second.Changes);
        }

        var stream = await w.CurrentStream(w.A);
        var own = (await w.Log(w.A)).Changes
            .Where(c => c.Envelope.Coordinates.Stream == stream)
            .Select(c => c.Ref)
            .OrderBy(c => c.Coordinates.Sequence)
            .ToList();
        AssertGapFree(own);
        for (var i = 1; i < own.Count; i++)
        {
            Assert.True(own[i - 1].Hlc <= own[i].Hlc, $"T-2: the HLC follows the sequence, but {own[i].Coordinates} is stamped below {own[i - 1].Coordinates}.");
        }

        AssertTransactionsInCommitOrder(written);
    }

    // The two refusals of an absent target that an earlier version of this test also wrote need rows
    // of a later package, and no case of that package lists T-1; the refusal of the clock guard, which
    // comes at the moment a write would be stamped, is the one that shows a refused write takes no
    // sequence.
    [CaseFact("C-001", "T-1")]
    public async Task C001_a_write_the_clock_guard_refuses_takes_no_sequence_so_the_next_committed_change_follows_without_a_gap()
    {
        await using var w = await SpecWorld.TwoSites();
        var before = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "before", "Before"));

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromDays(30)));
        (await w.Act(new CreateProject(w.A, w.Admin, "jumped", "Jumped")))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockJumped);
        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromDays(30)));

        var after = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After"));
        var last = before.Last().Coordinates;
        var next = Assert.Single(after.Changes).Coordinates;
        Assert.Equal(last.Stream, next.Stream);
        Assert.Equal(last.Sequence.Value + 1, next.Sequence.Value);
    }

    [CaseFact("C-001", "T-2")]
    public async Task C001_a_change_in_the_log_carries_the_one_hlc_of_the_transaction_that_wrote_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var outcomes = new List<WriteOutcome<EntityRef>>();
        for (var i = 0; i < 3; i++)
        {
            outcomes.Add(await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"k{i}", $"Project {i}")));
        }

        var log = await w.Log(w.A);
        foreach (var outcome in outcomes)
        {
            Assert.NotNull(outcome.Hlc);
            var change = Assert.Single(outcome.Changes);
            Assert.Equal(outcome.Hlc, change.Hlc);
            var stored = Assert.Single(log.Changes, c => c.Ref.Id == change.Id);
            Assert.Equal(outcome.Hlc, stored.Envelope.Hlc);
        }
    }

    [CaseFact("C-001", "T-3")]
    public async Task C001_every_hlc_names_the_site_and_incarnation_that_stamped_it_and_no_two_transactions_share_one()
    {
        await using var w = await SpecWorld.TwoSites();

        // No time passes between these writes, at either site.
        var a1 = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "a1", "A1"));
        var a2 = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "a2", "A2"));
        var b1 = await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "b1", "B1"));

        var atA = await w.Replication(w.A);
        var atB = await w.Replication(w.B);
        foreach (var hlc in new[] { a1.Hlc!.Value, a2.Hlc!.Value })
        {
            Assert.Equal(atA.Site, hlc.Site);
            Assert.Equal(atA.CurrentIncarnation, hlc.Incarnation);
        }

        Assert.Equal(atB.Site, b1.Hlc!.Value.Site);
        Assert.Equal(atB.CurrentIncarnation, b1.Hlc!.Value.Incarnation);
        Assert.True(a2.Hlc > a1.Hlc, "T-3: two transactions at one site in the same millisecond have distinct, ordered HLCs.");
        Assert.NotEqual(a1.Hlc, b1.Hlc);
        Assert.NotEqual(a2.Hlc, b1.Hlc);
    }

    // ---- D-5, on C-017 -----------------------------------------------------------------------

    [CaseFact("C-017", "D-5")]
    public async Task D5_a_pull_that_runs_against_commits_never_advances_the_received_cursor_past_a_change_not_durably_stored()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var stream = await w.CurrentStream(w.A);
        var written = new List<ChangeRef>();
        var delivered = 0;
        var notDelivered = 0;

        var report = await w.Race<WriteOutcome<PageCreated>, DeliveryReport>(
            "a write at A against a pull of B from A",
            (world, repetition) => Task.FromResult(new RacePair<WriteOutcome<PageCreated>, DeliveryReport>(
                new CreatePage(world.A, world.Admin, project, $"Page {repetition}", "Text"),
                Pull.Everything(world.B, world.A))),
            async (world, run) =>
            {
                run.First.AssertCommitted("the page creation");
                run.Second.AssertExchange(ExchangeResult.Completed);
                written.AddRange(run.First.Changes);
                if (run.Second.Got(run.First.Changes[0]) is null)
                {
                    notDelivered++;
                }
                else
                {
                    delivered++;
                }

                var received = (await world.Replication(world.B)).CursorOf(stream)?.Received ?? Sequence.Zero;
                var heldAtB = (await world.Log(world.B)).Changes.Select(c => c.Ref.Id).ToHashSet();
                foreach (var change in written.Where(c => c.Coordinates.Sequence <= received))
                {
                    Assert.Contains(change.Id, heldAtB);
                }
            });

        Assert.Equal(100, report.Runs.Count);

        // On the in-memory engine the scheduler draws the order from the race's fixed seed, so both
        // outcomes are certain to occur; on PostgreSQL the database decides the order, and package
        // P0-19 decides whether this assertion applies there.
        Assert.True(delivered > 0 && notDelivered > 0, $"The race exercised one order only ({delivered} pulls brought their repetition's page, {notDelivered} did not).");
        await w.Pull(w.B, w.A);

        var head = written.Max(c => c.Coordinates.Sequence);
        Assert.Equal(head, (await w.Replication(w.B)).CursorOf(stream)?.Applied);
        var held = (await w.Log(w.B)).Changes.Select(c => c.Ref.Id).ToHashSet();
        Assert.All(written, c => Assert.Contains(c.Id, held));
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- Helpers -----------------------------------------------------------------------------

    private static void AssertGapFree(IReadOnlyList<ChangeRef> ordered)
    {
        Assert.NotEmpty(ordered);

        // I-1: the first change of an incarnation has sequence 1; zero means none.
        Assert.Equal(1, ordered[0].Coordinates.Sequence.Value);
        for (var i = 1; i < ordered.Count; i++)
        {
            Assert.True(
                ordered[i].Coordinates.Sequence.Value == ordered[i - 1].Coordinates.Sequence.Value + 1,
                $"T-1: the sequence is gap-free per origin incarnation, but {ordered[i].Coordinates} follows {ordered[i - 1].Coordinates}.");
        }
    }

    private static void AssertTransactionsInCommitOrder(IEnumerable<ValueList<ChangeRef>> writes)
    {
        var ordered = writes.OrderBy(t => t.Min(c => c.Coordinates.Sequence)).ToList();
        foreach (var transaction in ordered)
        {
            Assert.Single(transaction.Select(c => c.Hlc).Distinct());
        }

        for (var i = 1; i < ordered.Count; i++)
        {
            var earlier = ordered[i - 1];
            var later = ordered[i];
            Assert.True(
                earlier.Max(c => c.Coordinates.Sequence) < later.Min(c => c.Coordinates.Sequence),
                "T-1, T-2: the sequence and the HLC are taken under one exclusion, so one transaction's changes are not interleaved with another's.");
            Assert.True(
                earlier[0].Hlc < later[0].Hlc,
                $"T-2, T-3: a transaction that commits later has the higher HLC, and no two share one ({earlier[0].Coordinates} and {later[0].Coordinates}).");
        }
    }
}
