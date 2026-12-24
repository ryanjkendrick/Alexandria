namespace Alexandria.Core.Storage;

// The replicated rows of content derived for search (data model, "Content derived for search and
// retrieval"). Chunking configurations and embedding spaces are content-addressed (N-2, G-2) and
// immutable. A derivation generation is identified by everything that determines its output (G-1)
// and is kept until its source is purged; its chunks, and the vectors of an embedding set, are kept
// by a site-local predicate (G-6) and share the coordinates recorded for their set (N-3). What a
// site holds of them is a cache of a deterministic function: what converges is which generation of
// a source is selected (P-8), not which chunks or vectors each site keeps (G-4, G-6).

/// <summary>
/// <c>ChunkingConfiguration</c>: immutable chunking settings whose identifier is derived from them
/// (G-2, N-2). Two creations are one row; its creation time and coordinates follow the creation
/// from the lowest site id, then the lowest HLC (N-2, N-3).
/// </summary>
public sealed record ChunkingConfigurationRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId Id { get; init; }

    public required string Tokenizer { get; init; }

    public required int TargetTokens { get; init; }

    public required int TokenCap { get; init; }

    public required int Overlap { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public override EntityRef Entity => new(EntityKind.ChunkingConfiguration, Id);
}

/// <summary>
/// <c>EmbeddingSpace</c>: the immutable identity of a vector space, derived from the model identity
/// (the file hash of a built-in model, the endpoint identity of an external one) and the settings,
/// with the backend among the inputs so that an external profile never shares a space with a
/// built-in one (G-5). Two creations are one row; its other fields, the probe vectors with the site
/// that computed them among them, follow the creation from the lowest site id (N-2).
/// </summary>
public sealed record EmbeddingSpaceRow : ReplicatedRow, IContestedRow
{
    public required Hlc OriginHlc { get; init; }

    public required EntityId Id { get; init; }

    public required ModelBackend Backend { get; init; }

    /// <summary>The model file hash of a built-in model, or the endpoint identity of an external one.</summary>
    public required string ModelIdentity { get; init; }

    /// <summary>Pooling, normalisation, truncation and the prefix templates, as one value.</summary>
    public required string Settings { get; init; }

    public required int Dimensions { get; init; }

    /// <summary>The reference embeddings of the fixed probe texts, as the creating site computed them.</summary>
    public required ContentHash ProbeVectors { get; init; }

    public required SiteId ProbeSiteId { get; init; }

    public override EntityRef Entity => new(EntityKind.EmbeddingSpace, Id);
}

/// <summary>
/// <c>DerivationGeneration</c>: one source derived by one tool chain under one configuration (G-1),
/// immutable once published but for the origin-wins replacement of G-3, which takes the winning
/// publication's output hash, publisher, coordinates, HLC and creation time together. It records the
/// page or document its source belongs to (<see cref="SourceRoot"/>), as the purge scope of its
/// change does, so that a purge of that page or document finds it when the source's row is gone.
/// It is kept until its source is purged (G-6).
/// </summary>
public sealed record DerivationGenerationRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    /// <summary>The page revision, document version or attachment derived.</summary>
    public required EntityRef Source { get; init; }

    /// <summary>The page or document the source belongs to.</summary>
    public required EntityRef SourceRoot { get; init; }

    public required int ExtractorVersion { get; init; }

    public required int ChunkerVersion { get; init; }

    public required EntityId ConfigId { get; init; }

    /// <summary>The full SHA-256 of the chunks' texts, heading trails and locations (<see cref="GenerationOutput"/>).</summary>
    public required ContentHash OutputHash { get; init; }

    public required SiteId PublishedBySiteId { get; init; }

    /// <summary>The winning publication's wall-clock creation time at its origin.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The winning publication's HLC, which a later publication from the same site is compared with (N-2).</summary>
    public required Hlc Hlc { get; init; }

    public override EntityRef Entity => new(EntityKind.DerivationGeneration, Id);
}

/// <summary>
/// <c>Chunk</c>: one chunk of a generation, its identifier derived from the generation and its
/// ordinal (G-1), never from its text. It shares the coordinates of its generation (N-3). A site
/// holds a generation's chunks only under the hash the generation's row records (G-8).
/// </summary>
public sealed record ChunkRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required EntityId GenerationId { get; init; }

    public required int Ordinal { get; init; }

    public required string Text { get; init; }

    /// <summary>The heading trail, outermost first; empty where there is none.</summary>
    public required ValueList<string> Heading { get; init; }

    public required ChunkLocation Location { get; init; }

    /// <summary>The count of the text's tokens under the configuration, which the output hash leaves out.</summary>
    public required int TokenCount { get; init; }

    /// <summary>What the chunk holds, as a publication carries it and the output hash covers it.</summary>
    public ChunkContent Content => new(Text, Heading, Location, TokenCount);

    /// <summary>The row of one chunk of a generation, sharing the coordinates recorded for it.</summary>
    public static ChunkRow Of(EntityId generation, int ordinal, EntityId id, ChunkContent chunk, Coordinates origin)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return new ChunkRow
        {
            Id = id,
            GenerationId = generation,
            Ordinal = ordinal,
            Text = chunk.Text,
            Heading = chunk.Heading,
            Location = chunk.Location,
            TokenCount = chunk.TokenCount,
            Origin = origin,
        };
    }

    public override EntityRef Entity => new(EntityKind.Chunk, Id);
}

/// <summary>
/// <c>Embedding</c>: the one vector of a chunk in a space (G-4), its identifier derived from both.
/// It shares the coordinates of the embedding set that brought it (N-3), and keeps the output hash
/// of the text that was embedded and the set's HLC, which G-4 compares. The vector is opaque bytes.
/// </summary>
public sealed record EmbeddingRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required EntityId ChunkId { get; init; }

    public required EntityId EmbeddingSpaceId { get; init; }

    public required EntityId GenerationId { get; init; }

    public required ContentHash OutputHash { get; init; }

    public required byte[] Vector { get; init; }

    public required Hlc Hlc { get; init; }

    public override EntityRef Entity => new(EntityKind.Embedding, Id);
}
