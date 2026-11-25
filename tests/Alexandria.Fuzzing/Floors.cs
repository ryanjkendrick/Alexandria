namespace Alexandria.Fuzzing;

/// <summary>
/// The floors of the coverage counters over the fixed seeds (deliverable 5), and the counters the
/// fixed seeds do not reach, each with why. A floor is set a little under what the fixed seeds
/// reached when they were chosen, so that a generator that stops reaching something fails here.
/// </summary>
public static class Floors
{
    public static IReadOnlyDictionary<string, int> All { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        // D-7: what became of a received change.
        ["D-7 Applied"] = 50,
        ["D-7 Replayed"] = 1,
        ["D-7 Superseded"] = 1,
        ["D-7 NoOpPurged"] = 1,
        ["D-7 NoOpStub"] = 1,
        ["D-7 Merged"] = 1,
        ["D-7 Rejected(Fault)"] = 1,
        ["D-7 Rejected(SecondWrite)"] = 1,
        ["D-7 buffered MissingDependencies"] = 1,
        ["D-7 buffered UnknownOperation"] = 1,
        ["D-7 buffered ClockSkew"] = 1,

        // D-4: the step at which an embedding set ends.
        ["D-4 step 6 applied"] = 1,
        ["D-4 step 3 discarded"] = 1,
        ["D-4 step 4 discarded"] = 1,

        // Buffering entered and left, by reason.
        ["Buffer entered MissingDependencies"] = 1,
        ["Buffer left MissingDependencies"] = 1,
        ["Buffer entered UnknownOperation"] = 1,
        ["Buffer left UnknownOperation"] = 1,
        ["Buffer entered ClockSkew"] = 1,
        ["Buffer left ClockSkew"] = 1,

        // X-2.
        ["X-2 whole change with a purged scope"] = 1,
        ["X-2 stub received"] = 1,
        ["X-2 local write refused as purged"] = 1,
        ["X-2 purge Applied"] = 5,

        // Refusals.
        ["Refusal Invalid"] = 1,
        ["Refusal Purged"] = 1,
        ["Refusal ReadOnly/Stopped"] = 1,

        // Alerts.
        ["Alert BufferedUnknown"] = 1,
        ["Alert ChangeRejected"] = 1,
        ["Alert ClockSkewDeferred"] = 1,
        ["Alert PeerBelowMinimumRuleVersion"] = 1,
        ["Alert SkewAccepted"] = 1,

        // Restore steps and exchange results.
        ["Restore Open"] = 1,
        ["Exchange Completed"] = 100,
        ["Exchange Unreachable"] = 1,
        ["Exchange RefusedRuleVersion"] = 1,

        // Jobs.
        ["X-3 retention purged"] = 1,
        ["K-1 pruned"] = 1,
    };
}
