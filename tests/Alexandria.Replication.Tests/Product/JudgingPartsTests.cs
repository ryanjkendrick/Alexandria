using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// Decisions 139 and 146 (X-4, I-9, I-10): each later part asks again "that the instance has not gone back (I-10) and that the
// pruned-history check has not stopped it (I-9)". The simulation cannot have an instance found so between two parts of one judging: nothing of the harness runs there
// but a stop, a failure or a clock.
public sealed class JudgingPartsTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // A, an hour ahead, created a page, expunged another and created a third; B holds all of it deferred for skew. B is found
    // gone back, or is stopped at pruned history, once the first of the parts is committed, which put nothing behind the purge.
    // To the pull of the first the peer is out of reach, and that of the second is completed (I-9, decision 147).
    // Catches: a later part that judges on at an instance that has stopped for good, a purge among what it applies; an
    // exchange that goes on to batches there; an override that says that nothing is deferred, or is refused.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task A_later_part_applies_nothing_at_an_instance_that_has_stopped(bool byTheOverride, bool goneBack)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var purged = (await a.Site.CreatePage(admin, project.Id, "Purged", "Text", null, null, Cancel)).AssertCommitted().Page;
        await b.PullFrom(a);
        a.Clock.Advance(TimeSpan.FromHours(1));
        var first = (await a.Site.CreatePage(admin, project.Id, "First", "Text", null, null, Cancel)).AssertCommitted().Page;
        (await a.Site.Expunge(admin, [purged], "removed", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var deferred = (await b.Read(r => r.Buffer(Cancel))).Count;
        Assert.All(await b.Read(r => r.Buffer(Cancel)), e => Assert.Equal(BufferReason.ClockSkew, e.Reason));

        // The transactions: the handshake's, or the one that raises the clock and the first part; and then the purge's.
        b.Transactions.At(byTheOverride ? 3 : 2, goneBack ? b.HasGoneBack : b.HasStoppedAtPrunedHistory);
        if (byTheOverride)
        {
            var accepted = (await b.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
            Assert.Equal((deferred, deferred - accepted.FromBuffer.Count), (accepted.Passed, accepted.StillDeferred));
        }
        else
        {
            b.Clock.Advance(TimeSpan.FromHours(1));
            var pulled = await b.PullFrom(a);
            Assert.Equal(goneBack ? ExchangeOutcome.Unreachable : ExchangeOutcome.Completed, pulled.Outcome);
            Assert.Empty(pulled.Delivered);
        }

        var state = (await b.Read(r => r.State(Cancel)))!;
        Assert.True(goneBack ? state.GoneBack : state.PrunedHistory, "Setup: B is to have stopped.");
        Assert.NotNull(await b.Read(r => r.Find<PageRow>(first.Id, Cancel)));
        Assert.NotNull(await b.Read(r => r.Find<PageRow>(purged.Id, Cancel)));
        Assert.Contains(await b.Read(r => r.Buffer(Cancel)), e => e.Reason == BufferReason.ClockSkew);
    }

    // T-6 (decision 142): "A failure that is not of the store is a fault of the build and is not turned into that answer, and
    // a cancellation or a stop is let out as it is; what is committed stands in each case." The shared contract makes no
    // such failure. The next exchange judges what the override accepted, without another.
    // Catches: every failure after the override's first transaction answered with "accepted", so that a fault of the build
    // shows nowhere, or a stop goes on.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failure_after_the_overrides_acceptance_that_is_not_of_the_store_comes_out_as_it_is_and_what_is_committed_stands(bool aStop)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        a.Clock.Advance(TimeSpan.FromHours(1));
        (await a.Site.CreateLabel(admin, "ahead", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        Assert.NotEmpty(await b.Read(r => r.Buffer(Cancel)));
        Exception thrown = aStop ? new OperationCanceledException("The site stops.") : new InvalidOperationException("A fault of the build.");
        b.Transactions.At(2, () => throw thrown);

        var came = await Record.ExceptionAsync(() => b.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel));

        Assert.Same(thrown, came);
        Assert.NotEmpty(await b.Read(r => r.Buffer(Cancel)));
        Assert.Contains((await b.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.SkewAccepted);

        await b.PullFrom(a);

        Assert.Empty(await b.Read(r => r.Buffer(Cancel)));
    }
}
