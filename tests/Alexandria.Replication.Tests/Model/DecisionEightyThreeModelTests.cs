using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the sixth hosted survey showed and decision 83 settles (items M85, M86 and M87), each with a control where one keeps the change no wider than
// the sentence. These run on the model alone, whichever implementation the run selects.
public sealed class DecisionEightyThreeModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);

    // ---- M85: T-5 (decision 83), an adoption is attempted at a start of the service ---------------------------------------------------------------

    // T-5: "A start of the service attempts it too. A loaded instance that has not adopted, its adoption refused as a write is or as uncorroborated, or not finished,
    // attempts the adoption when it starts, as the load did". A creates a project and a page; B pulls the page's change, and the change is forged at B with the largest
    // logical counter, so B's last HLC has its counter exhausted; a second passes at both sites and they settle; B is backed up, and the backup is restored rejoining,
    // beside the old instance, degraded, on a machine at world time, which has not passed the counter's millisecond: the adoption is refused for the exhausted counter.
    // Two hours later B#2's service restarts. The start attempts the adoption, the wall clock has passed the millisecond, and the instance adopts: its step shows
    // adopted, it has a current incarnation and it has written the adoption's changes. The model attempted an adoption only at a completion.
    [RuleFact("T-5", "I-9")]
    public async Task M85_a_start_attempts_an_adoption_refused_for_the_exhausted_counter()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g85", "shape 85"));
        await w.PullThrough(w.B, w.A, page.Changes[0]);
        await w.DeliverForged(w.B, page.Changes[0], new Forgery.MaximalCounter());
        AssertSetup((await w.Replication(w.B)).LastHlc is { IsLogicalCounterExhausted: true }, "B's last HLC at the largest counter");
        await w.Elapse(w.A, TimeSpan.FromSeconds(1));
        await w.Elapse(w.B, TimeSpan.FromSeconds(1));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true, WallClockOffset = TimeSpan.Zero });
        AssertSetup(
            restored.Refusal == new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.LogicalCounterExhausted } && restored.Incarnation is null,
            "B#2's adoption refused for the exhausted counter");
        var b2 = restored.Instance;
        var changesBefore = (await w.Log(b2)).Changes.Count;

        await w.Clock(b2, new ClockStep.RestartService(TimeSpan.FromHours(2)));

        var replication = await w.Replication(b2);
        Assert.Equal(RestoreStep.Adopted, replication.RestoreStep);
        Assert.NotEqual(default, replication.CurrentIncarnation);
        var stream = new OriginStream(replication.Site, replication.CurrentIncarnation);
        Assert.Contains((await w.Log(b2)).Changes, c => c.Envelope.Coordinates.Stream == stream);
        Assert.True((await w.Log(b2)).Changes.Count > changesBefore, "the adoption's changes written");
    }

    // The uncorroborated refusal, which the sentence also covers, and "where it is refused again it stays as it was". B's operating system reports its clock
    // unsynchronised; two hours pass and the link goes down; B is backed up and restored in place: the adoption is refused as uncorroborated. A restart with the flag
    // still off attempts the adoption and is refused again: the instance stays as it was. A reboot after which the flag reports the clock synchronised attempts it
    // again, and the instance adopts on the flag. (A start cannot reach its peer in this harness: the engine counts an instance as running only once its start has
    // returned, so the call a start makes is answered as unreachable.)
    [RuleFact("T-5", "I-9", "I-6")]
    public async Task M85_a_start_attempts_an_adoption_refused_as_uncorroborated_and_a_refusal_again_leaves_it_as_it_was()
    {
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]) },
            TestContext.Current.CancellationToken));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Cut(w.A, w.B);
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        AssertSetup(
            restored.Refusal == new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.ClockUncorroborated } && restored.Incarnation is null,
            "B#2's adoption refused as uncorroborated");
        var b2 = restored.Instance;

        await w.Clock(b2, new ClockStep.RestartService(TimeSpan.FromMinutes(1)));

        var refusedAgain = await w.Replication(b2);
        Assert.Equal(RestoreStep.Replaying, refusedAgain.RestoreStep);
        Assert.Equal(default, refusedAgain.CurrentIncarnation);
        (await w.Act(new CreateProject(b2, w.Admin, "p9", "web"))).AssertRefused(RefusalKind.NotAdopted);

        await w.Clock(b2, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: true));

        var adopted = await w.Replication(b2);
        Assert.Equal(RestoreStep.Adopted, adopted.RestoreStep);
        Assert.NotEqual(default, adopted.CurrentIncarnation);
    }

    // The control: "An instance refused by the pruned-history check is not attempted again (I-9)." A writes and the sites settle; B is backed up; A writes twice more
    // and the sites settle; 91 days later A prunes what B acknowledged. The backup is restored rejoining, beside: the check refuses it and it adopts nothing. A restart
    // attempts nothing: it is still stopped at the check, with no incarnation. This passed before the change too.
    [RuleFact("T-5", "I-7", "I-9")]
    public async Task M85_control_a_start_does_not_attempt_the_adoption_of_an_instance_refused_by_the_pruned_history_check()
    {
        await using var w = await ModelWorld();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var later = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later1", "Later one"));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later2", "Later two"));
        await w.Settle();
        await w.Elapse(NinetyOneDays);
        AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Contains(later.Changes[0]), "A to prune what B acknowledged");
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.PrunedHistory && restored.Incarnation is null, "B#2 refused by the pruned-history check");

        await w.Clock(restored.Instance, new ClockStep.RestartService(TimeSpan.FromHours(2)));

        var replication = await w.Replication(restored.Instance);
        Assert.Equal(RestoreStep.PrunedHistory, replication.RestoreStep);
        Assert.Equal(default, replication.CurrentIncarnation);
    }

    // ---- M86: T-5 (decision 83), the first write that can accept an awaited time is judged on what it finds then --------------------------------------

    // T-5: "that write is judged in the same way, on what it finds then, so that it writes no event where the flag or the wall clock then lets it accept the time without
    // one"; "where the wall clock, set back since, is by then no further ahead of the last HLC than the skew bound, the time is accepted without corroboration, as any
    // such time is, and no event is written either". With no peer registered at A, A is backed up and restored rejoining, stopped, in place; 91 days pass; A reboots
    // with its wall clock about half a year ahead and its flag off, its restore unfinished, so the acceptance without a peer is owed at its first write (decision 69).
    // Before any write its wall clock is set back to a minute past its last HLC. The restore replays from B and opens, and A's first write registers B: it accepts the time as within the bound and writes no event, so it writes one change, the peer's. The model paid the owed acceptance on
    // the flag alone and wrote the event first.
    [RuleFact("T-5")]
    public async Task M86_the_first_write_accepts_an_owed_time_within_the_bound_without_an_event()
    {
        await using var w = await ModelWorld(registerPeers: false);
        var a2 = await RestoreOfAWhoseAcceptanceIsOwed(w);
        var before = await w.Replication(a2);
        var last = before.Incarnations.Single(i => i.IsCurrent && i.Incarnation == before.CurrentIncarnation).AdoptionHlc!.Value;
        await w.Clock(a2, new ClockStep.SetWallClock(DateTimeOffset.FromUnixTimeMilliseconds(last.PhysicalMilliseconds) + TimeSpan.FromMinutes(1)));
        await ReplayAndOpen(w, a2);

        var registered = await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Register));

        var only = Assert.Single(registered.Changes);
        Assert.Equal(AuditActions.PeerChanged, (await AuditAt(w, a2, only)).Action);
        Assert.DoesNotContain((await w.Registers(a2)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer && e.Site == before.Site);
    }

    // The control: the same history without setting the clock back. The first write still finds the wall clock far beyond the bound and the flag off: it accepts the
    // time without a peer, with the event first in it. This passed before the change too.
    [RuleFact("T-5")]
    public async Task M86_control_the_first_write_with_the_clock_still_ahead_writes_the_event_first()
    {
        await using var w = await ModelWorld(registerPeers: false);
        var a2 = await RestoreOfAWhoseAcceptanceIsOwed(w);
        await ReplayAndOpen(w, a2);

        var registered = await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Register));

        Assert.Equal(2, registered.Changes.Count);
        Assert.Equal(AuditActions.ClockAcceptedWithoutPeer, (await AuditAt(w, a2, registered.Changes[0])).Action);
        Assert.Equal(AuditActions.PeerChanged, (await AuditAt(w, a2, registered.Changes[1])).Action);
    }

    // ---- M87: I-7 (decision 83), what a site needs of pruned history is judged when it is asked ---------------------------------------------------------

    // I-7: "What a site needs is judged against what it holds when it is asked, not against what it held when the report arrived: once it has received those changes,
    // from whichever instance served them and whether or not that instance's answer is credited to the peer, it needs them no longer, and its alert of pruned history
    // ends." B#2 is an open, degraded restore of an old backup of B; A#3, a restore of a backup A took after pruning, is A's current instance and still replaying; A#2,
    // a restore of a backup A took before pruning, is an old instance, retired and still reachable. A#3 pulls from B#2, and its request shows A's first stream pruned
    // below what B#2 holds of it, so B#2 raises the alert naming A. B#2 then pulls from A#2: A#2's answer is not credited to A's current incarnation, but B#2 receives
    // from it every change of that stream it lacked. Its alert ends. The model read the alert from the record the credited report wrote, which the uncredited answer
    // rightly leaves (M73).
    [RuleFact("I-7", "K-1", "X-3")]
    public async Task M87_the_alert_of_pruned_history_ends_once_the_site_holds_what_it_lacked_from_an_old_instance()
    {
        await using var w = await ModelWorld();
        var (b2, oldA, stream) = await PrunedHistoryAlertStandsAtARestoreOfB(w);

        var pulled = await w.Pull(b2, oldA);

        AssertSetup(pulled.Result == ExchangeResult.Completed, "A#2 to answer B#2's pull");
        var oldIncarnation = (await w.Replication(oldA)).CurrentIncarnation;
        AssertSetup((await w.Replication(b2)).Incarnations.Any(i => i.Site == stream.Site && i.IsCurrent && i.Incarnation != oldIncarnation), "B#2 to hold another instance than A#2 as A's current");
        Assert.DoesNotContain((await w.Report(b2)).Alerts, a => a.Kind == AlertKind.PrunedHistory && a.IsActive);
    }

    // The control: while something is still lacking the alert stands. B#2 takes one change of the stream from A#2 and lacks the rest.
    [RuleFact("I-7", "K-1", "X-3")]
    public async Task M87_control_the_alert_of_pruned_history_stands_while_the_site_still_lacks_some_of_it()
    {
        await using var w = await ModelWorld();
        var (b2, oldA, stream) = await PrunedHistoryAlertStandsAtARestoreOfB(w);

        var pulled = await w.PullBatch(b2, oldA, stream, 1);

        AssertSetup(pulled.Result == ExchangeResult.Completed && pulled.Delivered.Count == 1, "B#2 to take one change of A's first stream from A#2");
        Assert.Contains((await w.Report(b2)).AssertAlertActive(AlertKind.PrunedHistory), a => a.Origin == stream.Site);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// M86's history up to the first write: in the world whose sites start unregistered, A registers B and deregisters it, so that it is left with no peer; it is backed
    /// up and restored rejoining, stopped before its replay, in place; 91 days pass; A#2 reboots with its wall clock about half a year ahead and the flag off, its restore
    /// unfinished. K-4 (decision 91): a restore whose loaded rows hold no row for its peer registers that peer and is not a site with no peer, so the seed's history,
    /// with no row at all, no longer leaves A#2 with no peer; a row that says the peer is deregistered is left as it is.
    /// </summary>
    private static async Task<SiteRef> RestoreOfAWhoseAcceptanceIsOwed(SpecWorld w)
    {
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.Adopted && restored.Refusal is null, "A#2 to adopt");
        var a2 = restored.Instance;
        AssertSetup((await w.Replication(a2)).Peers.All(p => p.Status == PeerStatus.Deregistered), "A#2 to be left with no peer");
        await w.Elapse(NinetyOneDays);
        await w.Clock(a2, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false) { WallClockError = TimeSpan.FromDays(182) });
        return a2;
    }

    /// <summary>The restore, left with no peer, has nothing to replay, and opens (K-4, decision 48). Nothing of this is a write of A#2's.</summary>
    private static async Task ReplayAndOpen(SpecWorld w, SiteRef a2)
    {
        var opened = await w.Act(new CompleteRestore(a2));
        AssertSetup(opened.Step == RestoreStep.Open, $"A#2 to open: {opened}");
    }

    /// <summary>
    /// M87's history up to the alert: A writes and the sites settle; B is backed up; A writes twice more and the sites settle; A is backed up whole; 91 days later A
    /// prunes what B acknowledged of its own stream and is backed up again. The whole backup is restored beside (A#2: it replays and opens), then the pruned one,
    /// stopped before its replay (A#3, A's current instance). B is restored in place from its old backup with every link to A down, and opens degraded (B#2); its links
    /// to A#2 and A#3 come up. A#3 pulls from B#2, and its request shows A#1's stream pruned below what B#2 holds: B#2's alert names A. Returns B#2, A#2 and that stream.
    /// </summary>
    private static async Task<(SiteRef B2, SiteRef OldA, OriginStream Stream)> PrunedHistoryAlertStandsAtARestoreOfB(SpecWorld w)
    {
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var stream = await w.CurrentStream(w.A);
        var backupB = await w.TakeBackup(w.B);
        var later = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later1", "Later one"));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later2", "Later two"));
        await w.Settle();
        var wholeA = await w.TakeBackup(w.A);
        await w.Elapse(NinetyOneDays);
        AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Contains(later.Changes[0]), "A to prune what B acknowledged of its stream");
        var prunedA = await w.TakeBackup(w.A);

        var a2 = await w.Restore(new RestoreBackup(wholeA) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(a2.Step == RestoreStep.Open, $"A#2 to open: {a2.Step}");
        var a3 = await w.Restore(new RestoreBackup(prunedA) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false });
        AssertSetup(a3.Step == RestoreStep.Adopted && a3.Incarnation is not null, $"A#3 to adopt: {a3.Step}");

        await w.Cut(w.B, w.A);
        await w.Cut(w.B, a2.Instance);
        await w.Cut(w.B, a3.Instance);
        var b2 = await w.Restore(new RestoreBackup(backupB) { Rejoin = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true });
        AssertSetup(b2.Step == RestoreStep.OpenDegraded, $"B#2 to open degraded: {b2.Step}");
        await w.Heal(b2.Instance, a2.Instance);
        await w.Heal(b2.Instance, a3.Instance);

        AssertSetup((await w.Pull(a3.Instance, b2.Instance)).Result == ExchangeResult.Completed, "B#2 to answer A#3's pull");
        AssertSetup((await w.Replication(b2.Instance)).Incarnations.Any(i => i.Incarnation == a3.Incarnation && i.IsCurrent), "B#2 to hold A#3 as A's current instance");
        var site = (await w.Replication(w.A)).Site;
        AssertSetup((await w.Report(b2.Instance)).Alerts.Any(a => a.Kind == AlertKind.PrunedHistory && a.IsActive && a.Origin == site), "B#2's alert of pruned history to name A");
        return (b2.Instance, a2.Instance, stream);
    }

    /// <summary>The audit event a change created, by its coordinates.</summary>
    private static async Task<AuditEventView> AuditAt(SpecWorld w, SiteRef site, ChangeRef change) =>
        (await w.Registers(site)).AuditEvents.Values.Single(e => e.Origin == change.Coordinates);

    private static async Task<SpecWorld> ModelWorld(bool registerPeers = true) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with { RegisterPeers = registerPeers }, TestContext.Current.CancellationToken));
}
