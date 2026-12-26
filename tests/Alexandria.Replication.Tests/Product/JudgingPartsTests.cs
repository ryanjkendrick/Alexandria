using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Simulation.Hosting;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Sites;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace Alexandria.Replication.Tests.Product;

// Decision 139 (X-4, I-10): "Each later part asks again that the instance has adopted and has not gone back." The
// simulation cannot have an instance found gone back between two parts of one judging: nothing of the harness runs there
// but a stop, a failure or a clock.
public sealed class JudgingPartsTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // A, an hour ahead, created a page, expunged another and created a third; B holds all of it deferred for skew. B is found
    // gone back once the first of the parts is committed, which put nothing behind the purge.
    // Catches: a later part that judges on at an instance that has stopped for good, a purge among what it applies; an
    // exchange that goes on to batches there; an override that says that nothing is deferred, or is refused.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_later_part_applies_nothing_at_an_instance_that_was_found_gone_back(bool byTheOverride)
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
        b.Transactions.At(byTheOverride ? 3 : 2, () => HasGoneBack(b.ConnectionString));
        if (byTheOverride)
        {
            var accepted = (await b.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).AssertCommitted();
            Assert.Equal((deferred, deferred - accepted.FromBuffer.Count), (accepted.Passed, accepted.StillDeferred));
        }
        else
        {
            b.Clock.Advance(TimeSpan.FromHours(1));
            var pulled = await b.PullFrom(a);
            Assert.Equal(ExchangeOutcome.Unreachable, pulled.Outcome);
            Assert.Empty(pulled.Delivered);
        }

        Assert.True((await b.Read(r => r.State(Cancel)))!.GoneBack, "Setup: B is to have been found gone back.");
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

    // As another transaction of the instance would record it, on a connection of its own.
    private static void HasGoneBack(string connectionString)
    {
        using System.Data.Common.DbConnection connection = TestDatabases.OnPostgreSql
            ? new NpgsqlConnection(connectionString)
            : new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE \"SiteState\" SET \"GoneBack\" = TRUE";
        Assert.Equal(1, command.ExecuteNonQuery());
    }
}
