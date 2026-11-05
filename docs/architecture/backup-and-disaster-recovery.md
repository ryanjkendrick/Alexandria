# Backup and Disaster Recovery

## Objectives

| Objective | Target (default configuration) |
|-----------|--------------------------------|
| Recovery point objective (RPO), single-site loss, multi-site deployment | Replication lag at the moment of failure (seconds under normal conditions) |
| RPO, single-site loss, single-site deployment | Age of the last backup (default: 24 hours; configurable to hourly) |
| Recovery time objective (RTO), rebuild a site | Under 4 hours for 100 GB of content, assuming hardware is available |
| RTO, service continuity in multi-site deployment | Minutes: the time for users to be told and to open the other site's address and log in. Active sessions and unsaved edits at the lost site are gone. |
| Accidental deletion or bad edit | Minutes: restore from page revision or document version history, no backup needed |

Backup tooling, including the nightly scheduler and prune, is part of the first release, not a
later phase: the change log, tombstone retention and blob garbage collection are all specified
relative to backup retention, so none of them can ship without it.

## What must be protected

| Asset | Location | Backup method |
|-------|----------|---------------|
| Database | PostgreSQL or SQLite | Logical dump (`pg_dump` custom format, or the SQLite online backup API) taken by Alexandria; or the operator's own database backup tooling |
| Blob store | `<data-root>/blobs` | Incremental copy: because blobs are immutable and content-addressed, a backup only copies hashes not already present in the backup set |
| Data-protection key ring | `<data-root>/keys` | Copied with the backup. Keys are certificate-protected, so they are usable on other hardware if the certificate's private key is available. PKIs do not usually escrow private keys, so the data-protection certificate is exported (PFX) and stored with the operator's secrets, not merely "obtainable from the PKI". Losing the ring costs only active sessions and outstanding content capabilities. |
| Site certificate and key | Operator-managed | Backed up by the operator's PKI process; not included in Alexandria backups |
| Configuration | `appsettings*.json`, environment, secrets file | Copied (secrets file optional; it is plain text under restricted permissions, so the backup target must be equally restricted) |
| Models | `<data-root>/models` | Optional inclusion; large, but on an isolated network they may be hard to obtain again |
| Rendered-view cache, converted-document artefacts, full-text index, vector index | Derived, site-local | Not backed up; regenerated on demand after restore (a document is downloadable at once and viewable after its first render) |

## Built-in backup

The CLI and the admin UI expose the same operations:

```
alexandria backup create   [--target <path>] [--include-models] [--full]
alexandria backup list     [--target <path>]
alexandria backup verify   <backup-id>      # checksums and a trial restore into a temporary database
alexandria backup prune    [--keep-daily 14 --keep-weekly 8 --keep-monthly 12]
alexandria restore         <backup-id> [--to <data-root>] [--database <connection>] [--rejoin]
alexandria site seed       --from <peer>
alexandria site export     --seed <path>    # replicated tables only, for seeding
```

A backup target holds many backups that share one content-addressed pool. Per-backup files live
in their own directory so that no backup overwrites another's manifest, keys or configuration:

```
<target>/<site-id>/
  backups/<backup-id>/
    manifest.json         # backup id, timestamp, site incarnation and counters, replication cursors, schema version, file list with SHA-256
    database.dump
    keys/
    config/
  blobs/ab/cd/<hash>      # content-addressed pool shared by all backups in this target
  models/<hash>           # optional, shared by all backups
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

## Garbage collection barrier

The database dump is a single consistent snapshot, but the blob store is not frozen with it.
Several operations check that a blob exists and then rely on it a moment later: a backup dump that
references a blob; an upload whose hash already exists (the bytes are discarded); a replication
batch whose referenced blob is already present (the fetch is skipped). If garbage collection runs
between the check and the use, each of them ends with a reference to missing bytes. Immutability
guarantees unchanged bytes only while the bytes exist.

Garbage collection is therefore **two-phase with a grace period**, and every check-then-use path
pins:

1. **Condemn.** A collector pass marks each unreferenced, unpinned blob with `CondemnedAt` instead
   of deleting it.
2. **Sweep.** A later pass deletes blobs whose `CondemnedAt` is older than the grace period
   (default 72 hours, which must exceed the longest backup run) and that are still unreferenced
   and unpinned.
3. **Cancel.** Any new reference, dedup hit, replication prefetch or pin clears `CondemnedAt`.
   Upload dedup and replication prefetch write a short-lived `BlobPin` in the same transaction as
   the check, so there is no window at all for those paths.

The collector derives liveness from replicated rows (`DocumentVersion`, `Attachment`,
`PublishEmbeddings` vector blobs) only. The **rendered-view cache** is a separate store under
`<data-root>/cache/rendered/` with its own size- and age-based eviction and is never seen by the
blob collector.

### Pinning for a backup

Backups must pin exactly the set of blobs their dump references, and the pins must be visible to
the collector before the copy starts. The procedure differs per database because of how each
exposes a snapshot:

**PostgreSQL.** Two connections:

1. Connection 1 opens `BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY`, calls
   `pg_export_snapshot()`, reads every referenced blob hash **inside that snapshot** into memory,
   and stays open for the whole dump. `pg_dump --snapshot=<id>` attaches to the same snapshot, so
   the dump and the hash set are the same consistent cut. (The exporting transaction must stay
   open until the dump has attached; committing it would invalidate the snapshot. A transaction
   that has imported a snapshot cannot also write, which is why the pins are not written here.)
2. Connection 2, an ordinary read-write transaction, inserts the `BlobPin` rows for those hashes and
   **commits immediately**, before the copy begins. The few milliseconds between the snapshot and
   the committed pins are covered by the sweep grace period: a blob referenced at snapshot time
   cannot have been condemned and swept within it.

**SQLite.** The online backup API copies pages from the live database, so a hash set read before
the copy completes could miss an upload committed during it. The backup therefore holds the
single-writer lock for the duration of `BackupDatabase` (which on a local disk is short), then
reads the referenced hashes **from the completed backup file**, so the pinned set is exactly what
the dump references; the pins are then written and committed before the copy begins, under the same
grace-period cover.

With the hashes pinned:

3. Copy every pinned hash not already in the pool; verify each copy by rehashing.
4. Write the manifest, run verification, mark the backup complete.
5. Release the pins.

Pins belonging to a backup that has crashed or been abandoned expire after the grace period and are
released by the next backup run, which also marks the incomplete backup as failed.

The backup **pool** has its own rule: `prune` takes a pool lock, and treats as live every hash
referenced by any retained manifest **and** every hash pinned by a backup in progress (whose
manifest does not yet exist), so a running `create` that found a hash already in the pool cannot
have it pruned from under it.

The harness interleaves dump, reference expiry, condemn, sweep, copy, dedup, prefetch and backup
failure and asserts that every backup declared complete restores with all its bytes and that no
upload or applied change ever references missing bytes.

## Restore state machine

A restored site has gone back in time relative to its peer and must not accept replicated writes
until it is coherent again. `alexandria restore` runs these steps in order and records which step
it is in (`BackupRecord.Step`), so an interrupted restore resumes rather than repeats. **Restore is
isolated by default**: it rejoins the peer only with `--rejoin`, so a drill into a scratch
environment cannot fence production by accident.

**Running services.** The restore cannot replace a database that the web or worker service has
open (on Windows the files are locked; on Linux replacing an open SQLite file corrupts its WAL
state). `alexandria restore` therefore stops the `alexandria` web and worker services, performs
step 1, and starts the web service in **maintenance mode** (no user traffic, no jobs) to run the
remaining steps; the service opens for users only at step 5. On PostgreSQL the database is restored
into a fresh database name and the connection string switched, so no live connections are
disturbed.

1. **Restore the consistent cut.** Load the dump, place the blobs, place the key ring and
   configuration. The site is closed to users. **All jobs are paused**: retention purge, garbage
   collection and re-ingestion must not run against a database that has gone back in time, and the
   restored `IngestionState` and index rows are marked stale for rebuild; the rendered-view cache
   is empty and refills on demand.
2. **Allocate a fresh incarnation.** A new random incarnation identifier is generated and adopted
   with the current HLC (`CurrentIncarnationHlc`). The restore asks the peer (if reachable) for
   every incarnation it knows for this site and merges all of them except the new one into the
   grow-only retired map, each with the **maximum** of the backup's own counter and the peer's
   received sequence for that incarnation. If the peer is unreachable, only the backup's counter is
   known; that is safe because fences only rise, and the peer raises the fence to cover whatever it
   received when the link returns (see the replication document). The identifier is random, not an
   increment of the snapshot's value, so restoring the same backup twice produces two distinct
   incarnations; the later one supersedes the earlier by HLC, and the peer retires the earlier
   automatically with a fence covering what it received. Fencing is a high-water mark: changes under
   a retired incarnation at or below its fence are still accepted, so the restored site's own
   unreplicated changes from the backup are not lost; a stale instance that is still running
   self-fences when it learns of the retirement.
3. **Check for pruned history** (before any replay). If the peer reports that the snapshot's
   watermark for any stream is older than its retained log, replay cannot make the site coherent.
   The tool stops and says so; the operator runs `alexandria site seed --from <peer>` instead. This
   check also runs whenever replication is re-enabled after an isolated restore.
4. **Replay all required origin streams with dependency handling.** The peer holds this site's
   own changes from retired incarnations up to their fences, as well as its own changes. All
   streams are pulled from the snapshot's cursors with the normal protocol, including
   received-cursor advancement past buffered changes. The drain target is a **high-water mark
   captured at the start of this step** (the peer's current sequences and fences), not a moving
   target. Changes with unmet dependencies are buffered as during ordinary replication.
5. **Open.** Once the high-water mark is reached and the buffer holds nothing below it, the site
   opens for users and jobs resume; derived indexes rebuild in the background and the dashboard
   shows the warming state. If the peer is **unreachable**, the operator may open the site in
   **degraded** mode with replay pending: with a fresh incarnation and last-writer-wins this is
   equivalent to an ordinary partition and converges when the link returns, with the retired
   incarnation's fence rising at that point to cover what the peer had received; only the
   pruned-history check (step 3) must still pass before replication resumes.

Without `--rejoin`, the state machine runs steps 1 and 2 (with the peer's incarnation list fetched
if reachable, otherwise the backup's own) and stops with replication disabled. That is the mode
for drills and for deliberately restoring clean content after an incident without automatically
replaying the incident's changes. Re-enabling replication later runs steps 3 to 5.

A **seed** uses the same machine with a seed export in place of a backup: the export contains
replicated tables only, so the new or rebuilt site starts with empty site-local tables and its own
key ring and configuration (see the replication document). A rebuilt site therefore loses its
previous personal access tokens, user preferences, inference host registrations and rendered
cache, and the tool reports this.

## Restore scenarios

### Lost database, intact blobs

Run the restore state machine with `--rejoin` from the latest backup; blobs already present are
reused, the `Blob` table is reconciled against the store, and derived indexes and rendered views
are rebuilt on demand.

### Lost site (hardware or storage)

Multi-site deployment:

1. Users use the other site's address (announce it; no DNS or load-balancer change needed).
2. Provision replacement hardware and install the bundle. Obtain the site certificate and the
   data-protection certificate PFX from the operator's secrets store.
3. Either `alexandria restore --rejoin` from the latest backup, or `alexandria site seed --from
   <peer>` when there is no recent backup or the backup's history has been pruned at the peer.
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
multi-site deployments. Restore the earliest clean backup to one site without `--rejoin`, then
either reseed the other site from it (fast, loses its post-incident changes) or re-enable
replication (which runs the pruned-history check) and resolve the conflicts the dashboard reports
(slower, keeps good changes).

## Point-in-time recovery

For PostgreSQL deployments that need finer RPO on a single site, continuous WAL archiving can be
enabled by the operator independently of Alexandria backups. The blob pool is **not** a superset
of what every earlier database state references once garbage collection has swept, so point-in-time
recovery to a time *T* needs blob storage snapshots that cover *T* (filesystem snapshots taken at
least as often as the sweep grace period), or a grace period longer than the intended recovery
window.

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
| Restore drill into a scratch environment (isolated, never `--rejoin`), including a double restore of one backup | Quarterly |
| Review dashboard: backup age, verification, replication lag, buffered changes, clock-skew alerts, condemned blobs, directory reachability | Daily |
| Test site failover (users switch address) | Twice a year |
