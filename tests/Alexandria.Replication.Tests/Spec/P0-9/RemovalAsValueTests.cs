using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rule R-3 (removal is a value, not an absence; one row per relation, derived from what it
// relates), with R-1 where a removal meets a concurrent write, and N-2 where two sites create the
// same relation row.
// Cases: C-014 (R-1, R-3), C-015 (R-3), C-066 (R-3, N-2).
public sealed class RemovalAsValueTests
{
    // ---- C-014 -----------------------------------------------------------------------------------

    [CaseTheory("C-014", "R-1", "R-3")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task C014_a_member_removed_at_one_site_and_re_added_at_the_other_has_one_row_holding_the_value_with_the_higher_hlc(
        bool removalLater, bool aPullsFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Member")))).Value;
        var row = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, user, ProjectRole.Editor)))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        WriteOutcome<EntityRef> readd;
        WriteOutcome<EntityRef> removal;
        if (removalLater)
        {
            readd = await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectMembership(project, user, ProjectRole.Viewer)));
            await w.Elapse(TimeSpan.FromSeconds(1));
            removal = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, user, ProjectRole.None)));
        }
        else
        {
            removal = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, user, ProjectRole.None)));
            await w.Elapse(TimeSpan.FromSeconds(1));
            readd = await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectMembership(project, user, ProjectRole.Viewer)));
        }

        await w.Heal(w.A, w.B);
        if (aPullsFirst)
        {
            await w.Pull(w.A, w.B);
            await w.Pull(w.B, w.A);
        }
        else
        {
            await w.Pull(w.B, w.A);
            await w.Pull(w.A, w.B);
        }

        Assert.Equal(row, readd.Value);
        Assert.Equal(row, removal.Value);
        var (later, laterRole, laterSite) = removalLater ? (removal, ProjectRole.None, w.A) : (readd, ProjectRole.Viewer, w.B);
        var (earlier, earlierSite) = removalLater ? (readd, w.B) : (removal, w.A);
        foreach (var site in new[] { w.A, w.B })
        {
            var view = Assert.Single(RowsRelating(await w.Registers(site), project, user));
            Assert.Equal(row, view.Row);
            Assert.Equal(new Register<ProjectRole>(laterRole, later.Changes[0].Hlc), view.Role);
        }

        (await w.Disposition(laterSite, earlier.Changes[0])).AssertDisposition(ChangeDisposition.Superseded, "the lower-HLC write where it arrived second");
        (await w.Disposition(earlierSite, later.Changes[0])).AssertDisposition(ChangeDisposition.Applied, "the higher-HLC write");
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-014", "R-1", "R-3")]
    public async Task C014_a_removal_that_arrives_after_an_older_update_still_wins()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Member")))).Value;
        var row = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, user, ProjectRole.Editor)))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectMembership(project, user, ProjectRole.Contributor)));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var removal = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, user, ProjectRole.None)));
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var view = Assert.Single(RowsRelating(await w.Registers(site), project, user));
            Assert.Equal(row, view.Row);
            Assert.Equal(new Register<ProjectRole>(ProjectRole.None, removal.Changes[0].Hlc), view.Role);
        }

        (await w.Disposition(w.B, removal.Changes[0])).AssertDisposition(ChangeDisposition.Applied, "A's later removal at B, after B's older update");
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- C-015 -----------------------------------------------------------------------------------

    [CaseTheory("C-015", "R-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C015_a_group_member_and_a_label_removed_and_re_added_concurrently_each_keep_one_row_with_the_higher_hlc_value(bool removalLater)
    {
        await using var w = await SpecWorld.TwoSites();
        var group = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalGroup("Group")))).Value;
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Member")))).Value;
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "x"))).Value;
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var membership = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.LocalGroupMembership(group, user, true)))).Value;
        var assignment = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.LabelAssignment(label, page, true)))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        async Task<(ChangeRef Membership, ChangeRef Assignment)> WriteBoth(SiteRef site, bool value) =>
            ((await w.ActAssertCommitted(new SetMember(site, w.Admin, new Relation.LocalGroupMembership(group, user, value)))).Changes[0],
             (await w.ActAssertCommitted(new SetMember(site, w.Admin, new Relation.LabelAssignment(label, page, value)))).Changes[0]);

        (ChangeRef Membership, ChangeRef Assignment) later;
        bool laterValue;
        if (removalLater)
        {
            await WriteBoth(w.B, true);
            await w.Elapse(TimeSpan.FromSeconds(1));
            later = await WriteBoth(w.A, false);
            laterValue = false;
        }
        else
        {
            await WriteBoth(w.A, false);
            await w.Elapse(TimeSpan.FromSeconds(1));
            later = await WriteBoth(w.B, true);
            laterValue = true;
        }

        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            var groupRow = Assert.Single(RowsRelating(registers, group, user));
            Assert.Equal(membership, groupRow.Row);
            Assert.Equal(new Register<bool>(laterValue, later.Membership.Hlc), groupRow.Flag);
            var labelRow = Assert.Single(RowsRelating(registers, label, page));
            Assert.Equal(assignment, labelRow.Row);
            Assert.Equal(new Register<bool>(laterValue, later.Assignment.Hlc), labelRow.Flag);
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- C-015: rule test of R-3 over every relation row -----------------------------------------

    [CaseTheory("C-015", "R-3")]
    [InlineData("ProjectMembership")]
    [InlineData("LocalGroupMembership")]
    [InlineData("LabelAssignment")]
    [InlineData("RoleAssignment")]
    [InlineData("ProjectModelPolicyEntry")]
    [InlineData("ModelProfileAccessEntry")]
    public async Task C015_a_removal_writes_the_removed_value_keeps_the_row_and_a_re_add_writes_the_same_row(string kind)
    {
        await using var w = await SpecWorld.TwoSites();
        var relation = await RelationFixture.Create(w, kind);
        var row = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, relation.Granted()))).Value;
        await w.Settle();

        var removal = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, relation.Removed()));
        await w.Settle();
        Assert.Equal(row, removal.Value);
        foreach (var site in new[] { w.A, w.B })
        {
            var view = Assert.Single(relation.Rows(await w.Registers(site)));
            Assert.Equal(row, view.Row);
            Assert.Equal(relation.RemovedRegister(removal.Changes[0].Hlc), relation.Value(view));
            Assert.Empty(await w.Removals(site));
        }

        var readd = await w.ActAssertCommitted(new SetMember(w.B, w.Admin, relation.Granted()));
        await w.Settle();
        Assert.Equal(row, readd.Value);
        foreach (var site in new[] { w.A, w.B })
        {
            var view = Assert.Single(relation.Rows(await w.Registers(site)));
            Assert.Equal(row, view.Row);
            Assert.Equal(relation.GrantedRegister(readd.Changes[0].Hlc), relation.Value(view));
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- C-066 -----------------------------------------------------------------------------------

    [CaseTheory("C-066", "R-3", "N-2")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C066_one_system_role_granted_at_both_sites_is_one_row_and_one_revocation_revokes_it_at_both(string lowerSite)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("User")))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var atA = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.RoleAssignment(user, SystemRole.SystemAdministrator, false)));
        var atB = await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.RoleAssignment(user, SystemRole.SystemAdministrator, false)));
        await w.Heal(w.A, w.B);
        await w.Settle();

        Assert.Equal(atA.Value, atB.Value);
        var lowerCreation = lowerSite == "A" ? atA.Changes[0] : atB.Changes[0];
        var higherHlc = Hlc.Max(atA.Changes[0].Hlc, atB.Changes[0].Hlc);
        foreach (var site in new[] { w.A, w.B })
        {
            var view = Assert.Single(RoleRows(await w.Registers(site), user, SystemRole.SystemAdministrator));
            Assert.Equal(atA.Value, view.Row);
            Assert.Equal(lowerCreation.Coordinates, view.Origin);
            Assert.Equal(new Register<bool>(false, higherHlc), view.Flag);
        }

        var revocation = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.RoleAssignment(user, SystemRole.SystemAdministrator, true)));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var view = Assert.Single(RoleRows(await w.Registers(site), user, SystemRole.SystemAdministrator));
            Assert.Equal(atA.Value, view.Row);
            Assert.Equal(new Register<bool>(true, revocation.Changes[0].Hlc), view.Flag);
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- C-066: rule test of R-3 and N-2 over every relation row ---------------------------------

    [CaseTheory("C-066", "R-3", "N-2")]
    [InlineData("ProjectMembership")]
    [InlineData("LocalGroupMembership")]
    [InlineData("LabelAssignment")]
    [InlineData("RoleAssignment")]
    [InlineData("ProjectModelPolicyEntry")]
    [InlineData("ModelProfileAccessEntry")]
    public async Task C066_the_same_relation_written_at_both_sites_during_a_partition_is_one_row_and_a_removal_at_one_reaches_it(string kind)
    {
        await using var w = await SpecWorld.TwoSites();
        var relation = await RelationFixture.Create(w, kind);
        await w.Settle();
        await w.Cut(w.A, w.B);

        var atA = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, relation.Granted()));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var atB = await w.ActAssertCommitted(new SetMember(w.B, w.Admin, relation.Granted()));
        await w.Heal(w.A, w.B);
        await w.Settle();

        Assert.Equal(atA.Value, atB.Value);
        foreach (var site in new[] { w.A, w.B })
        {
            var view = Assert.Single(relation.Rows(await w.Registers(site)));
            Assert.Equal(atA.Value, view.Row);
            Assert.Equal(relation.GrantedRegister(atB.Changes[0].Hlc), relation.Value(view));
        }

        var removal = await w.ActAssertCommitted(new SetMember(w.B, w.Admin, relation.Removed()));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var view = Assert.Single(relation.Rows(await w.Registers(site)));
            Assert.Equal(relation.RemovedRegister(removal.Changes[0].Hlc), relation.Value(view));
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    private static IReadOnlyList<RelationView> RowsRelating(RegisterState registers, EntityRef subject, EntityRef obj) =>
        [.. registers.Relations.Values.Where(v => v.Subject == subject && v.Object == obj)];

    private static IReadOnlyList<RelationView> RoleRows(RegisterState registers, EntityRef subject, SystemRole role) =>
        [.. registers.Relations.Values.Where(v => v.Subject == subject && v.SystemRole == role)];

    /// <summary>
    /// One relation row of R-3 with what it relates, created at A: its granted and removed values,
    /// and the register a test expects for each.
    /// </summary>
    private sealed class RelationFixture
    {
        private readonly Func<bool, Relation> _make;
        private readonly Func<RelationView, bool> _matches;
        private readonly bool _isRole;
        private readonly bool _removedFlag;

        private RelationFixture(Func<bool, Relation> make, Func<RelationView, bool> matches, bool isRole, bool removedFlag)
        {
            _make = make;
            _matches = matches;
            _isRole = isRole;
            _removedFlag = removedFlag;
        }

        public static async Task<RelationFixture> Create(SpecWorld w, string kind)
        {
            async Task<EntityRef> User(string name) =>
                (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser(name)))).Value;
            async Task<EntityRef> Project() =>
                (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
            async Task<EntityRef> Profile() =>
                (await w.ActAssertCommitted(new CreateModelProfile(
                    w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat-model")))).Value;

            switch (kind)
            {
                case "ProjectMembership":
                    {
                        var project = await Project();
                        var user = await User("Member");
                        return new RelationFixture(
                            on => new Relation.ProjectMembership(project, user, on ? ProjectRole.Editor : ProjectRole.None),
                            v => v.Subject == project && v.Object == user,
                            isRole: true,
                            removedFlag: false);
                    }

                case "LocalGroupMembership":
                    {
                        var group = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalGroup("Group")))).Value;
                        var user = await User("Member");
                        return new RelationFixture(
                            on => new Relation.LocalGroupMembership(group, user, on),
                            v => v.Subject == group && v.Object == user,
                            isRole: false,
                            removedFlag: false);
                    }

                case "LabelAssignment":
                    {
                        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "x"))).Value;
                        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
                        return new RelationFixture(
                            on => new Relation.LabelAssignment(label, page, on),
                            v => v.Subject == label && v.Object == page,
                            isRole: false,
                            removedFlag: false);
                    }

                case "RoleAssignment":
                    {
                        var user = await User("Creator");
                        return new RelationFixture(
                            on => new Relation.RoleAssignment(user, SystemRole.ProjectCreator, !on),
                            v => v.Subject == user && v.SystemRole == SystemRole.ProjectCreator,
                            isRole: false,
                            removedFlag: true);
                    }

                case "ProjectModelPolicyEntry":
                    {
                        var project = await Project();
                        var profile = await Profile();
                        return new RelationFixture(
                            on => new Relation.ProjectModelPolicyEntry(project, profile, on),
                            v => v.Subject == project && v.Object == profile,
                            isRole: false,
                            removedFlag: false);
                    }

                case "ModelProfileAccessEntry":
                    {
                        var profile = await Profile();
                        var user = await User("Member");
                        return new RelationFixture(
                            on => new Relation.ModelProfileAccessEntry(profile, user, on),
                            v => v.Subject == profile && v.Object == user,
                            isRole: false,
                            removedFlag: false);
                    }

                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a relation row of R-3.");
            }
        }

        public Relation Granted() => _make(true);

        public Relation Removed() => _make(false);

        public IReadOnlyList<RelationView> Rows(RegisterState registers) => [.. registers.Relations.Values.Where(_matches)];

        /// <summary>The register the row holds: the role for a membership, the flag otherwise.</summary>
        public object? Value(RelationView view) => _isRole ? view.Role : view.Flag;

        public object GrantedRegister(Hlc hlc) =>
            _isRole ? new Register<ProjectRole>(ProjectRole.Editor, hlc) : new Register<bool>(!_removedFlag, hlc);

        public object RemovedRegister(Hlc hlc) =>
            _isRole ? new Register<ProjectRole>(ProjectRole.None, hlc) : new Register<bool>(_removedFlag, hlc);
    }
}
