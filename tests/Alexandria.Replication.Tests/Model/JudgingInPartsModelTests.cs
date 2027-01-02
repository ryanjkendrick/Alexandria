using System.Reflection;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using ChunkContent = Alexandria.Core.Storage.ChunkContent;

namespace Alexandria.Replication.Tests.Model;

// The judging of the buffer (decisions 138 and 139: D-5, X-4, T-4, T-6): each change has one turn, and a purge the judging releases bounds it as one bounds a batch. The
// contract has no word yet for a stop between two parts of a judging. These tests run on the model alone, on a host whose transactions they can count, stop and give another
// wall clock.
public sealed class JudgingInPartsModelTests
{
    private const string Reason = "asked to";

    // ---- X-4, D-5: what is released before a purge is committed first, with what waited for it -------------------------------------------------

    // C-176. "The revision is judged after the creation and before the purge: it is recorded as applied, and the purge then removes it and records the removal ... The same where
    // the revision's site is the higher, so that its own turn would come after the purge's." Three changes of one page wait at A's second instance: a revision A's first instance
    // added, for the page; the page's creation, as unknown; and the page's purge, for skew or for its removal version. One handshake releases them all.
    [RuleTheory("X-4", "D-5", "X-5", "K-3")]
    [InlineData("A", true)]
    [InlineData("A", false)]
    [InlineData("B", true)]
    [InlineData("B", false)]
    public async Task X4_a_revision_that_waits_for_a_page_released_before_its_purge_is_applied_and_then_removed(string lowerSite, bool purgeWaitsForSkew)
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts, lowerSite);
        var h = await PageRevisionAndPurge(w, purgeWaitsForSkew);
        var watch = hosts.Of(h.At);
        watch.Transactions = 0;

        var released = await w.Handshake(h.At, w.B);

        Assert.Equal(2, watch.Transactions); // what came before the purge, in the transaction of the handshake, and the purge alone.
        foreach (var change in new[] { h.Creation, h.First, h.Second, h.Purge })
        {
            Assert.Equal(DispositionKind.Applied, (await w.Disposition(h.At, change))?.Kind);
            Assert.Equal(DispositionKind.Applied, released.FromBufferOf(change)?.Disposition?.Kind);
        }

        var removals = await w.Removals(h.At);
        foreach (var row in new[] { h.Page, h.FirstRow, h.SecondRow })
        {
            Assert.Single(removals, r => r.Row == row && r.Cause == RemovalKind.Purge && r.PurgedEntity == h.Page);
        }

        Assert.Empty((await w.Replication(h.At)).Buffer);
    }

    // X-4: "An embedding set that waits for a generation counts as released where its turn comes, though it may go on waiting, or though the build can no longer read it and it waits as
    // unknown from then on (D-9)": it has a part of its own between two released purges. One that was judged as unknown at an earlier exchange goes on waiting, and has none
    // until a build reads it again.
    [RuleTheory("X-4", "D-5", "D-9")]
    [InlineData("read", 4)]
    [InlineData("no longer read", 4)]
    [InlineData("unknown already", 3)]
    [InlineData("read again", 4)]
    public async Task X4_a_set_between_two_purges_has_a_part_of_its_own_unless_it_was_unknown_before_its_turn(string set, int transactions)
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts, "A");
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (project, first, _) = await w.CreateProjectWithPageAssertCommitted(w.A, "other");
        var second = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Second", "text"))).Value.Page;
        await w.Settle();
        var publication = new ChangeType(EntityKind.DerivationGeneration, OperationKind.PublishGeneration);
        await w.SetBuild(w.B, SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([publication, new ChangeType(EntityKind.Page, OperationKind.Purge)]) });
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(first), Reason));
        var published = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"));
        var waiting = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, published.Value.Generation, d.Space)).Changes[0];
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(second), Reason));
        await w.Pull(w.B, w.A);
        var sets = new ChangeType(EntityKind.EmbeddingSet, OperationKind.PublishEmbeddings);
        if (set is "unknown already" or "read again")
        {
            await w.SetBuild(w.B, SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([publication, sets, new ChangeType(EntityKind.Page, OperationKind.Purge)]) });
            await w.Handshake(w.B, w.A);
        }

        await w.SetBuild(w.B, SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>(set is "read" or "read again" ? [publication] : [publication, sets]) });
        (await w.Replication(w.B)).AssertBufferHolds(waiting, set is "unknown already" or "read again" ? BufferReason.UnknownOperation : BufferReason.AwaitingGeneration);
        var watch = hosts.Of(w.B);
        watch.Transactions = 0;

        await w.Handshake(w.B, w.A);

        Assert.Equal(transactions, watch.Transactions); // the handshake, the first purge, the set where its turn counts, and the second purge.
        (await w.Replication(w.B)).AssertBufferHolds(waiting, set is "read" or "read again" ? BufferReason.AwaitingGeneration : BufferReason.UnknownOperation);
        Assert.DoesNotContain((await w.Registers(w.B)).Pages.Keys, p => p == first.Id || p == second.Id);
    }

    // D-4: a set is judged again where the site comes to hold chunks "that it did not hold, fetched from the peer or derived by the site". B#2 asks A for the chunks of a generation, derives
    // them itself before the answer is there, and retires the space of a set that waits for another generation of the source. The answer gives it nothing it lacked, and judges no set.
    [RuleTheory("D-4", "D-5", "G-8")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task D4_chunks_fetched_that_the_site_has_derived_meanwhile_judge_no_set(bool derivedMeanwhile)
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts);
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var chunks = Forging.ChunksOf("text");
        var generation = (await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, chunks)).Value.Generation;
        var set = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, generation, d.Space)).Changes[0];
        var seed = await w.Act(new ForgeSeed(await w.ExportSeed(w.A), generation, chunks.With(ChunkFault.AnotherText)));
        var b2 = (await w.SeedFrom(seed, w.B)).Instance;
        await w.ActAssertCommitted(new SetEmbeddingRole(b2, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        var higher = (await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, chunks, extractor: 9)).Value.Generation;
        var other = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, higher, d.Space)).Changes[0];
        await w.DeliverForged(b2, set, new Forgery.OtherCoordinates()); // it waits for the chunks, which makes the site ask for them.
        var waiting = Assert.Single((await w.DeliverForged(b2, other, new Forgery.OtherCoordinates())).Delivered).AssertBuffered(BufferReason.AwaitingGeneration, "the set of the higher").Change;

        var obtained = await hosts.HostOf(b2).PullChunkSets(new Channel(hosts.HostOf(w.A), (await w.Replication(b2)).Site, w.A)
        {
            Meanwhile = async () =>
            {
                if (derivedMeanwhile)
                {
                    await Forging.PublishAssertCommitted(w, b2, d.Revision, d.Page, d.Configuration, chunks);
                }

                await w.ActAssertCommitted(new SetEmbeddingRole(b2, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Retired));
            },
        });

        Assert.Equal(derivedMeanwhile ? [] : [generation], obtained.Obtained); // G-8: what the site holds by then is not obtained.
        Assert.Equal(derivedMeanwhile ? null : ChangeDisposition.Discarded(3), await w.Disposition(b2, waiting));
    }

    // G-8: a site whose derivation gave another hash asks its peer for the chunk set "unless it still holds chunks under the recorded hash". B#2 has a row of its own site's without the
    // chunks, and derives another text; the publication of the source's origin then brings the chunks, before the site asks. It holds them, and asks for nothing.
    [RuleFact("G-8", "G-3")]
    public async Task G8_a_site_that_a_publication_has_given_the_chunks_it_lacked_asks_its_peer_for_none()
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts);
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var chunks = Forging.ChunksOf("text");
        var generation = (await Forging.PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, chunks)).Value.Generation;
        await w.Settle();
        var seed = await w.Act(new ForgeSeed(await w.ExportSeed(w.A), generation, chunks.With(ChunkFault.AnotherText)));
        var b2 = (await w.SeedFrom(seed, w.B)).Instance;
        var other = (await PublishAssertCommitted(w, b2, d.Revision, d.Page, d.Configuration, Chunks("another text"))).Value;
        AssertSetup(!other.ChunksStored, "the derivation at B#2 to give another hash, which it stores nothing of");
        var published = Assert.Single((await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, chunks)).Changes);

        var pulled = await w.Pull(b2, w.A);

        pulled.Got(published).AssertDisposition(ChangeDisposition.Applied, "the origin's publication, which stores the chunks it carries");
        Assert.Empty(pulled.ChunkSetsObtained);
        await AssertChunksOnlyUnderRecordedHash(w, b2);
        Assert.True((await w.Derived(b2)).Generations[generation.Id].ChunksPresent);
    }

    // C-176: "A second purge, of another page, that this build still does not know bounds nothing and goes on waiting." The page and its revision wait as above and nothing
    // purges the page; the purge of another page stands between them in the order. The judging has one transaction.
    [RuleTheory("X-4", "D-5", "D-9")]
    [InlineData("A", false)]
    [InlineData("B", false)]
    [InlineData("A", true)]
    [InlineData("B", true)]
    public async Task X4_a_purge_that_goes_on_waiting_bounds_nothing(string lowerSite, bool passesTheSkewCheckFirst)
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts, lowerSite);
        var h = await PageRevisionAndPurge(w, purgeWaitsForSkew: passesTheSkewCheckFirst, ofAnotherPage: true, ofANewVersion: true);
        await w.SetBuild(h.At, SiteBuild.Current);
        var watch = hosts.Of(h.At);
        watch.Transactions = 0;

        await w.Handshake(h.At, w.B);

        Assert.Equal(1, watch.Transactions);
        Assert.Equal(DispositionKind.Applied, (await w.Disposition(h.At, h.Second))?.Kind);
        var waits = await w.Replication(h.At);
        waits.AssertBufferHolds(h.Purge, BufferReason.UnknownOperation);
        Assert.Single(waits.Buffer);
    }

    // D-5: "One that waits for skew or as unknown keeps its turn", though what it depends on is released before a purge that comes first. Here A's second instance reads neither
    // the creation of a page nor a revision. Where A is the higher site its revision has its turn after the purge, and is a no-op; where it is the lower, the page is not there
    // at its turn, and it is judged with what waited, before the purge.
    [RuleTheory("D-5", "X-4", "D-9", "X-2")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task D5_a_revision_that_waits_as_unknown_keeps_its_turn_though_its_page_is_released_before_the_purge(string lowerSite)
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts, lowerSite);
        var h = await PageRevisionAndPurge(w, purgeWaitsForSkew: false, readsNoRevision: true);

        await w.Handshake(h.At, w.B);

        Assert.Equal(DispositionKind.Applied, (await w.Disposition(h.At, h.First))?.Kind);
        Assert.Equal(DispositionKind.Applied, (await w.Disposition(h.At, h.Purge))?.Kind);
        Assert.Equal(lowerSite == "A" ? DispositionKind.Applied : DispositionKind.NoOpPurged, (await w.Disposition(h.At, h.Second))?.Kind);
        Assert.Empty((await w.Replication(h.At)).Buffer);
    }

    // X-4: "then the purge alone". Where nothing is released before the purge, it does not share the transaction that records the handshake.
    [RuleFact("X-4", "T-4")]
    public async Task X4_a_purge_released_with_nothing_before_it_has_a_transaction_of_its_own()
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts);
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.A, Builds.Removal(EntityKind.Page, 2));
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        await w.PullThrough(w.B, w.A, purge);
        await w.SetBuild(w.B, Builds.Removal(EntityKind.Page, 2));
        var watch = hosts.Of(w.B);
        watch.StopsAt(2);

        await Assert.ThrowsAsync<StoppedHereException>(() => w.Handshake(w.B, w.A));

        (await w.Replication(w.B)).AssertBufferHolds(purge, BufferReason.UnknownOperation);
        watch.StopsNowhere();
        await w.Handshake(w.B, w.A);
        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.B, purge))?.Kind);
    }

    // C-177. "The page and its revision are there, the purge still waits, the applied watermark stands below it ... The next exchange applies the purge, and nothing released before
    // the stop is judged again."
    [RuleTheory("X-4", "D-5", "T-4")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task X4_a_site_that_stops_before_the_part_of_a_purge_keeps_the_part_before_it_and_applies_the_purge_at_the_next_exchange(string lowerSite)
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts, lowerSite);
        var h = await PageRevisionAndPurge(w, purgeWaitsForSkew: false);
        var watch = hosts.Of(h.At);
        watch.StopsAt(2);
        await Assert.ThrowsAsync<StoppedHereException>(() => w.Handshake(h.At, w.B));
        watch.StopsNowhere();

        var stopped = await w.Replication(h.At);
        stopped.AssertBufferHolds(h.Purge, BufferReason.UnknownOperation);
        Assert.Single(stopped.Buffer);
        Assert.True(stopped.Cursors[h.Purge.Coordinates.Stream].Applied < h.Purge.Coordinates.Sequence, "the applied watermark stands below the purge");
        var rows = await w.Registers(h.At);
        Assert.True(rows.Pages.ContainsKey(h.Page.Id) && rows.Revisions.ContainsKey(h.SecondRow.Id), "the page and the revision are there");

        var next = await w.Handshake(h.At, w.B);

        Assert.Equal([h.Purge], next.FromBuffer.Select(d => d.Change));
        Assert.Equal(DispositionKind.Applied, (await w.Disposition(h.At, h.Second))?.Kind);
        Assert.False((await w.Registers(h.At)).Pages.ContainsKey(h.Page.Id));
        Assert.Empty((await w.Replication(h.At)).Buffer);
    }

    // The same where everything waited for skew, the lower site's revision included: it passes the skew check at its turn, when the page is still in the buffer, and "is
    // judged at the end of the transaction that releases what it waits for": the transaction before the purge's, where the purge waits for skew as well or, received when the
    // clock had come near, for its removal version.
    [RuleTheory("X-4", "D-5", "T-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task X4_a_revision_of_the_lower_site_whose_page_waited_for_skew_is_applied_before_the_purge_and_then_removed(bool purgeWaitsForSkew)
    {
        for (var seed = 1UL; ; seed++)
        {
            var hosts = new WatchedHosts();
            await using var w = await World(hosts, "A", seed);
            if (await RunAppliedBeforeThePurge(hosts, w, purgeWaitsForSkew))
            {
                return;
            }
        }
    }

    /// <summary>Returns false, having shown nothing, where the second instance of B, which purges the page, has the lower identifier, so that the purge comes before the page.</summary>
    private static async Task<bool> RunAppliedBeforeThePurge(WatchedHosts hosts, SpecWorld w, bool purgeWaitsForSkew)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p", "Project"))).Value;
        await w.Settle();
        var a2 = await RestoredBeside(w, w.A);
        await w.Skew(a2, TimeSpan.FromHours(1));
        await w.Skew(w.B, TimeSpan.FromHours(1));
        var created = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page", "first"));
        await w.Pull(a2, w.B);
        var added = await w.ActAssertCommitted(new AddRevision(a2, w.Admin, created.Value.Page, created.Value.Revision, "second"));
        var revision = RefOf((await w.Log(a2)).Changes.Single(c => c.Envelope.Entity == added.Value).Envelope);
        await w.Pull(w.B, a2);
        var b2 = await RestoredBeside(w, w.B);
        await w.Skew(b2, TimeSpan.FromHours(1));
        if (!ComesFirst(created.Changes[0].Coordinates.Incarnation, (await w.CurrentStream(b2)).Incarnation))
        {
            return false;
        }

        await w.SetBuild(b2, Builds.Removal(EntityKind.Page, 2));
        var purge = (await w.ActAssertCommitted(new Expunge(b2, w.Admin, ExpungeTarget.Of(created.Value.Page), Reason))).Changes[0];
        AssertSetup(purge.Hlc > revision.Hlc && revision.Hlc > created.Changes[0].Hlc, "the page, the revision and the purge to be written in that order");
        await w.PullBatch(w.A, w.B, created.Changes[0].Coordinates.Stream, 100);
        await w.PullThrough(w.A, w.B, revision); // B's first instance holds it whole.
        var watch = hosts.Of(w.A);
        if (purgeWaitsForSkew)
        {
            await w.PullThrough(w.A, b2, purge);
        }
        else
        {
            // The clock comes near after the handshake of this pull and is behind again after it.
            watch.At(2, () => watch.WallClockShift = TimeSpan.FromHours(1));
            await w.PullThrough(w.A, b2, purge);
            watch.StopsNowhere();
            watch.WallClockShift = TimeSpan.Zero;
        }

        var waiting = await w.Replication(w.A);
        waiting.AssertBufferHolds(created.Changes[0], BufferReason.ClockSkew);
        waiting.AssertBufferHolds(revision, BufferReason.ClockSkew);
        waiting.AssertBufferHolds(purge, purgeWaitsForSkew ? BufferReason.ClockSkew : BufferReason.UnknownOperation);

        await w.Elapse(TimeSpan.FromHours(1));
        await w.SetBuild(w.A, Builds.Removal(EntityKind.Page, 2));
        watch.Transactions = 0;
        await w.Handshake(w.A, b2);

        Assert.Equal(2, watch.Transactions);
        foreach (var change in new[] { created.Changes[0], revision, purge })
        {
            Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.A, change))?.Kind);
        }

        Assert.Single(await w.Removals(w.A), r => r.Row == added.Value);
        Assert.Empty((await w.Replication(w.A)).Buffer);
        return true;
    }

    // C-178. A creation and two purges, deferred for skew, are released before a batch of their stream, and the batch brings a purge. Each purge has a transaction of its own,
    // "the batch's included, and nothing released before the batch shares it". However many of the parts are committed when the site stops, what stands is whole parts: the
    // changes before a purge, then that purge.
    [RuleFact("X-4", "D-5", "T-4")]
    public async Task X4_the_purges_released_before_a_batch_and_the_batchs_own_each_have_a_transaction_of_their_own()
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "Project"))).Value;
        var pages = new List<EntityRef>();
        for (var i = 0; i < 3; i++)
        {
            pages.Add((await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "text"))).Value.Page);
        }

        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var creation = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "q", "Released"))).Changes[0];
        var purges = new List<ChangeRef>();
        foreach (var page in pages.Take(2))
        {
            purges.Add((await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0]);
        }

        await w.Pull(w.B, w.A);
        AssertSetup((await w.Replication(w.B)).Buffer.Count(b => b.Reason == BufferReason.ClockSkew) >= 3, "the creation and both purges to wait for skew");
        purges.Add((await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(pages[2]), Reason))).Changes[0]);
        var watch = hosts.Of(w.B);

        // The handshake finds them still beyond the bound; the clock has come near when the batch is taken.
        async Task PullStoppedAt(int transaction)
        {
            watch.At(2, () => watch.WallClockShift = TimeSpan.FromHours(1));
            if (transaction != 0)
            {
                watch.StopsAt(transaction);
            }

            var pull = () => w.Pull(w.B, w.A);
            if (transaction == 0)
            {
                await pull();
            }
            else
            {
                await Assert.ThrowsAsync<StoppedHereException>(pull);
            }

            watch.StopsNowhere();
            watch.WallClockShift = TimeSpan.Zero;
        }

        async Task<string> Held()
        {
            var list = new List<string>();
            foreach (var change in purges.Prepend(creation))
            {
                list.Add((await w.Disposition(w.B, change))?.Kind.ToString() ?? "-");
            }

            return string.Join(' ', list);
        }

        await PullStoppedAt(2); // the first of the batch's transactions.
        Assert.Equal("- - - -", await Held());
        await PullStoppedAt(3);
        Assert.Equal("Applied - - -", await Held());
        (await w.Replication(w.B)).AssertBufferHolds(purges[0], BufferReason.ClockSkew);
        Assert.True((await w.Replication(w.B)).Cursors[creation.Coordinates.Stream].Received < purges[2].Coordinates.Sequence, "the batch is not received");

        // The clock has moved to the creation: what follows it passes, at the next handshake, in parts too.
        watch.StopsAt(3);
        await Assert.ThrowsAsync<StoppedHereException>(() => w.Pull(w.B, w.A));
        Assert.Equal("Applied Applied - -", await Held());
        watch.StopsAt(3);
        await Assert.ThrowsAsync<StoppedHereException>(() => w.Pull(w.B, w.A));
        Assert.Equal("Applied Applied Applied -", await Held());
        Assert.True((await w.Replication(w.B)).Cursors[creation.Coordinates.Stream].Received < purges[2].Coordinates.Sequence, "the batch is not received");
        watch.StopsNowhere();
        await w.Pull(w.B, w.A);
        Assert.Equal("Applied Applied Applied Applied", await Held());
    }

    // The same judging before a batch run to its end in one pull, with a change released that no purge follows: the batch's purge is the first of its changes, and what the
    // judging released is committed before it. The site stops after the batch's purge and before its commit: that transaction alone is lost.
    [RuleTheory("X-4", "T-4", "D-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task X4_what_the_judging_before_a_batch_releases_is_committed_before_a_purge_the_batch_brings(bool releasesAPurge)
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts);
        var one = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var two = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var last = releasesAPurge
            ? (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(one), Reason))).Changes[0]
            : (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "released"))).Changes[0];
        await w.PullThrough(w.B, w.A, last);
        var ahead = (await w.Replication(w.B)).Buffer.Select(b => b.Change).ToList();
        AssertSetup(ahead.Contains(last), "the change to wait for skew");
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(two), Reason))).Changes[0];
        var between = purge.Coordinates.Sequence.Value - last.Coordinates.Sequence.Value - 1; // the audit event of the first expunge.
        var watch = hosts.Of(w.B);
        watch.At(2, () => watch.WallClockShift = TimeSpan.FromHours(1));

        var pulled = await w.Pull(w.B, w.A, new PullSelection.Batch(purge.Coordinates.Stream, 100), p => p with { StopAfterApplying = (int)between + 1 });

        Assert.Equal(ExchangeResult.PullerStopped, pulled.Result);
        await w.Act(new StartInstance(w.B));
        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.B, last))?.Kind);
        Assert.Null(await w.Disposition(w.B, purge));
        Assert.True((await w.Registers(w.B)).Pages.ContainsKey(two.Id));
    }

    // I-7, X-4: "what the peer has pruned above the mark stops nothing", and the check is made in the first part of the judging, before a purge the handshake releases is applied.
    // (Decision 146 (6) changed the sentence of X-4 that stood here: the parts after one in which the handshake stops a restore do not run, StoppedMidExchangeModelTests.) B is restored beside its old instance, and has received the whole of A's
    // stream up to its mark, the last of it a purge that waits for its removal version. A then wrote more, which B's old instance acknowledged and A has pruned. A handshake shows
    // that gap, and it is above the mark, whether the purge is released by that handshake or goes on waiting.
    [RuleTheory("I-7", "X-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I7_history_pruned_above_what_was_received_up_to_the_mark_stops_no_restore_while_a_purge_waits(bool released)
    {
        await using var w = await World(new WatchedHosts());
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.A, Builds.Removal(EntityKind.Page, 2));
        var expunged = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false })).Instance;
        var waiting = await w.Replication(b2);
        waiting.AssertBufferHolds(expunged.Changes[0], BufferReason.UnknownOperation);
        await w.SetBuild(w.B, Builds.Removal(EntityKind.Page, 2));
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "above"));
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        var pruned = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        var stream = expunged.Changes[0].Coordinates.Stream;
        AssertSetup(pruned.Any(c => c.Coordinates.Stream == stream && c.Coordinates.Sequence.Value > waiting.Cursors[stream].Received.Value), "A to prune what it wrote above the mark");
        if (released)
        {
            await w.SetBuild(b2, Builds.Removal(EntityKind.Page, 2));
        }

        await w.Handshake(b2, w.A);

        Assert.NotEqual(RestoreStep.PrunedHistory, (await w.Replication(b2)).RestoreStep);
        Assert.Equal(released ? DispositionKind.Applied : null, (await w.Disposition(b2, expunged.Changes[0]))?.Kind);

        // The completion asks two questions. What the replay needs is judged by what was received, and nothing pruned is needed; whether the mark is reached, by what was applied.
        Assert.Equal(released ? RestoreStep.Open : RestoreStep.Replaying, (await w.Act(new CompleteRestore(b2))).Step);
        (await w.Report(b2)).AssertAlertActive(AlertKind.PrunedHistory);
        if (!released)
        {
            await w.SetBuild(b2, Builds.Removal(EntityKind.Page, 2));
            await w.Handshake(b2, w.A);
            Assert.Equal(DispositionKind.Applied, (await w.Disposition(b2, expunged.Changes[0]))?.Kind);
            Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b2))).Step);
        }
    }

    // The purge that ends the judging before a batch is committed alone as well: the site stops in the first of the batch's own changes, which is lost, and the purge stands.
    [RuleFact("X-4", "T-4")]
    public async Task X4_the_purge_that_ends_the_judging_before_a_batch_does_not_share_the_batchs_transaction()
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts);
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var expunged = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        var purge = expunged.Changes[0];
        await w.PullThrough(w.B, w.A, purge);
        (await w.Replication(w.B)).AssertBufferHolds(purge, BufferReason.ClockSkew);
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "follows"));
        var watch = hosts.Of(w.B);
        watch.At(2, () => watch.WallClockShift = TimeSpan.FromHours(1));

        var pulled = await w.Pull(w.B, w.A, new PullSelection.Batch(purge.Coordinates.Stream, 100), p => p with { StopAfterApplying = 1 });

        Assert.Equal(ExchangeResult.PullerStopped, pulled.Result);
        await w.Act(new StartInstance(w.B));
        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.B, purge))?.Kind);
        Assert.Equal(purge.Coordinates.Sequence, (await w.Replication(w.B)).Cursors[purge.Coordinates.Stream].Received);
    }

    // ---- D-5: one turn for each change --------------------------------------------------------------------------------------------------------

    // "One whose dependency was released before its turn is judged at its turn", also where that dependency was released from skew. A is the lower site: its page waits for
    // skew at a third instance, B's first title of the page for the page, and B's second title for skew. At one handshake the page has its turn, then the first title and then
    // the second: both are applied, where the first judged at the end would be superseded.
    [RuleFact("D-5", "T-4")]
    public async Task D5_a_change_whose_dependency_was_released_from_skew_before_its_turn_is_judged_at_its_turn()
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts, "A");
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "Project"))).Value;
        await w.Settle();
        var b2 = await RestoredBeside(w, w.B);
        await w.Skew(w.A, TimeSpan.FromHours(1));
        await w.Skew(b2, TimeSpan.FromHours(1));
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "text"));
        await w.Pull(b2, w.A);
        var one = (await w.ActAssertCommitted(new UpdatePage(b2, w.Admin, page.Value.Page) { Title = "one" })).Last();
        await w.Skew(b2, TimeSpan.FromHours(3));
        var two = (await w.ActAssertCommitted(new UpdatePage(b2, w.Admin, page.Value.Page) { Title = "two" })).Last();
        await w.Pull(w.A, b2);
        await w.PullThrough(w.B, w.A, page.Changes[^1]);
        var watch = hosts.Of(w.B);
        watch.At(2, () => watch.WallClockShift = TimeSpan.FromHours(1));
        await w.PullThrough(w.B, w.A, two);
        watch.StopsNowhere();
        var waiting = await w.Replication(w.B);
        waiting.AssertBufferHolds(page.Changes[0], BufferReason.ClockSkew);
        waiting.AssertBufferHolds(one, BufferReason.MissingDependencies);
        waiting.AssertBufferHolds(two, BufferReason.ClockSkew);
        watch.WallClockShift = TimeSpan.FromHours(4);
        watch.Transactions = 0;

        await w.Handshake(w.B, w.A);

        Assert.Equal(1, watch.Transactions);
        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.B, one))?.Kind);
        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.B, two))?.Kind);
    }

    // "The changes so judged take the same order among themselves, and what waits for one of them is judged after them all in the same way, until nothing more is released."
    // Three streams, all beyond the bound at A's first instance and released by one handshake: B is the lower site, and its second instance moves page P under page Y; its first
    // creates Y under page X and later moves P under X; and A's second instance creates X. At the end Y and the later move are ready, and the first move only after Y: it is
    // judged last and is superseded. Taking the lowest that is ready and looking again, it would be judged before the later one and applied.
    [RuleFact("D-5", "T-4")]
    public async Task D5_what_is_judged_at_the_end_is_judged_in_rounds()
    {
        for (var seed = 1UL; ; seed++)
        {
            await using var w = await World(new WatchedHosts(), "B", seed);
            if (await RunJudgedInRounds(w))
            {
                return;
            }
        }
    }

    /// <summary>Returns false, having shown nothing, where the second instance of B has the higher identifier.</summary>
    private static async Task<bool> RunJudgedInRounds(SpecWorld w)
    {
        var (project, p, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var a2 = await RestoredBeside(w, w.A);
        await w.Skew(a2, TimeSpan.FromHours(1));
        await w.Skew(w.B, TimeSpan.FromHours(1));
        var x = await w.ActAssertCommitted(new CreatePage(a2, w.Admin, project, "X", "x"));
        await w.Pull(w.B, a2);
        var y = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Y", "y") { RequestedParent = x.Value.Page });
        var b2 = await RestoredBeside(w, w.B);
        await w.Skew(b2, TimeSpan.FromHours(1));
        if (!ComesFirst((await w.CurrentStream(b2)).Incarnation, y.Changes[0].Coordinates.Incarnation))
        {
            return false;
        }

        var underY = (await w.ActAssertCommitted(new UpdatePage(b2, w.Admin, p) { RequestedParent = y.Value.Page })).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var underX = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, p) { RequestedParent = x.Value.Page })).Last();
        AssertSetup(underY.Hlc < underX.Hlc, "the move under X to be the later");
        await w.Pull(w.A, w.B);
        await w.Pull(w.A, b2);
        var waiting = await w.Replication(w.A);
        var all = new[] { x.Changes[0], y.Changes[0], underX, underY };
        foreach (var change in all)
        {
            waiting.AssertBufferHolds(change, BufferReason.ClockSkew);
        }

        await w.Elapse(w.A, TimeSpan.FromHours(2));
        var released = await w.Handshake(w.A, b2);

        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.A, underX))?.Kind);
        Assert.Equal(DispositionKind.Superseded, (await w.Disposition(w.A, underY))?.Kind);
        Assert.Equal(all, released.FromBuffer.Select(d => d.Change).Where(all.Contains));
        return true;
    }

    // C-180. The bound is 60 seconds; the change of the one site is stamped 100 seconds ahead of the receiver's wall clock and that of the other 50. "At one handshake the second
    // passes the check and moves the clock to within the bound of the first. The first stays deferred, with the later changes of its stream, whether the second was applied or
    // then waited for something else, and also where a released purge lay between the two; the next judging for skew passes it." Where the nearer comes first, both pass.
    [RuleTheory("D-5", "T-4", "T-3")]
    [InlineData("applied", true)]
    [InlineData("waits", true)]
    [InlineData("purge", true)]
    [InlineData("applied", false)]
    [InlineData("waits", false)]
    [InlineData("purge", false)]
    public async Task D5_a_change_held_for_skew_at_its_turn_stays_held_though_another_moves_the_clock(string second, bool furtherAheadIsLower)
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts, furtherAheadIsLower ? "B" : "A");
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var b2 = await RestoredBeside(w, w.B);
        ChangeRef[] waitsFor = [];
        if (second == "waits")
        {
            // B's first instance does not read the creation of a page, and holds this one as unknown.
            page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "text"))).Value.Page;
            await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Create));
            await w.Pull(w.B, w.A);
            waitsFor = [.. (await w.Replication(w.B)).Buffer.Select(b => b.Change)];
        }

        var later = TimeSpan.FromHours(1);
        await w.Skew(b2, later + TimeSpan.FromSeconds(100));
        await w.Skew(w.A, later + TimeSpan.FromSeconds(50));
        var far = (await w.ActAssertCommitted(new CreateLabel(b2, w.Admin, "far"))).Changes[0];
        var following = (await w.ActAssertCommitted(new CreateLabel(b2, w.Admin, "following"))).Changes[0];
        var near = second switch
        {
            "applied" => (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "near"))).Changes[0],
            "waits" => (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "near" })).Last(),
            _ => (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0],
        };
        await w.Pull(w.A, b2);
        await w.PullThrough(w.B, w.A, near);
        await w.PullThrough(w.B, w.A, following);
        var waiting = await w.Replication(w.B);
        foreach (var change in new[] { far, following, near })
        {
            waiting.AssertBufferHolds(change, BufferReason.ClockSkew);
        }

        await w.Elapse(w.B, later);
        var ahead = far.Hlc.PhysicalMilliseconds - hosts.Of(w.B).WallMilliseconds;
        AssertSetup(ahead is > 60_000 and <= 100_000 && near.Hlc.PhysicalMilliseconds - hosts.Of(w.B).WallMilliseconds is > 0 and <= 60_000, "the one beyond the bound and the other within it");

        await w.Handshake(w.B, w.A);

        async Task<bool> Deferred(ChangeRef change) => (await w.Replication(w.B)).Buffer.Any(b => b.Change == change && b.Reason == BufferReason.ClockSkew);
        Assert.False(await Deferred(near));
        Assert.True((await w.Replication(w.B)).LastHlc >= near.Hlc, "the second moved the clock");
        Assert.Equal(furtherAheadIsLower, await Deferred(far));
        Assert.Equal(furtherAheadIsLower, await Deferred(following));

        await w.Handshake(w.B, w.A);

        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.B, far))?.Kind);
        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.B, following))?.Kind);
        Assert.Equal(waitsFor.Length != 0, (await w.Replication(w.B)).Buffer.Count != 0);
    }

    // C-180: "The same within one batch that a purge cuts in parts: a change just beyond the bound is deferred, the wall clock moves between the parts, and the purge and what
    // follows it are deferred with it", and where the change was held before the batch, by the judging that comes before it.
    [RuleTheory("D-5", "T-4", "X-4")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task D5_a_change_held_for_skew_holds_the_later_changes_of_its_stream_in_every_part_of_the_batch(bool heldBeforeTheBatch)
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts);
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromSeconds(65));
        var held = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "held"))).Changes[0];
        if (heldBeforeTheBatch)
        {
            await w.Pull(w.B, w.A);
            (await w.Replication(w.B)).AssertBufferHolds(held, BufferReason.ClockSkew);
        }

        var before = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "before"))).Changes[0];
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        var after = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "after"))).Changes[0];
        var watch = hosts.Of(w.B);
        watch.At(3, () => watch.WallClockShift = TimeSpan.FromSeconds(30)); // the handshake, the part before the purge, the purge.

        await w.Pull(w.B, w.A);

        AssertSetup(watch.Transactions >= 3, "the batch to have parts");
        var waiting = await w.Replication(w.B);
        foreach (var change in new[] { held, before, purge, after })
        {
            waiting.AssertBufferHolds(change, BufferReason.ClockSkew);
        }

        await w.Handshake(w.B, w.A);
        Assert.Empty((await w.Replication(w.B)).Buffer);
    }

    // D-5: "and so is every later change of its stream whose HLC is no lower"; and T-4: "a change that claims a later sequence and an earlier time than one held for skew, which
    // no origin writes, passes it and goes on to the checks that follow". Both wait for skew here; the clock comes near the later one's time alone.
    [RuleFact("D-5", "T-4")]
    public async Task D5_a_later_change_of_the_stream_with_a_lower_hlc_than_the_one_held_passes_on_its_own_time()
    {
        await using var w = await World(new WatchedHosts());
        await w.Settle();
        await w.Skew(w.B, TimeSpan.FromHours(1));
        var near = (await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "near"))).Changes[0];
        await w.Skew(w.B, TimeSpan.FromHours(3));
        var far = (await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "far"))).Changes[0];
        var first = Assert.Single((await w.DeliverForged(w.A, far, new Forgery.OtherCoordinates())).Delivered);
        var second = Assert.Single((await w.DeliverForged(w.A, near, new Forgery.OtherCoordinates())).Delivered);
        AssertSetup(first.Change.Coordinates.Sequence < second.Change.Coordinates.Sequence && first.Buffered == BufferReason.ClockSkew && second.Buffered == BufferReason.ClockSkew,
            "both copies to wait for skew, the earlier time at the later sequence");
        await w.Elapse(w.A, TimeSpan.FromHours(1));

        await w.Handshake(w.A, w.B);

        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.A, second.Change))?.Kind);
        Assert.Equal([first.Change], (await w.Replication(w.A)).Buffer.Select(b => b.Change));
    }

    // ---- T-6: the override --------------------------------------------------------------------------------------------------------------------

    // C-179. "The event stands, stamped above all three, with the alert that the override was run; nothing was refused; and the next exchange passes all three without a second
    // override, the purge in a transaction of its own. Without the stop the same is done at once."
    [RuleTheory("T-6", "X-4", "T-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T6_the_override_writes_its_event_in_one_transaction_and_then_judges_what_it_passes_in_parts(bool stops)
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts);
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var creation = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "one"))).Changes[0];
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        var later = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "two"))).Changes[0];
        await w.Pull(w.B, w.A);
        var watch = hosts.Of(w.B);
        watch.Transactions = 0;
        if (stops)
        {
            watch.StopsAt(2);
            await Assert.ThrowsAsync<StoppedHereException>(() => w.Act(new AcceptSkew(w.B, w.Admin, w.A)));
            watch.StopsNowhere();
            var stopped = await w.Replication(w.B);
            foreach (var change in new[] { creation, purge, later })
            {
                stopped.AssertBufferHolds(change, BufferReason.ClockSkew);
            }
        }
        else
        {
            await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));
            Assert.Equal(4, watch.Transactions); // the override, the creation, the purge, and what follows it.
        }

        var accepted = Assert.Single((await w.Registers(w.B)).AuditEvents.Values, e => e.Action == AuditActions.SkewAccepted);
        Assert.True(accepted.Hlc > later.Hlc, "the event is stamped above every change the override passes");
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.SkewAccepted), a => a.Origin == siteA);
        if (stops)
        {
            watch.Transactions = 0;
            await w.Handshake(w.B, w.A);
            Assert.Equal(3, watch.Transactions); // the creation with the handshake, the purge, and what follows it.
        }

        foreach (var change in new[] { creation, purge, later })
        {
            Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.B, change))?.Kind);
        }

        Assert.Empty((await w.Replication(w.B)).Buffer);
        Assert.Single((await w.Registers(w.B)).AuditEvents.Values, e => e.Action == AuditActions.SkewAccepted);
    }

    // I-10: "Each part asks again ... that the instance has adopted and has not gone back". B is put back to where it had not written a label that A's current instance has received. It
    // meets A's older instance, which has not, and judges in parts what it had deferred. Between the first part and the purge, the current instance asks B, whose own answer finds
    // that it has gone back. The parts that are left judge nothing.
    [RuleTheory("I-10", "X-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I10_an_instance_found_to_have_gone_back_between_two_parts_judges_no_further_part(bool found)
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts);
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var creation = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "one"))).Changes[0];
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        var later = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "two"))).Changes[0];
        await w.Pull(w.B, w.A);
        var current = await RestoredBeside(w, w.A);
        await w.Handshake(w.B, current);
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "lost"));
        await w.Pull(current, w.B);
        await w.Act(new PutBack(backup));
        await w.Elapse(TimeSpan.FromHours(2));
        AssertSetup((await w.Replication(w.B)).Buffer.Count(b => b.Reason == BufferReason.ClockSkew) == 4, "the two labels, the purge and its audit event to be deferred at B, put back");
        var siteA = (await w.Replication(w.A)).Site;
        var watch = hosts.Of(w.B);
        watch.At(2, () =>
        {
            watch.StopsNowhere();
            if (found)
            {
                hosts.HostOf(current).OpenPull(new Channel(hosts.HostOf(w.B), siteA, w.B)).GetAwaiter().GetResult(); // the world itself runs one action at a time.
            }
        });

        await w.Handshake(w.B, w.A);

        Assert.Equal(found, (await w.Report(w.B)).Alerts.Any(a => a.IsActive && a.Kind == AlertKind.GoneBack));
        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.B, creation))?.Kind);
        foreach (var change in new[] { purge, later })
        {
            Assert.Equal(found ? null : DispositionKind.Applied, (await w.Disposition(w.B, change))?.Kind);
        }
    }

    // T-3: "Only the override, which someone ran, raises the clock over a deferred change that then proves to be one", a recorded no-op. Two instances of A are ahead: the one whose
    // stream comes first purges a page, and the other, which does not know it, retitles the page an hour later than that. Released at a handshake the title is a no-op, and the
    // clock is not moved to it; by the override it is a no-op as well, and the clock stands above it.
    [RuleTheory("T-3", "T-6", "X-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T3_only_the_override_raises_the_clock_over_a_deferred_change_that_proves_to_be_a_no_op(bool overridden)
    {
        var hosts = new WatchedHosts();
        await using var w = await World(hosts);
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var a2 = await RestoredBeside(w, w.A);
        var firstIsLower = ComesFirst((await w.CurrentStream(w.A)).Incarnation, (await w.CurrentStream(a2)).Incarnation);
        var (purges, retitles) = firstIsLower ? (w.A, a2) : (a2, w.A);
        await w.Skew(purges, TimeSpan.FromHours(1));
        await w.Skew(retitles, TimeSpan.FromHours(2));
        var purge = (await w.ActAssertCommitted(new Expunge(purges, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        var title = (await w.ActAssertCommitted(new UpdatePage(retitles, w.Admin, page) { Title = "unaware" })).Last();
        await w.PullThrough(w.B, purges, purge);
        await w.PullThrough(w.B, retitles, title);
        var waiting = await w.Replication(w.B);
        waiting.AssertBufferHolds(purge, BufferReason.ClockSkew);
        waiting.AssertBufferHolds(title, BufferReason.ClockSkew);

        if (overridden)
        {
            await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));
        }
        else
        {
            hosts.Of(w.B).WallClockShift = TimeSpan.FromHours(2);
            await w.Handshake(w.B, purges);
        }

        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.B, purge))?.Kind);
        Assert.Equal(DispositionKind.NoOpPurged, (await w.Disposition(w.B, title))?.Kind);
        Assert.Equal(overridden, (await w.Replication(w.B)).LastHlc >= title.Hlc);
    }

    // ---- Worlds and histories -----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The page's creation waits as unknown at A's second instance, its first revision and A's own revision of it for the page, and its purge for skew or for its removal version.
    /// The instance then runs a build that reads all of them, with the clock past them all.
    /// </summary>
    private static async Task<History> PageRevisionAndPurge(SpecWorld w, bool purgeWaitsForSkew, bool ofAnotherPage = false, bool readsNoRevision = false, bool ofANewVersion = false)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p", "Project"))).Value;
        await w.Settle();
        var beforeThePage = await w.TakeBackup(w.A);
        var created = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page", "first"));
        var page = created.Value.Page;
        var purged = ofAnotherPage ? (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Another", "text"))).Value.Page : page;
        await w.Settle();
        var added = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, created.Value.Revision, "second"));
        await w.Settle();
        var ofB = (await w.Log(w.B)).Changes.Select(c => c.Envelope).ToList();
        var creation = RefOf(ofB.Single(c => c.Entity == page && c.Operation == OperationKind.Create));
        var first = RefOf(ofB.Single(c => c.Entity == created.Value.Revision));
        var second = RefOf(ofB.Single(c => c.Entity == added.Value));

        // A's second instance does not read the creation of a page, and receives the three whole before the page is purged.
        var a2 = (await w.Restore(new RestoreBackup(beforeThePage) { Rejoin = true, StopBeforeReplay = true })).Instance;
        var reads = Builds.Unknown(EntityKind.Page, OperationKind.Create);
        await w.SetBuild(a2, readsNoRevision ? reads with { UnknownChangeTypes = reads.UnknownChangeTypes.Add(new ChangeType(EntityKind.PageRevision, OperationKind.AddRevision)) } : reads);
        await w.Pull(a2, w.B);
        if (purgeWaitsForSkew)
        {
            // Another change that waits for skew stands between the creation and the purge.
            await w.Skew(w.B, TimeSpan.FromHours(1));
            await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "between", "Between"));
        }

        if (!purgeWaitsForSkew || ofANewVersion)
        {
            await w.SetBuild(w.B, Builds.Removal(EntityKind.Page, 2));
        }

        var purge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(purged), Reason))).Changes[0];
        await w.PullThrough(a2, w.B, purge);
        var waiting = await w.Replication(a2);
        waiting.AssertBufferHolds(creation, BufferReason.UnknownOperation);
        var reason = readsNoRevision ? BufferReason.UnknownOperation : BufferReason.MissingDependencies;
        waiting.AssertBufferHolds(first, reason);
        waiting.AssertBufferHolds(second, reason);
        waiting.AssertBufferHolds(purge, purgeWaitsForSkew ? BufferReason.ClockSkew : BufferReason.UnknownOperation);
        await w.Elapse(TimeSpan.FromHours(1));
        await w.SetBuild(a2, Builds.Removal(EntityKind.Page, 2));
        return new History(a2, page, created.Value.Revision, added.Value, creation, first, second, purge);
    }

    private sealed record History(SiteRef At, EntityRef Page, EntityRef FirstRow, EntityRef SecondRow, ChangeRef Creation, ChangeRef First, ChangeRef Second, ChangeRef Purge);

    private static ChangeRef RefOf(ChangeEnvelope change) => new(change.Id, change.Coordinates, change.Hlc);

    /// <summary>The order of incarnation identifiers in the buffer (D-5): compared as bytes.</summary>
    private static bool ComesFirst(IncarnationId one, IncarnationId other) => string.CompareOrdinal(one.Value.ToString("N"), other.Value.ToString("N")) < 0;

    private static async Task<SiteRef> RestoredBeside(SpecWorld w, SiteRef instance)
    {
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(instance)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, "the second instance to open");
        return restored.Instance;
    }

    private static async Task<SpecWorld> World(WatchedHosts hosts, string? lowerSite = null, ulong seed = 1)
    {
        var spec = WorldSpec.TwoSites with { Seed = seed };
        if (lowerSite is not null)
        {
            spec = spec with { Sites = new ValueList<SiteSpec>([.. spec.Sites.Select(s => s with { Id = s.Name == lowerSite ? SpecWorld.LowSiteId : SpecWorld.HighSiteId })]) };
        }

        return SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(spec, TestContext.Current.CancellationToken));
    }

    /// <summary>The instance stops: what the test throws before a transaction begins.</summary>
    private sealed class StoppedHereException : Exception;

    /// <summary>One instance's transactions, counted as each begins, and its wall clock.</summary>
    internal sealed class Watch(TimeProvider wallClock, IInterleaving interleaving) : TimeProvider, IInterleaving
    {
        private readonly Dictionary<int, Action> _before = [];

        public int Transactions { get; set; }

        public TimeSpan WallClockShift { get; set; }

        public long WallMilliseconds => GetUtcNow().ToUnixTimeMilliseconds();

        /// <summary>Runs <paramref name="action"/> before the <paramref name="transaction"/>th transaction from now.</summary>
        public void At(int transaction, Action action)
        {
            Transactions = 0;
            _before[transaction] = action;
        }

        public void StopsAt(int transaction) => At(transaction, () => throw new StoppedHereException());

        public void StopsNowhere() => _before.Clear();

        public override DateTimeOffset GetUtcNow() => wallClock.GetUtcNow() + WallClockShift;

        public async ValueTask Yield()
        {
            Transactions++;
            if (_before.TryGetValue(Transactions, out var action))
            {
                action();
            }

            await interleaving.Yield();
        }
    }

    /// <summary>What a site sends to a host directly, while the world is at another action.</summary>
    internal sealed class Channel(ISiteHost responder, SiteId caller, SiteRef peer) : IPeerChannel
    {
        public SiteRef Peer => peer;

        /// <summary>What happens between the request and its answer.</summary>
        public Func<Task>? Meanwhile { get; init; }

        public async Task<ExchangeMessage?> Send(ExchangeMessage request)
        {
            var answer = await responder.Respond(caller, request);
            await (Meanwhile?.Invoke() ?? Task.CompletedTask);
            return answer;
        }
    }

    /// <summary>A host as it is, but for the link that the load of a restore or of a seed is given.</summary>
    internal class LoadsOver : DispatchProxy
    {
        private ISiteHost _host = null!;
        private Func<IPeerChannel, IPeerChannel> _link = null!;
        private bool _seeds;

        public static ISiteHost Of(ISiteHost host, Func<IPeerChannel, IPeerChannel> link, bool seeds)
        {
            var over = Create<ISiteHost, LoadsOver>();
            ((LoadsOver)(object)over)._host = host;
            ((LoadsOver)(object)over)._link = link;
            ((LoadsOver)(object)over)._seeds = seeds;
            return over;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(ISiteHost.RestoreBackup) || (_seeds && targetMethod.Name == nameof(ISiteHost.LoadSeed)))
            {
                args![1] = _link((IPeerChannel)args[1]!);
            }

            return targetMethod.Invoke(_host, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }

    /// <summary>The model, with a watch on each instance.</summary>
    internal sealed class WatchedHosts : ISiteProduct
    {
        private readonly ReferenceProduct _model = new();
        private readonly Dictionary<SiteRef, Watch> _watches = [];
        private readonly Dictionary<SiteRef, ISiteHost> _hosts = [];

        /// <summary>Stands between a restore and the link that its load is given, which its completions use as well until an instance of the peer has answered a handshake.</summary>
        public Func<IPeerChannel, IPeerChannel>? OnTheLinkOfALoad { get; init; }

        /// <summary>It stands on the link that a seed's load is given as well.</summary>
        public bool LoadsOfSeedsToo { get; init; }

        public Watch Of(SiteRef instance) => _watches[instance];

        public ISiteHost HostOf(SiteRef instance) => _hosts[instance];

        public ISiteHost CreateHost(SiteHostContext context)
        {
            var watch = _watches[context.Instance] = new Watch(context.Sources.WallClock, context.Interleaving);
            var host = _model.CreateHost(context with { Interleaving = watch, Sources = context.Sources with { WallClock = watch } });
            return _hosts[context.Instance] = OnTheLinkOfALoad is { } link ? LoadsOver.Of(host, link, LoadsOfSeedsToo) : host;
        }

        public Task<ReplicatedModelDescription> Model() => _model.Model();

        public Task<SeedContents> DescribeSeed(SeedFile seed) => _model.DescribeSeed(seed);

        public Task<SeedFile> ForgeSeed(SeedFile seed, EntityRef generation, ValueList<ChunkContent> chunks, ContentHash? recordedHash) => _model.ForgeSeed(seed, generation, chunks, recordedHash);

        public Task<TextOccurrences> FindText(SiteDatabase database, string marker) => _model.FindText(database, marker);

        public Task<TextOccurrences> FindText(SeedFile seed, string marker) => _model.FindText(seed, marker);
    }
}
