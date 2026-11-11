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

Every write transaction appends a `Change`:

| Field | Meaning |
|-------|---------|
| `Id` | UUID v7 |
| `OriginSiteId` | Site where the change was made |
| `OriginIncarnation` | Random 128-bit identifier of the origin site's current incarnation; a new one is allocated on every restore or seed |
| `Sequence` | Per-origin, per-incarnation, gap-free integer that increases in **commit order** |
| `Hlc` | Hybrid logical clock timestamp (48-bit physical milliseconds, 32-bit logical counter, site id, incarnation) taken under the same lock as `Sequence` |
| `CreatedAt` | Wall-clock time at the origin, informational only; every age-based decision (retention, lag, buffer age) uses this or the receiver's own clock, never the HLC |
| `EntityType`, `EntityId` | What was changed |
| `Operation` | `Create`, `Update`, `Delete` (tombstone, with observed heads), `Restore`, `AddRevision`, `AddMember`, `PublishGeneration`, `PublishEmbeddings`, `Purge` (hard deletion, final) and similar domain operations |
| `Payload` | JSON with the new state (for `Update`, the changed fields each with its own HLC) |
| `Dependencies` | Identifiers of entities this change requires to exist, live or tombstoned (the project of a new page, the parent page, the parents of a revision, the heads a delete observed, the source version of a chunk generation). Dependencies always name entities, never changes: a `PublishEmbeddings` is judged against the state of its generation row (see "Dependencies and apply order") |
| `ActorId` | Who did it |
| `BlobHashes` | Blobs the change references (document bytes, and the vector arrays of `PublishEmbeddings`); must be present before the change is applied, and are treated as live by the collector while the change sits in the buffer |

The log is the outbox: it is written in the same transaction as the domain rows, so a change is
never logged without its data or vice versa. Changes are **domain operations, not row diffs**, which
is what lets the receiving side apply them with the same handlers and conflict rules as local
writes.

Replicated references between entities (a page's requested parent, a revision's parents, a
dependency) are **not** database foreign keys: a tombstoned parent is purged after the retention
window without failing or mutating any child's register, and a change can be stored in the buffer
before the entity it names has arrived.

#### Sequence and HLC allocation

A database sequence or identity column is **not** suitable as a replication cursor: sequence
values are handed out in allocation order, not commit order, and rolled-back transactions leave
gaps. A puller that advanced past 42 would never see 41 if the transaction holding 41 committed
later.

`Sequence` is therefore allocated from a single `SiteCounter` row that each write transaction
updates under a row lock (`UPDATE ... RETURNING`, which both PostgreSQL and SQLite support). The
row lock is held until the transaction commits, so every writing transaction is serialised behind
the previous one; this guarantees that a change with sequence *n* is visible only after every
change below *n* is visible or rolled back, and a rollback re-uses nothing because the counter
update rolls back with it.

The **HLC is taken under the same lock** and is stamped on the change and on every register row
and field the transaction writes. This ties HLC order to commit order at the origin: a transaction
that started earlier but commits later gets the later HLC, so a local write never overwrites a
newer local value with an older timestamp, and local writes use the same compare-and-write rule as
the replication applier. Without this, two local transactions could leave the origin holding a
value that last-writer-wins at the peer would reject, and the sites would diverge.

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
  queue already bounds this, with `busy_timeout` as the limit.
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

Each site keeps an HLC that advances with the local clock and with every timestamp it receives.
This gives a total order of changes that respects causality (a change made after seeing another
always sorts later) while tolerating skew between site clocks.

An HLC is **never altered** once assigned: not on the change, not on the row, and not when the
receiving site advances its own clock. Altering either would make two sites hold different
timestamps for one write (and so disagree on every later last-writer-wins decision), or make the
receiver's next local write sort before a change it had already seen (and so be discarded as
superseded). Clock skew is handled instead by **deferring**: if a received change's physical time
is more than a configured bound (default 60 seconds) ahead of the receiver's wall clock, the
receiver stores that change in the buffer with reason `ClockSkew` without applying it, does not
advance the applied watermark past it, raises a clock-skew alert naming the origin, and retries on
later cycles until the local clock has caught up. Deferral is per change, but because an origin's
HLC is monotone every later change from that origin is at least as far ahead, so in practice the
whole remainder of the stream waits. Nothing is lost and nothing is rewritten. The harness includes
a site whose clock runs 90 seconds fast and asserts that no row ends with different HLCs at the two
sites and that no local follow-up write is dropped.

Deferral alone cannot handle a **large forward clock jump**. An HLC is monotone: once a site has
stamped a write while its clock was thirty days ahead, every later write from that site carries a
physical component at least that far ahead, however quickly the clock is corrected, and the peer
would defer that site's entire stream for thirty days. Two further rules therefore apply:

- **Origin-side guard.** Before stamping, a site compares its wall clock with its last committed
  HLC plus the time elapsed since that commit on a **monotonic clock that counts suspend**
  (`CLOCK_BOOTTIME` on Linux, biased interrupt time on Windows; `Stopwatch` alone stops during
  suspend on Linux). If the wall clock is ahead of that expectation by more than the skew bound,
  the site refuses the write, goes **read-only** and raises an alert. The elapsed-time evidence is
  stored beside `LastHlc` as the boot identifier and the boot-clock reading, so it survives a
  **service restart** within one boot and a plain restart needs nothing. It cannot survive a
  **reboot**, a power-off or a virtual-machine migration, and after one the wall clock is
  legitimately ahead of the last HLC by the length of the outage. Demanding an operator after every
  patch reboot would turn routine maintenance into a manual step, so when the monotonic evidence is
  gone the site accepts the new time **automatically if a second source corroborates it**: the
  operating system reports its clock synchronised (the kernel's synchronised flag on Linux, the
  Windows Time service status), or the peer's clock, returned on the replication handshake, agrees
  with the local wall clock within the skew bound. A site with no registered peer accepts the time
  with an audit event, since there is no stream to pin. Only when nothing corroborates (an
  unsynchronised clock and an unreachable peer) does the site stay read-only, until corroboration
  arrives, which clears the alert by itself, or an operator acknowledges it. A backward
  jump needs no guard: the HLC simply continues from its last value with the logical counter until
  wall time catches up. The 32-bit logical counter cannot overflow in practice (it allows four
  billion writes within one millisecond of physical time); if it ever does, the site stops writing
  with an alert rather than wrapping.
- **Receiver override.** When a stream is nonetheless deferred for longer than the operator is
  willing to wait, `alexandria replication accept-skew --origin <site>` applies the deferred changes
  **unaltered** and advances the receiver's HLC to them. Both sites then carry the same future
  physical component, which is safe for convergence, and the receiver's own clock is effectively
  ahead by that amount until wall time catches up. The command is audited and the alert explains
  the consequence.

Nothing else in the system interprets the HLC's physical component as a time: retention, the lag
metric and buffer ageing use `CreatedAt` or the receiver's own clock.

HLC is required from the first release, even on a single site, so that history written before a
second site exists is orderable when replication is enabled.

#### Incarnations and fencing

A site that is restored from a backup, or re-seeded, would otherwise re-issue sequence numbers
that its peers have already applied, and those peers would silently never pull the new changes.
Every restore or seed therefore allocates a **fresh random incarnation identifier**; cursors are
kept per `(OriginSiteId, OriginIncarnation)`, and a peer that sees a new incarnation starts it at
sequence 0. A random identifier rather than an incremented epoch means that restoring the same
backup twice produces two distinct incarnations, and nothing inside the snapshot needs to be
trusted to be unique. The incarnation is part of the HLC tie-breaker, so two incarnations of one
site never produce equal HLCs.

The `Site` row carries `CurrentIncarnation` with the HLC at which it was adopted
(`CurrentIncarnationHlc`), and `RetiredIncarnations`, a **grow-only map** from incarnation id to
`FenceSequence` that merges by taking the **maximum** fence for each incarnation. Every site
applies the same rules:

- **Fence is a high-water mark, not a rejection.** A change under a retired incarnation *I* with
  sequence at or below `FenceSequence(I)` is accepted from any holder, because changes are immutable
  and identified by `Id`; a change above the fence is rejected. Changes a restoring site still holds
  from its retired incarnation (made after the backup's cursor but before the backup) are therefore
  not lost.
- **Fences only rise.** Whenever a site learns of a retired incarnation *I*, from a pull response,
  a hint or a restore, it sets `FenceSequence(I)` to the maximum of the reported fence and its own
  `ReceivedSequence(I)`. This is what makes a restore performed while the link was down safe: the
  restoring site may only know the backup's counter, but the peer that applied later changes under
  *I* raises the fence to cover them when the link returns, and both sites then pull everything up
  to the converged fence.
- **Retired is final.** An incarnation present in `RetiredIncarnations` is never current, whatever
  its `CurrentIncarnationHlc`. The current incarnation of a site is the highest-HLC incarnation
  **not in the retired map**. Without this rule a later restore whose machine clock was slow would
  adopt an HLC lower than the earlier restore's, and the earlier incarnation would be both retired
  (by the later restore) and current (by HLC), leaving the site with no writable incarnation.
- **One current incarnation per site, by HLC among the non-retired.** When a site sees a
  `CurrentIncarnation` for a peer with a higher `CurrentIncarnationHlc` than the one it holds, it
  adopts the new one and **automatically retires the superseded incarnation** with a fence equal
  to its own `ReceivedSequence` for it. An incarnation a site learns of that is *already*
  superseded when first seen (it never becomes current there) is retired at once with the same
  fence. Two concurrent restores from one backup therefore converge: the second restore's
  incarnation supersedes the first, the first is retired by the peer with a fence covering what the
  peer received, and the second restore pulls the first's changes up to that fence like any other
  retired stream. A restore that can reach the peer merges the peer's reported
  `CurrentIncarnationHlc` values into its own HLC **before** adopting, so a slow machine clock
  cannot produce an adoption HLC below one the peer already holds. The **evaluation order** on
  every incarnation update is fixed, because "superseded" must be judged only among incarnations
  that are not retired: (1) merge the incoming `RetiredIncarnations` into the local map by per-key
  maximum fence; (2) remove every key of the merged map from the set of candidate incarnations for
  that site; (3) among the remaining candidates, the one with the highest
  `(CurrentIncarnationHlc, IncarnationId)` is current and every other remaining candidate is
  retired with `FenceSequence = ReceivedSequence`. Without step 2 first, a second restore on a
  slow clock that explicitly retired the first restore's incarnation would itself be judged
  "already superseded" by that incarnation's higher HLC and retired too, leaving the site with no
  current incarnation.
- **Retired streams are ordinary streams.** In every replication cycle, not only during a restore,
  a site pulls every incarnation it knows for every site, including its own retired incarnations
  held by the peer, up to that incarnation's fence. A retired stream whose applied watermark has
  reached its fence is complete and costs nothing per cycle. Its `ReplicationCursor` row is **never
  pruned**: the retired map is grow-only, so a site that forgot the cursor would read the fence,
  find no cursor, treat its received sequence as zero and re-pull the stream from the start in
  every cycle, failing the pruned-history check each time. A cursor row is a few dozen bytes and
  there is one per restore or seed in the lifetime of a deployment; keeping it means a complete
  stream is a no-op until its fence rises above the received sequence, at which point the pull
  resumes from where it stopped.
- **Self-fencing.** A running instance that learns its incarnation has been retired (from a pull
  response or a hint) immediately goes read-only, stops publishing changes and raises an alert, so
  a stale instance that comes back after a restore cannot keep accepting writes that the peer
  discards. Adopting a new incarnation is an audited event; a plain restore is **isolated by
  default**, so a restore drill into a scratch environment cannot fence production by accident.

### Last-writer-wins registers and projections

Every mutable row carries `UpdatedHlc`, the HLC of the write that last changed it. Entities whose
fields are merged independently also carry a per-field HLC map. The applier (and every local
write) compares the incoming HLC with the stored one and only writes if the incoming value is
newer; otherwise the incoming change is recorded as superseded. A register therefore always holds
the **requested** value with the highest HLC, regardless of arrival order.

Some registers cannot all be honoured at once, and some structures depend on a graph rather than a
single value. Alexandria **never repairs registers or graphs in place**; a local repair would
depend on the intermediate state a site happened to pass through and would make sites diverge.
Instead each site keeps the registers and graphs as written and computes **materialised
projections** from them with deterministic rules. Because the inputs converge and each rule is a
pure function of the inputs, the projections converge too. Tombstoned entities are excluded from
every projection except key allocation (a deleted project keeps its key until it is purged), and
hard deletion is itself a **replicated, final `Purge`** recorded in a grow-only set
([ADR-0016](decisions/ADR-0016-replicated-purge.md)), so the moment at which a site's retention
job runs can never make projections diverge.

| Projection | Inputs | Rule |
|------------|--------|------|
| **Page tree** (`Page.ParentPageId`) | `Page.RequestedParentId` registers, page liveness, page `ProjectId` | A requested parent is *effective* only if it exists, is live and is in the same project as the page; otherwise the page is materialised at its own project's root and flagged. Walk from each page up effective parents. If the walk enters a cycle, the cycle member whose parent register has the **highest HLC** (ties by lowest page id) is materialised at the root and flagged, and the walk is repeated. Each page has exactly one parent register, so cycles are disjoint and the rule terminates. A flagged page keeps its register; an editor re-parents it by writing a new register value. |
| **Project key** (`Project.Key`) | `Project.RequestedKey` registers of every project that has not been purged, live or deleted | Keys are allocated **sequentially over the whole keyspace** in the order of the key registers' HLCs: each project that has not been purged, **live or deleted**, taken in that order, receives its requested key if no earlier allocation holds it, otherwise the first of `<key>-2`, `<key>-3`, ... that no earlier allocation holds. A project that explicitly requests `ops-2` after two projects requested `ops` therefore becomes `ops-2-2`, so generated suffixes never collide with requested keys and the projection is both deterministic and unique. A deleted project **keeps its key until it is purged**, so deleting the first `ops` does not promote `ops-2` and restoring it does not demote anything: a key never moves between projects because of a delete or a restore, only when the holder is purged or renamed, both of which are replicated and ordered. The owner of a suffixed project is told only that the key was taken. Project keys are the only unique natural key in the system. |
| **Current revision** (`Page.CurrentRevisionId`, `Document.CurrentVersionId`) and **conflict flag** | The revision graph: every `PageRevision` with its `ParentRevisionId` and `MergedFromRevisionIds` | *Heads* are revisions that no other revision names as a parent or merged-from. The current revision is the head with the highest HLC; the page is in conflict when there is more than one head. A merge revision that names all current heads as parents (one parent plus any number of merged-from) resolves the conflict at every site by construction, regardless of the order in which revisions arrive. The same rule applies to document versions. Neither the current pointer nor the flag is a stored register. |
| **Liveness** (`Page.IsDeleted`, `Document.IsDeleted`) | The **grow-only set** of delete records `Deletes = {(DeletedHlc, DeletedHeads)}`, the restore register `RestoreHlc`, and the revision graph | Each `Delete` adds a record with its HLC and the set of revision heads the deleting site could see (`DeletedHeads`); those heads are dependencies of the `Delete` change, so the rule is never evaluated over a graph that lacks them. Let *D* be the records with `DeletedHlc > RestoreHlc`. Two projections follow. `IsDeleted`: *D* is non-empty **and** every current head is in the union of the `DeletedHeads` of *D*. `IsDeleteConflicted` (the "deleted while someone was editing" banner): *D* is non-empty and the entity is **not** deleted. Records are unioned, not last-writer-wins, so two users who delete concurrently at the two sites (each observing a different concurrent head) together cover both heads and the page is deleted, as both intended. A revision no deleter saw (a concurrent edit during a partition) is never silently destroyed: the entity stays live and carries the banner, and the editor may delete again (observing the new head) or keep it. **Only `Restore` writes `RestoreHlc`.** An `AddRevision` that arrives by replication never touches it, so a concurrent partition edit always produces `IsDeleted = false, IsDeleteConflicted = true` rather than silently emptying *D*; the banner's "keep" action, and a save made through the UI on an entity the user can see is deleted or conflicted, write `RestoreHlc` in the same transaction as the revision, which empties *D* and clears both projections. Metadata changes (position, labels, title) never affect liveness, so a concurrent drag-reorder cannot resurrect a deleted page. The rule is a pure function of the set, the register and the graph, so it is independent of arrival order and of clock skew between the deleter and the editor. |
| **Project liveness** (`Project.IsDeleted`) and **unseen-content flag** (`Project.HasUnseenContent`) | The grow-only set `Project.Deletes = {(DeletedHlc, ObservedWatermarks)}`, the restore register `RestoreHlc`, the origin coordinates `(OriginSiteId, OriginIncarnation, Sequence)` that every replicated row records for the change that created it, and the coordinates each page's and document's `ProjectId` register records for the change that last wrote it | A project has no revision graph, so each `DeleteProject` records instead the deleting site's **applied watermark per origin incarnation** at the moment of deletion (its own sequence for its own stream). Let *D* be the records with `DeletedHlc > RestoreHlc`. `IsDeleted`: *D* is non-empty. `HasUnseenContent`: *D* is non-empty and some live content of the project has **membership coordinates** above the highest watermark in *D* for that origin incarnation, meaning no deleter had seen it in this project. Membership coordinates are: for a page or document, the coordinates of the change that last wrote its `ProjectId` register, so a **move into the project** counts as unseen content exactly like a creation; for a revision, version or attachment, its own creation coordinates, so a revision or attachment added during the partition to a page that already lived in the project is unseen too. Both projections are pure functions of the records and the rows, so the two sites agree whichever arrived first; the earlier rule ("content that *arrives into* a deleted project") depended on arrival order, and a rule over creation coordinates alone would have let a project deletion consume a page moved into it concurrently, since the page's creation preceded the deleter's watermark. While `HasUnseenContent` stands, hard deletion by retention is withheld and the dashboard shows the project; an Admin either restores it (writes `RestoreHlc`) or confirms the deletion, which appends a new record whose watermarks cover the content. Watermarks for an incarnation the record does not name are treated as zero, so content from an incarnation the deleter never heard of is unseen by definition. |
| **Active derivation generation** | The `DerivationGeneration` rows for a source | See [document-pipeline.md](document-pipeline.md#derivation-generations). |

Pages have **no slug uniqueness**: page URLs are id-based (`/p/{id}/{slug}` with the slug cosmetic),
so renames, moves, undeletes and displacements never flip another page's URL and no slug
projection is needed ([ADR-0014](decisions/ADR-0014-id-based-page-urls.md)).

Projections are recomputed incrementally on apply and are what the UI, URLs and search use. The
simulation harness asserts equality of registers, graphs **and** projections across sites after
random operation sequences, including the known counterexamples (transient cycles created across
a partition; a key created, renamed and concurrently reused; a merge revision arriving at a site
whose current head differs from the merge's first parent; a delete concurrent with an unseen
revision; two concurrent deletes each observing a different head; a replicated revision arriving
after a delete, which must raise the banner and not clear it; a project deleted at one site after
content was created at, moved to, or attached within it at the other, delivered in both orders;
requested keys `ops`, `ops` and `ops-2` through creation, rename, deletion and restoration in
different delivery orders; the chunking configuration changed differently at both sites during a
partition).

### Dependencies and apply order

Ordering is guaranteed per origin only. Even with two sites, a change can arrive before an entity
it needs: a page created at B inside a project that A created, replayed to a restored A before A
has caught up on B's stream. Every change therefore lists its `Dependencies`, and the applier
**buffers** a change whose dependencies are absent instead of failing or applying it against a
placeholder.

- A dependency is satisfied by an entity that exists **live or as a tombstone**; otherwise an edit
  to a child of a deleted parent would buffer for ever.
- A revision's parent and merged-from revisions are dependencies, so a merge revision that arrives
  before one of its parents is buffered until the parent arrives and the heads projection is never
  computed over a partial graph. The heads a `Delete` observed are dependencies of the delete for
  the same reason.
- A `PublishEmbeddings` depends on **generation state**, never on a change identifier: it is
  applicable when the `DerivationGeneration` row it names exists and either holds the same
  `OutputHash` (apply) or was published by the **origin site of the source**, whose publication is
  final, so a differing hash is a losing text (discard). In every other case (no row yet, or a row
  from a non-origin site whose hash differs) the set is **buffered** until the row changes. The
  condition is a function of retained rows alone, so it is satisfiable at a seeded site, which
  receives generation rows but no change log, and after the log is pruned; a dependency on the
  `PublishGeneration` change's identifier, as the sixth round specified, would have left embeddings
  buffered for ever at a seeded site and reseeding would have reproduced the gap. The rule still
  closes the replay case: a restored site replaying the peer's stream before its own holds the
  peer's (non-origin) losing generation when the peer's embeddings of the *winning* text arrive,
  buffers them, replays its own winning generation and then applies them.
- A **purged** entity satisfies a dependency too: its entry in the replicated purge set proves it
  existed, so a change is never buffered waiting for something that was hard-deleted. A change
  whose own entity, or the entity that owns it (the page of a revision or attachment, the document
  of a version, the source of a generation), is purged is a recorded no-op, because purged is
  final. A change that merely *refers* to a purged entity (a page moved into a purged project, a
  requested parent that was purged) is applied, and the projections treat the reference as
  ineffective: the page goes to the root, and content whose project is purged is **orphaned**,
  visible only to System Administrators on the dashboard until one moves it to a project or
  expunges it. Both outcomes are functions of replicated state, so both sites reach them.
- Buffered changes are retried as further changes arrive. A change buffered longer than a bound
  (default 24 hours) is reported on the dashboard with the missing identifiers; with purged
  entities handled above, a dependency that never arrives means lost history, and the operator is
  told to reseed the lagging site, which is the give-up outcome.
- Changes with an unknown `EntityType` or `Operation` (a peer on a newer minor version), and
  changes deferred for clock skew, are buffered the same way.
- The blobs a buffered change names are **live** to the garbage collector for as long as the change
  is buffered, and every apply, including a retry from the buffer, re-checks that the blobs are
  present and re-fetches any that are missing under a pin before writing. A prefetch pin alone is
  too short-lived to protect a change buffered for a day.

Buffering must never stall the stream. The puller therefore keeps **two cursors per origin
incarnation**: the *received* cursor advances past every change that is durably stored, whether
applied or written to `BufferedChange`, and is what the next pull uses; the *applied* watermark is
the highest sequence below which nothing is buffered, and is what lag, acknowledgements and
retention use. One buffered change cannot stop later changes from being fetched. The harness
includes a test with one permanently buffered change followed by more than a batch of later
changes.

### Peer protocol

Replication is **pull-based** over HTTPS with mutual TLS. Pulling is simpler to secure (the puller
only needs outbound access), resumable, and works across firewalls that allow one direction.

1. A site keeps a `ReplicationCursor` per `(OriginSiteId, OriginIncarnation)` with the received
   cursor and the applied watermark, for current and retired incarnations alike.
2. On each cycle (default every 10 seconds, plus immediately on a "changes available" hint from a
   peer) it calls `GET /replication/changes?origin={site}&incarnation={id}&after={received}&limit=N`
   on its peer for every incarnation it knows. The request also carries the puller's applied
   watermarks, which the origin stores as the peer's acknowledgement for retention purposes. The
   response lists every incarnation the origin knows for each site, with `CurrentIncarnationHlc`
   and the fence map, so the puller learns about new, superseded and retired incarnations and
   merges the fences by maximum. A separate, read-only `GET /replication/incarnations` returns the
   same incarnation list **without** recording anything about the caller; it is what an isolated
   restore uses, so that asking does not announce a new incarnation or acknowledge anything.
3. For each batch, it fetches missing blobs with `GET /replication/blobs/{hash}` (resumable with
   `Range`), verifies the hash, and stores them under a **prefetch pin** so that garbage collection
   cannot remove a blob between the presence check and the apply (see the blob store rules in
   [backup-and-disaster-recovery.md](backup-and-disaster-recovery.md#garbage-collection-barrier)).
4. It applies the changes in `Sequence` order per origin inside a transaction, buffering those with
   unmet dependencies or excessive clock skew, and advances the received cursor. Application is
   idempotent (changes already seen by `Id` are skipped), so a crash mid-batch is safe.
5. It records lag per origin (`now - CreatedAt of the change at the applied watermark`) for the
   dashboard.

Hints are a best-effort `POST /replication/hint` from the writer to its peers, so the usual
inter-site latency is a few seconds rather than the polling interval.

#### Apply mode

Replicated changes are applied through the domain handlers in **replication mode**: the handlers
validate structure and run register and projection rules but do not evaluate the actor's
permissions, because the membership that authorised the change at the origin may itself arrive
later in the stream. Permission enforcement happens once, at the origin, for the user who made the
change. Peers authenticate with mutual TLS and are fully trusted to replicate; a compromised peer
is a compromised site.

### Seeding a new or rebuilt site

Seeding is **not** a replay of the change log from the beginning, because the log is pruned (see
retention). A seed is:

1. A consistent **seed export** taken at the peer: a dump of the replicated tables only (no
   site-local tables, no key ring, no configuration), plus the list of referenced blobs, plus the
   cursors the new site must start from: the exporter's applied watermarks for every other
   incarnation **and the exporter's own `SiteCounter` value for its own current incarnation**, since
   the export contains the effect of every change the exporter made up to that point. Without the
   latter the new site's cursor for the exporter's stream would start at 0 and fail the
   pruned-history check at once. A seed export is deliberately not the same artefact as a backup,
   because a backup contains the peer's site-local state (its tokens, settings, hosts, jobs and
   keys), none of which may be copied into another site.
2. Restore of that export at the new site, with a fresh `SiteId` (new site) or a fresh
   incarnation (rebuilt site), and the new site's own site-local tables initialised empty. A
   rebuilt site therefore loses its previous personal access tokens, user preferences, host
   registrations and rendered-document cache, and the tool says so.
3. Incremental catch-up from the export's watermarks using the normal pull protocol, with
   dependency buffering, followed by site-local rendering of documents on demand.

`alexandria site seed --from <peer>` performs all three steps. The full restore state machine,
including what happens when required history has been pruned, is in
[backup-and-disaster-recovery.md](backup-and-disaster-recovery.md#restore-state-machine).

### What replicates

See the table in [data-model.md](data-model.md#replicated-versus-site-local-tables). In short:
content, directory-independent identity and project membership, conversations, model profiles,
global settings and audit events replicate. Directory-derived group membership, job queues,
ingestion state, full-text indexes, rendered-document cache, replication cursors, backups and
site-specific settings do not. Directory group *principals* are created through a replicated
`Create` (idempotent, since their ids are derived), so a `ProjectMembership` that names a group can
always be satisfied at the peer.

Derived data replicates as immutable **derivation generations** (`PublishGeneration`) and
**embedding sets** (`PublishEmbeddings`, one change per generation and embedding space, whose
vector array travels as a blob named in `BlobHashes` rather than as JSON in the payload), described
in [document-pipeline.md](document-pipeline.md#derivation-generations). Embeddings are keyed by an
immutable embedding-space identity; the set of spaces each site serves is a replicated attribute
of the `Site` row, written in the same transaction as the site's cut-over or retirement of a space,
and re-asserted from the site's own local state with a fresh HLC after a restore (a peer's newer
register value must not describe what the restored site serves). It is a hint for the embedding
reconciler described in the pipeline document, not a promise: a site never waits indefinitely for
vectors from its peer. Three deterministic rules keep derived data convergent regardless of arrival
order: where two sites publish the **same generation id with different output hashes**, the
publication from the origin site of the source wins (ties by lowest site id), the loser's chunks
are replaced and any embeddings derived from them are discarded, and an alert names the source;
every `PublishEmbeddings` carries the `OutputHash` of the chunks it embedded and is judged only
against a generation row that holds that hash or was published by the source's origin site
(buffered otherwise, a condition satisfiable from seeded state), so vectors of a losing text can
never be kept against the winning chunks and vectors of the winning text are never discarded for
arriving before it; and where two sites embed the same chunk
in the same space from the winning text, the row from the origin site of the source wins, ties by
lowest site id. **Rendered views** of documents (reading-view HTML, extracted images) are
site-local derived data, produced on demand at each site; they are not replicated.

## Conflict handling

Conflicts only arise when the same entity is changed at two sites before either has seen the
other's change. The rules, per entity kind:

| Entity | Rule | Result |
|--------|------|--------|
| Page content and document versions | Revisions and versions are append-only. Current and conflict are projections over the revision graph (rule above). | Nothing is lost. Editors see a banner with a three-way merge view; resolving creates a merge revision naming all heads, which clears the flag at every site. |
| Page tree (parent, position), titles, document metadata | Last-writer-wins registers by per-field HLC; the tree is a projection of the parent registers (rule above). | Deterministic at both sites; a page displaced by the cycle rule or by an ineffective parent is flagged for re-parenting. |
| Project key | Last-writer-wins register; the visible key is a projection (rule above). | No create is lost. |
| Delete versus edit | Liveness is the projection above over the set of delete records with observed heads, the restore register and the revision graph. | A delete that never saw a concurrent revision leaves the entity live and flagged; deletes that together saw every head delete; metadata changes never undelete. Deletions are soft and reversible from the history view. |
| Project delete versus concurrent content | Project liveness and the unseen-content flag are the projection above over the set of delete records with observed watermarks, the restore register and the origin coordinates of the project's content. | The content is **not** destroyed: at both sites, whichever change arrived first, the project is flagged as "deleted with unseen content", hard deletion by retention is withheld while the flag stands, and an Admin either restores the project or confirms the deletion with a record that covers the content. |
| Cross-project page move | The moved page's `ProjectId` register changes and records the coordinates of the moving change, so the destination project's unseen-content projection sees the move; its descendants keep their own `ProjectId` registers. | Descendants whose requested parent is now in another project become displaced roots in the old project and are flagged, by the tree rule. The UI moves a subtree by writing every descendant's register in one transaction, so the flag appears only when a concurrent edit at the peer added a child during the move. |
| Membership and roles | Last-writer-wins by HLC per (project, principal). | Audit log retains both changes. |
| Conversations and messages | Append-only; messages interleave by HLC. | Never conflicts. |
| Blobs | Content-addressed and immutable. | Never conflicts. |
| Purge versus anything | `Purge` adds the entity to a grow-only set; **purged is final**, whatever the HLCs. | A restore, edit or late change to a purged entity is a recorded no-op at both sites; a reference to one is ineffective by projection. Two sites purging the same entity is idempotent. |
| Derivation generations and embeddings | Immutable and identified by their inputs; origin-wins rules for output-hash mismatch and duplicate vectors. | Converges without arrival-order dependence. |
| Global settings | Last-writer-wins by HLC per key. | - |

Because the HLC embeds the site id and incarnation as final tie-breakers, every mutable row stores
the HLC it was last written with, and every materialised structure is a pure projection of
registers and graphs, every site reaches the same state for the same set of changes without
talking to each other; convergence does not depend on the order in which changes arrive.

Counters are never replicated as values (they do not converge under LWW); anything that looks like
a count is derived by query at each site.

## Behaviour during a partition

| Situation | Behaviour |
|-----------|-----------|
| Link down | Each site serves all reads and writes from its own data. The dashboard shows the peer as unreachable and lag growing. Users with a session are unaffected. New logins depend on directory availability at that site (see below). |
| Directory unreachable from a site | Kerberos and LDAPS logins at that site fail with a clear message; existing sessions continue with their cached group membership; local break-glass accounts still work. A domain controller on each site's subnet is a deployment prerequisite precisely so that this does not coincide with a link failure. See [identity-and-permissions.md](identity-and-permissions.md#directory-availability). |
| Clock skew beyond the bound | Changes from the fast origin are buffered, not applied and not altered, until local time catches up; an alert names the origin. A site whose own clock jumps forward while running refuses writes; after a reboot it accepts the new time by itself when the operating system's time synchronisation or the peer's clock corroborates it, and waits for an operator only when nothing does. An operator can accept a deferred stream unaltered with `replication accept-skew`. |
| Link restored | Sites exchange the backlog and merge incarnation fences; flagged conflicts appear for the pages involved (typically few: both sites had to edit the same page during the outage). |
| Site completely lost | Users switch to the other site's address (they must be told the address; sessions and unsaved edits at the lost site are gone). Restore the lost site from backup or seed it from the surviving peer. The surviving peer holds every change the lost site had replicated before failure; changes made at the lost site after its last successful sync and before its failure are lost unless they are in a backup (this is the replication-lag RPO). |
| Site restored while the link is down | The restore can open the site in **degraded** mode with replay pending, on operator acknowledgement; with a fresh incarnation and LWW this behaves like an ordinary partition, and the fence for the retired incarnation rises to cover whatever the peer received when the link returns. |
| Permission revoked during partition | Takes effect at the other site when the link returns. Documented and accepted; see the permissions document. |

## Three or more sites

Dependency buffering already handles out-of-order arrival across origins. What is deferred is
**transitive forwarding** (a site relaying changes it holds from a third origin) and the
retention bookkeeping for more than one peer. Until that is implemented, a deployment is two
sites.

## Bandwidth and retention

- Change payloads are small; blobs dominate. Blobs are transferred once per site, with resumable
  ranges, and the sync cycle can be rate-limited per peer for slow links.
- The change log is retained until every registered peer has acknowledged it (applied watermarks
  are reported with every pull) **and** a minimum age has passed (default 90 days, measured by
  `CreatedAt`). A peer that is unreachable for longer than the retention window must be re-seeded,
  which the dashboard warns about well in advance. The same rule applies to a site's stored copies
  of its **peer's** changes: they are kept for the minimum age and, for a retired incarnation of the
  peer, until the peer's cursor for that retired stream has reached the fence, because the peer
  replays its own retired streams from these copies after a restore.
- A blob is live while any **unpruned `Change` row** names it in `BlobHashes`, whatever the
  change kind, in addition to the entity references. For the vector blobs of `PublishEmbeddings`
  this means a blob stays until the change row is pruned **and** no `Embedding` row
  (`VectorBlobHash`) of that generation and space remains. Relying on the `Embedding` rows alone
  would let a site that retired a space or replaced a losing generation sweep a vector blob while
  the change naming it was still being served to a peer or a restoring site, which would then fail
  to fetch it. The cost is bounded by change retention and is small: vectors are kilobytes per
  chunk against documents of megabytes.
- **Tombstones follow the same two conditions as the log, and hard deletion is a replicated
  operation.** A deleted entity is purged only when every registered peer's applied watermark has
  passed its latest delete record **and** the minimum age has passed since that delete (default 90
  days, by `CreatedAt`); it must also be deleted by projection, not delete-conflicted and, for a
  project, without unseen content. Age alone would not do: a peer back from a long partition passes
  the pruned-history check because the log was kept for it, and its changes must still find the
  entities they touch. When the conditions hold, the retention job at either site issues a
  **`Purge` change** naming the entity (for a project, each page and document in it and then the
  project), which replicates and is final; see [ADR-0016](decisions/ADR-0016-replicated-purge.md).
  The earlier "plus the backup retention period" term is dropped: a backup older than the peer's
  retained log cannot rejoin by replay anyway (restore step 3), a backup inside the window
  receives the delete and the purge from the log, and with monthly backups kept for a year the term
  held deleted content on disk for about fifteen months. Deleted content does remain inside
  **backups** until they are pruned, which is stated to the operator.
- **Expunge** is the same `Purge` issued on demand by a System Administrator, without waiting for
  acknowledgement or age, for content that must be removed promptly; it is described in the backup
  document.

## Compatibility between versions

Replication is compatible across one minor version so sites can be upgraded one at a time. The
rules that make this true: unknown payload fields are ignored; a change with an unknown
`EntityType` or `Operation` is **buffered, never dropped**, without stalling the received cursor,
and applied once the site is upgraded; the protocol version is exchanged on every pull and a
mismatch beyond one minor version pauses replication with an alert rather than guessing.

## Peer authentication and certificate rotation

Peers are registered by issuing certificate authority and subject, with an optional thumbprint
pin. A renewal under the same CA and subject therefore needs no coordinated re-registration; when
pinning is used, two thumbprints may be registered during a rotation window. When replication
shares port 443 with user traffic, client-certificate negotiation is enabled only for the
replication host name (per-SNI), so browsers are never prompted for a certificate.

## Testing strategy

`Alexandria.Replication.Tests` includes a deterministic simulation harness: several in-memory sites
with SQLite databases, a simulated network with controllable partitions and latency, and
property-based tests that apply random operations at random sites, heal the network, and assert
that all sites hold identical registers, identical graphs, identical projections and identical
derivation selections, and that every revision ever written is still reachable. Specific
regression tests cover: out-of-order commits against the sequence counter and HLC; a site clock 90
seconds fast; a site clock that jumps thirty days forward (the guard refuses the write) and a
deferred stream accepted with the override; restore with a fresh incarnation, including restoring
the same backup twice, two concurrent restores, a second restore on a machine whose clock is
behind the first, and a restore performed while the link is down followed by reconnection; a
second restore on a slow clock that explicitly retires the first restore's incarnation, which
must leave exactly one current incarnation; a retired incarnation's unreplicated backup changes
reaching the peer under the fence; a retired stream whose fence rises after its cursor was
complete, and a complete retired stream that must not be re-pulled in later cycles once both sites
hold the same fence; a stale instance self-fencing; LWW with
changes delivered in reverse order; one permanently buffered change followed by more than a batch
of later changes; a buffered change whose blob is condemned while it waits; the transient
page-tree cycle created across a partition with all delivery permutations; a requested parent that
is deleted or moved to another project; the key created, renamed and concurrently reused; a merge
revision arriving before one of its parents; a delete concurrent with an unseen revision, in both
delivery orders and with the delete later than the edit; two concurrent deletes observing
different heads; a replicated revision arriving after a delete raising the banner without clearing
it, and the banner's keep action clearing it; content created at the peer in a concurrently
deleted project, delivered in both orders, with the unseen-content flag identical at both sites and
cleared by a confirming delete; a restored site receiving its own page before the peer's project;
a seed export's cursor for the exporter's own stream; derivation generations, output-hash
mismatches and embeddings of a losing text delivered in opposite orders; and a restored site
replaying the peer's embeddings of the winning text before its own winning generation, which
must buffer them rather than discard them; a generation published, its change-log entry pruned,
another site seeded, and embedding catch-up completing there from generation state alone; a page
and a document moved into a concurrently deleted project, and an attachment added to a page in one,
in both delivery orders; the chunking configuration changed differently at both sites during a
partition, with both derivations kept distinct and activation following the winning configuration;
and requested keys `ops`, `ops` and `ops-2` with creation, rename, deletion and restoration in
different delivery orders, including deleting and restoring the first holder, which must move no
key; a purge delivered before and after a late edit, a restore and a move that touch the purged
entity, with identical results; a page moved into a project that is purged meanwhile, orphaned at
both sites; the same entity purged at both sites; a reboot longer than the skew bound with and
without corroboration of the new time, and a service restart within one boot. A separate
PostgreSQL test drives the sequence counter at its target write rate and freezes a lock holder.
This harness is built **before** the portal schema hardens, so that
the replication rules shape the schema rather than the reverse.
