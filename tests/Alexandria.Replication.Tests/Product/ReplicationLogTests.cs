using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Logging;
using Alexandria.Core.Storage;
using Alexandria.Replication.Seeds;
using Alexandria.Replication.Sites;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Replication.Tests.Product;

// The lines the replication writes to the product's log, where its answer alone would leave something unsaid.
public sealed class ReplicationLogTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // T-6: the store fails the judging of what the override accepted, and then, or not, the count of what is left.
    // Catches: a failure that shows in the answer only as a number, with nothing anywhere to say what caused it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_override_that_the_store_fails_after_its_acceptance_says_so_in_the_log(bool theCountToo)
    {
        var log = new RecordingLog();
        var reads = new FailingReads();
        var (a, b, administrator) = await DirectSite.CreatePair(observer: reads, log: log);
        await using var first = a;
        await using var second = b;
        a.Clock.Advance(TimeSpan.FromSeconds(61));
        (await a.Site.CreateLabel(administrator, "ahead", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var deferred = (await b.Read(r => r.Buffer(Cancel))).Count;
        Assert.NotEqual(0, deferred);
        Assert.Empty(log.Lines);

        // The first transaction accepts and the second judges. The count is a read with no transaction, and the next.
        b.Transactions.At(2, () =>
        {
            reads.Fail = theCountToo;
            throw new StoreFails();
        });

        var accepted = (await b.Site.AcceptSkew(administrator, DirectSite.SiteA, Cancel)).AssertCommitted();

        Assert.Equal((deferred, deferred), (accepted.Passed, accepted.StillDeferred));
        Assert.All(log.Lines, l => Assert.Equal(ReplicationEvents.OverrideInterrupted, l.Event));
        Assert.All(log.Lines, l => Assert.Equal(DirectSite.SiteA.ToString(), l.Values[0].ToString()));
        Assert.All(log.Lines, l => Assert.Contains(nameof(StoreFails), l.Values[2].ToString(), StringComparison.Ordinal));
        Assert.Equal(
            theCountToo ? [nameof(OverrideStage.Judging), nameof(OverrideStage.Counting)] : [nameof(OverrideStage.Judging)],
            log.Lines.Select(l => l.Values[1].ToString()));
    }

    // G-8: the load is committed when the adoption after it fails, and the answer that would name the chunk sets at fault
    // is never given.
    // Catches: the names kept for the answer alone, or written once the adoption has succeeded.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_seeds_chunk_sets_at_fault_are_named_in_the_log_though_the_adoption_after_the_load_fails(bool atFault)
    {
        var log = new RecordingLog();
        var (a, b, administrator) = await DirectSite.CreatePair(log: log);
        await using var first = a;
        await using var second = b;
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();
        var faulty = await Published("Faulty", "one");
        await Published("Sound", "two");
        var seed = SeedDocument.FromBytes((await a.Site.ExportSeed(Cancel)).Seed!);
        Assert.Equal(2, seed.Rows.Chunks.Count);
        var chunks = seed.Rows.Chunks.Select(c => atFault && c.GenerationId == faulty.Id ? c with { Text = "another" } : c);
        await using var seeded = await b.NewInstance();

        // The first transaction loads, and the second is the adoption's.
        seeded.Transactions.At(2, () => throw new StoreFails());

        await Assert.ThrowsAnyAsync<Exception>(() => seeded.Site.LoadSeed(
            (seed with { Rows = seed.Rows with { Chunks = [.. chunks] } }).ToBytes(), new DirectLink(a.Site, DirectSite.SiteB), Cancel));

        Assert.Equal(2, (await seeded.Read(r => r.All<DerivationGenerationRow>(Cancel))).Count);
        Assert.Equal(
            atFault ? [(ReplicationEvents.SeedChunksAtFault, faulty.Id.ToString())] : [],
            log.Lines.Select(l => (l.Event, Assert.Single(l.Values).ToString())));

        async Task<EntityRef> Published(string title, string text)
        {
            var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, title, "Text", null, null, Cancel)).AssertCommitted();
            return (await a.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, [text], Cancel)).AssertCommitted().Generation;
        }
    }

    private sealed class RecordingLog : IProductLog
    {
        public List<(ProductEvent Event, LogValue[] Values)> Lines { get; } = [];

        public void Write(ProductEvent what, params LogValue[] values)
        {
            what.Render(values);
            Lines.Add((what, values));
        }
    }

    private sealed class StoreFails() : DbException("The store fails here.");

    /// <summary>A store whose queries fail from when the test says so.</summary>
    private sealed class FailingReads : DbCommandInterceptor
    {
        public bool Fail { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
            Fail ? throw new StoreFails() : ValueTask.FromResult(result);
    }
}
