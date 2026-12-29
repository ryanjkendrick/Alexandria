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

// I-9, I-10, X-4, T-6 (decision 146 (6)): what an instance still does of an exchange that was under way when it stopped, at pruned history or gone back. In the histories of a restore B holds
// a project of A that A's backup lacks, and prunes it, which stops the restored A#2 at the next handshake that B answers. These tests run on the model alone.
public sealed class StoppedMidExchangeModelTests
{
    // I-9: "Of an exchange that was under way when it stopped, such a restore or seed load applies and records nothing more, but for a refusal (K-2)." The answer to A#2's handshake is on
    // its way when another handshake stops it. The control is not stopped. Decision 147 (4) changed the row of an
    // answer that A#2 would itself have refused for the rule version (P-9): "but for a refusal" is of one that the peer gives, and this answer is dropped as any other is.
    [RuleTheory("I-9", "K-2", "K-4", "P-9")]
    [InlineData("answered", true)]
    [InlineData("deregistered", true)]
    [InlineData("rule version", true)]
    [InlineData("rule version, refused by the site", true)]
    [InlineData("answered", false)]
    [InlineData("deregistered", false)]
    [InlineData("rule version", false)]
    [InlineData("rule version, refused by the site", false)]
    public async Task I9_of_an_answer_to_the_handshake_of_a_restore_that_has_stopped_meanwhile_only_a_refusal_is_recorded(string answer, bool stops)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var a2 = await RestoredInReach(w, await BackupThatLacksAProject(w));
        if (answer == "deregistered")
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        }
        else if (answer == "rule version")
        {
            await w.SetBuild(w.B, Builds.Rules(2, 2));
        }

        var stored = TimeSpan.Zero;
        var before = await w.Replication(a2);
        var channel = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), before.Site, w.B)
        {
            Meanwhile = async () =>
            {
                if (answer == "deregistered")
                {
                    await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
                }
                else if (answer == "rule version")
                {
                    await w.SetBuild(w.B, SiteBuild.Current);
                }

                if (stops)
                {
                    await Stop(w, a2, answer == "deregistered" ? 3 : null); // K-4: A acknowledged the three changes of B's adoption before the first registration again, and none since.
                }

                if (answer == "rule version, refused by the site")
                {
                    await w.SetBuild(a2, Builds.Rules(2, 2));
                }

                await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "after", "Written after the answer"));
                stored = await StoppedRestoreTests.Stored(w, a2);
                await w.Elapse(TimeSpan.FromMinutes(10));
                before = await w.Replication(a2);
            },
        };

        var handshake = await hosts.HostOf(a2).OpenPull(channel);

        var recorded = !stops || answer is "deregistered" or "rule version";
        Assert.Equal(
            answer switch
            {
                _ when !recorded => ExchangeResult.Unreachable,
                "deregistered" => ExchangeResult.RefusedDeregistered,
                "answered" => ExchangeResult.Completed,
                _ => ExchangeResult.RefusedRuleVersion,
            },
            handshake.Result);
        Assert.Equal(recorded ? TimeSpan.FromMinutes(10) : TimeSpan.Zero, await StoppedRestoreTests.Stored(w, a2) - stored);
        if (!recorded)
        {
            Assert.Equal(before, await w.Replication(a2));
        }

        var refused = answer == "deregistered";
        Assert.Equal((refused, refused), await RefusedCompletionTests.HeldOfTheLastAnswer(w, a2, w.B));
    }

    // The same of a batch. The project that B serves is not applied, whether the restore stops before the batch comes or just before the transaction that would apply it.
    [RuleTheory("I-9", "K-2", "D-5")]
    [InlineData("before the batch comes")]
    [InlineData("before it is applied")]
    [InlineData("no")]
    public async Task I9_a_batch_that_comes_to_a_restore_that_has_stopped_meanwhile_is_not_applied(string when)
    {
        var stops = when != "no";
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var backup = await BackupThatLacksAProject(w);
        var served = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "served", "Served"))).Last();
        var a2 = await RestoredInReach(w, backup);
        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        var stored = TimeSpan.Zero;
        async Task Beside()
        {
            if (stops)
            {
                await Stop(w, a2);
            }

            stored = await StoppedRestoreTests.Stored(w, a2);
            await w.Elapse(TimeSpan.FromMinutes(10));
        }

        var watch = hosts.Of(a2);
        var channel = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), (await w.Replication(a2)).Site, w.B)
        {
            Meanwhile = async () =>
            {
                if (when == "before it is applied")
                {
                    watch.At(1, () => Beside().GetAwaiter().GetResult());
                }
                else
                {
                    await Beside();
                }
            },
        };

        var batch = await hosts.HostOf(a2).PullChanges(channel, new StreamFetch(served.Coordinates.Stream, served.Coordinates.Sequence));
        watch.StopsNowhere();

        Assert.Equal((stops ? ExchangeResult.Unreachable : ExchangeResult.Completed, !stops), (batch.Result, batch.Delivered.Any(d => d.Change == served)));
        Assert.Equal(!stops, (await w.Registers(a2)).Projects.Values.Any(p => p.Origin == served.Coordinates));
        Assert.Equal(stops ? TimeSpan.Zero : TimeSpan.FromMinutes(10), await StoppedRestoreTests.Stored(w, a2) - stored);
    }

    // X-4: "Where the handshake itself stops a restore at pruned history (I-7), its transaction is finished as any is, the first part of the judging included, and the parts after it do not
    // run: what they would have judged stays in the buffer. The exchange answers as that transaction did, whether or not a part was left out." A creation and three purges
    // wait in the backup for the skew of B's clock, and pass by the time of the restore: the creation is of the first part, and each purge a part of its own. The handshake stops the restore;
    // or another handshake does, after the first purge. Nothing of the parts left out is recorded, the counter included. A restore stopped so refuses the override (T-6) as in maintenance.
    [RuleTheory("X-4", "I-9", "I-7", "K-2", "T-6")]
    [InlineData("by the handshake", 0)]
    [InlineData("between the parts", 1)]
    [InlineData("no", 3)]
    public async Task X4_the_parts_of_a_judging_after_the_one_in_which_the_restore_stops_do_not_run(string stops, int applied)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var pages = new List<EntityRef>();
        for (var i = 0; i < 3; i++)
        {
            pages.Add((await w.CreateProjectWithPageAssertCommitted(w.B, $"p{i}")).Page);
        }

        await w.Settle();
        await w.Skew(w.B, TimeSpan.FromHours(1));
        var creation = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "Ahead"))).Last();
        var purges = new List<ChangeRef>();
        foreach (var page in pages)
        {
            purges.Add((await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "removed at once"))).Changes[0]);
        }

        await w.PullThrough(w.A, w.B, purges[^1]);
        await w.Skew(w.B, TimeSpan.Zero);
        var a2 = await RestoredInReach(w, await BackupThatLacksAProject(w));
        foreach (var purge in purges)
        {
            (await w.Replication(a2)).AssertBufferHolds(purge, BufferReason.ClockSkew);
        }

        // K-4: what waits for skew at A is not acknowledged: the project, and the purge and the audit event of each of the three expunges.
        if (stops == "by the handshake")
        {
            await Prune(w, 7);
        }

        var stored = TimeSpan.Zero;
        var watch = hosts.Of(a2);
        if (stops == "between the parts")
        {
            watch.At(4, () => Beside().GetAwaiter().GetResult());
        }

        var pull = await hosts.HostOf(a2).OpenPull(new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), (await w.Replication(a2)).Site, w.B));
        watch.StopsNowhere();

        async Task Beside()
        {
            await Stop(w, a2, 7);
            stored = await StoppedRestoreTests.Stored(w, a2);
            await w.Elapse(TimeSpan.FromMinutes(10));
        }

        Assert.Equal(ExchangeResult.Completed, pull.Result);
        var state = await w.Replication(a2);
        Assert.Equal(stops != "no", state.RestoreStep == RestoreStep.PrunedHistory);
        Assert.Equal(DispositionKind.Applied, (await w.Disposition(a2, creation))?.Kind);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(i < applied, (await w.Disposition(a2, purges[i]))?.Kind == DispositionKind.Applied);
            Assert.Equal(i >= applied, state.Buffer.Any(b => b.Change == purges[i]));
        }

        if (stops == "between the parts")
        {
            Assert.Equal(stored, await StoppedRestoreTests.Stored(w, a2));
        }

        if (stops != "no")
        {
            (await w.Act(new AcceptSkew(a2, w.Admin, w.B))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.Maintenance);
            Assert.Equal(state, await w.Replication(a2));
        }
    }

    // T-6: "A restore or a seed load that the pruned-history check has stopped is not replaying (I-7, I-9), and refuses the override as in maintenance", with a change that still waits for
    // skew. While it replays it takes it.
    [RuleTheory("T-6", "I-9")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T6_the_override_is_refused_at_a_restore_that_has_stopped_at_pruned_history(bool stops)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var a2 = await RestoredInReach(w, await BackupThatLacksAProject(w));
        await w.Skew(w.B, TimeSpan.FromHours(1));
        var ahead = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "An hour ahead"))).Last();
        await w.PullThrough(a2, w.B, ahead);
        (await w.Replication(a2)).AssertBufferHolds(ahead, BufferReason.ClockSkew);
        if (stops)
        {
            await Stop(w, a2);
        }

        var before = await w.Replication(a2);

        var taken = await w.Act(new AcceptSkew(a2, w.Admin, w.B));

        if (stops)
        {
            taken.AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.Maintenance);
            Assert.Equal(before, await w.Replication(a2));
        }
        else
        {
            taken.AssertCommitted();
            Assert.Equal(DispositionKind.Applied, (await w.Disposition(a2, ahead))?.Kind);
        }
    }

    // I-10: an instance that has gone back "applies and records nothing of one that was under way when it stopped", and its caller finds the peer out of reach, also where the answer says again
    // that it has gone back: here that A holds another change than B where B asks from. B learns it from the handshake of another pull before the answer comes, or just before the
    // transaction that would record it. The control finds it in this answer.
    [RuleTheory("I-10", "K-2")]
    [InlineData("before the answer")]
    [InlineData("before it is recorded")]
    [InlineData("not")]
    public async Task I10_told_again_that_the_peer_holds_another_change_an_instance_that_has_gone_back_finds_it_out_of_reach(string shown)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "lost", "Lost"));
        await w.Settle();
        await w.PutBack(backup);
        var other = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "other", "Another in its place"))).Last();
        AssertSetup((await w.Replication(w.A)).CursorOf(other.Coordinates.Stream)?.Received >= other.Coordinates.Sequence, "A to hold as many changes of B as B does");
        var stored = await StoppedRestoreTests.Stored(w, w.B);
        var watch = hosts.Of(w.B);
        async Task Shown()
        {
            (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.GoneBack);
            stored = await StoppedRestoreTests.Stored(w, w.B);
            await w.Elapse(TimeSpan.FromMinutes(10));
        }

        var channel = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.A), (await w.Replication(w.B)).Site, w.A)
        {
            Meanwhile = async () =>
            {
                if (shown == "before the answer")
                {
                    await Shown();
                }
                else if (shown == "before it is recorded")
                {
                    watch.At(1, () => Shown().GetAwaiter().GetResult());
                }
            },
        };

        var batch = await hosts.HostOf(w.B).PullChanges(channel, new StreamFetch(other.Coordinates.Stream, new Sequence(other.Coordinates.Sequence.Value + 1)));
        watch.StopsNowhere();

        Assert.Equal(shown == "not" ? ExchangeResult.GoneBack : ExchangeResult.Unreachable, batch.Result);
        Assert.Equal(SiteMode.GoneBack, (await w.Replication(w.B)).Mode);
        if (shown != "not")
        {
            Assert.Equal(stored, await StoppedRestoreTests.Stored(w, w.B));
        }
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    private static async Task<SpecWorld> World(JudgingInPartsModelTests.WatchedHosts hosts) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));

    /// <summary>A is backed up, and writes a project that B receives and may prune by the time this returns.</summary>
    private static async Task<BackupRef> BackupThatLacksAProject(SpecWorld w)
    {
        await w.Handshake(w.A, w.B);
        if ((await w.Replication(w.A)).Buffer.Count == 0)
        {
            await w.Settle();
        }

        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "needed", "Needed"));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Pull(w.A, w.B);
        await w.Pull(w.B, w.A);
        return backup;
    }

    /// <summary>B prunes by age alone, whatever A#2 has reported: a peer deregistered holds no retention (K-4). It registers A again, acknowledging how many of those changes A never did.</summary>
    private static async Task Prune(SpecWorld w, long? unacknowledged = null)
    {
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count != 0, "B to prune the project");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = unacknowledged });
    }

    /// <summary>B prunes what A#2 needs, and a handshake with B stops A#2.</summary>
    private static async Task Stop(SpecWorld w, SiteRef restored, long? unacknowledged = null)
    {
        await Prune(w, unacknowledged);
        await w.Handshake(restored, w.B);
        AssertSetup((await w.Replication(restored)).RestoreStep == RestoreStep.PrunedHistory, "the handshake to stop the restore");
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
