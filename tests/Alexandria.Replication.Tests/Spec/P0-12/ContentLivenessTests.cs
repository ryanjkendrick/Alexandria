using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_12;

// Rule P-5 (liveness of a page or document: D is the delete records with DeletedHlc above
// RestoreHlc; a record covers the heads it observed and their ancestors; IsDeleted when every
// effective head is covered by a record of D, IsDeleteConflicted when D is non-empty and the
// entity is not deleted; only Restore writes RestoreHlc: the explicit restore, the banner's keep
// action and an editor save on an entity the user sees deleted or conflicted; a replicated
// revision and an API save never write it; metadata never affects liveness).
// - C-026 (P-5): a delete concurrent with an unseen revision, for a page and a document, with the
//   delete earlier and later than the edit, and in both delivery orders at a restored observer.
// - C-027 (P-5, R-4): two concurrent deletes observing different heads, each site receiving the
//   other's head before its delete. The first wave's R-4 tests on C-027 are in
//   Spec/P0-9/GrowOnlySetTests.cs.
// - C-028 (P-5): a replicated revision after a delete raises the banner and does not clear it; the
//   keep action clears it; an API save on a deleted page or document makes it delete-conflicted.
// - C-029 (P-5): the worked example is in Spec/Support/Examples; a rule test here runs title,
//   requested-parent and document-title writes on either side of the delete.
// - Rule tests of P-5 at P0-12, on C-028: what an editor save writes on a live, a deleted and a
//   delete-conflicted page; a restore at one site against a delete at the other, in both HLC
//   orders. The ancestor clause of "covers" needs a purged head and is C-047's (P0-13).
public sealed class ContentLivenessTests
{
    // ---- C-026 ---------------------------------------------------------------------------------

    // r1 is written at A and the delete d at B, which sees heads {r0}; one second apart, in the
    // HLC order the variant names. The observer B#2, restored from before both, receives A's stream
    // (r1) and B's old stream (d) in the order the variant names.
    [CaseTheory("C-026", "P-5")]
    [InlineData("page", true, true)]
    [InlineData("page", true, false)]
    [InlineData("page", false, true)]
    [InlineData("page", false, false)]
    [InlineData("document", true, true)]
    [InlineData("document", true, false)]
    [InlineData("document", false, true)]
    [InlineData("document", false, false)]
    public async Task C026_a_delete_that_did_not_see_a_concurrent_revision_leaves_the_entity_delete_conflicted_in_both_hlc_and_delivery_orders(
        string kind, bool deleteLater, bool deleteArrivesFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (entity, r0) = await CreateEntityAssertCommitted(w, kind);
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);

        WriteOutcome<EntityRef> r1;
        ChangeRef d;
        if (deleteLater)
        {
            r1 = await w.ActAssertCommitted(Revise(w, w.A, entity, r0, "edit"));
            await w.Elapse(TimeSpan.FromSeconds(1));
            d = (await w.ActAssertCommitted(new Delete(w.B, w.Admin, entity))).Last();
            Assert.True(r1.Last().Hlc < d.Hlc, "Setup: the delete is later than the edit.");
        }
        else
        {
            d = (await w.ActAssertCommitted(new Delete(w.B, w.Admin, entity))).Last();
            await w.Elapse(TimeSpan.FromSeconds(1));
            r1 = await w.ActAssertCommitted(Revise(w, w.A, entity, r0, "edit"));
            Assert.True(d.Hlc < r1.Last().Hlc, "Setup: the delete is earlier than the edit.");
        }

        var record = new ContentDeleteRecord(d.Hlc, new ValueSet<EntityId>([r0.Id]), d.Coordinates, (await w.StoredChange(w.B, d))!.Envelope.CreatedAt);
        await w.Heal(w.A, w.B);
        await w.Settle();

        var conflicted = new ContentProjection(new ValueSet<EntityId>([r1.Value.Id]), r1.Value, false, false, true, false);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(conflicted, (await w.Projections(site)).Content[entity.Id]);
            var (deletes, restoreHlc) = Liveness(await w.Registers(site), entity);
            Assert.Equal(new ValueSet<ContentDeleteRecord>([record]), deletes);
            Assert.Null(restoreHlc);
        }

        await w.AssertConverged(w.A, w.B);

        var b2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        if (deleteArrivesFirst)
        {
            await w.PullInOrder(b2, w.A, d);
            Assert.Equal(
                new ContentProjection(new ValueSet<EntityId>([r0.Id]), r0, false, true, false, false),
                (await w.Projections(b2)).Content[entity.Id]);
            await w.AssertProjectionsMatchRecomputation(b2);
            await w.PullInOrder(b2, w.A, r1.Last());
        }
        else
        {
            await w.PullInOrder(b2, w.A, r1.Last());
            Assert.Equal(
                new ContentProjection(new ValueSet<EntityId>([r1.Value.Id]), r1.Value, false, false, false, false),
                (await w.Projections(b2)).Content[entity.Id]);
            await w.AssertProjectionsMatchRecomputation(b2);
            await w.PullInOrder(b2, w.A, d);
        }

        Assert.Equal(conflicted, (await w.Projections(b2)).Content[entity.Id]);
        await w.AssertProjectionsMatchRecomputation(b2);
        await w.CompleteAssertOpen(b2, w.A);
        await w.AssertFreshOk(w.A, b2);
    }

    // ---- C-027 ---------------------------------------------------------------------------------

    // r1 (A) then r2 (B), concurrent children of r0; then the deletes, A's seeing {r1} and B's
    // seeing {r2}, in the order the variant names. Each site first receives the other's revision
    // alone, which its own delete did not see (delete-conflicted), then the other's delete, whose
    // record covers it (deleted: every head is covered by some record).
    [CaseTheory("C-027", "P-5", "R-4")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C027_two_deletes_observing_different_heads_together_cover_both_heads_and_the_page_is_deleted_at_both(string laterDeleter)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);

        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, "from A"));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var r2 = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r0, "from B"));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var (earlierSite, laterSite) = laterDeleter == "A" ? (w.B, w.A) : (w.A, w.B);
        var earlier = (await w.ActAssertCommitted(new Delete(earlierSite, w.Admin, page))).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var later = (await w.ActAssertCommitted(new Delete(laterSite, w.Admin, page))).Last();
        var dA = laterDeleter == "A" ? later : earlier;
        var dB = laterDeleter == "A" ? earlier : later;
        await w.Heal(w.A, w.B);

        var heads = new ValueSet<EntityId>([r1.Value.Id, r2.Value.Id]);
        foreach (var (receiver, sender, revision, delete) in new[] { (w.A, w.B, r2, dB), (w.B, w.A, r1, dA) })
        {
            await w.PullThrough(receiver, sender, revision.Last());
            Assert.Equal(
                new ContentProjection(heads, r2.Value, true, false, true, false),
                (await w.Projections(receiver)).Content[page.Id]);
            await w.PullThrough(receiver, sender, delete);
            Assert.Equal(
                new ContentProjection(heads, r2.Value, true, true, false, false),
                (await w.Projections(receiver)).Content[page.Id]);
        }

        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var deletes = (await w.Registers(site)).Pages[page.Id].Deletes;
            Assert.Equal(2, deletes.Count);
            Assert.Contains(deletes, x => x.DeletedHlc == dA.Hlc && x.Origin == dA.Coordinates && x.DeletedHeads.Equals(new ValueSet<EntityId>([r1.Value.Id])));
            Assert.Contains(deletes, x => x.DeletedHlc == dB.Hlc && x.Origin == dB.Coordinates && x.DeletedHeads.Equals(new ValueSet<EntityId>([r2.Value.Id])));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-028 ---------------------------------------------------------------------------------

    // A deletes the page, which A sees with heads {r0}; B, which has not seen the delete, saves r1
    // through the editor on a live page and so writes no restore. One second apart, in the order the
    // variant names. The keep action is a Restore at the site the variant names.
    [CaseTheory("C-028", "P-5")]
    [InlineData(true, "A")]
    [InlineData(true, "B")]
    [InlineData(false, "A")]
    [InlineData(false, "B")]
    public async Task C028_a_replicated_revision_after_a_delete_raises_the_banner_without_clearing_the_delete_and_the_keep_action_clears_it(
        bool revisionLater, string keepAt)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);

        WriteOutcome<EntityRef> r1;
        ChangeRef delete;
        if (revisionLater)
        {
            delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
            await w.Elapse(TimeSpan.FromSeconds(1));
            r1 = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r0, "saved at B"));
        }
        else
        {
            r1 = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r0, "saved at B"));
            await w.Elapse(TimeSpan.FromSeconds(1));
            delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        }

        Assert.Single(r1.Changes);
        await w.Heal(w.A, w.B);
        await w.Settle();

        var banner = new ContentProjection(new ValueSet<EntityId>([r1.Value.Id]), r1.Value, false, false, true, false);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(banner, (await w.Projections(site)).Content[page.Id]);
            var registers = (await w.Registers(site)).Pages[page.Id];
            Assert.Null(registers.RestoreHlc);
            Assert.Equal(delete.Hlc, Assert.Single(registers.Deletes).DeletedHlc);
        }

        await w.AssertFreshOk(w.A, w.B);

        var keep = await w.ActAssertCommitted(new Restore(keepAt == "A" ? w.A : w.B, w.Admin, page));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(
                new ContentProjection(new ValueSet<EntityId>([r1.Value.Id]), r1.Value, false, false, false, false),
                (await w.Projections(site)).Content[page.Id]);
            var registers = (await w.Registers(site)).Pages[page.Id];
            Assert.Equal(keep.Hlc, registers.RestoreHlc);
            Assert.Equal(delete.Hlc, Assert.Single(registers.Deletes).DeletedHlc);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseTheory("C-028", "P-5")]
    [InlineData("page", "A")]
    [InlineData("page", "B")]
    [InlineData("document", "A")]
    [InlineData("document", "B")]
    public async Task C028_a_save_through_the_api_on_a_deleted_entity_writes_no_restore_and_leaves_it_delete_conflicted(string kind, string savingSite)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (entity, r0) = await CreateEntityAssertCommitted(w, kind);
        await w.Settle();
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, entity));
        await w.Settle();

        var save = await w.ActAssertCommitted(Revise(w, savingSite == "A" ? w.A : w.B, entity, r0, "through the API") with { ThroughEditor = false });
        Assert.Single(save.Changes);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(
                new ContentProjection(new ValueSet<EntityId>([save.Value.Id]), save.Value, false, false, true, false),
                (await w.Projections(site)).Content[entity.Id]);
            Assert.Null(Liveness(await w.Registers(site), entity).RestoreHlc);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- P-5 rule tests, on C-028 ------------------------------------------------------------

    // An editor save on a page the saving site sees deleted or delete-conflicted logs the revision
    // and a restore in one transaction, with one HLC, and leaves the page live; on a live page it
    // logs the revision alone and writes no restore.
    [CaseTheory("C-028", "P-5")]
    [InlineData("live")]
    [InlineData("deleted")]
    [InlineData("conflicted")]
    public async Task C028_an_editor_save_writes_the_restore_in_its_own_transaction_exactly_when_the_page_is_deleted_or_delete_conflicted(string state)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, parent) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        if (state == "deleted")
        {
            await w.ActAssertCommitted(new Delete(w.B, w.Admin, page));
            await w.Settle();
        }
        else if (state == "conflicted")
        {
            await w.Cut(w.A, w.B);
            await w.ActAssertCommitted(new Delete(w.B, w.Admin, page));
            parent = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, parent, "unseen by the delete"))).Value;
            await w.Heal(w.A, w.B);
            await w.Settle();
            Assert.True((await w.Projections(w.A)).Content[page.Id].IsDeleteConflicted, "Setup: the page is delete-conflicted at A.");
        }

        var save = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, parent, "saved in the editor"));
        var log = await w.Log(w.A);
        var types = save.Changes.Select(c => log.Changes.Single(s => s.Ref.Id == c.Id).Envelope.Type).ToList();
        if (state == "live")
        {
            Assert.Equal(new[] { new ChangeType(EntityKind.PageRevision, OperationKind.AddRevision) }, types);
        }
        else
        {
            Assert.Equal(
                new[] { new ChangeType(EntityKind.PageRevision, OperationKind.AddRevision), new ChangeType(EntityKind.Page, OperationKind.Restore) },
                types);
            Assert.All(save.Changes, c => Assert.Equal(save.Hlc!.Value, c.Hlc));
        }

        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(
                new ContentProjection(new ValueSet<EntityId>([save.Value.Id]), save.Value, false, false, false, false),
                (await w.Projections(site)).Content[page.Id]);
            Assert.Equal(state == "live" ? null : save.Hlc, (await w.Registers(site)).Pages[page.Id].RestoreHlc);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // A deletes the page and restores it; B, which has seen neither, deletes it. B's delete is
    // earlier than A's restore (the page is live: D is empty) or later (D holds B's record, which
    // covers the only head: deleted).
    [CaseTheory("C-028", "P-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C028_a_restore_at_one_site_against_a_delete_at_the_other_leaves_only_the_deletes_above_the_restore(bool deleteAfterRestore)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);

        ChangeRef? earlyDelete = null;
        if (!deleteAfterRestore)
        {
            earlyDelete = (await w.ActAssertCommitted(new Delete(w.B, w.Admin, page))).Last();
            await w.Elapse(TimeSpan.FromSeconds(1));
        }

        var dA = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var restore = (await w.ActAssertCommitted(new Restore(w.A, w.Admin, page))).Last();
        if (deleteAfterRestore)
        {
            await w.Elapse(TimeSpan.FromSeconds(1));
        }

        var dB = earlyDelete ?? (await w.ActAssertCommitted(new Delete(w.B, w.Admin, page))).Last();
        Assert.Equal(deleteAfterRestore, restore.Hlc < dB.Hlc);

        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = (await w.Registers(site)).Pages[page.Id];
            Assert.Equal(restore.Hlc, registers.RestoreHlc);
            Assert.Equal(new[] { dA.Hlc, dB.Hlc }.Order(), registers.Deletes.Select(x => x.DeletedHlc).Order());
            var content = (await w.Projections(site)).Content[page.Id];
            Assert.Equal(deleteAfterRestore, content.IsDeleted);
            Assert.False(content.IsDeleteConflicted, $"P-5: at {site} D is empty or covers every head, so the page is not delete-conflicted.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- P-5 rule test, on C-029 -------------------------------------------------------------

    [CaseTheory("C-029", "P-5")]
    [InlineData("page title", true)]
    [InlineData("page title", false)]
    [InlineData("page parent", true)]
    [InlineData("page parent", false)]
    [InlineData("document title", true)]
    [InlineData("document title", false)]
    public async Task C029_a_metadata_write_on_either_side_of_a_concurrent_delete_leaves_the_entity_deleted(string write, bool metadataLater)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var sibling = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Sibling", "Text"))).Value.Page;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "v0"))).Value.Document;
        await w.Settle();
        var target = write == "document title" ? document : page;
        await w.Cut(w.A, w.B);

        SiteWrite<Done> metadata = write switch
        {
            "page title" => new UpdatePage(w.B, w.Admin, page) { Title = "Renamed" },
            "page parent" => new UpdatePage(w.B, w.Admin, page) { RequestedParent = sibling },
            _ => new UpdateDocument(w.B, w.Admin, document) { Title = "Renamed" },
        };
        WriteOutcome<Done> written;
        if (metadataLater)
        {
            await w.ActAssertCommitted(new Delete(w.A, w.Admin, target));
            await w.Elapse(TimeSpan.FromSeconds(1));
            written = await w.ActAssertCommitted(metadata);
        }
        else
        {
            written = await w.ActAssertCommitted(metadata);
            await w.Elapse(TimeSpan.FromSeconds(1));
            await w.ActAssertCommitted(new Delete(w.A, w.Admin, target));
        }

        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var content = (await w.Projections(site)).Content[target.Id];
            Assert.True(content.IsDeleted && !content.IsDeleteConflicted, $"P-5: metadata never affects liveness, so {target} stays deleted at {site}.");
            var registers = await w.Registers(site);
            switch (write)
            {
                case "page title":
                    Assert.Equal(new Register<string>("Renamed", written.Hlc!.Value), registers.Pages[page.Id].Title);
                    break;
                case "page parent":
                    Assert.Equal(new Register<EntityRef?>(sibling, written.Hlc!.Value), registers.Pages[page.Id].RequestedParent);
                    break;
                default:
                    Assert.Equal(new Register<string>("Renamed", written.Hlc!.Value), registers.Documents[document.Id].Title);
                    break;
            }
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    private static async Task<(EntityRef Entity, EntityRef First)> CreateEntityAssertCommitted(SpecWorld w, string kind)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        if (kind == "page")
        {
            var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"))).Value;
            return (page.Page, page.Revision);
        }

        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "v0"))).Value;
        return (document.Document, document.Version);
    }

    private static AddRevision Revise(SpecWorld w, SiteRef site, EntityRef entity, EntityRef parent, string content) =>
        entity.Kind == EntityKind.Document
            ? new AddRevision(site, w.Admin, entity, parent, content) { FileName = "doc.txt" }
            : new AddRevision(site, w.Admin, entity, parent, content);

    private static (ValueSet<ContentDeleteRecord> Deletes, Hlc? RestoreHlc) Liveness(RegisterState registers, EntityRef entity) =>
        entity.Kind == EntityKind.Document
            ? (registers.Documents[entity.Id].Deletes, registers.Documents[entity.Id].RestoreHlc)
            : (registers.Pages[entity.Id].Deletes, registers.Pages[entity.Id].RestoreHlc);

    private static async Task<SiteRef> RestoreAssertStoppedBeforeReplay(SpecWorld w, BackupRef backup)
    {
        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        return report.Instance;
    }
}
