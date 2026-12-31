using Alexandria.Core;
using Alexandria.Core.Logging;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Derived;
using Alexandria.Replication.Projections;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Seeds;

namespace Alexandria.Replication.Sites;

// Seeding (replication document, "Seeding a new or rebuilt site"): the export taken from rows and
// the load of a seed into an empty database. The adoption, the replay and the open check that
// follow are the restore state machine's (SiteService.Restore.cs), which a seed shares.
public sealed partial class SiteService
{
    /// <summary>
    /// A seed export: every replicated row, and the cursors the seeded site starts from, which are
    /// this site's counter for its own current incarnation and its applied watermarks for every other
    /// incarnation it knows, each with the creation time of the change at it. All of it is read in
    /// one read transaction, so the rows and the cursors are of one moment. An instance that has
    /// adopted no incarnation exports nothing: it is refused as not adopted (I-9; decision 49).
    /// </summary>
    public async Task<SeedExport> ExportSeed(CancellationToken cancellationToken = default)
    {
        var read = await _store.ReadConsistent(
            async reader =>
            {
                var counter = await reader.Counter(cancellationToken);
                if (counter?.Stream is not { } own)
                {
                    return null;
                }

                // I-10 (decision 95): an instance that has gone back gives no seed, which would carry
                // the state its peer has passed to that peer.
                if ((await reader.State(cancellationToken))?.GoneBack == true)
                {
                    return new SeedRead(own, default, counter.LastHlc, [], [], new HashSet<EntityId>()) { GoneBack = true };
                }

                var head = counter.Head;
                var atHead = head > Sequence.Zero
                    ? await reader.ChangeAt(new Coordinates(own.Site, own.Incarnation, head), cancellationToken)
                    : null;
                var cursors = new List<StartingCursor> { new(own, head, atHead?.CreatedAt) { ChangeId = await HeldAt(own, head) } };
                foreach (var cursor in (await reader.Cursors(cancellationToken)).Where(c => c.Stream != own))
                {
                    var at = cursor.AppliedWatermark;
                    cursors.Add(new StartingCursor(cursor.Stream, at, cursor.AppliedCreatedAt)
                    {
                        ChangeId = (cursor.ReceivedSequence == at ? cursor.ReceivedChangeId : null) ?? await HeldAt(cursor.Stream, at),
                    });
                }

                var exportedAt = _environment.WallClock.GetUtcNow();
                var rows = await reader.ReplicatedRows(cancellationToken);
                return new SeedRead(own, exportedAt, counter.LastHlc, cursors, rows, await CarriedGenerations(reader, rows, cancellationToken));

                // I-10 (decisions 96 and 122): each starting cursor names the change received where it starts, where
                // this site holds it. Where the site's own cursor has received exactly that far, that cursor names it:
                // the row at the sequence, and the log start that such a row left, may be another change, which a
                // faulty peer brought first and for which the genuine one was turned away (D-5, D-7). Elsewhere, and
                // where the cursor names none, the row names it, or the log start where that row was pruned.
                async Task<ChangeId?> HeldAt(OriginStream stream, Sequence at) =>
                    at > Sequence.Zero ? await GoneBackCheck.HeldAt(reader, new Coordinates(stream.Site, stream.Incarnation, at), cancellationToken) : null;
            },
            cancellationToken);
        if (read is null)
        {
            return new SeedExport(null, WriteRefusal.NotAdopted);
        }

        if (read.GoneBack)
        {
            return new SeedExport(null, WriteRefusal.ReadOnlyBecause(ReadOnlyCause.GoneBack));
        }

        // The document is built once the read has ended (P0-19, part 3): sorting a million rows into their
        // tables and checking that each has one is work in memory, and inside the read it held the
        // snapshot open and left the connection idle in its transaction for most of the idle limit.
        var document = new SeedDocument
        {
            Exporter = read.Own.Site,
            ExporterIncarnation = read.Own.Incarnation,
            ExportedAt = read.ExportedAt,
            Clock = read.Clock,
            StartingCursors = read.Cursors,
            Rows = SeedRows.Of(read.Rows.Where(r => r switch
            {
                ChunkRow chunk => read.Carried.Contains(chunk.GenerationId),
                EmbeddingRow vector => read.Carried.Contains(vector.GenerationId),
                _ => true,
            })),
        };
        return new SeedExport(document.ToBytes(), null);
    }

    /// <summary>What a seed export reads in its one read transaction, from which the document is built after it.</summary>
    private sealed record SeedRead(
        OriginStream Own,
        DateTimeOffset ExportedAt,
        Hlc? Clock,
        IReadOnlyList<StartingCursor> Cursors,
        IReadOnlyList<ReplicatedRow> Rows,
        IReadOnlySet<EntityId> Carried)
    {
        /// <summary>The instance has gone back, and gives no seed (I-10).</summary>
        public bool GoneBack { get; init; }
    }

    /// <summary>
    /// The generations whose derived rows a seed carries, of the rows read: of derived rows only the
    /// chunks of the lexically active generation of each current source that this site holds, and the
    /// vectors it holds on them, travel (G-6; the data model). Every generation row travels, kept until
    /// its source is purged.
    /// </summary>
    private static async Task<IReadOnlySet<EntityId>> CarriedGenerations(ISiteReader reader, IReadOnlyList<ReplicatedRow> rows, CancellationToken cancellationToken)
    {
        var reads = new ReaderReads(reader, cancellationToken);
        var configuration = await DerivedFacts.ActiveConfiguration(reads);
        var carried = new HashSet<EntityId>();
        foreach (var bySource in rows.OfType<DerivationGenerationRow>().GroupBy(g => g.Source))
        {
            if (await DerivedFacts.Source(reads, bySource.Key) is { IsCurrent: true }
                && DerivedFacts.LexicallyActive([.. bySource], configuration) is { } lexical
                && await reader.GenerationStore(lexical.Id, cancellationToken) is { ChunksPresent: true })
            {
                carried.Add(lexical.Id);
            }
        }

        return carried;
    }

    /// <summary>
    /// Starts the service on an empty database, loads the seed's rows and starting cursors (step 1,
    /// which writes nothing replicated: I-9), and keeps at the load what the adoption needs besides
    /// the rows: that a seed was loaded, and from which exporter. Then the adoption (step 2), as a
    /// restore's: the read-only incarnation call to the exporter, the peer's adoption HLCs merged
    /// (I-6), the time judged by T-5 against the seed's clock raised by the adoption HLC the rows
    /// give for an incarnation of this site (decision 84), every earlier incarnation of this
    /// site retired with the highest fence known, the exporter registered as an enabled peer (K-4),
    /// and the high-water mark captured; the replay is next. A refused adoption leaves the site
    /// loaded and not adopted, and completing the restore or starting the service attempts it again.
    /// An exporter that cannot be reached, or that refuses the call as not registered, does not stop
    /// the seed: it opens, not degraded, once the open check passes (I-6).
    /// </summary>
    public async Task<RestoreProgress> LoadSeed(byte[] seed, IPeerLink peer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(peer);
        var document = SeedDocument.FromBytes(seed);
        StartRunning(RunningTime.Zero);
        var atFault = await _transactions.Run(new LoadSeedTransaction(this, document), cancellationToken);

        // The load is committed, and nothing keeps what was at fault but this answer, which an adoption that
        // throws or a stop would lose (G-8).
        foreach (var generation in atFault)
        {
            _environment.Log.Write(ReplicationEvents.SeedChunksAtFault, LogValue.Of(generation.Id));
        }

        return await Adopt(peer, peer.Site, cancellationToken) with { ChunkSetsAtFault = atFault };
    }

    private sealed class LoadSeedTransaction(SiteService site, SeedDocument seed) : ISiteTransaction<ValueSet<EntityRef>>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<ValueSet<EntityRef>>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter is not null)
            {
                throw new InvalidOperationException("A seed is loaded only into an empty database.");
            }

            // The one transaction that asks for limits of its own (P0-19, part 3): a site being seeded
            // holds no counter and no incarnation, so no other writer of it gets past its own checks
            // (on PostgreSQL there is no counter row to lock yet, and the load takes no exclusion), and a
            // seed of a large site takes minutes, with long gaps while the rows are taken in. The load
            // stays all or nothing; the wait for a lock keeps its limit.
            await writer.LiftStatementAndIdleLimits(cancellationToken);

            // G-8: the rows are loaded as they are, but of the chunk sets only those the site may hold
            // under the hash of their generation's row, with the vectors on them.
            var (withChunks, atFault) = JudgedChunkSets(seed.Rows);
            foreach (var row in seed.Rows.All().Where(r => r switch
            {
                ChunkRow chunk => withChunks.Contains(chunk.GenerationId),
                EmbeddingRow vector => withChunks.Contains(vector.GenerationId),
                _ => r is not null,
            }))
            {
                writer.Add(row);
            }

            // A seed carries registers, sets and graphs and no projection: the seeded site projects
            // what it loaded, from scratch, as a re-projection does (P-1).
            await writer.Flush(cancellationToken);
            await Reprojection.Store(writer, cancellationToken);

            // What the seeded site holds of each generation: the chunks it stored, counted as
            // held from the import (K-2); and since when each has not been active (G-6).
            var now = site._environment.WallClock.GetUtcNow();
            var runTime = site.CurrentRunTime();
            var activity = new ActivityNotes();
            foreach (var generation in seed.Rows.Generations)
            {
                await writer.Put(
                    new GenerationStoreRow
                    {
                        GenerationId = generation.Id,
                        Source = generation.Source,
                        ChunksPresent = withChunks.Contains(generation.Id) || !GenerationOutput.HasChunks(generation.OutputHash),
                        HeldSinceRunTime = runTime,
                    },
                    cancellationToken);
                activity.Note(generation.Source);
            }

            await DerivedActivity.Refresh(writer, activity, now, runTime, cancellationToken);

            // K-2: the delete records and audit events the seed carried count as stored at the
            // import, on both clocks, whatever their own times say; and so do the messages it
            // carried redacted, which D-10 measures from when they were first held redacted here, as
            // it does those applied redacted. The database was empty, so none is held already: each
            // is inserted with no read before it, once (a receipt is kept once whatever asks for it
            // again).
            writer.AddReceipts(SeedReceipts(seed)
                .Distinct()
                .Select(r => new ReceiptRow { Kind = r.Kind, Key = r.Key, AuditClass = r.AuditClass, StoredAt = now, StoredRunTime = runTime }));

            foreach (var cursor in seed.StartingCursors)
            {
                await writer.Put(
                    new ReplicationCursorRow
                    {
                        OriginSite = cursor.Stream.Site,
                        OriginIncarnation = cursor.Stream.Incarnation,
                        ReceivedSequence = cursor.Sequence,
                        ReceivedChangeId = cursor.ChangeId,
                        AppliedWatermark = cursor.Sequence,
                        AppliedCreatedAt = cursor.AppliedCreatedAt,
                    },
                    cancellationToken);

                // K-1 (decision 122): a seed brings no log, so this site's log of the stream starts where
                // the cursor does, above the change it names; one that starts at zero is held whole.
                if (cursor.Sequence > Sequence.Zero)
                {
                    await writer.Put(
                        new ChangeLogStartRow
                        {
                            OriginSite = cursor.Stream.Site,
                            OriginIncarnation = cursor.Stream.Incarnation,
                            Sequence = cursor.Sequence,
                            ChangeId = cursor.ChangeId,
                        },
                        cancellationToken);
                }
            }

            var self = site._environment.Site;
            await writer.Put(
                new SiteStateRow
                {
                    Site = self,
                    Mode = ServiceMode.Maintenance,
                    RestorePhase = RestorePhase.Loaded,
                    Loaded = LoadKind.Seed,
                    Exporter = seed.Exporter,
                    Rejoin = true,
                    ProjectionRuleVersion = site._build.Rules.Current.Value,
                },
                cancellationToken);

            // No incarnation yet (I-9); the clock starts at the HLC the rows were exported under (T-3),
            // raised by the adoption HLC the rows give for an incarnation of this site (I-6; decision
            // 84), and the alert of an HLC ahead names the site written in it when it is ahead of the
            // wall clock at the load, and no one otherwise, until an event gives the site's HLC a
            // later physical time (T-8; decisions 52 and 53, the fuzzer's 108 and 115).
            var last = LoadedLastHlc(seed.Clock, seed.Rows.Sites.FirstOrDefault(s => s.Id == self));
            return TransactionEnd<ValueSet<EntityRef>>.Committed(atFault, new SiteCounter
            {
                Site = self,
                NextSequence = new Sequence(1),
                LastHlc = last,
                ClockAheadOrigin = SiteCounter.LoadedOrigin(last, now),
                RunTime = RunningTime.Zero,
            });
        }

        /// <summary>
        /// The load's judgement of the chunk sets a seed carries (G-8): the generations whose chunks are
        /// stored, and those whose chunks are at fault, by their form, a text that R-9 refuses, a null, or
        /// the hash and the place in the list that each is stored under. A generation for which the seed
        /// carries no chunk is neither. A null among the chunks names no generation: the set it stands in
        /// lacks a chunk, and no longer gives the hash of its row.
        /// </summary>
        private static (IReadOnlySet<EntityId> Stored, ValueSet<EntityRef> AtFault) JudgedChunkSets(SeedRows rows)
        {
            var generations = rows.Generations.ToDictionary(g => g.Id);
            var stored = new HashSet<EntityId>();
            var atFault = new List<EntityRef>();
            foreach (var set in rows.Chunks.OfType<ChunkRow>().GroupBy(c => c.GenerationId))
            {
                var chunks = set.OrderBy(c => c.Ordinal).ToList();
                if (generations.TryGetValue(set.Key, out var generation)
                    && chunks.Select((c, ordinal) => c.Ordinal == ordinal && c.Id == DerivedIds.Chunk(set.Key, ordinal)).All(inPlace => inPlace)
                    && GenerationOutput.IsOf(generation.OutputHash, [.. chunks.Select(c => c.Content)]))
                {
                    stored.Add(set.Key);
                }
                else
                {
                    atFault.Add(new EntityRef(EntityKind.DerivationGeneration, set.Key));
                }
            }

            return (stored, new ValueSet<EntityRef>(atFault));
        }

        /// <summary>
        /// The receipts a seed's rows call for: one per delete record of a project, page or document,
        /// one per audit event, and one per message held redacted (K-2, D-10).
        /// </summary>
        private static IEnumerable<(ReceiptKind Kind, string Key, AuditClass? AuditClass)> SeedReceipts(SeedDocument seed)
        {
            foreach (var row in seed.Rows.All())
            {
                IEnumerable<Coordinates> deletes = row switch
                {
                    ProjectRow project => project.Deletes.Select(d => d.Origin),
                    PageRow page => page.Deletes.Select(d => d.Origin),
                    DocumentRow document => document.Deletes.Select(d => d.Origin),
                    _ => [],
                };
                foreach (var origin in deletes)
                {
                    yield return (ReceiptKind.DeleteRecord, ReceiptKeys.Delete(row.Entity, origin), null);
                }

                if (row is AuditEventRow audit)
                {
                    yield return (ReceiptKind.AuditEvent, ReceiptKeys.Audit(audit.Id), audit.Class);
                }

                if (row is MessageRow { IsRedacted: true } message)
                {
                    yield return (ReceiptKind.RedactedMessage, ReceiptKeys.Message(message.Id), null);
                }
            }
        }
    }
}
