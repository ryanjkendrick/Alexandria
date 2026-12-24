using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// Whom a credential belongs to, in the model (decision 124): what the contract's tests leave to the model's own. These run on the model alone, whichever implementation the
// run selects.
public sealed class CredentialPrincipalModelTests
{
    // The refusal is of a local write only. While apart, the lower site creates a directory's group and the higher one a user of the same external identifier, one principal
    // (N-2), and the higher site sets a credential on it, a user there. The site that has the principal as a group applies the received credential as any other change (D-8);
    // the principal settles as the group at both, and the credential stays at both as it was written. A local write is then refused at both, whatever the credential holds.
    [RuleTheory("N-2", "D-8", "R-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_credential_written_while_its_principal_was_a_user_is_applied_and_stays_where_the_principal_is_a_group(bool deliveredToTheGroupsSiteFirst)
    {
        await using var w = await ModelWorld();
        await w.Settle();
        await w.Cut(w.A, w.B);
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.DirectoryGroup("directory", "example.test", "shared", "Name")))).Value;
        Assert.Equal(principal, (await w.ActAssertCommitted(new CreatePrincipal(w.B, w.Admin, new PrincipalSpec.DirectoryUser("directory", "example.test", "shared", "Name")))).Value);
        var write = Assert.Single((await w.ActAssertCommitted(new SetCredential(w.B, w.Admin, principal) { Password = "a-test-value-only", SignInName = "reader" })).Changes);
        var written = (await w.Registers(w.B)).Credentials[principal.Id];

        await w.Heal(w.A, w.B);
        await (deliveredToTheGroupsSiteFirst ? w.Pull(w.A, w.B) : w.Pull(w.B, w.A));
        await w.Settle();

        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.A, write))?.Kind);
        foreach (var site in new[] { w.A, w.B })
        {
            (await w.Act(new SetCredential(site, w.Admin, principal) { IsEnabled = false })).AssertRefused(RefusalKind.Invalid);
            (await w.Act(new SetCredential(site, w.Admin, principal))).AssertRefused(RefusalKind.Invalid);

            var rows = await w.Registers(site);
            Assert.Equal(PrincipalKind.Group, rows.Principals[principal.Id].Kind);
            Assert.Equal(written, rows.Credentials[principal.Id]);
        }
    }

    /// <summary>A world on the model whose site A has the lower identifier, so that its creation settles the principal's kind (N-2).</summary>
    private static async Task<SpecWorld> ModelWorld()
    {
        var spec = WorldSpec.TwoSites with
        {
            Sites = new ValueList<SiteSpec>([new SiteSpec("A") { Id = SpecWorld.LowSiteId }, new SiteSpec("B") { Id = SpecWorld.HighSiteId }]),
        };
        return SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec, TestContext.Current.CancellationToken));
    }
}
