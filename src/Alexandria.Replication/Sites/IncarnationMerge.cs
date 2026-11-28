using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

/// <summary>
/// The incarnation update an exchange brings (I-3, I-5, I-8). Each side of an exchange tells the
/// other every incarnation it knows, of every site: the current one of each site with its adoption
/// HLC, and the retired ones with their fences. The side that receives it merges it, site by site,
/// into the site rows it holds, in the fixed order of I-5: the reported retired map is merged into
/// the held one, each fence the maximum of the fences reported and held and of this site's own
/// received sequence for that incarnation; the retired keys leave the candidates; and the highest
/// remaining candidate, the held current incarnation or the reported one, is current, every other
/// retired at this site's received sequence for it. A site of which no row is held yet has nothing
/// to merge into: its row arrives with its own stream (I-9). What each exchange said of it is kept
/// meanwhile, report by report, and merged in the order the reports came, in the transaction in
/// which the row arrives, not at the next exchange, which may never come (I-5, K-1; decision 58,
/// the fuzzer's 142 and c8).
/// <para>
/// The merge runs under the exclusion that allocates sequences, in the transaction of the
/// handshake. When it retires this instance's own current incarnation, the instance is fenced from
/// that commit on (I-8): its fence is what it has written, its received sequence for its own stream
/// being its head, and no write of its own commits above it, since every write reads the fence
/// under the same exclusion before it takes a sequence (T-1).
/// </para>
/// </summary>
internal static class IncarnationMerge
{
    /// <summary>
    /// Merges what the other side of an exchange reported. Returns whether this merge fenced this
    /// instance: its own incarnation was not retired before it, and is now.
    /// </summary>
    public static async Task<bool> Merge(ApplyContext context, SiteId self, IEnumerable<ReportedIncarnation> reported)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(reported);
        var wasFenced = await IsFenced(context.Data, context.Counter, self, context.CancellationToken);
        foreach (var ofSite in reported.GroupBy(r => r.Site).OrderBy(g => g.Key))
        {
            if (await context.Find<SiteRow>(new EntityId(ofSite.Key.Value)) is not { } row)
            {
                await Keep(context, ofSite.Key, new ValueList<PeerIncarnation>(ofSite.Select(i => i.ToKept())));
                continue;
            }

            var merged = await Evaluate(context, row, ofSite.ToList());
            if (!merged.Equals(row))
            {
                context.Replace(merged);
            }
        }

        await context.Data.Flush(context.CancellationToken);
        return !wasFenced && await IsFenced(context.Data, context.Counter, self, context.CancellationToken);
    }

    /// <summary>
    /// Merges into each site row now held what an exchange said of that site's incarnations while
    /// its row was not held, and forgets it (decision 58): called at the end of every transaction
    /// that may apply a site's row, a batch and a handshake that judges the buffer again. Returns
    /// whether this merge fenced this instance, which a report of another site cannot do.
    /// </summary>
    public static async Task<bool> MergePending(ApplyContext context, SiteId self)
    {
        ArgumentNullException.ThrowIfNull(context);
        await context.Data.Flush(context.CancellationToken);
        var pending = await context.Data.PendingIncarnations(context.CancellationToken);
        if (pending.Count == 0)
        {
            return false;
        }

        var wasFenced = await IsFenced(context.Data, context.Counter, self, context.CancellationToken);
        foreach (var ofSite in pending.GroupBy(p => p.Site))
        {
            if (await context.Find<SiteRow>(new EntityId(ofSite.Key.Value)) is not { } held)
            {
                continue;
            }

            var row = held;
            foreach (var kept in ofSite.OrderBy(p => p.Number))
            {
                var reported = kept.Incarnations
                    .Select(i => new ReportedIncarnation(i.Site, i.Incarnation, i.IsCurrent, i.Head, i.AdoptionHlc, i.Fence) { Lowest = i.Lowest })
                    .ToList();
                row = await Evaluate(context, row, reported);
            }

            if (!row.Equals(held))
            {
                context.Replace(row);
            }

            await context.Data.RemovePendingIncarnations(ofSite.Key, context.CancellationToken);
        }

        await context.Data.Flush(context.CancellationToken);
        return !wasFenced && await IsFenced(context.Data, context.Counter, self, context.CancellationToken);
    }

    /// <summary>
    /// Keeps one more report of a site whose row is not held, after those kept of it; one equal to
    /// the last kept adds nothing.
    /// </summary>
    private static async Task Keep(ApplyContext context, SiteId site, ValueList<PeerIncarnation> incarnations)
    {
        await context.Data.Flush(context.CancellationToken);
        var kept = (await context.Data.PendingIncarnations(context.CancellationToken)).Where(p => p.Site == site).ToList();
        if (kept.Count != 0 && kept[^1].Incarnations.Equals(incarnations))
        {
            return;
        }

        var number = kept.Count == 0 ? 1 : kept[^1].Number + 1;
        await context.Data.Put(new PendingIncarnationsRow { Site = site, Number = number, Incarnations = incarnations }, context.CancellationToken);
    }

    /// <summary>
    /// Whether this instance is fenced: it has an incarnation, and its own site row holds that
    /// incarnation retired (I-8). Read under the exclusion by every write before it is stamped.
    /// </summary>
    public static async Task<bool> IsFenced(ISiteReader reader, SiteCounter? counter, SiteId self, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (counter?.Incarnation is not { } incarnation)
        {
            return false;
        }

        var own = await reader.Find<SiteRow>(new EntityId(self.Value), cancellationToken);
        return own is not null && own.RetiredIncarnations.ContainsKey(incarnation);
    }

    private static async Task<SiteRow> Evaluate(ApplyContext context, SiteRow row, IReadOnlyList<ReportedIncarnation> reported)
    {
        var current = reported.FirstOrDefault(r => r.IsCurrent && r.AdoptionHlc is not null);
        IncarnationCandidate? incoming = current is null ? null : new IncarnationCandidate(current.Incarnation, current.AdoptionHlc!.Value);
        var incomingRetired = new Dictionary<IncarnationId, Sequence>();
        foreach (var retired in reported.Where(r => !r.IsCurrent))
        {
            var fence = retired.Fence ?? Sequence.Zero;
            incomingRetired[retired.Incarnation] = incomingRetired.TryGetValue(retired.Incarnation, out var known) && known > fence ? known : fence;
        }

        // I-3: every fence is at least this site's received sequence for its incarnation, read for
        // every incarnation the update names.
        var received = new Dictionary<IncarnationId, Sequence>();
        var named = new[] { row.CurrentIncarnation }
            .Concat(incoming is { } arriving ? [arriving.Incarnation] : [])
            .Concat(row.RetiredIncarnations.Keys)
            .Concat(incomingRetired.Keys)
            .Distinct();
        foreach (var incarnation in named)
        {
            received[incarnation] = await context.Received(new OriginStream(row.Id, incarnation));
        }

        var outcome = IncarnationUpdate.Evaluate(
            new IncarnationCandidate(row.CurrentIncarnation, row.CurrentIncarnationHlc),
            row.RetiredIncarnations,
            incoming,
            new ValueMap<IncarnationId, Sequence>(incomingRetired),
            i => received.GetValueOrDefault(i, Sequence.Zero));
        return row with
        {
            CurrentIncarnation = outcome.Shown.Incarnation,
            CurrentIncarnationHlc = outcome.Shown.AdoptionHlc,
            RetiredIncarnations = outcome.Retired,
        };
    }
}
