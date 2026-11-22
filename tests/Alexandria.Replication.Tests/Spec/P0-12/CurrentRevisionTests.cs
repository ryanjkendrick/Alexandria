using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_12;

// Rule P-4 (the effective heads are the revisions with no descendant; the current revision is the
// head with the highest HLC; the entity is in conflict with more than one head; a merge naming
// every head resolves the conflict at every site), with D-3 (a graph is never evaluated without a
// revision's parents).
// - C-024 (D-3, P-4): its own test, a merge revision arriving at a restored observer before one of
//   its parents, the missing parent being the merged-from one or the first. The first wave's rule
//   tests of D-3 on C-024 are in Spec/P0-9/DependencyTests.cs.
// - C-025 (P-4): a merge arriving where the current head is not its first parent, written at either
//   site.
// - Rule tests of P-4 at P0-12, attached to C-025: concurrent revisions of a page or a document make
//   a conflict whose current revision is the newest head, whichever site wrote it; a revision on
//   one head alone does not resolve it. The clauses on purged revisions are C-044 to C-046 (P0-13).
public sealed class CurrentRevisionTests
{
    // ---- C-024 ---------------------------------------------------------------------------------

    // r1 (A) and r2 (B) are concurrent children of r0; the merge rM, written at A once both are
    // there, names one of them as its parent and the other as merged from. The observer B#2 is
    // restored from before r1 and r2. Through(rM) brings A's stream, r1 then rM; r2 is in B's old
    // stream and has not arrived, so rM waits for it whether r2 is rM's first parent or its
    // merged-from parent.
    [CaseTheory("C-024", "D-3", "P-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C024_a_merge_revision_that_arrives_before_one_of_its_parents_waits_and_then_resolves_the_conflict(bool missingParentIsMergedFrom)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);

        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, "from A"));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var r2 = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r0, "from B"));
        await w.Heal(w.A, w.B);
        await w.Settle();
        var merge = missingParentIsMergedFrom
            ? new AddRevision(w.A, w.Admin, page, r1.Value, "merged") { MergedFrom = new ValueList<EntityRef>([r2.Value]) }
            : new AddRevision(w.A, w.Admin, page, r2.Value, "merged") { MergedFrom = new ValueList<EntityRef>([r1.Value]) };
        var rM = await w.ActAssertCommitted(merge);
        await w.Settle();
        var resolved = new ContentProjection(new ValueSet<EntityId>([rM.Value.Id]), rM.Value, false, false, false, false);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(resolved, (await w.Projections(site)).Content[page.Id]);
        }

        var b2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        var first = await w.PullThrough(b2, w.A, rM.Last());
        first.Got(r1.Last()).AssertDisposition(ChangeDisposition.Applied, "r1 at B#2");
        first.Got(rM.Last()).AssertBuffered(BufferReason.MissingDependencies, "the merge at B#2");
        Assert.Equal(
            new ValueSet<EntityRef>([r2.Value]),
            (await w.Replication(b2)).AssertBufferHolds(rM.Last(), BufferReason.MissingDependencies).MissingDependencies);
        Assert.False((await w.Registers(b2)).Revisions.ContainsKey(rM.Value.Id), "D-3: a merge whose parent is absent is not in the graph.");
        Assert.Equal(
            new ContentProjection(new ValueSet<EntityId>([r1.Value.Id]), r1.Value, false, false, false, false),
            (await w.Projections(b2)).Content[page.Id]);
        await w.AssertProjectionsMatchRecomputation(b2);

        var second = await w.PullThrough(b2, w.A, r2.Last());
        second.Got(r2.Last()).AssertDisposition(ChangeDisposition.Applied, "r2 at B#2");
        second.FromBufferOf(rM.Last()).AssertDisposition(ChangeDisposition.Applied, "the merge once r2 arrived");
        Assert.Equal(resolved, (await w.Projections(b2)).Content[page.Id]);
        await w.AssertProjectionsMatchRecomputation(b2);

        await w.CompleteAssertOpen(b2, w.A);
        await w.AssertFreshOk(w.A, b2);
    }

    // ---- C-025 ---------------------------------------------------------------------------------

    // The merging site X writes its revision first; the other site Y writes the newer one, so at Y
    // the current revision is Y's. X merges with its own as first parent. Y receives X's stream in
    // two steps: X's revision (Y is then in conflict, current revision its own, not the merge's
    // first parent), then the merge.
    [CaseTheory("C-025", "P-4")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C025_a_merge_arriving_where_the_current_revision_is_not_its_first_parent_resolves_the_conflict(string mergingSite)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var x = mergingSite == "A" ? w.A : w.B;
        var y = mergingSite == "A" ? w.B : w.A;
        await w.Cut(w.A, w.B);

        var fromX = await w.ActAssertCommitted(new AddRevision(x, w.Admin, page, r0, "from the merging site"));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var fromY = await w.ActAssertCommitted(new AddRevision(y, w.Admin, page, r0, "from the other site"));
        Assert.True(fromX.Last().Hlc < fromY.Last().Hlc, "Setup: the other site's revision is the newer.");
        await w.Heal(w.A, w.B);

        await w.Pull(x, y);
        var conflict = new ContentProjection(new ValueSet<EntityId>([fromX.Value.Id, fromY.Value.Id]), fromY.Value, true, false, false, false);
        Assert.Equal(conflict, (await w.Projections(x)).Content[page.Id]);
        var merge = await w.ActAssertCommitted(new AddRevision(x, w.Admin, page, fromX.Value, "merged")
        {
            MergedFrom = new ValueList<EntityRef>([fromY.Value]),
        });

        await w.PullThrough(y, x, fromX.Last());
        Assert.Equal(conflict, (await w.Projections(y)).Content[page.Id]);
        (await w.PullThrough(y, x, merge.Last())).Got(merge.Last()).AssertDisposition(ChangeDisposition.Applied, "the merge");

        var resolved = new ContentProjection(new ValueSet<EntityId>([merge.Value.Id]), merge.Value, false, false, false, false);
        Assert.Equal(resolved, (await w.Projections(y)).Content[page.Id]);
        Assert.Equal(resolved, (await w.Projections(x)).Content[page.Id]);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- P-4 rule tests, on C-025 ------------------------------------------------------------

    [CaseTheory("C-025", "P-4")]
    [InlineData("page", "A")]
    [InlineData("page", "B")]
    [InlineData("document", "A")]
    [InlineData("document", "B")]
    public async Task C025_concurrent_revisions_are_a_conflict_whose_current_revision_is_the_newest_head_and_a_revision_on_one_head_does_not_resolve_it(
        string kind, string newerSite)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var (entity, first) = kind == "page"
            ? ToPair((await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"))).Value)
            : ToPair((await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "v0"))).Value);
        await w.Settle();
        var newer = newerSite == "A" ? w.A : w.B;
        var older = newerSite == "A" ? w.B : w.A;
        await w.Cut(w.A, w.B);

        var olderRevision = await w.ActAssertCommitted(Revise(w, older, entity, first, "older"));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var newerRevision = await w.ActAssertCommitted(Revise(w, newer, entity, first, "newer"));
        await w.Heal(w.A, w.B);
        await w.Settle();

        var conflict = new ContentProjection(
            new ValueSet<EntityId>([olderRevision.Value.Id, newerRevision.Value.Id]), newerRevision.Value, true, false, false, false);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(conflict, (await w.Projections(site)).Content[entity.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);

        // A revision on the older head alone names one head: two heads remain, and it is the newest.
        var onOne = await w.ActAssertCommitted(Revise(w, older, entity, olderRevision.Value, "on one head"));
        await w.Settle();
        var stillInConflict = new ContentProjection(
            new ValueSet<EntityId>([onOne.Value.Id, newerRevision.Value.Id]), onOne.Value, true, false, false, false);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(stillInConflict, (await w.Projections(site)).Content[entity.Id]);
        }

        var merge = await w.ActAssertCommitted(Revise(w, newer, entity, newerRevision.Value, "merged") with
        {
            MergedFrom = new ValueList<EntityRef>([onOne.Value]),
        });
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(
                new ContentProjection(new ValueSet<EntityId>([merge.Value.Id]), merge.Value, false, false, false, false),
                (await w.Projections(site)).Content[entity.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    private static (EntityRef Entity, EntityRef First) ToPair(PageCreated created) => (created.Page, created.Revision);

    private static (EntityRef Entity, EntityRef First) ToPair(DocumentCreated created) => (created.Document, created.Version);

    private static AddRevision Revise(SpecWorld w, SiteRef site, EntityRef entity, EntityRef parent, string content) =>
        entity.Kind == EntityKind.Document
            ? new AddRevision(site, w.Admin, entity, parent, content) { FileName = "doc.txt" }
            : new AddRevision(site, w.Admin, entity, parent, content);

    private static async Task<SiteRef> RestoreAssertStoppedBeforeReplay(SpecWorld w, BackupRef backup)
    {
        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        return report.Instance;
    }
}
