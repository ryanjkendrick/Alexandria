using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_12;

// Rule P-9 (the rule version and the minimum compatible version are exchanged on the handshake; a
// release that raises the rule version re-projects everything from registers, sets and graphs;
// while two sites run different versions, registers still replicate, the claim that projections
// are equal is suspended and both dashboards say so; a site refuses to replicate with a peer below
// its minimum).
// - C-051 (P-9): the machinery only, since no second rule version exists (the bullets above the
//   case table): the versions exchanged, both dashboards saying projections may differ while they
//   differ, registers still replicating, a re-projection equal to the recomputation at each upgrade,
//   and agreement once both sites run version 2.
// - Rule test of P-9 at P0-12, on C-051: a peer below the minimum compatible version is refused
//   until it is upgraded. Retention suspended while versions differ needs retention and is C-075's
//   (P0-16).
public sealed class RuleVersionTests
{
    [CaseFact("C-051", "P-9")]
    public async Task C051_both_sites_re_project_on_a_rule_version_change_and_agree_and_while_their_versions_differ_both_say_projections_may_differ()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (page, project) = await WriteHistory(w);
        await w.AssertFreshOk(w.A, w.B);
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        Assert.False((await w.Report(w.A)).ProjectionsMayDiffer, "Setup: one rule version at both sites.");
        Assert.False((await w.Report(w.B)).ProjectionsMayDiffer, "Setup: one rule version at both sites.");
        var version2 = Builds.Rules(2, 1);

        var beforeA = await w.Projections(w.A);
        await w.SetBuild(w.A, version2);
        await w.AssertProjectionsMatchRecomputation(w.A);
        Assert.Equal(beforeA, await w.Projections(w.A));

        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(version2.Rules, (await w.Replication(w.B)).PeerOf(siteA)?.ReportedRules);
        Assert.Equal(SiteBuild.Current.Rules, (await w.Replication(w.A)).PeerOf(siteB)?.ReportedRules);
        Assert.True((await w.Report(w.A)).ProjectionsMayDiffer, "P-9: A runs version 2 and its peer 1, and its dashboard says so.");
        Assert.True((await w.Report(w.B)).ProjectionsMayDiffer, "P-9: B runs version 1 and its peer 2, and its dashboard says so.");
        await w.AssertRegistersEqual(w.A, w.B);

        // Registers still replicate while the versions differ.
        var during = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "Written while the versions differ" });
        (await w.Pull(w.B, w.A)).Got(during.Last()).AssertDisposition(ChangeDisposition.Applied, "A's write at B");
        await w.AssertRegistersEqual(w.A, w.B);
        await w.AssertProjectionsMatchRecomputation(w.A);
        await w.AssertProjectionsMatchRecomputation(w.B);
        Assert.True((await w.Report(w.B)).ProjectionsMayDiffer, "P-9: the versions still differ.");

        var beforeB = await w.Projections(w.B);
        await w.SetBuild(w.B, version2);
        await w.AssertProjectionsMatchRecomputation(w.B);
        Assert.Equal(beforeB, await w.Projections(w.B));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            await w.AssertProjectionsMatchRecomputation(site);
            Assert.False((await w.Report(site)).ProjectionsMayDiffer, $"P-9: both sites run version 2, so {site} no longer says projections may differ.");
        }

        Assert.Equal(version2.Rules, (await w.Replication(w.A)).PeerOf(siteB)?.ReportedRules);
        await w.AssertConverged(w.A, w.B);
        Assert.True((await w.Projections(w.A)).Projects[project.Id].IsDeleted, "Setup: the history's deleted project is still deleted.");
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- P-9 rule test, on C-051 -------------------------------------------------------------

    [CaseFact("C-051", "P-9")]
    public async Task C051_a_site_refuses_to_replicate_with_a_peer_below_its_minimum_compatible_version_until_the_peer_is_upgraded()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.B, Builds.Rules(2, 2));

        var written = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        var refused = await w.Pull(w.B, w.A);
        refused.AssertExchange(ExchangeResult.RefusedRuleVersion);
        Assert.Empty(refused.Delivered);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion);
        Assert.False((await w.Registers(w.B)).Projects.ContainsKey(written.Value.Id), "P-9: nothing replicates with a peer below the minimum.");

        await w.SetBuild(w.A, Builds.Rules(2, 2));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed).Got(written.Last()).AssertDisposition(ChangeDisposition.Applied, "A's project at B");
        await w.AssertFreshOk(w.A, w.B);
    }

    // A history whose projections are not trivial: a suffixed key, a conflict, a delete-conflicted
    // document, a displaced page and a deleted project.
    private static async Task<(EntityRef Page, EntityRef Project)> WriteHistory(SpecWorld w)
    {
        var (ops, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, ops, "Other", "Text"))).Value.Page;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, ops, "Doc", "doc.txt", "v0"))).Value;
        var gone = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "gone", "Gone"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "Ops at B"));
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "at A"));
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "at B"));
        await w.ActAssertCommitted(new Delete(w.B, w.Admin, document.Document));
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document.Document, document.Version, "v1") { FileName = "doc.txt" });
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { RequestedParent = other });
        await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, other) { RequestedParent = page });
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, gone));
        await w.Heal(w.A, w.B);
        await w.Settle();
        return (page, gone);
    }
}
