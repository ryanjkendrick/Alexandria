using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Alexandria.Core;
using Alexandria.Simulation;
using Alexandria.Simulation.Product;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// The output hash (G-3; decision 109). The bytes are those data-model.md gives at DerivationGeneration: for
// each chunk in ordinal order its ordinal, its text, the number of its headings and each of them, the scheme
// version, then page (0 for none), block and offset of the start and of the end; integers 32 bits big-endian,
// a text strict UTF-8 after its length in bytes. A literal keeps both platforms to one value.
public sealed class OutputHashTests
{
    private static readonly DerivedChunk Sample =
        new("Straße \U0001F600", new ValueList<string>(["Guide", "Überblick"]), 1, new ChunkPlace(3, "2.1/4", 0), new ChunkPlace(null, "2.1/5", 17), 9);

    public static TheoryData<string> Differences => new(
        "text", "heading", "heading left out", "heading split", "scheme", "start page", "no start page", "start block", "start offset", "end page", "end block", "end offset");

    [SubjectFact(Subjects.OutputHashHeld, "G-3", "G-5", "109")]
    public void The_hash_of_the_empty_output_is_the_hash_of_no_bytes() =>
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", GenerationOutput.EmptyOutputHash.ToString());

    [SubjectFact(Subjects.OutputHash, "G-3", "G-5", "109")]
    public void An_output_with_no_chunks_has_the_hash_of_the_empty_output() =>
        Assert.Equal(GenerationOutput.EmptyOutputHash, ProductSlice.OutputHash([]));

    [SubjectFact(Subjects.OutputHash, "G-3", "109")]
    public void The_hash_is_that_of_the_bytes_the_data_model_gives()
    {
        DerivedChunk[] chunks = [Sample, new("second", ValueList<string>.Empty, 0, new ChunkPlace(null, "", 0), new ChunkPlace(null, "", 6), 0)];
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Bytes(chunks))), ProductSlice.OutputHash(chunks).ToString());
    }

    [SubjectTheory(Subjects.OutputHash, "G-3", "G-8", "109")]
    [MemberData(nameof(Differences))]
    public void A_chunk_that_differs_in_text_heading_or_location_alone_gives_another_hash(string what)
    {
        var other = what switch
        {
            "text" => Sample with { Text = "Strasse \U0001F600" },
            "heading" => Sample with { Heading = new ValueList<string>(["Guide", "Overview"]) },
            "heading left out" => Sample with { Heading = new ValueList<string>(["Guide"]) },
            "heading split" => Sample with { Heading = new ValueList<string>(["GuideÜ", "berblick"]) },
            "scheme" => Sample with { LocationSchemeVersion = 2 },
            "start page" => Sample with { Start = Sample.Start with { Page = 4 } },
            "no start page" => Sample with { Start = Sample.Start with { Page = null } },
            "start block" => Sample with { Start = Sample.Start with { Block = "2.1/3" } },
            "start offset" => Sample with { Start = Sample.Start with { Offset = 1 } },
            "end page" => Sample with { End = Sample.End with { Page = 3 } },
            "end block" => Sample with { End = Sample.End with { Block = "2.1/6" } },
            _ => Sample with { End = Sample.End with { Offset = 18 } },
        };
        Assert.NotEqual(ProductSlice.OutputHash([Sample]), ProductSlice.OutputHash([other]));
    }

    [SubjectFact(Subjects.OutputHash, "G-1", "G-2", "G-3", "109")]
    public void The_token_count_is_not_in_the_hash() =>
        Assert.Equal(ProductSlice.OutputHash([Sample]), ProductSlice.OutputHash([Sample with { TokenCount = 10 }]));

    [SubjectFact(Subjects.OutputHash, "G-3", "109")]
    public void The_order_of_the_chunks_is_in_the_hash()
    {
        var other = Sample with { Text = "other" };
        Assert.NotEqual(ProductSlice.OutputHash([Sample, other]), ProductSlice.OutputHash([other, Sample]));
    }

    // Scheme 0 means that there is no location, so the end is the length of the text and says nothing of a block.
    [SubjectTheory(Subjects.OutputHash, "G-3", "109", "120")]
    [InlineData("", 0)]
    [InlineData("a \U0001F600 b", 6)]
    public void A_text_of_the_contract_is_a_chunk_without_heading_or_location(string text, int length) =>
        Assert.Equal(
            new DerivedChunk(text, ValueList<string>.Empty, 0, new ChunkPlace(null, "", 0), new ChunkPlace(null, "", length), 0),
            ProductSlice.ChunkOf(text));

    private static byte[] Bytes(IReadOnlyList<DerivedChunk> chunks)
    {
        var bytes = new List<byte>();
        for (var ordinal = 0; ordinal < chunks.Count; ordinal++)
        {
            var chunk = chunks[ordinal];
            Number(ordinal);
            Text(chunk.Text);
            Number(chunk.Heading.Count);
            foreach (var heading in chunk.Heading)
            {
                Text(heading);
            }

            Number(chunk.LocationSchemeVersion);
            foreach (var place in new[] { chunk.Start, chunk.End })
            {
                Number(place.Page ?? 0);
                Text(place.Block);
                Number(place.Offset);
            }
        }

        return [.. bytes];

        void Number(int value)
        {
            var four = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(four, value);
            bytes.AddRange(four);
        }

        void Text(string value)
        {
            var utf8 = Encoding.UTF8.GetBytes(value);
            Number(utf8.Length);
            bytes.AddRange(utf8);
        }
    }
}
