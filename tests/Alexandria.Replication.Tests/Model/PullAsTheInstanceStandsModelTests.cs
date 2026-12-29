using System.Text;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// I-9, I-10, K-4 (decision 147 (3)): what a whole pull answers whose handshake was completed, by what became of a later request of it and by how its instance stands when it ends, and what
// is recorded of a refusal that such a request meets. These tests run on the model alone.
public sealed class PullAsTheInstanceStandsModelTests
{
    /// <summary>The puller by the end of the pull: a running site, a restore in its replay, a restore that another exchange has stopped at pruned history meanwhile, or a running site that another
    /// exchange has shown meanwhile that it has gone back.</summary>
    public enum Stands
    {
        Open,
        Replaying,
        StoppedMeanwhile,
        GoneBackMeanwhile,
    }

    /// <summary>What the peer makes of the request.</summary>
    public enum Answer
    {
        Served,
        None,
        Deregistered,
        NotRegistered,
        RuleVersion,
    }

    public static TheoryData<bool, Answer, Stands> Rows()
    {
        var rows = new TheoryData<bool, Answer, Stands>();
        foreach (var chunks in new[] { false, true })
        {
            foreach (var answer in Enum.GetValues<Answer>())
            {
                foreach (var stands in Enum.GetValues<Stands>())
                {
                    rows.Add(chunks, answer, stands);
                }
            }
        }

        return rows;
    }

    // The peer that answers holds a project that A lacks, and the chunks that A wants. The handshake selects the one and the pull goes on to the other: the first request for changes, or
    // the one for chunk sets, meets the answer, and where the puller stops, it stops between that request and its answer.
    //
    // An instance that has gone back finds the peer out of reach, whatever was completed before and whatever it was refused, and records nothing. A stopped restore has completed the pull,
    // whatever it did not get, but a refusal is its answer and is recorded. At an instance that takes part an unanswered request makes the pull out of reach, and what came before stays.
    // A refusal is recorded as one of the handshake is: as deregistered, with the fence and the alert; as not registered, with an alert at a running site, and not at all at a restore.
    [RuleTheory("I-9", "I-10", "K-4", "K-2", "G-8")]
    [MemberData(nameof(Rows))]
    public async Task I9_a_pull_answers_by_a_later_request_and_by_how_its_instance_stands_when_it_ends(bool chunks, Answer answer, Stands stands)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        var h = await History(w, stands);
        var siteA = (await w.Replication(h.Puller)).Site;
        var responder = hosts.HostOf(h.Responder);
        var stored = TimeSpan.Zero;
        ExchangeMessage? handshake = null;
        var met = 0;
        var channel = new Scripted(h.Responder, async request =>
        {
            handshake ??= request;
            var kind = Encoding.UTF8.GetString(request.Content.Span);
            if (met != 0 || !kind.Contains(chunks ? "\"Want\"" : "\"Through\"", StringComparison.Ordinal))
            {
                return await responder.Respond(siteA, request);
            }

            met++;
            ExchangeMessage? answered = null;
            switch (answer)
            {
                case Answer.Served:
                    answered = await responder.Respond(siteA, request);
                    break;
                case Answer.Deregistered:
                    await w.ActAssertCommitted(new ConfigurePeer(h.Responder, w.Admin, w.A, PeerAction.Deregister));
                    answered = await responder.Respond(siteA, request);
                    await w.ActAssertCommitted(new ConfigurePeer(h.Responder, w.Admin, w.A, PeerAction.Register));
                    break;
                case Answer.NotRegistered:
                    answered = await responder.Respond(new SiteId(Guid.NewGuid()), request);
                    break;
                case Answer.RuleVersion: // P-9 makes the check in the handshake: the refusal is the one that the puller's handshake meets at a newer build.
                    await w.SetBuild(h.Responder, Builds.Rules(2, 2));
                    answered = await responder.Respond(siteA, handshake);
                    await w.SetBuild(h.Responder, SiteBuild.Current);
                    break;
            }

            if (stands is Stands.StoppedMeanwhile or Stands.GoneBackMeanwhile)
            {
                (await w.Handshake(h.Puller, h.Other)).AssertExchange(stands == Stands.GoneBackMeanwhile ? ExchangeResult.GoneBack : ExchangeResult.Completed);
            }

            stored = await StoppedRestoreTests.Stored(w, h.Puller);
            await w.Elapse(TimeSpan.FromMinutes(10));
            return answered;
        });

        var pull = await hosts.HostOf(h.Puller).PullEverything(channel);

        AssertSetup(met == 1, "the pull to make the request");
        var after = await w.Replication(h.Puller);
        AssertSetup(stands == Stands.StoppedMeanwhile == (after.RestoreStep == RestoreStep.PrunedHistory) && stands == Stands.GoneBackMeanwhile == (after.Mode == SiteMode.GoneBack), "the puller to stand as asked");
        var takesPart = stands is Stands.Open or Stands.Replaying;
        var refusal = answer switch
        {
            Answer.Deregistered => ExchangeResult.RefusedDeregistered,
            Answer.NotRegistered => ExchangeResult.NotRegistered,
            Answer.RuleVersion => ExchangeResult.RefusedRuleVersion,
            _ => (ExchangeResult?)null,
        };
        Assert.Equal(
            stands == Stands.GoneBackMeanwhile || (takesPart && answer == Answer.None) ? ExchangeResult.Unreachable : refusal ?? ExchangeResult.Completed,
            pull.Result);
        var served = answer == Answer.Served && takesPart;
        Assert.Equal(chunks || served, pull.Delivered.Any(d => d.Change == h.Served));
        Assert.Equal(served ? [h.Generation] : [], pull.ChunkSetsObtained);

        var recorded = served || (refusal is not null && stands != Stands.GoneBackMeanwhile);
        Assert.Equal(recorded ? TimeSpan.FromMinutes(10) : TimeSpan.Zero, await StoppedRestoreTests.Stored(w, h.Puller) - stored);
        var fenced = answer == Answer.Deregistered && recorded;
        var unregistered = answer == Answer.NotRegistered && stands == Stands.Open;
        if (stands is Stands.Open or Stands.GoneBackMeanwhile)
        {
            var alerts = (await w.Report(h.Puller)).Alerts.Where(a => a.IsActive).Select(a => a.Kind).ToList();
            Assert.Equal((fenced, unregistered), (alerts.Contains(AlertKind.DeregisteredByPeer), alerts.Contains(AlertKind.PeerNotRegistered)));
            Assert.Equal(fenced, after.ReadOnly == ReadOnlyReason.DeregisteredByPeer);
        }
        else
        {
            await w.Cut(h.Puller, h.Other); // its backup is read with no instance of B in reach.
            Assert.Equal((fenced, fenced), await RefusedCompletionTests.HeldOfTheLastAnswer(w, h.Puller, h.Responder));
            Assert.False((await RefusedCompletionTests.HeldOfTheLastAnswer(w, h.Puller, h.Responder, AlertKind.PeerNotRegistered)).Alert);
        }

        if (!takesPart)
        {
            var next = await hosts.HostOf(h.Puller).PullEverything(new JudgingInPartsModelTests.Channel(responder, siteA, h.Responder));
            Assert.Equal((ExchangeResult.Unreachable, 0), (next.Result, next.Delivered.Count));
        }
    }

    // I-9: "the pull in which that was found ends there and answers so (I-10)", and any other finds the peer out of reach: here the one that shows it, and the next.
    [RuleFact("I-9", "I-10")]
    public async Task I9_the_one_pull_that_finds_the_instance_gone_back_answers_so()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        var h = await History(w, Stands.GoneBackMeanwhile);
        var channel = new JudgingInPartsModelTests.Channel(hosts.HostOf(h.Other), (await w.Replication(w.A)).Site, h.Other);

        Assert.Equal(ExchangeResult.GoneBack, (await hosts.HostOf(w.A).PullEverything(channel)).Result);
        Assert.Equal(ExchangeResult.Unreachable, (await hosts.HostOf(w.A).PullEverything(channel)).Result);
    }

    /// <summary>The last step of a whole pull whose handshake was completed.</summary>
    public enum Last
    {
        /// <summary>A batch of changes; no chunk set is wanted.</summary>
        Batch,

        /// <summary>The handshake, which selects nothing; no chunk set is wanted.</summary>
        Handshake,

        /// <summary>A request for changes that the peer refuses.</summary>
        RefusedRequest,

        /// <summary>A request for changes that gets no answer.</summary>
        UnansweredRequest,

        /// <summary>A chunk set.</summary>
        Chunks,
    }

    // I-9: "Where the instance has stopped by the time a pull ends whose handshake was completed, the pull answers by that." Another exchange may come after the last step of such a pull has
    // committed and before the pull ends, whichever step was the last. The pull is made twice, each time in a world of its own: alone, which counts its turns, and with the other exchange at the
    // last of them. What the pull had brought is committed by then, stays, and is in its report. Shown gone back, the instance finds the peer out of reach; stopped at pruned history, it has
    // completed the pull, but for a refusal.
    [RuleTheory("I-9", "I-10")]
    [InlineData(Last.Batch, Stands.GoneBackMeanwhile)]
    [InlineData(Last.Batch, Stands.StoppedMeanwhile)]
    [InlineData(Last.Handshake, Stands.GoneBackMeanwhile)]
    [InlineData(Last.Handshake, Stands.StoppedMeanwhile)]
    [InlineData(Last.RefusedRequest, Stands.GoneBackMeanwhile)]
    [InlineData(Last.RefusedRequest, Stands.StoppedMeanwhile)]
    [InlineData(Last.UnansweredRequest, Stands.GoneBackMeanwhile)]
    [InlineData(Last.UnansweredRequest, Stands.StoppedMeanwhile)]
    [InlineData(Last.Chunks, Stands.GoneBackMeanwhile)]
    [InlineData(Last.Chunks, Stands.StoppedMeanwhile)]
    public async Task I9_another_exchange_may_come_between_the_last_step_of_a_whole_pull_and_its_end(Last last, Stands stands)
    {
        var refused = last == Last.RefusedRequest;
        var alone = await Pulled(null);
        Assert.Equal(refused ? ExchangeResult.RefusedDeregistered : last == Last.UnansweredRequest ? ExchangeResult.Unreachable : ExchangeResult.Completed, alone.Report.Result);

        var beside = await Pulled(alone.Turns);

        Assert.Equal(
            stands == Stands.GoneBackMeanwhile ? ExchangeResult.Unreachable : refused ? ExchangeResult.RefusedDeregistered : ExchangeResult.Completed,
            beside.Report.Result);
        Assert.Equal(last is Last.Batch or Last.Chunks, beside.Brought);
        Assert.Equal((alone.Brought, alone.Report.Delivered.Count, alone.Report.ChunkSetsObtained.Count), (beside.Brought, beside.Report.Delivered.Count, beside.Report.ChunkSetsObtained.Count));
        Assert.Equal(last == Last.Chunks ? 1 : 0, beside.Report.ChunkSetsObtained.Count);

        // The pull, with the other exchange before the given turn of it, or with none; the turns it took; and whether it brought the project, which A then holds.
        async Task<(DeliveryReport Report, int Turns, bool Brought)> Pulled(int? before)
        {
            var hosts = new JudgingInPartsModelTests.WatchedHosts();
            await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
            var h = await History(w, stands, wantsChunks: last == Last.Chunks);
            var siteA = (await w.Replication(h.Puller)).Site;
            var responder = hosts.HostOf(h.Responder);
            if (last == Last.Handshake)
            {
                (await w.Pull(h.Puller, h.Responder)).AssertExchange(ExchangeResult.Completed);
            }

            var stored = await StoppedRestoreTests.Stored(w, h.Puller);
            await w.Elapse(TimeSpan.FromMinutes(10));
            var channel = new Scripted(h.Responder, async request =>
            {
                if (last is Last.RefusedRequest or Last.UnansweredRequest && Encoding.UTF8.GetString(request.Content.Span).Contains("\"Through\"", StringComparison.Ordinal))
                {
                    if (last == Last.UnansweredRequest)
                    {
                        return null;
                    }

                    await w.ActAssertCommitted(new ConfigurePeer(h.Responder, w.Admin, w.A, PeerAction.Deregister));
                    stored = await StoppedRestoreTests.Stored(w, h.Puller);
                    await w.Elapse(TimeSpan.FromMinutes(10));
                }

                return await responder.Respond(siteA, request);
            });
            var watch = hosts.Of(h.Puller);
            watch.Transactions = 0;
            if (before is { } turn)
            {
                watch.At(turn, () =>
                {
                    watch.StopsNowhere();
                    Assert.Equal(TimeSpan.FromMinutes(10), StoppedRestoreTests.Stored(w, h.Puller).GetAwaiter().GetResult() - stored); // K-2: what a refusal or the handshake records is committed before this turn.
                    w.Handshake(h.Puller, h.Other).GetAwaiter().GetResult().AssertExchange(stands == Stands.GoneBackMeanwhile ? ExchangeResult.GoneBack : ExchangeResult.Completed);
                });
            }

            var report = await hosts.HostOf(h.Puller).PullEverything(channel);

            var turns = watch.Transactions;
            var after = await w.Replication(h.Puller);
            AssertSetup(
                before is null
                    ? after.Mode != SiteMode.GoneBack && after.RestoreStep != RestoreStep.PrunedHistory
                    : stands == Stands.GoneBackMeanwhile ? after.Mode == SiteMode.GoneBack : after.RestoreStep == RestoreStep.PrunedHistory,
                "the puller to stand as asked");
            var brought = report.Delivered.Any(d => d.Change == h.Served);
            Assert.Equal(brought || last == Last.Handshake, await w.StoredChange(h.Puller, h.Served) is not null);
            return (report, turns, brought);
        }
    }

    // I-9 (decision 149): "A pull whose handshake is refused, by the peer or by the instance itself for the rule version (P-9), ends with that refusal, which is its answer: what stops the
    // instance afterwards comes after the pull." The transaction that records the refusal is the one turn of the pull. An instance that another exchange has shown to have gone back while the
    // handshake was under way "records nothing of it (I-10) and finds the peer out of reach". The other exchange comes first at that turn, or not before the pull has ended.
    [RuleTheory("I-9", "I-10", "P-9", "K-4")]
    [InlineData(ExchangeResult.RefusedDeregistered, false)]
    [InlineData(ExchangeResult.RefusedDeregistered, true)]
    [InlineData(ExchangeResult.NotRegistered, false)]
    [InlineData(ExchangeResult.NotRegistered, true)]
    [InlineData(ExchangeResult.RefusedRuleVersion, false)]
    [InlineData(ExchangeResult.RefusedRuleVersion, true)]
    public async Task I9_a_whole_pull_whose_handshake_is_refused_ends_with_the_refusal_unless_its_instance_had_gone_back_before(ExchangeResult refusal, bool before)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        var h = await History(w, Stands.GoneBackMeanwhile);
        var responder = hosts.HostOf(h.Responder);
        var caller = refusal == ExchangeResult.NotRegistered ? new SiteId(Guid.NewGuid()) : (await w.Replication(w.A)).Site;
        if (refusal == ExchangeResult.RefusedDeregistered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(h.Responder, w.Admin, w.A, PeerAction.Deregister));
        }

        var asks = 0;
        var channel = new Scripted(h.Responder, async request =>
        {
            asks++;
            var answer = await responder.Respond(caller, request);
            if (refusal == ExchangeResult.RefusedRuleVersion)
            {
                await w.SetBuild(w.A, Builds.Rules(2, 2)); // the peer has answered, and A takes no answer of so low a rule version.
            }

            return answer;
        });
        var stored = await StoppedRestoreTests.Stored(w, w.A);
        await w.Elapse(TimeSpan.FromMinutes(10));
        var watch = hosts.Of(w.A);
        var build = refusal == ExchangeResult.RefusedRuleVersion ? 1 : 0; // the transaction of the change of build comes before the handshake's.
        watch.At(build + (before ? 1 : 2), () =>
        {
            watch.StopsNowhere();
            hosts.HostOf(w.A).OpenPull(new JudgingInPartsModelTests.Channel(hosts.HostOf(h.Other), w.Replication(w.A).GetAwaiter().GetResult().Site, h.Other)).GetAwaiter().GetResult();
            Assert.Equal(SiteMode.GoneBack, w.Replication(w.A).GetAwaiter().GetResult().Mode);
        });

        var pull = await hosts.HostOf(w.A).PullEverything(channel);

        var turns = watch.Transactions;
        watch.StopsNowhere();
        Assert.Equal((1, before ? ExchangeResult.Unreachable : refusal), (asks, pull.Result));
        Assert.Empty(pull.Delivered);
        Assert.Equal(before, (await w.Replication(w.A)).Mode == SiteMode.GoneBack);
        if (!before)
        {
            Assert.Equal(build + 1, turns);
            Assert.Equal(TimeSpan.FromMinutes(10), await StoppedRestoreTests.Stored(w, w.A) - stored);
        }
    }

    // The same as a race of two whole pulls of A, put back to its backup, where no chunk set is wanted: B#2 serves one of them the project, and B#1 shows the other that A has gone back.
    // Which comes first is the schedule's. The first pull answers as completed only where it ended before the other found that, and out of reach otherwise; and there it has brought the project
    // under some schedule, though it had nothing left to ask for.
    [RuleFact("I-9", "I-10")]
    public async Task I9_a_whole_pull_that_has_brought_all_there_is_finds_the_peer_out_of_reach_under_some_schedule_of_a_race()
    {
        var seen = new HashSet<(ExchangeResult Result, bool Brought)>();
        for (var seed = 45UL; seed <= 100 && seen.Count < 3; seed++) // begins shortly before the first seed that shows the last of the three.
        {
            await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
            var h = await History(w, Stands.GoneBackMeanwhile, wantsChunks: false);

            var race = await w.Race(
                "a whole pull and the pull that finds its instance gone back",
                (_, _) => Task.FromResult(new RacePair<DeliveryReport, DeliveryReport>(new Pull(h.Puller, h.Responder, new PullSelection.Everything()), new Pull(h.Puller, h.Other, new PullSelection.Everything()))),
                repetitions: 1,
                seed: seed);

            var run = race.Runs.Single();
            Assert.Equal(ExchangeResult.GoneBack, run.Second.Result);
            var brought = run.First.Delivered.Any(d => d.Change == h.Served);
            Assert.Equal(brought, await w.StoredChange(h.Puller, h.Served) is not null);
            Assert.Equal(SiteMode.GoneBack, (await w.Replication(h.Puller)).Mode);
            seen.Add((run.First.Result, brought));
        }

        Assert.Equal([(ExchangeResult.Completed, true), (ExchangeResult.Unreachable, false), (ExchangeResult.Unreachable, true)], seen.OrderBy(s => s.Result).ThenBy(s => s.Brought));
    }

    // P-9, K-4: the refusals end what the one before had raised, whichever request meets them. An open site holds the alert of a refusal as not registered; a request for chunk sets refused
    // as deregistered takes its place. One refused as not registered ends that of a refusal as deregistered, and lifts no fence.
    [RuleFact("K-4")]
    public async Task K4_a_refusal_of_a_request_for_chunk_sets_takes_the_place_of_the_alert_before_it()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        var (_, generation) = await ChunksOutOfExchangeModelTests.BackupThatLacksChunks(w);
        var siteA = (await w.Replication(w.A)).Site;
        var responder = hosts.HostOf(w.B);
        var unknown = new Scripted(w.B, request => Answered(responder.Respond(new SiteId(Guid.NewGuid()), request)));

        async Task<(bool Deregistered, bool NotRegistered, bool Fence)> Shown()
        {
            var alerts = (await w.Report(w.A)).Alerts.Where(a => a.IsActive).Select(a => a.Kind).ToList();
            return (alerts.Contains(AlertKind.DeregisteredByPeer), alerts.Contains(AlertKind.PeerNotRegistered), (await w.Replication(w.A)).ReadOnly == ReadOnlyReason.DeregisteredByPeer);
        }

        Assert.Equal(ExchangeResult.NotRegistered, (await hosts.HostOf(w.A).PullChunkSets(unknown)).Result);
        Assert.Equal((false, true, false), await Shown());

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        Assert.Equal(ExchangeResult.RefusedDeregistered, (await hosts.HostOf(w.A).PullChunkSets(new Scripted(w.B, request => Answered(responder.Respond(siteA, request))))).Result);
        Assert.Equal((true, false, true), await Shown());

        Assert.Equal(ExchangeResult.NotRegistered, (await hosts.HostOf(w.A).PullChunkSets(unknown)).Result);
        Assert.Equal((false, true, true), await Shown());
        await AssertChunksNotHeld(w, w.A, generation, "no request was served.");

        static async Task<ExchangeMessage?> Answered(Task<ExchangeMessage> answer) => await answer;
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    private sealed class Scripted(SiteRef peer, Func<ExchangeMessage, Task<ExchangeMessage?>> send) : IPeerChannel
    {
        public SiteRef Peer => peer;

        public Task<ExchangeMessage?> Send(ExchangeMessage request) => send(request);
    }

    /// <param name="Puller">An instance of A that wants the chunks of <paramref name="Generation"/> and lacks <paramref name="Served"/>.</param>
    /// <param name="Responder">The instance of B that the pull is made of, which holds both.</param>
    /// <param name="Other">The other instance of B, which stops the puller at a handshake.</param>
    private sealed record Peers(SiteRef Puller, SiteRef Responder, SiteRef Other, ChangeRef Served, EntityRef Generation);

    /// <summary>
    /// B#2 is restored beside B#1. A running A asks B#2: it was put back to its backup, and B#1 alone received what it wrote after that. A restore of A asks B#1, whose own restore it has not
    /// heard of: B#2 alone received what A wrote after the backup, and has pruned it.
    /// </summary>
    /// <param name="wantsChunks">False where A has fetched the chunks before its backup, and wants none.</param>
    private static async Task<Peers> History(SpecWorld w, Stands stands, bool wantsChunks = true)
    {
        var (backup, generation) = await ChunksOutOfExchangeModelTests.BackupThatLacksChunks(w);
        if (!wantsChunks)
        {
            AssertSetup((await w.Pull(w.A, w.B)).ChunkSetsObtained.Contains(generation), "A to fetch the chunks");
            backup = await w.TakeBackup(w.A);
        }

        await w.Cut(w.A, w.B);
        var newer = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        var restores = stands is Stands.Replaying or Stands.StoppedMeanwhile;
        var (responder, other) = restores ? (w.B, newer) : (newer, w.B);
        await w.Heal(w.A, other);
        var missed = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "missed", "Missed"))).Last();
        (await w.Pull(other, w.A)).AssertExchange(ExchangeResult.Completed);
        var served = (await w.ActAssertCommitted(new CreateProject(responder, w.Admin, "served", "Served"))).Last();
        if (!restores)
        {
            if (stands == Stands.GoneBackMeanwhile)
            {
                await w.PutBack(backup);
            }

            await w.Heal(w.A, responder);
            return new Peers(w.A, responder, other, served, generation);
        }

        await w.ActAssertCommitted(new ConfigurePeer(other, w.Admin, w.A, PeerAction.Deregister));
        await w.Elapse(TimeSpan.FromDays(91));
        AssertSetup((await w.RunJob(other, SiteJob.ChangeLogPruning)).ChangesPruned.Contains(missed), "B#2 to prune what A wrote");
        await w.ActAssertCommitted(new ConfigurePeer(other, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = 3 }); // K-4: the two changes of B#2's adoption and the deregistration.
        await w.Cut(w.A, other);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Replaying && restored.Incarnation is not null, $"the restore to have adopted and wait ({restored.Step})");
        await w.Heal(restored.Instance, responder);
        await w.Heal(restored.Instance, other);
        return new Peers(restored.Instance, responder, other, served, generation);
    }
}
