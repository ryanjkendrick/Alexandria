using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// P-9, X-3 (decision 163): what re-projecting under another rule version writes, and that it goes before the site speaks with its peer.
// The one implementation computes the same under each version, so no view of the contract shows which projections a site holds.
public sealed class RuleVersionDirectTests
{
    private static readonly BuildProfile Second = new(new RuleVersions(new RuleVersion(2), RuleVersion.One));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // The last pull stops counting for X-3, "what it says of when the pull was stays for the rules that read it", and so do the heads,
    // the versions and the acknowledgement.
    // Catches: the pull counted under the version it was not answered under; the whole pull taken away, which T-7, K-4 and G-7 read; a
    // start under the same version that takes it away too.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_start_under_another_rule_version_ends_the_count_of_the_last_pull_and_nothing_else_of_the_row(bool another)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var before = Assert.Single(await a.Read(r => r.Peers(Cancel)));
        Assert.NotNull(before.LastSuccessIncarnation);
        Assert.NotNull(before.LastSuccessAt);
        Assert.NotNull(before.WatermarksReportedBy);
        await a.Site.Stop(Cancel);
        if (another)
        {
            a.Site.SetBuild(Second);
        }

        await a.Site.Start(Cancel);

        Assert.Equal(another ? 2 : 1, (await a.Read(r => r.State(Cancel)))!.ProjectionRuleVersion);
        Assert.Equal(another ? before with { LastSuccessIncarnation = null } : before, Assert.Single(await a.Read(r => r.Peers(Cancel))));
    }

    // "So does one that loads a backup taken under another rule version: it re-projects before it asks its peer anything and before it
    // opens." Loaded by an instance that runs, which no start follows.
    // Catches: the load that asks first, or that opens isolated on the projections of the backup.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_load_under_another_rule_version_re_projects_before_it_asks_its_peer_and_before_it_opens(bool rejoins)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        await using var restored = await a.Backup();
        restored.Site.SetBuild(Second);
        var asked = new List<int?>();
        var link = new Beforehand<IncarnationsRequest>(
            new DirectLink(b.Site, DirectSite.SiteA), async () => asked.Add((await restored.Read(r => r.State(Cancel)))!.ProjectionRuleVersion));

        var loaded = await restored.Site.RestoreBackup(new RestoreOptions(rejoins, false, false) { Peer = DirectSite.SiteB }, link, Cancel);

        Assert.Null(loaded.Refusal);
        Assert.Equal(rejoins ? ServiceMode.Maintenance : ServiceMode.OpenIsolated, loaded.Mode);
        Assert.NotEmpty(asked);
        Assert.All(asked, version => Assert.Equal(2, version));
        Assert.Equal(2, (await restored.Read(r => r.State(Cancel)))!.ProjectionRuleVersion);
    }

    private static async Task Settle(DirectSite a, DirectSite b)
    {
        for (var round = 0; round < 3; round++)
        {
            await a.PullFrom(b);
            await b.PullFrom(a);
        }
    }
}
