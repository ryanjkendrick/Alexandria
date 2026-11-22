using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rules N-1 (identifiers need no coordination) and N-2 (rows that two sites can create
// independently have derived identifiers), case C-052. The coordinates a twice-created derived row
// records are asserted here under N-2, whose "every other field of the creation follows the
// creation from the lowest site id" they are; N-3 states the same for them.
public sealed class IdentifierTests
{
    private static readonly ChunkingSettings Settings1 = new("words", 200, 400, 20);
    private static readonly ChunkingSettings Settings2 = new("words", 300, 500, 30);
    private static readonly EmbeddingSpaceSpec Space1 = new(ModelBackend.Builtin, "model-file-hash", "mean-pooling", 4);
    private static readonly EmbeddingSpaceSpec Space2 = new(ModelBackend.Builtin, "model-file-hash", "cls-pooling", 4);

    [CaseFact("C-052", "N-1")]
    public async Task C052_identifiers_generated_at_two_disconnected_sites_never_collide()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var pages = new List<EntityId>();
        var revisions = new List<EntityId>();
        var conversations = new List<EntityId>();
        foreach (var site in new[] { w.A, w.B })
        {
            for (var i = 0; i < 50; i++)
            {
                var created = (await w.ActAssertCommitted(new CreatePage(site, w.Admin, project, $"Page {site} {i}", "Text"))).Value;
                var added = (await w.ActAssertCommitted(new AddRevision(site, w.Admin, created.Page, created.Revision, "More"))).Value;
                var conversation = (await w.ActAssertCommitted(new CreateConversation(site, w.Admin, ConversationKind.Documents))).Value;
                pages.Add(created.Page.Id);
                revisions.Add(created.Revision.Id);
                revisions.Add(added.Id);
                conversations.Add(conversation.Id);
            }
        }

        await w.Heal(w.A, w.B);
        await w.Settle();

        var all = pages.Concat(revisions).Concat(conversations).ToList();
        Assert.Equal(400, all.Count);
        Assert.Equal(all.Count, all.Distinct().Count());
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(pages.ToHashSet(), registers.Pages.Keys.ToHashSet());
            Assert.Equal(revisions.ToHashSet(), registers.Revisions.Keys.ToHashSet());
            Assert.Equal(conversations.ToHashSet(), registers.Conversations.Keys.ToHashSet());
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseFact("C-052", "N-1")]
    public async Task C052_a_row_created_by_a_user_action_has_a_version_7_identifier_made_at_its_origin_and_kept_by_the_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Document", "doc.txt", "Content"))).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "notes.txt", "Notes"))).Value;
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("User")))).Value;
        var group = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalGroup("Group")))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.General))).Value;
        var message = (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.User, "Question"))).Value;
        var audit = (await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "viewed") { Target = page })).Value;
        await w.Settle();

        foreach (var id in new[] { project, page, revision, document.Document, document.Version, attachment, user, group, conversation, message, audit })
        {
            Assert.True(Uuid.Version(id.Id) == 7 && Uuid.HasRfcVariant(id.Id), $"N-1: {id} is not a UUID v7.");
        }

        var atB = await w.Registers(w.B);
        Assert.True(atB.Projects.ContainsKey(project.Id));
        Assert.True(atB.Pages.ContainsKey(page.Id));
        Assert.True(atB.Revisions.ContainsKey(revision.Id));
        Assert.True(atB.Documents.ContainsKey(document.Document.Id));
        Assert.True(atB.Revisions.ContainsKey(document.Version.Id));
        Assert.True(atB.Attachments.ContainsKey(attachment.Id));
        Assert.True(atB.Principals.ContainsKey(user.Id));
        Assert.True(atB.Principals.ContainsKey(group.Id));
        Assert.True(atB.Conversations.ContainsKey(conversation.Id));
        Assert.True(atB.Messages.ContainsKey(message.Id));
        Assert.True(atB.AuditEvents.ContainsKey(audit.Id));
        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseFact("C-052", "N-2")]
    public async Task C052_a_row_two_sites_can_create_has_a_version_8_identifier_derived_from_its_inputs()
    {
        await using var w = await SpecWorld.TwoSites();
        var principals = new List<EntityRef>();
        foreach (var spec in new PrincipalSpec[]
        {
            new PrincipalSpec.DirectoryUser("ad", "corp", "g1", "One"),
            new PrincipalSpec.DirectoryUser("ad", "corp", "g2", "Two"),
            new PrincipalSpec.DirectoryUser("ad", "other", "g1", "Three"),
            new PrincipalSpec.DirectoryUser("ldap", "corp", "g1", "Four"),
            new PrincipalSpec.DirectoryGroup("ad", "corp", "grp1", "Group"),
        })
        {
            principals.Add((await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, spec))).Value);
        }

        var configurations = new[]
        {
            (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings1))).Value,
            (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings2))).Value,
        };
        var spaces = new[]
        {
            (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, Space1))).Value,
            (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, Space2))).Value,
        };
        var labels = new[]
        {
            (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "alpha"))).Value,
            (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "beta"))).Value,
        };

        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var u1 = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("U1")))).Value;
        var u2 = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("U2")))).Value;
        var viewer1 = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, u1, ProjectRole.Viewer)))).Value;
        var viewer2 = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, u2, ProjectRole.Viewer)))).Value;
        var editor1 = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, u1, ProjectRole.Editor)))).Value;

        Assert.Equal(viewer1, editor1);
        foreach (var group in new IReadOnlyList<EntityRef>[] { principals, configurations, spaces, labels, [viewer1, viewer2] })
        {
            Assert.Equal(group.Count, group.Distinct().Count());
            foreach (var id in group)
            {
                Assert.True(Uuid.Version(id.Id) == 8 && Uuid.HasRfcVariant(id.Id), $"N-2: {id} is not a version-8 UUID.");
            }
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseTheory("C-052", "N-2")]
    [InlineData("A", true)]
    [InlineData("A", false)]
    [InlineData("B", true)]
    [InlineData("B", false)]
    public async Task C052_the_same_derived_row_created_at_both_sites_is_one_row_whose_registers_merge_and_whose_other_fields_follow_the_lowest_site_id(
        string lowerSite, bool firstAtLower)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var lower = lowerSite == "A" ? w.A : w.B;
        var higher = lowerSite == "A" ? w.B : w.A;
        var lowerId = (await w.Replication(lower)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var member = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Member")))).Value;
        await w.Settle();
        var baseline = new Dictionary<SiteRef, RegisterState> { [w.A] = await w.Registers(w.A), [w.B] = await w.Registers(w.B) };
        await w.Cut(w.A, w.B);

        var first = firstAtLower ? lower : higher;
        var second = firstAtLower ? higher : lower;
        var firstCreations = await CreateDerivedRows(w, first, project, member, ProjectRole.Viewer);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var secondCreations = await CreateDerivedRows(w, second, project, member, ProjectRole.Editor);
        var lowerCreations = firstAtLower ? firstCreations : secondCreations;
        var lowerProbes = (await w.Registers(lower)).EmbeddingSpaces[lowerCreations.Space.Value.Id].ProbeVectors;

        await w.Heal(w.A, w.B);
        await w.Settle();

        Assert.Equal(firstCreations.Principal.Value, secondCreations.Principal.Value);
        Assert.Equal(firstCreations.Configuration.Value, secondCreations.Configuration.Value);
        Assert.Equal(firstCreations.Space.Value, secondCreations.Space.Value);
        Assert.Equal(firstCreations.Label.Value, secondCreations.Label.Value);
        Assert.Equal(firstCreations.Membership.Value, secondCreations.Membership.Value);

        foreach (var site in new[] { w.A, w.B })
        {
            var before = baseline[site];
            var r = await w.Registers(site);
            Assert.Equal(before.Principals.Count + 1, r.Principals.Count);
            Assert.Equal(before.ChunkingConfigurations.Count + 1, r.ChunkingConfigurations.Count);
            Assert.Equal(before.EmbeddingSpaces.Count + 1, r.EmbeddingSpaces.Count);
            Assert.Equal(before.Labels.Count + 1, r.Labels.Count);
            Assert.Equal(before.Relations.Count + 1, r.Relations.Count);

            var principal = r.Principals[lowerCreations.Principal.Value.Id];
            Assert.Equal(lowerCreations.Principal.Last().Coordinates, principal.Origin);
            Assert.Equal(new Register<string>($"User at {second}", secondCreations.Principal.Hlc!.Value), principal.DisplayName);

            var configuration = r.ChunkingConfigurations[lowerCreations.Configuration.Value.Id];
            Assert.Equal(lowerCreations.Configuration.Last().Coordinates, configuration.Origin);
            Assert.Equal(Settings1, configuration.Settings);

            var space = r.EmbeddingSpaces[lowerCreations.Space.Value.Id];
            Assert.Equal(lowerCreations.Space.Last().Coordinates, space.Origin);
            Assert.Equal(lowerId, space.ProbeSiteId);
            Assert.Equal(lowerProbes, space.ProbeVectors);

            Assert.Equal(lowerCreations.Label.Last().Coordinates, r.Labels[lowerCreations.Label.Value.Id].Origin);

            var membership = r.Relations[lowerCreations.Membership.Value.Id];
            Assert.Equal(lowerCreations.Membership.Changes[0].Coordinates, membership.Origin);
            Assert.Equal(new Register<ProjectRole>(ProjectRole.Editor, secondCreations.Membership.Hlc!.Value), membership.Role);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseTheory("C-052", "N-1", "N-2")]
    [InlineData("00000001-0000-0000-0000-000000000000", "01000000-0000-0000-0000-000000000000", "A")]
    [InlineData("00000001-0000-0000-0000-000000000000", "01000000-0000-0000-0000-000000000000", "B")]
    [InlineData("7fffffff-ffff-ffff-ffff-ffffffffffff", "80000000-0000-0000-0000-000000000000", "A")]
    [InlineData("7fffffff-ffff-ffff-ffff-ffffffffffff", "80000000-0000-0000-0000-000000000000", "B")]
    [InlineData("00000000-0000-0000-0000-ffffffffffff", "00000001-0000-0000-0000-000000000000", "A")]
    [InlineData("00000000-0000-0000-0000-ffffffffffff", "00000001-0000-0000-0000-000000000000", "B")]
    public async Task C052_the_lowest_site_id_is_the_lowest_as_unsigned_big_endian_bytes(string lowerGuid, string higherGuid, string lowerSite)
    {
        // Each pair orders one way as unsigned big-endian bytes and the other way as little-endian
        // bytes, as signed integers, or by the last six bytes first.
        var lowerId = new SiteId(Guid.Parse(lowerGuid));
        var higherId = new SiteId(Guid.Parse(higherGuid));
        var a = new SiteSpec("A") { Id = lowerSite == "A" ? lowerId : higherId };
        var b = new SiteSpec("B") { Id = lowerSite == "A" ? higherId : lowerId };
        await using var w = await SpecWorld.Create(WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([a, b]) });
        await w.Cut(w.A, w.B);

        var atA = await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, Space1));
        var atB = await w.ActAssertCommitted(new CreateEmbeddingSpace(w.B, w.Admin, Space1));
        await w.Heal(w.A, w.B);
        await w.Settle();

        var fromLower = lowerSite == "A" ? atA : atB;
        foreach (var site in new[] { w.A, w.B })
        {
            var space = (await w.Registers(site)).EmbeddingSpaces[fromLower.Value.Id];
            Assert.Equal(lowerId, space.ProbeSiteId);
            Assert.Equal(fromLower.Last().Coordinates, space.Origin);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseTheory("C-052", "N-2")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C052_a_global_setting_written_at_both_sites_is_one_row_whose_register_keeps_the_later_write_not_the_lowest_sites(string lowerSite)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var lower = lowerSite == "A" ? w.A : w.B;
        var higher = lowerSite == "A" ? w.B : w.A;
        var c1 = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings1))).Value;
        var c2 = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings2))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new SetGlobalSetting(lower, w.Admin, SettingKeys.ActiveChunkingConfigurationId, c1.Id.ToString()));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var later = await w.ActAssertCommitted(new SetGlobalSetting(higher, w.Admin, SettingKeys.ActiveChunkingConfigurationId, c2.Id.ToString()));
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(
                new Register<string>(c2.Id.ToString(), later.Hlc!.Value),
                (await w.Registers(site)).Settings[SettingKeys.ActiveChunkingConfigurationId]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    private sealed record DerivedCreations(
        WriteOutcome<EntityRef> Principal,
        WriteOutcome<EntityRef> Configuration,
        WriteOutcome<EntityRef> Space,
        WriteOutcome<EntityRef> Label,
        WriteOutcome<EntityRef> Membership);

    private static async Task<DerivedCreations> CreateDerivedRows(SpecWorld w, SiteRef site, EntityRef project, EntityRef member, ProjectRole role) =>
        new(
            await w.ActAssertCommitted(new CreatePrincipal(site, w.Admin, new PrincipalSpec.DirectoryUser("ad", "corp", "g1", $"User at {site}"))),
            await w.ActAssertCommitted(new CreateChunkingConfiguration(site, w.Admin, Settings1)),
            await w.ActAssertCommitted(new CreateEmbeddingSpace(site, w.Admin, Space1)),
            await w.ActAssertCommitted(new CreateLabel(site, w.Admin, "release-notes")),
            await w.ActAssertCommitted(new SetMember(site, w.Admin, new Relation.ProjectMembership(project, member, role))));

    // The version and variant fields of an identifier, read as RFC 9562 lays them out.
    private static class Uuid
    {
        public static int Version(EntityId id) => id.Value.ToByteArray(bigEndian: true)[6] >> 4;

        public static bool HasRfcVariant(EntityId id) => (id.Value.ToByteArray(bigEndian: true)[8] & 0xC0) == 0x80;
    }
}
