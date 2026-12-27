using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's own tests of decision 97 for what the specification tests do not reach: whose word is heard of a stream an instance does not write under, at a load whose
// link leads to an older instance of the peer and at a load that knows no incarnation of the peer; and an enabling answered for having gone back by a load that adopted
// nothing. These run on the model alone, whichever implementation the run selects.
public sealed class DecisionNinetySevenModelTests
{
    // I-10: "Of a stream of its own site that the instance does not write under, only the peer's current incarnation shows it ... Told of such a stream by an older one,
    // the instance goes on; neither then serves the other anything of that stream, and the rest of the exchange is as any other." C-136's history, with A restored from a
    // backup taken before it went back while its link to B#2 is down, so the incarnation call and the replay reach B#1, which holds two changes past the backup's head
    // that A wrote after going back. The load goes on, and the replay takes nothing of A#1's stream from B#1. The restore waits until B#2, the peer's current incarnation, reports;
    // it then opens. Its rows know B#2 as B's current instance, so B#1's answer to the call of the load gives no mark (I-6): it is pending until B#2 answers a completion. Decision 146
    // (1) changed this comment: the mark took B#1's head, and fell to B#2's report.
    [RuleFact("I-10", "I-6", "I-7")]
    public async Task A_restore_whose_link_reaches_an_older_instance_of_the_peer_goes_on_and_opens_once_the_current_one_reports()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        var (b2, sound, since) = await OlderInstanceHoldsMoreThanTheBackup(w);
        await w.Cut(w.A, b2);

        var restored = await w.Restore(new RestoreBackup(sound) { Rejoin = true });

        Assert.Equal(RestoreStep.Replaying, restored.Step);
        var a2 = restored.Instance;
        var held = (await w.Replication(a2)).CursorOf(streamA)?.Received;
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(held, (await w.Replication(a2)).CursorOf(streamA)?.Received);
        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);
        await AssertNotGoneBack(w, a2);

        await w.Heal(a2, b2);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        await AssertNotGoneBack(w, a2);
        var projects = (await w.Registers(a2)).Projects;
        Assert.All(since, p => Assert.False(projects.ContainsKey(p.Id), "I-10: what A wrote after going back reaches no one through the older instance."));
    }

    // I-10 with I-5: only the peer's current incarnation "as this site knows that incarnation once the report is merged", and a site that holds no row for a site "knows
    // no incarnation of that site". In the unregistered world A has never pulled B and holds no row for B. A is backed up, writes, and registers B, which receives the
    // change; A is put back to the backup, which holds neither B's registration nor its row, writes another change there, and is backed up again. Restored with rejoin,
    // its load hears no instance of B of A#1's stream and adopts, though B holds another change where its loaded rows end. The replay's pull brings B's row, from which B
    // is heard as B's current incarnation, and that pull stops it in its replay.
    [RuleFact("I-10", "I-5", "I-9")]
    public async Task A_load_that_knows_no_incarnation_of_its_peer_hears_none_until_the_peers_row_arrives()
    {
        await using var w = await ModelWorld(WorldSpec.TwoSites with { RegisterPeers = false });
        var siteB = (await w.Replication(w.B)).Site;
        var before = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "Seen"));
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(before);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since"));
        var wentBack = await w.TakeBackup(w.A);
        AssertSetup((await w.Replication(w.A)).Incarnations.All(i => i.Site != siteB), "A to know no incarnation of B");

        var restored = await w.Restore(new RestoreBackup(wentBack) { Rejoin = true, StopBeforeReplay = true });

        Assert.NotEqual(RestoreStep.GoneBack, restored.Step);
        Assert.NotNull(restored.Incarnation);
        var a2 = restored.Instance;
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.GoneBack);
        Assert.Equal(RestoreStep.GoneBack, (await w.Act(new CompleteRestore(a2))).Step);
        Assert.Equal(SiteMode.GoneBack, (await w.Replication(a2)).Mode);
    }

    // I-10: "An instance that has gone back ... answers a completion and an enabling for that, before any other reason" (decision 97), and I-9: one that adopted nothing
    // refuses writes as not adopted. C-133's load, stopped before its adoption, answers an enabling with its step and that refusal, asks the peer nothing, and changes
    // nothing.
    [RuleFact("I-10", "I-9")]
    public async Task An_enabling_of_a_load_that_stopped_before_its_adoption_is_answered_for_having_gone_back_as_not_adopted()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var before = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "Seen"));
        await w.Settle();
        await w.PutBack(before);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since"));
        var wentBack = await w.TakeBackup(w.A);
        var stopped = await w.Restore(new RestoreBackup(wentBack) { Rejoin = true });
        AssertSetup(stopped.Step == RestoreStep.GoneBack && stopped.Incarnation is null, "the load to stop before its adoption");
        var a2 = stopped.Instance;

        var enabled = await w.Act(new EnableReplication(a2));

        Assert.Equal(RestoreStep.GoneBack, enabled.Step);
        Assert.Equal(RefusalKind.NotAdopted, enabled.Refusal?.Kind);
        Assert.Null(enabled.Incarnation);
        var r = await w.Replication(a2);
        Assert.Equal(SiteMode.GoneBack, r.Mode);
        Assert.Equal(RestoreStep.GoneBack, r.RestoreStep);
        Assert.Contains((await w.Report(a2)).AssertAlertActive(AlertKind.GoneBack), a => a.Origin == siteB);
    }

    /// <summary>
    /// C-136's history, the older instance holding more: B restored beside its running instance (B#2); A writes three projects, received by B#2 alone; a backup of A; A
    /// put back to before them, writing five others, received by B#1 alone. Returns B#2, the backup and the five.
    /// </summary>
    private static async Task<(SiteRef Current, BackupRef Sound, IReadOnlyList<EntityRef> Since)> OlderInstanceHoldsMoreThanTheBackup(SpecWorld w)
    {
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, "B#2 to open");
        var b2 = restored.Instance;
        var before = await w.TakeBackup(w.A);
        for (var i = 1; i <= 3; i++)
        {
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"kept{i}", $"Kept {i}"));
        }

        await w.Pull(b2, w.A);
        await w.Pull(w.A, b2);
        var sound = await w.TakeBackup(w.A);
        await w.PutBack(before);
        var since = new List<EntityRef>();
        for (var i = 1; i <= 5; i++)
        {
            since.Add((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"since{i}", $"Since {i}"))).Value);
        }

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Registers(w.B)).Projects.ContainsKey(since[^1].Id), "B#1 to hold what A wrote after going back");
        return (b2, sound, since);
    }

    private static async Task AssertNotGoneBack(SpecWorld w, SiteRef instance)
    {
        Assert.NotEqual(SiteMode.GoneBack, (await w.Replication(instance)).Mode);
        (await w.Report(instance)).AssertNoActiveAlert(AlertKind.GoneBack);
    }

    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
