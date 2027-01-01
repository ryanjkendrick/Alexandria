using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the fifteenth round of the fuzzer of P0-17 showed wrong, or that its rulings asked to be checked, one test for each, through the contract. Each
// runs against whichever implementation the run selects. The trace each stands for is named at each test.
public sealed class FuzzRoundFifteenModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);

    private static readonly TimeSpan Jump = TimeSpan.FromHours(1);

    // ---- M15, q-l62g: I-9, K-2, the contract on RunJob ----------------------------------------------------------------------------

    // B serves a space and publishes two generations of its own page, so that the newer has no vectors and the older lost to it. B is backed up, and the backup is restored
    // into an instance that adopts no incarnation: its adoption is refused (as uncorroborated here; the trace's was refused as the logical counter could not stamp), or the
    // restore stops at the pruned-history check. Ninety-one days later each job runs there. An instance that has adopted no incarnation runs no job: the action does nothing,
    // and its report is that of a job that found nothing, every list empty (the contract on RunJob). The model queued the page's revision for local embedding there, and
    // collected the older generation's chunks.
    [RuleTheory("I-9", "K-2", "G-6", "G-7")]
    [InlineData("at its adoption", SiteJob.Retention)]
    [InlineData("at its adoption", SiteJob.ChangeLogPruning)]
    [InlineData("at its adoption", SiteJob.ChunkCollection)]
    [InlineData("at its adoption", SiteJob.EmbeddingReconciler)]
    [InlineData("by the pruned-history check", SiteJob.Retention)]
    [InlineData("by the pruned-history check", SiteJob.ChangeLogPruning)]
    [InlineData("by the pruned-history check", SiteJob.ChunkCollection)]
    [InlineData("by the pruned-history check", SiteJob.EmbeddingReconciler)]
    public async Task M15_an_instance_that_has_adopted_no_incarnation_runs_no_job(string refused, SiteJob job)
    {
        await using var w = await WorldWithUnsynchronisedB();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g52", "shape 52"))).Value;
        await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"), 1, 1);
        await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1);
        await w.Settle();
        var instance = await LoadRefused(w, await w.TakeBackup(w.B), refused, rejoin: true);
        await w.Elapse(NinetyOneDays);
        var derived = await w.Derived(instance);
        var logged = (await w.Log(instance)).Changes.Count;
        var removed = (await w.Removals(instance)).Count;

        var report = await w.RunJob(instance, job);

        Assert.Equal(job, report.Job);
        Assert.Empty(report.PurgesIssued);
        Assert.Empty(report.ChangesPruned);
        Assert.Empty(report.GenerationsCollected);
        Assert.Empty(report.VectorsRemoved);
        Assert.Empty(report.QueuedForLocalEmbedding);
        Assert.Equal(derived, await w.Derived(instance));
        Assert.Equal(logged, (await w.Log(instance)).Changes.Count);
        Assert.Equal(removed, (await w.Removals(instance)).Count);
    }

    // ---- M16, sh-enable-not-adopted: the contract on RestoreReport.Incarnation, I-9 ------------------------------------------------------

    // B is backed up and the backup is restored into an instance that adopts no incarnation: an isolated restore whose adoption is refused (the shape's was refused as the
    // logical counter could not stamp; here as uncorroborated), or a restore refused by the pruned-history check. `replication enable` there is refused as invalid, or reports
    // the step of pruned history without a refusal (K-2, decision 165), and its report names no incarnation: the incarnation a report names is the one adopted, once adoption is done (the contract), and this instance adopted none. A completion
    // reports none either. The model's refused enable named the incarnation of the old instance, which the backup's rows hold as the site's current one.
    [RuleTheory("I-9", "T-5", "I-7")]
    [InlineData("at its adoption")]
    [InlineData("by the pruned-history check")]
    public async Task M16_a_refused_enable_at_an_instance_that_has_adopted_no_incarnation_names_none(string refused)
    {
        await using var w = await WorldWithUnsynchronisedB();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var instance = await LoadRefused(w, await w.TakeBackup(w.B), refused, rejoin: false);

        var enabled = await w.Act(new EnableReplication(instance));

        AssertSetup(enabled.Refusal?.Kind == (enabled.Step == RestoreStep.PrunedHistory ? null : RefusalKind.Invalid), "the enable to be refused as invalid, or to answer that the restore has stopped");
        AssertSetup(enabled.Step == RestoreStep.PrunedHistory == (refused == "by the pruned-history check"), $"the step of where the instance was refused ({enabled.Step})");
        Assert.Null(enabled.Incarnation);
        Assert.Null((await w.Act(new CompleteRestore(instance))).Incarnation);
    }

    // ---- M17, q-s268 and P3: T-6, I-8, K-4 --------------------------------------------------------------------------------------------

    // A runs an hour ahead; B holds A's update deferred for skew (T-4) and is backed up holding it. The backup is restored into an instance stopped in its replay, which
    // adopted its incarnation and is in maintenance. T-6 lets the override run there, and that permission lifts the refusal of maintenance and no other: an instance that would
    // refuse a write for another cause were it open refuses the override for that cause while it replays (decision 63). Here the cause is the refusal as deregistered (K-4),
    // met by the replay's pull (the trace), or by the load's read-only incarnation call, which fences the load from the moment it opens. The override is refused read-only,
    // deregistered by the peer; it passes nothing and writes no audit event. The model refused it so before this round.
    [RuleTheory("T-6", "K-4", "I-9")]
    [InlineData("met by the replay's pull")]
    [InlineData("met by the load's incarnation call")]
    public async Task M17_the_override_at_a_replaying_instance_is_refused_as_deregistered_by_the_peer(string met)
    {
        await using var w = await SpecWorld.TwoSites();
        var (backup, deferred) = await BackupHoldingADeferredChange(w);
        if (met == "met by the load's incarnation call")
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        }

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.Adopted && restored.Refusal is null, "the restore to adopt and stop before its replay");
        var b2 = restored.Instance;
        if (met == "met by the replay's pull")
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
            (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        }

        (await w.Replication(b2)).AssertBufferHolds(deferred, BufferReason.ClockSkew);

        (await w.Act(new AcceptSkew(b2, w.Admin, w.A))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);

        await AssertNothingAccepted(w, b2, deferred);
    }

    // The same backup, holding A's update deferred for skew, is restored twice without replacing (I-5), a second apart, each stopped before its replay. B#3 makes itself known
    // to A in a handshake; B#2's handshake then shows its incarnation retired, and B#2 is fenced (I-8): "a restored or seeded instance that learns during its replay that its
    // incarnation is retired does not open: it is fenced". Retired and fenced under I-8 are one state at an instance that replays. The override at B#2 is refused for that
    // cause, read-only as its incarnation is retired, and passes nothing. The model refused it so before this round.
    [RuleFact("T-6", "I-8", "I-5")]
    public async Task M17_the_override_at_a_replaying_instance_whose_incarnation_is_retired_is_refused_as_retired()
    {
        await using var w = await SpecWorld.TwoSites();
        var (backup, deferred) = await BackupHoldingADeferredChange(w);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false })).Instance;
        await w.Elapse(TimeSpan.FromSeconds(1));
        var b3 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false })).Instance;
        (await w.Handshake(b3, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Handshake(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Report(b2)).Alerts.Any(a => a.Kind == AlertKind.SelfFenced && a.IsActive), "B#2 to learn in its replay that its incarnation is retired, and fence itself");
        (await w.Replication(b2)).AssertBufferHolds(deferred, BufferReason.ClockSkew);

        (await w.Act(new AcceptSkew(b2, w.Admin, w.A))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.IncarnationRetired);

        await AssertNothingAccepted(w, b2, deferred);
    }

    // ---- M18, sh-enable-not-adopted (convergence): I-9 -------------------------------------------------------------------------------

    // B is backed up and restored into an instance that adopts no incarnation: its adoption is refused as uncorroborated, or the restore stops at the pruned-history check.
    // The link to A is up and A writes after the backup. "Until it has adopted an incarnation it ... takes part in no exchange, so that whatever calls it or delivers to it
    // finds it out of reach; so does an instance refused by the pruned-history check" (I-9): its pull, a pull from it and a forged delivery to it are all out of reach, and
    // nothing reaches its log. The model kept exchanges from the instance the check stopped and not from one whose adoption was refused: that one completed a pull and
    // applied what it brought, and took a forged change. As a responder it is in maintenance, which the engine keeps out of reach, so that direction passed before.
    [RuleTheory("I-9", "K-2")]
    [InlineData("at its adoption", "its pull")]
    [InlineData("at its adoption", "a pull from it")]
    [InlineData("at its adoption", "a forged delivery")]
    [InlineData("by the pruned-history check", "its pull")]
    [InlineData("by the pruned-history check", "a pull from it")]
    [InlineData("by the pruned-history check", "a forged delivery")]
    public async Task M18_an_instance_that_has_adopted_no_incarnation_takes_part_in_no_exchange(string refused, string exchange)
    {
        await using var w = await WorldWithUnsynchronisedB();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var instance = await LoadRefused(w, await w.TakeBackup(w.B), refused, rejoin: true);
        await w.Heal(w.A, instance);
        var after = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After"))).Changes.Single();
        var logged = (await w.Log(instance)).Changes.Count;

        var report = exchange switch
        {
            "its pull" => await w.Pull(instance, w.A),
            "a pull from it" => await w.Pull(w.A, instance),
            _ => await w.DeliverForged(instance, after, new Forgery.OtherCoordinates()),
        };

        Assert.Equal(ExchangeResult.Unreachable, report.Result);
        Assert.Empty(report.Delivered);
        Assert.Equal(logged, (await w.Log(instance)).Changes.Count);
    }

    // ---- M19 and the report of an enable: the contract on EnableReplication, T-5, I-6 ---------------------------------------------------

    // B's backup is restored isolated (B#2) and, a second later, rejoining (B#3), keeping the old instance; B#3 makes itself known to A. B#2's wall clock then jumps an hour
    // ahead. `replication enable` at B#2 finds at A an incarnation of B adopted later than its own, so it adopts afresh (I-6); the guard refuses that adoption as it refuses a
    // write of a running site whose clock jumped (T-5, decision 64). "A refused enable changes nothing" (the contract on EnableReplication): B#2 stays opened isolated under
    // the incarnation it adopted, and its report names that step, the refusal and that incarnation. Once its clock is put right it writes as before, and a completion finds
    // it opened isolated, with nothing pending. The model left it in maintenance, refusing writes as not adopted, every later completion reported the refusal as
    // uncorroborated whatever refused it, and the enable's report named Replaying and no incarnation.
    [RuleFact("T-5", "I-6", "I-9")]
    public async Task M19_an_enable_whose_fresh_adoption_is_refused_changes_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        var b2 = await IsolatedInstanceWithALaterIncarnationOfItsSiteAtA(w);
        await w.Clock(b2.Instance, new ClockStep.JumpWallClock(Jump));

        var enabled = await w.Act(new EnableReplication(b2.Instance));

        AssertSetup(enabled.Refusal?.ReadOnlyReason == ReadOnlyReason.ClockJumped, $"the enable's fresh adoption to be refused as the clock jumped (the enable reported {enabled.Step}, refused {enabled.Refusal?.Kind} {enabled.Refusal?.ReadOnlyReason})");
        Assert.Equal(RefusalKind.ReadOnly, enabled.Refusal!.Kind);
        Assert.Equal(RestoreStep.OpenIsolated, enabled.Step);
        Assert.Equal(b2.Incarnation, enabled.Incarnation);
        var state = await w.Replication(b2.Instance);
        Assert.Equal(SiteMode.OpenIsolated, state.Mode);
        Assert.Equal(RestoreStep.OpenIsolated, state.RestoreStep);
        Assert.Equal(b2.Incarnation, state.CurrentIncarnation);
        await w.Clock(b2.Instance, new ClockStep.JumpWallClock(-Jump));
        await w.ActAssertCommitted(new CreateProject(b2.Instance, w.Admin, "p19", "Isolated"));
        var completed = await w.Act(new CompleteRestore(b2.Instance));
        Assert.Equal(RestoreStep.OpenIsolated, completed.Step);
        Assert.Null(completed.Refusal);
    }

    // ---- M20: T-5 (decision 64), I-6 ------------------------------------------------------------------------------------------------------

    // The same isolated instance B#2, whose machine does not report its clock synchronised; two hours later A's clock is an hour ahead. Its fresh adoption at the enable is
    // judged by the guard as a write of a running site is: B#2 has not restarted since its time was accepted, its clock has not jumped, and it adopts. The model judged it as
    // after a reboot, against the last HLC it held, found the peer's clock disagreeing and the flag off, and refused it as uncorroborated.
    [RuleFact("T-5", "I-6")]
    public async Task M20_an_enables_fresh_adoption_is_judged_by_the_guard_as_a_write_of_a_running_site()
    {
        await using var w = await WorldWithUnsynchronisedB();
        var b2 = await IsolatedInstanceWithALaterIncarnationOfItsSiteAtA(w);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Skew(w.A, Jump);

        var enabled = await w.Act(new EnableReplication(b2.Instance));

        Assert.Null(enabled.Refusal);
        Assert.NotNull(enabled.Incarnation);
        Assert.NotEqual(b2.Incarnation, enabled.Incarnation);
    }

    // ---- M21 (from P6): I-9, I-7, Semantics.cs ----------------------------------------------------------------------------------------------

    // B is restored rejoining and stopped before its replay; the check passes at its adoption. A then prunes, ninety-one days later, the changes it wrote after B's backup,
    // which B's old instance had acknowledged: B#2's next handshake shows the gap, and the restore stops at the pruned-history check, after its adoption (I-7). "An instance
    // refused by the pruned-history check ... refuses every write and takes part in no exchange" (Semantics.cs, I-9): its pull, a pull from it and a forged delivery find it
    // out of reach, and a write is refused, read-only in maintenance (it adopted an incarnation, so not as not adopted). The model kept exchanges from such an instance only
    // where the check had stopped it before its adoption: this one pulled, and took a forged change.
    [RuleTheory("I-9", "I-7")]
    [InlineData("its pull")]
    [InlineData("a pull from it")]
    [InlineData("a forged delivery")]
    [InlineData("a write")]
    public async Task M21_a_restore_stopped_by_the_pruned_history_check_after_its_adoption_takes_part_in_no_exchange(string what)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later1", "Later one"));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later2", "Later two"));
        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.Adopted && restored.Incarnation is not null, "the restore to adopt and stop before its replay");
        var b2 = restored.Instance;
        await w.Elapse(NinetyOneDays);
        AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "A to prune what B's old instance acknowledged");
        await w.Handshake(b2, w.A);
        AssertSetup((await w.Replication(b2)).RestoreStep == RestoreStep.PrunedHistory, "B#2's handshake to show the gap and stop the restore at the pruned-history check");
        var after = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After"))).Changes.Single();
        var logged = (await w.Log(b2)).Changes.Count;

        if (what == "a write")
        {
            (await w.Act(new CreateProject(b2, w.Admin, "p21", "Stopped"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.Maintenance);
        }
        else
        {
            var report = what switch
            {
                "its pull" => await w.Pull(b2, w.A),
                "a pull from it" => await w.Pull(w.A, b2),
                _ => await w.DeliverForged(b2, after, new Forgery.OtherCoordinates()),
            };

            Assert.Equal(ExchangeResult.Unreachable, report.Result);
            Assert.Empty(report.Delivered);
        }

        Assert.Equal(logged, (await w.Log(b2)).Changes.Count);
    }

    // ---- M23, the shape t5-unstampable: T-5 (decision 65) -----------------------------------------------------------------------------------

    // A, a site with no peer, writes; 300 s later its last HLC is at the largest logical counter of a millisecond 50 s ahead of its wall clock, as a forged change at that
    // counter, rejected as a fault, moves it; A reboots with its wall clock beyond the bound of its own last stamp and behind that HLC. Its acceptance with an audit event
    // cannot be stamped: "the site refuses writes for the exhausted counter, not as uncorroborated, and accepts the time, with that event first, in the first write it can
    // stamp" (T-5, decision 65). The model left the time awaiting corroboration. No step of the contract forges a change at that counter: the provider sets the HLC, as the
    // model's tests of round fourteen do, so this test runs on the model alone, whichever implementation the run selects.
    [RuleFact("T-5")]
    public async Task M23_a_site_with_no_peer_whose_acceptance_cannot_be_stamped_refuses_for_the_exhausted_counter_and_accepts_in_its_first_write()
    {
        await using var w = await NoPeerSiteWhoseAcceptanceCannotBeStamped();

        Assert.Equal(ReadOnlyReason.LogicalCounterExhausted, (await w.Replication(w.A)).ReadOnly);
        var report = await w.Report(w.A);
        report.AssertAlertActive(AlertKind.LogicalCounterExhausted);
        report.AssertNoActiveAlert(AlertKind.ClockUncorroborated);
        (await w.Act(new CreateProject(w.A, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.LogicalCounterExhausted);
        Assert.DoesNotContain((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer);

        await w.Elapse(w.A, TimeSpan.FromSeconds(60));
        await AssertAcceptedWithTheEventFirst(w, await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After")));
    }

    // ---- M24: T-5 (decision 66) ----------------------------------------------------------------------------------------------------------

    // As M23, and the operating system's flag reports the clock synchronised while A cannot stamp: a write then is refused for the exhausted counter. "Until then the time
    // still awaits: that write is judged as any write is, on what it finds then, so where the operating system reports its clock synchronised then, the time is accepted on
    // that report and no event is written" (T-5, decision 66). The flag as it stands at the first write that can be stamped decides: still set, that write commits itself
    // alone and no event is written, then or later; cleared before it, the flag accepted nothing at the refused write and the event comes first. The model wrote the event
    // in both. On the model alone, as M23.
    [RuleTheory("T-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task M24_the_first_write_a_site_with_no_peer_can_stamp_is_judged_on_the_flag_as_it_stands_then(bool flagStillSet)
    {
        await using var w = await NoPeerSiteWhoseAcceptanceCannotBeStamped();
        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(true));
        (await w.Act(new CreateProject(w.A, w.Admin, "flagged", "Flagged"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.LogicalCounterExhausted);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockUncorroborated);
        if (!flagStillSet)
        {
            await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(false));
        }

        await w.Elapse(w.A, TimeSpan.FromSeconds(60));
        var accepted = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After"));

        if (flagStillSet)
        {
            Assert.Single(accepted.Changes);
            Assert.NotEmpty((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later", "Later"))).Changes);
            Assert.DoesNotContain((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer);
            Assert.Null((await w.Replication(w.A)).ReadOnly);
        }
        else
        {
            await AssertAcceptedWithTheEventFirst(w, accepted);
        }
    }

    // ---- M26: T-5 (decision 66) ----------------------------------------------------------------------------------------------------------

    // A has a peer. A's last HLC is at the largest logical counter of a millisecond ahead of its wall clock, as a forged change at that counter, rejected as a fault, moves
    // it; the link to the peer goes down; A reboots with its wall clock beyond the bound of its own last stamp and behind that HLC, the operating system's flag clear. "A write
    // refused for the exhausted counter accepts no time, at a site with a peer as at one without, whatever the flag reported when it was judged: a refused write changes
    // nothing" (T-5, decision 66). The write refused for the counter while the flag is set keeps neither an acceptance nor a corroboration reading; once the flag is cleared
    // the time awaits again, and a write that could stamp is refused as uncorroborated. An exchange whose peer's clock agrees ends it. The model accepted the time at the
    // refused write. On the model alone, as M23.
    [RuleFact("T-5")]
    public async Task M26_a_write_refused_for_the_exhausted_counter_accepts_no_time_at_a_site_with_a_peer()
    {
        var databases = new DatabaseKeepingProvider();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), databases).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        var written = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p26", "Before"))).Hlc!.Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.Elapse(TimeSpan.FromSeconds(300));
        var forged = DateTimeOffset.FromUnixTimeMilliseconds(written.PhysicalMilliseconds) + TimeSpan.FromSeconds(350);
        AssertSetup(databases.Databases.Count(d => ReferenceDatabaseProvider.SetLastHlcAtLargestCounter(d, forged)) > 0, "A's HLC set at the largest counter (B's too, which writes nothing after)");
        await w.Clock(w.A, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false));
        (await w.Act(new CreateProject(w.A, w.Admin, "r1", "Uncorroborated"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);
        var corroborated = (await w.Replication(w.A)).Clocks;

        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(true));
        (await w.Act(new CreateProject(w.A, w.Admin, "r2", "Exhausted"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.LogicalCounterExhausted);
        var after = (await w.Replication(w.A)).Clocks;
        Assert.Equal(corroborated.LastCorroboratedWallClock, after.LastCorroboratedWallClock);
        Assert.Equal(corroborated.LastCorroboratedSinceBoot, after.LastCorroboratedSinceBoot);

        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(false));
        Assert.Equal(ReadOnlyReason.ClockUncorroborated, (await w.Replication(w.A)).ReadOnly);
        await w.Elapse(TimeSpan.FromSeconds(60));
        (await w.Act(new CreateProject(w.A, w.Admin, "r3", "Still uncorroborated"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);

        await w.Heal(w.A, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Null((await w.Replication(w.A)).ReadOnly);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "r4", "Corroborated"));
    }

    // ---- M27: T-5 (decision 67) ----------------------------------------------------------------------------------------------------------

    // Two registered sites, no forgery. The link goes down; A reboots with its wall clock beyond the bound of its last stamp, so its time awaits corroboration, and a write is
    // refused as uncorroborated. The operating system's flag is set, and a write is refused for another reason: as invalid (a key that is not a key), or as purged (a project
    // expunged before the reboot). "A write that is refused accepts no time, whatever it is refused for ..., and whatever the flag reported when it was judged: a refused write
    // changes nothing" (T-5, decision 67). The corroboration readings stay where they were; the flag cleared, the time awaits again and a write is refused as uncorroborated.
    // The model accepted the time at the refused write, and committed the last write. The contract refuses no write as forbidden at this site, so there is no case of it.
    [RuleTheory("T-5")]
    [InlineData("invalid")]
    [InlineData("purged")]
    public async Task M27_a_write_refused_for_any_reason_accepts_no_time(string refusedAs)
    {
        await using var w = await SpecWorld.TwoSites();
        var expunged = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "gone", "Gone"))).Value!;
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(expunged), "removed"));
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.Clock(w.A, new ClockStep.Reboot(TimeSpan.FromMinutes(5), OperatingSystemSynchronised: false));
        (await w.Act(new CreateProject(w.A, w.Admin, "r1", "Uncorroborated"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);
        var before = (await w.Replication(w.A)).Clocks;

        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(true));
        if (refusedAs == "invalid")
        {
            (await w.Act(new CreateProject(w.A, w.Admin, "Not a key!", "Invalid"))).AssertRefused(RefusalKind.Invalid);
        }
        else
        {
            (await w.Act(new UpdateProject(w.A, w.Admin, expunged) { Name = "Back" })).AssertRefused(RefusalKind.Purged);
        }

        var after = (await w.Replication(w.A)).Clocks;
        Assert.Equal(before.LastCorroboratedWallClock, after.LastCorroboratedWallClock);
        Assert.Equal(before.LastCorroboratedSinceBoot, after.LastCorroboratedSinceBoot);

        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(false));
        Assert.Equal(ReadOnlyReason.ClockUncorroborated, (await w.Replication(w.A)).ReadOnly);
        (await w.Act(new CreateProject(w.A, w.Admin, "r2", "Still uncorroborated"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);
    }

    // As M27, and the write made while the flag is set commits a change: it accepts the time on the flag as before, with no event (A has a peer), and corroborates. Once
    // the flag is cleared the time stays accepted, and a write commits.
    [RuleFact("T-5")]
    public async Task M27_a_write_that_commits_while_the_flag_is_set_accepts_the_time()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p27", "Before"));
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.Clock(w.A, new ClockStep.Reboot(TimeSpan.FromMinutes(5), OperatingSystemSynchronised: false));
        (await w.Act(new CreateProject(w.A, w.Admin, "r1", "Uncorroborated"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);
        var before = (await w.Replication(w.A)).Clocks;
        await w.Elapse(w.A, TimeSpan.FromSeconds(1));

        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(true));
        Assert.Single((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "flagged", "Flagged"))).Changes);
        Assert.Equal((await w.Replication(w.A)).Clocks.WallClock, (await w.Replication(w.A)).Clocks.LastCorroboratedWallClock);
        Assert.NotEqual(before.LastCorroboratedWallClock, (await w.Replication(w.A)).Clocks.LastCorroboratedWallClock);

        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(false));
        Assert.Null((await w.Replication(w.A)).ReadOnly);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After"));
        Assert.DoesNotContain((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer);
    }

    // ---- M28, M29: T-5 (decision 68) -----------------------------------------------------------------------------------------------------

    // A has a peer out of reach and reboots beyond the bound, so its time awaits. With the operating system's flag set, a write that changes nothing (an update of a project
    // that sets no field, or the creation of a label that is there) commits with no change. "Nor does a write that changes nothing accept a time: in a write, a time is
    // accepted only where the write commits a change" (T-5, decision 68). The corroboration readings stay as they were; the flag cleared, the time awaits again and the next
    // label is refused as uncorroborated. The model took the look as an acceptance and committed the label.
    [RuleTheory("T-5")]
    [InlineData("an update that sets no field")]
    [InlineData("a label that is there")]
    public async Task M28_a_write_that_changes_nothing_accepts_no_time(string empty)
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p28", "Before"))).Value!;
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "there"));
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.Clock(w.A, new ClockStep.Reboot(TimeSpan.FromMinutes(5), OperatingSystemSynchronised: false));
        (await w.Act(new CreateLabel(w.A, w.Admin, "l1"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);
        var before = (await w.Replication(w.A)).Clocks;
        await w.Elapse(w.A, TimeSpan.FromSeconds(1));

        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(true));
        var changes = empty == "a label that is there"
            ? (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "there"))).Changes
            : (await w.ActAssertCommitted(new UpdateProject(w.A, w.Admin, project))).Changes;
        Assert.Empty(changes);
        var after = (await w.Replication(w.A)).Clocks;
        Assert.Equal(before.LastCorroboratedWallClock, after.LastCorroboratedWallClock);
        Assert.Equal(before.LastCorroboratedSinceBoot, after.LastCorroboratedSinceBoot);

        await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(false));
        Assert.Equal(ReadOnlyReason.ClockUncorroborated, (await w.Replication(w.A)).ReadOnly);
        (await w.Act(new CreateLabel(w.A, w.Admin, "l2"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);
    }

    // As M23: A, a site with no peer, owes its acceptance with an audit event; the wall clock then passes the exhausted millisecond, so a write can be stamped. The first
    // write it can stamp changes nothing else (an update of a project that sets no field). Flag clear: "a site with no peer writes it in the first write it can stamp even
    // where that write would change nothing else, and accepts the time there" (T-5, decision 68): the update commits the event as its only change, in its own HLC, which is
    // now the last HLC, and the next label commits one change in that millisecond at the next counter. The model wrote nothing at the update and put the event first in the
    // label's write. Flag set at the update and cleared after: no event is owed on the flag, so the update changes nothing and accepts nothing, and the label commits two
    // changes, the event first (unchanged). On the model alone, as M23.
    [RuleTheory("T-5")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task M29_a_site_with_no_peer_writes_its_acceptance_in_the_first_write_it_can_stamp_though_it_changes_nothing_else(bool flagSetAtTheUpdate)
    {
        await using var w = await NoPeerSiteWhoseAcceptanceCannotBeStamped();
        var project = (await w.Registers(w.A)).Projects.Values.Single().Project;
        await w.Elapse(w.A, TimeSpan.FromSeconds(60));
        if (flagSetAtTheUpdate)
        {
            await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(true));
        }

        var update = await w.ActAssertCommitted(new UpdateProject(w.A, w.Admin, project));

        if (flagSetAtTheUpdate)
        {
            Assert.Empty(update.Changes);
            Assert.DoesNotContain((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer);
            await w.Clock(w.A, new ClockStep.SetOperatingSystemSynchronised(false));
            await AssertAcceptedWithTheEventFirst(w, await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After")));
            return;
        }

        var stamp = Assert.Single(update.Changes).Hlc;
        var audit = Assert.Single((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer);
        Assert.Equal(audit.AuditEvent.Id, (await w.Log(w.A)).Changes.Single(c => c.Envelope.Id == update.Changes[0].Id).Envelope.EntityId);
        Assert.Equal(stamp, update.Hlc);
        Assert.Equal(stamp, (await w.Replication(w.A)).LastHlc);
        Assert.Null((await w.Replication(w.A)).ReadOnly);

        var label = Assert.Single((await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "l29"))).Changes).Hlc;
        Assert.Equal(stamp.PhysicalMilliseconds, label.PhysicalMilliseconds);
        Assert.Equal(stamp.Logical + 1, label.Logical);
    }

    // ---- M30: D-1 ------------------------------------------------------------------------------------------------------------------------

    // "The row a change updates, deletes or restores is required without being listed" and the list "holds those entities and no others" (D-1). The creation of a local
    // credential lists its principal; an update of it lists nothing. The model listed the principal for both. The same for a project's model policy (its project) and a
    // model profile's access (its profile), each the row's own key.
    [RuleTheory("D-1")]
    [InlineData("credential")]
    [InlineData("project model policy")]
    [InlineData("model profile access")]
    public async Task M30_an_update_lists_no_dependency_carried_over_from_its_creation(string row)
    {
        await using var w = await SpecWorld.TwoSites();
        SiteWrite<Done> first, second;
        EntityRef needed;
        switch (row)
        {
            case "credential":
                needed = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("User")))).Value;
                (first, second) = (new SetCredential(w.A, w.Admin, needed) { Password = "secret" }, new SetCredential(w.A, w.Admin, needed) { Password = "other" });
                break;
            case "project model policy":
                needed = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p30", "Policy"))).Value!;
                (first, second) = (
                    new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(needed) { IsRestricted = true }),
                    new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(needed) { IsRestricted = false }));
                break;
            default:
                needed = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Value;
                (first, second) = (new SetPolicy(w.A, w.Admin, new Policy.ModelProfileAccess(needed, true)), new SetPolicy(w.A, w.Admin, new Policy.ModelProfileAccess(needed, false)));
                break;
        }

        var created = (await w.StoredChange(w.A, (await w.ActAssertCommitted(first)).Changes[0]))!.Envelope;
        var updated = (await w.StoredChange(w.A, (await w.ActAssertCommitted(second)).Changes[0]))!.Envelope;

        Assert.Equal(OperationKind.Create, created.Operation);
        Assert.Contains(needed, created.Dependencies);
        Assert.Equal(OperationKind.Update, updated.Operation);
        Assert.Empty(updated.Dependencies);
    }

    // ---- M33: D-1, D-7 ------------------------------------------------------------------------------------------------------------------

    // "Nor does an update list again what the row's creation listed ... or what a relation row relates ... A later write to a relation row is such an update (D-7)" (D-1).
    // The write that creates a relation row at this site lists what the row relates; a later write to the row lists nothing. The model listed the pair on every write.
    [RuleTheory("D-1", "D-7")]
    [InlineData("ProjectMembership")]
    [InlineData("LocalGroupMembership")]
    [InlineData("LabelAssignment")]
    [InlineData("RoleAssignment")]
    [InlineData("ProjectModelPolicyEntry")]
    [InlineData("ModelProfileAccessEntry")]
    public async Task M33_a_later_write_to_a_relation_row_lists_nothing(string relation)
    {
        await using var w = await SpecWorld.TwoSites();
        var (first, later, related) = await RelationWrites(w, w.A, relation);

        var created = (await w.StoredChange(w.A, (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, first))).Changes[0]))!.Envelope;
        var updated = (await w.StoredChange(w.A, (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, later))).Changes[0]))!.Envelope;

        Assert.Equal(related.ToHashSet(), created.Dependencies.ToHashSet());
        Assert.Empty(updated.Dependencies);
    }

    // The receiving side: a later write to a relation row that lists nothing, arriving at a site that does not hold the row, waits for the row, named as missing (D-1),
    // and is applied once the row's creation arrives. B is backed up; B creates a membership, and A, having received it, writes it again. B restored from the backup,
    // stopped before its replay, takes A's stream alone first: A's later write waits for the row; the creation, in B's old stream, comes after and releases it.
    [RuleFact("D-1", "D-7")]
    public async Task M33_a_later_write_to_a_relation_row_waits_for_the_row_where_it_is_absent()
    {
        await using var w = await SpecWorld.TwoSites();
        var (first, later, _) = await RelationWrites(w, w.A, "ProjectMembership");
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var row = (await w.ActAssertCommitted(new SetMember(w.B, w.Admin, first))).Value!;
        await w.Settle();
        var written = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, later))).Changes[0];
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;

        await w.PullBatch(b2, w.A, await w.CurrentStream(w.A), 100);

        var entry = (await w.Replication(b2)).BufferEntryOf(written);
        Assert.NotNull(entry);
        Assert.Equal(BufferReason.MissingDependencies, entry.Reason);
        Assert.Equal([row], entry.MissingDependencies);
        await w.Pull(b2, w.A);
        Assert.Null((await w.Replication(b2)).BufferEntryOf(written));
    }

    /// <summary>M33: a write that creates a relation row at <paramref name="site"/>, a later write to it, and what the row relates.</summary>
    private static async Task<(Relation First, Relation Later, EntityRef[] Related)> RelationWrites(SpecWorld w, SiteRef site, string relation)
    {
        async Task<EntityRef> User(string name) => (await w.ActAssertCommitted(new CreatePrincipal(site, w.Admin, new PrincipalSpec.LocalUser(name)))).Value;
        async Task<EntityRef> Profile() => (await w.ActAssertCommitted(new CreateModelProfile(site, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Value;
        switch (relation)
        {
            case "ProjectMembership":
                {
                    var project = (await w.ActAssertCommitted(new CreateProject(site, w.Admin, "p33", "Members"))).Value!;
                    var user = await User("Member");
                    return (new Relation.ProjectMembership(project, user, ProjectRole.Viewer), new Relation.ProjectMembership(project, user, ProjectRole.Editor), [project, user]);
                }

            case "LocalGroupMembership":
                {
                    var group = (await w.ActAssertCommitted(new CreatePrincipal(site, w.Admin, new PrincipalSpec.LocalGroup("Group")))).Value;
                    var user = await User("Member");
                    return (new Relation.LocalGroupMembership(group, user, true), new Relation.LocalGroupMembership(group, user, false), [group, user]);
                }

            case "LabelAssignment":
                {
                    var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(site);
                    var label = (await w.ActAssertCommitted(new CreateLabel(site, w.Admin, "l33"))).Value!;
                    return (new Relation.LabelAssignment(label, page, true), new Relation.LabelAssignment(label, page, false), [label, page]);
                }

            case "RoleAssignment":
                {
                    var user = await User("Creator");
                    return (new Relation.RoleAssignment(user, SystemRole.ProjectCreator, false), new Relation.RoleAssignment(user, SystemRole.ProjectCreator, true), [user]);
                }

            case "ProjectModelPolicyEntry":
                {
                    var project = (await w.ActAssertCommitted(new CreateProject(site, w.Admin, "p33", "Policy"))).Value!;
                    var profile = await Profile();
                    return (new Relation.ProjectModelPolicyEntry(project, profile, true), new Relation.ProjectModelPolicyEntry(project, profile, false), [project, profile]);
                }

            default:
                {
                    var profile = await Profile();
                    var user = await User("Member");
                    return (new Relation.ModelProfileAccessEntry(profile, user, true), new Relation.ModelProfileAccessEntry(profile, user, false), [profile, user]);
                }
        }
    }

    // ---- M31: T-5, R-7 -------------------------------------------------------------------------------------------------------------------

    // A restore of B stopped before its replay; 300 s; the peer out of reach; the instance reboots, so its time awaits again; a write is refused for maintenance; the
    // operating system's flag is set; the completion opens (rejoining, or degraded where the peer was out of reach at the restore) and writes nothing, its own row being
    // fresh. The site looks at the clock "at every write" (T-5), and an opening that writes nothing is not one: it keeps nothing, and with the flag cleared an ordinary write
    // is refused as uncorroborated. The model looked at the flag before it found its own row fresh, kept the acceptance and committed the write.
    [RuleTheory("T-5", "R-7")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task M31_an_opening_that_writes_nothing_looks_at_no_clock(bool degraded)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p31", "Before"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        if (degraded)
        {
            await w.Cut(w.A, w.B);
        }

        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true, OpenDegradedIfUnreachable = degraded })).Instance;
        await w.Elapse(TimeSpan.FromSeconds(300));
        if (!degraded)
        {
            await w.Cut(w.A, b2);
        }

        await w.Clock(b2, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false));
        (await w.Act(new CreateLabel(b2, w.Admin, "l1"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.Maintenance);
        var before = (await w.Replication(b2)).Clocks;
        await w.Elapse(b2, TimeSpan.FromSeconds(1));
        await w.Clock(b2, new ClockStep.SetOperatingSystemSynchronised(true));
        var logged = (await w.Log(b2)).Changes.Count;

        var opened = await w.Act(new CompleteRestore(b2));

        AssertSetup(opened.Step == (degraded ? RestoreStep.OpenDegraded : RestoreStep.Open), $"the completion to open ({opened.Step})");
        Assert.Equal(logged, (await w.Log(b2)).Changes.Count);
        Assert.Equal(before.LastCorroboratedWallClock, (await w.Replication(b2)).Clocks.LastCorroboratedWallClock);
        await w.Clock(b2, new ClockStep.SetOperatingSystemSynchronised(false));
        (await w.Act(new CreateLabel(b2, w.Admin, "l2"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);
    }

    // ---- M32: T-5 (decision 69) ----------------------------------------------------------------------------------------------------------

    // In a world with no peer, A is restored isolated and stopped before it opens, so it is in maintenance; 300 s later it reboots with its wall clock beyond the bound of its
    // last stamp. "A site with no peer that may not write when it starts, its restore unfinished, accepts nothing at that start: the acceptance waits ... for the first write
    // the site makes, with the event first in it" (T-5, decision 69). Nothing is written at the reboot nor at the opening; the first write after the opening commits the
    // event and then itself. The model accepted the time at the reboot and wrote the event there.
    [RuleFact("T-5")]
    public async Task M32_a_site_with_no_peer_in_maintenance_accepts_nothing_at_its_start()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p32", "Before"));
        await LeaveWithNoPeer(w);
        var backup = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(backup) { StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        AssertSetup((await w.Replication(a2)).Mode == SiteMode.Maintenance, "the restore to stop in maintenance");
        await w.Elapse(a2, TimeSpan.FromSeconds(300));
        var logged = (await w.Log(a2)).Changes.Count;

        await w.Clock(a2, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false));

        Assert.Equal(logged, (await w.Log(a2)).Changes.Count);
        Assert.DoesNotContain((await w.Registers(a2)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer);
        (await w.Act(new CreateLabel(a2, w.Admin, "l1"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.Maintenance);
        AssertSetup((await w.Act(new CompleteRestore(a2))).Step == RestoreStep.OpenIsolated, "the completion to open isolated");
        Assert.Equal(logged, (await w.Log(a2)).Changes.Count);

        var accepted = await w.ActAssertCommitted(new CreateLabel(a2, w.Admin, "l2"));

        Assert.Equal(2, accepted.Changes.Count);
        var audit = Assert.Single((await w.Registers(a2)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer);
        Assert.Equal(audit.AuditEvent.Id, (await w.StoredChange(a2, accepted.Changes[0]))!.Envelope.EntityId);
    }

    // ---- M34: the contract's outcome, T-5 (decisions 65, 69) ---------------------------------------------------------------------------

    // As M32: a site with no peer, its acceptance owed since it rebooted in maintenance, opened isolated; the flag is clear. The first write is an expunge, of a project or of
    // a principal's conversations. The acceptance's event comes first in the expunge's first transaction, and the outcome lists every change the write logged, in order: the
    // event, the purge where there is one, then the expunge's audit event. The model left the event out of the outcome where a purge's transaction carried it.
    [RuleTheory("T-5", "X-7")]
    [InlineData("a project")]
    [InlineData("conversations")]
    public async Task M34_an_expunges_outcome_lists_every_change_it_logged(string target)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p34", "Before"))).Value!;
        await LeaveWithNoPeer(w);
        var backup = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(backup) { StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        await w.Elapse(a2, TimeSpan.FromSeconds(300));
        await w.Clock(a2, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false));
        AssertSetup((await w.Act(new CompleteRestore(a2))).Step == RestoreStep.OpenIsolated, "the completion to open isolated");
        var logged = (await w.Log(a2)).Changes.Select(c => c.Ref.Id).ToHashSet();

        var expunged = await w.ActAssertCommitted(new Expunge(a2, w.Admin, target == "a project" ? ExpungeTarget.Of(project) : new ExpungeTarget.ConversationsOf(w.Admin), "removed"));

        var log = (await w.Log(a2)).Changes.Where(c => !logged.Contains(c.Ref.Id)).OrderBy(c => c.Envelope.Coordinates.Sequence.Value).Select(c => c.Ref.Id).ToList();
        Assert.Equal(log, expunged.Changes.Select(c => c.Id).ToList());
        Assert.Equal(target == "a project" ? 3 : 2, expunged.Changes.Count);
        var audit = Assert.Single((await w.Registers(a2)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer);
        Assert.Equal(audit.AuditEvent.Id, (await w.StoredChange(a2, expunged.Changes[0]))!.Envelope.EntityId);
    }

    /// <summary>
    /// K-4 (decision 98): an isolated restore pointed at a peer its loaded rows hold no row for waits for it from its load on, and is not a site with no peer; one whose
    /// rows hold the peer deregistered waits for no one, and is. A registers B and deregisters it before its backup, so that the backup restores as a site with no peer.
    /// </summary>
    private static async Task LeaveWithNoPeer(SpecWorld w)
    {
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
    }

    // ---- M35: decision 66, I-6, I-7 ------------------------------------------------------------------------------------------------------

    // B's backup holds an HLC at the largest logical counter of the millisecond of its wall clock, as a forged change at that counter leaves it. Restored isolated, its
    // adoption is refused for the exhausted counter; the instance reboots and 60 s pass; the completion attempts the adoption again, adopts and opens isolated. "An
    // adoption attempted again at a completion is the whole adoption" (decision 66), and an isolated restore asks for no mark and captures none (I-6, I-7): the mark is
    // empty, as at an isolated restore adopted at its first attempt. The model captured the loaded rows' streams at the second attempt. On the model alone: the contract
    // forges no change at that counter.
    [RuleTheory("I-6", "I-7")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task M35_an_isolated_restore_adopted_at_a_second_attempt_captures_no_mark(bool refusedFirst)
    {
        var databases = new DatabaseKeepingProvider();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), databases).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p35", "Before"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        if (refusedFirst)
        {
            ReferenceDatabaseProvider.SetLastHlcAtLargestCounter(databases.LastBackup!, (await w.Replication(w.B)).Clocks.WallClock);
        }

        var restored = await w.Restore(new RestoreBackup(backup) { ReplaceInstance = true });
        var b2 = restored.Instance;
        if (refusedFirst)
        {
            AssertSetup(restored.Step == RestoreStep.Replaying && restored.Incarnation is null && (await w.Replication(b2)).HighWaterMark.Count == 0, "the adoption refused, no mark");
            await w.Clock(b2, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false));
            await w.Elapse(b2, TimeSpan.FromSeconds(60));
            restored = await w.Act(new CompleteRestore(b2));
        }

        Assert.Equal(RestoreStep.OpenIsolated, restored.Step);
        Assert.NotNull(restored.Incarnation);
        Assert.Empty((await w.Replication(b2)).HighWaterMark);
    }

    // ---- M25: T-5, I-7, I-9, K-1 ---------------------------------------------------------------------------------------------------------

    // B's backup holds an HLC at the largest logical counter of the millisecond of its wall clock, as a forged change at that counter leaves it. The backup is restored
    // rejoining, stopped before the replay, beside the old instance: the adoption is refused for the exhausted counter. A writes twice more and the sites settle; 91 days
    // later A prunes what B's old instance acknowledged. The completion attempts the adoption again, and an adoption attempted again is the whole adoption: it asks the
    // peer again (decision 61) and makes the pruned-history check on what the peer answers then (I-7, K-1). The restore stops there, having adopted no incarnation (I-9),
    // with the alert naming A. The model's second attempt left the check out and adopted. On the model alone: the contract forges no change at that counter.
    [RuleFact("T-5", "I-7")]
    public async Task M25_an_adoption_attempted_again_at_a_completion_makes_the_pruned_history_check()
    {
        var databases = new DatabaseKeepingProvider();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), databases).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        ReferenceDatabaseProvider.SetLastHlcAtLargestCounter(databases.LastBackup!, (await w.Replication(w.B)).Clocks.WallClock);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false });
        AssertSetup(
            restored.Refusal == new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.LogicalCounterExhausted } && restored.Incarnation is null,
            "the restore's adoption refused for the exhausted counter");
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later1", "Later one"));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later2", "Later two"));
        await w.Settle();
        await w.Elapse(NinetyOneDays);
        AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "A to prune what B's old instance acknowledged");
        var siteA = (await w.Replication(w.A)).Site;

        var completed = await w.Act(new CompleteRestore(restored.Instance));

        Assert.Equal(RestoreStep.PrunedHistory, completed.Step);
        Assert.Null(completed.Incarnation);
        Assert.Contains((await w.Report(restored.Instance)).AssertAlertActive(AlertKind.PrunedHistory), a => a.Origin == siteA);
        Assert.Equal(RestoreStep.PrunedHistory, (await w.Replication(restored.Instance)).RestoreStep);
    }

    // ---- Helpers --------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// M23, M24: A, a site with no peer, writes; 300 s later the provider sets its last HLC at the largest logical counter of a millisecond 50 s ahead of its wall clock (and
    /// B's, which the tests do not use again), as a forged change at that counter, rejected as a fault, moves it; A reboots, the operating system's flag clear, with its
    /// wall clock beyond the bound of its own last stamp and behind that HLC. On the model alone.
    /// </summary>
    private static async Task<SpecWorld> NoPeerSiteWhoseAcceptanceCannotBeStamped()
    {
        var databases = new DatabaseKeepingProvider();
        var w = SpecWorld.ForSupportTests(
            await new SimulationEngine(new ReferenceProduct(), databases).CreateAsync(WorldSpec.TwoSites with { RegisterPeers = false }, TestContext.Current.CancellationToken));
        try
        {
            var written = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p23", "Before"))).Hlc!.Value;
            await w.Elapse(w.A, TimeSpan.FromSeconds(300));
            var forged = DateTimeOffset.FromUnixTimeMilliseconds(written.PhysicalMilliseconds) + TimeSpan.FromSeconds(350);
            AssertSetup(databases.Databases.Count(d => ReferenceDatabaseProvider.SetLastHlcAtLargestCounter(d, forged)) > 0, "A's HLC set at the largest counter");
            await w.Clock(w.A, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false));
            AssertSetup((await w.Replication(w.A)).ReadOnly is not null, "A's writes refused after its reboot");
            return w;
        }
        catch
        {
            await w.DisposeAsync();
            throw;
        }
    }

    /// <summary>M23, M24 (T-5, decisions 61, 65): the write commits two changes in one HLC, the first the audit event of the time accepted without a peer, with no actor.</summary>
    private static async Task AssertAcceptedWithTheEventFirst(SpecWorld w, WriteOutcome<EntityRef> accepted)
    {
        Assert.Equal(2, accepted.Changes.Count);
        var audit = Assert.Single((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer);
        var first = (await w.Log(w.A)).Changes.Single(c => c.Envelope.Id == accepted.Changes[0].Id);
        Assert.Equal(audit.AuditEvent.Id, first.Envelope.EntityId);
        Assert.Null(first.Envelope.ActorId);
        Assert.Equal(accepted.Changes[1].Hlc.PhysicalMilliseconds, accepted.Changes[0].Hlc.PhysicalMilliseconds);
        Assert.Null((await w.Replication(w.A)).ReadOnly);
    }

    /// <summary>
    /// A project at A; B is backed up, and the backup restored isolated (B#2) and, a second later, rejoining (B#3), keeping the old instance. B#3 makes itself known to A
    /// in a handshake, so that A holds an incarnation of B adopted later than B#2's, and B#2's enable adopts afresh (I-6). Returns B#2's restore.
    /// </summary>
    private static async Task<RestoreReport> IsolatedInstanceWithALaterIncarnationOfItsSiteAtA(SpecWorld w)
    {
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var b2 = await w.Restore(new RestoreBackup(backup) { Rejoin = false, StopBeforeReplay = false, ReplaceInstance = false });
        AssertSetup(b2.Step == RestoreStep.OpenIsolated && b2.Incarnation is not null, "B#2 to open isolated");
        await w.Elapse(TimeSpan.FromSeconds(1));
        var b3 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false })).Instance;
        (await w.Handshake(b3, w.A)).AssertExchange(ExchangeResult.Completed);
        return b2;
    }

    /// <summary>A world whose site B's machine does not report its clock synchronised, so that a restore two hours after its backup, out of reach of A, is refused as uncorroborated.</summary>
    private static Task<SpecWorld> WorldWithUnsynchronisedB() =>
        SpecWorld.TwoSites(spec => spec with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]) });

    /// <summary>
    /// Restores B's backup into an instance that adopts no incarnation, and returns it. "at its adoption": two hours later, out of reach of A, the adoption is refused as
    /// uncorroborated (T-5). "by the pruned-history check": A writes twice more, the sites settle, and A prunes what B has acknowledged ninety-one days later, so the restore
    /// rejoining stops at the check (I-7).
    /// </summary>
    private static async Task<SiteRef> LoadRefused(SpecWorld w, BackupRef backup, string refused, bool rejoin)
    {
        if (refused == "at its adoption")
        {
            await w.Elapse(TimeSpan.FromHours(2));
            await w.Cut(w.A, w.B);
            var loaded = await w.Restore(new RestoreBackup(backup) { Rejoin = rejoin, StopBeforeReplay = rejoin, ReplaceInstance = true, OpenDegradedIfUnreachable = rejoin });
            AssertSetup(loaded.Refusal?.ReadOnlyReason == ReadOnlyReason.ClockUncorroborated && loaded.Step == RestoreStep.Replaying, "the adoption to be refused as uncorroborated");
            return loaded.Instance;
        }

        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later1", "Later one"));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later2", "Later two"));
        await w.Settle();
        await w.Elapse(NinetyOneDays);
        await w.Settle();
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        var checkedOut = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true });
        AssertSetup(checkedOut.Step == RestoreStep.PrunedHistory, "the restore to be refused by the pruned-history check");
        return checkedOut.Instance;
    }

    /// <summary>A page at A; A runs an hour ahead and retitles it; B pulls the title, which it defers for skew (T-4), and is backed up holding it.</summary>
    private static async Task<(BackupRef Backup, ChangeRef Deferred)> BackupHoldingADeferredChange(SpecWorld w)
    {
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Skew(w.A, Jump);
        var deferred = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "ahead" })).Last();
        (await w.Pull(w.B, w.A)).Got(deferred).AssertBuffered(BufferReason.ClockSkew, "A's title an hour ahead, at B");
        return (await w.TakeBackup(w.B), deferred);
    }

    /// <summary>A refused override passed nothing: the change is still deferred for skew, and no audit event of an override was written.</summary>
    private static async Task AssertNothingAccepted(SpecWorld w, SiteRef site, ChangeRef deferred)
    {
        (await w.Replication(site)).AssertBufferHolds(deferred, BufferReason.ClockSkew);
        Assert.DoesNotContain((await w.Registers(site)).AuditEvents.Values, e => e.Action == AuditActions.SkewAccepted);
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");

    /// <summary>The model's databases, kept so that a test can set what no step of the contract can reach.</summary>
    private sealed class DatabaseKeepingProvider : ISiteDatabaseProvider
    {
        private readonly ReferenceDatabaseProvider _inner = new();
        private readonly List<SiteDatabase> _databases = [];

        public IReadOnlyList<SiteDatabase> Databases => _databases;

        public DatabaseSnapshot? LastBackup { get; private set; }

        public string Name => _inner.Name;

        public bool RunsWritersConcurrently => _inner.RunsWritersConcurrently;

        public async Task<SiteDatabase> Create()
        {
            var database = await _inner.Create();
            _databases.Add(database);
            return database;
        }

        public async Task<DatabaseSnapshot> Snapshot(SiteDatabase database)
        {
            LastBackup = await _inner.Snapshot(database);
            return LastBackup;
        }

        public async Task<SiteDatabase> Restore(DatabaseSnapshot snapshot)
        {
            var database = await _inner.Restore(snapshot);
            _databases.Add(database);
            return database;
        }
    }
}
