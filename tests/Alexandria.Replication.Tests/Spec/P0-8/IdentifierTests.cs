using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rules N-1 (identifiers need no coordination) and N-2 (rows that two sites can create
// independently have derived identifiers).
// - C-052 (N-1, N-2), at P0-8, where the only write is the creation of a project: identifiers made
//   at two disconnected sites never collide, and each is a UUID v7.
// - C-066 (R-3, N-2), at P0-9, with principals, labels and relation rows: derived identifiers are
//   version 8 and differ whenever their inputs do; a label and a relation row created at both sites
//   are one row; the lowest site id is the lowest as unsigned big-endian bytes; only a creation
//   contests a row's coordinates.
// - C-124 (N-2, D-7), at P0-15, with chunking configurations and embedding spaces.
// That a derived identifier differs whenever its inputs do cannot be shown at P0-8, which creates
// no derived row; its tests are on C-066 and C-124. The version-7 keys of the other kinds of row are
// asserted on C-121 and C-112 (CoordinateTests). Label normalisation is not tested: the documents
// do not define it.
public sealed class IdentifierTests
{
    private static readonly ChunkingSettings Settings1 = new("words", 200, 400, 20);
    private static readonly ChunkingSettings Settings2 = new("words", 300, 500, 30);
    private static readonly EmbeddingSpaceSpec Space1 = new(ModelBackend.Builtin, "model-file-hash", "mean-pooling", 4);
    private static readonly EmbeddingSpaceSpec Space2 = new(ModelBackend.Builtin, "model-file-hash", "cls-pooling", 4);

    // ---- C-052 ------------------------------------------------------------------------------

    [CaseFact("C-052", "N-1")]
    public async Task C052_identifiers_generated_at_two_disconnected_sites_in_the_same_millisecond_never_collide_and_are_uuid_v7()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Cut(w.A, w.B);

        // No time passes while the 400 projects are created, so identifiers that took their
        // randomness from identically seeded sources would collide.
        var ids = new List<EntityId>();
        for (var i = 0; i < 200; i++)
        {
            ids.Add((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"a{i}", $"A {i}"))).Value.Id);
            ids.Add((await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, $"b{i}", $"B {i}"))).Value.Id);
        }

        Assert.Equal(400, ids.Distinct().Count());
        Assert.All(ids, id => Assert.True(Uuid.Version(id) == 7 && Uuid.HasRfcVariant(id), $"N-1: {id} is not a UUID v7."));
    }

    // ---- N-2, on C-066 ----------------------------------------------------------------------

    [CaseFact("C-066", "N-2")]
    public async Task N2_a_principal_label_or_relation_row_has_a_version_8_identifier_that_differs_whenever_its_inputs_do()
    {
        await using var w = await SpecWorld.TwoSites();
        var principals = new List<EntityRef>();
        foreach (var spec in new PrincipalSpec[]
        {
            new PrincipalSpec.DirectoryUser("ad", "corp", "g1", "One"),
            new PrincipalSpec.DirectoryUser("ad", "corp", "g2", "Two"),
            new PrincipalSpec.DirectoryUser("ad", "other", "g1", "Three"),
            new PrincipalSpec.DirectoryUser("ldap", "corp", "g1", "Four"),

            // Joined without lengths, "ad" + "corp" and "adc" + "orp" give the same bytes.
            new PrincipalSpec.DirectoryUser("adc", "orp", "g1", "Five"),
            new PrincipalSpec.DirectoryGroup("ad", "corp", "grp1", "Group"),
        })
        {
            principals.Add((await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, spec))).Value);
        }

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
        AssertDistinctVersion8(principals, labels, [viewer1, viewer2]);
    }

    [CaseTheory("C-066", "N-2")]
    [InlineData("A", true)]
    [InlineData("A", false)]
    [InlineData("B", true)]
    [InlineData("B", false)]
    public async Task N2_a_label_and_a_relation_row_created_at_both_sites_are_one_row_whose_register_merges_and_whose_coordinates_are_the_lowest_sites(
        string lowerSite, bool firstAtLower)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var (lower, higher) = Order(w, lowerSite);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var member = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Member")))).Value;
        await w.Settle();
        var baseline = new Dictionary<SiteRef, RegisterState> { [w.A] = await w.Registers(w.A), [w.B] = await w.Registers(w.B) };
        await w.Cut(w.A, w.B);

        var first = firstAtLower ? lower : higher;
        var second = firstAtLower ? higher : lower;
        var firstLabel = await w.ActAssertCommitted(new CreateLabel(first, w.Admin, "release-notes"));
        var firstMembership = await w.ActAssertCommitted(new SetMember(first, w.Admin, new Relation.ProjectMembership(project, member, ProjectRole.Viewer)));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var secondLabel = await w.ActAssertCommitted(new CreateLabel(second, w.Admin, "release-notes"));
        var secondMembership = await w.ActAssertCommitted(new SetMember(second, w.Admin, new Relation.ProjectMembership(project, member, ProjectRole.Editor)));
        var lowerLabel = firstAtLower ? firstLabel : secondLabel;
        var lowerMembership = firstAtLower ? firstMembership : secondMembership;

        await w.Heal(w.A, w.B);
        await w.Settle();

        Assert.Equal(firstLabel.Value, secondLabel.Value);
        Assert.Equal(firstMembership.Value, secondMembership.Value);
        foreach (var site in new[] { w.A, w.B })
        {
            var r = await w.Registers(site);
            Assert.Equal(baseline[site].Labels.Count + 1, r.Labels.Count);
            Assert.Equal(baseline[site].Relations.Count + 1, r.Relations.Count);
            Assert.Equal(lowerLabel.Last().Coordinates, r.Labels[lowerLabel.Value.Id].Origin);
            var membership = r.Relations[lowerMembership.Value.Id];
            Assert.Equal(lowerMembership.Changes[0].Coordinates, membership.Origin);
            Assert.Equal(new Register<ProjectRole>(ProjectRole.Editor, secondMembership.Hlc!.Value), membership.Role);
        }

        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseTheory("C-066", "N-2")]
    [InlineData("00000001-0000-0000-0000-000000000000", "01000000-0000-0000-0000-000000000000", "A")]
    [InlineData("00000001-0000-0000-0000-000000000000", "01000000-0000-0000-0000-000000000000", "B")]
    [InlineData("7fffffff-ffff-ffff-ffff-ffffffffffff", "80000000-0000-0000-0000-000000000000", "A")]
    [InlineData("7fffffff-ffff-ffff-ffff-ffffffffffff", "80000000-0000-0000-0000-000000000000", "B")]
    [InlineData("00000000-0000-0000-0000-ffffffffffff", "00000001-0000-0000-0000-000000000000", "A")]
    [InlineData("00000000-0000-0000-0000-ffffffffffff", "00000001-0000-0000-0000-000000000000", "B")]
    public async Task N2_the_lowest_site_id_is_the_lowest_as_unsigned_big_endian_bytes(string lowerGuid, string higherGuid, string lowerSite)
    {
        // Each pair orders one way as unsigned big-endian bytes (N-1) and the other way as
        // little-endian bytes, as signed integers, or by the last six bytes first.
        var lowerId = new SiteId(Guid.Parse(lowerGuid));
        var higherId = new SiteId(Guid.Parse(higherGuid));
        var a = new SiteSpec("A") { Id = lowerSite == "A" ? lowerId : higherId };
        var b = new SiteSpec("B") { Id = lowerSite == "A" ? higherId : lowerId };
        await using var w = await SpecWorld.Create(WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([a, b]) });
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var member = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Member")))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var atA = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, member, ProjectRole.Viewer)));
        var atB = await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectMembership(project, member, ProjectRole.Viewer)));
        await w.Heal(w.A, w.B);
        await w.Settle();

        var fromLower = lowerSite == "A" ? atA : atB;
        foreach (var site in new[] { w.A, w.B })
        {
            var row = (await w.Registers(site)).Relations[fromLower.Value.Id];
            Assert.Equal(fromLower.Changes[0].Coordinates, row.Origin);
            Assert.Equal(lowerId, row.Origin.Origin);
        }

        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-066", "N-2")]
    public async Task N2_only_a_creation_contests_a_rows_coordinates_and_a_later_write_at_the_lower_site_leaves_the_creators()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var member = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Member")))).Value;
        await w.Settle();

        // B, the higher site, creates the row; A, the lower, receives it and then writes to it.
        var created = await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectMembership(project, member, ProjectRole.Viewer)));
        await w.Settle();
        var updated = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, member, ProjectRole.Editor)));
        await w.Settle();

        Assert.Equal(created.Value, updated.Value);
        foreach (var site in new[] { w.A, w.B })
        {
            var row = (await w.Registers(site)).Relations[created.Value.Id];
            Assert.Equal(created.Changes[0].Coordinates, row.Origin);
            Assert.Equal(new Register<ProjectRole>(ProjectRole.Editor, updated.Hlc!.Value), row.Role);
        }

        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- N-2, on C-124 ----------------------------------------------------------------------

    [CaseFact("C-124", "N-2")]
    public async Task N2_a_chunking_configuration_or_embedding_space_has_a_version_8_identifier_that_differs_whenever_its_inputs_do()
    {
        await using var w = await SpecWorld.TwoSites();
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

        AssertDistinctVersion8(configurations, spaces);
    }

    [CaseTheory("C-124", "N-2")]
    [InlineData("A", true)]
    [InlineData("A", false)]
    [InlineData("B", true)]
    [InlineData("B", false)]
    public async Task N2_the_same_principal_configuration_and_space_created_at_both_sites_are_one_row_whose_registers_merge_and_whose_other_fields_follow_the_lowest_site_id(
        string lowerSite, bool firstAtLower)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var (lower, higher) = Order(w, lowerSite);
        var lowerId = (await w.Replication(lower)).Site;
        await w.Settle();
        var baseline = new Dictionary<SiteRef, RegisterState> { [w.A] = await w.Registers(w.A), [w.B] = await w.Registers(w.B) };
        await w.Cut(w.A, w.B);

        var first = firstAtLower ? lower : higher;
        var second = firstAtLower ? higher : lower;
        var firstCreations = await CreateDerivedRows(w, first);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var secondCreations = await CreateDerivedRows(w, second);
        var lowerCreations = firstAtLower ? firstCreations : secondCreations;
        var lowerProbes = (await w.Registers(lower)).EmbeddingSpaces[lowerCreations.Space.Value.Id].ProbeVectors;

        await w.Heal(w.A, w.B);
        await w.Settle();

        Assert.Equal(firstCreations.Principal.Value, secondCreations.Principal.Value);
        Assert.Equal(firstCreations.Configuration.Value, secondCreations.Configuration.Value);
        Assert.Equal(firstCreations.Space.Value, secondCreations.Space.Value);
        foreach (var site in new[] { w.A, w.B })
        {
            var before = baseline[site];
            var r = await w.Registers(site);
            Assert.Equal(before.Principals.Count + 1, r.Principals.Count);
            Assert.Equal(before.ChunkingConfigurations.Count + 1, r.ChunkingConfigurations.Count);
            Assert.Equal(before.EmbeddingSpaces.Count + 1, r.EmbeddingSpaces.Count);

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
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // The setting's value names a chunking configuration, which exists only from P0-15.
    [CaseTheory("C-124", "N-2")]
    [InlineData("A", true)]
    [InlineData("A", false)]
    [InlineData("B", true)]
    [InlineData("B", false)]
    public async Task N2_a_global_setting_written_at_both_sites_is_one_row_whose_register_keeps_the_later_write_whichever_site_has_the_lower_id(
        string lowerSite, bool laterAtLower)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var (lower, higher) = Order(w, lowerSite);
        var c1 = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings1))).Value;
        var c2 = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings2))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var earlierSite = laterAtLower ? higher : lower;
        var laterSite = laterAtLower ? lower : higher;
        await w.ActAssertCommitted(new SetGlobalSetting(earlierSite, w.Admin, SettingKeys.ActiveChunkingConfigurationId, c1.Id.ToString()));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var later = await w.ActAssertCommitted(new SetGlobalSetting(laterSite, w.Admin, SettingKeys.ActiveChunkingConfigurationId, c2.Id.ToString()));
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

    // ---- Helpers -----------------------------------------------------------------------------

    private sealed record DerivedCreations(
        WriteOutcome<EntityRef> Principal,
        WriteOutcome<EntityRef> Configuration,
        WriteOutcome<EntityRef> Space);

    private static async Task<DerivedCreations> CreateDerivedRows(SpecWorld w, SiteRef site) =>
        new(
            await w.ActAssertCommitted(new CreatePrincipal(site, w.Admin, new PrincipalSpec.DirectoryUser("ad", "corp", "g1", $"User at {site}"))),
            await w.ActAssertCommitted(new CreateChunkingConfiguration(site, w.Admin, Settings1)),
            await w.ActAssertCommitted(new CreateEmbeddingSpace(site, w.Admin, Space1)));

    private static (SiteRef Lower, SiteRef Higher) Order(SpecWorld w, string lowerSite) =>
        lowerSite == "A" ? (w.A, w.B) : (w.B, w.A);

    private static void AssertDistinctVersion8(params IReadOnlyList<EntityRef>[] groups)
    {
        foreach (var group in groups)
        {
            Assert.Equal(group.Count, group.Distinct().Count());
            foreach (var id in group)
            {
                Assert.True(Uuid.Version(id.Id) == 8 && Uuid.HasRfcVariant(id.Id), $"N-2: {id} is not a version-8 UUID.");
            }
        }
    }

    // The version and variant fields of an identifier, read as RFC 9562 lays them out.
    private static class Uuid
    {
        public static int Version(EntityId id) => id.Value.ToByteArray(bigEndian: true)[6] >> 4;

        public static bool HasRfcVariant(EntityId id) => (id.Value.ToByteArray(bigEndian: true)[8] & 0xC0) == 0x80;
    }
}
