# ADR-0016: Hard deletion is a replicated, final purge; expunge on demand

**Status:** Accepted
**Date:** 2026-11-11 (revised 2026-11-22 after the review of package P0-4)

## Context

Deletion in Alexandria is soft: a delete adds a record, the entity becomes a tombstone, and a
retention job later removes it for good. Until this record that removal was a site-local action on
a timer ("the same window plus the backup retention period"). Review found four problems.

- It was unclear whether the timer waited for the peer. If it ran on age alone, a peer returning
  from a long partition would pass the pruned-history check, because the change log was kept for
  it, and then send changes that touch entities the other site had already removed.
- Because each site purged on its own schedule, a late change could find a tombstone at one site
  and nothing at the other. A late revision resurrects a tombstoned page under the liveness rule,
  so the two sites could end with different content.
- The backup-retention term protected nothing (a backup older than the peer's retained log cannot
  rejoin by replay, and one inside the window receives the delete from the log) while keeping
  deleted content on disk for about fifteen months with the default monthly backups.
- There was no way to remove content promptly. The taint model exists because documents are
  sometimes shared by mistake, yet the only removal was to wait for retention.

## Options considered

1. **Site-local purge on age alone.** Simple; has all four problems.
2. **Site-local purge gated on the peer's acknowledgement and age, with local purge markers.**
   Fixes the first problem. Sites still purge at different moments, so a late change is still
   applied at one and dropped at the other.
3. **Purge as a replicated operation recorded in a grow-only set, final once recorded.** Either
   site issues it when the conditions hold; both apply it; anything that arrives later for a purged
   entity has one defined outcome everywhere. Expunge is the same operation issued at once.

## Decision

Option 3.

The normative wording of what follows is now rules X-1 to X-9, K-2 and P-3 in
[convergence-rules.md](../convergence-rules.md); this record keeps the decision as it was taken
and its reasons. Two refinements from the ninth review are stated there and only noted here: an
expunge may name a **single revision, version or attachment**, which keeps a stub so that the
revision graph stays connected, the purge itself carrying the stub (X-6), and the minimum age
must pass on two clocks, so that a clock error at either site cannot hasten a purge (K-2). The
tenth review added that retention issues no purge while the two sites run different rule versions
(P-9). Revised 2026-11-22, after the review of package P0-4: retention purges whole pages,
documents and projects and nothing else, so a deleted attachment goes with its page or by expunge
and the purge record of an attachment is never a retention purge (X-3, X-6); the same-version
condition reads the rule version the peer reported in the last completed pull from it (X-3); and
a delete record carries its origin's creation time, its stored time and running-time reading
being kept in a site-local receipt, so that both clocks of K-2 can be read after its change row
is pruned.

**The purge set.** `Purge(entity)` is a replicated change that adds a `PurgedEntity` row: entity
id, type, reason, HLC and actor. The set only grows, is never pruned, and travels in seed exports.
**Purged is final**, whatever the HLCs involved:

- A change whose entity is purged, or whose owning entity is purged (the page of a revision or
  attachment, the document of a version, the source of a generation), is a recorded no-op. That
  includes `Restore`. (As first decided. Rule X-9 now gives every change a purge scope, which
  for derived data reaches the page or document of its source.)
- A dependency on a purged entity is **satisfied**: the row in the set proves the entity existed,
  so nothing buffers waiting for it.
- A reference to a purged entity is **ineffective by projection**. A page whose requested parent
  is purged goes to the root, by the existing tree rule. Content whose project is purged is
  **orphaned**: invisible to everyone except System Administrators, listed on the dashboard, never
  purged by retention, until an administrator moves it to a project or expunges it.

**Retention.** The retention job at either site issues a purge for an entity when all of these
hold: it is deleted by projection and not delete-conflicted; for a project, it has no unseen
content; every registered peer's applied watermark has passed its latest delete record; and the
minimum age (default 90 days; measured by `CreatedAt` when this record was written, and on the
two clocks of rule K-2 now) has passed since that delete. A purge names
entities explicitly: for a project, one purge per page and document it holds, then the project. An
item that reaches a purged project afterwards was not named and becomes orphaned at both sites
rather than disappearing at one. Two sites issuing the same purge is idempotent.

**What a purge removes.** The entity's rows, revisions or versions, attachments, derivation
generations, chunks, embeddings and rendered views. Citations to it keep their row and lose their
quoted text. The payloads of its remaining change-log rows are replaced by stubs, so sequences
stay gap-free and neither a peer nor a seed is sent the content again. Its blobs become
unreferenced and pass through the ordinary two-phase collector.

**Project keys.** A deleted project keeps its key until it is purged. Key allocation therefore
depends only on replicated state (project rows and the purge set), deleting and restoring a
project never moves a key to another project, and a key is freed at both sites at the same point
in the replicated order.

**Expunge.** A System Administrator may issue the same purge at once, for a live or deleted page,
document, attachment or project, without waiting for acknowledgement or age. It requires the
entity id (never a key), a reason, and is audited. In addition to the above, an expunge redacts
every message whose prompt sources include a purged source, replacing its content with a notice,
and condemns the entity's blobs, where nothing else references them, for sweeping without the
grace period once no running backup pins them. Its report lists every backup in the pool that
still contains the content.

## Consequences

- Deleted content leaves the live system after the peer has acknowledged the delete and 90 days
  have passed, not after fifteen months, and promptly when expunged.
- Hard deletion converges like every other operation: it is a set union, not a timer.
- The purge set grows for the life of the deployment. Each row is on the order of a hundred bytes
  with its index.
- An edit made in the unreplicated tail of a restored backup, to an entity purged in the meantime,
  is dropped and recorded on the dashboard. This is the accepted cost of "purged is final".
- **Backups are immutable and are not rewritten by an expunge.** Content remains in older backups
  until the operator prunes them or decides to keep them under separate custody. Restoring such a
  backup brings the content back only until replay re-applies the purge; a single-site restore has
  no replay, so the report of affected backups matters most there.
- A partitioned peer applies an expunge when the link returns. Until then the content is still
  present at that site, and the dashboard shows which sites have applied it.
- Expunge is irreversible except from a backup taken before it.
- The harness gains cases for a purge delivered before and after a late edit, restore or move; a
  move into a project that is purged meanwhile; the same purge issued at both sites; and key
  allocation across delete, restore and purge.
