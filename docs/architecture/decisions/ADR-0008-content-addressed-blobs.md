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
table indexes them and counts references. Blobs are only ever created or garbage-collected, never
modified.

## Consequences

- Replication of files is trivial: a change lists the hashes it needs; the receiver fetches those
  it lacks and verifies them. No conflicts are possible.
- Backups are incremental by construction: copy hashes not already in the backup pool.
- Deduplication is free, including across projects and sites.
- Integrity is verifiable at any time by rehashing.
- Garbage collection of unreferenced blobs runs as a retention job and respects the tombstone
  retention window so that late-arriving replication never references missing bytes.
- Immutability does not by itself make a backup consistent: a dump can reference a blob whose
  last retaining reference expires before the copy runs. Backups therefore pin the hashes a dump
  references until the copy is verified, the collector never deletes a pinned hash, and pruning a
  shared backup pool treats every hash referenced by any retained manifest as live.
- Derived artefacts (converted HTML, extracted images) are stored in the same pool under a key
  derived from the source hash and the renderer version, and are site-local (not replicated).
