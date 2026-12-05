using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Product;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;

namespace Alexandria.Replication.Tests.OnPostgreSql;

// The races the reviews of P0-9 to P0-11 named for P0-19 (part 2, item 5) that no specification test
// runs, each on PostgreSQL with real concurrency. A local write raced against a responder fencing itself
// is C-117 (SelfFencingTests); two builds set at one instance is an engine test (ThreadedRaceTests). They
// name no case of their own: each shows on two threads a property its rule already states. Each runs on
// the server ALEXANDRIA_TEST_POSTGRES names, whatever provider the run uses, and is skipped where no server
// is configured, with a reason that begins "PostgreSQL:".
public sealed class NamedRaceTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<SpecWorld> World() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ProductSite(), TestDatabases.PostgreSql).CreateAsync(WorldSpec.TwoSites, Cancel));

    // The review of P0-10: the override of a skew deferral against a batch and against a handshake. Each
    // repetition A's clock goes an hour further ahead, so B defers A's changes. A writes, B pulls and defers it, A
    // writes again, and then B's override races B's next pull from A, whose handshake judges the buffer
    // again and whose batch brings the second write. Whichever commits first, the change deferred before
    // the race is applied once, by one of them; the second write is applied or deferred, never both; and
    // nothing is lost.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task The_override_of_a_skew_deferral_raced_against_a_batch_and_a_handshake_applies_each_deferred_change_once()
    {
        await using var w = await World();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var deferred = new Dictionary<int, ChangeRef>();
        var batched = new Dictionary<int, ChangeRef>();

        await w.Race<WriteOutcome<Done>, DeliveryReport>(
            "B's override of A's skew against B's pull from A",
            async (world, repetition) =>
            {
                // The override brings B's clock up to A's, so A goes a further hour ahead each time (T-6).
                await world.Skew(world.A, TimeSpan.FromHours(repetition + 1));
                var early = (await world.ActAssertCommitted(new UpdatePage(world.A, world.Admin, page) { Title = $"deferred {repetition}" })).Last();
                (await world.Pull(world.B, world.A)).Got(early).AssertBuffered(BufferReason.ClockSkew, "setup: A's write an hour ahead");
                deferred[repetition] = early;
                batched[repetition] = (await world.ActAssertCommitted(new UpdatePage(world.A, world.Admin, page) { Position = $"p{repetition}" })).Last();
                return new RacePair<WriteOutcome<Done>, DeliveryReport>(
                    new AcceptSkew(world.B, world.Admin, world.A),
                    Pull.Everything(world.B, world.A));
            },
            async (world, run) =>
            {
                run.First.AssertCommitted($"the override (schedule {run.Schedule})");
                run.Second.AssertExchange(ExchangeResult.Completed);
                var log = (await world.Log(world.B)).Changes;
                var buffer = (await world.Replication(world.B)).Buffer;
                var early = deferred[run.Repetition];
                (await world.Disposition(world.B, early)).AssertDisposition(ChangeDisposition.Applied, $"the change deferred before the race (schedule {run.Schedule})");
                Assert.Single(log, c => c.Ref.Id == early.Id);
                Assert.DoesNotContain(buffer, e => e.Change.Id == early.Id);
                var late = batched[run.Repetition];
                var applied = log.Count(c => c.Ref.Id == late.Id);
                var held = buffer.Count(e => e.Change.Id == late.Id && e.Reason == BufferReason.ClockSkew);
                Assert.True(applied + held == 1, $"The pull's batch is applied once or deferred once, not both ({applied} applied, {held} deferred; schedule {run.Schedule}).");
            },
            repetitions: 40);

        // The last pull's batch may still be deferred; an override with nothing deferred is refused as invalid.
        await w.Act(new AcceptSkew(w.B, w.Admin, w.A));
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // The companion of D-5 (the second review): a pull never leaves B's received cursor at or above a change of
    // A that B does not hold, when two writers at A meet. Each round holds a first writer at A after it has taken
    // the counter (at its first store of a change), starts a second writer at A and then B's pull from A, and
    // only then lets the first go; a change B has not taken yet comes first, so that the pull asks from below the
    // held writer's sequence. The counter keeps the second waiting, so A's sequences commit in their order and the
    // pull never sees a later one before an earlier one. Were the sequence taken outside the exclusion, as a
    // database sequence would take it, the second would commit first, and the
    // pull would hand B a change above the first writer's: B would hold it without its predecessor (T-1). B's
    // received cursor itself would still not pass the missing change, since the puller moves it only over a
    // run with no gap (docs/implementation/evidence/P0-19-m7-sequence-outside-the-exclusion.py).
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task D5_a_pull_meeting_two_writers_never_leaves_the_received_cursor_past_a_change_not_stored()
    {
        var gate = new HoldFirstChangeStore();
        var (a, b, administrator) = await DirectSite.CreatePair(databases: TestDatabases.PostgreSql, observer: gate);
        await using (a)
        await using (b)
        {
            var atA = new Npgsql.NpgsqlConnectionStringBuilder(a.ConnectionString).Database!;

            // B was seeded from A: what A wrote before the seed is held at B as rows, not as changes.
            Assert.Equal(ExchangeOutcome.Completed, (await b.PullFrom(a)).Outcome);
            var before = (await a.Read(r => r.Counter(default)))!.NextSequence.Value;
            for (var round = 0; round < 10; round++)
            {
                var key = round;

                // A change B has not taken yet, so that the pull asks from below the held writer's sequence: the
                // responder serves nothing whose first change is not the next one asked for, but it does not look
                // for a gap above that first one.
                (await a.Site.CreateProject(administrator, $"z{key}", $"Before {key}", Cancel)).AssertCommitted();
                var held = gate.Arm(atA);
                var first = Task.Run(async () => (await a.Site.CreateProject(administrator, $"f{key}", $"First {key}", Cancel)).AssertCommitted(), Cancel);
                await held.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                var second = Task.Run(async () => (await a.Site.CreateProject(administrator, $"s{key}", $"Second {key}", Cancel)).AssertCommitted(), Cancel);
                await Task.WhenAny(second, Task.Delay(TimeSpan.FromMilliseconds(500), Cancel));
                var pull = Task.Run(() => b.PullFrom(a), Cancel);
                await Task.WhenAny(pull, Task.Delay(TimeSpan.FromMilliseconds(500), Cancel));
                gate.Release();
                await Task.WhenAll(first, second, pull).WaitAsync(TimeSpan.FromSeconds(60), Cancel);

                Assert.Equal(ExchangeOutcome.Completed, (await pull).Outcome);
                await AssertReceivedCursorHolds(a, b, before, round);
            }

            Assert.Equal(ExchangeOutcome.Completed, (await b.PullFrom(a)).Outcome);
            await AssertReceivedCursorHolds(a, b, before, 10);
        }
    }

    private static async Task AssertReceivedCursorHolds(DirectSite a, DirectSite b, long from, int round)
    {
        var counter = (await a.Read(r => r.Counter(default)))!;
        var stream = counter.Stream!.Value;
        var cursor = (await b.Read(r => r.Cursors(default))).Single(c => c.OriginSite == stream.Site && c.OriginIncarnation == stream.Incarnation);
        var written = (await a.Read(r => r.Changes(default))).Where(c => c.OriginSite == stream.Site && c.OriginIncarnation == stream.Incarnation).ToList();
        var held = (await b.Read(r => r.Changes(default))).Select(c => c.Id).ToHashSet();
        foreach (var change in written.Where(c => c.Sequence.Value >= from && c.Sequence.Value <= cursor.ReceivedSequence.Value))
        {
            Assert.True(held.Contains(change.Id), $"D-5: B's received cursor of A's stream is {cursor.ReceivedSequence.Value} after round {round}, but B does not hold A's change {change.Sequence.Value}.");
        }

        // T-1: a reader never sees a sequence before every lower one is visible, so no pull hands B a change of
        // A's stream above one it has not handed it.
        var heldOfA = written.Where(c => c.Sequence.Value >= from && held.Contains(c.Id)).Select(c => c.Sequence.Value).ToHashSet();
        foreach (var sequence in heldOfA)
        {
            for (var lower = from; lower < sequence; lower++)
            {
                Assert.True(heldOfA.Contains(lower), $"T-1: after round {round} B holds A's change {sequence} but not {lower}.");
            }
        }
    }

    /// <summary>Holds, once armed, the first store of a change at the database named until released.</summary>
    private sealed class HoldFirstChangeStore : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private string? _database;
        private TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Arm(string database)
        {
            _held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _database, database);
            return _held.Task;
        }

        public void Release() => _release.TrySetResult();

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await Hold(command);
            return result;
        }

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await Hold(command);
            return result;
        }

        private async Task Hold(System.Data.Common.DbCommand command)
        {
            if (command.Transaction is not null
                && command.CommandText.Contains("INSERT INTO \"Change\"", StringComparison.Ordinal)
                && Volatile.Read(ref _database) is { } database
                && string.Equals(command.Connection?.Database, database, StringComparison.Ordinal)
                && Interlocked.CompareExchange(ref _database, null, database) == database)
            {
                _held.TrySetResult();
                await _release.Task.WaitAsync(TimeSpan.FromSeconds(60));
            }
        }
    }

    // The review of P0-9: two applies and a local write cannot deadlock. At B, two pulls from A and a local
    // write run at once, round after round, while A keeps writing. Every writer takes the counter first and
    // nothing before it (the guard on the order of a writer's locks checks that on every statement), so no
    // two can hold locks in opposite orders: every round ends, nothing fails, and B converges with A.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task Two_applies_and_a_local_write_at_one_site_never_deadlock()
    {
        var (a, b, administrator) = await DirectSite.CreatePair(databases: TestDatabases.PostgreSql);
        await using (a)
        await using (b)
        {
            for (var round = 0; round < 30; round++)
            {
                for (var i = 0; i < 3; i++)
                {
                    (await a.Site.CreateProject(administrator, $"a{round}x{i}", $"A {round}.{i}", Cancel)).AssertCommitted();
                }

                var key = round;
                var pulls = new[] { Task.Run(() => b.PullFrom(a), Cancel), Task.Run(() => b.PullFrom(a), Cancel) };
                var write = Task.Run(async () => (await b.Site.CreateProject(administrator, $"b{key}", $"B {key}", Cancel)).AssertCommitted(), Cancel);
                var all = Task.WhenAll(pulls[0], pulls[1], write);
                var done = await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(60), Cancel));
                Assert.True(done == all, $"Round {round} did not end within a minute.");
                await all;
                Assert.All(pulls, p => Assert.Equal(ExchangeOutcome.Completed, p.Result.Outcome));
            }

            Assert.Equal(ExchangeOutcome.Completed, (await b.PullFrom(a)).Outcome);
            var atA = (await a.Read(r => r.All<ProjectRow>(default))).Select(p => p.Id).ToHashSet();
            var atB = (await b.Read(r => r.All<ProjectRow>(default))).Select(p => p.Id).ToHashSet();
            Assert.Subset(atB, atA);
            Assert.Equal(atA.Count + 30, atB.Count);
        }
    }
}
