using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// Decision 130 at the product: what the payload of a creation says of a register it was given no value for, and
// where a value that is given is one though it is none.
public sealed class CreatedRegistersTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // R-2: "A value that is given is written, also where it equals the default." No default profile, said in so many
    // words, is a value of its register, unlike no sign-in name (P-10).
    // Catches: a null taken for "not given" where the edit gave it.
    [Fact]
    public async Task A_default_profile_given_as_none_is_a_value_of_a_policys_creation()
    {
        await using var a = await DirectSite.Create();
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        var project = (await a.Site.CreateProject(admin, "docs", "Documents", Cancel)).AssertCommitted();

        var created = await a.Site.SetProjectPolicy(admin, project.Id, null, new FieldValue<EntityId?>(null), Cancel);

        var row = await a.Read(r => r.Find<ProjectModelPolicyRow>(project.Id, Cancel));
        Assert.Equal([KeyValuePair.Create(nameof(ProjectModelPolicyRow.DefaultProfileId), created.Changes[0].Hlc)], row!.FieldHlcs);
        Assert.Null(row.DefaultProfileId);
        Assert.False(row.IsRestricted);
        Assert.Equal(created.Changes[0].Hlc, row.UpdatedHlc);
    }

    // R-2: the payload says nothing of a register it was given no value for, so that no reader can take a default for
    // a choice. Catches: a default written in the payload and left out of the row's clocks at the origin alone.
    [Fact]
    public async Task The_payload_of_a_credentials_creation_names_only_what_was_given()
    {
        await using var a = await DirectSite.Create();
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        var user = (await a.Site.CreatePrincipal(admin, new PrincipalRequest(PrincipalKind.User, "One"), Cancel)).AssertCommitted();

        var created = await a.Site.SetCredential(admin, user.Id, new CredentialEdit(null, new FieldValue<bool>(false), null, null), Cancel);

        var change = await a.Read(r => r.ChangeById(created.Changes[0].Id, Cancel));
        Assert.Equal(new LocalCredentialPayload(null, new FieldValue<bool>(false), null, null, null), CoreJson.Deserialize<LocalCredentialPayload>(change!.Payload!));
    }

    // R-2 speaks of a row that another site can also create. A local principal is made at one site alone, and says that
    // it is not disabled. Catches: the flag of a local principal left unwritten with a directory's.
    [Fact]
    public async Task A_local_principals_creation_writes_that_it_is_not_disabled()
    {
        await using var a = await DirectSite.Create();
        var admin = (await a.Site.Initialise(Cancel)).Administrator;

        var user = (await a.Site.CreatePrincipal(admin, new PrincipalRequest(PrincipalKind.User, "One"), Cancel)).AssertCommitted();

        Assert.Contains(nameof(PrincipalRow.IsDisabled), (await a.Read(r => r.Find<PrincipalRow>(user.Id, Cancel)))!.FieldHlcs.Keys);
    }
}
