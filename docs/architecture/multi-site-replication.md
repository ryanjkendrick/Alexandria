# Multi-Site Replication

## Requirements

- Two or more sites, each with its own address, database, blob store and inference pool.
- **Every site is writable.** Users at either site create and edit content normally.
- **Partition tolerance.** If the link between sites fails, each site keeps serving reads and
  writes. When the link returns the sites converge without operator intervention, and any genuine
  conflicts are preserved rather than silently lost.
- No load balancer, no shared storage, no shared database.
- Sites are on separate IP subnets of one network today; the design must also work over slower
  links.
- The second site also spreads load: users are directed to the site on their own subnet by the
  address they are given, so each site serves roughly its own population and either can absorb the
  whole load when the other is down. Each site has its **own** host names (application, content
  and replication) and its own Kerberos service principal name; a single name resolved differently
  per subnet is not supported, because content capabilities and sessions are issued by one site
  and service principal names are bound to one account.

These requirements describe **multi-master replication with eventual consistency**. Database-level
replication (PostgreSQL logical replication, streaming replication) gives a single writable primary
or stops on the first conflict, so Alexandria replicates at the application level where it knows
what each change means. See [ADR-0004](decisions/ADR-0004-application-level-replication.md).

**Version 1 supports two sites.** The protocol is written so that more sites can be added, but
transitive forwarding is not implemented until a later phase, and the documentation claims nothing
beyond two until it is.

## Model

```mermaid
flowchart LR
    subgraph "Site A"
        TA[Transactions] --> LA[(Change log A)]
        LA --> PA[Peer sync]
        PA --> AA[Apply]
    end
    subgraph "Site B"
        TB[Transactions] --> LB[(Change log B)]
        LB --> PB[Peer sync]
        PB --> AB[Apply]
    end
    PA <-- "pull changes and blobs over mTLS" --> PB
```

### The change log

Every write transaction appends at least one `Change`. Creating a page appends two, the page and its
first revision, and so does creating a document with its first version, so that content with a purge
scope of its own never travels in another change's payload (X-9):

| Field | Meaning |
|-------|---------|
| `Id` | UUID v7 |
| `OriginSiteId` | Site where the change was made |
| `OriginIncarnation` | Random 128-bit identifier of the origin site's current incarnation; a new one is allocated on every restore or seed |
| `Sequence` | Per-origin, per-incarnation, gap-free integer that increases in **commit order** |
| `Hlc` | Hybrid logical clock timestamp (48-bit physical milliseconds, 32-bit logical counter, site id, incarnation) taken under the same lock as `Sequence` |
| `CreatedAt` | Wall-clock time at the origin. A receiver also records its own `StoredAt` and `StoredRunTime` when it stores the change. Lag is measured from `CreatedAt` and is never negative (T-7); how long a change has been buffered is measured in running time (D-10); the age of anything about to be removed is measured by rule K-2 |
| `EntityType`, `EntityId` | What was changed |
| `PurgeScope` | The purgeable entities the change belongs to (rule X-9): for a revision, itself and its page. Checked against the purge set before anything else (D-7) |
| `Operation` | `Create`, `Update`, `Delete` (tombstone, with observed heads), `Restore`, `AddRevision`, `SetMember` (a role, or the removed value), `PublishGeneration`, `PublishEmbeddings`, `Purge` (hard deletion, final) and similar domain operations |
| `Payload` | JSON with the new state (for `Update`, the changed fields each with its own HLC) |
| `Dependencies` | Identifiers of entities this change requires to exist, live or tombstoned (the project of a new page, the parent page, the parents of a revision, the heads a delete observed, the source version of a chunk generation). Dependencies always name entities, never changes (N-4): a `PublishEmbeddings` is judged against the state of rows (D-4) |
| `ActorId` | Who did it; empty on the purge that is an owner's deletion of their own conversation |
| `BlobHashes` | Blobs the change references (document bytes and, from phase 2 on, the vector arrays of `PublishEmbeddings`, which until then travel in the payload and are not named here); must be present before the change is applied, and are treated as live by the collector while the change sits in the buffer |
| `IsStub` | Set when the payload was removed because an entity in the scope is purged (rule X-2). A stub is a no-op wherever it is received; a `Purge` is never one |
| `RemovalVersion`, `PurgeRoot` | Empty unless the change is a `Purge`: the removal version its origin implements for the entity type (D-9), and the root of the purged entity, on which the purge takes its lock |

The log is the outbox: it is written in the same transaction as the domain rows, so a change is
never logged without its data or vice versa. Changes are **domain operations, not row diffs**, which
is what lets the receiving side apply them with the same handlers and conflict rules as local
writes.

Replicated references between entities (a page's requested parent, a revision's parents, a
dependency) are **not** database foreign keys (N-5): a tombstoned parent is purged after the
retention window without failing or mutating any child's register, and a change can be stored in the
buffer before the entity it names has arrived.

#### Sequence and HLC allocation

A database sequence or identity column is **not** suitable as a replication cursor: sequence
values are handed out in allocation order, not commit order, and rolled-back transactions leave
gaps. A puller that advanced past 42 would never see 41 if the transaction holding 41 committed
later.

`Sequence` is therefore allocated (rules T-1 and T-2) from a single `SiteCounter` row that each
write transaction updates under a row lock (`UPDATE ... RETURNING`, which both PostgreSQL and SQLite
support). The row lock is held until the transaction commits, so every writing transaction is
serialised behind the previous one; this guarantees that a change with sequence *n* is visible only
after every change below *n* is visible or rolled back, and a rollback re-uses nothing because the
counter update rolls back with it.

The **HLC is taken under the same lock** and is stamped on every change, register row and field the
transaction writes, so the writes of one transaction share one HLC (T-2, T-3). This ties HLC order
to commit order at the origin: a transaction that started earlier but commits later gets the later
HLC, so a local write never overwrites a newer local value with an older timestamp, and local writes
use the same compare-and-write rule as the replication applier. Without this, two local transactions
could leave the origin holding a value that last-writer-wins at the peer would reject, and the sites
would diverge.

Because the stamped rows are written after the counter is taken, the lock is necessarily held
across them. Transactions therefore do all unstamped work **first** and take the counter **as late
as possible**: a generation publication inserts its thousands of chunk and full-text rows before
taking the counter (they are invisible to every query until the generation row that names them
exists), then takes the counter and writes only the generation row, the change and the index event
under the lock. The same shape applies to replication apply and bulk ingestion, which group many
rows under one change where the domain allows it. Lock wait time is a metric on the dashboard. The
simulation harness includes a test that commits transactions out of allocation order to guard the
invariant.

Every write on a site passes through this one lock, so it has **limits and a budget**, not only a
metric:

- **Nothing but local row writes** happens between taking the counter and commit: no call to an
  inference host, a peer, the directory or the blob store, and no wait on a user.
- **A stalled holder is removed by the database, not waited for.** On PostgreSQL the counter
  statement runs under `lock_timeout` (default 5 seconds; a request that cannot take the counter
  fails with a retryable error instead of hanging), the application role has
  `idle_in_transaction_session_timeout` (default 30 seconds) and writer transactions a
  `statement_timeout`, and connections use TCP keepalives with `tcp_user_timeout`, so a worker that
  loses its connection or freezes mid-transaction is terminated and its lock released within
  seconds rather than at the operating system's default of hours. On SQLite the single writer
  queue bounds this: a write waits in it no longer than the same 5 seconds and then fails with the
  same retryable error, and the busy timeout bounds only the wait on another process that holds
  the file. Neither runs out while a backup holds the writer (see "SQLite specifics" in the data
  model).
- **High-volume events are batched.** Audit events that accompany no other write (logins,
  assistant queries, administrative reads) go through a batching writer that commits many events
  in one transaction under one acquisition; the request completes when its batch commits, so
  nothing is acknowledged before it is durable. Replication apply batches in the same way.
- **The budget is tested on PostgreSQL in phase 0**, because the in-memory SQLite harness can show
  neither the cost of a disk flush per commit nor a lock convoy. The target is a sustained 200
  stamped commits per second with a 99th-percentile counter wait under 50 milliseconds on the
  reference hardware with `synchronous_commit` on, roughly twenty times the write rate expected at
  the 500-user ceiling (an estimate, to be replaced by the measurement), plus a fault test in which
  a holder is frozen and writes must resume within the timeouts above. If the target is missed, the
  fallback is a **single committer**: write sets are queued to one writer that applies several per
  transaction, which is group commit at the application level and keeps the same ordering
  invariant. That choice is made on phase 0 numbers, before the schema hardens.

### Hybrid logical clocks

Each site keeps an HLC that advances with the local clock and with every timestamp it receives,
which gives a total order of changes that respects causality while tolerating skew between site
clocks. The rules are T-3 to T-8 in [convergence-rules.md](convergence-rules.md#time-and-order);
this section gives the reasons and the mechanisms.

**Why an HLC is never altered (T-3).** Altering one on a change or a row would make two sites hold
different timestamps for one write, and so disagree on every later last-writer-wins decision.
Clamping the receiver's clock instead would make its next local write sort before a change it had
already seen, and be discarded as superseded.

**Why skew is deferred (T-4).** Deferral is per change, but an origin's HLC is monotone, so every
later change from that origin is at least as far ahead and in practice the rest of the stream
waits. Nothing is lost and nothing is rewritten. The reference time includes the receiver's own
last HLC because a receiver whose clock is already that far ahead, through an earlier override or
its own history, loses nothing by accepting. Without that term an override at one site left the
other site deferring the first one's writes, and the operator had to run it at both. The price is
that both comparisons are now made step by step, so a clock that gains a little at a time is
accepted at every step and the two sites can ratchet each other ahead of real time. Rule T-8
therefore reports, without refusing anything, whenever the site's own HLC is ahead of its wall
clock by more than the bound, or the wall clock has parted from the monotonic clock since the last
corroboration. Corroboration is an event, not a standing state (T-5), so the second alert fires
while the site runs whatever the operating system's synchronised flag says.

**Why deferral is not enough (T-5, T-6).** Once a site has stamped a write while its clock was
thirty days ahead, every later write from it carries a physical component at least that far ahead,
however quickly the clock is corrected, and the peer would defer its whole stream for thirty days.
The origin therefore refuses to stamp from a jumped clock, and the receiver has an override.

**Mechanism of the origin guard.** The monotonic clock is one that counts suspend (`CLOCK_BOOTTIME`
on Linux, biased interrupt time on Windows; `Stopwatch` alone stops during suspend on Linux). The
elapsed-time evidence is stored beside `LastHlc` as the boot identifier and the boot-clock reading,
so it survives a **service restart** within one boot and a plain restart needs nothing. It cannot
survive a **reboot**, a power-off or a virtual-machine migration, after which the wall clock is
legitimately ahead of the last HLC by the length of the outage. A wall clock within the skew bound
of the last HLC is then accepted as it is. Beyond the bound, demanding an operator after every patch
reboot would turn routine maintenance into a manual step, which is why corroboration is accepted:
the kernel's synchronised flag on Linux or the Windows Time service status, or the peer's clock as
carried by an exchange in either direction. While a time awaits corroboration the site looks at the
flag at every write and at the peer's clock at every exchange; once a time is accepted the flag is
not read again until the next reboot (T-5). When nothing corroborates (an unsynchronised clock and
an unreachable peer) the site refuses writes until corroboration arrives, which clears the alert by
itself, or an operator acknowledges it. After a reboot whose time is accepted, the guard measures
from the accepted time. Within a boot it keeps two references, the last HLC and the time accepted
when the boot began (a first start, an acceptance after a reboot, an adoption), and measures from
whichever puts the wall clock less far ahead, so that an operator who sets a slow clock right is not
refused (T-5). A corroboration by an exchange later in the boot does not move that reference. The
wall-clock and monotonic readings taken at each corroboration, with their boot, are kept on
`SiteCounter`, and the drift alert of T-8 measures from them; the time accepted when the boot began
is kept there too. A restored or seeded instance is judged at its adoption as after a reboot: beyond
the bound of its loaded rows' last HLC its time is accepted on the flag or on the peer's clock in
the incarnation answer, and otherwise the adoption is refused as uncorroborated (T-5). The 32-bit
logical counter allows four billion writes within one millisecond of physical time.

**The running-time counter** of rule K-2 reads a second monotonic clock, one that does **not** count
suspend (expected to be `CLOCK_MONOTONIC` on Linux and unbiased interrupt time on Windows, to be
confirmed on each platform before it is relied on), and advances only while the service runs. A
resumed virtual machine takes its suspended time from a clock that is in the end a wall clock, which
this counter must not read, so time suspended is left out as time switched off is. The clock source
production code is given offers both monotonic readings, so the harness controls each.

**The override.** `alexandria replication accept-skew --origin <site>` is audited and its alert
explains the consequence: both sites then carry the same future physical component, which is safe
for convergence, and the receiver's own clock is effectively ahead by that amount until wall time
catches up. It is run at the deferring site, and once is enough when the origin's clock has been
corrected. It is not a standing exemption: while the origin's clock still runs ahead, a later change
of that origin more than the bound past the receiver's reference time is deferred again, and the
remedy is to correct the origin's clock (T-6). The clock is raised and the audit event written
first, in one transaction; the changes are judged after it, each purge in a transaction of its own
(X-4).

HLC is required from the first release, even on a single site, so that history written before a
second site exists is orderable when replication is enabled.

#### Incarnations and fencing

A site that is restored from a backup, or re-seeded, would otherwise re-issue sequence numbers that
its peer has already applied, and the peer would silently never pull the new changes. Rules I-1 to
I-10 in [convergence-rules.md](convergence-rules.md#incarnations) prevent that. The reasons behind
the less obvious ones:

- **Random, not incremented (I-1).** Restoring the same backup twice produces two distinct
  incarnations, and nothing inside the snapshot needs to be trusted to be unique.
- **A fence is a high-water mark (I-2).** Changes are immutable and identified by `Id`, so those a
  restoring site still holds from its retired incarnation (made after the backup's cursor but
  before the backup) are accepted from it and are not lost.
- **Fences only rise (I-3).** This makes a restore performed while the link was down safe: the
  restoring site may know only the backup's counter, and the peer that applied later changes
  raises the fence to cover them when the link returns.
- **Retired is final (I-4).** Without it, a later restore on a machine whose clock was slow would
  adopt an HLC below the earlier restore's, and the earlier incarnation would be both retired and
  current, leaving the site with no writable incarnation.
- **The evaluation order (I-5).** "Superseded" must be judged only among incarnations that are not
  retired. Without removing retired keys first, a second restore on a slow clock that explicitly
  retired the first would itself be judged superseded by the first's higher HLC and be retired
  too. Two concurrent restores from one backup converge by the same rule: the second supersedes
  the first, the peer retires the first with a fence covering what it received, and the second
  pulls the first's changes up to that fence like any other retired stream.
- **Cursors are never pruned (I-7).** The retired map is grow-only, so a site that forgot a cursor
  would read the fence, find no cursor, and re-pull the stream from sequence zero in every cycle,
  failing the pruned-history check each time. A cursor row is a few dozen bytes and there is one
  per restore or seed in the life of a deployment.
- **A responder serves every stream it holds (I-7).** Whatever the stream's origin: that is how a
  restored site reaches its own retired streams at its peer. With two sites it is not forwarding.
- **Self-fencing (I-8).** A stale instance that comes back after a restore must not go on
  accepting writes. The pull request it answers tells it that its incarnation is retired; it
  goes read-only and raises its fence to what it had written, and the peer pulls that, so its
  writes up to that moment are kept. Adopting a new incarnation is an audited event, and a
  plain restore is **isolated by default**, so a drill into a scratch environment cannot fence
  production by accident.

### Registers, sets and projections

The state that replicates has three shapes, each with its own merge
([convergence-rules.md](convergence-rules.md#registers-and-sets)): **registers**, where the write
with the highest HLC wins, locally and on apply alike (R-1, R-2); **grow-only sets**, merged by
union (R-4); and **immutable history** (R-5). A removal is a register value, never a deleted row
(R-3), so a member removed at one site and re-added at the other during a partition is decided by
HLC like any other pair of writes, and a removal that arrives after an older update is not lost
for want of a row to compare with.

Some registers cannot all be honoured at once, and some structures depend on a graph rather than
on a single value. Alexandria **never repairs registers or graphs in place**: a local repair would
depend on the intermediate state a site happened to pass through and would make sites diverge.
Each site keeps the registers and graphs as written and computes **projections** from them (P-1).
Because the inputs converge and each rule is a pure function of them, the projections converge
too.

| Projection | Rule | What the rule buys |
|------------|------|--------------------|
| Page tree | P-2 | Cycles created across a partition are broken identically at both sites; each page has one parent register, so cycles are disjoint and the rule terminates. |
| Project key | P-3 | Keys are unique as well as deterministic (a project that asks for `ops-2` after two asked for `ops` becomes `ops-2-2`), and no delete or restore moves a key between projects. Project keys are the only unique natural key in the system. |
| Current revision and conflict | P-4 | There is no stored pointer to disagree about; a merge revision resolves a conflict at every site whatever the arrival order; an expunged revision is transparent. |
| Page and document liveness | P-5 | Two concurrent deletes that each saw a different head together delete the page; a revision no deleter saw is never silently destroyed and raises the "deleted while someone was editing" banner instead; a concurrent drag-reorder cannot resurrect a page. |
| Project liveness and unseen content | P-6 | A page created in, moved into or attached within a project that the other site was deleting is flagged identically at both sites, whichever change arrived first. A rule over arrival order, and one over creation coordinates alone, both failed this. |
| Attachment liveness | P-7 | Two registers suffice where there is no revision graph. |
| Lexically active generation | P-8 | Both sites select the same derivation of a source ([document-pipeline.md](document-pipeline.md#derivation-generations)). |

Pages have **no slug uniqueness**: page URLs are id-based (`/p/{id}/{slug}` with the slug cosmetic),
so renames, moves, undeletes and displacements never flip another page's URL and no slug
projection is needed ([ADR-0014](decisions/ADR-0014-id-based-page-urls.md)).

Projections are recomputed incrementally on apply and are what the UI, URLs and search use. The
harness asserts equality of registers, sets, graphs and projections across sites after random
operation sequences, and compares every incremental projection with a full recomputation.

### Dependencies and apply order

Ordering is guaranteed per origin only. Even with two sites, a change can arrive before an entity
it needs: a page created at B inside a project that A created, replayed to a restored A before A
has caught up on B's stream. Rules D-1 to D-10 in
[convergence-rules.md](convergence-rules.md#dependencies-and-apply) cover this. In outline:

- Each change is judged in a **fixed order** (D-7): the purge check, then clock skew, then an
  unknown type or removal version, then dependencies, and only then is it applied by its own rule. A
  publication or an embedding set that contradicts itself is rejected before its dependencies are
  asked for. A text that no site may store is replaced as the payload is read, and reported (R-9).
  Before it is judged a change is admitted or turned away: one above a fence is rejected, and one
  already held is skipped. A change moves the site's clock only once it has passed the skew check
  (T-3), or once the override has accepted it (T-6), so a no-op stamped far ahead cannot carry the
  receiver past the skew bound.
- A change is **buffered** until what it names exists, live, tombstoned or purged (D-1, D-2).
  Graph edges are dependencies, so a projection is never computed over a partial graph (D-3).
- An embedding set is judged against the state of rows, never against a change identifier
  (D-4, N-4). A dependency on the generation's change, as the sixth round specified, left
  embeddings buffered for ever at a seeded site, which receives rows but no log.
- Buffering never stalls a stream, because the received cursor and the applied watermark are
  separate (D-5), and a buffered change keeps its blobs (D-6): a prefetch pin alone is too
  short-lived to protect a change buffered for a day.
- A change with a purged entity in its purge scope is a recorded no-op, checked before anything
  else, and a reference to a purged entity is ineffective by projection (X-2, X-9), so
  nothing waits for something that was hard-deleted. A purge also turns the buffered changes in
  its scope into stubs (X-5).
- **Every write is atomic with a purge** (X-2). On PostgreSQL the mechanism is a transaction-scoped
  advisory lock on a **root**: a page, document, project or conversation. A write that is not a
  purge, whether a local handler or the applier applying a replicated change, takes a **shared**
  lock on the root of each entity in its scope and on each of its purge references: for any change
  of a message, one that will be rejected included, the page or document of every prompt source and
  citation it carries; for the creation of a page or document or its move, the project it goes into.
  It takes them at the start of its transaction, before it writes any domain row, and reads the
  purge set in a statement issued after they are granted. The application of a purge takes an
  **exclusive** lock on the root of the entity it purges, which the `Purge` change names so that no
  lookup is needed first. Writers therefore do not wait for one another, a purge waits for the
  writers in flight on its root, and a writer that starts later sees the purge.

  The order is fixed: **advisory locks first, in key order, then the site counter**. A purge does
  its removals, redactions and stubs under its advisory lock and takes the counter only for the
  purge row, its change and the index events, so it neither waits for the counter while holding rows
  nor holds the counter across a bulk removal. The applier commits its batch before a `Purge` and
  starts another after it, and does the same where a judging of the buffer releases one, so each
  purge is a transaction of its own (X-4) and purging a project of ten thousand pages never holds
  ten thousand locks. A project's own purge is written under the project's exclusive lock only once
  the project holds nothing more at the issuing site; until then the site purges what it finds and
  looks again.

  These transactions run at **read committed**: under a snapshot taken before the wait, a writer
  would miss a purge that committed meanwhile. The backup's snapshot is a reader and takes no
  such lock. A publication that writes thousands of chunk rows holds its shared lock for that one
  transaction, so a purge of the same page, and the serial applier behind it, waits for at most
  one such transaction. A transaction that loses a deadlock is retried, and the key is the
  two-integer form with a namespace of its own, apart from the start-up lock of ADR-0001, so that
  a collision of hashed keys costs a wait and nothing else. SQLite has one writer and needs none
  of this.

  **As built in phase 0, the counter is the purge lock, on both databases.** The engine of
  phase 0 writes every domain row of a write under the counter: no write does anything before
  it takes it. A purge and every other write therefore exclude one another through the one
  lock, a writer reads the purge set in a statement issued after the lock is granted, at read
  committed, and no advisory lock is taken. The counter is the first lock every writer takes,
  so writers cannot deadlock with one another. That is correct, and it is what phase 0 proves
  on PostgreSQL. It is not the shape described above and under "Sequence and HLC allocation":
  the counter is held across a write's domain rows, a publication's chunks included, and not
  as briefly as possible, and the load figures of phase 0 are figures of that. Moving a
  write's bulk rows before the counter is what needs the advisory locks, their order and the
  retry of a transaction that loses a deadlock; it is decided after phase 0, on the figures
  from the intended database host.
- **What a writer does when the check fails.** A replicated change is the no-op of X-2. A local
  write is refused and its transaction rolled back, so no domain row it wrote is kept; a job
  records its outcome in a transaction of its own. An editor is told the page was permanently
  removed and keeps the unsaved text on screen for the user to copy; an ingestion or embedding
  job finishes as "source purged" and is not retried; the assistant stores nothing and cancels
  the generation; an API call receives a "gone" result. The retention job does not issue a purge
  for an entity already in the purge set. Creating content in a purged project, or moving it
  into one, is refused as purged under X-2, because that project is a purge reference of the
  write; orphaning (X-2) is what happens to content that arrives by replication. A local write
  into a project that is deleted but not purged is refused as invalid until the project is
  restored, and a replicated one is applied and raises unseen content (P-6).
- A change buffered for a missing dependency for more than 24 hours of the site's running time
  is reported on the dashboard with what it is missing (D-10); running time, so that a clock
  jump does not report the whole buffer at once. One buffered as unknown, such as a purge whose
  removal version this release does not implement (D-9), or for clock skew, is reported as
  that, and so is a change waiting for an entity such a purge names. An embedding set buffered
  until its generation can be judged (`AwaitingGeneration`, step 9 of D-4) is never reported
  as lost history.

### Peer protocol

Replication is **pull-based** over HTTPS with mutual TLS. Pulling is simpler to secure (the puller
only needs outbound access), resumable, and works across firewalls that allow one direction.

1. A site keeps a `ReplicationCursor` per `(OriginSiteId, OriginIncarnation)` with the received
   cursor and the applied watermark, for current and retired incarnations alike.
2. On each cycle (default every 10 seconds, plus immediately on a "changes available" hint from a
   peer) it calls `POST /replication/pull` on its peer for every incarnation it knows, with the
   origin, the incarnation, the received cursor and a limit in the body. The body also carries the
   puller's applied watermarks, which the origin stores as the peer's acknowledgement for retention
   purposes. It is a `POST` because it records something, and because the map of watermarks for
   retired incarnations only grows and would outgrow a query string. The response lists every
   incarnation the origin knows for each site, with its head sequence, `CurrentIncarnationHlc` and
   the fence map, so the puller learns about new, superseded and retired incarnations and merges the
   fences by maximum. Each exchange also carries the protocol version, the rule version and the
   minimum compatible rule version (P-9), the wall clock of each side, the puller's in the request
   and the responder's in the answer, either of which may corroborate the other side (T-5), and the
   responder's embedding backlog per space (see the reconciler in the pipeline document). The puller
   keeps the head sequences and the rule version of its last completed pull on `ReplicationPeer`,
   which the currency and same-version conditions of retention read (X-3). A responder serves every
   stream it holds, whoever its origin (I-7). Every pull request carries the same list from the
   puller: every incarnation it knows for each site, the current one with its adoption HLC and the
   retired ones with their fences, which the responder merges as any incarnation update (I-5). A
   responder that finds its own current incarnation retired there fences itself before it answers:
   it stops writing, raises its fence to what it has written, and reports that fence in the same
   answer, which the puller merges before it admits the changes (I-8). A separate, read-only `GET
   /replication/incarnations` returns the same incarnation list **without** recording anything about
   the caller; it is what an isolated restore uses, so that asking does not announce a new
   incarnation or acknowledge anything. Its answer, like a seed export, is read in one transaction,
   so that the heads, fences and adoption HLCs it reports are one consistent state. A request of
   either kind from a site that is not a registered peer is refused as not registered, and a site
   loading a seed or restoring treats that refusal as a peer it cannot reach (K-4).
3. For each batch, it fetches missing blobs with `GET /replication/blobs/{hash}` (resumable with
   `Range`), verifies the hash, and stores them under a **prefetch pin** so that garbage collection
   cannot remove a blob between the presence check and the apply (see the blob store rules in
   [backup-and-disaster-recovery.md](backup-and-disaster-recovery.md#garbage-collection-barrier)).
4. It applies the changes in `Sequence` order per origin inside a transaction, judging each in the
   fixed order of D-7, buffering those with unmet dependencies or excessive clock skew, and advances
   the received cursor. A `Purge` is applied in a transaction of its own: the applier commits the
   batch before it and starts another after it, and does the same where a judging of the buffer
   releases one (X-4). Application is idempotent (a change already seen by `Id`, and the creation of
   an immutable row a seed already delivered, are skipped; D-7), so a crash mid-batch is safe. The
   buffer is judged again in every exchange in which the site pulls, one that is only a handshake
   included; a site that answers a pull judges none (T-4).
5. It records lag per origin for the dashboard: zero when the applied watermark has reached the
   head the peer reported, and otherwise its own wall clock less the `CreatedAt` of the change at
   the applied watermark, which the cursor keeps because the log is pruned and a seed carries
   none. Lag is never negative; a stream that is ahead is reported by the skew or drift alerts
   instead (T-7).

Hints are a best-effort `POST /replication/hint` from the writer to its peers, so the usual
inter-site latency is a few seconds rather than the polling interval.

`GET /replication/generations/{id}/chunks` returns a generation's chunk set when the responder
holds it under the hash the generation row records, and nothing otherwise. It serves the rare case
of rule G-8: a site whose own re-derivation of a collected generation gives a different text.

#### Apply mode

Replicated changes are applied through the domain handlers in **replication mode**: the handlers
validate structure and run register and projection rules but do not evaluate the actor's
permissions, because the membership that authorised the change at the origin may itself arrive later
in the stream (D-8). Permission enforcement happens once, at the origin, for the user who made the
change. Peers authenticate with mutual TLS and are fully trusted to replicate; a compromised peer is
a compromised site.

### Seeding a new or rebuilt site

Seeding is **not** a replay of the change log from the beginning, because the log is pruned (see
retention). A seed is:

1. A consistent **seed export** taken at the peer, read in one transaction: a dump of the replicated
   tables only (no site-local tables, no key ring, no configuration; the blobs follow as described
   below), plus the cursors the new site must start from: the exporter's applied watermarks for
   every other incarnation **and the exporter's own `SiteCounter` value for its own current
   incarnation**, since the export contains the effect of every change the exporter made up to that
   point. Without the latter the new site's cursor for the exporter's stream would start at 0 and
   fail the pruned-history check at once. Each cursor names the change it stands at, from the
   exporter's log start (K-1) where the exporter has pruned that row, and becomes the log start of
   the stream at the new site. A seed export is deliberately not the same artefact as a
   backup, because a backup contains the peer's site-local state (its tokens, settings, hosts, jobs
   and keys), none of which may be copied into another site.
2. Restore of that export at the new site, with a fresh `SiteId` (new site) or a fresh
   incarnation (rebuilt site), and the new site's own site-local tables initialised empty but for
   one row: the adoption registers the exporter as an enabled peer (K-4), which the catch-up
   pulls from and the seeded site's retention waits for. A rebuilt site therefore loses its
   previous personal access tokens, user preferences, host registrations and rendered-document
   cache, and the tool says so. The adoption makes the read-only incarnation call to the exporter,
   merges its HLCs (I-6) and is judged by the clock guard as after a reboot, the exporter's clock
   in that answer being one corroborating source (T-5). A rebuilt site's cursor for an incarnation
   of its own that it retires starts at what the seed holds of that stream, while the fence and
   the high-water mark take the exporter's head where that is higher, so the gap is pulled before
   the site opens (I-7). An exporter that is out of reach, or refuses the call as not registered,
   does not stop the seed: the site opens, not degraded, and catches up once the exporter is
   reached (I-6).
3. Incremental catch-up from the export's watermarks using the normal pull protocol, with
   dependency buffering, followed by site-local rendering of documents on demand. Where the
   export was taken while a change was buffered at the exporter, catch-up replays changes whose
   rows the export already holds, and the seeded site has no log to recognise them by.
   Registers and sets absorb them, and the creation of an immutable row that is already present
   with the same coordinates is skipped (D-7).

`alexandria site seed --from <peer>` performs all three steps. The full restore state machine,
including what happens when required history has been pruned, is in
[backup-and-disaster-recovery.md](backup-and-disaster-recovery.md#restore-state-machine).

**Blob transfer for a seed.** The export is a database dump; the bytes follow separately, with the
same care as a backup's:

- **Pinned at the exporter.** `alexandria site export --seed` records a seed-export id and pins
  every blob the export references (`BlobPin`, owner: the seed export) until the seeding site
  reports completion or the pin expires (default 14 days, shown on the dashboard, and extended by
  each fetch and by each catch-up pull from the seeding site, so a slow journey on removable media
  does not let it lapse). An expunge is not held up by this pin: it releases the pin on the blobs it
  condemns (X-7), and the purge reaches the seeding site through catch-up.
- **Two transports.** Over the link, the seeding site fetches with the ordinary
  `GET /replication/blobs/{hash}`, resumable by `Range`, verified by hash and rate-limited like any
  sync. For a slow link or a large store, `--with-blobs <directory>` writes the referenced blobs to
  removable media in the pool layout, the seeding site imports and verifies them from there, and
  anything the media lacks is fetched over the link.
- **Resumable by construction.** The seeding site derives the list of blobs it needs from the
  imported rows (every hash a row references, less what its own store already holds and has
  verified), so an interrupted transfer resumes from the store's own state and there is no
  separate list to lose or corrupt.
- **Order.** Rows first, then catch-up of the change stream, then blobs. A purge issued at the
  exporter after the export therefore removes its rows here before their blobs are asked for. A
  blob the exporter no longer has, which a row here still references once catch-up has reached the
  exporter's current sequence, is an integrity alert naming the row, not a silent gap.
- **Opening.** The seeded site stays in maintenance mode until every referenced blob is present
  and verified. `--open-before-blobs` admits users earlier at the operator's request; a document
  whose bytes have not arrived shows "content still transferring" and nothing else is affected.

### What replicates

See the table in [data-model.md](data-model.md#replicated-versus-site-local-tables). In short:
content, directory-independent identity, local credentials, project membership, conversations,
model profiles, global settings and audit events replicate. Directory-derived group membership,
login and lockout state, blob presence, job queues, ingestion state, full-text indexes, the
rendered-document cache, replication cursors, backups and site-specific settings do not (R-7).
Directory group *principals* are created through a replicated `Create` (idempotent, since their ids
are derived, N-2), so a `ProjectMembership` that names a group can always be satisfied at the peer.

Derived data replicates as immutable **derivation generations** (`PublishGeneration`) and
**embedding sets** (`PublishEmbeddings`, one change per generation and embedding space, whose vector
array travels, from phase 2 on, as a blob named in `BlobHashes` rather than as JSON in the payload),
described in [document-pipeline.md](document-pipeline.md#derivation-generations). Embeddings are
keyed by an immutable embedding-space identity; the set of spaces each site serves is an attribute
of that site's own `Site` row, written in the same transaction as the site's cut-over or retirement
of a space, and re-asserted from the site's own local state with a fresh HLC after a restore (a
peer's newer register value must not describe what the restored site serves). It is a hint for the
embedding reconciler, not a promise (G-7). Three rules keep derived data convergent whatever the
arrival order: one text per generation, chosen by origin (G-3); embedding sets judged against
generation rows in a fixed order (D-4); and one vector per chunk and space, chosen by origin (G-4).
Derived rows are a cache that each site keeps by its own predicate, so what is claimed to converge
is the selection for current sources, not the set of rows retained for superseded ones (G-6).
**Rendered views** of documents (reading-view HTML, extracted images) are site-local derived data,
produced on demand at each site; they are not replicated.

## Conflict handling

Conflicts only arise when the same entity is changed at two sites before either has seen the
other's change. The outcomes, per entity kind, with the rule that produces each:

| Entity | Rule | Result |
|--------|------|--------|
| Page content and document versions | Revisions and versions are append-only (R-5); current and conflict are projections (P-4). | Nothing is lost. Editors see a banner with a three-way merge view; resolving creates a merge revision naming all heads, which clears the flag at every site. |
| Page tree (parent, position), titles, document metadata | Registers by per-field HLC (R-2); the tree is a projection (P-2). | Deterministic at both sites; a page displaced by the cycle rule or by an ineffective parent is flagged for re-parenting. |
| Project key | Register (R-1); the visible key is a projection (P-3). | No create is lost. |
| Delete versus edit | Liveness projection (P-5). | A delete that never saw a concurrent revision leaves the entity live and flagged; deletes that together saw every head delete; metadata changes never undelete. Deletions are soft and reversible from the history view. |
| Project delete versus concurrent content | Project liveness and unseen content (P-6). | The content is **not** destroyed: at both sites, whichever change arrived first, the project is flagged as "deleted with unseen content", purge is withheld while the flag stands, and an Admin either restores the project or confirms the deletion with a record that covers the content. |
| Cross-project page move | The moved page's `ProjectId` register records the coordinates of the write it holds, the move's while the move wins (N-3), so the destination's unseen-content projection sees the move; descendants keep their own registers. | Descendants whose requested parent is now in another project become displaced roots in the old project and are flagged (P-2). The UI moves a subtree by writing every descendant's register in one transaction, so the flag appears only when a concurrent edit at the peer added a child during the move. |
| Membership, roles, labels, allow-lists, local credentials | One register per relation, on a row whose identifier is derived from what it relates (R-1, N-2), with removal as a value on a row that is kept (R-3); a collection that grants is rows, never a list (R-8). | A removal and a concurrent re-add are decided by HLC at both sites, and neither is lost for want of a row. The audit log retains both changes. |
| Conversations and messages | Append-only; messages interleave by HLC. A delete is a purge, final at once (X-8). | Never conflicts; a delete wins over a message sent at the other site meanwhile. Because a message written at one site may not have seen one written at the other, the assistant's history rule checks every message on its own, and builds history from a question and its complete answer, ordered by the question's HLC, so interleaving never puts two messages of one role together ([ai-assistant.md](ai-assistant.md#retrieval-pipeline)). |
| Blobs | Content-addressed and immutable. | Never conflicts. |
| Purge versus anything | Purged is final, whatever the HLCs (X-1, X-2). | A restore, edit or late change to a purged entity is a recorded no-op at both sites; a reference to one is ineffective by projection. |
| Derivation generations and embeddings | Immutable and identified by their inputs (G-1); origin-wins rules (G-3, G-4, D-4). | Converges without arrival-order dependence. |
| Global settings | Register per key (R-1). | - |

Because the HLC embeds the site id and incarnation as final tie-breakers, every mutable row stores
the HLC it was last written with, and every materialised structure is a pure projection of
registers, sets and graphs, every site reaches the same state for the same set of changes without
talking to each other; convergence does not depend on the order in which changes arrive.

Counters are never replicated as values (R-6); anything that looks like a count is derived by
query at each site.

## Behaviour during a partition

| Situation | Behaviour |
|-----------|-----------|
| Link down | Each site serves all reads and writes from its own data. The dashboard shows the peer as unreachable and lag growing. Users with a session are unaffected. New logins depend on directory availability at that site (see below). |
| Directory unreachable from a site | Kerberos and LDAPS logins at that site fail with a clear message; existing sessions continue with their cached group membership; local break-glass accounts still work. A domain controller on each site's subnet is a deployment prerequisite precisely so that this does not coincide with a link failure. See [identity-and-permissions.md](identity-and-permissions.md#directory-availability). |
| Clock skew beyond the bound | Changes from the fast origin are buffered, not applied and not altered, until local time catches up; an alert names the origin. A site whose own clock jumps forward while running refuses writes; after a reboot it accepts a time within the skew bound of its last HLC as it is, accepts one further ahead by itself when the operating system's time synchronisation or the peer's clock corroborates it, and waits for an operator only when nothing does (T-5). An operator can accept a deferred stream unaltered with `replication accept-skew` at the deferring site; it is not a standing exemption, and the origin's clock is corrected (T-4, T-6). |
| Link restored | Sites exchange the backlog and merge incarnation fences; flagged conflicts appear for the pages involved (typically few: both sites had to edit the same page during the outage). |
| Site completely lost | Users switch to the other site's address (they must be told the address; sessions and unsaved edits at the lost site are gone). Restore the lost site from backup or seed it from the surviving peer. The surviving peer holds every change the lost site had replicated before failure; changes made at the lost site after its last successful sync and before its failure are lost unless they are in a backup (this is the replication-lag RPO). |
| Site restored while the link is down | The restore can open the site in **degraded** mode with replay pending, on operator acknowledgement; with a fresh incarnation and LWW this behaves like an ordinary partition, and the fence for the retired incarnation rises to cover whatever the peer received when the link returns. |
| Permission revoked during partition | Takes effect at the other site when the link returns. Documented and accepted; see the permissions document. |

## Three or more sites

Dependency buffering already handles out-of-order arrival across origins. What is deferred is
**transitive forwarding** (a site relaying changes it holds from a third origin) and the
retention bookkeeping for more than one peer. That a responder serves every stream it holds
(I-7) is what lets a restored site reach its own retired streams; it is not forwarding between
three live sites, which stays out of scope. Until forwarding is implemented, a deployment is two
sites.

## Bandwidth and retention

- Change payloads are small; blobs dominate. Blobs are transferred once per site, with resumable
  ranges, and the sync cycle can be rate-limited per peer for slow links.
- **The change log** is kept until the peer has acknowledged it and a minimum age has passed
  (K-1). A peer that is unreachable for longer than the retention window must be re-seeded, which
  the dashboard warns about well in advance. Pruning keeps, for each stream, the identifier of the
  last change it removed (`ChangeLogStart`), so that a peer that stands exactly there can still be
  told apart from one that holds another change at that sequence (I-10).
- **Ages** for anything that removes data must pass on two clocks (K-2). On the wall clock the
  age is measured from the latest of three timestamps, so a wrong timestamp can only delay a
  removal: by the origin's wall clock alone, a delete stamped while that clock had jumped backward
  would look ninety days old at once. On the site's own running-time counter, which counts
  neither time switched off nor time suspended, the same window must have passed since the site
  stored the record, so a site that comes back from a reboot with its clock months fast, and
  accepts that time, still removes nothing until it has actually run for the window. The stored
  time and running-time reading of each delete record and audit event are kept in a site-local
  receipt, because the change row that carried the record is pruned.
- **Blobs** are live while a row, an unpruned change, a buffered change or a pin names them (K-5).
  For the vector arrays of `PublishEmbeddings` the blob is transport only: the vectors are stored
  once, in the `Embedding` rows, and the blob goes when its change row is pruned. Keeping it that
  long matters, because a peer or a restoring site may still be served the change. The overlap is
  bounded by change retention and is small: kilobytes per chunk against documents of megabytes.
- **Tombstones** of pages, documents and projects become purges under X-3, issued as a
  replicated `Purge` by the retention job at either site
  ([ADR-0016](decisions/ADR-0016-replicated-purge.md)). A deleted attachment goes with its page,
  or by expunge. Age alone would not do: a peer back from a long partition passes the
  pruned-history check because the log was kept for it, and its changes must still find the
  entities they touch. The peer's acknowledgement would not do
  either: it shows that the peer saw the delete, not that it has left the entity deleted. So
  retention also requires every registered peer to be **current** (a pull completed within the
  freshness window and nothing from it unapplied), and a site that cannot reach its peer, or
  was restored and opened isolated, purges nothing until it is. Deleted content does remain
  inside
  **backups** until they are pruned, which is stated to the operator.
- **Expunge** is the same purge issued on demand (X-7), for a whole entity or for a single
  revision, version or attachment (X-6); it is described in the backup document.
- **A conversation** has no tombstone and is not purged by retention: its owner's delete is a
  purge issued at once, and an administrator may expunge one by identifier (X-8).
- **Derived data of superseded revisions** is collected at each site by its own predicate (G-6);
  see the pipeline document.
- **A decommissioned peer must be deregistered** (K-4). `alexandria replication deregister --peer
  <site>` is audited and releases that peer's hold on the log and on tombstones. A peer that is
  merely disabled or unreachable keeps holding, and the dashboard shows the age of the oldest
  change each peer is holding back. The command reports how many of the peer's changes have not
  been received and asks for confirmation. Afterwards the peer's replication requests are refused
  with a distinct answer, on which the peer fences itself read-only and alerts, so that its users
  do not go on writing into a stream nobody pulls. It returns by re-registration while the
  pruned-history check still passes, and otherwise only by being seeded, or by seeding this site
  from it. Which of the two is a question to ask first, since the seeded one loses what it alone
  holds: see [the backup
  document](backup-and-disaster-recovery.md#site-put-back-without-the-restore-tool). Registering it
  again asks for that where this site has pruned changes the peer may lack: it is refused until
  their number is acknowledged (K-4). Registering it again starts it with no report, so alerts and
  decisions that read one wait for the next exchange (K-4). Where either site was put back to an
  earlier state meanwhile and the two have parted, that exchange shows something: that the site has
  gone back, or, where the changes that would show it are pruned, only pruned history, which does
  not say so (I-10).

## Compatibility between versions

Replication is compatible across one minor version so sites can be upgraded one at a time. The rules
that make this true: a change whose payload carries a field the build does not know, or whose
`EntityType` or `Operation` it does not know, is **buffered, never dropped** (D-9), without stalling
the received cursor, and applied once the site is upgraded; the protocol version is exchanged on
every pull and a mismatch beyond one minor version pauses replication with an alert rather than
guessing. A message that reports an incarnation and does not say from where its sender serves that
stream is refused as malformed, or is an answer that cannot be read: every version has that, and
nothing is concluded from its absence (K-1).

The **rule version** of [convergence-rules.md](convergence-rules.md) is exchanged with it (P-9).
Projections are materialised on apply, so a release that changes a projection rule ships a
**re-projection step** that recomputes every projection from registers, sets and graphs; this is
possible because projections are pure functions, and it is the same full recomputation the harness
uses as its oracle. While the two sites run different rule versions the registers, sets and graphs
still replicate, the dashboards at both sites say that projections may differ until the second
site is upgraded, and **retention issues no purge at either site** until the versions agree,
since a purge is final and its conditions are projections. A release whose rule change touches
anything an access decision reads raises its minimum compatible rule version, and the handshake
then refuses a peer below it, which pauses replication until both sites are upgraded.

## Peer authentication and certificate rotation

Peers are registered by issuing certificate authority and subject, with an optional thumbprint
pin. A renewal under the same CA and subject therefore needs no coordinated re-registration; when
pinning is used, two thumbprints may be registered during a rotation window. When replication
shares port 443 with user traffic, client-certificate negotiation is enabled only for the
replication host name (per-SNI), so browsers are never prompted for a certificate.

## Testing strategy

`Alexandria.Replication.Tests` includes a deterministic simulation harness: two in-memory sites
with SQLite databases, a simulated network with controllable partitions and latency, and
property-based tests that apply random operations at random sites, heal the network, and assert
that all sites hold identical registers, sets, graphs and projections and identical derivation
selections for current sources, that every incremental projection equals a full recomputation, and
that every revision ever written and not purged is still reachable.

Every counterexample raised in review is a regression test. The list lives in one place, the
[case table](convergence-rules.md#cases) of the rules document, where each case names the rules it
exercises. Tests carry those rule identifiers as traits, and a meta-test fails the build when a
rule has no test or a test names a rule that does not exist. A separate PostgreSQL test drives the
sequence counter at its target write rate and freezes a lock holder. The harness is built
**before** the portal schema hardens, so that the rules shape the schema rather than the reverse.
