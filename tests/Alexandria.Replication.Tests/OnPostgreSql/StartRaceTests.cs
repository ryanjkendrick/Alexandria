using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Seeds;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Alexandria.Replication.Tests.OnPostgreSql;

// The races of a start the reviews named for P0-19 (part 2, item 5): an adoption raced against a start,
// and two initialisations of one database. The simulation's actions cannot race these (a start needs a
// stopped instance, and a world is initialised once), so each is driven on site services directly, with
// both calls made to meet before either takes the counter, so that each order the database allows is
// reached. They name no case. Each runs on the server ALEXANDRIA_TEST_POSTGRES names and is skipped where
// none is configured, with a reason that begins "PostgreSQL:".
public sealed class StartRaceTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // The review of P0-11: adoption raced against a start. A restore interrupted between its load and its
    // adoption leaves the site loaded and not adopted, and both starting the service and completing the
    // restore attempt the adoption again. Both read that the site is loaded and ask the peer before either
    // adopts (the link holds the first request until the second has come); the adoption happens once (one
    // audit event of an adoption, where a second caller adopting again would write a second), and neither
    // caller fails.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task An_adoption_raced_against_a_start_adopts_once_and_fails_neither_caller()
    {
        var (a, b, _) = await DirectSite.CreatePair(databases: TestDatabases.PostgreSql);
        await using (a)
        await using (b)
        {
            await a.PullFrom(b);
            await using var restored = await a.Backup();
            using var interruption = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => restored.Site.RestoreBackup(
                new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true), new Interrupting(interruption), interruption.Token));
            Assert.Equal(RestorePhase.Loaded, (await restored.Read(r => r.State(default)))!.RestorePhase);
            await restored.Site.Stop(Cancel);
            var adoptionsBefore = (await restored.Read(r => r.AuditEvents(AuditActions.IncarnationAdopted, default))).Count;

            var link = new Meeting(new DirectLink(b.Site, DirectSite.SiteA), parties: 2);
            var start = Task.Run(() => restored.Site.Start(link, Cancel), Cancel);
            var complete = Task.Run(() => restored.Site.CompleteRestore(link, Cancel), Cancel);
            var failures = new[] { await Record.ExceptionAsync(() => start), await Record.ExceptionAsync(() => complete) };

            Assert.True(link.Met, "Both calls asked the peer before either adopted.");
            Assert.All(failures, f => Assert.Null(f));
            var counter = (await restored.Read(r => r.Counter(default)))!;
            Assert.NotNull(counter.Incarnation);
            Assert.Equal(adoptionsBefore + 1, (await restored.Read(r => r.AuditEvents(AuditActions.IncarnationAdopted, default))).Count);
            Assert.NotEqual(RestorePhase.Loaded, (await restored.Read(r => r.State(default)))!.RestorePhase);
        }
    }

    // The review of P0-19, part 1, note 14: two initialisations of one database whose schema exists and
    // holds no counter, both at their transaction's start before either begins. One initialises the site;
    // the other is told the site is initialised, on either database, as the product's own error and not the
    // provider's, and is told the same when it tries again.
    [Theory(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    [InlineData("sqlite")]
    [InlineData("postgres")]
    public async Task Two_initialisations_of_one_database_initialise_it_once_and_tell_the_other_in_the_products_own_terms(string provider)
    {
        ISiteDatabaseProvider databases = provider == "sqlite" ? new SqliteMemoryDatabaseProvider() : TestDatabases.PostgreSql;
        await using var database = await databases.Create();
        await new EfSiteStore(ProductSite.SettingsOf(database)).CreateSchema(Cancel);
        var meeting = new MeetAtTheStart(parties: 2);
        var services = Enumerable.Range(1, 2).Select(machine =>
        {
            var settings = ProductSite.SettingsOf(database);
            var store = new EfSiteStore(settings with { Interceptors = [.. settings.Interceptors, meeting] });
            var clock = new TestClock(machine);
            var random = new TestRandom(10 + machine);
            return new SiteService(new SiteEnvironment(DirectSite.SiteA, "A", clock, clock, clock, new Version7IdentifierSource(clock, random), random) { PasswordIterations = 1_000 }, store);
        }).ToList();

        var runs = services.Select(s => Task.Run(() => s.Initialise(Cancel), Cancel)).ToList();
        var outcomes = new List<Exception?>();
        foreach (var run in runs)
        {
            outcomes.Add(await Record.ExceptionAsync(() => run));
        }

        Assert.True(meeting.Met, "Both initialisations reached their transaction's start before either began.");
        Assert.Single(outcomes, o => o is null);
        var loser = Assert.Single(outcomes, o => o is not null)!;
        Assert.True(
            loser is InvalidOperationException && loser.Message.Contains("already initialised", StringComparison.Ordinal),
            $"The second initialisation met {loser.GetType().FullName}: {loser.Message} (inner: {loser.GetBaseException().GetType().FullName}: {loser.GetBaseException().Message})");
        var second = services[outcomes.IndexOf(loser)];
        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => second.Initialise(Cancel));
        Assert.Contains("already initialised", again.Message, StringComparison.Ordinal);
    }

    // The second review's 17: a seed loaded into a database that holds rows of the seed and no counter meets a
    // unique violation that no other writer caused. The caller gets the provider's error, each time it tries,
    // and is never told to try again.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_seed_loaded_into_a_database_that_holds_rows_and_no_counter_gets_the_providers_error_and_is_not_told_to_retry()
    {
        var (a, b, _) = await DirectSite.CreatePair(databases: TestDatabases.PostgreSql);
        await using (a)
        await using (b)
        {
            var seed = (await a.Site.ExportSeed(Cancel)).Seed!;
            var row = SeedDocument.FromBytes(seed).Rows.All().First();
            await using var fresh = await b.NewInstance();
            await fresh.Store.CreateSchema(Cancel);
            await fresh.Store.Transactions.Run(new AddWithoutCounter(row), Cancel);

            for (var attempt = 1; attempt <= 2; attempt++)
            {
                var error = await Record.ExceptionAsync(() => fresh.Site.LoadSeed(seed, new DirectLink(a.Site, DirectSite.SiteB), Cancel));
                Assert.NotNull(error);
                Assert.IsNotType<CounterUnavailableException>(error);
                Assert.DoesNotContain("already initialised", error.Message, StringComparison.Ordinal);
                Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(error.GetBaseException()).SqlState);
            }
        }
    }

    /// <summary>Writes one row of a seed and no counter, as an operator's mistake or a partial restore would leave it.</summary>
    private sealed class AddWithoutCounter(ReplicatedRow row) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            writer.Add(row);
            return Task.FromResult(TransactionEnd<bool>.Committed(true, null));
        }
    }

    /// <summary>A link whose first request is interrupted, as a crash in the middle of a procedure would interrupt it.</summary>
    private sealed class Interrupting(CancellationTokenSource interruption) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            await interruption.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>A link that holds each of the first <paramref name="parties"/> requests until all have come, for ten seconds at most.</summary>
    private sealed class Meeting(IPeerLink inner, int parties) : IPeerLink
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public bool Met => _all.Task.IsCompletedSuccessfully;

        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            var arrived = Interlocked.Increment(ref _arrived);
            if (arrived == parties)
            {
                _all.TrySetResult();
            }

            if (arrived <= parties)
            {
                await Task.WhenAny(_all.Task, Task.Delay(TimeSpan.FromSeconds(10), cancellationToken));
            }

            return await inner.Send(request, cancellationToken);
        }
    }

    /// <summary>Holds each of the first <paramref name="parties"/> transactions at its start until all have come, for ten seconds at most.</summary>
    private sealed class MeetAtTheStart(int parties) : DbTransactionInterceptor
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public bool Met => _all.Task.IsCompletedSuccessfully;

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            var arrived = Interlocked.Increment(ref _arrived);
            if (arrived == parties)
            {
                _all.TrySetResult();
            }

            if (arrived <= parties)
            {
                await Task.WhenAny(_all.Task, Task.Delay(TimeSpan.FromSeconds(10), cancellationToken));
            }

            return result;
        }
    }
}
