using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Spec.Support;
using StoredKind = Alexandria.Core.Storage.ConversationKind;
using StoredRole = Alexandria.Core.Storage.MessageRole;

namespace Alexandria.Replication.Tests.Product;

// Retention between two sites driven directly, for what the contract cannot express: which buffered
// changes hold a peer back from being current (X-3, decision 44); a retention pass stopped part way
// (X-7); the retention of activity audit events, which has no setting for its period in the contract
// (K-3); the report of a redaction no expunge accounts for, at the tick (D-10, decision 43); and a
// responder that will not serve across what it pruned (K-1, restore step 3).
public sealed class RetentionDirectTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // X-3 and decision 44 (pins that only a buffered change that holds a watermark keeps the peer
    // from being current): p deleted at A, acknowledged and aged. A change of B's waiting at A as an
    // embedding set awaiting its generation holds nothing back, and A purges p; one waiting for a
    // missing dependency makes B not current, and A purges nothing.
    [Theory]
    [InlineData(BufferReason.AwaitingGeneration, true)]
    [InlineData(BufferReason.MissingDependencies, false)]
    public async Task Only_a_buffered_change_that_holds_a_watermark_keeps_the_peer_from_being_current(BufferReason reason, bool purges)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var page = await DeletedPageAcknowledgedAndAged(a, b, admin);
        var ofB = (await a.Read(r => r.Changes(default))).First(c => c.OriginSite == DirectSite.SiteB);
        await a.Store.Transactions.Run(new Rewrite(w => w.Put(BufferedAs(ofB, reason, a.Clock.GetUtcNow()), default)), Cancel);

        Assert.Equal(purges, (await a.Site.ObserveReplication(Cancel)).CurrentPeers.Contains(DirectSite.SiteB));
        var retention = await a.Site.RunRetention(Cancel);
        var expected = purges ? new[] { page } : [];
        Assert.Equal(expected, retention.Purged);
    }

    // X-3 (pins that a restore counts no pull its backup records, whichever way its call fails): B is
    // backed up a moment after a fresh pull from A, with p deleted, acknowledged and aged, and is
    // restored at once to rejoin. Its call to A is not answered, or is refused as not registered,
    // which the restore treats as a peer out of reach (I-6), or as deregistered (K-4). It opens
    // degraded, A is not current at it, and it purges nothing; the deregistered one is fenced besides.
    [Theory]
    [InlineData(null)]
    [InlineData(RefusalReason.NotRegistered)]
    [InlineData(RefusalReason.Deregistered)]
    public async Task A_restore_whose_call_reaches_no_peer_counts_no_pull_its_backup_records(RefusalReason? answer)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await DeletedPageAcknowledgedAndAged(a, b, admin);
        AssertSetup((await b.Site.ObserveReplication(Cancel)).CurrentPeers.Contains(DirectSite.SiteA), "A to be current at B, its last pull fresh");

        await using var restored = await b.Backup();
        var link = new Answering(b.Clock, answer);
        await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: true, StopBeforeReplay: false), link, Cancel);
        var opened = await restored.Site.CompleteRestore(link, Cancel);
        AssertSetup(opened.Mode == ServiceMode.OpenDegraded, $"the restore to open degraded ({opened.Phase}, {opened.Mode})");

        Assert.DoesNotContain(DirectSite.SiteA, (await restored.Site.ObserveReplication(Cancel)).CurrentPeers);
        var retention = await restored.Site.RunRetention(Cancel);
        Assert.Empty(retention.Purged);
        Assert.Equal(answer == RefusalReason.Deregistered ? ReadOnlyCause.DeregisteredByPeer : null, retention.StoppedBy?.ReadOnly);
    }

    // K-1 (pins what a request credited to no incarnation is taken as, as a build from before the
    // request named the incarnation its report is credited to would send): p deleted at A,
    // acknowledged by B and aged. A request from B naming no incarnation, acknowledging nothing, is
    // answered, but its report is neither kept nor counted: A keeps B's last report and purges p.
    [Fact]
    public async Task A_report_credited_to_no_incarnation_is_neither_kept_nor_counted()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var page = await DeletedPageAcknowledgedAndAged(a, b, admin);
        var before = (await a.Read(r => r.Peers(default))).Single(p => p.Site == DirectSite.SiteB);

        var request = new PullRequest(b.Clock.GetUtcNow(), ReplicationProtocol.Version, RulesStated.Of(BuildProfile.Current.Rules), [], []);
        Assert.IsType<PullAnswer>(ReplicationMessage.FromBytes(await a.Site.Respond(DirectSite.SiteB, request.ToBytes(), Cancel)));

        var after = (await a.Read(r => r.Peers(default))).Single(p => p.Site == DirectSite.SiteB);
        Assert.Equal(before.LastReportedWatermarks, after.LastReportedWatermarks);
        Assert.Equal(before.WatermarksReportedBy, after.WatermarksReportedBy);
        Assert.Equal(new[] { page }, (await a.Site.RunRetention(Cancel)).Purged);
    }

    // X-7 inherited (pins that a retention pass the site stops part way keeps what it committed):
    // two deleted pages are due; A's wall clock jumps ahead as the second purge begins, so the guard
    // of T-5 refuses it. The first purge stands and the pass says why it stopped; once the clock is
    // put right, the next pass purges the second.
    [Fact]
    public async Task A_retention_pass_stopped_part_way_keeps_its_purges_and_the_next_pass_purges_the_rest()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (first, _) = (await a.Site.CreatePage(admin, project.Id, "First", "Text", null, null, Cancel)).AssertCommitted();
        var (second, _) = (await a.Site.CreatePage(admin, project.Id, "Second", "Text", null, null, Cancel)).AssertCommitted();
        (await a.Site.Delete(admin, first, Cancel)).AssertCommitted();
        (await a.Site.Delete(admin, second, Cancel)).AssertCommitted();
        await Settle(a, b);
        Advance(PastTheAge, a, b);
        await Settle(a, b);

        a.Transactions.At(2, () => a.Clock.JumpWall(TimeSpan.FromHours(1)));
        var stopped = await a.Site.RunRetention(Cancel);
        Assert.Single(stopped.Purged);
        Assert.Equal(WriteRefusalKind.ReadOnly, stopped.StoppedBy?.Kind);
        Assert.Equal(ReadOnlyCause.ClockJumped, stopped.StoppedBy?.ReadOnly);
        Assert.NotNull(await a.Read(r => r.Find<PurgedEntityRow>(stopped.Purged[0].Id, default)));

        a.Clock.JumpWall(-TimeSpan.FromHours(1));
        var rest = await a.Site.RunRetention(Cancel);
        Assert.Equal(new[] { first, second }.Except(stopped.Purged), rest.Purged);
        Assert.Null(rest.StoppedBy);
    }

    // K-3 (pins the retention of activity audit events): with a period of ten days, an activity
    // event and an administrative one written at A and acknowledged by B. Eleven days on, A's pass
    // removes the activity event, recorded as that removal, and keeps the administrative one; B, on
    // its own schedule, still holds both until its own pass.
    [Fact]
    public async Task An_activity_audit_event_past_its_period_and_acknowledged_is_removed_at_each_site_on_its_own_schedule()
    {
        var (a, b, admin) = await DirectSite.CreatePair(e => e with { ActivityAuditPeriod = TimeSpan.FromDays(10) });
        await using var siteA = a;
        await using var siteB = b;
        var activity = (await a.Site.WriteAuditEvent(admin, AuditClass.Activity, "viewed", null, Cancel)).AssertCommitted();
        var administrative = (await a.Site.WriteAuditEvent(admin, AuditClass.Administrative, "granted", null, Cancel)).AssertCommitted();
        await Settle(a, b);
        Advance(TimeSpan.FromDays(9), a, b);
        await Settle(a, b);
        Assert.Equal(0, (await a.Site.RunRetention(Cancel)).ActivityEventsRemoved);

        Advance(TimeSpan.FromDays(2), a, b);
        Assert.Equal(1, (await a.Site.RunRetention(Cancel)).ActivityEventsRemoved);
        Assert.Null(await a.Read(r => r.Find<AuditEventRow>(activity.Id, default)));
        Assert.NotNull(await a.Read(r => r.Find<AuditEventRow>(administrative.Id, default)));
        Assert.Contains(await a.Read(r => r.Removals(default)), r => r.Row == activity && r.Cause == RemovalCause.ActivityAuditRetention);
        Assert.NotNull(await b.Read(r => r.Find<AuditEventRow>(activity.Id, default)));

        Assert.Equal(1, (await b.Site.RunRetention(Cancel)).ActivityEventsRemoved);
        Assert.Null(await b.Read(r => r.Find<AuditEventRow>(activity.Id, default)));
    }

    // K-3 and K-2 (pins the peer's acknowledgement, and both clocks, for audit retention): an activity
    // event B has not acknowledged is kept past its period; and with it acknowledged, a wall clock
    // jumped past the period, or running time past it with the wall clock set back, removes nothing.
    [Theory]
    [InlineData("unacknowledged")]
    [InlineData("wall clock alone")]
    [InlineData("running time alone")]
    public async Task An_activity_audit_event_is_kept_until_the_peer_acknowledges_it_and_its_period_has_passed_on_both_clocks(string missing)
    {
        var (a, b, admin) = await DirectSite.CreatePair(e => e with { ActivityAuditPeriod = TimeSpan.FromDays(10) });
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var activity = (await a.Site.WriteAuditEvent(admin, AuditClass.Activity, "viewed", null, Cancel)).AssertCommitted();
        switch (missing)
        {
            case "unacknowledged":
                Advance(TimeSpan.FromDays(11), a, b);
                break;
            case "wall clock alone":
                await Settle(a, b);
                a.Clock.JumpWall(TimeSpan.FromDays(11));
                break;
            default:
                await Settle(a, b);
                Advance(TimeSpan.FromDays(11), a, b);
                a.Clock.JumpWall(-TimeSpan.FromDays(11));
                break;
        }

        Assert.Equal(0, (await a.Site.RunRetention(Cancel)).ActivityEventsRemoved);
        Assert.NotNull(await a.Read(r => r.Find<AuditEventRow>(activity.Id, default)));
    }

    // D-10 and decision 43 (pins the report of a redaction no expunge accounts for, at the bound, and
    // that pruning keeps its change while the report reads it, and stops there): m drew on p; A
    // writes x after it and then expunges p, which redacts m's change; B takes m redacted and x, and
    // not the purge. One tick short of the bound nothing is reported; one tick past, the redaction
    // is, naming m and its prompt source, not the page the source belongs to. 91 days on, pruning
    // at B takes the stream's rows before m and keeps m and
    // x after it; once the purge arrives the report clears and m goes.
    [Fact]
    public async Task A_redaction_no_expunge_accounts_for_is_reported_past_the_bound_and_its_change_is_kept_until_the_expunge_arrives()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        await Settle(a, b);
        var conversation = (await a.Site.CreateConversation(admin, StoredKind.Documents, "Conversation", null, Cancel)).AssertCommitted();
        var written = await a.Site.AddMessage(
            admin, new MessageRequest(conversation.Id, StoredRole.Assistant, "drew on p") { PromptSources = [new PromptSourceRecord(revision, page)] }, Cancel);
        var message = written.AssertCommitted();
        var m = written.Changes.Single();
        var x = (await a.Site.CreateProject(admin, "after", "After", Cancel)).Changes[^1];
        (await a.Site.Expunge(admin, [page], "removed", Cancel)).AssertCommitted();
        var streamA = m.Coordinates.Stream;
        var link = new DirectLink(a.Site, DirectSite.SiteB);
        await b.Site.OpenPull(DirectSite.SiteA, link, Cancel);
        await b.Site.PullChanges(DirectSite.SiteA, link, streamA, x.Coordinates.Sequence, null, null, null, Cancel);
        AssertSetup((await b.Read(r => r.Find<MessageRow>(message.Id, default)))?.IsRedacted == true, "m to be held redacted at B");
        AssertSetup(await b.Read(r => r.Find<PurgedEntityRow>(page.Id, default)) is null, "B not to hold p's purge");

        b.Clock.Advance(TimeSpan.FromHours(24) - Tick);
        Assert.DoesNotContain((await b.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.RedactionWithoutExpunge);
        b.Clock.Advance(Tick + Tick);
        var alert = Assert.Single((await b.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.RedactionWithoutExpunge);
        Assert.Equal(m.Id, Assert.Single(alert.Changes).Id);
        Assert.Equal(new HashSet<EntityRef> { message, revision }, alert.Subjects.ToHashSet());

        b.Clock.Advance(PastTheAge);
        var pruned = (await b.Site.PruneChangeLog(Cancel)).Pruned;
        Assert.Contains(pruned, c => c.Coordinates.Stream == streamA && c.Coordinates.Sequence < m.Coordinates.Sequence);
        Assert.DoesNotContain(pruned, c => c.Id == m.Id || c.Id == x.Id);
        Assert.NotNull(await b.Read(r => r.ChangeById(m.Id, default)));
        Assert.NotNull(await b.Read(r => r.ChangeById(x.Id, default)));

        await b.PullFrom(a);
        Assert.DoesNotContain((await b.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.RedactionWithoutExpunge);
        Assert.Contains((await b.Site.PruneChangeLog(Cancel)).Pruned, c => c.Id == m.Id);
    }

    // D-10 and K-2 (pins that a message a seed carried redacted, with no change row, is measured from
    // the import; the review's F5): m drew on p; A expunges p, and B takes m redacted and not the
    // purge. A is then seeded again from B: its new instance holds m redacted, with no change row and
    // no expunge accounting for it. One tick short of the bound from the import nothing is reported;
    // one tick past, the redaction is, naming m and its sources.
    [Fact]
    public async Task A_redaction_a_seed_carried_is_reported_past_the_bound_from_the_import()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        await Settle(a, b);
        var conversation = (await a.Site.CreateConversation(admin, StoredKind.Documents, "Conversation", null, Cancel)).AssertCommitted();
        var message = (await a.Site.AddMessage(
            admin, new MessageRequest(conversation.Id, StoredRole.Assistant, "drew on p") { PromptSources = [new PromptSourceRecord(revision, page)] }, Cancel)).AssertCommitted();
        var x = (await a.Site.CreateProject(admin, "after", "After", Cancel)).Changes[^1];
        (await a.Site.Expunge(admin, [page], "removed", Cancel)).AssertCommitted();
        var link = new DirectLink(a.Site, DirectSite.SiteB);
        await b.Site.OpenPull(DirectSite.SiteA, link, Cancel);
        await b.Site.PullChanges(DirectSite.SiteA, link, x.Coordinates.Stream, x.Coordinates.Sequence, null, null, null, Cancel);
        AssertSetup((await b.Read(r => r.Find<MessageRow>(message.Id, default)))?.IsRedacted == true, "m to be held redacted at B");
        AssertSetup(await b.Read(r => r.Find<PurgedEntityRow>(page.Id, default)) is null, "B not to hold p's purge");

        await using var seeded = await a.NewInstance();
        await seeded.Site.LoadSeed((await b.Site.ExportSeed(Cancel)).Seed!, new DirectLink(b.Site, DirectSite.SiteA), Cancel);
        AssertSetup((await seeded.Site.CompleteRestore(Cancel)).Phase == RestorePhase.Open, "A's new instance to open from B's seed");
        var held = await seeded.Read(r => r.Find<MessageRow>(message.Id, default));
        AssertSetup(held?.IsRedacted == true, "the seeded instance to hold m redacted");
        AssertSetup(await seeded.Read(r => r.ChangeAt(held!.Origin, default)) is null, "the seeded instance to hold no change row of m");

        a.Clock.Advance(TimeSpan.FromHours(24) - Tick);
        Assert.DoesNotContain((await seeded.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.RedactionWithoutExpunge);
        a.Clock.Advance(Tick + Tick);
        var alert = Assert.Single((await seeded.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.RedactionWithoutExpunge);
        Assert.Equal(new HashSet<EntityRef> { message, revision }, alert.Subjects.ToHashSet());
        Assert.Empty(alert.Changes);
    }

    // K-1 (pins that the hold is reported only for a set waiting under step 9; the review's F2a): a
    // change of B's, acknowledged and past the minimum age at A, is put in A's buffer for each reason
    // in turn. Only a wait under step 9 of D-4 is reported as a hold on pruning; every other reason a
    // change waits has a report of its own.
    [Theory]
    [InlineData(BufferReason.AwaitingGeneration, true)]
    [InlineData(BufferReason.MissingDependencies, false)]
    [InlineData(BufferReason.UnknownOperation, false)]
    [InlineData(BufferReason.ClockSkew, false)]
    public async Task Only_a_set_waiting_under_step_9_is_reported_as_a_hold_on_pruning(BufferReason reason, bool reported)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await DeletedPageAcknowledgedAndAged(a, b, admin);
        var ofB = (await a.Read(r => r.Changes(default))).First(c => c.OriginSite == DirectSite.SiteB);
        await a.Store.Transactions.Run(new Rewrite(w => w.Put(BufferedAs(ofB, reason, a.Clock.GetUtcNow()), default)), Cancel);

        var holds = (await a.Site.ObserveReport(Cancel)).Alerts.Where(x => x.Kind == SiteAlertKind.PruningHeldByWaitingSet && x.Changes.Any(c => c.Id == ofB.Id));
        Assert.Equal(reported, holds.Any());
    }

    // D-10 (pins that a message a seed carried redacted, with no change row, joins the alert of the
    // purge that waits to account for it, and does not vanish from every alert; the review's F5d): as
    // above, A is seeded again from B, which holds m redacted and not p's expunge, and its new
    // instance runs a build that cannot apply a purge of a page. B then takes the expunge, and the
    // new instance takes it from B and buffers it as unknown. Past the bound from the import, the
    // alert of changes buffered as unknown names m, and no alert of its own is raised.
    [Fact]
    public async Task A_redaction_a_seed_carried_joins_the_alert_of_its_expunge_waiting_as_unknown()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        await Settle(a, b);
        var conversation = (await a.Site.CreateConversation(admin, StoredKind.Documents, "Conversation", null, Cancel)).AssertCommitted();
        var message = (await a.Site.AddMessage(
            admin, new MessageRequest(conversation.Id, StoredRole.Assistant, "drew on p") { PromptSources = [new PromptSourceRecord(revision, page)] }, Cancel)).AssertCommitted();
        var x = (await a.Site.CreateProject(admin, "after", "After", Cancel)).Changes[^1];
        (await a.Site.Expunge(admin, [page], "removed", Cancel)).AssertCommitted();
        var expunge = (await a.Read(r => r.Changes(default))).Single(c => c.Operation == OperationKind.Purge && c.EntityId == page.Id);
        var link = new DirectLink(a.Site, DirectSite.SiteB);
        await b.Site.OpenPull(DirectSite.SiteA, link, Cancel);
        await b.Site.PullChanges(DirectSite.SiteA, link, x.Coordinates.Stream, x.Coordinates.Sequence, null, null, null, Cancel);
        AssertSetup((await b.Read(r => r.Find<MessageRow>(message.Id, default)))?.IsRedacted == true, "m to be held redacted at B");

        await using var seeded = await a.NewInstance();
        seeded.Site.SetBuild(BuildProfile.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([new ChangeType(EntityKind.Page, OperationKind.Purge)]) });
        await seeded.Site.LoadSeed((await b.Site.ExportSeed(Cancel)).Seed!, new DirectLink(b.Site, DirectSite.SiteA), Cancel);
        AssertSetup((await seeded.Site.CompleteRestore(Cancel)).Phase == RestorePhase.Open, "A's new instance to open from B's seed");
        await b.PullFrom(a);
        await seeded.PullFrom(b);
        AssertSetup((await seeded.Read(r => r.Buffer(default))).Any(e => e.ChangeId == expunge.Id && e.Reason == BufferReason.UnknownOperation), "p's expunge to wait at the seeded instance as unknown");

        a.Clock.Advance(TimeSpan.FromHours(24) - Tick);
        var before = (await seeded.Site.ObserveReport(Cancel)).Alerts;
        Assert.DoesNotContain(before.Where(x => x.Kind == SiteAlertKind.BufferedUnknown).SelectMany(x => x.Subjects), s => s == message);

        a.Clock.Advance(Tick + Tick);
        var after = (await seeded.Site.ObserveReport(Cancel)).Alerts;
        var unknown = Assert.Single(after, x => x.Kind == SiteAlertKind.BufferedUnknown);
        Assert.Contains(message, unknown.Subjects);
        Assert.Contains(unknown.Changes, c => c.Id == expunge.Id);
        Assert.DoesNotContain(after, x => x.Kind == SiteAlertKind.RedactionWithoutExpunge);
    }

    // K-2 (pins the readings a seed's receipts take at the import, on both clocks; the review's F6
    // and mutant R04): p deleted and an audit event written at A; ten days on, B is seeded again from
    // A. Its new instance's receipts of p's delete record and of the event read the import on its wall
    // clock, not the record's own times, and one reading of its running-time counter.
    [Fact]
    public async Task A_seed_counts_its_delete_records_and_audit_events_as_stored_at_the_import()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, _) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        (await a.Site.Delete(admin, page, Cancel)).AssertCommitted();
        var audit = (await a.Site.WriteAuditEvent(admin, AuditClass.Activity, "viewed", null, Cancel)).AssertCommitted();
        Advance(TimeSpan.FromDays(10), a, b);

        await using var seeded = await b.NewInstance();
        var import = b.Clock.GetUtcNow();
        await seeded.Site.LoadSeed((await a.Site.ExportSeed(Cancel)).Seed!, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        var delete = Assert.Single((await seeded.Read(r => r.Find<PageRow>(page.Id, default)))!.Deletes);
        var ofDelete = await seeded.Read(r => r.Receipt(ReceiptKind.DeleteRecord, ReceiptKeys.Delete(page, delete.Origin), default));
        var ofAudit = await seeded.Read(r => r.Receipt(ReceiptKind.AuditEvent, ReceiptKeys.Audit(audit.Id), default));

        Assert.Equal(import, ofDelete?.StoredAt);
        Assert.Equal(import, ofAudit?.StoredAt);
        Assert.True(delete.CreatedAt < import - TimeSpan.FromDays(9), "Setup: the delete record's own time is ten days before the import.");
        Assert.Equal(ofDelete?.StoredRunTime, ofAudit?.StoredRunTime);
    }

    // K-1 and restore step 3 (pins that a responder never serves across what it pruned): A prunes
    // the start of its stream; a batch asked for from below where it now serves the stream is
    // answered with nothing, and one from where it serves it with the rows there on.
    [Fact]
    public async Task A_responder_serves_nothing_across_the_prefix_of_a_stream_it_pruned()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "early", "Early", Cancel)).AssertCommitted();
        await Settle(a, b);
        Advance(PastTheAge, a, b);
        await Settle(a, b);
        var pruned = (await a.Site.PruneChangeLog(Cancel)).Pruned;
        var later = (await a.Site.CreateProject(admin, "late", "Late", Cancel)).Changes[^1];
        var stream = later.Coordinates.Stream;
        var lowest = (await a.Read(r => r.LowestChanges(default)))[stream];
        AssertSetup(pruned.Any(c => c.Coordinates.Stream == stream) && lowest.Value > 1, "A to have pruned the start of its stream");

        var fromBelow = await Ask(a, new ChangesRequest(a.Clock.GetUtcNow(), stream, Sequence.Zero, later.Coordinates.Sequence, 100));
        Assert.Empty(fromBelow.Changes);
        var fromLowest = await Ask(a, new ChangesRequest(a.Clock.GetUtcNow(), stream, new Sequence(lowest.Value - 1), later.Coordinates.Sequence, 100));
        Assert.Equal(lowest, fromLowest.Changes[0].Coordinates.Sequence);
        Assert.Equal(later.Id, fromLowest.Changes[^1].Id);
    }

    // K-4's dashboard figure (decision 47; the fuzzer's 32): the age of the oldest change row the peer
    // has not acknowledged by K-1's rule, wherever it lies in its stream. B has acknowledged A's
    // stream to its head. A row of A's stream held beyond the head, past a gap, as only a forgery
    // leaves one, is a row B has not acknowledged: an hour on, B holds back a row an hour old.
    [Fact]
    public async Task The_dashboard_counts_an_unacknowledged_row_beyond_a_gap_in_its_stream()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        await Settle(a, b);
        AssertSetup(!(await a.Site.ObserveReport(Cancel)).OldestHeldBackByPeer.ContainsKey(DirectSite.SiteB), "B to hold back nothing of A's once settled");

        var head = (await a.Read(r => r.Changes(default))).Where(c => c.OriginSite == DirectSite.SiteA).MaxBy(c => c.Sequence)!;
        var beyond = head with
        {
            Id = new ChangeId(Guid.Parse("0190a000-0000-7000-8000-0000000000f2")),
            Sequence = new Sequence(head.Sequence.Value + 5),
            StoredAt = a.Clock.GetUtcNow(),
        };
        await a.Store.Transactions.Run(new Rewrite(w => { w.AddChange(beyond); return Task.CompletedTask; }), Cancel);
        a.Clock.Advance(TimeSpan.FromHours(1));

        var held = (await a.Site.ObserveReport(Cancel)).OldestHeldBackByPeer;
        Assert.True(held.TryGetValue(DirectSite.SiteB, out var age) && age == TimeSpan.FromHours(1), $"K-4: B holds back a row an hour old, but the figure is {age}.");
    }

    // ---- helpers -------------------------------------------------------------------------------

    private static async Task<ChangesAnswer> Ask(DirectSite responder, ChangesRequest request) =>
        Assert.IsType<ChangesAnswer>(ReplicationMessage.FromBytes(await responder.Site.Respond(DirectSite.SiteB, request.ToBytes(), Cancel)));

    /// <summary>A page at A, deleted, acknowledged by B, 91 days old on both clocks at both sites, the last pull fresh.</summary>
    private static async Task<EntityRef> DeletedPageAcknowledgedAndAged(DirectSite a, DirectSite b, EntityRef admin)
    {
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, _) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        (await a.Site.Delete(admin, page, Cancel)).AssertCommitted();
        await Settle(a, b);
        Advance(PastTheAge, a, b);
        await Settle(a, b);
        return page;
    }

    /// <summary>Exchanges until each side has received and acknowledged what the other holds.</summary>
    private static async Task Settle(DirectSite a, DirectSite b)
    {
        for (var round = 0; round < 3; round++)
        {
            await a.PullFrom(b);
            await b.PullFrom(a);
        }
    }

    private static void Advance(TimeSpan duration, params DirectSite[] sites)
    {
        foreach (var site in sites)
        {
            site.Clock.Advance(duration);
        }
    }

    private static BufferedChangeRow BufferedAs(ChangeRow change, BufferReason reason, DateTimeOffset now) => new()
    {
        ChangeId = change.Id,
        OriginSite = change.OriginSite,
        OriginIncarnation = change.OriginIncarnation,
        Sequence = change.Sequence,
        Reason = reason,
        MissingDependencies = ValueSet<EntityRef>.Empty,
        ReceivedAt = now,
        BufferedRunTime = RunningTime.Zero,
    };

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    /// <summary>A peer that answers every call with one refusal, or not at all.</summary>
    private sealed class Answering(TestClock clock, RefusalReason? refusal) : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            Task.FromResult(refusal is { } reason ? new RefusedAnswer(clock.GetUtcNow(), reason).ToBytes() : null);
    }

    /// <summary>A write of the test's own, committed under the exclusion.</summary>
    private sealed class Rewrite(Func<ISiteWriter, Task> write) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            await write(writer);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }
}
