using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-174 (D-7, D-9, decision 131): a publication or an embedding set that can be read and contradicts itself is
// rejected as a fault and does not wait; one with a null where a value must be, or with a member the build does not
// know, cannot be read and waits.
public sealed class ContradictingChangeTests
{
    public enum Contradiction
    {
        PublicationWithoutItsSourceInScope,
        PublicationWithoutItsPageInScope,
        PublicationUnderAnotherIdentifier,
        SetWithoutItsSourceInScope,
        SetUnderAnotherIdentifier,
        SetThatNamesAnotherGeneration,
    }

    public enum Unreadable
    {
        PublicationWithoutSource,
        PublicationWithoutSourceRoot,
        PublicationWithoutOutputHash,
        PublicationWithoutAChunksText,
        PublicationWithAnUnknownMember,
        SetWithoutSource,
        SetWithoutOutputHash,
        SetWithAnUnknownMember,
    }

    // A publishes two generations of one source and embeds both. In A's stream the forged change stands before the
    // publications, or after everything. Before, B holds neither generation, and a set for one would wait for it
    // under step 9 of D-4; after, B holds both rows with their chunks and vectors.
    // Catches: the contradiction waiting, as unknown or for its generation; the watermark held by it; a set given up
    // by a step of D-4 without a word; the change taken as a replay, or applied, storing a row under an identifier
    // that its values do not give, or a row that no purge of its source would remove; an answer that depends on what
    // the site holds.
    // A set whose scope leaves out the page is not here: the case does not name it, and a set need not say what page
    // it gives for its source.
    [CaseTheory("C-174", "D-7", "D-4", "X-9", "N-2", Phase = "1A")]
    [InlineData(Contradiction.PublicationWithoutItsSourceInScope, false)]
    [InlineData(Contradiction.PublicationWithoutItsSourceInScope, true)]
    [InlineData(Contradiction.PublicationWithoutItsPageInScope, false)]
    [InlineData(Contradiction.PublicationWithoutItsPageInScope, true)]
    [InlineData(Contradiction.PublicationUnderAnotherIdentifier, false)]
    [InlineData(Contradiction.PublicationUnderAnotherIdentifier, true)]
    [InlineData(Contradiction.SetWithoutItsSourceInScope, false)]
    [InlineData(Contradiction.SetWithoutItsSourceInScope, true)]
    [InlineData(Contradiction.SetUnderAnotherIdentifier, false)]
    [InlineData(Contradiction.SetUnderAnotherIdentifier, true)]
    [InlineData(Contradiction.SetThatNamesAnotherGeneration, false)]
    [InlineData(Contradiction.SetThatNamesAnotherGeneration, true)]
    public async Task C174_a_publication_or_a_set_that_contradicts_itself_is_rejected_stores_nothing_and_holds_up_nothing(
        Contradiction contradiction, bool rowsHeld)
    {
        await using var w = await SpecWorld.TwoSites();
        var s = await Stream.Create(w);
        var forged = rowsHeld ? s.After : s.Before;
        await w.Act(new ForgeInLog(w.A, forged, OnAPublication(contradiction) ? s.First.Publication : s.First.Set, await ForgeryOf(w, s, contradiction)));
        if (rowsHeld)
        {
            await w.PullThrough(w.B, w.A, s.Second.Set);
            AssertSetup((await VectorsOf(w, w.B, s.World.Space, s.First.OutputHash)).Count > 0, "B to hold the vectors of the first generation");
        }

        var rows = (await w.Registers(w.B)).Generations;
        var derived = await w.Derived(w.B);

        var pulled = await w.PullThrough(w.B, w.A, forged);

        var rejected = ChangeDisposition.Rejected(RejectionReason.Fault);
        pulled.Got(forged).AssertDisposition(rejected, contradiction.ToString());
        await AssertRejectedAndReported(w, w.B, forged, rejected, contradiction.ToString());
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
    [InlineData(Unreadable.PublicationWithAnUnknownMember)]
    [InlineData(Unreadable.SetWithoutSource)]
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
            Unreadable.PublicationWithoutSourceRoot => new Forgery.NullValue("SourceRoot"),
            Unreadable.PublicationWithoutOutputHash or Unreadable.SetWithoutOutputHash => new Forgery.NullValue("OutputHash"),
            Unreadable.PublicationWithoutAChunksText => PublicationWith(ChunksOf("first"), ChunkFault.NullText),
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

    private static bool OnAPublication(Contradiction contradiction) => contradiction < Contradiction.SetWithoutItsSourceInScope;

    private static async Task<Forgery> ForgeryOf(SpecWorld w, Stream s, Contradiction contradiction)
    {
        var secondSet = (await w.StoredChange(w.A, s.Second.Set))!.Envelope.EntityId;
        return contradiction switch
        {
            Contradiction.PublicationWithoutItsSourceInScope or Contradiction.SetWithoutItsSourceInScope => new Forgery.OtherScope(new PurgeScope([s.World.Page])),
            Contradiction.PublicationWithoutItsPageInScope => new Forgery.OtherScope(new PurgeScope([s.World.Revision])),
            Contradiction.PublicationUnderAnotherIdentifier => new Forgery.OtherIdentifier(s.Second.Generation.Id),
            Contradiction.SetUnderAnotherIdentifier => new Forgery.OtherIdentifier(secondSet),
            _ => new Forgery.OtherGeneration(s.Second.Generation, secondSet),
        };
    }

    /// <summary>A's stream: a label, a generation and its vectors, a second generation and its vectors, and two labels.</summary>
    private sealed record Stream(DerivedWorld World, ChangeRef Before, Embedded First, Embedded Second, ChangeRef After, ChangeRef Last)
    {
        public static async Task<Stream> Create(SpecWorld w)
        {
            var d = await CreateAssertCommitted(w, w.A, w.B);
            return new Stream(
                d,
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
