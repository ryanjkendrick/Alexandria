using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rule N-4 (nothing refers to a change identifier), attached to case C-122 (P0-11, which first has
// a seed) and case C-123 (P0-16, which first prunes the change log); and rule N-5 (replicated
// references are not foreign keys), attached to case C-097 (P0-13, which first has a purge).
public sealed class ReferenceTests
{
    // ---- N-4, on C-122 ----------------------------------------------------------------------

    [CaseFact("C-122", "N-4")]
    public async Task N4_a_seeded_site_without_the_log_of_earlier_changes_applies_later_changes_that_depend_on_their_rows()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project.Value, "Page", "Text"));
        await w.Settle();

        var seeded = await w.SeedFrom(w.A, w.B);
        Assert.Equal(RestoreStep.Open, seeded.Step);
        var b2 = seeded.Instance;
        Assert.Null(await w.StoredChange(b2, page.Changes[0]));
        Assert.Null(await w.StoredChange(b2, page.Changes[1]));

        var revision = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Value.Page, page.Value.Revision, "Second"));
        var child = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project.Value, "Child", "Text") { RequestedParent = page.Value.Page });
        var pull = await w.Pull(b2, w.A);

        pull.Got(revision.Last()).AssertDisposition(ChangeDisposition.Applied, "a revision whose page and parent arrived in the seed");
        pull.Got(child.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "a page whose project and parent arrived in the seed");
        (await w.Replication(b2)).AssertBufferEmpty();
        await w.Settle();
        await w.AssertRegistersEqual(w.A, b2);
    }

    // ---- N-4, on C-123 ----------------------------------------------------------------------

    [CaseFact("C-123", "N-4")]
    public async Task N4_pruning_the_change_log_changes_no_register_or_projection_and_no_dependency()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();

        var beforeA = await w.State(w.A);
        var beforeB = await w.State(w.B);
        var prunedAtA = await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        Assert.Contains(prunedAtA.ChangesPruned, c => c.Id == page.Changes[0].Id);
        Assert.Null(await w.StoredChange(w.A, page.Changes[0]));

        Assert.Equal(beforeA, await w.State(w.A));
        Assert.Equal(beforeB, await w.State(w.B));
        await w.AssertProjectionsMatchRecomputation(w.A);
        await w.AssertProjectionsMatchRecomputation(w.B);

        var revision = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Value.Page, page.Value.Revision, "Second"));
        (await w.Pull(w.B, w.A)).Got(revision.Last())
            .AssertDisposition(ChangeDisposition.Applied, "a revision whose page's and parent's changes are pruned");
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- N-5, on C-097 ----------------------------------------------------------------------

    [CaseTheory("C-097", "N-5")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task N5_a_purge_succeeds_and_leaves_unchanged_a_child_page_and_an_audit_event_that_refer_to_the_purged_page(string purgingSite)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var child = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = page })).Value.Page;
        await w.Settle();
        var audit = (await w.ActAssertCommitted(new WriteAuditEvent(w.B, w.Admin, AuditClass.Activity, "viewed") { Target = page })).Value;
        await w.Settle();
        var before = await w.Registers(w.A);

        await w.ActAssertCommitted(new Expunge(purgingSite == "A" ? w.A : w.B, w.Admin, ExpungeTarget.Of(page), "shared by mistake"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var r = await w.Registers(site);
            Assert.True(r.PurgeSet.ContainsKey(page.Id), $"The page is purged at {site}.");
            Assert.Equal(before.Pages[child.Id], r.Pages[child.Id]);
            Assert.Equal(before.AuditEvents[audit.Id], r.AuditEvents[audit.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }
}
