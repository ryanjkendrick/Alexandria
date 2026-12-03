using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's twelfth round of P0-17, by the numbers of its report and the
// lead's rulings (decision 59).
public sealed class FuzzerRound12Tests
{
    // n134 and c134 (K-4; decision 59): a site fenced by a refusal as deregistered stays fenced until
    // an exchange with that peer completes. The alert follows the peer's last answer; the fence does
    // not. A, on rules 2 with minimum 2, deregisters B, and B's pull is refused as deregistered; A
    // registers B again, and B's pulls are now refused by rule version, which completes nothing: the
    // alert ends, and B stays read-only. When A runs rules B can talk to again, B's next pull
    // completes and the fence lifts.
    [Fact]
    public async Task Finding_n134_a_refusal_by_rule_version_ends_the_alert_but_not_the_fence_of_a_refusal_as_deregistered()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.SetBuild(w.A, Builds.Rules(2, 2));
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.B)).ReadOnly);
        var refused = await w.Act(new CreateProject(w.B, w.Admin, "p10", "web"));
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, refused.Refusal?.ReadOnlyReason);

        await w.SetBuild(w.A, SiteBuild.Current);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

        Assert.Null((await w.Replication(w.B)).ReadOnly);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p12", "docs"));
    }
}
