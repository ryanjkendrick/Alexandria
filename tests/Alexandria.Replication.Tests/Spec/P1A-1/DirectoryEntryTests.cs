using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// What R-2 says of a directory's entry at a site that holds the principal, where C-173 does not say it (decision 140): the
// name and the flag are written in one update, each only where it differs, and what the entry does not say is left alone.
public sealed class DirectoryEntryTests
{
    // The held principal is disabled and named "One".
    // Catches: silence of the flag read as "not disabled", which enables an account the directory had disabled; a register
    // written that is as the entry says, whose later HLC then beats a write of the other site; two updates for one entry.
    [SubjectTheory(Subjects.DirectoryEntry, "R-2", "N-2", "140")]
    [InlineData("One", null, false, false)]
    [InlineData("Two", null, true, false)]
    [InlineData("One", true, false, false)]
    [InlineData("Two", true, true, false)]
    [InlineData("One", false, false, true)]
    [InlineData("Two", false, true, true)]
    public async Task An_entry_writes_what_it_says_and_differs_in_one_update_and_nothing_else(string name, bool? disabled, bool writesName, bool writesFlag)
    {
        await using var w = await SpecWorld.TwoSites();
        var created = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, Entry("One", true)));
        await w.Settle();
        var before = (await w.Registers(w.B)).Principals[created.Value.Id];

        var changes = (await w.ActAssertCommitted(new CreatePrincipal(w.B, w.Admin, Entry(name, disabled)))).Changes;

        var after = (await w.Registers(w.B)).Principals[created.Value.Id];
        if (!writesName && !writesFlag)
        {
            Assert.Empty(changes);
            Assert.Equal(before, after);
            return;
        }

        var update = Assert.Single(changes);
        Assert.Equal(new ChangeType(EntityKind.Principal, OperationKind.Update), (await w.StoredChange(w.B, update))!.Envelope.Type);
        Assert.Equal(writesName ? new Register<string>(name, update.Hlc) : before.DisplayName, after.DisplayName);
        Assert.Equal(writesFlag ? new Register<bool>(disabled!.Value, update.Hlc) : before.IsDisabled, after.IsDisabled);
        await w.Settle();
        Assert.Equal(after, (await w.Registers(w.A)).Principals[created.Value.Id]);
    }

    // Nobody has written the flag of the held principal, so it reads as "not disabled" and has no HLC.
    // Catches: a default written because it has no HLC, or because the name is written beside it.
    [SubjectTheory(Subjects.DirectoryEntry, "R-2", "N-2", "140")]
    [InlineData("One")]
    [InlineData("Two")]
    public async Task An_entry_that_is_not_disabled_leaves_a_flag_unwritten_that_nobody_wrote(string name)
    {
        await using var w = await SpecWorld.TwoSites();
        var created = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, Entry("One", null)));
        await w.Settle();

        var changes = (await w.ActAssertCommitted(new CreatePrincipal(w.B, w.Admin, Entry(name, false)))).Changes;

        Assert.Equal(name == "One" ? 0 : 1, changes.Count);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var row = (await w.Registers(site)).Principals[created.Value.Id];
            Assert.Equal(name, row.DisplayName.Value);
            Assert.Equal(new ValueSet<string>([UnwrittenRegisters.IsDisabled]), row.Unwritten);
        }
    }

    private static PrincipalSpec Entry(string name, bool? disabled)
    {
        var entry = new PrincipalSpec.DirectoryUser("directory", "example.test", "external-1", name);
        return disabled is { } says ? entry with { IsDisabled = says } : entry;
    }
}
