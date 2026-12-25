using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// What the tests of cases C-167 to C-170 and C-174 share: chunks with every field, the faults a chunk set can
// have, and the shorthand for publishing and for a change that carries a forgery. Every member names contract
// calls; none decides anything a rule decides, and only a member whose name contains "Assert" asserts.

/// <summary>What is wrong with a chunk set (G-3, G-8, D-9). Each is wrong in the one way it names and in no other.</summary>
public enum ChunkFault
{
    /// <summary>A chunk's text is another than the one the hash was taken of.</summary>
    AnotherText,

    /// <summary>A chunk with no page says page 0. The hash writes 0 for no page, so the chunks give the hash.</summary>
    PageZero,

    /// <summary>A count of tokens below 0. The hash does not cover the count, so the chunks give the hash.</summary>
    NegativeTokenCount,

    /// <summary>An offset below 0, under the hash that the chunks with it give.</summary>
    NegativeOffset,

    /// <summary>A location scheme below 0, under the hash that the chunks with it give.</summary>
    NegativeSchemeVersion,

    /// <summary>A null where a chunk's text must be.</summary>
    NullText,

    /// <summary>A null where a block's identifier must be: the one null here that a store can hold, since it keeps a location as JSON.</summary>
    NullBlock,

    /// <summary>A null where a whole chunk must be.</summary>
    NullChunk,

    /// <summary>U+0000 in a chunk's text, under the hash that the chunks with it give (R-9).</summary>
    RefusedText,
}

internal static class Forging
{
    /// <summary>
    /// Two whole chunks of a text, with everything a chunk can hold: the first on no page, the second on page 3, each
    /// with a heading trail, blocks, offsets and a count of tokens that is not 0.
    /// </summary>
    public static ValueList<ChunkContent> ChunksOf(string text) => new(
    [
        new ChunkContent(
            text + ", the first half",
            new ValueList<string>(["Guide", "Start"]),
            new ChunkLocation(1, new ChunkPoint(null, "b1", 0), new ChunkPoint(null, "b1", 16)),
            4),
        new ChunkContent(
            text + ", the second half",
            new ValueList<string>(["Guide"]),
            new ChunkLocation(1, new ChunkPoint(3, "b2", 5), new ChunkPoint(4, "b3", 2)),
            7),
    ]);

    /// <summary>The chunks with one fault in the first of them.</summary>
    public static ValueList<ChunkContent> With(this ValueList<ChunkContent> chunks, ChunkFault fault)
    {
        var first = chunks[0];
        var start = first.Location.Start;
        ChunkContent Starting(ChunkPoint at) => first with { Location = first.Location with { Start = at } };
        ChunkContent? faulty = fault switch
        {
            ChunkFault.AnotherText => first with { Text = first.Text + ", altered" },
            ChunkFault.PageZero => Starting(start with { Page = 0 }),
            ChunkFault.NegativeTokenCount => first with { TokenCount = -1 },
            ChunkFault.NegativeOffset => Starting(start with { Offset = -1 }),
            ChunkFault.NegativeSchemeVersion => first with { Location = first.Location with { LocationSchemeVersion = -1 } },
            ChunkFault.NullText => first with { Text = null! },
            ChunkFault.NullBlock => Starting(start with { Block = null! }),
            ChunkFault.NullChunk => null,
            ChunkFault.RefusedText => first with { Text = first.Text + "\0" },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null),
        };
        return new ValueList<ChunkContent>([faulty!, .. chunks.Skip(1)]);
    }

    /// <summary>
    /// The publication of <paramref name="chunks"/> with one fault, under the hash that leaves it no other: the hash of
    /// the chunks as they were for another text and for a null, and otherwise the hash the faulty chunks give.
    /// </summary>
    public static Forgery.Publication PublicationWith(ValueList<ChunkContent> chunks, ChunkFault fault)
    {
        var faulty = chunks.With(fault);
        var hashed = fault is ChunkFault.AnotherText or ChunkFault.NullText or ChunkFault.NullBlock or ChunkFault.NullChunk ? chunks : faulty;
        return new Forgery.Publication(faulty, GenerationOutput.OfChunks(hashed));
    }

    /// <summary>The rejection that a publication with this fault meets (D-7).</summary>
    public static ChangeDisposition RejectionOf(ChunkFault fault) => ChangeDisposition.Rejected(fault switch
    {
        ChunkFault.AnotherText => RejectionReason.WrongOutputHash,
        ChunkFault.RefusedText => RejectionReason.Fault,
        _ => RejectionReason.MalformedChunk,
    });

    /// <summary>A chunking configuration, a project and a page with its first revision, all created at one site.</summary>
    public static async Task<Paged> PageAssertCommitted(SpecWorld w, SiteRef site)
    {
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(site, w.Admin, DerivedSetup.Settings))).Value;
        var project = (await w.ActAssertCommitted(new CreateProject(site, w.Admin, "ops", "Operations"))).Value;
        var created = await w.ActAssertCommitted(new CreatePage(site, w.Admin, project, "Page", "Text"));
        return new Paged(configuration, project, created.Value.Page, created.Value.Revision, created.Changes);
    }

    /// <summary>A publication by the jobs principal of whole chunks, asserting only that it committed.</summary>
    public static Task<WriteOutcome<GenerationPublished>> PublishAssertCommitted(
        SpecWorld w, SiteRef site, EntityRef source, EntityRef root, EntityRef configuration, ValueList<ChunkContent> chunks, int extractor = 1) =>
        w.ActAssertCommitted(new PublishChunks(site, w.Jobs, source, root, extractor, 1, configuration, chunks));

    /// <summary>
    /// A change that has nothing to do with what a test is about: a label's creation. A test puts a forgery in its
    /// place, or looks whether it was applied, to see that the stream went on.
    /// </summary>
    public static async Task<ChangeRef> LabelAssertCommitted(SpecWorld w, SiteRef site, string name) =>
        Assert.Single((await w.ActAssertCommitted(new CreateLabel(site, w.Admin, name))).Changes);

    /// <summary>The change among these that is about an entity, read in the log of the instance that wrote it.</summary>
    public static async Task<ChangeRef> ChangeAbout(SpecWorld w, SiteRef site, IEnumerable<ChangeRef> changes, EntityRef entity)
    {
        var log = (await w.Log(site)).Changes;
        return Assert.Single(changes, c => log.Any(s => s.Ref.Id == c.Id && s.Envelope.EntityId == entity.Id && s.Envelope.EntityType == entity.Kind));
    }

    /// <summary>What an instance keeps of one generation beside its row: whether it holds the chunks, and which.</summary>
    public static async Task<HeldGeneration?> HeldOf(SpecWorld w, SiteRef site, EntityRef generation) =>
        (await w.Derived(site)).Generations.TryGetValue(generation.Id, out var held) ? held : null;

    /// <summary>The instance holds exactly these chunks of the generation, field by field.</summary>
    public static async Task AssertHolds(SpecWorld w, SiteRef site, EntityRef generation, ValueList<ChunkContent> chunks)
    {
        var held = await HeldOf(w, site, generation);
        Assert.True(held is { ChunksPresent: true }, $"{site} does not hold the chunks of {generation}.");
        Assert.Equal(chunks, held!.Chunks);
    }

    /// <summary>
    /// The change was rejected and stands in the instance's log so, the rejection is reported, and the alert names the
    /// change (D-5, D-7).
    /// </summary>
    public static async Task AssertRejectedAndReported(SpecWorld w, SiteRef site, ChangeRef change, ChangeDisposition expected, string what)
    {
        (await w.Disposition(site, change)).AssertDisposition(expected, $"{what}, in the log of {site}");
        Assert.Contains((await w.Report(site)).AssertAlertActive(AlertKind.ChangeRejected), a => a.Changes.Contains(change));
    }

    /// <summary>The instance has received and applied a stream through a change: nothing below it is buffered (D-5).</summary>
    public static async Task AssertPassed(SpecWorld w, SiteRef site, ChangeRef change)
    {
        var cursor = (await w.Replication(site)).CursorOf(change.Coordinates.Stream);
        Assert.Equal(new StreamCursor(change.Coordinates.Sequence, change.Coordinates.Sequence), cursor);
    }
}

/// <summary>What <see cref="Forging.PageAssertCommitted"/> made, with the changes the page's creation logged.</summary>
internal sealed record Paged(EntityRef Configuration, EntityRef Project, EntityRef Page, EntityRef Revision, ValueList<ChangeRef> PageChanges);
