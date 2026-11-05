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
| `Operation` | `Create`, `Update`, `Delete` (tombstone), `AddRevision`, `AddMember`, `PublishGeneration` and similar domain operations |
| `Payload` | JSON with the new state (for `Update`, the changed fields each with its own HLC) |
| `Dependencies` | Identifiers of entities this change requires to exist, live or tombstoned (the project of a new page, the parent page, the source version of a chunk generation) |
| `ActorId` | Who did it |
| `BlobHashes` | Blobs the change references; must be present before the change is applied |

The log is the outbox: it is written in the same transaction as the domain rows, so a change is
never logged without its data or vice versa. Changes are **domain operations, not row diffs**, which
is what lets the receiving side apply them with the same handlers and conflict rules as local
writes.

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

#### Incarnations and fencing

A site that is restored from a backup, or re-seeded, would otherwise re-issue sequence numbers
that its peers have already applied, and those peers would silently never pull the new changes.
Every restore or seed therefore allocates a **fresh random incarnation identifier**; cursors are
kept per `(OriginSiteId, OriginIncarnation)`, and a peer that sees a new incarnation starts it at
sequence 0. A random identifier rather than an incremented epoch means that restoring the same
backup twice produces two distinct incarnations, and nothing inside the snapshot needs to be
trusted to be unique. The incarnation is part of the HLC tie-breaker, so two incarnations of one
site never produce equal HLCs.

A retired incarnation is **fenced by a high-water mark**, not rejected outright. Changes from a
retired incarnation that the restoring site still holds (those made after the backup's cursor
but before the backup was taken, which the peer may never have received) are legitimate and must
still replicate. The fence is therefore "incarnation *I* is valid up to sequence *S*", where *S* is
the larger of the backup's own counter for *I* and the peer's cursor for *I* at fence time. A
change under *I* with sequence at or below *S* is accepted from any holder, because changes are
immutable and identified by `Id`; a change above *S* is rejected. The set of retired
incarnations with their marks is a **grow-only set** on the `Site` row, merged by union, so two
concurrent restores retire each other's predecessors deterministically, and the peer accepts
exactly one current incarnation per site: the one with the highest fence-time HLC it has seen.

**Self-fencing.** A running instance that learns its incarnation has been retired (from a pull
response or a hint) immediately goes read-only, stops publishing changes and raises an alert, so
a stale instance that comes back after a restore cannot keep accepting writes that the peer
discards. Adopting a new incarnation at the peer is an audited event; the restore tooling makes
the retirement explicit (see the restore state machine) and a plain restore is **isolated by
default**, so a restore drill into a scratch environment cannot fence production by accident.

### Hybrid logical clocks

Each site keeps an HLC that advances with the local clock and with every timestamp it receives.
This gives a total order of changes that respects causality (a change made after seeing another
always sorts later) while tolerating skew between site clocks. Received timestamps that are more
than a configured bound ahead of local time (default 60 seconds) are **clamped** and raise an
alert, so one fast clock cannot drag both sites' clocks forward.

HLC is required from the first release, even on a single site, so that history written before a
second site exists is orderable when replication is enabled.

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
| **Current revision** (`Page.CurrentRevisionId`, `Document.CurrentVersionId`) and **conflict flag** | The revision graph: every `PageRevision` with its `ParentRevisionId` and `MergedFromRevisionId` | *Heads* are revisions that no other revision names as parent or merged-from. The current revision is the head with the highest HLC; the page is in conflict when there is more than one head. A merge revision that names both heads as parents resolves the conflict at every site by construction, regardless of the order in which revisions arrive. The same rule applies to document versions. Neither the current pointer nor the flag is a stored register. |
| **Active derivation generation** | The `DerivationGeneration` rows for a source | See [document-pipeline.md](document-pipeline.md#derivation-generations). |

Pages have **no slug uniqueness**: page URLs are id-based (`/p/{id}/{slug}` with the slug cosmetic),
so renames, moves, undeletes and displacements never flip another page's URL and no slug
projection is needed ([ADR-0014](decisions/ADR-0014-id-based-page-urls.md)).

Projections are recomputed incrementally on apply and are what the UI, URLs and search use. The
simulation harness asserts equality of registers, graphs **and** projections across sites after
random operation sequences, including the known counterexamples (transient cycles created across
a partition; a key created, renamed and concurrently reused; a merge revision arriving at a site
whose current head differs from the merge's first parent).

### Dependencies and apply order

Ordering is guaranteed per origin only. Even with two sites, a change can arrive before an entity
it needs: a page created at B inside a project that A created, replayed to a restored A before A
has caught up on B's stream. Every change therefore lists its `Dependencies`, and the applier
**buffers** a change whose dependencies are absent instead of failing or applying it against a
placeholder.

- A dependency is satisfied by an entity that exists **live or as a tombstone**; otherwise an edit
  to a child of a deleted parent would buffer for ever.
- Buffered changes are retried as further changes arrive. A change buffered longer than a bound
  (default 24 hours) is reported on the dashboard with the missing identifiers; if the dependency
  has been purged at every site that could hold it, the operator is told to reseed the lagging
  site, which is the give-up outcome.
- Changes with an unknown `EntityType` or `Operation` (a peer on a newer minor version) are
  buffered the same way and applied after upgrade.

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
   cursor and the applied watermark.
2. On each cycle (default every 10 seconds, plus immediately on a "changes available" hint from a
   peer) it calls `GET /replication/changes?origin={site}&incarnation={id}&after={received}&limit=N`
   on its peer. The request also carries the puller's applied watermarks, which the origin stores
   as the peer's acknowledgement for retention purposes. The response lists the incarnations the
   origin knows for each site, with their fences, so the puller learns about new and retired
   incarnations.
3. For each batch, it fetches missing blobs with `GET /replication/blobs/{hash}` (resumable with
   `Range`), verifies the hash, and stores them under a **prefetch pin** so that garbage collection
   cannot remove a blob between the presence check and the apply (see the blob store rules in
   [backup-and-disaster-recovery.md](backup-and-disaster-recovery.md#garbage-collection-barrier)).
4. It applies the changes in `Sequence` order per origin inside a transaction, buffering those with
   unmet dependencies, and advances the received cursor. Application is idempotent (changes already
   seen by `Id` are skipped), so a crash mid-batch is safe.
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
   rebuilt site therefore loses its previous personal access tokens, user preferences and host
   registrations, and the tool says so.
3. Incremental catch-up from the export's watermarks using the normal pull protocol, with
   dependency buffering.

`alexandria site seed --from <peer>` performs all three steps. The full restore state machine,
including what happens when required history has been pruned, is in
[backup-and-disaster-recovery.md](backup-and-disaster-recovery.md#restore-state-machine).

### What replicates

See the table in [data-model.md](data-model.md#replicated-versus-site-local-tables). In short:
content, directory-independent identity and project membership, conversations, model profiles,
global settings and audit events replicate. Directory-derived group membership, job queues,
ingestion state, full-text indexes, replication cursors, backups and site-specific settings do not.
Directory group *principals* are created through a replicated `Create` (idempotent, since their
ids are derived), so a `ProjectMembership` that names a group can always be satisfied at the peer.

Derived data (chunks and embeddings) replicates as immutable **derivation generations**, described
in [document-pipeline.md](document-pipeline.md#derivation-generations). Embeddings are keyed by an
immutable embedding-space identity; the set of spaces each site serves is a replicated attribute
of the `Site` row, so a peer can tell whether vectors will arrive from the origin or must be
computed locally. Where both sites embed the same chunk in the same space, the row from the
**origin site of the source** wins; vectors from different backends can differ in the last bits,
and the rule keeps the outcome independent of arrival order.

## Conflict handling

Conflicts only arise when the same entity is changed at two sites before either has seen the
other's change. The rules, per entity kind:

| Entity | Rule | Result |
|--------|------|--------|
| Page content and document versions | Revisions and versions are append-only. Current and conflict are projections over the revision graph (rule above). | Nothing is lost. Editors see a banner with a three-way merge view; resolving creates a merge revision with both heads as parents, which clears the flag at every site. |
| Page tree (parent, position), titles, document metadata | Last-writer-wins registers by per-field HLC; the tree is a projection of the parent registers (rule above). | Deterministic at both sites; a page displaced by the cycle rule or by an ineffective parent is flagged for re-parenting. |
| Project key | Last-writer-wins register; the visible key is a projection (rule above). | No create is lost. |
| Delete versus edit | Tombstone and edit are both applied. A later **content** change (new revision, new version, explicit restore) undeletes; a later structural or metadata change (position, label, title) does not, so a concurrent drag-reorder cannot resurrect a deleted page. | Deletions are soft and reversible from the history view. |
| Membership and roles | Last-writer-wins by HLC per (project, principal). | Audit log retains both changes. |
| Conversations and messages | Append-only; messages interleave by HLC. | Never conflicts. |
| Blobs | Content-addressed and immutable. | Never conflicts. |
| Derivation generations and embeddings | Immutable and identified by their inputs; active generation and winning vector chosen by deterministic rules, not by arrival. | Never conflicts. |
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
| Link restored | Sites exchange the backlog; flagged conflicts appear for the pages involved (typically few: both sites had to edit the same page during the outage). |
| Site completely lost | Users switch to the other site's address (they must be told the address; sessions and unsaved edits at the lost site are gone). Restore the lost site from backup or seed it from the surviving peer. The surviving peer holds every change the lost site had replicated before failure; changes made at the lost site after its last successful sync and before its failure are lost unless they are in a backup (this is the replication-lag RPO). |
| Site restored while the link is down | The restore can open the site in **degraded** mode with replay pending, on operator acknowledgement; with a fresh incarnation and LWW this behaves like an ordinary partition. See the restore state machine. |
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
regression tests cover: out-of-order commits against the sequence counter and HLC; restore with a
fresh incarnation, including restoring the same backup twice and two concurrent restores; a
retired incarnation's unreplicated backup changes reaching the peer under the fence; a stale
instance self-fencing; LWW with changes delivered in reverse order; one permanently buffered change
followed by more than a batch of later changes; the transient page-tree cycle created across a
partition with all delivery permutations; a requested parent that is deleted or moved to another
project; the key created, renamed and concurrently reused; a merge revision arriving before one of
its parents; a restored site receiving its own page before the peer's project; and derivation
generations and embeddings delivered in opposite orders. This harness is built **before** the
portal schema hardens, so that the replication rules shape the schema rather than the reverse.
