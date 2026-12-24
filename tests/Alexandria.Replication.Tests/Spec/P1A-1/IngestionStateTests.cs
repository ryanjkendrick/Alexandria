using Alexandria.Core;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// A purge takes "the site-local rows kept about any of these (generation stores, ingestion state)" with it (X-5).
// P1A-1 makes the table and P1A-9 writes its rows, so the subject is P1A-9's and pending until it does.
//
// The product alone: the table is site-local, and the contract shows nothing of it.
public sealed class IngestionStateTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [SubjectTheory(Subjects.IngestionState, "X-5", "X-6", "107", ProductOnly = true)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_purge_of_a_revision_and_of_a_page_leaves_no_ingestion_state_of_theirs(bool madeHere)
    {
        await using var w = await SliceWorld.Create();
        var second = (await ProductSlice.AddPageRevision(w.Site, w.Administrator, w.Page.Id, w.Revision, "second", null, Cancel)).AssertCommitted();
        var (other, otherRevision) = (await w.Site.CreatePage(w.Administrator, w.Project, "Other", "Text", null, null, Cancel)).AssertCommitted();
        await w.Peer.PullFrom(w.Direct);
        var site = madeHere ? w.Direct : w.Peer;
        foreach (var source in new[] { new EntityRef(EntityKind.PageRevision, w.Revision), second, otherRevision })
        {
            await ProductSlice.PutIngestionState(site.Store, source, "Published", Cancel);
        }

        Assert.Equal(3, await Rows(site));

        (await w.Site.Expunge(w.Administrator, [new EntityRef(EntityKind.PageRevision, w.Revision)], "asked for", Cancel)).AssertCommitted();
        await w.Peer.PullFrom(w.Direct);
        Assert.Equal(2, await Rows(site));

        // The page with the revision it still has; the other page's is not touched.
        (await w.Site.Expunge(w.Administrator, [w.Page], "asked for", Cancel)).AssertCommitted();
        await w.Peer.PullFrom(w.Direct);
        Assert.Equal(1, await Rows(site));

        (await w.Site.Expunge(w.Administrator, [other], "asked for", Cancel)).AssertCommitted();
        await w.Peer.PullFrom(w.Direct);
        Assert.Equal(0, await Rows(site));
    }

    private static async Task<int> Rows(DirectSite site) => int.Parse(
        Assert.Single(await RawDatabase.Query(site.ConnectionString, TestDatabases.OnPostgreSql, "SELECT count(*) FROM \"IngestionState\"")),
        System.Globalization.CultureInfo.InvariantCulture);
}
