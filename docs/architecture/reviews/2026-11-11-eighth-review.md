# Eighth Design Review, 2026-11-11

An independent review of `develop` at commit `fdf3e80`, after the seventh review's fixes. Its
verdict: the structure is sound and should be kept; two findings should be settled before phase 0
code is written, four are medium, four are low, and two lines contradicted the seventh round's
fixes. The reviewer read all ten architecture documents, the roadmap and the seventh review in
full, and noted that a finding might repeat one declined earlier; none did. All findings were
accepted. Two were taken further than the suggested change, noted below.

## High

| Finding | Disposition |
|---------|-------------|
| The clock-jump guard compared the wall clock with the last HLC plus elapsed `Stopwatch` time. A `Stopwatch` does not survive a restart and does not advance during suspend on Linux, so every reboot longer than the 60-second bound, and every laptop or virtual-machine resume, made the site read-only until an operator acknowledged. | The guard uses a **suspend-counting monotonic clock**, and stores the boot identifier and boot-clock reading beside the last HLC, so a service restart within one boot needs nothing. After a reboot the new time is accepted **automatically when corroborated** by the operating system's time-synchronisation status or by the peer's clock on the replication handshake; a site with no peer accepts it with an audit event. An operator is needed only when nothing corroborates, and corroboration arriving later clears the alert by itself. *Taken further than suggested by adding the boot-scoped evidence, which removes the corroboration step for the commonest case.* |
| Every write on a site is serialised through the `SiteCounter` row lock held until commit: one commit per disk flush, and one stalled holder freezes all writes. The in-memory SQLite harness can show neither. | The lock has **limits**: nothing but local row writes while it is held; `lock_timeout`, `statement_timeout` and `idle_in_transaction_session_timeout` with TCP keepalives on PostgreSQL so the server removes a stalled holder; high-volume audit events committed in batches. It has a **budget tested on PostgreSQL in phase 0**: 200 stamped commits per second with a 99th-percentile wait under 50 milliseconds, plus a frozen-holder fault test. A **single-committer** design is the documented fallback if the target is missed, chosen on phase 0 numbers. |

## Medium

| Finding | Disposition |
|---------|-------------|
| Tombstone purge and hard deletion were not clearly gated on the peer; the backup-retention term kept deleted content for about fifteen months and protected nothing; no expunge operation existed. | New [ADR-0016](../decisions/ADR-0016-replicated-purge.md). Purge requires the peer's acknowledgement of the delete **and** the minimum age, and the backup-retention term is dropped. *Taken further than suggested:* gating alone still let each site purge at a different moment, and a late revision resurrects a tombstoned page, so the sites could diverge. **Hard deletion is now a replicated `Purge` recorded in a grow-only set, and purged is final**: a late change to a purged entity is a recorded no-op, a dependency on one is satisfied, a reference to one is ineffective by projection, and content whose project is purged is orphaned for an administrator to place. **Expunge** is the same operation issued at once by a System Administrator, by entity id, audited, with redaction of messages that drew on the content and a report of the backups that still hold it. |
| Project keys were unique but not stable: deleting the first `ops` promoted `ops-2`, and restoring it demoted it again, so a CLI command naming a project by key could act on a different project. | A deleted project **keeps its key until it is purged**. Because purge is now replicated, this stays a pure projection. Destructive commands resolve a project by id; a key is accepted only with the resolved id and name printed and confirmed, and `content expunge` takes an id only. |
| Embedding withdrawal was an event fired on a policy change; nothing covered a source moved into a lexical-only project or an embedding set arriving late, and the query predicate checked only the chat profile's policy. | The **embeddable predicate** is evaluated in three places: at query time (a new line in the search-eligibility predicate for vector search), at apply time (a set for a non-embeddable source is not stored), and by the reconciler, which now also removes vectors of sources that stopped being embeddable. The `EmbeddingsWithdrawn` index event remains as an optimisation only. |
| The ten-million-chunk in-process ceiling meant 15 GB inside a web process sized at 16 to 32 GB and about ten minutes of lexical-only start-up. | **One million chunks is the ceiling until measured.** Phase 2 benchmarks latency, memory and load time at one and ten million chunks, int8 first and float16 second, and the result sets the ceiling and decides whether `pgvector` moves earlier. The capacity table, the assistant document, ADR-0009 and the dependency document are updated. |

## Low

Addressed: the per-profile waiting line now has one owner, the **router in the web process**, which
queues per profile and class and dispatches to the first instance with a free slot, while instances
admit or refuse and the worker submits through the web process (which also removes a contradiction
with the rule that hosts accept only the web process's certificate); ADR-0015 gains a **containers**
section in which a dedicated network-less, read-only extraction container with one scratch volume
and one job at a time is the sandbox, since namespaces and systemd are not available in a default
container, and containers are stated as unsupported until that is validated; the audit log has a
**retention rule** by class (administrative events kept indefinitely, activity events two years by
default and never less than backup retention, removed after the peer's acknowledgement, with
`alexandria audit export`); the editor **autosaves drafts in the browser**, keyed by page and base
revision, with a site setting to turn it off on shared workstations.

## Document contradictions

Both stale lines from the sixth round's rule are corrected: the `Dependencies` row of the
change-log table now says dependencies name entities and never changes, and the roadmap's phase 2
no longer mentions a dependency on the generation's change.

## Unverified claims, and what changed

- New and unverified, for phase 0 or phase 1: the counter's write-rate target on PostgreSQL; the
  suspend-counting clocks and boot identifiers on each platform; reading the operating system's
  time-synchronisation status from .NET on Windows and Linux.
- Withdrawn rather than verified: the ten-million-chunk ceiling.
- The container extraction pattern is a design, to be validated when the images are built.
- Still unverified from earlier rounds: everything specific to Gemma 4; embedding throughput on
  CPU, GPU and integrated GPU; `System.Numerics.Tensors` throughput on `Half`; Vulkan hiding
  integrated GPUs; cgroup delegation needing `Delegate=yes`; CSP `'self'` in opaque-origin frames
  per browser; the per-SNI ALPN mechanism in Kestrel; `BackupDatabase` under a held
  `BEGIN IMMEDIATE`; both sandbox mechanisms of ADR-0015.
