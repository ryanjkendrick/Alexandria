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
    Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken);
}

/// <summary>
/// The messages between sites, as JSON in the form of <see cref="CoreJson"/>, each naming its kind.
/// Every message carries the wall clock of its sender, the puller's in a request and the responder's
/// in an answer, either of which may corroborate the other side's (T-5). Package P0-9 adds the
/// handshake, the batches and their answers as further kinds.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "Kind")]
[JsonDerivedType(typeof(IncarnationsRequest), "IncarnationsRequest")]
[JsonDerivedType(typeof(IncarnationsAnswer), "IncarnationsAnswer")]
[JsonDerivedType(typeof(RefusedAnswer), "Refused")]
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
    : ReplicationMessage(WallClock);

/// <summary>One incarnation as a responder reports it.</summary>
public sealed record ReportedIncarnation(SiteId Site, IncarnationId Incarnation, bool IsCurrent, Sequence Head, Hlc? AdoptionHlc, Sequence? Fence)
{
    [JsonIgnore]
    public OriginStream Stream => new(Site, Incarnation);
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
}

/// <summary>A refusal of a request.</summary>
public sealed record RefusedAnswer(DateTimeOffset WallClock, RefusalReason Reason) : ReplicationMessage(WallClock);
