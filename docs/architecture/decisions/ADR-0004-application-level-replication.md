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
- The change sequence is allocated from a locked per-site counter so that it increases in commit
  order; a database sequence would let a puller skip changes that commit late.
- Every site has an epoch that is bumped on restore or re-seed, so a site that goes back in time
  never re-issues sequence numbers its peers have already applied.
- Every mutable row stores the HLC of its last write (a last-writer-wins register); without that,
  arrival order would decide the outcome.
- Identifiers are UUID v7 generated at the origin; natural keys may collide and have defined
  resolution rules. Derived rows (chunks) use deterministic identifiers so ingestion is
  idempotent at any site.
- Consistency is eventual. Permission changes propagate with replication lag, which is documented
  for operators.
- The change log and tombstones have retention requirements that interact with backups; seeding
  is a snapshot plus catch-up, not a replay from the beginning of the log.
- Version 1 supports two sites. Cross-origin causal ordering for three or more sites is designed
  but deferred.
- Replicated changes are applied in a mode that skips the actor's permission checks, because
  authorisation happened at the origin and the authorising membership may arrive later.
