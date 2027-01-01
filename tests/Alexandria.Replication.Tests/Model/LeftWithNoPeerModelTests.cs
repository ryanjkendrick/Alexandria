using System.Text;
using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// K-4, I-7, D-10 (decision 157): a restore whose rows hold its one peer deregistered, and a purge that itself waits for a missing dependency. These tests run on the model alone, whichever
// implementation the run selects. A site that holds no peer row is not left with no peer (C-146): it asks the link that it was given.
public sealed class LeftWithNoPeerModelTests
{
    private static readonly TimeSpan PastTheBound = TimeSpan.FromHours(25);
    private static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000c2001")));

    // K-4: it "opens, not degraded, over whatever waits", though the operator has acknowledged that it may open degraded, and though the change that it lacks is one that its own mark asks for: nobody is
    // going to bring it. Where the peer is registered, the same restore out of its reach does wait.
    [RuleTheory("K-4", "I-7", "D-10")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task K4_a_restore_left_with_no_peer_opens_over_what_waits_and_one_that_has_a_peer_does_not(bool deregistered, bool atACompletion)
    {
        await using var w = await World();
        var (a2, page, waiting) = await PageOfAProjectThatIsMissing(w);
        if (deregistered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, a2, PeerAction.Deregister));
        }

        var backup = await w.TakeBackup(w.B);
        await w.Cut(a2, w.B);

        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = atACompletion, OpenDegradedIfUnreachable = deregistered });
        if (atACompletion)
        {
            AssertSetup(report.Step == RestoreStep.Adopted, $"the restore to stop before its replay ({report.Step})");
            report = await w.Act(new CompleteRestore(report.Instance));
        }

        var state = await w.Replication(report.Instance);
        state.AssertBufferHolds(waiting, BufferReason.MissingDependencies);
        if (!deregistered)
        {
            Assert.Equal((RestoreStep.Replaying, SiteMode.Maintenance), (report.Step, state.Mode));
            return;
        }

        Assert.Equal((RestoreStep.Open, SiteMode.Open), (report.Step, state.Mode));
        var lost = Assert.Single((await w.Report(report.Instance)).AssertAlertActive(AlertKind.LostHistory));
        Assert.Equal([page], lost.Subjects);
        Assert.Equal([waiting.Id], lost.Changes.Select(c => c.Id));
    }

    /// <summary>When the site reports what its buffer lacks.</summary>
    public enum Reports
    {
        /// <summary>A site that runs on, once the bound has passed.</summary>
        AfterTheBound,

        /// <summary>A seed from it, whose exporter waits for the same.</summary>
        AtASeedsOpening,
    }

    // D-10: such a purge "accounts for nothing, and is itself reported as lost history, and so is what waits for its entity", wherever lost history is reported. The purge of a page that the site lacks is
    // altered on its way to depend on another page as well, and a change of the page waits for it.
    [RuleTheory("D-10", "I-7")]
    [InlineData(Reports.AfterTheBound)]
    [InlineData(Reports.AtASeedsOpening)]
    public async Task D10_a_purge_that_waits_for_a_missing_dependency_accounts_for_nothing_wherever_lost_history_is_reported(Reports reports)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Value;
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Missing", "Text"))).Value.Page;
        var a2 = await Replaced(w);
        var renamed = (await w.ActAssertCommitted(new UpdatePage(a2, w.Admin, page) { Title = "Renamed" })).Last();
        (await w.PullThrough(w.B, a2, renamed)).AssertExchange(ExchangeResult.Completed);
        var purge = (await w.ActAssertCommitted(new Expunge(a2, w.Admin, ExpungeTarget.Of(page), "removed"))).Changes[0];
        var (host, link) = (hosts.HostOf(w.B), new DependsOnAnotherToo(new JudgingInPartsModelTests.Channel(hosts.HostOf(a2), (await w.Replication(w.B)).Site, a2), purge));
        Assert.Equal(ExchangeResult.Completed, (await host.OpenPull(link)).Result);
        Assert.Equal(ExchangeResult.Completed, (await host.PullChanges(link, new StreamFetch(purge.Coordinates.Stream, purge.Coordinates.Sequence))).Result);
        var held = await w.Replication(w.B);
        held.AssertBufferHolds(renamed, BufferReason.MissingDependencies);
        Assert.Contains(NeverArrives, held.AssertBufferHolds(purge, BufferReason.MissingDependencies).MissingDependencies);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);

        var at = w.B;
        if (reports == Reports.AfterTheBound)
        {
            await w.Elapse(PastTheBound);
        }
        else
        {
            var seeded = await w.SeedFrom(w.B, a2);
            Assert.Equal(RestoreStep.Open, seeded.Step);
            at = seeded.Instance;
            (await w.Replication(at)).AssertBufferHolds(purge, BufferReason.MissingDependencies);
        }

        var lost = Assert.Single((await w.Report(at)).AssertAlertActive(AlertKind.LostHistory));
        Assert.Equal(new HashSet<ChangeId> { renamed.Id, purge.Id }, lost.Changes.Select(c => c.Id).ToHashSet());
        Assert.Equal(new HashSet<EntityRef> { page, NeverArrives }, lost.Subjects.ToHashSet());
        (await w.Report(at)).AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    private static async Task<SpecWorld> World(JudgingInPartsModelTests.WatchedHosts? hosts = null)
    {
        var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts ?? new JudgingInPartsModelTests.WatchedHosts(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        await w.Settle();
        return w;
    }

    /// <summary>A#2 writes a page in a project that A#1 created and B has not received, and B receives the page's creation alone.</summary>
    private static async Task<(SiteRef Current, EntityRef Missing, ChangeRef Waiting)> PageOfAProjectThatIsMissing(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "missing", "Missing"))).Value;
        var a2 = await Replaced(w);
        var waiting = (await w.ActAssertCommitted(new CreatePage(a2, w.Admin, project, "Waits", "Text"))).Changes[0];
        (await w.PullThrough(w.B, a2, waiting)).AssertExchange(ExchangeResult.Completed);
        (await w.Replication(w.B)).AssertBufferHolds(waiting, BufferReason.MissingDependencies);
        return (a2, project, waiting);
    }

    private static async Task<SiteRef> Replaced(SpecWorld w)
    {
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"A#2 to open ({restored.Step})");
        return restored.Instance;
    }

    /// <summary>A link on which the purge comes to depend on <see cref="NeverArrives"/> as well.</summary>
    private sealed class DependsOnAnotherToo(IPeerChannel link, ChangeRef purge) : IPeerChannel
    {
        public SiteRef Peer => link.Peer;

        public async Task<ExchangeMessage?> Send(ExchangeMessage request)
        {
            var answer = (JsonObject)JsonNode.Parse(Encoding.UTF8.GetString((await link.Send(request))!.Content.Span))!;
            foreach (var change in (answer["Changes"] as JsonArray ?? []).Where(c => Guid.Parse((string)c!["Id"]!) == purge.Id.Value))
            {
                ((JsonArray)change!["Deps"]!).Add((JsonNode)$"{NeverArrives.Kind.Name}:{NeverArrives.Id.Value:D}");
            }

            return new ExchangeMessage(Encoding.UTF8.GetBytes(answer.ToJsonString()));
        }
    }
}
