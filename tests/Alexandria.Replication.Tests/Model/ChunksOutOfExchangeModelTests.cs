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

// I-9, I-10, G-8: the request for chunk sets is the last step of an exchange, and an instance that takes part in none makes no such request and takes nothing of an answer. A's backup
// lacks the chunks of a current source, which A has derived with another hash, so that it asks its peer for them. These tests run on the model alone.
public sealed class ChunksOutOfExchangeModelTests
{
    // The whole exchange, by the puller's own loop: the handshake stops the restore, nothing is there to pull, and the restore still lacks the chunks. X-4: "The exchange answers as that
    // transaction did, whether or not a part was left out": it is completed, though the chunks were not asked for (decision 146 (6), which added that assertion).
    [RuleFact("I-9", "I-7", "G-8")]
    public async Task I9_a_restore_that_the_handshake_stops_at_pruned_history_asks_for_no_chunks_in_that_pull()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var (backup, generation) = await BackupThatLacksChunks(w);
        await PruneWhatTheBackupLacks(w);
        var a2 = await RestoredInReach(w, backup);
        var requests = 0;

        var pull = await hosts.HostOf(a2).PullEverything(await ChannelToB(w, hosts, a2, () =>
        {
            requests++;
            return Task.CompletedTask;
        }));

        AssertSetup((await w.Replication(a2)).RestoreStep == RestoreStep.PrunedHistory && pull.Delivered.Count == 0, "the handshake to stop the restore, with nothing to pull");
        Assert.Equal((1, ExchangeResult.Completed), (requests, pull.Result));
        Assert.Empty(pull.ChunkSetsObtained);
        await AssertChunksNotHeld(w, a2, generation, "I-9: it takes part in no exchange.");
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Unreachable);
    }

    // I-10 (decision 146 (6)): the puller goes back while its request for chunk sets is under way: B#1 shows it what B#2, which answers this pull, never received. The caller is told that the
    // peer is out of reach, though the handshake was completed. The control completes, and has the chunks.
    [RuleTheory("I-10", "G-8")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I10_a_pull_whose_instance_goes_back_while_its_request_for_chunks_is_under_way_finds_the_peer_out_of_reach(bool goesBack)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var (backup, generation) = await BackupThatLacksChunks(w);
        await w.Cut(w.A, w.B);
        var b2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await w.Heal(w.A, w.B);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
        await w.Pull(w.B, w.A);
        await w.PutBack(backup);
        await w.Heal(w.A, b2);
        var first = new JudgingInPartsModelTests.Channel(hosts.HostOf(b2), (await w.Replication(w.A)).Site, b2);
        foreach (var extent in (await hosts.HostOf(w.A).OpenPull(first)).Streams)
        {
            AssertSetup((await hosts.HostOf(w.A).PullChanges(first, new StreamFetch(extent.Stream, extent.Through))).Result == ExchangeResult.Completed, "B#2 to serve what A lacks");
        }

        await AssertChunksNotHeld(w, w.A, generation, "Setup: A lacks the chunks.");
        var requests = 0;

        var pull = await hosts.HostOf(w.A).PullEverything(new JudgingInPartsModelTests.Channel(hosts.HostOf(b2), (await w.Replication(w.A)).Site, b2)
        {
            Meanwhile = async () =>
            {
                requests++;
                if (requests == 2 && goesBack)
                {
                    (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.GoneBack);
                }
            },
        });

        AssertSetup(requests == 2 && pull.Delivered.Count == 0, $"a handshake and the request for chunks ({requests} requests)");
        Assert.Equal(goesBack ? ExchangeResult.Unreachable : ExchangeResult.Completed, pull.Result);
        Assert.Equal(goesBack ? [] : [generation], pull.ChunkSetsObtained);
    }

    // The step alone: the instance stops before it asks, or between its request and the answer. The peer serves the recorded chunks, or others, which would be noted as not supplied
    // and raise the alert of G-8. The control is a restore in its replay, which takes part. The step's own result is out of reach where the instance has stopped, though the whole pull may
    // answer otherwise (decision 147 (3), which added that assertion).
    [RuleTheory("I-9", "I-10", "G-8")]
    [InlineData("pruned history", false, true)]
    [InlineData("pruned history", false, false)]
    [InlineData("pruned history", true, true)]
    [InlineData("pruned history", true, false)]
    [InlineData("gone back", false, true)]
    [InlineData("gone back", false, false)]
    [InlineData("gone back", true, true)]
    [InlineData("gone back", true, false)]
    [InlineData("takes part", true, true)]
    [InlineData("takes part", true, false)]
    public async Task I10_an_instance_that_has_stopped_asks_for_no_chunks_and_records_nothing_of_an_answer_under_way(string how, bool underWay, bool servesTheRecordedText)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var (backup, generation) = await BackupThatLacksChunks(w);
        if (how == "pruned history")
        {
            await PruneWhatTheBackupLacks(w);
        }

        SiteRef a;
        if (how == "gone back")
        {
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
            await w.Pull(w.B, w.A);
            await w.PutBack(backup);
            a = w.A;
        }
        else
        {
            a = await RestoredInReach(w, backup);
        }

        if (!servesTheRecordedText)
        {
            await w.Act(new ForgeServedChunks(w.B, generation, Forging.ChunksOf("another text")));
        }

        if (!underWay)
        {
            await w.Handshake(a, w.B);
        }

        var asked = false;
        var before = await w.Replication(a);
        var outcome = await hosts.HostOf(a).PullChunkSets(await ChannelToB(w, hosts, a, async () =>
        {
            asked = true;
            await w.Handshake(a, w.B);
            before = await w.Replication(a);
        }));

        var after = await w.Replication(a);
        AssertSetup(how switch
        {
            "gone back" => after.Mode == SiteMode.GoneBack,
            "pruned history" => after.RestoreStep == RestoreStep.PrunedHistory,
            _ => after.Mode == SiteMode.Maintenance && after.RestoreStep != RestoreStep.PrunedHistory,
        }, "the handshake to leave the instance as asked");
        Assert.Equal(underWay, asked);
        Assert.Empty(outcome.FromBuffer);
        var takesPart = how == "takes part";
        Assert.Equal(takesPart ? ExchangeResult.Completed : ExchangeResult.Unreachable, outcome.Result);
        Assert.Equal(takesPart && servesTheRecordedText ? [generation] : [], outcome.Obtained);
        if (takesPart && servesTheRecordedText)
        {
            await Forging.AssertHolds(w, a, generation, Forging.ChunksOf("recorded"));
        }
        else
        {
            await AssertChunksNotHeld(w, a, generation, "nothing of the answer is stored.");
        }

        Assert.Equal(takesPart && !servesTheRecordedText, (await w.Report(a)).Alerts.Any(x => x.Kind == AlertKind.NoChunksWithRecordedHash && x.IsActive));
        if (!takesPart)
        {
            Assert.Equal(before, after);
        }
    }

    // K-2: the counter is stored with every transaction that the site commits, and an answer of which nothing is recorded commits none. Ten minutes pass after the stop, before the answer.
    [RuleTheory("K-2", "I-9", "I-10")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K2_an_answer_that_comes_to_an_instance_that_has_stopped_stores_no_running_time(bool stops)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var (backup, _) = await BackupThatLacksChunks(w);
        if (stops)
        {
            await PruneWhatTheBackupLacks(w);
        }

        var a2 = await RestoredInReach(w, backup);
        var stored = TimeSpan.Zero;

        await hosts.HostOf(a2).PullChunkSets(await ChannelToB(w, hosts, a2, async () =>
        {
            await w.Handshake(a2, w.B);
            stored = await StoppedRestoreTests.Stored(w, a2);
            await w.Elapse(TimeSpan.FromMinutes(10));
        }));

        AssertSetup((await w.Replication(a2)).RestoreStep == RestoreStep.PrunedHistory == stops, "the handshake to stop the restore, or not");
        Assert.Equal(stops ? TimeSpan.Zero : TimeSpan.FromMinutes(10), await StoppedRestoreTests.Stored(w, a2) - stored);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    private static async Task<SpecWorld> World(JudgingInPartsModelTests.WatchedHosts hosts) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));

    private static async Task<JudgingInPartsModelTests.Channel> ChannelToB(SpecWorld w, JudgingInPartsModelTests.WatchedHosts hosts, SiteRef caller, Func<Task> meanwhile) =>
        new(hosts.HostOf(w.B), (await w.Replication(caller)).Site, w.B) { Meanwhile = meanwhile };

    /// <summary>
    /// B publishes the chunks of a page it wrote. A collects them once a newer revision has replaced the text, and derives others when that revision is expunged: it holds none, and
    /// will ask B, which holds the recorded ones. The backup is taken before A asks.
    /// </summary>
    internal static async Task<(BackupRef Backup, EntityRef Generation)> BackupThatLacksChunks(SpecWorld w)
    {
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.B, "origin");
        var generation = (await Forging.PublishAssertCommitted(w, w.B, revision, page, d.Configuration, Forging.ChunksOf("recorded"))).Value.Generation;
        var newer = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, revision, "newer text"))).Value;
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(newer), "removed"));
        await w.Settle();
        var derived = await Forging.PublishAssertCommitted(w, w.A, revision, page, d.Configuration, Forging.ChunksOf("derived"));
        AssertSetup(derived.Value.Generation == generation && !derived.Value.ChunksStored && derived.Changes.Count == 0, "A to derive another text for the generation");
        await AssertChunksNotHeld(w, w.A, generation, "Setup: A lacks the chunks.");
        return (await w.TakeBackup(w.A), generation);
    }

    /// <summary>A writes a project after its backup, and B receives it and prunes it. The handshakes ask for no chunks.</summary>
    private static async Task PruneWhatTheBackupLacks(SpecWorld w)
    {
        var needed = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "needed", "Needed"))).Last();
        await w.Pull(w.B, w.A);
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Handshake(w.A, w.B);
        await w.Handshake(w.B, w.A);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Contains(needed), "B to prune the project");
    }

    /// <summary>A restored with rejoin while B is out of reach, and then in reach of it.</summary>
    private static async Task<SiteRef> RestoredInReach(SpecWorld w, BackupRef backup)
    {
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Replaying && restored.Incarnation is not null, $"the restore to have adopted and wait ({restored.Step})");
        await w.Heal(restored.Instance, w.B);
        return restored.Instance;
    }
}
