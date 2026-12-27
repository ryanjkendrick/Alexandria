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
    private static async Task<Peers> History(SpecWorld w, Stands stands)
    {
        var (backup, generation) = await ChunksOutOfExchangeModelTests.BackupThatLacksChunks(w);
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
        await w.ActAssertCommitted(new ConfigurePeer(other, w.Admin, w.A, PeerAction.Register));
        await w.Cut(w.A, other);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Replaying && restored.Incarnation is not null, $"the restore to have adopted and wait ({restored.Step})");
        await w.Heal(restored.Instance, responder);
        await w.Heal(restored.Instance, other);
        return new Peers(restored.Instance, responder, other, served, generation);
    }
}
