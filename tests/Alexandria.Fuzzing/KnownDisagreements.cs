using System.Globalization;
using System.Text.RegularExpressions;
using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>A step of a history and the instance it is looked at, for what is excused there and nowhere else.</summary>
public readonly record struct Place(int Step, SiteRef? Site);

/// <summary>
/// One known disagreement between the product and the reference model, excused by name so that the
/// search can go on past it while the lead rules and the owner of the wrong side fixes it. Each is in
/// docs/implementation/fuzzer.md with its reduced history, the rule sentence and the side thought
/// wrong; each comes out when its fix lands. It excuses differing lines only of the exact shape it
/// was reduced to: it maps a product line and a model line of that shape to one text (the excuses
/// compose, so a line showing two known disagreements is mapped by both), and a line on one side
/// alone is dropped only where the excuse says that side may stand alone. Every other line of a
/// finding is still reported.
/// </summary>
public sealed record KnownDisagreement(string Name, Func<string, string?> Product, Func<string, string?> Model)
{
    /// <summary>A product line that may stand without a model line, once every excuse has mapped it.</summary>
    public Func<string, bool>? ProductAlone { get; init; }

    /// <summary>A model line that may stand without a product line, once every excuse has mapped it.</summary>
    public Func<string, bool>? ModelAlone { get; init; }

    /// <summary>A product line and a model line that are excused together, each as it stands: for a difference that one line alone does not show.</summary>
    public Func<string, string, bool>? Pair { get; init; }

    /// <summary>
    /// It excuses only at an instance that runs another rule version than the one it ran when it last completed a pull, as the harness follows it (<c>Oracle</c>, "the pulls of another rule version").
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public bool OnlySinceAnotherRuleVersion { get; init; }

    /// <summary>
    /// The one step and the one instance at which it excuses; null for one that excuses wherever its shape is met. One that is given to a history by its name stands at no place until the history
    /// binds it (<see cref="At"/>), and excuses nothing before. Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public Place? Only { get; init; }

    /// <summary>The same, at this step and this instance alone.</summary>
    public KnownDisagreement At(int step, string site, int instance) => this with { Only = new Place(step, new SiteRef(site, instance)) };

    /// <summary>The same, in what this step itself answers and nowhere else.</summary>
    public KnownDisagreement AtTheOutcomeOf(int step) => this with { Only = new Place(step, null) };

    /// <summary>The differing lines left once every excuse has done what it covers, and how many each excused.</summary>
    public static (List<string> Product, List<string> Model, Dictionary<string, int> Excused) Apply(
        IReadOnlyList<KnownDisagreement> excuses, IReadOnlyList<string> product, IReadOnlyList<string> model)
    {
        var excused = new Dictionary<string, int>(StringComparer.Ordinal);
        var (leftProduct, leftModel) = (product.ToList(), model.ToList());
        foreach (var excuse in excuses.Where(e => e.Pair is not null))
        {
            foreach (var line in product)
            {
                if (leftModel.FirstOrDefault(m => excuse.Pair!(line, m)) is { } other && leftProduct.Remove(line))
                {
                    leftModel.Remove(other);
                    excused[excuse.Name] = excused.GetValueOrDefault(excuse.Name) + 1;
                }
            }
        }

        (product, model) = (leftProduct, leftModel);
        (string Original, string Mapped, List<string> By) Map(string line, bool isProduct)
        {
            var by = new List<string>();
            var current = line;
            foreach (var excuse in excuses)
            {
                if ((isProduct ? excuse.Product(current) : excuse.Model(current)) is { } mapped)
                {
                    current = mapped;
                    by.Add(excuse.Name);
                }
            }

            return (line, current, by);
        }

        var pending = new Dictionary<string, Queue<(string Original, string Mapped, List<string> By)>>(StringComparer.Ordinal);
        foreach (var (original, mapped, by) in model.Select(l => Map(l, false)))
        {
            if (!pending.TryGetValue(mapped, out var queue))
            {
                pending[mapped] = queue = new Queue<(string, string, List<string>)>();
            }

            queue.Enqueue((original, mapped, by));
        }

        void Count(IEnumerable<string> names)
        {
            foreach (var name in names.Distinct())
            {
                excused[name] = excused.GetValueOrDefault(name) + 1;
            }
        }

        var leftP = new List<string>();
        foreach (var (original, mapped, by) in product.Select(l => Map(l, true)))
        {
            if (by.Count > 0 && pending.TryGetValue(mapped, out var queue) && queue.Count > 0)
            {
                Count(by.Concat(queue.Dequeue().By));
            }
            else if (excuses.FirstOrDefault(e => e.ProductAlone?.Invoke(mapped) == true) is { } alone)
            {
                Count([alone.Name]);
            }
            else
            {
                leftP.Add(original);
            }
        }

        var leftM = new List<string>();
        foreach (var (original, mapped, _) in pending.Values.SelectMany(q => q))
        {
            if (excuses.FirstOrDefault(e => e.ModelAlone?.Invoke(mapped) == true) is { } alone)
            {
                Count([alone.Name]);
            }
            else
            {
                leftM.Add(original);
            }
        }

        return (leftP, leftM, excused);
    }
}

/// <summary>
/// The list of known disagreements. Empty means every finding fails the fixed seeds. The first round's
/// excuses (D3 to D32 of docs/implementation/fuzzer.md) were all lifted in the second round, once the
/// lead had ruled and both sides had changed; what each showed then is in the description. What is
/// here was found in the second round.
/// </summary>
public static partial class KnownDisagreements
{
    private static readonly string BuildMillisecond =
        " " + new WorldSpec(ValueList<SiteSpec>.Empty).Start.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + ".";

    /// <summary>
    /// Finding 33: the actor of the changes the world's build logs (the first site's initialisation,
    /// the second's adoption). The product records none; the model records the administrator, and an
    /// actor of its own for the adoption's audit event. Covers a change row stamped in the build's
    /// millisecond that differs only by its actor.
    /// </summary>
    public static KnownDisagreement BuildActor { get; } = new(
        "F33-actor-of-the-build-changes",
        BuildRowWithoutActor,
        BuildRowWithoutActor);

    /// <summary>
    /// Finding 34 (12 again): the subjects of the SkewAccepted alert. Both name the origin now (decision
    /// 47); the product also names the origin's site among the subjects, the model names none. Covers
    /// that alert differing only by its subjects.
    /// </summary>
    public static KnownDisagreement SkewAcceptedSubjects { get; } = new(
        "F34-skew-accepted-subjects",
        line => AlertSubjects(line, "SkewAccepted"),
        line => AlertSubjects(line, "SkewAccepted"));

    /// <summary>
    /// Finding 37 (10 again): the target of the audit event of an expunge of a single revision. The model
    /// names the revision; the product names none. Covers an expunge's audit event whose target is null
    /// in the product and differs only so.
    /// </summary>
    public static KnownDisagreement ExpungeOfARevisionTarget { get; } = new(
        "F37-expunge-of-a-revision-audit-target",
        line => line.Contains("Action=\"Expunge\"", StringComparison.Ordinal) && line.Contains("Target=null}", StringComparison.Ordinal)
            ? line.Replace("Target=null}", "Target=*}", StringComparison.Ordinal) : null,
        line => line.Contains("Action=\"Expunge\"", StringComparison.Ordinal) && RevisionTarget().IsMatch(line)
            ? RevisionTarget().Replace(line, "Target=*}") : null);

    /// <summary>
    /// Finding 38 (32 again): the figure OldestHeldBackByPeer. Both changed to decision 47's sentence and
    /// still differ (the product gives zero where the model gives the age since the minimum age began, or
    /// one side gives no entry). Covers the figure as one shape until the lead rules again.
    /// </summary>
    public static KnownDisagreement OldestHeldBack { get; } = new(
        "F38-oldest-held-back-by-peer",
        line => line.StartsWith("Report.OldestHeldBackByPeer", StringComparison.Ordinal) ? "Report.OldestHeldBackByPeer" : null,
        line => line.StartsWith("Report.OldestHeldBackByPeer", StringComparison.Ordinal) ? "Report.OldestHeldBackByPeer" : null);

    /// <summary>Round three lifted F33, F34, F37 and F38; the definitions stay for the record until the fixes are confirmed.</summary>
    /// <summary>
    /// Finding 47 (round three): the actor of the audit events an adoption writes (IncarnationAdopted, and
    /// at a seed the exporter's registration), the second and third changes of a new incarnation. The
    /// product records none; the model records a principal. Decision 48 ruled only the initialisation's
    /// changes (finding 33). Covers those two rows differing only by their actor.
    /// </summary>
    public static KnownDisagreement AdoptionActor { get; } = new(
        "F47-actor-of-the-adoption-audit-events",
        AdoptionRowWithoutActor,
        AdoptionRowWithoutActor);

    // ---- Round six (decision 52): the lead's worklist; each comes out when its fix lands. ----

    /// <summary>
    /// Finding 101 (model): an applied publication stores its chunks whatever the generation's rank and
    /// whatever the state of its source; the model stores them only for a current and live source. Covers
    /// a held generation differing only in whether its chunks are held, and the removals of embedding rows
    /// under a page's purge that follow from it (seed 12).
    /// </summary>
    public static KnownDisagreement ChunksOfAnAppliedPublication { get; } = new(
        "F101-chunks-of-an-applied-publication",
        HeldChunks,
        HeldChunks);

    /// <summary>
    /// Finding 102 (model): an instance that has adopted no incarnation refuses every write as not
    /// adopted, before any other refusal; the model refuses as read-only in maintenance.
    /// </summary>
    public static KnownDisagreement NotAdoptedRefusal { get; } = new(
        "F102-refused-as-not-adopted",
        line => line is "outcome.Refusal.Kind = NotAdopted" or "outcome.Refusal.ReadOnlyReason = null" ? line.Split(" = ")[0] + " = not adopted" : null,
        line => line is "outcome.Refusal.Kind = ReadOnly" or "outcome.Refusal.ReadOnlyReason = Maintenance" ? line.Split(" = ")[0] + " = not adopted" : null);

    /// <summary>
    /// Finding 103 (model): one alert of pruned history for a peer, naming it; the model raises a second
    /// with no origin at a refused seed load. Covers that second alert beside one that names the peer.
    /// </summary>
    public static KnownDisagreement SecondPrunedHistoryAlert { get; } = new(
        "F103-second-pruned-history-alert",
        line => line.StartsWith("Report = [", StringComparison.Ordinal) && line.Contains("Kind=PrunedHistory, Origin=site", StringComparison.Ordinal) ? line : null,
        line => line.StartsWith("Report = [", StringComparison.Ordinal) && line.Contains("Kind=PrunedHistory, Origin=site", StringComparison.Ordinal)
            ? line.Replace(UnnamedPrunedHistory + ", ", string.Empty, StringComparison.Ordinal) : null);

    /// <summary>
    /// Finding 106 (model): the running-time counter is stored with every transaction a site commits,
    /// the site-local ones included, so serving a pull before a backup counts; the model's backup does
    /// not hold it. Covers the running time an instance shows and the running-time readings of its log
    /// rows. It is the widest excuse here: it leaves running time uncompared until the fix lands.
    /// </summary>
    public static KnownDisagreement RunningTimeOfServing { get; } = new(
        "F106-running-time-stored-with-site-local-commits",
        RunningTime,
        RunningTime);

    /// <summary>
    /// Finding 107 (model): a seeded site reports a lag for each stream its seed's cursors cover; the
    /// model reports none for a seeded site that never reached its peer. Covers a lag entry the product
    /// alone reports.
    /// </summary>
    public static KnownDisagreement LagOfASeededSite { get; } = new("F107-lag-of-a-seeded-site", _ => null, _ => null)
    {
        ProductAlone = line => line.StartsWith("Report.Lag[", StringComparison.Ordinal),
    };

    /// <summary>
    /// Finding 108 (product): after a load the HLC-ahead alert names the origin of the highest HLC the
    /// loaded rows hold (a seeded site, its exporter) until an event gives the site's HLC a later physical
    /// time; the product names the site. Covers that alert differing only by its origin.
    /// </summary>
    public static KnownDisagreement HlcAheadOrigin { get; } = new(
        "F108-hlc-ahead-origin-after-a-load",
        line => AlertOrigin(line, "HlcAheadOfWallClock"),
        line => AlertOrigin(line, "HlcAheadOfWallClock"));

    /// <summary>
    /// Finding 109 (model): the alert that a peer is below the minimum stands from the peer's last report;
    /// with none held there is none. The model raises it at a seeded instance that holds no report.
    /// </summary>
    public static KnownDisagreement BelowMinimumWithoutReport { get; } = new("F109-below-minimum-without-a-report", _ => null, _ => null)
    {
        ModelAlone = line => line.StartsWith("Report.Alerts[] = ", StringComparison.Ordinal) && line.Contains("Kind=PeerBelowMinimumRuleVersion,", StringComparison.Ordinal),
        ProductAlone = line => line == "Report.Alerts = []",
    };

    /// <summary>
    /// Finding 110 (to trace before a ruling): the embedding reconciler at A queues, in the product only,
    /// a revision whose generation B published under a higher extractor version. Covers a queued source the
    /// product alone reports, in the job's outcome and in what is due for local embedding.
    /// </summary>
    public static KnownDisagreement ReconcilerQueue { get; } = new("F110-reconciler-queues-for-local-embedding", _ => null, _ => null)
    {
        ProductAlone = line => line.StartsWith("outcome.QueuedForLocalEmbedding[] = ", StringComparison.Ordinal)
            || line.StartsWith("Derived.DueForLocalEmbedding[] = ", StringComparison.Ordinal),
        ModelAlone = line => line is "outcome.QueuedForLocalEmbedding = []" or "Derived.DueForLocalEmbedding = []",
    };

    /// <summary>
    /// Finding 111 (model): the skew alert names only the changes that are deferred; the model names one
    /// more. Covers that alert differing only by its changes.
    /// </summary>
    public static KnownDisagreement SkewAlertChanges { get; } = new(
        "F111-skew-alert-changes",
        line => AlertChanges(line, "ClockSkewDeferred"),
        line => AlertChanges(line, "ClockSkewDeferred"));

    /// <summary>
    /// Finding 113 (round six's excused survey, not yet ruled): at a seeded instance stopped before its
    /// replay, which has completed no exchange as itself, the product's view of its peer shows the
    /// acknowledgements its loaded rows record, the model's none (K-1: a restored site counts no
    /// acknowledgement its loaded rows record). Covers a peer view with no success yet that differs only
    /// in its acknowledged watermarks.
    /// </summary>
    public static KnownDisagreement LoadedAcknowledgements { get; } = new(
        "F113-acknowledgements-shown-from-loaded-rows",
        LoadedPeerView,
        LoadedPeerView);

    /// <summary>
    /// The excuses that stand for every run: the one of decision 163, until the product follows (decision 122, part B, step 2b). The two of part A came out with its step 2. Findings 104 (a publication of embeddings
    /// that writes no vector) and 105 (an instance with no incarnation taking part in an exchange) change what the worlds hold
    /// afterwards, so they are left out of histories by name instead (WorldRun.Skip), and counted.
    /// </summary>
    public static IReadOnlyList<KnownDisagreement> All => [PullUnderAnotherRuleVersionCounted];

    /// <summary>The known disagreements of these names (a reduced test names the excuses its reduction ran with, R8).</summary>
    public static IReadOnlyList<KnownDisagreement> Named(params string[] names)
    {
        var known = typeof(KnownDisagreements).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(p => p.PropertyType == typeof(KnownDisagreement)).Select(p => (KnownDisagreement)p.GetValue(null)!).ToDictionary(k => k.Name, StringComparer.Ordinal);
        return [.. names.Select(n => known.TryGetValue(n, out var k) ? k : throw new ArgumentException($"No known disagreement is named {n}.", nameof(names)))];
    }

    /// <summary>
    /// Decision 122, part B (K-1, decision 162 (5)): "A report kept from an instance that the row shows to be an older one is dropped". The product keeps it until the row's transaction drops it there
    /// too. Covers one view of a peer, current on neither side, that differs only in the last success with its heads, which the product shows and the model shows as never given. The acknowledgement
    /// and the rule versions are the same on both sides. Given to a history by its name, at a step and an instance.
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public static KnownDisagreement ReportOfAnOlderInstanceKept { get; } = new("D122B-report-of-an-older-instance-kept", _ => null, _ => null)
    {
        Only = default(Place),
        Pair = OnlyASuccessDropped,
    };

    /// <summary>
    /// The same sentence for the acknowledgement: "the last pull counts no more for X-3, whoever answered it". Covers one view of a peer whose acknowledgement the product shows and the model shows as
    /// never given, and which is current in the product alone or on neither side; every other member is the same. Given to a history by its name, at a step and an instance.
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public static KnownDisagreement AcknowledgementOfAnOlderInstanceKept { get; } = new("D122B-acknowledgement-of-an-older-instance-kept", _ => null, _ => null)
    {
        Only = default(Place),
        Pair = OnlyAnAcknowledgementDropped,
    };

    /// <summary>
    /// Decision 122, part B (C-161, I-7, K-1): a site without its peer's <c>Site</c> row lowers no mark, whichever instance answers. The product lowers it on an older instance's answer. Covers a
    /// mark that both sides show of one stream, lower in the product. Given to a history by its name, at a step and an instance.
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public static KnownDisagreement MarkLoweredWithoutTheRow { get; } = new("D122B-mark-lowered-without-the-row", _ => null, _ => null)
    {
        Only = default(Place),
        Pair = (product, model) => Mark().Match(product) is { Success: true } p && Mark().Match(model) is { Success: true } m
            && p.Groups["stream"].Value == m.Groups["stream"].Value
            && long.Parse(p.Groups["mark"].Value, CultureInfo.InvariantCulture) < long.Parse(m.Groups["mark"].Value, CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// C-162 (K-1, K-4, I-7): the alert of pruned history is raised "also where it has not registered the other". The product raises none at a site that has not registered the peer that answered.
    /// Decision 167 has it so "at any site", also one that holds the <c>Site</c> row of the peer it never registered. Covers a site whose report holds no alert at all in the product and that one alone
    /// in the model. Given to a history by its name, at a step and an instance.
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public static KnownDisagreement PrunedHistoryWithoutThePeer { get; } = new("D122B-pruned-history-without-the-peer", _ => null, _ => null)
    {
        Only = default(Place),
        Pair = OnlyTheModelSaysPruned,
    };

    /// <summary>
    /// Decision 122, part B (K-4, K-1, decision 165 (2), C-163): at a site without its peer's <c>Site</c> row, a registration again keeps from where the instance that reported last serves the stream it
    /// writes under, and the alert of pruned history "stands again from the registration on, until another report replaces that one". The product clears the whole report and raises it at the next
    /// exchange. Covers a site whose report holds no alert at all in the product and that one alone in the model. Given to a history by its name, at a step and an instance.
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public static KnownDisagreement PrunedHistoryOnceRegisteredAgain { get; } = new("D122B-pruned-history-once-registered-again", _ => null, _ => null)
    {
        Only = default(Place),
        Pair = OnlyTheModelSaysPruned,
    };

    /// <summary>
    /// Decision 122, part B (K-1, K-4, decision 168 (2), C-163): what an instance, learned since to be an older one of the peer, has pruned of the stream it writes under raises the alert after the report
    /// of the peer's current incarnation too, and from a registration again on. The product drops that word with the rest of the report. Covers the same two lines. Given to a history by its name, at a
    /// step and an instance.
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public static KnownDisagreement WordOfAnInstanceLearnedToBeOlder { get; } = new("D122B-word-of-an-instance-learned-to-be-older", _ => null, _ => null)
    {
        Only = default(Place),
        Pair = OnlyTheModelSaysPruned,
    };

    /// <summary>
    /// The other way round (K-1, decision 168 (2), C-163): "What the instance says later of that stream, on either side of an exchange, takes the place of what it said before", also "in the last report or
    /// answer that the site still keeps of it from when it was the peer's current one". The product keeps the first word until the peer's current incarnation reports. Covers a site whose report holds
    /// that alert alone in the product and none at all in the model. Given to a history by its name, at a step and an instance.
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public static KnownDisagreement FirstWordOfAnOlderInstanceKept { get; } = new("D122B-first-word-of-an-older-instance-kept", _ => null, _ => null)
    {
        Only = default(Place),
        Pair = (product, model) => OnlyTheModelSaysPruned(model, product),
    };

    /// <summary>
    /// Decision 122, part B (K-2, decision 165 (1)): an enabling where the restore has stopped at pruned history reports that step "and no refusal, as a completion there does". The product refuses it as
    /// invalid beside the step. Covers a refusal as invalid, with nothing beside its kind, that the product gives and the model does not; the step, the incarnation and all else of the answer are
    /// compared. Given to a history by its name, in the answer of one step.
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public static KnownDisagreement EnablingRefusedWherePrunedHistoryStopped { get; } = new("D122B-enabling-refused-where-pruned-history-stopped", _ => null, _ => null)
    {
        Only = default(Place),
        ProductAlone = line => line is "outcome.Refusal.Kind = Invalid" or "outcome.Refusal.Entity = null" or "outcome.Refusal.PrunedChanges = null" or "outcome.Refusal.PurgedEntities = null"
            or "outcome.Refusal.ReadOnlyReason = null",
        ModelAlone = line => line == "outcome.Refusal = null",
    };

    /// <summary>
    /// Decision 163 (X-3, P-9): "from a start on a build of another rule version than the site's stored projections were computed under, later or earlier, the last pull from each peer counts no more".
    /// The product goes on counting it. Covers one view of a peer that the product shows as current and the model does not, every other member the same, from an instance's start on another rule version
    /// to its next completed pull from that peer, and not while the instance has gone back, is in maintenance or is open isolated, where it treats no peer as current for that reason. It stands for every run, since any history that changes a site's rule version shows it. A purge that follows from it is another difference, and is found.
    /// Taken out by: decision 122, part B, step 2b.
    /// </summary>
    public static KnownDisagreement PullUnderAnotherRuleVersionCounted { get; } = new("D122B-pull-under-another-rule-version-counted", _ => null, _ => null)
    {
        OnlySinceAnotherRuleVersion = true,
        Pair = (product, model) => PeerViewParts().Match(product) is { Success: true } p && PeerViewParts().Match(model) is { Success: true } m
            && OnlyCurrentInTheProduct(p, m)
            && Same(p, m, "acknowledged", "success", "peer", "heads", "rules", "status"),
    };

    private static bool OnlyTheModelSaysPruned(string product, string model) => product == "Report.Alerts = []" && PrunedHistoryOfAPeer().IsMatch(model);

    private static bool OnlyCurrentInTheProduct(Match product, Match model) => product.Groups["current"].Value == "true" && model.Groups["current"].Value == "false";

    private static bool Same(Match product, Match model, params string[] parts) => parts.All(part => product.Groups[part].Value == model.Groups[part].Value);

    private static bool Dropped(Match product, Match model, string part, string never) => product.Groups[part].Value != never && model.Groups[part].Value == never;

    private static bool OnlyASuccessDropped(string product, string model) =>
        PeerViewParts().Match(product) is { Success: true } p && PeerViewParts().Match(model) is { Success: true } m
            && Same(p, m, "acknowledged", "current", "peer", "rules", "status")
            && m.Groups["current"].Value == "false" && Dropped(p, m, "success", "null") && m.Groups["heads"].Value == "{}";

    private static bool OnlyAnAcknowledgementDropped(string product, string model) =>
        PeerViewParts().Match(product) is { Success: true } p && PeerViewParts().Match(model) is { Success: true } m
            && Same(p, m, "success", "peer", "heads", "rules", "status")
            && m.Groups["current"].Value == "false" && Dropped(p, m, "acknowledged", "{}");

    [GeneratedRegex(@"^Replication\.Peers\[\] = PeerView\{AcknowledgedWatermarks=(?<acknowledged>\{[^}]*\}), IsCurrent=(?<current>\w+), LastSuccessAt=(?<success>[^,]*), Peer=(?<peer>[^,]*), ReportedHeads=(?<heads>\{[^}]*\}), ReportedRules=(?<rules>null|RuleVersions\{.*\}), Status=(?<status>\w+)\}$")]
    private static partial Regex PeerViewParts();

    [GeneratedRegex(@"^Report\.Alerts\[\] = Alert\{Changes=\[\], Figure=null, IsActive=true, Kind=PrunedHistory, Origin=site[AB], Position=null, Subjects=\[\]\}$")]
    private static partial Regex PrunedHistoryOfAPeer();

    [GeneratedRegex(@"^Replication\.HighWaterMark\[(?<stream>[^\]]*)\] = (?<mark>\d+)$")]
    private static partial Regex Mark();

    private static string? LoadedPeerView(string line) =>
        line.StartsWith("Replication.Peers[] = PeerView{", StringComparison.Ordinal) && line.Contains("LastSuccessAt=null,", StringComparison.Ordinal)
            ? Acknowledged().Replace(line, "AcknowledgedWatermarks=*") : null;

    [GeneratedRegex(@"AcknowledgedWatermarks=\{[^}]*\}")]
    private static partial Regex Acknowledged();

    private const string UnnamedPrunedHistory = "Alert{Changes=[], Figure=null, IsActive=true, Kind=PrunedHistory, Origin=null, Subjects=[]}";

    private static string? HeldChunks(string line)
    {
        if (line.StartsWith("Derived.Generations[", StringComparison.Ordinal))
        {
            return HeldGenerationChunks().Replace(line, "ChunksHash=*, ChunksPresent=*, FullTextIndexed=*");
        }

        return line.StartsWith("Removals = [", StringComparison.Ordinal) && EmbeddingRemoval().IsMatch(line)
            ? EmbeddingRemoval().Replace(line, string.Empty)
            : line.StartsWith("Removals = [", StringComparison.Ordinal) ? line : null;
    }

    private static string? RunningTime(string line) =>
        line.StartsWith("Replication.Clocks.RunningTime.Elapsed = ", StringComparison.Ordinal) ? "Replication.Clocks.RunningTime.Elapsed = *"
        : line.StartsWith('#') && RunTimeReading().IsMatch(line) ? RunTimeReading().Replace(line, " rt* ")
        : null;

    private static string? AlertOrigin(string line, string kind) =>
        line.StartsWith("Report.Alerts[]", StringComparison.Ordinal) && line.Contains("Kind=" + kind + ",", StringComparison.Ordinal)
            ? Origin().Replace(line, "Origin=*") : null;

    private static string? AlertChanges(string line, string kind) =>
        line.StartsWith("Report.Alerts[]", StringComparison.Ordinal) && line.Contains("Kind=" + kind + ",", StringComparison.Ordinal)
            ? AlertChangeList().Replace(line, "Changes=*") : null;

    [GeneratedRegex(@"ChunksHash=[^,]*, ChunksPresent=\w+, FullTextIndexed=\w+")]
    private static partial Regex HeldGenerationChunks();

    [GeneratedRegex(@"RowRemoval\{Cause=Purge, PurgedEntity=Page:[^,]*, Row=Embedding:[^,]*, Table=""-""\}(, )?")]
    private static partial Regex EmbeddingRemoval();

    [GeneratedRegex(@" rt[0-9.:]+ ")]
    private static partial Regex RunTimeReading();

    [GeneratedRegex(@"Origin=[^,}]*")]
    private static partial Regex Origin();

    [GeneratedRegex(@"Changes=\[[^\]]*\]")]
    private static partial Regex AlertChangeList();

    private static string? AdoptionRowWithoutActor(string line) =>
        line.StartsWith('#') && line.Contains(" AuditEvent.Create ", StringComparison.Ordinal) && AdoptionCoordinates().IsMatch(line)
            ? Actor().Replace(line, "actor * graph") : null;

    [GeneratedRegex(@"^#\S+ \S+/\S+#[23] ")]
    private static partial Regex AdoptionCoordinates();

    private static string? BuildRowWithoutActor(string line) =>
        line.StartsWith('#') && line.Contains(BuildMillisecond, StringComparison.Ordinal) ? Actor().Replace(line, "actor * graph") : null;

    private static string? AlertSubjects(string line, string kind) =>
        line.StartsWith("Report.Alerts[]", StringComparison.Ordinal) && line.Contains("Kind=" + kind + ",", StringComparison.Ordinal)
            ? Subjects().Replace(line, "Subjects=*") : null;

    [GeneratedRegex(@"actor \S+ graph")]
    private static partial Regex Actor();

    [GeneratedRegex(@"Subjects=\[[^\]]*\]")]
    private static partial Regex Subjects();

    [GeneratedRegex(@"Target=(PageRevision|DocumentVersion):[^}]*\}")]
    private static partial Regex RevisionTarget();
}
