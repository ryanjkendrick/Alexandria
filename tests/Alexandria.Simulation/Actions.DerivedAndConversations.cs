using ChunkContent = Alexandria.Core.Storage.ChunkContent;

namespace Alexandria.Simulation;

// ---- Derived data ----------------------------------------------------------------------------

/// <summary>
/// Creates a chunking configuration; its identifier is derived from its settings (G-2, N-2).
/// Logs: <c>ChunkingConfiguration.Create</c>.
/// </summary>
public sealed record CreateChunkingConfiguration(SiteRef Site, EntityRef Actor, ChunkingSettings Settings)
    : SiteWrite<EntityRef>(Site, Actor);

/// <summary>
/// Creates an embedding space; its identifier is derived from the model identity and settings
/// (N-2). The creating site computes probe vectors of its own, distinct per site, so that which
/// site's probes were kept is observable (N-2, ruling N4).
/// Logs: <c>EmbeddingSpace.Create</c>.
/// </summary>
public sealed record CreateEmbeddingSpace(SiteRef Site, EntityRef Actor, EmbeddingSpaceSpec Space)
    : SiteWrite<EntityRef>(Site, Actor);

/// <summary>
/// Writes a global setting register (R-1), such as <see cref="SettingKeys.ActiveChunkingConfigurationId"/>
/// (G-2).
/// Logs: <c>Setting.Create</c> the first time, <c>Setting.Update</c> after.
/// </summary>
public sealed record SetGlobalSetting(SiteRef Site, EntityRef Actor, string Key, string Value)
    : SiteWrite<Done>(Site, Actor);

/// <summary>
/// Sets the role a space has at this site and the exact profile this site runs for it
/// (<c>SiteEmbeddingSpaceState</c>, site-local): warming, active (a cut-over) or retired. Writes the
/// site's own <c>Site.ServedEmbeddingSpaces</c> in the same transaction (R-7, G-7). A new or seeded
/// site serves no space until this is done; a restored site serves what its backup says it served
/// (G-6; ruling of P0-17, finding 48). The change to the site's own row carries no actor.
/// Logs: <c>Site.Update</c>; then, for a cut-over or a retirement, an administrative audit event
/// (<see cref="AuditActions.EmbeddingRoleChanged"/>).
/// </summary>
public sealed record SetEmbeddingRole(SiteRef Site, EntityRef Actor, EntityRef Space, EntityRef Profile, EmbeddingSpaceRole Role)
    : SiteWrite<Done>(Site, Actor);

/// <summary>
/// Publishes a derivation generation of a source (a page revision, document version or
/// attachment) as this site's ingestion would (<c>PublishGeneration</c>). The source's page or
/// document, <paramref name="Root"/>, is named so that the write can be refused as purged once the
/// rows are gone (X-2). It is the page or document the source belongs to: a call that names another
/// is refused as invalid (decision 84). The generation identifier is derived from source,
/// tool-chain versions and
/// configuration (G-1), and the output hash from <paramref name="Chunks"/>, which stand in for the
/// extractor's output so that a test can make two sites derive different texts (G-3). Where the
/// generation row already exists: at the origin site of the source, its derivation publishes and
/// replaces a row another site published (G-3, ruling R2); elsewhere it is a re-derivation (G-8),
/// which stores the chunks only under the recorded hash and publishes nothing.
/// <see cref="GenerationPublished.ChunksStored"/> says whether chunks were stored, and the
/// outcome's changes whether it published. <see cref="GenerationPublished.OutputHash"/> is the hash
/// of the text this call derived: where the row records another, <c>ChunksStored</c> is false and
/// the caller can see that the two differ (decision 56, finding 143).
/// Logs: <c>DerivationGeneration.PublishGeneration</c>, with its chunks, when this site publishes.
/// </summary>
public sealed record PublishGeneration(
    SiteRef Site,
    EntityRef Actor,
    EntityRef Source,
    EntityRef Root,
    int ExtractorVersion,
    int ChunkerVersion,
    EntityRef Configuration,
    ValueList<string> Chunks) : SiteWrite<GenerationPublished>(Site, Actor);

/// <summary>
/// <see cref="PublishGeneration"/> with everything a chunk holds (decision 109): its text, its heading trail,
/// its location (the scheme's version, and at each end a page, a block and an offset) and its count of tokens.
/// In all else it is that action, and publishing the chunks that its texts stand for
/// (<see cref="ChunkContent.OfText"/>) is the same write. A chunk that has not the form of G-3 (a page below 1, or
/// a negative offset, token count or scheme version), whatever its scheme, is refused as invalid, and so is one
/// with a text, a heading or a block that R-9 refuses; nothing is stored then.
/// Logs: as <see cref="PublishGeneration"/>.
/// </summary>
public sealed record PublishChunks(
    SiteRef Site,
    EntityRef Actor,
    EntityRef Source,
    EntityRef Root,
    int ExtractorVersion,
    int ChunkerVersion,
    EntityRef Configuration,
    ValueList<ChunkContent> Chunks) : SiteWrite<GenerationPublished>(Site, Actor);

/// <summary>
/// Publishes an embedding set of one generation in one space as this site's embedding job would
/// (<c>PublishEmbeddings</c>). It names the generation's source and the source's page or document,
/// so that it can be refused as purged once the rows are gone (X-2, X-9; finding N-H1). It carries
/// the output hash of the text it embedded: by default the
/// hash of the chunks this site holds for the generation; a test may name another to stand for a
/// set computed before the site learned its text lost (G-3, D-4). Such a set writes no vector here,
/// whoever published the row, and is refused as invalid as below (finding 140). Vectors are generated from
/// <see cref="VectorSeed"/>, so two sites' sets for one chunk differ. It is what the site's embedding
/// job would do, and the job embeds only in a space the site serves, active or warming (G-6): into
/// any other space it is refused as invalid (ruling of P0-17, finding 68). It is refused as invalid too
/// when it would write no vector, whatever the reason: the vectors are already held (the same generation,
/// space and output hash, held vectors that this set would not replace under G-4: the origin's own set over
/// a received one replaces it and is committed; decision 58, finding n33), the source is not embeddable in the space (not current, not live, orphaned, its
/// project's policy forbids the space: G-5), or D-4's judgement would discard the set (D-4; findings 85
/// and 104). So is a set that every receiver would reject, or that would wait here: one that names another page or
/// document than its source has, a generation of another source, or a generation whose row this site does not
/// hold (D-7, D-1, decision 140). It is refused as invalid where the site may not compute the vectors, though the source is
/// embeddable in the space through another profile: the profile the site runs for the space is retired,
/// or the project's policy does not allow it (for a restricted project, an unverified identity or no
/// entry allowing it) (G-5, decision 77).
/// Logs: <c>EmbeddingSet.PublishEmbeddings</c>.
/// </summary>
public sealed record PublishEmbeddings(
    SiteRef Site, EntityRef Actor, EntityRef Source, EntityRef Root, EntityRef Generation, EntityRef Space)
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

/// <summary>
/// Creates an empty conversation owned by the actor; each message is a change of its own (ruling D7).
/// Logs: <c>Conversation.Create</c>.
/// </summary>
public sealed record CreateConversation(SiteRef Site, EntityRef Actor, ConversationKind Kind)
    : SiteWrite<EntityRef>(Site, Actor)
{
    public string Title { get; init; } = "Conversation";

    /// <summary>Null is "all accessible".</summary>
    public ValueList<EntityRef>? ProjectScope { get; init; }
}

/// <summary>
/// Adds a message with its citations, written in the same change (X-8). Each prompt source and
/// each citation records the page or document its source belongs to (X-7). The source of every
/// citation is added to the prompt sources, as the data model requires (finding N-M5), so a test
/// that gives citations only gets redaction by them under X-7. The prompt sources' and citations'
/// roots are purge references of the write (X-2): after such a purge the message is stored with
/// blank quoted text and, after an expunge, redacted.
/// Logs: <c>Message.Create</c>, its citations in its payload.
/// </summary>
public sealed record AddMessage(SiteRef Site, EntityRef Actor, EntityRef Conversation, MessageRole Role, string Content)
    : SiteWrite<EntityRef>(Site, Actor)
{
    /// <summary>
    /// For an assistant message: the user message it answers. A message of the same conversation: a local write that names, as the message it answers, a message the
    /// site holds in another conversation is refused as invalid (D-1, decision 76); nothing is checked of the two messages' roles.
    /// </summary>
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
/// (X-4): the pages it holds, then the documents, each kind in ascending order of identifier, then the
/// project (ruling of P0-17, finding 75). An expunge of several entities issues its purges in three
/// classes (X-7): first every named entity that is not a page, a document or a project, then the
/// pages and documents, then the projects, each class in the order named; an entity named twice is
/// purged once. Every named entity has a purge of its own: a page named with its project is purged
/// as named and not again as the project's content. The result lists every purge issued, in order. Retention purges are issued by
/// <see cref="RunJob"/> with <see cref="SiteJob.Retention"/>.
/// Logs, each in a transaction of its own (X-4): for named entities, one purge per entity, a
/// project's pages and documents before the project, then an administrative audit event
/// (<see cref="AuditActions.Expunge"/>) with the reason. The event targets the entity named when
/// the action names one; when it names several it has no single target, and its details list them
/// with the purges (ruling of P0-17, finding 37); for a principal's conversations, one purge
/// per conversation held, then, after them, the request's administrative audit event
/// (<see cref="AuditActions.ConversationsOfExpunged"/>), whose HLC the flag of X-8 compares with.
/// A purge's entity type is the purged kind (finding H4).
/// An expunge whose reason is empty or blank carries none, and is refused as invalid at its check,
/// keeping nothing (X-7, decision 73). So is an expunge of named entities that names none: it has
/// nothing to purge, and logs neither a purge nor an audit event (X-7, decision 74). So is an
/// expunge of an attachment of which this site holds only the purge row, as one seeded after the
/// purge: the row does not name the attachment's page, and the site never held it (X-6, decision 78).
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

    /// <summary>
    /// Every conversation of a principal held here, optionally by kind and period. The request looks
    /// again after each purge until it finds none, so that one created at the issuing site while its
    /// purges ran is purged with the rest (X-8, decision 73). A request whose period ends before it
    /// begins is refused as invalid at its check, keeping nothing (X-8, decision 73).
    /// </summary>
    public sealed record ConversationsOf(EntityRef Principal) : ExpungeTarget
    {
        public ConversationKind? Kind { get; init; }

        public DateTimeOffset? ActiveFrom { get; init; }

        public DateTimeOffset? ActiveTo { get; init; }
    }

    public static ExpungeTarget Of(params EntityRef[] targets) => new Entities(new ValueList<EntityRef>(targets));
}

/// <summary>
/// The owner's delete of a conversation: a purge, final at once, with no actor recorded (X-8).
/// Logs: <c>Conversation.Purge</c>, then an activity audit event (<see cref="AuditActions.ConversationDeleted"/>).
/// </summary>
public sealed record DeleteConversation(SiteRef Site, EntityRef Actor, EntityRef Conversation)
    : SiteWrite<Done>(Site, Actor);

/// <summary>
/// An administrator's dismissal of a conversation's flag for one request (X-8, ruling D5): it names
/// the conversation and the request's audit event, and clears the flag for that request only. A
/// dismissal of a flag that is not raised for that request is refused as invalid.
/// Logs: an administrative audit event (<see cref="AuditActions.ConversationFlagDismissed"/>).
/// </summary>
public sealed record DismissConversationFlag(SiteRef Site, EntityRef Actor, EntityRef Conversation, EntityRef Request)
    : SiteWrite<Done>(Site, Actor);

/// <summary>The purges an expunge issued, in the order they were applied.</summary>
public sealed record ExpungeResult(ValueList<EntityRef> Purged);
