using System.Globalization;
using System.Text.RegularExpressions;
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

        var pending = new Dictionary<string, Queue<(string Original, List<string> By)>>(StringComparer.Ordinal);
        foreach (var (original, mapped, by) in model.Select(l => Map(l, false)))
        {
            if (!pending.TryGetValue(mapped, out var queue))
            {
                pending[mapped] = queue = new Queue<(string, List<string>)>();
            }

            queue.Enqueue((original, by));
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

        var leftM = pending.Values.SelectMany(q => q).Select(e => e.Original).ToList();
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

    public static IReadOnlyList<KnownDisagreement> All { get; } = [AdoptionActor];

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
