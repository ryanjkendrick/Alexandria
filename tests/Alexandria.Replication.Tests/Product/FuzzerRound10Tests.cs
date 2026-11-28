using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's tenth round of P0-17, by the numbers of its report and the
// lead's rulings (decision 57).
public sealed class FuzzerRound10Tests
{
    // 145 (K-4, I-8; decision 57), the fuzzer's history (seed 61): B is restored isolated beside its
    // running instance; the restored instance pulls from A, which so learns its incarnation, and the
    // old instance learns from A that its own is retired and fences itself; A then
    // deregisters B, and the old instance's next pull is refused as deregistered. An alert states a
    // condition, not the reason a write is refused: the old instance shows both.
    [Fact]
    public async Task Finding_145_a_retired_instance_refused_as_deregistered_shows_both_alerts()
    {
        await using var w = await SpecWorld.TwoSites();
        var backup = await w.TakeBackup(w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = false, StopBeforeReplay = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await w.Settle();
        await w.Pull(b2, w.A);
        await w.Settle();
        AssertSetup((await w.Replication(w.B)).ReadOnly == ReadOnlyReason.IncarnationRetired, "B's old instance to be fenced");
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        await w.Settle();

        var report = await w.Report(w.B);
        report.AssertAlertActive(AlertKind.SelfFenced);
        report.AssertAlertActive(AlertKind.DeregisteredByPeer);
    }

    // 141 (D-10; decision 57): one alert for each origin of the waiting changes. A is restored, so
    // that what it writes after is another stream than its page's, and writes two revisions of the
    // page; B pulls the revisions alone, which wait for the page, and with an unknown purge, B is on
    // a build that cannot read a page's purge and pulls A's expunge of the page too. Past the bound:
    // one alert, naming A, with every identifier the two wait for, the two changes, and the purge.
    [Theory]
    [InlineData(AlertKind.LostHistory)]
    [InlineData(AlertKind.WaitingForUnknownPurge)]
    public async Task Ruling_the_report_of_waiting_changes_is_one_alert_for_each_origin(AlertKind kind)
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var unknownPurge = kind == AlertKind.WaitingForUnknownPurge;
        if (unknownPurge)
        {
            await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Purge));
        }

        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "text"))).Value;
        var a2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true })).Instance;
        var one = await w.ActAssertCommitted(new AddRevision(a2, w.Admin, page.Page, page.Revision, "one"));
        var two = await w.ActAssertCommitted(new AddRevision(a2, w.Admin, page.Page, one.Value, "two"));
        await w.PullInOrder(w.B, a2, one.Changes[0], two.Changes[0]);
        var expected = new List<ChangeId> { one.Changes[0].Id, two.Changes[0].Id };
        if (unknownPurge)
        {
            var expunge = await w.ActAssertCommitted(new Expunge(a2, w.Admin, ExpungeTarget.Of(page.Page), "reason"));
            await w.PullInOrder(w.B, a2, expunge.Changes[0]);
            expected.Add(expunge.Changes[0].Id);
        }

        await w.Elapse(TimeSpan.FromDays(2));

        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(kind));
        Assert.Equal(siteA, alert.Origin);
        Assert.Equal(expected.Order(), alert.Changes.Select(c => c.Id).Order());
        Assert.Contains(page.Page, alert.Subjects);
        Assert.Contains(page.Revision, alert.Subjects);
        Assert.Contains(one.Value, alert.Subjects);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
