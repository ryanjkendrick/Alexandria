# Backup and Disaster Recovery

## Objectives

| Objective | Target (default configuration) |
|-----------|--------------------------------|
| Recovery point objective (RPO), single-site loss, multi-site deployment | Replication lag at the moment of failure (seconds under normal conditions) |
| RPO, single-site loss, single-site deployment | Age of the last backup (default: 24 hours; configurable to hourly) |
| Recovery time objective (RTO), rebuild a site | Under 4 hours for 100 GB of content, assuming hardware is available |
| RTO, service continuity in multi-site deployment | Minutes: the time for users to be told and to open the other site's address and log in. Active sessions and unsaved edits at the lost site are gone. |
| Accidental deletion or bad edit | Minutes: restore from page revision or document version history, no backup needed |

Backup tooling is part of the first release, not a later phase: the change log, tombstone
retention and blob garbage collection are all specified relative to backup retention, so none of
them can ship without it.

## What must be protected

| Asset | Location | Backup method |
|-------|----------|---------------|
| Database | PostgreSQL or SQLite | Logical dump (`pg_dump` custom format, or the SQLite online backup API) taken by Alexandria; or the operator's own database backup tooling |
| Blob store | `<data-root>/blobs` | Incremental copy: because blobs are immutable and content-addressed, a backup only copies hashes not already present in the backup set |
| Data-protection key ring | `<data-root>/keys` | Copied with the backup. Keys are certificate-protected, so they are usable on other hardware if the certificate is available from the PKI. Losing them costs only active sessions and outstanding content capabilities. |
| Site certificate and key | Operator-managed | Backed up by the operator's PKI process; not included in Alexandria backups |
| Configuration | `appsettings*.json`, environment, secrets file | Copied (secrets file optional; it is plain text under restricted permissions, so the backup target must be equally restricted) |
| Models | `<data-root>/models` | Optional inclusion; large, but on an isolated network they may be hard to obtain again |
| Converted-document cache, full-text index, vector index | Derived | Not backed up; rebuilt after restore |

## Built-in backup

The CLI and the admin UI expose the same operations:

```
alexandria backup create   [--target <path>] [--include-models] [--full]
alexandria backup list     [--target <path>]
alexandria backup verify   <backup-id>      # checksums and a trial restore into a temporary database
alexandria backup prune    [--keep-daily 14 --keep-weekly 8 --keep-monthly 12]
alexandria restore         <backup-id> [--to <data-root>] [--database <connection>] [--isolated]
```

A backup set is a directory:

```
<target>/<site-id>/
  manifest.json           # backup id, timestamp, site incarnation, replication cursors, schema version, file list with SHA-256
  database/<timestamp>.dump
  blobs/ab/cd/<hash>      # content-addressed pool shared by all backups in this target
  keys/
  config/
  models/                 # optional
```

The pool layout means daily backups cost only the new blobs plus one database dump. `verify`
restores the dump into a scratch database (on PostgreSQL this needs the `CREATEDB` privilege for
the backup role, or a pre-created scratch database), checks every referenced blob is present with
the right hash, and records the result; the dashboard warns when the latest backup is unverified or
older than the configured window.

The backup job runs on the site-local scheduler (default nightly) and writes to a target that
should be on different storage from the data root: a second disk, a network share, or removable
media for an offline copy. Backups are site-local; each site backs itself up. The backup job runs
in the worker, separately from extraction, so terminating a hostile parse never terminates a
backup.

### Consistency between the dump and the blob pool

The database dump is a single consistent snapshot, but the blob store is not frozen with it: a
dump can reference a blob whose last retaining reference expires moments later, and garbage
collection could remove it before the backup copies it. Blob immutability guarantees unchanged
bytes only while the bytes exist. The backup therefore runs as a state machine with a **GC
barrier**:

1. Open the backup record and take the dump.
2. Read the set of blob hashes the dump references and write them to `BackupPin` for this backup,
   in one transaction. Garbage collection never deletes a pinned hash.
3. Copy every pinned hash not already in the pool; verify each copy by rehashing.
4. Write the manifest, run verification, mark the backup complete.
5. Release the pins.

Pins belonging to a backup that has crashed or been abandoned expire after a configurable grace
period (default 48 hours) and are released by the next backup run, which also marks the
incomplete backup as failed. The garbage collector additionally treats every hash referenced by
any **retained backup manifest** in a shared pool as live when pruning that pool, so `prune`
removes only blobs that no retained backup references. The harness interleaves dump, reference
expiry, GC, copy and backup failure and asserts that every backup declared complete restores with
all its bytes.

## Restore state machine

A restored site has gone back in time relative to its peer and must not accept writes until it is
coherent again. `alexandria restore` runs these steps in order and records which step it is in, so
an interrupted restore resumes rather than repeats:

1. **Restore the consistent cut.** Load the dump, place the blobs, place the key ring and
   configuration. The site is closed to users.
2. **Allocate a fresh incarnation.** A new random incarnation identifier is generated and the
   incarnation recorded in the backup is added to the site's retired list. The identifier is
   random, not an increment of the snapshot's value, so restoring the same backup twice produces
   two distinct incarnations and the peer can never confuse them. The retired incarnation is
   **fenced**: the peer rejects any further changes under it, which protects against a stale
   instance of the old site coming back online.
3. **Replay all required origin streams with dependency handling.** The peer still holds this
   site's own changes from the retired incarnation that were made after the backup, as well as
   its own changes. Both streams are pulled from the snapshot's cursors with the normal protocol;
   changes whose dependencies have not yet arrived (a page created here inside a project the peer
   created after the backup) are buffered until they have, exactly as during ordinary replication.
   The site stays closed until both streams are drained and the buffer is empty.
4. **Check for pruned history.** If the peer reports that the snapshot's cursor for any stream is
   older than its retained log, the restore cannot be made coherent by replay. The tool stops and
   says so; the operator then runs `alexandria site seed --from <peer>` instead (which restores
   the peer's snapshot and catches up) rather than the backup being silently treated as caught up.
5. **Open for writes.** Rebuild derived indexes in the background; the dashboard shows the index
   warming state.

`--isolated` performs step 1 and 2 only and leaves replication disabled: it is the mode for
deliberately restoring clean content after an incident without automatically replaying the
incident's changes. The operator then decides whether to reseed the peer from this site or to
re-enable replication and resolve the reported conflicts.

The same state machine applies to a seed from a peer, which is a restore of the peer's snapshot
under a new site id (new site) or a fresh incarnation (rebuilt site), followed by catch-up.

## Restore scenarios

### Lost database, intact blobs

Run the restore state machine from the latest backup; blobs already present are reused, the `Blob`
table is reconciled against the store, and derived indexes are rebuilt.

### Lost site (hardware or storage)

Multi-site deployment:

1. Users use the other site's address (announce it; no DNS or load-balancer change needed).
2. Provision replacement hardware and install the bundle. Obtain the site certificate and the
   data-protection certificate from the PKI.
3. Either `alexandria restore` from the latest backup, or `alexandria site seed --from <peer>` when
   there is no recent backup or the backup's history has been pruned at the peer.
4. Re-register the site certificate with the peer if it was reissued under a different subject.

Single-site deployment: steps 2 and 3 with restore only; data created after the last backup is
lost.

### Accidental mass deletion or malicious edits

Deletions are soft, revisions are immutable, and both replicate. Restore from history in the UI or
with `alexandria content restore --project <key> --before <timestamp>`, which creates new revisions
restoring state as of a time. Replication propagates the restoration like any edit. Only if
tombstones have been purged by retention is a backup needed.

### Corrupted or compromised content replicated to all sites

Replication cannot distinguish a bad edit from a good one, so backups remain essential in
multi-site deployments. Restore the earliest clean backup to one site with `--isolated`, then
either reseed the other site from it (fast, loses its post-incident changes) or re-enable
replication and resolve the conflicts the dashboard reports (slower, keeps good changes).

## Point-in-time recovery

For PostgreSQL deployments that need finer RPO on a single site, continuous WAL archiving can be
enabled by the operator independently of Alexandria backups; blobs are append-only so the blob
pool at any time is a superset of what any earlier database state references, provided the GC
barrier above is respected by the operator's own tooling (pin, or pause GC, while copying).

## Portable export

`alexandria export` produces a self-describing archive (JSON manifest, Markdown pages with front
matter, original documents, history). It is slower and larger than a backup but independent of
database version and application version, which makes it the right format for long-term archival
and for moving content to a network with no link. Treat it as a complement to, not a replacement
for, backups.

## Operator runbook summary

| Task | Frequency |
|------|-----------|
| Backup create (automated) | Nightly, hourly for busy sites |
| Backup verify (automated) | After every backup |
| Copy latest backup to offline media | Weekly |
| Restore drill into a scratch environment, including a double restore of one backup | Quarterly |
| Review dashboard: backup age, verification, replication lag, buffered changes, directory reachability | Daily |
| Test site failover (users switch address) | Twice a year |
