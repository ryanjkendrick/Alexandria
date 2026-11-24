using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// X-3, the freshness of a pull after a new incarnation is adopted: a pull counts towards the
// freshness window only if the incarnation now current at this site completed it. A restored site
// counts no pull its loaded rows record, whatever its peer row says and however its running-time
// counter, which resumes at the backup's reading, measures it; a seeded site none. Each path that
// adopts a new incarnation is taken here where it differs: a restore opened degraded, one that
// rejoins and opens with nothing to replay, an isolated one enabled later, and a seed; the refusals
// of the restore's call are taken directly (RetentionDirectTests).
public sealed class RestoredFreshnessTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // X-3 (pins that a restore opened degraded is not current on its backup's last pull): B is backed
    // up a moment after a fresh pull from A; B#1 then restores p and edits it, and A takes that; B#1
    // is lost and B#2, restored from the backup while A is out of reach, opens degraded. Its peer row
    // says it pulled from A a moment ago, and its counter agrees, but no pull of B#2's did. B#2
    // purges nothing, and once healed both hold B#1's work.
    [Fact]
    public async Task A_restore_opened_degraded_purges_nothing_on_the_pull_its_backup_records()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = await DeletedAcknowledgedAndAged(w);
        var siteA = (await w.Replication(w.A)).Site;
        AssertSetup((await w.Replication(w.B)).PeerOf(siteA)!.IsCurrent, "A to be current at B, its last pull fresh");
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new Restore(w.B, w.Admin, page));
        await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "work of B#1" });
        await w.Pull(w.A, w.B);
        AssertSetup(!(await w.Projections(w.A)).Content[page.Id].IsDeleted, "A to hold B#1's restore of p");
        await w.Cut(w.A, w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"B#2 to open degraded ({restored.Step})");
        var b2 = restored.Instance;
        Assert.False((await w.Replication(b2)).PeerOf(siteA)!.IsCurrent, "X-3: no pull of B#2's has completed.");
        Assert.Empty((await w.RunJob(b2, SiteJob.Retention)).PurgesIssued);

        await w.Heal(w.A, b2);
        await w.Settle();
        Assert.False((await w.Registers(w.A)).PurgeSet.ContainsKey(page.Id));
        Assert.False((await w.Projections(b2)).Content[page.Id].IsDeleted, "B#2 takes B#1's restore of p from A.");
    }

    // X-3 (control): a restore that rejoins and replays from A takes B#1's restore of p in its
    // replay, and purges nothing by retention.
    [Fact]
    public async Task A_restore_that_rejoins_replays_its_peer_and_purges_nothing_it_restored()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = await DeletedAcknowledgedAndAged(w);
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new Restore(w.B, w.Admin, page));
        await w.Pull(w.A, w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"B#2 to open ({restored.Step})");
        Assert.Empty((await w.RunJob(restored.Instance, SiteJob.Retention)).PurgesIssued);
        Assert.False((await w.Projections(restored.Instance)).Content[page.Id].IsDeleted);
    }

    // X-3 (pins the path of a restore that rejoins and has nothing to replay): B#2 reaches A, finds
    // nothing above what its backup holds, and opens without pulling. It purges nothing until it has
    // pulled from A itself, and then purges p.
    [Fact]
    public async Task A_restore_that_opens_with_nothing_to_replay_purges_only_after_its_own_first_pull()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = await DeletedAcknowledgedAndAged(w);
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"B#2 to stop before its replay ({restored.Step})");
        var b2 = restored.Instance;
        var opened = await w.Act(new CompleteRestore(b2));
        AssertSetup(opened.Step == RestoreStep.Open, $"B#2 to open with nothing to replay ({opened.Step})");

        Assert.Empty((await w.RunJob(b2, SiteJob.Retention)).PurgesIssued);
        await w.Settle();
        Assert.Contains(page, (await w.RunJob(b2, SiteJob.Retention)).PurgesIssued);
    }

    // X-3 (pins the path of an isolated restore enabled later): B#2 opens isolated, then replication
    // is enabled and it opens again with nothing to replay. It purges nothing while isolated, nor
    // after, until it has pulled from A itself.
    [Fact]
    public async Task An_isolated_restore_enabled_later_purges_only_after_its_own_first_pull()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = await DeletedAcknowledgedAndAged(w);
        var backup = await w.TakeBackup(w.B);
        var isolated = await w.Restore(new RestoreBackup(backup));
        AssertSetup(isolated.Step == RestoreStep.OpenIsolated, $"B#2 to open isolated ({isolated.Step})");
        var b2 = isolated.Instance;
        Assert.Empty((await w.RunJob(b2, SiteJob.Retention)).PurgesIssued);

        var enabled = await w.Act(new EnableReplication(b2) { StopBeforeReplay = true });
        AssertSetup(enabled.Step == RestoreStep.Adopted, $"replication to be enabled ({enabled.Step})");
        var opened = await w.Act(new CompleteRestore(b2));
        AssertSetup(opened.Step == RestoreStep.Open, $"B#2 to open with nothing to replay ({opened.Step})");
        Assert.Empty((await w.RunJob(b2, SiteJob.Retention)).PurgesIssued);

        await w.Settle();
        Assert.Contains(page, (await w.RunJob(b2, SiteJob.Retention)).PurgesIssued);
    }

    // X-3 and K-2 (pins the path of a seed): B#2 is seeded from A and completed with A out of reach;
    // its site-local rows start empty, so it records no pull. Past the minimum age since the import
    // it still purges nothing, A not being current; once it has pulled, it purges p.
    [Fact]
    public async Task A_seed_purges_only_after_its_own_first_pull_and_the_age_since_the_import()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = await DeletedAcknowledgedAndAged(w);
        var seeded = await w.SeedFrom(w.A, w.B, stop: true);
        var b2 = seeded.Instance;
        await w.Cut(w.A, b2);
        var opened = seeded.Step is RestoreStep.Open ? seeded : await w.Act(new CompleteRestore(b2));
        AssertSetup(opened.Step == RestoreStep.Open, $"B#2 to open from its seed ({opened.Step})");

        await w.Elapse(PastTheAge);
        Assert.Empty((await w.RunJob(b2, SiteJob.Retention)).PurgesIssued);
        await w.Heal(w.A, b2);
        await w.Settle();
        Assert.Contains(page, (await w.RunJob(b2, SiteJob.Retention)).PurgesIssued);
    }

    /// <summary>A page A deleted, acknowledged by B and past the minimum age on both clocks at both sites; the last pulls fresh.</summary>
    private static async Task<EntityRef> DeletedAcknowledgedAndAged(SpecWorld w)
    {
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        return page;
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
