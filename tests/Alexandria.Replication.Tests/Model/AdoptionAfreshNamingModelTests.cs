using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// T-8 at an adoption afresh (seed 103213). "A load counts likewise, by the highest HLC the loaded rows hold" is said of a load; an adoption afresh, at an enabling after an
// isolated restore (I-6) or where a pending mark is answered, loads nothing, and its stamp is the site's own: "A stamp of the site's own that raises only the logical counter
// changes nothing in who is named." The site a load named stays named. It runs against whichever implementation the run selects.
public sealed class AdoptionAfreshNamingModelTests
{
    private static readonly TimeSpan Bound = new ReplicationSettings().SkewBound;

    // B's clock is the bound ahead, so B's page carries A's clock ahead of its wall clock, within the bound, and A names B. A#2 is restored, isolated, from a backup of A
    // taken then; its load names B. A then writes a project, at the physical time B's page carried it to, and A#3 is restored, rejoining, from a backup taken after it,
    // so that A#3's adoption is above A#2's and B holds A#3 as current. A#2's wall clock is set back half the bound: its HLC is now ahead by more than the bound, and the
    // alert names B. Replication is enabled at A#2, which adopts afresh, a stamp of its own raising only the logical counter: the alert still names B.
    [RuleFact("T-8", "I-6")]
    public async Task An_enabling_that_adopts_afresh_after_the_wall_clock_was_set_back_leaves_the_site_a_load_named()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        await w.Skew(w.B, Bound);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Ahead", "Written by a clock the bound ahead"));
        await w.Settle();
        var aheadAtA = await HlcAhead(w, w.A);
        AssertSetup(aheadAtA > TimeSpan.Zero && aheadAtA <= Bound, $"B's page to carry A's clock ahead of its wall clock within the bound: {aheadAtA}");

        var backup = await w.TakeBackup(w.A);
        var a2 = await w.Restore(new RestoreBackup(backup) { Rejoin = false, ReplaceInstance = false });
        AssertSetup(a2.Step == RestoreStep.OpenIsolated && a2.Incarnation is not null, $"A#2 to open isolated: {a2.Step} {a2.Refusal}");

        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "q", "Q"));
        var a3 = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(a3.Incarnation is not null, $"A#3 to adopt: {a3.Step} {a3.Refusal}");
        (await w.Handshake(a3.Instance, w.B)).AssertExchange(ExchangeResult.Completed);

        await w.Clock(a2.Instance, new ClockStep.JumpWallClock(-(Bound / 2)));
        AssertSetup(await HlcAhead(w, a2.Instance) > Bound, "A#2's HLC to be ahead of its wall clock by more than the bound");
        AssertSetup((await w.Report(a2.Instance)).AssertAlertActive(AlertKind.HlcAheadOfWallClock).Any(a => a.Origin == siteB), "the alert at A#2 to name B, as its load did");

        var enabled = await w.Act(new EnableReplication(a2.Instance));

        AssertSetup(enabled.Incarnation is { } fresh && fresh != a2.Incarnation, $"the enabling to adopt afresh: {enabled.Step} {enabled.Refusal}");
        Assert.Equal(siteB, Assert.Single((await w.Report(a2.Instance)).AssertAlertActive(AlertKind.HlcAheadOfWallClock)).Origin);
    }

    private static async Task<TimeSpan?> HlcAhead(SpecWorld w, SiteRef site)
    {
        var replication = await w.Replication(site);
        return replication.LastHlc is { } last ? TimeSpan.FromMilliseconds(last.PhysicalMilliseconds - replication.Clocks.WallClock.ToUnixTimeMilliseconds()) : null;
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
