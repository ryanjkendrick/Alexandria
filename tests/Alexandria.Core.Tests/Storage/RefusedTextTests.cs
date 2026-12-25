using Alexandria.Core.Storage;

namespace Alexandria.Core.Tests.Storage;

// R-9: the text the two databases cannot both keep, and what a chunk set that holds one is under G-8.
public sealed class RefusedTextTests
{
    [Theory]
    [InlineData("", false)]
    [InlineData("plain\n\t\u0001\uFFFD\uFFFF", false)]
    [InlineData("a \U0001F600 pair", false)]
    [InlineData("a\0b", true)]
    [InlineData("high \uD83D alone", true)]
    [InlineData("high at the end \uD83D", true)]
    [InlineData("low \uDE00 alone", true)]
    [InlineData("the wrong way round \uDE00\uD83D", true)]
    [InlineData("\uD83D\uD83D\uDE00", true)]
    public void A_text_is_refused_for_U0000_and_for_half_a_surrogate_pair(string text, bool refused) =>
        Assert.Equal(refused, RefusedText.IsIn(text));

    // Catches: the hash taken first, which half a pair does not have, so that a load or a batch ends in an exception; a
    // field of the chunk left out of the question.
    [Fact]
    public void A_chunk_set_with_a_refused_text_in_any_field_is_of_no_hash_and_nothing_throws()
    {
        var sound = ChunkContent.OfText("text");
        var hash = GenerationOutput.OfChunks([sound]);
        Assert.True(GenerationOutput.IsOf(hash, [sound]));
        const string Half = "\uD83D";
        ChunkContent[] refused =
        [
            sound with { Text = Half },
            sound with { Heading = new ValueList<string>(["one", Half]) },
            sound with { Location = sound.Location with { Start = sound.Location.Start with { Block = Half } } },
            sound with { Location = sound.Location with { End = sound.Location.End with { Block = Half } } },
        ];

        Assert.All(refused, c => Assert.False(GenerationOutput.IsOf(hash, [c])));
        Assert.All(refused, c => Assert.Null(GenerationOutput.OfHeld([c])));
        Assert.False(GenerationOutput.IsOf(hash, [null]));
        Assert.Null(GenerationOutput.OfHeld([null!]));
    }
}
