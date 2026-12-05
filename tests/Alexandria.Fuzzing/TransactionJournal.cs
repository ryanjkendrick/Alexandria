using System.Globalization;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;

namespace Alexandria.Fuzzing;

/// <summary>
/// With the trace on, what each transaction of one world recorded (round thirteen). A step's outcome
/// lists the changes an exchange delivered and, apart, those it released from the buffer, so it cannot
/// say where among the deliveries a release happened; round twelve's trace printed every release after
/// every delivery, and a difference of timing read as one of outcome. The journal observes instead,
/// through the contract only, at the interleaving point every host passes before it begins a
/// transaction (<see cref="SimulatedWorld.BeforeEachTransaction"/>): there every earlier transaction is
/// committed, so the difference between two observations is what one transaction committed. For each
/// instance it keeps each change row's disposition and each buffered change's reason and what it waits
/// for, and writes, per transaction that changed any of them: the changes received (with their
/// disposition, or the reason they wait), the changes released from the buffer (with their disposition,
/// what they waited for and the transaction that brought it), the changes whose reason for waiting
/// changed, and how many rows of its own the instance wrote or the log dropped. A transaction is named
/// by its place in the world's run (<c>tx 12</c>), counting only those that changed something; the two
/// worlds count apart. Decision 59 (D-5): a waiting change is judged again at the end of the transaction
/// that brings what it waits for, and a buffer in the order a pull takes streams; with the journal a
/// reader sees both. A transaction rolled back leaves nothing to see.
/// </summary>
internal sealed class TransactionJournal
{
    private readonly WorldRun _world;
    private readonly Dictionary<SiteRef, Snapshot> _last = [];
    private readonly Dictionary<(SiteRef Site, Guid Entity), (int Transaction, ChangeRef Change)> _broughtBy = [];
    private readonly List<Entry> _entries = [];
    private bool _observing;
    private int _transactions;

    private TransactionJournal(WorldRun world) => _world = world;

    /// <summary>Starts a journal of the world's transactions, or none where the world gives no hook.</summary>
    public static TransactionJournal? Attach(WorldRun world)
    {
        if (world.Sim is not SimulatedWorld simulated)
        {
            return null;
        }

        var journal = new TransactionJournal(world);
        simulated.BeforeEachTransaction = journal.Observe;
        return journal;
    }

    /// <summary>One row as the journal keeps it.</summary>
    private sealed record Row(StoredChange Stored, bool Own)
    {
        public string? Disposition => Stored.Disposition?.ToString();
    }

    private sealed record Snapshot(Dictionary<ChangeId, Row> Rows, Dictionary<ChangeId, BufferEntry> Buffer);

    /// <summary>What one transaction recorded at one instance.</summary>
    private sealed record Entry(int Transaction, SiteRef Site, List<Func<Names, string>> Lines);

    /// <summary>Called before every transaction; observes every running instance once.</summary>
    private async ValueTask Observe()
    {
        if (_observing)
        {
            return; // an observation's own read in a transaction of the product
        }

        _observing = true;
        try
        {
            await Look();
        }
        finally
        {
            _observing = false;
        }
    }

    /// <summary>The last look of a step, after its last transaction committed.</summary>
    public async Task Settle()
    {
        _observing = true;
        try
        {
            await Look();
        }
        finally
        {
            _observing = false;
        }
    }

    private async Task Look()
    {
        foreach (var site in _world.Sim.Sites)
        {
            Snapshot now;
            try
            {
                var replication = await _world.Observe.Replication(site);
                if (replication.Mode == SiteMode.Stopped)
                {
                    continue;
                }

                var log = await _world.Observe.Log(site);
                now = new Snapshot(
                    log.Changes.ToDictionary(c => c.Envelope.Id, c => new Row(c, c.Envelope.Coordinates.Origin == replication.Site && c.Envelope.Coordinates.Incarnation == replication.CurrentIncarnation)),
                    replication.Buffer.ToDictionary(b => b.Change.Id));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                continue; // an instance being built, restored or stopped: seen at the next look
            }

            if (!_last.TryGetValue(site, out var before))
            {
                _last[site] = now; // first seen: what it holds is where it starts
                continue;
            }

            var lines = Difference(site, before, now);
            _last[site] = now;
            if (lines.Count > 0)
            {
                _entries.Add(new Entry(++_transactions, site, lines));
            }
        }
    }

    private List<Func<Names, string>> Difference(SiteRef site, Snapshot before, Snapshot now)
    {
        // Within one transaction the order is not observable: what it received is listed first, in the
        // log's order (by stream, then sequence), then what left or changed in the buffer, in the same order.
        var lines = new List<Func<Names, string>>();
        var number = _transactions + 1;
        var wrote = 0;

        // R9 of the review: what brought an entity is the change that first stored something about it at the
        // instance, kept by that change and never overwritten by a later change about the same entity.
        var heldBefore = before.Rows.Values.Select(r => r.Stored.Envelope.EntityId.Value).ToHashSet();
        foreach (var (id, row) in now.Rows.Where(r => !before.Rows.ContainsKey(r.Key)))
        {
            var envelope = row.Stored.Envelope;
            if (envelope.Operation != OperationKind.Purge && !heldBefore.Contains(envelope.EntityId.Value))
            {
                _broughtBy.TryAdd((site, envelope.EntityId.Value), (number, row.Stored.Ref));
            }

            if (row.Own)
            {
                wrote++;
                continue;
            }

            var waits = now.Buffer.GetValueOrDefault(id);
            lines.Add(names => $"received {Describe(row, names)}: " + (waits is null ? row.Disposition ?? "no disposition" : "waits " + Waiting(waits, names)));
        }

        foreach (var (id, row) in now.Rows)
        {
            if (!before.Rows.TryGetValue(id, out var was))
            {
                continue;
            }

            var waited = before.Buffer.GetValueOrDefault(id);
            var waitsNow = now.Buffer.GetValueOrDefault(id);
            if (waited is not null && waitsNow is null)
            {
                var brought = waited.MissingDependencies.Select(d => (Dependency: d, By: _broughtBy.TryGetValue((site, d.Id.Value), out var by) ? by : ((int Transaction, ChangeRef Change)?)null)).ToList();
                lines.Add(names => $"released {Describe(row, names)}: {row.Disposition ?? "no disposition"}; it waited {Waiting(waited, names)}"
                    + string.Concat(brought.Select(b => b.By is { } by
                        ? $"; {Canon.Render(b.Dependency, names)} brought by {Canon.Render(by.Change.Coordinates, names)} in tx {by.Transaction.ToString(CultureInfo.InvariantCulture)}"
                        : $"; {Canon.Render(b.Dependency, names)} brought before the journal began")));
            }
            else if (waited is not null && waitsNow is not null && (waited.Reason != waitsNow.Reason || !waited.MissingDependencies.Equals(waitsNow.MissingDependencies)))
            {
                lines.Add(names => $"waits again {Describe(row, names)}: was {Waiting(waited, names)}, now {Waiting(waitsNow, names)}");
            }
            else if (waited is null && waitsNow is not null)
            {
                lines.Add(names => $"buffered again {Describe(row, names)}: {Waiting(waitsNow, names)}");
            }
            else if (was.Disposition != row.Disposition)
            {
                lines.Add(names => $"recorded again {Describe(row, names)}: {was.Disposition ?? "none"} -> {row.Disposition ?? "none"}");
            }
        }

        if (wrote > 0)
        {
            lines.Add(_ => $"wrote {wrote.ToString(CultureInfo.InvariantCulture)} of its own");
        }

        var dropped = before.Rows.Keys.Count(k => !now.Rows.ContainsKey(k));
        if (dropped > 0)
        {
            lines.Add(_ => $"the log dropped {dropped.ToString(CultureInfo.InvariantCulture)}");
        }

        return lines;
    }

    private static string Describe(Row row, Names names)
    {
        var e = row.Stored.Envelope;
        return $"{Canon.Render(e.Coordinates, names)} {e.EntityType} {e.Operation} {Canon.Render(e.Entity, names)}";
    }

    private static string Waiting(BufferEntry entry, Names names) =>
        entry.MissingDependencies.Count == 0
            ? entry.Reason.ToString()
            : $"{entry.Reason} for {string.Join(", ", entry.MissingDependencies.Select(d => Canon.Render(d, names)))}";

    /// <summary>The lines of the transactions recorded since the last call, and forgets them.</summary>
    public List<string> Take(Names names)
    {
        var lines = _entries.Select(e => $"tx {e.Transaction.ToString(CultureInfo.InvariantCulture)} at {e.Site}: {string.Join(" | ", e.Lines.Select(l => l(names)))}").ToList();
        _entries.Clear();
        return lines;
    }
}
