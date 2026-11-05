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
- The second site also spreads load: users are directed to the site on their own subnet (by the
  address they are given, or by a split-horizon DNS name per subnet), so each site serves roughly
  its own population and either can absorb the whole load when the other is down.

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
| `Hlc` | Hybrid logical clock timestamp (physical milliseconds, logical counter, site id, incarnation) taken under the same lock as `Sequence` |
| `EntityType`, `EntityId` | What was changed |
| `Operation` | `Create`, `Update`, `Delete` (tombstone, with observed heads), `Restore`, `AddRevision`, `AddMember`, `PublishGeneration`, `PublishEmbeddings` and similar domain operations |
| `Payload` | JSON with the new state (for `Update`, the changed fields each with its own HLC) |
| `Dependencies` | Identifiers of entities this change requires to exist, live or tombstoned (the project of a new page, the parent page, the parents of a revision, the source version of a chunk generation) |
| `ActorId` | Who did it |
| `BlobHashes` | Blobs the change references (document bytes, and the vector arrays of `PublishEmbeddings`); must be present before the change is applied |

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

The **HLC is taken under the same lock**, as the last step before commit, and is stamped on the
change and on every row and field the transaction wrote. This ties HLC order to commit order at
the origin: a transaction that started earlier but commits later gets the later HLC, so a local
write never overwrites a newer local value with an older timestamp, and local writes use the same
compare-and-write rule as the replication applier. Without this, two local transactions could
leave the origin holding a value that last-writer-wins at the peer would reject, and the sites
would diverge.

The cost is that write transactions must stay short: the counter is taken as the **last**
statement before commit, batch operations (ingestion, replication apply) group many rows under
one change where the domain allows it, and lock wait time is a metric on the dashboard. The
simulation harness includes a test that commits transactions out of allocation order to guard the
invariant.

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
receiver stores the batch in the buffer without applying it, does not advance the applied
watermark past it, raises a clock-skew alert naming the origin, and retries on later cycles until
the local clock has caught up or the origin's clock has been corrected. Nothing is lost and nothing
is rewritten; replication from that origin simply waits for time to pass. The harness includes a
site whose clock runs 90 seconds fast and asserts that no row ends with different HLCs at the two
sites and that no local follow-up write is dropped.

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
`(FenceSequence, FenceHlc)` that merges by taking the **maximum** fence for each incarnation. Every
site applies the same rules:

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
- **One current incarnation per site, by HLC.** When a site sees a `CurrentIncarnation` for a peer
  with a higher `CurrentIncarnationHlc` than the one it holds, it adopts the new one and
  **automatically retires the superseded incarnation** with a fence equal to its own
  `ReceivedSequence` for it. Two concurrent restores from one backup therefore converge: the
  second restore's incarnation supersedes the first, the first is retired by the peer with a fence
  covering what the peer received, and the second restore pulls the first's changes up to that
  fence like any other retired stream.
- **Retired streams are ordinary streams.** In every replication cycle, not only during a restore,
  a site pulls every incarnation it knows for every site, including its own retired incarnations
  held by the peer, up to that incarnation's fence. A retired stream whose applied watermark has
  reached its fence is complete and is pruned by retention like any other.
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
every projection, so site-local purge timing cannot change a projection.

| Projection | Inputs | Rule |
|------------|--------|------|
| **Page tree** (`Page.ParentPageId`) | `Page.RequestedParentId` registers, page liveness, page `ProjectId` | A requested parent is *effective* only if it exists, is live and is in the same project as the page; otherwise the page is materialised at its own project's root and flagged. Walk from each page up effective parents. If the walk enters a cycle, the cycle member whose parent register has the **highest HLC** (ties by lowest page id) is materialised at the root and flagged, and the walk is repeated. Each page has exactly one parent register, so cycles are disjoint and the rule terminates. A flagged page keeps its register; an editor re-parents it by writing a new register value. |
| **Project key** (`Project.Key`) | `Project.RequestedKey` registers, project liveness | Among live projects requesting the same key, the one whose key register has the **lowest HLC** keeps it; the others are shown with a numeric suffix in HLC order (`-2`, `-3`). The owner of a suffixed project is told only that the key was taken. Project keys are the only unique natural key in the system. |
| **Current revision** (`Page.CurrentRevisionId`, `Document.CurrentVersionId`) and **conflict flag** | The revision graph: every `PageRevision` with its `ParentRevisionId` and `MergedFromRevisionIds` | *Heads* are revisions that no other revision names as a parent or merged-from. The current revision is the head with the highest HLC; the page is in conflict when there is more than one head. A merge revision that names all current heads as parents (one parent plus any number of merged-from) resolves the conflict at every site by construction, regardless of the order in which revisions arrive. The same rule applies to document versions. Neither the current pointer nor the flag is a stored register. |
| **Liveness** (`Page.IsDeleted`, `Document.IsDeleted`) | The delete register `(DeletedHlc, DeletedHeads)`, the restore register `RestoreHlc`, and the revision graph | A `Delete` records the HLC and the set of revision heads the deleting site could see (`DeletedHeads`). The entity is deleted **if and only if** `DeletedHlc > RestoreHlc` **and** every current head is in `DeletedHeads` or is an ancestor of one. A revision the deleter never saw (a concurrent edit during a partition) is therefore never silently destroyed: the entity stays live and is flagged for the editor, who may delete again (observing the new head) or keep it. A later `Restore` or a new revision clears the deletion. Metadata changes (position, labels, title) never affect liveness, so a concurrent drag-reorder cannot resurrect a deleted page. The rule is a pure function of the registers and the graph, so it is independent of arrival order and of clock skew between the deleter and the editor. |
| **Active derivation generation** | The `DerivationGeneration` rows for a source | See [document-pipeline.md](document-pipeline.md#derivation-generations). |

Pages have **no slug uniqueness**: page URLs are id-based (`/p/{id}/{slug}` with the slug cosmetic),
so renames, moves, undeletes and displacements never flip another page's URL and no slug
projection is needed ([ADR-0014](decisions/ADR-0014-id-based-page-urls.md)).

Projections are recomputed incrementally on apply and are what the UI, URLs and search use. The
simulation harness asserts equality of registers, graphs **and** projections across sites after
random operation sequences, including the known counterexamples (transient cycles created across
a partition; a key created, renamed and concurrently reused; a merge revision arriving at a site
whose current head differs from the merge's first parent; a delete concurrent with an unseen
revision).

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
  computed over a partial graph.
- Buffered changes are retried as further changes arrive. A change buffered longer than a bound
  (default 24 hours) is reported on the dashboard with the missing identifiers; if the dependency
  has been purged at every site that could hold it, the operator is told to reseed the lagging
  site, which is the give-up outcome.
- Changes with an unknown `EntityType` or `Operation` (a peer on a newer minor version), and
  batches deferred for clock skew, are buffered the same way.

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
   merges the fences by maximum.
3. For each batch, it fetches missing blobs with `GET /replication/blobs/{hash}` (resumable with
   `Range`), verifies the hash, and stores them under a **prefetch pin** so that garbage collection
   cannot remove a blob between the presence check and the apply (see the blob store rules in
   [backup-and-disaster-recovery.md](backup-and-disaster-recovery.md#garbage-collection-barrier)).
4. It applies the changes in `Sequence` order per origin inside a transaction, buffering those with
   unmet dependencies or excessive clock skew, and advances the received cursor. Application is
   idempotent (changes already seen by `Id` are skipped), so a crash mid-batch is safe.
5. It records lag per origin (`now - Hlc at the applied watermark`) for the dashboard.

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
   peer's applied watermarks at export time. A seed export is deliberately not the same artefact as
   a backup, because a backup contains the peer's site-local state (its tokens, settings, hosts,
   jobs and keys), none of which may be copied into another site.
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
of the `Site` row, so a peer can tell whether vectors will arrive from the origin or must be
computed locally. Two deterministic rules keep derived data convergent regardless of arrival
order: where two sites publish the **same generation id with different output hashes**, the
publication from the origin site of the source wins (ties by lowest site id), the loser's chunks
are replaced and any embeddings derived from them are discarded, and an alert names the source;
where two sites embed the same chunk in the same space, the row from the origin site of the source
wins, ties by lowest site id. **Rendered views** of documents (reading-view HTML, extracted
images) are site-local derived data, produced on demand at each site; they are not replicated.

## Conflict handling

Conflicts only arise when the same entity is changed at two sites before either has seen the
other's change. The rules, per entity kind:

| Entity | Rule | Result |
|--------|------|--------|
| Page content and document versions | Revisions and versions are append-only. Current and conflict are projections over the revision graph (rule above). | Nothing is lost. Editors see a banner with a three-way merge view; resolving creates a merge revision naming all heads, which clears the flag at every site. |
| Page tree (parent, position), titles, document metadata | Last-writer-wins registers by per-field HLC; the tree is a projection of the parent registers (rule above). | Deterministic at both sites; a page displaced by the cycle rule or by an ineffective parent is flagged for re-parenting. |
| Project key | Last-writer-wins register; the visible key is a projection (rule above). | No create is lost. |
| Delete versus edit | Liveness is the projection above over the delete register with observed heads, the restore register and the revision graph. | A delete that never saw a concurrent revision leaves the entity live and flagged; a delete that saw every head deletes; metadata changes never undelete. Deletions are soft and reversible from the history view. |
| Membership and roles | Last-writer-wins by HLC per (project, principal). | Audit log retains both changes. |
| Conversations and messages | Append-only; messages interleave by HLC. | Never conflicts. |
| Blobs | Content-addressed and immutable. | Never conflicts. |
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
| Clock skew beyond the bound | Changes from the fast origin are buffered, not applied and not altered, until local time catches up; an alert names the origin. |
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
  are reported with every pull) **and** a minimum age has passed (default 90 days). A peer that is
  unreachable for longer than the retention window must be re-seeded, which the dashboard warns
  about well in advance.
- Tombstones are retained for the same window plus the backup retention period so that restored
  backups cannot resurrect deleted content.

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
seconds fast; restore with a fresh incarnation, including restoring the same backup twice, two
concurrent restores, and a restore performed while the link is down followed by reconnection; a
retired incarnation's unreplicated backup changes reaching the peer under the fence; a stale
instance self-fencing; LWW with changes delivered in reverse order; one permanently buffered change
followed by more than a batch of later changes; the transient page-tree cycle created across a
partition with all delivery permutations; a requested parent that is deleted or moved to another
project; the key created, renamed and concurrently reused; a merge revision arriving before one of
its parents; a delete concurrent with an unseen revision, in both delivery orders and with the
delete later than the edit; a restored site receiving its own page before the peer's project; and
derivation generations, output-hash mismatches and embeddings delivered in opposite orders. This
harness is built **before** the portal schema hardens, so that the replication rules shape the
schema rather than the reverse.
