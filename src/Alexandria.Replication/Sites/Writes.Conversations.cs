using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Sites;

// The removal of conversations (X-8), which is by purge alone: the owner's delete, an
// administrator's request for every conversation of a principal, and the flag such a request raises
// on a conversation it did not purge, with its dismissal. A conversation has no tombstone, so none of
// these reads a projection or waits for an acknowledgement or an age: each is available while the
// two sites run different rule versions (P-9). An administrator's expunge of named conversations is
// the expunge of named entities (Writes.Purge.cs).

/// <summary>
/// The limits of a request for every conversation of a principal (X-8): the principal, and
/// optionally the kind of conversation and a period. A conversation falls within the period when one
/// of its messages was written in it, by the creation time its origin gave the message; the bounds
/// are included. A request without a period takes conversations with or without messages.
/// </summary>
public sealed record ConversationRequest(EntityId Principal)
{
    public ConversationKind? Kind { get; init; }

    public DateTimeOffset? ActiveFrom { get; init; }

    public DateTimeOffset? ActiveTo { get; init; }
}

/// <summary>
/// The details of a request's administrative audit event (X-8, data model): the principal and the
/// limits, from which every site computes the flags, the typed reason, the one free text (X-9), and
/// the conversations it purged. Identifiers and enumerated values only, besides the reason.
/// </summary>
public sealed record ConversationRequestDetails(
    EntityId Principal,
    ConversationKind? Kind,
    DateTimeOffset? ActiveFrom,
    DateTimeOffset? ActiveTo,
    string Reason,
    ValueList<EntityRef> Purged)
{
    public ConversationRequest Limits => new(Principal) { Kind = Kind, ActiveFrom = ActiveFrom, ActiveTo = ActiveTo };
}

/// <summary>The details of a dismissal's administrative audit event: the conversation and the request whose flag it clears (X-8).</summary>
public sealed record ConversationFlagDismissal(EntityId Conversation, EntityId Request);

/// <summary>A conversation flagged for a further request, with the request's audit event that flags it (X-8).</summary>
public sealed record ConversationFlag(EntityRef Conversation, EntityRef Request);

/// <summary>What one transaction of a request did: the purge of one conversation, or, when it held no more, the request's audit event.</summary>
public sealed record ConversationRequestStep(EntityRef? Purged, EntityRef? Request);

/// <summary>
/// The flag of X-8, computed from rows and audit events alone, so that two sites that hold the same
/// rows raise the same flags, whatever the order in which they arrived. A conversation is flagged for
/// a request when its row is held, so it is not purged; its owner is the request's principal; its
/// <c>CreatedHlc</c> is below the HLC of the request's audit event; it falls within the request's
/// limits; and no dismissal names it with that request. A further request that purges it removes its
/// row, and with it every flag on it.
/// </summary>
internal static class ConversationRequests
{
    /// <summary>Whether a conversation falls within a request's limits (X-8): its kind, and a message written within the period.</summary>
    public static async Task<bool> Holds(ISiteReader reader, ConversationRequest limits, ConversationRow conversation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(conversation);
        if (conversation.OwnerId != limits.Principal || (limits.Kind is { } kind && conversation.Kind != kind))
        {
            return false;
        }

        if (limits.ActiveFrom is null && limits.ActiveTo is null)
        {
            return true;
        }

        return (await reader.MessagesOf(conversation.Id, cancellationToken)).Any(m =>
            (limits.ActiveFrom is not { } from || m.CreatedAt >= from) && (limits.ActiveTo is not { } to || m.CreatedAt <= to));
    }

    /// <summary>The first conversation, in key order, that the site holds within the request's limits; null when it holds none.</summary>
    public static async Task<EntityRef?> NextHeld(ISiteReader reader, ConversationRequest limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(limits);
        foreach (var conversation in await reader.ConversationsOwnedBy(limits.Principal, cancellationToken))
        {
            if (await Holds(reader, limits, conversation, cancellationToken))
            {
                return conversation.Entity;
            }
        }

        return null;
    }

    /// <summary>Every flag raised at this site, in the order of conversations and requests.</summary>
    public static async Task<IReadOnlyList<ConversationFlag>> Flags(ISiteReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var dismissed = await Dismissed(reader, cancellationToken);
        var flags = new List<ConversationFlag>();
        foreach (var request in await reader.AuditEvents(AuditActions.ConversationsOfExpunged, cancellationToken))
        {
            if (DetailsOf(request) is not { } details)
            {
                continue;
            }

            foreach (var conversation in await reader.ConversationsOwnedBy(details.Principal, cancellationToken))
            {
                if (await Raises(reader, request, details, conversation, dismissed, cancellationToken))
                {
                    flags.Add(new ConversationFlag(conversation.Entity, request.Entity));
                }
            }
        }

        return [.. flags.OrderBy(f => f.Conversation).ThenBy(f => f.Request)];
    }

    /// <summary>Whether the request raises a flag on the conversation at this site now.</summary>
    public static async Task<bool> IsFlagged(ISiteReader reader, EntityId conversation, EntityId request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return await reader.Find<AuditEventRow>(request, cancellationToken) is { Action: AuditActions.ConversationsOfExpunged } audit
            && DetailsOf(audit) is { } details
            && await reader.Find<ConversationRow>(conversation, cancellationToken) is { } held
            && await Raises(reader, audit, details, held, await Dismissed(reader, cancellationToken), cancellationToken);
    }

    private static async Task<bool> Raises(
        ISiteReader reader,
        AuditEventRow request,
        ConversationRequestDetails details,
        ConversationRow conversation,
        IReadOnlySet<(EntityId Conversation, EntityId Request)> dismissed,
        CancellationToken cancellationToken) =>
        conversation.CreatedHlc < request.Hlc
        && !dismissed.Contains((conversation.Id, request.Id))
        && await Holds(reader, details.Limits, conversation, cancellationToken);

    private static async Task<IReadOnlySet<(EntityId Conversation, EntityId Request)>> Dismissed(ISiteReader reader, CancellationToken cancellationToken)
    {
        var dismissed = new HashSet<(EntityId Conversation, EntityId Request)>();
        foreach (var dismissal in await reader.AuditEvents(AuditActions.ConversationFlagDismissed, cancellationToken))
        {
            if (Read<ConversationFlagDismissal>(dismissal.Details) is { } named)
            {
                dismissed.Add((named.Conversation, named.Request));
            }
        }

        return dismissed;
    }

    /// <summary>The details of a request's audit event, or null where they cannot be read, so that such an event flags nothing at either site.</summary>
    private static ConversationRequestDetails? DetailsOf(AuditEventRow request) => Read<ConversationRequestDetails>(request.Details);

    private static T? Read<T>(string details)
        where T : class
    {
        try
        {
            return CoreJson.Deserialize<T>(details);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or FormatException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>
/// The owner's delete of a conversation (X-8): a purge, final at once, with no actor recorded, then
/// an activity audit event, in one transaction. It reads no projection and waits for nothing. The
/// conversation must be one this site holds or has purged already, in which case the purge merges
/// (X-1). Whether the actor owns the conversation is a permission, which phase 1A checks.
/// </summary>
public sealed class DeleteConversationWrite(SiteEnvironment environment, Func<RunningTime> runTime, BuildProfile build, EntityId actor, EntityId conversation)
    : LocalWrite<bool>(environment, runTime)
{
    private EntityRef Conversation => new(EntityKind.Conversation, conversation);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        await PurgeTarget.Of(reader, Conversation, cancellationToken) is null ? WriteRefusal.Invalid : null;

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        await writer.RecordPurge(
            Conversation, new PurgePayload(PurgeReason.OwnerDelete, null), null, build.RemovalVersionOf(EntityKind.Conversation), Conversation, null);
        await writer.Audit(AuditClass.Activity, AuditActions.ConversationDeleted, actor, Conversation, new { });
        return true;
    }
}

/// <summary>
/// The check that opens a request for every conversation of a principal, under the exclusion and
/// writing nothing: the site's own refusals and the clock guard first, as for any write; then the
/// principal must be one this site holds, the reason must be given, and a period must not end before
/// it begins. A request refused here keeps nothing.
/// </summary>
internal sealed class ConversationRequestCheck(SiteEnvironment environment, Func<RunningTime> runTime, ConversationRequest request, string reason)
    : LocalWrite<bool>(environment, runTime)
{
    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(reason)
        || (request.ActiveFrom is { } from && request.ActiveTo is { } to && from > to)
        || await reader.Find<PrincipalRow>(request.Principal, cancellationToken) is null
            ? WriteRefusal.Invalid
            : null;

    protected override Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken) => Task.FromResult(true);

    protected override bool ShouldCommit(StampedWriter writer) => false;
}

/// <summary>
/// One transaction of a request for every conversation of a principal (X-8, X-4). Under the
/// exclusion it looks at what the site holds now, as a project's purge does: while it holds a
/// conversation within the request's limits, it purges the first of them, an expunge with the
/// request's reason; once it holds none, it writes the request's administrative audit event, after
/// the purges, so that its HLC is above every conversation it saw. So a conversation created at the
/// issuing site while the request runs is purged by it, and one that arrives afterwards, or is created
/// after its audit event, was not named and stays: flagged where its <c>CreatedHlc</c> is below the
/// request's HLC. With <c>audit only</c>, as when the request was stopped part way, it writes the audit
/// event and nothing else.
/// </summary>
internal sealed class ConversationRequestWrite(
    SiteEnvironment environment,
    Func<RunningTime> runTime,
    BuildProfile build,
    EntityId actor,
    ConversationRequest request,
    string reason,
    IReadOnlyList<EntityRef> purged,
    bool auditOnly)
    : LocalWrite<ConversationRequestStep>(environment, runTime)
{
    private EntityRef? _next;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        _next = auditOnly ? null : await ConversationRequests.NextHeld(reader, request, cancellationToken);
        return null;
    }

    protected override async Task<ConversationRequestStep> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        if (_next is { } conversation)
        {
            await writer.RecordPurge(
                conversation, new PurgePayload(PurgeReason.Expunge, reason), actor, build.RemovalVersionOf(EntityKind.Conversation), conversation, null);
            return new ConversationRequestStep(conversation, null);
        }

        var audit = await writer.Audit(
            AuditClass.Administrative,
            AuditActions.ConversationsOfExpunged,
            actor,
            new EntityRef(EntityKind.Principal, request.Principal),
            new ConversationRequestDetails(request.Principal, request.Kind, request.ActiveFrom, request.ActiveTo, reason, new ValueList<EntityRef>(purged)));
        return new ConversationRequestStep(null, audit);
    }
}

/// <summary>
/// An administrator's dismissal of a conversation's flag for one request (X-8): an administrative
/// audit event naming the conversation and the request, which clears the flag for that request
/// only. Refused as invalid where the flag is not raised for that request at this site now, read
/// under the exclusion.
/// </summary>
internal sealed class DismissConversationFlagWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityId conversation, EntityId request)
    : LocalWrite<EntityRef>(environment, runTime)
{
    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        await ConversationRequests.IsFlagged(reader, conversation, request, cancellationToken) ? null : WriteRefusal.Invalid;

    protected override Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken) =>
        writer.Audit(
            AuditClass.Administrative,
            AuditActions.ConversationFlagDismissed,
            actor,
            new EntityRef(EntityKind.Conversation, conversation),
            new ConversationFlagDismissal(conversation, request));
}
