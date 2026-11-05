# Data Model

This document describes the domain model and how it maps to storage. The model is designed around
five rules that make multi-site replication tractable:

1. **Globally unique identifiers without coordination.** Every row created by a user action has a
   UUID v7 primary key generated at the site that created it. Two kinds of row are exceptions
   because they can be created independently at two sites and must be the same row: **directory
   principals**, whose identifier is derived from the provider and external identifier, and
   **derived rows** (chunk generations and chunks), whose identifiers are hashes of their inputs.
2. **Append-only where it matters.** Page revisions, document versions, blobs, derivation
   generations, messages and audit events are immutable once written. Only small register rows
   (membership, metadata, delete and restore markers) are mutable.
3. **Every mutable row is a last-writer-wins register.** It stores the hybrid logical clock
   (`UpdatedHlc`) of the write that last changed it, so an applier can decide deterministically
   whether an incoming change is newer. Local writes use the same compare, the HLC is taken under
   the sequence lock so that it follows commit order, and an HLC is never altered after assignment.
4. **Structure is a projection, not a register.** The page tree, project keys, the current
   revision of a page or document, its conflict flag, its liveness and the active derivation
   generation are computed deterministically from registers and immutable graphs; they are never
   repaired in place and never stored as replicated pointers.
5. **Every mutation is recorded as a change.** The `Change` table is the replication log and is
   written in the same transaction as the rows it describes.

Replicated references between rows are **not** database foreign keys (see the replication
document): a purged tombstone must not fail or mutate a child's register, and a buffered change
must be storable before the row it names exists. Integrity is enforced by the dependency rules and
the projections, and checked by the harness.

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
    DocumentVersion ||--o{ RenderedArtifact : "rendered as (site-local)"
    Principal ||--o{ Conversation : owns
    Conversation ||--o{ Message : contains
    Message ||--o{ Citation : references
    Citation }o--|| DerivationGeneration : "cites chunk in"
    Page ||--o{ Attachment : has
    Attachment }o--|| Blob : "stored as"
```

## Entities

### Identity

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Principal` | `Id`, `Kind` (User, Group), `DisplayName`, `ExternalId`, `IdentityProvider`, `Realm`, `IsDisabled`, `UpdatedHlc` | A user or group. For directory principals `Id` is **derived**: a UUID v5-style hash of `(IdentityProvider, Realm, ExternalId)`, where `ExternalId` is the `objectGUID` for AD and `Realm` is the canonical domain name. Two sites that first see the same user while disconnected therefore create the same row; on reconnection the two `Create` changes are idempotent. `DisplayName` and `IsDisabled` are written only when the directory value differs from the stored one, so routine syncs at both sites do not churn the change log. Local principals use UUID v7. Group principals also store their SID. Replicated. |
| `GroupMembership` | `GroupId`, `MemberId`, `Source`, `RefreshedAt` | **Site-local cache** of directory group membership, re-derived at each site at login and by the periodic sync. Not replicated. |
| `LocalGroupMembership` | `GroupId`, `MemberId`, `UpdatedHlc` | Replicated membership of local (non-directory) groups. |
| `UserProfile` | `PrincipalId`, `Email`, `Preferences`, `LastSeenAt` | Site-local details that do not need to replicate. |
| `PersonalAccessToken` | `Id`, `PrincipalId`, `Name`, `TokenHash`, `Scopes`, `ExpiresAt`, `RevokedAt` | Site-local; a token is issued by and valid at one site, and is never part of a seed export. `Scopes` are intersected with the principal's effective role inside `ProjectAccessPolicy` on every API call. |

### Portal

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Project` | `Id`, `RequestedKey`, `Key` (projected), `Name`, `Description`, `Visibility` (Private, Internal), `IsArchived`, `DeletedHlc`, `RestoreHlc`, `FieldHlcs`, `UpdatedHlc` | `Internal` projects are readable by every authenticated user. `RequestedKey` is the register; `Key` is the projection (suffixed on collision by the rule in the replication document; tombstoned projects do not hold keys). `IsArchived` hides a project from navigation but keeps it readable to members. Deletion is a projection of the delete and restore registers (a project has no revision graph, so it is deleted when `DeletedHlc > RestoreHlc`); a deleted project and all its contents become inaccessible and are hard-deleted by retention. |
| `ProjectMembership` | `ProjectId`, `PrincipalId`, `Role`, `UpdatedHlc` | Role is one of Viewer, Contributor, Editor, Admin. |
| `Page` | `Id`, `ProjectId`, `RequestedParentId`, `ParentPageId` (projected), `Slug` (cosmetic, not unique), `Title`, `Position`, `DeletedHlc`, `DeletedHeads`, `RestoreHlc`, `IsDeleted` (projected), `IsDisplaced` (projected), `FieldHlcs`, `UpdatedHlc` | The tree node. `RequestedParentId`, `Title`, `Position` and `ProjectId` are registers with per-field HLCs; `ParentPageId`, `IsDisplaced` and `IsDeleted` are projections recomputed on apply. The delete register records the HLC of the delete and `DeletedHeads`, the revision heads the deleting site could see; the entity is deleted only if every current head is covered by `DeletedHeads` and the delete is later than any restore (rule in the replication document). There is no current-revision pointer and no conflict flag on the row: both are projections over the revision graph. Page URLs are id-based (`/p/{id}/{slug}`), so slugs need not be unique ([ADR-0014](decisions/ADR-0014-id-based-page-urls.md)). `RequestedParentId` has no foreign-key constraint. |
| `PageRevision` | `Id`, `PageId`, `ParentRevisionId`, `MergedFromRevisionIds` (list), `AuthorId`, `CreatedAt`, `Hlc`, `Markdown`, `Summary` | Immutable. The revision graph (parent and merged-from edges) is the input to the current-revision, conflict and liveness projections: heads are revisions nobody names; the current revision is the head with the highest HLC; conflict means more than one head. A merge revision may name any number of merged-from revisions, so a three-way or wider conflict resolves in one step. Parent and merged-from revisions are listed as dependencies of the `AddRevision` change. |
| `Attachment` | `Id`, `PageId`, `BlobHash`, `FileName`, `MediaType`, `DeletedHlc`, `RestoreHlc`, `UpdatedHlc` | Files embedded in or attached to pages. Project ownership and liveness are inherited from the page, which the index consumer must honour when the page moves or is deleted. |
| `Document` | `Id`, `ProjectId`, `FolderPath`, `Title`, `DeletedHlc`, `DeletedHeads`, `RestoreHlc`, `IsDeleted` (projected), `FieldHlcs`, `UpdatedHlc` | An uploaded file with a version history. Current version, conflict and liveness are projections, as for pages. |
| `DocumentVersion` | `Id`, `DocumentId`, `ParentVersionId`, `MergedFromVersionIds` (list), `BlobHash`, `FileName`, `MediaType`, `SizeBytes`, `UploaderId`, `CreatedAt`, `Hlc`, `Comment` | Immutable. |
| `Label` / `LabelAssignment` | `Name`, target entity, `UpdatedHlc` | Free-form tags on pages and documents. |

### Content derived for search and retrieval

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Blob` | `Hash` (SHA-256), `SizeBytes`, `MediaType`, `CreatedAt`, `CondemnedAt` | Metadata row; bytes live in the blob store. There is no replicated reference count: references are derived by query when the garbage collector runs. `CondemnedAt` is set by the first GC phase and cleared by any new reference, pin, dedup hit or prefetch (see the GC barrier in the backup document). Site-local column on a replicated row. |
| `DerivationGeneration` | `Id` (deterministic: SHA-256 of `SourceKind`, `SourceId`, `ExtractorVersion`, `ChunkerVersion`, `ConfigHash`), `SourceKind` (PageRevision, DocumentVersion, Attachment), `SourceId`, `ExtractorVersion`, `ChunkerVersion`, `ConfigHash`, `OutputHash`, `PublishedBySiteId`, `CreatedAt`, `Hlc`, `IsComplete` | An immutable set of chunks derived from one source by one tool chain. Replicated. `ConfigHash` covers every input that influences output, including the chunk-size tokenizer. `OutputHash` is a hash of the chunk texts and locations; if two sites publish the same generation id with different output hashes, the publication from the origin site of the source wins (ties by lowest site id), the loser's chunks are replaced and its derived embeddings discarded, and an alert names the source so the platform-dependent extraction is fixed rather than hidden. The **lexically active** generation for a source is the complete generation with the highest `(ExtractorVersion, ChunkerVersion)`, ties by lowest `Id`; the **semantically active** generation in a given embedding space is, site-locally, the newest complete generation of that same source that is fully embedded in that space. |
| `Chunk` | `Id` (deterministic: SHA-256 of `GenerationId`, `Ordinal`), `GenerationId`, `Ordinal`, `Text`, `Heading`, `Location` (page number, block id, byte offsets), `TokenCount` | Belongs to exactly one generation. Block ids in `Location` are deterministic for a given extractor version and input, so a citation resolves to the same place at every site. Chunks carry **no** project or page ownership; authorisation and search eligibility are resolved through the source entity at query time (see "Search eligibility"), so a move or delete never leaves stale ownership on derived rows. |
| `Embedding` | `ChunkId`, `EmbeddingSpaceId`, `Vector` (binary: float16 or int8 array in a `bytea`/BLOB column), `Dimensions`, `OriginSiteId` | One row per chunk per embedding space. Replicated as `PublishEmbeddings` per `(GenerationId, EmbeddingSpaceId)`, with the vector array as a blob. If two sites embed the same chunk in the same space, the row whose `OriginSiteId` is the origin site of the chunk's source wins, ties by lowest `OriginSiteId`; the other is discarded. |
| `EmbeddingSpace` | `Id` (deterministic hash of model file hash, pooling, normalisation, truncation, query and document prefix templates), `ModelName`, `ModelFileHash`, `Dimensions`, `Settings`, `ProbeVectors` | Immutable identity of a vector space. `ProbeVectors` are reference embeddings of a fixed probe text set, produced when the space is created; every instance that claims to serve the space, on any backend, must reproduce them within tolerance (cosine at least 0.999) at registration and after every engine upgrade. Replicated. |
| `SiteEmbeddingSpaceState` | `EmbeddingSpaceId`, `Role` (Active, Warming, Retired), `UpdatedAt` | Site-local. Exactly one space is **active** (queries and new content are embedded into it); a **warming** space is being backfilled; cut-over makes the warming space active and the old one retired only when every current live source is embedded in the new space. |
| `RenderedArtifact` | `SourceKind`, `SourceId`, `RendererVersion`, `Kind` (ReadingViewHtml, ExtractedImage), `Path`, `CreatedAt`, `LastUsedAt` | **Site-local.** The reading-view HTML and extracted images for a document version or attachment, produced on demand by the site-local render job. Stored under `<data-root>/cache/rendered/`, outside the replicated blob pool and its collector; evicted by a size- and age-based cache policy and regenerated on the next view. |
| `IngestionState` | `SourceId`, `Readable`, `Viewable`, `LexicallyIndexed`, `SemanticallyIndexed` (per embedding space), `Error`, `UpdatedAt` | Site-local. Independent states: readable means downloadable; viewable means the reading view exists (immediate for PDF, text and images, after rendering for block-rendered formats); lexical and semantic indexing are separate because embeddings depend on an optional service. |
| `IndexChange` | `Sequence` (allocated from `SiteCounter.NextIndexSequence` under the same lock as the change sequence, so it is commit-ordered), `Kind` (GenerationPublished, EmbeddingsComplete, SourceMoved, SourceDeleted, SourceUndeleted, CurrentChanged, ProjectDeleted, ProjectUndeleted, VisibilityChanged, SpaceCutOver, SpaceRetired), `TargetId`, `CreatedAt` | Site-local durable feed consumed by every process that holds an in-memory index (see "Index ownership"). `EmbeddingsComplete` is emitted only when every chunk of a generation has a vector in the space, never per batch. Page-level events apply to the page's revisions **and to all of its attachments**. |
| Full-text index | PostgreSQL `tsvector` column on `Chunk` or SQLite FTS5 virtual table | Site-local derived data. |

### Assistant

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Conversation` | `Id`, `OwnerId`, `Title`, `ProjectScope` (list of project ids, or "all accessible"), `LastModelProfileId`, `ReviewOptIn`, `CreatedAt`, `UpdatedHlc` | Private to its owner. `ReviewOptIn` can only be true for a conversation scoped to exactly one project and is a later-phase feature. `LastModelProfileId` is the default for the next message; a user may pick a different profile per message. |
| `Message` | `Id`, `ConversationId`, `Role` (User, Assistant, System), `Content`, `CreatedAt`, `Hlc`, `TokenUsage`, `ModelProfileId`, `Taint` | Immutable. `Taint` is the set of project ids whose passages actually entered the prompt that produced this message **plus the taint of every earlier message that was included in that prompt**. It is transitive by construction. The **effective taint** used at query time is `Taint` united with the **current** project of every source the message cites, and a message that cites a deleted source is excluded from prompts, so moving or deleting a document that was wrongly shared immediately taints the history that drew on it. `ModelProfileId` records which profile produced an assistant message. |
| `ProjectModelPolicy` | `ProjectId`, `IsRestricted`, `AllowedProfileIds`, `DefaultProfileId`, `UpdatedHlc` | Replicated. **Fail-closed:** when `IsRestricted` is true, only the listed profiles may receive this project's content; an empty list then means no profile may. `IsRestricted` is a register that, once set, is only cleared explicitly. Also governs history and query rewriting: a message whose effective taint includes this project is sent only to profiles this policy allows. |
| `ModelProfileAccess` | `ProfileId`, `IsRestricted`, `PrincipalIds`, `UpdatedHlc` | Replicated. **Fail-closed** in the same way: a restricted profile with an empty principal list is usable by nobody, so removing the last group never opens the profile to everyone. |
| `Citation` | `MessageId`, `Index`, `SourceKind`, `SourceId` (revision or version id), `GenerationId`, `Ordinal`, `Location`, `QuotedText`, `Score` | One shape, used everywhere. `GenerationId` and `Ordinal` identify the cited chunk and keep its generation from being garbage-collected; `SourceId` and `Location` let the viewer open the right place even after a newer generation exists; `QuotedText` lets the UI highlight the passage if the location scheme changes. |
| `ModelProfile` | `Id`, `Name`, `Role` (Chat, Embedding, Rerank), `Backend` (Builtin, External), `ModelFileHash` (built-in) or `EndpointIdentity` (external), `EmbeddingSpaceId` (embedding profiles), `ContextPerSlot`, `KvCacheType`, `Parameters`, `HasSystemRole`, `IsSiteDefault`, `IdentityVerified`, `UpdatedHlc` | Replicated. One exact model identity: file hash, **per-slot context length** and **KV-cache type** are all part of the profile, because each changes answers; an instance serves a profile only if it matches all three, so every instance of a profile has the same per-slot context. External OpenAI-compatible profiles cannot be hash-verified, carry `IdentityVerified = false`, and are excluded from every project allow-list by default. Which instances serve a profile at a given site is learned from registration (`InferenceHost`). |
| `InferenceHost` | `Id`, `Name`, `Address`, `HardwareProfile`, `ClientCertificateThumbprint`, `ServerCertificateThumbprint`, `IsEnabled` (default **false**), `LastHeartbeatAt`, `Health`, `Instances` (profile id, instance id, devices, slots, free slots, memory use, probe check result) | Site-local. A host is identified by its client certificate; its address is bound to that certificate at approval time and the router connects only to that address, verifying the host's server certificate. New hosts are disabled until a System Administrator approves them. |

### Platform

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Site` | `Id`, `Name`, `PublicAddress`, `CreatedAt`, `CurrentIncarnation`, `CurrentIncarnationHlc`, `RetiredIncarnations` (grow-only map: incarnation id to the **maximum** fence sequence and fence HLC seen), `ServedEmbeddingSpaces` | One row per site in the mesh; replicated. `CurrentIncarnation` is adopted by highest `CurrentIncarnationHlc`; a superseded current incarnation is retired automatically with a fence equal to the observer's received sequence for it. `RetiredIncarnations` merges by per-key maximum, never by last-writer-wins. |
| `SiteCounter` | `SiteId`, `Incarnation`, `NextSequence`, `NextIndexSequence`, `LastHlc` | Site-local. The single row from which `Change.Sequence`, `IndexChange.Sequence` and the transaction's HLC are allocated under one row lock. |
| `ReplicationPeer` | `SiteId`, `ReplicationUrl`, `IssuerAndSubject`, `PinnedThumbprints`, `IsEnabled`, `LastSuccessAt`, `LastError`, `LastReportedWatermarks` | Site-local. `LastReportedWatermarks` is what the peer last acknowledged as applied, used for log retention. |
| `ReplicationCursor` | `OriginSiteId`, `OriginIncarnation`, `ReceivedSequence`, `AppliedWatermark` | Site-local, one per incarnation including retired ones. `ReceivedSequence` drives the next pull and advances past buffered changes; `AppliedWatermark` is the highest sequence below which nothing is buffered. |
| `BufferedChange` | `ChangeId`, `Reason` (MissingDependencies, UnknownOperation, ClockSkew), `MissingDependencies`, `ReceivedAt` | Site-local: changes held until their dependencies exist, the site is upgraded, or local time catches up. |
| `Change` | `Id`, `OriginSiteId`, `OriginIncarnation`, `Sequence`, `Hlc`, `EntityType`, `EntityId`, `Operation`, `Payload` (JSON), `Dependencies`, `ActorId`, `BlobHashes` | The replication log. |
| `Job` | `Id`, `Type`, `Payload`, `Status`, `LeaseOwner`, `LeaseExpiresAt`, `Attempts`, `RunAfter` | Site-local work queue. Leasing is portable across providers: `UPDATE Job SET Status = 'Running', LeaseOwner = @me, LeaseExpiresAt = @until WHERE Id = @id AND (Status = 'Queued' OR (Status = 'Running' AND LeaseExpiresAt < @now))` with a row-count check; finished jobs are never re-leased. |
| `BlobPin` | `Owner` (backup id, replication batch id or upload id), `BlobHash`, `ExpiresAt` | Site-local: blobs pinned against garbage collection by a running backup, a replication prefetch or an upload dedup hit. |
| `AuditEvent` | `Id`, `Hlc`, `SiteId`, `ActorId`, `Action`, `TargetType`, `TargetId`, `Details` | Immutable, replicated. |
| `Setting` | `Key`, `Value`, `Scope` (Site, Global), `UpdatedHlc` | Global settings replicate; site settings do not. |
| `BackupRecord` | `Id`, `StartedAt`, `CompletedAt`, `Location`, `Manifest`, `Verified`, `Step` | Site-local. `Step` records progress through the backup and restore state machines. |

## Replicated versus site-local tables

| Replicated | Site-local |
|------------|------------|
| Principal, LocalGroupMembership, Project, ProjectMembership, Page, PageRevision, Attachment, Document, DocumentVersion, Label, Blob (metadata, except `CondemnedAt`), DerivationGeneration, Chunk, EmbeddingSpace, Embedding, Conversation, Message, Citation, ModelProfile, ProjectModelPolicy, ModelProfileAccess, Site, AuditEvent, Setting (Global) | GroupMembership (directory cache), UserProfile, PersonalAccessToken, RenderedArtifact, SiteEmbeddingSpaceState, IngestionState, IndexChange, full-text index, SiteCounter, ReplicationPeer, ReplicationCursor, BufferedChange, Job, BlobPin, BackupRecord, InferenceHost, Setting (Site) |

A **seed export** contains only the replicated column of this table. A **backup** contains both,
except `RenderedArtifact` and the rendered cache files, which are regenerated.

## Search eligibility

Chunks exist for every revision and version that was ever derived, because history is retained and
citations must stay resolvable. Ordinary search and retrieval therefore apply an explicit
**current, live-source predicate**, evaluated through the source entity at query time:

```
source is the current revision/version of its page/document/attachment (projection)
AND chunk.Generation is the lexically active generation for that source
    (or, for vector search, the semantically active generation of that source in the active space)
AND page/document is live (projection), its project is live,
AND project.Id IN AccessibleProjectIds
AND (for the assistant) project.Id IN projects whose model policy allows the chosen profile
```

The predicate is **strictly current-revision**: a newly saved revision or uploaded version is
lexically searchable as soon as its generation publishes, and semantically searchable once that
generation is fully embedded in the active space; in between, the item is found through the
full-text branch of hybrid search only. Vectors of the superseded revision are never returned,
because they would be stale text. The "previous generation keeps serving" guarantee applies to
extractor and chunker upgrades of the **same** revision, and to embedding-space migration, not to
edits.

Superseded revisions, losing conflict branches, deleted items and retired generations are
excluded from ordinary search. A citation into a non-current revision resolves to that revision in
the history view, subject to the same project check. (A full history-search mode for Editors is a
later-phase feature.)

The vector index holds a cached copy of each chunk's source, project and liveness so that the
pre-filter can run in memory; the cache is updated for a page's revisions **and all its
attachments** when the page moves, is deleted or restored. The search **over-fetches** (twice the
requested *k*, then further batches from the similarity heap as needed) and **re-checks candidates
against the database** until *k* verified results are collected, so an index that lags behind a
move, delete or revocation can never return text under stale ownership and does not starve the
result set either.

## Index ownership

In-memory indexes (the vector index, and any caches over the full-text index) are owned by the
**serving process** (`Alexandria.Web`). The worker never updates them directly. Every event that
changes what an index should contain is written to `IndexChange`, with a commit-ordered sequence,
in the same transaction as the data; each serving process keeps a durable cursor over
`IndexChange`, consumes it on a short interval (and on a best-effort in-process or IPC nudge), and
applies the events incrementally. On start-up a process loads a snapshot of the index state and
then replays `IndexChange` from its cursor, so a restart during ingestion needs no manual rebuild.
A source is reported as "indexed" only when the serving process has consumed the corresponding
event.

## Storage mapping

- **EF Core** owns the schema with one model and two providers (Npgsql, SQLite). Provider-specific
  features are isolated behind small interfaces:
  - `IFullTextIndex`: `tsvector` with GIN index on PostgreSQL; FTS5 on SQLite.
  - `IVectorStore`: in-process exact index loaded from the `Embedding` table on both providers; an
    optional `pgvector` implementation when the extension is available.
  - `ISequenceAllocator`: the `SiteCounter` update with `RETURNING`, supported by both providers.
- No array columns or other provider-only types in the core model; vectors and HLC maps are stored
  as binary or JSON. Replicated cross-row references carry no foreign-key constraints.
- **Migrations** are generated per provider and shipped in the bundle; the application applies them
  on start-up when configured to, otherwise the CLI applies them.
- **JSON columns** (`Payload`, `Parameters`, `Preferences`, `FieldHlcs`, `Dependencies`, `Taint`,
  `DeletedHeads`, `MergedFromRevisionIds`, `RetiredIncarnations`) use `System.Text.Json`.
- **Blobs** live under `<data-root>/blobs/<first 2 hex>/<next 2 hex>/<sha256>` with an adjacent
  `.meta` file. The `Blob` table is the index over them. **Rendered views** live separately under
  `<data-root>/cache/rendered/` and are tracked by `RenderedArtifact`, outside the blob collector.
- **SQLite specifics:** WAL journal mode, a `busy_timeout`, all writes funnelled through one
  in-process writer queue, write transactions opened with `BEGIN IMMEDIATE` (including the CLI's
  backup and migrate commands, so lock upgrades cannot fail with a busy error the timeout does not
  cover), and the data root on a local disk (never a network share). The extraction child process
  does not touch the database on either provider; the separate long-running worker *service* is
  PostgreSQL-only.

## Sizing assumptions

| Quantity | Design point | Comfortable ceiling (single site, PostgreSQL) |
|----------|-------------|-----------------------------------------------|
| Documents | 10,000 | 1,000,000 |
| Chunks (active generations) | 1,000,000 | 10,000,000 in-process (RAM-bound: about 1.5 KB per chunk at 768 dimensions in float16); beyond that, `pgvector` |
| Embedding storage (768 dims, float16) | 1.5 GB | scales linearly |
| Rendered-view cache | 10 GB, evicted by policy | configurable |
| Concurrent users | 50 | 500 per site |
| Blob store | 100 GB | limited by disk |

SQLite is recommended only up to roughly 100,000 chunks and a handful of concurrent writers.
