using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// Decision 49: "an isolated restore asks no peer, captures no mark and completes as opened isolated". I-6 (decision 146): "At a restore that has not opened, a mark that an instance gave before the
// site knew it to be an older one is pending again from then on": of an isolated restore no instance gave one, so none is pending, whatever it learns of the instance that answered its load. In each
// history B is restored isolated while A#1 answers, A is seeded, and B#2, still in maintenance, pulls from A#2 and so learns that A#1 is an older instance. These tests run on the model alone.
public sealed class IsolatedRestoreTakesNoMarkModelTests
{
    // The completion asks nothing, takes no mark and adopts nothing, and leaves the restore open isolated: whether A#2 would answer it, is out of reach, or knows by now an incarnation of B's site
    // adopted above the restore's own, for which only "a restore whose mark was pending ... adopts afresh". All of that is for the enabling, which does ask.
    [RuleTheory("I-6", "I-7")]
    [InlineData(false, "in reach")]
    [InlineData(false, "out of reach")]
    [InlineData(false, "names a later incarnation")]
    [InlineData(true, "in reach")]
    [InlineData(true, "out of reach")]
    [InlineData(true, "names a later incarnation")]
    public async Task I6_an_isolated_restore_takes_no_mark_at_its_completion_once_it_knows_who_answered_its_load_for_an_older_instance(bool adoptsAtAStart, string peer)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts, adoptsAtAStart);
        var h = await RestoredIsolatedAndPeerSeeded(w, hosts, adoptsAtAStart);
        if (peer != "in reach")
        {
            await w.Cut(h.B, h.A);
        }

        var later = default(IncarnationId);
        if (peer == "names a later incarnation")
        {
            await w.Cut(w.B, h.A); // the instance beside starts with the links of the one that was backed up.
            await w.Elapse(TimeSpan.FromMinutes(1));
            later = await AnswerToTheCallTests.InstanceBesideHeardOfBy(w, h.OfB, h.A);
            await w.Heal(h.B, h.A);
        }

        var before = await w.Replication(h.B);

        var completed = await w.Act(new CompleteRestore(h.B));

        Assert.Equal((RestoreStep.OpenIsolated, before.CurrentIncarnation, null), (completed.Step, completed.Incarnation, completed.Refusal));
        var after = await w.Replication(h.B);
        Assert.Empty(after.HighWaterMark);
        Assert.Equal((SiteMode.OpenIsolated, before.CurrentIncarnation), (after.Mode, after.CurrentIncarnation));
        Assert.Equal((before.Incarnations, before.Peers), (after.Incarnations, after.Peers));

        await w.Heal(h.B, h.A);
        Assert.Equal(RestoreStep.Adopted, (await w.Act(new EnableReplication(h.B) { StopBeforeReplay = true })).Step);
        var enabled = await w.Replication(h.B);
        Assert.NotEmpty(enabled.HighWaterMark);
        Assert.Equal(later != default, enabled.CurrentIncarnation != before.CurrentIncarnation);
        Assert.Equal(later != default, enabled.IncarnationOf(later) is { IsCurrent: false });
        (await w.Pull(h.B, h.A)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(h.B))).Step);
    }

    // K-4: B#2 then deregisters its peer and is enabled: "it goes on instead as at a site with no peer", with nothing to wait for. A mark thought to be A#1's would be pending for good, since nobody
    // is left to ask.
    [RuleTheory("I-6", "K-4")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task K4_an_isolated_restore_enabled_with_no_peer_left_waits_for_no_mark(bool adoptsAtAStart)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts, adoptsAtAStart);
        var h = await RestoredIsolatedAndPeerSeeded(w, hosts, adoptsAtAStart);
        await w.Cut(h.B, h.A);
        Assert.Equal(RestoreStep.OpenIsolated, (await w.Act(new CompleteRestore(h.B))).Step);
        await w.ActAssertCommitted(new ConfigurePeer(h.B, w.Admin, h.A, PeerAction.Deregister));

        Assert.Equal(RestoreStep.Adopted, (await w.Act(new EnableReplication(h.B) { StopBeforeReplay = true })).Step);

        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(h.B))).Step);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    /// <param name="OfB">The backup that B was restored from.</param>
    private sealed record Sites(SiteRef A, SiteRef B, BackupRef OfB);

    /// <summary>
    /// B is backed up and exports a seed, and is restored isolated from the backup, stopped before its replay: A#1 answers its load, or, where the load was refused for its clock while A#1 was out of
    /// reach, the start that adopts. A is seeded from B's seed, and B#2 pulls from A#2.
    /// </summary>
    private static async Task<Sites> RestoredIsolatedAndPeerSeeded(SpecWorld w, JudgingInPartsModelTests.WatchedHosts hosts, bool adoptsAtAStart)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var seed = await w.ExportSeed(w.B);
        var older = (await w.CurrentStream(w.A)).Incarnation;
        var restore = new RestoreBackup(backup) { Rejoin = false, StopBeforeReplay = true };
        SiteRef b2;
        if (adoptsAtAStart)
        {
            await w.Cut(w.A, w.B);
            var refused = await w.Restore(restore with { WallClockOffset = TimeSpan.FromHours(1) });
            b2 = refused.Instance;
            AssertSetup(refused is { Incarnation: null, Refusal: not null }, $"the adoption to be refused at the load ({refused})");
            await w.Heal(w.A, b2);
            await w.Clock(b2, new ClockStep.JumpWallClock(-TimeSpan.FromHours(1)));
            await hosts.HostOf(b2).Stop();
            await hosts.HostOf(b2).Start();
        }
        else
        {
            b2 = (await w.Restore(restore)).Instance;
        }

        var adopted = await w.Replication(b2);
        AssertSetup(adopted.Mode == SiteMode.Maintenance && adopted.CurrentIncarnation != default, $"B#2 to have adopted, and not to be open ({adopted.Mode})");
        Assert.Empty(adopted.HighWaterMark);
        var a2 = (await w.SeedFrom(seed, w.A)).Instance;

        (await w.Pull(b2, a2)).AssertExchange(ExchangeResult.Completed);

        var pulled = await w.Replication(b2);
        AssertSetup(pulled.IncarnationOf(older) is { IsCurrent: false }, "B#2 to know A#1 for an older instance of A");
        Assert.Equal((RestoreStep.Adopted, 0), (pulled.RestoreStep, pulled.HighWaterMark.Count));
        return new Sites(a2, b2, backup);
    }

    private static async Task<SpecWorld> World(JudgingInPartsModelTests.WatchedHosts hosts, bool unsynchronisedB)
    {
        var spec = WorldSpec.TwoSites;
        return SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(
            unsynchronisedB
                ? spec with { Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "B" ? s with { OperatingSystemSynchronised = false } : s)) }
                : spec,
            TestContext.Current.CancellationToken));
    }
}
