using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// Decision 130 (R-1, R-2, N-2; C-171, C-172, C-173 and the addition to C-149): "The creation of a row that another site can also create (N-2) writes the registers it was given
// a value for, and no other. A register nobody has written holds its default and has no HLC, and any write to it stands." These run on the model alone, whichever
// implementation the run selects.
public sealed class CreationWritesWhatItIsGivenModelTests
{
    private const string Password = "a-test-value-only";

    // C-171. The restriction stands at both sites beside the other creation's default profile, in both orders of the HLCs and of delivery.
    [RuleTheory("R-2", "N-2")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task C171_a_policy_created_with_a_default_profile_does_not_lift_the_restriction_set_at_the_other_site(bool restrictedFirst, bool restrictedDeliveredFirst)
    {
        await using var w = await ModelWorld();
        var (project, profile, _) = await Rows(w);
        var (restriction, theProfile) = await Apart(
            w,
            restrictedFirst,
            () => w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true })),
            () => w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project) { DefaultProfile = profile })));

        await Together(w, restrictedDeliveredFirst);

        foreach (var site in new[] { w.A, w.B })
        {
            var policy = (await w.Registers(site)).ProjectModelPolicies[project.Id];
            Assert.Equal(new Register<bool>(true, restriction), policy.IsRestricted);
            Assert.Equal(new Register<EntityRef?>(profile, theProfile), policy.DefaultProfile);
        }
    }

    // C-171: "Where the other creation says that the project is not restricted, that is a write as any other, and the higher HLC decides." A value that is given is written,
    // also where it equals the default.
    [RuleTheory("R-2", "R-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C171_a_creation_that_says_the_project_is_not_restricted_writes_it(bool restrictedFirst)
    {
        await using var w = await ModelWorld();
        var (project, profile, _) = await Rows(w);
        var (restriction, lifted) = await Apart(
            w,
            restrictedFirst,
            () => w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true })),
            () => w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project) { DefaultProfile = profile, IsRestricted = false })));

        await Together(w, true);

        foreach (var site in new[] { w.A, w.B })
        {
            var expected = restrictedFirst ? new Register<bool>(false, lifted) : new Register<bool>(true, restriction);
            Assert.Equal(expected, (await w.Registers(site)).ProjectModelPolicies[project.Id].IsRestricted);
        }
    }

    // C-172, and the addition to C-149: each field one creation gives stands beside the password the other gives.
    [RuleTheory("R-2", "N-2", "P-10")]
    [InlineData("disabled", true, true)]
    [InlineData("disabled", true, false)]
    [InlineData("disabled", false, true)]
    [InlineData("disabled", false, false)]
    [InlineData("break-glass", true, true)]
    [InlineData("break-glass", true, false)]
    [InlineData("break-glass", false, true)]
    [InlineData("break-glass", false, false)]
    [InlineData("must change", true, true)]
    [InlineData("must change", true, false)]
    [InlineData("must change", false, true)]
    [InlineData("must change", false, false)]
    [InlineData("name", true, true)]
    [InlineData("name", true, false)]
    [InlineData("name", false, true)]
    [InlineData("name", false, false)]
    public async Task C172_a_credential_created_at_each_site_holds_what_each_creation_gave(string field, bool passwordFirst, bool passwordDeliveredFirst)
    {
        await using var w = await ModelWorld();
        var (_, _, user) = await Rows(w);
        var other = new SetCredential(w.B, w.Admin, user);
        other = field switch
        {
            "disabled" => other with { IsEnabled = false },
            "break-glass" => other with { IsBreakGlass = true },
            "must change" => other with { MustChangePassword = true },
            _ => other with { SignInName = "reader" },
        };
        var (password, given) = await Apart(
            w,
            passwordFirst,
            () => w.ActAssertCommitted(new SetCredential(w.A, w.Admin, user) { Password = Password }),
            () => w.ActAssertCommitted(other));
        var hash = (await w.Registers(w.A)).Credentials[user.Id].PasswordHash.Value;
        Assert.NotEqual(string.Empty, hash);

        await Together(w, passwordDeliveredFirst);

        foreach (var site in new[] { w.A, w.B })
        {
            var credential = (await w.Registers(site)).Credentials[user.Id];
            Assert.Equal(new Register<string>(hash, password), credential.PasswordHash);
            Assert.Equal(field == "disabled" ? new Register<bool>(false, given) : new Register<bool>(true, default), credential.IsEnabled);
            Assert.Equal(field == "break-glass" ? new Register<bool>(true, given) : default, credential.IsBreakGlass);
            Assert.Equal(field == "must change" ? new Register<bool>(true, given) : default, credential.MustChangePassword);
            Assert.Equal(field == "name" ? new Register<string?>("reader", given) : default(Register<string?>), credential.SignInName);
        }
    }

    // C-149, the addition: no name given in so many words is no value either, beside a field that is one.
    [RuleTheory("P-10", "R-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C149_a_creation_that_gives_no_name_in_so_many_words_writes_no_register_for_it(bool namedFirst)
    {
        await using var w = await ModelWorld();
        var (_, _, user) = await Rows(w);
        var (named, _) = await Apart(
            w,
            namedFirst,
            () => w.ActAssertCommitted(new SetCredential(w.A, w.Admin, user) { SignInName = "reader" }),
            () => w.ActAssertCommitted(new SetCredential(w.B, w.Admin, user) { SignInName = Edit<string?>.To(null), Password = Password }));
        Assert.Equal(default(Register<string?>), (await w.Registers(w.B)).Credentials[user.Id].SignInName);

        await Together(w, true);

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new Register<string?>("reader", named), (await w.Registers(site)).Credentials[user.Id].SignInName);
        }
    }

    // C-173. The principal disabled at A stays disabled at both when B, which has not seen it, creates it, until a site that holds the row writes otherwise.
    [RuleTheory("R-2", "N-2", "R-3")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task C173_a_directory_principal_disabled_at_one_site_is_not_enabled_by_its_creation_at_the_other(bool disabledFirst, bool disabledDeliveredFirst)
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var spec = new PrincipalSpec.DirectoryUser("directory", "example.test", "one", "Name");
        var principal = default(EntityRef);
        var (disabled, _) = await Apart(
            w,
            disabledFirst,
            async () =>
            {
                principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, spec))).Value;
                Assert.Equal(default, (await w.Registers(w.A)).Principals[principal.Id].IsDisabled);
                return await w.ActAssertCommitted(new UpdatePrincipal(w.A, w.Admin, principal) { IsDisabled = true });
            },
            async () => await w.ActAssertCommitted(new CreatePrincipal(w.B, w.Admin, spec)));

        await Together(w, disabledDeliveredFirst);

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new Register<bool>(true, disabled), (await w.Registers(site)).Principals[principal.Id].IsDisabled);
        }

        await w.ActAssertCommitted(new UpdatePrincipal(w.B, w.Admin, principal) { IsDisabled = false });
        await w.Settle();
        Assert.False((await w.Registers(w.A)).Principals[principal.Id].IsDisabled.Value);
    }

    // Decision 130 names, of principals, "A directory principal: `IsDisabled`", and "The payload of the others does not change": the creation of a local principal, which no other site can
    // create, gives the register, so that it has the HLC of the creation, at the site and at its peer.
    [RuleTheory("R-2")]
    [InlineData(PrincipalKind.User)]
    [InlineData(PrincipalKind.Group)]
    public async Task R2_the_creation_of_a_local_principal_writes_that_it_is_not_disabled(PrincipalKind kind)
    {
        await using var w = await ModelWorld();
        var created = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, kind == PrincipalKind.User ? new PrincipalSpec.LocalUser("local") : new PrincipalSpec.LocalGroup("local")));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var row = (await w.Registers(site)).Principals[created.Value.Id];
            Assert.Equal(new Register<bool>(false, Assert.Single(created.Changes).Hlc), row.IsDisabled);
            Assert.Empty(row.Unwritten);
        }
    }

    // The same of the two principals that a first start creates, the administrator and the principal of the jobs: every register has the HLC of the one transaction, at A, which had the
    // first start, and at B, which was seeded from it.
    [RuleFact("R-2", "I-1")]
    public async Task R2_a_first_start_writes_that_its_two_principals_are_not_disabled()
    {
        await using var w = await ModelWorld();
        var started = (await w.Log(w.A)).Changes.Select(c => c.Envelope).Where(c => c.EntityType == EntityKind.Principal && c.Operation == OperationKind.Create).ToList();
        Assert.Equal(new[] { w.Admin.Id, w.Jobs.Id }.Order(), started.Select(c => c.EntityId).Order());

        foreach (var site in new[] { w.A, w.B })
        {
            var rows = (await w.Registers(site)).Principals;
            Assert.Equal(started.Select(c => c.EntityId).Order(), rows.Keys.Order());
            foreach (var creation in started)
            {
                var row = rows[creation.EntityId];
                Assert.Equal((new Register<bool>(false, creation.Hlc), creation.Hlc), (row.IsDisabled, row.DisplayName.Hlc));
                Assert.Empty(row.Unwritten);
            }
        }
    }

    // And a directory principal's creation is as it was: the register is written only where the directory has the principal disabled, and otherwise has no HLC.
    [RuleTheory("R-2", "N-2")]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task R2_the_creation_of_a_directory_principal_writes_the_register_only_where_it_is_disabled(bool? disabled)
    {
        await using var w = await ModelWorld();
        foreach (var group in new[] { false, true })
        {
            var says = disabled is { } value ? Edit<bool>.To(value) : default;
            var created = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, group
                ? new PrincipalSpec.DirectoryGroup("directory", "example.test", "group", "Name") { IsDisabled = says }
                : new PrincipalSpec.DirectoryUser("directory", "example.test", "user", "Name") { IsDisabled = says }));

            var row = (await w.Registers(w.A)).Principals[created.Value.Id];
            Assert.Equal(disabled == true ? new Register<bool>(true, Assert.Single(created.Changes).Hlc) : default, row.IsDisabled);
            Assert.Equal(disabled == true ? [] : [UnwrittenRegisters.IsDisabled], row.Unwritten);
        }
    }

    // R-1: "So does a local creation of a project's model policy or of a credential that gives no value", or no sign-in name and nothing else (C-172): it succeeds and
    // writes nothing, no row and no audit event.
    [RuleTheory("R-1", "R-2", "P-10")]
    [InlineData("policy")]
    [InlineData("credential")]
    [InlineData("credential with no name")]
    public async Task R1_a_creation_that_gives_no_value_writes_nothing_and_succeeds(string kind)
    {
        await using var w = await ModelWorld();
        var (project, _, user) = await Rows(w);
        var before = await w.Registers(w.A);
        var logged = (await w.Log(w.A)).Changes.Count;

        var changes = kind switch
        {
            "policy" => (await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project)))).Changes,
            "credential" => (await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, user))).Changes,
            _ => (await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, user) { SignInName = Edit<string?>.To(null) })).Changes,
        };

        Assert.Empty(changes);
        Assert.Equal(logged, (await w.Log(w.A)).Changes.Count);
        Assert.Equal(before, await w.Registers(w.A));
    }

    // Decision 130: "a seed and a backup carry the absence of an HLC as it is": a register nobody has written has no HLC at the restored site, nor at the seeded one. At the
    // restored one the write of the other site, older than anything in the row, then stands.
    [RuleTheory("R-2", "K-3")]
    [InlineData("backup")]
    [InlineData("seed")]
    public async Task R2_a_register_nobody_has_written_has_no_hlc_through_a_restore_and_a_seed(string way)
    {
        await using var w = await ModelWorld();
        var (project, profile, user) = await Rows(w);
        await w.Cut(w.A, w.B);
        var restriction = await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));
        var disabled = await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, user) { IsEnabled = false });
        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project) { DefaultProfile = profile }));
        await w.ActAssertCommitted(new SetCredential(w.B, w.Admin, user) { Password = Password });
        var backup = await w.TakeBackup(w.B);
        var seed = await w.ExportSeed(w.B);
        await w.Heal(w.A, w.B);

        var instance = way == "backup"
            ? (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true })).Instance
            : (await w.SeedFrom(seed, w.A)).Instance;

        var rows = await w.Registers(instance);
        Assert.Equal(default, rows.ProjectModelPolicies[project.Id].IsRestricted);
        Assert.Equal(new Register<bool>(true, default), rows.Credentials[user.Id].IsEnabled);
        Assert.Equal(default(Register<string?>), rows.Credentials[user.Id].SignInName);
        if (way == "backup")
        {
            await w.Pull(instance, w.A);
            rows = await w.Registers(instance);
            Assert.Equal(new Register<bool>(true, restriction.Changes[0].Hlc), rows.ProjectModelPolicies[project.Id].IsRestricted);
            Assert.Equal(new Register<bool>(false, disabled.Changes[0].Hlc), rows.Credentials[user.Id].IsEnabled);
        }
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>A project, a profile and a local account with no credential, at both sites.</summary>
    private static async Task<(EntityRef Project, EntityRef Profile, EntityRef User)> Rows(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "Project"))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Value;
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("User")))).Value;
        await w.Settle();
        return (project, profile, user);
    }

    /// <summary>The two writes with the sites apart, the one the earlier by a second; the HLC of each.</summary>
    private static async Task<(Hlc One, Hlc Other)> Apart<TOne, TOther>(SpecWorld w, bool oneFirst, Func<Task<WriteOutcome<TOne>>> one, Func<Task<WriteOutcome<TOther>>> other)
    {
        await w.Cut(w.A, w.B);
        Hlc first = default;
        if (oneFirst)
        {
            first = (await one()).Changes[0].Hlc;
            await w.Elapse(TimeSpan.FromSeconds(1));
        }

        var second = (await other()).Changes[0].Hlc;
        if (!oneFirst)
        {
            await w.Elapse(TimeSpan.FromSeconds(1));
            first = (await one()).Changes[0].Hlc;
        }

        AssertSetup(first < second == oneFirst, "the two writes to be in the order asked for");
        return (first, second);
    }

    private static async Task Together(SpecWorld w, bool toBFirst)
    {
        await w.Heal(w.A, w.B);
        await (toBFirst ? w.Pull(w.B, w.A) : w.Pull(w.A, w.B));
        await w.Settle();
    }

    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
