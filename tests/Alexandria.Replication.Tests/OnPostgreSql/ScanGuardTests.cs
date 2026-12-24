using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Npgsql;

namespace Alexandria.Replication.Tests.OnPostgreSql;

// P0-19, part 3: the guard on scans under the counter (ScanGuard), on the server. In a run on PostgreSQL every
// database's release plans each statement a writer sent under the counter and fails when one reads a growing
// table that no index serves, unless the scan is known and left. This test shows the guard depends on the model's
// indexes and on nothing else: over a life of two sites that reaches the product's writers, each index of the
// model is dropped in a transaction that is rolled back, and the statements recorded under the counter are
// planned again. An index that some statement under the counter needs is one whose absence the guard reports;
// the others are named below with what they serve instead. It is not a test of time: a plan is asked for, and
// nothing is timed.
public sealed class ScanGuardTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The indexes of the model that statements sent under the counter need, each by its table.</summary>
    public static readonly IReadOnlyDictionary<string, string> NeededUnderTheCounter = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["IX_Attachment_PageId"] = "Attachment",
        ["IX_AuditEvent_Action"] = "AuditEvent",
        ["IX_BufferedChange_OriginSiteId_OriginIncarnation_Sequence"] = "BufferedChange",
        ["IX_BufferedDependency_Dependency"] = "BufferedDependency",
        ["IX_Change_EntityType"] = "Change",
        ["IX_Change_OriginSiteId_OriginIncarnation_Sequence"] = "Change",
        ["IX_Chunk_GenerationId"] = "Chunk",
        ["IX_Conversation_OwnerId"] = "Conversation",
        ["IX_DerivationGeneration_Source"] = "DerivationGeneration",
        ["IX_DerivationGeneration_SourceRoot"] = "DerivationGeneration",
        ["IX_DocumentVersion_DocumentId"] = "DocumentVersion",
        ["IX_Document_ProjectId"] = "Document",
        ["IX_Embedding_GenerationId"] = "Embedding",
        ["IX_LabelAssignment_Target"] = "LabelAssignment",
        ["IX_LocalCredential_SignInName"] = "LocalCredential",
        ["IX_Message_ConversationId"] = "Message",
        ["IX_PageRevision_PageId"] = "PageRevision",
        ["IX_Page_ProjectId"] = "Page",
        ["IX_ProjectMembership_ProjectId"] = "ProjectMembership",
        ["IX_ProjectModelPolicyEntry_ProjectId"] = "ProjectModelPolicyEntry",
        ["IX_RowRemoval_Row"] = "RowRemoval",
    };

    /// <summary>The indexes of the model that no statement under the counter needs, and why each is there.</summary>
    /// <remarks>
    /// Those the schema of the slice declares for readers that later packages write (P1A-1): an entry moves to
    /// the list above with the first statement under the counter that needs it. P0-19, part 3 removed one that
    /// nothing was to read, IX_GenerationStore_Source: no statement of the whole suite, on either database, read
    /// the store records of generations by their source, and every write of the table kept it up to date.
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, string> NotNeededUnderTheCounter = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["IX_BlobPin_BlobHash"] = "What pins a blob, which the collector of blobs asks before it removes one (K-5). No package writes a pin yet.",
        ["IX_Job_Status_RunAfterRunTime"] = "The next job that is due, which the runner of jobs asks for. Nothing queues a job in the database yet.",
        ["IX_Receipt_Kind_AuditClass_StoredAt"] = "The activity events past their period, without the administrative ones (K-3), by their receipts. Retention still reads the receipts by their kind alone, which the table's key serves too.",
        ["IX_Session_PrincipalId"] = "The sessions of one principal, to end them all. Nothing opens a session yet.",
        ["IX_Session_SecretHash"] = "The session of a request, by the hash of its secret, and that no two have one. Nothing opens a session yet.",
    };

    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task Each_index_a_statement_under_the_counter_needs_is_one_whose_absence_the_guard_reports()
    {
        var databases = new Recording(TestDatabases.PostgreSql);
        var (a, b, admin) = await DirectSite.CreatePair(configure: e => e with { MinimumAge = TimeSpan.Zero }, databases: databases);
        await using var _ = a;
        await using var __ = b;
        await Life(a, b, admin);

        var statements = databases.Made.SelectMany(d => d.StatementsUnderTheCounter).Distinct(StringComparer.Ordinal).ToList();
        Assert.True(statements.Count > 50, $"only {statements.Count} statements were recorded under the counter");

        var connection = new NpgsqlConnectionStringBuilder(a.ConnectionString) { Pooling = false }.ConnectionString;
        await using var session = new NpgsqlConnection(connection);
        await session.OpenAsync(Cancel);

        // As the model stands, nothing is reported: the release of each database checks the same.
        Assert.Empty(await ScanGuard.Offences(statements, session, cached: false));

        var needed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (index, table) in await Indexes(session))
        {
            await using var transaction = await session.BeginTransactionAsync(Cancel);
            await using (var drop = new NpgsqlCommand($"DROP INDEX \"{index}\"", session, transaction))
            {
                await drop.ExecuteNonQueryAsync(Cancel);
            }

            var offences = await ScanGuard.Offences(statements, session, cached: false);
            await transaction.RollbackAsync(Cancel);
            if (offences.Count > 0)
            {
                Assert.All(offences, o => Assert.Contains($"\"{table}\"", o, StringComparison.Ordinal));
                needed[index] = table;
            }
        }

        var all = (await Indexes(session)).Select(i => i.Index).ToList();
        var found = string.Join(Environment.NewLine, all.Select(i => $"{i}: {(needed.TryGetValue(i, out var t) ? "needed under the counter, by " + t : "not needed under the counter")}"));
        Assert.True(
            NeededUnderTheCounter.OrderBy(i => i.Key, StringComparer.Ordinal).SequenceEqual(needed.OrderBy(i => i.Key, StringComparer.Ordinal)),
            "The indexes that statements under the counter need are not the ones this test names:" + Environment.NewLine + found);
        Assert.Equal(all.Order(StringComparer.Ordinal), NeededUnderTheCounter.Keys.Concat(NotNeededUnderTheCounter.Keys).Order(StringComparer.Ordinal));
    }

    // A statement that reads a growing table's index whole beneath a limit, but under a sort, an aggregate or a
    // join that reads all of its input before the limit applies, is reported: the limit does not bound the read.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_whole_index_read_beneath_a_limit_that_does_not_bound_it_is_reported()
    {
        await using var database = await TestDatabases.PostgreSql.Create();
        await new EfSiteStore(ProductSite.SettingsOf(database)).CreateSchema(Cancel);
        await using var session = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ConnectionString);
        await session.OpenAsync(Cancel);

        Assert.NotEmpty(await ScanGuard.Offences(
            ["SELECT c.\"EntityType\" FROM \"Change\" AS c GROUP BY c.\"EntityType\" ORDER BY count(*) DESC LIMIT 1"], session, cached: false));
        Assert.NotEmpty(await ScanGuard.Offences(
            ["SELECT ch.\"GenerationId\" FROM \"Chunk\" AS ch WHERE ch.\"GenerationId\" IN (SELECT e.\"GenerationId\" FROM \"Embedding\" AS e) LIMIT 1"], session, cached: false));
    }

    // A new statement that reads a growing table whole fails until it is given a reason of its own: a known scan
    // lets through only the statement it was given for, not every statement that reads the same table the same way.
    [Fact(Skip = TestDatabases.PostgreSqlSkipReason, SkipUnless = nameof(TestDatabases.PostgreSqlConfigured), SkipType = typeof(TestDatabases))]
    public async Task A_new_whole_read_does_not_hide_behind_another_statements_known_scan()
    {
        await using var database = await TestDatabases.PostgreSql.Create();
        await new EfSiteStore(ProductSite.SettingsOf(database)).CreateSchema(Cancel);
        await using var session = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ConnectionString);
        await session.OpenAsync(Cancel);

        var letThrough = new List<string>();
        foreach (var statement in new[]
        {
            "SELECT r.\"Id\" FROM \"PageRevision\" AS r ORDER BY r.\"CreatedAt\" DESC LIMIT 1",
            "SELECT count(*) FROM \"Message\" AS m",
            "SELECT c.\"Id\" FROM \"Change\" AS c WHERE c.\"PurgeScope\" <> ''",
        })
        {
            if ((await ScanGuard.Offences([statement], session, cached: false)).Count == 0)
            {
                letThrough.Add(statement);
            }
        }

        Assert.True(letThrough.Count == 0, "let through: " + string.Join(" | ", letThrough));
    }

    /// <summary>
    /// A life that reaches the writers whose reads use an index: content and its revisions, versions and
    /// attachments; a conversation and its messages; audit events; labels; a sign-in name; a generation; pulls both
    /// ways; a delete that retention purges, and an expunge; pruning, collection and the reconciler.
    /// </summary>
    private static async Task Life(DirectSite a, DirectSite b, EntityRef admin)
    {
        var configuration = (await a.Site.CreateChunkingConfiguration(admin, new ChunkingSettingsRequest("words", 200, 400, 20), Cancel)).AssertCommitted();
        (await a.Site.SetGlobalSetting(admin, "ActiveChunkingConfigurationId", configuration.Id.ToString(), Cancel)).AssertCommitted();
        var project = (await a.Site.CreateProject(admin, "life", "Life", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var second = (await a.Site.AddRevision(admin, page, revision.Id, ValueSet<EntityId>.Empty, "Second", null, Cancel)).AssertCommitted();
        (await a.Site.AddAttachment(admin, page.Id, "a.txt", ProductSlice.FileOf("attached"), Cancel)).AssertCommitted();
        var (other, otherRevision) = (await a.Site.CreatePage(admin, project.Id, "Other", "Other text", page.Id, null, Cancel)).AssertCommitted();
        var (document, version) = (await a.Site.CreateDocument(admin, project.Id, "Doc", "d.md", ProductSlice.FileOf("content"), "/docs", null, Cancel)).AssertCommitted();
        (await a.Site.AddVersion(admin, document, version.Id, ValueSet<EntityId>.Empty, "d.md", ProductSlice.FileOf("content 2"), null, cancellationToken: Cancel)).AssertCommitted();
        (await a.Site.CreateLabel(admin, "label", Cancel)).AssertCommitted();
        var user = (await a.Site.CreatePrincipal(admin, new PrincipalRequest(PrincipalKind.User, "User"), Cancel)).AssertCommitted();
        (await a.Site.SetCredential(admin, user.Id, new CredentialEdit(null, null, null, null, new("user")), Cancel)).AssertCommitted();
        var conversation = (await a.Site.CreateConversation(admin, ConversationKind.General, "Talk", null, Cancel)).AssertCommitted();
        (await a.Site.AddMessage(admin, new MessageRequest(conversation.Id, MessageRole.User, "Hello"), Cancel)).AssertCommitted();
        (await a.Site.WriteAuditEvent(admin, AuditClass.Activity, "page.viewed", page, Cancel)).AssertCommitted();
        (await a.Site.PublishGeneration(a.Jobs!.Value, second, page, 1, 1, configuration.Id, ["one", "two"], Cancel)).AssertCommitted();

        await b.PullFrom(a);
        (await b.Site.AddRevision(admin, page, second.Id, ValueSet<EntityId>.Empty, "Third at B", null, Cancel)).AssertCommitted();
        await a.PullFrom(b);
        (await a.Site.Delete(admin, other, Cancel)).AssertCommitted();
        (await a.Site.Expunge(admin, [document], "life", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        await a.PullFrom(b);
        await b.PullFrom(a);
        foreach (var site in new[] { a, b })
        {
            await site.Site.RunRetention(Cancel);
            await site.Site.PruneChangeLog(Cancel);
            await site.Site.CollectChunks(Cancel);
            await site.Site.ReconcileEmbeddings(Cancel);
        }

        // A change that reaches B before what it depends on waits in the buffer, and the pull that brings the
        // page releases it through the index of what buffered changes wait for.
        var (late, lateRevision) = (await a.Site.CreatePage(admin, project.Id, "Late", "Late text", null, null, Cancel)).AssertCommitted();
        var waiting = await a.Site.AddRevision(admin, late, lateRevision.Id, ValueSet<EntityId>.Empty, "Late, second", null, Cancel);
        waiting.AssertCommitted();
        var ids = waiting.Changes.Select(c => c.Id).ToHashSet();
        foreach (var change in (await a.Read(r => r.Changes(Cancel))).Where(c => ids.Contains(c.Id)))
        {
            var delivered = await b.Site.ReceiveOutOfStream(change.ToEnvelope(), Cancel);
            Assert.NotNull(Assert.Single(delivered.Received).Buffered);
        }

        await b.PullFrom(a);

        // A project deleted and then expunged, with a document and a member: its content's liveness, then its purge.
        var gone = (await a.Site.CreateProject(admin, "gone", "Gone", Cancel)).AssertCommitted();
        (await a.Site.CreateDocument(admin, gone.Id, "Gone doc", "g.md", ProductSlice.FileOf("content"), "/docs", null, Cancel)).AssertCommitted();
        (await a.Site.SetMember(admin, new MemberRequest.ProjectMember(gone.Id, admin.Id, ProjectRole.Editor), Cancel)).AssertCommitted();
        (await a.Site.Delete(admin, gone, Cancel)).AssertCommitted();
        (await a.Site.Expunge(admin, [gone], "life", Cancel)).AssertCommitted();

        // The first revision of the page retention purged, its changes pruned since: the expunge finds no row and no
        // change, and builds its stub from the record of the row's removal.
        (await a.Site.Expunge(admin, [otherRevision], "life", Cancel)).AssertCommitted();

        // Every conversation the administrator owns, expunged by request.
        (await a.Site.ExpungeConversationsOf(admin, new ConversationRequest(admin.Id), "life", Cancel)).AssertCommitted();
        await b.PullFrom(a);
    }

    /// <summary>The model's indexes other than keys, by name, with their tables.</summary>
    private static async Task<IReadOnlyList<(string Index, string Table)>> Indexes(NpgsqlConnection session)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT i.indexname, i.tablename FROM pg_indexes i
            WHERE i.schemaname = 'public'
              AND NOT EXISTS (SELECT 1 FROM pg_constraint c WHERE c.conname = i.indexname AND c.contype = 'p')
            ORDER BY i.indexname
            """,
            session);
        await using var reader = await command.ExecuteReaderAsync(Cancel);
        var found = new List<(string, string)>();
        while (await reader.ReadAsync(Cancel))
        {
            found.Add((reader.GetString(0), reader.GetString(1)));
        }

        return found;
    }

    /// <summary>The run's provider, keeping every database it makes for the test, so that what each recorded can be read.</summary>
    private sealed class Recording(ISiteDatabaseProvider inner) : ISiteDatabaseProvider
    {
        private readonly List<SiteDatabase> _made = [];

        public IReadOnlyList<SiteDatabase> Made
        {
            get
            {
                lock (_made)
                {
                    return [.. _made];
                }
            }
        }

        public string Name => inner.Name;

        public bool RunsWritersConcurrently => inner.RunsWritersConcurrently;

        public async Task<SiteDatabase> Create() => Keep(await inner.Create());

        public Task<DatabaseSnapshot> Snapshot(SiteDatabase database) => inner.Snapshot(database);

        public async Task<SiteDatabase> Restore(DatabaseSnapshot snapshot) => Keep(await inner.Restore(snapshot));

        public Task<string?> DescribeSessions(IReadOnlyCollection<int> sessions) => inner.DescribeSessions(sessions);

        private SiteDatabase Keep(SiteDatabase database)
        {
            lock (_made)
            {
                _made.Add(database);
            }

            return database;
        }
    }
}
