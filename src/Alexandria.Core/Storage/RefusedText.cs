namespace Alexandria.Core.Storage;

/// <summary>
/// A text that the two databases cannot both keep (R-9): one that holds U+0000, which PostgreSQL stores in
/// no text, or half a surrogate pair, which has no form in UTF-8. The output hash is of UTF-8 bytes
/// (<see cref="GenerationOutput"/>), so a chunk is asked for one before anything takes its hash.
/// </summary>
public static class RefusedText
{
    public static bool IsIn(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\0')
            {
                return true;
            }

            if (char.IsSurrogate(text[i]))
            {
                if (i + 1 == text.Length || !char.IsSurrogatePair(text[i], text[i + 1]))
                {
                    return true;
                }

                i++;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a text of the chunk is one: its text, a heading, or the block at either end of its location.
    /// Asked of a chunk that has its form (<see cref="ChunkContent.IsWhole(ChunkContent?)"/>).
    /// </summary>
    public static bool IsIn(ChunkContent chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return IsIn(chunk.Text) || chunk.Heading.Any(IsIn) || IsIn(chunk.Location.Start.Block) || IsIn(chunk.Location.End.Block);
    }
}
