# Data Model

This document describes the domain model and how it maps to storage. The model is designed around
five rules that make multi-site replication tractable:

1. **Globally unique identifiers without coordination.** Every row created by a user action has a
   UUID v7 primary key generated at the site that created it. Two kinds of row are exceptions
   because they can be created independently at two sites and must be the same row: **directory
   principals**, whose identifier is derived from the provider and external identifier, and
   **derived rows** (chunk generations and chunks), whose identifiers are hashes of their inputs.
2. **Append-only where it matters.** Page revisions, document versions, blobs, derivation
   generations, messages and audit events are immutable once written. Only small "pointer" rows
   (current revision, membership, metadata registers) are mutable.
3. **Every mutable row is a last-writer-wins register.** It stores the hybrid logical clock
   (`UpdatedHlc`) of the write that last changed it, so an applier can decide deterministically
   whether an incoming change is newer.
4. **Structure is a projection, not a register.** The page tree and visible keys are computed
   deterministically from the requested-value registers; they are never repaired in place.
5. **Every mutation is recorded as a change.** The `Change` table is the replication log and is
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
    Page }o--o| Page : "requested parent"
    Document ||--o{ DocumentVersion : "has history"
    DocumentVersion }o--|| Blob : "stored as"
    PageRevision ||--o{ DerivationGeneration : "derived into"
    DocumentVersion ||--o{ DerivationGeneration : "derived into"
    Attachment ||--o{ DerivationGeneration : "derived into"
    DerivationGeneration ||--o{ Chunk : contains
    Chunk ||--o{ Embedding : "vectorised in space"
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
| `Principal` | `Id`, `Kind` (User, Group), `DisplayName`, `ExternalId`, `IdentityProvider`, `Realm`, `IsDisabled`, `UpdatedHlc` | A user or group. For directory principals `Id` is **derived**: a UUID v5-style hash of `(IdentityProvider, Realm, ExternalId)`, where `ExternalId` is the `objectGUID` for AD and `Realm` is the canonical domain name. Two sites that first see the same user while disconnected therefore create the same row, and memberships and conversations created at either site reference the same identifier; on reconnection the two `Create` changes are idempotent. Local principals use UUID v7. Group principals also store their SID. Replicated. |
| `GroupMembership` | `GroupId`, `MemberId`, `Source`, `RefreshedAt` | **Site-local cache** of directory group membership, re-derived at each site at login and by the periodic sync. Not replicated. Local (non-directory) group membership is a separate replicated table, `LocalGroupMembership`. |
| `UserProfile` | `PrincipalId`, `Email`, `Preferences`, `LastSeenAt` | Site-local details that do not need to replicate. |
| `PersonalAccessToken` | `Id`, `PrincipalId`, `Name`, `TokenHash`, `Scopes`, `ExpiresAt`, `RevokedAt` | Site-local; a token is issued by and valid at one site. |

### Portal

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Project` | `Id`, `RequestedKey`, `Key` (projected), `Name`, `Description`, `Visibility` (Private, Internal), `IsArchived`, `IsDeleted`, `FieldHlcs`, `UpdatedHlc` | `Internal` projects are readable by every authenticated user. `RequestedKey` is the register; `Key` is the projection (suffixed on collision by the rule in the replication document). `IsArchived` hides a project from navigation but keeps it readable to members; `IsDeleted` is a tombstone (project and all contents become inaccessible, hard-deleted by retention). |
| `ProjectMembership` | `ProjectId`, `PrincipalId`, `Role`, `UpdatedHlc` | Role is one of Viewer, Contributor, Editor, Admin. |
| `Page` | `Id`, `ProjectId`, `RequestedParentId`, `ParentPageId` (projected), `RequestedSlug`, `Slug` (projected), `Title`, `CurrentRevisionId`, `Position`, `IsDeleted`, `DeletedAt`, `HasConflict`, `IsDisplaced`, `FieldHlcs`, `UpdatedHlc` | The tree node. Requested values are registers with per-field HLCs; projected values are recomputed on apply. `IsDisplaced` marks a page the cycle rule moved to the root. Moving a page to another project rewrites `ProjectId` on the page; chunks do not store project ownership (see below). |
| `PageRevision` | `Id`, `PageId`, `ParentRevisionId`, `MergedFromRevisionId`, `AuthorId`, `CreatedAt`, `Hlc`, `Markdown`, `Summary` | Immutable. `ParentRevisionId` forms a history graph, which is how concurrent edits at two sites are detected; `MergedFromRevisionId` records the second parent of a conflict resolution. |
| `Attachment` | `Id`, `PageId`, `BlobHash`, `FileName`, `MediaType`, `IsDeleted` | Files embedded in or attached to pages. |
| `Document` | `Id`, `ProjectId`, `FolderPath`, `Title`, `CurrentVersionId`, `IsDeleted`, `HasConflict`, `FieldHlcs`, `UpdatedHlc` | An uploaded file with a version history. |
| `DocumentVersion` | `Id`, `DocumentId`, `ParentVersionId`, `BlobHash`, `FileName`, `MediaType`, `SizeBytes`, `UploaderId`, `CreatedAt`, `Hlc`, `Comment` | Immutable. |
| `Label` / `LabelAssignment` | `Name`, target entity, `UpdatedHlc` | Free-form tags on pages and documents. |

### Content derived for search and retrieval

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Blob` | `Hash` (SHA-256), `SizeBytes`, `MediaType`, `CreatedAt` | Metadata row; bytes live in the blob store. There is no replicated reference count: references are derived by query when the garbage collector runs. |
| `DerivationGeneration` | `Id` (deterministic: SHA-256 of `SourceKind`, `SourceId`, `ExtractorVersion`, `ChunkerVersion`, `ConfigHash`), `SourceKind` (PageRevision, DocumentVersion, Attachment), `SourceId`, `ExtractorVersion`, `ChunkerVersion`, `ConfigHash`, `CreatedAt`, `Hlc`, `IsComplete` | An immutable set of chunks derived from one source by one tool chain. Replicated. The **active** generation for a source is selected deterministically: the complete generation with the highest `(ExtractorVersion, ChunkerVersion)` tuple, ties broken by lowest `Id`. Selection is a projection, not a stored pointer. |
| `Chunk` | `Id` (deterministic: SHA-256 of `GenerationId`, `Ordinal`), `GenerationId`, `Ordinal`, `Text`, `Heading`, `Location` (page number, block id, byte offsets), `TokenCount` | Belongs to exactly one generation. Chunks carry **no** project or page ownership; authorisation and search eligibility are resolved through the source entity at query time (see "Search eligibility"), so a move or delete never leaves stale ownership on derived rows. |
| `Embedding` | `ChunkId`, `EmbeddingSpaceId`, `Vector` (binary: float16 or int8 array in a `bytea`/BLOB column), `Dimensions` | One row per chunk per embedding space. Replicated; a site uses only rows matching the embedding space its profile maps to. |
| `EmbeddingSpace` | `Id` (deterministic hash of model file hash, pooling, normalisation and truncation settings), `ModelName`, `ModelFileHash`, `Dimensions`, `Settings` | Immutable identity of a vector space. Two models with the same dimensionality but different weights or pooling are different spaces. Replicated. |
| `IngestionState` | `SourceId`, `Readable`, `LexicallyIndexed`, `SemanticallyIndexed` (per embedding space), `ActiveGenerationId`, `Error`, `UpdatedAt` | Site-local. Three independent states, because text publication must not wait for embeddings and embeddings depend on an optional service. |
| `IndexChange` | `Sequence` (site-local monotonic), `Kind` (GenerationPublished, SourceMoved, SourceDeleted, EmbeddingAdded, SpaceRetired), `TargetId`, `CreatedAt` | Site-local durable feed consumed by every process that holds an in-memory index (see "Index ownership"). |
| Full-text index | PostgreSQL `tsvector` column on `Chunk` or SQLite FTS5 virtual table | Site-local derived data. |

### Assistant

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Conversation` | `Id`, `OwnerId`, `Title`, `ProjectScope` (list of project ids, or "all accessible"), `LastModelProfileId`, `ReviewOptIn`, `CreatedAt`, `UpdatedHlc` | Private to its owner. `ReviewOptIn` can only be true for a conversation scoped to exactly one project. `LastModelProfileId` is the default for the next message; a user may pick a different profile per message. |
| `Message` | `Id`, `ConversationId`, `Role` (User, Assistant, System), `Content`, `CreatedAt`, `Hlc`, `TokenUsage`, `ScopeAtTime`, `ModelProfileId` | Immutable. `ScopeAtTime` records the accessible project set used for that message's retrieval, which is what later history filtering uses. `ModelProfileId` records which profile produced an assistant message, since a conversation may switch models. |
| `ProjectModelPolicy` | `ProjectId`, `AllowedProfileIds`, `DefaultProfileId`, `UpdatedHlc` | Replicated. Restricts a project to certain profiles and sets its default; empty means "any profile the site offers". |
| `ModelProfileAccess` | `ProfileId`, `PrincipalId`, `UpdatedHlc` | Replicated. Optional restriction of a profile to listed users or groups (for example, the large model for one team); absent means every authenticated user. |
| `Citation` | `MessageId`, `Index`, `SourceKind`, `SourceId` (revision or version id), `Location`, `QuotedText`, `Score` | Stored by source and location rather than by chunk id, so that a new derivation generation does not leave citations dangling. `QuotedText` lets the UI highlight the passage even if the location scheme changes. |
| `ModelProfile` | `Id`, `Name`, `Role` (Chat, Embedding, Rerank), `ModelFileHash`, `EmbeddingSpaceId` (embedding profiles), `ContextLength`, `Parameters`, `HasSystemRole`, `IsSiteDefault`, `UpdatedHlc` | Replicated. One exact model identity: the file hash is part of the profile, so the same profile is never served at a different quantisation anywhere. Which hosts serve it at a given site is learned from registration (`InferenceHost`). |
| `InferenceHost` | `Id`, `Name`, `Address`, `HardwareProfile`, `CertificateSubject`, `IsEnabled`, `LastHeartbeatAt`, `Health`, `ServedProfiles` (profile id, instance id, slots, free slots, VRAM use) | Site-local. Written by registration and heartbeats; read by the router and the dashboard. |

### Platform

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Site` | `Id`, `Name`, `PublicAddress`, `CreatedAt`, `CurrentIncarnation`, `RetiredIncarnations` | One row per site in the mesh; replicated. |
| `SiteCounter` | `SiteId`, `Incarnation`, `NextSequence` | Site-local. The single row from which `Change.Sequence` is allocated under a row lock. |
| `ReplicationPeer` | `SiteId`, `ReplicationUrl`, `IssuerAndSubject`, `PinnedThumbprints`, `IsEnabled`, `LastSuccessAt`, `LastError`, `LastReportedCursors` | Site-local. `LastReportedCursors` is what the peer last acknowledged, used for log retention. |
| `ReplicationCursor` | `OriginSiteId`, `OriginIncarnation`, `LastAppliedSequence` | Site-local: how far this site has applied each origin incarnation. |
| `BufferedChange` | `ChangeId`, `MissingDependencies`, `ReceivedAt` | Site-local: changes held until their dependencies exist. |
| `Change` | `Id`, `OriginSiteId`, `OriginIncarnation`, `Sequence`, `Hlc`, `EntityType`, `EntityId`, `Operation`, `Payload` (JSON), `Dependencies`, `ActorId`, `BlobHashes` | The replication log. |
| `Job` | `Id`, `Type`, `Payload`, `Status`, `LeaseOwner`, `LeaseExpiresAt`, `Attempts`, `RunAfter` | Site-local work queue. Leasing is portable across providers: `UPDATE ... WHERE Status = 'Queued' OR LeaseExpiresAt < now` with a row-count check, no provider-specific locking. |
| `BackupPin` | `BackupId`, `BlobHash` | Site-local: blobs a running backup has pinned against garbage collection. |
| `AuditEvent` | `Id`, `Hlc`, `SiteId`, `ActorId`, `Action`, `TargetType`, `TargetId`, `Details` | Immutable, replicated. |
| `Setting` | `Key`, `Value`, `Scope` (Site, Global), `UpdatedHlc` | Global settings replicate; site settings do not. |
| `BackupRecord` | `Id`, `StartedAt`, `CompletedAt`, `Location`, `Manifest`, `Verified` | Site-local. |

## Replicated versus site-local tables

| Replicated | Site-local |
|------------|------------|
| Principal, LocalGroupMembership, Project, ProjectMembership, Page, PageRevision, Attachment, Document, DocumentVersion, Label, Blob (metadata), DerivationGeneration, Chunk, EmbeddingSpace, Embedding, Conversation, Message, Citation, ModelProfile, ProjectModelPolicy, ModelProfileAccess, Site, AuditEvent, Setting (Global) | GroupMembership (directory cache), UserProfile, PersonalAccessToken, IngestionState, IndexChange, full-text index, SiteCounter, ReplicationPeer, ReplicationCursor, BufferedChange, Job, BackupPin, BackupRecord, InferenceHost, Setting (Site) |

## Search eligibility

Chunks exist for every revision and version that was ever derived, because history is retained and
citations must stay resolvable. Ordinary search and retrieval therefore apply an explicit
**current, live-source predicate**, evaluated through the source entity at query time:

```
chunk.Generation is the active generation for its source
AND source is the current revision/version of its page/document/attachment
AND page/document is not deleted, its project is not deleted,
AND project.Id IN AccessibleProjectIds
```

Superseded revisions, losing conflict branches, deleted items and retired generations are
excluded from ordinary search. A separate **history search** mode, available to Editors, searches
non-current revisions of pages they can access. A citation into a non-current revision resolves to
that revision in the history view, subject to the same project check. Because ownership is read
from the source at query time, an index that lags behind a move or delete can at worst return a
candidate that the predicate then rejects; it cannot return text under stale ownership.

## Index ownership

In-memory indexes (the vector index, and any caches over the full-text index) are owned by the
**serving process** (`Alexandria.Web`). The worker never updates them directly. Every event that
changes what an index should contain is written to `IndexChange` in the same transaction as the
data; each serving process keeps a durable cursor over `IndexChange`, consumes it on a short
interval (and on a best-effort in-process or IPC nudge), and applies the events incrementally. On
start-up a process loads a snapshot of the index state and then replays `IndexChange` from its
cursor, so a restart during ingestion needs no manual rebuild. A source is reported as "indexed"
only when the serving process has consumed the corresponding event.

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
- **JSON columns** (`Payload`, `Parameters`, `Preferences`, `FieldHlcs`, `Dependencies`) use
  `System.Text.Json`.
- **Blobs** live under `<data-root>/blobs/<first 2 hex>/<next 2 hex>/<sha256>` with an adjacent
  `.meta` file. The `Blob` table is the index over them.
- **SQLite specifics:** WAL journal mode, a `busy_timeout`, all writes funnelled through one
  in-process writer queue, and the data root must be on a local disk (never a network share). The
  extraction child process (see the document pipeline) does not touch the database on either
  provider; the separate long-running worker *service* is PostgreSQL-only.

## Sizing assumptions

| Quantity | Design point | Comfortable ceiling (single site, PostgreSQL) |
|----------|-------------|-----------------------------------------------|
| Documents | 10,000 | 1,000,000 |
| Chunks (active generations) | 1,000,000 | 10,000,000 in-process (RAM-bound: about 1.5 KB per chunk at 768 dimensions in float16); beyond that, `pgvector` |
| Embedding storage (768 dims, float16) | 1.5 GB | scales linearly |
| Concurrent users | 50 | 500 per site |
| Blob store | 100 GB | limited by disk |

SQLite is recommended only up to roughly 100,000 chunks and a handful of concurrent writers.
