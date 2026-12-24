namespace Alexandria.Core.Storage;

// The site-local rows of ingestion and of the in-memory indexes (data model, "Content derived for search
// and retrieval" and "Index ownership"). Never in a seed and never replicated.

/// <summary>How the extraction of a source stands at this site.</summary>
public enum ExtractionState
{
    /// <summary>No attempt has ended yet.</summary>
    Pending,

    /// <summary>Its generation is published.</summary>
    Published,

    /// <summary>Its format has no extractor.</summary>
    NotExtracted,

    /// <summary>The last permitted attempt failed, or its publication was refused (G-3).</summary>
    Failed,

    /// <summary>It broke a limit of the sandbox, and only a higher version of the extractor tries it again.</summary>
    Quarantined,
}

/// <summary><c>IngestionState</c>: one source, a revision, a version or an attachment, as this site has ingested it.</summary>
public sealed record IngestionStateRow
{
    public required EntityRef Source { get; init; }

    public required ExtractionState Extraction { get; init; }

    /// <summary>The version of the extractor that gave that outcome.</summary>
    public required int ExtractorVersion { get; init; }

    /// <summary>Whether the source's full-text entries are here; a restore clears it on every row.</summary>
    public required bool LexicallyIndexed { get; init; }

    /// <summary>A code from a fixed list, never a message or a text; null where there is none.</summary>
    public string? Error { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>What an event of the index feed says of its target. The kinds about vectors and spaces come with vector search.</summary>
public enum IndexChangeKind
{
    GenerationPublished,
    SourceMoved,
    SourceDeleted,
    SourceUndeleted,
    SourcePurged,
    CurrentChanged,
    ProjectDeleted,
    ProjectUndeleted,
    VisibilityChanged,
}

/// <summary>
/// <c>IndexChange</c>: one event of the durable feed that every process with an in-memory index reads.
/// Its sequence is taken from <see cref="SiteCounter.NextIndexSequence"/> under the exclusion of the
/// change sequence, so the feed is in commit order.
/// </summary>
public sealed record IndexChangeRow
{
    public required Sequence Sequence { get; init; }

    public required IndexChangeKind Kind { get; init; }

    public required EntityRef Target { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}

/// <summary><c>IndexCursor</c>: how far one consumer of the feed has read, keyed by the consumer's name.</summary>
public sealed record IndexCursorRow
{
    public required string Consumer { get; init; }

    public required Sequence Sequence { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }
}
