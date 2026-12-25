using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Derived;
using static Alexandria.Replication.Apply.Rule;

namespace Alexandria.Replication.Apply;

/// <summary>
/// The rules of derived data: chunking configurations and embedding spaces, content-addressed rows
/// two sites can create (N-2, G-2); the publication of a generation with its chunks, whose contest
/// the origin of the source wins (G-1, G-3); and an embedding set, judged against rows in the fixed
/// order of D-4 and decided against the vectors held by G-4. The scope of a generation and of a set is
/// its source and the source's page or document (X-9).
/// </summary>
internal static class DerivedRules
{
    public static IEnumerable<ChangeRule> All() =>
    [
        Of<ChunkingConfigurationPayload>(EntityKind.ChunkingConfiguration, OperationKind.Create, ScopeRow.Empty, CreateConfiguration),
        Of<EmbeddingSpacePayload>(EntityKind.EmbeddingSpace, OperationKind.Create, ScopeRow.Empty, CreateSpace),
        new GenerationRule(),
        new EmbeddingSetRule(),
    ];

    /// <summary>A chunking configuration: no register, only its coordinates and creation time to contest (N-2).</summary>
    private static Task<ChangeDisposition> CreateConfiguration(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<ChunkingConfigurationPayload>(change);
        var row = new ChunkingConfigurationRow
        {
            Id = change.EntityId,
            Tokenizer = p.Tokenizer,
            TargetTokens = p.TargetTokens,
            TokenCap = p.TokenCap,
            Overlap = p.Overlap,
            CreatedAt = change.CreatedAt,
            OriginHlc = change.Hlc,
            Origin = change.Coordinates,
        };
        return RowRules.CreateContested(context, change.EntityId, change, row, (held, _) => (held, false), (_, written) => written);
    }

    /// <summary>
    /// An embedding space: no register; its other fields, the probe vectors and the site that computed
    /// them among them, follow the creation from the lowest site id (N-2).
    /// </summary>
    private static Task<ChangeDisposition> CreateSpace(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<EmbeddingSpacePayload>(change);
        var row = new EmbeddingSpaceRow
        {
            Id = change.EntityId,
            Backend = p.Backend,
            ModelIdentity = p.ModelIdentity,
            Settings = p.Settings,
            Dimensions = p.Dimensions,
            ProbeVectors = p.ProbeVectors,
            ProbeSiteId = change.Coordinates.Origin,
            OriginHlc = change.Hlc,
            Origin = change.Coordinates,
        };
        return RowRules.CreateContested(context, change.EntityId, change, row, (held, _) => (held, false), (_, written) => written);
    }
}

/// <summary>
/// <c>DerivationGeneration.PublishGeneration</c> (G-1, G-3, D-7). The row and its complete chunk set
/// are written together, so a row exists only with its chunks at the site that publishes or receives
/// it. A publication of a row the site holds with the same coordinates is the same publication
/// arriving again: replayed. Any other is an independent creation of the row (D-7 case 2), never
/// rejected: the publication from the origin site of the source wins, then the one from the lowest
/// site id, then the lower HLC; a winner takes the output hash, the publisher, the coordinates, the
/// HLC and the creation time together, and is applied; a loser alters nothing and is superseded.
/// Where the winner's text differs, the loser's chunks are replaced and the vectors of its text are
/// discarded (derived rows replaced, K-3), and both outcomes record that two texts met here, which
/// the alert of G-3 names. A site holds chunks only under the hash its row records (G-8), so a
/// publication whose chunks do not give the hash it carries, or have not the form a site publishes, is
/// rejected before any of that, and nothing of it is stored in these rows (D-7); and so is one that
/// contradicts itself, holds a text that R-9 refuses, or gives another page or document than its source has.
/// </summary>
internal sealed class GenerationRule() : ChangeRule(EntityKind.DerivationGeneration, OperationKind.PublishGeneration, ScopeRow.DerivedData)
{
    public override IReadOnlyList<EntityKind> ReplacesDerivedRowsOf { get; } = [EntityKind.Chunk, EntityKind.Embedding];

    /// <summary>
    /// A publication reads when its payload does and no chunk or heading in it is null. Whether it agrees
    /// with itself, and its chunks have the form a site publishes and give the hash it carries, is judged
    /// apart (D-7): no later build would find that they do, so waiting for one would be for good.
    /// </summary>
    public override bool CanRead(ChangeEnvelope change) =>
        PayloadReader.CanRead<GenerationPayload>(change)
        && Payload<GenerationPayload>(change) is var p
        && p.Chunks.All(c => c is not null && c.Heading.All(h => h is not null));

    /// <summary>Its scope names its source and the page or document it gives, and its identifier is of what it gives (X-9, G-1).</summary>
    public override bool ContradictsItself(ChangeEnvelope change) =>
        Payload<GenerationPayload>(change) is var p
        && (!change.PurgeScope.Contains(p.Source)
            || !change.PurgeScope.Contains(p.Root)
            || change.EntityId != DerivedIds.Generation(p.Source, p.ExtractorVersion, p.ChunkerVersion, p.ConfigId));

    /// <summary>The form of G-3, a text that R-9 refuses, the hash, and the page or document the source has, in that order (D-7).</summary>
    public override async Task<RejectionReason?> Refuses(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<GenerationPayload>(change);
        return !p.Chunks.All(ChunkContent.IsWhole) ? RejectionReason.MalformedChunk
            : p.Chunks.Any(RefusedText.IsIn) ? RejectionReason.Fault
            : GenerationOutput.OfChunks(p.Chunks) != p.OutputHash ? RejectionReason.WrongOutputHash
            : await SourceOrigin.HasOtherRoot(context, p.Source, p.Root) ? RejectionReason.Fault
            : null;
    }

    /// <summary>Every publication creates or contests the row; it needs only its source (D-1).</summary>
    public override bool IsCreation(ChangeEnvelope change) => true;

    public override async Task<ChangeDisposition> Apply(IRuleContext context, ChangeEnvelope change)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(change);
        var p = Payload<GenerationPayload>(change);
        var held = await context.Find<DerivationGenerationRow>(change.EntityId);
        if (held is null)
        {
            context.Add(RowOf(change, p));
            foreach (var chunk in ChunksOf(change, p))
            {
                context.Add(chunk);
            }

            await context.Hold(Holding(await context.GenerationStore(change.EntityId), change.EntityId, p.Source, context.RunTime));
            context.Arrived.Add(change.Entity);
            context.GenerationEvents.Add(p.Source);
            return ChangeDisposition.Applied;
        }

        if (held.Origin == change.Coordinates)
        {
            return ChangeDisposition.Replayed;
        }

        var record = await context.GenerationStore(held.Id);
        var differs = held.OutputHash != p.OutputHash;
        var origin = await SourceOrigin.Of(context, held.Source) ?? change.Coordinates.Origin;
        if (!OriginContest.Wins(change.Coordinates, change.Hlc, held.Origin, held.Hlc, origin))
        {
            if (differs && record is not { OutputDiffered: true })
            {
                var known = record ?? new GenerationStoreRow { GenerationId = held.Id, Source = held.Source, ChunksPresent = false, HeldSinceRunTime = context.RunTime };
                await context.Hold(known with { OutputDiffered = true });
            }

            return ChangeDisposition.Superseded;
        }

        context.Replace(held with
        {
            OutputHash = p.OutputHash,
            PublishedBySiteId = change.Coordinates.Origin,
            CreatedAt = change.CreatedAt,
            Hlc = change.Hlc,
            Origin = change.Coordinates,
        });

        // The winner's chunks, under the same identifiers (G-1): the loser's text is replaced, and the
        // same text takes the winner's coordinates (N-3). The vectors of a losing text go (G-3).
        var chunks = (await context.ChunksOf(held.Id)).ToDictionary(c => c.Ordinal);
        foreach (var chunk in ChunksOf(change, p))
        {
            if (!chunks.Remove(chunk.Ordinal, out var old))
            {
                context.Add(chunk);
            }
            else if (old != chunk)
            {
                context.Replace(chunk);
            }
        }

        foreach (var extra in chunks.Values)
        {
            context.RemoveDerived(extra);
        }

        foreach (var vector in (await context.EmbeddingsOf(held.Id)).Where(v => v.OutputHash != p.OutputHash))
        {
            context.RemoveDerived(vector);
        }

        var kept = Holding(record, held.Id, held.Source, context.RunTime) with { DerivedHash = null, PeerLacksChunks = false };
        await context.Hold(differs ? kept with { OutputDiffered = true } : kept);
        context.GenerationEvents.Add(held.Source);
        return ChangeDisposition.Applied;
    }

    private static DerivationGenerationRow RowOf(ChangeEnvelope change, GenerationPayload p) => new()
    {
        Id = change.EntityId,
        Source = p.Source,
        SourceRoot = p.Root,
        ExtractorVersion = p.ExtractorVersion,
        ChunkerVersion = p.ChunkerVersion,
        ConfigId = p.ConfigId,
        OutputHash = p.OutputHash,
        PublishedBySiteId = change.Coordinates.Origin,
        CreatedAt = change.CreatedAt,
        Hlc = change.Hlc,
        Origin = change.Coordinates,
    };

    /// <summary>The chunk rows of a publication, which share its coordinates (N-3).</summary>
    public static IEnumerable<ChunkRow> ChunksOf(ChangeEnvelope change, GenerationPayload p) =>
        p.Chunks.Select((chunk, ordinal) =>
            ChunkRow.Of(change.EntityId, ordinal, DerivedIds.Chunk(change.EntityId, ordinal), chunk, change.Coordinates));

    /// <summary>The record of a generation whose chunks this site now holds: the one kept, or one made now.</summary>
    private static GenerationStoreRow Holding(GenerationStoreRow? record, EntityId generation, EntityRef source, RunningTime runTime) =>
        (record ?? new GenerationStoreRow { GenerationId = generation, Source = source, ChunksPresent = true, HeldSinceRunTime = runTime }) with { ChunksPresent = true };
}

/// <summary>
/// <c>EmbeddingSet.PublishEmbeddings</c>, judged in the fixed order of D-4: its steps 1 and 2 are the
/// purge check and the dependencies (the source and the space) every change passes first (D-7);
/// then steps 3 to 8 discard and 9 waits, with the source as what its wait is indexed by, so that
/// it is judged again when a generation of the source is published, embedded or collected here.
/// Applied at step 6, its vectors are decided against those held, one per chunk and space (G-4): a
/// held vector of another text is replaced; between two of the same text, the one from the origin
/// site of the source wins, then the lowest site id, then the lower HLC.
/// </summary>
internal sealed class EmbeddingSetRule() : ChangeRule(EntityKind.EmbeddingSet, OperationKind.PublishEmbeddings, ScopeRow.DerivedData)
{
    public override IReadOnlyList<EntityKind> ReplacesDerivedRowsOf { get; } = [EntityKind.Embedding];

    /// <summary>A set reads when its payload does and none of its vectors is null.</summary>
    public override bool CanRead(ChangeEnvelope change) =>
        PayloadReader.CanRead<EmbeddingSetPayload>(change)
        && Payload<EmbeddingSetPayload>(change).Vectors.All(v => v is { Vector: not null });

    /// <summary>
    /// Its scope names its source and the page or document it gives, its generation is the one of the
    /// source, versions and configuration it gives, and its identifier is of its generation and space (X-9,
    /// G-1, N-2).
    /// </summary>
    public override bool ContradictsItself(ChangeEnvelope change) =>
        Payload<EmbeddingSetPayload>(change) is var p
        && (!change.PurgeScope.Contains(p.Source)
            || !change.PurgeScope.Contains(p.Root)
            || p.GenerationId != DerivedIds.Generation(p.Source, p.ExtractorVersion, p.ChunkerVersion, p.ConfigId)
            || change.EntityId != DerivedIds.EmbeddingSet(p.GenerationId, p.SpaceId));

    /// <summary>
    /// The page or document it gives is held to the one its source's row has, after step 2 of D-4 and before
    /// step 3 (D-7). The generation's row is not asked: it may not be here yet.
    /// </summary>
    public override async Task<RejectionReason?> Refuses(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<EmbeddingSetPayload>(change);
        return await SourceOrigin.HasOtherRoot(context, p.Source, p.Root) ? RejectionReason.Fault : null;
    }

    /// <summary>A set has no row of its own to need (D-1): its dependencies are its source and its space.</summary>
    public override bool IsCreation(ChangeEnvelope change) => true;

    public override async Task<RuleWait?> Waits(IRuleContext context, ChangeEnvelope change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var judged = await EmbeddingSets.Judge(context, Payload<EmbeddingSetPayload>(change));
        return judged.Decision == SetDecision.Await
            ? new RuleWait(BufferReason.AwaitingGeneration, new ValueSet<EntityRef>([judged.Source]))
            : null;
    }

    public override async Task<ChangeDisposition> Apply(IRuleContext context, ChangeEnvelope change)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(change);
        var p = Payload<EmbeddingSetPayload>(change);
        var judged = await EmbeddingSets.Judge(context, p);
        if (EmbeddingSetJudgement.DiscardStep(judged.Decision) is { } step)
        {
            return ChangeDisposition.Discarded(step);
        }

        if (judged.Decision != SetDecision.Apply)
        {
            throw new InvalidOperationException($"The embedding set at {change.Coordinates} waits (D-4 step 9) and is applied by no rule.");
        }

        return await EmbeddingSets.Store(context, change, p, judged);
    }
}

/// <summary>The judgement of an embedding set (D-4) and the storing of its vectors (G-4), shared by its rule and the local write.</summary>
internal static class EmbeddingSets
{
    /// <summary>What D-4 decided of a set, with the generation row and the source's origin it decided from.</summary>
    public sealed record Judged(SetDecision Decision, EntityRef Source, DerivationGenerationRow? Row, SiteId? Origin);

    /// <summary>D-4, steps 3 to 9, for a set whose purge check and dependencies have passed.</summary>
    public static async Task<Judged> Judge(IDerivedReads rows, EmbeddingSetPayload set)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(set);
        var source = await DerivedFacts.Source(rows, set.Source);
        var served = (await rows.SpaceRoles()).Any(r => r.SpaceId == set.SpaceId && r.Role is EmbeddingSpaceRole.Active or EmbeddingSpaceRole.Warming);
        var allowed = source is { IsCurrent: true, IsLive: true }
            && Embeddability.AllowsSpace(await DerivedFacts.Policy(rows, source), await DerivedFacts.Profiles(rows), set.SpaceId);
        var configuration = await DerivedFacts.ActiveConfiguration(rows);
        var generations = await rows.GenerationsOf(set.Source);
        var key = new GenerationKey(set.GenerationId, set.ConfigId, set.ExtractorVersion, set.ChunkerVersion);
        var higher = false;
        foreach (var generation in generations.Where(g => LexicalSelection.Compare(GenerationKey.Of(g), key, configuration) > 0))
        {
            if (await DerivedFacts.FullyEmbedded(rows, generation, set.SpaceId))
            {
                higher = true;
                break;
            }
        }

        var row = generations.FirstOrDefault(g => g.Id == set.GenerationId);
        var chunksHeld = row is not null && await rows.GenerationStore(row.Id) is { ChunksPresent: true };
        var facts = new SetFacts(
            served,
            allowed,
            higher,
            row?.OutputHash,
            row is not null && source is not null && row.PublishedBySiteId == source.Origin,
            chunksHeld,
            DerivedFacts.LexicallyActive(generations, configuration)?.Id == set.GenerationId);
        return new Judged(EmbeddingSetJudgement.Decide(facts, set.OutputHash), set.Source, row, source?.Origin);
    }

    /// <summary>
    /// Step 6: stores the set's vectors on the chunks held, decided one by one against those held by
    /// G-4. Applied when it wrote any; replayed when every vector it carries is held with its own
    /// coordinates; superseded when it lost to every vector held.
    /// </summary>
    public static async Task<ChangeDisposition> Store(IRuleContext context, ChangeEnvelope change, EmbeddingSetPayload set, Judged judged)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(change);
        var (writes, replay) = await Decide(context, set, judged, change.Coordinates, change.Hlc);
        foreach (var (written, replaces) in writes)
        {
            if (replaces)
            {
                context.Replace(written);
            }
            else
            {
                context.Add(written);
            }
        }

        if (writes.Count != 0)
        {
            context.GenerationEvents.Add(judged.Source);
            return ChangeDisposition.Applied;
        }

        return replay ? ChangeDisposition.Replayed : ChangeDisposition.Superseded;
    }

    /// <summary>Whether a set published now, at <paramref name="coordinates"/> and <paramref name="hlc"/>, would write any vector (G-4).</summary>
    public static async Task<bool> WouldWrite(IDerivedReads rows, EmbeddingSetPayload set, Judged judged, Coordinates coordinates, Hlc hlc) =>
        (await Decide(rows, set, judged, coordinates, hlc)).Writes.Count != 0;

    /// <summary>
    /// G-4, chunk by chunk: the vectors the set writes, each with whether it replaces one held, and
    /// whether every vector it carries is held already with its own coordinates (a replay).
    /// </summary>
    private static async Task<(IReadOnlyList<(EmbeddingRow Row, bool Replaces)> Writes, bool Replay)> Decide(
        IDerivedReads rows, EmbeddingSetPayload set, Judged judged, Coordinates coordinates, Hlc hlc)
    {
        var row = judged.Row ?? throw new InvalidOperationException("A set applied at D-4 step 6 has its generation row.");
        var origin = judged.Origin ?? coordinates.Origin;
        var chunks = (await rows.ChunksOf(row.Id)).ToDictionary(c => c.Ordinal);
        var held = (await rows.EmbeddingsOf(row.Id)).Where(v => v.EmbeddingSpaceId == set.SpaceId).ToDictionary(v => v.ChunkId);
        var writes = new List<(EmbeddingRow, bool)>();
        var replay = true;
        foreach (var vector in set.Vectors)
        {
            if (!chunks.TryGetValue(vector.Ordinal, out var chunk))
            {
                continue;
            }

            var written = new EmbeddingRow
            {
                Id = DerivedIds.Embedding(chunk.Id, set.SpaceId),
                ChunkId = chunk.Id,
                EmbeddingSpaceId = set.SpaceId,
                GenerationId = row.Id,
                OutputHash = set.OutputHash,
                Vector = vector.Vector,
                Hlc = hlc,
                Origin = coordinates,
            };
            if (!held.TryGetValue(chunk.Id, out var existing))
            {
                writes.Add((written, false));
                replay = false;
            }
            else if (existing.Origin != coordinates)
            {
                replay = false;
                if (existing.OutputHash != set.OutputHash || OriginContest.Wins(coordinates, hlc, existing.Origin, existing.Hlc, origin))
                {
                    writes.Add((written, true));
                }
            }
        }

        return (writes, replay);
    }
}

/// <summary>
/// What a source's row says of it: its origin site (G-3, G-4), the site its row's coordinates name, and
/// the page or document it belongs to (X-9), which never changes.
/// </summary>
internal static class SourceOrigin
{
    /// <summary>The page or document the source belongs to, by its row; null when this site holds no row of it, or only a stub.</summary>
    public static async Task<EntityRef?> RootOf(IDerivedReads rows, EntityRef source)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (source.Kind == EntityKind.PageRevision)
        {
            return await rows.Find<PageRevisionRow>(source.Id) is { IsStub: false } revision ? new EntityRef(EntityKind.Page, revision.PageId) : null;
        }

        if (source.Kind == EntityKind.DocumentVersion)
        {
            return await rows.Find<DocumentVersionRow>(source.Id) is { IsStub: false } version ? new EntityRef(EntityKind.Document, version.DocumentId) : null;
        }

        return source.Kind == EntityKind.Attachment && await rows.Find<AttachmentRow>(source.Id) is { } attachment
            ? new EntityRef(EntityKind.Page, attachment.PageId)
            : null;
    }

    /// <summary>Whether the source's row, which the dependency check has found here, has another page or document than <paramref name="given"/> (D-7).</summary>
    public static async Task<bool> HasOtherRoot(IDerivedReads rows, EntityRef source, EntityRef given) =>
        await RootOf(rows, source) is { } root && root != given;

    public static async Task<SiteId?> Of(IDerivedReads rows, EntityRef source)
    {
        ReplicatedRow? row = source.Kind == EntityKind.PageRevision ? await rows.Find<PageRevisionRow>(source.Id)
            : source.Kind == EntityKind.DocumentVersion ? await rows.Find<DocumentVersionRow>(source.Id)
            : source.Kind == EntityKind.Attachment ? await rows.Find<AttachmentRow>(source.Id)
            : null;
        return row?.OriginSite;
    }
}
