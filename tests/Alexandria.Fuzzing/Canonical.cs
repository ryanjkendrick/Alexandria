using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// The names one world's identifiers are printed under. The product and the reference model mint
/// different identifiers for the same history (UUID v7 and incarnations from a seeded source, drawn
/// in each implementation's own order), so a comparison of the two prints every identifier through
/// a table that gives the identifiers the two worlds paired the same name. An identifier nobody
/// paired prints as "?": that loses what it is, never makes two worlds differ.
/// </summary>
public sealed class Names
{
    private readonly Dictionary<Guid, string> _names = [];

    /// <summary>A table that prints every identifier as itself, for comparisons inside one world.</summary>
    public static Names Identity { get; } = new() { IsIdentity = true };

    public bool IsIdentity { get; private init; }

    public int Count => _names.Count;

    public bool TryGet(Guid id, out string name) => _names.TryGetValue(id, out name!);

    public void Set(Guid id, string name) => _names[id] = name;

    public string Of(Guid id) => IsIdentity ? id.ToString("D") : _names.TryGetValue(id, out var name) ? name : "?";

    /// <summary>
    /// The physical time at which the world was built. An HLC stamped then is printed without its
    /// logical counter (exclusion E2 of docs/implementation/fuzzer.md): the two implementations'
    /// builds stamp different counts of changes then, and every history begins by letting time pass.
    /// </summary>
    public long? BuildMilliseconds { get; set; }

    /// <summary>
    /// Per incarnation, a shift of its sequences from a point on (exclusion E1): the model's build of
    /// site A logs one change fewer than the product's (disagreement 2), so its later sequences of that
    /// stream are printed one higher.
    /// </summary>
    public Dictionary<Guid, (long From, long Delta)> Shifts { get; } = [];

    /// <summary>
    /// Coordinates and HLCs printed as a token instead (finding 112): the purges of one expunge of
    /// several entities, which X-4 orders by identifier. Each implementation mints its own identifiers
    /// for entities a history creates, so which purge takes which coordinates differs between the
    /// worlds; the order is checked inside each world (invariant X-4) and not across them.
    /// </summary>
    public Dictionary<Coordinates, string> BlurredCoordinates { get; } = [];

    /// <inheritdoc cref="BlurredCoordinates"/>
    public Dictionary<Hlc, string> BlurredHlcs { get; } = [];

    public long Shift(Guid? incarnation, long sequence) =>
        incarnation is { } i && Shifts.TryGetValue(i, out var shift) && sequence >= shift.From ? sequence + shift.Delta : sequence;
}

/// <summary>
/// The pairing of the two worlds' identifiers: whatever sits at the same place in what both worlds
/// returned for the same step, or at the same coordinates of their change logs, is the same thing.
/// </summary>
public sealed class Pairing
{
    private int _next;

    public Names Product { get; } = new();

    public Names Model { get; } = new();

    /// <summary>Places where the two worlds' identifiers could not be paired one to one.</summary>
    public List<string> Conflicts { get; } = [];

    public void Pair(Guid product, Guid model, string? name = null)
    {
        var hasP = Product.TryGet(product, out var p);
        var hasM = Model.TryGet(model, out var m);
        if (hasP && hasM)
        {
            if (p != m && Conflicts.Count < 20)
            {
                Conflicts.Add($"{p} against {m}");
            }

            return;
        }

        if (hasP || hasM)
        {
            // One side already has a name for its identifier under another partner: keep the first pairing.
            if (Conflicts.Count < 20)
            {
                Conflicts.Add($"{(hasP ? p : "unpaired")} against {(hasM ? m : "unpaired")}");
            }

            return;
        }

        var label = name ?? "#" + (++_next).ToString(CultureInfo.InvariantCulture);
        Product.Set(product, label);
        Model.Set(model, label);
    }

    /// <summary>Pairs the identifiers found at the same places of two values of the same shape.</summary>
    public void Walk(object? product, object? model, int depth = 0)
    {
        if (product is null || model is null || depth > 12 || product.GetType() != model.GetType())
        {
            return;
        }

        if (Canon.GuidOf(product) is { } p && Canon.GuidOf(model) is { } m)
        {
            Pair(p, m);
            return;
        }

        var type = product.GetType();
        if (product is string || type.IsPrimitive || type.IsEnum)
        {
            return;
        }

        if (Canon.IsUnordered(type))
        {
            return;
        }

        if (product is IEnumerable pe && model is IEnumerable me)
        {
            var pl = pe.Cast<object?>().ToList();
            var ml = me.Cast<object?>().ToList();
            if (pl.Count == ml.Count)
            {
                for (var i = 0; i < pl.Count; i++)
                {
                    Walk(pl[i], ml[i], depth + 1);
                }
            }

            return;
        }

        foreach (var property in Canon.Properties(type))
        {
            Walk(property.GetValue(product), property.GetValue(model), depth + 1);
        }
    }
}

/// <summary>
/// A canonical text of a contract value, with every identifier printed through a <see cref="Names"/>
/// table and every collection whose order the contract leaves open sorted after renaming.
/// </summary>
public static partial class Canon
{
    /// <summary>
    /// Lists whose order the contract fixes, by declaring type and property: the changes a write
    /// logs, in its "Logs:" order; the purges of a retention run, in the order they were applied;
    /// a message's prompt sources and citations. Every other list is sorted, the purges of an
    /// expunge among them: their order follows identifiers each implementation mints as its own
    /// (finding 112), and is checked inside each world instead.
    /// </summary>
    private static readonly HashSet<string> s_ordered =
    [
        "WriteOutcome`1.Changes",
        "JobReport.PurgesIssued",
        "MessageView.PromptSources",
        "MessageView.Citations",
    ];

    public static Guid? GuidOf(object value) => value switch
    {
        SiteId s => s.Value,
        IncarnationId i => i.Value,
        EntityId e => e.Value,
        ChangeId c => c.Value,
        BootId b => b.Value,
        _ => null,
    };

    public static bool IsUnordered(Type type) =>
        type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(ValueSet<>) || type.GetGenericTypeDefinition() == typeof(ValueMap<,>));

    public static IEnumerable<PropertyInfo> Properties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract")
            .Where(p => !(p.Name == "Value" && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(WriteOutcome<>)))
            .OrderBy(p => p.Name, StringComparer.Ordinal);

    /// <summary>The value as one line of text.</summary>
    public static string Render(object? value, Names names) => Render(value, names, ordered: false, depth: 0, stream: null);

    /// <summary>
    /// The value as lines, one per member and, for a map or a collection, one per entry, prefixed with
    /// its path; nested records are opened, entries are rendered whole. Two values are equal under the
    /// table when their lines are equal as multisets.
    /// </summary>
    public static List<string> Lines(object? value, Names names, string prefix = "")
    {
        var lines = new List<string>();
        AddLines(value, names, prefix, lines, 0);
        return lines;
    }

    private static void AddLines(object? value, Names names, string prefix, List<string> lines, int depth)
    {
        if (value is null || depth > 3 || IsLeaf(value.GetType()))
        {
            lines.Add($"{prefix} = {Render(value, names)}");
            return;
        }

        var type = value.GetType();
        if (IsMap(type))
        {
            var count = 0;
            foreach (var (key, entry) in Entries(value))
            {
                lines.Add($"{prefix}[{Render(key, names)}] = {Render(entry, names, false, 0, StreamOf(key))}");
                count++;
            }

            if (count == 0)
            {
                lines.Add($"{prefix} = {{}}");
            }

            return;
        }

        if (value is IEnumerable items)
        {
            var any = false;
            foreach (var item in items)
            {
                lines.Add($"{prefix}[] = {Render(item, names)}");
                any = true;
            }

            if (!any)
            {
                lines.Add($"{prefix} = []");
            }

            return;
        }

        foreach (var property in Properties(type))
        {
            AddLines(property.GetValue(value), names, prefix.Length == 0 ? property.Name : prefix + "." + property.Name, lines, depth + 1);
        }
    }

    private static bool IsLeaf(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal)
        || type.Namespace is not ("Alexandria.Simulation" or "Alexandria.Core")
        || GuidLike(type) || type == typeof(Hlc) || type == typeof(Coordinates) || type == typeof(OriginStream)
        || type == typeof(EntityRef) || type == typeof(ChangeRef) || type == typeof(ContentHash)
        || type == typeof(EntityKind) || type == typeof(OperationKind) || type == typeof(ChangeType)
        || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Register<>));

    private static bool GuidLike(Type type) =>
        type == typeof(SiteId) || type == typeof(IncarnationId) || type == typeof(EntityId) || type == typeof(ChangeId) || type == typeof(BootId);

    private static bool IsMap(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueMap<,>);

    private static IEnumerable<(object Key, object? Value)> Entries(object map)
    {
        foreach (var entry in (IEnumerable)map)
        {
            var t = entry!.GetType();
            yield return (t.GetProperty("Key")!.GetValue(entry)!, t.GetProperty("Value")!.GetValue(entry));
        }
    }

    private static Guid? StreamOf(object key) => key switch { OriginStream o => o.Incarnation.Value, IncarnationId i => i.Value, _ => null };

    private static string Render(object? value, Names names, bool ordered, int depth, Guid? stream)
    {
        switch (value)
        {
            case null:
                return "null";
            case string s:
                return "\"" + RenameText(s, names) + "\"";
            case bool b:
                return b ? "true" : "false";
            case DateTimeOffset d:
                return d.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture);
            case TimeSpan t:
                return t.ToString("c", CultureInfo.InvariantCulture);
            case RunningTime r:
                return "rt" + r.Elapsed.ToString("c", CultureInfo.InvariantCulture);
            case Hlc h when names.BlurredHlcs.TryGetValue(h, out var token):
                return $"{token}@{names.Of(h.Site.Value)}/{names.Of(h.Incarnation.Value)}";
            case Coordinates c when names.BlurredCoordinates.TryGetValue(c, out var token):
                return $"{names.Of(c.Origin.Value)}/{names.Of(c.Incarnation.Value)}#{token}";
            case Hlc h:
                return h.PhysicalMilliseconds == names.BuildMilliseconds
                    ? $"t0@{names.Of(h.Site.Value)}/{names.Of(h.Incarnation.Value)}"
                    : string.Create(CultureInfo.InvariantCulture, $"{h.PhysicalMilliseconds}.{h.Logical}@{names.Of(h.Site.Value)}/{names.Of(h.Incarnation.Value)}");
            case Sequence q:
                return Sequence(names, stream, q.Value);
            case Coordinates c:
                return string.Create(CultureInfo.InvariantCulture, $"{names.Of(c.Origin.Value)}/{names.Of(c.Incarnation.Value)}#{Sequence(names, c.Incarnation.Value, c.Sequence.Value)}");
            case OriginStream o:
                return $"{names.Of(o.Site.Value)}/{names.Of(o.Incarnation.Value)}";
            case EntityRef e:
                return $"{e.Kind}:{names.Of(e.Id.Value)}";
            case ChangeRef c:
                return $"ch({names.Of(c.Id.Value)} {Render(c.Coordinates, names, false, depth + 1, stream)} {Render(c.Hlc, names, false, depth + 1, stream)})";
            case EntityKind or OperationKind or ChangeType:
                return value.ToString() ?? string.Empty;
            case ContentHash h:
                return "h:" + h.ToString()[..12];
            case IFormattable f when value.GetType().IsPrimitive || value is decimal:
                return f.ToString(null, CultureInfo.InvariantCulture);
        }

        var type = value.GetType();
        if (GuidOf(value) is { } guid)
        {
            return names.Of(guid);
        }

        if (type.IsEnum || type.IsPrimitive)
        {
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        if (depth > 10)
        {
            return "...";
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Register<>))
        {
            return Render(type.GetProperty("Value")!.GetValue(value), names, false, depth + 1, stream)
                + "@" + Render(type.GetProperty("Hlc")!.GetValue(value), names, false, depth + 1, stream);
        }

        if (IsMap(type))
        {
            var entries = Entries(value).Select(e => Render(e.Key, names, false, depth + 1, stream) + "=>" + Render(e.Value, names, false, depth + 1, StreamOf(e.Key) ?? stream)).ToList();
            entries.Sort(StringComparer.Ordinal);
            return "{" + string.Join(", ", entries) + "}";
        }

        if (value is IEnumerable items)
        {
            var rendered = items.Cast<object?>().Select(i => Render(i, names, false, depth + 1, stream)).ToList();
            if (!ordered)
            {
                rendered.Sort(StringComparer.Ordinal);
            }

            return "[" + string.Join(", ", rendered) + "]";
        }

        if (type.Namespace is "Alexandria.Simulation" or "Alexandria.Core")
        {
            var text = new StringBuilder(type.Name.Split('`')[0]).Append('{');
            var own = type.GetProperty("Incarnation")?.GetValue(value) is IncarnationId incarnation ? incarnation.Value : stream;
            var first = true;
            foreach (var property in Properties(type))
            {
                var member = property.GetValue(value);
                if (!first)
                {
                    text.Append(", ");
                }

                first = false;
                text.Append(property.Name).Append('=').Append(Render(member, names, s_ordered.Contains(type.Name + "." + property.Name), depth + 1, own));
            }

            return text.Append('}').ToString();
        }

        return RenameText(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty, names);
    }

    /// <summary>
    /// A sequence as compared. The coordinates of a forged change (DeliverForged) are each
    /// implementation's choice, "beyond any its origin will reach", and print as "forged" (exclusion E4).
    /// </summary>
    private static string Sequence(Names names, Guid? stream, long value) =>
        !names.IsIdentity && value > 1_000_000_000 ? "forged" : names.Shift(stream, value).ToString(CultureInfo.InvariantCulture);

    /// <summary>Every identifier in a text (a payload, a message) printed through the table.</summary>
    public static string RenameText(string text, Names names) =>
        names.IsIdentity ? text : GuidRegex().Replace(text, m => Guid.TryParse(m.Value, out var g) ? names.Of(g) : m.Value);

    /// <summary>Every identifier in a text, in order of appearance.</summary>
    public static IEnumerable<Guid> GuidsIn(string text) =>
        GuidRegex().Matches(text).Select(m => Guid.TryParse(m.Value, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty);

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidRegex();

    /// <summary>The lines in one list and not the other, both ways, each at most <paramref name="most"/>.</summary>
    public static (List<string> OnlyLeft, List<string> OnlyRight) Diff(IEnumerable<string> left, IEnumerable<string> right, int most = 12)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var l in left)
        {
            counts[l] = counts.GetValueOrDefault(l) + 1;
        }

        var onlyRight = new List<string>();
        foreach (var r in right)
        {
            if (counts.TryGetValue(r, out var n) && n > 0)
            {
                counts[r] = n - 1;
            }
            else if (onlyRight.Count < most)
            {
                onlyRight.Add(r);
            }
        }

        var onlyLeft = counts.Where(c => c.Value > 0).SelectMany(c => Enumerable.Repeat(c.Key, c.Value)).Order(StringComparer.Ordinal).Take(most).ToList();
        onlyRight.Sort(StringComparer.Ordinal);
        return (onlyLeft, onlyRight);
    }
}
