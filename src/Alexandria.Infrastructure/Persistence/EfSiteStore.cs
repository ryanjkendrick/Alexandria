using System.Data;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// <see cref="ISiteStore"/> on EF Core: a context per read or transaction. Which mechanism allocates
/// sequences is the settings' choice (<see cref="SiteDatabaseSettings.Mechanism"/>); nothing else
/// learns which is in use. A store with the single committer owns a task that runs it, which
/// disposing the store stops.
/// </summary>
public sealed class EfSiteStore : ISiteStore, IAsyncDisposable
{
    private readonly DbContextOptions<SiteDbContext> _readerOptions;
    private readonly DbContextOptions<SiteDbContext> _writerOptions;
    private readonly IsolationLevel _consistentRead;
    private readonly SiteDatabaseSettings _settings;
    private readonly IReadOnlyList<IInterceptor> _interceptors;

    public EfSiteStore(SiteDatabaseSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        SiteDatabaseProviders.RefuseSharedCacheOnFile(settings);
        _settings = settings;
        _interceptors = settings.Provider == SiteDatabaseProviders.Sqlite
            ? [new SqliteConnectionInterceptor(SiteDatabaseProviders.IsSqliteFile(settings)), .. settings.Interceptors]
            : settings.Interceptors;
        _readerOptions = Options<SiteDbContext>(ConnectionUse.Read);
        _writerOptions = Options<SiteDbContext>(ConnectionUse.Write);
        _consistentRead = SiteDatabaseProviders.ConsistentReadIsolation(settings);
        Transactions = settings.Mechanism switch
        {
            SequenceMechanism.RowLock => new RowLockSequenceAllocator(NewWriterContext, settings.Provider, settings.Log),
            SequenceMechanism.SingleCommitter => new SingleCommitterSequenceAllocator(NewWriterContext, settings.Provider, settings.CommitterBatchLimit),
            _ => throw new NotSupportedException($"There is no sequence mechanism {settings.Mechanism}."),
        };
    }

    public ISequenceAllocator Transactions { get; }

    /// <summary>Stops the single committer, if the store has one, and fails the writes still queued to it.</summary>
    public ValueTask DisposeAsync() =>
        Transactions is IAsyncDisposable committer ? committer.DisposeAsync() : ValueTask.CompletedTask;

    /// <summary>
    /// Brings the database to the current schema by the provider's checked-in migrations (decision 113),
    /// as a host or the command does before it opens a site: no procedure of the site makes a schema.
    /// Migrating a database that lacks nothing asks for no lock and changes nothing. A database that has tables
    /// and no history of migrations, or a migration in it that this build does not have, is of no build this one
    /// knows: it is refused, and left as it was.
    /// </summary>
    /// <exception cref="InvalidOperationException">The database is refused.</exception>
    /// <exception cref="CounterUnavailableException">
    /// Another process held the database for longer than this waits; it may be tried again.
    /// </exception>
    /// <exception cref="MigrationNeedsOperatorException">
    /// Another process is migrating the database, or one was stopped while it wrote to it: the message says what a
    /// person does about it. Trying again helps only in the first case, once that process has ended.
    /// </exception>
    public Task Migrate(CancellationToken cancellationToken) =>
        SiteMigrations.Apply(
            _settings,
            () => _settings.Provider == SiteDatabaseProviders.Sqlite
                ? new SqliteMigrationContext(Migrating<SqliteMigrationContext>(new SqliteMigrationLock(_settings)))
                : new PostgreSqlMigrationContext(Migrating<PostgreSqlMigrationContext>()),
            cancellationToken);

    /// <summary>
    /// Whether the database flushes a commit to the disk before it answers (decision 122): false for a
    /// PostgreSQL server that runs with <c>fsync</c> off, which no setting of a connection makes up for and
    /// which is not supported. On SQLite the setting is the connection's own, and every connection has it.
    /// What to do with the answer is the host's.
    /// </summary>
    public async Task<bool> CommitsDurably(CancellationToken cancellationToken)
    {
        if (_settings.Provider != SiteDatabaseProviders.PostgreSql)
        {
            return true;
        }

        await using var context = NewContext();
        return await PostgreSqlServer.Fsync(context.Database, cancellationToken);
    }

    /// <summary>
    /// Creates the schema from the model in an empty database, with no history of migrations: for tests,
    /// which make many. The product migrates (<see cref="Migrate"/>).
    /// </summary>
    public async Task CreateSchema(CancellationToken cancellationToken)
    {
        await using var context = NewContext();
        await context.Database.EnsureCreatedAsync(cancellationToken);
    }

    public async Task<T> Read<T>(Func<ISiteReader, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        await using var context = NewContext();
        return await read(new SiteDataAccess(context));
    }

    public async Task<T> ReadConsistent<T>(Func<ISiteReader, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        await using var context = NewContext();
        await using var transaction = await context.Database.BeginTransactionAsync(_consistentRead, cancellationToken);
        var result = await read(new SiteDataAccess(context));
        await transaction.RollbackAsync(cancellationToken);
        return result;
    }

    /// <summary>
    /// Every place the database stores <paramref name="marker"/>: any column of any row of any table,
    /// the change log's payloads among them, read as the column stores it (after its conversion), so
    /// that a value held only in a collection or a projected column is found too. It writes nothing;
    /// it is how an operator, or a test, shows that a purge left no copy of a text behind (X-5).
    /// </summary>
    public async Task<IReadOnlyList<StoredText>> FindText(string marker, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(marker);
        await using var context = NewContext();
        var found = new List<StoredText>();
        var load = typeof(EfSiteStore).GetMethod(nameof(LoadAll), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        foreach (var entityType in context.Model.GetEntityTypes().OrderBy(t => t.GetTableName(), StringComparer.Ordinal))
        {
            var table = entityType.GetTableName() ?? entityType.ClrType.Name;
            var store = Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(table, entityType.GetSchema());
            var rows = await (Task<List<object>>)load.MakeGenericMethod(entityType.ClrType).Invoke(null, [context, cancellationToken])!;
            foreach (var row in rows)
            {
                foreach (var property in context.Entry(row).Properties)
                {
                    if (property.CurrentValue is not { } value)
                    {
                        continue;
                    }

                    var converter = property.Metadata.GetValueConverter();
                    var stored = converter is null ? value : converter.ConvertToProvider(value);
                    var text = stored switch
                    {
                        string s => s,
                        byte[] bytes => System.Text.Encoding.UTF8.GetString(bytes),
                        _ => null,
                    };
                    if (text is not null && text.Contains(marker, StringComparison.Ordinal))
                    {
                        found.Add(new StoredText(table, property.Metadata.GetColumnName(store) ?? property.Metadata.Name)
                        {
                            Row = (row as ReplicatedRow)?.Entity,
                            Change = row as ChangeRow,
                        });
                    }
                }
            }

            context.ChangeTracker.Clear();
        }

        return found;
    }

    private static async Task<List<object>> LoadAll<T>(SiteDbContext context, CancellationToken cancellationToken)
        where T : class =>
        [.. await context.Set<T>().ToListAsync(cancellationToken)];

    private DbContextOptions<TContext> Options<TContext>(ConnectionUse use)
        where TContext : DbContext =>
        new DbContextOptionsBuilder<TContext>().Use(_settings, use).AddInterceptors(_interceptors).Options;

    private DbContextOptions<TContext> Migrating<TContext>(params IReadOnlyList<IInterceptor> own)
        where TContext : DbContext =>
        new DbContextOptionsBuilder<TContext>().Use(_settings, ConnectionUse.Migrate).AddInterceptors([.. _interceptors, .. own]).Options;

    private SiteDbContext NewContext() => new(_readerOptions);

    private SiteDbContext NewWriterContext() => new(_writerOptions);
}

/// <summary>One place a text is stored: a table and column, with the replicated row or the change row it is in.</summary>
public sealed record StoredText(string Table, string Column)
{
    public EntityRef? Row { get; init; }

    public ChangeRow? Change { get; init; }
}
