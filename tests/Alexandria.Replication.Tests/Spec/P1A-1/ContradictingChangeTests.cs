using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-174 (D-7, D-9, decisions 131, 135 and 136): a publication or an embedding set that can be read and contradicts
// itself, or gives another page or document than its source has, is rejected as a fault and does not wait; one with a
// null where a value must be, or with a member the build does not know, cannot be read and waits.
public sealed class ContradictingChangeTests
{
    public enum Faulty
    {
        PublicationWithoutItsSourceInScope,
        PublicationWithoutItsPageInScope,
        PublicationUnderAnotherIdentifier,

        /// <summary>It gives another page than its source has, and names that one in its scope: it does not contradict itself.</summary>
        PublicationOfAnotherPage,
        SetWithoutItsSourceInScope,
        SetWithoutItsPageInScope,
        SetUnderAnotherIdentifier,
        SetThatNamesAnotherGeneration,
        SetOfAnotherPage,
    }

    public enum Unreadable
    {
        PublicationWithoutSource,
        PublicationWithoutSourceRoot,
        PublicationWithoutOutputHash,
        PublicationWithoutAChunksText,
        PublicationWithANullChunk,
        PublicationWithANullHeading,
        PublicationWithAnUnknownMember,
        SetWithoutSource,
        SetWithoutSourceRoot,
        SetWithoutOutputHash,
        SetWithAnUnknownMember,
    }

    // A publishes two generations of one source and embeds both. In A's stream the forged change stands before the
    // publications, or after everything. Before, B holds neither generation, and a set for one would wait for it
    // under step 9 of D-4; after, B holds both rows with their chunks and vectors.
    // Catches: the contradiction waiting, as unknown or for its generation; the watermark held by it; a set given up
    // by a step of D-4 without a word; the change taken as a replay, or applied, storing a row under an identifier
    // that its values do not give, or a row that no purge of its source or of its page would remove; a page or document
    // that is not the source's taken on trust, on the row of a generation or with a set whose generation is not there to
    // show it; an answer that depends on what the site holds.
    [CaseTheory("C-174", "D-7", "D-4", "X-9", "N-2", Phase = "1A")]
    [InlineData(Faulty.PublicationWithoutItsSourceInScope, false)]
    [InlineData(Faulty.PublicationWithoutItsSourceInScope, true)]
    [InlineData(Faulty.PublicationWithoutItsPageInScope, false)]
    [InlineData(Faulty.PublicationWithoutItsPageInScope, true)]
    [InlineData(Faulty.PublicationUnderAnotherIdentifier, false)]
    [InlineData(Faulty.PublicationUnderAnotherIdentifier, true)]
    [InlineData(Faulty.PublicationOfAnotherPage, false)]
    [InlineData(Faulty.PublicationOfAnotherPage, true)]
    [InlineData(Faulty.SetWithoutItsSourceInScope, false)]
    [InlineData(Faulty.SetWithoutItsSourceInScope, true)]
    [InlineData(Faulty.SetWithoutItsPageInScope, false)]
    [InlineData(Faulty.SetWithoutItsPageInScope, true)]
    [InlineData(Faulty.SetUnderAnotherIdentifier, false)]
    [InlineData(Faulty.SetUnderAnotherIdentifier, true)]
    [InlineData(Faulty.SetThatNamesAnotherGeneration, false)]
    [InlineData(Faulty.SetThatNamesAnotherGeneration, true)]
    [InlineData(Faulty.SetOfAnotherPage, false)]
    [InlineData(Faulty.SetOfAnotherPage, true)]
    public async Task C174_a_publication_or_a_set_that_contradicts_itself_or_its_source_is_rejected_stores_nothing_and_holds_up_nothing(
        Faulty faulty, bool rowsHeld)
    {
        await using var w = await SpecWorld.TwoSites();
        var s = await Stream.Create(w);
        var forged = rowsHeld ? s.After : s.Before;
        await w.Act(new ForgeInLog(w.A, forged, OnAPublication(faulty) ? s.First.Publication : s.First.Set, await ForgeryOf(w, s, faulty)));
        if (rowsHeld)
        {
            await w.PullThrough(w.B, w.A, s.Second.Set);
            AssertSetup((await VectorsOf(w, w.B, s.World.Space, s.First.OutputHash)).Count > 0, "B to hold the vectors of the first generation");
        }

        var rows = (await w.Registers(w.B)).Generations;
        var derived = await w.Derived(w.B);

        var pulled = await w.PullThrough(w.B, w.A, forged);

        var rejected = ChangeDisposition.Rejected(RejectionReason.Fault);
        pulled.Got(forged).AssertDisposition(rejected, faulty.ToString());
        await AssertRejectedAndReported(w, w.B, forged, rejected, faulty.ToString());
        Assert.Equal(rows, (await w.Registers(w.B)).Generations);
        Assert.Equal(derived, await w.Derived(w.B));
        (await w.Replication(w.B)).AssertBufferEmpty();
        await AssertPassed(w, w.B, forged);

        // The changes after it are applied, those of the same generations among them.
        await w.Pull(w.B, w.A);
        (await w.Disposition(w.B, s.Last)).AssertDisposition(ChangeDisposition.Applied, "the last change of the stream");
        (await w.Disposition(w.B, s.First.Publication)).AssertDisposition(ChangeDisposition.Applied, "the first publication as A wrote it");
        await AssertPassed(w, w.B, s.Last);
        foreach (var (published, hash) in new[] { (s.First.Generation, s.First.OutputHash), (s.Second.Generation, s.Second.OutputHash) })
        {
            Assert.Equal((await w.Registers(w.A)).Generations[published.Id], (await w.Registers(w.B)).Generations[published.Id]);
            await AssertChunksHeld(w, w.B, published, hash);
        }
    }

    // Catches: a payload that a later build may read rejected for good, applied in part, or taken for a
    // contradiction because a value beside the null no longer agrees with it.
    [CaseTheory("C-174", "D-9", "D-7", Phase = "1A")]
    [InlineData(Unreadable.PublicationWithoutSource)]
    [InlineData(Unreadable.PublicationWithoutSourceRoot)]
    [InlineData(Unreadable.PublicationWithoutOutputHash)]
    [InlineData(Unreadable.PublicationWithoutAChunksText)]
    [InlineData(Unreadable.PublicationWithANullChunk)]
    [InlineData(Unreadable.PublicationWithANullHeading)]
    [InlineData(Unreadable.PublicationWithAnUnknownMember)]
    [InlineData(Unreadable.SetWithoutSource)]
    [InlineData(Unreadable.SetWithoutSourceRoot)]
    [InlineData(Unreadable.SetWithoutOutputHash)]
    [InlineData(Unreadable.SetWithAnUnknownMember)]
    public async Task C174_a_publication_or_a_set_that_cannot_be_read_waits_as_unknown(Unreadable unreadable)
    {
        await using var w = await SpecWorld.TwoSites();
        var s = await Stream.Create(w);
        var original = unreadable < Unreadable.SetWithoutSource ? s.First.Publication : s.First.Set;
        await w.Act(new ForgeInLog(w.A, s.Before, original, unreadable switch
        {
            Unreadable.PublicationWithoutSource or Unreadable.SetWithoutSource => new Forgery.NullValue("Source"),
            Unreadable.PublicationWithoutSourceRoot or Unreadable.SetWithoutSourceRoot => new Forgery.NullValue("SourceRoot"),
            Unreadable.PublicationWithoutOutputHash or Unreadable.SetWithoutOutputHash => new Forgery.NullValue("OutputHash"),
            Unreadable.PublicationWithoutAChunksText => PublicationWith(ChunksOf("first"), ChunkFault.NullText),
            Unreadable.PublicationWithANullChunk => PublicationWith(ChunksOf("first"), ChunkFault.NullChunk),
            Unreadable.PublicationWithANullHeading => new Forgery.Publication(WithANullHeading(ChunksOf("first")), s.First.OutputHash),
            _ => new Forgery.UnknownMember("AddedByALaterBuild"),
        }));

        (await w.PullThrough(w.B, w.A, s.Before)).Got(s.Before).AssertBuffered(BufferReason.UnknownOperation, unreadable.ToString());

        Assert.False((await w.Registers(w.B)).Generations.ContainsKey(s.First.Generation.Id), "D-9: nothing of a change that cannot be read is applied.");
        await w.Pull(w.B, w.A);
        var replication = await w.Replication(w.B);
        replication.AssertBufferHolds(s.Before, BufferReason.UnknownOperation);
        (await w.Disposition(w.B, s.Last)).AssertDisposition(ChangeDisposition.Applied, "the last change of the stream");
        var cursor = replication.CursorOf(s.Last.Coordinates.Stream)!;
        Assert.Equal(s.Last.Coordinates.Sequence, cursor.Received);
        Assert.True(cursor.Applied < s.Before.Coordinates.Sequence, "D-5: a change that waits as unknown holds the applied watermark.");
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected);
    }

    // The page the source has was purged at B before the change came, so the source's row is gone and nothing shows
    // that the page given is another (D-7, D-10). B expunges the source, which ends the wait (X-5) and takes the text (X-7).
    // Catches: the change applied, under a page that lives; the change rejected or a no-op by a guess; the wait that an
    // expunge of the source does not end, or that ends with the text still in the log.
    [CaseFact("C-174", "D-7", "D-10", "X-5", "X-7", "X-9", Phase = "1A")]
    public async Task C174_a_change_of_another_page_whose_own_page_was_purged_first_waits_until_its_source_is_expunged()
    {
        await using var w = await SpecWorld.TwoSites();
        var s = await Stream.Create(w);
        var text = Marker.Of("chunk");
        await w.Act(new ForgeInLog(w.A, s.Before, s.First.Publication, new Forgery.OtherSourceRoot(s.OtherPage)));
        var marked = await Forging.PublishAssertCommitted(w, w.A, s.World.Revision, s.World.Page, s.World.Configuration, ChunksOf(text), extractor: 3);
        await w.Act(new ForgeInLog(w.A, s.Last, marked.Last(), new Forgery.OtherSourceRoot(s.OtherPage)));
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(s.World.Page), "removed at once"));

        await w.Pull(w.B, w.A);

        var waiting = await w.Replication(w.B);
        waiting.AssertBufferHolds(s.Before, BufferReason.MissingDependencies);
        waiting.AssertBufferHolds(s.Last, BufferReason.MissingDependencies);
        Assert.Equal([s.Last], (await w.FindText(w.B, text)).Found.Select(f => f.Change).Distinct());

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(s.World.Revision), "removed at once"));
        await w.Handshake(w.B, w.A);

        (await w.Replication(w.B)).AssertBufferEmpty();
        await AssertPassed(w, w.B, marked.Last());
        Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.B, s.Last))!.Form);
        Assert.Empty((await w.FindText(w.B, text)).Found);
        Assert.Empty((await w.Registers(w.B)).Generations);
    }

    private static ValueList<ChunkContent> WithANullHeading(ValueList<ChunkContent> chunks) =>
        new([chunks[0] with { Heading = new ValueList<string>([null!, "Start"]) }, .. chunks.Skip(1)]);

    private static bool OnAPublication(Faulty faulty) => faulty < Faulty.SetWithoutItsSourceInScope;

    private static async Task<Forgery> ForgeryOf(SpecWorld w, Stream s, Faulty faulty)
    {
        var secondSet = (await w.StoredChange(w.A, s.Second.Set))!.Envelope.EntityId;
        return faulty switch
        {
            Faulty.PublicationWithoutItsSourceInScope or Faulty.SetWithoutItsSourceInScope => new Forgery.OtherScope(new PurgeScope([s.World.Page])),
            Faulty.PublicationWithoutItsPageInScope or Faulty.SetWithoutItsPageInScope => new Forgery.OtherScope(new PurgeScope([s.World.Revision])),
            Faulty.PublicationOfAnotherPage or Faulty.SetOfAnotherPage => new Forgery.OtherSourceRoot(s.OtherPage),
            Faulty.PublicationUnderAnotherIdentifier => new Forgery.OtherIdentifier(s.Second.Generation.Id),
            Faulty.SetUnderAnotherIdentifier => new Forgery.OtherIdentifier(secondSet),
            _ => new Forgery.OtherGeneration(s.Second.Generation, secondSet),
        };
    }

    /// <summary>
    /// A's stream, of which B holds what comes before these: a label, a generation and its vectors, a second generation and
    /// its vectors, and two labels. <paramref name="OtherPage"/> is a page of the same project that both sites hold.
    /// </summary>
    private sealed record Stream(DerivedWorld World, EntityRef OtherPage, ChangeRef Before, Embedded First, Embedded Second, ChangeRef After, ChangeRef Last)
    {
        public static async Task<Stream> Create(SpecWorld w)
        {
            var d = await CreateAssertCommitted(w, w.A, w.B);
            var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Another", "Text"))).Value.Page;
            await w.Settle();
            return new Stream(
                d,
                other,
                await LabelAssertCommitted(w, w.A, "before"),
                await Embedded.Create(w, d, "first", extractor: 1),
                await Embedded.Create(w, d, "second", extractor: 2),
                await LabelAssertCommitted(w, w.A, "after"),
                await LabelAssertCommitted(w, w.A, "last"));
        }
    }

    private sealed record Embedded(EntityRef Generation, ContentHash OutputHash, ChangeRef Publication, ChangeRef Set)
    {
        public static async Task<Embedded> Create(SpecWorld w, DerivedWorld d, string text, int extractor)
        {
            var published = await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, ChunksOf(text), extractor);
            var set = await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, published.Value.Generation, d.Space);
            return new Embedded(published.Value.Generation, published.Value.OutputHash, published.Last(), set.Last());
        }
    }
}
