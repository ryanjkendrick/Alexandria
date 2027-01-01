using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// What a completion and an enabling store and ask where the restore stops (K-2, I-7, I-10). They run on the model alone, whichever implementation the run selects.
public sealed class StoppedRestoreModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // K-2: "The counter is stored with every transaction the site commits, the site-local ones included". A completion of a restore that has adopted stores it whatever it answers:
    // the one at which the restore stops, gone back or at pruned history, and each that finds the instance retired. So does an enabling refused for one of the first two. One that
    // only answers that the restore has stopped so already records nothing and stores nothing. An hour passes before the step, and before the step again.
    [RuleTheory("K-2", "I-7", "I-8", "I-10")]
    [InlineData("a completion that finds pruned history", RestoreStep.PrunedHistory, false)]
    [InlineData("a completion that finds that it has gone back", RestoreStep.GoneBack, false)]
    [InlineData("a completion that finds it retired", RestoreStep.Replaying, true)]
    [InlineData("a completion that goes on replaying", RestoreStep.Replaying, true)]
    [InlineData("an enabling that finds pruned history", RestoreStep.PrunedHistory, true)]
    [InlineData("an enabling that finds that it has gone back", RestoreStep.GoneBack, false)]
    public async Task K2_the_step_that_records_a_stop_stores_the_counter_and_one_that_only_answers_so_does_not(string what, RestoreStep step, bool storesAgain)
    {
        foreach (var again in new[] { false, true })
        {
            await using var w = await ModelWorld();
            var instance = what switch
            {
                "a completion that finds pruned history" => (await PeerPrunedWhileTheMarkWasPending(w)).Restored,
                "a completion that finds that it has gone back" => await WentBack(w, rejoin: true),
                "a completion that finds it retired" => await Retired(w),
                "a completion that goes on replaying" => await MarkPending(w),
                "an enabling that finds pruned history" => await IsolatedBeforeWhatThePeerPruned(w),
                _ => await WentBack(w, rejoin: false),
            };
            Task<RestoreReport> Take() => what.StartsWith("an enabling", StringComparison.Ordinal) ? w.Act(new EnableReplication(instance)) : w.Act(new CompleteRestore(instance));
            async Task<TimeSpan> Reading(SiteRef of) => (await w.Replication(of)).Clocks.RunningTime.Elapsed;

            await w.Elapse(TimeSpan.FromHours(1));
            Assert.Equal(step, (await Take()).Step);
            var expected = await Reading(instance);
            if (again)
            {
                await w.Elapse(TimeSpan.FromHours(1));
                Assert.Equal(step, (await Take()).Step);
                expected = storesAgain ? await Reading(instance) : expected;
            }

            var copy = await w.Act(new RestoreBackup(await w.TakeBackup(instance)) { StopBeforeReplay = true });
            Assert.Equal(expected, await Reading(copy.Instance));
        }
    }

    // The same where a handshake recorded the stop (I-7): the completion after it only answers so.
    [RuleFact("K-2", "I-7")]
    public async Task K2_a_completion_after_the_handshake_that_stopped_the_restore_stores_nothing()
    {
        await using var w = await ModelWorld();
        var (restored, _) = await PeerPrunedWhileTheMarkWasPending(w);
        await w.Handshake(restored, w.B);
        AssertSetup((await w.Replication(restored)).RestoreStep == RestoreStep.PrunedHistory, "the handshake to stop the restore");
        var stored = (await w.Replication(restored)).Clocks.RunningTime.Elapsed;
        await w.Elapse(TimeSpan.FromHours(1));

        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(restored))).Step);

        var copy = await w.Act(new RestoreBackup(await w.TakeBackup(restored)) { StopBeforeReplay = true });
        Assert.Equal(stored, (await w.Replication(copy.Instance)).Clocks.RunningTime.Elapsed);
    }

    // K-2 (decision 140): "Nor does the completion of a restore that had stopped before it, gone back (I-10) or at pruned history (I-7), whether or not it had adopted, nor an
    // enabling at an instance that had gone back before it", and "An enabling that is refused for anything else, or that cannot reach its peer, records nothing and stores nothing; a
    // refusal as deregistered is recorded as K-4 says". Each is taken twice, an hour before each.
    [RuleTheory("K-2", "I-7", "I-10", "K-4", "I-9")]
    [InlineData("a completion", "stopped at pruned history before its adoption", RestoreStep.PrunedHistory, false)]
    [InlineData("a completion", "stopped as gone back before its adoption", RestoreStep.GoneBack, false)]
    [InlineData("an enabling", "stopped as gone back before its adoption", RestoreStep.GoneBack, false)]
    [InlineData("an enabling", "isolated, its peer out of reach", RestoreStep.OpenIsolated, false)]
    [InlineData("an enabling", "isolated, its site not registered at the peer", RestoreStep.OpenIsolated, false)]
    [InlineData("an enabling", "isolated, its adoption refused", RestoreStep.OpenIsolated, false)]
    [InlineData("an enabling", "isolated, its site deregistered at the peer", RestoreStep.OpenIsolated, true)]
    public async Task K2_a_step_that_records_nothing_stores_nothing(string taken, string of, RestoreStep step, bool stores)
    {
        await using var w = await ModelWorld(registerPeers: of != "isolated, its site not registered at the peer");
        var instance = of switch
        {
            "stopped at pruned history before its adoption" => await StoppedAtItsLoad(w, RestoreStep.PrunedHistory),
            "stopped as gone back before its adoption" => await StoppedAtItsLoad(w, RestoreStep.GoneBack),
            "isolated, its adoption refused" => await IsolatedWhoseAdoptionAfreshIsRefused(w),
            _ => (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)))).Instance,
        };
        if (of == "isolated, its peer out of reach")
        {
            await w.Cut(instance, w.A);
        }
        else if (of == "isolated, its site deregistered at the peer")
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        }

        var before = await w.Replication(instance);
        var expected = before.Clocks.RunningTime.Elapsed;
        for (var times = 0; times < 2; times++)
        {
            await w.Elapse(TimeSpan.FromHours(1));
            var report = taken == "a completion" ? await w.Act(new CompleteRestore(instance)) : await w.Act(new EnableReplication(instance));
            Assert.Equal(step, report.Step);
        }

        var after = await w.Replication(instance);
        if (stores)
        {
            expected = after.Clocks.RunningTime.Elapsed;
        }
        else
        {
            Assert.Equal(before with { Clocks = after.Clocks }, after);
        }

        var copy = await w.Act(new RestoreBackup(await w.TakeBackup(instance)) { StopBeforeReplay = true });
        Assert.Equal(expected, (await w.Replication(copy.Instance)).Clocks.RunningTime.Elapsed);
    }

    // K-4: "a site that receives that refusal fences itself read-only as under I-8 and raises an alert, since anything it wrote from then on would reach nobody". An instance opened
    // isolated is open, and receives it at the call its enabling makes. Registered again, it is answered: an answer of another kind ends the alert, and the exchange of the replay
    // lifts the fence.
    [RuleFact("K-4", "I-6")]
    public async Task K4_an_enabling_refused_as_deregistered_fences_the_isolated_instance_until_it_is_registered_again()
    {
        await using var w = await ModelWorld();
        var isolated = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)))).Instance;
        await w.ActAssertCommitted(new CreateLabel(isolated, w.Admin, "isolated"));
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        var refused = await w.Act(new EnableReplication(isolated));

        Assert.Equal((RestoreStep.OpenIsolated, null), (refused.Step, refused.Refusal));
        Assert.Equal(SiteMode.OpenIsolated, (await w.Replication(isolated)).Mode);
        (await w.Act(new CreateLabel(isolated, w.Admin, "fenced"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);
        (await w.Report(isolated)).AssertAlertActive(AlertKind.DeregisteredByPeer);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var enabled = await w.Act(new EnableReplication(isolated));

        Assert.Null(enabled.Refusal);
        await w.CompleteAssertOpen(isolated, w.A);
        (await w.Report(isolated)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        await w.ActAssertCommitted(new CreateLabel(isolated, w.Admin, "registered again"));
    }

    // K-4: "a later answer of another kind ends the alert and lifts nothing": here one at which the enabling is refused at pruned history.
    [RuleFact("K-4", "I-7")]
    public async Task K4_an_enabling_answered_and_refused_at_pruned_history_ends_the_alert_of_the_refusal_and_keeps_the_fence()
    {
        await using var w = await ModelWorld();
        var isolated = await IsolatedBeforeWhatThePeerPruned(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Act(new EnableReplication(isolated));
        AssertSetup((await w.Report(isolated)).Alerts.Any(a => a.Kind == AlertKind.DeregisteredByPeer && a.IsActive), "the alert of the refusal to stand");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new EnableReplication(isolated))).Step);

        (await w.Report(isolated)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        (await w.Act(new CreateLabel(isolated, w.Admin, "fenced"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);
    }

    // An enabling of an instance that was not opened isolated is refused as invalid, for neither of the two: it records nothing and stores nothing.
    [RuleFact("K-2", "I-6")]
    public async Task K2_an_enabling_refused_as_invalid_stores_nothing()
    {
        await using var w = await ModelWorld();
        var restored = await MarkPending(w);
        var stored = (await w.Replication(restored)).Clocks.RunningTime.Elapsed;
        await w.Elapse(TimeSpan.FromHours(1));

        Assert.Equal(RefusalKind.Invalid, (await w.Act(new EnableReplication(restored) { StopBeforeReplay = true })).Refusal?.Kind);

        var copy = await w.Act(new RestoreBackup(await w.TakeBackup(restored)) { StopBeforeReplay = true });
        Assert.Equal(stored, (await w.Replication(copy.Instance)).Clocks.RunningTime.Elapsed);
    }

    // The same where the peer has deregistered the site: the enabling makes no call, so that it meets no refusal and fences nothing.
    [RuleFact("K-2", "K-4")]
    public async Task K4_an_enabling_refused_as_invalid_records_no_refusal_as_deregistered()
    {
        await using var w = await ModelWorld();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        Assert.Equal(RefusalKind.Invalid, (await w.Act(new EnableReplication(w.B) { StopBeforeReplay = true })).Refusal?.Kind);

        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "not fenced"));
    }

    /// <summary>A site that is not open isolated when an enabling begins.</summary>
    public enum NotIsolated
    {
        /// <summary>An isolated restore before its completion, which opens it isolated.</summary>
        IsToOpenIsolated,

        Replays,

        IsOpen,

        HasStoppedAtPrunedHistory,

        /// <summary>A restore that the answer to its load's call stopped there, before its adoption.</summary>
        HasStoppedThereAtItsLoad,

        /// <summary>A seed that a handshake stopped there.</summary>
        IsASeedThatHasStoppedThere,
    }

    // "Whether the instance is open isolated is asked before the call: an enabling at one that is not is refused there, as invalid or for where its restore has stopped: it asks the peer nothing, so that
    // it meets no refusal, and records and stores nothing." Were the call made first, a completion beside it could open the site isolated, and the enabling would go ahead. Where a restore or a seed's
    // load has stopped at pruned history it "reports that step, with the incarnation where one was adopted and no refusal, as a completion there does".
    [RuleTheory("K-2", "K-4", "I-7")]
    [InlineData(NotIsolated.IsToOpenIsolated, RestoreStep.Adopted)]
    [InlineData(NotIsolated.Replays, RestoreStep.Adopted)]
    [InlineData(NotIsolated.IsOpen, RestoreStep.Open)]
    [InlineData(NotIsolated.HasStoppedAtPrunedHistory, RestoreStep.PrunedHistory)]
    [InlineData(NotIsolated.HasStoppedThereAtItsLoad, RestoreStep.PrunedHistory)]
    [InlineData(NotIsolated.IsASeedThatHasStoppedThere, RestoreStep.PrunedHistory)]
    public async Task K2_an_enabling_at_a_site_that_is_not_open_isolated_is_refused_before_its_call(NotIsolated site, RestoreStep step)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        SiteRef instance;
        switch (site)
        {
            case NotIsolated.IsToOpenIsolated:
                await w.Settle();
                instance = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = false, StopBeforeReplay = true })).Instance;
                break;
            case NotIsolated.Replays:
                instance = await MarkPending(w);
                await w.Heal(instance, w.B);
                break;
            case NotIsolated.IsOpen:
                await w.Settle();
                instance = w.A;
                break;
            case NotIsolated.HasStoppedThereAtItsLoad:
                instance = await StoppedAtItsLoad(w, RestoreStep.PrunedHistory);
                break;
            case NotIsolated.IsASeedThatHasStoppedThere:
                instance = await SeedOfWhatItsExporterHasPrunedSince(w);
                break;
            default:
                instance = (await PeerPrunedWhileTheMarkWasPending(w)).Restored;
                AssertSetup((await w.Act(new CompleteRestore(instance))).Step == RestoreStep.PrunedHistory, "the restore to stop at pruned history");
                break;
        }

        await w.Elapse(TimeSpan.FromMinutes(10));
        var (before, stored) = (await w.Replication(instance), await Spec.P1A_1.StoppedRestoreTests.Stored(w, instance));
        AssertSetup(before.Mode != SiteMode.OpenIsolated, "the site not to be open isolated");
        var calls = 0;
        var link = new JudgingInPartsModelTests.Channel(hosts.HostOf(site == NotIsolated.IsASeedThatHasStoppedThere ? w.A : w.B), before.Site, site == NotIsolated.IsASeedThatHasStoppedThere ? w.A : w.B)
        {
            Meanwhile = async () =>
            {
                calls++;
                if (site == NotIsolated.IsToOpenIsolated)
                {
                    AssertSetup((await w.Act(new CompleteRestore(instance))).Step == RestoreStep.OpenIsolated, "the completion beside the call to open the site isolated");
                }
            },
        };

        var refused = await hosts.HostOf(instance).EnableReplication(new EnableReplication(instance) { StopBeforeReplay = true }, link);

        Assert.Equal(0, calls);
        Assert.Equal((step, step == RestoreStep.PrunedHistory ? null : new Refusal(RefusalKind.Invalid)), (refused.Step, refused.Refusal));
        Assert.Equal(site == NotIsolated.HasStoppedThereAtItsLoad ? null : before.CurrentIncarnation, refused.Incarnation);
        if (step == RestoreStep.PrunedHistory)
        {
            var completed = await w.Act(new CompleteRestore(instance)); // "as a completion there does".
            Assert.Equal((completed.Step, completed.Incarnation, completed.Refusal), (refused.Step, refused.Incarnation, refused.Refusal));
        }

        Assert.Equal(before, await w.Replication(instance));
        Assert.Equal(stored, await Spec.P1A_1.StoppedRestoreTests.Stored(w, instance));
        if (site == NotIsolated.IsToOpenIsolated)
        {
            AssertSetup((await w.Act(new CompleteRestore(instance))).Step == RestoreStep.OpenIsolated, "the completion to open the site isolated");
            var enabled = await w.Act(new EnableReplication(instance) { StopBeforeReplay = true });
            Assert.Equal((RestoreStep.Adopted, null), (enabled.Step, enabled.Refusal)); // one that begins now goes ahead.
        }
    }

    // "Only one that called from an instance open isolated can find, when the answer comes, that another enabling has taken it out of that: it is refused as invalid then, and records nothing": not the
    // counter either, and nothing of an answer. But one that shows that the site has gone back stops it before that (I-10). B holds another change of A's stream than A#2 does; it is put back to before it
    // received that while the answer is on its way, and answers the enabling beside.
    [RuleTheory("K-2", "I-10")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task K2_the_second_of_two_enablings_is_refused_as_invalid_unless_its_answer_shows_that_the_site_has_gone_back(bool showsGoneBack, bool replays)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var ofB = await w.TakeBackup(w.B);
        if (showsGoneBack)
        {
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "one", "One of A"));
            (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
            await w.PutBack(backup);
        }

        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Another in its place"));
        await w.Cut(w.A, w.B); // the load is not told.
        var a2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = false })).Instance;
        await w.Heal(a2, w.B);
        var before = await w.Replication(a2);
        AssertSetup(before.Mode == SiteMode.OpenIsolated, $"A#2 to be open isolated ({before.Mode})");
        var (beside, stored) = (default(ReplicationState), TimeSpan.Zero);
        var link = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), before.Site, w.B)
        {
            Meanwhile = async () =>
            {
                await w.PutBack(ofB);
                var first = await w.Act(new EnableReplication(a2) { StopBeforeReplay = replays });
                AssertSetup(first.Step == (replays ? RestoreStep.Adopted : RestoreStep.Open), $"the enabling beside to go ahead ({first.Step})");
                stored = await Spec.P1A_1.StoppedRestoreTests.Stored(w, a2);
                await w.Elapse(TimeSpan.FromMinutes(10));
                beside = await w.Replication(a2);
            },
        };

        var second = await hosts.HostOf(a2).EnableReplication(new EnableReplication(a2), link);

        var after = await w.Replication(a2);
        if (showsGoneBack)
        {
            Assert.Equal((RestoreStep.GoneBack, SiteMode.GoneBack), (second.Step, after.Mode));
            (await w.Report(a2)).AssertAlertActive(AlertKind.GoneBack);
            return;
        }

        Assert.Equal((replays ? RestoreStep.Adopted : RestoreStep.Open, RefusalKind.Invalid), (second.Step, second.Refusal?.Kind));
        Assert.Equal(beside, after);
        Assert.Equal(stored, await Spec.P1A_1.StoppedRestoreTests.Stored(w, a2));
    }

    // "... otherwise it answers as one that begins there would, ... and records nothing but a refusal as deregistered". The enabling beside takes A#2 out of open isolated, B prunes what its replay needs,
    // and a handshake stops it there, all while the answer to the second enabling, which shows none of it, is on its way: that one reports the step of pruned history without a refusal, and is
    // not taken for an enabling that finds the pruned history itself, which stores the running time.
    [RuleFact("K-2", "I-7")]
    public async Task K2_the_second_of_two_enablings_stores_nothing_where_the_restore_has_stopped_at_pruned_history_meanwhile()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "after the backup"));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = false })).Instance;
        var site = (await w.Replication(a2)).Site;
        AssertSetup((await w.Replication(a2)).Mode == SiteMode.OpenIsolated, "A#2 to be open isolated");
        var (beside, stored) = (default(ReplicationState), TimeSpan.Zero);
        var link = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), site, w.B)
        {
            Meanwhile = async () =>
            {
                AssertSetup((await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })).Step == RestoreStep.Adopted, "the enabling beside to go ahead");
                AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "B to prune");
                await w.Handshake(a2, w.B);
                stored = await Spec.P1A_1.StoppedRestoreTests.Stored(w, a2);
                await w.Elapse(TimeSpan.FromMinutes(10));
                beside = await w.Replication(a2);
                AssertSetup(beside.RestoreStep == RestoreStep.PrunedHistory, $"the handshake to stop the restore ({beside.RestoreStep})");
            },
        };

        var second = await hosts.HostOf(a2).EnableReplication(new EnableReplication(a2), link);

        Assert.Equal((RestoreStep.PrunedHistory, null, beside!.CurrentIncarnation), (second.Step, second.Refusal, second.Incarnation!.Value));
        Assert.Equal(beside, await w.Replication(a2));
        Assert.Equal(stored, await Spec.P1A_1.StoppedRestoreTests.Stored(w, a2));
    }

    // I-7: a restore that stopped at pruned history "does not replay for good"; what completes it later records nothing. Its peer is put back to before it pruned, and could serve
    // it now: the restore asks for no mark and takes none.
    [RuleFact("I-7", "K-2")]
    public async Task I7_a_restore_that_has_stopped_at_pruned_history_asks_for_no_mark_when_it_is_completed_again()
    {
        await using var w = await ModelWorld();
        var (restored, beforePruning) = await PeerPrunedWhileTheMarkWasPending(w);
        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(restored))).Step);
        await w.PutBack(beforePruning);
        var stopped = await w.Replication(restored);

        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(restored))).Step);

        var after = await w.Replication(restored);
        Assert.Empty(after.HighWaterMark);
        Assert.Equal(stopped with { Clocks = after.Clocks }, after);
    }

    /// <summary>What the backup that is loaded was taken of.</summary>
    public enum StoppedAtPrunedHistory
    {
        BeforeItsAdoption,
        AtACompletion,
        AtAHandshake,
        AtAnEnabling,
    }

    // I-7 (decision 168): "a load of a backup starts with neither" the stop at pruned history nor who showed it, "since the restore makes the check itself". The peer is out of reach at the load, so nothing
    // shows a stop there, at a completion either; on the acknowledgement the restore opens degraded. What raises the alert is the peer's word in a report that the loaded rows hold, which a handshake left
    // and the answer to a call does not (I-5).
    [RuleTheory("I-7", "I-6")]
    [InlineData(StoppedAtPrunedHistory.BeforeItsAdoption, false)]
    [InlineData(StoppedAtPrunedHistory.BeforeItsAdoption, true)]
    [InlineData(StoppedAtPrunedHistory.AtACompletion, false)]
    [InlineData(StoppedAtPrunedHistory.AtACompletion, true)]
    [InlineData(StoppedAtPrunedHistory.AtAHandshake, false)]
    [InlineData(StoppedAtPrunedHistory.AtAHandshake, true)]
    [InlineData(StoppedAtPrunedHistory.AtAnEnabling, false)]
    [InlineData(StoppedAtPrunedHistory.AtAnEnabling, true)]
    public async Task I7_the_backup_of_a_restore_that_stopped_at_pruned_history_has_not_stopped_when_it_is_loaded(StoppedAtPrunedHistory of, bool acknowledged)
    {
        await using var w = await ModelWorld();
        SiteRef stopped;
        switch (of)
        {
            case StoppedAtPrunedHistory.BeforeItsAdoption:
                stopped = await StoppedAtItsLoad(w, RestoreStep.PrunedHistory);
                break;
            case StoppedAtPrunedHistory.AtAnEnabling:
                stopped = await IsolatedBeforeWhatThePeerPruned(w);
                AssertSetup((await w.Act(new EnableReplication(stopped))).Step == RestoreStep.PrunedHistory, "the enabling to be refused at pruned history");
                break;
            default:
                stopped = (await PeerPrunedWhileTheMarkWasPending(w)).Restored;
                if (of == StoppedAtPrunedHistory.AtAHandshake)
                {
                    await w.Handshake(stopped, w.B);
                }

                AssertSetup((await w.Act(new CompleteRestore(stopped))).Step == RestoreStep.PrunedHistory, "the restore to stop at pruned history");
                break;
        }

        (await w.Report(stopped)).AssertAlertActive(AlertKind.PrunedHistory);
        var backup = await w.TakeBackup(stopped);
        await w.Cut(stopped, w.B);

        var loaded = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = acknowledged });

        var step = acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying;
        Assert.Equal((step, null), (loaded.Step, loaded.Refusal));
        Assert.NotNull(loaded.Incarnation);
        Assert.Equal(step, (await w.Act(new CompleteRestore(loaded.Instance))).Step);
        Assert.Equal(of == StoppedAtPrunedHistory.AtAHandshake, (await w.Report(loaded.Instance)).Alerts.Any(a => a.Kind == AlertKind.PrunedHistory && a.IsActive));
    }

    /// <summary>B, seeded from A with an export from before a change that A has pruned since: a handshake has stopped it at pruned history.</summary>
    private static async Task<SiteRef> SeedOfWhatItsExporterHasPrunedSince(SpecWorld w)
    {
        await w.Settle();
        var seed = await w.ExportSeed(w.A);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "after the seed"));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "A to prune");
        var seeded = (await w.SeedFrom(seed, w.B, stop: true)).Instance;
        await w.Handshake(seeded, w.A);
        AssertSetup((await w.Replication(seeded)).RestoreStep == RestoreStep.PrunedHistory, "the handshake to stop the seed");
        return seeded;
    }

    /// <summary>A's backup, restored while its peer is out of reach, so that its mark is pending; B has pruned since what the replay needs, and is in reach again. B's backup is from before.</summary>
    private static async Task<(SiteRef Restored, BackupRef BeforePruning)> PeerPrunedWhileTheMarkWasPending(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "after the backup"));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var beforePruning = await w.TakeBackup(w.B);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "B to prune");
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored is { Step: RestoreStep.Adopted, Incarnation: not null }, "the restore to adopt");
        AssertSetup((await w.Replication(restored.Instance)).HighWaterMark.Count == 0, "its mark to be pending");
        await w.Heal(restored.Instance, w.B);
        return (restored.Instance, beforePruning);
    }

    /// <summary>A's backup of a state in which it had gone back, restored while B, which would show it, is out of reach, and isolated or with its mark pending; B is in reach again.</summary>
    private static async Task<SiteRef> WentBack(SpecWorld w, bool rejoin)
    {
        await w.Settle();
        var before = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "seen"));
        await w.Settle();
        await w.PutBack(before);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "since"));
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = rejoin, StopBeforeReplay = rejoin });
        AssertSetup(restored.Step == (rejoin ? RestoreStep.Adopted : RestoreStep.OpenIsolated) && restored.Incarnation is not null, "the restore to adopt");
        await w.Heal(restored.Instance, w.B);
        return restored.Instance;
    }

    /// <summary>A restore that has learned from a pull, before it was completed, that another restore of its site has replaced it.</summary>
    private static async Task<SiteRef> Retired(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var first = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true })).Instance;
        await w.Elapse(TimeSpan.FromSeconds(1));
        var second = await w.Restore(new RestoreBackup(await w.TakeBackup(first)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(second.Step == RestoreStep.Open, "the second restore to open");
        await w.Settle();
        await w.Pull(first, w.B);
        AssertSetup((await w.Replication(first)).ReadOnly == ReadOnlyReason.IncarnationRetired, "the first restore to know that it is retired");
        return first;
    }

    /// <summary>A rejoining restore of A that B's answer to the call of its load stops, before it adopts an incarnation.</summary>
    private static async Task<SiteRef> StoppedAtItsLoad(SpecWorld w, RestoreStep step)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "after the backup"));
        await w.Settle();
        if (step == RestoreStep.GoneBack)
        {
            await w.PutBack(backup);
            await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "since"));
            backup = await w.TakeBackup(w.A);
        }
        else
        {
            await w.Elapse(PastTheAge);
            await w.Settle();
            AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "B to prune");
        }

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == step && restored.Incarnation is null, "the restore to stop before its adoption");
        return restored.Instance;
    }

    /// <summary>B restored isolated, and again rejoining, which A knows; the wall clock of the first jumps, so that the guard refuses the fresh adoption of its enabling (T-5).</summary>
    private static async Task<SiteRef> IsolatedWhoseAdoptionAfreshIsRefused(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var isolated = (await w.Restore(new RestoreBackup(backup) { ReplaceInstance = false })).Instance;
        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        await w.Clock(isolated, new ClockStep.JumpWallClock(TimeSpan.FromHours(1)));
        await w.Elapse(TimeSpan.FromMinutes(10));
        await w.Act(new StoreRunningTime(isolated)); // the interval stores only where nothing was stored for five minutes: the hours of the test count from here.
        return isolated;
    }

    /// <summary>A restore whose peer is out of reach.</summary>
    private static async Task<SiteRef> MarkPending(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        return (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true })).Instance;
    }

    /// <summary>An isolated restore of A, whose peer has pruned what a replay would need.</summary>
    private static async Task<SiteRef> IsolatedBeforeWhatThePeerPruned(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "after the backup"));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "B to prune");
        var restored = await w.Restore(new RestoreBackup(backup));
        AssertSetup(restored.Step == RestoreStep.OpenIsolated, "the isolated restore to open");
        return restored.Instance;
    }

    private static async Task<SpecWorld> ModelWorld(bool registerPeers = true) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites with { RegisterPeers = registerPeers }, TestContext.Current.CancellationToken));
}
