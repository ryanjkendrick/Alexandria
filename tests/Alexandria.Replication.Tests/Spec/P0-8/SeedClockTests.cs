using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rule T-5 at a seed's adoption, case C-125, which passes at P0-8: a seeded instance is judged as
// after a reboot, at its adoption, against the last HLC its loaded rows hold. A time no further
// ahead than the skew bound is accepted at once; one further ahead is accepted when the exporter's
// clock in its answer to the read-only incarnation call agrees within the bound (the bound
// included), or when the operating system reports its clock synchronised; otherwise the adoption is
// refused as uncorroborated and nothing replicated is written.
//
// These tests rest on what P0-8 has: the seed export, the load with its incarnation call, the
// adoption, the open check and the guard at each write. Every seed stops before its replay, which
// is an exchange (P0-9). Nothing is written at A after its export, so the high-water mark is the
// seed's own cursors and the open check opens at once, as when the world was built. The seed's
// last HLC is A's when it exported, at the world's start T; world time moves only with steps on
// every instance.
//
// The operating system's flag of a new instance's machine is the one its site's spec gives (the
// contract, "A new instance's machine"), so the flag is set in B's spec. A refused adoption is
// observed through its report, the open check, the log and a write, not through the replication
// observation, which the contract defines only for an instance that has an incarnation. Which
// step reports a refused adoption is decided in P0-11, so the step is not asserted.
public sealed class SeedClockTests
{
    private static readonly TimeSpan TwoHours = TimeSpan.FromHours(2);

    // The seed is two hours old when it is loaded: B's clock is two hours ahead of the seed's HLC,
    // and B's flag is off. A answers the incarnation call with its own wall clock, T + 2 h. The
    // seeded instance's clock is T + 2 h plus the offset:
    //
    //   offset 0         agrees exactly                  accepted
    //   offset +60 s     60 s apart, the bound included  accepted
    //   offset +60.001 s beyond the bound                refused
    //   offset -60 s     60 s apart, the other way       accepted
    //   offset -60.001 s beyond the bound                refused
    //
    // In every row the seeded clock is about two hours ahead of the seed's HLC, so it needs
    // corroboration.
    [CaseTheory("C-125", "T-5")]
    [InlineData(0, true)]
    [InlineData(60_000, true)]
    [InlineData(60_001, false)]
    [InlineData(-60_000, true)]
    [InlineData(-60_001, false)]
    public async Task C125_a_seed_loaded_beyond_the_bound_is_accepted_when_the_exporters_clock_in_its_incarnation_answer_agrees_within_the_bound_and_otherwise_refused(int offsetMilliseconds, bool agrees)
    {
        await using var w = await SpecWorld.TwoSites(spec => WithFlagAtB(spec, synchronised: false));
        var siteB = (await w.Replication(w.B)).Site;
        var export = await w.ExportSeed(w.A);
        await w.Elapse(TwoHours);

        var seeded = await w.Act(new SeedSite(export, w.B) { StopBeforeReplay = true, WallClockOffset = TimeSpan.FromMilliseconds(offsetMilliseconds) });

        if (agrees)
        {
            await AssertAdoptedAndOpens(w, seeded, siteB);
        }
        else
        {
            await AssertRefusedAsUncorroborated(w, seeded, siteB);
        }
    }

    // The exporter is out of reach at the load, so its clock corroborates nothing; the seed is two
    // hours old. With the operating system reporting its clock synchronised the time is accepted;
    // without it the adoption is refused.
    [CaseTheory("C-125", "T-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C125_a_seed_loaded_beyond_the_bound_with_its_exporter_out_of_reach_is_accepted_on_the_operating_systems_flag_and_otherwise_refused(bool synchronised)
    {
        await using var w = await SpecWorld.TwoSites(spec => WithFlagAtB(spec, synchronised));
        var siteB = (await w.Replication(w.B)).Site;
        var export = await w.ExportSeed(w.A);
        await w.Elapse(TwoHours);
        await w.Cut(w.A, w.B);

        var seeded = await w.Act(new SeedSite(export, w.B) { StopBeforeReplay = true });

        if (synchronised)
        {
            await AssertAdoptedAndOpens(w, seeded, siteB);
        }
        else
        {
            await AssertRefusedAsUncorroborated(w, seeded, siteB);
        }
    }

    // A seed is judged against the last HLC its loaded rows hold, which is A's last stamp, at T, and
    // not against the moment of the export. With the flag off and the exporter out of reach nothing
    // corroborates, so only the distance from that HLC decides:
    //
    //   exported at T, loaded 60 s later              60 s ahead of the seed's HLC (the bound)  accepted
    //   exported at T, loaded 60.001 s later          60.001 s ahead                            refused
    //   ten idle minutes, exported at T + 10 min,     630 s ahead of the seed's HLC, though     refused
    //     loaded 30 s later                           only 30 s after the export
    [CaseTheory("C-125", "T-5")]
    [InlineData(0, 60_000, true)]
    [InlineData(0, 60_001, false)]
    [InlineData(600_000, 30_000, false)]
    public async Task C125_a_seed_loaded_within_the_bound_of_the_seeds_last_hlc_is_accepted_without_corroboration_and_beyond_it_is_not_however_recent_the_export(
        int idleBeforeExportMilliseconds, int elapsedAfterExportMilliseconds, bool accepted)
    {
        await using var w = await SpecWorld.TwoSites(spec => WithFlagAtB(spec, synchronised: false));
        var siteB = (await w.Replication(w.B)).Site;
        if (idleBeforeExportMilliseconds > 0)
        {
            await w.Elapse(TimeSpan.FromMilliseconds(idleBeforeExportMilliseconds));
        }

        var export = await w.ExportSeed(w.A);
        await w.Elapse(TimeSpan.FromMilliseconds(elapsedAfterExportMilliseconds));
        await w.Cut(w.A, w.B);

        var seeded = await w.Act(new SeedSite(export, w.B) { StopBeforeReplay = true });

        if (accepted)
        {
            await AssertAdoptedAndOpens(w, seeded, siteB);
        }
        else
        {
            await AssertRefusedAsUncorroborated(w, seeded, siteB);
        }
    }

    private static WorldSpec WithFlagAtB(WorldSpec spec, bool synchronised) =>
        spec with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = synchronised }]) };

    /// <summary>
    /// The adoption was accepted: an incarnation adopted, the acceptance a corroboration at the
    /// wall clock of the adoption (T-5, T-8), the open check opens, and a write commits under the new
    /// incarnation.
    /// </summary>
    private static async Task AssertAdoptedAndOpens(SpecWorld w, RestoreReport seeded, SiteId site)
    {
        Assert.Null(seeded.Refusal);
        Assert.Equal(RestoreStep.Adopted, seeded.Step);
        var incarnation = Assert.NotNull(seeded.Incarnation);
        var clocks = (await w.Replication(seeded.Instance)).Clocks;
        Assert.Equal(clocks.WallClock, clocks.LastCorroboratedWallClock);

        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(seeded.Instance))).Step);
        var write = await w.ActAssertCommitted(new CreateProject(seeded.Instance, w.Admin, "after-the-seed", "After the seed"));
        Assert.Equal(new OriginStream(site, incarnation), Assert.Single(write.Changes).Coordinates.Stream);
    }

    /// <summary>
    /// The adoption was refused as uncorroborated: no incarnation, no replicated write of the site in
    /// the log, the open check answers as the load did, and a write is refused and logs nothing.
    /// </summary>
    private static async Task AssertRefusedAsUncorroborated(SpecWorld w, RestoreReport seeded, SiteId site)
    {
        var uncorroborated = new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.ClockUncorroborated };
        Assert.Equal(uncorroborated, seeded.Refusal);
        Assert.Null(seeded.Incarnation);
        Assert.DoesNotContain((await w.Log(seeded.Instance)).Changes, c => c.Envelope.Coordinates.Origin == site);

        var completed = await w.Act(new CompleteRestore(seeded.Instance));
        Assert.Equal(seeded.Step, completed.Step);
        Assert.Equal(uncorroborated, completed.Refusal);
        Assert.NotEqual(RestoreStep.Open, completed.Step);

        var write = await w.Act(new CreateProject(seeded.Instance, w.Admin, "refused", "Refused"));
        Assert.False(write.IsCommitted, "A seeded instance whose adoption was refused writes nothing.");
        Assert.Empty(write.Changes);
        Assert.DoesNotContain((await w.Log(seeded.Instance)).Changes, c => c.Envelope.Coordinates.Origin == site);
    }
}
