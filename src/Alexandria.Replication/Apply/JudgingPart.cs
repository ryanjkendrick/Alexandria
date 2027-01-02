using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Apply;

/// <summary>
/// One part of a judging of the buffer in a transaction of its own (X-4, D-5; decision 139): the turns up to the next
/// purge that is released, or that purge alone, each with what waited for what it released. The parts of a handshake
/// after its first are such transactions, and those of the override after the one that raised the clock (T-6). A part
/// asks again, under the exclusion, that the instance has not gone back (I-10) and that the pruned-history check has
/// not stopped it (I-9): the parts after the one in which a handshake stops its restore do not run, and what they would
/// have judged stays in the buffer (decision 146). It asks nothing else: no part is a write of the site's own, so the
/// guard of its clock is not asked (T-5).
/// </summary>
internal sealed class JudgingPart(BufferTurns turns, BuildProfile build, TimeSpan skewBound, Func<DateTimeOffset> wallClock, Func<RunningTime> runTime)
    : ISiteTransaction<JudgingPart.Result>
{
    /// <summary>What a part did: what is left of the turns, what left the buffer, and whether the instance took no part, having stopped.</summary>
    internal sealed record Result(BufferTurns Next, IReadOnlyList<ReceivedChange> FromBuffer, bool TookNoPart)
    {
        /// <summary>What stopped the instance that took no part was the pruned-history check, and not that it had gone back.</summary>
        public bool AtPrunedHistory { get; init; }
    }

    /// <summary>What the exchange this is part of has to judge at the transaction's end, once what it brought of incarnations is merged (K-1, I-5); null for nothing.</summary>
    public Func<ApplyContext, Task>? AtEnd { get; init; }

    public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<TransactionEnd<Result>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
    {
        var state = await writer.State(cancellationToken);
        if (counter?.Incarnation is null || StoppedInstance.Is(state))
        {
            return TransactionEnd<Result>.RolledBack(
                new Result(turns, [], TookNoPart: true) { AtPrunedHistory = state is { GoneBack: false } && StoppedInstance.AtPrunedHistory(state) });
        }

        var context = new ApplyContext(writer, counter, cancellationToken);
        var receiver = new Receiver(context, build, skewBound, wallClock(), runTime());
        var (next, left) = await receiver.Take(turns, alone: true);
        var fromBuffer = await receiver.JudgeWaitingAgain();
        await receiver.UpdateWatermarks();
        await (AtEnd?.Invoke(context) ?? Task.CompletedTask);
        await receiver.RefreshActivity();
        return TransactionEnd<Result>.Committed(new Result(next, [.. left, .. fromBuffer], TookNoPart: false), context.Counter);
    }
}
