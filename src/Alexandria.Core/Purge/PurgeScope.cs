namespace Alexandria.Core;

/// <summary>
/// The purge scope of a change (X-9): the purgeable entities it belongs to, carried on the change
/// so that it can be judged after their rows are gone. Only purgeable kinds may appear. Which
/// entities a given change's scope holds is the table of X-9, not a property of this type.
/// </summary>
public sealed record PurgeScope
{
    public PurgeScope(IEnumerable<EntityRef> entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var set = new ValueSet<EntityRef>(entities);
        foreach (var entity in set)
        {
            if (!entity.Kind.IsPurgeable)
            {
                throw new ArgumentException($"{entity.Kind} cannot be in a purge scope (X-9).", nameof(entities));
            }
        }

        Entities = set;
    }

    /// <summary>The scope of a purge, and of every change in the last row of the X-9 table.</summary>
    public static PurgeScope Empty { get; } = new([]);

    public ValueSet<EntityRef> Entities { get; }

    public bool IsEmpty => Entities.Count == 0;

    public bool Contains(EntityRef entity) => Entities.Contains(entity);

    public override string ToString() => Entities.ToString();
}

/// <summary>The rows of the table of X-9, from which each change type takes its purge scope.</summary>
public enum ScopeRow
{
    /// <summary>A project: creation, rename, delete, restore. Scope: the project.</summary>
    Project,

    /// <summary>A membership, a model policy or a policy entry of a project. Scope: the project.</summary>
    ProjectMembershipOrPolicy,

    /// <summary>A page or document: creation, metadata, placement, move, delete, restore. Scope: itself.</summary>
    PageOrDocument,

    /// <summary>A revision or version. Scope: itself and its page or document.</summary>
    RevisionOrVersion,

    /// <summary>An attachment. Scope: itself and its page.</summary>
    Attachment,

    /// <summary>A generation or an embedding set. Scope: the source and its page or document.</summary>
    DerivedData,

    /// <summary>A label assignment. Scope: the page or document it labels.</summary>
    LabelAssignment,

    /// <summary>A conversation, or a message with its citations. Scope: the conversation.</summary>
    ConversationOrMessage,

    /// <summary>A purge. Scope: empty, since a purge is never a no-op.</summary>
    Purge,

    /// <summary>Everything else: audit events, principals, credentials and the rest. Scope: empty.</summary>
    Empty,
}

/// <summary>Why an entity was purged (<c>PurgedEntity.Reason</c>).</summary>
public enum PurgeReason
{
    /// <summary>Issued by the retention job under X-3.</summary>
    Retention,

    /// <summary>Issued at once by a System Administrator (X-7).</summary>
    Expunge,

    /// <summary>A conversation's owner deleting it (X-8). Carries no actor.</summary>
    OwnerDelete,
}

/// <summary>
/// The graph fields a change about a revision or version keeps, including as a stub (X-2, X-6):
/// the owning page or document and the parent and merged-from edges. No rule constrains the edges
/// among themselves, so this type does not: a malformed graph is the applier's to reject and
/// report (D-7), not a constructor's to throw on.
/// </summary>
public sealed record RevisionGraphFields
{
    public RevisionGraphFields(EntityRef owner, EntityId? parent, ValueSet<EntityId> mergedFrom)
    {
        ArgumentNullException.ThrowIfNull(mergedFrom);
        if (owner.Kind != EntityKind.Page && owner.Kind != EntityKind.Document)
        {
            throw new ArgumentException("A revision belongs to a page and a version to a document.", nameof(owner));
        }

        Owner = owner;
        Parent = parent;
        MergedFrom = mergedFrom;
    }

    public EntityRef Owner { get; }

    public EntityId? Parent { get; }

    public ValueSet<EntityId> MergedFrom { get; }
}

/// <summary>
/// The stub a purged revision or version leaves (X-6), and that its <c>Purge</c> change carries:
/// its identifier, owning entity, parent and merged-from edges, HLC and origin coordinates.
/// </summary>
public sealed record RevisionStub
{
    public RevisionStub(EntityRef revision, RevisionGraphFields graph, Hlc hlc, Coordinates origin)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (!revision.Kind.IsRevisionKind)
        {
            throw new ArgumentException("Only a revision or a version leaves a stub (X-6).", nameof(revision));
        }

        var expectedOwner = revision.Kind == EntityKind.PageRevision ? EntityKind.Page : EntityKind.Document;
        if (graph.Owner.Kind != expectedOwner)
        {
            throw new ArgumentException($"A {revision.Kind} belongs to a {expectedOwner}.", nameof(graph));
        }

        if (hlc.Site != origin.Origin || hlc.Incarnation != origin.Incarnation)
        {
            throw new ArgumentException("A revision's HLC was stamped by the incarnation of its coordinates.", nameof(hlc));
        }

        Revision = revision;
        Graph = graph;
        Hlc = hlc;
        Origin = origin;
    }

    public EntityRef Revision { get; }

    public RevisionGraphFields Graph { get; }

    public Hlc Hlc { get; }

    public Coordinates Origin { get; }
}
