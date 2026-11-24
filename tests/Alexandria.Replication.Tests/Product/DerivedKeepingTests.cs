using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// What a site keeps of derived data (G-6) on both clocks of K-2, what a purge takes of its own rows
// (X-5), and what a seed carries and a restore serves.
public sealed class DerivedKeepingTests
{
    private static readonly TimeSpan PastMinimumAge = TimeSpan.FromDays(91);

    // K-2 and G-6 (pins collection's reading of the running-time counter): A's wall clock jumps
    // ninety-one days ahead while its running time does not move; g1, superseded, keeps its chunks.
    [Fact]
    public async Task A_wall_clock_jump_alone_collects_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second"));
        await w.Clock(w.A, new ClockStep.JumpWallClock(PastMinimumAge));
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await AssertChunksHeld(w, w.A, g1.Generation, g1.OutputHash);
    }

    // K-2 and G-6 (pins collection's reading of the wall clock): ninety-one days of running time pass
    // while A's wall clock is set back by as much; g1, superseded, keeps its chunks.
    [Fact]
    public async Task Running_time_alone_collects_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second"));
        await w.Elapse(w.A, PastMinimumAge);
        await w.Clock(w.A, new ClockStep.JumpWallClock(-PastMinimumAge));
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await AssertChunksHeld(w, w.A, g1.Generation, g1.OutputHash);
    }

    // G-6 (pins that an empty generation is never collected): it has no chunk to collect, and past
    // the minimum age, superseded, it still counts as holding its empty chunk set.
    [Fact]
    public async Task An_empty_generation_is_never_collected()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var empty = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks())).Value;
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second"));
        await w.Elapse(PastMinimumAge);
        var job = await w.RunJob(w.A, SiteJob.ChunkCollection);
        Assert.DoesNotContain(empty.Generation, job.GenerationsCollected);
        Assert.True((await w.Derived(w.A)).Generations[empty.Generation.Id].ChunksPresent);
    }

    // X-5 (pins the purge of the site's own rows about a source): a purge takes the source's entry
    // off the reconciler's queue.
    [Fact]
    public async Task A_purge_takes_the_sources_entry_off_the_queue()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"));
        AssertSetup((await w.RunJob(w.A, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding.Any(q => q.Source == d.Revision), "A to queue r");
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(d.Page), "removed"));
        Assert.DoesNotContain((await w.Derived(w.A)).DueForLocalEmbedding, q => q.Source == d.Revision);
    }

    // G-6 for seeds (pins which chunks a seed carries): the chunks of the lexically active
    // generation of current sources only; r1's g1, superseded but not yet collected at A, is not
    // held at the seeded site.
    [Fact]
    public async Task A_seed_carries_no_chunks_of_a_superseded_source()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old"))).Value;
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second"))).Value;
        var g2 = (await PublishAssertCommitted(w, w.A, r2, d.Page, d.Configuration, Chunks("second"))).Value;
        await AssertChunksHeld(w, w.A, g1.Generation, g1.OutputHash);
        var seeded = await w.SeedFrom(w.A, w.B);
        if (seeded.Step != RestoreStep.Open)
        {
            await w.CompleteAssertOpen(seeded.Instance, w.A);
        }

        await AssertChunksNotHeld(w, seeded.Instance, g1.Generation, "a seed carries chunks of current sources only");
        await AssertChunksHeld(w, seeded.Instance, g2.Generation, g2.OutputHash);
    }

    // G-6 for seeds (pins that a seed carries vectors): the vectors held on the chunks of the
    // lexically active generation go with them.
    [Fact]
    public async Task A_seed_carries_the_vectors_of_the_lexically_active_generation()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "two"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space);
        var seeded = await w.SeedFrom(w.A, w.B);
        if (seeded.Step != RestoreStep.Open)
        {
            await w.CompleteAssertOpen(seeded.Instance, w.A);
        }

        Assert.Equal(2, (await VectorsOf(w, seeded.Instance, d.Space, g.OutputHash)).Count);
    }

    // K-2 and G-6 (pins the counter stored with every reading): the inactivity a received change records is stored with the counter at
    // its reading. g1 stops being active at B ten days after B's last stamped write; restored from a
    // backup taken then, B#2 collects g1 one minimum age after it stopped, not ten days later.
    [Fact]
    public async Task A_site_restored_from_a_backup_collects_one_minimum_age_after_a_generation_stopped_being_active()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("old"))).Value;
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(10));
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second"));
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"B#2 to open ({restored.Step})");
        await w.Elapse(PastMinimumAge);
        var collected = await w.RunJob(restored.Instance, SiteJob.ChunkCollection);
        Assert.Contains(g1.Generation, collected.GenerationsCollected);
    }

    // R-7 and G-7 (pins the restore's reassertion of the spaces served): a restored site serves
    // again the spaces its backup's roles say it served, and says so in its site row.
    [Fact]
    public async Task A_restored_site_reasserts_the_spaces_it_serves()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        if (restored.Step != RestoreStep.Open)
        {
            await w.CompleteAssertOpen(restored.Instance, w.B);
        }

        await w.Settle();
        foreach (var site in new[] { restored.Instance, w.B })
        {
            Assert.Contains(d.Space, (await w.Registers(site)).SiteRows[siteA].ServedEmbeddingSpaces.Value);
        }
    }
}
