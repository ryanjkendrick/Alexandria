using Alexandria.Core.Storage;
using Microsoft.Data.Sqlite;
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
/// before the first release, so a baseline's name ends with the hash of its script: a database made by a build
/// with another script then holds a migration this build does not have, and is refused as any such database is.
/// </summary>
public static class SiteMigrations
{
    /// <summary>
    /// <c>SQLITE_READONLY_ROLLBACK</c>: what was being written when a process or the machine stopped must be
    /// undone from the journal beside the file before anything can be read, and this connection cannot write.
    /// </summary>
    private const int JournalToRollBack = 776;

    /// <summary>The checked-in create script of a provider's baseline (<see cref="SiteDatabaseProviders"/>).</summary>
    public static string BaselineScript(string provider) => provider switch
    {
        SiteDatabaseProviders.Sqlite => SqliteBaseline.Script,
        SiteDatabaseProviders.PostgreSql => PostgreSqlBaseline.Script,
        _ => throw new NotSupportedException($"There is no site database provider named '{provider}'."),
    };

    /// <summary>
    /// Applies what the database lacks. It looks first, and only reads: a database with tables and no migration in
    /// its history, missing or empty, or with a migration there that this build does not have, is refused before
    /// anything is written to it (decision 133), and one that lacks nothing is left alone, since the framework asks
    /// for its lock before it looks. The framework's own tables alone are what a first migration that was stopped
    /// leaves, and it is run again.
    /// A file of SQLite's is looked at through a connection that can only read and sets nothing, for the first
    /// connection of a store that can write gives a file its write-ahead log.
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
        catch (SqliteException e) when (e.SqliteExtendedErrorCode == JournalToRollBack)
        {
            throw new MigrationNeedsOperatorException(
                "The database was not migrated: whoever last wrote to the file was stopped before the end, and what it wrote is undone from the file's journal (its name ends in -journal) by the next program that opens the file to write. "
                    + "The file is not opened so here, since it may be another program's. If it is this site's, read one row of it with any SQLite tool that may write to it, keep the journal beside it until then, and migrate again.",
                e);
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

        // The tables first and then the history: a migration commits its tables and its line in the history together,
        // so one that ends in between is seen by its line, and never as tables that nothing accounts for.
        var hasTables = settings.Provider == SiteDatabaseProviders.Sqlite
            ? await SqliteDatabase.HasTables(settings, cancellationToken)
            : await PostgreSqlDatabase.HasTables(settings, cancellationToken);

        // Two sets, compared by ordinal equality: the framework's own read of the history orders it by the
        // database's collation, and nothing here may depend on that.
        var own = context.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        var applied = await context.GetService<IHistoryRepository>().ExistsAsync(cancellationToken)
            ? await context.Set<AppliedMigration>().Select(m => m.MigrationId).ToListAsync(cancellationToken)
            : [];
        if (applied.Where(m => !own.Contains(m)).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } unknown)
        {
            throw new InvalidOperationException(
                $"The database's history holds a migration that this build does not have ({string.Join(", ", unknown)}): the database belongs to a newer build, to a build before the first release whose schema was another, or to another program. "
                    + "It is left as it was. Use the build that made it; a database of a build before the first release is made anew.");
        }

        if (hasTables && applied.Count == 0)
        {
            throw new InvalidOperationException(
                "The database has tables and no migration in its history, so it cannot be told which build made it, or whether another program did. It is left as it was. A database of a build before the first release is made anew.");
        }

        return own.IsSubsetOf(applied);
    }
}

/// <summary>The model under a type of its own, by which the framework finds SQLite's migrations; used by the migrator alone.</summary>
internal sealed class SqliteMigrationContext(DbContextOptions<SqliteMigrationContext> options) : SiteDbContext(options)
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.ComparesNoSnapshot();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ReadsTheHistory();
    }
}

/// <summary>As <see cref="SqliteMigrationContext"/>, for PostgreSQL.</summary>
internal sealed class PostgreSqlMigrationContext(DbContextOptions<PostgreSqlMigrationContext> options) : SiteDbContext(options)
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.ComparesNoSnapshot();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ReadsTheHistory();
    }
}

/// <summary>A row of the framework's history of migrations, as far as the look before a migration reads it.</summary>
internal sealed class AppliedMigration
{
    public required string MigrationId { get; init; }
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

    /// <summary>Maps the framework's history, to be read alone; the site's own model does not have it.</summary>
    public static void ReadsTheHistory(this ModelBuilder model)
    {
        ArgumentNullException.ThrowIfNull(model);
        model.Entity<AppliedMigration>().HasNoKey().ToView(HistoryRepository.DefaultTableName);
    }
}
