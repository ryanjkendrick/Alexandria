using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Core.Retention;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Derived;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

/// <summary>A source in a space: what the reconciler queues and what it removes the vectors of (G-7).</summary>
public readonly record struct SourceSpace(EntityRef Source, EntityId Space) : IComparable<SourceSpace>
{
    public int CompareTo(SourceSpace other)
    {
        var bySource = Source.CompareTo(other.Source);
        return bySource != 0 ? bySource : Space.CompareTo(other.Space);
    }
}

/// <summary>What one pass of chunk collection removed, and the embedding sets that left the buffer by it (G-6, D-4).</summary>
public sealed record CollectionResult(IReadOnlyList<EntityRef> Collected, IReadOnlyList<ReceivedChange> FromBuffer);

/// <summary>What one pass of the embedding reconciler removed and queued, and the sets that left the buffer by it (G-5, G-7).</summary>
public sealed record ReconcilerResult(IReadOnlyList<SourceSpace> VectorsRemoved, IReadOnlyList<SourceSpace> Queued, IReadOnlyList<ReceivedChange> FromBuffer);

/// <summary>What this site holds of one generation: whether its chunks, under what hash they are, and whether its full-text entries (G-6, G-8).</summary>
public sealed record HeldGenerationObservation(EntityRef Generation, bool ChunksPresent, bool FullTextIndexed, ContentHash? ChunksHash)
{
    /// <summary>The chunks held, in ordinal order; null where this site holds none of the generation.</summary>
    public IReadOnlyList<ChunkContent>? Chunks { get; init; }
}

/// <summary>A source's semantically active generation in a space at this site (P-8, G-6).</summary>
public sealed record SemanticallyActiveObservation(SourceSpace Key, EntityRef Generation);

/// <summary>The derived rows this site keeps by its own predicate, and its site-local decisions about them (G-6, G-7).</summary>
public sealed record DerivedObservation(
    IReadOnlyList<HeldGenerationObservation> Generations,
    IReadOnlyList<EmbeddingRow> Embeddings,
    IReadOnlyList<SemanticallyActiveObservation> SemanticallyActive,
    IReadOnlyList<DueEmbeddingRow> Due,
    IReadOnlyList<EmbeddingSpaceStateRow> Spaces);

// Derived data (G-1 to G-8, D-4, P-8): the local writes, the two jobs, the chunk sets of G-8 on both
// sides of an exchange, and what a site keeps.
public sealed partial class SiteService
{
    /// <summary>
    /// The removals of replicated rows the jobs make, each with the removal of K-3 it is: chunk
    /// collection removes chunks and the vectors on them (G-6), and the reconciler vectors (G-5,
    /// G-6), each a removal of derived rows; retention removes activity audit events (K-3), and its
    /// purges remove what the purge rules declare. The model's description lists them beside the
    /// rules' own.
    /// </summary>
    public static IReadOnlyList<(string Job, EntityKind Kind, RemovalCause Cause)> JobRemovals { get; } =
    [
        ("ChunkCollection", EntityKind.Chunk, RemovalCause.DerivedRows),
        ("ChunkCollection", EntityKind.Embedding, RemovalCause.DerivedRows),
        ("EmbeddingReconciler", EntityKind.Embedding, RemovalCause.DerivedRows),
        ("Retention", EntityKind.AuditEvent, RemovalCause.ActivityAuditRetention),
    ];

    /// <summary>Creates a chunking configuration (G-2), or returns the one this site holds with the same settings.</summary>
    public Task<LocalWriteOutcome<EntityRef>> CreateChunkingConfiguration(EntityRef actor, ChunkingSettingsRequest settings, CancellationToken cancellationToken = default) =>
        Run(new CreateChunkingConfigurationWrite(_environment, CurrentRunTime, actor.Id, settings), cancellationToken);

    /// <summary>
    /// Creates an embedding space (N-2), with the probe vectors the composition root computed through
    /// the router, or returns the one this site holds with the same identity and settings.
    /// </summary>
    public Task<LocalWriteOutcome<EntityRef>> CreateEmbeddingSpace(
        EntityRef actor, EmbeddingSpaceRequest space, ContentHash probeVectors, CancellationToken cancellationToken = default) =>
        Run(new CreateEmbeddingSpaceWrite(_environment, CurrentRunTime, actor.Id, space, probeVectors), cancellationToken);

    /// <summary>Sets the role a space has at this site and the profile this site runs for it, and writes what it serves to its own row (G-7).</summary>
    public Task<LocalWriteOutcome<bool>> SetEmbeddingRole(
        EntityRef actor, EntityId space, EntityId profile, EmbeddingSpaceRole role, CancellationToken cancellationToken = default) =>
        Run(new SetEmbeddingRoleWrite(_environment, CurrentRunTime, actor.Id, space, profile, role), cancellationToken);

    /// <summary>What this site's ingestion does with a derivation of a source (G-1, G-3, G-8).</summary>
    public Task<LocalWriteOutcome<GenerationPublication>> PublishGeneration(
        EntityRef actor,
        EntityRef source,
        EntityRef root,
        int extractorVersion,
        int chunkerVersion,
        EntityId configuration,
        IReadOnlyList<ChunkContent> chunks,
        CancellationToken cancellationToken = default) =>
        Run(new PublishGenerationWrite(_environment, CurrentRunTime, _build, actor.Id, source, root, extractorVersion, chunkerVersion, configuration, chunks), cancellationToken);

    /// <summary>A derivation given as bare texts: each the chunk that <see cref="ChunkContent.OfText"/> makes of it, under no heading and with no location.</summary>
    public Task<LocalWriteOutcome<GenerationPublication>> PublishGeneration(
        EntityRef actor,
        EntityRef source,
        EntityRef root,
        int extractorVersion,
        int chunkerVersion,
        EntityId configuration,
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return PublishGeneration(
            actor, source, root, extractorVersion, chunkerVersion, configuration, [.. texts.Select(ChunkContent.OfText)], cancellationToken);
    }

    /// <summary>
    /// What this site's embedding job publishes for a generation in a space, its vectors computed by
    /// <paramref name="embed"/>, the profile this site runs for the space (D-4, G-4, G-5).
    /// </summary>
    public Task<LocalWriteOutcome<bool>> PublishEmbeddings(
        EntityRef actor,
        EntityRef source,
        EntityRef root,
        EntityId generation,
        EntityId space,
        ContentHash? embeddedOutputHash,
        Func<ChunkRow, byte[]> embed,
        CancellationToken cancellationToken = default) =>
        Run(new PublishEmbeddingsWrite(_environment, CurrentRunTime, _build, actor.Id, source, root, generation, space, embeddedOutputHash, embed), cancellationToken);

    /// <summary>
    /// One pass of chunk collection (G-6), in one transaction under the exclusion: the chunks, with any
    /// vectors on them, of every generation that has been neither lexically nor semantically active for
    /// a current source for the minimum age on both clocks of K-2, and that no citation held here
    /// references. A generation's row stays. The sets waiting for a generation of a source collected
    /// are judged again (D-4).
    /// </summary>
    public Task<CollectionResult> CollectChunks(CancellationToken cancellationToken = default) =>
        _transactions.Run(new ChunkCollection(this), cancellationToken);

    /// <summary>
    /// One pass of the embedding reconciler (G-5, G-7), in one transaction under the exclusion: the
    /// vectors of every source in a space it is not embeddable in, and those of generations that are
    /// not the source's semantically active one there, are removed, except at a site not yet told
    /// what it serves, which removes nothing on that ground (<see cref="DerivedFacts.KeptEmbedded"/>;
    /// decisions 44 and 53); and every source embeddable in a
    /// space this site serves whose lexically active generation is not fully embedded there is queued
    /// for local embedding, where this site may compute it and need not wait for the origin. What is
    /// queued is decided again at every pass.
    /// </summary>
    public Task<ReconcilerResult> ReconcileEmbeddings(CancellationToken cancellationToken = default) =>
        _transactions.Run(new EmbeddingReconciler(this), cancellationToken);

    /// <summary>The derived rows this site keeps and its decisions about them, read now.</summary>
    public Task<DerivedObservation> ObserveDerived(CancellationToken cancellationToken = default) =>
        _store.Read(
            async reader =>
            {
                var rows = new ReaderReads(reader, cancellationToken);
                var configuration = await DerivedFacts.ActiveConfiguration(rows);
                var held = new List<HeldGenerationObservation>();
                var semantic = new List<SemanticallyActiveObservation>();
                foreach (var bySource in (await reader.All<DerivationGenerationRow>(cancellationToken)).GroupBy(g => g.Source).OrderBy(g => g.Key))
                {
                    var generations = bySource.ToList();
                    var facts = await DerivedFacts.Source(rows, bySource.Key);
                    var lexical = DerivedFacts.LexicallyActive(generations, configuration);
                    foreach (var generation in generations)
                    {
                        var present = await reader.GenerationStore(generation.Id, cancellationToken) is { ChunksPresent: true };
                        var chunks = present ? (await reader.ChunksOf(generation.Id, cancellationToken)).Select(c => c.Content).ToList() : null;
                        held.Add(new HeldGenerationObservation(
                            generation.Entity,
                            present,
                            present && DerivedFacts.FullTextIndexed(facts, lexical, generation),
                            chunks is null ? null : GenerationOutput.OfHeld(chunks))
                        {
                            Chunks = chunks,
                        });
                    }

                    foreach (var (space, generation) in await DerivedFacts.SemanticallyActive(rows, generations, configuration))
                    {
                        semantic.Add(new SemanticallyActiveObservation(new SourceSpace(bySource.Key, space), generation.Entity));
                    }
                }

                return new DerivedObservation(
                    held, await reader.All<EmbeddingRow>(cancellationToken), semantic, await reader.DueEmbeddings(cancellationToken), await reader.SpaceRoles(cancellationToken));
            },
            cancellationToken);

    // ---- Chunk sets (G-8) -------------------------------------------------------------------

    /// <summary>
    /// The chunk sets this site asks its peer for (G-8), read in one consistent read: those of the
    /// generations it derived with another hash than its row records and does not hold the chunks of;
    /// and those of lexically active generations whose chunks it does not hold and for which an
    /// embedding set waits here (D-4 step 9), which the site fetches rather than waiting passively.
    /// </summary>
    private static async Task<IReadOnlyList<RequestedChunkSet>> WantedChunkSets(ISiteReader reader, CancellationToken cancellationToken)
    {
        var rows = new ReaderReads(reader, cancellationToken);
        var configuration = await DerivedFacts.ActiveConfiguration(rows);
        var wanted = new Dictionary<EntityId, ContentHash>();
        foreach (var store in await reader.GenerationStores(cancellationToken))
        {
            if (!store.ChunksPresent && store.DerivedHash is { } derived
                && await reader.Find<DerivationGenerationRow>(store.GenerationId, cancellationToken) is { } row && derived != row.OutputHash)
            {
                wanted[row.Id] = row.OutputHash;
            }
        }

        foreach (var entry in (await reader.Buffer(cancellationToken)).Where(b => b.Reason == BufferReason.AwaitingGeneration))
        {
            if (await reader.ChangeById(entry.ChangeId, cancellationToken) is not { } change
                || !PayloadReader.CanRead<EmbeddingSetPayload>(change.ToEnvelope())
                || PayloadReader.Read<EmbeddingSetPayload>(change.ToEnvelope()) is not { } set
                || await reader.Find<DerivationGenerationRow>(set.GenerationId, cancellationToken) is not { } row
                || await reader.GenerationStore(row.Id, cancellationToken) is not { ChunksPresent: false }
                || DerivedFacts.LexicallyActive(await reader.GenerationsOf(row.Source, cancellationToken), configuration)?.Id != row.Id)
            {
                continue;
            }

            wanted[row.Id] = row.OutputHash;
        }

        return [.. wanted.OrderBy(w => w.Key).Select(w => new RequestedChunkSet(w.Key, w.Value))];
    }

    /// <summary>
    /// The responder's side of G-8, read in one read transaction: the chunk set of each generation asked
    /// for, served only where this site holds the chunks under the hash its row records and the hash
    /// asked for is that hash; otherwise nothing of it.
    /// </summary>
    private async Task<ReplicationMessage> ServeChunkSets(ISiteReader reader, SiteId caller, ChunkSetsRequest request, CancellationToken cancellationToken)
    {
        if (await RefusalOf(reader, caller, cancellationToken) is { } refused)
        {
            return new RefusedAnswer(_environment.WallClock.GetUtcNow(), refused);
        }

        var served = new List<ServedChunkSet>();
        foreach (var asked in request.Wanted)
        {
            if (await reader.Find<DerivationGenerationRow>(asked.Generation, cancellationToken) is not { } row || row.OutputHash != asked.OutputHash
                || await reader.GenerationStore(row.Id, cancellationToken) is not { ChunksPresent: true })
            {
                continue;
            }

            var chunks = (await reader.ChunksOf(row.Id, cancellationToken)).Select(c => c.Content).ToList();
            if (GenerationOutput.OfHeld(chunks) == row.OutputHash)
            {
                served.Add(new ServedChunkSet(row.Id, row.OutputHash, chunks));
            }
        }

        return new ChunkSetsAnswer(_environment.WallClock.GetUtcNow(), served);
    }

    /// <summary>
    /// The puller's side of G-8, under the exclusion: each chunk set served is stored only where its
    /// chunks may be held under the hash the row here records (<see cref="GenerationOutput.IsOf"/>), and only while this site still lacks the
    /// chunks; each other asked for is recorded as one the peer could not supply, which the alert of
    /// G-8 reads. The sets waiting for a generation of a source whose chunks arrived are judged again
    /// (D-4). An instance that has adopted nothing, or that was found gone back while the answer was on its
    /// way, takes no part: it stores nothing and judges nothing (I-9, I-10).
    /// </summary>
    private sealed class ObtainChunkSets(SiteService site, IReadOnlyList<RequestedChunkSet> wanted, IReadOnlyList<ServedChunkSet?> served)
        : ISiteTransaction<ObtainChunkSets.Result>
    {
        public sealed record Result(IReadOnlyList<EntityRef> Obtained, IReadOnlyList<ReceivedChange> FromBuffer, bool TookNoPart);

        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<Result>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter?.Incarnation is null || StoppedInstance.Is(await writer.State(cancellationToken)))
            {
                return TransactionEnd<Result>.RolledBack(new Result([], [], TookNoPart: true));
            }

            var (context, receiver) = site.DerivedTransaction(writer, counter, cancellationToken);
            var obtained = new List<EntityRef>();
            foreach (var asked in wanted)
            {
                if (await writer.Find<DerivationGenerationRow>(asked.Generation, cancellationToken) is not { } row
                    || await writer.GenerationStore(row.Id, cancellationToken) is not { ChunksPresent: false } record)
                {
                    continue;
                }

                var set = served.FirstOrDefault(s => s?.Generation == row.Id);
                if (set is { Chunks: not null } && set.OutputHash == row.OutputHash && GenerationOutput.IsOf(row.OutputHash, set.Chunks))
                {
                    foreach (var (chunk, ordinal) in set.Chunks.Select((chunk, ordinal) => (chunk, ordinal)))
                    {
                        context.Add(ChunkRow.Of(row.Id, ordinal, DerivedIds.Chunk(row.Id, ordinal), chunk, row.Origin));
                    }

                    await context.Hold(record with { ChunksPresent = true, DerivedHash = null, PeerLacksChunks = false });
                    context.GenerationEvents.Add(row.Source);
                    obtained.Add(row.Entity);
                }
                else if (!record.PeerLacksChunks)
                {
                    await context.Hold(record with { PeerLacksChunks = true });
                }
            }

            var fromBuffer = await site.SettleDerived(context, receiver, cancellationToken);
            return TransactionEnd<Result>.Committed(new Result(obtained, fromBuffer, TookNoPart: false), Moved(counter, context));
        }
    }

    /// <summary>The context and receiver of a transaction of derived data that writes no change of its own.</summary>
    private (ApplyContext Context, Receiver Receiver) DerivedTransaction(ISiteWriter writer, SiteCounter counter, CancellationToken cancellationToken)
    {
        var now = _environment.WallClock.GetUtcNow();
        var context = new ApplyContext(writer, counter, cancellationToken);
        return (context, new Receiver(context, _build, _environment.SkewBound, now, CurrentRunTime()));
    }

    /// <summary>
    /// What ends a transaction of derived data: the sets waiting for a generation of a source one of
    /// whose generations it collected, or obtained the chunks of, are judged again, with the applied
    /// watermarks of what left the buffer (D-4, D-5), and the activity of what it touched is brought up
    /// to date (G-6). Neither collecting a generation's chunks nor obtaining them moves the activity of
    /// any generation: a generation collected was not active, so the one each space selects stays
    /// selected without it; and chunks obtained come with no vector, so they make none fully embedded.
    /// </summary>
    private async Task<IReadOnlyList<ReceivedChange>> SettleDerived(ApplyContext context, Receiver receiver, CancellationToken cancellationToken)
    {
        await context.Data.Flush(cancellationToken);
        var fromBuffer = await receiver.JudgeSetsAgain();
        await receiver.UpdateWatermarks();
        await receiver.RefreshActivity();
        return fromBuffer;
    }

    /// <summary>The counter to store: the context's, where judging again moved the clock, and otherwise none.</summary>
    private static SiteCounter? Moved(SiteCounter counter, ApplyContext context) => context.Counter == counter ? null : context.Counter;

    // ---- The jobs ---------------------------------------------------------------------------

    private sealed class ChunkCollection(SiteService site) : ISiteTransaction<CollectionResult>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<CollectionResult>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter?.Incarnation is null)
            {
                return TransactionEnd<CollectionResult>.RolledBack(new CollectionResult([], []));
            }

            var (context, receiver) = site.DerivedTransaction(writer, counter, cancellationToken);
            var now = context.Now;
            var runTime = context.RunTime;

            // Every record of activity as it stands now, so that nothing is collected on a stale one.
            foreach (var record in await writer.GenerationStores(cancellationToken))
            {
                context.Activity.Note(record.Source);
            }

            await receiver.RefreshActivity();
            var cited = (await writer.All<MessageRow>(cancellationToken)).SelectMany(m => m.Citations).Select(c => c.Generation.Id).ToHashSet();
            var minimum = site._environment.MinimumAge;
            var collected = new List<EntityRef>();
            foreach (var record in await writer.GenerationStores(cancellationToken))
            {
                // K-2: a generation that stopped being active is a site-local event with no change
                // behind it, so both clocks start at this site's own record of it.
                if (!record.ChunksPresent || cited.Contains(record.GenerationId)
                    || record.InactiveSince is not { } since || record.InactiveSinceRunTime is not { } sinceRunTime
                    || !RemovalAge.HasPassed(minimum, RecordTimes.LocalEvent(since, sinceRunTime), now, runTime)
                    || await writer.Find<DerivationGenerationRow>(record.GenerationId, cancellationToken) is not { } row
                    || !GenerationOutput.HasChunks(row.OutputHash))
                {
                    continue;
                }

                foreach (var vector in await context.EmbeddingsOf(row.Id))
                {
                    context.RemoveDerived(vector);
                }

                foreach (var chunk in await context.ChunksOf(row.Id))
                {
                    context.RemoveDerived(chunk);
                }

                await context.Hold(record with { ChunksPresent = false });
                context.GenerationEvents.Add(row.Source);
                collected.Add(row.Entity);
            }

            var fromBuffer = await site.SettleDerived(context, receiver, cancellationToken);
            return TransactionEnd<CollectionResult>.Committed(new CollectionResult(collected, fromBuffer), Moved(counter, context));
        }
    }

    private sealed class EmbeddingReconciler(SiteService site) : ISiteTransaction<ReconcilerResult>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<ReconcilerResult>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter?.Incarnation is null)
            {
                return TransactionEnd<ReconcilerResult>.RolledBack(new ReconcilerResult([], [], []));
            }

            var (context, receiver) = site.DerivedTransaction(writer, counter, cancellationToken);
            var configuration = await DerivedFacts.ActiveConfiguration(context);
            var served = (await writer.SpaceRoles(cancellationToken)).Where(r => r.Role is EmbeddingSpaceRole.Active or EmbeddingSpaceRole.Warming).ToList();
            var profiles = (await writer.All<ModelProfileRow>(cancellationToken)).ToDictionary(p => p.Id);
            var sites = (await writer.Sites(cancellationToken)).ToDictionary(s => s.Id);
            var peers = await writer.Peers(cancellationToken);
            var removed = new HashSet<SourceSpace>();
            var due = new List<DueEmbeddingRow>();
            foreach (var source in (await writer.All<DerivationGenerationRow>(cancellationToken)).Select(g => g.Source).Distinct().Order())
            {
                var generations = await context.GenerationsOf(source);
                var facts = await DerivedFacts.Source(context, source);
                var lexical = DerivedFacts.LexicallyActive(generations, configuration);
                var embeddable = facts is null ? new HashSet<EntityId>() : await DerivedFacts.EmbeddableIn(context, facts, lexical);
                var kept = await DerivedFacts.KeptEmbedded(context, generations, configuration);
                foreach (var generation in generations)
                {
                    foreach (var vector in await context.EmbeddingsOf(generation.Id))
                    {
                        if (!embeddable.Contains(vector.EmbeddingSpaceId) || kept.GetValueOrDefault(vector.EmbeddingSpaceId)?.Id != generation.Id
                            || vector.OutputHash != generation.OutputHash)
                        {
                            context.RemoveDerived(vector);
                            removed.Add(new SourceSpace(source, vector.EmbeddingSpaceId));
                            context.Activity.Note(source);
                        }
                    }
                }

                await writer.Flush(cancellationToken);

                // G-7 (decision 79): a source is queued only where this site holds the chunks of its
                // lexically active generation. Without them there is nothing to embed, and a local
                // publication would be refused; a source current again after its chunks were
                // collected gets them back first (G-8).
                if (facts is null || lexical is null || await context.GenerationStore(lexical.Id) is not { ChunksPresent: true })
                {
                    continue;
                }

                foreach (var role in served)
                {
                    if (!embeddable.Contains(role.SpaceId)
                        || await DerivedFacts.FullyEmbedded(context, lexical, role.SpaceId)
                        || !profiles.TryGetValue(role.ProfileId, out var running)
                        || !Embeddability.MayCompute(await DerivedFacts.Policy(context, facts), ProfileFacts.Of(running))
                        || await WaitsForOrigin(writer, facts.Origin, role.SpaceId, lexical, sites, peers, context.RunTime, cancellationToken))
                    {
                        continue;
                    }

                    due.Add(new DueEmbeddingRow { Source = source, SpaceId = role.SpaceId, QueuedAt = context.Now });
                }
            }

            await writer.SetDueEmbeddings(due, cancellationToken);
            var fromBuffer = await site.SettleDerived(context, receiver, cancellationToken);
            return TransactionEnd<ReconcilerResult>.Committed(
                new ReconcilerResult([.. removed.Order()], [.. due.Select(d => new SourceSpace(d.Source, d.SpaceId)).Order()], fromBuffer),
                Moved(counter, context));
        }

        /// <summary>
        /// Whether this site waits for the origin of a source to supply its vectors in a space (G-7),
        /// decided again at every pass and never once at arrival: never for a source that originated
        /// here; and for another site's only while that site serves the space by the hint its own row
        /// carries (R-7), has been reached within the timeout for an origin out of reach, and the grace
        /// period has not run since this site first held the source's lexically active generation, by
        /// when the origin's backlog has passed the source. Both the grace period and the timeout are
        /// measured on the running-time counter, so a wall clock stepped back or forward lengthens or
        /// shortens neither (decision 44).
        /// </summary>
        private async Task<bool> WaitsForOrigin(
            ISiteReader reader,
            SiteId origin,
            EntityId space,
            DerivationGenerationRow lexical,
            IReadOnlyDictionary<SiteId, SiteRow> sites,
            IReadOnlyList<ReplicationPeerRow> peers,
            RunningTime now,
            CancellationToken cancellationToken)
        {
            var environment = site._environment;
            if (origin == environment.Site || !sites.TryGetValue(origin, out var row) || !row.ServedEmbeddingSpaces.Contains(space))
            {
                return false;
            }

            var heldSince = (await reader.GenerationStore(lexical.Id, cancellationToken))?.HeldSinceRunTime ?? now;
            if (now - heldSince >= environment.EmbeddingGracePeriod)
            {
                return false;
            }

            return peers.FirstOrDefault(p => p.Site == origin && p.IsPeer)?.LastSuccessRunTime is { } reached && now - reached < environment.OriginUnreachableTimeout;
        }
    }
}
