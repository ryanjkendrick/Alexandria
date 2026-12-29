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

// Decision 146 (1): what an instance that the site knows to be an older one of its peer does not do: it gives a restore no mark, enables no isolated restore, and stops no restore by what
// it has pruned. In each history A is restored; B#1 is the older instance of B, and B#2 the current one, which holds a project that B#1 never received. These tests run on the model alone.
public sealed class OlderInstanceGivesNoMarkModelTests
{
    // I-6: "gives a restore no mark, neither at a completion nor in an adoption ... Its answer does all else that an answer does, a fresh adoption included, and the mark is pending after
    // it." For the opening the peer is out of reach: the completion opens the restore degraded on the acknowledgement, or answers that it replays, though it holds all that B#1 holds.
    [RuleTheory("I-6", "I-5")]
    [InlineData("load", false)]
    [InlineData("load", true)]
    [InlineData("completion", false)]
    [InlineData("completion", true)]
    [InlineData("fresh adoption", false)]
    [InlineData("fresh adoption", true)]
    public async Task I6_an_older_instance_of_the_peer_gives_a_restore_no_mark(string answers, bool acknowledged)
    {
        await using var w = await World();
        var h = await TwoInstancesOfB(w, knownToA: answers == "load");
        if (answers == "load")
        {
            await w.Heal(w.A, w.B);
        }

        var a2 = await Restored(w, h.OfA, acknowledged);
        if (answers != "load")
        {
            await w.Heal(a2, h.Newer);
            (await w.Handshake(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);
            await w.Cut(a2, h.Newer);
            await w.Heal(a2, w.B);
        }

        if (answers == "fresh adoption")
        {
            (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);
            await w.Cut(a2, w.B);
            await w.Elapse(TimeSpan.FromMinutes(1));
            await AnswerToTheCallTests.InstanceBesideHeardOfBy(w, h.OfA, w.B);
            await w.Heal(a2, w.B);
        }
        else
        {
            (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        }

        var before = await w.Replication(a2);
        Assert.Empty(before.HighWaterMark);

        var completed = await w.Act(new CompleteRestore(a2));

        Assert.Equal((acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying, null), (completed.Step, completed.Refusal));
        var after = await w.Replication(a2);
        Assert.Empty(after.HighWaterMark);
        Assert.Equal(answers == "fresh adoption", after.CurrentIncarnation != before.CurrentIncarnation);
        if (!acknowledged)
        {
            await AssertOpensOnceTheNewerAnswers(w, a2, h);
        }
    }

    // I-6: "At a restore that has not opened, a mark that an instance gave before the site knew it to be an older one is pending again from then on." B#1 answers the load and is pulled whole;
    // B#2 then answers a handshake alone, and is out of reach again. A site whose rows hold no row of B's site learns it as the row arrives, with what B#2 said before (I-5).
    [RuleTheory("I-6", "I-5", "K-1")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task I6_a_mark_is_pending_again_once_the_site_knows_its_giver_to_be_an_older_instance(bool holdsTheRow, bool acknowledged)
    {
        await using var w = await World(registered: holdsTheRow);
        var h = await TwoInstancesOfB(w, knownToA: false);
        await w.Heal(w.A, w.B);
        var a2 = await Restored(w, h.OfA, acknowledged);
        Assert.NotEmpty((await w.Replication(a2)).HighWaterMark);
        if (holdsTheRow)
        {
            (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
            Assert.NotEmpty((await w.Replication(a2)).HighWaterMark);
        }

        await w.Heal(a2, h.Newer);
        (await w.Handshake(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);
        if (!holdsTheRow)
        {
            Assert.NotEmpty((await w.Replication(a2)).HighWaterMark); // I-5: it knows no instance of B yet.
            await w.Cut(a2, h.Newer);
            (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
            await w.Heal(a2, h.Newer);
            Assert.Empty((await w.Replication(a2)).HighWaterMark);
            (await w.Handshake(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);
        }

        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        await w.Cut(a2, h.Newer);
        await w.Cut(a2, w.B);

        Assert.Equal(acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);
        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        if (!acknowledged)
        {
            await AssertOpensOnceTheNewerAnswers(w, a2, h);
        }
    }

    // I-6: "A restore that has opened stays as it is"; and a seed's mark "is not pending again", whichever instance gave it.
    [RuleTheory("I-6", "I-7")]
    [InlineData("a restore that has opened")]
    [InlineData("a seed in its replay")]
    public async Task I6_the_mark_stands_where_its_giver_is_found_to_be_an_older_instance(string at)
    {
        await using var w = await World();
        var h = await TwoInstancesOfB(w, knownToA: false);
        await w.Heal(w.A, w.B);
        SiteRef a2;
        if (at == "a seed in its replay")
        {
            a2 = (await w.SeedFrom(w.B, w.A, stop: true)).Instance;
        }
        else
        {
            a2 = await Restored(w, h.OfA, acknowledged: false);
            (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
            Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        }

        var before = (await w.Replication(a2)).HighWaterMark;
        AssertSetup(before.Count != 0, "a mark to stand");
        await w.Heal(a2, h.Newer);

        (await w.Handshake(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);

        var after = await w.Replication(a2);
        AssertSetup(after.IncarnationOf(h.NewerIncarnation)?.IsCurrent == true, "A to know B#2 as B's current instance");
        Assert.Equal(before, after.HighWaterMark);
    }

    // I-6 with C-143's history. A#1 gave B#3's mark, and B#3 learns in its first exchange with A#2 that A#1 is an older instance: the mark is pending again, and what A#2 then says of A#1's
    // stream, that it holds another change there, moves none. A completion takes the mark from A#2, the next exchange lets it fall, and the restore does not replay for good.
    [RuleFact("I-6", "I-7", "I-10")]
    public async Task I6_a_restore_whose_mark_is_pending_again_opens_once_that_of_the_newer_instance_has_fallen()
    {
        await using var w = await World(registered: true, settled: false);
        var h = await Spec.P1A_0.ConcludesNothingTests.SeededThenPeerPutBackAndBothRestored(w);

        (await w.Pull(h.RestoredB, h.RestoredA)).AssertExchange(ExchangeResult.Completed);
        Assert.Empty((await w.Replication(h.RestoredB)).HighWaterMark);

        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(h.RestoredB))).Step);
        Assert.True((await w.Replication(h.RestoredB)).HighWaterMark[h.StreamA] > h.Seeded, "The mark is as A#2 reports the stream.");

        (await w.Pull(h.RestoredB, h.RestoredA)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(h.Seeded, (await w.Replication(h.RestoredB)).HighWaterMark[h.StreamA]);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(h.RestoredB))).Step);
    }

    // I-6, K-4, I-5: "To an enabling after an isolated restore its answer is no answer: unless it shows that the site has gone back (I-10), the enabling records nothing and the site stays
    // open isolated"; "it ends no alert and registers nothing". Nor is the counter stored (K-2). B#2 then answers another enabling, which goes ahead.
    [RuleTheory("I-6", "K-4", "K-2", "I-5")]
    [InlineData("registered")]
    [InlineData("refused as deregistered before")]
    [InlineData("not registered at the site")]
    public async Task I6_an_enabling_that_only_an_older_instance_answers_changes_nothing(string peer)
    {
        await using var w = await World(registered: peer != "not registered at the site");
        var h = await TwoInstancesOfB(w, knownToA: true, asks: async () =>
        {
            if (peer == "refused as deregistered before")
            {
                await w.Heal(w.A, w.B);
                await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
                (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
                await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
                await w.Cut(w.A, w.B);
            }
        });
        var a2 = (await w.Restore(new RestoreBackup(h.OfA) { Rejoin = false })).Instance;
        await w.Heal(a2, w.B);
        await w.Elapse(TimeSpan.FromMinutes(1));
        var (state, report, stored) = (await w.Replication(a2), await w.Report(a2), await StoppedRestoreTests.Stored(w, a2));
        AssertSetup(state.Mode == SiteMode.OpenIsolated, "A#2 to be open isolated");
        AssertSetup(peer != "refused as deregistered before" || report.Alerts.Any(a => a.Kind == AlertKind.DeregisteredByPeer && a.IsActive), "the alert of the refusal to stand");

        var enabled = await w.Act(new EnableReplication(a2) { StopBeforeReplay = true });

        Assert.Equal((RestoreStep.OpenIsolated, state.CurrentIncarnation, null), (enabled.Step, enabled.Incarnation, enabled.Refusal));
        Assert.Equal(ExchangeResult.OlderInstanceAlone, enabled.PeerCall);
        Assert.Equal(state, await w.Replication(a2));
        Assert.Equal(report.Alerts, (await w.Report(a2)).Alerts);
        Assert.Equal(stored, await StoppedRestoreTests.Stored(w, a2));

        await w.Cut(a2, w.B);
        await w.Heal(a2, h.Newer);
        Assert.Equal(RestoreStep.Adopted, (await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })).Step);
        var after = await w.Replication(a2);
        Assert.NotEmpty(after.HighWaterMark);
        Assert.Equal(PeerStatus.Enabled, after.PeerOf(h.SiteB)?.Status);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
    }

    // K-4, K-2, P-9: a refusal names no sender, so that the site cannot know it for an older instance's: B#1 refuses the enabling as deregistered, and that is recorded as from any instance.
    // The site is fenced and raises the alert, stays open isolated, registers nothing, takes in nothing, and stores the counter. The report does not say that an older instance answered.
    [RuleFact("K-4", "K-2")]
    public async Task K4_a_refusal_as_deregistered_by_an_older_instance_is_recorded_at_an_enabling()
    {
        await using var w = await World();
        var h = await TwoInstancesOfB(w, knownToA: true);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var a2 = (await w.Restore(new RestoreBackup(h.OfA) { Rejoin = false })).Instance;
        await w.Heal(a2, w.B);
        var before = await w.Replication(a2);
        var stored = await StoppedRestoreTests.Stored(w, a2);
        await w.Elapse(TimeSpan.FromMinutes(10));

        var enabled = await w.Act(new EnableReplication(a2) { StopBeforeReplay = true });

        var after = await w.Replication(a2);
        Assert.Equal((RestoreStep.OpenIsolated, SiteMode.OpenIsolated, ReadOnlyReason.DeregisteredByPeer), (enabled.Step, after.Mode, after.ReadOnly));
        Assert.Null(enabled.PeerCall);
        (await w.Report(a2)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        Assert.Equal((before.Peers, before.Incarnations), (after.Peers, after.Incarnations));
        Assert.Equal(TimeSpan.FromMinutes(10), await StoppedRestoreTests.Stored(w, a2) - stored);
    }

    // K-2, I-10: an instance that has gone back by the time the refusal comes, by an enabling beside it, records nothing of it: no fence, no alert, and no counter.
    [RuleFact("K-2", "I-10", "K-4")]
    public async Task K2_a_refusal_that_comes_to_an_enabling_whose_instance_has_gone_back_beside_it_is_not_recorded()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider())
            .CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "one", "One of A"));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(backup);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Another in its place"));
        await w.Cut(w.A, w.B); // the load is not told.
        var a2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = false })).Instance;
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var host = hosts.HostOf(a2);
        var before = await w.Replication(a2);
        AssertSetup(before.Mode == SiteMode.OpenIsolated, $"A#2 to be open isolated ({before.Mode})");
        var stored = TimeSpan.Zero;
        var channel = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), before.Site, w.B)
        {
            Meanwhile = async () =>
            {
                await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
                var beside = await host.EnableReplication(new EnableReplication(a2) { StopBeforeReplay = true }, new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), before.Site, w.B));
                AssertSetup(beside.Step == RestoreStep.GoneBack, $"B to show the enabling beside that A#2 has gone back ({beside.Step})");
                stored = await StoppedRestoreTests.Stored(w, a2);
                await w.Elapse(TimeSpan.FromMinutes(10));
                before = await w.Replication(a2);
            },
        };

        var enabled = await host.EnableReplication(new EnableReplication(a2) { StopBeforeReplay = true }, channel);

        Assert.Equal(RestoreStep.GoneBack, enabled.Step);
        Assert.Equal(before, await w.Replication(a2));
        Assert.Equal(stored, await StoppedRestoreTests.Stored(w, a2));
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
    }

    // I-7: "Nor, at the adoption or in the replay, does ..., nor, at a restore, what it has pruned of any stream: the peer's current incarnation may serve it, and shows it itself where it
    // cannot." B#1 has pruned a project of its own stream that the backup lacks and B#2 holds. The load, a handshake and a completion that B#1 answers stop nothing. Where B#2 has pruned
    // it too, its own handshake stops the restore.
    [RuleTheory("I-7", "I-6")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task I7_what_an_older_instance_has_pruned_stops_no_restore(bool theNewerToo)
    {
        await using var w = await World();
        var pruned = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "pruned", "Pruned at B#1"))).Last();
        var h = await TwoInstancesOfB(w, knownToA: true);
        await AssertPrunesByAge(w, w.B, pruned, 2);
        if (theNewerToo)
        {
            await AssertPrunesByAge(w, h.Newer, pruned, 5); // the project of B#1's stream; of B#2's own the two changes of its adoption, its project and the deregistration.
        }

        await w.Heal(w.A, w.B);
        var a2 = await Restored(w, h.OfA, acknowledged: false);
        Assert.Equal(RestoreStep.Adopted, (await w.Replication(a2)).RestoreStep);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);
        AssertSetup(!(await w.Registers(a2)).Projects.Values.Any(p => p.Origin == pruned.Coordinates), "A#2 to lack what B#1 has pruned");

        if (theNewerToo)
        {
            await w.Heal(a2, h.Newer);
            await w.Pull(a2, h.Newer);
            Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(a2))).Step);
        }
        else
        {
            await AssertOpensOnceTheNewerAnswers(w, a2, h);
        }
    }

    // The same of what the loaded rows say. A had heard from B#1, before it knew B#2, that B#1 has pruned what A needs, and the backup holds that. B#2, which holds it, answers a
    // completion, and gives a mark above what the restore has: the restore goes on, and opens on what B#2 serves.
    [RuleFact("I-7", "I-6")]
    public async Task I7_what_the_loaded_rows_say_an_older_instance_has_pruned_stops_no_restore()
    {
        await using var w = await World();
        var pruned = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "pruned", "Pruned at B#1"))).Last();
        var h = await TwoInstancesOfB(w, knownToA: false);
        await AssertPrunesByAge(w, w.B, pruned, 2);
        await w.Heal(w.A, w.B);
        await w.Handshake(w.A, w.B);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PrunedHistory);
        await w.Cut(w.A, w.B);
        var a2 = await Restored(w, await w.TakeBackup(w.A), acknowledged: false);
        await w.Heal(a2, h.Newer);

        var completed = await w.Act(new CompleteRestore(a2));

        AssertSetup((await w.Replication(a2)).HighWaterMark.Count != 0, "B#2 to give the mark");
        Assert.Equal(RestoreStep.Replaying, completed.Step);
        await AssertOpensOnceTheNewerAnswers(w, a2, h);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>Two sites that hold each other's rows; or, where they are not registered with each other, of which A holds no row of B's site. The first have exchanged what they hold, unless a history wants it otherwise.</summary>
    private static async Task<SpecWorld> World(bool registered = true, bool settled = true)
    {
        var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider())
            .CreateAsync(WorldSpec.TwoSites with { RegisterPeers = registered }, TestContext.Current.CancellationToken));
        if (registered && settled)
        {
            await w.Settle();
        }

        return w;
    }

    internal sealed record Peers(BackupRef OfA, SiteRef Newer, SiteId SiteB, IncarnationId NewerIncarnation, EntityRef Written);

    /// <summary>
    /// B#2 is restored beside B#1 from a backup of it taken now, and writes a project. A is backed up, before it has heard of B#2, or after a handshake with it; its links to both are cut.
    /// Where A did not hold B's row (peers not registered), it does after the handshake, for which it pulls from B#1 first.
    /// </summary>
    internal static async Task<Peers> TwoInstancesOfB(SpecWorld w, bool knownToA, Func<Task>? asks = null)
    {
        var siteB = (await w.Replication(w.B)).Site;
        if (knownToA && (await w.Replication(w.A)).Incarnations.All(i => i.Site != siteB))
        {
            (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        }

        var ofA = knownToA ? null : await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"B#2 to open degraded ({restored.Step})");
        var newer = restored.Instance;
        await w.Heal(w.A, newer);
        if (knownToA)
        {
            (await w.Handshake(w.A, newer)).AssertExchange(ExchangeResult.Completed);
            AssertSetup((await w.Replication(w.A)).IncarnationOf(restored.Incarnation!.Value)?.IsCurrent == true, "A to know B#2 as B's current instance");
        }

        await w.Cut(w.A, newer);
        await (asks?.Invoke() ?? Task.CompletedTask);
        ofA ??= await w.TakeBackup(w.A);
        var written = (await w.ActAssertCommitted(new CreateProject(newer, w.Admin, "newer", "Written at B#2"))).Value;
        return new Peers(ofA, newer, siteB, restored.Incarnation!.Value, written);
    }

    /// <summary>A restored with rejoin in place of A#1 and stopped before its replay.</summary>
    internal static async Task<SiteRef> Restored(SpecWorld w, BackupRef backup, bool acknowledged)
    {
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = acknowledged });
        AssertSetup(restored.Step is RestoreStep.Adopted or RestoreStep.Replaying or RestoreStep.OpenDegraded && restored.Refusal is null, $"A#2 to adopt ({restored.Step})");
        return restored.Instance;
    }

    /// <summary>B's current instance gives the restore its mark at a completion, and serves it the rest.</summary>
    internal static async Task AssertOpensOnceTheNewerAnswers(SpecWorld w, SiteRef restored, Peers h)
    {
        await w.Heal(restored, h.Newer);
        (await w.Pull(restored, h.Newer)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(restored, h.Newer)).AssertExchange(ExchangeResult.Completed); // I-10: one exchange more where the first brought B's row.
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(restored))).Step);
        Assert.NotEmpty((await w.Replication(restored)).HighWaterMark);
        Assert.True((await w.Registers(restored)).Projects.ContainsKey(h.Written.Id), "The restore holds what B#2 wrote.");
    }

    /// <summary>
    /// A peer deregistered holds no retention (K-4): the instance prunes by age, and registers A again, acknowledging the changes of its own streams that A never acknowledged: two where
    /// they are the project and the deregistration.
    /// </summary>
    internal static async Task AssertPrunesByAge(SpecWorld w, SiteRef instance, ChangeRef change, long unacknowledged)
    {
        await w.ActAssertCommitted(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Deregister));
        await w.Elapse(TimeSpan.FromDays(91));
        AssertSetup((await w.RunJob(instance, SiteJob.ChangeLogPruning)).ChangesPruned.Contains(change), $"{instance} to prune the project");
        await w.ActAssertCommitted(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = unacknowledged });
    }
}
