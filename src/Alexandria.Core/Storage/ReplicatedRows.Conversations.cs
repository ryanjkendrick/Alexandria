namespace Alexandria.Core.Storage;

// The replicated rows of conversations (data model, "Assistant"), as plain rows. A conversation is
// created empty and each message is a change of its own (X-9). Their removal by purge (X-8) and the
// redaction of messages (X-7) arrive with package P0-14.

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

/// <summary><c>Message</c>: immutable (R-5), with its prompt sources and citations.</summary>
public sealed record MessageRow : ReplicatedRow
{
    public required EntityId Id { get; init; }

    public required EntityId ConversationId { get; init; }

    public required MessageRole Role { get; init; }

    public required string Content { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required Hlc Hlc { get; init; }

    public EntityId? AuthorId { get; init; }

    public EntityId? ModelProfileId { get; init; }

    public EntityId? InReplyToId { get; init; }

    public required MessageOutcome Outcome { get; init; }

    public required ValueList<PromptSourceRecord> PromptSources { get; init; }

    public required ValueList<CitationRecord> Citations { get; init; }

    public override EntityRef Entity => new(EntityKind.Message, Id);
}
