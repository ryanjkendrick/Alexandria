# P1A-1, part 0: the inventory

What the data model asks for against what the phase 0 model holds, at `ff2fb01`. Everything here is
**read from the code and the documents**; nothing was built or run. Where a statement rests on the
behaviour of a package and not on this repository, it says so.

Decisions 121 to 123 are later than this reading. What they add to the package is marked *1A, by decision
122* (or 123) where it belongs below; the rest stands as it was read.

Short names: *DM* is [data-model.md](../architecture/data-model.md), *Persistence* is
`src/Alexandria.Infrastructure/Persistence`, *Sites* is `src/Alexandria.Replication/Sites`.

## 1. The table

Column: **R** replicated, **L** site-local, **C** change log. State: **equal**; **different**;
**absent, slice** (with the package that needs it); **absent, later** (not of this phase).

True of every replicated table, and not repeated below:

- Each has `OriginSiteId`, `OriginIncarnation` and `OriginSequence` (N-3), which DM does not list per row.
- *OriginHlc* means that the row also keeps the HLC of the creation that won (N-2, N-3, D-7). DM names
  no such column. A row whose only difference is this one is counted as equal.
- DM's projected fields are shadow columns: in the database, not on the row type.

### Identity

| Entity | Col. | State | Differences | Silence or contradiction |
|---|---|---|---|---|
| Principal | R | different | Missing: the group's SID. Extra: `FieldHlcs`, *OriginHlc*. Key declared as derived for every row, though a local principal's is a v7 | **No field holds the name a local user signs in with**, and `DisplayName` is not unique. DM says group principals "also store their SID" and names no field for it |
| GroupMembership | L | absent, later (1B) | | |
| LocalGroupMembership | R | equal, *OriginHlc* | | |
| UserProfile | L | absent, later | | No slice package names it |
| LocalCredential | R | equal, *OriginHlc* | | The code hashes with PBKDF2, SHA-256, one iteration count for the site (`Sites/Writes.Access.cs:514`); the documents name the framework's Identity hasher with HMAC-SHA512. Both fit the column |
| LocalLoginState | L | **absent, slice** (P1A-4, P1A-14) | | `security.md` asks for a delay per account **and source address**, a refusal of an address after ten failures, and one attempt in 30 s after ten in a row. No field or row holds an address, a last failure or a next permitted time. Section 10 of the plan puts lockout in 1B; the restore of P1A-14 needs `RequireReset` |
| PersonalAccessToken | L | absent, later (1B) | | |
| RoleAssignment | R | equal, *OriginHlc* | | |
| **Session** | L | **absent, slice** (P1A-4, P1A-14) | **Not an entity of DM** | See below |

**What the documents give for a session:**

- ASP.NET Core cookie authentication, data-protection keys per site, so a session is site-local
  (`identity-and-permissions.md` 38-39);
- the cookie is `HttpOnly`, `Secure`, `SameSite=Lax`, host-only; expiry slides; revocation is on the
  server (`security.md` 42-44);
- a restore ends every session, unless `--keep-site-credentials` is given; DM line 156 counts sessions
  among the site-local security rows that are reset;
- it can be forced to re-evaluate; it is signed out when cached groups expire (24 h, directory only);
  the access set is cached in memory per session.

**What they do not give:** a table or its name; a key; any field; the idle and the absolute lifetime;
what the cookie carries (an identifier, or the whole ticket); whether a stored identifier is hashed;
whether revocation is of one session, of a principal's, or of the site's; what a disabled account or a
changed password does to open sessions, also when either arrives by replication; when expired rows go.
The "Replicated versus site-local" table does not list sessions either.

### Portal

| Entity | Col. | State | Differences | Silence or contradiction |
|---|---|---|---|---|
| Project | R | equal | | |
| ProjectMembership | R | equal, *OriginHlc* | | |
| Page | R | different | Missing: `Slug` | |
| PageRevision | R | different | Missing: `Summary`. Extra: `IsStub`; `AuthorId`, `CreatedAt`, `Markdown` nullable for stubs (X-6) | |
| Attachment | R | different | Missing: `UpdatedHlc`. Extra: `DeletedOriginSite`, `DeletedOriginIncarnation`, `DeletedOriginSequence`, `DeletedCreatedAt` | The note on `Blob` says size travels on the referencing rows; an attachment has no size in DM or in the code |
| Document | R | equal | | |
| DocumentVersion | R | different | Missing: `Comment` (P1A-13, if the upload form has one). Extra: `IsStub`; `BlobHash`, `FileName`, `MediaType`, `SizeBytes`, `UploaderId`, `CreatedAt` nullable for stubs | |
| Label, LabelAssignment | R | equal, *OriginHlc* | The target is one reference column (kind and id) | |

### Derived

| Entity | Col. | State | Differences | Silence or contradiction |
|---|---|---|---|---|
| Blob | L | **absent, slice** (P1A-5) | | |
| ChunkingConfiguration | R | equal, *OriginHlc* | | |
| DerivationGeneration | R | different, shape only | `SourceKind` + `SourceId` are one reference column; `SourceRootId` is a reference with its kind | |
| GenerationStore | L | different | Extra: `Source`, `HeldSinceRunTime`, `DerivedHash`, `PeerLacksChunks`, `OutputDiffered` | |
| Chunk | R | **different, needed by the slice** (P1A-9, P1A-10, P1A-11) | Missing: `Heading`, `Location` (scheme version, page, block id, offsets), `TokenCount` | The output hash is to cover texts **and locations**; `GenerationOutput.Of` hashes ordinals and texts, and `GenerationPayload.Chunks` is a list of strings. Whether heading and token count enter the hash is not said |
| Embedding | R | different | Missing: `Dimensions`. Extra: `Id` (derived), `GenerationId`, `Hlc` | |
| EmbeddingSpace | R | different | Missing: `ModelName`. Extra: `Backend`, *OriginHlc*. `ModelFileHash` is `ModelIdentity`; `ProbeVectors` holds a content hash | |
| SiteEmbeddingSpaceState | L | different, names only | `SpaceId`, `ProfileId` for `EmbeddingSpaceId`, `EmbeddingProfileId` | |
| RenderedArtifact | L | absent, later (1B) | | Text, Markdown and PDF are viewed without it |
| IngestionState | L | **absent, slice** (P1A-9, P1A-13) | | The kind of the source; the form of "per embedding space"; how a quarantine (`Failed: resource limit`) is told from an error that may pass; how a restore marks a row stale |
| IndexChange | L | **absent, slice** (P1A-10) | | `TargetId` has no kind, though the events target sources, pages, projects and spaces; pruning is not described; **the durable cursor of a serving process has no entity** |
| Full-text index | L | **absent, slice** (P1A-10) | | Listed as site-local, but no table is described. A `tsvector` column on `Chunk` would put a site-local, provider-only column on a replicated table, against "Storage mapping"; and entries exist only for the lexically active generation of a current source |

### Assistant

None of it is of this phase. The tables phase 0 holds stay as they are.

| Entity | Col. | State | Differences |
|---|---|---|---|
| Conversation | R | different | Missing: `LastModelProfileId`, `ReviewOptIn` |
| Message | R | different | Missing: `TokenUsage`, `Taint`. Extra: `AuthorId`, `IsRedacted`, `Citations`. `PromptSourceIds` is `PromptSources` |
| Citation | R | different | No table: a JSON list on `Message`. Missing: `Location`, `Score` |
| ProjectModelPolicy, ProjectModelPolicyEntry, ModelProfileAccess, ModelProfileAccessEntry | R | equal, *OriginHlc* | |
| ModelProfile | R | different | Missing: `ContextPerSlot`, `KvCacheType`, `Parameters`, `HasSystemRole`. Extra: `FieldHlcs`. `ModelFileHash` and `EndpointIdentity` are one `ModelIdentity` |
| InferenceHost, UsageRecord | L | absent, later | |

### Platform

| Entity | Col. | State | Differences | Silence or contradiction |
|---|---|---|---|---|
| Site | R | different | Missing: `PublicAddress`. Extra: `FieldHlcs`, `UpdatedHlc`, *OriginHlc* | |
| SiteCounter | L | **different, needed by the slice** | Missing: `NextIndexSequence` (P1A-10), `WebInstanceId` (P1A-12). Extra: `LastStampedHlc`. Names: `LastHlcBoot`, `AcceptedBoot`, `CorroboratedBoot` for `...BootId` | |
| ReplicationPeer | L | different | Missing: `ReplicationUrl`, `IssuerAndSubject`, `PinnedThumbprints` (phase 3). Extra: `RegisteredAt`, `FencedAsDeregistered`, `LastReportedMinimumRuleVersion`, `LastReportedIncarnations` | |
| ReplicationCursor | L | equal | | |
| BufferedChange | L | different | Extra: the change's coordinates | |
| Change | C | different | Extra: `RevisionGraph`, `PurgedRevision`. Keyed by `Id`, unique on its coordinates | |
| Job | L | **absent, slice** (P1A-6) | | Only `Queued` and `Running` are named; no error, times, limit of attempts, priority or principal, though the pipeline speaks of a bulk class and of turns between principals |
| BlobPin | L | **absent, slice** (P1A-5, P1A-14) | | No key; `Owner` is one of four kinds with no field for the kind |
| Receipt | L | different, names only | `Kind`, `Key` for `RecordKind`, `RecordKey` | [Gate 0](reviews/gate-0.md) gives this package "the audit class on the receipt"; DM has no such field |
| RowRemoval | L | equal | One more cause value, `Other` | |
| AuditEvent | R | equal | | |
| PurgedEntity | R | equal | The stub is flattened into columns | |
| GlobalSetting | R | equal, *OriginHlc* | The entity kind is `Setting` | |
| SiteSetting | L | absent, later | | Every setting DM names for it is of phase 2 |
| BackupRecord | L | **absent, slice** (P1A-5 for the barrier, P1A-14) | | The values of `Step`; when an abandoned barrier lapses |
| SiteState | L | different | Missing: `LastReportedIncarnationsWithoutPeerRow`, may be null (*1A, by decision 122*). Extra: `PrunedHistoryPeer`, `OlderPeerAnswered`, `PartedStreams`, `FencedAsDeregisteredWithoutPeerRow`, `LastAnsweredDeregisteredWithoutPeerRow`, `ProjectionRuleVersion` | Nothing records which break-glass passwords are still to be set after a restore, or that `--keep-site-credentials` was given (P1A-14) |
| ChangeLogStart | L | **absent, slice** (*1A, by decision 122*) | Keyed by `OriginSiteId` and `OriginIncarnation`; `Sequence`; `ChangeId`, empty only where the seed named no change there | |

Four site-local tables of phase 0 are not in DM: `BufferedDependency`, `PendingIncarnations`,
`RejectedChange`, `DueEmbedding`.

## 2. How phase 0 writes

**The path.** A method of `SiteService` builds a `LocalWrite<T>` (`Sites/Writes.*.cs`) and gives it to
`ISequenceAllocator.Run`. In **one database transaction** of the allocator's own context
(`Persistence/RowLockSequenceAllocator.cs:28`):

1. `Prepare` (nothing in the product uses it), then `CounterExclusion.Take`, an update of the
   `SiteCounter` row, which holds the exclusion until the end (T-1);
2. `LocalWrite.UnderExclusion` (`Sites/LocalWrite.cs`): the site's refusals, the clock guard and the
   HLC, the purge check (X-2), the handler's `Validate`, then its `Write`;
3. for each operation, `StampedWriter.Record`, `RecordPurge` or `Audit`. All end in `StampedWriter.Log`
   (`Sites/StampedWriter.cs:225`), which **adds the change and then applies it through the same
   `ChangeRule` a receiver uses**. A handler builds no replicated row;
4. the projections are updated, the counter is stored, the fences are checked, and it commits.

So a change without its row, or a row without its change, cannot be committed from this path.

**The handlers.**

| File | Handlers |
|---|---|
| `Writes.Access.cs` | CreatePrincipal, UpdatePrincipal, SetCredential, SetMember, WriteAuditEvent, SetGlobalSetting, RegisterPeer, EnablePeer, ClockAcceptance |
| `Writes.Portal.cs` and its neighbours | CreateProject, UpdateProject, CreatePage, UpdatePage, Move, AddRevision (pages and documents), CreateDocument, UpdateDocument, AddAttachment, CreateLabel, Delete, Restore |
| Derived | CreateChunkingConfiguration, CreateEmbeddingSpace, SetEmbeddingRole, PublishGeneration, PublishEmbeddings |
| Assistant | CreateModelProfile, UpdateModelProfile, SetProjectPolicy, SetProfileAccess, CreateConversation, AddMessage, DeleteConversation, ConversationRequest, DismissConversationFlag |
| Purge and retention | Purge, Expunge (check, purges, audit), RetentionPurge, DeregisterPeer |
| Through `StampedWriter`, not `LocalWrite` | Initialise (`SiteService.Initialise.cs:64`), AcceptSkew (`.Skew.cs:85`), three steps of a restore (`.Restore.cs:407`, `1104`, `1158`) |

None exists for a blob, a job, a session, login state, a pin, a backup or the index feed.
`CreateDocument`, `AddRevision` and `AddAttachment` take the file's **content as a string** and hash it
themselves, and the media type is guessed from the file name; an upload needs hash, size and type.

**Writes to a replicated table without a change logged beside them.** Goal 4 as written is not true of
these, and each is asked for by a rule:

| # | Where | What | Rule |
|---|---|---|---|
| 1 | `Apply/Receiver.cs:127` and the rules | A received change; it is logged, but by the receiver and not through `StampedWriter` | D-1 on |
| 2 | `Sites/SiteService.Seed.cs:173` | The rows of a seed | I-9 |
| 3 | `Sites/IncarnationMerge.cs:52`, `123` | Incarnation facts merged into a `Site` row from a handshake | I-3, I-5 |
| 4 | `Sites/SiteService.Derived.cs:266` | Chunks obtained from a peer | G-8 |
| 5 | `Sites/SiteService.Derived.cs:314`, `372` | Chunks and vectors collected | G-5, G-6, K-3 |
| 6 | `Sites/SiteService.Retention.cs:306` | Activity audit events past their period | K-3 |
| 7 | `Projections/IncrementalProjection.cs`, `Reprojection.cs` | Projected columns | P-1, P-9 |

A purge also removes and redacts rows of *other* entities, under the purge's own change (X-5, X-7).

**What holds the path together today.** `SiteDataAccess` is the only class that touches the replicated
sets, and bulk writes and raw SQL are caught by `tests/Alexandria.Core.Tests/Architecture`. But
`ISiteWriter.Add`, `Replace`, `Remove` and `ISequenceAllocator.Run` are public: **a new caller that
writes a row with no change would compile and pass every architecture test**. Direct callers today are
`ApplyContext`, `Receiver`, `StampedWriter`, `SiteService.Seed` and `SiteService.Retention`.

The web and command-line programs are empty shells: nothing composes a store in production yet.

## 3. SQLite today

The set-up is `UseSqlite(settings.ConnectionString)` and nothing else
(`Persistence/SiteDatabaseProviders.cs:122`).

| "SQLite specifics" | Today | Where |
|---|---|---|
| Journal mode checked at each open, set where missing | **No.** The EF provider sets it when it creates a file, and one test holds it to that. Nothing looks at an existing file; decision 87 gives the check to this package | `tests/Alexandria.Infrastructure.Tests/SqliteJournalModeTests.cs` |
| A busy timeout | **None of the product's.** Only the driver's command timeout applies, with whatever the connection string says. Tests set 300 s | `tests/Alexandria.Infrastructure.Tests/StoreDatabase.cs:45` |
| One in-process writer queue | **No, by default.** Each write opens its own connection and competes for the file's lock, which has no order. The remark at `SiteDatabaseProviders.cs:51-53` speaks of a queue that does not exist. `SingleCommitterSequenceAllocator` is a queue, but is recorded as not yet fit to be chosen (no time limit on a transaction, no limit on the queue) | `RowLockSequenceAllocator.cs:37` |
| Write transactions opened immediately | **Yes, by the driver's behaviour**, for both mechanisms. No test asserts it | `RowLockSequenceAllocator.cs:37`, `SingleCommitterSequenceAllocator.cs:240` |
| (Gate 0) reads that do not take the write lock | **No, as read from the code.** A consistent read also opens a transaction that is not deferred, so a seed export or an answer to a peer holds off every writer while it reads | `EfSiteStore.cs:63` |
| A file or in memory | The harness runs shared-cache databases **in memory**, where there is no write-ahead log; a few infrastructure tests use a file | `tests/Alexandria.Simulation/Hosting/SqliteMemoryDatabaseProvider.cs` |
| Secure delete on each connection; the full-text index's own option; a truncating checkpoint after a purge (DM, "Sizing assumptions"; ADR-0019) | **Absent. The brief does not mention them** | no match in `src` |
| `synchronous=FULL` on each connection (DM, "SQLite specifics"; *1A, by decision 122*) | **Not set.** The driver's build has it as its default, which nothing holds | no match in `src` |

On PostgreSQL the same decision asks for two things that are absent too (*1A, by decision 122*):
`synchronous_commit` on as a startup parameter of every connection, beside the timeouts, and a check at the
start that the server does not run with `fsync` off.

Two things follow. A pragma needs raw SQL or a hand-built command, which the architecture test reports;
its exceptions file is under `Architecture`, which the engineer may not edit. And a queue in one process
does not order the command-line tool's writes against the web process's: between processes only the busy
timeout does.

## 4. Migrations

- **None exist**: no migration, no snapshot, no tool manifest.
- **The schema is made by** `EfSiteStore.CreateSchema`, which calls `EnsureCreatedAsync`
  (`Persistence/EfSiteStore.cs:46`). It writes no migrations history, so a database made so cannot be
  migrated afterwards. The counter-load tool runs the model's create script instead.
- **Referenced**: `Microsoft.EntityFrameworkCore.Sqlite` 11.0.0 and
  `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0, which bring `Microsoft.EntityFrameworkCore.Relational`.
  `Microsoft.EntityFrameworkCore.Design` and the `dotnet-ef` tool are **not referenced**.

| Way | With what is referenced? | Notes |
|---|---|---|
| **Generated** by `dotnet ef migrations add` | **No.** Needs the package `Microsoft.EntityFrameworkCore.Design` (private to the build, not shipped) and the tool `dotnet-ef`, both 11.0.0 | The C# generators are in that package. DM says migrations "are generated per provider" |
| **Written by hand**, a `Migration` and a `ModelSnapshot` for each provider | **Yes, by the types**: `Migration`, `MigrationBuilder`, `ModelSnapshot`, `IMigrator`, `IMigrationsModelDiffer`, `HasPendingModelChanges` and `Migrate` are all in Relational 11.0.0 (read from its documentation file) | 43 tables today and about ten more, twice, with a literal snapshot of each. Long, and easy to get wrong |
| **A checked-in script**: the provider's own create script for the model, run by one small baseline `Migration` for each provider | **Yes, by the types** (`GenerateCreateScript` is in Relational) | Suits "one baseline, builds disposable". Completeness is one comparison: the script the model gives now equals the one checked in. Later versions need real migrations |

Points that hold for each way:

- Two sets for one `SiteDbContext` must be kept apart: an assembly for each provider, a context type for
  each, or a filter of our own. The first is the usual one and means two new projects.
- A snapshot that calls the model's own configuration is never behind it, so `HasPendingModelChanges`
  would prove nothing. The snapshot must be literal, or the comparison must be with the database.
- `Migrate` on SQLite takes a lock kept as a table (`__EFMigrationsLock`); what a crash leaves behind has
  to be looked at.

**What must be run to be sure**, in a throwaway project against the referenced packages alone: compile
one baseline migration for each provider; `Migrate` on an empty SQLite file and an empty PostgreSQL
database; run it again and see no change; compare each schema with that of `EnsureCreated`; see
`HasPendingModelChanges` false, then true after a column is added to the model; and see what `Migrate`
does where there is no snapshot.

## 5. Questions for the lead

**Where the slice ends.** Proposed as in: `Session`, `LocalLoginState`, `Blob`, `BlobPin`, `Job`,
`BackupRecord`, `IngestionState`, `IndexChange` with a cursor, the two fields of `SiteCounter`, the three
of `Chunk`, the audit class of `Receipt`. Each has a package of section 9 that cannot work without it.
Proposed as out: directory groups, tokens, rendered artefacts, `UserProfile`, `SiteSetting`, everything
of the assistant, inference hosts, usage, and the peer's address and certificates. No package of the
slice names them.

1. **Sessions.** What is the row: its key, its fields, its idle and absolute lifetimes, what the cookie
   carries, whether the identifier is stored hashed, and whether revocation is of a session, a principal
   or the site? What do a disabled account and a changed password do to open sessions? The documents
   require a row and describe none.
2. **The name a local user signs in with.** No document gives a field. Is it a new field of `Principal`
   or of `LocalCredential`, or the display name? It is replicated, so what happens when two sites create
   the same name while apart? No rule covers that.
3. **`Chunk`.** Are `Heading`, `Location` and `TokenCount` added now, with the payload of a generation
   and the encoding of the output hash changed to cover locations? Do heading and token count enter the
   hash? This changes a payload and a hash phase 0 proved, so the reference model changes with it.
4. **The index feed.** What kind does `TargetId` have, what prunes the feed, and where is a serving
   process's durable cursor kept?
5. **Who writes the feed?** Existing handlers and the receiver must emit events (publication, delete,
   restore, move, purge, visibility, current revision). Is that wiring this package's or P1A-10's? I
   propose the table and the allocation of its sequence here, and the events in P1A-10.
6. **The full-text index.** Is it in this package's migrations or P1A-10's? On PostgreSQL, a column of
   `Chunk` or a site-local table of its own? I propose a table of its own, in P1A-10, by exception to
   "one owner", since it is provider-specific on both sides.
7. **Goal 4.** As written it is false of the seven kinds of write in section 2. May the architecture test
   name them as the permitted ones, and fail on any other caller?
8. **The writer queue on SQLite.** A gate in front of the row lock, for SQLite only, or the single
   committer, whose open conditions would then have to be met first? I propose the gate. How long may a
   write wait in it, and does a write that waits too long fail with the same retryable error as on
   PostgreSQL?
9. **Two processes on one SQLite file.** The command-line tool writes beside the web process. Is the busy
   timeout enough between them? What value should it have?
10. **Pragmas and the architecture test.** The journal mode, the busy timeout and secure delete need raw
    SQL, which the test reports. Who adds the exceptions to its file?
11. **Secure delete, the full-text index's own option, and the truncating checkpoint after a purge.** DM
    and ADR-0019 require them and the brief does not mention them. Are they this package's? I propose
    secure delete here, since it belongs to opening a connection, and the checkpoint with the purge.
12. **Consistent reads on SQLite.** Gate 0 asks that they do not take the write lock; the brief omits it.
    Confirm it is in. In the in-memory harness there is no write-ahead log, so there a deferred read can
    meet a writer's table lock: may the change apply to files only?
13. **Migrations.** Ask the owner for the design package and the tool, or use a checked-in script with
    what is referenced? DM says "generated". I propose the script for the baseline, and the question to
    the owner before the first migration that follows a release.
14. **Where the migrations live.** Are two new projects acceptable? Does `CreateSchema` become a
    migration everywhere, the harness's in-memory databases included, or do the tests keep
    `EnsureCreated` with one test that the two are equal? The second keeps the suites' speed.
15. **`LocalLoginState`.** Is lockout of the slice, or of 1B as section 10 of the plan says? If of the slice, which
    fields and which row hold the rules for a source address?
16. **`Job`.** The values of `Status`; an error; created, started and finished times; a limit of attempts;
    a priority class; the principal a job is for. Which of these now?
17. **`BlobPin` and `BackupRecord`.** The pin's key and its kind of owner; the steps of a backup; when an
    abandoned backup's barrier lapses.
18. **`IngestionState`.** The kind of the source, the form of the state for each embedding space, how a
    quarantine and "stale after a restore" are recorded.
19. **`SiteState` for P1A-14.** Where are the break-glass passwords still to be set recorded, and that the
    operator kept the site's credentials?
20. **The audit class on the receipt.** Gate 0 gives it to this package and DM has no such field. Confirm,
    and for the other two kinds of receipt is it null?
21. **Small missing fields**: `DocumentVersion.Comment`, `PageRevision.Summary`, `Page.Slug`,
    `Attachment.UpdatedHlc`, the attachment's size, `Site.PublicAddress`, the group's SID. Which now? Each
    travels in a payload, so one added after a release has a cost (D-9). I propose the comment, the summary
    and the attachment's size now, and the rest with the package that uses them.
22. **Names and shapes that differ from DM** (`Receipt`, the boot columns of `SiteCounter`,
    `SiteEmbeddingSpaceState`, the joined references of `DerivationGeneration`, *OriginHlc*, the four
    tables DM does not name, and the extra fields of section 1). Do the columns or the document change? I
    propose the document: phase 0's proofs run on the columns.
23. **The password hash.** The code and the documents name different algorithms (section 1). The column
    holds either. Is it P1A-4's to settle?
24. **Uploads.** Are the handlers that take content as a string changed here to take a hash, size and
    media type, or by P1A-5? The race and the refusal in K-5 (a blob that is being swept) meet in the same
    transaction.
25. **The load tool.** Gate 0 wants the owner's run on the intended database host before this schema is
    fixed, if a host exists. Has that been answered?

**In the brief, wrong or not possible as written:** goal 4 (question 7); "sessions" and "the index feed"
are listed as tables of the data model, which has no session and no cursor (1, 4); the pragmas cannot be
added without an edit the engineer may not make (10); three items that gate 0 or DM give this package are
missing from it: the receipt's audit class, reads without the write lock, and secure delete (11, 12, 20).

## 6. Proposed specification tests for part A

| # | Asserted | Against |
|---|---|---|
| 1 | Each table of the slice is in the column the documents give it; no table is in neither | DM, "Replicated versus site-local tables" |
| 2 | Each table of the slice has the fields DM lists, apart from a named list of ruled differences | DM, "Entities" |
| 3 | Each table's key, and that the key is derived, a v7 or natural as stated; none is made by the database | N-1, N-2 |
| 4 | Each replicated table has the three origin columns; no site-local one is replicated by accident of a base type | N-3 |
| 5 | No foreign key in the model, nor in either migrated database | N-5 |
| 6 | No counter and no fact about one site on a replicated table | R-6, R-7 |
| 7 | `Blob` holds no count of references | K-5 |
| 8 | No provider-only column type in the core model | DM, "Storage mapping" |
| 9 | Each provider: a migrated empty database has the tables, columns, types, keys and indexes of the model | Brief, goal 2 |
| 10 | Each provider: the set is complete. Proof: a column added to the model and to no migration fails it | Brief, part A |
| 11 | Each provider: migrating a second time changes nothing | Brief, goal 2 |
| 12 | SQLite file: the mode is `wal` on a new file, on one made by `VACUUM INTO` once opened, and after opening again | DM, "SQLite specifics"; decision 87 |
| 13 | SQLite file: the busy timeout is in force on every connection, a pooled one included | DM, "SQLite specifics" |
| 14 | SQLite file: a write transaction holds the write lock before its first write | DM, "SQLite specifics" |
| 15 | SQLite file: two writers in one process both commit, one after the other, with a busy timeout shorter than the first one's work. Proof: fails with the queue removed | DM, "SQLite specifics" |
| 16 | SQLite file: a writer that is cancelled or fails in the queue does not hold up the next | T-1 |
| 17 | SQLite file: a consistent read does not hold off a writer, and sees one state throughout | Gate 0 (question 12) |
| 18 | SQLite file: secure delete is on for every connection | DM, "Sizing assumptions" (question 11) |
| 19 | Each handler of the slice: the row and its change are committed together, with the same coordinates and HLC | N-3, T-2 |
| 20 | Each handler: a failure before the commit leaves neither row nor change, and the counter where it was | T-1 |
| 21 | Creating a document writes two changes in one transaction, and the document's holds nothing of the version | X-9 |
| 22 | Each change declares the scope the rule gives its kind | X-9 |
| 23 | Architecture: only the named types write a replicated row. Proof: a planted caller is reported | Brief, goal 4 (question 7) |
| 24 | The index sequence is without gaps and in commit order; a rolled-back write leaves none | T-1; DM, `IndexChange` |
| 25 | A seed holds no row of any site-local table, sessions, login state, pins, jobs and blobs by name | DM; I-9 |
| 26 | A receipt of an audit event carries the event's class, on the local, the received and the seeded path | Gate 0 (question 20) |
| 27 | Two principals cannot hold one sign-in name at one site; what two sites do is for the ruling | Question 2 |
| 28 | Every connection of the store commits durably, on both providers, whatever the database's default; the check of `fsync` finds what the server says | DM, "Commits are durable" (*1A, by decision 122*) |
| 29 | A database with tables and no history of migrations is refused and left as it was; a site opened on one with no schema fails and makes none | Decision 123 |

Tests 2, 4, 17, 18, 23, 26 and 27 wait for a ruling. No test of a session's fields is proposed, since no
document gives them.

## What was not established

- Whether migrations work with the referenced packages alone: the types are there, and nothing was run.
- That a consistent read takes SQLite's write lock, and that both allocators begin immediately: read from
  the code and from the driver's documentation, not observed.
- What the writer queue costs on a file under the load target.
- What a deferred read does in the harness's shared-cache databases.
