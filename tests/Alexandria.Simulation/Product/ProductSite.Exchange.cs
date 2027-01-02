using System.Text.Json;
using System.Text.Json.Nodes;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Product;

// The exchange: each step of a pull, the product's own loop, the responder, and a forged delivery.
// The forgery is built here from the original change, as a faulty or hostile peer would build it;
// the product admits and judges it like any received change.
public sealed partial class ProductSiteHost
{
    /// <summary>The first sequence a forgery takes in its original's stream: one its origin will never reach.</summary>
    private const long ForgedSequences = 1L << 62;

    /// <summary>
    /// The sequences each instance of a site forges in: a span of its own, by its instance number, so
    /// that every forgery has coordinates of its own, as the contract gives it. An instance restored
    /// from a backup holds the forgeries of the instance it was taken from, and numbering from the
    /// start of the same span would give a new forgery the coordinates of one it already holds (the
    /// fuzzer's c62).
    /// </summary>
    private const long ForgeriesPerInstance = 1L << 40;

    private long _forgeries;

    /// <summary>The chunk sets this instance serves falsely from now on (<see cref="ForgeServedChunks"/>), by generation.</summary>
    private readonly Dictionary<EntityId, ValueList<ChunkContent>> _servedFalsely = [];

    /// <summary>What the last handshake with each peer was answered, which the batches of its pull are given (K-1), as the product's own pull loop gives it.</summary>
    private readonly Dictionary<SiteId, PulledAnswer?> _answers = [];

    public async Task<PullHandshake> OpenPull(IPeerChannel responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        var handshake = await _site.OpenPull(PeerOf(responder), LinkTo(responder));
        _answers[PeerOf(responder)] = handshake.Answer;
        if (handshake.Outcome != ExchangeOutcome.Unreachable)
        {
            Reached(responder);
        }

        return new PullHandshake(Map(handshake.Outcome))
        {
            Streams = new ValueList<StreamExtent>(handshake.Streams.Select(s => new StreamExtent(s.Stream, s.After, s.Through))),
            FromBuffer = Map(handshake.FromBuffer),
            ResponderFenced = handshake.ResponderFenced,
            PullerFenced = handshake.PullerFenced,
        };
    }

    /// <summary>
    /// One batch. With <see cref="StreamFetch.StopAfterApplying"/> the instance crashes after
    /// applying that many changes, inside the transaction that applied the last of them, which
    /// rolls back. Each purge is a transaction of its own (X-4), so what committed before the last
    /// purge's boundary stays (decision 59).
    /// </summary>
    public async Task<BatchOutcome> PullChanges(IPeerChannel responder, StreamFetch fetch)
    {
        ArgumentNullException.ThrowIfNull(responder);
        ArgumentNullException.ThrowIfNull(fetch);
        var crash = fetch.StopAfterApplying is { } count ? new Crash(count) : null;
        try
        {
            var batch = await _site.PullChanges(PeerOf(responder), LinkTo(responder), fetch.Stream, fetch.Through, fetch.Limit, crash, _answers.GetValueOrDefault(PeerOf(responder)));
            if (crash is not null && batch.Outcome == ExchangeOutcome.Completed)
            {
                // A batch that brought nothing to apply ends with the stop all the same.
                return new BatchOutcome(ExchangeResult.PullerStopped, ValueList<DeliveredChange>.Empty);
            }

            return new BatchOutcome(Map(batch.Outcome), Map(batch.Delivered)) { FromBuffer = Map(batch.FromBuffer) };
        }
        catch (CrashException)
        {
            return new BatchOutcome(ExchangeResult.PullerStopped, ValueList<DeliveredChange>.Empty);
        }
    }

    public async Task<ChunkSetOutcome> PullChunkSets(IPeerChannel responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        var chunks = await _site.PullChunkSets(PeerOf(responder), LinkTo(responder));
        return new ChunkSetOutcome(new ValueList<EntityRef>(chunks.ChunkSetsObtained)) { Result = Map(chunks.Outcome), FromBuffer = Map(chunks.FromBuffer) };
    }

    public async Task<DeliveryReport> PullEverything(IPeerChannel responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        var pull = await _site.Pull(PeerOf(responder), LinkTo(responder));
        if (pull.Outcome != ExchangeOutcome.Unreachable)
        {
            Reached(responder);
        }

        return new DeliveryReport(Context.Instance, responder.Peer, Map(pull.Outcome), Map(pull.Delivered))
        {
            FromBuffer = Map(pull.FromBuffer),
            ChunkSetsObtained = new ValueList<EntityRef>(pull.ChunkSetsObtained),
            ResponderFenced = pull.ResponderFenced,
            PullerFenced = pull.PullerFenced,
        };
    }

    public async Task<ExchangeMessage> Respond(SiteId caller, ExchangeMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var asked = request.Content.ToArray();
        var answer = await _site.Respond(caller, asked);
        return new ExchangeMessage(_servedFalsely.Count == 0 ? answer : ServedFalsely(asked, answer));
    }

    /// <summary>An answer to a request for chunk sets with the forged sets in place of what the product gave of those generations; any other as it is.</summary>
    private byte[] ServedFalsely(byte[] request, byte[] answer)
    {
        if (ReplicationMessage.TryFromBytes(request) is not ChunkSetsRequest asked || ReplicationMessage.TryFromBytes(answer) is not ChunkSetsAnswer given)
        {
            return answer;
        }

        var forged = asked.Wanted.Where(w => _servedFalsely.ContainsKey(w.Generation)).ToList();
        return (given with
        {
            Served =
            [
                .. given.Served.Where(s => !_servedFalsely.ContainsKey(s.Generation)),
                .. forged.Select(w => new ServedChunkSet(w.Generation, w.OutputHash, [.. _servedFalsely[w.Generation]])),
            ],
        }).ToBytes();
    }

    public Task ForgeServedChunks(EntityRef generation, ValueList<ChunkContent> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        _servedFalsely[generation.Id] = chunks;
        return Task.CompletedTask;
    }

    /// <summary>The logged row keeps what the contract names, and takes everything else of the forged change.</summary>
    public Task ForgeInLog(ChangeRef change, ChangeEnvelope original, Forgery forgery)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(forgery);
        if (forgery is Forgery.ReusedCoordinates or Forgery.MaximalCounter)
        {
            throw new NotSupportedException($"The forgery {forgery.GetType().Name} is of coordinates or a clock, and is not defined in a log.");
        }

        var forged = Altered(original, forgery);
        return Damage(async (writer, cancellationToken) =>
        {
            var held = await writer.ChangeById(change.Id, cancellationToken)
                ?? throw new InvalidOperationException($"{Context.Instance} does not hold {change}.");
            var buffered = (await writer.Buffer(cancellationToken)).Any(b => b.ChangeId == change.Id);
            if (held.IsStub || held.Operation == OperationKind.Purge || original.IsStub || buffered)
            {
                throw new InvalidOperationException($"{change} is a purge, a stub or a change in the buffer of {Context.Instance}: a forgery takes the place of a whole one.");
            }

            var envelope = new ChangeEnvelope(
                held.Id,
                held.Coordinates,
                held.Hlc,
                held.CreatedAt,
                original.EntityType,
                forged.Entity,
                forged.Scope,
                forged.Operation,
                forged.Payload,
                forged.Dependencies,
                original.ActorId,
                original.BlobHashes,
                isStub: false,
                original.RevisionGraph,
                original.RemovalVersion,
                original.PurgeRoot,
                original.PurgedRevision);
            writer.ReplaceChange(ChangeRow.From(envelope, held.StoredAt, held.StoredRunTime) with { Disposition = held.Disposition });
        });
    }

    public Task ForgeHeldChunks(EntityRef generation, ValueList<ChunkContent> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        return Damage(async (writer, cancellationToken) =>
        {
            var held = await writer.ChunksOf(generation.Id, cancellationToken);
            if (held.Count == 0 || held.Count != chunks.Count)
            {
                throw new InvalidOperationException($"{Context.Instance} holds {held.Count} chunks of {generation}, and the forgery names {chunks.Count}.");
            }

            foreach (var row in held)
            {
                writer.Replace(WithContent(row, chunks[row.Ordinal])
                    ?? throw new InvalidOperationException("A store holds no null for a whole chunk."));
            }
        });
    }

    /// <summary>
    /// Writes to the instance's rows as no procedure of the product does, in a transaction of a store opened beside
    /// the instance's own, so that it is no transaction of the instance to anyone who watches them.
    /// </summary>
    private async Task Damage(Func<ISiteWriter, CancellationToken, Task> damage)
    {
        await using var store = new EfSiteStore(ProductSite.SettingsOf(Context.Database));
        await store.Transactions.Run(new DamageTransaction(damage), CancellationToken.None);
    }

    private sealed class DamageTransaction(Func<ISiteWriter, CancellationToken, Task> damage) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            await damage(writer, cancellationToken);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    /// <summary>A chunk's row with another content under the same identifier, or null where the content is.</summary>
    internal static ChunkRow? WithContent(ChunkRow row, ChunkContent? content) =>
        content is null ? null : row with { Text = content.Text, Heading = content.Heading, Location = content.Location, TokenCount = content.TokenCount };

    public async Task<BatchOutcome> ReceiveForged(ChangeEnvelope original, Forgery forgery)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(forgery);
        var received = await _site.ReceiveOutOfStream(Forge(original, forgery));
        return new BatchOutcome(Map(received.Outcome), Map(received.Received)) { FromBuffer = Map(received.FromBuffer) };
    }

    /// <summary>
    /// A change no correct stream carries, from the original: a new identifier, at the original's
    /// coordinates or at coordinates of its stream that its origin will never reach, and with the
    /// original's HLC, which its incarnation stamped. A second write is an update of the row the
    /// original created, with other content.
    /// </summary>
    private ChangeEnvelope Forge(ChangeEnvelope original, Forgery forgery)
    {
        var id = new ChangeId(Context.Sources.Identifiers.NewVersion7());
        var beyond = original.Coordinates with { Sequence = new Sequence(ForgedSequences + (Context.Instance.Instance * ForgeriesPerInstance) + ++_forgeries) };
        var coordinates = forgery is Forgery.ReusedCoordinates ? original.Coordinates : beyond;
        var forged = Altered(original, forgery);
        var hlc = forgery is Forgery.MaximalCounter
            ? new Hlc(original.Hlc.PhysicalMilliseconds, uint.MaxValue, original.Hlc.Site, original.Hlc.Incarnation)
            : original.Hlc;
        return new ChangeEnvelope(
            id,
            coordinates,
            hlc,
            original.CreatedAt,
            original.EntityType,
            forged.Entity,
            forged.Scope,
            forged.Operation,
            forged.Payload,
            original.IsStub ? ValueSet<EntityRef>.Empty : forged.Dependencies,
            original.ActorId,
            original.BlobHashes,
            original.IsStub,
            original.RevisionGraph,
            original.RemovalVersion,
            original.PurgeRoot,
            original.PurgedRevision);
    }

    /// <summary>What a forgery may alter of what a change says.</summary>
    private sealed record Content(EntityId Entity, PurgeScope Scope, OperationKind Operation, string? Payload, ValueSet<EntityRef> Dependencies);

    /// <summary>
    /// What the original says, as the forgery alters it. Those of a publication and of an embedding set work on the
    /// payload as JSON, so that one can hold what the product's own types cannot; each names a member by the product's
    /// name for what the data model's table lists.
    /// </summary>
    private static Content Altered(ChangeEnvelope original, Forgery forgery)
    {
        var same = new Content(original.EntityId, original.PurgeScope, original.Operation, original.Payload, original.Dependencies);
        return forgery switch
        {
            Forgery.ReusedCoordinates or Forgery.OtherCoordinates or Forgery.MaximalCounter => same,
            Forgery.SecondWrite => same with
            {
                Operation = OperationKind.Update,

                // A stub has no content, and one with some would be another fault than a second write.
                Payload = original.IsStub ? null : Edited(original, json => WriteOther(original, json)),
            },
            Forgery.ExtraDependency extra => same with { Dependencies = original.Dependencies.Add(extra.Dependency) },
            Forgery.Publication p => same with
            {
                Payload = Edited(Require(original, OperationKind.PublishGeneration), json =>
                {
                    json[nameof(GenerationPayload.Chunks)] = NodeOf(p.Chunks);
                    json[nameof(GenerationPayload.OutputHash)] = NodeOf(p.OutputHash);
                }),
            },
            Forgery.NullValue n => same with { Payload = Edited(RequireDerived(original), json => json[MemberOf(n.Value)] = null) },
            Forgery.UnknownMember u => same with { Payload = Edited(original, json => json.Add(u.Name, true)) },
            Forgery.OtherScope s => same with { Scope = s.Scope },
            Forgery.OtherSourceRoot r => same with
            {
                Scope = RootOf(original) is { } right && original.PurgeScope.Entities.Contains(right)
                    ? new PurgeScope(new ValueSet<EntityRef>(original.PurgeScope.Entities.Where(e => e != right).Append(r.Root)))
                    : original.PurgeScope,
                Payload = Edited(original, json => json[nameof(GenerationPayload.Root)] = NodeOf(r.Root)),
            },
            Forgery.OtherIdentifier i => same with { Entity = RequireDerived(original) is not null ? i.Identifier : default },
            Forgery.OtherGeneration g => same with
            {
                Entity = g.SetIdentifier,
                Payload = Edited(
                    Require(original, OperationKind.PublishEmbeddings), json => json[nameof(EmbeddingSetPayload.GenerationId)] = NodeOf(g.Generation.Id)),
            },
            _ => throw new NotSupportedException($"The host does not know the forgery {forgery.GetType().Name}."),
        };
    }

    /// <summary>
    /// The member of a creation's payload that a second write says something else in: a text, so that the payload keeps
    /// the form of the creation.
    /// </summary>
    private static string TextOf(ChangeEnvelope original) =>
        original.EntityType == EntityKind.PageRevision ? nameof(RevisionPayload.Markdown)
        : original.EntityType == EntityKind.DocumentVersion ? nameof(VersionPayload.FileName)
        : original.EntityType == EntityKind.Message ? nameof(MessagePayload.Content)
        : original.EntityType == EntityKind.AuditEvent ? nameof(AuditEventPayload.Action)
        : throw new NotSupportedException($"The host knows no second write to a {original.EntityType}, which {original.Coordinates} is of.");

    /// <summary>
    /// Says something else in that text. A message in the redacted form (X-7) has none: its second write gives it another
    /// author's role, and stays in that form, since a payload with content would be none of a redacted message.
    /// </summary>
    private static void WriteOther(ChangeEnvelope original, JsonObject payload)
    {
        if (original.EntityType == EntityKind.Message && payload[nameof(MessagePayload.IsRedacted)]?.GetValue<bool>() == true)
        {
            var role = payload[nameof(MessagePayload.Role)].Deserialize<MessageRole>(CoreJson.Options);
            payload[nameof(MessagePayload.Role)] = NodeOf(role == MessageRole.User ? MessageRole.Assistant : MessageRole.User);
            return;
        }

        var member = TextOf(original);
        payload[member] = payload[member] is JsonValue text
            ? text.GetValue<string>() + ", written again"
            : throw new NotSupportedException($"The original has no {member} that a second write could give otherwise.");
    }

    /// <summary>The payload's member for a value the data model names.</summary>
    private static string MemberOf(string value) => value switch
    {
        "Source" => nameof(GenerationPayload.Source),
        "SourceRoot" => nameof(GenerationPayload.Root),
        "OutputHash" => nameof(GenerationPayload.OutputHash),
        _ => throw new NotSupportedException($"The host knows no value {value} of a publication or an embedding set."),
    };

    /// <summary>The page or document a publication or an embedding set gives its source.</summary>
    private static EntityRef? RootOf(ChangeEnvelope original) =>
        JsonNode.Parse(RequireDerived(original).Payload!)![nameof(GenerationPayload.Root)] is JsonValue root ? CoreJson.ParseEntity(root.GetValue<string>()) : null;

    private static ChangeEnvelope RequireDerived(ChangeEnvelope original) =>
        original.Operation == OperationKind.PublishEmbeddings ? original : Require(original, OperationKind.PublishGeneration);

    private static ChangeEnvelope Require(ChangeEnvelope original, OperationKind operation) =>
        original.Operation == operation && original.Payload is not null
            ? original
            : throw new NotSupportedException($"The forgery is defined for a change that is a {operation}, and {original.Coordinates} is a {original.Operation}.");

    private static JsonNode? NodeOf<T>(T value) => JsonSerializer.SerializeToNode(value, CoreJson.Options);

    private static string Edited(ChangeEnvelope original, Action<JsonObject> edit)
    {
        var payload = JsonNode.Parse(original.Payload ?? throw new NotSupportedException($"{original.Coordinates} has no payload to alter."))!.AsObject();
        edit(payload);
        return payload.ToJsonString();
    }

    private SiteId PeerOf(IPeerChannel channel) => Context.Directory.IdOf(channel.Peer);

    private static ExchangeResult Map(ExchangeOutcome outcome) => outcome switch
    {
        ExchangeOutcome.Completed => ExchangeResult.Completed,
        ExchangeOutcome.Unreachable => ExchangeResult.Unreachable,
        ExchangeOutcome.NotRegistered => ExchangeResult.NotRegistered,
        ExchangeOutcome.RefusedDeregistered => ExchangeResult.RefusedDeregistered,
        ExchangeOutcome.RefusedRuleVersion => ExchangeResult.RefusedRuleVersion,
        ExchangeOutcome.GoneBack => ExchangeResult.GoneBack,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };

    private static ValueList<DeliveredChange> Map(IEnumerable<ReceivedChange> received) =>
        new(received.Select(r => new DeliveredChange(new ChangeRef(r.Id, r.Coordinates, r.Hlc), r.Type)
        {
            Disposition = r.Disposition,
            Buffered = r.Buffered,
            MovedClock = r.MovedClock,
        }));

    /// <summary>The crash of <see cref="Pull.StopAfterApplying"/>: thrown inside the transaction applying the change, which rolls that transaction back.</summary>
    private sealed class Crash(int after) : IBatchObserver
    {
        public void Judged(int count, int total)
        {
            if (count >= after || count == total)
            {
                throw new CrashException();
            }
        }
    }

    private sealed class CrashException : Exception
    {
        public CrashException()
            : base("The instance stopped in the middle of a batch.")
        {
        }
    }
}
