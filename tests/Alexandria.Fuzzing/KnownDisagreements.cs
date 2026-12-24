using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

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

    /// <summary>The differing lines left once every excuse has done what it covers, and how many each excused.</summary>
    public static (List<string> Product, List<string> Model, Dictionary<string, int> Excused) Apply(
        IReadOnlyList<KnownDisagreement> excuses, IReadOnlyList<string> product, IReadOnlyList<string> model)
    {
        var excused = new Dictionary<string, int>(StringComparer.Ordinal);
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

    // ---- Phase 1A, package P1A-1 (the schema): the model shows it, the product does not until its engineer has built it. ----
    // Each comes out when P1A-1's product lands. Where the product has no value and the model has one, the product line must show
    // none of the fields the excuse names, so a product that fills one of them, rightly or wrongly, is compared in full again.

    /// <summary>
    /// P1A-1 (P-10, decision 108): the sign-in name's register, which the product does not have. Covers a credential the product
    /// shows with no such register and the model with one that holds no name.
    /// </summary>
    public static KnownDisagreement SignInNameRegister { get; } = new(
        "P1A1-no-sign-in-name-register",
        line => InState(line, "Credentials") ? ReplaceOne(NoSignInName(), line, "SignInName=*") : null,
        line => InState(line, "Credentials") ? ReplaceOne(EmptySignInName(), line, "SignInName=*") : null);

    /// <summary>
    /// P1A-1 (decision 115): the hash, size and media type of a document version's file, which the product does not have. Covers a
    /// version that is not a stub, all three missing in the product and all three held by the model, the media type the one a write
    /// that gives none gets.
    /// </summary>
    public static KnownDisagreement FileOfAVersion { get; } = new(
        "P1A1-no-file-fields-of-a-version",
        line => IsWholeVersion(line) ? FileFields(line, NoFileFields()) : null,
        line => IsWholeVersion(line) ? FileFields(line, HeldFileFields()) : null);

    /// <summary>P1A-1 (decision 115): the same three fields of an attachment.</summary>
    public static KnownDisagreement FileOfAnAttachment { get; } = new(
        "P1A1-no-file-fields-of-an-attachment",
        line => InState(line, "Attachments") ? FileFields(line, NoFileFields()) : null,
        line => InState(line, "Attachments") ? FileFields(line, HeldFileFields()) : null);

    /// <summary>
    /// P1A-1 (G-3, decisions 109 and 120): the bytes of the output hash, which now cover headings and locations; the product hashes
    /// those of phase 0. Covers an output hash only where the product's is the phase 0 hash, and the model's the new one, of one and
    /// the same list of chunks that a history published (<see cref="NoteOutput"/>): any other hash on either side is a finding. Both
    /// are computed here, by neither the product's function nor the model's, so a product that changes its function to a wrong one
    /// is found.
    /// </summary>
    public static KnownDisagreement OutputHashOfPhase0 { get; } = new(
        "P1A1-output-hash-of-phase-0",
        WithTheNewOutputHash,
        _ => null);

    /// <summary>The first twelve digits (as <see cref="Canon"/> prints a hash) of the phase 0 hash of every list of chunks published, with those of its hash by decision 109.</summary>
    private static readonly ConcurrentDictionary<string, string> s_outputs = new(StringComparer.Ordinal);

    /// <summary>Notes a list of chunks a history publishes, for <see cref="OutputHashOfPhase0"/>. An empty list hashes alike before and after.</summary>
    internal static void NoteOutput(IReadOnlyList<string> chunks)
    {
        if (chunks.Count > 0)
        {
            var hashes = OutputHashesOf(chunks);
            s_outputs[Canon.Render(hashes[0], Names.Identity)] = Canon.Render(hashes[1], Names.Identity);
        }
    }

    /// <summary>The output hash of a list of chunks by phase 0, which the product gives until P1A-1 lands, and by decision 109, which the model gives.</summary>
    internal static ContentHash[] OutputHashesOf(IReadOnlyList<string> chunks)
    {
        var (before, now) = (new List<byte>(), new List<byte>());
        for (var ordinal = 0; ordinal < chunks.Count; ordinal++)
        {
            Number(before, ordinal);
            Text(before, chunks[ordinal]);

            // data-model.md at DerivationGeneration, and decision 120 for a chunk given as a text alone: ordinal, text, no heading,
            // location scheme 0; the start with no page, no block, offset 0; the end with no page, no block, the text's length.
            Number(now, ordinal);
            Text(now, chunks[ordinal]);
            Number(now, 0);
            Number(now, 0);
            Number(now, 0);
            Text(now, string.Empty);
            Number(now, 0);
            Number(now, 0);
            Text(now, string.Empty);
            Number(now, chunks[ordinal].Length);
        }

        return [ContentHash.FromBytes(SHA256.HashData([.. before])), ContentHash.FromBytes(SHA256.HashData([.. now]))];

        static void Number(List<byte> bytes, int number)
        {
            Span<byte> four = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(four, number);
            bytes.AddRange(four);
        }

        static void Text(List<byte> bytes, string text)
        {
            var encoded = Encoding.UTF8.GetBytes(text);
            Number(bytes, encoded.Length);
            bytes.AddRange(encoded);
        }
    }

    /// <summary>
    /// The excuses that stand: those of phase 1A's package P1A-1. Findings 104 (a publication of embeddings that writes no vector) and
    /// 105 (an instance with no incarnation taking part in an exchange) change what the worlds hold afterwards,
    /// so they are left out of histories by name instead (WorldRun.Skip), and counted.
    /// </summary>
    public static IReadOnlyList<KnownDisagreement> All { get; } =
        [SignInNameRegister, FileOfAVersion, FileOfAnAttachment, OutputHashOfPhase0];

    /// <summary>The known disagreements of these names (a reduced test names the excuses its reduction ran with, R8).</summary>
    public static IReadOnlyList<KnownDisagreement> Named(params string[] names)
    {
        var known = typeof(KnownDisagreements).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(p => p.PropertyType == typeof(KnownDisagreement)).Select(p => (KnownDisagreement)p.GetValue(null)!).ToDictionary(k => k.Name, StringComparer.Ordinal);
        return [.. names.Select(n => known.TryGetValue(n, out var k) ? k : throw new ArgumentException($"No known disagreement is named {n}.", nameof(names)))];
    }

    private static string? WithTheNewOutputHash(string line)
    {
        var mapped = OutputHashes().Replace(line, m => s_outputs.TryGetValue(m.Groups["hash"].Value, out var now) ? m.Groups["name"].Value + now : m.Value);
        return mapped == line ? null : mapped;
    }

    private static bool InState(string line, string map) => line.StartsWith("State.Registers." + map + "[", StringComparison.Ordinal);

    private static bool IsWholeVersion(string line) =>
        WholeVersion().IsMatch(line) && line.Contains(", IsStub=false, ", StringComparison.Ordinal) && line.Contains(", Revision=DocumentVersion:", StringComparison.Ordinal);

    /// <summary>The line with the one match of the shape replaced; null where there is none, or more than one.</summary>
    private static string? ReplaceOne(Regex shape, string line, string by) => shape.Count(line) == 1 ? shape.Replace(line, by) : null;

    /// <summary>The line with the three fields of a file replaced where all three have the shape, each once; null otherwise.</summary>
    private static string? FileFields(string line, Regex shape)
    {
        var fields = shape.Matches(line).Select(m => m.Value.Split('=')[0]).ToList();
        return fields.Count == 3 && fields.Distinct(StringComparer.Ordinal).Count() == 3 ? shape.Replace(line, m => m.Value.Split('=')[0] + "=*") : null;
    }

    [GeneratedRegex(@"(?<=[{ ])SignInName=null(?=[,}])")]
    private static partial Regex NoSignInName();

    [GeneratedRegex(@"(?<=[{ ])SignInName=null@[^,}]+(?=[,}])")]
    private static partial Regex EmptySignInName();

    [GeneratedRegex(@"^State\.(Registers|Projections)\.\w+\[[^\]]*\] = RevisionView\{")]
    private static partial Regex WholeVersion();

    [GeneratedRegex(@"(?<=[{ ])(BlobHash|MediaType|SizeBytes)=null(?=[,}])")]
    private static partial Regex NoFileFields();

    [GeneratedRegex(@"(?<=[{ ])(BlobHash=h:[0-9a-f]{12}|MediaType=""application/octet-stream""|SizeBytes=[0-9]+)(?=[,}])")]
    private static partial Regex HeldFileFields();

    [GeneratedRegex(@"(?<name>(?<=[{ .])(OutputHash|ChunksHash)( = |=))(?<hash>h:[0-9a-f]{12})")]
    private static partial Regex OutputHashes();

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
