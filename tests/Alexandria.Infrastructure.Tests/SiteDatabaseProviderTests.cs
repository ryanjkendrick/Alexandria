using Alexandria.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Alexandria.Infrastructure.Tests;

// The provider seam on PostgreSQL without a server: what a connection starts with, and what the
// seam recognises as a lock timeout. That the server then honours each setting, and that a waiter
// really is failed at the lock timeout, is shown against PostgreSQL by the load tool's fault mode
// (no test here may need a server).
public sealed class SiteDatabaseProviderTests
{
    private const string Connection = "Host=db.example;Database=site;Username=app;Password=not-a-secret";

    private static SiteDatabaseSettings Settings() => new(SiteDatabaseProviders.PostgreSql, Connection);

    [Fact]
    public void The_defaults_are_the_designs()
    {
        var settings = Settings();

        Assert.Equal(TimeSpan.FromSeconds(5), settings.CounterLockTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.IdleInTransactionTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.WriterStatementTimeout);
        Assert.True(settings.CounterLockTimeout < settings.WriterStatementTimeout, "a wait for a lock must end as a lock timeout");
        Assert.Equal(SequenceMechanism.RowLock, settings.Mechanism);
    }

    [Fact]
    public void A_writer_connection_starts_with_every_timeout_and_the_keepalives()
    {
        var builder = new NpgsqlConnectionStringBuilder(SiteDatabaseProviders.PostgreSqlConnection(Settings(), forWriters: true));

        Assert.Equal(
            "-c idle_in_transaction_session_timeout=30000 -c tcp_keepalives_idle=5 -c tcp_keepalives_interval=2 " +
            "-c tcp_keepalives_count=3 -c tcp_user_timeout=10000 -c synchronous_commit=on -c lock_timeout=5000 -c statement_timeout=30000",
            builder.Options);
        Assert.True(builder.TcpKeepAlive);
        Assert.Equal(5, builder.TcpKeepAliveTime);
        Assert.Equal(2, builder.TcpKeepAliveInterval);
        Assert.Equal("db.example", builder.Host);
        Assert.Equal("not-a-secret", builder.Password);
    }

    [Fact]
    public void A_reader_connection_has_no_lock_or_statement_timeout_so_that_a_long_read_is_not_cut()
    {
        var options = new NpgsqlConnectionStringBuilder(SiteDatabaseProviders.PostgreSqlConnection(Settings(), forWriters: false)).Options;

        Assert.Contains("idle_in_transaction_session_timeout=30000", options);
        Assert.Contains("tcp_user_timeout=10000", options);
        Assert.DoesNotContain("lock_timeout", options);
        Assert.DoesNotContain("statement_timeout", options);
    }

    [Fact]
    public void A_migration_waits_for_a_lock_as_a_write_does_runs_a_statement_for_as_long_as_it_takes_and_is_of_no_pool()
    {
        var builder = new NpgsqlConnectionStringBuilder(SiteDatabaseProviders.PostgreSqlConnection(Settings(), ConnectionUse.Migrate));
        Assert.Equal(0, builder.CommandTimeout);

        Assert.Contains("-c synchronous_commit=on", builder.Options);
        Assert.Contains("-c lock_timeout=5000", builder.Options);
        Assert.DoesNotContain("statement_timeout", builder.Options);
        Assert.False(builder.Pooling);
    }

    [Fact]
    public void Each_timeout_is_a_setting_and_zero_turns_it_off_at_the_server()
    {
        var settings = Settings() with
        {
            CounterLockTimeout = TimeSpan.FromMilliseconds(1500),
            WriterStatementTimeout = TimeSpan.Zero,
            IdleInTransactionTimeout = TimeSpan.FromSeconds(2),
            TcpUserTimeout = TimeSpan.FromSeconds(3),
            TcpKeepAliveTime = TimeSpan.FromSeconds(7),
            TcpKeepAliveInterval = TimeSpan.FromSeconds(1),
            TcpKeepAliveCount = 9,
        };

        var options = new NpgsqlConnectionStringBuilder(SiteDatabaseProviders.PostgreSqlConnection(settings, forWriters: true)).Options;

        Assert.Contains("-c lock_timeout=1500", options);
        Assert.Contains("-c statement_timeout=0", options);
        Assert.Contains("-c idle_in_transaction_session_timeout=2000", options);
        Assert.Contains("-c tcp_user_timeout=3000", options);
        Assert.Contains("-c tcp_keepalives_idle=7", options);
        Assert.Contains("-c tcp_keepalives_interval=1", options);
        Assert.Contains("-c tcp_keepalives_count=9", options);
    }

    [Fact]
    public void Options_the_connection_string_already_has_are_kept()
    {
        var settings = new SiteDatabaseSettings(SiteDatabaseProviders.PostgreSql, Connection + ";Options=-c search_path=alexandria");

        var options = new NpgsqlConnectionStringBuilder(SiteDatabaseProviders.PostgreSqlConnection(settings, forWriters: true)).Options;

        Assert.StartsWith("-c search_path=alexandria -c idle_in_transaction_session_timeout=", options);
    }

    [Fact]
    public void A_negative_timeout_is_refused()
    {
        var settings = Settings() with { CounterLockTimeout = TimeSpan.FromSeconds(-1) };

        Assert.Throws<ArgumentOutOfRangeException>(() => SiteDatabaseProviders.PostgreSqlConnection(settings, forWriters: true));
    }

    [Fact]
    public async Task A_store_on_each_provider_is_made_without_reaching_a_server_and_an_unknown_provider_is_refused()
    {
        await using var onPostgres = new EfSiteStore(Settings() with { Mechanism = SequenceMechanism.SingleCommitter });
        await using var onSqlite = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, "Data Source=unused.db"));

        Assert.NotNull(onPostgres.Transactions);
        Assert.NotNull(onSqlite.Transactions);
        Assert.Throws<NotSupportedException>(() => new EfSiteStore(new SiteDatabaseSettings("Other", "x")));
    }

    [Fact]
    public void A_lock_timeout_is_recognised_whether_the_provider_raises_it_or_wraps_it()
    {
        var timeout = new PostgresException("canceling statement due to lock timeout", "ERROR", "ERROR", PostgresErrorCodes.LockNotAvailable);
        var other = new PostgresException("deadlock detected", "ERROR", "ERROR", PostgresErrorCodes.DeadlockDetected);

        Assert.True(SiteDatabaseProviders.IsLockTimeout(SiteDatabaseProviders.PostgreSql, timeout));
        Assert.True(SiteDatabaseProviders.IsLockTimeout(SiteDatabaseProviders.PostgreSql, new DbUpdateException("save failed", timeout)));
        Assert.False(SiteDatabaseProviders.IsLockTimeout(SiteDatabaseProviders.PostgreSql, other));
        Assert.False(SiteDatabaseProviders.IsLockTimeout(SiteDatabaseProviders.PostgreSql, new InvalidOperationException("no")));
        Assert.False(SiteDatabaseProviders.IsLockTimeout(SiteDatabaseProviders.Sqlite, timeout));
    }
}
