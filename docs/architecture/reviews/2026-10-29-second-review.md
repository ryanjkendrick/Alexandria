# Second Design Review, 2026-10-29

An independent review of `develop` at commit `5966ae4`, after the first review's fixes. It
concluded that the overall direction should be retained but that the consistency and
process-boundary contracts needed revision before the design is implementation-ready. It also
noted, correctly, that the first review log's claim that all critical and major findings were
addressed was too strong: the tree repair rule was non-convergent, SQLite contradicted the
isolation goal, and restore and derived-data contracts were incomplete.

All eleven findings and the additional contracts were accepted. Dispositions:

## P1

| Finding | Disposition |
|---------|-------------|
| Conflict repairs (tree cycle, key suffix) depended on intermediate state and made sites diverge; a concrete three-operation trace was given. | Registers are never repaired. Requested parent and requested key are LWW registers; the tree and visible keys are deterministic **projections** of the converged registers. Both traces are named regression tests. |
| Restore needed dependency-aware replay even with two sites, and an incremented epoch could repeat across double restores. | Changes declare dependencies and are buffered until they exist. Incarnations are random identifiers allocated on every restore or seed; retired incarnations are fenced. Restore is a recorded state machine that replays all streams, stops explicitly when history is pruned, and has an isolated mode. |
| Deterministic chunk ids did not identify a deterministic derivation; extractor upgrades could write different text under one id, and delayed ingestion could restore stale ownership. | Derivation generations identified by source, extractor version, chunker version and configuration; immutable; active generation chosen by a deterministic rule. Chunks carry no ownership; eligibility is resolved through the source at query time. |
| Directory principals got origin-generated ids, so disconnected first logins fragmented identity. | Directory principal ids are derived from provider, realm and external id; local principals keep UUID v7. |
| SQLite ran extraction in the web process, losing isolation. | Extraction is a short-lived child process with no database or network access on both providers; only the long-running worker service is PostgreSQL-only. Backups run apart from extraction. |
| Blob age did not protect a dump's references from garbage collection during a backup. | Backups pin referenced hashes (`BackupPin`) until copy and verification complete; the collector never deletes pinned hashes; pool pruning treats every retained manifest's references as live; crashed-backup pins expire. |

## P2

| Finding | Disposition |
|---------|-------------|
| A second port does not give a cookie-free content host. | A separate content host name is required; the application cookie is host-only; access is by short-lived document-scoped content capabilities. |
| The written content CSP disabled the viewers it hosted. | Two policies and two sandbox configurations: inert documents (no scripts) and viewers (bundled scripts, blob worker, capability-authenticated data). Verified in a real browser as part of the suite. |
| Full-text indexing was gated on the optional inference service. | Text publication and full-text indexing commit before any embedding; embedding is a separately retried stage; three independent ingestion states. |
| The worker could not update the web process's in-memory index. | The web process owns in-memory indexes and consumes a durable `IndexChange` feed with a cursor, with snapshot-plus-catch-up on start-up. |
| Project assistant review could expose mixed-project question text. | Review is limited to conversations scoped to exactly one project with the user's opt-in; multi-project conversations are never reviewable. |

## Other contracts

| Contract | Disposition |
|----------|-------------|
| Search eligibility | Explicit current, live-source predicate for ordinary search; history search as a separate mode for Editors; citations into old revisions resolve in the history view. |
| Conversation history after revocation | Messages record their retrieval scope; history is filtered by current access before query rewriting and prompt assembly. |
| Embedding compatibility | `EmbeddingSpace` is an immutable identity from model file hash and settings; profiles map to spaces site-locally. |
| Process documentation | Overview, ADR-0001 and deployment now describe the same topology: web, worker, extraction child, inference host. |
| Sequence contention | Documented that the counter's row lock lasts to commit; counter taken last; batch changes; contention metric. |

## Delivery order

The roadmap now builds the convergence and recovery model in phase 0, proves one vertical portal
slice before widening phase 1, adds embeddings with durable index catch-up in phase 2, and
extends proven contracts to two-site operation in phase 3.

## Still unverified

Everything specific to Gemma 4; embedding throughput estimates; browser behaviour of the frame
policies until the suite exists.
