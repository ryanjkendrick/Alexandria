using Alexandria.Core;
using Alexandria.Simulation;
using Alexandria.Simulation.Hosting;
using static Alexandria.Replication.Tests.Engine.Worlds;

namespace Alexandria.Replication.Tests.Engine;

// The engine's own tests (P0-5): each pull selection and option. The puller's fake selects two
// streams of B, the first through 5 and the second through 3, from nothing. They name no rule and
// no case.
public class PullTests
{
    private static readonly IncarnationId First = new(new Guid("00000000-0000-4000-8000-0000000000e1"));
    private static readonly IncarnationId Second = new(new Guid("00000000-0000-4000-8000-0000000000e2"));

    private static async Task<(Alexandria.Simulation.Engine.SimulatedWorld World, FakeSite Site, OriginStream S1, OriginStream S2)> TwoStreams()
    {
        var (world, site) = await Create(configure: host => host.Selection = h =>
        {
            var b = h.Context.Directory.IdOf("B");
            var (s1, s2) = (new OriginStream(b, First), new OriginStream(b, Second));
            return h.Me.Name == "B" ? [] :
            [
                new StreamExtent(s1, new Sequence(h.Held(s1)), new Sequence(5)),
                new StreamExtent(s2, new Sequence(h.Held(s2)), new Sequence(3)),
            ];
        });
        var b = (await world.Observe.Replication(B)).Site;
        return (world, site, new OriginStream(b, First), new OriginStream(b, Second));
    }

    private static string Delivered(DeliveryReport report, OriginStream s1) =>
        string.Join(" ", report.Delivered.Select(d => $"{(d.Change.Coordinates.Stream == s1 ? "s1" : "s2")}#{d.Change.Coordinates.Sequence}"));

    private static List<string> Fetches(FakeSite site) => site.Entries("fetches");

    private static ChangeRef Change(OriginStream stream, long sequence) => FakeSiteHost.Delivered(stream, sequence).Change;

    [Fact]
    public async Task Everything_takes_each_selected_stream_in_the_puller_order_in_batches_then_the_chunk_sets()
    {
        var (world, site, s1, _) = await TwoStreams();
        await using var _ = world;

        var report = await world.Act(Pull.Everything(A, B) with { BatchSize = 2 });

        Assert.Equal(ExchangeResult.Completed, report.Result);
        Assert.Equal("s1#1 s1#2 s1#3 s1#4 s1#5 s2#1 s2#2 s2#3", Delivered(report, s1));
        Assert.Equal(5, Fetches(site).Count);
        Assert.All(Fetches(site), f => Assert.Contains("limit 2", f, StringComparison.Ordinal));
        Assert.Single(site.Entries("asks B for chunk sets"));
    }

    [Fact]
    public async Task The_handshake_alone_fetches_nothing_and_asks_for_no_chunk_sets()
    {
        var (world, site, _, _) = await TwoStreams();
        await using var _ = world;

        var report = await world.Act(new Pull(A, B, new PullSelection.HandshakeOnly()));

        Assert.Equal(ExchangeResult.Completed, report.Result);
        Assert.Empty(report.Delivered);
        Assert.Empty(Fetches(site));
        Assert.Empty(site.Entries("chunk sets"));
    }

    /// <summary>The last step that a conducted pull makes.</summary>
    public enum LastStep
    {
        Handshake,
        Batch,
        ChunkSets,
    }

    // What the host's last step came to, and how it stands when it is asked at the end. The host whose pull completes the
    // handshake has stopped by then; the fake is set so from the start, since only the end asks.
    [Theory]
    [InlineData(LastStep.Batch, ExchangeResult.Unreachable, false, ExchangeResult.Unreachable)]
    [InlineData(LastStep.ChunkSets, ExchangeResult.Unreachable, false, ExchangeResult.Unreachable)]
    [InlineData(LastStep.ChunkSets, ExchangeResult.RefusedDeregistered, false, ExchangeResult.RefusedDeregistered)]
    [InlineData(LastStep.ChunkSets, null, false, ExchangeResult.Completed)]
    [InlineData(LastStep.Handshake, ExchangeResult.Completed, true, ExchangeResult.Completed)]
    [InlineData(LastStep.Handshake, ExchangeResult.Unreachable, true, ExchangeResult.Unreachable)]
    [InlineData(LastStep.Batch, ExchangeResult.Unreachable, true, ExchangeResult.Completed)]
    [InlineData(LastStep.Batch, ExchangeResult.RefusedDeregistered, true, ExchangeResult.RefusedDeregistered)]
    [InlineData(LastStep.ChunkSets, ExchangeResult.Unreachable, true, ExchangeResult.Completed)]
    [InlineData(LastStep.ChunkSets, ExchangeResult.NotRegistered, true, ExchangeResult.NotRegistered)]
    public async Task A_conducted_pull_answers_with_its_last_step_and_as_completed_at_a_puller_stopped_at_pruned_history(
        LastStep last, ExchangeResult? came, bool stopped, ExchangeResult expected)
    {
        var (world, site, _, _) = await TwoStreams();
        await using var _ = world;
        Script(site[A], last, came);
        (site[A].Mode, site[A].Step) = stopped ? (SiteMode.Maintenance, RestoreStep.PrunedHistory) : (SiteMode.Open, null as RestoreStep?);

        Assert.Equal(expected, (await world.Act(Conducted(last))).Result);
    }

    [Theory]
    [InlineData(LastStep.Handshake, ExchangeResult.Completed, ExchangeResult.Unreachable)]
    [InlineData(LastStep.Handshake, ExchangeResult.GoneBack, ExchangeResult.GoneBack)]
    [InlineData(LastStep.Handshake, ExchangeResult.RefusedDeregistered, ExchangeResult.RefusedDeregistered)]
    [InlineData(LastStep.Handshake, ExchangeResult.RefusedRuleVersion, ExchangeResult.RefusedRuleVersion)]
    [InlineData(LastStep.Batch, ExchangeResult.GoneBack, ExchangeResult.GoneBack)]
    [InlineData(LastStep.Batch, ExchangeResult.Unreachable, ExchangeResult.Unreachable)]
    [InlineData(LastStep.ChunkSets, ExchangeResult.Completed, ExchangeResult.Unreachable)]
    [InlineData(LastStep.ChunkSets, ExchangeResult.RefusedDeregistered, ExchangeResult.Unreachable)]
    public async Task A_conducted_pull_at_a_puller_that_has_gone_back_by_its_end_says_so_only_where_its_own_step_found_it(
        LastStep last, ExchangeResult came, ExchangeResult expected)
    {
        var (world, site, _, _) = await TwoStreams();
        await using var _ = world;
        Script(site[A], last, came);

        // A restore that had stopped at pruned history first is one too.
        site[A].Step = RestoreStep.PrunedHistory;
        var select = site[A].Selection;
        site[A].Selection = host =>
        {
            host.Mode = SiteMode.GoneBack;
            return select(host);
        };
        if (last == LastStep.Handshake)
        {
            site[A].HandshakeResult = _ =>
            {
                site[A].Mode = SiteMode.GoneBack;
                return came;
            };
        }

        Assert.Equal(expected, (await world.Act(Conducted(last))).Result);
    }

    // The fake passes no interleaving point in a pull, so the only one is the engine's own, between the last step and the
    // question how the puller stands. A write beside the pull makes the fake one that has gone back.
    [Theory]
    [InlineData(LastStep.Handshake, ExchangeResult.Completed, true)]
    [InlineData(LastStep.Batch, ExchangeResult.Unreachable, true)]
    [InlineData(LastStep.ChunkSets, ExchangeResult.Completed, true)]
    [InlineData(LastStep.Handshake, ExchangeResult.RefusedDeregistered, false)]
    public async Task In_a_race_the_other_action_may_come_before_a_conducted_pull_ends_whose_handshake_was_completed(
        LastStep last, ExchangeResult came, bool mayComeBetween)
    {
        var (world, site, _, _) = await TwoStreams();
        await using var _ = world;
        Script(site[A], last, came);
        site[A].AfterWrite = () => site[A].Mode = SiteMode.GoneBack;
        var opened = 0;

        var report = await world.Race(new RaceSpec<DeliveryReport, WriteOutcome<EntityRef>>(
            "a conducted pull against what stops its instance",
            (w, i) =>
            {
                site[A].Mode = SiteMode.Open;
                opened = site[A].Pulls;
                return Task.FromResult(new RacePair<DeliveryReport, WriteOutcome<EntityRef>>(Conducted(last), Project(w, A, $"k{i}")));
            })
        {
            Repetitions = 40,
            Verify = (_, run) =>
            {
                // One turn starts the pull and makes its steps; the second, where there is one, ends it.
                var turns = run.Schedule.Split(' ');
                var pull = turns.Index().Where(t => t.Item == "F").Select(t => t.Index).ToList();
                var goneBackAt = Array.LastIndexOf(turns, "S");
                var begun = site[A].Pulls > opened;
                Assert.Equal(pull[0] < goneBackAt, begun);
                Assert.Equal(begun && mayComeBetween ? 2 : 1, pull.Count);
                Assert.Equal(begun && pull[^1] < goneBackAt ? came : ExchangeResult.Unreachable, run.First.Result);
                return Task.CompletedTask;
            },
        });

        Assert.Equal(mayComeBetween, report.Runs.Any(r => r.Schedule.Split(' ') is var t && Array.IndexOf(t, "F") < Array.LastIndexOf(t, "S") && t[^1] == "F"));
    }

    // SimulatedWorld.BeforeEachTransaction is awaited before each transaction of an instance, and the fuzzer's trace counts on
    // that. The fake begins none in a pull; it begins one in a write, which shows that the hook is heard.
    // Catches: the engine's own turn at the end of a conducted pull taken outside a race too, where it is no transaction.
    [Theory]
    [InlineData(LastStep.Handshake)]
    [InlineData(LastStep.ChunkSets)]
    public async Task Outside_a_race_the_end_of_a_conducted_pull_is_not_told_as_the_start_of_a_transaction(LastStep last)
    {
        var (world, _, _, _) = await TwoStreams();
        await using var _ = world;
        var told = 0;
        world.BeforeEachTransaction = () =>
        {
            told++;
            return ValueTask.CompletedTask;
        };

        Assert.Equal(ExchangeResult.Completed, (await world.Act(Conducted(last))).Result);
        Assert.Equal(0, told);

        await world.Act(Project(world, A, "k"));
        Assert.Equal(1, told);
    }

    private static void Script(FakeSiteHost host, LastStep last, ExchangeResult? came)
    {
        switch (last)
        {
            case LastStep.Handshake:
                host.HandshakeResult = _ => came ?? ExchangeResult.Completed;
                break;
            case LastStep.Batch:
                host.BatchResult = came;
                break;
            default:
                host.ChunkSetResult = came;
                break;
        }
    }

    private static Pull Conducted(LastStep last) =>
        last == LastStep.Handshake ? new Pull(A, B, new PullSelection.HandshakeOnly()) : Pull.Everything(A, B) with { BatchSize = 2 };

    [Fact]
    public async Task Through_takes_the_change_stream_up_to_and_including_it_and_never_widens_the_selection()
    {
        var (world, _, s1, s2) = await TwoStreams();
        await using var _ = world;

        Assert.Equal("s2#1 s2#2", Delivered(await world.Act(new Pull(A, B, new PullSelection.Through(Change(s2, 2)))), s1));
        Assert.Equal("s2#3", Delivered(await world.Act(new Pull(A, B, new PullSelection.Through(Change(s2, 9)))), s1));
        var elsewhere = new OriginStream(s1.Site, new IncarnationId(new Guid("00000000-0000-4000-8000-0000000000e9")));
        Assert.Empty((await world.Act(new Pull(A, B, new PullSelection.Through(Change(elsewhere, 1))))).Delivered);
    }

    [Fact]
    public async Task In_order_takes_each_named_change_in_turn_with_what_of_its_stream_precedes_it()
    {
        var (world, _, s1, s2) = await TwoStreams();
        await using var _ = world;

        var report = await world.Act(new Pull(A, B, new PullSelection.InOrder(new ValueList<ChangeRef>([Change(s2, 1), Change(s1, 3), Change(s2, 3)]))));

        Assert.Equal("s2#1 s1#1 s1#2 s1#3 s2#2 s2#3", Delivered(report, s1));
    }

    [Fact]
    public async Task A_batch_is_one_fetch_of_the_next_changes_of_one_stream()
    {
        var (world, site, s1, _) = await TwoStreams();
        await using var _ = world;

        var report = await world.Act(new Pull(A, B, new PullSelection.Batch(s1, 2)) { BatchSize = 1 });

        Assert.Equal("s1#1 s1#2", Delivered(report, s1));
        Assert.Single(Fetches(site));
    }

    [Fact]
    public async Task A_random_order_interleaves_the_streams_from_its_seed_and_takes_everything()
    {
        var orders = new List<string>();
        foreach (var seed in new ulong[] { 1, 2, 3, 4, 5, 1 })
        {
            var (world, _, s1, _) = await TwoStreams();
            await using var _ = world;
            var report = await world.Act(new Pull(A, B, new PullSelection.RandomOrder(seed)) { BatchSize = 1 });
            var order = Delivered(report, s1);
            orders.Add(order);
            Assert.Equal("s1#1 s1#2 s1#3 s1#4 s1#5", string.Join(" ", order.Split(' ').Where(c => c.StartsWith("s1", StringComparison.Ordinal))));
            Assert.Equal("s2#1 s2#2 s2#3", string.Join(" ", order.Split(' ').Where(c => c.StartsWith("s2", StringComparison.Ordinal))));
        }

        Assert.Equal(orders[0], orders[5]);
        Assert.True(orders.Distinct().Count() > 1, string.Join(" | ", orders));
    }

    [Fact]
    public async Task Delivering_twice_gives_the_puller_each_batch_a_second_time_as_the_responder_sent_it()
    {
        var (world, site, s1, _) = await TwoStreams();
        await using var _ = world;

        var report = await world.Act(Pull.Everything(A, B) with { BatchSize = 3, DeliverTwice = true });

        Assert.Equal("s1#1 s1#2 s1#3 s1#1 s1#2 s1#3 s1#4 s1#5 s1#4 s1#5 s2#1 s2#2 s2#3 s2#1 s2#2 s2#3", Delivered(report, s1));
        Assert.Equal(6, Fetches(site).Count);
    }

    [Fact]
    public async Task Stopping_after_applying_stops_the_puller_in_its_first_batch_until_it_is_started()
    {
        var (world, site, _, _) = await TwoStreams();
        await using var _ = world;

        var report = await world.Act(Pull.Everything(A, B) with { BatchSize = 10, StopAfterApplying = 5 });

        Assert.Equal(ExchangeResult.PullerStopped, report.Result);
        Assert.Empty(report.Delivered);
        Assert.Contains("stop 5", Assert.Single(Fetches(site)), StringComparison.Ordinal);
        Assert.False(site[A].IsRunning);
        Assert.Equal(ReadOnlyReason.Stopped, (await world.Act(Project(world, A, "k"))).Refusal?.ReadOnlyReason);

        await world.Act(new StartInstance(A));
        var again = await world.Act(Pull.Everything(A, B) with { BatchSize = 10 });
        Assert.Equal(8, again.Delivered.Count);
        Assert.DoesNotContain("stop 5", Fetches(site)[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_handshake_ends_the_exchange_with_the_refusal()
    {
        var (world, site, _, _) = await TwoStreams();
        await using var _ = world;
        site[A].HandshakeResult = _ => ExchangeResult.RefusedDeregistered;

        var report = await world.Act(Pull.Everything(A, B));

        Assert.Equal(ExchangeResult.RefusedDeregistered, report.Result);
        Assert.Empty(Fetches(site));
    }

    [Fact]
    public async Task A_forged_change_is_built_by_the_receiver_from_the_original_found_in_a_log()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var b = (await world.Observe.Replication(B)).Site;
        var stream = new OriginStream(b, First);
        var original = new ChangeEnvelope(
            new ChangeId(new Guid("00000000-0000-7000-8000-0000000000f1")), new Coordinates(b, First, new Sequence(1)),
            new Hlc(1, 0, b, First), world.Spec.Start, EntityKind.Page, new EntityId(new Guid("00000000-0000-7000-8000-0000000000f2")),
            PurgeScope.Empty, OperationKind.Update, "{}", ValueSet<EntityRef>.Empty, null, ValueSet<ContentHash>.Empty, isStub: false);
        site[B].LogEntries.Add(new StoredChange(original, StoredForm.Whole, world.Spec.Start, RunningTime.Zero));
        var reference = new ChangeRef(original.Id, original.Coordinates, original.Hlc);

        var report = await world.Act(new DeliverForged(A, reference, new Forgery.SecondWrite()));

        Assert.Equal((A, B, ExchangeResult.Completed), (report.Puller, report.Responder, report.Result));
        Assert.Equal(reference, Assert.Single(report.Delivered).Change);
        Assert.Contains($"A receives a forgery SecondWrite of {original.Id}", site.Journal);

        await world.Act(new StopInstance(A));
        Assert.Equal(ExchangeResult.Unreachable, (await world.Act(new DeliverForged(A, reference, new Forgery.SecondWrite()))).Result);
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Act(new DeliverForged(B, FakeSiteHost.Delivered(stream, 9).Change, new Forgery.ReusedCoordinates())));
    }

    [Fact]
    public async Task An_unqualified_pull_of_everything_is_the_product_loop_and_any_option_is_conducted_step_by_step()
    {
        var (world, site, s1, _) = await TwoStreams();
        await using var _ = world;

        var whole = await world.Act(Pull.Everything(A, B));
        Assert.Equal("s1#1 s1#2 s1#3 s1#4 s1#5 s2#1 s2#2 s2#3", Delivered(whole, s1));
        Assert.Equal((A, B, ExchangeResult.Completed), (whole.Puller, whole.Responder, whole.Result));
        Assert.Single(site.Entries("A pulls everything from B"));

        await world.Act(Pull.Everything(A, B) with { BatchSize = 2 });
        await world.Act(Pull.Everything(A, B) with { DeliverTwice = true });
        await world.Act(new Pull(A, B, new PullSelection.RandomOrder(3)));
        Assert.Single(site.Entries("A pulls everything from B"));
    }

    [Fact]
    public async Task A_host_that_delivers_beyond_the_named_change_or_the_limit_fails_the_pull()
    {
        var (world, site, s1, s2) = await TwoStreams();
        await using var _ = world;
        site[A].BatchOverride = (fetch, held) => [.. Enumerable.Range((int)held + 1, 3).Select(n => FakeSiteHost.Delivered(fetch.Stream, n))];

        var beyond = await Assert.ThrowsAsync<InvalidOperationException>(() => world.Act(new Pull(A, B, new PullSelection.Through(Change(s2, 2)))));
        Assert.Contains("for a fetch through 2", beyond.Message, StringComparison.Ordinal);
        var tooMany = await Assert.ThrowsAsync<InvalidOperationException>(() => world.Act(new Pull(A, B, new PullSelection.Batch(s1, 2))));
        Assert.Contains("for a fetch of at most 2", tooMany.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_that_answers_a_fetch_without_advancing_fails_the_pull()
    {
        var (world, site, _, _) = await TwoStreams();
        await using var _ = world;
        site[A].BatchOverride = (fetch, _) => [FakeSiteHost.Delivered(fetch.Stream, 1)];

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => world.Act(Pull.Everything(A, B) with { BatchSize = 1 }));

        Assert.Contains("no change of", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_batch_of_a_stream_not_selected_or_already_complete_fetches_nothing()
    {
        var (world, site, s1, _) = await TwoStreams();
        await using var _ = world;
        await world.Act(new Pull(A, B, new PullSelection.Through(Change(s1, 5))));
        var fetches = Fetches(site).Count;

        var complete = await world.Act(new Pull(A, B, new PullSelection.Batch(s1, 2)));
        var elsewhere = new OriginStream(s1.Site, new IncarnationId(new Guid("00000000-0000-4000-8000-0000000000e9")));
        var unselected = await world.Act(new Pull(A, B, new PullSelection.Batch(elsewhere, 2)));

        Assert.Empty(complete.Delivered);
        Assert.Empty(unselected.Delivered);
        Assert.Equal(fetches, Fetches(site).Count);
    }

    [Fact]
    public async Task Stopping_after_applying_goes_with_the_first_fetch_made_past_a_complete_stream()
    {
        var (world, site, s1, _) = await TwoStreams();
        await using var _ = world;
        await world.Act(new Pull(A, B, new PullSelection.Through(Change(s1, 5))));

        var report = await world.Act(Pull.Everything(A, B) with { BatchSize = 10, StopAfterApplying = 2 });

        Assert.Equal(ExchangeResult.PullerStopped, report.Result);
        Assert.Contains($"fetches {s1.Site} 0..3, limit 10, stop 2", Fetches(site)[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_forged_change_is_built_from_a_whole_copy_first_by_site_name_then_instance()
    {
        var (world, site) = await Create();
        await using var _ = world;
        var b = (await world.Observe.Replication(B)).Site;
        var original = new ChangeEnvelope(
            new ChangeId(new Guid("00000000-0000-7000-8000-0000000000f1")), new Coordinates(b, First, new Sequence(1)),
            new Hlc(1, 0, b, First), world.Spec.Start, EntityKind.Page, new EntityId(new Guid("00000000-0000-7000-8000-0000000000f2")),
            PurgeScope.Empty, OperationKind.Update, "{}", ValueSet<EntityRef>.Empty, null, ValueSet<ContentHash>.Empty, isStub: false);
        var reference = new ChangeRef(original.Id, original.Coordinates, original.Hlc);
        site[A].LogEntries.Add(new StoredChange(original, StoredForm.Stub, world.Spec.Start, RunningTime.Zero));
        site[B].LogEntries.Add(new StoredChange(original, StoredForm.Whole, world.Spec.Start, RunningTime.Zero));

        Assert.Equal(B, (await world.Act(new DeliverForged(B, reference, new Forgery.OtherCoordinates()))).Responder);
        site[A].LogEntries[0] = new StoredChange(original, StoredForm.Whole, world.Spec.Start, RunningTime.Zero);
        Assert.Equal(A, (await world.Act(new DeliverForged(B, reference, new Forgery.OtherCoordinates()))).Responder);

        site[B].Mode = SiteMode.OpenIsolated;
        Assert.Equal(ExchangeResult.Unreachable, (await world.Act(new DeliverForged(B, reference, new Forgery.OtherCoordinates()))).Result);
        site[B].Mode = SiteMode.GoneBack;
        Assert.Equal(ExchangeResult.Unreachable, (await world.Act(new DeliverForged(B, reference, new Forgery.OtherCoordinates()))).Result);
    }

    [Fact]
    public async Task A_responder_is_told_which_site_calls()
    {
        var (world, site, _, _) = await TwoStreams();
        await using var _ = world;
        var a = (await world.Observe.Replication(A)).Site;
        site[B].Callers.Clear();

        await world.Act(Pull.Everything(A, B));

        Assert.NotEmpty(site[B].Callers);
        Assert.All(site[B].Callers, c => Assert.Equal(a, c));
    }
}
