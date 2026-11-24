namespace Alexandria.Core;

/// <summary>
/// The <c>Change.EntityType</c>: the kind of row a change concerns. The known kinds are those the
/// purge-scope table of X-9 names. A kind is a name, not a closed enumeration, because a receiver
/// must be able to hold a change of a kind it does not know and buffer it (D-9).
/// </summary>
public readonly record struct EntityKind : IComparable<EntityKind>
{
    public EntityKind(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    public string Name { get; }

    // Purgeable kinds: those that can be in a purge scope or in the purge set (X-1, X-6, X-8, X-9).
    public static EntityKind Project { get; } = new("Project");
    public static EntityKind Page { get; } = new("Page");
    public static EntityKind Document { get; } = new("Document");
    public static EntityKind PageRevision { get; } = new("PageRevision");
    public static EntityKind DocumentVersion { get; } = new("DocumentVersion");
    public static EntityKind Attachment { get; } = new("Attachment");
    public static EntityKind Conversation { get; } = new("Conversation");

    // Kinds whose changes have a non-empty scope without being purgeable themselves (X-9).
    public static EntityKind ProjectMembership { get; } = new("ProjectMembership");
    public static EntityKind ProjectModelPolicy { get; } = new("ProjectModelPolicy");
    public static EntityKind ProjectModelPolicyEntry { get; } = new("ProjectModelPolicyEntry");
    public static EntityKind DerivationGeneration { get; } = new("DerivationGeneration");

    /// <summary>A <c>PublishEmbeddings</c> of one generation in one space (X-9 "an embedding set").</summary>
    public static EntityKind EmbeddingSet { get; } = new("EmbeddingSet");
    public static EntityKind LabelAssignment { get; } = new("LabelAssignment");
    public static EntityKind Message { get; } = new("Message");

    // A purge is not a kind of its own: a Purge change's entity type is the kind of the entity it
    // purges, and its scope is empty (X-9, finding H4).

    // Kinds whose changes have an empty scope (X-9, last row).
    public static EntityKind AuditEvent { get; } = new("AuditEvent");
    public static EntityKind Principal { get; } = new("Principal");
    public static EntityKind LocalCredential { get; } = new("LocalCredential");
    public static EntityKind LocalGroupMembership { get; } = new("LocalGroupMembership");
    public static EntityKind RoleAssignment { get; } = new("RoleAssignment");
    public static EntityKind Label { get; } = new("Label");
    public static EntityKind ModelProfile { get; } = new("ModelProfile");
    public static EntityKind ModelProfileAccess { get; } = new("ModelProfileAccess");
    public static EntityKind ModelProfileAccessEntry { get; } = new("ModelProfileAccessEntry");
    public static EntityKind ChunkingConfiguration { get; } = new("ChunkingConfiguration");
    public static EntityKind EmbeddingSpace { get; } = new("EmbeddingSpace");
    public static EntityKind Site { get; } = new("Site");
    public static EntityKind Setting { get; } = new("Setting");

    // Kinds of rows that no change of their own creates: the chunks of a generation and the vectors
    // of an embedding set, published with their set and sharing its coordinates (N-3). They name
    // rows, and so a removal (K-3); a change of either kind is one this release does not know.
    public static EntityKind Chunk { get; } = new("Chunk");
    public static EntityKind Embedding { get; } = new("Embedding");

    /// <summary>Every kind this release knows, in the order of the X-9 table.</summary>
    public static IReadOnlyList<EntityKind> Known { get; } =
    [
        Project, ProjectMembership, ProjectModelPolicy, ProjectModelPolicyEntry, Page, Document,
        PageRevision, DocumentVersion, Attachment, DerivationGeneration, EmbeddingSet,
        LabelAssignment, Conversation, Message, AuditEvent, Principal,
        LocalCredential, LocalGroupMembership, RoleAssignment, Label, ModelProfile,
        ModelProfileAccess, ModelProfileAccessEntry, ChunkingConfiguration, EmbeddingSpace, Site,
        Setting,
    ];

    /// <summary>The kinds that can be purged and so appear in a purge scope (X-9).</summary>
    public static IReadOnlyList<EntityKind> Purgeable { get; } =
        [Project, Page, Document, PageRevision, DocumentVersion, Attachment, Conversation];

    public bool IsKnown => Known.Contains(this);

    public bool IsPurgeable => Purgeable.Contains(this);

    /// <summary>A revision or a version: the kinds whose purge carries a stub (X-6).</summary>
    public bool IsRevisionKind => this == PageRevision || this == DocumentVersion;

    /// <summary>For a revision or version, the kind that owns it: a page or a document.</summary>
    public EntityKind? OwnerKind =>
        this == PageRevision ? Page : this == DocumentVersion ? Document : null;

    public bool Equals(EntityKind other) => string.Equals(Name, other.Name, StringComparison.Ordinal);

    public override int GetHashCode() => Name is null ? 0 : StringComparer.Ordinal.GetHashCode(Name);

    public int CompareTo(EntityKind other) => string.CompareOrdinal(Name, other.Name);

    public override string ToString() => Name ?? string.Empty;
}

/// <summary>A reference to one replicated row: its kind and its key.</summary>
public readonly record struct EntityRef(EntityKind Kind, EntityId Id) : IComparable<EntityRef>
{
    public int CompareTo(EntityRef other)
    {
        var byKind = Kind.CompareTo(other.Kind);
        return byKind != 0 ? byKind : Id.CompareTo(other.Id);
    }

    public override string ToString() => $"{Kind}:{Id}";
}
