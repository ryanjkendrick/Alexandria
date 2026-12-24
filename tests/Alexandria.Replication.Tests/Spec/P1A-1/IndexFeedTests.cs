using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// The index feed (decision 110): the table, the counter's field and the one method that appends an event
// under the counter. Which event a write emits, and the consumer with its cursor, are P1A-10's.
public sealed class IndexFeedTests
{
    // The kinds of the slice with the kind of their target; those about vectors and spaces come in phase 2.
    private static readonly (string Kind, EntityKind Target)[] Kinds =
    [
        ("GenerationPublished", EntityKind.DerivationGeneration),
        ("CurrentChanged", EntityKind.Page),
        ("CurrentChanged", EntityKind.Document),
        ("SourceMoved", EntityKind.Page),
        ("SourceDeleted", EntityKind.Document),
        ("SourceUndeleted", EntityKind.Attachment),
        ("SourcePurged", EntityKind.PageRevision),
        ("SourcePurged", EntityKind.DocumentVersion),
        ("ProjectDeleted", EntityKind.Project),
        ("ProjectUndeleted", EntityKind.Project),
        ("VisibilityChanged", EntityKind.Project),
    ];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [SubjectFact(Subjects.IndexFeed, "110", ProductOnly = true)]
    public async Task Events_are_appended_in_order_from_one_with_their_kind_and_target()
    {
        await using var site = await Initialised();
        var events = Kinds.Select((k, i) => new IndexEvent(k.Kind, new EntityRef(k.Target, Id(i + 1)))).ToList();

        await ProductSlice.AppendIndexEvents(site.Site, events.Take(4).ToList(), commit: true, Cancel);
        await ProductSlice.AppendIndexEvents(site.Site, events.Skip(4).ToList(), commit: true, Cancel);

        var stored = await Query(site, "SELECT \"Sequence\", \"Target\", \"Kind\" FROM \"IndexChange\" ORDER BY \"Sequence\"");

        // The target is one reference, kind and identifier together, as in every other column of the kind.
        Assert.Equal(events.Select((e, i) => $"{i + 1}|{CoreJson.FormatEntity(e.Target)}"), stored.Select(s => s[..s.LastIndexOf('|')]));
        var kinds = stored.Select(s => s[(s.LastIndexOf('|') + 1)..]).Zip(events, (s, e) => (Stored: s, e.Kind)).Distinct().ToList();
        Assert.Equal(events.Select(e => e.Kind).Distinct().Count(), kinds.Select(k => k.Stored).Distinct().Count());
        Assert.Equal(kinds.Count, kinds.Select(k => k.Kind).Distinct().Count());
        Assert.Equal([$"{events.Count + 1}"], await NextIndexSequence(site));
    }

    [SubjectFact(Subjects.IndexFeed, "T-1", "110", ProductOnly = true)]
    public async Task A_transaction_that_rolls_back_leaves_no_event_and_no_gap()
    {
        await using var site = await Initialised();
        Assert.Equal(["1"], await NextIndexSequence(site));
        var one = new IndexEvent("CurrentChanged", new EntityRef(EntityKind.Page, Id(1)));

        await ProductSlice.AppendIndexEvents(site.Site, [one, one], commit: false, Cancel);
        Assert.Empty(await Query(site, "SELECT \"Sequence\" FROM \"IndexChange\""));
        Assert.Equal(["1"], await NextIndexSequence(site));

        await ProductSlice.AppendIndexEvents(site.Site, [one], commit: true, Cancel);
        Assert.Equal(["1"], await Query(site, "SELECT \"Sequence\" FROM \"IndexChange\""));
    }

    // The sequence is taken under the lock the change sequence is taken under, so that commit order is
    // sequence order. A race: the proof is to take the sequence before the lock (read the counter's field in
    // Prepare), after which two appends take one number, and one of them fails or a number is missing. The proof
    // is for a run on PostgreSQL: on SQLite Prepare is already inside the immediate transaction, and the test
    // passes with the change in. There the lock is held to by WriterQueueTests.
    [SubjectFact(Subjects.IndexFeed, "T-1", "110", ProductOnly = true)]
    public async Task Appends_made_at_once_take_one_unbroken_run_of_sequences_each()
    {
        const int Writers = 8;
        const int Each = 5;
        await using var site = await Initialised();
        await Task.WhenAll(Enumerable.Range(1, Writers).Select(w => Task.Run(() => ProductSlice.AppendIndexEvents(
            site.Site,
            Enumerable.Repeat(new IndexEvent("CurrentChanged", new EntityRef(EntityKind.Page, Id(w))), Each).ToList(),
            commit: true,
            Cancel))));

        var stored = await Query(site, "SELECT \"Sequence\", \"Target\" FROM \"IndexChange\" ORDER BY \"Sequence\"");
        Assert.Equal(Enumerable.Range(1, Writers * Each).Select(i => $"{i}"), stored.Select(s => s.Split('|')[0]));
        Assert.All(stored.Select(s => s.Split('|')[1]).Chunk(Each), run => Assert.Single(run.Distinct()));
    }

    // Decision 116: a site-local write takes no sequence and no HLC.
    [SubjectFact(Subjects.IndexFeed, "T-2", "110", "116", ProductOnly = true)]
    public async Task An_append_takes_no_change_sequence_and_no_HLC_and_logs_no_change()
    {
        await using var site = await Initialised();
        var before = (await site.Read(r => r.Counter(Cancel)))!;
        var changes = (await site.Read(r => r.Changes(Cancel))).Count;

        await ProductSlice.AppendIndexEvents(site.Site, [new IndexEvent("CurrentChanged", new EntityRef(EntityKind.Page, Id(1)))], commit: true, Cancel);

        var after = (await site.Read(r => r.Counter(Cancel)))!;
        Assert.Equal((before.NextSequence, before.LastHlc), (after.NextSequence, after.LastHlc));
        Assert.Equal(changes, (await site.Read(r => r.Changes(Cancel))).Count);
    }

    // Every write transaction of a site stores the counter, a site-local one included, at the process's reading.
    // That of two processes is in RunningTimeTests.
    [SubjectFact(Subjects.IndexFeed, "K-2", "110", "116", ProductOnly = true)]
    public async Task An_append_stores_the_running_time_as_every_write_of_the_site_does()
    {
        await using var site = await Initialised();
        var before = (await site.Read(r => r.Counter(Cancel)))!.RunTime.Elapsed;
        site.Clock.Advance(TimeSpan.FromMinutes(1));

        await ProductSlice.AppendIndexEvents(site.Site, [new IndexEvent("CurrentChanged", new EntityRef(EntityKind.Page, Id(1)))], commit: true, Cancel);

        Assert.Equal(before + TimeSpan.FromMinutes(1), (await site.Read(r => r.Counter(Cancel)))!.RunTime.Elapsed);
    }

    [SubjectFact(Subjects.IndexFeed, "I-9", "R-7", "110", ProductOnly = true)]
    public async Task A_seed_carries_no_event_and_the_seeded_site_starts_its_own_feed_at_one()
    {
        await using var w = await SliceWorld.Create();
        await ProductSlice.AppendIndexEvents(w.Site, [new IndexEvent("CurrentChanged", w.Page)], commit: true, Cancel);
        await using var seeded = await w.Peer.NewInstance();
        await w.Peer.PullFrom(w.Direct);

        await seeded.Site.LoadSeed((await w.Site.ExportSeed(Cancel)).Seed!, new DirectLink(w.Site, DirectSite.SiteB), Cancel);

        Assert.Empty(await Query(seeded, "SELECT \"Sequence\" FROM \"IndexChange\""));
        Assert.Equal(["1"], await NextIndexSequence(seeded));
    }

    private static async Task<DirectSite> Initialised()
    {
        var site = await DirectSite.Create();
        await site.Site.Initialise(Cancel);
        return site;
    }

    private static Task<IReadOnlyList<string>> NextIndexSequence(DirectSite site) => Query(site, "SELECT \"NextIndexSequence\" FROM \"SiteCounter\"");

    private static Task<IReadOnlyList<string>> Query(DirectSite site, string sql) => RawDatabase.Query(site.ConnectionString, TestDatabases.OnPostgreSql, sql);

    private static EntityId Id(int n) => new(new Guid(n, 0, 0x7000, [0x80, 0, 0, 0, 0, 0, 0, 0xea]));
}
