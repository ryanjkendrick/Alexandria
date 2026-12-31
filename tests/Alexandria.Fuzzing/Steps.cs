using System.Text.Json;
using System.Text.Json.Serialization;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

// A history is data: a list of steps, each a value that names what it acts on symbolically, so
// that one history runs against the product and against the reference model, whose identifiers
// differ, and so that it can be printed, saved, replayed, edited and shrunk. Every step carries
// its own Id; a step that creates something names its symbols itself, and a step that names a
// symbol no earlier step produced (in this run) is skipped as unresolved, the same in every world.
//
// Sites are named "A" or "B" (the newest instance of that site) or "A#2" (one instance). Change
// symbols are "c<step>.<index>": the index-th change the write of that step logged.

/// <summary>One step of a history.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "op")]
[JsonDerivedType(typeof(CreateProjectStep), "CreateProject")]
[JsonDerivedType(typeof(UpdateProjectStep), "UpdateProject")]
[JsonDerivedType(typeof(CreatePageStep), "CreatePage")]
[JsonDerivedType(typeof(UpdatePageStep), "UpdatePage")]
[JsonDerivedType(typeof(CreateDocumentStep), "CreateDocument")]
[JsonDerivedType(typeof(UpdateDocumentStep), "UpdateDocument")]
[JsonDerivedType(typeof(MoveStep), "Move")]
[JsonDerivedType(typeof(AddRevisionStep), "AddRevision")]
[JsonDerivedType(typeof(AddAttachmentStep), "AddAttachment")]
[JsonDerivedType(typeof(DeleteStep), "Delete")]
[JsonDerivedType(typeof(RestoreEntityStep), "Restore")]
[JsonDerivedType(typeof(CreateLabelStep), "CreateLabel")]
[JsonDerivedType(typeof(CreatePrincipalStep), "CreatePrincipal")]
[JsonDerivedType(typeof(UpdatePrincipalStep), "UpdatePrincipal")]
[JsonDerivedType(typeof(SetCredentialStep), "SetCredential")]
[JsonDerivedType(typeof(SetMemberStep), "SetMember")]
[JsonDerivedType(typeof(CreateModelProfileStep), "CreateModelProfile")]
[JsonDerivedType(typeof(UpdateModelProfileStep), "UpdateModelProfile")]
[JsonDerivedType(typeof(SetProjectPolicyStep), "SetProjectPolicy")]
[JsonDerivedType(typeof(SetProfileAccessStep), "SetProfileAccess")]
[JsonDerivedType(typeof(WriteAuditEventStep), "WriteAuditEvent")]
[JsonDerivedType(typeof(CreateChunkingConfigurationStep), "CreateChunkingConfiguration")]
[JsonDerivedType(typeof(CreateEmbeddingSpaceStep), "CreateEmbeddingSpace")]
[JsonDerivedType(typeof(SetActiveConfigurationStep), "SetActiveConfiguration")]
[JsonDerivedType(typeof(SetEmbeddingRoleStep), "SetEmbeddingRole")]
[JsonDerivedType(typeof(PublishGenerationStep), "PublishGeneration")]
[JsonDerivedType(typeof(PublishEmbeddingsStep), "PublishEmbeddings")]
[JsonDerivedType(typeof(CreateConversationStep), "CreateConversation")]
[JsonDerivedType(typeof(AddMessageStep), "AddMessage")]
[JsonDerivedType(typeof(DeleteConversationStep), "DeleteConversation")]
[JsonDerivedType(typeof(ExpungeStep), "Expunge")]
[JsonDerivedType(typeof(ExpungeConversationsOfStep), "ExpungeConversationsOf")]
[JsonDerivedType(typeof(DismissFlagStep), "DismissFlag")]
[JsonDerivedType(typeof(ConfigurePeerStep), "ConfigurePeer")]
[JsonDerivedType(typeof(RegisterPeerStep), "RegisterPeer")]
[JsonDerivedType(typeof(AcceptSkewStep), "AcceptSkew")]
[JsonDerivedType(typeof(RunJobStep), "RunJob")]
[JsonDerivedType(typeof(SetBuildStep), "SetBuild")]
[JsonDerivedType(typeof(ClockChangeStep), "Clock")]
[JsonDerivedType(typeof(LinkStep), "Link")]
[JsonDerivedType(typeof(PullStep), "Pull")]
[JsonDerivedType(typeof(SettleStep), "Settle")]
[JsonDerivedType(typeof(ForgeStep), "Forge")]
[JsonDerivedType(typeof(TakeBackupStep), "TakeBackup")]
[JsonDerivedType(typeof(RestoreBackupStep), "RestoreBackup")]
[JsonDerivedType(typeof(PutBackStep), "PutBack")]
[JsonDerivedType(typeof(EnableReplicationStep), "EnableReplication")]
[JsonDerivedType(typeof(CompleteRestoreStep), "CompleteRestore")]
[JsonDerivedType(typeof(ExportSeedStep), "ExportSeed")]
[JsonDerivedType(typeof(ForgeSeedStep), "ForgeSeed")]
[JsonDerivedType(typeof(ForgeInLogStep), "ForgeInLog")]
[JsonDerivedType(typeof(SeedSiteStep), "SeedSite")]
[JsonDerivedType(typeof(StopInstanceStep), "StopInstance")]
[JsonDerivedType(typeof(StartInstanceStep), "StartInstance")]
[JsonDerivedType(typeof(RaceStep), "Race")]
[JsonDerivedType(typeof(ConvergeStep), "Converge")]
public abstract record Step(int Id)
{
    /// <summary>The family the step belongs to, for the weights and the counters.</summary>
    [JsonIgnore]
    public abstract Family Family { get; }
}

/// <summary>The families of the generator, each with a weight that a run may set.</summary>
public enum Family
{
    Content,
    Access,
    Derived,
    Conversations,
    Purge,
    Retention,
    Clocks,
    Builds,
    Restore,
    Exchange,
    Races,
    Converge,

    /// <summary>The macros of round eight: short shapes of the review lists the other families do not reach.</summary>
    Shapes,

    /// <summary>The macros of round nine (D-4 step 9, an expunge stopped part-way, an unknown purge), drawn apart so that the fixed seeds' histories stay as chosen.</summary>
    MoreShapes,

    /// <summary>
    /// P1A-0: an instance put back in place (I-10) and a peer registered again with the purges acknowledged (K-4), drawn only for
    /// seeds from <see cref="Generator.FirstSeedThatGoesBack"/> up, so that every seed below draws what it drew before.
    /// </summary>
    GoneBack,

    /// <summary>
    /// P1A-1: shapes of the fields that package brought (sign-in names, comments and summaries, media types, files of other sizes),
    /// drawn, as those fields are given to the steps of the other families, only for seeds from
    /// <see cref="Generator.FirstSeedThatNamesFields"/> up.
    /// </summary>
    SliceFields,

    /// <summary>
    /// Decision 122, part A: a peer deregistered and registered again past what this site has pruned meanwhile, put back before it now and then, so that its log start alone tells of the
    /// two histories. Drawn only for seeds from <see cref="Generator.FirstSeedThatPrunesAndRegisters"/> up.
    /// </summary>
    PrunedPeers,
}

// ---- Content ------------------------------------------------------------------------------------

public sealed record CreateProjectStep(int Id, string Site, string Sym, string Key) : Step(Id)
{
    public override Family Family => Family.Content;
}

public sealed record UpdateProjectStep(int Id, string Site, string Project, string? Key, string? Name, ProjectVisibility? Visibility, bool? Archived) : Step(Id)
{
    public override Family Family => Family.Content;
}

public sealed record CreatePageStep(int Id, string Site, string Sym, string RevisionSym, string Project, string? Parent, string Text) : Step(Id)
{
    public override Family Family => Family.Content;
}

/// <summary>Parent: null unchanged, "" the root, otherwise a page symbol.</summary>
public sealed record UpdatePageStep(int Id, string Site, string Page, string? Title, string? Position, string? Parent) : Step(Id)
{
    public override Family Family => Family.Content;
}

public sealed record CreateDocumentStep(int Id, string Site, string Sym, string VersionSym, string Project, string Content) : Step(Id)
{
    /// <summary>What the person wrote about the first version, blank included; null gives nothing.</summary>
    public string? Line { get; init; }

    /// <summary>The media type given with the file; null gives none.</summary>
    public string? MediaType { get; init; }

    public override Family Family => Family.Content;
}

public sealed record UpdateDocumentStep(int Id, string Site, string Document, string? Title, string? Folder) : Step(Id)
{
    public override Family Family => Family.Content;
}

public sealed record MoveStep(int Id, string Site, string Target, string Project, string? Parent, bool WithDescendants) : Step(Id)
{
    public override Family Family => Family.Content;
}

public sealed record AddRevisionStep(int Id, string Site, string Sym, string Target, string Parent, string[] MergedFrom, bool ThroughEditor, string Content) : Step(Id)
{
    /// <summary>What the person wrote about it, blank included: a page revision's summary, a document version's comment; null gives nothing.</summary>
    public string? Line { get; init; }

    /// <summary>For a document's version: the media type given with the file; null gives none.</summary>
    public string? MediaType { get; init; }

    public override Family Family => Family.Content;
}

public sealed record AddAttachmentStep(int Id, string Site, string Sym, string Page, string Content) : Step(Id)
{
    /// <summary>The media type given with the file; null gives none.</summary>
    public string? MediaType { get; init; }

    public override Family Family => Family.Content;
}

public sealed record DeleteStep(int Id, string Site, string Target) : Step(Id)
{
    public override Family Family => Family.Content;
}

public sealed record RestoreEntityStep(int Id, string Site, string Target) : Step(Id)
{
    public override Family Family => Family.Content;
}

public sealed record CreateLabelStep(int Id, string Site, string Sym, string Name) : Step(Id)
{
    public override Family Family => Family.Content;
}

// ---- Access -------------------------------------------------------------------------------------

/// <summary>Kind: LocalUser, LocalGroup, DirectoryUser or DirectoryGroup.</summary>
public sealed record CreatePrincipalStep(int Id, string Site, string Sym, string Kind, string Name, string? ExternalId) : Step(Id)
{
    public override Family Family => Family.Access;
}

public sealed record UpdatePrincipalStep(int Id, string Site, string Principal, string? DisplayName, bool? Disabled) : Step(Id)
{
    public override Family Family => Family.Access;
}

public sealed record SetCredentialStep(int Id, string Site, string Principal, string? Password, bool? Enabled, bool? BreakGlass, bool? MustChange) : Step(Id)
{
    /// <summary>The sign-in name (P-10): null unchanged, "" none.</summary>
    public string? SignInName { get; init; }

    public override Family Family => Family.Access;
}

/// <summary>
/// Relation: ProjectMembership (Role), LocalGroupMembership, LabelAssignment, RoleAssignment
/// (SystemRole, Flag is the revoked flag), ProjectModelPolicyEntry or ModelProfileAccessEntry.
/// </summary>
public sealed record SetMemberStep(int Id, string Site, string Sym, string Relation, string Subject, string? Object, ProjectRole? Role, bool Flag, SystemRole? SystemRole) : Step(Id)
{
    public override Family Family => Family.Access;
}

public sealed record CreateModelProfileStep(int Id, string Site, string Sym, string Name, ModelRole Role, ModelBackend Backend, string Identity, string? Space) : Step(Id)
{
    public override Family Family => Family.Access;
}

public sealed record UpdateModelProfileStep(int Id, string Site, string Profile, bool? Retired, bool? Verified) : Step(Id)
{
    public override Family Family => Family.Access;
}

/// <summary>DefaultProfile: null unchanged, "" none, otherwise a profile symbol.</summary>
public sealed record SetProjectPolicyStep(int Id, string Site, string Project, bool? Restricted, string? DefaultProfile) : Step(Id)
{
    public override Family Family => Family.Access;
}

public sealed record SetProfileAccessStep(int Id, string Site, string Profile, bool Restricted) : Step(Id)
{
    public override Family Family => Family.Access;
}

public sealed record WriteAuditEventStep(int Id, string Site, string Sym, AuditClass Class, string Action, string? Target) : Step(Id)
{
    public override Family Family => Family.Access;
}

// ---- Derived data -------------------------------------------------------------------------------

public sealed record CreateChunkingConfigurationStep(int Id, string Site, string Sym, int Variant) : Step(Id)
{
    public override Family Family => Family.Derived;
}

public sealed record CreateEmbeddingSpaceStep(int Id, string Site, string Sym, ModelBackend Backend, string Identity, int Dimensions) : Step(Id)
{
    public override Family Family => Family.Derived;
}

public sealed record SetActiveConfigurationStep(int Id, string Site, string Configuration) : Step(Id)
{
    public override Family Family => Family.Derived;
}

public sealed record SetEmbeddingRoleStep(int Id, string Site, string Space, string Profile, EmbeddingSpaceRole Role) : Step(Id)
{
    public override Family Family => Family.Derived;
}

public sealed record PublishGenerationStep(int Id, string Site, string Sym, string Source, string Root, int Extractor, int Chunker, string Configuration, string[] Chunks) : Step(Id)
{
    public override Family Family => Family.Derived;
}

/// <summary>OtherHash: the set carries the hash of a text other than the one held (G-3, D-4 step 7).</summary>
public sealed record PublishEmbeddingsStep(int Id, string Site, string Source, string Root, string Generation, string Space, bool OtherHash, int VectorSeed) : Step(Id)
{
    public override Family Family => Family.Derived;
}

// ---- Conversations ------------------------------------------------------------------------------

/// <summary>Owner: a principal symbol, or null for the administrator.</summary>
public sealed record CreateConversationStep(int Id, string Site, string Sym, ConversationKind Kind, string? Owner) : Step(Id)
{
    public override Family Family => Family.Conversations;
}

/// <summary>Sources are "source|root"; citations "source|root|generation|ordinal".</summary>
public sealed record AddMessageStep(int Id, string Site, string Sym, string Conversation, MessageRole Role, string Content, string[] Sources, string[] Citations, string? InReplyTo, string? Actor) : Step(Id)
{
    public override Family Family => Family.Conversations;
}

public sealed record DeleteConversationStep(int Id, string Site, string Conversation, string? Actor) : Step(Id)
{
    public override Family Family => Family.Conversations;
}

// ---- Purge --------------------------------------------------------------------------------------

public sealed record ExpungeStep(int Id, string Site, string[] Targets) : Step(Id)
{
    public override Family Family => Family.Purge;
}

/// <summary>The period is in days from the world's start; null bounds are open.</summary>
public sealed record ExpungeConversationsOfStep(int Id, string Site, string Principal, ConversationKind? Kind, int? FromDay, int? ToDay) : Step(Id)
{
    public override Family Family => Family.Purge;
}

/// <summary>Request: the Id of the step whose expunge of a principal's conversations wrote the request.</summary>
public sealed record DismissFlagStep(int Id, string Site, string Conversation, int Request) : Step(Id)
{
    public override Family Family => Family.Purge;
}

// ---- Administration, jobs, builds ---------------------------------------------------------------

/// <summary>Configures a peer (K-4). A registration gives the number of changes pruned that the peer may lack, and acknowledges no purge.</summary>
public sealed record ConfigurePeerStep(int Id, string Site, string Peer, PeerAction Action) : Step(Id)
{
    /// <summary>
    /// The changes of the site's own streams it has pruned and the peer never acknowledged (K-4, decisions 122 and 152), as a history built by hand states it from the rules. The step
    /// gives it; where it is not stated the step gives the harness's own count (<see cref="RegisteredAgain"/>), and where it is and the two differ, that is a finding.
    /// </summary>
    public long? PrunedChanges { get; init; }

    public override Family Family => Family.Retention;
}

/// <summary>
/// Registers a peer (K-4) with a number of purges acknowledged, worked out when the step runs from the last number this instance
/// gave in refusing to register that peer: None acknowledges nothing; Exact gives that number; High and Low one above and one
/// below it. Where no number was given, Exact, High and Low are skipped, the same in both worlds. The number of changes
/// pruned that the peer may lack (decision 122) is given exactly with each of the four, but for <see cref="PrunedOff"/>.
/// </summary>
public sealed record RegisterPeerStep(int Id, string Site, string Peer, string Acknowledge) : Step(Id)
{
    /// <summary>
    /// The changes of the site's own streams it has pruned and the peer never acknowledged (K-4, decisions 122 and 152), as a history built by hand states it from the rules. The step
    /// gives it; where it is not stated the step gives the harness's own count (<see cref="RegisteredAgain"/>), and where it is and the two differ, that is a finding.
    /// </summary>
    public long? PrunedChanges { get; init; }

    /// <summary>
    /// How far from that number the one the step gives lies, for a request that is to be refused (C-165: "until the request acknowledges that number and no other"). Where the harness counts none
    /// it changes nothing.
    /// </summary>
    public long? PrunedOff { get; init; }

    public override Family Family => Family.GoneBack;
}

public sealed record AcceptSkewStep(int Id, string Site, string Origin) : Step(Id)
{
    public override Family Family => Family.Clocks;
}

public sealed record RunJobStep(int Id, string Site, SiteJob Job) : Step(Id)
{
    public override Family Family => Family.Retention;
}

/// <summary>Build: "Current", "Unknown:Kind.Operation" (several joined by +), "Removal:Kind:n" or "Rules:n:m".</summary>
public sealed record SetBuildStep(int Id, string Site, string Build) : Step(Id)
{
    public override Family Family => Family.Builds;
}

// ---- Clocks -------------------------------------------------------------------------------------

/// <summary>
/// Kind: Elapse, Jump, Set (to the world's start plus Seconds), Suspend, Restart, Reboot (with
/// Flag and ErrorSeconds) or OsFlag (Flag). Site null is every instance.
/// </summary>
public sealed record ClockChangeStep(int Id, string? Site, string Kind, long Seconds, bool Flag, long ErrorSeconds) : Step(Id)
{
    public override Family Family => Family.Clocks;
}

// ---- Network and delivery -----------------------------------------------------------------------

public sealed record LinkStep(int Id, string A, string B, bool Up) : Step(Id)
{
    public override Family Family => Family.Exchange;
}

/// <summary>
/// Selection: Everything, Handshake, Through (Changes[0]), InOrder (Changes), Batch (the stream of
/// Changes[0], Count) or RandomOrder (Seed).
/// </summary>
public sealed record PullStep(int Id, string Puller, string Responder, string Selection, string[] Changes, int Count, long Seed, int? BatchSize, bool Twice, int? StopAfter) : Step(Id)
{
    public override Family Family => Family.Exchange;
}

public sealed record SettleStep(int Id, int MaxRounds) : Step(Id)
{
    public override Family Family => Family.Exchange;
}

/// <summary>
/// Forgery: Reused, Other, Second, MaximalCounter or Extra (with Dependency, an entity symbol that never arrives); or, of a publication or an
/// embedding set (decision 131), Scope (a purge scope that names nothing) or Identifier (one that is not what the values beside it give).
/// No generator draws the last two.
/// </summary>
public sealed record ForgeStep(int Id, string Receiver, string Change, string Forgery) : Step(Id)
{
    public override Family Family => Family.Exchange;
}

/// <summary>
/// Gives a change in an instance's log the content of another as it stands, at the place it has (<see cref="ForgeInLog"/> with
/// <see cref="Forgery.OtherCoordinates"/>): a second creation that has a place in a stream, which a forgery delivered has not. No generator draws it.
/// </summary>
public sealed record ForgeInLogStep(int Id, string Site, string Change, string Original) : Step(Id)
{
    public override Family Family => Family.Exchange;
}

// ---- Backup, restore, seed, instances -----------------------------------------------------------

public sealed record TakeBackupStep(int Id, string Site, string Sym) : Step(Id)
{
    public override Family Family => Family.Restore;
}

public sealed record RestoreBackupStep(int Id, string Backup, bool Rejoin, bool Stop, bool Replace, bool Degraded, long? OffsetSeconds) : Step(Id)
{
    public override Family Family => Family.Restore;
}

/// <summary>Puts the instance a backup was taken of back to the backup, in place: no restore, the same incarnation (I-10).</summary>
public sealed record PutBackStep(int Id, string Backup) : Step(Id)
{
    public override Family Family => Family.GoneBack;
}

public sealed record EnableReplicationStep(int Id, string Site, bool Stop) : Step(Id)
{
    public override Family Family => Family.Restore;
}

public sealed record CompleteRestoreStep(int Id, string Site) : Step(Id)
{
    public override Family Family => Family.Restore;
}

public sealed record ExportSeedStep(int Id, string Site, string Sym) : Step(Id)
{
    public override Family Family => Family.Restore;
}

/// <summary>
/// Puts these texts in place of the chunks that a seed carries of a generation, the hash its row records left as it is (decision 129); the seed keeps
/// its symbol. No generator draws it.
/// </summary>
public sealed record ForgeSeedStep(int Id, string Seed, string Generation, string[] Chunks) : Step(Id)
{
    public override Family Family => Family.Restore;
}

public sealed record SeedSiteStep(int Id, string Seed, string Rebuild, bool Stop, long? OffsetSeconds) : Step(Id)
{
    public override Family Family => Family.Restore;
}

public sealed record StopInstanceStep(int Id, string Site) : Step(Id)
{
    public override Family Family => Family.Restore;
}

public sealed record StartInstanceStep(int Id, string Site) : Step(Id)
{
    public override Family Family => Family.Restore;
}

// ---- Races and the convergence point ------------------------------------------------------------

/// <summary>Two steps run against each other through the contract's scheduler.</summary>
public sealed record RaceStep(int Id, Step First, Step Second, int Repetitions, long Seed) : Step(Id)
{
    public override Family Family => Family.Races;
}

/// <summary>
/// Brings the world to rest (clocks put right, builds current, links up, peers registered,
/// restores completed, skew accepted, settled) and compares site against site (deliverable 2).
/// What it does is decided at run time from what each world observes, by fixed rules.
/// </summary>
public sealed record ConvergeStep(int Id) : Step(Id)
{
    public override Family Family => Family.Converge;
}

/// <summary>
/// A whole history: the world's seed and options, then the steps. With <see cref="Unregistered"/> the world
/// starts with the first site registering no peer (<c>WorldSpec.RegisterPeers = false</c>, as the frozen case
/// C-008 builds it), so that an exchange meets NotRegistered until a step registers the peer (round ten).
/// </summary>
public sealed record History(ulong Seed, bool LowerSiteIsA, IReadOnlyList<Step> Steps)
{
    public bool Unregistered { get; init; }

    /// <summary>
    /// Whether identifiers of one millisecond sort falling as minted (<c>WorldSpec.OrderedIdentifiersFall</c>, ruling
    /// V1 of the second review). Null, as every drawn history leaves it, draws it from the seed; a hand-built history
    /// may name it, so that the fixed histories run both orders.
    /// </summary>
    public bool? IdentifiersFall { get; init; }

    private static readonly JsonSerializerOptions s_json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, s_json);

    public static History FromJson(string json) =>
        JsonSerializer.Deserialize<History>(json, s_json) ?? throw new ArgumentException("Not a history.", nameof(json));

    public History WithSteps(IEnumerable<Step> steps) => this with { Steps = [.. steps] };
}
