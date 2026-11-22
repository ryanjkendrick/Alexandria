using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Spec.Support;

/// <summary>The builds the coverage names: <c>Unknown(T)</c>, <c>Removal(K: n)</c>, <c>Rules(n, min m)</c>.</summary>
public static class Builds
{
    /// <summary><c>Unknown(T)</c>: the current build, not knowing one change type (D-9).</summary>
    public static SiteBuild Unknown(EntityKind entity, OperationKind operation) =>
        SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([new ChangeType(entity, operation)]) };

    /// <summary><c>Removal(K: n)</c>: the current build, implementing removal version <paramref name="version"/> for a kind (D-9).</summary>
    public static SiteBuild Removal(EntityKind entity, int version) =>
        SiteBuild.Current with
        {
            RemovalVersions = new ValueMap<EntityKind, RemovalVersion>([new(entity, new RemovalVersion(version))]),
        };

    /// <summary><c>Rules(n, min m)</c>: a build stating rule version <paramref name="current"/> and minimum <paramref name="minimumCompatible"/> (P-9).</summary>
    public static SiteBuild Rules(int current, int minimumCompatible) =>
        new(new RuleVersions(new RuleVersion(current), new RuleVersion(minimumCompatible)));
}

/// <summary>
/// Marker strings (<c>"M1"</c> in the coverage): unique text a test puts in content so that
/// <see cref="SpecWorld.FindText"/> can show no copy of it is left after a purge. Deterministic,
/// and shaped so that it occurs nowhere by accident.
/// </summary>
public static class Marker
{
    /// <summary>The marker for <paramref name="label"/>, the same string every time it is asked for.</summary>
    public static string Of(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        return $"zz-marker-{label}-zz";
    }
}

/// <summary>Orders of delivery for the cases that say "in both orders" or "in every permutation".</summary>
public static class Orders
{
    /// <summary>
    /// Every order of the changes of several streams that keeps each stream's own order: the orders
    /// a restored observer can receive them in, since one stream always applies in sequence order
    /// (<c>fresh for each order of {c1, c2, c3} with c1 before c3</c>).
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<T>> Interleavings<T>(params IReadOnlyList<T>[] streams)
    {
        ArgumentNullException.ThrowIfNull(streams);
        var results = new List<IReadOnlyList<T>>();
        Interleave(streams, new int[streams.Length], [], results);
        return results;
    }

    /// <summary>Every permutation of a small set, in a fixed order.</summary>
    public static IReadOnlyList<IReadOnlyList<T>> Permutations<T>(params T[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return Interleavings(items.Select(item => (IReadOnlyList<T>)[item]).ToArray());
    }

    private static void Interleave<T>(IReadOnlyList<T>[] streams, int[] next, List<T> prefix, List<IReadOnlyList<T>> results)
    {
        var done = true;
        for (var s = 0; s < streams.Length; s++)
        {
            if (next[s] >= streams[s].Count)
            {
                continue;
            }

            done = false;
            prefix.Add(streams[s][next[s]]);
            next[s]++;
            Interleave(streams, next, prefix, results);
            next[s]--;
            prefix.RemoveAt(prefix.Count - 1);
        }

        if (done)
        {
            results.Add([.. prefix]);
        }
    }
}

/// <summary>Reading the outcomes and observations the coverage names, asserting nothing.</summary>
public static class Reading
{
    /// <summary><c>.ch[last]</c>: the last change a write logged.</summary>
    public static ChangeRef Last<T>(this WriteOutcome<T> outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return outcome.Changes[^1];
    }

    /// <summary>
    /// <c>got(ch)</c>: the change as it was delivered in an exchange, which is how it was judged on
    /// arrival (buffered, or recorded). After a pull with <c>DeliverTwice</c> this is the second
    /// delivery. Only when the change was not delivered in the exchange does it return the change
    /// as it left the buffer during it; null if neither. For the buffer exit of a change that was
    /// also delivered in the same exchange, use <see cref="FromBufferOf"/>.
    /// </summary>
    public static DeliveredChange? Got(this DeliveryReport report, ChangeRef change)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Delivered.LastOrDefault(d => d.Change.Id == change.Id)
            ?? report.FromBuffer.LastOrDefault(d => d.Change.Id == change.Id);
    }

    /// <summary><c>got(ch)</c> across the reports of a <c>settle</c>, the last report that mentions the change.</summary>
    public static DeliveredChange? Got(this IEnumerable<DeliveryReport> reports, ChangeRef change)
    {
        ArgumentNullException.ThrowIfNull(reports);
        return reports.Select(r => r.Got(change)).LastOrDefault(d => d is not null);
    }

    /// <summary><c>FromBufferOf(ch)</c>, "in FromBuffer": the change as it left the buffer in this exchange, or null.</summary>
    public static DeliveredChange? FromBufferOf(this DeliveryReport report, ChangeRef change)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.FromBuffer.LastOrDefault(d => d.Change.Id == change.Id);
    }

    /// <summary><c>R(B).Buffer has ch</c>: the buffer entry of a change, or null.</summary>
    public static BufferEntry? BufferEntryOf(this ReplicationState replication, ChangeRef change)
    {
        ArgumentNullException.ThrowIfNull(replication);
        return replication.Buffer.FirstOrDefault(e => e.Change.Id == change.Id);
    }

    /// <summary><c>R(B).Cursors[stream]</c>, or null when the instance keeps no cursor for it.</summary>
    public static StreamCursor? CursorOf(this ReplicationState replication, OriginStream stream)
    {
        ArgumentNullException.ThrowIfNull(replication);
        return replication.Cursors.TryGetValue(stream, out var cursor) ? cursor : null;
    }

    /// <summary>A registered peer as this instance sees it (<c>R(A).Peers</c>), or null.</summary>
    public static PeerView? PeerOf(this ReplicationState replication, SiteId peer)
    {
        ArgumentNullException.ThrowIfNull(replication);
        return replication.Peers.FirstOrDefault(p => p.Peer == peer);
    }

    /// <summary>The incarnation of a site an instance knows by identifier, or null.</summary>
    public static KnownIncarnation? IncarnationOf(this ReplicationState replication, IncarnationId incarnation)
    {
        ArgumentNullException.ThrowIfNull(replication);
        return replication.Incarnations.FirstOrDefault(i => i.Incarnation == incarnation);
    }

    /// <summary>The active alerts of a kind (<c>Rep(A) kind active</c>), possibly none.</summary>
    public static IReadOnlyList<Alert> ActiveAlerts(this SiteReport report, AlertKind kind)
    {
        ArgumentNullException.ThrowIfNull(report);
        return [.. report.Alerts.Where(a => a.Kind == kind && a.IsActive)];
    }
}
