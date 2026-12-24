using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Derived;

namespace Alexandria.Replication.Sites;

// The local writes of derived data: content-addressed configurations and spaces (N-2, G-2), the
// role a space has at this site (G-5, G-7), a generation published or derived again by this site's
// ingestion (G-1, G-3, G-8), and an embedding set published by its embedding job (D-4, G-4, G-5).

/// <summary>Chunking settings, from which a configuration's identifier is derived (G-2).</summary>
public sealed record ChunkingSettingsRequest(string Tokenizer, int TargetTokens, int TokenCap, int Overlap);

/// <summary>An embedding space's identity and settings (N-2), and its dimensions.</summary>
public sealed record EmbeddingSpaceRequest(ModelBackend Backend, string ModelIdentity, string Settings, int Dimensions);

/// <summary>What a derivation did: the generation, the output hash of this derivation, and whether chunks are held under the generation from it.</summary>
public sealed record GenerationPublication(EntityRef Generation, ContentHash OutputHash, bool ChunksStored);

/// <summary>
/// Creates a chunking configuration. Its identifier is derived from its settings (G-2), so a
/// configuration this site holds already is not created again: the write returns it and logs nothing
/// (N-2: a creation of a derived row the site holds writes what differs, and nothing differs).
/// </summary>
public sealed class CreateChunkingConfigurationWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, ChunkingSettingsRequest settings)
    : LocalWrite<EntityRef>(environment, runTime)
{
    private EntityRef _configuration;
    private bool _exists;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (settings is null || string.IsNullOrWhiteSpace(settings.Tokenizer) || settings.TargetTokens <= 0 || settings.TokenCap < settings.TargetTokens || settings.Overlap < 0)
        {
            return WriteRefusal.Invalid;
        }

        _configuration = new EntityRef(
            EntityKind.ChunkingConfiguration, DerivedIds.ChunkingConfiguration(settings.Tokenizer, settings.TargetTokens, settings.TokenCap, settings.Overlap));
        _exists = await reader.Find<ChunkingConfigurationRow>(_configuration.Id, cancellationToken) is not null;
        return null;
    }

    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        if (!_exists)
        {
            await writer.Record(
                _configuration,
                OperationKind.Create,
                new ChunkingConfigurationPayload(settings.Tokenizer, settings.TargetTokens, settings.TokenCap, settings.Overlap),
                actor);
        }

        return _configuration;
    }

    protected override bool ShouldCommit(StampedWriter writer) => writer.Logged.Count != 0;
}

/// <summary>
/// Creates an embedding space, its identifier derived from its backend, model identity and settings
/// (N-2), with the probe vectors this site computed (<paramref name="probeVectors"/>, from the
/// composition root's router). A space this site holds already is not created again and logs nothing.
/// </summary>
public sealed class CreateEmbeddingSpaceWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EmbeddingSpaceRequest space, ContentHash probeVectors)
    : LocalWrite<EntityRef>(environment, runTime)
{
    private EntityRef _space;
    private bool _exists;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (space is null || string.IsNullOrWhiteSpace(space.ModelIdentity) || space.Settings is null || space.Dimensions <= 0)
        {
            return WriteRefusal.Invalid;
        }

        _space = new EntityRef(EntityKind.EmbeddingSpace, DerivedIds.EmbeddingSpace(space.Backend, space.ModelIdentity, space.Settings));
        _exists = await reader.Find<EmbeddingSpaceRow>(_space.Id, cancellationToken) is not null;
        return null;
    }

    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        if (!_exists)
        {
            await writer.Record(
                _space, OperationKind.Create, new EmbeddingSpacePayload(space.Backend, space.ModelIdentity, space.Settings, space.Dimensions, probeVectors), actor);
        }

        return _space;
    }

    protected override bool ShouldCommit(StampedWriter writer) => writer.Logged.Count != 0;
}

/// <summary>
/// Sets the role a space has at this site and the exact profile this site runs for it (site-local),
/// and writes the spaces this site serves, those active or warming, to its own <c>Site</c> row in the
/// same transaction (R-7, G-7). Making a space active is a cut-over: the space active before it is
/// retired, and while another space is active the cut-over waits, refused, until every source
/// embeddable in the new space has its lexically active generation fully embedded there (G-5). A
/// cut-over and a retirement are audited.
/// </summary>
public sealed class SetEmbeddingRoleWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityId space, EntityId profile, EmbeddingSpaceRole role)
    : LocalWrite<bool>(environment, runTime)
{
    private IReadOnlyList<EmbeddingSpaceStateRow> _roles = [];
    private SiteRow? _own;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (await reader.Find<EmbeddingSpaceRow>(space, cancellationToken) is null
            || await reader.Find<ModelProfileRow>(profile, cancellationToken) is not { Role: ModelRole.Embedding } running
            || running.EmbeddingSpaceId != space
            || await reader.Find<SiteRow>(new EntityId(Environment.Site.Value), cancellationToken) is not { } own)
        {
            return WriteRefusal.Invalid;
        }

        _own = own;
        _roles = await reader.SpaceRoles(cancellationToken);
        var cutOver = role == EmbeddingSpaceRole.Active && _roles.Any(r => r.SpaceId != space && r.Role == EmbeddingSpaceRole.Active);
        return cutOver && !await EverySourceEmbedded(new ReaderReads(reader, cancellationToken), reader, cancellationToken) ? WriteRefusal.Invalid : null;
    }

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var now = writer.Stamp.WallClock;
        var roles = _roles.ToDictionary(r => r.SpaceId);
        if (role == EmbeddingSpaceRole.Active)
        {
            foreach (var other in roles.Values.Where(r => r.SpaceId != space && r.Role == EmbeddingSpaceRole.Active).ToList())
            {
                roles[other.SpaceId] = other with { Role = EmbeddingSpaceRole.Retired, UpdatedAt = now };
            }
        }

        roles[space] = new EmbeddingSpaceStateRow { SpaceId = space, ProfileId = profile, Role = role, UpdatedAt = now };
        foreach (var row in roles.Values.Where(r => !_roles.Contains(r)))
        {
            await writer.Data.Put(row, cancellationToken);
        }

        var own = _own!;
        var served = new ValueSet<EntityId>(roles.Values.Where(r => r.Role is EmbeddingSpaceRole.Active or EmbeddingSpaceRole.Warming).Select(r => r.SpaceId));
        await writer.Record(
            own.Entity,
            OperationKind.Update,
            new SitePayload(own.Name, own.CreatedAt, own.CurrentIncarnation, own.CurrentIncarnationHlc, own.RetiredIncarnations, served),
            actor: null);
        if (role != EmbeddingSpaceRole.Warming)
        {
            await writer.Audit(
                AuditClass.Administrative,
                AuditActions.EmbeddingRoleChanged,
                actor,
                new EntityRef(EntityKind.EmbeddingSpace, space),
                new { Space = space, Profile = profile, Role = role });
        }

        // A space no longer served makes no generation semantically active here, and one served
        // now may: the record of inactivity of every generation is brought up to date (G-6).
        writer.Context.Activity.NoteEverySource();
        return true;
    }

    /// <summary>Whether every source embeddable in the space has its lexically active generation fully embedded in it here (G-5, cut-over).</summary>
    private async Task<bool> EverySourceEmbedded(IDerivedReads rows, ISiteReader reader, CancellationToken cancellationToken)
    {
        var configuration = await DerivedFacts.ActiveConfiguration(rows);
        foreach (var source in (await reader.All<DerivationGenerationRow>(cancellationToken)).Select(g => g.Source).Distinct().Order())
        {
            if (await DerivedFacts.Source(rows, source) is not { } facts)
            {
                continue;
            }

            var lexical = DerivedFacts.LexicallyActive(await rows.GenerationsOf(source), configuration);
            if ((await DerivedFacts.EmbeddableIn(rows, facts, lexical)).Contains(space) && !await DerivedFacts.FullyEmbedded(rows, lexical!, space))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// What this site's ingestion does with a derivation of a source (G-1, G-3, G-8). Where no row of the
/// generation exists, it publishes it with its chunks. Where one exists and this site is the origin
/// site of the source and another site published the row, it publishes its own derivation over it
/// (G-3; ruling R2), and stores its chunks under the hash its publication records. Otherwise the row
/// is final here: a derivation with the row's hash stores the chunks if this site lacks them and
/// publishes nothing; one with another hash stores nothing and publishes nothing, and is recorded,
/// so that this site asks its peer for the chunk set (G-8). The write is refused as purged when its
/// source or the source's page or document is (X-2), before anything is validated.
/// </summary>
public sealed class PublishGenerationWrite(
    SiteEnvironment environment,
    Func<RunningTime> runTime,
    BuildProfile build,
    EntityId actor,
    EntityRef source,
    EntityRef root,
    int extractorVersion,
    int chunkerVersion,
    EntityId configuration,
    IReadOnlyList<ChunkContent> chunks) : LocalWrite<GenerationPublication>(environment, runTime)
{
    private EntityRef _generation;
    private ContentHash _hash;
    private DerivationGenerationRow? _held;
    private bool _publishes;
    private bool _stored;

    protected override BuildProfile? Build => build;

    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([source, root]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (chunks is null || !chunks.All(IsWhole) || extractorVersion < 0 || chunkerVersion < 0
            || await reader.Find<ChunkingConfigurationRow>(configuration, cancellationToken) is null
            || await SourceRoot(reader, cancellationToken) != root)
        {
            return WriteRefusal.Invalid;
        }

        _generation = new EntityRef(EntityKind.DerivationGeneration, DerivedIds.Generation(source, extractorVersion, chunkerVersion, configuration));
        _hash = GenerationOutput.OfChunks(chunks);
        _held = await reader.Find<DerivationGenerationRow>(_generation.Id, cancellationToken);
        var origin = await SourceOrigin.Of(new ReaderReads(reader, cancellationToken), source);
        _publishes = _held is null || (origin == Environment.Site && _held.PublishedBySiteId != Environment.Site);
        return null;
    }

    protected override async Task<GenerationPublication> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        if (_publishes)
        {
            await writer.Record(
                _generation,
                OperationKind.PublishGeneration,
                new GenerationPayload(source, root, extractorVersion, chunkerVersion, configuration, _hash, new ValueList<ChunkContent>(chunks)),
                actor,
                new ValueSet<EntityRef>([source]),
                belongsTo: [source, root]);
            _stored = true;
            return new GenerationPublication(_generation, _hash, true);
        }

        // A derivation of a generation whose row is final here (G-8).
        var held = _held!;
        var context = writer.Context;
        var record = await context.GenerationStore(held.Id)
            ?? new GenerationStoreRow { GenerationId = held.Id, Source = held.Source, ChunksPresent = false, HeldSinceRunTime = writer.RunTime };
        if (_hash != held.OutputHash)
        {
            // Recorded only where this site lacks the chunks: one that holds them under the row's
            // hash has nothing to obtain, and keeps them.
            if (!record.ChunksPresent && (record.DerivedHash != _hash || record.PeerLacksChunks))
            {
                await context.Hold(record with { DerivedHash = _hash, PeerLacksChunks = false });
                _stored = true;
            }

            return new GenerationPublication(_generation, _hash, false);
        }

        if (!record.ChunksPresent)
        {
            foreach (var (chunk, ordinal) in chunks.Select((chunk, ordinal) => (chunk, ordinal)))
            {
                context.Add(ChunkRow.Of(held.Id, ordinal, DerivedIds.Chunk(held.Id, ordinal), chunk, held.Origin));
            }

            await context.Hold(record with { ChunksPresent = true, DerivedHash = null, PeerLacksChunks = false });
            context.GenerationEvents.Add(held.Source);
            _stored = true;
        }
        else if (record.DerivedHash is not null)
        {
            await context.Hold(record with { DerivedHash = null, PeerLacksChunks = false });
            _stored = true;
        }

        return new GenerationPublication(_generation, _hash, true);
    }

    protected override bool ShouldCommit(StampedWriter writer) => _stored;

    /// <summary>
    /// Whether a chunk has everything the data model gives it. A page is counted from 1, because the output
    /// hash writes 0 for none.
    /// </summary>
    private static bool IsWhole(ChunkContent? chunk) =>
        chunk is { Text: not null, Heading: not null, Location: { LocationSchemeVersion: >= 0 } location, TokenCount: >= 0 }
        && chunk.Heading.All(h => h is not null)
        && IsPoint(location.Start)
        && IsPoint(location.End);

    private static bool IsPoint(ChunkPoint? point) => point is { Page: null or >= 1, Block: not null, Offset: >= 0 };

    /// <summary>The page or document the source belongs to, by its row; null when this site holds no row of it, or only a stub.</summary>
    private async Task<EntityRef?> SourceRoot(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (source.Kind == EntityKind.PageRevision)
        {
            return await reader.Find<PageRevisionRow>(source.Id, cancellationToken) is { IsStub: false } revision ? new EntityRef(EntityKind.Page, revision.PageId) : null;
        }

        if (source.Kind == EntityKind.DocumentVersion)
        {
            return await reader.Find<DocumentVersionRow>(source.Id, cancellationToken) is { IsStub: false } version ? new EntityRef(EntityKind.Document, version.DocumentId) : null;
        }

        return source.Kind == EntityKind.Attachment && await reader.Find<AttachmentRow>(source.Id, cancellationToken) is { } attachment
            ? new EntityRef(EntityKind.Page, attachment.PageId)
            : null;
    }
}

/// <summary>
/// What this site's embedding job publishes: the vectors of a generation's chunks in a space, as the
/// exact profile this site runs for the space computes them (<paramref name="embed"/>), carrying the
/// output hash of the text embedded, by default that of the chunks held, which are held only under
/// the row's hash (G-8). It is refused as purged when its source or the source's page or document is
/// (X-2); and as invalid when the site holds no row or no chunks of the generation, or the space is
/// not active or warming here, or the project's policy does not allow the profile this site runs for
/// it, to which alone the text may be sent, or the source is not embeddable in the space, its
/// lexically active generation empty among other reasons (G-5; decision 80). The set is judged as D-4 and G-4 would judge it at
/// a receiver, here: one that would write no vector, because D-4 would discard it or every vector
/// loses to one held of that generation in that space, is refused as invalid (decisions 51 and 52).
/// Published, it takes its source off the queue for local embedding in the space.
/// </summary>
public sealed class PublishEmbeddingsWrite(
    SiteEnvironment environment,
    Func<RunningTime> runTime,
    BuildProfile build,
    EntityId actor,
    EntityRef source,
    EntityRef root,
    EntityId generation,
    EntityId space,
    ContentHash? embeddedOutputHash,
    Func<ChunkRow, byte[]> embed) : LocalWrite<bool>(environment, runTime)
{
    private DerivationGenerationRow? _row;
    private IReadOnlyList<ChunkRow> _chunks = [];

    protected override BuildProfile? Build => build;

    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>([source, root]);

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        var rows = new ReaderReads(reader, cancellationToken);
        if (await reader.Find<DerivationGenerationRow>(generation, cancellationToken) is not { } row || row.Source != source || row.SourceRoot != root
            || await reader.Find<EmbeddingSpaceRow>(space, cancellationToken) is null
            || (await reader.SpaceRoles(cancellationToken)).FirstOrDefault(r => r.SpaceId == space && r.Role is EmbeddingSpaceRole.Active or EmbeddingSpaceRole.Warming) is not { } served
            || await reader.Find<ModelProfileRow>(served.ProfileId, cancellationToken) is not { } running
            || await DerivedFacts.Source(rows, source) is not { } facts
            || !Embeddability.MayCompute(await DerivedFacts.Policy(rows, facts), ProfileFacts.Of(running))
            || await reader.GenerationStore(generation, cancellationToken) is not { ChunksPresent: true })
        {
            return WriteRefusal.Invalid;
        }

        // G-5 (decision 80, finding 153): the source must be embeddable in the space, its lexically
        // active generation with at least one chunk, whichever generation the set is of. Step 4 of
        // D-4, which judges the set below, reads only currency, liveness and the policy.
        var lexical = DerivedFacts.LexicallyActive(await rows.GenerationsOf(source), await DerivedFacts.ActiveConfiguration(rows));
        if (!(await DerivedFacts.EmbeddableIn(rows, facts, lexical)).Contains(space))
        {
            return WriteRefusal.Invalid;
        }

        _row = row;
        _chunks = await reader.ChunksOf(generation, cancellationToken);
        return _chunks.Count == 0 ? WriteRefusal.Invalid : null;
    }

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var row = _row!;
        var set = new EmbeddingSetPayload(
            source,
            generation,
            space,
            row.ExtractorVersion,
            row.ChunkerVersion,
            row.ConfigId,
            embeddedOutputHash ?? row.OutputHash,
            new ValueList<EmbeddedChunk>(_chunks.Select(c => new EmbeddedChunk(c.Ordinal, embed(c)))));
        // A local publication that would write no vector is refused as invalid, whatever the reason
        // (G-5, D-4, the contract; decisions 51 and 52, the fuzzer's 85 and 104): D-4's judgement
        // would discard the set, as for a source that is not embeddable in the space (superseded,
        // deleted, orphaned, or its project's policy forbidding the space), or the site holds that
        // generation's vectors in that space already.
        var judged = await EmbeddingSets.Judge(writer.Context, set);
        if (judged.Decision != SetDecision.Apply
            || !await EmbeddingSets.WouldWrite(writer.Context, set, judged, writer.Stamp.Next, writer.Hlc))
        {
            RefusedWhileWriting = WriteRefusal.Invalid;
            return false;
        }

        await writer.Record(
            new EntityRef(EntityKind.EmbeddingSet, DerivedIds.EmbeddingSet(generation, space)),
            OperationKind.PublishEmbeddings,
            set,
            actor,
            new ValueSet<EntityRef>([source, new EntityRef(EntityKind.EmbeddingSpace, space)]),
            belongsTo: [source, root]);
        await writer.Data.RemoveDueEmbedding(source, space, cancellationToken);
        return true;
    }

    protected override bool ShouldCommit(StampedWriter writer) => writer.Logged.Count != 0;
}
