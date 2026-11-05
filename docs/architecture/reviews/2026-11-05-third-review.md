# Third Design Review, 2026-11-05

An independent, adversarial review of `develop` at commit `bffd278`, after two earlier rounds and
the addition of the inference pool. Its verdict: the headline decisions hold, several prior fixes
are sound, but the recovery and convergence corners were not implementation-ready, and two paths
could still break the project-scoped permission requirement. All critical and major findings were
accepted; the open product decisions were resolved as recorded at the end.

## Critical

| Finding | Disposition |
|---------|-------------|
| The replication cursor never advanced past a buffered change, so one buffered change (or an unknown operation during a rolling upgrade) stalled the stream for good. | Separate **received** cursor (advances past anything durably stored) and **applied** watermark (drives lag and retention). Harness test added. |
| Fencing rejected the restored site's own unreplicated backup changes forever; nothing stopped a stale instance writing; a restore drill could fence production; double or concurrent restores left two incarnations live; same-site incarnations could tie on HLC. | Fence is a **high-water mark** per retired incarnation; running instances **self-fence** read-only; restore is **isolated by default** with explicit `--rejoin`; the retired set is grow-only and the restore retires every incarnation the peer knows; the incarnation is in the HLC tie-breaker. |
| The GC barrier pinned after the dump, leaving the race it was meant to close; upload dedup and replication prefetch had the same race. | **Two-phase collection** (condemn, then sweep after a grace period longer than any backup; any touch cancels). Backups pin inside the dump's snapshot; dedup and prefetch pin in the same transaction as their check; pool prune holds a lock and honours open-backup pins. |
| Requirement 7 bypass through the assistant: external image URLs in rendered answers exfiltrate passages; history taint was not transitive; switching profile mid-conversation sent one project's history to a model another project forbade. | Assistant output rendered with images and links limited to Alexandria's hosts and an application CSP that restricts `img-src` and `connect-src`; **transitive per-message taint**; retrieval and history scope include the projects whose model policy allows the chosen profile. |
| A rogue inference host registered with the shared per-site key would receive every prompt. | **Per-host client certificates only**; new hosts disabled until approved; approval binds the address; router verifies the host's server certificate; hosts never shared between sites; separate credential for other internal tools. |

## Major

| Finding | Disposition |
|---------|-------------|
| Tree and key projections undefined for deleted or cross-project parents and ties; slug ownership flipped URLs; suffixes leaked existence. | Effective-parent rule (exists, live, same project; else own project root, flagged); ties by lowest id; tombstones excluded from all projections; **page slug uniqueness dropped in favour of id-based URLs** (ADR-0014); key-collision notice says only that the key was taken. |
| Page-content conflict rule was still an apply-time repair and could diverge after a merge. | Current revision and conflict flag are **projections over the revision graph** (heads; highest-HLC head is current; more than one head is conflict). Same for document versions. |
| HLC was not tied to commit order at the origin. | HLC allocated under the same `SiteCounter` lock as the sequence, as the last step before commit; local writes use the same compare as the applier; received HLCs clamped. |
| `IndexChange.Sequence` repeated the commit-order bug; event kinds missing; per-candidate join infeasible. | Allocated from the locked counter; event kinds extended; pre-filter on cached ownership with database re-check of the top-k. |
| Generation activation contradicted the "never a mix" promise; citations and retention disagreed three ways; determinism assumed, not checked. | Lexically active (global) and semantically active per space (site-local) rules; one citation shape (source, generation, ordinal, location, quoted text); `OutputHash` per generation with alert on mismatch; tokenizer in `ConfigHash`. |
| Embedding-space check compared self-reported labels; prefixes missing; duplicate rows and retirement undefined; micro-batch too small for long chunks. | **Probe vectors** stored per space and reproduced within tolerance by every instance on any backend; prefix templates in the identity; origin-site wins duplicate rows; replicated `ServedEmbeddingSpaces`; micro-batch and chunk cap rules. |
| Admission control and priority did not hold across the web and worker processes. | **Scheduler per instance in the inference host** with priority classes and a reserved interactive slot; routers count in-flight; no host sharing between sites. |
| Profile identity ignored context length and KV type; external engines unverifiable. | Per-slot context and KV type are part of the profile; router picks instances whose slot fits the prompt; external profiles marked unverified and excluded from allow-lists by default. |
| Model-access sets failed open. | `IsRestricted` registers on both policies; empty list under restriction allows nothing. |
| Seeding copied the peer's site-local state. | Dedicated **seed export** of replicated tables only; rebuilt site's losses documented. |
| Restore could not finish during a link outage; re-enable skipped the pruned-history check; step order; moving drain target; jobs not paused. | Degraded open on operator acknowledgement; pruned-history check first and on every re-enable; high-water mark captured at start; jobs paused and indexes marked stale. |
| Reference layouts did not fit by the docs' own arithmetic; embedding numbers inconsistent; integrated GPU may be absent or hidden. | Throughput layout uses **q8_0 KV cache** with worked arithmetic; **CPU is the default embedding device**, integrated GPU opt-in with its caveats listed; throughput figures corrected; **initial-ingestion layout** added. |
| Backup-pool prune raced a running backup. | Pool lock; open-backup pins treated as live. |
| CUDA runtime is a proprietary runtime dependency. | Explicit **exception class for hardware vendor runtimes**, with an operator-supplied install option. |
| Content host details: capabilities unreachable from inert documents; opaque-origin CORS and range headers; refresh protocol; Markdown generic attributes and `javascript:` links. | Path-prefixed capability with relative URLs and no-referrer; CORS and range headers specified; origin-checked `postMessage` refresh; Markdig without generic attributes plus URL allow-list; browser-matrix verification with explicit-origin fallback. |
| Eight stale or contradictory statements across ADRs and documents. | ADR-0007 amended (no chunk ownership), ADR-0008 (no reference count), ADR-0009 (HNSW dropped), ADR-0011 (child process), ADR-0012 and ADR-0013 updated; citations, diagrams, README, roadmap and replication requirements aligned. |
| `RLIMIT_AS` conflicts with the .NET GC. | cgroup v2 `memory.max` plus `DOTNET_GCHeapHardLimit` on Linux; job objects on Windows. |
| Dependency buffering semantics: tombstones, purged dependencies, group principals. | Tombstones satisfy dependencies; bounded buffering with a reseed recommendation as the give-up; directory group principals created through replicated, idempotent `Create`. |

## Minor

Addressed: delete-versus-edit limited to content changes; `UpdatedHlc` on `Attachment` and
`LocalGroupMembership`; principal sync writes only on change; job-lease predicate corrected;
`RETURNING` on both providers; `BEGIN IMMEDIATE` for SQLite writers; password hasher stated
correctly (PBKDF2-HMAC-SHA512); nonce scope corrected; Negotiate on HTTP/1.1; per-SNI client
certificates; Linux LDAPS trust store; `--flash-attn` with quantised KV; prompt layout specified
(passages after history); layout switches drain streams; load spreading by subnet stated;
DOMPurify Apache election recorded; point-in-time recovery claim corrected; data-protection PFX
backed up; ColorCode licence qualified.

## Product decisions recorded

- Embedding default device: **CPU**; integrated GPU opt-in after measurement.
- Page URLs: **id-based**; slug uniqueness dropped (ADR-0014).
- In-tree HNSW: **dropped**.
- Deferred from version 1: conversation-affinity routing, Mermaid, assistant review, history search
  for Editors. Project and profile model policies are **kept**, because the exfiltration fix depends
  on them, and made fail-closed.
- CUDA runtime: **vendor-runtime exception class** with an operator-supplied option.
- Legacy binary Office formats: **remain unsupported** (listed under later ideas).
- System Administrators: **keep implicit Admin on every project**, with every such access audited.

## Still unverified

Everything specific to Gemma 4; embedding throughput figures; opaque-origin CSP and blob-worker
behaviour per browser until the suite exists; integrated-GPU availability on the reference board.
