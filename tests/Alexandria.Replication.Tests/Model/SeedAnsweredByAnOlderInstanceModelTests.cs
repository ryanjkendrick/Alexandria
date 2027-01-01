using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_0.SeedOverWaitingChangeTests;

namespace Alexandria.Replication.Tests.Model;

// I-7, I-6: a seed whose adoption is attempted twice, and each attempt answered by another instance of its exporter. A seed "takes its mark from the answer to its load's call, whichever instance gives
// it", and opens short of a mark only over changes "that the exporter's current incarnation said, in the report the marks were taken from or a later one, that it holds in the buffer for a missing
// dependency as well". These tests run on the model alone, whichever implementation the run selects.
public sealed class SeedAnsweredByAnOlderInstanceModelTests
{
    private static readonly TimeSpan OutOfAgreement = TimeSpan.FromHours(1);

    // A#3 is A's current instance and A#2 an older one that still runs; both hold an update of A#1's waiting for a page that no instance serves, which B's first instance wrote. It is of no stream of B's,
    // which B's seed would ask the older one for nothing of (I-10). B is seeded from A#3 while its time is uncorroborated and A#3's
    // clock does not agree: A#3 names the update as it answers, and the adoption is refused. A#2, whose clock agrees, answers the next attempt, and the marks are its. What A#3 named came in an earlier
    // report than they did, and A#3 may have been served the page since: the seed waits until A#3 has named the update again. Where A#3 answers the second attempt too, the seed opens at once.
    [RuleTheory("I-7", "I-6", "T-5")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task I7_a_seed_opens_over_nothing_that_was_named_before_its_marks_were_taken(bool theOlderAnswers, bool atAStart)
    {
        var redirected = default(IPeerChannel);
        var hosts = new JudgingInPartsModelTests.WatchedHosts { OnTheLinkOfALoad = link => new Redirected(link, () => redirected), LoadsOfSeedsToo = true };
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]) }, TestContext.Current.CancellationToken));
        var (older, page, update) = await AnUpdateOfTheExportersWaits(w);
        var siteB = (await w.Replication(w.B)).Site;
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(older)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"A#3 to open degraded ({restored.Step})");
        var current = restored.Instance;
        (await w.Replication(current)).AssertBufferHolds(update, BufferReason.MissingDependencies);
        var seed = await w.ExportSeed(current);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Clock(current, new ClockStep.JumpWallClock(OutOfAgreement));
        var loaded = await w.SeedFrom(seed, w.B, stop: true);
        AssertSetup(loaded is { Refusal.ReadOnlyReason: ReadOnlyReason.ClockUncorroborated, Incarnation: null }, "the seed's adoption to be refused as uncorroborated");
        var b2 = loaded.Instance;

        await w.Clock(current, new ClockStep.JumpWallClock(-OutOfAgreement));
        redirected = theOlderAnswers ? new JudgingInPartsModelTests.Channel(hosts.HostOf(older), siteB, older) : null;
        if (atAStart)
        {
            await w.Clock(b2, new ClockStep.RestartService(TimeSpan.Zero));
        }
        else
        {
            await w.Act(new CompleteRestore(b2));
        }

        var adopted = await w.Replication(b2);
        AssertSetup(adopted.CurrentIncarnation != default && adopted.Mode == SiteMode.Maintenance, $"the next attempt to adopt ({adopted.Mode}, {adopted.RestoreStep})");
        Assert.Equal(update.Coordinates.Sequence, adopted.HighWaterMark[update.Coordinates.Stream]); // "whichever instance gives it", and it is not pending.
        await w.Heal(b2, older);
        (await w.Pull(b2, older)).AssertExchange(ExchangeResult.Completed);
        (await w.Replication(b2)).AssertBufferHolds(update, BufferReason.MissingDependencies);

        if (theOlderAnswers)
        {
            await AssertStaysInReplay(w, b2); // "one that the exporter's current incarnation said".
            await w.Heal(b2, current);
            (await w.Handshake(b2, current)).AssertExchange(ExchangeResult.Completed);
        }

        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b2))).Step);
        var lost = Assert.Single((await w.Report(b2)).AssertAlertActive(AlertKind.LostHistory));
        Assert.Equal([update.Id], lost.Changes.Select(c => c.Id));
        Assert.Equal([page], lost.Subjects);
    }

    /// <summary>A#1 updates a page of B's and is lost; A#2, restored from before it received the page, has the update alone from B, whose first instance is stopped then, and the page with it.</summary>
    private static async Task<(SiteRef A2, EntityRef Page, ChangeRef Update)> AnUpdateOfTheExportersWaits(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Missing", "Lost with B's first instance"))).Value.Page;
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var update = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "Waits" })).Last();
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"A#2 to open degraded ({restored.Step})");
        await w.Heal(restored.Instance, w.B);
        await w.PullThrough(restored.Instance, w.B, update);
        (await w.Replication(restored.Instance)).AssertBufferHolds(update, BufferReason.MissingDependencies);
        await w.StopInstance(w.B);
        return (restored.Instance, page, update);
    }

    /// <summary>A link that another may take the place of.</summary>
    private sealed class Redirected(IPeerChannel link, Func<IPeerChannel?> to) : IPeerChannel
    {
        public SiteRef Peer => (to() ?? link).Peer;

        public Task<ExchangeMessage?> Send(ExchangeMessage request) => (to() ?? link).Send(request);
    }
}
