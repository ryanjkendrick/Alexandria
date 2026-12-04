using Alexandria.Simulation.Hosting;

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
    public void A_table_that_stays_small_and_the_table_a_statement_writes_are_not_judged()
    {
        Assert.Empty(ScanGuard.Unserved(Plan("""{ "Node Type": "Seq Scan", "Relation Name": "ReplicationPeer", "Filter": "(\"SiteId\" = $1)" }""")));
        Assert.Empty(ScanGuard.Unserved(Plan(
            """{ "Node Type": "ModifyTable", "Relation Name": "Change", "Plans": [ { "Node Type": "Index Scan", "Relation Name": "Change", "Index Cond": "(\"Id\" = $1)" } ] }""")));
    }

    [Fact]
    public void Every_known_scan_has_a_reason_and_names_a_table_that_grows()
    {
        Assert.All(ScanGuard.KnownScans, known =>
        {
            Assert.False(string.IsNullOrWhiteSpace(known.Reason));
            Assert.DoesNotContain(known.Table, ScanGuard.SmallTables.Keys);
        });
        Assert.Equal(ScanGuard.KnownScans.Count, ScanGuard.KnownScans.DistinctBy(k => (k.Table, string.Join(',', k.Columns.Order(StringComparer.Ordinal)))).Count());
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
}
