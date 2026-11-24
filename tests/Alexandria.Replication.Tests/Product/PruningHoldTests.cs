using System.Security.Cryptography;
using System.Text;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// K-1 and D-4 (the review's finding F2): an embedding set waiting under step 9 of D-4 holds no
// watermark and raises no alert of D-10, but its change row is kept, and pruning, which takes each
// stream from its start, keeps every row above it too. The hold is reported, with the set and its
// source, once the row is acknowledged by every peer and past the minimum age on both clocks, until
// the set leaves the buffer. The report has no kind in the contract, so the site is driven directly.
public sealed class PruningHoldTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // K-1 (pins the report of a hold by a waiting set, one tick short of the minimum age and one tick
    // past it, and that it stops when the set leaves the buffer): the history of C-106, so that B's
    // set of g waits at A, which holds neither g's chunks nor a way to get them; B writes on above it.
    // Pruning at A keeps the set's row and B's rows above it. Once a newer generation of the source
    // is published at A, the set is judged again from its kept row and discarded, the report stops,
    // and pruning takes the set's row.
    [Fact]
    public async Task A_row_kept_for_a_waiting_set_is_reported_with_the_set_and_its_source_from_the_minimum_age_until_the_set_leaves()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var jobs = a.Jobs!.Value;
        var (set, source, root, configuration) = await SetWaitingAtA(a, b, admin, jobs);
        var above = (await b.Site.CreateProject(admin, "later", "Later", Cancel)).Changes[^1];
        await a.PullFrom(b);
        AssertSetup((await a.Read(r => r.Buffer(default))).Any(e => e.ChangeId == set.Id && e.Reason == BufferReason.AwaitingGeneration), "B's set of g to wait at A under step 9");
        AssertSetup(await a.Read(r => r.ChangeById(above.Id, default)) is not null, "A to hold B's write above the set");

        // The set's row at A was stored at A after it was created at B, on clocks that move together:
        // the minimum age is reached on both at once, measured from that storing.
        var stored = (await a.Read(r => r.ChangeById(set.Id, default)))!;
        var minimumAge = a.Site.Environment.MinimumAge;
        a.Clock.Advance(minimumAge - (a.Clock.GetUtcNow() - stored.StoredAt) - Tick);
        Assert.DoesNotContain((await a.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.PruningHeldByWaitingSet);

        a.Clock.Advance(Tick + Tick);
        var held = Assert.Single((await a.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.PruningHeldByWaitingSet);
        Assert.Equal(set.Id, Assert.Single(held.Changes).Id);
        Assert.Equal(new HashSet<EntityRef> { new(EntityKind.EmbeddingSet, set.EntityId), source }, held.Subjects.ToHashSet());
        Assert.Equal(DirectSite.SiteB, held.Origin);

        b.Clock.Advance(PastTheAge);
        a.Clock.Advance(PastTheAge);
        await b.PullFrom(a);
        await a.PullFrom(b);
        var pruned = (await a.Site.PruneChangeLog(Cancel)).Pruned;
        Assert.DoesNotContain(pruned, c => c.Id == set.Id || c.Id == above.Id);
        Assert.NotNull(await a.Read(r => r.ChangeById(above.Id, default)));

        (await a.Site.PublishGeneration(jobs, source, root, 2, 1, configuration, ["Z"], Cancel)).AssertCommitted();
        AssertSetup(!(await a.Read(r => r.Buffer(default))).Any(e => e.ChangeId == set.Id), "the set, judged again from its kept row, to leave the buffer");
        Assert.DoesNotContain((await a.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.PruningHeldByWaitingSet);
        await b.PullFrom(a);
        await a.PullFrom(b);
        Assert.Contains((await a.Site.PruneChangeLog(Cancel)).Pruned, c => c.Id == set.Id);
    }

    /// <summary>
    /// The history of C-106, driven directly: a space both sites serve, a configuration, and a page
    /// at A; g = "X" of its first revision r1, published at A; B embeds g (the set). Then, apart, r2
    /// at A and r3 at B supersede r1, B's reconciler drops r1's vectors, and past the minimum age both
    /// collect g's chunks; each expunges its own new revision, so that r1 is current again at both,
    /// and neither holds g's chunks. A then takes B's changes, the set among them.
    /// </summary>
    private static async Task<(ChangeEnvelope Set, EntityRef Source, EntityRef Root, EntityId Configuration)> SetWaitingAtA(DirectSite a, DirectSite b, EntityRef admin, EntityRef jobs)
    {
        var space = (await a.Site.CreateEmbeddingSpace(admin, new EmbeddingSpaceRequest(ModelBackend.Builtin, "model-file-hash", "mean-pooling", 4), Probes, Cancel)).AssertCommitted();
        var profile = (await a.Site.CreateModelProfile(admin, new ProfileRequest("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "model-file-hash", space.Id, true), Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(admin, new ChunkingSettingsRequest("words", 200, 400, 20), Cancel)).AssertCommitted();
        (await a.Site.SetGlobalSetting(admin, "ActiveChunkingConfigurationId", configuration.Id.ToString(), Cancel)).AssertCommitted();
        var project = (await a.Site.CreateProject(admin, "docs", "Documents", Cancel)).AssertCommitted();
        var (page, first) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        await Settle(a, b);
        (await a.Site.SetEmbeddingRole(admin, space.Id, profile.Id, EmbeddingSpaceRole.Active, Cancel)).AssertCommitted();
        (await b.Site.SetEmbeddingRole(admin, space.Id, profile.Id, EmbeddingSpaceRole.Active, Cancel)).AssertCommitted();
        await Settle(a, b);
        var g = (await a.Site.PublishGeneration(jobs, first, page, 1, 1, configuration.Id, ["X"], Cancel)).AssertCommitted();
        await Settle(a, b);
        var embedded = await b.Site.PublishEmbeddings(jobs, first, page, g.Generation.Id, space.Id, null, Vector, Cancel);
        embedded.AssertCommitted();
        var set = embedded.Changes[^1];

        var r2 = (await a.Site.AddRevision(admin, page, first.Id, ValueSet<EntityId>.Empty, "at A", null, Cancel)).AssertCommitted();
        var r3 = (await b.Site.AddRevision(admin, page, first.Id, ValueSet<EntityId>.Empty, "at B", null, Cancel)).AssertCommitted();
        await b.Site.ReconcileEmbeddings(Cancel);
        a.Clock.Advance(PastTheAge);
        b.Clock.Advance(PastTheAge);
        await a.Site.CollectChunks(Cancel);
        await b.Site.CollectChunks(Cancel);
        (await a.Site.Expunge(admin, [r2], "removed at A", Cancel)).AssertCommitted();
        (await b.Site.Expunge(admin, [r3], "removed at B", Cancel)).AssertCommitted();
        return (set, first, page, configuration.Id);
    }

    private static ContentHash Probes { get; } = ContentHash.FromBytes(SHA256.HashData(Encoding.UTF8.GetBytes("probes|direct|model-file-hash")));

    private static byte[] Vector(ChunkRow chunk) => SHA256.HashData(Encoding.UTF8.GetBytes($"vector|{chunk.Id}|{chunk.Text}"));

    /// <summary>Exchanges until each side has received and acknowledged what the other holds.</summary>
    private static async Task Settle(DirectSite a, DirectSite b)
    {
        for (var round = 0; round < 3; round++)
        {
            await a.PullFrom(b);
            await b.PullFrom(a);
        }
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
