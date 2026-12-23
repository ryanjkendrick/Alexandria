# ADR-0008: Content-addressed blob store

**Status:** Accepted
**Date:** 2026-10-29

## Context

Uploaded documents, attachments, extracted images and converted renderings must be stored,
versioned, replicated between sites and backed up. Files can be large and are frequently
duplicated across projects.

## Options considered

1. **Files in the database** as binary columns. Simple transactions, but bloats the database,
   slows dumps and makes incremental backup and replication of large files expensive.
2. **Files on disk by entity id** (one path per document version). Straightforward, but
   duplicates are stored twice, replication must track mutable paths, and corruption is not
   detectable.
3. **Content-addressed store**: bytes stored once under their SHA-256 hash; entities reference
   the hash; files are immutable.

## Decision

Option 3. Blobs live under `<data-root>/blobs/<aa>/<bb>/<hash>` with a metadata sidecar. A `Blob`
table indexes them; references are derived by query, never stored as a replicated count. Blobs are
only ever created or garbage-collected, never modified.

## Consequences

- Replication of files is trivial: a change lists the hashes it needs; the receiver fetches those
  it lacks and verifies them. No conflicts are possible.
- Backups are incremental by construction: copy hashes not already in the backup pool.
- Deduplication is free, including across projects and sites.
- Integrity is verifiable at any time by rehashing.
- Immutability guarantees unchanged bytes only while the bytes exist, so every check-then-use path
  (backup dump, upload dedup, replication prefetch) races with garbage collection. Collection is
  therefore **two-phase**: unreferenced blobs are condemned first and swept only after a grace
  period longer than the longest backup, and any new reference, dedup hit or prefetch cancels the
  condemnation, while the pin of a backup or of a seed export only holds the blob. Dedup and
  prefetch pin in the same transaction as their check; backups pin the hash set read from the dump's
  snapshot through a second connection at once (below); the blobs named by a change waiting in the
  replication buffer are live for as long as it waits, since a prefetch pin is far shorter than a
  buffer stay, and so are the blobs named by any unpruned change row, so a vector blob is never
  swept while the change naming it can still be served to a peer or a restoring site. Pruning a
  shared backup pool holds the pool lock exclusively, a running backup holds it shared, and prune
  treats every hash referenced by any retained manifest or pinned by a backup in progress as live.
- Tombstone retention and the sweep grace period together guarantee that late-arriving
  replication and restored backups never reference missing bytes.
- Rendered views (reading-view HTML, extracted images) are **not** stored in the blob pool. They
  are site-local derived data produced on demand at whichever site displays a document, kept in a
  separate cache directory tracked by `RenderedArtifact` with its own eviction, and never seen by
  the blob collector, which never looks outside the pool (what keeps a blob there is rule K-5). Storing them in the pool
  would have had the collector delete them, and treating them as replicated would have been wasted
  bandwidth for something every site can regenerate.
- Backups pin exactly the set of blobs their dump references, read from the dump's own snapshot
  (PostgreSQL: a read-only exporting transaction supplies the hashes, a second connection commits
  the pins; SQLite: the hashes are read from the completed backup file), and no blob is swept while
  a backup stands between its snapshot and its committed pins, whatever the grace period (K-5).
