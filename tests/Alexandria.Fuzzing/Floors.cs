namespace Alexandria.Fuzzing;

/// <summary>
/// The floors of the coverage counters over the core fixed seeds (deliverable 5; the gate's list: every
/// step of D-4, every case of D-7, every reason for buffering, every branch of X-2, the alerts, and the
/// restore shapes). A floor is about two thirds of what the core seeds reached on compared steps when they were
/// chosen (round fourteen), at least one, so that a generator that stops reaching something fails here. A
/// counter that no clean history compared to its end reaches keeps a floor of one and fails, so that the gap
/// shows; docs/implementation/fuzzer.md names the difference in its way. The fixed histories built by hand or
/// kept from a reduction (<see cref="FixedSeedRuns.Histories"/>) count with the core seeds: since round fifteen
/// three counters no core seed reaches are reached by them.
/// </summary>
public static class Floors
{
    public static IReadOnlyDictionary<string, int> All { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["E11 current incarnation compared"] = 1,  // round eighteen: held by the fixed history m46-pruned
        // Decision 144: what a second write shows of X-7 is counted apart from what it cannot show, one forged from a redacted message having no text.
        [Oracle.SecondWriteOfAWholeMessage] = 4,
        [Oracle.SecondWriteRedacted] = 3,
        [Oracle.SecondWriteBlanked] = 1,
        [Oracle.SecondWriteOfAMessageWithoutItsText] = 1,
        [Oracle.SecondWriteOfOtherHistory] = 4,
        // Decision 145: what no core seed draws; held by the histories named d145.
        [Oracle.RedactedSecondCreationOfAWholeMessage] = 2,
        [Oracle.BlankBeforeThePurge] = 1,
        [Oracle.OlderPeerAfterACompletion] = 1,
        [Oracle.OlderPeerAfterAnEnabling] = 1,
        ["Field comment blank"] = 1,  // P1A-1: every "Field" counter is held by the fixed histories p10-one-name-at-two-sites and fields-of-files-and-texts
        ["Field comment given"] = 1,
        ["Field file of no bytes"] = 1,
        ["Field media type given"] = 1,
        ["Field sign-in name cleared"] = 1,
        ["Field sign-in name given"] = 1,
        ["Field sign-in name refused"] = 1,
        ["Field summary blank"] = 1,
        ["Field summary given"] = 1,
        ["Alert BufferedUnknown"] = 4,
        ["Alert ChangeRejected"] = 6,
        ["Alert ClockJumped"] = 2,
        ["Alert ClockSkewDeferred"] = 4,
        ["Alert ClockUncorroborated"] = 1,
        ["Alert DeregisteredByPeer"] = 1,
        ["Alert GenerationOutputDiffers"] = 5,
        ["Alert HlcAheadOfWallClock"] = 13,
        ["Alert LogicalCounterExhausted"] = 1,
        ["Alert LostHistory"] = 1,
        ["Alert NoChunksWithRecordedHash"] = 5,
        ["Alert PeerBelowMinimumRuleVersion"] = 1,
        ["Alert PeerNotRegistered"] = 2,
        ["Alert PrunedHistory"] = 1,
        ["Alert PrunedHistory ended"] = 1,  // round twenty: held by the fixed history m87 (M87, an alert ended by an answer not credited)
        ["Alert RedactionWithoutExpunge"] = 1,
        ["Alert RowKeptForEmbeddingSet"] = 2,
        ["Alert SelfFenced"] = 6,
        ["Alert SkewAccepted"] = 5,
        ["Alert StubWithoutPurge"] = 2,
        ["Alert WaitingForUnknownPurge"] = 1,
        ["Alert WallClockParted"] = 5,
        ["Buffer entered AwaitingGeneration"] = 8,
        ["Buffer entered ClockSkew"] = 23,
        ["Buffer entered MissingDependencies"] = 2,
        ["Buffer entered UnknownOperation"] = 4,
        ["Buffer left AwaitingGeneration"] = 8,
        ["Buffer left ClockSkew"] = 15,
        ["Buffer left MissingDependencies"] = 1,
        ["Buffer left UnknownOperation"] = 4,
        ["D-4 Rejected(CoordinatesReused)"] = 1,
        ["D-4 Superseded"] = 1,  // no core seed reaches it; the fixed history e31 does (round fifteen)
        ["D-4 deferred before judgement (ClockSkew)"] = 1,
        ["D-4 deferred before judgement (UnknownOperation)"] = 1,
        ["D-4 step 2 buffered"] = 1,
        ["D-4 step 3 discarded"] = 8,
        ["D-4 step 4 discarded"] = 2,
        ["D-4 step 5 discarded"] = 1,
        ["D-4 step 6 applied"] = 11,
        ["D-4 step 7 discarded"] = 1,
        ["D-4 step 8 discarded"] = 1,
        ["D-4 step 9 buffered"] = 3,
        ["D-4 stub"] = 1,
        ["D-7 Applied"] = 740,
        ["D-7 Applied (from the buffer)"] = 18,
        ["D-7 Discarded(step 3)"] = 6,
        ["D-7 Discarded(step 3) (from the buffer)"] = 1,
        ["D-7 Discarded(step 4)"] = 1,
        ["D-7 Discarded(step 4) (from the buffer)"] = 1,
        ["D-7 Discarded(step 5)"] = 1,
        ["D-7 Discarded(step 7)"] = 1,
        ["D-7 Discarded(step 8)"] = 1,
        ["D-7 Merged"] = 10,
        ["D-7 Merged (from the buffer)"] = 1,  // no core seed reaches it; the fixed history n61 does (round fifteen)
        ["D-7 NoOpPurged"] = 1,
        ["D-7 NoOpPurged (from the buffer)"] = 1,
        ["D-7 NoOpStub"] = 27,
        ["D-7 Rejected(AboveFence)"] = 1,
        ["D-7 Rejected(CoordinatesReused)"] = 2,
        ["D-7 Rejected(Fault)"] = 1,
        ["D-7 Rejected(Fault) (from the buffer)"] = 1,
        ["D-7 Rejected(SecondWrite)"] = 6,
        ["D-7 Replayed"] = 2,
        ["D-7 Superseded"] = 8,
        ["D-7 Superseded (from the buffer)"] = 1,
        ["D-7 buffered AwaitingGeneration"] = 8,
        ["D-7 buffered ClockSkew"] = 20,
        ["D-7 buffered MissingDependencies"] = 9,
        ["D-7 buffered UnknownOperation"] = 4,
        ["Exchange Completed"] = 941,
        ["Exchange NotRegistered"] = 7,
        ["Exchange PullerStopped"] = 1,
        ["Exchange RefusedDeregistered"] = 6,
        ["Exchange RefusedRuleVersion"] = 2,
        ["Exchange Unreachable"] = 20,
        ["G-5 vectors removed"] = 2,
        ["G-6 chunks collected"] = 6,
        [Oracle.OtherGenerationWhileDueKey] = 2,
        ["G-7 queued for local embedding"] = 2,
        ["G-8 chunk set obtained"] = 1,
        ["I-8 puller fenced in the exchange"] = 1,
        ["I-8 responder fenced in the exchange"] = 5,
        ["Job ChangeLogPruning"] = 43,
        ["Job ChangeLogPruning after a restore or a seed"] = 27,
        ["Job ChunkCollection"] = 10,
        ["Job EmbeddingReconciler"] = 4,
        ["Job Retention"] = 34,
        ["Job Retention after a restore or a seed"] = 24,
        ["K-1 pruned"] = 31,
        [Oracle.PrunedBesideAPeerKey] = 1,
        // P1A-0, part D: the ledger's names over the core seeds and the fixed histories (4,026; 142; 14; 8 when they were set).
        [Ledger.Received] = 2700,
        [Ledger.StubOrPurged] = 95,
        [Ledger.AboveAFence] = 9,
        [Ledger.LostWithItsInstance] = 5,
        [Ledger.AfterGoingBack] = 16,

        // P1A-0, after seeds 100,372 and 100,477: the two names added to the ledger, each held by a fixed history of its own.
        [Ledger.HeldWhereNoneCanServe] = 1,
        [Ledger.StubWhosePurgeIsLost] = 1,
        // Seed 102,521: a message redacted where its purge is lost, held by s102521-redacted-where-the-purge-is-lost.
        [Ledger.RedactedWhosePurgeIsLost] = 1,
        // P1A-0, after decisions 98 and 99: the StreamParted alert (C-140), the ledger's name for what an older instance alone
        // holds where that alert reports it, and a restore waiting for the peer's current incarnation with its mark reached
        // (I-10); held by the fixed histories c136, c140 and c138. A restore restored again beside an older instance of a peer
        // gone back has no floor: only seed 100,356 reaches it, outside the fixed set.
        ["Alert StreamParted"] = 1,
        [Ledger.PartedAndReported] = 1,
        // Decision 104 (2), C-144: what an older instance that does not know the incarnation alone holds above the fence, reported by
        // StreamParted at the first sequence above it; held by s102547-parted-above-the-fence-at-an-older-instance.
        [Ledger.AboveTheFenceAtAnOlderInstanceReported] = 1,
        // Seeds 103,300 and 103,347: a site seeded where its current instance, not its newest-numbered, met pruned history; held by
        // s103347-pruned-history-at-the-current-not-the-newest.
        [Oracle.PrunedAtTheCurrentNotTheNewestKey] = 1,
        // Seed 103,091: a site with no current instance restored again; held by s103091-restored-again-without-a-current-instance.
        [Oracle.RestoredAgainWithoutCurrentKey] = 1,
        // Seeds 104,295, 104,311 and 104,509: the three steps of the convergence point after the survey of 104,001 to 104,600, each
        // held by the fixed history that carries its seed's number.
        // The first is held by i6-only-ever-seeded-and-no-current-instance since decision 146.
        [Oracle.SeededAgainWithoutCurrentKey] = 1,
        [Oracle.GoneBackBehindARetiredReplacedKey] = 1,
        // Seeds 105,382 and 105,038: held by s105382-gone-back-to-before-the-current-incarnation and
        // s105038-the-newest-fenced-beside-a-restore-left-to-f8.
        [Oracle.GoneBackBeforeTheCurrentReplacedKey] = 1,
        [Ledger.RetiredWhereNoPeerAnswers] = 1,
        [Oracle.RebootedAtTheTrueTimeKey] = 1,
        // The survey of 110,001 to 110,600: seed 110,343 (I-10), an instance gone back by the stream of another one that was put back; seed 110,315, a
        // parting below the log start, reported by PrunedHistory; seed 110,227 (I-6, K-4), a repeated restore retired in its turn and the
        // site then seeded. Each held by the fixed history that carries its seed's number.
        [Oracle.GoneBackByAnotherInstanceKey] = 1,
        [Ledger.PartedBelowTheLogStartReported] = 1,
        // Seed 109,412 (a reading of I-10 and K-1): held by i10-parted-below-the-log-start-a-seed-brought.
        [Ledger.PartedBelowASeededLogStartReported] = 1,
        [Oracle.SeededAfterARestoreRetiredAgainKey] = 1,
        // Seed 106,817 (T-5): held by s106817-a-jumped-clock-behind-maintenance.
        [Oracle.RebootedOnceOpenKey] = 1,
        // Seed 107,463 (I-10): held by s107463-a-seed-beside-its-exporter-gone-back.
        [Oracle.GoneBackRestoredForASeedKey] = 1,
        // Seed 108,057 (I-10): held by s108057-a-replay-waiting-for-a-current-incarnation-stopped-behind-one-gone-back.
        [Oracle.RestoredAgainBesideAnOlderGoneBackKey] = 1,
        // Seeds 100,246 and 101,245 (ruling F-8): a site with no current instance not restored again beside a restore F-8 leaves
        // replaying; held by s100246-no-current-instance-left-to-f8 and s101245-no-current-instance-left-to-f8-skew.
        [Oracle.LeftToRetiredPeerHolderGoneKey] = 1,
        // Seed 103,109 (K-1): a restore held by a dependency held only past a gap, and a stub whose purge is held only past a gap;
        // held by s103109-restore-held-by-a-dependency-past-a-gap and s103109-stub-whose-purge-is-past-a-gap.
        [Oracle.DependencyHeldOnlyPastAGapKey] = 1,
        // Decision 106 (I-7): a seed open short of a mark over changes that wait for a missing dependency at its exporter too; held by
        // s101109-seed-opens-over-lost-history, s103109-seed-opens-over-a-dependency-past-a-gap and two of the d106 histories.
        [Oracle.SeedOpenOverWaitingKey] = 4,
        [Ledger.StubWhosePurgeIsHeldOnlyPastAGap] = 1,
        [Oracle.WaitingForThePeersCurrentKey] = 1,
        // Decision 146 (1) and (2): an older instance that answers an enabling alone, gives a mark that is pending again once it is known, and stops no restore by what it has pruned; decision 147 (3):
        // a pull whose instance stops, or is refused, after its handshake. Held by the d146 and d147 histories.
        [Oracle.EnabledByAnOlderInstanceAlone] = 1,
        [Oracle.MarkPendingAgain] = 4,
        [Oracle.NotStoppedByAnOlderInstance] = 1,
        [Oracle.CompletedAtTheStopWithoutChanges] = 1,
        [Oracle.CompletedAtTheStopWithoutChunks] = 1,
        [Oracle.OutOfReachOnceGoneBack] = 2,
        // Decision 148 (6): the acknowledgement given with an isolated load, and an enabling after it. The second is held by a d148 history alone.
        [Oracle.EnabledAfterAnAcknowledgedIsolatedLoad] = 10,
        [Oracle.ReplaysOnTheAcknowledgementOfAnIsolatedLoad] = 1,
        [Oracle.RefusedAfterTheHandshake] = 1,
        // Decision 149 (1) and (3): a pull refused at its handshake beside the exchange that finds its instance gone back, and a seed adopted though its exporter has pruned what it needs. Held by the d149 histories.
        [Oracle.RefusedAsItsInstanceGoesBack] = 2,
        [Oracle.AdoptedThoughItsExporterHasPruned] = 2,
        // Decision 100: a change written before going back held by an older instance alone, reported by GoneBack (held by
        // s100403-written-before-going-back-seeded), and a convergence replay that pulls the peer's newest instance before an
        // older one (held by m77).
        [Ledger.BeforeGoingBackReported] = 1,
        // Seed 104,136 (the ruling on it): the same held by an older instance of the writer's own site; held by
        // s104136-written-before-going-back-held-at-the-writers-site.
        [Ledger.BeforeGoingBackAtTheWritersSiteReported] = 1,
        [Oracle.CurrentPulledBeforeAnOlderKey] = 1,
        // Seed 106,221: held by i10-a-seed-of-an-older-instance-behind-a-newest-open-isolated since decision 146.
        [Oracle.CurrentBehindANewerPulledKey] = 1,
        // Seeds 100,382, 101,200 and 101,468 (I-10, decision 98): a change held only by an older instance the newest may not ask,
        // reported by its writer's GoneBack (held by s100382-written-after-going-back-held-by-an-older-instance).
        [Ledger.NotAskedReportedByGoneBack] = 1,
        // Seed 101,100 (decision 101): held by its writer, retired before it registered its peer, reported by SelfFenced (held by
        // s101100-retired-before-registering-its-peer).
        [Ledger.RetiredBeforeRegistering] = 1,
        // Seed 101,259: a stub whose purge waits in its own buffer (held by s101259-stub-whose-purge-waits-in-the-buffer).
        [Ledger.StubWhosePurgeIsBuffered] = 1,
        // Decision 102 (1), C-142 (seed 101,559): pruned by an older instance of its own stream, held by nobody else, reported by
        // PrunedHistory (held by c142-retired-instance-pruned-its-own-stream).
        [Ledger.OlderInstancePrunedReported] = 1,
        // Decision 102 (3), D-10 (seeds 101,109 and 101,467): a restore left replaying whose mark needs only changes buffered for
        // dependencies no running instance holds (held by s101109-restore-held-by-lost-history).
        [Oracle.ReplayHeldForLostDependencyKey] = 1,
        // Decision 98 (seeds 100,086, 101,234): a replay from the peer's current instance over a newer-numbered older one (held by
        // s101234-replay-from-the-current-instance-not-the-newest-numbered); I-6 (seed 101,429): an isolated restore beside a peer
        // gone back restored again (held by s101429-isolated-restore-beside-a-peer-gone-back).
        [Oracle.CurrentChosenOverAnOlderKey] = 1,
        [Oracle.RestoredAgainIsolatedKey] = 1,
        // Decision 49 (seed 100,477): a site at pruned history not seeded from an instance that has adopted nothing (held by
        // s100477-no-seed-from-an-instance-at-pruned-history); seed 100,290: an isolated restore beside a peer gone back left as it
        // was, an older instance of the peer having answered it (held by s100290-isolated-beside-an-older-peer-instance).
        [Oracle.PrunedLeftBesideUnadoptedKey] = 1,
        [Oracle.IsolatedLeftBesideAnOlderPeerKey] = 1,
        // P1A-0, part D, second half: going back (I-10) and registering again (K-4), over the fixed set with seeds 100013 and
        // 100028 and the nine histories (measured: 24 written after going back; 9, 3, 49, 44, 11, 3, 3, 1, 10, 5, 7 and 1 below).
        ["Alert GoneBack"] = 6,
        ["Exchange GoneBack"] = 2,
        ["Mode GoneBack"] = 32,
        ["Read-only GoneBack"] = 29,
        ["Refusal ReadOnly/GoneBack"] = 7,
        ["Refusal Unacknowledged"] = 3,
        ["Restore GoneBack refused NotAdopted"] = 2,
        ["Restore GoneBack refused ReadOnly/GoneBack"] = 1,
        ["Step PutBack"] = 7,
        ["Step RegisterPeer"] = 4,
        [Oracle.GoneBackReplacedKey] = 5,
        [Oracle.GoneBackAtRestKey] = 1,
        // Decision 122, part A: held by the histories named c152 to c165, and by seed 110,001's kind among the long seeds.
        [Oracle.PastPrunedKey] = 1,
        [Oracle.AnotherNumberRefusedKey] = 1,
        [Oracle.GoneBackAtALogStartKey] = 1,
        ["Mode Maintenance"] = 196,
        ["Mode OpenDegraded"] = 14,
        ["Mode OpenIsolated"] = 54,
        ["Refusal Invalid"] = 23,
        ["Refusal NotAdopted"] = 2,
        ["Refusal Purged"] = 7,
        ["Refusal ReadOnly/ClockJumped"] = 7,
        ["Refusal ReadOnly/ClockUncorroborated"] = 1,
        ["Refusal ReadOnly/DeregisteredByPeer"] = 1,
        ["Refusal ReadOnly/IncarnationRetired"] = 2,
        ["Refusal ReadOnly/LogicalCounterExhausted"] = 4,
        ["Refusal ReadOnly/Maintenance"] = 18,
        ["Refusal ReadOnly/Stopped"] = 15,
        ["Restore Adopted"] = 14,
        ["Restore Adopted refused Invalid"] = 1,
        ["Restore Open"] = 27,
        ["Restore Open refused Invalid"] = 2,
        ["Restore OpenDegraded"] = 2,
        ["Restore OpenIsolated"] = 4,
        ["Restore PrunedHistory"] = 1,
        ["Restore Replaying"] = 12,
        ["Restore Replaying refused ReadOnly/IncarnationRetired"] = 2,
        ["Restore adopted at a start of the service"] = 1,  // round twenty: held by the fixed history m85 (M85)
        ["Restore mode isolated, stopped before the replay, beside"] = 1,
        ["Restore mode isolated, stopped before the replay, replacing"] = 1,
        ["Restore mode isolated, through, beside"] = 1,
        ["Restore mode isolated, through, replacing"] = 1,
        ["Restore mode rejoining, stopped before the replay, beside"] = 1,
        ["Restore mode rejoining, stopped before the replay, replacing"] = 12,
        ["Restore mode rejoining, through, beside"] = 3,
        ["Restore mode rejoining, through, replacing"] = 4,
        ["Restore of a backup aged a day to 90 days"] = 2,
        ["Restore of a backup aged over 90 days"] = 2,
        ["Restore of a backup aged under a day"] = 18,
        ["T-3 moved the clock"] = 783,
        ["X-2 buffered change became a stub"] = 1,
        ["X-2 local write refused as purged"] = 7,
        ["X-2 purge Applied"] = 40,
        ["X-2 purge Merged"] = 10,
        ["X-2 stub received"] = 27,
        ["X-2 whole change with a purged scope"] = 1,
        ["X-3 retention purged"] = 4,
        // Decision 122, part B, step 2b (15 with the model on both sides when it was set).
        [Oracle.PurgedBesideAPeerKey] = 10,
        ["X-7 expunge stopped part-way kept its purges"] = 1,  // no core seed reaches it; the fixed history x7 does (round fifteen)
    };

    /// <summary>
    /// Ruling V6 of the second review: the ceilings of the counters of what the oracle leaves out ("Excluded"), over
    /// the fixed seeds and histories, each what they gave when it was set. A floor holds a counter up; a ceiling holds
    /// an exclusion down, so that a change that made the oracle leave out more fails the floors test. An exclusion not
    /// named here has a ceiling of zero. The P-8 tie (F-F of the review: the derived consequences of a tie are not
    /// compared) was not reached by the fixed set until P1A-0's history for seed 100,282 (ceiling 4 since).
    /// </summary>
    public static IReadOnlyDictionary<string, int> Ceilings { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["Excluded F63: two restores would wait on each other"] = 2,
        // Decision 102 (3): the three changes s101109-restore-held-by-lost-history's restore writes as it adopts, held only by it
        // while D-10 leaves it replaying (ceiling 0 before it), the two of s102143-restore-held-by-a-project-only-a-seed-held, and
        // the two of s103109-restore-held-by-a-dependency-past-a-gap (three before decision 106, when a seed was held there); and
        // the seven that s100246-no-current-instance-left-to-f8 and its -skew sibling leave, under ruling F-8, at instances no
        // exchange reaches; and two of s105038-the-newest-fenced-beside-a-restore-left-to-f8, in the same state; and the two that the
        // restore of s107497-an-isolated-restore-behind-a-retired-newest writes as it adopts, held only by it while it replays;
        // and the two that the restore of d143-a-completion-whose-fresh-adoption-is-refused wrote as it first adopted: the pull of the convergence
        // point tells it that its incarnation is retired, so it adopts nothing afresh and stays replaying (I-8); and the two that the restore of
        // s110230-restore-held-the-waiting-change-applied-elsewhere, of the shape of seed 103,109, writes as it adopts.
        [Ledger.HeldWhereNothingAnswers] = 22,
        // The fourth is A's restore in s107598-each-site-to-be-seeded-from-the-other, before D-10's remedy; the fifth is B's in
        // s110230-restore-held-the-waiting-change-applied-elsewhere.
        [Oracle.ReplayHeldForLostDependencyKey] = 5,
        ["Excluded F73: a rejoining restore whose only peer waits to be seeded"] = 0,

        // Seed 100,290: s100290-isolated-beside-an-older-peer-instance leaves B gone back beside A's isolated newest, which an older
        // instance of B answered and which is not restored again (ceiling 0 before it).
        [Oracle.GoneBackLeftKey] = 1,
        ["Excluded F104: embeddings for a source that is not embeddable"] = 0,
        ["Excluded F105: an exchange or completion of an instance with no incarnation"] = 0,

        // P1A-0 (seed 100,282): the P-8 tie is now reached by the fixed history f4-seed-inherits-the-tie, a seed exported where a
        // source's generations tie, whose seeded instance's chunks are left out; it counts 4 (the ceiling was 0 before it).
        ["Excluded: P-8 decided by configuration identifiers each implementation derives its own way"] = 4,
        ["Excluded: a pair of sites left out while one holds skew on an acceptance the counter cannot stamp"] = 0,

        // Ruling F7 (round eighteen): the excuse of decision 57, two newest instances replaying and waiting on each
        // other with no open instance of either site in reach to hold what the other's mark needs; the fixed set does
        // not reach it. P1A-0 (decision 98, seed 100,091): s100091-two-restores-beside-an-older-peer-instance reaches it beside an
        // older instance of the peer, which is no way out since decision 98; it counts 2, and 1 of them beside that instance.
        // s107156-an-older-restore-left-replaying is that limit too, and counts 2: the newest instance of each site.
        ["Excluded: a restore left replaying under decision 57's limit"] = 4,
        [Oracle.Decision57BesideOlderKey] = 1,

        // Round eighteen, part nine (seed 1085): finding 63's shape reached past the executor's check, a rejoining restore
        // left replaying beside its peer's isolated restore, whose enable at the convergence point was not answered; the
        // fixed set does not reach it.
        [Oracle.F63AtRest] = 0,

        // Seed 107,497: that shape where the isolated restore stands behind a retired newest instance; held by
        // s107497-an-isolated-restore-behind-a-retired-newest.
        [Oracle.F63BehindARetiredNewestKey] = 1,

        // Seed 107,598: the page, its revision and the label of s107598-each-site-to-be-seeded-from-the-other.
        [Ledger.PeerInReplayByLostHistory] = 3,

        // Round eighteen, part ten (ruling F-1, seed 1300): skew held at rest by an instance that adopted no incarnation,
        // its acceptance at the convergence point refused as not adopted; the fixed set does not reach it.
        [Oracle.SkewHeldNotAdopted] = 0,

        // P1A-0 (seed 100,142): an unknown operation held at rest by an older instance opened isolated, its enabling at the
        // convergence point leaving it isolated; the fixed set does not reach it.
        [Oracle.UnknownAtOlderIsolatedKey] = 0,

        // Seed 107,156 (decision 57's limit): an unknown operation held at rest by an older instance left replaying;
        // s107156-an-older-restore-left-replaying counts 1.
        [Oracle.UnknownAtOlderReplayingKey] = 1,

        // Round eighteen, part ten (ruling F-3, seed 1347): an older instance left out of the comparison of sites while no
        // instance of the other site answers; met once each by s105038-the-newest-fenced-beside-a-restore-left-to-f8,
        // s107497-an-isolated-restore-behind-a-retired-newest and s107598-each-site-to-be-seeded-from-the-other.
        [Oracle.OlderWithNoPeerAnswering] = 3,

        // Seed 105,038: a change held only at the site of the instance judged, which is retired while no instance of its peer is open; the
        // same history, one change.
        [Ledger.RetiredWhereNoPeerAnswers] = 1,

        // Round eighteen, part twelve (ruling F-6, seed 1466): removals of the rows of tied generations a chunk collection
        // removed, left out of the comparison of the record of removals; the fixed set does not reach it.
        [Oracle.TiedRemovals] = 0,

        // Round eighteen, part twelve (ruling F-7, seed 1973): a delete record at the coordinates of a forgery at other
        // coordinates, left out of the comparison of sites; ceiling 0 until a fixed item meets it.
        [Oracle.ForgedDeletes] = 0,

        // Round eighteen, part twelve (ruling F-8, seed 1970): a restore left replaying beside its peer's retired newest
        // instance, the peer's current incarnation held by no running instance; ceiling 0 until a fixed item met it. Seeds
        // 100,246 and 101,245: met once by each of s100246-no-current-instance-left-to-f8 and its -skew sibling; seed 105,038: once more.
        [Oracle.RetiredPeerHolderGoneKey] = 3,

        // Round eighteen, part thirteen (ruling F-9, seed 2631): a restore left replaying whose mark needs only what it holds
        // for skew, its acceptance of the skew refused because the logical counter cannot stamp and its wall clock not moved
        // since; ceiling 0 until a fixed item meets it.
        [Oracle.ReplayHeldForCounterKey] = 0,

        // Round eighteen, part fourteen b (ruling F-12, seed 3393): an unknown operation held at rest by an instance that is
        // not the newest of its site and is stopped at pruned history; ceiling 0 until a fixed item meets it.
        [Oracle.UnknownAtOlderPrunedKey] = 0,

        // Round twenty (ruling F-15, seed 5025): an unknown operation held at rest by an instance that has adopted no
        // incarnation, its adoption refused because the logical counter cannot stamp; held by the fixed history f15-unknown-held.
        [Oracle.UnknownHeldCounterRefusedKey] = 1,
    };

    /// <summary>The excluded counters above their ceilings in a coverage, each as "name: value > ceiling".</summary>
    public static List<string> AboveCeilings(Coverage coverage) =>
        [.. coverage.Counts.Where(c => c.Key.StartsWith("Excluded", StringComparison.Ordinal) && c.Value > Ceilings.GetValueOrDefault(c.Key))
            .Select(c => $"{c.Key}: {c.Value} > {Ceilings.GetValueOrDefault(c.Key)}")];
}
