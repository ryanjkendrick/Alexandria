using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.RefusedCompletionTests;

namespace Alexandria.Replication.Tests.Model;

// I-6, I-8: "A restore that a pull has told, before a completion of its own is answered, that its incarnation is retired does not adopt afresh: it stays retired (I-8), and the remedy
// is another restore." So it is whatever its peer comes to say after that pull. These tests run on the model alone, whichever implementation the run selects.
public sealed class RetiredRestoreModelTests
{
    // The restore's mark is pending when a pull tells it that a second incarnation of its site has retired its own. The peer then learns of a third, adopted above the second, and what
    // the completion's call meets is one of three. An answer names the third, which is higher than any the restore knows: the restore adopts nothing, and what it does take of the
    // answer is its mark (I-6, I-7) and the end of the alert of an earlier refusal (K-4). A peer out of reach, or one that refuses, leaves the mark pending, and the restore does not
    // open degraded on the operator's acknowledgement: it is retired, however often it is completed.
    [RuleTheory("I-6", "I-8", "K-4", "I-7")]
    [InlineData("answered", false)]
    [InlineData("answered", true)]
    [InlineData("answered after a refusal", true)]
    [InlineData("out of reach", false)]
    [InlineData("out of reach", true)]
    [InlineData("refused", true)]
    public async Task I6_a_restore_that_a_pull_told_it_is_retired_adopts_nothing_when_the_peer_names_a_later_incarnation_still(string call, bool acknowledged)
    {
        await using var w = await ModelWorld();
        var backup = await SettledBackup(w);
        await w.StopInstance(w.B);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = acknowledged })).Instance;
        var mine = (await w.Replication(a2)).CurrentIncarnation;
        await w.StartInstance(w.B);
        var second = await RestoredBesideAndKnownAtThePeer(w, backup, daysAhead: 1);
        await w.Pull(a2, w.B);
        var told = await w.Replication(a2);
        AssertSetup(told.ReadOnly == ReadOnlyReason.IncarnationRetired && told.HighWaterMark.Count == 0, "the pull to tell the restore that it is retired, its mark pending");
        if (call == "answered after a refusal")
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
            await CompleteAssertRetired();
            Assert.Empty((await w.Replication(a2)).HighWaterMark);
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        }

        var third = await RestoredBesideAndKnownAtThePeer(w, backup, daysAhead: 2);
        AssertSetup(third != second, "a later incarnation still");
        var peer = await w.Replication(w.B);
        if (call == "out of reach")
        {
            await w.StopInstance(w.B);
        }
        else if (call == "refused")
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        }

        await CompleteAssertRetired();

        var mark = (await w.Replication(a2)).HighWaterMark;
        if (call is "out of reach" or "refused")
        {
            Assert.Empty(mark);
        }
        else
        {
            Assert.Contains(mark.Keys, s => s.Incarnation == third);
            Assert.Contains(new OriginStream(peer.Site, peer.CurrentIncarnation), mark.Keys);
        }

        // K-4: a refusal leaves the fence and the alert, and an answer to a later call ends the alert alone.
        Assert.Equal((call is "refused" or "answered after a refusal", call == "refused"), await HeldOfTheLastAnswer(w, a2, w.B));

        // The remedy is another restore: neither a second completion nor one after a pull of everything opens this one.
        await CompleteAssertRetired();
        if (call.StartsWith("answered", StringComparison.Ordinal))
        {
            await w.Pull(a2, w.B);
            await CompleteAssertRetired();
        }

        async Task CompleteAssertRetired()
        {
            var logged = (await w.Log(a2)).Changes.Count;

            var completed = await w.Act(new CompleteRestore(a2));

            Assert.Equal((RestoreStep.Replaying, ReadOnlyReason.IncarnationRetired, mine), (completed.Step, completed.Refusal?.ReadOnlyReason, completed.Incarnation));
            var after = await w.Replication(a2);
            Assert.Equal((SiteMode.Maintenance, ReadOnlyReason.IncarnationRetired, mine), (after.Mode, after.ReadOnly, after.CurrentIncarnation));
            Assert.Equal(logged, (await w.Log(a2)).Changes.Count);
            (await w.Report(a2)).AssertAlertActive(AlertKind.SelfFenced);
        }
    }

    // The neighbours that make no such call. An isolated restore that was enabled took its mark, and a fresh incarnation, from the answer to the enabling's call; one stopped before its
    // replay asks for no mark. A pull tells either that it is retired, and the peer learns of a later incarnation still: a completion opens neither, and an enabling is refused as one
    // of an instance that is not open isolated, and adopts nothing.
    [RuleTheory("I-6", "I-8")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I6_an_isolated_restore_that_a_pull_told_it_is_retired_is_neither_completed_nor_enabled(bool enabled)
    {
        await using var w = await ModelWorld();
        var backup = await SettledBackup(w);
        await w.StopInstance(w.B);
        var a2 = (await w.Restore(new RestoreBackup(backup) { StopBeforeReplay = !enabled })).Instance;
        await w.StartInstance(w.B);
        if (enabled)
        {
            var step = (await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })).Step;
            AssertSetup(step == RestoreStep.Adopted, $"the enabling to go on to its replay ({step})");
        }

        var mine = (await w.Replication(a2)).CurrentIncarnation;
        await RestoredBesideAndKnownAtThePeer(w, backup, daysAhead: 1);
        await w.Pull(a2, w.B);
        AssertSetup((await w.Replication(a2)).ReadOnly == ReadOnlyReason.IncarnationRetired, "the pull to tell the restore that it is retired");
        await RestoredBesideAndKnownAtThePeer(w, backup, daysAhead: 2);
        var logged = (await w.Log(a2)).Changes.Count;

        var completed = await w.Act(new CompleteRestore(a2));
        var again = await w.Act(new EnableReplication(a2));

        Assert.Equal((RestoreStep.Replaying, ReadOnlyReason.IncarnationRetired, mine), (completed.Step, completed.Refusal?.ReadOnlyReason, completed.Incarnation));
        Assert.Equal((RefusalKind.Invalid, mine), (again.Refusal?.Kind, again.Incarnation));
        var after = await w.Replication(a2);
        Assert.Equal((SiteMode.Maintenance, ReadOnlyReason.IncarnationRetired, mine), (after.Mode, after.ReadOnly, after.CurrentIncarnation));
        Assert.Equal(logged, (await w.Log(a2)).Changes.Count);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));

    private static async Task<BackupRef> SettledBackup(SpecWorld w)
    {
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p1", "ops"));
        await w.Settle();
        return await w.TakeBackup(w.A);
    }

    /// <summary>The backup of A restored beside, its clock so many days ahead, and its incarnation told to B, which holds it as A's current one.</summary>
    private static async Task<IncarnationId> RestoredBesideAndKnownAtThePeer(SpecWorld w, BackupRef backup, int daysAhead)
    {
        var beside = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false, WallClockOffset = TimeSpan.FromDays(daysAhead) })).Instance;
        await w.Handshake(beside, w.B);
        var incarnation = (await w.Replication(beside)).CurrentIncarnation;
        AssertSetup((await w.Replication(w.B)).Incarnations.Any(i => i.Incarnation == incarnation && i.IsCurrent), "B to hold the incarnation as A's current one");
        return incarnation;
    }
}
