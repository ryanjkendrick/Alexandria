namespace Alexandria.Core;

/// <summary>
/// What a generation's output hash says without its chunks (ruling Q12). A generation "has at
/// least one chunk" (G-5) exactly when its output hash is not the hash of the empty output. Every
/// site holds the generation row, so every site decides it the same way, whatever chunks it keeps
/// (G-6), and nothing that is a count is replicated (R-6).
/// </summary>
public static class GenerationOutput
{
    /// <summary>
    /// The output hash of a generation with no chunks: the SHA-256 of the empty byte sequence. The
    /// canonical form of an output with no chunks is therefore empty.
    /// </summary>
    public static ContentHash EmptyOutputHash { get; } =
        ContentHash.Parse("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");

    public static bool HasChunks(ContentHash outputHash) => outputHash != EmptyOutputHash;
}
