using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_12;

// Rule P-1 (a projection is a pure function of registers, sets, graphs and the purge set: equal
// inputs give equal projections whatever the arrival order, the incremental computation equals a
// full recomputation, and a tombstone is an input to no other entity's projection except that a
// deleted project keeps its key).
// - C-050 (P-1): after every action of a run, the projections of every running instance equal
//   their recomputation, and after a settle the sites agree. The contract has no generator of
//   random actions (P0-17 builds them), so the run is one history that exercises every projection
//   of P0-12; its chance comes from the world's seed (identifiers) and from the contract's
//   random-order pull, seeded alike, which replays both streams at a restored observer.
// - Rule test of P-1 on C-050: a deleted page is no parent, and a deleted project keeps its key.
public sealed class RecomputationTests
{
    [CaseTheory("C-050", "P-1")]
    [InlineData(1UL)]
    [InlineData(2UL)]
    [InlineData(3UL)]
    [InlineData(4UL)]
    [InlineData(5UL)]
    [InlineData(6UL)]
    public async Task C050_after_every_action_of_a_run_the_incremental_projections_equal_a_full_recomputation_and_settled_sites_agree(ulong seed)
    {
        await using var w = await SpecWorld.Create(WorldSpec.TwoSites with { Seed = seed });
        async Task Act(Func<Task> action)
        {
            await action();
            foreach (var instance in await w.RunningInstances())
            {
                await w.AssertProjectionsMatchRecomputation(instance);
            }
        }

        await Act(() => w.Settle());

        // A settled start that touches every projection: keys, a tree, revisions, a document and an
        // attachment.
        EntityRef ops = default, infra = default, misc = default, attachment = default;
        PageCreated p = null!, q = null!, r = null!, t = null!;
        DocumentCreated doc = null!;
        await Act(async () => ops = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value);
        await Act(async () => infra = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "infra", "Infra"))).Value);
        await Act(async () => misc = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "misc", "Misc"))).Value);
        await Act(() => w.Settle());
        await Act(async () => p = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, ops, "p", "Text"))).Value);
        await Act(async () => q = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, ops, "q", "Text"))).Value);
        await Act(async () => r = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, ops, "r", "Text"))).Value);
        await Act(() => w.ActAssertCommitted(new CreatePage(w.A, w.Admin, infra, "s", "Text")));
        await Act(async () => t = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, misc, "t", "Text"))).Value);
        await Act(async () => doc = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, ops, "Doc", "doc.txt", "v0"))).Value);
        await Act(() => w.Settle());
        await Act(async () => attachment = (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, p.Page, "notes.txt", "Notes"))).Value);
        await Act(() => w.Settle());
        var backup = await w.TakeBackup(w.B);
        await Act(() => w.Cut(w.A, w.B));

        // During the partition, one second apart: a tree cycle, a conflict, a delete that misses a
        // revision, an attachment deleted, a key reused and renamed, content moved into and written
        // into a project deleted at the other site, and a page under a page of the cycle.
        EntityRef pAtA = default, pAtB = default;
        var partition = new List<Func<Task>>
        {
            () => w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, p.Page) { RequestedParent = q.Page }),
            () => w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, q.Page) { RequestedParent = r.Page }),
            () => w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, r.Page) { RequestedParent = p.Page }),
            async () => pAtB = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, p.Page, p.Revision, "p at B"))).Value,
            async () => pAtA = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, p.Page, p.Revision, "p at A"))).Value,
            () => w.ActAssertCommitted(new Delete(w.B, w.Admin, doc.Document)),
            () => w.ActAssertCommitted(new AddRevision(w.A, w.Admin, doc.Document, doc.Version, "v1") { FileName = "doc.txt" }),
            () => w.ActAssertCommitted(new Delete(w.A, w.Admin, attachment)),
            () => w.ActAssertCommitted(new UpdateProject(w.B, w.Admin, ops) { RequestedKey = "infra" }),
            () => w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops again")),
            () => w.ActAssertCommitted(new Move(w.B, w.Admin, t.Page, infra)),
            () => w.ActAssertCommitted(new Delete(w.A, w.Admin, infra)),
            () => w.ActAssertCommitted(new CreatePage(w.B, w.Admin, infra, "unseen", "Text")),
            () => w.ActAssertCommitted(new CreatePage(w.A, w.Admin, ops, "u", "Text") { RequestedParent = r.Page }),
        };
        foreach (var write in partition)
        {
            await Act(() => w.Elapse(TimeSpan.FromSeconds(1)));
            await Act(write);
        }

        await Act(() => w.Heal(w.A, w.B));
        await Act(() => w.Pull(w.B, w.A, new PullSelection.RandomOrder(seed), pull => pull with { BatchSize = 1 }));
        await Act(() => w.Pull(w.A, w.B, new PullSelection.RandomOrder(seed), pull => pull with { BatchSize = 1 }));
        await Act(() => w.Settle());
        await w.AssertConverged(w.A, w.B);

        // Afterwards: the conflict merged, the document kept, and the deletion with unseen content
        // confirmed.
        await Act(() => w.ActAssertCommitted(new AddRevision(w.A, w.Admin, p.Page, pAtA, "merged") { MergedFrom = new ValueList<EntityRef>([pAtB]) }));
        await Act(() => w.ActAssertCommitted(new Restore(w.B, w.Admin, doc.Document)));
        await Act(() => w.ActAssertCommitted(new Delete(w.B, w.Admin, infra)));
        await Act(() => w.Settle());
        await w.AssertFreshOk(w.A, w.B);

        // A restored observer replays both streams in an order drawn from the seed.
        SiteRef b2 = default!;
        await Act(async () =>
        {
            var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
            Assert.Equal(RestoreStep.Adopted, report.Step);
            b2 = report.Instance;
        });
        await Act(() => w.Pull(b2, w.A, new PullSelection.RandomOrder(seed), pull => pull with { BatchSize = 1 }));
        await Act(() => w.CompleteAssertOpen(b2, w.A));
        await w.AssertFreshOk(w.A, b2);
    }

    // ---- P-1 rule test, on C-050 -------------------------------------------------------------

    [CaseFact("C-050", "P-1")]
    public async Task C050_a_deleted_page_is_no_parent_and_a_deleted_project_keeps_its_key()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (project, parent, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var child = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = parent })).Value.Page;
        var held = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "held", "Held"))).Value;
        await w.Settle();

        await w.ActAssertCommitted(new Delete(w.A, w.Admin, parent));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, held));
        await w.Settle();
        var later = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "held", "Held again"))).Value;
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var projections = await w.Projections(site);
            Assert.Equal(new TreeProjection(null, true), projections.Tree[child.Id]);
            Assert.Equal(new ProjectProjection("held", false, true, false), projections.Projects[held.Id]);
            Assert.Equal(new ProjectProjection("held-2", true, false, false), projections.Projects[later.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }
}
