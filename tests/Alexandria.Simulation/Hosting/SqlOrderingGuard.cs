using System.Text;
using System.Text.RegularExpressions;

namespace Alexandria.Simulation.Hosting;

/// <summary>
/// P0-19, part 1, item 5: the database is asked to order, to take the least or greatest of, or to compare
/// by size, only columns whose order is the model's whatever the collation: 64-bit and 32-bit integers
/// (sequences, numbers, times as ticks), the HLC's ordered bytes and booleans. Text is ordered by a
/// collation (PostgreSQL's image runs en_US.utf8, SQLite BINARY) and identifiers by the database's own
/// rule for its UUID type, so a statement that orders or range-compares either could order differently
/// on the two databases. In a run on PostgreSQL every statement every product site sends is recorded
/// (<see cref="SiteDatabase.Executed"/>), and each database is checked when it is disposed; an offence
/// fails the disposal, and so the test that issued it, whatever path issued it.
/// </summary>
public static partial class SqlOrderingGuard
{
    /// <summary>The column types whose order in the database is the model's.</summary>
    public static IReadOnlySet<string> OrderedTypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "bigint", "integer", "smallint", "bytea", "boolean",
    };

    /// <summary>
    /// Every statement, of those given, that orders or compares by size a column whose type is not in
    /// <see cref="OrderedTypes"/>, or a quoted name that is not a column of the database at all (an alias
    /// or a projection, whose type the guard cannot know, counts against the statement rather than for it).
    /// </summary>
    /// <param name="statements">The statements, as the client sent them.</param>
    /// <param name="columnTypes">Every column of the database by name, with every type a column of that name has.</param>
    public static IReadOnlyList<string> Offences(IEnumerable<string> statements, IReadOnlyDictionary<string, IReadOnlySet<string>> columnTypes)
    {
        ArgumentNullException.ThrowIfNull(statements);
        ArgumentNullException.ThrowIfNull(columnTypes);
        var offences = new List<string>();
        foreach (var sql in statements)
        {
            if (IsIndexWalk(sql) || IsFrameworkRead(sql))
            {
                continue;
            }

            foreach (var column in OrderedOrComparedColumns(sql))
            {
                if (!columnTypes.TryGetValue(column, out var types))
                {
                    offences.Add($"\"{column}\", which is no column of the database, is ordered or compared by size in: {sql}");
                }
                else if (types.Any(t => !OrderedTypes.Contains(t)))
                {
                    offences.Add($"\"{column}\" ({string.Join("/", types)}) is ordered or compared by size in: {sql}");
                }
            }
        }

        return offences;
    }

    /// <summary>
    /// The statements that order identifiers only to step through an index from one distinct key to the next,
    /// each with its reason. What such a walk returns is the set of distinct keys, which asks no rule's
    /// question of the order of identifiers: no rule's outcome depends on the order in which the walk meets
    /// them. Both providers keep identifiers, as the product writes them, in the rules' order (GuidOrder:
    /// PostgreSQL's uuid by its bytes, SQLite's upper-case canonical text, which orders the same), and the
    /// walk checks each step against that order and fails if one does not advance. Each is named by its
    /// whole shape (its text with every parameter named alike), so that no other statement is let through.
    /// </summary>
    public static IReadOnlyDictionary<string, string> IndexWalks { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["""SELECT c."OriginSiteId" AS "OriginSite", c."OriginIncarnation", c."Sequence" FROM "Change" AS c ORDER BY c."OriginSiteId", c."OriginIncarnation", c."Sequence" LIMIT 1"""] =
            "The lowest sequence of every stream (P0-19, part 3): the first row of the change log's index on the stream's coordinates.",
        ["""SELECT c."OriginSiteId" AS "OriginSite", c."OriginIncarnation", c."Sequence" FROM "Change" AS c WHERE c."OriginSiteId" = @p AND c."OriginIncarnation" > @p ORDER BY c."OriginIncarnation", c."Sequence" LIMIT 1"""] =
            "The lowest sequence of every stream: the first row of the next incarnation of the same origin in that index.",
        ["""SELECT c."OriginSiteId" AS "OriginSite", c."OriginIncarnation", c."Sequence" FROM "Change" AS c WHERE c."OriginSiteId" > @p ORDER BY c."OriginSiteId", c."OriginIncarnation", c."Sequence" LIMIT 1"""] =
            "The lowest sequence of every stream: the first row of the next origin in that index.",
    };

    /// <summary>Whether every statement of a command is one of <see cref="IndexWalks"/>.</summary>
    public static bool IsIndexWalk(string sql)
    {
        var shapes = Product.StatementInventory.Shapes(sql).ToList();
        return shapes.Count > 0 && shapes.All(IndexWalks.ContainsKey);
    }

    /// <summary>
    /// The statements the framework sends for itself, which the product cannot word otherwise, each with its
    /// reason. Each is named by its whole shape, as <see cref="IndexWalks"/> are.
    /// </summary>
    public static IReadOnlyDictionary<string, string> FrameworkReads { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["SELECT \"MigrationId\", \"ProductVersion\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\""] =
            "The framework's read of its own history as it migrates (MigrateAsync). The identifiers in it are this build's own, since the "
                + "product has refused any other before, and are digits, letters and underscores only. The product takes nothing from the "
                + "order: it reads the history itself, unordered, and compares it as a set.",
    };

    /// <summary>Whether every statement of a command is one of <see cref="FrameworkReads"/>.</summary>
    public static bool IsFrameworkRead(string sql)
    {
        var shapes = Product.StatementInventory.Shapes(sql).ToList();
        return shapes.Count > 0 && shapes.All(FrameworkReads.ContainsKey);
    }

    /// <summary>
    /// The quoted names a statement orders by (every item of every ORDER BY, to the end of its list at its
    /// own depth of parentheses), takes the least or greatest of (MIN, MAX), or compares by size (&lt;,
    /// &gt;, &lt;=, &gt;=, BETWEEN). Text in single quotes is left out.
    /// </summary>
    public static IEnumerable<string> OrderedOrComparedColumns(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var text = WithoutLiterals(sql);
        foreach (Match order in OrderByRegex().Matches(text))
        {
            foreach (Match column in QuotedRegex().Matches(OrderList(text, order.Index + order.Length)))
            {
                yield return column.Groups["name"].Value;
            }
        }

        foreach (Match aggregate in MinMaxRegex().Matches(text))
        {
            foreach (Match column in QuotedRegex().Matches(Parenthesised(text, aggregate.Index + aggregate.Length - 1)))
            {
                yield return column.Groups["name"].Value;
            }
        }

        foreach (Match comparison in ComparisonRegex().Matches(text))
        {
            yield return comparison.Groups["left"].Success ? comparison.Groups["left"].Value : comparison.Groups["right"].Value;
        }
    }

    /// <summary>The list after ORDER BY: up to LIMIT, OFFSET, FOR, a semicolon, or the parenthesis that closes its own level.</summary>
    private static string OrderList(string text, int start)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                if (depth == 0)
                {
                    return text[start..i];
                }

                depth--;
            }
            else if (c == ';' && depth == 0)
            {
                return text[start..i];
            }
            else if (depth == 0 && EndsList(text, i))
            {
                return text[start..i];
            }
        }

        return text[start..];
    }

    private static bool EndsList(string text, int i) =>
        (i == 0 || char.IsWhiteSpace(text[i - 1]))
        && (Starts(text, i, "LIMIT") || Starts(text, i, "OFFSET") || Starts(text, i, "FOR ") || Starts(text, i, "FETCH"));

    private static bool Starts(string text, int i, string word) =>
        string.Compare(text, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>The text inside the parentheses that open at <paramref name="open"/>.</summary>
    private static string Parenthesised(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '(')
            {
                depth++;
            }
            else if (text[i] == ')' && --depth == 0)
            {
                return text[(open + 1)..i];
            }
        }

        return text[(open + 1)..];
    }

    private static string WithoutLiterals(string sql)
    {
        var result = new StringBuilder(sql.Length);
        var inLiteral = false;
        foreach (var c in sql)
        {
            if (c == '\'')
            {
                inLiteral = !inLiteral;
                result.Append(c);
            }
            else
            {
                result.Append(inLiteral ? ' ' : c);
            }
        }

        return result.ToString();
    }

    [GeneratedRegex(@"\bORDER\s+BY\b", RegexOptions.IgnoreCase)]
    private static partial Regex OrderByRegex();

    [GeneratedRegex("\"(?<name>[^\"]+)\"")]
    private static partial Regex QuotedRegex();

    [GeneratedRegex(@"\b(?:min|max)\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex MinMaxRegex();

    [GeneratedRegex("(?:\"(?<left>[^\"]+)\"\\s*(?:<=|>=|<(?![>=])|(?<![<-])>|\\bBETWEEN\\b))|(?:(?:<=|>=|(?<![<-])>|<(?![>=]))\\s*(?:[A-Za-z0-9_]+\\.)?\"(?<right>[^\"]+)\")", RegexOptions.IgnoreCase)]
    private static partial Regex ComparisonRegex();
}
