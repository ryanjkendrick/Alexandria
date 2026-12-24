using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// The sign-in name's register in the model (P-10; decision 108): what the contract's tests of package P1A-1 leave to the model's own. These run on the model alone,
// whichever implementation the run selects.
public sealed class SignInNameModelTests
{
    // "SignInName is empty where nobody signs in to the account by a name" (data-model.md, LocalCredential), and each field is a register of its own (R-2): a credential
    // created without a name holds the empty register its creation wrote, as it holds its other defaults; so does the one an initialisation creates.
    [RuleFact("P-10", "R-2")]
    public async Task A_credential_created_without_a_name_holds_an_empty_register_of_its_creation_at_both_sites()
    {
        await using var w = await ModelWorld();
        var account = await Account(w, "One");
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var credentials = (await w.Registers(site)).Credentials;
            foreach (var id in new[] { account.Id, w.Admin.Id })
            {
                var name = credentials[id].SignInName;
                Assert.True(name is not null, "The credential has no register for a sign-in name.");
                Assert.Equal((null, credentials[id].IsBreakGlass.Hlc), (name.Value.Value, name.Value.Hlc));
            }
        }
    }

    // P-10: the letters, digits and signs of a name are ASCII, before the lower-case form is taken: the Kelvin sign's lower-case form is the letter k.
    [RuleTheory("P-10")]
    [InlineData("\u212Aelvin")]
    [InlineData("\uFF41bc")]
    [InlineData("\u0661")]
    [InlineData("reader\n")]
    public async Task A_name_with_a_character_outside_the_form_is_refused(string name)
    {
        await using var w = await ModelWorld();
        var account = await Account(w, "One");

        (await w.Act(new SetCredential(w.A, w.Admin, account) { SignInName = name })).AssertRefused(RefusalKind.Invalid);
    }

    // "A local write of a name that another credential held at the site already holds is refused as invalid" (P-10), the write that would create the credential included: it
    // leaves no credential behind.
    [RuleFact("P-10")]
    public async Task A_creation_with_a_name_another_credential_holds_is_refused_and_creates_nothing()
    {
        await using var w = await ModelWorld();
        var one = await Account(w, "One");
        await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, one) { SignInName = "reader" });
        var two = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Two")))).Value;

        (await w.Act(new SetCredential(w.A, w.Admin, two) { Password = "a-test-value-only", SignInName = "Reader" })).AssertRefused(RefusalKind.Invalid);

        Assert.False((await w.Registers(w.A)).Credentials.ContainsKey(two.Id));
    }

    // "A local write of the name a credential already holds writes nothing" (P-10), whichever of the two that hold it the name belongs to: not refused, and nothing logged.
    [RuleTheory("P-10")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_name_two_credentials_hold_is_written_again_to_either_of_them_and_nothing_is_written(bool toTheOneItBelongsTo)
    {
        await using var w = await ModelWorld();
        var one = await Account(w, "One");
        var two = await Account(w, "Two");
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, one) { SignInName = "reader" });
        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.ActAssertCommitted(new SetCredential(w.B, w.Admin, two) { SignInName = "reader" });
        await w.Heal(w.A, w.B);
        await w.Settle();
        var before = (await w.Registers(w.A)).Credentials;
        Assert.Equal(("reader", "reader"), (before[one.Id].SignInName?.Value, before[two.Id].SignInName?.Value));

        var again = await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, toTheOneItBelongsTo ? one : two) { SignInName = "READER" });

        Assert.Empty(again.Changes);
        Assert.Equal(before, (await w.Registers(w.A)).Credentials);
    }

    // "A write of no name over no name writes nothing" (decision 123): nothing is logged, and beside another field the change holds no name, so the name given at the other
    // site, though earlier, stands.
    [RuleFact("P-10", "R-1")]
    public async Task No_name_written_over_no_name_logs_nothing_and_is_in_no_change()
    {
        await using var w = await ModelWorld();
        var account = await Account(w, "One");
        await w.Settle();
        var logged = (await w.Log(w.B)).Changes.Count;
        await w.Cut(w.A, w.B);
        var given = (await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, account) { SignInName = "reader" })).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));

        Assert.Empty((await w.ActAssertCommitted(new SetCredential(w.B, w.Admin, account) { SignInName = Edit<string?>.To(null) })).Changes);
        Assert.Equal(logged, (await w.Log(w.B)).Changes.Count);
        var beside = (await w.ActAssertCommitted(new SetCredential(w.B, w.Admin, account) { SignInName = Edit<string?>.To(null), IsEnabled = false })).Last();
        Assert.DoesNotContain("SignInName", (await w.StoredChange(w.B, beside))!.Envelope.Payload!, StringComparison.Ordinal);

        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var credential = (await w.Registers(site)).Credentials[account.Id];
            Assert.Equal(("reader", given.Hlc, beside.Hlc), (credential.SignInName!.Value.Value, credential.SignInName.Value.Hlc, credential.IsEnabled.Hlc));
        }
    }

    // The write that creates the credential is no such write: it creates it, with the empty register every creation without a name has.
    [RuleFact("P-10", "N-2")]
    public async Task A_creation_with_no_name_given_creates_the_credential()
    {
        await using var w = await ModelWorld();
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("One")))).Value;

        var created = Assert.Single((await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, principal) { SignInName = Edit<string?>.To(null) })).Changes);

        Assert.Equal(new Register<string?>(null, created.Hlc), (await w.Registers(w.A)).Credentials[principal.Id].SignInName);
    }

    // "Replayed when it is an update whose HLC a field it writes already holds, the same write arriving again (R-1, D-7)" (the contract on DeliveredChange): the name's
    // register is one of the fields.
    [RuleFact("D-7", "R-1")]
    public async Task A_copy_of_a_write_of_a_name_whose_hlc_the_register_holds_is_replayed()
    {
        await using var w = await ModelWorld();
        var account = await Account(w, "One");
        var write = (await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, account) { SignInName = "reader" })).Last();
        await w.Settle();

        var copy = Assert.Single((await w.DeliverForged(w.B, write, new Forgery.OtherCoordinates())).Delivered);

        Assert.Equal(DispositionKind.Replayed, copy.Disposition?.Kind);
    }

    private static async Task<EntityRef> Account(SpecWorld w, string displayName)
    {
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser(displayName)))).Value;
        await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, principal) { Password = "a-test-value-only" });
        return principal;
    }

    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
