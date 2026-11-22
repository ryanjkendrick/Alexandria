using System.Text;
using System.Text.Json;
using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Seeds;

/// <summary>
/// A seed export (replication document, "Seeding a new or rebuilt site"): the replicated tables
/// only, never a site-local row and never the change log, with the cursors the seeded site starts
/// from. UTF-8 JSON in the form of <see cref="CoreJson"/>, one array per replicated table, so a
/// later package that adds a replicated table adds an array, and a reader refuses a format or
/// version it does not know. <see cref="Clock"/> is the exporter's HLC at the export: the rows
/// carry HLCs up to it, so the seeded site's clock starts there (T-3). A reader refuses a member it
/// does not know, at any depth, rather than drop it: a seed from a later build is not half-read.
/// </summary>
public sealed record SeedDocument
{
    public const string FormatName = "alexandria-seed";

    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions s_strict = new(CoreJson.Options)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    public string Format { get; init; } = FormatName;

    public int Version { get; init; } = CurrentVersion;

    public required SiteId Exporter { get; init; }

    public required IncarnationId ExporterIncarnation { get; init; }

    public required DateTimeOffset ExportedAt { get; init; }

    public Hlc? Clock { get; init; }

    /// <summary>
    /// The exporter's own <c>SiteCounter</c> value for its current incarnation, and its applied
    /// watermarks for every other incarnation it knows, with the creation time of the change at each.
    /// </summary>
    public required IReadOnlyList<StartingCursor> StartingCursors { get; init; }

    public required SeedRows Rows { get; init; }

    public byte[] ToBytes() => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this, CoreJson.Options));

    public static SeedDocument FromBytes(ReadOnlySpan<byte> bytes)
    {
        var seed = JsonSerializer.Deserialize<SeedDocument>(bytes, s_strict)
            ?? throw new JsonException("The seed is empty.");
        return seed.Format == FormatName && seed.Version == CurrentVersion
            ? seed
            : throw new NotSupportedException($"This build reads {FormatName} version {CurrentVersion}, not {seed.Format} version {seed.Version}.");
    }
}

/// <summary>A cursor the seeded site starts from: received and applied up to <see cref="Sequence"/>.</summary>
public sealed record StartingCursor(OriginStream Stream, Sequence Sequence, DateTimeOffset? AppliedCreatedAt);

/// <summary>The replicated rows of a seed, one array per table, each in key order.</summary>
public sealed record SeedRows
{
    public IReadOnlyList<SiteRow> Sites { get; init; } = [];

    public IReadOnlyList<PrincipalRow> Principals { get; init; } = [];

    public IReadOnlyList<LocalCredentialRow> LocalCredentials { get; init; } = [];

    public IReadOnlyList<RoleAssignmentRow> RoleAssignments { get; init; } = [];

    public IReadOnlyList<ProjectRow> Projects { get; init; } = [];

    public IReadOnlyList<AuditEventRow> AuditEvents { get; init; } = [];

    /// <summary>Every row, table by table.</summary>
    public IEnumerable<ReplicatedRow> All() =>
        Sites.Cast<ReplicatedRow>().Concat(Principals).Concat(LocalCredentials).Concat(RoleAssignments).Concat(Projects).Concat(AuditEvents);

    /// <summary>
    /// The rows sorted into their tables. A row of a table the seed format does not hold fails the
    /// export rather than being left out of it.
    /// </summary>
    public static SeedRows Of(IEnumerable<ReplicatedRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var all = rows.ToList();
        var unknown = all.FirstOrDefault(r => r is not (SiteRow or PrincipalRow or LocalCredentialRow or RoleAssignmentRow or ProjectRow or AuditEventRow));
        if (unknown is not null)
        {
            throw new NotSupportedException($"The seed format holds no table for {unknown.GetType().Name}.");
        }

        return new SeedRows
        {
            Sites = [.. all.OfType<SiteRow>()],
            Principals = [.. all.OfType<PrincipalRow>()],
            LocalCredentials = [.. all.OfType<LocalCredentialRow>()],
            RoleAssignments = [.. all.OfType<RoleAssignmentRow>()],
            Projects = [.. all.OfType<ProjectRow>()],
            AuditEvents = [.. all.OfType<AuditEventRow>()],
        };
    }
}
