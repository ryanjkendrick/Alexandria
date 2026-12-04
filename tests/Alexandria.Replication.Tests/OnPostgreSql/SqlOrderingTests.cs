using System.Collections.Concurrent;
using System.Data.Common;
using Alexandria.Core;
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
// SQLite's BINARY) decides byte for byte. In a run on PostgreSQL the guard on ordering
// (SqlOrderingGuard) checks every statement of every product site as its database is disposed, so a
// statement that orders or range-compares text or an identifier fails the test that issued it, on
// whatever path. These tests show the guard is fed and what it accepts, and that equality on text in
// the database is exact.
public sealed class SqlOrderingTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // A life of two sites through writes, pulls both ways, the jobs, the observations and a seed, recorded
    // by a recorder of the test's own besides the guard's: what the database is asked to order or compare by
    // size is 64-bit integers (sequences) and nothing the guard would refuse. The guard itself checks the
    // same statements when the two databases are disposed at the end.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_life_of_two_sites_orders_and_compares_by_size_integers_only()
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

        var statements = recorder.Statements.Distinct(StringComparer.Ordinal).ToList();
        Assert.True(statements.Count > 50, $"only {statements.Count} statements were recorded");
        var types = await ColumnTypes(a.ConnectionString);
        Assert.Empty(SqlOrderingGuard.Offences(statements, types));
        // The steps of the index walk that finds each stream's lowest sequence order identifiers, and are let
        // through by their whole shape (SqlOrderingGuard.IndexWalks, P0-19 part 3); every other statement is held
        // to integers.
        var ordered = statements.Where(s => !SqlOrderingGuard.IsIndexWalk(s))
            .SelectMany(SqlOrderingGuard.OrderedOrComparedColumns).Distinct(StringComparer.Ordinal).ToList();
        Assert.Contains("Sequence", ordered);
        Assert.All(ordered, column => Assert.Subset(SqlOrderingGuard.OrderedTypes.ToHashSet(), types[column].ToHashSet()));
    }

    // Equality on text, in the database: an audit event's action by case; a project's name, which is stored
    // as written (a label's is normalised by the rule, so it cannot show this), by the composition of its
    // first letter, compared by a statement of the test's own on the column.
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
        var composed = (await a.Site.CreateProject(admin, "composed", Composed, Cancel)).AssertCommitted();
        var decomposed = (await a.Site.CreateProject(admin, "decomposed", Decomposed, Cancel)).AssertCommitted();

        Assert.Equal([composed.Id.Value], await ProjectsNamed(a.ConnectionString, Composed));
        Assert.Equal([decomposed.Id.Value], await ProjectsNamed(a.ConnectionString, Decomposed));
        Assert.Empty(await ProjectsNamed(a.ConnectionString, "Émile"));
    }

    /// <summary>The projects whose name the database takes as equal to <paramref name="name"/>.</summary>
    private static async Task<List<Guid>> ProjectsNamed(string connectionString, string name)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Cancel);
        await using var command = new NpgsqlCommand("SELECT \"Id\" FROM \"Project\" WHERE \"Name\" = $1", connection);
        command.Parameters.Add(new NpgsqlParameter { Value = name });
        await using var reader = await command.ExecuteReaderAsync(Cancel);
        var found = new List<Guid>();
        while (await reader.ReadAsync(Cancel))
        {
            found.Add(reader.GetGuid(0));
        }

        return found;
    }

    /// <summary>The columns of every table of a database, by name, with every type a column of that name has.</summary>
    private static async Task<Dictionary<string, IReadOnlySet<string>>> ColumnTypes(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Cancel);
        await using var command = new NpgsqlCommand(
            "SELECT column_name, data_type FROM information_schema.columns WHERE table_schema = 'public'", connection);
        await using var reader = await command.ExecuteReaderAsync(Cancel);
        var types = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        while (await reader.ReadAsync(Cancel))
        {
            if (!types.TryGetValue(reader.GetString(0), out var set))
            {
                types[reader.GetString(0)] = set = new HashSet<string>(StringComparer.Ordinal);
            }

            set.Add(reader.GetString(1));
        }

        return types.ToDictionary(t => t.Key, t => (IReadOnlySet<string>)t.Value, StringComparer.Ordinal);
    }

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
