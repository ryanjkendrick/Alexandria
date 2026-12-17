using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's own tests of decision 98 for what the specification tests do not reach: when an instance may ask an older instance of its peer for a stream of its own site
// that it does not write under, whichever side of an exchange the current incarnation's report arrives on; and that an instance that goes back in an exchange applies
// nothing more of it. These run on the model alone, whichever implementation the run selects.
public sealed class DecisionNinetyEightModelTests
{
    // I-10: "the instance asks an older instance of the peer for nothing of such a stream until a report from the peer's current incarnation has arrived since its load,
    // and while it has received less of the stream than that report shows." B#2, B's current incarnation, holds three of A#1's changes and B#1, the older instance,
    // five. A's backup from before them is restored, stopped before its replay, with its link to B#2 down. Its pull of B#1 brings nothing of A#1's stream; nor after a
    // handshake with B#2, which reports three, since it has received fewer. Once its pull of B#2 brings the three, its pull of B#1 brings the other two.
    [RuleFact("I-10")]
    public async Task An_older_instance_is_asked_only_once_the_current_one_has_reported_and_as_far_as_its_report()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        var before = await w.TakeBackup(w.A);
        var b2 = await RestoreBBeside(w);
        var first = await WriteProjects(w, "first", 3);
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        var second = await WriteProjects(w, "second", 2);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, b2);
        var a2 = (await w.Restore(new RestoreBackup(before) { Rejoin = true, StopBeforeReplay = true })).Instance;
        var loaded = (await w.Replication(a2)).CursorOf(streamA)?.Received;

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(loaded, (await w.Replication(a2)).CursorOf(streamA)?.Received);
        await w.Heal(a2, b2);
        (await w.Handshake(a2, b2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(loaded, (await w.Replication(a2)).CursorOf(streamA)?.Received);
        AssertHoldsNone(await w.Registers(a2), first.Concat(second), "I-10: nothing of A#1's stream is asked of the older instance before the current one's report is reached.");

        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        var projects = (await w.Registers(a2)).Projects;
        Assert.All(first.Concat(second), p => Assert.True(projects.ContainsKey(p.Id), "the older instance serves the rest once the current one's report is reached."));
    }

    // The same, with the current incarnation's report arriving in its own request: "a report from the peer's current incarnation has arrived since its load" wherever it
    // arrived. B#2 holds none of A#1's changes past A's backup, so its report asks for nothing more. A's backup is restored with its link to B#2 down and opens degraded
    // on the operator's acknowledgement, only B#1 answering; its replay brings nothing of A#1's stream. Once B#2 pulls from A#2, A#2's pull of B#1 brings A#1's changes.
    [RuleFact("I-10", "I-6")]
    public async Task The_current_incarnations_report_in_its_own_request_lets_an_older_instance_be_asked()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var before = await w.TakeBackup(w.A);
        var b2 = await RestoreBBeside(w);
        var written = await WriteProjects(w, "written", 3);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, b2);
        var restored = await w.Restore(new RestoreBackup(before) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "A#2 to open degraded, only an older instance of B answering");
        var a2 = restored.Instance;
        AssertHoldsNone(await w.Registers(a2), written, "I-10: the replay asks nothing of A#1's stream of the older instance.");
        await w.Heal(a2, b2);

        (await w.Pull(b2, a2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);

        var projects = (await w.Registers(a2)).Projects;
        Assert.All(written, p => Assert.True(projects.ContainsKey(p.Id), "the older instance is asked once the current one has reported in its request."));
    }

    // I-10: "An instance that has gone back ... applies nothing of an exchange under way." C-133's history with B holding more of A's stream: the replay asks A's stream
    // from the backup's head naming the loaded change there, and B holds another. With A's identifier the lower, A's stream is asked before B's, and B wrote a project
    // after the sites settled: the restore stops on A's stream and does not apply B's project, which came in the same exchange. The model can stage the stop only
    // within one exchange, the replay's; nothing in the simulation runs two exchanges at once, so an exchange under way when another finds the instance gone back is
    // out of its reach.
    [RuleFact("I-10")]
    public async Task An_instance_that_goes_back_in_an_exchange_applies_nothing_more_of_it()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        await w.Settle();
        var before = await w.TakeBackup(w.A);
        await WriteProjects(w, "first", 3);
        await w.Settle();
        await w.PutBack(before);
        await WriteProjects(w, "after", 1);
        var wentBack = await w.TakeBackup(w.A);
        var later = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "later", "Later"))).Value;

        var report = await w.Restore(new RestoreBackup(wentBack) { Rejoin = true });

        Assert.Equal(RestoreStep.GoneBack, report.Step);
        Assert.False((await w.Registers(report.Instance)).Projects.ContainsKey(later.Id), "I-10: nothing more of the exchange in which the instance went back is applied.");
    }

    private static async Task<SiteRef> RestoreBBeside(SpecWorld w)
    {
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, "B#2 to open");
        return restored.Instance;
    }

    private static async Task<IReadOnlyList<EntityRef>> WriteProjects(SpecWorld w, string key, int count)
    {
        var written = new List<EntityRef>();
        for (var i = 1; i <= count; i++)
        {
            written.Add((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"{key}{i}", $"{key} {i}"))).Value);
        }

        return written;
    }

    private static void AssertHoldsNone(RegisterState registers, IEnumerable<EntityRef> projects, string because) =>
        Assert.All(projects, p => Assert.False(registers.Projects.ContainsKey(p.Id), because));

    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
