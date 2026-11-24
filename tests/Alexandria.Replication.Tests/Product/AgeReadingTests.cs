using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// K-2 at the deciding site, for each job that removes on an age: an age runs on the wall clock from
// the latest of the record's creation time, its HLC and this site's storing of it, and on the
// running-time counter from that storing, never from the counter's zero. The specification tests
// and the "each clock alone" tests take a site whose whole running time is below the age; these
// take one that has run past it, so that each reading at storing is seen on its own (the review's
// K04, K05, K07, A03a, A03b, A03d, G03). And K-3 through the contract.
public sealed class AgeReadingTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);
    private static readonly TimeSpan PastThePeriod = TimeSpan.FromDays(731);

    // K-1 and K-2 (pins the wall-clock reading of this site's storing, for pruning): B writes x
    // while apart from A; 100 days on, A takes it with its wall clock 30 days ahead, then the clock is
    // put right. 91 days later x was made 191 days ago, but A stored it 61 days ago on its wall
    // clock: x is kept.
    [Fact]
    public async Task Pruning_measures_the_wall_clock_from_this_sites_storing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var x = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "x", "Text"))).Changes;
        await w.Elapse(TimeSpan.FromDays(100));
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromDays(30)));
        await w.Heal(w.A, w.B);
        await w.Pull(w.A, w.B);
        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromDays(30)));
        await w.Elapse(PastTheAge);
        await w.Settle();

        var pruned = await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        Assert.DoesNotContain(pruned.ChangesPruned, c => x.Any(l => l.Id == c.Id));
        Assert.NotNull(await w.StoredChange(w.A, x[0]));
    }

    // K-1 and K-2 (pins the running-time reading of this site's storing, for pruning): A has run for
    // 100 days when it takes B's x; its wall clock then jumps 100 days ahead. On running time x was
    // stored just now: it is kept.
    [Fact]
    public async Task Pruning_measures_running_time_from_this_sites_storing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(100));
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "Ops"))).Value;
        var x = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "x", "Text"))).Changes;
        await w.Settle();
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromDays(100)));

        var pruned = await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        Assert.DoesNotContain(pruned.ChangesPruned, c => x.Any(f => f.Id == c.Id));
    }

    // K-1 and K-2 (pins the HLC's reading, for pruning): B's clock runs 100 days ahead; A takes B's
    // write and accepts the skew (T-6), so A's HLC moves 100 days ahead (T-3). A's own write y, made
    // and stored on A's wall clock, carries that HLC: 91 days on, its HLC is still in A's future, and
    // y is kept.
    [Fact]
    public async Task Pruning_takes_the_hlc_of_a_change_written_after_a_skew_was_accepted()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        await w.Skew(w.B, TimeSpan.FromDays(100));
        Assert.True((await w.Act(new CreatePage(w.B, w.Admin, project, "ahead", "Text"))).IsCommitted, "Setup: B writes with its clock 100 days ahead.");
        await w.Pull(w.A, w.B);
        Assert.True((await w.Act(new AcceptSkew(w.A, w.Admin, w.B))).IsCommitted, "Setup: A accepts B's skew.");

        var y = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "y", "Text"));
        await w.Pull(w.B, w.A);
        await w.Elapse(PastTheAge);
        await w.Pull(w.B, w.A);
        var pruned = await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        Assert.DoesNotContain(pruned.ChangesPruned, c => y.Changes.Any(a => a.Id == c.Id));
    }

    // K-3 and K-2 (pins the wall-clock reading of the receipt of an audit event): B writes an
    // activity event while apart from A; 100 days on, A takes it with its wall clock 30 days ahead,
    // then the clock is put right. 731 days later the event was made 831 days ago, but A stored it
    // 701 days ago on its wall clock: it stays.
    [Fact]
    public async Task Activity_audit_retention_measures_the_wall_clock_from_this_sites_receipt()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new WriteAuditEvent(w.B, w.Admin, AuditClass.Activity, "probe.activity"));
        await w.Elapse(TimeSpan.FromDays(100));
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromDays(30)));
        await w.Heal(w.A, w.B);
        await w.Pull(w.A, w.B);
        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromDays(30)));
        await w.Elapse(PastThePeriod);
        await w.Settle();

        await w.RunJob(w.A, SiteJob.Retention);
        Assert.Equal(1, await ActivityEvents(w, w.A));
    }

    // K-3 and K-2 (pins the running-time reading of the receipt of an audit event): A has run 731
    // days when it takes B's activity event; its wall clock then jumps 731 days ahead. On running
    // time the event was stored just now: it stays.
    [Fact]
    public async Task Activity_audit_retention_measures_running_time_from_this_sites_receipt()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Elapse(PastThePeriod);
        await w.ActAssertCommitted(new WriteAuditEvent(w.B, w.Admin, AuditClass.Activity, "probe.activity"));
        await w.Settle();
        await w.Clock(w.A, new ClockStep.JumpWallClock(PastThePeriod));

        await w.RunJob(w.A, SiteJob.Retention);
        Assert.Equal(1, await ActivityEvents(w, w.A));
    }

    // K-3 and K-2 (pins the HLC's reading for an audit event): A accepts B's skew of 100 days, and its
    // HLC moves ahead; A's own activity event, made and stored on A's wall clock, carries that HLC.
    // 731 days on, its HLC is 631 days old: it stays.
    [Fact]
    public async Task Activity_audit_retention_takes_the_hlc_of_an_event_written_after_a_skew_was_accepted()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Skew(w.B, TimeSpan.FromDays(100));
        await w.ActAssertCommitted(new WriteAuditEvent(w.B, w.Admin, AuditClass.Administrative, "probe.push"));
        await w.Pull(w.A, w.B);
        Assert.True((await w.Act(new AcceptSkew(w.A, w.Admin, w.B))).IsCommitted, "Setup: A accepts B's skew.");

        await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "probe.activity"));
        await w.Pull(w.B, w.A);
        await w.Elapse(PastThePeriod);
        await w.Pull(w.B, w.A);
        await w.RunJob(w.A, SiteJob.Retention);
        Assert.Equal(1, await ActivityEvents(w, w.A));
    }

    // G-6 and K-2 (pins the running-time reading of when a generation stopped being active, for chunk
    // collection): A has run 100 days; g1 of r1 stops being active when r2 replaces it and its
    // generation is published; A's wall clock then jumps 100 days ahead. On running time g1 stopped
    // being active just now: its chunks are kept.
    [Fact]
    public async Task Chunk_collection_measures_running_time_from_when_the_generation_stopped_being_active()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.Elapse(TimeSpan.FromDays(100));
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one"))).Value;
        await w.Settle();
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "two"))).Value;
        await PublishAssertCommitted(w, w.A, r2, d.Page, d.Configuration, Chunks("two"));
        await w.Settle();
        AssertSetup((await w.Derived(w.A)).Generations[g1.Generation.Id].ChunksPresent, "A to hold g1's chunks");
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromDays(100)));

        await w.RunJob(w.A, SiteJob.ChunkCollection);
        Assert.True((await w.Derived(w.A)).Generations[g1.Generation.Id].ChunksPresent, "K-2, G-6: g1 stopped being active just now in running time.");
    }

    // K-3 through the contract: an activity event written at A goes at each site once 730 days have
    // passed on both clocks and the peer has acknowledged it, each on its own pass; an administrative
    // event stays. 729 days on, nothing goes.
    [Fact]
    public async Task An_activity_audit_event_goes_after_its_period_at_each_site_and_an_administrative_one_stays()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "probe.activity"));
        await w.Settle();
        var activity = await ActivityEvents(w, w.A);
        var administrative = (await w.Registers(w.A)).AuditEvents.Values.Count(a => a.Class == AuditClass.Administrative);
        AssertSetup(activity >= 1 && await ActivityEvents(w, w.B) == activity, "both sites to hold the activity event");

        await w.Elapse(TimeSpan.FromDays(729));
        await w.Settle();
        await w.RunJob(w.A, SiteJob.Retention);
        Assert.Equal(activity, await ActivityEvents(w, w.A));

        await w.Elapse(TimeSpan.FromDays(2));
        await w.Settle();
        await w.RunJob(w.A, SiteJob.Retention);
        Assert.Equal(0, await ActivityEvents(w, w.A));
        Assert.Equal(activity, await ActivityEvents(w, w.B));
        await w.RunJob(w.B, SiteJob.Retention);
        Assert.Equal(0, await ActivityEvents(w, w.B));
        Assert.True((await w.Registers(w.A)).AuditEvents.Values.Count(a => a.Class == AuditClass.Administrative) >= administrative);
    }

    private static async Task<int> ActivityEvents(SpecWorld w, SiteRef site) =>
        (await w.Registers(site)).AuditEvents.Values.Count(a => a.Class == AuditClass.Activity);
}
