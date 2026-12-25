using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace Alexandria.Simulation.Reference;

// What a build of the model reads in a payload (D-9), and what a publication and an embedding set give of themselves (data-model.md; D-7, X-9, G-1, N-2). Both are a function of the
// change alone, and nothing here asks what a site holds.

internal static class PayloadForms
{
    /// <summary>What the change says of itself: whether this build reads its payload, and whether what it reads contradicts itself.</summary>
    private sealed record Judged(bool Reads, bool Contradicts);

    /// <summary>A change never alters, so what is found of it is found once.</summary>
    private static readonly ConditionalWeakTable<ChangeEnvelope, Judged> s_judged = [];

    private static readonly string[] s_ofAPublication = ["Source", "Root", "Extractor", "Chunker", "Configuration", "OutputHash", "Chunks"];

    private static readonly string[] s_ofASet = ["Source", "Root", "Extractor", "Chunker", "Configuration", "Generation", "Space", "OutputHash", "Vectors"];

    /// <summary>
    /// D-9: the members this build knows of the payload of each entity type, whatever the operation; one followed by a question mark may be null. A publication and an embedding set
    /// are not here: every value of theirs must be there.
    /// </summary>
    private static readonly Dictionary<string, Dictionary<string, bool>> s_members = new Dictionary<string, string>
    {
        ["Project"] = "Key Name Visibility IsArchived Observed Above",
        ["Page"] = "ProjectId RequestedParent? Title Position Heads",
        ["Document"] = "ProjectId Title FolderPath Heads",
        ["PageRevision"] = "Content Summary",
        ["DocumentVersion"] = "Content FileName BlobHash SizeBytes MediaType Comment",
        ["Attachment"] = "Page FileName BlobHash SizeBytes MediaType",
        ["Label"] = "Name",
        ["Principal"] = "Kind DisplayName IsDisabled Provider Realm ExternalId",
        ["LocalCredential"] = "Principal SignInName? PasswordHash IsEnabled IsBreakGlass MustChangePassword",
        ["ProjectMembership"] = "Subject Object Role Created",
        ["LocalGroupMembership"] = "Subject Object Flag Created",
        ["LabelAssignment"] = "Subject Object Flag Created",
        ["RoleAssignment"] = "Subject Object? SystemRole Flag Created",
        ["ProjectModelPolicyEntry"] = "Subject Object Flag Created",
        ["ModelProfileAccessEntry"] = "Subject Object Flag Created",
        ["AuditEvent"] = "Class Action Site Target? Principal LimitKind From To Text Named Purges Conversation Request",
        ["Conversation"] = "Owner Kind Title",
        ["Message"] = "Conversation Role Content InReplyTo? Outcome PromptSources PromptRoots Citations Redacted Blanked",
        ["Site"] = "Incarnation Retired Served",
        ["Setting"] = "Key Value",
        ["ChunkingConfiguration"] = "Tokenizer TargetTokens TokenCap Overlap",
        ["EmbeddingSpace"] = "Backend ModelIdentity Settings Dimensions Probe",
        ["ModelProfile"] = "Name Role Backend ModelIdentity EmbeddingSpace? IdentityVerified IsRetired",
        ["ProjectModelPolicy"] = "Project IsRestricted DefaultProfile?",
        ["ModelProfileAccess"] = "Profile IsRestricted",
    }.ToDictionary(e => e.Key, e => e.Value.Split(' ').ToDictionary(m => m.TrimEnd('?'), m => m.EndsWith('?')));

    private static readonly Dictionary<string, bool> s_ofAPurge = new() { ["Reason"] = false, ["Text"] = false };

    /// <summary>
    /// D-9: whether this build reads the payload: "a change of a known type whose payload the receiver's build cannot read, or whose payload carries a member that build does not
    /// know" is not applied, in no part of it. A null where a value must be cannot be read; a stub has nothing to read.
    /// </summary>
    public static bool Reads(ChangeEnvelope change) => s_judged.GetValue(change, Judge).Reads;

    /// <summary>
    /// D-7, X-9 (decisions 131 and 135): whether a publication or an embedding set that can be read contradicts itself: its purge scope does not name both its source and the page or
    /// document it gives for it, or an identifier in it is not the one that the values beside it give.
    /// </summary>
    public static bool Contradicts(ChangeEnvelope change) => s_judged.GetValue(change, Judge).Contradicts;

    /// <summary>Whether the payload of a change of this entity type can hold the member.</summary>
    public static bool Knows(EntityKind kind, string member) => s_members.TryGetValue(kind.Name, out var members) && members.ContainsKey(member);

    private static Judged Judge(ChangeEnvelope change)
    {
        if (change.IsStub)
        {
            return new Judged(true, false);
        }

        var body = change.Payload is { } text ? JsonNode.Parse(text) as JsonObject : null;
        if (change.Operation == OperationKind.PublishGeneration || change.Operation == OperationKind.PublishEmbeddings)
        {
            return body is not null && ReadsDerived(change.Operation, body) ? new Judged(true, ContradictsItself(change, body)) : new Judged(false, false);
        }

        // An operation or an entity type this build does not know at all is not asked here (Recomputation.IsUnknown).
        var members = change.Operation == OperationKind.Purge ? s_ofAPurge : s_members.GetValueOrDefault(change.EntityType.Name);
        return new Judged(members is null || body is null || body.All(m => members.TryGetValue(m.Key, out var mayBeNull) && (mayBeNull || m.Value is not null)), false);
    }

    private static bool ReadsDerived(OperationKind operation, JsonObject body)
    {
        var isPublication = operation == OperationKind.PublishGeneration;
        return Reading.HasExactly(body, isPublication ? s_ofAPublication : s_ofASet)
            && Reading.Text(body["Source"]) is not null && Reading.Text(body["Root"]) is not null
            && Reading.Number(body["Extractor"]) is not null && Reading.Number(body["Chunker"]) is not null && Reading.Text(body["Configuration"]) is not null
            && Reading.Text(body["OutputHash"]) is not null
            && (isPublication
                ? HeldChunk.ReadAll(body["Chunks"]) is not null
                : Reading.Text(body["Generation"]) is not null && Reading.Text(body["Space"]) is not null
                    && body["Vectors"] is JsonArray vectors && vectors.All(v => v is JsonObject vector && Reading.HasExactly(vector, "Chunk", "Vector")
                        && Reading.Text(vector["Chunk"]) is not null && Reading.Text(vector["Vector"]) is not null));
    }

    private static bool ContradictsItself(ChangeEnvelope change, JsonObject body)
    {
        var source = Payload.Reference(body, "Source");
        if (!change.PurgeScope.Entities.Contains(source) || !change.PurgeScope.Entities.Contains(Payload.Reference(body, "Root")))
        {
            return true;
        }

        var generation = new EntityRef(
            EntityKind.DerivationGeneration,
            SiteLogic.GenerationId(source, (int)body["Extractor"]!, (int)body["Chunker"]!, Payload.Reference(body, "Configuration"))); // G-1
        return change.Operation == OperationKind.PublishGeneration
            ? change.Entity != generation
            : Payload.Reference(body, "Generation") != generation || change.EntityId != SiteLogic.EmbeddingSetId(generation, Payload.Reference(body, "Space")); // N-2
    }
}
