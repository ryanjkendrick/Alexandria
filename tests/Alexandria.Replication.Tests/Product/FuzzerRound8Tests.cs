using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's eighth round of P0-17, by the numbers of its report and the
// lead's rulings (decision 54).
public sealed class FuzzerRound8Tests
{
    // 121 (I-9; decision 52), the fuzzer's history (seed 68): A is backed up, 91 days pass, B prunes,
    // and A is restored rejoining and refused by the pruned-history check, so the restored instance
    // has adopted no incarnation. It takes part in no exchange: a forged copy of the project's
    // creation delivered to it delivers nothing, and the delivery is unreachable, as its pull is.
    [Fact]
    public async Task Finding_121_a_forged_delivery_to_an_instance_that_has_adopted_no_incarnation_is_unreachable_and_delivers_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        var creation = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Changes[0];
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.PrunedHistory && restored.Incarnation is null, "the restore to be refused by the pruned-history check, with no incarnation adopted");
        (await w.Pull(restored.Instance, w.B)).AssertExchange(ExchangeResult.Unreachable);

        var report = await w.DeliverForged(restored.Instance, creation, new Forgery.OtherCoordinates());

        report.AssertExchange(ExchangeResult.Unreachable);
        Assert.Empty(report.Delivered);
        Assert.Empty(report.FromBuffer);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
