using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Sites;

/// <summary>
/// The incarnation update an exchange brings (I-3, I-5, I-8), and of other sites' incarnations the answer
/// to the read-only incarnation call too (I-5; decision 145). Each side of an exchange tells the
/// other every incarnation it knows, of every site: the current one of each site with its adoption
/// HLC, and the retired ones with their fences. The side that receives it merges it, site by site,
/// into the site rows it holds, in the fixed order of I-5: the reported retired map is merged into
/// the held one, each fence the maximum of the fences reported and held and of this site's own
/// received sequence for that incarnation; the retired keys leave the candidates; and the highest
/// remaining candidate, the held current incarnation or the reported one, is current, every other
/// retired at this site's received sequence for it. A site of which no row is held yet has nothing
/// to merge into: its row arrives with its own stream (I-9). What each exchange said of it is kept
/// meanwhile, report by report, and merged in the order the reports came at the end of whichever
/// transaction applies the row (a batch, a handshake or a job judging the buffer again, the skew
/// override), after every change it brings, not at the next exchange, which may never come (I-5,
/// K-1; decisions 58 and 86, the fuzzer's 142 and c8, finding 158).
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

    /// <summary>
    /// What ends every transaction that applies changes: what exchanges said of the incarnations of
    /// each site whose row it applied, while that row was not held, is merged into the row, report by
    /// report in the order they came, and then forgotten (I-5; decisions 58 and 86). It runs after
    /// every change the transaction brings, the received cursors moved over them, so that a fence the
    /// merge sets counts all of them (I-3) and turns none of them away. A merge that retires this
    /// instance's own incarnation fences it from the transaction's commit (I-8). Whatever applied the row, what was
    /// kept of the peer's reports is then looked at again (<see cref="PeerWord.RowArrived"/>; K-1), and the sites are
    /// named to the transaction, which may have an answer to judge by them.
    /// </summary>
    public static async Task MergeKept(ApplyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.SiteRowsArrived.Count == 0)
        {
            return;
        }

        await context.Data.Flush(context.CancellationToken);
        var kept = await context.Data.PendingIncarnations(context.CancellationToken);
        foreach (var site in context.SiteRowsArrived.Order())
        {
            if (await context.Find<SiteRow>(new EntityId(site.Value)) is { } row)
            {
                var merged = row;
                foreach (var report in kept.Where(p => p.Site == site).OrderBy(p => p.Number))
                {
                    merged = await Evaluate(context, merged, Reported(report));
                }

                if (!merged.Equals(row))
                {
                    context.Replace(merged);
                }

                // K-1: what was kept of the peer while nobody's was known to be an older instance's.
                await PeerWord.RowArrived(context.Data, merged, context.CancellationToken);
                context.SiteRowsMerged.Add(site);
            }

            await context.Data.RemovePendingIncarnations(site, context.CancellationToken);
        }

        context.SiteRowsArrived.Clear();
        await context.Data.Flush(context.CancellationToken);
    }

    /// <summary>A report as it was kept, as the exchange reported it.</summary>
    public static IReadOnlyList<ReportedIncarnation> Reported(PendingIncarnationsRow kept)
    {
        ArgumentNullException.ThrowIfNull(kept);
        return [.. kept.Incarnations.Select(i => new ReportedIncarnation(i.Site, i.Incarnation, i.IsCurrent, i.Head, i.AdoptionHlc, i.Fence) { Lowest = i.Lowest })];
    }

    /// <summary>One report of a site's incarnations merged into its row, in the fixed order of I-5.</summary>
    public static async Task<SiteRow> Evaluate(IRuleContext context, SiteRow row, IReadOnlyList<ReportedIncarnation> reported)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(row);
        var (incoming, incomingRetired) = Incoming(reported);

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
            incomingRetired,
            i => received.GetValueOrDefault(i, Sequence.Zero));
        return row with
        {
            CurrentIncarnation = outcome.Shown.Incarnation,
            CurrentIncarnationHlc = outcome.Shown.AdoptionHlc,
            RetiredIncarnations = outcome.Retired,
        };
    }

    /// <summary>
    /// What one report says of a site's incarnations, as I-5 takes it: the current one with its
    /// adoption HLC, where it names one, and the retired ones, each with the highest fence it gives.
    /// </summary>
    public static (IncarnationCandidate? Current, ValueMap<IncarnationId, Sequence> Retired) Incoming(IReadOnlyList<ReportedIncarnation> reported)
    {
        ArgumentNullException.ThrowIfNull(reported);
        var current = reported.FirstOrDefault(r => r.IsCurrent && r.AdoptionHlc is not null);
        IncarnationCandidate? incoming = current is null ? null : new IncarnationCandidate(current.Incarnation, current.AdoptionHlc!.Value);
        var retired = new Dictionary<IncarnationId, Sequence>();
        foreach (var report in reported.Where(r => !r.IsCurrent))
        {
            var fence = report.Fence ?? Sequence.Zero;
            retired[report.Incarnation] = retired.TryGetValue(report.Incarnation, out var known) && known > fence ? known : fence;
        }

        return (incoming, new ValueMap<IncarnationId, Sequence>(retired));
    }
}
