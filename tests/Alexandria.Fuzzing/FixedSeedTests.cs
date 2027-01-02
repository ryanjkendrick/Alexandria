using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// The fixed seeds of the ordinary suite (deliverable 6): each history drawn from one of them runs
/// against the product and the reference model in lockstep with every comparison, once per test run
/// (the fixture), and each seed is a test of its own that fails with the finding. The coverage
/// counters over all of them are held to their floors. Budget: 400 s alone on SQLite on a
/// developer's machine (docs/implementation/fuzzer.md, "Budgets", gives the measured time).
/// </summary>
public sealed class FixedSeedRuns : IAsyncLifetime
{
    /// <summary>
    /// The core seeds of the suite, with the weights below (every family, both families of macros and the
    /// world whose sites are not registered included). Fixed seeds are regression seeds: chosen clean and
    /// replaced when the code under them changes; the evidence not chosen is the surveys and the long run.
    /// Chosen again in round fourteen, after the generator's widening, from the histories of 1 to 150 that
    /// run clean and compared to their end against both implementations with nothing excused: the fewest, cheapest first,
    /// that reach between them every counter a clean history reaches (every step of D-4, every case of D-7,
    /// every reason for buffering, every branch of X-2, every alert of the gate but one), every mode of
    /// restore, seeds, backups of every age and the jobs after them. docs/implementation/fuzzer.md says
    /// which holds what. Round seventeen took out 21 and 125, the first finders of no seeded fault, whose only
    /// counters held alone are now held by the fixed histories <c>g8-chunks</c> and <c>d4-stub</c>, and what they gave
    /// toward floors above 1 by <c>floors17</c>. The second review (ruling V8) took out 72, the first finder of no
    /// seeded fault, which alone held the floor of <c>Refusal ReadOnly/Stopped</c>, now also held by <c>floors17</c>
    /// (two writes at a stopped instance), to keep the fixture within its target. Round eighteen (ruling V8 again) took
    /// out 26, 63, 107 and 150, the first finders of no seeded fault, after the histories of decisions 70 to 74 joined:
    /// what they gave toward the floors is held by <c>floors18</c>, <c>floors18-derived</c> and the second completion of
    /// <c>fresh-adoption-pull-first</c>.
    /// P1A-0, part D, second half: 100013 and 100028, two short seeds from the boundary up that put a site back, find it
    /// gone back and replace it at the convergence point, clean when they joined.
    /// </summary>
    public static readonly ulong[] Seeds = [148, 110, 31, 20, 79, 66, 135, 50, 56, 136, 124, 132, 16, 100013, 100028];

    /// <summary>
    /// The extended seeds, run beside the core by the faults script (<c>ALEXANDRIA_FUZZ_SEEDS=fixed</c>), not by
    /// the suite: histories that find a seeded fault the core does not, kept out of the suite's time budget.
    /// 22 finds C1 and 198 (from a search of 151 to 300) finds G3; nothing the suite runs finds either. Ruling V4 of
    /// the second review: D2, which 3 found once, is found first by the fixed history <c>x7b</c> (product against
    /// model), and also by <c>relation-absent-row</c> through the product's own check; 3 was the first finder of no
    /// seeded fault and left.
    /// </summary>
    public static readonly ulong[] ExtendedSeeds = [22, 198];

    public static readonly Weights Weights = new() { Steps = 40, ConvergeEvery = 20 };

    /// <summary>
    /// The fixed histories (round fifteen), built by hand or kept from a reduction: run beside the core by the suite and
    /// after the extended seeds by the faults script (<c>ALEXANDRIA_FUZZ_SEEDS=fixed</c>), each for a seeded fault or a
    /// counter that no core seed reaches. Their counters count toward the floors.
    /// <list type="bullet">
    /// <item><c>of2b</c> (OF2b, X-3 and K-4): a page at A, settled; A deletes it; 91 days pass; A pulls from B, so B is a
    /// current peer that has not received the delete; retention at A must not purge the page.</item>
    /// <item><c>x7</c> (the counter <c>X-7 expunge stopped part-way kept its purges</c>): round fourteen's F-R1a, reduced
    /// (seed 75 of round thirteen's core): three pages of a project at A; backup A; A restored rejoining, degraded, beside;
    /// a race of a pull by the retired A#1 against an expunge of the project at A#1.</item>
    /// <item><c>x7b</c> (X-7): round fourteen's F-R1b, reduced (seed 77 of round thirteen's core): the same at B, where
    /// the expunge at the retired B#1 purges the three pages and the project and is stopped before its audit event.</item>
    /// <item><c>e31</c> (the counter <c>D-4 Superseded</c>): seed 31 drawn with the core's weights and no macros, as
    /// the survey "e" draws it; no core seed reaches the counter.</item>
    /// <item><c>n61</c> (the counter <c>D-7 Merged (from the buffer)</c>): round fourteen's n61 reduced (seed 61 of round
    /// nine's generator), which no longer differs.</item>
    /// <item><c>t5-unstampable</c> (T-5, decision 65): a world not registered, so A has no peer; A stamps a label; five
    /// minutes; B's clock 50 s ahead; B's page reaches A, then its forgery at the largest logical counter, which moves A's
    /// clock; A reboots with its clock right, beyond the bound of its own last stamp and short of the forged one. A refuses
    /// writes for the exhausted counter, and once its clock has passed the forged stamp accepts the time, the audit event
    /// of the acceptance first, in the first write it can stamp. Built in round fifteen; the product did so before the
    /// ruling and the model since.</item>
    /// <item><c>t5-osflag</c> (T-5, decision 66): the same, with the operating system's flag set after the reboot while
    /// the counter cannot stamp. The write refused for the counter accepts no time; the first write it can stamp finds
    /// the flag and accepts the time on it, with no audit event. Round fifteen's shape (d).</item>
    /// <item><c>t5-peer-osflag</c> (T-5, decision 66): a site with a peer out of reach, its time awaiting
    /// corroboration after a reboot and its counter exhausted by a forgery: the flag set, a write refused for the
    /// counter, the flag cleared, the clock past the forged stamp, a write, which is refused as uncorroborated. Round
    /// fifteen's shape D.</item>
    /// <item><c>l62-probe</c> (T-5, I-7, decision 66): round fifteen's probe of l62, reduced: a restore whose adoption
    /// was refused for the counter is completed after 91 days and its peer's pruning; the adoption attempted again
    /// makes the pruned-history check and stops there.</item>
    /// <item><c>d4-stub</c> (the counter <c>D-4 stub</c>, held by seed 125 until round seventeen): a page at A, a
    /// generation and an embedding set for it, the page expunged before B has any of it; B receives the set's change
    /// as a stub.</item>
    /// <item><c>g8-chunks</c> (the counter <c>G-8 chunk set obtained</c>, held by seed 21 until round seventeen): a
    /// generation at A, settled; a newer revision; its chunks collected at A after 91 days; the revision expunged, so
    /// the older is current again; A derives the generation again with other text, stores nothing and obtains the
    /// recorded chunks from B.</item>
    /// <item><c>floors17</c> (what 21 and 125 gave toward floors above 1: <c>Alert GenerationOutputDiffers</c>,
    /// <c>D-7 Merged</c>, <c>G-7 queued for local embedding</c>, <c>Mode OpenDegraded</c>, <c>Restore OpenDegraded</c>,
    /// <c>Restore mode rejoining, through, replacing</c>, <c>X-3 retention purged</c>): one generation published at
    /// both sites with differing text; another superseded after B embedded it, so B embeds locally after the grace
    /// period; one page expunged at both; one deleted and purged by retention after 91 days; A restored rejoining
    /// with B out of reach, opened degraded, and written at while degraded; then B stopped and written at twice
    /// (<c>Refusal ReadOnly/Stopped</c>, what 72 gave; ruling V8 of the second review).</item>
    /// <item><c>awaiting-invalid-peer</c> (T-5, decision 67): a site with a peer out of reach, its time awaiting after
    /// a reboot, the flag set, a write refused as invalid, the flag cleared, an ordinary write.</item>
    /// <item><c>empty-update-peer</c> (T-5, decision 68): the same with an update of a project that changes
    /// nothing in place of the invalid write.</item>
    /// <item><c>empty-update-nopeer</c> (T-5, decision 68): a site with no peer whose acceptance is owed after a
    /// forgery at the largest counter and a reboot; an update that changes nothing writes the acceptance's event
    /// alone.</item>
    /// <item><c>nopeer-label</c> (T-5, decision 69): the same site; the creation of a label that is there writes the
    /// acceptance's event alone and accepts the time.</item>
    /// <item><c>credential-update</c> (D-1, decision 69): a local user, its password set, then its credential
    /// disabled; the update lists no dependency.</item>
    /// <item><c>relation-absent-row</c> (D-1, decision 69): a membership created at A after a backup and written again
    /// at B; A restored rejoining pulls B's write alone, which waits for its row, then the creation, which releases
    /// it.</item>
    /// <item><c>completion</c> and <c>completion-nopeer</c> (T-5, decision 69): a restore stopped before its replay,
    /// the instance rebooted, the flag set, the completion opening it and writing nothing, the flag cleared, a
    /// write; with a peer out of reach and in a world with no peer.</item>
    /// <item><c>nopeer-expunge-first</c> (T-5, decision 69): at the no-peer site whose acceptance is owed, an expunge
    /// is the first thing done; the first purge's transaction writes the event first, and the expunge's outcome lists
    /// every change it logged.</item>
    /// <item><c>nopeer-adoption-first</c> (T-5, I-6): the no-peer site's backup after the forgery restored isolated,
    /// its adoption refused for the counter; a reboot; the completion adopts at a second attempt and leaves no
    /// high-water mark.</item>
    /// <item><c>awaiting-invalid-nopeer</c> (T-5, decision 67; ruling V3 of the second review): at the no-peer site whose
    /// acceptance is owed, the flag set, a write refused by its own validation accepts no time; the next write writes
    /// the acceptance's event first.</item>
    /// <item><c>x4-one-ms</c> (X-4; ruling V1): three pages and two documents of a project created in one millisecond,
    /// then the project expunged, with identifiers falling as minted, so that the order of identifiers X-4 asks for is
    /// the reverse of the order the rows were inserted in.</item>
    /// <item><c>x7-classes</c> (X-7, decision 62; ruling V2): an expunge naming a page before a revision of another page;
    /// the revision's class is purged first.</item>
    /// <item><c>d1-second-writes</c> (D-1, decision 69; ruling V2): a label assignment, a role assignment and a group
    /// membership created at A, settled, and written again at B; a project's policy and a profile's access
    /// restriction each written twice. Each later write lists nothing its row's creation listed.</item>
    /// <item>Round eighteen's histories, from <c>replays-waiting-older-peer-open</c> on (ruling F7, decisions 70 to 74 and
    /// ruling V8),
    /// are each described where they stand.</item>
    /// </list>
    /// Identifier order (ruling V1): a history draws it from its seed unless it names it. <c>x4-one-ms</c> names falling;
    /// <c>x7</c> and <c>x7b</c> name rising, the order under which they were found to catch OF7b and D2; every other
    /// history's seed draws falling.
    /// </summary>
    public static readonly (string Name, History History)[] Histories =
    [
        ("of2b", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreatePageStep(3, "A", "g3", "r3", "p2", null, "text 3"),
            new SettleStep(4, 20),
            new DeleteStep(6, "A", "g3"),
            new ClockChangeStep(7, null, "Elapse", 91 * 86400, false, 0),
            new PullStep(8, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new RunJobStep(9, "A", SiteJob.Retention),
        ])),
        ("x7", new History(75UL, false,
        [
            new CreateProjectStep(37, "A", "p37", "ops-2"),
            new CreatePageStep(38, "A", "g38", "r38", "p37", null, "shape 38"),
            new CreatePageStep(39, "A", "g39", "r39", "p37", null, "shape 39"),
            new CreatePageStep(40, "A", "g40", "r40", "p37", null, "shape 40"),
            new TakeBackupStep(42, "A", "b42"),
            new RestoreBackupStep(43, "b42", true, false, false, true, null),
            new RaceStep(47, new PullStep(45, "A#1", "B", "Everything", [], 0, 0L, null, false, null), new ExpungeStep(46, "A#1", ["p37"]), 2, 154L),
        ]) { IdentifiersFall = false }),
        ("x7b", new History(77UL, true,
        [
            new CreateProjectStep(34, "B", "p34", "ops-2"),
            new CreatePageStep(35, "B", "g35", "r35", "p34", null, "shape 35"),
            new CreatePageStep(36, "B", "g36", "r36", "p34", null, "shape 36"),
            new CreatePageStep(37, "B", "g37", "r37", "p34", null, "shape 37"),
            new TakeBackupStep(39, "B", "b39"),
            new RestoreBackupStep(40, "b39", true, false, false, true, null),
            new PullStep(41, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new RaceStep(44, new PullStep(42, "B#1", "A", "Everything", [], 0, 0L, null, false, null), new ExpungeStep(43, "B#1", ["p34"]), 1, 457L),
        ]) { IdentifiersFall = false }),
        ("t5-unstampable", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateLabelStep(2, "A", "l2", "own stamp"),
            new CreateProjectStep(3, "B", "p3", "ops"),
            new PullStep(4, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(5, null, "Elapse", 300, false, 0),
            new ClockChangeStep(6, "B", "Jump", 50, false, 0),
            new CreatePageStep(7, "B", "g7", "r7", "p3", null, "text 7"),
            new PullStep(8, "A", "B", "Through", ["c7.0"], 0, 0L, null, false, null),
            new ForgeStep(9, "A", "c7.0", "MaximalCounter"),
            new ClockChangeStep(10, "A", "Reboot", 0, false, 0),
            new CreateLabelStep(11, "A", "l11", "after the reboot"),
            new ClockChangeStep(12, null, "Elapse", 60, false, 0),
            new CreateLabelStep(13, "A", "l13", "once the clock passes the forged stamp"),
        ]) { Unregistered = true }),
        ("t5-osflag", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateLabelStep(2, "A", "l2", "own stamp"),
            new CreateProjectStep(3, "B", "p3", "ops"),
            new PullStep(4, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(5, null, "Elapse", 300, false, 0),
            new ClockChangeStep(6, "B", "Jump", 50, false, 0),
            new CreatePageStep(7, "B", "g7", "r7", "p3", null, "text 7"),
            new PullStep(8, "A", "B", "Through", ["c7.0"], 0, 0L, null, false, null),
            new ForgeStep(9, "A", "c7.0", "MaximalCounter"),
            new ClockChangeStep(10, "A", "Reboot", 0, false, 0),
            new CreateLabelStep(11, "A", "l11", "after the reboot"),
            new ClockChangeStep(12, "A", "OsFlag", 0, true, 0),
            new CreateLabelStep(13, "A", "l13", "still short of the forged stamp"),
            new ClockChangeStep(14, null, "Elapse", 60, false, 0),
            new CreateLabelStep(15, "A", "l15", "once the clock passes the forged stamp"),
            new ConvergeStep(16),
        ]) { Unregistered = true }),
        ("t5-peer-osflag", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateLabelStep(2, "A", "l2", "own stamp"),
            new CreateProjectStep(3, "B", "p3", "ops"),
            new PullStep(4, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(5, null, "Elapse", 300, false, 0),
            new ClockChangeStep(6, "B", "Jump", 50, false, 0),
            new CreatePageStep(7, "B", "g7", "r7", "p3", null, "text 7"),
            new PullStep(8, "A", "B", "Through", ["c7.0"], 0, 0L, null, false, null),
            new ForgeStep(9, "A", "c7.0", "MaximalCounter"),
            new LinkStep(10, "A", "B", false),
            new ClockChangeStep(11, "A", "Reboot", 0, false, 0),
            new CreateLabelStep(12, "A", "l12", "after the reboot"),
            new ClockChangeStep(13, "A", "OsFlag", 0, true, 0),
            new CreateLabelStep(14, "A", "l14", "with the flag set"),
            new ClockChangeStep(15, "A", "OsFlag", 0, false, 0),
            new ClockChangeStep(16, null, "Elapse", 60, false, 0),
            new CreateLabelStep(17, "A", "l17", "once the clock passes the forged stamp"),
            new ConvergeStep(18),
        ])),
        ("l62-probe", new History(62UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new ClockChangeStep(4, "A", "Restart", 60L, false, 0L),
            new CreatePageStep(6, "A", "g6", "r6", "p2", null, "purged 6"),
            new AddAttachmentStep(7, "A", "t7", "g6", "file"),
            new SetProfileAccessStep(81, "A", "f9", true),
            new CreatePageStep(82, "A", "g82", "r82", "p2", null, "shape 82"),
            new PullStep(83, "B", "A", "Through", ["c82.0"], 0, 0L, null, false, null),
            new ForgeStep(84, "B", "c82.0", "MaximalCounter"),
            new CreatePageStep(85, "B", "g85", "r85", "p2", null, "shape 85"),
            new ClockChangeStep(86, null, "Elapse", 1L, false, 0L),
            new PullStep(101, "B", "A", "InOrder", ["c100.0"], 0, 0L, null, false, null),
            new ExpungeStep(102, "B", ["g97"]),
            new SettleStep(103, 20),
            new UpdateModelProfileStep(104, "A#1", "f9", null, true),
            new TakeBackupStep(105, "B", "b105"),
            new CreatePageStep(106, "B", "g106", "r106", "p2", null, "before 106"),
            new RestoreBackupStep(107, "b105", true, true, false, true, null),
            new AddRevisionStep(108, "B#3", "r108", "g106", "r106", [], true, "stale 108"),
            new PullStep(109, "A", "B#3", "Everything", [], 0, 0L, null, false, null),
            new AddRevisionStep(121, "A", "r121", "g82", "r82", [], false, "edit 121"),
            new CreateLabelStep(122, "B", "l122", "Urgent "),
            new CreateDocumentStep(123, "B", "d123", "v123", "p2", "bytes 123"),
            new RestoreEntityStep(124, "A", "g66"),
            new UpdateProjectStep(125, "B#2", "p20", "dev", "Renamed", null, true),
            new ConvergeStep(126),
            new ClockChangeStep(127, "A#1", "OsFlag", 0L, false, 0L),
            new ClockChangeStep(128, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(129, 20),
            new RunJobStep(130, "B", SiteJob.Retention),
            new RunJobStep(131, "A", SiteJob.Retention),
            new RunJobStep(132, "B", SiteJob.ChangeLogPruning),
            new RunJobStep(133, "A", SiteJob.ChangeLogPruning),
            new CreatePageStep(134, "A", "g134", "r134", "p2", null, "shape 134"),
            new SettleStep(135, 20),
            new SettleStep(165, 20),
            new CreateProjectStep(166, "A", "p166", "dev"),
            new UpdateDocumentStep(167, "B", "d123", "Doc 167", null),
            new ExpungeStep(168, "A#2", ["c5"]),
            new CompleteRestoreStep(200, "B"),
            new ConvergeStep(169),
        ])),
        ("e31", Generator.Draw(31, Weights with { Shapes = 0, MoreShapes = 0 })),
        ("n61", new History(61UL, false,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new PullStep(4, "A", "B", "Everything", [], 0, 0L, 2, false, null),
            new TakeBackupStep(5, "B", "b5"),
            new CreatePageStep(6, "B", "g6", "r6", "p2", null, "before 6"),
            new RestoreBackupStep(7, "b5", false, true, false, true, null),
            new AddRevisionStep(8, "B#1", "r8", "g6", "r6", [], true, "stale 8"),
            new AddRevisionStep(17, "B", "r17", "g15", "r15", [], true, "second"),
            new SettleStep(18, 20),
            new ExpungeStep(19, "B", ["t16"]),
            new ExpungeStep(20, "B", ["r17"]),
            new SettleStep(21, 20),
            new CreateChunkingConfigurationStep(22, "A", "k22", 0),
            new SetActiveConfigurationStep(23, "A", "k22"),
            new CreateEmbeddingSpaceStep(24, "A", "s24", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(25, "A", "f25", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s24"),
            new SetMemberStep(26, "A", "m26", "ProjectModelPolicyEntry", "p2", "f25", null, true, null),
            new SetEmbeddingRoleStep(27, "A", "s24", "f25", EmbeddingSpaceRole.Active),
            new SettleStep(28, 20),
            new SetEmbeddingRoleStep(29, "B", "s24", "f25", EmbeddingSpaceRole.Active),
            new ClockChangeStep(30, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(31, 20),
            new RunJobStep(32, "B", SiteJob.Retention),
            new PullStep(49, "A", "B", "InOrder", ["c46.0", "c43.0"], 0, 0L, null, false, null),
            new CompleteRestoreStep(50, "A"),
            new SettleStep(51, 20),
            new PublishEmbeddingsStep(52, "A", "r37", "g37", "n43", "s24", true, 2),
            new ClockChangeStep(53, "A", "Restart", 7200L, false, 0L),
            new PullStep(54, "B#2", "A#1", "Everything", [], 0, 0L, 2, false, 2),
            new UpdatePageStep(55, "A", "g6", "Title 55", "pos3", "g37"),
            new CreatePageStep(56, "A", "g56", "r56", "p2", null, "derived 56"),
            new ConvergeStep(73),
            new ClockChangeStep(74, "B", "Reboot", 30L, false, 90L),
            new ClockChangeStep(75, "B#2", "Set", 86400L, false, 0L),
            new CreatePageStep(76, "B", "g76", "r76", "p2", null, "purged 76"),
            new AddAttachmentStep(77, "B", "t77", "g76", "file"),
            new AddRevisionStep(78, "B", "r78", "g76", "r76", [], true, "second"),
            new SettleStep(79, 20),
            new ExpungeStep(80, "A", ["t77"]),
            new ExpungeStep(81, "A", ["r76"]),
            new SettleStep(82, 20),
            new AcceptSkewStep(83, "A#2", "B"),
            new CreatePageStep(84, "A", "g84", "r84", "p2", null, "derived 84"),
            new SettleStep(85, 20),
            new PublishGenerationStep(86, "A", "n86", "r84", "g84", 1, 1, "k22", ["chunk one", "chunk two"]),
            new PublishGenerationStep(87, "B", "n87", "r84", "g84", 1, 1, "k22", ["chunk one", "chunk two"]),
            new PublishGenerationStep(88, "A", "n88", "r84", "g84", 2, 1, "k22", ["chunk one", "chunk three"]),
            new SettleStep(89, 20),
            new PublishEmbeddingsStep(90, "A", "r84", "g84", "n86", "s24", false, 1),
            new SettleStep(91, 20),
            new CreateProjectStep(92, "A", "p92", "OPS"),
            new CreatePageStep(93, "A", "g93", "r93", "p92", null, "shape 93"),
            new CreatePageStep(94, "A", "g94", "r94", "p92", null, "shape 94"),
            new SettleStep(95, 20),
            new RaceStep(98, new AddRevisionStep(96, "B", "r96", "g93", "r93", [], true, "raced 96"), new ExpungeStep(97, "A", ["p92"]), 1, 307L),
            new ExpungeStep(99, "A", ["p92"]),
            new SettleStep(100, 20),
            new PullStep(101, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(102, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(103, 20),
            new RunJobStep(104, "B", SiteJob.Retention),
            new RunJobStep(105, "A", SiteJob.Retention),
            new RunJobStep(106, "B", SiteJob.ChangeLogPruning),
            new RunJobStep(107, "A", SiteJob.ChangeLogPruning),
            new ConfigurePeerStep(108, "A#1", "B", PeerAction.Deregister),
            new AddRevisionStep(109, "A", "r109", "g66", "r68", [], true, "edit 109"),
            new PublishEmbeddingsStep(110, "B", "r56", "g56", "n60", "s24", true, 3),
            new ClockChangeStep(111, "B", "Suspend", 259200L, false, 0L),
            new SetBuildStep(112, "B", "Rules:2:1"),
            new CreateLabelStep(113, "A#2", "l113", "urgent"),
            new ConfigurePeerStep(114, "B", "A", PeerAction.Deregister),
        ])),
        ("d4-stub", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(3, "A", "k3", 0),
            new SetActiveConfigurationStep(4, "A", "k3"),
            new CreateEmbeddingSpaceStep(5, "A", "s5", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(6, "A", "f6", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s5"),
            new SetEmbeddingRoleStep(7, "A", "s5", "f6", EmbeddingSpaceRole.Active),
            new CreatePageStep(8, "A", "g8", "r8", "p2", null, "shape 8"),
            new PublishGenerationStep(9, "A", "n9", "r8", "g8", 1, 1, "k3", ["chunk one", "chunk two"]),
            new PublishEmbeddingsStep(10, "A", "r8", "g8", "n9", "s5", false, 0),
            new ExpungeStep(11, "A", ["g8"]),
            new SettleStep(12, 20),
        ])),
        ("g8-chunks", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(3, "A", "k3", 0),
            new SetActiveConfigurationStep(4, "A", "k3"),
            new CreatePageStep(5, "A", "g5", "r5", "p2", null, "shape 5"),
            new SettleStep(6, 20),
            new PublishGenerationStep(7, "A", "n7", "r5", "g5", 1, 1, "k3", ["chunk ex"]),
            new SettleStep(8, 20),
            new AddRevisionStep(9, "A", "r9", "g5", "r5", [], true, "at the origin 9"),
            new ClockChangeStep(10, null, "Elapse", 91 * 86400, false, 0),
            new RunJobStep(11, "A", SiteJob.ChunkCollection),
            new ExpungeStep(12, "A", ["r9"]),
            new PublishGenerationStep(13, "A", "n13", "r5", "g5", 1, 1, "k3", ["chunk zed"]),
            new SettleStep(14, 20),
        ])),
        ("floors17", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(3, "A", "k3", 0),
            new SetActiveConfigurationStep(4, "A", "k3"),
            new CreateEmbeddingSpaceStep(5, "A", "s5", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(6, "A", "f6", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s5"),
            new SetEmbeddingRoleStep(7, "A", "s5", "f6", EmbeddingSpaceRole.Active),
            new CreatePageStep(8, "A", "g8", "r8", "p2", null, "text 8"),
            new CreatePageStep(9, "A", "g9", "r9", "p2", null, "text 9"),
            new CreatePageStep(10, "A", "g10", "r10", "p2", null, "text 10"),
            new CreatePageStep(11, "A", "g11", "r11", "p2", null, "text 11"),
            new SettleStep(12, 20),
            new SetEmbeddingRoleStep(13, "B", "s5", "f6", EmbeddingSpaceRole.Active),
            new PublishGenerationStep(14, "A", "n14", "r8", "g8", 1, 1, "k3", ["chunk one"]),
            new PublishGenerationStep(15, "B", "n15", "r8", "g8", 1, 1, "k3", ["chunk other"]),
            new PublishGenerationStep(16, "A", "n16", "r9", "g9", 1, 1, "k3", ["chunk one"]),
            new DeleteStep(17, "A", "g10"),
            new SettleStep(18, 20),
            new PublishEmbeddingsStep(19, "B", "r9", "g9", "n16", "s5", false, 1),
            new PublishGenerationStep(20, "A", "n20", "r9", "g9", 2, 1, "k3", ["chunk two"]),
            new ExpungeStep(21, "A", ["g11"]),
            new ExpungeStep(22, "B", ["g11"]),
            new SettleStep(23, 20),
            new ClockChangeStep(24, null, "Elapse", 91 * 86400, false, 0),
            new SettleStep(25, 20),
            new RunJobStep(26, "B", SiteJob.EmbeddingReconciler),
            new RunJobStep(27, "A", SiteJob.Retention),
            new TakeBackupStep(28, "A", "b28"),
            new LinkStep(29, "A", "B", false),
            new RestoreBackupStep(30, "b28", true, false, true, true, null),
            new CreateLabelStep(31, "A", "l31", "degraded 31"),
            new CreateLabelStep(32, "B", "l32", "beside 32"),
            new ClockChangeStep(33, null, "Elapse", 60, false, 0),
            new CreateLabelStep(34, "A", "l34", "degraded 34"),
            new ClockChangeStep(35, null, "Elapse", 60, false, 0),
            new CreateLabelStep(36, "A", "l36", "degraded 36"),
            new ClockChangeStep(37, null, "Elapse", 60, false, 0),
            new CreateLabelStep(38, "A", "l38", "degraded 38"),
            new ClockChangeStep(39, null, "Elapse", 60, false, 0),
            new StopInstanceStep(40, "B"),
            new CreateLabelStep(41, "B", "l41", "stopped 41"),
            new CreateLabelStep(42, "B", "l42", "stopped 42"),
            new ConvergeStep(43),
        ])),
        ("awaiting-invalid-peer", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateLabelStep(2, "A", "l2", "own stamp"),
            new CreateProjectStep(3, "B", "p3", "ops"),
            new PullStep(4, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(5, null, "Elapse", 300, false, 0),
            new LinkStep(6, "A", "B", false),
            new ClockChangeStep(7, "A", "Reboot", 0, false, 0),
            new CreateLabelStep(8, "A", "l8", "after the reboot"),
            new ClockChangeStep(9, "A", "OsFlag", 0, true, 0),
            new CreateProjectStep(10, "A", "p10", "Not a key!"),
            new ClockChangeStep(11, "A", "OsFlag", 0, false, 0),
            new CreateLabelStep(12, "A", "l12", "an ordinary write"),
            new ConvergeStep(13),
        ])),
        ("empty-update-peer", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateLabelStep(2, "A", "l2", "own stamp"),
            new CreateProjectStep(3, "B", "p3", "ops"),
            new PullStep(4, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(5, null, "Elapse", 300, false, 0),
            new LinkStep(6, "A", "B", false),
            new ClockChangeStep(7, "A", "Reboot", 0, false, 0),
            new CreateLabelStep(8, "A", "l8", "after the reboot"),
            new ClockChangeStep(9, "A", "OsFlag", 0, true, 0),
            new UpdateProjectStep(10, "A", "p3", null, null, null, null),
            new ClockChangeStep(11, "A", "OsFlag", 0, false, 0),
            new CreateLabelStep(12, "A", "l12", "an ordinary write"),
            new ConvergeStep(13),
        ])),
        ("empty-update-nopeer", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateLabelStep(2, "A", "l2", "own stamp"),
            new CreateProjectStep(3, "B", "p3", "ops"),
            new PullStep(4, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(5, null, "Elapse", 300, false, 0),
            new ClockChangeStep(6, "B", "Jump", 50, false, 0),
            new CreatePageStep(7, "B", "g7", "r7", "p3", null, "text 7"),
            new PullStep(8, "A", "B", "Through", ["c7.0"], 0, 0L, null, false, null),
            new ForgeStep(9, "A", "c7.0", "MaximalCounter"),
            new ClockChangeStep(10, "A", "Reboot", 0, false, 0),
            new CreateLabelStep(11, "A", "l11", "after the reboot"),
            new ClockChangeStep(12, null, "Elapse", 60, false, 0),
            new UpdateProjectStep(13, "A", "p3", null, null, null, null),
            new CreateLabelStep(14, "A", "l14", "an ordinary write"),
            new ConvergeStep(15),
        ]) { Unregistered = true }),
        ("nopeer-label", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateLabelStep(2, "A", "l2", "own stamp"),
            new CreateProjectStep(3, "B", "p3", "ops"),
            new PullStep(4, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(5, null, "Elapse", 300, false, 0),
            new ClockChangeStep(6, "B", "Jump", 50, false, 0),
            new CreatePageStep(7, "B", "g7", "r7", "p3", null, "text 7"),
            new PullStep(8, "A", "B", "Through", ["c7.0"], 0, 0L, null, false, null),
            new ForgeStep(9, "A", "c7.0", "MaximalCounter"),
            new ClockChangeStep(10, "A", "Reboot", 0, false, 0),
            new CreateLabelStep(11, "A", "l11", "after the reboot"),
            new ClockChangeStep(12, null, "Elapse", 60, false, 0),
            new CreateLabelStep(13, "A", "l13", "own stamp"),
            new CreateLabelStep(14, "A", "l14", "an ordinary write"),
            new ConvergeStep(15),
        ]) { Unregistered = true }),
        ("credential-update", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreatePrincipalStep(2, "A", "u2", "LocalUser", "Sam", null),
            new SetCredentialStep(3, "A", "u2", "pw3", true, null, null),
            new SetCredentialStep(4, "A", "u2", null, false, null, null),
            new ConvergeStep(5),
        ])),
        ("relation-absent-row", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreatePrincipalStep(3, "A", "u3", "LocalUser", "Sam", null),
            new SettleStep(4, 20),
            new TakeBackupStep(5, "A", "b5"),
            new SetMemberStep(6, "A", "m6", "ProjectMembership", "p2", "u3", ProjectRole.Viewer, false, null),
            new SettleStep(7, 20),
            new SetMemberStep(8, "B", "m8", "ProjectMembership", "p2", "u3", ProjectRole.Editor, false, null),
            new SettleStep(9, 20),
            new RestoreBackupStep(10, "b5", true, true, true, false, null),
            new PullStep(11, "A", "B", "InOrder", ["c8.0"], 0, 0L, null, false, null),
            new PullStep(12, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(13, "A"),
            new ConvergeStep(14),
        ])),
        ("nopeer-expunge-first", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateLabelStep(2, "A", "l2", "own stamp"),
            new CreateProjectStep(3, "B", "p3", "ops"),
            new PullStep(4, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CreatePageStep(20, "A", "g20", "r20", "p3", null, "text 20"),
            new ClockChangeStep(5, null, "Elapse", 300, false, 0),
            new ClockChangeStep(6, "B", "Jump", 50, false, 0),
            new CreatePageStep(7, "B", "g7", "r7", "p3", null, "text 7"),
            new PullStep(8, "A", "B", "Through", ["c7.0"], 0, 0L, null, false, null),
            new ForgeStep(9, "A", "c7.0", "MaximalCounter"),
            new ClockChangeStep(10, "A", "Reboot", 0, false, 0),
            new CreateLabelStep(11, "A", "l11", "after the reboot"),
            new ClockChangeStep(12, null, "Elapse", 60, false, 0),
            new ExpungeStep(13, "A", ["g20"]),
            new CreateLabelStep(14, "A", "l14", "an ordinary write"),
            new ConvergeStep(15),
        ]) { Unregistered = true }),
        ("nopeer-adoption-first", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateLabelStep(2, "A", "l2", "own stamp"),
            new CreateProjectStep(3, "B", "p3", "ops"),
            new PullStep(4, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(5, null, "Elapse", 300, false, 0),
            new ClockChangeStep(6, "B", "Jump", 50, false, 0),
            new CreatePageStep(7, "B", "g7", "r7", "p3", null, "text 7"),
            new PullStep(8, "A", "B", "Through", ["c7.0"], 0, 0L, null, false, null),
            new ForgeStep(9, "A", "c7.0", "MaximalCounter"),
            new ClockChangeStep(10, "A", "Reboot", 0, false, 0),
            new CreateLabelStep(11, "A", "l11", "after the reboot"),
            new TakeBackupStep(12, "A", "b12"),
            new RestoreBackupStep(13, "b12", false, true, true, false, null),
            new ClockChangeStep(16, "A", "Reboot", 0, false, 0),
            new ClockChangeStep(17, null, "Elapse", 60, false, 0),
            new CompleteRestoreStep(18, "A"),
            new CreateLabelStep(19, "A", "l19", "an ordinary write"),
            new ConvergeStep(20),
        ]) { Unregistered = true }),
        ("completion", new History(1UL, true, CompletionAfterReboot()) { Unregistered = false }),
        ("completion-nopeer", new History(1UL, true, CompletionAfterReboot()) { Unregistered = true }),
        ("awaiting-invalid-nopeer", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateLabelStep(2, "A", "l2", "own stamp"),
            new CreateProjectStep(3, "B", "p3", "ops"),
            new PullStep(4, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(5, null, "Elapse", 300, false, 0),
            new ClockChangeStep(6, "B", "Jump", 50, false, 0),
            new CreatePageStep(7, "B", "g7", "r7", "p3", null, "text 7"),
            new PullStep(8, "A", "B", "Through", ["c7.0"], 0, 0L, null, false, null),
            new ForgeStep(9, "A", "c7.0", "MaximalCounter"),
            new ClockChangeStep(10, "A", "Reboot", 0, false, 0),
            new CreateLabelStep(11, "A", "l11", "after the reboot"),
            new ClockChangeStep(12, null, "Elapse", 60, false, 0),
            new ClockChangeStep(13, "A", "OsFlag", 0, true, 0),
            new CreateProjectStep(14, "A", "p14", "Not a key!"),
            new ClockChangeStep(15, "A", "OsFlag", 0, false, 0),
            new CreateLabelStep(16, "A", "l16", "an ordinary write"),
            new ConvergeStep(17),
        ]) { Unregistered = true }),
        ("x4-one-ms", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreatePageStep(3, "A", "g3", "r3", "p2", null, "text 3"),
            new CreatePageStep(4, "A", "g4", "r4", "p2", null, "text 4"),
            new CreatePageStep(5, "A", "g5", "r5", "p2", null, "text 5"),
            new CreateDocumentStep(6, "A", "d6", "v6", "p2", "bytes 6"),
            new CreateDocumentStep(7, "A", "d7", "v7", "p2", "bytes 7"),
            new ExpungeStep(8, "A", ["p2"]),
            new ConvergeStep(9),
        ]) { IdentifiersFall = true }),
        ("x7-classes", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreatePageStep(3, "A", "g3", "r3", "p2", null, "text 3"),
            new CreatePageStep(4, "A", "g4", "r4", "p2", null, "text 4"),
            new AddRevisionStep(5, "A", "r5", "g4", "r4", [], true, "second"),
            new SettleStep(6, 20),
            new ExpungeStep(7, "A", ["g3", "r5"]),
            new ConvergeStep(8),
        ])),
        ("d1-second-writes", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreatePageStep(3, "A", "g3", "r3", "p2", null, "text 3"),
            new CreateLabelStep(4, "A", "l4", "topic"),
            new SetMemberStep(5, "A", "m5", "LabelAssignment", "l4", "g3", null, true, null),
            new CreatePrincipalStep(6, "A", "u6", "LocalUser", "Sam", null),
            new SetMemberStep(7, "A", "m7", "RoleAssignment", "u6", null, null, false, SystemRole.ProjectCreator),
            new CreatePrincipalStep(8, "A", "k8", "LocalGroup", "Readers", null),
            new SetMemberStep(9, "A", "m9", "LocalGroupMembership", "k8", "u6", null, true, null),
            new SetProjectPolicyStep(10, "A", "p2", true, null),
            new CreateEmbeddingSpaceStep(11, "A", "s11", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(12, "A", "f12", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s11"),
            new SetProfileAccessStep(13, "A", "f12", true),
            new SettleStep(14, 20),
            new SetMemberStep(15, "B", "m15", "LabelAssignment", "l4", "g3", null, false, null),
            new SetMemberStep(16, "B", "m16", "RoleAssignment", "u6", null, null, true, SystemRole.ProjectCreator),
            new SetMemberStep(17, "B", "m17", "LocalGroupMembership", "k8", "u6", null, false, null),
            new SetProjectPolicyStep(18, "B", "p2", false, null),
            new SetProfileAccessStep(19, "B", "f12", false),
            new SettleStep(20, 20),
            new ConvergeStep(21),
        ])),

        // Round eighteen, ruling F7: seed 1013 of the long run, reduced. A restores replacing and stops before its
        // replay (A#2); B restores beside its old instance, opens degraded (B#2), and is restored again replacing
        // (B#3), which waits on A#2 as A#2 waits on B#3 (decision 57's limit); B#2 is started again and writes r66.
        // The convergence point replays A#2 from B#2, the newest instance of B in reach, and everything comes to rest.
        ("replays-waiting-older-peer-open", new History(1013UL, true,
        [
            new TakeBackupStep(4, "A", "b4"),
            new CreateProjectStep(5, "A", "p5", "ops-2"),
            new SettleStep(6, 20),
            new CreatePageStep(7, "B", "g7", "r7", "p5", null, "late 7"),
            new RestoreBackupStep(9, "b4", true, true, true, false, null),
            new TakeBackupStep(12, "B", "b12"),
            new RestoreBackupStep(14, "b12", true, false, false, true, null),
            new TakeBackupStep(53, "B", "b53"),
            new RestoreBackupStep(54, "b53", true, false, true, false, null),
            new StartInstanceStep(62, "B#2"),
            new AddRevisionStep(66, "B#2", "r66", "g7", "r7", [], false, "edit 66"),
            new ConvergeStep(69),
        ])),

        // Round eighteen, decision 70 (seed 1001 of the long run): a generation published with no chunks for a revision
        // already superseded, and one with a chunk beside it; 91 days; a chunk collection takes the second and keeps the
        // first, whose empty set stays held.
        ("empty-generation-kept", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(3, "A", "k3", 0),
            new CreatePageStep(4, "A", "g4", "r4", "p2", null, "before 4"),
            new AddRevisionStep(5, "A", "r5", "g4", "r4", [], true, "stale 5"),
            new PublishGenerationStep(6, "A", "n6", "r4", "g4", 1, 1, "k3", []),
            new CreatePageStep(7, "A", "g7", "r7", "p2", null, "before 7"),
            new AddRevisionStep(8, "A", "r8", "g7", "r7", [], true, "stale 8"),
            new PublishGenerationStep(9, "A", "n9", "r7", "g7", 1, 1, "k3", ["chunk nine"]),
            new ClockChangeStep(10, null, "Elapse", 91 * 86400, false, 0),
            new RunJobStep(11, "A", SiteJob.ChunkCollection),
        ])),

        // Round eighteen, decision 71: three generations of one revision, the lexically active one with a chunk, one with
        // no chunks and one with a chunk below it; B seeded from A holds the active set and the empty one, not the third.
        ("seed-holds-empty-sets", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(3, "A", "k3", 0),
            new SetActiveConfigurationStep(4, "A", "k3"),
            new CreatePageStep(5, "A", "g5", "r5", "p2", null, "text 5"),
            new PublishGenerationStep(6, "A", "n6", "r5", "g5", 3, 1, "k3", ["chunk six"]),
            new PublishGenerationStep(7, "A", "n7", "r5", "g5", 1, 1, "k3", []),
            new PublishGenerationStep(8, "A", "n8", "r5", "g5", 2, 1, "k3", ["chunk eight"]),
            new ExportSeedStep(9, "A", "e9"),
            new SeedSiteStep(10, "e9", "B", false, null),
        ])),

        // Round eighteen, decision 72 (the pending mark, taken at a completion's answer and nowhere else). q5: e139
        // reduced to nine steps; A#3, its mark pending, pulls everything from the retired, open B#1 and is completed.
        ("mark-q5", new History(139UL, false,
        [
            new TakeBackupStep(43, "A", "b43"),
            new RestoreBackupStep(52, "b43", true, false, false, true, 86400),
            new TakeBackupStep(53, "A", "b53"),
            new TakeBackupStep(70, "B", "b70"),
            new RestoreBackupStep(72, "b70", true, false, false, true, null),
            new SettleStep(83, 20),
            new RestoreBackupStep(84, "b53", true, true, false, true, 86400),
            new PullStep(88, "A", "B#1", "Everything", [], 0, 0, null, false, null),
            new CompleteRestoreStep(89, "A"),
        ])),

        // q4: the same with B#1 writing first and the pull a handshake only.
        ("mark-q4", new History(139UL, false,
        [
            new TakeBackupStep(43, "A", "b43"),
            new RestoreBackupStep(52, "b43", true, false, false, true, 86400),
            new TakeBackupStep(53, "A", "b53"),
            new CreateProjectStep(60, "B#1", "p60", "ops"),
            new TakeBackupStep(70, "B", "b70"),
            new RestoreBackupStep(72, "b70", true, false, false, true, null),
            new SettleStep(83, 20),
            new RestoreBackupStep(84, "b53", true, true, false, true, 86400),
            new PullStep(88, "A", "B#1", "Handshake", [], 0, 0, null, false, null),
            new CompleteRestoreStep(89, "A"),
        ])),

        // Residual shape 1 without the acknowledgement: A restored while B was stopped pulls everything from B, B stops,
        // A is completed with its call unanswered and stays replaying, its mark still pending.
        ("mark-s1-unanswered", new History(7UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(6, "B", "g6", "r6", "p1", null, "text 6"),
            new SettleStep(7, 20),
            new StopInstanceStep(8, "B"),
            new RestoreBackupStep(9, "b3", true, true, true, false, null),
            new StartInstanceStep(10, "B"),
            new PullStep(11, "A", "B", "Everything", [], 0, 0, null, false, null),
            new StopInstanceStep(12, "B"),
            new CompleteRestoreStep(13, "A"),
        ])),

        // Residual shape 2 with the acknowledgement: the pull a handshake only; the completion unanswered opens degraded.
        ("mark-s2-degraded", new History(7UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(6, "B", "g6", "r6", "p1", null, "text 6"),
            new SettleStep(7, 20),
            new StopInstanceStep(8, "B"),
            new RestoreBackupStep(9, "b3", true, true, true, true, null),
            new StartInstanceStep(10, "B"),
            new PullStep(11, "A", "B", "Handshake", [], 0, 0, null, false, null),
            new StopInstanceStep(12, "B"),
            new CompleteRestoreStep(13, "A"),
        ])),

        // Residual shape 4: the older B#1 answers A's pull; B#2 is completed; A's completion asks B#1, which answered last. Since
        // decision 98 that answer gives the mark and opens nothing: A, acknowledged, opens degraded.
        ("mark-s4", new History(7UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "bA"),
            new CreatePageStep(6, "B", "g6", "r6", "p1", null, "text 6"),
            new TakeBackupStep(7, "B", "bB"),
            new CreatePageStep(8, "B", "g8", "r8", "p1", null, "text 8"),
            new RestoreBackupStep(9, "bB", true, true, false, false, null),
            new PullStep(10, "B", "A", "Everything", [], 0, 0, null, false, null),
            new PullStep(11, "B#1", "A", "Handshake", [], 0, 0, null, false, null),
            new RestoreBackupStep(14, "bA", true, true, true, true, null),
            new PullStep(15, "A", "B#1", "Everything", [], 0, 0, null, false, null),
            new CompleteRestoreStep(16, "B"),
            new CompleteRestoreStep(17, "A"),
        ])),

        // The fresh adoption (I-6, decision 72): A#2 adopts a day ahead and B hears of it; A#3, restored beside while B
        // was stopped, adopts lower with its mark pending; the completion's answer shows A#2's incarnation above its own,
        // and A#3 adopts afresh.
        ("fresh-adoption", new History(7UL, false, FreshAdoption(false))),

        // The same with a pull answered first: it tells A#3 it is retired, and the completion makes no fresh adoption (I-8).
        // Completed again, refused again (what 26 gave toward the floor of the refused completion; ruling V8).
        ("fresh-adoption-pull-first", new History(7UL, false, FreshAdoption(true))),

        // Round eighteen, decision 73 (the product's tests run against the model). M41: a conversations request whose
        // period ends before it begins is refused as invalid; one whose period is whole commits.
        ("m41-period", new History(7UL, false,
        [
            new CreatePrincipalStep(2, "A", "u1", "LocalUser", "Pat", null),
            new CreateConversationStep(3, "A", "c1", ConversationKind.General, "u1"),
            new ExpungeConversationsOfStep(5, "A", "u1", null, 10, 5),
            new ExpungeConversationsOfStep(6, "A", "u1", null, 0, 1),
        ])),

        // M42: a conversation created at the issuing site raced against a request for every conversation of its owner,
        // under the race seed at which the old model was reported; the request looks again and purges it too.
        ("m42-race", new History(7UL, false,
        [
            new SettleStep(1, 20),
            new CreatePrincipalStep(2, "A", "u1", "LocalUser", "Pat", null),
            new SettleStep(3, 20),
            new CreateConversationStep(4, "A", "c1", ConversationKind.Documents, "u1"),
            new CreateConversationStep(5, "A", "c2", ConversationKind.General, "u1"),
            new RaceStep(8, new CreateConversationStep(6, "A", "c3", ConversationKind.Documents, "u1"), new ExpungeConversationsOfStep(7, "A", "u1", null, null, null), 3, 12),
            new SettleStep(9, 20),
        ])),

        // M44: A deregisters B, is backed up and restored isolated; replication enabled, it opens; a write commits.
        ("m44", new History(7UL, false,
        [
            new CreateProjectStep(2, "A", "p1", "ops"),
            new ConfigurePeerStep(3, "A", "B", PeerAction.Deregister),
            new TakeBackupStep(4, "A", "b1"),
            new RestoreBackupStep(5, "b1", false, false, true, false, null),
            new EnableReplicationStep(6, "A", false),
            new CompleteRestoreStep(7, "A"),
            new CreateProjectStep(8, "A", "p2", "after"),
        ])),

        // M45: a rejoining restore of a backup older than B's seed point, its mark pending; the peer back in reach, the
        // completion takes the mark and makes the pruned-history check, which stops it there.
        ("m45", new History(7UL, false,
        [
            new CreateProjectStep(2, "A", "p1", "ops"),
            new CreatePageStep(3, "A", "g1", "r1", "p1", null, "page text"),
            new SettleStep(4, 20),
            new TakeBackupStep(5, "A", "b1"),
            new UpdatePageStep(6, "A", "g1", "after the backup", null, null),
            new SettleStep(7, 20),
            new ExportSeedStep(8, "A", "e1"),
            new SeedSiteStep(9, "e1", "B", false, null),
            new LinkStep(10, "A", "B", false),
            new RestoreBackupStep(11, "b1", true, false, true, false, null),
            new LinkStep(12, "A", "B", true),
            new CompleteRestoreStep(13, "A"),
            new CompleteRestoreStep(14, "A"),
            new CreateProjectStep(15, "A", "p2", "refused"),
        ])),

        // M46 (excuse E11 narrowed): a rejoin from a backup older than the peer's seed point, stopped by the pruned-history
        // check; the instance has adopted no incarnation and shows none, in both worlds, which the oracle now compares.
        ("m46-pruned", new History(7UL, false,
        [
            new CreateProjectStep(2, "A", "p1", "ops"),
            new CreatePageStep(3, "A", "g1", "r1", "p1", null, "page text"),
            new SettleStep(4, 20),
            new TakeBackupStep(5, "A", "b1"),
            new UpdatePageStep(6, "A", "g1", "after the backup 1", null, null),
            new SettleStep(8, 20),
            new ExportSeedStep(9, "A", "e1"),
            new SeedSiteStep(10, "e1", "B", false, null),
            new RestoreBackupStep(11, "b1", true, false, true, false, null),
            new CompleteRestoreStep(12, "A"),
            new CreateProjectStep(13, "A", "p2", "refused"),
        ])),

        // M47: r3 waits at B for r2, whose purge (A's expunge, A two hours ahead) is deferred for skew; past the bound the
        // waiting change joins that purge's report of skew, and no report of lost history's shape is made.
        ("m47", new History(7UL, false,
        [
            new CreateProjectStep(2, "A", "p1", "ops"),
            new CreatePageStep(3, "A", "g1", "r1", "p1", null, "page text"),
            new SettleStep(4, 20),
            new LinkStep(5, "A", "B", false),
            new AddRevisionStep(6, "A", "r2", "g1", "r1", [], false, "rev 2"),
            new AddRevisionStep(7, "A", "r3", "g1", "r2", [], false, "rev 3"),
            new ClockChangeStep(8, "A", "Reboot", 0, true, 7200),
            new ExpungeStep(9, "A", ["r2"]),
            new LinkStep(10, "A", "B", true),
            new PullStep(11, "B", "A", "Everything", [], 0, 0, null, false, null),
            new ClockChangeStep(12, "B", "Elapse", 86399, false, 0),
            new ClockChangeStep(13, "B", "Elapse", 2, false, 0),
        ])),

        // M48: a message from B, 90 s ahead, waits at A for skew under a build that cannot read it; its source is expunged;
        // the build made current, the override judges it under that build and applies it redacted.
        ("m48", new History(7UL, false,
        [
            new CreateProjectStep(2, "A", "p1", "ops"),
            new CreatePageStep(3, "A", "g1", "r1", "p1", null, "page text"),
            new CreateConversationStep(4, "A", "c1", ConversationKind.Documents, null),
            new SettleStep(5, 20),
            new SetBuildStep(6, "A", "Unknown:Message.Create"),
            new ClockChangeStep(7, "B", "Reboot", 0, true, 90),
            new AddMessageStep(8, "B", "x1", "c1", MessageRole.Assistant, "override-unread", ["r1|g1"], [], null, null),
            new PullStep(9, "A", "B", "Everything", [], 0, 0, null, false, null),
            new ExpungeStep(10, "A", ["g1"]),
            new SetBuildStep(11, "A", "Current"),
            new AcceptSkewStep(12, "A", "B"),
        ])),

        // M49: cut off, B moves the page into a project A expunges meanwhile and embeds it there; A's pull discards B's
        // set at step 4 of D-4, its source orphaned.
        ("m49", new History(7UL, false,
        [
            .. DerivedSetup(true),
            new CreateProjectStep(12, "A", "p2", "other"),
            new PublishGenerationStep(13, "A", "n1", "r1", "g1", 1, 1, "k1", ["text"]),
            new SettleStep(14, 20),
            new LinkStep(15, "A", "B", false),
            new PublishEmbeddingsStep(16, "A", "r1", "g1", "n1", "s1", false, 0),
            new MoveStep(17, "B", "g1", "p2", null, true),
            new PublishEmbeddingsStep(18, "B", "r1", "g1", "n1", "s1", false, 1),
            new ExpungeStep(19, "A", ["p2"]),
            new LinkStep(20, "A", "B", true),
            new PullStep(21, "A", "B", "Everything", [], 0, 0, null, false, null),
        ])),

        // M50: three generations of r1 at A, collected after 91 days with r2 current; gx derived again; r2 expunged, so r1
        // is current again; another configuration made active; a collection at once takes gx alone, its minimum age
        // running from when it last was active, not from when its chunks were stored again.
        ("m50", new History(7UL, false,
        [
            .. DerivedSetup(true),
            new CreateChunkingConfigurationStep(12, "A", "k2", 1),
            new PublishGenerationStep(13, "A", "nx", "r1", "g1", 1, 1, "k1", ["x"]),
            new PublishGenerationStep(14, "A", "ng", "r1", "g1", 2, 1, "k1", ["g"]),
            new PublishGenerationStep(15, "A", "nc", "r1", "g1", 1, 1, "k2", ["c"]),
            new SettleStep(16, 20),
            new PublishEmbeddingsStep(17, "B", "r1", "g1", "ng", "s1", false, 0),
            new LinkStep(18, "A", "B", false),
            new AddRevisionStep(19, "A", "r2", "g1", "r1", [], false, "second"),
            new ClockChangeStep(20, null, "Elapse", 91 * 86400, false, 0),
            new RunJobStep(21, "A", SiteJob.ChunkCollection),
            new PublishGenerationStep(22, "A", "nx2", "r1", "g1", 1, 1, "k1", ["x"]),
            new ExpungeStep(23, "A", ["r2"]),
            new SetActiveConfigurationStep(25, "A", "k2"),
            new RunJobStep(26, "A", SiteJob.ChunkCollection),
        ])),

        // M51: g's chunks collected at both sites, B's set of g waiting at A under step 9 of D-4; A's build then cannot
        // read a set, and a handshake judges the buffer again: the set shows as unknown.
        ("m51", new History(7UL, false,
        [
            .. DerivedSetup(true),
            new PublishGenerationStep(12, "A", "n1", "r1", "g1", 1, 1, "k1", ["X"]),
            new SettleStep(13, 20),
            new PublishEmbeddingsStep(14, "B", "r1", "g1", "n1", "s1", false, 0),
            new LinkStep(15, "A", "B", false),
            new AddRevisionStep(16, "A", "r2", "g1", "r1", [], false, "at A"),
            new AddRevisionStep(17, "B", "r3", "g1", "r1", [], false, "at B"),
            new RunJobStep(18, "B", SiteJob.EmbeddingReconciler),
            new ClockChangeStep(19, null, "Elapse", 91 * 86400, false, 0),
            new RunJobStep(20, "A", SiteJob.ChunkCollection),
            new RunJobStep(21, "B", SiteJob.ChunkCollection),
            new ExpungeStep(22, "A", ["r2"]),
            new ExpungeStep(23, "B", ["r3"]),
            new LinkStep(24, "A", "B", true),
            new SettleStep(25, 20),
            new SetBuildStep(26, "A", "Unknown:EmbeddingSet.PublishEmbeddings"),
            new PullStep(27, "A", "B", "Handshake", [], 0, 0, null, false, null),
            new AddRevisionStep(28, "B", "r4", "g1", "r1", [], false, "B moves its stream"),
            new SettleStep(29, 20),
        ])),

        // M52: only A serves the space; B seeded from A; 91 days; at B, not yet told what it serves, a collection keeps the
        // chunks under the vectors its seed carried.
        ("m52", new History(7UL, false,
        [
            .. DerivedSetup(false),
            new PublishGenerationStep(11, "A", "n1", "r1", "g1", 1, 1, "k1", ["chunk one", "chunk two"]),
            new PublishEmbeddingsStep(12, "A", "r1", "g1", "n1", "s1", false, 0),
            new ExportSeedStep(13, "A", "e1"),
            new SeedSiteStep(14, "e1", "B", false, null),
            new PublishGenerationStep(15, "A", "n2", "r1", "g1", 2, 1, "k1", ["chunk one", "chunk three"]),
            new PullStep(16, "B", "A", "Everything", [], 0, 0, null, false, null),
            new ClockChangeStep(17, null, "Elapse", 91 * 86400, false, 0),
            new RunJobStep(18, "B", SiteJob.EmbeddingReconciler),
            new RunJobStep(19, "B", SiteJob.ChunkCollection),
        ])),

        // Round eighteen, ruling V8: what core seeds 26, 63 and 150 gave toward the floors, now they have left. Two writes
        // to an expunged page, refused as purged; eight pulls from B stopped; B deregistered at A and refused three times; A
        // restored isolated, through, beside, and written at while isolated.
        ("floors18", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreatePageStep(3, "A", "g3", "r3", "p2", null, "text 3"),
            new SettleStep(4, 20),
            new ExpungeStep(5, "A", ["g3"]),
            new AddRevisionStep(6, "A", "r6", "g3", "r3", [], false, "after 6"),
            new AddRevisionStep(7, "A", "r7", "g3", "r3", [], false, "after 7"),
            new StopInstanceStep(8, "B"),
            new PullStep(9, "A", "B", "Everything", [], 0, 0, null, false, null),
            new PullStep(10, "A", "B", "Everything", [], 0, 0, null, false, null),
            new PullStep(11, "A", "B", "Everything", [], 0, 0, null, false, null),
            new PullStep(12, "A", "B", "Everything", [], 0, 0, null, false, null),
            new PullStep(13, "A", "B", "Everything", [], 0, 0, null, false, null),
            new PullStep(14, "A", "B", "Everything", [], 0, 0, null, false, null),
            new PullStep(15, "A", "B", "Everything", [], 0, 0, null, false, null),
            new PullStep(16, "A", "B", "Everything", [], 0, 0, null, false, null),
            new StartInstanceStep(17, "B"),
            new ConfigurePeerStep(18, "A", "B", PeerAction.Deregister),
            new PullStep(19, "B", "A", "Everything", [], 0, 0, null, false, null),
            new PullStep(20, "B", "A", "Everything", [], 0, 0, null, false, null),
            new PullStep(21, "B", "A", "Everything", [], 0, 0, null, false, null),
            new TakeBackupStep(22, "A", "b22"),
            new RestoreBackupStep(23, "b22", false, false, false, false, null),
            new CreateLabelStep(24, "A", "l24", "isolated 24"),
        ])),

        // Round eighteen, ruling V8: what core seed 107 gave toward the floors (D-4's rejection of reused coordinates). Two generations and their embedding sets at
        // A, pulled by B; a copy of the first set delivered to B again at its own coordinates; B stopped and written at
        // three times.
        ("floors18-derived", new History(7UL, false,
        [
            .. DerivedSetup(true),
            new PublishGenerationStep(12, "A", "n1", "r1", "g1", 1, 1, "k1", ["chunk one"]),
            new PublishEmbeddingsStep(13, "A", "r1", "g1", "n1", "s1", false, 0),
            new PublishGenerationStep(14, "A", "n2", "r1", "g1", 2, 1, "k1", ["chunk two"]),
            new PublishEmbeddingsStep(15, "A", "r1", "g1", "n2", "s1", false, 1),
            new PullStep(16, "B", "A", "Everything", [], 0, 0, null, false, null),
            new ForgeStep(17, "B", "c13.0", "Reused"),
            new StopInstanceStep(18, "B"),
            new CreateLabelStep(19, "B", "l19", "stopped 19"),
            new CreateLabelStep(20, "B", "l20", "stopped 20"),
            new CreateLabelStep(21, "B", "l21", "stopped 21"),
        ])),

        // Round eighteen, decision 74 (X-7): an expunge that names no entity is refused as invalid and keeps nothing.
        ("n1-empty", new History(7UL, false,
        [
            new SettleStep(1, 20),
            new CreateProjectStep(2, "A", "p1", "ops"),
            new SettleStep(3, 20),
            new ExpungeStep(4, "A", []),
            new SettleStep(5, 20),
        ])),

        // Decision 74 (D-9): a message waits at A for its conversation's creation; A's build is lowered to one that cannot
        // read messages; the message's source is expunged there. The waiting change is neither redacted nor blanked.
        ("n2-oracle", new History(7UL, false,
        [
            new SettleStep(1, 20),
            new CreateProjectStep(2, "A", "p1", "ops"),
            new CreatePageStep(3, "A", "g1", "r1", "p1", null, "page text"),
            new SettleStep(4, 20),
            new CreateConversationStep(5, "B", "c1", ConversationKind.Documents, null),
            new TakeBackupStep(6, "B", "b6"),
            new RestoreBackupStep(7, "b6", true, false, true, false, null),
            new AddMessageStep(8, "B", "x1", "c1", MessageRole.Assistant, "waits-for-c", ["r1|g1"], [], null, null),
            new PullStep(9, "A", "B", "InOrder", ["c8.0"], 0, 0, null, false, null),
            new SetBuildStep(10, "A", "Unknown:Message.Create"),
            new ExpungeStep(11, "A", ["g1"]),
        ])),

        // The same with the build raised again before the expunge (the lead's history): redacted at once.
        ("n2-raised-then-expunge", new History(7UL, false,
        [
            new SettleStep(1, 20),
            new CreateProjectStep(2, "A", "p1", "ops"),
            new CreatePageStep(3, "A", "g1", "r1", "p1", null, "page text"),
            new SettleStep(4, 20),
            new CreateConversationStep(5, "B", "c1", ConversationKind.Documents, null),
            new TakeBackupStep(6, "B", "b6"),
            new RestoreBackupStep(7, "b6", true, false, true, false, null),
            new AddMessageStep(8, "B", "x1", "c1", MessageRole.Assistant, "waits-for-c", ["r1|g1"], [], null, null),
            new PullStep(9, "A", "B", "InOrder", ["c8.0"], 0, 0, null, false, null),
            new SetBuildStep(10, "A", "Unknown:Message.Create"),
            new SetBuildStep(12, "A", "Current"),
            new ExpungeStep(11, "A", ["g1"]),
        ])),

        // The same with the source expunged while the build is low, then the build raised and an unrelated page expunged (the
        // lead's history): a change of build judges nothing, and the unrelated purge leaves the waiting change whole.
        ("n2-unrelated-purge", new History(7UL, false,
        [
            new SettleStep(1, 20),
            new CreateProjectStep(2, "A", "p1", "ops"),
            new CreatePageStep(3, "A", "g1", "r1", "p1", null, "page text"),
            new CreatePageStep(20, "A", "g2", "r2", "p1", null, "second page"),
            new SettleStep(4, 20),
            new CreateConversationStep(5, "B", "c1", ConversationKind.Documents, null),
            new TakeBackupStep(6, "B", "b6"),
            new RestoreBackupStep(7, "b6", true, false, true, false, null),
            new AddMessageStep(8, "B", "x1", "c1", MessageRole.Assistant, "waits-for-c", ["r1|g1"], [], null, null),
            new PullStep(9, "A", "B", "InOrder", ["c8.0"], 0, 0, null, false, null),
            new SetBuildStep(10, "A", "Unknown:Message.Create"),
            new ExpungeStep(11, "A", ["g1"]),
            new SetBuildStep(21, "A", "Current"),
            new ExpungeStep(22, "A", ["g2"]),
        ])),

        // Decision 75 (M57; long-run seed 1049 reduced): a copy of a policy entry's write, forged to B at other coordinates
        // with the HLC the row holds, is replayed (D-7, R-1), as for every kind of row.
        ("m57", new History(1049UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateEmbeddingSpaceStep(13, "A", "s13", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(14, "A", "f14", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s13"),
            new SetMemberStep(15, "A", "m15", "ProjectModelPolicyEntry", "p2", "f14", null, true, null),
            new SettleStep(17, 20),
            new ForgeStep(22, "B", "c15.0", "Other"),
        ])),

        // Decision 75 (M58; the lead's local-write shape): B#2's change of a membership waits at A for the row, which A
        // then creates itself; a write of the site's own judges nothing in the buffer (D-5), so the change waits on until
        // the next exchange judges it superseded.
        ("m58", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreatePrincipalStep(3, "A", "u3", "LocalUser", "Sam", null),
            new SettleStep(4, 20),
            new SetMemberStep(5, "B", "m5", "ProjectMembership", "p2", "u3", ProjectRole.Viewer, false, null),
            new TakeBackupStep(6, "B", "b6"),
            new RestoreBackupStep(7, "b6", true, false, true, false, null),
            new SetMemberStep(8, "B", "m8", "ProjectMembership", "p2", "u3", ProjectRole.Editor, false, null),
            new PullStep(9, "A", "B", "InOrder", ["c8.0"], 0, 0, null, false, null),
            new SetMemberStep(11, "A", "m11", "ProjectMembership", "p2", "u3", ProjectRole.Viewer, false, null),
            new CreateLabelStep(12, "A", "l12", "local 12"),
            new PullStep(13, "A", "B", "Everything", [], 0, 0, null, false, null),
        ])),

        // Decision 75 (M59; long-run seed 1052 reduced): B restored beside, B#1 holds B#2's later changes for skew; a copy
        // of an earlier purge forged to B#1 at a later sequence, missing a dependency, is judged on its own time (T-4):
        // it passes the skew check, moves the clock and waits for the dependency.
        ("m59", new History(1052UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new TakeBackupStep(4, "B", "b4"),
            new RestoreBackupStep(6, "b4", true, false, false, true, null),
            new CreatePageStep(28, "B", "g28", "r28", "p2", null, "shape 28"),
            new AddRevisionStep(34, "B", "r34", "g28", "r28", [], true, "at the origin 34"),
            new ExpungeStep(40, "B", ["r34"]),
            new ClockChangeStep(71, null, "Elapse", 7862400, false, 0),
            new ClockChangeStep(87, "A", "Jump", -3600, false, 0),
            new WriteAuditEventStep(102, "B", "a102", AuditClass.Administrative, "Viewed", null),
            new ConvergeStep(103),
            new ForgeStep(105, "B#1", "c40.0", "Extra"),
        ])),

        // Decision 75 (M60; the policy shape, B the lower site): B#2's update of a project's model policy waits at A for the row,
        // which A then creates itself at a later HLC; released, the update loses every register to the creation and is superseded
        // (D-7, N-3): it holds no place of the row's.
        ("m60", new History(1UL, false,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new SetProjectPolicyStep(4, "B", "p2", true, null),
            new TakeBackupStep(5, "B", "b5"),
            new RestoreBackupStep(6, "b5", true, false, true, false, null),
            new SetProjectPolicyStep(7, "B", "p2", false, null),
            new PullStep(8, "A", "B", "InOrder", ["c7.0"], 0, 0, null, false, null),
            new SetProjectPolicyStep(9, "A", "p2", false, null),
            new CreateLabelStep(10, "A", "l10", "local 10"),
            new PullStep(11, "A", "B", "Everything", [], 0, 0, null, false, null),
        ])),

        // Decision 75 (M61; the lead's variant of the 1031 shape): B#2's purge of its own revision is applied at B#1 before B#1's
        // clock steps back, so only A's purge of the page waits for skew; the stub of the revision, accounted for by the purge set,
        // joins no report (D-10).
        ("m61", new History(1031UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "shape 2"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "B", "b4"),
            new RestoreBackupStep(5, "b4", true, false, false, true, null),
            new AddRevisionStep(6, "B", "r6", "g2", "r2", [], true, "rev 6"),
            new ExpungeStep(7, "B", ["r6"]),
            new SettleStep(8, 20),
            new ClockChangeStep(9, "B#1", "Jump", -3600, false, 0),
            new ClockChangeStep(10, null, "Elapse", 120, false, 0),
            new ExpungeStep(11, "A", ["g2"]),
            new SettleStep(12, 20),
            new ClockChangeStep(13, null, "Elapse", 90000, false, 0),
        ])),

        // Decision 75 (M62; seed 1031's shape): a stub beside two purges deferred for skew, of different origins, each naming an
        // entity of its scope: reported once, with the first of them in D-5's order (D-10).
        ("m62-stub", new History(1031UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "shape 2"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "B", "b4"),
            new RestoreBackupStep(5, "b4", true, false, false, true, null),
            new AddRevisionStep(6, "B", "r6", "g2", "r2", [], true, "rev 6"),
            new ClockChangeStep(7, "B#1", "Jump", -3600, false, 0),
            new ClockChangeStep(8, null, "Elapse", 120, false, 0),
            new ExpungeStep(9, "B", ["r6"]),
            new ExpungeStep(10, "A", ["g2"]),
            new SettleStep(11, 20),
            new ClockChangeStep(13, null, "Elapse", 90000, false, 0),
        ])),

        // Decision 75 (M62): a stub beside a purge buffered as unknown (A's, under a removal version B#1 does not read) and one
        // deferred for skew (B#2's), A the lower site: reported once, with the first, the unknown one (D-10).
        ("m62-kinds", new History(1031UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "shape 2"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "B", "b4"),
            new RestoreBackupStep(5, "b4", true, false, false, true, null),
            new AddRevisionStep(6, "B", "r6", "g2", "r2", [], true, "rev 6"),
            new SetBuildStep(7, "A", "Removal:Page:2"),
            new ExpungeStep(8, "A", ["g2"]),
            new ClockChangeStep(9, "B#1", "Jump", -3600, false, 0),
            new ClockChangeStep(10, null, "Elapse", 120, false, 0),
            new ExpungeStep(11, "B", ["r6"]),
            new SettleStep(12, 20),
            new ClockChangeStep(13, null, "Elapse", 90000, false, 0),
        ])),

        // Decision 75 (M62): a message held redacted (X-7) beside two purges deferred for skew, of different origins, each naming
        // the page its prompt source belongs to: reported once, with the first (D-10).
        ("m62-message", new History(1031UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "shape 2"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "B", "b4"),
            new RestoreBackupStep(5, "b4", true, false, false, true, null),
            new CreateConversationStep(6, "B", "c6", ConversationKind.Documents, null),
            new AddMessageStep(7, "B", "x7", "c6", MessageRole.Assistant, "cites 7", ["r2|g2"], [], null, null),
            new ClockChangeStep(8, "B#1", "Jump", -3600, false, 0),
            new ClockChangeStep(9, null, "Elapse", 120, false, 0),
            new ExpungeStep(10, "B", ["g2"]),
            new ExpungeStep(11, "A", ["g2"]),
            new SettleStep(12, 20),
            new ClockChangeStep(13, null, "Elapse", 90000, false, 0),
        ])),

        // Decision 75 (M62): a change waiting for a dependency beside a purge buffered as unknown and one deferred for skew, both
        // naming what it waits for: reported only beside the unknown purge, in the alert of its own (D-10).
        ("m62-waiting", new History(1031UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, true, null),
            new CreatePageStep(5, "A", "g5", "r5", "p1", null, "shape 5"),
            new PullStep(6, "B", "A", "Everything", [], 0, 0, null, false, null),
            new AddRevisionStep(7, "B", "r7", "g5", "r5", [], true, "rev 7"),
            new PullStep(8, "A", "B", "Everything", [], 0, 0, null, false, null),
            new PullStep(9, "B#1", "A", "InOrder", ["c7.0"], 0, 0, null, false, null),
            new SetBuildStep(10, "A", "Removal:Page:2"),
            new ExpungeStep(11, "A", ["g5"]),
            new ClockChangeStep(12, "B#1", "Jump", -3600, false, 0),
            new ClockChangeStep(13, null, "Elapse", 120, false, 0),
            new ExpungeStep(14, "B", ["g5"]),
            new SettleStep(15, 20),
            new ClockChangeStep(16, null, "Elapse", 90000, false, 0),
        ])),

        // Decision 75 (M63; the lead's principal shape, A the lower site): B#2's renaming of a directory principal waits at A
        // for the row, which A then creates itself (the same directory key) at a later HLC; released, the update loses both
        // registers to the creation and is superseded (D-7, N-3).
        ("m63", new History(1UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreatePrincipalStep(2, "B", "u2", "DirectoryUser", "Pat", "ext0"),
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", true, false, true, false, null),
            new UpdatePrincipalStep(5, "B", "u2", "Renamed", null),
            new PullStep(6, "A", "B", "InOrder", ["c5.0"], 0, 0, null, false, null),
            new CreatePrincipalStep(7, "A", "u7", "DirectoryUser", "Sam", "ext0"),
            new CreateLabelStep(8, "A", "l8", "local 8"),
            new PullStep(9, "A", "B", "Everything", [], 0, 0, null, false, null),
        ])),

        // Decision 76 (M64; seed 1097 reduced): a build of another rule version carries the re-projection step (P-9), a
        // transaction the site commits, which stores the running-time counter (K-2); the backup taken after the build is set
        // back holds the ten seconds that passed between the two re-projections.
        ("m64", new History(1097UL, true,
        [
            new ClockChangeStep(4, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(5, 20),
            new SetBuildStep(11, "A", "Rules:2:1"),
            new ClockChangeStep(49, null, "Elapse", 10L, false, 0L),
            new SetBuildStep(50, "A", "Current"),
            new TakeBackupStep(54, "A", "b54"),
            new RestoreBackupStep(59, "b54", true, true, true, false, null),
        ])),

        // Decision 76 (M65; seed 1091 reduced): B#2 writes a message in one conversation as the answer to a message the site
        // holds in another; the write is refused as invalid and logs nothing (D-1).
        ("m65", new History(1091UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(4, "A", "k4", 0),
            new CreateConversationStep(15, "B", "c15", ConversationKind.General, null),
            new CreatePageStep(37, "A", "g37", "r37", "p2", null, "derived 37"),
            new PublishGenerationStep(41, "A", "n41", "r37", "g37", 2, 1, "k4", ["chunk one", "chunk three"]),
            new SettleStep(42, 20),
            new TakeBackupStep(45, "B", "b45"),
            new CreatePageStep(46, "B", "g46", "r46", "p2", null, "before 46"),
            new RestoreBackupStep(47, "b45", false, true, false, true, null),
            new AddRevisionStep(48, "B#2", "r48", "g46", "r46", [], true, "stale 48"),
            new SettleStep(51, 20),
            new AddMessageStep(52, "A", "x52", "c15", MessageRole.User, "message 52", ["r46|g46"], ["r37|g37|n41|0"], null, null),
            new CreateConversationStep(54, "A", "c54", ConversationKind.General, null),
            new ConvergeStep(72),
            new AddMessageStep(113, "B", "x113", "c54", MessageRole.User, "message 113", [], [], "x52", null),
        ])),

        // Round eighteen, part seven (seed 1089 reduced): a race of A#2's pull of B#2, in batches of 3, delivered twice and
        // stopped after one batch, against B#2's expunge of the project, run twice. The outcomes agree at the race's seed and
        // the head A#2 records for B#2's stream does not (5 in the product, 6 in the model): the two worlds yield at their own
        // transactions. The comparison of a race's state settles it with another schedule of the model.
        ("race-1089", new History(1089UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new CreatePageStep(4, "A", "g4", "r4", "p2", null, "purged 4"),
            new CreatePageStep(22, "B", "g22", "r22", "p2", null, "shape 22"),
            new SettleStep(23, 20),
            new TakeBackupStep(24, "B", "b24"),
            new RestoreBackupStep(33, "b24", true, true, true, false, null),
            new CompleteRestoreStep(35, "B"),
            new TakeBackupStep(40, "A", "b40"),
            new RestoreBackupStep(41, "b40", true, false, true, false, null),
            new SettleStep(53, 20),
            new RaceStep(56, new PullStep(54, "A", "B", "Everything", [], 0, 0L, 3, true, 1), new ExpungeStep(55, "B", ["p2"]), 2, 146L),
        ])),

        // Decision 77 (M67; seed 1216 reduced): A serves space s6 with profile f7, which it retires; B adds another embedding
        // profile, f40, for s6, and publishes a generation of a page. A then publishes the generation's embeddings in s6: the
        // source is embeddable there through f40, but A may not compute them, since the profile it runs for s6 is retired
        // (G-5). The publication is refused as invalid and logs nothing.
        ("m67", new History(1216UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(4, "A", "k4", 0),
            new CreateEmbeddingSpaceStep(6, "A", "s6", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(7, "A", "f7", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s6"),
            new SetEmbeddingRoleStep(9, "A", "s6", "f7", EmbeddingSpaceRole.Active),
            new UpdateModelProfileStep(30, "A", "f7", true, null),
            new SettleStep(39, 20),
            new CreateModelProfileStep(40, "B", "f40", "profile 40", ModelRole.Embedding, ModelBackend.External, "https://endpoint", "s6"),
            new CreatePageStep(112, "B", "g112", "r112", "p2", null, "shape 112"),
            new PublishGenerationStep(114, "B", "n114", "r112", "g112", 1, 1, "k4", ["chunk ex"]),
            new SettleStep(115, 20),
            new PublishEmbeddingsStep(116, "A", "r112", "g112", "n114", "s6", false, 2),
        ])),

        // Decision 77 (finding 147; seed 1198 reduced): A is backed up; 91 days pass and B prunes its log; A is restored
        // rejoining from the old backup, and the pruned-history check stops A#2 (I-7). Replication is then enabled at A#2,
        // which is not opened isolated: the enable changes nothing, and its report says where the restore stands, at pruned
        // history, as the instance shows afterwards, and gives no refusal (K-2, decision 165 (1)).
        ("f147", new History(1198UL, false,
        [
            new TakeBackupStep(28, "A", "b28"),
            new ClockChangeStep(52, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(53, 20),
            new RunJobStep(57, "B", SiteJob.ChangeLogPruning),
            new RestoreBackupStep(82, "b28", true, false, true, true, null),
            new EnableReplicationStep(94, "A", true),
        ])),

        // Decision 77 (M66; seed 1148 reduced): B#1, a retired instance beside B's restore, holds A#2's creation of page g78
        // and its revision buffered for the project; A expunges g78, and at a settle the purge applies at B#1 and releases
        // both as no-ops for a purged entity. B#1 never held a row of the revision, so the purge removes none (X-5, K-3).
        ("m66", new History(1148UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateLabelStep(5, "A", "l5", "Urgent "),
            new TakeBackupStep(6, "B", "b6"),
            new CreatePageStep(7, "B", "g7", "r7", "p2", null, "before 7"),
            new RestoreBackupStep(8, "b6", true, false, false, true, null),
            new ClockChangeStep(13, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(14, 20),
            new RunJobStep(17, "B", SiteJob.ChangeLogPruning),
            new RunJobStep(18, "A", SiteJob.ChangeLogPruning),
            new TakeBackupStep(57, "A", "b57"),
            new CreateProjectStep(58, "A", "p58", "ops"),
            new SettleStep(59, 20),
            new CreatePageStep(60, "B", "g60", "r60", "p58", null, "late 60"),
            new SettleStep(61, 20),
            new RestoreBackupStep(62, "b57", true, true, true, false, null),
            new SettleStep(73, 20),
            new ConvergeStep(74),
            new DeleteStep(75, "A#2", "g4"),
            new ClockChangeStep(76, "A", "Elapse", 30L, false, 0L),
            new AddRevisionStep(77, "B", "r77", "g60", "r60", [], false, "edit 77"),
            new CreatePageStep(78, "A", "g78", "r78", "p2", null, "shape 78"),
            new CreateConversationStep(79, "A", "c79", ConversationKind.General, null),
            new SettleStep(80, 20),
            new AddMessageStep(81, "A", "x81", "c79", MessageRole.User, "draws 81", ["r78|g78"], [], null, null),
            new ExpungeStep(82, "A", ["g78"]),
            new PullStep(83, "B", "A", "InOrder", ["c81.0"], 0, 0L, null, false, null),
            new ClockChangeStep(84, null, "Elapse", 2678400L, false, 0L),
            new SettleStep(85, 20),
            new AddRevisionStep(86, "B", "r86", "g4", "r4", [], false, "edit 86"),
            new PullStep(87, "B#2", "A", "Batch", ["c56.1"], 2, 0L, null, false, null),
        ]) { Unregistered = true }),

        // Round eighteen, part fifteen: one history for each correction of decisions 78 to 81, each a drawn seed's reduction.
        // Finding 148 (seed 1637 reduced): B publishes two generations of a page and embeds the older; the page's project is
        // deleted, which ends the source's embeddability and so the older generation's semantic activity (G-5, G-6); 91 days
        // later chunk collection at B collects it, its minimum age counted from the delete.
        ("f148", new History(1637UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(7, "A", "k7", 0),
            new CreateEmbeddingSpaceStep(9, "A", "s9", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(10, "A", "f10", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s9"),
            new SettleStep(13, 20),
            new SetEmbeddingRoleStep(14, "B", "s9", "f10", EmbeddingSpaceRole.Active),
            new CreatePageStep(20, "B", "g20", "r20", "p2", null, "derived 20"),
            new PublishGenerationStep(22, "B", "n22", "r20", "g20", 1, 1, "k7", ["chunk one", "chunk two"]),
            new PublishGenerationStep(24, "B", "n24", "r20", "g20", 2, 1, "k7", ["chunk one", "chunk three"]),
            new PublishEmbeddingsStep(26, "B", "r20", "g20", "n22", "s9", false, 1),
            new DeleteStep(43, "B", "p2"),
            new ClockChangeStep(84, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(85, "B", SiteJob.ChunkCollection),
        ])),

        // Finding 149 (seed 1686 reduced): A is restored from an old backup, rejoining, with its mark pending, while B, which
        // has pruned its log, is stopped; B is then restored and A#2 pulls it. A stream B can serve only from above what A#2
        // holds stops the restore at pruned history, since a pending mark will ask for every stream (I-7).
        ("f149", new History(1686UL, false,
        [
            new CreateEmbeddingSpaceStep(7, "A", "s7", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(8, "A", "f8", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s7"),
            new SettleStep(11, 20),
            new SetEmbeddingRoleStep(12, "B", "s7", "f8", EmbeddingSpaceRole.Active),
            new TakeBackupStep(13, "A", "b13"),
            new ClockChangeStep(36, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(37, 20),
            new RunJobStep(40, "B", SiteJob.ChangeLogPruning),
            new StopInstanceStep(43, "B"),
            new RestoreBackupStep(45, "b13", true, false, true, false, 120L),
            new TakeBackupStep(78, "B", "b78"),
            new RestoreBackupStep(82, "b78", true, false, false, true, null),
            new PullStep(99, "A", "B", "InOrder", ["c12.1", "c70.1", "c22.0"], 0, 0L, null, false, null),
        ])),

        // Finding 150 (seed 1890 reduced): B deregisters A; A, open and not isolated, enables replication: the enable is
        // refused as invalid and asks B nothing, so A records no deregistration and raises no alert (the contract).
        ("f150", new History(1890UL, true,
        [
            new ConfigurePeerStep(100, "B", "A", PeerAction.Deregister),
            new EnableReplicationStep(168, "A", false),
        ])),

        // Finding 151 (seed 1890 reduced again): B is restored isolated beside its old instance and deregisters A; A meets
        // the refusal; B is restored again from a later backup. At the settle A's pulls are answered by an instance of B other
        // than its current incarnation: an answer of another kind than the refusal ends the deregistered alert and lifts no
        // fence (K-4, decision 58).
        ("f151", new History(1890UL, true,
        [
            new TakeBackupStep(74, "B", "b74"),
            new RestoreBackupStep(78, "b74", false, true, false, true, null),
            new ConvergeStep(92),
            new ConfigurePeerStep(100, "B", "A", PeerAction.Deregister),
            new SettleStep(102, 20),
            new TakeBackupStep(111, "B", "b111"),
            new RestoreBackupStep(169, "b111", false, false, true, false, null),
            new SettleStep(172, 20),
        ])),

        // Finding 152 (seed 1530 reduced): A's page and its generation reach B; B adds a revision; 91 days later B's chunk
        // collection collects the older revision's generation; B expunges its revision, so the older is current again. B's
        // reconciler does not queue it: B holds none of its chunks (G-7, decision 79).
        ("f152", new History(1530UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(4, "A", "k4", 0),
            new CreateEmbeddingSpaceStep(6, "A", "s6", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(7, "A", "f7", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s6"),
            new SettleStep(10, 20),
            new SetEmbeddingRoleStep(11, "B", "s6", "f7", EmbeddingSpaceRole.Active),
            new CreatePageStep(111, "A", "g111", "r111", "p2", null, "shape 111"),
            new PublishGenerationStep(113, "A", "n113", "r111", "g111", 1, 1, "k4", ["chunk ex"]),
            new SettleStep(114, 20),
            new AddRevisionStep(118, "B", "r118", "g111", "r111", [], true, "at the other 118"),
            new ClockChangeStep(120, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(122, "B", SiteJob.ChunkCollection),
            new ExpungeStep(124, "B", ["r118"]),
            new RunJobStep(144, "B", SiteJob.EmbeddingReconciler),
        ])),

        // Finding 153 (seed 2896 reduced): A publishes a generation with chunks; B publishes a higher-ranked generation of
        // the same source with none. A's publication of vectors of its own generation is refused as invalid: the source's
        // lexically active generation is empty, so it is not embeddable (G-5, decision 80).
        ("f153", new History(2896UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(16, "A", "k16", 0),
            new CreateEmbeddingSpaceStep(18, "A", "s18", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(19, "A", "f19", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s18"),
            new SetEmbeddingRoleStep(21, "A", "s18", "f19", EmbeddingSpaceRole.Active),
            new CreatePageStep(53, "A", "g53", "r53", "p2", null, "derived 53"),
            new SettleStep(54, 20),
            new PublishGenerationStep(55, "A", "n55", "r53", "g53", 1, 1, "k16", ["chunk one", "chunk two"]),
            new PublishGenerationStep(118, "B", "n118", "r53", "g53", 2, 2, "k16", []),
            new SettleStep(119, 20),
            new PublishEmbeddingsStep(123, "A", "r53", "g53", "n55", "s18", false, 3),
        ])),

        // M68 (seed 1248 reduced): B's reconciler queues A's source for local embedding; B then publishes the vectors itself,
        // which takes the entry off the queue at once (G-7, decision 78).
        ("m68", new History(1248UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(5, "A", "k5", 0),
            new CreateEmbeddingSpaceStep(7, "A", "s7", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(8, "A", "f8", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s7"),
            new SettleStep(11, 20),
            new SetEmbeddingRoleStep(12, "B", "s7", "f8", EmbeddingSpaceRole.Active),
            new CreatePageStep(38, "A", "g38", "r38", "p2", null, "shape 38"),
            new PublishGenerationStep(41, "A", "n41", "r38", "g38", 2, 1, "k5", ["chunk one", "chunk three"]),
            new SettleStep(42, 20),
            new RunJobStep(103, "B", SiteJob.EmbeddingReconciler),
            new PublishEmbeddingsStep(114, "B#1", "r38", "g38", "n41", "s7", false, 0),
        ])),

        // M69 (seed 1530 reduced): B first holds A's generation; B's own revision supersedes it for 91 days and is expunged, so
        // the source is current again and lacks vectors at B. B's reconciler queues it at once: the grace period runs from
        // when B first held the generation, not from when the source last began lacking (G-7, decision 78).
        ("m69", new History(1530UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(4, "A", "k4", 0),
            new CreateEmbeddingSpaceStep(6, "A", "s6", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(7, "A", "f7", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s6"),
            new SetEmbeddingRoleStep(9, "A", "s6", "f7", EmbeddingSpaceRole.Active),
            new SettleStep(10, 20),
            new SetEmbeddingRoleStep(11, "B", "s6", "f7", EmbeddingSpaceRole.Active),
            new CreatePageStep(111, "A", "g111", "r111", "p2", null, "shape 111"),
            new PublishGenerationStep(113, "A", "n113", "r111", "g111", 1, 1, "k4", ["chunk ex"]),
            new SettleStep(114, 20),
            new AddRevisionStep(118, "B", "r118", "g111", "r111", [], true, "at the other 118"),
            new ClockChangeStep(120, null, "Elapse", 7862400L, false, 0L),
            new ExpungeStep(124, "B", ["r118"]),
            new SettleStep(127, 20),
            new RunJobStep(144, "B", SiteJob.EmbeddingReconciler),
        ])),

        // M70 (seed 1801 reduced): A expunges B's attachment; A is seeded from B, so it holds of the attachment only its purge
        // row, which does not name its page. A second expunge of the attachment at A is refused as invalid (X-6, X-7,
        // decision 78).
        ("m70", new History(1801UL, true,
        [
            new CreateProjectStep(13, "A", "p13", "ops"),
            new SettleStep(118, 20),
            new CreatePageStep(119, "B", "g119", "r119", "p13", null, "purged 119"),
            new AddAttachmentStep(120, "B", "t120", "g119", "file"),
            new SettleStep(122, 20),
            new ExpungeStep(123, "A", ["t120"]),
            new SettleStep(144, 20),
            new ExportSeedStep(145, "B", "e145"),
            new SeedSiteStep(146, "e145", "A", true, null),
            new CompleteRestoreStep(148, "A"),
            new ExpungeStep(157, "A", ["t120"]),
        ])),

        // M71 (seed 1519 reduced): a page of A's project p2 and A's second project reach B; B creates a page in the second
        // project under the page of p2. The creation is refused as invalid: the requested parent is held in another project
        // (D-1, decision 78).
        ("m71", new History(1519UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreatePageStep(24, "A", "g24", "r24", "p2", null, "shape 24"),
            new CreateProjectStep(44, "A", "p44", "OPS"),
            new SettleStep(56, 20),
            new CreatePageStep(67, "B", "g67", "r67", "p44", "g24", "text 67"),
        ])),

        // M72 (seed 1543's cause, built by hand): two pages of one project created at A in one millisecond, identifiers
        // falling as minted, so that their order by identifier is the reverse of their creation; both deleted, settled, and
        // 91 days later retention at A purges them in order of identifier (X-3, decision 78); B then pulls one batch of
        // two changes of A's stream, the first purge's transaction, so that the order shows in what B holds.
        ("m72", new History(1543UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreatePageStep(3, "A", "g3", "r3", "p2", null, "text 3"),
            new CreatePageStep(4, "A", "g4", "r4", "p2", null, "text 4"),
            new DeleteStep(5, "A", "g3"),
            new DeleteStep(6, "A", "g4"),
            new SettleStep(7, 20),
            new ClockChangeStep(8, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(9, 20),
            new RunJobStep(10, "A", SiteJob.Retention),
            new PullStep(11, "B", "A", "Batch", ["c3.0"], 2, 0L, null, false, null),
        ]) { IdentifiersFall = true }),

        // M73 (seed 1900 reduced): A is restored twice, with logs pruned between; B learns that from A's newest, then pulls A's oldest
        // instance, whose incarnation B holds retired. That answer is not credited to A's current incarnation and leaves what
        // B noted of A's pruned history (X-3, K-1, I-7). The first restore is isolated since decision 91: one that rejoins
        // registers B and then prunes nothing that B has not received. The convergence point then no longer makes that pull of
        // itself, so the history makes it (step 45). Since decision 98 an isolated restore whose rows hold no row of its peer
        // waits for it and prunes nothing (K-4), so the rows hold B deregistered (4): the isolated restore waits for nobody, and
        // the second restore, rejoining, asks nothing of B, opens, and registers it again (43) before it pulls.
        ("m73", new History(1900UL, false,
        [
            new ConfigurePeerStep(4, "A", "B", PeerAction.Deregister),
            new TakeBackupStep(5, "A", "b5"),
            new RestoreBackupStep(9, "b5", false, false, false, false, null),
            new ClockChangeStep(25, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(29, "A", SiteJob.ChangeLogPruning),
            new RunJobStep(30, "B", SiteJob.ChangeLogPruning),
            new TakeBackupStep(37, "A", "b37"),
            new ConfigurePeerStep(38, "A#1", "B", PeerAction.Register),
            new RestoreBackupStep(42, "b37", true, false, true, false, null),
            // K-4: B never pulled, so it acknowledged nothing: the 7 changes of A's start with the deregistration (8), and the 2 the first restore wrote, all pruned at 29.
            new ConfigurePeerStep(43, "A", "B", PeerAction.Register) { PrunedChanges = 10 },
            new PullStep(44, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new PullStep(45, "B", "A#1", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(56),
        ])),

        // M74 (seed 2490 reduced): B creates and expunges a project; A expunges it again; B pulls A in batches of one, told to
        // stop after two changes, so the batch holding only A's purge stops before the purge's transaction commits (the
        // contract's Pull.StopAfterApplying, decision 79).
        ("m74", new History(2490UL, false,
        [
            new CreateProjectStep(14, "B", "p14", "OPS"),
            new ExpungeStep(21, "B", ["p14"]),
            new SettleStep(22, 20),
            new ExpungeStep(23, "A", ["p14"]),
            new PullStep(25, "B", "A", "Everything", [], 0, 0L, 1, false, 2),
        ])),

        // M75 (seed 2466 reduced): one directory principal created at A as a user and at B as a group; at the convergence
        // point both sites hold it with the kind of the creation from the lowest site id (N-2, decision 79).
        ("m75", new History(2466UL, false,
        [
            new CreatePrincipalStep(70, "A", "u70", "DirectoryUser", "Sam", "ext0"),
            new CreatePrincipalStep(74, "B", "u74", "DirectoryGroup", "Sam", "ext0"),
            new ConvergeStep(123),
        ])),

        // M76 (seed 2076 reduced): 91 days pass; a month later a restore is completed at B, which was never restored: the
        // completion stores nothing, the running-time counter included, so a backup taken then and restored holds the
        // running time B last stored (K-2, decision 79).
        ("m76", new History(2076UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new ClockChangeStep(19, null, "Elapse", 7862400L, false, 0L),
            new CreatePageStep(83, "B", "g83", "r83", "p2", null, "shape 83"),
            new ClockChangeStep(88, null, "Elapse", 2678400L, false, 0L),
            new CompleteRestoreStep(92, "B"),
            new TakeBackupStep(94, "B", "b94"),
            new RestoreBackupStep(98, "b94", true, false, true, true, null),
        ])),

        // M77 (seed 1385 reduced): at the convergence point a restore of A pulls the older B#1, which has pruned what A's
        // replay needs of A's old stream; since decision 100 that stops nothing, as B#1 is not asked for that stream (I-10).
        // The convergence point pulls B#2, B's current incarnation, first; it has pruned that stream too, so the restore
        // stops there (I-7) and A is seeded (A#3).
        ("m77", new History(1385UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new ExportSeedStep(12, "B", "e12"),
            new CreateChunkingConfigurationStep(13, "A", "k13", 0),
            new SetActiveConfigurationStep(14, "A", "k13"),
            new CreateEmbeddingSpaceStep(15, "A", "s15", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(16, "A", "f16", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s15"),
            new SetMemberStep(17, "A", "m17", "ProjectModelPolicyEntry", "p2", "f16", null, true, null),
            new SetEmbeddingRoleStep(18, "A", "s15", "f16", EmbeddingSpaceRole.Active),
            new SettleStep(19, 20),
            new SetEmbeddingRoleStep(20, "B", "s15", "f16", EmbeddingSpaceRole.Active),
            new SetEmbeddingRoleStep(21, "B", "s15", "f16", EmbeddingSpaceRole.Active),
            new CreateEmbeddingSpaceStep(22, "A", "s22", ModelBackend.Builtin, "model-0", 8),
            new ClockChangeStep(23, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(27, "A", SiteJob.ChangeLogPruning),
            new RunJobStep(28, "B", SiteJob.ChangeLogPruning),
            new SetProfileAccessStep(29, "A", "f16", false),
            new ClockChangeStep(72, "A", "Set", 86400L, false, 0L),
            new TakeBackupStep(73, "B", "b73"),
            new CreatePageStep(74, "B", "g74", "r74", "p52", null, "before 74"),
            new RestoreBackupStep(75, "b73", true, false, false, true, null),
            new AddRevisionStep(76, "B#2", "r76", "g74", "r74", [], true, "stale 76"),
            new PullStep(77, "A", "B#2", "Everything", [], 0, 0L, null, false, null),
            new RunJobStep(124, "B", SiteJob.ChangeLogPruning),
            new CreatePageStep(125, "B", "g125", "r125", "p2", null, "shape 125"),
            new SettleStep(126, 20),
            new LinkStep(127, "A", "B", false),
            new PublishGenerationStep(128, "B", "n128", "r125", "g125", 1, 1, "k13", ["chunk one", "chunk two"]),
            new PublishGenerationStep(129, "A", "n129", "r125", "g125", 1, 1, "k13", ["chunk one", "other two"]),
            new ClockChangeStep(153, "B", "Jump", -120L, false, 0L),
            new SettleStep(154, 20),
            new SeedSiteStep(155, "e12", "A", true, null),
            new SettleStep(159, 20),
            new SetBuildStep(171, "A", "Current"),
            new SettleStep(172, 20),
            new CreateLabelStep(173, "B#1", "l173", "urgent"),
            new RestoreBackupStep(174, "b63", false, true, false, false, null),
            new ConvergeStep(175),
        ])),

        // M78 (seed 2727 reduced): B holds A's page and its own generation of it; B deregisters A; B's reconciler queues the
        // source at once, waiting for no vectors from an origin it has deregistered (G-7, decision 80).
        ("m78", new History(2727UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(4, "A", "k4", 0),
            new CreateEmbeddingSpaceStep(6, "A", "s6", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(7, "A", "f7", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s6"),
            new SetEmbeddingRoleStep(9, "A", "s6", "f7", EmbeddingSpaceRole.Active),
            new SettleStep(10, 20),
            new SetEmbeddingRoleStep(11, "B", "s6", "f7", EmbeddingSpaceRole.Active),
            new CreatePageStep(26, "A", "g26", "r26", "p2", null, "derived 26"),
            new SettleStep(27, 20),
            new PublishGenerationStep(30, "B", "n30", "r26", "g26", 2, 1, "k4", ["chunk one", "chunk three"]),
            new ConfigurePeerStep(40, "B", "A", PeerAction.Deregister),
            new RunJobStep(49, "B", SiteJob.EmbeddingReconciler),
        ])),

        // M80 (seed 3148 reduced): B's page reaches A; B expunges its revision and the page; B's clock is set two days ahead,
        // so A defers both purges for skew. At the convergence point one acceptance of the skew releases both: each purge
        // records the stub rows it removes as it happens, the revision's stub row among them (the contract, decision 58).
        ("m80", new History(3148UL, true,
        [
            new CreateProjectStep(13, "A", "p13", "docs"),
            new SettleStep(14, 20),
            new CreatePageStep(15, "B", "g15", "r15", "p13", null, "late 15"),
            new PullStep(18, "A", "B", "InOrder", ["c15.0", "c13.0"], 0, 0L, 1, false, null),
            new ClockChangeStep(23, null, "Elapse", 2592000L, false, 0L),
            new ExpungeStep(35, "B", ["r15", "g15"]),
            new ClockChangeStep(40, "B", "Set", 172800L, false, 0L),
            new ConvergeStep(61),
        ])),

        // M81 (seed 2843 reduced): a restore of A whose peer registration was refused in maintenance pulls an instance of B
        // that serves none of a stream the restore's mark needs: the restore stops at pruned history with no peer row (I-7,
        // decision 80).
        ("m81", new History(2843UL, false,
        [
            new WriteAuditEventStep(5, "A", "a5", AuditClass.Administrative, "Viewed", null),
            new TakeBackupStep(6, "A", "b6"),
            new CreateProjectStep(7, "A", "p7", "ops"),
            new SettleStep(8, 20),
            new CreatePageStep(9, "B", "g9", "r9", "p7", null, "late 9"),
            new SettleStep(10, 20),
            new RestoreBackupStep(11, "b6", true, true, true, false, null),
            new PullStep(12, "A", "B", "InOrder", ["c9.0", "c7.0"], 0, 0L, 1, false, null),
            new SettleStep(17, 20),
            new ExpungeStep(18, "B", ["t15"]),
            new RunJobStep(46, "A", SiteJob.ChangeLogPruning),
            new TakeBackupStep(47, "A", "b47"),
            new RestoreBackupStep(52, "b47", true, true, true, false, null),
            new PullStep(53, "A", "B", "InOrder", ["c50.0", "c48.0"], 0, 0L, 1, false, null),
            new CompleteRestoreStep(54, "A"),
            new PullStep(55, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new PullStep(60, "B", "A", "InOrder", ["c56.0", "c33.0", "c35.1"], 0, 0L, null, false, null),
            new TakeBackupStep(61, "B", "b61"),
            new CreatePageStep(62, "B", "g62", "r62", "p2", null, "before 62"),
            new RestoreBackupStep(63, "b61", true, false, false, true, null),
            new ConvergeStep(68),
            new ClockChangeStep(69, null, "Elapse", 10L, false, 0L),
            new CreateDocumentStep(70, "A", "d70", "v70", "p2", "bytes 70"),
            new CreateLabelStep(71, "B", "l71", "Urgent "),
            new CreateChunkingConfigurationStep(72, "A#2", "k72", 1),
            new ClockChangeStep(73, "A#2", "Restart", 0L, false, 0L),
            new CreatePageStep(74, "A", "g74", "r74", "p2", null, "derived 74"),
            new SettleStep(75, 20),
            new PullStep(84, "A", "B", "Through", ["c28.1"], 0, 0L, null, false, null),
            new CreatePageStep(85, "A", "g85", "r85", "p48", "g50", "text 85"),
            new ClockChangeStep(86, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(87, 20),
            new RunJobStep(88, "B", SiteJob.Retention),
            new RunJobStep(89, "A", SiteJob.Retention),
            new RunJobStep(90, "B", SiteJob.ChangeLogPruning),
            new PublishGenerationStep(100, "A", "n100", "r96", "g96", 2, 1, "k21", ["chunk one", "chunk three"]),
            new CreateConversationStep(105, "B", "c105", ConversationKind.General, null),
            new TakeBackupStep(106, "A", "b106"),
            new CreateProjectStep(107, "A", "p107", "ops"),
            new SettleStep(108, 20),
            new CreatePageStep(109, "B", "g109", "r109", "p107", null, "late 109"),
            new SettleStep(110, 20),
            new RestoreBackupStep(111, "b106", true, true, true, false, null),
            new PullStep(112, "A", "B", "InOrder", ["c109.0", "c107.0"], 0, 0L, 1, false, null),
            new CompleteRestoreStep(113, "A"),
            new CreateDocumentStep(114, "A", "d114", "v114", "p48", "bytes 114"),
            new PullStep(115, "B", "A", "InOrder", ["c72.0", "c64.0", "c15.0"], 0, 0L, null, false, null),
            new ConvergeStep(116),
            new SetBuildStep(117, "A", "Rules:2:1"),
        ]) { Unregistered = true }),

        // M82 (seed 3439 reduced): B disables A; both sites publish one generation with different output while cut off; B
        // prunes its log, folding its own publication away; B then pulls A's publication explicitly, which loses to the
        // row B holds and differs from its hash: B alerts, read from what it holds and not from the log (G-3, decision 80).
        ("m82", new History(3439UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(5, "A", "k5", 0),
            new CreateEmbeddingSpaceStep(7, "A", "s7", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(8, "A", "f8", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s7"),
            new SetEmbeddingRoleStep(10, "A", "s7", "f8", EmbeddingSpaceRole.Active),
            new SettleStep(22, 20),
            new ConfigurePeerStep(33, "B", "A", PeerAction.Disable),
            new CreatePageStep(35, "B", "g35", "r35", "p2", null, "shape 35"),
            new SettleStep(36, 20),
            new LinkStep(37, "A", "B", false),
            new PublishGenerationStep(38, "B", "n38", "r35", "g35", 1, 1, "k5", ["chunk one", "chunk two"]),
            new PublishGenerationStep(39, "A", "n39", "r35", "g35", 1, 1, "k5", ["chunk one", "other two"]),
            new PublishEmbeddingsStep(40, "A", "r35", "g35", "n39", "s7", false, 0),
            new PublishEmbeddingsStep(41, "B", "r35", "g35", "n38", "s7", false, 0),
            new LinkStep(42, "A", "B", true),
            new ClockChangeStep(61, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(62, 20),
            new RunJobStep(63, "A", SiteJob.ChangeLogPruning),
            new RunJobStep(64, "B", SiteJob.ChangeLogPruning),
            new CreateConversationStep(71, "B", "c71", ConversationKind.Documents, null),
            new CreatePageStep(72, "B", "g72", "r72", "p2", null, "shape 72"),
            new SettleStep(73, 20),
            new PublishGenerationStep(74, "B", "n74", "r72", "g72", 1, 1, "k5", ["chunk ex"]),
            new SettleStep(75, 20),
            new PublishEmbeddingsStep(76, "A", "r72", "g72", "n74", "s7", false, 1),
            new PullStep(87, "B", "A", "Through", ["c76.0"], 0, 0L, null, false, null),
            new SettleStep(88, 20),
        ])),

        // M83 (seed 2556 reduced; decision 81): A's page and its generation reach B; the link is cut; B is restored from a
        // backup, rejoining, stopped before its replay, so that it adopts with no answer from A. B#2's reconciler waits for A:
        // the restore keeps what its backup holds of when B last reached A (G-7, decision 81).
        ("m83", new History(2556UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(7, "A", "k7", 0),
            new CreateEmbeddingSpaceStep(9, "A", "s9", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(10, "A", "f10", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s9"),
            new SetEmbeddingRoleStep(12, "A", "s9", "f10", EmbeddingSpaceRole.Active),
            new SettleStep(13, 20),
            new SetEmbeddingRoleStep(14, "B", "s9", "f10", EmbeddingSpaceRole.Active),
            new CreatePageStep(77, "A", "g77", "r77", "p2", null, "derived 77"),
            new PublishGenerationStep(81, "A", "n81", "r77", "g77", 2, 1, "k7", ["chunk one", "chunk three"]),
            new SettleStep(82, 20),
            new LinkStep(85, "B", "A", false),
            new TakeBackupStep(102, "B", "b102"),
            new RestoreBackupStep(107, "b102", true, true, true, false, null),
            new RunJobStep(122, "B", SiteJob.EmbeddingReconciler),
        ])),

        // M84 (seed 4296 reduced; decision 82): B is restored from a backup taken before the convergence, opened beside
        // its old instance, and A, which never registered B#2, deregisters B. B#2's pull is refused as deregistered: that
        // refusal ends the alert of a refusal as not registered, whichever instance of A answers it (K-4, decision 82).
        ("m84", new History(4296UL, true,
        [
            new SettleStep(69, 20),
            new TakeBackupStep(70, "B", "b70"),
            new ConvergeStep(91),
            new RestoreBackupStep(99, "b70", false, true, false, false, null),
            new ConfigurePeerStep(170, "A", "B", PeerAction.Deregister),
            new PullStep(171, "B", "A", "Everything", [], 0, 0L, null, false, null),
        ]) { Unregistered = true }),

        // F154 (seed 4861 reduced; decision 57, finding 154): B#2 runs a build of an older removal version for pages; its page
        // is cited by a message and expunged; A pulls the message alone, which waits for skew; 31 days later a settle releases
        // it, applied redacted, and brings the purge, which waits as unknown. The report of the purge names the message alone
        // with it where the bound has not passed since the message was applied (D-10: the bound runs from then).
        ("f154", new History(4861UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new TakeBackupStep(58, "B", "b58"),
            new RestoreBackupStep(60, "b58", true, false, false, true, null),
            new SetBuildStep(109, "B", "Removal:Page:2"),
            new ClockChangeStep(110, "B#2", "Elapse", 61L, false, 0L),
            new CreatePageStep(119, "B", "g119", "r119", "p2", null, "shape 119"),
            new CreateConversationStep(120, "B", "c120", ConversationKind.General, null),
            new SettleStep(121, 20),
            new AddMessageStep(122, "B", "x122", "c120", MessageRole.User, "draws 122", ["r119|g119"], [], null, null),
            new ExpungeStep(123, "B", ["g119"]),
            new PullStep(124, "A", "B", "InOrder", ["c122.0"], 0, 0L, null, false, null),
            new ClockChangeStep(125, null, "Elapse", 2678400L, false, 0L),
            new SettleStep(126, 20),
        ])),

        // M85 (seed 4546 reduced; decision 83): A's page reaches B and is forged there at the largest logical counter; B is
        // backed up and restored rejoining, beside, degraded, and B#2's adoption is refused for the exhausted counter. Two
        // hours later B's service restarts: the start attempts the adoption again and adopts (T-5, decision 83). "A start of the service attempts an adoption as a completion does", so its call
        // reaches A and B#2 takes its mark from the answer: A's stream and the one B#1 wrote, the two it keeps cursors for (I-6, I-7).
        ("m85", new History(4546UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new ClockChangeStep(17, "A", "Elapse", 61L, false, 0L),
            new CreatePageStep(66, "A", "g66", "r66", "p2", null, "shape 66"),
            new PullStep(67, "B", "A", "Through", ["c66.0"], 0, 0L, null, false, null),
            new ForgeStep(68, "B", "c66.0", "MaximalCounter"),
            new ClockChangeStep(70, null, "Elapse", 1L, false, 0L),
            new SettleStep(72, 20),
            new TakeBackupStep(89, "B", "b89"),
            new RestoreBackupStep(91, "b89", true, false, false, true, null),
            new ClockChangeStep(96, "B", "Restart", 7200L, false, 0L),
        ])),

        // M86 (seed 5419 reduced; decision 83): in a world with no peers, A is restored over itself, rejoining, stopped before
        // its replay; 91 days pass; A reboots with its clock 90 s behind, so its acceptance is owed (decision 69). The convergence
        // point opens it; its first write accepts the time within the skew bound with no event (T-5, decision 83). Since seed
        // 102,598 the convergence point puts a clock right only to the true time and only where it is ahead, so A's clock is
        // left 90 s behind (it was set to its last HLC's millisecond before), and the time accepted is 23:58:30.
        ("m86", new History(5419UL, true,
        [
            new TakeBackupStep(15, "A", "b15"),
            new RestoreBackupStep(20, "b15", true, true, true, false, null),
            new ClockChangeStep(49, null, "Elapse", 7862400L, false, 0L),
            new CreateConversationStep(59, "B", "c59", ConversationKind.General, null),
            new ClockChangeStep(62, "A", "Reboot", 0L, false, -90L),
            new ConvergeStep(167),
        ]) { Unregistered = true }),

        // M87 (seed 5520 reduced again, under the fault I13-I7; decision 83): B prunes after 91 days; A is restored rejoining,
        // beside; B's backup is restored rejoining, beside, degraded, as B#2; A is restored again, stopped before its replay, as
        // A#4, whose pull shows B#2 the streams of A it needs and A#4 has pruned, so B#2 raises the alert of pruned history. In
        // the settle B#2 receives those changes from A, open but fenced as retired, whose answer is not credited to A's current
        // incarnation: the alert ends, since need is judged against what the site holds when it is asked (I-7, decision 83).
        ("m87", new History(5520UL, true,
        [
            new TakeBackupStep(16, "A", "b16"),
            new ClockChangeStep(23, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(24, 20),
            new RunJobStep(27, "B", SiteJob.ChangeLogPruning),
            new StopInstanceStep(29, "B"),
            new RestoreBackupStep(38, "b16", true, false, false, true, null),
            new TakeBackupStep(47, "B", "b47"),
            new ConvergeStep(67),
            new TakeBackupStep(91, "A", "b91"),
            new RestoreBackupStep(96, "b91", true, true, true, false, null),
            new RestoreBackupStep(111, "b47", true, false, false, true, null),
            new PullStep(115, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new SettleStep(123, 20),
        ])),

        // Ruling F-15 (seed 5025 reduced): B holds A's purge as unknown under an older build; its backup restored isolated
        // beside it adopts nothing, refused for the logical counter a forgery exhausted, and still holds the purge at the
        // convergence point, where its completion is refused again for the counter. Left out at rest and counted.
        ("f15-unknown-held", new History(5025UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreatePageStep(67, "A", "g67", "r67", "p2", null, "shape 67"),
            new PullStep(68, "B", "A", "Through", ["c67.0"], 0, 0L, null, false, null),
            new ForgeStep(69, "B", "c67.0", "MaximalCounter"),
            new SetBuildStep(111, "B", "Unknown:Page.Purge"),
            new CreatePageStep(112, "A", "g112", "r112", "p2", null, "shape 112"),
            new ExpungeStep(115, "A", ["g112"]),
            new PullStep(116, "B", "A", "InOrder", ["c113.0", "c114.0", "c115.0"], 0, 0L, null, false, null),
            new TakeBackupStep(121, "B", "b121"),
            new RestoreBackupStep(123, "b121", false, false, false, true, null),
            new ConvergeStep(131),
        ])),

        // F155 (seed 6001 reduced, and shortened under the fault I14-I6; decision 84, finding 155): A's clock runs three hours
        // ahead; A is seeded twice from B, the second seed adopting an incarnation of A three hours ahead, which B learns by
        // report; B is restored, rejoining, stopped before its replay. The convergence point seeds A from B#2, still replaying,
        // which does not answer the incarnation call: A adopts above the adoption HLC its own rows give for its site all the
        // same (T-5, I-6, decision 84).
        ("f155", new History(6001UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new ForgeStep(5, "B", "c2.0", "Extra"),
            new CreateChunkingConfigurationStep(27, "A", "k27", 0),
            new PullStep(37, "B", "A", "RandomOrder", [], 0, 123L, 3, false, null),
            new ForgeStep(38, "B", "c31.1", "Extra"),
            new CreatePageStep(39, "A", "g39", "r39", "p2", null, "text 39"),
            new CreatePageStep(40, "B", "g40", "r40", "p2", null, "shape 40"),
            new SettleStep(41, 20),
            new DeleteStep(45, "A", "g40"),
            new PublishEmbeddingsStep(64, "A", "r60", "g60", "n63", "s29", false, 3),
            new AddRevisionStep(65, "B", "r65", "g60", "r60", [], true, "newer 65"),
            new LinkStep(66, "A", "B", true),
            new SettleStep(67, 20),
            new ClockChangeStep(68, "A", "Elapse", 10800L, false, 0L),
            new TakeBackupStep(82, "A", "b82"),
            new ClockChangeStep(83, null, "Elapse", 3600L, false, 0L),
            new CreatePageStep(84, "A", "g84", "r84", "p2", null, "after the backup 84"),
            new SettleStep(85, 20),
            new ExportSeedStep(86, "B", "e86"),
            new SeedSiteStep(87, "e86", "A", true, null),
            new PullStep(88, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(89, "A"),
            new ClockChangeStep(90, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(91, 20),
            new RunJobStep(92, "A", SiteJob.Retention),
            new RunJobStep(93, "B", SiteJob.Retention),
            new RunJobStep(94, "A", SiteJob.ChangeLogPruning),
            new RunJobStep(95, "B", SiteJob.ChangeLogPruning),
            new UpdateProjectStep(96, "B#2", "p2", "docs", null, null, true),
            new CreatePageStep(97, "B", "g97", "r97", "p2", null, "shape 97"),
            new SettleStep(98, 20),
            new LinkStep(99, "A", "B", false),
            new PublishGenerationStep(100, "B", "n100", "r97", "g97", 1, 1, "k27", ["chunk one", "chunk two"]),
            new PublishGenerationStep(101, "A", "n101", "r97", "g97", 1, 1, "k27", ["chunk one", "other two"]),
            new PublishEmbeddingsStep(102, "A", "r97", "g97", "n101", "s29", false, 0),
            new LinkStep(103, "A", "B", true),
            new SettleStep(104, 20),
            new DeleteStep(105, "B", "g97"),
            new CreateProjectStep(106, "A", "p106", "ops"),
            new DeleteStep(107, "A", "g70"),
            new LinkStep(108, "A", "B", false),
            new SeedSiteStep(112, "e86", "A", true, null),
            new SettleStep(129, 20),
            new TakeBackupStep(130, "B", "b130"),
            new PublishEmbeddingsStep(137, "A", "r128", "g128", "n134", "s29", false, 2),
            new SettleStep(138, 20),
            new RestoreBackupStep(139, "b130", true, true, true, false, null),
            new PublishEmbeddingsStep(149, "B", "r143", "g143", "n145", "s29", false, 1),
            new SettleStep(150, 20),
            new ConvergeStep(151),
        ])),

        // F156 (seed 6341 reduced, and shortened under the fault I15-I7; decision 84, finding 156): a backup of A holds A's
        // stream to a lower sequence than A goes on to write; B, after its pruning, is restored from a later backup, rejoining,
        // stopped before its replay; A is restored from its backup beside its old instance, opened degraded, and knows its old
        // incarnation as retired at the backup's fence. B's pull reports that stream further, served from above the fence: A
        // needs nothing above the fence it knows, so it raises no alert of pruned history (I-7, decision 84).
        ("f156", new History(6341UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new TakeBackupStep(36, "B", "b36"),
            new RestoreBackupStep(38, "b36", false, false, false, true, null),
            new ClockChangeStep(60, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(61, 20),
            new RunJobStep(65, "A", SiteJob.ChangeLogPruning),
            new TakeBackupStep(68, "A", "b68"),
            new CreateProjectStep(69, "A", "p69", "docs"),
            new ConvergeStep(77),
            new TakeBackupStep(114, "B", "b114"),
            new RestoreBackupStep(123, "b114", true, true, true, false, null),
            new RestoreBackupStep(147, "b68", true, false, false, true, null),
            new PullStep(148, "B", "A", "Everything", [], 0, 0L, 3, false, 2),
        ])),

        // M88 (seed 5722 reduced, and shortened under the fault T8-T3; decision 84): A is restored rejoining beside its old
        // instance, which goes on holding for skew B's generation and the new instance's set of embeddings for it. 31 days
        // later a settle judges the old instance's buffer again: the set passes the skew check, waits for its generation, which
        // passes after it in the same transaction, and is applied; its one entry says it moved the clock (the contract on
        // MovedClock, decision 84).
        ("m88", new History(5722UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new ClockChangeStep(5, "B", "Elapse", 3600L, false, 0L),
            new CreateChunkingConfigurationStep(20, "A", "k20", 0),
            new CreateEmbeddingSpaceStep(22, "A", "s22", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(23, "A", "f23", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s22"),
            new SetEmbeddingRoleStep(25, "A", "s22", "f23", EmbeddingSpaceRole.Active),
            new TakeBackupStep(28, "A", "b28"),
            new CreatePageStep(30, "A", "g30", "r30", "p2", null, "after the backup 30"),
            new SettleStep(31, 20),
            new RestoreBackupStep(32, "b28", true, false, false, true, null),
            new PublishGenerationStep(69, "B", "n69", "r30", "g30", 1, 2, "k20", ["chunk 69"]),
            new ConvergeStep(73),
            new PublishEmbeddingsStep(77, "A", "r30", "g30", "n69", "s22", false, 3),
            new SettleStep(116, 20),
            new ClockChangeStep(126, null, "Elapse", 2678400L, false, 0L),
            new SettleStep(128, 20),
        ])),

        // M89 (seed 5658 reduced, and shortened under the fault T6-T5; decision 84): A's clock is put 300 s ahead and A writes a
        // page; B defers its changes for skew and expunges the revision, which it holds only in its buffer, leaving a stub that
        // keeps the revision's HLC. A is restored and stopped at pruned history; the convergence point seeds it from B: A adopts
        // at the exporter's clock, not above the stub's HLC, and accepts its own old changes' skew (T-5, decision 84).
        ("m89", new History(5658UL, false,
        [
            new TakeBackupStep(14, "B", "b14"),
            new RestoreBackupStep(16, "b14", true, false, false, true, null),
            new CreateProjectStep(25, "A", "p25", "OPS"),
            new SettleStep(32, 20),
            new TakeBackupStep(33, "A", "b33"),
            new RestoreBackupStep(38, "b33", true, true, true, false, null),
            new CompleteRestoreStep(40, "A"),
            new SettleStep(65, 20),
            new ClockChangeStep(66, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(68, "B", SiteJob.ChangeLogPruning),
            new ClockChangeStep(79, "A", "Elapse", 300L, false, 0L),
            new CreatePageStep(93, "A", "g93", "r93", "p25", null, "purged 93"),
            new SettleStep(96, 20),
            new ExpungeStep(98, "B", ["r93"]),
            new RestoreBackupStep(100, "b33", true, false, true, true, null),
            new ConvergeStep(116),
        ])),

        // M90 (seed 6062 reduced; decision 84): B is restored isolated and opened; 91 days later a rejoining restore of the same
        // backup adopts as B#3. B#2 reboots with its clock 91 days past its last HLC and the flag off, so its time awaits
        // corroboration. The convergence point enables B#2, open isolated: the answer to the enable's call shows it A's clock,
        // its time is accepted on it, and its fresh adoption is judged as a write is and adopts, retiring B#3 (T-5, decision 84).
        ("m90", new History(6062UL, true,
        [
            new TakeBackupStep(48, "B", "b48"),
            new RestoreBackupStep(52, "b48", false, true, true, true, null),
            new CompleteRestoreStep(55, "B"),
            new ClockChangeStep(56, null, "Elapse", 7862400L, false, 0L),
            new RestoreBackupStep(62, "b48", true, true, true, false, null),
            new ConvergeStep(73),
            new ClockChangeStep(82, "B#2", "Reboot", 30L, false, 0L),
            new TakeBackupStep(89, "A", "b89"),
            new RestoreBackupStep(90, "b89", true, false, false, true, null),
            new ConvergeStep(123),
        ])),

        // M91 (seed 6527 reduced; decision 84): B's page g62 with its attachment t63; A creates another page under the same
        // symbol, which the generator gave twice, so g62 now names A's page; B publishes a generation of t63 naming g62 as its
        // root, not the page t63 belongs to: refused as invalid (the contract on PublishGeneration, decision 84).
        ("m91", new History(6527UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new CreateChunkingConfigurationStep(4, "A", "k4", 0),
            new CreateChunkingConfigurationStep(13, "B", "k13", 0),
            new CreatePageStep(62, "B", "g62", "r62", "p2", null, "purged 62"),
            new AddAttachmentStep(63, "B", "t63", "g62", "file"),
            new CreatePageStep(62, "A", "g62", "r62", "p2", null, "derived 62"),
            new PublishGenerationStep(121, "B", "n121", "t63", "g62", 1, 2, "k4", ["chunk 121"]),
        ])),

        // F157 (built by hand in round twenty-one, and shortened under the fault T9-T5; decision 85, finding 157): B is
        // restored isolated over itself and opened; 91 days pass; B reboots with the flag off, so its time awaits
        // corroboration. Its enable, stopped before the replay, adopts nothing afresh, since A holds no later incarnation of
        // B: the answer to the enable's call shows it A's clock, and its time is accepted on it (T-5, decision 85).
        ("f157", new History(1UL, true,
        [
            new TakeBackupStep(4, "B", "b4"),
            new RestoreBackupStep(5, "b4", false, false, true, false, null),
            new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
            new ClockChangeStep(8, "B", "Reboot", 0L, false, 0L),
            new EnableReplicationStep(9, "B", true),
        ])),

        // Built by hand in round twenty-one's second part, no fault (it holds agreement): B is restored isolated over itself and
        // opened; B reboots with its wall clock 91 days in error and the flag off, so its time awaits corroboration; B's wall
        // clock is then set back to 30 s past its last HLC, no write between, so the alert ends and nothing has accepted the time
        // (decision 83's "set back since"). Its enable, stopped before the replay, adopts nothing afresh and accepts that time on
        // its answer: the choice of finding 157 that a time within the bound, not yet accepted, is accepted at an enable that
        // adopts nothing afresh (decision 85). Both sides do it by different means: the product because its guard judges the time
        // within the bound, the model because its record that the time awaits stands until something accepts it.
        ("enable-set-back", new History(1UL, true,
        [
            new TakeBackupStep(4, "B", "b4"),
            new RestoreBackupStep(5, "b4", false, false, true, false, null),
            new ClockChangeStep(8, "B", "Reboot", 0L, false, 7862400L),
            new ClockChangeStep(9, "B", "Jump", -7862370L, false, 0L),
            new EnableReplicationStep(10, "B", true),
            new CompleteRestoreStep(11, "B"),
            new CreateLabelStep(12, "B", "l12", "after the enable"),
        ])),

        // Built by hand in round twenty-one's second part, no fault (it holds agreement). NOT RULED: T-5 names the answer to an
        // exchange and to an enable's call as showing a site its peer's clock, not the answer to a completion's call. A rejoining
        // restore of B with its peer out of reach, its mark pending; 91 days; B reboots with the flag off, so its time awaits
        // corroboration; the link is healed and the restore completed. Both sides now take the mark from the completion's answer
        // and open, and neither accepts the time on that answer: B#2 stays read-only as uncorroborated with its alert standing.
        // The history holds the two sides' present agreement so that a change on one side alone shows; a ruling may change the fact.
        ("completion-awaiting", new History(1UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "B", "b4"),
            new LinkStep(5, "A", "B", false),
            new RestoreBackupStep(6, "b4", true, false, true, false, null),
            new ClockChangeStep(7, null, "Elapse", 7862400L, false, 0L),
            new ClockChangeStep(8, "B", "Reboot", 0L, false, 0L),
            new LinkStep(9, "A", "B", true),
            new CompleteRestoreStep(10, "B"),
            new CreateLabelStep(11, "B", "l11", "after the completion"),
        ])),

        // Seed 6817 reduced (round twenty-one's closing survey; decision 86, finding 158): B is seeded again from A, and a
        // backup of B taken before that is restored beside it, so two later incarnations of B exist and A, which has registered
        // nobody, holds no Site row of B. The convergence has the restore ask A first, so A keeps what that request says of B's
        // incarnations; A then pulls the seeded instance's whole stream in one batch, B's row first. What was kept is merged at
        // the end of that transaction, so the fence it sets on the older incarnation counts the batch and no change of it is
        // turned away (I-3, I-5).
        ("f158", new History(6817UL, true,
        [
            new TakeBackupStep(4, "B", "b4"),
            new ExportSeedStep(8, "A", "e8"),
            new SeedSiteStep(9, "e8", "B", false, null),
            new RestoreBackupStep(22, "b4", true, true, false, true, null),
            new ConvergeStep(67),
        ]) { Unregistered = true }),

        // P1A-0, part D: the ledger's shape. A is restored beside its running instance, and the restore retires the old
        // instance at the peer at what the peer has received of it. The old instance, not yet told, creates a page and updates
        // it; the peer, on a build that does not know a page update, pulls from it. In that pull the old instance learns it is
        // retired, fences itself at what it wrote and reports that fence (I-8), and the peer receives the page and holds the
        // update it cannot read. Each of the ledger's seeded faults loses one of these changes at both sites alike.
        ("ledger-stale-tail", new History(7001UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, false, null),
            new CreatePageStep(5, "A#1", "g5", "r5", "p1", null, "text 5"),
            new UpdatePageStep(6, "A#1", "g5", "stale title", null, null),
            new SetBuildStep(7, "B", "Unknown:Page.Update"),
            new PullStep(8, "B", "A#1", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(9),
        ])),

        // P1A-0, part D, second half: I-10 and K-4. Each is described at its Expectation.
        ("i10-responder-identifier", new History(7002UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "first"),
            new SettleStep(5, 20),
            new PutBackStep(6, "b3"),
            new CreatePageStep(7, "A", "g7", "r7", "p1", null, "after going back"),
            new PullStep(8, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(9, null, "Elapse", 91 * 86400, false, 0),
            new RunJobStep(10, "A", SiteJob.ChangeLogPruning),
            new RunJobStep(11, "A", SiteJob.Retention),
            new CreateLabelStep(12, "A", "l12", "refused"),
            new ConvergeStep(13),
        ])),
        ("i10-responder-sequence", new History(7003UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "lost"),
            new SettleStep(5, 20),
            new PutBackStep(6, "b3"),
            new PullStep(7, "B", "A", "Handshake", [], 0, 0L, null, false, null),
            new ConvergeStep(8),
        ])),
        ("i10-restore-before-adoption", new History(7004UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "received"),
            new SettleStep(5, 20),
            new PutBackStep(6, "b3"),
            new CreatePageStep(7, "A", "g7", "r7", "p1", null, "other"),
            new TakeBackupStep(8, "A", "b8"),
            new RestoreBackupStep(9, "b8", true, false, true, false, null),
            new CreateLabelStep(10, "A", "l10", "refused"),
            new ConvergeStep(11),
        ])),
        ("i10-restore-in-replay", new History(7005UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "received"),
            new CreateLabelStep(5, "A", "l5", "beyond"),
            new SettleStep(6, 20),
            new PutBackStep(7, "b3"),
            new CreatePageStep(8, "A", "g8", "r8", "p1", null, "other"),
            new TakeBackupStep(9, "A", "b9"),
            new RestoreBackupStep(10, "b9", true, false, true, false, null),
            new CreateLabelStep(11, "A", "l11", "refused"),
            new ConvergeStep(12),
        ])),
        ("i10-seeded-puller-identifier", new History(7006UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "seeded"),
            new SettleStep(5, 20),
            new ExportSeedStep(6, "A", "e6"),
            new SeedSiteStep(7, "e6", "B", false, null),
            new PutBackStep(8, "b3"),
            new CreatePageStep(9, "A", "g9", "r9", "p1", null, "other"),
            new CreateLabelStep(10, "A", "l10", "past the seed"),
            new PullStep(11, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(12),
        ])),
        ("f159-fenced-then-gone-back", new History(7007UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "B", "g2", "r2", "p1", null, "at B"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "B", "b4"),
            new CreateLabelStep(5, "B", "l5", "lost at B#1"),
            new TakeBackupStep(6, "B", "b6"),
            new PutBackStep(7, "b4"),
            new RestoreBackupStep(8, "b6", true, false, false, false, null),
            new PullStep(9, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
            new PullStep(10, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new PullStep(11, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(12),
        ])),
        ("k4-acknowledge", new History(7008UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new ConfigurePeerStep(3, "A", "B", PeerAction.Deregister),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "purged by retention"),
            new DeleteStep(5, "A", "g4"),
            new CreatePageStep(6, "A", "g6", "r6", "p1", null, "expunged"),
            new ExpungeStep(7, "A", ["g6"]),
            new ClockChangeStep(8, null, "Elapse", 91 * 86400, false, 0),
            new RunJobStep(9, "A", SiteJob.Retention),
            new RegisterPeerStep(10, "A", "B", "None"),
            new RegisterPeerStep(11, "A", "B", "High"),
            new RegisterPeerStep(12, "A", "B", "Low"),
            new RegisterPeerStep(13, "A", "B", "Exact"),
            new ConvergeStep(14),
        ])),
        ("k4-restore-registers", new History(7009UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new TakeBackupStep(2, "A", "b2"),
            new ConfigurePeerStep(3, "A", "B", PeerAction.Register),
            new SettleStep(4, 20),
            new LinkStep(5, "A", "B", false),
            new RestoreBackupStep(6, "b2", true, false, true, true, null),
            new LinkStep(7, "A", "B", true),
            new PullStep(8, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new LinkStep(9, "A", "B", false),
            new RestoreBackupStep(10, "b2", true, false, true, true, null),
            new RegisterPeerStep(11, "A", "B", "None"),
            new LinkStep(12, "A", "B", true),
            new ConvergeStep(13),
        ]) { Unregistered = true }),
        // I-10, K-1: A has pruned every row it held (A's 10 changes and B's 3) when it exports the seed B is built from; A is then put back to its state from just before that pruning and holds
        // the rows again. The changes are the same, so nothing is concluded and both pulls complete. The seed names the change at each starting cursor from A's log start (C-158, decision 122): B
        // has them as its log starts, and they are those of A's rows.
        ("i10-no-identifier", new History(7010UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "pruned"),
            new SettleStep(3, 20),
            new ClockChangeStep(4, null, "Elapse", 91 * 86400, false, 0),
            new SettleStep(5, 20),
            new TakeBackupStep(6, "A", "b6"),
            new RunJobStep(7, "A", SiteJob.ChangeLogPruning),
            new ExportSeedStep(8, "A", "e8"),
            new SeedSiteStep(9, "e8", "B", false, null),
            new PutBackStep(10, "b6"),
            new PullStep(11, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new PullStep(12, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(13),
        ])),
        // Decision 97, C-136: B restored beside its running instance; A writes a page that B#2 alone receives, is backed up (9),
        // put back, and writes another at its sequences, which the older B receives (12); B#2 shows A that it has gone back (13),
        // and A is replaced by the backup from before it went back, rejoining (14). The older B, holding what A wrote after going
        // back, stops the new A neither as the puller (15) nor as the responder (16), and neither serves the other anything of that
        // stream; since decision 98 the new A raises StreamParted, and the ledger names that page parted and reported. A seed
        // would not reach the check here: it holds no row of the lost instance's stream, and only an older instance that holds more
        // than it is told of its position there (C-136).
        ("c136-older-peer-instance", new History(7011UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, false, null),
            new TakeBackupStep(5, "A", "b5"),
            new CreatePageStep(6, "A", "g6", "r6", "p1", null, "kept"),
            new PullStep(7, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new PullStep(8, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(9, "A", "b9"),
            new PutBackStep(10, "b5"),
            new CreatePageStep(11, "A", "g11", "r11", "p1", null, "written after going back"),
            new PullStep(12, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
            new PullStep(13, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new RestoreBackupStep(14, "b9", true, false, true, false, null),
            new PullStep(15, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new PullStep(16, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(17),
        ])),
        // Finding 161 (decision 97): A put back below what B received and written past it; a backup of that is restored isolated
        // with B out of reach (11); enabling replication finds the loaded rows have gone back and stops, the step shown GoneBack (13).
        ("f161-enable-gone-back", new History(7012UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "received"),
            new SettleStep(5, 20),
            new PutBackStep(6, "b3"),
            new CreatePageStep(7, "A", "g7", "r7", "p1", null, "other"),
            new CreateLabelStep(8, "A", "l8", "past it"),
            new TakeBackupStep(9, "A", "b9"),
            new LinkStep(10, "A", "B", false),
            new RestoreBackupStep(11, "b9", false, false, true, false, null),
            new LinkStep(12, "A", "B", true),
            new EnableReplicationStep(13, "A", false),
            new CreateLabelStep(14, "A", "l14", "refused"),
            new ConvergeStep(15),
        ])),
        // Seed 100477 reduced (I-7, K-1): B backed up (54); A deregistered at B, 91 days (126), B prunes its log (128); B#2 restored from
        // the backup (131) while B#1 still runs holding the stream of B's incarnation from 5 up. A's cursor for it is at 3: B#1 holds
        // no row of it at 4, so cannot serve what A lacks, and the ledger counts that change under its own name, not as a finding.
        ("k1-holder-pruned-past-the-cursor", new History(7013UL, true,
        [
            new TakeBackupStep(54, "B", "b54"),
            new ConfigurePeerStep(123, "B", "A", PeerAction.Deregister),
            new ClockChangeStep(126, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(128, "B", SiteJob.ChangeLogPruning),
            new RestoreBackupStep(131, "b54", false, true, false, true, 120L),
            new ConvergeStep(197),
        ]) { Unregistered = true }),
        // Seed 100372 reduced (X-2): B writes a page and a revision stubbed at once (186, 187), A pulls both, B expunges the revision
        // (189) and A pulls the first of its purges (190, a stub); a backup taken before all that is restored over B (198), rejoining,
        // so B's incarnation is retired with a fence below the purge (I-8) and A holds the revision as a stub whose purge it never
        // had: the purge is above the fence, which the ledger names, so the stub is counted under its own name.
        ("x2-stub-whose-purge-is-above-a-fence", new History(7014UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new TakeBackupStep(61, "B", "b61"),
            new CreatePageStep(186, "B", "g186", "r186", "p2", null, "shape 186"),
            new AddRevisionStep(187, "B", "r187", "g186", "r186", [], true, "stubbed 187"),
            new PullStep(188, "A", "B", "Through", ["c186.0"], 0, 0L, null, false, null),
            new ExpungeStep(189, "B", ["r187"]),
            new PullStep(190, "A", "B", "InOrder", ["c187.0"], 0, 0L, null, false, null),
            new ClockChangeStep(191, null, "Elapse", 2678400L, false, 0L),
            new RestoreBackupStep(198, "b61", true, false, true, true, null),
            new CreatePrincipalStep(199, "A", "u199", "DirectoryUser", "Pat", "ext0"),
            new ConvergeStep(200),
        ])),
        // Seed 100282 reduced (G-6, F-4): two generations of one source at configurations that tie on everything but their identifiers
        // (23, 26); a seed exported from A (74) carries only the generation each world's P-8 names active, so the seeded B (75) holds
        // the chunks of another generation in each world, which the exclusion passes on from the exporter.
        ("f4-seed-inherits-the-tie", new History(7015UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(7, "A", "k7", 0),
            new CreatePageStep(21, "A", "g21", "r21", "p2", null, "shape 21"),
            new PublishGenerationStep(23, "A", "n23", "r21", "g21", 1, 1, "k7", ["chunk one", "chunk two"]),
            new CreateChunkingConfigurationStep(24, "A", "k24", 2),
            new PublishGenerationStep(26, "A", "n26", "r21", "g21", 1, 1, "k24", ["chunk one", "chunk four"]),
            new ExportSeedStep(74, "A", "e74"),
            new SeedSiteStep(75, "e74", "B", true, null),
        ])),
        // Seed 100366 reduced (I-6, I-10): A restored from a backup and left in maintenance (75 to 77), B restored beside itself (80, one
        // instance, B#2, of a restore whose peer is out of reach), then put back and written to (160, 161), so that B's newest instance is
        // gone back at the convergence point, with A's restore in maintenance and B#2 running and answering nobody. The count of other
        // instances took B#2, which runs, for one a restore could be replayed from, and left A replaying; counting those that answer
        // (Answers), A is restored again, opening degraded (A#3), and B is replaced by a seed from it (B#4).
        ("i6-restore-again-beside-a-peer-that-answers-nobody", new History(7016UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new LinkStep(10, "B", "A", false),
            new TakeBackupStep(34, "B", "b34"),
            new RestoreBackupStep(35, "b34", true, false, true, false, null),
            new TakeBackupStep(70, "A", "b70"),
            new RestoreBackupStep(75, "b70", true, true, true, false, null),
            new CompleteRestoreStep(77, "A"),
            new TakeBackupStep(78, "B", "b78"),
            new CreatePageStep(79, "B", "g79", "r79", "p71", null, "before 79"),
            new RestoreBackupStep(80, "b78", true, false, false, true, null),
            new TakeBackupStep(86, "B", "b86"),
            new CreatePageStep(87, "B", "g87", "r87", "p2", null, "put back 87"),
            new LinkStep(114, "A", "B", true),
            new SettleStep(115, 20),
            new PullStep(116, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(160, "b86"),
            new CreateConversationStep(161, "B", "c161", ConversationKind.General, null),
            new ConvergeStep(162),
        ])),
        // I-7, decision 80, and the planted fault I11-I7 (restore step 3): A is restored (A#2) beside itself with the link down, so its
        // adoption is unanswered and it holds no row for B; restored again (A#3, a minute later), it adopts and B hears of it
        // (10, 12) and receives all A#3 holds; after 91 days B prunes what it holds of its own stream (14); A#2's first pull (16)
        // is answered by a B that holds A#3 as A's current incarnation and has pruned past what A#2 holds: A#2 is retired and
        // stopped at pruned history at once, and with no peer row at A#2 the stop is the only record of it. Since decision 98 the
        // history no longer reached it: A#2, retired, was served all of B's stream at its first pull. With B's site row in the
        // backup (A pulls B first, 2) it does again, and finds the fault I11-I7 again.
        ("i11-first-restore-retired-at-its-first-pull", new History(7017UL, false,
        [
            new CreateLabelStep(1, "B", "l2", "b writes"),
            new PullStep(2, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(3, "A", "bA"),
            new CreateLabelStep(4, "B", "l4", "more"),
            new LinkStep(5, "A", "B", false),
            new RestoreBackupStep(6, "bA", true, true, false, false, null),
            new LinkStep(7, "A#1", "B", true),
            new ClockChangeStep(8, null, "Elapse", 60L, false, 0L),
            new RestoreBackupStep(9, "bA", true, true, false, false, null),
            new PullStep(10, "A#3", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(11, "A#3"),
            new PullStep(12, "B", "A#3", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(13, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(14, "B", SiteJob.ChangeLogPruning),
            new LinkStep(15, "A#2", "B", true),
            new PullStep(16, "A#2", "B", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(17),
        ]) { Unregistered = true }),
        // Decision 98, C-137: A's backup holds no row of B (B is registered there only after it, 4); A is restored isolated,
        // replacing, and deletes a page whose title B changes; 91 days pass; retention and pruning at A remove nothing while it is
        // open isolated, since it waits for B from its load on (K-4); enabling replication registers B, and B's change is not lost.
        ("c137-isolated-restore-waits-for-its-peer", new History(7018UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "kept by B"),
            new TakeBackupStep(3, "A", "b3"),
            new ConfigurePeerStep(4, "A", "B", PeerAction.Register),
            new SettleStep(5, 20),
            new RestoreBackupStep(6, "b3", false, false, true, false, null),
            new DeleteStep(7, "A", "g2"),
            new UpdatePageStep(8, "B", "g2", "Title 8", null, null),
            new ClockChangeStep(9, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(10, "A", SiteJob.Retention),
            new RunJobStep(11, "A", SiteJob.ChangeLogPruning),
            new EnableReplicationStep(12, "A", false),
            new ConvergeStep(13),
        ]) { Unregistered = true }),
        // Decision 98, C-138: B restored beside (B#2); A writes a page that B#2 receives, is backed up, put back, and writes another at
        // its sequences, which the older B#1 alone receives; B#2 shows A that it has gone back. A is restored from the backup before it
        // went back, rejoining, replacing, stopped before its replay, with B#2 out of reach: it pulls B#1, which takes nothing of A's
        // stream (I-10), and its completion, answered by B#1 alone, does not open it: without the acknowledgement it waits, with it it
        // opens degraded. With B#2 back in reach, its pull and completion open it.
        ("c138-older-instance-answers-first", new History(7019UL, false, C138(false))),
        ("c138-older-instance-answers-first-degraded", new History(7019UL, false, C138(true))),
        // Decision 98, C-139: A's backup b1 holds no row of B (A has pulled nothing from B); A writes a project that B receives, is put
        // back to b1, and writes a label at the project's sequence; a backup of that (b6), still without B's row, is restored rejoining,
        // replacing. The restore does not open before a comparison made with B's row: it stops, and nothing is written.
        ("c139-gone-back-backup-without-a-peer-row", new History(7020UL, false,
        [
            new TakeBackupStep(1, "A", "b1"),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new PullStep(3, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(4, "b1"),
            new CreateLabelStep(5, "A", "l5", "after going back"),
            new TakeBackupStep(6, "A", "b6"),
            new RestoreBackupStep(7, "b6", true, false, true, false, null),
            new CreateLabelStep(8, "A", "l8", "refused"),
            new PullStep(9, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(10, "A"),
            new PullStep(11, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(12, "A"),
            new ConvergeStep(13),
        ])),
        // Decision 98, C-140, the second way (seed 100,403's shape): B restored beside (B#2); A writes a page that only the older B#1
        // receives, is put back, and writes another at its sequence, which B#2 receives. B#2 shows nothing, since it received nothing
        // A lost. A is restored from a backup taken then (b11), rejoining, replacing; B#1, an older instance, tells the new A of
        // another change in the lost instance's stream: A goes on and raises StreamParted, and what A wrote before going back is
        // held by B#1 alone. (Had A not been replaced, B#1 would show A that it had gone back: of the stream an instance writes
        // under, any instance of the peer is heard.) (The first way, what was written after going back: c136-older-peer-instance.)
        ("c140-written-before-going-back", new History(7021UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, false, null),
            new TakeBackupStep(5, "A", "b5"),
            new CreatePageStep(6, "A", "g6", "r6", "p1", null, "only the older B"),
            new PullStep(7, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(8, "b5"),
            new CreatePageStep(9, "A", "g9", "r9", "p1", null, "after going back"),
            new PullStep(10, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(11, "A", "b11"),
            new RestoreBackupStep(12, "b11", true, false, true, false, null),
            new PullStep(13, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new PullStep(14, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(15),
        ])),
        // Decision 98, C-141: A restored rejoining, replacing, stopped before its replay, takes its mark from B, which has written a
        // label nobody received; B is put back to a backup from before the label; A's pull hears B report less of its own stream than
        // the mark asks for, the mark falls to it (I-7), and the completion opens A.
        ("c141-peer-put-back-during-a-restore", new History(7022UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "bA"),
            new TakeBackupStep(4, "B", "bB"),
            new CreateLabelStep(5, "B", "l5", "received by nobody"),
            new RestoreBackupStep(6, "bA", true, true, true, false, null),
            new PutBackStep(7, "bB"),
            new PullStep(8, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(9, "A"),
            new ConvergeStep(10),
        ])),
        // Decision 98, I-10: B restored beside its running instance (B#2 current, B#1 older); A writes a label that only the older
        // B receives (7); with B#2 out of reach, A is restored from a backup from before the label, rejoining, replacing, stopped
        // before its replay (9); its pull from the older B (10) takes nothing of A's old stream, since B's current incarnation
        // has not reported to it since the load; once B#2 has reported (13), the label comes from B#1 (14).
        ("i10-older-instance-not-asked-first", new History(7023UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, false, null),
            new TakeBackupStep(5, "A", "b5"),
            new CreateLabelStep(6, "A", "l6", "received by the older B"),
            new PullStep(7, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
            new LinkStep(8, "A", "B", false),
            new RestoreBackupStep(9, "b5", true, true, true, false, null),
            new PullStep(10, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(11, "A"),
            new LinkStep(12, "A", "B", true),
            new PullStep(13, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new PullStep(14, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(15, "A"),
            new ConvergeStep(16),
        ])),
        // Decision 100 (seed 100,403 reduced): B restored beside its running instance (B#2 current, B#1 older); A writes an audit
        // event that only B#1 receives, is put back to a backup from before it and writes again at that sequence; at the
        // convergence point B#1 shows A that it has gone back and A is replaced by a seed from B#2, which gives the new A no row of the
        // lost stream. The seed's starting
        // cursor of that stream stands at the sequence B#1 holds the audit event at, and names B#2's change there, which is the new A's
        // log start (K-1): B#1 shows it another, so the alert of a parted stream is raised (I-10, C-140), and the ledger names the
        // audit event by it.
        ("s100403-written-before-going-back-seeded", new History(100403UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new TakeBackupStep(57, "B", "b57"),
            new RestoreBackupStep(59, "b57", false, true, false, true, null),
            new TakeBackupStep(79, "A", "b79"),
            new WriteAuditEventStep(81, "A", "a81", AuditClass.Administrative, "Viewed", null),
            new SettleStep(114, 20),
            new PutBackStep(115, "b79"),
            new UpdateProjectStep(116, "A", "p2", "dev", null, null, true),
            new ConvergeStep(117),
        ])),
        // I-7, decisions 80 and 100: A is backed up; B writes a page and the sites settle; B is restored beside its running
        // instance (B#2), and A in place from its backup, stopped before its replay (A#2), so its mark needs B#1's page. A#2
        // learns from B#2's handshake that B#2 is current (10). 91 days on, B#1 prunes the page; A#2 pulls B#1, an older
        // instance it may ask for B's own stream, whose answer shows the page pruned. What an older instance has pruned says nothing of
        // what the current one still serves (decision 146 (1)): the restore goes on (14), and opens from B#2 (15).
        ("i7-older-instance-shows-the-peers-own-stream-pruned", new History(7024UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "bA"),
            new CreatePageStep(4, "B", "g4", "r4", "p1", null, "needed by the mark"),
            new SettleStep(5, 20),
            new TakeBackupStep(6, "B", "bB"),
            new RestoreBackupStep(7, "bB", true, false, false, true, null),
            new RestoreBackupStep(8, "bA", true, true, true, false, null),
            new PullStep(10, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new ClockChangeStep(11, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(12, "B#1", SiteJob.ChangeLogPruning),
            new PullStep(13, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(14, "A"),
            new ConvergeStep(15),
        ])),
        // Decision 100 (I-7, I-10): B restored beside its running instance (B#2 current, B#1 older, both open), and the sites
        // settle; A writes a label both receive; 91 days on, B#1 prunes it. A is restored from a backup from before the label,
        // rejoining, stopped before its replay (11); B#2's answer to its call is its report. The older B#1 has pruned the label,
        // of A's old stream, which A asks only of B#2 since B#2 holds it: B#1's answer (12) stops nothing, and A replays the
        // label from B#2 (14) and opens (15).
        ("i7-older-instance-pruned-a-stream-not-asked-for", new History(7025UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, true, null),
            new SettleStep(5, 20),
            new TakeBackupStep(6, "A", "b6"),
            new CreateLabelStep(7, "A", "l7", "received by both instances of B"),
            new SettleStep(8, 20),
            new ClockChangeStep(9, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(10, "B#1", SiteJob.ChangeLogPruning),
            new RestoreBackupStep(11, "b6", true, true, true, false, null),
            new PullStep(12, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(13, "A"),
            new PullStep(14, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(15, "A"),
            new ConvergeStep(16),
        ])),
        // I-10 (decision 98), seed 100,382 reduced: A restored isolated beside its running instance (A#2; A#1 runs on); B's page,
        // exported to a seed that replaces A#2 (A#3); B put back to before the page, and a label written at the page's sequence
        // after going back. At the convergence point the older A#1 receives the label; A#3 finds B gone back, and B is replaced by
        // a seed from A#3. The label is held by A#1 alone, which serves it to nobody: B#2 asks an older instance of its peer
        // nothing of B's old stream, and A#3 exchanges with no instance of A. B's GoneBack is the notice (ledger).
        ("s100382-written-after-going-back-held-by-an-older-instance", new History(100382UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new TakeBackupStep(33, "A", "b33"),
            new SettleStep(36, 20),
            new RestoreBackupStep(37, "b33", false, false, false, false, null),
            new TakeBackupStep(150, "B", "b150"),
            new CreatePageStep(151, "B", "g151", "r151", "p2", null, "put back 151"),
            new ExportSeedStep(152, "B", "e152"),
            new SeedSiteStep(153, "e152", "A", false, null),
            new PutBackStep(154, "b150"),
            new CreateLabelStep(155, "B", "l155", "after 155"),
            new ConvergeStep(159),
        ])),
        // Decision 101, seed 101,100 reduced (an unregistered world): A writes an embedding space; B deregisters A; A is replaced by
        // a seed from B; A registers B and the stopped A#1 is backed up and put back, so A#1 runs again, never having registered
        // B. At the convergence point A#1 learns it is retired (SelfFenced) and can no longer register B, whose pulls it refuses:
        // what it wrote reaches nobody, and is named so (ledger).
        ("s101100-retired-before-registering-its-peer", new History(101100UL, true,
        [
            new CreateEmbeddingSpaceStep(11, "A", "s11", ModelBackend.Builtin, "model-0", 8),
            new ExportSeedStep(18, "B", "e18"),
            new ConfigurePeerStep(20, "B", "A", PeerAction.Deregister),
            new PullStep(21, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new SeedSiteStep(39, "e18", "A", true, 120L),
            new TakeBackupStep(44, "A", "b44"),
            new ConvergeStep(45),
            new RegisterPeerStep(55, "A", "B", "Exact"),
            new TakeBackupStep(56, "A#1", "b56"),
            new UpdateModelProfileStep(57, "B", "f12", false, null),
            new PutBackStep(58, "b56"),
            new PublishEmbeddingsStep(59, "A", "r26", "g26", "n30", "s11", true, 1),
            new ConvergeStep(88),
            new PullStep(89, "B#2", "A#1", "Everything", [], 0, 0L, null, false, null),
        ]) { Unregistered = true }),
        // X-2 and T-4, seed 101,259 reduced: A deregisters B, writes a page, deletes it and, 91 days on, retention purges it; B is
        // restored isolated and then rejoining with its clock behind (-120 s). The restored B holds the page's changes as stubs,
        // and the purge waits in its own buffer for skew: held, not lost (ledger).
        ("s101259-stub-whose-purge-waits-in-the-buffer", new History(101259UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new ConfigurePeerStep(11, "A", "B", PeerAction.Deregister),
            new CreatePageStep(12, "A", "g12", "r12", "p2", null, "purged by retention 12"),
            new DeleteStep(13, "A", "g12"),
            new ClockChangeStep(14, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(15, "A", SiteJob.Retention),
            new TakeBackupStep(26, "B", "b26"),
            new RestoreBackupStep(28, "b26", false, true, false, true, null),
            new RestoreBackupStep(43, "b26", true, false, false, true, -120L),
            new PullStep(44, "A", "B", "InOrder", ["c40.0", "c12.0"], 0, 0L, null, false, null),
            new ConvergeStep(51),
            new AddRevisionStep(52, "B", "r52", "g27", "r27", [], true, "edit 52"),
        ])),
        // Decision 98, seed 101,234 reduced (55 steps): at the convergence point A's restore needs B's mark, and B's newest instance
        // by number is an older incarnation, retired by a later adoption at an instance with a lower number. The replay is taken
        // from the instance A's restore does not know as older, so A opens (counted).
        // Step 18 was an enabling, which K-2 refuses at a restore that has adopted and waits; the simulator replayed it all the same. A completion stands there now.
        ("s101234-replay-from-the-current-instance-not-the-newest-numbered", new History(101234UL, true,
        [
            new SetEmbeddingRoleStep(11, "B", "s6", "f7", EmbeddingSpaceRole.Active),
            new PullStep(12, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(13, "B", "b13"),
            new ClockChangeStep(14, null, "Elapse", 60L, false, 0L),
            new CreatePageStep(15, "B", "g15", "r15", "p2", null, "after the backup 15"),
            new SettleStep(16, 20),
            new RestoreBackupStep(17, "b13", false, true, false, false, null),
            new CompleteRestoreStep(18, "B"),
            new PullStep(19, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new RunJobStep(39, "A", SiteJob.Retention),
            new RunJobStep(40, "B", SiteJob.ChangeLogPruning),
            new RunJobStep(41, "A", SiteJob.ChangeLogPruning),
            new TakeBackupStep(42, "B", "b42"),
            new CreateLabelStep(43, "A", "l43", "after 43"),
            new SettleStep(44, 20),
            new PutBackStep(45, "b42"),
            new PullStep(46, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(47, "b13"),
            new RestoreBackupStep(48, "b42", true, false, true, true, 86400L),
            new CreatePrincipalStep(49, "B", "u49", "DirectoryUser", "Pat", "ext0"),
            new CreatePageStep(110, "A", "g110", "r110", "p2", "g61", "text 110"),
            new TakeBackupStep(111, "A", "b111"),
            new PutBackStep(112, "b42"),
            new CreatePrincipalStep(113, "A", "u113", "LocalGroup", "Pat", null),
            new AddAttachmentStep(114, "B#1", "t114", "g28", "file 114"),
            new SettleStep(123, 20),
            new SetBuildStep(124, "A", "Unknown:Page.Purge"),
            new ExpungeStep(125, "B", ["g122"]),
            new SettleStep(126, 20),
            new SetBuildStep(127, "A", "Current"),
            new SettleStep(128, 20),
            new ConvergeStep(129),
            new AddMessageStep(130, "B", "x130", "c116", MessageRole.User, "message 130", [], [], null, null),
            new TakeBackupStep(131, "A", "b131"),
            new CreateProjectStep(132, "A", "p132", "dev"),
            new SettleStep(133, 20),
            new CreatePageStep(134, "B", "g134", "r134", "p132", null, "late 134"),
            new SettleStep(135, 20),
            new RestoreBackupStep(136, "b131", true, true, true, false, null),
            new PullStep(137, "A", "B", "InOrder", ["c134.0", "c132.0"], 0, 0L, null, false, null),
            new CompleteRestoreStep(138, "A"),
            new ExpungeStep(139, "B", ["g31"]),
            new CreateLabelStep(140, "B", "l140", "urgent"),
            new AddAttachmentStep(141, "B", "t141", "g28", "file 141"),
            new ClockChangeStep(142, "B", "Set", 86400L, false, 0L),
            new ClockChangeStep(143, null, "Elapse", 1987200L, false, 0L),
            new ConfigurePeerStep(144, "B", "A", PeerAction.Deregister),
            new CreatePageStep(145, "B", "g145", "r145", "p2", null, "purged by retention 145"),
            new DeleteStep(146, "B", "g145"),
            new ClockChangeStep(147, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(148, "B", SiteJob.Retention),
            new RegisterPeerStep(149, "B", "A", "None"),
            new RegisterPeerStep(150, "B", "A", "Low"),
            new AddRevisionStep(151, "A", "r151", "g134", "r134", [], true, "edit 151"),
            new ConvergeStep(152),
        ])),
        // I-6 and I-10, seed 101,429 reduced (52 steps): B's only instance has gone back while A's newest is open isolated, its
        // enable at the convergence point unanswered, holding a purge as unknown. A's newest is restored again degraded beside the
        // peer gone back (counted), so B can be seeded from it and nothing is held at rest for good.
        ("s101429-isolated-restore-beside-a-peer-gone-back", new History(101429UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "A", "b4"),
            new AddRevisionStep(13, "B", "r13", "g7", "r7", [], true, "edit 13"),
            new AddAttachmentStep(14, "B", "t14", "g7", "file 14"),
            new SetBuildStep(15, "B", "Removal:Page:2"),
            new TakeBackupStep(16, "A", "b16"),
            new CreatePrincipalStep(89, "A", "u89", "DirectoryGroup", "Sam", "ext0"),
            new PublishEmbeddingsStep(90, "A", "r63", "g63", "n80", "s29", false, 1),
            new CreatePageStep(91, "B", "g91", "r91", "p2", null, "shape 91"),
            new SettleStep(92, 20),
            new SetBuildStep(93, "A", "Unknown:Page.Purge"),
            new ExpungeStep(94, "B", ["g91"]),
            new SettleStep(95, 20),
            new SetBuildStep(96, "A", "Current"),
            new TakeBackupStep(109, "B", "b109"),
            new CreateLabelStep(110, "B", "l110", "after 110"),
            new CreatePageStep(111, "B", "g111", "r111", "p5", null, "put back 111"),
            new SettleStep(112, 20),
            new PutBackStep(113, "b109"),
            new SettleStep(114, 20),
            new ConfigurePeerStep(115, "B", "A", PeerAction.Deregister),
            new PullStep(116, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new PullStep(117, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new ConfigurePeerStep(118, "B", "A", PeerAction.Register),
            new SettleStep(119, 20),
            new CreateDocumentStep(120, "B", "d120", "v120", "p5", "bytes 120"),
            new SettleStep(121, 20),
            new DeleteConversationStep(122, "B", "c36", null),
            new PullStep(123, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new PullStep(124, "A#3", "B", "Everything", [], 0, 0L, null, false, null),
            new CreateConversationStep(125, "B", "c125", ConversationKind.Documents, null),
            new PullStep(126, "A", "B", "Through", ["c63.1"], 0, 0L, null, false, null),
            new TakeBackupStep(127, "A", "b127"),
            new ClockChangeStep(128, null, "Elapse", 3600L, false, 0L),
            new CreatePageStep(129, "A", "g129", "r129", "p17", null, "after the backup 129"),
            new SettleStep(130, 20),
            new RestoreBackupStep(131, "b127", false, false, true, true, null),
            new EnableReplicationStep(132, "A", false),
            new PullStep(133, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(134, "A"),
            new ClockChangeStep(135, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(136, 20),
            new PullStep(145, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(146, "B"),
            new SettleStep(147, 20),
            new ConvergeStep(148),
            new PullStep(149, "B", "A#1", "Through", ["c101.0"], 0, 0L, null, false, null),
            new RaceStep(152, new AddMessageStep(150, "B", "x150", "c36", MessageRole.Assistant, "message 150", ["t14|g7"], ["r63|g63|n81|1"], null, null), new ExpungeStep(151, "A", ["p5"]), 2, 877L),
            new CreateEmbeddingSpaceStep(153, "B", "s153", ModelBackend.Builtin, "model-0", 8),
            new SettleStep(154, 20),
        ])),
        // Decisions 57 and 98, seed 100,091 reduced: B restored beside its running instance (B#2, opened degraded; B#1 runs on),
        // then again from B#2's backup, stopped before its replay (B#3); A restored, stopped before its replay (A#2). At the
        // convergence point A#2 and B#3 wait on each other (decision 57's limit); B#1 answers and holds what A#2's mark needs, but
        // A#2 knows it as an older instance of B and may not open from it, so it is no way out (excluded, counted).
        ("s100091-two-restores-beside-an-older-peer-instance", new History(100091UL, false,
        [
            new TakeBackupStep(29, "B", "b29"),
            new RestoreBackupStep(30, "b29", true, false, false, true, null),
            new LinkStep(53, "B", "A", false),
            new TakeBackupStep(57, "B", "b57"),
            new RestoreBackupStep(62, "b57", true, true, true, false, null),
            new TakeBackupStep(66, "A", "b66"),
            new RestoreBackupStep(71, "b66", true, true, true, false, null),
            new ConvergeStep(75),
        ])),
        // Decision 102 (1), C-142, seed 101,559's shape built by hand: B is backed up registered, deregisters A and is backed up
        // again; B#2 is restored beside it from the second backup (A deregistered in its rows), and a minute later B#3 from the
        // first, and B#1 is stopped; A hears B#3, B's current incarnation. B#2 writes two projects, prunes them 91 days on (no
        // registered peer holds them), writes a third and registers A again (no purge to acknowledge). A's pull from B#2 tells B#2 it is retired (16) and
        // shows A the gap: PrunedHistory naming B. It stands after A hears B#3 again (17). At the convergence point A is seeded
        // from B#3, which never held what B#2 wrote: named lost past its writer's pruning, reported by PrunedHistory (ledger).
        ("c142-retired-instance-pruned-its-own-stream", new History(7026UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "B", "bRegistered"),
            new ConfigurePeerStep(3, "B", "A", PeerAction.Deregister),
            new TakeBackupStep(4, "B", "bDeregistered"),
            new RestoreBackupStep(5, "bDeregistered", true, false, false, false, null),
            new ClockChangeStep(6, null, "Elapse", 60L, false, 0L),
            new RestoreBackupStep(7, "bRegistered", true, false, false, false, null),
            new StopInstanceStep(8, "B#1"),
            new PullStep(9, "A", "B#3", "Everything", [], 0, 0L, null, false, null),
            new CreateProjectStep(10, "B#2", "p10", "pruned1"),
            new CreateProjectStep(11, "B#2", "p11", "pruned2"),
            new ClockChangeStep(12, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(13, "B#2", SiteJob.ChangeLogPruning),
            new CreateProjectStep(14, "B#2", "p14", "past"),
            // K-4: A acknowledged the 3 changes B#1 wrote at its start and neither the deregistration, its 4th, nor any of the 4 that B#2 pruned
            // of its own stream (two of its adoption, two projects): 1 and 4.
            new RegisterPeerStep(15, "B#2", "A", "None") { PrunedChanges = 5 },
            new PullStep(16, "A", "B#2", "Everything", [], 0, 0L, null, false, null),
            new PullStep(17, "A", "B#3", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(18),
        ])),
        // Decision 102 (2), K-4, seed 101,373's shape with A open: A writes a page that B receives, B deregisters A, and A is put back
        // to a backup from before the page. A, open and not yet knowing it has gone back, pulls from B and is refused as
        // deregistered (DeregisteredByPeer). B registers A again and answers A's next pull, which shows A that it has gone back:
        // that answer ends the alert of the refusal, as any other answer does (10). (Seed 101,373's own reduction meets the refusal
        // in maintenance, where the alert is not shown, so it cannot tell the two apart.)
        ("k4-refusal-alert-ended-by-the-gone-back-answer", new History(7027UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "bA"),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "lost at the put back"),
            new SettleStep(5, 20),
            new ConfigurePeerStep(6, "B", "A", PeerAction.Deregister),
            new PutBackStep(7, "bA"),
            new PullStep(8, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new RegisterPeerStep(9, "B", "A", "None"),
            new PullStep(10, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(11),
        ])),
        // Decision 102 (3), D-10, seed 101,109 reduced (an unregistered world): A writes a project B never receives (B's pulls are
        // refused), and 91 days on prunes it (no registered peer). A is restored in place (A#2) and writes a page in the project, which
        // B pulls and buffers for the missing project. A is then restored, rejoining, from a backup older than the project (1): A#3
        // replays the page from B and buffers it for the same project, which no running instance holds: lost history, the restore
        // left replaying (excused, counted). Past D-10's bound on every clock (56), the restore reports it. Decision 106 (C-148): a
        // restore from a backup does not open over a change its peer holds waiting too. Until decision 106 A#2 was put back instead
        // and the instance left replaying was a seed, which now opens.
        ("s101109-restore-held-by-lost-history", new History(101109UL, true,
        [
            new TakeBackupStep(1, "A", "b1"),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new PullStep(5, "A", "B", "RandomOrder", [], 0, 125L, 1, false, null),
            new ClockChangeStep(23, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(28, "A", SiteJob.ChangeLogPruning),
            new TakeBackupStep(40, "A", "b40"),
            new RestoreBackupStep(45, "b40", true, true, true, false, null),
            new CompleteRestoreStep(47, "A"),
            new CreatePageStep(50, "A", "g50", "r50", "p2", null, "written 50"),
            new PullStep(52, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new RestoreBackupStep(53, "b1", true, true, true, false, null),
            new ConvergeStep(55),
            new ClockChangeStep(56, null, "Elapse", 90000L, false, 0L),
        ]) { Unregistered = true }),
        // Decision 49, seed 100,477 reduced (an unregistered world): B deregisters A and prunes 91 days on; A is restored isolated
        // and then rejoining from an old backup. At the convergence point A's newest shows pruned history naming B while every B
        // instance that answers is retired and B's newest was itself refused by the pruned-history check: no seed is exported from
        // an instance that has adopted nothing (counted), and B is seeded from A in its turn.
        ("s100477-no-seed-from-an-instance-at-pruned-history", new History(100477UL, true,
        [
            new TakeBackupStep(54, "B", "b54"),
            new ConfigurePeerStep(123, "B", "A", PeerAction.Deregister),
            new ClockChangeStep(126, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(128, "B", SiteJob.ChangeLogPruning),
            new RestoreBackupStep(131, "b54", false, true, false, true, 120L),
            new ForgeStep(132, "B", "c50.1", "Extra"),
            new UpdateModelProfileStep(174, "A", "f7", null, null),
            new ConvergeStep(175),
            new RestoreBackupStep(176, "b54", true, true, true, false, null),
            new ConfigurePeerStep(195, "B", "A", PeerAction.Register),
            new SettleStep(196, 20),
            new ConvergeStep(197),
        ]) { Unregistered = true }),
        // Seed 101,596 reduced: B writes a page after its backup, is restored rejoining (B#2), and A's pull from B#1 fences it;
        // B#1 is then put back to the backup, losing the page. A is seeded at the convergence point and needs the page (it knows
        // B#1's incarnation retired with a fence at or above it), which nobody holds: lost with its instance at a put back, not
        // pruned by its writer (decision 102's name is for a writer that still holds it, ledger).
        ("s101596-lost-at-a-put-back-not-pruned", new History(101596UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new ConfigurePeerStep(5, "B", "A", PeerAction.Deregister),
            new ClockChangeStep(8, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(10, "B", SiteJob.ChangeLogPruning),
            // K-4: A acknowledged the 3 changes of B's start at the settling; the deregistration, the 4th, is pruned too.
            new RegisterPeerStep(11, "B", "A", "None") { PrunedChanges = 1 },
            new TakeBackupStep(26, "B", "b26"),
            new CreatePageStep(27, "B", "g27", "r27", "p2", null, "before 27"),
            new RestoreBackupStep(28, "b26", true, false, false, true, null),
            new PullStep(30, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(49, "b26"),
            new ConvergeStep(57),
        ])),
        // Seed 100,290 reduced: B is restored rejoining (B#2) and A isolated from an old backup (A#2); B#2 is backed up, writes,
        // and is put back, so it has gone back. At the convergence point the older B#1 answers A#2's pull and then knows A#2's
        // incarnation as current, while the enabling's own call goes to B#2 and gets no answer; restoring A again would open degraded
        // below it and be retired at once, so A#2 is left isolated (counted) and B, gone back, is left (counted).
        ("s100290-isolated-beside-an-older-peer-instance", new History(100290UL, false,
        [
            new SettleStep(37, 20),
            new TakeBackupStep(32, "A", "b32"),
            new CreateLabelStep(33, "A", "l33", "after 33"),
            new ConvergeStep(43),
            new CreateProjectStep(45, "A", "p45", "docs"),
            new TakeBackupStep(100, "B", "b100"),
            new RestoreBackupStep(102, "b100", true, false, false, true, null),
            new RestoreBackupStep(116, "b32", false, true, true, false, null),
            new TakeBackupStep(117, "B", "b117"),
            new CreatePageStep(119, "B", "g119", "r119", "p45", null, "put back 119"),
            new PullStep(120, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(122, "b117"),
            new PullStep(123, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(124),
        ])),

        // Seed 102,521 (X-6, K-4): B redacts a message by expunging the page it cites; A receives the message, redacted, and
        // not the purge; B is seeded over from A, and the purge is lost with B's first instance. A holds the redacted form.
        ("s102521-redacted-where-the-purge-is-lost", new History(102521UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(37, 20),
            new CreatePageStep(50, "B", "g50", "r50", "p2", null, "shape 50"),
            new CreateConversationStep(51, "B", "c51", ConversationKind.General, null),
            new AddMessageStep(53, "B", "x53", "c51", MessageRole.User, "draws 53", ["r50|g50"], [], null, null),
            new ExpungeStep(54, "B", ["g50"]),
            new PullStep(55, "A", "B", "InOrder", ["c53.0"], 0, 0L, null, false, null),
            new ExportSeedStep(83, "A", "e83"),
            new SeedSiteStep(84, "e83", "B", true, null),
            new ConvergeStep(231),
        ])),

        // Seed 102,462 (X-3, K-3 (b), decision 103): B's retention purges A's deleted page once A's acknowledgement has passed
        // the delete record, though it stands below the fence of A's retired stream: K-1's hold to the fence keeps rows only.
        ("s102462-purge-read-from-the-acknowledgement-alone", new History(102462UL, true,
        [
            new SettleStep(3, 20),
            new CreateProjectStep(4, "A", "p4", "ops-2"),
            new CreatePageStep(51, "A", "g51", "r51", "p4", null, "purged by retention 51"),
            new DeleteStep(52, "A", "g51"),
            new ConfigurePeerStep(60, "A", "B", PeerAction.Disable),
            new TakeBackupStep(62, "A", "b62"),
            new CreatePageStep(64, "A", "g64", "r64", "p4", null, "after the backup 64"),
            new SettleStep(65, 20),
            new RestoreBackupStep(66, "b62", true, true, false, false, null),
            new PullStep(67, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(68, "A"),
            new ClockChangeStep(69, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(70, 20),
            new RunJobStep(71, "B", SiteJob.Retention),
        ])),

        // Seed 102,598 (T-5; the ruling after decision 103): A's jumped clock, corroborated at the jumped time by its peer's,
        // is put right at the convergence point to the true time the harness made, and A has B's expunge.
        ("s102598-jumped-clock-put-right-to-the-true-time", new History(102598UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new ClockChangeStep(8, "B", "Reboot", 0L, true, 90L),
            new ClockChangeStep(15, "A", "Jump", 90L, false, 0L),
            new ExportSeedStep(37, "A", "e37"),
            new SeedSiteStep(38, "e37", "B", false, null),
            new CreatePageStep(49, "B", "g49", "r49", "p2", null, "shape 49"),
            new PullStep(55, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ExpungeStep(57, "B", ["g49"]),
            new ConvergeStep(58),
        ]) { Unregistered = true }),

        // Seed 102,163 (K-4, the product's correction): A holds no row for B; B deregisters A, and A's pull is refused as
        // deregistered, kept on A's state since there is no row to hold it; B registers A again; A is backed up and restored
        // rejoining, and registers B while it adopts. The refusal moves to the new row, so the next completed exchange with B's
        // current incarnation ends it: at the convergence point A#2 opens and shows no alert. Before the correction the refusal
        // stayed on the state, where nothing could end it, and A#2 kept the alert and its fence (seeded fault K14-K4).
        ("s102163-refusal-moved-to-the-registered-row", new History(102163UL, true,
        [
            new ConfigurePeerStep(78, "B", "A", PeerAction.Deregister),
            new PullStep(79, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ConfigurePeerStep(81, "B", "A", PeerAction.Register),
            new TakeBackupStep(84, "A", "b84"),
            new RestoreBackupStep(89, "b84", true, true, true, false, null),
            new ConvergeStep(118),
        ]) { Unregistered = true }),

        // Decision 102 (3), D-10, seed 102,143 reduced (an unregistered world): B creates a project and is backed up, labels it,
        // and A is seeded from B, the seed's cursor of B's stream naming the label; B is put back and writes on under the same
        // incarnation, so the project's creation survives only in A#2's seeded state, which holds no row of it. A#2 sets the
        // project's policy. At the convergence point A#2 is retired and a seed from it, then A's restore, replay the policy and
        // buffer it for the project, which no running instance holds a change of: lost history, the restore left replaying
        // (excused, counted). The policy has the project's identifier, and A#2 holds the policy's own change: the excuse matches a
        // dependency by kind and identifier. Past D-10's bound on every clock (139), the restore reports it.
        ("s102143-restore-held-by-a-project-only-a-seed-held", new History(102143UL, true,
        [
            new TakeBackupStep(24, "A", "b24"),
            new CreateProjectStep(48, "B", "p48", "web"),
            new TakeBackupStep(49, "B", "b49"),
            new CreateLabelStep(50, "B", "l50", "after 50"),
            new ExportSeedStep(51, "B", "e51"),
            new SeedSiteStep(52, "e51", "A", true, null),
            new CompleteRestoreStep(54, "A"),
            new PutBackStep(68, "b49"),
            new ClockChangeStep(69, "B", "Suspend", 3600L, false, 0L),
            new SetProjectPolicyStep(72, "A", "p48", false, null),
            new ClockChangeStep(73, null, "Elapse", 300L, false, 0L),
            new ConfigurePeerStep(76, "B", "A", PeerAction.Deregister),
            new RegisterPeerStep(81, "B", "A", "None"),
            new RestoreBackupStep(87, "b24", true, false, false, true, null),
            new ConvergeStep(88),
            new TakeBackupStep(129, "A", "b129"),
            new RestoreBackupStep(134, "b129", true, true, true, false, null),
            new ConvergeStep(138),
            new ClockChangeStep(139, null, "Elapse", 90000L, false, 0L),
        ]) { Unregistered = true }),

        // K-4, the product engineer's open case after seed 102,163: can a refusal as deregistered land on a row that holds the
        // peer deregistered, which registering again would replace without its fence? Not through the contract's steps: a site
        // fenced by the refusal refuses both the deregistration and the registration as read-only (steps 6 and 7), and a site
        // that holds its peer deregistered does not call it (step 10's pull is unreachable), so it is never refused by it.
        ("k4-fenced-site-neither-deregisters-nor-registers-its-peer", new History(7101UL, false,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new ConfigurePeerStep(4, "B", "A", PeerAction.Deregister),
            new PullStep(5, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ConfigurePeerStep(6, "A", "B", PeerAction.Deregister),
            new RegisterPeerStep(7, "A", "B", "None"),
            new ConvergeStep(8),
            new ConfigurePeerStep(9, "A", "B", PeerAction.Deregister),
            new PullStep(10, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(11),
        ])),

        // Decision 104 (1), C-143, seed 102,571 reduced (an unregistered world): A writes a page, B is seeded from A (the seed's
        // cursor of A's stream names the page's last change), and A is put back to before the page and writes other changes
        // under the same incarnation. B is restored rejoining and left replaying; A is restored and opens degraded (B in
        // maintenance). A#2 holds no row of B, so it cannot know B#3 as B's current incarnation: asked from the seed's change,
        // it serves nothing and says it holds another. B#3's mark of A's stream falls to what B#3 has received, the
        // restore completes and opens, and at the convergence point A#2, holding B's row, finds it has gone back and is rebuilt
        // from a seed of B. A registers B (167, so that B#3 may pull); B#3's first completion takes the mark A#2 reports, 10 of
        // A's earlier stream (170); the next pull is told A#2 holds another change there, and the mark falls to the 9 B#3 has
        // received (171), so the completion opens B#3 (172). Seeded fault D104a.
        ("s102571-mark-falls-on-the-peer-holding-another", new History(102571UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new TakeBackupStep(12, "A", "b12"),
            new CreatePageStep(13, "A", "g13", "r13", "p2", null, "put back 13"),
            new ExportSeedStep(14, "A", "e14"),
            new SeedSiteStep(15, "e14", "B", false, null),
            new PutBackStep(16, "b12"),
            new CreateLabelStep(17, "A", "l17", "after 17"),
            new CreatePageStep(18, "A", "g18", "r18", "p2", null, "put back 18"),
            new TakeBackupStep(49, "B", "b49"),
            new RestoreBackupStep(50, "b49", true, false, true, false, null),
            new TakeBackupStep(129, "A", "b129"),
            new RestoreBackupStep(133, "b129", true, false, true, true, null),
            new ConfigurePeerStep(167, "A", "B", PeerAction.Register),
            new PullStep(169, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(170, "B"),
            new PullStep(171, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(172, "B"),
            new ConvergeStep(173),
        ]) { Unregistered = true }),

        // Seed 103,091 reduced (the ruling on it; I-6, I-8): A#2 goes back after B received its label; B#3 adopts #34 and is left
        // replaying beside it, and the convergence point restores B again degraded (B#4, #39), which loses the contest to #34 on
        // the word of A's first instance, while #34's instance is stopped. B has no current instance: restored again, the restore
        // stops at pruned history (the seed A#3 holds none of B's earlier streams) and is seeded from A#3; B's seed then reports
        // to A#3 as B's current incarnation, and A#3 takes A#2's two adoption changes (A/#20, 1 and 2) at the fence.
        ("s103091-restored-again-without-a-current-instance", new History(103091UL, true,
        [
            new ExportSeedStep(28, "A", "e28"),
            new ConvergeStep(69),
            new TakeBackupStep(74, "A", "b74"),
            new RestoreBackupStep(78, "b74", true, false, false, false, null),
            new SettleStep(102, 20),
            new TakeBackupStep(104, "A", "b104"),
            new CreateLabelStep(105, "A", "l105", "after 105"),
            new PullStep(108, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(110, "b104"),
            new PullStep(113, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new SeedSiteStep(117, "e28", "B", true, null),
            new TakeBackupStep(122, "B", "b122"),
            new RestoreBackupStep(131, "b122", true, true, true, false, null),
            new ConvergeStep(135),
        ])),

        // Seed 103,109 reduced (the ruling on it; K-1, I-10, D-10): A pruned its log after B received A/#1 9 (an embedding space),
        // then wrote a page (A/#1 10 and 11), which B revised; A is restored from before them with its first instance left
        // running, and B is put back and goes back. A is restored again (A#3) and B seeded from it (B#2), backed up before the
        // settle at which both buffer B's revision for the page. B#3, restored from that backup and rejoining, buffers it too. A's
        // first instance holds the page but only past the gap at 9, and B's instances that hold 9 are stopped: nothing can serve
        // it, so it is lost history (D-10), and the excuse holds the restore. Decision 106 (C-148): A#3 holds the revision waiting
        // too, and a restore from a backup does not open over it. Until decision 106 the instance held was a second seed of B from
        // A#3 at the convergence point, which now opens.
        ("s103109-restore-held-by-a-dependency-past-a-gap", new History(103109UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "A", "b4"),
            new CreateEmbeddingSpaceStep(9, "A", "s9", ModelBackend.Builtin, "model-0", 8),
            new SettleStep(23, 20),
            new ClockChangeStep(24, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(28, "B", SiteJob.ChangeLogPruning),
            new RunJobStep(29, "A", SiteJob.ChangeLogPruning),
            new CreatePageStep(62, "A", "g62", "r62", "p2", null, "shape 62"),
            new SettleStep(64, 20),
            new AddRevisionStep(68, "B", "r68", "g62", "r62", [], false, "kept 68"),
            new RestoreBackupStep(83, "b4", true, false, false, true, null),
            new TakeBackupStep(97, "B", "b97"),
            new CreateLabelStep(98, "B", "l98", "after 98"),
            new SettleStep(100, 20),
            new PutBackStep(101, "b97"),
            new SettleStep(102, 20),
            new RestoreBackupStep(103, "b4", true, false, true, true, null),
            new ExportSeedStep(104, "A", "e104"),
            new SeedSiteStep(105, "e104", "B", false, null),
            new TakeBackupStep(106, "B", "b106"),
            new SettleStep(107, 20),
            new RestoreBackupStep(108, "b106", true, true, true, false, null),
            new ConvergeStep(180),
        ])),

        // Seed 103,109's stub finding reduced (K-1): A expunges B's conversation and message after B received A/#1 9; A is restored
        // from before the purge with its first instance left running, and B goes back. A#3 holds the conversation and message as
        // stubs, and the purge only A's first instance holds, past its gap at 9: a stub whose purge is held only past a gap.
        ("s103109-stub-whose-purge-is-past-a-gap", new History(103109UL, false,
        [
            new SettleStep(3, 20),
            new TakeBackupStep(4, "A", "b4"),
            new CreateEmbeddingSpaceStep(9, "A", "s9", ModelBackend.Builtin, "model-0", 8),
            new SettleStep(23, 20),
            new ClockChangeStep(24, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(28, "B", SiteJob.ChangeLogPruning),
            new RunJobStep(29, "A", SiteJob.ChangeLogPruning),
            new CreatePrincipalStep(50, "B", "u50", "LocalUser", "Member 50", null),
            new CreateConversationStep(54, "B", "c54", ConversationKind.General, "u50"),
            new AddMessageStep(55, "B", "x55", "c54", MessageRole.User, "dated 55", [], [], null, "u50"),
            new SettleStep(56, 20),
            new ExpungeConversationsOfStep(57, "A", "u50", null, 9, null),
            new RestoreBackupStep(83, "b4", true, false, false, true, null),
            new TakeBackupStep(97, "B", "b97"),
            new CreateLabelStep(98, "B", "l98", "after 98"),
            new SettleStep(100, 20),
            new PutBackStep(101, "b97"),
            new ConvergeStep(180),
        ])),

        // Seed 101,109 reduced, as it was found (decision 106, C-145): A#2 is put back where the history above restores A, goes back,
        // and is replaced by a seed from B (A#3). A#3 replays the page from B and buffers it for the project no running instance
        // holds a change of, as B does; until decision 106 it was left replaying. Now it opens (55) and reports the page as lost
        // history at once, B not; past D-10's bound (56) B reports it too, and both keep it in the buffer.
        ("s101109-seed-opens-over-lost-history", new History(101109UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new PullStep(5, "A", "B", "RandomOrder", [], 0, 125L, 1, false, null),
            new ClockChangeStep(23, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(28, "A", SiteJob.ChangeLogPruning),
            new TakeBackupStep(40, "A", "b40"),
            new RestoreBackupStep(45, "b40", true, true, true, false, null),
            new CompleteRestoreStep(47, "A"),
            new TakeBackupStep(49, "A", "b49"),
            new CreatePageStep(50, "A", "g50", "r50", "p2", null, "put back 50"),
            new PullStep(52, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(53, "b49"),
            new ConvergeStep(55),
            new ClockChangeStep(56, null, "Elapse", 90000L, false, 0L),
        ]) { Unregistered = true }),

        // Seed 103,109 reduced, as it was found (decision 106, C-145): B, put back, goes back, and is seeded from A#3 at the
        // convergence point; both come to hold B's revision waiting for a page held only past a gap. The second seed of B from A#3
        // pulls the revision again and was left replaying; now it opens and reports it at once, A#3 past the bound (181).
        ("s103109-seed-opens-over-a-dependency-past-a-gap", new History(103109UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "A", "b4"),
            new CreateEmbeddingSpaceStep(9, "A", "s9", ModelBackend.Builtin, "model-0", 8),
            new SettleStep(23, 20),
            new ClockChangeStep(24, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(28, "B", SiteJob.ChangeLogPruning),
            new RunJobStep(29, "A", SiteJob.ChangeLogPruning),
            new CreatePageStep(62, "A", "g62", "r62", "p2", null, "shape 62"),
            new SettleStep(64, 20),
            new AddRevisionStep(68, "B", "r68", "g62", "r62", [], false, "kept 68"),
            new RestoreBackupStep(83, "b4", true, false, false, true, null),
            new TakeBackupStep(97, "B", "b97"),
            new CreateLabelStep(98, "B", "l98", "after 98"),
            new SettleStep(100, 20),
            new PutBackStep(101, "b97"),
            new ConvergeStep(180),
            new ClockChangeStep(181, null, "Elapse", 90000L, false, 0L),
        ])),

        // Decision 106, C-145, C-146 and C-147: A writes a page that B alone receives, and is restored from before it (A#2, degraded,
        // B out of reach). B updates the page and writes a project; A#2 buffers the update for the page. B is stopped and seeded
        // from A#2 (B#2). Completed before its replay (15), and again when it has received the update and not yet the project its
        // mark asks for (17), it stays in replay; with the stream received to its mark it opens (19), not degraded, and reports the
        // update as lost history at once, A#2 not yet. B's first instance then runs again: A#2 applies the page from it and then
        // the update, and B#2 the same from A#2; nothing waits and no report is left.
        ("d106-seed-opens-and-the-dependency-arrives", new History(106001UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "lost with the first instance"),
            new PullStep(5, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new LinkStep(6, "A", "B", false),
            new RestoreBackupStep(7, "b3", true, false, true, true, null),
            new UpdatePageStep(8, "B", "g4", "waits", null, null),
            new CreateProjectStep(9, "B", "p9", "after"),
            new LinkStep(10, "A", "B", true),
            new PullStep(11, "A", "B", "Through", ["c9.0"], 0, 0L, null, false, null),
            new StopInstanceStep(12, "B"),
            new ExportSeedStep(13, "A", "e13"),
            new SeedSiteStep(14, "e13", "B", true, null),
            new CompleteRestoreStep(15, "B"),
            new PullStep(16, "B", "A", "Through", ["c8.0"], 0, 0L, null, false, null),
            new CompleteRestoreStep(17, "B"),
            new PullStep(18, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(19, "B"),
            new PullStep(20, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new StartInstanceStep(21, "B#1"),
            new PullStep(22, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new PullStep(23, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(24),
        ])),

        // Decision 106, C-147: as above, but B's second change is another update of the page, written with its clock two hours ahead.
        // A#2 holds the first update for the page and the second for skew, and so names the first alone. At B#2, whose clock is as
        // B's was, both wait for the page. It stays in replay (17) and reports nothing. The convergence point accepts the skew at
        // A#2, where the second update then waits for the page too: A#2 names both, and B#2 opens (18).
        ("d106-seed-held-by-a-change-its-exporter-does-not-name", new History(106002UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "lost with the first instance"),
            new PullStep(5, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new LinkStep(6, "A", "B", false),
            new RestoreBackupStep(7, "b3", true, false, true, true, null),
            new UpdatePageStep(8, "B", "g4", "waits", null, null),
            new ClockChangeStep(9, "B", "Elapse", 7200L, false, 0L),
            new UpdatePageStep(10, "B", "g4", "waits too", null, null),
            new LinkStep(11, "A", "B", true),
            new PullStep(12, "A", "B", "Through", ["c10.0"], 0, 0L, null, false, null),
            new StopInstanceStep(13, "B"),
            new ExportSeedStep(14, "A", "e14"),
            new SeedSiteStep(15, "e14", "B", true, null),
            new PullStep(16, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(17, "B"),
            new ConvergeStep(18),
        ])),

        // Decision 106, C-147 (I-10): A has two restored instances. A#2, its clock two hours ahead as B's is, holds both of B's updates
        // for the lost page; A#3, restored from A#2's backup with its clock right, holds the first for the page and the second for
        // skew. B is seeded from A#3 (B#2), whose current incarnation names the first alone. A#2 then answers B#2 and names both, but
        // is an older instance and its word does not count: B#2 stays in replay (25) until A#3 names both (26).
        ("d106-older-instance-of-the-exporter-names-the-change", new History(106003UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "lost with the first instance"),
            new PullStep(5, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new LinkStep(6, "A", "B", false),
            new RestoreBackupStep(7, "b3", true, false, true, true, null),
            new TakeBackupStep(8, "A", "b8"),
            new UpdatePageStep(9, "B", "g4", "waits", null, null),
            new ClockChangeStep(10, null, "Elapse", 7200L, false, 0L),
            new UpdatePageStep(11, "B", "g4", "waits too", null, null),
            new LinkStep(12, "A#2", "B", true),
            new PullStep(13, "A#2", "B", "Through", ["c11.0"], 0, 0L, null, false, null),
            new LinkStep(14, "A#2", "B", false),
            new RestoreBackupStep(15, "b8", true, false, false, true, -7200L),
            new LinkStep(16, "A#3", "B", true),
            new PullStep(17, "A#3", "B", "Through", ["c11.0"], 0, 0L, null, false, null),
            new StopInstanceStep(18, "B"),
            new ExportSeedStep(19, "A", "e19"),
            new SeedSiteStep(20, "e19", "B", true, null),
            new PullStep(21, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(22, "B"),
            new LinkStep(23, "A#2", "B", true),
            new PullStep(24, "B", "A#2", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(25, "B"),
            new ConvergeStep(26),
        ])),

        // Seed 100,246 reduced (ruling F-8; I-6): A is restored and put back; B is backed up and restored, its replay from A
        // partial; A is backed up and restored again, both restores left replaying. At the convergence point B is restored again
        // beside A#4 (RestoreAgainBesideGoneBack); the new instance is fenced as retired at once, since A#4 holds as B's current
        // the incarnation of B#2, now stopped. That is ruling F-8's state, left as it is; before the correction the convergence
        // point restored B again and again (no current instance), each new instance retired in the same way, and A#4 was left
        // replaying without the excuse.
        ("s100246-no-current-instance-left-to-f8", new History(100246UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateChunkingConfigurationStep(7, "A", "k7", 0),
            new TakeBackupStep(50, "A", "b50"),
            new CreateProjectStep(51, "A", "p51", "docs"),
            new SettleStep(54, 20),
            new RestoreBackupStep(55, "b50", true, true, true, false, null),
            new ConvergeStep(77),
            new PutBackStep(91, "b50"),
            new CreatePageStep(95, "B", "g95", "r95", "p2", null, "shape 95"),
            new SettleStep(96, 20),
            new TakeBackupStep(97, "B", "b97"),
            new LinkStep(98, "A", "B", false),
            new PublishGenerationStep(99, "A", "n99", "r95", "g95", 1, 1, "k7", ["chunk why"]),
            new ClockChangeStep(100, null, "Elapse", 1L, false, 0L),
            new PublishGenerationStep(101, "B", "n101", "r95", "g95", 1, 1, "k7", ["chunk ex"]),
            new LinkStep(102, "A", "B", true),
            new SettleStep(103, 20),
            new RestoreBackupStep(106, "b97", true, true, true, false, null),
            new PullStep(107, "B", "A", "InOrder", ["c104.0", "c101.0"], 0, 0L, null, false, null),
            new TakeBackupStep(114, "A", "b114"),
            new CreateProjectStep(115, "A", "p115", "ops-2"),
            new SettleStep(118, 20),
            new RestoreBackupStep(119, "b114", true, true, true, false, null),
            new SetBuildStep(124, "A", "Current"),
            new ConvergeStep(125),
        ])),

        // Seed 101,245 reduced (ruling F-8; I-6): the same state reached through a deregistration and pruned history: A and B are
        // each restored, A's restore replaying in part. Before the correction the convergence point restored B again (three
        // times in the full seed), and A's newest instance was left holding B's change buffered for skew at rest.
        ("s101245-no-current-instance-left-to-f8-skew", new History(101245UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new ConfigurePeerStep(9, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(12, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(14, "A", SiteJob.ChangeLogPruning),
            new TakeBackupStep(66, "B", "b66"),
            new CreatePageStep(75, "B", "g75", "r75", "p2", null, "derived 75"),
            new ConvergeStep(85),
            new ClockChangeStep(89, "B", "Elapse", 3600L, false, 0L),
            new ExpungeStep(90, "B", ["r49"]),
            new PutBackStep(91, "b66"),
            new CreateEmbeddingSpaceStep(95, "B", "s95", ModelBackend.Builtin, "model-1", 8),
            new SettleStep(98, 20),
            new AddRevisionStep(99, "A#3", "r99", "g75", "r75", [], false, "edit 99"),
            new TakeBackupStep(100, "A", "b100"),
            new CreateProjectStep(101, "A", "p101", "ops-2"),
            new SettleStep(104, 20),
            new RestoreBackupStep(105, "b100", true, true, true, false, null),
            new PullStep(106, "A", "B", "InOrder", ["c103.0", "c101.0"], 0, 0L, 1, false, null),
            new TakeBackupStep(120, "B", "b120"),
            new RestoreBackupStep(125, "b120", true, true, true, false, null),
            new ConvergeStep(136),
        ])),

        // Seed 103,213 reduced (T-8; the model's correction): B's clock 60 s ahead carries A's HLC; A#2 is loaded from a backup
        // while that HLC is ahead of its wall clock, so the load names B; at the convergence point A#2's wall clock is set back and
        // its enabling adopts afresh, a stamp of its own that raises only the logical counter: the alert still names B.
        ("s103213-enable-adopting-afresh-keeps-the-name", new History(103213UL, false,
        [
            new ClockChangeStep(39, "B", "Restart", 60L, false, 0L),
            new ClockChangeStep(52, null, "Elapse", 7862400L, false, 0L),
            new CreateProjectStep(63, "A", "p63", "ops-2"),
            new SettleStep(64, 20),
            new CreatePageStep(65, "B", "g65", "r65", "p63", null, "late 65"),
            new SettleStep(66, 20),
            new TakeBackupStep(73, "A", "b73"),
            new RestoreBackupStep(81, "b73", false, true, true, false, null),
            new CompleteRestoreStep(83, "A"),
            new RestoreBackupStep(85, "b73", true, false, false, false, null),
            new ClockChangeStep(132, "B", "Set", 172800L, false, 0L),
            new ConvergeStep(157),
        ])),

        // Seeds 103,347 (reduced) and 103,300 (K-4, I-7): B deregisters A and prunes its log; B is restored twice from one backup,
        // the second restore left beside the first. At the convergence point the newest-numbered instance, B#3, is fenced as
        // retired, and B#2, the instance that answers and is not fenced, meets pruned history. The convergence point seeds B as it
        // seeds a site whose newest instance meets it; before the correction it looked at B#3 alone and left B#2 unseeded, and the
        // sites differed after settling.
        ("s103347-pruned-history-at-the-current-not-the-newest", new History(103347UL, true,
        [
            new ConfigurePeerStep(4, "B", "A", PeerAction.Deregister),
            new ClockChangeStep(7, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(9, "B", SiteJob.ChangeLogPruning),
            new TakeBackupStep(23, "B", "b23"),
            new RestoreBackupStep(35, "b23", true, true, true, true, null),
            new RestoreBackupStep(40, "b23", true, true, false, true, null),
            new ConvergeStep(65),
        ])),

        // Decision 104 (2), C-144, seed 102,547 reduced (an unregistered world): A is put back beside its restored instance, so
        // A#1 runs on, fenced, and holds no row of B (B's creation was pruned before A#1 could pull it). B#2 is backed up and
        // writes a page that only A#1 pulls (the link to A#2 down); B is restored from that backup degraded (B#3), fence 2 of
        // B#2's stream. A#1 cannot learn the incarnation retired (I-5), so its fence never rises; once A's current incarnation
        // has reported, B#3 raises StreamParted naming A, B#2's stream and the first sequence above the fence, and admits
        // nothing above it. The two changes are named reported, not owed. Seeded fault D104c.
        // Steps 63 and 64 were one enabling, which K-2 refuses at a restore that has adopted and waits; the simulator replayed it all the same. The replay is a pull and a completion now.
        ("s102547-parted-above-the-fence-at-an-older-instance", new History(102547UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new TakeBackupStep(29, "A", "b29"),
            new RestoreBackupStep(36, "b29", true, true, true, true, null),
            new PullStep(63, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(64, "A"),
            new PullStep(65, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(67, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(71, "B", SiteJob.ChangeLogPruning),
            new PutBackStep(77, "b29"),
            new ConvergeStep(78),
            new TakeBackupStep(79, "B", "b79"),
            new RestoreBackupStep(84, "b79", true, true, true, true, null),
            new CompleteRestoreStep(86, "B"),
            new LinkStep(128, "A", "B", false),
            new TakeBackupStep(141, "B", "b141"),
            new CreatePageStep(143, "B", "g143", "r143", "p2", null, "after the backup 143"),
            new SettleStep(144, 20),
            new RestoreBackupStep(145, "b141", true, false, true, true, null),
            new ConvergeStep(165),
        ]) { Unregistered = true }),

        // Seed 104,136's shape built by hand (the lead's ruling on it; decision 100 (3)): A#2, restored beside A#1, writes a page (9)
        // that A#1 and B take, is put back to before it (11), and writes two others over its coordinates (12, 13); it goes back, and so
        // does B (18). A#2 is backed up and restored in its place (21). At the convergence point A#1 alone still answers with the first
        // page, both newest instances hold another at its coordinates, and nobody asks for it: lost, as A#2's GoneBack reports.
        ("s104136-written-before-going-back-held-at-the-writers-site", new History(104136UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "A", "b4"),
            new RestoreBackupStep(5, "b4", true, false, false, false, null),
            new SettleStep(6, 20),
            new CompleteRestoreStep(7, "A"),
            new TakeBackupStep(8, "A", "b7"),
            new CreatePageStep(9, "A", "g8", "r8", "p2", null, "t8"),
            new SettleStep(10, 20),
            new PutBackStep(11, "b7"),
            new CreatePageStep(12, "A", "g11", "r11", "p2", null, "t11"),
            new CreatePageStep(13, "A", "g12", "r12", "p2", null, "t12"),
            new SettleStep(14, 20),
            new TakeBackupStep(15, "B", "b13"),
            new CreatePageStep(16, "B", "g14", "r14", "p2", null, "t14"),
            new SettleStep(17, 20),
            new PutBackStep(18, "b13"),
            new SettleStep(19, 20),
            new TakeBackupStep(20, "A", "b18"),
            new RestoreBackupStep(21, "b18", true, false, true, false, null),
            new ConvergeStep(22),
        ])),

        // Seeds 104,187 and 104,585, their shape built by hand (I-9, E11): a page of A's reaches B forged at the largest logical
        // counter, and A is seeded from B, whose seed holds that stamp: the adoption is refused (no counter is left), so A#2 has
        // adopted nothing. What such an instance shows of its peers is not compared (E11), and it differs: the model writes the
        // exporter's row before the adoption, the product in it (K-4). The convergence point registers nothing at it (9).
        ("s104187-registers-nothing-at-an-unadopted-site", new History(104187UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new CreatePageStep(4, "A", "g4", "r4", "p2", null, "t4"),
            new SettleStep(5, 20),
            new ForgeStep(6, "B", "c4.0", "MaximalCounter"),
            new ExportSeedStep(7, "B", "e7"),
            new SeedSiteStep(8, "e7", "A", false, null),
            new ConvergeStep(9),
        ])),

        // Seed 104,311's shape built by hand (I-10, I-6): B#2 is restored on a clock 50 seconds ahead, so it adopts above every later
        // restore; it is put back in place and goes back, and B#3, restored while A is stopped, is retired by B#2 once A answers. A
        // restored in its turn lacks the project only B#3 holds and may not ask it, B's current incarnation having gone
        // back. The convergence point replaces B#2, not the newest-numbered B#3, by a seed from A.
        ("s104311-current-gone-back-behind-a-retired-newest", new History(104311UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "B", "b4"),
            new RestoreBackupStep(5, "b4", true, false, true, false, 50L),
            new SettleStep(6, 20),
            new TakeBackupStep(7, "B", "b7"),
            new CreatePageStep(8, "B", "g8", "r8", "p2", null, "t8"),
            new SettleStep(9, 20),
            new PutBackStep(10, "b7"),
            new SettleStep(11, 20),
            new StopInstanceStep(12, "A"),
            new RestoreBackupStep(13, "b4", true, false, false, true, null),
            new StartInstanceStep(14, "A"),
            new SettleStep(15, 20),
            new TakeBackupStep(16, "A", "b16"),
            new CreateProjectStep(17, "A", "p17", "dev"),
            new SettleStep(18, 20),
            new RestoreBackupStep(19, "b16", true, false, true, false, null),
            new ConvergeStep(20),
        ])),

        // Seed 104,295 reduced (I-6, I-8, I-10): A's clock is set two days on and A is restored (A#2) and seeds B (B#2), whose
        // incarnations are therefore stamped two days ahead; B#2 is put back in place and goes back, and A is restored from its first
        // backup beside it. Every instance made after is retired. Until decision 146 the convergence point (174) seeded B again, which was only ever seeded and has no restore to repeat, from A#2.
        // A#2 had opened on the mark of an older instance. Its mark is pending since, and it waits for an incarnation that nothing brings back; A's newest instance is retired, so none of A can export a seed, and
        // B is left as it is (i6-only-ever-seeded-and-no-current-instance has the seed made again).
        ("s104295-only-ever-seeded-and-no-current-instance", new History(104295UL, false,
        [
            new SettleStep(3, 20),
            new TakeBackupStep(4, "A", "b4"),
            new ClockChangeStep(12, "A", "Set", 172800L, false, 0L),
            new TakeBackupStep(16, "A", "b16"),
            new RestoreBackupStep(21, "b16", true, true, true, false, null),
            new ExportSeedStep(68, "A", "e68"),
            new SeedSiteStep(69, "e68", "B", false, null),
            new TakeBackupStep(87, "B", "b87"),
            new CreateLabelStep(89, "B", "l89", "after 89"),
            new PullStep(90, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(91, "b87"),
            new RestoreBackupStep(95, "b4", true, false, false, true, null),
            new ConvergeStep(174),
        ])),

        // Seed 104,509 reduced (T-5): B is restored on a clock 120 seconds slow (97) and accepts its time on it. At the convergence
        // point (136) its clock is set to the true time, 120 seconds past what its guard measures, so it stops as a jumped clock, may
        // not accept the skew of what A wrote on a clock an hour ahead (122, 135), and stays so for the whole boot. It is rebooted.
        ("s104509-the-true-time-a-jumped-clock", new History(104509UL, true,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateEmbeddingSpaceStep(6, "A", "s6", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(7, "A", "f7", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s6"),
            new TakeBackupStep(47, "B", "b47"),
            new RestoreBackupStep(97, "b47", true, false, false, true, -120L),
            new ClockChangeStep(106, null, "Elapse", 7862400L, false, 0L),
            new CreatePageStep(110, "B", "g110", "r110", "p2", null, "shape 110"),
            new ClockChangeStep(118, "B", "Jump", 3600L, false, 0L),
            new ClockChangeStep(122, "A", "Reboot", 30L, true, 3600L),
            new SetProfileAccessStep(135, "A", "f7", false),
            new ConvergeStep(136),
        ])),

        // Seed 105,382 reduced (I-10): the isolated restore B#2 is enabled, and its incarnation becomes B's current one (14); it is put back
        // to before that (16), enabled again and has gone back, and B#3, the newest, is retired. A's restore (22) lacks what B#3 holds and
        // may not ask it before B's current incarnation reports, which nobody writes under: the convergence point (25) replaces B#2.
        ("s105382-gone-back-to-before-the-current-incarnation", new History(105382UL, true,
        [
            new TakeBackupStep(4, "B", "b4"),
            new RestoreBackupStep(5, "b4", false, false, true, true, null),
            new TakeBackupStep(6, "B", "b6"),
            new CreateLabelStep(7, "B", "l7", "isolated 7"),
            new ClockChangeStep(8, null, "Elapse", 10L, false, 0L),
            new RestoreBackupStep(9, "b4", true, false, false, true, null),
            new SettleStep(12, 20),
            new EnableReplicationStep(14, "B#2", false),
            new SettleStep(15, 20),
            new PutBackStep(16, "b6"),
            new EnableReplicationStep(17, "B#2", false),
            new TakeBackupStep(19, "A", "b18"),
            new CreateLabelStep(20, "A", "l19", "after 19"),
            new SettleStep(21, 20),
            new RestoreBackupStep(22, "b18", true, true, true, false, null),
            new ConvergeStep(25),
        ])),

        // Seed 105,038 reduced (ruling F-8): B is restored as B#2, whose incarnation becomes B's current one (9), and again in its place as
        // B#3 (16), out of reach of A's restore in maintenance (15), which then fences it. A's restore waits for an incarnation nobody
        // holds, and what B#1 wrote after its backup (7) is held only at B#3's own site: B#3 is not judged.
        ("s105038-the-newest-fenced-beside-a-restore-left-to-f8", new History(105038UL, false,
        [
            new TakeBackupStep(4, "B", "b4"),
            new CreateLabelStep(7, "B", "l7", "beside 7"),
            new RestoreBackupStep(9, "b4", true, false, false, true, null),
            new TakeBackupStep(12, "A", "b12"),
            new RestoreBackupStep(15, "b12", true, true, true, false, null),
            new RestoreBackupStep(16, "b4", true, false, true, true, null),
            new ConvergeStep(17),
        ])),

        // Seed 105,131 reduced (decision 124, N-2): a directory group and a directory user with one external identifier are one principal,
        // which stays a group (15, 16); a credential is set on it (81), and refused as invalid.
        ("s105131-a-credential-for-a-group", new History(105131UL, true,
        [
            new CreatePrincipalStep(15, "B", "u15", "DirectoryGroup", "Sam", "ext0"),
            new CreatePrincipalStep(16, "B", "u16", "DirectoryUser", "Pat", "ext0"),
            new SetCredentialStep(81, "B", "u16", null, null, false, null),
        ])),

        // P1A-1, P-10 and decision 123: one name, in two cases of its letters, given to two people at two sites apart, stands on both credentials
        // once they exchange (8); there a third person is refused it (10), with the password written beside it; the name a credential already
        // holds writes nothing (11), nor does a clearing where there is none (13); one of the two cleared, the name given back to it is refused,
        // since the other holds it (15); and the clearing reaches A, which keeps the other's name (16).
        ("p10-one-name-at-two-sites", new History(8101UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreatePrincipalStep(2, "A", "u2", "LocalUser", "Sam", null),
            new CreatePrincipalStep(3, "A", "u3", "LocalUser", "Pat", null),
            new CreatePrincipalStep(4, "A", "u4", "LocalUser", "Pat", null),
            new SettleStep(5, 20),
            new SetCredentialStep(6, "A", "u2", "pw6", null, null, null) { SignInName = "Sam.K" },
            new SetCredentialStep(7, "B", "u3", null, null, null, null) { SignInName = "SAM.K" },
            new SettleStep(8, 20),
            new SetCredentialStep(10, "A", "u4", "pw10", null, null, null) { SignInName = "sam.k" },
            new SetCredentialStep(11, "A", "u3", null, null, null, null) { SignInName = "sam.k" },
            new SetCredentialStep(12, "B", "u2", null, null, null, null) { SignInName = "" },
            new SetCredentialStep(13, "B", "u2", null, null, null, null) { SignInName = "" },
            new SetCredentialStep(15, "B", "u2", null, null, null, null) { SignInName = "sam.k" },
            new SettleStep(16, 20),
            new SetCredentialStep(17, "A", "u4", null, null, null, null) { SignInName = "a_b-1" },
            new ConvergeStep(18),
        ])),

        // P1A-1, decisions 115 and 123: a line given, padded and blank, a media type given and not, a file of no bytes and one whose bytes are more
        // than its characters, for a document's first and later version, a page's revision and an attachment; and two sites deriving one
        // generation from texts that differ in the form of one letter (G-3).
        ("d134-blank-media-type", new History(8103UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1L, false, 0L),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateDocumentStep(3, "A", "d3", "v3", "p2", "bytes 3") { MediaType = " " },
            new ConvergeStep(4),
        ])),
        ("fields-of-files-and-texts", new History(8102UL, true,
        [
            new ClockChangeStep(1, null, "Elapse", 1, false, 0),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new CreateDocumentStep(3, "A", "d3", "v3", "p2", "caf\u00e9 \ud834\udd1e") { Line = " as given ", MediaType = "Text/Plain; charset=utf-8" },
            new CreatePageStep(4, "A", "g4", "r4", "p2", null, "text 4"),
            new AddAttachmentStep(5, "A", "t5", "g4", ""),
            new AddAttachmentStep(6, "A", "t6", "g4", "caf\u00e9 \ud834\udd1e") { MediaType = "application/pdf" },
            new CreateChunkingConfigurationStep(7, "A", "k7", 0),
            new SetActiveConfigurationStep(8, "A", "k7"),
            new SettleStep(9, 20),
            new AddRevisionStep(10, "B", "r10", "d3", "v3", [], true, "") { Line = "\u00a0\t" },
            new AddRevisionStep(11, "B", "r11", "g4", "r4", [], true, "edit 11") { Line = "two\r\nlines" },
            new AddRevisionStep(12, "A", "r12", "g4", "r4", [], true, "edit 12") { Line = "" },
            new PublishGenerationStep(13, "A", "n13", "r4", "g4", 1, 1, "k7", ["caf\u00e9", ""]),
            new PublishGenerationStep(14, "B", "n14", "r4", "g4", 1, 1, "k7", ["cafe\u0301", ""]),
            new ConvergeStep(15),
            new ExpungeStep(16, "B", ["v3"]),
            new ConvergeStep(17),
        ])),

        // Seed 106,221 reduced (I-6, I-10): B#2, whose incarnation is B's current one, is put back and writes another change where A holds
        // the lost one (7 to 10), and does not know it. B#3, its restore, opens degraded while A is stopped (16) and has gone back by A's
        // next pull, of which A learns nothing (18). A's restore lacks what the older B#1 alone holds (13, 14) and waits for a report of B's
        // current incarnation (21): the convergence point (22) asks B#2, which is not B's newest, and B#2 is shown that it has gone back. Since decision 146 B#1 gives the restore no mark, so nothing
        // asks for what B#1 alone holds before it (i10-a-seed-of-an-older-instance-behind-a-newest-open-isolated does).
        ("s106221-the-current-instance-behind-a-newest-gone-back", new History(106221UL, true,
        [
            new TakeBackupStep(2, "B", "b1"),
            new RestoreBackupStep(3, "b1", true, false, false, false, null),
            new TakeBackupStep(6, "B", "b2"),
            new CreateLabelStep(7, "B", "lost", "lost"),
            new SettleStep(8, 20),
            new PutBackStep(9, "b2"),
            new CreateLabelStep(10, "B", "other", "other"),
            new TakeBackupStep(11, "B", "b3"),
            new TakeBackupStep(12, "A", "a1"),
            new CreateLabelStep(13, "A", "late", "late"),
            new PullStep(14, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
            new StopInstanceStep(15, "A"),
            new RestoreBackupStep(16, "b3", true, false, false, true, null),
            new StartInstanceStep(17, "A"),
            new PullStep(18, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new RestoreBackupStep(19, "a1", true, false, true, false, null),
            new PullStep(20, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(21, "A"),
            new ConvergeStep(22),
        ])),
        ("s106393-a-creation-replayed-over-later-writes", new History(106393UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePrincipalStep(2, "A", "u2", "LocalUser", "Sam", null),
            new CreateModelProfileStep(3, "A", "f3", "chat", ModelRole.Chat, ModelBackend.Builtin, "model-0", null),
            new CreateChunkingConfigurationStep(4, "A", "k4", 0),
            new CreateChunkingConfigurationStep(5, "A", "k5", 1),
            new SetBuildStep(6, "B", "Unknown:Label.Create"),
            new CreateLabelStep(7, "A", "l7", "waits at B"),
            new SetCredentialStep(8, "A", "u2", null, null, null, null) { SignInName = "sam.k" },
            new SetCredentialStep(9, "A", "u2", "pw9", false, true, true) { SignInName = "pat" },
            new SetProfileAccessStep(10, "A", "f3", true),
            new SetProfileAccessStep(11, "A", "f3", false),
            new SetActiveConfigurationStep(12, "A", "k4"),
            new SetActiveConfigurationStep(13, "A", "k5"),
            new SetProjectPolicyStep(14, "A", "p1", true, "f3"),
            new SetProjectPolicyStep(15, "A", "p1", false, ""),
            new SettleStep(16, 20),
            new ExportSeedStep(17, "B", "e17"),
            new SeedSiteStep(18, "e17", "A", true, null),
            new PullStep(19, "A", "B", "Everything", [], 0, 0L, null, false, null),
        ])),
        ("s106242-the-rule-version-an-older-instance-reports", new History(106242UL, true,
        [
            new TakeBackupStep(3, "B", "b3"),
            new TakeBackupStep(4, "A", "b4"),
            new RestoreBackupStep(5, "b4", true, false, false, false, null),
            new PullStep(6, "A#1", "B", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(7, "b3"),
            new PullStep(8, "A#1", "B", "Everything", [], 0, 0L, null, false, null),
        ])),
        ("s106516-a-purge-released-after-the-change-it-names", new History(106516UL, true,
        [
            new CreateProjectStep(1, "B", "p1", "ops"),
            new SetBuildStep(3, "A", "Unknown:PageRevision.AddRevision"),
            new SetBuildStep(4, "B", "Removal:Page:2"),
            new CreatePageStep(5, "B", "g5", "r5", "p1", null, "purged"),
            new SettleStep(6, 20),
            new ExpungeStep(7, "B", ["g5"]),
            new SettleStep(8, 20),
            new SetBuildStep(9, "A", "Removal:Page:2"),
            new SettleStep(10, 20),
        ])),
        ("d5-released-at-one-handshake-the-revision-unknown-then-the-purge-skewed", new History(8104UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "first"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "A", "b4"),
            new AddRevisionStep(5, "A", "more", "g2", "r2", [], false, "more"),
            new PullStep(6, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new RestoreBackupStep(7, "b4", true, true, true, false, null),
            new SetBuildStep(8, "A", "Unknown:PageRevision.AddRevision"),
            new PullStep(9, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(10, "B", "Elapse", 600L, false, 0L),
            new ExpungeStep(11, "B", ["g2"]),
            new PullStep(12, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new SetBuildStep(13, "A", "Current"),
            new ClockChangeStep(14, "A", "Elapse", 600L, false, 0L),
            new PullStep(15, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new ConvergeStep(16),
        ])),
        ("d5-released-at-one-handshake-the-purge-unknown-then-the-revision-skewed", new History(8105UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "first"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "A", "b4"),
            new ClockChangeStep(5, "A", "Elapse", 600L, false, 0L),
            new AddRevisionStep(6, "A", "more", "g2", "r2", [], false, "more"),
            new PullStep(7, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(8, "A", "Jump", -600L, false, 0L),
            new RestoreBackupStep(9, "b4", true, true, true, false, null),
            new SetBuildStep(10, "A", "Unknown:Page.Purge"),
            new PullStep(11, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ExpungeStep(12, "B", ["g2"]),
            new PullStep(13, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new SetBuildStep(14, "A", "Current"),
            new ClockChangeStep(15, "A", "Elapse", 600L, false, 0L),
            new PullStep(16, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new ConvergeStep(17),
        ])),
        ("d139-a-purge-in-the-batch-behind-what-the-handshake-released", new History(8108UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(4, "B", "g4", "r4", "p1", null, "first"),
            new PullStep(5, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new AddRevisionStep(6, "A", "r6", "g4", "r4", [], false, "more"),
            new PullStep(7, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new RestoreBackupStep(8, "b3", true, true, true, false, null),
            new SetBuildStep(9, "A", "Unknown:Page.Create"),
            new PullStep(10, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ExpungeStep(11, "B", ["g4"]),
            new SetBuildStep(12, "A", "Current"),
            new PullStep(13, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(14),
        ])),
        ("d5-a-change-waiting-beside-a-purge-released-with-what-it-waits-for", new History(8106UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreatePageStep(4, "B", "g4", "r4", "p1", null, "first"),
            new PullStep(5, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new AddRevisionStep(6, "A", "r6", "g4", "r4", [], false, "more"),
            new PullStep(7, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new RestoreBackupStep(8, "b3", true, true, true, false, null),
            new SetBuildStep(9, "A", "Unknown:Page.Create"),
            new PullStep(10, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(11, "B", "Elapse", 600L, false, 0L),
            new ExpungeStep(12, "B", ["g4"]),
            new PullStep(13, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new SetBuildStep(14, "A", "Current"),
            new ClockChangeStep(15, "A", "Elapse", 600L, false, 0L),
            new PullStep(16, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new SettleStep(17, 20),
        ])),
        ("d138-a-change-held-for-skew-tried-again-in-the-same-handshake", new History(8109UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new ClockChangeStep(4, "A", "Elapse", 170L, false, 0L),
            new CreateLabelStep(5, "A", "l5", "label 5"),
            new ClockChangeStep(6, "B", "Elapse", 120L, false, 0L),
            new CreateLabelStep(7, "B", "l7", "label 7"),
            new PullStep(8, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(9, "A", "Jump", -170L, false, 0L),
            new RestoreBackupStep(10, "b3", true, true, true, false, null),
            new PullStep(11, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(12, "A", "Elapse", 70L, false, 0L),
            new PullStep(13, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new SettleStep(14, 20),
        ])),
        // Decision 130 (R-2), made to show that the creation of a principal, a credential and a policy writes no register it is not given: each
        // written later at the other site; a credential made at both sites unseen; and creations that give nothing, which write nothing.
        ("d130-registers-a-creation-left-out", new History(8117UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePrincipalStep(2, "A", "u2", "LocalUser", "Sam", null),
            new CreatePrincipalStep(3, "A", "u3", "DirectoryUser", "Kim", "x-1"),
            new SetCredentialStep(4, "A", "u2", "pw4", null, null, null),
            new SetProjectPolicyStep(5, "A", "p1", null, ""),
            new SettleStep(6, 20),
            new ClockChangeStep(7, null, "Elapse", 3600L, false, 0L),
            new UpdatePrincipalStep(8, "B", "u3", null, true),
            new SetCredentialStep(9, "B", "u2", null, false, null, null) { SignInName = "sam" },
            new SetProjectPolicyStep(10, "B", "p1", true, null),
            new ConvergeStep(11),
        ])),
        ("d130-one-credential-made-at-two-sites", new History(8118UL, true,
        [
            new CreatePrincipalStep(1, "A", "u1", "LocalUser", "Sam", null),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new SettleStep(3, 20),
            new SetCredentialStep(4, "A", "u1", "pw4", false, null, null),
            new SetProjectPolicyStep(5, "A", "p2", true, null),
            new ClockChangeStep(6, null, "Elapse", 60L, false, 0L),
            new SetCredentialStep(7, "B", "u1", "pw7", null, null, null),
            new SetProjectPolicyStep(8, "B", "p2", null, ""),
            new ConvergeStep(9),
        ])),
        ("d130-a-creation-that-gives-nothing", new History(8119UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePrincipalStep(2, "A", "u2", "LocalUser", "Sam", null),
            new SetCredentialStep(3, "A", "u2", null, null, null, null),
            new SetCredentialStep(4, "A", "u2", null, null, null, null) { SignInName = "" },
            new SetProjectPolicyStep(5, "A", "p1", null, null),
            new SetCredentialStep(6, "A", "u2", "pw6", null, null, null),
            new SetProjectPolicyStep(7, "A", "p1", true, null),
            new SetCredentialStep(8, "A", "u2", null, null, null, null),
            new SetProjectPolicyStep(9, "A", "p1", null, null),
            new ConvergeStep(10),
        ])),
        // Decision 129 (G-8): a seed whose chunks of one generation are another text than its row records, beside one that is whole.
        ("d129-a-seed-with-a-chunk-set-at-fault", new History(8120UL, false,
        [
            .. DerivedSetup(true),
            new CreatePageStep(12, "A", "g12", "r12", "p1", null, "another page"),
            new PublishGenerationStep(13, "A", "n1", "r1", "g1", 1, 1, "k1", ["one", "two"]),
            new PublishEmbeddingsStep(14, "A", "r1", "g1", "n1", "s1", false, 0),
            new PublishGenerationStep(15, "A", "n2", "r12", "g12", 1, 1, "k1", ["whole"]),
            new ExportSeedStep(16, "A", "e16"),
            new ForgeSeedStep(17, "e16", "n1", ["one", "altered"]),
            new SeedSiteStep(18, "e16", "B", false, null),
            new ConvergeStep(19),
        ])),
        // Decision 131 (D-7): a publication and an embedding set whose purge scope names nothing, and with an identifier the values beside it do not
        // give; the last of a set whose generation B cannot read, so that the contradiction is judged before the wait.
        ("d131-changes-that-contradict-themselves", new History(8121UL, false,
        [
            .. DerivedSetup(true),
            new PublishGenerationStep(12, "A", "n1", "r1", "g1", 1, 1, "k1", ["text"]),
            new PublishEmbeddingsStep(13, "A", "r1", "g1", "n1", "s1", false, 0),
            new PullStep(14, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new ForgeStep(15, "B", "c12.0", "Scope"),
            new ForgeStep(16, "B", "c12.0", "Identifier"),
            new ForgeStep(17, "B", "c13.0", "Scope"),
            new ForgeStep(18, "B", "c13.0", "Identifier"),
            new SetBuildStep(19, "B", "Unknown:DerivationGeneration.PublishGeneration"),
            new PublishGenerationStep(20, "A", "n2", "r1", "g1", 2, 1, "k1", ["later text"]),
            new PublishEmbeddingsStep(21, "A", "r1", "g1", "n2", "s1", false, 0),
            new PullStep(22, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new ForgeStep(23, "B", "c21.0", "Scope"),
            new ConvergeStep(24),
        ])),
        // Decision 140 (2), P-9: B is asked by a caller whose minimum is above B's version. B answers it as any other, so it takes the time and the
        // acknowledgements of the request; the caller refuses the answer.
        ("d140-a-request-below-its-callers-minimum", new History(8122UL, true,
        [
            new CreateLabelStep(1, "B", "l1", "one"),
            new PullStep(2, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new SetBuildStep(3, "A", "Rules:2:2"),
            new ClockChangeStep(4, null, "Elapse", 3600L, false, 0L),
            new PullStep(5, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CreateLabelStep(6, "B", "l6", "six"),
            new ConvergeStep(7),
        ])),
        // Decisions 142 and 143, K-4: what ends the alert of a refusal and leaves the fence, each where no exchange ends it in the same step. First an answered
        // enabling that is refused at pruned history: B, restored isolated, is refused as deregistered, registered again, and enabled when A has pruned what it lacks.
        ("d142-the-alert-ended-by-an-enabling-refused-at-pruned-history", new History(8125UL, true,
        [
            new TakeBackupStep(1, "B", "b1"),
            new CreateLabelStep(2, "A", "l2", "pruned"),
            new SettleStep(3, 20),
            new ConfigurePeerStep(4, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(5, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(6, "A", SiteJob.ChangeLogPruning),
            new RestoreBackupStep(7, "b1", false, false, true, false, null),
            // K-4: B acknowledged A's 8 changes, the label the last, at the settling; the deregistration, the 9th, is pruned too.
            new RegisterPeerStep(8, "A", "B", "None") { PrunedChanges = 1 },
            new EnableReplicationStep(9, "B", false),
            new ConvergeStep(10),
        ])),
        // An answered completion: B's loaded rows hold the refusal, its load finds A out of reach, and A, put back to before it deregistered B, answers the
        // completion; it holds nothing that B lacks, so B opens with no exchange.
        ("d142-the-alert-ended-by-an-answered-completion", new History(8126UL, true,
        [
            new CreateLabelStep(1, "A", "l1", "one"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "a3"),
            new ConfigurePeerStep(4, "A", "B", PeerAction.Deregister),
            new PullStep(5, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(6, "B", "b6"),
            new PutBackStep(7, "a3"),
            new LinkStep(8, "A", "B", false),
            new RestoreBackupStep(9, "b6", true, false, true, false, null),
            new LinkStep(10, "A", "B", true),
            new CompleteRestoreStep(11, "B"),
            new ConvergeStep(12),
        ])),
        // The answered call of a load whose adoption is refused for the clock, whose logical counter a forged page has exhausted: two hours later a completion finds A out of
        // reach and adopts.
        ("d143-the-alert-ended-by-a-load-that-adopts-nothing", new History(8127UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new ClockChangeStep(3, "A", "Elapse", 61L, false, 0L),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "ahead"),
            new PullStep(5, "B", "A", "Through", ["c4.0"], 0, 0L, null, false, null),
            new ForgeStep(6, "B", "c4.0", "MaximalCounter"),
            new ClockChangeStep(7, null, "Elapse", 1L, false, 0L),
            new SettleStep(8, 20),
            new ConfigurePeerStep(9, "A", "B", PeerAction.Deregister),
            new PullStep(10, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(11, "B", "b11"),
            new RegisterPeerStep(12, "A", "B", "None"),
            new RestoreBackupStep(13, "b11", false, false, true, false, null),
            new LinkStep(14, "A", "B", false),
            new ClockChangeStep(15, null, "Elapse", 7200L, false, 0L),
            new CompleteRestoreStep(16, "B"),
            new ConvergeStep(17),
        ])),
        // K-4 (decision 82): a pull refused as deregistered ends the alert of an earlier refusal as not registered. What m84 was built for, which an
        // answered call now ends before its pull (decision 142 (8)).
        ("k4-a-refusal-as-deregistered-after-one-as-not-registered", new History(8134UL, true,
        [
            new PullStep(1, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new RegisterPeerStep(2, "A", "B", "None"),
            new ConfigurePeerStep(3, "A", "B", PeerAction.Deregister),
            new PullStep(4, "B", "A", "Everything", [], 0, 0L, null, false, null),
        ]) { Unregistered = true }),
        // K-4, I-7: a completion that the peer's answer stops at pruned history has had an answer at which the site may write, so it registers the peer its loaded rows lack before it stops.
        ("k4-a-completion-stopped-at-pruned-history-registers-its-peer", new History(8133UL, true,
        [
            new TakeBackupStep(1, "A", "b1"),
            new RegisterPeerStep(2, "A", "B", "None"),
            new RegisterPeerStep(3, "B", "A", "None"),
            new CreateLabelStep(4, "B", "l4", "pruned"),
            new SettleStep(5, 20),
            new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(7, 20),
            new RunJobStep(8, "B", SiteJob.ChangeLogPruning),
            new LinkStep(9, "A", "B", false),
            new RestoreBackupStep(10, "b1", true, false, true, false, null),
            new LinkStep(11, "A", "B", true),
            new CompleteRestoreStep(12, "A"),
            new ConvergeStep(13),
        ]) { Unregistered = true }),
        // I-6, K-4 (decision 143 (1)): a completion whose fresh adoption is refused for the clock. A's machine has rebooted two hours ahead, which its peer's clock
        // does not bear out. The restore replays, with the refusal. (Stopped before its replay, with opening degraded acknowledged: `KnownFindingTests`.)
        ("d143-a-completion-whose-fresh-adoption-is-refused", new History(8131UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, false, 60L),
            new SettleStep(5, 20),
            new StopInstanceStep(6, "B"),
            new RestoreBackupStep(7, "b3", true, false, false, false, null),
            new StartInstanceStep(8, "B"),
            new ClockChangeStep(9, "A", "Reboot", 0L, false, 7200L),
            new CompleteRestoreStep(10, "A"),
            new ConvergeStep(11),
        ])),
        // The stop as gone back, where the peer asked: B's last answer was a refusal as not registered. It is put back, and A, which has registered it since, asks it for what comes
        // after a label that B no longer holds.
        ("d143-the-alert-ended-by-the-stop-as-gone-back", new History(8128UL, true,
        [
            new RegisterPeerStep(1, "B", "A", "None"),
            new PullStep(2, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(3, "B", "b3"),
            new CreateLabelStep(4, "B", "l4", "lost at the put back"),
            new RegisterPeerStep(5, "A", "B", "None"),
            new PullStep(6, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(7, "b3"),
            new CreateLabelStep(8, "B", "l8", "another"),
            new PullStep(9, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(10),
        ]) { Unregistered = true }),
        // N-2, N-3, D-7 (decision 143 (8)), seed 108,057 reduced: of two creations of one space by two incarnations of A the one with the lowest HLC wins, also at B, whose seed
        // carried the later one. It was the model's fault: it kept no creation HLC for a row that a seed delivered.
        ("n3-a-creation-before-the-one-a-seed-carried", new History(108057UL, true,
        [
            new TakeBackupStep(1, "A", "b1"),
            new CreateEmbeddingSpaceStep(2, "A", "s2", ModelBackend.Builtin, "model-0", 8),
            new SettleStep(3, 20),
            new RestoreBackupStep(4, "b1", false, false, true, false, null),
            new CreateEmbeddingSpaceStep(5, "A", "s5", ModelBackend.Builtin, "model-0", 8),
            new ExportSeedStep(6, "A", "e6"),
            new EnableReplicationStep(7, "A", false),
            new SeedSiteStep(8, "e6", "B", false, null),
            new ConvergeStep(9),
        ])),
        // When a set that waits for its generation is judged (D-4, D-5): at its turn in the next exchange, and not when its source is superseded or
        // its space retired. B cannot read the publication, so the set waits.
        ("d5-a-waiting-set-whose-source-is-superseded", new History(8110UL, false,
        [
            .. DerivedSetup(true),
            new SetBuildStep(12, "B", "Unknown:DerivationGeneration.PublishGeneration"),
            new PublishGenerationStep(13, "A", "n1", "r1", "g1", 1, 1, "k1", ["text"]),
            new PublishEmbeddingsStep(14, "A", "r1", "g1", "n1", "s1", false, 0),
            new PullStep(15, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new AddRevisionStep(16, "A", "r2", "g1", "r1", [], false, "later"),
            new PullStep(17, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new PullStep(18, "B", "A", "Handshake", [], 0, 0L, null, false, null),
            new ConvergeStep(19),
        ])),
        ("d5-a-waiting-set-whose-space-is-retired", new History(8111UL, false,
        [
            .. DerivedSetup(true),
            new SetBuildStep(12, "B", "Unknown:DerivationGeneration.PublishGeneration"),
            new PublishGenerationStep(13, "A", "n1", "r1", "g1", 1, 1, "k1", ["text"]),
            new PublishEmbeddingsStep(14, "A", "r1", "g1", "n1", "s1", false, 0),
            new PullStep(15, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new SetEmbeddingRoleStep(16, "B", "s1", "f1", EmbeddingSpaceRole.Retired),
            new PullStep(17, "B", "A", "Handshake", [], 0, 0L, null, false, null),
            new ConvergeStep(18),
        ])),
        ("d5-a-waiting-set-and-the-later-revision-released-after-it", new History(8113UL, false,
        [
            .. DerivedSetup(true),
            new SetBuildStep(12, "B", "Unknown:DerivationGeneration.PublishGeneration+PageRevision.AddRevision"),
            new PublishGenerationStep(13, "A", "n1", "r1", "g1", 1, 1, "k1", ["text"]),
            new PublishEmbeddingsStep(14, "A", "r1", "g1", "n1", "s1", false, 0),
            new AddRevisionStep(15, "A", "r2", "g1", "r1", [], false, "later"),
            new PullStep(16, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new SetBuildStep(17, "B", "Unknown:DerivationGeneration.PublishGeneration"),
            new PullStep(18, "B", "A", "Handshake", [], 0, 0L, null, false, null),
            new ConvergeStep(19),
        ])),
        ("x4-a-waiting-set-between-two-released-purges", new History(8114UL, false,
        [
            .. DerivedSetup(true),
            new CreatePageStep(12, "A", "g12", "r12", "p1", null, "first"),
            new CreatePageStep(13, "A", "g13", "r13", "p1", null, "third"),
            new SettleStep(14, 20),
            new SetBuildStep(15, "B", "Unknown:DerivationGeneration.PublishGeneration+Page.Purge"),
            new ExpungeStep(16, "A", ["g12"]),
            new PublishGenerationStep(17, "A", "n1", "r1", "g1", 1, 1, "k1", ["text"]),
            new PublishEmbeddingsStep(18, "A", "r1", "g1", "n1", "s1", false, 0),
            new ExpungeStep(19, "A", ["g13"]),
            new PullStep(20, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new SetEmbeddingRoleStep(21, "B", "s1", "f1", EmbeddingSpaceRole.Retired),
            new SetBuildStep(22, "B", "Unknown:DerivationGeneration.PublishGeneration"),
            new PullStep(23, "B", "A", "Handshake", [], 0, 0L, null, false, null),
            new ConvergeStep(24),
        ])),
        ("x4-a-waiting-set-and-the-purge-of-its-page-released-after-it", new History(8115UL, false,
        [
            .. DerivedSetup(true),
            new SetBuildStep(12, "B", "Unknown:DerivationGeneration.PublishGeneration+Page.Purge"),
            new PublishGenerationStep(13, "A", "n1", "r1", "g1", 1, 1, "k1", ["text"]),
            new PublishEmbeddingsStep(14, "A", "r1", "g1", "n1", "s1", false, 0),
            new PullStep(15, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new ExpungeStep(16, "A", ["g1"]),
            new PullStep(17, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new SetEmbeddingRoleStep(18, "B", "s1", "f1", EmbeddingSpaceRole.Retired),
            new SetBuildStep(19, "B", "Current"),
            new PullStep(20, "B", "A", "Handshake", [], 0, 0L, null, false, null),
            new ConvergeStep(21),
        ])),
        ("d4-a-waiting-set-whose-generation-the-site-derives-again", new History(8116UL, false,
        [
            .. DerivedSetup(true),
            new PublishGenerationStep(12, "A", "n1", "r1", "g1", 1, 1, "k1", ["X"]),
            new SettleStep(13, 20),
            new PublishEmbeddingsStep(14, "B", "r1", "g1", "n1", "s1", false, 0),
            new LinkStep(15, "A", "B", false),
            new AddRevisionStep(16, "A", "r2", "g1", "r1", [], false, "at A"),
            new AddRevisionStep(17, "B", "r3", "g1", "r1", [], false, "at B"),
            new RunJobStep(18, "B", SiteJob.EmbeddingReconciler),
            new ClockChangeStep(19, null, "Elapse", 91 * 86400, false, 0),
            new RunJobStep(20, "A", SiteJob.ChunkCollection),
            new RunJobStep(21, "B", SiteJob.ChunkCollection),
            new ExpungeStep(22, "A", ["r2"]),
            new ExpungeStep(23, "B", ["r3"]),
            new LinkStep(24, "A", "B", true),
            new SettleStep(25, 20),
            new PublishGenerationStep(26, "A", "n26", "r1", "g1", 1, 1, "k1", ["X"]),
            new ConvergeStep(27),
        ])),

        // R-5: a second write of each kind of user history: a page's revision, a document's first and later version, a message, one redacted before
        // it was forged, an audit event, and the stub of a revision.
        ("r5-a-second-write-of-each-kind-of-history", new History(8112UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text 2"),
            new CreateDocumentStep(3, "A", "d3", "v3", "p1", "bytes 3"),
            new AddRevisionStep(4, "A", "v4", "d3", "v3", [], false, "bytes 4"),
            new CreateConversationStep(5, "A", "c5", ConversationKind.General, null),
            new AddMessageStep(6, "A", "x6", "c5", MessageRole.User, "message 6", [], [], null, null),
            new WriteAuditEventStep(7, "A", "e7", AuditClass.Activity, "viewed", null),
            new CreatePageStep(8, "A", "g8", "r8", "p1", null, "text 8"),
            new ExpungeStep(9, "A", ["g8"]),
            new SettleStep(11, 20),
            new ForgeStep(12, "B", "c2.1", "Second"),
            new ForgeStep(13, "B", "c3.1", "Second"),
            new ForgeStep(14, "B", "c4.0", "Second"),
            new ForgeStep(15, "B", "c6.0", "Second"),
            new ForgeStep(16, "B", "c7.0", "Second"),
            new ForgeStep(18, "A", "c8.1", "Second"),
            new ConvergeStep(19),
        ])),
        // X-7, X-5 (decision 144): a rejected second write of a message is a change of it, and an expunge of a source it names takes its text out in the log too.
        ("x7-a-second-write-of-a-message-whose-source-is-expunged", new History(8123UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text 2"),
            new CreateConversationStep(3, "A", "c3", ConversationKind.General, null),
            new AddMessageStep(4, "A", "x4", "c3", MessageRole.Assistant, "message 4", ["r2|g2"], [], null, null),
            new SettleStep(5, 20),
            new ForgeStep(6, "B", "c4.0", "Second"),
            new ExpungeStep(7, "B", ["g2"]),
            new ConvergeStep(8),
        ])),
        // R-5: a second write of a message of which only the redacted form was ever written. It has no text, so it is redacted whatever a site does: nothing of X-7 is shown here.
        ("r5-a-second-write-of-a-redacted-message", new History(8124UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text 2"),
            new CreateConversationStep(3, "A", "c3", ConversationKind.General, null),
            new ExpungeStep(4, "A", ["g2"]),
            new AddMessageStep(5, "A", "x5", "c3", MessageRole.Assistant, "message 5", ["r2|g2"], [], null, null),
            new SettleStep(6, 20),
            new ForgeStep(7, "B", "c5.0", "Second"),
            new ConvergeStep(8),
        ])),
        // X-5, X-7: two sources in turn. Retention purges the page the message cites, which blanks the quoted text of the second write and leaves its content; then the page it
        // drew on is expunged.
        ("x7-two-sources-of-a-second-write-purged-in-turn", new History(8129UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "drawn on"),
            new CreatePageStep(3, "A", "g3", "r3", "p1", null, "cited"),
            new CreateChunkingConfigurationStep(4, "A", "k4", 0),
            new PublishGenerationStep(5, "A", "n5", "r3", "g3", 1, 1, "k4", ["cited"]),
            new CreateConversationStep(6, "A", "c6", ConversationKind.General, null),
            new AddMessageStep(7, "A", "x7", "c6", MessageRole.Assistant, "message 7", ["r2|g2"], ["r3|g3|n5|0"], null, null),
            new SettleStep(8, 20),
            new ForgeStep(9, "B", "c7.0", "Second"),
            new DeleteStep(10, "B", "g3"),
            new SettleStep(11, 20),
            new ClockChangeStep(12, null, "Elapse", 91 * 86400, false, 0),
            new SettleStep(13, 20),
            new RunJobStep(14, "B", SiteJob.Retention),
            new ConvergeStep(15),
            new ExpungeStep(16, "B", ["g2"]),
            new ConvergeStep(17),
        ])),
        // X-7, X-2: a second write that arrives whole, from the copy A still holds, after the expunge has been applied at B.
        ("x7-a-second-write-that-arrives-after-the-expunge", new History(8130UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text 2"),
            new CreateConversationStep(3, "A", "c3", ConversationKind.General, null),
            new AddMessageStep(4, "A", "x4", "c3", MessageRole.Assistant, "message 4", ["r2|g2"], [], null, null),
            new SettleStep(5, 20),
            new ExpungeStep(6, "B", ["g2"]),
            new ForgeStep(7, "B", "c4.0", "Second"),
            new ConvergeStep(8),
        ])),
        // Decision 145 (1) (K-1, X-7, D-7): B is seeded while A holds the message whole, so B has its row and no copy of its creation; A expunges the page it drew on, and
        // only A's redacted copy is left to forge from. The second creation is rejected, redacts nothing and is owed no report.
        ("d145-a-redacted-second-creation-of-a-message-held-whole", new History(8135UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text 2"),
            new CreateConversationStep(3, "A", "c3", ConversationKind.General, null),
            new AddMessageStep(4, "A", "x4", "c3", MessageRole.Assistant, "message 4", ["r2|g2"], [], null, null),
            new ExportSeedStep(5, "A", "e5"),
            new SeedSiteStep(6, "e5", "B", false, null),
            new ExpungeStep(7, "A", ["g2"]),
            new ForgeStep(8, "B", "c4.0", "Other"),
            new ClockChangeStep(9, null, "Elapse", 8 * 86400, false, 0),
            new ConvergeStep(10),
        ])),
        // The same second creation with a place in a stream: A's log says it where A had logged a new title, which a later title makes of no account. B receives it without the
        // expunge, and prunes it with the rest once it is old: the hold of K-1 is of the creation that the message's row records.
        ("d145-a-redacted-second-creation-holds-no-pruning", new History(8136UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text 2"),
            new CreateConversationStep(3, "A", "c3", ConversationKind.General, null),
            new AddMessageStep(4, "A", "x4", "c3", MessageRole.Assistant, "message 4", ["r2|g2"], [], null, null),
            new ExportSeedStep(5, "A", "e5"),
            new SeedSiteStep(6, "e5", "B", false, null),
            new UpdateProjectStep(7, "A", "p1", null, "a title that does not last", null, null),
            new UpdateProjectStep(8, "A", "p1", null, "the title", null, null),
            new ExpungeStep(9, "A", ["g2"]),
            new ForgeInLogStep(10, "A", "c7.0", "c4.0"),
            new PullStep(11, "B", "A", "Through", ["c8.0"], 0, 0L, null, false, null),
            new ClockChangeStep(12, null, "Elapse", 91 * 86400, false, 0),
            new PullStep(13, "B", "A", "Handshake", [], 0, 0L, null, false, null),
            new RunJobStep(14, "B", SiteJob.ChangeLogPruning),
            new ConvergeStep(15),
        ])),
        // I-6, decision 143 (1): the same as d143-a-completion-whose-fresh-adoption-is-refused, of a restore stopped before its replay, with opening degraded acknowledged. It stands at
        // the replay from then on (from the known findings: the model showed the step it had before).
        ("d143-a-refused-fresh-adoption-of-a-restore-stopped-before-its-replay", new History(8132UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, false, 60L),
            new SettleStep(5, 20),
            new StopInstanceStep(6, "B"),
            new RestoreBackupStep(7, "b3", true, true, false, true, null),
            new StartInstanceStep(8, "B"),
            new ClockChangeStep(9, "A", "Reboot", 0L, false, 7200L),
            new CompleteRestoreStep(10, "A"),
        ])),
        // C-192 (I-5, I-6, I-7, I-10; decision 145 (10)): B#2, restored after A's backup, has written since; B#1 still runs. B#2 answers the completion that gives A's restore its
        // mark, and B#1 the next pull. The mark does not fall, and the restore opens only with what B#2 holds.
        ("d145-an-older-peer-instance-after-a-completion", new History(8137UL, false, OlderPeerAfterTheAnswer(false))),
        ("d145-an-older-peer-instance-after-an-enabling", new History(8138UL, false, OlderPeerAfterTheAnswer(true))),
        // Decision 145 (10) (I-5): the answer names an incarnation of A's own site that the backup does not know, adopted below the restore's own, so nothing is adopted afresh. A
        // completion and an enabling leave it, and the next exchange brings it.
        ("d145-the-sites-own-incarnation-in-the-answer-to-a-completion", new History(8140UL, false, OwnIncarnationInTheAnswer(false))),
        ("d145-the-sites-own-incarnation-in-the-answer-to-an-enabling", new History(8141UL, false, OwnIncarnationInTheAnswer(true))),
        // Decision 145 (10) (I-5, I-6): the same of the peer's incarnations where the completion is refused at its fresh adoption. B#2, restored since, answers it, and names A#2 as
        // well, which adopted a minute ahead of A#3. A#3's clock is wrong, so it adopts nothing afresh; it learns of B#2 all the same, and nothing of A#2.
        ("d145-the-peers-new-incarnation-learned-at-a-refused-fresh-adoption", new History(8142UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, false, 60L),
            new SettleStep(5, 20),
            new TakeBackupStep(6, "B", "b6"),
            new RestoreBackupStep(7, "b6", true, false, true, false, null),
            new StopInstanceStep(8, "B"),
            new RestoreBackupStep(9, "b3", true, false, false, false, null),
            new StartInstanceStep(10, "B"),
            new ClockChangeStep(11, "A", "Reboot", 0L, false, 7200L),
            new CompleteRestoreStep(12, "A"),
        ])),
        // Decision 145 (9) (X-5): A purges the page a message cites before B has the message. B is served it with the quoted text blank and without the purge, and calls it whole
        // until the purge comes.
        ("d145-a-quoted-text-blank-before-its-purge", new History(8139UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreatePageStep(2, "A", "g2", "r2", "p1", null, "drawn on"),
            new CreatePageStep(3, "A", "g3", "r3", "p1", null, "cited"),
            new CreateChunkingConfigurationStep(4, "A", "k4", 0),
            new PublishGenerationStep(5, "A", "n5", "r3", "g3", 1, 1, "k4", ["cited"]),
            new CreateConversationStep(6, "A", "c6", ConversationKind.General, null),
            new DeleteStep(7, "A", "g3"),
            new SettleStep(8, 20),
            new AddMessageStep(9, "A", "x9", "c6", MessageRole.Assistant, "message 9", ["r2|g2"], ["r3|g3|n5|0"], null, null),
            new ClockChangeStep(10, null, "Elapse", 91 * 86400, false, 0),
            new PullStep(11, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new RunJobStep(12, "A", SiteJob.Retention),
            new PullStep(13, "B", "A", "InOrder", ["c9.0"], 0, 0L, null, false, null),
            new PullStep(14, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(15),
        ])),
        // I-9, I-7, G-8, decision 146 (6) (c): B's restore wants a chunk set, and learns in its pull's handshake that A has pruned what it needs. The stop leaves the request for the set out, which
        // does not turn the completed handshake into a peer out of reach (from the known findings: the product said so; seeds 107,940, 108,064 and 108,353).
        ("d146-a-pull-that-stops-its-puller-while-it-wants-chunks", new History(8143UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreateChunkingConfigurationStep(2, "A", "k2", 0),
            new CreatePageStep(3, "A", "g3", "r3", "p1", null, "shape 3"),
            new PublishGenerationStep(4, "A", "n4", "r3", "g3", 1, 1, "k2", ["chunk ex"]),
            new AddRevisionStep(5, "A", "r5", "g3", "r3", [], true, "edit 5"),
            new SettleStep(6, 20),
            new ClockChangeStep(7, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(8, "B", SiteJob.ChunkCollection),
            new PublishGenerationStep(9, "B", "n9", "r3", "g3", 1, 1, "k2", ["chunk zed"]),
            new TakeBackupStep(10, "B", "b10"),
            new CreateLabelStep(11, "A", "l11", "after 11"),
            new ClockChangeStep(12, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(13, 20),
            new RunJobStep(14, "A", SiteJob.ChangeLogPruning),
            new LinkStep(15, "A", "B", false),
            new RestoreBackupStep(16, "b10", true, false, false, false, null),
            new LinkStep(17, "A", "B", true),
            new PullStep(18, "B", "A", "Everything", [], 0, 0L, null, false, null),
        ])),
        // C-193 (I-6, I-7; decision 146 (1)): A's backup knows nothing of B#2, restored since, which has written. The older B#1 gives the restore its mark, by the call of its load, or of its
        // enabling (8, 9), and a pull of B#1 reaches it (10). B#2's handshake shows whose mark it was (13): it is pending again, and a completion that reaches nobody opens nothing (15). B#2 gives the mark (17).
        ("d146-the-mark-of-an-older-instance-pending-again", new History(8144UL, false, MarkOfAnOlderInstance(false))),
        ("d146-the-mark-of-an-older-instance-pending-again-after-an-enabling", new History(8145UL, false, MarkOfAnOlderInstance(true))),
        // I-6, K-4 (decision 146 (1)): A, open isolated, knows B#2, which is out of reach. The older B#1 answers its enabling, which is no answer to it: A stays open isolated and records
        // nothing (9). With B#2 in reach the enabling goes on (11).
        ("d146-an-enabling-an-older-instance-alone-answers", new History(8146UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, false, null),
            new SettleStep(5, 20),
            new TakeBackupStep(6, "A", "b6"),
            new StopInstanceStep(7, "B"),
            new RestoreBackupStep(8, "b6", false, false, true, false, null),
            new EnableReplicationStep(9, "A", false),
            new StartInstanceStep(10, "B"),
            new EnableReplicationStep(11, "A", false),
            new ConvergeStep(12),
        ])),
        // I-7 (decision 146 (1)): B writes a page, and B#2 is restored from a backup that holds it. A's backup knows B#2 and lacks the page, which the older B#1 prunes 91 days later (11). With B#2 out
        // of reach, B#1 answers A's load (13), completion (14) and pull (15), and stops the restore at none of them. B#2 still serves the page.
        ("d146-what-an-older-instance-has-pruned-stops-no-restore", new History(8147UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new CreatePageStep(3, "B", "g3", "r3", "p1", null, "pruned by the older B"),
            new TakeBackupStep(4, "B", "b4"),
            new RestoreBackupStep(5, "b4", true, false, false, false, null),
            new PullStep(6, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new TakeBackupStep(7, "A", "b7"),
            new PullStep(8, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new PullStep(9, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new ClockChangeStep(10, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(11, "B#1", SiteJob.ChangeLogPruning),
            new StopInstanceStep(12, "B"),
            new RestoreBackupStep(13, "b7", true, true, true, false, null),
            new CompleteRestoreStep(14, "A"),
            new PullStep(15, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new StartInstanceStep(16, "B"),
            new CompleteRestoreStep(17, "A"),
            new PullStep(18, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(19, "A"),
            new ConvergeStep(20),
        ])),
        // C-194 (I-9, decision 147 (3)): B's restore hears in its pull's handshake that A has pruned what it lacks, and stops (13). The pull is completed, though the label of step 9 is left behind; the
        // next asks nobody and finds the peer out of reach (14).
        ("d147-a-pull-completed-at-the-stop-with-changes-left-behind", new History(8148UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "B", "b3"),
            new CreateLabelStep(4, "A", "l4", "pruned"),
            new SettleStep(5, 20),
            new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(7, 20),
            new RunJobStep(8, "A", SiteJob.ChangeLogPruning),
            new CreateLabelStep(9, "A", "l9", "left behind"),
            new StopInstanceStep(10, "A"),
            new RestoreBackupStep(11, "b3", true, true, true, false, null),
            new StartInstanceStep(12, "A"),
            new PullStep(13, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new PullStep(14, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(15),
        ])),
        // C-193 (I-6; decision 146 (1)): the same mark, given in the answer to a completion's call (13), after a load that nobody answered.
        ("d146-the-mark-of-an-older-instance-pending-again-after-a-completion", new History(8154UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new CreateLabelStep(4, "B", "l4", "what the mark asks for"),
            new TakeBackupStep(5, "B", "b5"),
            new RestoreBackupStep(6, "b5", true, false, false, false, 60L),
            new CreateProjectStep(7, "B", "p7", "since"),
            new StopInstanceStep(8, "B"),
            new StopInstanceStep(9, "B#1"),
            new RestoreBackupStep(10, "b3", true, true, true, false, null),
            new StartInstanceStep(11, "B#1"),
            new PullStep(12, "A", "B#1", "Handshake", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(13, "A"),
            new PullStep(14, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
            new StopInstanceStep(15, "B#1"),
            new StartInstanceStep(16, "B"),
            new PullStep(17, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new StopInstanceStep(18, "B"),
            new CompleteRestoreStep(19, "A"),
            new StartInstanceStep(20, "B"),
            new CompleteRestoreStep(21, "A"),
            new PullStep(22, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(23, "A"),
            new ConvergeStep(24),
        ])),
        // I-6 (decision 146 (1)): the mark is pending again (13), nobody answers the completion (15), and the restore opens degraded on the acknowledgement, with no mark.
        ("d146-a-degraded-opening-once-the-mark-is-pending-again", new History(8155UL, false,
        [
            .. DegradedOnAnOlderMark(),
            new PullStep(13, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new StopInstanceStep(14, "B"),
            new CompleteRestoreStep(15, "A"),
            new StartInstanceStep(16, "B"),
            new ConvergeStep(17),
        ])),
        // I-6 (decision 146 (1)): the completion finds a mark standing and so asks nobody; before its open check a handshake with B#2 shows whose mark it was. It has not found the peer out of reach, and
        // replays, the acknowledgement notwithstanding (15).
        ("d146-a-mark-pending-again-while-a-completion-is-under-way", new History(8156UL, false,
        [
            .. DegradedOnAnOlderMark(),
            new RaceStep(15, new CompleteRestoreStep(13, "A"), new PullStep(14, "A", "B", "Handshake", [], 0, 0L, null, false, null), 1, 21L),
            new ConvergeStep(16),
        ])),
        // I-7 (decision 146 (1)): the older B#1 gives a mark that asks for nothing of B#2, of which A knows nothing (14). B#2, the current instance, has pruned a label it wrote (11), and its handshake
        // shows both: the mark is pending, as if the answer were merged, so the restore needs the label, and stops (16).
        ("d146-the-current-instance-has-pruned-what-an-older-mark-leaves-out", new History(8157UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new TakeBackupStep(4, "B", "b4"),
            new StopInstanceStep(5, "B"),
            new RestoreBackupStep(6, "b4", true, false, false, false, 60L),
            new CreateLabelStep(7, "B", "l7", "pruned by the current B"),
            new SettleStep(8, 20),
            new ClockChangeStep(9, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(10, 20),
            new RunJobStep(11, "B", SiteJob.ChangeLogPruning),
            new StopInstanceStep(12, "B"),
            new StartInstanceStep(13, "B#1"),
            new RestoreBackupStep(14, "b3", true, true, true, false, null),
            new StartInstanceStep(15, "B"),
            new PullStep(16, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new ConvergeStep(17),
        ])),
        // X-4, I-9 (decision 146 (6)): B's backup holds a purge that its build did not know. The build knows it now, and the pull whose handshake stops the restore at pruned history leaves it in the
        // buffer, and is completed (19).
        ("d146-a-judging-left-out-at-the-stop", new History(8158UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new CreatePageStep(3, "A", "g3", "r3", "p1", null, "purged"),
            new SettleStep(4, 20),
            new SetBuildStep(5, "B", "Unknown:Page.Purge"),
            new ExpungeStep(6, "A", ["g3"]),
            new CreateLabelStep(7, "A", "l7", "after the purge"),
            new PullStep(8, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(9, "B", "b9"),
            new SetBuildStep(10, "B", "Current"),
            new CreateLabelStep(11, "A", "l11", "pruned"),
            new SettleStep(12, 20),
            new ClockChangeStep(13, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(14, 20),
            new RunJobStep(15, "A", SiteJob.ChangeLogPruning),
            new StopInstanceStep(16, "A"),
            new RestoreBackupStep(17, "b9", true, true, true, false, null),
            new StartInstanceStep(18, "A"),
            new PullStep(19, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(20),
        ])),
        // T-6, I-9 (decision 146 (6)): B's backup holds a label for its clock skew. Stopped at pruned history (17), the restore refuses the acceptance of the skew as in maintenance (18).
        ("d146-the-override-at-a-restore-stopped-at-pruned-history", new History(8159UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new ClockChangeStep(3, "A", "Elapse", 7200L, false, 0L),
            new CreateLabelStep(4, "A", "l4", "two hours ahead"),
            new PullStep(5, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(6, "B", "b6"),
            new AcceptSkewStep(7, "B", "A"),
            new CreateLabelStep(8, "A", "l8", "pruned"),
            new PullStep(9, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new AcceptSkewStep(10, "B", "A"),
            new ClockChangeStep(11, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(12, 20),
            new RunJobStep(13, "A", SiteJob.ChangeLogPruning),
            new StopInstanceStep(14, "A"),
            new RestoreBackupStep(15, "b6", true, true, true, false, -7862400L),
            new StartInstanceStep(16, "A"),
            new PullStep(17, "B", "A", "Handshake", [], 0, 0L, null, false, null),
            new AcceptSkewStep(18, "B", "A"),
            new ConvergeStep(19),
        ])),
        // K-4, K-1 (decisions 122 (2) and 146 (5)): A is restored from before it registered B, which has deregistered it, and opens degraded, fenced, with B to register. It holds no Site row of B, so once B
        // has registered it again a handshake credits nobody: the fence stands and B is not registered (9). The pull that brings the row lifts the fence and registers B in the transaction that applies it (10).
        ("d146-a-peer-registered-in-the-exchange-that-lifts-the-fence", new History(8160UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new TakeBackupStep(2, "A", "b2"),
            new ConfigurePeerStep(3, "A", "B", PeerAction.Register),
            new ConfigurePeerStep(4, "B", "A", PeerAction.Register),
            new SettleStep(5, 20),
            new ConfigurePeerStep(6, "B", "A", PeerAction.Deregister),
            new RestoreBackupStep(7, "b2", true, false, true, true, null),
            new ConfigurePeerStep(8, "B", "A", PeerAction.Register),
            new PullStep(9, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new PullStep(10, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(11),
        ])
        {
            Unregistered = true,
        }),
        // I-9, I-10 (decision 147 (3)): A has gone back (10), which the older B#1 can show and B#2 cannot. A's pull of B#2 has brought one of two streams when its pull of B#1 finds it: the first is
        // answered as out of reach, with what it had brought (14).
        ("d147-a-pull-under-way-when-another-finds-its-instance-gone-back", new History(8149UL, false, GoneBackMeanwhile(5L))),
        // The same with everything brought: A's pull of B#2 has nothing left to ask for when the other finds the instance gone back, and is out of reach by how the instance stands at its end (14). From
        // the known findings: the model took no turn between a pull's last batch and its end.
        ("d147-gone-back-after-the-last-batch-of-another-pull", new History(8163UL, false, GoneBackMeanwhile(17L))),
        // I-6 (decision 148 (6)): A's isolated load is given the acknowledgement of opening degraded (8), which counts for nothing. Enabled on the older B#1's answer (9), whose mark is pending once B#2 has
        // answered (12), A finds nobody at its completion (14) and replays, where a restore that rejoined opens degraded (d146-a-degraded-opening-once-the-mark-is-pending-again).
        ("d148-the-acknowledgement-of-an-isolated-load-opens-no-pending-mark", new History(8164UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "A", "b3"),
            new TakeBackupStep(4, "B", "b4"),
            new RestoreBackupStep(5, "b4", true, false, false, false, 60L),
            new CreateProjectStep(6, "B", "p6", "since"),
            new StopInstanceStep(7, "B"),
            new RestoreBackupStep(8, "b3", false, false, true, true, null),
            new EnableReplicationStep(9, "A", true),
            new StopInstanceStep(10, "B#1"),
            new StartInstanceStep(11, "B"),
            new PullStep(12, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new StopInstanceStep(13, "B"),
            new CompleteRestoreStep(14, "A"),
            new StartInstanceStep(15, "B"),
            new CompleteRestoreStep(16, "A"),
            new PullStep(17, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(18, "A"),
            new ConvergeStep(19),
        ])),
        // The other place (I-6, I-10): A's rows are from before it registered B, so that B#2's answer to the enabling (10) gives the mark and counts for no report. A's pull of B#2 brings the row and all
        // that the mark asks (11), and only the older B#1 has answered since (14): the mark stands and is reached, the peer is out of reach, and the completion (16) opens nothing. Both pulls have to reach
        // their peer, and the facts say so: without B#1's answer the completion waits whatever was acknowledged, and the history would show nothing.
        ("d148-the-acknowledgement-of-an-isolated-load-opens-no-standing-mark", new History(8165UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new TakeBackupStep(2, "A", "b2"),
            new ConfigurePeerStep(3, "A", "B", PeerAction.Register),
            new ConfigurePeerStep(4, "B", "A", PeerAction.Register),
            new SettleStep(5, 20),
            new TakeBackupStep(6, "B", "b6"),
            new RestoreBackupStep(7, "b6", true, false, false, false, 60L),
            new StopInstanceStep(8, "B#1"),
            new RestoreBackupStep(9, "b2", false, false, true, true, null),
            new EnableReplicationStep(10, "A", true),
            new PullStep(11, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new StopInstanceStep(12, "B"),
            new StartInstanceStep(13, "B#1"),
            new PullStep(14, "A", "B#1", "Handshake", [], 0, 0L, null, false, null),
            new StopInstanceStep(15, "B#1"),
            new CompleteRestoreStep(16, "A"),
            new StartInstanceStep(17, "B"),
            new PullStep(18, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(19, "A"),
            new ConvergeStep(20),
        ])
        {
            Unregistered = true,
        }),
        // I-7 (decision 148 (4)): a seed is stopped by what an older instance has pruned of a stream that it is asked for. B#1 exports a seed (3), writes a label (4), and gives A's load a mark that asks for it
        // (11). A knows it for an older instance from there on, since its answer names B#2. It prunes the label (12), and B#2 answers too (14). The streams of B's site may still be asked of B#1, so its
        // answer stops the seed (15).
        ("d148-what-an-older-exporter-has-pruned-of-its-own-stream-stops-its-seed", new History(8166UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new ExportSeedStep(3, "B", "e3"),
            new CreateLabelStep(4, "B", "l4", "of the older B, after the export"),
            new SettleStep(5, 20),
            new TakeBackupStep(6, "B", "b6"),
            new RestoreBackupStep(7, "b6", true, false, false, false, null),
            new SettleStep(8, 20),
            new ClockChangeStep(9, null, "Elapse", 7862400L, false, 0L),
            new StopInstanceStep(10, "B"),
            new SeedSiteStep(11, "e3", "A", true, null),
            new RunJobStep(12, "B#1", SiteJob.ChangeLogPruning),
            new StartInstanceStep(13, "B"),
            new PullStep(14, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new PullStep(15, "A", "B#1", "Handshake", [], 0, 0L, null, false, null),
            new ConvergeStep(16),
        ])),
        // The other half (I-7, I-10): the older B#1, retired by now, exports a seed (6). A's label (7), of its old stream, is what the mark asks for (11). B#2 holds it as well, and has said so (14), so that
        // B#1 is not asked for it. That B#1 has pruned it (12) stops nothing (15), and the seed takes it from B#2 (17) and opens (18).
        ("d148-what-an-older-exporter-has-pruned-and-is-not-asked-for-stops-no-seed", new History(8167UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, false, null),
            new SettleStep(5, 20),
            new ExportSeedStep(6, "B#1", "e6"),
            new CreateLabelStep(7, "A", "l7", "received by both instances of B"),
            new SettleStep(8, 20),
            new ClockChangeStep(9, null, "Elapse", 7862400L, false, 0L),
            new StopInstanceStep(10, "B"),
            new SeedSiteStep(11, "e6", "A", true, null),
            new RunJobStep(12, "B#1", SiteJob.ChangeLogPruning),
            new StartInstanceStep(13, "B"),
            new PullStep(14, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new PullStep(15, "A", "B#1", "Handshake", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(16, "A"),
            new PullStep(17, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(18, "A"),
            new ConvergeStep(19),
        ])),
        // I-9 (decision 149 (1)): a refused handshake is its pull's answer. A has gone back (10), which the older B#1 can show it and B#2 cannot. B#2 has deregistered A (11) and refuses its pull; A's pull of
        // B#1 beside it finds the instance gone back after that (14), and the refusal stands as the answer.
        ("d149-a-pull-refused-by-its-peer-and-then-gone-back", new History(8168UL, false,
        [
            .. GoneBackBesideAnOlderPeer(),
            new ConfigurePeerStep(11, "B", "A", PeerAction.Deregister),
            new RaceStep(14, new PullStep(12, "A", "B", "Everything", [], 0, 0L, null, false, null), new PullStep(13, "A", "B#1", "Everything", [], 0, 0L, null, false, null), 1, 10L),
            new ConvergeStep(15),
        ])),
        // The same where A refuses the answer itself, for the rule version (P-9): its build goes with no version below the second (11), and neither B runs that. What B#1 answers is compared with
        // A's log before its rule version is judged (P-9), so that it shows A gone back all the same.
        ("d149-a-pull-refused-for-the-rule-version-and-then-gone-back", new History(8169UL, false,
        [
            .. GoneBackBesideAnOlderPeer(),
            new SetBuildStep(11, "A", "Rules:2:2"),
            new RaceStep(14, new PullStep(12, "A", "B", "Everything", [], 0, 0L, null, false, null), new PullStep(13, "A", "B#1", "Everything", [], 0, 0L, null, false, null), 1, 4L),
            new ConvergeStep(15),
        ])),
        // The two again, where the other exchange finds A gone back while A waits for the answer that it would refuse or be refused by: A records nothing, and finds B#2 out of reach (14).
        ("d149-gone-back-before-its-peers-refusal-arrives", new History(8182UL, false,
        [
            .. GoneBackBesideAnOlderPeer(),
            new ConfigurePeerStep(11, "B", "A", PeerAction.Deregister),
            new RaceStep(14, new PullStep(12, "A", "B", "Everything", [], 0, 0L, null, false, null), new PullStep(13, "A", "B#1", "Everything", [], 0, 0L, null, false, null), 1, 9L),
            new ConvergeStep(15),
        ])),
        ("d149-gone-back-before-it-refuses-an-answer-for-the-rule-version", new History(8183UL, false,
        [
            .. GoneBackBesideAnOlderPeer(),
            new SetBuildStep(11, "A", "Rules:2:2"),
            new RaceStep(14, new PullStep(12, "A", "B", "Everything", [], 0, 0L, null, false, null), new PullStep(13, "A", "B#1", "Everything", [], 0, 0L, null, false, null), 1, 9L),
            new ConvergeStep(15),
        ])),
        // A refusal as an answer, where the instance stops at pruned history meanwhile. The older B#1 seeds A (11) and prunes what the seed needs (12). B#2 has deregistered A (14) and refuses its pull, and A's pull of
        // B#1 beside it stops the seed (17).
        ("d149-a-pull-refused-by-its-peer-and-then-stopped", new History(8170UL, false,
        [
            .. SeededByAnOlderExporterThatPrunes(),
            new StartInstanceStep(13, "B"),
            new ConfigurePeerStep(14, "B", "A", PeerAction.Deregister),
            new RaceStep(17, new PullStep(15, "A", "B", "Everything", [], 0, 0L, null, false, null), new PullStep(16, "A", "B#1", "Everything", [], 0, 0L, null, false, null), 1, 10L),
            new ConvergeStep(18),
        ])),
        // I-6 (decision 149 (2)): the restore's mark is given by an instance that is lost before anything else is asked of it (12). It waits, though the operator has acknowledged a degraded opening and the
        // loaded rows hold no row of the peer's site (13). Made again, its call reaches nobody, and it opens degraded (14), without what the lost instance had given.
        ("d149-a-restore-without-the-peers-row-whose-giver-is-lost-is-made-again", new History(8171UL, false,
        [
            .. GiverLost(withTheRow: false),
            new RestoreBackupStep(14, "b", true, false, true, true, null),
            new ConvergeStep(15),
        ])
        {
            Unregistered = true,
        }),
        // The same where the giver has handed over a label before it is lost (15): the restore is made again from a backup of the site as it stands (18), and keeps the label.
        ("d149-a-restore-without-the-peers-row-is-made-again-as-it-stands", new History(8172UL, false,
        [
            .. GiverLost(withTheRow: false),
            .. LostOnceItHasHandedOver(),
            new TakeBackupStep(18, "A", "b18"),
            new RestoreBackupStep(19, "b18", true, false, true, true, null),
            new ConvergeStep(20),
        ])
        {
            Unregistered = true,
        }),
        // The same of a restore that holds the row of the peer's site.
        ("d149-a-restore-whose-giver-is-lost-is-made-again-as-it-stands", new History(8173UL, false,
        [
            .. GiverLost(withTheRow: true),
            .. LostOnceItHasHandedOver(),
            new TakeBackupStep(18, "A", "b18"),
            new RestoreBackupStep(19, "b18", true, false, true, true, null),
            new ConvergeStep(20),
        ])),
        // The other way out: the peer is restored (18), and its new instance answers. A learns from it that the giver is an older instance (19), takes its mark from the new one (20), and opens (22).
        ("d149-a-restore-whose-giver-is-lost-goes-on-with-the-peers-new-instance", new History(8174UL, false,
        [
            .. GiverLost(withTheRow: true),
            .. LostOnceItHasHandedOver(),
            new RestoreBackupStep(18, "bp", true, false, true, true, null),
            new PullStep(19, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(20, "A"),
            new PullStep(21, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(22, "A"),
            new ConvergeStep(23),
        ])),
        // A seed whose exporter gave the mark and is lost waits as well (9). The same seed, loaded again, opens, and not degraded (10).
        ("d149-a-seed-whose-exporter-is-lost-is-loaded-again", new History(8175UL, false,
        [
            .. ExporterLost(),
            new SeedSiteStep(10, "e3", "A", false, null),
            new ConvergeStep(11),
        ])),
        // A backup of the seeded site as it stands (10), restored with rejoin and the acknowledgement, opens degraded and keeps what the replay has brought (11).
        ("d149-a-seed-whose-exporter-is-lost-goes-on-from-a-backup-as-it-stands", new History(8176UL, false,
        [
            .. ExporterLost(),
            new TakeBackupStep(10, "A", "b10"),
            new RestoreBackupStep(11, "b10", true, false, true, true, null),
            new ConvergeStep(12),
        ])),
        // I-7 (decision 149 (3)): a seed is checked for pruned history at its handshakes alone. B has pruned the label that the seed lacks (7) when it answers the load's call: the seed adopts (8), and a
        // completion answers that it replays (9). The first handshake stops it (10). Loaded once more without a stop before its replay, it meets that handshake itself (12).
        ("d149-a-seed-told-at-its-load-of-what-its-exporter-has-pruned", new History(8177UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new ExportSeedStep(3, "B", "e3"),
            new CreateLabelStep(4, "B", "l4", "after the export"),
            new SettleStep(5, 20),
            new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(7, "B", SiteJob.ChangeLogPruning),
            new SeedSiteStep(8, "e3", "A", true, null),
            new CompleteRestoreStep(9, "A"),
            new PullStep(10, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(11, "A"),
            new SeedSiteStep(12, "e3", "A", false, null),
            new ConvergeStep(13),
        ])),
        // The same where the exporter is an older instance of its site, which its own answer shows (12): that handshake stops the seed all the same (14).
        ("d149-a-seed-told-so-by-an-older-exporter", new History(8178UL, false,
        [
            .. OlderExporter(),
            new RunJobStep(11, "B#1", SiteJob.ChangeLogPruning),
            new SeedSiteStep(12, "e3", "A", true, null),
            new CompleteRestoreStep(13, "A"),
            new PullStep(14, "A", "B#1", "Handshake", [], 0, 0L, null, false, null),
            new ConvergeStep(15),
        ])),
        // I-6, I-7 (decision 149 (3)): the seed's adoption is refused for its clock (14): the machine is as many days behind, where a forged page (6) has used up the logical counter of the last HLC that the
        // seed holds. Its exporter then prunes what it needs (15), and the clock is put right (16). Two completions ask the exporter beside each other, and one adopts. The answer to the other finds the
        // seed adopted, and does not stop it (19), nor does a later completion (20); the first handshake does (21).
        ("d149-a-seed-adopted-by-one-of-two-completions", new History(8179UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new ClockChangeStep(3, "A", "Elapse", 61L, false, 0L),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "ahead"),
            new PullStep(5, "B", "A", "Through", ["c4.0"], 0, 0L, null, false, null),
            new ForgeStep(6, "B", "c4.0", "MaximalCounter"),
            new ClockChangeStep(7, null, "Elapse", 1L, false, 0L),
            new SettleStep(8, 20),
            new ExportSeedStep(9, "B", "e9"),
            new ClockChangeStep(10, null, "Elapse", 120L, false, 0L),
            new CreateLabelStep(11, "B", "l11", "after the export"),
            new SettleStep(12, 20),
            new ClockChangeStep(13, null, "Elapse", 7862400L, false, 0L),
            new SeedSiteStep(14, "e9", "A", true, -7862491L),
            new RunJobStep(15, "B", SiteJob.ChangeLogPruning),
            new ClockChangeStep(16, "A", "Elapse", 7862491L, false, 0L),
            new RaceStep(19, new CompleteRestoreStep(17, "A"), new CompleteRestoreStep(18, "A"), 1, 5L),
            new CompleteRestoreStep(20, "A"),
            new PullStep(21, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new ConvergeStep(22),
        ])),
        // I-7 (decision 149 (3)): a restore is checked on the answer to a completion's call. Its mark is pending (9) and its peer prunes what it lacks beside the call (13). Asked before that, the peer gives
        // the mark and the restore replays; the next handshake stops it (14). A whole pull after that asks nobody: the peer is out of
        // reach to it, and it is not completed, as a pull is that finds its restore stopped at its end (15; I-9).
        ("d149-a-completion-beside-the-pruning-of-what-its-restore-lacks", new History(8180UL, false,
        [
            .. PendingBesideAPeerThatMayPrune(),
            new RaceStep(13, new CompleteRestoreStep(11, "A"), new RunJobStep(12, "B", SiteJob.ChangeLogPruning), 1, 5L),
            new PullStep(14, "A", "B", "Handshake", [], 0, 0L, null, false, null),
            new PullStep(15, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new ConvergeStep(16),
        ])),
        // The peer has pruned before two completions ask it beside each other (14): the answer to either stops the restore, which takes no mark.
        ("d149-two-completions-of-a-restore-whose-peer-has-pruned", new History(8181UL, false,
        [
            .. PendingBesideAPeerThatMayPrune(),
            new RunJobStep(11, "B", SiteJob.ChangeLogPruning),
            new RaceStep(14, new CompleteRestoreStep(12, "A"), new CompleteRestoreStep(13, "A"), 1, 5L),
            new ConvergeStep(15),
        ])),
        // I-9, K-4 (decision 147 (3)): B deregisters A while A's pull is under way. The refusal of a later request is the pull's answer, and is recorded (9).
        ("d147-a-later-request-of-a-pull-refused", new History(8150UL, false, RefusedMeanwhile(5L))),
        // The same, the first request after the handshake refused: the pull has brought nothing, as one refused at its handshake, and only what A recorded of the handshake tells the two apart. The harness
        // looks for the model's schedule by the outcome first and then by the state.
        ("r1-a-race-whose-outcome-and-then-whose-state-want-another-schedule", new History(8151UL, false, RefusedMeanwhile(6L))),
        // Seed 104,295's convergence once more (I-6, I-8, I-10): B was only ever seeded. A's clock was two days on when B#2 was seeded, so that B#2's incarnation is adopted two days ahead, and A knows it.
        // B#3, seeded from the earlier seed with the link down, replaces it, and is retired at its first exchange (10): the site has no current instance and no restore to repeat, and is seeded again.
        ("i6-only-ever-seeded-and-no-current-instance", new History(8152UL, false,
        [
            new SettleStep(1, 20),
            new ExportSeedStep(2, "A", "e2"),
            new ClockChangeStep(3, "A", "Set", 172800L, false, 0L),
            new CreateLabelStep(4, "A", "l4", "two days ahead"),
            new ExportSeedStep(5, "A", "e5"),
            new SeedSiteStep(6, "e5", "B", false, null),
            new PullStep(7, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new LinkStep(8, "A", "B", false),
            new SeedSiteStep(9, "e2", "B", false, null),
            new ConvergeStep(10),
        ])),
        // Seed 106,221's convergence once more (I-6, I-7, I-10), by a seed, whose mark is its exporter's whichever instance that is (decision 146 (1)): the older B#1, which knows B#2 for the current
        // one, seeds A (7, 13), and gives a mark that asks for a label which B#1 alone holds (8, 9). B's newest, B#3, is open isolated and answers nobody: the convergence point (16) asks B#2, whose
        // report lets A take the label of B#1.
        ("i10-a-seed-of-an-older-instance-behind-a-newest-open-isolated", new History(8153UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, false, null),
            new SettleStep(5, 20),
            new PullStep(6, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
            new ExportSeedStep(7, "B#1", "e7"),
            new CreateLabelStep(8, "A", "l8", "held by the older B"),
            new PullStep(9, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
            new RestoreBackupStep(10, "b3", false, false, false, false, null),
            new StopInstanceStep(11, "B"),
            new StopInstanceStep(12, "B#2"),
            new SeedSiteStep(13, "e7", "A", true, null),
            new StartInstanceStep(14, "B#2"),
            new StartInstanceStep(15, "B"),
            new ConvergeStep(16),
        ])),
        ("s106817-a-jumped-clock-behind-maintenance", new History(106817UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new ClockChangeStep(3, null, "Elapse", 3600L, false, 0L),
            new TakeBackupStep(4, "A", "b4"),
            new RestoreBackupStep(5, "b4", true, true, true, false, -100L),
            new ClockChangeStep(6, "A", "Jump", 100L, false, 0L),
            new ClockChangeStep(7, "B", "Elapse", 7200L, false, 0L),
            new CreateLabelStep(8, "B", "l8", "two hours ahead"),
            new ConvergeStep(9),
        ])),
        ("s107156-an-older-restore-left-replaying", new History(107156UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new CreatePageStep(3, "B", "g3", "r3", "p1", null, "purged"),
            new SetBuildStep(4, "A", "Unknown:Page.Purge"),
            new ExpungeStep(5, "B", ["g3"]),
            new SettleStep(6, 20),
            new TakeBackupStep(7, "A", "b7"),
            new RestoreBackupStep(8, "b7", true, true, true, false, null),
            new RestoreBackupStep(9, "b7", true, true, false, false, null),
            new TakeBackupStep(10, "B", "b10"),
            new RestoreBackupStep(11, "b10", true, true, true, false, null),
            new ConvergeStep(12),
        ])),
        ("s107463-a-seed-beside-its-exporter-gone-back", new History(107463UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", true, false, false, false, null),
            new SettleStep(5, 20),
            new CreateLabelStep(6, "A", "l6", "label 6"),
            new PullStep(7, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(8, "B", "b8"),
            new CreateLabelStep(9, "B", "l9", "label 9"),
            new LinkStep(10, "A", "B", false),
            new ExportSeedStep(11, "B", "e11"),
            new SeedSiteStep(12, "e11", "A", false, null),
            new PutBackStep(13, "b8"),
            new ConvergeStep(14),
        ])),
        ("s107497-an-isolated-restore-behind-a-retired-newest", new History(107497UL, true,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", false, false, false, false, null),
            new CreateLabelStep(5, "A", "l5", "label 5"),
            new PullStep(6, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(7, "B#1", "b7"),
            new RestoreBackupStep(8, "b7", true, false, false, false, null),
            new TakeBackupStep(9, "B#2", "b9"),
            new EnableReplicationStep(10, "B#2", false),
            new PullStep(11, "A", "B#2", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(12, "b9"),
            new TakeBackupStep(13, "A", "a13"),
            new CreateLabelStep(14, "A", "l14", "label 14"),
            new PullStep(15, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new RestoreBackupStep(16, "a13", true, false, true, false, null),
            new ConvergeStep(17),
        ])),
        ("s107598-each-site-to-be-seeded-from-the-other", new History(107598UL, true,
        [
            new TakeBackupStep(1, "A", "b1"),
            new CreateProjectStep(2, "A", "p2", "ops"),
            new TakeBackupStep(3, "B", "b3"),
            new ClockChangeStep(4, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(5, "A", SiteJob.ChangeLogPruning),
            new TakeBackupStep(6, "A", "b6"),
            new RestoreBackupStep(7, "b6", true, false, true, false, null),
            new PullStep(8, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(9, "A"),
            new CreatePageStep(10, "A", "g10", "r10", "p2", null, "its project is lost"),
            new PullStep(11, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new RestoreBackupStep(12, "b1", true, false, true, false, null),
            new PullStep(13, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(14, "A"),
            new RestoreBackupStep(15, "b3", true, true, false, false, null),
            new ExportSeedStep(16, "A", "e16"),
            new SeedSiteStep(17, "e16", "B", false, null),
            new TakeBackupStep(18, "B", "b18"),
            new CreateLabelStep(19, "B", "l19", "after the backup"),
            new RestoreBackupStep(20, "b18", true, true, false, true, null),
            new CompleteRestoreStep(21, "B"),
            new ConvergeStep(22),
            new ExportSeedStep(23, "B", "e23"),
            new SeedSiteStep(24, "e23", "A", false, null),
            new ConvergeStep(25),
            new ClockChangeStep(26, null, "Elapse", 90000L, false, 0L),
        ]) { Unregistered = true }),
        ("s108057-a-replay-waiting-for-a-current-incarnation-stopped-behind-one-gone-back", new History(108057UL, true,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new CreateProjectStep(3, "A", "p3", "ops"),
            new SettleStep(4, 20),
            new CreatePageStep(5, "B", "g5", "r5", "p3", null, "text"),
            new SettleStep(6, 20),
            new TakeBackupStep(7, "A", "b7"),
            new RestoreBackupStep(8, "b7", true, false, true, false, null),
            new PutBackStep(9, "b2"),
            new TakeBackupStep(10, "B", "b10"),
            new RestoreBackupStep(11, "b10", true, false, false, false, null),
            new TakeBackupStep(12, "B", "b12"),
            new CreateLabelStep(13, "B", "l13", "after the backup"),
            new SettleStep(14, 20),
            new PutBackStep(15, "b12"),
            new SettleStep(16, 20),
            new RestoreBackupStep(17, "b2", true, false, true, true, null),
            new ConvergeStep(18),
        ])),
        // C-195 (I-10, K-1), seed 105,422 reduced: a site with no peer registered, put back, writes another change at the sequence its peer was seeded to, and prunes it before the first exchange. K-4
        // asks nothing at a first registration, so the log start alone shows it: at the convergence point A finds another change there than B names, stops as gone back, and is replaced. Before
        // decision 122 the two histories were joined in silence.
        ("s105422-two-histories-joined-past-a-pruned-stream", new History(105422UL, true,
        [
            new TakeBackupStep(17, "A", "b17"),
            new CreateLabelStep(18, "A", "l18", "after 18"),
            new ExportSeedStep(19, "A", "e19"),
            new SeedSiteStep(20, "e19", "B", false, null),
            new PutBackStep(21, "b17"),
            new CreatePrincipalStep(40, "A", "u40", "LocalGroup", "Sam", null),
            new ClockChangeStep(51, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(59, "A", SiteJob.ChangeLogPruning),
            new ConvergeStep(61),
        ]) { Unregistered = true }),
        // C-152 (I-10, K-1, K-4), the shape of seed 104,362 built by hand: A writes a label that B receives (A's 8th change), is put back to before it, and deregisters B, which gives the 8th to
        // another change. A prunes its log to exactly there and registers B again; the number is 1, the deregistration, since B acknowledged 7. A holds no row there, and its log start alone tells
        // that B names another change: A stops at the exchange, whose answer says so.
        ("c152-put-back-and-pruned-to-its-peers-position-the-site-asks", new History(12201UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new CreateLabelStep(3, "A", "l3", "received by the peer"),
            Pull(4, "B", "A"),
            new PutBackStep(5, "b2"),
            new ConfigurePeerStep(6, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(7, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(8, "A", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(9, "A", "B", "None") { PrunedChanges = 1 },
            Pull(10, "A", "B"),
            new ConvergeStep(11),
        ])),
        // C-152 (I-10, K-1, K-4), the shape of seed 104,362 built by hand: A writes a label that B receives (A's 8th change), is put back to before it, and deregisters B, which gives the 8th to
        // another change. A prunes its log to exactly there and registers B again; the number is 1, the deregistration, since B acknowledged 7. A holds no row there, and its log start alone tells
        // that B names another change: A stops at the exchange, at the request.
        ("c152-put-back-and-pruned-to-its-peers-position-the-peer-asks", new History(12202UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new CreateLabelStep(3, "A", "l3", "received by the peer"),
            Pull(4, "B", "A"),
            new PutBackStep(5, "b2"),
            new ConfigurePeerStep(6, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(7, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(8, "A", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(9, "A", "B", "None") { PrunedChanges = 1 },
            Pull(10, "B", "A"),
            new ConvergeStep(11),
        ])),
        // C-153: the same, but A writes a label before the deregistration and prunes past the 8th to its 9th. Nothing is compared below a log start, so A does not stop, whichever side asks; B,
        // served nothing across the gap, raises pruned history, which stands until one is seeded from the other. The number is 2, the label and the deregistration.
        ("c153-put-back-and-pruned-past-its-peers-position", new History(12203UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new CreateLabelStep(3, "A", "l3", "received by the peer"),
            Pull(4, "B", "A"),
            new PutBackStep(5, "b2"),
            new CreateLabelStep(6, "A", "l6", "another change there"),
            new ConfigurePeerStep(7, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(8, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(9, "A", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(10, "A", "B", "None") { PrunedChanges = 2 },
            Pull(11, "A", "B"),
            Pull(12, "B", "A"),
            Pull(13, "A", "B"),
            new ConvergeStep(14),
        ])),
        // C-154: both sites have pruned every row, so that each log start is its stream's head. Exchanges both ways conclude nothing and raise nothing, also after A has deregistered B and
        // registered it again (nothing was pruned between, so nothing is asked), and a later change is taken. A log start that named another change than the one pruned would stop a healthy site
        // here.
        ("c154-both-sites-pruned-to-their-heads", new History(12204UL, false,
        [
            new SettleStep(1, 20),
            new ClockChangeStep(2, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(3, 20),
            new RunJobStep(4, "A", SiteJob.ChangeLogPruning),
            new RunJobStep(5, "B", SiteJob.ChangeLogPruning),
            Pull(6, "A", "B"),
            Pull(7, "B", "A"),
            new ConfigurePeerStep(8, "A", "B", PeerAction.Deregister),
            new RegisterPeerStep(9, "A", "B", "None"),
            Pull(10, "A", "B"),
            Pull(11, "B", "A"),
            new CreateLabelStep(12, "A", "l12", "a later change"),
            new SettleStep(13, 20),
            new ConvergeStep(14),
        ])),
        // C-155: B receives A's 8th and 9th changes and, 91 days after the 8th, prunes its copy to exactly there. A is put back to its 7th, gives the 8th to another change and is backed up before
        // any exchange. The restore asks for its old stream from the 8th on; B says from its log start of A's stream that it holds another change there, and the restore stops in its replay.
        ("c155-a-restore-asks-a-peer-that-pruned-its-copy-to-there", new History(12205UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new CreateLabelStep(3, "A", "l3", "received by the peer"),
            new SettleStep(4, 20),
            new ClockChangeStep(5, null, "Elapse", 7862400L, false, 0L),
            new CreateLabelStep(6, "A", "l6", "received by the peer too"),
            new SettleStep(7, 20),
            new RunJobStep(8, "B", SiteJob.ChangeLogPruning),
            new PutBackStep(9, "b2"),
            new CreateLabelStep(10, "A", "l10", "another change there"),
            new TakeBackupStep(11, "A", "b11"),
            new RestoreBackupStep(12, "b11", true, false, true, false, null),
            new ConvergeStep(13),
        ])),
        // C-155, the other way to such a log start: B is seeded from A's export at its 8th change, which is B's log start of A's stream, and receives the 9th in its replay.
        ("c155-a-restore-asks-a-peer-that-was-seeded-to-there", new History(12206UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new CreateLabelStep(3, "A", "l3", "in the seed"),
            new ExportSeedStep(4, "A", "e4"),
            new CreateLabelStep(5, "A", "l5", "received by the peer"),
            new SeedSiteStep(6, "e4", "B", false, null),
            new PutBackStep(8, "b2"),
            new CreateLabelStep(9, "A", "l9", "another change there"),
            new TakeBackupStep(10, "A", "b10"),
            new RestoreBackupStep(11, "b10", true, false, true, false, null),
            new ConvergeStep(12),
        ])),
        // C-157, its sentence of decision 156: B has received A's 8th and 9th changes. A, put back to its 7th, gives the 8th to the deregistration, prunes to there, is backed up and restored; the
        // restore asks nothing of a peer its rows hold deregistered, and opens (11). When B asks (13), it reports the stream above what A#2 holds of it, a stream A#2 does not write under, and
        // nothing is concluded. When A#2 asks (14), its request names the change at its log start, B says that it holds another there, and A#2 stops. The number is 1, the deregistration.
        ("c157-the-peer-has-received-one-change-more", new History(12207UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new CreateLabelStep(3, "A", "l3", "received by the peer"),
            new CreateLabelStep(4, "A", "l4", "received by the peer too"),
            Pull(5, "B", "A"),
            new PutBackStep(6, "b2"),
            new ConfigurePeerStep(7, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(8, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(9, "A", SiteJob.ChangeLogPruning),
            new TakeBackupStep(10, "A", "b10"),
            new RestoreBackupStep(11, "b10", true, false, true, false, null),
            new RegisterPeerStep(12, "A", "B", "None") { PrunedChanges = 1 },
            Pull(13, "B", "A"),
            Pull(14, "A", "B"),
            new ConvergeStep(15),
        ])),
        // C-158: A has pruned its log to its head, its 8th change, when it exports the seed B is built from; the seed names the change there from A's log start, which is then B's. A is put back
        // to its 7th and gives the 8th to another change: it stops at the next exchange, whose answer says so.
        ("c158-a-seed-of-a-pruned-head-the-exporter-asks", new History(12208UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new CreateLabelStep(3, "A", "l3", "pruned before the export"),
            new SettleStep(4, 20),
            new ClockChangeStep(5, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(6, 20),
            new RunJobStep(7, "A", SiteJob.ChangeLogPruning),
            new ExportSeedStep(8, "A", "e8"),
            new SeedSiteStep(9, "e8", "B", false, null),
            new PutBackStep(10, "b2"),
            new CreateLabelStep(11, "A", "l11", "another change there"),
            Pull(12, "A", "B"),
            new ConvergeStep(13),
        ])),
        // C-158: A has pruned its log to its head, its 8th change, when it exports the seed B is built from; the seed names the change there from A's log start, which is then B's. A is put back
        // to its 7th and gives the 8th to another change: it stops at the next exchange, at the request.
        ("c158-a-seed-of-a-pruned-head-the-seeded-site-asks", new History(12209UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new CreateLabelStep(3, "A", "l3", "pruned before the export"),
            new SettleStep(4, 20),
            new ClockChangeStep(5, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(6, 20),
            new RunJobStep(7, "A", SiteJob.ChangeLogPruning),
            new ExportSeedStep(8, "A", "e8"),
            new SeedSiteStep(9, "e8", "B", false, null),
            new PutBackStep(10, "b2"),
            new CreateLabelStep(11, "A", "l11", "another change there"),
            Pull(12, "B", "A"),
            new ConvergeStep(13),
        ])),
        // C-165, K-4: A deregisters B, writes a page and deletes it, which retention purges 91 days on, and prunes its log. The number of pruned changes is 4 (the deregistration, the page's two
        // and its deletion; B has acknowledged the project before them), beside 1 purge. The request is refused with both numbers until it gives both, each exactly: neither one less nor one more
        // of either.
        ("c165-the-number-and-no-other", new History(12210UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new ConfigurePeerStep(3, "A", "B", PeerAction.Deregister),
            new CreatePageStep(4, "A", "g4", "r4", "p1", null, "purged by retention"),
            new DeleteStep(5, "A", "g4"),
            new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(7, "A", SiteJob.Retention),
            new RunJobStep(8, "A", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(9, "A", "B", "None") { PrunedChanges = 4 },
            new RegisterPeerStep(10, "A", "B", "Exact") { PrunedChanges = 4, PrunedOff = -1 },
            new RegisterPeerStep(11, "A", "B", "Exact") { PrunedChanges = 4, PrunedOff = 1 },
            new RegisterPeerStep(12, "A", "B", "High") { PrunedChanges = 4 },
            new RegisterPeerStep(13, "A", "B", "Exact") { PrunedChanges = 4 },
            new ConvergeStep(14),
        ])),
        // C-165, a restored site: B has acknowledged A#1's 7; A#1 deregisters it (the 8th), prunes all 8 and is backed up. A#2 prunes the 3 of its own stream (two of its adoption, a label). The
        // number is 1 and 3: the acknowledgement counts though another incarnation of A recorded it, so 11, as K-1 would read it, is refused, and the retired stream counts too.
        ("c165-a-restored-site-is-asked-above-the-acknowledgement", new History(12211UL, false,
        [
            new SettleStep(1, 20),
            new ConfigurePeerStep(2, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(3, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(4, "A", SiteJob.ChangeLogPruning),
            new TakeBackupStep(5, "A", "b5"),
            new RestoreBackupStep(6, "b5", true, false, true, false, null),
            new CreateLabelStep(7, "A", "l7", "of the new incarnation"),
            new ClockChangeStep(8, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(9, "A", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(10, "A", "B", "None") { PrunedChanges = 4, PrunedOff = 7 },
            new RegisterPeerStep(11, "A", "B", "None") { PrunedChanges = 4, PrunedOff = -1 },
            new RegisterPeerStep(12, "A", "B", "None") { PrunedChanges = 4 },
            new ConvergeStep(13),
        ])),
        // C-165, K-4, decision 152: B has acknowledged 7 of A's changes, but A has never pulled from B and holds no row of its site. No acknowledgement counts there: the number is 8, those and
        // the deregistration, and not 1.
        ("c165-without-the-row-of-the-peers-site", new History(12212UL, false,
        [
            new ConfigurePeerStep(1, "A", "B", PeerAction.Register),
            Pull(2, "B", "A"),
            Pull(3, "B", "A"),
            new ConfigurePeerStep(4, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(5, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(6, "A", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(7, "A", "B", "None") { PrunedChanges = 8, PrunedOff = -7 },
            new RegisterPeerStep(8, "A", "B", "None") { PrunedChanges = 8 },
            new ConvergeStep(9),
        ]) { Unregistered = true }),
        // C-163, K-4: B deregisters A, writes a label, prunes both and registers A again; A's pull (7) shows it the gap, and A raises pruned history. A deregisters B, which ends the alert, and
        // registers it again: it does not stand from then on (9), and returns with the next report of B's current incarnation (10).
        ("c163-an-alert-of-pruned-history-ends-with-the-registration", new History(12213UL, false,
        [
            new SettleStep(1, 20),
            new ConfigurePeerStep(2, "B", "A", PeerAction.Deregister),
            new CreateLabelStep(3, "B", "l3", "pruned"),
            new ClockChangeStep(4, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(5, "B", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(6, "B", "A", "None") { PrunedChanges = 2 },
            Pull(7, "A", "B"),
            new ConfigurePeerStep(8, "A", "B", PeerAction.Deregister),
            new RegisterPeerStep(9, "A", "B", "None"),
            Pull(10, "A", "B"),
            new ConvergeStep(11),
        ])),
        // C-163, the other clause: what A knows pruned is of the stream that an older instance of B writes under. B#2 is restored beside B#1, and A hears it; B#1 deregisters A, writes a label,
        // prunes and registers A again, and A's pull from it shows the gap (10). A deregisters B and registers it again: the alert stands again at once (13).
        ("c163-an-older-instances-word-stands-from-the-registration-on", new History(12214UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "B", "b2"),
            new RestoreBackupStep(3, "b2", true, false, false, false, null),
            Pull(4, "A", "B#2"),
            new ConfigurePeerStep(5, "B#1", "A", PeerAction.Deregister),
            new CreateLabelStep(6, "B#1", "l6", "pruned"),
            new ClockChangeStep(7, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(8, "B#1", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(9, "B#1", "A", "None") { PrunedChanges = 2 },
            Pull(10, "A", "B#1"),
            Pull(11, "A", "B#2"),
            new ConfigurePeerStep(12, "A", "B", PeerAction.Deregister),
            new RegisterPeerStep(13, "A", "B", "None"),
            new ConvergeStep(14),
        ])),
        // Seed 100,403's reduction with a second write after the put back: the seed's starting cursor of the lost stream, A#2's log start, lies one above the sequence B#1 holds the audit event at, and
        // nothing is compared below a log start (I-10). No stream is shown to have parted, and A's GoneBack alone is the notice of the audit event, as decision 100 has it.
        ("s100403-written-before-going-back-and-two-after", new History(100403UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new TakeBackupStep(57, "B", "b57"),
            new RestoreBackupStep(59, "b57", false, true, false, true, null),
            new TakeBackupStep(79, "A", "b79"),
            new WriteAuditEventStep(81, "A", "a81", AuditClass.Administrative, "Viewed", null),
            new SettleStep(114, 20),
            new PutBackStep(115, "b79"),
            new UpdateProjectStep(116, "A", "p2", "dev", null, null, true),
            new CreateLabelStep(118, "A", "l118", "a second"),
            new ConvergeStep(117),
        ])),
        // C-164, K-4, I-10 (decision 98), the shape of seed 108,408 built by hand: B#2 runs beside B#1, and A#2 beside A#1. A#1, which does not know it yet, deregisters B and registers it again,
        // which clears what B#2 had reported. B#1 has received A#2's stream. A#1 asks B#1 (10) and takes nothing of that stream; once B#2 has reported (11) it takes it from B#1 (12).
        ("c164-nothing-of-another-stream-before-the-current-reports", new History(12215UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "B", "b2"),
            new RestoreBackupStep(3, "b2", true, false, false, false, null),
            new SettleStep(4, 20),
            new TakeBackupStep(5, "A", "b5"),
            new RestoreBackupStep(6, "b5", true, false, false, false, null),
            new ConfigurePeerStep(7, "A#1", "B", PeerAction.Deregister),
            new RegisterPeerStep(8, "A#1", "B", "None"),
            Pull(9, "B#1", "A#2"),
            Pull(10, "A#1", "B#1"),
            Pull(11, "A#1", "B#2"),
            Pull(12, "A#1", "B#1"),
            new ConvergeStep(13),
        ])),
        // C-164, K-4, I-10 (decision 104): s102547's history up to the restore of B#3 beside a page that A#1 alone received and that lies above B#3's fence; A#1 holds no row of B. B#3 hears A#2
        // (147), deregisters A and registers it again. A#1 asks first: no stream is shown to have parted (150). A#2 reports (151), and A#1 shows the same once more (152): the alert is raised.
        // Steps 63 and 64 as in s102547.
        ("c164-a-change-above-the-fence-waits-for-the-current-again", new History(12216UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new TakeBackupStep(29, "A", "b29"),
            new RestoreBackupStep(36, "b29", true, true, true, true, null),
            new PullStep(63, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(64, "A"),
            Pull(65, "A", "B"),
            new ClockChangeStep(67, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(71, "B", SiteJob.ChangeLogPruning),
            new PutBackStep(77, "b29"),
            new ConvergeStep(78),
            new TakeBackupStep(79, "B", "b79"),
            new RestoreBackupStep(84, "b79", true, true, true, true, null),
            new CompleteRestoreStep(86, "B"),
            new LinkStep(128, "A", "B", false),
            new TakeBackupStep(141, "B", "b141"),
            new CreatePageStep(143, "B", "g143", "r143", "p2", null, "after the backup 143"),
            new SettleStep(144, 20),
            new RestoreBackupStep(145, "b141", true, false, true, true, null),
            new LinkStep(146, "A", "B", true),
            Pull(147, "B", "A"),
            new ConfigurePeerStep(148, "B", "A", PeerAction.Deregister),
            new RegisterPeerStep(149, "B", "A", "None"),
            Pull(150, "A#1", "B"),
            Pull(151, "B", "A"),
            Pull(152, "A#1", "B"),
            new ConvergeStep(165),
        ]) { Unregistered = true }),
        // C-164, its last sentence: B#1, an older instance, alone has received A#1's 8th change. A#1 is put back to its 7th, gives the 8th to another change, and is backed up and restored as A#2,
        // which deregisters B and registers it again. B#1 asks first: it shows another change at one sequence of a stream of A's site, and the alert is raised at once, with no report of B#2 since
        // the registration.
        ("c164-another-change-at-one-sequence-does-not-wait", new History(12217UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "B", "b2"),
            new RestoreBackupStep(3, "b2", true, false, false, false, null),
            new SettleStep(4, 20),
            new TakeBackupStep(5, "A", "b5"),
            new CreateLabelStep(6, "A", "l6", "received by the older instance"),
            Pull(7, "B#1", "A"),
            new PutBackStep(8, "b5"),
            new CreateLabelStep(9, "A", "l9", "another change there"),
            new TakeBackupStep(10, "A", "b10"),
            new RestoreBackupStep(11, "b10", true, false, true, false, null),
            new ConfigurePeerStep(12, "A", "B", PeerAction.Deregister),
            new RegisterPeerStep(13, "A", "B", "None"),
            Pull(14, "A", "B#1"),
            new ConvergeStep(15),
        ])),
        // C-152, seed 104,362 reduced (against a model that does not compare its log start): B receives two pages of A's (its 9th to 12th changes). A, put back to its 8th, deregisters B, writes a
        // page and deletes it, which gives those four sequences to other changes, and prunes to there after its retention. The number is 12, all of them: B had reported nothing yet when the
        // backup was taken, and the put back takes its later report away. Registered again, A stops at the next exchange, by its log start alone.
        ("s104362-put-back-and-pruned-to-its-peers-position", new History(104362UL, false,
        [
            new CreateProjectStep(2, "A", "p2", "ops"),
            new TakeBackupStep(96, "A", "b96"),
            new CreatePageStep(97, "A", "g97", "r97", "p2", null, "put back 97"),
            new CreatePageStep(98, "A", "g98", "r98", "p2", null, "put back 98"),
            Pull(99, "B", "A"),
            new PutBackStep(100, "b96"),
            new ConfigurePeerStep(102, "A", "B", PeerAction.Deregister),
            new CreatePageStep(103, "A", "g103", "r103", "p2", null, "purged by retention 103"),
            new DeleteStep(104, "A", "g103"),
            new ClockChangeStep(105, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(106, "A", SiteJob.Retention),
            new RunJobStep(107, "A", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(108, "A", "B", "None") { PrunedChanges = 12 },
            new RegisterPeerStep(110, "A", "B", "Exact") { PrunedChanges = 12 },
            new SettleStep(111, 20),
        ])),
        // C-164, seed 108,408 reduced (against a model whose registration keeps the report): B#2 runs beside B#1. A#1 deregisters B and registers it again, A#2 is restored beside it, and its
        // stream reaches both instances of B. In the settle A#1 asks the older B#1 before B#2 has reported to it, and takes nothing of A#2's stream there.
        ("s108408-nothing-of-another-stream-before-the-current-reports", new History(108408UL, false,
        [
            new TakeBackupStep(53, "B", "b53"),
            new RestoreBackupStep(55, "b53", true, false, false, true, null),
            new ConvergeStep(69),
            new LinkStep(73, "A", "B", false),
            new ConfigurePeerStep(135, "A", "B", PeerAction.Deregister),
            new ConfigurePeerStep(138, "A", "B", PeerAction.Register),
            new CreateProjectStep(154, "A", "p154", "ops"),
            new CreatePageStep(155, "A", "g155", "r155", "p154", null, "shape 155"),
            new TakeBackupStep(159, "A", "b159"),
            new RestoreBackupStep(160, "b159", true, false, false, true, null),
            new RaceStep(164, new PullStep(162, "A#2", "B", "Everything", [], 0, 0L, null, false, null), new ExpungeStep(163, "A#2", ["p154"]), 2, 669L),
            new SettleStep(166, 20),
        ]) { Unregistered = true }),
        // Seed 110,343 (I-10): "an instance compares what it is told of every stream of its own site with its own log", those it does not write under
        // among them. B#1 runs on beside B#2, restored beside it, and has received B#2's label; B#2 is put back and gives the sequence to another
        // label; A is seeded from it, and is the peer's current incarnation. It shows B#1 the other label: B#1 has gone back, though neither
        // it nor its artefact was put back. Until this history the invariant asked for a put back in the instance's own past.
        ("s110343-gone-back-by-another-instance-put-back", new History(8184UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "B", "b2"),
            new RestoreBackupStep(3, "b2", true, false, false, false, null),
            new SettleStep(4, 20),
            new TakeBackupStep(5, "B", "b5"),
            new CreateLabelStep(6, "B", "l6", "first"),
            new SettleStep(7, 20),
            new PutBackStep(8, "b5"),
            new CreateLabelStep(9, "B", "l9", "second"),
            new ExportSeedStep(10, "B", "e10"),
            new SeedSiteStep(11, "e10", "A", false, null),
            new SettleStep(12, 20),
            new ConvergeStep(13),
        ])),
        // Seeds 110,076, 110,315 and 110,419 (I-10, K-1, K-4): "below the log start it is pruned history, which does not say that the site has gone back".
        // B receives A's label; A is put back and gives the sequence to another; with B deregistered it prunes past everything it wrote since,
        // and registers B again. B has received the stream only to below A's log start: it raises the alert of pruned history, and A no GoneBack.
        // B is restored beside itself, so that at the convergence point only the older instance of B holds the first label, which no exchange owes: it is looked for, and carried over by hand.
        ("s110315-parted-below-the-log-start", new History(8185UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "B", "b2"),
            new TakeBackupStep(3, "A", "b3"),
            new CreateLabelStep(4, "A", "l4", "first"),
            new PullStep(5, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(6, "b3"),
            new CreateLabelStep(7, "A", "l7", "second"),
            new ConfigurePeerStep(8, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(9, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(10, "A", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(11, "A", "B", "None") { PrunedChanges = 2 },
            new SettleStep(12, 20),
            new RestoreBackupStep(13, "b2", true, false, false, false, null),
            new ConvergeStep(14),
        ])),
        // Seeds 110,221 and 110,227 (I-5, I-6, K-4): a backup whose rows hold the peer deregistered. A restore of it asks the peer nothing and adopts above
        // what those rows know. B#2 so adopts two hours ahead, registers A and is known there; B#3, restored from the same backup at the
        // true time, asks nobody, adopts below it and is retired at its first exchange. So is a repeat while B's clock is below that adoption. The convergence point
        // restores it once more and then has the site seeded, which asks the exporter.
        ("s110227-restored-below-what-the-peer-knows", new History(8186UL, false,
        [
            new SettleStep(1, 20),
            new ConfigurePeerStep(2, "B", "A", PeerAction.Deregister),
            new TakeBackupStep(3, "B", "b3"),
            new RestoreBackupStep(4, "b3", true, false, true, false, 7200),
            new RegisterPeerStep(5, "B", "A", "None"),
            new SettleStep(6, 20),
            new RestoreBackupStep(7, "b3", true, false, true, false, 0),
            new RegisterPeerStep(8, "B", "A", "None"),
            new SettleStep(9, 20),
            new ConvergeStep(10),
        ])),
        // Seed 110,230 (D-10, K-1, I-7): the shape of seed 103,109, with a change that waits for the creation of its own entity. A's project stands past the
        // gap the pruning left, B renames it, and A's first instance holds both applied. B#3, restored, holds the rename waiting for
        // the project, which nothing can serve: it is lost history. That A's first instance holds the rename applied is no holder of
        // what the rename waits for; until this history the harness took it for one, and called the restore left replaying.
        ("s110230-restore-held-the-waiting-change-applied-elsewhere", new History(8187UL, false,
        [
            new SettleStep(3, 20),
            new TakeBackupStep(4, "A", "b4"),
            new CreateEmbeddingSpaceStep(9, "A", "s9", ModelBackend.Builtin, "model-0", 8),
            new SettleStep(23, 20),
            new ClockChangeStep(24, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(28, "B", SiteJob.ChangeLogPruning),
            new RunJobStep(29, "A", SiteJob.ChangeLogPruning),
            new CreateProjectStep(62, "A", "p62", "new"),
            new SettleStep(64, 20),
            new UpdateProjectStep(68, "B", "p62", null, "renamed", null, null),
            new RestoreBackupStep(83, "b4", true, false, false, true, null),
            new TakeBackupStep(97, "B", "b97"),
            new CreateLabelStep(98, "B", "l98", "after 98"),
            new SettleStep(100, 20),
            new PutBackStep(101, "b97"),
            new SettleStep(102, 20),
            new RestoreBackupStep(103, "b4", true, false, true, true, null),
            new ExportSeedStep(104, "A", "e104"),
            new SeedSiteStep(105, "e104", "B", false, null),
            new TakeBackupStep(106, "B", "b106"),
            new SettleStep(107, 20),
            new RestoreBackupStep(108, "b106", true, true, true, false, null),
            new ConvergeStep(180),
        ])),
        // C-156 (I-10, K-1): the site of C-152, backed up after it registered the peer again and before the next exchange, and restored to rejoin. Its log start of its stream and the row of B's site
        // are in the backup; B's answer to the incarnation call names another change there, and the restore stops before its adoption and adopts nothing.
        ("c156-backed-up-registered-again-and-restored", new History(12218UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new CreateLabelStep(3, "A", "l3", "received by the peer"),
            Pull(4, "B", "A"),
            new PutBackStep(5, "b2"),
            new ConfigurePeerStep(6, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(7, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(8, "A", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(9, "A", "B", "None") { PrunedChanges = 1 },
            new TakeBackupStep(10, "A", "b10"),
            new RestoreBackupStep(11, "b10", true, false, true, false, null),
            new ConvergeStep(12),
        ])),
        // I-10, "in every comparison of this rule", at an enabling: the backup of C-156 opened isolated, which asks nobody. No row stands at the sequence B reports of the retired stream; the log start
        // alone shows the enabling that the loaded rows had gone back.
        ("i10-an-enabling-meets-the-log-start-alone", new History(12219UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new CreateLabelStep(3, "A", "l3", "received by the peer"),
            Pull(4, "B", "A"),
            new PutBackStep(5, "b2"),
            new ConfigurePeerStep(6, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(7, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(8, "A", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(9, "A", "B", "None") { PrunedChanges = 1 },
            new TakeBackupStep(10, "A", "b10"),
            new LinkStep(11, "A", "B", false),
            new RestoreBackupStep(12, "b10", false, false, true, false, null),
            new LinkStep(13, "A", "B", true),
            new EnableReplicationStep(14, "A", false),
            new CreateLabelStep(15, "A", "l15", "refused"),
            new ConvergeStep(16),
        ])),
        // I-10 at the call of a completion: the backup of C-156 restored to rejoin with B out of reach, so that the restore adopts and waits for its mark. B's answer to the completion names another change
        // at the log start of the stream the restore retired.
        ("i10-a-completion-meets-the-log-start-alone", new History(12220UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new CreateLabelStep(3, "A", "l3", "received by the peer"),
            Pull(4, "B", "A"),
            new PutBackStep(5, "b2"),
            new ConfigurePeerStep(6, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(7, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(8, "A", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(9, "A", "B", "None") { PrunedChanges = 1 },
            new TakeBackupStep(10, "A", "b10"),
            new LinkStep(11, "A", "B", false),
            new RestoreBackupStep(12, "b10", true, false, true, false, null),
            new LinkStep(13, "A", "B", true),
            new CompleteRestoreStep(14, "A"),
            new ConvergeStep(15),
        ])),
        // K-1: "the transaction that prunes writes it with the rows it removes, so that no state of the database has the one without the other". A exports a seed while it prunes its log to its head.
        // Wherever the export falls beside the prune, A holds the row there or the log start, so the seed names the change its starting cursor stands at (C-158), and the seeded site's log start does.
        ("k1-a-prune-beside-the-export-of-a-seed", new History(12221UL, true,
        [
            new SettleStep(1, 20),
            new CreateLabelStep(2, "A", "l2", "the head"),
            new SettleStep(3, 20),
            new ClockChangeStep(4, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(5, 20),
            new RaceStep(8, new RunJobStep(6, "A", SiteJob.ChangeLogPruning), new ExportSeedStep(7, "A", "e7"), 1, 7L),
            new SeedSiteStep(9, "e7", "B", false, null),
            new ConvergeStep(10),
        ])),
        // K-4, K-1: an acknowledgement "counts for nothing where the instance that gave it is no longer the peer's current one as this site knows it". B#1 has acknowledged 7 of A's changes. B#2, restored
        // with A out of reach and opened degraded, has asked A for nothing yet, and A learns of it by its own pull (8). A then deregisters B and prunes: the number is 8, those and the deregistration, and
        // not 1.
        ("c165-the-instance-that-acknowledged-is-no-longer-current", new History(12222UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "B", "b2"),
            new LinkStep(3, "A", "B", false),
            new RestoreBackupStep(4, "b2", true, false, true, true, null),
            new CompleteRestoreStep(5, "B"),
            new LinkStep(7, "A", "B", true),
            Pull(8, "A", "B"),
            new ConfigurePeerStep(9, "A", "B", PeerAction.Deregister),
            new ClockChangeStep(10, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(11, "A", SiteJob.ChangeLogPruning),
            new RegisterPeerStep(12, "A", "B", "None") { PrunedChanges = 8, PrunedOff = -7 },
            new RegisterPeerStep(13, "A", "B", "None") { PrunedChanges = 8 },
            new ConvergeStep(14),
        ])),
        // C-196, K-4 (decision 153): B has deregistered A. A's pull is refused while A deregisters B: where A had done so by the time it records the refusal, it records nothing of it. It writes, registers
        // B again and still writes; its next pull is refused, which fences it, with the alert. Once B has registered it again, a pull that completes lifts the fence.
        ("c196-a-refusal-as-deregistered-beside-the-deregistration", new History(12223UL, false,
        [
            new SettleStep(1, 20),
            new ConfigurePeerStep(2, "B", "A", PeerAction.Deregister),
            new RaceStep(5, Pull(3, "A", "B"), new ConfigurePeerStep(4, "A", "B", PeerAction.Deregister), 1, 3L),
            new CreateLabelStep(6, "A", "l6", "without the peer"),
            new RegisterPeerStep(7, "A", "B", "None"),
            new CreateLabelStep(8, "A", "l8", "registered again"),
            Pull(9, "A", "B"),
            new RegisterPeerStep(10, "B", "A", "None"),
            Pull(11, "A", "B"),
            new CreateLabelStep(12, "A", "l12", "the fence lifted"),
            new ConvergeStep(13),
        ])),
        // K-4 (decision 153 (1)), the other refusal: A has never registered B. It raises an alert and fences nothing (K-4); where B has deregistered A by the time it records it, no alert stands.
        ("c196-a-refusal-as-not-registered-beside-the-deregistration", new History(12224UL, false,
        [
            new RaceStep(3, Pull(1, "B", "A"), new ConfigurePeerStep(2, "B", "A", PeerAction.Deregister), 1, 3L),
            new CreateLabelStep(4, "B", "l4", "without the peer"),
            new ConvergeStep(5),
        ]) { Unregistered = true }),
        // K-4 (decision 153 (5)): an alert of a refusal as not registered that stands when the site deregisters the peer ends with it, and does not stand again from a registration on, since that starts
        // the peer with no report, "its last refusal" among what is gone: the next exchange raises it.
        ("k4-the-alert-of-a-refusal-as-not-registered-ends-with-the-deregistration", new History(12229UL, false,
        [
            Pull(1, "B", "A"),
            new ConfigurePeerStep(2, "B", "A", PeerAction.Deregister),
            new RegisterPeerStep(3, "B", "A", "None"),
            Pull(4, "B", "A"),
            new ConvergeStep(5),
        ]) { Unregistered = true }),
        // K-4 (decision 155): an enabling that finds, when it comes to its transaction, that the site has deregistered the peer meanwhile goes on as at a site with no peer, "whatever became of its call". Here
        // B's current incarnation answers it, and holds a label that A lacks: a mark taken from that answer could never be reached. A opens, writes, and registers B again.
        ("k4-an-enabling-answered-beside-the-deregistration", new History(12225UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new RestoreBackupStep(3, "b2", false, false, true, false, null),
            new CreateLabelStep(4, "B", "l4", "more than the site holds"),
            new RaceStep(7, new EnableReplicationStep(5, "A", false), new ConfigurePeerStep(6, "A", "B", PeerAction.Deregister), 1, 3L),
            new CreateLabelStep(8, "A", "l8", "without the peer"),
            new RegisterPeerStep(9, "A", "B", "None"),
            new SettleStep(10, 20),
            new ConvergeStep(11),
        ])),
        // K-4 (decision 155), a call that is not answered: B is out of reach. Where the peer is still registered at the enabling's transaction the site stays open isolated (I-6); here it goes on.
        ("k4-an-enabling-unanswered-beside-the-deregistration", new History(12226UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new RestoreBackupStep(3, "b2", false, false, true, false, null),
            new LinkStep(4, "A", "B", false),
            new RaceStep(7, new EnableReplicationStep(5, "A", false), new ConfigurePeerStep(6, "A", "B", PeerAction.Deregister), 1, 3L),
            new LinkStep(8, "A", "B", true),
            new RegisterPeerStep(9, "A", "B", "None"),
            new SettleStep(10, 20),
            new ConvergeStep(11),
        ])),
        // K-4 (decisions 153 (4) and 155), a call that is refused: B has deregistered A. The enabling records nothing of the refusal, and goes on.
        ("k4-an-enabling-refused-beside-the-deregistration", new History(12227UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new RestoreBackupStep(3, "b2", false, false, true, false, null),
            new ConfigurePeerStep(4, "B", "A", PeerAction.Deregister),
            new RaceStep(7, new EnableReplicationStep(5, "A", false), new ConfigurePeerStep(6, "A", "B", PeerAction.Deregister), 1, 3L),
            new CreateLabelStep(8, "A", "l8", "without the peer"),
            new RegisterPeerStep(9, "A", "B", "None"),
            new ConvergeStep(11),
        ])),
        // K-4 (decision 155), a call that an instance answers that the site knows to be an older one, B#1, with B#2 out of reach: where the peer is still registered that is no answer, and the site stays open
        // isolated (I-6); here it goes on.
        ("k4-an-enabling-an-older-instance-answers-beside-the-deregistration", new History(12228UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "B", "b2"),
            new RestoreBackupStep(3, "b2", true, false, false, false, null),
            new SettleStep(4, 20),
            new TakeBackupStep(5, "A", "b5"),
            new StopInstanceStep(6, "B"),
            new RestoreBackupStep(7, "b5", false, false, true, false, null),
            new RaceStep(10, new EnableReplicationStep(8, "A", false), new ConfigurePeerStep(9, "A", "B", PeerAction.Deregister), 1, 3L),
            new StartInstanceStep(11, "B"),
            new RegisterPeerStep(12, "A", "B", "None"),
            new SettleStep(13, 20),
            new ConvergeStep(14),
        ])),
        // C-164, its last sentence, of a stream whose incarnation the older instance does not know (I-5): A#1, put back to before it held the row of B's site, whose creation B has pruned since, can
        // never learn of B#2's restore (its Site row's update waits for good). It alone has received B#2's label; B#2 is put back, gives the sequence to another label, and is backed up and restored
        // as B#3, which deregisters A and registers it again. Asked by B#3, A#1 reports the stream as one it does not know: the alert is raised at once, with no report of A#2 since the registration.
        ("c164-another-change-of-a-stream-the-older-instance-does-not-know", new History(12230UL, true,
        [
            new RegisterPeerStep(1, "A", "B", "None"),
            new TakeBackupStep(2, "A", "a2"),
            new SettleStep(3, 20),
            new TakeBackupStep(4, "A", "a4"),
            new RestoreBackupStep(5, "a4", true, false, false, false, null),
            new SettleStep(6, 20),
            new ClockChangeStep(7, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(8, 20),
            new RunJobStep(9, "B", SiteJob.ChangeLogPruning),
            new PutBackStep(10, "a2"),
            new TakeBackupStep(11, "B", "b11"),
            new RestoreBackupStep(12, "b11", true, false, true, false, null),
            Pull(13, "A", "B"),
            Pull(14, "B", "A"),
            new TakeBackupStep(15, "B", "b15"),
            new CreateLabelStep(16, "B", "l16", "received by the older instance"),
            Pull(17, "A#1", "B"),
            new PutBackStep(18, "b15"),
            new CreateLabelStep(19, "B", "l19", "another change there"),
            new TakeBackupStep(20, "B", "b20"),
            new RestoreBackupStep(21, "b20", true, false, true, false, null),
            new ConfigurePeerStep(22, "B", "A", PeerAction.Deregister),
            new RegisterPeerStep(23, "B", "A", "None"),
            Pull(24, "B", "A#1"),
            new ConvergeStep(25),
        ]) { Unregistered = true }),
        // K-1, D-7: "a row held beyond the stream's head, such as a forged change, is no part of the stream": A's project is forged to B a second time, at a place in A's stream that A never reaches.
        // B prunes the forged change with the rest once it is old, and its log start of A's stream is the last change it received of it.
        ("k1-a-forged-change-beyond-the-head-moves-no-log-start", new History(12231UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new SettleStep(2, 20),
            new ForgeStep(3, "B", "c1.0", "Other"),
            new ClockChangeStep(4, null, "Elapse", 7862400L, false, 0L),
            new SettleStep(5, 20),
            new RunJobStep(6, "B", SiteJob.ChangeLogPruning),
            new CreateLabelStep(7, "A", "l7", "after the prune"),
            new SettleStep(8, 20),
            new ConvergeStep(9),
        ])),
        // G-7 (decision 158, (b) and (c)): "An entry names a source and a space and no generation: it asks for the vectors, in that space, of the generation that is the source's lexically active
        // one (P-8) when they are published." B's pass queues A's source while n8 is active; n11 becomes active. B's own vectors of n8 take nothing off, and those of n11 take the entry off.
        ("g7-vectors-of-the-generation-before-leave-the-source-due", new History(12232UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreateChunkingConfigurationStep(2, "A", "k2", 0),
            new CreateEmbeddingSpaceStep(3, "A", "s3", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(4, "A", "f4", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s3"),
            new SettleStep(5, 20),
            new SetEmbeddingRoleStep(6, "B", "s3", "f4", EmbeddingSpaceRole.Active),
            new CreatePageStep(7, "A", "g7", "r7", "p1", null, "two generations"),
            new PublishGenerationStep(8, "A", "n8", "r7", "g7", 1, 1, "k2", ["chunk one", "chunk two"]),
            new SettleStep(9, 20),
            new RunJobStep(10, "B", SiteJob.EmbeddingReconciler),
            new PublishGenerationStep(11, "A", "n11", "r7", "g7", 2, 1, "k2", ["chunk one", "chunk three"]),
            new SettleStep(12, 20),
            new PublishEmbeddingsStep(13, "B", "r7", "g7", "n8", "s3", false, 0),
            new PublishEmbeddingsStep(14, "B", "r7", "g7", "n11", "s3", false, 1),
            new ConvergeStep(15),
        ])),
        // G-7 (decision 158, (a)): the second of two generations is active already when B's pass queues the source. B's own vectors of the first take nothing off, and the next pass, which decides
        // anew, queues the source again.
        ("g7-vectors-of-the-first-of-two-generations-leave-the-source-due", new History(12233UL, false,
        [
            new CreateProjectStep(1, "A", "p1", "ops"),
            new CreateChunkingConfigurationStep(2, "A", "k2", 0),
            new CreateEmbeddingSpaceStep(3, "A", "s3", ModelBackend.Builtin, "model-0", 8),
            new CreateModelProfileStep(4, "A", "f4", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s3"),
            new SettleStep(5, 20),
            new SetEmbeddingRoleStep(6, "B", "s3", "f4", EmbeddingSpaceRole.Active),
            new CreatePageStep(7, "A", "g7", "r7", "p1", null, "two generations"),
            new PublishGenerationStep(8, "A", "n8", "r7", "g7", 1, 1, "k2", ["chunk one", "chunk two"]),
            new PublishGenerationStep(9, "A", "n9", "r7", "g7", 2, 1, "k2", ["chunk one", "chunk three"]),
            new SettleStep(10, 20),
            new RunJobStep(11, "B", SiteJob.EmbeddingReconciler),
            new PublishEmbeddingsStep(12, "B", "r7", "g7", "n8", "s3", false, 0),
            new RunJobStep(13, "B", SiteJob.EmbeddingReconciler),
            new PublishEmbeddingsStep(14, "B", "r7", "g7", "n9", "s3", false, 1),
            new ConvergeStep(15),
        ])),

        // C-162 (K-1, K-4, I-7), its second half, met by seeds 107,933 and 108,489: B deregisters A before A has received anything (3), prunes by age all it wrote (5) and registers A again (6),
        // acknowledging what that asks. A's pull (7) is answered and can bring no change: A raises the alert of pruned history, "also where it has not registered the other".
        ("c162-pruned-history-at-a-site-that-has-registered-no-peer", new History(12234UL, true,
        [
            new CreateLabelStep(1, "B", "l1", "one"),
            new CreateLabelStep(2, "B", "l2", "two"),
            new ConfigurePeerStep(3, "B", "A", PeerAction.Deregister),
            new ClockChangeStep(4, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(5, "B", SiteJob.ChangeLogPruning),
            // B's three changes of its initialisation, its two labels and the deregistration.
            new RegisterPeerStep(6, "B", "A", "None") { PrunedChanges = 6 },
            Pull(7, "A", "B"),
        ])
        { Unregistered = true }),

        // K-1, I-7 (decision 167), C-162's clause for a site that holds the row: the same with one answered pull of A first (1), which brings it B's Site row, and none while B has it deregistered (4).
        // The next pull (8) is answered and can bring nothing: the alert is raised at a site that has never registered its peer. No pull was refused, so no fence is in question.
        ("c162-pruned-history-at-a-site-that-holds-the-row-and-never-registered-its-peer", new History(12235UL, true,
        [
            Pull(1, "A", "B"),
            new CreateLabelStep(2, "B", "l2", "one"),
            new CreateLabelStep(3, "B", "l3", "two"),
            new ConfigurePeerStep(4, "B", "A", PeerAction.Deregister),
            new ClockChangeStep(5, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(6, "B", SiteJob.ChangeLogPruning),
            // A's one request acknowledged nothing: B's three changes of its initialisation, its two labels and the deregistration.
            new RegisterPeerStep(7, "B", "A", "None") { PrunedChanges = 6 },
            Pull(8, "A", "B"),
        ])
        { Unregistered = true }),

        // X-3 (decision 166): "every peer's applied watermark has to have passed each, and the minimum age has to have passed since each", and "No applied watermark passes a delete record whose
        // coordinates are no part of their stream as this site holds it". B, which wrote the delete of g2, is handed a second copy of it at other coordinates, above all it has written: its retention
        // purges nothing, however long it waits.
        ("x3-a-second-copy-of-a-delete-at-the-site-that-wrote-it", new History(12236UL, false,
        [
            .. PageDeletedAtB,
            new ForgeStep(6, "B", "c4.0", "Other"),
            .. NinetyOneDaysOn(7),
            new RunJobStep(9, "B", SiteJob.Retention),
        ])),
        // The same at the site that received the delete: the copy is in its peer's stream, above what it has received of it, and nothing shows that the peer has seen it (K-1, D-5).
        ("x3-a-second-copy-of-a-delete-at-the-site-that-received-it", new History(12237UL, false,
        [
            .. PageDeletedAtB,
            new ForgeStep(6, "A", "c4.0", "Other"),
            .. NinetyOneDaysOn(7),
            new RunJobStep(9, "A", SiteJob.Retention),
        ])),
        // One such record alone: with its counter at the largest value the copy is later than the delete it was made from, and is the page's latest. It claims the stream of B, which is current with A and
        // has acknowledged all of its own stream that A holds (K-1): "nothing that a peer acknowledges of the stream, or has written in it where the stream is its own (K-1), shows that the peer has seen
        // that record".
        ("x3-a-forged-delete-alone-the-latest-in-the-stream-of-the-peer", new History(12247UL, false,
        [
            .. PageDeletedAtB,
            new ForgeStep(6, "A", "c4.0", "MaximalCounter"),
            .. NinetyOneDaysOn(7),
            new RunJobStep(9, "A", SiteJob.Retention),
        ])),
        // "The purge can still come from a site that does not hold the record": A's retention purges the page (9), and B, which holds the copy, purges it on A's word (10).
        ("x3-the-purge-comes-from-the-site-without-the-second-copy", new History(12238UL, false,
        [
            .. PageDeletedAtB,
            new ForgeStep(6, "B", "c4.0", "Other"),
            .. NinetyOneDaysOn(7),
            new RunJobStep(9, "A", SiteJob.Retention),
            new SettleStep(10, 20),
            new ConvergeStep(11),
        ])),

        // X-3, P-9 (decision 163): A starts on another rule version and on its own again, and its last pull counts no more. Here that is not all: the window of that pull has passed too (11), "a pull
        // from it has completed within the freshness window". Its retention (12) purges nothing for either reason, and once a pull has completed it does (14).
        ("x3-a-start-on-another-rule-version-and-a-pull-too-long-ago", new History(12239UL, false,
        [
            .. PageDeletedAtB,
            .. NinetyOneDaysOn(6),
            new SetBuildStep(8, "A", "Rules:2:1"),
            new SetBuildStep(9, "A", "Current"),
            new ClockChangeStep(11, null, "Elapse", 600L, false, 0L),
            new RunJobStep(12, "A", SiteJob.Retention),
            Pull(13, "A", "B"),
            new RunJobStep(14, "A", SiteJob.Retention),
            new ConvergeStep(15),
        ])),
        // The same where a change of the peer waits: "nothing from that peer is buffered". B's clock is an hour ahead, so its label waits at A for skew, and goes on waiting over the two starts.
        ("x3-a-start-on-another-rule-version-and-a-change-that-waits", new History(12240UL, false,
        [
            .. PageDeletedAtB,
            .. NinetyOneDaysOn(6),
            new ClockChangeStep(8, "B", "Elapse", 3600L, false, 0L),
            new CreateLabelStep(9, "B", "l9", "waits"),
            Pull(10, "A", "B"),
            new SetBuildStep(11, "A", "Rules:2:1"),
            new SetBuildStep(12, "A", "Current"),
            new RunJobStep(13, "A", SiteJob.Retention),
            new ClockChangeStep(14, "A", "Elapse", 3600L, false, 0L),
            Pull(15, "A", "B"),
            new RunJobStep(16, "A", SiteJob.Retention),
            new ConvergeStep(17),
        ])),

        // K-2 (decision 165 (1)): "Where its restore or seed load has stopped at pruned history it reports that step, with the incarnation where one was adopted, and no refusal, as a completion there
        // does". A adopts with B out of reach, and B, back, has pruned the label that the replay needs: the handshake (12) stops it.
        ("k2-an-enabling-where-the-restore-stopped-at-pruned-history-after-its-adoption", new History(12241UL, false,
        [
            .. PendingBesideAPeerThatMayPrune(),
            new RunJobStep(11, "B", SiteJob.ChangeLogPruning),
            Pull(12, "A", "B"),
            new CompleteRestoreStep(13, "A"),
            new EnableReplicationStep(14, "A", false),
        ])),
        // The same where B's answer to the load's call shows it (9), before A has adopted anything.
        ("k2-an-enabling-where-the-restore-stopped-at-pruned-history-before-its-adoption", new History(12242UL, false,
        [
            .. LabelPrunedAtB,
            new RestoreBackupStep(9, "b3", true, false, true, false, null),
            new CompleteRestoreStep(10, "A"),
            new EnableReplicationStep(11, "A", false),
        ])),
        // K-2, I-7 (decision 168 (3)): an enabling at a site open isolated that the check refuses "reports the step of pruned history, with the incarnation that the site goes on writing under, and no
        // refusal: nothing is wrong with the command, and the site stays open isolated". The next one asks again, and is answered the same.
        ("k2-an-enabling-at-a-site-open-isolated-that-the-check-refuses", new History(12243UL, false,
        [
            .. LabelPrunedAtB,
            new RestoreBackupStep(9, "b3", false, false, true, false, null),
            new EnableReplicationStep(10, "A", false),
            new CreateLabelStep(11, "A", "l11", "under the same incarnation"),
            new EnableReplicationStep(12, "A", false),
        ])),

        // K-4, K-1 (decision 165 (2)), C-163 at a site that holds no row of its peer's site: A has registered B, whose stream begins after its Site row's creation. The alert of pruned history (7)
        // ends with the deregistration (8) and "stands again from the registration on" (9), "where it rested on what the instance that reported last ... has pruned of the stream it writes under".
        ("c163-registered-again-without-the-row-of-the-peer", new History(12244UL, true,
        [
            new CreateLabelStep(1, "B", "l1", "one"),
            new RegisterPeerStep(2, "A", "B", "None"),
            new ConfigurePeerStep(3, "B", "A", PeerAction.Deregister),
            new ClockChangeStep(4, null, "Elapse", 7862400L, false, 0L),
            new RunJobStep(5, "B", SiteJob.ChangeLogPruning),
            // B's three changes of its initialisation, its label and the deregistration.
            new RegisterPeerStep(6, "B", "A", "None") { PrunedChanges = 5 },
            Pull(7, "A", "B"),
            new ConfigurePeerStep(8, "A", "B", PeerAction.Deregister),
            new RegisterPeerStep(9, "A", "B", "None"),
            Pull(10, "A", "B"),
        ])
        { Unregistered = true }),

        // K-1, K-4 (decision 168 (2)), C-163 at a site that holds the row: the alert rests on the report of an instance that was B's current one when it gave it, and that A#2 knows by now as an older
        // one. What B#1 has pruned of the stream it writes under raises the alert after B#2's report too (17), and from a registration again on (20).
        ("c163-the-word-of-an-instance-learned-later-to-be-an-older-one", new History(12245UL, false,
        [
            .. WordOfAnOlderInstanceInTheBackup,
            new StopInstanceStep(15, "B#1"),
            new RestoreBackupStep(16, "b10", true, true, true, false, null),
            Pull(17, "A", "B"),
            new CompleteRestoreStep(18, "A"),
            new ConfigurePeerStep(19, "A", "B", PeerAction.Deregister),
            new RegisterPeerStep(20, "A", "B", "None"),
        ])),
        // "What the older one says later of that stream takes the place of what it said of it before": B#1, put back to before it pruned anything (15), serves everything it holds and says so in a
        // handshake (18) before B#2 has reported: the alert ends there, and B#2's report (19) brings none of the first word.
        ("c163-the-later-word-of-an-instance-learned-later-to-be-an-older-one", new History(12246UL, false,
        [
            .. WordOfAnOlderInstanceInTheBackup,
            new PutBackStep(15, "b3"),
            new RestoreBackupStep(16, "b10", true, true, true, false, null),
            new LinkStep(17, "A", "B#1", true),
            new PullStep(18, "A", "B#1", "Handshake", [], 0, 0L, null, false, null),
            Pull(19, "A", "B"),
        ])),
        // The word of B#1 beside a report of B#2 that shows the same gap, since B#2 holds B#1's stream from where B#1 pruned it: K-1 keeps that word "where this site has not received every change below that",
        // whatever the newer one shows. Then the report goes. Here by a registration again: what B's "current incarnation reported last is gone", and what "an older instance of the peer said of the stream
        // it writes under (K-1) stays with the peer's row, and its alert stands from the registration on" (K-4). Drawn as seed 107,861.
        ("c163-registered-again-beside-an-older-word-that-the-report-showed-too", new History(12248UL, false,
        [
            .. WordOfAnOlderInstanceBesideAReportThatShowsItToo,
            new ConfigurePeerStep(12, "A", "B", PeerAction.Deregister),
            new RegisterPeerStep(13, "A", "B", "None"),
        ])),
        // The same, and the report goes by the next one: B is seeded from A, which holds nothing of what B#1 pruned, so that B#3 shows no gap ("the newer one may never show it", K-1). A still lacks what B#1
        // wrote, up to the fence it knows. Drawn as seeds 108,064 and 108,544.
        ("c163-a-peer-seeded-from-the-site-that-holds-an-older-word", new History(12249UL, false,
        [
            .. WordOfAnOlderInstanceBesideAReportThatShowsItToo,
            new ExportSeedStep(12, "A", "e12"),
            new SeedSiteStep(13, "e12", "B", false, null),
            Pull(14, "A", "B"),
        ])),
    ];

    /// <summary>A project and a page at A, settled; the page deleted at B, settled. Steps 1 to 5, the delete being c4.0.</summary>
    private static Step[] PageDeletedAtB =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new CreatePageStep(2, "A", "g2", "r2", "p1", null, "text"),
        new SettleStep(3, 20),
        new DeleteStep(4, "B", "g2"),
        new SettleStep(5, 20),
    ];

    /// <summary>
    /// X-3 (decision 166): the product purges the page at a site that holds a second copy of its delete at other coordinates, with the same HLC or with another (<paramref name="copied"/>), and the model does not. The lines are all that follows from one purge: the
    /// page and its revision go, with their log rows' content, and the purge and its audit event stand at the two next sequences of the stream that the site writes under.
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    private static Parting PurgedBesideASecondCopy(string site, string stream, int purge, string? copied = null)
    {
        const string Start = "2026-01-01T00:00:00.0000000", Now = "2026-04-02T00:00:00.0000000", Deleted = "1767225600000.4@siteB/#3", Applied = "ChangeDisposition{DiscardStep=null, Kind=Applied, Rejection=null}";
        const string OfThePage = "PurgeScope{Entities=[Page:#24], IsEmpty=false}", OfTheRevision = "PurgeScope{Entities=[Page:#24, PageRevision:#25], IsEmpty=false}", Created = "1767225600000.3@siteA/#1";
        const string Graph = "RevisionGraphFields{MergedFrom=[], Owner=Page:#24, Parent=null}", Nothing = "PurgeScope{Entities=[], IsEmpty=true}";
        var copy = copied ?? Deleted;
        string hlc = "1775088000000.0@" + stream, ofA = site == "siteA" ? "null" : Applied, ofB = site == "siteA" ? Applied : "null";

        static string Delete(string at, string origin) => $"ContentDeleteRecord{{CreatedAt={Start}, DeletedHeads=[#25], DeletedHlc={at}, Origin={origin}}}";

        // The latest delete stands first, and of two with one HLC the one at the lower coordinates.
        string first = Delete(Deleted, "siteB/#3#4"), second = Delete(copy, "siteB/#3#forged"), deletes = copied is null ? $"{first}, {second}" : $"{second}, {first}";

        // One row of the log: its name and place, when it was written, what it says, and the form it is kept in.
        static string Row(string place, string when, string what, string scope, string held, string disposition) => $"{place} {when} {what} {held.Replace("SCOPE", scope, StringComparison.Ordinal)} {Start} rt00:00:00 {disposition}";
        static string Stub(string graph) => $"stub true scope SCOPE deps [] actor null graph {graph} removal null root null purged null payload none blobs [] Stub";
        static string Whole(string dependency, string graph) => $"stub false scope SCOPE deps [{dependency}] actor admin graph {graph} removal null root null purged null payload held blobs [] Whole";

        return new("D166-purged-beside-a-second-copy-of-its-delete", 9,
        [
            "outcome.PurgesIssued[] = Page:#24",
            "State.Projections.Content = {}",
            "State.Projections.Sources = {}",
            "State.Projections.Tree = {}",
            $"State.Registers.AuditEvents[?1] = AuditEventView{{Action=\"RetentionPurge\", AuditEvent=AuditEvent:?1, Class=Administrative, Hlc={hlc}, Origin={stream}#{purge + 1}, Site={site}, Target=Page:#24}}",
            "State.Registers.Pages = {}",
            $"State.Registers.PurgeSet[#24] = PurgeRecord{{ActorId=jobs, Entity=Page:#24, Expunge=null, Expunged=false, Origin={stream}#{purge}, PurgedHlc={hlc}, Reason=Retention, Stub=null}}",
            "State.Registers.Revisions = {}",
            "Report.HlcAheadOfWallClock = 00:00:00",
            .. site == "siteA" ? ["Report.OldestHeldBackByPeer[siteB] = 00:00:00"] : Array.Empty<string>(),
            $"Replication.LastHlc = {hlc}",
            Row($"#22 siteA/#1#9 {Created}", Start, "Page:#24 Page.Create", OfThePage, Stub("null"), ofA),
            Row($"#23 siteA/#1#10 {Created}", Start, "PageRevision:#25 PageRevision.AddRevision", OfTheRevision, Stub(Graph), ofA),
            Row($"#26 siteB/#3#4 {Deleted}", Start, "Page:#24 Page.Delete", OfThePage, Stub("null"), ofB),
            $"?1 {stream}#{purge} {hlc} {Now} Page:#24 Page.Purge stub false scope {Nothing} deps [] actor jobs graph null removal RemovalVersion{{Value=1}} root Page:#24 purged null payload held blobs [] Whole {Now} rt91.00:00:00 null",
            $"?2 {stream}#{purge + 1} {hlc} {Now} AuditEvent:?3 AuditEvent.Create stub false scope {Nothing} deps [] actor jobs graph null removal null root null purged null payload held blobs [] Whole {Now} rt91.00:00:00 null",
            Row($"?4 siteB/#3#forged {copy}", Start, "Page:#24 Page.Delete", OfThePage, Stub("null"), Applied),
            "Removals = [RowRemoval{Cause=Purge, PurgedEntity=Page:#24, Row=Page:#24, Table=\"-\"}, RowRemoval{Cause=Purge, PurgedEntity=Page:#24, Row=PageRevision:#25, Table=\"-\"}]",
        ],
        [
            "outcome.PurgesIssued = []",
            "State.Projections.Content[#24] = ContentProjection{CurrentRevision=PageRevision:#25, EffectiveHeads=[#25], IsDeleteConflicted=false, IsDeleted=true, IsInConflict=false, IsOrphaned=false}",
            "State.Projections.Sources[#25] = SourceProjection{EmbeddableIn=[], IsCurrent=true, IsLive=false, LexicallyActiveGeneration=null, Root=Page:#24, Source=PageRevision:#25}",
            "State.Projections.Tree[#24] = TreeProjection{IsDisplaced=false, Parent=null}",
            $"State.Registers.Pages[#24] = PageView{{Deletes=[{deletes}], Origin=siteA/#1#9, Page=Page:#24, Position=\"\"@{Created}, ProjectId=Project:#21@{Created}, "
                + $"ProjectIdOrigin=siteA/#1#9, RequestedParent=null@{Created}, RestoreHlc=null, Title=\"Page g2\"@{Created}}}",
            "State.Registers.PurgeSet = {}",
            $"State.Registers.Revisions[#25] = RevisionView{{Author=Principal:admin, BlobHash=null, Comment=null, Content=\"text\", FileName=null, Hlc={Created}, IsStub=false, MediaType=null, MergedFrom=[], "
                + "Origin=siteA/#1#10, Owner=Page:#24, Parent=null, Revision=PageRevision:#25, SizeBytes=null, Summary=null}",
            "Report.HlcAheadOfWallClock = -91.00:00:00",
            .. site == "siteA" ? ["Report.OldestHeldBackByPeer = {}"] : Array.Empty<string>(),
            $"Replication.LastHlc = {copy}",
            Row($"#22 siteA/#1#9 {Created}", Start, "Page:#24 Page.Create", OfThePage, Whole("Project:#21", "null"), ofA),
            Row($"#23 siteA/#1#10 {Created}", Start, "PageRevision:#25 PageRevision.AddRevision", OfTheRevision, Whole("Page:#24", Graph), ofA),
            Row($"#26 siteB/#3#4 {Deleted}", Start, "Page:#24 Page.Delete", OfThePage, Whole("PageRevision:#25", "null"), ofB),
            Row($"?1 siteB/#3#forged {copy}", Start, "Page:#24 Page.Delete", OfThePage, Whole("PageRevision:#25", "null"), Applied),
            "Removals = []",
        ]);
    }

    /// <summary>The clocks 91 days on, and a settling, so that each site is current with the other. Two steps.</summary>
    private static Step[] NinetyOneDaysOn(int first) => [new ClockChangeStep(first, null, "Elapse", 7862400L, false, 0L), new SettleStep(first + 1, 20)];

    /// <summary>A is backed up (b3), B writes a label that A receives, and B prunes it by age. Steps 1 to 8.</summary>
    private static Step[] LabelPrunedAtB =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new TakeBackupStep(3, "A", "b3"),
        new CreateLabelStep(4, "B", "l4", "pruned"),
        new SettleStep(5, 20),
        .. NinetyOneDaysOn(6),
        new RunJobStep(8, "B", SiteJob.ChangeLogPruning),
    ];

    /// <summary>
    /// The history of decision 168 (2), to the loss of the first two instances: B deregisters A, writes, prunes that by age and registers A again; A pulls, shows the alert and is backed up (b10). B is
    /// restored beside itself from before those writes (b3). A hears of B#2 (12), and then B#1, which learns from A that it is retired, fences itself and says so in its answer (13); B#2 hears of that
    /// fence from A (14). Steps 1 to 14.
    /// </summary>
    private static Step[] WordOfAnOlderInstanceInTheBackup =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new TakeBackupStep(3, "B", "b3"),
        new ConfigurePeerStep(4, "B", "A", PeerAction.Deregister),
        new CreateLabelStep(5, "B", "l5", "pruned"),
        new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
        new RunJobStep(7, "B", SiteJob.ChangeLogPruning),
        // The deregistration and the label: A has acknowledged what came before.
        new RegisterPeerStep(8, "B", "A", "None") { PrunedChanges = 2 },
        Pull(9, "A", "B"),
        new TakeBackupStep(10, "A", "b10"),
        new RestoreBackupStep(11, "b3", true, false, false, false, null),
        Pull(12, "A", "B"),
        new LinkStep(21, "A", "B#1", true),
        Pull(13, "A", "B#1"),
        Pull(14, "B", "A"),
    ];

    /// <summary>
    /// B deregisters A, writes, prunes that by age and registers A again; A pulls and shows the alert on the word of B#1. B is then backed up and restored in its own place, so that B#2 holds B#1's stream
    /// from where B#1 pruned it, and A hears of B#2, whose report shows the same gap. Steps 1 to 11.
    /// </summary>
    private static Step[] WordOfAnOlderInstanceBesideAReportThatShowsItToo =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new ConfigurePeerStep(3, "B", "A", PeerAction.Deregister),
        new CreateLabelStep(4, "B", "l4", "pruned"),
        new ClockChangeStep(5, null, "Elapse", 7862400L, false, 0L),
        new RunJobStep(6, "B", SiteJob.ChangeLogPruning),
        // The deregistration and the label: A has acknowledged what came before.
        new RegisterPeerStep(7, "B", "A", "None") { PrunedChanges = 2 },
        Pull(8, "A", "B"),
        new TakeBackupStep(9, "B", "b9"),
        new RestoreBackupStep(10, "b9", true, false, true, false, null),
        Pull(11, "A", "B"),
    ];

    /// <summary>C-138 (decision 98), with and without the acknowledgement of opening degraded.</summary>
    private static PullStep Pull(int id, string puller, string responder) => new(id, puller, responder, "Everything", [], 0, 0L, null, false, null);

    private static Step[] C138(bool degraded) =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new TakeBackupStep(3, "B", "b3"),
        new RestoreBackupStep(4, "b3", true, false, false, false, null),
        new TakeBackupStep(5, "A", "b5"),
        new CreatePageStep(6, "A", "g6", "r6", "p1", null, "kept"),
        new PullStep(7, "B", "A", "Everything", [], 0, 0L, null, false, null),
        new TakeBackupStep(8, "A", "b8"),
        new PutBackStep(9, "b5"),
        new CreatePageStep(10, "A", "g10", "r10", "p1", null, "written after going back"),
        new PullStep(11, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
        new PullStep(12, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new LinkStep(13, "A", "B", false),
        new RestoreBackupStep(14, "b8", true, true, true, degraded, null),
        new PullStep(15, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
        new CompleteRestoreStep(16, "A"),
        new LinkStep(17, "A", "B", true),
        new PullStep(18, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new CompleteRestoreStep(19, "A"),
        new ConvergeStep(20),
    ];

    /// <summary>
    /// As the product's tests' derived setup: a space and profile, an active configuration, a project with a page (g1,
    /// revision r1) at A, and the space served at A, and at B where asked. Steps 1 to 11 (to 10 where B serves nothing).
    /// </summary>
    private static Step[] DerivedSetup(bool servedAtB) =>
    [
        new SettleStep(1, 20),
        new CreateEmbeddingSpaceStep(2, "A", "s1", ModelBackend.Builtin, "model-0", 8),
        new CreateModelProfileStep(3, "A", "f1", "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", "s1"),
        new CreateChunkingConfigurationStep(4, "A", "k1", 0),
        new SetActiveConfigurationStep(5, "A", "k1"),
        new CreateProjectStep(6, "A", "p1", "ops"),
        new CreatePageStep(7, "A", "g1", "r1", "p1", null, "page text"),
        new SettleStep(8, 20),
        new SetEmbeddingRoleStep(9, "A", "s1", "f1", EmbeddingSpaceRole.Active),
        .. servedAtB ? [new SetEmbeddingRoleStep(10, "B", "s1", "f1", EmbeddingSpaceRole.Active), new SettleStep(11, 20)] : new Step[] { new SettleStep(10, 20) },
    ];

    /// <summary>
    /// A#2 is restored beside A#1 and heard of by B; A#3, from the same backup and a minute later, with B out of reach; then B answers the completion, or the enabling, of A#3.
    /// </summary>
    private static Step[] OwnIncarnationInTheAnswer(bool enabling) =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new TakeBackupStep(3, "A", "b3"),
        new RestoreBackupStep(4, "b3", true, false, false, false, null),
        new SettleStep(5, 20),
        new ClockChangeStep(6, null, "Elapse", 60L, false, 0L),
        new StopInstanceStep(7, "B"),
        new RestoreBackupStep(8, "b3", !enabling, false, false, false, null),
        new StartInstanceStep(9, "B"),
        enabling ? new EnableReplicationStep(10, "A", true) : new CompleteRestoreStep(10, "A"),
        new PullStep(11, "A", "B", "Handshake", [], 0, 0L, null, false, null),
        new ConvergeStep(12),
    ];

    /// <summary>
    /// C-192: B#2 is restored beside B#1 from a backup taken before A's own restore, and writes; A is restored with both out of reach, and rejoins or is
    /// enabled; B#2 alone answers that call, B#1 alone the next pull, and then both run.
    /// </summary>
    private static Step[] MarkOfAnOlderInstance(bool enabling) =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new TakeBackupStep(3, "A", "b3"),
        new TakeBackupStep(4, "B", "b4"),
        new RestoreBackupStep(5, "b4", true, false, false, false, 60L),
        new CreateProjectStep(6, "B", "p6", "since"),
        new StopInstanceStep(7, "B"),
        new RestoreBackupStep(8, "b3", !enabling, !enabling, true, false, null),
        enabling ? new EnableReplicationStep(9, "A", true) : new PullStep(9, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
        new PullStep(10, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
        new StopInstanceStep(11, "B#1"),
        new StartInstanceStep(12, "B"),
        new PullStep(13, "A", "B", "Handshake", [], 0, 0L, null, false, null),
        new StopInstanceStep(14, "B"),
        new CompleteRestoreStep(15, "A"),
        new StartInstanceStep(16, "B"),
        new CompleteRestoreStep(17, "A"),
        new PullStep(18, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new CompleteRestoreStep(19, "A"),
        new ConvergeStep(20),
    ];

    private static Step[] DegradedOnAnOlderMark() =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new TakeBackupStep(3, "A", "b3"),
        new TakeBackupStep(4, "B", "b4"),
        new RestoreBackupStep(5, "b4", true, false, false, false, 60L),
        new CreateProjectStep(6, "B", "p6", "since"),
        new StopInstanceStep(7, "B"),
        new RestoreBackupStep(8, "b3", true, true, true, true, null),
        new PullStep(9, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
        new StopInstanceStep(10, "B#1"),
        new StartInstanceStep(11, "B"),
    ];

    private static Step[] GoneBackMeanwhile(long seed) =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new CreateLabelStep(3, "B", "l3", "of the older incarnation"),
        new TakeBackupStep(4, "B", "b4"),
        new RestoreBackupStep(5, "b4", true, true, false, false, null),
        new CompleteRestoreStep(6, "B"),
        new TakeBackupStep(7, "A", "b7"),
        new CreateLabelStep(8, "A", "l8", "received by the older B"),
        new PullStep(9, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
        new PutBackStep(10, "b7"),
        new CreateLabelStep(11, "B", "l11", "of the current incarnation"),
        new RaceStep(14, new PullStep(12, "A", "B", "Everything", [], 0, 0L, null, false, null), new PullStep(13, "A", "B#1", "Everything", [], 0, 0L, null, false, null), 1, seed),
        new ConvergeStep(15),
    ];

    /// <summary>A has gone back, which the older B#1 can show it and the current B#2 cannot (I-10).</summary>
    private static Step[] GoneBackBesideAnOlderPeer() =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new CreateLabelStep(3, "B", "l3", "of the older incarnation"),
        new TakeBackupStep(4, "B", "b4"),
        new RestoreBackupStep(5, "b4", true, true, false, false, null),
        new CompleteRestoreStep(6, "B"),
        new TakeBackupStep(7, "A", "b7"),
        new CreateLabelStep(8, "A", "l8", "received by the older B"),
        new PullStep(9, "B#1", "A", "Everything", [], 0, 0L, null, false, null),
        new PutBackStep(10, "b7"),
    ];

    /// <summary>B#1 exports a seed and writes a label after it, B#2 is restored beside it and stopped, and the changes are old enough to be pruned.</summary>
    private static Step[] OlderExporter() =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new ExportSeedStep(3, "B", "e3"),
        new CreateLabelStep(4, "B", "l4", "of the older B, after the export"),
        new SettleStep(5, 20),
        new TakeBackupStep(6, "B", "b6"),
        new RestoreBackupStep(7, "b6", true, false, false, false, null),
        new SettleStep(8, 20),
        new ClockChangeStep(9, null, "Elapse", 7862400L, false, 0L),
        new StopInstanceStep(10, "B"),
    ];

    private static Step[] SeededByAnOlderExporterThatPrunes() =>
    [
        .. OlderExporter(),
        new SeedSiteStep(11, "e3", "A", true, null),
        new RunJobStep(12, "B#1", SiteJob.ChangeLogPruning),
    ];

    /// <summary>
    /// A is restored with the acknowledgement of opening degraded, B's only instance gives its mark, and is stopped before anything else is asked of it. The backup "b" holds the row of B's site or was taken
    /// before A had it; "bp" is one of B from before it wrote the second label.
    /// </summary>
    private static Step[] GiverLost(bool withTheRow) =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        .. withTheRow
            ? (Step[])[new SettleStep(4, 20), new TakeBackupStep(5, "A", "b")]
            : [new TakeBackupStep(2, "A", "b"), new ConfigurePeerStep(3, "A", "B", PeerAction.Register), new ConfigurePeerStep(4, "B", "A", PeerAction.Register), new SettleStep(5, 20)],
        new CreateLabelStep(6, "B", "l6", "handed over again"),
        new SettleStep(7, 20),
        new TakeBackupStep(8, "B", "bp"),
        new CreateLabelStep(9, "B", "l9", "lost with its only holder"),
        new RestoreBackupStep(11, "b", true, true, true, true, null),
        new StopInstanceStep(12, "B"),
        new CompleteRestoreStep(13, "A"),
    ];

    /// <summary>The giver is reached once more, hands over the first label, and is lost for good.</summary>
    private static Step[] LostOnceItHasHandedOver() =>
    [
        new StartInstanceStep(14, "B"),
        new PullStep(15, "A", "B", "Through", ["c6.0"], 0, 0L, null, false, null),
        new StopInstanceStep(16, "B"),
        new CompleteRestoreStep(17, "A"),
    ];

    /// <summary>A is seeded by B, whose answer to the load's call gives the mark. B hands over the first of the two labels it wrote since, and is lost.</summary>
    private static Step[] ExporterLost() =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new ExportSeedStep(3, "B", "e3"),
        new CreateLabelStep(4, "B", "l4", "handed over in the replay"),
        new CreateLabelStep(5, "B", "l5", "lost with the exporter"),
        new SeedSiteStep(6, "e3", "A", true, null),
        new PullStep(7, "A", "B", "Through", ["c4.0"], 0, 0L, null, false, null),
        new StopInstanceStep(8, "B"),
        new CompleteRestoreStep(9, "A"),
    ];

    /// <summary>A is restored with its peer stopped, so that its mark is pending, and lacks a label that the peer, started again, may prune.</summary>
    private static Step[] PendingBesideAPeerThatMayPrune() =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new TakeBackupStep(3, "A", "b3"),
        new CreateLabelStep(4, "B", "l4", "pruned"),
        new SettleStep(5, 20),
        new ClockChangeStep(6, null, "Elapse", 7862400L, false, 0L),
        new SettleStep(7, 20),
        new StopInstanceStep(8, "B"),
        new RestoreBackupStep(9, "b3", true, true, true, false, null),
        new StartInstanceStep(10, "B"),
    ];

    private static Step[] RefusedMeanwhile(long seed) =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new CreateLabelStep(3, "B", "l3", "of the older incarnation"),
        new TakeBackupStep(4, "B", "b4"),
        new RestoreBackupStep(5, "b4", true, false, true, false, null),
        new CreateLabelStep(6, "B", "l6", "of the current incarnation"),
        new RaceStep(9, new PullStep(7, "A", "B", "Everything", [], 0, 0L, null, false, null), new ConfigurePeerStep(8, "B", "A", PeerAction.Deregister), 1, seed),
        new ConvergeStep(10),
    ];

    private static Step[] OlderPeerAfterTheAnswer(bool enabling) =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new TakeBackupStep(3, "A", "b3"),
        new TakeBackupStep(4, "B", "b4"),
        new RestoreBackupStep(5, "b4", true, false, false, false, 60L),
        new CreateProjectStep(6, "B", "p6", "since"),
        new StopInstanceStep(7, "B"),
        new StopInstanceStep(8, "B#1"),
        new RestoreBackupStep(9, "b3", !enabling, false, true, false, null),
        new StartInstanceStep(10, "B"),
        enabling ? new EnableReplicationStep(11, "A", true) : new CompleteRestoreStep(11, "A"),
        new StopInstanceStep(12, "B"),
        new StartInstanceStep(13, "B#1"),
        new PullStep(14, "A", "B#1", "Everything", [], 0, 0L, null, false, null),
        new CompleteRestoreStep(15, "A"),
        new StartInstanceStep(16, "B"),
        new PullStep(17, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new CompleteRestoreStep(18, "A"),
        new ConvergeStep(19),
    ];

    /// <summary>
    /// Decision 72's fresh adoption (I-6): A#2 adopts a day ahead and B hears of it; A#3 is restored beside, rejoining,
    /// stopped before its replay while B is stopped, so that it adopts below A#2 with its mark pending; B is started; then
    /// A#3 is completed, with a pull answered before the completion, and a second completion, where asked.
    /// </summary>
    private static Step[] FreshAdoption(bool pullFirst) =>
    [
        new CreateProjectStep(1, "A", "p1", "ops"),
        new SettleStep(2, 20),
        new TakeBackupStep(3, "A", "b3"),
        new RestoreBackupStep(4, "b3", true, false, false, false, 86400),
        new SettleStep(5, 20),
        new StopInstanceStep(6, "B"),
        new RestoreBackupStep(7, "b3", true, true, false, false, null),
        new StartInstanceStep(8, "B"),
        .. pullFirst
            ? [new PullStep(9, "A", "B", "Everything", [], 0, 0, null, false, null), new CompleteRestoreStep(10, "A"), new CompleteRestoreStep(11, "A")]
            : new Step[] { new CompleteRestoreStep(9, "A") },
    ];

    /// <summary>
    /// Ruling V3 of the second review: what each fixed history must show besides finding nothing. The steps it performed
    /// and skipped, exactly; for a history built for a counter, that counter reached; and for a history built by hand in
    /// rounds fifteen to seventeen (and after), each world's fact at the step it was built for (<see cref="Facts"/>),
    /// the same text in both. A change to guards or to a step's meaning that turned the key step into one skipped or
    /// refused in both worlds then fails the history rather than leaving it a sole holder of nothing.
    /// </summary>
    public sealed record Expectation(int Performed, int Skipped)
    {
        public string[] Counters { get; init; } = [];

        public (int Step, Func<WorldRun, StepResult, Task<string>> Fact, string Wanted)[] Facts { get; init; } = [];

        /// <summary>The registrations again past pruned changes the history makes (K-4, decisions 122 and 152): each step's, with the number to acknowledge, a convergence point's own among them.</summary>
        public (int Step, long Number)[] PastPruned { get; init; } = [];

        /// <summary>Where the model is ahead of the product in this history: what it waits for, and what is excused in it.</summary>
        public ModelAhead? Ahead { get; init; }

        /// <summary>What the product shows at the step: its own fact where it is behind there, or else the one that the rules give.</summary>
        public string OfTheProduct(int step, string wanted) => Ahead?.Facts.Where(f => f.Step == step).Select(f => f.Got).FirstOrDefault() ?? wanted;
    }

    /// <summary>
    /// A history in which the model already does what decision 122, part B, asks and the product does not yet: the rule it waits for, what the product shows at a stated fact that it does not meet
    /// yet, the differences excused in this history and in no other, and the step at which the two worlds part, if they do. The record goes with its last use.
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public sealed record ModelAhead(string Case, params (int Step, string Got)[] Facts)
    {
        public KnownDisagreement[] Excuses { get; init; } = [];

        public Parting? Parting { get; init; }
    }

    public static readonly Dictionary<string, Expectation> Expected = new(StringComparer.Ordinal)
    {
        ["of2b"] = new(8, 0) { Facts = [(9, Fuzzing.Facts.Outcome("A"), "job Retention: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued")] },
        ["x7"] = new(7, 0) { Counters = ["X-7 expunge stopped part-way kept its purges"] },
        ["x7b"] = new(8, 0) { Counters = ["X-7 expunge stopped part-way kept its purges"] },
        ["t5-unstampable"] = new(13, 0)
        {
            Facts = [(11, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/LogicalCounterExhausted, nothing logged"),
                (13, Fuzzing.Facts.Outcome("A"), "committed: ClockAcceptedWithoutPeer, Label Create")],
        },
        ["t5-osflag"] = new(16, 0)
        {
            Facts = [(13, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/LogicalCounterExhausted, nothing logged"),
                (15, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Clock("A")), "committed: Label Create; corroborated 00:06:01, read-only no")],
        },
        ["t5-peer-osflag"] = new(18, 0)
        {
            Facts = [(14, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/LogicalCounterExhausted, nothing logged"),
                (17, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/ClockUncorroborated, nothing logged")],
        },
        ["l62-probe"] = new(32, 10) { Facts = [(200, Fuzzing.Facts.Outcome("B"), "restore PrunedHistory")] },
        ["e31"] = new(63, 0) { Counters = ["D-4 Superseded"] },
        ["n61"] = new(62, 10) { Counters = ["D-7 Merged (from the buffer)"] },
        ["d4-stub"] = new(12, 0) { Counters = ["D-4 stub"] },
        ["g8-chunks"] = new(14, 0) { Counters = ["G-8 chunk set obtained"] },
        ["floors17"] = new(43, 0)
        {
            Counters = ["Alert GenerationOutputDiffers", "D-7 Merged", "G-7 queued for local embedding", "Mode OpenDegraded", "Restore OpenDegraded",
                "Restore mode rejoining, through, replacing", "X-3 retention purged"],
        },
        ["awaiting-invalid-peer"] = new(13, 0)
        {
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Clock("A")), "refused Invalid, nothing logged; corroborated 00:00:01, read-only no"),
                (12, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/ClockUncorroborated, nothing logged")],
        },
        ["empty-update-peer"] = new(13, 0)
        {
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Clock("A")), "committed, nothing logged; corroborated 00:00:01, read-only no"),
                (12, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/ClockUncorroborated, nothing logged")],
        },
        ["empty-update-nopeer"] = new(15, 0)
        {
            Facts = [(13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Clock("A")), "committed: ClockAcceptedWithoutPeer; corroborated 00:06:01, read-only no")],
        },
        ["nopeer-label"] = new(15, 0)
        {
            Facts = [(13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Clock("A")), "committed: ClockAcceptedWithoutPeer; corroborated 00:06:01, read-only no")],
        },
        ["credential-update"] = new(5, 0) { Facts = [(4, Fuzzing.Facts.Outcome("A"), "committed: LocalCredential Update")] },
        ["relation-absent-row"] = new(14, 0)
        {
            Facts = [(11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Buffer("A")),
                    "pull Completed: ProjectMembership.SetMember buffered MissingDependencies; buffer ProjectMembership.SetMember MissingDependencies"),
                (12, Fuzzing.Facts.Buffer("A"), "buffer empty")],
        },
        ["nopeer-expunge-first"] = new(16, 0) { Facts = [(13, Fuzzing.Facts.Outcome("A"), "committed: ClockAcceptedWithoutPeer, Page Purge, Expunge")] },
        ["nopeer-adoption-first"] = new(18, 0)
        {
            Facts = [(18, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")),
                "restore OpenIsolated; mode OpenIsolated, restore OpenIsolated, high-water mark of 0 streams")],
        },
        ["completion"] = new(15, 0)
        {
            Facts = [(13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Open; mode Open, restore Open, high-water mark of 2 streams"),
                (15, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/ClockUncorroborated, nothing logged")],
        },
        ["completion-nopeer"] = new(15, 0)
        {
            // Decision 91: the restore registered the peer it was pointed at, so the site is none without a peer, and its time waits (T-5).
            Facts = [(13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Open; mode Open, restore Open, high-water mark of 2 streams"),
                (15, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/ClockUncorroborated, nothing logged")],
        },
        ["awaiting-invalid-nopeer"] = new(17, 0)
        {
            Facts = [(14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Clock("A")), "refused Invalid, nothing logged; corroborated 00:05:01, read-only no"),
                (16, Fuzzing.Facts.Outcome("A"), "committed: ClockAcceptedWithoutPeer, Label Create")],
        },
        ["x4-one-ms"] = new(9, 0)
        {
            Facts = [(8, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Purged("A", "g3", "g4", "g5", "d6", "d7", "p2")),
                "committed: Page Purge, Page Purge, Page Purge, Document Purge, Document Purge, Project Purge, Expunge; purged g5, g4, g3, d7, d6, p2")],
        },
        ["x7-classes"] = new(8, 0)
        {
            Facts = [(7, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Purged("A", "g3", "g4", "r5")),
                "committed: PageRevision Purge, Page Purge, Expunge; purged r5, g3")],
        },
        ["d1-second-writes"] = new(21, 0)
        {
            Facts = [(15, Fuzzing.Facts.Outcome("B"), "committed: LabelAssignment SetMember"),
                (16, Fuzzing.Facts.Outcome("B"), "committed: RoleAssignment SetMember, PermissionChanged"),
                (17, Fuzzing.Facts.Outcome("B"), "committed: LocalGroupMembership SetMember, PermissionChanged"),
                (18, Fuzzing.Facts.Outcome("B"), "committed: ProjectModelPolicy Update, PermissionChanged"),
                (19, Fuzzing.Facts.Outcome("B"), "committed: ModelProfileAccess Update, PermissionChanged")],
        },
        ["replays-waiting-older-peer-open"] = new(12, 0)
        {
            Counters = ["Convergence F7: a newest instance replayed from an older instance of its peer"],
            Facts = [(69, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.RevisionHeld("r66")),
                "A Stopped, A#2 Open, B Open, read-only IncarnationRetired, B#2 OpenDegraded, read-only IncarnationRetired, B#3 Open; "
                + "r66 held at A#2, B, B#2, B#3")],
        },
        ["empty-generation-kept"] = new(11, 0)
        {
            Facts = [(11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.ChunksHeld("A", "n6", "n9")), "job ChunkCollection: 0 purged, 0 pruned, 1 collected, 0 vectors removed, 0 queued; n6 held, n9 absent")],
        },
        ["seed-holds-empty-sets"] = new(10, 0) { Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.ChunksHeld("B", "n6", "n7", "n8")), "restore Open; n6 held, n7 held, n8 absent")] },
        ["mark-q5"] = new(9, 0)
        {
            Facts = [(89, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Open; mode Open, restore Open, high-water mark of 4 streams")],
        },
        ["mark-q4"] = new(10, 0)
        {
            Facts = [(89, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 4 streams")],
        },
        ["mark-s1-unanswered"] = new(11, 0)
        {
            Facts = [(13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 0 streams")],
        },
        ["mark-s2-degraded"] = new(11, 0)
        {
            Facts = [(13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore OpenDegraded; mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams")],
        },
        ["mark-s4"] = new(13, 0)
        {
            // B#1, an older instance, answers the completion and gives no mark (I-6, decision 146 (1)); the opening waits for B#2, the peer's
            // current incarnation, which has not reported to A: acknowledged, A opens degraded, its mark pending.
            Facts = [(17, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore OpenDegraded; mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams")],
        },
        ["fresh-adoption"] = new(9, 0)
        {
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Incarnations("A"), Fuzzing.Facts.Restore("A")),
                "restore Replaying; own incarnations 1 current, 3 retired, writes under the current one; mode Maintenance, restore Replaying, high-water mark of 4 streams")],
        },
        ["fresh-adoption-pull-first"] = new(11, 0)
        {
            Counters = ["Restore Replaying refused ReadOnly/IncarnationRetired"],
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Incarnations("A"), Fuzzing.Facts.Restore("A")),
                "restore Replaying, refused ReadOnly/IncarnationRetired; own incarnations 1 current, 2 retired, writes under a retired one; mode Maintenance, restore Replaying, high-water mark of 3 streams")],
        },
        ["m41-period"] = new(4, 0) { Facts = [(5, Fuzzing.Facts.Outcome("A"), "refused Invalid, nothing logged"), (6, Fuzzing.Facts.Outcome("A"), "committed: ConversationsOfExpunged")] },
        ["m42-race"] = new(7, 0)
        {
            Facts = [(8, Fuzzing.Facts.RacePurges(), "run 1: 3 purged, the created one among them; run 2: 1 purged, the created one among them; run 3: 0 purged, not the created one")],
        },
        ["m44"] = new(7, 0)
        {
            Facts = [(6, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Open; mode Open, restore Open, high-water mark of 1 streams"), (8, Fuzzing.Facts.Outcome("A"), "committed: Project Create")],
        },
        ["m45"] = new(14, 0) { Facts = [(13, Fuzzing.Facts.Outcome("A"), "restore PrunedHistory"), (15, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/Maintenance, nothing logged")] },
        ["m46-pruned"] = new(11, 0)
        {
            Counters = ["E11 current incarnation compared"],
            Facts = [(12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Incarnations("A")), "restore PrunedHistory; own incarnations 1 current, 0 retired, writes under none")],
        },
        ["m47"] = new(12, 0)
        {
            Facts = [(13, Fuzzing.Facts.All(Fuzzing.Facts.Alerts("B"), Fuzzing.Facts.Buffer("B")),
                "alerts ClockSkewDeferred of 4; buffer PageRevision.AddRevision MissingDependencies, PageRevision.Purge ClockSkew, AuditEvent.Create ClockSkew")],
        },
        ["m48"] = new(11, 0) { Facts = [(12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Stored("A", "c8.0")), "committed: SkewAccepted; c8.0 stored Redacted")] },
        ["m49"] = new(21, 0) { Facts = [(21, Fuzzing.Facts.Outcome("A"), "pull Completed: Page.Move Applied, EmbeddingSet.PublishEmbeddings Discarded(step 4)")] },
        ["m50"] = new(25, 0)
        {
            Facts = [(26, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.ChunksHeld("A", "nx", "ng", "nc", "nx2")),
                "job ChunkCollection: 0 purged, 0 pruned, 1 collected, 0 vectors removed, 0 queued; nx absent, ng absent, nc absent, nx2 absent")],
        },
        ["m51"] = new(29, 0) { Facts = [(27, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Buffer("A")), "pull Completed: ; buffer EmbeddingSet.PublishEmbeddings UnknownOperation")] },
        ["m52"] = new(19, 0)
        {
            Facts = [(19, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.ChunksHeld("B", "n1", "n2")), "job ChunkCollection: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued; n1 held, n2 held")],
        },
        ["n1-empty"] = new(5, 0) { Facts = [(4, Fuzzing.Facts.Outcome("A"), "refused Invalid, nothing logged")] },
        ["n2-oracle"] = new(11, 0)
        {
            Facts = [(11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Stored("A", "c8.0"), Fuzzing.Facts.Buffer("A")),
                "committed: Page Purge, Expunge; c8.0 stored Whole; buffer Message.Create MissingDependencies")],
        },
        ["n2-raised-then-expunge"] = new(12, 0)
        {
            Facts = [(11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Stored("A", "c8.0"), Fuzzing.Facts.Buffer("A")),
                "committed: Page Purge, Expunge; c8.0 stored Redacted; buffer Message.Create MissingDependencies")],
        },
        ["n2-unrelated-purge"] = new(14, 0)
        {
            Facts = [(22, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Stored("A", "c8.0"), Fuzzing.Facts.Buffer("A")),
                "committed: Page Purge, Expunge; c8.0 stored Whole; buffer Message.Create MissingDependencies")],
        },
        ["m57"] = new(6, 0)
        {
            Facts = [(22, Fuzzing.Facts.Outcome("B"), "pull Completed: ProjectModelPolicyEntry.SetMember Replayed")],
        },
        ["m58"] = new(12, 0)
        {
            Facts =
            [
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Buffer("A")),
                    "committed: ProjectMembership SetMember listing 2, PermissionChanged; buffer ProjectMembership.SetMember MissingDependencies"),
                (12, Fuzzing.Facts.Buffer("A"), "buffer ProjectMembership.SetMember MissingDependencies"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Buffer("A")),
                    "pull Completed: AuditEvent.Create Applied, ProjectMembership.SetMember Superseded, AuditEvent.Create Applied; "
                    + "from the buffer ProjectMembership.SetMember Superseded; buffer empty"),
            ],
        },
        ["m59"] = new(11, 0)
        {
            Facts = [(105, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B#1"), Fuzzing.Facts.Alerts("B#1")),
                "pull Completed: PageRevision.Purge buffered MissingDependencies; alerts ClockSkewDeferred of 1, ClockSkewDeferred of 1, SelfFenced of 0")],
        },
        ["m60"] = new(11, 0)
        {
            Facts = [(11, Fuzzing.Facts.Outcome("A"),
                "pull Completed: AuditEvent.Create Applied, ProjectModelPolicy.Create Applied, AuditEvent.Create Applied; from the buffer ProjectModelPolicy.Update Superseded")],
        },
        ["m61"] = new(13, 0) { Facts = [(13, Fuzzing.Facts.Alerts("B#1"), "alerts ClockSkewDeferred of 2, SelfFenced of 0, WallClockParted of 0")] },
        ["m62-stub"] = new(12, 0) { Facts = [(13, Fuzzing.Facts.Alerts("B#1"), "alerts ClockSkewDeferred of 2, ClockSkewDeferred of 3, SelfFenced of 0, WallClockParted of 0")] },
        ["m62-kinds"] = new(13, 0) { Facts = [(13, Fuzzing.Facts.Alerts("B#1"), "alerts BufferedUnknown of 2, ClockSkewDeferred of 2, SelfFenced of 0, WallClockParted of 0")] },
        ["m62-message"] = new(13, 0) { Facts = [(13, Fuzzing.Facts.Alerts("B#1"), "alerts ClockSkewDeferred of 2, ClockSkewDeferred of 3, SelfFenced of 0, WallClockParted of 0")] },
        ["m62-waiting"] = new(16, 0)
        {
            Facts = [(16, Fuzzing.Facts.Alerts("B#1"), "alerts BufferedUnknown of 3, ClockSkewDeferred of 2, SelfFenced of 0, WaitingForUnknownPurge of 2, WallClockParted of 0")],
        },
        ["m63"] = new(9, 0)
        {
            Facts = [(9, Fuzzing.Facts.Outcome("A"),
                "pull Completed: Site.Create Applied, AuditEvent.Create Applied, AuditEvent.Create Applied, Principal.Create Superseded; "
                + "from the buffer Principal.Update Superseded, Site.Update Applied")],
        },
        ["m64"] = new(7, 0) { Facts = [(59, Fuzzing.Facts.RunningTime("A"), "running time 91.00:00:10")] },
        ["m65"] = new(15, 0) { Facts = [(113, Fuzzing.Facts.Outcome("B"), "refused Invalid, nothing logged")] },
        ["race-1089"] = new(12, 0) { Facts = [(56, Fuzzing.Facts.ReportedHeads("A", "B"), "heads reported 2, 5, 5, 10")] },
        ["m66"] = new(27, 4) { Facts = [(85, Fuzzing.Facts.Removals("B#1"), "no removal")] },
        ["m67"] = new(12, 0) { Facts = [(116, Fuzzing.Facts.Outcome("A"), "refused Invalid, nothing logged")] },
        ["f147"] = new(6, 0)
        {
            Facts = [(94, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore PrunedHistory; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams")],
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("K-2 (decision 165 (1)): the model reports the step and no refusal, and the product refuses the enabling as invalid beside it",
                (94, "restore PrunedHistory, refused Invalid; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams"))
            {
                Excuses = [KnownDisagreements.EnablingRefusedWherePrunedHistoryStopped.AtTheOutcomeOf(94)],
            },
        },
        ["f148"] = new(13, 0) { Facts = [(85, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.ChunksHeld("B", "n22", "n24")), "job ChunkCollection: 0 purged, 0 pruned, 1 collected, 0 vectors removed, 0 queued; n22 absent, n24 held")] },
        ["f149"] = new(13, 0) { Facts = [(99, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "pull Completed: ; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams")] },
        ["f150"] = new(2, 0) { Facts = [(168, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Alerts("A")), "restore Open, refused Invalid; no alert")] },
        ["f151"] = new(8, 0) { Facts = [(172, Fuzzing.Facts.All(Fuzzing.Facts.Alerts("A"), Fuzzing.Facts.Clock("A")), "no alert; corroborated 00:00:00, read-only DeregisteredByPeer")] },
        ["f152"] = new(14, 0) { Facts = [(144, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.ChunksHeld("B", "n113")), "job EmbeddingReconciler: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued; n113 absent")] },
        ["f153"] = new(11, 0) { Facts = [(123, Fuzzing.Facts.Outcome("A"), "refused Invalid, nothing logged")] },
        ["m68"] = new(11, 0) { Facts = [(103, Fuzzing.Facts.Outcome("B"), "job EmbeddingReconciler: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 1 queued"), (114, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Due("B")), "committed: EmbeddingSet PublishEmbeddings listing 2; nothing due")] },
        ["m69"] = new(15, 0) { Facts = [(144, Fuzzing.Facts.Outcome("B"), "job EmbeddingReconciler: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 1 queued")] },
        ["m70"] = new(11, 0) { Facts = [(157, Fuzzing.Facts.Outcome("A"), "refused Invalid, nothing logged")] },
        ["m71"] = new(5, 0) { Facts = [(67, Fuzzing.Facts.Outcome("B"), "refused Invalid, nothing logged")] },
        ["m72"] = new(11, 0) { Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Purged("A", "g3", "g4")), "job Retention: 2 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued; purged g4, g3")] },
        ["m73"] = new(13, 0) { PastPruned = [(43, 10)], Facts = [(44, Fuzzing.Facts.Alerts("B"), "alerts PrunedHistory of 0"), (45, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Alerts("B")), "pull Completed: AuditEvent.Create Applied, AuditEvent.Create Applied; alerts PrunedHistory of 0"), (56, Fuzzing.Facts.All(Fuzzing.Facts.Alerts("B"), Fuzzing.Facts.Instances()), "no alert; A Open, read-only IncarnationRetired, A#2 Stopped, A#3 Open, B Stopped, B#2 Open")] },
        ["m74"] = new(5, 0) { Facts = [(25, Fuzzing.Facts.Outcome("B"), "pull PullerStopped: ")] },
        ["m75"] = new(3, 0) { Facts = [(123, Fuzzing.Facts.All(Fuzzing.Facts.PrincipalKind("A", "u70"), Fuzzing.Facts.PrincipalKind("B", "u74")), "u70 Group at A; u74 Group at B")] },
        ["m76"] = new(8, 0) { Facts = [(92, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.RunningTime("B")), "restore Open; running time 122.00:00:00"), (98, Fuzzing.Facts.RunningTime("B"), "running time 91.00:00:00")] },
        ["m77"] = new(36, 3) { Facts = [(175, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Instances()), "mode Open, restore Open, high-water mark of 4 streams; A Stopped, A#2 Stopped, A#3 Open, B Open, read-only IncarnationRetired, B#2 Open")] },
        ["m78"] = new(12, 0) { Facts = [(49, Fuzzing.Facts.Outcome("B"), "job EmbeddingReconciler: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 1 queued")] },
        ["m80"] = new(8, 0) { Facts = [(61, Fuzzing.Facts.Removals("A"), "removals Purge of Page PageRevision, Purge of Page Page")] },
        ["m81"] = new(38, 11) { Facts = [(116, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Instances()), "mode Open, restore Open, high-water mark of 5 streams; A Stopped, A#2 Maintenance, read-only IncarnationRetired, A#3 Stopped, A#4 Open, B Open, read-only IncarnationRetired, B#2 OpenDegraded")] },
        ["m82"] = new(27, 0) { Facts = [(87, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Alerts("B")), "pull Completed: DerivationGeneration.PublishGeneration Superseded, EmbeddingSet.PublishEmbeddings Discarded(step 3), EmbeddingSet.PublishEmbeddings Discarded(step 3); alerts GenerationOutputDiffers of 0")] },
        ["m83"] = new(14, 0) { Facts = [(122, Fuzzing.Facts.Outcome("B"), "job EmbeddingReconciler: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued")] },
        ["m84"] = new(6, 0) { Facts = [(171, Fuzzing.Facts.All(Fuzzing.Facts.Alerts("B"), Fuzzing.Facts.Clock("B")), "no alert; corroborated 00:00:00, read-only Maintenance")] },
        ["f154"] = new(13, 0) { Facts = [(126, Fuzzing.Facts.Alerts("A"), "alerts BufferedUnknown of 1")] },
        ["m85"] = new(10, 0)
        {
            Counters = [Oracle.AdoptedAtAStartKey],
            Facts = [(96, Fuzzing.Facts.All(Fuzzing.Facts.Restore("B"), Fuzzing.Facts.Incarnations("B")),
                "mode Maintenance, restore Adopted, high-water mark of 2 streams; own incarnations 1 current, 1 retired, writes under the current one")],
        },
        ["m86"] = new(6, 0) { Facts = [(167, Fuzzing.Facts.All(Fuzzing.Facts.AuditLogged("A", "ClockAcceptedWithoutPeer"), Fuzzing.Facts.Clock("A")), "ClockAcceptedWithoutPeer logged 0 times; corroborated 23:58:30, read-only no")] },
        ["m87"] = new(13, 0)
        {
            Counters = [Oracle.PrunedHistoryEndedKey],
            Facts = [(115, Fuzzing.Facts.Alerts("B#2"), "alerts PrunedHistory of 0"),
                (123, Fuzzing.Facts.All(Fuzzing.Facts.Alerts("B#2"), Fuzzing.Facts.Instances()),
                    "no alert; A Open, read-only IncarnationRetired, A#2 Stopped, A#3 Stopped, A#4 Maintenance, B Open, read-only IncarnationRetired, B#2 OpenDegraded")],
        },
        ["f15-unknown-held"] = new(11, 0)
        {
            Counters = [Oracle.UnknownHeldCounterRefusedKey],
            Facts = [(131, Fuzzing.Facts.All(Fuzzing.Facts.Buffer("B#2"), Fuzzing.Facts.Restore("B#2")),
                "buffer Page.Purge UnknownOperation; mode Maintenance, restore Replaying, high-water mark of 0 streams")],
        },
        ["f155"] = new(43, 8)
        {
            Facts = [(151, Fuzzing.Facts.All(Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Incarnations("A")),
                "alerts GenerationOutputDiffers naming none, HlcAheadOfWallClock naming A; own incarnations 1 current, 3 retired, writes under the current one")],
        },
        ["f156"] = new(13, 0)
        {
            Facts = [(148, Fuzzing.Facts.All(Fuzzing.Facts.Alerts("A#2"), Fuzzing.Facts.Restore("A#2")), "no alert; mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams")],
        },
        ["m88"] = new(16, 0) { Facts = [(128, Fuzzing.Facts.Released("EmbeddingSet.PublishEmbeddings"), "released EmbeddingSet.PublishEmbeddings Applied, moved the clock")] },
        ["m89"] = new(16, 0) { Facts = [(116, Fuzzing.Facts.AlertsNaming("A"), "alerts HlcAheadOfWallClock naming A, SkewAccepted naming A")] },
        ["m90"] = new(10, 0)
        {
            Facts = [(123, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.Incarnations("B#2"), Fuzzing.Facts.Clock("B#2")),
                "A Open, read-only IncarnationRetired, A#2 Open, B Stopped, B#2 Open, B#3 Open, read-only IncarnationRetired; "
                + "own incarnations 1 current, 3 retired, writes under the current one; corroborated 00:00:00, read-only no")],
        },
        ["m91"] = new(8, 0) { Facts = [(121, Fuzzing.Facts.Outcome("B"), "refused Invalid, nothing logged")] },
        ["f157"] = new(5, 0)
        {
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.Alerts("B#2"), Fuzzing.Facts.CorroboratedBefore("B#2"), Fuzzing.Facts.Restore("B#2"), Fuzzing.Facts.Incarnations("B#2")),
                "no alert; last corroborated 00:00:00 before the wall clock; mode Maintenance, restore Adopted, high-water mark of 2 streams; "
                + "own incarnations 1 current, 1 retired, writes under the current one")],
        },
        ["enable-set-back"] = new(7, 0)
        {
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.Alerts("B#2"), Fuzzing.Facts.CorroboratedBefore("B#2")), "no alert; last corroborated 00:00:30 before the wall clock"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.CorroboratedBefore("B#2"), Fuzzing.Facts.Restore("B#2")),
                    "last corroborated 00:00:00 before the wall clock; mode Maintenance, restore Adopted, high-water mark of 2 streams")],
        },
        ["completion-awaiting"] = new(10, 0)
        {
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Restore("B#2"), Fuzzing.Facts.CorroboratedBefore("B#2"), Fuzzing.Facts.Clock("B#2"), Fuzzing.Facts.Alerts("B#2")),
                "restore Open; mode Open, restore Open, high-water mark of 2 streams; last corroborated 91.00:00:00 before the wall clock; "
                + "corroborated 00:00:00, read-only ClockUncorroborated; alerts ClockUncorroborated of 0")],
        },
        ["f158"] = new(5, 0)
        {
            Facts = [(67, Fuzzing.Facts.All(Fuzzing.Facts.Alerts("A"), Fuzzing.Facts.Incarnations("B#2"), Fuzzing.Facts.Incarnations("B#3")),
                "no alert; own incarnations 1 current, 2 retired, writes under a retired one; own incarnations 1 current, 2 retired, writes under the current one")],
        },
        ["floors18-derived"] = new(21, 0)
        {
            Counters = ["D-4 Rejected(CoordinatesReused)", "D-4 step 6 applied", "D-7 Rejected(CoordinatesReused)", "Refusal ReadOnly/Stopped"],
        },
        ["ledger-stale-tail"] = new(9, 0)
        {
            Counters = ["Buffer entered UnknownOperation", "I-8 responder fenced in the exchange", Ledger.Received],
            Facts = [(4, Fuzzing.Facts.Instances(), "A Open, A#2 Open, B Open"), (8, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Buffer("B")),
                "pull Completed: Page.Create Applied, PageRevision.AddRevision Applied, Page.Update buffered UnknownOperation; buffer Page.Update UnknownOperation")],
        },
        ["i10-responder-identifier"] = new(13, 0)
        {
            Counters = [Ledger.AfterGoingBack, Oracle.GoneBackReplacedKey],
            Facts = [(8, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")), "pull Unreachable: ; A GoneBack, B Open; alerts GoneBack naming B"),
                (10, Fuzzing.Facts.Outcome("A"), "job ChangeLogPruning: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued"), (11, Fuzzing.Facts.Outcome("A"), "job Retention: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued"), (12, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/GoneBack, nothing logged")],
        },
        ["i10-responder-sequence"] = new(8, 0)
        {
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(7, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")), "pull Unreachable: ; A GoneBack, B Open; alerts GoneBack naming B")],
        },
        ["i10-restore-before-adoption"] = new(11, 0)
        {
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A")), "restore GoneBack, refused NotAdopted; mode GoneBack, restore GoneBack, high-water mark of 0 streams; alerts GoneBack naming B"), (10, Fuzzing.Facts.Outcome("A"), "refused NotAdopted, nothing logged")],
        },
        ["i10-restore-in-replay"] = new(12, 0)
        {
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A")), "restore GoneBack, refused ReadOnly/GoneBack; mode GoneBack, restore GoneBack, high-water mark of 2 streams; alerts GoneBack naming B"), (11, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/GoneBack, nothing logged")],
        },
        ["i10-seeded-puller-identifier"] = new(12, 0)
        {
            Counters = [Ledger.AfterGoingBack, Oracle.GoneBackReplacedKey],
            Facts = [(7, Fuzzing.Facts.Outcome("B"), "restore Open"), (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")), "pull GoneBack: ; A GoneBack, B Stopped, B#2 Open; alerts GoneBack naming B")],
        },
        ["f159-fenced-then-gone-back"] = new(12, 0)
        {
            Facts = [(8, Fuzzing.Facts.Instances(), "A Open, B Open, B#2 Open"), (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B#1"), Fuzzing.Facts.AlertsNaming("B#1")), "pull Completed: ; alerts SelfFenced naming none"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B#1"), Fuzzing.Facts.AlertsNaming("B#1"), Fuzzing.Facts.Instances()), "pull GoneBack: ; alerts GoneBack naming A, SelfFenced naming none; A Open, B GoneBack, B#2 Open")],
        },
        ["k4-acknowledge"] = new(14, 0)
        {
            Facts = [(9, Fuzzing.Facts.Outcome("A"), "job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued"), (10, Fuzzing.Facts.Outcome("A"), "refused Unacknowledged (1 purged), nothing logged"), (11, Fuzzing.Facts.Outcome("A"), "refused Unacknowledged (1 purged), nothing logged"),
                (12, Fuzzing.Facts.Outcome("A"), "refused Unacknowledged (1 purged), nothing logged"), (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A")), "committed: PeerChanged; peers B Enabled")],
        },
        ["k4-restore-registers"] = new(13, 0)
        {
            Facts = [(1, Fuzzing.Facts.All(Fuzzing.Facts.Peers("A"), Fuzzing.Facts.Peers("B")), "no peer; peers A Enabled"), (6, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A")), "restore OpenDegraded; no peer"),
                (8, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A")), "pull Completed: Site.Create Applied, AuditEvent.Create Applied, AuditEvent.Create Applied, AuditEvent.Create Applied; peers B Enabled"), (10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A")), "restore OpenDegraded; no peer"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A")), "committed: PeerChanged; peers B Enabled")],
        },
        ["i10-no-identifier"] = new(13, 0)
        {
            Facts = [(7, Fuzzing.Facts.Outcome("A"), "job ChangeLogPruning: 0 purged, 13 pruned, 0 collected, 0 vectors removed, 0 queued"), (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.LogStarts("B")), "restore Open; log start of A at 10 naming a change no instance holds, of B at 3 naming a change no instance holds"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.LogStarts("B"), Fuzzing.Facts.LogStarts("A")), "pull Completed: ; A Open, B Stopped, B#2 Open; log start of A at 10 naming that of A, of B at 3 naming that of A; no log start"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances()), "pull Completed: Site.Update Applied, AuditEvent.Create Applied, AuditEvent.Create Applied; A Open, B Stopped, B#2 Open")],
        },
        ["c136-older-peer-instance"] = new(17, 0)
        {
            Counters = [Ledger.PartedAndReported, "Alert StreamParted"],
            Facts = [(13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances()), "pull GoneBack: ; A GoneBack, B Open, read-only IncarnationRetired, B#2 Open"),
                (15, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances()), "pull Completed: ; A Stopped, A#2 Open, B Open, read-only IncarnationRetired, B#2 Open"), (16, Fuzzing.Facts.Outcome("B#1"), "pull Completed: Site.Update Applied, AuditEvent.Create Applied, Site.Update Applied, AuditEvent.Create Applied")],
        },
        ["f161-enable-gone-back"] = new(15, 0)
        {
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances()), "restore OpenIsolated; A Stopped, A#2 OpenIsolated, B Open"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A")), "restore GoneBack, refused ReadOnly/GoneBack; mode GoneBack, restore GoneBack, high-water mark of 0 streams; alerts GoneBack naming B"), (14, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/GoneBack, nothing logged")],
        },
        // K-4, at the convergence point: the 3 changes of B's start and the deregistration, of which A, which never pulled, acknowledged none.
        ["k1-holder-pruned-past-the-cursor"] = new(6, 0) { PastPruned = [(197, 4)], Counters = [Ledger.HeldWhereNoneCanServe] },
        ["x2-stub-whose-purge-is-above-a-fence"] = new(12, 0) { Counters = [Ledger.StubWhosePurgeIsLost] },
        ["f4-seed-inherits-the-tie"] = new(8, 0) { Counters = ["Excluded: P-8 decided by configuration identifiers each implementation derives its own way"] },
        ["i6-restore-again-beside-a-peer-that-answers-nobody"] = new(18, 1) { Counters = ["Convergence I-6: a restore left replaying beside a peer gone back, restored again degraded"] },
        ["i11-first-restore-retired-at-its-first-pull"] = new(17, 0)
        {
            Counters = ["Alert PrunedHistory", "I-8 puller fenced in the exchange"],
            Facts = [(16, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A#2"), Fuzzing.Facts.Restore("A#2"), Fuzzing.Facts.Peers("A#2")),
                "pull Completed: ; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams; no peer")],
        },
        ["c137-isolated-restore-waits-for-its-peer"] = new(13, 0)
        {
            Facts = [(8, Fuzzing.Facts.Outcome("B"), "committed: Page Update"), (10, Fuzzing.Facts.Outcome("A"), "job Retention: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued"), (11, Fuzzing.Facts.Outcome("A"), "job ChangeLogPruning: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued"), (12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A")), "restore Replaying; peers B Enabled"), (13, Fuzzing.Facts.Instances(), "A Stopped, A#2 Open, B Open")],
        },
        ["c138-older-instance-answers-first"] = new(20, 0)
        {
            Facts = [(15, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "pull Completed: ; mode Maintenance, restore Adopted, high-water mark of 0 streams"), (16, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Replaying, high-water mark of 0 streams"), (19, Fuzzing.Facts.Restore("A"), "mode Open, restore Open, high-water mark of 3 streams")],
        },
        ["c138-older-instance-answers-first-degraded"] = new(20, 0)
        {
            Facts = [(15, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "pull Completed: ; mode Maintenance, restore Adopted, high-water mark of 0 streams"), (16, Fuzzing.Facts.Restore("A"), "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams"), (19, Fuzzing.Facts.Restore("A"), "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams")],
        },
        ["c139-gone-back-backup-without-a-peer-row"] = new(13, 0)
        {
            Facts = [(7, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 2 streams"), (8, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/Maintenance, nothing logged"), (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "pull GoneBack: ; mode GoneBack, restore GoneBack, high-water mark of 2 streams"), (10, Fuzzing.Facts.Restore("A"), "mode GoneBack, restore GoneBack, high-water mark of 2 streams"), (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "pull Unreachable: ; mode GoneBack, restore GoneBack, high-water mark of 2 streams"), (12, Fuzzing.Facts.Restore("A"), "mode GoneBack, restore GoneBack, high-water mark of 2 streams")],
        },
        ["c140-written-before-going-back"] = new(15, 0)
        {
            Facts = [(13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Alerts("A")), "pull Completed: ; alerts StreamParted of 0"), (15, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.Alerts("A")), "A Stopped, A#2 Open, B Open, read-only IncarnationRetired, B#2 Open; alerts StreamParted of 0")],
        },
        ["i10-older-instance-not-asked-first"] = new(16, 0)
        {
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "pull Completed: ; mode Maintenance, restore Adopted, high-water mark of 0 streams"), (11, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Replaying, high-water mark of 0 streams"), (13, Fuzzing.Facts.Outcome("A"), "pull Completed: Site.Update Applied, AuditEvent.Create Applied"), (14, Fuzzing.Facts.Outcome("A"), "pull Completed: Label.Create Applied"), (15, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Replaying, high-water mark of 0 streams")],
        },
        ["s100403-written-before-going-back-seeded"] = new(9, 0)
        {
            Counters = [Ledger.PartedAndReported],
            Facts = [(117, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.AlertsNaming("B#1"), Fuzzing.Facts.LogStarts("A")),
                "A Stopped, A#2 Open, B Open, read-only IncarnationRetired, B#2 Open; alerts StreamParted naming B; no alert; alerts PrunedHistory naming A, SelfFenced naming none; log start of A at 9 naming not that of B and that of B#2, of B at 3 naming that of B and that of B#2, of B#2 at 2 naming that of B#2")],
        },
        ["i7-older-instance-shows-the-peers-own-stream-pruned"] = new(14, 0)
        {
            Facts = [(10, Fuzzing.Facts.Outcome("A"), "pull Completed: "), (12, Fuzzing.Facts.Outcome("B#1"), "job ChangeLogPruning: 0 purged, 6 pruned, 0 collected, 0 vectors removed, 0 queued"), (13, Fuzzing.Facts.Outcome("A"), "pull Completed: "), (14, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Replaying, high-water mark of 3 streams"), (15, Fuzzing.Facts.Instances(), "A Stopped, A#2 Open, B Open, read-only IncarnationRetired, B#2 Open")],
        },
        ["s100382-written-after-going-back-held-by-an-older-instance"] = new(11, 0)
        {
            Counters = [Ledger.NotAskedReportedByGoneBack],
        },
        ["s101100-retired-before-registering-its-peer"] = new(10, 4)
        {
            Counters = [Ledger.RetiredBeforeRegistering],
        },
        ["s101259-stub-whose-purge-waits-in-the-buffer"] = new(11, 1)
        {
            Counters = [Ledger.StubWhosePurgeIsBuffered],
        },
        ["s101234-replay-from-the-current-instance-not-the-newest-numbered"] = new(43, 12)
        {
            Counters = [Oracle.CurrentChosenOverAnOlderKey],
        },
        ["s101429-isolated-restore-beside-a-peer-gone-back"] = new(41, 11)
        {
            Counters = [Oracle.RestoredAgainIsolatedKey],
        },
        ["c142-retired-instance-pruned-its-own-stream"] = new(18, 0)
        {
            PastPruned = [(15, 5)],
            Counters = [Ledger.OlderInstancePrunedReported],
            Facts = [(16, Fuzzing.Facts.AlertsNaming("A"), "alerts PrunedHistory naming B"), (17, Fuzzing.Facts.AlertsNaming("A"), "alerts PrunedHistory naming B")],
        },
        ["k4-refusal-alert-ended-by-the-gone-back-answer"] = new(11, 0)
        {
            Facts = [(8, Fuzzing.Facts.AlertsNaming("A"), "alerts DeregisteredByPeer naming none"), (10, Fuzzing.Facts.AlertsNaming("A"), "alerts GoneBack naming B")],
        },
        ["s101109-restore-held-by-lost-history"] = new(13, 0)
        {
            Counters = [Oracle.ReplayHeldForLostDependencyKey],
            Facts = [(56, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A")), "mode Maintenance, restore Replaying, high-water mark of 3 streams; alerts LostHistory naming A")],
        },
        ["s100477-no-seed-from-an-instance-at-pruned-history"] = new(10, 2)
        {
            // K-4, at the convergence point: the 3 changes of B's start and the deregistration, of which A, which never pulled, acknowledged none.
            PastPruned = [(175, 4)],
            Counters = [Oracle.PrunedLeftBesideUnadoptedKey],
        },
        ["s101596-lost-at-a-put-back-not-pruned"] = new(12, 0)
        {
            PastPruned = [(11, 1)],
            Counters = [Ledger.LostAtOrBelowAFence],
        },
        ["s102462-purge-read-from-the-acknowledgement-alone"] = new(14, 0)
        {
            Facts = [(71, Fuzzing.Facts.Outcome("B"), "job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued")],
        },
        ["s102598-jumped-clock-put-right-to-the-true-time"] = new(9, 0)
        {
            Facts = [(55, Fuzzing.Facts.Clock("A"), "corroborated 00:01:30, read-only ClockJumped"),
                (58, Fuzzing.Facts.Clock("A"), "corroborated 00:00:00, read-only no")],
        },
        ["s102163-refusal-moved-to-the-registered-row"] = new(6, 0)
        {
            Facts = [(79, Fuzzing.Facts.AlertsNaming("A"), "alerts DeregisteredByPeer naming none"), (89, Fuzzing.Facts.Peers("A"), "peers B Enabled"),
                (118, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A")), "mode Open, restore Open, high-water mark of 2 streams; no alert")],
        },
        ["s102143-restore-held-by-a-project-only-a-seed-held"] = new(19, 0)
        {
            Counters = [Oracle.ReplayHeldForLostDependencyKey],
            Facts = [(139, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A")), "mode Maintenance, restore Replaying, high-water mark of 5 streams; alerts LostHistory naming A")],
        },
        ["s102571-mark-falls-on-the-peer-holding-another"] = new(18, 0)
        {
            Facts = [(133, Fuzzing.Facts.All(Fuzzing.Facts.Restore("B"), Fuzzing.Facts.Marks("B")), "mode Maintenance, restore Replaying, high-water mark of 0 streams; no mark"),
                (167, Fuzzing.Facts.Outcome("A"), "committed: PeerChanged"),
                (169, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Marks("B")), "pull Completed: Site.Update Applied, AuditEvent.Create Applied, AuditEvent.Create Applied; no mark"),
                (170, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Marks("B")), "restore Replaying; marks A 10, A 3, B 3"),
                (171, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Marks("B")), "pull Completed: ; marks A 3, A 9, B 3"),
                (172, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Marks("B")), "restore Open; marks A 3, A 9, B 3"),
                (173, Fuzzing.Facts.All(Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Instances()), "no alert; A Stopped, A#2 Stopped, A#3 Open, B Stopped, B#2 Stopped, B#3 Open")],
        },
        ["s103109-restore-held-by-a-dependency-past-a-gap"] = new(24, 0)
        {
            Counters = [Oracle.ReplayHeldForLostDependencyKey, Oracle.DependencyHeldOnlyPastAGapKey],
            Facts = [(180, Fuzzing.Facts.Restore("B"), "mode Maintenance, restore Replaying, high-water mark of 4 streams")],
        },
        ["s103109-stub-whose-purge-is-past-a-gap"] = new(18, 0)
        {
            Counters = [Ledger.StubWhosePurgeIsHeldOnlyPastAGap],
        },
        ["s103213-enable-adopting-afresh-keeps-the-name"] = new(12, 0)
        {
            Facts = [(157, Fuzzing.Facts.AlertsNaming("A#2"), "alerts HlcAheadOfWallClock naming B")],
        },
        ["s101109-seed-opens-over-lost-history"] = new(13, 0)
        {
            Counters = [Oracle.SeedOpenOverWaitingKey],
            Facts = [(55, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Buffer("B")),
                    "mode Open, restore Open, high-water mark of 3 streams; alerts LostHistory naming A; buffer Page.Create MissingDependencies, PageRevision.AddRevision MissingDependencies; mode Open, restore Open, high-water mark of 1 streams; no alert; buffer Page.Create MissingDependencies, PageRevision.AddRevision MissingDependencies"),
                (56, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Buffer("B")),
                    "mode Open, restore Open, high-water mark of 3 streams; alerts LostHistory naming A; buffer Page.Create MissingDependencies, PageRevision.AddRevision MissingDependencies; mode Open, restore Open, high-water mark of 1 streams; alerts LostHistory naming A; buffer Page.Create MissingDependencies, PageRevision.AddRevision MissingDependencies")],
        },
        ["s103109-seed-opens-over-a-dependency-past-a-gap"] = new(18, 0)
        {
            Counters = [Oracle.SeedOpenOverWaitingKey],
            Facts = [(180, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Buffer("B")),
                    "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; no alert; buffer PageRevision.AddRevision MissingDependencies; mode Open, restore Open, high-water mark of 6 streams; alerts LostHistory naming B, PrunedHistory naming A; buffer PageRevision.AddRevision MissingDependencies"),
                (181, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Buffer("B")),
                    "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; alerts LostHistory naming B; buffer PageRevision.AddRevision MissingDependencies; mode Open, restore Open, high-water mark of 6 streams; alerts LostHistory naming B, PrunedHistory naming A; buffer PageRevision.AddRevision MissingDependencies")],
        },
        ["d106-seed-opens-and-the-dependency-arrives"] = new(24, 0)
        {
            Facts = [(15, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Buffer("B")),
                    "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; no alert; buffer Page.Update MissingDependencies; mode Maintenance, restore Replaying, high-water mark of 3 streams; no alert; buffer empty"),
                (17, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Buffer("B")),
                    "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; no alert; buffer Page.Update MissingDependencies; mode Maintenance, restore Replaying, high-water mark of 3 streams; no alert; buffer Page.Update MissingDependencies"),
                (19, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Buffer("B")),
                    "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; no alert; buffer Page.Update MissingDependencies; mode Open, restore Open, high-water mark of 3 streams; alerts LostHistory naming B; buffer Page.Update MissingDependencies"),
                (23, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Buffer("B")),
                    "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; no alert; buffer empty; mode Open, restore Open, high-water mark of 3 streams; no alert; buffer empty")],
        },
        ["d106-seed-held-by-a-change-its-exporter-does-not-name"] = new(18, 0)
        {
            Counters = [Oracle.SeedOpenOverWaitingKey],
            Facts = [(17, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Buffer("B")),
                    "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; alerts ClockSkewDeferred naming B; buffer Page.Update MissingDependencies, Page.Update ClockSkew; mode Maintenance, restore Replaying, high-water mark of 3 streams; no alert; buffer Page.Update MissingDependencies, Page.Update MissingDependencies"),
                (18, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Buffer("B")),
                    "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; alerts HlcAheadOfWallClock naming B, SkewAccepted naming B; buffer Page.Update MissingDependencies, Page.Update MissingDependencies; mode Open, restore Open, high-water mark of 3 streams; alerts HlcAheadOfWallClock naming B, LostHistory naming B; buffer Page.Update MissingDependencies, Page.Update MissingDependencies")],
        },
        ["d106-older-instance-of-the-exporter-names-the-change"] = new(26, 0)
        {
            Counters = [Oracle.SeedOpenOverWaitingKey],
            Facts = [(24, Fuzzing.Facts.Outcome("B"), "pull Completed: "),
                (25, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Buffer("B")),
                    "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; alerts ClockSkewDeferred naming B; buffer Page.Update MissingDependencies, Page.Update ClockSkew; mode Maintenance, restore Replaying, high-water mark of 4 streams; no alert; buffer Page.Update MissingDependencies, Page.Update MissingDependencies"),
                (26, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Buffer("B")),
                    "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; alerts HlcAheadOfWallClock naming B, SkewAccepted naming B; buffer Page.Update MissingDependencies, Page.Update MissingDependencies; mode Open, restore Open, high-water mark of 4 streams; alerts HlcAheadOfWallClock naming B, LostHistory naming B; buffer Page.Update MissingDependencies, Page.Update MissingDependencies")],
        },
        ["s100246-no-current-instance-left-to-f8"] = new(25, 0)
        {
            Counters = [Oracle.LeftToRetiredPeerHolderGoneKey, Oracle.RetiredPeerHolderGoneKey],
        },
        ["s101245-no-current-instance-left-to-f8-skew"] = new(20, 2)
        {
            // K-4, at the convergence point: A's deregistration: B acknowledged the 8 changes before it at the settling.
            PastPruned = [(85, 1)],
            Counters = [Oracle.LeftToRetiredPeerHolderGoneKey, Oracle.RetiredPeerHolderGoneKey],
        },
        ["s103091-restored-again-without-a-current-instance"] = new(14, 0)
        {
            Counters = [Oracle.RestoredAgainWithoutCurrentKey],
        },
        ["s103347-pruned-history-at-the-current-not-the-newest"] = new(7, 0)
        {
            // K-4, at the convergence point: at each instance of B that registers A: the 3 changes of B's start and the deregistration, of which A acknowledged none.
            PastPruned = [(65, 4), (65, 4), (65, 4), (65, 4)],
            Counters = [Oracle.PrunedAtTheCurrentNotTheNewestKey],
        },
        ["s102547-parted-above-the-fence-at-an-older-instance"] = new(19, 0)
        {
            Counters = [Ledger.AboveTheFenceAtAnOlderInstanceReported],
            Facts = [(145, Fuzzing.Facts.Parted("B"), "no stream parted"),
                (165, Fuzzing.Facts.All(Fuzzing.Facts.Restore("B"), Fuzzing.Facts.Parted("B")), "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; parted stream of B fence+1 naming A")],
        },
        ["s104136-written-before-going-back-held-at-the-writers-site"] = new(22, 0)
        {
            Counters = [Ledger.BeforeGoingBackAtTheWritersSiteReported],
        },
        ["s104187-registers-nothing-at-an-unadopted-site"] = new(9, 0)
        {
            Facts = [(8, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Replaying, high-water mark of 0 streams"), (9, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Peers("B")), "mode Maintenance, restore Replaying, high-water mark of 0 streams; peers A Enabled")],
        },
        ["s104311-current-gone-back-behind-a-retired-newest"] = new(20, 0)
        {
            Counters = [Oracle.GoneBackBehindARetiredReplacedKey],
        },
        ["d146-a-pull-that-stops-its-puller-while-it-wants-chunks"] = new(18, 0)
        {
            Counters = [Oracle.CompletedAtTheStopWithoutChunks],
            Facts = [(18, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.ChunksHeld("B", "n4", "n9")), "pull Completed: ; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams; n4 absent, n9 absent")],
        },
        ["d146-the-mark-of-an-older-instance-pending-again"] = new(20, 0)
        {
            Counters = [Oracle.MarkPendingAgain],
            Facts = [(9, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 2 streams"),
                (13, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 0 streams"),
                (15, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 0 streams"),
                (17, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 3 streams"),
                (19, Fuzzing.Facts.Outcome("A"), "restore Open")],
        },
        ["d146-the-mark-of-an-older-instance-pending-again-after-an-enabling"] = new(20, 0)
        {
            Counters = [Oracle.MarkPendingAgain],
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Adopted; mode Maintenance, restore Adopted, high-water mark of 2 streams"),
                (13, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 0 streams"),
                (15, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 0 streams"),
                (17, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 3 streams"),
                (19, Fuzzing.Facts.Outcome("A"), "restore Open")],
        },
        ["d146-an-enabling-an-older-instance-alone-answers"] = new(12, 0)
        {
            Counters = [Oracle.EnabledByAnOlderInstanceAlone],
            Facts = [(8, Fuzzing.Facts.Incarnations("A"), "own incarnations 1 current, 1 retired, writes under the current one"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Incarnations("A")), "restore OpenIsolated; mode OpenIsolated, restore OpenIsolated, high-water mark of 0 streams; own incarnations 1 current, 1 retired, writes under the current one"),
                (11, Fuzzing.Facts.Outcome("A"), "restore Open")],
        },
        ["d146-what-an-older-instance-has-pruned-stops-no-restore"] = new(20, 0)
        {
            Counters = [Oracle.NotStoppedByAnOlderInstance],
            Facts = [(13, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 0 streams"),
                (14, Fuzzing.Facts.Outcome("A"), "restore Replaying"),
                (15, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "pull Completed: ; mode Maintenance, restore Replaying, high-water mark of 0 streams"),
                (17, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Replaying, high-water mark of 0 streams"),
                (19, Fuzzing.Facts.Outcome("A"), "restore Open")],
        },
        ["d146-the-mark-of-an-older-instance-pending-again-after-a-completion"] = new(24, 0)
        {
            Counters = [Oracle.MarkPendingAgain],
            Facts = [(13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 2 streams"),
                (17, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Replaying, high-water mark of 0 streams"),
                (19, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 0 streams"),
                (21, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 3 streams"),
                (23, Fuzzing.Facts.Outcome("A"), "restore Open")],
        },
        ["d146-a-degraded-opening-once-the-mark-is-pending-again"] = new(16, 0)
        {
            Counters = [Oracle.MarkPendingAgain],
            Facts = [(9, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 2 streams"),
                (13, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 0 streams"),
                (15, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore OpenDegraded; mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams")],
        },
        ["d146-a-mark-pending-again-while-a-completion-is-under-way"] = new(13, 0)
        {
            Facts = [(11, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 2 streams"),
                (15, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Replaying, high-water mark of 0 streams")],
        },
        ["d146-the-current-instance-has-pruned-what-an-older-mark-leaves-out"] = new(17, 0)
        {
            Facts = [(14, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 2 streams"),
                (16, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "pull Completed: ; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams")],
        },
        ["d146-a-judging-left-out-at-the-stop"] = new(20, 0)
        {
            Facts = [(17, Fuzzing.Facts.Restore("B"), "mode Maintenance, restore Adopted, high-water mark of 0 streams"),
                (19, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.Buffer("B")), "pull Completed: ; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams; buffer Page.Purge UnknownOperation")],
        },
        ["d146-the-override-at-a-restore-stopped-at-pruned-history"] = new(19, 0)
        {
            Facts = [(17, Fuzzing.Facts.All(Fuzzing.Facts.Restore("B"), Fuzzing.Facts.Buffer("B")), "mode Maintenance, restore PrunedHistory, high-water mark of 0 streams; buffer Label.Create ClockSkew"),
                (18, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Buffer("B")), "refused ReadOnly/Maintenance, nothing logged; buffer Label.Create ClockSkew")],
        },
        ["d146-a-peer-registered-in-the-exchange-that-lifts-the-fence"] = new(11, 0)
        {
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("K-1, K-4 (decisions 122 (2) and 146 (5), C-159): without B's Site row the handshake lifts no fence and registers no peer in the model; in the product it does both",
                (9, "A Stopped, A#2 OpenDegraded, B Open; peers B Enabled"))
            {
                Parting = new("D122B-d146-fence-lifted-and-peer-registered-without-the-row", 9,
                    [
                        "State.Registers.AuditEvents[?1] = AuditEventView{Action=\"PeerChanged\", AuditEvent=AuditEvent:?1, Class=Administrative, Hlc=1767225600000.3@siteA/#24, Origin=siteA/#24#3, Site=siteA, Target=Site:siteB}",
                        "Report.OldestHeldBackByPeer[siteB] = 00:00:00",
                        "Replication.LastHlc = 1767225600000.3@siteA/#24",
                        "Replication.Peers[] = PeerView{AcknowledgedWatermarks={}, IsCurrent=false, LastSuccessAt=2026-01-01T00:00:00.0000000, Peer=siteB, ReportedHeads={siteA/#1=>8, siteA/#24=>0, siteB/#3=>5}, ReportedRules=RuleVersions{Current=RuleVersion{Value=1}, MinimumCompatible=RuleVersion{Value=1}}, Status=Enabled}",
                        "Replication.ReadOnly = null",
                    ],
                    [
                        "Report.OldestHeldBackByPeer = {}",
                        "Replication.LastHlc = 1767225600000.2@siteA/#24",
                        "Replication.Peers = []",
                        "Replication.ReadOnly = DeregisteredByPeer",
                    ]),
            },
            Facts = [(7, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.Peers("A")), "A Stopped, A#2 OpenDegraded, read-only DeregisteredByPeer, B Open; no peer"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.Peers("A")), "A Stopped, A#2 OpenDegraded, read-only DeregisteredByPeer, B Open; no peer"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.Peers("A")), "A Stopped, A#2 OpenDegraded, B Open; peers B Enabled")],
        },
        ["d147-a-pull-completed-at-the-stop-with-changes-left-behind"] = new(15, 0)
        {
            Counters = [Oracle.CompletedAtTheStopWithoutChanges],
            Facts = [(13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Restore("B")), "pull Completed: ; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams"),
                (14, Fuzzing.Facts.Outcome("B"), "pull Unreachable: ")],
        },
        ["d147-a-pull-under-way-when-another-finds-its-instance-gone-back"] = new(13, 0)
        {
            Counters = [Oracle.OutOfReachOnceGoneBack],
            Facts = [(14, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.Alerts("A")), "A GoneBack, B Open, B#2 Open; alerts GoneBack of 0")],
        },
        ["d147-gone-back-after-the-last-batch-of-another-pull"] = new(13, 0)
        {
            // The counter and this fact find a pull answered as completed at an instance gone back, which the comparison cannot. They rest on the order of the race: I-9 allows both answers to A's pull of
            // B#2, out of reach where it ends after the other has found the instance gone back, and completed where it ends before. At seed 17 the product's ends after. If the product's number of
            // transactions changes, this can fail with nothing wrong. Read it then against the order of the race, and give the race another seed that ends so; do not simply write down what came.
            Counters = [Oracle.OutOfReachOnceGoneBack],
            Facts = [(14, Fuzzing.Facts.All(Fuzzing.Facts.RacedPulls(), Fuzzing.Facts.Instances(), Fuzzing.Facts.Alerts("A")),
                "pull Unreachable with 4, pull GoneBack with 0, under way at once; A GoneBack, B Open, B#2 Open; alerts GoneBack of 0")],
        },
        ["d148-the-acknowledgement-of-an-isolated-load-opens-no-pending-mark"] = new(19, 0)
        {
            Counters = [Oracle.EnabledAfterAnAcknowledgedIsolatedLoad, Oracle.ReplaysOnTheAcknowledgementOfAnIsolatedLoad],
            Facts = [(8, Fuzzing.Facts.Restore("A"), "mode OpenIsolated, restore OpenIsolated, high-water mark of 0 streams"),
                (9, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 2 streams"),
                (12, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 0 streams"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 0 streams"),
                (18, Fuzzing.Facts.Restore("A"), "mode Open, restore Open, high-water mark of 3 streams")],
        },
        ["d148-the-acknowledgement-of-an-isolated-load-opens-no-standing-mark"] = new(20, 0)
        {
            Counters = [Oracle.EnabledAfterAnAcknowledgedIsolatedLoad],
            Facts = [(10, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 3 streams"),
                (11, Fuzzing.Facts.Outcome("A"), "pull Completed: Site.Update buffered MissingDependencies, AuditEvent.Create Applied, Site.Create Applied, AuditEvent.Create Applied, AuditEvent.Create Applied, AuditEvent.Create Applied; "
                    + "from the buffer Site.Update Applied"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "pull Completed: ; mode Maintenance, restore Adopted, high-water mark of 3 streams"),
                (16, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 3 streams"),
                (19, Fuzzing.Facts.Restore("A"), "mode Open, restore Open, high-water mark of 3 streams")],
        },
        ["d148-what-an-older-exporter-has-pruned-of-its-own-stream-stops-its-seed"] = new(16, 0)
        {
            Facts = [(11, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 3 streams"),
                (12, Fuzzing.Facts.Outcome("B#1"), "job ChangeLogPruning: 0 purged, 7 pruned, 0 collected, 0 vectors removed, 0 queued"),
                (14, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 3 streams"),
                (15, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Alerts("A")),
                    "pull Completed: ; mode Maintenance, restore PrunedHistory, high-water mark of 3 streams; alerts PrunedHistory of 0")],
        },
        ["d148-what-an-older-exporter-has-pruned-and-is-not-asked-for-stops-no-seed"] = new(19, 0)
        {
            Facts = [(11, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 3 streams"),
                (12, Fuzzing.Facts.Outcome("B#1"), "job ChangeLogPruning: 0 purged, 7 pruned, 0 collected, 0 vectors removed, 0 queued"),
                (15, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Alerts("A")),
                    "pull Completed: ; mode Maintenance, restore Adopted, high-water mark of 3 streams; no alert"),
                (17, Fuzzing.Facts.Outcome("A"), "pull Completed: Label.Create Applied"),
                (18, Fuzzing.Facts.Restore("A"), "mode Open, restore Open, high-water mark of 3 streams")],
        },
        ["d149-a-pull-refused-by-its-peer-and-then-gone-back"] = new(13, 0)
        {
            // This one and the next rest on the order of the race, as d147-gone-back-after-the-last-batch-of-another-pull does: the other exchange finds the instance gone back once the refusal is recorded. Where it
            // finds that before, the peer is out of reach, which the two histories after them hold. If the number of transactions changes, read the order of the race before changing what is expected.
            Counters = [Oracle.RefusedAsItsInstanceGoesBack],
            Facts = [(14, Fuzzing.Facts.All(Fuzzing.Facts.RacedPulls(), Fuzzing.Facts.Instances(), Fuzzing.Facts.Alerts("A")),
                    "pull RefusedDeregistered with 0, pull GoneBack with 0, under way at once; A GoneBack, B Open, B#2 Open; alerts GoneBack of 0")],
        },
        ["d149-a-pull-refused-for-the-rule-version-and-then-gone-back"] = new(13, 0)
        {
            Counters = [Oracle.RefusedAsItsInstanceGoesBack],
            Facts = [(14, Fuzzing.Facts.All(Fuzzing.Facts.RacedPulls(), Fuzzing.Facts.Instances(), Fuzzing.Facts.Alerts("A")),
                    "pull RefusedRuleVersion with 0, pull GoneBack with 0, under way at once; A GoneBack, B Open, B#2 Open; alerts GoneBack of 0, PeerBelowMinimumRuleVersion of 0")],
        },
        ["d149-gone-back-before-its-peers-refusal-arrives"] = new(13, 0)
        {
            // That B has deregistered A is said at the race too: at the step itself it would be said also where that step came after the race.
            Facts = [(11, Fuzzing.Facts.Peers("B"),
                    "peers A Deregistered"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.RacedPulls(), Fuzzing.Facts.Peers("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.Alerts("A")),
                    "pull Unreachable with 0, pull GoneBack with 0, under way at once; peers A Deregistered; A GoneBack, B Open, B#2 Open; alerts GoneBack of 0")],
        },
        ["d149-gone-back-before-it-refuses-an-answer-for-the-rule-version"] = new(13, 0)
        {
            // The alert of the rule version stands from the step that gives A its build (11), since it is of the version that B reported in an earlier exchange. It says that A would refuse the answer, and
            // nothing of the race: that the answer was under way when A was found gone back is what "at once" says.
            Facts = [(14, Fuzzing.Facts.All(Fuzzing.Facts.RacedPulls(), Fuzzing.Facts.Instances(), Fuzzing.Facts.Alerts("A")),
                    "pull Unreachable with 0, pull GoneBack with 0, under way at once; A GoneBack, B Open, B#2 Open; alerts GoneBack of 0, PeerBelowMinimumRuleVersion of 0")],
        },
        ["d149-a-pull-refused-by-its-peer-and-then-stopped"] = new(16, 0)
        {
            Facts = [(17, Fuzzing.Facts.All(Fuzzing.Facts.RacedPulls(), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Alerts("A")),
                    "pull RefusedDeregistered with 0, pull Completed with 0, under way at once; mode Maintenance, restore PrunedHistory, high-water mark of 3 streams; alerts PrunedHistory of 0")],
        },
        ["d149-a-restore-without-the-peers-row-whose-giver-is-lost-is-made-again"] = new(14, 0)
        {
            Facts = [(2, Fuzzing.Facts.Peers("A"),
                    "no peer"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Peers("A"), Fuzzing.Facts.MarkReaches("A", "c9.0")),
                    "mode Maintenance, restore Adopted, high-water mark of 2 streams; peers B Enabled; the mark reaches c9.0"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")),
                    "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 2 streams"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Stored("A", "c6.0")),
                    "restore OpenDegraded; mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; c6.0 stored nowhere")],
        },
        ["d149-a-restore-without-the-peers-row-is-made-again-as-it-stands"] = new(19, 0)
        {
            Facts = [(2, Fuzzing.Facts.Peers("A"),
                    "no peer"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Peers("A"), Fuzzing.Facts.MarkReaches("A", "c9.0")),
                    "mode Maintenance, restore Adopted, high-water mark of 2 streams; peers B Enabled; the mark reaches c9.0"),
                (17, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Stored("A", "c6.0"), Fuzzing.Facts.Stored("A", "c9.0")),
                    "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 2 streams; c6.0 stored Whole; c9.0 stored nowhere"),
                (19, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Stored("A", "c6.0"), Fuzzing.Facts.Stored("A", "c9.0")),
                    "restore OpenDegraded; mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; c6.0 stored Whole; c9.0 stored nowhere")],
        },
        ["d149-a-restore-whose-giver-is-lost-is-made-again-as-it-stands"] = new(17, 0)
        {
            Facts = [(5, Fuzzing.Facts.Peers("A"),
                    "peers B Enabled"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Peers("A"), Fuzzing.Facts.MarkReaches("A", "c9.0")),
                    "mode Maintenance, restore Adopted, high-water mark of 2 streams; peers B Enabled; the mark reaches c9.0"),
                (17, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Stored("A", "c6.0"), Fuzzing.Facts.Stored("A", "c9.0")),
                    "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 2 streams; c6.0 stored Whole; c9.0 stored nowhere"),
                (19, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Stored("A", "c6.0"), Fuzzing.Facts.Stored("A", "c9.0")),
                    "restore OpenDegraded; mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; c6.0 stored Whole; c9.0 stored nowhere")],
        },
        ["d149-a-restore-whose-giver-is-lost-goes-on-with-the-peers-new-instance"] = new(20, 0)
        {
            Facts = [(17, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.MarkReaches("A", "c9.0"), Fuzzing.Facts.Stored("A", "c9.0")),
                    "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 2 streams; the mark reaches c9.0; c9.0 stored nowhere"),
                (19, Fuzzing.Facts.Restore("A"),
                    "mode Maintenance, restore Replaying, high-water mark of 0 streams"),
                (20, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.MarkReaches("A", "c9.0")),
                    "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 3 streams; the mark does not reach c9.0"),
                (22, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")),
                    "restore Open; mode Open, restore Open, high-water mark of 3 streams")],
        },
        ["d149-a-seed-whose-exporter-is-lost-is-loaded-again"] = new(11, 0)
        {
            Facts = [(6, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.MarkReaches("A", "c5.0")),
                    "mode Maintenance, restore Adopted, high-water mark of 2 streams; the mark reaches c5.0"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Stored("A", "c4.0"), Fuzzing.Facts.Stored("A", "c5.0")),
                    "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 2 streams; c4.0 stored Whole; c5.0 stored nowhere"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Stored("A", "c4.0")),
                    "restore Open; mode Open, restore Open, high-water mark of 2 streams; c4.0 stored nowhere")],
        },
        ["d149-a-seed-whose-exporter-is-lost-goes-on-from-a-backup-as-it-stands"] = new(12, 0)
        {
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.MarkReaches("A", "c5.0"), Fuzzing.Facts.Stored("A", "c4.0"), Fuzzing.Facts.Stored("A", "c5.0")),
                    "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 2 streams; the mark reaches c5.0; c4.0 stored Whole; c5.0 stored nowhere"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Stored("A", "c4.0"), Fuzzing.Facts.Stored("A", "c5.0")),
                    "restore OpenDegraded; mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; c4.0 stored Whole; c5.0 stored nowhere")],
        },
        ["d149-a-seed-told-at-its-load-of-what-its-exporter-has-pruned"] = new(13, 0)
        {
            Counters = [Oracle.AdoptedThoughItsExporterHasPruned],
            Facts = [(8, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.MarkReaches("A", "c4.0"), Fuzzing.Facts.Stored("A", "c4.0"), Fuzzing.Facts.Stored("B", "c4.0"), Fuzzing.Facts.Alerts("A")),
                    "restore Adopted; mode Maintenance, restore Adopted, high-water mark of 2 streams; the mark reaches c4.0; c4.0 stored nowhere; c4.0 stored nowhere; no alert"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Alerts("A")),
                    "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 2 streams; no alert"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Alerts("A")),
                    "pull Completed: ; mode Maintenance, restore PrunedHistory, high-water mark of 2 streams; alerts PrunedHistory of 0"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Alerts("A")),
                    "restore PrunedHistory; alerts PrunedHistory of 0")],
        },
        ["d149-a-seed-told-so-by-an-older-exporter"] = new(15, 0)
        {
            Counters = [Oracle.AdoptedThoughItsExporterHasPruned],
            Facts = [(12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.MarkReaches("A", "c4.0"), Fuzzing.Facts.Stored("A", "c4.0"), Fuzzing.Facts.Stored("B#1", "c4.0"), Fuzzing.Facts.Alerts("A")),
                    "restore Adopted; mode Maintenance, restore Adopted, high-water mark of 3 streams; the mark reaches c4.0; c4.0 stored nowhere; c4.0 stored nowhere; no alert"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Alerts("A")),
                    "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 3 streams; no alert"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Alerts("A")),
                    "mode Maintenance, restore PrunedHistory, high-water mark of 3 streams; alerts PrunedHistory of 0")],
        },
        ["d149-a-seed-adopted-by-one-of-two-completions"] = new(20, 0)
        {
            Facts = [(14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Incarnations("A")),
                    "restore Replaying, refused ReadOnly/LogicalCounterExhausted; mode Maintenance, restore Replaying, high-water mark of 0 streams; own incarnations 1 current, 0 retired, writes under none"),
                (15, Fuzzing.Facts.All(Fuzzing.Facts.Stored("A", "c11.0"), Fuzzing.Facts.Stored("B", "c11.0")),
                    "c11.0 stored nowhere; c11.0 stored nowhere"),
                (19, Fuzzing.Facts.All(Fuzzing.Facts.RacedRestores(), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.MarkReaches("A", "c11.0"), Fuzzing.Facts.Incarnations("A"), Fuzzing.Facts.Alerts("A")),
                    "restore Replaying beside restore Replaying, under way at once; mode Maintenance, restore Replaying, high-water mark of 2 streams; the mark reaches c11.0; own incarnations 1 current, 1 retired, writes under the current one; no alert"),
                (20, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")),
                    "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 2 streams"),
                (21, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Alerts("A")),
                    "pull Completed: ; mode Maintenance, restore PrunedHistory, high-water mark of 2 streams; alerts PrunedHistory of 0")],
        },
        ["d149-a-completion-beside-the-pruning-of-what-its-restore-lacks"] = new(14, 0)
        {
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")),
                    "restore Adopted; mode Maintenance, restore Adopted, high-water mark of 0 streams"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.MarkReaches("A", "c4.0"), Fuzzing.Facts.Stored("B", "c4.0"), Fuzzing.Facts.Alerts("A")),
                    "mode Maintenance, restore Replaying, high-water mark of 2 streams; the mark reaches c4.0; c4.0 stored nowhere; no alert"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Alerts("A")),
                    "pull Completed: ; mode Maintenance, restore PrunedHistory, high-water mark of 2 streams; alerts PrunedHistory of 0"),
                (15, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Alerts("A")),
                    "pull Unreachable: ; mode Maintenance, restore PrunedHistory, high-water mark of 2 streams; alerts PrunedHistory of 0")],
        },
        ["d149-two-completions-of-a-restore-whose-peer-has-pruned"] = new(13, 0)
        {
            Facts = [(11, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Stored("B", "c4.0")),
                    "mode Maintenance, restore Adopted, high-water mark of 0 streams; c4.0 stored nowhere"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.RacedRestores(), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Alerts("A")),
                    "restore PrunedHistory beside restore PrunedHistory, under way at once; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams; alerts PrunedHistory of 0")],
        },
        ["d147-a-later-request-of-a-pull-refused"] = new(8, 0)
        {
            Counters = [Oracle.RefusedAfterTheHandshake],
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.Alerts("A"), Fuzzing.Facts.ReportedHeads("A", "B")), "A Open, read-only DeregisteredByPeer, B Stopped, B#2 Open; alerts DeregisteredByPeer of 0; heads reported 3, 4, 8")],
        },
        ["r1-a-race-whose-outcome-and-then-whose-state-want-another-schedule"] = new(8, 0)
        {
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.Alerts("A"), Fuzzing.Facts.ReportedHeads("A", "B")), "alerts DeregisteredByPeer of 0; heads reported 3, 4, 8")],
        },
        ["i6-only-ever-seeded-and-no-current-instance"] = new(10, 0)
        {
            Counters = [Oracle.SeededAgainWithoutCurrentKey],
            Facts = [(9, Fuzzing.Facts.Instances(), "A Open, read-only ClockJumped, B Stopped, B#2 Stopped, B#3 Open")],
        },
        ["i10-a-seed-of-an-older-instance-behind-a-newest-open-isolated"] = new(16, 0)
        {
            Counters = [Oracle.CurrentBehindANewerPulledKey],
            Facts = [(15, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Instances()), "mode Maintenance, restore Adopted, high-water mark of 3 streams; A Stopped, A#2 Maintenance, B Open, read-only IncarnationRetired, B#2 Open, B#3 OpenIsolated")],
        },
        ["s104295-only-ever-seeded-and-no-current-instance"] = new(13, 0)
        {
            Facts = [(174, Fuzzing.Facts.Instances(), "A Stopped, A#2 Maintenance, A#3 Stopped, A#4 OpenDegraded, read-only IncarnationRetired, B Stopped, B#2 Stopped, B#3 Open, read-only IncarnationRetired")],
        },
        ["s104509-the-true-time-a-jumped-clock"] = new(11, 0)
        {
            Counters = [Oracle.RebootedAtTheTrueTimeKey],
            Facts = [(118, Fuzzing.Facts.Clock("B"), "corroborated 23:58:00, read-only ClockJumped"), (136, Fuzzing.Facts.Clock("B"), "corroborated 00:00:00, read-only no")],
        },
        ["s105382-gone-back-to-before-the-current-incarnation"] = new(16, 0)
        {
            Counters = [Oracle.GoneBackBeforeTheCurrentReplacedKey],
        },
        ["s105038-the-newest-fenced-beside-a-restore-left-to-f8"] = new(7, 0)
        {
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("K-1, I-7 (C-161): A#2 holds no Site row of B, so the answer of an older instance lowers no mark in the model; and the model drops that report once the row has come")
            {
                Excuses = [KnownDisagreements.ReportOfAnOlderInstanceKept.At(17, "A", 2), KnownDisagreements.MarkLoweredWithoutTheRow.At(17, "A", 2)],
            },
            Counters = [Ledger.RetiredWhereNoPeerAnswers, Oracle.RetiredPeerHolderGoneKey],
        },
        ["p10-one-name-at-two-sites"] = new(16, 0)
        {
            Counters = ["Field sign-in name given", "Field sign-in name cleared", "Field sign-in name refused"],
            Facts = [(8, Fuzzing.Facts.SignInNames("A", "u2", "u3"), "u2 sam.k, u3 sam.k"), (10, Fuzzing.Facts.Outcome("A"), "refused Invalid, nothing logged"),
                (11, Fuzzing.Facts.Outcome("A"), "committed, nothing logged"),
                (13, Fuzzing.Facts.Outcome("B"), "committed, nothing logged"), (15, Fuzzing.Facts.Outcome("B"), "refused Invalid, nothing logged"),
                (16, Fuzzing.Facts.SignInNames("A", "u2", "u3", "u4"), "u2 no name, u3 sam.k, u4 no credential"),
                (18, Fuzzing.Facts.SignInNames("B", "u2", "u3", "u4"), "u2 no name, u3 sam.k, u4 a_b-1")],
        },
        ["s106221-the-current-instance-behind-a-newest-gone-back"] = new(19, 0)
        {
            Counters = [Oracle.RestoredAgainKey, Oracle.GoneBackReplacedKey],
            Facts = [(18, Fuzzing.Facts.Instances(), "A Open, B Open, read-only IncarnationRetired, B#2 Open, B#3 GoneBack"),
                (21, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances()), "restore Replaying; A Stopped, A#2 Maintenance, B Open, read-only IncarnationRetired, B#2 Open, B#3 GoneBack")],
        },
        ["s106393-a-creation-replayed-over-later-writes"] = new(19, 0)
        {
            Facts = [(19, Fuzzing.Facts.Outcome("A"), "pull Completed: Label.Create Applied, LocalCredential.Create Replayed, LocalCredential.Update Replayed, ModelProfileAccess.Create Replayed, AuditEvent.Create Replayed, ModelProfileAccess.Update Replayed, AuditEvent.Create Replayed, Setting.Create Replayed, Setting.Update Replayed, "
                + "ProjectModelPolicy.Create Replayed, AuditEvent.Create Replayed, ProjectModelPolicy.Update Replayed, AuditEvent.Create Replayed")],
        },
        ["s106242-the-rule-version-an-older-instance-reports"] = new(6, 0)
        {
            Facts = [(6, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A#1"), Fuzzing.Facts.ReportedRules("B")), "pull Completed: Site.Create Applied, AuditEvent.Create Applied, AuditEvent.Create Applied; rule version reported 1"),
                (8, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A#1"), Fuzzing.Facts.ReportedRules("B")), "pull Completed: ; rule version reported none")],
        },
        ["s106516-a-purge-released-after-the-change-it-names"] = new(9, 0)
        {
            Facts = [(8, Fuzzing.Facts.Buffer("A"), "buffer PageRevision.AddRevision UnknownOperation, Page.Purge UnknownOperation"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Released("PageRevision.AddRevision"), Fuzzing.Facts.Removals("A")), "released PageRevision.AddRevision Applied, moved nothing; removals Purge of Page PageRevision, Purge of Page Page")],
        },
        ["d5-released-at-one-handshake-the-revision-unknown-then-the-purge-skewed"] = new(16, 0)
        {
            Facts = [(14, Fuzzing.Facts.Buffer("A"), "buffer PageRevision.AddRevision UnknownOperation, Page.Purge ClockSkew, AuditEvent.Create ClockSkew"),
                (15, Fuzzing.Facts.Outcome("A"), "pull Completed: ; from the buffer PageRevision.AddRevision Applied, Page.Purge Applied, AuditEvent.Create Applied")],
        },
        ["d5-released-at-one-handshake-the-purge-unknown-then-the-revision-skewed"] = new(17, 0)
        {
            Facts = [(11, Fuzzing.Facts.Outcome("A"), "pull Completed: PageRevision.AddRevision buffered ClockSkew"), (13, Fuzzing.Facts.Outcome("A"), "pull Completed: Page.Purge buffered UnknownOperation, AuditEvent.Create Applied"),
                (16, Fuzzing.Facts.Outcome("A"), "pull Completed: ; from the buffer Page.Purge Applied, PageRevision.AddRevision NoOpPurged")],
        },
        ["d139-a-purge-in-the-batch-behind-what-the-handshake-released"] = new(14, 0)
        {
            Facts = [(10, Fuzzing.Facts.Buffer("A"), "buffer PageRevision.AddRevision MissingDependencies, Page.Create UnknownOperation, PageRevision.AddRevision MissingDependencies"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Removals("A")),
                    "pull Completed: Page.Purge Applied, AuditEvent.Create Applied; from the buffer Page.Create Applied, PageRevision.AddRevision Applied, PageRevision.AddRevision Applied; "
                    + "removals Purge of Page PageRevision, Purge of Page PageRevision, Purge of Page Page")],
        },
        ["d5-a-change-waiting-beside-a-purge-released-with-what-it-waits-for"] = new(17, 0)
        {
            Facts = [(13, Fuzzing.Facts.Buffer("A"),
                    "buffer PageRevision.AddRevision MissingDependencies, Page.Create UnknownOperation, PageRevision.AddRevision MissingDependencies, Page.Purge ClockSkew, AuditEvent.Create ClockSkew"),
                (16, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Removals("A")),
                    "pull Completed: ; from the buffer Page.Create Applied, PageRevision.AddRevision Applied, PageRevision.AddRevision Applied, Page.Purge Applied, AuditEvent.Create Applied; "
                    + "removals Purge of Page PageRevision, Purge of Page PageRevision, Purge of Page Page")],
        },
        ["d138-a-change-held-for-skew-tried-again-in-the-same-handshake"] = new(14, 0)
        {
            Facts = [(11, Fuzzing.Facts.Buffer("A"), "buffer Label.Create ClockSkew, Label.Create ClockSkew"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Buffer("A")),
                    "pull Completed: ; from the buffer Label.Create Applied; buffer Label.Create ClockSkew"),
                (14, Fuzzing.Facts.Buffer("A"), "buffer Label.Create ClockSkew")],
        },
        ["d130-registers-a-creation-left-out"] = new(11, 0)
        {
            Facts = [(6, Fuzzing.Facts.Unwritten("B", "u2", "u3", "p1"),
                    "u2 disabled False, credential of u2 enabled True without IsBreakGlass IsEnabled MustChangePassword SignInName; u3 disabled False without IsDisabled; "
                    + "policy of p1 restricted False without IsRestricted"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Unwritten("A", "u2", "u3", "p1"), Fuzzing.Facts.Unwritten("B", "u2", "u3", "p1")),
                    "u2 disabled False, credential of u2 enabled False without IsBreakGlass MustChangePassword; u3 disabled True; policy of p1 restricted True; "
                    + "u2 disabled False, credential of u2 enabled False without IsBreakGlass MustChangePassword; u3 disabled True; policy of p1 restricted True")],
        },
        ["d130-one-credential-made-at-two-sites"] = new(9, 0)
        {
            Facts = [(8, Fuzzing.Facts.All(Fuzzing.Facts.Unwritten("A", "u1", "p2"), Fuzzing.Facts.Unwritten("B", "u1", "p2")),
                    "u1 disabled False, credential of u1 enabled False without IsBreakGlass MustChangePassword SignInName; policy of p2 restricted True without DefaultProfileId; "
                    + "u1 disabled False, credential of u1 enabled True without IsBreakGlass IsEnabled MustChangePassword SignInName; policy of p2 restricted False without IsRestricted"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Unwritten("A", "u1", "p2"), Fuzzing.Facts.Unwritten("B", "u1", "p2")),
                    "u1 disabled False, credential of u1 enabled False without IsBreakGlass MustChangePassword SignInName; policy of p2 restricted True; "
                    + "u1 disabled False, credential of u1 enabled False without IsBreakGlass MustChangePassword SignInName; policy of p2 restricted True")],
        },
        ["d130-a-creation-that-gives-nothing"] = new(10, 0)
        {
            Facts = [(3, Fuzzing.Facts.Outcome("A"), "committed, nothing logged"),
                (4, Fuzzing.Facts.Outcome("A"), "committed, nothing logged"),
                (5, Fuzzing.Facts.Outcome("A"), "committed, nothing logged"),
                (6, Fuzzing.Facts.Outcome("A"), "committed: LocalCredential Create listing 1"),
                (8, Fuzzing.Facts.Outcome("A"), "committed, nothing logged"),
                (9, Fuzzing.Facts.Outcome("A"), "committed, nothing logged"),
                (10, Fuzzing.Facts.Unwritten("B", "u2", "p1"),
                    "u2 disabled False, credential of u2 enabled True without IsBreakGlass IsEnabled MustChangePassword SignInName; "
                    + "policy of p1 restricted True without DefaultProfileId")],
        },
        ["d129-a-seed-with-a-chunk-set-at-fault"] = new(19, 0)
        {
            Facts = [(18, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.ChunksHeld("B", "n1", "n2")), "restore Open, 1 chunk sets at fault; n1 absent, n2 held"),
                (19, Fuzzing.Facts.ChunksHeld("B", "n1", "n2"), "n1 absent, n2 held")],
        },
        ["d131-changes-that-contradict-themselves"] = new(24, 0)
        {
            Facts = [(15, Fuzzing.Facts.Outcome("B"),
                    "pull Completed: DerivationGeneration.PublishGeneration Rejected(Fault)"),
                (16, Fuzzing.Facts.Outcome("B"),
                    "pull Completed: DerivationGeneration.PublishGeneration Rejected(Fault)"),
                (17, Fuzzing.Facts.Outcome("B"),
                    "pull Completed: EmbeddingSet.PublishEmbeddings Rejected(Fault)"),
                (18, Fuzzing.Facts.Outcome("B"),
                    "pull Completed: EmbeddingSet.PublishEmbeddings Rejected(Fault)"),
                (22, Fuzzing.Facts.Buffer("B"),
                    "buffer DerivationGeneration.PublishGeneration UnknownOperation, EmbeddingSet.PublishEmbeddings AwaitingGeneration"),
                (23, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Buffer("B")),
                    "pull Completed: EmbeddingSet.PublishEmbeddings Rejected(Fault); "
                    + "buffer DerivationGeneration.PublishGeneration UnknownOperation, EmbeddingSet.PublishEmbeddings AwaitingGeneration")],
        },
        ["d140-a-request-below-its-callers-minimum"] = new(7, 0)
        {
            Facts = [(5, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.CorroboratedBefore("B")),
                    "pull RefusedRuleVersion: ; last corroborated 00:00:00 before the wall clock")],
        },
        ["x7-a-second-write-of-a-message-whose-source-is-expunged"] = new(8, 0)
        {
            Counters = [Oracle.SecondWriteOfAWholeMessage, Oracle.SecondWriteRedacted],
            Facts = [(6, Fuzzing.Facts.SecondWrites("B"), "second writes Whole"), (7, Fuzzing.Facts.SecondWrites("B"), "second writes Redacted")],
        },
        ["r5-a-second-write-of-a-redacted-message"] = new(8, 0)
        {
            Counters = [Oracle.SecondWriteOfAMessageWithoutItsText],
            Facts = [(7, Fuzzing.Facts.SecondWrites("B"), "second writes Redacted")],
        },
        ["x7-two-sources-of-a-second-write-purged-in-turn"] = new(17, 0)
        {
            Counters = [Oracle.SecondWriteOfAWholeMessage, Oracle.SecondWriteBlanked, Oracle.SecondWriteRedacted],
            Facts = [(9, Fuzzing.Facts.SecondWrites("B"), "second writes Whole"), (14, Fuzzing.Facts.SecondWrites("B"), "second writes QuotedTextBlanked"),
                (16, Fuzzing.Facts.SecondWrites("B"), "second writes Redacted")],
        },
        ["x7-a-second-write-that-arrives-after-the-expunge"] = new(8, 0)
        {
            Counters = [Oracle.SecondWriteOfAWholeMessage, Oracle.SecondWriteRedacted],
            Facts = [(7, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.SecondWrites("B")), "pull Completed: Message.Update Rejected(SecondWrite); second writes Redacted")],
        },
        ["d145-a-redacted-second-creation-of-a-message-held-whole"] = new(10, 0)
        {
            Counters = [Oracle.RedactedSecondCreationOfAWholeMessage],
            Facts = [(8, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Message("B", "x4")), "pull Completed: Message.Create Rejected(Fault); x4 whole"), (9, Fuzzing.Facts.Alerts("B"), "alerts ChangeRejected of 1")],
        },
        ["d145-a-redacted-second-creation-holds-no-pruning"] = new(15, 0)
        {
            Counters = [Oracle.RedactedSecondCreationOfAWholeMessage],
            Facts = [(11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Stored("B", "c7.0"), Fuzzing.Facts.Message("B", "x4")), "pull Completed: Message.Create Rejected(Fault), Project.Update Applied; c7.0 stored Redacted; x4 whole"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Stored("B", "c7.0"), Fuzzing.Facts.Alerts("B")), "job ChangeLogPruning: 0 purged, 2 pruned, 0 collected, 0 vectors removed, 0 queued; c7.0 stored nowhere; alerts ChangeRejected of 1")],
        },
        ["d143-a-refused-fresh-adoption-of-a-restore-stopped-before-its-replay"] = new(10, 0)
        {
            Facts = [(9, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 0 streams"), (10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "restore Replaying, refused ReadOnly/ClockUncorroborated; mode Maintenance, restore Replaying, high-water mark of 0 streams")],
        },
        ["d145-the-sites-own-incarnation-in-the-answer-to-a-completion"] = new(12, 0)
        {
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Incarnations("A")), "restore Replaying; own incarnations 1 current, 1 retired, writes under the current one"),
                (11, Fuzzing.Facts.Incarnations("A"), "own incarnations 1 current, 2 retired, writes under the current one")],
        },
        ["d145-the-peers-new-incarnation-learned-at-a-refused-fresh-adoption"] = new(12, 0)
        {
            Facts = [(11, Fuzzing.Facts.KnownOf("A", "B"), "incarnations of B 1 current, 0 retired, the latest not current"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Incarnations("A"), Fuzzing.Facts.KnownOf("A", "B")),
                    "restore Replaying, refused ReadOnly/ClockUncorroborated; own incarnations 1 current, 1 retired, writes under the current one; incarnations of B 1 current, 1 retired, the latest current")],
        },
        ["d145-an-older-peer-instance-after-a-completion"] = new(19, 0)
        {
            Counters = [Oracle.OlderPeerAfterACompletion],
            Facts = [(11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.MarkReaches("A", "c6.0")), "restore Replaying; the mark reaches c6.0"),
                (14, Fuzzing.Facts.MarkReaches("A", "c6.0"), "the mark reaches c6.0"), (15, Fuzzing.Facts.Outcome("A"), "restore Replaying"), (18, Fuzzing.Facts.Outcome("A"), "restore Open")],
        },
        ["d145-the-sites-own-incarnation-in-the-answer-to-an-enabling"] = new(12, 0)
        {
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Incarnations("A")), "restore Adopted; own incarnations 1 current, 1 retired, writes under the current one"),
                (11, Fuzzing.Facts.Incarnations("A"), "own incarnations 1 current, 2 retired, writes under the current one")],
        },
        ["d145-an-older-peer-instance-after-an-enabling"] = new(19, 0)
        {
            Counters = [Oracle.OlderPeerAfterAnEnabling],
            Facts = [(11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.MarkReaches("A", "c6.0")), "restore Adopted; the mark reaches c6.0"),
                (14, Fuzzing.Facts.MarkReaches("A", "c6.0"), "the mark reaches c6.0"), (15, Fuzzing.Facts.Outcome("A"), "restore Replaying"), (18, Fuzzing.Facts.Outcome("A"), "restore Open")],
        },
        ["d145-a-quoted-text-blank-before-its-purge"] = new(15, 0)
        {
            Counters = [Oracle.BlankBeforeThePurge],
            Facts = [(12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Stored("A", "c9.0")), "job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued; c9.0 stored QuotedTextBlanked"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Stored("B", "c9.0"), Fuzzing.Facts.Message("B", "x9"), Fuzzing.Facts.InPurgeSet("B", "g3")), "c9.0 stored Whole; x9 with its quoted text blank; g3 not purged"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Stored("B", "c9.0"), Fuzzing.Facts.InPurgeSet("B", "g3")), "c9.0 stored QuotedTextBlanked; g3 purged")],
        },
        ["n3-a-creation-before-the-one-a-seed-carried"] = new(9, 0)
        {
            Facts = [(8, Fuzzing.Facts.Restore("B"), "mode Open, restore Open, high-water mark of 2 streams"),
                (9, Fuzzing.Facts.Stored("B", "c2.0"), "c2.0 stored Whole")],
        },
        ["d142-the-alert-ended-by-an-enabling-refused-at-pruned-history"] = new(10, 0)
        {
            PastPruned = [(8, 1)],
            Facts = [(7, Fuzzing.Facts.All(Fuzzing.Facts.Restore("B"), Fuzzing.Facts.AlertsNaming("B")), "mode OpenIsolated, restore OpenIsolated, high-water mark of 0 streams; alerts DeregisteredByPeer naming none"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Restore("B")), "restore PrunedHistory; mode OpenIsolated, restore OpenIsolated, high-water mark of 0 streams")],
        },
        ["d142-the-alert-ended-by-an-answered-completion"] = new(12, 0)
        {
            Facts = [(5, Fuzzing.Facts.AlertsNaming("B"), "alerts DeregisteredByPeer naming none"),
                (9, Fuzzing.Facts.Restore("B"), "mode Maintenance, restore Replaying, high-water mark of 0 streams"),
                (11, Fuzzing.Facts.Restore("B"), "mode Open, restore Open, high-water mark of 2 streams")],
        },
        ["d143-the-alert-ended-by-a-load-that-adopts-nothing"] = new(17, 0)
        {
            Facts = [(10, Fuzzing.Facts.AlertsNaming("B"), "alerts ChangeRejected naming A, DeregisteredByPeer naming none, LogicalCounterExhausted naming none"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Restore("B")), "restore Replaying, refused ReadOnly/LogicalCounterExhausted; mode Maintenance, restore Replaying, high-water mark of 0 streams"),
                (16, Fuzzing.Facts.Restore("B"), "mode OpenIsolated, restore OpenIsolated, high-water mark of 0 streams")],
        },
        ["k4-a-refusal-as-deregistered-after-one-as-not-registered"] = new(4, 0)
        {
            Facts = [(1, Fuzzing.Facts.Alerts("B"), "alerts PeerNotRegistered of 0"), (4, Fuzzing.Facts.Alerts("B"), "alerts DeregisteredByPeer of 0")],
        },
        ["k4-a-completion-stopped-at-pruned-history-registers-its-peer"] = new(13, 0)
        {
            Facts = [(12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Peers("A")),
                "restore PrunedHistory; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams; peers B Enabled")],
        },
        ["d143-a-completion-whose-fresh-adoption-is-refused"] = new(11, 0)
        {
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Incarnations("A")),
                "restore Replaying, refused ReadOnly/ClockUncorroborated; mode Maintenance, restore Replaying, high-water mark of 0 streams; own incarnations 1 current, 1 retired, writes under the current one")],
        },
        ["d143-the-alert-ended-by-the-stop-as-gone-back"] = new(10, 0)
        {
            Facts = [(2, Fuzzing.Facts.AlertsNaming("B"), "alerts PeerNotRegistered naming A"),
                (9, Fuzzing.Facts.Outcome("A"), "pull Unreachable: ")],
        },
        ["d5-a-waiting-set-whose-source-is-superseded"] = new(19, 0)
        {
            Facts = [(17, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Buffer("B")),
                    "pull Completed: PageRevision.AddRevision Applied; buffer DerivationGeneration.PublishGeneration UnknownOperation, EmbeddingSet.PublishEmbeddings AwaitingGeneration"),
                (18, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Buffer("B")),
                    "pull Completed: ; from the buffer EmbeddingSet.PublishEmbeddings Discarded(step 4); buffer DerivationGeneration.PublishGeneration UnknownOperation")],
        },
        ["d5-a-waiting-set-whose-space-is-retired"] = new(18, 0)
        {
            Facts = [(16, Fuzzing.Facts.Buffer("B"), "buffer DerivationGeneration.PublishGeneration UnknownOperation, EmbeddingSet.PublishEmbeddings AwaitingGeneration"),
                (17, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Buffer("B")),
                    "pull Completed: ; from the buffer EmbeddingSet.PublishEmbeddings Discarded(step 3); buffer DerivationGeneration.PublishGeneration UnknownOperation")],
        },
        ["d5-a-waiting-set-and-the-later-revision-released-after-it"] = new(19, 0)
        {
            Facts = [(16, Fuzzing.Facts.Buffer("B"),
                    "buffer DerivationGeneration.PublishGeneration UnknownOperation, EmbeddingSet.PublishEmbeddings AwaitingGeneration, PageRevision.AddRevision UnknownOperation"),
                (18, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Buffer("B")),
                    "pull Completed: ; from the buffer PageRevision.AddRevision Applied, EmbeddingSet.PublishEmbeddings Discarded(step 4); buffer DerivationGeneration.PublishGeneration UnknownOperation")],
        },
        ["x4-a-waiting-set-between-two-released-purges"] = new(24, 0)
        {
            Facts = [(21, Fuzzing.Facts.Buffer("B"),
                    "buffer Page.Purge UnknownOperation, DerivationGeneration.PublishGeneration UnknownOperation, EmbeddingSet.PublishEmbeddings AwaitingGeneration, Page.Purge UnknownOperation"),
                (23, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Buffer("B")),
                    "pull Completed: ; from the buffer Page.Purge Applied, EmbeddingSet.PublishEmbeddings Discarded(step 3), Page.Purge Applied; buffer DerivationGeneration.PublishGeneration UnknownOperation")],
        },
        ["x4-a-waiting-set-and-the-purge-of-its-page-released-after-it"] = new(21, 0)
        {
            Facts = [(18, Fuzzing.Facts.Buffer("B"),
                    "buffer DerivationGeneration.PublishGeneration UnknownOperation, EmbeddingSet.PublishEmbeddings AwaitingGeneration, Page.Purge UnknownOperation"),
                (20, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Buffer("B")),
                    "pull Completed: ; from the buffer DerivationGeneration.PublishGeneration Applied, EmbeddingSet.PublishEmbeddings Discarded(step 3), Page.Purge Applied; buffer empty")],
        },
        ["d4-a-waiting-set-whose-generation-the-site-derives-again"] = new(27, 0)
        {
            Facts = [(25, Fuzzing.Facts.Buffer("A"),
                    "buffer EmbeddingSet.PublishEmbeddings AwaitingGeneration"),
                (26, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Buffer("A")),
                    "committed, nothing logged; buffer empty")],
        },
        ["r5-a-second-write-of-each-kind-of-history"] = new(17, 0)
        {
            Facts = [(12, Fuzzing.Facts.Outcome("B"), "pull Completed: PageRevision.Update Rejected(SecondWrite)"),
                (13, Fuzzing.Facts.Outcome("B"), "pull Completed: DocumentVersion.Update Rejected(SecondWrite)"),
                (14, Fuzzing.Facts.Outcome("B"), "pull Completed: DocumentVersion.Update Rejected(SecondWrite)"),
                (15, Fuzzing.Facts.Outcome("B"), "pull Completed: Message.Update Rejected(SecondWrite)"),
                (16, Fuzzing.Facts.Outcome("B"), "pull Completed: AuditEvent.Update Rejected(SecondWrite)"),
                (18, Fuzzing.Facts.Outcome("A"), "pull Completed: PageRevision.Update NoOpStub")],
        },
        ["s106817-a-jumped-clock-behind-maintenance"] = new(9, 0)
        {
            Counters = [Oracle.RebootedOnceOpenKey],
            Facts = [(8, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")), "A Stopped, A#2 Maintenance, B Open; alerts ClockJumped naming none, WallClockParted naming none"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.Buffer("A")), "A Stopped, A#2 Open, B Open; buffer empty")],
        },
        ["s107156-an-older-restore-left-replaying"] = new(12, 0)
        {
            Counters = [Oracle.UnknownAtOlderReplayingKey],
            Facts = [(12, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A#2"), Fuzzing.Facts.Buffer("A#2"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.Instances()),
                "mode Maintenance, restore Replaying, high-water mark of 2 streams; buffer Page.Purge UnknownOperation; mode Maintenance, restore Replaying, high-water mark of 2 streams; "
                + "mode Maintenance, restore Replaying, high-water mark of 0 streams; A Stopped, A#2 Maintenance, A#3 Maintenance, B Stopped, B#2 Maintenance")],
        },
        ["s107463-a-seed-beside-its-exporter-gone-back"] = new(14, 0)
        {
            Counters = [Oracle.GoneBackRestoredForASeedKey],
            Facts = [(13, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.Marks("A")),
                "mode Maintenance, restore Replaying, high-water mark of 3 streams; "
                + "A Stopped, A#2 Maintenance, B Open, read-only IncarnationRetired, B#2 Open; marks A 9, B 3, B 3"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.Marks("A")),
                "mode Open, restore Open, high-water mark of 3 streams; mode Open, restore Open, high-water mark of 5 streams; "
                + "A Stopped, A#2 Open, B Open, read-only IncarnationRetired, B#2 Stopped, B#3 Stopped, B#4 Open; marks A 8, B 3, B 3")],
        },
        ["s108057-a-replay-waiting-for-a-current-incarnation-stopped-behind-one-gone-back"] = new(18, 0)
        {
            Counters = [Oracle.RestoredAgainBesideAnOlderGoneBackKey],
            Facts = [(17, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.Incarnations("A")),
                "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; "
                + "A GoneBack, A#2 Stopped, A#3 OpenDegraded, B Open, read-only IncarnationRetired, B#2 GoneBack; "
                + "own incarnations 1 current, 1 retired, writes under the current one"),
                (18, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Restore("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.Incarnations("A")),
                "mode Open, restore Open, high-water mark of 7 streams; mode Open, restore Open, high-water mark of 5 streams; "
                + "A GoneBack, A#2 Stopped, A#3 Stopped, A#4 Stopped, A#5 Open, B Open, read-only IncarnationRetired, B#2 Stopped, B#3 Open; "
                + "own incarnations 1 current, 4 retired, writes under the current one")],
        },
        ["s107497-an-isolated-restore-behind-a-retired-newest"] = new(17, 0)
        {
            Counters = [Oracle.F63BehindARetiredNewestKey],
            Facts = [(17, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.Incarnations("A"), Fuzzing.Facts.Marks("A")),
                "mode Maintenance, restore Replaying, high-water mark of 0 streams; "
                + "A Stopped, A#2 Maintenance, B Open, B#2 OpenIsolated, B#3 Open, read-only IncarnationRetired; "
                + "own incarnations 1 current, 1 retired, writes under the current one; no mark")],
        },
        ["s107598-each-site-to-be-seeded-from-the-other"] = new(26, 0)
        {
            Counters = [Ledger.PeerInReplayByLostHistory, Oracle.ReplayHeldForLostDependencyKey],
            Facts = [(22, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Buffer("B#1"), Fuzzing.Facts.Buffer("B")),
                "A Stopped, A#2 Stopped, A#3 Maintenance, B Open, read-only IncarnationRetired, B#2 Stopped, B#3 Open, B#4 OpenDegraded; "
                + "mode Maintenance, restore Replaying, high-water mark of 5 streams; "
                + "buffer Page.Create MissingDependencies, PageRevision.AddRevision MissingDependencies; "
                + "buffer Page.Create MissingDependencies, PageRevision.AddRevision MissingDependencies; buffer empty"),
                (26, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Buffer("A"), Fuzzing.Facts.Buffer("B"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B")),
                "A Stopped, A#2 Stopped, A#3 Stopped, A#4 Open, B Open, read-only IncarnationRetired, B#2 Stopped, B#3 Open, read-only IncarnationRetired, B#4 OpenDegraded; "
                + "mode Open, restore Open, high-water mark of 6 streams; "
                + "buffer Page.Create MissingDependencies, PageRevision.AddRevision MissingDependencies; "
                + "buffer Page.Create MissingDependencies, PageRevision.AddRevision MissingDependencies; alerts LostHistory naming A; "
                + "alerts LostHistory naming A")],
        },
        ["d134-blank-media-type"] = new(4, 0)
        {
            Facts = [(4, Fuzzing.Facts.All(Fuzzing.Facts.Files("A", "v3"), Fuzzing.Facts.Files("B", "v3")),
                "v3 no line 7 bytes, application/octet-stream; v3 no line 7 bytes, application/octet-stream")],
        },
        ["fields-of-files-and-texts"] = new(17, 0)
        {
            Counters = ["Field comment given", "Field comment blank", "Field summary given", "Field summary blank", "Field media type given", "Field media type not given",
                "Field file of no bytes", "Alert GenerationOutputDiffers"],
            Facts =
            [
                (15, Fuzzing.Facts.Files("B", "v3", "r10", "r11", "r12", "t5", "t6"),
                    "v3 ' as given ' 10 bytes, Text/Plain; charset=utf-8; r10 no line 0 bytes, application/octet-stream; r11 'two|lines'; r12 no line; t5 0 bytes, application/octet-stream; t6 10 bytes, application/pdf"),
                (17, Fuzzing.Facts.Files("A", "v3", "r10", "r11", "r12", "t5", "t6"),
                    "v3 stub no line; r10 no line 0 bytes, application/octet-stream; r11 'two|lines'; r12 no line; t5 0 bytes, application/octet-stream; t6 10 bytes, application/pdf"),
            ],
        },
        ["s105131-a-credential-for-a-group"] = new(3, 0)
        {
            Facts = [(81, Fuzzing.Facts.Outcome("B"), "refused Invalid, nothing logged")],
        },
        ["k4-fenced-site-neither-deregisters-nor-registers-its-peer"] = new(11, 0)
        {
            Facts = [(6, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/DeregisteredByPeer, nothing logged"),
                (7, Fuzzing.Facts.Outcome("A"), "refused ReadOnly/DeregisteredByPeer, nothing logged"), (10, Fuzzing.Facts.Outcome("A"), "pull Unreachable: ")],
        },
        ["s102521-redacted-where-the-purge-is-lost"] = new(10, 0)
        {
            Counters = [Ledger.RedactedWhosePurgeIsLost],
        },
        ["s100290-isolated-beside-an-older-peer-instance"] = new(14, 0)
        {
            Counters = [Oracle.IsolatedLeftBesideAnOlderPeerKey],
        },
        ["s100091-two-restores-beside-an-older-peer-instance"] = new(8, 0)
        {
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("K-1 (decision 122 (2)): A#2 kept the answer of B#1, and the row that came with it shows B#1 to be an older instance: the model drops that report")
            {
                Excuses = [KnownDisagreements.ReportOfAnOlderInstanceKept.At(75, "A", 2)],
            },
            Counters = [Oracle.Decision57BesideOlderKey],
        },
        ["i7-older-instance-pruned-a-stream-not-asked-for"] = new(16, 0)
        {
            Facts = [(10, Fuzzing.Facts.Outcome("B#1"), "job ChangeLogPruning: 0 purged, 7 pruned, 0 collected, 0 vectors removed, 0 queued"), (12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A")), "pull Completed: ; mode Maintenance, restore Adopted, high-water mark of 3 streams"), (13, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Replaying, high-water mark of 3 streams"), (14, Fuzzing.Facts.Outcome("A"), "pull Completed: Label.Create Applied"), (15, Fuzzing.Facts.Restore("A"), "mode Open, restore Open, high-water mark of 3 streams")],
        },
        ["c141-peer-put-back-during-a-restore"] = new(10, 0)
        {
            Facts = [(6, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 2 streams"), (8, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore Adopted, high-water mark of 2 streams"), (9, Fuzzing.Facts.Restore("A"), "mode Open, restore Open, high-water mark of 2 streams")],
        },
        ["floors18"] = new(24, 0)
        {
            Counters = ["Exchange RefusedDeregistered", "Exchange Unreachable", "Mode OpenIsolated", "Refusal Purged", "Restore mode isolated, through, beside",
                "X-2 local write refused as purged"],
        },
        ["s105422-two-histories-joined-past-a-pruned-stream"] = new(9, 0)
        {
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(61, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A#1")), "A Stopped, A#2 Open, B Stopped, B#2 Open; alerts GoneBack naming B")],
        },
        ["c152-put-back-and-pruned-to-its-peers-position-the-site-asks"] = new(11, 0)
        {
            PastPruned = [(9, 1)],
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(8, Fuzzing.Facts.LogStarts("A"),
                    "log start of A at 8 naming not that of B, of B at 3 naming that of B"),
                (9, Fuzzing.Facts.Outcome("A"),
                    "committed: PeerChanged"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")),
                    "pull GoneBack: ; A GoneBack, B Open; alerts GoneBack naming B")],
        },
        ["c152-put-back-and-pruned-to-its-peers-position-the-peer-asks"] = new(11, 0)
        {
            PastPruned = [(9, 1)],
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(8, Fuzzing.Facts.LogStarts("A"),
                    "log start of A at 8 naming not that of B, of B at 3 naming that of B"),
                (9, Fuzzing.Facts.Outcome("A"),
                    "committed: PeerChanged"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")),
                    "pull Unreachable: ; A GoneBack, B Open; alerts GoneBack naming B")],
        },
        ["c153-put-back-and-pruned-past-its-peers-position"] = new(14, 0)
        {
            PastPruned = [(10, 2)],
            Facts = [(9, Fuzzing.Facts.LogStarts("A"),
                    "log start of A at 9 naming a change no instance holds, of B at 3 naming that of B"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B")),
                    "pull Completed: ; A Open, B Open; no alert; alerts PrunedHistory naming A"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B")),
                    "pull Completed: ; A Open, B Open; no alert; alerts PrunedHistory naming A"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances()),
                    "pull Completed: ; A Open, B Open")],
        },
        ["c154-both-sites-pruned-to-their-heads"] = new(14, 0)
        {
            Facts = [(5, Fuzzing.Facts.All(Fuzzing.Facts.LogStarts("A"), Fuzzing.Facts.LogStarts("B")),
                    "log start of A at 7 naming a change no instance holds, of B at 3 naming a change no instance holds; log start of A at 7 naming a change no instance holds, of B at 3 naming a change no instance holds"),
                (6, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B")),
                    "pull Completed: ; A Open, B Open; no alert; no alert"),
                (7, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B")),
                    "pull Completed: ; A Open, B Open; no alert; no alert"),
                (9, Fuzzing.Facts.Outcome("A"),
                    "committed: PeerChanged"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B")),
                    "pull Completed: ; A Open, B Open; no alert; no alert"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B")),
                    "pull Completed: AuditEvent.Create Applied, AuditEvent.Create Applied; A Open, B Open; no alert; no alert"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B")),
                    "A Open, B Open; no alert; no alert")],
        },
        ["c155-a-restore-asks-a-peer-that-pruned-its-copy-to-there"] = new(13, 0)
        {
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(8, Fuzzing.Facts.All(Fuzzing.Facts.LogStarts("B"), Fuzzing.Facts.Stored("B", "c6.0")),
                    "log start of A at 8 naming that of A, of B at 3 naming that of A; c6.0 stored Whole"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B")),
                    "restore GoneBack, refused ReadOnly/GoneBack; mode GoneBack, restore GoneBack, high-water mark of 2 streams; alerts GoneBack naming B; no alert")],
        },
        ["c155-a-restore-asks-a-peer-that-was-seeded-to-there"] = new(11, 0)
        {
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(6, Fuzzing.Facts.All(Fuzzing.Facts.LogStarts("B"), Fuzzing.Facts.Stored("B", "c5.0")),
                    "log start of A at 8 naming that of A, of B at 3 naming that of A; c5.0 stored Whole"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B")),
                    "restore GoneBack, refused ReadOnly/GoneBack; mode GoneBack, restore GoneBack, high-water mark of 3 streams; alerts GoneBack naming B; no alert")],
        },
        ["c157-the-peer-has-received-one-change-more"] = new(15, 0)
        {
            PastPruned = [(12, 1)],
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(9, Fuzzing.Facts.LogStarts("A"),
                    "log start of A at 8 naming not that of B, of B at 3 naming that of B"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.LogStarts("A")),
                    "restore Open; log start of A at 8 naming not that of B, of B at 3 naming that of B"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B")),
                    "pull Completed: Site.Update Applied, AuditEvent.Create Applied, AuditEvent.Create Applied; A Stopped, A#2 Open, B Open; no alert; no alert"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")),
                    "pull GoneBack: ; A Stopped, A#2 GoneBack, B Open; alerts GoneBack naming B")],
        },
        ["c158-a-seed-of-a-pruned-head-the-exporter-asks"] = new(13, 0)
        {
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(7, Fuzzing.Facts.LogStarts("A"),
                    "log start of A at 8 naming that of B, of B at 3 naming that of B"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.LogStarts("B")),
                    "restore Open; log start of A at 8 naming a change no instance holds, of B at 3 naming a change no instance holds"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")),
                    "pull GoneBack: ; A GoneBack, B Stopped, B#2 Open; alerts GoneBack naming B")],
        },
        ["c158-a-seed-of-a-pruned-head-the-seeded-site-asks"] = new(13, 0)
        {
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(7, Fuzzing.Facts.LogStarts("A"),
                    "log start of A at 8 naming that of B, of B at 3 naming that of B"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.LogStarts("B")),
                    "restore Open; log start of A at 8 naming a change no instance holds, of B at 3 naming a change no instance holds"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")),
                    "pull Unreachable: ; A GoneBack, B Stopped, B#2 Open; alerts GoneBack naming B")],
        },
        ["c165-the-number-and-no-other"] = new(14, 0)
        {
            PastPruned = [(9, 4), (10, 4), (11, 4), (12, 4), (13, 4)],
            Facts = [(7, Fuzzing.Facts.Outcome("A"),
                    "job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued"),
                (8, Fuzzing.Facts.LogStarts("A"),
                    "log start of A at 12 naming a change no instance holds, of B at 3 naming that of B"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A")),
                    "refused Unacknowledged (1 purged) (4 pruned), nothing logged; peers B Deregistered"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A")),
                    "refused Unacknowledged (1 purged) (4 pruned), nothing logged; peers B Deregistered"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A")),
                    "refused Unacknowledged (1 purged) (4 pruned), nothing logged; peers B Deregistered"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A")),
                    "refused Unacknowledged (1 purged) (4 pruned), nothing logged; peers B Deregistered"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A")),
                    "committed: PeerChanged; peers B Enabled")],
        },
        ["c165-a-restored-site-is-asked-above-the-acknowledgement"] = new(13, 0)
        {
            PastPruned = [(10, 4), (11, 4), (12, 4)],
            Facts = [(9, Fuzzing.Facts.LogStarts("A"),
                    "log start of A at 8 naming a change no instance holds, of A#2 at 3 naming a change no instance holds, of B at 3 naming that of B"),
                (10, Fuzzing.Facts.Outcome("A"),
                    "refused Unacknowledged (4 pruned), nothing logged"),
                (11, Fuzzing.Facts.Outcome("A"),
                    "refused Unacknowledged (4 pruned), nothing logged"),
                (12, Fuzzing.Facts.Outcome("A"),
                    "committed: PeerChanged")],
        },
        ["c165-without-the-row-of-the-peers-site"] = new(9, 0)
        {
            PastPruned = [(7, 8), (8, 8)],
            Facts = [(3, Fuzzing.Facts.All(Fuzzing.Facts.KnownOf("A", "B"), Fuzzing.Facts.Peers("A")),
                    "incarnations of B 0 current, 0 retired, the latest not current; peers B Enabled"),
                (7, Fuzzing.Facts.Outcome("A"),
                    "refused Unacknowledged (8 pruned), nothing logged"),
                (8, Fuzzing.Facts.Outcome("A"),
                    "committed: PeerChanged")],
        },
        ["c163-an-alert-of-pruned-history-ends-with-the-registration"] = new(11, 0)
        {
            PastPruned = [(6, 2)],
            Facts = [(7, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.AlertsNaming("A")),
                    "pull Completed: ; alerts PrunedHistory naming B"),
                (8, Fuzzing.Facts.AlertsNaming("A"),
                    "no alert"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.AlertsNaming("A")),
                    "committed: PeerChanged; no alert"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.AlertsNaming("A")),
                    "pull Completed: ; alerts PrunedHistory naming B")],
        },
        ["c163-an-older-instances-word-stands-from-the-registration-on"] = new(14, 0)
        {
            PastPruned = [(9, 2)],
            Facts = [(8, Fuzzing.Facts.Outcome("B#1"),
                    "job ChangeLogPruning: 0 purged, 5 pruned, 0 collected, 0 vectors removed, 0 queued"),
                (9, Fuzzing.Facts.Outcome("B#1"),
                    "committed: PeerChanged"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.AlertsNaming("A")),
                    "pull Completed: ; alerts PrunedHistory naming B"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.AlertsNaming("A")),
                    "pull Completed: ; alerts PrunedHistory naming B"),
                (12, Fuzzing.Facts.AlertsNaming("A"),
                    "no alert"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.AlertsNaming("A")),
                    "committed: PeerChanged; alerts PrunedHistory naming B")],
        },
        ["s100403-written-before-going-back-and-two-after"] = new(10, 0)
        {
            Counters = [Ledger.BeforeGoingBackReported],
            Facts = [(117, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.LogStarts("A")),
                "A Stopped, A#2 Open, B Open, read-only IncarnationRetired, B#2 Open; no alert; log start of A at 10 naming that of B#2, of B at 3 naming that of B and that of B#2, of B#2 at 2 naming that of B#2")],
        },
        ["c164-nothing-of-another-stream-before-the-current-reports"] = new(13, 0)
        {
            Facts = [(8, Fuzzing.Facts.Outcome("A#1"),
                    "committed: PeerChanged"),
                (9, Fuzzing.Facts.Outcome("B#1"),
                    "pull Completed: Site.Update Applied, AuditEvent.Create Applied"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A#1"), Fuzzing.Facts.Instances()),
                    "pull Completed: ; A Open, read-only IncarnationRetired, A#2 Open, B Open, read-only IncarnationRetired, B#2 Open"),
                (11, Fuzzing.Facts.Outcome("A#1"),
                    "pull Completed: "),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A#1"), Fuzzing.Facts.AlertsNaming("A#1")),
                    "pull Completed: Site.Update Applied, AuditEvent.Create Applied; alerts SelfFenced naming none")],
        },
        ["c164-a-change-above-the-fence-waits-for-the-current-again"] = new(26, 0)
        {
            Facts = [(147, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.Parted("B")),
                    "pull Completed: ; A Open, read-only IncarnationRetired, A#2 Open, B Stopped, B#2 Stopped, B#3 OpenDegraded; no stream parted"),
                (149, Fuzzing.Facts.Outcome("B"),
                    "committed: PeerChanged"),
                (150, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A#1"), Fuzzing.Facts.Parted("B")),
                    "pull Completed: Site.Update buffered MissingDependencies, AuditEvent.Create Applied, AuditEvent.Create Applied, AuditEvent.Create Applied; no stream parted"),
                (151, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Parted("B")),
                    "pull Completed: ; no stream parted"),
                (152, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A#1"), Fuzzing.Facts.Parted("B")),
                    "pull Completed: ; parted stream of B fence+1 naming A")],
        },
        ["c164-another-change-at-one-sequence-does-not-wait"] = new(15, 0)
        {
            Facts = [(11, Fuzzing.Facts.Outcome("A"),
                    "restore Open"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Parted("A")),
                    "committed: PeerChanged; no stream parted"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.Parted("A")),
                    "pull Completed: ; A Stopped, A#2 Open, B Open, read-only IncarnationRetired, B#2 Open; parted stream of A fence+0 naming B")],
        },
        ["s104362-put-back-and-pruned-to-its-peers-position"] = new(15, 0)
        {
            PastPruned = [(108, 12), (110, 12)],
            Counters = [Oracle.GoneBackAtALogStartKey],
            Facts = [(107, Fuzzing.Facts.LogStarts("A"),
                    "log start of A at 12 naming not that of B"),
                (108, Fuzzing.Facts.Outcome("A"),
                    "refused Unacknowledged (1 purged) (12 pruned), nothing logged"),
                (110, Fuzzing.Facts.Outcome("A"),
                    "committed: PeerChanged"),
                (111, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")),
                    "A GoneBack, B Open; alerts GoneBack naming B")],
        },
        ["s108408-nothing-of-another-stream-before-the-current-reports"] = new(12, 0)
        {
            Facts = [(138, Fuzzing.Facts.Outcome("A"),
                    "committed: PeerChanged"),
                (166, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.InPurgeSet("A#1", "p154", "g155"), Fuzzing.Facts.InPurgeSet("A#2", "p154", "g155")),
                    "A Open, read-only IncarnationRetired, A#2 OpenDegraded, B Open, read-only IncarnationRetired, B#2 OpenDegraded; p154 not purged, g155 not purged; p154 purged, g155 purged")],
        },
        ["s110343-gone-back-by-another-instance-put-back"] = new(13, 0)
        {
            Counters = [Oracle.GoneBackByAnotherInstanceKey],
            Facts = [(11, Fuzzing.Facts.Instances(), "A Stopped, A#2 Open, B Open, read-only IncarnationRetired, B#2 Open"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("B#1")), "A Stopped, A#2 Open, B GoneBack, B#2 Open; alerts GoneBack naming A, SelfFenced naming none")],
        },
        ["s110315-parted-below-the-log-start"] = new(14, 0)
        {
            PastPruned = [(11, 2)],
            Counters = [Ledger.PartedBelowTheLogStartReported],
            Facts = [(12, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.AlertsNaming("B")), "A Open, B Open; no alert; alerts PrunedHistory naming A")],
        },
        ["s110227-restored-below-what-the-peer-knows"] = new(10, 0)
        {
            Counters = [Oracle.RestoredAgainWithoutCurrentKey, Oracle.SeededAfterARestoreRetiredAgainKey],
            Facts = [(8, Fuzzing.Facts.Instances(), "A Open, B Stopped, B#2 Stopped, B#3 Open"),
                (9, Fuzzing.Facts.Instances(), "A Open, B Stopped, B#2 Stopped, B#3 Open, read-only IncarnationRetired"),
                (10, Fuzzing.Facts.Instances(), "A Open, B Stopped, B#2 Stopped, B#3 Stopped, B#4 Stopped, B#5 Open")],
        },
        ["s110230-restore-held-the-waiting-change-applied-elsewhere"] = new(23, 0)
        {
            Counters = [Oracle.ReplayHeldForLostDependencyKey, Oracle.DependencyHeldOnlyPastAGapKey],
            Facts = [(180, Fuzzing.Facts.All(Fuzzing.Facts.Restore("B"), Fuzzing.Facts.Buffer("B")), "mode Maintenance, restore Replaying, high-water mark of 4 streams; buffer Project.Update MissingDependencies")],
        },
        ["c156-backed-up-registered-again-and-restored"] = new(12, 0)
        {
            PastPruned = [(9, 1)],
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.Incarnations("A"), Fuzzing.Facts.AlertsNaming("A")),
                    "restore GoneBack, refused NotAdopted; mode GoneBack, restore GoneBack, high-water mark of 0 streams; own incarnations 1 current, 0 retired, writes under none; alerts GoneBack naming B")],
        },
        ["i10-an-enabling-meets-the-log-start-alone"] = new(16, 0)
        {
            PastPruned = [(9, 1)],
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.LogStarts("A")),
                    "restore OpenIsolated; log start of A at 8 naming not that of B, of B at 3 naming that of B"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A")),
                    "restore GoneBack, refused ReadOnly/GoneBack; mode GoneBack, restore GoneBack, high-water mark of 0 streams; alerts GoneBack naming B"),
                (15, Fuzzing.Facts.Outcome("A"),
                    "refused ReadOnly/GoneBack, nothing logged")],
        },
        ["i10-a-completion-meets-the-log-start-alone"] = new(15, 0)
        {
            PastPruned = [(9, 1)],
            Counters = [Oracle.GoneBackReplacedKey],
            Facts = [(12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.LogStarts("A")),
                    "restore Replaying; mode Maintenance, restore Replaying, high-water mark of 0 streams; log start of A at 8 naming not that of B, of B at 3 naming that of B"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A")),
                    "restore GoneBack, refused ReadOnly/GoneBack; mode GoneBack, restore GoneBack, high-water mark of 0 streams; alerts GoneBack naming B")],
        },
        ["k1-a-prune-beside-the-export-of-a-seed"] = new(8, 0)
        {
            Facts = [(8, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.LogStarts("A")),
                    "RaceOutcome; log start of A at 8 naming that of B, of B at 3 naming that of B"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.LogStarts("B")),
                    "restore Open; log start of A at 8 naming a change no instance holds, of B at 3 naming a change no instance holds")],
        },
        ["c165-the-instance-that-acknowledged-is-no-longer-current"] = new(13, 0)
        {
            PastPruned = [(12, 8), (13, 8)],
            Facts = [(8, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.KnownOf("A", "B")),
                    "pull Completed: Site.Update Applied, AuditEvent.Create Applied; incarnations of B 1 current, 1 retired, the latest current"),
                (12, Fuzzing.Facts.Outcome("A"),
                    "refused Unacknowledged (8 pruned), nothing logged"),
                (13, Fuzzing.Facts.Outcome("A"),
                    "committed: PeerChanged")],
        },
        ["c196-a-refusal-as-deregistered-beside-the-deregistration"] = new(11, 0)
        {
            Facts = [(5, Fuzzing.Facts.All(Fuzzing.Facts.RacedWithADeregistration(), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Peers("A")),
                    "pull RefusedDeregistered with 0, deregistered, under way at once; A Open, B Open; no alert; peers B Deregistered"),
                (6, Fuzzing.Facts.Outcome("A"),
                    "committed: Label Create"),
                (7, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")),
                    "committed: PeerChanged; A Open, B Open; no alert"),
                (8, Fuzzing.Facts.Outcome("A"),
                    "committed: Label Create"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")),
                    "pull RefusedDeregistered: ; A Open, read-only DeregisteredByPeer, B Open; alerts DeregisteredByPeer naming none"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")),
                    "pull Completed: AuditEvent.Create Applied, AuditEvent.Create Applied; A Open, B Open; no alert"),
                (12, Fuzzing.Facts.Outcome("A"),
                    "committed: Label Create")],
        },
        ["c196-a-refusal-as-not-registered-beside-the-deregistration"] = new(3, 0)
        {
            Facts = [(3, Fuzzing.Facts.All(Fuzzing.Facts.RacedWithADeregistration(), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("B"), Fuzzing.Facts.Peers("B")),
                    "pull NotRegistered with 0, deregistered, under way at once; A Open, B Open; no alert; peers A Deregistered"),
                (4, Fuzzing.Facts.Outcome("B"),
                    "committed: Label Create")],
        },
        ["c164-another-change-of-a-stream-the-older-instance-does-not-know"] = new(25, 0)
        {
            Facts = [(17, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A#1"), Fuzzing.Facts.Instances()),
                    "pull Completed: Site.Update buffered MissingDependencies, AuditEvent.Create Applied, Label.Create Applied; A Open, read-only IncarnationRetired, A#2 Open, B Stopped, B#2 Open"),
                (21, Fuzzing.Facts.Outcome("B"),
                    "restore Open"),
                (23, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Parted("B")),
                    "committed: PeerChanged; no stream parted"),
                (24, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Instances(), Fuzzing.Facts.Parted("B")),
                    "pull Completed: ; A Open, read-only IncarnationRetired, A#2 Open, B Stopped, B#2 Stopped, B#3 Open; parted stream of B fence+0 naming A")],
        },
        ["k1-a-forged-change-beyond-the-head-moves-no-log-start"] = new(9, 0)
        {
            Facts = [(3, Fuzzing.Facts.Outcome("B"),
                    "pull Completed: Project.Create Rejected(Fault)"),
                (6, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.LogStarts("B")),
                    "job ChangeLogPruning: 0 purged, 5 pruned, 0 collected, 0 vectors removed, 0 queued; log start of A at 8 naming that of A, of B at 3 naming that of A"),
                (8, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("B")),
                    "A Open, B Open; alerts ChangeRejected naming A")],
        },
        ["g7-vectors-of-the-generation-before-leave-the-source-due"] = new(15, 0)
        {
            Counters = [Oracle.OtherGenerationWhileDueKey],
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Due("B")),
                    "job EmbeddingReconciler: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 1 queued; 1 due"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Due("B")),
                    "committed: EmbeddingSet PublishEmbeddings listing 2; 1 due"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Due("B")),
                    "committed: EmbeddingSet PublishEmbeddings listing 2; nothing due")],
        },
        ["g7-vectors-of-the-first-of-two-generations-leave-the-source-due"] = new(15, 0)
        {
            Counters = [Oracle.OtherGenerationWhileDueKey],
            Facts = [(11, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Due("B")),
                    "job EmbeddingReconciler: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 1 queued; 1 due"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Due("B")),
                    "committed: EmbeddingSet PublishEmbeddings listing 2; 1 due"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Due("B")),
                    "job EmbeddingReconciler: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 1 queued; 1 due"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.Due("B")),
                    "committed: EmbeddingSet PublishEmbeddings listing 2; nothing due")],
        },
        ["c162-pruned-history-at-a-site-that-has-registered-no-peer"] = new(7, 0)
        {
            PastPruned = [(6, 6)],
            Facts = [(5, Fuzzing.Facts.Outcome("B"), "job ChangeLogPruning: 0 purged, 6 pruned, 0 collected, 0 vectors removed, 0 queued"),
                (7, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A"), Fuzzing.Facts.AlertsNaming("A")), "pull Completed: ; no peer; alerts PrunedHistory naming B")],
            Ahead = new("C-162 (K-1, I-7): the alert of pruned history at a site that has not registered the peer that answered: the model raises it and the product does not",
                (7, "pull Completed: ; no peer; no alert"))
            {
                Excuses = [KnownDisagreements.PrunedHistoryWithoutThePeer.At(7, "A", 1)],
            },
        },
        ["c162-pruned-history-at-a-site-that-holds-the-row-and-never-registered-its-peer"] = new(8, 0)
        {
            PastPruned = [(7, 6)],
            Facts = [(1, Fuzzing.Facts.All(Fuzzing.Facts.KnownOf("A", "B"), Fuzzing.Facts.Peers("A"), Fuzzing.Facts.AlertsNaming("A")), "incarnations of B 1 current, 0 retired, the latest current; no peer; no alert"),
                (8, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A"), Fuzzing.Facts.AlertsNaming("A")), "pull Completed: ; no peer; alerts PrunedHistory naming B")],
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("C-162, its clause for a site that holds the row (K-1, I-7, decision 167): the model raises the alert at a site that has never registered the peer that answered, and the product does not",
                (8, "pull Completed: ; no peer; no alert"))
            {
                Excuses = [KnownDisagreements.PrunedHistoryWithoutThePeer.At(8, "A", 1)],
            },
        },
        ["x3-a-second-copy-of-a-delete-at-the-site-that-wrote-it"] = new(9, 0)
        {
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.PeersCurrent("B"), Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.InPurgeSet("B", "g2")), "current A; job Retention: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued; g2 not purged")],
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("X-3 (decision 166): the model waits for each of the two delete records, and no peer can ever acknowledge the one that is no part of its stream; the product asks the first alone, and purges",
                (9, "current A; job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued; g2 purged"))
            {
                Parting = PurgedBesideASecondCopy("siteB", "siteB/#3", 5),
            },
        },
        ["x3-a-second-copy-of-a-delete-at-the-site-that-received-it"] = new(9, 0)
        {
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.PeersCurrent("A"), Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.InPurgeSet("A", "g2")), "current B; job Retention: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued; g2 not purged")],
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("X-3 (decision 166): the model waits for each of the two delete records, and no peer can ever acknowledge the one that is no part of its stream; the product asks the first alone, and purges",
                (9, "current B; job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued; g2 purged"))
            {
                Parting = PurgedBesideASecondCopy("siteA", "siteA/#1", 11),
            },
        },
        ["x3-a-forged-delete-alone-the-latest-in-the-stream-of-the-peer"] = new(9, 0)
        {
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.PeersCurrent("A"), Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.InPurgeSet("A", "g2")), "current B; job Retention: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued; g2 not purged")],
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("X-3 (decision 166): the model waits for the forged record, the latest of the two, which no peer can ever acknowledge though its stream is the peer's own; the product purges",
                (9, "current B; job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued; g2 purged"))
            {
                Parting = PurgedBesideASecondCopy("siteA", "siteA/#1", 11, "1767225600000.4294967295@siteB/#3"),
            },
        },
        ["x3-the-purge-comes-from-the-site-without-the-second-copy"] = new(11, 0)
        {
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.InPurgeSet("B", "g2")), "job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued; g2 not purged"),
                (10, Fuzzing.Facts.InPurgeSet("B", "g2"), "g2 purged")],
        },
        ["x3-a-start-on-another-rule-version-and-a-pull-too-long-ago"] = new(14, 0)
        {
            Facts = [(7, Fuzzing.Facts.PeersCurrent("A"), "current B"),
                (11, Fuzzing.Facts.PeersCurrent("A"), "no peer current"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.PeersCurrent("A"), Fuzzing.Facts.Outcome("A")), "no peer current; job Retention: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued"),
                (13, Fuzzing.Facts.PeersCurrent("A"), "current B"),
                (14, Fuzzing.Facts.Outcome("A"), "job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued")],
        },
        ["x3-a-start-on-another-rule-version-and-a-change-that-waits"] = new(17, 0)
        {
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.PeersCurrent("A"), Fuzzing.Facts.Outcome("A")), "no peer current; pull Completed: Label.Create buffered ClockSkew"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.PeersCurrent("A"), Fuzzing.Facts.Buffer("A")), "no peer current; buffer Label.Create ClockSkew"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.PeersCurrent("A"), Fuzzing.Facts.Outcome("A")), "no peer current; job Retention: 0 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued"),
                (15, Fuzzing.Facts.PeersCurrent("A"), "current B"),
                (16, Fuzzing.Facts.Outcome("A"), "job Retention: 1 purged, 0 pruned, 0 collected, 0 vectors removed, 0 queued")],
        },
        ["k2-an-enabling-where-the-restore-stopped-at-pruned-history-after-its-adoption"] = new(14, 0)
        {
            Facts = [(9, Fuzzing.Facts.Answer(), "Adopted, incarnation of A#2, no refusal"),
                (12, Fuzzing.Facts.Restore("A"), "mode Maintenance, restore PrunedHistory, high-water mark of 0 streams"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Answer(), Fuzzing.Facts.Restore("A")), "PrunedHistory, incarnation of A#2, no refusal; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams"),
                (14, Fuzzing.Facts.All(Fuzzing.Facts.Answer(), Fuzzing.Facts.Restore("A")), "PrunedHistory, incarnation of A#2, no refusal; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams")],
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("K-2 (decision 165 (1)): the model reports the step and no refusal, and the product refuses the enabling as invalid beside it",
                (14, "PrunedHistory, incarnation of A#2, refused Invalid; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams"))
            {
                Excuses = [KnownDisagreements.EnablingRefusedWherePrunedHistoryStopped.AtTheOutcomeOf(14)],
            },
        },
        ["k2-an-enabling-where-the-restore-stopped-at-pruned-history-before-its-adoption"] = new(11, 0)
        {
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.Answer(), Fuzzing.Facts.Incarnations("A")), "PrunedHistory, no incarnation, no refusal; own incarnations 1 current, 0 retired, writes under none"),
                (10, Fuzzing.Facts.Answer(), "PrunedHistory, no incarnation, no refusal"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.Answer(), Fuzzing.Facts.Restore("A")), "PrunedHistory, no incarnation, no refusal; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams")],
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("K-2 (decision 165 (1)): the model reports the step and no refusal, and the product refuses the enabling as invalid beside it",
                (11, "PrunedHistory, no incarnation, refused Invalid; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams"))
            {
                Excuses = [KnownDisagreements.EnablingRefusedWherePrunedHistoryStopped.AtTheOutcomeOf(11)],
            },
        },
        ["k2-an-enabling-at-a-site-open-isolated-that-the-check-refuses"] = new(12, 0)
        {
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.Answer(), Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")), "PrunedHistory, incarnation of A#2, no refusal; A Stopped, A#2 OpenIsolated, B Open; alerts PrunedHistory naming B"),
                (11, Fuzzing.Facts.Outcome("A"), "committed: Label Create"),
                (12, Fuzzing.Facts.All(Fuzzing.Facts.Answer(), Fuzzing.Facts.Instances()), "PrunedHistory, incarnation of A#2, no refusal; A Stopped, A#2 OpenIsolated, B Open")],
        },
        ["c163-registered-again-without-the-row-of-the-peer"] = new(10, 0)
        {
            PastPruned = [(6, 5)],
            Facts = [(7, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Peers("A"), Fuzzing.Facts.AlertsNaming("A")), "pull Completed: ; peers B Enabled; alerts PrunedHistory naming B"),
                (8, Fuzzing.Facts.All(Fuzzing.Facts.Peers("A"), Fuzzing.Facts.AlertsNaming("A")), "peers B Deregistered; no alert"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Peers("A"), Fuzzing.Facts.AlertsNaming("A")), "peers B Enabled; alerts PrunedHistory naming B"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.AlertsNaming("A")), "pull Completed: ; alerts PrunedHistory naming B")],
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("C-163 without the peer's row (K-4, K-1, decision 165 (2)): the alert stands from the registration on in the model, and from the next exchange on in the product",
                (9, "peers B Enabled; no alert"))
            {
                Excuses = [KnownDisagreements.PrunedHistoryOnceRegisteredAgain.At(9, "A", 1)],
            },
        },
        ["c163-the-word-of-an-instance-learned-later-to-be-an-older-one"] = new(21, 0)
        {
            PastPruned = [(8, 2)],
            Facts = [(9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.AlertsNaming("A")), "pull Completed: ; alerts PrunedHistory naming B"),
                (16, Fuzzing.Facts.All(Fuzzing.Facts.KnownOf("A", "B"), Fuzzing.Facts.AlertsNaming("A")), "incarnations of B 1 current, 1 retired, the latest current; alerts PrunedHistory naming B"),
                (17, Fuzzing.Facts.AlertsNaming("A"), "alerts PrunedHistory naming B"),
                (18, Fuzzing.Facts.All(Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A")), "mode Open, restore Open, high-water mark of 3 streams; alerts PrunedHistory naming B"),
                (19, Fuzzing.Facts.AlertsNaming("A"), "no alert"),
                (20, Fuzzing.Facts.AlertsNaming("A"), "alerts PrunedHistory naming B")],
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("C-163 (K-1, K-4, decision 168 (2)): what B#1 has pruned of its own stream raises the alert beyond B#2's report in the model; the product drops it with the rest of B#1's report",
                (17, "no alert"), (18, "mode Open, restore Open, high-water mark of 3 streams; no alert"), (20, "no alert"))
            {
                Excuses = [.. new[] { 17, 18, 20 }.Select(step => KnownDisagreements.WordOfAnInstanceLearnedToBeOlder.At(step, "A", 2))],
            },
        },
        ["c163-the-later-word-of-an-instance-learned-later-to-be-an-older-one"] = new(20, 0)
        {
            PastPruned = [(8, 2)],
            Facts = [(16, Fuzzing.Facts.All(Fuzzing.Facts.KnownOf("A", "B"), Fuzzing.Facts.AlertsNaming("A")), "incarnations of B 1 current, 1 retired, the latest current; alerts PrunedHistory naming B"),
                (18, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.AlertsNaming("A")), "pull Completed: ; no alert"),
                (19, Fuzzing.Facts.AlertsNaming("A"), "no alert")],
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("C-163 (K-1, decision 168 (2)): what B#1 says later of its stream replaces its first word in the report that A#2 keeps in the model; the product keeps that word until B#2 reports",
                (18, "pull Completed: ; alerts PrunedHistory naming B"))
            {
                Excuses = [KnownDisagreements.FirstWordOfAnOlderInstanceKept.At(18, "A", 2)],
            },
        },
        ["c163-registered-again-beside-an-older-word-that-the-report-showed-too"] = new(13, 0)
        {
            PastPruned = [(7, 2)],
            Facts = [(8, Fuzzing.Facts.All(Fuzzing.Facts.KnownOf("A", "B"), Fuzzing.Facts.AlertsNaming("A")), "incarnations of B 1 current, 0 retired, the latest current; alerts PrunedHistory naming B"),
                (11, Fuzzing.Facts.All(Fuzzing.Facts.KnownOf("A", "B"), Fuzzing.Facts.AlertsNaming("A")), "incarnations of B 1 current, 1 retired, the latest current; alerts PrunedHistory naming B"),
                (12, Fuzzing.Facts.AlertsNaming("A"), "no alert"),
                (13, Fuzzing.Facts.AlertsNaming("A"), "alerts PrunedHistory naming B")],
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("C-163 (K-4, decision 168 (2)): B#1's word on its own stream, kept beside B#2's report in the model, stands from the registration again on; the product dropped it when B#2's report replaced B#1's",
                (13, "no alert"))
            {
                Excuses = [KnownDisagreements.WordOfAnInstanceLearnedToBeOlder.At(13, "A", 1)],
            },
        },
        ["c163-a-peer-seeded-from-the-site-that-holds-an-older-word"] = new(14, 0)
        {
            PastPruned = [(7, 2)],
            Facts = [(11, Fuzzing.Facts.All(Fuzzing.Facts.KnownOf("A", "B"), Fuzzing.Facts.AlertsNaming("A")), "incarnations of B 1 current, 1 retired, the latest current; alerts PrunedHistory naming B"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.KnownOf("A", "B"), Fuzzing.Facts.AlertsNaming("A")), "incarnations of B 1 current, 2 retired, the latest current; alerts PrunedHistory naming B"),
                (14, Fuzzing.Facts.AlertsNaming("A"), "alerts PrunedHistory naming B")],
            // Taken out by: decision 122, part B, step 2b.
            Ahead = new("C-163 (K-1, decision 168 (2)): B#1's word on its own stream, kept beside B#2's report in the model, outlasts the report of the seeded B#3 too; the product dropped it when B#2's report replaced B#1's",
                (13, "incarnations of B 1 current, 2 retired, the latest current; no alert"), (14, "no alert"))
            {
                Excuses = [.. new[] { 13, 14 }.Select(step => KnownDisagreements.WordOfAnInstanceLearnedToBeOlder.At(step, "A", 1))],
            },
        },
        ["k4-the-alert-of-a-refusal-as-not-registered-ends-with-the-deregistration"] = new(5, 0)
        {
            Facts = [(1, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.AlertsNaming("B")),
                    "pull NotRegistered: ; alerts PeerNotRegistered naming A"),
                (2, Fuzzing.Facts.AlertsNaming("B"),
                    "no alert"),
                (3, Fuzzing.Facts.AlertsNaming("B"),
                    "no alert"),
                (4, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("B"), Fuzzing.Facts.AlertsNaming("B")),
                    "pull NotRegistered: ; alerts PeerNotRegistered naming A")],
        },
        ["k4-an-enabling-answered-beside-the-deregistration"] = new(9, 0)
        {
            Facts = [(7, Fuzzing.Facts.All(Fuzzing.Facts.RacedWithADeregistration(), Fuzzing.Facts.Instances(), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Peers("A")),
                    "restore Open, deregistered, under way at once; A Stopped, A#2 Open, B Open; mode Open, restore Open, high-water mark of 2 streams; no alert; peers B Deregistered"),
                (8, Fuzzing.Facts.Outcome("A"),
                    "committed: Label Create"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")),
                    "A Stopped, A#2 Open, B Open; no alert")],
        },
        ["k4-an-enabling-unanswered-beside-the-deregistration"] = new(9, 0)
        {
            Facts = [(7, Fuzzing.Facts.All(Fuzzing.Facts.RacedWithADeregistration(), Fuzzing.Facts.Instances(), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Peers("A")),
                    "restore Open, deregistered, under way at once; A Stopped, A#2 Open, B Open; mode Open, restore Open, high-water mark of 2 streams; no alert; peers B Deregistered"),
                (10, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")),
                    "A Stopped, A#2 Open, B Open; no alert")],
        },
        ["k4-an-enabling-refused-beside-the-deregistration"] = new(8, 0)
        {
            Facts = [(7, Fuzzing.Facts.All(Fuzzing.Facts.RacedWithADeregistration(), Fuzzing.Facts.Instances(), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Peers("A")),
                    "restore Open, deregistered, under way at once; A Stopped, A#2 Open, B Open; mode Open, restore Open, high-water mark of 2 streams; no alert; peers B Deregistered"),
                (8, Fuzzing.Facts.Outcome("A"),
                    "committed: Label Create"),
                (9, Fuzzing.Facts.All(Fuzzing.Facts.Outcome("A"), Fuzzing.Facts.Instances()),
                    "committed: PeerChanged; A Stopped, A#2 Open, B Open")],
        },
        ["k4-an-enabling-an-older-instance-answers-beside-the-deregistration"] = new(12, 0)
        {
            Facts = [(10, Fuzzing.Facts.All(Fuzzing.Facts.RacedWithADeregistration(), Fuzzing.Facts.Instances(), Fuzzing.Facts.Restore("A"), Fuzzing.Facts.AlertsNaming("A"), Fuzzing.Facts.Peers("A")),
                    "restore Open, deregistered, under way at once; A Stopped, A#2 Open, B Open, read-only IncarnationRetired, B#2 Stopped; mode Open, restore Open, high-water mark of 3 streams; no alert; peers B Deregistered"),
                (12, Fuzzing.Facts.Outcome("A"),
                    "committed: PeerChanged"),
                (13, Fuzzing.Facts.All(Fuzzing.Facts.Instances(), Fuzzing.Facts.AlertsNaming("A")),
                    "A Stopped, A#2 Open, B Open, read-only IncarnationRetired, B#2 Open; no alert")],
        },
    };

    /// <summary>
    /// A restore rejoining, stopped before its replay; 300 s; the peer out of reach; a reboot; a write refused for
    /// maintenance; the flag set; the completion, which opens and writes nothing; the flag cleared; a write.
    /// </summary>
    private static Step[] CompletionAfterReboot() =>
    [
        new ClockChangeStep(1, null, "Elapse", 1, false, 0),
        new CreateLabelStep(2, "A", "l2", "own stamp"),
        new CreateProjectStep(3, "B", "p3", "ops"),
        new PullStep(4, "A", "B", "Everything", [], 0, 0L, null, false, null),
        new TakeBackupStep(5, "A", "b5"),
        new RestoreBackupStep(6, "b5", true, true, true, false, null),
        new ClockChangeStep(8, null, "Elapse", 300, false, 0),
        new LinkStep(9, "A", "B", false),
        new ClockChangeStep(10, "A", "Reboot", 0, false, 0),
        new CreateLabelStep(11, "A", "l11", "after the reboot"),
        new ClockChangeStep(12, "A", "OsFlag", 0, true, 0),
        new CompleteRestoreStep(13, "A"),
        new ClockChangeStep(14, "A", "OsFlag", 0, false, 0),
        new CreateLabelStep(15, "A", "l15", "an ordinary write"),
        new ConvergeStep(16),
    ];

    /// <summary>
    /// How many runs the fixture makes at once (round eighteen: two; four since P1A-1): lanes, each taking the next seed or history
    /// in the set's order. Every run builds its own worlds, product and model, and what the simulation keeps for the
    /// whole process (the names of its in-memory databases and stores, the model's vault of seeds) is a set of keys
    /// taken by atomic increments, which no comparison reads; so a run's result does not depend on what runs beside
    /// it, as it does not when the test classes of this assembly run beside each other. The results are gathered,
    /// and the counters summed, in the set's order whichever lane ran them. A fixed number, not the machine's.
    /// </summary>
    public const int Lanes = 4;

    private readonly int _lanes;

    public FixedSeedRuns()
        : this(Lanes)
    {
    }

    /// <summary>The fixture with another number of lanes: one runs the set one item at a time, in its order.</summary>
    internal FixedSeedRuns(int lanes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(lanes, 1);
        _lanes = lanes;
    }

    public Dictionary<ulong, RunReport> Reports { get; } = [];

    public Dictionary<string, RunReport> HistoryReports { get; } = [];

    public Coverage Coverage { get; } = new();

    public Coverage ModelCoverage { get; } = new();

    /// <summary>How many differing lines each known disagreement excused over the set, and in how many runs.</summary>
    public SortedDictionary<string, (int Lines, int Runs)> Excused { get; } = new(StringComparer.Ordinal);

    public TimeSpan Elapsed { get; private set; }

    public async ValueTask InitializeAsync()
    {
        var clock = Stopwatch.StartNew();
        var runs = Seeds.Select(seed => (Func<Task<RunReport>>)(() => Oracle.Run(Generator.Draw(seed, Weights))))
            .Concat(Histories.Select(h => (Func<Task<RunReport>>)(() => Oracle.Run(h.History, new OracleOptions { Watch = WatchOf(h.Name), Excuses = ExcusesOf(h.Name), Parting = PartingOf(h.Name) }))))
            .ToArray();
        var reports = new RunReport[runs.Length];
        var next = -1;
        async Task Lane()
        {
            for (var i = Interlocked.Increment(ref next); i < runs.Length; i = Interlocked.Increment(ref next))
            {
                reports[i] = await runs[i]();
            }
        }

        await Task.WhenAll(Enumerable.Range(0, _lanes).Select(_ => Task.Run(Lane)));

        for (var i = 0; i < Seeds.Length; i++)
        {
            Reports[Seeds[i]] = Gathered(reports[i]);
        }

        for (var i = 0; i < Histories.Length; i++)
        {
            HistoryReports[Histories[i].Name] = Gathered(reports[Seeds.Length + i]);
        }

        Elapsed = clock.Elapsed;
    }

    /// <summary>The excuses a run of the fixed history has: those that stand for every run, and its own where the model is ahead in it.</summary>
    public static IReadOnlyList<KnownDisagreement> ExcusesOf(string? name) =>
        name is not null && Expected.GetValueOrDefault(name)?.Ahead is { } ahead ? [.. KnownDisagreements.All, .. ahead.Excuses] : KnownDisagreements.All;

    /// <summary>The step at which the two worlds of the fixed history part, where they do.</summary>
    public static Parting? PartingOf(string? name) => name is null ? null : Expected.GetValueOrDefault(name)?.Ahead?.Parting;

    internal static Dictionary<int, Func<WorldRun, StepResult, Task<string>>>? WatchOf(string name) =>
        Expected.TryGetValue(name, out var expected) && expected.Facts.Length > 0 ? expected.Facts.ToDictionary(f => f.Step, f => f.Fact) : null;

    private RunReport Gathered(RunReport report)
    {
        Coverage.Add(report.Coverage);
        ModelCoverage.Add(report.ModelCoverage);
        foreach (var (name, count) in report.Excused)
        {
            var (lines, runs) = Excused.GetValueOrDefault(name);
            Excused[name] = (lines + count, runs + 1);
        }

        return report;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class FixedSeedTests(FixedSeedRuns runs, ITestOutputHelper output) : IClassFixture<FixedSeedRuns>
{
    public static TheoryData<ulong> Seeds => [.. FixedSeedRuns.Seeds];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void A_fixed_seed_finds_nothing_but_the_known_disagreements(ulong seed)
    {
        var report = runs.Reports[seed];
        output.WriteLine(report.Summary());
        Assert.False(report.Failed, report.Summary() + Environment.NewLine + "The history, to replay or reduce:" + Environment.NewLine + report.History.ToJson());

        // R1 of the review: every fixed seed compares product and model to its end.
        Assert.True(report.CrossStopped is null, $"seed {seed} compared product and model only until {report.CrossStopped}");
    }

    public static TheoryData<string> Histories => [.. FixedSeedRuns.Histories.Select(h => h.Name)];

    /// <summary>Each fixed history built by hand runs clean and compared to its end, as a fixed seed does (round fifteen).</summary>
    [Theory]
    [MemberData(nameof(Histories))]
    public void A_fixed_history_finds_nothing(string name)
    {
        var report = runs.HistoryReports[name];
        output.WriteLine(report.Summary());
        Assert.False(report.Failed, report.Summary());
        if (FixedSeedRuns.PartingOf(name) is { } parting)
        {
            Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"step {parting.Step} ({parting.Name})"), report.CrossStopped);
            return;
        }

        Assert.True(report.CrossStopped is null, $"the fixed history {name} compared product and model only until {report.CrossStopped}");
    }

    /// <summary>
    /// Ruling V3 of the second review: each fixed history still reaches what it was built for: its steps performed and
    /// skipped exactly, its counters reached, and at each watched step the same fact in both worlds as expected.
    /// </summary>
    [Theory]
    [MemberData(nameof(Histories))]
    public void A_fixed_history_reaches_what_it_was_built_for(string name)
    {
        var report = runs.HistoryReports[name];
        Assert.True(FixedSeedRuns.Expected.TryGetValue(name, out var expected), $"the fixed history {name} states nothing it reaches");
        var facts = expected.Facts.Select(f => (f.Step, Wanted: f.Wanted, Got: report.Facts.GetValueOrDefault(f.Step) ?? [])).ToList();
        foreach (var (step, wanted, got) in facts)
        {
            output.WriteLine($"step {step}: wanted {wanted}");
            foreach (var line in got)
            {
                output.WriteLine($"  {line}");
            }
        }

        Assert.Equal((expected.Performed, expected.Skipped), (report.StepsPerformed, report.StepsSkipped));
        foreach (var counter in expected.Counters)
        {
            Assert.True(report.Coverage[counter] > 0, $"the fixed history {name} no longer reaches {counter}");
        }

        if (expected.Ahead is { } ahead)
        {
            output.WriteLine("the model is ahead: " + ahead.Case);
            Assert.All(ahead.Facts, f => Assert.Contains(expected.Facts, e => e.Step == f.Step && e.Wanted != f.Got));
            Assert.All(ahead.Excuses.Select(e => e.Name).Concat(ahead.Parting is { } parting ? [parting.Name] : []), e =>
                Assert.True(report.Excused.ContainsKey(e), $"{name} no longer shows the difference {e} excused in it: take the excuse out"));
        }

        foreach (var (step, wanted, got) in facts)
        {
            Assert.Equal(["product: " + expected.OfTheProduct(step, wanted), "model: " + wanted], got);
        }

        // K-4 (decisions 122 and 152): the numbers a registration again acknowledged. A step states its number itself, so that a wrong count of the harness is told from it.
        Assert.Equal(expected.PastPruned, report.RegisteredPastPruned.Select(r => (r.Step, r.Counted)));
        var converging = report.History.Steps.OfType<ConvergeStep>().Select(s => s.Id).ToHashSet();
        Assert.All(report.RegisteredPastPruned.Where(r => !converging.Contains(r.Step)), r => Assert.Equal(r.Counted, r.Stated));
    }

    /// <summary>Ruling V3: every fixed history states what it reaches, and nothing is stated of a history not in the set.</summary>
    [Fact]
    public void Every_fixed_history_states_what_it_reaches()
    {
        Assert.Equal(FixedSeedRuns.Histories.Select(h => h.Name).Order(StringComparer.Ordinal), FixedSeedRuns.Expected.Keys.Order(StringComparer.Ordinal));
        Assert.All(FixedSeedRuns.Histories.Where(h => h.Name != "e31"), h => Assert.True(
            FixedSeedRuns.Expected[h.Name].Facts.Length > 0 || FixedSeedRuns.Expected[h.Name].Counters.Length > 0, $"{h.Name} asserts no fact of its situation"));
    }

    /// <summary>Deliverable 5: every counter is at or above its floor over the fixed seeds, counting only steps at which product and model were compared (R1).</summary>
    [Fact]
    public void Every_counter_reaches_its_floor_over_the_fixed_seeds()
    {
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{FixedSeedRuns.Seeds.Length} fixed seeds in {runs.Elapsed.TotalSeconds:0} s"));
        output.WriteLine(runs.Coverage.Describe(Floors.All));
        foreach (var known in KnownDisagreements.All)
        {
            var (lines, histories) = runs.Excused.GetValueOrDefault(known.Name);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"excused by {known.Name}: {lines} lines in {histories} runs"));
        }

        var below = Floors.All.Where(f => runs.Coverage[f.Key] < f.Value).Select(f => $"{f.Key}: {runs.Coverage[f.Key]} < {f.Value}").ToList();
        Assert.True(below.Count == 0, "Counters below their floors: " + string.Join("; ", below));

        // Ruling V6 of the second review: what the oracle leaves out stays at or under its ceiling.
        var above = Floors.AboveCeilings(runs.Coverage);
        Assert.True(above.Count == 0, "Exclusions above their ceilings: " + string.Join("; ", above));
    }

    /// <summary>The two proofs that a clean run searched something: the floors above, and the seeded faults (tools/fuzz).</summary>
    [Fact]
    public void The_fixed_seeds_compared_product_and_model_and_reached_every_family()
    {
        var text = new StringBuilder();
        foreach (var family in Enum.GetValues<Family>())
        {
            text.Append(family).Append(' ');
        }

        Assert.All(runs.Reports.Values, r => Assert.True(r.StepsPerformed > 10, $"seed {r.History.Seed} performed only {r.StepsPerformed} steps"));
        Assert.All(runs.Reports.Values, r => Assert.True(r.CrossStopped is null, $"seed {r.History.Seed} compared product and model only until {r.CrossStopped}"));
        foreach (var step in new[]
        {
            "CreatePage", "AddRevision", "Expunge", "PublishGeneration", "PublishEmbeddings", "AddMessage", "TakeBackup", "RestoreBackup",
            "CompleteRestore", "EnableReplication", "ExportSeed", "SeedSite", "Pull", "Settle", "Race", "SetBuild", "Forge", "Converge",
        })
        {
            Assert.True(runs.Coverage["Step " + step] > 0, $"No fixed seed performed {step}. {text}");
        }

        // Every mode of restore, with and without replacing the instance (round six).
        foreach (var rejoin in new[] { "rejoining", "isolated" })
        {
            foreach (var stop in new[] { "through", "stopped before the replay" })
            {
                foreach (var where in new[] { "replacing", "beside" })
                {
                    var key = $"Restore mode {rejoin}, {stop}, {where}";
                    Assert.True(runs.Coverage[key] > 0, $"No fixed seed made a restore: {key}.");
                }
            }
        }
    }
}

/// <summary>
/// P1A-0, part D: the steps that put an instance back and register a peer again are drawn only from
/// <see cref="Generator.FirstSeedThatGoesBack"/> up, so that no seed known before draws anything other than it did.
/// </summary>
public sealed class GeneratorBoundaryTests
{
    [Fact]
    public void A_seed_below_the_boundary_draws_what_it_drew_before_the_steps_of_P1A_0()
    {
        var seeds = FixedSeedRuns.Seeds.Concat(FixedSeedRuns.ExtendedSeeds).Where(s => s < Generator.FirstSeedThatGoesBack)
            .Concat(Enumerable.Range(1, 400).Select(i => (ulong)i)).Append(Generator.FirstSeedThatGoesBack - 1);
        foreach (var weights in new[] { FixedSeedRuns.Weights, new Weights() })
        {
            foreach (var seed in seeds)
            {
                Assert.Equal(Generator.Draw(seed, weights with { GoneBack = 0 }).ToJson(), Generator.Draw(seed, weights with { GoneBack = 50 }).ToJson());
            }
        }
    }

    [Fact]
    public void Seeds_from_the_boundary_up_put_instances_back_and_register_peers_again()
    {
        var drawn = Enumerable.Range(0, 20).Select(i => Generator.Draw(Generator.FirstSeedThatGoesBack + (ulong)i, new Weights())).ToList();
        Assert.Contains(drawn, h => h.Steps.OfType<PutBackStep>().Any());
        Assert.Contains(drawn, h => h.Steps.OfType<RegisterPeerStep>().Any(r => r.Acknowledge != "None"));
    }

    /// <summary>
    /// What a seed below <see cref="Generator.FirstSeedThatNamesFields"/> draws is what it drew when it was judged: the fixed and
    /// extended seeds, 104,362 and 105,001 to 105,600 (105,131 and 105,422 among them), by the hash of their histories, taken before
    /// the generator gave the fields of P1A-1; and 106,001 to 106,600, as the hosted survey judged them. A change of the generator that fails this has changed what those seeds mean: draw
    /// the new thing from a new boundary up, or judge the seeds again and say so in docs/implementation/fuzzer.md.
    /// </summary>
    [Fact]
    public void The_seeds_judged_so_far_draw_the_histories_they_were_judged_by()
    {
        Assert.Equal("3f6130b36e7208890bb6458edd8bcedd3b5ec8fa16b533d220c2a3f5c5ca4cd1", Drawn(FixedSeedRuns.Seeds.Concat(FixedSeedRuns.ExtendedSeeds), FixedSeedRuns.Weights));
        Assert.Equal("a11b811d1189cc9bed836df931c815d79188ffae3dc8c2739b5c30761c6d24da", Drawn(Enumerable.Range(105_001, 600).Select(i => (ulong)i).Prepend(104_362UL), new Weights()));
    }

    [Fact]
    public void The_first_seeds_that_name_fields_draw_the_histories_they_were_judged_by() =>
        Assert.Equal("a7d1f6198113eefc557a56c66cd6349d5fe1a92375db8bb90ba14f913e3ace44", Drawn(Enumerable.Range(106_001, 600).Select(i => (ulong)i), new Weights()));

    /// <summary>107,801 to 108,400, as the hosted survey judged them before the generator drew the shape of decision 122's part A.</summary>
    [Fact]
    public void The_seeds_before_the_pruned_peers_draw_the_histories_they_were_judged_by() =>
        Assert.Equal("4cf29742ddd36f7f6c72f4554052ac6df6426de7f960701fe172f7fb3ce3f14f", Drawn(Enumerable.Range(107_801, 600).Select(i => (ulong)i), new Weights()));

    [Fact]
    public void Seeds_from_the_boundary_of_the_pruned_peers_up_register_a_peer_past_what_was_pruned_and_the_boundary_is_theirs_alone()
    {
        var last = Generator.FirstSeedThatPrunesAndRegisters - 1;
        Assert.Equal(Generator.Draw(last, new Weights { PrunedPeers = 0 }).ToJson(), Generator.Draw(last, new Weights { PrunedPeers = 50 }).ToJson());

        var drawn = Enumerable.Range(0, 40).Select(i => Generator.Draw(Generator.FirstSeedThatPrunesAndRegisters + (ulong)i, new Weights())).ToList();
        var off = drawn.SelectMany(h => h.Steps.OfType<RegisterPeerStep>()).Select(s => s.PrunedOff).ToHashSet();
        Assert.Superset(new HashSet<long?> { null, -1, 1, 7 }, off);
        Assert.DoesNotContain(Generator.Draw(Generator.FirstSeedThatPrunesAndRegisters, new Weights { PrunedPeers = 0 }).Steps, s => s is RegisterPeerStep { PrunedOff: not null });
    }

    private static string Drawn(IEnumerable<ulong> seeds, Weights weights) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join('\n', seeds.Select(s => Generator.Draw(s, weights).ToJson().ReplaceLineEndings("\n"))))));

    [Fact]
    public void Seeds_from_the_boundary_of_the_fields_up_name_each_of_them_and_the_boundary_is_theirs_alone()
    {
        var last = Generator.FirstSeedThatNamesFields - 1;
        Assert.Equal(Generator.Draw(last, new Weights { SliceFields = 0 }).ToJson(), Generator.Draw(last, new Weights { SliceFields = 50 }).ToJson());

        var steps = Enumerable.Range(0, 40).SelectMany(i => Generator.Draw(Generator.FirstSeedThatNamesFields + (ulong)i, new Weights()).Steps).ToList();
        var names = steps.OfType<SetCredentialStep>().Select(s => s.SignInName).ToList();
        Assert.Contains(null, names);
        Assert.Contains(string.Empty, names);
        Assert.Contains("pat", names);
        Assert.Contains("PAT", names);
        foreach (var lines in new[]
        {
            steps.OfType<CreateDocumentStep>().Select(s => s.Line).ToList(),
            steps.OfType<AddRevisionStep>().Where(s => s.Target.StartsWith('d')).Select(s => s.Line).ToList(),
            steps.OfType<AddRevisionStep>().Where(s => s.Target.StartsWith('g')).Select(s => s.Line).ToList(),
        })
        {
            Assert.Contains(null, lines);
            Assert.Contains(lines, l => l is not null && string.IsNullOrWhiteSpace(l));
            Assert.Contains(lines, l => !string.IsNullOrWhiteSpace(l));
        }

        foreach (var files in new[]
        {
            steps.OfType<CreateDocumentStep>().Select(s => (s.Content, s.MediaType)).ToList(),
            steps.OfType<AddRevisionStep>().Where(s => s.Target.StartsWith('d')).Select(s => (s.Content, s.MediaType)).ToList(),
            steps.OfType<AddAttachmentStep>().Select(s => (s.Content, s.MediaType)).ToList(),
        })
        {
            Assert.Contains(files, f => f.MediaType is null);
            Assert.Contains(files, f => f.MediaType is not null);
            Assert.Contains(files, f => f.Content.Length == 0);
            Assert.Contains(files, f => f.Content.Length > 3000);
        }

        Assert.Contains(steps.OfType<PublishGenerationStep>().SelectMany(s => s.Chunks), c => c.Length != Encoding.UTF8.GetByteCount(c));

        // Drawn with no weight, the steps of the other families name none of it.
        Assert.DoesNotContain(Generator.Draw(Generator.FirstSeedThatNamesFields, new Weights { SliceFields = 0 }).Steps, s => s is AddRevisionStep { Line: not null });
    }
}
