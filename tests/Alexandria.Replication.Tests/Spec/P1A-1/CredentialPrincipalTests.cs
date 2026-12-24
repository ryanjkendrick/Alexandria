using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Whom a credential belongs to (decision 124; data-model.md, LocalCredential): a principal that is a user. A
// group signs in nowhere. The subject is not pending: the product has refused it since phase 0.
public sealed class CredentialPrincipalTests
{
    public static TheoryData<bool, string> Writes
    {
        get
        {
            var writes = new TheoryData<bool, string>();
            foreach (var local in new[] { true, false })
            {
                foreach (var edits in new[] { "a password", "a flag alone", "everything" })
                {
                    writes.Add(local, edits);
                }
            }

            return writes;
        }
    }

    // The user beside the group shows that it is the group that is refused, and not the write.
    [SubjectTheory(Subjects.CredentialHeld, "R-2", "124")]
    [MemberData(nameof(Writes))]
    public async Task A_credential_set_on_a_group_is_refused_as_invalid_and_writes_nothing_and_on_a_user_it_is_written(bool local, string edits)
    {
        await using var w = await SpecWorld.TwoSites();
        var group = await Create(w, w.A, local ? new PrincipalSpec.LocalGroup("Group") : Group("group-1"));
        var user = await Create(w, w.A, local ? new PrincipalSpec.LocalUser("User") : User("user-1"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            await AssertRefusedWithNothingWritten(w, site, Credential(site, w.Admin, group, edits));
        }

        Assert.Single((await w.ActAssertCommitted(Credential(w.A, w.Admin, user, edits))).Changes);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var credentials = (await w.Registers(site)).Credentials;
            Assert.True(credentials.ContainsKey(user.Id), $"The user's credential was expected at {site}.");
            Assert.False(credentials.ContainsKey(group.Id), $"The group has a credential at {site}.");
        }
    }

    // N-2 at one site: the second creation finds the row and writes what differs of its registers, of which the
    // kind is none, so the principal stays what it was created as.
    [SubjectTheory(Subjects.CredentialHeld, "N-2", "124")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_directorys_group_and_user_of_one_external_identifier_take_a_credential_by_what_was_created_first(bool groupFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var principal = await Create(w, w.A, groupFirst ? Group("shared") : User("shared"));
        Assert.Equal(principal, await Create(w, w.A, groupFirst ? User("shared") : Group("shared")));

        await AssertTakesACredentialOnlyIfAUser(w, w.A, principal, isGroup: groupFirst);
    }

    // N-2 at two sites apart: the kind follows the creation from the lowest site identifier, at both sites.
    [SubjectTheory(Subjects.CredentialHeld, "N-2", "124")]
    [InlineData("A", true)]
    [InlineData("A", false)]
    [InlineData("B", true)]
    [InlineData("B", false)]
    public async Task A_directorys_group_and_user_created_at_two_sites_take_a_credential_by_the_kind_of_the_lowest_sites_creation(string lowerSite, bool groupAtLower)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var (lower, higher) = lowerSite == "A" ? (w.A, w.B) : (w.B, w.A);
        await w.Cut(w.A, w.B);
        var principal = await Create(w, lower, groupAtLower ? Group("shared") : User("shared"));
        Assert.Equal(principal, await Create(w, higher, groupAtLower ? User("shared") : Group("shared")));

        // Apart, the site that has it as a group refuses already, whatever it is at the other.
        var ofGroup = groupAtLower ? lower : higher;
        await AssertRefusedWithNothingWritten(w, ofGroup, Credential(ofGroup, w.Admin, principal, "a password"));

        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { higher, lower })
        {
            await AssertTakesACredentialOnlyIfAUser(w, site, principal, groupAtLower);
        }
    }

    private static async Task AssertTakesACredentialOnlyIfAUser(SpecWorld w, SiteRef site, EntityRef principal, bool isGroup)
    {
        Assert.Equal(isGroup ? PrincipalKind.Group : PrincipalKind.User, (await w.Registers(site)).Principals[principal.Id].Kind);
        var write = Credential(site, w.Admin, principal, "a password");
        if (isGroup)
        {
            await AssertRefusedWithNothingWritten(w, site, write);
        }
        else
        {
            await w.ActAssertCommitted(write);
            Assert.True((await w.Registers(site)).Credentials.ContainsKey(principal.Id));
        }
    }

    private static async Task AssertRefusedWithNothingWritten(SpecWorld w, SiteRef site, SetCredential write)
    {
        var (registers, log) = (await w.Registers(site), await w.Log(site));

        (await w.Act(write)).AssertRefused(RefusalKind.Invalid);

        Assert.Equal(registers, await w.Registers(site));
        Assert.Equal(log, await w.Log(site));
        Assert.False((await w.Registers(site)).Credentials.ContainsKey(write.Principal.Id));
    }

    private static async Task<EntityRef> Create(SpecWorld w, SiteRef site, PrincipalSpec principal) =>
        (await w.ActAssertCommitted(new CreatePrincipal(site, w.Admin, principal))).Value;

    private static PrincipalSpec Group(string externalId) => new PrincipalSpec.DirectoryGroup("directory", "example.test", externalId, "Name");

    private static PrincipalSpec User(string externalId) => new PrincipalSpec.DirectoryUser("directory", "example.test", externalId, "Name");

    private static SetCredential Credential(SiteRef site, EntityRef actor, EntityRef principal, string edits) => edits switch
    {
        "a password" => new SetCredential(site, actor, principal) { Password = "a-test-value-only" },
        "a flag alone" => new SetCredential(site, actor, principal) { IsEnabled = false },
        _ => new SetCredential(site, actor, principal) { Password = "a-test-value-only", IsEnabled = true, IsBreakGlass = true, MustChangePassword = true },
    };
}
