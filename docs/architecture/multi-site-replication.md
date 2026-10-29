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
| `Sequence` | Per-origin, gap-free, monotonic integer |
| `Hlc` | Hybrid logical clock timestamp (physical milliseconds + logical counter + site id) |
| `EntityType`, `EntityId` | What was changed |
| `Operation` | `Create`, `Update`, `Delete` (tombstone), `SetCurrentRevision`, `AddMember` and similar domain operations |
| `Payload` | JSON with the new state (for `Update`, the full set of changed fields) |
| `ActorId` | Who did it |
| `BlobHashes` | Blobs the change references; must be present before the change is applied |

The log is the outbox: it is written in the same transaction as the domain rows, so a change is
never logged without its data or vice versa. Changes are **domain operations, not row diffs**, which
is what lets the receiving side apply them with the same handlers and conflict rules as local
writes.

### Hybrid logical clocks

Each site keeps an HLC that advances with the local clock and with every timestamp it receives.
This gives a total order of changes that respects causality (a change made after seeing another
always sorts later) while tolerating skew between site clocks. Clocks that drift more than a
configured bound (default 60 seconds) raise an alert, because last-writer-wins decisions would
then favour the site with the fast clock.

### Peer protocol

Replication is **pull-based** over HTTPS with mutual TLS. Pulling is simpler to secure (the puller
only needs outbound access), resumable, and works across firewalls that allow one direction.

1. A site keeps a `ReplicationCursor` per origin site: the last `Sequence` it has applied from that
   origin.
2. On each cycle (default every 10 seconds, plus immediately on a "changes available" hint from a
   peer) it calls `GET /replication/changes?origin={site}&after={sequence}&limit=N` on each peer
   for every origin it knows about, including origins that are not the peer itself (transitive
   forwarding: a site relays changes it holds from any origin, so the mesh tolerates any single
   link failure once there are three or more sites).
3. For each batch, it fetches missing blobs with `GET /replication/blobs/{hash}` (resumable with
   `Range`), verifies the hash, and stores them.
4. It applies the changes in `Sequence` order per origin inside a transaction and advances the
   cursor. Application is idempotent (changes already seen by `Id` are skipped), so a crash
   mid-batch is safe.
5. It records lag per origin (`now - Hlc of latest applied`) for the dashboard.

Hints are a best-effort `POST /replication/hint` from the writer to its peers, so the usual
inter-site latency is a few seconds rather than the polling interval.

A new site joins by registering the peer certificates, then running a **seed** (pull from
sequence 0) or restoring a backup of a peer and catching up from the backup's cursors.

### What replicates

See the table in [data-model.md](data-model.md#replicated-versus-site-local-tables). In short:
content, identity, permissions, conversations, model profiles, global settings and audit events
replicate. Job queues, ingestion state, full-text indexes, replication cursors, backups and
site-specific settings do not.

Derived data: chunks and embeddings replicate (tagged with the embedding model id); a site whose
embedding model differs re-embeds locally. The full-text index is rebuilt locally from chunks.

## Conflict handling

Conflicts only arise when the same entity is changed at two sites before either has seen the
other's change. The rules, per entity kind:

| Entity | Rule | Result |
|--------|------|--------|
| Page content (`SetCurrentRevision`) | Compare the incoming revision's `ParentRevisionId` with the local current revision. If they match, fast-forward. If not, both revisions descend from a common ancestor: the one with the higher HLC becomes current, the other is kept as a **conflicting revision**, and the page is flagged. | Nothing is lost. Editors see a banner with a three-way merge view; resolving creates a new revision with both as parents and clears the flag. |
| Document versions | Versions are append-only; two concurrent uploads produce two versions. The higher HLC becomes current; the other remains in history and the document is flagged. | Same merge banner (choose a version or upload a merged one). |
| Page tree (title, parent, position) and document metadata | Last-writer-wins by HLC, field by field. | Deterministic at both sites. |
| Create with duplicate natural key (project `Key`, page `Slug` under the same parent) | Both rows survive; the one with the later HLC gets a suffix (`-2`) and the owner is notified. | No create is lost. |
| Delete versus edit | Tombstone and edit are both applied; the later HLC decides whether the entity is deleted or live. A deleted entity with a later edit is restored with that edit. | Deletions are soft, so this is always reversible from the history view. |
| Membership and roles | Last-writer-wins by HLC per (project, principal). | Audit log retains both changes. |
| Conversations and messages | Append-only; messages interleave by HLC. | Never conflicts. |
| Blobs | Content-addressed and immutable. | Never conflicts. |
| Global settings | Last-writer-wins by HLC per key. | - |

Because the HLC embeds the site id as a final tie-breaker, every site reaches the same decision
for the same pair of changes without talking to each other; convergence does not depend on the
order in which changes arrive.

## Behaviour during a partition

| Situation | Behaviour |
|-----------|-----------|
| Link down | Each site serves all reads and writes from its own data. The dashboard shows the peer as unreachable and lag growing. Users are unaffected. |
| Link restored | Sites exchange the backlog; flagged conflicts appear for the pages involved (typically few: both sites had to edit the same page during the outage). |
| Site completely lost | Users switch to the other site's address. Restore the lost site from backup or seed it from the surviving peer. The surviving peer holds every change the lost site had replicated before failure; changes made at the lost site after its last successful sync and before its failure are lost unless they are in a backup (this is the replication-lag RPO). |
| Permission revoked during partition | Takes effect at the other site when the link returns. Documented and accepted; see the permissions document. |

## Mesh topology

Two sites are a single link. With three or more, every site should be configured with every other
as a peer (full mesh) so that no single link failure splits the mesh; transitive forwarding then
means a site reachable through any path receives all changes. Hub-and-spoke is possible but makes
the hub a single point of failure for replication (not for serving users).

## Bandwidth and retention

- Change payloads are small; blobs dominate. Blobs are transferred once per site, with resumable
  ranges, and the sync cycle can be rate-limited per peer for slow links.
- The change log is retained for a configurable period (default 90 days) after every known peer
  has acknowledged it. A peer that falls further behind than the retention window must be
  re-seeded, which the dashboard warns about well in advance.
- Tombstones are retained for the same window plus the backup retention period so that restored
  backups cannot resurrect deleted content.

## Testing strategy

`Alexandria.Replication.Tests` includes a deterministic simulation harness: several in-memory sites
with SQLite databases, a simulated network with controllable partitions and latency, and
property-based tests that apply random operations at random sites, heal the network, and assert
that all sites converge to identical state and that every revision ever written is still reachable.
This harness is the primary guard against subtle replication bugs.
