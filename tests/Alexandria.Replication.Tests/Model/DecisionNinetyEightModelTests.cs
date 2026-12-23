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

    // I-10: an instance "admits nothing from" an older instance of the peer, of a stream of its own site that it does not write under, "until the peer's current incarnation
    // has reported to it since its load"; such a report counts "where the site, as it makes the comparison, knows the instance that gave it as the peer's current
    // incarnation, and so holds the peer's row (I-5)". A#1 holds no row of B when it pulls from B#1, so at the handshake it knows B#1 as neither older nor current. B's
    // stream comes first, B's identifier being the lower, and brings the row, with what the handshake said of B's incarnations (I-5): B#2 is current and B#1 an older
    // instance. From then on A#1 takes nothing of A#2's stream from B#1, in the same pull; it takes it from B#2, which reports for itself. The pull is run whole, by the
    // puller's own loop, and in batches of one change.
    [RuleTheory("I-10", "I-5")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_pull_that_brings_the_peers_row_takes_nothing_more_from_the_instance_the_row_shows_to_be_an_older_one(bool oneByOne)
    {
        await using var w = await ModelWorld(WorldSpec.TwoSites with
        {
            Sites = new ValueList<SiteSpec>([new SiteSpec("A") { Id = SpecWorld.HighSiteId }, new SiteSpec("B") { Id = SpecWorld.LowSiteId }]),
            RegisterPeers = false,
        });
        var siteB = (await w.Replication(w.B)).Site;
        await w.Elapse(TimeSpan.FromSeconds(1));
        var a2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true, ReplaceInstance = false })).Instance;
        await w.Pull(a2, w.B);
        await w.Act(new CompleteRestore(a2));
        await w.Pull(w.B, a2);
        var b2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false })).Instance;
        await w.Pull(b2, a2);
        await w.Act(new CompleteRestore(b2));
        await w.Pull(a2, b2);
        await w.Pull(w.B, a2);
        var streamA2 = await w.CurrentStream(a2);
        var second = (await w.Replication(b2)).CurrentIncarnation;
        AssertSetup((await w.Replication(w.B)).CursorOf(streamA2)?.Received > Sequence.Zero, "B#1 to hold changes of A#2");
        AssertSetup(!(await w.Registers(w.A)).SiteRows.ContainsKey(siteB), "A#1 to hold no row of B");

        var pull = await w.Pull(w.A, w.B, new PullSelection.Everything(), p => oneByOne ? p with { BatchSize = 1 } : p);

        pull.AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.A)).Incarnations.Any(i => i.Incarnation == second && i.IsCurrent), "A#1 to learn B#2 as B's current incarnation in the pull");
        Assert.DoesNotContain(pull.Delivered, d => d.Change.Coordinates.Stream == streamA2);
        Assert.DoesNotContain((await w.Log(w.A)).Changes, c => c.Envelope.Coordinates.Stream == streamA2);

        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.Contains((await w.Log(w.A)).Changes, c => c.Envelope.Coordinates.Stream == streamA2);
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
