using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's sixth round of P0-17, by the numbers of its report and the
// lead's rulings (decision 52).
public sealed class FuzzerRound6Tests
{
    // 104 (G-5, D-4, the contract; decision 52): a local publication of embeddings that writes no
    // vector is refused as invalid, whatever the reason. A serves the space and holds the chunks of
    // the page's generation; the publication is refused once the revision is no longer current,
    // once the page is deleted, and once a higher-ranked generation is fully embedded in the space.
    [Theory]
    [InlineData("superseded")]
    [InlineData("deleted")]
    [InlineData("higher generation embedded")]
    public async Task Finding_104_a_local_publication_of_embeddings_that_writes_no_vector_is_refused(string why)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "two"))).Value;
        switch (why)
        {
            case "superseded":
                await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "edit") { ThroughEditor = false });
                break;
            case "deleted":
                await w.ActAssertCommitted(new Delete(w.A, w.Admin, d.Page));
                break;
            default:
                var higher = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "three"), extractor: 2)).Value;
                await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, higher.Generation, d.Space);
                break;
        }

        (await w.Act(new PublishEmbeddings(w.A, w.Jobs, d.Revision, d.Page, g.Generation, d.Space))).AssertRefused(RefusalKind.Invalid);
    }

    // 108 (T-8; decision 52): after a load, the alert of an HLC ahead names the origin of the highest
    // HLC the loaded rows hold, until an event gives the site's HLC a later physical time. B's clock
    // runs 90 seconds ahead when it writes; A, seeded from B, holds an HLC ahead of its wall clock
    // that B's clock gave it, under its own adoption stamp that raised only the logical counter: the
    // alert names B.
    [Fact]
    public async Task Finding_108_a_site_seeded_from_an_exporter_whose_clock_was_ahead_names_the_exporter()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await w.Skew(w.B, TimeSpan.FromSeconds(90));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "Ahead"));
        var seed = await w.ExportSeed(w.B);
        await w.Clock(w.B, new ClockStep.SetWallClock((await w.Replication(w.A)).Clocks.WallClock));

        var a2 = (await w.SeedFrom(seed, w.A, stop: true)).Instance;

        Assert.Equal(siteB, Assert.Single((await w.Report(a2)).AssertAlertActive(AlertKind.HlcAheadOfWallClock)).Origin);
    }

    // 108 for a restore (T-8; decision 52): the backup's highest HLC may be a peer's. A takes B's
    // latest change, whose HLC was not ahead of A's wall clock when it arrived, so A's own counter
    // named A; A is restored onto a machine whose clock runs two minutes behind, and its adoption
    // raises only the logical counter: the alert names B, whose HLC is the highest the backup holds.
    [Fact]
    public async Task Finding_108_a_restore_names_the_origin_of_the_highest_hlc_its_backup_holds()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var last = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "last", "Last"))).Last();
        await w.Pull(w.A, w.B);
        AssertSetup((await w.Replication(w.A)).LastHlc == last.Hlc, "A's HLC to be B's last change's");
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { StopBeforeReplay = true, WallClockOffset = TimeSpan.FromMinutes(-2) });

        Assert.Equal(siteB, Assert.Single((await w.Report(restored.Instance)).AssertAlertActive(AlertKind.HlcAheadOfWallClock)).Origin);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
