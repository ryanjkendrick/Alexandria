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

    public string Of(Guid id) =>
        IsIdentity ? id.ToString("D")
        : _names.TryGetValue(id, out var name) ? name
        : MarkUnpaired ? "?" + UnpairedOpen + id.ToString("N") + UnpairedClose
        : "?";

    /// <summary>
    /// While set, an identifier nobody paired prints as a mark holding it, which <see cref="Canon.Ordinals"/> turns
    /// into an ordinal by first appearance in the rendering, so that two different unpaired identifiers never
    /// render alike (R4 of the review).
    /// </summary>
    public bool MarkUnpaired { get; set; }

    /// <summary>
    /// While set, the ordinal each unpaired identifier was given in the last rendering of the same lines (round
    /// eighteen, part nine), by which items of an unordered list alike under "?" are ordered, in place of each world's
    /// own identifiers (<see cref="Canon.Marked"/>).
    /// </summary>
    internal Dictionary<string, int>? UnpairedHints { get; set; }

    /// <summary>Set by a rendering in which items of an unordered list alike under "?" were ordered by identifiers alone.</summary>
    internal bool UnpairedTieMet { get; set; }

    public const char UnpairedOpen = '\u0001';

    public const char UnpairedClose = '\u0002';

    /// <summary>
    /// The label of each change and entity of one expunge of several entities (by identifier): its place among the
    /// targets, its own name (a project's pages and documents, whose order of identifiers is the same in both worlds
    /// since round fifteen, ruling F1), or its kind where no rule fixes the order (a principal's conversations); an
    /// ordered list of them is compared as the sequence of labels and the multiset of its items (R4).
    /// </summary>
    public Dictionary<Guid, string> OrderKinds { get; } = [];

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

    /// <summary>Everything this table holds, copied into another (round eighteen, part seven: a trial comparison pairs into a copy).</summary>
    internal void CopyTo(Names other)
    {
        foreach (var (id, name) in _names)
        {
            other._names[id] = name;
        }

        foreach (var (id, kind) in OrderKinds)
        {
            other.OrderKinds[id] = kind;
        }

        foreach (var (id, shift) in Shifts)
        {
            other.Shifts[id] = shift;
        }

        foreach (var (coordinates, token) in BlurredCoordinates)
        {
            other.BlurredCoordinates[coordinates] = token;
        }

        foreach (var (hlc, token) in BlurredHlcs)
        {
            other.BlurredHlcs[hlc] = token;
        }

        other.BuildMilliseconds = BuildMilliseconds;
        other.MarkUnpaired = MarkUnpaired;
    }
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

    /// <summary>Places where the two worlds' identifiers could not be paired one to one (the first 200), and how many in all.</summary>
    public List<string> Conflicts { get; } = [];

    public int ConflictCount { get; private set; }

    /// <summary>What the pairing is doing, for the record of a conflict.</summary>
    public string Context { get; set; } = string.Empty;

    public void Pair(Guid product, Guid model, string? name = null)
    {
        var hasP = Product.TryGet(product, out var p);
        var hasM = Model.TryGet(model, out var m);

        // R4 of the review, benign by construction: the changes and entities of one batch of purges were paired
        // by what each concerns (PairBatch), and X-4 orders them by identifiers each world mints as its own, so
        // a place in an outcome that lists them pairs them otherwise. Such a place is not a conflict.
        if (hasP && hasM && Product.OrderKinds.ContainsKey(product) && Model.OrderKinds.ContainsKey(model))
        {
            return;
        }

        if (hasP && hasM)
        {
            if (p != m)
            {
                Conflict($"{p} against {m}");
            }

            return;
        }

        if (hasP || hasM)
        {
            // One side already has a name for its identifier under another partner: keep the first pairing.
            Conflict($"{(hasP ? p : "unpaired")} against {(hasM ? m : "unpaired")}");
            return;
        }

        var label = name ?? "#" + (++_next).ToString(CultureInfo.InvariantCulture);
        Product.Set(product, label);
        Model.Set(model, label);
    }

    /// <summary>
    /// A copy of this pairing that shares nothing with it (round eighteen, part seven): a comparison made against a
    /// candidate schedule of a race pairs into the copy, so that one not taken leaves no mark on the pairing.
    /// </summary>
    public Pairing Copy()
    {
        var copy = new Pairing { _next = _next, ConflictCount = ConflictCount, Context = Context };
        copy.Conflicts.AddRange(Conflicts);
        Product.CopyTo(copy.Product);
        Model.CopyTo(copy.Model);
        return copy;
    }

    private void Conflict(string what)
    {
        ConflictCount++;
        if (Conflicts.Count < 200)
        {
            Conflicts.Add(Context.Length == 0 ? what : $"{what} ({Context})");
        }
    }

    /// <summary>Pairs the identifiers found at the same places of two values of the same shape.</summary>
    /// <summary>Whether an item holds identifiers and every one is named already in this world (to a depth of three).</summary>
    private static bool AllNamed(object? item, Names names)
    {
        var any = false;
        bool Visit(object? value, int depth)
        {
            if (value is null || depth > 3)
            {
                return true;
            }

            if (Canon.GuidOf(value) is { } id)
            {
                any = true;
                return names.TryGet(id, out _);
            }

            var type = value.GetType();
            if (value is string || type.IsPrimitive || type.IsEnum || value is System.Collections.IEnumerable)
            {
                return true;
            }

            return Canon.Properties(type).All(p => Visit(p.GetValue(value), depth + 1));
        }

        return Visit(item, 0) && any;
    }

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
                    // Round fourteen (R4), benign by construction: an item both of whose identifiers are named
                    // already teaches the pairing nothing, and a list whose order the contract leaves open (the
                    // generations a collection run removed, seed 60) holds them in each world's own order. The
                    // order, where the contract fixes it, is compared in the canonical form.
                    if (AllNamed(pl[i], Product) && AllNamed(ml[i], Model))
                    {
                        continue;
                    }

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
        "ExpungeResult.Purged",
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
        AddLines(value, names, prefix, lines, 0, ordered: false);
        return lines;
    }

    private static void AddLines(object? value, Names names, string prefix, List<string> lines, int depth, bool ordered)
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
            var list = items.Cast<object?>().ToList();
            if (list.Count == 0)
            {
                lines.Add($"{prefix} = []");
                return;
            }

            // R4 of the review: a list whose order the contract fixes is compared in order here too, by place; one
            // whose items X-4 orders by identifiers each world mints (an expunge of several entities) by the
            // sequence of their kinds, with its items as a multiset.
            var kinds = list.Select(i => i is null ? null : GuidOf(i) ?? (i is ChangeRef c ? c.Id.Value : i is EntityRef e ? e.Id.Value : null))
                .Select(g => g is { } id && names.OrderKinds.TryGetValue(id, out var kind) ? kind : null).ToList();
            if (ordered && kinds.All(k => k is not null))
            {
                lines.Add($"{prefix} order = {string.Join(",", kinds)}");
            }

            for (var i = 0; i < list.Count; i++)
            {
                var place = ordered && kinds.Any(k => k is null) ? i.ToString(CultureInfo.InvariantCulture) : string.Empty;
                lines.Add($"{prefix}[{place}] = {Render(list[i], names)}");
            }

            return;
        }

        foreach (var property in Properties(type))
        {
            AddLines(property.GetValue(value), names, prefix.Length == 0 ? property.Name : prefix + "." + property.Name, lines, depth + 1,
                s_ordered.Contains(type.Name + "." + property.Name));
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
            return "{" + string.Join(", ", SortUnordered(entries, names)) + "}";
        }

        if (value is IEnumerable items)
        {
            var rendered = items.Cast<object?>().Select(i => Render(i, names, false, depth + 1, stream)).ToList();
            return "[" + string.Join(", ", ordered ? rendered : SortUnordered(rendered, names)) + "]";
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

    /// <summary>
    /// The items of an unordered list, or a map's entries, sorted so that their order does not hang on the unpaired
    /// identifiers each world mints (round fourteen, after R4): by their text with every unpaired identifier read as
    /// "?", then the items that occur more often in the list first, and only then by the text itself. The last key
    /// orders only items alike in both, whose unpaired identifiers number alike whichever comes first unless they
    /// appear elsewhere too. Since round eighteen, part nine, items alike under "?" are ordered before that key by where
    /// else in the list their unpaired identifiers appear (the other items holding each, read under "?"; the lead's check
    /// of seed 1216), then (seeds 1161 and 1199) by their text with each unpaired identifier read as the ordinal the last rendering gave it
    /// (<see cref="Names.UnpairedHints"/>), so that the order, and so the ordinals, do not come from either world's raw
    /// identifiers (<see cref="Marked"/>); a rendering without such ordinals notes that it met such a tie.
    /// </summary>
    private static List<string> SortUnordered(List<string> items, Names names)
    {
        if (!items.Any(i => i.Contains(Names.UnpairedOpen, StringComparison.Ordinal)))
        {
            items.Sort(StringComparer.Ordinal);
            return items;
        }

        var counts = items.GroupBy(i => i, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var masked = items.Distinct(StringComparer.Ordinal).ToDictionary(i => i, i => UnpairedMark().Replace(i, "?"), StringComparer.Ordinal);
        var hints = names.UnpairedHints;
        string Named(string item) => hints is null ? string.Empty
            : UnpairedMark().Replace(item, m => hints.TryGetValue(m.Groups[1].Value, out var n) ? "?" + n.ToString("D6", CultureInfo.InvariantCulture) : m.Value);

        // The lead's check of M67 (seed 1216): where else in the list each item's unpaired identifiers appear, the other
        // items holding each read under "?", so that of three chunks removed alike the one purged again sorts apart.
        var holding = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            foreach (var id in UnpairedMark().Matches(item).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal))
            {
                if (!holding.TryGetValue(id, out var list))
                {
                    holding[id] = list = [];
                }

                list.Add(masked[item]);
            }
        }

        var context = items.Distinct(StringComparer.Ordinal).ToDictionary(i => i, i => string.Join("|", UnpairedMark().Matches(i).Select(m =>
        {
            var others = new List<string>(holding[m.Groups[1].Value]);
            others.Remove(masked[i]);
            return string.Join(";", others.Order(StringComparer.Ordinal));
        })), StringComparer.Ordinal);
        List<string> sorted = [.. items.OrderBy(i => masked[i], StringComparer.Ordinal)
            .ThenByDescending(i => counts[i])
            .ThenBy(i => context[i], StringComparer.Ordinal)
            .ThenBy(Named, StringComparer.Ordinal)
            .ThenBy(i => i, StringComparer.Ordinal)];
        for (var i = 1; i < sorted.Count && hints is null; i++)
        {
            if (masked[sorted[i - 1]] == masked[sorted[i]] && counts[sorted[i - 1]] == counts[sorted[i]] && context[sorted[i - 1]] == context[sorted[i]] && sorted[i - 1] != sorted[i])
            {
                names.UnpairedTieMet = true;
            }
        }

        return sorted;
    }

    /// <summary>The most renderings again of <see cref="Marked"/> before it settles for the last.</summary>
    public const int MostRenamings = 8;

    /// <summary>
    /// One world's lines rendered with every unpaired identifier as an ordinal (R4), with items of an unordered list
    /// alike under "?" not ordered by either world's raw identifiers (round eighteen, part nine, seeds 1161 and 1199):
    /// where a rendering met such a tie, the lines are rendered again with the items ordered by their text under the
    /// ordinals the last rendering gave, and named again, until the ordinals no longer move (at most
    /// <see cref="MostRenamings"/> times).
    /// </summary>
    public static List<string> Marked(Names names, Func<List<string>> render)
    {
        names.MarkUnpaired = true;
        names.UnpairedHints = null;
        names.UnpairedTieMet = false;
        try
        {
            var lines = render();
            if (names.UnpairedTieMet)
            {
                var map = OrdinalMap(lines);
                for (var i = 0; i < MostRenamings; i++)
                {
                    names.UnpairedHints = map;
                    lines = render();
                    var next = OrdinalMap(lines);
                    if (next.Count == map.Count && next.All(e => map.TryGetValue(e.Key, out var n) && n == e.Value))
                    {
                        break;
                    }

                    map = next;
                }
            }

            return Ordinals(lines);
        }
        finally
        {
            names.MarkUnpaired = false;
            names.UnpairedHints = null;
            names.UnpairedTieMet = false;
        }
    }

    /// <summary>
    /// The lines of one world's rendering, made with <see cref="Names.MarkUnpaired"/>, with each unpaired identifier
    /// printed as an ordinal by its first appearance (R4): the lines are put in the order of their text with every
    /// such identifier read as "?", so that two worlds rendering the same values give the same ordinals, then
    /// numbered in that order. Lines alike under that reading are ordered by how often each occurs (more first), then
    /// by where else their unpaired identifiers appear (the other lines holding each, read the same way), so that
    /// the ordinals do not hang on the order in which a world listed an unordered collection (round fourteen, after
    /// R4: n 38 and the long run's seeds 4 and 51).
    /// </summary>
    public static List<string> Ordinals(IEnumerable<string> lines)
    {
        var list = lines.ToList();
        if (!list.Any(l => l.Contains(Names.UnpairedOpen, StringComparison.Ordinal)))
        {
            return list;
        }

        var ordinals = OrdinalMap(list);
        return [.. list.Select(l => UnpairedMark().Replace(l, m => "?" + ordinals[m.Groups[1].Value].ToString(CultureInfo.InvariantCulture)))];
    }

    /// <summary>The ordinal of each unpaired identifier in the lines, as <see cref="Ordinals"/> gives them.</summary>
    private static Dictionary<string, int> OrdinalMap(List<string> list)
    {
        string Masked(string line) => UnpairedMark().Replace(line, "?");
        var counts = list.GroupBy(l => l, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var whereElse = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var line in list)
        {
            foreach (Match match in UnpairedMark().Matches(line))
            {
                if (!whereElse.TryGetValue(match.Groups[1].Value, out var holding))
                {
                    whereElse[match.Groups[1].Value] = holding = [];
                }

                holding.Add(Masked(line));
            }
        }

        // Each identifier's context once: how many lines hold it and a stable digest of those lines, read alike.
        var signature = whereElse.ToDictionary(e => e.Key, e =>
        {
            var hash = 14695981039346656037UL;
            foreach (var ch in string.Join("\n", e.Value.Order(StringComparer.Ordinal)))
            {
                hash = (hash ^ ch) * 1099511628211UL;
            }

            return string.Create(CultureInfo.InvariantCulture, $"{e.Value.Count:D6}:{hash:x16}");
        }, StringComparer.Ordinal);
        string Context(string line) => string.Join("|", UnpairedMark().Matches(line).Select(m => signature[m.Groups[1].Value]));

        var ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in list.OrderBy(Masked, StringComparer.Ordinal).ThenByDescending(l => counts[l]).ThenBy(Context, StringComparer.Ordinal))
        {
            foreach (Match match in UnpairedMark().Matches(line))
            {
                ordinals.TryAdd(match.Groups[1].Value, ordinals.Count + 1);
            }
        }

        return ordinals;
    }

    [GeneratedRegex("\\?\u0001([0-9a-f]{32})\u0002")]
    private static partial Regex UnpairedMark();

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
