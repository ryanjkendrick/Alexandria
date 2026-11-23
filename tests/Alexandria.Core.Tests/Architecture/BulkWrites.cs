using Alexandria.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Alexandria.Infrastructure.Persistence;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>Why a use is reported.</summary>
internal enum BulkWriteKind
{
    /// <summary>A bulk write whose entity type is a replicated one.</summary>
    ReplicatedEntity,

    /// <summary>A bulk write whose entity type the call site does not fix, or that the model does not know.</summary>
    UnresolvedEntity,

    /// <summary>Raw SQL, or a command built by hand.</summary>
    RawSql,
}

/// <summary>A bulk or raw write that is not provably against a site-local entity type.</summary>
internal sealed record BulkWrite(string Assembly, string Type, string Method, string Member, BulkWriteKind Kind);

/// <summary>
/// Rule K-3: a replicated row leaves a site in exactly three ways, each recorded with its cause, and
/// every change to a replicated row is logged. Both records are made as the context saves tracked
/// entities. A bulk write (ExecuteDelete, ExecuteUpdate) or raw SQL would change rows behind it. This
/// finds those calls in the compiled IL of the production assemblies and keeps only what is not
/// provably a bulk write against a site-local entity type of the product's own model.
/// </summary>
internal static class BulkWrites
{
    private const string EntityFramework = "Microsoft.EntityFrameworkCore.";

    private static readonly HashSet<string> BulkMethods =
        ["ExecuteDelete", "ExecuteDeleteAsync", "ExecuteUpdate", "ExecuteUpdateAsync"];

    private static readonly HashSet<string> RawMethods =
    [
        "ExecuteSql", "ExecuteSqlAsync", "ExecuteSqlRaw", "ExecuteSqlRawAsync", "ExecuteSqlInterpolated",
        "ExecuteSqlInterpolatedAsync", "FromSql", "FromSqlRaw", "FromSqlInterpolated", "SqlQuery", "SqlQueryRaw",
        "GetDbConnection",
    ];

    // Types whose every member counts, and types of which only the members that make a command count.
    private static readonly HashSet<string> CommandTypes =
    [
        "System.Data.Common.DbCommand", "System.Data.Common.DbBatch", "System.Data.Common.DbBatchCommand",
        "System.Data.IDbCommand", "Microsoft.Data.Sqlite.SqliteCommand", "Microsoft.Data.Sqlite.SqliteBatch",
        "Npgsql.NpgsqlCommand", "Npgsql.NpgsqlBatch",
    ];

    private static readonly Dictionary<string, string[]> CommandFactories = new()
    {
        ["System.Data.Common.DbConnection"] = ["CreateCommand", "CreateBatch"],
        ["System.Data.Common.DbDataSource"] = ["CreateCommand", "CreateBatch", "CreateConnection", "OpenConnection", "OpenConnectionAsync"],
        ["System.Data.IDbConnection"] = ["CreateCommand"],
        ["Microsoft.Data.Sqlite.SqliteConnection"] = ["CreateCommand"],
        ["Npgsql.NpgsqlConnection"] = ["CreateCommand", "CreateBatch"],
        ["Npgsql.NpgsqlDataSource"] = ["CreateCommand", "CreateBatch", "CreateConnection", "OpenConnection", "OpenConnectionAsync"],
    };

    /// <summary>True for a member that is a bulk write or a way to run SQL by hand.</summary>
    public static bool Wanted(string declaring, string member) =>
        IsBulk(declaring, member)
        || IsRaw(declaring, member);

    private static bool IsBulk(string declaring, string member) =>
        declaring.StartsWith(EntityFramework, StringComparison.Ordinal) && BulkMethods.Contains(member);

    private static bool IsRaw(string declaring, string member) =>
        (declaring.StartsWith(EntityFramework, StringComparison.Ordinal) && RawMethods.Contains(member))
        || CommandTypes.Contains(declaring)
        || (CommandFactories.TryGetValue(declaring, out var factories) && factories.Contains(member));

    /// <summary>
    /// The uses among <paramref name="sites"/> that are not provably a bulk write against a site-local
    /// entity type. Entity types are named by their full CLR name.
    /// </summary>
    public static IReadOnlyList<BulkWrite> NotProvablySiteLocal(
        IEnumerable<CallSite> sites, IReadOnlySet<string> replicatedTypes, IReadOnlySet<string> siteLocalTypes)
    {
        var found = new List<BulkWrite>();
        foreach (var site in sites)
        {
            if (!IsBulk(site.Declaring, site.Member))
            {
                found.Add(new BulkWrite(site.Assembly, site.Type, site.Method, $"{site.Declaring}::{site.Member}", BulkWriteKind.RawSql));
                continue;
            }

            var entity = site.TypeArguments.Count == 1 ? site.TypeArguments[0] : "?";
            var member = $"{site.Declaring}::{site.Member}<{(replicatedTypes.Contains(entity) || siteLocalTypes.Contains(entity) ? entity : "?")}>";
            if (replicatedTypes.Contains(entity))
            {
                found.Add(new BulkWrite(site.Assembly, site.Type, site.Method, member, BulkWriteKind.ReplicatedEntity));
            }
            else if (!siteLocalTypes.Contains(entity))
            {
                found.Add(new BulkWrite(site.Assembly, site.Type, site.Method, member, BulkWriteKind.UnresolvedEntity));
            }
        }

        return found;
    }

    /// <summary>
    /// The entity types of the product's own model, by full CLR name: those mapped to a table that
    /// <see cref="SiteModel.Describe"/> reports as replicated, and the rest. Nothing is listed here by hand.
    /// </summary>
    public static (IReadOnlySet<string> Replicated, IReadOnlySet<string> SiteLocal) ModelEntityTypes()
    {
        var replicatedTables = SiteModel.Describe().Where(t => t.IsReplicated).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var options = new DbContextOptionsBuilder<SiteDbContext>().UseSqlite("Data Source=:memory:").Options;
        using var context = new SiteDbContext(options);
        var model = context.GetService<IDesignTimeModel>().Model;

        var replicated = new HashSet<string>(StringComparer.Ordinal);
        var local = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in model.GetEntityTypes())
        {
            var table = entity.GetTableName() ?? entity.ClrType.Name;
            (replicatedTables.Contains(table) ? replicated : local).Add(entity.ClrType.FullName!);
        }

        return (replicated, local);
    }

    /// <summary>Reads the bulk and raw-SQL call sites of the assembly at <paramref name="path"/>.</summary>
    public static IReadOnlyList<CallSite> Sites(string path) => IlScanner.CallSites(path, Wanted);
}

/// <summary>One permitted use: one type's bulk or raw write, with the reason it cannot bypass the records.</summary>
internal sealed record BulkWriteException(string Assembly, string Type, string Member, string Reason);

/// <summary>
/// The exceptions, read from <c>bulk-write-exceptions.txt</c> beside this file, one
/// <c>assembly | type | member | reason</c> per line. The type is the nearest user-declared type that makes the call;
/// the member is as the test prints it: <c>Microsoft.EntityFrameworkCore.RelationalQueryableExtensions::ExecuteDeleteAsync&lt;?&gt;</c>
/// for a bulk write whose entity type is not fixed (the entity's full name replaces <c>?</c> when it is a replicated one),
/// or <c>Declaring.Type::Member</c> for raw SQL.
/// </summary>
internal static class BulkWriteExceptions
{
    public static string FilePath =>
        Path.Combine(RepoLayout.Tests, "Alexandria.Core.Tests", "Architecture", "bulk-write-exceptions.txt");

    public static IReadOnlyList<BulkWriteException> Load() => Parse(File.ReadAllText(FilePath));

    public static IReadOnlyList<BulkWriteException> Parse(string text) =>
        [.. ExceptionList.Parse(text, 4, "bulk-write-exceptions.txt").Select(c => new BulkWriteException(c[0], c[1], c[2], c[3]))];

    /// <summary>The uses that no exception covers.</summary>
    public static IReadOnlyList<BulkWrite> Unexcused(IEnumerable<BulkWrite> uses, IReadOnlyList<BulkWriteException> exceptions) =>
        [.. uses.Where(u => !exceptions.Any(e => Covers(e, u)))];

    /// <summary>The exceptions that match no reported use, so that the file does not collect dead lines.</summary>
    public static IReadOnlyList<BulkWriteException> Stale(IEnumerable<BulkWrite> uses, IReadOnlyList<BulkWriteException> exceptions)
    {
        var list = uses.ToList();
        return [.. exceptions.Where(e => !list.Any(u => Covers(e, u)))];
    }

    private static bool Covers(BulkWriteException exception, BulkWrite use) =>
        exception.Assembly == use.Assembly && exception.Type == use.Type && exception.Member == use.Member;
}
