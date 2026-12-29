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

// Decision 146 (1) to (4): what becomes of the answer to a completion's call, or a start's, when something else has gone on beside it between the call and the transaction that takes the
// answer. A#2 is a restore; B#1 is the older instance of B and B#2 the current one (see OlderInstanceGivesNoMarkModelTests). They run on the model alone, a link standing for the peer.
public sealed class AnswersBesideEachOtherModelTests
{
    // I-10, decision 146 (2): "two completions that run beside each other, the first answered by the older instance and the second by the newer": the second answer, "judged as if what it says
    // of the peer's incarnations were merged", shows that the mark is an older instance's. The mark is taken from that answer, with its report: once A#2 holds what B#2 holds it opens.
    [RuleFact("I-6", "I-10", "I-5")]
    public async Task I10_an_answer_that_shows_the_mark_to_be_an_older_instances_gives_another_with_its_report()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "both", "At both instances of B"));
        var h = await OlderInstanceGivesNoMarkModelTests.TwoInstancesOfB(w, knownToA: false);
        var (a2, link) = await LinkedRestore(w, hosts, h.OfA, w.B);
        link.Answers = hosts.HostOf(h.Newer);
        var first = default(RestoreReport);
        link.Meanwhile = async () =>
        {
            link.Answers = hosts.HostOf(w.B);
            first = await hosts.HostOf(a2).CompleteRestore();
            AssertSetup((await w.Replication(a2)).HighWaterMark.Count != 0, "B#1 to give the mark");
        };

        var second = await hosts.HostOf(a2).CompleteRestore();

        Assert.Equal((RestoreStep.Replaying, RestoreStep.Replaying), (first?.Step, second.Step));
        var newer = new OriginStream(h.SiteB, h.NewerIncarnation);
        Assert.Equal((await w.Log(h.Newer)).Changes.Where(c => c.Envelope.Coordinates.Stream == newer).Max(c => c.Envelope.Coordinates.Sequence), (await w.Replication(a2)).HighWaterMark[newer]);
        await OlderInstanceGivesNoMarkModelTests.AssertOpensOnceTheNewerAnswers(w, a2, h);
    }

    // I-10: "An answer to a completion's call that finds a mark standing (I-6) ... brings no such report: it may be older than the one that came with the mark." Both answers are B#2's; the
    // first sent is taken last. B#2 has written and received more in between. Neither the mark falls to the earlier answer nor the report: of A#1's stream, A#2 asks the older B#1 for nothing
    // before it holds what B#2 last reported.
    [RuleFact("I-10", "I-6", "I-7")]
    public async Task I10_an_answer_that_finds_a_mark_standing_moves_neither_the_mark_nor_the_report()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var h = await OlderInstanceGivesNoMarkModelTests.TwoInstancesOfB(w, knownToA: false);
        var early = await w.TakeBackup(h.Newer);
        var lost = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost at A"))).Last();
        foreach (var b in new[] { w.B, h.Newer })
        {
            await w.Heal(w.A, b);
            (await w.Pull(b, w.A)).AssertExchange(ExchangeResult.Completed);
            await w.Cut(w.A, b);
        }

        await w.ActAssertCommitted(new CreateProject(h.Newer, w.Admin, "last", "Written last"));
        var late = await w.TakeBackup(h.Newer);
        await w.PutBack(early);
        var (a2, link) = await LinkedRestore(w, hosts, h.OfA, h.Newer);
        var mark = (await w.Replication(a2)).HighWaterMark;
        link.Meanwhile = async () =>
        {
            await w.PutBack(late);
            await hosts.HostOf(a2).CompleteRestore();
            mark = (await w.Replication(a2)).HighWaterMark;
        };

        await hosts.HostOf(a2).CompleteRestore();

        AssertSetup(mark.Count != 0, "the second call's answer to give the mark");
        Assert.Equal(mark, (await w.Replication(a2)).HighWaterMark);
        await w.Heal(a2, w.B);
        var pulled = await w.Pull(a2, w.B);
        pulled.AssertExchange(ExchangeResult.Completed);
        Assert.DoesNotContain(pulled.Delivered, d => d.Change == lost);
        await w.Heal(a2, h.Newer);
        Assert.Contains((await w.Pull(a2, h.Newer)).Delivered, d => d.Change == lost);
    }

    // K-2, I-10, I-5, K-4: "One that began before, and whose call is answered after another attempt has opened the instance, records what the answer brings", and stores the counter: the
    // peer's incarnations are learned, and the alert of a refusal ends; one that is refused records the refusal. It gives no mark, and the restore stays as it opened. One that begins at an
    // instance that is open "has nothing to complete": it asks nobody and stores nothing.
    [RuleTheory("K-2", "I-5", "K-4", "I-10", "I-6")]
    [InlineData("the newer instance", RestoreStep.Open)]
    [InlineData("the newer instance, after a refusal", RestoreStep.OpenDegraded)]
    [InlineData("a refusal", RestoreStep.Open)]
    public async Task K2_a_completion_that_finds_the_instance_opened_beside_it_records_what_its_answer_brings(string answer, RestoreStep opens)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var degraded = opens == RestoreStep.OpenDegraded;
        var h = await OlderInstanceGivesNoMarkModelTests.TwoInstancesOfB(w, knownToA: degraded);
        if (degraded)
        {
            await w.Heal(w.A, w.B); // the older instance answers the load, which A knows it for: the mark is pending, and the acknowledgement stands.
        }

        var (a2, link) = await LinkedRestore(w, hosts, h.OfA, w.B, acknowledged: degraded);
        AssertSetup((await hosts.HostOf(a2).PullEverything(link)).Result == ExchangeResult.Completed, "A#2 to receive what B#1 holds");
        link.Answers = hosts.HostOf(h.Newer);
        if (answer != "the newer instance")
        {
            await w.ActAssertCommitted(new ConfigurePeer(h.Newer, w.Admin, w.A, PeerAction.Deregister));
        }

        if (degraded)
        {
            AssertSetup((await hosts.HostOf(a2).OpenPull(link)).Result == ExchangeResult.RefusedDeregistered, "B#2 to refuse A#2");
            await w.ActAssertCommitted(new ConfigurePeer(h.Newer, w.Admin, w.A, PeerAction.Register));
        }

        var (stored, opened) = (TimeSpan.Zero, default(ReplicationState));
        link.Meanwhile = async () =>
        {
            link.Answers = degraded ? null : hosts.HostOf(w.B);
            AssertSetup((await hosts.HostOf(a2).CompleteRestore()).Step == opens, "the completion beside to open the restore");
            AssertSetup((await w.Report(a2)).Alerts.Any(a => a.Kind == AlertKind.DeregisteredByPeer && a.IsActive) == degraded, "the alert of the refusal to stand, or not");
            stored = await StoppedRestoreTests.Stored(w, a2);
            opened = await w.Replication(a2);
            await w.Elapse(TimeSpan.FromMinutes(10));
        };

        var completed = await hosts.HostOf(a2).CompleteRestore();

        Assert.Equal((opens, null), (completed.Step, completed.Refusal));
        var after = await w.Replication(a2);
        Assert.Equal((opened!.Mode, opened.HighWaterMark), (after.Mode, after.HighWaterMark));
        Assert.Equal(TimeSpan.FromMinutes(10), await StoppedRestoreTests.Stored(w, a2) - stored);
        Assert.Equal((degraded, answer != "a refusal"), (opened.IncarnationOf(h.NewerIncarnation)?.IsCurrent == true, after.IncarnationOf(h.NewerIncarnation)?.IsCurrent == true));
        Assert.Equal(answer == "a refusal", (await w.Report(a2)).Alerts.Any(a => a.Kind == AlertKind.DeregisteredByPeer && a.IsActive));
        Assert.Equal(answer == "the newer instance" ? null : ReadOnlyReason.DeregisteredByPeer, after.ReadOnly);

        var calls = link.Calls;
        stored = await StoppedRestoreTests.Stored(w, a2);
        await w.Elapse(TimeSpan.FromMinutes(10));
        Assert.Equal(opens, (await hosts.HostOf(a2).CompleteRestore()).Step);
        Assert.Equal((calls, stored), (link.Calls, await StoppedRestoreTests.Stored(w, a2)));
    }

    // I-9, I-10, K-4: "An answer to a completion's call that was under way" when the pruned-history check stopped the restore "ends the alert of a refusal (K-4), and does nothing else, unless it
    // shows that the instance has gone back". It teaches nothing of the peer's incarnations and gives no mark; a refusal is recorded, as at any completion.
    [RuleTheory("I-9", "K-4", "I-10")]
    [InlineData("answered")]
    [InlineData("a refusal")]
    [InlineData("gone back")]
    public async Task I9_an_answer_to_a_completion_whose_restore_has_stopped_at_pruned_history_ends_the_alert_of_a_refusal_and_does_nothing_else(string answer)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var backup = await w.TakeBackup(w.A);
        var pruned = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "pruned", "Pruned at B#1"))).Last();
        await w.Cut(w.A, w.B);
        var h = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        if (answer == "gone back")
        {
            // B#2 alone receives another change of A's stream than the one that the backup holds at that sequence.
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost at A"));
            await w.Heal(w.A, h.Instance);
            (await w.Pull(h.Instance, w.A)).AssertExchange(ExchangeResult.Completed);
            await w.PutBack(backup);
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "Another in its place"));
            backup = await w.TakeBackup(w.A);
        }

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Elapse(TimeSpan.FromDays(91));
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Contains(pruned), "B#1 to prune the project");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = 2 }); // K-4: the project and the deregistration.
        await w.Cut(w.A, h.Instance);
        var a2 = await OlderInstanceGivesNoMarkModelTests.Restored(w, backup, acknowledged: false);
        var link = new Link(w.B, (await w.Replication(a2)).Site);

        // The first request that sets the link is not answered by an instance that shows anything yet: B#1 refuses A as deregistered, and A#2 raises the alert.
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        link.Answers = hosts.HostOf(w.B);
        AssertSetup((await hosts.HostOf(a2).OpenPull(link)).Result == ExchangeResult.RefusedDeregistered, "B#1 to refuse A#2");
        if (answer == "a refusal")
        {
            await w.ActAssertCommitted(new ConfigurePeer(h.Instance, w.Admin, w.A, PeerAction.Deregister));
        }

        // K-4: A has reported nothing since it was registered again, so all that B#1 has pruned is asked about: the three changes of its adoption, the project and the first deregistration.
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = 5 });
        link.Answers = hosts.HostOf(h.Instance);
        var before = await w.Replication(a2);
        link.Meanwhile = async () =>
        {
            link.Answers = hosts.HostOf(w.B);
            AssertSetup((await hosts.HostOf(a2).CompleteRestore()).Step == RestoreStep.PrunedHistory, "the completion beside to stop the restore");
            before = await w.Replication(a2);
        };

        var completed = await hosts.HostOf(a2).CompleteRestore();

        var after = await w.Replication(a2);
        if (answer == "gone back")
        {
            Assert.Equal((RestoreStep.GoneBack, SiteMode.GoneBack), (completed.Step, after.Mode));
            return;
        }

        Assert.Equal((RestoreStep.PrunedHistory, null), (completed.Step, completed.Refusal));
        Assert.Null(after.IncarnationOf(h.Incarnation!.Value));
        Assert.Equal(before, after);
        Assert.Equal((true, answer == "a refusal"), await RefusedCompletionTests.HeldOfTheLastAnswer(w, a2, w.B, AlertKind.DeregisteredByPeer));
    }

    // I-6: "A completion that found a mark standing, and so asked nobody, does not open the restore degraded where that mark is pending by its end: it answers that the restore replays." B#2
    // answers a handshake between the beginning of the completion and its transaction. The next completion finds the mark pending, asks, is not answered, and opens it degraded.
    [RuleFact("I-6")]
    public async Task I6_a_completion_that_asked_nobody_does_not_open_a_restore_degraded_whose_mark_is_pending_by_its_end()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var h = await OlderInstanceGivesNoMarkModelTests.TwoInstancesOfB(w, knownToA: false);
        await w.Heal(w.A, w.B);
        var a2 = await OlderInstanceGivesNoMarkModelTests.Restored(w, h.OfA, acknowledged: true);
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count != 0, "B#1 to give the mark");
        var link = new Link(h.Newer, (await w.Replication(a2)).Site) { Answers = hosts.HostOf(h.Newer) };
        var watch = hosts.Of(a2);
        watch.At(1, () => hosts.HostOf(a2).OpenPull(link).GetAwaiter().GetResult());

        var completed = await hosts.HostOf(a2).CompleteRestore();
        watch.StopsNowhere();

        Assert.Equal(1, link.Calls);
        Assert.Equal((RestoreStep.Replaying, null), (completed.Step, completed.Refusal));
        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        link.Answers = null;
        Assert.Equal(RestoreStep.OpenDegraded, (await hosts.HostOf(a2).CompleteRestore()).Step);
        Assert.Equal(2, link.Calls);
    }

    // I-6 (decision 148 (3)): the exception above is for a completion that asked nobody. One that asked, and was answered by B#1 alone, may open the restore degraded, though B#2 has answered a
    // handshake meanwhile, which shows B#1 to be the older instance: "the peer is then out of reach, and the operator has acknowledged that".
    [RuleTheory("I-6")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I6_a_completion_that_asked_opens_a_restore_degraded_though_the_newer_instance_answered_a_handshake_meanwhile(bool acknowledged)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var h = await OlderInstanceGivesNoMarkModelTests.TwoInstancesOfB(w, knownToA: false);
        var (a2, link) = await LinkedRestore(w, hosts, h.OfA, w.B, acknowledged);
        link.Meanwhile = async () =>
        {
            await w.Heal(a2, h.Newer);
            (await w.Handshake(a2, h.Newer)).AssertExchange(ExchangeResult.Completed);
        };
        var calls = link.Calls;

        var completed = await hosts.HostOf(a2).CompleteRestore();

        Assert.Equal(calls + 1, link.Calls);
        Assert.Equal((acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying, null), (completed.Step, completed.Refusal));
        Assert.Empty((await w.Replication(a2)).HighWaterMark);
    }

    // I-6, T-5: "A start of the service attempts an adoption as a completion does (T-5); where it finds the restore adopted meanwhile, the answer to its call counts as that to a completion's".
    // The adoption was refused for the clock. The start asks B; before it takes the answer, the clock is put right and a completion that reaches nobody adopts, its mark pending. The answer
    // to the start gives the mark, and the start opens nothing.
    [RuleFact("I-6", "T-5", "K-2")]
    public async Task I6_a_start_that_finds_the_restore_adopted_takes_its_answer_as_a_completion_does()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts, change: spec => spec with
        {
            Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "A" ? s with { OperatingSystemSynchronised = false } : s)),
        });
        var backup = await w.TakeBackup(w.A);
        var refused = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, WallClockOffset = TimeSpan.FromHours(1) });
        AssertSetup(refused is { Step: RestoreStep.Replaying, Incarnation: null, Refusal: not null }, $"the adoption to be refused ({refused.Step})");
        var a2 = refused.Instance;
        var host = hosts.HostOf(a2);
        await host.Stop();
        var beside = default(RestoreReport);
        var watch = hosts.Of(a2);
        watch.At(2, () =>
        {
            watch.WallClockShift = -TimeSpan.FromHours(1);
            w.Cut(a2, w.B).GetAwaiter().GetResult();
            beside = host.CompleteRestore().GetAwaiter().GetResult();
            AssertSetup(w.Replication(a2).GetAwaiter().GetResult().HighWaterMark.Count == 0, "the mark to be pending");
        });

        await host.Start();
        watch.StopsNowhere();

        AssertSetup(beside is { Step: RestoreStep.Replaying, Incarnation: not null, Refusal: null }, $"the completion beside to adopt ({beside?.Step}, {beside?.Refusal})");
        var after = await w.Replication(a2);
        Assert.Equal(beside!.Incarnation, after.CurrentIncarnation);
        Assert.NotEmpty(after.HighWaterMark);
        Assert.Equal((SiteMode.Maintenance, true), (after.Mode, after.RestoreStep is RestoreStep.Adopted or RestoreStep.Replaying));
    }

    /// <summary>What has gone on beside a completion by the time its call is answered, and who answers it.</summary>
    public enum Beside
    {
        /// <summary>Another completion took the mark, and the peer has then pruned a change below it that the restore lacks.</summary>
        PrunedBelowTheMark,

        /// <summary>The same, and the call was answered before the peer pruned.</summary>
        PrunedAfterTheAnswer,

        /// <summary>Another completion took the mark, and the restore received everything up to it. The peer has then written more, and pruned all.</summary>
        PrunedAboveTheMark,

        /// <summary>The same, and a third completion has opened the restore before the peer pruned.</summary>
        PrunedOnceOpen,

        /// <summary>The peer's current instance gave the mark to another completion. The older one, which has pruned what the restore lacks, answers.</summary>
        PrunedByTheOlderInstance,
    }

    // I-7 (decision 149): the check "is made at every handshake, and on the answer to a completion's call, also where that finds a mark standing (I-6)", for "a stream of which it has not yet
    // received the changes up to its mark". "What the peer has pruned above the mark stops nothing", nor does what an older instance of the peer has pruned, and an instance that is open
    // replays nothing. Two completions ask while the mark is pending. The one that is answered first takes it, and the other finds it standing. The answer that stops the restore teaches it
    // nothing (I-5), and leaves the mark as it was.
    [RuleTheory("I-7", "I-6")]
    [InlineData(Beside.PrunedBelowTheMark)]
    [InlineData(Beside.PrunedAfterTheAnswer)]
    [InlineData(Beside.PrunedAboveTheMark)]
    [InlineData(Beside.PrunedOnceOpen)]
    [InlineData(Beside.PrunedByTheOlderInstance)]
    public async Task I7_an_answer_that_finds_a_mark_standing_stops_the_restore_for_what_its_replay_still_needs(Beside beside)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var needed = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "needed", "Lacked by the backup"))).Last();
        SiteRef? newer = beside == Beside.PrunedByTheOlderInstance
            ? (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance
            : null;
        var (a2, link) = await LinkedRestore(w, hosts, backup, newer ?? w.B);
        var mark = (await w.Replication(a2)).HighWaterMark;
        async Task Goes()
        {
            Assert.Equal(RestoreStep.Replaying, (await hosts.HostOf(a2).CompleteRestore()).Step);
            mark = (await w.Replication(a2)).HighWaterMark;
            AssertSetup(mark.TryGetValue(needed.Coordinates.Stream, out var asked) && asked >= needed.Coordinates.Sequence, "the completion beside to take a mark that asks for the project");
            if (beside is Beside.PrunedAboveTheMark or Beside.PrunedOnceOpen)
            {
                AssertSetup((await hosts.HostOf(a2).PullEverything(link)).Delivered.Any(d => d.Change == needed), "the restore to receive the project");
                if (beside == Beside.PrunedOnceOpen)
                {
                    AssertSetup((await hosts.HostOf(a2).CompleteRestore()).Step == RestoreStep.Open, "a third completion to open the restore");
                }

                needed = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "above", "Above the mark"))).Last();
            }

            // K-4: the project that A lacks and the deregistration; and the project above the mark, where there is one: A has not asked again since it received the first.
            await OlderInstanceGivesNoMarkModelTests.AssertPrunesByAge(w, w.B, needed, beside is Beside.PrunedAboveTheMark or Beside.PrunedOnceOpen ? 3 : 2);
            link.Answers = hosts.HostOf(w.B);
        }

        if (beside == Beside.PrunedAfterTheAnswer)
        {
            link.Meanwhile = Goes;
        }
        else
        {
            link.Before = Goes;
        }

        var calls = link.Calls;

        var completed = await hosts.HostOf(a2).CompleteRestore();

        Assert.True(link.Calls >= calls + 2, "Both completions ask.");
        var after = await w.Replication(a2);
        Assert.Null(await w.StoredChange(a2, needed));
        Assert.Equal(mark, after.HighWaterMark);
        var expected = beside switch
        {
            Beside.PrunedBelowTheMark => RestoreStep.PrunedHistory,
            Beside.PrunedAboveTheMark or Beside.PrunedOnceOpen => RestoreStep.Open,
            _ => RestoreStep.Replaying,
        };
        Assert.Equal((expected, null), (completed.Step, completed.Refusal));
        Assert.Equal((expected, expected == RestoreStep.Open ? SiteMode.Open : SiteMode.Maintenance), (after.RestoreStep, after.Mode));
        Assert.Equal(expected == RestoreStep.PrunedHistory, (await w.Report(a2)).Alerts.Any(a => a.Kind == AlertKind.PrunedHistory && a.IsActive));
        if (expected == RestoreStep.PrunedHistory)
        {
            calls = link.Calls;
            Assert.Equal(RestoreStep.PrunedHistory, (await hosts.HostOf(a2).CompleteRestore()).Step);
            Assert.Equal(ExchangeResult.Unreachable, (await hosts.HostOf(a2).PullEverything(link)).Result);
            Assert.Equal(calls, link.Calls);
        }
    }

    // I-6, I-7 (decision 149): a restore opens degraded over a mark that stands and is not reached where only an older instance of its peer answers. B#2 gave the mark to a completion; B#1 has
    // brought A#2 the row of B's site and nothing more, and answered last. The restore has opened, and what B#2 has pruned since, below that mark, stops it no more: "a restore that has opened stays as it is".
    [RuleFact("I-7", "I-6")]
    public async Task I7_an_answer_that_finds_the_restore_opened_degraded_below_its_mark_does_not_stop_it()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider())
            .CreateAsync(WorldSpec.TwoSites with { RegisterPeers = false }, TestContext.Current.CancellationToken));
        var pruned = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "pruned", "Held by both instances of B"))).Last();
        var h = await OlderInstanceGivesNoMarkModelTests.TwoInstancesOfB(w, knownToA: false);
        var a2 = await OlderInstanceGivesNoMarkModelTests.Restored(w, h.OfA, acknowledged: true);
        var link = new Link(h.Newer, (await w.Replication(a2)).Site) { Answers = hosts.HostOf(w.B) };
        AssertSetup((await hosts.HostOf(a2).OpenPull(link)).Result == ExchangeResult.Completed && (await w.Replication(a2)).HighWaterMark.Count == 0, "the mark to be pending");
        var opened = default(ReplicationState);
        link.Before = async () =>
        {
            link.Answers = hosts.HostOf(h.Newer);
            await hosts.HostOf(a2).CompleteRestore();
            await w.Heal(a2, w.B);
            (await w.PullBatch(a2, w.B, pruned.Coordinates.Stream, 1)).AssertExchange(ExchangeResult.Completed);
            (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);
            await w.Cut(a2, w.B);
            AssertSetup((await hosts.HostOf(a2).CompleteRestore()).Step == RestoreStep.OpenDegraded, "the restore to open degraded");
            opened = await w.Replication(a2);
            AssertSetup(
                opened.HighWaterMark[pruned.Coordinates.Stream] >= pruned.Coordinates.Sequence && opened.CursorOf(pruned.Coordinates.Stream)?.Received < pruned.Coordinates.Sequence,
                "the mark to stand, and not to be reached");

            // K-4: A has asked B#2 for nothing: of B#1's stream the three changes of its adoption and the project, and of B#2's own the two of its adoption, the project and the deregistration.
            await OlderInstanceGivesNoMarkModelTests.AssertPrunesByAge(w, h.Newer, pruned, 8);
        };

        var completed = await hosts.HostOf(a2).CompleteRestore();

        Assert.Equal((RestoreStep.OpenDegraded, null), (completed.Step, completed.Refusal));
        var after = await w.Replication(a2);
        Assert.Equal((SiteMode.OpenDegraded, RestoreStep.OpenDegraded, opened!.HighWaterMark), (after.Mode, after.RestoreStep, after.HighWaterMark));
    }

    // I-6 (decision 149): what holds of a completion's answer holds of that of a start that finds the restore adopted, "here as in I-5, I-7, I-10, K-2 and K-4". The adoption was refused for the
    // clock, and B has then pruned what the backup lacks, which its answer to the start says. Before the start takes that answer, the clock is put right and a completion adopts on an answer
    // that B gave before it pruned, and takes its mark.
    [RuleFact("I-6", "I-7", "T-5")]
    public async Task I7_a_start_that_finds_the_restore_adopted_with_its_mark_makes_the_check_on_its_answer()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts, change: spec => spec with
        {
            Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "A" ? s with { OperatingSystemSynchronised = false } : s)),
        });
        var backup = await w.TakeBackup(w.A);
        var needed = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "needed", "Lacked by the backup"))).Last();
        var refused = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, WallClockOffset = TimeSpan.FromHours(1) });
        AssertSetup(refused is { Step: RestoreStep.Replaying, Incarnation: null, Refusal: not null }, $"the adoption to be refused ({refused.Step})");
        var a2 = refused.Instance;
        var host = hosts.HostOf(a2);
        var unpruned = await w.TakeBackup(w.B);
        await OlderInstanceGivesNoMarkModelTests.AssertPrunesByAge(w, w.B, needed, 2);
        await host.Stop();
        var beside = default(RestoreReport);
        var watch = hosts.Of(a2);
        watch.At(2, () =>
        {
            watch.WallClockShift = -TimeSpan.FromHours(1);
            w.PutBack(unpruned).GetAwaiter().GetResult();
            beside = host.CompleteRestore().GetAwaiter().GetResult();
        });

        await host.Start();
        watch.StopsNowhere();

        AssertSetup(beside is { Step: RestoreStep.Replaying, Incarnation: not null, Refusal: null }, $"the completion beside to adopt ({beside?.Step}, {beside?.Refusal})");
        var after = await w.Replication(a2);
        AssertSetup(after.HighWaterMark.TryGetValue(needed.Coordinates.Stream, out var mark) && mark >= needed.Coordinates.Sequence, "the completion beside to take the mark");
        Assert.Equal((RestoreStep.PrunedHistory, SiteMode.Maintenance), (after.RestoreStep, after.Mode));
        (await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>The way from a restore to its peer: whichever host answers at the moment, or none; and what goes on beside between the next answer and its arrival.</summary>
    internal sealed class Link(SiteRef peer, SiteId caller) : IPeerChannel
    {
        public SiteRef Peer => peer;

        public ISiteHost? Answers { get; set; }

        public Func<Task>? Meanwhile { get; set; }

        /// <summary>What goes on beside before the next request is answered.</summary>
        public Func<Task>? Before { get; set; }

        public int Calls { get; private set; }

        public async Task<ExchangeMessage?> Send(ExchangeMessage request)
        {
            Calls++;
            var before = Before;
            Before = null;
            await (before?.Invoke() ?? Task.CompletedTask);
            var answer = Answers is { } host ? await host.Respond(caller, request) : null;
            var meanwhile = Meanwhile;
            Meanwhile = null;
            await (meanwhile?.Invoke() ?? Task.CompletedTask);
            return answer;
        }
    }

    private static async Task<SpecWorld> World(JudgingInPartsModelTests.WatchedHosts hosts, Func<WorldSpec, WorldSpec>? change = null)
    {
        var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider())
            .CreateAsync((change ?? (s => s))(WorldSpec.TwoSites), TestContext.Current.CancellationToken));
        await w.Settle();
        return w;
    }

    /// <summary>A#2 restored with its mark pending, and then a handshake alone with <paramref name="peer"/> over a link that its completions use from then on.</summary>
    private static async Task<(SiteRef A, Link Link)> LinkedRestore(SpecWorld w, JudgingInPartsModelTests.WatchedHosts hosts, BackupRef backup, SiteRef peer, bool acknowledged = false)
    {
        var a2 = await OlderInstanceGivesNoMarkModelTests.Restored(w, backup, acknowledged);
        var link = new Link(peer, (await w.Replication(a2)).Site) { Answers = hosts.HostOf(peer) };
        AssertSetup((await hosts.HostOf(a2).OpenPull(link)).Result == ExchangeResult.Completed, "the peer to answer a handshake");
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count == 0, "the mark to be pending");
        return (a2, link);
    }
}
