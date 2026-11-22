using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rules R-1 (a mutable row is a last-writer-wins register) and R-2 (independent fields have
// independent clocks), beyond the worked example of C-013 in Spec/Support/Examples, and case C-016.
// Cases: C-013 (R-1, R-2), C-016 (R-2, R-3).
public sealed class RegisterTests
{
    // ---- C-013: rule tests of R-1 and R-2 -------------------------------------------------------

    [CaseFact("C-013", "R-1")]
    public async Task C013_one_stream_applies_in_sequence_order_so_each_batch_leaves_the_latest_write_so_far()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        string[] titles = ["one", "two", "three"];
        var writes = new List<ChangeRef>();
        foreach (var title in titles)
        {
            writes.Add((await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = title })).Last());
        }

        var stream = await w.CurrentStream(w.A);
        for (var i = 0; i < writes.Count; i++)
        {
            (await w.PullBatch(w.B, w.A, stream, 1)).Got(writes[i]).AssertDisposition(ChangeDisposition.Applied, $"A's write {i + 1} at B");
            Assert.Equal(new Register<string>(titles[i], writes[i].Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-013", "R-1", "R-2")]
    public async Task C013_a_change_that_loses_one_field_and_wins_another_is_applied_and_each_field_keeps_its_own_winner()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = await CreatePageWithPosition(w, "p0");
        await w.Settle();
        await w.Cut(w.A, w.B);

        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a", Position = "pa" })).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var b = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "b" })).Last();
        await w.Heal(w.A, w.B);
        await w.Pull(w.B, w.A);
        await w.Pull(w.A, w.B);

        foreach (var site in new[] { w.A, w.B })
        {
            var view = (await w.Registers(site)).Pages[page.Id];
            Assert.Equal(new Register<string>("b", b.Hlc), view.Title);
            Assert.Equal(new Register<string>("pa", a.Hlc), view.Position);
        }

        (await w.Disposition(w.B, a)).AssertDisposition(
            ChangeDisposition.Applied, "A's change at B, which lost its title to B's later one but won the position (R-2)");
        (await w.Disposition(w.A, b)).AssertDisposition(ChangeDisposition.Applied, "B's later title at A");
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-013", "R-1", "R-2")]
    public async Task C013_a_change_whose_every_field_lost_to_a_higher_hlc_is_recorded_as_superseded_and_changes_no_register()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = await CreatePageWithPosition(w, "p0");
        await w.Settle();
        await w.Cut(w.A, w.B);

        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a", Position = "pa" })).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var b = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "b", Position = "pb" })).Last();
        await w.Heal(w.A, w.B);
        await w.Pull(w.B, w.A);
        await w.Pull(w.A, w.B);

        foreach (var site in new[] { w.A, w.B })
        {
            var view = (await w.Registers(site)).Pages[page.Id];
            Assert.Equal(new Register<string>("b", b.Hlc), view.Title);
            Assert.Equal(new Register<string>("pb", b.Hlc), view.Position);
        }

        (await w.Disposition(w.B, a)).AssertDisposition(ChangeDisposition.Superseded, "A's older change at B, both of whose fields lost");
        (await w.Disposition(w.A, b)).AssertDisposition(ChangeDisposition.Applied, "B's later change at A");
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-013", "R-2")]
    public async Task C013_a_field_that_a_change_does_not_write_keeps_its_value_and_its_own_hlc()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text") { Position = "p0" });
        var page = created.Value.Page;
        var creationHlc = created.Changes[0].Hlc;
        await w.Settle();

        var title = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "t" })).Last();
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var view = (await w.Registers(site)).Pages[page.Id];
            Assert.Equal(new Register<string>("t", title.Hlc), view.Title);
            Assert.Equal(new Register<string>("p0", creationHlc), view.Position);
        }

        var position = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Position = "pb" })).Last();
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var view = (await w.Registers(site)).Pages[page.Id];
            Assert.Equal(new Register<string>("t", title.Hlc), view.Title);
            Assert.Equal(new Register<string>("pb", position.Hlc), view.Position);
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseTheory("C-013", "R-1")]
    [InlineData("project name", true)]
    [InlineData("project name", false)]
    [InlineData("principal display name", true)]
    [InlineData("principal display name", false)]
    [InlineData("document title", true)]
    [InlineData("document title", false)]
    public async Task C013_a_project_name_a_principal_display_name_and_a_document_title_each_hold_the_write_with_the_highest_hlc_at_both_sites(string register, bool bWritesLater)
    {
        await using var w = await SpecWorld.TwoSites();
        Func<SiteRef, string, SiteWrite<Done>> write;
        Func<RegisterState, Register<string>> read;
        switch (register)
        {
            case "project name":
                var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
                write = (site, value) => new UpdateProject(site, w.Admin, project) { Name = value };
                read = r => r.Projects[project.Id].Name;
                break;
            case "principal display name":
                var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("User")))).Value;
                write = (site, value) => new UpdatePrincipal(site, w.Admin, principal) { DisplayName = value };
                read = r => r.Principals[principal.Id].DisplayName;
                break;
            default:
                var docsProject = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "docs", "Docs"))).Value;
                var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, docsProject, "Doc", "doc.txt", "v0"))).Value.Document;
                write = (site, value) => new UpdateDocument(site, w.Admin, document) { Title = value };
                read = r => r.Documents[document.Id].Title;
                break;
        }

        await w.Settle();
        await w.Cut(w.A, w.B);
        var (firstSite, laterSite) = bWritesLater ? (w.A, w.B) : (w.B, w.A);
        var first = (await w.ActAssertCommitted(write(firstSite, "first"))).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var later = (await w.ActAssertCommitted(write(laterSite, "later"))).Last();
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new Register<string>("later", later.Hlc), read(await w.Registers(site)));
        }

        (await w.Disposition(laterSite, first)).AssertDisposition(ChangeDisposition.Superseded, $"the earlier {register} where it arrived second");
        (await w.Disposition(firstSite, later)).AssertDisposition(ChangeDisposition.Applied, $"the later {register}");
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- C-016 -----------------------------------------------------------------------------------

    [CaseTheory("C-016", "R-2", "R-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C016_a_password_changed_at_one_site_and_the_account_disabled_at_the_other_both_hold_at_both_sites(bool passwordFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("User")))).Value;
        await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, user) { Password = "first password", IsEnabled = true });
        await w.Settle();
        var before = (await w.Registers(w.A)).Credentials[user.Id];
        await w.Cut(w.A, w.B);

        ChangeRef password;
        ChangeRef disable;
        if (passwordFirst)
        {
            password = (await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, user) { Password = "second password" })).Last();
            await w.Elapse(TimeSpan.FromSeconds(1));
            disable = (await w.ActAssertCommitted(new SetCredential(w.B, w.Admin, user) { IsEnabled = false })).Last();
        }
        else
        {
            disable = (await w.ActAssertCommitted(new SetCredential(w.B, w.Admin, user) { IsEnabled = false })).Last();
            await w.Elapse(TimeSpan.FromSeconds(1));
            password = (await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, user) { Password = "second password" })).Last();
        }

        await w.Heal(w.A, w.B);
        await w.Settle();

        var atA = (await w.Registers(w.A)).Credentials[user.Id];
        var atB = (await w.Registers(w.B)).Credentials[user.Id];
        Assert.Equal(atA, atB);
        Assert.Equal(password.Hlc, atA.PasswordHash.Hlc);
        Assert.NotEqual(before.PasswordHash.Value, atA.PasswordHash.Value);
        Assert.Equal(new Register<bool>(false, disable.Hlc), atA.IsEnabled);
        Assert.Equal(before.MustChangePassword, atA.MustChangePassword);
        Assert.Equal(before.IsBreakGlass, atA.IsBreakGlass);
        (await w.Disposition(w.B, password)).AssertDisposition(ChangeDisposition.Applied, "A's password change at B");
        (await w.Disposition(w.A, disable)).AssertDisposition(ChangeDisposition.Applied, "B's disable at A");
        Assert.Empty(await w.Removals(w.A));
        Assert.Empty(await w.Removals(w.B));
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- C-016: rule test of R-3 on rows that are not relations ----------------------------------

    [CaseFact("C-016", "R-3")]
    public async Task C016_disabling_a_principal_or_a_credential_and_retiring_a_profile_write_removed_values_and_keep_the_rows()
    {
        await using var w = await SpecWorld.TwoSites();
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("User")))).Value;
        await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, user) { Password = "password", IsEnabled = true });
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat-model")))).Value;
        await w.Settle();

        var disabled = (await w.ActAssertCommitted(new UpdatePrincipal(w.A, w.Admin, user) { IsDisabled = true })).Last();
        var credentialOff = (await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, user) { IsEnabled = false })).Last();
        var retired = (await w.ActAssertCommitted(new UpdateModelProfile(w.A, w.Admin, profile) { IsRetired = true })).Last();
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(new Register<bool>(true, disabled.Hlc), registers.Principals[user.Id].IsDisabled);
            Assert.Equal(new Register<bool>(false, credentialOff.Hlc), registers.Credentials[user.Id].IsEnabled);
            Assert.Equal(new Register<bool>(true, retired.Hlc), registers.ModelProfiles[profile.Id].IsRetired);
            Assert.Empty(await w.Removals(site));
        }

        var enabled = (await w.ActAssertCommitted(new UpdatePrincipal(w.B, w.Admin, user) { IsDisabled = false })).Last();
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new Register<bool>(false, enabled.Hlc), (await w.Registers(site)).Principals[user.Id].IsDisabled);
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    private static async Task<EntityRef> CreatePageWithPosition(SpecWorld w, string position)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        return (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text") { Position = position })).Value.Page;
    }
}
