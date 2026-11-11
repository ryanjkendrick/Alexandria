# Data Model

This document describes the domain model and how it maps to storage. The model is designed around
five rules that make multi-site replication tractable:

1. **Globally unique identifiers without coordination.** Every row created by a user action has a
   UUID v7 primary key generated at the site that created it. Three kinds of row are exceptions
   because they can be created independently at two sites and must be the same row: **directory
   principals**, whose identifier is derived from the provider and external identifier;
   **derived rows** (chunk generations and chunks), whose identifiers are hashes of their inputs;
   and **embedding spaces**, whose identifier is a hash of the model and its settings. Where such a
   row carries a payload that each creator computes independently (a space's probe vectors), the
   payload from the lowest site id wins, so two independent creations converge to one row.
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
   written in the same transaction as the rows it describes. Every replicated row also records the
   **origin coordinates** `(OriginSiteId, OriginIncarnation, Sequence)` of the change that created
   it, so a projection can ask "had the site that wrote this record seen that row?" by comparing
   coordinates with a watermark, without consulting the change log, which is pruned. The
   `ProjectId` register of a page or document also records the coordinates of the change that last
   wrote it (`ProjectIdOrigin`), because a move is a membership change the project-liveness
   projection must see. For the same reason, **no dependency or projection ever refers to a change
   identifier**: seeds carry no change log and the log is pruned, so a rule expressed over changes
   rather than rows could become unsatisfiable.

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
| `PersonalAccessToken` | `Id`, `PrincipalId`, `Name`, `TokenHash`, `Scopes`, `ExpiresAt`, `RevokedAt` | Site-local; a token is issued by and valid at one site, and is never part of a seed export. `Scopes` are intersected with the principal's effective role inside `ProjectAccessPolicy` on every API call. Every token is revoked when a backup is restored (the backup may predate a revocation), unless the operator passes `--keep-site-credentials`; revocations are also written as replicated audit events and re-applied from the peer's stream after a restore. |
| `RoleAssignment` | `Id`, `SubjectKind` (Principal, DirectoryGroup), `SubjectId`, `SystemRole` (SystemAdministrator, ProjectCreator), `IsRevoked`, `UpdatedHlc` | **Replicated.** System roles held directly by a principal, and the mapping from a directory group (by derived group principal id) to a system role. Changing a row invalidates the circuit-level access cache of every affected user. |

### Portal

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Project` | `Id`, `RequestedKey`, `Key` (projected), `Name`, `Description`, `Visibility` (Private, Internal), `IsArchived`, `Deletes` (grow-only set of `(DeletedHlc, ObservedWatermarks)`), `RestoreHlc`, `IsDeleted` (projected), `HasUnseenContent` (projected), `FieldHlcs`, `UpdatedHlc` | `Internal` projects are readable by every authenticated user. `RequestedKey` is the register; `Key` is the projection (suffixed on collision by the rule in the replication document; a deleted project keeps its key until it is purged, so deleting and restoring never moves a key between projects). `IsArchived` hides a project from navigation but keeps it readable to members. A project has no revision graph, so each `DeleteProject` records the deleting site's applied watermark per origin incarnation instead of observed heads. Among the records later than `RestoreHlc`, any record means `IsDeleted`; live content whose membership coordinates lie above every record's watermark for its incarnation means `HasUnseenContent`: for a page or document the coordinates of the change that last wrote its `ProjectId` (creation or move in), for a revision, version or attachment its creation coordinates (rule in the replication document). Both are pure projections, so the two sites agree whichever change arrived first. A deleted project and all its contents become inaccessible and are hard-deleted by retention, **except** while `HasUnseenContent` stands: the dashboard shows the project as "deleted with unseen content" until an Admin restores it or confirms the deletion with a record whose watermarks cover the content. Changing `Visibility` or liveness invalidates every cached access decision for the project. |
| `ProjectMembership` | `ProjectId`, `PrincipalId`, `Role`, `UpdatedHlc` | Role is one of Viewer, Contributor, Editor, Admin. |
| `Page` | `Id`, `ProjectId`, `ProjectIdOrigin`, `RequestedParentId`, `ParentPageId` (projected), `Slug` (cosmetic, not unique), `Title`, `Position`, `Deletes` (grow-only set of `(DeletedHlc, DeletedHeads)`), `RestoreHlc`, `IsDeleted` (projected), `IsDeleteConflicted` (projected), `IsDisplaced` (projected), `FieldHlcs`, `UpdatedHlc` | The tree node. `RequestedParentId`, `Title`, `Position` and `ProjectId` are registers with per-field HLCs (`ProjectIdOrigin` holds the coordinates of the change that last wrote `ProjectId`, for the project-liveness projection); `ParentPageId`, `IsDisplaced`, `IsDeleted` and `IsDeleteConflicted` are projections recomputed on apply. Each `Delete` adds a record with its HLC and `DeletedHeads`, the revision heads the deleting site could see (which are dependencies of the change); the records are a set merged by union, never last-writer-wins. The entity is deleted only if, among the records later than `RestoreHlc`, the union of their heads covers every current head; it is delete-conflicted when such records exist but do not cover every head (rule in the replication document). Only `Restore` writes `RestoreHlc`: a replicated revision never does, so a concurrent edit raises the conflict banner rather than clearing it, and the banner's keep action or a UI save on a visibly deleted or conflicted page writes `RestoreHlc` with the revision. There is no current-revision pointer and no conflict flag on the row: both are projections over the revision graph. Page URLs are id-based (`/p/{id}/{slug}`), so slugs need not be unique ([ADR-0014](decisions/ADR-0014-id-based-page-urls.md)). `RequestedParentId` has no foreign-key constraint. |
| `PageRevision` | `Id`, `PageId`, `ParentRevisionId`, `MergedFromRevisionIds` (list), `AuthorId`, `CreatedAt`, `Hlc`, `Markdown`, `Summary` | Immutable. The revision graph (parent and merged-from edges) is the input to the current-revision, conflict and liveness projections: heads are revisions nobody names; the current revision is the head with the highest HLC; conflict means more than one head. A merge revision may name any number of merged-from revisions, so a three-way or wider conflict resolves in one step. Parent and merged-from revisions are listed as dependencies of the `AddRevision` change. |
| `Attachment` | `Id`, `PageId`, `BlobHash`, `FileName`, `MediaType`, `DeletedHlc`, `RestoreHlc`, `UpdatedHlc` | Files embedded in or attached to pages. Project ownership and liveness are inherited from the page, which the index consumer must honour when the page moves or is deleted. An attachment's creation coordinates count as membership coordinates for the project-liveness projection, so one added during a partition to a page in a concurrently deleted project is unseen content. |
| `Document` | `Id`, `ProjectId`, `ProjectIdOrigin`, `FolderPath`, `Title`, `Deletes` (grow-only set), `RestoreHlc`, `IsDeleted` (projected), `IsDeleteConflicted` (projected), `FieldHlcs`, `UpdatedHlc` | An uploaded file with a version history. Current version, conflict, liveness and the delete-conflict banner are projections, as for pages, with the same rule for `RestoreHlc` and the same `ProjectIdOrigin`. |
| `DocumentVersion` | `Id`, `DocumentId`, `ParentVersionId`, `MergedFromVersionIds` (list), `BlobHash`, `FileName`, `MediaType`, `SizeBytes`, `UploaderId`, `CreatedAt`, `Hlc`, `Comment` | Immutable. |
| `Label` / `LabelAssignment` | `Name`, target entity, `UpdatedHlc` | Free-form tags on pages and documents. |

### Content derived for search and retrieval

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Blob` | `Hash` (SHA-256), `SizeBytes`, `MediaType`, `CreatedAt`, `CondemnedAt` | Metadata row; bytes live in the blob store. There is no replicated reference count: references are derived by query when the garbage collector runs. `CondemnedAt` is set by the first GC phase and cleared by any new reference, pin, dedup hit or prefetch (see the GC barrier in the backup document). Site-local column on a replicated row. |
| `ChunkingConfiguration` | `Id` (deterministic: SHA-256 of the canonical settings), `Tokenizer`, `TargetTokens`, `TokenCap`, `Overlap`, `CreatedAt` | **Immutable, content-addressed** chunking settings; a derived-id row (rule 1), replicated. Two sites that create the same settings while disconnected create the same row. Which configuration is active is the separate replicated register `Setting(ActiveChunkingConfigurationId)`, last-writer-wins by HLC. A monotone version number was rejected because two disconnected sites could each raise it to the same value with different settings, and generations derived under the two would then have shared an identity. |
| `DerivationGeneration` | `Id` (deterministic: SHA-256 of `SourceKind`, `SourceId`, `ExtractorVersion`, `ChunkerVersion`, `ConfigId`), `SourceKind` (PageRevision, DocumentVersion, Attachment), `SourceId`, `ExtractorVersion`, `ChunkerVersion`, `ConfigId`, `OutputHash`, `PublishedBySiteId`, `CreatedAt`, `Hlc`, `IsComplete` | An immutable set of chunks derived from one source by one tool chain under one `ChunkingConfiguration`. Replicated. Because `ConfigId` is the content hash of the settings, generations derived under different settings never share an identity, whatever version numbers either site had in mind. `OutputHash` is a hash of the chunk texts and locations; if two sites publish the same generation id with different output hashes, the publication from the origin site of the source wins (ties by lowest site id), the loser's chunks are replaced and its derived embeddings discarded, and an alert names the source so the platform-dependent extraction is fixed rather than hidden. The **lexically active** generation for a source is the complete generation that ranks highest by `(ConfigId == active configuration, ExtractorVersion, ChunkerVersion, ConfigId)`: generations under the active configuration are preferred, a newer tool chain beats an older one, and `ConfigId` is a deterministic final tie-break for generations under configurations that are no longer active (one of two concurrently created configurations loses the register and its generations retire as the winning configuration's complete). The tuple is unique per source. The **semantically active** generation in a given embedding space is, site-locally, the newest complete generation of that same source that is fully embedded in that space. |
| `Chunk` | `Id` (deterministic: SHA-256 of `GenerationId`, `Ordinal`), `GenerationId`, `Ordinal`, `Text`, `Heading`, `Location` (`LocationSchemeVersion`, page number, block id, character offsets), `TokenCount` | Belongs to exactly one generation. Block ids in `Location` are derived from the **source structure**, not from the extractor's output: the paragraph identifier or paragraph path for DOCX, the paragraph ordinal for RTF, the page and text-item ordinal for PDF, the heading path and block ordinal for Markdown. They are stable across extractor versions and platforms, which is what lets a citation made at one site resolve in a reading view rendered at another with a different extractor build. The scheme is versioned separately (`LocationSchemeVersion`) and designed to change rarely; when a citation's scheme differs from the reading view's, the viewer falls back to a `QuotedText` search, which is a tested path, not an afterthought. Chunks carry **no** project or page ownership; authorisation and search eligibility are resolved through the source entity at query time (see "Search eligibility"), so a move or delete never leaves stale ownership on derived rows. |
| `Embedding` | `ChunkId`, `EmbeddingSpaceId`, `Vector` (binary: float16 or int8 array in a `bytea`/BLOB column), `Dimensions`, `OriginSiteId`, `OutputHash`, `VectorBlobHash` | One row per chunk per embedding space. Replicated as `PublishEmbeddings` per `(GenerationId, EmbeddingSpaceId)`, with the vector array as a blob and the `OutputHash` of the chunk text that was embedded; the change is judged only against a **generation row that holds that hash or was published by the source's origin site** and is buffered otherwise, a condition over retained rows that a seeded site can satisfy (a dependency on a change identifier could not be). A receiver then discards a set whose output hash is not the generation's winning hash, and a set computed from the winning text replaces one that was not, so vectors of losing text never persist against winning chunks and vectors of the winning text are never lost to a replay that delivered them before their generation. If two sites embed the same chunk in the same space from the winning text, the row whose `OriginSiteId` is the origin site of the chunk's source wins, ties by lowest `OriginSiteId`; the other is discarded. The vector blob is live while these rows reference it (`VectorBlobHash`) or while any unpruned `Change` row names it. |
| `EmbeddingSpace` | `Id` (deterministic hash of model file hash, pooling, normalisation, truncation, query and document prefix templates), `ModelName`, `ModelFileHash`, `Dimensions`, `Settings`, `ProbeVectors`, `ProbeSiteId` | Immutable identity of a vector space, a derived-id row (rule 1). `ProbeVectors` are reference embeddings of a fixed probe text set computed **by the web process through the router** when the space is created (never reported by a host about itself); if two sites create the same space while disconnected, the probe set from the lowest `ProbeSiteId` wins. Every instance that claims to serve the space, on any backend, must reproduce the probes within tolerance (cosine at least 0.999), checked by the web process at registration and after every engine upgrade. Replicated. |
| `SiteEmbeddingSpaceState` | `EmbeddingSpaceId`, `Role` (Active, Warming, Retired), `UpdatedAt` | Site-local. Exactly one space is **active** (queries and new content are embedded into it); a **warming** space is being backfilled; cut-over makes the warming space active and the old one retired only when every **embeddable** live source is embedded in the new space, and writes `Site.ServedEmbeddingSpaces` in the same transaction. A source is embeddable in a space when it is current and live, its lexically active generation is complete with at least one chunk, and its project's model policy allows the profile that serves the space; sources that are lexical-only by policy, that have no text (images, empty pages) or that are quarantined are outside the predicate, so one such source can neither block a cut-over nor make the reconciler retry for ever. A periodic **embedding reconciler** embeds locally any embeddable source that lacks a complete embedding in the active or warming space and whose origin site does not currently serve that space or has not published within a timeout, so a cut-over or restore at the peer never strands content here. The reconciler works in both directions: it also removes vectors of sources that have stopped being embeddable, so withdrawal is the same predicate applied periodically rather than a one-off reaction to a policy change. |
| `RenderedArtifact` | `SourceKind`, `SourceId`, `RendererVersion`, `LocationSchemeVersion`, `Kind` (ReadingViewHtml, ExtractedImage), `Path`, `CreatedAt`, `LastUsedAt` | **Site-local.** The reading-view HTML and extracted images for a document version or attachment, produced on demand by the site-local render job. Block ids in the view follow the same source-structure scheme as `Chunk.Location`, recorded as `LocationSchemeVersion`. Stored under `<data-root>/cache/rendered/`, outside the replicated blob pool and its collector; evicted by a size- and age-based cache policy and regenerated on the next view. |
| `IngestionState` | `SourceId`, `Readable`, `Viewable`, `LexicallyIndexed`, `SemanticallyIndexed` (per embedding space), `Error`, `UpdatedAt` | Site-local. Independent states: readable means downloadable; viewable means the reading view exists (immediate for PDF, text and images, after rendering for block-rendered formats); lexical and semantic indexing are separate because embeddings depend on an optional service. |
| `IndexChange` | `Sequence` (allocated from `SiteCounter.NextIndexSequence` under the same lock as the change sequence, so it is commit-ordered), `Kind` (GenerationPublished, EmbeddingsComplete, EmbeddingsWithdrawn, SourceMoved, SourceDeleted, SourceUndeleted, CurrentChanged, ProjectDeleted, ProjectUndeleted, VisibilityChanged, SpaceCutOver, SpaceRetired), `TargetId`, `CreatedAt` | Site-local durable feed consumed by every process that holds an in-memory index (see "Index ownership"). `EmbeddingsComplete` is emitted only when every chunk of a generation has a vector in the space, never per batch. Page-level events apply to the page's revisions **and to all of its attachments**. |
| Full-text index | PostgreSQL `tsvector` column on `Chunk` or SQLite FTS5 virtual table | Site-local derived data. |

### Assistant

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Conversation` | `Id`, `OwnerId`, `Title`, `ProjectScope` (list of project ids, or "all accessible"), `LastModelProfileId`, `ReviewOptIn`, `CreatedAt`, `UpdatedHlc` | Private to its owner. `ReviewOptIn` can only be true for a conversation scoped to exactly one project and is a later-phase feature. `LastModelProfileId` is the default for the next message; a user may pick a different profile per message. |
| `Message` | `Id`, `ConversationId`, `Role` (User, Assistant, System), `Content`, `CreatedAt`, `Hlc`, `TokenUsage`, `ModelProfileId`, `Taint`, `PromptSourceIds` | Immutable. `PromptSourceIds` is the set of every source (revision, version or attachment) whose passage entered the prompt that produced this message, cited or not, **plus the prompt sources of every earlier message in the conversation**, for user messages as well as assistant messages: the user has seen every earlier answer and may restate it, so taint is monotone along the conversation. `Taint` is the set of project ids those sources belonged to at the time, kept for display. The **effective taint** used at query time is computed over `PromptSourceIds`, **fail-closed**: a message is eligible for a prompt only if every id in the set resolves to an existing, live source in a live project within the current scope, counted against the set's size, so a purged or not-yet-arrived source excludes the message rather than vanishing from a join. Because taint is monotone, the history given to the model is the longest prefix of the conversation whose messages are all eligible. Moving or deleting a document that was wrongly shared therefore taints every answer that drew on it, and every message after it, whether or not the answer cited it. `ModelProfileId` records which profile produced an assistant message. |
| `ProjectModelPolicy` | `ProjectId`, `IsRestricted`, `AllowedProfileIds`, `DefaultProfileId`, `UpdatedHlc` | Replicated. **Fail-closed:** when `IsRestricted` is true, only the listed profiles may receive this project's content; an empty list then means no profile may. `IsRestricted` is a register that, once set, is only cleared explicitly. The policy applies to **every profile role**: chat, embedding and rerank. A restricted project whose allow-list omits the site's embedding profile is indexed lexically only, and the project dashboard says so; whether a source may have vectors in a space is the **embeddable predicate**, evaluated in three places so that nothing depends on an event: at query time (the search-eligibility predicate), at apply time (a `PublishEmbeddings` for a source that is not embeddable here is not stored), and by the embedding reconciler, which removes `Embedding` rows of sources that are no longer embeddable (after a policy restriction or a move into a lexical-only project) and emits `IndexChange(EmbeddingsWithdrawn)` as an optimisation for in-memory indexes; unverified (external) embedding profiles are never used for a restricted project's content. The policy governs the project's stored text, not the user's own words: the user's typed question is embedded into the active space whenever any project in scope allows that profile, exactly as it goes to the user's chosen chat profile, and the composer shows which projects in scope are lexical-only. **Model-generated intermediate text is not the user's own words:** a rewritten query carries the effective taint of every message in the prompt that produced it, and is sent to a profile (embedding, rerank or chat) only if every project in that taint allows it; otherwise the user's typed words are used for that destination. Also governs history: a message whose effective taint includes this project is sent only to profiles this policy allows. |
| `ModelProfileAccess` | `ProfileId`, `IsRestricted`, `PrincipalIds`, `UpdatedHlc` | Replicated. **Fail-closed** in the same way: a restricted profile with an empty principal list is usable by nobody, so removing the last group never opens the profile to everyone. |
| `Citation` | `MessageId`, `Index`, `SourceKind`, `SourceId` (revision or version id), `GenerationId`, `Ordinal`, `Location`, `QuotedText`, `Score` | One shape, used everywhere. `GenerationId` and `Ordinal` identify the cited chunk and keep its generation from being garbage-collected; `SourceId` and `Location` let the viewer open the right place even after a newer generation exists; `QuotedText` lets the UI highlight the passage if the location scheme changes. |
| `ModelProfile` | `Id`, `Name`, `Role` (Chat, Embedding, Rerank), `Backend` (Builtin, External), `ModelFileHash` (built-in) or `EndpointIdentity` (external), `EmbeddingSpaceId` (embedding profiles), `ContextPerSlot`, `KvCacheType`, `Parameters`, `HasSystemRole`, `IsSiteDefault`, `IdentityVerified`, `UpdatedHlc` | Replicated. One exact model identity: file hash, **per-slot context length** and **KV-cache type** are all part of the profile, because each changes answers; an instance serves a profile only if it matches all three, so every instance of a profile has the same per-slot context. External OpenAI-compatible profiles cannot be hash-verified, carry `IdentityVerified = false`, and are excluded from every project allow-list by default. Which instances serve a profile at a given site is learned from registration (`InferenceHost`). |
| `InferenceHost` | `Id`, `Name`, `Address`, `HardwareProfile`, `ClientCertificateThumbprint`, `ServerCertificateThumbprint`, `IsEnabled` (default **false**), `LastHeartbeatAt`, `Health`, `Instances` (profile id, instance id, devices, slots, free slots, memory use, probe check result) | Site-local. A host is identified by its client certificate; its address is bound to that certificate at approval time and the router connects only to that address, verifying the host's server certificate. New hosts are disabled until a System Administrator approves them, and every host is disabled again pending re-approval when a backup is restored (unless `--keep-site-credentials`). |

### Platform

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Site` | `Id`, `Name`, `PublicAddress`, `CreatedAt`, `CurrentIncarnation`, `CurrentIncarnationHlc`, `RetiredIncarnations` (grow-only map: incarnation id to the **maximum** fence sequence seen), `ServedEmbeddingSpaces` | One row per site in the mesh; replicated. The current incarnation is the highest-`CurrentIncarnationHlc` incarnation **not present in `RetiredIncarnations`**; retired is final, and on every update the retired map is merged **first**, its keys are removed from the candidates, and only then is the highest remaining candidate chosen and the other remaining candidates retired automatically with a fence equal to the observer's received sequence for them. `RetiredIncarnations` merges by per-key maximum, never by last-writer-wins. `ServedEmbeddingSpaces` is written in the same transaction as the site's cut-over or space retirement and re-asserted with a fresh HLC after a restore or seed. |
| `SiteCounter` | `SiteId`, `Incarnation`, `NextSequence`, `NextIndexSequence`, `LastHlc`, `LastHlcBootId`, `LastHlcBootClock` | Site-local. The single row from which `Change.Sequence`, `IndexChange.Sequence` and the transaction's HLC are allocated under one row lock, taken under a lock timeout and held only across local row writes (limits and the phase 0 load target are in the replication document). `LastHlcBootId` and `LastHlcBootClock` record the boot and the suspend-counting monotonic reading at the last stamp, so the clock-jump guard has elapsed-time evidence across a service restart; after a reboot it relies on corroboration instead. |
| `ReplicationPeer` | `SiteId`, `ReplicationUrl`, `IssuerAndSubject`, `PinnedThumbprints`, `IsEnabled`, `LastSuccessAt`, `LastError`, `LastReportedWatermarks` | Site-local. `LastReportedWatermarks` is what the peer last acknowledged as applied, used for log retention. |
| `ReplicationCursor` | `OriginSiteId`, `OriginIncarnation`, `ReceivedSequence`, `AppliedWatermark` | Site-local, one per incarnation including retired ones, **never pruned**: the retired map is grow-only, and a retired stream without a cursor would be re-pulled from sequence zero in every cycle. `ReceivedSequence` drives the next pull and advances past buffered changes; `AppliedWatermark` is the highest sequence below which nothing is buffered. A retired stream whose received sequence has reached its fence is a no-op until the fence rises. |
| `BufferedChange` | `ChangeId`, `Reason` (MissingDependencies, UnknownOperation, ClockSkew), `MissingDependencies`, `ReceivedAt` | Site-local: changes held until their dependencies exist, the site is upgraded, or local time catches up. The blobs a buffered change names are live to the collector while the row exists. |
| `Change` | `Id`, `OriginSiteId`, `OriginIncarnation`, `Sequence`, `Hlc`, `CreatedAt`, `EntityType`, `EntityId`, `Operation`, `Payload` (JSON), `Dependencies`, `ActorId`, `BlobHashes` | The replication log itself. Every site stores its own changes and its copies of the peer's; rows are immutable, transferred by the protocol rather than replicated as an entity, and pruned by the retention rules. `CreatedAt` is the origin's wall-clock time, used for age-based decisions in place of the HLC. |
| `Job` | `Id`, `Type`, `Payload`, `Status`, `LeaseOwner`, `LeaseExpiresAt`, `Attempts`, `RunAfter` | Site-local work queue. Leasing is portable across providers: `UPDATE Job SET Status = 'Running', LeaseOwner = @me, LeaseExpiresAt = @until WHERE Id = @id AND (Status = 'Queued' OR (Status = 'Running' AND LeaseExpiresAt < @now))` with a row-count check; finished jobs are never re-leased. |
| `BlobPin` | `Owner` (backup id, replication batch id or upload id), `BlobHash`, `ExpiresAt` | Site-local: blobs pinned against garbage collection by a running backup, a replication prefetch or an upload dedup hit. |
| `AuditEvent` | `Id`, `Hlc`, `CreatedAt`, `Class` (Administrative, Activity), `SiteId`, `ActorId`, `Action`, `TargetType`, `TargetId`, `Details` | Immutable, replicated. Token revocations, inference host disables and peer changes are audit events as well as site-local writes, so a restored site can re-apply them from the peer's stream. **Retention is by class and by `CreatedAt`:** administrative events (permissions, roles, policies, restores, incarnations, purges, expunges, host and peer changes) are kept indefinitely by default; activity events (logins, assistant queries, administrative reads), which dominate the volume, are kept for a configurable period (default two years, never less than the backup retention period) and then removed at each site once the peer has acknowledged them, after an optional export. Activity events that accompany no other write are committed in batches. |
| `PurgedEntity` | `EntityId`, `EntityType`, `Reason` (Retention, Expunge), `PurgedHlc`, `ActorId` | **Replicated, grow-only, never pruned.** The record that an entity was hard-deleted; a few dozen bytes each. Purged is final: a change to a purged entity, or to something it owned, is a recorded no-op; a dependency on one is satisfied; a reference to one is ineffective by projection (a page whose project is purged is orphaned and shown to System Administrators). Purging removes the entity's rows, revisions or versions, attachments, generations, chunks, embeddings and rendered views, blanks the `QuotedText` of citations to it, and replaces the payloads of its remaining change-log rows with stubs so that sequences stay gap-free and no peer or seed is sent the content again. An **expunge** additionally redacts every message whose `PromptSourceIds` include a purged source. See [ADR-0016](decisions/ADR-0016-replicated-purge.md). |
| `Setting` | `Key`, `Value`, `Scope` (Site, Global), `UpdatedHlc` | Global settings replicate; site settings do not. `ActiveChunkingConfigurationId` is a global setting naming a `ChunkingConfiguration` row. |
| `BackupRecord` | `Id`, `StartedAt`, `CompletedAt`, `Location`, `Manifest`, `Verified`, `Step` | Site-local. `Step` records progress through the backup and restore state machines. |

## Replicated versus site-local tables

| Replicated | Site-local |
|------------|------------|
| Principal, LocalGroupMembership, RoleAssignment, Project, ProjectMembership, Page, PageRevision, Attachment, Document, DocumentVersion, Label, Blob (metadata, except `CondemnedAt`), ChunkingConfiguration, DerivationGeneration, Chunk, EmbeddingSpace, Embedding, Conversation, Message, Citation, ModelProfile, ProjectModelPolicy, ModelProfileAccess, Site, AuditEvent, PurgedEntity, Setting (Global) | GroupMembership (directory cache), UserProfile, PersonalAccessToken, RenderedArtifact, SiteEmbeddingSpaceState, IngestionState, IndexChange, full-text index, SiteCounter, ReplicationPeer, ReplicationCursor, BufferedChange, Job, BlobPin, BackupRecord, InferenceHost, Setting (Site) |

`Change` is in neither column: it is the log through which the replicated column travels, stored
at every site and pruned by retention. A **seed export** contains only the replicated column of this
table plus the cursors described in the replication document. A **backup** contains both columns,
except `RenderedArtifact` and the rendered cache files, which are regenerated; on restore the
site-local security rows (tokens, host approvals, peer thumbprints, sessions) are reset as described
in the backup document.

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
AND (for vector search) project.Id IN projects whose model policy allows the embedding profile
    of the active space
```

The last line makes vector eligibility a **projection of the policy**, resolved through the source
like ownership, not the result of an event having fired: a source moved into a lexical-only
project, or one whose vectors arrived late or were replayed after a restriction, is not returned by
vector search whether or not its `Embedding` rows have been removed yet.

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
against the database** until *k* verified results are collected or a bound is reached (default
sixteen times *k*), so an index that lags behind a move, delete or revocation can never return
text under stale ownership and does not starve the result set either; when the bound is hit the
result is marked partial and the index lag is reported, since a badly stale cache (a very large
project move) is an operational condition, not a search condition.

Every page and document action, not only search, applies the project liveness and visibility
checks through the same policy, so a project made private or deleted stops being readable on the
next action at every open circuit.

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
| Chunks (active generations) | 1,000,000 | **1,000,000 in-process until measured.** At about 1.5 KB per chunk in float16, ten million chunks would be 15 GB inside a web process sized at 16 to 32 GB, with a start-up of roughly ten minutes during which search is lexical-only, so the earlier ten-million figure is withdrawn. Phase 2 benchmarks exact search at one and ten million chunks in int8 (about 0.75 KB per chunk) and float16, int8 first, and the ceiling is restated from the result; beyond it, `pgvector` |
| Embedding storage (768 dims, float16) | 1.5 GB | scales linearly |
| Rendered-view cache | 10 GB, evicted by policy | configurable |
| Concurrent users | 50 | 500 per site |
| Blob store | 100 GB | limited by disk |

SQLite is recommended only up to roughly 100,000 chunks and a handful of concurrent writers.
