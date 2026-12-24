using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Tests.Spec.P1A_1;

namespace Alexandria.Replication.Tests.Product;

/// <summary>
/// The clock of a store's waits (decision 112): the one its maker gives, where it gives one. The clocks here
/// stand still until the test moves them, so a wait that went by the system's would end by itself.
/// </summary>
public sealed class WriterQueueClockTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_store_made_with_a_source_of_time_waits_for_its_turn_by_that_source()
    {
        var time = new ManualTime();
        await using var site = await FileSite.Create(
            f => new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, f.Connect()) { CounterLockTimeout = Bound }, time);
        var (holder, release) = await Hold(work => site.Write(work));

        var waiting = Task.Run(() => site.Write(_ => Task.CompletedTask), Cancel);
        await Task.Delay(TimeSpan.FromSeconds(1), Cancel);
        Assert.False(waiting.IsCompleted, "The write did not wait by the clock its store was given.");
        time.Advance(Bound);

        await Assert.ThrowsAsync<CounterUnavailableException>(() => waiting.WaitAsync(Limit, Cancel));
        release.SetResult();
        await holder.WaitAsync(Limit, Cancel);
    }

    // What had passed of a write's bound when a backup took the turn still counts when the backup has ended.
    [Fact]
    public async Task A_bound_that_a_backup_stopped_goes_on_from_where_it_was()
    {
        var time = new ManualTime();
        await using var site = await FileSite.Create(
            f => new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, f.Connect()) { CounterLockTimeout = Bound }, time);
        var (first, releaseFirst) = await Hold(work => site.Write(work));
        var backupHas = new TaskCompletionSource();
        var releaseBackup = new TaskCompletionSource();
        var backup = site.Store.HoldWritersForBackup(
            async cancel =>
            {
                backupHas.SetResult();
                await releaseBackup.Task.WaitAsync(Limit, cancel);
            },
            Cancel);
        var lastHas = new TaskCompletionSource();
        var releaseLast = new TaskCompletionSource();
        var last = site.Write(async cancel =>
        {
            lastHas.SetResult();
            await releaseLast.Task.WaitAsync(Limit, cancel);
        });
        var waiting = site.Write(_ => Task.CompletedTask);

        time.Advance(Bound * 0.75);
        releaseFirst.SetResult();
        await backupHas.Task.WaitAsync(Limit, Cancel);
        time.Advance(Bound * 10);
        Assert.False(waiting.IsCompleted, "The bound ran while a backup had the turn.");
        releaseBackup.SetResult();
        await lastHas.Task.WaitAsync(Limit, Cancel);
        time.Advance(Bound * 0.2);
        Assert.False(waiting.IsCompleted, "The bound ran while a backup had the turn.");
        time.Advance(Bound * 0.1);

        await Assert.ThrowsAsync<CounterUnavailableException>(() => waiting.WaitAsync(Limit, Cancel));
        releaseLast.SetResult();
        await Task.WhenAll(first, backup, last).WaitAsync(Limit, Cancel);
    }

    /// <summary>A write that has its turn, and holds it until it is released.</summary>
    private static async Task<(Task<bool> Write, TaskCompletionSource Release)> Hold(Func<Func<CancellationToken, Task>, Task<bool>> write)
    {
        var inside = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var holding = Task.Run(() => write(async cancel =>
        {
            inside.SetResult();
            await release.Task.WaitAsync(Limit, cancel);
        }));
        await inside.Task.WaitAsync(Limit, Cancel);
        return (holding, release);
    }
}
