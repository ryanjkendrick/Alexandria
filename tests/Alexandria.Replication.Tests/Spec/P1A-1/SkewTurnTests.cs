using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Case C-180 (D-5, T-4, T-3; decision 138): a change that the skew check holds at its turn has had its turn, though
// the clock moves afterwards. The bound is 60 s.
public sealed class SkewTurnTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    /// <summary>What the higher site's stream brings, and what becomes of it.</summary>
    public enum Higher
    {
        Applied,

        /// <summary>It passes the skew check and then waits, of a type this build does not know.</summary>
        Waits,

        /// <summary>A purge that is released follows it, and another change of the stream follows that.</summary>
        WithAPurge,
    }

    // The observer is B restored from a backup, so that two streams reach it: A's, of the lower site, and that of the
    // instance of B it replaced. A's clock is 130 s ahead and the other's 80 s. Both changes are deferred, 30 s
    // go by, and at one handshake A's stands at T+100 s and the other at T+50 s, which passes and takes the clock there.
    // Catches: a second turn for a change held for skew, because another has left the buffer or moved the clock; the
    // judging begun again after a released purge, with the same effect; a change held for good.
    [CaseTheory("C-180", "D-5", "T-4", "T-3", Phase = "1A")]
    [InlineData(Higher.Applied)]
    [InlineData(Higher.Waits)]
    [InlineData(Higher.WithAPurge)]
    public async Task C180_a_change_held_for_skew_at_its_turn_stays_held_though_a_later_one_moves_the_clock_and_the_next_judging_passes_it(Higher higher)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        var (project, kept, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Purged", "Text"))).Value.Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.Skew(w.B, 80 * Second);
        var ofB = new List<ChangeRef> { await LabelAssertCommitted(w, w.B, "of B") };
        if (higher == Higher.WithAPurge)
        {
            ofB.AddRange((await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "removed at once"))).Changes);
            ofB.Add(await LabelAssertCommitted(w, w.B, "of B, after its purge"));
        }

        await w.Skew(w.A, 130 * Second);
        ChangeRef[] ofA =
        [
            (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, kept) { Title = "Renamed" })).Last(),
            (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, kept) { Position = "z" })).Last(),
        ];
        await w.Pull(w.A, w.B);
        if (higher == Higher.Waits)
        {
            await w.SetBuild(w.B, Builds.Unknown(EntityKind.Label, OperationKind.Create));
        }

        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true, WallClockOffset = TimeSpan.Zero });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "B restored to open degraded");
        var observer = restored.Instance;
        await w.Heal(w.A, observer);
        await w.Pull(observer, w.A);
        var before = await w.Replication(observer);
        Assert.All(ofA.Concat(ofB), c => before.AssertBufferHolds(c, BufferReason.ClockSkew));
        await w.Elapse(30 * Second);

        var first = (await w.Handshake(observer, w.A)).AssertExchange(ExchangeResult.Completed);

        var after = await w.Replication(observer);
        if (higher == Higher.Waits)
        {
            after.AssertBufferHolds(ofB[0], BufferReason.UnknownOperation);
        }
        else
        {
            Assert.All(ofB, c => first.FromBufferOf(c).AssertDisposition(ChangeDisposition.Applied, "a change 50 seconds ahead"));
        }

        Assert.All(ofA, c => after.AssertBufferHolds(c, BufferReason.ClockSkew));

        // The clock stands at the changes of B now, within the bound of A's.
        var second = (await w.Handshake(observer, w.A)).AssertExchange(ExchangeResult.Completed);
        Assert.All(ofA, c => second.FromBufferOf(c).AssertDisposition(ChangeDisposition.Applied, "a change held for skew, at the next judging"));
    }

    // One batch: a change 60.6 s ahead when it is judged, a purge 60.7 s ahead, its audit event and one more. B's wall clock
    // moves by a second when the first of them is held, between the parts that the purge cuts the batch in. A side whose
    // batch is one part has deferred all of them by then, and that is right too.
    // Catches: the reference time read again for the purge, which then passes: it is applied before a change of the same
    // stream that precedes it.
    [CaseFact("C-180", "D-5", "T-4", "T-3", Phase = "1A")]
    public async Task C180_a_batch_that_a_purge_cuts_in_parts_defers_all_that_follows_a_deferred_change_though_the_clock_moves_between_them()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromSeconds(60.7));
        var held = new List<ChangeRef> { await LabelAssertCommitted(w, w.A, "before the purge") };
        await w.Elapse(TimeSpan.FromMilliseconds(100));
        held.AddRange((await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at once"))).Changes);
        held.Add(await LabelAssertCommitted(w, w.A, "after the purge"));

        var pulled = await w.Act(new Interrupted<DeliveryReport>(
            Pull.Everything(w.B, w.A), w.B, new Moment.Held(held[0]), new Interruption.Clock(new ClockStep.Elapse(Second))));

        Assert.NotEqual(MomentReached.Never, pulled.Moment);
        var after = await w.Replication(w.B);
        Assert.All(held, c => after.AssertBufferHolds(c, BufferReason.ClockSkew));

        await w.Pull(w.B, w.A);
        (await w.Replication(w.B)).AssertBufferEmpty();
        Assert.True((await w.Registers(w.B)).PurgeSet.ContainsKey(page.Id));
    }
}
