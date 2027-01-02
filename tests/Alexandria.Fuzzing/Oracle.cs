using System.Diagnostics;
using System.Globalization;
using System.Text;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>The comparisons of deliverable 2, each of which a run may switch off (a seeded fault proves one alone).</summary>
[Flags]
public enum Comparisons
{
    None = 0,

    /// <summary>Every projection at every running instance equals its recomputation from the registers (P-1).</summary>
    IncrementalAgainstRecomputed = 1,

    /// <summary>The same history run against the product and the reference model gives the same outcomes and observations.</summary>
    ProductAgainstModel = 2,

    /// <summary>After settling, every open instance agrees on every register, projection, purge set and selection.</summary>
    SiteAgainstSite = 4,

    /// <summary>The invariants the reviews checked: gap-free streams, retention, restores that end, buffers that end.</summary>
    Invariants = 8,

    /// <summary>
    /// The ledger (P1A-0, part D): at each convergence point every change an instance committed is, at every newest open instance,
    /// received by its cursor with the content committed, or named by the harness's own record (<see cref="Fuzzing.Ledger"/>).
    /// </summary>
    Ledger = 16,

    All = IncrementalAgainstRecomputed | ProductAgainstModel | SiteAgainstSite | Invariants | Ledger,
}

/// <summary>One thing the oracle found: which comparison, a signature the reducer keeps, the step, and what differed.</summary>
public sealed record Finding(string Comparison, string Signature, int Step, string Detail)
{
    /// <summary>For a comparison of product and model: the lines only the product has.</summary>
    public IReadOnlyList<string> Product { get; init; } = [];

    /// <summary>For a comparison of product and model: the lines only the model has.</summary>
    public IReadOnlyList<string> Model { get; init; } = [];

    /// <summary>For an exception: its message, which the reducer matches (R8 of the review).</summary>
    public string? Message { get; init; }

    public override string ToString() => $"[{Comparison}] step {Step}: {Signature}{Environment.NewLine}{Detail}";
}

/// <summary>What one run of a history found and reached.</summary>
public sealed class RunReport
{
    public required History History { get; init; }

    public List<Finding> Findings { get; } = [];

    /// <summary>With <see cref="OracleOptions.Trace"/>: what each world's instances report after every step.</summary>
    public StringBuilder Trace { get; } = new();

    /// <summary>What the product reached at steps where product and model were compared (or, in a run of the product alone, at every step): the floors count this only.</summary>
    public Coverage Coverage { get; } = new();

    public Coverage ModelCoverage { get; } = new();

    /// <summary>What the product reached at steps after the comparison of product and model stopped: kept as a second figure, it meets no floor (R1).</summary>
    public Coverage UncomparedCoverage { get; } = new();

    /// <summary>The same of the model, which goes on under its own checks: what excused a state there is read here.</summary>
    public Coverage UncomparedModelCoverage { get; } = new();

    /// <summary>The steps at which product and model were compared.</summary>
    public int StepsCompared { get; set; }

    /// <summary>Races whose model outcome at the step's seed differed from the product's, so that the model's world was replayed (R1).</summary>
    public int RacesReplayed { get; set; }

    public int RaceSchedulesTried { get; set; }

    /// <summary>
    /// Round eighteen, part seven: races whose outcomes agreed at the step's seed and whose compared state differed, so
    /// that the model's world was replayed; those of them settled by another schedule; and the schedules tried.
    /// </summary>
    public int RaceStatesReplayed { get; set; }

    public int RaceStatesSettled { get; set; }

    public int RaceStateSchedulesTried { get; set; }

    /// <summary>Findings excluded by a named known disagreement, by its name.</summary>
    public Dictionary<string, int> Excused { get; } = [];

    public int StepsPerformed { get; set; }

    public int StepsSkipped { get; set; }

    /// <summary>The registrations again of the product's world past changes it had pruned that the peer may lack (K-4), with the number counted and the one the history states.</summary>
    public List<WorldRun.PastPruned> RegisteredPastPruned { get; } = [];

    /// <summary>With <see cref="OracleOptions.Watch"/>: per watched step, each world's fact (ruling V3 of the second review).</summary>
    public Dictionary<int, List<string>> Facts { get; } = [];

    /// <summary>The step after which product and model were no longer compared, and why (a race whose schedules differ, or a first disagreement).</summary>
    public string? CrossStopped { get; set; }

    /// <summary>Places where the pairing met an identifier already paired otherwise (R4), and the first of them.</summary>
    public int PairingConflicts { get; set; }

    public List<string> PairingConflictSamples { get; } = [];

    public TimeSpan Elapsed { get; set; }

    /// <summary>The step a run ended at with findings before the history's last step, so that nothing after it was looked at; null where it went to the end.</summary>
    public int? EndedAt { get; set; }

    public bool Failed => Findings.Count > 0;

    /// <summary>How many findings <see cref="Summary"/> prints in full.</summary>
    public const int Shown = 5;

    /// <summary>
    /// What <see cref="Summary"/> leaves out, or null: the findings of one world are added after the other's, so those shown may all
    /// be the product's where the model has the same (seed 105,038 was read as the product's alone). The line starts as a finding's
    /// does because the hosted survey's report copies only such lines.
    /// </summary>
    public string? CutOff()
    {
        if (Findings.Count <= Shown)
        {
            return null;
        }

        var product = 0;
        var model = 0;
        foreach (var finding in Findings.Skip(Shown))
        {
            product += finding.Signature.StartsWith("product", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            model += finding.Signature.StartsWith("model", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }

        var rest = Findings.Count - Shown;
        return string.Create(CultureInfo.InvariantCulture, $"[cut off] {rest} more finding(s) not shown: {product} of the product, {model} of the model, {rest - product - model} of neither alone");
    }

    public string Summary()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"seed {History.Seed}: {History.Steps.Count} steps, {StepsPerformed} performed, {StepsSkipped} skipped, {Elapsed.TotalSeconds:0.0} s");
        if (CrossStopped is not null)
        {
            text.Append("; product and model compared until ").Append(CrossStopped);
        }
        else if (StepsCompared > 0 && EndedAt is null)
        {
            text.Append("; compared to the end");
        }

        if (EndedAt is { } ended)
        {
            text.Append(CultureInfo.InvariantCulture, $"; ended at step {ended} with {Findings.Count} finding(s), nothing after it looked at");
        }

        if (PairingConflicts > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"; {PairingConflicts} pairing conflict(s), first: {string.Join(" | ", PairingConflictSamples.Take(3))}");
        }

        if (RacesReplayed > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"; {RacesReplayed} race(s) replayed for the model ({RaceSchedulesTried} schedules)");
        }

        if (RaceStatesReplayed > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"; {RaceStatesSettled} of {RaceStatesReplayed} race state(s) settled by another schedule of the model ({RaceStateSchedulesTried} schedules)");
        }

        foreach (var (name, count) in Excused)
        {
            text.Append(CultureInfo.InvariantCulture, $"; excused {count} by {name}");
        }

        foreach (var finding in Findings.Take(Shown))
        {
            text.AppendLine().Append(finding);
        }

        if (CutOff() is { } cut)
        {
            text.AppendLine().Append(cut);
        }

        return text.ToString();
    }
}

/// <summary>
/// A step at which the model does what the rules ask and the product does not yet, so that the two worlds differ from there on. Excused only where the lines that differ at that step are exactly
/// these, no more and no fewer; the comparison of the two worlds stops there, and each goes on alone. Taken out by: decision 122, part B, step 2b.
/// </summary>
public sealed record Parting(string Name, int Step, string[] Product, string[] Model);

/// <summary>How one run is checked.</summary>
public sealed record OracleOptions
{
    public Comparisons Comparisons { get; init; } = Comparisons.All;

    /// <summary>The known disagreements excused, by name (see <see cref="KnownDisagreements"/>).</summary>
    public IReadOnlyList<KnownDisagreement> Excuses { get; init; } = KnownDisagreements.All;

    /// <summary>
    /// The one step at which this history's two worlds are known to part, with every line in which they then differ (see <see cref="Parting"/>). Null but in a run of that history by its name.
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public Parting? Parting { get; init; }

    /// <summary>Stop at the first finding (the reducer and the seeded faults); otherwise collect up to a limit.</summary>
    public bool StopAtFirst { get; init; }

    public int MaxFindings { get; init; } = 10;

    /// <summary>
    /// Exclusions E1 to E3 of the first round (the build's extra row, HLCs in the build's millisecond,
    /// initialisation details), which existed only because of disagreements 1, 2 and 30. Off since the
    /// second round, when the comparison passed without them.
    /// </summary>
    public bool ExcludeBuildDetails { get; init; }

    /// <summary>Record what every instance reports after every step (<see cref="RunReport.Trace"/>).</summary>
    public bool Trace { get; init; }

    /// <summary>
    /// For the oracle's own tests (R2 of the review): wraps each world's simulation as it is built, so that a
    /// difference can be planted in what one implementation reports (<see cref="PlantedWorld"/>). Null in every
    /// run of the fuzzer.
    /// </summary>
    public Func<Implementation, ISimulation, ISimulation>? Plant { get; init; }

    /// <summary>
    /// Ruling V3 of the second review: after the step of each id here, each world's fact as the function reads it from
    /// that world and the step's result, kept in <see cref="RunReport.Facts"/> as <c>product: ...</c> and
    /// <c>model: ...</c>. Read by the fixed histories' assertions that each still reaches its situation; null in every
    /// other run.
    /// </summary>
    public IReadOnlyDictionary<int, Func<WorldRun, StepResult, Task<string>>>? Watch { get; init; }
}

/// <summary>
/// Runs a history against the product and, when the comparison is asked for, against the reference
/// model in lockstep, and checks the three comparisons and the invariants after every step where
/// they are defined.
/// </summary>
public static partial class Oracle
{
    /// <summary>
    /// The coverage key of the excuse of finding 63's shape at rest (round eighteen, part nine, seed 1085): a restore
    /// left replaying beside its peer's isolated restore, whose enable at the convergence point was not answered.
    /// </summary>
    public const string F63AtRest = "Excluded F63: a restore left replaying beside its peer's isolated restore, whose enable was not answered";

    /// <summary>
    /// The coverage key of ruling F-3 (round eighteen, part ten, seed 1347): an instance, not the newest of its site, left out
    /// of the comparison of sites while no instance of the other site answers.
    /// </summary>
    public const string OlderWithNoPeerAnswering = "Excluded F-3: an older instance left out of the comparison of sites while no instance of the other site answers";

    /// <summary>
    /// The coverage key of ruling F-8 (round eighteen, part twelve, seed 1970): a restore left replaying at a convergence
    /// point whose peer's newest instance is retired and whose peer's current incarnation no running instance holds.
    /// </summary>
    public const string RetiredPeerHolderGoneKey = "Excluded F-8: a restore left replaying beside its peer's retired newest instance, the peer's current incarnation held by no running instance";

    /// <summary>
    /// The coverage key of ruling F-9 (round eighteen, part thirteen, seed 2631): a restore left replaying at a convergence
    /// point whose mark needs only what it holds for skew, its acceptance of the skew refused because the logical counter
    /// cannot stamp (T-5), its wall clock not moved since.
    /// </summary>
    public const string ReplayHeldForCounterKey = "Excluded F-9: a restore left replaying whose mark needs only what it holds for skew, its acceptance refused for the logical counter";

    /// <summary>X-7 (decision 144): a rejected second write of a message, forged from a whole copy of its creation, so that it has a text for a purge to take out.</summary>
    public const string SecondWriteOfAWholeMessage = "X-7 second write of a message forged from a whole copy";

    /// <summary>R-5 alone: a second write of a message of which no whole copy is left. It has no text, and is no proof of X-7.</summary>
    public const string SecondWriteOfAMessageWithoutItsText = "R-5 second write of a message forged without its text";

    /// <summary>R-5: a second write of a revision, a version or an audit event, or of the stub of one.</summary>
    public const string SecondWriteOfOtherHistory = "R-5 second write of other user history";

    /// <summary>X-7: such a second write, forged whole, held in the redacted form at an instance of the product where product and model compared the logs.</summary>
    public const string SecondWriteRedacted = "X-7 second write forged whole, redacted by an expunge";

    /// <summary>X-7, D-7 (decision 145): a second creation of a message, at other coordinates, that came redacted and was rejected, at a site that holds the message whole.</summary>
    public const string RedactedSecondCreationOfAWholeMessage = "X-7 redacted second creation of a message held whole";

    /// <summary>The same where the site holds the message redacted, or not at all.</summary>
    public const string RedactedSecondCreationOfAnother = "X-7 redacted second creation of a message not held whole";

    /// <summary>X-5 (decision 145): a message whose creation came with its quoted text blank, at a site that does not hold the purge yet.</summary>
    public const string BlankBeforeThePurge = "X-5 quoted text received blank before the purge";

    /// <summary>I-5, I-10 (decision 145, C-192): a completion took a restore's mark from an instance of the peer, and an older instance of it answered the restore's next pull.</summary>
    public const string OlderPeerAfterACompletion = "I-10 older peer instance pulled from after a newer one answered a completion";

    /// <summary>The same where an enabling took it.</summary>
    public const string OlderPeerAfterAnEnabling = "I-10 older peer instance pulled from after a newer one answered an enabling";

    /// <summary>X-5: the same, with its quoted text blank and its content kept.</summary>
    public const string SecondWriteBlanked = "X-5 second write forged whole, its quoted text blanked by a purge";

    /// <summary>
    /// Decision 102 (3), D-10 (seeds 101,109 and 101,467): a restore left replaying whose mark is unreached only because of changes
    /// buffered for missing dependencies that no running instance of either site holds (as a change of that entity not itself
    /// waiting in that instance's buffer), so that no instance in reach can serve them. D-10: "A restore that such a change keeps
    /// short of its mark does not open: it is reported as any other site is, and is seeded." Decision 106: a restore from a backup;
    /// a seed only where the condition it opens on does not hold (SeedMustOpen), so a seed wrongly kept closed is reported.
    /// </summary>
    public const string ReplayHeldForLostDependencyKey = "Excluded D-10: a restore left replaying whose mark needs only changes buffered for dependencies no running instance holds (decision 102)";

    /// <summary>
    /// The coverage key of ruling F-12 (round eighteen, part fourteen b, seed 3393): a change buffered as an unknown
    /// operation, left out at rest at an instance that is not the newest of its site and is stopped at pruned history.
    /// </summary>
    public const string UnknownAtOlderPrunedKey = "Excluded F-12: an unknown operation held at rest by an older instance stopped at pruned history";

    /// <summary>
    /// The coverage key of an adoption at a start of the service (round twenty, seed 4546, decision 83, T-5): a loaded instance
    /// whose adoption was refused adopts when its service starts, which the world's record of adoption now sees.
    /// </summary>
    public const string AdoptedAtAStartKey = "Restore adopted at a start of the service";

    /// <summary>
    /// The coverage key of an alert of pruned history that an instance showed active at the step before and no longer shows
    /// (round twenty, seed 5520, decision 83, M87: the need is judged against what the instance holds when it is asked).
    /// </summary>
    public const string PrunedHistoryEndedKey = "Alert PrunedHistory ended";

    /// <summary>
    /// The coverage key of ruling F-15 (round twenty, seed 5025): a change buffered as an unknown operation, left out at rest
    /// at an instance that has adopted no incarnation, its adoption refused because the logical counter cannot stamp and its
    /// wall clock not moved since (decision 61).
    /// </summary>
    public const string UnknownHeldCounterRefusedKey = "Excluded F-15: an unknown operation held at rest by an instance whose adoption the logical counter refused";

    /// <summary>
    /// The coverage key of ruling F-13 (round eighteen, part fourteen b, seed 3755): a convergence point's first put-right
    /// pass setting the wall clock of an instance in maintenance. Not an exclusion, so no ceiling.
    /// </summary>
    public const string PutRightInMaintenanceKey = "Convergence F-13: a wall clock put right at an instance in maintenance";

    /// <summary>
    /// The coverage key of ruling F-14 (round eighteen, part fourteen b, seed 3439): a convergence point's explicit pull at a
    /// site fenced as deregistered by its peer whose row for the peer is held but not enabled. Not an exclusion, so no ceiling.
    /// </summary>
    public const string FencedWithPeerNotEnabledKey = "Convergence F-14: an explicit pull at a site fenced as deregistered whose row for its peer is not enabled";

    /// <summary>
    /// The coverage key of ruling F-10 (round eighteen, part thirteen c, seeds 2718 and 3031): a seed at a convergence point
    /// exported from an instance of the other site other than its newest, because the newest did not answer or was fenced
    /// as retired. Not an exclusion, so no ceiling.
    /// </summary>
    /// <summary>P1A-0 (I-10, K-4): what a convergence point does with a site gone back and a peer deregistered, and what the checks at rest leave out.</summary>
    public const string GoneBackReplacedKey = "Convergence I-10: a site gone back replaced by a seed from its peer";

    public const string RegisteredAcknowledgingKey = "Convergence K-4: a peer registered again with the purges acknowledged";

    /// <summary>K-4 (decisions 122 and 152): a peer registered again where this site has pruned changes of its own streams that the peer never acknowledged, the number given.</summary>
    public const string PastPrunedKey = "K-4 a peer registered again past pruned changes, by a step";

    public const string PastPrunedAtRestKey = "K-4 a peer registered again past pruned changes, at a convergence point";

    /// <summary>K-4 (decision 122): a step's registration again that gives another number of pruned changes than is counted, and is refused.</summary>
    public const string AnotherNumberRefusedKey = "K-4 a peer not registered again with another number of pruned changes";

    /// <summary>K-1: a site that has not deregistered its peer pruned changes, each of which the harness then holds against what that peer had acknowledged.</summary>
    public const string PrunedBesideAPeerKey = "K-1 pruned beside a registered peer";

    /// <summary>X-3: retention purged an entity at a site with a registered peer, whose latest delete records the harness then holds against what that peer had acknowledged.</summary>
    public const string PurgedBesideAPeerKey = "X-3 retention purged beside a registered peer";

    /// <summary>
    /// G-7 (decision 158): a site published vectors of a generation that is not its source's lexically active one, while its reconciler's queue held the source in that space: the entry asks for
    /// those of the active one, and stays. Counted by what stood before the write, whatever the write did to the queue.
    /// </summary>
    public const string OtherGenerationWhileDueKey = "G-7 own vectors of a generation not lexically active, the source due";

    /// <summary>
    /// I-10, K-1 (decision 122): a site that stops as gone back where its log start of a stream of its own names another change than an instance of its peer holds there, in its row or at its
    /// own log start: what no row of the site could show.
    /// </summary>
    public const string GoneBackAtALogStartKey = "I-10 a site gone back whose log start names another change than its peer holds there";

    public const string GoneBackLeftKey = "Excluded I-10: a site gone back with no instance of its peer to seed it from";

    /// <summary>What a site gone back was left beside, by the instance of the peer and its mode. Not an exclusion: GoneBackLeftKey counts it.</summary>
    public const string GoneBackLeftBesideKey = "Convergence I-10: a site gone back left beside ";

    /// <summary>
    /// Decisions 98 and 146 (1): a restore completed beside an older instance of its peer that answers (whether the link to it is up is not looked at), and left replaying with its mark pending, waiting for the peer's current incarnation. Until
    /// decision 146 this counted one left so with its mark reached, which no longer comes about: a mark that stands is the current incarnation's, given in the answer that also reported it.
    /// </summary>
    public const string WaitingForThePeersCurrentKey = "Restore replaying with its mark pending beside an older instance that answers, waiting for the peer's current incarnation";

    /// <summary>Decision 98: of those restored again, those beside an older instance of the peer that answers but cannot let it open.</summary>
    public const string RestoredAgainBesideAnOlderPeerKey = "Convergence I-6: a restore restored again beside a peer gone back and an older instance of it that answers";

    /// <summary>Decision 98: a replay at the convergence point that pulled the peer's newest instance before an older one.</summary>
    public const string CurrentPulledBeforeAnOlderKey = "Convergence I-10: a replay pulled the peer's newest instance before an older one";

    /// <summary>
    /// Seed 106,221 (I-10): the same where the peer's newest instance answers nobody, and the one that writes under the incarnation
    /// the restore knows as the peer's current one is another.
    /// </summary>
    public const string CurrentBehindANewerPulledKey = "Convergence I-10: a replay pulled the peer's current instance, behind a newest that answers nobody, before an older one";

    /// <summary>
    /// Decision 98 (seeds 100,086 and 101,234): a replay at the convergence point from an instance of the peer the restore does not
    /// know as older, passing over a later-numbered instance that holds what the mark needs but that it knows as older.
    /// </summary>
    public const string CurrentChosenOverAnOlderKey = "Convergence I-10: a replay from the peer's current instance, passing over a newer-numbered older one";

    public const string RestoredAgainKey = "Convergence I-6: a restore left replaying beside a peer gone back, restored again degraded";

    /// <summary>
    /// Decision 98 (seeds 100,091 and others): of the restores left replaying under decision 57's limit, those beside an older instance
    /// of the peer that answers and holds what the mark needs, which the restore knows as older and may not open from.
    /// </summary>
    public const string Decision57BesideOlderKey = "Excluded: a restore left replaying under decision 57's limit beside an older instance of the peer (decision 98)";

    /// <summary>
    /// Seed 101,429 (I-6, I-10): of those restored again, an isolated restore whose enabling at the convergence point was left
    /// unanswered because every instance of its peer that runs had gone back.
    /// </summary>
    public const string RestoredAgainIsolatedKey = "Convergence I-6: an isolated restore beside a peer gone back, restored again degraded";

    /// <summary>
    /// Seed 107,463 (I-10): at a convergence point, a site gone back restored, rejoining and opening degraded, from the backup it was
    /// put back to, where the only instance of the other site that could seed it is itself a seed that waits for its report.
    /// </summary>
    public const string GoneBackRestoredForASeedKey = "Convergence I-10: a site gone back restored from the backup it was put back to, beside a seed that waits for it";

    /// <summary>
    /// Seed 107,497 (I-6, I-10, decision 98): finding 63's shape where the peer's isolated restore, whose enabling at the convergence
    /// point was not answered, is not its newest instance: the newest is retired, and every instance that answers is an older one.
    /// </summary>
    public const string F63BehindARetiredNewestKey = "Excluded F63: a restore left replaying beside its peer's isolated restore behind a retired newest instance";

    public const string SeedLeftKey = "Excluded I-10: a seed left replaying beside a peer gone back";

    /// <summary>
    /// P1A-0 (seed 100,142): a change buffered as an unknown operation, left out at rest at an instance that is not the newest of
    /// its site, opened isolated, enabled at the convergence point and still isolated: no exchange reaches it.
    /// </summary>
    public const string UnknownAtOlderIsolatedKey = "Excluded: an unknown operation held at rest by an older instance opened isolated, whose enabling at the convergence point left it isolated";

    /// <summary>
    /// Seed 107,156: a change buffered as an unknown operation, left out at rest at an instance that is not the newest of its site and is
    /// itself held replaying by decision 57's limit, no instance of its peer answering it.
    /// </summary>
    public const string UnknownAtOlderReplayingKey = "Excluded: an unknown operation held at rest by an older instance left replaying under decision 57's limit";

    public const string GoneBackAtRestKey = "Gone back at rest: an instance stopped for good, left out of the checks at rest";

    public const string SeedFromOtherThanNewestKey = "Convergence F-10: a site seeded from an instance of its peer other than the newest";

    /// <summary>
    /// Decision 49 (seed 100,477): a site showing pruned history not seeded at a settle, because the instance of the other site the
    /// convergence point would export from has adopted no incarnation or was refused by the pruned-history check, where an export is
    /// not defined. Not an exclusion: the other site is seeded from this one in its turn, and the checks at rest still run.
    /// </summary>
    public const string PrunedLeftBesideUnadoptedKey = "Convergence I-9: a site at pruned history not seeded from a peer instance that has adopted nothing";

    /// <summary>
    /// Seeds 103,300 and 103,347 (K-4, I-7): a site whose newest-numbered instance is fenced as retired, and whose instance that
    /// answers and is not fenced (its current one) shows pruned history, is seeded as one whose newest shows it: an operator seeds
    /// the site whose live instance can no longer catch up, whatever instance number the fenced one carries.
    /// </summary>
    public const string PrunedAtTheCurrentNotTheNewestKey = "Convergence K-4: a site seeded where its current instance, not its newest-numbered, met pruned history";

    /// <summary>
    /// Seed 103,091 (the ruling on it; I-6, I-8): a site with no running instance that is not fenced as retired, whose current
    /// incarnation is a stopped instance's, restored again at a convergence point.
    /// </summary>
    public const string RestoredAgainWithoutCurrentKey = "Convergence I-6: a site with no current instance restored again";

    /// <summary>
    /// Seed 108,057 (I-6, I-10): the same where an older instance of the site runs that has gone back, and the seed that would replace
    /// it cannot be had, the peer's newest instance waiting in its replay for this site's current incarnation.
    /// </summary>
    public const string RestoredAgainBesideAnOlderGoneBackKey = "Convergence I-10: a site with no current instance restored again beside an older one gone back, for a replay that waits for it";

    /// <summary>
    /// Seed 104,509 (T-5): a machine rebooted at a convergence point because its site refuses writes for a jumped clock though its
    /// wall clock is not ahead of the true time: its time was accepted on a slow clock, which its guard measures from.
    /// </summary>
    public const string RebootedAtTheTrueTimeKey = "Convergence T-5: a machine rebooted whose site calls the true time a jumped clock";

    /// <summary>
    /// Seed 106,817 (T-5): the same, found only after the first settle of a convergence point: the instance was in maintenance when the
    /// clocks were looked at, and refuses writes for the jump since its restore opened.
    /// </summary>
    public const string RebootedOnceOpenKey = "Convergence T-5: a machine rebooted whose site, open since its restore, calls the true time a jumped clock";

    /// <summary>
    /// Seed 104,295 (after the ruling on seed 103,091; I-6, I-8): a site with no current instance that no restore ever made, only
    /// seeds, seeded again at a convergence point from the instance of its peer that answers.
    /// </summary>
    public const string SeededAgainWithoutCurrentKey = "Convergence I-6: a site with no current instance and no restore to repeat seeded again";

    /// <summary>
    /// Seed 110,227 (I-5, I-6, K-4): a site with no current instance whose restore this convergence point has repeated already, and whose new
    /// instance was retired in its turn, seeded again. The backup's rows hold the peer deregistered, so the restore asks it nothing
    /// (K-4); the peer knows a later adoption than the one it made. Nothing else is seeded so.
    /// </summary>
    public const string SeededAfterARestoreRetiredAgainKey = "Convergence I-6: a site whose repeated restore was retired in its turn seeded again";

    /// <summary>
    /// Seed 104,311 (I-10): a site whose current instance has gone back behind a newest-numbered instance fenced as retired, the
    /// instance gone back replaced by a seed from its peer.
    /// </summary>
    public const string GoneBackBehindARetiredReplacedKey = "Convergence I-10: a current instance gone back behind a retired newest replaced by a seed";

    /// <summary>
    /// Seed 105,382 (I-10): the same where the instance gone back was put back to before the site's current incarnation, which no
    /// running instance of the site then holds.
    /// </summary>
    public const string GoneBackBeforeTheCurrentReplacedKey = "Convergence I-10: an instance gone back to before the current incarnation, behind a retired newest, replaced by a seed";

    /// <summary>
    /// Seed 100,246 (ruling F-8): a site with no current instance not restored again, its peer's newest instance being a restore
    /// left replaying that ruling F-8 leaves as it is.
    /// </summary>
    public const string LeftToRetiredPeerHolderGoneKey = "Convergence F-8: a site with no current instance not restored again beside a restore F-8 leaves replaying";

    /// <summary>
    /// Decision 106 (I-7, C-145): the newest instance of a site, made by a seed and open at a convergence point short of a mark,
    /// every change at or below a mark that it holds in the buffer waiting for a missing dependency.
    /// </summary>
    public const string SeedOpenOverWaitingKey = "Convergence I-7: a seed open short of a mark, over changes that wait for a missing dependency";

    /// <summary>
    /// Seed 103,109 (the ruling on it; K-1, I-10, D-10): a restore left replaying for a dependency whose only holders cannot
    /// between them serve its stream without a gap from just above the restore's cursor; counted beside the excuse's own key.
    /// </summary>
    public const string DependencyHeldOnlyPastAGapKey = "Convergence D-10: a restore held by a dependency held only past a gap";

    /// <summary>Seed 110,343 (I-10): an instance gone back by a retired stream of its own site whose writer, another instance, was put back.</summary>
    public const string GoneBackByAnotherInstanceKey = "Invariant I-10: an instance gone back by the stream of another instance of its site that was put back";

    /// <summary>
    /// Seed 100,290: an isolated newest instance beside a peer gone back not restored again, because an older instance of the peer
    /// answered its enabling (seed 101,429's remedy is for an enabling left unanswered). Not an exclusion of its own: the site gone
    /// back is then counted under GoneBackLeftKey, and what the isolated instance holds under the ledger's exclusion of an instance
    /// no exchange reaches.
    /// </summary>
    public const string IsolatedLeftBesideAnOlderPeerKey = "Convergence I-6: an isolated restore beside a peer gone back left as it was, an older instance of the peer having answered it";

    /// <summary>
    /// The coverage key of ruling F-6 (round eighteen, part twelve, seed 1466): a record of removals compared without the
    /// removals of the chunks and vectors of tied generations that a chunk collection removed there (F-4 carried to the record).
    /// </summary>
    public const string TiedRemovals = "Excluded F-6: removals of the rows of tied generations a chunk collection removed";

    /// <summary>
    /// The coverage key of ruling F-7 (round eighteen, part twelve, seed 1973): a delete record at the coordinates of a forgery
    /// at other coordinates the harness delivered, left out of the comparison of sites (no stream carries it).
    /// </summary>
    public const string ForgedDeletes = "Excluded F-7: a delete record at the coordinates of a forgery at other coordinates, left out of the comparison of sites";

    /// <summary>
    /// Round eighteen, part ten (the lead's E11 item): an instance compared in full at a step after one at which exclusion E11
    /// applied to it, or to the instance whose backup it was restored from. Counted once per instance; not an exclusion.
    /// </summary>
    public const string E11Left = "E11 left: an instance compared in full after E11 applied to it or to the instance its backup came from";

    /// <summary>
    /// The coverage key of ruling F-1 (round eighteen, part ten, seed 1300): skew held at rest by an instance that has adopted
    /// no incarnation, whose acceptance at the convergence point was refused as not adopted.
    /// </summary>
    public const string SkewHeldNotAdopted = "Excluded F-1: skew held at rest by an instance that adopted no incarnation, its acceptance refused as not adopted";

    /// <summary>
    /// The order in which the cooperative scheduler (<c>RaceScheduler.Cooperative</c> of the simulation's engine) gives
    /// turns to two actions of <paramref name="first"/> and <paramref name="second"/> points under a seed: while both
    /// wait, each turn is drawn from the seed's source, the first at index 0; once one has ended the other takes every
    /// turn left. It is the realised schedule wherever the actions take those numbers of points in that order.
    /// </summary>
    internal static string OrderOf(ulong seed, int first, int second)
    {
        var random = new Alexandria.Simulation.Engine.SeededRandom(seed);
        var turns = new StringBuilder();
        while (first > 0 || second > 0)
        {
            var pick = first > 0 && second > 0 ? random.Next(2) : first > 0 ? 0 : 1;
            turns.Append(pick == 0 ? 'F' : 'S');
            if (pick == 0)
            {
                first--;
            }
            else
            {
                second--;
            }
        }

        return turns.ToString();
    }

    /// <summary>The most that <see cref="Orders"/> answers: the product of two such numbers is still one that a <see cref="long"/> holds.</summary>
    internal const long MostOrders = int.MaxValue;

    /// <summary>
    /// How long the searches of one history for its races may take together, in seconds (decision 148's round). A schedule of a long history can take 2.5 s, and up to 924 are tried, which is longer than the
    /// 2,100 s after which run-seeded-faults.ps1 kills a run, its report with it. That limit leaves 300 s for the history under way when the budget is spent. Each search runs 24 schedules whatever they take.
    /// </summary>
    internal const int SearchSeconds = 180;

    /// <summary>How many distinct orders two actions of <paramref name="first"/> and <paramref name="second"/> points have, or <see cref="MostOrders"/> where they have more.</summary>
    internal static long Orders(int first, int second)
    {
        long total = 1;
        for (var i = 1; i <= Math.Min(first, second); i++)
        {
            total = total * (first + second - Math.Min(first, second) + i) / i;
            if (total >= MostOrders)
            {
                return MostOrders;
            }
        }

        return total;
    }

    public static async Task<RunReport> Run(History history, OracleOptions? options = null)
    {
        options ??= new OracleOptions();
        var report = new RunReport { History = history };
        var clock = Stopwatch.StartNew();
        var cross = options.Comparisons.HasFlag(Comparisons.ProductAgainstModel);
        var ledger = options.Comparisons.HasFlag(Comparisons.Ledger);
        await using var product = await WorldRun.Create(Implementation.Product, history, options.Plant, ledger);
        var run = new Lockstep(product, cross ? await WorldRun.Create(Implementation.Model, history, options.Plant, ledger) : null, options, report);
        try
        {
            await run.Start();
            foreach (var step in history.Steps)
            {
                if (!await run.Step(step) || (options.StopAtFirst && report.Failed) || report.Findings.Count >= options.MaxFindings)
                {
                    report.EndedAt = report.Failed && step != history.Steps[^1] ? step.Id : null;
                    break;
                }
            }
        }
        finally
        {
            // The model's world may have been replaced by a replay that reached the product's outcome of a race (R1).
            if (run.Model is not null)
            {
                await run.Model.DisposeAsync();
            }

            report.PairingConflicts = run.Pairing.ConflictCount;
            report.PairingConflictSamples.AddRange(run.Pairing.Conflicts);
        }

        report.Elapsed = clock.Elapsed;
        return report;
    }

    /// <summary>
    /// Round fifteen (ruling F2, seed 151): the sources whose lexically active generation P-8 decides by its last element,
    /// <c>ConfigId</c>: two published generations tie on the first three (active configuration, extractor, chunker) at the
    /// top. A configuration's identifier is derived (N-2), and each implementation derives it with its own tag and inputs,
    /// so the two worlds may order the same two configurations differently: the choice is not compared across them, and
    /// each world is held to its own identifiers instead (the lockstep's <c>CheckConfigurationTies</c>).
    /// </summary>
    internal static Dictionary<EntityId, EntityRef> ConfigurationTies(ReplicatedState state)
    {
        var active = state.Registers.Settings.TryGetValue(SettingKeys.ActiveChunkingConfigurationId, out var setting)
            && Guid.TryParse(setting.Value, out var id) && id != Guid.Empty ? id : (Guid?)null;
        var ties = new Dictionary<EntityId, EntityRef>();
        foreach (var bySource in state.Registers.Generations.Values.GroupBy(g => g.Source.Id))
        {
            var ranked = bySource
                .OrderByDescending(g => g.Configuration.Id.Value == active ? 1 : 0)
                .ThenByDescending(g => g.ExtractorVersion)
                .ThenByDescending(g => g.ChunkerVersion)
                .ThenByDescending(g => g.Configuration.Id.Value.ToString("D"), StringComparer.Ordinal)
                .ToList();
            if (ranked.Count > 1
                && ranked[1].ExtractorVersion == ranked[0].ExtractorVersion
                && ranked[1].ChunkerVersion == ranked[0].ChunkerVersion
                && (ranked[1].Configuration.Id.Value == active) == (ranked[0].Configuration.Id.Value == active))
            {
                ties[bySource.Key] = ranked[0].Generation;
            }
        }

        return ties;
    }

    /// <summary>
    /// I-6, I-10 (decision 146): whether an instance is an older one of the peer of the one that asks, judged "as if the answer were merged": an instance whose incarnation was adopted after the one the
    /// restore holds as current is no older one.
    /// </summary>
    internal static bool OlderOnceMerged(ReplicationState asking, ReplicationState peer) => asking.Incarnations.Any(i => i.Site == peer.Site)
        && asking.Incarnations.Concat(peer.Incarnations).Where(i => i.Site == peer.Site && i.IsCurrent).MaxBy(i => i.AdoptionHlc) is { } current
        && current.Incarnation != peer.CurrentIncarnation;

    /// <summary>The two worlds stepping together.</summary>
    private sealed partial class Lockstep(WorldRun product, WorldRun? model, OracleOptions options, RunReport report)
    {
        /// <summary>The pairing of the two worlds; a trial comparison of a candidate schedule (part seven) pairs into a copy for its while.</summary>
        private Pairing _pairing = new();
        private readonly Dictionary<(string World, SiteRef Site), ValueList<BufferEntry>> _buffers = [];
        private bool _cross = model is not null;
        private Coordinates? _initialisedAt;
        private TransactionJournal? _journalP;
        private TransactionJournal? _journalM;

        /// <summary>The steps run so far in both worlds, for a replay of the model's world (R1).</summary>
        private readonly List<Step> _done = [];

        /// <summary>Per race step whose model outcome came from a replay, the seed of each repetition that reached the product's.</summary>
        private readonly Dictionary<int, ulong[]> _modelRaceSeeds = [];

        /// <summary>The time spent in searching for the model's schedules of the history's races (<see cref="SearchSeconds"/>).</summary>
        private readonly Stopwatch _searching = new();

        private bool Compare(Comparisons comparison) => options.Comparisons.HasFlag(comparison);

        /// <summary>The model's world as it stands: a replay may have replaced the one the run began with.</summary>
        public WorldRun? Model => model;

        public Pairing Pairing => _pairing;

        private int _conflictsSeen;

        public async Task Start()
        {
            if (options.Trace)
            {
                // Round thirteen: what each transaction recorded, so that a release from the buffer shows where it happens.
                _journalP = TransactionJournal.Attach(product);
                _journalM = model is null ? null : TransactionJournal.Attach(model);
                await (_journalP?.Settle() ?? Task.CompletedTask);
                await (_journalM?.Settle() ?? Task.CompletedTask);
            }

            if (model is not null)
            {
                foreach (var site in product.Sim.Sites)
                {
                    var id = (await product.Observe.Replication(site)).Site.Value;
                    _pairing.Pair(id, id, "site" + site.Name);
                }

                _pairing.Pair(product.Sim.Administrator.Id.Value, model.Sim.Administrator.Id.Value, "admin");
                _pairing.Pair(product.Sim.Jobs.Id.Value, model.Sim.Jobs.Id.Value, "jobs");
                _pairing.Pair(WorldRun.NeverArrives.Id.Value, WorldRun.NeverArrives.Id.Value, "never");
                var start = product.Sim.Spec.Start.ToUnixTimeMilliseconds();
                if (options.ExcludeBuildDetails)
                {
                    _pairing.Product.BuildMilliseconds = start;
                    _pairing.Model.BuildMilliseconds = start;
                }

                // Exclusion E1 (first round, lifted): the model's build of site A logged no SiteInitialised audit event (disagreement 2).
                var a = new SiteRef("A");
                static bool Initialised(StoredChange c) => c.Envelope.Payload?.Contains(AuditActions.SiteInitialised, StringComparison.Ordinal) == true;
                if (options.ExcludeBuildDetails
                    && (await product.Observe.Log(a)).Changes.FirstOrDefault(Initialised) is { } initialised
                    && !(await model.Observe.Log(a)).Changes.Any(Initialised))
                {
                    var incarnation = (await model.Observe.Replication(a)).CurrentIncarnation.Value;
                    _pairing.Model.Shifts[incarnation] = (initialised.Envelope.Coordinates.Sequence.Value, 1);
                    _initialisedAt = initialised.Envelope.Coordinates;
                }

                await PairObservations();
            }
        }

        /// <summary>
        /// One step in every world, then every comparison it allows. False stops the run. What the step reached
        /// counts towards the floors only where product and model were compared at it (R1 of the review); what it
        /// reached after the comparison stopped is kept apart.
        /// </summary>
        public async Task<bool> Step(Step step)
        {
            var coverage = new Coverage();
            var modelCoverage = new Coverage();
            _stepCompared = model is null || _cross;
            try
            {
                return await StepCore(step, coverage, modelCoverage);
            }
            finally
            {
                if (_stepCompared)
                {
                    report.Coverage.Add(coverage);
                    report.ModelCoverage.Add(modelCoverage);
                    report.StepsCompared++;
                }
                else
                {
                    report.UncomparedCoverage.Add(coverage);
                    report.UncomparedModelCoverage.Add(modelCoverage);
                }

                if (_done.Count == 0 || !ReferenceEquals(_done[^1], step))
                {
                    _done.Add(step);
                }
            }
        }

        private bool _stepCompared;

        private async Task<bool> StepCore(Step step, Coverage coverage, Coverage modelCoverage)
        {
            var beforeP = Compare(Comparisons.Invariants) ? await HeldBeforeRetention(product, step) : null;
            var beforeM = Compare(Comparisons.Invariants) && model is not null ? await HeldBeforeRetention(model, step) : null;
            var pruningP = Compare(Comparisons.Invariants) ? await BeforePruning(product, step) : null;
            var pruningM = Compare(Comparisons.Invariants) && model is not null ? await BeforePruning(model, step) : null;
            var otherP = await OtherGenerationWhileDue(product, step);
            var otherM = model is not null && await OtherGenerationWhileDue(model, step);
            _logBefore = step is RunJobStep { Job: SiteJob.Retention } run && model is not null && _cross && product.Site(run.Site) is { } ran
                ? (await LastOwnSequence(product, ran), await LastOwnSequence(model, ran))
                : null;
            _modelBeforeRace = step is RaceStep && _cross && model is not null ? await WorldText(model) : null;
            _collectionBefore = step is RunJobStep { Job: SiteJob.ChunkCollection } collection && model is not null && _cross && product.Site(collection.Site) is { } collecting
                ? (collecting, await product.Observe.Derived(collecting), (await product.Observe.Removals(collecting)).Count,
                    await model.Observe.Derived(collecting), (await model.Observe.Removals(collecting)).Count)
                : null;
            var p = await Perform(product, step, coverage);
            await (_journalP?.Settle() ?? Task.CompletedTask);
            var m = model is null ? null : await Perform(model, step, modelCoverage);
            await (_journalM?.Settle() ?? Task.CompletedTask);
            if (p.Skipped is null)
            {
                report.StepsPerformed++;
            }
            else
            {
                report.StepsSkipped++;
            }

            if (Compare(Comparisons.Invariants))
            {
                // R1.6 of the review: a refused write shows no HLC, a stopped expunge included (Outcomes.cs). Each world alone, compared or not.
                CheckRefusedWithoutHlc(product, step.Id, p.Outcome);
                if (m is not null)
                {
                    CheckRefusedWithoutHlc(model!, step.Id, m.Outcome);
                }
            }

            // R1 of the review: the product's outcome of a race must be one the model can produce. Where the two
            // differ at the step's seed, the model's world is replayed to this step and the race run again under
            // other seeds until one gives the product's outcome; then both worlds are in the same state and the
            // history goes on compared. Where none does, that is a finding of its own kind and the history ends.
            if (_cross && model is not null && step is RaceStep race && p.Error is null && m!.Error is null
                && p.Outcome is RaceOutcome productRace && m.Outcome is RaceOutcome modelRace
                && RaceText(productRace, _pairing.Product) != RaceText(modelRace, _pairing.Model))
            {
                _searching.Start();
                var (found, tries, orders) = await SearchModelRace(race, productRace);
                _searching.Stop();
                report.RacesReplayed++;
                report.RaceSchedulesTried += tries;
                if (found is null)
                {
                    Add(new Finding("race", $"a race outcome the model did not produce in {tries} schedules ({orders})", step.Id,
                        $"product: {RaceText(productRace, _pairing.Product)}{Environment.NewLine}model at the step's seed: {RaceText(modelRace, _pairing.Model)}"));
                    _cross = false;
                    _stepCompared = false;
                    report.CrossStopped ??= $"step {step.Id} (a race outcome the model did not produce)";
                    if (options.Trace)
                    {
                        await TraceStep(step, p.Outcome, m.Outcome);
                    }

                    return false;
                }

                // Decision 147's round: the schedule found has the product's outcome and may still have another state, as where the first request of a pull is refused and not a later one. The
                // state is looked for below, as where the outcomes agree at the step's seed.
                m = new StepResult(found);
                if (Compare(Comparisons.Invariants))
                {
                    CheckRefusedWithoutHlc(model, step.Id, found);
                }
                modelCoverage.Clear();
                modelCoverage.Count("Step Race");
                CountOutcome(modelCoverage, found);
                if (options.Trace)
                {
                    report.Trace.AppendLine(CultureInfo.InvariantCulture, $"== step {step.Id}: the model's world replayed; its race run with seeds {string.Join(", ", _modelRaceSeeds[step.Id])} after {tries} schedule(s)");
                }
            }

            // Round eighteen, part seven (the lead's ruling on seed 1089): where the outcomes of a race agree and the state
            // compared after it differs at the step's seed, the race is treated as R1 treats a difference of outcome. Each
            // implementation yields at its own transactions, so one seed does not give the two worlds the same interleaving,
            // and a field that follows the interleaving (a head a responder reported) may differ while every outcome agrees.
            // The model's world is replayed to this step and the race run under other seeds, as many distinct orders of the
            // model's points as R1 tries (decision 148's round); the first whose outcome is the product's and whose state
            // compares with no difference becomes the model's world. Where none does, the history ends with a finding that
            // shows the difference met at the step's seed. Each candidate is compared in a trial that leaves no mark (pairing,
            // findings, excuses, coverage) unless it is taken; the comparison of the step below is then made once, against the
            // world taken. A difference of outcome that R1's text of the runs does not show (the outcome of one operation,
            // say) means the outcomes do not agree: the step's comparison reports it.
            if (_cross && model is not null && step is RaceStep stateRace && p.Error is null && m!.Error is null
                && p.Outcome is RaceOutcome productOutcome && m.Outcome is RaceOutcome
                && await TrialCompare(step, p, m, model) is { Count: > 0 } met
                && !met.Any(f => f.Signature.StartsWith("outcome differs", StringComparison.Ordinal)))
            {
                _searching.Start();
                var (found, tries, orders) = await SearchModelRaceState(stateRace, p, productOutcome, (RaceOutcome)m.Outcome!);
                _searching.Stop();
                report.RaceStatesReplayed++;
                report.RaceStateSchedulesTried += tries;
                if (found is null)
                {
                    Add(new Finding("race", $"a race state the model did not produce in {tries} schedules ({orders})", step.Id,
                        $"the outcomes agree; the state compared after the race at the step's seed differs:{Environment.NewLine}{string.Join(Environment.NewLine, met)}")
                    {
                        Product = [.. met.SelectMany(f => f.Product)],
                        Model = [.. met.SelectMany(f => f.Model)],
                    });
                    _cross = false;
                    _stepCompared = false;
                    report.CrossStopped ??= $"step {step.Id} (a race state the model did not produce)";
                    if (options.Trace)
                    {
                        await TraceStep(step, p.Outcome, m.Outcome);
                    }

                    return false;
                }

                report.RaceStatesSettled++;
                m = new StepResult(found);
                if (Compare(Comparisons.Invariants))
                {
                    CheckRefusedWithoutHlc(model, step.Id, found);
                }

                modelCoverage.Clear();
                modelCoverage.Count("Step Race");
                CountOutcome(modelCoverage, found);
                if (options.Trace)
                {
                    report.Trace.AppendLine(CultureInfo.InvariantCulture, $"== step {step.Id}: the race's state differed at the step's seed; the model's world replayed, its race run with seeds {string.Join(", ", _modelRaceSeeds[step.Id])} after {tries} schedule(s)");
                }
            }

            _done.Add(step);

            if (p.Error is { } pe)
            {
                Add(new Finding("exception", "product threw " + pe.GetType().Name, step.Id, $"{Describe(p.Action)}{Environment.NewLine}{pe}") { Message = pe.Message });
            }

            if (m?.Error is { } me)
            {
                Add(new Finding("exception", "model threw " + me.GetType().Name, step.Id, $"{Describe(m.Action)}{Environment.NewLine}{me}") { Message = me.Message });
            }

            if (p.Error is not null || m?.Error is not null)
            {
                if (options.Trace)
                {
                    // The step that threw is traced too, so that what the other side did there can be read; a world
                    // left part-way by its exception may not be observable, and then the trace says so.
                    try
                    {
                        await TraceStep(step, p.Outcome, m?.Outcome);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        report.Trace.AppendLine(CultureInfo.InvariantCulture, $"  (the step's trace stopped: {e.GetType().Name}: {e.Message})");
                    }
                }

                return false;
            }

            if (Compare(Comparisons.IncrementalAgainstRecomputed))
            {
                await CheckIncremental(product, step.Id);
                if (model is not null)
                {
                    await CheckIncremental(model, step.Id);
                }
            }

            if (Compare(Comparisons.Invariants))
            {
                await CheckInvariants(product, step, p, coverage);
                await CheckExpungeOrder(product, step, p);
                CheckRetention(product, step.Id, beforeP, p.Outcome, coverage);
                CheckPruning(product, step.Id, pruningP, p.Outcome, coverage);
                if (model is not null)
                {
                    await CheckInvariants(model, step, m!, modelCoverage);
                    await CheckExpungeOrder(model, step, m!);
                    CheckRetention(model, step.Id, beforeM, m!.Outcome, modelCoverage);
                    CheckPruning(model, step.Id, pruningM, m.Outcome, modelCoverage);
                }
            }

            CountOtherGeneration(otherP, p, coverage);
            if (m is not null)
            {
                CountOtherGeneration(otherM, m, modelCoverage);
            }

            await CountBuffers(product, coverage);
            if (model is not null)
            {
                await CountBuffers(model, modelCoverage);
            }

            NotePastPruned(step, product, p.Outcome, coverage);
            if (model is not null)
            {
                NotePastPruned(step, model, m!.Outcome, modelCoverage);
            }

            if (_cross && model is not null)
            {
                await PairExpunge(step, p, m!);
                await PairOutcomes(p, m!);
                await PairObservations();
                var before = report.Findings.Count;
                await CompareWorlds(step, p, m!);
                if (options.Parting is { } parting && parting.Step == step.Id)
                {
                    ExcuseParting(parting, before);
                }

                // R4 of the review: once what is benign by construction is left out, a conflict of the pairing is a
                // finding: the first pairing wins and a wrong one renames every later line. It is reported after the
                // step's comparisons, so that where the worlds differ at the step the difference comes first and the
                // conflict, which a difference of what each world wrote brings with it, after it.
                if (_pairing.ConflictCount > _conflictsSeen)
                {
                    Add(new Finding("pairing", "an identifier met where it was paired otherwise", step.Id,
                        string.Join(Environment.NewLine, _pairing.Conflicts.Skip(_conflictsSeen).Take(12))));
                    _conflictsSeen = _pairing.ConflictCount;
                }
            }

            if (options.Trace)
            {
                await TraceStep(step, p.Outcome, m?.Outcome);
            }

            if (options.Watch is { } watch && watch.TryGetValue(step.Id, out var fact))
            {
                // Ruling V3: what each world shows at the step a fixed history was built for.
                var facts = report.Facts.TryGetValue(step.Id, out var held) ? held : report.Facts[step.Id] = [];
                facts.Add("product: " + await fact(product, p));
                if (model is not null)
                {
                    facts.Add("model: " + await fact(model, m!));
                }
            }

            if (step is ConvergeStep)
            {
                // Ruling F7: each replay the convergence point pointed at an older instance of the peer.
                CountOlderPeerReplays(product, coverage);
                if (model is not null)
                {
                    CountOlderPeerReplays(model, modelCoverage);
                }

                if (Compare(Comparisons.SiteAgainstSite))
                {
                    await CompareSites(product, step.Id, coverage);
                    if (model is not null)
                    {
                        await CompareSites(model, step.Id, modelCoverage);
                    }
                }

                if (Compare(Comparisons.Invariants))
                {
                    await CheckAtRest(product, step.Id, coverage);
                    await CheckOwnStreamsAgree(product, step.Id);
                    if (model is not null)
                    {
                        await CheckAtRest(model, step.Id, modelCoverage);
                        await CheckOwnStreamsAgree(model, step.Id);
                    }
                }

                // P1A-0, part D: last, so that what another comparison finds at this step is reported first.
                if (Compare(Comparisons.Ledger))
                {
                    foreach (var finding in await product.Ledger!.Judge(step.Id, coverage))
                    {
                        Add(finding);
                    }

                    if (model is not null)
                    {
                        foreach (var finding in await model.Ledger!.Judge(step.Id, modelCoverage))
                        {
                            Add(finding);
                        }
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// K-4 (decisions 122 and 152): each registration again of the step past changes this site has pruned that its peer may lack. A number the history states that is not the
        /// harness's own count (<see cref="RegisteredAgain"/>) is a finding of the harness: one of the two is wrong, whatever either side takes.
        /// </summary>
        private void NotePastPruned(Step step, WorldRun world, object? outcome, Coverage coverage)
        {
            foreach (var asked in world.RegisteredPastPruned)
            {
                if (asked.Counted > 0)
                {
                    coverage.Count(step is ConvergeStep ? PastPrunedAtRestKey : PastPrunedKey);
                    if (step is RegisterPeerStep { PrunedOff: not (null or 0) } && outcome is WriteOutcome<PeerResult> { Refusal.PrunedChanges: > 0 })
                    {
                        coverage.Count(AnotherNumberRefusedKey);
                    }
                }

                if (asked.Stated is { } stated && stated != asked.Counted)
                {
                    Add(new Finding("invariant", $"{world.Implementation} a registration again states another number of pruned changes than the harness counts", step.Id,
                        string.Create(CultureInfo.InvariantCulture, $"stated {stated}, counted {asked.Counted}")));
                }

                if (asked.Unasked is { } unasked)
                {
                    Add(new Finding("invariant", $"{world.Implementation} a registration again without the number of pruned changes is not refused with the harness's count", step.Id, unasked));
                }

                if (world.Implementation == Implementation.Product)
                {
                    report.RegisteredPastPruned.Add(asked);
                }
            }

            world.RegisteredPastPruned.Clear();
            foreach (var wrong in world.WrongNumbers)
            {
                Add(new Finding("invariant", $"{world.Implementation} a registration again is answered by another number of pruned changes than the harness counts", step.Id, wrong));
            }

            world.WrongNumbers.Clear();
        }

        private static void CountOlderPeerReplays(WorldRun world, Coverage coverage)
        {
            for (var i = 0; i < world.OlderPeerReplays; i++)
            {
                coverage.Count("Convergence F7: a newest instance replayed from an older instance of its peer");
            }

            world.OlderPeerReplays = 0;
            coverage.Count(CurrentChosenOverAnOlderKey, world.CurrentChosenOverAnOlder);
            world.CurrentChosenOverAnOlder = 0;
            for (var i = 0; i < world.CurrentPulledBeforeAnOlder; i++)
            {
                coverage.Count(CurrentPulledBeforeAnOlderKey);
            }

            world.CurrentPulledBeforeAnOlder = 0;
            coverage.Count(CurrentBehindANewerPulledKey, world.CurrentBehindANewerPulled);
            world.CurrentBehindANewerPulled = 0;

            // Ruling F-10: each seed the convergence point exported from an instance of the other site other than its newest.
            for (var i = 0; i < world.SeedsFromOtherThanNewest; i++)
            {
                coverage.Count(SeedFromOtherThanNewestKey);
            }

            world.SeedsFromOtherThanNewest = 0;

            // Decision 49 (seed 100,477): each site that met pruned history left unseeded at a settle, the other site's chosen
            // exporter having adopted nothing or been refused by the pruned-history check.
            coverage.Count(PrunedLeftBesideUnadoptedKey, world.PrunedLeftBesideUnadopted);
            world.PrunedLeftBesideUnadopted = 0;
            coverage.Count(PrunedAtTheCurrentNotTheNewestKey, world.PrunedAtTheCurrentNotTheNewest);
            world.PrunedAtTheCurrentNotTheNewest = 0;
            coverage.Count(RestoredAgainWithoutCurrentKey, world.RestoredAgainWithoutCurrent);
            world.RestoredAgainWithoutCurrent = 0;
            coverage.Count(RestoredAgainBesideAnOlderGoneBackKey, world.RestoredAgainBesideAnOlderGoneBack);
            world.RestoredAgainBesideAnOlderGoneBack = 0;
            coverage.Count(RebootedAtTheTrueTimeKey, world.RebootedAtTheTrueTime);
            world.RebootedAtTheTrueTime = 0;
            coverage.Count(RebootedOnceOpenKey, world.RebootedOnceOpen);
            world.RebootedOnceOpen = 0;
            coverage.Count(SeededAgainWithoutCurrentKey, world.SeededAgainWithoutCurrent);
            coverage.Count(SeededAfterARestoreRetiredAgainKey, world.SeededAfterARestoreRetiredAgain);
            world.SeededAfterARestoreRetiredAgain = 0;
            world.SeededAgainWithoutCurrent = 0;
            coverage.Count(GoneBackBehindARetiredReplacedKey, world.GoneBackBehindARetiredReplaced);
            world.GoneBackBehindARetiredReplaced = 0;
            coverage.Count(GoneBackBeforeTheCurrentReplacedKey, world.GoneBackBeforeTheCurrentReplaced);
            world.GoneBackBeforeTheCurrentReplaced = 0;
            coverage.Count(LeftToRetiredPeerHolderGoneKey, world.LeftToRetiredPeerHolderGone);
            world.LeftToRetiredPeerHolderGone = 0;
            coverage.Count(IsolatedLeftBesideAnOlderPeerKey, world.IsolatedLeftBesideAnOlderPeer);
            world.IsolatedLeftBesideAnOlderPeer = 0;

            // Rulings F-13 and F-14: each wall clock put right at an instance in maintenance, and each explicit pull at a
            // site fenced as deregistered whose row for its peer is not enabled.
            for (var i = 0; i < world.PutRightsInMaintenance; i++)
            {
                coverage.Count(PutRightInMaintenanceKey);
            }

            for (var i = 0; i < world.FencedPullsWithPeerNotEnabled; i++)
            {
                coverage.Count(FencedWithPeerNotEnabledKey);
            }

            world.PutRightsInMaintenance = 0;
            world.FencedPullsWithPeerNotEnabled = 0;

            // P1A-0: each site gone back that the convergence point replaced by a seed, each registration again it made with
            // the purges a refusal gave, and each site gone back it found nothing to seed from.
            coverage.Count(GoneBackReplacedKey, world.GoneBackReplaced);
            coverage.Count(RegisteredAcknowledgingKey, world.RegisteredWithPurgesAcknowledged);
            coverage.Count(GoneBackLeftKey, world.GoneBackLeft);
            foreach (var beside in world.GoneBackLeftBeside)
            {
                coverage.Count(GoneBackLeftBesideKey + beside);
            }

            world.GoneBackLeftBeside.Clear();
            coverage.Count(RestoredAgainKey, world.RestoredAgainBesideGoneBack);
            coverage.Count(RestoredAgainBesideAnOlderPeerKey, world.RestoredAgainBesideAnOlderPeer);
            world.RestoredAgainBesideAnOlderPeer = 0;
            coverage.Count(RestoredAgainIsolatedKey, world.RestoredAgainIsolatedBesideGoneBack);
            world.RestoredAgainIsolatedBesideGoneBack = 0;
            coverage.Count(SeedLeftKey, world.SeedLeftBesideGoneBack);
            coverage.Count(GoneBackRestoredForASeedKey, world.GoneBackRestoredForASeed);
            world.GoneBackRestoredForASeed = 0;
            world.RestoredAgainBesideGoneBack = 0;
            world.SeedLeftBesideGoneBack = 0;
            world.GoneBackReplaced = 0;
            world.RegisteredWithPurgesAcknowledged = 0;
            world.GoneBackLeft = 0;
        }


        // ---- The pulls of another rule version (X-3, decision 163). Taken out by: decision 122, part B, step 2b. ----

        /// <summary>The rule version each instance ran when it was last looked at.</summary>
        private readonly Dictionary<SiteRef, RuleVersion> _ruleVersionSeen = [];

        /// <summary>The instances started on another rule version, each with the peers it has completed no pull from since that counts.</summary>
        private readonly Dictionary<SiteRef, HashSet<SiteId>> _sinceAnotherRuleVersion = [];

        /// <summary>The instances whose mode, on either side, has them treat no peer as current.</summary>
        private readonly HashSet<SiteRef> _treatsNoPeerAsCurrent = [];

        /// <summary>The rule version and the peers above as they were at each backup, for a state that is put back: "the two belong together".</summary>
        private readonly Dictionary<string, (SiteRef Site, RuleVersion Under, HashSet<SiteId>? Since)> _ruleVersionOfBackup = new(StringComparer.Ordinal);

        /// <summary>
        /// Follows, from the steps and from what the product says it runs, at which instances the last pull may have been answered under another rule version than the one they run. An entry ends
        /// with the next completed pull from the peer, by the step's own outcome and whatever the model shows then: from there on the two sides owe each other nothing, and a peer that the model
        /// does not show as current for another reason (a change that waits, heads not reached) is a difference. A step that changes a build changes it before it pulls, so its pulls end the entry
        /// that it makes. A pull that an older instance of the peer answered is none from the peer (X-3).
        /// </summary>
        private async Task FollowRuleVersions(Step step, object? outcome, SiteRef site, ReplicationState ofTheProduct, ReplicationState ofTheModel)
        {
            var runs = ofTheProduct.Rules.Current;
            var another = _ruleVersionSeen.TryGetValue(site, out var seen) && seen != runs;
            if (step is PutBackStep put && _ruleVersionOfBackup.TryGetValue(put.Backup, out var backup) && backup.Site == site)
            {
                another = backup.Under != runs;
                _sinceAnotherRuleVersion.Remove(site);
                if (backup.Since is { } since)
                {
                    _sinceAnotherRuleVersion[site] = [.. since];
                }
            }

            _ruleVersionSeen[site] = runs;
            _treatsNoPeerAsCurrent.Remove(site);
            if (new[] { ofTheProduct.Mode, ofTheModel.Mode }.Any(m => m is SiteMode.GoneBack or SiteMode.Maintenance or SiteMode.OpenIsolated))
            {
                _treatsNoPeerAsCurrent.Add(site);
            }

            if (another)
            {
                _sinceAnotherRuleVersion[site] = [.. ofTheModel.Peers.Select(p => p.Peer)];
            }

            if (_sinceAnotherRuleVersion.TryGetValue(site, out var waiting))
            {
                waiting.ExceptWith(ofTheModel.Peers.Where(p => p.IsCurrent).Select(p => p.Peer));
                foreach (var pull in PullsOf(outcome).Where(d => d.Puller == site && d.Result == ExchangeResult.Completed))
                {
                    // X-3: a pull counts only if the peer's current incarnation answered it. One that an instance known to be an older one answered is no pull from the peer, and the last one is still the
                    // one before the start.
                    var responder = await product.Observe.Replication(pull.Responder);
                    if (ofTheProduct.Incarnations.FirstOrDefault(i => i.Site == responder.Site && i.IsCurrent) is not { } known || known.Incarnation == responder.CurrentIncarnation)
                    {
                        waiting.Remove(responder.Site);
                    }
                }

                if (waiting.Count == 0)
                {
                    _sinceAnotherRuleVersion.Remove(site);
                }
            }

            if (step is TakeBackupStep take && product.Site(take.Site) == site)
            {
                _ruleVersionOfBackup[take.Sym] = (site, runs, _sinceAnotherRuleVersion.TryGetValue(site, out var held) ? [.. held] : null);
            }
        }

        /// <summary>Every pull that a step's outcome tells of: its own, a settling's, a race's and a convergence point's.</summary>
        private static IEnumerable<DeliveryReport> PullsOf(object? outcome) => outcome switch
        {
            DeliveryReport one => [one],
            ValueList<DeliveryReport> many => many,
            RaceOutcome race => race.Runs.SelectMany(r => PullsOf(r.First).Concat(PullsOf(r.Second))),
            ConvergeOutcome converge => converge.Outcomes.SelectMany(PullsOf),
            _ => [],
        };

        /// <summary>
        /// Whether a pull answered under another rule version is what may part the two sides at this instance: it has completed none since, and no other rule decides what it shows of its peer. An
        /// instance that has gone back, is in maintenance or is open isolated treats no peer as current whatever it has pulled (X-3, I-10), and both sides owe that.
        /// </summary>
        private bool OwesAPullUnderItsRuleVersion(SiteRef site) => _sinceAnotherRuleVersion.ContainsKey(site) && !_treatsNoPeerAsCurrent.Contains(site);

        /// <summary>Takes back what the step's comparison found from <paramref name="first"/> on where it is the parting and nothing else. The comparison stays stopped.</summary>
        private void ExcuseParting(Parting parting, int first)
        {
            var found = report.Findings.Skip(first).ToList();
            if (found.Count == 0 || found.Any(f => f.Comparison != "product-model")
                || !found.SelectMany(f => f.Product).SequenceEqual(parting.Product) || !found.SelectMany(f => f.Model).SequenceEqual(parting.Model))
            {
                return;
            }

            report.Findings.RemoveRange(first, found.Count);
            report.Excused[parting.Name] = parting.Product.Length + parting.Model.Length;
            report.CrossStopped = string.Create(CultureInfo.InvariantCulture, $"step {parting.Step} ({parting.Name})");
        }

        /// <summary>The differing lines of product and model left once every known disagreement has done what it covers.</summary>
        private (List<string> Product, List<string> Model) Excuse(int step, List<string> product, List<string> model, SiteRef? site = null)
        {
            if (product.Count == 0 && model.Count == 0)
            {
                return (product, model);
            }

            var owes = site is { } at && OwesAPullUnderItsRuleVersion(at);
            var (p, m, excused) = KnownDisagreement.Apply([.. options.Excuses.Where(e => (!e.OnlySinceAnotherRuleVersion || owes) && (e.Only is not { } only || only == new Place(step, site)))], product, model);
            foreach (var (name, count) in excused)
            {
                report.Excused[name] = report.Excused.GetValueOrDefault(name) + count;
            }

            return (p, m);
        }

        private async Task TraceStep(Step step, object? productOutcome, object? modelOutcome)
        {
            report.Trace.AppendLine(CultureInfo.InvariantCulture, $"== step {step.Id}: {Reducer.Literal(step)}");
            report.Trace.AppendLine("  product outcome: " + string.Join(" | ", OutcomeLines(productOutcome, _pairing.Product, full: true)));
            report.Trace.AppendLine("  model outcome: " + string.Join(" | ", OutcomeLines(modelOutcome, _pairing.Model, full: true)));
            foreach (var (journal, name, names) in new[] { (_journalP, "product", _pairing.Product), (_journalM, "model", _pairing.Model) })
            {
                // What each transaction of the step recorded, in the order committed (round thirteen).
                foreach (var line in journal?.Take(names) ?? [])
                {
                    report.Trace.AppendLine(CultureInfo.InvariantCulture, $"  {name} {line}");
                }
            }

            foreach (var (world, names) in new[] { (product, _pairing.Product), (model, _pairing.Model) })
            {
                if (world is null)
                {
                    continue;
                }

                foreach (var site in world.Sim.Sites)
                {
                    var r = await world.Observe.Replication(site);
                    var alerts = (await world.Observe.Report(site)).Alerts.Where(a => a.IsActive);
                    report.Trace.AppendLine(CultureInfo.InvariantCulture, $"  {world.Implementation} {site}: mode {r.Mode}, LastHlc {Canon.Render(r.LastHlc, names)}, cursors {Canon.Render(r.Cursors, names)}");
                    report.Trace.AppendLine(CultureInfo.InvariantCulture, $"    incarnations {Canon.Render(r.Incarnations, names)}");
                    report.Trace.AppendLine(CultureInfo.InvariantCulture, $"    restore {r.RestoreStep}, high-water mark {Canon.Render(r.HighWaterMark, names)}, read-only {r.ReadOnly}, buffer {Canon.Render(r.Buffer, names)}");
                    report.Trace.AppendLine(CultureInfo.InvariantCulture, $"    peers {Canon.Render(r.Peers, names)}");
                    report.Trace.AppendLine(CultureInfo.InvariantCulture, $"    alerts {Canon.Render(alerts.ToList(), names)}");
                    report.Trace.AppendLine(CultureInfo.InvariantCulture, $"    clocks {r.Clocks}");
                    if (r.Mode != SiteMode.Stopped)
                    {
                        // What the change log holds of each stream, and the record of removals (round twelve: n61).
                        var held = (await world.Observe.Log(site)).Changes.GroupBy(c => c.Envelope.Coordinates.Stream)
                            .Select(g => $"{Canon.Render(g.Key, names)} {g.Min(c => c.Envelope.Coordinates.Sequence.Value)}..{g.Max(c => c.Envelope.Coordinates.Sequence.Value)} ({g.Count()})");
                        report.Trace.AppendLine(CultureInfo.InvariantCulture, $"    log {string.Join(", ", held)}");
                        report.Trace.AppendLine(CultureInfo.InvariantCulture, $"    removals {Canon.Render(await world.Observe.Removals(site), names)}");
                    }

                    if (Environment.GetEnvironmentVariable("ALEXANDRIA_FUZZ_TRACE_TYPE") is { Length: > 0 } type)
                    {
                        // Raw identifiers: the order of two site ids decides a tie of two HLCs (T-3, N-2).
                        report.Trace.AppendLine(CultureInfo.InvariantCulture, $"    site {r.Site}");
                        var registers = (await world.Observe.State(site)).Registers;
                        foreach (var policy in registers.ProjectModelPolicies)
                        {
                            report.Trace.AppendLine(CultureInfo.InvariantCulture, $"    policy row {policy.Key}: restricted {policy.Value.IsRestricted}, default profile {policy.Value.DefaultProfile}");
                        }

                        foreach (var row in (await world.Observe.Log(site)).Changes.Where(l => l.Envelope.Type.ToString()!.Contains(type, StringComparison.Ordinal)))
                        {
                            report.Trace.AppendLine(CultureInfo.InvariantCulture, $"    log {row.Envelope.Coordinates} {row.Envelope.Hlc} {row.Envelope.Operation} entity {row.Envelope.EntityId} disposition {row.Disposition} payload {row.Envelope.Payload}");
                        }
                    }
                }
            }
        }

        private void Add(Finding finding)
        {
            report.Findings.Add(finding);
            if (finding.Comparison == "product-model" && _cross)
            {
                // The worlds differ from here on; what follows would repeat the first difference.
                _cross = false;
                report.CrossStopped ??= $"step {finding.Step} (first disagreement)";
            }
        }

        /// <summary>
        /// The shapes of restores the fixed seeds must hold (round six): each mode with and without replacing
        /// the instance, backups of several ages, and the retention jobs run after a restore or a seed.
        /// </summary>
        private async Task CountRestoreShapes(WorldRun world, Step step, object? outcome, Coverage coverage)
        {
            switch (step)
            {
                case TakeBackupStep take when world.Site(take.Site) is { } site && await world.IsRunning(site):
                    var takenFrom = await world.Observe.Replication(site);
                    _backupTaken[(world.Implementation, take.Sym)] = takenFrom.Clocks.WallClock;
                    if (NoIncarnation(world, site, takenFrom))
                    {
                        _e11Backups.Add((world.Implementation, take.Sym));
                    }

                    break;
                case RestoreBackupStep restore when Accepted(outcome):
                    coverage.Count($"Restore mode {(restore.Rejoin ? "rejoining" : "isolated")}, {(restore.Stop ? "stopped before the replay" : "through")}, {(restore.Replace ? "replacing" : "beside")}");
                    if (_backupTaken.TryGetValue((world.Implementation, restore.Backup), out var taken)
                        && world.BackupSite(restore.Backup) is { } name && world.Site(name) is { } restored && await world.IsRunning(restored))
                    {
                        var age = (await world.Observe.Replication(restored)).Clocks.WallClock - taken;
                        coverage.Count("Restore of a backup aged " + (age < TimeSpan.FromDays(1) ? "under a day" : age < TimeSpan.FromDays(90) ? "a day to 90 days" : "over 90 days"));
                    }

                    if (_e11Backups.Contains((world.Implementation, restore.Backup)) && world.BackupSite(restore.Backup) is { } from && world.Site(from) is { } fromBackup)
                    {
                        _e11Descendants.Add((world.Implementation, fromBackup));
                    }

                    _restored.Add(world.Implementation);
                    break;
                case SeedSiteStep:
                    _restored.Add(world.Implementation);
                    break;
                case CompleteRestoreStep complete when outcome is RestoreReport { Step: RestoreStep.Replaying } && world.Site(complete.Site) is { } completed
                    && await world.IsRunning(completed):
                    {
                        var state = await world.Observe.Replication(completed);
                        if (state.HighWaterMark.Count == 0)
                        {
                            foreach (var other in world.Sim.Sites.Where(s => s.Name != completed.Name))
                            {
                                if (await Answers(world, other) && OlderOnceMerged(state, await world.Observe.Replication(other)))
                                {
                                    coverage.Count(WaitingForThePeersCurrentKey);
                                    break;
                                }
                            }
                        }

                        break;
                    }
                case RunJobStep { Job: SiteJob.Retention or SiteJob.ChangeLogPruning } job when _restored.Contains(world.Implementation):
                    coverage.Count($"Job {job.Job} after a restore or a seed");
                    break;
            }
        }

        /// <summary>
        /// R6 of the review: a restore's mode counts where the restore was accepted, that is where its report carries
        /// no refusal, or where the state machine moved and stopped later (pruned history, or replaying with an
        /// adoption refused); a restore whose command was refused (invalid, not adopted, in maintenance) shows the
        /// step the instance already stood at and does not count.
        /// </summary>
        private static bool Accepted(object? outcome) =>
            outcome is RestoreReport { Refusal: null } or RestoreReport { Step: RestoreStep.PrunedHistory or RestoreStep.Replaying };

        private readonly Dictionary<(Implementation, string), DateTimeOffset> _backupTaken = [];

        /// <summary>
        /// Round eighteen, part ten (the lead's E11 item): the backups taken of an instance under exclusion E11, the instances
        /// restored from them, the instances E11 applied to, and those since compared in full (each counted once as
        /// <see cref="E11Left"/>).
        /// </summary>
        private readonly HashSet<(Implementation, string)> _e11Backups = [];
        private readonly HashSet<(Implementation, SiteRef)> _e11Descendants = [];
        private readonly HashSet<SiteRef> _e11Seen = [];
        private readonly HashSet<SiteRef> _e11Left = [];
        private readonly HashSet<Implementation> _restored = [];

        private static string Describe(SimulationAction? action) => action is null ? "(no action)" : Canon.Render(action, Names.Identity);

        // ---- Performing -------------------------------------------------------------------------

        private async Task<StepResult> Perform(WorldRun world, Step step, Coverage coverage)
        {
            var adoptionsAtAStart = world.AdoptionsAtAStart;
            var pending = await MarkPending(world, step);
            var before = await PullerBefore(world, step);
            StepResult result;
            try
            {
                result = step switch
                {
                    RaceStep race => await Race(world, race),
                    ConvergeStep => await Converge(world, step.Id),
                    _ => await world.Execute(step),
                };
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                result = new StepResult(null) { Error = e };
            }

            if (result.Skipped is null && result.Error is null)
            {
                // R6 of the review: a step counts once performed, not once drawn.
                coverage.Count("Step " + step.GetType().Name.Replace("Step", string.Empty, StringComparison.Ordinal));
                await CountRestoreShapes(world, step, result.Outcome, coverage);
                coverage.Fields(step, result.Outcome);
                await CarryTies(world, step, result.Outcome);
                NoteForgedCoordinates(world, result);
                await CountSecondWrite(world, result, coverage);
                await CountFormsReceived(world, result, coverage);
                await CountAnswerers(world, result, pending, coverage);
                await CountStoppedAndOlder(world, result, before, coverage);
            }

            if (result.Skipped is not null)
            {
                coverage.Count("Skipped steps");
                if (result.Skipped.Contains("F63", StringComparison.Ordinal))
                {
                    coverage.Count("Excluded F63: two restores would wait on each other");
                }
                else if (result.Skipped.Contains("F73", StringComparison.Ordinal))
                {
                    coverage.Count("Excluded F73: a rejoining restore whose only peer waits to be seeded");
                }
                else if (result.Skipped.Contains("F104", StringComparison.Ordinal))
                {
                    coverage.Count("Excluded F104: embeddings for a source that is not embeddable");
                }
                else if (result.Skipped.Contains("F105", StringComparison.Ordinal))
                {
                    coverage.Count("Excluded F105: an exchange or completion of an instance with no incarnation");
                }
            }

            CountOutcome(coverage, result.Outcome);

            // Round twenty (seed 4546, decision 83): each instance a start of the service adopted at this step.
            if (world.AdoptionsAtAStart > adoptionsAtAStart)
            {
                coverage.Count(AdoptedAtAStartKey, world.AdoptionsAtAStart - adoptionsAtAStart);
            }

            return result;
        }

        /// <summary>
        /// X-7 (decision 144): a second write that was rejected, by what it was forged from. The harness takes a whole copy where an instance has one. A message of which
        /// only the redacted form is left gives a second write with no text, which shows nothing of what a purge does to a second write: it counts for R-5 alone.
        /// </summary>
        private async Task CountSecondWrite(WorldRun world, StepResult result, Coverage coverage)
        {
            if (result is not { Action: DeliverForged { Forgery: Forgery.SecondWrite } forged, Outcome: DeliveryReport { Delivered: [{ Disposition: { Kind: DispositionKind.Rejected } } written, ..] } })
            {
                return;
            }

            var copies = new List<StoredChange>();
            foreach (var site in world.Sim.Sites)
            {
                copies.AddRange((await world.Observe.Log(site)).Changes.Where(c => c.Envelope.Id == forged.Original.Id));
            }

            if (copies.Count == 0 || copies[0].Envelope.EntityType != EntityKind.Message)
            {
                coverage.Count(SecondWriteOfOtherHistory);
            }
            else if (copies.Any(c => c.Form == StoredForm.Whole))
            {
                coverage.Count(SecondWriteOfAWholeMessage);
                _writtenAgainWhole.Add((world.Implementation, written.Change.Id));
            }
            else
            {
                coverage.Count(SecondWriteOfAMessageWithoutItsText);
            }
        }

        /// <summary>
        /// X-5, X-7 (decision 145): what one delivery brought of messages in a form that a purge elsewhere gave them: a redacted second creation, rejected, and a creation whose
        /// quoted text is blank while the site's log still calls it whole. A blank inside a settle or a convergence is not looked for.
        /// </summary>
        private static async Task CountFormsReceived(WorldRun world, StepResult result, Coverage coverage)
        {
            if (result.Outcome is not DeliveryReport delivery || !delivery.Delivered.Any(IsMessageCreation))
            {
                return;
            }

            var log = (await world.Observe.Log(delivery.Puller)).Changes.ToDictionary(c => c.Envelope.Id);
            var messages = (await world.Observe.State(delivery.Puller)).Registers.Messages;
            foreach (var delivered in delivery.Delivered.Where(IsMessageCreation))
            {
                if (!log.TryGetValue(delivered.Change.Id, out var stored))
                {
                    continue;
                }

                var held = messages.GetValueOrDefault(stored.Envelope.EntityId);
                if (delivered.Disposition == ChangeDisposition.Rejected(RejectionReason.Fault) && stored.Form == StoredForm.Redacted)
                {
                    coverage.Count(held is { IsRedacted: false } ? RedactedSecondCreationOfAWholeMessage : RedactedSecondCreationOfAnother);
                }
                else if (delivered.Disposition is { Kind: DispositionKind.Applied } && stored.Form == StoredForm.Whole && held is { IsRedacted: false } && held.Citations.Any(c => c.QuotedText.Length == 0))
                {
                    coverage.Count(BlankBeforeThePurge);
                }
            }
        }

        private static bool IsMessageCreation(DeliveredChange change) => change.Type.Entity == EntityKind.Message && change.Type.Operation == OperationKind.Create;

        /// <summary>Whether the mark of the instance a completion or an enabling is of is pending before it; null for any other step.</summary>
        private static async Task<bool?> MarkPending(WorldRun world, Step step) =>
            (step switch { CompleteRestoreStep s => s.Site, EnableReplicationStep s => s.Site, _ => null }) is { } name && world.Site(name) is { } site
                ? (await world.Observe.Replication(site)).HighWaterMark.Count == 0 : null;

        private readonly Dictionary<(Implementation, SiteRef), (SiteRef Responder, bool Enabling)> _markFrom = [];

        /// <summary>
        /// C-192 (decision 145): which instance of the peer gave a restore its mark, and an older one that answers a pull of the restore after it, while it replays. The one that
        /// answers a call is the latest of the peer's instances that runs, is open and has a link up, as the engine chooses it.
        /// </summary>
        private async Task CountAnswerers(WorldRun world, StepResult result, bool? pending, Coverage coverage)
        {
            if (result is { Action: CompleteRestore or EnableReplication, Outcome: RestoreReport { Step: RestoreStep.Adopted or RestoreStep.Replaying } } && pending == true)
            {
                var enabling = result.Action as EnableReplication;
                var site = enabling?.Site ?? ((CompleteRestore)result.Action).Site;
                if ((await world.Observe.Replication(site)).HighWaterMark.Count > 0 && await LatestThatAnswers(world, site) is { } responder)
                {
                    _markFrom[(world.Implementation, site)] = (responder, enabling is not null);
                }
            }
            else if (result is { Action: Pull, Outcome: DeliveryReport { Result: ExchangeResult.Completed } pulled }
                && _markFrom.Remove((world.Implementation, pulled.Puller), out var mark) && pulled.Responder.Instance < mark.Responder.Instance)
            {
                coverage.Count(mark.Enabling ? OlderPeerAfterAnEnabling : OlderPeerAfterACompletion);
            }
        }

        private static async Task<SiteRef?> LatestThatAnswers(WorldRun world, SiteRef site)
        {
            foreach (var other in world.Sim.Sites.Where(s => s.Name != site.Name).OrderByDescending(s => s.Instance))
            {
                if ((await world.Observe.Replication(other)).Mode is SiteMode.Open or SiteMode.OpenDegraded)
                {
                    return other;
                }
            }

            return null;
        }

        private readonly HashSet<(Implementation, ChangeId)> _writtenAgainWhole = [];
        private readonly HashSet<(SiteRef, ChangeId, StoredForm)> _writtenAgainAndPurged = [];

        /// <summary>X-5, X-7: a second write of a message, forged from a whole copy, that the product's log holds without the text a purge has taken out; once an instance and form.</summary>
        private void CountPurgedSecondWrites(SiteRef site, ChangeLogState log)
        {
            foreach (var stored in log.Changes)
            {
                if (stored.Form is StoredForm.Redacted or StoredForm.QuotedTextBlanked && _writtenAgainWhole.Contains((Implementation.Product, stored.Envelope.Id))
                    && _writtenAgainAndPurged.Add((site, stored.Envelope.Id, stored.Form)))
                {
                    report.Coverage.Count(stored.Form == StoredForm.Redacted ? SecondWriteRedacted : SecondWriteBlanked);
                }
            }
        }

        private static void CountOutcome(Coverage coverage, object? outcome)
        {
            coverage.Outcome(outcome);
            if (outcome is RaceOutcome or ConvergeOutcome)
            {
                foreach (var inner in Inner(outcome))
                {
                    coverage.Outcome(inner);
                }
            }
        }

        private static RaceOutcome WithoutSchedules(RaceOutcome race) =>
            new(new ValueList<RaceOutcomeRun>(race.Runs.Select(r => r with { Schedule = "-" })));

        /// <summary>A race's outcomes as one text, for the search of R1: identifiers the step minted print as unpaired.</summary>
        private static string RaceText(RaceOutcome race, Names names) =>
            string.Join(" | ", race.Runs.Select(r => RunText(r, names)));

        /// <summary>
        /// One repetition's two outcomes as one text, for the search of R1: the lines as a multiset, places dropped,
        /// since the purges of an expunge of several entities follow identifiers each world mints as its own (X-4,
        /// finding 112). The comparison that follows, once the identifiers are paired, holds the order.
        /// </summary>
        private static string RunText(RaceOutcomeRun run, Names names) =>
            string.Join(" ; ", Marked(names, () => Canon.Lines(run.First, names, "first").Concat(Canon.Lines(run.Second, names, "second")).ToList())
                .Select(l => Place().Replace(l, "[]")).Where(l => !l.Contains(" order = ", StringComparison.Ordinal)).Order(StringComparer.Ordinal));

        /// <summary>Lines rendered with every unpaired identifier as an ordinal of this rendering (R4; round eighteen, part nine: <see cref="Canon.Marked"/>).</summary>
        private static List<string> Marked(Names names, Func<List<string>> render) => Canon.Marked(names, render);

        [System.Text.RegularExpressions.GeneratedRegex(@"\[\d+\]")]
        private static partial System.Text.RegularExpressions.Regex Place();

        /// <summary>
        /// R1 of the review: the model's world replayed from the start to this race step (every earlier race with the
        /// seeds it ran with), then each repetition of the race run alone under a seed, the step's own first and then
        /// others derived from it, until its outcome is the product's for that repetition. On success the replayed
        /// world replaces the model's and the outcome is returned; otherwise null. The second value is the number of
        /// schedules tried; the third says, for the last repetition searched, how many distinct orders of the model's
        /// points were tried and whether that was all of them (round eighteen, part nine).
        /// </summary>
        private async Task<(RaceOutcome? Outcome, int Tries, string Orders)> SearchModelRace(RaceStep race, RaceOutcome productRace)
        {
            var chosen = new List<ulong>();
            var runs = new List<RaceOutcomeRun>();
            WorldRun? world = null;
            var tries = 0;
            var orders = string.Empty;
            try
            {
                for (var repetition = 0; repetition < productRace.Runs.Count; repetition++)
                {
                    var wanted = RunText(productRace.Runs[repetition], _pairing.Product);
                    var found = false;

                    // Round eighteen, part nine (seed 1233): the orders of the model's points tried once each.
                    var tried = new RaceOrders(OutOfTime);
                    foreach (var candidate in RaceSeeds(race, repetition))
                    {
                        if (!tried.GoesOn)
                        {
                            break;
                        }

                        if (!tried.Wants(candidate))
                        {
                            continue;
                        }

                        tries++;
                        if (world is null)
                        {
                            world = await ReplayModel();
                            if (chosen.Count > 0)
                            {
                                await Race(world, race, chosen, record: false);
                            }
                        }

                        var outcome = await Race(world, race, [candidate], record: false);
                        if (options.Trace && outcome.Outcome is RaceOutcome ran)
                        {
                            report.Trace.AppendLine(CultureInfo.InvariantCulture, $"  model repetition {repetition} with seed {candidate}, schedule {ran.Runs[0].Schedule}: {RunText(ran.Runs[0], _pairing.Model)}");
                        }

                        if (outcome.Outcome is RaceOutcome { Runs.Count: 1 } first)
                        {
                            tried.Ran([candidate], first.Runs[0].Schedule);
                        }
                        else
                        {
                            tried.Lost();
                        }

                        if (outcome.Outcome is RaceOutcome { Runs.Count: 1 } one && one.Runs[0] is var run && RunText(run, _pairing.Model) == wanted)
                        {
                            chosen.Add(candidate);
                            runs.Add(run);
                            found = true;
                            break;
                        }

                        await world.DisposeAsync();
                        world = null;
                    }

                    orders = tried.ToString();
                    if (!found)
                    {
                        return (null, tries, orders);
                    }
                }

                world!.Record(race.First, runs[^1].First);
                world.Record(race.Second, runs[^1].Second);
                _modelRaceSeeds[race.Id] = [.. chosen];
                var replaced = model!;
                model = world;
                world = null;
                await replaced.DisposeAsync();
                if (options.Trace)
                {
                    _journalM = TransactionJournal.Attach(model);
                    await (_journalM?.Settle() ?? Task.CompletedTask);
                }

                return (new RaceOutcome(new ValueList<RaceOutcomeRun>(runs)), tries, orders);
            }
            finally
            {
                if (world is not null)
                {
                    await world.DisposeAsync();
                }
            }
        }

        /// <summary>
        /// Round eighteen, part seven: the comparison of the step (the pairing it learns, the outcome, and what every
        /// instance holds and says) made against <paramref name="world"/> as the model's, in a trial that leaves no lasting
        /// mark: it pairs into a copy of the pairing, and the findings, excuses, coverage and the state of the comparison
        /// it touched are put back as they were. Returns the differences it met: the comparison of product and model's
        /// findings, and a conflict of the pairing as the step's comparison would report one.
        /// </summary>
        private async Task<List<Finding>> TrialCompare(Step step, StepResult p, StepResult m, WorldRun world)
        {
            var pairing = _pairing;
            var modelWas = model;
            var findings = report.Findings.Count;
            var excused = new Dictionary<string, int>(report.Excused);
            var coverage = new Coverage();
            coverage.Add(report.Coverage);
            var cross = _cross;
            var stopped = report.CrossStopped;
            var seen = _conflictsSeen;
            _pairing = pairing.Copy();
            model = world;
            try
            {
                await PairExpunge(step, p, m);
                await PairOutcomes(p, m);
                await PairObservations();
                await CompareWorlds(step, p, m);
                var met = report.Findings.Skip(findings).Where(f => f.Comparison == "product-model").ToList();
                if (_pairing.ConflictCount > seen)
                {
                    met.Add(new Finding("pairing", "an identifier met where it was paired otherwise", step.Id,
                        string.Join(Environment.NewLine, _pairing.Conflicts.Skip(seen).Take(12))));
                }

                return met;
            }
            finally
            {
                report.Findings.RemoveRange(findings, report.Findings.Count - findings);
                report.Excused.Clear();
                foreach (var (name, count) in excused)
                {
                    report.Excused[name] = count;
                }

                report.Coverage.Clear();
                report.Coverage.Add(coverage);
                _cross = cross;
                report.CrossStopped = stopped;
                _conflictsSeen = seen;
                _pairing = pairing;
                model = modelWas;
            }
        }

        /// <summary>
        /// Round eighteen, part seven: for a race whose outcomes agreed at the step's seed and whose state differed, the
        /// model's world replayed to this step and the race run again under other seeds, every repetition
        /// under the n-th seed R1 would try for it (<see cref="RaceSeeds"/>, the step's own being the 0th), until one gives
        /// the product's outcome and a state the trial comparison finds no difference in. That world then replaces the
        /// model's and its outcome is returned; otherwise null. The second value is the number of schedules tried, and the third
        /// says how many distinct orders those were and of how many: since decision 148's round the orders are tried as R1 tries
        /// them (<see cref="RaceOrders"/>), where up to 24 seeds were tried whatever orders they gave. <paramref name="modelRace"/>
        /// is the race of the model's world as it stands, whose schedule has been seen to have another state.
        /// </summary>
        private async Task<(RaceOutcome? Outcome, int Tries, string Orders)> SearchModelRaceState(RaceStep race, StepResult p, RaceOutcome productRace, RaceOutcome modelRace)
        {
            var wanted = RaceText(productRace, _pairing.Product);
            var tries = 0;
            var orders = new RaceOrders(OutOfTime);
            orders.Ran(_modelRaceSeeds.GetValueOrDefault(race.Id) ?? [.. Enumerable.Range(0, modelRace.Runs.Count).Select(r => RaceSeeds(race, r).First())], [.. modelRace.Runs.Select(r => r.Schedule)]);
            var others = Enumerable.Range(0, productRace.Runs.Count).Select(r => RaceSeeds(race, r).GetEnumerator()).ToArray();
            while (orders.GoesOn)
            {
                ulong[] seeds = [.. others.Select(o => o.MoveNext() ? o.Current : throw new InvalidOperationException("The seeds of a race do not end."))];
                if (!orders.Wants(seeds))
                {
                    continue;
                }

                tries++;
                WorldRun? world = await ReplayModel();
                try
                {
                    var result = await Race(world, race, seeds);
                    if (result.Outcome is not RaceOutcome tried)
                    {
                        orders.Lost();
                        continue;
                    }

                    orders.Ran(seeds, [.. tried.Runs.Select(r => r.Schedule)]);
                    var same = RaceText(tried, _pairing.Model) == wanted;
                    var differences = same ? await TrialCompare(race, p, result, world) : [];
                    if (options.Trace)
                    {
                        var verdict = !same ? "another outcome"
                            : differences.Count == 0 ? "the product's outcome and state"
                            : "the product's outcome; the state differs at " + string.Join("; ", differences.Select(f => f.Signature));
                        report.Trace.AppendLine(CultureInfo.InvariantCulture, $"  model race with seeds {string.Join(", ", seeds)}, schedules {string.Join(" / ", tried.Runs.Select(r => r.Schedule))}: {verdict}");
                    }

                    if (same && differences.Count == 0)
                    {
                        _modelRaceSeeds[race.Id] = seeds;
                        var replaced = model!;
                        model = world;
                        world = null;
                        await replaced.DisposeAsync();
                        if (options.Trace)
                        {
                            _journalM = TransactionJournal.Attach(model);
                            await (_journalM?.Settle() ?? Task.CompletedTask);
                        }

                        return (tried, tries, orders.ToString());
                    }
                }
                finally
                {
                    if (world is not null)
                    {
                        await world.DisposeAsync();
                    }
                }
            }

            return (null, tries, orders.ToString());
        }

        private string? _modelBeforeRace;

        /// <summary>Every instance's log and replication state with raw identifiers: what a replay must reproduce.</summary>
        private static async Task<string> WorldText(WorldRun world)
        {
            var text = new StringBuilder();
            foreach (var site in world.Sim.Sites.OrderBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.Instance))
            {
                text.Append(site).Append(' ').Append(Canon.Render(await world.Observe.Replication(site), Names.Identity));
                if (await world.IsRunning(site))
                {
                    text.Append(Canon.Render(await world.Observe.Log(site), Names.Identity));
                }

                text.AppendLine();
            }

            return text.ToString();
        }

        private bool OutOfTime() => _searching.Elapsed.TotalSeconds >= SearchSeconds;

        /// <summary>The seeds tried for one repetition of a race: the one the step gives it, then others derived from the step's.</summary>
        private static IEnumerable<ulong> RaceSeeds(RaceStep race, int repetition)
        {
            var own = (ulong)race.Seed;
            for (var i = 0; i < repetition; i++)
            {
                own = Alexandria.Simulation.Engine.SeededRandom.Following(own);
            }

            yield return own;
            for (var n = 1L; ; n++)
            {
                yield return Alexandria.Simulation.Engine.SeededRandom.Derive(own, "fuzz race replay", n);
            }
        }

        /// <summary>
        /// The model's world built afresh and taken through every step run so far, each race with the seeds its
        /// repetitions ran with. Both implementations are deterministic for a history (the review found it so);
        /// the replay is checked against the world it replaces, and a replay that differs fails the run.
        /// </summary>
        private async Task<WorldRun> ReplayModel()
        {
            var world = await WorldRun.Create(Implementation.Model, report.History, options.Plant, Compare(Comparisons.Ledger));
            try
            {
                foreach (var step in _done)
                {
                    var result = step switch
                    {
                        RaceStep race => await Race(world, race, _modelRaceSeeds.GetValueOrDefault(race.Id)),
                        ConvergeStep => await Converge(world, step.Id),
                        _ => await world.Execute(step),
                    };
                    if (result.Error is { } error)
                    {
                        throw new InvalidOperationException($"The model's world threw at step {step.Id} of its replay.", error);
                    }
                }

                if (await WorldText(world) != _modelBeforeRace)
                {
                    throw new InvalidOperationException($"The model's world replayed to step {(_done.Count == 0 ? 0 : _done[^1].Id)} differs from the one it would replace, as it stood before the race.");
                }

                return world;
            }
            catch
            {
                await world.DisposeAsync();
                throw;
            }
        }

        /// <summary>
        /// R1.6 of the review, from the contract (Outcomes.cs): a write's HLC is "the HLC of the write's last transaction;
        /// null when refused", and an expunge stopped after some transactions "is refused with the refusal that stopped
        /// it"; each change keeps its own HLC on its reference. Checked in each world alone, at every step.
        /// </summary>
        private void CheckRefusedWithoutHlc(WorldRun world, int step, object? outcome)
        {
            foreach (var each in Inner(outcome).Prepend(outcome))
            {
                if (each?.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(WriteOutcome<>)
                    && type.GetProperty("Refusal")!.GetValue(each) is Refusal refusal && type.GetProperty("Hlc")!.GetValue(each) is Hlc hlc)
                {
                    Add(new Finding("invariant", $"{world.Implementation} a refused write shows an HLC", step,
                        $"refused {refusal.Kind}{(refusal.ReadOnlyReason is { } why ? "/" + why : string.Empty)} with Hlc {Canon.Render(hlc, Names.Identity)} and {((System.Collections.IEnumerable)type.GetProperty("Changes")!.GetValue(each)!).Cast<object>().Count()} change(s)"));
                }
            }
        }

        private static IEnumerable<object?> Inner(object? outcome) => outcome switch
        {
            RaceOutcome race => race.Runs.SelectMany(r => new[] { r.First, r.Second }),
            ConvergeOutcome converge => converge.Outcomes,
            _ => [],
        };

        /// <summary>
        /// The race of a step: its repetitions from the step's seed, or, where <paramref name="seeds"/> is given (a
        /// model's world replayed to reach the product's outcome, R1), each repetition alone from its own seed.
        /// </summary>
        private static async Task<StepResult> Race(WorldRun world, RaceStep race, IReadOnlyList<ulong>? seeds = null, bool record = true)
        {
            var first = await world.BuildAction(race.First);
            var second = await world.BuildAction(race.Second);
            if (first.Skipped is not null || second.Skipped is not null)
            {
                return StepResult.Skip("race: " + (first.Skipped ?? second.Skipped));
            }

            var method = typeof(Lockstep).GetMethod(nameof(RaceTyped), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .MakeGenericMethod(WorldRun.ResultType(first.Action!.GetType()), WorldRun.ResultType(second.Action!.GetType()));
            var runs = new List<RaceOutcomeRun>();
            await world.RegisteredAgain.Before(first.Action, second.Action);
            IEnumerable<(int Repetitions, ulong Seed)> schedule = seeds is null ? [(race.Repetitions, (ulong)race.Seed)] : seeds.Select(s => (1, s));
            foreach (var (repetitions, seed) in schedule)
            {
                var outcome = await (Task<RaceOutcome>)method.Invoke(null, [world, first.Action, second.Action, race, repetitions, seed])!;
                runs.AddRange(outcome.Runs);
            }

            foreach (var run in runs)
            {
                // A pull in a race acknowledges as any other does (K-1), and a registration or a job in one is noted too.
                await world.RegisteredAgain.AfterRace((first.Action, run.First), (second.Action, run.Second));
            }

            var all = new RaceOutcome(new ValueList<RaceOutcomeRun>(runs));
            if (record)
            {
                world.Record(race.First, runs[^1].First);
                world.Record(race.Second, runs[^1].Second);
            }

            return new StepResult(all);
        }

        private static async Task<RaceOutcome> RaceTyped<T1, T2>(WorldRun world, SimulationAction<T1> first, SimulationAction<T2> second, RaceStep race, int repetitions, ulong seed)
        {
            var spec = new RaceSpec<T1, T2>(
                "fuzz " + race.Id.ToString(CultureInfo.InvariantCulture),
                (_, _) => Task.FromResult(new RacePair<T1, T2>(first, second)))
            {
                Repetitions = repetitions,
                Seed = seed,
            };
            var report = await world.Sim.Race(spec);
            foreach (var export in report.Runs.SelectMany(run => new (SimulationAction Action, object? Result)[] { (first, run.First), (second, run.Second) }).Where(a => a.Action is ExportSeed))
            {
                world.NoteLineage(export.Action, export.Result);
            }

            if (world.Ledger is { } ledger)
            {
                foreach (var run in report.Runs)
                {
                    await ledger.AfterRace([(first, run.First), (second, run.Second)]);
                }
            }

            return new RaceOutcome(new ValueList<RaceOutcomeRun>(report.Runs.Select(r => new RaceOutcomeRun(r.First, r.Second, r.Schedule))));
        }

        /// <summary>
        /// The macro of a convergence point, decided from what this world observes by fixed rules: builds
        /// back to the current one, a jumped wall clock put right to the true time (<see cref="WorldRun.TrueTime"/>), wall clocks set to the earliest among running instances (a backward
        /// jump needs no guard, T-5), every link up, the newest instance of each site started and the
        /// other site registered and enabled there, every restore or seed in maintenance replayed from
        /// its peer (<see cref="ReplayPeer"/>) and completed, every isolated one enabled, a site refused by
        /// the pruned-history check seeded again from its peer (<see cref="SeedExporter"/>); then settled, the skew deferred anywhere
        /// accepted, and settled again.
        /// </summary>
        private static async Task<StepResult> Converge(WorldRun world, int step)
        {
            world.ConvergingAt = step;
            var outcomes = new List<object?>();
            var actions = new List<SimulationAction>();

            async Task Do(SimulationAction action)
            {
                actions.Add(action);
                outcomes.Add(await world.Perform(action));
            }

            async Task<List<(SiteRef Site, ReplicationState State)>> Running()
            {
                var list = new List<(SiteRef, ReplicationState)>();
                foreach (var site in world.Sim.Sites)
                {
                    var state = await world.Observe.Replication(site);
                    if (state.Mode != SiteMode.Stopped)
                    {
                        list.Add((site, state));
                    }
                }

                return list;
            }

            world.ClearConvergenceEnables();
            foreach (var name in new[] { "A", "B" })
            {
                if (world.Site(name) is { } newest && !await world.IsRunning(newest))
                {
                    await Do(new StartInstance(newest));
                }
            }

            foreach (var (site, state) in await Running())
            {
                if (state.Build != world.RestBuild)
                {
                    await Do(new SetBuild(site, world.RestBuild));
                }
            }

            // The ruling on seed 1073 (round eighteen, part eight; T-5, T-6): "the site writes again once its clock is
            // put right". Before the wall clocks are set to the earliest, a running instance that refuses writes for a
            // jumped clock has its wall clock set back to the true time. Seed 102,598 (the ruling after decision 103): the
            // convergence point acts as an operator who knows the true time, from the harness's own record of what its steps
            // did to each machine's clock (WorldRun.TrueTime), never from a reading the site keeps of itself; T-5 lets an
            // exchange's corroboration move the corroborated reading to a jumped time, and the second reference not. A clock
            // behind the true time is not jumped (a backward jump needs no guard) and is left. Ruling F-13 (round
            // eighteen, part fourteen b, seed 3755): an instance in maintenance is taken too, since its read-only reason
            // (maintenance) hides a jumped clock; left as it is, the clocks are set to its jumped time and the replay
            // corroborates it there, and once it opens it refuses every write for the jump. Not an instance under E11 (one
            // that has adopted no incarnation or is stopped at pruned history, seed 3393): the contract defines nothing of it
            // but its restore step, its readings of the clock included, and it can only be seeded or restored again.
            foreach (var (site, state) in await Running())
            {
                if ((state.ReadOnly == ReadOnlyReason.ClockJumped || (state.Mode == SiteMode.Maintenance && !NoIncarnation(world, site, state)))
                    && world.TrueTime(site) is var right && right < state.Clocks.WallClock)
                {
                    await Do(new ChangeClock(site, new ClockStep.SetWallClock(right)));
                    if (state.ReadOnly != ReadOnlyReason.ClockJumped)
                    {
                        world.PutRightsInMaintenance++;
                    }
                }
            }

            var running = await Running();
            var earliest = running.Min(r => r.State.Clocks.WallClock);
            foreach (var (site, state) in running.Where(r => r.State.Clocks.WallClock != earliest))
            {
                await Do(new ChangeClock(site, new ClockStep.SetWallClock(earliest)));
            }

            // Seed 104,509 (T-5): a site whose time was accepted on a slow clock measures from it for the whole boot, so a wall
            // clock at the true time may still be a jumped one to its guard, and no clock an operator would set ends that. The
            // rule's other way does: "the site writes again once its clock is put right, or once a time is accepted after a
            // reboot". So such a machine is rebooted, its operating system reporting its clock synchronised, as an operator would.
            async Task<int> RebootWhereTheTrueTimeIsRefused()
            {
                var rebooted = 0;
                foreach (var (site, state) in await Running())
                {
                    if (state.ReadOnly == ReadOnlyReason.ClockJumped && state.Clocks.WallClock <= world.TrueTime(site))
                    {
                        await Do(new ChangeClock(site, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: true)));
                        rebooted++;
                    }
                }

                return rebooted;
            }

            world.RebootedAtTheTrueTime += await RebootWhereTheTrueTimeIsRefused();

            var all = world.Sim.Sites;
            foreach (var a in all.Where(s => s.Name == "A"))
            {
                foreach (var b in all.Where(s => s.Name == "B"))
                {
                    await Do(SetLink.Heal(a, b));
                }
            }

            await RegisterPeers(world, Do);
            for (var round = 0; round < 2; round++)
            {
                foreach (var (site, state) in await Running())
                {
                    if (state.Mode == SiteMode.Maintenance && !await world.HasNoIncarnation(site))
                    {
                        await ReplayFrom(world, site, Do);
                        await Do(new CompleteRestore(site));
                    }
                    else if (await AdoptionDueAgain(world, site, state))
                    {
                        await Do(new CompleteRestore(site));
                    }
                    else if (state.Mode == SiteMode.OpenIsolated)
                    {
                        await Do(new EnableReplication(site));
                        world.NoteConvergenceEnable(site, outcomes[^1] is RestoreReport { Refusal: null, Step: RestoreStep.OpenIsolated });
                    }
                }
            }

            // After every settle, not once (decision 57, finding 139): a site may meet pruned history only in a
            // later settle, after a registration or a restore that completed since.
            async Task<bool> SeedWherePruned()
            {
                var seededAny = false;
                foreach (var name in new[] { "A", "B" })
                {
                    var newest = world.Site(name)!;
                    var other = world.Site(name == "A" ? "B" : "A")!;

                    // Seeds 103,300 and 103,347: where the newest-numbered instance is fenced as retired, the site's live instance is
                    // its newest that answers and is not fenced (as SeedExporter chooses), and that is the one whose pruned history
                    // counts. Only then; otherwise the newest, as before.
                    var current = await CurrentWhereNewestIsFenced(world, newest);
                    if (current != newest && (await world.Observe.Report(current)).Alerts.Any(a => a.IsActive && a.Kind == AlertKind.PrunedHistory)
                        && !(await world.Observe.Report(newest)).Alerts.Any(a => a.IsActive && a.Kind == AlertKind.PrunedHistory))
                    {
                        world.PrunedAtTheCurrentNotTheNewest++;
                        newest = current;
                    }

                    if ((await world.Observe.Report(newest)).Alerts.Any(a => a.IsActive && a.Kind == AlertKind.PrunedHistory)
                        && await world.IsRunning(other))
                    {
                        // Ruling F-10 (round eighteen, part thirteen c, seeds 2718 and 3031): seeded as an operator would,
                        // from the other site's instance that answers and is not fenced as retired (SeedExporter).
                        other = await SeedExporter(world, other);

                        // P1A-0 (I-10): an instance gone back exports no seed; where it is all the other site has, the site that
                        // met pruned history is left, and the instance gone back is left too (ReplaceGoneBack counts it).
                        if ((await world.Observe.Replication(other)).Mode == SiteMode.GoneBack)
                        {
                            continue;
                        }

                        // Decision 49 (seed 100,477): exporting a seed is defined only at an instance that has adopted an
                        // incarnation and was not refused by the pruned-history check, as the guard of a drawn ExportSeed says.
                        // Where that is all the other site has (every instance that answers fenced as retired, the newest itself
                        // at pruned history), this site is left for now; the other is seeded from it in its turn.
                        if (!world.HasAdopted(other) || (await world.Observe.Replication(other)).RestoreStep == RestoreStep.PrunedHistory)
                        {
                            world.PrunedLeftBesideUnadopted++;
                            continue;
                        }

                        // K-4, I-7: a site that can no longer catch up returns only by a seed, once its peer holds its writes.
                        await Do(Pull.Everything(other, newest));
                        var seed = (SeedRef)(await world.Perform(new ExportSeed(other)))!;
                        await Do(new SeedSite(seed, newest));
                        var seeded = world.Site(name)!;
                        if ((await world.Observe.Replication(seeded)).Mode == SiteMode.Maintenance)
                        {
                            await Do(Pull.Everything(seeded, other));
                            await Do(new CompleteRestore(seeded));
                        }

                        await RegisterPeers(world, Do);
                        await Do(new Settle());
                        seededAny = true;
                    }
                }

                return seededAny;
            }

            // P1A-0 (I-10): an instance that has gone back is stopped for good, and nothing waits for it. Where it is the newest
            // of its site, the site converges only once it is replaced: as an operator would, by a seed from the instance of
            // the other site that answers (SeedExporter), replayed from it. What the instance wrote after going back exists
            // only there, and is carried over by hand in the rule; the ledger names it.
            var left = new Dictionary<string, string>();
            async Task<bool> ReplaceGoneBack()
            {
                var replaced = false;
                foreach (var name in new[] { "A", "B" })
                {
                    // Seed 104,311: the instance that went back may be the site's current one behind a newest-numbered instance
                    // fenced as retired; it is the one to replace, whatever instance number the fenced one carries.
                    var newest = await GoneBackWhereNewestIsRetired(world, world.Site(name)!);
                    if ((await world.Observe.Replication(newest)).Mode != SiteMode.GoneBack)
                    {
                        left.Remove(name);
                        continue;
                    }

                    var other = await SeedExporter(world, world.Site(name == "A" ? "B" : "A")!);
                    if (!await Answers(world, other) || !world.HasAdopted(other))
                    {
                        // Left for now: the rounds below may still replay or complete the peer's instance, so it is counted only if
                        // the site is still gone back when the convergence point ends (P1A-0, seed 100108).
                        left[name] = $"{other}: {(await world.Observe.Replication(other)).Mode}{(world.HasAdopted(other) ? string.Empty : ", not adopted")}";
                        continue;
                    }

                    left.Remove(name);
                    var behind = newest != world.Site(name)!;
                    var before = behind && !await WritesUnderTheCurrent(world, world.Site(name)!, newest);
                    var seed = (SeedRef)(await world.Perform(new ExportSeed(other)))!;
                    await Do(new SeedSite(seed, newest));
                    var seeded = world.Site(name)!;
                    if ((await world.Observe.Replication(seeded)).Mode == SiteMode.Maintenance)
                    {
                        await Do(Pull.Everything(seeded, other));
                        await Do(new CompleteRestore(seeded));
                    }

                    await RegisterPeers(world, Do);
                    await Do(new Settle());
                    world.GoneBackReplaced++;
                    world.GoneBackBehindARetiredReplaced += behind && !before ? 1 : 0;
                    world.GoneBackBeforeTheCurrentReplaced += before ? 1 : 0;
                    replaced = true;
                }

                return replaced;
            }

            // P1A-0 (ruling on seed 100023): a peer gone back takes part in no exchange, so to a restore it is out of reach, and
            // I-6 gives the answer: the operator restores the same backup again, rejoining, replacing, opening degraded,
            // registers the peer by hand if K-4's wait needs it, and then seeds the peer's site from it (ReplaceGoneBack). A
            // seed has no such answer. Seed 107,463 (I-10): the peer has. An instance gone back is replaced by "the restore or seed
            // that replaces it", and a seed of it can come only from the site that waits; so it is restored from the backup it was put
            // back to, and the seed then has the peer's current incarnation to replay from. Failing such a backup the seed is left and counted.
            var seedsLeft = new HashSet<SiteRef>();
            async Task<bool> RestoreAgainBesideGoneBack()
            {
                var restored = false;
                foreach (var name in new[] { "A", "B" })
                {
                    var newest = world.Site(name)!;
                    // Seed 101,429: an isolated restore whose enabling a peer gone back left unanswered is out of reach of its peer
                    // as a restore in maintenance is (I-6, I-10), and has the same remedy; only one this point has enabled.
                    var mode = (await world.Observe.Replication(newest)).Mode;
                    var isolated = mode == SiteMode.OpenIsolated && world.ConvergenceEnabled(newest);
                    if (mode != SiteMode.Maintenance && !isolated)
                    {
                        continue;
                    }

                    var peers = world.Sim.Sites.Where(s => s.Name != name).ToList();
                    var restoring = await world.Observe.Replication(newest);
                    var goneBack = 0;
                    var others = 0;
                    var older = 0;
                    foreach (var peer in peers)
                    {
                        var state = await world.Observe.Replication(peer);
                        if (state.Mode == SiteMode.GoneBack)
                        {
                            goneBack++;
                        }
                        else if (await Answers(world, peer) && !KnownAsOlder(restoring, state))
                        {
                            // Only an instance that answers is one the restore can be replayed from (seed 100366: one in
                            // maintenance runs and answers nobody), and of those only one the restore does not know as an older
                            // instance of its peer: a restore that rejoins opens only after the peer's current incarnation has
                            // reported to it (I-10, decision 98; seed 100,356, where the only other was retired).
                            others++;
                        }
                        else if (await Answers(world, peer))
                        {
                            older++;
                        }
                    }

                    if (goneBack == 0 || others > 0)
                    {
                        continue;
                    }

                    // Seed 100,290: seed 101,429's remedy is for an enabling the peer left unanswered. Where an older instance of the
                    // peer answers, it answered the enabling and now knows the isolated instance's incarnation as current, so a
                    // restore again that opens degraded (the peer's newest gone back) adopts below it and is retired at its first
                    // exchange with that older instance (I-5, I-6): the site is left with no current instance, and what only the
                    // isolated one held is lost by the convergence point's own act. The isolated instance is left as it is.
                    if (isolated && older > 0)
                    {
                        world.IsolatedLeftBesideAnOlderPeer++;
                        continue;
                    }

                    if (world.RestoredBy(newest) is not { } restore)
                    {
                        if (!isolated && world.Site(name == "A" ? "B" : "A") is { } gone
                            && (await world.Observe.Replication(gone)).Mode == SiteMode.GoneBack && world.PutBackTo(gone) is { } backup)
                        {
                            await Do(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true });
                            await RegisterPeers(world, Do);
                            world.GoneBackRestoredForASeed++;
                            restored = true;
                            continue;
                        }

                        // Left for now, as a site gone back is: counted only if it is still in maintenance when the convergence point
                        // ends (seed 108,057, where the restore of the peer that follows lets it open).
                        seedsLeft.Add(newest);
                        continue;
                    }

                    await Do(restore with { Rejoin = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true, StopBeforeReplay = false });
                    await RegisterPeers(world, Do);
                    world.RestoredAgainBesideGoneBack++;
                    world.RestoredAgainBesideAnOlderPeer += older > 0 ? 1 : 0;
                    world.RestoredAgainIsolatedBesideGoneBack += isolated ? 1 : 0;
                    restored = true;
                }

                return restored;
            }

            // Seed 103,091 (the ruling on it; I-6, I-8): a site left with no running instance that is not fenced as retired,
            // whose current incarnation is a stopped instance's, has no current instance at all; "the remedy is another restore"
            // (I-6). Restored again from the backup its newest instance was restored from, as RestoreAgainBesideGoneBack does,
            // rejoining, opening degraded where its peer is out of reach.
            var repeated = new Dictionary<SiteRef, Hlc>();
            async Task<bool> RestoreAgainWithoutCurrent()
            {
                var restored = false;
                foreach (var name in new[] { "A", "B" })
                {
                    var instances = world.Sim.Sites.Where(s => s.Name == name).ToList();
                    var states = new List<(SiteRef Site, ReplicationState State)>();
                    foreach (var instance in instances)
                    {
                        states.Add((instance, await world.Observe.Replication(instance)));
                    }

                    var running = states.Where(s => s.State.Mode != SiteMode.Stopped).ToList();

                    // Seed 108,057 (I-10): an older instance gone back is no current instance either. ReplaceGoneBack replaces it by a seed
                    // from the peer; where the peer's newest is itself replaying, and no instance of the peer answers that is not fenced
                    // as retired, that seed cannot be had, and the replay waits for the report of a current incarnation nobody writes under.
                    var besideGoneBack = running.Any(s => s.State.Mode == SiteMode.GoneBack);
                    if (besideGoneBack && running.Any(s => s.State.ReadOnly is ReadOnlyReason.IncarnationRetired) && await SeedOutOfReach(world, name == "A" ? "B" : "A"))
                    {
                        running.RemoveAll(s => s.State.Mode == SiteMode.GoneBack);
                    }

                    if (running.Count == 0 || running.Any(s => s.State.ReadOnly is not ReadOnlyReason.IncarnationRetired))
                    {
                        continue;
                    }

                    var own = running[0].State.Site;
                    if (running[0].State.Incarnations.FirstOrDefault(i => i.Site == own && i.IsCurrent) is not { } current
                        || !states.Any(s => s.State.Mode == SiteMode.Stopped && s.State.CurrentIncarnation == current.Incarnation))
                    {
                        continue;
                    }

                    var restore = instances.OrderByDescending(s => s.Instance).Select(world.RestoredBy).FirstOrDefault(r => r is not null);

                    // Seed 100,246: where the peer's newest instance is a restore left replaying that ruling F-8 leaves as
                    // it is (this site's newest instance retired, the incarnation it holds as this site's current no running
                    // instance's), another restore of this site is retired in the same way; the state is left to F-8.
                    var peer = world.Site(name == "A" ? "B" : "A");
                    if (peer is not null && await world.IsRunning(peer)
                        && await RetiredPeerHolderGone(world, peer, await world.Observe.Replication(peer)))
                    {
                        world.LeftToRetiredPeerHolderGone += restore is null ? 0 : 1;
                        continue;
                    }

                    // Seed 110,227 (I-5, I-6, K-4): a repeated restore whose loaded rows hold the peer deregistered, and which was retired in its turn by an
                    // incarnation adopted later than its own, is not repeated once more. Such a restore asks the peer nothing and takes its adoption from
                    // those rows and the site's clock, so it loses again while that clock is below the adoption the peer knows. The site is
                    // seeded, and a seed merges what its exporter says of the site's incarnations before it adopts. (Restored isolated, the peer registered before
                    // the enabling, the same backup would win too: decision 157.) Any other restore retired again is repeated as before.
                    var retiredAgain = repeated.TryGetValue(world.Site(name)!, out var adopted)
                        && states.Single(s => s.Site == world.Site(name)).State.Incarnations.FirstOrDefault(i => i.Site == own && i.IsCurrent)?.AdoptionHlc is { } known && adopted < known;
                    restore = retiredAgain ? null : restore;

                    // Seed 104,295: a site that was only ever seeded has no backup to restore again, and is seeded again, from the
                    // instance of its peer that answers and is not fenced (SeedExporter), as a site gone back is.
                    if (restore is null)
                    {
                        var other = await SeedExporter(world, world.Site(name == "A" ? "B" : "A")!);
                        var exporter = await world.Observe.Replication(other);
                        if (!await Answers(world, other) || !world.HasAdopted(other) || exporter.ReadOnly is ReadOnlyReason.IncarnationRetired
                            || exporter.RestoreStep == RestoreStep.PrunedHistory)
                        {
                            continue;
                        }

                        var again = (SeedRef)(await world.Perform(new ExportSeed(other)))!;
                        await Do(new SeedSite(again, world.Site(name)!));
                        var seeded = world.Site(name)!;
                        if ((await world.Observe.Replication(seeded)).Mode == SiteMode.Maintenance)
                        {
                            await Do(Pull.Everything(seeded, other));
                            await Do(new CompleteRestore(seeded));
                        }

                        await RegisterPeers(world, Do);
                        await Do(new Settle());
                        world.SeededAgainWithoutCurrent += retiredAgain ? 0 : 1;
                        world.SeededAfterARestoreRetiredAgain += retiredAgain ? 1 : 0;
                        restored = true;
                        continue;
                    }

                    await Do(restore with { Rejoin = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true, StopBeforeReplay = false });
                    var loaded = await world.Observe.Replication(world.Site(name)!);
                    if (loaded.Peers.Count > 0 && loaded.Peers.All(p => p.Status == PeerStatus.Deregistered)
                        && loaded.Incarnations.FirstOrDefault(i => i.Site == own && i.Incarnation == loaded.CurrentIncarnation)?.AdoptionHlc is { } adoption)
                    {
                        repeated[world.Site(name)!] = adoption;
                    }

                    await RegisterPeers(world, Do);
                    world.RestoredAgainWithoutCurrent += besideGoneBack ? 0 : 1;
                    world.RestoredAgainBesideAnOlderGoneBack += besideGoneBack ? 1 : 0;
                    restored = true;
                }

                return restored;
            }

            await Do(new Settle());
            await SeedWherePruned();
            await RestoreAgainBesideGoneBack();
            await RestoreAgainWithoutCurrent();
            await ReplaceGoneBack();

            // Until nothing changes, at most three rounds: the skew deferred anywhere accepted (T-6, which may
            // run on an instance still replaying), then every restore or seed still in maintenance replayed and
            // completed, then settled, so that what an instance wrote as it opened reaches the others.
            for (var round = 0; round < 3; round++)
            {
                var acted = false;

                // A restore that opened since may hold its peer deregistered or disabled in its loaded rows.
                var before = actions.Count;
                await RegisterPeers(world, Do);
                acted |= actions.Count > before;

                // Seed 106,817 (T-5, T-6): a restore that opened since may refuse every write for the true time as well. In maintenance its
                // read-only reason hid that when the clocks were looked at. An operator meets the refusal now, and reboots the machine now;
                // only then can the skew it holds deferred be accepted. The instance must refuse as it stands: one still in maintenance is left.
                var rebootedOnceOpen = await RebootWhereTheTrueTimeIsRefused();
                world.RebootedOnceOpen += rebootedOnceOpen;
                acted |= rebootedOnceOpen > 0;
                foreach (var (site, state) in await Running())
                {
                    var report = await world.Observe.Report(site);
                    foreach (var origin in report.Alerts.Where(a => a.IsActive && a.Kind == AlertKind.ClockSkewDeferred && a.Origin is not null)
                        .Select(a => a.Origin!.Value).Distinct())
                    {
                        var name = (await world.Observe.Replication(world.Site("A")!)).Site == origin ? "A" : "B";
                        await Do(new AcceptSkew(site, world.Sim.Administrator, world.Site(name)!));
                        world.NoteConvergenceSkew(site, outcomes[^1]);
                        acted = true;
                    }
                }

                foreach (var (site, state) in await Running())
                {
                    if (state.Mode == SiteMode.Maintenance && !await world.HasNoIncarnation(site))
                    {
                        await ReplayFrom(world, site, Do);
                        await Do(new CompleteRestore(site));
                        acted = true;
                    }
                    else if (await AdoptionDueAgain(world, site, state))
                    {
                        await Do(new CompleteRestore(site));
                        acted = true;
                    }
                }

                await Do(new Settle());
                acted |= await SeedWherePruned();
                acted |= await RestoreAgainBesideGoneBack();
                acted |= await RestoreAgainWithoutCurrent();
                acted |= await ReplaceGoneBack();
                if (!acted)
                {
                    break;
                }
            }

            foreach (var seed in seedsLeft)
            {
                world.SeedLeftBesideGoneBack += (await world.Observe.Replication(seed)).Mode == SiteMode.Maintenance ? 1 : 0;
            }

            foreach (var beside in left.Values)
            {
                world.GoneBackLeft++;
                world.GoneBackLeftBeside.Add(beside);
            }

            return new StepResult(new ConvergeOutcome(new ValueList<SimulationAction>(actions), new ValueList<object?>(outcomes)));
        }

        /// <summary>
        /// Ruling F6 (round fifteen, l62): a restore whose adoption was refused because the logical counter could not
        /// stamp it is completed at the convergence point, as an operator would, so that the adoption decision 61
        /// attempts again at each completion is made; only once its wall clock has moved since the refusal, as before
        /// that the attempt can only be refused again, and the invariant excuses the instance. An instance stopped by the
        /// pruned-history check is not completed here (decision 51): its remedy is a seed.
        /// </summary>
        /// <summary>
        /// Ruling F-10 (round eighteen, part thirteen c, seeds 2718 and 3031): the instance a convergence point seeds a site
        /// refused by the pruned-history check from. An operator would not seed from an instance fenced as retired or one in
        /// maintenance, but from the one that runs, answers and is the site's current one: so the newest instance of the
        /// other site that answers (<see cref="Answers"/>: running, neither in maintenance nor open isolated) and is not
        /// fenced because its incarnation is retired; failing one, the newest instance of the other site, as before the
        /// ruling. The counterpart for a seed of what F7 and F-2 ruled for a replay.
        /// </summary>
        /// <summary>
        /// Seeds 103,300 and 103,347: where the newest instance of a site is fenced as retired, the newest of its instances that
        /// answers and is not; otherwise the newest itself.
        /// </summary>
        private static async Task<SiteRef> CurrentWhereNewestIsFenced(WorldRun world, SiteRef newest)
        {
            if ((await world.Observe.Replication(newest)).ReadOnly is not ReadOnlyReason.IncarnationRetired)
            {
                return newest;
            }

            foreach (var candidate in world.Sim.Sites.Where(s => s.Name == newest.Name && s != newest).OrderByDescending(s => s.Instance))
            {
                if (await Answers(world, candidate) && (await world.Observe.Replication(candidate)).ReadOnly is not ReadOnlyReason.IncarnationRetired)
                {
                    return candidate;
                }
            }

            return newest;
        }

        /// <summary>
        /// Seed 104,311: where the newest instance of a site is fenced as retired, the running instance that writes under the
        /// incarnation the newest knows as the site's current one, if that instance has gone back (I-10). Seed 105,382: where no running
        /// instance writes under it, the newest-numbered that has gone back, put back to before it. Otherwise the newest itself.
        /// </summary>
        private static async Task<SiteRef> GoneBackWhereNewestIsRetired(WorldRun world, SiteRef newest)
        {
            var state = await world.Observe.Replication(newest);
            if (state.ReadOnly is not ReadOnlyReason.IncarnationRetired
                || state.Incarnations.FirstOrDefault(i => i.Site == state.Site && i.IsCurrent) is not { } current)
            {
                return newest;
            }

            var held = false;
            SiteRef? before = null;
            foreach (var candidate in world.Sim.Sites.Where(s => s.Name == newest.Name && s != newest).OrderByDescending(s => s.Instance))
            {
                var other = await world.Observe.Replication(candidate);
                if (other.Mode == SiteMode.GoneBack && other.CurrentIncarnation == current.Incarnation)
                {
                    return candidate;
                }

                held |= other.Mode != SiteMode.Stopped && other.CurrentIncarnation == current.Incarnation;
                before ??= other.Mode == SiteMode.GoneBack ? candidate : null;
            }

            return held ? newest : before ?? newest;
        }

        /// <summary>
        /// Seed 108,057: whether the newest instance of the site is a restore or seed still replaying and no instance of the site answers
        /// that is not fenced as retired, so that no seed can be had from it.
        /// </summary>
        private static async Task<bool> SeedOutOfReach(WorldRun world, string name)
        {
            var newest = world.Site(name)!;
            if (await world.Observe.Replication(newest) is not { Mode: SiteMode.Maintenance, RestoreStep: RestoreStep.Replaying })
            {
                return false;
            }

            foreach (var instance in world.Sim.Sites.Where(s => s.Name == name))
            {
                if (await Answers(world, instance) && (await world.Observe.Replication(instance)).ReadOnly is not ReadOnlyReason.IncarnationRetired)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Whether <paramref name="instance"/> writes under the incarnation <paramref name="newest"/> knows as their site's current one.</summary>
        private static async Task<bool> WritesUnderTheCurrent(WorldRun world, SiteRef newest, SiteRef instance)
        {
            var state = await world.Observe.Replication(newest);
            return state.Incarnations.FirstOrDefault(i => i.Site == state.Site && i.IsCurrent) is { } current
                && (await world.Observe.Replication(instance)).CurrentIncarnation == current.Incarnation;
        }

        private static async Task<SiteRef> SeedExporter(WorldRun world, SiteRef newest)
        {
            foreach (var candidate in world.Sim.Sites.Where(s => s.Name == newest.Name).OrderByDescending(s => s.Instance))
            {
                if (await Answers(world, candidate) && (await world.Observe.Replication(candidate)).ReadOnly is not ReadOnlyReason.IncarnationRetired)
                {
                    if (candidate != newest)
                    {
                        world.SeedsFromOtherThanNewest++;
                    }

                    return candidate;
                }
            }

            return newest;
        }

        /// <summary>
        /// The instance a restore or seed in maintenance is replayed from at a convergence point. Ruling F7 (round
        /// eighteen, seed 1013): the convergence point acts as an operator would, and an operator whose two restores
        /// wait on each other (decision 57's limit) while an older instance of the peer is still open points the
        /// restore at that instance. So, for the newest instance of a site, the newest instance of the other site
        /// that runs and is neither in maintenance nor open isolated (a replaying instance answers nobody, an
        /// isolated one serves nothing); failing one, the newest instance of the other site, as before the ruling.
        /// Ruling F-2 (round eighteen, part ten, seed 1345): among those that answer, the newest that holds what the mark
        /// still needs comes first, by the test decision 57's excuse reads, so that the two cannot disagree.
        /// Any other instance in maintenance is replayed from the newest instance of the other site, as before.
        /// </summary>
        /// <summary>
        /// The pull of a restore's replay at the convergence point. Decision 98 (I-10): a restore takes nothing from an older
        /// instance of its peer, of a stream of its own site it does not write under, and does not open, until the peer's
        /// current incarnation has reported to it; and decision 100: what an older one has pruned of such a stream stops
        /// nothing. Where the instance chosen is an older one, the newest instance of the peer, if it answers, is pulled
        /// first, as an operator would, so that its report counts and its own pruned history is judged (m77).
        /// </summary>
        private static async Task ReplayFrom(WorldRun world, SiteRef site, Func<SimulationAction, Task> perform)
        {
            var peer = await ReplayPeer(world, site);
            var newest = world.Site(site.Name == "A" ? "B" : "A")!;
            if (peer != newest && await Answers(world, newest))
            {
                world.CurrentPulledBeforeAnOlder++;
                await perform(Pull.Everything(site, newest));
            }

            else if (await CurrentBehindANewer(world, site, peer) is { } current)
            {
                // Seed 106,221: the peer's current incarnation, as the restore knows it, may be written under by an instance that is not
                // the peer's newest: it is the one whose report the restore waits for, and is asked as well.
                world.CurrentBehindANewerPulled++;
                await perform(Pull.Everything(site, current));
            }

            await perform(Pull.Everything(site, peer));
        }

        /// <summary>
        /// Seed 106,221 (I-6, I-10): for a rejoining restore, the newest of its site, that would be replayed from an instance it knows as
        /// an older one of its peer while the peer's newest answers nobody: the instance that answers and writes under the incarnation
        /// the restore knows as the peer's current one. Null where there is none.
        /// </summary>
        private static async Task<SiteRef?> CurrentBehindANewer(WorldRun world, SiteRef site, SiteRef peer)
        {
            var state = await world.Observe.Replication(site);
            if (world.Site(site.Name) != site || world.IsIsolatedRestore(site) || !KnownAsOlder(state, await world.Observe.Replication(peer)))
            {
                return null;
            }

            foreach (var candidate in world.Sim.Sites.Where(s => s.Name == peer.Name && s != peer).OrderByDescending(s => s.Instance))
            {
                if (await Answers(world, candidate) && !KnownAsOlder(state, await world.Observe.Replication(candidate)))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static async Task<SiteRef> ReplayPeer(WorldRun world, SiteRef site)
        {
            var name = site.Name == "A" ? "B" : "A";
            var newest = world.Site(name)!;
            if (world.Site(site.Name) != site)
            {
                return newest;
            }

            // Ruling F-2 (round eighteen, part ten, seed 1345): among the instances that answer, the newest that holds what
            // the mark still needs, by the same test decision 57's excuse reads (HoldsWhatTheMarkNeeds); failing one, the
            // newest that answers, as before.
            // Decision 98 (I-6, I-10; seeds 100,086 and 101,234): of those, one the restore does not know as an older instance of its
            // peer comes first, since a rejoining restore opens only once the peer's current incarnation has reported to it, and takes
            // nothing of its own site's streams from an older one before that: where the peer's newest instance is an older one (its
            // incarnation retired by a later adoption of an instance with a lower number), its current one is another instance.
            var state = await world.Observe.Replication(site);
            SiteRef? answering = null;
            SiteRef? chosen = null;
            SiteRef? olderHolder = null;
            foreach (var candidate in world.Sim.Sites.Where(s => s.Name == name).OrderByDescending(s => s.Instance))
            {
                if (!await Answers(world, candidate))
                {
                    continue;
                }

                answering ??= candidate;
                if (await HoldsWhatTheMarkNeeds(world, candidate, state))
                {
                    if (KnownAsOlder(state, await world.Observe.Replication(candidate)) && !world.IsIsolatedRestore(site))
                    {
                        olderHolder ??= candidate;
                        continue;
                    }

                    chosen = candidate;
                    break;
                }
            }

            if (chosen is not null && olderHolder is not null)
            {
                world.CurrentChosenOverAnOlder++;
            }

            chosen ??= olderHolder;
            if ((chosen ?? answering) is not { } peer)
            {
                return newest;
            }

            if (peer != newest)
            {
                world.OlderPeerReplays++;
            }

            return peer;
        }

        /// <summary>Ruling F-3: whether any instance of the named site answers (<see cref="Answers"/>).</summary>
        private static async Task<bool> AnyAnswers(WorldRun world, string name)
        {
            foreach (var candidate in world.Sim.Sites.Where(s => s.Name == name))
            {
                if (await Answers(world, candidate))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// I-10 (decision 98): whether <paramref name="restoring"/> knows <paramref name="peer"/>'s incarnation as an older one of the
        /// peer: it holds another incarnation of that site as current. Without the peer's row it knows neither.
        /// </summary>
        private static bool KnownAsOlder(ReplicationState restoring, ReplicationState peer) =>
            restoring.Incarnations.FirstOrDefault(i => i.Site == peer.Site && i.IsCurrent) is { } current && current.Incarnation != peer.CurrentIncarnation;

        /// <summary>Ruling F7: an instance answers when it runs and is neither in maintenance nor open isolated (every link is up at rest).</summary>
        private static async Task<bool> Answers(WorldRun world, SiteRef candidate) =>
            (await world.Observe.Replication(candidate)).Mode is not (SiteMode.Stopped or SiteMode.Maintenance or SiteMode.OpenIsolated or SiteMode.GoneBack);

        /// <summary>
        /// Ruling F7, and F-2's one test for both of its uses: whether an instance holds what a replaying instance's mark still
        /// needs: for each stream of the mark the replaying instance has not yet received to the mark, a row at or above it.
        /// A pending mark (none captured, I-6) needs only an answer, so any instance holds what it needs.
        /// </summary>
        private static async Task<bool> HoldsWhatTheMarkNeeds(WorldRun world, SiteRef candidate, ReplicationState state)
        {
            var needed = state.HighWaterMark
                .Where(m => !state.Cursors.TryGetValue(m.Key, out var cursor) || cursor.Received.Value < m.Value.Value)
                .ToList();
            var log = await world.Observe.Log(candidate);
            var held = log.Changes.GroupBy(c => c.Envelope.Coordinates.Stream)
                .ToDictionary(g => g.Key, g => g.Max(c => c.Envelope.Coordinates.Sequence.Value));
            return needed.All(m => held.TryGetValue(m.Key, out var top) && top >= m.Value.Value);
        }

        private static async Task<bool> AdoptionDueAgain(WorldRun world, SiteRef site, ReplicationState state) =>
            state.Mode == SiteMode.Maintenance
            && state.RestoreStep != RestoreStep.PrunedHistory
            && world.AdoptionRefusedForCounterAt(site) is { } refusedAt
            && state.Clocks.WallClock != refusedAt
            && await world.HasNoIncarnation(site);

        // Every running instance, not only the newest: a stale instance that deregistered its peer would
        // otherwise never exchange again, and so never learn that it is retired (I-8).
        private static async Task RegisterPeers(WorldRun world, Func<SimulationAction, Task> perform)
        {
            foreach (var site in world.Sim.Sites)
            {
                var other = world.Site(site.Name == "A" ? "B" : "A")!;
                if (!await world.IsRunning(site))
                {
                    continue;
                }

                var state = await world.Observe.Replication(site);
                // P1A-0: an instance that has gone back writes nothing, for good (I-10); asking would change nothing.
                if (state.ReadOnly is ReadOnlyReason.IncarnationRetired || state.Mode == SiteMode.GoneBack)
                {
                    continue;
                }

                // Seeds 104,187 and 104,585 (I-9, E11): an instance that has adopted no incarnation refuses every write as not
                // adopted, and what it shows of its peers is not compared (E11); so nothing is decided from its peer rows. It is
                // asked once it has adopted, in the rounds that follow.
                if (!world.HasAdopted(site))
                {
                    continue;
                }

                var otherId = (await world.Observe.Replication(other)).Site;
                var peer = state.Peers.FirstOrDefault(p => p.Peer == otherId);
                if (peer is null || peer.Status == PeerStatus.Deregistered)
                {
                    // K-4 (decisions 122 and 152): the changes pruned here that the peer may lack are acknowledged by the harness's own count (RegisteredAgain). Where there are
                    // any, the number of purges is given with it, by the same count, so that one request acknowledges both; where there are none, the purges are asked first, as before.
                    var again = await world.WithPrunedChanges(new ConfigurePeer(site, world.Sim.Administrator, other, PeerAction.Register), world.ConvergingAt, null);
                    if (again.AcknowledgedPrunedChanges is not null && await world.RegisteredAgain.Purged(site) is > 0 and var purges)
                    {
                        again = again with { AcknowledgedPurges = purges };
                        world.RegisteredWithPurgesAcknowledged++;
                    }

                    await perform(again);

                    // K-4 (decisions 91 and 94): a peer this site deregistered, where its retention has purged since, is
                    // registered only with that number acknowledged; an operator who means to register it gives the number
                    // the refusal showed.
                    if (world.PurgesShown(site, other.Name) is { } shown
                        && (await world.Observe.Replication(site)).Peers.FirstOrDefault(p => p.Peer == otherId) is not { Status: PeerStatus.Enabled })
                    {
                        await perform(again with { AcknowledgedPurges = shown });
                        world.RegisteredWithPurgesAcknowledged++;
                    }
                }
                else if (peer.Status == PeerStatus.Disabled)
                {
                    await perform(new ConfigurePeer(site, world.Sim.Administrator, other, PeerAction.Enable));
                }
            }

            // Round fifteen (seed 183): a site fenced as deregistered that holds no row for its peer cannot register it
            // (it is read-only) and is never a puller in a settle (it has no enabled peer), so nothing lifts the fence.
            // An explicit pull does, once the peer has registered it again (decision 62, K-4); then it registers the peer.
            foreach (var site in world.Sim.Sites)
            {
                var other = world.Site(site.Name == "A" ? "B" : "A")!;
                if (!await world.IsRunning(site) || !await world.IsRunning(other))
                {
                    continue;
                }

                var state = await world.Observe.Replication(site);
                var otherId = (await world.Observe.Replication(other)).Site;
                // Ruling F-14 (round eighteen, part fourteen b, seed 3439): so too where the site holds a row for its peer that
                // is not enabled. A disabled peer is not pulled from in a settle, and enabling it is a write the fence
                // refuses; the explicit pull lifts the fence once the peer has registered the site again, and then the
                // peer is enabled (or registered, where the row is deregistered).
                var row = state.Peers.FirstOrDefault(p => p.Peer == otherId);
                if (state.Mode is SiteMode.Open or SiteMode.OpenDegraded && state.ReadOnly is ReadOnlyReason.DeregisteredByPeer
                    && row is not { Status: PeerStatus.Enabled })
                {
                    if (row is not null)
                    {
                        world.FencedPullsWithPeerNotEnabled++;
                    }

                    await perform(Pull.Everything(site, other));
                    if ((await world.Observe.Replication(site)).ReadOnly is null)
                    {
                        await perform(new ConfigurePeer(site, world.Sim.Administrator, other,
                            row is { Status: PeerStatus.Disabled } ? PeerAction.Enable : PeerAction.Register));
                    }
                }
            }
        }

        // ---- Comparison 1: incremental against recomputed ----------------------------------------

        private async Task CheckIncremental(WorldRun world, int step)
        {
            foreach (var site in world.Sim.Sites)
            {
                if (!await world.IsRunning(site))
                {
                    continue;
                }

                var incremental = (await world.Observe.State(site)).Projections;
                var recomputed = await world.Observe.RecomputedProjections(site);
                if (!incremental.Equals(recomputed))
                {
                    var (onlyIncremental, onlyRecomputed) = Canon.Diff(Canon.Lines(incremental, Names.Identity), Canon.Lines(recomputed, Names.Identity));
                    Add(new Finding(
                        "incremental",
                        $"{world.Implementation} projections differ from their recomputation at {Path(onlyIncremental.Concat(onlyRecomputed))}",
                        step,
                        $"at {world.Implementation} {site}:{Environment.NewLine}  incremental only: {string.Join(Environment.NewLine + "    ", onlyIncremental)}{Environment.NewLine}  recomputed only: {string.Join(Environment.NewLine + "    ", onlyRecomputed)}"));
                }
            }
        }

        private static string Path(IEnumerable<string> lines) =>
            lines.Select(l => l.Split(['[', ' ', '='], 2)[0]).FirstOrDefault() ?? "?";

        // ---- Comparison 2: product against model --------------------------------------------------

        /// <summary>
        /// Finding 112: the purges of one expunge of several entities are paired by the entity each
        /// purges, not by their place, and their coordinates and HLCs print as one token per expunge.
        /// X-4 orders them by identifier, and each implementation mints its own identifiers for the
        /// entities a history creates; the order is checked in each world (<see cref="CheckExpungeOrder"/>).
        /// </summary>
        private async Task PairExpunge(Step step, StepResult p, StepResult m)
        {
            var token = "x" + step.Id.ToString(CultureInfo.InvariantCulture);
            _pairing.Context = "a batch of purges at step " + step.Id.ToString(CultureInfo.InvariantCulture);
            switch (step)
            {
                case ExpungeStep or ExpungeConversationsOfStep when product.Site(step is ExpungeStep e ? e.Site : ((ExpungeConversationsOfStep)step).Site) is { } site
                    && p.Outcome is WriteOutcome<ExpungeResult> po && m.Outcome is WriteOutcome<ExpungeResult> mo:
                    // Round fourteen: a principal's conversations are purged one by one too, in an order the
                    // contract does not fix.
                    await PairBatch(site, po.Changes.Select(c => c.Id), mo.Changes.Select(c => c.Id), token, expunge: true,
                        named: step is ExpungeStep named ? (NamedPlaces(product, named), NamedPlaces(model!, named)) : null);
                    break;
                case RaceStep { Second: ExpungeStep expunge } when product.Site(expunge.Site) is { } site
                    && p.Outcome is RaceOutcome pr && m.Outcome is RaceOutcome mr && pr.Runs.Count == mr.Runs.Count:
                    // An expunge raced against a write (round eight): it may stop part-way, and its purges, like any
                    // expunge's, follow identifiers each world mints as its own.
                    for (var i = 0; i < pr.Runs.Count; i++)
                    {
                        if (pr.Runs[i].Second is WriteOutcome<ExpungeResult> rpo && mr.Runs[i].Second is WriteOutcome<ExpungeResult> rmo)
                        {
                            await PairBatch(site, rpo.Changes.Select(c => c.Id), rmo.Changes.Select(c => c.Id), token + "." + i.ToString(CultureInfo.InvariantCulture), expunge: true,
                                named: (NamedPlaces(product, expunge), NamedPlaces(model!, expunge)));
                        }
                    }

                    break;
                case RunJobStep { Job: SiteJob.Retention } run when product.Site(run.Site) is { } site
                    && _logBefore is { } before:
                    // A retention run purges several entities in an order of identifiers too, each with its audit event.
                    await PairBatch(site, await LoggedSince(product, site, before.Product), await LoggedSince(model!, site, before.Model), token);
                    break;
            }
        }

        private (long Product, long Model)? _logBefore;

        private static async Task<long> LastOwnSequence(WorldRun world, SiteRef site)
        {
            if (!await world.IsRunning(site))
            {
                return long.MaxValue;
            }

            var incarnation = (await world.Observe.Replication(site)).CurrentIncarnation;
            return (await world.Observe.Log(site)).Changes.Where(c => c.Envelope.Coordinates.Incarnation == incarnation)
                .Select(c => c.Envelope.Coordinates.Sequence.Value).DefaultIfEmpty(0).Max();
        }

        private static async Task<IEnumerable<ChangeId>> LoggedSince(WorldRun world, SiteRef site, long before)
        {
            var incarnation = (await world.Observe.Replication(site)).CurrentIncarnation;
            return [.. (await world.Observe.Log(site)).Changes
                .Where(c => c.Envelope.Coordinates.Incarnation == incarnation && c.Envelope.Coordinates.Sequence.Value > before)
                .Select(c => c.Envelope.Id)];
        }

        /// <summary>
        /// The changes of one batch of purges, paired across the worlds by what each concerns (a purge by its
        /// entity, an audit event by its target) and printed at one token instead of their coordinates and HLCs.
        /// </summary>
        /// <summary>
        /// Round fifteen (M9, decision 62): X-7 fixes the order of an expunge's purges in full. They are issued in
        /// three classes, first every named entity that is not a page, a document or a project, then the pages and
        /// documents, then the projects, each class in the order named, an entity named twice purged once; a project's
        /// own content is purged before it, its pages then its documents, each kind by identifier (X-4). So every
        /// named entity's purge has one place, the same in both worlds: it is labelled by its first place among the
        /// targets. A project's content is labelled by its own name: since round fifteen (ruling F1) the worlds mint
        /// identifiers of one millisecond in the order the history gives, so X-4's order of identifiers is the same in
        /// both, and decision 52's allowance (finding 112: that content compared by its kind alone) is gone. A
        /// principal's conversations are purged in an order the contract does not fix (none given): by kind alone.
        /// </summary>
        private static Dictionary<Guid, string> NamedPlaces(WorldRun world, ExpungeStep expunge)
        {
            var places = new Dictionary<Guid, string>();
            for (var i = 0; i < expunge.Targets.Length; i++)
            {
                if (world.Entities.TryGetValue(expunge.Targets[i], out var entity))
                {
                    places.TryAdd(entity.Id.Value, "named " + i.ToString(CultureInfo.InvariantCulture));
                }
            }

            return places;
        }

        private async Task PairBatch(SiteRef site, IEnumerable<ChangeId> productIds, IEnumerable<ChangeId> modelIds, string token, bool expunge = false,
            (Dictionary<Guid, string> Product, Dictionary<Guid, string> Model)? named = null)
        {
            var pBatch = await EnvelopesOf(product, site, productIds);
            var mBatch = await EnvelopesOf(model!, site, modelIds);
            if (pBatch.Count(e => e.Operation == OperationKind.Purge) < 2 || pBatch.Count != mBatch.Count)
            {
                return;
            }

            // An audit event is keyed by its target alone, the first entity its payload names after the site:
            // the two implementations write different details beside it (round eleven, n1: one names the
            // project a page was purged for, the other does not), so the whole payload pairs nothing.
            string KeyOf(ChangeEnvelope e, Names names) => e.Type + ":" + (e.Operation == OperationKind.Purge
                ? names.Of(e.EntityId.Value)
                : e.Payload is not { } payload ? "?"
                : e.EntityType == EntityKind.AuditEvent
                    ? Canon.GuidsIn(payload).Select(names.Of).FirstOrDefault(n => !n.StartsWith("site", StringComparison.Ordinal)) ?? "?"
                    : string.Join(",", Canon.GuidsIn(payload).Select(names.Of)) + (Canon.GuidsIn(payload).Any() ? string.Empty : "?"));

            foreach (var pe in pBatch)
            {
                var key = KeyOf(pe, _pairing.Product);
                if (!key.EndsWith('?') && mBatch.FirstOrDefault(me => KeyOf(me, _pairing.Model) == key) is { } partner)
                {
                    _pairing.Pair(pe.Id.Value, partner.Id.Value);
                    _pairing.Pair(pe.EntityId.Value, partner.EntityId.Value);
                }
            }

            foreach (var (batch, names, places) in new[] { (pBatch, _pairing.Product, named?.Product), (mBatch, _pairing.Model, named?.Model) })
            {
                foreach (var change in batch)
                {
                    names.BlurredCoordinates[change.Coordinates] = token;
                    names.BlurredHlcs[change.Hlc] = token;
                    if (expunge)
                    {
                        // R4 and M9: an expunge's purges are compared in full order, each named entity by its place among the
                        // targets and a project's content by its kind (NamedPlaces); a principal's conversations as a multiset.
                        // Round fifteen (F1): a project's pages and documents order by identifiers minted in the order the
                        // history gives in both worlds, so each is labelled by its own name and the order compared in full.
                        var label = places is null ? "purged"
                            : places.TryGetValue(change.EntityId.Value, out var place) ? place
                            : (change.EntityType == EntityKind.Page || change.EntityType == EntityKind.Document) && names.TryGet(change.EntityId.Value, out var name) ? name
                            : change.EntityType.ToString();
                        names.OrderKinds[change.Id.Value] = change.Operation == OperationKind.Purge ? "purge " + label : change.Type.ToString();
                        if (change.Operation == OperationKind.Purge)
                        {
                            names.OrderKinds[change.EntityId.Value] = label;
                        }
                    }
                }
            }
        }

        private static async Task<List<ChangeEnvelope>> EnvelopesOf(WorldRun world, SiteRef site, IEnumerable<ChangeId> ids)
        {
            var wanted = ids.ToHashSet();
            return [.. (await world.Observe.Log(site)).Changes.Select(c => c.Envelope).Where(e => wanted.Contains(e.Id)).OrderBy(e => e.Coordinates.Sequence.Value)];
        }

        private static async Task<List<ChangeEnvelope>> PurgesOf(WorldRun world, SiteRef site, WriteOutcome<ExpungeResult> outcome)
        {
            var ids = outcome.Changes.Select(c => c.Id).ToHashSet();
            return [.. (await world.Observe.Log(site)).Changes.Select(c => c.Envelope)
                .Where(e => ids.Contains(e.Id) && e.Operation == OperationKind.Purge)
                .OrderBy(e => e.Coordinates.Sequence.Value)];
        }

        /// <summary>
        /// Invariant X-4 (decision 50, finding 75): an expunge of a project purges the pages it holds, then the
        /// documents, each kind in ascending order of identifier (as RFC 9562 byte strings, which is the
        /// order of the canonical text), then the project. Since round fifteen (M9, decision 62) the whole order
        /// of an expunge of named entities too: X-7's three classes, each in the order named. Not checked: the
        /// order of a principal's conversations, and of what retention purges (X-3), which no rule fixes.
        /// </summary>
        private async Task CheckExpungeOrder(WorldRun world, Step step, StepResult result)
        {
            if (step is not ExpungeStep expunge
                || result.Outcome is not WriteOutcome<ExpungeResult> { IsCommitted: true } outcome
                || world.Site(expunge.Site) is not { } site)
            {
                return;
            }

            // Round fifteen (M9): X-7's three classes, each in the order named, an entity named twice purged once; before
            // each project its content not named, pages then documents, each kind in ascending order of identifier (X-4).
            var named = expunge.Targets.Where(world.Entities.ContainsKey).Select(t => world.Entities[t]).Distinct().ToList();
            static int Class(EntityRef e) => e.Kind == EntityKind.Project ? 2 : e.Kind == EntityKind.Page || e.Kind == EntityKind.Document ? 1 : 0;
            var ids = named.Select(e => e.Id.Value).ToHashSet();
            var purges = await PurgesOf(world, site, outcome);
            var at = 0;
            void Wrong(string what) =>
                Add(new Finding("invariant", $"{world.Implementation} X-4 an expunge purged out of order", step.Id, $"{site} {what}"));
            string Seen() => at < purges.Count ? $"{purges[at].EntityType}:{purges[at].EntityId.Value:D}" : "nothing";
            foreach (var target in named.Where(e => Class(e) == 0).Concat(named.Where(e => Class(e) == 1)).Concat(named.Where(e => Class(e) == 2)))
            {
                if (target.Kind == EntityKind.Project)
                {
                    static int Rank(EntityKind kind) => kind == EntityKind.Page ? 0 : kind == EntityKind.Document ? 1 : 2;
                    ChangeEnvelope? last = null;
                    while (at < purges.Count && !ids.Contains(purges[at].EntityId.Value))
                    {
                        var b = purges[at];
                        if (Rank(b.EntityType) == 2
                            || (last is { } a && (Rank(a.EntityType) > Rank(b.EntityType)
                                || (Rank(a.EntityType) == Rank(b.EntityType) && string.CompareOrdinal(a.EntityId.Value.ToString("D"), b.EntityId.Value.ToString("D")) > 0))))
                        {
                            Wrong($"purged {b.EntityType}:{b.EntityId.Value:D} out of the order of {target}'s content" + (last is { } l ? $", after {l.EntityType}:{l.EntityId.Value:D}" : string.Empty));
                            return;
                        }

                        last = b;
                        at++;
                    }
                }

                if (at >= purges.Count || purges[at].EntityId.Value != target.Id.Value)
                {
                    Wrong($"purged {Seen()} where the named {target.Kind}:{target.Id.Value:D} comes");
                    return;
                }

                at++;
            }

            if (at < purges.Count)
            {
                Wrong($"purged {Seen()} after every named entity");
            }
        }

        private async Task PairOutcomes(StepResult p, StepResult m)
        {
            _pairing.Context = "the outcomes of the step";
            _pairing.Walk(p.Outcome is ConvergeOutcome pc ? pc.Outcomes.Where(o => o is not (DeliveryReport or ValueList<DeliveryReport>)).ToList() : p.Outcome is DeliveryReport or ValueList<DeliveryReport> ? null : p.Outcome,
                m.Outcome is ConvergeOutcome mc ? mc.Outcomes.Where(o => o is not (DeliveryReport or ValueList<DeliveryReport>)).ToList() : m.Outcome is DeliveryReport or ValueList<DeliveryReport> ? null : m.Outcome);
            _pairing.Context = "the entity of a symbol";
            foreach (var symbol in product.Entities.Keys)
            {
                if (model!.Entities.TryGetValue(symbol, out var me))
                {
                    _pairing.Pair(product.Entities[symbol].Id.Value, me.Id.Value);
                }
            }

            await Task.CompletedTask;
        }

        /// <summary>
        /// Pairs the incarnation each instance writes under, then every change both worlds store at
        /// the same coordinates, and the entity it concerns.
        /// </summary>
        private async Task PairObservations()
        {
            var sites = product.Sim.Sites.Intersect(model!.Sim.Sites).ToList();
            _pairing.Context = "the current incarnations and boots";
            foreach (var site in sites)
            {
                var pr = await product.Observe.Replication(site);
                var mr = await model.Observe.Replication(site);

                // R4 of the review, benign by construction: an instance refused by the pruned-history check or
                // loaded and not adopted has no incarnation defined (E11), so what it shows as current is not paired.
                if (NoIncarnation(product, site, pr) || NoIncarnation(model, site, mr))
                {
                    continue;
                }

                _pairing.Pair(pr.CurrentIncarnation.Value, mr.CurrentIncarnation.Value);
                _pairing.Walk(pr.Clocks.Boot, mr.Clocks.Boot);
            }

            foreach (var site in sites)
            {
                var pl = await product.Observe.Log(site);
                var ml = await model.Observe.Log(site);
                var byCoordinates = new Dictionary<string, StoredChange>(StringComparer.Ordinal);
                foreach (var stored in ml.Changes)
                {
                    // R4: the changes of one batch of purges print their coordinates as one token and are paired by
                    // what each concerns (PairBatch); as keys here they would all collide.
                    // R4, benign by construction: forged coordinates are each implementation's choice and print
                    // alike (E4), so two forgeries from one origin collide as keys; a forgery is paired by its outcome.
                    if (!_pairing.Model.BlurredCoordinates.ContainsKey(stored.Envelope.Coordinates) && !IsForged(stored.Envelope.Coordinates.Sequence.Value))
                    {
                        byCoordinates[Canon.Render(stored.Envelope.Coordinates, _pairing.Model)] = stored;
                    }
                }

                _pairing.Context = $"the change at the same coordinates at {site}";
                foreach (var stored in pl.Changes)
                {
                    if (_pairing.Product.BlurredCoordinates.ContainsKey(stored.Envelope.Coordinates) || IsForged(stored.Envelope.Coordinates.Sequence.Value))
                    {
                        continue;
                    }

                    if (byCoordinates.TryGetValue(Canon.Render(stored.Envelope.Coordinates, _pairing.Product), out var other)
                        && !Canon.Render(stored.Envelope.Coordinates, _pairing.Product).Contains('?', StringComparison.Ordinal))
                    {
                        _pairing.Pair(stored.Envelope.Id.Value, other.Envelope.Id.Value);
                        _pairing.Pair(stored.Envelope.EntityId.Value, other.Envelope.EntityId.Value);
                        _pairing.Walk(stored.Envelope.PurgeRoot, other.Envelope.PurgeRoot);
                        _pairing.Walk(stored.Envelope.RevisionGraph, other.Envelope.RevisionGraph);
                        _pairing.Walk(stored.Envelope.PurgedRevision, other.Envelope.PurgedRevision);
                        if (stored.Envelope.ActorId is { } pa && other.Envelope.ActorId is { } ma)
                        {
                            _pairing.Pair(pa.Value, ma.Value);
                        }
                    }
                }
            }
        }

        private async Task CompareWorlds(Step step, StepResult p, StepResult m)
        {
            // The outcome of the step.
            if (p.Skipped != m.Skipped)
            {
                Add(new Finding("product-model", "one world skipped the step", step.Id, $"product: {p.Skipped ?? "performed"}; model: {m.Skipped ?? "performed"}"));
                return;
            }

            if (p.Outcome is RaceOutcome pr && m.Outcome is RaceOutcome mr)
            {
                // Each implementation yields at its own transactions, so one seed schedules the two differently; the
                // model's race was run again until it gave the product's outcome (R1), and is compared as one, but
                // for the schedules, which are each implementation's.
                CompareOutcome(step.Id, "outcome", WithoutSchedules(pr), WithoutSchedules(mr));
            }
            else if (p.Outcome is JobReport { GenerationsCollected.Count: > 0 } pj && m.Outcome is JobReport mj && p.Action is RunJob { Site: var jobSite })
            {
                // Ruling F-4 (round eighteen, part ten, seed 1466): F2 carried through to collection. Which of the tied
                // generations of a source a site collects follows from its own identifiers; each world is held to them
                // (CollectedAgainstTies) and the collection of such a generation is left out of the comparison.
                var productTied = await CollectedAgainstTies(product, step.Id, jobSite, pj);
                var modelTied = await CollectedAgainstTies(model!, step.Id, jobSite, mj);
                if (productTied.Count + modelTied.Count > 0)
                {
                    report.Coverage.Count(TiesKey);
                    if (_collectionBefore is { } before && before.Site == jobSite)
                    {
                        await NoteTiedRemovals(product, jobSite, productTied, before.Product, before.ProductRemovals);
                        await NoteTiedRemovals(model!, jobSite, modelTied, before.Model, before.ModelRemovals);
                    }
                }

                CompareOutcome(step.Id, "outcome",
                    pj with { GenerationsCollected = new ValueList<EntityRef>(pj.GenerationsCollected.Where(g => !productTied.Contains(g))) },
                    mj with { GenerationsCollected = new ValueList<EntityRef>(mj.GenerationsCollected.Where(g => !modelTied.Contains(g))) });
            }
            else
            {
                CompareOutcome(step.Id, "outcome", p.Outcome, m.Outcome);
            }

            // What every instance holds and says.
            foreach (var site in product.Sim.Sites.Union(model!.Sim.Sites))
            {
                if (!product.Sim.Sites.Contains(site) || !model.Sim.Sites.Contains(site))
                {
                    Add(new Finding("product-model", "instances differ", step.Id, $"{site} exists in one world only"));
                    continue;
                }

                var productReplication = await product.Observe.Replication(site);
                var modelReplication = await model.Observe.Replication(site);
                await FollowRuleVersions(step, p.Outcome, site, productReplication, modelReplication);
                if (NoIncarnation(product, site, productReplication) || NoIncarnation(model, site, modelReplication))
                {
                    // Exclusion E11 (decision 51, finding 86): an instance refused by the pruned-history check, or
                    // loaded and not adopted, shows nothing defined but its restore step and its alert; that it
                    // refuses every write and takes part in no exchange is compared in the outcomes. Decision 73 (round
                    // eighteen): such an instance shows no current incarnation, so that is compared too, and nothing more.
                    // P1A-0 (I-10, decision 94): a restore that stopped before its adoption because its loaded rows had gone back
                    // shows that mode and its alert as well, which the contract defines there.
                    CompareLines(step.Id, site, "Replication",
                        new { productReplication.RestoreStep, CurrentIncarnation = Shown(productReplication.CurrentIncarnation), GoneBack = productReplication.Mode == SiteMode.GoneBack },
                        new { modelReplication.RestoreStep, CurrentIncarnation = Shown(modelReplication.CurrentIncarnation), GoneBack = modelReplication.Mode == SiteMode.GoneBack });
                    report.Coverage.Count("E11 current incarnation compared");
                    _e11Seen.Add(site);
                    CompareLines(step.Id, site, "Report", PrunedHistoryAlerts(await product.Observe.Report(site)), PrunedHistoryAlerts(await model.Observe.Report(site)));
                    continue;
                }

                if ((_e11Seen.Contains(site) || _e11Descendants.Contains((Implementation.Product, site)) || _e11Descendants.Contains((Implementation.Model, site))) && _e11Left.Add(site))
                {
                    report.Coverage.Count(E11Left);
                }

                var productState = await product.Observe.State(site);
                var modelState = await model.Observe.State(site);
                var productTies = ConfigurationTies(productState);
                var modelTies = ConfigurationTies(modelState);
                CheckConfigurationTies(product, step.Id, site, productState, productTies);
                CheckConfigurationTies(model, step.Id, site, modelState, modelTies);
                if (productTies.Count + modelTies.Count > 0)
                {
                    report.Coverage.Count(TiesKey);
                }

                CompareLines(step.Id, site, "State", WithoutTies(WithoutProbes(productState), productTies), WithoutTies(WithoutProbes(modelState), modelTies));
                CompareLines(step.Id, site, "Report", await product.Observe.Report(site), await model.Observe.Report(site));
                CompareLines(step.Id, site, "Replication", productReplication, modelReplication);
                if (step is ConvergeStep || step.Id == report.History.Steps[^1].Id)
                {
                    var productLog = await product.Observe.Log(site);
                    var modelLog = await model.Observe.Log(site);
                    CountPurgedSecondWrites(site, productLog);
                    CompareLines(step.Id, site, "Log", Marked(_pairing.Product, () => LogView(productLog, _pairing.Product)), Marked(_pairing.Model, () => LogView(modelLog, _pairing.Model)), preRendered: true);
                    CompareLines(step.Id, site, "Derived", WithoutTies(await DerivedView(product, site), productState, productTies, site, Implementation.Product), WithoutTies(await DerivedView(model, site), modelState, modelTies, site, Implementation.Model));
                    CompareLines(step.Id, site, "Removals",
                        Removals(WithoutTiedCollections(Implementation.Product, site, await product.Observe.Removals(site))),
                        Removals(WithoutTiedCollections(Implementation.Model, site, await model.Observe.Removals(site))));
                }
                else if (p.Outcome is DeliveryReport delivery && delivery.Puller == site && delivery.Delivered.Any(IsMessageCreation))
                {
                    // Decision 145: the form a message's change is shown in before the purge comes is gone by the end, so the log is compared at the step that brings one.
                    var productLog = await product.Observe.Log(site);
                    var modelLog = await model.Observe.Log(site);
                    CompareLines(step.Id, site, "Log", Marked(_pairing.Product, () => LogView(productLog, _pairing.Product)), Marked(_pairing.Model, () => LogView(modelLog, _pairing.Model)), preRendered: true);
                }
                else if (step is PublishEmbeddingsStep set && product.Site(set.Site) == site)
                {
                    // G-7 (decision 158): what a site's own publication does to its queue for local embedding is gone by the end where a later publication or pass puts it right, so the queue is
                    // compared at the publication.
                    CompareLines(step.Id, site, "Derived.DueForLocalEmbedding",
                        WithoutTies(await product.Observe.Derived(site), productState, productTies, site, Implementation.Product).DueForLocalEmbedding,
                        WithoutTies(await model.Observe.Derived(site), modelState, modelTies, site, Implementation.Model).DueForLocalEmbedding);
                }
            }
        }

        /// <summary>The coverage key of ruling F2 and, since round eighteen's part ten, of F-4.</summary>
        private const string TiesKey = "Excluded: P-8 decided by configuration identifiers each implementation derives its own way";

        /// <summary>
        /// Ruling F-4: of the generations a chunk collection at <paramref name="site"/> reports collected, those of a source whose
        /// lexically active generation P-8 decides by configuration identifier in this world's own state. A world that
        /// collected the very generation its own P-8 names lexically active, of a source current in that state, is
        /// reported (ruling F-11).
        /// </summary>
        private async Task<HashSet<EntityRef>> CollectedAgainstTies(WorldRun world, int step, SiteRef site, JobReport job)
        {
            var state = await world.Observe.State(site);
            var ties = ConfigurationTies(state);
            var tied = new HashSet<EntityRef>();
            foreach (var generation in job.GenerationsCollected)
            {
                if (state.Registers.Generations.TryGetValue(generation.Id, out var view) && ties.TryGetValue(view.Source.Id, out var named))
                {
                    tied.Add(generation);
                    if (!_tiedCollected.TryGetValue(site, out var sources))
                    {
                        _tiedCollected[site] = sources = [];
                    }

                    sources.Add(Canon.Render(view.Source, world.Implementation == Implementation.Product ? _pairing.Product : _pairing.Model));

                    // Ruling F-11 (round eighteen, part fourteen b, seeds 3206 and 3454), G-6: "Lexical activity is over a
                    // current source, live or not". A source no longer current has no lexically active generation to keep,
                    // and its generations go once the minimum age has passed; only a current one is held to its P-8. A
                    // source the projection does not hold is still reported.
                    var current = !state.Projections.Sources.TryGetValue(view.Source.Id, out var projection) || projection.IsCurrent;
                    if (named == generation && current)
                    {
                        Add(new Finding("invariant", $"{world.Implementation} collected the generation its own P-8 names lexically active", step,
                            $"at {site} the source {Canon.Render(view.Source, Names.Identity)} had {Canon.Render(generation, Names.Identity)} collected, which P-8 names by this world's configuration identifiers"));
                    }
                }
            }

            return tied;
        }

        /// <summary>
        /// Ruling F-4: per instance, the tied sources (as both worlds print them) at which either world's chunk collection
        /// collected a tied generation; what that left of their chunks and vectors is not compared.
        /// </summary>
        private readonly Dictionary<SiteRef, HashSet<string>> _tiedCollected = [];

        /// <summary>
        /// Ruling F-6 (round eighteen, part twelve, seed 1466): F-4 carried to the record of removals. Per world and instance, each
        /// chunk collection that collected a tied generation there: the stretch of the record it wrote, and how many of the removals
        /// in it were of the chunks and of the vectors of those tied generations. Those are left out of the comparison of the record;
        /// every other removal is compared as before.
        /// </summary>
        private readonly Dictionary<(Implementation, SiteRef), List<TiedStretch>> _tiedRemovals = [];

        private sealed record TiedStretch(int Start, int End, int Chunks, int Vectors);

        /// <summary>Ruling F-6: the instance a chunk collection ran at, with what each world held there before it ran.</summary>
        private (SiteRef Site, DerivedDataState Product, int ProductRemovals, DerivedDataState Model, int ModelRemovals)? _collectionBefore;

        /// <summary>
        /// Ruling F-6: what the exclusion knew of an instance when a backup or a seed export was taken of it, per world, to follow
        /// the rows an instance restored or seeded from it inherits: the tied sources collected there, the record of removals then,
        /// and the stretches of it that F-6 leaves out.
        /// </summary>
        private readonly Dictionary<(Implementation, string), TiedLineage> _tiedTaken = [];

        private sealed record TiedLineage(HashSet<string>? Sources, ValueList<RowRemoval> Removals, List<TiedStretch> Stretches);

        /// <summary>
        /// Ruling F-6: the number of chunks of each output the history publishes, by the output's hash (G-1, G-3:
        /// <see cref="PublishedOutput"/>), which is how many chunk rows a site holds for a generation whose chunks it holds under that hash.
        /// </summary>
        private Dictionary<ContentHash, int> ChunkCounts() => _chunkCounts ??= report.History.Steps.OfType<PublishGenerationStep>()
            .Select(s => (Hash: PublishedOutput.HashOf(s.Chunks), s.Chunks.Length))
            .GroupBy(o => o.Hash).ToDictionary(g => g.Key, g => g.First().Length);

        private Dictionary<ContentHash, int>? _chunkCounts;

        /// <summary>
        /// Ruling F-6: notes, at the instance a chunk collection ran at, the removals it recorded of the chunks and vectors of the
        /// tied generations this world collected: as many chunk rows as the generation's held output has chunks (a held output the
        /// history does not publish is not left out), and as many vectors as that output had there before the job less after it.
        /// </summary>
        private async Task NoteTiedRemovals(WorldRun world, SiteRef site, HashSet<EntityRef> tied, DerivedDataState before, int removalsBefore)
        {
            if (tied.Count == 0)
            {
                return;
            }

            var after = await world.Observe.Derived(site);
            var removals = await world.Observe.Removals(site);
            var counts = ChunkCounts();
            var chunks = 0;
            var outputs = new HashSet<ContentHash>();
            foreach (var generation in tied)
            {
                if (before.Generations.TryGetValue(generation.Id, out var held) && held.ChunksPresent && held.ChunksHash is { } hash)
                {
                    chunks += counts.GetValueOrDefault(hash);
                    outputs.Add(hash);
                }
            }

            var vectors = outputs.Sum(h => before.Embeddings.Values.Count(e => e.OutputHash == h) - after.Embeddings.Values.Count(e => e.OutputHash == h));
            TiedStretches(world.Implementation, site).Add(new TiedStretch(removalsBefore, removals.Count, chunks, Math.Max(0, vectors)));
        }

        private List<TiedStretch> TiedStretches(Implementation implementation, SiteRef site) =>
            _tiedRemovals.TryGetValue((implementation, site), out var stretches) ? stretches : _tiedRemovals[(implementation, site)] = [];

        /// <summary>
        /// Ruling F-6: a world's record of removals at an instance as compared: in each stretch a collection of tied generations
        /// wrote, as many removals of chunks and of vectors as F-6 noted for it are left out (the record is compared as a multiset,
        /// and the rows of chunks and vectors are each implementation's identifiers, so which of them goes does not matter). A
        /// stretch the record no longer holds whole leaves nothing out.
        /// </summary>
        private ValueList<RowRemoval> WithoutTiedCollections(Implementation implementation, SiteRef site, ValueList<RowRemoval> removals)
        {
            if (!_tiedRemovals.TryGetValue((implementation, site), out var stretches))
            {
                return removals;
            }

            var dropped = new HashSet<int>();
            foreach (var stretch in stretches.Where(s => s.End <= removals.Count))
            {
                Drop(stretch, EntityKind.Chunk, stretch.Chunks);
                Drop(stretch, EntityKind.Embedding, stretch.Vectors);
            }

            if (dropped.Count > 0)
            {
                report.Coverage.Count(TiedRemovals);
            }

            return dropped.Count == 0 ? removals : new ValueList<RowRemoval>(removals.Where((_, i) => !dropped.Contains(i)));

            void Drop(TiedStretch stretch, EntityKind kind, int count)
            {
                foreach (var i in Enumerable.Range(stretch.Start, stretch.End - stretch.Start)
                    .Where(i => !dropped.Contains(i) && removals[i].Cause == RemovalKind.DerivedRows && removals[i].Row is { } row && row.Kind == kind).Take(count).ToList())
                {
                    dropped.Add(i);
                }
            }
        }

        /// <summary>
        /// Ruling F-6: what the exclusion knows of the tie follows the rows an instance inherits. A backup or seed export taken of an
        /// instance takes what F-4 and F-6 know of it then; the instance restored or seeded from it inherits the tied sources, and
        /// the stretches of the record of removals where its own record begins with the record taken.
        /// </summary>
        private async Task CarryTies(WorldRun world, Step step, object? outcome)
        {
            switch (step)
            {
                case TakeBackupStep take when world.Site(take.Site) is { } site:
                    await TakeTies(world, site, "backup " + take.Sym);
                    break;
                case ExportSeedStep export when world.Site(export.Site) is { } site:
                    await TakeTies(world, site, "seed " + export.Sym, seed: true);
                    break;
                case RestoreBackupStep restore when Accepted(outcome) && world.BackupSite(restore.Backup) is { } name && world.Site(name) is { } restored:
                    await InheritTies(world, restored, "backup " + restore.Backup);
                    break;
                case SeedSiteStep seed when Accepted(outcome) && world.Site(seed.Rebuild) is { } seeded:
                    await InheritTies(world, seeded, "seed " + seed.Seed);
                    break;
                case ConvergeStep when outcome is ConvergeOutcome converged:
                    // What the convergence point made itself (a seed exported to replace a site, a backup restored again) carries
                    // the same as the steps do; read at the end of the point, which only adds to what the exporter knew.
                    for (var i = 0; i < converged.Actions.Count; i++)
                    {
                        switch (converged.Actions[i], converged.Outcomes[i])
                        {
                            case (SeedSite made, RestoreReport report) when Accepted(report):
                                // The export itself is made outside the actions listed; the seed names its exporter.
                                await TakeTies(world, made.Seed.Exporter, "converge seed " + made.Seed, seed: true);
                                await InheritTies(world, report.Instance, "converge seed " + made.Seed);
                                break;
                            case (RestoreBackup again, RestoreReport report) when Accepted(report) && world.BackupSym(again.Backup) is { } sym:
                                await InheritTies(world, report.Instance, "backup " + sym);
                                break;
                        }
                    }

                    break;
            }
        }

        private async Task TakeTies(WorldRun world, SiteRef site, string key, bool seed = false)
        {
            var sources = _tiedCollected.GetValueOrDefault(site);
            if (seed)
            {
                // Seed 100282: a seed carries the chunks of the active generation of a source only (G-6), and at a source whose
                // generations tie on configuration identifiers each world's own P-8 names another active generation, so each
                // world's seeded instance holds the chunks of another. Every source tied at the exporter passes to the instance
                // seeded, collected there or not.
                var state = await world.Observe.State(site);
                var ties = ConfigurationTies(state);
                var pairing = world.Implementation == Implementation.Product ? _pairing.Product : _pairing.Model;
                var tied = state.Registers.Generations.Values.Where(g => ties.ContainsKey(g.Source.Id)).Select(g => Canon.Render(g.Source, pairing)).ToList();
                if (tied.Count > 0)
                {
                    sources = [.. sources ?? [], .. tied];
                }
            }

            var stretches = _tiedRemovals.GetValueOrDefault((world.Implementation, site));
            if (sources is null && stretches is null)
            {
                _tiedTaken.Remove((world.Implementation, key));
                return;
            }

            _tiedTaken[(world.Implementation, key)] = new TiedLineage(sources is null ? null : [.. sources],
                stretches is null ? ValueList<RowRemoval>.Empty : await world.Observe.Removals(site), stretches is null ? [] : [.. stretches]);
        }

        private async Task InheritTies(WorldRun world, SiteRef site, string key)
        {
            if (!_tiedTaken.TryGetValue((world.Implementation, key), out var taken))
            {
                return;
            }

            if (taken.Sources is { } sources)
            {
                if (!_tiedCollected.TryGetValue(site, out var held))
                {
                    _tiedCollected[site] = held = [];
                }

                held.UnionWith(sources);
            }

            if (taken.Stretches.Count > 0)
            {
                var removals = await world.Observe.Removals(site);
                if (removals.Count >= taken.Removals.Count && removals.Take(taken.Removals.Count).SequenceEqual(taken.Removals))
                {
                    TiedStretches(world.Implementation, site).AddRange(taken.Stretches);
                }
            }
        }

        /// <summary>F2: where P-8 falls to <c>ConfigId</c>, the generation a world chose is the one P-8 names by that world's identifiers.</summary>
        private void CheckConfigurationTies(WorldRun world, int step, SiteRef site, ReplicatedState state, Dictionary<EntityId, EntityRef> ties)
        {
            foreach (var (source, named) in ties)
            {
                if (state.Projections.Sources.TryGetValue(source, out var projection) && projection.LexicallyActiveGeneration is { } chosen && chosen != named)
                {
                    Add(new Finding("invariant", $"{world.Implementation} P-8 chose against its own configuration identifiers", step,
                        $"at {site} the source {Canon.Render(projection.Source, Names.Identity)} has {Canon.Render(chosen, Names.Identity)} lexically active where P-8 names {Canon.Render(named, Names.Identity)}"));
                }
            }
        }

        /// <summary>F2: the state as compared where P-8 falls to <c>ConfigId</c>: those sources' lexically active generation, and G-5's reading of it, left out.</summary>
        private static ReplicatedState WithoutTies(ReplicatedState state, Dictionary<EntityId, EntityRef> ties) =>
            ties.Count == 0 ? state : state with
            {
                Projections = state.Projections with
                {
                    Sources = new ValueMap<EntityId, SourceProjection>(state.Projections.Sources.Select(s =>
                        KeyValuePair.Create(s.Key, ties.ContainsKey(s.Key) ? s.Value with { LexicallyActiveGeneration = null, EmbeddableIn = ValueSet<EntityRef>.Empty } : s.Value))),
                },
            };

        /// <summary>
        /// F2: derived rows as compared where P-8 falls to <c>ConfigId</c>: what follows from the choice left out for those
        /// sources (which generation is full-text indexed, semantically active or due for local embedding).
        /// </summary>
        private DerivedDataState WithoutTies(DerivedDataState derived, ReplicatedState state, Dictionary<EntityId, EntityRef> ties, SiteRef site, Implementation implementation)
        {
            if (ties.Count == 0)
            {
                return derived;
            }

            var tied = state.Registers.Generations.Values.Where(g => ties.ContainsKey(g.Source.Id)).Select(g => g.Generation.Id).ToHashSet();

            // Ruling F-4: at a tied source where either world's collection collected a tied generation, the chunks each of its
            // tied generations holds, and the vectors of their output, are what each world's own identifiers left; not compared.
            var pairing = implementation == Implementation.Product ? _pairing.Product : _pairing.Model;
            var collectedSources = _tiedCollected.GetValueOrDefault(site);
            var collected = collectedSources is null ? [] : state.Registers.Generations.Values
                .Where(g => ties.ContainsKey(g.Source.Id) && collectedSources.Contains(Canon.Render(g.Source, pairing))).ToList();
            var collectedIds = collected.Select(g => g.Generation.Id).ToHashSet();
            var collectedOutputs = collected.Select(g => g.OutputHash).ToHashSet();
            return derived with
            {
                Generations = new ValueMap<EntityId, HeldGeneration>(derived.Generations.Select(g =>
                    KeyValuePair.Create(g.Key, collectedIds.Contains(g.Key) ? new HeldGeneration(g.Value.Generation, false, false)
                        : tied.Contains(g.Key) ? g.Value with { FullTextIndexed = false } : g.Value))),
                Embeddings = new ValueMap<ChunkInSpace, EmbeddingView>(derived.Embeddings.Where(e => !collectedOutputs.Contains(e.Value.OutputHash))),
                SemanticallyActive = new ValueMap<SourceInSpace, EntityRef>(derived.SemanticallyActive.Where(s => !ties.ContainsKey(s.Key.Source.Id))),
                DueForLocalEmbedding = new ValueSet<SourceInSpace>(derived.DueForLocalEmbedding.Where(s => !ties.ContainsKey(s.Source.Id))),
            };
        }

        /// <summary>
        /// The state as compared: all of it, but the probe vectors of an embedding space, which each
        /// implementation computes as its own (ruling N4: distinct per site; exclusion E6). Which site's
        /// probes were kept (ProbeSiteId) is compared.
        /// </summary>
        private static ReplicatedState WithoutProbes(ReplicatedState state) =>
            state with
            {
                Registers = state.Registers with
                {
                    EmbeddingSpaces = new ValueMap<EntityId, EmbeddingSpaceView>(state.Registers.EmbeddingSpaces.Select(s =>
                        KeyValuePair.Create(s.Key, s.Value with { ProbeVectors = GenerationOutput.EmptyOutputHash }))),

                    // Exclusion E7: a password hash is each implementation's encoding (a salted hash in
                    // the product); its clock, and whether two sites hold the same one, are compared.
                    Credentials = new ValueMap<EntityId, CredentialView>(state.Registers.Credentials.Select(c =>
                        KeyValuePair.Create(c.Key, c.Value with { PasswordHash = c.Value.PasswordHash with { Value = c.Value.PasswordHash.Value.Length == 0 ? string.Empty : "set" } }))),
                },
            };

        /// <summary>
        /// Derived rows as compared: all of them but a vector's content. Exclusion E8 (only generations
        /// lexically active for a current and live source) was dropped in round six: decision 51 has an
        /// applied publication store its chunks whatever its rank, and the one difference it still hid is
        /// finding 101, excused by name.
        /// </summary>
        private static async Task<DerivedDataState> DerivedView(WorldRun world, SiteRef site)
        {
            var derived = await world.Observe.Derived(site);
            // Exclusion E9: a vector's content, which each implementation generates as its own from the set's
            // seed (the contract: "Vectors are generated from VectorSeed"); which vectors, of what text and
            // origin, are compared.
            return derived with
            {
                Embeddings = new ValueMap<ChunkInSpace, EmbeddingView>(derived.Embeddings.Select(e =>
                    KeyValuePair.Create(e.Key, e.Value with { Vector = GenerationOutput.EmptyOutputHash }))),
            };
        }

        /// <summary>Removals as compared: what was removed and why, not the name of the table (exclusion E5), which is each implementation's.</summary>
        /// <summary>An identifier neither world mints, so it prints as "?" in both.</summary>
        private static readonly EntityId UnpairedEmbedding = new(new Guid("e0000000-0000-4000-8000-000000000001"));

        private static List<RowRemoval> Removals(ValueList<RowRemoval> removals) =>
            [.. removals.Select(r => r with
            {
                Table = "-",

                // Decision 53: an embedding row's identifier is each implementation's, named from its chunk and
                // space; the removal is compared by kind, cause and count.
                Row = r.Row is { Kind: var kind } && kind == EntityKind.Embedding ? new EntityRef(EntityKind.Embedding, UnpairedEmbedding) : r.Row,
            })];

        /// <summary>
        /// Exclusion E11 (decision 51, finding 86; it replaces E10): an instance refused by the pruned-history
        /// check, or loaded and not adopted, can only be seeded or restored again. Of it only its restore step, its alert
        /// of pruned history and, since decision 73, its current incarnation (none) are compared.
        /// </summary>
        private static bool NoIncarnation(WorldRun world, SiteRef site, ReplicationState state) =>
            !world.HasAdopted(site) || state.RestoreStep == RestoreStep.PrunedHistory;

        /// <summary>
        /// What E11 compares of an instance's current incarnation (decision 73): none, or the incarnation it names, which is
        /// not paired at such an instance and so prints through the pairing as whatever it is.
        /// </summary>
        private static object Shown(IncarnationId incarnation) => incarnation == default ? "none" : incarnation;

        /// <summary>What E11 leaves of the report: the alert of pruned history, and since P1A-0 that of having gone back.</summary>
        private static List<Alert> PrunedHistoryAlerts(SiteReport report) =>
            [.. report.Alerts.Where(a => a.Kind is AlertKind.PrunedHistory or AlertKind.GoneBack)];

        /// <summary>
        /// The log as compared: every row with its form, envelope and disposition. Since round fifteen (ruling F5) an
        /// exchange of several streams is compared like any other: R5's exception for streams whose order differed
        /// between the worlds by construction is gone, the worlds' incarnations ordering as they were adopted. The held form of
        /// a change that a forged second write delivered, left out from round eighteen on (seed 1213), is compared again: both
        /// worlds forge it with the payload of its kind. Since P1A-1 the files a change names (K-5) are compared too.
        /// </summary>
        private static List<string> LogView(ChangeLogState log, Names names) =>
            [.. log.Changes.Select(c =>
            {
                var id = Canon.Render(c.Envelope.Id, names);
                var disposition = Canon.Render(c.Disposition, names);
                var e = c.Envelope;
                if (e.Hlc.PhysicalMilliseconds == names.BuildMilliseconds)
                {
                    // Exclusion E3: a change the world's build logged is compared by its place and type only.
                    return $"build change {Canon.Render(e.Coordinates, names)} {e.Type} {c.Form}";
                }

                var envelope = string.Join(" ", [
                    id, Canon.Render(e.Coordinates, names), Canon.Render(e.Hlc, names), Canon.Render(e.CreatedAt, names), Canon.Render(e.Entity, names), e.Type.ToString(),
                    "stub " + Canon.Render(e.IsStub, names), "scope " + Canon.Render(e.PurgeScope, names), "deps " + Canon.Render(e.Dependencies, names),
                    "actor " + Canon.Render(e.ActorId, names), "graph " + Canon.Render(e.RevisionGraph, names), "removal " + Canon.Render(e.RemovalVersion, names),
                    "root " + Canon.Render(e.PurgeRoot, names), "purged " + Canon.Render(e.PurgedRevision, names), "payload " + (e.Payload is null ? "none" : "held"),
                    "blobs " + Canon.Render(e.BlobHashes, names)]);
                return $"{envelope} {c.Form} {Canon.Render(c.StoredAt, names)} {Canon.Render(c.StoredRunTime, names)} {disposition}";
            })];

        private void CompareOutcome(int step, string what, object? p, object? m)
        {
            var po = Marked(_pairing.Product, () => OutcomeLines(p, _pairing.Product)).Where(l => !IsBuildDetail(l)).ToList();
            var mo = Marked(_pairing.Model, () => OutcomeLines(m, _pairing.Model)).Where(l => !IsBuildDetail(l)).ToList();
            var (onlyP, onlyM) = Excuse(step, Canon.Diff(po, mo, int.MaxValue).OnlyLeft, Canon.Diff(po, mo, int.MaxValue).OnlyRight);
            if (onlyP.Count > 0 || onlyM.Count > 0)
            {
                Add(new Finding("product-model", $"{what} differs at {Path(onlyP.Concat(onlyM))}", step,
                    $"product only:{Environment.NewLine}    {string.Join(Environment.NewLine + "    ", onlyP)}{Environment.NewLine}model only:{Environment.NewLine}    {string.Join(Environment.NewLine + "    ", onlyM)}")
                {
                    Product = onlyP,
                    Model = onlyM,
                });
            }
        }

        /// <summary>
        /// An outcome as compared. An exchange is compared on what became of every change it brought, whatever
        /// the streams it delivered (R5 of the review): since decision 58 a puller takes the streams in ascending
        /// order of site identifier, then of incarnation identifier (I-7), so the order is fixed, and where the
        /// test chooses it, both worlds are given the same. R5's one exception, an exchange whose order of streams
        /// differed between the worlds by construction (two incarnations of one site, each world drawing their
        /// identifiers from its own bits), is gone since round fifteen (ruling F5): the worlds' incarnations order as
        /// they were adopted, the same in both. The trace (<paramref name="full"/>) shows every change with what became
        /// of it, in the order of application.
        /// </summary>
        private List<string> OutcomeLines(object? outcome, Names names, bool full = false)
        {
            switch (outcome)
            {
                case ConvergeOutcome converge:
                    return [.. converge.Actions.Select(a => "action " + Canon.Render(a, names)).Concat(converge.Outcomes.SelectMany(o => OutcomeLines(o, names, full)))];
                case ValueList<DeliveryReport> reports:
                    return [.. reports.SelectMany(r => OutcomeLines(r, names, full))];
                case RaceOutcome race:
                    // Each run's two outcomes rendered as outcomes: a record's own text would read the value
                    // of a refused write, which throws (the trace of round ten's seed 122).
                    return [.. race.Runs.SelectMany(r => new[] { "run " + r.Schedule }
                        .Concat(OutcomeLines(r.First, names, full).Select(l => "first " + l))
                        .Concat(OutcomeLines(r.Second, names, full).Select(l => "second " + l)))];
                case DeliveryReport report:
                    var head = $"exchange {report.Puller}<-{report.Responder} {report.Result} fenced {report.ResponderFenced}/{report.PullerFenced} chunks {Canon.Render(report.ChunkSetsObtained, names)}";
                    return [head, .. report.Delivered.Select(d => "delivered " + Canon.Render(d, names)), .. report.FromBuffer.Select(d => "released " + Canon.Render(d, names))];
                default:
                    return Canon.Lines(outcome, names, "outcome");
            }
        }

        private void CompareLines(int step, SiteRef site, string what, object p, object m, bool preRendered = false)
        {
            var pl = (preRendered ? (List<string>)p : Marked(_pairing.Product, () => Canon.Lines(p, _pairing.Product, what))).Where(l => !IsBuildDetail(l));
            var ml = (preRendered ? (List<string>)m : Marked(_pairing.Model, () => Canon.Lines(m, _pairing.Model, what))).Where(l => !IsBuildDetail(l));
            var diff = Canon.Diff(pl, ml, int.MaxValue);
            var (onlyP, onlyM) = Excuse(step, diff.OnlyLeft, diff.OnlyRight, site);
            if (onlyP.Count > 0 || onlyM.Count > 0)
            {
                // R8 of the review: the finding keeps every differing line, which the reducer matches; the text
                // shows the first twelve of each side.
                static string Shown(List<string> lines) =>
                    string.Join(Environment.NewLine + "    ", lines.Take(12)) + (lines.Count > 12 ? $"{Environment.NewLine}    ... and {lines.Count - 12} more" : string.Empty);
                Add(new Finding("product-model", $"{what} differs at {Path(onlyP.Concat(onlyM))}", step,
                    $"at {site}:{Environment.NewLine}  product only:{Environment.NewLine}    {Shown(onlyP)}{Environment.NewLine}  model only:{Environment.NewLine}    {Shown(onlyM)}")
                {
                    Product = onlyP,
                    Model = onlyM,
                });
            }
        }

        /// <summary>
        /// Exclusion E3: what the world's initialisation writes beyond what the contract fixes of it (a
        /// bootstrap administrator that is a local principal with a local credential that is not
        /// break-glass, and the principal of the jobs): the administrator's credential, the jobs
        /// principal's registers, and the SiteInitialised audit event, which the model does not write.
        /// </summary>
        private bool IsBuildDetail(string line) =>
            (options.ExcludeBuildDetails && IsBuildLine(line)) || IsInitialisationDetail(line);

        /// <summary>
        /// Exclusion E3: what the world's initialisation writes beyond what the contract fixes of it, a
        /// bootstrap administrator that is a local principal with a local credential that is not
        /// break-glass, and a principal for the jobs: the administrator's other credential registers and
        /// the jobs principal's registers, in rows and in their change rows.
        /// </summary>
        private static bool IsInitialisationDetail(string line) =>
            line.Contains("Credentials[admin]", StringComparison.Ordinal)
            || line.Contains("Principals[jobs]", StringComparison.Ordinal)
            || line.Contains(" Principal:jobs Principal.", StringComparison.Ordinal)
            || line.Contains(" LocalCredential:admin LocalCredential.", StringComparison.Ordinal);

        private bool IsBuildLine(string line) =>
            line.Contains(AuditActions.SiteInitialised, StringComparison.Ordinal)
            || (_initialisedAt is { } at && line.StartsWith($"build change {Canon.Render(at, _pairing.Product)} ", StringComparison.Ordinal))
            || (_initialisedAt is { } pruned && line.Contains($" {Canon.Render(pruned, _pairing.Product)} t0@", StringComparison.Ordinal))
            || line.Contains("Credentials[admin]", StringComparison.Ordinal)
            || line.Contains("Principals[jobs]", StringComparison.Ordinal)
            || (line.Contains("EntityId=admin", StringComparison.Ordinal) && line.Contains("EntityType=LocalCredential", StringComparison.Ordinal))
            || (line.Contains("EntityId=jobs", StringComparison.Ordinal) && line.Contains("EntityType=Principal", StringComparison.Ordinal));

        // ---- Comparison 3: site against site ------------------------------------------------------

        private async Task CompareSites(WorldRun world, int step, Coverage coverage)
        {
            var all = new List<SiteRef>();
            var held = new List<SiteRef>();
            foreach (var site in world.Sim.Sites)
            {
                var state = await world.Observe.Replication(site);
                if (state.Mode is SiteMode.Open or SiteMode.OpenDegraded && state.ReadOnly is not ReadOnlyReason.IncarnationRetired)
                {
                    // Round eighteen, part ten (ruling F-3, seed 1347): an instance that is not the newest of its site,
                    // while no instance of the other site answers (each stopped, in maintenance or open isolated), cannot
                    // have exchanged what the others hold; it is left out, counted, no wider.
                    if (world.Site(site.Name) != site && !await AnyAnswers(world, site.Name == "A" ? "B" : "A"))
                    {
                        coverage.Count(OlderWithNoPeerAnswering);
                        continue;
                    }

                    all.Add(site);
                    if (SkewHeldForCounter(world, site, state))
                    {
                        held.Add(site);
                    }
                }
            }

            // Round fifteen (seed 91): an open instance that holds changes for skew because its acceptance cannot be
            // stamped (T-5, M4) cannot agree with the others until its clock has moved. Ruling V5 of the second review:
            // only the pairs that include it are left out, each counted; the other open instances are compared.
            var open = all.Except(held).ToList();
            var pairsLeftOut = (all.Count * (all.Count - 1) / 2) - (open.Count * (open.Count - 1) / 2);
            for (var i = 0; i < pairsLeftOut; i++)
            {
                coverage.Count("Excluded: a pair of sites left out while one holds skew on an acceptance the counter cannot stamp");
            }

            if (open.Count < 2)
            {
                return;
            }

            var removed = new HashSet<EntityId>();
            foreach (var site in open)
            {
                foreach (var removal in await world.Observe.Removals(site))
                {
                    if (removal.Cause == RemovalKind.ActivityAuditRetention && removal.Row is { } row)
                    {
                        removed.Add(row.Id);
                    }
                }
            }

            var first = open[0];
            var expected = WithoutForgedDeletes(world, Comparable(await world.Observe.State(first), removed), coverage);
            foreach (var other in open.Skip(1))
            {
                var actual = WithoutForgedDeletes(world, Comparable(await world.Observe.State(other), removed), coverage);
                if (!expected.Equals(actual))
                {
                    var (onlyFirst, onlyOther) = Canon.Diff(Canon.Lines(expected, Names.Identity), Canon.Lines(actual, Names.Identity));
                    Add(new Finding("site-site", $"{world.Implementation} sites differ after settling at {Path(onlyFirst.Concat(onlyOther))}", step,
                        $"{first} only:{Environment.NewLine}    {string.Join(Environment.NewLine + "    ", onlyFirst)}{Environment.NewLine}{other} only:{Environment.NewLine}    {string.Join(Environment.NewLine + "    ", onlyOther)}"));
                }
            }
        }

        /// <summary>
        /// The state compared site against site: all of it, less the activity audit events either site
        /// removed by its own schedule (K-3 b): each site removes them on its own, and nothing replicates
        /// the removal.
        /// </summary>
        private static ReplicatedState Comparable(ReplicatedState state, HashSet<EntityId> removed) =>
            removed.Count == 0
                ? state
                : state with
                {
                    Registers = state.Registers with
                    {
                        AuditEvents = new ValueMap<EntityId, AuditEventView>(state.Registers.AuditEvents.Where(e => !removed.Contains(e.Key))),
                    },
                };

        /// <summary>
        /// Ruling F-7 (round eighteen, part twelve, seed 1973): per world, the coordinates of each change the harness itself
        /// delivered as a forgery at other coordinates (<see cref="Forgery.OtherCoordinates"/>). No stream holds them, so no
        /// exchange carries what such a forgery wrote beyond the one instance it was delivered to.
        /// </summary>
        private readonly Dictionary<Implementation, HashSet<Coordinates>> _forgedOther = [];

        /// <summary>
        /// Ruling F-7: notes the forged change a delivery of a forgery at other coordinates delivered: the one with the original's
        /// HLC under another identifier (what its delivery released from the buffer is not the forgery).
        /// </summary>
        private void NoteForgedCoordinates(WorldRun world, StepResult result)
        {
            if (result.Action is not DeliverForged { Forgery: Forgery.OtherCoordinates } forged || result.Outcome is not DeliveryReport delivery)
            {
                return;
            }

            foreach (var delivered in delivery.Delivered.Where(d => d.Change.Hlc == forged.Original.Hlc && d.Change.Id != forged.Original.Id))
            {
                if (!_forgedOther.TryGetValue(world.Implementation, out var coordinates))
                {
                    _forgedOther[world.Implementation] = coordinates = [];
                }

                coordinates.Add(delivered.Change.Coordinates);
            }
        }

        /// <summary>
        /// Ruling F-7: the state compared site against site leaves out a delete record (of a page, a document or a project)
        /// whose coordinates are those of a forgery at other coordinates the harness delivered in this world, each counted; the
        /// rest of the entity is compared as before. The claim of convergence is over what streams carry.
        /// </summary>
        private ReplicatedState WithoutForgedDeletes(WorldRun world, ReplicatedState state, Coverage coverage)
        {
            if (!_forgedOther.TryGetValue(world.Implementation, out var forged) || forged.Count == 0)
            {
                return state;
            }

            var registers = state.Registers;
            var pages = registers.Pages.Where(p => p.Value.Deletes.Any(d => forged.Contains(d.Origin))).ToList();
            var documents = registers.Documents.Where(p => p.Value.Deletes.Any(d => forged.Contains(d.Origin))).ToList();
            var projects = registers.Projects.Where(p => p.Value.Deletes.Any(d => forged.Contains(d.Origin))).ToList();
            if (pages.Count + documents.Count + projects.Count == 0)
            {
                return state;
            }

            ValueSet<T> Kept<T>(ValueSet<T> deletes, Func<T, Coordinates> origin)
                where T : IComparable<T>
            {
                var kept = deletes.Where(d => !forged.Contains(origin(d))).ToList();
                for (var i = kept.Count; i < deletes.Count; i++)
                {
                    coverage.Count(ForgedDeletes);
                }

                return new ValueSet<T>(kept);
            }

            return state with
            {
                Registers = registers with
                {
                    Pages = new ValueMap<EntityId, PageView>(registers.Pages.Select(p => pages.Any(f => f.Key == p.Key)
                        ? KeyValuePair.Create(p.Key, p.Value with { Deletes = Kept(p.Value.Deletes, d => d.Origin) }) : p)),
                    Documents = new ValueMap<EntityId, DocumentView>(registers.Documents.Select(p => documents.Any(f => f.Key == p.Key)
                        ? KeyValuePair.Create(p.Key, p.Value with { Deletes = Kept(p.Value.Deletes, d => d.Origin) }) : p)),
                    Projects = new ValueMap<EntityId, ProjectView>(registers.Projects.Select(p => projects.Any(f => f.Key == p.Key)
                        ? KeyValuePair.Create(p.Key, p.Value with { Deletes = Kept(p.Value.Deletes, d => d.Origin) }) : p)),
                },
            };
        }

        // ---- Invariants ---------------------------------------------------------------------------

        private async Task CheckInvariants(WorldRun world, Step step, StepResult result, Coverage coverage)
        {
            // Sequences without a gap: every stream an instance stores runs without a gap from its lowest
            // row to its highest (T-1, K-1: pruning takes a prefix).
            foreach (var site in world.Sim.Sites)
            {
                var log = await world.Observe.Log(site);
                foreach (var stream in log.Changes.GroupBy(c => c.Envelope.Coordinates.Stream))
                {
                    var sequences = stream.Select(c => c.Envelope.Coordinates.Sequence.Value).Order().ToList();
                    for (var i = 1; i < sequences.Count; i++)
                    {
                        if (sequences[i] != sequences[i - 1] + 1 && !IsForged(sequences[i]))
                        {
                            Add(new Finding("invariant", $"{world.Implementation} T-1 a stream stored with a gap", step.Id,
                                $"{site} stores {stream.Key} with {sequences[i - 1]} then {sequences[i]}"));
                            break;
                        }
                    }
                }
            }

            // P1A-0 (I-10): no false stop. An instance goes back only where it, or an instance its backup or seed came from, was
            // put back in place: an instance started again without going back, a site just seeded and a restored site never
            // stop. Reported once per instance.
            foreach (var site in world.Sim.Sites)
            {
                if (_falseStops.Contains((world.Implementation, site)))
                {
                    continue;
                }

                var state = await world.Observe.Replication(site);
                if ((state.Mode == SiteMode.GoneBack || state.RestoreStep == RestoreStep.GoneBack) && !world.PutBackInItsPast(site))
                {
                    if (await GoneBackByAnotherInstancesStream(world, site, state))
                    {
                        _falseStops.Add((world.Implementation, site)); // judged once per instance: it stands where it stopped
                        coverage.Count(GoneBackByAnotherInstanceKey);
                        continue;
                    }

                    _falseStops.Add((world.Implementation, site));
                    Add(new Finding("invariant", $"{world.Implementation} I-10 an instance gone back with no put back in its past", step.Id,
                        $"{site} is {state.Mode} at {state.RestoreStep}, and neither it nor an instance its artefact came from was put back"));
                }
            }

            foreach (var site in world.Sim.Sites)
            {
                if ((await world.Observe.Replication(site)).ReadOnly is ReadOnlyReason.IncarnationRetired)
                {
                    _retiredAtTheLastStep.Add((world.Implementation, site));
                }
            }
        }

        /// <summary>
        /// Seed 110,343 (I-10): whether the instance has gone back by a stream that another instance of its own site writes under, one that
        /// was put back. "It has gone back [...] where the instance holds another change at the sequence reported": an instance of the
        /// peer's site and this one hold different changes at one sequence that both have received, each by its row or at its log start
        /// (K-1). And "of a stream of its own site that the instance does not write under, only the peer's current incarnation shows it, as
        /// this site knows that incarnation once the report is merged (I-5)": that instance of the peer writes under the incarnation this one
        /// knows as the current one, or a later one that it did not know, and did not show itself retired before this step. No wider.
        /// </summary>
        private async Task<bool> GoneBackByAnotherInstancesStream(WorldRun world, SiteRef site, ReplicationState state)
        {
            var log = (await world.Observe.Log(site)).Changes;
            foreach (var other in world.PutBackInstances.Where(s => s.Name == site.Name && s != site))
            {
                var wrote = new OriginStream(state.Site, (await world.Observe.Replication(other)).CurrentIncarnation);
                if (wrote.Incarnation == state.CurrentIncarnation)
                {
                    continue;
                }

                var here = HeldOf(wrote, state, log);
                foreach (var peer in world.Sim.Sites.Where(s => s.Name != site.Name))
                {
                    var told = await world.Observe.Replication(peer);
                    if (!IsCurrentOnceMerged(state, told) || _retiredAtTheLastStep.Contains((world.Implementation, peer)))
                    {
                        continue;
                    }

                    var there = HeldOf(wrote, told, (await world.Observe.Log(peer)).Changes);
                    if (there.Any(h => here.TryGetValue(h.Key, out var held) && held != h.Value))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>I-10, K-1: the change an instance holds at each sequence of the stream that it has received: by its row, and at the stream's log start.</summary>
        private static Dictionary<long, ChangeId> HeldOf(OriginStream stream, ReplicationState state, IEnumerable<StoredChange> log)
        {
            var received = state.Cursors.TryGetValue(stream, out var cursor) ? cursor.Received.Value : 0;
            var held = new Dictionary<long, ChangeId>();
            if (state.LogStarts.TryGetValue(stream, out var start) && start.Change is { } last && start.Sequence.Value <= received)
            {
                held[start.Sequence.Value] = last;
            }

            foreach (var row in log.Where(r => r.Envelope.Coordinates.Stream == stream && r.Envelope.Coordinates.Sequence.Value <= received))
            {
                held[row.Envelope.Coordinates.Sequence.Value] = row.Envelope.Id;
            }

            return held;
        }

        /// <summary>
        /// I-5, I-10: whether an instance that has stopped as gone back knows the incarnation the other writes under as its site's current one, once
        /// what the other says of itself is merged. One that has gone back merges nothing more, so what it shows is what it knew then.
        /// </summary>
        private static bool IsCurrentOnceMerged(ReplicationState stopped, ReplicationState other)
        {
            var known = stopped.Incarnations.Where(i => i.Site == other.Site).ToList();
            if (known.Any(i => i.Incarnation == other.CurrentIncarnation))
            {
                return known.Any(i => i.Incarnation == other.CurrentIncarnation && i.IsCurrent);
            }

            return known.FirstOrDefault(i => i.IsCurrent) is not { AdoptionHlc: { } last }
                || (other.Incarnations.FirstOrDefault(i => i.Incarnation == other.CurrentIncarnation)?.AdoptionHlc is { } adopted && adopted > last);
        }

        /// <summary>The instances that showed their incarnation retired when the last step was over, of each side.</summary>
        private readonly HashSet<(Implementation, SiteRef)> _retiredAtTheLastStep = [];

        private static bool IsForged(long sequence) => sequence > 1_000_000;

        private readonly HashSet<(Implementation, SiteRef)> _falseStops = [];

        /// <summary>
        /// P1A-0 (I-10), at rest: no open instance holds, in the stream it writes under, another change than an open instance of
        /// the other site holds at the same coordinates. A forged change (its coordinates beyond any its origin reaches) and a
        /// rejected row are no part of a stream.
        /// </summary>
        private async Task CheckOwnStreamsAgree(WorldRun world, int step)
        {
            var open = new List<(SiteRef Site, ReplicationState State, ChangeLogState Log)>();
            foreach (var site in world.Sim.Sites)
            {
                var state = await world.Observe.Replication(site);
                if (state.Mode is SiteMode.Open or SiteMode.OpenDegraded)
                {
                    open.Add((site, state, await world.Observe.Log(site)));
                }
            }

            static IEnumerable<StoredChange> Rows(ChangeLogState log, OriginStream stream) =>
                log.Changes.Where(c => c.Envelope.Coordinates.Stream == stream && c.Disposition is not { Kind: DispositionKind.Rejected }
                    && !IsForged(c.Envelope.Coordinates.Sequence.Value));

            foreach (var x in open)
            {
                var own = new OriginStream(x.State.Site, x.State.CurrentIncarnation);
                foreach (var y in open.Where(y => y.Site.Name != x.Site.Name))
                {
                    var theirs = Rows(y.Log, own).GroupBy(c => c.Envelope.Coordinates).ToDictionary(g => g.Key, g => g.Select(c => c.Envelope.Id).ToHashSet());
                    var other = Rows(x.Log, own).FirstOrDefault(c => theirs.TryGetValue(c.Envelope.Coordinates, out var ids) && !ids.Contains(c.Envelope.Id));
                    if (other is not null)
                    {
                        Add(new Finding("invariant", $"{world.Implementation} I-10 an open instance holds in its own stream another change than its peer", step,
                            $"{x.Site} holds {Canon.Render(other.Envelope, Names.Identity)} where {y.Site} holds another at those coordinates"));
                    }
                }
            }
        }

        /// <summary>What a site showed just before its retention ran, and what of its peer the harness holds the run against (none where it has no peer or has deregistered it, K-4).</summary>
        private sealed record BeforeRetentionRun(ReplicatedState State, ReplicationState Replication, ChangeLogState Log, RegisteredAgain.BeforeRetention? Peer);

        private static async Task<BeforeRetentionRun?> HeldBeforeRetention(WorldRun world, Step step) =>
            step is RunJobStep { Job: SiteJob.Retention } run && world.Site(run.Site) is { } site && await world.IsRunning(site)
                ? new(await world.Observe.State(site), await world.Observe.Replication(site), await world.Observe.Log(site), await world.RegisteredAgain.OfRetention(site))
                : null;

        /// <summary>
        /// X-3 around a retention run: nothing is purged while a registered peer is not current as the
        /// site itself reported just before, and what is purged was, just before, a deleted page or
        /// document that is neither delete-conflicted nor orphaned, a deleted project without unseen
        /// content, or the content of a project purged in the same run (so never what a current peer
        /// restored and this site applied). Of each of its latest delete records the minimum age had passed, and a registered peer's applied
        /// watermark had (decision 166), by the harness's own count of both (<see cref="RegisteredAgain.NotPassed"/>): where both sides purge on
        /// a record that no peer can have seen, no comparison of the two says so. The content of a project purged in the same run is asked
        /// neither, since X-4 asks the project alone. A run raced with an exchange is not judged.
        /// </summary>
        private void CheckRetention(WorldRun world, int step, BeforeRetentionRun? before, object? outcome, Coverage coverage)
        {
            if (before is not { } held || outcome is not JobReport { PurgesIssued.Count: > 0 } job)
            {
                return;
            }

            foreach (var peer in held.Replication.Peers.Where(p => p.Status != PeerStatus.Deregistered && !p.IsCurrent))
            {
                Add(new Finding("invariant", $"{world.Implementation} X-3 retention purged while a peer was not current", step,
                    $"{held.Replication.Instance} purged {string.Join(", ", job.PurgesIssued)} while it reported {peer.Peer} not current"));
            }

            var projects = job.PurgesIssued.Where(e => e.Kind == EntityKind.Project).Select(e => e.Id).ToHashSet();
            foreach (var entity in job.PurgesIssued)
            {
                if (!WasDue(held.State, entity, projects))
                {
                    Add(new Finding("invariant", $"{world.Implementation} X-3 retention purged what was not due", step,
                        $"{held.Replication.Instance} purged {entity}, which was not a deleted page, document or project retention may purge"));
                }
                else if (entity.Kind == EntityKind.Project || !InPurgedProject(held.State, entity, projects))
                {
                    var latest = LatestDeletes(held.State, entity);
                    foreach (var young in held.Log.Changes.Where(c => c.Envelope.Operation == OperationKind.Delete && c.Envelope.EntityId == entity.Id && latest.Contains(c.Envelope.Coordinates)
                        && !Aged(held.Replication.Clocks, c, world.Sim.Spec.Settings.MinimumAge)))
                    {
                        Add(new Finding("invariant", $"{world.Implementation} X-3 retention purged before the minimum age", step,
                            $"{held.Replication.Instance} purged {entity}, whose latest delete was stored at {young.StoredAt:O} (run time {young.StoredRunTime.Elapsed}) and the site read {held.Replication.Clocks.WallClock:O} (run time {held.Replication.Clocks.RunningTime.Elapsed})"));
                    }

                    if (held.Peer is not { } beside)
                    {
                        continue;
                    }

                    coverage.Count(PurgedBesideAPeerKey);
                    var unseen = RegisteredAgain.NotPassed(beside, latest).ToList();
                    if (unseen.Count > 0)
                    {
                        Add(new Finding("invariant", $"{world.Implementation} X-3 retention purged on a delete a registered peer had not acknowledged", step,
                            $"{held.Replication.Instance} purged {entity}, whose latest delete stands at {string.Join(", ", unseen.Select(c => Canon.Render(c, Names.Identity)))}; it had written {beside.Written} of its own stream, "
                            + $"and the peer's acknowledgement {(beside.Beside.Counts ? "is " + Canon.Render(beside.Beside.Peer.AcknowledgedWatermarks, Names.Identity) : "counts for nothing")}"));
                    }
                }
            }
        }

        private static async Task<RegisteredAgain.BeforePruning?> BeforePruning(WorldRun world, Step step) =>
            step is RunJobStep { Job: SiteJob.ChangeLogPruning } run && world.Site(run.Site) is { } site && await world.IsRunning(site)
                ? await world.RegisteredAgain.OfPruning(site)
                : null;

        /// <summary>G-7 (decision 158): whether the step publishes vectors of a generation that is not its source's lexically active one, where the site's queue holds the source in that space.</summary>
        private static async Task<bool> OtherGenerationWhileDue(WorldRun world, Step step) =>
            step is PublishEmbeddingsStep set && world.Site(set.Site) is { } site && world.Entity(set.Source) is { } source
            && world.Entity(set.Space) is { } space && world.Entity(set.Generation) is { } generation
            && (await world.Observe.Derived(site)).DueForLocalEmbedding.Contains(new SourceInSpace(source, space))
            && (await world.Observe.State(site)).Projections.Sources.TryGetValue(source.Id, out var shown)
            && shown.LexicallyActiveGeneration is { } active && active != generation;

        private static void CountOtherGeneration(bool before, StepResult result, Coverage coverage)
        {
            if (before && result.Outcome is WriteOutcome<Done> { IsCommitted: true })
            {
                coverage.Count(OtherGenerationWhileDueKey);
            }
        }

        /// <summary>
        /// K-1 around a pruning run of a site that has not deregistered its peer: no change is pruned that the peer has not acknowledged, as the harness itself counts an acknowledgement
        /// (<see cref="RegisteredAgain.NotAcknowledged"/>). A side that prunes too far beside one that does not is a difference; this holds where both do. A run raced with an exchange is not judged:
        /// which report it read is not known.
        /// </summary>
        private void CheckPruning(WorldRun world, int step, RegisteredAgain.BeforePruning? before, object? outcome, Coverage coverage)
        {
            if (before is null || outcome is not JobReport { ChangesPruned.Count: > 0 } job)
            {
                return;
            }

            coverage.Count(PrunedBesideAPeerKey);
            var tooFar = RegisteredAgain.NotAcknowledged(before, job).ToList();
            if (tooFar.Count > 0)
            {
                Add(new Finding("invariant", $"{world.Implementation} K-1 pruned what a registered peer had not acknowledged", step,
                    $"{before.State.Instance} pruned {string.Join(", ", tooFar.Select(c => Canon.Render(c, Names.Identity)))}; the peer's acknowledgement {(before.Counts ? "is " + Canon.Render(before.Peer.AcknowledgedWatermarks, Names.Identity) : "counts for nothing")}"));
            }
        }

        /// <summary>
        /// X-3: the coordinates of the entity's latest delete record, or of each where several share the highest HLC (decision 166), as the entity's own records
        /// give them, whether or not the log still holds the change. Ruling F-5 (round eighteen, part ten, seed 1876): the latest is the latest by the order of
        /// the writes, the HLC and its tie by site and incarnation, not the row stored last. R9 of the review: K-2 ages a record from when it was stored; the log
        /// row is stored when received, so its age is at least the record's, and a purge before the row's age reaches the minimum is before the record's (the
        /// check can miss a record that waited in the buffer, never accuse one). A row pruned from the log was older than the minimum age.
        /// </summary>
        private static HashSet<Coordinates> LatestDeletes(ReplicatedState state, EntityRef entity)
        {
            var registers = state.Registers;
            List<(Hlc Hlc, Coordinates Origin)> records =
                registers.Pages.TryGetValue(entity.Id, out var page) ? [.. page.Deletes.Select(d => (d.DeletedHlc, d.Origin))]
                : registers.Documents.TryGetValue(entity.Id, out var document) ? [.. document.Deletes.Select(d => (d.DeletedHlc, d.Origin))]
                : registers.Projects.TryGetValue(entity.Id, out var project) ? [.. project.Deletes.Select(d => (d.DeletedHlc, d.Origin))]
                : [];
            return [.. records.Where(r => r.Hlc == records.Max(other => other.Hlc)).Select(r => r.Origin)];
        }

        /// <summary>X-4: whether a page or document stood in a project that the same run purged.</summary>
        private static bool InPurgedProject(ReplicatedState before, EntityRef entity, IReadOnlySet<EntityId> purgedProjects) =>
            (before.Registers.Pages.TryGetValue(entity.Id, out var page) && purgedProjects.Contains(page.ProjectId.Value.Id))
            || (before.Registers.Documents.TryGetValue(entity.Id, out var document) && purgedProjects.Contains(document.ProjectId.Value.Id));

        /// <summary>
        /// The minimum age has passed on both clocks of K-2. The running time is compared only where the row's
        /// reading is not ahead of the site's (a reading of another run of the counter, such as a restored
        /// instance's, is not comparable from what the observer shows).
        /// </summary>
        private static bool Aged(ClockReadings now, StoredChange row, TimeSpan minimumAge) =>
            now.WallClock - row.StoredAt >= minimumAge
            && (row.StoredRunTime.Elapsed > now.RunningTime.Elapsed || now.RunningTime.Elapsed - row.StoredRunTime.Elapsed >= minimumAge);

        private static bool WasDue(ReplicatedState before, EntityRef entity, IReadOnlySet<EntityId> purgedProjects)
        {
            var registers = before.Registers;
            var projections = before.Projections;
            if (entity.Kind == EntityKind.Project)
            {
                return projections.Projects.TryGetValue(entity.Id, out var project) && project is { IsDeleted: true, HasUnseenContent: false };
            }

            var projectOf = entity.Kind == EntityKind.Page
                ? registers.Pages.TryGetValue(entity.Id, out var page) ? page.ProjectId.Value.Id : (EntityId?)null
                : registers.Documents.TryGetValue(entity.Id, out var document) ? document.ProjectId.Value.Id : null;
            if (projectOf is not { } projectId || registers.PurgeSet.ContainsKey(projectId))
            {
                return false;
            }

            return purgedProjects.Contains(projectId)
                || (projections.Content.TryGetValue(entity.Id, out var content) && content is { IsDeleted: true, IsDeleteConflicted: false, IsOrphaned: false });
        }

        /// <summary>Invariants at rest, after a convergence point.</summary>
        private async Task CheckAtRest(WorldRun world, int step, Coverage coverage)
        {
            foreach (var site in world.Sim.Sites)
            {
                var state = await world.Observe.Replication(site);
                if (state.Mode == SiteMode.Stopped)
                {
                    continue;
                }

                // P1A-0 (I-10): an instance that has gone back is stopped for good: it takes part in no exchange, so what it holds
                // in its buffer it holds for good, and it never completes a restore. It is checked as a stopped one is: not.
                if (state.Mode == SiteMode.GoneBack)
                {
                    coverage.Count(GoneBackAtRestKey);
                    continue;
                }

                // Nothing buffered without a reason that can end: with the clocks right, the builds current
                // and skew accepted, nothing waits for skew or as unknown once the sites have settled.
                // An instance fenced as retired runs no override (it writes nothing, I-8), so what it holds for
                // skew it holds for good; it is left out.
                var fenced = state.ReadOnly is ReadOnlyReason.IncarnationRetired;

                // Round fourteen (n126, ruling R9 of the review): an instance left replaying under decision 57's
                // limit never completes an exchange, and so never judges its buffer again; what it holds as
                // unknown it holds at rest. No wider than that limit.
                var waitingUnderLimit = await WaitingOnEachOther(world, site, state);

                // Round fifteen (seed 91, T-5, M4): an instance whose acceptance of the skew was refused because the
                // logical counter cannot stamp its audit event, with no step since that has moved its clock, cannot
                // run the override; what it holds for skew it holds until its clock moves.
                var counterHeld = SkewHeldForCounter(world, site, state);

                // Round eighteen, part ten (ruling F-1, seed 1300): an instance that has adopted no incarnation, whose
                // acceptance of the skew at this convergence point the world refused as not adopted (I-9), cannot run the
                // override; what it holds for skew it holds until it adopts. The ClockSkew branch only, no wider.
                var notAdoptedHeld = !fenced && !counterHeld && !world.HasAdopted(site) && world.ConvergenceSkewRefusedNotAdopted(site)
                    && state.Buffer.Any(b => b.Reason is BufferReason.ClockSkew);
                if (notAdoptedHeld)
                {
                    coverage.Count(SkewHeldNotAdopted);
                }

                // Ruling F-12 (round eighteen, part fourteen b, seed 3393): an instance that is not the newest of its site
                // and is stopped at pruned history is not reached by the convergence point's remedy, a seed, which goes to
                // the newest; it never completes an exchange and so never judges its buffer again (R9's reason). What it
                // holds as unknown it holds at rest. The UnknownOperation branch only, no wider.
                var unknownHeldOlderPruned = state.RestoreStep == RestoreStep.PrunedHistory && world.Site(site.Name) != site
                    && state.Buffer.Any(b => b.Reason is BufferReason.UnknownOperation);
                if (unknownHeldOlderPruned && !waitingUnderLimit)
                {
                    coverage.Count(UnknownAtOlderPrunedKey);
                }

                // Ruling F-15 (round twenty, seed 5025): the counterpart of the excuse a restore left replaying has (decision 61,
                // l62). An instance that has adopted no incarnation, whose adoption was refused because the logical counter
                // cannot stamp, with no step since that has moved its clock, takes part in no exchange and can release nothing
                // (I-9, T-5); what it holds as unknown it holds at rest. Keyed on that refusal, not on not adopted in general;
                // the UnknownOperation branch only, no wider.
                var unknownHeldCounterRefused = !world.HasAdopted(site) && AdoptionRefusedForCounterNow(world, site, state)
                    && state.Buffer.Any(b => b.Reason is BufferReason.UnknownOperation);
                if (unknownHeldCounterRefused && !waitingUnderLimit && !unknownHeldOlderPruned)
                {
                    coverage.Count(UnknownHeldCounterRefusedKey);
                }

                // P1A-0 (seed 100,142): an instance opened isolated that is not the newest of its site, which this convergence point
                // enabled and which is still isolated (its call unanswered or refused), is reached by no exchange, and so never
                // judges its buffer again (R9's reason). What it holds as unknown it holds at rest. The UnknownOperation branch
                // only, no wider.
                var unknownHeldOlderIsolated = state.Mode == SiteMode.OpenIsolated && world.Site(site.Name) != site && world.ConvergenceEnabled(site)
                    && state.Buffer.Any(b => b.Reason is BufferReason.UnknownOperation);
                if (unknownHeldOlderIsolated && !waitingUnderLimit && !unknownHeldOlderPruned && !unknownHeldCounterRefused)
                {
                    coverage.Count(UnknownAtOlderIsolatedKey);
                }

                // Seed 107,156: an older instance left replaying, whose peer's newest instance is replaying too, is held by decision 57's
                // limit as the newest is (R9): no instance of its peer answers it, so it completes no exchange and never judges its buffer
                // again. The UnknownOperation branch only, no wider; that its restore is left is not excused here.
                var unknownHeldOlderReplaying = state.Buffer.Any(b => b.Reason is BufferReason.UnknownOperation)
                    && await OlderReplayingUnanswered(world, site, state);
                if (unknownHeldOlderReplaying)
                {
                    coverage.Count(UnknownAtOlderReplayingKey);
                }

                foreach (var entry in state.Buffer.Where(b => (b.Reason is BufferReason.ClockSkew && !fenced && !counterHeld && !notAdoptedHeld)
                    || (b.Reason is BufferReason.UnknownOperation && !waitingUnderLimit && !unknownHeldOlderPruned && !unknownHeldCounterRefused && !unknownHeldOlderIsolated
                        && !unknownHeldOlderReplaying)))
                {
                    Add(new Finding("invariant", $"{world.Implementation} buffered at rest for {entry.Reason}", step,
                        $"{site} still holds {Canon.Render(entry, Names.Identity)}"));
                }

                // A restore or seed opens, never left replaying, unless its incarnation is retired (it is fenced
                // and can never open; the remedy is to restore again) or it stopped at pruned history (round ten,
                // from the product's engineer: the mark stays pending while the peer is out of reach or refuses
                // the site; the first completion the peer answers settles it; nothing else keeps it pending),
                // or its peer's current instance is itself replaying and not isolated: two rejoining restores
                // at once wait on each other, since a restore completes on its peer's answer (I-6) and a
                // replaying instance answers nobody (decision 57, finding 137: a known limit of both
                // implementations, carried to the gate report with its remedy).
                if (state.Mode == SiteMode.Open && world.Site(site.Name) == site && world.MadeBySeed(site)
                    && WaitingAtOrBelowAMark(state) is { Count: > 0 } over && over.All(b => b.Reason is BufferReason.MissingDependencies))
                {
                    coverage.Count(SeedOpenOverWaitingKey);
                }

                if (state.Mode == SiteMode.Maintenance && state.ReadOnly is not ReadOnlyReason.IncarnationRetired)
                {
                    var stuck = state.RestoreStep;
                    var siteReport = await world.Observe.Report(site);
                    var retired = state.Incarnations.Any(i => i.Incarnation == state.CurrentIncarnation && !i.IsCurrent)
                        || siteReport.Alerts.Any(a => a.IsActive && a.Kind is AlertKind.SelfFenced);
                    var pruned = stuck == RestoreStep.PrunedHistory || siteReport.Alerts.Any(a => a.IsActive && a.Kind is AlertKind.PrunedHistory);
                    // R9 of the review: no wider than decision 57's limit, two instances both replaying, each the
                    // other's only holder in reach.
                    var waitingOnEachOther = await WaitingOnEachOther(world, site, state);
                    // Round thirteen: a restore whose peer was rebuilt from a seed it exported (round eleven, n101) is
                    // no longer counted apart. Decision 59 (I-6, I-7) lets its mark fall with what the peer's current
                    // incarnation reports, so it completes like any other.
                    // Round fourteen (l62, decision 61, T-5): an instance loaded with its adoption refused because the
                    // logical counter cannot stamp is attempted again at each completion and adopts once its clock
                    // has moved; where no step has moved its clock since that refusal, it is not a failure at rest.
                    var counterRefused = AdoptionRefusedForCounterNow(world, site, state);
                    // Round eighteen, part nine (seed 1085): finding 63's shape, reached by a path the executor's check
                    // does not see, excused no wider than the ruling (WaitingOnIsolatedPeer).
                    var waitingOnIsolated = !retired && !pruned && await WaitingOnIsolatedPeer(world, site, state);
                    if (waitingOnIsolated && !waitingOnEachOther && !counterRefused)
                    {
                        coverage.Count(F63AtRest);
                    }

                    // Seed 107,497: the same shape where the isolated restore stands behind a retired newest instance; no wider.
                    if (!waitingOnIsolated && !retired && !pruned && !waitingOnEachOther && !counterRefused
                        && await WaitingOnIsolatedBehindRetired(world, site, state))
                    {
                        waitingOnIsolated = true;
                        coverage.Count(F63BehindARetiredNewestKey);
                    }

                    // Ruling F-8 (round eighteen, part twelve, seed 1970): the peer's newest instance is retired and the
                    // peer's current incarnation, as this instance holds it, is no running instance's; no wider.
                    var holderGone = !retired && !pruned && !waitingOnEachOther && !counterRefused && !waitingOnIsolated
                        && await RetiredPeerHolderGone(world, site, state);
                    if (holderGone)
                    {
                        coverage.Count(RetiredPeerHolderGoneKey);
                    }

                    // Ruling F-9 (round eighteen, part thirteen, seed 2631): the counterpart of the excuse buffered at rest has
                    // (SkewHeldForCounter): what the mark still needs is held for skew, the last acceptance of the skew was
                    // refused because the logical counter cannot stamp (T-5), and the wall clock has not moved since; no wider.
                    var replayHeldForCounter = !retired && !pruned && !waitingOnEachOther && !counterRefused && !waitingOnIsolated && !holderGone
                        && ReplayHeldForCounter(world, site, state);
                    if (replayHeldForCounter)
                    {
                        coverage.Count(ReplayHeldForCounterKey);
                    }

                    // Decision 102 (3), D-10 (seeds 101,109 and 101,467): the mark needs only changes buffered for dependencies that no
                    // running instance holds; lost history, reported and seeded. No wider (ReplayHeldForLostDependency).
                    var replayHeldForLost = !retired && !pruned && !waitingOnEachOther && !counterRefused && !waitingOnIsolated && !holderGone
                        && !replayHeldForCounter && await ReplayHeldForLostDependency(world, site, state);
                    if (replayHeldForLost)
                    {
                        coverage.Count(ReplayHeldForLostDependencyKey);
                    }

                    coverage.Count(DependencyHeldOnlyPastAGapKey, replayHeldForLost ? world.DependencyHeldOnlyPastAGap : 0);
                    world.DependencyHeldOnlyPastAGap = 0;

                    if (!retired && !pruned && !waitingOnEachOther && !counterRefused && !waitingOnIsolated && !holderGone && !replayHeldForCounter && !replayHeldForLost && world.Site(site.Name) == site)
                    {
                        Add(new Finding("invariant", $"{world.Implementation} a restore left replaying", step,
                            $"{site} is in maintenance at {stuck} after its replay from its peer and a completion"));
                    }

                    // Ruling F7: the excuse of decision 57 counted, each instance it leaves replaying at a convergence
                    // point, with a ceiling over the fixed set (ruling V6).
                    if (waitingOnEachOther && !retired && !pruned && !counterRefused)
                    {
                        coverage.Count("Excluded: a restore left replaying under decision 57's limit");
                        if (await OlderHolderInReach(world, site, state))
                        {
                            coverage.Count(Decision57BesideOlderKey);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Decision 61 (T-5, l62): the instance's adoption was last refused because the logical counter could not stamp, no
        /// later report adopted, and no step since has moved its wall clock, so it is refused still. Shared by the check of a
        /// restore left replaying and by ruling F-15's excuse of what is held as unknown.
        /// </summary>
        private static bool AdoptionRefusedForCounterNow(WorldRun world, SiteRef site, ReplicationState state) =>
            world.AdoptionRefusedForCounterAt(site) is { } refusedAt && state.Clocks.WallClock == refusedAt;

        /// <summary>
        /// Round eighteen, part nine (seed 1085): finding 63 of round three, two sites restored at once, one isolated and
        /// one rejoining, waiting on each other (the backup document's known limit, with its way out). The executor leaves
        /// the shape out of histories (<c>Excluded F63</c>), but not where the isolated restore was stopped before its
        /// replay and is started only at the convergence point. An instance is excused, no wider than the ruling, when it
        /// is the newest of its site, in maintenance, replaying (not retired nor stopped at pruned history, which the caller
        /// checks), the newest instance of its peer is opened isolated, and the convergence point's enable of that instance
        /// left it opened isolated with no refusal (its call was not answered).
        /// </summary>
        private static async Task<bool> WaitingOnIsolatedPeer(WorldRun world, SiteRef site, ReplicationState state)
        {
            if (state is not { Mode: SiteMode.Maintenance, RestoreStep: RestoreStep.Replaying } || world.Site(site.Name) != site)
            {
                return false;
            }

            var peer = world.Site(site.Name == "A" ? "B" : "A");
            return peer is not null && world.ConvergenceEnableLeftIsolated(peer) && await world.IsRunning(peer)
                && (await world.Observe.Replication(peer)).Mode == SiteMode.OpenIsolated;
        }

        /// <summary>
        /// Seed 107,497 (I-6, I-10, decision 98): <see cref="WaitingOnIsolatedPeer"/> where the peer's newest instance is retired and its
        /// isolated restore is an instance behind it. The restore "does not open before the peer's current incarnation has reported to
        /// it", and "while only an instance answers that the site knows to be an older one of its peer, the peer is out of reach": it
        /// waits; and the isolated restore's enabling waits for the restore, which answers nobody. An instance is excused when it is the
        /// newest of its site, made by a restore that rejoins, in maintenance, replaying (not retired nor stopped at pruned history,
        /// which the caller checks); the peer's newest instance runs and is retired; another instance of the peer is opened isolated,
        /// left so with no refusal by the convergence point's enable; and every instance of the peer that answers is one the restore
        /// knows as older.
        /// </summary>
        private static async Task<bool> WaitingOnIsolatedBehindRetired(WorldRun world, SiteRef site, ReplicationState state)
        {
            if (state is not { Mode: SiteMode.Maintenance, RestoreStep: RestoreStep.Replaying } || world.Site(site.Name) != site
                || world.RestoredBy(site) is not { Rejoin: true })
            {
                return false;
            }

            var peer = world.Site(site.Name == "A" ? "B" : "A");
            if (peer is null || !await world.IsRunning(peer) || (await world.Observe.Replication(peer)).ReadOnly is not ReadOnlyReason.IncarnationRetired)
            {
                return false;
            }

            var isolated = false;
            foreach (var instance in world.Sim.Sites.Where(s => s.Name == peer.Name))
            {
                var held = await world.Observe.Replication(instance);
                if (await Answers(world, instance) && !KnownAsOlder(state, held))
                {
                    return false;
                }

                isolated |= held.Mode == SiteMode.OpenIsolated && world.ConvergenceEnableLeftIsolated(instance);
            }

            return isolated;
        }

        /// <summary>
        /// Ruling F-8 (round eighteen, part twelve, seed 1970): a restore waiting on what no instance the history leaves
        /// running can give (I-6, I-7, I-8; a limit of decision 57's family, with an operator's way out). An instance is
        /// excused, no wider than the ruling, when it is the newest of its site, in maintenance, replaying (not retired nor
        /// stopped at pruned history, which the caller checks); the newest instance of its peer runs and is fenced because
        /// its incarnation is retired; the incarnation of the peer it holds as current is the incarnation of no running
        /// instance; and no running, open instance of the peer site holds what its mark still needs.
        /// </summary>
        private static async Task<bool> RetiredPeerHolderGone(WorldRun world, SiteRef site, ReplicationState state)
        {
            if (state is not { Mode: SiteMode.Maintenance, RestoreStep: RestoreStep.Replaying } || world.Site(site.Name) != site)
            {
                return false;
            }

            var peerName = site.Name == "A" ? "B" : "A";
            var peer = world.Site(peerName);
            if (peer is null || !await world.IsRunning(peer))
            {
                return false;
            }

            var newest = await world.Observe.Replication(peer);
            if (newest.ReadOnly is not ReadOnlyReason.IncarnationRetired)
            {
                return false;
            }

            if (state.Incarnations.FirstOrDefault(i => i.Site == newest.Site && i.IsCurrent) is not { } current)
            {
                return false;
            }

            foreach (var instance in world.Sim.Sites.Where(s => s.Name == peerName))
            {
                var held = await world.Observe.Replication(instance);
                if (held.Mode != SiteMode.Stopped && held.CurrentIncarnation == current.Incarnation)
                {
                    return false;
                }
            }

            if (state.HighWaterMark.Count > 0)
            {
                return !await OpenHolderInReach(world, site, state);
            }

            // Decision 146 (1): a mark that is pending is given by no instance the restore knows for an older one of its peer, so such a one is no way out.
            foreach (var candidate in world.Sim.Sites.Where(s => s.Name == peerName))
            {
                if (await Answers(world, candidate) && !OlderOnceMerged(state, await world.Observe.Replication(candidate)))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Decision 102 (3), D-10: the newest instance of its site, in maintenance and replaying; every stream its mark still needs
        /// it has received to the mark; on each, the first change it has not applied is buffered for missing dependencies, and every
        /// change up to the mark it has not applied is so buffered or held applied; and no running instance of either site holds a
        /// change of any entity those buffered changes wait for, by kind and identifier (seed 102,143: a project's policy has the
        /// project's identifier), other than one itself waiting in that instance's buffer (a
        /// dependency on a change that waits so is lost with it) or in the restore's own (seed 110,230). Then nothing in reach can bring the mark: no wider.
        /// </summary>
        private static async Task<bool> ReplayHeldForLostDependency(WorldRun world, SiteRef site, ReplicationState state)
        {
            if (state is not { Mode: SiteMode.Maintenance, RestoreStep: RestoreStep.Replaying } || world.Site(site.Name) != site)
            {
                return false;
            }

            var buffered = state.Buffer.Where(b => b.Reason is BufferReason.MissingDependencies).ToDictionary(b => b.Change.Coordinates);
            var needed = state.HighWaterMark
                .Where(m => (state.Cursors.TryGetValue(m.Key, out var cursor) ? cursor.Applied.Value : 0) < m.Value.Value) // a mark of 0 needs nothing (seed 102,143)
                .ToList();
            if (needed.Count == 0)
            {
                return false;
            }

            var log = (await world.Observe.Log(site)).Changes.ToDictionary(r => r.Envelope.Coordinates);
            var waitsFor = new HashSet<EntityRef>();
            foreach (var (stream, mark) in needed)
            {
                if (!state.Cursors.TryGetValue(stream, out var cursor) || cursor.Received.Value < mark.Value)
                {
                    return false;
                }

                for (var sequence = cursor.Applied.Value + 1; sequence <= mark.Value; sequence++)
                {
                    var at = new Coordinates(stream.Site, stream.Incarnation, new Sequence(sequence));
                    if (buffered.TryGetValue(at, out var entry))
                    {
                        waitsFor.UnionWith(entry.MissingDependencies);
                    }
                    else if (sequence == cursor.Applied.Value + 1 || !log.ContainsKey(at) || state.Buffer.Any(b => b.Change.Coordinates == at))
                    {
                        return false;
                    }
                }
            }

            if (waitsFor.Count == 0)
            {
                return false;
            }

            // D-2, D-10: a change that waits here though everything it waits for is here is not held by lost history, whoever else holds
            // it: no entry of the restore's own buffer is passed over below that could be so.
            var registers = (await world.Observe.State(site)).Registers;
            if (buffered.Values.Any(b => b.MissingDependencies.Count > 0 && b.MissingDependencies.All(e => Satisfied(registers, e))))
            {
                return false;
            }

            // Seed 103,109 (the ruling on it; K-1): a holder counts only where the instances that still take part in exchanges
            // (neither stopped nor gone back) can between them serve the holder's row's stream without a gap from just above what
            // this restore has received of it: a site "serves a stream only from where it holds it without a gap".
            var logs = new List<ChangeLogState>();
            var holders = new List<(ReplicationState State, ChangeLogState Log)>();
            foreach (var instance in world.Sim.Sites)
            {
                var held = await world.Observe.Replication(instance);
                if (held.Mode == SiteMode.Stopped)
                {
                    continue;
                }

                var instanceLog = await world.Observe.Log(instance);
                holders.Add((held, instanceLog));
                if (instance != site && held.Mode != SiteMode.GoneBack)
                {
                    logs.Add(instanceLog);
                }
            }

            var pastAGap = false;
            foreach (var (held, heldLog) in holders)
            {
                // Seed 110,230: nor does a change that waits in this restore's own buffer for a missing dependency count where another instance
                // holds it applied. The restore has received it, so nothing it is served can be that change: it is what waits, not what it
                // waits for. One that waits here for skew or as unknown still counts.
                var waiting = held.Buffer.Concat(buffered.Values).Select(b => b.Change.Id).ToHashSet();
                foreach (var r in heldLog.Changes.Where(r => waitsFor.Contains(new EntityRef(r.Envelope.EntityType, r.Envelope.EntityId)) && !waiting.Contains(r.Envelope.Id)
                    && r.Disposition is not { Kind: DispositionKind.Rejected }))
                {
                    if (ServableBetween(logs, state, r.Envelope.Coordinates))
                    {
                        return false;
                    }

                    pastAGap = true;
                }
            }

            // Decision 106 (I-7, D-10): a seed in this state opens, so one still replaying is excused only where it may not open.
            if (world.MadeBySeed(site) && await SeedMustOpen(world, state, log))
            {
                return false;
            }

            if (pastAGap)
            {
                world.DependencyHeldOnlyPastAGap++;
            }

            return true;
        }

        /// <summary>
        /// D-2: whether what the registers hold satisfies a dependency on the entity: it "exists live, exists as a tombstone, or is in the
        /// purge set". A kind that nothing depends on is held by none.
        /// </summary>
        private static bool Satisfied(RegisterState rows, EntityRef entity)
        {
            var (kind, id) = (entity.Kind, entity.Id);
            return rows.PurgeSet.ContainsKey(id)
                || (kind == EntityKind.Project && rows.Projects.ContainsKey(id))
                || (kind == EntityKind.Page && rows.Pages.ContainsKey(id))
                || (kind == EntityKind.Document && rows.Documents.ContainsKey(id))
                || ((kind == EntityKind.PageRevision || kind == EntityKind.DocumentVersion) && rows.Revisions.ContainsKey(id))
                || (kind == EntityKind.Attachment && rows.Attachments.ContainsKey(id))
                || (kind == EntityKind.Label && rows.Labels.ContainsKey(id))
                || (kind == EntityKind.Principal && rows.Principals.ContainsKey(id))
                || (kind == EntityKind.LocalCredential && rows.Credentials.ContainsKey(id))
                || (kind == EntityKind.ModelProfile && rows.ModelProfiles.ContainsKey(id))
                || (kind == EntityKind.ProjectModelPolicy && rows.ProjectModelPolicies.ContainsKey(id))
                || (kind == EntityKind.ModelProfileAccess && rows.ModelProfileAccess.ContainsKey(id))
                || (kind == EntityKind.ChunkingConfiguration && rows.ChunkingConfigurations.ContainsKey(id))
                || (kind == EntityKind.EmbeddingSpace && rows.EmbeddingSpaces.ContainsKey(id))
                || (kind == EntityKind.DerivationGeneration && rows.Generations.ContainsKey(id))
                || (kind == EntityKind.Conversation && rows.Conversations.ContainsKey(id))
                || (kind == EntityKind.Message && rows.Messages.ContainsKey(id));
        }

        /// <summary>What an instance holds in its buffer at or below a mark; an embedding set waiting for its generation holds no watermark (D-5, I-7).</summary>
        private static List<BufferEntry> WaitingAtOrBelowAMark(ReplicationState state) =>
            [.. state.Buffer.Where(b => b.Reason is not BufferReason.AwaitingGeneration
                && state.HighWaterMark.TryGetValue(b.Change.Coordinates.Stream, out var mark) && b.Change.Coordinates.Sequence.Value <= mark.Value)];

        /// <summary>
        /// Decision 106 (I-7): the condition on which a seed opens short of a mark, for a seed that has received every stream to its
        /// mark (the caller checks): every change at or below a mark that it holds in the buffer waits for a missing dependency, for
        /// no entity a buffered purge names, and is one the exporter's current incarnation, as the seed knows it, holds waiting for a
        /// missing dependency too. The exporter's word is read from its buffer at rest: its last report to the seed is not observed.
        /// </summary>
        private static async Task<bool> SeedMustOpen(WorldRun world, ReplicationState state, Dictionary<Coordinates, StoredChange> log)
        {
            if (state.Incarnations.FirstOrDefault(i => i.Site != state.Site && i.IsCurrent) is not { } exporter)
            {
                return false;
            }

            var named = new HashSet<ChangeId>();
            foreach (var instance in world.Sim.Sites)
            {
                var held = await world.Observe.Replication(instance);
                if (held.Site == exporter.Site && held.CurrentIncarnation == exporter.Incarnation)
                {
                    named.UnionWith(held.Buffer.Where(b => b.Reason is BufferReason.MissingDependencies).Select(b => b.Change.Id));
                }
            }

            var purges = state.Buffer
                .Where(b => b.Reason is BufferReason.UnknownOperation or BufferReason.ClockSkew && b.Type.Operation == OperationKind.Purge)
                .Select(b => log.GetValueOrDefault(b.Change.Coordinates)?.Envelope.EntityId)
                .ToHashSet();
            return WaitingAtOrBelowAMark(state).All(b => b.Reason is BufferReason.MissingDependencies && named.Contains(b.Change.Id)
                && !b.MissingDependencies.Any(m => purges.Contains(m.Id)));
        }

        /// <summary>
        /// Seed 103,109 (K-1): whether the instances whose logs are given hold, between them, a row of the change's stream at every
        /// sequence from just above what the restore has received of it up to the change.
        /// </summary>
        private static bool ServableBetween(List<ChangeLogState> logs, ReplicationState state, Coordinates at)
        {
            if (at.Stream == new OriginStream(state.Site, state.CurrentIncarnation))
            {
                return true;
            }

            var from = (state.Cursors.TryGetValue(at.Stream, out var cursor) ? cursor.Received.Value : 0) + 1;
            var held = logs.SelectMany(l => l.Changes).Where(r => r.Envelope.Coordinates.Stream == at.Stream).Select(r => r.Envelope.Coordinates.Sequence.Value).ToHashSet();
            for (var sequence = from; sequence <= at.Sequence.Value; sequence++)
            {
                if (!held.Contains(sequence))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Ruling F-9 (round eighteen, part thirteen, seed 2631): a restore waiting on an override it cannot run (T-5). An
        /// instance is excused, no wider than the ruling, when it is the newest of its site, in maintenance, replaying (not
        /// retired nor stopped at pruned history, which the caller checks); its mark still needs something of at least one
        /// stream, and for every such stream it has received to the mark and holds each change above what it applied, to
        /// the mark, in its buffer for skew; and it holds them for the logical counter (<see cref="SkewHeldForCounter"/>):
        /// its last acceptance of the skew was refused because the counter cannot stamp, its wall clock not moved since.
        /// </summary>
        private static bool ReplayHeldForCounter(WorldRun world, SiteRef site, ReplicationState state)
        {
            if (state is not { Mode: SiteMode.Maintenance, RestoreStep: RestoreStep.Replaying } || world.Site(site.Name) != site
                || !SkewHeldForCounter(world, site, state))
            {
                return false;
            }

            var heldForSkew = state.Buffer.Where(b => b.Reason is BufferReason.ClockSkew).Select(b => b.Change.Coordinates).ToHashSet();
            var needed = state.HighWaterMark
                .Where(m => !state.Cursors.TryGetValue(m.Key, out var cursor) || cursor.Applied.Value < m.Value.Value)
                .ToList();
            if (needed.Count == 0)
            {
                return false;
            }

            foreach (var (stream, mark) in needed)
            {
                if (!state.Cursors.TryGetValue(stream, out var cursor) || cursor.Received.Value < mark.Value)
                {
                    return false;
                }

                for (var sequence = cursor.Applied.Value + 1; sequence <= mark.Value; sequence++)
                {
                    if (!heldForSkew.Contains(new Coordinates(stream.Site, stream.Incarnation, new Sequence(sequence))))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Whether the instance holds changes for skew while its last acceptance of the skew was refused because the
        /// logical counter could not stamp it, and its wall clock has not moved since (T-5; round fourteen's M4).
        /// </summary>
        private static bool SkewHeldForCounter(WorldRun world, SiteRef site, ReplicationState state) =>
            state.Buffer.Any(b => b.Reason is BufferReason.ClockSkew)
            && world.SkewRefusedForCounterAt(site) is { } refusedAt && state.Clocks.WallClock == refusedAt;

        /// <summary>
        /// Decision 57's limit (finding 137), as narrow as the rule: two instances, the newest of their sites,
        /// both in maintenance replaying, neither an isolated restore, each the other's peer and so its only
        /// holder in reach: a restore completes on its peer's answer (I-6) and a replaying instance answers nobody.
        /// Ruling F7 (round eighteen, seed 1013): only while no running, open instance of the peer site holds what
        /// the mark still needs (<see cref="OpenHolderInReach"/>); the convergence point replays from one where
        /// there is one, so a restore left replaying beside one is a failure, not this limit.
        /// Decision 98 (I-6, I-10; seeds 100,091, 100,170, 100,226, 100,270 and others): an instance the restore knows as an older
        /// one of its peer is no way out, since a rejoining restore opens only once the peer's current incarnation has reported to
        /// it, and that is the other instance replaying; such a holder is not counted (<see cref="OpenHolderInReach"/>).
        /// </summary>
        private static async Task<bool> WaitingOnEachOther(WorldRun world, SiteRef site, ReplicationState state)
        {
            if (state is not { Mode: SiteMode.Maintenance, RestoreStep: RestoreStep.Replaying } || world.Site(site.Name) != site || world.IsIsolatedRestore(site))
            {
                return false;
            }

            var peer = world.Site(site.Name == "A" ? "B" : "A");
            return peer is not null && await world.IsRunning(peer) && !world.IsIsolatedRestore(peer)
                && await world.Observe.Replication(peer) is { Mode: SiteMode.Maintenance, RestoreStep: RestoreStep.Replaying }
                && !await OpenHolderInReach(world, site, state, olderCounts: false);
        }

        /// <summary>
        /// Seed 107,156: decision 57's limit at an instance that is not the newest of its site. It is itself in maintenance replaying, and no
        /// isolated restore; its peer's newest instance is replaying and no isolated restore either; and no instance of the peer answers at all.
        /// The last is stricter than for the newest (<see cref="OpenHolderInReach"/>): a buffer is judged in any exchange, one that is only
        /// a handshake included (T-4), so an instance that answers is a way out for the buffer whatever it holds and however old it is.
        /// </summary>
        private static async Task<bool> OlderReplayingUnanswered(WorldRun world, SiteRef site, ReplicationState state)
        {
            if (state is not { Mode: SiteMode.Maintenance, RestoreStep: RestoreStep.Replaying } || world.Site(site.Name) == site || world.IsIsolatedRestore(site)
                || world.Site(site.Name == "A" ? "B" : "A") is not { } peer || world.IsIsolatedRestore(peer)
                || await world.Observe.Replication(peer) is not { Mode: SiteMode.Maintenance, RestoreStep: RestoreStep.Replaying })
            {
                return false;
            }

            foreach (var candidate in world.Sim.Sites.Where(s => s.Name != site.Name))
            {
                if (await Answers(world, candidate))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Decision 98: whether an instance the restore knows as an older one of its peer answers and holds what its mark still
        /// needs, which decision 57's limit no longer counts as a way out (<see cref="WaitingOnEachOther"/>). For the counter only.
        /// </summary>
        private static async Task<bool> OlderHolderInReach(WorldRun world, SiteRef site, ReplicationState state) =>
            await OpenHolderInReach(world, site, state) && !await OpenHolderInReach(world, site, state, olderCounts: false);

        /// <summary>
        /// Ruling F7: whether an instance of the other site runs, is neither in maintenance nor open isolated (so it
        /// answers; every link is up at rest), and holds what the replaying instance's mark still needs: for each
        /// stream of the mark the instance has not yet received to the mark, a row at or above it. A pending mark
        /// (none captured, I-6) needs only an answer, so any such instance holds what it needs. With <paramref name="olderCounts"/>
        /// false, an instance the replaying instance knows as an older one of its peer (<see cref="KnownAsOlder"/>) is passed over.
        /// </summary>
        private static async Task<bool> OpenHolderInReach(WorldRun world, SiteRef site, ReplicationState state, bool olderCounts = true)
        {
            foreach (var candidate in world.Sim.Sites.Where(s => s.Name != site.Name))
            {
                if (await Answers(world, candidate) && await HoldsWhatTheMarkNeeds(world, candidate, state)
                    && (olderCounts || !KnownAsOlder(state, await world.Observe.Replication(candidate))))
                {
                    return true;
                }
            }

            return false;
        }

        private readonly Dictionary<(string, SiteRef), HashSet<(AlertKind, SiteId?)>> _activeAlerts = [];

        private async Task CountBuffers(WorldRun world, Coverage coverage)
        {
            foreach (var site in world.Sim.Sites)
            {
                var state = await world.Observe.Replication(site);
                var key = (world.Implementation.ToString(), site);
                var before = _buffers.GetValueOrDefault(key) ?? ValueList<BufferEntry>.Empty;
                var beforeIds = before.ToDictionary(b => b.Change.Id, b => b.Reason);
                var afterIds = state.Buffer.ToDictionary(b => b.Change.Id, b => b.Reason);
                foreach (var (id, reason) in afterIds)
                {
                    if (!beforeIds.TryGetValue(id, out var was) || was != reason)
                    {
                        coverage.Count("Buffer entered " + reason);
                    }
                }

                foreach (var (id, reason) in beforeIds)
                {
                    if (!afterIds.TryGetValue(id, out var now) || now != reason)
                    {
                        coverage.Count("Buffer left " + reason);
                    }
                }

                _buffers[key] = state.Buffer;
                // R6 of the review: an alert counts when it is raised, that is when an instance shows active an alert
                // of a kind and origin it did not show active at the step before.
                var alerts = await world.Observe.Report(site);
                var active = alerts.Alerts.Where(a => a.IsActive).Select(a => (a.Kind, a.Origin)).ToHashSet();
                var wasActive = _activeAlerts.GetValueOrDefault(key) ?? [];
                foreach (var kind in active.Where(a => !wasActive.Contains(a)).Select(a => a.Kind))
                {
                    coverage.Count("Alert " + kind);
                }

                // Round twenty (seed 5520, decision 83, M87): an alert of pruned history ends once the instance has received
                // what it needed, from whichever instance of the peer and whether or not its answer is credited (I-7).
                if (wasActive.Any(a => a.Item1 == AlertKind.PrunedHistory && !active.Contains(a)))
                {
                    coverage.Count(PrunedHistoryEndedKey);
                }

                _activeAlerts[key] = active;

                if (state.ReadOnly is { } why)
                {
                    coverage.Count("Read-only " + why);
                }

                coverage.Count("Mode " + state.Mode);
                if (state.Mode == SiteMode.GoneBack && _goneBack.Add(key) && await NamesAnotherAtALogStart(world, site, state))
                {
                    coverage.Count(GoneBackAtALogStartKey);
                }
            }
        }

        /// <summary>The instances counted as gone back already, by world.</summary>
        private readonly HashSet<(string, SiteRef)> _goneBack = [];

        private static async Task<bool> NamesAnotherAtALogStart(WorldRun world, SiteRef site, ReplicationState state)
        {
            foreach (var (stream, start) in state.LogStarts.Where(s => s.Key.Site == state.Site && s.Value.Change is not null))
            {
                foreach (var other in world.Sim.Sites.Where(s => s.Name != site.Name))
                {
                    var there = (await world.Observe.Log(other)).Changes.FirstOrDefault(c => c.Envelope.Coordinates.Stream == stream && c.Envelope.Coordinates.Sequence == start.Sequence)?.Envelope.Id
                        ?? ((await world.Observe.Replication(other)).LogStarts.TryGetValue(stream, out var its) && its.Sequence == start.Sequence ? its.Change : null);
                    if (there is { } held && held != start.Change)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

}

/// <summary>What a race did: each repetition's two outcomes and the schedule the scheduler chose.</summary>
public sealed record RaceOutcome(ValueList<RaceOutcomeRun> Runs);

public sealed record RaceOutcomeRun(object? First, object? Second, string Schedule);

/// <summary>What a convergence point did: the actions it chose, in order, and their outcomes.</summary>
public sealed record ConvergeOutcome(ValueList<SimulationAction> Actions, ValueList<object?> Outcomes);
