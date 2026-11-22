using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_11;

// Rule I-8 (a retired instance fences itself): every pull request carries the puller's retired map
// with its fences, which the responder merges as any incarnation update; an instance that learns
// its incarnation is retired, as responder or as puller, stops writing under the exclusion that
// allocates sequences, sets its fence to what it has written, reports that fence, and raises an
// alert; it still serves its streams up to the fence, and its peer still pulls from it, so a
// restore merges with an old instance that is still running, however late its writes arrive.
// With T-1 (the sequence follows commit order) for the race.
// Cases: C-012 (I-8), whose case test is the worked example in Spec/Support/Examples, with rule
// tests here: the puller's side, late writes, and the responder's merge of the request's map.
// C-117 (I-8, T-1): the write racing the fencing. On SQLite the race interleaves at transaction
// starts; it is honest only with real concurrency, which is the PostgreSQL run of package P0-19.
// The responder's side of the fencing exchange is asserted step by step on C-010 (FenceTests).
public sealed class SelfFencingTests
{
    // ---- C-012 -------------------------------------------------------------------------------

    // The restore's replay pull carried its retired map, so B knows A's old incarnation is retired.
    // The stale instance writes, then pulls from B: the answer tells it, and it fences itself at
    // what it wrote, which B has not taken yet. B then pulls from it, as it still may, and takes it.
    [CaseFact("C-012", "I-8")]
    public async Task C012_a_stale_instance_that_learns_as_a_puller_that_it_is_retired_fences_itself_at_what_it_wrote_and_still_serves_that_to_its_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var original = (await w.Replication(w.A)).CurrentIncarnation;
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        Assert.Equal(RestoreStep.Open, restored.Step);
        var fenceAtB = Assert.NotNull(Assert.IsType<KnownIncarnation>((await w.Replication(w.B)).IncarnationOf(original)).Fence);

        var late = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "written before it learns" })).Last();
        Assert.True(late.Coordinates.Sequence > fenceAtB, "The stale instance's write is above the fence B holds until the instance reports its own.");

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed).AssertPullerFenced();

        var stale = await w.Replication(w.A);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, stale.ReadOnly);
        Assert.False(Assert.IsType<KnownIncarnation>(stale.IncarnationOf(original)).IsCurrent);
        Assert.Equal(late.Coordinates.Sequence, stale.IncarnationOf(original)?.Fence);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.SelfFenced);
        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "after it fenced itself" }))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.IncarnationRetired);
        Assert.Null(await w.Disposition(w.B, late));

        var served = (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

        served.Got(late).AssertDisposition(ChangeDisposition.Applied, "the stale instance's write, under the fence it reported");
        Assert.Equal(late.Coordinates.Sequence, (await w.Replication(w.B)).IncarnationOf(original)?.Fence);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected);
    }

    // The stale instance is cut off from B for a day and writes three times meanwhile, eight hours
    // apart, never learning. When the link returns it learns, fences itself at its last write, and
    // B and the restored instance take all three: a restore merges with the old instance.
    [CaseFact("C-012", "I-8")]
    public async Task C012_a_restore_merges_with_an_old_instance_that_is_still_running_however_late_its_writes_arrive()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var original = (await w.Replication(w.A)).CurrentIncarnation;
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        Assert.Equal(RestoreStep.Open, restored.Step);
        await w.Cut(w.A, w.B);

        var late = new List<ChangeRef>();
        for (var i = 1; i <= 3; i++)
        {
            await w.Elapse(TimeSpan.FromHours(8));
            late.Add((await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = $"late {i}" })).Last());
        }

        var fromRestored = (await w.ActAssertCommitted(new UpdatePage(restored.Instance, w.Admin, page) { Position = "from the restored instance" })).Last();
        await w.Heal(w.A, w.B);
        await w.Settle();

        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(w.A)).ReadOnly);
        foreach (var site in new[] { w.B, restored.Instance })
        {
            Assert.Equal(late[^1].Coordinates.Sequence, (await w.Replication(site)).IncarnationOf(original)?.Fence);
            foreach (var change in late)
            {
                (await w.Disposition(site, change)).AssertDisposition(ChangeDisposition.Applied, $"the stale instance's write {change.Coordinates.Sequence} at {site}");
            }

            var registers = (await w.Registers(site)).Pages[page.Id];
            Assert.Equal(new Register<string>("late 3", late[^1].Hlc), registers.Title);
            Assert.Equal(new Register<string>("from the restored instance", fromRestored.Hlc), registers.Position);
        }

        await w.AssertRegistersEqual(restored.Instance, w.B);
    }

    // A seed rebuilds B. Its catch-up pull from A carries its retired map, in which B's earlier
    // incarnation is fenced at what A had received of it: A, the responder, merges it, so A knows
    // the retirement before it ever pulls from the new instance. (The read-only incarnation call
    // the load made first records nothing about the caller.)
    [CaseFact("C-012", "I-8")]
    public async Task C012_a_responder_merges_the_retired_map_that_a_pull_request_carries()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var original = (await w.Replication(w.B)).CurrentIncarnation;
        var written = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "made-at-b", "Made at B"))).Last();
        await w.Settle();

        var seeded = await w.SeedFrom(w.A, w.B);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        var atA = Assert.IsType<KnownIncarnation>((await w.Replication(w.A)).IncarnationOf(original));
        Assert.False(atA.IsCurrent, "A learned from the seeded instance's pull request that B's earlier incarnation is retired.");
        Assert.Equal(written.Coordinates.Sequence, atA.Fence);
    }

    // ---- C-117 -------------------------------------------------------------------------------

    // Each repetition restores the current instance of A from a backup taken now, without
    // replacing it, so it becomes stale; the restore's replay tells B that its incarnation is
    // retired, and B then takes the new instance's adoption. The race is a write at the stale
    // instance against B's pull from it, in which it learns and fences itself. Either the write
    // commits first, and is then at or below the fence the instance reports and is served in that
    // same pull, or the fence comes first and the write is refused and takes no sequence (T-1).
    [CaseFact("C-117", "I-8", "T-1")]
    public async Task C117_a_write_racing_the_moment_a_stale_instance_fences_itself_is_never_above_the_fence_it_reports_and_never_left_unserved()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var current = w.A;
        var racing = (Instance: w.A, Incarnation: (await w.Replication(w.A)).CurrentIncarnation);
        var committed = 0;
        var refused = 0;

        var report = await w.Race<WriteOutcome<Done>, DeliveryReport>(
            "a write at a stale instance against the pull in which it fences itself",
            async (world, repetition) =>
            {
                var stale = current;
                var incarnation = (await world.Replication(stale)).CurrentIncarnation;
                var backup = await world.TakeBackup(stale);
                var restored = await world.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
                Assert.Equal(RestoreStep.Open, restored.Step);
                await world.Pull(world.B, restored.Instance);
                Assert.False(
                    Assert.IsType<KnownIncarnation>((await world.Replication(world.B)).IncarnationOf(incarnation)).IsCurrent,
                    "B holds the stale instance's incarnation retired before the race.");
                racing = (stale, incarnation);
                current = restored.Instance;
                return new RacePair<WriteOutcome<Done>, DeliveryReport>(
                    new UpdatePage(stale, world.Admin, page) { Title = $"race {repetition}" },
                    Pull.Everything(world.B, stale));
            },
            async (world, run) =>
            {
                var (stale, incarnation) = racing;
                var stream = new OriginStream(siteA, incarnation);
                run.Second.AssertExchange(ExchangeResult.Completed).AssertResponderFenced();
                if (run.First.IsCommitted)
                {
                    committed++;
                }
                else
                {
                    run.First.AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.IncarnationRetired);
                    refused++;
                }

                var atB = await world.Replication(world.B);
                var fence = Assert.NotNull(Assert.IsType<KnownIncarnation>(atB.IncarnationOf(incarnation)).Fence);
                Assert.Equal(fence, (await world.Replication(stale)).IncarnationOf(incarnation)?.Fence);

                // Nothing of the stale instance's incarnation is above the fence it reported, and
                // the stream is gap-free up to it (T-1): a refused write took no sequence.
                var sequences = (await world.Log(stale)).Changes
                    .Where(c => c.Envelope.Coordinates.Stream == stream)
                    .Select(c => c.Envelope.Coordinates.Sequence.Value)
                    .Order()
                    .ToList();
                Assert.Equal(Enumerable.Range(1, (int)fence.Value).Select(i => (long)i), sequences);

                // None is left unserved: B received the stream up to the fence in that same pull.
                Assert.Equal(fence, atB.CursorOf(stream)?.Received);
                if (run.First.IsCommitted)
                {
                    var write = Assert.Single(run.First.Changes);
                    Assert.Equal(fence, write.Coordinates.Sequence);
                    run.Second.Got(write).AssertDisposition(ChangeDisposition.Applied, $"the racing write, served in the pull that fenced its instance (schedule {run.Schedule})");
                }
            });

        Assert.Equal(100, report.Runs.Count);

        // On the in-memory engine the scheduler draws the order from the race's fixed seed, so both
        // orders are certain to occur; on PostgreSQL the database decides the order, and package
        // P0-19 decides whether this assertion applies there.
        Assert.True(committed > 0 && refused > 0, $"The race exercised one order only ({committed} writes committed before the fence, {refused} refused after it).");
    }
}
