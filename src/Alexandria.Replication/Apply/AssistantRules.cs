using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using static Alexandria.Replication.Apply.Rule;

namespace Alexandria.Replication.Apply;

/// <summary>
/// The rules of model profiles, the policies that restrict them and their entries, conversations
/// and messages. A conversation's purge is a rule of <see cref="PurgeRules"/>; the redaction of a
/// message is the form its change is stored in (<see cref="PurgeForms"/>), and what a purge does to
/// the messages already held (<see cref="PurgeRule"/>).
/// </summary>
internal static class AssistantRules
{
    public static IEnumerable<ChangeRule> All() =>
    [
        Of<ModelProfilePayload>(EntityKind.ModelProfile, OperationKind.Create, ScopeRow.Empty, CreateProfile),
        Of<ModelProfileUpdatePayload>(EntityKind.ModelProfile, OperationKind.Update, ScopeRow.Empty, UpdateProfile),
        Of<ProjectModelPolicyPayload>(EntityKind.ProjectModelPolicy, OperationKind.Create, ScopeRow.ProjectMembershipOrPolicy, CreateProjectPolicy),
        Of<ProjectModelPolicyUpdatePayload>(EntityKind.ProjectModelPolicy, OperationKind.Update, ScopeRow.ProjectMembershipOrPolicy, UpdateProjectPolicy),
        Relation<ProjectModelPolicyEntryRow, ProjectModelPolicyEntryPayload>(
            EntityKind.ProjectModelPolicyEntry,
            ScopeRow.ProjectMembershipOrPolicy,
            p => p.Created,
            (c, p) => new ProjectModelPolicyEntryRow
            {
                Id = c.EntityId,
                ProjectId = p.ProjectId,
                ProfileId = p.ProfileId,
                IsAllowed = p.IsAllowed,
                UpdatedHlc = c.Hlc,
                OriginHlc = c.Hlc,
                Origin = c.Coordinates,
            },
            r => r.UpdatedHlc,
            (held, written) => held with { IsAllowed = written.IsAllowed, UpdatedHlc = written.UpdatedHlc },
            (held, written) => held with { Origin = written.Origin, OriginHlc = written.OriginHlc }),
        Of<ModelProfileAccessPayload>(EntityKind.ModelProfileAccess, OperationKind.Create, ScopeRow.Empty, WriteProfileAccess),
        Of<ModelProfileAccessPayload>(EntityKind.ModelProfileAccess, OperationKind.Update, ScopeRow.Empty, WriteProfileAccess),
        Relation<ModelProfileAccessEntryRow, ModelProfileAccessEntryPayload>(
            EntityKind.ModelProfileAccessEntry,
            ScopeRow.Empty,
            p => p.Created,
            (c, p) => new ModelProfileAccessEntryRow
            {
                Id = c.EntityId,
                ProfileId = p.ProfileId,
                PrincipalId = p.PrincipalId,
                IsAllowed = p.IsAllowed,
                UpdatedHlc = c.Hlc,
                OriginHlc = c.Hlc,
                Origin = c.Coordinates,
            },
            r => r.UpdatedHlc,
            (held, written) => held with { IsAllowed = written.IsAllowed, UpdatedHlc = written.UpdatedHlc },
            (held, written) => held with { Origin = written.Origin, OriginHlc = written.OriginHlc }),
        Of<ConversationPayload>(EntityKind.Conversation, OperationKind.Create, ScopeRow.ConversationOrMessage, CreateConversation),
        new Rule(EntityKind.Message, OperationKind.Create, ScopeRow.ConversationOrMessage, CanReadMessage, CreateMessage),
    ];

    /// <summary>
    /// A message's payload reads when it is a message's, and its content is absent only in the
    /// redacted form (X-7): a message with no content that is not marked redacted is none this build
    /// knows how to store.
    /// </summary>
    private static bool CanReadMessage(ChangeEnvelope change) =>
        PayloadReader.CanRead<MessagePayload>(change) && Payload<MessagePayload>(change) is var p && (p.IsRedacted || p.Content is not null);

    private static Task<ChangeDisposition> CreateProfile(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<ModelProfilePayload>(change);
        return RowRules.CreateOnce(context, change.EntityId, change, () => new ModelProfileRow
        {
            Id = change.EntityId,
            Name = p.Name,
            Role = p.Role,
            Backend = p.Backend,
            ModelIdentity = p.ModelIdentity,
            EmbeddingSpaceId = p.EmbeddingSpaceId,
            IsRetired = p.IsRetired,
            IdentityVerified = p.IdentityVerified,
            FieldHlcs = IdentityRules.Clocks(change.Hlc, nameof(ModelProfileRow.IsRetired), nameof(ModelProfileRow.IdentityVerified)),
            UpdatedHlc = change.Hlc,
            Origin = change.Coordinates,
        });
    }

    private static Task<ChangeDisposition> UpdateProfile(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<ModelProfileUpdatePayload>(change);
        return RowRules.Update<ModelProfileRow>(context, change.EntityId, change, held =>
        {
            var m = new FieldMerge(held.FieldHlcs, change.Hlc);
            var row = held with
            {
                IsRetired = RowRules.Take(m, nameof(ModelProfileRow.IsRetired), p.IsRetired, held.IsRetired),
                IdentityVerified = RowRules.Take(m, nameof(ModelProfileRow.IdentityVerified), p.IdentityVerified, held.IdentityVerified),
            };
            return (row with { FieldHlcs = m.FieldHlcs, UpdatedHlc = m.Highest }, m.HeldThisWrite);
        });
    }

    /// <summary>
    /// A project's model policy, keyed by its project so that two creations are one row (N-2). A register
    /// the creation was given no value for reads as its default and has no HLC, so that it takes nothing
    /// from the other site's creation (R-2).
    /// </summary>
    private static Task<ChangeDisposition> CreateProjectPolicy(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<ProjectModelPolicyPayload>(change);
        var row = new ProjectModelPolicyRow
        {
            ProjectId = change.EntityId,
            IsRestricted = p.IsRestricted?.Value ?? false,
            DefaultProfileId = p.DefaultProfileId?.Value,
            FieldHlcs = IdentityRules.Clocks(
                change.Hlc,
                (nameof(ProjectModelPolicyRow.IsRestricted), p.IsRestricted is not null),
                (nameof(ProjectModelPolicyRow.DefaultProfileId), p.DefaultProfileId is not null)),
            UpdatedHlc = change.Hlc,
            OriginHlc = change.Hlc,
            Origin = change.Coordinates,
        };
        return RowRules.CreateContested(
            context,
            change.EntityId,
            change,
            row,
            (held, written) => MergePolicy(held, written.OriginHlc, new ProjectModelPolicyUpdatePayload(p.IsRestricted, p.DefaultProfileId)),
            (held, written) => held with { Origin = written.Origin, OriginHlc = written.OriginHlc });
    }

    private static Task<ChangeDisposition> UpdateProjectPolicy(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<ProjectModelPolicyUpdatePayload>(change);
        return RowRules.Update<ProjectModelPolicyRow>(context, change.EntityId, change, held => MergePolicy(held, change.Hlc, p));
    }

    private static (ProjectModelPolicyRow, bool) MergePolicy(ProjectModelPolicyRow held, Hlc hlc, ProjectModelPolicyUpdatePayload p)
    {
        var m = new FieldMerge(held.FieldHlcs, hlc);
        var row = held with
        {
            IsRestricted = RowRules.Take(m, nameof(ProjectModelPolicyRow.IsRestricted), p.IsRestricted, held.IsRestricted),
            DefaultProfileId = RowRules.Take(m, nameof(ProjectModelPolicyRow.DefaultProfileId), p.DefaultProfileId, held.DefaultProfileId),
        };
        return (row with { FieldHlcs = m.FieldHlcs, UpdatedHlc = m.Highest }, m.HeldThisWrite);
    }

    /// <summary>A profile's access restriction: one register, keyed by its profile (N-2).</summary>
    private static async Task<ChangeDisposition> WriteProfileAccess(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<ModelProfileAccessPayload>(change);
        var written = new ModelProfileAccessRow
        {
            ProfileId = change.EntityId,
            IsRestricted = p.IsRestricted,
            UpdatedHlc = change.Hlc,
            OriginHlc = change.Hlc,
            Origin = change.Coordinates,
        };
        static (ModelProfileAccessRow, bool) Merge(ModelProfileAccessRow held, ModelProfileAccessRow written)
        {
            var (takes, same) = FieldMerge.Single(held.UpdatedHlc, written.UpdatedHlc);
            return (takes ? held with { IsRestricted = written.IsRestricted, UpdatedHlc = written.UpdatedHlc } : held, same);
        }

        return change.Operation == OperationKind.Create
            ? await RowRules.CreateContested(context, change.EntityId, change, written, Merge, (held, w) => held with { Origin = w.Origin, OriginHlc = w.OriginHlc })
            : await RowRules.Update<ModelProfileAccessRow>(context, change.EntityId, change, held => Merge(held, written));
    }

    private static Task<ChangeDisposition> CreateConversation(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<ConversationPayload>(change);
        return RowRules.CreateOnce(context, change.EntityId, change, () => new ConversationRow
        {
            Id = change.EntityId,
            OwnerId = p.OwnerId,
            Kind = p.Kind,
            Title = p.Title,
            ProjectScope = p.ProjectScope,
            CreatedAt = change.CreatedAt,
            CreatedHlc = change.Hlc,
            FieldHlcs = IdentityRules.Clocks(change.Hlc, nameof(ConversationRow.Title), nameof(ConversationRow.ProjectScope)),
            UpdatedHlc = change.Hlc,
            Origin = change.Coordinates,
        });
    }

    /// <summary>
    /// A message: immutable history (R-5), with its citations, made at one site. It is created in
    /// the form its change is stored in at this site (<see cref="PurgeForms"/>): with blank quoted
    /// text where a cited source is purged here (X-5), and redacted where its change is in the
    /// redacted form, whether this site's purge set made it so or it was received so (X-7). The
    /// replay of its creation onto the row this site holds leaves the row as it is, but for the one
    /// thing a redacted payload says that no later change can undo: a redaction is taken, never
    /// undone. A replay that redacts the row alters it, and is recorded as applied (D-7); one that
    /// finds the row redacted already, or is not redacted itself, is recorded as replayed. Where the
    /// row is applied redacted, this site keeps when, apart from the change row: the report of a
    /// redaction no expunge accounts for measures its bound from then, not from the receipt of a
    /// change that waited in the buffer first (D-10, K-2; decision 57, the fuzzer's 154).
    /// </summary>
    private static async Task<ChangeDisposition> CreateMessage(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<MessagePayload>(change);
        var row = new MessageRow
        {
            Id = change.EntityId,
            ConversationId = p.ConversationId,
            Role = p.Role,
            Content = p.Content,
            IsRedacted = p.IsRedacted,
            CreatedAt = change.CreatedAt,
            Hlc = change.Hlc,
            AuthorId = change.ActorId,
            ModelProfileId = p.ModelProfileId,
            InReplyToId = p.InReplyToId,
            Outcome = p.Outcome,
            PromptSources = p.PromptSources,
            Citations = p.Citations,
            Origin = change.Coordinates,
        };
        var disposition = await RowRules.CreateOnce(context, change.EntityId, change, () => row);
        if (disposition.Kind == DispositionKind.Replayed && p.IsRedacted
            && await context.Find<MessageRow>(change.EntityId) is { IsRedacted: false } held)
        {
            context.Replace(held.AsRedacted());
            disposition = ChangeDisposition.Applied;
        }

        if (disposition.Kind == DispositionKind.Applied && p.IsRedacted)
        {
            await context.Received(ReceiptKind.RedactedMessage, ReceiptKeys.Message(change.EntityId));
        }

        return disposition;
    }
}
