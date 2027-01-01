using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;
using static Alexandria.Replication.Tests.Spec.P1A_1.RejectedPublicationTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-184 (D-5, D-4, D-9, X-4, X-2, G-8; decision 142): an embedding set that waits for a generation has its turn like any
// other change, that turn bounds a released purge, and outside it the set is judged only when a generation of its own
// source is published, embedded or collected, or when chunks that the site did not hold come to be held.
//
// The set waits at B because B rejected the origin's publication and published the generation itself, with another text
// (step 9 of D-4; C-169). B's build does not know the purge of a page, so the purges beside it wait as unknown.
public sealed class WaitingSetTurnTests
{
    private const string Reason = "removed at once";
    private static readonly ChangeType s_purge = new(EntityKind.Page, OperationKind.Purge);
    private static readonly ChangeType s_publication = new(EntityKind.DerivationGeneration, OperationKind.PublishGeneration);
    private static readonly ChangeType s_set = new(EntityKind.EmbeddingSet, OperationKind.PublishEmbeddings);

    private sealed record Buffered(SiteRef Observer, DerivedWorld World, ChangeRef First, ChangeRef Set, ChangeRef Second);

    // Catches: a set judged as soon as its space is retired or its build upgraded; a set judged at the end of the first
    // purge's transaction, ahead of its turn, or after the second purge; a second purge in the transaction of the set; the
    // judging started again, or given up, after a stop.
    [CaseTheory("C-184", "D-5", "D-4", "X-4", Phase = "1A")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C184_a_waiting_set_has_its_turn_between_two_purges_and_the_next_exchange_goes_on_from_a_stop_at_either(bool stopAtFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var b = await BufferedAssertWaiting(w);
        await RetireAndUpgradeAssertUnjudged(w, b, SiteBuild.Current);

        if (stopAtFirst)
        {
            await StopAssertBetween(w, b.First);
            (await w.Disposition(w.B, b.First)).AssertDisposition(ChangeDisposition.Applied, "the first purge");
            var stopped = await w.Replication(w.B);
            stopped.AssertBufferHolds(b.Set, BufferReason.AwaitingGeneration);
            Assert.NotNull(stopped.BufferEntryOf(b.Second));
        }

        await StopAssertBetween(w, b.Set);
        (await w.Disposition(w.B, b.First)).AssertDisposition(ChangeDisposition.Applied, "the first purge");
        (await w.Disposition(w.B, b.Set)).AssertDisposition(ChangeDisposition.Discarded(3), "the set of a space that B has retired, at its turn");
        Assert.NotNull((await w.Replication(w.B)).BufferEntryOf(b.Second));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed); // T-4: a site that is asked judges nothing.
        Assert.NotNull((await w.Replication(w.B)).BufferEntryOf(b.Second));

        (await w.Handshake(w.B, w.A)).FromBufferOf(b.Second).AssertDisposition(ChangeDisposition.Applied, "the second purge, in the next exchange");
        (await w.Replication(w.B)).AssertBufferEmpty();
    }

    // Catches: a set that has its turn, or whose turn is passed over, ending the judging before the second purge.
    [CaseFact("C-184", "D-5", "D-4", "X-4", Phase = "1A")]
    public async Task C184_one_handshake_releases_both_purges_and_judges_the_set_between_them()
    {
        await using var w = await SpecWorld.TwoSites();
        var b = await BufferedAssertWaiting(w);
        await RetireAndUpgradeAssertUnjudged(w, b, SiteBuild.Current);

        var report = (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

        report.FromBufferOf(b.First).AssertDisposition(ChangeDisposition.Applied, "the first purge");
        report.FromBufferOf(b.Set).AssertDisposition(ChangeDisposition.Discarded(3), "the set of a space that B has retired");
        report.FromBufferOf(b.Second).AssertDisposition(ChangeDisposition.Applied, "the second purge");
        (await w.Replication(w.B)).AssertBufferEmpty();
    }

    // No site writes a set for a page that it has purged, so one stream cannot hold the three in this order. Here the first
    // purge is of A's stream, and A's site is the lower; the set and the second purge are of the instance that B was, which
    // wrote them before it had heard of A's purge, and the observer is B restored from a backup taken before. The set waits
    // there for its publication, which the build does not know, before the upgrade or after it.
    // Catches: the set judged ahead of the purge whose turn comes first, and recorded as discarded for its space; the purge
    // of the set's page taken for the end of the judging.
    [CaseFact("C-184", "D-5", "D-4", "X-4", "X-2", Phase = "1A")]
    public async Task C184_where_the_first_purge_is_of_the_sets_own_page_the_set_is_a_recorded_no_op()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Other", "Text"))).Value.Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var published = (await DerivedSetup.PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("first"))).Value;
        var set = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, published.Generation, d.Space)).Last();
        var second = await Expunged(w, w.B, other);
        await w.Pull(w.A, w.B);
        await w.SetBuild(w.B, SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([s_purge, s_publication]) });
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"B restored to open degraded ({restored.Step})");
        var observer = restored.Instance;
        await w.Heal(w.A, observer);
        await w.Pull(observer, w.A);
        var first = await Expunged(w, w.A, d.Page);
        await w.Pull(observer, w.A);
        AssertSetup(first.Coordinates.CompareTo(set.Coordinates) < 0 && set.Coordinates.CompareTo(second.Coordinates) < 0, "the set to have its turn between the purges");
        var b = new Buffered(observer, d, first, set, second);
        await AssertWaiting(w, b);
        await RetireAndUpgradeAssertUnjudged(w, b, SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([s_publication]) });

        var report = (await w.Handshake(observer, w.A)).AssertExchange(ExchangeResult.Completed);

        report.FromBufferOf(first).AssertDisposition(ChangeDisposition.Applied, "the purge of the set's page");
        (await w.Disposition(observer, set)).AssertDisposition(ChangeDisposition.NoOpPurged, "the set, whose page is purged (step 1, before step 3)");
        report.FromBufferOf(second).AssertDisposition(ChangeDisposition.Applied, "the second purge");
        (await w.Replication(observer)).AssertBufferEmpty();
    }

    // The build reads the purges and no longer the set. The site stops once the second purge is committed.
    // Catches: a set that the build cannot read passed over at its turn, so that it goes on showing that it waits for a
    // generation while the second purge is applied, and its stream's watermark stands above it.
    // That the set and the second purge are not of one transaction cannot be seen here: no moment names a change that
    // stays in the buffer under another reason.
    [CaseFact("C-184", "D-5", "D-9", "X-4", Phase = "1A")]
    public async Task C184_a_set_that_the_build_can_no_longer_read_has_its_turn_between_the_purges_and_waits_as_unknown_from_then_on()
    {
        await using var w = await SpecWorld.TwoSites();
        var b = await BufferedAssertWaiting(w);
        await RetireAndUpgradeAssertUnjudged(w, b, SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([s_set]) });
        await StopAssertBetween(w, b.First);
        var atFirst = await w.Replication(w.B);
        atFirst.AssertBufferHolds(b.Set, BufferReason.AwaitingGeneration);
        Assert.NotNull(atFirst.BufferEntryOf(b.Second));

        var stop = await StopAt(w, b.Second);

        Assert.NotEqual(MomentReached.Never, stop);
        (await w.Disposition(w.B, b.Second)).AssertDisposition(ChangeDisposition.Applied, "the second purge");
        var atSecond = await w.Replication(w.B);
        atSecond.AssertBufferHolds(b.Set, BufferReason.UnknownOperation);
        Assert.True(
            atSecond.CursorOf(b.Set.Coordinates.Stream)!.Applied < b.Set.Coordinates.Sequence,
            "D-5: a change that waits as unknown holds the watermark of its stream.");

        await w.SetBuild(w.B, SiteBuild.Current);
        (await w.Handshake(w.B, w.A)).FromBufferOf(b.Set).AssertDisposition(ChangeDisposition.Discarded(3), "the set, once a build reads it again");
        (await w.Replication(w.B)).AssertBufferEmpty();
    }

    // Catches: the set judged at the end of the batch that brings the revision, though no generation of its source was
    // touched; or never again.
    [CaseFact("C-184", "D-5", "D-4", Phase = "1A")]
    public async Task C184_a_set_whose_source_a_later_revision_supersedes_waits_until_its_turn_in_the_next_exchange()
    {
        await using var w = await SpecWorld.TwoSites();
        var (d, set) = await WaitingAlone(w);
        var revised = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "newer text"))).Last();

        (await w.Pull(w.B, w.A)).Got(revised).AssertDisposition(ChangeDisposition.Applied, "the later revision");
        (await w.Replication(w.B)).AssertBufferHolds(set, BufferReason.AwaitingGeneration);

        (await w.Handshake(w.B, w.A)).FromBufferOf(set).AssertDisposition(ChangeDisposition.Discarded(4), "the set of a superseded source, at its turn");
        (await w.Replication(w.B)).AssertBufferEmpty();
    }

    // The space is retired first, so that a judging of the set would end it.
    // Catches: every derivation taken for one that gives the site chunks it lacked.
    [CaseFact("C-184", "D-5", "D-4", "G-8", Phase = "1A")]
    public async Task C184_a_derivation_of_a_generation_whose_chunks_are_held_judges_no_set()
    {
        await using var w = await SpecWorld.TwoSites();
        var (d, set) = await WaitingAlone(w);
        await RetireAssertCommitted(w, w.B, d);

        var again = await Forging.PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, ChunksOf("B's own"));

        Assert.Empty(again.Changes);
        (await w.Replication(w.B)).AssertBufferHolds(set, BufferReason.AwaitingGeneration);
        (await w.Handshake(w.B, w.A)).FromBufferOf(set).AssertDisposition(ChangeDisposition.Discarded(3), "the set, at its turn");
    }

    // g's chunks are collected at both sites, and its source is current again. A derives them again and embeds them. B
    // holds g's row and not its chunks, so the set waits for them, and B asks A for them in the exchange that brings it.
    // In the second history A answers with another text, and B derives them itself.
    // Catches: chunks stored and the set left until the next exchange, where they were fetched or where they were derived.
    [CaseTheory("C-184", "D-5", "D-4", "G-8", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C184_a_set_that_waits_for_chunks_is_judged_with_the_storing_of_them_whether_fetched_or_derived(bool fetched)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = (await DerivedSetup.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"))).Value;
        var newer = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "newer text"))).Value;
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await w.RunJob(w.B, SiteJob.ChunkCollection);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(newer), "removed"));
        await w.Settle();
        await AssertChunksNotHeld(w, w.B, g.Generation, "Setup: they were collected.");
        var again = await DerivedSetup.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"));
        AssertSetup(again.Value.ChunksStored, "A to derive the chunks again");
        if (!fetched)
        {
            await w.Act(new ForgeServedChunks(w.A, g.Generation, ChunksOf("another text")));
        }

        var set = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space)).Last();
        var report = await w.Pull(w.B, w.A);
        report.Got(set).AssertBuffered(BufferReason.AwaitingGeneration, "A's set at B, which lacks the chunks");

        if (fetched)
        {
            Assert.Contains(g.Generation, report.ChunkSetsObtained);
        }
        else
        {
            await AssertChunksNotHeld(w, w.B, g.Generation, "G-8: what A served has another hash.");
            (await w.Replication(w.B)).AssertBufferHolds(set, BufferReason.AwaitingGeneration);
            var atB = await DerivedSetup.PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("X"));
            Assert.Equal((0, true), (atB.Changes.Count, atB.Value.ChunksStored));
        }

        (await w.Disposition(w.B, set)).AssertDisposition(ChangeDisposition.Applied, "the set, with the chunks it waited for");
        Assert.Single(await VectorsOf(w, w.B, d.Space, g.OutputHash));
        (await w.Replication(w.B)).AssertBufferEmpty();
    }

    /// <summary>A's stream at B: the purge of a page, a set of another page, and the purge of a third. All three wait.</summary>
    private static async Task<Buffered> BufferedAssertWaiting(SpecWorld w)
    {
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var one = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "One", "Text"))).Value.Page;
        var two = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Two", "Text"))).Value.Page;
        var generation = await PublishedApart(w, d);
        await w.SetBuild(w.B, SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([s_purge]) });
        var first = await Expunged(w, w.A, one);
        var set = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, generation, d.Space)).Last();
        var second = await Expunged(w, w.A, two);
        await w.Pull(w.B, w.A);
        var buffered = new Buffered(w.B, d, first, set, second);
        await AssertWaiting(w, buffered);
        return buffered;
    }

    /// <summary>One set of A's that waits at B, and nothing else in its buffer.</summary>
    private static async Task<(DerivedWorld World, ChangeRef Set)> WaitingAlone(SpecWorld w)
    {
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var generation = await PublishedApart(w, d);
        var set = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, generation, d.Space)).Last();
        (await w.Pull(w.B, w.A)).Got(set).AssertBuffered(BufferReason.AwaitingGeneration, "the origin's set, at B's row of another text");
        return (d, set);
    }

    /// <summary>A generation of the page's revision that both sites have published, each with a text of its own.</summary>
    private static async Task<EntityRef> PublishedApart(SpecWorld w, DerivedWorld d)
    {
        var published = await PublishDamaged(w, d.Revision, d.Page, d.Configuration, extractor: 1);
        await w.Pull(w.B, w.A);
        await Forging.PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, ChunksOf("B's own"));
        return published.Value.Generation;
    }

    private static async Task AssertWaiting(SpecWorld w, Buffered b)
    {
        var state = await w.Replication(b.Observer);
        state.AssertBufferHolds(b.First, BufferReason.UnknownOperation);
        state.AssertBufferHolds(b.Set, BufferReason.AwaitingGeneration);
        state.AssertBufferHolds(b.Second, BufferReason.UnknownOperation);
    }

    /// <summary>B retires the set's space and then runs another build. Neither judges anything.</summary>
    private static async Task RetireAndUpgradeAssertUnjudged(SpecWorld w, Buffered b, SiteBuild build)
    {
        await RetireAssertCommitted(w, b.Observer, b.World);
        await AssertWaiting(w, b);
        await w.SetBuild(b.Observer, build);
        await AssertWaiting(w, b);
    }

    private static Task RetireAssertCommitted(SpecWorld w, SiteRef site, DerivedWorld d) =>
        w.ActAssertCommitted(new SetEmbeddingRole(site, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Retired));

    private static async Task<ChangeRef> Expunged(SpecWorld w, SiteRef site, EntityRef page) =>
        await ChangeAbout(w, site, (await w.ActAssertCommitted(new Expunge(site, w.Admin, ExpungeTarget.Of(page), Reason))).Changes, page);

    private static async Task StopAssertBetween(SpecWorld w, ChangeRef settled) =>
        Assert.Equal(MomentReached.BetweenTransactions, await StopAt(w, settled));

    /// <summary>B's handshake with A, stopped once B has settled the change; B is started again.</summary>
    private static async Task<MomentReached> StopAt(SpecWorld w, ChangeRef settled)
    {
        var stop = await w.Act(new Interrupted<DeliveryReport>(
            new Pull(w.B, w.A, new PullSelection.HandshakeOnly()), w.B, new Moment.Settled(settled), new Interruption.Stop()));
        await w.StartInstance(w.B);
        return stop.Moment;
    }
}
