using Alexandria.Core;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests: what Interrupted does to an instance between two of its transactions. The fake's write has
// three transactions, and its log shows a change after the second.
public class InterruptionTests
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static async Task<(SimulatedWorld World, FakeSite Site, ChangeRef Change)> ThreeTransactions(int shownAfter = 2, bool settled = true)
    {
        var (world, site) = await Create();
        var stream = await Stream(world, B, 7);
        var id = FakeSiteHost.Delivered(stream, 1).Change;
        var envelope = new ChangeEnvelope(
            id.Id, id.Coordinates, id.Hlc, world.Spec.Start, EntityKind.Page, new EntityId(new Guid("00000000-0000-7000-8000-0000000000f2")),
            PurgeScope.Empty, OperationKind.Update, "{}", ValueSet<EntityRef>.Empty, null, ValueSet<ContentHash>.Empty, isStub: false);
        site[A].TransactionsPerWrite = 3;
        site[A].AfterTransaction = transaction =>
        {
            if (transaction == shownAfter)
            {
                site[A].LogEntries.Add(new StoredChange(envelope, StoredForm.Whole, world.Spec.Start, RunningTime.Zero)
                {
                    Disposition = settled ? ChangeDisposition.Applied : null,
                });
            }
        };
        return (world, site, id);
    }

    private static Interrupted<WriteOutcome<EntityRef>> Writing(ISimulation world, Moment at, Interruption does) =>
        new(Project(world, A, "one"), A, at, does);

    private static int Transactions(FakeSite site) => site.Entries("A CreateProject transaction").Count;

    [Fact]
    public async Task A_stop_leaves_what_was_committed_and_stops_the_instance_before_its_next_transaction()
    {
        var (world, site, change) = await ThreeTransactions();
        await using var _ = world;

        var outcome = await world.Act(Writing(world, new Moment.Settled(change), new Interruption.Stop()));

        Assert.Equal(new InterruptedOutcome<WriteOutcome<EntityRef>>(MomentReached.BetweenTransactions, false, null), outcome);
        Assert.Equal(2, Transactions(site));
        Assert.False(site[A].IsRunning);
        await world.Act(new StartInstance(A));
        await world.Act(Project(world, A, "two"));
        Assert.Equal(5, Transactions(site));
    }

    [Fact]
    public async Task A_host_that_catches_the_stop_begins_no_further_transaction_and_its_answer_is_discarded()
    {
        var (world, site, change) = await ThreeTransactions();
        await using var _ = world;
        var stops = 0;
        site[A].BeforeWrite = async () =>
        {
            site[A].BeforeWrite = null;
            await site[A].Write(Project(world, A, "within")).ContinueWith(_ => stops++, TaskScheduler.Default);
        };

        var outcome = await world.Act(Writing(world, new Moment.Settled(change), new Interruption.Stop()));

        Assert.Equal((MomentReached.BetweenTransactions, false), (outcome.Moment, outcome.Answered));
        Assert.Equal((1, 2), (stops, Transactions(site)));
        Assert.False(site[A].IsRunning);
    }

    [Fact]
    public async Task A_failure_that_comes_out_of_the_action_is_its_end_and_the_instance_goes_on()
    {
        var (world, site, change) = await ThreeTransactions();
        await using var _ = world;

        var outcome = await world.Act(Writing(world, new Moment.Settled(change), new Interruption.Failure()));

        Assert.Equal(new InterruptedOutcome<WriteOutcome<EntityRef>>(MomentReached.BetweenTransactions, false, null), outcome);
        Assert.Equal(2, Transactions(site));
        Assert.True(site[A].IsRunning);
        await world.Act(Project(world, A, "two"));
        Assert.Equal(5, Transactions(site));
    }

    [Fact]
    public async Task A_failure_the_host_answers_for_is_put_to_it_once_and_leaves_its_answer()
    {
        var (world, site, change) = await ThreeTransactions();
        await using var _ = world;
        site[A].BeforeWrite = async () =>
        {
            site[A].BeforeWrite = null;
            await Assert.ThrowsAsync<StoreFailedException>(() => site[A].Write(Project(world, A, "within")));
        };

        var outcome = await world.Act(Writing(world, new Moment.Settled(change), new Interruption.Failure()));

        Assert.Equal((MomentReached.BetweenTransactions, true), (outcome.Moment, outcome.Answered));
        Assert.True(outcome.Answer!.IsCommitted);
        Assert.Equal(5, Transactions(site));
    }

    [Fact]
    public async Task Another_exception_of_the_action_is_not_taken_for_the_failure()
    {
        var (world, site, change) = await ThreeTransactions();
        await using var _ = world;
        site[A].AfterTransaction += transaction =>
        {
            if (transaction == 1)
            {
                throw new InvalidOperationException("the host's own");
            }
        };

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => world.Act(Writing(world, new Moment.Settled(change), new Interruption.Failure())));

        Assert.Equal("the host's own", thrown.Message);
    }

    [Fact]
    public async Task A_step_of_the_clocks_is_taken_by_the_instance_alone_and_the_action_goes_on()
    {
        var (world, site, change) = await ThreeTransactions();
        await using var _ = world;
        var (a, b) = (await Clocks(world, A), await Clocks(world, B));
        var seen = new List<DateTimeOffset>();
        site[A].AfterTransaction += _ => seen.Add(site[A].Context.Sources.WallClock.GetUtcNow());

        var outcome = await world.Act(Writing(world, new Moment.Settled(change), new Interruption.Clock(new ClockStep.Elapse(Minute))));

        Assert.Equal((MomentReached.BetweenTransactions, true), (outcome.Moment, outcome.Answered));
        Assert.Equal([a.WallClock, a.WallClock, a.WallClock + Minute], seen);
        Assert.Equal(b, await Clocks(world, B));
    }

    [Theory]
    [InlineData(3, MomentReached.AtTheEnd)]
    [InlineData(4, MomentReached.Never)]
    public async Task A_moment_that_comes_with_the_last_transaction_or_never_is_said_so(int shownAfter, MomentReached expected)
    {
        var (world, site, change) = await ThreeTransactions(shownAfter);
        await using var _ = world;

        var outcome = await world.Act(Writing(world, new Moment.Settled(change), new Interruption.Failure()));

        Assert.Equal((expected, true), (outcome.Moment, outcome.Answered));
        Assert.Equal(3, Transactions(site));
    }

    [Fact]
    public async Task A_stop_at_the_end_of_the_action_stops_the_instance_and_discards_its_answer()
    {
        var (world, site, change) = await ThreeTransactions(shownAfter: 3);
        await using var _ = world;

        var outcome = await world.Act(Writing(world, new Moment.Settled(change), new Interruption.Stop()));

        Assert.Equal(new InterruptedOutcome<WriteOutcome<EntityRef>>(MomentReached.AtTheEnd, false, null), outcome);
        Assert.False(site[A].IsRunning);
    }

    [Fact]
    public async Task A_change_without_a_disposition_is_held_and_not_settled()
    {
        foreach (var (moment, expected) in new (Func<ChangeRef, Moment>, MomentReached)[]
        {
            (c => new Moment.Held(c), MomentReached.BetweenTransactions),
            (c => new Moment.Settled(c), MomentReached.Never),
        })
        {
            var (world, _, change) = await ThreeTransactions(settled: false);
            await using var _w = world;

            Assert.Equal(expected, (await world.Act(Writing(world, moment(change), new Interruption.Failure()))).Moment);
        }
    }

    [Theory]
    [InlineData(-1, MomentReached.Never)]
    [InlineData(0, MomentReached.BetweenTransactions)]
    [InlineData(1, MomentReached.BetweenTransactions)]
    public async Task A_clock_is_reached_where_the_instance_shows_that_hlc_or_a_higher_one(int above, MomentReached expected)
    {
        var (world, site, change) = await ThreeTransactions();
        await using var _ = world;
        Hlc Later(int by) => new(change.Hlc.PhysicalMilliseconds + by, change.Hlc.Logical, change.Hlc.Site, change.Hlc.Incarnation);
        site[A].AfterTransaction = transaction => site[A].LastHlc = transaction == 1 ? null : Later(1 + above);

        var outcome = await world.Act(Writing(world, new Moment.ClockReached(Later(1)), new Interruption.Stop()));

        Assert.Equal(expected, outcome.Moment);
        Assert.Equal(expected == MomentReached.Never ? 3 : 2, Transactions(site));
    }

    [Fact]
    public async Task An_interrupted_action_is_interrupted_again_at_another_moment()
    {
        var (world, site, change) = await ThreeTransactions(shownAfter: 1);
        await using var _ = world;
        var later = change with { Id = new ChangeId(new Guid("00000000-0000-7000-8000-0000000000f9")) };
        site[A].AfterTransaction += transaction =>
        {
            if (transaction == 2)
            {
                var first = site[A].LogEntries[0];
                site[A].LogEntries.Add(first with { Envelope = Copy(first.Envelope, later.Id) });
            }
        };

        var outcome = await world.Act(new Interrupted<InterruptedOutcome<WriteOutcome<EntityRef>>>(
            Writing(world, new Moment.Settled(change), new Interruption.Clock(new ClockStep.Elapse(Minute))),
            A, new Moment.Settled(later), new Interruption.Stop()));

        Assert.Equal((MomentReached.BetweenTransactions, false), (outcome.Moment, outcome.Answered));
        Assert.Equal(2, Transactions(site));
        Assert.Equal(world.Spec.Start + Minute, (await Clocks(world, A)).WallClock);
        Assert.False(site[A].IsRunning);
    }

    [Fact]
    public async Task A_mistaken_test_is_told_so()
    {
        var (world, _, change) = await ThreeTransactions();
        await using var _w = world;
        await world.Act(Project(world, A, "shows the change"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Act(Writing(world, new Moment.Settled(change), new Interruption.Stop())));
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Act(
            Writing(world, new Moment.OwnChange(), new Interruption.Clock(new ClockStep.RestartService(Minute)))));
    }

    private static ChangeEnvelope Copy(ChangeEnvelope e, ChangeId id) => new(
        id, e.Coordinates, e.Hlc, e.CreatedAt, e.EntityType, e.EntityId, e.PurgeScope, e.Operation, e.Payload, e.Dependencies, e.ActorId, e.BlobHashes, e.IsStub);
}
