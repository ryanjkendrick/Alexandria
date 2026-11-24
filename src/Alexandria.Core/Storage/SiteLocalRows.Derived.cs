namespace Alexandria.Core.Storage;

// The site-local rows of derived data (R-7): what this site holds of a generation and since when it
// has not needed it, the role each embedding space has here with the profile this site runs for
// it, and what the reconciler has queued for local embedding. Never in a seed and never replicated;
// two sites are not expected to agree on them.

/// <summary>The role an embedding space has at a site.</summary>
public enum EmbeddingSpaceRole
{
    /// <summary>Queries and new content are embedded into it.</summary>
    Active,

    /// <summary>Being backfilled before a cut-over.</summary>
    Warming,

    /// <summary>No longer served.</summary>
    Retired,
}

/// <summary>
/// <c>GenerationStore</c>: one row per generation row this site holds. Whether it holds the
/// generation's chunks (only ever under the hash the row records, G-8); since when, on both clocks
/// of K-2, the generation has been neither lexically nor semantically active for a current source
/// (G-6), null while it is; when this site first held the generation row, from which the grace
/// period of G-7 runs; the hash of this site's last derivation of it where that differed from the
/// row's, and whether the peer, asked for the chunk set, could not serve it (G-8); and whether two
/// publications of it with different output hashes met here (G-3).
/// </summary>
public sealed record GenerationStoreRow
{
    public required EntityId GenerationId { get; init; }

    public required EntityRef Source { get; init; }

    public required bool ChunksPresent { get; init; }

    public DateTimeOffset? InactiveSince { get; init; }

    public RunningTime? InactiveSinceRunTime { get; init; }

    /// <summary>
    /// When this site first held the generation row, on its running-time counter (at a seed, the
    /// import), from which the grace period of G-7 runs: a wall clock stepped back or forward moves
    /// it not at all (decision 44).
    /// </summary>
    public required RunningTime HeldSinceRunTime { get; init; }

    /// <summary>The hash of this site's last derivation of the generation, where it differed from the row's (G-8).</summary>
    public ContentHash? DerivedHash { get; init; }

    /// <summary>This site asked its peer for the chunk set and the peer could not serve it under the recorded hash (G-8).</summary>
    public bool PeerLacksChunks { get; init; }

    /// <summary>Two publications of the generation with different output hashes met at this site (G-3).</summary>
    public bool OutputDiffered { get; init; }
}

/// <summary>
/// <c>SiteEmbeddingSpaceState</c>: the role a space has at this site and the exact profile this site
/// runs for it, to which alone it sends a source's text (G-5). A cut-over makes a space active and
/// the space active before it retired.
/// </summary>
public sealed record EmbeddingSpaceStateRow
{
    public required EntityId SpaceId { get; init; }

    public required EntityId ProfileId { get; init; }

    public required EmbeddingSpaceRole Role { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>A source the embedding reconciler queued for embedding at this site in a space (G-7).</summary>
public sealed record DueEmbeddingRow
{
    public required EntityRef Source { get; init; }

    public required EntityId SpaceId { get; init; }

    public required DateTimeOffset QueuedAt { get; init; }
}
