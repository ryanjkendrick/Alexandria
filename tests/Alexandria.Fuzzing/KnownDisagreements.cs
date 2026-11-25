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

    public static IReadOnlyList<KnownDisagreement> All { get; } = [BuildActor];

    private static string? BuildRowWithoutActor(string line) =>
        line.StartsWith('#') && line.Contains(BuildMillisecond, StringComparison.Ordinal) ? Actor().Replace(line, "actor * graph") : null;

    [GeneratedRegex(@"actor \S+ graph")]
    private static partial Regex Actor();
}
