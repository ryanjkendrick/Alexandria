using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ChunkContent = Alexandria.Core.Storage.ChunkContent;
using ChunkLocation = Alexandria.Core.Storage.ChunkLocation;
using ChunkPoint = Alexandria.Core.Storage.ChunkPoint;

namespace Alexandria.Simulation.Reference;

// A chunk whole, as the data model gives its row, and how one crosses between sites: in a publication (G-3) and in a served chunk set (G-8).

/// <summary>One end of a chunk's location: a page (from 1, none where the format has no pages), a block and an offset in the block's text.</summary>
internal sealed record ChunkPlace(int? Page, string Block, int Offset)
{
    /// <summary>G-3: "the page, where there is one, is 1 or more and the offset is 0 or more".</summary>
    public bool HasForm => Page is null or >= 1 && Offset >= 0;

    public JsonObject Write() => new() { ["Page"] = Page, ["Block"] = Block, ["Offset"] = Offset };

    public static ChunkPlace? Read(JsonNode? node) =>
        node is JsonObject body && Reading.HasExactly(body, "Page", "Block", "Offset") && Reading.Text(body["Block"]) is { } block && Reading.Number(body["Offset"]) is { } offset
        && (body["Page"] is null || Reading.Number(body["Page"]) is not null)
            ? new ChunkPlace(Reading.Number(body["Page"]), block, offset)
            : null;
}

/// <summary>What a chunk holds beside its generation and its ordinal.</summary>
internal sealed record HeldChunk(string Text, IReadOnlyList<string> Heading, int Scheme, ChunkPlace Start, ChunkPlace End, int TokenCount)
{
    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Decision 120 (2): the contract gives a chunk as a text, which is a chunk with no heading, scheme 0, no page and an empty block at both ends, offset 0 at the start and
    /// the text's length in UTF-16 code units at the end, and a token count of 0.
    /// </summary>
    public static HeldChunk OfText(string text) => new(text, [], 0, new ChunkPlace(null, string.Empty, 0), new ChunkPlace(null, string.Empty, text.Length), 0);

    /// <summary>
    /// G-3 (decision 125): "A chunk has a form, whatever its location scheme: the scheme's version and the token count are 0 or more, and at each end of the location the page,
    /// where there is one, is 1 or more and the offset is 0 or more." The scheme is not asked whether this build knows it.
    /// </summary>
    public bool HasForm => Scheme >= 0 && TokenCount >= 0 && Start.HasForm && End.HasForm;

    /// <summary>
    /// R-9: whether a text of the chunk, its heading trail and its blocks included, "holds U+0000 or half a surrogate pair". The model has R-9 for the texts of a publication and of
    /// a chunk set alone, where the text is bound to a hash (G-3, G-8).
    /// </summary>
    public bool HoldsARefusedText => new[] { Text, Start.Block, End.Block }.Concat(Heading).Any(Refuses);

    private static bool Refuses(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (text[i] == '\0' || char.IsSurrogate(text[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The chunk of the contract with every field. It may hold a null anywhere, a whole chunk included, where a test forges one: what is made of it is then asked only of its JSON
    /// (<see cref="ReadAll"/>), as of any payload or answer another build wrote.
    /// </summary>
    public static HeldChunk Of(ChunkContent content)
    {
        var (text, heading, location, tokens) = content;
        var (scheme, start, end) = location is null ? new ChunkLocation(0, null!, null!) : location;
        return new HeldChunk(text, heading is null ? null! : [.. heading], scheme, Place(start), Place(end), tokens) { HasNoLocation = location is null };

        static ChunkPlace Place(ChunkPoint point) => point is null ? null! : new ChunkPlace(point.Page, point.Block, point.Offset);
    }

    public static IReadOnlyList<HeldChunk> Of(ValueList<ChunkContent> chunks) => [.. chunks.Select(c => c is null ? null! : Of(c))];

    /// <summary>The chunk was forged without a location, which holds its scheme and both its ends.</summary>
    private bool HasNoLocation { get; init; }

    /// <summary>The chunk as the contract shows it.</summary>
    public ChunkContent ToContent()
    {
        return new ChunkContent(Text, new ValueList<string>(Heading), HasNoLocation ? null! : new ChunkLocation(Scheme, Point(Start), Point(End)), TokenCount);

        static ChunkPoint Point(ChunkPlace place) => place is null ? null! : new ChunkPoint(place.Page, place.Block, place.Offset);
    }

    public JsonObject Write() => new()
    {
        ["Text"] = Text,
        ["Heading"] = Heading is null ? null : new JsonArray([.. Heading.Select(h => (JsonNode?)h)]),
        ["Scheme"] = HasNoLocation ? null : Scheme,
        ["Start"] = Start?.Write(),
        ["End"] = End?.Write(),
        ["TokenCount"] = TokenCount,
    };

    public static JsonArray WriteAll(IEnumerable<HeldChunk> chunks) => [.. chunks.Select(c => (JsonNode?)c?.Write())];

    /// <summary>
    /// The chunk <paramref name="node"/> holds, or null where this build cannot read one: a null or nothing where a value must be, a value of another kind, or a member the
    /// build does not know (D-9). Only the page may be null. Whether what was read has the form of G-3 is <see cref="HasForm"/>, another question.
    /// </summary>
    private static HeldChunk? Read(JsonNode? node)
    {
        if (node is not JsonObject body || !Reading.HasExactly(body, "Text", "Heading", "Scheme", "Start", "End", "TokenCount") || body["Heading"] is not JsonArray trail)
        {
            return null;
        }

        var heading = trail.Select(Reading.Text).ToList();
        return Reading.Text(body["Text"]) is { } text && !heading.Contains(null) && Reading.Number(body["Scheme"]) is { } scheme
            && ChunkPlace.Read(body["Start"]) is { } start && ChunkPlace.Read(body["End"]) is { } end && Reading.Number(body["TokenCount"]) is { } tokens
            ? new HeldChunk(text, [.. heading.Select(h => h!)], scheme, start, end, tokens)
            : null;
    }

    /// <summary>The set as a build reads it: what it would find in the JSON of it, or null where a null stands where a value must be.</summary>
    public static IReadOnlyList<HeldChunk>? Readable(IReadOnlyList<HeldChunk> chunks) => ReadAll(WriteAll(chunks));

    /// <summary>The chunks of a list, or null where the list or one chunk of it cannot be read.</summary>
    public static IReadOnlyList<HeldChunk>? ReadAll(JsonNode? node)
    {
        if (node is not JsonArray list)
        {
            return null;
        }

        var chunks = list.Select(Read).ToList();
        return chunks.Contains(null) ? null : [.. chunks.Select(c => c!)];
    }

    /// <summary>
    /// G-3, data-model.md at DerivationGeneration (decision 109): the hash of an output is the SHA-256 of these bytes, for each chunk in ordinal order: "the ordinal; the text;
    /// the number of headings, then each heading; the location scheme version; and the page (0 where there is none), the block id and the offset, of the start and then of the
    /// end. An integer is 32 bits, big-endian; a text is its length in bytes, as such an integer, and then its strict UTF-8 form. A generation with no chunks hashes zero
    /// bytes." The ordinal of the first chunk is 0 (decision 120). The token count is left out: "the hash does not vouch for it". The bytes are written here from those words,
    /// and not by the product's function, so that a comparison of the two says something.
    /// </summary>
    public static ContentHash OutputHashOf(IReadOnlyList<HeldChunk> chunks)
    {
        using var stream = new MemoryStream();
        for (var ordinal = 0; ordinal < chunks.Count; ordinal++)
        {
            var chunk = chunks[ordinal];
            WriteNumber(ordinal);
            WriteText(chunk.Text);
            WriteNumber(chunk.Heading.Count);
            foreach (var heading in chunk.Heading)
            {
                WriteText(heading);
            }

            WriteNumber(chunk.Scheme);
            WritePlace(chunk.Start);
            WritePlace(chunk.End);
        }

        return ContentHash.FromBytes(SHA256.HashData(stream.ToArray()));

        void WritePlace(ChunkPlace place)
        {
            WriteNumber(place.Page ?? 0);
            WriteText(place.Block);
            WriteNumber(place.Offset);
        }

        void WriteText(string text)
        {
            var bytes = s_strictUtf8.GetBytes(text);
            WriteNumber(bytes.Length);
            stream.Write(bytes);
        }

        void WriteNumber(int number)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, number);
            stream.Write(bytes);
        }
    }
}

/// <summary>Readings of a value that another build wrote: null where the value is not there, is null, or is of another kind.</summary>
internal static class Reading
{
    public static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static int? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    public static bool HasExactly(JsonObject body, params string[] members) => body.Count == members.Length && members.All(body.ContainsKey);
}
