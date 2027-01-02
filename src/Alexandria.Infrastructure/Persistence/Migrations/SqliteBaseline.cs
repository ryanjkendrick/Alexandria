using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Alexandria.Infrastructure.Persistence.Migrations;

/// <summary>The schema of a site's database on Sqlite, as the model gives it.</summary>
[DbContext(typeof(SqliteMigrationContext))]
[Migration("00000000000001_Baseline_1f6720326183")]
internal sealed class SqliteBaseline : Migration
{
    /// <summary>The model's create script. The specification test of the migrations fails, and writes the new one, when the model gives another.</summary>
    public const string Script = """
        CREATE TABLE "Attachment" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Attachment" PRIMARY KEY,
            "PageId" TEXT NOT NULL,
            "BlobHash" TEXT NOT NULL,
            "FileName" TEXT NOT NULL,
            "MediaType" TEXT NOT NULL,
            "SizeBytes" INTEGER NOT NULL,
            "DeletedHlc" BLOB NULL,
            "DeletedOriginSiteId" TEXT NULL,
            "DeletedOriginIncarnation" TEXT NULL,
            "DeletedOriginSequence" INTEGER NULL,
            "DeletedCreatedAt" INTEGER NULL,
            "RestoreHlc" BLOB NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "AuditEvent" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_AuditEvent" PRIMARY KEY,
            "Hlc" BLOB NOT NULL,
            "CreatedAt" INTEGER NOT NULL,
            "Class" TEXT NOT NULL,
            "SiteId" TEXT NOT NULL,
            "ActorId" TEXT NULL,
            "Action" TEXT NOT NULL,
            "TargetType" TEXT NULL,
            "TargetId" TEXT NULL,
            "Details" TEXT NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "BackupRecord" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_BackupRecord" PRIMARY KEY,
            "Step" TEXT NOT NULL,
            "StartedAt" INTEGER NOT NULL,
            "StartedRunTime" INTEGER NOT NULL,
            "LeaseExpiresRunTime" INTEGER NOT NULL,
            "CompletedAt" INTEGER NULL,
            "Location" TEXT NOT NULL,
            "Manifest" TEXT NULL,
            "Verified" INTEGER NOT NULL
        );
        CREATE TABLE "Blob" (
            "Hash" TEXT NOT NULL CONSTRAINT "PK_Blob" PRIMARY KEY,
            "SizeBytes" INTEGER NOT NULL,
            "MediaType" TEXT NOT NULL,
            "StoredAt" INTEGER NOT NULL,
            "CondemnedAt" INTEGER NULL,
            "CondemnedRunTime" INTEGER NULL,
            "WithoutGrace" INTEGER NOT NULL,
            "SweepingAt" INTEGER NULL
        );
        CREATE TABLE "BlobPin" (
            "OwnerKind" TEXT NOT NULL,
            "OwnerId" TEXT NOT NULL,
            "BlobHash" TEXT NOT NULL,
            "ExpiresAt" INTEGER NOT NULL,
            "ExpiresRunTime" INTEGER NOT NULL,
            CONSTRAINT "PK_BlobPin" PRIMARY KEY ("OwnerKind", "OwnerId", "BlobHash")
        );
        CREATE TABLE "BufferedChange" (
            "ChangeId" TEXT NOT NULL CONSTRAINT "PK_BufferedChange" PRIMARY KEY,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "Sequence" INTEGER NOT NULL,
            "Reason" TEXT NOT NULL,
            "MissingDependencies" TEXT NOT NULL,
            "ReceivedAt" INTEGER NOT NULL,
            "BufferedRunTime" INTEGER NOT NULL
        );
        CREATE TABLE "BufferedDependency" (
            "ChangeId" TEXT NOT NULL,
            "Dependency" TEXT NOT NULL,
            CONSTRAINT "PK_BufferedDependency" PRIMARY KEY ("ChangeId", "Dependency")
        );
        CREATE TABLE "Change" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Change" PRIMARY KEY,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "Sequence" INTEGER NOT NULL,
            "Hlc" BLOB NOT NULL,
            "CreatedAt" INTEGER NOT NULL,
            "StoredAt" INTEGER NOT NULL,
            "StoredRunTime" INTEGER NOT NULL,
            "EntityType" TEXT NOT NULL,
            "EntityId" TEXT NOT NULL,
            "PurgeScope" TEXT NOT NULL,
            "Operation" TEXT NOT NULL,
            "Payload" TEXT NULL,
            "Dependencies" TEXT NOT NULL,
            "ActorId" TEXT NULL,
            "BlobHashes" TEXT NOT NULL,
            "IsStub" INTEGER NOT NULL,
            "RevisionGraph" TEXT NULL,
            "RemovalVersion" INTEGER NULL,
            "PurgeRoot" TEXT NULL,
            "PurgedRevision" TEXT NULL,
            "Disposition" TEXT NULL
        );
        CREATE TABLE "ChangeLogStart" (
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "Sequence" INTEGER NOT NULL,
            "ChangeId" TEXT NULL,
            CONSTRAINT "PK_ChangeLogStart" PRIMARY KEY ("OriginSiteId", "OriginIncarnation")
        );
        CREATE TABLE "Chunk" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Chunk" PRIMARY KEY,
            "GenerationId" TEXT NOT NULL,
            "Ordinal" INTEGER NOT NULL,
            "Text" TEXT NOT NULL,
            "Heading" TEXT NOT NULL,
            "Location" TEXT NOT NULL,
            "TokenCount" INTEGER NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "ChunkingConfiguration" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_ChunkingConfiguration" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "Tokenizer" TEXT NOT NULL,
            "TargetTokens" INTEGER NOT NULL,
            "TokenCap" INTEGER NOT NULL,
            "Overlap" INTEGER NOT NULL,
            "CreatedAt" INTEGER NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "Conversation" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Conversation" PRIMARY KEY,
            "OwnerId" TEXT NOT NULL,
            "Kind" TEXT NOT NULL,
            "Title" TEXT NOT NULL,
            "ProjectScope" TEXT NULL,
            "CreatedAt" INTEGER NOT NULL,
            "CreatedHlc" BLOB NOT NULL,
            "FieldHlcs" TEXT NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "DerivationGeneration" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_DerivationGeneration" PRIMARY KEY,
            "Source" TEXT NOT NULL,
            "SourceRoot" TEXT NOT NULL,
            "ExtractorVersion" INTEGER NOT NULL,
            "ChunkerVersion" INTEGER NOT NULL,
            "ConfigId" TEXT NOT NULL,
            "OutputHash" TEXT NOT NULL,
            "PublishedBySiteId" TEXT NOT NULL,
            "CreatedAt" INTEGER NOT NULL,
            "Hlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "Document" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Document" PRIMARY KEY,
            "ProjectId" TEXT NOT NULL,
            "ProjectIdOriginSiteId" TEXT NOT NULL,
            "ProjectIdOriginIncarnation" TEXT NOT NULL,
            "ProjectIdOriginSequence" INTEGER NOT NULL,
            "FolderPath" TEXT NOT NULL,
            "Title" TEXT NOT NULL,
            "FieldHlcs" TEXT NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "Deletes" TEXT NOT NULL,
            "RestoreHlc" BLOB NULL,
            "IsDeleteConflicted" INTEGER NOT NULL,
            "IsDeleted" INTEGER NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "DocumentVersion" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_DocumentVersion" PRIMARY KEY,
            "DocumentId" TEXT NOT NULL,
            "ParentVersionId" TEXT NULL,
            "MergedFromVersionIds" TEXT NOT NULL,
            "BlobHash" TEXT NULL,
            "FileName" TEXT NULL,
            "MediaType" TEXT NULL,
            "SizeBytes" INTEGER NULL,
            "Comment" TEXT NULL,
            "UploaderId" TEXT NULL,
            "CreatedAt" INTEGER NULL,
            "Hlc" BLOB NOT NULL,
            "IsStub" INTEGER NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "DueEmbedding" (
            "Source" TEXT NOT NULL,
            "SpaceId" TEXT NOT NULL,
            "QueuedAt" INTEGER NOT NULL,
            CONSTRAINT "PK_DueEmbedding" PRIMARY KEY ("Source", "SpaceId")
        );
        CREATE TABLE "Embedding" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Embedding" PRIMARY KEY,
            "ChunkId" TEXT NOT NULL,
            "EmbeddingSpaceId" TEXT NOT NULL,
            "GenerationId" TEXT NOT NULL,
            "OutputHash" TEXT NOT NULL,
            "Vector" BLOB NOT NULL,
            "Hlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "EmbeddingSpace" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_EmbeddingSpace" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "Backend" TEXT NOT NULL,
            "ModelIdentity" TEXT NOT NULL,
            "Settings" TEXT NOT NULL,
            "Dimensions" INTEGER NOT NULL,
            "ProbeVectors" TEXT NOT NULL,
            "ProbeSiteId" TEXT NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "GenerationStore" (
            "GenerationId" TEXT NOT NULL CONSTRAINT "PK_GenerationStore" PRIMARY KEY,
            "Source" TEXT NOT NULL,
            "ChunksPresent" INTEGER NOT NULL,
            "InactiveSince" INTEGER NULL,
            "InactiveSinceRunTime" INTEGER NULL,
            "HeldSinceRunTime" INTEGER NOT NULL,
            "DerivedHash" TEXT NULL,
            "PeerLacksChunks" INTEGER NOT NULL,
            "OutputDiffered" INTEGER NOT NULL
        );
        CREATE TABLE "GlobalSetting" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_GlobalSetting" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "Key" TEXT NOT NULL,
            "Value" TEXT NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "IndexChange" (
            "Sequence" INTEGER NOT NULL CONSTRAINT "PK_IndexChange" PRIMARY KEY,
            "Kind" TEXT NOT NULL,
            "Target" TEXT NOT NULL,
            "CreatedAt" INTEGER NOT NULL
        );
        CREATE TABLE "IndexCursor" (
            "Consumer" TEXT NOT NULL CONSTRAINT "PK_IndexCursor" PRIMARY KEY,
            "Sequence" INTEGER NOT NULL,
            "UpdatedAt" INTEGER NOT NULL
        );
        CREATE TABLE "IngestionState" (
            "Source" TEXT NOT NULL CONSTRAINT "PK_IngestionState" PRIMARY KEY,
            "Extraction" TEXT NOT NULL,
            "ExtractorVersion" INTEGER NOT NULL,
            "LexicallyIndexed" INTEGER NOT NULL,
            "Error" TEXT NULL,
            "UpdatedAt" INTEGER NOT NULL
        );
        CREATE TABLE "Job" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Job" PRIMARY KEY,
            "Type" TEXT NOT NULL,
            "Payload" TEXT NOT NULL,
            "Status" TEXT NOT NULL,
            "LeaseOwner" TEXT NULL,
            "LeaseToken" INTEGER NOT NULL,
            "LeaseExpiresRunTime" INTEGER NULL,
            "Attempts" INTEGER NOT NULL,
            "RunAfterRunTime" INTEGER NOT NULL,
            "CreatedAt" INTEGER NOT NULL,
            "FinishedAt" INTEGER NULL,
            "Error" TEXT NULL
        );
        CREATE TABLE "Label" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Label" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "Name" TEXT NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "LabelAssignment" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_LabelAssignment" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "LabelId" TEXT NOT NULL,
            "Target" TEXT NOT NULL,
            "IsAssigned" INTEGER NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "LocalCredential" (
            "PrincipalId" TEXT NOT NULL CONSTRAINT "PK_LocalCredential" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "SignInName" TEXT NULL,
            "PasswordHash" TEXT NOT NULL,
            "IsEnabled" INTEGER NOT NULL,
            "IsBreakGlass" INTEGER NOT NULL,
            "MustChangePassword" INTEGER NOT NULL,
            "FieldHlcs" TEXT NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "LocalGroupMembership" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_LocalGroupMembership" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "GroupId" TEXT NOT NULL,
            "MemberId" TEXT NOT NULL,
            "IsMember" INTEGER NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "LocalLoginState" (
            "PrincipalId" TEXT NOT NULL CONSTRAINT "PK_LocalLoginState" PRIMARY KEY,
            "FailedCount" INTEGER NOT NULL,
            "LockedUntil" INTEGER NULL,
            "LastLoginAt" INTEGER NULL,
            "RequireReset" INTEGER NOT NULL
        );
        CREATE TABLE "Message" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Message" PRIMARY KEY,
            "ConversationId" TEXT NOT NULL,
            "Role" TEXT NOT NULL,
            "Content" TEXT NULL,
            "IsRedacted" INTEGER NOT NULL,
            "CreatedAt" INTEGER NOT NULL,
            "Hlc" BLOB NOT NULL,
            "AuthorId" TEXT NULL,
            "ModelProfileId" TEXT NULL,
            "InReplyToId" TEXT NULL,
            "Outcome" TEXT NOT NULL,
            "PromptSources" TEXT NOT NULL,
            "Citations" TEXT NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "ModelProfile" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_ModelProfile" PRIMARY KEY,
            "Name" TEXT NOT NULL,
            "Role" TEXT NOT NULL,
            "Backend" TEXT NOT NULL,
            "ModelIdentity" TEXT NOT NULL,
            "EmbeddingSpaceId" TEXT NULL,
            "IsRetired" INTEGER NOT NULL,
            "IdentityVerified" INTEGER NOT NULL,
            "FieldHlcs" TEXT NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "ModelProfileAccess" (
            "ProfileId" TEXT NOT NULL CONSTRAINT "PK_ModelProfileAccess" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "IsRestricted" INTEGER NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "ModelProfileAccessEntry" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_ModelProfileAccessEntry" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "ProfileId" TEXT NOT NULL,
            "PrincipalId" TEXT NOT NULL,
            "IsAllowed" INTEGER NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "Page" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Page" PRIMARY KEY,
            "ProjectId" TEXT NOT NULL,
            "ProjectIdOriginSiteId" TEXT NOT NULL,
            "ProjectIdOriginIncarnation" TEXT NOT NULL,
            "ProjectIdOriginSequence" INTEGER NOT NULL,
            "RequestedParentId" TEXT NULL,
            "Title" TEXT NOT NULL,
            "Position" TEXT NOT NULL,
            "FieldHlcs" TEXT NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "Deletes" TEXT NOT NULL,
            "RestoreHlc" BLOB NULL,
            "IsDeleteConflicted" INTEGER NOT NULL,
            "IsDeleted" INTEGER NOT NULL,
            "IsDisplaced" INTEGER NOT NULL,
            "ParentPageId" TEXT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "PageRevision" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_PageRevision" PRIMARY KEY,
            "PageId" TEXT NOT NULL,
            "ParentRevisionId" TEXT NULL,
            "MergedFromRevisionIds" TEXT NOT NULL,
            "AuthorId" TEXT NULL,
            "CreatedAt" INTEGER NULL,
            "Hlc" BLOB NOT NULL,
            "Markdown" TEXT NULL,
            "Summary" TEXT NULL,
            "IsStub" INTEGER NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "PendingIncarnations" (
            "SiteId" TEXT NOT NULL,
            "Number" INTEGER NOT NULL,
            "Incarnations" TEXT NOT NULL,
            CONSTRAINT "PK_PendingIncarnations" PRIMARY KEY ("SiteId", "Number")
        );
        CREATE TABLE "Principal" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Principal" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "Kind" TEXT NOT NULL,
            "DisplayName" TEXT NOT NULL,
            "IdentityProvider" TEXT NULL,
            "Realm" TEXT NULL,
            "ExternalId" TEXT NULL,
            "IsDisabled" INTEGER NOT NULL,
            "FieldHlcs" TEXT NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "Project" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Project" PRIMARY KEY,
            "RequestedKey" TEXT NOT NULL,
            "Name" TEXT NOT NULL,
            "Description" TEXT NOT NULL,
            "Visibility" TEXT NOT NULL,
            "IsArchived" INTEGER NOT NULL,
            "FieldHlcs" TEXT NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "Deletes" TEXT NOT NULL,
            "RestoreHlc" BLOB NULL,
            "HasUnseenContent" INTEGER NOT NULL,
            "IsDeleted" INTEGER NOT NULL,
            "Key" TEXT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "ProjectMembership" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_ProjectMembership" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "ProjectId" TEXT NOT NULL,
            "PrincipalId" TEXT NOT NULL,
            "Role" TEXT NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "ProjectModelPolicy" (
            "ProjectId" TEXT NOT NULL CONSTRAINT "PK_ProjectModelPolicy" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "IsRestricted" INTEGER NOT NULL,
            "DefaultProfileId" TEXT NULL,
            "FieldHlcs" TEXT NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "ProjectModelPolicyEntry" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_ProjectModelPolicyEntry" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "ProjectId" TEXT NOT NULL,
            "ProfileId" TEXT NOT NULL,
            "IsAllowed" INTEGER NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "PurgedEntity" (
            "EntityId" TEXT NOT NULL CONSTRAINT "PK_PurgedEntity" PRIMARY KEY,
            "EntityType" TEXT NOT NULL,
            "Reason" TEXT NOT NULL,
            "PurgedHlc" BLOB NOT NULL,
            "ActorId" TEXT NULL,
            "Expunged" INTEGER NOT NULL,
            "ExpungeReason" TEXT NULL,
            "ExpungeActorId" TEXT NULL,
            "ExpungeHlc" BLOB NULL,
            "StubOwner" TEXT NULL,
            "StubParent" TEXT NULL,
            "StubMergedFrom" TEXT NULL,
            "StubHlc" BLOB NULL,
            "StubOriginSiteId" TEXT NULL,
            "StubOriginIncarnation" TEXT NULL,
            "StubOriginSequence" INTEGER NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "Receipt" (
            "Kind" TEXT NOT NULL,
            "Key" TEXT NOT NULL,
            "AuditClass" TEXT NULL,
            "StoredAt" INTEGER NOT NULL,
            "StoredRunTime" INTEGER NOT NULL,
            CONSTRAINT "PK_Receipt" PRIMARY KEY ("Kind", "Key")
        );
        CREATE TABLE "RejectedChange" (
            "ChangeId" TEXT NOT NULL CONSTRAINT "PK_RejectedChange" PRIMARY KEY,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "Sequence" INTEGER NOT NULL,
            "Hlc" BLOB NOT NULL,
            "EntityType" TEXT NOT NULL,
            "EntityId" TEXT NOT NULL,
            "Operation" TEXT NOT NULL,
            "Reason" TEXT NOT NULL,
            "RejectedAt" INTEGER NOT NULL
        );
        CREATE TABLE "ReplicationCursor" (
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "ReceivedSequence" INTEGER NOT NULL,
            "ReceivedChangeId" TEXT NULL,
            "AppliedWatermark" INTEGER NOT NULL,
            "AppliedCreatedAt" INTEGER NULL,
            CONSTRAINT "PK_ReplicationCursor" PRIMARY KEY ("OriginSiteId", "OriginIncarnation")
        );
        CREATE TABLE "ReplicationPeer" (
            "SiteId" TEXT NOT NULL CONSTRAINT "PK_ReplicationPeer" PRIMARY KEY,
            "IsEnabled" INTEGER NOT NULL,
            "RegisteredAt" INTEGER NOT NULL,
            "DeregisteredAt" INTEGER NULL,
            "LastSuccessAt" INTEGER NULL,
            "LastSuccessRunTime" INTEGER NULL,
            "LastSuccessIncarnation" TEXT NULL,
            "LastSuccessAnsweredBy" TEXT NULL,
            "LastError" TEXT NULL,
            "FencedAsDeregistered" INTEGER NOT NULL,
            "LastReportedWatermarks" TEXT NOT NULL,
            "WatermarksReportedBy" TEXT NULL,
            "WatermarksRecordedUnder" TEXT NULL,
            "LastReportedHeads" TEXT NOT NULL,
            "LastReportedRuleVersion" INTEGER NULL,
            "LastReportedMinimumRuleVersion" INTEGER NULL,
            "LastReportedIncarnations" TEXT NOT NULL,
            "OlderInstancesServeFrom" TEXT NOT NULL,
            "PurgedSinceDeregistered" INTEGER NOT NULL
        );
        CREATE TABLE "RoleAssignment" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_RoleAssignment" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "SubjectKind" TEXT NOT NULL,
            "SubjectId" TEXT NOT NULL,
            "SystemRole" TEXT NOT NULL,
            "IsRevoked" INTEGER NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "RowRemoval" (
            "Number" INTEGER NOT NULL CONSTRAINT "PK_RowRemoval" PRIMARY KEY,
            "Table" TEXT NOT NULL,
            "Row" TEXT NOT NULL,
            "Cause" TEXT NOT NULL,
            "PurgedEntity" TEXT NULL,
            "Owner" TEXT NULL,
            "Stub" TEXT NULL
        );
        CREATE TABLE "Session" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Session" PRIMARY KEY,
            "SecretHash" TEXT NOT NULL,
            "PrincipalId" TEXT NOT NULL,
            "Method" TEXT NOT NULL,
            "CreatedAt" INTEGER NOT NULL,
            "LastSeenAt" INTEGER NOT NULL,
            "AccountHlcs" TEXT NOT NULL
        );
        CREATE TABLE "Site" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Site" PRIMARY KEY,
            "OriginHlc" BLOB NOT NULL,
            "Name" TEXT NOT NULL,
            "CreatedAt" INTEGER NOT NULL,
            "CurrentIncarnation" TEXT NOT NULL,
            "CurrentIncarnationHlc" BLOB NOT NULL,
            "RetiredIncarnations" TEXT NOT NULL,
            "ServedEmbeddingSpaces" TEXT NOT NULL,
            "FieldHlcs" TEXT NOT NULL,
            "UpdatedHlc" BLOB NOT NULL,
            "OriginSiteId" TEXT NOT NULL,
            "OriginIncarnation" TEXT NOT NULL,
            "OriginSequence" INTEGER NOT NULL
        );
        CREATE TABLE "SiteCounter" (
            "SiteId" TEXT NOT NULL CONSTRAINT "PK_SiteCounter" PRIMARY KEY,
            "Incarnation" TEXT NULL,
            "NextSequence" INTEGER NOT NULL,
            "NextIndexSequence" INTEGER NOT NULL,
            "LastHlc" BLOB NULL,
            "LastStampedHlc" BLOB NULL,
            "LastHlcBoot" TEXT NULL,
            "LastHlcBootClock" INTEGER NULL,
            "CorroboratedWallClock" INTEGER NULL,
            "CorroboratedBoot" TEXT NULL,
            "CorroboratedBootClock" INTEGER NULL,
            "AcceptedWallClock" INTEGER NULL,
            "AcceptedBoot" TEXT NULL,
            "AcceptedBootClock" INTEGER NULL,
            "ClockAheadOrigin" TEXT NULL,
            "RunTime" INTEGER NOT NULL,
            "WebInstanceId" TEXT NULL
        );
        CREATE TABLE "SiteEmbeddingSpaceState" (
            "SpaceId" TEXT NOT NULL CONSTRAINT "PK_SiteEmbeddingSpaceState" PRIMARY KEY,
            "ProfileId" TEXT NOT NULL,
            "Role" TEXT NOT NULL,
            "UpdatedAt" INTEGER NOT NULL
        );
        CREATE TABLE "SiteState" (
            "SiteId" TEXT NOT NULL CONSTRAINT "PK_SiteState" PRIMARY KEY,
            "Mode" TEXT NOT NULL,
            "RestorePhase" TEXT NULL,
            "Loaded" TEXT NULL,
            "Exporter" TEXT NULL,
            "Rejoin" INTEGER NOT NULL,
            "OpenDegradedIfUnreachable" INTEGER NOT NULL,
            "KeepSiteCredentials" INTEGER NOT NULL,
            "MarkPending" INTEGER NOT NULL,
            "MarkGivenBy" TEXT NULL,
            "PrunedHistory" INTEGER NOT NULL,
            "PrunedHistoryPeer" TEXT NULL,
            "HighWaterMark" TEXT NOT NULL,
            "GoneBack" INTEGER NOT NULL,
            "GoneBackPeer" TEXT NULL,
            "PeerToRegister" TEXT NULL,
            "PeerReportedBy" TEXT NULL,
            "PeerReportedHeads" TEXT NOT NULL,
            "PeerReportedWaiting" TEXT NOT NULL,
            "PeerReportedUnknown" TEXT NOT NULL,
            "OpenedOver" TEXT NOT NULL,
            "OlderPeerAnswered" INTEGER NOT NULL,
            "PartedStreams" TEXT NOT NULL,
            "FencedAsDeregisteredWithoutPeerRow" INTEGER NOT NULL,
            "LastAnsweredDeregisteredWithoutPeerRow" INTEGER NOT NULL,
            "LastReportedIncarnationsWithoutPeerRow" TEXT NULL,
            "AdoptionRefusal" TEXT NULL,
            "ProjectionRuleVersion" INTEGER NULL
        );
        CREATE INDEX "IX_Attachment_PageId" ON "Attachment" ("PageId");
        CREATE INDEX "IX_AuditEvent_Action" ON "AuditEvent" ("Action");
        CREATE INDEX "IX_BlobPin_BlobHash" ON "BlobPin" ("BlobHash");
        CREATE INDEX "IX_BufferedChange_OriginSiteId_OriginIncarnation_Sequence" ON "BufferedChange" ("OriginSiteId", "OriginIncarnation", "Sequence");
        CREATE INDEX "IX_BufferedDependency_Dependency" ON "BufferedDependency" ("Dependency");
        CREATE INDEX "IX_Change_EntityType" ON "Change" ("EntityType");
        CREATE UNIQUE INDEX "IX_Change_OriginSiteId_OriginIncarnation_Sequence" ON "Change" ("OriginSiteId", "OriginIncarnation", "Sequence");
        CREATE INDEX "IX_Chunk_GenerationId" ON "Chunk" ("GenerationId");
        CREATE INDEX "IX_Conversation_OwnerId" ON "Conversation" ("OwnerId");
        CREATE INDEX "IX_DerivationGeneration_Source" ON "DerivationGeneration" ("Source");
        CREATE INDEX "IX_DerivationGeneration_SourceRoot" ON "DerivationGeneration" ("SourceRoot");
        CREATE INDEX "IX_Document_ProjectId" ON "Document" ("ProjectId");
        CREATE INDEX "IX_DocumentVersion_DocumentId" ON "DocumentVersion" ("DocumentId");
        CREATE INDEX "IX_Embedding_GenerationId" ON "Embedding" ("GenerationId");
        CREATE INDEX "IX_Job_Status_RunAfterRunTime" ON "Job" ("Status", "RunAfterRunTime");
        CREATE INDEX "IX_LabelAssignment_Target" ON "LabelAssignment" ("Target");
        CREATE INDEX "IX_LocalCredential_SignInName" ON "LocalCredential" ("SignInName");
        CREATE INDEX "IX_Message_ConversationId" ON "Message" ("ConversationId");
        CREATE INDEX "IX_Page_ProjectId" ON "Page" ("ProjectId");
        CREATE INDEX "IX_PageRevision_PageId" ON "PageRevision" ("PageId");
        CREATE INDEX "IX_ProjectMembership_ProjectId" ON "ProjectMembership" ("ProjectId");
        CREATE INDEX "IX_ProjectModelPolicyEntry_ProjectId" ON "ProjectModelPolicyEntry" ("ProjectId");
        CREATE INDEX "IX_Receipt_Kind_AuditClass_StoredAt" ON "Receipt" ("Kind", "AuditClass", "StoredAt");
        CREATE INDEX "IX_RowRemoval_Row" ON "RowRemoval" ("Row");
        CREATE INDEX "IX_Session_PrincipalId" ON "Session" ("PrincipalId");
        CREATE UNIQUE INDEX "IX_Session_SecretHash" ON "Session" ("SecretHash");
        """;

    // What a database has beside the model, as the full-text index, is a script of its own after this one.
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Script);
}
