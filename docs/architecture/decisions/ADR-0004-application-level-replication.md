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

The rules this decision led to were restated in this section until the ninth design review, by
which time it ran to more than a hundred lines and had twice disagreed with the documents it
summarised. They are now stated once, numbered, in
[convergence-rules.md](../convergence-rules.md), which is normative. This record keeps the
consequences of the decision itself.

- Alexandria owns a replication engine, which is significant code with subtle failure modes. It
  is mitigated by a deterministic multi-site simulation harness, by keeping the set of domain
  operations small, and by holding every rule in one numbered document that the tests name.
- Every write path must go through domain handlers that append to the change log; direct table
  edits are unsupported.
- Every write on a site passes through one counter lock, so that sequence and HLC follow commit
  order (T-1, T-2). The lock has limits and a write-rate target tested on PostgreSQL in phase 0,
  with a single-committer design as the fallback.
- Time is handled without ever rewriting a timestamp (T-3 to T-8), and a site that goes back in time
  through a restore or a seed becomes a new incarnation with the old one fenced (I-1 to I-10).
- State is registers, grow-only sets and immutable history, with removal as a value on a row that is
  kept (R-1 to R-9); everything structural is a projection (P-1 to P-10). Replicated cross-row
  references are not database foreign keys (N-5), and page URLs are id-based so that no slug
  projection is needed ([ADR-0014](ADR-0014-id-based-page-urls.md)).
- Changes declare dependencies and are buffered until those exist, because per-origin order does
  not guarantee cross-origin order even with two sites (D-1 to D-10). Replicated changes are
  applied without the actor's permission checks (D-8).
- Hard deletion is a replicated, final purge ([ADR-0016](ADR-0016-replicated-purge.md), X-1 to
  X-9), and what a site may remove on its own schedule is enumerated (K-3).
- Derived data converges by origin-wins rules and is otherwise a cache that each site keeps by its
  own predicate (G-1 to G-8).
- A restore resets the site-local security state the backup carries (tokens, host approvals,
  sessions, login state), because none of it replicates and the backup may predate a revocation;
  peer registrations and pins are kept so a rejoin verifies the peer, with an explicit flag to
  clear them; revocations are also replicated audit events re-applied from the peer.
- Consistency is eventual. Permission changes propagate with replication lag, which is documented
  for operators.
- Seeding is a seed export (replicated tables only) plus catch-up and a pinned, resumable blob
  transfer. It is not a replay from the beginning of the log and not a copy of the peer's backup,
  which would carry its site-local state.
- A change to a projection rule is a versioned event with a re-projection step (P-9).
- Version 1 supports two sites. Transitive forwarding for three or more sites is deferred.
- The rules are modelled in a simulation harness before the portal schema is built, so that the
  counterexamples found in review are regression tests rather than production incidents. The list
  is the [case table](../convergence-rules.md#cases).
