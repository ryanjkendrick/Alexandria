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
