using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.RefusedCompletionTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// What a site makes of an answer while it does not hold its peer's `Site` row, which alone says which incarnation of the peer
// is current (K-1, K-4, I-5; decision 122). Cases: C-159, C-160 and C-162. C-161, of a restore, is in RestoreWithoutThePeersRowTests.
//
// Two rows are called the peer's. "The row of B's site" is the replicated one, and it is the one that A lacks in every test here.
// "Registered" is of the site-local one; where A lacks that as well, the test says so.
public sealed class WithoutThePeersRowTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- C-159 -----------------------------------------------------------------------------------------

    // B#2, restored beside B, is B's current instance. It pulls from A, so that A keeps its report, and deregisters A. B, the
    // older one, has A registered still.
    // Catches: a fence lifted by whoever answers, because without the row nobody is known to be older; one lifted by the
    // transaction that applies the row, before or without the merge of what was kept, which shows whose the answer is; the alert
    // of the refusal kept with the fence.
    [CaseTheory("C-159", "K-1", "K-4", "I-5", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C159_the_fence_of_the_current_instances_refusal_stands_through_the_older_ones_answers_before_and_after_the_row(bool handshakeFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var (ofB, current) = await RefusedAsDeregisteredByTheCurrentInstance(w);

        if (handshakeFirst)
        {
            (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
            Assert.False(await HoldsTheRow(w, w.A, ofB));
            await AssertFenced(w, w.A);
            (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer); // K-4: its last answer is no such refusal.
        }

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.True((await w.Replication(w.A)).IncarnationOf(current)?.IsCurrent, "I-5: what A kept is merged with the row.");
        await AssertFenced(w, w.A);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertFenced(w, w.A);
    }

    // As above, and B#2 registers A again. It answers a handshake alone and then the pull that brings the row, or that pull at
    // once.
    // Catches: a fence lifted at the handshake, when A cannot know whose answer it is; one that waits for an exchange more after
    // the one that brought the row.
    [CaseTheory("C-159", "K-1", "K-4", "I-5", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C159_the_fence_lifts_with_the_row_where_the_current_instance_has_registered_the_site_again_and_answers(bool handshakeFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var (ofB, _) = await RefusedAsDeregisteredByTheCurrentInstance(w);
        var b2 = new SiteRef(w.B.Name, 2);
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Register));

        if (handshakeFirst)
        {
            (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
            Assert.False(await HoldsTheRow(w, w.A, ofB));
            await AssertFenced(w, w.A);
            (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        }

        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);

        Assert.True(await HoldsTheRow(w, w.A, ofB));
        await AssertWritesAgain(w, w.A);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
    }

    // The older instance brings the row, which lifts nothing, and the current one, which has registered A again, answers next.
    // Catches: a fence that only the exchange that brings the row can lift.
    [CaseFact("C-159", "K-1", "K-4", "I-5", Phase = "1A")]
    public async Task C159_the_fence_lifts_at_the_current_instances_next_answer_where_the_older_one_brought_the_row()
    {
        await using var w = await SpecWorld.TwoSites();
        await RefusedAsDeregisteredByTheCurrentInstance(w);
        var b2 = new SiteRef(w.B.Name, 2);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertFenced(w, w.A);
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Register));

        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);

        await AssertWritesAgain(w, w.A);
    }

    // A holds neither row: it never pulled from B and never registered it. Its restore was refused as deregistered at its call,
    // and opened degraded under the fence. B then registers A again. K-4: "the transaction that lifts it registers the peer once
    // it has done so ... and what the answer reports is recorded after that" (decision 146, point 5).
    // Catches: the registration made at an answer under which the fence stands; left out where the fence lifts with the row; the
    // report of that exchange lost, because the peer's row was not there when it came.
    [CaseFact("C-159", "K-1", "K-4", Phase = "1A")]
    public async Task C159_the_transaction_that_applies_the_row_lifts_the_fence_then_registers_the_peer_then_records_its_report()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var ofB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the restore to open degraded, its call refused ({restored.Step})");
        var a2 = restored.Instance;
        await AssertFenced(w, a2);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.False(await HoldsTheRow(w, a2, ofB));
        await AssertFenced(w, a2);
        Assert.Null((await w.Replication(a2)).PeerOf(ofB));

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.True(await HoldsTheRow(w, a2, ofB));
        var peer = (await w.Replication(a2)).PeerOf(ofB);
        Assert.Equal(PeerStatus.Enabled, peer?.Status);
        Assert.NotNull(peer?.LastSuccessAt);
        var stream = await w.CurrentStream(a2);
        Assert.Contains((await w.Registers(a2)).AuditEvents.Values, e => e.Action == AuditActions.PeerChanged && e.Origin.Stream == stream);
        await AssertWritesAgain(w, a2);
    }

    // A holds neither row, and has kept what B#2, B's current instance, said of B's incarnations when it answered. B#2 deregisters A
    // and refuses the call of A's restore, which opens degraded under the fence. B, the older one, still has A registered and answers
    // next. K-1: "while its fence stands the transaction registers no peer".
    // Catches: the peer registered by whatever transaction applies the row, or at any answer, whoever gave it and whatever refuses the
    // site's writes; the fence lifted with the row because the answer completed an exchange.
    [CaseTheory("C-159", "K-1", "K-4", "I-5", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C159_an_older_instance_that_brings_the_row_under_the_current_ones_fence_has_no_peer_registered(bool handshakeFirst)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var ofB = (await w.Replication(w.B)).Site;
        await w.Cut(w.A, w.B);
        var beside = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(beside.Step == RestoreStep.OpenDegraded, $"B#2 to open degraded ({beside.Step})");
        var b2 = beside.Instance;
        await w.Heal(w.A, b2);
        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Deregister));
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the restore to open degraded, its call refused ({restored.Step})");
        var a2 = restored.Instance;
        await AssertFenced(w, a2);
        (await w.Report(a2)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        AssertSetup((await w.Replication(a2)).PeerOf(ofB) is null && !await HoldsTheRow(w, a2, ofB), "the restore to hold neither row");
        await w.Heal(a2, w.B);

        if (handshakeFirst)
        {
            (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);
            Assert.False(await HoldsTheRow(w, a2, ofB));
            await AssertFencedWithNobodyRegistered();
        }

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.True((await w.Replication(a2)).IncarnationOf((await w.Replication(b2)).CurrentIncarnation)?.IsCurrent, "I-5: what A kept is merged with the row.");
        await AssertFencedWithNobodyRegistered();
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertFencedWithNobodyRegistered();

        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Register));
        (await w.Handshake(a2, b2)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(PeerStatus.Enabled, (await w.Replication(a2)).PeerOf(ofB)?.Status);
        await AssertWritesAgain(w, a2);

        async Task AssertFencedWithNobodyRegistered()
        {
            Assert.Null((await w.Replication(a2)).PeerOf(ofB));
            await AssertFenced(w, a2);
            (await w.Report(a2)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        }
    }

    /// <summary>
    /// B#2 is restored beside B and is B's current instance; it pulls from A, deregisters A, and refuses A's pull. A holds no row
    /// of B's site, is fenced and shows the alert. Gives B's site and B#2's incarnation.
    /// </summary>
    private static async Task<(SiteId SiteB, IncarnationId Current)> RefusedAsDeregisteredByTheCurrentInstance(SpecWorld w)
    {
        var ofB = (await w.Replication(w.B)).Site;
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, $"B#2 to open ({restored.Step})");
        var b2 = restored.Instance;
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Deregister));
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.RefusedDeregistered);
        AssertSetup(!await HoldsTheRow(w, w.A, ofB), "A to hold no row of B's site");
        await AssertFenced(w, w.A);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        return (ofB, (await w.Replication(b2)).CurrentIncarnation);
    }

    // ---- C-160 -----------------------------------------------------------------------------------------

    // Two sites initialised apart (`SpecWorld.TwoSitesApart`), since a site that loads a seed registers its exporter and never
    // refuses it as not registered. B's own administrator acts at B.

    // B#2, B's current instance, has not registered A, and A has kept its report. B, the older one, has A registered.
    // Catches: the alert ended by whoever completes an exchange, because without the row nobody is known to be older; or by the
    // transaction that applies the row, without what was kept.
    [CaseTheory("C-160", "K-1", "K-4", "I-5", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C160_the_alert_of_the_current_instances_refusal_stands_through_the_older_ones_answers_before_and_after_the_row(bool handshakeFirst)
    {
        await using var w = await SpecWorld.TwoSitesApart();
        var h = await RefusedAsNotRegisteredByTheCurrentInstance(w);

        if (handshakeFirst)
        {
            (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
            Assert.False(await HoldsTheRow(w, w.A, h.SiteB));
            (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerNotRegistered);
        }

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.True((await w.Replication(w.A)).IncarnationOf(h.Current)?.IsCurrent, "I-5: what A kept is merged with the row.");
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerNotRegistered);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerNotRegistered);
        Assert.Null((await w.Replication(w.A)).ReadOnly);
    }

    // B#2's clock is put right and it registers A. It answers a handshake alone and then the pull that brings the row, or that
    // pull at once.
    // Catches: the alert ended at the handshake; one that waits for an exchange more after the one that brought the row.
    [CaseTheory("C-160", "K-1", "K-4", "I-5", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C160_the_alert_ends_with_the_row_where_the_current_instance_answers(bool handshakeFirst)
    {
        await using var w = await SpecWorld.TwoSitesApart();
        var h = await RefusedAsNotRegisteredByTheCurrentInstance(w);
        await RegistersA(w, h);

        if (handshakeFirst)
        {
            (await w.Handshake(w.A, h.Instance)).AssertExchange(ExchangeResult.Completed);
            Assert.False(await HoldsTheRow(w, w.A, h.SiteB));
            (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerNotRegistered);
        }

        (await w.Pull(w.A, h.Instance)).AssertExchange(ExchangeResult.Completed);

        Assert.True(await HoldsTheRow(w, w.A, h.SiteB));
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);
    }

    // B was initialised with its clock five minutes ahead, so the change that creates its row waits at A for clock skew. The
    // exchange that brought it is over when the operator accepts it; the next one is the current instance's or the older one's.
    // Catches: the alert ended by the override, on the word of the exchange that brought the row or on none; an exchange after it
    // that is not judged any more.
    [CaseTheory("C-160", "K-1", "K-4", "T-6", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C160_a_row_that_the_override_applies_leaves_the_alert_to_the_next_exchange(bool currentAnswersNext)
    {
        await using var w = await SpecWorld.TwoSitesApart(spec => spec with
        {
            Sites = new ValueList<SiteSpec>([spec.Sites[0], spec.Sites[1] with { WallClockOffset = TimeSpan.FromMinutes(5) }]),
        });
        var h = await RefusedAsNotRegisteredByTheCurrentInstance(w);
        if (currentAnswersNext)
        {
            await RegistersA(w, h);
        }

        (await w.Pull(w.A, currentAnswersNext ? h.Instance : w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(!await HoldsTheRow(w, w.A, h.SiteB), "the row of B's site to wait for clock skew");
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerNotRegistered);

        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));

        Assert.True((await w.Replication(w.A)).IncarnationOf(h.Current)?.IsCurrent, "I-5: what A kept is merged with the row.");
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerNotRegistered);

        (await w.Handshake(w.A, currentAnswersNext ? h.Instance : w.B)).AssertExchange(ExchangeResult.Completed);

        if (currentAnswersNext)
        {
            (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);
        }
        else
        {
            (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerNotRegistered);
        }
    }

    private sealed record NotRegistered(SiteId SiteB, SiteRef Instance, IncarnationId Current);

    /// <summary>
    /// A registers B. B is backed up, and only then registers A. B#2 is restored beside B from that backup, with rejoin and A out of
    /// reach, opens degraded, and is B's current instance. Its wall clock jumps further ahead than the skew bound, so that it may not
    /// write (T-5) when it pulls from A: it registers nobody (K-4), and A keeps its report. It then refuses A's pull as not registered.
    /// </summary>
    private static async Task<NotRegistered> RefusedAsNotRegisteredByTheCurrentInstance(SpecWorld w)
    {
        var (ofA, ofB) = ((await w.Replication(w.A)).Site, (await w.Replication(w.B)).Site);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.AdminOf(w.B), w.A, PeerAction.Register));
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"B#2 to open degraded ({restored.Step})");
        var b2 = restored.Instance;
        await w.Clock(b2, new ClockStep.JumpWallClock(Jump));
        AssertSetup((await w.Replication(b2)).ReadOnly == ReadOnlyReason.ClockJumped, "B#2 not to be able to write");
        await w.Heal(w.A, b2);
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(b2)).PeerOf(ofA) is null, "B#2 to have registered nobody at A's answer");
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.NotRegistered);
        await w.Heal(w.A, w.B);
        AssertSetup(!await HoldsTheRow(w, w.A, ofB), "A to hold no row of B's site");
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerNotRegistered);
        return new NotRegistered(ofB, b2, (await w.Replication(b2)).CurrentIncarnation);
    }

    private static readonly TimeSpan Jump = TimeSpan.FromHours(1);

    /// <summary>B#2's wall clock is put right, and B's administrator registers A there.</summary>
    private static async Task RegistersA(SpecWorld w, NotRegistered h)
    {
        await w.Clock(h.Instance, new ClockStep.JumpWallClock(-Jump));
        await w.ActAssertCommitted(new ConfigurePeer(h.Instance, w.AdminOf(h.Instance), w.A, PeerAction.Register));
    }

    // ---- C-162 -----------------------------------------------------------------------------------------

    // B, which has no peer, prunes its stream by age, the creation of its row included, before it registers A.
    // Catches: the alert of pruned history left out because A knows no incarnation of B; the alert of the refusal ended by an
    // answer that nobody can be credited with; either of them left standing once A is seeded.
    [CaseFact("C-162", "K-1", "K-4", "I-7", Phase = "1A")]
    public async Task C162_a_site_whose_peer_pruned_its_own_row_before_it_registered_the_site_shows_both_alerts_until_it_is_seeded()
    {
        await using var w = await SpecWorld.TwoSitesApart();
        var ofB = (await w.Replication(w.B)).Site;
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.NotRegistered);
        await PrunedToItsHead(w, w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.AdminOf(w.B), w.A, PeerAction.Register));

        for (var i = 0; i < 2; i++)
        {
            await PullBringsNothing(w, w.A, w.B);
            await AssertPrunedHistoryOf(w, w.A, ofB);
            (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerNotRegistered);
        }

        Assert.False(await HoldsTheRow(w, w.A, ofB));
        await AssertSeededAndWell(w);
    }

    // B deregisters A before A has received anything, prunes its stream, and registers A again, acknowledging all that it
    // pruned. In the second row A has not registered B either, so that it holds neither row.
    // Catches: the fence lifted by that answer, or the alert of pruned history left out, at a site that knows no incarnation of
    // the peer; left out at one that has not registered it, whose alert has no peer's row to rest on.
    [CaseTheory("C-162", "K-1", "K-4", "I-7", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C162_the_fence_of_a_peer_that_pruned_its_own_row_stands_with_the_alert_of_pruned_history_until_the_site_is_seeded(bool peerRegistered)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = peerRegistered });
        var ofB = (await w.Replication(w.B)).Site;
        AssertSetup((await w.Replication(w.A)).PeerOf(ofB) is not null == peerRegistered, "A to have registered B as asked");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        await AssertFenced(w, w.A);
        var head = await PrunedToItsHead(w, w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = head.Value });

        for (var i = 0; i < 2; i++)
        {
            await PullBringsNothing(w, w.A, w.B);
            await AssertPrunedHistoryOf(w, w.A, ofB);
            await AssertFenced(w, w.A);
            (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        }

        Assert.False(await HoldsTheRow(w, w.A, ofB));
        await AssertSeededAndWell(w);
    }

    // "That alert does not rest on the lack of the row: where the first has never registered the other and holds its row from an earlier
    // pull, and the other deregisters it, prunes changes that it lacks and registers it again, acknowledging what that asks (C-165), all
    // before the first pulls again, its next pull is answered and raises the alert, and it is under no fence, since no pull of it was
    // refused" (decision 167). K-1: the site keeps the last answer of a peer that it has never registered and judges the alert from it.
    // The neighbouring history, in which A asks while it is deregistered, is not asserted here or anywhere: whether its fence lifts is open
    // since decision 106.
    // Catches: the last answer kept only while the row is not held, so that the alert is never raised, or ends with the row; the alert
    // taken for a stop; the kept answer dropped when A registers B, which is the first registration and no registration again (K-4).
    [CaseFact("C-162", "K-1", "K-4", "I-7", Phase = "1A")]
    public async Task C162_a_site_that_holds_the_row_and_never_registered_the_peer_shows_the_alert_and_no_fence_where_it_asked_only_after_all_that()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var ofB = (await w.Replication(w.B)).Site;
        var stream = await w.CurrentStream(w.B);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(await HoldsTheRow(w, w.A, ofB) && (await w.Replication(w.A)).PeerOf(ofB) is null, "A to hold the row and to have registered nobody");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "lacked", "Lacked"));
        await PrunedToItsHead(w, w.B);
        await RegistersAgain(w, w.B);
        var received = (await w.Replication(w.A)).CursorOf(stream);

        for (var i = 0; i < 2; i++)
        {
            await PullBringsNothing(w, w.A, w.B);
            await AssertPrunedHistoryOf(w, w.A, ofB);
            await AssertStopsNothing($"label{i}");
        }

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await AssertPrunedHistoryOf(w, w.A, ofB);
        await PullBringsNothing(w, w.A, w.B);
        await AssertPrunedHistoryOf(w, w.A, ofB);
        await AssertStopsNothing("registered");
        await AssertSeededAndWell(w);

        async Task AssertStopsNothing(string label)
        {
            var state = await w.Replication(w.A);
            Assert.Equal((SiteMode.Open, null), (state.Mode, state.ReadOnly));
            Assert.Equal(received, state.CursorOf(stream));
            (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
            await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, label));
        }
    }

    /// <summary>Ninety-one days pass, and the site prunes the whole of the stream it writes under. Gives the stream's head.</summary>
    private static async Task<Sequence> PrunedToItsHead(SpecWorld w, SiteRef site)
    {
        var stream = await w.CurrentStream(site);
        var head = (await w.Log(site)).Changes.Where(c => c.Ref.Coordinates.Stream == stream).Max(c => c.Ref.Coordinates.Sequence);
        await w.Elapse(PastTheAge);
        await w.RunJob(site, SiteJob.ChangeLogPruning);
        AssertSetup((await LogStartTests.LogStartOf(w, site, stream))?.Sequence == head, $"{site} to prune its stream to its head, its own row's creation included");
        return head;
    }

    private static async Task PullBringsNothing(SpecWorld w, SiteRef puller, SiteRef responder)
    {
        var report = await w.Pull(puller, responder);
        report.AssertExchange(ExchangeResult.Completed);
        Assert.Empty(report.Delivered);
    }

    private static async Task AssertPrunedHistoryOf(SpecWorld w, SiteRef instance, SiteId peer) =>
        Assert.Equal(peer, Assert.Single((await w.Report(instance)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);

    private static async Task AssertSeededAndWell(SpecWorld w)
    {
        var seeded = await w.SeedFrom(w.B, w.A);
        Assert.Equal(RestoreStep.Open, seeded.Step);
        await w.Settle();
        var report = await w.Report(seeded.Instance);
        report.AssertNoActiveAlert(AlertKind.PrunedHistory);
        report.AssertNoActiveAlert(AlertKind.PeerNotRegistered);
        report.AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        Assert.Null((await w.Replication(seeded.Instance)).ReadOnly);
        await w.AssertFreshOk(seeded.Instance, w.B);
    }

    // ---- What ends the alert though the row is not held ------------------------------------------------

    /// <summary>What A meets, holding no row of B's site, while it shows the alert of a refusal as not registered.</summary>
    public enum Met
    {
        /// <summary>A's own pull shows that it has gone back.</summary>
        GoneBackByItsPull,

        /// <summary>B's pull shows it.</summary>
        GoneBackByThePeersPull,

        /// <summary>A refuses B's answer, whose rule version is below A's minimum.</summary>
        RefusesTheVersion,

        /// <summary>B refuses A's request for A's rule version.</summary>
        IsRefusedForItsVersion,

        /// <summary>B refuses A's pull as deregistered.</summary>
        IsRefusedAsDeregistered,

        /// <summary>B refuses so the call of an enabling, at A restored isolated.</summary>
        IsRefusedAsDeregisteredAtACall,
    }

    // K-1: until the row is held no answer ends this alert, "but for one that shows that the site has gone back and one that the
    // site refuses for a rule version". A refusal by the peer "is no answer in this sense, since it credits nobody: one that takes the
    // place of a refusal as not registered ends that alert here as at any site" (decision 162, point 1): for a rule version, or as
    // deregistered, in an exchange or at a call.
    // Catches: K-1's rule for a site without the row read as one without exceptions, which leaves a stopped instance with an alert
    // that nothing ends.
    [SubjectTheory(Subjects.EndedWithoutTheRowHeld, "K-1", "K-4", "161")]
    [InlineData(Met.GoneBackByItsPull)]
    [InlineData(Met.GoneBackByThePeersPull)]
    [InlineData(Met.RefusesTheVersion)]
    [InlineData(Met.IsRefusedForItsVersion)]
    [InlineData(Met.IsRefusedAsDeregistered)]
    [InlineData(Met.IsRefusedAsDeregisteredAtACall)]
    public async Task The_alert_of_a_refusal_as_not_registered_ends_without_the_row_where_nobody_is_credited(Met met)
    {
        await using var w = await SpecWorld.TwoSitesApart();
        var ofB = (await w.Replication(w.B)).Site;
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.NotRegistered);
        var refused = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.AdminOf(w.B), w.A, PeerAction.Register));
        if (met is Met.GoneBackByItsPull or Met.GoneBackByThePeersPull)
        {
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
            (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
            await w.PutBack(refused);
        }

        var a = w.A;
        if (met is Met.IsRefusedAsDeregistered or Met.IsRefusedAsDeregisteredAtACall)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.AdminOf(w.B), w.A, PeerAction.Deregister));
        }

        if (met == Met.IsRefusedAsDeregisteredAtACall)
        {
            await w.Cut(w.A, w.B); // A load that does not rejoin asks the peer too, where it is in reach.
            var isolated = await w.Restore(new RestoreBackup(refused) { Rejoin = false });
            AssertSetup(isolated.Step == RestoreStep.OpenIsolated, $"A to open isolated ({isolated.Step})");
            a = isolated.Instance;
            await w.Heal(a, w.B);
        }

        (await w.Report(a)).AssertAlertActive(AlertKind.PeerNotRegistered);

        switch (met)
        {
            case Met.GoneBackByItsPull:
                (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.GoneBack);
                break;
            case Met.GoneBackByThePeersPull:
                (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Unreachable);
                break;
            case Met.RefusesTheVersion:
                await w.SetBuild(w.A, Builds.Rules(2, 2));
                (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);
                break;
            case Met.IsRefusedAsDeregistered:
                (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
                break;
            case Met.IsRefusedAsDeregisteredAtACall:
                await w.Act(new EnableReplication(a));
                break;
            default:
                await w.SetBuild(w.B, Builds.Rules(2, 2));
                (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);
                break;
        }

        var goneBack = met is Met.GoneBackByItsPull or Met.GoneBackByThePeersPull;
        Assert.Equal(goneBack ? SiteMode.GoneBack : met == Met.IsRefusedAsDeregisteredAtACall ? SiteMode.OpenIsolated : SiteMode.Open, (await w.Replication(a)).Mode);
        Assert.False(await HoldsTheRow(w, a, ofB));
        (await w.Report(a)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);
        if (met is Met.IsRefusedAsDeregistered or Met.IsRefusedAsDeregisteredAtACall)
        {
            (await w.Report(a)).AssertAlertActive(AlertKind.DeregisteredByPeer);
            await AssertFenced(w, a);
        }
    }

    // ---- The setup -------------------------------------------------------------------------------------

    /// <summary>The instance registers A again, acknowledging the number of its own changes that it says it has pruned (K-4).</summary>
    internal static async Task RegistersAgain(SpecWorld w, SiteRef instance)
    {
        var asked = (await w.Act(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Register))).AssertRefused(RefusalKind.Unacknowledged);
        AssertSetup(asked.PrunedChanges > 0, $"{instance} to have pruned what A may lack");
        await w.ActAssertCommitted(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = asked.PrunedChanges });
    }

    internal static async Task<bool> HoldsTheRow(SpecWorld w, SiteRef instance, SiteId site) =>
        (await w.Replication(instance)).Incarnations.Any(i => i.Site == site);
}
