using Alexandria.Core.Storage;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// I-6 (decision 148): "The operator's acknowledgement counts only with a load that rejoins." What the specification tests of the
// subject acknowledgement-of-a-load do not reach: what the load records, and a restore whose mark stands while the peer's current
// instance has not reported as I-10 asks.
public sealed class AcknowledgementOfALoadTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // The data model: "OpenDegradedIfUnreachable only with Rejoin". The enabling, which makes the restore one that rejoins, leaves
    // the acknowledgement not given; a load that is stopped before its replay, and so not opened yet, records the same.
    // Catches: the acknowledgement recorded of a load that does not rejoin, or dropped of one that does.
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task A_load_records_the_acknowledgement_only_where_it_rejoins(bool rejoins, bool acknowledged, bool stops)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var ofA = a;
        await using var ofB = b;
        await a.PullFrom(b);
        await using var restored = await a.Backup();
        a.Clock.Advance(TimeSpan.FromMinutes(1));

        await restored.Site.RestoreBackup(new RestoreOptions(rejoins, acknowledged, stops), null, Cancel);

        Assert.Equal((rejoins, rejoins && acknowledged), await RecordedAt(restored));
        if (rejoins)
        {
            return;
        }

        if (stops)
        {
            await restored.Site.CompleteRestore(null, Cancel);
        }

        Assert.Equal(ServiceMode.OpenIsolated, (await restored.Read(r => r.State(Cancel)))!.Mode);
        Assert.Null((await restored.Site.EnableReplication(new DirectLink(b.Site, DirectSite.SiteA), Cancel)).Refusal);
        Assert.Equal((true, false), await RecordedAt(restored));
    }

    // The peer's current instance answers the load or the enabling of a restore that holds no row of its site, and gives the mark;
    // its pull brings the row, and all that the mark asks. That handshake counts for no report, since the row came after it; the
    // older instance is the only one to answer since. The peer is then out of reach, and the mark stands and is reached.
    // Catches: the acknowledgement of an isolated load read where the mark stands, beside the case in which it is pending.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_restore_whose_mark_is_reached_opens_degraded_only_on_the_acknowledgement_of_a_load_that_rejoins(bool rejoins)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var ofB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Settle();
        var beside = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false });
        var current = beside.Instance;
        AssertSetup(beside.Step == RestoreStep.Open, $"the instance restored beside B to open ({beside.Step})");
        await w.ActAssertCommitted(new CreateProject(current, w.Admin, "since", "Since the backup"));
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = rejoins, StopBeforeReplay = rejoins, OpenDegradedIfUnreachable = true });
        var a2 = restored.Instance;
        AssertSetup(restored.Step == (rejoins ? RestoreStep.Adopted : RestoreStep.OpenIsolated), $"the restore to adopt, or to open isolated ({restored.Step})");
        if (!rejoins)
        {
            Assert.Null((await w.Act(new EnableReplication(a2) { StopBeforeReplay = true })).Refusal);
        }

        AssertSetup((await w.Replication(a2)).Incarnations.All(i => i.Site != ofB), "the restore to hold no row of B's site");
        var mark = (await w.Replication(a2)).HighWaterMark;
        AssertSetup(mark.Count != 0, "the current instance to give the mark");
        (await w.Pull(a2, current)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(a2)).Incarnations.Any(i => i.Site == ofB), "the pull to bring the row");
        await w.Cut(a2, current);
        await w.Heal(a2, w.B);
        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(a2, w.B);

        var completed = await w.Act(new CompleteRestore(a2));

        Assert.Equal((rejoins ? RestoreStep.OpenDegraded : RestoreStep.Replaying, null), (completed.Step, completed.Refusal));
        Assert.Equal(rejoins ? SiteMode.OpenDegraded : SiteMode.Maintenance, (await w.Replication(a2)).Mode);
        if (!rejoins)
        {
            await w.Heal(a2, current);
            (await w.Pull(a2, current)).AssertExchange(ExchangeResult.Completed);
            Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        }
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    private static async Task<(bool Rejoin, bool Acknowledged)> RecordedAt(DirectSite site)
    {
        var state = (await site.Read(r => r.State(Cancel)))!;
        return (state.Rejoin, state.OpenDegradedIfUnreachable);
    }
}
