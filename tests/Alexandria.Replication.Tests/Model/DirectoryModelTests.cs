using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// Rule N-2 (a directory principal has an identifier derived from what it is; created again where the
// site already holds the row, it writes what differs and nothing else: nothing where nothing
// differs, an update of the register that differs where something does) with R-1 (the register
// takes the write with the highest HLC at both sites).
public sealed class DirectoryModelTests
{
    [RuleFact("N-2", "R-1")]
    public async Task N2_a_directory_principal_created_again_with_another_display_name_is_an_update_and_with_the_same_one_writes_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var spec = new PrincipalSpec.DirectoryUser("idp", "realm", "external-1", "First");
        var created = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, spec));
        Assert.Equal(OperationKind.Create, (await w.StoredChange(w.A, created.Last()))!.Envelope.Operation);

        var same = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, spec));
        Assert.Equal(created.Value, same.Value);
        Assert.Empty(same.Changes);

        var renamed = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, spec with { DisplayName = "Second" }));

        Assert.Equal(created.Value, renamed.Value);
        var update = Assert.Single(renamed.Changes);
        var stored = (await w.StoredChange(w.A, update))!.Envelope;
        Assert.Equal(OperationKind.Update, stored.Operation);
        Assert.Equal(EntityKind.Principal, stored.EntityType);
        Assert.Equal(new Register<string>("Second", update.Hlc), (await w.Registers(w.A)).Principals[created.Value.Id].DisplayName);
        await w.Settle();
        Assert.Equal(new Register<string>("Second", update.Hlc), (await w.Registers(w.B)).Principals[created.Value.Id].DisplayName);
        await w.AssertFreshOk(w.A, w.B);
    }
}
