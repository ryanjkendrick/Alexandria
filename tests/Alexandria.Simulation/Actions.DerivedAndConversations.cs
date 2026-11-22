namespace Alexandria.Simulation;

// ---- Derived data ----------------------------------------------------------------------------

/// <summary>Creates a chunking configuration; its identifier is the hash of its settings (G-2, N-2).</summary>
public sealed record CreateChunkingConfiguration(SiteRef Site, EntityRef Actor, ChunkingSettings Settings)
    : SiteWrite<EntityRef>(Site, Actor);

/// <summary>
/// Creates an embedding space; its identifier is derived from the model identity and settings
/// (N-2). The creating site computes probe vectors of its own, distinct per site, so that which
/// site's probes were kept is observable.
/// </summary>
public sealed record CreateEmbeddingSpace(SiteRef Site, EntityRef Actor, EmbeddingSpaceSpec Space)
    : SiteWrite<EntityRef>(Site, Actor);

/// <summary>
/// Writes a global setting register (R-1), such as <see cref="SettingKeys.ActiveChunkingConfigurationId"/>
/// (G-2).
/// </summary>
public sealed record SetGlobalSetting(SiteRef Site, EntityRef Actor, string Key, string Value)
    : SiteWrite<Done>(Site, Actor);

/// <summary>
/// Sets the role a space has at this site and the exact profile this site runs for it
/// (<c>SiteEmbeddingSpaceState</c>, site-local): warming, active (a cut-over) or retired. Writes the
/// site's own <c>Site.ServedEmbeddingSpaces</c> in the same transaction (R-7, G-7).
/// </summary>
public sealed record SetEmbeddingRole(SiteRef Site, EntityRef Actor, EntityRef Space, EntityRef Profile, EmbeddingSpaceRole Role)
    : SiteWrite<Done>(Site, Actor);

/// <summary>
/// Publishes a derivation generation of a source (a page revision, document version or
/// attachment) as this site's ingestion would (<c>PublishGeneration</c>): the generation identifier
/// is derived from source, tool-chain versions and configuration (G-1), and the output hash from
/// <paramref name="Chunks"/>, which stand in for the extractor's output so that a test can make two
/// sites derive different texts (G-3). Where the generation row already exists, the site stores the
/// chunks only under the recorded hash (G-8), which the result reports.
/// </summary>
public sealed record PublishGeneration(
    SiteRef Site,
    EntityRef Actor,
    EntityRef Source,
    int ExtractorVersion,
    int ChunkerVersion,
    EntityRef Configuration,
    ValueList<string> Chunks) : SiteWrite<GenerationPublished>(Site, Actor);

/// <summary>
/// Publishes an embedding set of one generation in one space as this site's embedding job would
/// (<c>PublishEmbeddings</c>). It carries the output hash of the text it embedded: by default the
/// hash of the chunks this site holds for the generation; a test may name another to stand for a
/// set computed before the site learned its text lost (G-3, D-4). Vectors are generated from
/// <see cref="VectorSeed"/>, so two sites' sets for one chunk differ.
/// </summary>
public sealed record PublishEmbeddings(SiteRef Site, EntityRef Actor, EntityRef Generation, EntityRef Space)
    : SiteWrite<Done>(Site, Actor)
{
    public ContentHash? EmbeddedOutputHash { get; init; }

    public int VectorSeed { get; init; }
}

public sealed record ChunkingSettings(string Tokenizer, int TargetTokens, int TokenCap, int Overlap);

/// <summary>
/// An embedding space. <paramref name="ModelIdentity"/> is the model file hash for a built-in model
/// and the endpoint identity for an external one, so the two never share a space (G-5).
/// </summary>
public sealed record EmbeddingSpaceSpec(ModelBackend Backend, string ModelIdentity, string Settings, int Dimensions);

public sealed record GenerationPublished(EntityRef Generation, ContentHash OutputHash, bool ChunksStored);

public static class SettingKeys
{
    public const string ActiveChunkingConfigurationId = "ActiveChunkingConfigurationId";
}

public enum EmbeddingSpaceRole
{
    Active,
    Warming,
    Retired,
}

// ---- Conversations ---------------------------------------------------------------------------

/// <summary>Creates a conversation owned by the actor.</summary>
public sealed record CreateConversation(SiteRef Site, EntityRef Actor, ConversationKind Kind)
    : SiteWrite<EntityRef>(Site, Actor)
{
    public string Title { get; init; } = "Conversation";

    /// <summary>Null is "all accessible".</summary>
    public ValueList<EntityRef>? ProjectScope { get; init; }
}

/// <summary>
/// Adds a message with its citations, written in the same change (X-8). Each prompt source and
/// each citation records the page or document its source belongs to (X-7). The prompt sources'
/// and citations' roots are purge references of the write (X-2): after such a purge the message
/// is stored with blank quoted text and, after an expunge, redacted.
/// </summary>
public sealed record AddMessage(SiteRef Site, EntityRef Actor, EntityRef Conversation, MessageRole Role, string Content)
    : SiteWrite<EntityRef>(Site, Actor)
{
    /// <summary>For an assistant message: the user message it answers.</summary>
    public EntityRef? InReplyTo { get; init; }

    public ValueList<PromptSource> PromptSources { get; init; } = ValueList<PromptSource>.Empty;

    public ValueList<CitationSpec> Citations { get; init; } = ValueList<CitationSpec>.Empty;

    public MessageOutcome Outcome { get; init; } = MessageOutcome.Complete;

    public EntityRef? ModelProfile { get; init; }
}

/// <summary>A source whose passage entered the prompt, with the page or document it belongs to.</summary>
public sealed record PromptSource(EntityRef Source, EntityRef Root);

/// <summary>A citation as written: the cited chunk (generation and ordinal) and its quoted text.</summary>
public sealed record CitationSpec(EntityRef Source, EntityRef Root, EntityRef Generation, int Ordinal, string QuotedText);

public enum ConversationKind
{
    Documents,
    General,
}

public enum MessageRole
{
    User,
    Assistant,
    System,
}

public enum MessageOutcome
{
    Complete,
    Incomplete,
}

// ---- Purge -----------------------------------------------------------------------------------

/// <summary>
/// An expunge by a System Administrator (X-7), issued at once with a reason: of live or deleted
/// pages, documents and projects; of single revisions, versions and attachments (X-6); of
/// conversations (X-8); or of every conversation of a principal that this site holds (X-8, X-4).
/// A project's expunge issues one expunge per page and document it holds, then the project's own
/// (X-4). The result lists every purge issued, in order. Retention purges are issued by
/// <see cref="RunJob"/> with <see cref="SiteJob.Retention"/>.
/// </summary>
public sealed record Expunge(SiteRef Site, EntityRef Actor, ExpungeTarget Target, string Reason)
    : SiteWrite<ExpungeResult>(Site, Actor);

public abstract record ExpungeTarget
{
    private ExpungeTarget()
    {
    }

    /// <summary>Named entities, by identifier, never by key.</summary>
    public sealed record Entities(ValueList<EntityRef> Targets) : ExpungeTarget;

    /// <summary>Every conversation of a principal held here, optionally by kind and period.</summary>
    public sealed record ConversationsOf(EntityRef Principal) : ExpungeTarget
    {
        public ConversationKind? Kind { get; init; }

        public DateTimeOffset? ActiveFrom { get; init; }

        public DateTimeOffset? ActiveTo { get; init; }
    }

    public static ExpungeTarget Of(params EntityRef[] targets) => new Entities(new ValueList<EntityRef>(targets));
}

/// <summary>The owner's delete of a conversation: a purge, final at once, with no actor recorded (X-8).</summary>
public sealed record DeleteConversation(SiteRef Site, EntityRef Actor, EntityRef Conversation)
    : SiteWrite<Done>(Site, Actor);

/// <summary>The purges an expunge issued, in the order they were applied.</summary>
public sealed record ExpungeResult(ValueList<EntityRef> Purged);
