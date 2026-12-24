using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// What crosses between instances is bytes: UTF-8 JSON. A change is written out and read back
// field by field, so no instance shares an object with another.

internal static class Wire
{
    public static ExchangeMessage Message(JsonObject content) => new(Encoding.UTF8.GetBytes(content.ToJsonString()));

    public static JsonObject Read(ExchangeMessage message) =>
        (JsonObject)JsonNode.Parse(Encoding.UTF8.GetString(message.Content.Span))!;

    public static JsonObject Write(ChangeEnvelope change)
    {
        return new JsonObject
        {
            ["Id"] = change.Id.Value.ToString("D", CultureInfo.InvariantCulture),
            ["Site"] = change.Coordinates.Origin.Value.ToString("D", CultureInfo.InvariantCulture),
            ["Inc"] = change.Coordinates.Incarnation.Value.ToString("D", CultureInfo.InvariantCulture),
            ["Seq"] = change.Coordinates.Sequence.Value,
            ["P"] = change.Hlc.PhysicalMilliseconds,
            ["L"] = (long)change.Hlc.Logical,
            ["At"] = change.CreatedAt.UtcTicks,
            ["Kind"] = change.EntityType.Name,
            ["Entity"] = change.EntityId.Value.ToString("D", CultureInfo.InvariantCulture),
            ["Scope"] = Payload.RefArray(change.PurgeScope.Entities),
            ["Op"] = change.Operation.Name,
            ["Body"] = change.Payload,
            ["Deps"] = Payload.RefArray(change.Dependencies),
            ["Actor"] = change.ActorId?.Value.ToString("D", CultureInfo.InvariantCulture),
            ["Blobs"] = new JsonArray([.. change.BlobHashes.Select(b => (JsonNode?)b.ToString())]),
            ["Stub"] = change.IsStub,
            ["Graph"] = change.RevisionGraph is { } graph
                ? new JsonObject
                {
                    ["Owner"] = Payload.Ref(graph.Owner),
                    ["Parent"] = graph.Parent?.Value.ToString("D", CultureInfo.InvariantCulture),
                    ["Merged"] = new JsonArray([.. graph.MergedFrom.Select(m => (JsonNode?)m.Value.ToString("D", CultureInfo.InvariantCulture))]),
                }
                : null,
            ["RV"] = change.RemovalVersion?.Value,
            ["Root"] = Payload.RefOrNull(change.PurgeRoot),
            ["Purged"] = change.PurgedRevision is { } stub ? WriteStub(stub) : null,
        };
    }

    private static JsonObject WriteStub(RevisionStub stub) => new()
    {
        ["Rev"] = Payload.Ref(stub.Revision),
        ["Owner"] = Payload.Ref(stub.Graph.Owner),
        ["Parent"] = stub.Graph.Parent?.Value.ToString("D", CultureInfo.InvariantCulture),
        ["Merged"] = new JsonArray([.. stub.Graph.MergedFrom.Select(m => (JsonNode?)m.Value.ToString("D", CultureInfo.InvariantCulture))]),
        ["P"] = stub.Hlc.PhysicalMilliseconds,
        ["L"] = (long)stub.Hlc.Logical,
        ["Site"] = stub.Origin.Origin.Value.ToString("D", CultureInfo.InvariantCulture),
        ["Inc"] = stub.Origin.Incarnation.Value.ToString("D", CultureInfo.InvariantCulture),
        ["Seq"] = stub.Origin.Sequence.Value,
    };

    private static RevisionStub ReadStub(JsonNode node)
    {
        var site = new SiteId(Guid.Parse((string)node["Site"]!));
        var incarnation = new IncarnationId(Guid.Parse((string)node["Inc"]!));
        return new RevisionStub(
            Payload.ParseRef((string)node["Rev"]!),
            new RevisionGraphFields(
                Payload.ParseRef((string)node["Owner"]!),
                node["Parent"] is { } parent ? new EntityId(Guid.Parse((string)parent!)) : null,
                new ValueSet<EntityId>(((JsonArray)node["Merged"]!).Select(m => new EntityId(Guid.Parse((string)m!))))),
            new Hlc((long)node["P"]!, (uint)(long)node["L"]!, site, incarnation),
            new Coordinates(site, incarnation, new Sequence((long)node["Seq"]!)));
    }

    public static ChangeEnvelope ReadChange(JsonNode node)
    {
        var site = new SiteId(Guid.Parse((string)node["Site"]!));
        var incarnation = new IncarnationId(Guid.Parse((string)node["Inc"]!));
        var coordinates = new Coordinates(site, incarnation, new Sequence((long)node["Seq"]!));
        var graph = node["Graph"] is JsonObject g
            ? new RevisionGraphFields(
                Payload.ParseRef((string)g["Owner"]!),
                g["Parent"] is { } parent ? new EntityId(Guid.Parse((string)parent!)) : null,
                new ValueSet<EntityId>(((JsonArray)g["Merged"]!).Select(m => new EntityId(Guid.Parse((string)m!)))))
            : null;
        return new ChangeEnvelope(
            new ChangeId(Guid.Parse((string)node["Id"]!)),
            coordinates,
            new Hlc((long)node["P"]!, (uint)(long)node["L"]!, site, incarnation),
            new DateTimeOffset((long)node["At"]!, TimeSpan.Zero),
            new EntityKind((string)node["Kind"]!),
            new EntityId(Guid.Parse((string)node["Entity"]!)),
            new PurgeScope(((JsonArray)node["Scope"]!).Select(n => Payload.ParseRef((string)n!))),
            new OperationKind((string)node["Op"]!),
            (bool)node["Stub"]! ? null : (string?)node["Body"],
            new ValueSet<EntityRef>(((JsonArray)node["Deps"]!).Select(n => Payload.ParseRef((string)n!))),
            node["Actor"] is { } actor ? new EntityId(Guid.Parse((string)actor!)) : null,
            new ValueSet<ContentHash>(((JsonArray)node["Blobs"]!).Select(b => ContentHash.Parse((string)b!))),
            (bool)node["Stub"]!,
            graph,
            node["RV"] is { } removal ? new RemovalVersion((int)removal) : null,
            node["Root"] is { } root ? Payload.ParseRef((string)root!) : null,
            node["Purged"] is { } purged ? ReadStub(purged) : null);
    }
}
