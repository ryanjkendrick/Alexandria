using System.Data.Common;
using Alexandria.Core.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Alexandria.Infrastructure.Persistence.Migrations;

/// <summary>
/// Bounds the wait for the lock the framework takes on SQLite before it migrates. That lock is one row in a table
/// of the framework's own: it is deleted when the migration has ended, and by nothing when the process that
/// wrote it dies, and the framework asks for it again without end. It asks after one second, then after two,
/// then four, and so on, so the time it has waited is known from how often it has asked, with no clock. Nobody
/// can tell a row whose process is still migrating from one left behind, so a person is asked to
/// (<see cref="MigrationNeedsOperatorException"/>).
/// <para>
/// The question is told by its place: until the framework has the lock and begins a transaction, the statements
/// that return one value are whether the lock's table is there, once, and then the question itself each time.
/// The test that kills a migration at each of its statements fails when a version of the framework asks otherwise.
/// </para>
/// </summary>
internal sealed class SqliteMigrationLock(SiteDatabaseSettings settings) : DbCommandInterceptor, IDbTransactionInterceptor
{
    /// <summary>The framework's table.</summary>
    public const string Table = "__EFMigrationsLock";

    // As long as the driver waits for the file; zero, which is no bound to the driver, is its default here.
    private readonly int _bound = new SqliteConnectionStringBuilder(settings.ConnectionString).DefaultTimeout is > 0 and var seconds ? seconds : 30;
    private int _statements;
    private bool _hasLock;

    public ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
        DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        _hasLock = true;
        return ValueTask.FromResult(result);
    }

    public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        // The first statement is not the question, and at the n-th question 2^(n-1) - 1 seconds have been waited.
        if (!_hasLock && ++_statements > 2 && Math.ScaleB(1, _statements - 2) - 1 >= _bound)
        {
            throw new MigrationNeedsOperatorException(await StillHeld(cancellationToken));
        }

        return result;
    }

    private async Task<string> StillHeld(CancellationToken cancellationToken)
    {
        await using var context = new SqliteDatabase(SqliteDatabase.Reading<SqliteDatabase>(settings));
        var row = await context.MigrationLock.FirstOrDefaultAsync(cancellationToken);
        return $"The database was not migrated: the table {Table} has held its row since {row?.Timestamp ?? "a moment ago"}. "
            + "Another process is migrating the database, or one was stopped while it did and left the row behind. If one is, try again when it has ended. "
            + $"If none is, delete the row (DELETE FROM \"{Table}\") and migrate again: whatever that one had not finished was undone.";
    }
}

/// <summary>What a database of SQLite's says of itself, read before a migration touches it.</summary>
internal sealed class SqliteDatabase(DbContextOptions<SqliteDatabase> options) : DbContext(options)
{
    public DbSet<SchemaObject> Schema => Set<SchemaObject>();

    public DbSet<LockRow> MigrationLock => Set<LockRow>();

    /// <summary>
    /// The options of a context that only reads: of a file through a connection that cannot write, is of no pool
    /// and has none of the store's interceptors, so that the file is left as it is found; in memory through one
    /// like any other, since there is nothing to keep.
    /// </summary>
    public static DbContextOptions<TContext> Reading<TContext>(SiteDatabaseSettings settings)
        where TContext : DbContext
    {
        var connection = new SqliteConnectionStringBuilder(settings.ConnectionString);
        if (SiteDatabaseProviders.IsSqliteFile(settings))
        {
            connection.Mode = SqliteOpenMode.ReadOnly;
            connection.Pooling = false;
        }

        return new DbContextOptionsBuilder<TContext>().UseSqlite(connection.ToString()).Options;
    }

    /// <summary>The migrator's context, for looking only.</summary>
    public static SiteDbContext Looking(SiteDatabaseSettings settings) => new SqliteMigrationContext(Reading<SqliteMigrationContext>(settings));

    /// <summary>
    /// Whether the database has a table that somebody made: neither SQLite's own nor one of the framework's, its lock
    /// and its history, which it makes before anything else, so that alone they say only that a migration began.
    /// </summary>
    public static async Task<bool> HasTables(SiteDatabaseSettings settings, CancellationToken cancellationToken)
    {
        await using var context = new SqliteDatabase(Reading<SqliteDatabase>(settings));
        return await context.Schema.AnyAsync(
            o => o.Type == "table" && o.Name != SqliteMigrationLock.Table && o.Name != HistoryRepository.DefaultTableName && !o.Name.StartsWith("sqlite_"),
            cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<SchemaObject>(o =>
        {
            o.HasNoKey().ToView("sqlite_master");
            o.Property(x => x.Type).HasColumnName("type");
            o.Property(x => x.Name).HasColumnName("name");
        });
        modelBuilder.Entity<LockRow>().HasNoKey().ToView(SqliteMigrationLock.Table);
    }

    internal sealed class SchemaObject
    {
        public required string Type { get; init; }

        public required string Name { get; init; }
    }

    internal sealed class LockRow
    {
        public required string Timestamp { get; init; }
    }
}
