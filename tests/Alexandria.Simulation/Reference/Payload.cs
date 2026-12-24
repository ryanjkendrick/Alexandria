using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Alexandria.Simulation.Reference;

// The reference model's own payload format: JSON, with references written "Kind:guid". Every
// reading of a payload goes through the functions here, so the recomputation reads like the rules.

internal static class Payload
{
    public static string Ref(EntityRef reference) =>
        reference.Kind.Name + ":" + reference.Id.Value.ToString("D", CultureInfo.InvariantCulture);

    public static EntityRef ParseRef(string text)
    {
        var split = text.IndexOf(':', StringComparison.Ordinal);
        return new EntityRef(new EntityKind(text[..split]), new EntityId(Guid.Parse(text[(split + 1)..])));
    }

    public static JsonNode? RefOrNull(EntityRef? reference) => reference is { } r ? Ref(r) : null;

    public static bool Has(JsonObject body, string name) => body.ContainsKey(name);

    public static string Str(JsonObject body, string name) => (string)body[name]!;

    /// <summary>A text that a body may leave out.</summary>
    public static string? StrOrNull(JsonObject body, string name) => (string?)body[name];

    public static bool Flag(JsonObject body, string name) => (bool)body[name]!;

    public static EntityRef Reference(JsonObject body, string name) => ParseRef((string)body[name]!);

    public static EntityRef? ReferenceOrNull(JsonObject body, string name) =>
        body[name] is { } node ? ParseRef((string)node!) : null;

    public static EntityId Id(JsonObject body, string name) => new(Guid.Parse((string)body[name]!));

    public static IEnumerable<EntityRef> References(JsonObject body, string name) =>
        body[name] is JsonArray array ? array.Select(n => ParseRef((string)n!)) : [];

    public static JsonArray RefArray(IEnumerable<EntityRef> references) => [.. references.Select(r => (JsonNode?)Ref(r))];

    public static string StreamKey(OriginStream stream) =>
        stream.Site.Value.ToString("D", CultureInfo.InvariantCulture) + "/" + stream.Incarnation.Value.ToString("D", CultureInfo.InvariantCulture);

    public static OriginStream ParseStream(string text)
    {
        var parts = text.Split('/');
        return new OriginStream(new SiteId(Guid.Parse(parts[0])), new IncarnationId(Guid.Parse(parts[1])));
    }

    public static JsonObject WriteMap(IEnumerable<KeyValuePair<OriginStream, Sequence>> map)
    {
        var result = new JsonObject();
        foreach (var (stream, sequence) in map)
        {
            result[StreamKey(stream)] = sequence.Value;
        }

        return result;
    }

    public static IEnumerable<KeyValuePair<OriginStream, Sequence>> ReadMap(JsonObject? map) =>
        map is null ? [] : map.Select(e => new KeyValuePair<OriginStream, Sequence>(ParseStream(e.Key), new Sequence((long)e.Value!)));

    public static JsonObject WriteHlc(Hlc hlc) => new()
    {
        ["P"] = hlc.PhysicalMilliseconds,
        ["L"] = (long)hlc.Logical,
        ["S"] = hlc.Site.Value.ToString("D", CultureInfo.InvariantCulture),
        ["I"] = hlc.Incarnation.Value.ToString("D", CultureInfo.InvariantCulture),
    };

    public static Hlc ReadHlc(JsonNode node) => new(
        (long)node["P"]!,
        (uint)(long)node["L"]!,
        new SiteId(Guid.Parse((string)node["S"]!)),
        new IncarnationId(Guid.Parse((string)node["I"]!)));
}

/// <summary>Identifiers of rows that two sites can create independently (N-2): a version-8 UUID from the SHA-256 of a tag and length-prefixed inputs.</summary>
internal static class RowIds
{
    public static EntityId Derived(string tag, params string[] inputs)
    {
        using var stream = new MemoryStream();
        Append(stream, tag);
        foreach (var input in inputs)
        {
            Append(stream, input);
        }

        return DerivedIdentifier.Of(stream.ToArray());
    }

    public static string NormaliseName(string name) => name.Trim().ToLowerInvariant();

    public static EntityId Label(string normalisedName) => Derived("Label", normalisedName);

    public static EntityId Relation(string kind, string first, string second) => Derived(kind, first, second);

    private static void Append(MemoryStream stream, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        stream.Write(BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(bytes.Length)));
        stream.Write(bytes);
    }

    /// <summary>A password is stored as its SHA-256: the model has no randomness of its own, so no salt.</summary>
    public static string PasswordHash(string password) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(password)));
}
