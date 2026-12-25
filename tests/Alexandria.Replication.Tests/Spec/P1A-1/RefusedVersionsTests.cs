using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Decision 137 (P-9, K-2): whose rule versions a message refused for its rule version records. A runs version 2 and
// takes nothing below it; a peer on version 1 would take A's. So A refuses the request where the peer pulls, and
// the answer where A does, and each test asks both. A request that names no incarnation, as an older build's, cannot be
// made in the simulation, where every instance names its own: that the versions in it are recorded is for the product's
// own test of the message.
public sealed class RefusedVersionsTests
{
    private static readonly SiteBuild Newer = Builds.Rules(2, 2);
    private static readonly SiteBuild Older = Builds.Rules(1, 1);

    // B is lost, and restored on the older build while A is out of reach, so A has not heard of the new incarnation, and
    // hears nothing of it in a message it refuses.
    // Catches: versions recorded for the incarnation known as current alone, so that those of the lost instance stand and
    // no alert is raised; the incarnation merged from a refused message.
    [SubjectTheory(Subjects.RefusedVersions, "P-9", "K-2", "137")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_versions_of_a_sender_this_site_has_not_heard_of_are_recorded_and_the_alert_stands(bool request)
    {
        await using var w = await BothOn(Newer);
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.B);
        await w.SetBuild(w.B, Older);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "B restored to open degraded");
        var b2 = restored.Instance;
        await w.Heal(w.A, b2);

        (await Exchange(w, b2, request)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        var atA = await w.Replication(w.A);
        Assert.Equal(Older.Rules, atA.PeerOf(siteB)!.ReportedRules);
        Assert.Null(atA.IncarnationOf((await w.Replication(b2)).CurrentIncarnation));
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion);

        // It stands until the peer reports a version that will do.
        await w.SetBuild(b2, Newer);
        (await Exchange(w, b2, request)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(Newer.Rules, (await w.Replication(w.A)).PeerOf(siteB)!.ReportedRules);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PeerBelowMinimumRuleVersion);
    }

    // B's earlier instance goes on running beside the restored one, which A has exchanged with. It is put on the older
    // build.
    // Catches: any sender's versions recorded, so that an old instance raises the alert and stops retention, or lowers it
    // for the current one.
    [SubjectTheory(Subjects.RefusedVersions, "P-9", "K-2", "137")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_versions_of_a_sender_known_as_an_old_instance_of_the_peer_are_not_recorded(bool request)
    {
        await using var w = await BothOn(Newer);
        var siteB = (await w.Replication(w.B)).Site;
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, "the restored B to open");
        await w.Handshake(w.A, restored.Instance);
        AssertSetup(
            (await w.Replication(w.A)).IncarnationOf((await w.Replication(restored.Instance)).CurrentIncarnation) is not null,
            "A to know the restored instance");
        await w.SetBuild(w.B, Older);
        await w.Heal(w.A, w.B);

        (await Exchange(w, w.B, request)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        Assert.Equal(Newer.Rules, (await w.Replication(w.A)).PeerOf(siteB)!.ReportedRules);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PeerBelowMinimumRuleVersion);
    }

    // A is upgraded. B asks, and A refuses it with an answer that names no sender; then A asks, and B hears from A
    // itself.
    // Catches: the versions in a refusal recorded as the peer's.
    [SubjectFact(Subjects.RefusedVersions, "P-9", "K-2", "137")]
    public async Task The_versions_in_a_refusal_that_the_peer_sends_are_not_recorded_and_its_own_request_brings_them()
    {
        await using var w = await BothOn(Older);
        var siteA = (await w.Replication(w.A)).Site;
        await w.SetBuild(w.A, Newer);

        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        Assert.Equal(Older.Rules, (await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules);

        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        Assert.Equal(Newer.Rules, (await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules);
    }

    // A is upgraded and asks B, whose version is below the minimum that the request gives. A has taken a project of B's
    // since it last asked, and B has written another.
    // Catches: the request refused by the site that is itself the one below the minimum; what it reports not recorded, so
    // that B's log grows for a peer that has long acknowledged it; the answer taken by the site that asked.
    [SubjectFact(Subjects.RefusedVersions, "P-9", "K-1", "140")]
    public async Task A_site_below_the_minimum_that_a_request_gives_answers_it_and_records_what_it_reports_and_the_asker_refuses_the_answer()
    {
        await using var w = await BothOn(Older);
        var siteA = (await w.Replication(w.A)).Site;
        var taken = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "taken", "Taken"))).Last();
        (await w.Pull(w.A, w.B)).Got(taken).AssertDisposition(ChangeDisposition.Applied, "B's first project at A");
        var other = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "other", "Other"))).Last();
        AssertSetup(Acknowledged(await w.Replication(w.B)) < taken.Coordinates.Sequence, "B not to know yet that A has the first");
        var before = await w.Replication(w.A);
        await w.SetBuild(w.A, Newer);

        var asked = await w.Pull(w.A, w.B);

        asked.AssertExchange(ExchangeResult.RefusedRuleVersion);
        Assert.Empty(asked.Delivered);
        Assert.Null(await w.StoredChange(w.A, other));
        Assert.Equal(before.CursorOf(taken.Coordinates.Stream), (await w.Replication(w.A)).CursorOf(taken.Coordinates.Stream));
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion);
        var atB = await w.Replication(w.B);
        Assert.Equal(Newer.Rules, atB.PeerOf(siteA)!.ReportedRules);
        Assert.Equal(taken.Coordinates.Sequence, Acknowledged(atB));
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.PeerBelowMinimumRuleVersion);

        Sequence Acknowledged(ReplicationState state) => state.PeerOf(siteA)!.AcknowledgedWatermarks[taken.Coordinates.Stream];
    }

    // A has not registered B, which pulls from it and is told so. Then A answers, on the older build, and B refuses the
    // answer. In the second history the instance that refused B was restored from a backup of A, and the one that answers is
    // the earlier one, which goes on running and alone has registered B.
    // Catches: the alert kept beside the refusal that took its place; an old instance's answer left out of it, as it is
    // where the exchange completes.
    [SubjectTheory(Subjects.RefusedVersionsHeld, "K-4", "P-9", "140")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_answer_refused_for_its_rule_version_ends_the_alert_that_the_peer_has_not_registered_this_site(bool byAnOldInstance)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.SetBuild(w.A, Older);
        await w.SetBuild(w.B, Older);
        var refusing = w.A;
        if (byAnOldInstance)
        {
            var backup = await w.TakeBackup(w.A);
            await w.Cut(w.A, w.B);
            var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
            AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"the restored A to open degraded ({restored.Step})");
            refusing = restored.Instance;

            // B's first answer makes it register B, and tells B of it. It is put back to before that.
            var unregistered = await w.TakeBackup(refusing);
            await w.Heal(refusing, w.B);
            await w.Pull(refusing, w.B);
            await w.PutBack(unregistered);
            AssertSetup(
                (await w.Replication(w.B)).IncarnationOf((await w.Replication(refusing)).CurrentIncarnation) is not null,
                "B to know the restored instance, and so the earlier one as an old one");
        }

        (await w.Pull(w.B, refusing)).AssertExchange(ExchangeResult.NotRegistered);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerNotRegistered);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Heal(w.A, w.B);
        await w.SetBuild(w.B, Newer);

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);
    }

    private static async Task<SpecWorld> BothOn(SiteBuild build)
    {
        var w = await SpecWorld.TwoSites();
        await w.SetBuild(w.A, build);
        await w.SetBuild(w.B, build);
        await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        return w;
    }

    /// <summary>One handshake of A and an instance of B, in which A meets the other's request, or its answer.</summary>
    private static Task<DeliveryReport> Exchange(SpecWorld w, SiteRef instanceOfB, bool request) =>
        request ? w.Handshake(instanceOfB, w.A) : w.Handshake(w.A, instanceOfB);
}
