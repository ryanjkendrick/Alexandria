namespace Alexandria.Fuzzing;

/// <summary>
/// The floors of the coverage counters over the fixed seeds (deliverable 5). A floor is set at about
/// two thirds of what the fixed seeds reached when they were chosen (round six), at least one, so that a
/// generator that stops reaching something fails here. The counters the fixed seeds do not reach are
/// listed in docs/implementation/fuzzer.md with why; each gets a floor here when a fixed seed reaches it.
/// </summary>
public static class Floors
{
    public static IReadOnlyDictionary<string, int> All { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        // D-7: what became of a received change.
        ["D-7 Applied"] = 700,
        ["D-7 Applied (from the buffer)"] = 12,
        ["D-7 Merged"] = 6,
        ["D-7 Replayed"] = 1,
        ["D-7 Superseded"] = 14,
        ["D-7 NoOpStub"] = 5,
        ["D-7 Rejected(Fault)"] = 2,
        ["D-7 Rejected(CoordinatesReused)"] = 2,
        ["D-7 Rejected(AboveFence)"] = 1,
        ["D-7 Rejected(SecondWrite)"] = 1,
        ["D-7 Discarded(step 3)"] = 1,
        ["D-7 buffered ClockSkew"] = 50,
        ["D-7 buffered MissingDependencies"] = 6,
        ["T-3 moved the clock"] = 700,

        // D-4: the step at which an embedding set ends.
        ["D-4 step 6 applied"] = 6,
        ["D-4 step 3 discarded"] = 1,
        ["D-4 Superseded"] = 1,

        // Buffering entered and left, by reason.
        ["Buffer entered ClockSkew"] = 50,
        ["Buffer left ClockSkew"] = 35,
        ["Buffer entered MissingDependencies"] = 2,

        // X-2.
        ["X-2 stub received"] = 5,
        ["X-2 local write refused as purged"] = 7,
        ["X-2 purge Applied"] = 30,
        ["X-2 purge Merged"] = 6,

        // Refusals.
        ["Refusal Invalid"] = 20,
        ["Refusal Purged"] = 7,
        ["Refusal NotAdopted"] = 1,
        ["Refusal ReadOnly/Stopped"] = 12,
        ["Refusal ReadOnly/ClockJumped"] = 14,
        ["Refusal ReadOnly/IncarnationRetired"] = 11,
        ["Refusal ReadOnly/Maintenance"] = 20,

        // Alerts, read after every step at every instance.
        ["Alert ChangeRejected"] = 300,
        ["Alert ClockJumped"] = 100,
        ["Alert ClockSkewDeferred"] = 250,
        ["Alert HlcAheadOfWallClock"] = 80,
        ["Alert LostHistory"] = 30,
        ["Alert PeerBelowMinimumRuleVersion"] = 15,
        ["Alert PrunedHistory"] = 35,
        ["Alert SelfFenced"] = 300,
        ["Alert SkewAccepted"] = 70,
        ["Alert WallClockParted"] = 140,

        // Modes, restore steps and exchange results.
        ["Mode Maintenance"] = 190,
        ["Mode OpenDegraded"] = 40,
        ["Mode OpenIsolated"] = 50,
        ["Restore Adopted"] = 12,
        ["Restore Open"] = 29,
        ["Restore OpenDegraded"] = 1,
        ["Restore OpenIsolated"] = 6,
        ["Restore PrunedHistory"] = 4,
        ["Restore Replaying"] = 12,
        ["Exchange Completed"] = 950,
        ["Exchange Unreachable"] = 28,
        ["Exchange RefusedRuleVersion"] = 5,
        ["I-8 puller fenced in the exchange"] = 3,
        ["I-8 responder fenced in the exchange"] = 7,

        // The shapes of restores (round six): every mode, with and without replacing the instance, backups of
        // several ages, and the jobs run after a restore or a seed.
        ["Restore mode rejoining, through, replacing"] = 2,
        ["Restore mode rejoining, through, beside"] = 4,
        ["Restore mode rejoining, stopped before the replay, replacing"] = 7,
        ["Restore mode rejoining, stopped before the replay, beside"] = 4,
        ["Restore mode isolated, through, replacing"] = 2,
        ["Restore mode isolated, through, beside"] = 2,
        ["Restore mode isolated, stopped before the replay, replacing"] = 1,
        ["Restore mode isolated, stopped before the replay, beside"] = 1,
        ["Restore of a backup aged under a day"] = 18,
        ["Restore of a backup aged a day to 90 days"] = 2,
        ["Restore of a backup aged over 90 days"] = 2,
        ["Step CompleteRestore"] = 23,
        ["Step EnableReplication"] = 2,
        ["Step ExportSeed"] = 4,
        ["Step SeedSite"] = 1,
        ["Job Retention after a restore or a seed"] = 11,
        ["Job ChangeLogPruning after a restore or a seed"] = 10,

        // Reached since round seven by the seeds added for them (75, 7, 73, 48, 137).
        ["Alert ClockUncorroborated"] = 25,
        ["Refusal ReadOnly/ClockUncorroborated"] = 4,
        ["Exchange PullerStopped"] = 1,
        ["D-7 NoOpPurged"] = 1,
        ["D-7 buffered UnknownOperation"] = 1,
        ["Buffer entered UnknownOperation"] = 1,
        ["Buffer left UnknownOperation"] = 1,
        ["Alert BufferedUnknown"] = 25,
        ["D-4 deferred before judgement (ClockSkew)"] = 2,

        // Jobs.
        ["X-3 retention purged"] = 1,
        ["K-1 pruned"] = 16,
        ["Job ChunkCollection"] = 1,
        ["Job EmbeddingReconciler"] = 1,
    };
}
