using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Apply;

/// <summary>
/// One part of a judging of the buffer in a transaction of its own (X-4, D-5; decision 139): the turns up to the next
/// purge that is released, or that purge alone, each with what waited for what it released. The parts of a handshake
/// after its first are such transactions, and those of the override after the one that raised the clock (T-6). A part
/// asks again, under the exclusion, that the instance has not gone back (I-10), and nothing else: a restore that its
/// handshake stopped at pruned history judges on (I-7), and no part is a write of the site's own, so the guard of its
/// clock is not asked (T-5).
/// </summary>
internal sealed class JudgingPart(BufferTurns turns, BuildProfile build, TimeSpan skewBound, Func<DateTimeOffset> wallClock, Func<RunningTime> runTime)
    : ISiteTransaction<JudgingPart.Result>
{
    /// <summary>What a part did: what is left of the turns, what left the buffer, and whether the instance took no part, having gone back.</summary>
    internal sealed record Result(BufferTurns Next, IReadOnlyList<ReceivedChange> FromBuffer, bool TookNoPart);

    public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<TransactionEnd<Result>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
    {
        if (counter?.Incarnation is null || (await writer.State(cancellationToken))?.GoneBack == true)
        {
            return TransactionEnd<Result>.RolledBack(new Result(turns, [], TookNoPart: true));
        }

        var context = new ApplyContext(writer, counter, cancellationToken);
        var receiver = new Receiver(context, build, skewBound, wallClock(), runTime());
        var (next, left) = await receiver.Take(turns, alone: true);
        var fromBuffer = await receiver.JudgeWaitingAgain();
        await receiver.UpdateWatermarks();
        await receiver.RefreshActivity();
        return TransactionEnd<Result>.Committed(new Result(next, [.. left, .. fromBuffer], TookNoPart: false), context.Counter);
    }
}
