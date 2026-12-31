using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Protocol;

/// <summary>
/// A connection to the peer as a procedure sees it: a request goes out as bytes and an answer comes
/// back, or nothing when the peer cannot be reached now. The transport is the caller's.
/// </summary>
public interface IPeerLink
{
    /// <summary>
    /// The site the link leads to, as the transport knows it; null where it does not say. A restore or an enabling
    /// asks by it whether this site has deregistered that peer, whatever other peers it holds (K-4).
    /// </summary>
    SiteId? Site => null;

    Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken);
}

/// <summary>
/// The messages between sites, as JSON in the form of <see cref="CoreJson"/>, each naming its kind.
/// Every message carries the wall clock of its sender, the puller's in a request and the responder's
/// in an answer, either of which may corroborate the other side's (T-5). A pull is a handshake
/// (<see cref="PullRequest"/>, <see cref="PullAnswer"/>) followed by batches, one stream at a time
/// (<see cref="ChangesRequest"/>, <see cref="ChangesAnswer"/>), and then the chunk sets the puller
/// asks for under G-8 (<see cref="ChunkSetsRequest"/>, <see cref="ChunkSetsAnswer"/>); the read-only
/// incarnation call is apart from it. A reader ignores members it does not know.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "Kind")]
[JsonDerivedType(typeof(IncarnationsRequest), "IncarnationsRequest")]
[JsonDerivedType(typeof(IncarnationsAnswer), "IncarnationsAnswer")]
[JsonDerivedType(typeof(RefusedAnswer), "Refused")]
[JsonDerivedType(typeof(PullRequest), "PullRequest")]
[JsonDerivedType(typeof(PullAnswer), "PullAnswer")]
[JsonDerivedType(typeof(ChangesRequest), "ChangesRequest")]
[JsonDerivedType(typeof(ChangesAnswer), "ChangesAnswer")]
[JsonDerivedType(typeof(ChunkSetsRequest), "ChunkSetsRequest")]
[JsonDerivedType(typeof(ChunkSetsAnswer), "ChunkSetsAnswer")]
public abstract record ReplicationMessage(DateTimeOffset WallClock)
{
    public byte[] ToBytes() => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this, CoreJson.Options));

    public static ReplicationMessage FromBytes(ReadOnlySpan<byte> bytes) =>
        JsonSerializer.Deserialize<ReplicationMessage>(bytes, CoreJson.Options)
        ?? throw new JsonException("The message is empty.");

    /// <summary>The message, or null when the bytes are not a message this build can read.</summary>
    public static ReplicationMessage? TryFromBytes(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return FromBytes(bytes);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>
/// The read-only incarnation call (<c>GET /replication/incarnations</c>): what a restore or a seed asks
/// before it adopts. It records nothing about the caller and acknowledges nothing.
/// </summary>
public sealed record IncarnationsRequest(DateTimeOffset WallClock) : ReplicationMessage(WallClock);

/// <summary>Every incarnation the responder knows, of every site, with heads, adoption HLCs and fences.</summary>
public sealed record IncarnationsAnswer(DateTimeOffset WallClock, IReadOnlyList<ReportedIncarnation> Incarnations)
    : ReplicationMessage(WallClock)
{
    /// <summary>
    /// The site that answers, so that a restore that holds no row of it knows which peer it asked
    /// (decision 51, the fuzzer's e68); absent from an answer of a build that does not say it.
    /// </summary>
    public SiteId? Responder { get; init; }

    /// <summary>
    /// The incarnation the answering instance writes under, so that a load hears what it reports of
    /// a stream of the load's own site only from the peer's current incarnation (I-10, decision 97).
    /// An answer without it, from a build before it was added, is from none, and shows nothing of such
    /// a stream.
    /// </summary>
    public IncarnationId? Reporter { get; init; }

    /// <summary>How far the responder has received each stream whose incarnation it does not know (I-10, decision 104).</summary>
    public IReadOnlyList<ReceivedStream> UnknownStreams { get; init; } = [];
}

/// <summary>
/// How far a side has received a stream whose incarnation it does not know, as a site that holds no
/// row of the stream's site knows none of its incarnations (I-5): a report of how far a side has
/// received gives every stream it holds changes of (I-10, decision 104). It is kept apart from the
/// incarnations reported, so that nothing that reads those reads it: only the comparison of I-10 does, the
/// alert of a stream an older instance of the peer alone has received, and what is kept of its buffer.
/// </summary>
public sealed record ReceivedStream(OriginStream Stream, Sequence Head)
{
    /// <summary>The identifier of the change received at <see cref="Head"/>, where one was kept (I-10).</summary>
    public ChangeId? HeadChangeId { get; init; }

    /// <summary>The changes of the stream the side holds in its buffer for a missing dependency (I-10, decision 106).</summary>
    public IReadOnlyList<NamedChange> Waiting { get; init; } = [];
}

/// <summary>A change of the stream a report is of, by its sequence and its identifier.</summary>
public sealed record NamedChange(Sequence Sequence, ChangeId Id);

/// <summary>
/// One incarnation as a side of an exchange reports it: current with its adoption HLC, or retired
/// with its fence (I-3 to I-5), and how far that side holds its stream (I-7).
/// </summary>
public sealed record ReportedIncarnation(SiteId Site, IncarnationId Incarnation, bool IsCurrent, Sequence Head, Hlc? AdoptionHlc, Sequence? Fence)
{
    /// <summary>
    /// The lowest sequence of the stream the reporting side can serve: its first change row of the
    /// stream, or the sequence after what it holds where it holds no row of it (restore step 3).
    /// </summary>
    public Sequence? Lowest { get; init; }

    /// <summary>
    /// The identifier of the change the reporting side holds at <see cref="Head"/>: of the stream it
    /// writes under, the change at its head; of any other, the change its received cursor reached,
    /// whatever became of it (I-10). None where it kept none, which is no evidence.
    /// </summary>
    public ChangeId? HeadChangeId { get; init; }

    /// <summary>
    /// The changes of the stream the reporting side holds in its buffer for a missing dependency, in
    /// the order of their sequences (I-10, decision 106). Empty also in a report of a build that names
    /// none, which leaves a seed short of its mark in replay (I-7).
    /// </summary>
    public IReadOnlyList<NamedChange> Waiting { get; init; } = [];

    [JsonIgnore]
    public OriginStream Stream => new(Site, Incarnation);

    /// <summary>The report as a site keeps it on the peer's row.</summary>
    public PeerIncarnation ToKept() => new(Site, Incarnation, IsCurrent, Head) { AdoptionHlc = AdoptionHlc, Fence = Fence, Lowest = Lowest };
}

/// <summary>Why a responder refuses a request (K-4).</summary>
public enum RefusalReason
{
    /// <summary>The caller's site was never registered here.</summary>
    NotRegistered,

    /// <summary>The caller's site was deregistered here: a distinct refusal, after which it fences itself.</summary>
    Deregistered,

    /// <summary>The request from a peer could not be read, or is not one this build answers.</summary>
    Malformed,

    /// <summary>The responder serves no one now: it is in maintenance or was opened isolated.</summary>
    NotServing,

    /// <summary>One side's rule version is below the other's minimum compatible version (P-9).</summary>
    RuleVersion,
}

/// <summary>A refusal of a request; one for the rule version carries the responder's versions (P-9).</summary>
public sealed record RefusedAnswer(DateTimeOffset WallClock, RefusalReason Reason) : ReplicationMessage(WallClock)
{
    public RulesStated? Rules { get; init; }
}

/// <summary>The rule version a release implements and the lowest it replicates with (P-9).</summary>
public sealed record RulesStated(int Current, int MinimumCompatible)
{
    public static RulesStated Of(RuleVersions rules) => new(rules.Current.Value, rules.MinimumCompatible.Value);

    /// <summary>
    /// Whether a peer stating <paramref name="other"/> is below this release's minimum. Each site judges the
    /// other by its own minimum alone (P-9): one that finds itself below the peer's answers its request, and
    /// the peer, which asked, refuses the answer.
    /// </summary>
    public bool Refuses(RulesStated other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return other.Current < MinimumCompatible;
    }
}

/// <summary>A sequence of one stream: an applied watermark acknowledged, or a head reported.</summary>
public sealed record StreamPosition(OriginStream Stream, Sequence Sequence);

/// <summary>
/// The handshake of a pull (<c>POST /replication/pull</c>). It carries the puller's applied
/// watermarks, which the responder keeps as its acknowledgement (K-1, X-3); the incarnations the
/// puller knows, among them its own current one with its adoption HLC and every retired one with
/// its fence (I-5, I-8); the protocol version and the rule versions (P-9); and the puller's wall
/// clock (T-5).
/// </summary>
public sealed record PullRequest(
    DateTimeOffset WallClock,
    int Protocol,
    RulesStated Rules,
    IReadOnlyList<ReportedIncarnation> Incarnations,
    IReadOnlyList<StreamPosition> Applied) : ReplicationMessage(WallClock)
{
    /// <summary>
    /// The incarnation the puller's instance writes under, its counter's, to which its report is
    /// credited (K-1). An instance that has fenced itself still writes under its own, now retired,
    /// whichever incarnation it has learned is its site's current one, so it acknowledges nothing
    /// for that one. A request without it, from a build before it was added, is credited to no
    /// incarnation, and its report is neither kept nor counted.
    /// </summary>
    public IncarnationId? Reporter { get; init; }

    /// <summary>How far the puller has received each stream whose incarnation it does not know (I-10, decision 104).</summary>
    public IReadOnlyList<ReceivedStream> UnknownStreams { get; init; } = [];
}

/// <summary>
/// The responder's answer to the handshake: the protocol and rule versions, its wall clock, and
/// every incarnation it knows, of every site, with how far it holds each stream, its adoption HLC
/// or its fence (I-7), as it holds them once it has merged what the request reported (I-5).
/// <see cref="Fenced"/> says that the responder found its own incarnation retired in this exchange
/// and fenced itself before it answered (I-8); an exchange after that one does not say it again.
/// </summary>
public sealed record PullAnswer(
    DateTimeOffset WallClock,
    int Protocol,
    RulesStated Rules,
    IReadOnlyList<ReportedIncarnation> Incarnations) : ReplicationMessage(WallClock)
{
    public bool Fenced { get; init; }

    /// <summary>
    /// The incarnation the responder's instance writes under, its counter's, to which its report is
    /// credited: the puller counts the pull towards the peer's freshness, and keeps the heads and
    /// versions it reports, only if this is the peer's current incarnation as the puller knows it
    /// (X-3). An answer without it, from a build before it was added, is credited to none.
    /// </summary>
    public IncarnationId? Reporter { get; init; }

    /// <summary>How far the responder has received each stream whose incarnation it does not know (I-10, decision 104).</summary>
    public IReadOnlyList<ReceivedStream> UnknownStreams { get; init; } = [];
}

/// <summary>A batch: the next changes of one stream after <see cref="After"/>, none above <see cref="Through"/>, at most <see cref="Limit"/>.</summary>
public sealed record ChangesRequest(DateTimeOffset WallClock, OriginStream Stream, Sequence After, Sequence Through, int Limit)
    : ReplicationMessage(WallClock)
{
    /// <summary>
    /// The identifier of the change the puller received at <see cref="After"/>, where it kept one
    /// (I-10). A cursor written before identifiers were kept names none, which is no evidence.
    /// </summary>
    public ChangeId? AfterChangeId { get; init; }

    /// <summary>
    /// The incarnation the puller's instance writes under: the responder hears what the request names
    /// of a stream of its own site that it does not write under only from the peer's current
    /// incarnation (I-10, decision 97). A request without it, from a build before it was added, is
    /// from none.
    /// </summary>
    public IncarnationId? Reporter { get; init; }
}

/// <summary>The changes of a batch, in sequence order.</summary>
public sealed record ChangesAnswer(DateTimeOffset WallClock, OriginStream Stream, IReadOnlyList<WireChange> Changes)
    : ReplicationMessage(WallClock)
{
    /// <summary>
    /// The responder holds another change than the one the request named where it asks from, of a
    /// stream of the puller's site, or of its own site where it concludes nothing of itself because it
    /// does not know the puller as the peer's current incarnation, and serves nothing of it (I-10,
    /// decision 104).
    /// </summary>
    public bool HoldsAnother { get; init; }

    /// <summary>
    /// The incarnation the responder's instance writes under: the puller hears that it holds another
    /// change, of a stream of the puller's site that the puller does not write under, only from the
    /// peer's current incarnation (I-10, decision 97). An answer without it is from none.
    /// </summary>
    public IncarnationId? Reporter { get; init; }
}

/// <summary>A generation whose chunk set the puller asks for, with the output hash its row records there (G-8).</summary>
public sealed record RequestedChunkSet(EntityId Generation, ContentHash OutputHash);

/// <summary>The last part of an exchange: the chunk sets the puller asks for (G-8).</summary>
public sealed record ChunkSetsRequest(DateTimeOffset WallClock, IReadOnlyList<RequestedChunkSet> Wanted) : ReplicationMessage(WallClock);

/// <summary>A generation's chunk set, in ordinal order with everything each chunk holds, served under the output hash the responder's row records.</summary>
public sealed record ServedChunkSet(EntityId Generation, ContentHash OutputHash, IReadOnlyList<ChunkContent> Chunks);

/// <summary>
/// The chunk sets the responder holds under the hash asked for, which is the hash its row records;
/// a set asked for and not served is one the responder cannot supply (G-8).
/// </summary>
public sealed record ChunkSetsAnswer(DateTimeOffset WallClock, IReadOnlyList<ServedChunkSet> Served) : ReplicationMessage(WallClock);

/// <summary>The graph fields of a change about a revision or version (D-3, X-6).</summary>
public sealed record WireGraph(EntityRef Owner, EntityId? Parent, ValueSet<EntityId> MergedFrom);

/// <summary>
/// A change as it travels: the envelope, less what is site-local (when the receiver stores it and
/// what it does with it). The receiver constructs the envelope from it, which refuses one that
/// breaks the envelope's invariants: such a change failed in transport and never reaches judgement.
/// </summary>
public sealed record WireChange(
    ChangeId Id,
    Coordinates Coordinates,
    Hlc Hlc,
    DateTimeOffset CreatedAt,
    EntityKind EntityType,
    EntityId EntityId,
    ValueSet<EntityRef> PurgeScope,
    OperationKind Operation,
    string? Payload,
    ValueSet<EntityRef> Dependencies,
    EntityId? ActorId,
    ValueSet<ContentHash> BlobHashes,
    bool IsStub)
{
    public WireGraph? RevisionGraph { get; init; }

    public int? RemovalVersion { get; init; }

    public EntityRef? PurgeRoot { get; init; }

    /// <summary>On the purge of a revision or version: the stub it carries (X-6).</summary>
    public WireStub? PurgedRevision { get; init; }

    public static WireChange Of(ChangeEnvelope change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return new WireChange(
            change.Id,
            change.Coordinates,
            change.Hlc,
            change.CreatedAt,
            change.EntityType,
            change.EntityId,
            change.PurgeScope.Entities,
            change.Operation,
            change.Payload,
            change.Dependencies,
            change.ActorId,
            change.BlobHashes,
            change.IsStub)
        {
            RevisionGraph = change.RevisionGraph is { } graph ? new WireGraph(graph.Owner, graph.Parent, graph.MergedFrom) : null,
            RemovalVersion = change.RemovalVersion?.Value,
            PurgeRoot = change.PurgeRoot,
            PurgedRevision = change.PurgedRevision is { } stub
                ? new WireStub(stub.Revision, new WireGraph(stub.Graph.Owner, stub.Graph.Parent, stub.Graph.MergedFrom), stub.Hlc, stub.Origin)
                : null,
        };
    }

    public ChangeEnvelope ToEnvelope() => new(
        Id,
        Coordinates,
        Hlc,
        CreatedAt,
        EntityType,
        EntityId,
        new PurgeScope(PurgeScope),
        Operation,
        Payload,
        Dependencies,
        ActorId,
        BlobHashes,
        IsStub,
        RevisionGraph is { } graph ? new RevisionGraphFields(graph.Owner, graph.Parent, graph.MergedFrom) : null,
        RemovalVersion is { } version ? new RemovalVersion(version) : null,
        PurgeRoot,
        PurgedRevision is { } stub
            ? new RevisionStub(stub.Revision, new RevisionGraphFields(stub.Graph.Owner, stub.Graph.Parent, stub.Graph.MergedFrom), stub.Hlc, stub.Origin)
            : null);
}

/// <summary>The stub a purge of a revision or version carries (X-6): the revision, its graph fields, its HLC and its coordinates.</summary>
public sealed record WireStub(EntityRef Revision, WireGraph Graph, Hlc Hlc, Coordinates Origin);

/// <summary>The version of the exchange's protocol, carried in every handshake.</summary>
public static class ReplicationProtocol
{
    public const int Version = 1;

    /// <summary>How many changes a batch carries when the puller names no limit.</summary>
    public const int DefaultBatchLimit = 100;
}
