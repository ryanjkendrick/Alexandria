using System.Data;
using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>Where a site's database is and how to reach it, as a composition root gives it.</summary>
/// <param name="Provider">One of <see cref="SiteDatabaseProviders"/>.</param>
/// <param name="ConnectionString">The provider's connection string.</param>
public sealed record SiteDatabaseSettings(string Provider, string ConnectionString)
{
    /// <summary>Interceptors the composition root adds to every context, such as one that observes transactions.</summary>
    public IReadOnlyList<IInterceptor> Interceptors { get; init; } = [];
}

/// <summary>
/// The provider seam: the only place a provider is named. Everything else in the model is the same
/// on both.
/// </summary>
public static class SiteDatabaseProviders
{
    public const string Sqlite = "Sqlite";

    public const string PostgreSql = "PostgreSql";

    internal static DbContextOptionsBuilder<SiteDbContext> Use(this DbContextOptionsBuilder<SiteDbContext> builder, SiteDatabaseSettings settings) =>
        settings.Provider switch
        {
            Sqlite => builder.UseSqlite(settings.ConnectionString),
            PostgreSql => builder.UseNpgsql(settings.ConnectionString),
            _ => throw new NotSupportedException($"There is no site database provider named '{settings.Provider}'."),
        };

    /// <summary>
    /// The isolation of a consistent read: repeatable read on PostgreSQL, which reads one snapshot for
    /// the whole transaction; SQLite's transactions are serializable whatever is asked.
    /// </summary>
    internal static IsolationLevel ConsistentReadIsolation(string provider) =>
        provider == PostgreSql ? IsolationLevel.RepeatableRead : IsolationLevel.Serializable;
}

/// <summary><see cref="ISiteStore"/> on EF Core: a context per read or transaction.</summary>
public sealed class EfSiteStore : ISiteStore
{
    private readonly DbContextOptions<SiteDbContext> _options;
    private readonly IsolationLevel _consistentRead;

    public EfSiteStore(SiteDatabaseSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _options = new DbContextOptionsBuilder<SiteDbContext>()
            .Use(settings)
            .AddInterceptors(settings.Interceptors)
            .Options;
        _consistentRead = SiteDatabaseProviders.ConsistentReadIsolation(settings.Provider);
        Transactions = new RowLockSequenceAllocator(NewContext);
    }

    public ISequenceAllocator Transactions { get; }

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

    private SiteDbContext NewContext() => new(_options);
}
