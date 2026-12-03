using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace Alexandria.Simulation.Hosting;

/// <summary>
/// P0-19, part 3: no statement a writer sends under the counter reads a table that grows with the site's life
/// by scanning it, unless the scan is named here with its reason. Every writer at a site waits while one holds
/// the counter, so a scan there is paid by all of them. In a run on PostgreSQL the guard on a writer's order
/// hands every statement sent after the counter's to <see cref="SiteDatabase.SentUnderTheCounter"/>, and each
/// database is checked as it is disposed: each statement is planned by the server as a generic plan (its
/// parameters unknown) with sequential scans disabled, so that the plan uses an index wherever one can serve
/// the statement's conditions, whatever the volume. A scan of a growing table that is still sequential, or that
/// reads an index whole (no index condition, and no limit above it), has no index to serve it. An offence fails
/// the disposal, and so the test that issued it. A statement is planned once in a process.
/// </summary>
public static partial class ScanGuard
{
    /// <summary>
    /// The tables that stay small for a site's whole life: a scan of one costs little and is not checked. Every
    /// other table is taken to grow, a table added later included.
    /// </summary>
    public static IReadOnlyDictionary<string, string> SmallTables { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["SiteCounter"] = "one row",
        ["SiteState"] = "one row",
        ["Site"] = "one row for each site of the topology",
        ["ReplicationPeer"] = "one row for each peer",
        ["ReplicationCursor"] = "one row for each stream: a site's incarnations",
        ["PendingIncarnations"] = "a few rows for each peer, while an incarnation is pending",
        ["SiteEmbeddingSpaceState"] = "one row for each embedding space",
        ["EmbeddingSpace"] = "one row for each embedding space",
        ["ChunkingConfiguration"] = "one row for each chunking configuration",
        ["ModelProfile"] = "one row for each model profile",
        ["ModelProfileAccess"] = "one row for each model profile",
        ["GlobalSetting"] = "one row for each setting",
    };

    /// <summary>
    /// The scans of growing tables under the counter that are known and left, each by its table and the columns
    /// of its condition (none: the table or its index read whole), with the reason no index of the model can
    /// remove it. Each is in the report of P0-19, part 3.
    /// </summary>
    public static IReadOnlyList<KnownScan> KnownScans { get; } = [];

    private static readonly ConcurrentDictionary<string, IReadOnlyList<string>> Checked = new(StringComparer.Ordinal);

    /// <summary>
    /// The offences among <paramref name="statements"/>, each planned on <paramref name="session"/>, a connection
    /// to a database with the site's schema that this method may change settings of.
    /// </summary>
    public static async Task<IReadOnlyList<string>> Offences(IEnumerable<string> statements, NpgsqlConnection session)
    {
        ArgumentNullException.ThrowIfNull(statements);
        ArgumentNullException.ThrowIfNull(session);
        var offences = new List<string>();
        var prepared = false;
        foreach (var (shape, text) in statements.SelectMany(Statements).DistinctBy(s => s.Shape, StringComparer.Ordinal))
        {
            if (!Checked.TryGetValue(shape, out var found))
            {
                if (!prepared)
                {
                    await Run(session, "SET enable_seqscan = off");
                    prepared = true;
                }

                found = await Check(shape, text, session);
                Checked.TryAdd(shape, found);
            }

            offences.AddRange(found);
        }

        if (prepared)
        {
            await Run(session, "RESET enable_seqscan");
        }

        return offences;
    }

    /// <summary>
    /// The scans of growing tables in a plan (the JSON of <c>EXPLAIN (FORMAT JSON)</c>) that no index serves and
    /// that are not known: each as the table, the columns of its condition and the node.
    /// </summary>
    public static IReadOnlyList<UnservedScan> Unserved(string planJson)
    {
        ArgumentNullException.ThrowIfNull(planJson);
        using var document = JsonDocument.Parse(planJson);
        var found = new List<UnservedScan>();
        foreach (var root in document.RootElement.EnumerateArray())
        {
            Visit(root.GetProperty("Plan"), underLimit: false, found);
        }

        return found;
    }

    /// <summary>Whether a scan of <paramref name="table"/> with a condition on <paramref name="columns"/> is known and left.</summary>
    public static KnownScan? Known(string table, IReadOnlySet<string> columns) =>
        KnownScans.FirstOrDefault(k => k.Table == table && k.Columns.SetEquals(columns));

    private static async Task<IReadOnlyList<string>> Check(string statement, string text, NpgsqlConnection session)
    {
        string plan;
        try
        {
            await using var command = new NpgsqlCommand($"EXPLAIN (GENERIC_PLAN, FORMAT JSON) {Positional(text)}", session);
            plan = (string)(await command.ExecuteScalarAsync())!;
        }
        catch (PostgresException e)
        {
            return [$"could not be planned ({e.SqlState}: {e.MessageText}): {statement}"];
        }

        return
        [
            .. Unserved(plan)
                .Where(s => Known(s.Table, s.Columns) is null)
                .Select(s => $"\"{s.Table}\" is read by a {s.Node}{(s.Columns.Count == 0 ? " of the whole table" : $" on {string.Join(", ", s.Columns.Order(StringComparer.Ordinal))}")}, which no index serves, under the counter in: {statement}"),
        ];
    }

    private static void Visit(JsonElement node, bool underLimit, List<UnservedScan> found)
    {
        var type = node.GetProperty("Node Type").GetString()!;
        if (node.TryGetProperty("Relation Name", out var relation) && type != "ModifyTable")
        {
            var table = relation.GetString()!;
            if (!SmallTables.ContainsKey(table))
            {
                var filter = node.TryGetProperty("Filter", out var f) ? f.GetString() ?? string.Empty : string.Empty;
                var served = type switch
                {
                    "Index Scan" or "Index Only Scan" => node.TryGetProperty("Index Cond", out _) || (underLimit && filter.Length == 0),
                    "Bitmap Heap Scan" or "Tid Scan" or "Tid Range Scan" => true,
                    _ => false,
                };
                if (!served)
                {
                    var columns = Column().Matches(filter).Select(m => m.Groups["name"].Value).ToHashSet(StringComparer.Ordinal);
                    found.Add(new UnservedScan(table, columns, type));
                }
            }
        }

        if (node.TryGetProperty("Plans", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                Visit(child, underLimit || type == "Limit", found);
            }
        }
    }

    /// <summary>
    /// The statements of a command, each with its shape (every parameter named alike, by which it is planned once)
    /// and its text (its parameters as sent, by which it is planned); the counter's own statement left out.
    /// </summary>
    private static IEnumerable<(string Shape, string Text)> Statements(string command) =>
        Product.StatementInventory.Split(command)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0 && !Product.CounterStatement.Takes(s))
            .Select(s => (Product.StatementInventory.Shapes(s).First(), s));

    /// <summary>The statement with its parameters numbered as the server takes them, in order of first appearance.</summary>
    private static string Positional(string statement)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        return Parameter().Replace(statement, m =>
        {
            if (!numbers.TryGetValue(m.Value, out var n))
            {
                numbers[m.Value] = n = numbers.Count + 1;
            }

            return $"${n}";
        });
    }

    private static async Task Run(NpgsqlConnection session, string sql)
    {
        await using var command = new NpgsqlCommand(sql, session);
        await command.ExecuteNonQueryAsync();
    }

    [GeneratedRegex("""(?<![\w@])@\w+""", RegexOptions.CultureInvariant)]
    private static partial Regex Parameter();

    [GeneratedRegex("\"(?<name>[A-Z][A-Za-z0-9_]*)\"", RegexOptions.CultureInvariant)]
    private static partial Regex Column();
}

/// <summary>A scan of a growing table under the counter that is known and left, and why.</summary>
/// <param name="Table">The table.</param>
/// <param name="Columns">The columns of the scan's condition; none when the table or its index is read whole.</param>
/// <param name="Reason">Why no index of the model removes it.</param>
public sealed record KnownScan(string Table, IReadOnlySet<string> Columns, string Reason);

/// <summary>A scan of a growing table that no index serves: the table, the columns of its condition, and the node.</summary>
public sealed record UnservedScan(string Table, IReadOnlySet<string> Columns, string Node);
