using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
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
    // logical counter could not stamp; here as uncorroborated), or a restore refused by the pruned-history check. `replication enable` there is refused as invalid, and its
    // report names no incarnation: the incarnation a report names is the one adopted, once adoption is done (the contract), and this instance adopted none. A completion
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

        AssertSetup(enabled.Refusal?.Kind == RefusalKind.Invalid, "the enable to be refused as invalid");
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

    // ---- Helpers --------------------------------------------------------------------------------------------------------------------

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
}
