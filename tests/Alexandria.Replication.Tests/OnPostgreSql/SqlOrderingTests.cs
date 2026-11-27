using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.RegularExpressions;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Alexandria.Replication.Tests.OnPostgreSql;

// P0-19, part 1, item 5: text is ordered and compared by ordinal wherever a rule or a projection orders
// by it, on both databases, and comparisons on converted value types mean what the model means.
//
// The product orders in memory, with the ordinal comparers of Core, and the database is asked only for
// equality on text, which a deterministic collation (the server's en_US.utf8 in the image CI pins, and
// SQLite's BINARY) decides byte for byte. These tests hold the product to that on PostgreSQL: every
// statement two sites issue through a life that exercises writes, pulls both ways, the jobs, a seed and
// every observation is recorded, and none orders by, takes the least or greatest of, or compares by
// size, a column that holds text or an identifier; the columns it does order and compare by are 64-bit
// integers (sequences, times) and the HLC's ordered bytes. And text that differs only by case, or by
// the composition of an accented letter, is never taken as equal.
public sealed partial class SqlOrderingTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task No_statement_orders_or_compares_by_size_a_column_of_text_or_identifiers()
    {
        var recorder = new SqlRecorder();
        var (a, b, admin) = await DirectSite.CreatePair(databases: TestDatabases.PostgreSql, observer: recorder);
        await using var _ = a;
        await using var __ = b;

        // Keys and names whose ordinal order is not the order of an English collation.
        var zulu = (await a.Site.CreateProject(admin, "Zulu", "Zulu", Cancel)).AssertCommitted();
        var alpha = (await a.Site.CreateProject(admin, "alpha", "émile", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, zulu.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        (await a.Site.AddRevision(admin, page, revision.Id, ValueSet<EntityId>.Empty, "Second", null, Cancel)).AssertCommitted();
        (await a.Site.CreateLabel(admin, "Émile", Cancel)).AssertCommitted();
        (await a.Site.CreateLabel(admin, "emile", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        (await b.Site.CreateProject(admin, "ALPHA", "Alpha", Cancel)).AssertCommitted();
        (await b.Site.Delete(admin, alpha, Cancel)).AssertCommitted();
        await a.PullFrom(b);
        await b.PullFrom(a);
        foreach (var site in new[] { a, b })
        {
            await site.Site.RunRetention(Cancel);
            await site.Site.PruneChangeLog(Cancel);
            await site.Site.CollectChunks(Cancel);
            await site.Site.ReconcileEmbeddings(Cancel);
            await site.Site.ObserveRows(Cancel);
            await site.Site.ObserveLog(Cancel);
            await site.Site.ObserveReplication(Cancel);
            await site.Site.ObserveReport(Cancel);
            await site.Site.ObserveDerived(Cancel);
            await site.Site.ObserveOrphans(Cancel);
            await site.Site.ObserveRemovals(Cancel);
            await site.Site.ObserveProjections(Cancel);
            await site.Site.RecomputeProjections(Cancel);
        }

        await a.Site.ExportSeed(Cancel);

        var types = await ColumnTypes(a);
        var statements = recorder.Statements.ToList();
        Assert.True(statements.Count > 50, $"only {statements.Count} statements were recorded");
        var ordered = new SortedSet<string>(StringComparer.Ordinal);
        var offences = new List<string>();
        foreach (var sql in statements)
        {
            foreach (var column in OrderedOrComparedColumns(sql))
            {
                if (!types.TryGetValue(column, out var columnTypes))
                {
                    continue;
                }

                ordered.Add($"{column}: {string.Join("/", columnTypes)}");
                if (columnTypes.Any(t => t is not ("bigint" or "integer" or "bytea" or "boolean")))
                {
                    offences.Add($"{column} ({string.Join("/", columnTypes)}) in: {sql}");
                }
            }
        }

        Assert.True(offences.Count == 0, string.Join(Environment.NewLine, offences.Distinct()));
        Assert.Contains(ordered, o => o.StartsWith("Sequence:", StringComparison.Ordinal));
    }

    // Equality on text in a statement: an audit event's action, a row's text form of an entity.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task Text_that_differs_by_case_or_by_composition_is_not_equal_in_the_database()
    {
        var (a, b, admin) = await DirectSite.CreatePair(databases: TestDatabases.PostgreSql);
        await using var _ = a;
        await using var __ = b;
        const string Composed = "émile";
        const string Decomposed = "émile";

        Assert.NotEmpty(await a.Read(r => r.AuditEvents(AuditActions.SiteInitialised, default)));
        Assert.Empty(await a.Read(r => r.AuditEvents(AuditActions.SiteInitialised.ToUpperInvariant(), default)));
        Assert.Empty(await a.Read(r => r.AuditEvents(AuditActions.SiteInitialised.ToLowerInvariant(), default)));
        // A project's name is stored as written (a label's is normalised by the rule, so it cannot show this).
        var composed = (await a.Site.CreateProject(admin, "composed", Composed, Cancel)).AssertCommitted();
        var decomposed = (await a.Site.CreateProject(admin, "decomposed", Decomposed, Cancel)).AssertCommitted();
        var projects = (await a.Read(r => r.All<ProjectRow>(default))).ToDictionary(p => p.Id);
        Assert.Equal(Composed, projects[composed.Id].Name);
        Assert.Equal(Decomposed, projects[decomposed.Id].Name);
        Assert.Equal(composed, Assert.Single(await a.Store.FindText(Composed, Cancel), m => m.Table == "Project").Row);
        Assert.Equal(decomposed, Assert.Single(await a.Store.FindText(Decomposed, Cancel), m => m.Table == "Project").Row);
    }

    // The reading of a statement that the test above relies on. No server is needed.
    [Theory]
    [InlineData("SELECT c.\"Id\" FROM \"Change\" AS c ORDER BY c.\"Sequence\" LIMIT @p", "Sequence")]
    [InlineData("SELECT p.\"Id\" FROM \"Project\" AS p ORDER BY p.\"Name\", p.\"Id\"", "Name Id")]
    [InlineData("SELECT max(r.\"Number\") FROM \"RowRemoval\" AS r", "Number")]
    [InlineData("SELECT 1 FROM \"Change\" AS c WHERE c.\"Sequence\" > @after AND c.\"Sequence\" <= @through", "Sequence Sequence")]
    [InlineData("SELECT 1 FROM \"Label\" AS l WHERE @p < l.\"Name\"", "Name")]
    [InlineData("SELECT 1 FROM \"Label\" AS l WHERE l.\"Name\" = @p AND l.\"Name\" <> @q", "")]
    public void A_statement_is_read_for_the_columns_it_orders_and_compares_by_size(string sql, string columns)
    {
        Assert.Equal(columns, string.Join(" ", OrderedOrComparedColumns(sql)));
    }

    /// <summary>The columns of every table of the site's database, by name, with every type a column of that name has.</summary>
    private static async Task<Dictionary<string, SortedSet<string>>> ColumnTypes(DirectSite site)
    {
        await using var connection = new NpgsqlConnection(site.ConnectionString);
        await connection.OpenAsync(Cancel);
        await using var command = new NpgsqlCommand(
            "SELECT column_name, data_type FROM information_schema.columns WHERE table_schema = 'public'", connection);
        await using var reader = await command.ExecuteReaderAsync(Cancel);
        var types = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        while (await reader.ReadAsync(Cancel))
        {
            var name = reader.GetString(0);
            if (!types.TryGetValue(name, out var set))
            {
                types[name] = set = new SortedSet<string>(StringComparer.Ordinal);
            }

            set.Add(reader.GetString(1));
        }

        return types;
    }

    /// <summary>
    /// The quoted column names a statement orders by (ORDER BY), takes the least or greatest of (MIN, MAX),
    /// or compares by size (&lt;, &gt;, &lt;=, &gt;=, BETWEEN) in a WHERE, ON or HAVING.
    /// </summary>
    internal static IEnumerable<string> OrderedOrComparedColumns(string sql)
    {
        foreach (Match order in OrderByRegex().Matches(sql))
        {
            foreach (Match column in QuotedRegex().Matches(order.Groups["list"].Value))
            {
                yield return column.Groups["name"].Value;
            }
        }

        foreach (Match aggregate in MinMaxRegex().Matches(sql))
        {
            yield return aggregate.Groups["name"].Value;
        }

        foreach (Match comparison in ComparisonRegex().Matches(sql))
        {
            yield return comparison.Groups["left"].Success ? comparison.Groups["left"].Value : comparison.Groups["right"].Value;
        }
    }

    [GeneratedRegex(@"ORDER BY (?<list>.+?)(?=\bLIMIT\b|\bOFFSET\b|\)|;|$)", RegexOptions.Singleline)]
    private static partial Regex OrderByRegex();

    [GeneratedRegex("\"(?<name>[A-Za-z_][A-Za-z0-9_]*)\"")]
    private static partial Regex QuotedRegex();

    [GeneratedRegex("\\b(?:min|max)\\s*\\(\\s*(?:[a-z0-9_]+\\.)?\"(?<name>[A-Za-z_][A-Za-z0-9_]*)\"", RegexOptions.IgnoreCase)]
    private static partial Regex MinMaxRegex();

    [GeneratedRegex("(?:\"(?<left>[A-Za-z_][A-Za-z0-9_]*)\"\\s*(?:<=|>=|<(?!>)|>|\\bBETWEEN\\b))|(?:(?:<=|>=|(?<!<)>|<(?!>))\\s*(?:[a-z0-9_]+\\.)?\"(?<right>[A-Za-z_][A-Za-z0-9_]*)\")")]
    private static partial Regex ComparisonRegex();

    /// <summary>Records the text of every statement a store sends.</summary>
    private sealed class SqlRecorder : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Statements { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Statements.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Statements.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Statements.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
