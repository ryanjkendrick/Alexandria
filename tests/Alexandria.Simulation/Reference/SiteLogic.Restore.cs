using System.Globalization;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// Stage 3, incarnations (I-1 to I-9): the adoption of a new incarnation by a restore, a seed or the
// enabling of replication, with the high-water mark of the replay, and the open check.

/// <summary>What the read-only incarnation call answered: the peer's incarnations and its wall clock (T-5, I-6).</summary>
internal sealed record PeerAnswer(IReadOnlyList<IncarnationEntry> Report, DateTimeOffset Wall, SiteId Peer)
{
    /// <summary>
    /// What it says of the incarnations it knows, which is all that the merge, a mark and a fence are taken from (decisions 104 and 154). <see cref="Report"/> gives every stream it has
    /// received of as well, which the comparison of I-10 reads, and what is kept of the last report.
    /// </summary>
    public IReadOnlyList<IncarnationEntry> Entries { get; } = SiteLogic.Known(Report);

    /// <summary>I-10 (decision 97): the incarnation of the instance that answered, which a load hears of a stream it does not write under only where it is current.</summary>
    public IncarnationId? By { get; init; }
}

internal sealed partial class SiteLogic
{
    /// <summary>
    /// T-5, I-6 (decision 84, M89): the last HLC a load's rows hold, which the adoption is judged against and stamped above: "the last HLC of the instance the rows were
    /// taken from, which a backup and a seed carry with them" (<paramref name="taken"/>), raised by one thing the rows hold, "the adoption HLC they give for an incarnation of
    /// the loading site itself", which is merged whether or not anyone answers. Nothing else in the rows counts: not the HLC of a stub, which moved no clock where the rows
    /// were taken (T-3), nor (decision 80, M79) the adoption HLCs of another site's incarnations, which another site's clock reaches this one only through changes that
    /// pass the skew check (T-4). T-8 names the site written in this HLC when it is ahead of the wall clock at the load. Before decision 84 the model took every HLC of every
    /// row, a stub's included.
    /// </summary>
    private Hlc? LastLoaded(Hlc? taken, RegisterState rows, IEnumerable<(SiteId Site, Hlc Hlc)> current)
    {
        var own = current.Where(c => c.Site == Site).Select(c => (Hlc?)c.Hlc);
        if (rows.SiteRows.TryGetValue(Site, out var row))
        {
            own = own.Append(row.CurrentIncarnationHlc);
        }

        return own.Append(taken).Where(h => h is not null).Max();
    }

    /// <summary>The last HLC a seed's rows hold (T-5, I-6, decision 84): the exporter's, and the adoption HLCs the seed gives for the seeded site's own incarnations.</summary>
    private Hlc? NewestOf(SeedPayload seed) => LastLoaded(seed.Last, seed.Rows, seed.Current.Select(c => (c.Site, c.Hlc)));

    /// <summary>K-4, decision 58 (c146): notes the peer a restore or an enable was pointed at.</summary>
    public SiteLogic PointedAt(SiteId peer)
    {
        Store.RestorePeer = peer;
        return this;
    }

    /// <summary>I-7: the sequence a stream's replay drains to: the peer's head, or for a retired stream the fence (the highest sequence known for this site's own).</summary>
    private Sequence? MarkFor(OriginStream stream, Sequence head)
    {
        if (stream == CurrentStream)
        {
            return null;
        }

        return head; // I-7: the mark is what a holder in reach has received, never a fence.
    }

    /// <summary>
    /// I-7: what the loaded rows hold of any stream is its mark and is reached at once; a peer the rows hold deregistered adds nothing to it. The contract (HighWaterMark,
    /// round fourteen, M10: l46): a captured mark names every stream the site then keeps a cursor for, and a stream of which nothing was received is named at zero, as a
    /// holder in reach has received it. Every capture (an adoption, an enable, a completion that takes a pending mark) ends here; the fall of a mark keeps its streams.
    /// </summary>
    private void AddLoadedMarks()
    {
        foreach (var stream in Store.Cursors.Keys.Where(s => s != CurrentStream).ToList())
        {
            if (!Store.HighWaterMark.TryGetValue(stream, out var held) || held < Received(stream))
            {
                Store.HighWaterMark[stream] = Received(stream);
            }
        }
    }

    /// <summary>
    /// I-6 (decision 146): the mark is pending: none was given, or, at a restore that has not opened, the instance that gave it is one this site knows by now to be an older one
    /// of its peer. "A restore that has opened stays as it is."
    /// </summary>
    public bool MarkPending => MarkPendingOnceMerged([]);

    /// <summary>I-6, I-5: <see cref="MarkPending"/>, judged as if what <paramref name="reported"/> says of the peer's incarnations were merged.</summary>
    private bool MarkPendingOnceMerged(IReadOnlyCollection<IncarnationEntry> reported) =>
        Store.HwmUnknown || ((Store.Mode == SiteMode.Maintenance || Store.RestoreStep == RestoreStep.GoneBack)
            && Store.MarkGivenBy is { } giver && KnownAsOlder(giver.Peer, giver.By, reported));

    /// <summary>
    /// I-6, I-7 (decision 146): takes the mark from an answer of the peer that is merged, or, with none, what the loaded rows hold as the marks. An instance the site knows to be an
    /// older one of its peer gives a restore none: "the peer's current incarnation may hold what the older one never received". Returns whether the answer gave one.
    /// </summary>
    private bool TakeMarkFrom(PeerAnswer? peer)
    {
        var gives = peer is not null && !KnownAsOlder(peer.Peer, peer.By, []);
        CaptureHighWaterMark(gives ? peer!.Entries.Select(e => KeyValuePair.Create(e.Stream, e.Head)) : []);
        AddLoadedMarks();
        Store.HwmUnknown = !gives;
        Store.MarkGivenBy = gives && peer!.By is { } by ? (peer.Peer, by) : null;
        return gives;
    }

    /// <summary>The high-water mark captured at the start of the replay (step 4): what a holder in reach has received: the peer's current sequences (never a fence, I-7).</summary>
    private void CaptureHighWaterMark(IEnumerable<KeyValuePair<OriginStream, Sequence>> heads)
    {
        Store.HighWaterMark.Clear();
        foreach (var (stream, head) in heads)
        {
            if (MarkFor(stream, head) is { } mark)
            {
                Store.HighWaterMark[stream] = mark;
            }
        }
    }

    /// <summary>
    /// I-6, I-7: an isolated restore, once it has adopted, "asks no peer, captures no mark and completes as opened isolated" (decision 49): it lets go of the mark that its adoption took
    /// from the answer to the call, and of who gave it. With no mark taken there is none that can be pending again once the site knows that instance for an older one (decision 146).
    /// </summary>
    private void RestoreIsolated()
    {
        Store.HighWaterMark.Clear();
        Store.HwmUnknown = false;
        Store.MarkGivenBy = null;
        Store.IsolatedRestore = true;
    }

    /// <summary>
    /// I-1, I-5, I-6, I-9: adopts a new incarnation. The time is judged as after a reboot against the last HLC
    /// the loaded rows hold (T-5); the peer's HLCs are merged first; every other incarnation of this site is
    /// retired at the highest sequence known (the site's own, the peer's head, the peer's fence), its cursor
    /// starting at what the site holds; and the adoption is the first write of the new incarnation. Returns a
    /// refusal when the time is uncorroborated, and then nothing replicated is written. With <paramref name="running"/>, the fresh adoption of an instance opened isolated
    /// when its replication is enabled: it has not restarted since its time was accepted, and is judged by the guard as a write of a running site is, not as after a reboot
    /// (T-5, decision 64; round fifteen, M20). With <paramref name="rejoins"/>, the adoption of a restore that rejoins: K-4 (decision 91), where its loaded rows hold no
    /// row for the peer it was pointed at, it registers that peer in the adoption if the peer answered, as a seed load registers its exporter, and otherwise when the peer
    /// first answers.
    /// </summary>
    private RestoreReport? Adopt(PeerAnswer? peer, Hlc? lastLoaded, bool seeded, SiteId? exporter, bool running = false, bool rejoins = false)
    {
        // T-5, I-9, decision 61 (l62): the adoption is a write, and a logical counter that would overflow stops writes rather than wrapping. Where the stamp the adoption would
        // take is at the largest counter of the millisecond it would be stamped in, the adoption is refused as a write is, before anything is merged or written, in the shape
        // of an adoption refused as uncorroborated; it is attempted again at each completion.
        var stampAbove = new[] { Store.LastHlc, lastLoaded }
            .Concat(peer?.Entries.Where(e => e.Site == Site).Select(e => e.Hlc) ?? [])
            .Where(h => h is not null).Select(h => h!.Value).DefaultIfEmpty().Max();
        var withoutPeer = false;
        var accepted = false;
        if (running)
        {
            LookAgainAtTheTime(stampAbove); // T-5: while a time awaits corroboration, the site looks again at every write; decision 66: not at one refused for the counter.
            switch (Guard())
            {
                case GuardState.Jumped:
                    return RefuseAdoption(ReadOnlyReason.ClockJumped);
                case GuardState.Uncorroborated:
                    return RefuseAdoption(ReadOnlyReason.ClockUncorroborated);
            }
        }
        else
        {
            var bound = BoundMilliseconds;
            var withinBound = lastLoaded is not { } last || WallMilliseconds - last.PhysicalMilliseconds <= bound;
            var agrees = peer is not null && Math.Abs((peer.Wall - Now).TotalMilliseconds) <= bound;
            accepted = withinBound || Context.Sources.Synchronisation.IsSynchronised || agrees;
            withoutPeer = !accepted && !seeded && LeftWithNoPeer();
            if (!accepted && !withoutPeer)
            {
                return RefuseAdoption(ReadOnlyReason.ClockUncorroborated);
            }
        }

        if (!CanStampAbove(stampAbove))
        {
            return RefuseAdoption(ReadOnlyReason.LogicalCounterExhausted);
        }

        Store.AdoptionRefused = false;
        Store.NotAdopted = false;
        if (exporter is { } seededFrom)
        {
            Store.Peers[seededFrom] = RowOfANewPeer(seededFrom); // K-4: the exporter is registered in the adoption, with its audit event below; an adoption refused above registers nothing.
        }

        SiteId? registered = null;
        if (Store.RestorePeer is { } pointed && !Store.Peers.ContainsKey(pointed))
        {
            // K-4 (decision 91): a row that says the peer is deregistered is a row, and is left as it is. Decision 98: an isolated restore waits for the peer it was
            // pointed at from its load on, while it is open isolated too, and registers it only when its replication is enabled.
            if (rejoins && peer is not null)
            {
                Store.Peers[pointed] = RowOfANewPeer(pointed);
                Store.PeerToRegister = null;
                registered = pointed;
            }
            else
            {
                Store.PeerToRegister = pointed;
            }
        }

        if (lastLoaded is { } loaded)
        {
            // T-8, decision 52 (108), decision 53 (115): at a load the name is the site written in the highest HLC the loaded rows hold, when that HLC is ahead of the
            // wall clock at the load, whatever raised it; what the earlier instance remembered is not carried over. One rule for a restore and for a seed. Decision 84
            // (M89): that HLC is the load's last HLC as T-5 now defines it (LastLoaded).
            Store.ClockAheadOrigin = loaded.PhysicalMilliseconds > WallMilliseconds ? loaded.Site : null;
            AdvanceTo(loaded); // T-5, R-1: the adoption is stamped above the last HLC the loaded rows hold.
        }

        // I-6: merge what the peer reports before adopting.
        foreach (var entry in peer?.Entries ?? [])
        {
            if (entry.Hlc is { } hlc && entry.Site == Site)
            {
                AdvanceTo(hlc); // I-6: only the adoption HLCs of this site's own incarnations; another site's clock reaches this one only through changes that pass the skew check.
            }
        }

        if (peer is not null)
        {
            Learn(peer.Entries); // I-9: nothing is learned of a site whose row the loaded rows do not hold, until the row arrives.
        }

        var oldIncarnation = Store.Incarnation;
        var oldSequence = Store.OwnSequence;
        var oldHeadId = Store.OwnHeadId;
        var incarnation = IncarnationId.NewRandom(Context.Sources.Random);
        Store.Incarnation = incarnation;
        Store.OwnSequence = 0;
        Store.OwnHeadId = null;
        var adoption = Stamp();

        var mine = new HashSet<IncarnationId>(Store.Retired.Where(r => r.Value.Site == Site).Select(r => r.Key));
        if (Store.CurrentIncarnations.TryGetValue(Site, out var current))
        {
            mine.Add(current.Incarnation);
        }

        mine.UnionWith(peer?.Entries.Where(e => e.Site == Site).Select(e => e.Incarnation) ?? []);
        if (oldIncarnation is { } previous)
        {
            mine.Add(previous);
        }

        mine.Remove(incarnation);
        foreach (var other in mine.OrderBy(i => i))
        {
            var stream = new OriginStream(Site, other);
            var held = other == oldIncarnation ? new Sequence(oldSequence) : Received(stream);
            var reported = peer?.Entries.FirstOrDefault(e => e.Incarnation == other);
            var fence = new[]
            {
                held.Value,
                reported?.Head.Value ?? 0,
                reported?.Fence?.Value ?? 0,
                Store.Retired.TryGetValue(other, out var known) ? known.Fence.Value : 0,
            }.Max();
            Store.Retired[other] = (Site, new Sequence(fence));
            // I-7: the cursor starts at what the site holds; I-10: with the identifier of the change there, the last the old instance wrote for its own stream.
            Store.Cursors.TryAdd(stream, new CursorRecord(held, null, other == oldIncarnation ? oldHeadId : ReceivedId(stream)));
        }

        Store.CurrentIncarnations[Site] = (incarnation, adoption);
        var hasRow = Rows().SiteRows.ContainsKey(Site);
        // T-5, decisions 65, 66 and 69 (round seventeen, M32): an acceptance without a peer still owed at this site (its start found it unable to write) is settled by the
        // adoption, the first write it makes, with the event first in it, unless the adoption itself accepts the time (within the bound, on the flag, or on its peer's clock).
        var paysOwed = Store.AcceptanceOwed && (running || !accepted);
        var tx = new Transaction(this, adoption, new EntityRef(EntityKind.Principal, NewId())) { NoActor = true, PaysAcceptance = paysOwed }; // the site adopts, not a principal.
        tx.Add(
            EntityKind.Site,
            new EntityId(Site.Value),
            hasRow ? OperationKind.Update : OperationKind.Create,
            SiteBody(
                incarnation,
                Store.Retired.Where(r => r.Value.Site == Site).Select(r => KeyValuePair.Create(new OriginStream(Site, r.Key), r.Value.Fence)),
                Store.Spaces.Values.Where(Serves).Select(s => s.Space).OrderBy(s => s)), // G-6: a restored site serves what its backup says it served; a seeded site serves none until told.
            noActor: true); // R-7: a change to a site's own row carries no actor.
        var siteRef = new EntityRef(EntityKind.Site, new EntityId(Site.Value));
        AddAudit(tx, AuditClass.Administrative, AuditActions.IncarnationAdopted, siteRef);
        if ((exporter ?? registered) is { } source)
        {
            // Loading a seed registers its exporter, and a restore that rejoins the peer it was pointed at, with the audit event that any registration writes.
            AddAudit(tx, AuditClass.Administrative, AuditActions.PeerChanged, new EntityRef(EntityKind.Site, new EntityId(source.Value)));
        }

        if (withoutPeer && !paysOwed)
        {
            AddAudit(tx, AuditClass.Administrative, AuditActions.ClockAcceptedWithoutPeer, siteRef);
        }

        Accept(); // T-5: the accepted time is the second reference; the adoption is a corroboration.
        if (seeded)
        {
            // I-6 (decision 146): "A seed takes its mark from the answer to its load's call, whichever instance gives it, and it is not pending again". It keeps no giver.
            CaptureHighWaterMark(peer?.Entries.Select(e => KeyValuePair.Create(e.Stream, e.Head)) ?? []);
            AddLoadedMarks();
            Store.HwmUnknown = false;
            Store.MarkGivenBy = null;
            if (peer is not null && !IsCurrentOnceMerged(peer.Peer, peer.By, []))
            {
                // I-7: a seed opens short of a mark only over what the exporter's current incarnation named "in the report the marks were taken from or a later one". Where that incarnation answered an
                // earlier attempt, refused since, and another instance gives the marks, what it named then came before them, and it names it again in its next report. What it then
                // reported of this site's streams still counts: I-10 asks for a report since the load.
                Store.CurrentPeerWaiting = [];
            }
        }
        else if (!TakeMarkFrom(peer) && peer is null && LeftWithNoPeer())
        {
            Store.HwmUnknown = false; // K-4, I-6, decision 48: a site left with no peer takes no mark and restores as a site with no peer does.
        }

        // G-7, decision 81 (M83): a site restored from a backup takes from it when it last reached each origin, as it takes the counter (K-2): the restore neither starts
        // the wait anew nor ends it. Only G-7 reads that reading; what the restored instance reports of its peer (I-6, X-3) is kept apart, in the record of successes.

        Store.Mode = SiteMode.Maintenance;
        Store.RestoreStep = RestoreStep.Adopted;
        return null;
    }

    /// <summary>
    /// T-5, I-9: an adoption refused: the instance stays loaded and not adopted, in maintenance, having merged and written nothing; the restore reports the replay with the
    /// refusal and no incarnation (ruled in P0-11 for a time uncorroborated; decision 61, l62, for a logical counter that cannot stamp). Its state shows the step its report
    /// shows, <see cref="RestoreStep.Replaying"/>, until an adoption succeeds (the contract on the state's RestoreStep; round fourteen, l62 and the shapes s5 and s6).
    /// </summary>
    private RestoreReport RefuseAdoption(ReadOnlyReason reason)
    {
        Store.AdoptionRefused = true;
        Store.Mode = SiteMode.Maintenance;
        Store.RestoreStep = RestoreStep.Replaying;
        return new RestoreReport(Context.Instance, RestoreStep.Replaying)
        {
            Refusal = new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = reason },
        };
    }

    /// <summary>
    /// Loads a seed on an empty store and adopts (I-1, I-6, I-9). The exporter is registered as an enabled peer,
    /// in the adoption, with the audit event any registration writes. A seed whose exporter is out of reach
    /// still adopts and opens: it lacks only what replication brings.
    /// </summary>
    public RestoreReport LoadSeed(SeedPayload seed, PeerAnswer? peer, bool refusedAsDeregistered = false)
    {
        Store.BaseRows = seed.Rows;
        Store.BaseHidden = seed.Hidden;
        Store.DirectoryPrincipals.UnionWith(seed.DirectoryPrincipals);
        foreach (var (stream, sequence) in seed.Cursors)
        {
            // T-7: the cursor keeps the creation time of the change at the watermark, which the seed carries; I-10: and the identifier of the change there.
            Store.Cursors[stream] = new CursorRecord(
                sequence, seed.CreatedAt.TryGetValue(stream, out var created) ? created : null, seed.ReceivedIds.TryGetValue(stream, out var id) ? id : null);
            if (sequence > Sequence.Zero)
            {
                StartLogAt(stream, sequence, Store.Cursors[stream].ReceivedId); // K-1 (decision 122): "The load of a seed, which brings no log, writes it for each starting cursor above zero."
            }
        }

        foreach (var (site, incarnation, hlc) in seed.Current)
        {
            Store.CurrentIncarnations[site] = (incarnation, hlc);
        }

        foreach (var (incarnation, site, fence) in seed.Retired)
        {
            Store.Retired[incarnation] = (site, fence);
        }

        // G-8 (decision 129): "The load of a seed judges the chunk set of each generation it carries in the same way: where a chunk has not the form of G-3, a text in it holds what
        // R-9 refuses, a null stands where a value must be, or the chunks do not give the hash the row records, the row is loaded, neither the chunks nor the vectors on them are
        // stored, the load names the generation, and the site holds it as one whose chunks it lacks". Decision 142: "A chunk that is null as a whole names no generation. Where the seed
        // carries no other chunk of its generation, the load treats the generation as one whose exporter did not hold the chunks, though vectors in the seed may show otherwise: it is
        // not named, no vector on it is stored, and it is held as one whose chunks the site lacks".
        var atFault = new HashSet<EntityId>();
        var notCarried = new HashSet<EntityId>();
        foreach (var held in seed.Chunks)
        {
            if (held.Value.Chunks.Count != 0 && held.Value.Chunks.All(c => c is null))
            {
                notCarried.Add(held.Key);
                continue;
            }

            if (HeldChunk.Readable(held.Value.Chunks) is { } chunks && chunks.All(c => c.HasForm && !c.HoldsARefusedText)
                && HeldChunk.OutputHashOf(chunks) == seed.Rows.Generations[held.Key].OutputHash)
            {
                Store.Chunks[held.Key] = held.Value;
            }
            else
            {
                atFault.Add(held.Key);
            }
        }

        // G-6 (decision 71, M37): a seeded site holds the empty chunk set of every generation its seed gives it whose output is empty, lexically active or not: a seed has no
        // chunk to carry for one. Sets with chunks are held as the seed carried them (decision 55).
        foreach (var generation in seed.Rows.Generations.Values.Where(g => !GenerationOutput.HasChunks(g.OutputHash)))
        {
            Store.Chunks.TryAdd(generation.Generation.Id, new HeldChunks(generation.OutputHash, []));
        }

        foreach (var (key, (view, generation, hlc)) in seed.Vectors.Where(v => !atFault.Contains(v.Value.Generation) && !notCarried.Contains(v.Value.Generation)))
        {
            Store.Vectors[key] = view;
            Store.VectorGeneration[key] = generation;
            Store.VectorHlc[key] = hlc;
        }

        // K-2: rows that arrived in a seed count as stored at the import.
        foreach (var delete in seed.Rows.Projects.Values.SelectMany(p => p.Deletes.Select(d => d.Origin))
            .Concat(seed.Rows.Pages.Values.SelectMany(p => p.Deletes.Select(d => d.Origin)))
            .Concat(seed.Rows.Documents.Values.SelectMany(d => d.Deletes.Select(x => x.Origin))))
        {
            Store.Receipts[delete] = (Now, RunTime);
        }

        foreach (var message in seed.Rows.Messages.Values.Where(m => m.IsRedacted))
        {
            Store.SeededRedacted[message.Message.Id] = RunTime;
        }

        foreach (var audit in seed.Rows.AuditEvents.Values)
        {
            Store.AuditStored[audit.Origin] = (DateTimeOffset.FromUnixTimeMilliseconds(audit.Hlc.PhysicalMilliseconds), Now, RunTime); // K-2: rows that arrived in a seed count as stored at the import.
        }

        // X-8 (round fourteen, F-36): what a flag reads of the rows the seed carries.
        foreach (var (id, details) in seed.AuditDetails)
        {
            Store.AuditDetails[id] = details;
        }

        foreach (var (id, written) in seed.MessagesWritten)
        {
            Store.MessagesWritten[id] = written;
        }

        Store.Mode = SiteMode.Maintenance;
        Store.SeededFrom = seed.Exporter; // I-7 (decision 106).
        Hear(peer, refusedAsDeregistered, seed.Exporter);
        return AdoptSeeded(seed, peer) with
        {
            ChunkSetsAtFault = new ValueSet<EntityRef>(atFault.Select(g => seed.Rows.Generations[g].Generation)), // G-8: the load names them, whatever becomes of its adoption.
        };
    }

    /// <summary>The comparison of I-10 and the adoption (I-9), once the rows, the cursors and the log starts of a seed are loaded.</summary>
    private RestoreReport AdoptSeeded(SeedPayload seed, PeerAnswer? peer)
    {
        // I-10: "An instance compares what it is told of every stream of its own site", the answer to the incarnation call too. A seed brings no log, but the log start of each starting cursor
        // (K-1, decision 122) holds the change there. As at a restore: one that finds another there stops before its adoption, and the answer is merged by nothing before it.
        if (peer is not null && ShowsGoneBack(peer.Peer, peer.By, peer.Report, loaded: true))
        {
            return StopGoneBackBeforeAdoption(peer.Peer);
        }

        NoteReport(peer); // I-10 (decision 98).
        if (Adopt(peer, NewestOf(seed), true, seed.Exporter) is { } refused)
        {
            Store.PendingAdoption = new PendingAdoption(peer, NewestOf(seed), true, seed.Exporter, null);
            return refused;
        }

        return new RestoreReport(Context.Instance, RestoreStep.Adopted) { Incarnation = Store.Incarnation };
    }

    /// <summary>
    /// Steps 1 and 2 of a restore on the store the engine loaded from a backup: no replicated write before
    /// adoption (I-9). Without a rejoin it opens isolated; with one it is left at the replay, or, when the peer
    /// could not be reached, opens degraded on the operator's acknowledgement.
    /// </summary>
    public RestoreReport Restore(RestoreBackup restore, PeerAnswer? peer, bool refusedAsDeregistered = false)
    {
        Store.Mode = SiteMode.Maintenance;
        Store.IsolatedRestore = false;
        Store.EnableRefusedAsPruned = false;
        Store.PrunedFrom = null; // I-7 (decision 168): a load of a backup starts with no stop at pruned history and nobody who showed one, "since the restore makes the check itself".
        Store.AdoptionRefused = false; // the backup may be of an instance whose own adoption was refused (T-5): this load attempts its own, and has nothing of that one's to attempt again.
        Store.PendingAdoption = null;

        // I-6 (decision 148): "The acknowledgement is given with a load that rejoins. Given with one that does not, it counts for nothing, also once replication is enabled there."
        Store.AcknowledgedDegraded = restore.Rejoin && restore.OpenDegradedIfUnreachable;
        Store.GoneBackFrom = null; // I-10: the instance the backup was taken of may have stopped for it; this one is judged afresh.
        Store.PeerToRegister = null;
        Store.MarkGivenBy = null; // I-6 (decision 146): what gave the backed-up instance its mark is nothing to this one.
        Store.CurrentPeerReport = null; // I-10 (decision 98): what the peer's current incarnation reported counts from the load on.
        Store.SeededFrom = null; // I-7 (decision 106): a restore is no seed, whatever the instance its backup was taken of was.
        foreach (var record in Store.Records)
        {
            record.ReportedAtOpening = false; // D-10 (decision 106): the report at the opening is that seed's; a restore "is reported as any other site is", at the bound.
        }

        Store.Rejoins = restore.Rejoin;
        Store.LastReportByOlder = false;

        Hear(peer, refusedAsDeregistered, Store.RestorePeer);

        // I-10, decision 94: a restore whose loaded rows the answer to the incarnation call shows have gone back stops before its adoption, adopting nothing. The loaded
        // rows are compared by identifier alone: a peer that holds more of a stream than a backup is no evidence. The check comes first: the answer is merged by nothing
        // before it.
        if (peer is not null && ShowsGoneBack(peer.Peer, peer.By, peer.Report, loaded: true))
        {
            return StopGoneBackBeforeAdoption(peer.Peer);
        }

        NoteReport(peer);

        // Step 3, I-7: before any replay, and before the adoption writes anything: a peer that serves a stream only from above what this site holds,
        // while it holds more than this site, no longer has the history the replay needs. The restore stops there, having adopted no incarnation.
        if (restore.Rejoin && peer is not null && PrunedBeyond(peer))
        {
            return StopAtThePrunedHistoryCheck(peer);
        }

        // T-5, I-6 (decision 84, M89): the backup carries the last HLC of the instance it was taken from; the adoption HLCs its rows give for this site's own incarnations
        // raise it, whether or not the peer answers.
        var lastLoaded = Store.LastHlc is { } held && Store.Incarnation is not null
            ? LastLoaded(held, Rows(), Store.CurrentIncarnations.Select(c => (c.Key, c.Value.Hlc)))
            : (Hlc?)null;
        var refused = Adopt(peer, lastLoaded, false, null, rejoins: restore.Rejoin);
        if (refused is not null)
        {
            Store.PendingAdoption = new PendingAdoption(peer, lastLoaded, false, null, restore);
            return refused;
        }

        var incarnation = Store.Incarnation;

        if (!restore.Rejoin)
        {
            RestoreIsolated(); // it opens isolated, also when completed.
        }

        if (restore.StopBeforeReplay)
        {
            return new RestoreReport(Context.Instance, RestoreStep.Adopted) { Incarnation = incarnation };
        }

        if (!restore.Rejoin)
        {
            Store.Mode = SiteMode.OpenIsolated;
            Store.RestoreStep = RestoreStep.OpenIsolated;
            return new RestoreReport(Context.Instance, RestoreStep.OpenIsolated) { Incarnation = incarnation };
        }

        if (peer is null && LeftWithNoPeer())
        {
            return OpenOver(WaitingWithNobodyToAsk());
        }

        if (peer is null)
        {
            if (restore.OpenDegradedIfUnreachable)
            {
                WriteOwnRowIfStale();
                Store.Mode = SiteMode.OpenDegraded;
                Store.RestoreStep = RestoreStep.OpenDegraded;
                return new RestoreReport(Context.Instance, RestoreStep.OpenDegraded) { Incarnation = incarnation };
            }

            Store.RestoreStep = RestoreStep.Replaying;
            return new RestoreReport(Context.Instance, RestoreStep.Replaying) { Incarnation = incarnation };
        }

        return new RestoreReport(Context.Instance, RestoreStep.Adopted) { Incarnation = incarnation };
    }

    /// <summary>I-6: the peer holds an incarnation of this site current, other than the one this instance writes under, adopted above the one this site holds current.</summary>
    private bool HoldsAHigherIncarnationOfThisSite(PeerAnswer peer)
    {
        var mineHlc = Store.CurrentIncarnations.TryGetValue(Site, out var current) ? current.Hlc : default;
        return peer.Entries.Any(e => e.Site == Site && e.IsCurrent && e.Incarnation != Store.Incarnation && e.Hlc is { } hlc && hlc > mineHlc);
    }

    /// <summary>I-7: a peer that serves a stream only from above what this site holds, while it holds more than this site, no longer has the history the replay needs.</summary>
    private bool PrunedBeyond(PeerAnswer peer)
    {
        // I-7 (decision 146): what an older instance of the peer has pruned stops no restore, whatever the stream: the peer's current one may serve it, and shows it itself where it
        // cannot. Only restores ask here: a seed holds its exporter's own state.
        return !IsOlderToARestore(peer.Peer, peer.By, peer.Entries) && ServesFromAbove(peer);
    }

    private bool ServesFromAbove(PeerAnswer peer) => peer.Entries.Any(e => e.Head > Received(e.Stream) && e.Low.Value > Received(e.Stream).Value + 1);

    /// <summary>
    /// I-7 (decision 149): whether the answer to a completion's call that finds a mark standing stops the restore, as a handshake would: the peer no longer serves "a stream of which it has
    /// not yet received the changes up to its mark". What it has pruned above the mark stops nothing, nor what a known older instance has pruned. "A seed is checked at its handshakes
    /// alone", and an instance that has opened has nothing left to replay.
    /// Decision 150: "the fence of a stream, of whatever site, counts as no lower than the head that the report gives": the fence this site knows, which the answer does not move, spares it
    /// nothing up to its mark. It may lie below the mark: of its own old incarnation it is what the backup held, until the next exchange raises it.
    /// </summary>
    private bool PrunedBelowTheStandingMark(PeerAnswer peer) =>
        Store.Mode == SiteMode.Maintenance
        && Store.SeededFrom is null
        && !IsOlderToARestore(peer.Peer, peer.By, peer.Entries)
        && peer.Entries.Any(e => Store.HighWaterMark.TryGetValue(e.Stream, out var mark) && Received(e.Stream) < mark
            && e.Head > Received(e.Stream) && e.Low.Value > Received(e.Stream).Value + 1);

    /// <summary>
    /// I-7: what a credited report shows the peer serves only from above what this site holds, kept with the head it gave: whether this site needs it is judged when it is
    /// asked, against what it then holds and the fence it then knows (<see cref="PrunedStream.StillNeeded"/>).
    /// </summary>
    private void NotePruned(PeerRecord peer, SiteId peerSite, IncarnationId? by, IEnumerable<IncarnationEntry> entries)
    {
        KeepWhatItsOlderGiverSaidOfItsOwnStream(peer, peerSite); // K-1 (decision 168): before the report that replaces it, "asked once the new report or answer is merged".

        // K-1, I-7, X-3 (M73): this is the peer's own report, taken from its current incarnation, or from any where the site holds no row of the peer's site: an answer from any other instance
        // neither clears what the last such report noted nor notes anything itself.
        peer.Pruned.Clear();
        peer.PrunedBy = by;
        foreach (var entry in entries.Where(e => e.Stream != CurrentStream && Received(e.Stream) < e.Head && HasNotReceivedAllBelow(e.Stream, e.Low)))
        {
            peer.Pruned[entry.Stream] = new PrunedStream(entry.Low, entry.Head);
        }
    }

    /// <summary>
    /// K-1 (decision 102): an older instance of the peer, <paramref name="by"/>, says from where it serves the stream it writes under itself. Where this site "has not received every change below
    /// that", it is kept beside the report of the peer's current incarnation; of every other stream it says nothing that is kept. Decision 168: what the instance says later of that stream "takes the
    /// place of what it said before, wherever that is kept: here, or in the last report or answer that the site still keeps of it from when it was the peer's current one", also where it lacks nothing
    /// by now; "a message that does not say from where it serves that stream is no later word on it, and replaces none".
    /// </summary>
    private void NotePrunedByOlder(PeerRecord peer, SiteId peerSite, IncarnationId by, IEnumerable<IncarnationEntry> entries)
    {
        var own = new OriginStream(peerSite, by);
        if (entries.FirstOrDefault(e => e.Stream == own) is not { SaysFromWhere: true } said)
        {
            return;
        }

        foreach (var kept in peer.PrunedBy == by ? new[] { peer.PrunedByOlder, peer.Pruned } : [peer.PrunedByOlder])
        {
            kept.Remove(own);
            if (HasNotReceivedAllBelow(own, said.Low))
            {
                kept[own] = new PrunedStream(said.Low, said.Head);
            }
        }
    }

    /// <summary>
    /// K-1, K-4 (decision 168): the report in <paramref name="record"/> is about to be replaced, dropped or cleared. Where its giver is known by now as an older instance of the peer, "what the older one
    /// said there of the stream it writes under is kept beyond that as an older instance's", where this site has not received every change below it. "The newer one may never show it."
    /// </summary>
    private void KeepWhatItsOlderGiverSaidOfItsOwnStream(PeerRecord record, SiteId peer)
    {
        if (record.PrunedBy is { } giver && KnownAsOlder(peer, giver, []) && record.Pruned.TryGetValue(new OriginStream(peer, giver), out var said)
            && HasNotReceivedAllBelow(new OriginStream(peer, giver), said.Low))
        {
            record.PrunedByOlder[new OriginStream(peer, giver)] = said;
        }
    }

    /// <summary>K-1 (decision 168): what an older instance's word on its own stream is kept by: "what the site has received, and not what it needs then", since a fence may rise and the need with it.</summary>
    private bool HasNotReceivedAllBelow(OriginStream stream, Sequence low) => Received(stream).Value + 1 < low.Value;

    private bool StillNeeded(OriginStream stream, PrunedStream pruned) =>
        pruned.StillNeeded(Received(stream), Store.Retired.TryGetValue(stream.Incarnation, out var retired) ? retired.Fence : null);

    /// <summary>I-7, I-9: a rejoining restore refused by the pruned-history check before its adoption stops there, having adopted no incarnation.</summary>
    private RestoreReport StopAtThePrunedHistoryCheck(PeerAnswer peer)
    {
        Store.RestoreStep = RestoreStep.PrunedHistory;
        Store.PrunedFrom = peer.Peer;
        Store.NotAdopted = true; // decision 51 (86), decision 52 (102, 105): refused by the check, the instance has adopted no incarnation and takes part in no exchange.
        return new RestoreReport(Context.Instance, RestoreStep.PrunedHistory);
    }

    /// <summary>
    /// T-5, decision 83 (M85): "A start of the service attempts it too. A loaded instance that has not adopted, its adoption refused as a write is or as uncorroborated, or
    /// not finished, attempts the adoption when it starts, as the load did: it asks its peer where it has one and makes every check an adoption makes, and where it is
    /// refused again it stays as it was. An instance refused by the pruned-history check is not attempted again (I-9)." <paramref name="peer"/> is the answer to the
    /// call the start made over the instance's link. Returns null where there is nothing to attempt. An adoption interrupted before it finished is not a state the model
    /// holds: its judgement and its writes are one transaction.
    /// The start attempts the adoption, the restore's step 2, and nothing after it: an instance that adopts here is left adopted, in maintenance, as a restore stopped
    /// before its replay is, and its replay and its opening (isolated, degraded on the acknowledgement given at the load, or open) follow at a completion.
    /// </summary>
    public RestoreReport? AdoptAtStart(PeerAnswer? peer, bool refusedAsDeregistered)
    {
        if (!Store.AdoptionRefused || Store.Mode != SiteMode.Maintenance || Store.PendingAdoption is not { } pending)
        {
            // I-6 (decisions 146 and 149): "where it finds the restore adopted meanwhile, the answer to its call counts as that to a completion's, here as in I-5, I-7, I-10, K-2 and K-4". It opens
            // nothing: a start attempts the adoption and nothing after it. One that found nothing to attempt when it began asked nobody, and does not come here.
            return HasGoneBack ? null : TakeAnswer(peer, refusedAsDeregistered);
        }

        Hear(peer, refusedAsDeregistered, Store.RestorePeer ?? pending.Exporter);

        if (peer is not null && ShowsGoneBack(peer.Peer, peer.By, peer.Report, loaded: true))
        {
            return StopGoneBackBeforeAdoption(peer.Peer); // I-10, decision 94: as at the load, of a backup or of a seed, on what the peer answers now, before the adoption.
        }

        NoteReport(peer);

        if (pending.Restore is { Rejoin: true } && peer is not null && PrunedBeyond(peer))
        {
            // I-7, as at the load and at a completion (M25): the check is made on what the peer answers now, before the adoption.
            Store.AdoptionRefused = false;
            Store.PendingAdoption = null;
            return StopAtThePrunedHistoryCheck(peer);
        }

        if (Adopt(peer, pending.LastLoaded, pending.Seeded, pending.Exporter, rejoins: pending.Restore is { Rejoin: true }) is { } again)
        {
            Store.PendingAdoption = pending with { Peer = peer };
            return again;
        }

        Store.PendingAdoption = null;
        if (pending.Restore is { Rejoin: false })
        {
            RestoreIsolated(); // its completion opens it isolated.
        }

        return new RestoreReport(Context.Instance, RestoreStep.Adopted) { Incarnation = Store.Incarnation };
    }

    /// <summary>
    /// <c>replication enable</c> after an isolated restore (or degraded): maintenance again, the read-only
    /// incarnation call, a fresh adoption if the peer holds an incarnation of this site with a higher adoption
    /// HLC (I-6), and the replay's high-water mark.
    /// </summary>
    public RestoreReport EnableReplication(PeerAnswer? peer)
    {
        if (HasGoneBack)
        {
            // I-10 (decision 97), the contract on EnableReplication: an instance that has gone back, isolated or not, answers an enabling for that before any other
            // reason, with the refusal its writes meet, and asks nothing of the peer; one that adopted nothing refuses them as not adopted.
            return new RestoreReport(Context.Instance, RestoreStep.GoneBack) { Incarnation = AdoptedNone ? null : Store.Incarnation, Refusal = ReadOnlyRefusal(lookAgain: false) };
        }

        // I-10: the answer to the enabling's incarnation call is compared first, as a restore's is; a restore opened isolated has adopted, and refuses writes as gone back. Decision 164: also where
        // another enabling has taken the site out of open isolated since the call: the answer "stops it before that, as it does any enabling"; one that has opened stops as any site does.
        if (peer is not null && ShowsGoneBack(peer.Peer, peer.By, peer.Report))
        {
            if (Store.Mode is SiteMode.OpenIsolated or SiteMode.Maintenance)
            {
                return StopGoneBackAfterAdoption(peer.Peer);
            }

            StopGoneBack(peer.Peer);
            return new RestoreReport(Context.Instance, RestoreStep.GoneBack) { Incarnation = Store.Incarnation, Refusal = ReadOnlyRefusal(lookAgain: false) };
        }

        if (Store.Mode != SiteMode.OpenIsolated)
        {
            // `replication enable` follows an isolated restore: on a site that was not opened isolated it is refused as invalid. The contract on RestoreReport.Incarnation
            // (round fifteen, M16): the report names the incarnation adopted, so an instance that has adopted none (its adoption refused, or its restore stopped at the
            // pruned-history check) names none: the incarnation it holds is its loaded rows', the old instance's. K-2 (decision 165): where the restore or the seed's load has stopped at pruned
            // history the enabling reports that step, as a completion there does, and no refusal.
            return new RestoreReport(Context.Instance, Store.RestoreStep ?? RestoreStep.Open)
            {
                Incarnation = AdoptedNone ? null : Store.Incarnation,
                Refusal = StoppedAtPrunedHistory ? null : new Refusal(RefusalKind.Invalid),
            };
        }

        if (LeftWithNoPeer())
        {
            // K-4, decision 48: the enabling asks nothing of a peer its loaded rows hold deregistered, and a site so left with no peer restores as a site with no peer does:
            // no mark is asked for or pending, what the loaded rows hold of each stream is its mark, reached at once, and the replay and the opening follow as at a restore.
            // Decision 155: one that finds the peer deregistered only now "goes on as one that began after the deregistration, ... whatever became of its call: refused, not
            // answered, or answered by any instance of the peer. It takes nothing from an answer, no mark and no word on incarnations": the answer is set aside whole, once the
            // comparison above is made. A site that holds no row for the peer has deregistered nobody, and registers it at the answer below.
            Store.EnableRefusedAsPruned = false;
            Store.Mode = SiteMode.Maintenance;
            Store.IsolatedRestore = false;
            TakeMarkFrom(null); // what the loaded rows hold, given by nobody,
            Store.HwmUnknown = false; // and nothing pending, as at the adoption of a restore left with no peer.
            Store.RestoreStep = RestoreStep.Adopted;
            return new RestoreReport(Context.Instance, RestoreStep.Adopted) { Incarnation = Store.Incarnation };
        }

        if (peer is null)
        {
            return new RestoreReport(Context.Instance, Store.RestoreStep ?? RestoreStep.OpenIsolated) { Incarnation = Store.Incarnation };
        }

        if (KnownAsOlder(peer.Peer, peer.By, peer.Entries))
        {
            // I-6, K-4, I-5 (decision 146): "To an enabling after an isolated restore its answer is no answer: unless it shows that the site has gone back (I-10), the enabling records
            // nothing and the site stays open isolated, as where its peer is out of reach (K-2)": no alert ends, nothing is merged and nobody is registered. That is said of an answer: a
            // refusal as deregistered names no sender (P-9), and is recorded whichever instance of the peer gives it.
            return new RestoreReport(Context.Instance, RestoreStep.OpenIsolated) { Incarnation = Store.Incarnation, PeerCall = ExchangeResult.OlderInstanceAlone };
        }

        Hear(peer, false, null); // K-4: also where the enabling then finds pruned history. An instance that has gone back ends its alerts as it stops.

        // I-7: the pruned-history check comes before anything changes: a refused enable leaves the instance opened isolated. Decision 148: where the site holds no row of the peer's site, "an
        // enabling knows none so"; an instance that a site with the row knows to be an older one was answered above.
        if (ServesFromAbove(peer))
        {
            Store.EnableRefusedAsPruned = true;
            Store.PrunedFrom = peer.Peer;
            return new RestoreReport(Context.Instance, RestoreStep.PrunedHistory) { Incarnation = Store.Incarnation };
        }

        NoteReport(peer); // I-10 (decision 98): an enabling is a restore that rejoins, and opens only after the peer's current incarnation has reported.
        Store.Rejoins = true;
        var (wasRefusedAsPruned, wasIsolated, wasStep) = (Store.EnableRefusedAsPruned, Store.IsolatedRestore, Store.RestoreStep);
        var clockBefore = Store.Awaiting ? Store.Clone() : null;

        // T-5 (decision 84, M90): "Where such an instance has restarted since, and its time still awaits corroboration, the answer to the call its enable makes (I-6)
        // shows it its peer's clock as an exchange does: where that agrees within the bound, the bound included, the time is accepted on it, and the adoption is then
        // judged as a write of a running site is; where it does not agree the time goes on awaiting, and the adoption is judged as any write is while it does." So
        // whether or not the enable adopts afresh. A corroboration by the peer: no audit event.
        if (Store.Awaiting)
        {
            CorroborateByExchange(peer.Wall);
        }

        Store.EnableRefusedAsPruned = false;
        Store.Mode = SiteMode.Maintenance;
        Store.IsolatedRestore = false;
        var mineHlc = Store.CurrentIncarnations.TryGetValue(Site, out var current) ? current.Hlc : default;
        if (peer.Entries.Any(e => e.Site == Site && e.IsCurrent && e.Incarnation != Store.Incarnation && e.Hlc is { } hlc && hlc > mineHlc))
        {
            // T-5, decision 64 (round fifteen, M20): the instance has not restarted since its time was accepted, or (decision 84, M90) its time was accepted above on the
            // answer, and its fresh adoption is judged by the guard as a write of a running site is; a time still awaiting refuses it as uncorroborated.
            // K-4 (decision 95): enabling replication after an isolated restore is a restore that rejoins: the fresh adoption registers the peer where the instance holds
            // no row for it, and a refused one registers nothing.
            // T-8 (seed 103213): the fresh adoption loads nothing, so it names no one as a load does; its stamp is the site's own, above the HLC the site holds (Stamp),
            // and one that raises only the logical counter leaves the name as it was.
            var refused = Adopt(peer, null, false, null, running: true, rejoins: true);
            if (refused is not null)
            {
                // The contract on EnableReplication (round fifteen, M19): a refused enable changes nothing. A re-adoption refused here (T-5) leaves the instance opened
                // isolated under the incarnation it adopted at its restore, writing as before, with nothing pending: a completion finds it opened isolated, and the
                // operator enables again. Adopt refuses before it merges or writes anything, so only what this enable set is taken back. The report names the step the
                // instance stays at, the refusal and the incarnation it keeps (the contract; round fifteen, the report of an enable).
                Store.AdoptionRefused = false;
                Store.EnableRefusedAsPruned = wasRefusedAsPruned;
                if (clockBefore is not null)
                {
                    Store.TakeClockAcceptanceFrom(clockBefore); // decision 84 (M90), decision 66: a time accepted on the answer goes back with the enable it belongs to.
                }

                Store.Mode = SiteMode.OpenIsolated;
                Store.IsolatedRestore = wasIsolated;
                Store.RestoreStep = wasStep;
                return new RestoreReport(Context.Instance, RestoreStep.OpenIsolated) { Incarnation = Store.Incarnation, Refusal = refused.Refusal };
            }
        }
        else
        {
            LearnOfOtherSites(peer);
            TakeMarkFrom(peer);
            Store.RestoreStep = RestoreStep.Adopted;

            // K-4 (decision 95): an enabling that adopts nothing afresh registers the peer at the answer to its call, where the instance holds no row for it and may
            // write; where it may not, at the peer's first later answer at which it may.
            if (Store.RestorePeer is { } pointed && !Store.Peers.ContainsKey(pointed))
            {
                Store.PeerToRegister = pointed;
                RegisterThePeerPointedAt(peer.Peer);
            }
        }

        return new RestoreReport(Context.Instance, RestoreStep.Adopted) { Incarnation = Store.Incarnation };
    }

    /// <summary>I-7: the restore has stopped at pruned history, before its adoption or after it.</summary>
    public bool StoppedAtPrunedHistory => Store.Mode == SiteMode.Maintenance && Store.RestoreStep == RestoreStep.PrunedHistory;

    /// <summary>
    /// I-9, I-7, Semantics.cs (round fifteen, M18, M21): an instance that takes part in no exchange: one that has adopted no incarnation, and one refused by the
    /// pruned-history check, whether before its adoption or at a handshake of its replay after it ("An instance refused by the pruned-history check ... refuses every
    /// write and takes part in no exchange"). It can only be seeded or restored again. I-10: nor does an instance that has gone back.
    /// </summary>
    public bool TakesPartInNoExchange => AdoptedNone || StoppedAtPrunedHistory || HasGoneBack;

    /// <summary>
    /// Step 5: open once the high-water mark is reached and nothing below it is buffered. An instance that
    /// learned during its replay that its incarnation is retired does not open: it stays at the replay,
    /// refused as read-only because its incarnation is retired.
    /// </summary>
    /// <remarks>
    /// I-6, K-4 (decision 72, M38): a pending mark is taken only from <paramref name="answer"/>, the answer to the call this completion made of the peer over the instance's link
    /// (<paramref name="asked"/>), whether or not the site holds a row for the peer. A completion whose call is not answered, or that makes none, leaves the mark pending, whatever an
    /// exchange has brought since. <paramref name="foundAMark"/>: it asked nobody because it found a mark standing when it began.
    /// </remarks>
    public RestoreReport CompleteRestore(PeerAnswer? answer = null, bool refusedAsDeregistered = false, bool asked = false, bool foundAMark = false)
    {
        // Decision 61: an instance that has adopted no incarnation, refused at the pruned-history check or at its adoption, reports none.
        RestoreReport Report(RestoreStep step, Refusal? refusal = null) =>
            new(Context.Instance, step) { Incarnation = AdoptedNone ? null : Store.Incarnation, Refusal = refusal };

        if (HasGoneBack)
        {
            // I-10, the contract on CompleteRestore: an instance that stopped because it has gone back answers so, with the refusal its writes meet, and asks nothing.
            return Report(RestoreStep.GoneBack, ReadOnlyRefusal(lookAgain: false));
        }

        if (Store.Mode != SiteMode.Maintenance || StoppedAtPrunedHistory)
        {
            // K-2, I-9 (decision 146): a completion that began before the restore opened or stopped, and whose call was under way, still takes its answer, for as much as it says.
            // I-7: a restore stopped at pruned history has stopped for good, "it does not replay". Decision 58 (n129): of the two ends, pruned history is shown as the step, since its
            // remedy, a seed, also answers a retirement, which shows as its own alert.
            return (asked ? TakeAnswer(answer, refusedAsDeregistered) : null) ?? Report(Store.RestoreStep ?? RestoreStep.Open);
        }

        if (Store.AdoptionRefused)
        {
            // A load that was refused as uncorroborated and not adopted: completing it attempts the adoption again with what it was given,
            // and answers as the refused load did while the time is still not corroborated (ruled in P0-11). Decision 61 (l62): the same for an adoption
            // that could not stamp, refused again while the counter still cannot stamp, with the refusal of this attempt. Decision 61: each completion asks
            // the peer again, since I-6 merges what the peer reports before adopting and an old answer may lack a later incarnation.
            // K-4 (decision 142): what the call says of a refusal is recorded before anything else is made of it.
            Hear(answer, refusedAsDeregistered, CalledPeer);
            if (Store.PendingAdoption is not { } pending)
            {
                return Report(RestoreStep.Replaying, new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.ClockUncorroborated });
            }

            var peer = asked ? answer : pending.Peer;
            if (peer is not null && ShowsGoneBack(peer.Peer, peer.By, peer.Report, loaded: true))
            {
                return StopGoneBackBeforeAdoption(peer.Peer); // I-10, decision 94: as at the load, of a backup or of a seed, before the adoption attempted again.
            }

            NoteReport(answer);

            if (pending.Restore is { Rejoin: true } && peer is not null && PrunedBeyond(peer))
            {
                // T-5, I-7, K-1, I-9 (round sixteen, M25): an adoption attempted again is the whole adoption: it asks the peer again and makes the pruned-history check on
                // what the peer answers then, before it adopts. Refused by the check, the restore stops there, having adopted no incarnation, as at its start.
                Store.AdoptionRefused = false;
                Store.PendingAdoption = null;
                return StopAtThePrunedHistoryCheck(peer);
            }

            if (Adopt(peer, pending.LastLoaded, pending.Seeded, pending.Exporter, rejoins: pending.Restore is { Rejoin: true }) is { } again)
            {
                Store.PendingAdoption = pending with { Peer = peer };
                return Report(RestoreStep.Replaying, again.Refusal);
            }

            Store.PendingAdoption = null;
            if (pending.Restore is { Rejoin: false })
            {
                // Decision 66 (round seventeen, M35): an adoption attempted again is the adoption it would have been. An isolated restore asks its peer for no mark and
                // captures none (I-6, I-7), as at its first attempt.
                RestoreIsolated();
                Store.Mode = SiteMode.OpenIsolated;
                Store.RestoreStep = RestoreStep.OpenIsolated;
                return Report(RestoreStep.OpenIsolated);
            }
        }

        else if (asked && TakeAnswer(answer, refusedAsDeregistered) is { } ended)
        {
            return ended;
        }

        if (IsFenced)
        {
            Store.RestoreStep = RestoreStep.Replaying;
            return Report(RestoreStep.Replaying, new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.IncarnationRetired });
        }

        if (Store.IsolatedRestore)
        {
            Store.Mode = SiteMode.OpenIsolated; // completing an isolated restore leaves it opened isolated: it opens only through `replication enable`.
            Store.RestoreStep = RestoreStep.OpenIsolated;
            return Report(RestoreStep.OpenIsolated);
        }

        if (MarkPending)
        {
            // The peer could not be reached when the replay began, and has not answered this completion's call (decision 72, M38): the mark stays pending, whatever an
            // exchange has brought since. Decision 146: so it does where only an instance has answered that the site knows to be an older one of its peer; "the peer is out of reach".
            // "A completion that found a mark standing, and so asked nobody, does not open the restore degraded where that mark is pending by its end."
            if (!foundAMark && Store.PendingAdoption is null && Store.AcknowledgedDegraded)
            {
                // I-6: the operator's acknowledgement, given when the restore started, opens it degraded once it is completed. "A restore that has opened stays as it is": a mark pending
                // again because an older instance gave it stays pending too.
                Store.HwmUnknown = true;
                Store.MarkGivenBy = null;
                WriteOwnRowIfStale();
                Store.Mode = SiteMode.OpenDegraded;
                Store.RestoreStep = RestoreStep.OpenDegraded;
                return Report(RestoreStep.OpenDegraded);
            }

            Store.RestoreStep = RestoreStep.Replaying;
            return Report(RestoreStep.Replaying);
        }

        if (AwaitsThePeersCurrentIncarnation && Store.LastReportByOlder && Store.AcknowledgedDegraded)
        {
            // I-6, I-10 (decision 98): while only an instance it knows to be an older one of the peer answers, the peer is out of reach: the restore opens degraded on
            // the operator's acknowledgement, whatever its mark says, or waits (below).
            WriteOwnRowIfStale();
            Store.Mode = SiteMode.OpenDegraded;
            Store.RestoreStep = RestoreStep.OpenDegraded;
            return Report(RestoreStep.OpenDegraded);
        }

        if (LeftWithNoPeer())
        {
            return OpenOver(WaitingWithNobodyToAsk()); // K-4, I-7 (decision 157): it has nobody to ask, and nothing in its buffer is judged before it has registered the peer again.
        }

        var buffered = Buffered();
        var opensOver = new List<ChangeRecord>();
        if (!Store.HighWaterMark.All(mark => Applied(mark.Key, buffered) >= mark.Value))
        {
            // I-7: a peer that has pruned what the replay still needs stops the restore "at the handshake or the answer that shows it, not when it is next completed". What the loaded rows keep of an
            // earlier report raises the alert and stops nothing: the peer may have been put back since, or the instance that gave it may be another than the one that answers now.
            if (WaitingAtTheExporterToo(buffered) is not { } waiting)
            {
                Store.RestoreStep = RestoreStep.Replaying;
                return Report(RestoreStep.Replaying);
            }

            opensOver = waiting;
        }

        if (AwaitsThePeersCurrentIncarnation)
        {
            Store.RestoreStep = RestoreStep.Replaying;
            return Report(RestoreStep.Replaying);
        }

        return OpenOver(opensOver);
    }

    /// <summary>
    /// I-7, D-10 (decisions 106 and 157): opens the site, not degraded, over changes that keep it short of a mark: its marks and watermarks stay, the changes stay in the buffer, and it reports
    /// <paramref name="lost"/> as lost history from now.
    /// </summary>
    private RestoreReport OpenOver(List<ChangeRecord> lost)
    {
        foreach (var record in lost)
        {
            record.ReportedAtOpening = true;
        }

        WriteOwnRowIfStale();
        Store.Mode = SiteMode.Open;
        Store.RestoreStep = RestoreStep.Open;
        return new RestoreReport(Context.Instance, RestoreStep.Open) { Incarnation = Store.Incarnation };
    }

    /// <summary>
    /// K-4, D-10 (decision 157): what a restore left with no peer, which opens over whatever waits, reports at its opening: the changes that wait for a missing dependency, but for those that
    /// are reported with a purge.
    /// </summary>
    private List<ChangeRecord> WaitingWithNobodyToAsk()
    {
        var buffered = Buffered();
        return [.. buffered.Where(r => WaitsForADependency(r) && !WaitsForAPurgedInTheBuffer(r, buffered))];
    }

    /// <summary>
    /// What the answer to the call of a completion does at a load that has adopted, or that has stopped, by the time it arrives; a start whose attempt at adoption finds the restore
    /// adopted takes its answer so too (I-6, decision 146). Returns the report where the restore ends there, and null where the completion goes on.
    /// </summary>
    private RestoreReport? TakeAnswer(PeerAnswer? answer, bool refusedAsDeregistered)
    {
        // K-4 (decision 142): "One whose call is answered ends the alert, whatever becomes of the restore, and leaves the fence"; one "so refused records the fence and the alert, leaves
        // its mark pending, and answers as one whose peer is out of reach", also where the restore has learned that it is retired.
        Hear(answer, refusedAsDeregistered, CalledPeer);
        if (answer is null)
        {
            return null;
        }

        // I-10, decision 94: the answer is compared first; a restore that finds it has gone back stops in its replay, having adopted, and one that has opened stops as any site does.
        if (ShowsGoneBack(answer.Peer, answer.By, answer.Report, loaded: AdoptedNone))
        {
            if (AdoptedNone)
            {
                return StopGoneBackBeforeAdoption(answer.Peer);
            }

            if (Store.Mode == SiteMode.Maintenance)
            {
                return StopGoneBackAfterAdoption(answer.Peer);
            }

            StopGoneBack(answer.Peer);
            return new RestoreReport(Context.Instance, RestoreStep.GoneBack) { Incarnation = Store.Incarnation, Refusal = ReadOnlyRefusal(lookAgain: false) };
        }

        if (StoppedAtPrunedHistory)
        {
            return null; // I-9 (decision 146): "An answer to a completion's call that was under way ends the alert of a refusal (K-4), and does nothing else".
        }

        // I-10 (decision 146): "An answer to a completion's call that finds a mark standing (I-6), judged as if what it says of the peer's incarnations were merged, or that finds the
        // instance open, brings no such report: it may be older than the one that came with the mark."
        var givesAMark = Store.Mode == SiteMode.Maintenance && MarkPendingOnceMerged(answer.Entries);
        if (givesAMark)
        {
            NoteReport(answer);
        }
        else if (Store.Mode == SiteMode.Maintenance && !KnowsIncarnationsOf(answer.Peer) && !IsOlderToARestore(answer.Peer, answer.By, answer.Entries))
        {
            // I-6 (decision 162): such an answer "never puts a restore's peer out of reach, whoever gave it". At a restore without the row of the peer's site, one "from an instance not known so
            // is the last answer as any other is, and the peer is in reach".
            Store.LastReportByOlder = false;
        }

        // K-4 (decision 145): an answer that "names an incarnation of the site adopted above the restore's own registers the peer only in the fresh adoption made on it". A restore
        // opened isolated waits for its enabling.
        var namesALater = HoldsAHigherIncarnationOfThisSite(answer);
        if (!namesALater && !Store.IsolatedRestore)
        {
            RegisterThePeerPointedAt(answer.Peer);
        }

        if (givesAMark && namesALater && !IsFenced)
        {
            // I-6 (M40): "A restore whose mark was pending because its peer was out of reach makes the same check when the peer answers, and adopts afresh where the peer
            // holds an incarnation of the site with a higher adoption HLC." The answer to this completion's call reports an incarnation of this site as current, other than
            // the one this instance writes under, adopted above the one this site holds current. As at an enabling, the pruned-history check comes first: where the peer
            // cannot serve what the replay needs, the restore stops there and adopts nothing. The fresh adoption is a write, judged by the guard as a write of a running site
            // (T-5, decision 64), and it takes its mark from the same answer; one that is refused changes nothing, and the mark stays pending. A restore that a pull has already
            // told that its incarnation is retired "does not adopt afresh: it stays retired (I-8)". That is asked for itself, and not left to the comparison: the restore holds the
            // incarnation that retired its own as the current one, and the peer may name by now one that was adopted above that.
            if (PrunedBeyond(answer))
            {
                return StopReplayAtPrunedHistory(answer.Peer);
            }

            // K-4: the peer is registered in this adoption, where the site holds no row for it; a refused one registers nothing.
            // T-8 (seed 103213): as at an enabling, the fresh adoption loads nothing and names no one as a load does; its own stamp leaves the name as T-8 has it.
            if (Adopt(answer, null, false, null, running: true, rejoins: true) is { } refusedAfresh)
            {
                // I-6: "the completion answers that the restore replays, with the refusal", and that is where the restore stands then, as the refusal has set it.
                Store.AdoptionRefused = false;
                Store.Mode = SiteMode.Maintenance;

                // I-5 (decision 145): what the answer says of the peer's incarnations is merged all the same; what it says of the site's own is not, or the restore would be
                // retired before it can adopt.
                LearnOfOtherSites(answer);
                return new RestoreReport(Context.Instance, RestoreStep.Replaying) { Incarnation = Store.Incarnation, Refusal = refusedAfresh.Refusal };
            }

            return null;
        }

        if (givesAMark ? PrunedBeyond(answer) : PrunedBelowTheStandingMark(answer))
        {
            // I-7, the restore procedure's step 3: the pruned-history check runs "when a restore whose peer was out of reach first reaches it", before the mark is taken from
            // the answer. Where the peer cannot serve what the replay needs, the restore stops there: it takes no mark and writes nothing more, and every later completion
            // reports the same. Decision 149: it is made on every answer to a completion's call, "also where that finds a mark standing", which another attempt took meanwhile.
            return StopReplayAtPrunedHistory(answer.Peer);
        }

        LearnOfOtherSites(answer);
        if (givesAMark)
        {
            // I-6, I-7, decision 55 (131): a mark pending because the peer was out of reach is what the peer's answer said once it answers, whether or not that answer retires this
            // instance's incarnation: the marks are shown, though the instance stays fenced and replaying. Decision 72 (M38): the answer is the one to this completion's call: every
            // stream it reports is listed, one reported at nothing at nothing, each at the higher of the report and what the site has received, the site's own current stream apart.
            // Decision 146: an instance known to be an older one of the peer gives none, and the mark is pending after it.
            TakeMarkFrom(answer);
        }

        return null;
    }

    /// <summary>I-7: the check on the answer to a completion's call stops the restore, which has adopted.</summary>
    private RestoreReport StopReplayAtPrunedHistory(SiteId peer)
    {
        Store.RestoreStep = RestoreStep.PrunedHistory;
        Store.PrunedFrom ??= peer;
        return new RestoreReport(Context.Instance, RestoreStep.PrunedHistory) { Incarnation = Store.Incarnation };
    }

    /// <summary>The site a load's own call goes to: the peer its restore was pointed at, or the exporter of its seed.</summary>
    private SiteId? CalledPeer => Store.RestorePeer ?? Store.PendingAdoption?.Exporter ?? Store.SeededFrom;

    /// <summary>
    /// I-7, D-10, I-10 (decision 106): the changes a seed opens over, short of a mark: the instance is a seed that has received every stream to its mark, and every change
    /// at or below a mark that it holds in the buffer, an embedding set waiting for its generation apart, waits for a missing dependency, for no entity that a buffered purge names, and is among those the exporter's current
    /// incarnation named, in its last report since the load, as held in its buffer for a missing dependency too. Null where the seed stays in replay: a mark not received,
    /// or one change that waits for anything else or that the exporter does not name. A restore that is not a seed never opens so.
    /// </summary>
    private List<ChangeRecord>? WaitingAtTheExporterToo(List<ChangeRecord> buffered)
    {
        if (Store.SeededFrom is not { } exporter || ReportOfThePeersCurrent is null || Store.CurrentPeerReportBy?.Peer != exporter
            || Store.HighWaterMark.Any(mark => Received(mark.Key) < mark.Value))
        {
            return null;
        }

        // An embedding set waiting for its generation (step 9 of D-4) holds no watermark (D-5) and is no part of the test.
        var held = buffered.Where(r => !r.Awaiting && Store.HighWaterMark.TryGetValue(r.Stream, out var mark) && r.Envelope.Coordinates.Sequence <= mark).ToList();
        return held.All(r => WaitsForADependency(r) && !WaitsForAPurgedInTheBuffer(r, buffered)
            && Store.CurrentPeerWaiting.Contains((r.Stream, r.Envelope.Coordinates.Sequence, r.Envelope.Id)))
            ? held
            : null;
    }

    /// <summary>D-10: a change that waits for an entity named by a purge that itself waits in the buffer, as unknown or for clock skew: the purge settles it once it applies (D-2).</summary>
    private bool WaitsForAPurgedInTheBuffer(ChangeRecord record, List<ChangeRecord> buffered) =>
        WaitsFor(record).Any(m => buffered.Any(p => AccountsForWhatWaits(p) && p.Envelope.Entity == m));

    /// <summary>
    /// D-10 (decision 157): a purge in the buffer accounts for what waits for its entity while it waits as unknown or for clock skew. One that waits for a missing dependency "is one that no
    /// origin writes (D-5). It accounts for nothing, and is itself reported as lost history, and so is what waits for its entity".
    /// </summary>
    private bool AccountsForWhatWaits(ChangeRecord buffered) => buffered.Envelope.Operation == OperationKind.Purge && !WaitsForADependency(buffered);

    /// <summary>
    /// I-6, I-10 (decision 98): a restore that rejoins, or an enabling, opens only after the peer's current incarnation has reported to it since its load, unless it
    /// asks nothing of its peer (K-4).
    /// </summary>
    private bool AwaitsThePeersCurrentIncarnation => Store.Rejoins && ReportOfThePeersCurrent is null && !LeftWithNoPeer();

    /// <summary>
    /// R-7, I-9 (ruling of P0-17, finding 94): when a restored or seeded site opens, after a replay, degraded, or isolated and then enabled, it writes
    /// its own row again, with a fresh HLC above everything it replayed, if and only if the row does not already say what the site now is: its
    /// incarnation and the spaces it serves. The test is on the row's content. Where the site may not write at that moment (its clock is
    /// uncorroborated, it is fenced) it writes nothing then. The write carries no actor.
    /// </summary>
    private void WriteOwnRowIfStale()
    {
        // T-5, R-7 (round seventeen, M31): the site looks at the clock "at every write", and an opening that writes nothing is not one: where the row is fresh nothing is
        // looked at and nothing is kept. Where it is stale, the write of the row is judged as any write is.
        var served = Store.Spaces.Values.Where(Serves).Select(x => x.Space).ToHashSet();
        if (Rows().SiteRows.TryGetValue(Site, out var row) && row.CurrentIncarnation == Store.Incarnation && row.ServedEmbeddingSpaces.Value.ToHashSet().SetEquals(served))
        {
            return;
        }

        if (ReadOnlyRefusal(true, true) is not null)
        {
            return;
        }

        var tx = new Transaction(this, Stamp(), new EntityRef(EntityKind.Principal, NewId())) { NoActor = true, PaysAcceptance = true }; // T-5, decisions 65 and 66.
        tx.Add(
            EntityKind.Site,
            new EntityId(Site.Value),
            OperationKind.Update,
            SiteBody(
                Store.Incarnation!.Value,
                Store.Retired.Where(r => r.Value.Site == Site).Select(r => KeyValuePair.Create(new OriginStream(Site, r.Key), r.Value.Fence)),
                Store.Spaces.Values.Where(Serves).Select(s => s.Space).OrderBy(s => s)),
            noActor: true);
    }
}
