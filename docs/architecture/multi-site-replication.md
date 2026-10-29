# Multi-Site Replication

## Requirements

- Two or more sites, each with its own address, database, blob store and inference host.
- **Every site is writable.** Users at either site create and edit content normally.
- **Partition tolerance.** If the link between sites fails, each site keeps serving reads and
  writes. When the link returns the sites converge without operator intervention, and any genuine
  conflicts are preserved rather than silently lost.
- No load balancer, no shared storage, no shared database.
- Sites are on separate IP subnets of one network today; the design must also work over slower
  links.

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
| `Hlc` | Hybrid logical clock timestamp (physical milliseconds + logical counter + site id) |
| `EntityType`, `EntityId` | What was changed |
| `Operation` | `Create`, `Update`, `Delete` (tombstone), `SetCurrentRevision`, `AddMember`, `PublishGeneration` and similar domain operations |
| `Payload` | JSON with the new state (for `Update`, the changed fields each with its own HLC) |
| `Dependencies` | Identifiers of entities this change requires to exist (the project of a new page, the parent page, the source version of a chunk generation) |
| `ActorId` | Who did it |
| `BlobHashes` | Blobs the change references; must be present before the change is applied |

The log is the outbox: it is written in the same transaction as the domain rows, so a change is
never logged without its data or vice versa. Changes are **domain operations, not row diffs**, which
is what lets the receiving side apply them with the same handlers and conflict rules as local
writes.

#### Sequence allocation

A database sequence or identity column is **not** suitable as a replication cursor: sequence
values are handed out in allocation order, not commit order, and rolled-back transactions leave
gaps. A puller that advanced past 42 would never see 41 if the transaction holding 41 committed
later.

`Sequence` is therefore allocated from a single `SiteCounter` row that each write transaction
updates under a row lock (`UPDATE ... RETURNING` on PostgreSQL; an `UPDATE` inside the transaction
on SQLite, which is single-writer anyway). The row lock is held until the transaction commits, so
every writing transaction is serialised behind the previous one; this guarantees that a change
with sequence *n* is visible only after every change below *n* is visible or rolled back, and a
rollback re-uses nothing because the counter update rolls back with it. The cost is that write
transactions must stay short: the counter is taken as the **last** statement before commit, batch
operations (ingestion, replication apply) group many rows under one change where the domain
allows it, and contention is a metric on the dashboard. The simulation harness includes a test that
commits transactions out of allocation order to guard the invariant.

#### Incarnations

A site that is restored from a backup, or re-seeded, would otherwise re-issue sequence numbers
that its peers have already applied, and those peers would silently never pull the new changes.
Every restore or seed therefore allocates a **fresh random incarnation identifier**; cursors are
kept per `(OriginSiteId, OriginIncarnation)`, and a peer that sees a new incarnation starts it at
sequence 0. A random identifier rather than an incremented epoch means that restoring the same
backup twice produces two distinct incarnations, and nothing inside the snapshot needs to be
trusted to be unique. The previous incarnation is **fenced**: a peer that receives a change under
an incarnation it has been told is retired rejects it, which stops a stale instance of the site
from writing into the stream.

### Hybrid logical clocks

Each site keeps an HLC that advances with the local clock and with every timestamp it receives.
This gives a total order of changes that respects causality (a change made after seeing another
always sorts later) while tolerating skew between site clocks. Clocks that drift more than a
configured bound (default 60 seconds) raise an alert, because last-writer-wins decisions would
then favour the site with the fast clock.

HLC is required from the first release, even on a single site, so that history written before a
second site exists is orderable when replication is enabled.

### Last-writer-wins registers and projections

Every mutable row carries `UpdatedHlc`, the HLC of the write that last changed it. Entities whose
fields are merged independently also carry a per-field HLC map. The applier compares the incoming
HLC with the stored one and only writes if the incoming value is newer; otherwise the incoming
change is recorded as superseded. A register therefore always holds the **requested** value with
the highest HLC, regardless of arrival order.

Some registers cannot all be honoured at once: two pages may each request the other as parent,
or two projects may request the same key. Alexandria **never repairs the registers**; a local
repair would depend on the intermediate state a site happened to pass through and would make
sites diverge. Instead each site keeps the registers as requested and computes a **materialised
projection** from them with a deterministic rule. Because the registers converge and the rule is a
pure function of the registers, the projections converge too.

| Register | Projection rule |
|----------|-----------------|
| `Page.RequestedParentId` | Walk from each page up the requested parents. If the walk reaches the root, the requested parent is materialised. If it enters a cycle, the cycle member whose parent register has the **highest HLC** is materialised at the project root (the latest move is the one that completed the cycle), and the walk is repeated; pages outside the cycle that pointed into it keep their requested parent. The page moved to root is flagged so an editor can re-parent it, which writes a new register value. |
| `Project.RequestedKey`, `Page.RequestedSlug` (per parent) | Among entities requesting the same key, the one whose key register has the **lowest HLC** keeps it; the others are materialised with a numeric suffix in HLC order (`-2`, `-3`). A later rename writes a new register value and the projection recomputes. |

Projections are recomputed incrementally on apply and are what the UI, URLs and search use. The
simulation harness asserts equality of registers **and** projections across sites after random
operation sequences, including the known counterexamples (transient cycles created across a
partition; a key created, renamed and concurrently reused).

### Dependencies and apply order

Ordering is guaranteed per origin only. Even with two sites, a change can arrive before an entity
it needs: a page created at B inside a project that A created, replayed to a restored A before A
has caught up on B's stream. Every change therefore lists its `Dependencies`, and the applier
**buffers** a change whose dependencies are absent instead of failing or applying it against a
placeholder. Buffered changes are retried as further changes arrive; a buffer that does not drain
within a bound is reported on the dashboard with the missing identifiers. The cursor for an origin
does not advance past a buffered change.

### Peer protocol

Replication is **pull-based** over HTTPS with mutual TLS. Pulling is simpler to secure (the puller
only needs outbound access), resumable, and works across firewalls that allow one direction.

1. A site keeps a `ReplicationCursor` per `(OriginSiteId, OriginIncarnation)`: the last `Sequence`
   it has applied.
2. On each cycle (default every 10 seconds, plus immediately on a "changes available" hint from a
   peer) it calls `GET /replication/changes?origin={site}&incarnation={id}&after={sequence}&limit=N`
   on its peer. The request also carries the puller's full cursor set, which the origin stores as
   the peer's acknowledgement for retention purposes. The response lists the incarnations the
   origin knows for each site, including which are retired, so the puller learns about new and
   fenced incarnations.
3. For each batch, it fetches missing blobs with `GET /replication/blobs/{hash}` (resumable with
   `Range`), verifies the hash, and stores them.
4. It applies the changes in `Sequence` order per origin inside a transaction, buffering those with
   unmet dependencies, and advances the cursor. Application is idempotent (changes already seen by
   `Id` are skipped), so a crash mid-batch is safe.
5. It records lag per origin (`now - Hlc of latest applied`) for the dashboard.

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

1. A consistent snapshot taken at the peer: database dump plus the list of referenced blobs plus
   the peer's cursor set at snapshot time (the same artefact as a backup).
2. Restore of that snapshot at the new site, with a fresh `SiteId` (new site) or a fresh
   incarnation (rebuilt site).
3. Incremental catch-up from the snapshot's cursors using the normal pull protocol, with
   dependency buffering.

`alexandria site seed --from <peer>` performs all three steps. The full restore state machine,
including what happens when required history has been pruned, is in
[backup-and-disaster-recovery.md](backup-and-disaster-recovery.md#restore-state-machine).

### What replicates

See the table in [data-model.md](data-model.md#replicated-versus-site-local-tables). In short:
content, directory-independent identity and project membership, conversations, model profiles,
global settings and audit events replicate. Directory-derived group membership, job queues,
ingestion state, full-text indexes, replication cursors, backups and site-specific settings do not.

Derived data (chunks and embeddings) replicates as immutable **derivation generations**, described
in [document-pipeline.md](document-pipeline.md#derivation-generations). A generation is identified
by source version, extractor version, chunker version and configuration hash; two sites that
derive the same generation produce identical rows, and sites that derive different generations
(during a rolling upgrade) keep both and select the active one by a deterministic rule. Embeddings
are keyed by an immutable embedding-space identity, not by a profile name.

## Conflict handling

Conflicts only arise when the same entity is changed at two sites before either has seen the
other's change. The rules, per entity kind:

| Entity | Rule | Result |
|--------|------|--------|
| Page content (`SetCurrentRevision`) | Compare the incoming revision's `ParentRevisionId` with the local current revision. If they match, fast-forward. If not, both revisions descend from a common ancestor: the one with the higher HLC becomes current, the other is kept as a **conflicting revision**, and the page is flagged. | Nothing is lost. Editors see a banner with a three-way merge view; resolving creates a new revision with both as parents and clears the flag. |
| Document versions | Versions are append-only; two concurrent uploads produce two versions. The higher HLC becomes current; the other remains in history and the document is flagged. | Same merge banner (choose a version or upload a merged one). |
| Page tree (parent, position), titles, document metadata | Last-writer-wins registers by per-field HLC; the tree is a projection of the parent registers (rule above). | Deterministic at both sites; a page displaced by the cycle rule is flagged for re-parenting. |
| Natural keys (project `Key`, page `Slug` under the same parent) | Last-writer-wins registers; the visible key is a projection (rule above). The owner of a suffixed item is told that the key was taken, without revealing by whom or in which project. | No create is lost. |
| Delete versus edit | Tombstone and edit are both applied; the later HLC decides whether the entity is deleted or live. A deleted entity with a later edit is restored with that edit. | Deletions are soft, so this is always reversible from the history view. |
| Membership and roles | Last-writer-wins by HLC per (project, principal). | Audit log retains both changes. |
| Conversations and messages | Append-only; messages interleave by HLC. | Never conflicts. |
| Blobs | Content-addressed and immutable. | Never conflicts. |
| Derivation generations | Immutable and identified by their inputs; the active generation per source is selected by a deterministic rule, not by arrival. | Never conflicts. |
| Global settings | Last-writer-wins by HLC per key. | - |

Because the HLC embeds the site id as a final tie-breaker, every mutable row stores the HLC it
was last written with, and every materialised structure is a pure projection of registers, every
site reaches the same state for the same set of changes without talking to each other;
convergence does not depend on the order in which changes arrive.

Counters are never replicated as values (they do not converge under LWW); anything that looks like
a count is derived by query at each site.

## Behaviour during a partition

| Situation | Behaviour |
|-----------|-----------|
| Link down | Each site serves all reads and writes from its own data. The dashboard shows the peer as unreachable and lag growing. Users with a session are unaffected. New logins depend on directory availability at that site (see below). |
| Directory unreachable from a site | Kerberos and LDAPS logins at that site fail with a clear message; existing sessions continue with their cached group membership; local break-glass accounts still work. A domain controller on each site's subnet is a deployment prerequisite precisely so that this does not coincide with a link failure. See [identity-and-permissions.md](identity-and-permissions.md#directory-availability). |
| Link restored | Sites exchange the backlog; flagged conflicts appear for the pages involved (typically few: both sites had to edit the same page during the outage). |
| Site completely lost | Users switch to the other site's address (they must be told the address; sessions and unsaved edits at the lost site are gone). Restore the lost site from backup or seed it from the surviving peer. The surviving peer holds every change the lost site had replicated before failure; changes made at the lost site after its last successful sync and before its failure are lost unless they are in a backup (this is the replication-lag RPO). |
| Permission revoked during partition | Takes effect at the other site when the link returns. Documented and accepted; see the permissions document. |

## Three or more sites

Dependency buffering already handles out-of-order arrival across origins. What is deferred is
**transitive forwarding** (a site relaying changes it holds from a third origin) and the
retention bookkeeping for more than one peer. Until that is implemented, a deployment is two
sites.

## Bandwidth and retention

- Change payloads are small; blobs dominate. Blobs are transferred once per site, with resumable
  ranges, and the sync cycle can be rate-limited per peer for slow links.
- The change log is retained until every registered peer has acknowledged it (cursors are reported
  with every pull) **and** a minimum age has passed (default 90 days). A peer that is unreachable
  for longer than the retention window must be re-seeded, which the dashboard warns about well in
  advance.
- Tombstones are retained for the same window plus the backup retention period so that restored
  backups cannot resurrect deleted content.

## Compatibility between versions

Replication is compatible across one minor version so sites can be upgraded one at a time. The
rules that make this true: unknown payload fields are ignored; a change with an unknown
`EntityType` or `Operation` is **buffered, never dropped**, and applied once the site is upgraded;
the protocol version is exchanged on every pull and a mismatch beyond one minor version pauses
replication with an alert rather than guessing.

## Peer authentication and certificate rotation

Peers are registered by issuing certificate authority and subject, with an optional thumbprint
pin. A renewal under the same CA and subject therefore needs no coordinated re-registration; when
pinning is used, two thumbprints may be registered during a rotation window.

## Testing strategy

`Alexandria.Replication.Tests` includes a deterministic simulation harness: several in-memory sites
with SQLite databases, a simulated network with controllable partitions and latency, and
property-based tests that apply random operations at random sites, heal the network, and assert
that all sites hold identical registers, identical projections and identical derivation
selections, and that every revision ever written is still reachable. Specific regression tests
cover: out-of-order commits against the sequence counter; restore with a fresh incarnation,
including restoring the same backup twice; LWW with changes delivered in reverse order; the
transient page-tree cycle created across a partition (X under Y, Y under X, X back to root) with
all delivery permutations; the key created, renamed and concurrently reused; a restored site
receiving its own page before the peer's project; and derivation generations delivered in opposite
orders. This harness is built **before** the portal schema hardens, so that the replication rules
shape the schema rather than the reverse.
