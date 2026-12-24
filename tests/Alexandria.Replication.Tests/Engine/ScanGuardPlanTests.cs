using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;

namespace Alexandria.Replication.Tests.Engine;

// P0-19, part 3: how the guard on scans under the counter reads a plan. It needs no server: each plan
// here is the JSON PostgreSQL gives for EXPLAIN (FORMAT JSON), cut down to the members the guard reads.
public sealed class ScanGuardPlanTests
{
    private static string Plan(string node) => $$"""[ { "Plan": {{node}} } ]""";

    [Fact]
    public void A_sequential_scan_of_a_growing_table_with_a_condition_is_unserved_and_names_the_columns_of_its_condition()
    {
        var scan = Assert.Single(ScanGuard.Unserved(Plan("""{ "Node Type": "Seq Scan", "Relation Name": "PageRevision", "Filter": "(\"PageId\" = $1)" }""")));
        Assert.Equal(("PageRevision", "Seq Scan"), (scan.Table, scan.Node));
        Assert.Equal(["PageId"], scan.Columns);
    }

    [Fact]
    public void A_sequential_scan_with_no_condition_is_a_read_of_the_whole_table()
    {
        var scan = Assert.Single(ScanGuard.Unserved(Plan("""{ "Node Type": "Seq Scan", "Relation Name": "Message" }""")));
        Assert.Empty(scan.Columns);
    }

    [Fact]
    public void An_index_scan_with_an_index_condition_and_a_bitmap_scan_are_served()
    {
        Assert.Empty(ScanGuard.Unserved(Plan(
            """{ "Node Type": "Index Scan", "Relation Name": "PageRevision", "Index Name": "IX_PageRevision_PageId", "Index Cond": "(\"PageId\" = $1)", "Filter": "(\"IsStub\")" }""")));
        Assert.Empty(ScanGuard.Unserved(Plan(
            """{ "Node Type": "Bitmap Heap Scan", "Relation Name": "AuditEvent", "Recheck Cond": "(\"Action\" = $1)", "Plans": [ { "Node Type": "Bitmap Index Scan", "Index Name": "IX_AuditEvent_Action", "Index Cond": "(\"Action\" = $1)" } ] }""")));
    }

    [Fact]
    public void An_index_scan_whose_condition_skips_the_index_first_column_is_unserved()
    {
        var leading = new Dictionary<string, string> { ["PK_BufferedDependency"] = "ChangeId", ["IX_BufferedDependency_Dependency"] = "Dependency" };
        var skip = Assert.Single(ScanGuard.Unserved(
            Plan("""{ "Node Type": "Index Only Scan", "Relation Name": "BufferedDependency", "Index Name": "PK_BufferedDependency", "Index Cond": "(\"Dependency\" = $1)" }"""),
            leading));
        Assert.Equal(["Dependency"], skip.Columns);
        Assert.StartsWith("Index Only Scan that skips", skip.Node, StringComparison.Ordinal);
        Assert.Single(ScanGuard.Unserved(
            Plan("""{ "Node Type": "Bitmap Heap Scan", "Relation Name": "BufferedDependency", "Plans": [ { "Node Type": "Bitmap Index Scan", "Index Name": "PK_BufferedDependency", "Index Cond": "(\"Dependency\" = $1)" } ] }"""),
            leading));
        Assert.Empty(ScanGuard.Unserved(
            Plan("""{ "Node Type": "Index Scan", "Relation Name": "BufferedDependency", "Index Name": "IX_BufferedDependency_Dependency", "Index Cond": "(\"Dependency\" = $1)" }"""),
            leading));
    }

    [Fact]
    public void An_index_read_whole_is_unserved_unless_a_limit_above_it_bounds_it_and_it_filters_nothing()
    {
        var whole = Assert.Single(ScanGuard.Unserved(Plan(
            """{ "Node Type": "Aggregate", "Plans": [ { "Node Type": "Index Only Scan", "Relation Name": "Change", "Index Name": "IX_Change_OriginSiteId_OriginIncarnation_Sequence" } ] }""")));
        Assert.Equal(("Change", "Index Only Scan"), (whole.Table, whole.Node));
        Assert.Empty(ScanGuard.Unserved(Plan(
            """{ "Node Type": "Limit", "Plans": [ { "Node Type": "Index Scan", "Relation Name": "Change", "Index Name": "PK_Change" } ] }""")));
        Assert.Single(ScanGuard.Unserved(Plan(
            """{ "Node Type": "Limit", "Plans": [ { "Node Type": "Index Scan", "Relation Name": "Change", "Index Name": "PK_Change", "Filter": "(\"IsStub\")" } ] }""")));
    }

    [Fact]
    public void A_limit_bounds_an_index_read_whole_only_through_nodes_that_pass_rows_through()
    {
        // A sort, an aggregate or a join reads all of its input before the limit above it takes a row.
        var sorted = Assert.Single(ScanGuard.Unserved(Plan(
            """{ "Node Type": "Limit", "Plans": [ { "Node Type": "Sort", "Parent Relationship": "Outer", "Plans": [ { "Node Type": "GroupAggregate", "Parent Relationship": "Outer", "Plans": [ { "Node Type": "Index Only Scan", "Parent Relationship": "Outer", "Relation Name": "Change", "Index Name": "IX_Change_EntityType" } ] } ] } ] }""")));
        Assert.Equal(("Change", "Index Only Scan"), (sorted.Table, sorted.Node));
        Assert.Single(ScanGuard.Unserved(Plan(
            """{ "Node Type": "Limit", "Plans": [ { "Node Type": "Sort", "Parent Relationship": "Outer", "Plans": [ { "Node Type": "Index Only Scan", "Parent Relationship": "Outer", "Relation Name": "PageRevision", "Index Name": "PK_PageRevision" } ] } ] }""")));
        var joined = ScanGuard.Unserved(Plan(
            """{ "Node Type": "Limit", "Plans": [ { "Node Type": "Merge Join", "Parent Relationship": "Outer", "Plans": [ { "Node Type": "Index Only Scan", "Parent Relationship": "Outer", "Relation Name": "Chunk", "Index Name": "IX_Chunk_GenerationId" }, { "Node Type": "Unique", "Parent Relationship": "Inner", "Plans": [ { "Node Type": "Index Only Scan", "Parent Relationship": "Outer", "Relation Name": "Embedding", "Index Name": "IX_Embedding_GenerationId" } ] } ] } ] }"""));
        Assert.Equal(["Chunk", "Embedding"], joined.Select(s => s.Table).Order(StringComparer.Ordinal));

        // A node that hands rows on as they come keeps the limit's bound; a sub plan hanging from the limit does not.
        Assert.Empty(ScanGuard.Unserved(Plan(
            """{ "Node Type": "Limit", "Plans": [ { "Node Type": "Gather", "Parent Relationship": "Outer", "Plans": [ { "Node Type": "Index Scan", "Parent Relationship": "Outer", "Relation Name": "Change", "Index Name": "PK_Change" } ] } ] }""")));
        Assert.Single(ScanGuard.Unserved(Plan(
            """{ "Node Type": "Limit", "Plans": [ { "Node Type": "Aggregate", "Parent Relationship": "InitPlan", "Plans": [ { "Node Type": "Index Only Scan", "Parent Relationship": "Outer", "Relation Name": "Change", "Index Name": "PK_Change" } ] }, { "Node Type": "Result", "Parent Relationship": "Outer" } ] }""")));
        Assert.Single(ScanGuard.Unserved(Plan(
            """{ "Node Type": "Limit", "Plans": [ { "Node Type": "Index Only Scan", "Parent Relationship": "InitPlan", "Relation Name": "Change", "Index Name": "PK_Change" }, { "Node Type": "Result", "Parent Relationship": "Outer" } ] }""")));
    }

    [Fact]
    public void A_table_that_stays_small_and_the_table_a_statement_writes_are_not_judged()
    {
        Assert.Empty(ScanGuard.Unserved(Plan("""{ "Node Type": "Seq Scan", "Relation Name": "ReplicationPeer", "Filter": "(\"SiteId\" = $1)" }""")));
        Assert.Empty(ScanGuard.Unserved(Plan(
            """{ "Node Type": "ModifyTable", "Relation Name": "Change", "Plans": [ { "Node Type": "Index Scan", "Relation Name": "Change", "Index Cond": "(\"Id\" = $1)" } ] }""")));
    }

    [Fact]
    public void Every_known_scan_is_of_one_statement_shape_and_has_a_reason_a_cost_and_an_owner()
    {
        Assert.All(ScanGuard.KnownScans, known =>
        {
            Assert.False(string.IsNullOrWhiteSpace(known.Reason));
            Assert.False(string.IsNullOrWhiteSpace(known.Cost));
            Assert.False(string.IsNullOrWhiteSpace(known.Owner));
            Assert.DoesNotContain(known.Table, ScanGuard.SmallTables.Keys);
            Assert.Equal(known.Shape, Assert.Single(StatementInventory.Shapes(known.Shape)));
            Assert.Contains($"FROM \"{known.Table}\"", known.Shape, StringComparison.Ordinal);
        });
        Assert.Equal(
            ScanGuard.KnownScans.Count,
            ScanGuard.KnownScans.DistinctBy(k => (k.Shape, k.Table, string.Join(',', k.Columns.Order(StringComparer.Ordinal)))).Count());
    }

    [Fact]
    public void A_known_scan_is_known_only_in_the_statement_it_was_given_for()
    {
        var known = ScanGuard.KnownScans.First(k => k.Table == "Message");
        Assert.Same(known, ScanGuard.Known(known.Shape, "Message", known.Columns));
        Assert.Null(ScanGuard.Known("""SELECT count(*) FROM "Message" AS m""", "Message", known.Columns));
        Assert.Null(ScanGuard.Known(known.Shape, "Message", new HashSet<string> { "ConversationId" }));
        Assert.Null(ScanGuard.Known(known.Shape, "Conversation", known.Columns));
    }
}

// P0-19, part 3: the guard on ordering lets through, by their whole shape, only the statements that step through
// the change log's index to find each stream's lowest sequence; the same statement ordered otherwise is not let through.
public sealed class SqlOrderingIndexWalkTests
{
    [Fact]
    public void The_steps_of_the_walk_are_let_through_by_their_whole_shape_and_nothing_else_is()
    {
        Assert.Equal(3, SqlOrderingGuard.IndexWalks.Count);
        Assert.All(SqlOrderingGuard.IndexWalks.Keys, walk => Assert.True(SqlOrderingGuard.IsIndexWalk(walk.Replace("@p", "@__site_0", StringComparison.Ordinal))));
        var types = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["OriginSiteId"] = new HashSet<string> { "uuid" },
            ["OriginIncarnation"] = new HashSet<string> { "uuid" },
            ["Sequence"] = new HashSet<string> { "bigint" },
        };
        Assert.Empty(SqlOrderingGuard.Offences(SqlOrderingGuard.IndexWalks.Keys, types));

        var otherwise = """SELECT c."OriginSiteId" AS "OriginSite", c."OriginIncarnation", c."Sequence" FROM "Change" AS c ORDER BY c."OriginIncarnation", c."Sequence" LIMIT 1""";
        Assert.False(SqlOrderingGuard.IsIndexWalk(otherwise));
        Assert.NotEmpty(SqlOrderingGuard.Offences([otherwise], types));
        Assert.False(SqlOrderingGuard.IsIndexWalk(SqlOrderingGuard.IndexWalks.Keys.First() + "; SELECT 1"));
    }

    // The text is the framework's, with its line ends, as a run on PostgreSQL recorded it.
    [Fact]
    public void The_frameworks_read_of_its_own_history_is_let_through_by_its_whole_shape_and_no_other_read_of_it_is()
    {
        const string Read = "SELECT \"MigrationId\", \"ProductVersion\"\nFROM \"__EFMigrationsHistory\"\nORDER BY \"MigrationId\";";
        var types = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { ["MigrationId"] = new HashSet<string> { "character varying" } };
        Assert.Single(SqlOrderingGuard.FrameworkReads);

        Assert.Empty(SqlOrderingGuard.Offences([Read], types));

        Assert.All(
            [
                "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\"",
                Read.Replace(";", " DESC;", StringComparison.Ordinal),
                Read + " SELECT max(\"MigrationId\") FROM \"__EFMigrationsHistory\"",
            ],
            other => Assert.NotEmpty(SqlOrderingGuard.Offences([other], types)));
    }
}
