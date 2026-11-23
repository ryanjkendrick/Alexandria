using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Apply;

/// <summary>
/// What a change's own rule works on, inside the transaction that applies it and under the
/// exclusion that allocates sequences, so that every read a decision makes is of a state no other
/// write can change before this one commits (T-2): the site's rows, its counter as it stands, and
/// the entities that came to exist in this transaction, for the buffer to be judged again by.
/// </summary>
public sealed class ApplyContext
{
    private readonly CancellationToken _cancellationToken;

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

    public Task<T?> Find<T>(EntityId key)
        where T : ReplicatedRow => Data.Find<T>(key, _cancellationToken);

    public void Add(ReplicatedRow row) => Data.Add(row);

    public void Replace(ReplicatedRow row) => Data.Replace(row);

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
