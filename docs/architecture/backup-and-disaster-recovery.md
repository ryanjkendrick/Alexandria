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
later phase: blob garbage collection, the pruned-history check and audit retention are all
specified relative to backups, so none of them can ship without it.

## What must be protected

| Asset | Location | Backup method |
|-------|----------|---------------|
| Database | PostgreSQL or SQLite | Logical dump (`pg_dump` custom format, or the SQLite online backup API) taken by Alexandria; or the operator's own database backup tooling. A database brought back by that tooling, or by reverting a virtual-machine snapshot, is a restore like any other: it goes through the restore procedure and adopts a new incarnation before it opens, or it would reuse the sequences of its old incarnation for other changes (I-1, I-9). A site brought back without it is found out at its next exchange and stops (I-10); what it wrote until then has to be carried over by hand. The dump includes the `Change` table, which a restored site needs in order to hand its unreplicated changes to the peer (rule I-2) |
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
alexandria restore         <backup-id> [--to <data-root>] [--database <connection>] [--rejoin] [--keep-site-credentials] [--reset-peers]
alexandria site seed       --from <peer>
alexandria site export     --seed <path> [--with-blobs <directory>]   # replicated tables only, for seeding; blobs pinned, optionally copied to media
alexandria replication accept-skew --origin <site>   # let a stream deferred for clock skew through, unaltered
alexandria replication deregister  --peer <site>     # release a decommissioned peer's hold on the log and tombstones
alexandria content restore --project <key-or-id> --before <timestamp>   # prints the resolved project id and name, then asks for confirmation
alexandria content expunge --id <entity-id> [--id ...] --reason <text>  # replicated, audited hard deletion of entities, single revisions or conversations; by id only
alexandria content expunge --conversations-of <principal-id> [--kind <kind>] [--active-from <date> --active-to <date>] --reason <text>
alexandria account set-password <name-or-id>                            # console only: reset a local password, clear a restore's reset requirement
alexandria account set-name --id <principal-id> <name>                  # console only: give a local account a sign-in name
alexandria audit export    --before <date> --to <path>
```

Commands that change or remove content resolve a project **by id**. A key is accepted as a
convenience, but the command prints the id and name it resolved to and waits for confirmation,
and `content expunge` accepts an id only. `account set-password` resolves a sign-in name as rule P-10
says and prints the account's display name and id; an account whose name belongs to another is named by
its id. No sign-in name has the form of an id, so one is never taken for the other. `account set-name`
is the way back in when a name conflict has shut out every administrator: the account a name belongs
to may be a disabled one, and renaming either account takes an administrator. It accepts an id only,
and refuses a name that is taken like any other write. On SQLite, `content expunge` also reports
whether its own checkpoint has emptied the write-ahead log, and if not, that the running site goes on
trying.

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
   of deleting it. An expunge marks the blobs it leaves unreferenced itself, pinned or not.
2. **Sweep.** A later pass deletes blobs that were condemned longer ago than the grace period
   (default 72 hours, which must exceed the longest backup run) and that are still unreferenced and
   unpinned. A blob that an expunge condemned waits for no grace period (rule X-7). The grace
   period, like the life of a pin, must have passed on both clocks of rule K-2, so a wall clock that
   jumps ahead ends neither.
3. **Cancel.** Any new reference, dedup hit or replication prefetch clears `CondemnedAt`, and an
   expunge's mark with it. The pin of a backup or of a seed export only holds the blob: when it is
   released the blob is condemned as it was, and one that an expunge condemned goes at the next
   sweep. Upload dedup and replication prefetch write a short-lived `BlobPin` in the same
   transaction as the check, so there is no window at all for those paths.
4. **The final decision is serialised, blob by blob.** Putting a check and an insert in one
   transaction does not by itself stop a sweep deleting the file a moment later. A sweep
   therefore deletes a blob's bytes only after a transaction that locks that blob's row, checks
   again for references, pins and the backup barrier, and marks the row as being swept
   (`Blob.SweepingAt`). It deletes the file after that commit and the row after the file. Every
   path that pins or references a blob takes the same row lock, and one that finds the row
   marked treats the blob as absent: it waits for the row to go and then stores or fetches the
   bytes afresh. Files are written under a temporary name and renamed, so a new copy never
   meets one that is half deleted.

The collector derives liveness (rule K-5) from the rows that reference blobs (`DocumentVersion`,
`Attachment`), from the `BlobHashes` of every unpruned `Change` row, which is what keeps the
transport blob of a `PublishEmbeddings` until its change is pruned, from pins, **and from the
`BlobHashes` of every `BufferedChange`**: a change can wait in the buffer for a day or more, far
longer than a prefetch pin lives, and its bytes must still be present when it finally applies. The
applier re-checks presence at every apply, including retries from the buffer, and re-fetches under a
pin if a blob is missing anyway. The **rendered-view cache** is a separate store under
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
   open until the dump has attached; committing it would invalidate the snapshot. It is declared
   read-only so that it can never be the writer of the pins, which must commit at once rather than
   at the end of the dump.)
2. Connection 2, an ordinary read-write transaction, inserts the `BlobPin` rows for those hashes and
   **commits immediately**, before the copy begins.

The interval between the snapshot and the committed pins is covered by a **backup barrier**, not
by the sweep grace period: before connection 1 takes its snapshot, the backup records that it is
doing so (`BackupRecord.Step`) and commits, and while any backup stands between that record and
its pins **no sweep deletes anything**, with or without the grace period (rule K-5). The grace
period alone used to be the cover, but an expunge sweeps without it: a document expunged just
after the snapshot would have had its blob removed before the pins existed, leaving the dump
with a reference to missing bytes.

The barrier does not lapse by itself. It ends when the pins are committed or when the backup is
marked as failed, and only these may mark it: the backup itself; the next backup run, once the lease
the first one renews while it runs has run out; the collector, once that lease has run out and the
grace period has passed since the backup started, on both clocks of rule K-2; and a restore, which
marks every unfinished backup its dump holds. The transaction that writes the pins first checks that
its record still stands at the barrier, and the one that completes the backup that it still stands
at its pins; a backup that finds itself marked as failed stops there. So one that was paused past
its barrier cannot publish pins for bytes that have been swept meanwhile, nor be recorded as
complete without them.

A `backup create` that finds another backup's record at its barrier or at its pins, with a lease
that runs, waits for it. A record that is complete or failed holds up nobody, whatever its lease
says. If that backup completes or fails, or its lease runs out, the new one goes on, and in the last
case marks it as failed. If the lease is renewed meanwhile, the other backup is alive, and the new
one is refused and names it. The wait is therefore never longer than one lease. It also ends at a
site where no other process runs: the waiting process measures the running time itself, and stores
the counter at the interval as every process does.

The lease is a reading of the running-time counter (rule K-2) and not a time of day: a wall clock
that was far ahead when it was written, and is then put right, would otherwise hold up every backup
and every sweep until that day comes. It is longer than two times together: the longest the backup
goes without renewing it, which on SQLite is the whole copy, since the backup itself then holds the
only writer; and the five minutes that a running process may be ahead of the counter it last stored,
because the process that takes the backup measures from what is stored.

**SQLite.** The online backup API copies pages from the live database, so a hash set read before the
copy completes could miss an upload committed during it. The backup therefore holds the
single-writer lock for the duration of `BackupDatabase`, then reads the referenced hashes **from the
completed backup file**, so the pinned set is exactly what the dump references; the pins are then
written and committed before the copy begins, under the same backup barrier. While the lock is held,
user writes wait rather than fail, and the UI shows a "backup in progress" indicator. Where the web
process takes the backup they wait in its writer queue, whose time limit does not run meanwhile.
Where the CLI takes it, the web process is refused the file when its busy timeout ends; it then
looks for a backup record at its barrier whose lease still runs, and while there is one the write
goes on waiting. Without such a record, or once the lease has run out, it ends in the retryable
error. On a local disk the copy runs at disk speed, so a multi-gigabyte SQLite database pauses
writes for tens of seconds, which is one of the reasons PostgreSQL is recommended beyond the SQLite
sizing guidance. (Whether `BackupDatabase` is permitted while the source connection holds a `BEGIN
IMMEDIATE` transaction is to be confirmed in phase 1; if not, the lock is taken by the writer queue
itself, which simply stops dispatching writes for the duration.)

With the hashes pinned:

3. Take the pool lock **shared** and copy every pinned hash not already in the pool, verifying each
   copy by rehashing. The shared lock prevents a concurrent `prune` from deleting a hash between
   the presence check and the manifest that will reference it.
4. Write the manifest, run verification, mark the backup complete, release the pool lock.
5. Release the pins.

Pins belonging to a backup that has crashed or been abandoned are deleted by the write that marks it
as failed, and expire after the grace period in any case.

The backup **pool** has its own rule: `prune` takes the pool lock **exclusive**, and treats as live
every hash referenced by any retained manifest **and** every hash pinned by a backup in progress
(whose manifest does not yet exist), so a running `create` that found a hash already in the pool
cannot have it pruned from under it.

The harness interleaves dump, reference expiry, condemn, sweep, copy, dedup, prefetch, an expunge
between a backup's snapshot and its pins, a backup resumed after it was given up, a pin taken against
the final sweep decision, and backup failure and asserts that every backup declared complete
restores with all its bytes and that no upload or applied change ever references missing bytes.

## Restore state machine

A restored site has gone back in time relative to its peer and must not accept replicated writes
until it is coherent again. `alexandria restore` runs these steps in order and records which step
it is in, with the site's mode and the high-water mark (`SiteState`), so an interrupted restore
resumes rather than repeats. **Restore is
isolated by default**: it rejoins the peer only with `--rejoin`, so a drill into a scratch
environment cannot fence production by accident.

**Running services.** The restore cannot replace a database that the web or worker service has
open (on Windows the files are locked; on Linux replacing an open SQLite file corrupts its WAL
state). `alexandria restore` therefore stops the `alexandria` web and worker services, performs
step 1, and starts the web service in **maintenance mode** (no user traffic, no jobs, replication
puller, serving endpoint and hints all off) to run the remaining steps; the service opens for users
only at step 5 or at the "open isolated" step. On PostgreSQL the database is restored into a fresh
database name, so no live connections are disturbed. The backup's configuration is **merged**
into the live configuration, not copied over it: secrets and connection strings from the live
machine win, whether they come from the configuration file or from environment variables. The one
value the restore then changes is the database name in that live connection string, to the name
of the freshly restored database. Where the connection string comes from an environment variable
the tool cannot rewrite, it prints the new name and waits until the operator has set it.

1. **Restore the consistent cut.** Load the dump, place the blobs, place the key ring and
   configuration. The site is closed to users. **This step makes no replicated write** (rule I-9):
   everything it changes is site-local, and whatever a restore must record in a replicated table,
   such as the audit event for the credential reset or a password set at the console, is written
   under the new incarnation: the first in the transaction that adopts it (step 2), the second after
   it. A write made here would take the next sequence of the old incarnation, which the peer may
   already hold for a different change. **All jobs are paused**: retention purge, garbage collection
   and re-ingestion must not run against a database that has gone back in time. **What was under way
   at the backup is set aside:** a job that was running is queued again under its next lease token,
   every unfinished backup is marked as failed (the dump holds its own at the barrier), every pin is
   deleted but a seed export's whose blob is here, and so are the index feed and its cursors. No
   source counts as lexically indexed any more, and the full-text entries are built again from the
   chunks, which the backup holds; the rendered-view cache is empty and refills on demand.
   **Site-local security state is reset:** every personal access token is revoked, every session is
   ended, every inference host is disabled pending re-approval, and the list of profiles offered for
   general chat is emptied. A backup is a snapshot of the past, and the past may contain a token
   that was revoked or a host that was disabled *because of* the incident the restore is recovering
   from; none of these tables replicate, so no peer can correct them. `--keep-site-credentials`
   skips this reset, but for the sessions, which always end and cost each person one sign-in, for
   the "lost database, intact blobs" case where no revocation has happened since the backup; the
   choice is recorded with what was loaded (`SiteState`), because the reset's audit event comes
   later. **Local passwords** are replicated registers (`LocalCredential`), so the hashes in the
   backup may predate a password change or a disable. With `--rejoin`, step 4 brings them up to date
   before the site opens. Until then, and for good in an isolated or single-site restore, which has
   no peer to correct them, step 1 sets `RequireReset` on every local account: such an account
   cannot log in until an administrator resets its password or `alexandria account set-password`
   does so at the console. Break-glass accounts cannot wait for an administrator, because they are
   the way in when nothing else works, and cannot be left as they are either: the restore may be
   recovering from the very incident in which one of their passwords leaked and was rotated after
   the backup. The tool lists them, and **the site does not open, isolated or degraded, while an
   enabled break-glass account still requires a reset, or has no sign-in name that belongs to it**
   (rule P-10): the operator performing the restore, who already has the console, runs `alexandria
   account set-password` for each, and `account set-name` where it has no name or one that belongs
   to another. Both commands are accepted only once step 2 has adopted the new incarnation, because
   what they write is replicated, and from then on although the site is still in maintenance;
   nothing else that a person or a command writes there is, but the skew override, and a command
   that also enabled an account would be refused (rule I-9). They are refused for any other cause
   that refuses a write. One of these can be in the backup itself: a site that its peer had
   deregistered comes back with that fence, and while it stands neither a password nor a name can be
   set. Such a site opens by a restore that rejoins, once the peer has registered it again and the
   high-water mark is reached; or with `--keep-site-credentials`, which requires no reset, and then
   read-only under that fence, if each enabled break-glass account has its name already (rule K-4).
   A password set this way is a new write with a fresh HLC: it replicates when the site rejoins and,
   like any register, replaces an older change made at the peer. A write at this site that sets a
   password clears the requirement for that account in the same transaction, and a password that
   arrives by replication does not; it is cleared for every account when a rejoin's replay reaches
   its high-water mark, and `--keep-site-credentials` skips it. **Peer registrations and pinned
   thumbprints are kept**, because a pin can only narrow what the site accepts, and steps 2 to 4 of
   a `--rejoin` restore connect to the peer before any admin screen is open, so clearing the pins
   would either make those steps connect unpinned or make them fail. With `--rejoin` the tool prints
   the peer's registered issuer, subject and thumbprints and requires console confirmation before
   step 2 connects. `--reset-peers` clears the registrations for the case where a peer's certificate
   was compromised; it is incompatible with `--rejoin`, the site opens isolated, and the peer is
   re-registered through the admin UI before `alexandria replication enable`. Revocations, host
   disables, peer changes and removals from the general-chat list are also written as **replicated
   audit events**, and step 4 re-applies any such event found in the peer's stream for this site, so
   a revocation made before the incident at this site and already replicated takes effect again even
   with the flag.
2. **Allocate a fresh incarnation.** A new random incarnation identifier is generated. If the peer
   is reachable, the restore first calls its read-only `GET /replication/incarnations` (which
   records nothing about the caller), merges every `CurrentIncarnationHlc` it reports into the local
   HLC, and only then adopts the new incarnation with the current HLC (`CurrentIncarnationHlc`), so
   a slow machine clock cannot produce an adoption HLC below one the peer already holds. The
   adoption is judged by the clock guard as after a reboot, against the last HLC the backup holds: a
   time beyond the skew bound is accepted when the operating system reports its clock synchronised
   or the peer's clock in the incarnation answer agrees, and otherwise the adoption is refused as
   uncorroborated and nothing replicated is written (rule T-5); why it was refused and what the peer
   answered are recorded (rules K-2 and K-4). It is the new incarnation's first write, and logs an
   update of the site's own `Site` row, or its creation where the backup holds none (rule I-9). It
   merges every incarnation the peer knows for this site, except the new one, into the grow-only
   retired map, each with the **maximum** of the backup's own counter and the peer's received
   sequence for that incarnation. If the peer is unreachable, or is not asked because the backup
   holds it deregistered, or refuses the call because this site is not a registered peer there (rule
   K-4), only the backup's counter is known; that is safe because fences only rise, and the peer
   raises the fence to cover whatever it received when the link returns (see the replication
   document). The identifier is random, not an increment of the snapshot's value, so restoring the
   same backup twice produces two distinct incarnations; the later one supersedes the earlier by HLC
   among the non-retired incarnations, and the peer retires the earlier automatically with a fence
   covering what it received. It is the other way round only where the earlier was adopted at a time
   that the site's clock has not reached yet, and the later restore does not learn of it from the
   peer before the two exchange (rule I-6). Fencing is a high-water mark: changes under a retired
   incarnation at or below its fence are still accepted, so the restored site's own unreplicated
   changes from the backup are not lost; a stale instance that is still running self-fences when it
   learns of the retirement, and what it wrote until then is under the fence it reports and reaches
   the peer (rule I-8). The site also records a cursor for each incarnation of its own that it has
   just retired, at the sequence the backup had reached, so that its own earlier changes count as
   applied (rule I-7). Without it, a project deleted later would report all of its older content as
   unseen.
3. **Check for pruned history** (before any replay, and before the adoption writes anything). Each
   side reports, for every stream it holds, the lowest sequence from which it can serve: its first
   log row, or one past what it holds where it has no row of the stream, as a site seeded from its
   peer has none below its seed point. That is one past the stream's log start, which the backup
   holds and the restore keeps (rule K-1). If the snapshot's cursor for any stream is below that,
   replay cannot make the site coherent. The tool stops and says so; the operator runs `alexandria
   site seed --from <peer>` instead. This check also runs whenever replication is re-enabled after
   an isolated restore, and when a restore whose peer was out of reach first reaches it. It can also
   stop a restore later in its replay, since the peer may have pruned meanwhile: it is made again at
   every handshake, and on every answer to the call of a completion or of a start (rule I-7), and
   the remedy is the same seed. A site that is already open when it meets the condition, having
   opened degraded, does not take the stream across the gap: it raises an alert naming the peer,
   keeps working, and stays apart on the missing changes until it is seeded. What an instance that
   the site knows to be an older one of its peer has pruned stops no restore (rule I-7): the restore
   goes on and waits for the peer's current instance, and the tool says that it waits for that one.
   Where that one is lost for good, step 5 says what to do.

   Before this check comes another (rule I-10): whether the peer holds other changes than the loaded
   rows do. At the adoption of a restore that rejoins, both are made on the answer to the call of
   step 2 and before the clock guard judges the adoption: a restore that either stops reports that
   stop, and not that its time is uncorroborated. The restore compares the identifiers the peer
   gives with its log rows, and where the backup's log was pruned to exactly the sequence compared,
   with the identifier kept at the log start. A restore that finds another change there stops, and
   the remedy is a backup from before the site went back, or a seed.
4. **Replay all required origin streams with dependency handling.** The peer holds this site's own
   changes from retired incarnations up to their fences, as well as its own changes. All streams are
   pulled from the snapshot's cursors with the normal protocol, including received-cursor
   advancement past buffered changes. The drain target is a **high-water mark captured at the start
   of this step** (the peer's current sequences and fences), not a moving target. Changes with unmet
   dependencies are buffered as during ordinary replication. Where the peer never received the row
   of this site, because the site had pruned the change that created it, the replay does not bring
   back what this site wrote after the backup, though the peer may hold it (rule I-10). The site
   opens and raises an alert that names the peer and the stream. The peer shows pruned history then,
   and asks to be seeded: what it holds of that stream is copied out by hand before that, since the
   seed overwrites it. Where the mark of a stream falls during the replay, since the peer no longer
   holds what it had reported (rule I-7), the tool's report names the stream and says from what to
   what: those changes are lost with what the peer lost, but for any that the alert above says it
   holds.
5. **Open.** Once the high-water mark is reached and the buffer holds nothing below it, the site
   opens for users and jobs resume; derived indexes rebuild in the background and the dashboard
   shows the warming state. A site left with no peer opens over whatever the buffer holds, and shows
   the alerts of it (rule K-4). Any other opens only once the peer's current incarnation has told it
   what it has received (rule I-10): an older instance of the peer, left running beside a newer one,
   is not enough, gives no high-water mark once the site knows it for one (rule I-6), and is best
   stopped or cut off before the restore begins. Where the peer's current incarnation is lost for
   good, the restore is made again, with the older instance stopped or cut off, and with the
   acknowledgement that the peer is out of reach, or the peer is restored and its new instance
   answers. This holds also for a restore that was given the acknowledgement: once the peer's
   current incarnation has reported to it, it waits for that one and does not open degraded, unless
   it holds no row of the peer's site and an older instance is the last to answer. Where the restore
   is made again after it has received changes from the instance that is lost, it is made from a
   backup of the site as it stands, since no earlier backup holds them. If the peer is
   **unreachable**, or refuses the restore as not registered (rule K-4), the operator may open the
   site in **degraded** mode with replay pending: with a fresh incarnation and last-writer-wins this
   is equivalent to an ordinary partition and converges when the link returns, with the retired
   incarnation's fence rising at that point to cover what the peer had received; only the
   pruned-history check (step 3) must still pass before replication resumes. A restore that learns
   during its replay that its new incarnation is already retired, because a later restore of the
   same site superseded it, does not open: it is fenced (rule I-8), stays at its replay step refused
   as read-only, and completing it again answers the same.

Without `--rejoin`, the state machine runs steps 1 and 2 (with the peer's incarnation list fetched
through the read-only call if reachable, otherwise the backup's own) and then **opens isolated**:
jobs resume, users are admitted, and replication stays entirely off (puller, serving endpoint and
hints), so the peer cannot learn of the new incarnation by pulling from the restored site and retire
the production incarnation by accident. This is the mode for drills, for a single-site deployment
(which has no peer, so every restore is isolated and ends here) and for deliberately restoring clean
content after an incident. `alexandria replication enable` later runs steps 3 to 5 against a
high-water mark captured at that moment. It puts the site back into **maintenance mode** first and
reopens it at step 5, as `--rejoin` does: step 4 is where the revocations, disabled accounts,
changed passwords and removals made at the peer since the backup arrive, and users admitted before
it finishes would be using access the peer has since withdrawn. It is refused while step 3 fails. An
enable that does not go ahead leaves the site as it is, but for the record of a stop, of a refusal
as deregistered, or of an answer that ends an alert (rules K-2 and K-4), and says where the restore
stands: for a restore that the check of step 3 has stopped, and that is not open isolated, it
reports pruned history and no refusal, as completing that restore does: nothing is wrong with the
command, and the remedy is a seed (rule K-2). It reports the same where that check refuses the
enable itself and the site stays open isolated. What the peer reported in answer is not kept then,
and the next enable asks again.

**Have the peer register the site first** where the peer has deregistered it. An enable at a peer
that has deregistered this site is answered by that refusal. The site then stays open isolated and
becomes read-only at once, also for the users who were writing in it, and no command at the site
undoes that (rule K-4). Whichever instance of the peer refuses does this: an older one that still
runs is to be stopped, or cut off, before the enable. It writes again only once the peer has
registered it, a later enable has passed and an exchange has completed. Where the check of step 3
refuses that enable, the site stays open isolated and read-only. It may be enabled again, but that
passes only if the peer can by then serve what the site lacks. Otherwise it is seeded, or restored
from a later backup.

**Restore isolated a backup that holds the peer deregistered**, where the site is to work with that
peer again. With `--rejoin` such a restore asks the peer nothing (rule K-4), and adopts above those
incarnations of this site alone that its own rows name (rule I-6). The peer may know a later one,
which a restore made since that backup adopted at a time that the site's clock has not reached yet.
The site then opens, and is retired and becomes read-only for good once the peer is registered again
and the two exchange (rule I-8). The same restore made again ends in the same way until the site's
clock has passed that adoption. Restored without `--rejoin`, the site opens isolated; the peer is
registered at the site, and the site at the peer, before `alexandria replication enable`, which then
asks the peer and adopts above what it names. A site that has been retired so already has two more
ways out: a backup of the site as it stands is restored with `--rejoin`, since its rows do not hold
the peer deregistered, or the site is seeded. Whichever way such a site takes, the isolated restore
included, the peer first pulls what the site wrote (rule I-6): a restore of an earlier backup, or a
seed, does not bring back what the peer has not pulled. Where the peer cannot pull it, as where the
site was retired before it had registered the peer, the backup of the site as it stands is the way
to take: the restored site serves what was written there to the peer. If that restore stops at the
check of step 3, only a seed is left, and what the site wrote is copied out by hand before it.

**Expect the peer to hold the site's changes back for a time** after any of these ways. The site has
then adopted above the later adoption, so what it writes is stamped no earlier than that. Where that
time is more than the skew bound ahead of the peer's clock, the peer defers the site's changes, and
shows the alert of skew that names the site (rule T-4). Once it is open, the site writes and takes
the peer's changes as usual, but nobody at the peer sees its new changes until the peer's time has
come within the bound, when the next exchange applies them. Where that is soon, wait. Where it is
not, first see that the site's clock is right, and then run `alexandria replication accept-skew
--origin <site>` at the peer, once it has deferred something (rule T-6). That carries the peer's own
stamps ahead as well, until the wall clock has passed them. A peer that has already accepted in this
way what the site wrote under that later adoption defers nothing on this account.

**The site itself may have to wait before it opens.** The peer tells it when that later adoption was
made, and not how far the site's clock ran on after it. Where the site wrote under that adoption for
longer than the skew bound, the restored site may defer those changes when it pulls them back, also
where the peer has accepted them, and with them what the peer has written since it did. It then
stays in its replay, closed to users, until its time has come within the bound of them (rules T-4
and I-7). Where that is too long, run the same command at the site, with the site itself as the
origin, which is allowed during the replay (rule T-6). It accepts one origin at a time, and only
what has arrived by then: if the alert of skew still names an origin after the next exchange, the
site itself or the peer, run it again for the origin that the alert names. A seed waits so only
where it was taken before the peer had accepted those changes: one taken afterwards carries a clock
that is past them (rule T-5).

While the peer cannot be reached, `alexandria replication enable` changes nothing and writes
nothing: the site stays open isolated and the command says so, and whether the peer was out of
reach, has not registered the site, or was answered for only by an older instance of it, since no
alert tells the last two. It is not a refusal, since the check of step 3 has not run. A peer that
has not registered the site counts here as one that cannot be reached (rule K-4), and the remedy is
to have it register the site. So does a peer of which only an instance answers that the site knows
to be an older one (rule I-6): stop that instance, or cut it off, and enable once the current one is
in reach. Where the current one is lost for good, back the site up as it stands, since no earlier
backup holds what was written while it was isolated, and restore that backup with `--rejoin` and the
acknowledgement. An acknowledgement given with a restore without `--rejoin` counts for nothing, also
at a later enable (rule I-6). For a site that was enabled and then waits for an instance that is
lost, the way out is the same: a backup of the site as it stands, restored with `--rejoin` and the
acknowledgement. **A known limit:** an isolated site serves nothing, so two sites that are both open
isolated cannot be enabled, each needing the other to answer; and two sites that are both rejoining
wait on each other in the same way. The way out is to restore one of them with `--rejoin` and the
acknowledgement that its peer is out of reach. A restore that waits for its peer should say why; the
restore tool is to report it.

A restore that could not reach its peer at step 2 adopted its incarnation without merging the peer's
HLCs (rule I-6). Before step 3 the command therefore makes the read-only incarnation call. If the
peer holds an incarnation of this site with a higher adoption HLC, enabling as things stand would
have the isolated incarnation retired during the replay, when the site serves nobody, and lose
everything written while isolated. The command instead adopts a fresh incarnation as step 2 does,
with the peer's HLCs merged, which retires the isolated incarnation **at its own counter**, so that
its changes travel as a retired stream and are kept. While a site is isolated its retention job
issues no purge, because its registered peer is not current (rule X-3), or, where the backup is from
before the peer was registered, because the peer it was pointed at is not registered yet (rule K-4).

A **seed** uses the same machine with a seed export in place of a backup: the export contains
replicated tables only, so the new or rebuilt site starts with empty site-local tables, but for the
registration of the exporter as an enabled peer that its adoption writes (rule K-4), and with its
own key ring and configuration (see the replication document). Its adoption is judged by the clock
guard as a restore's is, the exporter's clock in the incarnation answer being one corroborating
source (rule T-5). The check of step 3 is not made at its adoption but at the handshakes of its
replay (rule I-7). The check that comes before it, whether the peer holds other changes than the
loaded rows do, is made at both (rule I-10), and a seed it stops is replaced by one exported after
that, once the operator knows why it stopped, as said below. A rebuilt site's cursor for an
incarnation of its own that it retires starts at what the seed holds of that stream, and the fence
and the high-water mark take the exporter's head where it is higher, so the replay pulls the gap
before the site opens (rule I-7). If the exporter is out of reach, or refuses the incarnation call
as not registered, the seed still opens, and not in degraded mode: degraded marks a restore that may
lack its own site's later writes, whereas a seed adopts a fresh incarnation from the exporter's own
state and lacks only what replication brings, which arrives once the exporter is reached (rule I-6).
Where the exporter answers that call and is then lost for good, the site waits, since it has been
told of changes that it lacks. The same seed, loaded again, then opens, or, where blobs it
references have not arrived, at the operator's request (`--open-before-blobs`), since the lost
exporter can no longer send them. A backup of the site as it stands, restored with `--rejoin` and
the acknowledgement, opens degraded and keeps what the replay has brought. (Whether a backup can
complete at a site that still lacks blobs its rows reference is to be settled with the backup
command in phase 1A.) The seed's blobs are pinned at the exporter and transferred over the link or
on removable media, resumably, and the site opens when they are all present and verified. A rebuilt
site therefore loses its previous personal access tokens, user preferences, inference host
registrations and rendered cache, and the tool reports this; local accounts and their passwords
arrive with the export, since they replicate. After either a restore or a seed the site **re-asserts
its own `Site` row** (served embedding spaces, address) from its local state with a fresh HLC,
because the peer may hold a newer register value describing what the site served before it went back
in time; where the loaded rows hold no row for the site, as at the first seed of a new site, the
adoption creates it (rule I-9).

**Before a stopped seed is discarded, find out what became of its exporter.** This is of a seed that
was stopped because the peer holds other changes than its rows do (rule I-10). An exporter that has
run on soundly since the export never differs from its own seed, so this one was put back to an
earlier state since then, or replaced. Nothing says so: the seeded site reports that it has gone
back itself, and names the peer; and the exporter as a rule shows no alert, neither where the stop
came at the load, of which it is told nothing, nor where it came in the replay. What the exporter
wrote or received between the state it was put back to and the export may then be in the stopped
seed alone. A new seed does not hold it, loads cleanly, and no alert tells of the loss. So find out
first whether the exporter was put back or replaced, and when. Where it may have been, keep what was
stopped, as follows, until what it alone holds has been carried over by hand.

**The rows.** Keep the stopped export. Keep the database of the stopped site as well, and copy it
before another seed is loaded: whether `alexandria site seed --from` leaves an export that can be
kept is not settled.

**The blobs,** which are urgent. They are fetched after the rows and the catch-up, so a seed stopped
in this way has as a rule none that came over the link; an export written with `--with-blobs` has
them on its media. Otherwise copy out, at the exporter, the blobs that the stopped export names, and
do it at once. Where only the exporter's database was put back they may still be in its blob store.
The pins of the export went with that database, though, and nothing holds a blob that no row there
references any more. The collector condemns it at its next pass and deletes it once the sweep grace
period (default 72 hours) has passed from then, or without waiting where an expunge condemned it
(rules K-5 and X-7).

**To read it,** load the export again. A seed that cannot reach its exporter opens (rule I-6), at
the operator's request where blobs of it are missing (`--open-before-blobs`), so the same export can
be read on a scratch machine that reaches neither site. It opens there as one more instance of the
seeded site, with an incarnation of its own and the exporter registered as its peer. If it ever
reached the exporter, it could retire the instance that works (rule I-8), or stop the exporter as
gone back (rule I-10). So nothing is written in it, and it is destroyed once it has been read,
before that machine is connected to either site. Where no export was left, the rows are read in the
copy of the stopped site's database with the database's own tools, since that site does not open.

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

Single-site deployment: steps 2 and 3 with a plain `alexandria restore`, which opens isolated; data
created after the last backup is lost.

### Site put back without the restore tool

A virtual machine reverted or a database file copied back goes on under its old incarnation. The
next exchange with the peer shows it, and the site stops for good with an alert that names the peer
(rule I-10). What it wrote since it was put back is copied out by hand, since the site can still be
read, and then the site is seeded from the peer or restored from a backup from before it went back.
Where the peer shows pruned history of this site as well, it never received what the site had
pruned, and a seed from it would not bring that back. The site is then restored from such a backup,
if there is one, what the peer alone holds is copied out by hand, and the peer is seeded from the
site.

While the site is stopped it cannot write. Nor can a peer that asked it while it had that peer
deregistered: the peer is fenced by the refusal, and only a completed exchange lifts the fence (rule
K-4). Neither site then takes a write until the stopped one is replaced, which the operator should
know before starting.

Registering a peer again asks for this before anything is lost. Where the site has pruned changes of
its own above what the peer last acknowledged, the registration is refused until their number is
acknowledged (rule K-4). The operator works through the question below before acknowledging it and
before exporting a seed: a peer that is seeded at once raises no alert here or there, and what it
alone held is overwritten. Where the peer still runs, one exchange after the registration and before
the seed is worth waiting for, since it makes the comparison. Whether the seed command should make
that exchange itself, where it finds a database of this site on the machine it is to load into, and
go on only when acknowledged if it cannot be made or ends in gone back or pruned history, is open
and is left to the design of that command. A first registration does not ask, nor does it at a site
put back to before it first registered the peer.

If its peer was deregistered meanwhile, no exchange can show it until the peer is registered again,
and by then the site may have pruned the changes that would. One of two alerts then stands:

- **The site has gone back**, at the site. The steps are those above.
- **Pruned history**, at the peer, naming the site. The site has pruned changes that the peer has
  not received. This alert does not say whether the site has gone back as well, and nothing kept can
  say it. Before either site is seeded from the other, the operator asks whether the site was put
  back while the peer was deregistered. If it may have been, the two are compared by hand, since the
  one that is seeded loses what it alone holds; that can be content the site itself wrote before it
  was put back, which only the peer received. Seeding the site from the peer keeps that content, and
  what the site wrote since is then what has to be carried over.

### Accidental mass deletion or malicious edits

Deletions are soft, revisions are immutable, and both replicate. Restore from history in the UI or
with `alexandria content restore --project <key-or-id> --before <timestamp>`, which creates new
revisions restoring state as of a time. Replication propagates the restoration like any edit. Only
if tombstones have been purged by retention is a backup needed.

### Content that must be removed promptly

A document shared by mistake cannot wait for retention. `alexandria content expunge --id <id>`
(System Administrator, with a reason, audited) issues a replicated `Purge` at once, on a live or a
deleted page, document, attachment or project, without waiting for the peer's acknowledgement or the
minimum age ([ADR-0016](decisions/ADR-0016-replicated-purge.md)). At every site that applies it the
entity, its revisions or versions, attachments, chunks, vectors and rendered views are removed;
citations to it lose their quoted text; every message whose prompt drew on it is redacted, in its
row and in every message change in the log that names the source as one its prompt drew on, a
rejected one included, but for what the limits below say; the payloads of its change-log rows are
replaced by stubs; and its blobs, where nothing else references them, are condemned and swept
without the usual grace period once no running backup pins them.

The commonest case is narrower: a password or a key pasted into **one revision** of an otherwise
good page. An expunge can name single revisions, versions or attachments (rule X-6), several at
once. The revision keeps its place in the history as an empty stub, so the graph stays connected:
if it was the head, its parent becomes the current revision at both sites, and if it was in the
middle nothing visible changes except that its text is gone. A secret usually survives into the
revisions saved after it, so the history view marks every revision of the page whose text contains
a string the administrator supplies, and all of them are named in one command.

Text pasted into a **conversation** has no recorded source, so expunging the document it came
from does not find it. The conversation's owner deletes it, which is a purge issued at once
(rule X-8, [ADR-0019](decisions/ADR-0019-conversation-deletion.md)); where the owner cannot or will
not, an administrator expunges it with `--id`, or every conversation of a principal with
`--conversations-of`, optionally limited to one kind or to a period. The command lists what it
will remove by identifier, kind, dates and message count, never by title or text. The
principal is named by identifier, and the command prints the name it resolved before asking for
confirmation. A conversation of that principal that arrives from the other site afterwards was
not named; it is flagged on the dashboard at both sites for a further expunge.

These limits are stated to the operator rather than hidden:

- A partitioned peer applies the purge when the link returns; until then the content is still
  there, and the dashboard says which sites have applied it.
- **Backups are immutable and are not rewritten.** The command reports every backup in the pool
  that still contains the content; the operator prunes those backups or keeps them under separate
  custody, and restoring one brings the content back only until replay re-applies the purge.
- **Seed exports are not rewritten either.** The report lists the seed exports this site wrote
  that still hold the content.
- **A faulty change can escape a purge.** A received publication whose purge scope does not name its
  source, or the page or document of that source, is rejected and reported, and its text stays in
  the change log until the log is pruned. Where the page or document was purged first and the
  publication names another in its place, it waits instead, and is reported as lost history is (rule
  D-10). Its text stays for as long as it waits. In either case an expunge of the source itself, the
  revision, version or attachment, removes the text, where the publication names that source in its
  scope. A second write to a message that carries the text and names none of its sources is not
  found either: its text stays in the change log until the log is pruned or the conversation is
  expunged.
- **A build that cannot read a message's change cannot take text out of it** (rule D-9). A change
  that waits for that reason keeps its text until a build that reads it judges it. One judged
  already, at a site that was since put on an older build that cannot read it, keeps its text in the
  change log until the log is pruned. An expunge of the conversation removes either at once.
- **PostgreSQL's own files and any log archive are outside the purge.** A purged row stays in
  its table's file as dead space until the space is reused, and in the write-ahead log until
  those segments are recycled. An archive kept for point-in-time recovery holds it for as long
  as the operator keeps the archive, and Alexandria, which does not manage that archive, cannot
  report it. The database server's log is the operator's too. On SQLite purged content is
  overwritten in the database file and the write-ahead log is truncated after a purge; the
  blocks that frees are released to the file system, not overwritten.
- **Audit entries about the content are kept.** They hold identifiers, not titles or text, but
  the reason typed for the expunge is kept as written, so it should not quote the content.
- **So is the operating system.** Swap, hibernation files and crash dumps can hold what was in
  a process's memory. Encrypted or disabled swap, and no crash dumps for the service accounts,
  are recommended where content must be removable.
- Purged is final. The only way back is a backup taken before the expunge.

### Corrupted or compromised content replicated to all sites

Replication cannot distinguish a bad edit from a good one, so backups remain essential in
multi-site deployments. There are two supported paths, and **re-enabling replication after a clean
restore is not one of them**: the peer still holds the incident's changes under the restored site's
retired incarnation and in its own stream, re-enabling raises the fence to cover them, and because
they descend linearly from the clean heads they are not conflicts at all; they would simply become
current again, with malicious deletes and register writes winning by last-writer-wins.

1. **Revert from history** (preferred when tombstones and revisions are intact): run `alexandria
   content restore --project <key-or-id> --before <timestamp>` at either site. It creates new
   revisions and registers restoring the state as of the time, which replicate like any edit and
   keep every good change made since. Revoke the credentials used in the incident first.
2. **Restore and reseed** (when history itself is damaged or purged): restore the earliest clean
   backup to one site without `--rejoin` (which resets its site-local credentials, see step 1 of
   the state machine), verify the content, then reseed the other site from it with
   `alexandria site seed --from <clean-site>`. Changes made at the other site after the backup are
   lost; export them first with `alexandria export` if any are worth keeping and re-import them by
   hand.

A quarantine mode that pins the retired incarnation's fence at the backup's counter and routes
everything above it into a review queue instead of applying it would allow a selective rejoin; it
is noted as future work and is not part of version 1.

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
| Restore drill into a scratch environment (isolated, never `--rejoin`), including a double restore of one backup and a check that restored tokens and hosts are revoked while peer registrations are kept | Quarterly |
| Review dashboard: backup age, verification, replication lag, buffered changes, clock-skew alerts, condemned blobs, directory reachability | Daily |
| Test site failover (users switch address) | Twice a year |
