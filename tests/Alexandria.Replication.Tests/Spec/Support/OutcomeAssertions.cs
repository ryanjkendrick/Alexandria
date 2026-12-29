using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Spec.Support;

/// <summary>
/// Assertions on outcomes: of writes, of delivered changes, of exchanges and of alerts. Each fails
/// with a message that says, in the words of the rules, what was expected and what was found.
/// </summary>
public static class OutcomeAssertions
{
    /// <summary><c>.ok</c>: the write committed. Returns the result.</summary>
    public static T AssertCommitted<T>(this WriteOutcome<T> outcome, string? what = null)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        if (outcome.Refusal is { } refusal)
        {
            Assert.Fail($"Expected {what ?? "the write"} to commit, but it was refused: {Describe(refusal)}.");
        }

        return outcome.Value;
    }

    /// <summary>
    /// <c>.refused(K)</c> or <c>.refused(ReadOnly, reason)</c>: the write was refused with that kind
    /// (and, when given, that read-only reason), and logged no change (X-2: nothing a refused write
    /// wrote is kept).
    /// </summary>
    public static Refusal AssertRefused<T>(this WriteOutcome<T> outcome, RefusalKind kind, ReadOnlyReason? readOnlyReason = null)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var expected = readOnlyReason is null ? $"{kind} ({Rule(kind)})" : $"{kind} because {readOnlyReason}";
        if (outcome.Refusal is not { } refusal)
        {
            Assert.Fail($"Expected the write to be refused as {expected}, but it committed and logged {outcome.Changes.Count} change(s).");
            throw new InvalidOperationException("unreachable");
        }

        if (refusal.Kind != kind || (readOnlyReason is not null && refusal.ReadOnlyReason != readOnlyReason))
        {
            Assert.Fail($"Expected the write to be refused as {expected}, but it was refused as {Describe(refusal)}.");
        }

        if (outcome.Changes.Count != 0)
        {
            Assert.Fail($"A refused write keeps nothing it wrote (X-2), but this one reports {outcome.Changes.Count} change(s).");
        }

        return refusal;
    }

    /// <summary><c>got(ch) disposition</c> or <c>disp(A, ch) disposition</c>: what a site recorded for a change.</summary>
    public static void AssertDisposition(this ChangeDisposition? actual, ChangeDisposition expected, string? what = null)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (actual != expected)
        {
            Assert.Fail(
                $"Expected {what ?? "the change"} to be recorded as {expected} ({Explain(expected)}), " +
                $"but it was {(actual is null ? "not recorded (no disposition: absent, or still buffered)" : $"{actual} ({Explain(actual)})")}.");
        }
    }

    /// <summary><c>got(ch) disposition</c>: the change was delivered or left the buffer in this exchange, and was recorded so.</summary>
    public static DeliveredChange AssertDisposition(this DeliveredChange? delivered, ChangeDisposition expected, string? what = null)
    {
        var change = RequireDelivered(delivered, what);
        change.Disposition.AssertDisposition(expected, what ?? change.Type.ToString());
        return change;
    }

    /// <summary><c>got(ch) Buffered reason</c>: the change was held in the buffer for that reason.</summary>
    public static DeliveredChange AssertBuffered(this DeliveredChange? delivered, BufferReason reason, string? what = null)
    {
        var change = RequireDelivered(delivered, what);
        if (change.Buffered != reason)
        {
            Assert.Fail(
                $"Expected {what ?? change.Type.ToString()} to be buffered for {reason} ({Explain(reason)}), but it was " +
                (change.Buffered is { } other ? $"buffered for {other}." : $"recorded as {change.Disposition?.ToString() ?? "nothing"}."));
        }

        return change;
    }

    /// <summary>
    /// <c>MovedClock true/false</c>: whether the change advanced the receiver's clock. It does exactly
    /// when it passed the skew check (T-3, D-7).
    /// </summary>
    public static DeliveredChange AssertMovedClock(this DeliveredChange? delivered, bool moved, string? what = null)
    {
        var change = RequireDelivered(delivered, what);
        if (change.MovedClock != moved)
        {
            Assert.Fail(
                $"Expected {what ?? change.Type.ToString()} {(moved ? "to advance" : "not to advance")} the receiver's clock: " +
                "a site's clock moves with every received change that passed the skew check, and not with one turned " +
                "away at admission, a no-op of X-2, a stub or one buffered for skew (T-3).");
        }

        return change;
    }

    /// <summary><c>R(B).Buffer has ch</c> for a reason: the instance's buffer holds the change for that reason.</summary>
    public static BufferEntry AssertBufferHolds(this ReplicationState replication, ChangeRef change, BufferReason reason)
    {
        ArgumentNullException.ThrowIfNull(replication);
        var entry = replication.BufferEntryOf(change);
        if (entry is null || entry.Reason != reason)
        {
            Assert.Fail(
                $"Expected the buffer of {replication.Instance} to hold {change.Coordinates} for {reason} ({Explain(reason)}), " +
                (entry is null ? "but it does not hold it." : $"but it holds it for {entry.Reason}."));
        }

        return entry!;
    }

    /// <summary>The instance's buffer is empty.</summary>
    public static void AssertBufferEmpty(this ReplicationState replication)
    {
        ArgumentNullException.ThrowIfNull(replication);
        if (replication.Buffer.Count != 0)
        {
            Assert.Fail(
                $"Expected the buffer of {replication.Instance} to be empty, but it holds " +
                string.Join(", ", replication.Buffer.Select(e => $"{e.Type} at {e.Change.Coordinates} for {e.Reason}")) + ".");
        }
    }

    /// <summary>The exchange ended with this result.</summary>
    public static DeliveryReport AssertExchange(this DeliveryReport report, ExchangeResult expected)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Result != expected)
        {
            Assert.Fail($"Expected the pull of {report.Puller} from {report.Responder} to end {expected} ({Explain(expected)}), but it ended {report.Result}.");
        }

        return report;
    }

    /// <summary>
    /// The responder fenced itself in this exchange (I-8): it found its incarnation in the retired map
    /// the request carried, set its fence to what it had written and reported it in the answer.
    /// </summary>
    public static DeliveryReport AssertResponderFenced(this DeliveryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!report.ResponderFenced)
        {
            Assert.Fail(
                $"Expected {report.Responder} to learn in this exchange that its incarnation is retired and fence itself, " +
                "reporting its fence in the answer (I-8), but the report does not say so.");
        }

        return report;
    }

    /// <summary>The puller found its own incarnation retired in the answer and fenced itself (I-8).</summary>
    public static DeliveryReport AssertPullerFenced(this DeliveryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!report.PullerFenced)
        {
            Assert.Fail($"Expected {report.Puller} to learn in this exchange that its incarnation is retired and fence itself (I-8), but the report does not say so.");
        }

        return report;
    }

    /// <summary><c>Rep(A) kind active</c>: at least one active alert of that kind. Returns them.</summary>
    public static IReadOnlyList<Alert> AssertAlertActive(this SiteReport report, AlertKind kind)
    {
        ArgumentNullException.ThrowIfNull(report);
        var active = report.ActiveAlerts(kind);
        if (active.Count == 0)
        {
            Assert.Fail(
                $"Expected an active {kind} alert, but the active alerts are " +
                (report.Alerts.Any(a => a.IsActive) ? string.Join(", ", report.Alerts.Where(a => a.IsActive).Select(a => a.Kind)) : "none") + ".");
        }

        return active;
    }

    /// <summary><c>Rep(A) no kind</c>: no active alert of that kind.</summary>
    public static void AssertNoActiveAlert(this SiteReport report, AlertKind kind)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.ActiveAlerts(kind).Count != 0)
        {
            Assert.Fail($"Expected no active {kind} alert, but there is one.");
        }
    }

    private static DeliveredChange RequireDelivered(DeliveredChange? delivered, string? what)
    {
        if (delivered is null)
        {
            Assert.Fail($"Expected {what ?? "the change"} to be delivered in this exchange or to leave the buffer during it, but the report does not mention it.");
        }

        return delivered!;
    }

    private static string Describe(Refusal refusal) =>
        refusal.Kind switch
        {
            RefusalKind.ReadOnly => $"ReadOnly because {refusal.ReadOnlyReason?.ToString() ?? "(no reason given)"}",
            RefusalKind.Purged => $"Purged (X-2), naming {refusal.Entity?.ToString() ?? "no entity"}",
            RefusalKind.Unacknowledged =>
                $"Unacknowledged ({Rule(refusal.Kind)}): {refusal.PurgedEntities ?? 0} purged since the peer was deregistered, {refusal.PrunedChanges ?? 0} pruned that it never acknowledged",
            _ => $"{refusal.Kind} ({Rule(refusal.Kind)})",
        };

    private static string Rule(RefusalKind kind) => kind switch
    {
        RefusalKind.ReadOnly => "T-5, I-8, I-10, K-4 or maintenance",
        RefusalKind.NotAdopted => "I-9: nothing is written before a restored site adopts",
        RefusalKind.Purged => "X-2: an entity of its purge scope or purge references is purged",
        RefusalKind.Forbidden => "the permissions checked at the origin",
        RefusalKind.Invalid => "validation, or a write into a project the site sees as deleted (P-6)",
        RefusalKind.Unacknowledged => "K-4: what registering the peer again asks about is not acknowledged",
        _ => "?",
    };

    private static string Explain(ChangeDisposition disposition) => disposition.Kind switch
    {
        DispositionKind.Applied => "applied by its own rule; for a purge, its entity was not yet purged",
        DispositionKind.Merged => "a purge of an entity already in the purge set (X-1)",
        DispositionKind.Replayed => "skipped as already held (D-7)",
        DispositionKind.NoOpPurged => "a recorded no-op: an entity of its purge scope is purged (X-2)",
        DispositionKind.NoOpStub => "a stub, a no-op wherever it is received (X-2)",
        DispositionKind.Discarded => $"discarded by step {disposition.DiscardStep} of D-4",
        DispositionKind.Superseded => "every field it wrote lost to a higher HLC (R-1), or its creation lost (D-7)",
        DispositionKind.Rejected => $"rejected and reported: {disposition.Rejection}",
        _ => "?",
    };

    private static string Explain(BufferReason reason) => reason switch
    {
        BufferReason.MissingDependencies => "an entity it requires is absent (D-1)",
        BufferReason.UnknownOperation => "an unknown type or removal version (D-9)",
        BufferReason.ClockSkew => "beyond the skew bound of the reference time (T-4)",
        BufferReason.AwaitingGeneration => "an embedding set at step 9 of D-4",
        _ => "?",
    };

    private static string Explain(ExchangeResult result) => result switch
    {
        ExchangeResult.Completed => "the exchange completed",
        ExchangeResult.Unreachable => "no exchange was possible",
        ExchangeResult.RefusedDeregistered => "the responder deregistered the puller's site (K-4)",
        ExchangeResult.RefusedRuleVersion => "a rule version below the minimum compatible one (P-9)",
        ExchangeResult.NotRegistered => "the responder has not registered the puller's site",
        ExchangeResult.PullerStopped => "the puller stopped mid-batch",
        ExchangeResult.GoneBack => "the puller found it has gone back and stopped (I-10)",
        ExchangeResult.OlderInstanceAlone => "only an older instance of the peer answered an enabling (I-6)",
        _ => "?",
    };
}
