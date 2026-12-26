using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;
using ChunkContent = Alexandria.Core.Storage.ChunkContent;

namespace Alexandria.Simulation.Reference;

// The faults a test puts into an instance or in its way (the contract on Forgery, ForgeInLog, ForgeHeldChunks, ForgeServedChunks and ForgeSeed). None of it is a procedure of the
// product, and nothing here decides anything a rule decides: what is forged is judged elsewhere as anything another site sent.

internal sealed partial class SiteLogic
{
    /// <summary>
    /// The kinds of row that have an update, a stub of one included (decision 55, finding 127), which a second write forges, and for each the texts of its creation that its row shows:
    /// the first of them that the creation gives says something else in the second write. The row of a document version shows no content, which belongs to the blob store and gives the
    /// hash and the size beside it; its file's name is a text of its own.
    /// </summary>
    private static readonly Dictionary<string, string[]> s_textsOfTheRow = new()
    {
        ["PageRevision"] = ["Content"],
        ["DocumentVersion"] = ["FileName"],
        ["Message"] = ["Content"],
        ["AuditEvent"] = ["Action"],
        ["Project"] = ["Name"],
        ["Page"] = ["Title"],
        ["Document"] = ["Title"],
        ["Principal"] = ["DisplayName"],
        ["LocalCredential"] = ["PasswordHash", "SignInName"],
        ["ModelProfile"] = ["Name"],
    };

    /// <summary>A forged change: built from an original, admitted and judged like any received change, moving no cursor.</summary>
    public BatchOutcome ReceiveForged(ChangeEnvelope original, Forgery forgery)
    {
        const long Beyond = 1_000_000_000;
        var content = Forged(original, forgery);

        // Every forgery has coordinates of its own, unless its kind reuses coordinates on purpose (the contract on Forgery). The sequence is drawn from a count of the
        // forgeries this instance was ever given, beyond any sequence an origin reaches, and not from the original's sequence, so that forgeries of two changes of one
        // stream never meet. The count is part of the store, so an instance restored from a backup goes on from the count its backup holds; a sequence the log already
        // holds in that stream is passed over all the same.
        var coordinates = original.Coordinates;
        if (forgery is not Forgery.ReusedCoordinates)
        {
            do
            {
                coordinates = original.Coordinates with { Sequence = new Sequence(Beyond + ++Store.Forgeries) };
            }
            while (Store.Records.Any(r => r.Envelope.Coordinates == coordinates));
        }

        // A forged counter at its largest value (ruling of P0-17, round ten): the HLC a faulty or hostile peer may send.
        var hlc = forgery is Forgery.MaximalCounter
            ? new Hlc(original.Hlc.PhysicalMilliseconds, uint.MaxValue, original.Hlc.Site, original.Hlc.Incarnation)
            : original.Hlc;
        var envelope = InPlaceOf(content, new ChangeId(Context.Sources.Identifiers.NewVersion7()), coordinates, hlc, original.CreatedAt);
        var fromBuffer = new List<DeliveredChange>();
        var delivered = Admit(envelope, false, fromBuffer);
        JudgeWhatWaited(fromBuffer); // D-5: what waited for it is judged at the end of the transaction that brings it.
        return new BatchOutcome(ExchangeResult.Completed, new ValueList<DeliveredChange>([delivered])) { FromBuffer = new ValueList<DeliveredChange>(fromBuffer) };
    }

    /// <summary>
    /// The contract on ForgeInLog: the row the log holds of a change says what the forged change says, under the identifier, coordinates, HLC and creation time it had, and "nothing
    /// else at the instance changes ... and nothing there judges it". The model computes its rows from the changes it holds, so what it computes from stays, and the row of the log
    /// is kept beside it (<see cref="ChangeRecord.LogRow"/>).
    /// </summary>
    public void ForgeInLog(ChangeRef change, ChangeEnvelope original, Forgery forgery)
    {
        if (forgery is Forgery.ReusedCoordinates or Forgery.MaximalCounter)
        {
            throw new ArgumentException($"{forgery.GetType().Name} is about coordinates or clocks alone, and is not defined for a row of the log.", nameof(forgery));
        }

        var record = Store.Records.Single(r => r.Envelope.Id == change.Id);
        var held = record.LogRow;
        if (record.LogForm != StoredForm.Whole || held.Operation == OperationKind.Purge || (!record.Own && record.Disposition is null))
        {
            throw new ArgumentException("A change is forged in a log that holds it whole, and is no purge, stub or change in the buffer.", nameof(change));
        }

        record.ForgedRow = InPlaceOf(Forged(original, forgery), held.Id, held.Coordinates, held.Hlc, held.CreatedAt);
        record.ForgedForm = ChangeRecord.FormOf(record.ForgedRow, PurgedNow());
    }

    /// <summary>
    /// What the original says, as the forgery alters it: "the same change but for what it names". The names of values are the data model's ("What a publication and an embedding set
    /// give of themselves"); the source's page or document stands in the model's payload as <c>Root</c>. A forgery that the model does not know, or that is not defined for the
    /// change, is a fault of the test and is thrown: a delivery of the original would pass for one of the forgery.
    /// </summary>
    private static ChangeEnvelope Forged(ChangeEnvelope original, Forgery forgery)
    {
        switch (forgery)
        {
            case Forgery.OtherCoordinates or Forgery.ReusedCoordinates or Forgery.MaximalCounter:
                return original;
            case Forgery.SecondWrite:
                if (original.Operation == OperationKind.Purge || !s_textsOfTheRow.TryGetValue(original.EntityType.Name, out var texts))
                {
                    throw NotKnown();
                }

                return With(original, operation: OperationKind.Update, payload: original.IsStub ? original.Payload : Altered(original, body => SayOtherwise(body, texts)), keepsPurge: false);
            case Forgery.ExtraDependency extra:
                return original.IsStub ? original : With(original, dependencies: original.Dependencies.Add(extra.Dependency)); // a stub carries no dependency.
            case Forgery.Publication publication:
                Require(original.Operation == OperationKind.PublishGeneration);
                return With(original, payload: Altered(original, body =>
                {
                    body["Chunks"] = HeldChunk.WriteAll(HeldChunk.Of(publication.Chunks));
                    body["OutputHash"] = publication.OutputHash.ToString();
                }));
            case Forgery.NullValue empty:
                Require(IsDerived());
                var member = empty.Value switch
                {
                    "Source" or "OutputHash" => empty.Value,
                    "SourceRoot" => "Root",
                    _ => throw NotKnown(),
                };
                return With(original, payload: Altered(original, body => body[member] = null));
            case Forgery.UnknownMember unknown:
                Require(original is { IsStub: false, Payload: not null });
                return With(original, payload: Altered(original, body => body.Add(unknown.Name, "from a later build")));
            case Forgery.OtherScope other:
                return With(original, scope: other.Scope);
            case Forgery.OtherSourceRoot other:
                Require(IsDerived());
                var right = Payload.Reference(Body(original), "Root");
                return With(
                    original,
                    payload: Altered(original, body => body["Root"] = Payload.Ref(other.Root)),
                    scope: new PurgeScope(original.PurgeScope.Entities.Select(e => e == right ? other.Root : e)));
            case Forgery.OtherIdentifier other:
                Require(IsDerived());
                return With(original, id: other.Identifier);
            case Forgery.OtherGeneration other:
                Require(original.Operation == OperationKind.PublishEmbeddings);
                return With(original, id: other.SetIdentifier, payload: Altered(original, body => body["Generation"] = Payload.Ref(other.Generation)));
            default:
                throw NotKnown();
        }

        // "Writing other content to the row the original created": the payload keeps its members, and one text says something else.
        void SayOtherwise(JsonObject body, string[] texts)
        {
            if (texts.FirstOrDefault(t => Reading.Text(body[t]) is not null) is { } text)
            {
                body[text] = $"forged {Payload.Str(body, text)}";
            }
            else if (body["Redacted"] is not null)
            {
                // X-7: a message in its redacted form has no content to say otherwise, and stays redacted; whose it was is what its row still says of it.
                body["Role"] = Payload.Str(body, "Role") == nameof(MessageRole.User) ? nameof(MessageRole.Assistant) : nameof(MessageRole.User);
            }
            else
            {
                throw NotKnown();
            }
        }

        bool IsDerived() => !original.IsStub && (original.Operation == OperationKind.PublishGeneration || original.Operation == OperationKind.PublishEmbeddings);

        void Require(bool defined)
        {
            if (!defined || original.IsStub)
            {
                throw NotKnown();
            }
        }

        ArgumentException NotKnown() => new($"The model has no forgery {forgery} of a change {original.Type}.", nameof(forgery));
    }

    private static JsonObject Body(ChangeEnvelope change) => (JsonObject)JsonNode.Parse(change.Payload!)!;

    private static string Altered(ChangeEnvelope change, Action<JsonObject> alter)
    {
        var body = Body(change);
        alter(body);
        return body.ToJsonString();
    }

    private static ChangeEnvelope With(
        ChangeEnvelope change, EntityId? id = null, PurgeScope? scope = null, OperationKind? operation = null, string? payload = null, ValueSet<EntityRef>? dependencies = null, bool keepsPurge = true) =>
        new(
            change.Id,
            change.Coordinates,
            change.Hlc,
            change.CreatedAt,
            change.EntityType,
            id ?? change.EntityId,
            scope ?? change.PurgeScope,
            operation ?? change.Operation,
            payload ?? change.Payload,
            dependencies ?? change.Dependencies,
            change.ActorId,
            change.BlobHashes,
            change.IsStub,
            change.RevisionGraph,
            keepsPurge ? change.RemovalVersion : null,
            keepsPurge ? change.PurgeRoot : null,
            keepsPurge ? change.PurgedRevision : null);

    /// <summary>What <paramref name="content"/> says, as the change of this identifier, at these coordinates and with this HLC and creation time.</summary>
    private static ChangeEnvelope InPlaceOf(ChangeEnvelope content, ChangeId id, Coordinates coordinates, Hlc hlc, DateTimeOffset createdAt) =>
        new(
            id,
            coordinates,
            hlc,
            createdAt,
            content.EntityType,
            content.EntityId,
            content.PurgeScope,
            content.Operation,
            content.Payload,
            content.Dependencies,
            content.ActorId,
            content.BlobHashes,
            content.IsStub,
            content.RevisionGraph,
            content.RemovalVersion,
            content.PurgeRoot,
            content.PurgedRevision);

    /// <summary>The contract on ForgeHeldChunks: the rows of the chunks hold these, under the same hash; the generation's row and the vectors stay.</summary>
    public void ForgeHeldChunks(EntityRef generation, ValueList<ChunkContent> chunks)
    {
        var held = Store.Chunks[generation.Id];
        if (held.Chunks.Count != chunks.Count || chunks.Any(c => c?.Text is null))
        {
            throw new ArgumentException("As many chunks are forged as the instance holds, and only a location or a heading trail can hold a null.", nameof(chunks));
        }

        Store.Chunks[generation.Id] = held with { Chunks = HeldChunk.Of(chunks) };
    }

    /// <summary>The contract on ForgeServedChunks: "from now on it answers every request for the generation's chunk set (G-8) with these chunks, whatever it holds".</summary>
    public void ForgeServedChunks(EntityRef generation, ValueList<ChunkContent> chunks) => Store.ForgedServed[generation.Id] = HeldChunk.Of(chunks);
}
