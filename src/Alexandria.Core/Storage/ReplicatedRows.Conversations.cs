namespace Alexandria.Core.Storage;

// The replicated rows of conversations (data model, "Assistant"), as plain rows. A conversation is
// created empty and each message is a change of its own (X-9). A conversation leaves only by its
// purge, with its messages and their citations (X-8); a message that drew on an expunged source is
// stored redacted (X-7).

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

/// <summary>
/// <c>Conversation</c>: private to its owner. Each independent field is a register with its own HLC
/// (R-2). <see cref="ProjectScope"/> is a single list register by choice (R-8): only the owner
/// writes it and it can only narrow what the owner may already read; null is "all accessible".
/// <see cref="Kind"/> is set at creation and never written again.
/// </summary>
public sealed record ConversationRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required EntityId OwnerId { get; init; }

    public required ConversationKind Kind { get; init; }

    public required string Title { get; init; }

    public ValueList<EntityId>? ProjectScope { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required Hlc CreatedHlc { get; init; }

    public required ValueMap<string, Hlc> FieldHlcs { get; init; }

    public required Hlc UpdatedHlc { get; init; }

    public override EntityRef Entity => new(EntityKind.Conversation, Id);
}

/// <summary>A source whose passage entered a prompt, with the page or document it belongs to (X-7).</summary>
public sealed record PromptSourceRecord(EntityRef Source, EntityRef Root);

/// <summary>A citation of a message, written in the change of its message (X-8).</summary>
public sealed record CitationRecord(int Index, EntityRef Source, EntityRef Root, EntityRef Generation, int Ordinal, string QuotedText);

/// <summary>
/// <c>Message</c>: immutable (R-5), with its prompt sources and citations, except as a purge
/// defines: a citation whose source or root is purged loses its quoted text (X-5), and a message
/// with a prompt source that is an expunged entity, or belongs to one, is <see cref="IsRedacted"/>:
/// no content and no quoted text, everything else kept (X-7). Redaction only ever goes one way.
/// </summary>
public sealed record MessageRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required EntityId ConversationId { get; init; }

    public required MessageRole Role { get; init; }

    /// <summary>The message's text; null exactly when it is redacted (X-7).</summary>
    public string? Content { get; init; }

    /// <summary>Redacted by an expunge of a source it drew on (X-7): its content and quoted text are gone.</summary>
    public bool IsRedacted { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required Hlc Hlc { get; init; }

    public EntityId? AuthorId { get; init; }

    public EntityId? ModelProfileId { get; init; }

    public EntityId? InReplyToId { get; init; }

    public required MessageOutcome Outcome { get; init; }

    public required ValueList<PromptSourceRecord> PromptSources { get; init; }

    public required ValueList<CitationRecord> Citations { get; init; }

    public override EntityRef Entity => new(EntityKind.Message, Id);

    /// <summary>The message as X-7 redacts it: no content, no quoted text in any citation, everything else kept.</summary>
    public MessageRow AsRedacted() => this with { Content = null, IsRedacted = true, Citations = Redaction.WithoutQuotedText(Citations) };
}

/// <summary>
/// The redaction of X-7 as a function of a message and the purge set: a message is redacted when one
/// of its prompt sources is an entity whose purge row carries the expunged flag, or belongs to one,
/// which each prompt source records by naming the page or document its source belongs to, so that
/// it can be judged after the source's rows are gone.
/// </summary>
public static class Redaction
{
    /// <summary>Whether some prompt source is the entity or belongs to it (X-7).</summary>
    public static bool DrawsOn(IEnumerable<PromptSourceRecord> sources, EntityRef entity)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return sources.Any(s => s.Source == entity || s.Root == entity);
    }

    /// <summary>Whether some prompt source, or the page or document it belongs to, is <paramref name="expunged"/> (X-7).</summary>
    public static bool DrawsOnAny(IEnumerable<PromptSourceRecord> sources, Func<EntityRef, bool> expunged)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(expunged);
        return sources.Any(s => expunged(s.Source) || expunged(s.Root));
    }

    /// <summary>The citations with every quoted text removed, everything else kept.</summary>
    public static ValueList<CitationRecord> WithoutQuotedText(ValueList<CitationRecord> citations)
    {
        ArgumentNullException.ThrowIfNull(citations);
        return new ValueList<CitationRecord>(citations.Select(c => c.QuotedText.Length == 0 ? c : c with { QuotedText = string.Empty }));
    }
}
