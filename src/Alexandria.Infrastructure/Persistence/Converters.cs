using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Alexandria.Infrastructure.Persistence;

// How the Core value types are stored, the same on both providers: identifiers as UUIDs, sequences
// and durations as 64-bit integers, an HLC as its 42 ordered bytes (HlcEncoding), times as UTC ticks
// (exact on both providers, where a provider's own time type would round), kinds as text, and value
// collections as JSON in the form of CoreJson. No provider-specific type.

internal sealed class SiteIdConverter() : ValueConverter<SiteId, Guid>(v => v.Value, v => new SiteId(v));

internal sealed class IncarnationIdConverter() : ValueConverter<IncarnationId, Guid>(v => v.Value, v => new IncarnationId(v));

internal sealed class EntityIdConverter() : ValueConverter<EntityId, Guid>(v => v.Value, v => new EntityId(v));

internal sealed class ChangeIdConverter() : ValueConverter<ChangeId, Guid>(v => v.Value, v => new ChangeId(v));

internal sealed class BootIdConverter() : ValueConverter<BootId, Guid>(v => v.Value, v => new BootId(v));

internal sealed class SequenceConverter() : ValueConverter<Sequence, long>(v => v.Value, v => new Sequence(v));

internal sealed class HlcConverter() : ValueConverter<Hlc, byte[]>(v => HlcEncoding.ToBytes(v), v => HlcEncoding.FromBytes(v));

internal sealed class EntityKindConverter() : ValueConverter<EntityKind, string>(v => v.Name, v => new EntityKind(v));

internal sealed class OperationKindConverter() : ValueConverter<OperationKind, string>(v => v.Name, v => new OperationKind(v));

internal sealed class EntityRefConverter() : ValueConverter<EntityRef, string>(v => CoreJson.FormatEntity(v), v => CoreJson.ParseEntity(v));

internal sealed class RunningTimeConverter() : ValueConverter<RunningTime, long>(v => v.Elapsed.Ticks, v => new RunningTime(TimeSpan.FromTicks(v)));

internal sealed class DurationConverter() : ValueConverter<TimeSpan, long>(v => v.Ticks, v => TimeSpan.FromTicks(v));

/// <summary>Times are UTC, as the injected wall clock gives them; stored as UTC ticks, read back at offset zero.</summary>
internal sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(
    v => v.UtcTicks,
    v => new DateTimeOffset(v, TimeSpan.Zero));

internal sealed class JsonConverter<T>() : ValueConverter<T, string>(v => CoreJson.Serialize(v), v => CoreJson.Deserialize<T>(v));

/// <summary>A content hash as its 64 lower-case hexadecimal digits.</summary>
internal sealed class ContentHashConverter() : ValueConverter<ContentHash, string>(v => v.ToString(), v => ContentHash.Parse(v));
