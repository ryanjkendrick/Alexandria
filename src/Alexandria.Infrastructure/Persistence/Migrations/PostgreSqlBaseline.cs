using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Alexandria.Infrastructure.Persistence.Migrations;

/// <summary>The schema of a site's database on PostgreSQL, as the model gives it.</summary>
[DbContext(typeof(PostgreSqlMigrationContext))]
[Migration("00000000000001_Baseline_17be6cf9f597")]
internal sealed class PostgreSqlBaseline : Migration
{
    /// <summary>The model's create script. The specification test of the migrations fails, and writes the new one, when the model gives another.</summary>
    public const string Script = """
        CREATE TABLE "Attachment" (
            "Id" uuid NOT NULL,
            "PageId" uuid NOT NULL,
            "BlobHash" text NOT NULL,
            "FileName" text NOT NULL,
            "MediaType" text NOT NULL,
            "SizeBytes" bigint NOT NULL,
            "DeletedHlc" bytea,
            "DeletedOriginSiteId" uuid,
            "DeletedOriginIncarnation" uuid,
            "DeletedOriginSequence" bigint,
            "DeletedCreatedAt" bigint,
            "RestoreHlc" bytea,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_Attachment" PRIMARY KEY ("Id")
        );
        CREATE TABLE "AuditEvent" (
            "Id" uuid NOT NULL,
            "Hlc" bytea NOT NULL,
            "CreatedAt" bigint NOT NULL,
            "Class" text NOT NULL,
            "SiteId" uuid NOT NULL,
            "ActorId" uuid,
            "Action" text NOT NULL,
            "TargetType" text,
            "TargetId" uuid,
            "Details" text NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_AuditEvent" PRIMARY KEY ("Id")
        );
        CREATE TABLE "BackupRecord" (
            "Id" uuid NOT NULL,
            "Step" text NOT NULL,
            "StartedAt" bigint NOT NULL,
            "StartedRunTime" bigint NOT NULL,
            "LeaseExpiresRunTime" bigint NOT NULL,
            "CompletedAt" bigint,
            "Location" text NOT NULL,
            "Manifest" text,
            "Verified" boolean NOT NULL,
            CONSTRAINT "PK_BackupRecord" PRIMARY KEY ("Id")
        );
        CREATE TABLE "Blob" (
            "Hash" text NOT NULL,
            "SizeBytes" bigint NOT NULL,
            "MediaType" text NOT NULL,
            "StoredAt" bigint NOT NULL,
            "CondemnedAt" bigint,
            "CondemnedRunTime" bigint,
            "WithoutGrace" boolean NOT NULL,
            "SweepingAt" bigint,
            CONSTRAINT "PK_Blob" PRIMARY KEY ("Hash")
        );
        CREATE TABLE "BlobPin" (
            "OwnerKind" text NOT NULL,
            "OwnerId" uuid NOT NULL,
            "BlobHash" text NOT NULL,
            "ExpiresAt" bigint NOT NULL,
            "ExpiresRunTime" bigint NOT NULL,
            CONSTRAINT "PK_BlobPin" PRIMARY KEY ("OwnerKind", "OwnerId", "BlobHash")
        );
        CREATE TABLE "BufferedChange" (
            "ChangeId" uuid NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "Sequence" bigint NOT NULL,
            "Reason" text NOT NULL,
            "MissingDependencies" text NOT NULL,
            "ReceivedAt" bigint NOT NULL,
            "BufferedRunTime" bigint NOT NULL,
            CONSTRAINT "PK_BufferedChange" PRIMARY KEY ("ChangeId")
        );
        CREATE TABLE "BufferedDependency" (
            "ChangeId" uuid NOT NULL,
            "Dependency" text NOT NULL,
            CONSTRAINT "PK_BufferedDependency" PRIMARY KEY ("ChangeId", "Dependency")
        );
        CREATE TABLE "Change" (
            "Id" uuid NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "Sequence" bigint NOT NULL,
            "Hlc" bytea NOT NULL,
            "CreatedAt" bigint NOT NULL,
            "StoredAt" bigint NOT NULL,
            "StoredRunTime" bigint NOT NULL,
            "EntityType" text NOT NULL,
            "EntityId" uuid NOT NULL,
            "PurgeScope" text NOT NULL,
            "Operation" text NOT NULL,
            "Payload" text,
            "Dependencies" text NOT NULL,
            "ActorId" uuid,
            "BlobHashes" text NOT NULL,
            "IsStub" boolean NOT NULL,
            "RevisionGraph" text,
            "RemovalVersion" integer,
            "PurgeRoot" text,
            "PurgedRevision" text,
            "Disposition" text,
            CONSTRAINT "PK_Change" PRIMARY KEY ("Id")
        );
        CREATE TABLE "ChangeLogStart" (
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "Sequence" bigint NOT NULL,
            "ChangeId" uuid,
            CONSTRAINT "PK_ChangeLogStart" PRIMARY KEY ("OriginSiteId", "OriginIncarnation")
        );
        CREATE TABLE "Chunk" (
            "Id" uuid NOT NULL,
            "GenerationId" uuid NOT NULL,
            "Ordinal" integer NOT NULL,
            "Text" text NOT NULL,
            "Heading" text NOT NULL,
            "Location" text NOT NULL,
            "TokenCount" integer NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_Chunk" PRIMARY KEY ("Id")
        );
        CREATE TABLE "ChunkingConfiguration" (
            "Id" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "Tokenizer" text NOT NULL,
            "TargetTokens" integer NOT NULL,
            "TokenCap" integer NOT NULL,
            "Overlap" integer NOT NULL,
            "CreatedAt" bigint NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_ChunkingConfiguration" PRIMARY KEY ("Id")
        );
        CREATE TABLE "Conversation" (
            "Id" uuid NOT NULL,
            "OwnerId" uuid NOT NULL,
            "Kind" text NOT NULL,
            "Title" text NOT NULL,
            "ProjectScope" text,
            "CreatedAt" bigint NOT NULL,
            "CreatedHlc" bytea NOT NULL,
            "FieldHlcs" text NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_Conversation" PRIMARY KEY ("Id")
        );
        CREATE TABLE "DerivationGeneration" (
            "Id" uuid NOT NULL,
            "Source" text NOT NULL,
            "SourceRoot" text NOT NULL,
            "ExtractorVersion" integer NOT NULL,
            "ChunkerVersion" integer NOT NULL,
            "ConfigId" uuid NOT NULL,
            "OutputHash" text NOT NULL,
            "PublishedBySiteId" uuid NOT NULL,
            "CreatedAt" bigint NOT NULL,
            "Hlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_DerivationGeneration" PRIMARY KEY ("Id")
        );
        CREATE TABLE "Document" (
            "Id" uuid NOT NULL,
            "ProjectId" uuid NOT NULL,
            "ProjectIdOriginSiteId" uuid NOT NULL,
            "ProjectIdOriginIncarnation" uuid NOT NULL,
            "ProjectIdOriginSequence" bigint NOT NULL,
            "FolderPath" text NOT NULL,
            "Title" text NOT NULL,
            "FieldHlcs" text NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "Deletes" text NOT NULL,
            "RestoreHlc" bytea,
            "IsDeleteConflicted" boolean NOT NULL,
            "IsDeleted" boolean NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_Document" PRIMARY KEY ("Id")
        );
        CREATE TABLE "DocumentVersion" (
            "Id" uuid NOT NULL,
            "DocumentId" uuid NOT NULL,
            "ParentVersionId" uuid,
            "MergedFromVersionIds" text NOT NULL,
            "BlobHash" text,
            "FileName" text,
            "MediaType" text,
            "SizeBytes" bigint,
            "Comment" text,
            "UploaderId" uuid,
            "CreatedAt" bigint,
            "Hlc" bytea NOT NULL,
            "IsStub" boolean NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_DocumentVersion" PRIMARY KEY ("Id")
        );
        CREATE TABLE "DueEmbedding" (
            "Source" text NOT NULL,
            "SpaceId" uuid NOT NULL,
            "QueuedAt" bigint NOT NULL,
            CONSTRAINT "PK_DueEmbedding" PRIMARY KEY ("Source", "SpaceId")
        );
        CREATE TABLE "Embedding" (
            "Id" uuid NOT NULL,
            "ChunkId" uuid NOT NULL,
            "EmbeddingSpaceId" uuid NOT NULL,
            "GenerationId" uuid NOT NULL,
            "OutputHash" text NOT NULL,
            "Vector" bytea NOT NULL,
            "Hlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_Embedding" PRIMARY KEY ("Id")
        );
        CREATE TABLE "EmbeddingSpace" (
            "Id" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "Backend" text NOT NULL,
            "ModelIdentity" text NOT NULL,
            "Settings" text NOT NULL,
            "Dimensions" integer NOT NULL,
            "ProbeVectors" text NOT NULL,
            "ProbeSiteId" uuid NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_EmbeddingSpace" PRIMARY KEY ("Id")
        );
        CREATE TABLE "GenerationStore" (
            "GenerationId" uuid NOT NULL,
            "Source" text NOT NULL,
            "ChunksPresent" boolean NOT NULL,
            "InactiveSince" bigint,
            "InactiveSinceRunTime" bigint,
            "HeldSinceRunTime" bigint NOT NULL,
            "DerivedHash" text,
            "PeerLacksChunks" boolean NOT NULL,
            "OutputDiffered" boolean NOT NULL,
            CONSTRAINT "PK_GenerationStore" PRIMARY KEY ("GenerationId")
        );
        CREATE TABLE "GlobalSetting" (
            "Id" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "Key" text NOT NULL,
            "Value" text NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_GlobalSetting" PRIMARY KEY ("Id")
        );
        CREATE TABLE "IndexChange" (
            "Sequence" bigint NOT NULL,
            "Kind" text NOT NULL,
            "Target" text NOT NULL,
            "CreatedAt" bigint NOT NULL,
            CONSTRAINT "PK_IndexChange" PRIMARY KEY ("Sequence")
        );
        CREATE TABLE "IndexCursor" (
            "Consumer" text NOT NULL,
            "Sequence" bigint NOT NULL,
            "UpdatedAt" bigint NOT NULL,
            CONSTRAINT "PK_IndexCursor" PRIMARY KEY ("Consumer")
        );
        CREATE TABLE "IngestionState" (
            "Source" text NOT NULL,
            "Extraction" text NOT NULL,
            "ExtractorVersion" integer NOT NULL,
            "LexicallyIndexed" boolean NOT NULL,
            "Error" text,
            "UpdatedAt" bigint NOT NULL,
            CONSTRAINT "PK_IngestionState" PRIMARY KEY ("Source")
        );
        CREATE TABLE "Job" (
            "Id" uuid NOT NULL,
            "Type" text NOT NULL,
            "Payload" text NOT NULL,
            "Status" text NOT NULL,
            "LeaseOwner" text,
            "LeaseToken" bigint NOT NULL,
            "LeaseExpiresRunTime" bigint,
            "Attempts" integer NOT NULL,
            "RunAfterRunTime" bigint NOT NULL,
            "CreatedAt" bigint NOT NULL,
            "FinishedAt" bigint,
            "Error" text,
            CONSTRAINT "PK_Job" PRIMARY KEY ("Id")
        );
        CREATE TABLE "Label" (
            "Id" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "Name" text NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_Label" PRIMARY KEY ("Id")
        );
        CREATE TABLE "LabelAssignment" (
            "Id" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "LabelId" uuid NOT NULL,
            "Target" text NOT NULL,
            "IsAssigned" boolean NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_LabelAssignment" PRIMARY KEY ("Id")
        );
        CREATE TABLE "LocalCredential" (
            "PrincipalId" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "SignInName" text,
            "PasswordHash" text NOT NULL,
            "IsEnabled" boolean NOT NULL,
            "IsBreakGlass" boolean NOT NULL,
            "MustChangePassword" boolean NOT NULL,
            "FieldHlcs" text NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_LocalCredential" PRIMARY KEY ("PrincipalId")
        );
        CREATE TABLE "LocalGroupMembership" (
            "Id" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "GroupId" uuid NOT NULL,
            "MemberId" uuid NOT NULL,
            "IsMember" boolean NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_LocalGroupMembership" PRIMARY KEY ("Id")
        );
        CREATE TABLE "LocalLoginState" (
            "PrincipalId" uuid NOT NULL,
            "FailedCount" integer NOT NULL,
            "LockedUntil" bigint,
            "LastLoginAt" bigint,
            "RequireReset" boolean NOT NULL,
            CONSTRAINT "PK_LocalLoginState" PRIMARY KEY ("PrincipalId")
        );
        CREATE TABLE "Message" (
            "Id" uuid NOT NULL,
            "ConversationId" uuid NOT NULL,
            "Role" text NOT NULL,
            "Content" text,
            "IsRedacted" boolean NOT NULL,
            "CreatedAt" bigint NOT NULL,
            "Hlc" bytea NOT NULL,
            "AuthorId" uuid,
            "ModelProfileId" uuid,
            "InReplyToId" uuid,
            "Outcome" text NOT NULL,
            "PromptSources" text NOT NULL,
            "Citations" text NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_Message" PRIMARY KEY ("Id")
        );
        CREATE TABLE "ModelProfile" (
            "Id" uuid NOT NULL,
            "Name" text NOT NULL,
            "Role" text NOT NULL,
            "Backend" text NOT NULL,
            "ModelIdentity" text NOT NULL,
            "EmbeddingSpaceId" uuid,
            "IsRetired" boolean NOT NULL,
            "IdentityVerified" boolean NOT NULL,
            "FieldHlcs" text NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_ModelProfile" PRIMARY KEY ("Id")
        );
        CREATE TABLE "ModelProfileAccess" (
            "ProfileId" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "IsRestricted" boolean NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_ModelProfileAccess" PRIMARY KEY ("ProfileId")
        );
        CREATE TABLE "ModelProfileAccessEntry" (
            "Id" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "ProfileId" uuid NOT NULL,
            "PrincipalId" uuid NOT NULL,
            "IsAllowed" boolean NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_ModelProfileAccessEntry" PRIMARY KEY ("Id")
        );
        CREATE TABLE "Page" (
            "Id" uuid NOT NULL,
            "ProjectId" uuid NOT NULL,
            "ProjectIdOriginSiteId" uuid NOT NULL,
            "ProjectIdOriginIncarnation" uuid NOT NULL,
            "ProjectIdOriginSequence" bigint NOT NULL,
            "RequestedParentId" uuid,
            "Title" text NOT NULL,
            "Position" text NOT NULL,
            "FieldHlcs" text NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "Deletes" text NOT NULL,
            "RestoreHlc" bytea,
            "IsDeleteConflicted" boolean NOT NULL,
            "IsDeleted" boolean NOT NULL,
            "IsDisplaced" boolean NOT NULL,
            "ParentPageId" uuid,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_Page" PRIMARY KEY ("Id")
        );
        CREATE TABLE "PageRevision" (
            "Id" uuid NOT NULL,
            "PageId" uuid NOT NULL,
            "ParentRevisionId" uuid,
            "MergedFromRevisionIds" text NOT NULL,
            "AuthorId" uuid,
            "CreatedAt" bigint,
            "Hlc" bytea NOT NULL,
            "Markdown" text,
            "Summary" text,
            "IsStub" boolean NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_PageRevision" PRIMARY KEY ("Id")
        );
        CREATE TABLE "PendingIncarnations" (
            "SiteId" uuid NOT NULL,
            "Number" bigint NOT NULL,
            "Incarnations" text NOT NULL,
            CONSTRAINT "PK_PendingIncarnations" PRIMARY KEY ("SiteId", "Number")
        );
        CREATE TABLE "Principal" (
            "Id" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "Kind" text NOT NULL,
            "DisplayName" text NOT NULL,
            "IdentityProvider" text,
            "Realm" text,
            "ExternalId" text,
            "IsDisabled" boolean NOT NULL,
            "FieldHlcs" text NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_Principal" PRIMARY KEY ("Id")
        );
        CREATE TABLE "Project" (
            "Id" uuid NOT NULL,
            "RequestedKey" text NOT NULL,
            "Name" text NOT NULL,
            "Description" text NOT NULL,
            "Visibility" text NOT NULL,
            "IsArchived" boolean NOT NULL,
            "FieldHlcs" text NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "Deletes" text NOT NULL,
            "RestoreHlc" bytea,
            "HasUnseenContent" boolean NOT NULL,
            "IsDeleted" boolean NOT NULL,
            "Key" text,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_Project" PRIMARY KEY ("Id")
        );
        CREATE TABLE "ProjectMembership" (
            "Id" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "ProjectId" uuid NOT NULL,
            "PrincipalId" uuid NOT NULL,
            "Role" text NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_ProjectMembership" PRIMARY KEY ("Id")
        );
        CREATE TABLE "ProjectModelPolicy" (
            "ProjectId" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "IsRestricted" boolean NOT NULL,
            "DefaultProfileId" uuid,
            "FieldHlcs" text NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_ProjectModelPolicy" PRIMARY KEY ("ProjectId")
        );
        CREATE TABLE "ProjectModelPolicyEntry" (
            "Id" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "ProjectId" uuid NOT NULL,
            "ProfileId" uuid NOT NULL,
            "IsAllowed" boolean NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_ProjectModelPolicyEntry" PRIMARY KEY ("Id")
        );
        CREATE TABLE "PurgedEntity" (
            "EntityId" uuid NOT NULL,
            "EntityType" text NOT NULL,
            "Reason" text NOT NULL,
            "PurgedHlc" bytea NOT NULL,
            "ActorId" uuid,
            "Expunged" boolean NOT NULL,
            "ExpungeReason" text,
            "ExpungeActorId" uuid,
            "ExpungeHlc" bytea,
            "StubOwner" text,
            "StubParent" uuid,
            "StubMergedFrom" text,
            "StubHlc" bytea,
            "StubOriginSiteId" uuid,
            "StubOriginIncarnation" uuid,
            "StubOriginSequence" bigint,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_PurgedEntity" PRIMARY KEY ("EntityId")
        );
        CREATE TABLE "Receipt" (
            "Kind" text NOT NULL,
            "Key" text NOT NULL,
            "AuditClass" text,
            "StoredAt" bigint NOT NULL,
            "StoredRunTime" bigint NOT NULL,
            CONSTRAINT "PK_Receipt" PRIMARY KEY ("Kind", "Key")
        );
        CREATE TABLE "RejectedChange" (
            "ChangeId" uuid NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "Sequence" bigint NOT NULL,
            "Hlc" bytea NOT NULL,
            "EntityType" text NOT NULL,
            "EntityId" uuid NOT NULL,
            "Operation" text NOT NULL,
            "Reason" text NOT NULL,
            "RejectedAt" bigint NOT NULL,
            CONSTRAINT "PK_RejectedChange" PRIMARY KEY ("ChangeId")
        );
        CREATE TABLE "ReplicationCursor" (
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "ReceivedSequence" bigint NOT NULL,
            "ReceivedChangeId" uuid,
            "AppliedWatermark" bigint NOT NULL,
            "AppliedCreatedAt" bigint,
            CONSTRAINT "PK_ReplicationCursor" PRIMARY KEY ("OriginSiteId", "OriginIncarnation")
        );
        CREATE TABLE "ReplicationPeer" (
            "SiteId" uuid NOT NULL,
            "IsEnabled" boolean NOT NULL,
            "RegisteredAt" bigint NOT NULL,
            "DeregisteredAt" bigint,
            "LastSuccessAt" bigint,
            "LastSuccessRunTime" bigint,
            "LastSuccessIncarnation" uuid,
            "LastSuccessAnsweredBy" uuid,
            "LastError" text,
            "FencedAsDeregistered" boolean NOT NULL,
            "LastReportedWatermarks" text NOT NULL,
            "WatermarksReportedBy" uuid,
            "WatermarksRecordedUnder" uuid,
            "LastReportedHeads" text NOT NULL,
            "LastReportedRuleVersion" integer,
            "LastReportedMinimumRuleVersion" integer,
            "LastReportedIncarnations" text NOT NULL,
            "OlderInstancesServeFrom" text NOT NULL,
            "PurgedSinceDeregistered" bigint NOT NULL,
            CONSTRAINT "PK_ReplicationPeer" PRIMARY KEY ("SiteId")
        );
        CREATE TABLE "RoleAssignment" (
            "Id" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "SubjectKind" text NOT NULL,
            "SubjectId" uuid NOT NULL,
            "SystemRole" text NOT NULL,
            "IsRevoked" boolean NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_RoleAssignment" PRIMARY KEY ("Id")
        );
        CREATE TABLE "RowRemoval" (
            "Number" bigint NOT NULL,
            "Table" text NOT NULL,
            "Row" text NOT NULL,
            "Cause" text NOT NULL,
            "PurgedEntity" text,
            "Owner" text,
            "Stub" text,
            CONSTRAINT "PK_RowRemoval" PRIMARY KEY ("Number")
        );
        CREATE TABLE "Session" (
            "Id" uuid NOT NULL,
            "SecretHash" text NOT NULL,
            "PrincipalId" uuid NOT NULL,
            "Method" text NOT NULL,
            "CreatedAt" bigint NOT NULL,
            "LastSeenAt" bigint NOT NULL,
            "AccountHlcs" text NOT NULL,
            CONSTRAINT "PK_Session" PRIMARY KEY ("Id")
        );
        CREATE TABLE "Site" (
            "Id" uuid NOT NULL,
            "OriginHlc" bytea NOT NULL,
            "Name" text NOT NULL,
            "CreatedAt" bigint NOT NULL,
            "CurrentIncarnation" uuid NOT NULL,
            "CurrentIncarnationHlc" bytea NOT NULL,
            "RetiredIncarnations" text NOT NULL,
            "ServedEmbeddingSpaces" text NOT NULL,
            "FieldHlcs" text NOT NULL,
            "UpdatedHlc" bytea NOT NULL,
            "OriginSiteId" uuid NOT NULL,
            "OriginIncarnation" uuid NOT NULL,
            "OriginSequence" bigint NOT NULL,
            CONSTRAINT "PK_Site" PRIMARY KEY ("Id")
        );
        CREATE TABLE "SiteCounter" (
            "SiteId" uuid NOT NULL,
            "Incarnation" uuid,
            "NextSequence" bigint NOT NULL,
            "NextIndexSequence" bigint NOT NULL,
            "LastHlc" bytea,
            "LastStampedHlc" bytea,
            "LastHlcBoot" uuid,
            "LastHlcBootClock" bigint,
            "CorroboratedWallClock" bigint,
            "CorroboratedBoot" uuid,
            "CorroboratedBootClock" bigint,
            "AcceptedWallClock" bigint,
            "AcceptedBoot" uuid,
            "AcceptedBootClock" bigint,
            "ClockAheadOrigin" uuid,
            "RunTime" bigint NOT NULL,
            "WebInstanceId" uuid,
            CONSTRAINT "PK_SiteCounter" PRIMARY KEY ("SiteId")
        );
        CREATE TABLE "SiteEmbeddingSpaceState" (
            "SpaceId" uuid NOT NULL,
            "ProfileId" uuid NOT NULL,
            "Role" text NOT NULL,
            "UpdatedAt" bigint NOT NULL,
            CONSTRAINT "PK_SiteEmbeddingSpaceState" PRIMARY KEY ("SpaceId")
        );
        CREATE TABLE "SiteState" (
            "SiteId" uuid NOT NULL,
            "Mode" text NOT NULL,
            "RestorePhase" text,
            "Loaded" text,
            "Exporter" uuid,
            "Rejoin" boolean NOT NULL,
            "OpenDegradedIfUnreachable" boolean NOT NULL,
            "KeepSiteCredentials" boolean NOT NULL,
            "MarkPending" boolean NOT NULL,
            "MarkGivenBy" uuid,
            "PrunedHistory" boolean NOT NULL,
            "PrunedHistoryPeer" uuid,
            "HighWaterMark" text NOT NULL,
            "GoneBack" boolean NOT NULL,
            "GoneBackPeer" uuid,
            "PeerToRegister" uuid,
            "PeerReportedBy" uuid,
            "PeerReportedHeads" text NOT NULL,
            "PeerReportedWaiting" text NOT NULL,
            "PeerReportedUnknown" text NOT NULL,
            "OpenedOver" text NOT NULL,
            "OlderPeerAnswered" boolean NOT NULL,
            "PartedStreams" text NOT NULL,
            "FencedAsDeregisteredWithoutPeerRow" boolean NOT NULL,
            "LastAnsweredDeregisteredWithoutPeerRow" boolean NOT NULL,
            "LastReportedIncarnationsWithoutPeerRow" text,
            "AdoptionRefusal" text,
            "ProjectionRuleVersion" integer,
            CONSTRAINT "PK_SiteState" PRIMARY KEY ("SiteId")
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
