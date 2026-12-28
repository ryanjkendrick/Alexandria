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
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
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

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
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

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>The way from a restore to its peer: whichever host answers at the moment, or none; and what goes on beside between the next answer and its arrival.</summary>
    internal sealed class Link(SiteRef peer, SiteId caller) : IPeerChannel
    {
        public SiteRef Peer => peer;

        public ISiteHost? Answers { get; set; }

        public Func<Task>? Meanwhile { get; set; }

        public int Calls { get; private set; }

        public async Task<ExchangeMessage?> Send(ExchangeMessage request)
        {
            Calls++;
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
