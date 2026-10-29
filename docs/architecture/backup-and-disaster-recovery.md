# Backup and Disaster Recovery

## Objectives

| Objective | Target (default configuration) |
|-----------|--------------------------------|
| Recovery point objective (RPO), single-site loss, multi-site deployment | Replication lag at the moment of failure (seconds under normal conditions) |
| RPO, single-site loss, single-site deployment | Age of the last backup (default: 24 hours; configurable to hourly) |
| Recovery time objective (RTO), rebuild a site | Under 4 hours for 100 GB of content, assuming hardware is available |
| RTO, service continuity in multi-site deployment | Zero: users move to the other site's address |
| Accidental deletion or bad edit | Minutes: restore from page revision or document version history, no backup needed |

## What must be protected

| Asset | Location | Backup method |
|-------|----------|---------------|
| Database | PostgreSQL or SQLite | Logical dump (`pg_dump` custom format, or the SQLite online backup API) taken by Alexandria; or the operator's own database backup tooling |
| Blob store | `<data-root>/blobs` | Incremental copy: because blobs are immutable and content-addressed, a backup only copies hashes not already present in the backup set |
| Data-protection keys | `<data-root>/keys` | Copied with the backup; required to read existing session cookies and encrypted settings |
| Site certificate and key | Operator-managed | Backed up by the operator's PKI process; not included in Alexandria backups |
| Configuration | `appsettings*.json`, environment, secrets file | Copied (secrets file optional, encrypted) |
| Models | `<data-root>/models` | Optional inclusion; large, but on an isolated network they may be hard to obtain again |
| Converted-document cache, full-text index, vector index | Derived | Not backed up; rebuilt after restore |

## Built-in backup

The CLI and the admin UI expose the same operations:

```
alexandria backup create   [--target <path>] [--include-models] [--full]
alexandria backup list     [--target <path>]
alexandria backup verify   <backup-id>      # checksums and a trial restore into a temporary database
alexandria backup prune    [--keep-daily 14 --keep-weekly 8 --keep-monthly 12]
alexandria restore         <backup-id> [--to <data-root>] [--database <connection>]
```

A backup set is a directory:

```
<target>/<site-id>/
  manifest.json           # backup id, timestamp, replication cursors, schema version, file list with SHA-256
  database/<timestamp>.dump
  blobs/ab/cd/<hash>      # content-addressed pool shared by all backups in this target
  keys/
  config/
  models/                 # optional
```

The pool layout means daily backups cost only the new blobs plus one database dump. `verify`
restores the dump into a scratch database, checks every referenced blob is present with the right
hash, and records the result; the dashboard warns when the latest backup is unverified or older
than the configured window.

The backup job runs on the site-local scheduler (default nightly) and writes to a target that
should be on different storage from the data root: a second disk, a network share, or removable
media for an offline copy. Backups are site-local; each site backs itself up.

### Consistency

The database dump is a single consistent snapshot. Blobs referenced by that snapshot are copied
after the dump; because blobs are immutable, any blob referenced by the dump exists and is
unchanged when copied. Blobs written after the dump may also be copied and are harmless.

## Restore scenarios

### Lost database, intact blobs

Restore the dump; start the application; it reconciles the `Blob` table against the blob store and
rebuilds derived indexes in the background. Changes made after the dump are recovered from the peer
site by replication (the restored cursors tell the peer where to resume) if the deployment has one.

### Lost site (hardware or storage)

Multi-site deployment:

1. Users use the other site's address (announce it; no DNS or load-balancer change needed).
2. Provision replacement hardware and install the bundle.
3. Either `alexandria restore` from the latest backup and let replication catch up, or
   `alexandria site seed --from <peer>` to rebuild from the surviving peer when there is no recent
   backup. Seeding streams the full change history and blobs; the application serves reads once
   the seed completes.
4. Re-register the site certificate with peers if it was reissued.

Single-site deployment: steps 2 and 3 with restore only; data created after the last backup is
lost.

### Accidental mass deletion or malicious edits

Deletions are soft, revisions are immutable, and both replicate. Restore from history in the UI or
with `alexandria content restore --project <key> --before <timestamp>`, which creates new revisions
restoring state as of a time. Replication propagates the restoration like any edit. Only if
tombstones have been purged by retention is a backup needed.

### Corrupted or compromised content replicated to all sites

Replication cannot distinguish a bad edit from a good one, so backups remain essential in
multi-site deployments. Restore the earliest clean backup to one site, stop replication, and either
reseed the other sites from it (fast, loses their post-incident changes) or re-enable replication
and resolve the conflicts the dashboard reports (slower, keeps good changes).

## Point-in-time recovery

For PostgreSQL deployments that need finer RPO on a single site, continuous WAL archiving can be
enabled by the operator independently of Alexandria backups; blobs are append-only so the blob
pool at any time is a superset of what any earlier database state references.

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
| Restore drill into a scratch environment | Quarterly |
| Review dashboard: backup age, verification, replication lag | Daily |
| Test site failover (users switch address) | Twice a year |
