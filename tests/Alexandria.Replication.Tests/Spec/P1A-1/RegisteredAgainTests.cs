using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P1A_1.LogStartTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// A peer registered again starts with no report, and is not registered again without a question where changes that it may
// lack are pruned (K-4, decisions 122 and 152). Cases: C-163, C-164 and C-165.
//
// A registration again finds no fence to keep (decision 153): what a refusal does that comes back after this site has itself
// deregistered the peer is C-196, in DeregisteredMeanwhileTests.
//
// The words of the refusal, that the peer will have to be seeded and whether this site was put back, are no part of the
// contract, which carries its numbers.
public sealed class RegisteredAgainTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- C-163 -----------------------------------------------------------------------------------

    // B deregisters A, writes a project, prunes it with the event of the deregistration, and registers A again: A needs what
    // B's current incarnation has pruned. A has pruned nothing itself, so that it is asked nothing.
    // Catches: a registration that clears nothing, so that the alert stands again at once; one that clears more than the
    // report, so that the alert does not return, or returns only where A asks.
    [CaseTheory("C-163", "K-4", "K-1", "I-7", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C163_an_alert_that_rested_on_the_current_incarnations_report_returns_at_the_next_exchange_and_not_before(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "pruned", "Pruned"));
        await w.Elapse(PastTheAge);
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = 2 });
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, siteB);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        await AssertNoReport(w, w.A, siteB);

        (siteAsks ? await w.Handshake(w.A, w.B) : await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

        await AssertPrunedHistory(w, siteB);
    }

    // C-142's history: B#2, an older instance of B, has pruned what it wrote under itself, and A was told so by it, asked or
    // asking. The report of B's current instance, B#3, is cleared all the same.
    // Catches: a registration that clears the older instance's word with the report, so that nothing raises the alert again,
    // since that instance may never report again.
    [CaseTheory("C-163", "K-4", "K-1", "I-7", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C163_an_alert_that_rested_on_an_older_instances_word_stands_again_from_the_registration_on(bool siteAsked)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await P1A_0.RetiredPrunedHistoryTests.RetiredInstancePrunedWhatItWrote(w);
        await P1A_0.RetiredPrunedHistoryTests.TellRetired(w, h.Older, siteAsked);
        await AssertPrunedHistory(w, h.SiteB);
        await w.StopInstance(h.Older);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));

        await AssertPrunedHistory(w, h.SiteB);
        await AssertNoReport(w, w.A, h.SiteB);
        (await w.Pull(w.A, h.Current)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(h.Current, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, h.SiteB);
    }

    // ---- C-164 -----------------------------------------------------------------------------------

    // C-144's history: A#1, an older instance of A, holds more of B#2's stream than the fence that B#3 holds, which was
    // restored since, and can never learn that the stream is retired. B#3 has pruned nothing that A has not acknowledged.
    // Catches: a registration that keeps the report of A's current instance, or the mark that it has reported since the
    // load, so that the older one is heard at once; a showing kept from before that report.
    [CaseTheory("C-164", "I-10", "K-4", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C164_after_a_registration_again_an_older_instance_is_heard_of_a_retired_stream_only_once_the_current_one_has_reported(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await P1A_0.ConcludesNothingTests.OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup(w);
        await w.Heal(h.CurrentA, h.RestoredB);
        (await w.Pull(h.RestoredB, h.CurrentA)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new ConfigurePeer(h.RestoredB, w.Admin, h.CurrentA, PeerAction.Deregister));
        await w.ActAssertCommitted(new ConfigurePeer(h.RestoredB, w.Admin, h.CurrentA, PeerAction.Register));
        await w.Heal(h.OlderA, h.RestoredB);

        await P1A_0.ConcludesNothingTests.ExchangeWithOlder(w, h, siteAsks);
        (await w.Report(h.RestoredB)).AssertNoActiveAlert(AlertKind.StreamParted);
        await P1A_0.ConcludesNothingTests.AssertTookNone(w, h);

        (siteAsks ? await w.Pull(h.RestoredB, h.CurrentA) : await w.Pull(h.CurrentA, h.RestoredB)).AssertExchange(ExchangeResult.Completed);
        (await w.Report(h.RestoredB)).AssertNoActiveAlert(AlertKind.StreamParted);

        await P1A_0.ConcludesNothingTests.ExchangeWithOlder(w, h, siteAsks);
        await P1A_0.ConcludesNothingTests.AssertParted(w, h, new Sequence(h.Received.Value + 1)); // I-10: the first sequence above the fence.
        await P1A_0.ConcludesNothingTests.AssertTookNone(w, h);
    }

    // C-144's world, with another page that B#2 wrote after it was put back: A#1 does not know the incarnation of B#2's stream,
    // and at the sequence it has received to, B#3 holds another change, which is B#3's fence of the stream as well.
    // Catches: a report of a stream whose incarnation the older instance does not know heard only for what lies above the fence,
    // so that two changes at one sequence are never told; or held back until the current instance has reported.
    [CaseTheory("C-164", "I-10", "K-4", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C164_after_a_registration_again_another_change_at_one_sequence_is_reported_at_once_also_by_an_instance_that_does_not_know_the_incarnation(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await P1A_0.ConcludesNothingTests.OnlyAnOlderInstanceReceivedWhatWasWrittenAfterABackup(w, anotherWritten: true);
        await w.Heal(h.CurrentA, h.RestoredB);
        (await w.Pull(h.RestoredB, h.CurrentA)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new ConfigurePeer(h.RestoredB, w.Admin, h.CurrentA, PeerAction.Deregister));
        await w.ActAssertCommitted(new ConfigurePeer(h.RestoredB, w.Admin, h.CurrentA, PeerAction.Register));
        (await w.Report(h.RestoredB)).AssertNoActiveAlert(AlertKind.StreamParted);
        AssertSetup(!(await w.Replication(h.OlderA)).Incarnations.Any(i => i.Incarnation == h.StreamB2.Incarnation), "A#1 not to know the incarnation of B#2's stream");
        await w.Heal(h.OlderA, h.RestoredB);

        await P1A_0.ConcludesNothingTests.ExchangeWithOlder(w, h, siteAsks);

        await P1A_0.ConcludesNothingTests.AssertParted(w, h, h.OlderHolds);
        await P1A_0.ConcludesNothingTests.AssertTookNone(w, h);
        (await w.Report(h.RestoredB)).AssertNoActiveAlert(AlertKind.GoneBack);
    }

    // C-140's history: B#2 is B's current instance. A was put back after B#2 had received three projects, and the older B
    // received the two that it wrote then; A#2 is restored from before both, and holds B#2's three at those sequences.
    // Catches: two changes at one sequence, which need no report of the current instance, held back until it comes.
    [CaseTheory("C-164", "I-10", "K-4", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C164_after_a_registration_again_an_older_instance_that_shows_another_change_at_one_sequence_is_reported_at_once(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await RestoredBesideAnOlderInstanceThatHoldsOthers(w, projects: 3);
        await w.ActAssertCommitted(new ConfigurePeer(h.RestoredA, w.Admin, w.B, PeerAction.Deregister));
        await w.ActAssertCommitted(new ConfigurePeer(h.RestoredA, w.Admin, w.B, PeerAction.Register));

        await AssertTheOlderInstanceIsReportedAtOnce(w, h, siteAsks);
    }

    // The same with two projects. A#2 prunes A's first stream to its head by age while B is deregistered, so that the change that
    // the older instance names another one for is the one at the log start. The row that the backup held says what B#2 had
    // acknowledged before the projects were written, and it counts, B#2 being current (K-4): the number is the two projects, and
    // A#2's own stream to the event of the deregistration, of which B#2 has acknowledged nothing.
    // Catches: what an older instance tells compared with the rows alone.
    [CaseTheory("C-164", "I-10", "K-4", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C164_another_change_at_the_log_start_of_a_retired_stream_is_reported_at_once_too(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await RestoredBesideAnOlderInstanceThatHoldsOthers(w, projects: 2);
        AssertSetup(await AcknowledgedAt(w, h.RestoredA, h.SiteB, h.Stream) == h.LastX.Coordinates.Sequence.Value - 2, "B#2 to have acknowledged all but the two projects");
        var deregistered = (await w.ActAssertCommitted(new ConfigurePeer(h.RestoredA, w.Admin, w.B, PeerAction.Deregister))).Last();
        await w.Elapse(PastTheAge);
        await w.RunJob(h.RestoredA, SiteJob.ChangeLogPruning);
        Assert.Equal(new LogStart(h.LastX.Coordinates.Sequence, h.LastX.Id), await LogStartOf(w, h.RestoredA, h.Stream));
        AssertSetup(h.LastX.Coordinates == h.LastY.Coordinates, "the older instance to hold another change at the log start");
        (await Registration(w, h.RestoredA, 2 + deregistered.Coordinates.Sequence.Value)).AssertCommitted();

        await AssertTheOlderInstanceIsReportedAtOnce(w, h, siteAsks);
    }

    private sealed record HoldsOthers(SiteRef RestoredA, SiteId SiteB, OriginStream Stream, Sequence Received, ChangeRef LastX, ChangeRef LastY, EntityRef LastProjectOfY);

    /// <summary>
    /// B#2 is restored beside B, and is B's current instance. A is backed up and writes <paramref name="projects"/> projects, which B#2 receives. A is put back and writes
    /// two others, which the older B receives. A#2 is restored from the backup, and has B#2's.
    /// </summary>
    private static async Task<HoldsOthers> RestoredBesideAnOlderInstanceThatHoldsOthers(SpecWorld w, int projects)
    {
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.A);
        var beside = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(beside.Step == RestoreStep.Open, "B#2 to open");
        var b2 = beside.Instance;
        var before = await w.TakeBackup(w.A);
        ChangeRef x = default;
        for (var i = 1; i <= projects; i++)
        {
            x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"x{i}", $"X {i}"))).Last();
        }

        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(before);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "y1", "Y 1"));
        var y2 = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "y2", "Y 2"));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        var restored = await w.Restore(new RestoreBackup(before) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, "A#2 to open");
        var received = (await w.Replication(restored.Instance)).CursorOf(stream)?.Received;
        AssertSetup(received == x.Coordinates.Sequence, "A#2 to hold B#2's projects");
        return new HoldsOthers(restored.Instance, siteB, stream, x.Coordinates.Sequence, x, y2.Last(), y2.Value);
    }

    private static async Task AssertTheOlderInstanceIsReportedAtOnce(SpecWorld w, HoldsOthers h, bool siteAsks)
    {
        var a2 = h.RestoredA;
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.StreamParted);

        (siteAsks ? await w.Pull(a2, w.B) : await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);

        var alert = Assert.Single((await w.Report(a2)).AssertAlertActive(AlertKind.StreamParted));
        Assert.Equal((h.SiteB, h.Stream, h.LastY.Coordinates.Sequence), (alert.Origin, alert.Position?.Stream, alert.Position?.Sequence));
        Assert.Equal(SiteMode.Open, (await w.Replication(a2)).Mode);
        Assert.Equal(h.Received, (await w.Replication(a2)).CursorOf(h.Stream)?.Received);
        Assert.False((await w.Registers(a2)).Projects.ContainsKey(h.LastProjectOfY.Id), "I-10: what only the older instance holds is not taken.");
    }

    // ---- C-165 -----------------------------------------------------------------------------------

    // B acknowledged all that A had written when A deregisters it, or A is put back to that moment after B had received more.
    // A then prunes the event of the deregistration and a project: two changes. A refusal keeps nothing, so that what is
    // asked stays the same however often it is asked. One change pruned later makes it three.
    // Catches: no question asked; any number that is high enough taken; an acknowledgement taken for what is pruned after
    // it; the log start one off, and the number with it; the peer's row cleared by a request that is refused; the log start
    // changed by the registration.
    [CaseTheory("C-165", "K-4", "K-1", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C165_a_peer_is_registered_again_only_once_the_request_acknowledges_exactly_the_number_of_pruned_changes_it_never_acknowledged(bool putBack)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.A);
        if (putBack)
        {
            var backup = await w.TakeBackup(w.A);
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"));
            (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
            await w.PutBack(backup);
        }

        var acknowledged = await AcknowledgedAt(w, w.A, siteB, stream);
        var y = await DeregisteredWrittenAndPruned(w, w.A);
        Assert.Equal(acknowledged + 2, y.Coordinates.Sequence.Value);
        Assert.Equal(new LogStart(y.Coordinates.Sequence, y.Id), await LogStartOf(w, w.A, stream));
        var before = (await w.Replication(w.A), (await w.Log(w.A)).Changes, await w.Registers(w.A));

        foreach (long? given in new long?[] { null, 0, 1, 3, 1000, null })
        {
            AssertAsked(await Registration(w, w.A, given), purged: null, pruned: 2);
            Assert.Equal(before, (await w.Replication(w.A), (await w.Log(w.A)).Changes, await w.Registers(w.A)));
        }

        var later = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later", "Later"))).Last();
        await w.Elapse(PastTheAge);
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        AssertAsked(await Registration(w, w.A, 2), purged: null, pruned: 3);

        (await Registration(w, w.A, 3)).AssertCommitted();

        Assert.Equal(PeerStatus.Enabled, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
        await AssertNoReport(w, w.A, siteB);
        Assert.Equal(new LogStart(later.Coordinates.Sequence, later.Id), await LogStartOf(w, w.A, stream));
    }

    // Retention purges a page whose deletion B had acknowledged, and A prunes the same two changes as above. The purge itself
    // is too young to prune.
    // Catches: one number for both, or their sum; the second asked only once the first is right; a number that was
    // acknowledged rightly left out of the refusal for the other.
    [CaseFact("C-165", "K-4", "K-1", Phase = "1A")]
    public async Task C165_where_retention_has_purged_as_well_the_refusal_gives_both_numbers_and_the_request_acknowledges_both()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Settle(); // K-1: B has said that it has applied all of it.
        await DeregisteredWrittenAndPruned(w, w.A, beforePruning: async () =>
            AssertSetup((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued.SequenceEqual([page]), "retention to purge the page"));

        foreach (var (purges, changes) in new (long?, long?)[] { (null, null), (1, null), (null, 2), (1, 1), (1, 3), (2, 2), (2, 1), (3, null), (null, 3) })
        {
            AssertAsked(await Registration(w, w.A, changes, purges), purged: 1, pruned: 2);
            Assert.Equal(PeerStatus.Deregistered, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
        }

        (await Registration(w, w.A, 2, 1)).AssertCommitted();
        Assert.Equal(PeerStatus.Enabled, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
    }

    // The case's 900 and 1000 in small: B acknowledged A's stream to two below where A pruned it. The restore asks nothing of
    // B, which its rows hold deregistered. Then the new instance prunes of its own stream as well: the two changes of its
    // adoption, and a project.
    // Catches: K-1's reading, which counts no acknowledgement that another incarnation of this site recorded, and gives the
    // whole retired stream; retired streams not counted, or counted alone; the log start of the retired stream lost.
    [CaseFact("C-165", "K-4", "K-1", Phase = "1A")]
    public async Task C165_at_a_restored_site_the_retired_stream_is_counted_from_what_the_peers_row_says_it_acknowledged()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.A);
        var y = await DeregisteredWrittenAndPruned(w, w.A);
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, "A#2 to open");
        var a2 = restored.Instance;
        AssertSetup((await w.Replication(a2)).Incarnations.Any(i => i.Site == siteB && i.IsCurrent), "A#2 to hold the row of B's site");
        Assert.Equal(y.Coordinates.Sequence.Value - 2, await AcknowledgedAt(w, a2, siteB, stream));
        Assert.Equal(new LogStart(y.Coordinates.Sequence, y.Id), await LogStartOf(w, a2, stream));

        AssertAsked(await Registration(w, a2, null), purged: null, pruned: 2);
        AssertAsked(await Registration(w, a2, y.Coordinates.Sequence.Value), purged: null, pruned: 2);

        var written = (await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "new", "New"))).Last();
        AssertSetup(written.Coordinates.Sequence == new Sequence(3), "the project to be the third change of the new stream");
        await w.Elapse(PastTheAge);
        await w.RunJob(a2, SiteJob.ChangeLogPruning);
        AssertAsked(await Registration(w, a2, 2), purged: null, pruned: 5);
        (await Registration(w, a2, 5)).AssertCommitted();
        Assert.Equal(new LogStart(y.Coordinates.Sequence, y.Id), await LogStartOf(w, a2, stream));
    }

    // The restored site above goes on with B registered. B lacks the two changes of the retired stream for good, and acknowledges
    // the new stream to its head. The new instance prunes that stream to one below the head, or two below, and registers B again
    // once more: B still lacks two changes, and none of the new stream.
    // Catches: one sum over the streams, in which what B acknowledged of the new stream above its log start is taken from what it
    // lacks of the retired one: it gives 1, and in the second row none, which asks nothing.
    [CaseTheory("C-165", "K-4", "K-1", Phase = "1A")]
    [InlineData(1)]
    [InlineData(2)]
    public async Task C165_the_number_is_counted_for_each_stream_by_itself(int heldAboveTheLogStart)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var retired = await w.CurrentStream(w.A);
        var y = await DeregisteredWrittenAndPruned(w, w.A);
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, "A#2 to open");
        var a2 = restored.Instance;
        var stream = await w.CurrentStream(a2);
        var registration = (await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 2 })).Last();
        await w.Elapse(PastTheAge);
        ChangeRef head = default;
        for (var i = 1; i <= heldAboveTheLogStart; i++)
        {
            head = (await w.ActAssertCommitted(new CreateProject(a2, w.Admin, $"n{i}", $"N {i}"))).Last();
        }

        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed); // K-1: B says what it has applied.
        await w.RunJob(a2, SiteJob.ChangeLogPruning);
        Assert.Equal(new LogStart(registration.Coordinates.Sequence, registration.Id), await LogStartOf(w, a2, stream));
        AssertSetup(await AcknowledgedAt(w, a2, siteB, stream) == registration.Coordinates.Sequence.Value + heldAboveTheLogStart, "B to have acknowledged the new stream to its head");
        AssertSetup(head.Coordinates.Sequence.Value == registration.Coordinates.Sequence.Value + heldAboveTheLogStart, "the new stream to end there");
        AssertSetup(await AcknowledgedAt(w, a2, siteB, retired) == y.Coordinates.Sequence.Value - 2, "B to lack two changes of the retired stream still");
        await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Deregister));

        AssertAsked(await Registration(w, a2, null), purged: null, pruned: 2);
        AssertAsked(await Registration(w, a2, 1), purged: null, pruned: 2);
        (await Registration(w, a2, 2)).AssertCommitted();
    }

    // Decision 152: A has never pulled from B, which has pulled from it. A's row of its peer keeps an acknowledgement, two
    // below where A prunes to; A holds no row of B's site.
    // Catches: the acknowledgement counted as the peer's row gives it, though the site cannot tell whose it is.
    [CaseFact("C-165", "K-4", "K-1", Phase = "1A")]
    public async Task C165_at_a_site_without_the_row_of_the_peers_site_every_pruned_change_is_counted()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.A);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        var acknowledged = await AcknowledgedAt(w, w.A, siteB, stream);
        var y = await DeregisteredWrittenAndPruned(w, w.A);
        AssertSetup(!(await w.Replication(w.A)).Incarnations.Any(i => i.Site == siteB), "A to hold no row of B's site");
        AssertSetup(acknowledged > 0 && await AcknowledgedAt(w, w.A, siteB, stream) == acknowledged, "the peer's row to keep the acknowledgement");
        var everything = y.Coordinates.Sequence.Value;
        AssertSetup(everything == acknowledged + 2, "A to have pruned two changes that B did not acknowledge");

        AssertAsked(await Registration(w, w.A, null), purged: null, pruned: everything);
        AssertAsked(await Registration(w, w.A, 2), purged: null, pruned: everything);
        (await Registration(w, w.A, everything)).AssertCommitted();
    }

    // K-4: the acknowledgement "counts for nothing where the instance that gave it is no longer the peer's current one as
    // this site knows it". B#2 is restored while A is out of reach, and A pulls from it, by which A learns that it is B's
    // current instance; B#2 has asked for nothing, and so has acknowledged nothing.
    // Catches: the word of the lost B taken for that of the one that replaced it, which may lack what the lost one had.
    [CaseFact("C-165", "K-4", "K-1", Phase = "1A")]
    public async Task C165_the_acknowledgement_of_an_instance_that_is_no_longer_the_peers_current_one_counts_for_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.A);
        AssertSetup(await AcknowledgedAt(w, w.A, siteB, stream) > 0, "the first B to have acknowledged A's stream");
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "B#2 to open degraded");
        await w.Heal(w.A, restored.Instance);
        (await w.Pull(w.A, restored.Instance)).AssertExchange(ExchangeResult.Completed);
        var current = (await w.Replication(restored.Instance)).CurrentIncarnation;
        AssertSetup((await w.Replication(w.A)).IncarnationOf(current)?.IsCurrent == true, "A to know B#2 as B's current instance");
        var y = await DeregisteredWrittenAndPruned(w, w.A);

        AssertAsked(await Registration(w, w.A, 2), purged: null, pruned: y.Coordinates.Sequence.Value);
        (await Registration(w, w.A, y.Coordinates.Sequence.Value)).AssertCommitted();
    }

    // K-4: "Registering a peer again starts it with no report. What its current incarnation reported last is gone: the
    // acknowledgement ...", and "a stream for which no acknowledgement of the peer counts is counted from its first change".
    // B is registered, not heard, deregistered and registered once more; nothing is pruned between.
    // A pruned its copy of B's stream as well, which counts for nothing here, and whose log start stays as its own does.
    // Catches: a registration that clears nothing, which would ask for two changes again; a deregistration or a registration that
    // drops the log starts of the peer's streams with the peer.
    [CaseFact("C-165", "K-4", "K-1", Phase = "1A")]
    public async Task C165_a_peer_registered_not_heard_deregistered_and_registered_once_more_is_asked_about_everything_pruned()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var stream = await w.CurrentStream(w.A);
        var y = await DeregisteredWrittenAndPruned(w, w.A);
        var streamB = await w.CurrentStream(w.B);
        var lastOfB = (await w.Log(w.B)).Changes.Where(c => c.Ref.Coordinates.Stream == streamB).MaxBy(c => c.Ref.Coordinates.Sequence)!.Ref;
        await AssertLogStarts();
        (await Registration(w, w.A, 2)).AssertCommitted();
        await AssertLogStarts();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await AssertLogStarts();

        AssertAsked(await Registration(w, w.A, 2), purged: null, pruned: y.Coordinates.Sequence.Value);
        (await Registration(w, w.A, y.Coordinates.Sequence.Value)).AssertCommitted();

        async Task AssertLogStarts()
        {
            Assert.Equal(new LogStart(y.Coordinates.Sequence, y.Id), await LogStartOf(w, w.A, stream));
            Assert.Equal(new LogStart(lastOfB.Coordinates.Sequence, lastOfB.Id), await LogStartOf(w, w.A, streamB));
        }
    }

    // What is not asked: B acknowledged all that A pruned while B was registered; or A had no peer when it pruned, and
    // registers B for the first time. A number that is given all the same is no reason to refuse.
    // Catches: a number asked for what the peer has acknowledged, or at a first registration; one given where none is asked
    // compared with none.
    [CaseTheory("C-165", "K-4", "K-1", Phase = "1A")]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task C165_nothing_is_asked_where_the_peer_acknowledged_all_that_is_pruned_nor_at_a_first_registration(bool registered, bool given)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = registered });
        var siteB = (await w.Replication(w.B)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Last();
        if (registered)
        {
            await w.Settle();
            await w.Settle(); // K-1: B has said that it has applied all of it.
        }

        await w.Elapse(PastTheAge);
        var pruned = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(pruned.Any(c => c.Id == project.Id), "A to prune the project");
        Assert.Equal(new LogStart(project.Coordinates.Sequence, project.Id), await LogStartOf(w, w.A, project.Coordinates.Stream));
        if (registered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        }

        (await Registration(w, w.A, given ? 3 : null, given ? 1 : null)).AssertCommitted();
        Assert.Equal(PeerStatus.Enabled, (await w.Replication(w.A)).PeerOf(siteB)?.Status);
    }

    // ---- Setups and assertions -------------------------------------------------------------------

    /// <summary>The site deregisters B, writes a project, and prunes all it has written, the event of the deregistration and the project last. Returns the project's change.</summary>
    private static async Task<ChangeRef> DeregisteredWrittenAndPruned(SpecWorld w, SiteRef site, Func<Task>? beforePruning = null)
    {
        await w.ActAssertCommitted(new ConfigurePeer(site, w.Admin, w.B, PeerAction.Deregister));
        var y = (await w.ActAssertCommitted(new CreateProject(site, w.Admin, "y", "Y"))).Last();
        await w.Elapse(PastTheAge);
        if (beforePruning is not null)
        {
            await beforePruning();
        }

        var pruned = (await w.RunJob(site, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(pruned.Where(c => c.Coordinates.Stream == y.Coordinates.Stream).Max(c => c.Coordinates.Sequence.Value) == y.Coordinates.Sequence.Value, "the site to prune to the project and no further");
        return y;
    }

    private static Task<WriteOutcome<PeerResult>> Registration(SpecWorld w, SiteRef site, long? prunedChanges, long? purges = null) =>
        w.Act(new ConfigurePeer(site, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = prunedChanges, AcknowledgedPurges = purges });

    private static void AssertAsked(WriteOutcome<PeerResult> outcome, long? purged, long? pruned)
    {
        var refusal = outcome.AssertRefused(RefusalKind.Unacknowledged);
        Assert.Equal((purged, pruned), (refusal.PurgedEntities, refusal.PrunedChanges));
        Assert.Empty(outcome.Changes);
    }

    /// <summary>What the site's row of its peer says that it acknowledged of a stream; 0 where it says nothing.</summary>
    private static async Task<long> AcknowledgedAt(SpecWorld w, SiteRef site, SiteId peer, OriginStream stream) =>
        (await w.Replication(site)).PeerOf(peer)!.AcknowledgedWatermarks.TryGetValue(stream, out var at) ? at.Value : 0;

    /// <summary>K-4: the peer's row holds no report: no acknowledgement, no heads, no versions, no pull that it answered.</summary>
    private static async Task AssertNoReport(SpecWorld w, SiteRef site, SiteId peer)
    {
        var row = Assert.IsType<PeerView>((await w.Replication(site)).PeerOf(peer));
        Assert.Empty(row.AcknowledgedWatermarks);
        Assert.Empty(row.ReportedHeads);
        Assert.Null(row.ReportedRules);
        Assert.Null(row.LastSuccessAt);
        Assert.False(row.IsCurrent);
    }

    /// <summary>The alert of pruned history at A: one, active, naming B's site.</summary>
    private static async Task AssertPrunedHistory(SpecWorld w, SiteId siteB) =>
        Assert.Equal(siteB, Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
