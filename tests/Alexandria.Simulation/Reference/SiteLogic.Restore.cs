using System.Globalization;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// Stage 3, incarnations (I-1 to I-9): the adoption of a new incarnation by a restore, a seed or the
// enabling of replication, with the high-water mark of the replay, and the open check.

/// <summary>What the read-only incarnation call answered: the peer's incarnations and its wall clock (T-5, I-6).</summary>
internal sealed record PeerAnswer(IReadOnlyList<IncarnationEntry> Entries, DateTimeOffset Wall);

internal sealed partial class SiteLogic
{
    /// <summary>The highest HLC the loaded rows hold: the "last HLC" a restored or seeded site is judged against (T-5).</summary>
    private static Hlc? MaxHlc(RegisterState rows)
    {
        var all = new List<Hlc>();
        foreach (var p in rows.Projects.Values)
        {
            all.AddRange([p.RequestedKey.Hlc, p.Name.Hlc, p.Visibility.Hlc, .. p.Deletes.Select(d => d.DeletedHlc), .. p.RestoreHlc is { } r ? [r] : Array.Empty<Hlc>()]);
        }

        foreach (var p in rows.Pages.Values)
        {
            all.AddRange([p.ProjectId.Hlc, p.RequestedParent.Hlc, p.Title.Hlc, p.Position.Hlc, .. p.Deletes.Select(d => d.DeletedHlc), .. p.RestoreHlc is { } r ? [r] : Array.Empty<Hlc>()]);
        }

        foreach (var d in rows.Documents.Values)
        {
            all.AddRange([d.ProjectId.Hlc, d.Title.Hlc, d.FolderPath.Hlc, .. d.Deletes.Select(x => x.DeletedHlc), .. d.RestoreHlc is { } r ? [r] : Array.Empty<Hlc>()]);
        }

        all.AddRange(rows.Revisions.Values.Select(r => r.Hlc));
        all.AddRange(rows.Attachments.Values.SelectMany(a => (a.Deleted is { } x ? [x.DeletedHlc] : Array.Empty<Hlc>()).Concat(a.RestoreHlc is { } r ? [r] : Array.Empty<Hlc>())));
        all.AddRange(rows.Relations.Values.SelectMany(r => (r.Role is { } role ? [role.Hlc] : Array.Empty<Hlc>()).Concat(r.Flag is { } flag ? [flag.Hlc] : Array.Empty<Hlc>())));
        all.AddRange(rows.Principals.Values.SelectMany(p => new[] { p.DisplayName.Hlc, p.IsDisabled.Hlc }));
        all.AddRange(rows.Credentials.Values.SelectMany(c => new[] { c.PasswordHash.Hlc, c.IsEnabled.Hlc, c.IsBreakGlass.Hlc, c.MustChangePassword.Hlc }));
        all.AddRange(rows.Conversations.Values.Select(c => c.CreatedHlc));
        all.AddRange(rows.Messages.Values.Select(m => m.Hlc));
        all.AddRange(rows.AuditEvents.Values.Select(a => a.Hlc));
        all.AddRange(rows.SiteRows.Values.SelectMany(s => new[] { s.CurrentIncarnationHlc, s.ServedEmbeddingSpaces.Hlc }));
        return all.Count == 0 ? null : all.Max();
    }

    /// <summary>I-7: the sequence a stream's replay drains to: the peer's head, or for a retired stream the fence (the highest sequence known for this site's own).</summary>
    private Sequence? MarkFor(OriginStream stream, Sequence head)
    {
        if (stream == CurrentStream)
        {
            return null;
        }

        return Store.Retired.TryGetValue(stream.Incarnation, out var retired)
            ? (retired.Site == Site ? retired.Fence : new Sequence(Math.Min(head.Value, retired.Fence.Value)))
            : head;
    }

    /// <summary>The high-water mark captured at the start of the replay (step 4): the peer's current sequences and fences, and the fences of this site's own retired streams.</summary>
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

        foreach (var (incarnation, retired) in Store.Retired.Where(r => r.Value.Site == Site))
        {
            var stream = new OriginStream(Site, incarnation);
            if (!Store.HighWaterMark.ContainsKey(stream) && retired.Fence > Received(stream))
            {
                Store.HighWaterMark[stream] = retired.Fence;
            }
        }
    }

    /// <summary>
    /// I-1, I-5, I-6, I-9: adopts a new incarnation. The time is judged as after a reboot against the last HLC
    /// the loaded rows hold (T-5); the peer's HLCs are merged first; every other incarnation of this site is
    /// retired at the highest sequence known (the site's own, the peer's head, the peer's fence), its cursor
    /// starting at what the site holds; and the adoption is the first write of the new incarnation. Returns a
    /// refusal when the time is uncorroborated, and then nothing replicated is written.
    /// </summary>
    private RestoreReport? Adopt(PeerAnswer? peer, Hlc? lastLoaded, bool seeded, SiteId? exporter)
    {
        var bound = BoundMilliseconds;
        var withinBound = lastLoaded is not { } last || WallMilliseconds - last.PhysicalMilliseconds <= bound;
        var agrees = peer is not null && Math.Abs((peer.Wall - Now).TotalMilliseconds) <= bound;
        var accepted = withinBound || Context.Sources.Synchronisation.IsSynchronised || agrees;
        var withoutPeer = !accepted && !seeded && !HasPeer();
        if (!accepted && !withoutPeer)
        {
            Store.AdoptionRefused = true;
            Store.Mode = SiteMode.Maintenance;
            Store.RestoreStep = null;
            return new RestoreReport(Context.Instance, RestoreStep.Replaying)
            {
                Refusal = new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.ClockUncorroborated },
            };
        }

        Store.AdoptionRefused = false;

        // I-6: merge what the peer reports before adopting.
        foreach (var entry in peer?.Entries ?? [])
        {
            if (entry.Hlc is { } hlc)
            {
                AdvanceTo(hlc);
            }
        }

        if (peer is not null)
        {
            Learn(peer.Entries);
        }

        var oldIncarnation = Store.Incarnation;
        var oldSequence = Store.OwnSequence;
        var incarnation = IncarnationId.NewRandom(Context.Sources.Random);
        Store.Incarnation = incarnation;
        Store.OwnSequence = 0;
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
            Store.Cursors.TryAdd(stream, new CursorRecord(held, null)); // I-7: the cursor starts at what the site holds.
        }

        Store.CurrentIncarnations[Site] = (incarnation, adoption);
        var hasRow = Rows().SiteRows.ContainsKey(Site);
        var tx = new Transaction(this, adoption, new EntityRef(EntityKind.Principal, NewId()));
        tx.Add(
            EntityKind.Site,
            new EntityId(Site.Value),
            hasRow ? OperationKind.Update : OperationKind.Create,
            SiteBody(incarnation, Store.Retired.Where(r => r.Value.Site == Site).Select(r => KeyValuePair.Create(new OriginStream(Site, r.Key), r.Value.Fence))));
        var siteRef = new EntityRef(EntityKind.Site, new EntityId(Site.Value));
        AddAudit(tx, AuditClass.Administrative, AuditActions.IncarnationAdopted, siteRef);
        if (exporter is { } source)
        {
            // Loading a seed registers its exporter, with the audit event that any registration writes.
            AddAudit(tx, AuditClass.Administrative, AuditActions.PeerChanged, new EntityRef(EntityKind.Site, new EntityId(source.Value)));
        }

        if (withoutPeer)
        {
            AddAudit(tx, AuditClass.Administrative, AuditActions.ClockAcceptedWithoutPeer, siteRef);
        }

        Accept(); // T-5: the accepted time is the second reference; the adoption is a corroboration.
        CaptureHighWaterMark(peer?.Entries.Select(e => KeyValuePair.Create(e.Stream, e.Head)) ?? []);
        Store.HwmUnknown = peer is null && !seeded;
        Store.Mode = SiteMode.Maintenance;
        Store.RestoreStep = RestoreStep.Adopted;
        return null;
    }

    /// <summary>
    /// Loads a seed on an empty store and adopts (I-1, I-6, I-9). The exporter is registered as an enabled peer,
    /// in the adoption, with the audit event any registration writes. A seed whose exporter is out of reach
    /// still adopts and opens: it lacks only what replication brings.
    /// </summary>
    public RestoreReport LoadSeed(SeedPayload seed, PeerAnswer? peer, bool refusedAsDeregistered = false)
    {
        Store.BaseRows = seed.Rows;
        foreach (var (stream, sequence) in seed.Cursors)
        {
            Store.Cursors[stream] = new CursorRecord(sequence, null);
        }

        foreach (var (site, incarnation, hlc) in seed.Current)
        {
            Store.CurrentIncarnations[site] = (incarnation, hlc);
        }

        foreach (var (incarnation, site, fence) in seed.Retired)
        {
            Store.Retired[incarnation] = (site, fence);
        }

        Store.Peers[seed.Exporter] = new PeerRecord();
        foreach (var held in seed.Chunks)
        {
            Store.Chunks[held.Key] = held.Value;
        }

        foreach (var (key, (view, generation)) in seed.Vectors)
        {
            Store.Vectors[key] = view;
            Store.VectorGeneration[key] = generation;
        }

        // K-2: rows that arrived in a seed count as stored at the import.
        foreach (var delete in seed.Rows.Projects.Values.SelectMany(p => p.Deletes.Select(d => d.Origin))
            .Concat(seed.Rows.Pages.Values.SelectMany(p => p.Deletes.Select(d => d.Origin)))
            .Concat(seed.Rows.Documents.Values.SelectMany(d => d.Deletes.Select(x => x.Origin))))
        {
            Store.Receipts[delete] = (Now, RunTime);
        }

        Store.Mode = SiteMode.Maintenance;
        var refused = Adopt(peer, MaxHlc(seed.Rows), true, seed.Exporter);
        Store.DeregisteredByPeer |= refused is null && refusedAsDeregistered; // K-4: fenced by the refusal from the moment it opens.
        return refused ?? new RestoreReport(Context.Instance, RestoreStep.Adopted) { Incarnation = Store.Incarnation };
    }

    /// <summary>
    /// Steps 1 and 2 of a restore on the store the engine loaded from a backup: no replicated write before
    /// adoption (I-9). Without a rejoin it opens isolated; with one it is left at the replay, or, when the peer
    /// could not be reached, opens degraded on the operator's acknowledgement.
    /// </summary>
    public RestoreReport Restore(RestoreBackup restore, PeerAnswer? peer, bool refusedAsDeregistered = false)
    {
        Store.Mode = SiteMode.Maintenance;
        var refused = Adopt(peer, Store.LastHlc is { } held && Store.Incarnation is not null ? held : null, false, null);
        if (refused is not null)
        {
            return refused;
        }

        Store.DeregisteredByPeer |= refusedAsDeregistered; // K-4: fenced by the refusal from the moment it opens.
        var incarnation = Store.Incarnation;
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

        if (peer is null)
        {
            if (restore.OpenDegradedIfUnreachable)
            {
                Store.Mode = SiteMode.OpenDegraded;
                Store.RestoreStep = RestoreStep.OpenDegraded;
                return new RestoreReport(Context.Instance, RestoreStep.OpenDegraded) { Incarnation = incarnation };
            }

            Store.RestoreStep = RestoreStep.Replaying;
            return new RestoreReport(Context.Instance, RestoreStep.Replaying) { Incarnation = incarnation };
        }

        return new RestoreReport(Context.Instance, RestoreStep.Adopted) { Incarnation = incarnation };
    }

    /// <summary>
    /// <c>replication enable</c> after an isolated restore (or degraded): maintenance again, the read-only
    /// incarnation call, a fresh adoption if the peer holds an incarnation of this site with a higher adoption
    /// HLC (I-6), and the replay's high-water mark.
    /// </summary>
    public RestoreReport EnableReplication(PeerAnswer? peer)
    {
        if (peer is null)
        {
            return new RestoreReport(Context.Instance, Store.RestoreStep ?? RestoreStep.OpenIsolated) { Incarnation = Store.Incarnation };
        }

        Store.Mode = SiteMode.Maintenance;
        var mineHlc = Store.CurrentIncarnations.TryGetValue(Site, out var current) ? current.Hlc : default;
        if (peer.Entries.Any(e => e.Site == Site && e.IsCurrent && e.Incarnation != Store.Incarnation && e.Hlc is { } hlc && hlc > mineHlc))
        {
            var refused = Adopt(peer, Store.LastHlc, false, null);
            if (refused is not null)
            {
                return refused;
            }
        }
        else
        {
            Learn(peer.Entries);
            CaptureHighWaterMark(peer.Entries.Select(e => KeyValuePair.Create(e.Stream, e.Head)));
            Store.RestoreStep = RestoreStep.Adopted;
        }

        return new RestoreReport(Context.Instance, RestoreStep.Adopted) { Incarnation = Store.Incarnation };
    }

    /// <summary>
    /// Step 5: open once the high-water mark is reached and nothing below it is buffered. An instance that
    /// learned during its replay that its incarnation is retired does not open: it stays at the replay,
    /// refused as read-only because its incarnation is retired.
    /// </summary>
    public RestoreReport CompleteRestore()
    {
        RestoreReport Report(RestoreStep step, Refusal? refusal = null) =>
            new(Context.Instance, step) { Incarnation = Store.Incarnation, Refusal = refusal };

        if (Store.Mode != SiteMode.Maintenance)
        {
            return Report(Store.RestoreStep ?? RestoreStep.Open);
        }

        if (Store.AdoptionRefused)
        {
            // A load that was refused as uncorroborated and not adopted: completing it answers as the refused load did.
            return Report(RestoreStep.Replaying, new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.ClockUncorroborated });
        }

        if (IsFenced)
        {
            Store.RestoreStep = RestoreStep.Replaying;
            return Report(RestoreStep.Replaying, new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.IncarnationRetired });
        }

        if (Store.HwmUnknown)
        {
            // The peer could not be reached when the replay began: its sequences are known from the first exchange since.
            var peers = Store.Peers.Values.Where(p => p.LastSuccessAt is not null).ToList();
            if (peers.Count == 0)
            {
                Store.RestoreStep = RestoreStep.Replaying;
                return Report(RestoreStep.Replaying);
            }

            CaptureHighWaterMark(peers.SelectMany(p => p.ReportedHeads));
            Store.HwmUnknown = false;
        }

        var buffered = Buffered();
        if (!Store.HighWaterMark.All(mark => Applied(mark.Key, buffered) >= mark.Value))
        {
            Store.RestoreStep = RestoreStep.Replaying;
            return Report(RestoreStep.Replaying);
        }

        Store.Mode = SiteMode.Open;
        Store.RestoreStep = RestoreStep.Open;
        return Report(RestoreStep.Open);
    }
}
