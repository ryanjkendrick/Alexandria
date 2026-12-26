using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Changes;

// The payloads of the changes this build writes: JSON of the new state, in the form of CoreJson.
// A change carries its coordinates, HLC, creation time, actor, dependencies and, for a revision or
// version, its graph fields on the envelope; a payload holds only the row's own fields. A creation
// carries every field of the row it creates that is no register, and every register it was given a value
// for. A register that the creation of a row another site can create too may leave unwritten (R-2,
// decision 130) is a FieldValue, and null where nobody gave it a value: it has no HLC then. Those are the
// registers of a project's model policy and of a credential, and a directory principal's IsDisabled.
// An update carries the fields it writes, each as a FieldValue, and null for a field it leaves; every
// field a change writes takes its HLC (T-2). No release has written these payloads in another form, so
// nothing here reads one.
// A write to a row with a derived identifier, or one keyed by what it belongs to, says whether it
// created the row at its origin (D-7): by its operation (Create against Update), or for a relation
// row, whose every write is a SetMember, by its Created flag. A payload with a member the reader
// does not know is one this build cannot apply, and waits as unknown until the build changes (D-9).

/// <summary><c>Site.Create</c> and <c>Site.Update</c>: the site row as its site writes it (R-7).</summary>
public sealed record SitePayload(
    string Name,
    DateTimeOffset CreatedAt,
    IncarnationId CurrentIncarnation,
    Hlc CurrentIncarnationHlc,
    ValueMap<IncarnationId, Sequence> RetiredIncarnations,
    ValueSet<EntityId> ServedEmbeddingSpaces);

/// <summary>
/// <c>Principal.Create</c>. A directory principal names its provider, realm and external identifier (N-2),
/// and says that it is disabled only where the directory has it so (R-2); a local one, which no other site
/// creates, always gives the flag.
/// </summary>
public sealed record PrincipalPayload(
    PrincipalKind Kind,
    string DisplayName,
    string? IdentityProvider,
    string? Realm,
    string? ExternalId,
    FieldValue<bool>? IsDisabled);

/// <summary><c>Principal.Update</c>.</summary>
public sealed record PrincipalUpdatePayload(FieldValue<string>? DisplayName, FieldValue<bool>? IsDisabled);

/// <summary><c>LocalCredential.Create</c>, with the registers it was given a value for (R-2); no sign-in name is no value (P-10).</summary>
public sealed record LocalCredentialPayload(
    FieldValue<string>? PasswordHash,
    FieldValue<bool>? IsEnabled,
    FieldValue<bool>? IsBreakGlass,
    FieldValue<bool>? MustChangePassword,
    string? SignInName);

/// <summary><c>LocalCredential.Update</c>, each field a register (R-2); a sign-in name written null gives the name up (P-10).</summary>
public sealed record LocalCredentialUpdatePayload(
    FieldValue<string>? PasswordHash,
    FieldValue<bool>? IsEnabled,
    FieldValue<bool>? IsBreakGlass,
    FieldValue<bool>? MustChangePassword,
    FieldValue<string?>? SignInName);

/// <summary><c>RoleAssignment.SetMember</c>: the register <c>IsRevoked</c>, whose removed value is true (R-3).</summary>
public sealed record RoleAssignmentPayload(PrincipalKind SubjectKind, EntityId SubjectId, SystemRole SystemRole, bool IsRevoked, bool Created);

/// <summary><c>Project.Create</c>.</summary>
public sealed record ProjectPayload(string RequestedKey, string Name, string Description, ProjectVisibility Visibility, bool IsArchived);

/// <summary><c>Project.Update</c>.</summary>
public sealed record ProjectUpdatePayload(
    FieldValue<string>? RequestedKey,
    FieldValue<string>? Name,
    FieldValue<string>? Description,
    FieldValue<ProjectVisibility>? Visibility,
    FieldValue<bool>? IsArchived);

/// <summary><c>ProjectMembership.SetMember</c>: the register <c>Role</c>, whose removed value is <see cref="ProjectRole.None"/>.</summary>
public sealed record ProjectMembershipPayload(EntityId ProjectId, EntityId PrincipalId, ProjectRole Role, bool Created);

/// <summary><c>LocalGroupMembership.SetMember</c>: the register <c>IsMember</c>.</summary>
public sealed record LocalGroupMembershipPayload(EntityId GroupId, EntityId MemberId, bool IsMember, bool Created);

/// <summary><c>AuditEvent.Create</c>. Details hold identifiers and enumerated values only (X-9).</summary>
public sealed record AuditEventPayload(AuditClass Class, SiteId SiteId, string Action, EntityKind? TargetType, EntityId? TargetId, string Details);

/// <summary><c>Page.Create</c>; its first revision is a change of its own (X-9).</summary>
public sealed record PagePayload(EntityId ProjectId, EntityId? RequestedParentId, string Title, string Position);

/// <summary><c>Page.Update</c>: title, position and requested parent within the project (R-2).</summary>
public sealed record PageUpdatePayload(FieldValue<string>? Title, FieldValue<string>? Position, FieldValue<EntityId?>? RequestedParentId);

/// <summary>
/// <c>Page.Move</c> and <c>Document.Move</c>: the <c>ProjectId</c> register, whose coordinates are
/// the move's while it holds the move (N-3), and for a page its requested parent.
/// </summary>
public sealed record MovePayload(EntityId ProjectId, FieldValue<EntityId?>? RequestedParentId);

/// <summary><c>PageRevision.AddRevision</c>: the text and the author's line about it, if any; the page and the edges are on the envelope (D-3).</summary>
public sealed record RevisionPayload(string Markdown, string? Summary);

/// <summary><c>Document.Create</c>; its first version is a change of its own (X-9).</summary>
public sealed record DocumentPayload(EntityId ProjectId, string FolderPath, string Title);

/// <summary><c>Document.Update</c>.</summary>
public sealed record DocumentUpdatePayload(FieldValue<string>? FolderPath, FieldValue<string>? Title);

/// <summary><c>DocumentVersion.AddRevision</c>: the version's blob and file and the uploader's line about it, if any; the document and the edges are on the envelope.</summary>
public sealed record VersionPayload(ContentHash BlobHash, string FileName, string MediaType, long SizeBytes, string? Comment);

/// <summary><c>Attachment.Create</c>.</summary>
public sealed record AttachmentPayload(EntityId PageId, ContentHash BlobHash, string FileName, string MediaType, long SizeBytes);

/// <summary>
/// <c>Page.Delete</c> and <c>Document.Delete</c>: the effective heads the deleting site could see
/// (P-5), which are the change's dependencies (D-1, D-3). The record's HLC, coordinates and creation
/// time are the change's own.
/// </summary>
public sealed record ContentDeletePayload(ValueSet<EntityId> DeletedHeads);

/// <summary>
/// <c>Project.Delete</c>: the deleting site's applied watermark per origin incarnation, and the
/// membership coordinates of the live content of the project it held above them (P-6).
/// </summary>
public sealed record ProjectDeletePayload(ValueMap<OriginStream, Sequence> ObservedWatermarks, ValueSet<Coordinates> ObservedAbove);

/// <summary>
/// <c>Attachment.Delete</c> and every <c>Restore</c>: nothing but the change itself, whose HLC is the
/// value the register takes (P-5, P-6, P-7) and, for a delete, whose coordinates and creation time
/// the register keeps beside it.
/// </summary>
public sealed record LivenessPayload();

/// <summary><c>Label.Create</c>.</summary>
public sealed record LabelPayload(string Name);

/// <summary><c>LabelAssignment.SetMember</c>: the register <c>IsAssigned</c>.</summary>
public sealed record LabelAssignmentPayload(EntityId LabelId, EntityRef Target, bool IsAssigned, bool Created);

/// <summary><c>ModelProfile.Create</c>.</summary>
public sealed record ModelProfilePayload(
    string Name,
    ModelRole Role,
    ModelBackend Backend,
    string ModelIdentity,
    EntityId? EmbeddingSpaceId,
    bool IsRetired,
    bool IdentityVerified);

/// <summary><c>ModelProfile.Update</c>.</summary>
public sealed record ModelProfileUpdatePayload(FieldValue<bool>? IsRetired, FieldValue<bool>? IdentityVerified);

/// <summary><c>ProjectModelPolicy.Create</c>, with the registers it was given a value for (R-2); a default profile given as none is a value.</summary>
public sealed record ProjectModelPolicyPayload(FieldValue<bool>? IsRestricted, FieldValue<EntityId?>? DefaultProfileId);

/// <summary><c>ProjectModelPolicy.Update</c>.</summary>
public sealed record ProjectModelPolicyUpdatePayload(FieldValue<bool>? IsRestricted, FieldValue<EntityId?>? DefaultProfileId);

/// <summary><c>ProjectModelPolicyEntry.SetMember</c>: the register <c>IsAllowed</c>.</summary>
public sealed record ProjectModelPolicyEntryPayload(EntityId ProjectId, EntityId ProfileId, bool IsAllowed, bool Created);

/// <summary><c>ModelProfileAccess.Create</c> and <c>ModelProfileAccess.Update</c>: its one register.</summary>
public sealed record ModelProfileAccessPayload(bool IsRestricted);

/// <summary><c>ModelProfileAccessEntry.SetMember</c>: the register <c>IsAllowed</c>.</summary>
public sealed record ModelProfileAccessEntryPayload(EntityId ProfileId, EntityId PrincipalId, bool IsAllowed, bool Created);

/// <summary><c>Conversation.Create</c>: created empty; each message is a change of its own (X-9).</summary>
public sealed record ConversationPayload(EntityId OwnerId, ConversationKind Kind, string Title, ValueList<EntityId>? ProjectScope);

/// <summary>
/// <c>Message.Create</c>, its citations in its payload (X-8). In the redacted form of X-7
/// <see cref="IsRedacted"/> is set, the content is null and no citation has quoted text, everything
/// else as written; a site that stores the change in that form, or is sent it so, stores the message
/// redacted. A payload whose content is null is in that form or is unreadable.
/// </summary>
public sealed record MessagePayload(
    EntityId ConversationId,
    MessageRole Role,
    string? Content,
    EntityId? ModelProfileId,
    EntityId? InReplyToId,
    MessageOutcome Outcome,
    ValueList<PromptSourceRecord> PromptSources,
    ValueList<CitationRecord> Citations,
    bool IsRedacted = false)
{
    /// <summary>The payload in the redacted form of X-7: no content and no quoted text, everything else kept.</summary>
    public MessagePayload AsRedacted() => this with { Content = null, Citations = Redaction.WithoutQuotedText(Citations), IsRedacted = true };
}

/// <summary><c>Setting.Create</c> and <c>Setting.Update</c>: a global setting's register (R-1).</summary>
public sealed record SettingPayload(string Key, string Value);

/// <summary><c>ChunkingConfiguration.Create</c>: the settings its identifier is derived from (G-2).</summary>
public sealed record ChunkingConfigurationPayload(string Tokenizer, int TargetTokens, int TokenCap, int Overlap);

/// <summary>
/// <c>EmbeddingSpace.Create</c>: the model identity and settings its identifier is derived from, its
/// dimensions, and the probe vectors the creating site computed, which the change's origin names
/// (N-2).
/// </summary>
public sealed record EmbeddingSpacePayload(ModelBackend Backend, string ModelIdentity, string Settings, int Dimensions, ContentHash ProbeVectors);

/// <summary>
/// <c>DerivationGeneration.PublishGeneration</c>: the generation (G-1) with its source and the page
/// or document the source belongs to, its output hash, and its chunks in ordinal order with everything
/// each holds, which the hash is of (<see cref="GenerationOutput"/>). The row and its complete chunk set
/// are written in one transaction (G-1).
/// </summary>
public sealed record GenerationPayload(
    EntityRef Source,
    EntityRef Root,
    int ExtractorVersion,
    int ChunkerVersion,
    EntityId ConfigId,
    ContentHash OutputHash,
    ValueList<ChunkContent> Chunks);

/// <summary>One vector of an embedding set: the chunk by its ordinal, and the vector as opaque bytes.</summary>
public sealed record EmbeddedChunk(int Ordinal, byte[] Vector);

/// <summary>
/// <c>EmbeddingSet.PublishEmbeddings</c>: the vectors of one generation in one space, with the source and
/// the page or document it belongs to, which the set's scope names (X-9), the output hash of the text
/// embedded (D-4), and the generation's key, so that step 5 can rank it (P-8) before its row arrives. The payload carries the vectors; the data model's transport blob is
/// phase 2's.
/// </summary>
public sealed record EmbeddingSetPayload(
    EntityRef Source,
    EntityRef Root,
    EntityId GenerationId,
    EntityId SpaceId,
    int ExtractorVersion,
    int ChunkerVersion,
    EntityId ConfigId,
    ContentHash OutputHash,
    ValueList<EmbeddedChunk> Vectors);

/// <summary>
/// <c>Purge</c> of a project, page, document, revision, version, attachment or conversation (X-1,
/// X-8): why it was purged and, for an expunge, the reason the administrator typed, the one free
/// text an audit trail keeps (X-9). An owner's delete of a conversation has no actor and no reason. Its removal version, its root and, for a revision or version, its stub are on the
/// envelope (D-9, X-6). A purge keeps this payload for as long as its row is in the log (X-2).
/// </summary>
public sealed record PurgePayload(PurgeReason Reason, string? ExpungeReason);
