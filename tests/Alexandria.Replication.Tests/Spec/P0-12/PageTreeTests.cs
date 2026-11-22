using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_12;

// Rule P-2 (the page tree: a requested parent is effective only if it exists, is live, is not
// purged and is in the same project; otherwise the page is placed at its project's root and
// flagged; a cycle is broken at the member whose parent register has the highest HLC, and the walk
// is repeated; a flagged page keeps its register).
// - C-019 (P-2): its own test, a cycle made across a partition, in every delivery order at a
//   restored observer and with the highest register at either site.
// - Rule tests of P-2 at P0-12, attached to C-019: two cycles and a page whose walk only enters
//   one; a requested parent deleted concurrently; a delete-conflicted requested parent, which is
//   live (the lead's ruling); a requested parent moved to another project concurrently. A purged requested parent needs a purge and is left to C-020 (P0-13).
// Ties between parent registers cannot arise: no write stamps two parent registers (the only
// write that stamps several pages, Move with descendants, writes ProjectId registers).
public sealed class PageTreeTests
{
    // ---- C-019 ---------------------------------------------------------------------------------

    // The cycle p -> q -> r -> p is made by c1 (A: p under q), c2 (B: q under r) and c3 (A: r under
    // p), one second apart. With "B" the HLC order is c1 < c3 < c2, so q's register is the newest;
    // with "A" it is c1 < c2 < c3, so r's is. The restored observer B#2 receives A's stream (c1
    // then c3) and B's old stream (c2) in one of the three interleavings that keep c1 before c3.
    [CaseTheory("C-019", "P-2")]
    [InlineData("A", 0)]
    [InlineData("A", 1)]
    [InlineData("A", 2)]
    [InlineData("B", 0)]
    [InlineData("B", 1)]
    [InlineData("B", 2)]
    public async Task C019_a_cycle_made_across_a_partition_is_broken_at_the_member_whose_parent_register_has_the_highest_hlc_in_every_delivery_order(
        string newestAt, int order)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var p = await CreateRootPageAssertCommitted(w, project, "p");
        var q = await CreateRootPageAssertCommitted(w, project, "q");
        var r = await CreateRootPageAssertCommitted(w, project, "r");
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);

        await w.Elapse(TimeSpan.FromSeconds(1));
        var c1 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, p) { RequestedParent = q })).Last();
        ChangeRef c2;
        ChangeRef c3;
        if (newestAt == "B")
        {
            await w.Elapse(TimeSpan.FromSeconds(1));
            c3 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, r) { RequestedParent = p })).Last();
            await w.Elapse(TimeSpan.FromSeconds(1));
            c2 = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, q) { RequestedParent = r })).Last();
            Assert.True(c1.Hlc < c3.Hlc && c3.Hlc < c2.Hlc, "Setup: the HLC order is c1 < c3 < c2.");
        }
        else
        {
            await w.Elapse(TimeSpan.FromSeconds(1));
            c2 = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, q) { RequestedParent = r })).Last();
            await w.Elapse(TimeSpan.FromSeconds(1));
            c3 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, r) { RequestedParent = p })).Last();
            Assert.True(c1.Hlc < c2.Hlc && c2.Hlc < c3.Hlc, "Setup: the HLC order is c1 < c2 < c3.");
        }

        await w.Heal(w.A, w.B);
        await w.Settle();

        // The newest register's page is displaced to the root; the other two keep their parents.
        var expected = newestAt == "B"
            ? new Dictionary<EntityRef, TreeProjection> { [q] = new(null, true), [p] = new(q, false), [r] = new(p, false) }
            : new Dictionary<EntityRef, TreeProjection> { [r] = new(null, true), [p] = new(q, false), [q] = new(r, false) };
        foreach (var site in new[] { w.A, w.B })
        {
            await AssertTree(w, site, expected);
            var registers = (await w.Registers(site)).Pages;
            Assert.Equal(new Register<EntityRef?>(q, c1.Hlc), registers[p.Id].RequestedParent);
            Assert.Equal(new Register<EntityRef?>(r, c2.Hlc), registers[q.Id].RequestedParent);
            Assert.Equal(new Register<EntityRef?>(p, c3.Hlc), registers[r.Id].RequestedParent);
        }

        await w.AssertConverged(w.A, w.B);

        var b2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        var delivery = Orders.Interleavings<ChangeRef>([c1, c3], [c2])[order];
        var delivered = 0;
        foreach (var change in delivery)
        {
            await w.PullInOrder(b2, w.A, change);
            delivered++;
            await w.AssertProjectionsMatchRecomputation(b2);
            if (delivered < delivery.Count)
            {
                // Two of the three edges make no cycle: each page is under its requested parent.
                var registers = (await w.Registers(b2)).Pages;
                await AssertTree(w, b2, new[] { p, q, r }.ToDictionary(x => x, x => new TreeProjection(registers[x.Id].RequestedParent.Value, false)));
            }
        }

        await AssertTree(w, b2, expected);
        await w.CompleteAssertOpen(b2, w.A);
        await w.AssertFreshOk(w.A, b2);
    }

    // ---- P-2 rule tests, on C-019 ------------------------------------------------------------

    // Writes, one second apart: a1 (A: p under q), b1 (B: s under r), b2 (B: q under p), a2 (A: r
    // under s), a3 (A: t under p). Neither site sees a cycle until the heal. Then {p, q} is broken
    // at q (b2 is newer than a1) and {r, s} at r (a2 is newer than b1): one displaced page was
    // written at each site. t's register is the newest of all, but t is not in a cycle: its walk
    // only enters one, so it keeps its parent.
    [CaseFact("C-019", "P-2")]
    public async Task C019_each_cycle_is_broken_at_its_own_newest_member_and_a_page_whose_walk_enters_a_cycle_keeps_its_parent()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var p = await CreateRootPageAssertCommitted(w, project, "p");
        var q = await CreateRootPageAssertCommitted(w, project, "q");
        var r = await CreateRootPageAssertCommitted(w, project, "r");
        var s = await CreateRootPageAssertCommitted(w, project, "s");
        var t = await CreateRootPageAssertCommitted(w, project, "t");
        await w.Settle();
        await w.Cut(w.A, w.B);

        var writes = new List<ChangeRef>();
        foreach (var (site, page, parent) in new[] { (w.A, p, q), (w.B, s, r), (w.B, q, p), (w.A, r, s), (w.A, t, p) })
        {
            await w.Elapse(TimeSpan.FromSeconds(1));
            writes.Add((await w.ActAssertCommitted(new UpdatePage(site, w.Admin, page) { RequestedParent = parent })).Last());
        }

        await w.Heal(w.A, w.B);
        await w.Settle();

        var expected = new Dictionary<EntityRef, TreeProjection>
        {
            [q] = new(null, true),
            [p] = new(q, false),
            [t] = new(p, false),
            [r] = new(null, true),
            [s] = new(r, false),
        };
        foreach (var site in new[] { w.A, w.B })
        {
            await AssertTree(w, site, expected);
            var registers = (await w.Registers(site)).Pages;
            Assert.Equal(new Register<EntityRef?>(p, writes[2].Hlc), registers[q.Id].RequestedParent);
            Assert.Equal(new Register<EntityRef?>(s, writes[3].Hlc), registers[r.Id].RequestedParent);
        }

        await w.AssertFreshOk(w.A, w.B);

        // An editor re-parents a flagged page by writing a new value.
        await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, q) { RequestedParent = Edit<EntityRef?>.To(null) });
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, r) { RequestedParent = t });
        await w.Settle();
        var after = new Dictionary<EntityRef, TreeProjection>
        {
            [q] = new(null, false),
            [p] = new(q, false),
            [t] = new(p, false),
            [r] = new(t, false),
            [s] = new(r, false),
        };
        foreach (var site in new[] { w.A, w.B })
        {
            await AssertTree(w, site, after);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseTheory("C-019", "P-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C019_a_page_whose_requested_parent_is_deleted_concurrently_is_displaced_to_the_root_and_returns_under_it_on_restore(bool deleteFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var parent = await CreateRootPageAssertCommitted(w, project, "parent");
        var child = await CreateRootPageAssertCommitted(w, project, "child");
        await w.Settle();
        await w.Cut(w.A, w.B);

        ChangeRef reparent;
        if (deleteFirst)
        {
            await w.ActAssertCommitted(new Delete(w.A, w.Admin, parent));
            await w.Elapse(TimeSpan.FromSeconds(1));
            reparent = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, child) { RequestedParent = parent })).Last();
        }
        else
        {
            reparent = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, child) { RequestedParent = parent })).Last();
            await w.Elapse(TimeSpan.FromSeconds(1));
            await w.ActAssertCommitted(new Delete(w.A, w.Admin, parent));
        }

        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Projections(site)).Content[parent.Id].IsDeleted, $"Setup: the parent is deleted at {site}.");
            Assert.Equal(new TreeProjection(null, true), (await w.Projections(site)).Tree[child.Id]);
            Assert.Equal(new Register<EntityRef?>(parent, reparent.Hlc), (await w.Registers(site)).Pages[child.Id].RequestedParent);
        }

        await w.AssertFreshOk(w.A, w.B);

        await w.ActAssertCommitted(new Restore(w.B, w.Admin, parent));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new TreeProjection(parent, false), (await w.Projections(site)).Tree[child.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // A deletes the parent; B, which has not seen the delete, saves a revision of it and puts the
    // child under it. The parent ends delete-conflicted, which is live for P-2 (the lead's ruling):
    // the child stays under it.
    [CaseFact("C-019", "P-2")]
    public async Task C019_a_requested_parent_that_is_delete_conflicted_is_live_and_the_page_stays_under_it()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var (parent, first) = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "parent", "Text"))).Value;
        var child = await CreateRootPageAssertCommitted(w, project, "child");
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Delete(w.A, w.Admin, parent));
        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, parent, first, "edited meanwhile"));
        await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, child) { RequestedParent = parent });
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var projections = await w.Projections(site);
            Assert.True(
                projections.Content[parent.Id].IsDeleteConflicted && !projections.Content[parent.Id].IsDeleted,
                $"Setup: the parent is delete-conflicted at {site}.");
            Assert.Equal(new TreeProjection(parent, false), projections.Tree[child.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseTheory("C-019", "P-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C019_a_page_whose_requested_parent_is_moved_to_another_project_concurrently_is_displaced_to_its_own_projects_root(bool moveFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Value;
        var parent = await CreateRootPageAssertCommitted(w, project, "parent");
        var child = await CreateRootPageAssertCommitted(w, project, "child");
        await w.Settle();
        await w.Cut(w.A, w.B);

        if (moveFirst)
        {
            await w.ActAssertCommitted(new Move(w.A, w.Admin, parent, other) { WithDescendants = false });
            await w.Elapse(TimeSpan.FromSeconds(1));
            await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, child) { RequestedParent = parent });
        }
        else
        {
            await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, child) { RequestedParent = parent });
            await w.Elapse(TimeSpan.FromSeconds(1));
            await w.ActAssertCommitted(new Move(w.A, w.Admin, parent, other) { WithDescendants = false });
        }

        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var pages = (await w.Registers(site)).Pages;
            Assert.Equal(other, pages[parent.Id].ProjectId.Value);
            Assert.Equal(project, pages[child.Id].ProjectId.Value);
            var tree = (await w.Projections(site)).Tree;
            Assert.Equal(new TreeProjection(null, true), tree[child.Id]);
            Assert.Equal(new TreeProjection(null, false), tree[parent.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    private static async Task<EntityRef> CreateRootPageAssertCommitted(SpecWorld w, EntityRef project, string title) =>
        (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, title, "Text"))).Value.Page;

    private static async Task AssertTree(SpecWorld w, SiteRef site, IReadOnlyDictionary<EntityRef, TreeProjection> expected)
    {
        var tree = (await w.Projections(site)).Tree;
        foreach (var (page, placement) in expected)
        {
            Assert.True(tree.TryGetValue(page.Id, out var actual), $"P-2: {site} has no tree placement for {page}.");
            Assert.True(
                placement == actual,
                $"P-2: at {site} {page} is placed {actual}, but the rule places it {placement}.");
        }
    }

    /// <summary>
    /// Restores B from a backup with the peer reachable, stopping before the replay, and returns the
    /// new instance, which then receives the two streams in the order the test pulls them.
    /// </summary>
    private static async Task<SiteRef> RestoreAssertStoppedBeforeReplay(SpecWorld w, BackupRef backup)
    {
        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        return report.Instance;
    }
}
