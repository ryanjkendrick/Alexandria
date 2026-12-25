namespace Alexandria.Simulation;

/// <summary>
/// The registers that a creation may leave unwritten (R-2, decision 130), by the data model's names for them, as
/// <c>Unwritten</c> of <see cref="PrincipalView"/>, <see cref="CredentialView"/> and
/// <see cref="ProjectModelPolicyView"/> names them. Such a register has no HLC, at every site alike, in a seeded
/// and in a restored site too. Its view shows the default it reads as, and <c>default(Hlc)</c>, which no write
/// ever has; what the row's <c>UpdatedHlc</c> says is not shown for it.
/// </summary>
public static class UnwrittenRegisters
{
    public const string IsDisabled = "IsDisabled";
    public const string SignInName = "SignInName";
    public const string PasswordHash = "PasswordHash";
    public const string IsEnabled = "IsEnabled";
    public const string IsBreakGlass = "IsBreakGlass";
    public const string MustChangePassword = "MustChangePassword";
    public const string IsRestricted = "IsRestricted";
    public const string DefaultProfileId = "DefaultProfileId";
}

/// <summary>
/// The replicated state of one site: what P-1 says is equal at every site with the same inputs
/// and rule version. <see cref="Registers"/> holds what was written and merged, and is equal
/// across sites even while their rule versions differ (P-9); <see cref="Projections"/> holds what
/// is computed from it. No fact is in both.
/// </summary>
public sealed record ReplicatedState(RegisterState Registers, ProjectionState Projections);

/// <summary>
/// Registers with their HLCs, grow-only sets, revision graphs, immutable history and the purge
/// set, keyed by entity identifier. A purged entity's rows are absent; its purge row is in
/// <see cref="PurgeSet"/>, and a purged revision's stub is in <see cref="Revisions"/> while its page
/// or document is not purged (X-6). Site-local facts are not here (R-7).
/// </summary>
public sealed record RegisterState
{
    public ValueMap<EntityId, ProjectView> Projects { get; init; } = ValueMap<EntityId, ProjectView>.Empty;

    public ValueMap<EntityId, PageView> Pages { get; init; } = ValueMap<EntityId, PageView>.Empty;

    public ValueMap<EntityId, DocumentView> Documents { get; init; } = ValueMap<EntityId, DocumentView>.Empty;

    /// <summary>Page revisions and document versions, stubs included.</summary>
    public ValueMap<EntityId, RevisionView> Revisions { get; init; } = ValueMap<EntityId, RevisionView>.Empty;

    public ValueMap<EntityId, AttachmentView> Attachments { get; init; } = ValueMap<EntityId, AttachmentView>.Empty;

    public ValueMap<EntityId, LabelView> Labels { get; init; } = ValueMap<EntityId, LabelView>.Empty;

    /// <summary>Every relation row of R-3 and R-8.</summary>
    public ValueMap<EntityId, RelationView> Relations { get; init; } = ValueMap<EntityId, RelationView>.Empty;

    public ValueMap<EntityId, PrincipalView> Principals { get; init; } = ValueMap<EntityId, PrincipalView>.Empty;

    /// <summary>Keyed by principal.</summary>
    public ValueMap<EntityId, CredentialView> Credentials { get; init; } = ValueMap<EntityId, CredentialView>.Empty;

    public ValueMap<EntityId, ModelProfileView> ModelProfiles { get; init; } = ValueMap<EntityId, ModelProfileView>.Empty;

    /// <summary>Keyed by project.</summary>
    public ValueMap<EntityId, ProjectModelPolicyView> ProjectModelPolicies { get; init; } =
        ValueMap<EntityId, ProjectModelPolicyView>.Empty;

    /// <summary>Keyed by profile.</summary>
    public ValueMap<EntityId, ModelProfileAccessView> ModelProfileAccess { get; init; } =
        ValueMap<EntityId, ModelProfileAccessView>.Empty;

    public ValueMap<EntityId, ChunkingConfigurationView> ChunkingConfigurations { get; init; } =
        ValueMap<EntityId, ChunkingConfigurationView>.Empty;

    public ValueMap<EntityId, EmbeddingSpaceView> EmbeddingSpaces { get; init; } = ValueMap<EntityId, EmbeddingSpaceView>.Empty;

    /// <summary>Every <c>DerivationGeneration</c> row, kept until its source is purged (G-6).</summary>
    public ValueMap<EntityId, GenerationView> Generations { get; init; } = ValueMap<EntityId, GenerationView>.Empty;

    public ValueMap<EntityId, ConversationView> Conversations { get; init; } = ValueMap<EntityId, ConversationView>.Empty;

    /// <summary>Messages as stored: a redacted message (X-7) is stored redacted, a blanked citation blank (X-5).</summary>
    public ValueMap<EntityId, MessageView> Messages { get; init; } = ValueMap<EntityId, MessageView>.Empty;

    public ValueMap<EntityId, AuditEventView> AuditEvents { get; init; } = ValueMap<EntityId, AuditEventView>.Empty;

    /// <summary>The grow-only purge set (X-1).</summary>
    public ValueMap<EntityId, PurgeRecord> PurgeSet { get; init; } = ValueMap<EntityId, PurgeRecord>.Empty;

    /// <summary>Global settings (R-1).</summary>
    public ValueMap<string, Register<string>> Settings { get; init; } = ValueMap<string, Register<string>>.Empty;

    public ValueMap<SiteId, SiteRowView> SiteRows { get; init; } = ValueMap<SiteId, SiteRowView>.Empty;
}

/// <summary>
/// Every projection the rules define, computed from <see cref="RegisterState"/> (P-1): keys,
/// project liveness and unseen content, the page tree, current revisions, conflict and liveness
/// of pages and documents, attachment liveness, orphaning, and per source the lexically active
/// generation and embeddability. Equal at two sites with equal registers and one rule version.
/// </summary>
public sealed record ProjectionState
{
    public ValueMap<EntityId, ProjectProjection> Projects { get; init; } = ValueMap<EntityId, ProjectProjection>.Empty;

    /// <summary>The page tree (P-2), per page.</summary>
    public ValueMap<EntityId, TreeProjection> Tree { get; init; } = ValueMap<EntityId, TreeProjection>.Empty;

    /// <summary>P-4, P-5 and orphaning (X-2), per page and per document.</summary>
    public ValueMap<EntityId, ContentProjection> Content { get; init; } = ValueMap<EntityId, ContentProjection>.Empty;

    /// <summary>P-7, per attachment: deleted by its own registers or with its page.</summary>
    public ValueMap<EntityId, bool> AttachmentIsDeleted { get; init; } = ValueMap<EntityId, bool>.Empty;

    /// <summary>Per source (revision, version, attachment): P-4 to P-8 and G-5.</summary>
    public ValueMap<EntityId, SourceProjection> Sources { get; init; } = ValueMap<EntityId, SourceProjection>.Empty;
}

/// <summary>
/// P-3 and P-6 for a project. <c>Key</c> is in normalised form; <c>KeyTaken</c> is what the owner
/// is told when the requested key was held by an earlier allocation, and names no holder (P-3).
/// </summary>
public sealed record ProjectProjection(string Key, bool KeyTaken, bool IsDeleted, bool HasUnseenContent);

/// <summary>P-2 for a page: its effective parent (null is the project's root) and whether it is displaced.</summary>
public sealed record TreeProjection(EntityRef? Parent, bool IsDisplaced);

/// <summary>P-4 and P-5 for a page or document, and whether its project is purged (X-2).</summary>
public sealed record ContentProjection(
    ValueSet<EntityId> EffectiveHeads,
    EntityRef? CurrentRevision,
    bool IsInConflict,
    bool IsDeleted,
    bool IsDeleteConflicted,
    bool IsOrphaned);

/// <summary>
/// For one source: whether it is current (P-4; an attachment is its own current source while not
/// deleted, ruling N6) and live (P-5, P-6, P-7), its lexically active generation (P-8), and the
/// spaces it is embeddable in (G-5). Lexical activity is over a current source, live or not: the
/// delete of a page, a document or a project does not change it (decision 55). An attachment is
/// deleted by its own registers or with its page (<see cref="ProjectionState.AttachmentIsDeleted"/>),
/// and is then not current; in a deleted project it stays current and is not live.
/// </summary>
public sealed record SourceProjection(
    EntityRef Source,
    EntityRef Root,
    bool IsCurrent,
    bool IsLive,
    EntityRef? LexicallyActiveGeneration,
    ValueSet<EntityRef> EmbeddableIn);

/// <summary>
/// A delete record of a page or document (P-5): its HLC, the heads it observed, its coordinates
/// and its origin's creation time (ruling M1). Ordered by HLC, then coordinates.
/// </summary>
public sealed record ContentDeleteRecord(Hlc DeletedHlc, ValueSet<EntityId> DeletedHeads, Coordinates Origin, DateTimeOffset CreatedAt)
    : IComparable<ContentDeleteRecord>
{
    public int CompareTo(ContentDeleteRecord? other)
    {
        if (other is null)
        {
            return 1;
        }

        var byHlc = DeletedHlc.CompareTo(other.DeletedHlc);
        return byHlc != 0 ? byHlc : Origin.CompareTo(other.Origin);
    }
}

/// <summary>A delete record of a project (P-6), with its coordinates and creation time (ruling M1).</summary>
public sealed record ProjectDeleteRecord(
    Hlc DeletedHlc,
    ValueMap<OriginStream, Sequence> ObservedWatermarks,
    ValueSet<Coordinates> ObservedAbove,
    Coordinates Origin,
    DateTimeOffset CreatedAt) : IComparable<ProjectDeleteRecord>
{
    public int CompareTo(ProjectDeleteRecord? other)
    {
        if (other is null)
        {
            return 1;
        }

        var byHlc = DeletedHlc.CompareTo(other.DeletedHlc);
        return byHlc != 0 ? byHlc : Origin.CompareTo(other.Origin);
    }
}

/// <summary>The write an attachment's <c>DeletedHlc</c> register holds (P-7), with its coordinates and creation time.</summary>
public sealed record AttachmentDelete(Hlc DeletedHlc, Coordinates Origin, DateTimeOffset CreatedAt);

/// <summary>A project's registers and delete records.</summary>
public sealed record ProjectView(
    EntityRef Project,
    Coordinates Origin,
    Register<string> RequestedKey,
    Register<string> Name,
    Register<ProjectVisibility> Visibility,
    ValueSet<ProjectDeleteRecord> Deletes,
    Hlc? RestoreHlc);

/// <summary>
/// A page's registers with their HLCs (R-2) and delete records. <see cref="ProjectIdOrigin"/> is the
/// coordinates of the write the <c>ProjectId</c> register holds, not of the last write applied (N-3,
/// ruling N5).
/// </summary>
public sealed record PageView(
    EntityRef Page,
    Coordinates Origin,
    Register<EntityRef> ProjectId,
    Coordinates ProjectIdOrigin,
    Register<EntityRef?> RequestedParent,
    Register<string> Title,
    Register<string> Position,
    ValueSet<ContentDeleteRecord> Deletes,
    Hlc? RestoreHlc);

/// <summary>A document's registers and delete records; its heads are versions.</summary>
public sealed record DocumentView(
    EntityRef Document,
    Coordinates Origin,
    Register<EntityRef> ProjectId,
    Coordinates ProjectIdOrigin,
    Register<string> Title,
    Register<string> FolderPath,
    ValueSet<ContentDeleteRecord> Deletes,
    Hlc? RestoreHlc);

/// <summary>
/// A page revision or document version, or its stub (X-6). A stub keeps identity, owner, edges,
/// HLC and coordinates; its content, author and file name are null.
/// </summary>
public sealed record RevisionView(
    EntityRef Revision,
    EntityRef Owner,
    EntityId? Parent,
    ValueSet<EntityId> MergedFrom,
    Hlc Hlc,
    Coordinates Origin,
    bool IsStub)
{
    /// <summary>
    /// The text of a page revision. A document version's view carries no content in phase 0: the
    /// bytes belong to the blob store, which arrives in phase 1A (ruling of P0-17, finding 5).
    /// </summary>
    public string? Content { get; init; }

    public EntityRef? Author { get; init; }

    public string? FileName { get; init; }

    /// <summary>What a person wrote about a page revision; null where nothing was, on a stub and on a document version.</summary>
    public string? Summary { get; init; }

    /// <summary>What a person wrote about a document version; null where nothing was, on a stub and on a page revision.</summary>
    public string? Comment { get; init; }

    /// <summary>The SHA-256 of the file's bytes, which are the write's content as UTF-8; null on a stub and on a page revision.</summary>
    public ContentHash? BlobHash { get; init; }

    /// <summary>The number of the file's bytes; null on a stub and on a page revision.</summary>
    public long? SizeBytes { get; init; }

    /// <summary>The media type the file was given; null on a stub and on a page revision.</summary>
    public string? MediaType { get; init; }
}

/// <summary>An attachment's two registers (P-7): the write each holds.</summary>
public sealed record AttachmentView(EntityRef Attachment, EntityRef Page, Coordinates Origin, AttachmentDelete? Deleted, Hlc? RestoreHlc)
{
    public string? FileName { get; init; }

    /// <summary>The SHA-256 of the file's bytes, which are the write's content as UTF-8.</summary>
    public ContentHash? BlobHash { get; init; }

    /// <summary>The number of the file's bytes.</summary>
    public long? SizeBytes { get; init; }

    /// <summary>The media type the file was given.</summary>
    public string? MediaType { get; init; }
}

public sealed record LabelView(EntityRef Label, string Name, Coordinates Origin);

/// <summary>
/// A relation row (R-3); its kind is <see cref="Row"/>'s. <see cref="Subject"/> is the first thing
/// it relates (project, group, label, subject of a role, project, profile) and <see cref="Object"/>
/// the second (principal, member, target, profile, principal); a role assignment has no object
/// entity and names its <see cref="SystemRole"/> instead. It holds either the role register
/// (<c>ProjectMembership.Role</c>) or the flag register the data model names for its kind
/// (<c>IsMember</c>, <c>IsAssigned</c>, <c>IsRevoked</c>, <c>IsAllowed</c>).
/// </summary>
public sealed record RelationView(EntityRef Row, EntityRef Subject, Coordinates Origin)
{
    public EntityRef? Object { get; init; }

    public SystemRole? SystemRole { get; init; }

    public Register<ProjectRole>? Role { get; init; }

    public Register<bool>? Flag { get; init; }
}

public sealed record PrincipalView(
    EntityRef Principal,
    PrincipalKind Kind,
    Coordinates Origin,
    Register<string> DisplayName,
    Register<bool> IsDisabled)
{
    /// <summary>The registers nobody has written: <see cref="UnwrittenRegisters.IsDisabled"/>, or none.</summary>
    public ValueSet<string> Unwritten { get; init; } = ValueSet<string>.Empty;
}

/// <summary>A local credential's registers (R-2). The hash is shown so that two sites can be compared.</summary>
public sealed record CredentialView(
    EntityRef Principal,
    Register<string> PasswordHash,
    Register<bool> IsEnabled,
    Register<bool> IsBreakGlass,
    Register<bool> MustChangePassword)
{
    /// <summary>
    /// The sign-in name's register (P-10; decision 108); null where the host has no such register yet. A name that
    /// nobody has written is a register with the value null, named in <see cref="Unwritten"/>.
    /// </summary>
    public Register<string?>? SignInName { get; init; }

    /// <summary>The registers nobody has written, by the names of <see cref="UnwrittenRegisters"/>: any of the five.</summary>
    public ValueSet<string> Unwritten { get; init; } = ValueSet<string>.Empty;
}

public sealed record ModelProfileView(
    EntityRef Profile,
    string Name,
    ModelRole Role,
    ModelBackend Backend,
    EntityRef? EmbeddingSpace,
    Register<bool> IsRetired,
    Register<bool> IdentityVerified);

/// <summary>
/// A project's model policy: its registers and the coordinates the row records as its origin. The origin is part
/// of the row (D-7): two sites can create the row (N-2), the creation from the lowest site identifier wins the
/// coordinates (N-3), and a received creation that changes them and nothing else has altered the row and is
/// recorded as applied (ruling of P0-17, finding 70).
/// </summary>
public sealed record ProjectModelPolicyView(EntityRef Project, Register<bool> IsRestricted, Register<EntityRef?> DefaultProfile)
{
    /// <summary>The coordinates the row records as its origin (N-3); the adapter of a product fills it in.</summary>
    public Coordinates Origin { get; init; }

    /// <summary>
    /// The registers nobody has written: <see cref="UnwrittenRegisters.IsRestricted"/>,
    /// <see cref="UnwrittenRegisters.DefaultProfileId"/>, or none.
    /// </summary>
    public ValueSet<string> Unwritten { get; init; } = ValueSet<string>.Empty;
}

public sealed record ModelProfileAccessView(EntityRef Profile, Register<bool> IsRestricted);

public sealed record ChunkingConfigurationView(EntityRef Configuration, ChunkingSettings Settings, Coordinates Origin);

/// <summary>An embedding space and which site's probe vectors it holds (N-2, ruling N4).</summary>
public sealed record EmbeddingSpaceView(EntityRef Space, EmbeddingSpaceSpec Spec, Coordinates Origin, SiteId ProbeSiteId, ContentHash ProbeVectors);

/// <summary>
/// A generation row (G-1): identity, output hash, publisher (G-3, N-3). Whether it has at least
/// one chunk is <see cref="GenerationOutput.HasChunks"/> of its output hash (ruling Q12).
/// </summary>
public sealed record GenerationView(
    EntityRef Generation,
    EntityRef Source,
    int ExtractorVersion,
    int ChunkerVersion,
    EntityRef Configuration,
    ContentHash OutputHash,
    SiteId PublishedBySiteId,
    Coordinates Origin);

/// <summary>A conversation with its title register (one HLC per independent field, ruling M11).</summary>
public sealed record ConversationView(EntityRef Conversation, EntityRef Owner, ConversationKind Kind, Hlc CreatedHlc, Coordinates Origin, Register<string> Title);

/// <summary>
/// A message as stored. A redacted message (X-7) has no content and its citations no quoted text;
/// a citation whose source or root is purged has blank quoted text (X-5) whether or not the message
/// is redacted.
/// </summary>
public sealed record MessageView(
    EntityRef Message,
    EntityRef Conversation,
    MessageRole Role,
    Hlc Hlc,
    Coordinates Origin,
    bool IsRedacted,
    ValueList<PromptSource> PromptSources,
    ValueList<CitationView> Citations)
{
    public string? Content { get; init; }

    public EntityRef? InReplyTo { get; init; }
}

public sealed record CitationView(int Index, EntityRef Source, EntityRef Root, EntityRef Generation, int Ordinal, string QuotedText);

public sealed record AuditEventView(EntityRef AuditEvent, AuditClass Class, string Action, SiteId Site, Hlc Hlc, Coordinates Origin)
{
    /// <summary>The entity the event concerns, by identifier only (X-9).</summary>
    public EntityRef? Target { get; init; }
}

/// <summary>
/// A <c>Site</c> row: the incarnation registers, the retired map (I-3) and the served spaces (G-7).
/// When no candidate remains (I-5), <see cref="CurrentIncarnation"/> goes on showing the
/// incarnation it showed last, which <see cref="RetiredIncarnations"/> holds.
/// </summary>
public sealed record SiteRowView(
    SiteId Site,
    IncarnationId CurrentIncarnation,
    Hlc CurrentIncarnationHlc,
    ValueMap<IncarnationId, Sequence> RetiredIncarnations,
    Register<ValueSet<EntityRef>> ServedEmbeddingSpaces);
