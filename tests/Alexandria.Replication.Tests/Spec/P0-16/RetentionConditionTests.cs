using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_16;

// Rule X-3 (when retention purges: whole pages, documents and projects only; deleted and not
// delete-conflicted, and for a project no unseen content; every peer's acknowledgement of the
// latest delete record; the minimum age since that record; every registered peer current, that is
// enabled, pulled from within the freshness window, its reported heads covered and nothing of it
// buffered; and the same rule version reported by every peer), with X-1 (purged is final; the purge
// set is never pruned) and P-9 (retention issues no purge while rule versions differ; an expunge
// stays available).
// Cases: C-104 (X-3, X-1), C-075 (P-9, X-3).
// Rule tests of X-3 beyond the cases, each with one condition alone missing and the purge issued
// once it is restored, on C-104: the purge itself (jobs principal, reason, audit, peer); a
// delete-conflicted page and the age taken from the latest delete record; a project with unseen
// content; the peer's acknowledgement, of the latest delete record and not an earlier one; the
// freshness window; heads not covered by the last pull,
// and the ruled reading that a newer change the site has not pulled does not matter; a forged
// change of the peer left in the buffer; a disabled peer; what retention purges and what it does
// not (a deleted attachment); a site with no peer. And, on C-104 naming X-1 and X-3, the test asked
// of the group: the expunged mark stays when a retention purge and an expunge of one entity meet,
// and the purge set is not pruned when the change log is.
//
// Unless a test says otherwise, 91 days are elapsed on every clock (past the 90-day minimum age of
// K-2 on both clocks) and the world settles before a retention run, so that the peer has
// acknowledged the delete and A's last pull from it is fresh and covered its heads.
public sealed class RetentionConditionTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);
    private static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000016a1")));
    private const string Reason = "removed at once";

    // ---- C-104 -----------------------------------------------------------------------------------

    // B has acknowledged A's delete of p. During a partition B restores p and edits it, and the
    // minimum age passes. A's last pull from B is 91 days old, so B is not current and A purges
    // nothing. After the heal A receives the restore: p is live, and still nothing is purged.
    [CaseFact("C-104", "X-3", "X-1")]
    public async Task C104_a_site_whose_peer_restored_the_entity_during_a_partition_issues_no_purge_until_it_is_current_and_then_purges_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        AssertSetup(AcknowledgedBy(await w.Replication(w.A), siteB, delete), "B to have acknowledged the delete");

        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Restore(w.B, w.Admin, page));
        var edit = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "kept" })).Last();
        await w.Elapse(PastTheAge);

        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "at A while it cannot reach B");
        Assert.False((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "X-3: A's last pull from B is 91 days old, so B is not current.");

        await w.Heal(w.A, w.B);
        await w.Settle();
        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "at A once it is current and has received B's restore");
        AssertNoPurge(await w.RunJob(w.B, SiteJob.Retention), "at B, which restored the page");

        foreach (var site in new[] { w.A, w.B })
        {
            var state = await w.State(site);
            Assert.False(state.Registers.PurgeSet.ContainsKey(page.Id), $"X-1: nothing was purged at {site}.");
            Assert.False(state.Projections.Content[page.Id].IsDeleted, $"P-5: the restore at B leaves p live at {site}.");
            Assert.Equal(new Register<string>("kept", edit.Hlc), state.Registers.Pages[page.Id].Title);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // A deletes p, B acknowledges it, A is backed up, and the backup is restored isolated. The
    // restored instance takes part in no exchange, so B is not current there and nothing is purged
    // by retention, however old the delete. Once replication is enabled and it is current again,
    // the 91-day-old delete is purged.
    [CaseFact("C-104", "X-3", "X-1")]
    public async Task C104_a_site_restored_and_opened_isolated_purges_nothing_by_retention_until_it_is_current_again()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup));
        AssertSetup(restored.Step == RestoreStep.OpenIsolated, "the restore to open isolated");
        var a2 = restored.Instance;
        await w.Elapse(PastTheAge);

        AssertNoPurge(await w.RunJob(a2, SiteJob.Retention), "at the restored instance while it is isolated");
        Assert.False((await w.Replication(a2)).PeerOf(siteB)?.IsCurrent ?? false, "X-3: an instance opened isolated has no fresh pull from its peer.");
        Assert.False((await w.Registers(a2)).PurgeSet.ContainsKey(page.Id));

        var enabled = await w.Act(new EnableReplication(a2));
        AssertSetup(enabled.Step == RestoreStep.Open, "replication to be enabled and the instance to open");
        await w.Settle();
        AssertPurges(await w.RunJob(a2, SiteJob.Retention), "once the restored instance is current again", page);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-104: rule tests of X-3 ----------------------------------------------------------------

    // The purge X-3 allows: issued once, by the jobs principal, with reason Retention and its
    // administrative audit event; applied at the peer to the same purge row; issued by neither site
    // again.
    [CaseFact("C-104", "X-3", "X-1")]
    public async Task C104_retention_purges_a_deleted_acknowledged_aged_page_with_a_current_peer_once_as_the_jobs_principal()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await AgeAndSettle(w);
        var siteA = (await w.Replication(w.A)).Site;

        AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "at A", page);
        var purge = (await w.Log(w.A)).Changes.Single(c => c.Envelope.Operation == OperationKind.Purge && c.Envelope.EntityId == page.Id).Ref;
        var record = (await w.Registers(w.A)).PurgeSet[page.Id];
        Assert.Equal(new PurgeRecord(page, PurgeReason.Retention, purge.Hlc, w.Jobs.Id, purge.Coordinates), record);
        Assert.Contains((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.RetentionPurge && e.Site == siteA && e.Class == AuditClass.Administrative);
        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "at A a second time: the page is purged already");

        await w.Settle();
        (await w.Disposition(w.B, purge)).AssertDisposition(ChangeDisposition.Applied, "A's retention purge at B");
        Assert.Equal(record, (await w.Registers(w.B)).PurgeSet[page.Id]);
        AssertNoPurge(await w.RunJob(w.B, SiteJob.Retention), "at B, which holds A's purge");
        await w.AssertFreshOk(w.A, w.B);
    }

    // A deletes p while B adds a revision A has not seen: p is delete-conflicted at both, and 91
    // days later nothing is purged. A deletes p again, observing B's revision: p is deleted. The
    // age is taken from that latest record: 89 days after it (180 days after the first) nothing is
    // purged; 91 days after it p is.
    [CaseFact("C-104", "X-3")]
    public async Task C104_retention_does_not_purge_a_delete_conflicted_page_and_takes_the_age_from_the_latest_delete_record()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "unseen by the delete"));
        await w.Heal(w.A, w.B);
        await w.Settle();
        AssertSetup((await w.Projections(w.A)).Content[page.Id].IsDeleteConflicted, "p to be delete-conflicted");

        await AgeAndSettle(w);
        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "of a delete-conflicted page at A");
        AssertNoPurge(await w.RunJob(w.B, SiteJob.Retention), "of a delete-conflicted page at B");

        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        AssertSetup((await w.Projections(w.A)).Content[page.Id].IsDeleted, "the second delete, which observed every head, to leave p deleted");

        await w.Elapse(TimeSpan.FromDays(89));
        await w.Settle();
        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "89 days after the latest delete record, though the first is 180 days old");

        await w.Elapse(TimeSpan.FromDays(2));
        await w.Settle();
        AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "91 days after the latest delete record", page);
        await w.AssertFreshOk(w.A, w.B);
    }

    // A deletes project P while B, which has not seen the delete, creates a page in it: P has unseen
    // content at both, and 91 days later nothing is purged. A's confirming delete clears the flag;
    // 91 days after it retention purges P's pages, then P (X-4), and 89 days after it nothing.
    [CaseFact("C-104", "X-3")]
    public async Task C104_retention_does_not_purge_a_project_with_unseen_content_and_purges_it_with_its_pages_after_a_confirming_delete()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (project, p1, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        var p2 = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Unseen", "Text"))).Value.Page;
        await w.Heal(w.A, w.B);
        await w.Settle();
        AssertSetup((await w.Projections(w.A)).Projects[project.Id].HasUnseenContent, "P to have unseen content");

        await AgeAndSettle(w);
        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "of a project with unseen content at A");
        AssertNoPurge(await w.RunJob(w.B, SiteJob.Retention), "of a project with unseen content at B");

        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        await w.Settle();
        AssertSetup(!(await w.Projections(w.A)).Projects[project.Id].HasUnseenContent, "the confirming delete to clear the flag");

        await w.Elapse(TimeSpan.FromDays(89));
        await w.Settle();
        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "89 days after the confirming delete");

        await w.Elapse(TimeSpan.FromDays(2));
        await w.Settle();
        var issued = (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued;
        Assert.Equal(3, issued.Count);
        Assert.Equal(project, issued[^1]);
        Assert.Equal(new HashSet<EntityRef> { p1, p2 }, issued.Take(2).ToHashSet());
        await w.AssertFreshOk(w.A, w.B);
    }

    // A deletes p; 91 days pass; A pulls from B, so B is current at A, but B has not pulled the
    // delete. Nothing is purged until B has applied the delete and reported its watermark, which a
    // request carries: B's pull applies it, and B's next exchange reports it. A's last pull from B
    // is still fresh and still covers B's heads.
    [CaseFact("C-104", "X-3")]
    public async Task C104_retention_waits_for_the_peers_acknowledgement_of_the_delete_record()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Elapse(PastTheAge);
        await w.Pull(w.A, w.B);
        var atA = await w.Replication(w.A);
        AssertSetup(atA.PeerOf(siteB)!.IsCurrent, "B to be current at A");
        AssertSetup(!AcknowledgedBy(atA, siteB, delete), "B not to have acknowledged the delete");

        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "before B has acknowledged the delete");

        await w.Pull(w.B, w.A);
        await w.Handshake(w.B, w.A);
        AssertSetup(AcknowledgedBy(await w.Replication(w.A), siteB, delete), "B's next exchange to report the delete as applied");
        AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "once B has acknowledged the delete", page);
        await w.AssertFreshOk(w.A, w.B);
    }

    // A deletes p and B acknowledges that record. A then restores p and deletes it again; B has not
    // pulled the second delete. 91 days later A's pull from B is fresh and covers B's heads, and both
    // records are past the age, but the latest delete record is not acknowledged: nothing is purged
    // until B has applied it and reported its watermark.
    [CaseFact("C-104", "X-3")]
    public async Task C104_retention_waits_for_the_acknowledgement_of_the_latest_delete_record_not_of_an_earlier_one()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var first = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Settle();
        AssertSetup(AcknowledgedBy(await w.Replication(w.A), siteB, first), "B to have acknowledged the first delete record");

        await w.ActAssertCommitted(new Restore(w.A, w.Admin, page));
        var latest = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Elapse(PastTheAge);
        await w.Pull(w.A, w.B);
        var atA = await w.Replication(w.A);
        AssertSetup(atA.PeerOf(siteB)!.IsCurrent, "B to be current at A");
        AssertSetup(!AcknowledgedBy(atA, siteB, latest), "B not to have acknowledged the latest delete record");
        AssertSetup((await w.Projections(w.A)).Content[page.Id].IsDeleted, "p to be deleted at A by the latest record");

        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "while only an earlier delete record is acknowledged");

        await w.Pull(w.B, w.A);
        await w.Handshake(w.B, w.A);
        AssertSetup(AcknowledgedBy(await w.Replication(w.A), siteB, latest), "B's next exchange to report the latest delete record as applied");
        AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "once B has acknowledged the latest delete record", page);
        await w.AssertFreshOk(w.A, w.B);
    }

    // The freshness window is five minutes. Four minutes after A's last pull from B, B is current
    // and p is purged; six minutes after it, nothing is, until A pulls again.
    [CaseTheory("C-104", "X-3")]
    [InlineData(4, true)]
    [InlineData(6, false)]
    public async Task C104_retention_purges_only_while_the_last_pull_from_every_registered_peer_is_within_the_freshness_window(int minutesSincePull, bool fresh)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await AgeAndSettle(w);
        var siteB = (await w.Replication(w.B)).Site;

        await w.Elapse(TimeSpan.FromMinutes(minutesSincePull));
        Assert.Equal(fresh, (await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent);
        var report = await w.RunJob(w.A, SiteJob.Retention);
        if (fresh)
        {
            AssertPurges(report, $"{minutesSincePull} minutes after the last pull from B", page);
        }
        else
        {
            AssertNoPurge(report, $"{minutesSincePull} minutes after the last pull from B, outside the freshness window");
            await w.Pull(w.A, w.B);
            AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "right after a new pull from B", page);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // After the settle B writes b1 and b2. With "partial pull", A pulls one change of B's stream:
    // that pull is the last completed one, B reported b2 as its head and A has applied only b1, so B
    // is not current and nothing is purged until A pulls the rest. Without it, A has not pulled since
    // the settle, whose pull was fresh and covered the heads B reported then: B is current though A
    // lacks its newest changes, and p is purged (the ruling on X-3 upheld in the second wave).
    [CaseTheory("C-104", "X-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C104_retention_purges_only_when_the_last_pull_covered_the_heads_the_peer_reported_in_it(bool partialPull)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await AgeAndSettle(w);
        var siteB = (await w.Replication(w.B)).Site;
        var streamB = await w.CurrentStream(w.B);

        var b1 = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "b1", "B1"))).Last();
        var b2 = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "b2", "B2"))).Last();
        if (!partialPull)
        {
            Assert.True((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "X-3: the last pull from B was fresh and covered the heads B reported in it.");
            AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "though A has not pulled B's newest changes", page);
            await w.AssertFreshOk(w.A, w.B);
            return;
        }

        var batch = await w.PullBatch(w.A, w.B, streamB, 1);
        batch.AssertExchange(ExchangeResult.Completed).Got(b1).AssertDisposition(ChangeDisposition.Applied, "B's first change at A");
        var atA = await w.Replication(w.A);
        AssertSetup(atA.PeerOf(siteB)!.ReportedHeads[streamB] >= b2.Coordinates.Sequence, "B to have reported b2 as its head");
        AssertSetup(atA.CursorOf(streamB)!.Applied < b2.Coordinates.Sequence, "A not to have applied b2");
        Assert.False(atA.PeerOf(siteB)!.IsCurrent, "X-3: A's watermark does not cover the head B reported in the last pull.");
        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "while the last pull from B left its reported head uncovered");

        await w.Pull(w.A, w.B);
        AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "once A's watermark covers the head B reported", page);
        await w.AssertFreshOk(w.A, w.B);
    }

    // A change of B's stream that A holds in its buffer, waiting for an entity that never arrives:
    // a forgery, beyond B's head, so A's applied watermark still covers the heads B reported. B is
    // not current while it is buffered, and nothing is purged; the same world without it purges.
    [CaseTheory("C-104", "X-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C104_retention_purges_nothing_while_a_change_from_the_peer_is_buffered(bool buffered)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var fromB = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "other", "Other"))).Last();
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await AgeAndSettle(w);
        var siteB = (await w.Replication(w.B)).Site;
        var streamB = await w.CurrentStream(w.B);

        if (buffered)
        {
            var forged = Assert.Single((await w.DeliverForged(w.A, fromB, new Forgery.ExtraDependency(NeverArrives))).Delivered);
            forged.AssertBuffered(BufferReason.MissingDependencies, "setup: a change of B's stream that waits for an absent page");
            var atA = await w.Replication(w.A);
            AssertSetup(atA.CursorOf(streamB)!.Applied >= atA.PeerOf(siteB)!.ReportedHeads[streamB], "A's watermark still to cover B's reported head");
            Assert.False(atA.PeerOf(siteB)!.IsCurrent, "X-3: something from B is buffered at A.");
            AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "while a change from B is buffered at A");
            return;
        }

        AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "with nothing from B buffered", page);
        await w.AssertFreshOk(w.A, w.B);
    }

    // A registered peer that is disabled still holds retention (K-4), and is not current (X-3):
    // nothing is purged while B is disabled at A, and p is purged once it is enabled again, A's last
    // pull from it being still fresh.
    [CaseFact("C-104", "X-3")]
    public async Task C104_retention_purges_nothing_while_replication_with_a_registered_peer_is_disabled()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await AgeAndSettle(w);
        var siteB = (await w.Replication(w.B)).Site;

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Disable));
        Assert.False((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "X-3: replication with B is not enabled.");
        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "while B is disabled at A");

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Enable));
        AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "once B is enabled again", page);
        await w.AssertFreshOk(w.A, w.B);
    }

    // Retention purges whole pages, documents and projects, and nothing else: a deleted document is
    // purged as a page is; a deleted attachment of a live page is not purged by retention, and keeps
    // its row, deleted (X-3, ruling Q10).
    [CaseTheory("C-104", "X-3")]
    [InlineData("page")]
    [InlineData("document")]
    [InlineData("attachment")]
    public async Task C104_retention_purges_deleted_pages_and_documents_and_never_a_deleted_attachment(string kind)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var target = kind switch
        {
            "page" => page,
            "document" => (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "bytes"))).Value.Document,
            _ => (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "bytes"))).Value,
        };
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, target));
        await AgeAndSettle(w);

        if (kind == "attachment")
        {
            AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "of a deleted attachment at A");
            AssertNoPurge(await w.RunJob(w.B, SiteJob.Retention), "of a deleted attachment at B");
            foreach (var site in new[] { w.A, w.B })
            {
                var state = await w.State(site);
                Assert.True(state.Registers.Attachments.ContainsKey(target.Id), $"K-3: the deleted attachment keeps its row at {site}.");
                Assert.True(state.Projections.AttachmentIsDeleted[target.Id], $"P-7: the attachment is deleted at {site}.");
                Assert.Empty(state.Registers.PurgeSet);
            }
        }
        else
        {
            AssertPurges(await w.RunJob(w.A, SiteJob.Retention), $"of a deleted {kind}", target);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // In a world built without registrations, A never registered B: A is a site with no peer, and
    // only the age conditions apply (K-4). A purges p 91 days after deleting it, though B never
    // received anything of it, and not 89 days after.
    [CaseFact("C-104", "X-3")]
    public async Task C104_a_site_with_no_registered_peer_purges_by_retention_on_the_age_alone()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        Assert.Empty((await w.Replication(w.A)).Peers);
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));

        await w.Elapse(TimeSpan.FromDays(89));
        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "89 days after the delete");

        await w.Elapse(TimeSpan.FromDays(2));
        AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "91 days after the delete, at a site with no peer", page);
        Assert.False((await w.Registers(w.B)).Pages.ContainsKey(page.Id), "Setup: B never received the page.");
    }

    // ---- C-104: the expunged mark and the purge set (X-1) ----------------------------------------

    // A's retention purge of p and B's expunge of p are issued without an exchange between them, the
    // retention purge a second earlier. After the settle both sites hold one purge row: the
    // retention purge's HLC, reason, actor and coordinates, and Expunged with B's expunge. 91 days
    // later both sites prune their change logs, the purges among the rows pruned: the purge set is
    // unchanged at both, the mark still set, and a seed taken afterwards carries the same row.
    [CaseFact("C-104", "X-1", "X-3")]
    public async Task C104_the_expunged_mark_stays_when_a_retention_purge_meets_an_expunge_and_the_purge_set_outlives_the_pruning_of_the_change_log()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await AgeAndSettle(w);

        AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "at A", page);
        var retention = (await w.Log(w.A)).Changes.Single(c => c.Envelope.Operation == OperationKind.Purge && c.Envelope.EntityId == page.Id).Ref;
        await w.Elapse(TimeSpan.FromSeconds(1));
        var expunge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        AssertSetup(retention.Hlc < expunge.Hlc, "the retention purge to have the lower HLC");
        await w.Settle();

        var expected = new PurgeRecord(
            page, PurgeReason.Retention, retention.Hlc, w.Jobs.Id, retention.Coordinates,
            expunge: new ExpungeDetails(Reason, w.Admin.Id, expunge.Hlc));
        (await w.Disposition(w.A, expunge)).AssertDisposition(ChangeDisposition.Merged, "B's expunge at A");
        (await w.Disposition(w.B, retention)).AssertDisposition(ChangeDisposition.Merged, "A's retention purge at B");
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(expected, (await w.Registers(site)).PurgeSet[page.Id]);
        }

        await AgeAndSettle(w);
        var beforeA = await w.State(w.A);
        var beforeB = await w.State(w.B);
        var prunedA = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        var prunedB = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.Contains(prunedA, c => c.Id == retention.Id);
        Assert.Contains(prunedB, c => c.Id == expunge.Id);

        Assert.Equal(beforeA, await w.State(w.A));
        Assert.Equal(beforeB, await w.State(w.B));
        foreach (var site in new[] { w.A, w.B })
        {
            var record = (await w.Registers(site)).PurgeSet[page.Id];
            Assert.Equal(expected, record);
            Assert.True(record.Expunged, $"X-1: the expunged mark stays set at {site}.");
        }

        var seed = await w.ExportSeed(w.A);
        Assert.Equal(expected, (await w.SeedContents(seed)).Registers.PurgeSet[page.Id]);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-075 -----------------------------------------------------------------------------------

    // p is deleted, acknowledged and aged. B upgrades to rule version 2 (minimum 1) and the sites
    // exchange both ways, so each knows the other's version. While they differ both dashboards say
    // projections may differ and retention issues no purge at either site; an expunge, which names
    // its entities and reads no projection, stays available and replicates. Once A runs version 2
    // too and the sites exchange again, the version was the only condition missing: A purges p.
    // Machinery only: no second rule version exists, so no entity is computed deleted at one site
    // and delete-conflicted at the other (the bullets above the case table).
    [CaseFact("C-075", "P-9", "X-3")]
    public async Task C075_retention_issues_no_purge_at_either_site_while_their_rule_versions_differ_and_an_expunge_stays_available()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Other", "Text"))).Value.Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await AgeAndSettle(w);
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;

        await w.SetBuild(w.B, Builds.Rules(2, 1));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.ReportedRules?.Current == new RuleVersion(2), "A to know B runs version 2");
        AssertSetup((await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules?.Current == RuleVersion.One, "B to know A runs version 1");
        Assert.True((await w.Report(w.A)).ProjectionsMayDiffer, "P-9: A's dashboard says projections may differ.");
        Assert.True((await w.Report(w.B)).ProjectionsMayDiffer, "P-9: B's dashboard says projections may differ.");

        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "at A while the rule versions differ");
        AssertNoPurge(await w.RunJob(w.B, SiteJob.Retention), "at B while the rule versions differ");

        var expunge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(other), Reason))).Changes[0];
        (await w.Pull(w.A, w.B)).Got(expunge).AssertDisposition(ChangeDisposition.Applied, "B's expunge at A, while the rule versions differ");
        await w.Pull(w.B, w.A);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Registers(site)).PurgeSet[other.Id].Expunged, $"P-9: the expunge is applied at {site} while the rule versions differ.");
        }

        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "at A after the expunge, the versions still differing");

        await w.SetBuild(w.A, Builds.Rules(2, 1));
        await w.Pull(w.A, w.B);
        await w.Pull(w.B, w.A);
        Assert.False((await w.Report(w.A)).ProjectionsMayDiffer, "P-9: both sites run version 2.");
        AssertPurges(await w.RunJob(w.A, SiteJob.Retention), "once every peer reports the rule version A runs", page);
        await w.AssertFreshOk(w.A, w.B);
    }

    // B raises its minimum compatible version to 2 while A runs 1: each side's pull is refused. B
    // has A's version from the answer to its own refused pull, so its dashboard reports the peer
    // below its minimum from then on; A, whose minimum B's version meets, reports nothing of the
    // kind. B's last completed pull reported
    // version 1 while B now runs 2, so B issues no purge either.
    [CaseFact("C-075", "P-9", "X-3")]
    public async Task C075_a_peer_below_the_minimum_compatible_version_is_refused_and_retention_issues_no_purge()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await AgeAndSettle(w);

        await w.SetBuild(w.B, Builds.Rules(2, 2));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PeerBelowMinimumRuleVersion);

        AssertNoPurge(await w.RunJob(w.B, SiteJob.Retention), "at B, whose peer runs a version below B's own");
        Assert.False((await w.Registers(w.B)).PurgeSet.ContainsKey(page.Id));
    }

    // ---- helpers ---------------------------------------------------------------------------------

    private static async Task AgeAndSettle(SpecWorld w)
    {
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
    }

    private static bool AcknowledgedBy(ReplicationState at, SiteId peer, ChangeRef change) =>
        at.PeerOf(peer) is { } view
        && view.AcknowledgedWatermarks.TryGetValue(change.Coordinates.Stream, out var acknowledged)
        && acknowledged >= change.Coordinates.Sequence;

    private static void AssertNoPurge(JobReport report, string when)
    {
        if (report.PurgesIssued.Count != 0)
        {
            Assert.Fail($"Expected retention to issue no purge {when} (X-3), but it issued {string.Join(", ", report.PurgesIssued)}.");
        }
    }

    private static void AssertPurges(JobReport report, string when, params EntityRef[] expected)
    {
        if (!report.PurgesIssued.SequenceEqual(expected))
        {
            Assert.Fail($"Expected retention to purge {string.Join(", ", expected)} {when} (X-3), but it issued [{string.Join(", ", report.PurgesIssued)}].");
        }
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
