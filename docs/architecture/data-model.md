# Data Model

This document describes the domain model and how it maps to storage. The model is designed around
four rules that make multi-site replication tractable:

1. **Globally unique identifiers without coordination.** Every row has a UUID v7 primary key
   generated at the site that created it, except derived rows (chunks) whose identifiers are
   deterministic hashes so that re-derivation anywhere yields the same identifier.
2. **Append-only where it matters.** Page revisions, document versions, blobs, messages and audit
   events are immutable once written. Only small "pointer" rows (current revision, membership,
   metadata) are mutable.
3. **Every mutable row is a last-writer-wins register.** It stores the hybrid logical clock
   (`UpdatedHlc`) of the write that last changed it, so an applier can decide deterministically
   whether an incoming change is newer.
4. **Every mutation is recorded as a change.** The `Change` table is the replication log and is
   written in the same transaction as the rows it describes.

## Entity relationship diagram

```mermaid
erDiagram
    Site ||--o{ Change : originates
    Project ||--o{ Page : contains
    Project ||--o{ Document : contains
    Project ||--o{ ProjectMembership : has
    Principal ||--o{ ProjectMembership : holds
    Principal ||--o{ GroupMembership : "member of"
    Principal ||--o{ PersonalAccessToken : owns
    Page ||--o{ PageRevision : "has history"
    Page }o--o| Page : "parent"
    Document ||--o{ DocumentVersion : "has history"
    DocumentVersion }o--|| Blob : "stored as"
    PageRevision ||--o{ Chunk : "extracted into"
    DocumentVersion ||--o{ Chunk : "extracted into"
    Attachment ||--o{ Chunk : "extracted into"
    Chunk ||--o{ Embedding : "vectorised by model"
    Principal ||--o{ Conversation : owns
    Conversation ||--o{ Message : contains
    Message ||--o{ Citation : references
    Page ||--o{ Attachment : has
    Attachment }o--|| Blob : "stored as"
```

## Entities

### Identity

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Principal` | `Id`, `Kind` (User, Group), `DisplayName`, `ExternalId`, `IdentityProvider`, `IsDisabled`, `UpdatedHlc` | A user or group. `ExternalId` is the stable directory identifier (for AD the `objectGUID`; for groups the SID is also stored because `tokenGroups` returns SIDs), so the same person resolves to the same principal at every site. Replicated. |
| `GroupMembership` | `GroupId`, `MemberId`, `Source`, `RefreshedAt` | **Site-local cache** of directory group membership, re-derived at each site at login and by the periodic sync. Not replicated: both sites would otherwise re-derive and re-replicate identical rows every few minutes. Local (non-directory) group membership is a separate replicated table, `LocalGroupMembership`. |
| `UserProfile` | `PrincipalId`, `Email`, `Preferences`, `LastSeenAt` | Site-local details that do not need to replicate. |
| `PersonalAccessToken` | `Id`, `PrincipalId`, `Name`, `TokenHash`, `Scopes`, `ExpiresAt`, `RevokedAt` | Site-local; a token is issued by and valid at one site. |

### Portal

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Project` | `Id`, `Key` (short slug), `Name`, `Description`, `Visibility` (Private, Internal), `IsArchived`, `IsDeleted`, `FieldHlcs`, `UpdatedHlc` | `Internal` projects are readable by every authenticated user. `Key` is unique across sites; collisions are resolved by suffixing the later-created project (see replication). `IsArchived` hides a project from navigation but keeps it readable to members; `IsDeleted` is a tombstone (project and all contents become inaccessible, hard-deleted by retention). |
| `ProjectMembership` | `ProjectId`, `PrincipalId`, `Role`, `UpdatedHlc` | Role is one of Viewer, Contributor, Editor, Admin. |
| `Page` | `Id`, `ProjectId`, `ParentPageId`, `Slug`, `Title`, `CurrentRevisionId`, `Position`, `IsDeleted`, `DeletedAt`, `HasConflict`, `FieldHlcs`, `UpdatedHlc` | The tree node. `FieldHlcs` is a small JSON map of field name to HLC for independently merged fields (`ParentPageId`, `Slug`, `Title`, `Position`). Moving a page to another project rewrites `ProjectId` on the page **and on all its chunks** in one transaction. |
| `PageRevision` | `Id`, `PageId`, `ParentRevisionId`, `MergedFromRevisionId`, `AuthorId`, `CreatedAt`, `Hlc`, `Markdown`, `Summary` | Immutable. `ParentRevisionId` forms a history graph, which is how concurrent edits at two sites are detected; `MergedFromRevisionId` records the second parent of a conflict resolution. |
| `Attachment` | `Id`, `PageId`, `BlobHash`, `FileName`, `MediaType`, `IsDeleted` | Files embedded in or attached to pages. |
| `Document` | `Id`, `ProjectId`, `FolderPath`, `Title`, `CurrentVersionId`, `IsDeleted`, `HasConflict`, `FieldHlcs`, `UpdatedHlc` | An uploaded file with a version history. Same move rule as pages. |
| `DocumentVersion` | `Id`, `DocumentId`, `ParentVersionId`, `BlobHash`, `FileName`, `MediaType`, `SizeBytes`, `UploaderId`, `CreatedAt`, `Hlc`, `Comment` | Immutable. |
| `Label` / `LabelAssignment` | `Name`, target entity, `UpdatedHlc` | Free-form tags on pages and documents. |

### Content derived for search and retrieval

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Blob` | `Hash` (SHA-256), `SizeBytes`, `MediaType`, `CreatedAt` | Metadata row; bytes live in the blob store. There is no replicated reference count: references are derived by query when the garbage collector runs. |
| `Chunk` | `Id` (deterministic: SHA-256 of `SourceId`, `ChunkerVersion`, `Ordinal`), `SourceKind` (PageRevision, DocumentVersion, Attachment), `SourceId`, `ProjectId`, `Ordinal`, `Text`, `Heading`, `Location` (page number, block id, byte offsets), `TokenCount`, `ChunkerVersion` | `ProjectId` is denormalised so that access filtering is a single predicate, and is rewritten when the parent moves projects. Deterministic identifiers make ingestion idempotent at any site. |
| `Embedding` | `ChunkId`, `ModelId`, `Vector` (binary: float16 or int8 array in a `bytea`/BLOB column), `Dimensions` | One row per chunk per embedding model. Replicated; a site uses only rows matching its configured model. |
| `IngestionState` | `SourceId`, `Status`, `ExtractorVersion`, `ChunkerVersion`, `EmbeddingModelId`, `Error`, `UpdatedAt` | Site-local. Lets a site re-ingest when extractor logic or the embedding model changes. |
| Full-text index | PostgreSQL `tsvector` column on `Chunk` or SQLite FTS5 virtual table | Site-local derived data. |

### Assistant

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Conversation` | `Id`, `OwnerId`, `Title`, `ProjectScope` (list of project ids, or "all accessible"), `ModelProfileId`, `CreatedAt`, `UpdatedHlc` | Private to its owner. |
| `Message` | `Id`, `ConversationId`, `Role` (User, Assistant, System), `Content`, `CreatedAt`, `Hlc`, `TokenUsage` | Immutable. |
| `Citation` | `MessageId`, `Index`, `SourceKind`, `SourceId` (revision or version id), `Location`, `QuotedText`, `Score` | Stored by source and location rather than by chunk id, so that re-chunking after an extractor upgrade does not leave citations dangling. `QuotedText` lets the UI highlight the passage even if the location scheme changes. |
| `ModelProfile` | `Id`, `Name`, `Backend`, `Role` (Chat, Embedding, Rerank), `ContextLength`, `Parameters`, `IsDefault`, `UpdatedHlc` | Replicated so project settings can refer to a profile by id; the concrete model file, endpoint and GPU assignment are site-local overrides (`ModelAssignment`). |

### Platform

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Site` | `Id`, `Name`, `PublicAddress`, `CreatedAt`, `CurrentEpoch` | One row per site in the mesh; replicated. |
| `SiteCounter` | `SiteId`, `Epoch`, `NextSequence` | Site-local. The single row from which `Change.Sequence` is allocated under a row lock. |
| `ReplicationPeer` | `SiteId`, `ReplicationUrl`, `IssuerAndSubject`, `PinnedThumbprints`, `IsEnabled`, `LastSuccessAt`, `LastError`, `LastReportedCursors` | Site-local. `LastReportedCursors` is what the peer last acknowledged, used for log retention. |
| `ReplicationCursor` | `OriginSiteId`, `OriginEpoch`, `LastAppliedSequence` | Site-local: how far this site has applied each origin epoch. |
| `Change` | `Id`, `OriginSiteId`, `OriginEpoch`, `Sequence`, `Hlc`, `EntityType`, `EntityId`, `Operation`, `Payload` (JSON), `ActorId`, `BlobHashes` | The replication log. |
| `Job` | `Id`, `Type`, `Payload`, `Status`, `LeaseOwner`, `LeaseExpiresAt`, `Attempts`, `RunAfter` | Site-local work queue. Leasing is portable across providers: `UPDATE ... WHERE Status = 'Queued' OR LeaseExpiresAt < now` with a row-count check, no provider-specific locking. |
| `AuditEvent` | `Id`, `Hlc`, `SiteId`, `ActorId`, `Action`, `TargetType`, `TargetId`, `Details` | Immutable, replicated. |
| `Setting` | `Key`, `Value`, `Scope` (Site, Global), `UpdatedHlc` | Global settings replicate; site settings do not. |
| `BackupRecord` | `Id`, `StartedAt`, `CompletedAt`, `Location`, `Manifest`, `Verified` | Site-local. |

## Replicated versus site-local tables

| Replicated | Site-local |
|------------|------------|
| Principal, LocalGroupMembership, Project, ProjectMembership, Page, PageRevision, Attachment, Document, DocumentVersion, Label, Blob (metadata), Chunk, Embedding, Conversation, Message, Citation, ModelProfile, Site, AuditEvent, Setting (Global) | GroupMembership (directory cache), UserProfile, PersonalAccessToken, IngestionState, full-text index, SiteCounter, ReplicationPeer, ReplicationCursor, Job, BackupRecord, ModelAssignment, Setting (Site) |

Chunks and embeddings are produced at the origin site of a revision or version and replicated as
one `ChunksReplaced` change per source version, so peers do not re-extract every document. A site
may still re-derive them (after an extractor upgrade, or with a different embedding model), and
because chunk identifiers are deterministic the result is the same rows. The full-text index is
always built locally because it is engine-specific.

## Storage mapping

- **EF Core** owns the schema with one model and two providers (Npgsql, SQLite). Provider-specific
  features are isolated behind small interfaces:
  - `IFullTextIndex`: `tsvector` with GIN index on PostgreSQL; FTS5 on SQLite.
  - `IVectorStore`: in-process index loaded from the `Embedding` table on both providers; an
    optional `pgvector` implementation when the extension is available.
  - `ISequenceAllocator`: the `SiteCounter` update, which differs only in `RETURNING` support.
- No array columns or other provider-only types in the core model; vectors and HLC maps are stored
  as binary or JSON.
- **Migrations** are generated per provider and shipped in the bundle; the application applies them
  on start-up when configured to, otherwise the CLI applies them.
- **JSON columns** (`Payload`, `Parameters`, `Preferences`, `FieldHlcs`) use `System.Text.Json`.
- **Blobs** live under `<data-root>/blobs/<first 2 hex>/<next 2 hex>/<sha256>` with an adjacent
  `.meta` file. The `Blob` table is the index over them.
- **SQLite specifics:** WAL journal mode, a `busy_timeout`, all writes funnelled through one
  in-process writer queue, and the data root must be on a local disk (never a network share). The
  separate `--worker` process mode is PostgreSQL-only.

## Sizing assumptions

| Quantity | Design point | Comfortable ceiling (single site, PostgreSQL) |
|----------|-------------|-----------------------------------------------|
| Documents | 10,000 | 1,000,000 |
| Chunks | 1,000,000 | 10,000,000 in-process (RAM-bound: about 1.5 KB per chunk at 768 dimensions in float16); beyond that, `pgvector` |
| Embedding storage (768 dims, float16) | 1.5 GB | scales linearly |
| Concurrent users | 50 | 500 per site |
| Blob store | 100 GB | limited by disk |

SQLite is recommended only up to roughly 100,000 chunks and a handful of concurrent writers.
