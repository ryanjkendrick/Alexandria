using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.RefusedCompletionTests;

namespace Alexandria.Replication.Tests.Model;

// What an instance keeps of its peer's last answer to a read-only incarnation call (K-4, decision 142): the fence of a refusal as deregistered, its alert, and the alert of a refusal
// as not registered. They run on the model alone, whichever implementation the run selects.
public sealed class LastAnswerModelTests
{
    /// <summary>What becomes of one call.</summary>
    public enum Call
    {
        Silent,
        Answered,
        Refused,
    }

    // K-4: "One whose call is answered ends the alert, whatever becomes of the restore, and leaves the fence", and "the last answer its rows hold is the last it has". The adoption of a
    // restore of A is refused for the clock at the load and at a second attempt, and passes at a third, whose call finds no peer. The loaded rows hold a refusal or none, and
    // each of the first two calls is refused, answered or neither. The attempt that passes is a completion's or that of a start of the service (T-5). The fence stands where any call was
    // refused, and the alert where the last that said anything was.
    [RuleTheory("K-4", "T-5", "I-6")]
    [InlineData(Call.Silent)]
    [InlineData(Call.Answered)]
    [InlineData(Call.Refused)]
    public async Task K4_a_refused_adoption_keeps_the_fence_of_any_refusal_and_the_alert_of_the_last_answer(Call atTheLoad)
    {
        foreach (var held in new[] { false, true })
        {
            foreach (var again in Enum.GetValues<Call>())
            {
                foreach (var byAStart in new[] { false, true })
                {
                    await using var w = await ModelWorld(spec => spec with
                    {
                        Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "A" ? s with { OperatingSystemSynchronised = false } : s)),
                    });
                    await w.Settle();
                    var deregistered = false;
                    if (held)
                    {
                        await Prepare(w.A, Call.Refused);
                        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
                    }

                    var backup = await w.TakeBackup(w.A);
                    await w.Elapse(TimeSpan.FromHours(2));
                    await Prepare(w.A, atTheLoad);
                    var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true, WallClockOffset = TimeSpan.FromMinutes(5) });
                    AssertSetup(restored is { Step: RestoreStep.Replaying, Incarnation: null }, $"the adoption to be refused ({restored.Step})");
                    var a2 = restored.Instance;
                    await Prepare(a2, again);
                    var refusedAgain = await w.Act(new CompleteRestore(a2));
                    AssertSetup(refusedAgain is { Step: RestoreStep.Replaying, Incarnation: null }, $"the adoption to be refused again ({refusedAgain.Step})");
                    await Prepare(a2, Call.Silent);
                    await w.Clock(a2, new ClockStep.SetOperatingSystemSynchronised(true));

                    if (byAStart)
                    {
                        await w.StopInstance(a2);
                        await w.StartInstance(a2);
                        AssertSetup((await w.Replication(a2)).RestoreStep == RestoreStep.Adopted, "the start to adopt");
                    }

                    Assert.Equal(RestoreStep.OpenDegraded, (await w.Act(new CompleteRestore(a2))).Step);
                    var said = new[] { held ? Call.Refused : Call.Silent, atTheLoad, again }.Where(c => c != Call.Silent).ToList();
                    var alert = (await w.Report(a2)).Alerts.Any(a => a.IsActive && a.Kind == AlertKind.DeregisteredByPeer);
                    Assert.Equal(
                        (held, again, byAStart, said.Contains(Call.Refused), said.Count != 0 && said[^1] == Call.Refused),
                        (held, again, byAStart, (await w.Replication(a2)).ReadOnly == ReadOnlyReason.DeregisteredByPeer, alert));

                    async Task Prepare(SiteRef instance, Call call)
                    {
                        if (call == Call.Silent)
                        {
                            await w.Cut(instance, w.B);
                            return;
                        }

                        if (deregistered != (call == Call.Refused))
                        {
                            deregistered = !deregistered;
                            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, deregistered ? PeerAction.Deregister : PeerAction.Register));
                        }

                        await w.Heal(instance, w.B);
                    }
                }
            }
        }
    }

    // The same of the load of a seed: "a seed load or a restore whose read-only incarnation call meets this refusal ... is fenced by the refusal from the moment it opens", whether the
    // load adopts or its adoption is refused and a completion that finds no peer adopts.
    [RuleTheory("K-4", "I-6", "T-5")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task K4_a_seed_whose_load_is_refused_opens_fenced_with_the_alert(bool adoptionRefused)
    {
        await using var w = await ModelWorld(spec => spec with
        {
            Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "B" ? s with { OperatingSystemSynchronised = false } : s)),
        });
        await w.Settle();
        var seed = await w.ExportSeed(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var load = await w.Act(new SeedSite(seed, w.B) { StopBeforeReplay = true, WallClockOffset = adoptionRefused ? TimeSpan.FromHours(1) : TimeSpan.Zero });
        Assert.Equal(adoptionRefused ? (RestoreStep.Replaying, false) : (RestoreStep.Adopted, true), (load.Step, load.Incarnation is not null));
        await w.Cut(load.Instance, w.A);
        await w.Clock(load.Instance, new ClockStep.SetOperatingSystemSynchronised(true));

        Assert.Equal((RestoreStep.Open, null), await Completed(w, load.Instance));

        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(load.Instance)).ReadOnly);
        (await w.Report(load.Instance)).AssertAlertActive(AlertKind.DeregisteredByPeer);
    }

    // The same where the answer shows a higher incarnation of the site, so that the completion adopts afresh (I-6), and the guard refuses that: the mark stays pending, and the answer
    // is recorded all the same, since it is a completion's and not an enabling's.
    [RuleFact("K-4", "I-6", "T-5")]
    public async Task K4_a_completion_whose_adoption_afresh_is_refused_ends_the_alert_and_keeps_the_fence()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var a2 = await PendingWithALaterInstanceAtThePeer(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Heal(a2, w.B);
        Assert.Equal((RestoreStep.Replaying, null), await Completed(w, a2));
        Assert.Equal((true, true), await HeldOfTheLastAnswer(w, a2, w.B));
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        await w.Clock(a2, new ClockStep.JumpWallClock(TimeSpan.FromHours(1)));

        Assert.Equal((RestoreStep.Replaying, ReadOnlyReason.ClockJumped), await Completed(w, a2));

        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        await w.Clock(a2, new ClockStep.JumpWallClock(TimeSpan.FromHours(-1)));
        Assert.Equal((true, false), await HeldOfTheLastAnswer(w, a2, w.B));
    }

    // K-4: "one of a restore that has learned in its replay that it is retired still asks while its mark is pending, and a refusal is recorded beside the retirement".
    [RuleFact("K-4", "I-8", "I-6")]
    public async Task K4_a_completion_of_a_retired_restore_records_the_refusal_beside_the_retirement()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var a2 = await PendingWithALaterInstanceAtThePeer(w);
        await w.Heal(a2, w.B);
        await w.Pull(a2, w.B);
        AssertSetup((await w.Replication(a2)).ReadOnly == ReadOnlyReason.IncarnationRetired, "the restore to know that it is retired");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));

        Assert.Equal((RestoreStep.Replaying, ReadOnlyReason.IncarnationRetired), await Completed(w, a2));

        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(a2)).ReadOnly);
        Assert.Equal((true, true), await HeldOfTheLastAnswer(w, a2, w.B));
    }

    // K-4: the alert of a refusal as not registered ends at "the answer to a read-only incarnation call included", where the peer's current incarnation gives it: at the load of a
    // restore, and at a completion or an enabling that finds that the instance has gone back.
    [RuleTheory("K-4", "I-10")]
    [InlineData("a load")]
    [InlineData("a completion that finds that it has gone back")]
    [InlineData("an enabling that finds that it has gone back")]
    public async Task K4_an_answered_call_ends_the_alert_that_the_peer_has_not_registered_the_site_whatever_it_shows(string call)
    {
        await using var w = await ModelWorld(spec => spec with { RegisterPeers = false });
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.NotRegistered);
        var backup = await w.TakeBackup(w.B);
        if (call != "a load")
        {
            await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "seen"));
            (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
            await w.PutBack(backup);
            await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "since"));
            backup = await w.TakeBackup(w.B);
        }

        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        if (call == "a load")
        {
            await w.Heal(w.A, w.B);
        }

        var completes = call.StartsWith("a completion", StringComparison.Ordinal);
        var restored = (await w.Restore(new RestoreBackup(backup) { Rejoin = completes, StopBeforeReplay = completes })).Instance;
        if (call == "a load")
        {
            (await w.Report(restored)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);
            return;
        }

        (await w.Report(restored)).AssertAlertActive(AlertKind.PeerNotRegistered);
        await w.Heal(restored, w.A);

        Assert.Equal(RestoreStep.GoneBack, (completes ? await w.Act(new CompleteRestore(restored)) : await w.Act(new EnableReplication(restored))).Step);

        (await w.Report(restored)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);
    }

    // K-4, I-10 (decision 143): an instance that stops as gone back ends its alert of a refusal as it stops, "whichever instance of the peer showed it". B, opened isolated, has written;
    // an older instance of A has received that, once B was enabled, and B was then put back to before it wrote. The next enabling, which the older instance answers, shows it.
    // That answer is credited with nothing, and does not end the alert of itself.
    [RuleFact("K-4", "I-10", "K-1")]
    public async Task K4_an_enabling_that_an_older_instance_of_the_peer_stops_as_gone_back_ends_the_alert_that_the_peer_has_not_registered_the_site()
    {
        await using var w = await ModelWorld(spec => spec with { RegisterPeers = false });
        var later = await LaterInstanceThatHasNotRegisteredB(w);
        (await w.Pull(w.B, later)).AssertExchange(ExchangeResult.NotRegistered);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var backup = await w.TakeBackup(w.B);
        await w.Cut(later, w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup))).Instance;
        var copy = await w.TakeBackup(b2);
        await w.ActAssertCommitted(new CreateLabel(b2, w.Admin, "seen"));
        await w.ActAssertCommitted(new ConfigurePeer(later, w.Admin, w.B, PeerAction.Register));
        await w.Heal(later, b2);
        AssertSetup((await w.Act(new EnableReplication(b2))).Step == RestoreStep.Open, "the first enabling to open B, answered by the current instance of A");
        await w.StopInstance(later);
        await w.Heal(w.A, b2);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(copy);
        (await w.Report(b2)).AssertAlertActive(AlertKind.PeerNotRegistered);

        Assert.Equal(RestoreStep.GoneBack, (await w.Act(new EnableReplication(b2))).Step);

        var report = await w.Report(b2);
        report.AssertAlertActive(AlertKind.GoneBack);
        report.AssertNoActiveAlert(AlertKind.PeerNotRegistered);
    }

    // The same where the stop comes at a request for changes, after the handshake: this site's own, or the peer's. The one that answers holds another change than the one the other asks
    // from. The alert ends, of either refusal; of the two the fence stands.
    [RuleTheory("K-4", "I-10")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task K4_a_request_for_changes_that_shows_a_site_that_it_has_gone_back_ends_the_alert_of_either_refusal(bool theSiteAsks, bool deregistered)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider())
            .CreateAsync(WorldSpec.TwoSites with { RegisterPeers = deregistered }, TestContext.Current.CancellationToken));
        await w.Settle();
        if (!deregistered)
        {
            (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.NotRegistered);
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        }

        var copy = await w.TakeBackup(w.B);
        var seen = Assert.Single((await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "seen"))).Changes);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(copy);
        var since = Assert.Single((await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "since"))).Changes);
        AssertSetup(since.Coordinates == seen.Coordinates, "B to have given another change the coordinates of the one that A has");
        if (deregistered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
            (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        }

        var alert = deregistered ? AlertKind.DeregisteredByPeer : AlertKind.PeerNotRegistered;
        (await w.Report(w.B)).AssertAlertActive(alert);
        var (puller, responder) = theSiteAsks ? (w.B, w.A) : (w.A, w.B);

        var outcome = await hosts.HostOf(puller).PullChanges(
            new JudgingInPartsModelTests.Channel(hosts.HostOf(responder), (await w.Replication(puller)).Site, responder), new StreamFetch(seen.Coordinates.Stream, new Sequence(seen.Coordinates.Sequence.Value + 1)));

        Assert.Equal(theSiteAsks ? ExchangeResult.GoneBack : ExchangeResult.Unreachable, outcome.Result);
        var report = await w.Report(w.B);
        report.AssertAlertActive(AlertKind.GoneBack);
        report.AssertNoActiveAlert(alert);
        Assert.Equal((deregistered, false), await HeldOfTheLastAnswer(w, w.B, w.A, alert));
    }

    // And an older instance of the peer, answering a completion, "says nothing of whether the current one has registered this site": its answer ends the alert of the refusal as
    // deregistered, which any answer does, and leaves the other.
    // Decision 146 (1) changed the set-up: that the older instance has answered was read off the mark, which it does not give any more; its answers are counted.
    [RuleFact("K-4", "K-1", "I-10")]
    public async Task K4_a_completion_that_only_an_older_instance_of_the_peer_answers_leaves_the_alert_that_the_peer_has_not_registered_the_site()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider())
            .CreateAsync(WorldSpec.TwoSites with { RegisterPeers = false }, TestContext.Current.CancellationToken));
        var later = await LaterInstanceThatHasNotRegisteredB(w);
        (await w.Pull(w.B, later)).AssertExchange(ExchangeResult.NotRegistered);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var backup = await w.TakeBackup(w.B);
        await w.StopInstance(later);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"the restore to adopt ({restored.Step})");
        await w.Heal(w.A, restored.Instance);
        var answers = 0;
        await hosts.HostOf(restored.Instance).OpenPull(new JudgingInPartsModelTests.Channel(hosts.HostOf(w.A), (await w.Replication(restored.Instance)).Site, w.A)
        {
            Meanwhile = () =>
            {
                answers++;
                return Task.CompletedTask;
            },
        }); // from here the instance's link is to this one.
        AssertSetup(answers == 1 && (await w.Replication(restored.Instance)).HighWaterMark.Count == 0, "the mark to be pending still");

        await w.Act(new CompleteRestore(restored.Instance));

        AssertSetup(answers == 2, "the older instance to have answered the completion");
        Assert.Empty((await w.Replication(restored.Instance)).HighWaterMark);
        Assert.True((await HeldOfTheLastAnswer(w, restored.Instance, w.A, AlertKind.PeerNotRegistered)).Alert);
    }

    // K-4: "A restore that takes no answer from its peer keeps what its loaded rows hold of the peer's last answer". The rows are those of an instance whose own adoption was refused, and
    // whose load was refused as deregistered. The restore of them is another load: it adopts, and opens as any does, with nothing left to attempt again.
    [RuleFact("K-4", "I-6", "T-5")]
    public async Task K4_a_restore_of_a_backup_of_an_instance_that_never_adopted_is_a_load_of_its_own_and_keeps_what_its_peer_last_answered()
    {
        await using var w = await ModelWorld(spec => spec with
        {
            Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "A" ? s with { OperatingSystemSynchronised = false } : s)),
        });
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var refused = await w.Restore(new RestoreBackup(backup) { Rejoin = true, WallClockOffset = TimeSpan.FromHours(1) });
        AssertSetup(refused is { Step: RestoreStep.Replaying, Incarnation: null }, $"the adoption to be refused ({refused.Step})");
        var ofTheRefused = await w.TakeBackup(refused.Instance);
        await w.Cut(refused.Instance, w.B);

        var second = await w.Restore(new RestoreBackup(ofTheRefused) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = true, WallClockOffset = TimeSpan.Zero });

        Assert.Equal(RestoreStep.Adopted, second.Step);
        Assert.Equal((RestoreStep.OpenDegraded, null), await Completed(w, second.Instance));
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(second.Instance)).ReadOnly);
        (await w.Report(second.Instance)).AssertAlertActive(AlertKind.DeregisteredByPeer);
    }

    // K-4 (decision 143): the report of an enabling says whether its peer was out of reach or refused it as not registered, which leave the instance alike. An instance that has gone back
    // takes part in no exchange, and is as one out of reach (I-10). Of a call that is answered, or refused as deregistered, which the alert tells, and of an enabling refused for
    // something else, the report says nothing.
    [RuleTheory("K-4", "I-6", "I-10")]
    [InlineData("cut", RestoreStep.OpenIsolated, ExchangeResult.Unreachable)]
    [InlineData("stopped", RestoreStep.OpenIsolated, ExchangeResult.Unreachable)]
    [InlineData("gone back", RestoreStep.OpenIsolated, ExchangeResult.Unreachable)]
    [InlineData("not registered", RestoreStep.OpenIsolated, ExchangeResult.NotRegistered)]
    [InlineData("deregistered", RestoreStep.OpenIsolated, null)]
    [InlineData("answers", RestoreStep.Adopted, null)]
    [InlineData("not isolated", RestoreStep.Open, null)]
    public async Task K4_the_report_of_an_enabling_says_what_kept_its_peer_from_answering(string peer, RestoreStep step, ExchangeResult? said)
    {
        await using var w = await ModelWorld(spec => spec with { RegisterPeers = peer != "not registered" });
        await w.Settle();
        if (peer == "gone back")
        {
            var copy = await w.TakeBackup(w.A);
            await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "lost"));
            (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
            await w.PutBack(copy);
            (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.GoneBack);
        }

        var backup = await w.TakeBackup(w.B);
        var isolated = peer == "not isolated" ? w.B : (await w.Restore(new RestoreBackup(backup))).Instance;
        switch (peer)
        {
            case "cut" or "not isolated":
                await w.Cut(w.A, isolated);
                break;
            case "stopped":
                await w.StopInstance(w.A);
                break;
            case "deregistered":
                await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
                break;
        }

        var report = await w.Act(new EnableReplication(isolated) { StopBeforeReplay = true });

        Assert.Equal((step, said), (report.Step, report.PeerCall));
        Assert.Equal(peer == "not isolated" ? RefusalKind.Invalid : null, report.Refusal?.Kind);
    }

    private static async Task<(RestoreStep Step, ReadOnlyReason? Refused)> Completed(SpecWorld w, SiteRef instance)
    {
        var report = await w.Act(new CompleteRestore(instance));
        return (report.Step, report.Refusal?.ReadOnlyReason);
    }

    /// <summary>A restore of A whose mark is pending, out of reach of B, which holds a later instance of A's as the current one.</summary>
    private static async Task<SiteRef> PendingWithALaterInstanceAtThePeer(SpecWorld w)
    {
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var pending = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(pending.Step == RestoreStep.Adopted, $"the restore to adopt ({pending.Step})");
        await w.Elapse(TimeSpan.FromSeconds(1));
        var later = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true, ReplaceInstance = false });
        AssertSetup(later.Step == RestoreStep.OpenDegraded, $"the later instance to open degraded ({later.Step})");
        await w.Heal(later.Instance, w.B);
        await w.Pull(w.B, later.Instance);
        await w.StopInstance(later.Instance);
        return pending.Instance;
    }

    /// <summary>An instance of A restored beside the one that runs, which B has heard of, put back to before B's answer had made it register B.</summary>
    private static async Task<SiteRef> LaterInstanceThatHasNotRegisteredB(SpecWorld w)
    {
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the later instance to open degraded ({restored.Step})");
        var unregistered = await w.TakeBackup(restored.Instance);
        await w.Heal(restored.Instance, w.B);
        await w.Pull(restored.Instance, w.B);
        await w.PutBack(unregistered);
        return restored.Instance;
    }

    private static async Task<SpecWorld> ModelWorld(Func<WorldSpec, WorldSpec>? change = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync((change ?? (s => s))(WorldSpec.TwoSites), TestContext.Current.CancellationToken));
}
