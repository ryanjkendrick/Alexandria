using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// The register LocalCredential.SignInName (P-10; decision 108): its form, what a local write of a name is
// refused for, and that it converges, is seeded and is backed up as the credential's other registers are.
// To whom a name belongs is computed where it is read, by the sign-in of P1A-4; here it is computed from the
// registers by the words of the rule, which is what the sites must agree in. These tests go through the
// contract, so the reference model answers them too once it has the register.
public sealed class SignInNameTests
{
    // ---- C-149: what the registers hold of it ---------------------------------------------------------

    // Closed by P1A-4, which computes the holder in the product, refuses the other's sign-in and reports it.
    [CaseTheory("C-149", "P-10", "R-2", "D-8", Phase = "1A")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task C149_one_name_given_at_two_sites_apart_stands_on_both_rows_and_both_sites_hold_the_registers_its_holder_is_computed_from(
        bool nameAtAFirst, bool deliveredToAFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var one = await Account(w, w.A, "One");
        var two = await Account(w, w.A, "Two");
        await w.Settle();
        await w.Cut(w.A, w.B);
        if (nameAtAFirst)
        {
            await Name(w, w.A, one, "reader");
            await w.Elapse(TimeSpan.FromSeconds(1));
            await Name(w, w.B, two, "reader");
        }
        else
        {
            await Name(w, w.B, two, "reader");
            await w.Elapse(TimeSpan.FromSeconds(1));
            await Name(w, w.A, one, "reader");
        }

        var (holder, other) = nameAtAFirst ? (one, two) : (two, one);
        await w.Heal(w.A, w.B);
        await (deliveredToAFirst ? w.Pull(w.A, w.B) : w.Pull(w.B, w.A));
        await w.Settle();
        await AssertHolders(w, ("reader", holder));

        // The holder keeps the name while it is disabled, and when it is given its own name again.
        await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, holder) { IsEnabled = false });
        Assert.Empty((await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, holder) { SignInName = "Reader" })).Changes);
        await w.Settle();
        await AssertHolders(w, ("reader", holder));

        await Name(w, w.B, other, "second");
        await w.Settle();
        await AssertHolders(w, ("reader", holder), ("second", other));
    }

    // ---- The form of a name ---------------------------------------------------------------------------

    public static TheoryData<string> Refused => new(
        "", " ", "two words", "name@realm", "realm\\name", "café", "na/me", "name\n", new string('a', 65),
        "0a000000-0000-4000-8000-0000000000ea", "0A000000-0000-4000-8000-0000000000EA", "0a000000000040008000000000000ea0");

    public static TheoryData<string, string> Accepted => new()
    {
        { "a", "a" },
        { "First.Last-2_x", "first.last-2_x" },
        { "0a000000", "0a000000" },
        { new string('Z', 64), new string('z', 64) },

        // As long as a UUID and not one: the last is no hexadecimal digit.
        { "0a00000000004000800000000000000g", "0a00000000004000800000000000000g" },
    };

    [SubjectTheory(Subjects.SignInName, "P-10", "108")]
    [MemberData(nameof(Accepted))]
    public async Task A_name_is_stored_in_lower_case(string name, string stored)
    {
        await using var w = await SpecWorld.TwoSites();
        var account = await Account(w, w.A, "One");

        await Name(w, w.A, account, name);
        await w.Settle();

        Assert.Equal(stored, await NameAt(w, w.A, account));
        Assert.Equal(stored, await NameAt(w, w.B, account));
    }

    [SubjectTheory(Subjects.SignInName, "P-10", "108")]
    [MemberData(nameof(Refused))]
    public async Task A_name_of_another_form_is_refused_as_invalid(string name)
    {
        await using var w = await SpecWorld.TwoSites();
        var account = await Account(w, w.A, "One");
        await Name(w, w.A, account, "before");

        (await w.Act(new SetCredential(w.A, w.Admin, account) { SignInName = name })).AssertRefused(RefusalKind.Invalid);

        Assert.Equal("before", await NameAt(w, w.A, account));
    }

    // ---- Whose name it is, to a local write ------------------------------------------------------------

    [SubjectTheory(Subjects.SignInName, "P-10", "108")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_name_another_credential_here_holds_is_refused_as_invalid_whether_that_one_is_enabled_or_not(bool enabled)
    {
        await using var w = await SpecWorld.TwoSites();
        var one = await Account(w, w.A, "One");
        var two = await Account(w, w.A, "Two");
        await Name(w, w.A, one, "reader");
        await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, one) { IsEnabled = enabled });
        await w.Settle();

        (await w.Act(new SetCredential(w.A, w.Admin, two) { SignInName = "READER" })).AssertRefused(RefusalKind.Invalid);

        // At the other site too, which holds the row by replication.
        (await w.Act(new SetCredential(w.B, w.Admin, two) { SignInName = "reader" })).AssertRefused(RefusalKind.Invalid);
        Assert.Null(await NameAt(w, w.A, two));
    }

    // "Whichever of them the name belongs to": the one that shares it keeps a third from it as the holder does.
    [SubjectFact(Subjects.SignInName, "P-10", "D-8", "108")]
    public async Task A_name_two_credentials_hold_is_free_only_when_both_have_given_it_up()
    {
        await using var w = await SpecWorld.TwoSites();
        var one = await Account(w, w.A, "One");
        var two = await Account(w, w.A, "Two");
        var three = await Account(w, w.A, "Three");
        await w.Settle();
        await w.Cut(w.A, w.B);
        await Name(w, w.A, one, "reader");
        await Name(w, w.B, two, "reader");
        await w.Heal(w.A, w.B);
        await w.Settle();

        await Name(w, w.A, one, null);
        (await w.Act(new SetCredential(w.A, w.Admin, three) { SignInName = "reader" })).AssertRefused(RefusalKind.Invalid);
        await Name(w, w.A, two, null);
        await Name(w, w.A, three, "reader");
        await w.Settle();

        Assert.Equal((null, null, "reader"), (await NameAt(w, w.B, one), await NameAt(w, w.B, two), await NameAt(w, w.B, three)));
    }

    [SubjectTheory(Subjects.SignInName, "P-10", "108")]
    [InlineData("reader")]
    [InlineData("READER")]
    public async Task A_write_of_the_name_the_account_already_has_writes_nothing(string again)
    {
        await using var w = await SpecWorld.TwoSites();
        var account = await Account(w, w.A, "One");
        await Name(w, w.A, account, "reader");
        Assert.Equal("reader", await NameAt(w, w.A, account));
        var before = (await w.Registers(w.A)).Credentials[account.Id].SignInName;
        await w.Elapse(TimeSpan.FromSeconds(1));

        Assert.Empty((await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, account) { SignInName = again })).Changes);
        Assert.Equal(before, (await w.Registers(w.A)).Credentials[account.Id].SignInName);

        // With another field beside it, that field is written and the name keeps its HLC.
        await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, account) { SignInName = again, MustChangePassword = true });
        Assert.Equal(before, (await w.Registers(w.A)).Credentials[account.Id].SignInName);
    }

    // ---- The register ---------------------------------------------------------------------------------

    // LocalCredential.Create and .Update both carry it.
    [SubjectTheory(Subjects.SignInName, "R-2", "N-2", "108")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_name_travels_with_the_change_that_creates_the_credential_and_with_one_that_updates_it(bool withTheFirstWrite)
    {
        await using var w = await SpecWorld.TwoSites();
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("One")))).Value;
        if (withTheFirstWrite)
        {
            await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, principal) { Password = "a-test-value-only", IsEnabled = true, SignInName = "reader" });
        }
        else
        {
            await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, principal) { Password = "a-test-value-only", IsEnabled = true });
            await Name(w, w.A, principal, "reader");
        }

        await w.Settle();

        Assert.Equal("reader", await NameAt(w, w.B, principal));
        Assert.Equal((await w.Registers(w.A)).Credentials[principal.Id], (await w.Registers(w.B)).Credentials[principal.Id]);
    }

    // R-2: each register has its own HLC, so a name given at one site and a password set at the other both hold.
    [SubjectFact(Subjects.SignInName, "R-1", "R-2", "108")]
    public async Task A_name_given_at_one_site_and_a_password_set_at_the_other_both_hold()
    {
        await using var w = await SpecWorld.TwoSites();
        var account = await Account(w, w.A, "One");
        await w.Settle();
        await w.Cut(w.A, w.B);
        await Name(w, w.A, account, "reader");
        await w.Elapse(TimeSpan.FromSeconds(1));
        var password = (await w.ActAssertCommitted(new SetCredential(w.B, w.Admin, account) { Password = "another-test-value" })).Last();
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var credential = (await w.Registers(site)).Credentials[account.Id];
            Assert.Equal(("reader", password.Hlc), (credential.SignInName!.Value.Value, credential.PasswordHash.Hlc));
        }
    }

    // "A seed and a backup carry it; a restore resets nothing of it."
    [SubjectFact(Subjects.SignInName, "I-9", "108")]
    public async Task A_seed_and_a_restored_backup_hold_the_name()
    {
        await using var w = await SpecWorld.TwoSites();
        var account = await Account(w, w.A, "One");
        await Name(w, w.A, account, "reader");
        Assert.Equal("reader", await NameAt(w, w.A, account));
        var name = (await w.Registers(w.A)).Credentials[account.Id].SignInName;
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        var seeded = await w.SeedFrom(restored.Instance, w.B);

        Assert.Equal(name, (await w.Registers(restored.Instance)).Credentials[account.Id].SignInName);
        Assert.Equal(name, (await w.Registers(seeded.Instance)).Credentials[account.Id].SignInName);
    }

    private static async Task<EntityRef> Account(SpecWorld w, SiteRef site, string displayName)
    {
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(site, w.Admin, new PrincipalSpec.LocalUser(displayName)))).Value;
        await w.ActAssertCommitted(new SetCredential(site, w.Admin, principal) { Password = "a-test-value-only", IsEnabled = true });
        return principal;
    }

    private static Task Name(SpecWorld w, SiteRef site, EntityRef account, string? name) =>
        w.ActAssertCommitted(new SetCredential(site, w.Admin, account) { SignInName = Edit<string?>.To(name) });

    private static async Task<string?> NameAt(SpecWorld w, SiteRef site, EntityRef account)
    {
        var register = (await w.Registers(site)).Credentials[account.Id].SignInName;
        Assert.True(register is not null, "The credential has no register for a sign-in name.");
        return register.Value.Value;
    }

    // P-10: the credential whose register holds the name with the lowest HLC, ties by lowest principal id.
    private static async Task AssertHolders(SpecWorld w, params (string Name, EntityRef Holder)[] expected)
    {
        var atA = (await w.Registers(w.A)).Credentials;
        Assert.Equal(atA, (await w.Registers(w.B)).Credentials);
        foreach (var (name, holder) in expected)
        {
            var lowest = atA.Where(c => c.Value.SignInName?.Value == name).OrderBy(c => c.Value.SignInName!.Value.Hlc).ThenBy(c => c.Key).First();
            Assert.Equal(holder.Id, lowest.Key);
        }
    }
}
