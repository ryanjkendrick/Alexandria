using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Sites;

// The local writes of the assistant's replicated rows: model profiles, the policies that restrict
// them, conversations and messages as plain rows.

/// <summary>A model profile to create: one exact model identity (R-7: which profile a site offers is not here).</summary>
public sealed record ProfileRequest(string Name, ModelRole Role, ModelBackend Backend, string ModelIdentity, EntityId? EmbeddingSpace, bool IdentityVerified);

/// <summary>A message to add, with its prompt sources and citations, each naming the page or document its source belongs to (X-7).</summary>
public sealed record MessageRequest(EntityId Conversation, MessageRole Role, string Content)
{
    public EntityId? InReplyTo { get; init; }

    public IReadOnlyList<PromptSourceRecord> PromptSources { get; init; } = [];

    public IReadOnlyList<CitationRecord> Citations { get; init; } = [];

    public MessageOutcome Outcome { get; init; } = MessageOutcome.Complete;

    public EntityId? ModelProfile { get; init; }
}

/// <summary>
/// Creates a model profile (replicated; retired, never deleted, R-3). An embedding profile names
/// a space this site holds: a local write that names an entity the site does not hold is refused as
/// invalid (decision 48). A replicated creation naming a space not yet arrived still applies (D-1
/// lists no space), its reference ineffective until the space arrives.
/// </summary>
public sealed class CreateModelProfileWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, ProfileRequest request)
    : LocalWrite<EntityRef>(environment, runTime)
{
    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        request.Name is null || request.ModelIdentity is null
            || (request.EmbeddingSpace is { } space && await reader.Find<EmbeddingSpaceRow>(space, cancellationToken) is null)
            ? WriteRefusal.Invalid
            : null;

    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var profile = new EntityRef(EntityKind.ModelProfile, Environment.NewId());
        await writer.Record(
            profile,
            OperationKind.Create,
            new ModelProfilePayload(request.Name, request.Role, request.Backend, request.ModelIdentity, request.EmbeddingSpace, IsRetired: false, request.IdentityVerified),
            actor);
        return profile;
    }
}

/// <summary>Writes model profile registers: retiring writes <c>IsRetired</c> and keeps the row (R-3).</summary>
public sealed class UpdateModelProfileWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityId profile, FieldValue<bool>? isRetired, FieldValue<bool>? identityVerified)
    : LocalWrite<bool>(environment, runTime)
{
    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        await reader.Find<ModelProfileRow>(profile, cancellationToken) is null ? WriteRefusal.Invalid : null;

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        // An update that sets no field changes nothing and writes nothing: it succeeds with no change
        // (decision 47).
        if (isRetired is null && identityVerified is null)
        {
            return true;
        }

        await writer.Record(
            new EntityRef(EntityKind.ModelProfile, profile), OperationKind.Update, new ModelProfileUpdatePayload(isRetired, identityVerified), actor);
        return true;
    }

    protected override bool ShouldCommit(StampedWriter writer) => writer.Logged.Count != 0;
}

/// <summary>
/// Writes a project's model policy: its creation the first time, keyed by the project (N-2), an
/// update after, either with the registers it was given a value for and no other (R-2); then an
/// administrative audit event. Its allow-list is relation rows (R-8).
/// </summary>
public sealed class SetProjectPolicyWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityId project, FieldValue<bool>? isRestricted, FieldValue<EntityId?>? defaultProfile)
    : LocalWrite<bool>(environment, runTime)
{
    private bool _exists;

    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([new EntityRef(EntityKind.Project, project)]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (await reader.Find<ProjectRow>(project, cancellationToken) is null || await SiteSees.ProjectDeleted(reader, project, cancellationToken)
            || (defaultProfile is { Value: { } profile } && await reader.Find<ModelProfileRow>(profile, cancellationToken) is null))
        {
            return WriteRefusal.Invalid;
        }

        _exists = await reader.Find<ProjectModelPolicyRow>(project, cancellationToken) is not null;
        return null;
    }

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        // A write of the policy that sets no field changes nothing and writes nothing, its audit event
        // included, whether the row is there or not (decisions 47 and 130).
        if (isRestricted is null && defaultProfile is null)
        {
            return true;
        }

        var entity = new EntityRef(EntityKind.ProjectModelPolicy, project);
        var projectRef = new EntityRef(EntityKind.Project, project);

        // The creation lists its project and a default profile it names; an update lists only a
        // default profile it names, the row it updates being required without being listed and its
        // project listed by the creation alone (D-1).
        var dependencies = new List<EntityRef>();
        if (!_exists)
        {
            dependencies.Add(projectRef);
        }

        if (defaultProfile is { Value: { } profile })
        {
            dependencies.Add(new EntityRef(EntityKind.ModelProfile, profile));
        }

        object payload = _exists
            ? new ProjectModelPolicyUpdatePayload(isRestricted, defaultProfile)
            : new ProjectModelPolicyPayload(isRestricted, defaultProfile);
        await writer.Record(entity, _exists ? OperationKind.Update : OperationKind.Create, payload, actor, new ValueSet<EntityRef>(dependencies), belongsTo: [projectRef]);
        await writer.Audit(AuditClass.Administrative, AuditActions.PermissionChanged, actor, entity, new { Policy = project });
        return true;
    }

    protected override bool ShouldCommit(StampedWriter writer) => writer.Logged.Count != 0;
}

/// <summary>Writes a profile's access restriction, keyed by the profile (N-2), then an administrative audit event.</summary>
public sealed class SetProfileAccessWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityId profile, bool isRestricted)
    : LocalWrite<bool>(environment, runTime)
{
    private bool _exists;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (await reader.Find<ModelProfileRow>(profile, cancellationToken) is null)
        {
            return WriteRefusal.Invalid;
        }

        _exists = await reader.Find<ModelProfileAccessRow>(profile, cancellationToken) is not null;
        return null;
    }

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        // The creation lists the profile; an update lists nothing, the row it updates being required
        // without being listed and its profile listed by the creation alone (D-1).
        var entity = new EntityRef(EntityKind.ModelProfileAccess, profile);
        await writer.Record(
            entity,
            _exists ? OperationKind.Update : OperationKind.Create,
            new ModelProfileAccessPayload(isRestricted),
            actor,
            _exists ? null : new ValueSet<EntityRef>([new EntityRef(EntityKind.ModelProfile, profile)]));
        await writer.Audit(AuditClass.Administrative, AuditActions.PermissionChanged, actor, entity, new { Access = profile });
        return true;
    }
}

/// <summary>Creates an empty conversation owned by the actor; each message is a change of its own (X-9).</summary>
public sealed class CreateConversationWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, ConversationKind kind, string title, ValueList<EntityId>? projectScope)
    : LocalWrite<EntityRef>(environment, runTime)
{
    /// <summary>Its project scope names projects this site holds (decision 48).</summary>
    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (title is null)
        {
            return WriteRefusal.Invalid;
        }

        foreach (var project in projectScope ?? ValueList<EntityId>.Empty)
        {
            if (await reader.Find<ProjectRow>(project, cancellationToken) is null)
            {
                return WriteRefusal.Invalid;
            }
        }

        return null;
    }

    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var conversation = new EntityRef(EntityKind.Conversation, Environment.NewId());
        await writer.Record(conversation, OperationKind.Create, new ConversationPayload(actor, kind, title, projectScope), actor);
        return conversation;
    }
}

/// <summary>
/// Adds a message with its citations, written in the same change (X-8). The source of every
/// citation is among the prompt sources (data model). A message waits for its conversation (D-1).
/// </summary>
public sealed class AddMessageWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, MessageRequest request)
    : LocalWrite<EntityRef>(environment, runTime)
{
    /// <summary>
    /// The conversation, the message's scope (X-9). The sources and citations it names are purge
    /// references of the other kind: they change what is stored (X-5) and refuse nothing (X-2).
    /// </summary>
    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([new EntityRef(EntityKind.Conversation, request.Conversation)]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (request.Content is null || await reader.Find<ConversationRow>(request.Conversation, cancellationToken) is null)
        {
            return WriteRefusal.Invalid;
        }

        if (request.InReplyTo is { } question && (await reader.Find<MessageRow>(question, cancellationToken))?.ConversationId != request.Conversation)
        {
            return WriteRefusal.Invalid;
        }

        // Its model profile is one this site holds (decision 48).
        if (request.ModelProfile is { } profile && await reader.Find<ModelProfileRow>(profile, cancellationToken) is null)
        {
            return WriteRefusal.Invalid;
        }

        // Its prompt sources and citations, and the page or document each belongs to, are ones this
        // site holds or has in its purge set (D-1, decision 48): a message may draw on what was purged
        // here, and is then stored redacted or with its quoted text blanked (X-5, X-7). A source
        // whose page or document is in the purge set went with it.
        var named = request.PromptSources.Select(s => (s.Source, s.Root)).Concat(request.Citations.Select(c => (c.Source, c.Root))).Distinct();
        foreach (var (source, root) in named)
        {
            if (await InPurgeSet(reader, root, cancellationToken))
            {
                continue;
            }

            if (!await Holds(reader, root, cancellationToken)
                || (!await Holds(reader, source, cancellationToken) && !await InPurgeSet(reader, source, cancellationToken)))
            {
                return WriteRefusal.Invalid;
            }
        }

        return null;
    }

    private static async Task<bool> InPurgeSet(ISiteReader reader, EntityRef entity, CancellationToken cancellationToken) =>
        await reader.Find<PurgedEntityRow>(entity.Id, cancellationToken) is not null;

    /// <summary>Whether this site holds the row of a source or of the page or document it belongs to; an entity of another kind is neither.</summary>
    private static async Task<bool> Holds(ISiteReader reader, EntityRef entity, CancellationToken cancellationToken)
    {
        var id = entity.Id;
        var kind = entity.Kind;
        return kind == EntityKind.Page ? await reader.Find<PageRow>(id, cancellationToken) is not null
            : kind == EntityKind.Document ? await reader.Find<DocumentRow>(id, cancellationToken) is not null
            : kind == EntityKind.PageRevision ? await reader.Find<PageRevisionRow>(id, cancellationToken) is not null
            : kind == EntityKind.DocumentVersion ? await reader.Find<DocumentVersionRow>(id, cancellationToken) is not null
            : kind == EntityKind.Attachment && await reader.Find<AttachmentRow>(id, cancellationToken) is not null;
    }

    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var message = new EntityRef(EntityKind.Message, Environment.NewId());
        var conversation = new EntityRef(EntityKind.Conversation, request.Conversation);
        var sources = request.PromptSources
            .Concat(request.Citations.Select(c => new PromptSourceRecord(c.Source, c.Root)))
            .Distinct()
            .ToList();
        await writer.Record(
            message,
            OperationKind.Create,
            new MessagePayload(
                request.Conversation,
                request.Role,
                request.Content,
                request.ModelProfile,
                request.InReplyTo,
                request.Outcome,
                new ValueList<PromptSourceRecord>(sources),
                new ValueList<CitationRecord>(request.Citations)),
            actor,
            new ValueSet<EntityRef>([conversation]),
            belongsTo: [conversation]);
        return message;
    }
}
