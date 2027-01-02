using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Sites;

/// <summary>
/// K-1 (decision 162): the order in which the peers of this site have spoken since the service started: when each last
/// answered an exchange, and when it last refused this site. The transaction that applies a peer's <c>Site</c> row reads
/// it, to judge the answer of its own exchange as of its handshake and to leave alone what was recorded since. Each is
/// noted under the exclusion, in the transaction that records it, so that the order here is that of the transactions; one
/// noted by a transaction that then fails only leaves more alone. It is kept in memory: an exchange does not outlive the
/// service, and what an earlier one noted concerns no exchange of this one.
/// </summary>
internal sealed class ExchangeOrder
{
    private readonly Lock _lock = new();
    private readonly Dictionary<SiteId, long> _answered = [];
    private readonly Dictionary<SiteId, long> _refused = [];
    private readonly Dictionary<SiteId, long> _refusedAsDeregistered = [];
    private long _refusedByAny;
    private long _refusedAsDeregisteredByAny;
    private long _last;

    /// <summary>An exchange with <paramref name="peer"/> was answered, by whichever instance; one that this site itself refuses for its rule version is answered too.</summary>
    public long Answered(SiteId peer)
    {
        lock (_lock)
        {
            return _answered[peer] = ++_last;
        }
    }

    /// <summary>
    /// A refusal was recorded: by <paramref name="peer"/>, or by this site for its rule version of what that one answered;
    /// null where nothing names the peer and the refusal was recorded for every one registered.
    /// </summary>
    public void Refused(SiteId? peer, bool asDeregistered)
    {
        lock (_lock)
        {
            var number = ++_last;
            if (peer is { } named)
            {
                _refused[named] = number;
                _refusedAsDeregistered[named] = asDeregistered ? number : _refusedAsDeregistered.GetValueOrDefault(named);
                return;
            }

            _refusedByAny = number;
            _refusedAsDeregisteredByAny = asDeregistered ? number : _refusedAsDeregisteredByAny;
        }
    }

    /// <summary>Whether the exchange that was answered as <paramref name="number"/> is the last one <paramref name="peer"/> has answered.</summary>
    public bool IsLastAnswered(SiteId peer, long number)
    {
        lock (_lock)
        {
            return _answered.GetValueOrDefault(peer) == number;
        }
    }

    /// <summary>Whether a refusal was recorded after <paramref name="number"/>; the same one met a second time counts as well.</summary>
    public bool RefusedSince(SiteId peer, long number)
    {
        lock (_lock)
        {
            return Math.Max(_refusedByAny, _refused.GetValueOrDefault(peer)) > number;
        }
    }

    /// <summary>Whether a refusal as deregistered was recorded after <paramref name="number"/> (<see cref="RefusedSince"/>).</summary>
    public bool RefusedAsDeregisteredSince(SiteId peer, long number)
    {
        lock (_lock)
        {
            return Math.Max(_refusedAsDeregisteredByAny, _refusedAsDeregistered.GetValueOrDefault(peer)) > number;
        }
    }
}

/// <summary>
/// What a completed handshake carries to the later requests of its pull (<see cref="HandshakeResult.Answer"/>): what the
/// peer answered, for the transaction of that pull that applies the peer's <c>Site</c> row, where the handshake had none
/// to judge the answer by (K-1, I-5). It is handed on as it is and says nothing to a caller.
/// </summary>
public sealed class PulledAnswer
{
    internal PulledAnswer(AnswerOfAPull said) => Said = said;

    internal AnswerOfAPull Said { get; }
}

/// <summary>What <see cref="PulledAnswer"/> holds.</summary>
internal sealed record AnswerOfAPull
{
    public required ExchangeOrder Order { get; init; }

    /// <summary>The place of the answer in <see cref="Order"/>.</summary>
    public required long Number { get; init; }

    public required SiteId Peer { get; init; }

    public required IncarnationId Reporter { get; init; }

    public required DateTimeOffset WallClock { get; init; }

    public required RunningTime RunTime { get; init; }

    /// <summary>The incarnation of this site that the pull was opened under.</summary>
    public required IncarnationId Own { get; init; }

    public required ValueMap<OriginStream, Sequence> Heads { get; init; }

    public required Protocol.RulesStated Rules { get; init; }

    /// <summary>The handshake recorded the pull on the peer's row, so nothing of it is left to record.</summary>
    public required bool Recorded { get; init; }
}
