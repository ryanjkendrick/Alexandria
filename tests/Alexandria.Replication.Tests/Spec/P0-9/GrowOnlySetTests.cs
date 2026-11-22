using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rule R-4 (sets only grow: delete records and the purge set merge by union, never by
// last-writer-wins, and an element leaves only when its entity is purged). The retired-incarnation
// map, the third set R-4 names, is tested with I-3 by the cases of group P0-11.
// Rule tests attached to case C-027 (P-5, R-4), the case of the table that exercises R-4; the
// union of the purge set needs a purge (P0-13) and is attached to C-043 (X-1), naming X-1.
public sealed class GrowOnlySetTests
{
    [CaseTheory("C-027", "R-4")]
    [InlineData("page", true)]
    [InlineData("page", false)]
    [InlineData("document", true)]
    [InlineData("document", false)]
    [InlineData("project", true)]
    [InlineData("project", false)]
    public async Task C027_two_deletes_made_during_a_partition_are_both_kept_at_both_sites_whichever_is_later(string target, bool bDeletesLater)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var entity = target switch
        {
            "page" => page,
            "document" => (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "v0"))).Value.Document,
            _ => project,
        };
        await w.Settle();
        await w.Cut(w.A, w.B);

        var (firstSite, laterSite) = bDeletesLater ? (w.A, w.B) : (w.B, w.A);
        var first = (await w.ActAssertCommitted(new Delete(firstSite, w.Admin, entity))).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var later = (await w.ActAssertCommitted(new Delete(laterSite, w.Admin, entity))).Last();
        await w.Heal(w.A, w.B);
        await w.Settle();

        var expected = new[] { first.Hlc, later.Hlc }.Order().ToList();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(expected, DeleteHlcs(await w.Registers(site), target, entity));
        }

        await w.AssertRegistersEqual(w.A, w.B);
        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseTheory("C-027", "R-4")]
    [InlineData("page")]
    [InlineData("project")]
    public async Task C027_a_restore_leaves_the_delete_records_in_place_and_a_later_delete_adds_to_them(string target)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var entity = target == "page" ? page : project;
        await w.Settle();

        var firstDelete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, entity))).Last();
        await w.Settle();
        var restore = (await w.ActAssertCommitted(new Restore(w.B, w.Admin, entity))).Last();
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(new[] { firstDelete.Hlc }, DeleteHlcs(registers, target, entity));
            Assert.Equal(restore.Hlc, RestoreHlc(registers, target, entity));
        }

        var secondDelete = (await w.ActAssertCommitted(new Delete(w.B, w.Admin, entity))).Last();
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new[] { firstDelete.Hlc, secondDelete.Hlc }, DeleteHlcs(await w.Registers(site), target, entity));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseFact("C-043", "X-1")]
    public async Task C043_two_different_entities_purged_at_the_two_sites_during_a_partition_are_both_in_the_purge_set_at_both()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, first, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var second = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Second", "Text"))).Value.Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(first), "shared by mistake"));
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(second), "shared by mistake"));
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var purgeSet = (await w.Registers(site)).PurgeSet;
            Assert.True(purgeSet.ContainsKey(first.Id), $"R-4: the purge set merges by union, so A's purge of the first page is in it at {site}.");
            Assert.True(purgeSet.ContainsKey(second.Id), $"R-4: the purge set merges by union, so B's purge of the second page is in it at {site}.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    private static List<Hlc> DeleteHlcs(RegisterState registers, string target, EntityRef entity) => target switch
    {
        "page" => [.. registers.Pages[entity.Id].Deletes.Select(d => d.DeletedHlc).Order()],
        "document" => [.. registers.Documents[entity.Id].Deletes.Select(d => d.DeletedHlc).Order()],
        _ => [.. registers.Projects[entity.Id].Deletes.Select(d => d.DeletedHlc).Order()],
    };

    private static Hlc? RestoreHlc(RegisterState registers, string target, EntityRef entity) =>
        target == "page" ? registers.Pages[entity.Id].RestoreHlc : registers.Projects[entity.Id].RestoreHlc;
}
