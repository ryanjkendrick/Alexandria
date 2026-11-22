using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rules R-6 (counters do not replicate), R-7 (a fact about one site is not stored on a shared row),
// R-8 (a collection that grants is rows, not a list) and N-2 (relation rows have derived
// identifiers), read from the replicated model the product describes (never declared here). R-7
// shown at run time needs the embedding role of P0-15, so that test is attached to C-063 (G-7),
// naming G-7, whose hint on the Site row is the fact R-7 places there.
// Cases: C-059 (R-6, R-7), C-068 (R-8, N-2); C-063 (G-7).
public sealed class SchemaTests
{
    /// <summary>The relation rows R-3 names, as the data model names their tables.</summary>
    private static readonly string[] RelationTables =
        ["ProjectMembership", "LocalGroupMembership", "LabelAssignment", "RoleAssignment", "ProjectModelPolicyEntry", "ModelProfileAccessEntry"];

    // ---- C-059 -----------------------------------------------------------------------------------

    [CaseFact("C-059", "R-6", "R-7")]
    public async Task C059_no_replicated_row_carries_a_count_or_a_fact_about_one_site()
    {
        await using var w = await SpecWorld.TwoSites();
        var model = await w.Model();
        var replicated = model.Tables.Where(t => t.IsReplicated).ToList();
        Assert.NotEmpty(replicated);

        AssertNoColumns(replicated, c => c.Role == ColumnRole.Undeclared, "has no declared role; the schema checks read the real model");
        AssertNoColumns(replicated, c => c.Role == ColumnRole.Count, "is a count, which is derived at each site and never replicated (R-6)");
        AssertNoColumns(
            replicated.Where(t => t.Name != "Site"),
            c => c.Role == ColumnRole.SiteFact,
            "is a fact about one site, which lives in a site-local table or on that site's own Site row (R-7)");

        foreach (var table in model.Tables.Where(t => t.Name is "Blob" or "IngestionState" or "GenerationStore"))
        {
            Assert.False(table.IsReplicated, $"R-7: {table.Name} holds what one site has (blob presence, what it indexed, which chunks it keeps) and is site-local.");
        }
    }

    [CaseFact("C-063", "G-7")]
    public async Task C063_a_site_records_the_spaces_it_serves_on_its_own_site_row_and_the_peer_neither_writes_nor_adopts_them()
    {
        await using var w = await SpecWorld.TwoSites();
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(
            w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-file-hash", "settings", 4)))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "model-file-hash") { EmbeddingSpace = space }))).Value;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        var servedByBBefore = (await w.Registers(w.B)).SiteRows[siteB].ServedEmbeddingSpaces;

        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var rows = (await w.Registers(site)).SiteRows;
            Assert.Contains(space, rows[siteA].ServedEmbeddingSpaces.Value);
            Assert.Equal(servedByBBefore, rows[siteB].ServedEmbeddingSpaces);
        }

        Assert.True((await w.Derived(w.A)).Spaces.ContainsKey(space.Id), "A serves the space it was told to.");
        Assert.False((await w.Derived(w.B)).Spaces.ContainsKey(space.Id), "R-7: the role a space has at A is site-local and does not reach B.");
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- C-068 -----------------------------------------------------------------------------------

    [CaseFact("C-068", "R-8", "N-2")]
    public async Task C068_no_replicated_collection_that_grants_is_a_list_and_every_relation_row_has_a_derived_identifier()
    {
        await using var w = await SpecWorld.TwoSites();
        var model = await w.Model();
        var replicated = model.Tables.Where(t => t.IsReplicated).ToList();
        Assert.NotEmpty(replicated);

        AssertNoColumns(replicated, c => c.Role == ColumnRole.Undeclared, "has no declared role; the schema checks read the real model");
        AssertNoColumns(
            replicated,
            c => c.Grants,
            "holds a collection whose members grant, which is one relation row per member and never a list in a register (R-8)");

        foreach (var table in model.Tables.Where(t => t.Relation is not null))
        {
            Assert.True(table.IsReplicated, $"{table.Name} is a relation row of R-3 and is replicated.");
            Assert.Equal(IdentityKind.Derived, table.Identity);
            Assert.NotEmpty(table.Relation!.DerivedFrom);
        }

        foreach (var name in RelationTables)
        {
            var table = Assert.Single(model.Tables, t => t.Name == name);
            Assert.True(table.IsReplicated, $"R-8: {name} is a replicated relation row.");
            Assert.NotNull(table.Relation);
            Assert.Equal(IdentityKind.Derived, table.Identity);
        }

        var scope = Assert.Single(Assert.Single(model.Tables, t => t.Name == "Conversation").Columns, c => c.Name == "ProjectScope");
        Assert.Equal(ColumnRole.ListRegister, scope.Role);
        Assert.False(scope.Grants, "R-8: Conversation.ProjectScope only narrows what its owner may read, so it may stay a single register.");
    }

    private static void AssertNoColumns(IEnumerable<TableDescription> tables, Func<ColumnDescription, bool> offends, string why)
    {
        var found = tables.SelectMany(t => t.Columns.Where(offends).Select(c => $"{t.Name}.{c.Name}")).ToList();
        if (found.Count != 0)
        {
            Assert.Fail($"Expected no replicated column that {why}, but found: {string.Join(", ", found)}.");
        }
    }
}
