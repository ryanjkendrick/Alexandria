using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's ninth round of P0-17, by the numbers of its report and the
// lead's rulings (decision 55).
public sealed class FuzzerRound9Tests
{
    // 132 (K-4, I-6), the fuzzer's history (seed 4): A deregisters B; B is restored beside its
    // running instance, rejoining, and its incarnation call meets the refusal, so its mark is
    // pending as for a peer out of reach; A is then restored, replacing its instance, from a backup
    // taken before the deregistration, so its rows hold B registered. Once the restored A answers,
    // the load goes on as for any peer that was out of reach: the restored B pulls from it, takes its
    // mark from the answer when its restore is completed, and opens.
    [Fact]
    public async Task Finding_132_a_restore_refused_as_deregistered_takes_its_mark_and_opens_once_its_peer_answers_again()
    {
        await using var w = await SpecWorld.TwoSites();
        var backupB = await w.TakeBackup(w.B);
        var backupA = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var b2 = await w.Restore(new RestoreBackup(backupB) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false });
        AssertSetup(b2.Step == RestoreStep.Replaying && (await w.Replication(b2.Instance)).HighWaterMark.Count == 0, "the restored B to replay with its mark pending");
        var a2 = await w.Restore(new RestoreBackup(backupA) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true });
        AssertSetup((await w.Act(new CompleteRestore(a2.Instance))).Step == RestoreStep.OpenDegraded, "the restored A to open degraded, the restored B being in maintenance");
        (await w.Pull(b2.Instance, a2.Instance)).AssertExchange(ExchangeResult.Completed);

        var completed = await w.Act(new CompleteRestore(b2.Instance));

        Assert.Equal(RestoreStep.Open, completed.Step);
        var replication = await w.Replication(b2.Instance);
        Assert.Equal(SiteMode.Open, replication.Mode);
        Assert.NotEmpty(replication.HighWaterMark);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
