using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_0;

// Rule I-10 (a site does not go on from a state its peer has passed): a database put back to an
// earlier state without the restore procedure is found at its next exchange, whichever side asks,
// and stops for good: read-only, out of reach, purging and pruning nothing, with an alert that names
// the peer. Each side names the change it holds at the sequence it reports or asks from, so a site
// that has written past its peer's position is found too. A restore whose loaded rows have gone back
// stops and does not open.
// Cases: C-131 (put back below what the peer received), C-132 (and written past it since), C-133 (a
// backup of such an instance restored with rejoin, the peer holding more or less of the stream than
// the backup). C-131 and C-132 are each shown from both sides: the site that has gone back as the one
// that pulls, and as the one that answers. C-136 (an older instance of the peer, which received what
// the site wrote after going back, meets the instance that replaced it) is the last part.
//
// What must not stop a site sits on the case it is the edge of: a service restarted without going
// back, a site just seeded, a peer that is behind, history pruned at either side, a state put back to
// exactly what the peer holds, a forged change and a buffered one (C-131); a site just restored with
// rejoin (C-133).
//
// The state put back is named by a backup of the same instance (PutBack). The tests write projects,
// whose creation is the first change each write logs; a project's key names what it stands for.
public sealed class GoneBackTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- C-131 -----------------------------------------------------------------------------------

    // A is backed up, writes "lost", and B receives it. A is put back to the backup, so B has received
    // more of A's stream than A has now written. A pulls: B's answer reports how far it has received
    // A's stream, with the identifier of the change there, and A finds it has gone back before it
    // merges anything else of the answer: B's own later write does not reach A. A stops for good: it
    // refuses writes, raises the alert naming B, and takes part in no exchange, either way.
    [CaseFact("C-131", "I-10", Phase = "1A")]
    public async Task C131_a_site_put_back_below_what_its_peer_received_stops_at_the_pull_it_makes_and_is_out_of_reach_from_then_on()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var streamA = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.A);
        var lost = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
        await w.Settle();
        AssertSetup((await w.Replication(w.B)).CursorOf(streamA)?.Received == lost.Last().Coordinates.Sequence, "B to have received A's stream through the write that is then lost");
        var fromB = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "fromb", "From B"))).Value;

        await w.PutBack(backup);
        AssertSetup(!(await w.Registers(w.A)).Projects.ContainsKey(lost.Value.Id), "A's database to hold what the backup holds");
        AssertSetup((await w.Replication(w.A)).Mode == SiteMode.Open, "A to be open, not yet found");

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.GoneBack);
        await AssertGoneBack(w, w.A, siteB);
        Assert.False((await w.Registers(w.A)).Projects.ContainsKey(fromB.Id), "I-10: what the exchange brought is not merged once A finds it has gone back.");

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Unreachable);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Unreachable);
        var settled = await w.Settle();
        Assert.DoesNotContain(settled, r => r.Puller == w.A || r.Responder == w.A);
        await AssertGoneBack(w, w.A, siteB);
    }

    // The same, found from the other side: B pulls first. B's request reports how far B has received
    // A's stream, with the identifier, and A, answering, finds it has gone back and stops before it
    // serves anything: B finds it out of reach, and A tells B nothing, so B's view of A's incarnation
    // is as it was. A stays stopped across a stop and a start of its service, and B goes on.
    [CaseFact("C-131", "I-10", Phase = "1A")]
    public async Task C131_a_site_put_back_below_what_its_peer_received_stops_when_its_peer_pulls_and_serves_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var streamA = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.A);
        var lost = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"))).Last();
        await w.Settle();
        await w.PutBack(backup);

        var served = await w.Pull(w.B, w.A);
        served.AssertExchange(ExchangeResult.Unreachable);
        Assert.Empty(served.Delivered);
        await AssertGoneBack(w, w.A, siteB);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Unreachable);

        var atB = await w.Replication(w.B);
        Assert.Equal(lost.Coordinates.Sequence, atB.CursorOf(streamA)?.Received);
        Assert.True(Assert.IsType<KnownIncarnation>(atB.IncarnationOf(streamA.Incarnation)).IsCurrent, "I-10: A tells B nothing, and its incarnation is not retired by this.");
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.GoneBack);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "fromb", "From B"));

        await w.StopInstance(w.A);
        await w.StartInstance(w.A);
        await AssertGoneBack(w, w.A, siteB);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Unreachable);
    }

    // ---- C-131: rule tests of I-10 ---------------------------------------------------------------

    // A site that has gone back purges and prunes nothing: a row that every peer acknowledged and that
    // is past the minimum age stays. Its incarnation is not retired by stopping: it still lists it as
    // its current one. It is replaced by a seed, which opens and converges with B.
    [CaseFact("C-131", "I-10", Phase = "1A")]
    public async Task C131_a_site_that_has_gone_back_prunes_nothing_keeps_its_incarnation_and_is_replaced_by_a_seed()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var streamA = await w.CurrentStream(w.A);
        var acknowledged = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "acked", "Acknowledged"))).Last();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
        await w.Settle();
        await w.PutBack(backup);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.GoneBack);
        await AssertGoneBack(w, w.A, siteB);

        await w.Elapse(PastTheAge);
        Assert.Empty((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned);
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        Assert.NotNull(await w.StoredChange(w.A, acknowledged));
        var own = Assert.IsType<KnownIncarnation>((await w.Replication(w.A)).IncarnationOf(streamA.Incarnation));
        Assert.True(own.IsCurrent, "I-10: going back does not retire the instance's incarnation; the seed that replaces it does.");

        var seeded = await w.SeedFrom(w.B, w.A);
        Assert.Equal(RestoreStep.Open, seeded.Step);
        var a2 = seeded.Instance;
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.GoneBack);
        await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "after", "After"));
        await w.AssertFreshOk(w.B, a2);
    }

    // ---- C-131: what must not stop a site --------------------------------------------------------

    // A's service stops and starts again within its boot, nothing put back. B has received exactly
    // what A has written. Exchanges both ways complete, and A writes on.
    [CaseFact("C-131", "I-10", Phase = "1A")]
    public async Task C131_a_service_restarted_without_going_back_does_not_stop_either_way()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "before", "Before"));
        await w.Settle();
        await w.RestartServiceWhileOtherRuns(w.A, w.B, TimeSpan.FromSeconds(30));
        await w.StopInstance(w.A);
        await w.StartInstance(w.A);

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertNotGoneBack(w, w.A, w.B);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After"));
        await w.AssertFreshOk(w.A, w.B);
    }

    // B is seeded again from A: the seed carries the cursors, and the seeded instance holds no row of
    // its own retired stream where A reports how far it received it. Neither side stops, either way.
    [CaseFact("C-131", "I-10", Phase = "1A")]
    public async Task C131_a_site_just_seeded_does_not_stop_and_stops_no_one()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "fromb", "From B"));
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "froma", "From A"));

        var seeded = await w.SeedFrom(w.A, w.B);
        Assert.Equal(RestoreStep.Open, seeded.Step);
        var b2 = seeded.Instance;

        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await AssertNotGoneBack(w, w.A, b2);
        await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "seeded", "Seeded"));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After"));
        await w.AssertFreshOk(w.A, b2);
    }

    // B has received only part of A's stream, and A only part of B's. Each reports less than the other
    // has written, with the change it holds there, which the other holds at that sequence too: neither
    // has gone back. Exchanges both ways complete and bring the rest.
    [CaseFact("C-131", "I-10", Phase = "1A")]
    public async Task C131_a_peer_that_is_behind_stops_neither_side_in_either_direction()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var a1 = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "a1", "A1"))).Last();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "a2", "A2"));
        var b1 = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "b1", "B1"))).Last();
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "b2", "B2"));
        (await w.PullThrough(w.B, w.A, a1)).AssertExchange(ExchangeResult.Completed);
        (await w.PullThrough(w.A, w.B, b1)).AssertExchange(ExchangeResult.Completed);

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertNotGoneBack(w, w.A, w.B);
        await w.AssertFreshOk(w.A, w.B);
    }

    // Both sites prune everything acknowledged and aged: A its own rows, at and below the sequence B
    // reports of A's stream, and its copies of B's; B the same. What each reports then comes with the
    // identifier kept with its cursor, and the other holds no row there to compare: nothing is
    // concluded. Neither side stops, either way, and A writes on.
    [CaseFact("C-131", "I-10", Phase = "1A")]
    public async Task C131_history_pruned_at_either_side_stops_neither_side()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var fromA = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "froma", "From A"))).Last();
        var fromB = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "fromb", "From B"))).Last();
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var prunedA = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        var prunedB = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(prunedA.Any(c => c.Id == fromA.Id) && prunedA.Any(c => c.Id == fromB.Id), "A to have pruned its own row and its copy of B's");
        AssertSetup(prunedB.Any(c => c.Id == fromA.Id) && prunedB.Any(c => c.Id == fromB.Id), "B to have pruned its own row and its copy of A's");

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertNotGoneBack(w, w.A, w.B);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After"));
        await w.AssertFreshOk(w.A, w.B);
    }

    // A is put back to a backup taken when B had received exactly what A had written; what A wrote
    // after it reached no one. B has not received more than A has written, and holds at A's head the
    // change A holds there: A has not gone back. It goes on, and the sequence of the write it lost is
    // given to its next one, which B receives.
    [CaseFact("C-131", "I-10", Phase = "1A")]
    public async Task C131_a_database_put_back_to_exactly_what_the_peer_holds_goes_on()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "Seen"));
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var unseen = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "unseen", "Unseen"));
        await w.PutBack(backup);

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertNotGoneBack(w, w.A, w.B);
        var next = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "next", "Next"));
        Assert.Equal(unseen.Changes[0].Coordinates, next.Changes[0].Coordinates);

        await w.Settle();
        var atB = await w.Registers(w.B);
        Assert.True(atB.Projects.ContainsKey(next.Value.Id));
        Assert.False(atB.Projects.ContainsKey(unseen.Value.Id));
        await AssertNotGoneBack(w, w.A, w.B);
        await w.AssertFreshOk(w.A, w.B);
    }

    // A change forged on A's stream at B, at coordinates A will never reach, waits in B's buffer and
    // moves no cursor: it is no part of what B reports of A's stream, and A does not stop.
    [CaseFact("C-131", "I-10", Phase = "1A")]
    public async Task C131_a_change_forged_on_a_sites_stream_at_its_peer_does_not_stop_it()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        var original = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "orig", "Original"))).Changes[0];
        await w.Settle();
        var never = new EntityRef(EntityKind.Project, new EntityId(Guid.Parse("00000000-0000-7000-8000-00000000c131")));
        (await w.DeliverForged(w.B, original, new Forgery.ExtraDependency(never))).AssertExchange(ExchangeResult.Completed);
        var atB = await w.Replication(w.B);
        AssertSetup(atB.Buffer.Any(e => e.Change.Coordinates.Stream == streamA && e.Change.Coordinates.Sequence > original.Coordinates.Sequence), "the forgery to wait at B on A's stream above A's head");

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertNotGoneBack(w, w.A, w.B);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After"));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertNotGoneBack(w, w.A, w.B);
    }

    // A's clock runs ahead of B's by more than the skew bound, so B buffers A's change for skew (T-4).
    // A buffered change still moves B's received cursor (D-5), and the identifier B reports with it is
    // that change's, which A holds there: A does not stop, either way.
    [CaseFact("C-131", "I-10", Phase = "1A")]
    public async Task C131_a_change_buffered_at_the_peer_moves_what_it_reports_and_stops_no_one()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        await w.Skew(w.A, TimeSpan.FromMinutes(5));
        var ahead = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ahead", "Ahead"))).Last();
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        var atB = await w.Replication(w.B);
        AssertSetup(atB.BufferEntryOf(ahead) is { Reason: BufferReason.ClockSkew }, "B to hold A's change in its buffer for skew");
        AssertSetup(atB.CursorOf(streamA)?.Received == ahead.Coordinates.Sequence, "B's received cursor to count the buffered change (D-5)");

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertNotGoneBack(w, w.A, w.B);
    }

    // ---- C-132 -----------------------------------------------------------------------------------

    // A is put back below what B received, then writes past it: A's head is above B's position, so
    // comparing sequences alone would find nothing. A pulls; B reports its position on A's stream with
    // the identifier of the change there, and A holds another change at that sequence: A has gone back
    // and stops. Nothing A wrote since is taken for the stream B holds.
    [CaseFact("C-132", "I-10", Phase = "1A")]
    public async Task C132_a_site_put_back_that_wrote_past_its_peers_position_stops_at_the_pull_it_makes()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var streamA = await w.CurrentStream(w.A);
        var (seen, since) = await PutBackAndWritePast(w);

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.GoneBack);
        await AssertGoneBack(w, w.A, siteB);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Unreachable);
        await w.Settle();

        await AssertNothingWrittenSinceReachedThePeer(w, streamA, seen, since);
    }

    // The same, found from the other side: B pulls first. Its request reports its position on A's
    // stream with the identifier, and asks A's stream from there naming the change it holds. A holds
    // another change there: it has gone back, stops before it serves anything, and B finds it out of
    // reach. Nothing A wrote since reaches B.
    [CaseFact("C-132", "I-10", Phase = "1A")]
    public async Task C132_a_site_put_back_that_wrote_past_its_peers_position_stops_when_its_peer_pulls_and_serves_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var streamA = await w.CurrentStream(w.A);
        var (seen, since) = await PutBackAndWritePast(w);

        var served = await w.Pull(w.B, w.A);
        served.AssertExchange(ExchangeResult.Unreachable);
        Assert.Empty(served.Delivered);
        await AssertGoneBack(w, w.A, siteB);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Unreachable);
        await w.Settle();

        await AssertNothingWrittenSinceReachedThePeer(w, streamA, seen, since);
    }

    // ---- C-133 -----------------------------------------------------------------------------------

    // A goes back and writes, and a backup is taken of it before any exchange finds it out. The backup
    // is restored with rejoin. Where B holds less of A's stream than the backup, B reports its position
    // with a change the loaded rows hold another at; where B holds more, the replay asks A's stream from
    // the backup's head naming the loaded change there, and B holds another. Either way the restore
    // stops where it stands and does not open: it is out of reach, refuses writes and raises the alert
    // naming B, and completing it again answers the same. Nothing it holds reaches B.
    [CaseTheory("C-133", "I-10", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C133_a_backup_of_an_instance_that_had_gone_back_and_written_restored_with_rejoin_stops_and_does_not_open(bool peerHoldsMore)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var (_, wentBack, since) = await BackupOfAnInstanceThatWentBack(w, peerHoldsMore);

        var report = await w.Restore(new RestoreBackup(wentBack) { Rejoin = true });
        Assert.Equal(RestoreStep.GoneBack, report.Step);
        var a2 = report.Instance;
        var r = await w.Replication(a2);
        Assert.Equal(SiteMode.GoneBack, r.Mode);
        Assert.Equal(RestoreStep.GoneBack, r.RestoreStep);
        Assert.Contains((await w.Report(a2)).AssertAlertActive(AlertKind.GoneBack), a => a.Origin == siteB);
        var refused = await w.Act(new CreateProject(a2, w.Admin, "refused", "Refused"));
        if (peerHoldsMore)
        {
            // Found by the replay, after the adoption.
            refused.AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.GoneBack);
        }
        else
        {
            // Found in the answer to the incarnation call, before the adoption (I-9, decision 94).
            refused.AssertRefused(RefusalKind.NotAdopted);
        }

        Assert.Equal(RestoreStep.GoneBack, (await w.Act(new CompleteRestore(a2))).Step);
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Unreachable);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Unreachable);
        var atB = await w.Registers(w.B);
        foreach (var project in since)
        {
            Assert.False(atB.Projects.ContainsKey(project.Id), "I-10: nothing written after going back reaches the peer through a restore of it.");
        }
    }

    // The remedy C-133 names: a backup from before the instance went back, restored with rejoin, opens
    // (the peer holds more of the stream than it, which is no evidence of going back), writes, and
    // converges with B.
    [CaseTheory("C-133", "I-10", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C133_a_backup_from_before_the_instance_went_back_restored_with_rejoin_opens_after_the_one_that_stopped(bool peerHoldsMore)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (before, wentBack, _) = await BackupOfAnInstanceThatWentBack(w, peerHoldsMore);
        Assert.Equal(RestoreStep.GoneBack, (await w.Restore(new RestoreBackup(wentBack) { Rejoin = true })).Step);

        var report = await w.Restore(new RestoreBackup(before) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, report.Step);
        var a3 = report.Instance;
        await AssertNotGoneBack(w, a3, w.B);
        await w.ActAssertCommitted(new CreateProject(a3, w.Admin, "after", "After"));
        await w.AssertFreshOk(w.B, a3);
    }

    // ---- C-133: what must not stop a site --------------------------------------------------------

    // A plain restore with rejoin from a backup older than what B holds of A's stream: the restore's
    // own retired stream is behind B, and every change it holds is the one B holds at that sequence.
    // It opens, exchanges complete both ways, and it writes on.
    [CaseFact("C-133", "I-10", Phase = "1A")]
    public async Task C133_a_site_just_restored_with_rejoin_from_a_backup_behind_its_peer_does_not_stop()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "a1", "A1"));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "a2", "A2"));
        await w.Settle();

        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, report.Step);
        var a2 = report.Instance;
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        await AssertNotGoneBack(w, a2, w.B);
        await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "after", "After"));
        await w.AssertFreshOk(w.B, a2);
    }

    // ---- Setups and assertions -------------------------------------------------------------------

    // ---- C-136 -----------------------------------------------------------------------------------

    // B is restored beside its running instance, so B#2 is the peer's current instance and B an older
    // one that still runs. A writes three projects, which B#2 receives and B does not; A is put back,
    // writes others from the first of the same sequences, and B receives those, to a sequence past the
    // three or short of it: it is the request of the new instance that names another change than B holds
    // there, or the position B reports. B#2 shows A that it
    // has gone back, and A is replaced: by a seed from B#2, or by a backup from before it went back.
    // The new instance is sound: whichever side asks, an exchange with the older B does not stop it,
    // and neither takes from the other anything of the lost instance's stream. It writes, and
    // converges with B#2.
    [CaseTheory("C-136", "I-10", Phase = "1A")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task C136_an_older_instance_of_the_peer_does_not_stop_the_instance_that_replaces_a_site_gone_back(bool seeded, bool olderHoldsMore)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        var (b2, sound, kept, since) = await OlderInstanceHoldsWhatWasWrittenSince(w, olderHoldsMore ? 5 : 2);

        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.GoneBack);
        var replaced = seeded ? await w.SeedFrom(b2, w.A) : await w.Restore(new RestoreBackup(sound) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, replaced.Step);
        var a2 = replaced.Instance;
        var received = (await w.Replication(a2)).CursorOf(streamA)?.Received;

        var pulled = await w.Pull(a2, w.B);
        pulled.AssertExchange(ExchangeResult.Completed);
        Assert.DoesNotContain(pulled.Delivered, d => d.Change.Coordinates.Stream == streamA);
        var asked = await w.Pull(w.B, a2);
        asked.AssertExchange(ExchangeResult.Completed);
        Assert.DoesNotContain(asked.Delivered, d => d.Change.Coordinates.Stream == streamA);
        await AssertNotGoneBack(w, a2, w.B);
        Assert.Equal(received, (await w.Replication(a2)).CursorOf(streamA)?.Received);

        var after = (await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "after", "After"))).Value;
        await w.Pull(b2, a2);
        await w.Pull(a2, b2);
        await AssertNotGoneBack(w, a2, b2);
        foreach (var instance in new[] { a2, b2 })
        {
            var projects = (await w.Registers(instance)).Projects;
            Assert.All(kept.Append(after), p => Assert.True(projects.ContainsKey(p.Id), $"{instance} holds what A wrote before it went back, and what its replacement wrote."));
            Assert.All(since, p => Assert.False(projects.ContainsKey(p.Id), "I-10: what A wrote after going back reaches no one through the older instance."));
        }
    }

    // The edge of it: the peer's current incarnation is still heard of a stream the instance no longer
    // writes under. A backup of A taken after it went back and wrote is restored while B is out of
    // reach, so A#2 opens degraded on rows that differ from B's; the first exchange with B, the peer's
    // current instance, stops it, whichever side asks.
    [CaseTheory("C-136", "I-10", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C136_the_peers_current_incarnation_is_still_heard_of_a_stream_the_instance_no_longer_writes_under(bool restoredAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await PutBackAndWritePast(w);
        var wentBack = await w.TakeBackup(w.A);
        await w.Act(SetLink.Partition(w.A, w.B));

        var restored = await w.Restore(new RestoreBackup(wentBack) { Rejoin = true, OpenDegradedIfUnreachable = true });
        Assert.Equal(RestoreStep.OpenDegraded, restored.Step);
        var a2 = restored.Instance;
        await w.Act(SetLink.Heal(a2, w.B));

        if (restoredAsks)
        {
            (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.GoneBack);
        }
        else
        {
            (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Unreachable);
        }

        await AssertGoneBack(w, a2, siteB);
    }

    // Decision 97: an instance that has gone back answers an enabling for that, before any other
    // reason, though it was never isolated; and an enabling after an isolated restore that finds it of
    // its loaded rows stops, reporting its own step, as a restore that rejoins does (C-133).
    [CaseFact("C-133", "I-10", Phase = "1A")]
    public async Task C133_an_enabling_is_answered_for_having_gone_back_and_stops_where_it_finds_it()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await PutBackAndWritePast(w);
        var wentBack = await w.TakeBackup(w.A);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.GoneBack);
        var enabled = await w.Act(new EnableReplication(w.A));
        Assert.Equal(RestoreStep.GoneBack, enabled.Step);
        Assert.Equal(ReadOnlyReason.GoneBack, enabled.Refusal?.ReadOnlyReason);

        await w.Act(SetLink.Partition(w.A, w.B)); // Otherwise the isolated restore finds it in the answer to its own call, as C133 shows.
        var isolated = await w.Restore(new RestoreBackup(wentBack));
        Assert.Equal(RestoreStep.OpenIsolated, isolated.Step);
        var a2 = isolated.Instance;
        await w.Act(SetLink.Heal(a2, w.B));
        for (var i = 0; i < 2; i++)
        {
            var found = await w.Act(new EnableReplication(a2));
            Assert.Equal(RestoreStep.GoneBack, found.Step);
            Assert.Equal(ReadOnlyReason.GoneBack, found.Refusal?.ReadOnlyReason);
            Assert.Equal(RestoreStep.GoneBack, (await w.Replication(a2)).RestoreStep);
        }

        await AssertGoneBack(w, a2, siteB);
    }

    // PutBack's contract: the instance is the same one, with its build. What changed since the backup
    // is the machine's, not the database's.
    [CaseFact("C-131", "I-10", Phase = "1A")]
    public async Task C131_a_database_put_back_leaves_the_machines_build_as_it_is()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Act(new SetBuild(w.A, new SiteBuild(new RuleVersions(new RuleVersion(2), new RuleVersion(1)))));
        await w.PutBack(backup);
        await w.Pull(w.B, w.A);

        var reported = (await w.Replication(w.B)).Peers.Single().ReportedRules;
        Assert.Equal(new RuleVersion(2), reported?.Current);
    }

    /// <summary>
    /// C-136's history: B restored beside its running instance; A writes three projects, received by the
    /// new one alone; a backup of A; A put back to before them, writing others, received by the older B
    /// alone. Returns the new instance of B, the backup, the three projects and the others.
    /// </summary>
    private static async Task<(SiteRef Current, BackupRef Sound, IReadOnlyList<EntityRef> Kept, IReadOnlyList<EntityRef> Since)> OlderInstanceHoldsWhatWasWrittenSince(
        SpecWorld w, int written)
    {
        var streamA = await w.CurrentStream(w.A);
        var ofB = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(ofB) { Rejoin = true, ReplaceInstance = false });
        Assert.Equal(RestoreStep.Open, restored.Step);
        var b2 = restored.Instance;
        var before = await w.TakeBackup(w.A);
        var kept = new List<EntityRef>();
        for (var i = 1; i <= 3; i++)
        {
            kept.Add((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"kept{i}", $"Kept {i}"))).Value);
        }

        await w.Pull(b2, w.A);
        await w.Pull(w.A, b2);
        var sound = await w.TakeBackup(w.A);
        await w.PutBack(before);
        var since = new List<EntityRef>();
        for (var i = 1; i <= written; i++)
        {
            since.Add((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"since{i}", $"Since {i}"))).Value);
        }

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Registers(w.B)).Projects.ContainsKey(since[^1].Id), "the older instance of B to hold what A wrote after going back");
        AssertSetup((await w.Registers(b2)).Projects.ContainsKey(kept[^1].Id), "the current instance of B to hold what A wrote before");
        AssertSetup(
            (await w.Replication(w.B)).CursorOf(streamA)?.Received > (await w.Replication(b2)).CursorOf(streamA)?.Received == written > 3,
            "the older instance to hold more of A's stream than the current one, or less, as asked");
        return (b2, sound, kept, since);
    }

    /// <summary>
    /// A backed up, writes "seen", which B receives; A put back; A writes two projects, the first at
    /// the sequence of "seen". Returns the first change of "seen" and the projects written since.
    /// </summary>
    private static async Task<(ChangeRef Seen, IReadOnlyList<EntityRef> Since)> PutBackAndWritePast(SpecWorld w)
    {
        var backup = await w.TakeBackup(w.A);
        var seen = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "Seen"))).Changes[0];
        await w.Settle();
        await w.PutBack(backup);
        var first = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since1", "Since 1"));
        var second = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since2", "Since 2"));
        AssertSetup(first.Changes[0].Coordinates == seen.Coordinates && first.Changes[0].Id != seen.Id, "A's first write since to take the sequence of the change B received");
        AssertSetup(second.Last().Coordinates.Sequence > seen.Coordinates.Sequence, "A to have written past B's position");
        AssertSetup((await w.Replication(w.A)).Mode == SiteMode.Open, "A to be open, not yet found");
        return (seen, [first.Value, second.Value]);
    }

    private static async Task AssertNothingWrittenSinceReachedThePeer(SpecWorld w, OriginStream streamA, ChangeRef seen, IReadOnlyList<EntityRef> since)
    {
        var atB = await w.Registers(w.B);
        foreach (var project in since)
        {
            Assert.False(atB.Projects.ContainsKey(project.Id), "I-10: nothing A wrote after going back is taken for the stream B holds.");
        }

        Assert.Equal(seen.Coordinates.Sequence, (await w.Replication(w.B)).CursorOf(streamA)?.Received);
        Assert.NotNull(await w.StoredChange(w.B, seen));
    }

    /// <summary>
    /// C-133's history. A backed up (the first backup); A writes; B receives it; A put back to the first
    /// backup; A writes again; a second backup of A, before any exchange finds it out. Where the peer is to
    /// hold more of A's stream than the second backup, A writes three projects first and one after;
    /// otherwise one first and three after. Returns both backups and the projects written after going back.
    /// </summary>
    private static async Task<(BackupRef Before, BackupRef WentBack, IReadOnlyList<EntityRef> Since)> BackupOfAnInstanceThatWentBack(
        SpecWorld w, bool peerHoldsMore)
    {
        var streamA = await w.CurrentStream(w.A);
        var before = await w.TakeBackup(w.A);
        var (writtenFirst, writtenAfter) = peerHoldsMore ? (3, 1) : (1, 3);
        for (var i = 1; i <= writtenFirst; i++)
        {
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"first{i}", $"First {i}"));
        }

        await w.Settle();
        var received = (await w.Replication(w.B)).CursorOf(streamA)?.Received;
        await w.PutBack(before);
        var since = new List<EntityRef>();
        ChangeRef last = default;
        for (var i = 1; i <= writtenAfter; i++)
        {
            var written = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"after{i}", $"After {i}"));
            since.Add(written.Value);
            last = written.Last();
        }

        AssertSetup(
            peerHoldsMore ? received > last.Coordinates.Sequence : received < last.Coordinates.Sequence,
            peerHoldsMore ? "B to hold more of A's stream than the second backup" : "B to hold less of A's stream than the second backup");
        var wentBack = await w.TakeBackup(w.A);
        AssertSetup((await w.Replication(w.A)).Mode == SiteMode.Open, "A to be open, not yet found");
        return (before, wentBack, since);
    }

    /// <summary>The instance has gone back: stopped for good, read-only, with the alert naming the peer, refusing writes.</summary>
    private static async Task AssertGoneBack(SpecWorld w, SiteRef instance, SiteId peer)
    {
        var r = await w.Replication(instance);
        Assert.Equal(SiteMode.GoneBack, r.Mode);
        Assert.Equal(ReadOnlyReason.GoneBack, r.ReadOnly);
        Assert.DoesNotContain(r.Peers, p => p.IsCurrent); // X-3, decision 100: it takes part in no exchange and treats no peer as current.
        var alerts = (await w.Report(instance)).AssertAlertActive(AlertKind.GoneBack);
        Assert.Contains(alerts, a => a.Origin == peer);
        (await w.Act(new CreateProject(instance, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.GoneBack);
    }

    /// <summary>Neither instance has gone back: neither is stopped for it, nor read-only for it, nor alerting.</summary>
    private static async Task AssertNotGoneBack(SpecWorld w, SiteRef first, SiteRef second)
    {
        foreach (var instance in new[] { first, second })
        {
            var r = await w.Replication(instance);
            Assert.NotEqual(SiteMode.GoneBack, r.Mode);
            Assert.NotEqual(ReadOnlyReason.GoneBack, r.ReadOnly);
            (await w.Report(instance)).AssertNoActiveAlert(AlertKind.GoneBack);
        }
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
