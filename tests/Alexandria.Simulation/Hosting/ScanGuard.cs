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
/// reads an index whole (no index condition, and no limit that stops the read), has no index to serve it. An
/// offence fails the disposal, and so the test that issued it. A statement is planned once in a process.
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
    public static IReadOnlyList<KnownScan> KnownScans { get; } =
    [
        Whole("Change", "The lowest sequence of every stream (LowestChanges), in both handshakes and in pruning, groups the whole change log. "
            + "It already reads only the index on the stream's coordinates; a query for each known stream, sorted and limited to one row, "
            + "would make it a few index probes. That is a change of the query, not an index."),
        Scan("Change", ["PurgeScope"], "The change log by a purge's scope (ChangesInScope), in every purge, is a substring match on JSON text. "
            + "No ordinary index serves LIKE '%...%'. It needs a table of each change's scope members, or a trigram index, which is an "
            + "extension and raw SQL."),
        Whole("Message", "Every purge reads every message to find those that cite or draw on the entity (ApplyContext.MessagesNaming): "
            + "the sources are members of JSON columns, filtered in memory. It needs a table of citations, not an index."),
        Whole("BufferedChange", "The whole buffer is judged again at every handshake (Receiver.JudgeBufferAgain, T-4), and read whole by a "
            + "batch's re-judging of skew and by the release of waiting changes, which filter it in memory. Measured in P0-19, part 3, item 3."),
        Scan("AuditEvent", ["Class"], "Activity audit retention reads every activity event, about half the table. An index on the class was "
            + "tried at 130,000 events: PostgreSQL uses it and the read is slower. It needs a query of only the events past the period."),
        Whole("Page", "Re-projection (a seed load, a release that changes the rule version) reads every page; each retention step reads "
            + "every page's stored projection to find what it may purge."),
        Whole("Document", "Re-projection reads every document; each retention step reads every document's stored projection."),
        Whole("Project", "Re-projection reads every project; a write that creates a project or changes a project's key allocates the keys "
            + "again from the earliest change (P-3), over every project."),
        Whole("PageRevision", "Re-projection reads every revision (a seed load, a release that changes the rule version)."),
        Whole("DocumentVersion", "Re-projection reads every version."),
        Whole("Attachment", "Re-projection reads every attachment."),
        Whole("PurgedEntity", "Re-projection and retention read the whole purge set."),
        Whole("DerivationGeneration", "Re-projection reads every generation, for the projections of derived data (P-8, G-5)."),
        Whole("ProjectModelPolicy", "Re-projection reads every project's model policy."),
        Whole("ProjectModelPolicyEntry", "Re-projection reads every entry of every project's model policy."),
        Whole("GenerationStore", "A change of an embedding space's role at this site, and a seed load, note every source, and read every "
            + "generation's store record to do so (DerivedActivity)."),
        Whole("DueEmbedding", "The embedding reconciler replaces the whole list of what is due, with a delete of every row."),
    ];

    private static KnownScan Whole(string table, string reason) => new(table, new HashSet<string>(StringComparer.Ordinal), reason);

    private static KnownScan Scan(string table, string[] columns, string reason) => new(table, columns.ToHashSet(StringComparer.Ordinal), reason);

    private static readonly ConcurrentDictionary<string, IReadOnlyList<string>> Checked = new(StringComparer.Ordinal);

    /// <summary>
    /// The offences among <paramref name="statements"/>, each planned on <paramref name="session"/>, a connection
    /// to a database with the site's schema that this method may change settings of. A statement already planned
    /// in this process is not planned again unless <paramref name="cached"/> is false (a test that changes the
    /// schema, to show that the guard sees it).
    /// </summary>
    public static async Task<IReadOnlyList<string>> Offences(IEnumerable<string> statements, NpgsqlConnection session, bool cached = true)
    {
        ArgumentNullException.ThrowIfNull(statements);
        ArgumentNullException.ThrowIfNull(session);
        var offences = new List<string>();
        var prepared = false;
        IReadOnlyDictionary<string, string> leading = new Dictionary<string, string>();
        foreach (var (shape, text) in statements.SelectMany(Statements).DistinctBy(s => s.Shape, StringComparer.Ordinal))
        {
            if (!cached || !Checked.TryGetValue(shape, out var found))
            {
                if (!prepared)
                {
                    await Run(session, "SET enable_seqscan = off");
                    await Run(session, PlanFunction);
                    leading = await LeadingColumns(session);
                    prepared = true;
                }

                found = await Check(shape, text, session, leading);
                if (cached)
                {
                    Checked.TryAdd(shape, found);
                }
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
    /// The scans of growing tables in a plan (the JSON of <c>EXPLAIN (FORMAT JSON)</c>) that no index serves: each
    /// as the table, the columns of its condition and the node. An index scan serves its condition only when the
    /// condition constrains the index's first column: PostgreSQL can also scan a many-column index on a later
    /// column alone (a skip scan), which reads the whole index when the first column has as many values as rows.
    /// <paramref name="leadingColumns"/> gives each index's first column by name; without it every index
    /// condition is taken to serve.
    /// </summary>
    public static IReadOnlyList<UnservedScan> Unserved(string planJson, IReadOnlyDictionary<string, string>? leadingColumns = null)
    {
        ArgumentNullException.ThrowIfNull(planJson);
        using var document = JsonDocument.Parse(planJson);
        var found = new List<UnservedScan>();
        foreach (var root in document.RootElement.EnumerateArray())
        {
            Visit(root.GetProperty("Plan"), boundedByLimit: false, leadingColumns, found);
        }

        return found;
    }

    /// <summary>
    /// The nodes that hand their input's rows on as they come, without reading all of it first, so that a limit
    /// above them stops the read beneath them. Any other node between a limit and a scan (a sort, an aggregate, a
    /// join, a hash, a unique) may read all of its input before the limit takes its first row.
    /// </summary>
    public static IReadOnlySet<string> PassRowsThrough { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Result", "Gather", "Subquery Scan",
    };

    /// <summary>Whether a scan of <paramref name="table"/> with a condition on <paramref name="columns"/> is known and left.</summary>
    public static KnownScan? Known(string table, IReadOnlySet<string> columns) =>
        KnownScans.FirstOrDefault(k => k.Table == table && k.Columns.SetEquals(columns));

    private static async Task<IReadOnlyList<string>> Check(string statement, string text, NpgsqlConnection session, IReadOnlyDictionary<string, string> leading)
    {
        string plan;
        try
        {
            await using var command = new NpgsqlCommand("SELECT pg_temp.alexandria_plan($1)", session);
            command.Parameters.Add(new NpgsqlParameter { Value = Positional(text) });
            plan = (string)(await command.ExecuteScalarAsync())!;
        }
        catch (PostgresException e)
        {
            return [$"could not be planned ({e.SqlState}: {e.MessageText}): {statement}"];
        }

        return
        [
            .. Unserved(plan, leading)
                .Where(s => Known(s.Table, s.Columns) is null)
                .Select(s => $"\"{s.Table}\" is read by a {s.Node}{(s.Columns.Count == 0 ? " of the whole table" : $" on {string.Join(", ", s.Columns.Order(StringComparer.Ordinal))}")}, which no index serves, under the counter in: {statement}"),
        ];
    }

    /// <summary>
    /// Finds the unserved scans at <paramref name="node"/> and beneath it. <paramref name="boundedByLimit"/> is
    /// whether a limit stops the reading of this node's rows: the node is a limit's input, or the input of a node
    /// that is so bounded and passes rows through (<see cref="PassRowsThrough"/>). An init plan or sub plan is
    /// never bounded by the node it hangs from.
    /// </summary>
    private static void Visit(JsonElement node, bool boundedByLimit, IReadOnlyDictionary<string, string>? leading, List<UnservedScan> found)
    {
        var type = node.GetProperty("Node Type").GetString()!;
        if (node.TryGetProperty("Relation Name", out var relation) && type != "ModifyTable")
        {
            var table = relation.GetString()!;
            if (!SmallTables.ContainsKey(table))
            {
                var filter = node.TryGetProperty("Filter", out var f) ? f.GetString() ?? string.Empty : string.Empty;
                var condition = node.TryGetProperty("Index Cond", out var c) ? c.GetString() ?? string.Empty : string.Empty;
                var served = type switch
                {
                    "Index Scan" or "Index Only Scan" => condition.Length > 0
                        ? Constrains(node, leading)
                        : boundedByLimit && filter.Length == 0,
                    "Bitmap Heap Scan" => BitmapIndexScans(node).All(i => Constrains(i, leading)),
                    "Tid Scan" or "Tid Range Scan" => true,
                    _ => false,
                };
                if (!served)
                {
                    var columns = Column().Matches(condition + " " + filter + " " + string.Join(" ", BitmapIndexScans(node).Select(Condition)))
                        .Select(m => m.Groups["name"].Value)
                        .ToHashSet(StringComparer.Ordinal);
                    found.Add(new UnservedScan(table, columns, condition.Length > 0 || type == "Bitmap Heap Scan" ? $"{type} that skips the index's first column" : type));
                }
            }
        }

        if (node.TryGetProperty("Plans", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                var subPlan = child.TryGetProperty("Parent Relationship", out var relationship)
                    && relationship.GetString() is "InitPlan" or "SubPlan";
                var bounded = !subPlan && (type == "Limit" || (boundedByLimit && PassRowsThrough.Contains(type)));
                Visit(child, bounded, leading, found);
            }
        }
    }

    /// <summary>Whether an index scan's condition constrains its index's first column; true where the columns are not known.</summary>
    private static bool Constrains(JsonElement indexScan, IReadOnlyDictionary<string, string>? leading) =>
        leading is null
        || !indexScan.TryGetProperty("Index Name", out var name)
        || !leading.TryGetValue(name.GetString()!, out var first)
        || Condition(indexScan).Contains($"\"{first}\"", StringComparison.Ordinal);

    private static string Condition(JsonElement node) =>
        node.TryGetProperty("Index Cond", out var c) ? c.GetString() ?? string.Empty : string.Empty;

    /// <summary>The index scans under a bitmap heap scan, through any BitmapAnd or BitmapOr.</summary>
    private static IEnumerable<JsonElement> BitmapIndexScans(JsonElement node)
    {
        if (!node.TryGetProperty("Plans", out var children))
        {
            yield break;
        }

        foreach (var child in children.EnumerateArray())
        {
            if (child.GetProperty("Node Type").GetString() == "Bitmap Index Scan")
            {
                yield return child;
            }
            else if (child.GetProperty("Node Type").GetString() is "BitmapAnd" or "BitmapOr")
            {
                foreach (var inner in BitmapIndexScans(child))
                {
                    yield return inner;
                }
            }
        }
    }

    /// <summary>The first column of every index of the database, by the index's name.</summary>
    private static async Task<IReadOnlyDictionary<string, string>> LeadingColumns(NpgsqlConnection session)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT c.relname, a.attname FROM pg_index i
            JOIN pg_class c ON c.oid = i.indexrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = 'public'
            JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = i.indkey[0]
            """,
            session);
        await using var reader = await command.ExecuteReaderAsync();
        var leading = new Dictionary<string, string>(StringComparer.Ordinal);
        while (await reader.ReadAsync())
        {
            leading[reader.GetString(0)] = reader.GetString(1);
        }

        return leading;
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

    /// <summary>
    /// Plans a statement given as text, with its parameters unbound: planned in the server, so that no value is
    /// sent for them. A client that sends the statement itself must bind every parameter, and the plan then
    /// takes the values sent, which are not the statement's.
    /// </summary>
    private const string PlanFunction = """
        CREATE OR REPLACE FUNCTION pg_temp.alexandria_plan(statement text) RETURNS text LANGUAGE plpgsql AS $f$
        DECLARE plan text;
        BEGIN
          EXECUTE 'EXPLAIN (GENERIC_PLAN, FORMAT JSON) ' || statement INTO plan;
          RETURN plan;
        END $f$
        """;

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
