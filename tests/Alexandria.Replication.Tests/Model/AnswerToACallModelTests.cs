using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.AnswerToTheCallTests;

namespace Alexandria.Replication.Tests.Model;

// I-5, I-6, K-4: what a completion or an enabling records of the answer to its read-only incarnation call, where more than one of these rules has a part in it. A is the site restored
// and B its peer, whose current instance A's loaded rows know nothing of. These tests run on the model alone, whichever implementation the run selects.
public sealed class AnswerToACallModelTests
{
    // I-6: "the completion answers that the restore replays, with the refusal, and the mark stays pending." I-5: what the answer says of the peer's incarnations is merged, "though its
    // fresh adoption be refused", and what it says of the site's own is not. K-4: it "registers the peer only in the fresh adoption made on it". The restore was stopped before its
    // replay. The refusal is of a clock that has jumped, and the next completion, with the clock put right, adopts and registers.
    // Where A's backup holds a row for B and of its site, what is learned shows at once.
    [RuleTheory("I-6", "I-5", "K-4", "T-5")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task I6_a_completion_refused_at_its_fresh_adoption_replays_learns_of_the_peer_and_registers_nobody(bool registered)
    {
        await using var w = await ModelWorld(registered);
        if (registered)
        {
            await w.Settle();
        }

        var backup = await w.TakeBackup(w.A);
        if (!registered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        }

        await w.Settle();
        var second = await w.TakeBackup(w.A);
        var b2 = await RestoredB(w, replace: false);
        await w.Cut(w.A, w.B);
        await w.Cut(w.A, b2);
        await w.StopInstance(b2);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true })).Instance;
        var mine = (await w.Replication(a2)).CurrentIncarnation;
        await w.Elapse(TimeSpan.FromMinutes(1));
        await w.StartInstance(b2);
        var later = await InstanceBesideHeardOfBy(w, second, b2);
        await w.Clock(a2, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(10)));
        await w.Heal(a2, b2);

        var refused = await w.Act(new CompleteRestore(a2));

        Assert.Equal((RestoreStep.Replaying, ReadOnlyReason.ClockJumped, mine), (refused.Step, refused.Refusal?.ReadOnlyReason, refused.Incarnation));
        var after = await w.Replication(a2);
        Assert.Equal((RestoreStep.Replaying, SiteMode.Maintenance, mine), (after.RestoreStep, after.Mode, after.CurrentIncarnation));
        Assert.Empty(after.HighWaterMark);
        Assert.Null(after.IncarnationOf(later));
        var b = await w.Replication(b2);
        Assert.Equal(registered, after.PeerOf(b.Site) is not null);
        if (registered)
        {
            Assert.True(after.IncarnationOf(b.CurrentIncarnation)?.IsCurrent);
        }

        await w.Clock(a2, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(-10)));
        var completed = await w.Act(new CompleteRestore(a2));

        after = await w.Replication(a2);
        Assert.Null(completed.Refusal);
        Assert.NotEqual(mine, after.CurrentIncarnation);
        Assert.Equal(PeerStatus.Enabled, after.PeerOf(b.Site)?.Status);
        var registrations = (await w.Registers(a2)).AuditEvents.Values.Where(e => e.Action == AuditActions.PeerChanged && e.Origin.Stream.Site == after.Site).ToList();
        if (registered)
        {
            Assert.DoesNotContain(registrations, e => e.Origin.Stream.Incarnation == after.CurrentIncarnation);
        }
        else
        {
            Assert.Equal(after.CurrentIncarnation, Assert.Single(registrations).Origin.Stream.Incarnation);
        }
    }

    // I-5: a completion that the answer does not stop merges what it says of the peer's incarnations, that of a retired restore too, which goes on being pulled into. (Decision 146 (1)
    // changed what is expected of its mark: the instance that answers it is an older one of its peer by then, and gives none, where it gave one before.) An enabling that adopts nothing does the same. Of the site's own incarnations neither learns: the retired restore is named one later still, and the enabled one
    // an earlier one that it had not heard of.
    [RuleTheory("I-5", "I-8", "I-6")]
    [InlineData("a completion of a retired restore")]
    [InlineData("an enabling")]
    public async Task I5_an_answer_on_which_nothing_is_adopted_tells_of_the_peers_incarnations_and_not_of_the_sites_own(string call)
    {
        await using var w = await ModelWorld(registered: true);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var enabling = call == "an enabling";
        IncarnationId? named = enabling ? await InstanceBesideHeardOfBy(w, backup, w.B) : null;
        await w.Elapse(TimeSpan.FromMinutes(1));
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = !enabling, StopBeforeReplay = !enabling })).Instance;
        var mine = (await w.Replication(a2)).CurrentIncarnation;
        if (!enabling)
        {
            await w.Elapse(TimeSpan.FromMinutes(1));
            await InstanceBesideHeardOfBy(w, backup, w.B);
            await w.Heal(a2, w.B);
            await w.Pull(a2, w.B);
            AssertSetup((await w.Replication(a2)).ReadOnly == ReadOnlyReason.IncarnationRetired, "the pull to tell the restore that it is retired");
        }

        var older = (await w.Replication(w.B)).CurrentIncarnation;
        await w.Cut(a2, w.B);
        var b2 = await RestoredB(w, replace: enabling);
        var b = await w.Replication(b2);
        if (enabling)
        {
            await w.Heal(a2, b2);
        }
        else
        {
            // The restore goes on calling the instance it pulled from, which has heard by now, from the latest instance of A, that it is retired itself.
            await w.Elapse(TimeSpan.FromMinutes(1));
            var a3 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
            named = (await w.Replication(a3)).CurrentIncarnation;
            foreach (var instance in new[] { b2, w.B })
            {
                await w.Heal(a3, instance);
                await w.Handshake(a3, instance);
            }

            await w.Heal(a2, w.B);
        }

        var report = enabling ? await w.Act(new EnableReplication(a2) { StopBeforeReplay = true }) : await w.Act(new CompleteRestore(a2));

        Assert.Equal((enabling ? RestoreStep.Adopted : RestoreStep.Replaying, mine), (report.Step, report.Incarnation));
        var after = await w.Replication(a2);
        Assert.Equal(enabling, after.HighWaterMark.Count != 0);
        Assert.True(after.IncarnationOf(b.CurrentIncarnation)?.IsCurrent);
        Assert.Equal((false, true), (after.IncarnationOf(older)?.IsCurrent, after.IncarnationOf(older)?.Fence is not null));
        Assert.Null(after.IncarnationOf(named!.Value));
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    private static async Task<SpecWorld> ModelWorld(bool registered) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider())
            .CreateAsync(WorldSpec.TwoSites with { RegisterPeers = registered }, TestContext.Current.CancellationToken));

    /// <summary>B restored from what it holds now, under a new incarnation, and open; beside the instance it was, or in its place.</summary>
    private static async Task<SiteRef> RestoredB(SpecWorld w, bool replace)
    {
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = replace, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step is RestoreStep.Open or RestoreStep.OpenDegraded, $"the restored B to open ({restored.Step})");
        return restored.Instance;
    }
}
