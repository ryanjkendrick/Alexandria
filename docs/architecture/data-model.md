# Data Model

This document describes the domain model and how it maps to storage. The model is shaped by the
rules in [convergence-rules.md](convergence-rules.md), which is the only place they are stated; the
notes below name the rule that governs a field (N-1, R-3, P-5 and so on) and do not restate it. In
brief:

1. **Identifiers need no coordination** (N-1), and rows that two sites can create independently
   have derived identifiers (N-2).
2. **History is immutable** (R-5): revisions, versions, generations, messages and audit events.
3. **Every mutable row is a last-writer-wins register** (R-1, R-2), a removal is a value on a row
   that is kept (R-3), and some state is a grow-only set (R-4).
4. **Structure is a projection, not a register** (P-1): the page tree, project keys, the current
   revision, conflict, liveness and the active generation are computed, never stored as replicated
   pointers and never repaired in place.
5. **Every mutation is recorded as a change**, written in the same transaction as the rows it
   describes; every replicated row records its origin coordinates (N-3), and nothing refers to a
   change identifier (N-4).
6. **A fact about one site is not stored on a shared row** (R-7).

Replicated references between rows are **not** database foreign keys (N-5).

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
    Principal ||--o| LocalCredential : "may have"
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
| `LocalGroupMembership` | `Id` (deterministic: hash of group and member), `GroupId`, `MemberId`, `IsMember`, `UpdatedHlc` | Replicated membership of local (non-directory) groups, one row per group and member (N-2). Removing a member writes `IsMember = false` and keeps the row (R-3). |
| `UserProfile` | `PrincipalId`, `Email`, `Preferences`, `LastSeenAt` | Site-local details that do not need to replicate, including the notices a user has dismissed. |
| `LocalCredential` | `PrincipalId`, `PasswordHash` (algorithm, iterations, salt and hash in one value), `IsEnabled`, `IsBreakGlass`, `MustChangePassword`, `FieldHlcs`, `UpdatedHlc` | **Replicated.** The password of a local account, as registers with per-field HLCs (R-2). A password change or a disable made at one site reaches the other, so an old password does not stay valid at the peer; and the bootstrap administrator and the break-glass accounts exist at both sites, which is what lets them be the login path when the link and the directory are down together. Disabling writes `IsEnabled = false` and keeps the row (R-3). The hash travels in seed exports and backups, which already hold all content and are protected accordingly, and is exposed by no API. |
| `LocalLoginState` | `PrincipalId`, `FailedCount`, `LockedUntil`, `LastLoginAt`, `RequireReset` | **Site-local** (R-6). Failed-login counters and lockout are per site, so a guesser has the attempt budget once at each site; lockouts are audit events and so visible at both. Break-glass accounts get progressive delays but no hard lockout, so nobody can lock the recovery path by guessing. `RequireReset` is set by a restore and blocks login until the password is reset (see the backup document). |
| `PersonalAccessToken` | `Id`, `PrincipalId`, `Name`, `TokenHash`, `Scopes`, `ExpiresAt`, `RevokedAt` | Site-local; a token is issued by and valid at one site, and is never part of a seed export. `Scopes` are intersected with the principal's effective role inside `ProjectAccessPolicy` on every API call. Every token is revoked when a backup is restored (the backup may predate a revocation), unless the operator passes `--keep-site-credentials`; revocations are also written as replicated audit events and re-applied from the peer's stream after a restore. |
| `RoleAssignment` | `Id` (deterministic: hash of `SubjectKind`, `SubjectId`, `SystemRole`), `SubjectKind` (User, Group), `SubjectId`, `SystemRole` (SystemAdministrator, ProjectCreator), `IsRevoked`, `UpdatedHlc` | **Replicated.** System roles held directly by a user, and the mapping from a group to a system role; a group is a directory group or a local group, and both are principals. There is **one row per subject and role** (N-2, R-3): two sites that grant the same role while disconnected write the same row, so a revocation revokes the grant everywhere and a later re-grant is compared with it by HLC. A random identifier would have made two rows, of which a revocation reached one. Changing a row invalidates the circuit-level access cache of every affected user. |

### Portal

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Project` | `Id`, `RequestedKey`, `Key` (projected), `Name`, `Description`, `Visibility` (Private, Internal), `IsArchived`, `Deletes` (grow-only set of `(DeletedHlc, ObservedWatermarks, ObservedAbove)`), `RestoreHlc`, `IsDeleted` (projected), `HasUnseenContent` (projected), `FieldHlcs`, `UpdatedHlc` | `Internal` projects are readable by every authenticated user. `RequestedKey` is the register and `Key` the projection (P-3). `IsArchived` hides a project from navigation but keeps it readable to members. `Deletes` and `RestoreHlc` are the inputs of the project-liveness projection (P-6), which yields `IsDeleted` and `HasUnseenContent`. A deleted project and all its contents become inaccessible and are purged by retention (X-3), except while `HasUnseenContent` stands: the dashboard shows the project as "deleted with unseen content" until an Admin restores it or confirms the deletion. Changing `Visibility` or liveness invalidates every cached access decision for the project. |
| `ProjectMembership` | `Id` (deterministic: hash of project and principal), `ProjectId`, `PrincipalId`, `Role`, `UpdatedHlc` | One row per project and principal (N-2). `Role` is one of Viewer, Contributor, Editor, Admin or **None**: removing a member writes `None` and keeps the row (R-3), so a concurrent re-add or role change at the other site has a register to be compared with, and a removal that arrives after an older update still wins. Rows leave only when the project is purged (X-5). A change invalidates the cached access decisions of the principal. |
| `Page` | `Id`, `ProjectId`, `ProjectIdOrigin`, `RequestedParentId`, `ParentPageId` (projected), `Slug` (cosmetic, not unique), `Title`, `Position`, `Deletes` (grow-only set of `(DeletedHlc, DeletedHeads)`), `RestoreHlc`, `IsDeleted` (projected), `IsDeleteConflicted` (projected), `IsDisplaced` (projected), `FieldHlcs`, `UpdatedHlc` | The tree node. `RequestedParentId`, `Title`, `Position` and `ProjectId` are registers with per-field HLCs (R-2); `ProjectIdOrigin` holds the coordinates of the change that last wrote `ProjectId` (N-3). `ParentPageId` and `IsDisplaced` are the tree projection (P-2). `IsDeleted` and `IsDeleteConflicted` are the liveness projection (P-5) over `Deletes`, `RestoreHlc` and the revision graph. There is no current-revision pointer and no conflict flag on the row: both are projections over the revision graph (P-4). Page URLs are id-based (`/p/{id}/{slug}`), so slugs need not be unique ([ADR-0014](decisions/ADR-0014-id-based-page-urls.md)). |
| `PageRevision` | `Id`, `PageId`, `ParentRevisionId`, `MergedFromRevisionIds` (list), `AuthorId`, `CreatedAt`, `Hlc`, `Markdown`, `Summary` | Immutable. The parent and merged-from edges form the revision graph that P-4 and P-5 read, and are dependencies of the `AddRevision` change (D-3). A merge revision may name any number of merged-from revisions, so a three-way or wider conflict resolves in one step. An expunged revision keeps a stub with its identifier, edges and HLC and loses its text, summary and author (X-6). |
| `Attachment` | `Id`, `PageId`, `BlobHash`, `FileName`, `MediaType`, `DeletedHlc`, `RestoreHlc`, `UpdatedHlc` | Files embedded in or attached to pages. Project ownership and liveness are inherited from the page, which the index consumer must honour when the page moves or is deleted. Its own liveness is a pair of registers rather than a set of delete records, because an attachment has no revision graph for a delete to observe (P-7). Its creation coordinates count as membership coordinates for the project-liveness projection (P-6). |
| `Document` | `Id`, `ProjectId`, `ProjectIdOrigin`, `FolderPath`, `Title`, `Deletes` (grow-only set), `RestoreHlc`, `IsDeleted` (projected), `IsDeleteConflicted` (projected), `FieldHlcs`, `UpdatedHlc` | An uploaded file with a version history. Current version, conflict, liveness and the delete-conflict banner are projections, as for pages (P-4, P-5), with the same `ProjectIdOrigin` (N-3). |
| `DocumentVersion` | `Id`, `DocumentId`, `ParentVersionId`, `MergedFromVersionIds` (list), `BlobHash`, `FileName`, `MediaType`, `SizeBytes`, `UploaderId`, `CreatedAt`, `Hlc`, `Comment` | Immutable. An expunged version keeps a stub with its identifier, edges and HLC and loses its file name, blob reference, uploader and comment (X-6). |
| `Label` / `LabelAssignment` | `Id` (deterministic: hash of the normalised name), `Name`; `Id` (deterministic: hash of label and target), label, target entity, `IsAssigned`, `UpdatedHlc` | Free-form tags on pages and documents. The same label created at both sites is one row (N-2), and there is one assignment row per label and target; removing a tag writes `IsAssigned = false` and keeps the row (R-3). |

### Content derived for search and retrieval

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Blob` | `Hash` (SHA-256), `SizeBytes`, `MediaType`, `StoredAt`, `CondemnedAt`, `SweepingAt` | **Site-local** index over the blob store (R-7, K-5). A row exists exactly when this site holds the bytes and has verified their hash, so a presence check can never be answered by a row that arrived ahead of its bytes. There is no reference count: references are derived by query when the garbage collector runs. `CondemnedAt` is set by the first GC phase and cleared by any new reference, pin, dedup hit or prefetch (see the GC barrier in the backup document). `SweepingAt` is set, under the row's lock, by the transaction that makes the final decision to delete; a path that finds it set treats the blob as absent. The size and media type another site needs travel on the referencing rows. |
| `ChunkingConfiguration` | `Id` (deterministic: SHA-256 of the canonical settings), `Tokenizer`, `TargetTokens`, `TokenCap`, `Overlap`, `CreatedAt` | **Immutable, content-addressed** chunking settings (N-2, G-2), replicated. Which configuration is active is the replicated register `Setting(ActiveChunkingConfigurationId)`. A monotone version number was rejected because two disconnected sites could each raise it to the same value with different settings, and generations derived under the two would then have shared an identity. |
| `DerivationGeneration` | `Id` (deterministic: SHA-256 of `SourceKind`, `SourceId`, `ExtractorVersion`, `ChunkerVersion`, `ConfigId`), `SourceKind` (PageRevision, DocumentVersion, Attachment), `SourceId`, `ExtractorVersion`, `ChunkerVersion`, `ConfigId`, `OutputHash`, `PublishedBySiteId`, `CreatedAt`, `Hlc` | An immutable set of chunks derived from one source by one tool chain under one `ChunkingConfiguration` (G-1). Replicated on publication. `OutputHash` is a hash of the chunk texts and locations; when two sites publish one generation with different hashes the origin's wins (G-3) and an alert names the source, so the platform-dependent extraction is fixed rather than hidden. Which generation of a source is **lexically active** is a projection (P-8); which is **semantically active** in a space is site-local. The row is kept until its source is purged, while its chunks are kept by the site-local predicate of G-6. |
| `GenerationStore` | `GenerationId`, `ChunksPresent`, `InactiveSince`, `InactiveSinceRunTime` | **Site-local.** Whether this site still holds a generation's chunks, and since when (on both clocks of K-2) the generation has been neither lexically nor semantically active for a current source. The collector removes the chunks of a generation that is not active, is not referenced by a `Citation` held here and has been inactive for the minimum age (G-6). Chunks are stored only when their hash equals the one the generation row records; a source that becomes current again without chunks is derived again, and if the result differs the chunk set is fetched from the peer (G-8). |
| `Chunk` | `Id` (deterministic: SHA-256 of `GenerationId`, `Ordinal`), `GenerationId`, `Ordinal`, `Text`, `Heading`, `Location` (`LocationSchemeVersion`, page number, block id, character offsets), `TokenCount` | Belongs to exactly one generation. Block ids in `Location` are derived from the **source structure**, not from the extractor's output: the paragraph identifier or paragraph path for DOCX, the paragraph ordinal for RTF, the page and text-item ordinal for PDF, the heading path and block ordinal for Markdown. They are stable across extractor versions and platforms, which is what lets a citation made at one site resolve in a reading view rendered at another with a different extractor build. The scheme is versioned separately (`LocationSchemeVersion`) and designed to change rarely; when a citation's scheme differs from the reading view's, the viewer falls back to a `QuotedText` search, which is a tested path, not an afterthought. Chunks carry **no** project or page ownership; authorisation and search eligibility are resolved through the source entity at query time (see "Search eligibility"), so a move or delete never leaves stale ownership on derived rows. |
| `Embedding` | `ChunkId`, `EmbeddingSpaceId`, `Vector` (binary: float16 or int8 array in a `bytea`/BLOB column), `Dimensions`, `OriginSiteId`, `OutputHash` | One row per chunk per embedding space, and the **only** place a vector is stored. Published as `PublishEmbeddings` per `(GenerationId, EmbeddingSpaceId)`: the vector array travels as a blob with the `OutputHash` of the chunk text that was embedded, and is judged against rows in the fixed order of D-4, so vectors of a losing text never persist against winning chunks and vectors of the winning text are never lost to a replay that delivered them before their generation. Duplicates are resolved by G-4. The blob is transport only: it is live while an unpruned or buffered change names it (K-5) and these rows do not reference it. Rows exist only for embeddable sources (G-5); the reconciler removes the vectors of a source that is superseded, deleted or made lexical-only. |
| `EmbeddingSpace` | `Id` (deterministic hash of model file hash, pooling, normalisation, truncation, query and document prefix templates; for an external profile, of its endpoint identity in place of the file hash, so that an external profile never shares a space with a built-in one), `ModelName`, `ModelFileHash`, `Dimensions`, `Settings`, `ProbeVectors`, `ProbeSiteId` | Immutable identity of a vector space, a derived-id row (N-2). `ProbeVectors` are reference embeddings of a fixed probe text set computed **by the web process through the router** when the space is created (never reported by a host about itself); if two sites create the same space while disconnected, the probe set from the lowest `ProbeSiteId` wins. Every instance that claims to serve the space, on any backend, must reproduce the probes within tolerance (cosine at least 0.999), checked by the web process at registration and after every engine upgrade. Replicated. |
| `SiteEmbeddingSpaceState` | `EmbeddingSpaceId`, `EmbeddingProfileId`, `Role` (Active, Warming, Retired), `UpdatedAt` | Site-local. `EmbeddingProfileId` is the exact profile this site runs for the space: local embedding sends a source's text to that profile only, and only where the project's policy allows it (G-5). Exactly one space is **active** (queries and new content are embedded into it); a **warming** space is being backfilled; cut-over makes the warming space active and the old one retired only when every **embeddable** source (G-5) is embedded in the new space, and writes `Site.ServedEmbeddingSpaces` in the same transaction. Sources that are lexical-only by policy, that have no text (images, empty pages) or that are quarantined are outside the predicate, so one such source can neither block a cut-over nor make the reconciler retry for ever. The **embedding reconciler** applies the same predicate in both directions (see the pipeline document). |
| `RenderedArtifact` | `SourceKind`, `SourceId`, `RendererVersion`, `LocationSchemeVersion`, `Kind` (ReadingViewHtml, ExtractedImage), `Path`, `CreatedAt`, `LastUsedAt` | **Site-local.** The reading-view HTML and extracted images for a document version or attachment, produced on demand by the site-local render job. Block ids in the view follow the same source-structure scheme as `Chunk.Location`, recorded as `LocationSchemeVersion`. Stored under `<data-root>/cache/rendered/`, outside the replicated blob pool and its collector; evicted by a size- and age-based cache policy and regenerated on the next view. |
| `IngestionState` | `SourceId`, `Readable`, `Viewable`, `LexicallyIndexed`, `SemanticallyIndexed` (per embedding space), `Error`, `UpdatedAt` | Site-local. Independent states: readable means downloadable; viewable means the reading view exists (immediate for PDF, text and images, after rendering for block-rendered formats); lexical and semantic indexing are separate because embeddings depend on an optional service. |
| `IndexChange` | `Sequence` (allocated from `SiteCounter.NextIndexSequence` under the same lock as the change sequence, so it is commit-ordered), `Kind` (GenerationPublished, EmbeddingsComplete, EmbeddingsWithdrawn, SourceMoved, SourceDeleted, SourceUndeleted, SourcePurged, CurrentChanged, ProjectDeleted, ProjectUndeleted, VisibilityChanged, SpaceCutOver, SpaceRetired), `TargetId`, `CreatedAt` | Site-local durable feed consumed by every process that holds an in-memory index (see "Index ownership"). `EmbeddingsComplete` is emitted only when every chunk of a generation has a vector in the space, never per batch. Page-level events apply to the page's revisions **and to all of its attachments**. A purge emits `SourcePurged` for every source it removes, so an in-memory index drops the vectors at once and does not wait for another event. |
| Full-text index | PostgreSQL `tsvector` column on `Chunk` or SQLite FTS5 virtual table | Site-local derived data. |

### Assistant

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Conversation` | `Id`, `OwnerId`, `Title`, `Kind` (Documents, General), `ProjectScope` (list of project ids, or "all accessible"), `LastModelProfileId`, `ReviewOptIn`, `CreatedAt`, `CreatedHlc`, `UpdatedHlc` | Private to its owner, who may delete it: a conversation is removed only by purge, at once, with its messages and citations (X-8, [ADR-0019](decisions/ADR-0019-conversation-deletion.md)). `Kind` is set at creation and never written again, so it needs no register; a general conversation retrieves nothing, has the empty set as its scope because of its kind, whatever `ProjectScope` holds (the empty set never means "all accessible"), and is offered only where the site lists a profile for it ([ADR-0018](decisions/ADR-0018-general-chat.md)). `ProjectScope` is a single list register by choice: only the owner writes it and it can only narrow what the owner may already read, so R-8 does not require rows. `ReviewOptIn` can only be true for a documents conversation scoped to exactly one project and is a later-phase feature. `LastModelProfileId` is the default for the next message; a user may pick a different profile per message. It is written only when a message is sent, and is proposed only where the site offers that profile to the conversation. |
| `Message` | `Id`, `ConversationId`, `Role` (User, Assistant, System), `Content`, `CreatedAt`, `Hlc`, `TokenUsage`, `ModelProfileId`, `InReplyToId`, `Outcome` (Complete, Incomplete), `Taint`, `PromptSourceIds` | Immutable; removed only with its conversation (X-8), or redacted by an expunge (X-7). `PromptSourceIds` is the set of every source (revision, version or attachment, each recorded with the page or document it belongs to, so that it can be judged after the source's rows are purged; X-7) whose passage entered the prompt that produced this message, cited or not, plus the prompt sources of every earlier message of the conversation that the writing site held (whether or not the model's context still had room for that message), for user messages as well as assistant messages; a message written in a general conversation has no source of its own, so the set is empty there unless an earlier message carried one. `Taint` is the set of project ids those sources belonged to at the time, kept for display. Whether a message may enter a later prompt (its effective taint, resolved fail-closed and checked for every message on its own) is defined in [ai-assistant.md](ai-assistant.md#retrieval-pipeline). `ModelProfileId` records which profile produced an assistant message. `InReplyToId` on an assistant message names the user message it answers, and `Outcome` records whether the answer finished (an interrupted answer, or one cut off by a full context, is incomplete); history is built from a question and its complete answer, ordered by the question's HLC. |
| `ProjectModelPolicy` | `ProjectId`, `IsRestricted`, `DefaultProfileId`, `FieldHlcs`, `UpdatedHlc` | Replicated. **Fail-closed:** when `IsRestricted` is true, only profiles with an allowed `ProjectModelPolicyEntry` may receive this project's content; with no allowed entry, no profile may. The allow-list is one row per profile and not a list on this row (R-8), because a list is replaced whole by its last writer and an edit of an older copy at the other site would bring a removed profile back. `IsRestricted` is a register that, once set, is only cleared explicitly. The policy applies to **every profile role**: chat, embedding and rerank. A restricted project whose allow-list omits the embedding profile a site runs is not embedded at that site, which finds it lexically unless another site supplies vectors in the same space under a profile the project allows, and the project dashboard says so; whether a source may have vectors in a space is the **embeddable predicate** (G-5), applied when a set arrives, at query time, by the reconciler and at cut-over, so that nothing depends on an event, with `IndexChange(EmbeddingsWithdrawn)` as an optimisation for in-memory indexes; unverified (external) embedding profiles are never used for a restricted project's content. The policy governs the project's stored text, not the user's own words: the user's typed question is embedded into the active space whenever any project in scope allows that profile, exactly as it goes to the user's chosen chat profile, and the composer shows which projects in scope are lexical-only. **Model-generated intermediate text is not the user's own words:** a rewritten query carries the effective taint of every message in the prompt that produced it, and is sent to a profile (embedding, rerank or chat) only if every project in that taint allows it; otherwise the user's typed words are used for that destination. Also governs history: a message whose effective taint includes this project is sent only to profiles this policy allows. |
| `ProjectModelPolicyEntry` | `Id` (deterministic: hash of project and profile), `ProjectId`, `ProfileId`, `IsAllowed`, `UpdatedHlc` | Replicated. One row per project and profile (N-2, R-8). Removing a profile from a project's allow-list writes `IsAllowed = false` and keeps the row (R-3), so the removal and a concurrent change at the other site are decided by HLC for that profile alone. |
| `ModelProfileAccess` | `ProfileId`, `IsRestricted`, `UpdatedHlc` | Replicated. **Fail-closed** in the same way: a restricted profile with no allowed `ModelProfileAccessEntry` is usable by nobody, so removing the last group never opens the profile to everyone. |
| `ModelProfileAccessEntry` | `Id` (deterministic: hash of profile and principal), `ProfileId`, `PrincipalId`, `IsAllowed`, `UpdatedHlc` | Replicated. One row per profile and principal (user or group), under the same rules as `ProjectModelPolicyEntry`. |
| `Citation` | `MessageId`, `Index`, `SourceKind`, `SourceId` (revision, version or attachment id), `SourceRootId` (its page or document), `GenerationId`, `Ordinal`, `Location`, `QuotedText`, `Score` | One shape, used everywhere. `GenerationId` and `Ordinal` identify the cited chunk and keep that generation's chunks from being collected at any site that holds the citation (G-6); `SourceId` and `Location` let the viewer open the right place even after a newer generation exists; `QuotedText` lets the UI highlight the passage if the location scheme changes. A citation is written in the same change as its message and removed with its conversation (X-8). Its quoted text is blank whenever its source, or the source's page or document, is purged, whether the purge or the citation arrived first (X-5). |
| `ModelProfile` | `Id`, `Name`, `Role` (Chat, Embedding, Rerank), `Backend` (Builtin, External), `ModelFileHash` (built-in) or `EndpointIdentity` (external), `EmbeddingSpaceId` (embedding profiles), `ContextPerSlot`, `KvCacheType`, `Parameters`, `HasSystemRole`, `IsRetired`, `IdentityVerified`, `UpdatedHlc` | Replicated. A profile is retired, never deleted (R-3), and which profile a site offers by default is a site setting, not a field here (R-7). `Parameters` include the maximum answer length, which the prompt builder sets aside in every prompt. One exact model identity: file hash, **per-slot context length** and **KV-cache type** are all part of the profile, because each changes answers; an instance serves a profile only if it matches all three, so every instance of a profile has the same per-slot context. External OpenAI-compatible profiles cannot be hash-verified, carry `IdentityVerified = false`, and are excluded from every project allow-list by default. Which instances serve a profile at a given site is learned from registration (`InferenceHost`). |
| `InferenceHost` | `Id`, `Name`, `Address`, `HardwareProfile`, `ClientCertificateThumbprint`, `ServerCertificateThumbprint`, `IsEnabled` (default **false**), `LastHeartbeatAt`, `Health`, `Instances` (profile id, instance id, devices, slots, free slots, memory use, probe check result) | Site-local. A host is identified by its client certificate; its address is bound to that certificate at approval time and the router connects only to that address, verifying the host's server certificate. New hosts are disabled until a System Administrator approves them, and every host is disabled again pending re-approval when a backup is restored (unless `--keep-site-credentials`). |
| `UsageRecord` | `Hour`, `PrincipalId`, `ModelProfileId`, `InstanceId`, `Kind`, `Answers`, `Cancelled`, `PromptTokens`, `AnswerTokens`, `LatencyTotal`, `LatencyMax`, `LatencyBuckets` | Site-local (R-6, R-7): one row per hour, principal, profile, instance and conversation kind, added to when this site generates an answer. It holds **no conversation or message identifier**, so capacity figures and the per-principal load on the dashboard do not change when a conversation is deleted. A cancelled generation counts its tokens and is left out of the latency figures; `LatencyBuckets` holds counts in fixed ranges, from which percentiles are estimated. It is not anonymous: it is a history of each principal's use by the hour, and beside the audit log an hour's figures can usually be attributed to the conversations active in it. Kept as long as activity audit events. |

### Platform

| Entity | Key fields | Notes |
|--------|-----------|-------|
| `Site` | `Id`, `Name`, `PublicAddress`, `CreatedAt`, `CurrentIncarnation`, `CurrentIncarnationHlc`, `RetiredIncarnations` (grow-only map: incarnation id to the **maximum** fence sequence seen), `ServedEmbeddingSpaces` | One row per site in the mesh; replicated. Which incarnation is current and how the retired map merges are rules I-3 to I-5. `ServedEmbeddingSpaces` is written only by the site it describes (R-7), in the same transaction as that site's cut-over or space retirement, and re-asserted with a fresh HLC after a restore or seed. |
| `SiteCounter` | `SiteId`, `Incarnation`, `NextSequence`, `NextIndexSequence`, `LastHlc`, `LastHlcBootId`, `LastHlcBootClock`, `RunTime`, `WebInstanceId` | Site-local. `RunTime` is the running-time counter of K-2: persisted, advanced only from the suspend-counting monotonic clock while the service runs, never set from the wall clock. `WebInstanceId` is the fencing token of the one web process a site runs ([ADR-0001](decisions/ADR-0001-dotnet-modular-monolith.md)). The single row from which `Change.Sequence`, `IndexChange.Sequence` and the transaction's HLC are allocated under one row lock, taken under a lock timeout and held only across local row writes (limits and the phase 0 load target are in the replication document). `LastHlcBootId` and `LastHlcBootClock` record the boot and the suspend-counting monotonic reading at the last stamp, so the clock-jump guard has elapsed-time evidence across a service restart; after a reboot it relies on corroboration instead. |
| `ReplicationPeer` | `SiteId`, `ReplicationUrl`, `IssuerAndSubject`, `PinnedThumbprints`, `IsEnabled`, `LastSuccessAt`, `LastError`, `LastReportedWatermarks`, `DeregisteredAt` | Site-local. `LastReportedWatermarks` is what the peer last acknowledged as applied, used for retention. A disabled peer still holds the log and tombstones; a deregistered one holds nothing and returns only by being seeded (K-4). |
| `ReplicationCursor` | `OriginSiteId`, `OriginIncarnation`, `ReceivedSequence`, `AppliedWatermark` | Site-local, one per incarnation including retired ones, and never pruned (I-7). `ReceivedSequence` drives the next pull and advances past buffered changes; `AppliedWatermark` is the highest sequence below which nothing is buffered (D-5). |
| `BufferedChange` | `ChangeId`, `Reason` (MissingDependencies, UnknownOperation, ClockSkew), `MissingDependencies`, `ReceivedAt` | Site-local: changes held until their dependencies exist, the site is upgraded, or local time catches up. The blobs a buffered change names are live to the collector while the row exists. |
| `Change` | `Id`, `OriginSiteId`, `OriginIncarnation`, `Sequence`, `Hlc`, `CreatedAt`, `StoredAt`, `StoredRunTime`, `EntityType`, `EntityId`, `PurgeScope`, `Operation`, `Payload` (JSON), `Dependencies`, `ActorId`, `BlobHashes`, `IsStub` | The replication log itself. Every site stores its own changes and its copies of the peer's; rows are immutable except that a purge replaces a payload by a stub or by a redacted form (X-2, X-5, X-7), transferred by the protocol rather than replicated as an entity, and pruned by K-1. `CreatedAt` is the origin's wall-clock time; `StoredAt` and `StoredRunTime` are this site's wall clock and running-time counter when it stored the row; the age of anything about to be removed must pass on both clocks of K-2. `PurgeScope` lists the purgeable entities a change belongs to (X-9) and is checked against the purge set before anything else (X-2). A **stub** has `IsStub` set and keeps `Id`, the coordinates, `Hlc`, `EntityType`, `EntityId`, `PurgeScope`, `Operation` and, for a revision, the graph fields of X-6, with no `Payload` and no `BlobHashes`; it is a recorded no-op wherever it is received. A `Purge` is never a stub and carries the removal version of D-9 and the root of the entity it purges. `ActorId` is empty on the purge that is an owner's deletion of their own conversation. The table is part of every backup (see below). |
| `Job` | `Id`, `Type`, `Payload`, `Status`, `LeaseOwner`, `LeaseToken`, `LeaseExpiresAt`, `Attempts`, `RunAfter` | Site-local work queue. Leasing is portable across providers: `UPDATE Job SET Status = 'Running', LeaseOwner = @me, LeaseExpiresAt = @until WHERE Id = @id AND (Status = 'Queued' OR (Status = 'Running' AND LeaseExpiresAt < @now))` with a row-count check; finished jobs are never re-leased. Execution is **at least once**, and a worker that outlives its lease is fenced. Each acquisition increments `LeaseToken`. Renewal, which a running worker does well inside the lease period, and completion are both `UPDATE ... WHERE Id = @id AND LeaseToken = @token` with a row-count check, so a worker that paused past its lease can neither extend nor complete a job another worker now holds. Effects are fenced or idempotent, by kind: a publication to the database verifies the token in the same transaction and rolls back if it has changed; files are written under their content address, or under a scratch name that carries the token, so two attempts never write one path and a stale attempt's leftovers are swept; a call to an inference host or a peer is repeatable by design (a second embedding of a chunk is the duplicate of G-4). |
| `BlobPin` | `Owner` (backup id, replication batch id, upload id or seed-export id), `BlobHash`, `ExpiresAt` | Site-local: blobs pinned against garbage collection by a running backup, a replication prefetch, an upload dedup hit or a seed export that a new site is still fetching. |
| `AuditEvent` | `Id`, `Hlc`, `CreatedAt`, `Class` (Administrative, Activity), `SiteId`, `ActorId`, `Action`, `TargetType`, `TargetId`, `Details` | Immutable, replicated. `Details` holds identifiers and enumerated values, never a title, a file name or content, because an audit event outlives the purge of what it concerns (X-9); the reason typed for an expunge is the one free text. Token revocations, inference host disables, peer changes and removals from the general-chat list are audit events as well as site-local writes, so a restored site can re-apply them from the peer's stream. **Retention is by class, with ages measured by K-2:** administrative events (permissions, roles, policies, restores, incarnations, purges, expunges, host and peer changes) are kept indefinitely by default; activity events (logins, assistant queries, an owner's deletion of their own conversations, administrative reads), which dominate the volume, are kept for a configurable period (default two years, never less than the backup retention period) and then removed at each site once the peer has acknowledged them, after an optional export; this is the one scheduled removal of replicated rows that are neither purged nor derived (K-3). Activity events that accompany no other write are committed in batches. |
| `PurgedEntity` | `EntityId`, `EntityType`, `Reason` (Retention, Expunge, OwnerDelete), `PurgedHlc`, `ActorId`, `Expunged`, `ExpungeReason`, `ExpungeActorId`, `ExpungeHlc`, origin coordinates, `Stub` (for a revision or version: owning entity, parent and merged-from edges, HLC, coordinates) | **Replicated, grow-only, never pruned** (X-1), keyed by `EntityId`; on the order of a hundred bytes each with its index. The fields merge as X-1 says: the lowest `PurgedHlc` with its reason and actor, and `Expunged` once any purge of the entity was an expunge, so two sites that purge one entity end with the same row and both apply an expunge's effects (X-7); coordinates and stub are those of the lowest-HLC purge. `ActorId` is empty for an `OwnerDelete`, which needs no record of who deleted. `EntityType` covers projects, pages, documents and, for an expunge, single revisions, versions and attachments (X-6), and conversations, whose purge is their owner's delete or an administrator's expunge (X-8); the purge of a revision or version carries its stub, so a site that receives the purge before the revision still builds the same graph. What happens to later changes is X-2, what a purge removes is X-5, and an **expunge**, which also redacts messages, is X-7. See [ADR-0016](decisions/ADR-0016-replicated-purge.md). |
| `Setting` | `Key`, `Value`, `Scope` (Site, Global), `UpdatedHlc` | Global settings replicate; site settings do not. `ActiveChunkingConfigurationId` is a global setting naming a `ChunkingConfiguration` row. The default chat, embedding and rerank profiles a site offers are site settings (R-7), as is `GeneralChatProfileIds`, the chat profiles a site offers for general chat, which is empty by default, offers only built-in, verified, unretired chat profiles, loses a profile when that profile is retired, and is emptied by a restore ([ADR-0018](decisions/ADR-0018-general-chat.md)). |
| `BackupRecord` | `Id`, `StartedAt`, `CompletedAt`, `Location`, `Manifest`, `Verified`, `Step` | Site-local. `Step` records progress through the backup and restore state machines. |

## Replicated versus site-local tables

| Replicated | Site-local |
|------------|------------|
| Principal, LocalCredential, LocalGroupMembership, RoleAssignment, Project, ProjectMembership, Page, PageRevision, Attachment, Document, DocumentVersion, Label, LabelAssignment, ChunkingConfiguration, DerivationGeneration, Chunk, EmbeddingSpace, Embedding, Conversation, Message, Citation, ModelProfile, ProjectModelPolicy, ProjectModelPolicyEntry, ModelProfileAccess, ModelProfileAccessEntry, Site, AuditEvent, PurgedEntity, Setting (Global) | GroupMembership (directory cache), UserProfile, LocalLoginState, PersonalAccessToken, Blob, GenerationStore, RenderedArtifact, SiteEmbeddingSpaceState, IngestionState, IndexChange, full-text index, SiteCounter, ReplicationPeer, ReplicationCursor, BufferedChange, Job, BlobPin, BackupRecord, InferenceHost, UsageRecord, Setting (Site) |

`Change` is in neither column: it is the log through which the replicated column travels, stored
at every site and pruned by retention (K-1). A **seed export** contains only the replicated column
of this table plus the cursors described in the replication document; chunks and vectors travel in
it for current sources only (G-6). A **backup** contains both columns **and the `Change` table**:
the fence rule (I-2) relies on a restored site still holding the changes it made after its peer's
cursor, and they exist nowhere else. A backup omits `RenderedArtifact` and the rendered cache
files, which are regenerated, and after a restore the `Blob` table is reconciled against the
store. On restore the site-local security rows (tokens, host approvals, sessions, login state) are
reset as described in the backup document.

Replicated rows leave a site only as K-3 lists: by purge, by retention of activity audit events,
and, for derived rows, by the site-local predicates of G-5 and G-6.

## Search eligibility

Chunks can exist for revisions and versions that are no longer current: they are kept while a
citation refers to them and for a retention window after they are superseded (G-6). Ordinary
search and retrieval therefore apply an explicit
**current, live-source predicate**, evaluated through the source entity at query time:

```
source is the current revision/version of its page/document/attachment (projection)
AND chunk.Generation is the lexically active generation for that source
    (or, for vector search, the semantically active generation of that source in the active space)
AND page/document is live (projection), its project is live,
AND project.Id IN AccessibleProjectIds
AND (for the assistant) project.Id IN projects whose model policy allows the chosen profile
AND (for vector search) project.Id IN projects whose model policy allows an eligible embedding
    profile of the active space (G-5)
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

The vector index loads **only eligible chunks**: the vectors of the semantically active generation
of current, live sources in the active space. Full-text entries likewise exist only for the
lexically active generation of current sources, and are removed when a revision is superseded, so
a page edited five hundred times is indexed once, not five hundred times. The index holds a cached
copy of each chunk's source, project and liveness so that the pre-filter can run in memory; the cache is updated for a page's revisions **and all its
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
| Embedding storage (768 dims, float16) | 1.5 GB | scales linearly with current content; vectors are stored once, in `Embedding` rows |
| Chunks of superseded revisions | bounded by the citations to them, plus the minimum age (90 days) of edits | neither indexed nor loaded into memory (G-6) |
| Revision text and blobs | grows with history | kept until purged; this, not derived data, is what scales with the number of edits |
| Rendered-view cache | 10 GB, evicted by policy | configurable |
| Concurrent users | 50 | 500 per site, an estimate for the one web process a site runs ([ADR-0001](decisions/ADR-0001-dotnet-modular-monolith.md)), to be measured |
| Conversations and messages | grows with use | removed only when a conversation is deleted or expunged (X-8) |
| Purge set | one row of about a hundred bytes for each purged entity, deleted conversations included | never pruned, and carried in every seed (X-1) |
| Blob store | 100 GB | limited by disk |

SQLite is recommended only up to roughly 100,000 chunks and a handful of concurrent writers. It
runs with secure delete on, set on every connection the web process, the worker and the CLI open
because the setting is per connection, and its full-text index is created with that index's own
secure-delete option, so content removed by a purge is overwritten in the database file; a purge
is followed by a checkpoint that truncates the write-ahead log, whose freed blocks are released
and not overwritten. PostgreSQL gives no such guarantee: the vacuum that follows a purge makes
the space reusable and does not overwrite it
([ADR-0019](decisions/ADR-0019-conversation-deletion.md)).
