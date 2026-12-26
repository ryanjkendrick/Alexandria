using Alexandria.Core;
using Alexandria.Replication.Protocol;

namespace Alexandria.Replication.Tests.Product;

/// <summary>
/// A link on which one change of the peer arrives as another than was sent, whatever the test makes of it: for a
/// change that no site writes and the shared contract has no forgery for.
/// </summary>
internal sealed class AlteredChanges(IPeerLink inner, ChangeId change, Func<WireChange, WireChange> alter) : IPeerLink
{
    /// <summary>How often the change came by, so that a test knows that it did.</summary>
    public int Altered { get; private set; }

    public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
        await inner.Send(request, cancellationToken) is not { } answer ? null
            : ReplicationMessage.FromBytes(answer) is ChangesAnswer changes ? (changes with { Changes = [.. changes.Changes.Select(Alter)] }).ToBytes()
            : answer;

    private WireChange Alter(WireChange sent)
    {
        if (sent.Id != change)
        {
            return sent;
        }

        Altered++;
        return alter(sent);
    }
}
