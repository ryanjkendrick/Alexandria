namespace Alexandria.Fuzzing;

/// <summary>
/// The floors of the coverage counters over the fixed seeds (deliverable 5). A floor is set at about
/// two thirds of what the fixed seeds reached when they were chosen, so that a generator that stops
/// reaching something fails here. The counters the fixed seeds do not reach are listed in
/// docs/implementation/fuzzer.md with why; each gets a floor here when a fixed seed reaches it.
/// </summary>
public static class Floors
{
    public static IReadOnlyDictionary<string, int> All { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        // D-7: what became of a received change.
        ["D-7 Applied"] = 500,
        ["D-7 Applied (from the buffer)"] = 1,
        ["D-7 Merged"] = 10,
        ["D-7 Replayed"] = 2,
        ["D-7 Superseded"] = 1,
        ["D-7 NoOpStub"] = 8,
        ["D-7 Rejected(Fault)"] = 2,
        ["D-7 Rejected(CoordinatesReused)"] = 3,
        ["D-7 buffered ClockSkew"] = 12,
        ["T-3 moved the clock"] = 500,

        // D-4: the step at which an embedding set ends.
        ["D-4 step 6 applied"] = 1,

        // Buffering entered and left, by reason.
        ["Buffer entered ClockSkew"] = 1,
        ["Buffer left ClockSkew"] = 1,

        // X-2.
        ["X-2 stub received"] = 8,
        ["X-2 local write refused as purged"] = 6,
        ["X-2 purge Applied"] = 10,
        ["X-2 purge Merged"] = 10,

        // Refusals.
        ["Refusal Invalid"] = 20,
        ["Refusal Purged"] = 6,
        ["Refusal ReadOnly/Stopped"] = 10,
        ["Refusal ReadOnly/ClockJumped"] = 8,
        ["Refusal ReadOnly/ClockUncorroborated"] = 1,

        // Alerts, read after every step at every instance.
        ["Alert ChangeRejected"] = 100,
        ["Alert ClockJumped"] = 40,
        ["Alert ClockSkewDeferred"] = 2,
        ["Alert ClockUncorroborated"] = 3,
        ["Alert HlcAheadOfWallClock"] = 10,
        ["Alert SkewAccepted"] = 3,
        ["Alert WallClockParted"] = 60,

        // Restore steps and exchange results.
        ["Restore Open"] = 4,
        ["Exchange Completed"] = 500,
        ["Exchange Unreachable"] = 10,
        ["Exchange PullerStopped"] = 1,

        // Jobs.
        ["X-3 retention purged"] = 1,
        ["K-1 pruned"] = 20,
        ["Job ChunkCollection"] = 2,
        ["Job EmbeddingReconciler"] = 2,
    };
}
