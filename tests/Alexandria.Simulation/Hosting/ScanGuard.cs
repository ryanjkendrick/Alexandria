using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace Alexandria.Simulation.Hosting;

/// <summary>
/// P0-19, part 3: no statement a writer sends under the counter reads a table that grows with the site's life
/// by scanning it, unless that statement's scan is named here with its reason. Every writer at a site waits
/// while one holds the counter, so a scan there is paid by all of them. In a run on PostgreSQL the guard on a
/// writer's order hands every statement sent after the counter's to <see cref="SiteDatabase.SentUnderTheCounter"/>,
/// and each database is checked as it is disposed: each statement is planned by the server as a generic plan
/// (its parameters unknown) with sequential scans disabled, so that the plan uses an index wherever one could
/// serve the statement's conditions. A scan of a growing table that is still sequential, or that reads an index
/// whole (no index condition, and no limit that stops the read), has no index to serve it. An offence fails the
/// disposal, and so the test that issued it. A statement is planned once in a process.
/// <para>
/// What a pass shows: for each such statement an index exists whose first column the statement's condition
/// constrains, and the generic plan on the test's small database uses it. It does not show the plan the server
/// chooses at volume, nor its cost: an index on a column of few values (the change log by entity type, the
/// audit events by action) passes here, and the server may still read the whole table at volume. An index
/// condition that constrains the first column by a range, with no limit, passes however much of the index it
/// reads.
/// </para>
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
    /// The scans of growing tables under the counter that are known and left. Each is keyed by the whole shape of
    /// the statement that makes it (its text with every parameter named alike, as <see cref="SqlOrderingGuard.IndexWalks"/>
    /// is), the table it reads and the columns of its condition (none: the table or its index read whole); so the
    /// same scan in any other statement fails until it is given an entry of its own. Each has the reason no index
    /// of the model removes it, its cost at the volume of the report of P0-19, part 3, and the phase that owns it.
    /// </summary>
    public static IReadOnlyList<KnownScan> KnownScans { get; } =
    [
        Entry(
            """SELECT c."OriginSiteId" AS "OriginSite", c."OriginIncarnation", min(c."Sequence") AS "Lowest" FROM "Change" AS c GROUP BY c."OriginSiteId", c."OriginIncarnation" """,
            "Change", [],
            "The lowest sequence of every stream (LowestChanges) groups the whole change log; under the counter in the responder's handshake. "
                + "It already reads only the index on the stream's coordinates; a query for each stream, sorted and limited to one row, would make "
                + "it a few index probes. That is a change of the query, not an index.",
            "Parallel Index Only Scan of the whole unique index, 1,000,605 entries, 357 to 533 ms.",
            "P0-19, part 3: replaced by a walk of the index in the product."),
        Entry(
            """SELECT c."Id", c."ActorId", c."BlobHashes", c."CreatedAt", c."Dependencies", c."Disposition", c."EntityId", c."EntityType", c."Hlc", c."IsStub", c."Operation", c."OriginIncarnation", c."OriginSiteId", c."Payload", c."PurgeRoot", c."PurgeScope", c."PurgedRevision", c."RemovalVersion", c."RevisionGraph", c."Sequence", c."StoredAt", c."StoredRunTime" FROM "Change" AS c WHERE c."PurgeScope" LIKE @p""",
            "Change", ["PurgeScope"],
            "The change log by a purge's scope (ChangesInScope), in every purge, is a substring match on JSON text. No ordinary index serves "
                + "LIKE '%...%'. It needs a table of each change's scope members, or a trigram index, which is an extension and raw SQL.",
            "Parallel Seq Scan of 1,000,605 rows, 238 to 245 ms.",
            "Phase 1B (deletion and retention)."),
        Entry(
            """SELECT m."Id", m."AuthorId", m."Citations", m."Content", m."ConversationId", m."CreatedAt", m."Hlc", m."InReplyToId", m."IsRedacted", m."ModelProfileId", m."OriginIncarnation", m."OriginSequence", m."OriginSiteId", m."Outcome", m."PromptSources", m."Role" FROM "Message" AS m""",
            "Message", [],
            "Every purge reads every message to find those that cite or draw on the entity (ApplyContext.MessagesNaming): the sources are "
                + "members of JSON columns, filtered in memory. It needs a table of citations, not an index.",
            "Seq Scan of 123,000 rows, 31 to 44 ms.",
            "Phase 2 (the assistant)."),
        Entry(
            """SELECT b."ChangeId", b."BufferedRunTime", b."MissingDependencies", b."OriginIncarnation", b."OriginSiteId", b."Reason", b."ReceivedAt", b."Sequence" FROM "BufferedChange" AS b""",
            "BufferedChange", [],
            "The whole buffer is judged again at every puller handshake (Receiver.JudgeBufferAgain, T-4), and read whole by a batch's "
                + "re-judging of skew and by the release of waiting changes, which filter it in memory.",
            "Seq Scan; the buffer was empty at the volume (it is measured on its own in P0-19, part 3, item 3).",
            "P0-19, part 3: the buffer read by stream, reason and waiting identifier, ruled for this package."),
        Entry(
            """SELECT a."Id", a."Action", a."ActorId", a."Class", a."CreatedAt", a."Details", a."Hlc", a."OriginIncarnation", a."OriginSequence", a."OriginSiteId", a."SiteId", a."TargetId", a."TargetType" FROM "AuditEvent" AS a WHERE a."Class" = @p""",
            "AuditEvent", ["Class"],
            "Activity audit retention reads every activity event, about half the table. An index on the class serves it, and was tried at "
                + "130,000 events: PostgreSQL uses it and the read is slower. It needs a query of only the events past the period.",
            "Seq Scan reading 61,500 of 130,380 rows, 28 ms; then one read of receipts for each event.",
            "Phase 1B (deletion and retention)."),
        Entry(
            """SELECT p."Id", p."ParentPageId" AS "Parent", p."IsDisplaced" AS "Displaced", p."IsDeleted" AS "Deleted", p."IsDeleteConflicted" AS "Conflicted" FROM "Page" AS p""",
            "Page", [],
            "Each retention step reads every page's stored projection (PagesProjected) to find what it may purge.",
            "Seq Scan of 116,850 rows, 57 ms.",
            "Phase 1B (deletion and retention)."),
        Entry(
            """SELECT d."Id", d."IsDeleted" AS "Deleted", d."IsDeleteConflicted" AS "Conflicted" FROM "Document" AS d""",
            "Document", [],
            "Each retention step reads every document's stored projection (DocumentsProjected) to find what it may purge.",
            "Seq Scan of 24,600 rows; not timed alone (the read of the whole rows took 12 ms).",
            "Phase 1B (deletion and retention)."),
        Entry(
            """SELECT p."Id", p."Key", p."IsDeleted" AS "Deleted", p."HasUnseenContent" AS "Unseen" FROM "Project" AS p""",
            "Project", [],
            "A write that creates a project or changes a project's key allocates the keys again from the earliest change (P-3), over every "
                + "project's stored projection (ProjectsProjected).",
            "Seq Scan of 6,150 rows; not timed alone (the read of the whole rows took 6 ms).",
            "Operations, with P-3."),
        Entry(
            """SELECT p."Id", p."Deletes", p."FieldHlcs", p."IsDeleteConflicted", p."IsDeleted", p."IsDisplaced", p."OriginIncarnation", p."OriginSequence", p."OriginSiteId", p."ParentPageId", p."Position", p."ProjectId", p."ProjectIdOriginIncarnation", p."ProjectIdOriginSequence", p."ProjectIdOriginSiteId", p."RequestedParentId", p."RestoreHlc", p."Title", p."UpdatedHlc" FROM "Page" AS p""",
            "Page", [],
            Reprojection("every page"),
            "Seq Scan of 116,850 rows, 59 ms.",
            "Operations."),
        Entry(
            """SELECT d."Id", d."Deletes", d."FieldHlcs", d."FolderPath", d."IsDeleteConflicted", d."IsDeleted", d."OriginIncarnation", d."OriginSequence", d."OriginSiteId", d."ProjectId", d."ProjectIdOriginIncarnation", d."ProjectIdOriginSequence", d."ProjectIdOriginSiteId", d."RestoreHlc", d."Title", d."UpdatedHlc" FROM "Document" AS d""",
            "Document", [],
            Reprojection("every document"),
            "Seq Scan of 24,600 rows, 12 ms.",
            "Operations."),
        Entry(
            """SELECT p."Id", p."Deletes", p."Description", p."FieldHlcs", p."HasUnseenContent", p."IsArchived", p."IsDeleted", p."Key", p."Name", p."OriginIncarnation", p."OriginSequence", p."OriginSiteId", p."RequestedKey", p."RestoreHlc", p."UpdatedHlc", p."Visibility" FROM "Project" AS p""",
            "Project", [],
            Reprojection("every project"),
            "Seq Scan of 6,150 rows, 6 ms.",
            "Operations."),
        Entry(
            """SELECT p."Id", p."AuthorId", p."CreatedAt", p."Hlc", p."IsStub", p."Markdown", p."MergedFromRevisionIds", p."OriginIncarnation", p."OriginSequence", p."OriginSiteId", p."PageId", p."ParentRevisionId" FROM "PageRevision" AS p""",
            "PageRevision", [],
            Reprojection("every page revision"),
            "Seq Scan of 467,400 rows, 144 ms.",
            "Operations."),
        Entry(
            """SELECT d."Id", d."BlobHash", d."CreatedAt", d."DocumentId", d."FileName", d."Hlc", d."IsStub", d."MediaType", d."MergedFromVersionIds", d."OriginIncarnation", d."OriginSequence", d."OriginSiteId", d."ParentVersionId", d."SizeBytes", d."UploaderId" FROM "DocumentVersion" AS d""",
            "DocumentVersion", [],
            Reprojection("every document version"),
            "Seq Scan of 49,200 rows, 11 ms.",
            "Operations."),
        Entry(
            """SELECT a."Id", a."BlobHash", a."DeletedCreatedAt", a."DeletedHlc", a."DeletedOriginIncarnation", a."DeletedOriginSequence", a."DeletedOriginSiteId", a."FileName", a."MediaType", a."OriginIncarnation", a."OriginSequence", a."OriginSiteId", a."PageId", a."RestoreHlc" FROM "Attachment" AS a""",
            "Attachment", [],
            Reprojection("every attachment"),
            "Seq Scan of 30,750 rows, 7 ms.",
            "Operations."),
        Entry(
            """SELECT p."EntityId", p."ActorId", p."EntityType", p."ExpungeActorId", p."ExpungeHlc", p."ExpungeReason", p."Expunged", p."OriginIncarnation", p."OriginSequence", p."OriginSiteId", p."PurgedHlc", p."Reason", p."StubHlc", p."StubMergedFrom", p."StubOriginIncarnation", p."StubOriginSequence", p."StubOriginSiteId", p."StubOwner", p."StubParent" FROM "PurgedEntity" AS p""",
            "PurgedEntity", [],
            "Re-projection and retention read the whole purge set; a query by the entities asked about would not.",
            "Seq Scan of 6,150 rows, 3 ms.",
            "Phase 1B (deletion and retention)."),
        Entry(
            """SELECT d."Id", d."ChunkerVersion", d."ConfigId", d."CreatedAt", d."ExtractorVersion", d."Hlc", d."OriginIncarnation", d."OriginSequence", d."OriginSiteId", d."OutputHash", d."PublishedBySiteId", d."Source", d."SourceRoot" FROM "DerivationGeneration" AS d""",
            "DerivationGeneration", [],
            Reprojection("every generation, for the projections of derived data (P-8, G-5)"),
            "Seq Scan; the table was empty at the volume.",
            "Phase 2 (derived data)."),
        Entry(
            """SELECT p."ProjectId", p."DefaultProfileId", p."FieldHlcs", p."IsRestricted", p."OriginHlc", p."OriginIncarnation", p."OriginSequence", p."OriginSiteId", p."UpdatedHlc" FROM "ProjectModelPolicy" AS p""",
            "ProjectModelPolicy", [],
            Reprojection("every project's model policy"),
            "Seq Scan; the table was empty at the volume.",
            "Phase 2 (derived data)."),
        Entry(
            """SELECT p."Id", p."IsAllowed", p."OriginHlc", p."OriginIncarnation", p."OriginSequence", p."OriginSiteId", p."ProfileId", p."ProjectId", p."UpdatedHlc" FROM "ProjectModelPolicyEntry" AS p""",
            "ProjectModelPolicyEntry", [],
            Reprojection("every entry of every project's model policy"),
            "Seq Scan; the table was empty at the volume.",
            "Phase 2 (derived data)."),
        Entry(
            """SELECT g."GenerationId", g."ChunksPresent", g."DerivedHash", g."HeldSinceRunTime", g."InactiveSince", g."InactiveSinceRunTime", g."OutputDiffered", g."PeerLacksChunks", g."Source" FROM "GenerationStore" AS g""",
            "GenerationStore", [],
            "A change of an embedding space's role at this site, and a seed load, note every source, and read every generation's store "
                + "record to do so (DerivedActivity). A query by the generations of the space would not.",
            "Seq Scan; the table was empty at the volume.",
            "Phase 2 (derived data)."),
        Entry(
            """DELETE FROM "DueEmbedding" AS d""",
            "DueEmbedding", [],
            "The embedding reconciler replaces the whole list of what is due, with a delete of every row. A difference of the list would not.",
            "Seq Scan; the table was empty at the volume.",
            "Phase 2 (derived data)."),
    ];

    private static KnownScan Entry(string shape, string table, string[] columns, string reason, string cost, string owner) =>
        new(shape.Trim(), table, columns.ToHashSet(StringComparer.Ordinal), reason, cost, owner);

    private static string Reprojection(string what) =>
        $"Re-projection (a seed load, a release that changes the rule version) reads {what}. It reads everything by its nature; "
            + "only moving it outside the counter would take it from there, which changes the exclusion as built (decision 56) "
            + "and is decided after phase 0.";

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

    /// <summary>
    /// The known scan, if any, of <paramref name="table"/> with a condition on <paramref name="columns"/> in the
    /// statement of shape <paramref name="shape"/>: the same scan in any other statement is not known.
    /// </summary>
    public static KnownScan? Known(string shape, string table, IReadOnlySet<string> columns) =>
        KnownScans.FirstOrDefault(k => k.Shape == shape && k.Table == table && k.Columns.SetEquals(columns));

    private static async Task<IReadOnlyList<string>> Check(string shape, string text, NpgsqlConnection session, IReadOnlyDictionary<string, string> leading)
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
            return [$"could not be planned ({e.SqlState}: {e.MessageText}): {shape}"];
        }

        return
        [
            .. Unserved(plan, leading)
                .Where(s => Known(shape, s.Table, s.Columns) is null)
                .Select(s => $"\"{s.Table}\" is read by a {s.Node}{(s.Columns.Count == 0 ? " of the whole table" : $" on {string.Join(", ", s.Columns.Order(StringComparer.Ordinal))}")}, which no index serves, under the counter in: {shape}"),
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

/// <summary>A scan of a growing table under the counter that is known and left, in one statement, and why.</summary>
/// <param name="Shape">The whole shape of the statement that makes it: its text with every parameter named alike.</param>
/// <param name="Table">The table.</param>
/// <param name="Columns">The columns of the scan's condition; none when the table or its index is read whole.</param>
/// <param name="Reason">Why no index of the model removes it, and what would.</param>
/// <param name="Cost">Its plan and time at the volume of the report of P0-19, part 3.</param>
/// <param name="Owner">The phase that owns removing it.</param>
public sealed record KnownScan(string Shape, string Table, IReadOnlySet<string> Columns, string Reason, string Cost, string Owner);

/// <summary>A scan of a growing table that no index serves: the table, the columns of its condition, and the node.</summary>
public sealed record UnservedScan(string Table, IReadOnlySet<string> Columns, string Node);
