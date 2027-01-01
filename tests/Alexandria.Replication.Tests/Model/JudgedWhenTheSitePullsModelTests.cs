using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// T-4 (decision 164): the buffer "is judged again in every exchange in which the site pulls, one that is only a handshake included ... A site that is asked judges nothing in its buffer ... Nor does one
// whose pull is refused, by the peer or by the site itself for the rule version". B is the site. These tests run on the model alone, whichever implementation the run selects.
public sealed class JudgedWhenTheSitePullsModelTests
{
    /// <summary>An exchange in which B judges nothing of its buffer.</summary>
    public enum Exchange
    {
        ThePeerPulls,
        ThePeerRefusesItAsDeregistered,
        ThePeerRefusesItForTheRuleVersion,
        TheSiteRefusesItForTheRuleVersion,
    }

    // A's change waits at B, for clock skew until the time has passed, or as unknown until B runs a build that reads it. From then on nothing holds it but that it has not been judged.
    [RuleTheory("T-4", "D-5", "P-9", "K-4")]
    [InlineData(Exchange.ThePeerPulls, true)]
    [InlineData(Exchange.ThePeerPulls, false)]
    [InlineData(Exchange.ThePeerRefusesItAsDeregistered, true)]
    [InlineData(Exchange.ThePeerRefusesItAsDeregistered, false)]
    [InlineData(Exchange.ThePeerRefusesItForTheRuleVersion, true)]
    [InlineData(Exchange.ThePeerRefusesItForTheRuleVersion, false)]
    [InlineData(Exchange.TheSiteRefusesItForTheRuleVersion, true)]
    [InlineData(Exchange.TheSiteRefusesItForTheRuleVersion, false)]
    public async Task T4_what_waits_in_the_buffer_waits_on_until_the_sites_own_pull_is_answered(Exchange exchange, bool forSkew)
    {
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        await w.Settle();
        if (forSkew)
        {
            await w.Skew(w.A, TimeSpan.FromHours(1));
        }
        else
        {
            await w.SetBuild(w.B, Builds.Unknown(EntityKind.Label, OperationKind.Create));
        }

        var waits = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "waits"))).Last();
        (await w.Pull(w.B, w.A)).Got(waits).AssertBuffered(forSkew ? BufferReason.ClockSkew : BufferReason.UnknownOperation, "A's label at B");
        await w.Elapse(TimeSpan.FromHours(2));
        await w.SetBuild(w.B, exchange == Exchange.TheSiteRefusesItForTheRuleVersion ? Builds.Rules(2, 2) : SiteBuild.Current);

        switch (exchange)
        {
            case Exchange.ThePeerPulls:
                (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
                (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
                break;
            case Exchange.ThePeerRefusesItAsDeregistered:
                await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
                (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
                await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
                break;
            case Exchange.ThePeerRefusesItForTheRuleVersion:
                await w.SetBuild(w.A, Builds.Rules(2, 2));
                (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);
                await w.SetBuild(w.A, SiteBuild.Current);
                break;
            default:
                (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);
                await w.SetBuild(w.B, SiteBuild.Current);
                break;
        }

        var after = await w.Replication(w.B);
        Assert.NotNull(after.BufferEntryOf(waits));
        Assert.Equal(waits.Coordinates.Sequence.Value - 1, after.CursorOf(waits.Coordinates.Stream)!.Applied.Value);

        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

        after = await w.Replication(w.B);
        Assert.Null(after.BufferEntryOf(waits));
        Assert.True(after.CursorOf(waits.Coordinates.Stream)!.Applied >= waits.Coordinates.Sequence);
    }
}
