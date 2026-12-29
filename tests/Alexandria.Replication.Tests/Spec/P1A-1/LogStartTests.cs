using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// A site keeps where its log of each stream starts, and every comparison of I-10 takes that change as one it holds (K-1,
// decision 122). Cases: C-152 to C-158, and C-195 (decision 152).
//
// A is the site that is put back without the restore tool, B its peer. "x" is what A wrote before it was put back and B
// has, "y" what it gave the same sequence to afterwards. A project is one change, and so is the audit event of a
// deregistration or a registration.
//
// C-153 and C-154 say nothing of the log start itself: they are the cases against a false stop, and run on a side that
// shows no log start yet. The others assert it beside the behaviour.
public sealed class LogStartTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- C-152 -----------------------------------------------------------------------------------

    // Catches: the log start kept and not compared; its sequence one off, either way, so that B's position lies beside it;
    // the log start changed by the registration, or dropped by the deregistration.
    [CaseTheory("C-152", "I-10", "K-1", "K-4", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C152_a_site_put_back_that_pruned_to_exactly_its_peers_position_and_registered_it_again_stops_as_gone_back(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var h = await PutBackAndPrunedToThePeersPosition(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 2 });
        AssertSetup((await w.Log(w.A)).Changes.Count(c => c.Ref.Coordinates.Stream == h.Stream) == 1, "the registration's event to be the one row A holds of its stream");
        Assert.Equal(new LogStart(h.Y.Coordinates.Sequence, h.Y.Id), await LogStartOf(w, w.A, h.Stream));

        await AssertStopsAtTheNextExchange(w, w.A, w.B, siteAsks, h);
    }

    // ---- C-153 -----------------------------------------------------------------------------------

    // Catches: a peer that stands below the log start taken to show that the site has gone back; the peer served what lies
    // past the gap.
    [CaseTheory("C-153", "I-10", "I-7", "K-1", "K-4", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C153_a_site_put_back_that_pruned_past_its_peers_position_does_not_stop_and_its_peer_raises_the_alert_of_pruned_history(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var h = await PutBackAndPrunedPastThePeersPosition(w);

        for (var i = 0; i < 2; i++)
        {
            (siteAsks ? await w.Pull(w.A, w.B) : await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

            Assert.Equal(siteA, Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);
            await AssertTookNothing(w, w.B, h);
            await AssertGoesOn(w, w.A);
            await AssertGoesOn(w, w.B);
            siteAsks = !siteAsks;
        }

        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "goeson", "Goes on"));
    }

    // Catches: an alert that outlives the seed that answers it, or a comparison with a log start that the seeded instance
    // takes from its exporter.
    [CaseTheory("C-153", "I-10", "I-7", "K-1", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C153_the_alert_stands_until_either_is_seeded_from_the_other_and_a_seed_of_the_site_brings_back_what_its_peer_had_received(bool siteIsSeeded)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var h = await PutBackAndPrunedPastThePeersPosition(w);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PrunedHistory);

        var seeded = siteIsSeeded ? await w.SeedFrom(w.B, w.A) : await w.SeedFrom(w.A, w.B);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        var (site, peer) = siteIsSeeded ? (seeded.Instance, w.B) : (w.A, seeded.Instance);
        (await w.Pull(site, peer)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(peer, site)).AssertExchange(ExchangeResult.Completed);
        foreach (var instance in new[] { site, peer })
        {
            (await w.Report(instance)).AssertNoActiveAlert(AlertKind.PrunedHistory);
            await AssertGoesOn(w, instance);
            var projects = (await w.Registers(instance)).Projects;
            Assert.All(h.Before, p => Assert.Equal(siteIsSeeded, projects.ContainsKey(p.Id)));
            Assert.All(h.Since, p => Assert.Equal(!siteIsSeeded, projects.ContainsKey(p.Id)));
        }

        await w.AssertFreshOk(site, peer);
    }

    // ---- C-154 -----------------------------------------------------------------------------------

    /// <summary>What follows once two sites that agree have pruned every row they held.</summary>
    public enum Followed
    {
        ByNothing,
        ByARegistrationAgain,
        ByARestore,
        BySeedingThePeerAgain,
    }

    // Neither asks between the deregistration and the registration, and nothing is pruned between, so that no number is
    // asked. The restore and the second seed have the comparison made at a load, and of streams that nobody writes any more.
    // Catches: the log start with the right sequence and the identifier of the change beside it, which stops a sound site;
    // at a request as well as at a report, and for a peer's stream as for the site's own.
    [CaseTheory("C-154", "K-1", "I-10", "I-7", Phase = "1A")]
    [InlineData(Followed.ByNothing, true)]
    [InlineData(Followed.ByNothing, false)]
    [InlineData(Followed.ByARegistrationAgain, true)]
    [InlineData(Followed.ByARegistrationAgain, false)]
    [InlineData(Followed.ByARestore, true)]
    [InlineData(Followed.ByARestore, false)]
    [InlineData(Followed.BySeedingThePeerAgain, true)]
    [InlineData(Followed.BySeedingThePeerAgain, false)]
    public async Task C154_two_sites_that_agree_and_have_pruned_every_row_stop_nobody_and_raise_nothing(Followed followed, bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "froma", "From A"));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "fromb", "From B"));
        await w.Settle();
        await w.Settle(); // K-1: each has said what it has applied.
        await w.Elapse(PastTheAge);
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        AssertSetup((await w.Log(w.A)).Changes.Count == 0 && (await w.Log(w.B)).Changes.Count == 0, "both sites to have pruned every row");
        var (site, peer) = (w.A, w.B);
        switch (followed)
        {
            case Followed.ByARegistrationAgain:
                await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
                await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
                break;
            case Followed.ByARestore:
                var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true });
                Assert.Equal(RestoreStep.Open, restored.Step);
                site = restored.Instance;
                break;
            case Followed.BySeedingThePeerAgain:
                var seeded = await w.SeedFrom(w.A, w.B);
                Assert.Equal(RestoreStep.Open, seeded.Step);
                peer = seeded.Instance;
                break;
        }

        await AssertExchangesRaiseNothing(w, site, peer, siteAsks);
    }

    // A is a site with no peer when it exports, and holds the row of B's site only once it has pulled from B.
    // Catches: as above, at a first seed; a log start made up for a stream that the site holds from its first change.
    [CaseTheory("C-154", "K-1", "I-10", "I-7", Phase = "1A")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task C154_a_first_seed_stops_nobody_whether_its_exporter_has_pruned_every_row_or_none(bool pruned, bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "froma", "From A"));
        if (pruned)
        {
            await w.Elapse(PastTheAge);
            await w.RunJob(w.A, SiteJob.ChangeLogPruning);
            AssertSetup((await w.Log(w.A)).Changes.Count == 0, "A to have pruned every row");
        }

        var seeded = await w.SeedFrom(w.A, w.B);
        Assert.Equal(RestoreStep.Open, seeded.Step);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));

        await AssertExchangesRaiseNothing(w, w.A, seeded.Instance, siteAsks);
    }

    // ---- C-155 -----------------------------------------------------------------------------------

    // B has received the change after x as well, so its report shows nothing: a restore may be behind its peer. Only the
    // stream asked for from y's sequence shows it, and B holds no row there. B pruned its copy of x, or was seeded there.
    // Catches: only the log starts of a site's own streams compared, or kept; a pruning that writes none for a copy of the
    // peer's stream; a seed's load that writes none.
    [CaseTheory("C-155", "I-10", "K-1", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C155_a_restore_that_asks_from_its_peers_log_start_naming_another_change_stops_and_does_not_open(bool peerSeeded)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.A);
        var before = await w.TakeBackup(w.A);
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        var b = w.B;
        EntityRef above;
        if (peerSeeded)
        {
            var seeded = await w.SeedFrom(w.A, w.B);
            AssertSetup(seeded.Step == RestoreStep.Open, "the seed of B to open");
            b = seeded.Instance;
            above = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "above", "Above"))).Value;
            (await w.Pull(b, w.A)).AssertExchange(ExchangeResult.Completed);
        }
        else
        {
            await w.Settle();
            await w.Elapse(PastTheAge);
            await w.Settle();
            above = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "above", "Above"))).Value;
            (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
            await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        }

        var held = (await w.Log(b)).Changes.Where(c => c.Ref.Coordinates.Stream == stream).ToList();
        AssertSetup(held.Count == 1 && held[0].Ref.Coordinates.Sequence.Value == x.Coordinates.Sequence.Value + 1, "B to hold the change after x and no row at x");
        await w.PutBack(before);
        var y = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "y", "Y"));
        AssertSetup(y.Last().Coordinates == x.Coordinates, "y to have x's sequence");
        var wentBack = await w.TakeBackup(w.A);
        Assert.Equal(new LogStart(x.Coordinates.Sequence, x.Id), await LogStartOf(w, b, stream));

        var report = await w.Restore(new RestoreBackup(wentBack) { Rejoin = true });

        Assert.Equal(RestoreStep.GoneBack, report.Step);
        var a2 = report.Instance;
        await AssertGoneBack(w, a2, siteB);
        (await w.Act(new CreateProject(a2, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.GoneBack);
        Assert.Equal(RestoreStep.GoneBack, (await w.Act(new CompleteRestore(a2))).Step);
        Assert.False((await w.Registers(a2)).Projects.ContainsKey(above.Id), "I-10: the peer serves nothing of the stream.");
        (await w.Pull(b, a2)).AssertExchange(ExchangeResult.Unreachable);
        Assert.False((await w.Registers(b)).Projects.ContainsKey(y.Value.Id), "I-10: nothing written after going back reaches the peer.");
        await AssertGoesOn(w, b);
    }

    // ---- C-156 -----------------------------------------------------------------------------------

    // Catches: the log start left out of the backup, or not asked at the answer to the incarnation call, so that the
    // restore adopts and retires the stream of a site that has gone back.
    [CaseFact("C-156", "I-10", "K-1", Phase = "1A")]
    public async Task C156_a_backup_taken_after_the_registration_stops_at_the_incarnation_call_and_adopts_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var h = await PutBackAndPrunedToThePeersPosition(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 2 });
        AssertSetup((await w.Replication(w.A)).Incarnations.Any(i => i.Site == siteB), "A to hold the row of B's site");
        var known = (await w.Replication(w.B)).Incarnations;

        var report = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true });

        Assert.Equal((RestoreStep.GoneBack, null), (report.Step, report.Incarnation));
        var a2 = report.Instance;
        await AssertGoneBack(w, a2, siteB);
        Assert.Equal(default, (await w.Replication(a2)).CurrentIncarnation);
        (await w.Act(new CreateProject(a2, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.NotAdopted);
        Assert.Equal(RestoreStep.GoneBack, (await w.Act(new CompleteRestore(a2))).Step);
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Unreachable);
        Assert.Equal(known, (await w.Replication(w.B)).Incarnations);
        await AssertTookNothing(w, w.B, h);
        await AssertGoesOn(w, w.B);
    }

    // The same backup restored while B is out of reach, or isolated: it adopts, and B answers a completion or an enabling
    // later. Nothing is pulled, so that only that answer can show it. The restore has adopted by then, and stops in its
    // replay (I-10: "before its adoption where the answer to the incarnation call shows it ... and in its replay otherwise").
    // Catches: the log start asked at the call of a load and not at that of a completion, or of an enabling.
    [CaseTheory("C-156", "I-10", "K-1", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C156_the_answer_to_a_later_completion_or_enabling_stops_the_restore_as_that_of_its_load_does(bool isolated)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var h = await PutBackAndPrunedToThePeersPosition(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 2 });
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = !isolated });
        var a2 = restored.Instance;
        AssertSetup(isolated ? restored.Step == RestoreStep.OpenIsolated : restored.Step is RestoreStep.Adopted or RestoreStep.Replaying, $"the restore to open isolated, or to wait for its peer ({restored.Step})");
        Assert.Equal(new LogStart(h.Y.Coordinates.Sequence, h.Y.Id), await LogStartOf(w, a2, h.Stream));
        await w.Heal(a2, w.B);

        var report = isolated ? await w.Act(new EnableReplication(a2) { StopBeforeReplay = true }) : await w.Act(new CompleteRestore(a2));

        Assert.Equal(RestoreStep.GoneBack, report.Step);
        await AssertGoneBack(w, a2, h.SiteB);
        (await w.Act(new CreateProject(a2, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.GoneBack);
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Unreachable);
        await AssertTookNothing(w, w.B, h);
        await AssertGoesOn(w, w.B);
    }

    // ---- C-157 -----------------------------------------------------------------------------------

    // Catches: the log start of a stream that the restore retires dropped, or the comparison made for the stream the
    // instance writes under alone; the retired stream not counted, so that the number acknowledged is refused.
    [CaseTheory("C-157", "I-10", "K-1", "K-4", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C157_a_backup_taken_before_the_registration_opens_and_stops_at_the_first_exchange_once_it_has_registered_the_peer(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var h = await PutBackAndPrunedToThePeersPosition(w);

        var a2 = await RestoredWithNoPeerAssertOpen(w, h);
        await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 2 });

        await AssertStopsAtTheNextExchange(w, a2, w.B, siteAsks, h);
    }

    // B has received one project more than A wrote again, so that its report names a change above the log start, where A#2 holds
    // none, and nothing is concluded from it: the exchange that B asks completes. When A#2 asks, it asks for the retired stream
    // from the log start, and names the change it holds there: a restore gives that to the cursor of the incarnation it retires
    // (I-10), here from the log start, since the backup holds no row of the stream. B holds its own row there and says so.
    // Catches: that cursor given no identifier where the row is pruned, so that nothing ever shows that the two have parted;
    // a peer that is ahead of a stream the instance does not write under taken to show that it has gone back.
    [CaseTheory("C-157", "I-10", "K-1", "K-4", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C157_where_the_peer_had_received_more_the_restored_site_stops_when_it_asks_for_the_retired_stream_from_its_log_start(bool peerAsksFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var h = await PutBackAndPruned(w, received: 3, written: 1);
        AssertSetup(h.Received.Value == h.Y.Coordinates.Sequence.Value + 1, "B to have received one change more than A has written again");

        var a2 = await RestoredWithNoPeerAssertOpen(w, h);
        await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 2 });
        if (peerAsksFirst)
        {
            (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
            await AssertTookNothing(w, w.B, h);
        }

        await AssertStopsAtTheNextExchange(w, a2, w.B, siteAsks: true, h);
    }

    // A has never pulled from B, so the backup holds no row of B's site. B's request does not bring the row, and in the
    // exchange that does the comparison came before it. No acknowledgement counts without the row (C-165), so the number is
    // everything up to the log start.
    // Catches: a stream that the instance does not write under compared with the word of a peer whose incarnations it does
    // not know; nothing compared later either, because the report was judged once.
    [CaseTheory("C-157", "I-10", "K-1", "K-4", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C157_a_backup_without_the_row_of_the_peers_site_stops_at_the_first_exchange_that_begins_after_the_row_has_arrived(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        var h = await PutBackAndPrunedToThePeersPosition(w);
        var a2 = await RestoredWithNoPeerAssertOpen(w, h);
        AssertSetup(!(await w.Replication(a2)).Incarnations.Any(i => i.Site == siteB), "the restored A to hold no row of B's site");
        await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = h.Y.Coordinates.Sequence.Value });

        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        await AssertGoesOn(w, a2);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertGoesOn(w, a2);
        AssertSetup((await w.Replication(a2)).Incarnations.Any(i => i.Site == siteB), "that exchange to have brought the row");

        await AssertStopsAtTheNextExchange(w, a2, w.B, siteAsks, h);
    }

    // ---- C-158 -----------------------------------------------------------------------------------

    // x is the head of A's stream, which A prunes: once B has acknowledged it, or while A has no peer. The seed is taken
    // before A writes again. A is put back to before x, and gives x's sequence to a project where it had B registered, and to
    // the event of B's registration, its first, where it had not.
    // Where the two had settled before, the seed has a starting cursor above zero of the stream that B itself wrote before it was
    // seeded, and B#2 keeps a log start of that too (K-1).
    // Catches: a seed that names no change where its exporter has pruned the row; a load that writes no log start, or none for
    // the seeded site's own retired stream.
    [CaseTheory("C-158", "I-10", "K-1", Phase = "1A")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task C158_a_seed_names_the_change_at_its_exporters_log_start_and_the_exporter_put_back_before_it_stops(bool registered, bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = registered });
        if (registered)
        {
            await w.Settle();
        }

        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.A);
        var streamB = await w.CurrentStream(w.B);
        Assert.Null(await LogStartOf(w, w.A, stream));
        var before = await w.TakeBackup(w.A);
        var x = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"));
        if (registered)
        {
            await w.Settle();
            await w.Settle();
        }

        await w.Elapse(PastTheAge);
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        AssertSetup(!(await w.Log(w.A)).Changes.Any(c => c.Ref.Coordinates.Stream == stream), "A to have pruned its stream to its head");
        var lastOfB = (await w.Log(w.B)).Changes.Where(c => c.Ref.Coordinates.Stream == streamB).MaxBy(c => c.Ref.Coordinates.Sequence)!.Ref;
        var start = new LogStart(x.Last().Coordinates.Sequence, x.Last().Id);
        Assert.Equal(start, await LogStartOf(w, w.A, stream));

        var seeded = await w.SeedFrom(await w.ExportSeed(w.A), w.B);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        var b2 = seeded.Instance;
        Assert.Equal(start, await LogStartOf(w, b2, stream));
        Assert.Equal(registered ? new LogStart(lastOfB.Coordinates.Sequence, lastOfB.Id) : null, await LogStartOf(w, b2, streamB));
        await w.PutBack(before);
        Assert.Null(await LogStartOf(w, w.A, stream)); // K-1: a database put back has the one it had then.
        AssertSetup(((await w.Replication(w.A)).PeerOf(siteB) is not null) == registered, registered ? "A to have B registered" : "A to have no peer");
        var y = registered
            ? (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "y", "Y"))).Last()
            : (await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register))).Last();
        AssertSetup(y.Coordinates == x.Last().Coordinates, "y to have x's sequence");
        var h = new History(stream, siteB, [x.Value], await ProjectsOfAlone(w, w.A, b2), x.Last().Coordinates.Sequence, y);

        await AssertStopsAtTheNextExchange(w, w.A, b2, siteAsks, h);
    }

    // ---- C-195 -----------------------------------------------------------------------------------

    // A first registration asks nothing, though A has pruned what it wrote (K-4), so the comparison is all that shows it.
    // Catches: the log start kept and not compared, or one off; a number asked at a first registration; a report heard only
    // of an incarnation of the peer that the site knows, though the stream is the one it writes under.
    [CaseTheory("C-195", "I-10", "K-1", "K-4", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C195_a_site_put_back_after_its_seed_was_exported_that_pruned_to_the_seeds_position_stops_as_gone_back(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.A);
        var before = await w.TakeBackup(w.A);
        var x = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"));
        var seeded = await w.SeedFrom(await w.ExportSeed(w.A), w.B);
        AssertSetup(seeded.Step == RestoreStep.Open, "the seed of B to open");
        var b2 = seeded.Instance;
        await w.PutBack(before);
        var y = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "y", "Y"));
        AssertSetup(y.Last().Coordinates == x.Last().Coordinates, "y to have x's sequence");
        await w.Elapse(PastTheAge);
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));

        Assert.Equal(new LogStart(y.Last().Coordinates.Sequence, y.Last().Id), await LogStartOf(w, w.A, stream));
        Assert.Equal(new LogStart(x.Last().Coordinates.Sequence, x.Last().Id), await LogStartOf(w, b2, stream));
        var h = new History(stream, siteB, [x.Value], [y.Value], x.Last().Coordinates.Sequence, y.Last());
        await AssertStopsAtTheNextExchange(w, w.A, b2, siteAsks, h);
    }

    // ---- Setups and assertions -------------------------------------------------------------------

    /// <summary>
    /// A site put back: its stream, its peer's site, the projects that the peer received of it before, those it wrote since, how
    /// far the peer has received the stream, and the last change that the site wrote before it pruned.
    /// </summary>
    internal sealed record History(
        OriginStream Stream, SiteId SiteB, IReadOnlyList<EntityRef> Before, IReadOnlyList<EntityRef> Since, Sequence Received, ChangeRef Y);

    /// <summary>
    /// A is backed up and writes two projects, which B receives. A is put back, deregisters B, and writes one project, which
    /// has the second one's sequence. A prunes its stream to there. Of what it pruned B acknowledged neither the event of its
    /// deregistration nor the project.
    /// </summary>
    internal static Task<History> PutBackAndPrunedToThePeersPosition(SpecWorld w) => PutBackAndPruned(w, received: 2, written: 1);

    /// <summary>As above with one project more, which A prunes too, and B registered again: three changes that it never acknowledged.</summary>
    private static async Task<History> PutBackAndPrunedPastThePeersPosition(SpecWorld w)
    {
        var h = await PutBackAndPruned(w, received: 2, written: 2);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 3 });
        return h;
    }

    /// <summary>B receives <paramref name="received"/> projects of A before A is put back; A writes <paramref name="written"/> after the event of the deregistration, which has the first one's sequence.</summary>
    private static async Task<History> PutBackAndPruned(SpecWorld w, int received, int written)
    {
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.A);
        var before = new List<EntityRef>();
        ChangeRef x = default;
        for (var i = 1; i <= received; i++)
        {
            var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"x{i}", $"X {i}"));
            before.Add(project.Value);
            x = project.Last();
        }

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.B)).CursorOf(stream)?.Received == x.Coordinates.Sequence, "B to have received the projects");
        await w.PutBack(backup);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var since = new List<EntityRef>();
        ChangeRef y = default;
        for (var i = 1; i <= written; i++)
        {
            var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"y{i}", $"Y {i}"));
            since.Add(project.Value);
            y = project.Last();
        }

        AssertSetup(y.Coordinates.Sequence.Value == x.Coordinates.Sequence.Value + 1 + written - received, "A to have written as many changes again as the history says");
        await w.Elapse(PastTheAge);
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        AssertSetup(!(await w.Log(w.A)).Changes.Any(c => c.Ref.Coordinates.Stream == stream), "A to have pruned its stream to its head");
        return new History(stream, siteB, before, since, x.Coordinates.Sequence, y);
    }

    /// <summary>A restored, rejoining, from a backup taken now, whose rows hold B deregistered: it asks B nothing and opens (K-4), with the log start of the stream it retires (K-1).</summary>
    private static async Task<SiteRef> RestoredWithNoPeerAssertOpen(SpecWorld w, History h)
    {
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, restored.Step);
        Assert.NotEqual(h.Stream, await w.CurrentStream(restored.Instance));
        Assert.Equal(new LogStart(h.Y.Coordinates.Sequence, h.Y.Id), await LogStartOf(w, restored.Instance, h.Stream));
        return restored.Instance;
    }

    /// <summary>
    /// The next exchange, whichever side asks, stops the site as gone back; the peer takes nothing of the stream from it, then or
    /// later, and goes on.
    /// </summary>
    private static async Task AssertStopsAtTheNextExchange(SpecWorld w, SiteRef site, SiteRef peer, bool siteAsks, History h)
    {
        await AssertGoesOn(w, site);

        if (siteAsks)
        {
            (await w.Pull(site, peer)).AssertExchange(ExchangeResult.GoneBack);
        }
        else
        {
            var answered = await w.Pull(peer, site);
            answered.AssertExchange(ExchangeResult.Unreachable);
            Assert.Empty(answered.Delivered);
        }

        await AssertGoneBack(w, site, h.SiteB);
        (await w.Act(new CreateProject(site, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.GoneBack);
        (await w.Pull(peer, site)).AssertExchange(ExchangeResult.Unreachable);
        (await w.Pull(site, peer)).AssertExchange(ExchangeResult.Unreachable);
        await AssertTookNothing(w, peer, h);
        await AssertGoesOn(w, peer);
        await w.ActAssertCommitted(new CreateProject(peer, w.Admin, "peergoeson", "The peer goes on"));
    }

    private static async Task AssertGoneBack(SpecWorld w, SiteRef instance, SiteId peer)
    {
        Assert.Equal(SiteMode.GoneBack, (await w.Replication(instance)).Mode);
        Assert.Contains((await w.Report(instance)).AssertAlertActive(AlertKind.GoneBack), a => a.Origin == peer);
    }

    /// <summary>The instance is open, and nothing says that it has gone back or that a stream has parted.</summary>
    private static async Task AssertGoesOn(SpecWorld w, SiteRef instance)
    {
        var seen = await w.Replication(instance);
        Assert.Equal((SiteMode.Open, null), (seen.Mode, seen.ReadOnly));
        var report = await w.Report(instance);
        report.AssertNoActiveAlert(AlertKind.GoneBack);
        report.AssertNoActiveAlert(AlertKind.StreamParted);
    }

    /// <summary>The peer stands where it stood in the site's stream, holds what it had received of it, and none of what the site wrote since.</summary>
    private static async Task AssertTookNothing(SpecWorld w, SiteRef peer, History h)
    {
        Assert.Equal(h.Received, (await w.Replication(peer)).CursorOf(h.Stream)?.Received);
        var projects = (await w.Registers(peer)).Projects;
        Assert.All(h.Before, p => Assert.True(projects.ContainsKey(p.Id), "the peer keeps what it had received."));
        Assert.All(h.Since, p => Assert.False(projects.ContainsKey(p.Id), "I-10, I-7: the peer takes nothing that the site wrote since."));
    }

    /// <summary>Exchanges both ways, twice, that conclude nothing; what either writes afterwards is taken as before.</summary>
    private static async Task AssertExchangesRaiseNothing(SpecWorld w, SiteRef site, SiteRef peer, bool siteAsks)
    {
        for (var i = 0; i < 4; i++)
        {
            (siteAsks ? await w.Pull(site, peer) : await w.Pull(peer, site)).AssertExchange(ExchangeResult.Completed);
            siteAsks = !siteAsks;
            foreach (var instance in new[] { site, peer })
            {
                await AssertGoesOn(w, instance);
                (await w.Report(instance)).AssertNoActiveAlert(AlertKind.PrunedHistory);
            }
        }

        var written = new[]
        {
            (await w.ActAssertCommitted(new CreateProject(site, w.Admin, "latera", "Later at A"))).Value,
            (await w.ActAssertCommitted(new CreateProject(peer, w.Admin, "laterb", "Later at B"))).Value,
        };
        await w.Settle();
        foreach (var instance in new[] { site, peer })
        {
            var projects = (await w.Registers(instance)).Projects;
            Assert.All(written, p => Assert.True(projects.ContainsKey(p.Id), $"{instance} takes later changes as before."));
        }

        await w.AssertFreshOk(site, peer);
    }

    /// <summary>The projects that the first instance holds and the second does not.</summary>
    private static async Task<IReadOnlyList<EntityRef>> ProjectsOfAlone(SpecWorld w, SiteRef first, SiteRef second)
    {
        var held = (await w.Registers(second)).Projects;
        return [.. (await w.Registers(first)).Projects.Keys.Where(id => !held.ContainsKey(id)).Select(id => new EntityRef(EntityKind.Project, id))];
    }

    internal static async Task<LogStart?> LogStartOf(SpecWorld w, SiteRef instance, OriginStream stream) =>
        (await w.Replication(instance)).LogStarts.TryGetValue(stream, out var start) ? start : null;

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
