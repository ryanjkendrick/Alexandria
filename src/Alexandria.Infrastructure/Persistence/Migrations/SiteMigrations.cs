using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;

namespace Alexandria.Infrastructure.Persistence.Migrations;

/// <summary>
/// The migrations of a site's database (decision 113). Until the first release each provider has one, its
/// baseline, which runs the checked-in script the model gives: a change to the model changes the two scripts,
/// and the specification test that compares them writes the new ones. There is no upgrade path between builds
/// before the first release.
/// </summary>
public static class SiteMigrations
{
    /// <summary>The checked-in create script of a provider's baseline (<see cref="SiteDatabaseProviders"/>).</summary>
    public static string BaselineScript(string provider) => provider switch
    {
        SiteDatabaseProviders.Sqlite => SqliteBaseline.Script,
        SiteDatabaseProviders.PostgreSql => PostgreSqlBaseline.Script,
        _ => throw new NotSupportedException($"There is no site database provider named '{provider}'."),
    };

    /// <summary>
    /// Applies what the database lacks. It looks first, and only reads: a database with tables and no history is
    /// refused before anything is written to it, and one that lacks nothing is left alone, since the framework
    /// asks for its lock before it looks. A file of SQLite's is looked at through a connection that can only
    /// read and sets nothing, for the first connection of a store that can write gives a file its write-ahead log.
    /// </summary>
    internal static async Task Apply(SiteDatabaseSettings settings, Func<SiteDbContext> contexts, CancellationToken cancellationToken)
    {
        try
        {
            if (await LacksNothing(settings, contexts, cancellationToken))
            {
                return;
            }

            await using var context = contexts();
            await context.Database.MigrateAsync(cancellationToken);
        }
        catch (Exception e) when (SiteDatabaseProviders.IsLockTimeout(settings.Provider, e))
        {
            throw new CounterUnavailableException(
                "The database could not be had to migrate it for as long as a connection waits for a lock: another process or session holds it. It may be tried again.", e);
        }
    }

    private static async Task<bool> LacksNothing(SiteDatabaseSettings settings, Func<SiteDbContext> contexts, CancellationToken cancellationToken)
    {
        await using var context = settings.Provider == SiteDatabaseProviders.Sqlite ? SqliteDatabase.Looking(settings) : contexts();
        var database = (IRelationalDatabaseCreator)context.GetService<IDatabaseCreator>();
        if (!await database.ExistsAsync(cancellationToken))
        {
            return false;
        }

        var hasTables = settings.Provider == SiteDatabaseProviders.Sqlite
            ? await SqliteDatabase.HasTables(settings, cancellationToken)
            : await database.HasTablesAsync(cancellationToken);
        if (!hasTables)
        {
            return false;
        }

        if (!await context.GetService<IHistoryRepository>().ExistsAsync(cancellationToken))
        {
            throw new InvalidOperationException(
                "The database has tables and no history of migrations, so it cannot be told which build made it. It is left as it was. A database of a build before the first release is made anew.");
        }

        return !(await context.Database.GetPendingMigrationsAsync(cancellationToken)).Any();
    }
}

/// <summary>The model under a type of its own, by which the framework finds SQLite's migrations; used by the migrator alone.</summary>
internal sealed class SqliteMigrationContext(DbContextOptions<SqliteMigrationContext> options) : SiteDbContext(options)
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.ComparesNoSnapshot();
}

/// <summary>As <see cref="SqliteMigrationContext"/>, for PostgreSQL.</summary>
internal sealed class PostgreSqlMigrationContext(DbContextOptions<PostgreSqlMigrationContext> options) : SiteDbContext(options)
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.ComparesNoSnapshot();
}

internal static class MigrationOptions
{
    /// <summary>
    /// There is no snapshot of the model for the framework to compare: a specification test compares the
    /// checked-in scripts with the model instead, so the framework's own warning would say nothing true.
    /// </summary>
    public static void ComparesNoSnapshot(this DbContextOptionsBuilder options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
    }
}
