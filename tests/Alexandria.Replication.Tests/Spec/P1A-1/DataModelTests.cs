using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// The model against the data model: data-model.md is read as it is checked in and compared with what EF
// Core maps, both ways, so that neither can gain a table or a field without the other. What the document
// has and the slice does not is listed below, from "Where the slice ends" of P1A-1-decisions.md; a line of
// the list that is no longer true fails, so the package that adds the table takes the line away.
public sealed class DataModelTests
{
    private static readonly string[] TablesOutOfTheSlice =
    [
        "GroupMembership", "UserProfile", "PersonalAccessToken", "SiteSetting", "RenderedArtifact", "InferenceHost", "UsageRecord",

        // Not a table of the core model on either provider (decision 110).
        "FullTextEntry",

        // A list on its message and not a table ("Assistant", Citation).
        "Citation",
    ];

    private static readonly string[] FieldsOutOfTheSlice =
    [
        "Site.PublicAddress",
        "ReplicationPeer.ReplicationUrl", "ReplicationPeer.IssuerAndSubject", "ReplicationPeer.PinnedThumbprints",
        "Embedding.Dimensions", "EmbeddingSpace.ModelName",
        "Conversation.LastModelProfileId", "Conversation.ReviewOptIn",
        "Message.TokenUsage", "Message.Taint",
        "ModelProfile.ContextPerSlot", "ModelProfile.KvCacheType", "ModelProfile.Parameters", "ModelProfile.HasSystemRole",
    ];

    private static readonly string[] Coordinates = ["OriginSiteId", "OriginIncarnation", "OriginSequence"];

    // "Other coordinates kept on a row (ProjectIdOrigin, a purge's stub) are columns of their own, one for each part."
    private static readonly Dictionary<string, string[]> FieldsOfSeveralColumns = new(StringComparer.Ordinal)
    {
        ["Page.ProjectIdOrigin"] = ["ProjectIdOriginSiteId", "ProjectIdOriginIncarnation", "ProjectIdOriginSequence"],
        ["Document.ProjectIdOrigin"] = ["ProjectIdOriginSiteId", "ProjectIdOriginIncarnation", "ProjectIdOriginSequence"],
        ["Attachment.DeletedOrigin"] = ["DeletedOriginSiteId", "DeletedOriginIncarnation", "DeletedOriginSequence"],
        ["PurgedEntity.Stub"] =
            ["StubOwner", "StubParent", "StubMergedFrom", "StubHlc", "StubOriginSiteId", "StubOriginIncarnation", "StubOriginSequence"],
    };

    // Of the rows two creations can meet on, those that keep no OriginHlc: a generation and a vector keep the HLC
    // as their own Hlc, a chunk comes and goes with its generation, and a purge set holds a purge whichever came first.
    private static readonly string[] WithoutOriginHlc = ["DerivationGeneration", "Embedding", "Chunk", "PurgedEntity"];

    // "RejectedChange: the change's coordinates", which the row gives in words and not as fields.
    private static readonly string[] RejectedChangeCoordinates = ["OriginSiteId", "OriginIncarnation", "Sequence"];

    [SubjectFact(Subjects.DataModel, "N-3", "R-7", "107", "108", "109", "110", "114", "115", "122", ProductOnly = true)]
    public void Every_table_and_field_of_the_document_that_the_slice_needs_is_in_the_model_and_nothing_else_is()
    {
        var document = DataModelDocument.Load();
        var model = SiteModel.Describe().ToDictionary(t => t.Name, StringComparer.Ordinal);
        var differences = new List<string>();
        differences.AddRange(document.Fields.Keys.Except(TablesOutOfTheSlice).Except(model.Keys).Select(t => $"table {t}: in the document, not in the model"));
        differences.AddRange(model.Keys.Except(document.Fields.Keys).Select(t => $"table {t}: in the model, not in the document"));
        foreach (var (name, table) in model.Where(t => document.Fields.ContainsKey(t.Key)))
        {
            var expected = document.Fields[name]
                .Where(f => !FieldsOutOfTheSlice.Contains($"{name}.{f}"))
                .SelectMany(f => FieldsOfSeveralColumns.GetValueOrDefault($"{name}.{f}", [f]))
                .Concat(name == "RejectedChange" ? RejectedChangeCoordinates : [])
                .Concat(table.IsReplicated ? Coordinates : [])
                .ToHashSet(StringComparer.Ordinal);
            var held = table.Columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);

            // "A row that two creations can meet on (N-2) also has OriginHlc", which no row of the document repeats;
            // "a generation and a vector keep theirs as Hlc", and a chunk is its generation's.
            if (table is { IsReplicated: true } && table.Identity != RowIdentity.Random && !WithoutOriginHlc.Contains(name))
            {
                expected.Add("OriginHlc");
            }

            differences.AddRange(expected.Except(held).Select(f => $"{name}.{f}: in the document, not in the model"));
            differences.AddRange(held.Except(expected).Select(f => $"{name}.{f}: in the model, not in the document"));
        }

        Assert.True(
            differences.Count == 0,
            $"The model is not the document:{Environment.NewLine}{string.Join(Environment.NewLine, differences.Order(StringComparer.Ordinal))}");
    }

    [SubjectFact(Subjects.DataModelHeld, "110", "115", ProductOnly = true)]
    public void What_is_listed_as_out_of_the_slice_is_in_the_document_and_not_in_the_model()
    {
        var document = DataModelDocument.Load();
        var model = SiteModel.Describe();
        var tables = TablesOutOfTheSlice.Where(t => !document.Fields.ContainsKey(t) || model.Any(m => m.Name == t)).ToList();
        var fields = FieldsOutOfTheSlice.Where(f => f.Split('.') is not [var table, var field]
            || !document.Fields[table].Contains(field)
            || model.Any(m => m.Name == table && m.Columns.Any(c => c.Name == field))).ToList();
        Assert.Empty(tables);
        Assert.Empty(fields);
    }

    [SubjectFact(Subjects.DataModel, "R-7", "107", "110", "114", "115", "122", ProductOnly = true)]
    public void Each_table_is_replicated_or_site_local_as_the_document_says_and_the_change_log_is_neither()
    {
        var document = DataModelDocument.Load();
        var model = SiteModel.Describe();
        Assert.Equal(
            document.Replicated.Except(TablesOutOfTheSlice).Order(StringComparer.Ordinal),
            model.Where(t => t.IsReplicated).Select(t => t.Name).Order(StringComparer.Ordinal));

        // The document's column names the full-text index in words and not by its table.
        Assert.Equal(
            document.SiteLocal.Except(TablesOutOfTheSlice).Where(t => t != "full-text index").Append("Change").Order(StringComparer.Ordinal),
            model.Where(t => !t.IsReplicated).Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("Change", document.Replicated.Concat(document.SiteLocal));
    }

    // N-1: a UUID v7 made at the origin; N-2: an identifier derived from what the row is or relates, or the
    // row keyed by what it belongs to. The slice adds no replicated table, so these are phase 0's.
    [SubjectFact(Subjects.DataModelHeld, "N-1", "N-2", ProductOnly = true)]
    public void Each_replicated_row_is_identified_as_the_document_says()
    {
        var expected = new Dictionary<RowIdentity, string[]>
        {
            [RowIdentity.Random] =
                ["Attachment", "AuditEvent", "Conversation", "Document", "DocumentVersion", "Message", "ModelProfile", "Page", "PageRevision", "Project"],
            [RowIdentity.Derived] =
            [
                "Chunk", "ChunkingConfiguration", "DerivationGeneration", "Embedding", "EmbeddingSpace", "GlobalSetting", "Label", "LabelAssignment",
                "LocalGroupMembership", "ModelProfileAccessEntry", "Principal", "ProjectMembership", "ProjectModelPolicyEntry", "RoleAssignment",
            ],
            [RowIdentity.KeyedByOwner] = ["LocalCredential", "ModelProfileAccess", "ProjectModelPolicy", "PurgedEntity", "Site"],
        };
        var model = SiteModel.Describe().Where(t => t.IsReplicated).ToList();
        foreach (var (identity, tables) in expected)
        {
            Assert.Equal(tables, model.Where(t => t.Identity == identity).Select(t => t.Name).Order(StringComparer.Ordinal));
        }
    }

    [SubjectTheory(Subjects.DataModel, "K-1", "K-5", "107", "110", "114", "115", "122", ProductOnly = true)]
    [InlineData("Session", "Id")]
    [InlineData("LocalLoginState", "PrincipalId")]
    [InlineData("Blob", "Hash")]
    [InlineData("BlobPin", "OwnerKind", "OwnerId", "BlobHash")]
    [InlineData("Job", "Id")]
    [InlineData("BackupRecord", "Id")]
    [InlineData("IngestionState", "Source")]
    [InlineData("IndexChange", "Sequence")]
    [InlineData("IndexCursor", "Consumer")]
    [InlineData("ChangeLogStart", "OriginSiteId", "OriginIncarnation")]
    public void Each_new_table_has_the_key_the_document_gives_it(string table, params string[] key)
    {
        foreach (var model in BothModels())
        {
            var entity = Table(model, table);
            Assert.Equal(key.Order(StringComparer.Ordinal), entity.FindPrimaryKey()!.Properties.Select(p => Column(entity, p)).Order(StringComparer.Ordinal));
        }
    }

    [SubjectTheory(Subjects.DataModel, "P-10", "K-5", "107", "108", "114", "115", ProductOnly = true)]
    [InlineData("Session", true, "SecretHash")]
    [InlineData("Session", false, "PrincipalId")]
    [InlineData("LocalCredential", false, "SignInName")]
    [InlineData("BlobPin", false, "BlobHash")]
    [InlineData("Job", false, "Status", "RunAfterRunTime")]
    [InlineData("Receipt", false, "Kind", "AuditClass", "StoredAt")]
    public void Each_index_the_decisions_ask_for_is_there_and_is_unique_only_where_they_say(string table, bool unique, params string[] columns)
    {
        foreach (var model in BothModels())
        {
            var entity = Table(model, table);
            var index = Assert.Single(entity.GetIndexes(), i => i.Properties.Select(p => Column(entity, (IProperty)p)).SequenceEqual(columns));
            Assert.Equal(unique, index.IsUnique);
        }
    }

    [SubjectTheory(Subjects.DataModel, "K-1", "R-6", "108", "109", "114", "115", "121", "122", ProductOnly = true)]
    [InlineData("LocalCredential", "SignInName", true)]
    [InlineData("DocumentVersion", "Comment", true)]
    [InlineData("PageRevision", "Summary", true)]
    [InlineData("Attachment", "SizeBytes", false)]
    [InlineData("Receipt", "AuditClass", true)]
    [InlineData("SiteCounter", "NextIndexSequence", false)]
    [InlineData("SiteCounter", "WebInstanceId", true)]
    [InlineData("SiteState", "KeepSiteCredentials", false)]
    [InlineData("Chunk", "Heading", false)]
    [InlineData("Chunk", "Location", false)]
    [InlineData("Chunk", "TokenCount", false)]
    [InlineData("Blob", "CondemnedAt", true)]
    [InlineData("Blob", "CondemnedRunTime", true)]
    [InlineData("Blob", "SweepingAt", true)]
    [InlineData("BlobPin", "ExpiresAt", false)]
    [InlineData("BlobPin", "ExpiresRunTime", false)]
    [InlineData("Blob", "WithoutGrace", false)]
    [InlineData("BackupRecord", "Step", false)]
    [InlineData("BackupRecord", "StartedAt", false)]
    [InlineData("BackupRecord", "StartedRunTime", false)]
    [InlineData("BackupRecord", "LeaseExpiresRunTime", false)]
    [InlineData("BackupRecord", "CompletedAt", true)]
    [InlineData("BackupRecord", "Manifest", true)]
    [InlineData("LocalLoginState", "RequireReset", false)]
    [InlineData("LocalLoginState", "LockedUntil", true)]
    [InlineData("LocalLoginState", "LastLoginAt", true)]
    [InlineData("Job", "LeaseOwner", true)]
    [InlineData("Job", "LeaseExpiresRunTime", true)]
    [InlineData("Job", "FinishedAt", true)]
    [InlineData("Job", "Error", true)]
    [InlineData("IngestionState", "Error", true)]
    [InlineData("ChangeLogStart", "Sequence", false)]
    [InlineData("ChangeLogStart", "ChangeId", true)]
    [InlineData("SiteState", "LastReportedIncarnationsWithoutPeerRow", true)]
    public void Each_new_field_may_be_null_exactly_where_the_decisions_say(string table, string column, bool nullable)
    {
        foreach (var model in BothModels())
        {
            Assert.Equal(nullable, Property(model, table, column).IsNullable);
        }
    }

    // What a column of a fixed list may hold is what the document gives in words, stored as those words: a package
    // that finds a value missing may not add it, since the schema has one owner. The feed's kinds that come with
    // vector search may be there already.
    [SubjectTheory(Subjects.DataModel, "107", "110", "114", "115", ProductOnly = true)]
    [InlineData("Session", "Method", "LocalPassword")]
    [InlineData("Job", "Status", "Queued", "Running", "Succeeded", "Failed")]
    [InlineData("BlobPin", "OwnerKind", "Backup", "Prefetch", "Upload", "SeedExport")]
    [InlineData("BackupRecord", "Step", "Barrier", "Pinned", "Completed", "Failed")]
    [InlineData("IngestionState", "Extraction", "Pending", "Published", "NotExtracted", "Failed", "Quarantined")]
    [InlineData(
        "IndexChange", "Kind", "GenerationPublished", "SourceMoved", "SourceDeleted", "SourceUndeleted", "SourcePurged", "CurrentChanged",
        "ProjectDeleted", "ProjectUndeleted", "VisibilityChanged")]
    [InlineData("Receipt", "AuditClass", "Activity", "Administrative")]
    public void Each_new_column_of_a_fixed_list_holds_the_values_the_document_gives_as_words(string table, string column, params string[] values)
    {
        string[] ofVectorSearch = table == "IndexChange" ? ["EmbeddingsComplete", "EmbeddingsWithdrawn", "SpaceCutOver", "SpaceRetired"] : [];
        foreach (var model in BothModels())
        {
            var property = Property(model, table, column);
            var enumeration = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            Assert.True(enumeration.IsEnum, $"{table}.{column} is a {enumeration.Name}: its values are of a fixed list, which an enumeration holds it to.");
            var convert = property.GetTypeMapping().Converter?.ConvertToProvider;
            var stored = Enum.GetValuesAsUnderlyingType(enumeration).Cast<object>().Select(v => Enum.ToObject(enumeration, v)).Select(v => convert is null ? v : convert(v)).ToList();
            Assert.All(stored, v => Assert.True(v is string, $"{table}.{column} is stored as {v?.GetType().Name} and not as a word."));
            Assert.Equal(values.Order(StringComparer.Ordinal), stored.Cast<string>().Except(ofVectorSearch).Order(StringComparer.Ordinal));
        }
    }

    // A lease, a wait and an age are compared with the counter (K-2, K-5), so each is stored as the counter is.
    [SubjectTheory(Subjects.DataModel, "K-2", "K-5", "114", "116", ProductOnly = true)]
    [InlineData("Blob", "CondemnedRunTime")]
    [InlineData("BlobPin", "ExpiresRunTime")]
    [InlineData("Job", "LeaseExpiresRunTime")]
    [InlineData("Job", "RunAfterRunTime")]
    [InlineData("BackupRecord", "StartedRunTime")]
    [InlineData("BackupRecord", "LeaseExpiresRunTime")]
    public void Each_reading_of_the_running_time_is_stored_as_the_counter_is(string table, string column)
    {
        foreach (var model in BothModels())
        {
            Assert.Equal(Property(model, "SiteCounter", "RunTime").GetColumnType(), Property(model, table, column).GetColumnType());
        }
    }

    [SubjectFact(Subjects.DataModelHeld, "N-5", ProductOnly = true)]
    public void No_reference_between_rows_is_a_foreign_key()
    {
        foreach (var model in BothModels())
        {
            Assert.Empty(model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()).Where(k => !k.IsOwnership)
                .Select(k => $"{k.DeclaringEntityType.GetTableName()} to {k.PrincipalEntityType.GetTableName()}"));
        }
    }

    // "No array columns or other provider-only types in the core model; vectors and HLC maps are stored as binary or JSON."
    // The types are listed, so that one nobody thought of is found too: JSON is text, and an instant and a time a
    // number, on both. A type that has a counterpart at the other provider may be added here with the column.
    [SubjectFact(Subjects.DataModelHeld, "R-2", "110", ProductOnly = true)]
    public void No_column_has_a_type_only_one_provider_has()
    {
        string[][] allowed = [["TEXT", "INTEGER", "BLOB"], ["uuid", "text", "bigint", "integer", "boolean", "bytea"]];
        foreach (var (model, types) in BothModels().Zip(allowed))
        {
            var found = model.GetEntityTypes()
                .SelectMany(e => e.GetProperties().Select(p => (Column: $"{e.GetTableName()}.{Column(e, p)}", Type: p.GetColumnType())))
                .Where(c => !types.Contains(c.Type, StringComparer.OrdinalIgnoreCase))
                .ToList();
            Assert.Empty(found);
        }
    }

    internal static IReadOnlyList<IModel> BothModels()
    {
        // Built from the configuration alone: no connection is opened, so no server is needed.
        using var sqlite = new SiteDbContext(new DbContextOptionsBuilder<SiteDbContext>().UseSqlite("Data Source=:memory:").Options);
        using var postgreSql = new SiteDbContext(new DbContextOptionsBuilder<SiteDbContext>().UseNpgsql("Host=unused").Options);
        return [sqlite.GetService<IDesignTimeModel>().Model, postgreSql.GetService<IDesignTimeModel>().Model];
    }

    internal static IProperty Property(IModel model, string table, string column)
    {
        var entity = Table(model, table);
        return entity.GetProperties().FirstOrDefault(p => Column(entity, p) == column)
            ?? throw new Xunit.Sdk.XunitException($"The table {table} has no column {column}.");
    }

    private static IEntityType Table(IModel model, string table) =>
        model.GetEntityTypes().FirstOrDefault(e => e.GetTableName() == table)
        ?? throw new Xunit.Sdk.XunitException($"The model has no table {table}.");

    private static string Column(IEntityType entity, IProperty property) =>
        property.GetColumnName(StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema())) ?? property.Name;
}
