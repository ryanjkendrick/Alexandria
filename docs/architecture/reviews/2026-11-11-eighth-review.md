# Eighth Design Review, 2026-11-11

An independent review of `develop` at commit `fdf3e80`, after the seventh review's fixes. This
file records findings only; dispositions are for the architect to add.

**Verdict.** The structure is sound and should be kept. Two findings should be settled before
phase 0 code is written, four are medium, four are low, and two lines in the documents contradict
the seventh round's fixes.

**Scope read.** All ten architecture documents, the roadmap and the seventh review in full;
ADR-0004 in part; the other decision records by search only. Reviews one to six were not read in
full, so a finding here may repeat one already declined. There is no code at this commit, so every
finding is about the written design.

## High

| # | Finding | Evidence | Suggested change |
|---|---------|----------|------------------|
| 1 | **The clock-jump guard makes a site read-only after ordinary restarts.** The guard compares the wall clock with the last committed HLC plus elapsed `Stopwatch` time. A `Stopwatch` does not survive a process restart, and on Linux it does not advance during suspend. Any restart or reboot longer than the 60-second skew bound, and any laptop or VM resume, therefore looks like a forward jump, and the site refuses writes until an operator acknowledges. The document's own example ("the machine was off for the interval") confirms that this is the intended path, which turns a routine patch reboot into a manual step. | `multi-site-replication.md` lines 131-139; ADR-0004 lines 51-54 | Accept the new time automatically when a second source corroborates it: the peer's clock on the replication handshake, or the operating system's time-synchronisation status. Keep the manual acknowledgement for when nothing can corroborate. |
| 2 | **Every write on a site is serialised through one row lock held until commit.** `SiteCounter` is locked from the first stamped write until the transaction commits. That covers page saves, chat messages, audit events (every login and every assistant query) and replication apply. Throughput is capped at one commit per disk flush, with no group commit, and one stalled lock holder (a worker that loses its database connection mid-transaction, for instance) freezes every write on the site. The phase 0 harness runs on in-memory SQLite and cannot show either effect. | `multi-site-replication.md` lines 82-104; `data-model.md` line 129 | Add a PostgreSQL load test of the counter to phase 0, with a target write rate, and specify lock and idle-in-transaction timeouts for lock holders. A dashboard metric alone is not enough for the mechanism everything else depends on. |

## Medium

| # | Finding | Evidence | Suggested change |
|---|---------|----------|------------------|
| 3 | **Tombstone purge and hard deletion are not clearly gated on the peer.** The change log is kept until the peer acknowledges **and** 90 days pass. Tombstones are kept for "the same window plus the backup retention period", and it is unclear whether "the same window" includes the acknowledgement. If it is age-only, a peer returning from a long partition passes the pruned-history check (the log was kept for it), but its changes depend on purged entities and buffer for ever. Separately, the "plus backup retention" term appears to buy nothing: a backup older than the peer's retained log cannot rejoin anyway (restore step 3). With the default `--keep-monthly 12` it keeps deleted content on disk for about 15 months. No expunge operation exists in any document, although the taint model explicitly anticipates "a document wrongly shared". | `multi-site-replication.md` lines 452-468; `backup-and-disaster-recovery.md` lines 37, 209-212 | State that tombstone purge and hard deletion need the peer's acknowledgement of the delete, as log pruning does. Reconsider the backup-retention term. Add a replicated, audited expunge operation for content that must be removed promptly. |
| 4 | **Project keys are unique but not stable.** Tombstoned projects do not hold keys, and keys are allocated in HLC order over live projects. Deleting the first `ops` promotes `ops-2` to `ops`; restoring it demotes it again. `alexandria content restore --project <key>` targets a project by a name that can move to a different project. | `data-model.md` line 87; `multi-site-replication.md` line 240; `backup-and-disaster-recovery.md` lines 270, 284 | Let a tombstoned project hold its key until it is hard-deleted. This removes the delete-and-restore flip and stays a pure projection. Have destructive CLI commands accept or confirm the project id. |
| 5 | **Embedding withdrawal is an event, where everything else is a projection.** Vectors are deleted when a project's policy is restricted. Nothing says what happens when a source is moved into a lexical-only project, or when a `PublishEmbeddings` arrives late or is replayed for one. The query-time predicate checks the chat profile's policy, not the embedding profile's. | `data-model.md` lines 118, 159-166; `document-pipeline.md` lines 114-118 | Evaluate the existing "embeddable" predicate at apply time and at query time, the way chunk ownership is resolved through the source, so that no path depends on an event having fired. |
| 6 | **The ten-million-chunk in-process ceiling is probably an order of magnitude high.** At 1.5 KB per chunk that is 15 GB inside a web process the capacity table sizes at 16 to 32 GB. By the document's own minute-per-million figure, start-up is lexical-only for about ten minutes at that size. Exact search over float16 is already on the unverified list. | `data-model.md` lines 236, 242; `ai-assistant.md` lines 330-334; `deployment-and-hardware.md` lines 234-238 | Treat one million chunks as the ceiling until measured, and benchmark the int8 representation first. |

## Low

| # | Finding | Evidence |
|---|---------|----------|
| 7 | **Per-profile queues have no owner.** The scheduler lives in each instance, but requests are promised a queue "per profile and class with a visible position". With one profile on several hosts, that needs a queue at the router; otherwise a request waits behind one instance while another frees up. | `ai-assistant.md` lines 105-115 |
| 8 | **The Linux sandbox is unlikely to work inside a container.** Phase 5 plans container images, but the sandbox needs user namespaces or systemd, and a default container usually offers neither, so extraction would refuse to run. ADR-0015 does not address this. | `roadmap.md` line 138; ADR-0015 |
| 9 | **The audit log has no retention rule.** It is append-only, replicated and records every assistant query. | `security.md` lines 178-187 |
| 10 | **A dropped circuit loses the editor draft.** The editor runs over the Blazor circuit. A browser-local autosave would be cheap. | `document-pipeline.md` lines 389-391 |

## Document contradictions

Both are leftovers from the sixth round's rule, which the seventh round reversed and which rule 5
of the data model now forbids.

| Location | Stale text |
|----------|------------|
| `multi-site-replication.md` line 61 (`Dependencies` row of the change-log table) | "and, for `PublishEmbeddings`, the identifier of the `PublishGeneration` change whose output it embedded" |
| `roadmap.md` lines 86-87 (phase 2) | "completing per generation with the output hash and a dependency on the generation's change" |

## Not verified

- Findings 1 to 6 are read from the documents; none was tested, since nothing runs yet.
- Finding 3 depends on how "the same window" is meant. If the acknowledgement is already intended,
  only the wording, the backup-retention term and the missing expunge remain.
- Finding 6 is an estimate from the documents' own figures, not a measurement.
- Finding 8 rests on the usual defaults of container runtimes, not on a test.
