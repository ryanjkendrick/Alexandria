# P1A-1: answers to the inventory's 25 questions

The questions are section 5 of [the inventory](P1A-1-inventory.md). Everything here was read, and
nothing was built or run.

## Rulings

2026-12-23, by the lead. **All 25 answers are accepted as proposed**, and so are the points under
"Found beside the questions". They are decisions 107 to 117 of [the log](decisions.md), and the
design documents say what is ruled here. Four points were put to the owner, who decided them on
2026-12-23 and took the recommendation in each: how long a person stays signed in (1), what the
second of two people with one sign-in name meets (2), the migration tool before the first release
(13), and the load tool (25). An adversarial review then found fifteen things wrong; the answers
below are corrected for them, and for the ten that the reviewer found in the corrections. "The
review", near the end, lists both. The order of the work is at the end, and what is left to later
packages after it.

Writing the documents changed five details, and the answers below carry them: a session's validity is
said to be outside the access cache, so `LocalCredential` does not join its invalidation set (1); the
version inside a location keeps its name, `LocationSchemeVersion` (3); the collector may give a backup
up only when its lease has run out too, the backup checks its record again before it is complete, and
K-2's list names K-5 (17).

**Marks.** *Stated*: a document says it. *Follows*: one step from what a document or the code says.
*New*: designed here; no document gives it.

**Short names.** *DM* data-model.md, *Rules* convergence-rules.md, *IP* identity-and-permissions.md,
*Sec* security.md, *BDR* backup-and-disaster-recovery.md, *DP* document-pipeline.md, *MSR*
multi-site-replication.md (all in `docs/architecture`); *Plan* implementation-plan.md; *Dec* the
decision log; *Gate* reviews/gate-0.md; *T n* test *n* of the inventory's section 6.

**What holds for several answers.**

- The rule version stays at 1 whatever is added (Dec 3).
- **D-9's cost begins at the first release, not at the end of this package.** Builds before it are
  disposable (Plan 7.4), and the bundle that would be released is a phase 1B track (Plan 10). A
  payload member added in phase 1B therefore costs a change of the engine and of the model, and no
  waiting change anywhere. "Now or never" is no argument for any field below. "Once and not three
  times through the model" is one.
- The column types are those the code has: identifiers 128 bits, times UTC, enumerations as text,
  maps and lists as JSON.
- Three payloads change, one of them with its hash: the generation's (question 3), the credential's
  (2), and those of a revision, a version and an attachment (21). Nothing else phase 0 proved moves.

---

## 1. Sessions

**Proposed answer.** A site-local table `Session`.

| Field | Type | |
|---|---|---|
| `Id` | UUID v7, the key | What audit events, logs and the administrator's list name. It opens nothing |
| `SecretHash` | SHA-256, unique | Of the 32 random bytes the cookie holds, made afresh at every sign-in |
| `PrincipalId` | identifier, indexed | |
| `Method` | enumeration | `LocalPassword` is the only value in the slice |
| `CreatedAt` | time | The absolute lifetime runs from it |
| `LastSeenAt` | time | The idle lifetime runs from it. Written at most once in five minutes, for an action of the person and not for the traffic of an open circuit; aside from the action, never waited for, its failure ignored |
| `AccountHlcs` | map of field name to HLC | What the registers `LocalCredential.PasswordHash`, `LocalCredential.IsEnabled` and `Principal.IsDisabled` held when the hash that was checked was read |

- **The cookie** holds the secret alone, inside the framework's protected ticket: no principal, role,
  group or time. The framework's session-store seam builds the ticket from the row, so no serialised
  ticket is stored and no package is needed.
- **A session is valid** when its row exists; both lifetimes have not run out; the credential is enabled
  and the principal not disabled; neither of its times lies in the future beyond the skew bound; and
  each register named in `AccountHlcs` still holds the HLC recorded there. **This is a predicate, read
  from the database at every action** (three reads by key) and never cached. Only the access set is
  cached.
- **At the sign-in** the HLCs are read together with the hash that is then checked, and the session is
  not made if a register no longer holds them when its row is written: checking a password takes long
  enough for it to be changed meanwhile.
- **Lifetimes:** 8 hours idle, 24 hours absolute; both configurable for each site.
- **Ending a session deletes its row.** It can be one session (sign-out), a principal's (an
  administrator, or the user for their other sessions) or the site's (a restore). The audit event is
  the record. Expired rows are deleted by a periodic pass and at the principal's next sign-in.
- **A changed password** ends every session of the account, the one that changed it included. In its own
  transaction the handler deletes that session's row and makes a new one, with a new `Id`, a new secret,
  the new `AccountHlcs` and the old `CreatedAt`. A cookie copied before the change then opens nothing,
  and neither does an open circuit or another tab, which know their session by its row and not by the
  secret. The change is made by a request that can set the cookie. **A disabled account** loses all of
  them, also if it is enabled again before the next action. Both hold for a change that arrives by
  replication, since the predicate reads the registers and waits for no event.
- **`MustChangePassword`** on a valid session allows one action, changing the password.
- **A seed** carries none. **A backup** carries the rows; **a restore** deletes them all in step 1,
  with `--keep-site-credentials` or without: it costs each person one sign-in.
- **At sign-in** an unknown name, a wrong password, a disabled account and a blocked one get one
  answer and one amount of work: an unknown name, or an account with an empty hash, is checked against a
  fixed hash of the current cost, and an empty hash verifies nothing. The limit: a hash made at another
  cost takes another time, until that password is next set.
  The audit event of a failure names the principal if there is one, and otherwise only that the name
  was unknown. It never holds what was typed, since people type passwords into the name box.

| Threat | What answers it |
|---|---|
| Someone holds a backup, which has the table **and** the key ring, and the ring's certificate key | The secret is not in the table, only its hash |
| A leaked password is changed at the other site while an intruder is signed in here | `AccountHlcs` |
| An account is disabled and enabled again between two actions | `AccountHlcs` holds the HLCs, not the values |
| The console changes a password while the web process runs, whose memory it cannot reach | The predicate is not cached |
| A cookie was copied, and the owner of the account changes the password | The session is deleted and a new one made |
| The password is changed while a sign-in checks the old one | The HLCs are those read with the hash |
| A session identifier is planted before sign-in | The secret is made at sign-in; one that is presented is never adopted |
| Names are found out by trying them | One answer and one amount of work |

**From.** *Stated*: site-local, cookie authentication, sliding expiry, revocation on the server (IP
"Identity providers"; Sec "Authentication and sessions"); reset by a restore, with the flag (BDR step
1; DM "Replicated versus site-local tables"); evaluation at each action (IP "Resolution"). *Follows*:
no event is relied on, as G-5 argues for vectors; the registers and their HLCs (R-1, R-2). *New*: the
table, `AccountHlcs`, the hash, the two figures (24 hours is the only comparable one, IP "Directory
availability"), what an audit event of a failure holds.

**Alternatives.** (a) The whole ticket in the cookie: no table, and no revocation, against Sec. (b)
Deleting sessions in the handlers that change an account: no `AccountHlcs`, but the receiver must do
it too, and a write by the console reaches no cache.

**Whose call.** *Lead*, but for the two lifetimes: *owner*, decided 2026-12-23 as proposed.

**What changes.** DM: a row `Session`, and its name in the site-local column. IP "Resolution":
a sentence that a session's validity is no part of the cache, and so needs no entry in its
invalidation set. Sec: a sentence for each of the
lifetimes, the predicate, and the audit of an unknown name. No rule, payload or hash. Unblocks T 2 and
T 25 for this table. New tests: the predicate over each register, with the change made here and
received; a session with no action between a disable and an enable; no plain secret in any column.
**Left to P1A-4:** whether one can sign in at a site that refuses stamped writes (T-5, I-8, I-10),
where the audit event cannot be written. The table allows either.

---

## 2. The name a local user signs in with

**Proposed answer.** A register `SignInName` on `LocalCredential` (text, may be null, indexed and
**not** unique), with its own entry in `FieldHlcs`.

- **Form:** 1 to 64 ASCII letters, digits, `.`, `-` and `_`, stored in lower case; anything else is
  refused as invalid, and so is a name in the form of a UUID, so that a command can take a name or an
  identifier. `@` and `\` stay out, so that phase 1B can tell a directory name from a local
  one. Null: nobody can sign in to the account by a name.
- **A local write** of a name that another credential held here has, enabled or not, is refused as
  invalid. A write of the name the account already has writes no register: rewriting it would raise
  its HLC and could lose the name (C-149).
- **Two sites that give one name to two accounts while apart:** both rows stand. A new rule, **P-10**:
  *a sign-in name belongs to the local credential whose `SignInName` register holds it with the lowest
  HLC, ties by lowest principal identifier. It keeps the name while it is disabled. Another credential
  that holds the name cannot be signed in to by it, and is reported to administrators while it is
  enabled, with whether it is a break-glass one, until one of the two is renamed. It is computed when it
  is read and stored nowhere.*
- One account created at two sites is one row already (keyed by its principal, N-2), and its name
  converges as any register does (R-1).
- A seed and a backup carry it; a restore resets nothing of it.
- `alexandria account set-password <name>` resolves the name by this rule, prints the display name and
  the identifier, and accepts an identifier for an account that lost its name.
- `alexandria account set-name --id <principal-id> <name>`, console only, gives an account a name without
  an administrator. A restored site does not open, isolated or degraded, unless every enabled break-glass
  account has a name that belongs to it; one with no name does not pass.

**Why the lowest HLC.** It is an order both sites compute alike, and a write made after they have
exchanged cannot win it, so an account that has a name does not lose it to one made later in the
ordinary course. It is not proof of which account was first: a slow clock, or a rename away and back, can
give the name to the later one. The loser's sessions go on, since a name is not in `AccountHlcs`. **An
administrator does not always remain.** The holder of the name may be disabled, and the loser may be the
only administrator or the break-glass account; that is what the console command is for.

**From.** *Stated*: only that a name exists: "username and password form" (IP), `account set-password
<name>` (BDR). *Follows*: a register on the credential, since only a local account has one (R-2); the
order and the character set of P-3. *New*: the field, P-10, the refusal, null.

**Alternatives.** (a) The loser gets `name-2`, as P-3 does with project keys: nobody is shut out, but
it is a stored projection to build in the engine, the model and the fuzzer, and the person is not told
the new name. (b) A principal identifier derived from the name (N-2): no conflict at all, and two
people who share a name become **one account with the rights of both**. Not to be done.

**Whose call.** *Owner* for what the person whose account is second meets, decided 2026-12-23 as
proposed; the rest *lead*.

**What changes.** DM row `LocalCredential`. Rules: P-10, and a case, the next free number being
**C-149** (phase 1A): one name at two sites apart, in both orders of HLC and of delivery, then a rename
that frees it. **Payloads: `LocalCredential.Create` and `.Update` gain a member.** No hash. The
simulation contract's `SetCredential` and `CredentialView` gain an optional member, so no frozen test
changes; the reference model gains one register that merges as its neighbours do. Unblocks T 27, which
becomes: one site refuses; two sites agree on the holder.

---

## 3. `Chunk`, the generation's payload and the output hash

**Proposed answer.** Now, all of it. **This changes a payload, a hash and a message phase 0 proved.**

| Field of `Chunk` | Type | In the output hash |
|---|---|---|
| `Text` | text | yes |
| `Heading` | list of text, the outermost heading first; empty where there is none | **yes** |
| `Location` | one JSON value: `LocationSchemeVersion` (integer); `Start` and `End`, each a `Page` (integer from 1, null where the format has none), a `Block` (text) and an `Offset` (integer) | **yes** |
| `TokenCount` | integer | no |

- **Start and end**, because a chunk is made of several blocks (DP stage 4), and DM's one block
  identifier cannot say where it stops. Offsets count UTF-16 code units of the block's extracted text,
  which the extractor and the browser both use, and never fall inside a surrogate pair; the end is
  exclusive.
- **Block identifiers** for the slice's three formats are location scheme 1, in the pipeline document: a
  plain text's paragraphs by ordinal; a Markdown block by the ordinals of its headings and its own, as
  `2.1/4`; a PDF's text items by ordinal on the page. A block is a leaf and never a container, also when
  it is empty. What makes a PDF's text item is the one part P1A-9 completes. None holds a word of the
  source, because a citation keeps its location when its source is purged.
- **The hash covers whatever a chunk holds that its generation's identifier does not already fix.** A
  heading comes from the extractor as the text does, and may differ between platforms as the text may.
  Left out, two sites could hold different headings under one hash, and G-3 and G-8 would see nothing.
  A token count is fixed by the text and the configuration, which is in the identifier (G-1, G-2).
- **Encoding:** for each chunk in ordinal order, the ordinal; the text; the number of headings and each
  of them; the scheme version; page (0 for none), block and offset of the start, then of the end.
  Integers are 32 bits big-endian, and a text is strict UTF-8 after its length in bytes, as today. An
  empty list stays zero bytes, so `EmptyOutputHash` and all of G-5 stand. The data model holds this, at
  `DerivationGeneration`.

**What moves.**

| | |
|---|---|
| Payload | `GenerationPayload.Chunks`: a list of texts becomes a list of chunks with the four fields. A payload whose hash does not match its chunks is still refused where it is today (`DerivedRules.cs:88`) |
| Hash | `GenerationOutput.Of`, by the encoding above |
| Message | `ServedChunkSet.Chunks` (G-8), the same list |
| Rows | `Chunk`: three columns, each with its role declared for the schema checks. A seed carries rows and follows of itself |
| Not moved | Every derived identifier (G-1, N-2), `OutputHash` as a column, the embedding set, D-4, P-8, G-5, G-6, what is purged |
| Rules | No meaning changes. G-3's heading says "one text"; a clause says that the hash covers texts, headings and locations |
| Cases | None added. C-072 and the other cases of G-3 and G-8 keep their outcomes |
| Contract, model, frozen tests | `PublishGeneration.Chunks` stays a list of texts. **One shared function** turns a text into a chunk (no heading, scheme 0, the text's length as the end, count 0), and the product's adapter and the model both use it. Then no frozen test changes: none that I could read holds a literal hash but that of the empty output. **Whether the model hashes through `Alexandria.Core` or by itself I did not read; the modeller must say** |

**From.** *Stated*: the fields (DM `Chunk`); the hash of texts and locations (DM
`DerivationGeneration`; DP "Derivation generations"); the heading trail (DP stage 4). *Follows*: the
heading in the hash (G-3, G-8). *New*: start and end, the encoding, the unit of an offset, that the
count stays out.

**Alternatives.** (a) The fields now and the hash over texts only: phase 0's hash stands, against two
documents, and a location that differs between platforms is never seen. (b) All of it with P1A-9: one
fewer change here, but the engine's payload then changes inside a feature package.

**Whose call.** *Lead*.

**What changes.** DM `Chunk` (shape of `Location`, `Heading` a list) and `DerivationGeneration`; DP one
sentence; the clause in G-3. Tests: T 2 for `Chunk`; a new one that a chunk differing in heading or in
location alone gives another hash, and that the empty hash is unchanged. **To be run**: the
replication suite, the model's comparison and one survey of known seeds, before and after.

---

## 4. The index feed

**Proposed answer.** `IndexChange`: `Sequence` (the key, natural), `Kind` (DM's list), `Target` (kind
and identifier as one reference, as everywhere else), `CreatedAt`. `SiteCounter` gains
`NextIndexSequence`, which starts at 1, as the change sequence does.

| Kind | Its target |
|---|---|
| `GenerationPublished` | the generation |
| `CurrentChanged` | the page or document |
| `SourceMoved`, `SourceDeleted`, `SourceUndeleted` | the page, document or attachment |
| `SourcePurged` | the revision, version or attachment |
| `ProjectDeleted`, `ProjectUndeleted`, `VisibilityChanged` | the project |

The embedding and space kinds are phase 2's, with a space column if they need one.

**The cursor** is a site-local table `IndexCursor`: `Consumer` (text, the key; `web` is the only one),
`Sequence` (consumed through), `UpdatedAt`. **Pruning:** an event at or below the lowest cursor is
deleted, by the consumer, in the transaction that moves its cursor or a later one. A consumer with no
cursor reads the rows and the counter's last index sequence in one consistent read and starts from
there, so it never needs a pruned event. **A restore** deletes the feed and the cursors in step 1 and
leaves the counter alone. A seed carries neither.

**From.** *Stated*: the kinds, the shared lock, a durable cursor in each serving process, snapshot then
replay (DM `IndexChange`, "Index ownership"); index rows are stale after a restore (BDR step 1).
*Follows*: the target as a reference; one consumer (ADR-0001). *New*: the table, pruning, the start
without a cursor.

**Alternatives.** (a) The cursor as a column of `SiteCounter`: no table, and a consumer's position on
the row every writer locks. (b) Pruning by age: simpler to say, and a consumer behind by more than that
age must rebuild.

**Whose call.** *Lead*.

**What changes.** DM: the two rows, a sentence on pruning in "Index ownership", `IndexCursor` in the
site-local column. No rule. Unblocks T 2 and T 24.

---

## 5. Who writes the feed

**Proposed answer.** As the engineer proposes: the table, the counter's field and one method that
appends an event under the counter are P1A-1's; the events are P1A-10's. With one condition: **they are
emitted at one place**, where the projections of a transaction are stored (local write and receiver
alike), from what the projections changed, and not in each handler. That place is in the engine, so a
Convergence reviewer reads that part of P1A-10.

**From.** *Stated*: P1A-10 owns "the commit-ordered index feed" (Plan 9); the event is in the same
transaction as the data (DM). *Follows*: every kind but `GenerationPublished` and `SourcePurged` is a
change of a projection (P-4 to P-7) or of a project's register. *New*: the one place.

**Alternatives.** The events here: one owner for the engine's writes, but no consumer yet to show an
event missing.

**Whose call.** *Lead*. **What changes.** The brief of P1A-10, when it is written. T 24 appends through
the method; a test for each event is P1A-10's.

---

## 6. The full-text index

**Proposed answer.** P1A-10's, in tables of its own on both providers, never a column of `Chunk`. On
PostgreSQL a table `FullTextEntry` (`ChunkId` the key, `GenerationId`, the `tsvector` with its GIN
index); on SQLite the FTS5 table and what maps its rows to chunks. A row exists only for a chunk of the
lexically active generation of a current, live source (G-6). They are created by a second, provider's
own script in the baseline (question 13), and P1A-1 leaves the place for it. A backup leaves the
contents out where the tool can, and a restore rebuilds them.

**From.** *Stated*: site-local derived data (DM); behind `IFullTextIndex`, with no provider's types in
the core model (DM "Storage mapping"); entries for active generations only (G-6). *Follows*: not on
`Chunk`, which replicates and keeps rows the index must not have.

**Alternatives.** (a) The column DM names, null where not indexed: no join, and a site-local,
one-provider column on a replicated table. (b) Here: one owner, written by whoever has not read the
search package.

**Whose call.** *Lead*. **What changes.** DM's row "Full-text index" (it says a column on `Chunk`). T 1
names it; T 9 leaves out what the second script creates.

---

## 7. Goal 4 and the eight other kinds of write

**Proposed answer.** Yes. Goal 4 becomes: *a **local** write to a replicated table and its change commit
in one transaction, through `StampedWriter`. The eight other writers are named, each with its rule, and
nothing else writes a replicated table.* The architecture test reads the compiled assemblies and lists
the permitted callers of `ISiteWriter.Add`, `Replace` and `Remove`, of the projections' `Store`, and of
`ISequenceAllocator.Run`, **by type and member**: `SiteService` is one type in many files, so a list by
type would let all of it through. It lists the callers of `ApplyContext.Add`, `Replace`, `Remove` and
`RemoveDerived` and of `StampedWriter.Context` as well, so that a handler that writes through the
context, and logs nothing, is seen.

The inventory has seven. The eighth is a site's own derivation of a generation whose row it already holds
(G-8, `PublishGenerationWrite`): it stores the chunk rows and logs no change.

**From.** *Follows*: the rules the inventory cites (D-1, I-9, I-3 with I-5, G-8, G-5 and G-6 with
K-3, K-3 (b), P-1 with P-9); exceptions by type and member (Dec 13).

**Alternatives.** Splitting the port so that only the engine's assembly sees the writes: the compiler
would hold it, but the persistence implements the port from another assembly.

**Whose call.** *Lead*. **What changes.** The brief's goal 4. T 23, with its planted caller; T 19 and
T 20 are for local handlers only.

---

## 8. The writer queue on SQLite

**Proposed answer.** The gate: a queue in front of the row lock, in `EfSiteStore`, for SQLite only, one
for each store, and one store for each database in a process.

- **Strictly first come, first served.** The framework's semaphore promises no order, so the queue is
  our own.
- **The wait is bounded by `CounterLockTimeout`** (5 seconds), and a write that waits longer fails with
  `CounterUnavailableException`, as on PostgreSQL. So does one that finds the file locked by another
  process (question 9): **today the provider's own error comes through, as `IsLockTimeout` answers
  false for SQLite**.
- **While a backup holds the queue, the bound does not run**: BDR has writes queue behind it for tens
  of seconds and not fail. The holder says that it is one, when it takes the queue.
- A writer that is cancelled or fails leaves the queue at once. One that starts a second write from
  inside its own transaction is refused at once, as the single committer refuses it.
- Time comes from an injected source, as everywhere.

**From.** *Stated*: one in-process queue (DM, ADR-0003); behaviour under a backup (BDR "Pinning for a
backup"); five seconds and a retryable error (MSR "Sequence and HLC allocation"); the committer's open
conditions (`SiteDatabaseProviders.cs`). *New*: the order, the bound's pause.

**Alternatives.** (a) The single committer: group commits as well, and three open conditions to meet
first, on the mechanism gate 0 left undecided. (b) No bound: simpler, and a stuck writer stops the site
with no error.

**Whose call.** *Lead*. **What changes.** DM "SQLite specifics": the order, the bound, the pause. T 15
and T 16 stand; add the bound, its error, and the pause under a holder that says it is a backup. **To
be run**: the cost on a file under the load target (the brief already asks).

---

## 9. Two processes on one file

**Proposed answer.** Yes, the busy timeout is enough: every write transaction begins immediately, so a
wait happens only there, before anything is read. **5 seconds in the web process, 30 in the
command-line tool**, whose user would rather wait than be told to try again.

It is set as the driver's `Default Timeout`, not by the pragma: the driver's own documentation says
that value bounds the wait for a lock, in `BeginTransaction` too, and the driver never sets the pragma.
Set by the pragma alone, the driver would go on trying for its default of 30 seconds.

**A backup taken by the command-line tool** while the web process runs holds the file for longer than 5
seconds on a large database, and the web process's queue cannot see it. So a write that is refused the
file by another process, and finds a backup record at its barrier whose lease is live, goes on waiting;
otherwise it ends in the retryable error at the busy timeout. The mechanism is P1A-14's.

**From.** *Stated*: a busy timeout, immediate transactions for the tool too (DM); `busy_timeout` as the
limit (MSR). *New*: the two values, how they are set, the wait behind a backup.

**Alternatives.** The start-up lock of ADR-0001 for the tool too: no second writer ever, and no command
while the site runs.

**Whose call.** *Lead*. **What changes.** DM "SQLite specifics": the values. T 13 asserts the wait on a
pooled connection and not a pragma. **To be run**: that a wait of 5 seconds ends after 5 and not 30.

---

## 10. Pragmas and the architecture test

**Proposed answer.** The engineer adds the line to `bulk-write-exceptions.txt`, in the product's pull
request, and says so to the reviewer. **Decision 14 allows exactly that**; the brief's "edits nothing
under `Architecture`" gets the exception. One new type, `SqliteConnectionSetup`, holds every such
statement, and names no table: the journal mode when the store opens the file, secure delete and the
log's size limit on every connection, and the checkpoint (question 11). It is called by an interceptor
for the model's connections and directly by the backup tool. `WriterLimits` is the precedent. The busy
timeout needs no statement.

**From.** *Stated*: Dec 14. *Follows*: `WriterLimits`.

**Alternatives.** The test author adds the line beforehand: keeps the brief's words, and approves
statements nobody has written.

**Whose call.** *Lead*. **What changes.** One sentence of the brief.

---

## 11. Secure delete, the full-text option, the checkpoint

**Proposed answer.**

- **Secure delete: here**, on every connection. So is the **log's size limit of zero** (ADR-0019),
  which the inventory does not list.
- **The full-text index's own option: P1A-10**, which creates that table.
- **The truncating checkpoint after a purge: here.** Purge, expunge, retention and the receiver exist
  and call nothing, and no package of the slice is given them. After a transaction that applied a purge
  commits, the store runs the checkpoint outside any transaction. If a reader or another process blocks
  it, every process that holds the file open tries again once a minute while the log is not empty, and
  raises an alert after an hour, each try giving up at once where something stands in its way: an
  expunge from the command line ends before it could try again. One also runs when the store opens the
  file, once in each process and not for each connection, which covers a crash in between, so nothing
  has to be stored. The command reports whether its own succeeded. The purge does not wait for it and
  does not fail with it. On PostgreSQL and in memory it does nothing.

**From.** *Stated*: all three (DM "Sizing assumptions"; ADR-0019 "What is closed by configuration or by
rule", the retry included); the spike is due before this package's work (Plan 11). *New*: the
checkpoint at opening.

**Alternatives.** The checkpoint with the deletion track of phase 1B: less now, and the expunge that
P1A-16 shows leaves its text in the log file.

**Whose call.** *Lead*. **What changes.** The brief gains both. T 18 stands; add: after an expunge a
marker is in no byte of the database or log file. **To be run**: the spike.

---

## 12. Consistent reads on SQLite

**Proposed answer.** Confirmed, for files only. `ReadConsistent` opens a deferred transaction: under the
write-ahead log its first read fixes what it sees, and no writer waits. The driver offers it
(`BeginTransaction` with `deferred`), so no SQL is written. Where the connection string says memory or
a shared cache, today's immediate transaction stays, as there is no log to read beside.

**From.** *Stated*: Gate ("The counter's mechanism", "Time under the counter", the cut). *Follows*: the
exception, from the harness's provider.

**Alternatives.** Deferred everywhere: one path, and table locks in the harness that no product
database has.

**Whose call.** *Lead*. **What changes.** The brief gains it; DM "SQLite specifics", one sentence. T 17
stands. **To be run**: T 17 itself, on a file.

---

## 13. How the migrations are made

**Proposed answer.** The checked-in script for the baseline: for each provider the create script the
model gives, run by one small migration through `Migrate`, so that the history row exists and later
migrations can follow. A test compares the script the model gives now with the one checked in and, where
they differ, writes the new one beside its results for the engineer to check in. The warning about
pending changes is turned off, as this test replaces it. **Later versions need real, generated
migrations**; that needs a package and a tool, and the question goes to the owner before the first
release, not now.

**From.** *Stated*: migrations are generated for each provider (DM, ADR-0003), which a generated script
meets; one baseline at the first release (Plan 7.4); no new package without the owner (brief).

**Alternatives.** (a) The design package and tool now: the usual way, an approval, and generated files
rewritten at every schema change until the release. (b) By hand: no approval, 50 tables written twice.

**Whose call.** *Lead* for now; *owner* before the first release. The owner decided on 2026-12-23 that the
checked-in script, with no new package, holds until then, and that the tool and the package are asked for
again before it.

**What changes.** DM "Migrations": how the baseline is made. T 9 to T 11 stand; the proof of T 10 is a
column added to the model. **To be run first, in a throwaway project** (the inventory's list), above all
what `Migrate` does where there is no snapshot. If it cannot be made to run, that is the brief's stop.

---

## 14. Where the migrations live

**Proposed answer.** In `Alexandria.Infrastructure`, with **no new project**: two empty context types
derived from `SiteDbContext`, one for each provider, used by the migrator alone. The framework finds a
migration by the context type it names, so the sets stay apart. The tests keep `EnsureCreated` behind
`CreateSchema`; a second method, `Migrate`, is what the product calls, and an architecture test holds
that nothing in `src` calls `CreateSchema`. One test for each provider compares the two schemas.

**From.** *Follows*: the inventory's own list of ways; speed of the suites. *New*: the choice.

**Alternatives.** (a) Two projects: the usual way, two more of everything to build and to keep in the
layout. (b) `Migrate` in the harness too: one path, and a cost for each of thousands of databases.

**Whose call.** *Lead*. **What changes.** Nothing in the design. T 9 as "migrated equals created". **To
be run**: with question 13, that the framework separates the sets so.

---

## 15. `LocalLoginState`

**Proposed answer.** Lockout is phase 1B's, as Plan 10 says. The table is made now with DM's fields:
`PrincipalId` (the key), `FailedCount`, `LockedUntil`, `LastLoginAt`, `RequireReset`. The slice writes
the last two and reads `RequireReset`. **What is per source address waits**: it is site-local, so adding
a row for account and address later costs one baseline script. Until then the slice has no protection
against guessing but the cost of the hash. That is acceptable only because nothing is released before
1B; the record of P1A-4 says so.

**From.** *Stated*: DM's row; Plan 10 (Identity); the rules for addresses (Sec). *Follows*: site-local
rows are free to change (D-9 speaks of payloads).

**Alternatives.** The delay per account now: some protection in the demonstration, and a policy written
twice.

**Whose call.** *Lead*. **What changes.** Nothing in the design. T 2 for this table.

---

## 16. `Job`

**Proposed answer.** DM's fields, with `Id` a UUID v7, `Type` a text code, `Payload` JSON holding
identifiers only, `LeaseToken` an integer that only rises, and:

| | |
|---|---|
| `Status` | `Queued`, `Running`, `Succeeded`, `Failed`. A failure that may pass goes back to `Queued` with a later `RunAfterRunTime`; `Failed` is final. There is no "paused": the site's mode pauses all jobs |
| `Error` | a code from a fixed list, never a message or a text; null where none |
| `CreatedAt`, `FinishedAt` | times. When an attempt started is not kept: the lease says it |
| `LeaseExpiresRunTime` | in place of DM's `LeaseExpiresAt`: the lease is counted on the running time of K-2, as a backup's is (the review's finding 4, which the lead carried to this row). A lease written under a wall clock that was far ahead would otherwise hold its job until that date |
| `RunAfterRunTime` | in place of DM's `RunAfter`, for the same reason: a job put off under such a clock would otherwise wait until that date |

Not a column: **the limit of attempts**, a constant of each type in code. Not now: **the class and the
principal**, which only phase 2's queue reads. An index on status and `RunAfterRunTime`. A job is queued in the
transaction that makes its reason, so a version and its extraction are never apart. Finished jobs are
deleted after seven days. A purge does not look for jobs: one that meets it has finished (X-2). **A
restore** puts every `Running` job back to `Queued` with the next token; none runs before the site
opens. A seed carries none.

**From.** *Stated*: the fields, leasing, fencing (DM); identifiers only (Sec "Auditing"); jobs paused by
a restore (BDR step 1). *Follows*: the token after a restore. *New*: the two final states, the three
fields, seven days.

**Alternatives.** Class and principal now, always the same value: no later change, and two columns with
no reader to say whether they are right.

**Whose call.** *Lead*. **What changes.** DM row `Job`. T 2.

---

## 17. `Blob`, `BlobPin` and `BackupRecord`

**Proposed answer.**

**`BlobPin`**: key `OwnerKind` (`Backup`, `Prefetch`, `Upload`, `SeedExport`), `OwnerId` (128 bits) and
`BlobHash`, with an index on the hash; `ExpiresAt` and `ExpiresRunTime`. An upload's pin lives one hour,
a backup's 72 hours. A prefetch's lives one hour too, and a seed export's 14 days from the last fetch or
pull of the site that is seeded. **A restore** deletes all but those of a seed export, whose reader may
still be fetching, and of these the ones whose blob is absent; a seed carries none.

**`Blob`**: DM's fields, `CondemnedRunTime`, and `WithoutGrace` (set by an expunge, X-7, whether or not
a pin stands, and cleared with the condemnation). A backup's or a seed export's pin holds the blob and
clears neither; a new reference, or an upload's or a prefetch's pin, clears both.

**A pin has expired, and the grace period has passed, only when both clocks say so.** K-2's list of
decisions that remove data leaves blobs out. A wall clock that comes up three days fast after a reboot
would otherwise end every pin and every grace period at once, under an upload or a backup in progress.

**`BackupRecord`**: DM's fields, `StartedRunTime` and `LeaseExpiresRunTime`. The lease runs on the
running-time counter: by the time of day, one written while the clock was years ahead would stop backups
and sweeps for as long. It is longer than the five minutes a running process may be ahead of the stored
counter and the longest time without a renewal, together. `Manifest` is the SHA-256 of the manifest
file, null until it is written. `Step`:

| Step | Entered when | |
|---|---|---|
| `Barrier` | before the snapshot, in a transaction of its own | no sweep deletes anything while a record stands here |
| `Pinned` | in the transaction that writes the pins | the barrier is over |
| `Completed` | the manifest is written and verified; the pins go with it | |
| `Failed` | the backup gave up, or was given up | its pins are deleted |

**A barrier never ends by time alone.** It ends when a transaction writes `Pinned` or `Failed`. `Failed`
is written by the backup itself, by the next backup once the lease has run out, by the collector once
the lease has run out and 72 hours have passed on both clocks, or by a restore. The transaction that
writes the pins checks that the record still stands at `Barrier`, the one that writes `Completed` that
it stands at `Pinned`, and otherwise the backup gives up. So a backup that slept past its barrier cannot
publish pins for bytes that are gone, nor be recorded as complete. While a lease runs, a second backup
waits, for one lease at most, and is refused if the lease is renewed meanwhile. **A restore** marks
every unfinished record `Failed`, its own among them, since a dump always holds itself at `Barrier`.

**From.** *Stated*: the barrier, expiry "as its pins would", the next run marking a failure, 72 hours
(BDR "Garbage collection barrier"; K-5); the owners (DM). *Follows*: the key; `WithoutGrace` (X-7); the
check at `Pinned`, from the fencing of a job. *New*: both clocks, the lease, the four steps, that a
barrier is ended by a write, one hour.

**Alternatives.** (a) The wall clock alone: three columns fewer, and the loss described. (b) The
barrier as an expiry time: no write to end it, and the race of a backup that sleeps past it.

**Whose call.** *Lead*. **What changes.** DM's three rows; BDR: how a barrier ends, and the lease;
**K-5** (both clocks; a barrier ends by a write), and K-5's name in K-2's list. No payload, no hash, and no change for
the model, which has no collector. A case for a backup that sleeps past its barrier: the next free
number, **C-150**, phase 1A, with P1A-5 and P1A-14. T 2, T 3 and T 7 stand.

---

## 18. `IngestionState`

**Proposed answer.** Key `Source` (kind and identifier: a revision, a version or an attachment).

| Field | |
|---|---|
| `Extraction` | `Pending`; `Published`; `NotExtracted` (a type with no extractor); `Failed` (tried to the limit, may pass on another try); `Quarantined` (it broke a limit of the sandbox) |
| `ExtractorVersion` | the version that gave that outcome; a quarantined source is tried again only by a higher one |
| `LexicallyIndexed` | whether its full-text entries are here |
| `Error` | a code from a fixed list; null where none |
| `UpdatedAt` | |

**`Readable` and `Viewable` are not stored.** They are the presence of the `Blob` row, and for the
slice's three formats the same; in 1B, of the `RenderedArtifact` row. Stored, they could disagree with
what they repeat. **For each embedding space**: a table of its own in phase 2. **Stale after a
restore**: `LexicallyIndexed` is false on every row, and the entries are built again from the chunks,
which the backup holds; there is no other mark. A quarantine survives a restore. The rows go with their
source (X-5), and a seed carries none.

**From.** *Stated*: independent states (DM, DP); quarantine for a resource limit (DP stage 3); marked
stale (BDR step 1). *Follows*: the key, as in `GenerationStore`; removal (X-5). *New*: `Extraction`, its
version, what is not stored.

**Alternatives.** DM's booleans as written: no change to the document, and two of them kept true by hand.

**Whose call.** *Lead*. **What changes.** DM's row. T 2.

---

## 19. `SiteState` for the restore

**Proposed answer.** One new field, `KeepSiteCredentials` (true or false), written by the load beside
`Rejoin` and cleared when the restore ends. An interrupted restore needs it, and so does the audit event
of the reset, which is written only under the new incarnation.

**The break-glass passwords still to be set need no field.** Step 1 sets `RequireReset` on **every**
local account, the break-glass ones included. The site may not open isolated or degraded while an
enabled credential marked break-glass has it, or has no name that belongs to it (2). **The site is then
in maintenance, which refuses every write**, so I-9 now lets the console set a password or a name once
the incarnation is adopted, and nothing else that a person or a command writes, but for the override of
T-6 (C-151). The event of the reset is written in the adoption's transaction. At a site whose backup
holds the fence of a deregistered site both stay refused: it opens by a restore that rejoins, or, with
`--keep-site-credentials`, which requires no reset, read-only under its fence. Any local write that sets
a password clears it for that account, in the same transaction; reaching the high-water mark of a rejoin
clears it for all; a password that arrives by replication does not.

**From.** *Stated*: the reset, the refusal to open, when it is cleared (BDR step 1); what a load records
(DM `SiteState`). *Follows*: the field, from I-9. *New*: one mark for both kinds of account.

**Alternatives.** A list of principals on `SiteState`: explicit, and a second record of one fact.

**Whose call.** *Lead*. **What changes.** DM `SiteState` and `LocalLoginState`; BDR step 1, which now
excepts break-glass accounts from the mark. No rule; C-111 stands and is easier to show. T 2.

---

## 20. The audit class on the receipt

**Proposed answer.** Confirmed: `AuditClass` on `Receipt`, null for a delete record and a redacted
message, never null for an audit event. It is copied from the event wherever a receipt is written: a
local write, a received one, a seed's load. The index is on kind, class and `StoredAt`.

**From.** *Stated*: Gate ("Time under the counter", the cut). *Follows*: null for the others.

**Alternatives.** Leave it: retention goes on reading administrative events to skip them.

**Whose call.** *Lead*. **What changes.** DM row `Receipt`. Site-local: no payload. T 26 stands.

---

## 21. Small missing fields

| Field | Proposed | Why |
|---|---|---|
| `DocumentVersion.Comment` | now, may be null | The upload form of P1A-13 |
| `PageRevision.Summary` | now, may be null | The same payload change, and content that X-6 must remove |
| `Attachment.SizeBytes` | now, required | DM says the size travels on the referencing row, and this one lacks it |
| `Attachment.UpdatedHlc` | **never**; out of DM | It would repeat the higher of its two registers (P-7) |
| `Page.Slug` | **never**; out of DM | It decorates an address (ADR-0014) and is computed from the title. Stored, it is one more register |
| `Site.PublicAddress` | with the second site's tools | Nothing reads it in the slice |
| the group's SID | with the directory, 1B | Nothing writes it |

**From.** *Stated*: the fields (DM), ADR-0014, X-6. *Follows*: `UpdatedHlc`. *New*: dropping the slug.

**Alternatives.** Only the comment now: smaller, and the revision's payload opens again in 1B.

**Whose call.** *Lead*. **What changes.** **Payloads: revision, version and attachment gain a member.**
No hash. The two stub forms blank the new fields; X-6 lists the summary and not the comment, and gains
it. DM: two fields go, one comes. The contract need not show them, so the model and the frozen tests
stand. T 2; add that an expunged version's comment is nowhere in the database.

---

## 22. Names and shapes that differ

**Proposed answer.** The document changes, for all of them. In DM: `OriginHlc` once, under the principles
at its head; the joined references; the boot columns; the extra fields; the four tables it does not name.
A name nobody will read in a query is worth no change to what the proofs run on.

**From.** *Follows*: phase 0's evidence is of the columns as they are (Gate).

**Alternatives.** Rename the columns: DM stands, and the model description, seeds and tests move.

**Whose call.** *Lead*. **What changes.** DM only, before T 2 is written, which then needs no list of
exceptions.

---

## 23. The password hash

**Proposed answer.** P1A-4's. The column does not change: the value names its algorithm, cost and salt,
so two formats can stand side by side. Two things for that brief: the documents' 100,000 iterations with
SHA-512 cost a guesser less than the 600,000 with SHA-256 the code has, so **the documents' figure should
rise and not the code's fall**; and an **empty hash**, which the bootstrap writes, must never verify.

**From.** *Stated*: both algorithms (Sec; `Writes.Access.cs`); one value holds everything (DM).

**Alternatives.** Settle it here: one open point fewer, in a package with no reader of the column.

**Whose call.** *Lead*. **What changes.** Nothing now. No test.

---

## 24. Uploads by hash

**Proposed answer.** The **signature** changes here, the **check** in P1A-5.

- *Here:* `CreateDocument`, `AddRevision` for a document and `AddAttachment` take a hash, a size and a
  media type in place of a text, and guess nothing. The harness's adapter does the measuring that
  the handlers do now, and nobody guesses: where a write gives no media type it is
  `application/octet-stream` (decision 123).
- *P1A-5:* in the same transaction, under the counter, the handler requires the `Blob` row and that it is
  not being swept, clears its condemnation, and otherwise refuses with a reason of its own,
  `BlobMissing`; the endpoint stores the bytes again and retries. The adapter then writes a blob row
  before it creates.

**What phase 0 proved does not move**: `VersionPayload` and `AttachmentPayload` hold the hash and the type
already, and `BlobHashes` is on the envelope. No payload (beyond question 21), hash, rule or case
changes; no frozen test, as the contract goes on taking a text.

**From.** *Stated*: the race and the row lock (K-5; BDR "Garbage collection barrier", 4); hashing during
the upload (DP stage 1). *Follows*: the counter as that lock, since every write takes it (Dec 56). *New*:
the refusal's name, the split.

**Alternatives.** (a) All of it in P1A-5: this package is smaller, and the handlers' tests are written
twice. (b) All of it here: the check with no collector to race.

**Whose call.** *Lead*. **What changes.** Nothing in the design. T 19 to T 22 use the new signature.
C-018, C-086, C-113 and C-114 stay P1A-5's.

---

## 25. The load tool

**Proposed answer.** No answer is recorded in the repository, so the lead asks. **The package need not
wait.** Both mechanisms take the same one row of `SiteCounter`, so the choice moves no column; a real
server that missed the target would question the write budget, as the gate report says itself.

**From.** *Stated*: Gate ("The counter's mechanism"); Plan 7. *Follows*: no column depends on it
(`CounterExclusion.cs`, used by both).

**Alternatives.** Wait: certainty about the mechanism, for a schema that is the same either way.

**Whose call.** *Owner*, decided 2026-12-23: the tool is run when a database host exists, and the package
does not wait. **What changes.** Nothing.

---

## Found beside the questions

1. **Do the slice's site-local writes take the counter?** K-2 stores the running time with *every*
   transaction a site commits, the site-local ones included; ADR-0001 speaks of "site-local writes that
   take no counter". Proposed: the rule stands. Sessions, jobs, pins and cursors go through the
   allocator, take no sequence and no HLC, and are kept few (question 1's five minutes; a job renews its
   lease rarely). ADR-0001's sentence is corrected. The cost on PostgreSQL has to be measured. Two
   processes at one site have two readings of the running time, so a transaction takes the greater of
   its own and the counter's and never stores a lower one. `Stamp.Complete` and `SiteService.Stop` do
   not do that today; it is P1A-1's work. A process that reads a higher counter goes on from it, and
   each running process stores the counter at least every five minutes, so that the other is never far
   behind.
2. **`journal_size_limit`** is a third setting for each connection (ADR-0019), in neither the brief nor
   the inventory. It is in questions 10 and 11.
3. **The vectors' transport blob.** A comment in `Payloads.cs` gives it to phase 1A. No package of Plan
   9 has it, and nothing embeds before phase 2. Proposed: the comment is corrected.
4. **U+0000 in a text.** It is valid Unicode, SQLite stores it and PostgreSQL refuses it in a text, so a
   change that holds one is accepted at a site on SQLite and cannot be applied at a peer on PostgreSQL. For
   extracted text the pipeline document now replaces it. A page's text, a title, and every other text that
   a handler takes need a check of the same kind. That is older than this package, and the lead raises it
   as a defect.

## Where the slice ends

**In: tables**

| Table | Column | Needed by |
|---|---|---|
| `Session` | site-local | P1A-4, P1A-13, P1A-14 |
| `LocalLoginState` | site-local | P1A-4, P1A-14 |
| `Blob`, `BlobPin` | site-local | P1A-5, P1A-14 |
| `Job` | site-local | P1A-6, P1A-9 |
| `BackupRecord` | site-local | P1A-5 (the barrier), P1A-14 |
| `IngestionState` | site-local | P1A-9, P1A-13 |
| `IndexChange`, `IndexCursor` | site-local | P1A-10 |
| `ChangeLogStart` | site-local | 1A, by decision 122 |

**In: fields**

| Table | Fields | Needed by |
|---|---|---|
| `LocalCredential` | `SignInName` | P1A-4, P1A-13 |
| `Chunk` | `Heading`, `Location`, `TokenCount` | P1A-9, P1A-10, P1A-11 |
| `DocumentVersion` | `Comment` | P1A-13 |
| `PageRevision`, `Attachment` | `Summary`; `SizeBytes` | none; with the same change of payloads (question 21) |
| `SiteCounter` | `NextIndexSequence`; `WebInstanceId` (identifier, may be null) | P1A-10; P1A-12 |
| `SiteState` | `KeepSiteCredentials` | P1A-14 |
| `SiteState` | `LastReportedIncarnationsWithoutPeerRow` (may be null) | 1A, by decision 122 |
| `SiteState` | `MarkGivenBy` (may be null) | 1A, by decision 146 |
| `SiteState` | `PeerReportedUnknown` | 1A, by decision 154 |
| `ReplicationPeer` | `LastReportedIncarnations` names who gave the report | 1A, by decision 165 |
| `Receipt` | `AuditClass` | none; the gate gave it here |

**In: behaviour.** The three parts of an SQLite file's opening, the queue, deferred consistent reads, the
checkpoint after a purge, the migrations, the handlers by hash. And, 1A by decision 122, commits that are
durable: `synchronous=FULL` on every connection to SQLite, `synchronous_commit` on as a startup parameter
of every connection to PostgreSQL, and the check of the server's `fsync` at the start.

**Out.** The full-text index (P1A-10, by exception to "one owner"); everything about a source address,
`GroupMembership`, `UserProfile`, `PersonalAccessToken`, `SiteSetting`, `RenderedArtifact`, the group's SID
(1B); every missing field of the assistant, of `Embedding` and of `EmbeddingSpace`, `InferenceHost`,
`UsageRecord`, a job's class and principal, ingestion by space (phase 2); `Site.PublicAddress` and a peer's
address and certificates (with the second site). Out of the document altogether: `Page.Slug`,
`Attachment.UpdatedHlc`, and `Readable` and `Viewable` as columns.

## Questions for the owner

The owner decided all four on 2026-12-23, and took the recommendation in each.

1. **How long may a person stay signed in?** Until 8 hours without use, and never more than 24 hours. Both
   can be changed at each site.
2. **Two sites, out of contact, each create an account with the same sign-in name for two different
   people. When the link returns, what should the second person meet?** The account that holds the name
   under P-10 keeps it. The other cannot be signed in to by it until it is renamed, and administrators see
   that it is waiting.
3. **May the project use Microsoft's own tool and build package for generating database upgrades**
   (`dotnet-ef` and `Microsoft.EntityFrameworkCore.Design`, both MIT, used in development and never
   shipped)? Until the first release the baseline is the checked-in script, with no new package. The use of
   the two is asked again before the first release.
4. **Is there a machine yet that will run the PostgreSQL database, and can the counter load tool be run on
   it?** It is run when a database host exists, and this package does not wait for it.

The owner asked in turn whether two local accounts made for one person can be joined. That is not
designed: a directory account cannot be made twice, since its identifier is derived, and a local account's
is generated. See "Not in the slice" below.

## The review

2026-12-23. An adversarial reviewer at the highest effort read the changes to the design documents before
any test was written from them, and ran nothing. The lead accepted all fifteen findings.

| | Finding | What became of it |
|---|---|---|
| 1 | P-10 can shut out the only administrator or the break-glass account | `account set-name` at the console; a restore does not open unless every enabled break-glass account has a name that belongs to it; the report says when it is one (P-10, the backup document) |
| 2 | A restore demands a password that maintenance refuses | I-9 lets the console set a password or a name once the incarnation is adopted; C-151. Under the fence of a deregistered site it stays refused (K-4; N8 below) |
| 3 | A password changed during a sign-in leaves a session made with the old one | The HLCs recorded are those read with the hash, and are checked again when the row is written |
| 4 | A backup's lease by the time of day can stop backups and sweeps for years | It runs on the running-time counter: `LeaseExpiresRunTime` |
| 5 | A backup's pin gives an expunged blob its grace period back | The pin of a backup or a seed export holds and clears nothing; an expunge marks a pinned blob too (K-5, X-7) |
| 6 | Two processes can lower the running-time counter | A transaction takes the greater reading and never stores a lower one (K-2); code of phase 0 changes, in P1A-1 |
| 7 | Decision 111 names one writer too few | Eight: a site's own derivation again of a generation it holds. The architecture test covers the context |
| 8 | An expunge from the command line can leave its text in SQLite's log | Every process that holds the file open tries the checkpoint again each minute, with an alert after an hour; the command reports its own; "opened" is said exactly |
| 9 | A backup from the command line makes a running site's writes fail | They wait while a backup record stands at its barrier with a live lease |
| 10 | The mark of use could delay or fail an action, and an open page would never expire | Written aside, never waited for; only an action of the person counts |
| 11 | Block identifiers, offsets and the hash's bytes were not defined | Location scheme 1 in the pipeline document; the encoding in the data model |
| 12 | A Markdown block identifier held the headings' words | It is made of ordinals |
| 13 | The reason given for the lowest HLC was false | The identity document and question 2 say what is true; C-149 has the name written again |
| 14 | A copied cookie survives the change of password | The session that changes it is replaced by a new one (N1 below) |
| 15 | Ten smaller points | ADR-0008 on the moment before the pins; a restore among those who may give a backup up; K-2 and an expunge's blob; the lives of a prefetch's and a seed export's pin; pins whose blob is absent; what the lease must exceed; a restore always ends sessions; a session dated in the future; the limit of "the same work"; no name in the form of a UUID |

The reviewer then read the corrections, and ran nothing. Eleven of the fifteen were closed. Ten new
points were raised, and the lead accepted all of them.

| | Point | What became of it |
|---|---|---|
| N1 | An open circuit survives the owner's change of password | The session's row is deleted and a new one made |
| N2 | U+0000 is valid Unicode and PostgreSQL refuses it | Replaced in extracted text; the other texts are point 4 of "Found beside the questions" |
| N3 | `SiteService.Stop` can lower the counter too | Named in the brief and in decision 116, and tested |
| N4 | A lease is only as good as the last stored counter | Stored at least every five minutes; a process goes on from a higher counter; the lease exceeds the interval and the longest time without a renewal together; `backup create` waits (K-2, the backup document) |
| N5 | "Nothing else is" in I-9 contradicted K-4, and the reset's event had no moment | I-9 speaks of what a person or a command writes; the event is written in the adoption |
| N6 | Scheme 1 could give one document two lists of identifiers | A block is a leaf; headings inside a container open no path; encoding and line ends are said; a PDF's text item is P1A-9's to complete |
| N7 | `Job.RunAfter` had the defect the lease lost | `RunAfterRunTime` |
| N8 | "Opens only by a restore that rejoins" was false | `--keep-site-credentials` opens it too, read-only under its fence |
| N9 | A break-glass account with no name passed the gate, and C-151 forbade the console's own commands | Each needs a name that belongs to it; C-151 has the exceptions, and a write that also enables an account is refused |
| N10 | A checkpoint tried each minute could wait for a reader | Each try gives up at once |

## To be run, not judged by reading

- What `Migrate` does with no model snapshot.
- Whether secure delete removes every byte: rows large enough for overflow pages, and the full-text index.
- Whether the driver's timeout bounds the start of a write transaction, and how a blocked truncating
  checkpoint reports.
- That a truncating checkpoint through the driver returns at once beside an open reader, whatever the
  driver's timeout.
- A backup while another connection holds the write lock.
- A NUL in a chunk published on SQLite and applied on PostgreSQL.
- What site-local writes under the counter cost on PostgreSQL.
- Whether the reference model takes the output hash from the core library.
- The same output hash on both platforms.

## Not in the slice

**Joining two local accounts of one person.** Not designed. An administrator keeps one account and
disables the other, which gives the sign-in name up first if the name belongs to it, and grants the kept
account what the other held. What the other wrote stays under its name, and its private conversations
stay its own. A disabled account is not reported as waiting for a name (P-10).

## Order

**In the design documents before the specification tests of part A:**

1. 22 and 21 first (DM as phase 0 built it, and the small fields), so that T 2 has a document to read.
2. 3, in a pull request of its own with the contract's shared function and the model: it is the only one
   that touches a proved hash, and it should be judged alone.
3. 2, with P-10 and its case, then the model's register.
4. 1, 4, 15 to 20: the site-local rows of DM, and the sentences of K-5 and BDR for 17.
5. 8, 9, 11 and 12: DM "SQLite specifics". 7 and 10: two sentences of the brief.

**Before the engineer starts:** the runs of 13 and 14 in the throwaway project, and the secure-delete
spike of 11.

**Can wait for the package that uses them:** 5 and 6 (P1A-10), 23 and sign-in at a read-only site
(P1A-4), the check half of 24 (P1A-5), the command-line backup of 9 (P1A-14), 25.

## For later briefs

What the answers leave to a package; the number is the question's.

**P1A-4, accounts and sessions**

- The `Session` handlers, the validity predicate at every action, and the periodic deletion of expired
  rows (1).
- Whether one can sign in at a site that refuses stamped writes, where the audit event cannot be
  written (1).
- One answer and one amount of work for every failed sign-in, and an audit event that never holds what
  was typed (1). The fixed hash is of the current cost and serves an empty hash too.
- The HLCs of a session read together with the hash that is checked, and compared again when its row is
  written; the test changes the password between the two (1).
- The change of one's own password by a request that can set the cookie, which replaces the session by a
  new one; the test holds a circuit open across it (1).
- The mark of use: written aside from the action, never waited for, for an action of the person only;
  which requests and circuit messages are such actions (1).
- A session with a time in the future beyond the skew bound is expired (1).
- `account set-name`, and I-9's permission for it and for `account set-password` at a site that is not
  open, with the refusals it does not lift (2, 19; C-151 with P1A-14).
- Sign-in by the holder of a name (P-10), and the report of an enabled credential that lost its name,
  which says when it is a break-glass one (2; C-149).
- The name the first run gives the bootstrap administrator, whose credential is made with no name and an
  empty hash (2, 23).
- The hash's algorithm and cost: the documents' figure rises and the code's does not fall; an empty hash
  never verifies (23).
- The record that until phase 1B only the cost of the hash slows guessing; lockout and everything about a
  source address are 1B's (15).

**P1A-5, blobs**

- In the transaction that names a blob: its row must exist and not be marked as being swept, its
  condemnation is cleared, and otherwise the write is refused as `BlobMissing` (24; C-018, C-086, C-113,
  C-114).
- Expiry of pins and of the grace period on both clocks; an expunge's condemnation without it, also of a
  blob that is pinned (17).
- Which pins clear a condemnation: an upload's and a prefetch's, and not a backup's or a seed export's (17;
  C-150).
- The collector's part in ending a barrier: the lease run out and the grace period passed (17; C-150).

**P1A-6, the job runner, and P1A-12 or whichever package makes the web process's host**

- The timer that makes the core's call to store the running-time counter, at least every five minutes, in
  the web process, in the worker, and in a command that runs for long (N4).
- A job's lease and its `RunAfterRunTime` on the transaction's reading of the running time (16).

**P1A-9, extraction and generations**

- The one part of location scheme 1 that is open: which operators make a text item of a PDF, fixed by
  tests on both platforms and against the viewer before any generation of a PDF is published (3).
- Real headings, locations and token counts, the start and end of a chunk of several blocks, and offsets
  in UTF-16 code units (3).
- The same output hash on Windows and on Linux, now over headings and locations too (3).
- Location scheme 1 for plain text, Markdown and PDF text; line ends, the byte order mark, U+0000 and
  invalid Unicode as the pipeline document says; no chunk boundary inside a surrogate pair (3).
- The outcomes of `IngestionState`, its error codes, and when a quarantined source is tried again (18).
- The job queued in the transaction that stores the version, with identifiers only (16).

**P1A-10, search and the feed**

- The full-text tables, from each provider's second script in the baseline; the index's own
  secure-delete option on SQLite (6, 11).
- The events of the feed, emitted at the one place where projections are stored, for local writes and
  received ones; a Convergence reviewer reads that part (5).
- The consumer, its cursor, the pruning, and the start without a cursor (4).
- Building the entries again after a restore (6, 18).

**P1A-11, the content host**

- Opening a chunk's place from the start and end of its location, and the fall-back where the scheme
  version differs (3).

**P1A-14, backup and restore**

- The steps, the lease, and the two checks that the record still stands (17; C-150 with P1A-5, C-113). The
  lease's length: longer than the five minutes between two stores of the counter and the longest time
  without a renewal, together. On SQLite that time is the whole copy.
- `backup create` beside a live lease: it waits, for one lease at most, and is refused if the lease is
  renewed; at a site where nothing else runs, its own process moves the running time (17).
- A backup taken by the command-line tool on SQLite: a write that is refused the file finds the record at
  its barrier with a live lease, and goes on waiting (9).
- Telling the writer queue that its holder is a backup (8).
- What step 1 sets aside: sessions, jobs, pins, unfinished backups, the feed and its cursors, and
  `LexicallyIndexed` (1, 4, 16 to 18).
- `RequireReset` on every local account, `KeepSiteCredentials`, which keeps no session, and the refusal to
  open while an enabled break-glass account needs a reset or has no name that belongs to it (2, 19; C-111,
  C-151). The event of the reset is written in the adoption.
- The pins of a seed export whose blob is absent after the load are deleted (17).
- `account set-password` by name or identifier, and `account set-name` by identifier (2).
- **Open, for that package's brief.** A backup whose rows hold the fence of a deregistered site opens by a
  restore that rejoins, or read-only with `--keep-site-credentials`. Nothing says whether `--reset-peers`
  ends the fence. Until something does, such a backup, restored where its peer is gone for good, never
  writes again, and cannot open at all without that flag while an enabled break-glass account is left.

**Phase 1B, lockout**

- `LocalLoginState.LockedUntil` is a time of day and has the shape of the defect that a lease and a job's
  `RunAfter` had: one written while the clock was far ahead locks the account until that date (15).
