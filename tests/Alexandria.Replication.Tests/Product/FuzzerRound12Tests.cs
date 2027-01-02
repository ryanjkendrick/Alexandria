using Alexandria.Core;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's twelfth round of P0-17, by the numbers of its report and the
// lead's rulings (decision 59).
public sealed class FuzzerRound12Tests
{
    // n134 and c134 (K-4; decision 59): a site fenced by a refusal as deregistered stays fenced until
    // an exchange with that peer completes. The alert follows the peer's last answer; the fence does
    // not. A, on rules 2 with minimum 2, deregisters B, and B's pull is refused as deregistered; A
    // registers B again, and B's pulls are now refused by rule version, which completes nothing: the
    // alert ends, and B stays read-only. When A runs rules B can talk to again, B's next pull
    // completes and the fence lifts.
    [Fact]
    public async Task Finding_n134_a_refusal_by_rule_version_ends_the_alert_but_not_the_fence_of_a_refusal_as_deregistered()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.SetBuild(w.A, Builds.Rules(2, 2));
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.B)).ReadOnly);
        var refused = await w.Act(new CreateProject(w.B, w.Admin, "p10", "web"));
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, refused.Refusal?.ReadOnlyReason);

        await w.SetBuild(w.A, SiteBuild.Current);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

        Assert.Null((await w.Replication(w.B)).ReadOnly);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p12", "docs"));
    }

    // n101 (I-6, I-7, K-1; decisions 59 and 146): a restore's mark is what the peer's current
    // incarnation reports. A is restored, stopped, with its mark taken from B;
    // its first pull crashes, and B is rebuilt from a seed A's new instance exports, so B's new
    // incarnation holds less of B's old stream, and of A's own old one, than the mark asks for. The
    // changes above existed only at B's lost instance and no exchange can bring them. A's backup holds
    // no row of B, and no answer lowers a mark until the row is held. Once it has come, it shows the
    // instance that gave the mark retired, so the mark is pending again, and the next completion takes
    // it from what B now reports and opens the restore.
    [Fact]
    public async Task Finding_n101_a_restores_mark_is_taken_afresh_once_the_row_shows_its_giver_retired()
    {
        await using var w = await SpecWorld.TwoSites();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var oldB = await w.CurrentStream(w.B);
        var project = (await w.Registers(w.B)).Projects.Values.Single().Project;
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g7", "at B"));
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        var asked = (await w.Replication(a2)).HighWaterMark[oldB];
        await w.Pull(a2, w.B, new PullSelection.Everything(), p => p with { StopAfterApplying = 1 });
        await w.StartInstance(a2);
        var b2 = (await w.SeedFrom(a2, w.B)).Instance;
        var held = (await w.Replication(b2)).Cursors.TryGetValue(oldB, out var cursor) ? cursor.Received : Sequence.Zero;
        AssertSetup(held < asked, "B's new instance to hold less of B's old stream than the mark asks for");

        (await w.Handshake(a2, b2)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(asked, (await w.Replication(a2)).HighWaterMark[oldB]);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.Empty((await w.Replication(a2)).HighWaterMark);
        // Decision 98: A's backup holds no row of B, so the restore opens only after an exchange that
        // follows the one that brought that row, in which B's current incarnation reports to it.
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
    }

    // c19 and c49 (T-5; the lead's ruling, decision 59): the audit event of a time accepted where the
    // site has no peer targets the site, as the site's other administrative events of its own do (its
    // initialisation, an incarnation's adoption). In a world whose sites did not register each other,
    // A reboots with its clock ninety seconds off and accepts the time at its next write.
    [Fact]
    public async Task Finding_c19_the_audit_event_of_a_clock_accepted_without_a_peer_targets_the_site()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.Clock(w.A, new ClockStep.Reboot(TimeSpan.FromHours(1), OperatingSystemSynchronised: false) { WallClockError = TimeSpan.FromSeconds(-90) });
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After the reboot"));

        var siteA = (await w.Replication(w.A)).Site;
        var accepted = Assert.Single((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer);
        Assert.Equal(new EntityRef(EntityKind.Site, new EntityId(siteA.Value)), accepted.Target);
    }

    // c60 and c100 (I-7, D-5; decision 58), what the product does, unchanged: the pull that replays
    // an instance enabled after an isolated restore takes the responder's streams in ascending order
    // of site, as every pull does. B is the lower site. B#2 opens isolated; B#3 is restored beside
    // it, rejoining, and publishes a generation of A's page, as A does. B#2 is enabled and pulls from
    // A: B#3's stream comes first, and its publication waits there for the revision, which is in A's
    // stream. It is judged again at the end of the transaction that brings the revision, after A's
    // own publication of the row, so it loses to the origin's (N-3) and is recorded superseded.
    // Which publication is judged first is the question of n107, not of the order of the streams.
    [Fact]
    public async Task Finding_c60_an_enabled_instance_takes_the_lower_sites_stream_first()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        var isolated = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = false, StopBeforeReplay = false, ReplaceInstance = false })).Instance;
        var current = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false })).Instance;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g94", "derived 94"))).Value;
        await w.Settle();
        var atA = await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"));
        var atB = await PublishAssertCommitted(w, current, page.Revision, page.Page, configuration, Chunks("chunk one", "other two"));
        await w.Settle();
        AssertSetup((await w.Act(new EnableReplication(isolated) { StopBeforeReplay = true })).Step == RestoreStep.Adopted, "B#2 to be enabled");

        var pull = await w.Pull(isolated, w.A);

        var sites = pull.Delivered.Select(d => d.Change.Coordinates.Origin).ToList();
        Assert.True(sites.IndexOf(sites.Max()) > sites.LastIndexOf(sites.Min()), "Every change of the lower site's streams comes before any of the higher site's.");
        Assert.Equal(BufferReason.MissingDependencies, Assert.Single(pull.Delivered, d => d.Change.Id == atB.Changes[0].Id).Buffered);
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(isolated, atA.Changes[0]));
        Assert.Equal(DispositionKind.Superseded, (await w.Disposition(isolated, atB.Changes[0]))?.Kind);
    }

    // n150 and c43 (K-2; decision 59): a responder that refuses a request records nothing and so
    // stores no running time, wherever it finds the refusal. The rare case: B's pull reaches A,
    // whose first check, a plain read, finds no reason to refuse; before A's handshake transaction
    // begins, A deregisters B, and A's clock runs on thirty seconds. The handshake's transaction
    // finds the refusal under the exclusion. It answers with it and rolls back, so A's stored
    // counter stays where the deregistration stored it.
    [Fact]
    public async Task Finding_n150_a_refusal_found_inside_the_responders_handshake_stores_no_running_time()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var cancel = TestContext.Current.CancellationToken;
        a.Clock.Advance(TimeSpan.FromSeconds(10));
        b.Clock.Advance(TimeSpan.FromSeconds(10));
        RunningTime? deregistered = null;
        a.Transactions.At(1, () =>
        {
            Assert.True(a.Site.DeregisterPeer(admin, DirectSite.SiteB, cancel).GetAwaiter().GetResult().IsCommitted, "Setup: expected A to deregister B.");
            deregistered = a.Read(r => r.Counter(cancel)).GetAwaiter().GetResult()!.RunTime;
            a.Clock.Advance(TimeSpan.FromSeconds(30));
        });

        var pull = await b.PullFrom(a);

        Assert.Equal(ExchangeOutcome.RefusedDeregistered, pull.Outcome);
        Assert.NotNull(deregistered);
        Assert.Equal(deregistered, (await a.Read(r => r.Counter(cancel)))!.RunTime);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
