using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's eleventh round of P0-17, by the numbers of its report and the
// lead's rulings (decision 58).
public sealed class FuzzerRound11Tests
{
    // 142 (I-5, K-1; decision 58): what an exchange said of a site's incarnations while that site's
    // row was not held is kept, and merged when the row arrives, not at the next exchange. B writes
    // a project and is restored beside its running instance; A, which holds no row of B's site,
    // pulls from B's new instance through the project, and so receives B's row as B's first
    // incarnation wrote it. A merges what the exchange said: B's new incarnation is current and the
    // first retired. The old instance learns that from A at its next pull and fences itself, where
    // without the merge no exchange would ever tell A, and the old instance would stay writable.
    [Fact]
    public async Task Finding_142_what_an_exchange_said_before_a_sites_row_arrived_is_merged_when_the_row_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        var first = (await w.CurrentStream(w.B)).Incarnation;
        var project = await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p2", "ops"));
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, "B's restored instance to open beside the old one");
        var second = (await w.Replication(restored.Instance)).CurrentIncarnation;
        AssertSetup(!(await w.Registers(w.A)).SiteRows.ContainsKey(siteB), "A to hold no row of B's site yet");

        await w.PullInOrder(w.A, restored.Instance, project.Changes[0]);

        var incarnations = (await w.Replication(w.A)).Incarnations;
        Assert.Contains(incarnations, i => i.Site == siteB && i.Incarnation == second && i.IsCurrent);
        Assert.Contains(incarnations, i => i.Site == siteB && i.Incarnation == first && !i.IsCurrent && i.Fence is not null);
        await w.Pull(w.B, w.A);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(w.B)).ReadOnly);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
