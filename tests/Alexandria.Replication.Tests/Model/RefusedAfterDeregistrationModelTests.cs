using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.RefusedCompletionTests;

namespace Alexandria.Replication.Tests.Model;

// K-4, K-2 (decision 153): a refusal that is recorded after the site has itself deregistered the peer, and not registered it again, records nothing. The answers are held back on the model's own
// host. Here B is the site and A the peer: A refuses B as deregistered once it has deregistered it, as not registered in the world in which the first site registers nobody, and for the rule version once
// it runs a build whose minimum is above B's (decision 161). These tests run on the model alone, whichever implementation the run selects.
public sealed class RefusedAfterDeregistrationModelTests
{
    /// <summary>The request that A refuses.</summary>
    public enum Refused
    {
        Handshake,
        RequestForChanges,
    }

    // "The refusal, as deregistered or as not registered, whichever call it answers, fences nothing and raises no alert. A pull so refused still answers with the refusal (I-9) and stores the counter.
    // The site goes on writing and can register the peer again", "a registration again finds no fence, and the next exchange says whether the peer still refuses".
    [RuleTheory("K-4", "K-2", "I-9")]
    [InlineData(ExchangeResult.RefusedDeregistered, Refused.Handshake)]
    [InlineData(ExchangeResult.RefusedDeregistered, Refused.RequestForChanges)]
    [InlineData(ExchangeResult.NotRegistered, Refused.Handshake)]
    [InlineData(ExchangeResult.RefusedRuleVersion, Refused.Handshake)]
    public async Task K4_a_pull_refused_after_the_site_deregistered_the_peer_records_nothing_but_the_counter(ExchangeResult refusal, Refused request)
    {
        var (w, hosts) = await World(refusal);
        await using var _ = w;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "served", "Served"))).Last();
        var site = hosts.HostOf(w.B);
        if (request == Refused.RequestForChanges)
        {
            var opened = await site.OpenPull(Link(w, hosts, await SiteOfB(w)));
            AssertSetup(opened.Result == ExchangeResult.Completed && opened.Streams.Any(s => s.Stream == project.Coordinates.Stream), "the handshake to select A's stream");
        }

        await Refuse(w, refusal);
        var stored = TimeSpan.Zero;
        var link = Link(w, hosts, await SiteOfB(w), async () =>
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
            stored = await StoppedRestoreTests.Stored(w, w.B);
            await w.Elapse(TimeSpan.FromMinutes(10));
        });

        var result = request == Refused.Handshake
            ? (await site.OpenPull(link)).Result
            : (await site.PullChanges(link, new StreamFetch(project.Coordinates.Stream, project.Coordinates.Sequence))).Result;

        Assert.Equal(refusal, result);
        Assert.Equal(stored + TimeSpan.FromMinutes(10), await StoppedRestoreTests.Stored(w, w.B));
        await AssertHeard(w, w.B, null);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "alone", "Written alone"));

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        await AssertHeard(w, w.B, null);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "again", "Written with A registered"));
        (await w.Pull(w.B, w.A)).AssertExchange(refusal);
        await AssertHeard(w, w.B, refusal);
    }

    // "If the site has registered the peer again before the refusal arrives, the peer is registered, and the refusal is recorded as any other": the check is of how the peer stands, not of whether it
    // was deregistered since the call began.
    [RuleTheory("K-4", "I-9")]
    [InlineData(ExchangeResult.RefusedDeregistered)]
    [InlineData(ExchangeResult.NotRegistered)]
    public async Task K4_a_refusal_that_arrives_once_the_peer_is_registered_again_is_recorded(ExchangeResult refusal)
    {
        var (w, hosts) = await World(refusal);
        await using var _ = w;
        await Refuse(w, refusal);
        var link = Link(w, hosts, await SiteOfB(w), async () =>
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
            await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        });

        Assert.Equal(refusal, (await hosts.HostOf(w.B).OpenPull(link)).Result);

        await AssertHeard(w, w.B, refusal);
    }

    // "An enabling whose call was so refused goes on as at a site with no peer, whichever of the two refusals it was, and does not stay open isolated as a refused one does": it opens, writes, and
    // registers the peer again.
    [RuleTheory("K-4", "I-6")]
    [InlineData(ExchangeResult.RefusedDeregistered)]
    [InlineData(ExchangeResult.NotRegistered)]
    public async Task K4_an_enabling_refused_after_the_site_deregistered_the_peer_goes_on_as_at_a_site_with_no_peer(ExchangeResult refusal)
    {
        var (w, hosts) = await World(refusal);
        await using var _ = w;
        await Refuse(w, refusal);
        var b2 = await Isolated(w);
        var link = Link(w, hosts, await SiteOfB(w), async () => await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Deregister)));

        var enabled = await hosts.HostOf(b2).EnableReplication(new EnableReplication(b2), link);
        var opened = await w.Act(new CompleteRestore(b2));

        Assert.Equal((RestoreStep.Adopted, null), (enabled.Step, enabled.Refusal));
        Assert.Equal((RestoreStep.Open, null), (opened.Step, opened.Refusal));
        Assert.Equal(SiteMode.Open, (await w.Replication(b2)).Mode);
        await AssertHeard(w, b2, null);
        await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "alone", "Written alone"));
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Register));
        await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "again", "Written with A registered"));
        await AssertHeard(w, b2, null);
        await w.Heal(b2, w.A);
        (await w.Pull(b2, w.A)).AssertExchange(refusal);
        await AssertHeard(w, b2, refusal);
    }

    /// <summary>What another enabling has made of the site by the time the refusal of the first arrives.</summary>
    public enum Beside
    {
        Replays,
        IsOpen,

        /// <summary>It is open, and has deregistered the peer since.</summary>
        IsOpenWithoutThePeer,
    }

    // "A refusal as deregistered is recorded whichever instance of the peer gives it, at an enabling as at any other call or exchange, also where another enabling has meanwhile taken the site out of
    // open isolated." But for a peer that the site has deregistered by then. An instance that has gone back is the other exception, which OlderInstanceGivesNoMarkModelTests holds.
    [RuleTheory("K-4", "I-6")]
    [InlineData(Beside.Replays, true)]
    [InlineData(Beside.IsOpen, true)]
    [InlineData(Beside.IsOpenWithoutThePeer, false)]
    public async Task K4_an_enabling_records_its_refusal_though_another_has_taken_the_site_out_of_open_isolated(Beside beside, bool isRecorded)
    {
        var (w, hosts) = await World(ExchangeResult.RefusedDeregistered);
        await using var _ = w;
        var b2 = await Isolated(w);
        await Refuse(w, ExchangeResult.RefusedDeregistered);
        await w.Heal(b2, w.A);
        var stored = TimeSpan.Zero;
        var link = Link(w, hosts, await SiteOfB(w), async () =>
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
            var enabled = await w.Act(new EnableReplication(b2) { StopBeforeReplay = beside == Beside.Replays });
            AssertSetup(enabled.Step == (beside == Beside.Replays ? RestoreStep.Adopted : RestoreStep.Open), $"the other enabling to go through ({enabled.Step})");
            if (beside == Beside.IsOpenWithoutThePeer)
            {
                await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Deregister));
            }

            stored = await StoppedRestoreTests.Stored(w, b2);
            await w.Elapse(TimeSpan.FromMinutes(10));
        });

        var refused = await hosts.HostOf(b2).EnableReplication(new EnableReplication(b2), link);

        Assert.Equal(RefusalKind.Invalid, refused.Refusal?.Kind);
        Assert.Equal(beside == Beside.Replays ? SiteMode.Maintenance : SiteMode.Open, (await w.Replication(b2)).Mode);
        Assert.Equal((isRecorded, isRecorded), await HeldOfTheLastAnswer(w, b2, w.A));
        Assert.Equal(isRecorded ? TimeSpan.FromMinutes(10) : TimeSpan.Zero, await StoppedRestoreTests.Stored(w, b2) - stored); // K-2: the counter is stored with what is recorded, and only then.
    }

    // "An alert of a refusal as not registered that stands when the site deregisters the peer ends with it", and is not there again when it registers it.
    [RuleFact("K-4")]
    public async Task K4_the_alert_of_a_refusal_as_not_registered_ends_when_the_site_deregisters_the_peer()
    {
        var (w, _) = await World(ExchangeResult.NotRegistered);
        await using var __ = w;
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.NotRegistered);
        await AssertHeard(w, w.B, ExchangeResult.NotRegistered);

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await AssertHeard(w, w.B, null);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        await AssertHeard(w, w.B, null);
    }

    // ---- Helpers --------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>The site shows what it has recorded of the refusal: the fence and the alert of one as deregistered, the alert of one as not registered, or nothing.</summary>
    private static async Task AssertHeard(SpecWorld w, SiteRef site, ExchangeResult? refusal)
    {
        var report = await w.Report(site);
        Assert.Equal(refusal == ExchangeResult.RefusedDeregistered, report.Alerts.Any(a => a.Kind == AlertKind.DeregisteredByPeer && a.IsActive));
        Assert.Equal(refusal == ExchangeResult.NotRegistered, report.Alerts.Any(a => a.Kind == AlertKind.PeerNotRegistered && a.IsActive));
        Assert.Equal(refusal == ExchangeResult.RefusedDeregistered ? ReadOnlyReason.DeregisteredByPeer : null, (await w.Replication(site)).ReadOnly);
    }

    private static async Task Refuse(SpecWorld w, ExchangeResult refusal)
    {
        if (refusal == ExchangeResult.RefusedDeregistered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        }
        else if (refusal == ExchangeResult.RefusedRuleVersion)
        {
            await w.SetBuild(w.A, Builds.Rules(2, 2));
        }
    }

    /// <summary>B restored while A is out of reach, and open isolated: its load has asked nobody, and A stays out of its reach but for the link of a test.</summary>
    private static async Task<SiteRef> Isolated(SpecWorld w)
    {
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)));
        AssertSetup(restored.Step == RestoreStep.OpenIsolated, $"B#2 to open isolated ({restored.Step})");
        AssertSetup((await w.Replication(restored.Instance)).ReadOnly is null, "B#2 to write");
        return restored.Instance;
    }

    private static async Task<SiteId> SiteOfB(SpecWorld w) => (await w.Replication(w.B)).Site;

    /// <summary>A link from an instance of B to A, whose answer is held back until <paramref name="meanwhile"/> is done.</summary>
    private static JudgingInPartsModelTests.Channel Link(SpecWorld w, JudgingInPartsModelTests.WatchedHosts hosts, SiteId siteB, Func<Task>? meanwhile = null) =>
        new(hosts.HostOf(w.A), siteB, w.A) { Meanwhile = meanwhile };

    /// <summary>Two settled sites, or, where A is to refuse B as not registered, two of which A has registered nobody.</summary>
    private static async Task<(SpecWorld World, JudgingInPartsModelTests.WatchedHosts Hosts)> World(ExchangeResult refusal)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(
            WorldSpec.TwoSites with { RegisterPeers = refusal != ExchangeResult.NotRegistered }, TestContext.Current.CancellationToken));
        if (refusal != ExchangeResult.NotRegistered)
        {
            await w.Settle();
        }

        return (w, hosts);
    }
}
