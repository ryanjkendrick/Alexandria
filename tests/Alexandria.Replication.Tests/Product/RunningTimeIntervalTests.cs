using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Replication.Tests.Product;

public sealed class RunningTimeIntervalTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // K-2, decision 116: a crash loses at most the interval. What a long transaction took after its reading is in no
    // counter, so the interval runs from the reading and not from the transaction's end.
    [Fact]
    public async Task The_interval_runs_from_the_reading_a_transaction_stored_and_not_from_its_end()
    {
        var commit = new Committing();
        var (a, b, administrator) = await DirectSite.CreatePair(observer: commit);
        await using var first = a;
        await using var second = b;
        var before = await Counter(a);
        commit.Next = () => a.Clock.Advance(TimeSpan.FromMinutes(4));
        (await a.Site.CreateLabel(administrator, "Label", Cancel)).AssertCommitted();
        Assert.Null(commit.Next);
        Assert.Equal(before, await Counter(a));

        a.Clock.Advance(TimeSpan.FromSeconds(30));
        await a.Site.StoreRunningTime(Cancel);
        Assert.Equal(before, await Counter(a));

        a.Clock.Advance(TimeSpan.FromMinutes(4));
        await a.Site.StoreRunningTime(Cancel);
        Assert.Equal(before + TimeSpan.FromMinutes(8.5), await Counter(a));
    }

    private static async Task<TimeSpan> Counter(DirectSite site) => (await site.Read(r => r.Counter(Cancel)))!.RunTime.Elapsed;

    /// <summary>Does one thing while the next transaction that commits is still open.</summary>
    private sealed class Committing : DbTransactionInterceptor
    {
        public Action? Next { get; set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            var next = Next;
            Next = null;
            next?.Invoke();
            return ValueTask.FromResult(result);
        }
    }
}
