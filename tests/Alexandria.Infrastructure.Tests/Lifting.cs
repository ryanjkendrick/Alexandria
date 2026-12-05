using Alexandria.Core.Storage;

namespace Alexandria.Infrastructure.Tests;

/// <summary>A transaction that asks for the limits to be lifted, and commits nothing else.</summary>
internal sealed class Lifting : ISiteTransaction<bool>
{
    public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
    {
        await writer.LiftStatementAndIdleLimits(cancellationToken);
        return TransactionEnd<bool>.Committed(true, null);
    }
}
