using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// X-3, P-9: "A start on a build of another rule version than the one the site's stored projections were computed under, later or earlier, leaves no pull that counts: retention purges nothing until the
// next one has completed. When that pull was and what it reported stay." A runs one version and B another, and A has an aged delete that B has acknowledged: A's own version is all that is missing of
// X-3, until A is started on B's. These tests run on the model alone, whichever implementation the run selects.
public sealed class RetentionAfterAnotherRuleVersionModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // C-075: "A site that is then started on a build of another rule version, its peer's own as last reported included, purges nothing by retention before its next pull has completed, whatever it
    // pulled before".
    [RuleTheory("X-3", "P-9")]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public async Task X3_a_start_on_another_rule_version_leaves_no_pull_that_counts_for_retention(int from, int to)
    {
        await using var w = await World(from, to);
        var (page, siteA, siteB) = await OnlyTheVersionIsMissing(w);
        var (ofB, ofA) = ((await w.Replication(w.A)).PeerOf(siteB)!, (await w.Replication(w.B)).PeerOf(siteA)!);

        await w.SetBuild(w.A, Builds.Rules(to, 1));

        await AssertCountsNoMore(w, w.A, ofB);
        Assert.Equal(ofA, (await w.Replication(w.B)).PeerOf(siteA)); // the other side has not been started.
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        Assert.Empty((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued); // a request of the peer is no pull.

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.True((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent);
        Assert.Equal([page], (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
    }

    // A start that re-projects nothing takes nothing back: the same rule version, with another minimum and another set of change types.
    [RuleFact("X-3", "P-9")]
    public async Task X3_a_start_on_another_build_of_the_same_rule_version_leaves_the_last_pull_as_it_was()
    {
        await using var w = await World(2, 2);
        var (page, _, siteB) = await OnlyTheVersionIsMissing(w);
        var before = (await w.Replication(w.A)).PeerOf(siteB)!;
        AssertSetup(before.IsCurrent, "A to count its last pull");

        await w.SetBuild(w.A, Builds.Rules(2, 2) with { UnknownChangeTypes = new ValueSet<ChangeType>([new ChangeType(EntityKind.Attachment, OperationKind.Create)]) });

        Assert.Equal(before, (await w.Replication(w.A)).PeerOf(siteB));
        Assert.Equal([page], (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
    }

    // P-9: "Wherever that step runs", on a state that is put back as well: it brings the version it was computed under beside its own last pull, and the machine keeps its build. Where the versions are
    // the same, the pull that was put back counts.
    [RuleTheory("X-3", "P-9")]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    public async Task X3_a_state_put_back_under_another_rule_version_has_no_pull_that_counts_for_retention(int from, int to)
    {
        await using var w = await World(from, to);
        var (page, _, siteB) = await OnlyTheVersionIsMissing(w);
        var backup = await w.TakeBackup(w.A);
        var before = (await w.Replication(w.A)).PeerOf(siteB)!;
        await w.SetBuild(w.A, Builds.Rules(to, 1));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "A to count what it pulled under the other version");

        await w.PutBack(backup);

        if (from == to)
        {
            Assert.Equal(before, (await w.Replication(w.A)).PeerOf(siteB));
            Assert.Equal([page], (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
            return;
        }

        await AssertCountsNoMore(w, w.A, before);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal([page], (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
    }

    // P-9: the load of a backup re-projects where the build's rule version differs from the one that the backup's projections were computed under, so that the comparison of a later start is made with the
    // version the site has run: a backup taken under one version is restored onto a build of another, pulls, and is started on the first again.
    [RuleTheory("X-3", "P-9")]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public async Task X3_a_restore_onto_another_rule_version_that_is_started_on_the_backups_again_has_no_pull_that_counts(int from, int to)
    {
        await using var w = await World(from, to);
        var (_, _, siteB) = await OnlyTheVersionIsMissing(w);
        var backup = await w.TakeBackup(w.A);
        await w.SetBuild(w.A, Builds.Rules(to, 1));
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"the restore to open ({restored.Step})");
        (await w.Pull(restored.Instance, w.B)).AssertExchange(ExchangeResult.Completed);
        var before = (await w.Replication(restored.Instance)).PeerOf(siteB)!;
        AssertSetup(before.IsCurrent, "the restored site to count its pull");

        await w.SetBuild(restored.Instance, Builds.Rules(from, 1));

        await AssertCountsNoMore(w, restored.Instance, before);
    }

    private static async Task AssertCountsNoMore(SpecWorld w, SiteRef site, PeerView before)
    {
        var after = (await w.Replication(site)).PeerOf(before.Peer)!;
        Assert.NotNull(after.LastSuccessAt);
        Assert.NotEmpty(after.ReportedHeads);
        Assert.Equal(before with { IsCurrent = false }, after);
        Assert.Empty((await w.RunJob(site, SiteJob.Retention)).PurgesIssued);
    }

    /// <summary>A's page is deleted, B has acknowledged the delete, it is past the age, and each site has just pulled from the other.</summary>
    private static async Task<(EntityRef Page, SiteId SiteA, SiteId SiteB)> OnlyTheVersionIsMissing(SpecWorld w)
    {
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var (siteA, siteB) = ((await w.Replication(w.A)).Site, (await w.Replication(w.B)).Site);
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB) is { IsCurrent: true }, "A to have pulled from B");
        return (page, siteA, siteB);
    }

    private static async Task<SpecWorld> World(int ofA, int ofB) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with
            {
                Sites = new ValueList<SiteSpec>([WorldSpec.TwoSites.Sites[0] with { Build = Builds.Rules(ofA, 1) }, WorldSpec.TwoSites.Sites[1] with { Build = Builds.Rules(ofB, 1) }]),
            },
            TestContext.Current.CancellationToken));
}
