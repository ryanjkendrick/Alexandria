using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The triggers of the incremental projections (IncrementalProjection.Note) that a change reaches
// by one input alone, each in a history built so that nothing else recomputes what it must: the
// HLC of a requested-parent register that a write sets again to the same value, which moves the
// break of a cycle (P-2); and a page or document leaving a deleted project in which it was unseen
// content, which must recompute the project it left (P-6). And the normalisation of keys (P-3),
// which the write path and the allocation both make. After every step, at both sites, the stored
// projections must equal their full recomputation (P-1).
public sealed class ProjectionTriggerTests
{
    // P and Q request each other while the sites are cut off: A writes P under Q, then B writes Q
    // under P, so Q's register is the newer and Q is the break. A then requests Q again for P: the
    // value is the same, only the register's HLC moves, and the break moves to P.
    [Fact]
    public async Task Requesting_the_same_parent_again_moves_the_break_of_a_cycle_at_both_sites()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var p = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "p", "Text"))).Value.Page;
        var q = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "q", "Text"))).Value.Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, p) { RequestedParent = q });
        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, q) { RequestedParent = p });
        await AssertBothMatchTheirRecomputation(w);
        await w.Heal(w.A, w.B);
        await w.Settle();
        await AssertTree(w, w.A, (p, new TreeProjection(q, false)), (q, new TreeProjection(null, true)));
        await AssertTree(w, w.B, (p, new TreeProjection(q, false)), (q, new TreeProjection(null, true)));
        await AssertBothMatchTheirRecomputation(w);

        await w.Elapse(TimeSpan.FromSeconds(1));
        var again = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, p) { RequestedParent = q });
        Assert.Equal(new Register<EntityRef?>(q, again.Hlc!.Value), (await w.Registers(w.A)).Pages[p.Id].RequestedParent);
        await AssertTree(w, w.A, (p, new TreeProjection(null, true)), (q, new TreeProjection(p, false)));
        await AssertBothMatchTheirRecomputation(w);

        await w.Pull(w.B, w.A);
        await AssertTree(w, w.B, (p, new TreeProjection(null, true)), (q, new TreeProjection(p, false)));
        await AssertBothMatchTheirRecomputation(w);
        await w.AssertFreshOk(w.A, w.B);
    }

    // A deletes the project; B, cut off and not having seen the delete, creates content in it,
    // which the delete does not cover, and then moves that content to another project. A receives
    // the creation (the project now has unseen content) and then the move, which takes the content
    // out: the project it left must be recomputed, and has no unseen content any more.
    [Theory]
    [InlineData("page")]
    [InlineData("page with a child")]
    [InlineData("document")]
    public async Task Content_moved_out_of_a_deleted_project_where_it_was_unseen_recomputes_the_project_it_left(string kind)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var deleted = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Delete(w.A, w.Admin, deleted));
        var created = new List<ChangeRef>();
        EntityRef moved;
        if (kind == "document")
        {
            var document = await w.ActAssertCommitted(new CreateDocument(w.B, w.Admin, deleted, "Late", "late.txt", "bytes"));
            created.AddRange(document.Changes);
            moved = document.Value.Document;
        }
        else
        {
            var page = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, deleted, "Late", "Text"));
            created.AddRange(page.Changes);
            moved = page.Value.Page;
            if (kind == "page with a child")
            {
                created.AddRange((await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, deleted, "Child", "Text") { RequestedParent = moved })).Changes);
            }
        }

        var move = await w.ActAssertCommitted(new Move(w.B, w.Admin, moved, other));
        Assert.Equal(new ProjectProjection("ops", false, false, false), (await w.Projections(w.B)).Projects[deleted.Id]);
        await w.Heal(w.A, w.B);

        foreach (var change in created)
        {
            await w.PullThrough(w.A, w.B, change);
            await w.AssertProjectionsMatchRecomputation(w.A);
        }

        Assert.Equal(new ProjectProjection("ops", false, true, true), (await w.Projections(w.A)).Projects[deleted.Id]);
        await w.PullThrough(w.A, w.B, move.Last());
        await w.AssertProjectionsMatchRecomputation(w.A);
        Assert.Equal(new ProjectProjection("ops", false, true, false), (await w.Projections(w.A)).Projects[deleted.Id]);

        await w.Pull(w.B, w.A);
        await AssertBothMatchTheirRecomputation(w);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ProjectProjection("ops", false, true, false), (await w.Projections(site)).Projects[deleted.Id]);
            Assert.Equal(new ProjectProjection("two", false, false, false), (await w.Projections(site)).Projects[other.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // "Ops" and "ops" requested at the two sites while cut off. The write path stores a requested
    // key in its normalised form, so both registers hold "ops" and the two requests collide: the
    // later by HLC is suffixed, at both sites, whichever site received the other's as a change.
    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public async Task Keys_requested_in_two_cases_at_the_two_sites_collide_and_the_later_is_suffixed_at_both(string upperAt)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.Elapse(TimeSpan.FromSeconds(1));
        var first = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, upperAt == "A" ? "Ops" : "ops", "First"))).Value;
        await w.Elapse(TimeSpan.FromSeconds(1));
        var second = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, upperAt == "B" ? "Ops" : "ops", "Second"))).Value;
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = (await w.Registers(site)).Projects;
            Assert.Equal("ops", registers[first.Id].RequestedKey.Value);
            Assert.Equal("ops", registers[second.Id].RequestedKey.Value);
            var projects = (await w.Projections(site)).Projects;
            Assert.Equal(new ProjectProjection("ops", false, false, false), projects[first.Id]);
            Assert.Equal(new ProjectProjection("ops-2", true, false, false), projects[second.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // The differently-cased request reaches A only as a received change: B, which A has not heard
    // from, requested "OPS" before A requested "ops". A then holds "ops" until B's change arrives, and
    // gives it up to the earlier request when it does.
    [Fact]
    public async Task A_key_requested_in_another_case_that_arrives_as_a_received_change_takes_the_key_by_its_hlc()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.Elapse(TimeSpan.FromSeconds(1));
        var shouted = await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "OPS", "Shouted"));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var quiet = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Quiet"))).Value;
        Assert.Equal(new ProjectProjection("ops", false, false, false), (await w.Projections(w.A)).Projects[quiet.Id]);
        await w.Heal(w.A, w.B);

        (await w.PullThrough(w.A, w.B, shouted.Last())).Got(shouted.Last()).AssertDisposition(ChangeDisposition.Applied, "B's project at A");
        await w.AssertProjectionsMatchRecomputation(w.A);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var projects = (await w.Projections(site)).Projects;
            Assert.Equal(new ProjectProjection("ops", false, false, false), projects[shouted.Value.Id]);
            Assert.Equal(new ProjectProjection("ops-2", true, false, false), projects[quiet.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // Through the product a key register only ever holds the normalised form, so the tests above
    // cannot tell an allocation that normalises from one that does not: the two are equivalent on
    // every state a correct write makes. The allocation normalises all the same, so that a register
    // that holds another case (from a build that did not normalise) still collides; this test says
    // so of the function itself.
    [Fact]
    public void The_allocation_compares_requested_keys_in_their_normalised_form_whatever_case_the_register_holds()
    {
        var site = new SiteId(Guid.Parse("0a000000-0000-0000-0000-00000000000a"));
        var incarnation = new IncarnationId(Guid.Parse("0b000000-0000-0000-0000-00000000000b"));
        var first = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000001"));
        var second = new EntityId(Guid.Parse("01900000-0000-7000-8000-000000000002"));

        var keys = ProjectKeys.Allocate(
        [
            new KeyRequest(first, "Ops", new Hlc(1, 0, site, incarnation)),
            new KeyRequest(second, "ops", new Hlc(2, 0, site, incarnation)),
        ]);

        Assert.Equal(new KeyAllocation("ops", false), keys[first]);
        Assert.Equal(new KeyAllocation("ops-2", true), keys[second]);
    }

    private static async Task AssertBothMatchTheirRecomputation(SpecWorld w)
    {
        await w.AssertProjectionsMatchRecomputation(w.A);
        await w.AssertProjectionsMatchRecomputation(w.B);
    }

    private static async Task AssertTree(SpecWorld w, SiteRef site, params (EntityRef Page, TreeProjection Placement)[] expected)
    {
        var tree = (await w.Projections(site)).Tree;
        foreach (var (page, placement) in expected)
        {
            Assert.True(placement == tree[page.Id], $"P-2: at {site} {page} is placed {tree[page.Id]}, not {placement}.");
        }
    }
}
