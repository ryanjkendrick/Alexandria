namespace Alexandria.Simulation;

/// <summary>
/// The replicated state of one site, keyed by entity identifier: what P-1 says is equal at every
/// site with the same inputs and rule version. A purged entity's rows are absent; its purge row is
/// in <see cref="PurgeSet"/>, and a purged revision's stub is in <see cref="Revisions"/>.
/// Site-local facts are not here (R-7): see <see cref="DerivedDataState"/> and <see cref="ReplicationState"/>.
/// </summary>
public sealed record ReplicatedState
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

    /// <summary>Per source (revision, version, attachment): the projections of P-4 to P-8 and G-5.</summary>
    public ValueMap<EntityId, SourceView> Sources { get; init; } = ValueMap<EntityId, SourceView>.Empty;

    public ValueMap<EntityId, ConversationView> Conversations { get; init; } = ValueMap<EntityId, ConversationView>.Empty;

    public ValueMap<EntityId, MessageView> Messages { get; init; } = ValueMap<EntityId, MessageView>.Empty;

    public ValueMap<EntityId, AuditEventView> AuditEvents { get; init; } = ValueMap<EntityId, AuditEventView>.Empty;

    /// <summary>The grow-only purge set (X-1).</summary>
    public ValueMap<EntityId, PurgeRecord> PurgeSet { get; init; } = ValueMap<EntityId, PurgeRecord>.Empty;

    /// <summary>Global settings (R-1).</summary>
    public ValueMap<string, Register<string>> Settings { get; init; } = ValueMap<string, Register<string>>.Empty;

    public ValueMap<SiteId, SiteRowView> SiteRows { get; init; } = ValueMap<SiteId, SiteRowView>.Empty;
}

/// <summary>A project: its registers, its delete records, and the projections of P-3 and P-6.</summary>
public sealed record ProjectView(
    EntityRef Project,
    Coordinates Origin,
    Register<string> RequestedKey,
    Register<string> Name,
    Register<ProjectVisibility> Visibility,
    ValueSet<ProjectDeleteRecord> Deletes,
    Hlc? RestoreHlc)
{
    /// <summary>P-3, in normalised form.</summary>
    public required string Key { get; init; }

    /// <summary>P-6.</summary>
    public required bool IsDeleted { get; init; }

    /// <summary>P-6.</summary>
    public required bool HasUnseenContent { get; init; }
}

/// <summary>One element of a project's <c>Deletes</c> set (P-6).</summary>
public sealed record ProjectDeleteRecord(
    Hlc DeletedHlc,
    ValueMap<OriginStream, Sequence> ObservedWatermarks,
    ValueSet<Coordinates> ObservedAbove) : IComparable<ProjectDeleteRecord>
{
    public int CompareTo(ProjectDeleteRecord? other) => other is null ? 1 : DeletedHlc.CompareTo(other.DeletedHlc);
}

/// <summary>One element of a page's or document's <c>Deletes</c> set (P-5).</summary>
public sealed record ContentDeleteRecord(Hlc DeletedHlc, ValueSet<EntityId> DeletedHeads) : IComparable<ContentDeleteRecord>
{
    public int CompareTo(ContentDeleteRecord? other) => other is null ? 1 : DeletedHlc.CompareTo(other.DeletedHlc);
}

/// <summary>
/// A page: registers with their HLCs (R-2), the coordinates of the change that last wrote its
/// <c>ProjectId</c> (N-3), its delete records, and the projections of P-2, P-4 and P-5.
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
    Hlc? RestoreHlc)
{
    /// <summary>P-2: the effective parent; null is the project's root.</summary>
    public required EntityRef? Parent { get; init; }

    /// <summary>P-2: placed at the root by an ineffective parent or the cycle rule.</summary>
    public required bool IsDisplaced { get; init; }

    public required ContentProjection Content { get; init; }
}

/// <summary>A document: like a page, without the tree.</summary>
public sealed record DocumentView(
    EntityRef Document,
    Coordinates Origin,
    Register<EntityRef> ProjectId,
    Coordinates ProjectIdOrigin,
    Register<string> Title,
    Register<string> FolderPath,
    ValueSet<ContentDeleteRecord> Deletes,
    Hlc? RestoreHlc)
{
    public required ContentProjection Content { get; init; }
}

/// <summary>The projections of P-4 and P-5 for a page or document, and orphaning (X-2).</summary>
public sealed record ContentProjection(
    ValueSet<EntityId> EffectiveHeads,
    EntityRef? CurrentRevision,
    bool IsInConflict,
    bool IsDeleted,
    bool IsDeleteConflicted,
    bool IsOrphaned);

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
    public string? Content { get; init; }

    public EntityRef? Author { get; init; }

    public string? FileName { get; init; }
}

/// <summary>An attachment: its two registers and the liveness of P-7, which includes its page's.</summary>
public sealed record AttachmentView(EntityRef Attachment, EntityRef Page, Coordinates Origin, Hlc? DeletedHlc, Hlc? RestoreHlc)
{
    public string? FileName { get; init; }

    public required bool IsDeleted { get; init; }
}

public sealed record LabelView(EntityRef Label, string Name, Coordinates Origin);

/// <summary>
/// A relation row (R-3): its kind is <see cref="Row"/>'s, it relates <see cref="Subject"/> to
/// <see cref="Object"/>, and holds either a role register (<c>ProjectMembership.Role</c>) or the
/// flag register the data model names for its kind (<c>IsMember</c>, <c>IsAssigned</c>,
/// <c>IsRevoked</c>, <c>IsAllowed</c>).
/// </summary>
public sealed record RelationView(EntityRef Row, EntityRef Subject, EntityRef Object, Coordinates Origin)
{
    public Register<ProjectRole>? Role { get; init; }

    public Register<bool>? Flag { get; init; }

    /// <summary>For a role assignment: the role.</summary>
    public SystemRole? SystemRole { get; init; }
}

public sealed record PrincipalView(
    EntityRef Principal,
    PrincipalKind Kind,
    Coordinates Origin,
    Register<string> DisplayName,
    Register<bool> IsDisabled);

/// <summary>A local credential's registers (R-2). The hash is shown so that two sites can be compared.</summary>
public sealed record CredentialView(
    EntityRef Principal,
    Register<string> PasswordHash,
    Register<bool> IsEnabled,
    Register<bool> IsBreakGlass,
    Register<bool> MustChangePassword);

public sealed record ModelProfileView(
    EntityRef Profile,
    string Name,
    ModelRole Role,
    ModelBackend Backend,
    EntityRef? EmbeddingSpace,
    Register<bool> IsRetired,
    Register<bool> IdentityVerified);

public sealed record ProjectModelPolicyView(EntityRef Project, Register<bool> IsRestricted, Register<EntityRef?> DefaultProfile);

public sealed record ModelProfileAccessView(EntityRef Profile, Register<bool> IsRestricted);

public sealed record ChunkingConfigurationView(EntityRef Configuration, ChunkingSettings Settings, Coordinates Origin);

/// <summary>An embedding space and which site's probe vectors it holds (N-2).</summary>
public sealed record EmbeddingSpaceView(EntityRef Space, EmbeddingSpaceSpec Spec, Coordinates Origin, SiteId ProbeSiteId, ContentHash ProbeVectors);

/// <summary>
/// A generation row (G-1): identity, output hash, publisher (G-3, N-3), and whether it has at
/// least one chunk, which G-5 reads at every site whatever chunks that site still keeps. It is a
/// flag and not a count (R-6); where it is stored is a data-model question (see the coverage file).
/// </summary>
public sealed record GenerationView(
    EntityRef Generation,
    EntityRef Source,
    int ExtractorVersion,
    int ChunkerVersion,
    EntityRef Configuration,
    ContentHash OutputHash,
    SiteId PublishedBySiteId,
    bool HasChunks,
    Coordinates Origin);

/// <summary>
/// The projections for one source: whether it is current (P-4) and live (P-5, P-6, P-7), its
/// lexically active generation (P-8), and the spaces it is embeddable in (G-5).
/// </summary>
public sealed record SourceView(
    EntityRef Source,
    EntityRef Root,
    bool IsCurrent,
    bool IsLive,
    EntityRef? LexicallyActiveGeneration,
    ValueSet<EntityRef> EmbeddableIn);

public sealed record ConversationView(EntityRef Conversation, EntityRef Owner, ConversationKind Kind, Coordinates Origin, Register<string> Title);

/// <summary>
/// A message. A redacted message (X-7) has no content and its citations no quoted text; a citation
/// whose source or root is purged has blank quoted text (X-5).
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
    public EntityRef? Target { get; init; }
}

/// <summary>A <c>Site</c> row: the incarnation registers, the retired map (I-3) and the served spaces (G-7).</summary>
public sealed record SiteRowView(
    SiteId Site,
    IncarnationId CurrentIncarnation,
    Hlc CurrentIncarnationHlc,
    ValueMap<IncarnationId, Sequence> RetiredIncarnations,
    Register<ValueSet<EntityRef>> ServedEmbeddingSpaces);
