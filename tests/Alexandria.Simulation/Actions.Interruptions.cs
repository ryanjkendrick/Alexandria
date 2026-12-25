using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation;

// ---- Between two transactions ------------------------------------------------------------------

/// <summary>
/// Performs <paramref name="Action"/>, and does something to one instance between two of its transactions, once
/// (X-4: one judging of the buffer, one batch and one override are several transactions where a purge bounds them).
/// Where is said by what the instance has committed and not by a number of transactions, so a test names no part of
/// how a side divides its work: <paramref name="At"/> is looked for each time the instance is about to begin a
/// transaction, and once more when the action has ended, and <paramref name="Does"/> happens the first time it holds.
/// It must not hold before the action: that is a mistake of the test, and thrown.
/// The engine does all of it, at the point every host passes before each transaction
/// (<see cref="IInterleaving.Yield"/>), where the instance holds none; a host implements nothing for it but that rule.
/// An interrupted action is an action, and may be interrupted again at another moment.
/// The outcome says when the moment came, so that a test can tell a part that ended there from an action that
/// committed everything at once. Not for an action of a race.
/// </summary>
public sealed record Interrupted<TResult>(SimulationAction<TResult> Action, SiteRef Site, Moment At, Interruption Does)
    : SimulationAction<InterruptedOutcome<TResult>>;

/// <summary>
/// A state an instance has committed, as <see cref="ISimulationObserver.Log"/> shows it, and for its clock
/// <see cref="ISimulationObserver.Replication"/>.
/// </summary>
public abstract record Moment
{
    private Moment()
    {
    }

    /// <summary>The instance has judged the change and is done with it: it stands in its log with a disposition, not in its buffer.</summary>
    public sealed record Settled(ChangeRef Change) : Moment;

    /// <summary>The instance holds the change, waiting in its buffer or not.</summary>
    public sealed record Held(ChangeRef Change) : Moment;

    /// <summary>The instance has logged a change of its own since the action began.</summary>
    public sealed record OwnChange : Moment;

    /// <summary>
    /// The instance's HLC has reached this one (<see cref="ReplicationState.LastHlc"/>), whether by a change it received,
    /// a stamp of its own or the override's raise.
    /// </summary>
    public sealed record ClockReached(Hlc Hlc) : Moment;
}

/// <summary>What happens to the instance at the moment.</summary>
public abstract record Interruption
{
    private Interruption()
    {
    }

    /// <summary>
    /// The instance stops there: no further transaction of the action begins, what it had committed stays, and nobody has
    /// its answer. The service then stops as at any <see cref="StopInstance"/>, and stores its running-time counter as it
    /// does so (K-2), which a crash would not: an age measured across the stop has lost nothing. It is a stopped instance
    /// from then on, and <see cref="StartInstance"/> starts it.
    /// </summary>
    public sealed record Stop : Interruption;

    /// <summary>
    /// The transaction the instance is about to begin cannot begin (<see cref="StoreFailedException"/>), as where the
    /// store is out of reach for a moment; those it begins later can. The instance goes on running, and does with the
    /// failure what the product does with any failure of its store there. It is no failure to try again: a host that
    /// began the transaction anew at once would hide it from the test. When the action has ended there is no
    /// transaction to fail, and nothing happens.
    /// </summary>
    public sealed record Failure : Interruption;

    /// <summary>
    /// The instance's clocks take a step, one that does not start its service: time passes while it works
    /// (<see cref="ClockStep.Elapse"/>), or its wall clock is set.
    /// </summary>
    public sealed record Clock(ClockStep Step) : Interruption;
}

/// <summary>
/// What an <see cref="Interrupted{TResult}"/> did. <paramref name="Moment"/> says when its moment came.
/// <paramref name="Answered"/> is whether the action gave an answer: it gave none where the instance stopped, nor
/// where the failure put to the instance came out of the action.
/// </summary>
public sealed record InterruptedOutcome<TResult>(MomentReached Moment, bool Answered, TResult? Answer);

public enum MomentReached
{
    /// <summary>The action ended, and what the moment names has not come about. Nothing was done to the instance.</summary>
    Never,

    /// <summary>The instance had committed it and was about to begin another transaction of the action.</summary>
    BetweenTransactions,

    /// <summary>The last transaction of the action committed it. A stop or a step of the clocks took place then.</summary>
    AtTheEnd,
}
