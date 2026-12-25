using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-171, C-172, C-173 and what decision 130 adds to C-149 (R-2, N-2): the creation of a row that another site can
// create too writes the registers it was given a value for and no other. A register nobody has written holds its
// default and has no HLC, and any write to it stands.
//
// What all of them catch is a default stamped with the creation's HLC: where that creation is the later one, the
// default takes away what the other site wrote. Every test therefore runs with either site's write the later, and
// each looks at three instances: A, which holds its own creation and receives B's; B, the other way round; and B
// restored from a backup taken before both, which receives the two in the order the test names.
public sealed class CreationRegistersTests
{
    // ---- C-171: a project's model policy ---------------------------------------------------------------

    [CaseTheory("C-171", "R-2", "N-2", Phase = "1A")]
    [MemberData(nameof(BothOrders))]
    public async Task C171_a_restriction_and_a_default_profile_given_at_two_sites_apart_both_stand(bool laterAtA, bool deliveredFromAFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, profile) = await ProjectAndProfile(w);
        var apart = await Apart(
            w,
            laterAtA,
            new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }),
            new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project) { DefaultProfile = Edit<EntityRef?>.To(profile) }));

        await AssertAtEach(w, apart, deliveredFromAFirst, async site =>
        {
            var policy = (await w.Registers(site)).ProjectModelPolicies[project.Id];
            Assert.Equal(new Register<bool>(true, apart.OfA.Hlc), policy.IsRestricted);
            Assert.Equal(new Register<EntityRef?>(profile, apart.OfB.Hlc), policy.DefaultProfile);
            Assert.Equal(ValueSet<string>.Empty, policy.Unwritten);
        });
    }

    // "Not restricted" given in so many words is a write, though it is the default.
    // Catches: a creation that leaves out a value because it equals the default.
    [CaseTheory("C-171", "R-2", "R-1", "N-2", Phase = "1A")]
    [MemberData(nameof(BothOrders))]
    public async Task C171_a_creation_that_says_the_project_is_not_restricted_is_a_write_and_the_higher_HLC_decides(bool laterAtA, bool deliveredFromAFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, profile) = await ProjectAndProfile(w);
        var apart = await Apart(
            w,
            laterAtA,
            new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }),
            new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = false, DefaultProfile = Edit<EntityRef?>.To(profile) }));

        await AssertAtEach(w, apart, deliveredFromAFirst, async site =>
        {
            var policy = (await w.Registers(site)).ProjectModelPolicies[project.Id];
            Assert.Equal(new Register<bool>(laterAtA, (laterAtA ? apart.OfA : apart.OfB).Hlc), policy.IsRestricted);
            Assert.Equal(new Register<EntityRef?>(profile, apart.OfB.Hlc), policy.DefaultProfile);
        });
    }

    // Catches: a creation that gives nothing writing a row of defaults, an audit event or a change, or being refused.
    [CaseFact("C-171", "R-1", "R-2", Phase = "1A")]
    public async Task C171_a_creation_that_gives_neither_value_writes_nothing_and_succeeds()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, _) = await ProjectAndProfile(w);
        await AssertWritesNothing(w, new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project)));
        Assert.False((await w.Registers(w.A)).ProjectModelPolicies.ContainsKey(project.Id));
    }

    // Catches: the absence of an HLC lost on the way, so that a register nobody wrote has one at the other site, in a
    // seeded or in a restored one.
    [CaseTheory("C-171", "R-2", "N-2", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C171_the_register_a_creation_did_not_write_has_no_HLC_at_any_site_nor_after_a_seed_or_a_restore(bool restriction)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, profile) = await ProjectAndProfile(w);
        var change = PolicyChange(await w.ActAssertCommitted(new SetPolicy(
            w.A,
            w.Admin,
            restriction
                ? new Policy.ProjectModelPolicy(project) { IsRestricted = true }
                : new Policy.ProjectModelPolicy(project) { DefaultProfile = Edit<EntityRef?>.To(profile) })));
        var expected = (
            restriction ? new Register<bool>(true, change.Hlc) : new Register<bool>(false, default),
            restriction ? new Register<EntityRef?>(null, default) : new Register<EntityRef?>(profile, change.Hlc),
            new ValueSet<string>([restriction ? UnwrittenRegisters.DefaultProfileId : UnwrittenRegisters.IsRestricted]));

        await AssertCarried(w, async site =>
        {
            var policy = (await w.Registers(site)).ProjectModelPolicies[project.Id];
            Assert.Equal(expected, (policy.IsRestricted, policy.DefaultProfile, policy.Unwritten));
        });
    }

    // ---- C-172: a local account's credential -----------------------------------------------------------

    /// <summary>What the other site gives beside no password.</summary>
    public enum Given
    {
        Disabled,
        BreakGlass,
        MustChangePassword,
    }

    [CaseTheory("C-172", "R-2", "N-2", "R-3", Phase = "1A")]
    [InlineData(Given.Disabled, false, false)]
    [InlineData(Given.Disabled, false, true)]
    [InlineData(Given.Disabled, true, false)]
    [InlineData(Given.Disabled, true, true)]
    [InlineData(Given.BreakGlass, false, false)]
    [InlineData(Given.BreakGlass, false, true)]
    [InlineData(Given.BreakGlass, true, false)]
    [InlineData(Given.BreakGlass, true, true)]
    [InlineData(Given.MustChangePassword, false, false)]
    [InlineData(Given.MustChangePassword, false, true)]
    [InlineData(Given.MustChangePassword, true, false)]
    [InlineData(Given.MustChangePassword, true, true)]
    public async Task C172_a_password_given_at_one_site_and_what_the_other_gives_the_account_both_stand(Given given, bool laterAtA, bool deliveredFromAFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var account = await User(w);
        var empty = new SetCredential(w.B, w.Admin, account);
        var apart = await Apart(
            w,
            laterAtA,
            new SetCredential(w.A, w.Admin, account) { Password = "a-test-value-only" },
            given switch
            {
                Given.Disabled => empty with { IsEnabled = false },
                Given.BreakGlass => empty with { IsBreakGlass = true },
                _ => empty with { MustChangePassword = true },
            });
        var hash = (await w.Registers(w.A)).Credentials[account.Id].PasswordHash.Value;
        Assert.NotEmpty(hash);

        await AssertAtEach(w, apart, deliveredFromAFirst, async site =>
        {
            var credential = (await w.Registers(site)).Credentials[account.Id];
            Register<bool> Flag(Given of, bool value) => given == of ? new Register<bool>(value, apart.OfB.Hlc) : new Register<bool>(!value, default);
            Assert.Equal(new Register<string>(hash, apart.OfA.Hlc), credential.PasswordHash);
            Assert.Equal(Flag(Given.Disabled, false), credential.IsEnabled);
            Assert.Equal(Flag(Given.BreakGlass, true), credential.IsBreakGlass);
            Assert.Equal(Flag(Given.MustChangePassword, true), credential.MustChangePassword);
            Assert.Equal(new Register<string?>(null, default), credential.SignInName);
            var unwritten = new Dictionary<Given, string>
            {
                [Given.Disabled] = UnwrittenRegisters.IsEnabled,
                [Given.BreakGlass] = UnwrittenRegisters.IsBreakGlass,
                [Given.MustChangePassword] = UnwrittenRegisters.MustChangePassword,
            };
            unwritten.Remove(given);
            Assert.Equal(new ValueSet<string>([UnwrittenRegisters.SignInName, .. unwritten.Values]), credential.Unwritten);
        });
    }

    // Catches: a credential made of defaults by a form in which nothing was set.
    [CaseTheory("C-172", "R-2", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C172_a_creation_that_gives_no_value_or_no_sign_in_name_and_nothing_else_writes_nothing_and_succeeds(bool noName)
    {
        await using var w = await SpecWorld.TwoSites();
        var account = await User(w);
        var creation = new SetCredential(w.A, w.Admin, account);
        await AssertWritesNothing(w, noName ? creation with { SignInName = Edit<string?>.To(null) } : creation);
        Assert.False((await w.Registers(w.A)).Credentials.ContainsKey(account.Id));
    }

    // Catches: the same loss as for the policy, in the row of a credential, whose registers a seed and a backup carry
    // apart from the policy's.
    [CaseFact("C-172", "R-2", "N-2", Phase = "1A")]
    public async Task C172_what_a_password_alone_did_not_write_has_no_HLC_at_any_site_nor_after_a_seed_or_a_restore()
    {
        await using var w = await SpecWorld.TwoSites();
        var account = await User(w);
        var change = PolicyChange(await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, account) { Password = "a-test-value-only" }));
        var hash = (await w.Registers(w.A)).Credentials[account.Id].PasswordHash.Value;

        await AssertCarried(w, async site =>
        {
            var credential = (await w.Registers(site)).Credentials[account.Id];
            Assert.Equal(new Register<string>(hash, change.Hlc), credential.PasswordHash);
            Assert.Equal(
                (new Register<bool>(true, default), new Register<bool>(false, default), new Register<bool>(false, default), new Register<string?>(null, default)),
                (credential.IsEnabled, credential.IsBreakGlass, credential.MustChangePassword, credential.SignInName));
            Assert.Equal(
                new ValueSet<string>([UnwrittenRegisters.IsEnabled, UnwrittenRegisters.IsBreakGlass, UnwrittenRegisters.MustChangePassword, UnwrittenRegisters.SignInName]),
                credential.Unwritten);
        });
    }

    // ---- C-173: a principal of a directory -------------------------------------------------------------

    // A creates the principal and disables it, by hand after an entry that is not disabled, or in one with an entry
    // that is. B creates it from an entry that is not disabled. Then the directory says the same to both sites.
    // Catches: "not disabled" written by a creation, in either of its two forms (stamped as a default, or taken from
    // the entry); a disabled entry not written by the creation; an entry that differs from a held row not written, or
    // one that does not differ written again.
    [CaseTheory("C-173", "R-2", "N-2", "R-3", Phase = "1A")]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task C173_a_principal_disabled_at_one_site_stays_disabled_when_the_other_creates_it_until_the_directory_says_otherwise_of_a_held_row(
        bool disabledByTheEntry, bool laterAtA, bool deliveredFromAFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var before = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        IReadOnlyList<ChangeRef> ofB = laterAtA ? await Create(w.B, disabled: false) : [];
        await w.Elapse(TimeSpan.FromSeconds(1));
        var ofA = new List<ChangeRef>(await Create(w.A, disabled: disabledByTheEntry));
        var principal = (await w.StoredChange(w.A, ofA[0]))!.Envelope.EntityId;
        var entity = new EntityRef(EntityKind.Principal, principal);
        AssertUnwritten((await w.Registers(w.A)).Principals[principal], !disabledByTheEntry);
        if (!disabledByTheEntry)
        {
            ofA.AddRange((await w.ActAssertCommitted(new UpdatePrincipal(w.A, w.Admin, entity) { IsDisabled = true })).Changes);
        }

        await w.Elapse(TimeSpan.FromSeconds(1));
        if (!laterAtA)
        {
            ofB = await Create(w.B, disabled: false);
        }

        AssertUnwritten((await w.Registers(w.B)).Principals[principal], true);

        var observer = await AssertAtEach(w, new TwoApart(before, ofA, ofB), deliveredFromAFirst, async site =>
        {
            var row = (await w.Registers(site)).Principals[principal];
            Assert.Equal(new Register<bool>(true, ofA[^1].Hlc), row.IsDisabled);
            AssertUnwritten(row, false);
        });

        Assert.Empty(await Create(observer, disabled: true));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var enabled = Assert.Single(await Create(observer, disabled: false));
        await w.Settle();
        foreach (var site in new[] { w.A, observer })
        {
            Assert.Equal(new Register<bool>(false, enabled.Hlc), (await w.Registers(site)).Principals[principal].IsDisabled);
        }

        async Task<IReadOnlyList<ChangeRef>> Create(SiteRef site, bool disabled) =>
            [.. (await w.ActAssertCommitted(new CreatePrincipal(
                site, w.Admin, new PrincipalSpec.DirectoryUser("directory", "example.test", "external-1", "One") { IsDisabled = disabled }))).Changes];

        static void AssertUnwritten(PrincipalView row, bool unwritten)
        {
            Assert.Equal(unwritten ? new ValueSet<string>([UnwrittenRegisters.IsDisabled]) : ValueSet<string>.Empty, row.Unwritten);
            if (unwritten)
            {
                Assert.Equal(new Register<bool>(false, default), row.IsDisabled);
            }
        }
    }

    // A group's entry says so as a user's does.
    // Catches: the absence of an HLC lost in a seed or a restore; what the entry of a group says not read.
    [CaseTheory("C-173", "R-2", "N-2", Phase = "1A")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task C173_whether_a_principal_was_disabled_when_it_was_created_or_nothing_was_written_of_it_is_carried_by_a_seed_and_a_restore(
        bool group, bool disabled)
    {
        await using var w = await SpecWorld.TwoSites();
        PrincipalSpec entry = group
            ? new PrincipalSpec.DirectoryGroup("directory", "example.test", "external-1", "One") { IsDisabled = disabled }
            : new PrincipalSpec.DirectoryUser("directory", "example.test", "external-1", "One") { IsDisabled = disabled };
        var created = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, entry));

        await AssertCarried(w, async site =>
        {
            var row = (await w.Registers(site)).Principals[created.Value.Id];
            Assert.Equal(disabled ? new Register<bool>(true, created.Last().Hlc) : new Register<bool>(false, default), row.IsDisabled);
            Assert.Equal(disabled ? ValueSet<string>.Empty : new ValueSet<string>([UnwrittenRegisters.IsDisabled]), row.Unwritten);
        });
    }

    // ---- C-149: no name is no value --------------------------------------------------------------------

    // The account has a credential and no name. A gives it one; at B a form that gives none is saved for it.
    // Catches: "no name" written over no name, which has an HLC and takes the name away where it is the later.
    [CaseTheory("C-149", "P-10", "R-2", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C149_a_name_given_at_one_site_stands_though_a_form_that_gives_none_is_saved_at_the_other(bool laterAtA)
    {
        await using var w = await SpecWorld.TwoSites();
        var account = await User(w);
        await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, account) { Password = "a-test-value-only" });
        await w.Settle();
        var before = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        if (laterAtA)
        {
            await SaveTheForm();
        }

        await w.Elapse(TimeSpan.FromSeconds(1));
        var named = (await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, account) { SignInName = "reader" })).Changes;
        await w.Elapse(TimeSpan.FromSeconds(1));
        if (!laterAtA)
        {
            await SaveTheForm();
        }

        // The form writes nothing, so there is one change and no second order to deliver.
        await AssertAtEach(w, new TwoApart(before, named, []), fromAFirst: true, async site =>
            Assert.Equal(new Register<string?>("reader", named[^1].Hlc), (await w.Registers(site)).Credentials[account.Id].SignInName));

        async Task SaveTheForm() => await AssertWritesNothing(
            w, new SetCredential(w.B, w.Admin, account) { SignInName = Edit<string?>.To(null) });
    }

    // Catches: the same in a creation, whether the form says "no name" or says nothing of it.
    [CaseTheory("C-149", "P-10", "R-2", Phase = "1A")]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task C149_a_name_given_with_the_credential_at_one_site_stands_though_the_other_creates_it_without_one(
        bool saysNoName, bool laterAtA, bool deliveredFromAFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var account = await User(w);
        var without = new SetCredential(w.B, w.Admin, account) { Password = "a-test-value-only" };
        var apart = await Apart(
            w,
            laterAtA,
            new SetCredential(w.A, w.Admin, account) { SignInName = "reader" },
            saysNoName ? without with { SignInName = Edit<string?>.To(null) } : without);
        Assert.Contains(UnwrittenRegisters.SignInName, (await w.Registers(w.B)).Credentials[account.Id].Unwritten);

        await AssertAtEach(w, apart, deliveredFromAFirst, async site =>
        {
            var credential = (await w.Registers(site)).Credentials[account.Id];
            Assert.Equal(new Register<string?>("reader", apart.OfA.Hlc), credential.SignInName);
            Assert.Equal(apart.OfB.Hlc, credential.PasswordHash.Hlc);
        });
    }

    // ---- Two sites apart -------------------------------------------------------------------------------

    /// <summary>Whether A's write is the later, and whether the restored observer receives A's change first.</summary>
    public static TheoryData<bool, bool> BothOrders => new() { { false, false }, { false, true }, { true, false }, { true, true } };

    /// <summary>What two sites wrote while apart, and a backup of B from before.</summary>
    private sealed record TwoApart(BackupRef Before, IReadOnlyList<ChangeRef> AllOfA, IReadOnlyList<ChangeRef> AllOfB)
    {
        // The changes of one write have one HLC (T-3).
        public ChangeRef OfA => AllOfA[^1];

        public ChangeRef OfB => AllOfB[^1];
    }

    /// <summary>From a converged world: backs B up, cuts the link, and makes the two writes a second apart.</summary>
    private static async Task<TwoApart> Apart(SpecWorld w, bool laterAtA, SiteWrite<Done> atA, SiteWrite<Done> atB)
    {
        await w.Settle();
        var before = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var first = await w.ActAssertCommitted(laterAtA ? atB : atA);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var second = await w.ActAssertCommitted(laterAtA ? atA : atB);
        var apart = laterAtA ? new TwoApart(before, second.Changes, first.Changes) : new TwoApart(before, first.Changes, second.Changes);
        Assert.Equal(laterAtA, apart.OfA.Hlc.CompareTo(apart.OfB.Hlc) > 0);
        return apart;
    }

    /// <summary>
    /// The sites meet, and what the test says holds at A and at B; then B is restored from the backup and receives
    /// the changes of both in the order named, and it holds there too, before and after everything else has arrived.
    /// Returns the restored instance.
    /// </summary>
    private static async Task<SiteRef> AssertAtEach(SpecWorld w, TwoApart apart, bool fromAFirst, Func<SiteRef, Task> holds)
    {
        await w.Heal(w.A, w.B);
        await w.Settle();
        await holds(w.A);
        await holds(w.B);

        var report = await w.Restore(new RestoreBackup(apart.Before) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        var observer = report.Instance;
        await w.PullInOrder(observer, w.A, fromAFirst ? [.. apart.AllOfA, .. apart.AllOfB] : [.. apart.AllOfB, .. apart.AllOfA]);
        await holds(observer);
        await w.CompleteAssertOpen(observer, w.A);
        await w.Settle();
        await holds(w.A);
        await holds(observer);
        await w.AssertRegistersEqual(w.A, observer);
        return observer;
    }

    /// <summary>What holds at A, where it was written, holds at B, at A restored from a backup, and at B seeded from that.</summary>
    private static async Task AssertCarried(SpecWorld w, Func<SiteRef, Task> holds)
    {
        await holds(w.A);
        await w.Settle();
        await holds(w.B);
        var restored = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true })).Instance;
        await holds(restored);
        await holds((await w.SeedFrom(restored, w.B)).Instance);
    }

    private static async Task AssertWritesNothing(SpecWorld w, SiteWrite<Done> write)
    {
        var log = await w.Log(write.Site);
        var registers = await w.Registers(write.Site);
        Assert.Empty((await w.ActAssertCommitted(write)).Changes);
        Assert.Equal(log, await w.Log(write.Site));
        Assert.Equal(registers, await w.Registers(write.Site));
    }

    private static ChangeRef PolicyChange(WriteOutcome<Done> outcome) => outcome.Changes[^1];

    private static async Task<EntityRef> User(SpecWorld w) =>
        (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("One")))).Value;

    private static async Task<(EntityRef Project, EntityRef Profile)> ProjectAndProfile(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Operations"))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "model-file-hash")))).Value;
        return (project, profile);
    }
}
