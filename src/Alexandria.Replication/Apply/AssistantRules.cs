using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using static Alexandria.Replication.Apply.Rule;

namespace Alexandria.Replication.Apply;

/// <summary>
/// The rules of model profiles, the policies that restrict them and their entries, conversations
/// and messages. Purges of conversations and the redaction of messages arrive with package P0-14.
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
        Of<MessagePayload>(EntityKind.Message, OperationKind.Create, ScopeRow.ConversationOrMessage, CreateMessage),
    ];

    private static Task<ChangeDisposition> CreateProfile(ApplyContext context, ChangeEnvelope change)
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

    private static Task<ChangeDisposition> UpdateProfile(ApplyContext context, ChangeEnvelope change)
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

    /// <summary>A project's model policy, keyed by its project so that two creations are one row (N-2).</summary>
    private static Task<ChangeDisposition> CreateProjectPolicy(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<ProjectModelPolicyPayload>(change);
        var row = new ProjectModelPolicyRow
        {
            ProjectId = change.EntityId,
            IsRestricted = p.IsRestricted,
            DefaultProfileId = p.DefaultProfileId,
            FieldHlcs = IdentityRules.Clocks(change.Hlc, nameof(ProjectModelPolicyRow.IsRestricted), nameof(ProjectModelPolicyRow.DefaultProfileId)),
            UpdatedHlc = change.Hlc,
            OriginHlc = change.Hlc,
            Origin = change.Coordinates,
        };
        return RowRules.CreateContested(
            context,
            change.EntityId,
            change,
            row,
            (held, written) => MergePolicy(held, written.OriginHlc, new ProjectModelPolicyUpdatePayload(new(written.IsRestricted), new(written.DefaultProfileId))),
            (held, written) => held with { Origin = written.Origin, OriginHlc = written.OriginHlc });
    }

    private static Task<ChangeDisposition> UpdateProjectPolicy(ApplyContext context, ChangeEnvelope change)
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
    private static async Task<ChangeDisposition> WriteProfileAccess(ApplyContext context, ChangeEnvelope change)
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

    private static Task<ChangeDisposition> CreateConversation(ApplyContext context, ChangeEnvelope change)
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

    /// <summary>A message: immutable history (R-5), with its citations, made at one site.</summary>
    private static Task<ChangeDisposition> CreateMessage(ApplyContext context, ChangeEnvelope change)
    {
        var p = Payload<MessagePayload>(change);
        return RowRules.CreateOnce(context, change.EntityId, change, () => new MessageRow
        {
            Id = change.EntityId,
            ConversationId = p.ConversationId,
            Role = p.Role,
            Content = p.Content,
            CreatedAt = change.CreatedAt,
            Hlc = change.Hlc,
            AuthorId = change.ActorId,
            ModelProfileId = p.ModelProfileId,
            InReplyToId = p.InReplyToId,
            Outcome = p.Outcome,
            PromptSources = p.PromptSources,
            Citations = p.Citations,
            Origin = change.Coordinates,
        });
    }
}
