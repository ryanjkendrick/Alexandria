using System.Data.Common;
using System.Diagnostics;
using Alexandria.Core.Logging;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Logging;
using Alexandria.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Alexandria.Infrastructure.Tests;

/// <summary>What the product's log does where the sink behind it throws.</summary>
public sealed class LoggerProductLogTests
{
    // No server is needed: the store is told that the database rolled its transaction back as it opens a connection.
    [Theory]
    [InlineData(PostgresErrorCodes.DeadlockDetected)]
    [InlineData(PostgresErrorCodes.SerializationFailure)]
    public async Task A_sink_that_throws_does_not_take_the_place_of_the_retryable_error(string state)
    {
        using var sink = new Throwing();
        var server = new PostgresException("rolled back", "ERROR", "ERROR", state);
        await using var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.PostgreSql, "Host=unused.invalid")
        {
            Log = new LoggerProductLog(sink.Factory),
            Interceptors = [new RefusesConnection(server)],
        });

        var error = await Assert.ThrowsAsync<CounterUnavailableException>(() => store.Transactions.Run(new NeverRuns(), TestContext.Current.CancellationToken));

        Assert.Same(server, error.GetBaseException());
        Assert.Equal(1, sink.Asked);
    }

    [Fact]
    public void An_event_with_the_wrong_values_is_still_refused()
    {
        using var sink = new Throwing();
        var log = new LoggerProductLog(sink.Factory);

        Assert.ThrowsAny<ArgumentException>(() => log.Write(InfrastructureEvents.WriterRolledBack));

        Assert.Equal(0, sink.Asked);
    }

    private sealed class Throwing : ILoggerProvider, ILogger
    {
        public Throwing() => Factory = LoggerFactory.Create(builder => builder.AddProvider(this));

        public ILoggerFactory Factory { get; }

        public int Asked { get; private set; }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Asked++;
            throw new IOException("The disk of the log is full.");
        }

        public void Dispose()
        {
        }
    }

    private sealed class RefusesConnection(Exception refusal) : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            throw refusal;
    }

    private sealed class NeverRuns : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => throw new UnreachableException();

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken) =>
            throw new UnreachableException();
    }
}
