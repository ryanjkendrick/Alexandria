using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's thirteenth round of P0-17, by the numbers of its report and the
// lead's rulings.
public sealed class FuzzerRound13Tests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // l62 (T-5, I-9), what the product does: a restore whose loaded rows hold an HLC at the largest
    // logical counter, at the wall clock's millisecond, cannot stamp its adoption. A's next stamp is
    // made to take the largest counter, and B applies that change, so B is read-only because its
    // logical counter is exhausted. B is backed up and restored beside, rejoining, stopped before the
    // replay, to open degraded if A is out of reach. The adoption is refused as the guard refuses any
    // write, with the reason: the instance stays loaded, in maintenance, with no incarnation and no
    // mark, and writes nothing replicated; only the refusal is kept, so that the open check answers
    // it. Completed again on the same millisecond it is refused again. Once the wall clock has passed
    // that millisecond, the completion adopts, and goes on as any restore does: with A in reach it
    // takes its mark and, holding all of it, opens; with A out of reach it opens degraded.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Finding_l62_a_restore_that_cannot_stamp_its_adoption_is_refused_and_writes_nothing_until_the_wall_clock_passes_the_counter(bool peerInReach)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var incarnationA = (await a.Read(r => r.Counter(default)))!.Incarnation!.Value;
        await a.Store.Transactions.Run(new SetClock(new Hlc(DirectSite.Start.ToUnixTimeMilliseconds(), uint.MaxValue - 1, DirectSite.SiteA, incarnationA)), Cancel);
        var full = (await a.Site.CreateProject(admin, "p2", "ops", Cancel)).AssertCommittedHlc();
        AssertSetup(full.Logical == uint.MaxValue, "A's write to take the largest logical counter");
        await b.PullFrom(a);
        AssertSetup((await b.Site.ObserveReplication(Cancel)).ReadOnly == ReadOnlyCause.LogicalCounterExhausted, "B to be read-only, its logical counter exhausted");

        await using var restored = await b.Backup();
        var log = await restored.Read(r => r.Changes(default));
        var rows = await restored.Read(r => r.ReplicatedRows(default));
        IPeerLink link = peerInReach ? new DirectLink(a.Site, DirectSite.SiteB) : new NoAnswer();

        var progress = await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: true, StopBeforeReplay: true), link, Cancel);

        Assert.Equal(RestorePhase.Loaded, progress.Phase);
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.LogicalCounterExhausted), progress.Refusal);
        Assert.Null(progress.Incarnation);
        await AssertLoadedAndRefused(restored, full, log, rows);
        Assert.Equal(WriteRefusal.NotAdopted, (await restored.Site.CreateProject(admin, "p3", "web", Cancel)).Refusal);

        var again = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal(RestorePhase.Loaded, again.Phase);
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.LogicalCounterExhausted), again.Refusal);
        await AssertLoadedAndRefused(restored, full, log, rows);

        a.Clock.Advance(TimeSpan.FromMilliseconds(1));
        b.Clock.Advance(TimeSpan.FromMilliseconds(1));
        var completed = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Null(completed.Refusal);
        Assert.Equal(RestorePhase.Open, completed.Phase);
        Assert.Equal(peerInReach ? ServiceMode.Open : ServiceMode.OpenDegraded, completed.Mode);
        var adopted = (await restored.Read(r => r.Counter(default)))!;
        Assert.NotNull(adopted.Incarnation);
        var own = (await restored.Read(r => r.Find<SiteRow>(new EntityId(DirectSite.SiteB.Value), default)))!;
        Assert.Equal(adopted.Incarnation, own.CurrentIncarnation);
        Assert.Equal(new Hlc(full.PhysicalMilliseconds + 1, 0, DirectSite.SiteB, adopted.Incarnation!.Value), own.CurrentIncarnationHlc);
        Assert.True((await restored.Site.CreateProject(admin, "p3", "web", Cancel)).IsCommitted);
    }

    // What a restore refused its adoption is left as: loaded, in maintenance, not adopted, its
    // refusal kept, no mark; its clock as the backup held it; its log and replicated rows as loaded.
    private static async Task AssertLoadedAndRefused(DirectSite restored, Hlc full, IReadOnlyList<ChangeRow> log, IReadOnlyList<ReplicatedRow> rows)
    {
        var state = (await restored.Read(r => r.State(default)))!;
        Assert.Equal(RestorePhase.Loaded, state.RestorePhase);
        Assert.Equal(ServiceMode.Maintenance, state.Mode);
        Assert.Equal(StampRefusal.LogicalCounterExhausted, state.AdoptionRefusal);
        Assert.Empty(state.HighWaterMark);
        var counter = (await restored.Read(r => r.Counter(default)))!;
        Assert.Null(counter.Incarnation);
        Assert.Equal(full, counter.LastHlc);
        Assert.Equal(log, await restored.Read(r => r.Changes(default)));
        Assert.Equal(rows.Count, (await restored.Read(r => r.ReplicatedRows(default))).Count);
        var seen = await restored.Site.ObserveReplication(Cancel);
        Assert.Equal(ReadOnlyCause.Maintenance, seen.ReadOnly);
        Assert.Equal(RestorePhase.Loaded, seen.RestorePhase);
        Assert.Empty(seen.Alerts);
        Assert.DoesNotContain((await restored.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.LogicalCounterExhausted);
    }

    // M1, e22 (I-7; decision 61): the fall of decision 59 is of the peer's part of a restore's mark
    // alone, and a mark is never below what the restoring site holds of the stream. A writes a
    // project, is backed up, and writes another; B has pulled none of them. A is restored from the
    // backup, rejoining, stopped, replacing: its loaded rows hold A's old stream further than B
    // reports it. At A#2's first exchange B, its peer's current incarnation, reports A's old stream,
    // now retired, at less than the mark asks: the mark stays at what A#2 holds, which it has reached,
    // and A#2 opens. Whether A holds a row for B or not (the world unregistered, as in e22).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Finding_M1_e22_a_restores_mark_does_not_fall_below_what_its_loaded_rows_hold(bool registered)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = registered });
        var oldA = await w.CurrentStream(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p5", "ops"));
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true })).Instance;
        var loaded = (await w.Replication(a2)).Cursors[oldA].Received;
        var reported = (await w.Replication(w.B)).Cursors[oldA].Received;
        AssertSetup(reported < loaded, "B to hold less of A's old stream than A#2's loaded rows");

        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(loaded, (await w.Replication(a2)).HighWaterMark[oldA]);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(loaded, (await w.Replication(a2)).HighWaterMark[oldA]);
        // Decision 98: A's backup holds no row of B, so the restore opens only after an exchange that
        // follows the one that brought that row, in which B's current incarnation reports to it.
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(loaded, (await w.Replication(a2)).HighWaterMark[oldA]);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
    }

    // M1, c38 (I-7; decision 61): the mark an enable captures falls no lower either. B writes two
    // projects that A does not pull, and is backed up; B is restored isolated, replacing, and opens
    // isolated. Enabled, it takes its mark of B's old stream from what its loaded rows hold, above
    // what A reports; at its next exchange with A the mark stays there, and B#2 opens.
    [Fact]
    public async Task Finding_M1_c38_an_enabled_restores_mark_does_not_fall_below_what_its_loaded_rows_hold()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var oldB = await w.CurrentStream(w.B);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p2", "ops"));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p3", "web"));
        var b2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = false, StopBeforeReplay = false, ReplaceInstance = true })).Instance;
        AssertSetup((await w.Act(new EnableReplication(b2) { StopBeforeReplay = true })).Step == RestoreStep.Adopted, "B#2 to be enabled");
        var loaded = (await w.Replication(b2)).Cursors[oldB].Received;
        AssertSetup((await w.Replication(w.A)).Cursors[oldB].Received < loaded, "A to hold less of B's old stream than B#2's loaded rows");

        (await w.Handshake(b2, w.A)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(loaded, (await w.Replication(b2)).HighWaterMark[oldB]);
        await w.CompleteAssertOpen(b2, w.A);
    }

    // M1, n94 (I-7; decision 61): a stream of the site's own that the peer never received. A is
    // restored isolated, stopped, replacing, and A#2's adoption writes its first changes; A#2 is
    // backed up and restored, rejoining, stopped, replacing. A#3's loaded rows hold A#2's stream,
    // which B never received. A#3's pull tells B of A#2 as retired, B's answer reports that stream at
    // nothing, and the mark of it stays at what A#3 holds.
    [Fact]
    public async Task Finding_M1_n94_a_restores_mark_of_an_own_stream_the_peer_never_received_stays_at_what_it_holds()
    {
        await using var w = await SpecWorld.TwoSites();
        var a2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = false, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        var streamA2 = await w.CurrentStream(a2);
        var a3 = (await w.Restore(new RestoreBackup(await w.TakeBackup(a2)) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        var held = (await w.Replication(a3)).Cursors[streamA2].Received;
        AssertSetup(held > Sequence.Zero, "A#3's loaded rows to hold A#2's stream");
        AssertSetup((await w.Replication(a3)).HighWaterMark[streamA2] == held, "A#3's mark of A#2's stream to be what it holds");

        (await w.Pull(a3, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.False((await w.Replication(w.B)).Cursors.TryGetValue(streamA2, out var atB) && atB.Received > Sequence.Zero, "B never received A#2's stream.");
        Assert.Equal(held, (await w.Replication(a3)).HighWaterMark[streamA2]);
        // Decision 98: A#2's backup holds no row of B, so the restore opens only after an exchange that
        // follows the one that brought that row, in which B's current incarnation reports to it.
        (await w.Pull(a3, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(held, (await w.Replication(a3)).HighWaterMark[streamA2]);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a3))).Step);
    }

    // M4, l20 (D-10; decision 61): the time a buffered change carries is taken again only where a
    // change that waited as unknown or for skew begins to wait for a missing dependency; a change
    // that passes from one of those two reasons to the other has no bound to restart. B's clock runs
    // an hour ahead; A's build does not know a revision; B's revision reaches A and is deferred for
    // skew. Thirty-one days later it passes the skew check at A and waits on as unknown, with the
    // time of its receipt, on the wall clock and in running time.
    [Fact]
    public async Task Finding_M4_l20_a_change_that_waited_for_skew_and_waits_on_as_unknown_keeps_the_time_of_its_receipt()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Elapse(w.B, TimeSpan.FromHours(1));
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.PageRevision, OperationKind.AddRevision));
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, d.Page, d.Revision, "edit 61"));
        await w.Pull(w.A, w.B);
        var deferred = Assert.Single((await w.Replication(w.A)).Buffer);
        AssertSetup(deferred.Reason == BufferReason.ClockSkew, "B's revision to be deferred for skew at A");

        await w.Elapse(TimeSpan.FromDays(31));
        await w.Settle();

        var waiting = Assert.Single((await w.Replication(w.A)).Buffer);
        Assert.Equal(BufferReason.UnknownOperation, waiting.Reason);
        Assert.Equal((deferred.ReceivedAt, deferred.ReceivedRunTime), (waiting.ReceivedAt, waiting.ReceivedRunTime));
    }

    // l53 (P-6; decision 61): a project's delete record names every incarnation the site keeps a
    // cursor for, one at zero included. A is restored from a backup, stopped, replacing, and A#2
    // tells B of its incarnation in a handshake, B pulling nothing of it; A is restored again from
    // the same backup, replacing. B reports A#2 at nothing, so A#3 retires A#2 and keeps a cursor
    // for it at zero. A#3 then creates a project and deletes it: the record names A#2 at zero.
    [Fact]
    public async Task Finding_l53_a_delete_record_names_a_retired_incarnation_kept_at_zero()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        var streamA2 = await w.CurrentStream(a2);
        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        var a3 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        await w.CompleteAssertOpen(a3, w.B);
        AssertSetup((await w.Replication(a3)).Cursors.TryGetValue(streamA2, out var kept) && kept.Applied == Sequence.Zero, "A#3 to keep a cursor for A#2 at zero");

        var project = (await w.ActAssertCommitted(new CreateProject(a3, w.Admin, "p2", "ops"))).Value;
        await w.ActAssertCommitted(new Delete(a3, w.Admin, project));

        var record = Assert.Single((await w.Registers(a3)).Projects[project.Id].Deletes);
        Assert.True(record.ObservedWatermarks.TryGetValue(streamA2, out var named), "The record names A#2.");
        Assert.Equal(Sequence.Zero, named);
        var current = await w.CurrentStream(a3);
        Assert.Equal((await w.Replication(a3)).Cursors.Keys.Append(current).Distinct().Order(), record.ObservedWatermarks.Keys.Order());
    }

    // l59 (K-4; decision 61): a site that receives the refusal as deregistered fences itself
    // read-only and raises the alert, whether or not it holds a row for the site that refused it. In
    // a world whose sites did not register each other, A holds no row for B, and B deregisters A;
    // A's pull is refused as deregistered. A is read-only with the alert, and its writes are refused.
    // The fence lifts as K-4 says: B registers A again, and A's next pull, answered by B's current
    // incarnation, completes.
    [Fact]
    public async Task Finding_l59_a_site_with_no_peer_row_refused_as_deregistered_is_fenced_until_an_exchange_completes()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        AssertSetup((await w.Replication(w.A)).Peers.Count == 0, "A to hold no peer row");

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);

        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.A)).ReadOnly);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Act(new CreateProject(w.A, w.Admin, "p2", "ops"))).Refusal?.ReadOnlyReason);

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.Null((await w.Replication(w.A)).ReadOnly);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p3", "web"));
    }

    // l59 with n134 (K-4; decisions 59 and 61): for a site with no peer row as for one with, the
    // alert follows the last answer and the fence does not. B, on rules 2 with minimum 2,
    // deregisters A, and A's pull is refused as deregistered; B registers A again, and A's pull is
    // now refused by rule version, which completes nothing: the alert ends and A stays read-only.
    [Fact]
    public async Task Finding_l59_a_refusal_by_rule_version_ends_the_alert_but_not_the_fence_of_a_site_with_no_peer_row()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.SetBuild(w.B, Builds.Rules(2, 2));
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.A)).ReadOnly);

        await w.SetBuild(w.B, SiteBuild.Current);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Null((await w.Replication(w.A)).ReadOnly);
    }

    // l59 (K-4; decision 61), where the fence of a site with no peer row is kept: on its state,
    // which a backup carries. A, with no row for B, is backed up; B deregisters it, and A, fenced by
    // B's refusal, is backed up again. Restored isolated from the second backup, its incarnation call
    // meets B's refusal still, and it keeps the fence and the alert its loaded rows hold. Restored rejoining from the first,
    // which holds no fence, while B still refuses it, its incarnation call meets the refusal: it
    // opens degraded, fenced. Once B registers A again, the rejoining instance's pull completes and
    // the fence lifts.
    [Fact]
    public async Task Finding_l59_the_fence_of_a_site_with_no_peer_row_is_carried_in_a_backup_and_met_at_a_restores_call()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var before = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        var fenced = await w.TakeBackup(w.A);

        var isolated = await w.Restore(new RestoreBackup(fenced) { Rejoin = false, StopBeforeReplay = false, ReplaceInstance = false });

        AssertSetup(isolated.Step == RestoreStep.OpenIsolated, "the isolated restore to open isolated");
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(isolated.Instance)).ReadOnly);
        (await w.Report(isolated.Instance)).AssertAlertActive(AlertKind.DeregisteredByPeer);

        var rejoining = await w.Restore(new RestoreBackup(before) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true, OpenDegradedIfUnreachable = true });
        var opened = await w.Act(new CompleteRestore(rejoining.Instance));

        Assert.Equal(RestoreStep.OpenDegraded, opened.Step);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(rejoining.Instance)).ReadOnly);
        (await w.Report(rejoining.Instance)).AssertAlertActive(AlertKind.DeregisteredByPeer);

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        (await w.Pull(rejoining.Instance, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Null((await w.Replication(rejoining.Instance)).ReadOnly);
        await w.ActAssertCommitted(new CreateProject(rejoining.Instance, w.Admin, "p3", "web"));
    }

    // I-7 (decisions 59 and 61): one handshake that both lowers a restore's mark and stops the
    // restore at pruned history keeps the lowered mark. A is backed up and writes a project B pulls;
    // B is backed up, and writes two that A does not pull; A is restored from its backup beside its old
    // instance, rejoining, stopped, its mark taken from B. B is put back, under the same incarnation, so
    // that it holds less of its own stream than the mark asks, and then prunes A's project, which A's old
    // instance has acknowledged. A#2's handshake with it lowers the mark of B's stream and finds pruned
    // history for A's old stream. A B rebuilt from a seed would do for neither since decision 146: it is
    // a newer instance, and the mark that the older one gave is pending.
    [Fact]
    public async Task A_handshake_that_lowers_a_restores_mark_and_finds_pruned_history_keeps_the_lowered_mark()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var oldA = await w.CurrentStream(w.A);
        var oldB = await w.CurrentStream(w.B);
        var backup = await w.TakeBackup(w.A);
        var pruned = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Last();
        await w.Settle();
        var backupOfB = await w.TakeBackup(w.B);
        var reported = (await w.Replication(w.A)).Cursors[oldB].Received;
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p3", "web"));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p4", "web"));
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false })).Instance;
        var asked = (await w.Replication(a2)).HighWaterMark;
        await w.PutBack(backupOfB);
        await w.Elapse(TimeSpan.FromDays(91));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == pruned.Id), "B to prune the project of A's");
        var held = (await w.Replication(a2)).Cursors;
        AssertSetup(held[oldB].Received <= reported && reported < asked[oldB], "B to hold less of its stream than A#2's mark asks, and no less than A#2 holds");
        AssertSetup(held[oldA].Received < asked[oldA], "A#2's replay still to need A's old stream");

        await w.Handshake(a2, w.B);

        var after = await w.Replication(a2);
        Assert.Equal(RestoreStep.PrunedHistory, after.RestoreStep);
        Assert.Equal(reported, after.HighWaterMark[oldB]);
        Assert.Equal(asked[oldA], after.HighWaterMark[oldA]);
    }

    // K-4, the lead's question to both owners (no ruling yet), what the product does: a running site
    // refused as not registered by a site it holds no row for. A and B are initialised apart and
    // never register each other; B pulls from A and is refused as not registered. B records nothing:
    // it shows no alert of the refusal (that alert is read from a peer row), is not fenced, and
    // writes on.
    [Fact]
    public async Task A_site_with_no_peer_row_refused_as_not_registered_shows_no_alert_and_is_not_fenced()
    {
        await using var a = await DirectSite.Create();
        await using var b = await DirectSite.Create(DirectSite.SiteB, "B", machine: 2);
        await a.Site.Initialise(Cancel);
        var adminB = (await b.Site.Initialise(Cancel)).Administrator;

        var pull = await b.PullFrom(a);

        Assert.Equal(ExchangeOutcome.NotRegistered, pull.Outcome);
        var seen = await b.Site.ObserveReplication(Cancel);
        Assert.Empty(seen.Peers);
        Assert.Null(seen.ReadOnly);
        Assert.DoesNotContain((await b.Site.ObserveReport(Cancel)).Alerts, x => x.Kind is SiteAlertKind.PeerNotRegistered or SiteAlertKind.DeregisteredByPeer);
        Assert.True((await b.Site.CreateProject(adminB, "p2", "ops", Cancel)).IsCommitted);
    }

    // c49 (I-6, I-7, K-4; decisions 59, 61 and 146, M2), the fuzzer's history in a world whose sites did not
    // register each other: A is backed up and restored, rejoining, stopped, replacing; A#2 holds no
    // row for B and takes its mark of B's old stream from B's answer, though it holds nothing of it.
    // A seed exported at A#2 rebuilds B, which then holds nothing of B's old stream. At convergence
    // A#2's registration of B is refused in maintenance; A#2 pulls from B#2, whose row shows it that an
    // older instance gave its mark, so the mark is pending, and the completion takes another from B#2,
    // which reports nothing of B's old stream: A#2 opens and writes.
    [Fact]
    public async Task Finding_c49_a_restore_with_no_peer_row_whose_peer_was_seeded_from_it_opens()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var oldB = await w.CurrentStream(w.B);
        var a2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        var asked = (await w.Replication(a2)).HighWaterMark[oldB];
        AssertSetup(asked > Sequence.Zero && !(await w.Replication(a2)).Cursors.ContainsKey(oldB), "A#2's mark to ask for B's old stream, of which it holds nothing");
        var b2 = (await w.SeedFrom(a2, w.B)).Instance;

        (await w.Act(new ConfigurePeer(a2, w.Admin, b2, PeerAction.Register))).AssertRefused(RefusalKind.ReadOnly);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);

        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        // Decision 98: A's backup holds no row of B, so the restore opens only after an exchange that
        // follows the one that brought that row, in which B's current incarnation reports to it.
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        Assert.Equal(Sequence.Zero, (await w.Replication(a2)).HighWaterMark.GetValueOrDefault(oldB, Sequence.Zero));
        await w.ActAssertCommitted(new CreateProject(a2, w.Admin, "p2", "ops"));
    }

    // The fuzzer's shape fence-isolated (K-4; the lead's second addenda, contract step 1): a fence
    // carried in a backup and restored isolated. A deregisters B, and B's pull is refused; B, fenced,
    // is backed up. A registers B again, B's pull completes and lifts the fence, and B writes. B is
    // restored from the fenced backup, isolated, replacing. The isolated restore makes the
    // incarnation call too; with A in reach, A, which has registered B again, answers it: an answer
    // of another kind, which ends the alert and lifts nothing, so the instance opens isolated fenced,
    // with no alert. With A out of reach the restore takes no answer and keeps both. The same holds
    // for a site that holds no row for its peer, the fence and the alert kept on its state (decision
    // 61, l59): in a world whose sites did not register each other that site is A, and the roles swap.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Shape_fence_isolated_an_answered_isolated_restore_ends_the_alert_and_keeps_the_fence(bool registered, bool peerInReach)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = registered });
        var (site, peer) = registered ? (w.B, w.A) : (w.A, w.B);
        if (registered)
        {
            await w.Settle();
        }

        await w.ActAssertCommitted(new ConfigurePeer(peer, w.Admin, site, PeerAction.Deregister));
        (await w.Pull(site, peer)).AssertExchange(ExchangeResult.RefusedDeregistered);
        AssertSetup((await w.Replication(site)).Peers.Count == (registered ? 1 : 0), "the fenced site's peer rows to be as the world was set up");
        (await w.Report(site)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        var fenced = await w.TakeBackup(site);
        await w.ActAssertCommitted(new ConfigurePeer(peer, w.Admin, site, PeerAction.Register));
        (await w.Pull(site, peer)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new CreateProject(site, w.Admin, "p9", "web"));
        if (!peerInReach)
        {
            await w.Cut(w.A, w.B);
        }

        var restored = await w.Restore(new RestoreBackup(fenced) { Rejoin = false, StopBeforeReplay = false, ReplaceInstance = true });

        Assert.Equal(RestoreStep.OpenIsolated, restored.Step);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(restored.Instance)).ReadOnly);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Act(new CreateProject(restored.Instance, w.Admin, "p11", "docs"))).Refusal?.ReadOnlyReason);
        var report = await w.Report(restored.Instance);
        if (peerInReach)
        {
            report.AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        }
        else
        {
            report.AssertAlertActive(AlertKind.DeregisteredByPeer);
        }
    }

    // K-4 (the lead's ruling after the Model test of a refused adoption): a load whose incarnation
    // call is refused as deregistered is fenced by the refusal from the moment it opens, until it is
    // registered again and an exchange completes. An adoption refused after that call, as
    // uncorroborated, does not undo it: a later attempt that adopts with the peer out of reach has
    // had no answer of another kind, and opens fenced, with the alert. A deregisters B, two hours
    // pass, and B, its operating system's flag off, is restored rejoining (with the operator's
    // acknowledgement) or seeded from A, stopped; the adoption is refused. Where the refusal is met
    // at a completion's own call instead of the load's (A out of reach at the load, in reach at that
    // completion), it is kept the same way. Then, the flag on and A cut off, the completion adopts.
    [Theory]
    [InlineData("restore", "load")]
    [InlineData("seed", "load")]
    [InlineData("restore", "completion")]
    [InlineData("seed", "completion")]
    public async Task A_load_whose_call_was_refused_as_deregistered_is_fenced_when_a_later_attempt_adopts_with_the_peer_out_of_reach(string load, string refusedAt)
    {
        var spec = WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]) };
        await using var w = await SpecWorld.TwoSites(_ => spec);
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await w.Elapse(TimeSpan.FromHours(2));
        var seed = load == "seed" ? await w.ExportSeed(w.A) : null;
        if (refusedAt == "completion")
        {
            await w.Cut(w.A, w.B);
        }

        var loaded = seed is null
            ? await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true })
            : await w.SeedFrom(seed, w.B, stop: true);
        AssertSetup(loaded.Refusal?.ReadOnlyReason == ReadOnlyReason.ClockUncorroborated, "the adoption to be refused as uncorroborated");
        var b2 = loaded.Instance;
        if (refusedAt == "completion")
        {
            await w.Heal(w.A, b2);
            var again = await w.Act(new CompleteRestore(b2));
            AssertSetup(again.Refusal?.ReadOnlyReason == ReadOnlyReason.ClockUncorroborated, "the completion's adoption to be refused as uncorroborated");
        }

        await w.Clock(b2, new ClockStep.SetOperatingSystemSynchronised(true));
        await w.Cut(w.A, b2);

        var completed = await w.Act(new CompleteRestore(b2));

        Assert.Null(completed.Refusal);
        Assert.NotNull(completed.Incarnation);
        (await w.Act(new CreateProject(b2, w.Admin, "p9", "web"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(b2)).ReadOnly);
        (await w.Report(b2)).AssertAlertActive(AlertKind.DeregisteredByPeer);
    }

    // The same for a site that holds no row for the peer (decision 61, l59), which keeps the refusal
    // on its state. A site with no peer adopts without corroboration, so its adoption is refused here
    // as l62's is: B's last HLC takes the largest logical counter at the wall clock's millisecond. B,
    // initialised apart from A, is backed up and restored rejoining, stopped, with the operator's
    // acknowledgement; its call is refused as deregistered (at the load, or at a completion whose
    // adoption is refused again, the load's call unanswered). Once the wall clock has passed that
    // millisecond, a completion with the peer out of reach adopts: B opens fenced, with the alert.
    [Theory]
    [InlineData("load")]
    [InlineData("completion")]
    public async Task A_load_with_no_peer_row_whose_call_was_refused_as_deregistered_is_fenced_when_a_later_attempt_adopts(string refusedAt)
    {
        await using var b = await DirectSite.Create(DirectSite.SiteB, "B", machine: 2);
        var admin = (await b.Site.Initialise(Cancel)).Administrator;
        var incarnation = (await b.Read(r => r.Counter(default)))!.Incarnation!.Value;
        await b.Store.Transactions.Run(new SetClock(new Hlc(DirectSite.Start.ToUnixTimeMilliseconds(), uint.MaxValue, DirectSite.SiteB, incarnation)), Cancel);
        await using var restored = await b.Backup();
        AssertSetup((await restored.Read(r => r.Peers(default))).Count == 0, "B to hold no peer row");
        IPeerLink refusing = new Refusing(b.Clock, RefusalReason.Deregistered);

        var progress = await restored.Site.RestoreBackup(
            new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: true, StopBeforeReplay: true), refusedAt == "load" ? refusing : new NoAnswer(), Cancel);
        AssertSetup(progress.Refusal == WriteRefusal.ReadOnlyBecause(ReadOnlyCause.LogicalCounterExhausted), "the adoption to be refused, its counter exhausted");
        if (refusedAt == "completion")
        {
            var again = await restored.Site.CompleteRestore(refusing, Cancel);
            AssertSetup(again.Refusal == WriteRefusal.ReadOnlyBecause(ReadOnlyCause.LogicalCounterExhausted), "the completion's adoption to be refused");
        }

        b.Clock.Advance(TimeSpan.FromMilliseconds(1));
        var completed = await restored.Site.CompleteRestore(new NoAnswer(), Cancel);

        Assert.Null(completed.Refusal);
        Assert.Equal(ServiceMode.OpenDegraded, completed.Mode);
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.DeregisteredByPeer), (await restored.Site.CreateProject(admin, "p2", "ops", Cancel)).Refusal);
        Assert.Contains((await restored.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.DeregisteredByPeer);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    private sealed class SetClock(Hlc hlc) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken) =>
            Task.FromResult(TransactionEnd<bool>.Committed(true, counter! with { LastHlc = hlc }));
    }

    private sealed class NoAnswer : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }

    private sealed class Refusing(TimeProvider clock, RefusalReason reason) : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            Task.FromResult<byte[]?>(new RefusedAnswer(clock.GetUtcNow(), reason).ToBytes());
    }
}

internal static class Round13Assertions
{
    public static Hlc AssertCommittedHlc<T>(this LocalWriteOutcome<T> outcome)
    {
        Assert.True(outcome.IsCommitted, $"Expected the write to commit, but it was refused: {outcome.Refusal}.");
        return outcome.Hlc!.Value;
    }
}
