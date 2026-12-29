namespace Alexandria.Simulation.Reference;

// Stage 5: the model's own statement of the replicated schema, written out from the data model document and
// the convergence rules (N-1 to N-3, R-1 to R-8, X-9, K-3), for the schema checks to read. It is a second,
// independent statement: it is not generated from the model's code.

internal static class ReferenceModel
{
    private static ColumnDescription C(string name, ColumnRole role, bool grants = false) => new(name, role) { Grants = grants };

    private static ValueList<ColumnDescription> Flatten(object[] parts) =>
        new(parts.SelectMany(p => p is ColumnDescription one ? [one] : (IEnumerable<ColumnDescription>)p));

    private static TableDescription Table(string name, bool replicated, IdentityKind identity, RelationDescription? relation, params object[] columns) =>
        new(name, replicated, identity, Flatten(columns)) { Relation = relation };

    private static TableDescription Rep(string name, IdentityKind identity, params object[] columns) => Table(name, true, identity, null, columns);

    private static TableDescription Relation(string name, string[] derivedFrom, string removalColumn, string removed, params object[] columns) =>
        Table(name, true, IdentityKind.Derived, new RelationDescription(new ValueList<string>(derivedFrom), removalColumn, removed), columns);

    private static TableDescription Local(string name, params object[] columns) => Table(name, false, IdentityKind.KeyedByOwner, null, columns);

    private static ColumnDescription[] Origin() =>
        [C("OriginSiteId", ColumnRole.Coordinates), C("OriginIncarnation", ColumnRole.Coordinates), C("OriginSequence", ColumnRole.Coordinates)];

    public static ReplicatedModelDescription Describe() => new(Tables(), ChangeTypes(), Removals());

    private static ValueList<TableDescription> Tables() => new(
    [
        // ---- Replicated: identity ------------------------------------------------------------------------
        Rep("Principal", IdentityKind.Random, [C("Id", ColumnRole.Key), C("Kind", ColumnRole.History), C("ExternalId", ColumnRole.History), C("IdentityProvider", ColumnRole.History), C("Realm", ColumnRole.History), C("DisplayName", ColumnRole.Register), C("IsDisabled", ColumnRole.Register), C("UpdatedHlc", ColumnRole.FieldClocks), .. Origin()]),
        Rep("LocalCredential", IdentityKind.KeyedByOwner, C("PrincipalId", ColumnRole.Key), C("SignInName", ColumnRole.Register), C("PasswordHash", ColumnRole.Register), C("IsEnabled", ColumnRole.Register), C("IsBreakGlass", ColumnRole.Register), C("MustChangePassword", ColumnRole.Register), C("FieldHlcs", ColumnRole.FieldClocks), C("UpdatedHlc", ColumnRole.FieldClocks)),
        Relation("LocalGroupMembership", ["GroupId", "MemberId"], "IsMember", "false", C("Id", ColumnRole.Key), C("GroupId", ColumnRole.Reference), C("MemberId", ColumnRole.Reference), C("IsMember", ColumnRole.Register), C("UpdatedHlc", ColumnRole.FieldClocks), Origin()),
        Relation("RoleAssignment", ["SubjectId", "SystemRole"], "IsRevoked", "true", C("Id", ColumnRole.Key), C("SubjectKind", ColumnRole.History), C("SubjectId", ColumnRole.Reference), C("SystemRole", ColumnRole.History), C("IsRevoked", ColumnRole.Register), C("UpdatedHlc", ColumnRole.FieldClocks), Origin()),

        // ---- Replicated: the portal ----------------------------------------------------------------------
        Rep("Project", IdentityKind.Random, [C("Id", ColumnRole.Key), C("RequestedKey", ColumnRole.Register), C("Key", ColumnRole.Projection), C("Name", ColumnRole.Register), C("Description", ColumnRole.Register), C("Visibility", ColumnRole.Register), C("IsArchived", ColumnRole.Register), C("Deletes", ColumnRole.GrowOnlySet), C("RestoreHlc", ColumnRole.Register), C("IsDeleted", ColumnRole.Projection), C("HasUnseenContent", ColumnRole.Projection), C("FieldHlcs", ColumnRole.FieldClocks), C("UpdatedHlc", ColumnRole.FieldClocks), .. Origin()]),
        Relation("ProjectMembership", ["ProjectId", "PrincipalId"], "Role", "None", C("Id", ColumnRole.Key), C("ProjectId", ColumnRole.Reference), C("PrincipalId", ColumnRole.Reference), C("Role", ColumnRole.Register), C("UpdatedHlc", ColumnRole.FieldClocks), Origin()),
        Rep("Page", IdentityKind.Random, [C("Id", ColumnRole.Key), C("ProjectId", ColumnRole.Register), C("ProjectIdOrigin", ColumnRole.Coordinates), C("RequestedParentId", ColumnRole.Register), C("ParentPageId", ColumnRole.Projection), C("Title", ColumnRole.Register), C("Position", ColumnRole.Register), C("Deletes", ColumnRole.GrowOnlySet), C("RestoreHlc", ColumnRole.Register), C("IsDeleted", ColumnRole.Projection), C("IsDeleteConflicted", ColumnRole.Projection), C("IsDisplaced", ColumnRole.Projection), C("FieldHlcs", ColumnRole.FieldClocks), C("UpdatedHlc", ColumnRole.FieldClocks), .. Origin()]),
        Rep("PageRevision", IdentityKind.Random, [C("Id", ColumnRole.Key), C("PageId", ColumnRole.Reference), C("ParentRevisionId", ColumnRole.History), C("MergedFromRevisionIds", ColumnRole.History), C("AuthorId", ColumnRole.History), C("CreatedAt", ColumnRole.History), C("Hlc", ColumnRole.History), C("Markdown", ColumnRole.History), C("Summary", ColumnRole.History), .. Origin()]),
        Rep("Attachment", IdentityKind.Random, [C("Id", ColumnRole.Key), C("PageId", ColumnRole.Reference), C("BlobHash", ColumnRole.History), C("FileName", ColumnRole.History), C("MediaType", ColumnRole.History), C("SizeBytes", ColumnRole.History), C("DeletedHlc", ColumnRole.Register), C("RestoreHlc", ColumnRole.Register), .. Origin()]),
        Rep("Document", IdentityKind.Random, [C("Id", ColumnRole.Key), C("ProjectId", ColumnRole.Register), C("ProjectIdOrigin", ColumnRole.Coordinates), C("FolderPath", ColumnRole.Register), C("Title", ColumnRole.Register), C("Deletes", ColumnRole.GrowOnlySet), C("RestoreHlc", ColumnRole.Register), C("IsDeleted", ColumnRole.Projection), C("IsDeleteConflicted", ColumnRole.Projection), C("FieldHlcs", ColumnRole.FieldClocks), C("UpdatedHlc", ColumnRole.FieldClocks), .. Origin()]),
        Rep("DocumentVersion", IdentityKind.Random, [C("Id", ColumnRole.Key), C("DocumentId", ColumnRole.Reference), C("ParentVersionId", ColumnRole.History), C("MergedFromVersionIds", ColumnRole.History), C("BlobHash", ColumnRole.History), C("FileName", ColumnRole.History), C("MediaType", ColumnRole.History), C("SizeBytes", ColumnRole.History), C("UploaderId", ColumnRole.History), C("CreatedAt", ColumnRole.History), C("Hlc", ColumnRole.History), C("Comment", ColumnRole.History), .. Origin()]),
        Rep("Label", IdentityKind.Derived, [C("Id", ColumnRole.Key), C("Name", ColumnRole.History), .. Origin()]),
        Relation("LabelAssignment", ["LabelId", "TargetId"], "IsAssigned", "false", C("Id", ColumnRole.Key), C("LabelId", ColumnRole.Reference), C("TargetKind", ColumnRole.History), C("TargetId", ColumnRole.Reference), C("IsAssigned", ColumnRole.Register), C("UpdatedHlc", ColumnRole.FieldClocks), Origin()),

        // ---- Replicated: derived data ----------------------------------------------------------------------
        Rep("ChunkingConfiguration", IdentityKind.Derived, [C("Id", ColumnRole.Key), C("Tokenizer", ColumnRole.History), C("TargetTokens", ColumnRole.History), C("TokenCap", ColumnRole.History), C("Overlap", ColumnRole.History), C("CreatedAt", ColumnRole.History), .. Origin()]),
        Rep("DerivationGeneration", IdentityKind.Derived, [C("Id", ColumnRole.Key), C("SourceKind", ColumnRole.History), C("SourceId", ColumnRole.Reference), C("ExtractorVersion", ColumnRole.History), C("ChunkerVersion", ColumnRole.History), C("ConfigId", ColumnRole.Reference), C("OutputHash", ColumnRole.History), C("PublishedBySiteId", ColumnRole.History), C("CreatedAt", ColumnRole.History), C("Hlc", ColumnRole.History), .. Origin()]),
        Rep("Chunk", IdentityKind.Derived, [C("Id", ColumnRole.Key), C("GenerationId", ColumnRole.Reference), C("Ordinal", ColumnRole.History), C("Text", ColumnRole.History), C("Heading", ColumnRole.History), C("Location", ColumnRole.History), C("TokenCount", ColumnRole.History), .. Origin()]),
        Rep("EmbeddingSpace", IdentityKind.Derived, [C("Id", ColumnRole.Key), C("ModelName", ColumnRole.History), C("ModelFileHash", ColumnRole.History), C("Dimensions", ColumnRole.History), C("Settings", ColumnRole.History), C("ProbeVectors", ColumnRole.History), C("ProbeSiteId", ColumnRole.History), .. Origin()]),
        Rep("Embedding", IdentityKind.Derived, [C("ChunkId", ColumnRole.Key), C("EmbeddingSpaceId", ColumnRole.Key), C("Vector", ColumnRole.Payload), C("Dimensions", ColumnRole.History), C("OriginSiteId", ColumnRole.Coordinates), C("OutputHash", ColumnRole.History), C("OriginIncarnation", ColumnRole.Coordinates), C("OriginSequence", ColumnRole.Coordinates)]),

        // ---- Replicated: the assistant ----------------------------------------------------------------------
        Rep("Conversation", IdentityKind.Random, [C("Id", ColumnRole.Key), C("OwnerId", ColumnRole.Reference), C("Title", ColumnRole.Register), C("Kind", ColumnRole.History), C("ProjectScope", ColumnRole.ListRegister), C("LastModelProfileId", ColumnRole.Register), C("ReviewOptIn", ColumnRole.Register), C("CreatedAt", ColumnRole.History), C("CreatedHlc", ColumnRole.History), C("FieldHlcs", ColumnRole.FieldClocks), C("UpdatedHlc", ColumnRole.FieldClocks), .. Origin()]),
        Rep("Message", IdentityKind.Random, [C("Id", ColumnRole.Key), C("ConversationId", ColumnRole.Reference), C("Role", ColumnRole.History), C("Content", ColumnRole.History), C("CreatedAt", ColumnRole.History), C("Hlc", ColumnRole.History), C("TokenUsage", ColumnRole.History), C("ModelProfileId", ColumnRole.History), C("InReplyToId", ColumnRole.History), C("Outcome", ColumnRole.History), C("Taint", ColumnRole.History), C("PromptSourceIds", ColumnRole.History), .. Origin()]),
        Rep("Citation", IdentityKind.Random, [C("MessageId", ColumnRole.Key), C("Index", ColumnRole.Key), C("SourceKind", ColumnRole.History), C("SourceId", ColumnRole.Reference), C("SourceRootId", ColumnRole.Reference), C("GenerationId", ColumnRole.Reference), C("Ordinal", ColumnRole.History), C("Location", ColumnRole.History), C("QuotedText", ColumnRole.History), C("Score", ColumnRole.History)]),
        Rep("ModelProfile", IdentityKind.Random, [C("Id", ColumnRole.Key), C("Name", ColumnRole.History), C("Role", ColumnRole.History), C("Backend", ColumnRole.History), C("ModelFileHash", ColumnRole.History), C("EndpointIdentity", ColumnRole.History), C("EmbeddingSpaceId", ColumnRole.Reference), C("ContextPerSlot", ColumnRole.History), C("KvCacheType", ColumnRole.History), C("Parameters", ColumnRole.History), C("HasSystemRole", ColumnRole.History), C("IsRetired", ColumnRole.Register), C("IdentityVerified", ColumnRole.Register), C("UpdatedHlc", ColumnRole.FieldClocks), .. Origin()]),
        Rep("ProjectModelPolicy", IdentityKind.KeyedByOwner, C("ProjectId", ColumnRole.Key), C("IsRestricted", ColumnRole.Register), C("DefaultProfileId", ColumnRole.Register), C("FieldHlcs", ColumnRole.FieldClocks), C("UpdatedHlc", ColumnRole.FieldClocks)),
        Relation("ProjectModelPolicyEntry", ["ProjectId", "ProfileId"], "IsAllowed", "false", C("Id", ColumnRole.Key), C("ProjectId", ColumnRole.Reference), C("ProfileId", ColumnRole.Reference), C("IsAllowed", ColumnRole.Register), C("UpdatedHlc", ColumnRole.FieldClocks), Origin()),
        Rep("ModelProfileAccess", IdentityKind.KeyedByOwner, C("ProfileId", ColumnRole.Key), C("IsRestricted", ColumnRole.Register), C("UpdatedHlc", ColumnRole.FieldClocks)),
        Relation("ModelProfileAccessEntry", ["ProfileId", "PrincipalId"], "IsAllowed", "false", C("Id", ColumnRole.Key), C("ProfileId", ColumnRole.Reference), C("PrincipalId", ColumnRole.Reference), C("IsAllowed", ColumnRole.Register), C("UpdatedHlc", ColumnRole.FieldClocks), Origin()),

        // ---- Replicated: the platform -----------------------------------------------------------------------
        Rep("Site", IdentityKind.KeyedByOwner, C("Id", ColumnRole.Key), C("Name", ColumnRole.Register), C("PublicAddress", ColumnRole.Register), C("CreatedAt", ColumnRole.History), C("CurrentIncarnation", ColumnRole.Register), C("CurrentIncarnationHlc", ColumnRole.Register), C("RetiredIncarnations", ColumnRole.GrowOnlySet), C("ServedEmbeddingSpaces", ColumnRole.SiteFact)),
        Rep("AuditEvent", IdentityKind.Random, [C("Id", ColumnRole.Key), C("Hlc", ColumnRole.History), C("CreatedAt", ColumnRole.History), C("Class", ColumnRole.History), C("SiteId", ColumnRole.History), C("ActorId", ColumnRole.History), C("Action", ColumnRole.History), C("TargetType", ColumnRole.History), C("TargetId", ColumnRole.Reference), C("Details", ColumnRole.History), .. Origin()]),
        Rep("PurgedEntity", IdentityKind.KeyedByOwner, [C("EntityId", ColumnRole.Key), C("EntityType", ColumnRole.History), C("Reason", ColumnRole.History), C("PurgedHlc", ColumnRole.History), C("ActorId", ColumnRole.History), C("Expunged", ColumnRole.GrowOnlySet), C("ExpungeReason", ColumnRole.History), C("ExpungeActorId", ColumnRole.History), C("ExpungeHlc", ColumnRole.History), C("Stub", ColumnRole.StubFlag), .. Origin()]),
        Rep("GlobalSetting", IdentityKind.Derived, C("Id", ColumnRole.Key), C("Key", ColumnRole.History), C("Value", ColumnRole.Register), C("UpdatedHlc", ColumnRole.FieldClocks)),

        // ---- The log: in neither column, stored at every site ------------------------------------------------
        Table("Change", false, IdentityKind.Random, null, [C("Id", ColumnRole.Key), .. Origin(), C("Hlc", ColumnRole.History), C("CreatedAt", ColumnRole.History), C("EntityType", ColumnRole.History), C("EntityId", ColumnRole.Reference), C("PurgeScope", ColumnRole.Reference), C("Operation", ColumnRole.History), C("Payload", ColumnRole.Payload), C("Dependencies", ColumnRole.Reference), C("ActorId", ColumnRole.History), C("BlobHashes", ColumnRole.Reference), C("IsStub", ColumnRole.StubFlag), C("RemovalVersion", ColumnRole.History), C("PurgeRoot", ColumnRole.Reference)]),

        // ---- Site-local ---------------------------------------------------------------------------------------
        Local("GroupMembership", C("GroupId", ColumnRole.Key), C("MemberId", ColumnRole.Key), C("Source", ColumnRole.SiteFact), C("RefreshedAt", ColumnRole.SiteFact)),
        Local("UserProfile", C("PrincipalId", ColumnRole.Key), C("Email", ColumnRole.SiteFact), C("Preferences", ColumnRole.SiteFact), C("LastSeenAt", ColumnRole.SiteFact)),
        Local("LocalLoginState", C("PrincipalId", ColumnRole.Key), C("FailedCount", ColumnRole.Count), C("LockedUntil", ColumnRole.SiteFact), C("LastLoginAt", ColumnRole.SiteFact), C("RequireReset", ColumnRole.SiteFact)),
        Local("Blob", C("Hash", ColumnRole.Key), C("SizeBytes", ColumnRole.SiteFact), C("MediaType", ColumnRole.SiteFact), C("StoredAt", ColumnRole.SiteFact), C("CondemnedAt", ColumnRole.SiteFact), C("SweepingAt", ColumnRole.SiteFact)),
        Local("GenerationStore", C("GenerationId", ColumnRole.Key), C("ChunksPresent", ColumnRole.SiteFact), C("InactiveSince", ColumnRole.SiteFact), C("InactiveSinceRunTime", ColumnRole.SiteFact)),
        Local("SiteEmbeddingSpaceState", C("EmbeddingSpaceId", ColumnRole.Key), C("EmbeddingProfileId", ColumnRole.SiteFact), C("Role", ColumnRole.SiteFact), C("UpdatedAt", ColumnRole.SiteFact)),
        Local("SiteCounter", C("SiteId", ColumnRole.Key), C("Incarnation", ColumnRole.Key), C("NextSequence", ColumnRole.SiteFact), C("LastHlc", ColumnRole.SiteFact), C("RunTime", ColumnRole.SiteFact)),
        Local("ReplicationPeer", C("SiteId", ColumnRole.Key), C("IsEnabled", ColumnRole.SiteFact), C("LastSuccessAt", ColumnRole.SiteFact), C("LastReportedWatermarks", ColumnRole.SiteFact), C("LastReportedHeads", ColumnRole.SiteFact), C("LastReportedRuleVersion", ColumnRole.SiteFact), C("DeregisteredAt", ColumnRole.SiteFact), C("PurgedSinceDeregistered", ColumnRole.SiteFact)),
        Local("ReplicationCursor", C("OriginSiteId", ColumnRole.Key), C("OriginIncarnation", ColumnRole.Key), C("ReceivedSequence", ColumnRole.SiteFact), C("ReceivedChangeId", ColumnRole.SiteFact), C("AppliedWatermark", ColumnRole.SiteFact), C("AppliedCreatedAt", ColumnRole.SiteFact)),
        Local("ChangeLogStart", C("OriginSiteId", ColumnRole.Key), C("OriginIncarnation", ColumnRole.Key), C("Sequence", ColumnRole.SiteFact), C("ChangeId", ColumnRole.SiteFact)),
        Local("BufferedChange", C("ChangeId", ColumnRole.Key), C("Reason", ColumnRole.SiteFact), C("MissingDependencies", ColumnRole.SiteFact), C("ReceivedAt", ColumnRole.SiteFact), C("BufferedRunTime", ColumnRole.SiteFact)),
        Local("Receipt", C("RecordKind", ColumnRole.Key), C("RecordKey", ColumnRole.Key), C("StoredAt", ColumnRole.SiteFact), C("StoredRunTime", ColumnRole.SiteFact)),
    ]);

    /// <summary>X-9: the purge scope row of every change type this model writes.</summary>
    private static ValueList<ChangeTypeDescription> ChangeTypes()
    {
        var types = new List<ChangeTypeDescription>();
        void Add(EntityKind kind, PurgeScopeRow row, params OperationKind[] operations) =>
            types.AddRange(operations.Select(o => new ChangeTypeDescription(new ChangeType(kind, o), row)));

        Add(EntityKind.Project, PurgeScopeRow.Project, OperationKind.Create, OperationKind.Update, OperationKind.Delete, OperationKind.Restore);
        Add(EntityKind.ProjectMembership, PurgeScopeRow.ProjectMembershipOrPolicy, OperationKind.SetMember);
        Add(EntityKind.ProjectModelPolicy, PurgeScopeRow.ProjectMembershipOrPolicy, OperationKind.Create, OperationKind.Update);
        Add(EntityKind.ProjectModelPolicyEntry, PurgeScopeRow.ProjectMembershipOrPolicy, OperationKind.SetMember);
        Add(EntityKind.Page, PurgeScopeRow.PageOrDocument, OperationKind.Create, OperationKind.Update, OperationKind.Move, OperationKind.Delete, OperationKind.Restore);
        Add(EntityKind.Document, PurgeScopeRow.PageOrDocument, OperationKind.Create, OperationKind.Update, OperationKind.Move, OperationKind.Delete, OperationKind.Restore);
        Add(EntityKind.PageRevision, PurgeScopeRow.RevisionOrVersion, OperationKind.AddRevision);
        Add(EntityKind.DocumentVersion, PurgeScopeRow.RevisionOrVersion, OperationKind.AddRevision);
        Add(EntityKind.Attachment, PurgeScopeRow.Attachment, OperationKind.Create, OperationKind.Delete, OperationKind.Restore);
        Add(EntityKind.DerivationGeneration, PurgeScopeRow.DerivedData, OperationKind.PublishGeneration);
        Add(EntityKind.EmbeddingSet, PurgeScopeRow.DerivedData, OperationKind.PublishEmbeddings);
        Add(EntityKind.LabelAssignment, PurgeScopeRow.LabelAssignment, OperationKind.SetMember);
        Add(EntityKind.Conversation, PurgeScopeRow.ConversationOrMessage, OperationKind.Create);
        Add(EntityKind.Message, PurgeScopeRow.ConversationOrMessage, OperationKind.Create);
        foreach (var kind in EntityKind.Purgeable)
        {
            Add(kind, PurgeScopeRow.Purge, OperationKind.Purge);
        }

        Add(EntityKind.AuditEvent, PurgeScopeRow.Empty, OperationKind.Create);
        Add(EntityKind.Principal, PurgeScopeRow.Empty, OperationKind.Create, OperationKind.Update);
        Add(EntityKind.LocalCredential, PurgeScopeRow.Empty, OperationKind.Create, OperationKind.Update);
        Add(EntityKind.LocalGroupMembership, PurgeScopeRow.Empty, OperationKind.SetMember);
        Add(EntityKind.RoleAssignment, PurgeScopeRow.Empty, OperationKind.SetMember);
        Add(EntityKind.Label, PurgeScopeRow.Empty, OperationKind.Create);
        Add(EntityKind.ModelProfile, PurgeScopeRow.Empty, OperationKind.Create, OperationKind.Update);
        Add(EntityKind.ModelProfileAccess, PurgeScopeRow.Empty, OperationKind.Create, OperationKind.Update);
        Add(EntityKind.ModelProfileAccessEntry, PurgeScopeRow.Empty, OperationKind.SetMember);
        Add(EntityKind.ChunkingConfiguration, PurgeScopeRow.Empty, OperationKind.Create);
        Add(EntityKind.EmbeddingSpace, PurgeScopeRow.Empty, OperationKind.Create);
        Add(EntityKind.Site, PurgeScopeRow.Empty, OperationKind.Create, OperationKind.Update);
        Add(EntityKind.Setting, PurgeScopeRow.Empty, OperationKind.Create, OperationKind.Update);
        return new ValueList<ChangeTypeDescription>(types);
    }

    /// <summary>The contract (RowRemovalDescription, decision 73): a handler that applies a change type is named by that type's text, as <see cref="ChangeType"/> prints it.</summary>
    private static string Handler(EntityKind entity, OperationKind operation) => new ChangeType(entity, operation).ToString();

    /// <summary>
    /// X-5, X-6, X-8, K-3: the tables whose rows the purge of an entity of this kind removes, as the record of removals names them. A project's purge orphans its content and
    /// removes none of it (X-2): only the project's row, its memberships and policy, and the label assignments on it. A page's or a document's takes its revisions or versions,
    /// a page's attachments, the label assignments on it and the derived rows of its sources. A revision, a version or an attachment takes the derived rows of the source; a
    /// purged revision's own row is reduced to its stub, not removed, while its page or document lives. A conversation's takes its row and its messages.
    /// </summary>
    private static string[] PurgeRemoves(EntityKind kind) =>
        kind == EntityKind.Project ? ["Project", "Relation", "ProjectModelPolicy"]
        : kind == EntityKind.Page ? ["Page", "Revision", "Attachment", "Relation", "DerivationGeneration", "Chunk", "Embedding"]
        : kind == EntityKind.Document ? ["Document", "Revision", "Relation", "DerivationGeneration", "Chunk", "Embedding"]
        : kind.IsRevisionKind ? ["DerivationGeneration", "Chunk", "Embedding"]
        : kind == EntityKind.Attachment ? ["Attachment", "DerivationGeneration", "Chunk", "Embedding"]
        : kind == EntityKind.Conversation ? ["Conversation", "Message"]
        : [];

    /// <summary>
    /// K-3: the ways this model removes a replicated row: a purge, the activity audit retention, and derived rows (G-3, G-5, G-6, D-4). No handler deletes a replicated row otherwise.
    /// A handler that applies a change type is named by that type's text (the purge of each kind, a generation's publication, an embedding set); a job, which applies none, by its
    /// <see cref="SiteJob"/>. The tables are named as the record of removals names them, which is what is observed: "Revision" for a page's revision and a document's version alike,
    /// "Relation" for a project membership, a policy entry and a label assignment. The model refuses to record a removal whose cause and table this list does not declare, and a
    /// purge's removal that the purge of its entity's kind does not declare (<see cref="AssertDeclared"/>).
    /// </summary>
    private static ValueList<RowRemovalDescription> Removals() => new(
    [
        .. EntityKind.Purgeable.SelectMany(kind => PurgeRemoves(kind).Select(table => new RowRemovalDescription(Handler(kind, OperationKind.Purge), table, RemovalKind.Purge))),
        new(nameof(SiteJob.Retention), "AuditEvent", RemovalKind.ActivityAuditRetention),
        new(nameof(SiteJob.EmbeddingReconciler), "Embedding", RemovalKind.DerivedRows),
        new(nameof(SiteJob.ChunkCollection), "Chunk", RemovalKind.DerivedRows),
        new(nameof(SiteJob.ChunkCollection), "Embedding", RemovalKind.DerivedRows),
        new(Handler(EntityKind.EmbeddingSet, OperationKind.PublishEmbeddings), "Embedding", RemovalKind.DerivedRows),
        new(Handler(EntityKind.DerivationGeneration, OperationKind.PublishGeneration), "Chunk", RemovalKind.DerivedRows),
        new(Handler(EntityKind.DerivationGeneration, OperationKind.PublishGeneration), "Embedding", RemovalKind.DerivedRows), // decision 54: each vector of the losing text is discarded and recorded.
    ]);

    private static readonly HashSet<(string Table, RemovalKind Kind)> s_declared = [.. Removals().Select(r => (r.Table, r.Kind))];

    private static readonly HashSet<(string Handler, string Table)> s_declaredPurges = [.. Removals().Where(r => r.Kind == RemovalKind.Purge).Select(r => (r.Handler, r.Table))];

    /// <summary>
    /// K-3: a removal is recorded only if its cause and table are declared in <see cref="Removals"/>, and a purge's only if the purge of its purged entity's kind declares the
    /// table, so that the list stays a true statement of what the model records in every history run through it. Any other is a fault of the model, and is thrown.
    /// </summary>
    internal static void AssertDeclared(RowRemoval removal)
    {
        if (!s_declared.Contains((removal.Table, removal.Cause))
            || (removal.Cause == RemovalKind.Purge && removal.PurgedEntity is { } purged && !s_declaredPurges.Contains((Handler(purged.Kind, OperationKind.Purge), removal.Table))))
        {
            throw new InvalidOperationException($"K-3: the model recorded a removal of {removal.Table} as {removal.Cause} (under {removal.PurgedEntity}), which its list of removals does not declare.");
        }
    }
}
