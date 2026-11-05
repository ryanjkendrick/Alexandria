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
  period longer than the longest backup, and any new reference, dedup hit, prefetch or pin cancels
  the condemnation. Dedup and prefetch pin in the same transaction as their check; backups pin
  inside the dump's own snapshot. Pruning a shared backup pool holds a pool lock and treats every
  hash referenced by any retained manifest or pinned by a backup in progress as live.
- Tombstone retention and the sweep grace period together guarantee that late-arriving
  replication and restored backups never reference missing bytes.
- Derived artefacts (converted HTML, extracted images) are stored in the same pool under a key
  derived from the source hash and the renderer version, and are site-local (not replicated).
