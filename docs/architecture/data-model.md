# Data Model

This document describes the domain model and how it maps to storage. The model is designed around
three rules that make multi-site replication tractable:

1. **Globally unique identifiers without coordination.** Every row has a UUID v7 primary key
   generated at the site that created it.
2. **Append-only where it matters.** Page revisions, document versions, blobs, messages and audit
   events are immutable once written. Only small "pointer" rows (current revision, membership,
   metadata) are mutable.
3. **Every mutation is recorded as a change.** The `Change` table is the replication log and is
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
    Page ||--o{ PageRevision : "has history"
    Page }o--o| Page : "parent"
    Document ||--o{ DocumentVersion : "has history"
    DocumentVersion }o--|| Blob : "stored as"
    PageRevision ||--o{ Chunk : "extracted into"
    DocumentVersion ||--o{ Chunk : "extracted into"
    Chunk ||--o{ Embedding : "vectorised by model"
    Principal ||--o{ Conversation : owns
    Conversation ||--o{ Message : contains
    Message ||--o{ Citation : references
    Citation }o--|| Chunk : "points at"
    Page ||--o{ Attachment : has
    Attachment }o--|| Blob : "stored as"
```

## Entities

### Identity

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Principal` | `Id`, `Kind` (User, Group), `DisplayName`, `ExternalId`, `IdentityProvider`, `IsDisabled` | A user or group. `ExternalId` is the stable directory identifier (for AD the `objectGUID`), so the same person resolves to the same principal at every site. |
| `GroupMembership` | `GroupId`, `MemberId`, `Source` | Cached from the directory at login and by periodic sync; also holds local group membership. |
| `UserProfile` | `PrincipalId`, `Email`, `Preferences`, `LastSeenAt` | Site-local details that do not need to replicate, kept separate from `Principal`. |

### Portal

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Project` | `Id`, `Key` (short slug), `Name`, `Description`, `Visibility` (Private, Internal), `IsArchived` | `Internal` projects are readable by every authenticated user. `Key` is unique across sites; uniqueness conflicts are resolved by renaming the later-created project (see replication). |
| `ProjectMembership` | `ProjectId`, `PrincipalId`, `Role` | Role is one of Viewer, Contributor, Editor, Admin. |
| `Page` | `Id`, `ProjectId`, `ParentPageId`, `Slug`, `Title`, `CurrentRevisionId`, `Position`, `IsDeleted`, `DeletedAt` | The tree node. `IsDeleted` is a tombstone; hard deletion happens by retention job. |
| `PageRevision` | `Id`, `PageId`, `ParentRevisionId`, `AuthorId`, `CreatedAt`, `Markdown`, `Summary` | Immutable. `ParentRevisionId` forms a history graph, which is how concurrent edits at two sites are detected. |
| `Attachment` | `Id`, `PageId`, `BlobHash`, `FileName`, `MediaType` | Files embedded in or attached to pages. |
| `Document` | `Id`, `ProjectId`, `FolderPath`, `Title`, `CurrentVersionId`, `IsDeleted` | An uploaded file with a version history. |
| `DocumentVersion` | `Id`, `DocumentId`, `ParentVersionId`, `BlobHash`, `FileName`, `MediaType`, `SizeBytes`, `UploaderId`, `CreatedAt`, `Comment` | Immutable. |
| `Label` / `LabelAssignment` | `Name`, target entity | Free-form tags on pages and documents. |

### Content derived for search and retrieval

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Blob` | `Hash` (SHA-256), `SizeBytes`, `MediaType`, `CreatedAt`, `ReferenceCount` | Metadata row; bytes live in the blob store. |
| `Chunk` | `Id`, `SourceKind` (PageRevision, DocumentVersion), `SourceId`, `ProjectId`, `Ordinal`, `Text`, `Heading`, `Location` (page number, byte offsets), `TokenCount` | `ProjectId` is denormalised so that access filtering is a single predicate. |
| `Embedding` | `ChunkId`, `ModelId`, `Vector` (float32 array), `Dimensions` | One row per chunk per embedding model. Replicated; a site uses only rows matching its configured model. |
| `IngestionState` | `SourceId`, `Status`, `ExtractorVersion`, `ChunkerVersion`, `Error`, `UpdatedAt` | Site-local. Lets a site re-ingest when extractor logic changes. |
| Full-text index | PostgreSQL `tsvector` column on `Chunk` or SQLite FTS5 virtual table | Site-local derived data. |

### Assistant

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Conversation` | `Id`, `OwnerId`, `Title`, `ProjectScope` (list of project ids, or "all accessible"), `ModelProfileId`, `CreatedAt` | Private to its owner. |
| `Message` | `Id`, `ConversationId`, `Role` (User, Assistant, System), `Content`, `CreatedAt`, `TokenUsage` | Immutable. |
| `Citation` | `MessageId`, `Index`, `ChunkId`, `Score` | What the answer was grounded on. |
| `ModelProfile` | `Id`, `Name`, `Backend`, `ModelFile` or `EndpointUrl`, `Role` (Chat, Embedding), `ContextLength`, `Parameters`, `IsDefault` | Replicated so project settings can refer to a profile by id; the concrete file path and GPU assignment are site-local overrides. |

### Platform

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Site` | `Id`, `Name`, `PublicAddress`, `CreatedAt` | One row per site in the mesh; replicated. |
| `ReplicationPeer` | `SiteId`, `ReplicationUrl`, `CertificateThumbprint`, `IsEnabled`, `LastSuccessAt`, `LastError` | Site-local. |
| `ReplicationCursor` | `OriginSiteId`, `LastAppliedSequence` | Site-local: how far this site has applied each origin's changes. |
| `Change` | `Id`, `OriginSiteId`, `Sequence`, `Hlc`, `EntityType`, `EntityId`, `Operation`, `Payload` (JSON), `ActorId`, `BlobHashes` | The replication log. `Sequence` is per-origin monotonic. |
| `Job` | `Id`, `Type`, `Payload`, `Status`, `LeaseExpiresAt`, `Attempts`, `RunAfter` | Site-local work queue. |
| `AuditEvent` | `Id`, `Hlc`, `SiteId`, `ActorId`, `Action`, `TargetType`, `TargetId`, `Details` | Immutable, replicated. |
| `Setting` | `Key`, `Value`, `Scope` (Site, Global) | Global settings replicate; site settings do not. |
| `BackupRecord` | `Id`, `StartedAt`, `CompletedAt`, `Location`, `Manifest`, `Verified` | Site-local. |

## Replicated versus site-local tables

| Replicated | Site-local |
|------------|------------|
| Principal, GroupMembership, Project, ProjectMembership, Page, PageRevision, Attachment, Document, DocumentVersion, Label, Blob (metadata), Chunk, Embedding, Conversation, Message, Citation, ModelProfile, Site, AuditEvent, Setting (Global) | UserProfile, IngestionState, full-text index, ReplicationPeer, ReplicationCursor, Job, BackupRecord, Setting (Site) |

Chunks and embeddings are replicated to save every site from re-extracting every document, but
each site may also regenerate them (for example after an extractor upgrade or with a different
embedding model). The full-text index is always built locally because it is engine-specific.

## Storage mapping

- **EF Core** owns the schema with one model and two providers (Npgsql, SQLite). Provider-specific
  features are isolated behind small interfaces:
  - `IFullTextIndex`: `tsvector` with GIN index on PostgreSQL; FTS5 on SQLite.
  - `IVectorStore`: in-process index loaded from the `Embedding` table on both providers; an
    optional `pgvector` implementation when the extension is available.
- **Migrations** are generated per provider and shipped in the bundle; the application applies them
  on start-up when configured to, otherwise the CLI applies them.
- **JSON columns** (`Payload`, `Parameters`, `Preferences`) use `System.Text.Json`.
- **Blobs** live under `<data-root>/blobs/<first 2 hex>/<next 2 hex>/<sha256>` with an adjacent
  `.meta` file. The `Blob` table is the index over them.

## Sizing assumptions

| Quantity | Design point | Comfortable ceiling (single site, PostgreSQL) |
|----------|-------------|-----------------------------------------------|
| Documents | 10,000 | 1,000,000 |
| Chunks | 1,000,000 | 50,000,000 (vector index moves to pgvector or HNSW) |
| Embedding storage (768 dims, float32) | 3 GB | scales linearly |
| Concurrent users | 50 | 500 per site |
| Blob store | 100 GB | limited by disk |

SQLite is recommended only up to roughly 100,000 chunks and a handful of concurrent writers.
