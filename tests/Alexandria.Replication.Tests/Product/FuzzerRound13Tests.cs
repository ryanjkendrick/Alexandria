using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's thirteenth round of P0-17, by the numbers of its report and the
// lead's rulings.
public sealed class FuzzerRound13Tests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // l62 (T-5, I-9), what the product does: a restore whose loaded rows hold an HLC at the largest
    // logical counter, at the wall clock's millisecond, cannot stamp its adoption. A's next stamp is
    // made to take the largest counter, and B applies that change, so B is read-only because its
    // logical counter is exhausted. B is backed up and restored beside, rejoining, stopped before the
    // replay, to open degraded if A is out of reach. The adoption is refused as the guard refuses any
    // write, with the reason: the instance stays loaded, in maintenance, with no incarnation and no
    // mark, and writes nothing replicated; only the refusal is kept, so that the open check answers
    // it. Completed again on the same millisecond it is refused again. Once the wall clock has passed
    // that millisecond, the completion adopts, and goes on as any restore does: with A in reach it
    // takes its mark and, holding all of it, opens; with A out of reach it opens degraded.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Finding_l62_a_restore_that_cannot_stamp_its_adoption_is_refused_and_writes_nothing_until_the_wall_clock_passes_the_counter(bool peerInReach)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var incarnationA = (await a.Read(r => r.Counter(default)))!.Incarnation!.Value;
        await a.Store.Transactions.Run(new SetClock(new Hlc(DirectSite.Start.ToUnixTimeMilliseconds(), uint.MaxValue - 1, DirectSite.SiteA, incarnationA)), Cancel);
        var full = (await a.Site.CreateProject(admin, "p2", "ops", Cancel)).AssertCommittedHlc();
        AssertSetup(full.Logical == uint.MaxValue, "A's write to take the largest logical counter");
        await b.PullFrom(a);
        AssertSetup((await b.Site.ObserveReplication(Cancel)).ReadOnly == ReadOnlyCause.LogicalCounterExhausted, "B to be read-only, its logical counter exhausted");

        await using var restored = await b.Backup();
        var log = await restored.Read(r => r.Changes(default));
        var rows = await restored.Read(r => r.ReplicatedRows(default));
        IPeerLink link = peerInReach ? new DirectLink(a.Site, DirectSite.SiteB) : new NoAnswer();

        var progress = await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: true, StopBeforeReplay: true), link, Cancel);

        Assert.Equal(RestorePhase.Loaded, progress.Phase);
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.LogicalCounterExhausted), progress.Refusal);
        Assert.Null(progress.Incarnation);
        await AssertLoadedAndRefused(restored, full, log, rows);
        Assert.Equal(WriteRefusal.NotAdopted, (await restored.Site.CreateProject(admin, "p3", "web", Cancel)).Refusal);

        var again = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal(RestorePhase.Loaded, again.Phase);
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.LogicalCounterExhausted), again.Refusal);
        await AssertLoadedAndRefused(restored, full, log, rows);

        a.Clock.Advance(TimeSpan.FromMilliseconds(1));
        b.Clock.Advance(TimeSpan.FromMilliseconds(1));
        var completed = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Null(completed.Refusal);
        Assert.Equal(RestorePhase.Open, completed.Phase);
        Assert.Equal(peerInReach ? ServiceMode.Open : ServiceMode.OpenDegraded, completed.Mode);
        var adopted = (await restored.Read(r => r.Counter(default)))!;
        Assert.NotNull(adopted.Incarnation);
        var own = (await restored.Read(r => r.Find<SiteRow>(new EntityId(DirectSite.SiteB.Value), default)))!;
        Assert.Equal(adopted.Incarnation, own.CurrentIncarnation);
        Assert.Equal(new Hlc(full.PhysicalMilliseconds + 1, 0, DirectSite.SiteB, adopted.Incarnation!.Value), own.CurrentIncarnationHlc);
        Assert.True((await restored.Site.CreateProject(admin, "p3", "web", Cancel)).IsCommitted);
    }

    // What a restore refused its adoption is left as: loaded, in maintenance, not adopted, its
    // refusal kept, no mark; its clock as the backup held it; its log and replicated rows as loaded.
    private static async Task AssertLoadedAndRefused(DirectSite restored, Hlc full, IReadOnlyList<ChangeRow> log, IReadOnlyList<ReplicatedRow> rows)
    {
        var state = (await restored.Read(r => r.State(default)))!;
        Assert.Equal(RestorePhase.Loaded, state.RestorePhase);
        Assert.Equal(ServiceMode.Maintenance, state.Mode);
        Assert.Equal(StampRefusal.LogicalCounterExhausted, state.AdoptionRefusal);
        Assert.Empty(state.HighWaterMark);
        var counter = (await restored.Read(r => r.Counter(default)))!;
        Assert.Null(counter.Incarnation);
        Assert.Equal(full, counter.LastHlc);
        Assert.Equal(log, await restored.Read(r => r.Changes(default)));
        Assert.Equal(rows.Count, (await restored.Read(r => r.ReplicatedRows(default))).Count);
        var seen = await restored.Site.ObserveReplication(Cancel);
        Assert.Equal(ReadOnlyCause.Maintenance, seen.ReadOnly);
        Assert.Equal(RestorePhase.Loaded, seen.RestorePhase);
        Assert.Empty(seen.Alerts);
        Assert.DoesNotContain((await restored.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.LogicalCounterExhausted);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    private sealed class SetClock(Hlc hlc) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken) =>
            Task.FromResult(TransactionEnd<bool>.Committed(true, counter! with { LastHlc = hlc }));
    }

    private sealed class NoAnswer : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }
}

internal static class Round13Assertions
{
    public static Hlc AssertCommittedHlc<T>(this LocalWriteOutcome<T> outcome)
    {
        Assert.True(outcome.IsCommitted, $"Expected the write to commit, but it was refused: {outcome.Refusal}.");
        return outcome.Hlc!.Value;
    }
}
