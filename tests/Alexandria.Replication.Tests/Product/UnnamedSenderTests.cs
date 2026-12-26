using Alexandria.Core;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// Decision 137 for a message that names no reporting incarnation, as an older build's, which the simulation cannot send:
// every instance there names its own.
public sealed class UnnamedSenderTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly BuildProfile Older = new(new RuleVersions(new RuleVersion(2), new RuleVersion(2)));
    private static readonly BuildProfile Newer = new(new RuleVersions(new RuleVersion(3), new RuleVersion(3)));

    // K-2, P-9: "A refusal by rule version ... records the caller's rule versions (P-9) unless this site knows the caller to be
    // an old instance of the peer." One that names none is not known to be one. In the first history A refuses the request,
    // in the second the answer.
    // Catches: the versions kept only of a message credited to an incarnation, so that no alert tells of the older build
    // that sends none.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_versions_of_a_refused_message_that_names_no_incarnation_are_recorded(bool request)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await b.PullFrom(a);
        Assert.Equal(1, Assert.Single(await a.Read(r => r.Peers(Cancel))).LastReportedRuleVersion);
        await a.Site.Upgrade(Newer, Cancel);
        await b.Site.Upgrade(Older, Cancel);

        var outcome = request
            ? (await b.Site.Pull(DirectSite.SiteA, new Unnamed(new DirectLink(a.Site, DirectSite.SiteB)), Cancel)).Outcome
            : (await a.Site.Pull(DirectSite.SiteB, new Unnamed(new DirectLink(b.Site, DirectSite.SiteA)), Cancel)).Outcome;

        Assert.Equal(ExchangeOutcome.RefusedRuleVersion, outcome);
        var peer = Assert.Single(await a.Read(r => r.Peers(Cancel)));
        Assert.Equal((2, 2), (peer.LastReportedRuleVersion, peer.LastReportedMinimumRuleVersion));
    }

    /// <summary>A link on which no message names the incarnation that sent it.</summary>
    private sealed class Unnamed(IPeerLink inner) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            await inner.Send(Strip(request), cancellationToken) is { } answer ? Strip(answer) : null;

        private static byte[] Strip(byte[] message) => ReplicationMessage.FromBytes(message) switch
        {
            PullRequest asked => (asked with { Reporter = null }).ToBytes(),
            PullAnswer answered => (answered with { Reporter = null }).ToBytes(),
            _ => message,
        };
    }
}
