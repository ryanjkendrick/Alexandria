using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// Finding 155 (T-5, I-6; decision 84): "A load does the same with its own rows: the adoption HLC they
// give for an incarnation of the loading site is merged whether or not anyone answers, since the
// instance knows that incarnation as surely as if it had been reported." T-5: the last HLC a load's
// rows hold "is the last HLC of the instance the rows were taken from ... and the adoption is stamped
// above it. One thing the rows hold raises it: the adoption HLC they give for an incarnation of the
// loading site itself (I-6). The HLC of a stub does not". An instance learns another incarnation of
// its own site by report (I-5) without its clock moving, so its rows can give an adoption HLC above
// its last HLC; a load of those rows adopts above it, as it would had its peer reported it.
public sealed class LoadedOwnAdoptionTests
{
    private static readonly TimeSpan Ahead = TimeSpan.FromHours(3);

    // The finding's shape. A#2 is seeded from B on a machine three hours ahead and adopts there; B
    // learns A#2's incarnation and its adoption HLC from A#2's requests, which move no clock, so B's
    // rows give that HLC three hours above B's own. A is seeded again from B, onto a machine at world
    // time. Whether or not B answers the incarnation call, A#3 adopts above A#2, and since that HLC was
    // ahead of the wall clock at the load, the alert of an HLC ahead names A, the site written in it
    // (T-8). Before the fix only an answer gave the product that HLC: answered, the case passed;
    // unanswered, A#3 adopted at its wall clock, three hours below A#2, and raised no alert.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_seed_adopts_above_the_adoption_hlc_the_exporters_rows_give_for_its_own_site_whether_or_not_the_exporter_answers(bool exporterAnswers)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var ahead = await w.Act(new SeedSite(await w.ExportSeed(w.B), w.A) { WallClockOffset = Ahead });
        AssertSetup(ahead.Step == RestoreStep.Open, $"A#2, seeded three hours ahead, to open ({ahead.Step})");
        var a2 = ahead.Instance;
        var h2 = AdoptionHlc(await w.Replication(a2));
        var atB = await w.Replication(w.B);
        AssertSetup(atB.IncarnationOf(ahead.Incarnation!.Value)?.AdoptionHlc == h2, "B to know A#2's adoption HLC by report");
        AssertSetup(atB.LastHlc < h2, "B's own clock to stay below A#2's adoption HLC");
        var seed = await w.ExportSeed(w.B);
        AssertSetup((await w.SeedContents(seed)).Registers.SiteRows[siteA].CurrentIncarnationHlc == h2, "the seed's row for A to give A#2's adoption HLC");
        if (!exporterAnswers)
        {
            await w.Cut(a2, w.B);
        }

        var a3 = await w.Act(new SeedSite(seed, a2) { StopBeforeReplay = true, WallClockOffset = TimeSpan.Zero });

        Assert.Equal(RestoreStep.Adopted, a3.Step);
        var adopted = AdoptionHlc(await w.Replication(a3.Instance));
        Assert.Equal((h2.PhysicalMilliseconds, h2.Logical + 1), (adopted.PhysicalMilliseconds, adopted.Logical));
        Assert.Equal(siteA, Assert.Single((await w.Report(a3.Instance)).AssertAlertActive(AlertKind.HlcAheadOfWallClock)).Origin);
    }

    // The same for a restore. A#2 is restored beside A on a machine three hours ahead, reaches B and
    // opens; A, pulling from B, learns A#2 by report and is fenced, its clock where it was. A backup of
    // A then holds A's row giving A#2's adoption HLC, three hours above the backup's last HLC. Restored
    // at world time without reaching B, A#3 adopts above A#2, and the alert of an HLC ahead names A.
    // Before the fix A#3 adopted at its wall clock, below A#2.
    [Fact]
    public async Task A_restore_that_reaches_no_peer_adopts_above_the_adoption_hlc_its_backup_gives_for_a_sibling_learned_by_report()
    {
        await using var w = await SpecWorld.TwoSites();
        var (siteA, h2) = await BackupKnowsSiblingByReport(w);
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);

        var a3 = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true, WallClockOffset = TimeSpan.Zero });

        Assert.Equal(RestoreStep.OpenDegraded, a3.Step);
        var adopted = Assert.NotNull((await w.Replication(a3.Instance)).IncarnationOf(a3.Incarnation!.Value)?.AdoptionHlc);
        Assert.Equal((h2.PhysicalMilliseconds, h2.Logical + 1), (adopted.PhysicalMilliseconds, adopted.Logical));
        Assert.Equal(siteA, Assert.Single((await w.Report(a3.Instance)).AssertAlertActive(AlertKind.HlcAheadOfWallClock)).Origin);
    }

    // T-5 judges the load "against the last HLC its loaded rows hold", which that HLC raises: a
    // machine whose clock is at A#2's adoption HLC is within the bound of it and adopts without
    // corroboration. A's machines report no synchronised clock, so A#2 adopts three hours ahead on B's
    // clock, set three hours ahead too, in the answer to its call. A#3 is restored on a machine at A#2's
    // time without reaching B. Before the fix it was judged against the backup's own last HLC, three
    // hours behind, and refused as uncorroborated.
    [Fact]
    public async Task A_restore_on_a_clock_within_the_bound_of_its_own_sites_adoption_hlc_in_its_rows_adopts_without_corroboration()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with
        {
            Sites = new ValueList<SiteSpec>([new SiteSpec("A") { OperatingSystemSynchronised = false }, new SiteSpec("B")]),
        });
        await w.Settle();
        await w.Skew(w.B, Ahead);
        var (_, h2) = await BackupKnowsSiblingByReport(w, settled: true);
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);

        var a3 = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true, WallClockOffset = Ahead });

        Assert.Null(a3.Refusal);
        Assert.Equal(RestoreStep.OpenDegraded, a3.Step);
        var adopted = Assert.NotNull((await w.Replication(a3.Instance)).IncarnationOf(a3.Incarnation!.Value)?.AdoptionHlc);
        Assert.Equal((h2.PhysicalMilliseconds, h2.Logical + 1), (adopted.PhysicalMilliseconds, adopted.Logical));
    }

    // The control of the stub (T-3, T-5): B defers for skew a revision A wrote five minutes ahead, and
    // expunges it, so B holds its stub row with an HLC five minutes above B's clock. A, seeded from B
    // at world time, adopts above B's clock and below the stub. Passes before the fix as after it.
    [Fact]
    public async Task A_stub_whose_hlc_is_ahead_of_the_exporters_clock_does_not_raise_the_adoption()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromMinutes(5));
        var added = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, "ahead") { ThroughEditor = false });
        var revision = added.Value;
        var change = added.Last();
        await w.Pull(w.B, w.A);
        AssertSetup((await w.Replication(w.B)).Buffer.Any(b => b.Change.Id == change.Id && b.Reason == BufferReason.ClockSkew), "B to defer the revision for skew");
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(revision), "deferred and expunged"));
        var exporter = await w.Replication(w.B);
        var seed = await w.ExportSeed(w.B);
        var stub = (await w.SeedContents(seed)).Registers.Revisions[revision.Id];
        AssertSetup(stub.IsStub && stub.Hlc == change.Hlc && exporter.LastHlc < stub.Hlc, "the seed to hold the revision's stub row, above the exporter's clock");

        var a2 = await w.Act(new SeedSite(seed, w.A) { StopBeforeReplay = true, WallClockOffset = TimeSpan.Zero });

        Assert.Equal(RestoreStep.Adopted, a2.Step);
        var adopted = AdoptionHlc(await w.Replication(a2.Instance));
        Assert.True(adopted > exporter.LastHlc, "The adoption is stamped above the exporter's clock.");
        Assert.True(adopted.PhysicalMilliseconds < stub.Hlc.PhysicalMilliseconds, "A stub's HLC does not raise the adoption (T-5).");
    }

    // The control of another site's incarnation (I-6): B#2 is restored beside B on a machine three
    // hours ahead and reaches A, which learns its adoption HLC by report, its own clock where it was. A
    // backup of A holds B's row giving that HLC. Restored at world time without reaching either
    // instance of B, A adopts below it: another site's adoption HLC reaches the clock only through
    // changes that pass the skew check. Passes before the fix as after it.
    [Fact]
    public async Task Another_sites_adoption_hlc_in_the_loaded_rows_does_not_raise_the_adoption()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var b2 = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false, WallClockOffset = Ahead });
        AssertSetup(b2.Step == RestoreStep.Open, $"B#2, restored three hours ahead, to open ({b2.Step})");
        var hb2 = AdoptionHlc(await w.Replication(b2.Instance));
        var atA = await w.Replication(w.A);
        AssertSetup(atA.IncarnationOf(b2.Incarnation!.Value)?.AdoptionHlc == hb2 && atA.LastHlc < hb2, "A to know B#2's adoption HLC by report, its clock below it");
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        await w.Cut(w.A, b2.Instance);

        var a2 = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true, WallClockOffset = TimeSpan.Zero });

        Assert.Equal(RestoreStep.OpenDegraded, a2.Step);
        var adopted = Assert.NotNull((await w.Replication(a2.Instance)).IncarnationOf(a2.Incarnation!.Value)?.AdoptionHlc);
        Assert.True(adopted.PhysicalMilliseconds < hb2.PhysicalMilliseconds, "Another site's adoption HLC does not raise the adoption (I-6).");
    }

    /// <summary>
    /// A#2 is restored from a backup of A beside A, on a machine three hours ahead, reaches B and opens;
    /// A then pulls from B and learns A#2 by report, which fences A and leaves its clock where it was.
    /// Returns A's site and A#2's adoption HLC, which A's row now gives.
    /// </summary>
    private static async Task<(SiteId Site, Hlc AdoptionHlc)> BackupKnowsSiblingByReport(SpecWorld w, bool settled = false)
    {
        if (!settled)
        {
            await w.Settle();
        }

        var siteA = (await w.Replication(w.A)).Site;
        var a2 = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true, ReplaceInstance = false, WallClockOffset = Ahead });
        AssertSetup(a2.Step == RestoreStep.Open, $"A#2, restored three hours ahead, to open ({a2.Step}, {a2.Refusal?.ReadOnlyReason})");
        var h2 = AdoptionHlc(await w.Replication(a2.Instance));
        await w.Cut(a2.Instance, w.B);
        await w.Pull(w.A, w.B);
        var atA = await w.Replication(w.A);
        AssertSetup(atA.ReadOnly == ReadOnlyReason.IncarnationRetired, "A to learn by report that A#2 retired it");
        AssertSetup((await w.Registers(w.A)).SiteRows[siteA].CurrentIncarnationHlc == h2 && atA.LastHlc < h2, "A's row to give A#2's adoption HLC, above A's clock");
        return (siteA, h2);
    }

    private static Hlc AdoptionHlc(ReplicationState replication) =>
        Assert.NotNull(replication.IncarnationOf(replication.CurrentIncarnation)?.AdoptionHlc);

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
