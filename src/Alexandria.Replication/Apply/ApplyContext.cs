using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Apply;

/// <summary>
/// What a change's own rule may do, and all it may read: rows. A rule reads and writes registers,
/// sets and history through row records, which have no projected member, and it is given nothing
/// that reads a projection; so no rule can make a register out of a projected value (P-1).
/// </summary>
public interface IRuleContext
{
    /// <summary>Entities that came to exist in this transaction, for the buffer to be judged again by (D-1).</summary>
    HashSet<EntityRef> Arrived { get; }

    Task<T?> Find<T>(EntityId key)
        where T : ReplicatedRow;

    void Add(ReplicatedRow row);

    void Replace(ReplicatedRow row);

    /// <summary>How far this site holds a stream (I-5).</summary>
    Task<Sequence> Received(OriginStream stream);
}

/// <summary>One row a change wrote: as it stood before (null for a creation) and as it was written.</summary>
public sealed record RowWrite(ReplicatedRow? Before, ReplicatedRow After);

/// <summary>
/// What a change's own rule works on, inside the transaction that applies it and under the
/// exclusion that allocates sequences, so that every read a decision makes is of a state no other
/// write can change before this one commits (T-2): the site's rows, its counter as it stands, the
/// entities that came to exist in this transaction, for the buffer to be judged again by, and the
/// rows each change wrote, with what they held before, for the projections to be brought up to
/// date by (P-1).
/// </summary>
public sealed class ApplyContext : IRuleContext
{
    private readonly CancellationToken _cancellationToken;
    private readonly Dictionary<EntityRef, ReplicatedRow?> _read = [];
    private readonly List<RowWrite> _written = [];

    public ApplyContext(ISiteWriter data, SiteCounter counter, CancellationToken cancellationToken)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
        Counter = counter ?? throw new ArgumentNullException(nameof(counter));
        _cancellationToken = cancellationToken;
    }

    public ISiteWriter Data { get; }

    /// <summary>The counter as the transaction will store it: its clock moves with every change judged (T-3).</summary>
    public SiteCounter Counter { get; set; }

    /// <summary>Entities that came to exist in this transaction, for the buffer to be judged again by (D-1).</summary>
    public HashSet<EntityRef> Arrived { get; } = [];

    public CancellationToken CancellationToken => _cancellationToken;

    /// <summary>
    /// A row as the site holds it. The first read of each row since the writes were last taken is
    /// kept, so that a write to it can be paired with what it held before.
    /// </summary>
    public async Task<T?> Find<T>(EntityId key)
        where T : ReplicatedRow
    {
        var row = await Data.Find<T>(key, _cancellationToken);
        if (row is not null)
        {
            _read.TryAdd(row.Entity, row);
        }

        return row;
    }

    public void Add(ReplicatedRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Data.Add(row);
        _written.Add(new RowWrite(null, row));
    }

    public void Replace(ReplicatedRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Data.Replace(row);
        _written.Add(new RowWrite(_read.GetValueOrDefault(row.Entity), row));
    }

    /// <summary>The rows written since this was last called, each with what it held before; and forgets them.</summary>
    public IReadOnlyList<RowWrite> TakeWritten()
    {
        var written = _written.ToList();
        _written.Clear();
        _read.Clear();
        return written;
    }

    /// <summary>
    /// How far this site holds a stream: its own current one to its head, any other to its received
    /// cursor (I-5 retires an incarnation with a fence of this).
    /// </summary>
    public async Task<Sequence> Received(OriginStream stream)
    {
        if (Counter.Stream == stream)
        {
            return Counter.Head;
        }

        return (await Data.Cursor(stream, _cancellationToken))?.ReceivedSequence ?? Sequence.Zero;
    }
}
