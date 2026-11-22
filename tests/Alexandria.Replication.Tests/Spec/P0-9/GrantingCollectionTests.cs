using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rule R-8 (a collection that grants is rows, not a list), with R-3 for the removed value each
// member row holds.
// Cases: C-067 (R-8, R-3).
public sealed class GrantingCollectionTests
{
    // ---- C-067 -----------------------------------------------------------------------------------

    [CaseTheory("C-067", "R-8", "R-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C067_a_profile_removed_from_a_restricted_projects_allow_list_at_one_site_stays_removed_while_another_is_added_at_the_other(
        bool addLater)
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var first = await CreateChatProfile(w, "first");
        var second = await CreateChatProfile(w, "second");
        await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));
        await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectModelPolicyEntry(project, first, true)));
        await w.Settle();
        await w.Cut(w.A, w.B);

        var (removal, addition) = await RemoveAtAAddAtB(
            w,
            addLater,
            new Relation.ProjectModelPolicyEntry(project, first, false),
            new Relation.ProjectModelPolicyEntry(project, second, true));
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(2, registers.Relations.Values.Count(v => v.Subject == project && v.Row.Kind == EntityKind.ProjectModelPolicyEntry));
            Assert.Equal(new Register<bool>(false, removal.Hlc), Assert.Single(Rows(registers, project, first)).Flag);
            Assert.Equal(new Register<bool>(true, addition.Hlc), Assert.Single(Rows(registers, project, second)).Flag);
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseTheory("C-067", "R-8", "R-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C067_a_principal_removed_from_a_restricted_profile_at_one_site_stays_removed_while_another_is_added_at_the_other(
        bool addLater)
    {
        await using var w = await SpecWorld.TwoSites();
        var profile = await CreateChatProfile(w, "restricted");
        var firstUser = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("First")))).Value;
        var secondUser = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Second")))).Value;
        await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ModelProfileAccess(profile, true)));
        await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ModelProfileAccessEntry(profile, firstUser, true)));
        await w.Settle();
        await w.Cut(w.A, w.B);

        var (removal, addition) = await RemoveAtAAddAtB(
            w,
            addLater,
            new Relation.ModelProfileAccessEntry(profile, firstUser, false),
            new Relation.ModelProfileAccessEntry(profile, secondUser, true));
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(2, registers.Relations.Values.Count(v => v.Subject == profile && v.Row.Kind == EntityKind.ModelProfileAccessEntry));
            Assert.Equal(new Register<bool>(false, removal.Hlc), Assert.Single(Rows(registers, profile, firstUser)).Flag);
            Assert.Equal(new Register<bool>(true, addition.Hlc), Assert.Single(Rows(registers, profile, secondUser)).Flag);
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- C-067: rule test of R-8 over the other granting collections -----------------------------

    [CaseTheory("C-067", "R-8", "R-3")]
    [InlineData("the members of a project")]
    [InlineData("the members of a group")]
    [InlineData("the holders of a role")]
    public async Task C067_a_member_removed_at_one_site_stays_removed_when_another_member_is_added_later_at_the_other(string collection)
    {
        await using var w = await SpecWorld.TwoSites();
        var firstUser = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("First")))).Value;
        var secondUser = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Second")))).Value;
        Func<EntityRef, bool, Relation> member;
        Func<RegisterState, EntityRef, RelationView> rowOf;
        Func<RelationView, bool> isGranted;
        switch (collection)
        {
            case "the members of a project":
                var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
                member = (user, on) => new Relation.ProjectMembership(project, user, on ? ProjectRole.Editor : ProjectRole.None);
                rowOf = (r, user) => Assert.Single(Rows(r, project, user));
                isGranted = v => v.Role?.Value != ProjectRole.None;
                break;
            case "the members of a group":
                var group = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalGroup("Group")))).Value;
                member = (user, on) => new Relation.LocalGroupMembership(group, user, on);
                rowOf = (r, user) => Assert.Single(Rows(r, group, user));
                isGranted = v => v.Flag?.Value == true;
                break;
            default:
                member = (user, on) => new Relation.RoleAssignment(user, SystemRole.ProjectCreator, !on);
                rowOf = (r, user) => Assert.Single(r.Relations.Values, v => v.Subject == user && v.SystemRole == SystemRole.ProjectCreator);
                isGranted = v => v.Flag?.Value == false;
                break;
        }

        await w.ActAssertCommitted(new SetMember(w.A, w.Admin, member(firstUser, true)));
        await w.Settle();
        await w.Cut(w.A, w.B);

        var removal = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, member(firstUser, false)))).Changes[0];
        await w.Elapse(TimeSpan.FromSeconds(1));
        var addition = (await w.ActAssertCommitted(new SetMember(w.B, w.Admin, member(secondUser, true)))).Changes[0];
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            var removed = rowOf(registers, firstUser);
            Assert.False(isGranted(removed), $"R-8: {collection} lost the first user at A, and B's later addition of another must not bring it back, at {site}.");
            Assert.Equal(removal.Hlc, removed.Role?.Hlc ?? removed.Flag?.Hlc);
            Assert.True(isGranted(rowOf(registers, secondUser)), $"R-8: the user added at B belongs to {collection} at {site}.");
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    private static async Task<EntityRef> CreateChatProfile(SpecWorld w, string name) =>
        (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec(name, ModelRole.Chat, ModelBackend.Builtin, "chat-model-" + name)))).Value;

    private static async Task<(ChangeRef Removal, ChangeRef Addition)> RemoveAtAAddAtB(
        SpecWorld w, bool addLater, Relation removal, Relation addition)
    {
        if (addLater)
        {
            var removed = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, removal))).Changes[0];
            await w.Elapse(TimeSpan.FromSeconds(1));
            var added = (await w.ActAssertCommitted(new SetMember(w.B, w.Admin, addition))).Changes[0];
            return (removed, added);
        }

        var addedFirst = (await w.ActAssertCommitted(new SetMember(w.B, w.Admin, addition))).Changes[0];
        await w.Elapse(TimeSpan.FromSeconds(1));
        var removedLater = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, removal))).Changes[0];
        return (removedLater, addedFirst);
    }

    private static IReadOnlyList<RelationView> Rows(RegisterState registers, EntityRef subject, EntityRef obj) =>
        [.. registers.Relations.Values.Where(v => v.Subject == subject && v.Object == obj)];
}
