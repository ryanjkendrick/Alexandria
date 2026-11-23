using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Seeds;

namespace Alexandria.Replication.Sites;

// Seeding (replication document, "Seeding a new or rebuilt site"; backup document, "Restore state
// machine"): the export taken from rows, the load, the adoption of a new incarnation and the open
// check. Package P0-11 completes them: restores, fences raised in exchanges, the pruned-history
// check, self-fencing.
public sealed partial class SiteService
{
    /// <summary>
    /// A seed export: every replicated row, and the cursors the seeded site starts from, which are
    /// this site's counter for its own current incarnation and its applied watermarks for every other
    /// incarnation it knows, each with the creation time of the change at it. All of it is read in
    /// one read transaction, so the rows and the cursors are of one moment.
    /// </summary>
    public async Task<byte[]> ExportSeed(CancellationToken cancellationToken = default)
    {
        var document = await _store.ReadConsistent(
            async reader =>
            {
                var counter = await reader.Counter(cancellationToken);
                if (counter?.Stream is not { } own)
                {
                    throw new InvalidOperationException("A site exports a seed only once it has an incarnation.");
                }

                var head = counter.Head;
                var headCreatedAt = head > Sequence.Zero
                    ? (await reader.ChangeAt(new Coordinates(own.Site, own.Incarnation, head), cancellationToken))?.CreatedAt
                    : null;
                var cursors = new List<StartingCursor> { new(own, head, headCreatedAt) };
                cursors.AddRange((await reader.Cursors(cancellationToken))
                    .Where(c => c.Stream != own)
                    .Select(c => new StartingCursor(c.Stream, c.AppliedWatermark, c.AppliedCreatedAt)));
                return new SeedDocument
                {
                    Exporter = own.Site,
                    ExporterIncarnation = own.Incarnation,
                    ExportedAt = _environment.WallClock.GetUtcNow(),
                    Clock = counter.LastHlc,
                    StartingCursors = cursors,
                    Rows = SeedRows.Of(await reader.ReplicatedRows(cancellationToken)),
                };
            },
            cancellationToken);
        return document.ToBytes();
    }

    /// <summary>
    /// Starts the service on an empty database, loads the seed's rows and starting cursors (step 1,
    /// which writes nothing replicated: I-9), makes the read-only incarnation call to the peer, and
    /// adopts a new incarnation (step 2): the peer's adoption HLCs merged into the clock first (I-6),
    /// every earlier incarnation of this site retired with the highest fence known, the site's own
    /// row re-asserted, the adoption audited, and the exporter registered as an enabled peer, all
    /// under the new incarnation (I-9). The adoption is judged by T-5 as after a reboot, at a site
    /// that has a peer: a time beyond the bound of the seed's clock is accepted when the operating
    /// system reports its clock synchronised or the exporter's clock in the answer agrees, and is
    /// otherwise refused, writing nothing but the refusal, which the load reports. The high-water mark
    /// is then captured and the replay is next. A peer that cannot be reached, that refuses the call
    /// as not registered, or whose link fails, is a peer this site cannot reach (K-4): there is no
    /// peer's clock then.
    /// </summary>
    public async Task<RestoreProgress> LoadSeed(byte[] seed, IPeerLink peer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(peer);
        var document = SeedDocument.FromBytes(seed);
        await _store.CreateSchema(cancellationToken);
        StartRunning(RunningTime.Zero);
        await _store.Transactions.Run(new LoadSeedTransaction(this, document), cancellationToken);
        var call = await AskIncarnations(peer, cancellationToken);
        return await _store.Transactions.Run(new AdoptTransaction(this, document, call), cancellationToken);
    }

    /// <summary>
    /// The open check (step 5): open once every stream has reached the high-water mark captured at the
    /// adoption, and nothing below it is buffered; otherwise still replaying, in maintenance. A site
    /// whose adoption was refused is answered as its load was.
    /// </summary>
    public Task<RestoreProgress> CompleteRestore(CancellationToken cancellationToken = default) =>
        _store.Transactions.Run(new OpenCheckTransaction(), cancellationToken);

    /// <summary>
    /// The read-only incarnation call; null when the peer cannot be reached, refuses it, or the link or
    /// the answer fails, which is a transport's failure and so a peer out of reach.
    /// </summary>
    private async Task<IncarnationCall?> AskIncarnations(IPeerLink peer, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await peer.Send(new IncarnationsRequest(_environment.WallClock.GetUtcNow()).ToBytes(), cancellationToken);
            return answer is not null && ReplicationMessage.FromBytes(answer) is IncarnationsAnswer incarnations
                ? new IncarnationCall(incarnations.Incarnations, incarnations.WallClock, _environment.WallClock.GetUtcNow())
                : null;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>What the incarnation call brought: the peer's incarnations, and its wall clock beside this site's when it arrived.</summary>
    private sealed record IncarnationCall(IReadOnlyList<ReportedIncarnation> Incarnations, DateTimeOffset PeerWallClock, DateTimeOffset OwnWallClock);

    private sealed class LoadSeedTransaction(SiteService site, SeedDocument seed) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter is not null)
            {
                throw new InvalidOperationException("A seed is loaded only into an empty database.");
            }

            foreach (var row in seed.Rows.All())
            {
                writer.Add(row);
            }

            foreach (var cursor in seed.StartingCursors)
            {
                await writer.Put(
                    new ReplicationCursorRow
                    {
                        OriginSite = cursor.Stream.Site,
                        OriginIncarnation = cursor.Stream.Incarnation,
                        ReceivedSequence = cursor.Sequence,
                        AppliedWatermark = cursor.Sequence,
                        AppliedCreatedAt = cursor.AppliedCreatedAt,
                    },
                    cancellationToken);
            }

            var self = site._environment.Site;
            await writer.Put(new SiteStateRow { Site = self, Mode = ServiceMode.Maintenance, RestorePhase = RestorePhase.Loaded }, cancellationToken);

            // No incarnation yet (I-9); the clock starts at the HLC the rows were exported under (T-3).
            return TransactionEnd<bool>.Committed(true, new SiteCounter
            {
                Site = self,
                NextSequence = new Sequence(1),
                LastHlc = seed.Clock,
                RunTime = RunningTime.Zero,
            });
        }
    }

    private sealed class AdoptTransaction(SiteService site, SeedDocument seed, IncarnationCall? call)
        : ISiteTransaction<RestoreProgress>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<RestoreProgress>> UnderExclusion(
            ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter is null || counter.Incarnation is not null)
            {
                throw new InvalidOperationException("Adoption follows a load, once.");
            }

            var environment = site._environment;
            var self = environment.Site;
            var reported = call?.Incarnations;

            // I-6: merge the peer's adoption HLCs before adopting; judged as after a reboot (T-5).
            var merged = counter.AsAfterReboot();
            foreach (var incarnation in reported ?? [])
            {
                if (incarnation.AdoptionHlc is { } hlc)
                {
                    merged = merged.Observed(hlc, environment.WallClock.GetUtcNow());
                }
            }

            var adopted = IncarnationId.NewRandom(environment.Random);
            var candidate = merged with { Incarnation = adopted, NextSequence = new Sequence(1) };
            // The exporter is this site's peer from this adoption on, so the site has a peer (T-5).
            Func<bool>? peerClockAgrees = call is null
                ? null
                : () => ClockGuard.PeerClockAgrees(call.OwnWallClock, call.PeerWallClock, environment.SkewBound);
            var decision = Stamp.Decide(
                candidate, environment.Now(), environment.SkewBound, () => environment.Synchronisation.IsSynchronised, hasPeer: true, peerClockAgrees);
            var state = await writer.State(cancellationToken)
                ?? throw new InvalidOperationException("A loaded site has a state.");
            if (decision.Stamp is not { } stamp)
            {
                // Nothing replicated is written; the refusal is kept, so the open check can answer it.
                var refusal = decision.Refusal!.Value;
                await writer.Put(state with { AdoptionRefusal = refusal }, cancellationToken);
                return TransactionEnd<RestoreProgress>.Committed(
                    new RestoreProgress(RestorePhase.Loaded) { Refusal = SiteRules.RefusalOf(refusal) }, null);
            }

            var runTime = site.CurrentRunTime();
            var stamped = await StampedWriter.Open(environment, writer, stamp, runTime, cancellationToken);
            var seeded = seed.StartingCursors.ToDictionary(c => c.Stream, c => c.Sequence);

            // Every earlier incarnation of this site, known here or at the peer, is retired with the
            // highest fence known for it (I-3). The site keeps a cursor for it at what it holds, which
            // is what the seed brought (I-7); the replay takes it up to the fence.
            var own = (await writer.Sites(cancellationToken)).FirstOrDefault(s => s.Id == self);
            var retired = new Dictionary<IncarnationId, Sequence>();
            void Retire(IncarnationId incarnation, Sequence fence)
            {
                if (incarnation != adopted)
                {
                    var stream = new OriginStream(self, incarnation);
                    var highest = Max(fence, seeded.GetValueOrDefault(stream, Sequence.Zero));
                    retired[incarnation] = retired.TryGetValue(incarnation, out var known) ? Max(known, highest) : highest;
                }
            }

            if (own is not null)
            {
                Retire(own.CurrentIncarnation, Sequence.Zero);
                foreach (var (incarnation, fence) in own.RetiredIncarnations)
                {
                    Retire(incarnation, fence);
                }
            }

            foreach (var incarnation in (reported ?? []).Where(i => i.Site == self))
            {
                Retire(incarnation.Incarnation, Max(incarnation.Head, incarnation.Fence ?? Sequence.Zero));
            }

            var retiredMap = new ValueMap<IncarnationId, Sequence>(retired);
            await LogOwnSite(stamped, own, new SitePayload(
                environment.Name,
                own?.CreatedAt ?? stamp.WallClock,
                adopted,
                stamped.Hlc,
                retiredMap,
                own?.ServedEmbeddingSpaces ?? ValueSet<EntityId>.Empty));
            await stamped.Audit(
                AuditClass.Administrative,
                AuditActions.IncarnationAdopted,
                null,
                new EntityRef(EntityKind.Site, new EntityId(self.Value)),
                new { Incarnation = adopted, Retired = retiredMap });
            await RegisterPeerWrite.WriteRegistration(stamped, null, seed.Exporter, cancellationToken);

            foreach (var incarnation in retired.Keys)
            {
                // The seeded cursor as it is, with the creation time lag is read from (T-7); none held is zero.
                var seededCursor = seed.StartingCursors.FirstOrDefault(c => c.Stream == new OriginStream(self, incarnation));
                await writer.Put(
                    new ReplicationCursorRow
                    {
                        OriginSite = self,
                        OriginIncarnation = incarnation,
                        ReceivedSequence = seededCursor?.Sequence ?? Sequence.Zero,
                        AppliedWatermark = seededCursor?.Sequence ?? Sequence.Zero,
                        AppliedCreatedAt = seededCursor?.AppliedCreatedAt,
                    },
                    cancellationToken);
            }

            // The high-water mark the replay drains to: what the seed brought and what the peer holds,
            // each stream to its head, a retired incarnation of this site to its fence.
            var mark = new Dictionary<OriginStream, Sequence>();
            void Raise(OriginStream stream, Sequence sequence) =>
                mark[stream] = mark.TryGetValue(stream, out var known) ? Max(known, sequence) : sequence;
            foreach (var cursor in seed.StartingCursors.Where(c => c.Stream.Site != self))
            {
                Raise(cursor.Stream, cursor.Sequence);
            }

            foreach (var incarnation in (reported ?? []).Where(i => i.Site != self))
            {
                Raise(incarnation.Stream, incarnation.Fence ?? incarnation.Head);
            }

            foreach (var (incarnation, fence) in retired)
            {
                Raise(new OriginStream(self, incarnation), fence);
            }

            var highWaterMark = new ValueMap<OriginStream, Sequence>(mark);
            await writer.Put(
                state with { Mode = ServiceMode.Maintenance, RestorePhase = RestorePhase.Adopted, HighWaterMark = highWaterMark, AdoptionRefusal = null },
                cancellationToken);
            return TransactionEnd<RestoreProgress>.Committed(
                new RestoreProgress(RestorePhase.Adopted) { Incarnation = adopted },
                stamp.Complete(runTime));
        }
    }

    private sealed class OpenCheckTransaction : ISiteTransaction<RestoreProgress>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<RestoreProgress>> UnderExclusion(
            ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var state = await writer.State(cancellationToken)
                ?? throw new InvalidOperationException("The site has no state to complete.");
            if (state.RestorePhase == RestorePhase.Loaded)
            {
                var refusal = state.AdoptionRefusal is { } refused ? SiteRules.RefusalOf(refused) : WriteRefusal.NotAdopted;
                return TransactionEnd<RestoreProgress>.RolledBack(new RestoreProgress(RestorePhase.Loaded) { Refusal = refusal });
            }

            if (state.RestorePhase is not (RestorePhase.Adopted or RestorePhase.Replaying))
            {
                return TransactionEnd<RestoreProgress>.RolledBack(new RestoreProgress(state.RestorePhase ?? RestorePhase.Open)
                {
                    Incarnation = counter?.Incarnation,
                });
            }

            var applied = (await writer.Cursors(cancellationToken)).ToDictionary(c => c.Stream, c => c.AppliedWatermark);
            var reached = state.HighWaterMark.All(m => applied.GetValueOrDefault(m.Key, Sequence.Zero) >= m.Value);
            var phase = reached ? RestorePhase.Open : RestorePhase.Replaying;
            await writer.Put(
                state with { Mode = reached ? ServiceMode.Open : ServiceMode.Maintenance, RestorePhase = phase },
                cancellationToken);
            return TransactionEnd<RestoreProgress>.Committed(new RestoreProgress(phase) { Incarnation = counter?.Incarnation }, null);
        }
    }

    private static Sequence Max(Sequence a, Sequence b) => a >= b ? a : b;
}
