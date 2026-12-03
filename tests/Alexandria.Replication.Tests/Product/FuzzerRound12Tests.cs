using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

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

    // n101 (I-6, I-7, K-1; decision 59): a restore's mark is what the peer's current incarnation
    // reports, and it falls with that report. A is restored, stopped, with its mark taken from B;
    // its first pull crashes, and B is rebuilt from a seed A's new instance exports, so B's new
    // incarnation holds less of B's old stream, and of A's own old one, than the mark asks for. The
    // changes above existed only at B's lost instance and no exchange can bring them: the next
    // handshake lowers the mark to what B now reports, and the restore opens.
    [Fact]
    public async Task Finding_n101_a_restores_mark_falls_with_the_report_of_the_peers_current_incarnation()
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

        Assert.True((await w.Replication(a2)).HighWaterMark[oldB] < asked, "The mark falls to what B's current incarnation reports of its old stream.");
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

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
