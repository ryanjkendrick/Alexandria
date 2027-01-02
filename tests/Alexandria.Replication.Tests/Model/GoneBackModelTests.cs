using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's own tests of package P1A-0 for what the specification tests do not reach: the two sentences decision 92 added to I-3, and the identifier I-10 keeps with
// each cursor, where the change at the compared position was rejected or buffered, where the reporter pruned its row there, and where a backup or a seed carried the
// cursor. Each test of the identifier ends with a site that has gone back being found: without the identifier, comparing sequences alone finds nothing there. These run
// on the model alone, whichever implementation the run selects.
public sealed class GoneBackModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- The report of an instance that has gone back (decision 168) -------------------------------------------------------------------------------------

    // I-10: the report "names no incarnation where the instance had adopted none, and otherwise the one that the instance wrote under when it stopped, also at a site that was never restored". B#1 was never
    // restored. It is put back to before a project that A#1 holds, and A#1 shows it that it has gone back; or A#2, which holds no more of B#1's stream than B#1 does, tells it before that that B#2, restored
    // beside it, has retired it, and it names its own incarnation all the same.
    [RuleTheory("I-10", "K-2")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task I10_an_instance_that_has_gone_back_names_the_incarnation_it_wrote_under_also_where_it_was_retired_first(bool retiredFirst)
    {
        await using var w = await ModelWorld(WorldSpec.TwoSites);
        await w.Settle();
        var own = (await w.Replication(w.B)).CurrentIncarnation;
        var (ofA, ofB) = (await w.TakeBackup(w.A), await w.TakeBackup(w.B));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "lost", "Lost at B"));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(ofB);
        if (retiredFirst)
        {
            await w.Cut(w.A, w.B);
            var a2 = (await w.Restore(new RestoreBackup(ofA) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
            var b2 = (await w.Restore(new RestoreBackup(ofB) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
            await w.Heal(a2, b2);
            (await w.Handshake(a2, b2)).AssertExchange(ExchangeResult.Completed);
            await w.Heal(a2, w.B);
            (await w.Handshake(w.B, a2)).AssertExchange(ExchangeResult.Completed);
            var told = await w.Replication(w.B);
            AssertSetup(told.Mode == SiteMode.Open && told.ReadOnly == ReadOnlyReason.IncarnationRetired, $"B#1 to have learned that it is retired ({told.Mode}, {told.ReadOnly})");
            await w.Heal(w.A, w.B);
        }

        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.GoneBack);

        Assert.Equal(SiteMode.GoneBack, (await w.Replication(w.B)).Mode);
        foreach (var report in new[] { await w.Act(new CompleteRestore(w.B)), await w.Act(new EnableReplication(w.B)) })
        {
            Assert.Equal((RestoreStep.GoneBack, own, RefusalKind.ReadOnly), (report.Step, report.Incarnation, report.Refusal?.Kind));
        }
    }

    // ---- I-3 (decision 92) --------------------------------------------------------------------------------------------------------------------------------

    // I-3: the fence is "the maximum of the reported fence and its own received sequence for that incarnation, which counts what the transaction in hand has admitted
    // of that stream". In the unregistered world A holds no row for B. B writes, is backed up, and writes again; it is restored beside its running instance (B#2) with
    // the link down, so B#2 retires B#1 at what its backup holds. A takes B#2's report and keeps it, holding no row for B (I-5). A then pulls B#1, whose first change is
    // B's row: the transaction that brings the row merges the reports kept at its end, after every change it admits, so the fence counts all of them and turns none away.
    [RuleFact("I-3", "I-5")]
    public async Task I3_a_fence_merged_when_the_site_row_arrives_counts_every_change_that_transaction_admitted()
    {
        await using var w = await ModelWorld(WorldSpec.TwoSites with { RegisterPeers = false });
        var b1 = (await w.Replication(w.B)).CurrentIncarnation;
        var siteB = (await w.Replication(w.B)).Site;
        AssertSetup((await w.Replication(w.A)).Incarnations.All(i => i.Site != siteB), "A to know nothing of B's incarnations");
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "early", "Early"));
        var backup = await w.TakeBackup(w.B);
        var late = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "late", "Late"))).Last();
        await w.Cut(w.A, w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await w.Heal(w.A, w.B);
        await w.Heal(w.A, b2);
        var reported = (await w.Replication(b2)).Incarnations.Single(i => i.Incarnation == b1).Fence;
        AssertSetup(reported < late.Coordinates.Sequence, "B#2 to retire B#1 below its last change");
        AssertSetup((await w.Pull(w.A, b2, new PullSelection.HandshakeOnly())).Result == ExchangeResult.Completed, "B#2 to answer A's handshake");
        AssertSetup((await w.Replication(w.A)).Incarnations.All(i => i.Site != siteB), "A to keep B#2's report, holding no row for B");

        var pulled = await w.Pull(w.A, w.B);

        pulled.Got(late).AssertDisposition(ChangeDisposition.Applied, "B#1's last change at A");
        var atA = await w.Replication(w.A);
        Assert.Equal(late.Coordinates.Sequence, atA.Incarnations.Single(i => i.Incarnation == b1).Fence);
        Assert.Equal(late.Coordinates.Sequence, atA.CursorOf(late.Coordinates.Stream)?.Received);
    }

    // I-3: "No transaction commits a fence below the received sequence it commits beside it." A has received B's stream through B's last change; B is restored in place
    // from an older backup with the link down, so B#2 retires B#1 at what its backup holds, below what A received. A pulls B#2 and learns that B#1 is retired: the fence it
    // sets is the received sequence beside it, not the lower one reported. Neither side has gone back: B#2 holds no row of B#1's stream at what A reports of it.
    [RuleFact("I-3", "I-10")]
    public async Task I3_a_fence_reported_below_what_the_site_has_received_is_raised_to_it()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var b1 = (await w.Replication(w.B)).CurrentIncarnation;
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "early", "Early"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var late = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "late", "Late"))).Last();
        await w.Settle();
        AssertSetup((await w.Replication(w.A)).CursorOf(late.Coordinates.Stream)?.Received == late.Coordinates.Sequence, "A to have received B#1's last change");
        await w.Cut(w.A, w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true })).Instance;
        await w.Heal(w.A, b2);
        AssertSetup((await w.Replication(b2)).Incarnations.Single(i => i.Incarnation == b1).Fence < late.Coordinates.Sequence, "B#2 to retire B#1 below what A received");

        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);

        var atA = await w.Replication(w.A);
        Assert.Equal(late.Coordinates.Sequence, atA.Incarnations.Single(i => i.Incarnation == b1).Fence);
        Assert.Equal(late.Coordinates.Sequence, atA.CursorOf(late.Coordinates.Stream)?.Received);
        await AssertNotGoneBack(w, w.A, b2);
    }

    // ---- I-10: the change at the compared position -----------------------------------------------------------------------------------------------------------

    // D-5, I-10: a change rejected as coordinates reused still moves the received cursor, and the identifier kept is the one received, not that of the row held there.
    // A writes; a change forged at the coordinates of A's last change reaches B first, and B then receives A's own change there, rejected as coordinates reused. What B
    // reports of A's stream names A's change, which A holds: neither stops. A is then put back and writes past: B's report names a change A no longer holds there, and A
    // stops. Comparing sequences alone finds nothing, since A has written past B's position.
    [RuleFact("I-10", "D-5", "D-7")]
    public async Task I10_a_change_rejected_at_the_compared_position_is_named_by_the_cursor_and_finds_a_site_that_went_back()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        var seen = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "Seen"))).Last();
        AssertSetup((await w.DeliverForged(w.B, seen, new Forgery.ReusedCoordinates())).Result == ExchangeResult.Completed, "the forgery to reach B first");

        var pulled = await w.Pull(w.B, w.A);

        pulled.Got(seen).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.CoordinatesReused), "A's own change at B");
        AssertSetup((await w.Replication(w.B)).CursorOf(seen.Coordinates.Stream)?.Received == seen.Coordinates.Sequence, "B's cursor to pass the rejected change (D-5)");
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertNotGoneBack(w, w.A, w.B);

        await WritePastAfterPutBack(w, backup, seen);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.GoneBack);
        await AssertGoneBack(w, w.A, siteB);
    }

    // D-5, I-10: a change buffered still moves the received cursor, with its identifier. A's clock runs ahead of B's beyond the skew bound, so B buffers A's last change
    // for skew; A is put back and writes past it. B pulls: its request names the buffered change where it asks A's stream from, and A, holding another change there,
    // stops and serves nothing.
    [RuleFact("I-10", "D-5", "T-4")]
    public async Task I10_a_change_buffered_at_the_compared_position_is_named_by_the_cursor_and_finds_a_site_that_went_back()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.Skew(w.A, TimeSpan.FromMinutes(5));
        var seen = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "Seen"))).Last();
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        var atB = await w.Replication(w.B);
        AssertSetup(atB.BufferEntryOf(seen) is { Reason: BufferReason.ClockSkew }, "B to hold A's last change in its buffer for skew");
        AssertSetup(atB.CursorOf(seen.Coordinates.Stream)?.Received == seen.Coordinates.Sequence, "B's cursor to count the buffered change (D-5)");

        await WritePastAfterPutBack(w, backup, seen);

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Unreachable);
        await AssertGoneBack(w, w.A, siteB);
    }

    // I-10: the identifier is kept with the cursor "though that change is pruned". B prunes its copy of A's last change, the one at the position it reports; A is put
    // back and writes past it. A pulls: B's report names the change it pruned, and A holds another there: A stops.
    [RuleFact("I-10", "K-1")]
    public async Task I10_a_report_of_a_row_the_reporter_pruned_still_names_the_change_and_finds_a_site_that_went_back()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        var seen = await PrunedAtB(w);

        await WritePastAfterPutBack(w, backup, seen);

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.GoneBack);
        await AssertGoneBack(w, w.A, siteB);
    }

    // ---- I-10: what a backup and a seed carry --------------------------------------------------------------------------------------------------------------

    // A backup carries the identifier kept with each cursor. B prunes its copy of A's last change and is backed up; A is put back and writes past it; B is restored in
    // place from its backup, rejoining. B#2's replay pulls A: its request names the change its backup's cursor kept, which B#2 holds no row of, and A, holding another
    // there, stops and serves nothing.
    [RuleFact("I-10", "I-6")]
    public async Task I10_a_backup_carries_the_identifier_kept_with_each_cursor()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var backupA = await w.TakeBackup(w.A);
        var seen = await PrunedAtB(w);
        var backupB = await w.TakeBackup(w.B);
        await WritePastAfterPutBack(w, backupA, seen);
        var restored = await w.Restore(new RestoreBackup(backupB) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.Adopted && restored.Refusal is null, "B#2 to adopt");

        (await w.Pull(restored.Instance, w.A)).AssertExchange(ExchangeResult.Unreachable);

        await AssertGoneBack(w, w.A, siteB);
    }

    // A seed carries the identifier with each cursor, the exporter's own stream included, though it carries no change. B writes; A is seeded from B (A#2), so A#2
    // holds B's stream through B's last change with no row of it. B is put back and writes past it. A#2 pulls B: its request names the change the seed's cursor
    // carried, and B, holding another there, stops and serves nothing.
    [RuleFact("I-10", "K-4")]
    public async Task I10_a_seed_carries_the_identifier_kept_with_each_cursor()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var backupB = await w.TakeBackup(w.B);
        var seen = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "seen", "Seen"))).Last();
        var seeded = await w.SeedFrom(w.B, w.A);
        AssertSetup(seeded.Step == RestoreStep.Open, "A#2 to open");
        var a2 = seeded.Instance;
        var siteA = (await w.Replication(a2)).Site;
        AssertSetup((await w.Replication(a2)).CursorOf(seen.Coordinates.Stream)?.Received == seen.Coordinates.Sequence, "A#2 to hold B's stream through B's last change");
        await w.PutBack(backupB);
        var first = await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "since1", "Since 1"));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "since2", "Since 2"));
        AssertSetup(first.Last().Coordinates == seen.Coordinates && first.Last().Id != seen.Id, "B to have written another change at the position A#2 holds");

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Unreachable);

        await AssertGoneBack(w, w.B, siteA);
    }

    // ---- Helpers --------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A writes, and B receives it; 91 days on both sites settle and B prunes what A acknowledged, its copy of A's last change among it. Returns that change.
    /// </summary>
    private static async Task<ChangeRef> PrunedAtB(SpecWorld w)
    {
        var seen = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "Seen"))).Last();
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var pruned = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(pruned.Any(c => c.Id == seen.Id), "B to have pruned its copy of A's last change");
        return seen;
    }

    /// <summary>
    /// A is put back to <paramref name="backup"/>, taken before <paramref name="seen"/>, and writes two projects, the first ending at the position of that change with
    /// another change: A has written past what its peer received, so its head is no evidence.
    /// </summary>
    private static async Task WritePastAfterPutBack(SpecWorld w, BackupRef backup, ChangeRef seen)
    {
        await w.PutBack(backup);
        var first = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since1", "Since 1"));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since2", "Since 2"));
        AssertSetup(first.Last().Coordinates == seen.Coordinates && first.Last().Id != seen.Id, "A to have written another change at the position its peer received");
        AssertSetup((await w.Replication(w.A)).Mode == SiteMode.Open, "A to be open, not yet found");
    }

    private static async Task AssertGoneBack(SpecWorld w, SiteRef instance, SiteId peer)
    {
        var r = await w.Replication(instance);
        Assert.Equal(SiteMode.GoneBack, r.Mode);
        Assert.Equal(ReadOnlyReason.GoneBack, r.ReadOnly);
        Assert.Contains((await w.Report(instance)).AssertAlertActive(AlertKind.GoneBack), a => a.Origin == peer);
    }

    private static async Task AssertNotGoneBack(SpecWorld w, SiteRef first, SiteRef second)
    {
        foreach (var instance in new[] { first, second })
        {
            Assert.NotEqual(SiteMode.GoneBack, (await w.Replication(instance)).Mode);
            (await w.Report(instance)).AssertNoActiveAlert(AlertKind.GoneBack);
        }
    }

    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
