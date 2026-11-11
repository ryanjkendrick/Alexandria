# ADR-0004: Application-level multi-master replication

**Status:** Accepted
**Date:** 2026-10-29

## Context

Two sites on separate subnets must both accept writes, keep working when the link between them is
down, converge when it returns, and run on separate addresses without a load balancer. Files
(blobs) as well as database rows must replicate.

## Options considered

1. **PostgreSQL streaming replication** (primary and hot standby). Only one site is writable;
   failover needs promotion and reconfiguration; the standby cannot serve writes during a
   partition. Does not meet the requirement.
2. **PostgreSQL bidirectional logical replication** (`origin = none` subscriptions). Both sides
   writable, but conflicts (same row updated on both sides during a partition) stop the
   subscription until an operator resolves them manually; sequence and uniqueness collisions need
   careful schema design; blobs on disk are not covered; the database becomes the only supported
   engine.
3. **Third-party multi-master PostgreSQL extensions.** Either commercially licensed or not
   permissively licensed, which the dependency policy excludes.
4. **Application-level replication.** Every mutation is recorded as a domain operation in a change
   log written in the same transaction (outbox). Sites pull each other's logs over mutual TLS,
   fetch referenced blobs, and apply changes through the same domain handlers as local writes,
   with explicit per-entity conflict rules and hybrid logical clocks for ordering.

## Decision

Option 4. The application understands its own data: it can keep both sides of a conflicting page
edit as revisions and ask a human to merge, use last-writer-wins where that is harmless, and treat
blobs as immutable content-addressed objects that never conflict. It works with PostgreSQL or
SQLite, over any link, and extends to more than two sites.

## Consequences

- Alexandria owns a replication engine, which is significant code with subtle failure modes. It
  is mitigated by a deterministic multi-site simulation test harness and by keeping the set of
  domain operations small.
- Every write path must go through domain handlers that append to the change log; direct table
  edits are unsupported.
- The change sequence **and the transaction's HLC** are allocated from one locked per-site counter
  as the last step before commit, so both increase in commit order; a database sequence would let a
  puller skip changes that commit late, and an HLC taken at transaction start would let a local
  write hold a value that last-writer-wins at the peer rejects.
- An HLC is **never altered** after assignment, on a change or a row, and the receiver never clamps
  its own clock on apply; altering either makes two sites hold different timestamps for one write
  or discards the receiver's next local write. Excessive clock skew is handled by **deferring** the
  change in the buffer with an alert until local time catches up. Because an HLC is monotone, a
  single write stamped during a large forward clock jump would otherwise pin the whole stream in
  the future, so the origin **refuses writes** when its wall clock runs ahead of its last HLC plus
  elapsed time on a suspend-counting monotonic clock by more than the bound. That evidence
  survives a service restart but not a reboot, so after a reboot the new time is accepted
  automatically when the operating system's time synchronisation or the peer's clock corroborates
  it, and an operator is needed only when nothing does. The receiver has an audited override that
  accepts a deferred stream unaltered. Age-based decisions use wall-clock fields, never the HLC.
- Every write passes through the one counter lock, so the lock has limits (lock, statement and
  idle-in-transaction timeouts; nothing but local row writes while it is held; batched audit
  events) and a write-rate target tested on PostgreSQL in phase 0, with a single-committer design
  as the fallback if the target is missed.
- Every site has a random incarnation identifier allocated afresh on restore or re-seed, so a
  site that goes back in time never re-issues sequence numbers its peers have already applied,
  even if the same backup is restored twice. Retired incarnations are fenced by a **high-water
  mark**, not rejected outright, so a restored site's own unreplicated changes from the backup
  still reach the peer. The retired set is a grow-only map merged by **maximum fence**, and every
  site raises a fence to cover what it has received, so a restore performed while the link was
  down converges when the link returns. The current incarnation is the one with the highest
  adoption HLC **among those not retired** (retired is final, so a later restore on a slow clock
  cannot leave an incarnation both current and retired and the site unwritable); a superseded one
  is retired automatically, so two concurrent restores converge, and a restore merges the peer's
  adoption HLCs into its own clock before adopting; on every update the retired map is merged
  before the current incarnation is chosen among the remaining candidates. Retired incarnations are
  pulled like any other stream up to their fence, and their cursors are **never pruned**, since the
  retired map is grow-only and a forgotten cursor would re-pull the stream every cycle. The
  incarnation is part of the HLC tie-breaker, and a running instance that learns it is retired
  fences itself read-only.
- Deletes are a grow-only **set** of records, each with the heads the deleter saw, so concurrent
  deletes combine and an unseen concurrent edit survives; the heads are dependencies of the delete.
  Only an explicit restore or keep clears the records, never a replicated revision. Project deletes
  record observed replication watermarks in place of heads, compared with the coordinates of the
  change that last placed each item in the project (a creation, a move in, or an attachment), so
  the unseen-content flag is a projection too and a concurrent move is never consumed.
- A `PublishEmbeddings` is judged only against a generation row holding its hash or published by
  the source's origin site, and buffered otherwise, so the output-hash check never discards
  vectors of the winning text that arrived before their generation. No dependency or projection
  refers to a change identifier, because seeds carry no change log and the log is pruned.
- Project keys are allocated sequentially in HLC order over the whole keyspace, generated suffixes
  included, so the projection is unique as well as deterministic.
- Chunking configurations are immutable content-addressed rows named by a replicated register, so
  concurrent configuration changes never produce one generation identity with two contents.
- The blobs named by a change waiting in the buffer, and by any unpruned change row, are live to
  the collector, and every apply re-checks presence.
- A restore resets the site-local security state the backup carries (tokens, host approvals,
  sessions), because none of it replicates and the backup may predate a revocation; peer
  registrations and pins are kept so a rejoin verifies the peer, with an explicit flag to clear
  them; revocations are also replicated audit events re-applied from the peer.
- Every mutable row stores the HLC of its last write (a last-writer-wins register); without that,
  arrival order would decide the outcome.
- Structures that cannot always honour every register at once (the page tree, project keys) or that
  depend on a graph (the current revision, conflict state and **liveness** of a page or document)
  are **projections** computed deterministically from registers and immutable graphs, never
  repaired in place and never stored as replicated pointers. A delete records the revision heads
  the deleter saw, so a concurrent unseen revision keeps the entity live and flagged rather than
  being silently lost. A local repair depends on the intermediate state a site passed through and
  makes sites diverge; a projection of converged inputs converges. Tombstoned entities are excluded
  from every projection except key allocation (a deleted project keeps its key until purged), and
  hard deletion is a replicated, final `Purge` in a grow-only set
  ([ADR-0016](ADR-0016-replicated-purge.md)), so retention timing never makes sites diverge. Page
  URLs are id-based so that no slug projection is needed
  ([ADR-0014](ADR-0014-id-based-page-urls.md)). Replicated cross-row references are not database
  foreign keys.
- Changes declare their dependencies and are buffered until those exist (live or tombstoned),
  because per-origin order does not guarantee cross-origin order even with two sites (a restored
  site replays its own stream against a peer that moved on). Buffering never stalls the stream:
  the pull cursor advances past durably stored changes, and a separate applied watermark drives
  lag and retention.
- Identifiers are UUID v7 generated at the origin, except directory principals (derived from the
  external identity so disconnected sites create the same row) and derived rows (hashes of their
  inputs, including every tool version that influences the output).
- Consistency is eventual. Permission changes propagate with replication lag, which is documented
  for operators.
- The change log and tombstones are both kept until the peer has acknowledged them and a minimum
  age has passed; the pruned-history check is what ties them to backups. Seeding
  is a **seed export** (replicated tables only) plus catch-up, not a replay from the beginning of
  the log and not a copy of the peer's backup, which would carry its site-local state.
- Version 1 supports two sites. Transitive forwarding for three or more sites is deferred.
- The convergence and recovery rules are modelled in a simulation harness before the portal
  schema is built, so that the counterexamples found in review (transient tree cycles, key
  create-rename-reuse, a merge revision arriving before a parent, restore before a cross-site
  dependency, double and concurrent restore, a permanently buffered change, a fenced incarnation's
  unreplicated changes) are regression tests rather than production incidents.
- Replicated changes are applied in a mode that skips the actor's permission checks, because
  authorisation happened at the origin and the authorising membership may arrive later.
