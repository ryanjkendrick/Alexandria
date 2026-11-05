# Fifth Design Review, 2026-11-05

An independent, adversarial review of `develop` at commit `dd99ade`, after the fourth review's
fixes. Its verdict: the structure holds, and most of the fourth round's fixes were traced against
concrete interleavings and found sound (listed at the end). Fewer findings than earlier rounds: two
critical, thirteen major, twenty-five minor, fifteen cross-document inconsistencies. All findings
were accepted; two major ones were resolved by a different rule than the one proposed, noted below.

## Critical

| Finding | Disposition |
|---------|-------------|
| A hybrid logical clock is monotone, so one write stamped during a large forward clock jump pins every later write from that site in the future; the peer defers the whole stream for the length of the jump, and the claim that correcting the origin's clock resolves it was false. | **Origin-side guard:** a site refuses writes and goes read-only when its wall clock is ahead of its last HLC plus elapsed monotonic time by more than the bound, until an operator confirms. **Receiver override:** `alexandria replication accept-skew --origin <site>` applies the deferred stream unaltered and advances the receiver's clock, audited. Deferral is per change; logical counter fixed at 32 bits with a stop-on-overflow rule; `Change.CreatedAt` added and every age-based decision (retention, lag, buffer age) uses wall-clock fields, never the HLC. The false sentence deleted. |
| Restore brought back revoked personal access tokens, disabled inference hosts, removed peer thumbprints and ended sessions, because those tables are site-local and no peer can correct them; the incident runbook was exactly the case where it mattered. | Step 1 of every restore **resets site-local security state** (revokes tokens, ends sessions, disables hosts pending re-approval, clears pinned thumbprints) unless `--keep-site-credentials`. Revocations, host disables and peer changes are also **replicated audit events** re-applied from the peer's stream during replay. |

## Major

| Finding | Disposition |
|---------|-------------|
| Taint covered only cited sources, so a passage that shaped an answer without being cited escaped the move-or-delete protection. | `Message.PromptSourceIds` records every source that entered the prompt, cited or not, transitively; effective taint and the deleted-source exclusion are computed over it. |
| Isolated restore ran steps 1 and 2 and stopped with the site closed; single-site restore could not complete. | An explicit **open isolated** state: jobs resume, users admitted, replication entirely off (puller, serving endpoint, hints). `alexandria replication enable` later runs steps 3 to 5. |
| A second restore on a machine with a slow clock adopted a lower HLC than the first; the first incarnation became both current (by HLC) and retired, and both instances self-fenced. | **Retired is final:** the current incarnation is the highest-HLC incarnation not in the retired map. A restore merges the peer's adoption HLCs into its own clock before adopting (read-only incarnation query). An incarnation first seen already superseded is retired at once. |
| "Re-enable replication and resolve conflicts" after a clean restore brought the compromise back, because malicious revisions descend linearly from the clean heads and raise no conflict. | The option is removed. Supported paths: revert from history with `content restore --before`, or restore and reseed the other site. Quarantine mode noted as future work. |
| Origin-wins on output hash could leave the winner holding the loser's vectors for ever when the loser published embeddings before learning it lost. | `PublishEmbeddings` carries the `OutputHash` of the embedded text; a receiver discards sets whose hash is not the winning hash, and a set from the winning text replaces any other. |
| Embedding-space cut-over at one site stranded content at the peer, which had decided at arrival time to wait for the origin's vectors; restore also let the peer's newer `Site` register describe what the restored site served. | A periodic **embedding reconciler** embeds locally any current source lacking vectors whose origin does not currently serve the space or has not published within a timeout. `Site.ServedEmbeddingSpaces` is written in the cut-over transaction and re-asserted with a fresh HLC after restore or seed. |
| The chunk cap sat inside a site-local `ConfigHash`, so each site derived its own generation and the "lowest id" tie-break made activation random per revision. | Chunking configuration is a **replicated global setting** with a monotone `ConfigVersion` in the generation identity and in the activation tuple `(ExtractorVersion, ChunkerVersion, ConfigVersion)`, which is unique per source so no tie-break exists. The cap carries a safety margin and oversized input is truncated deterministically. |
| The collector did not treat a buffered change's blobs as live; a prefetch pin expired long before a day-long buffer stay. | `BufferedChange.BlobHashes` are live to the collector; every apply, including retries, re-checks presence and re-fetches under a pin. |
| The access cache was not invalidated on project visibility or liveness changes or on system-role changes, and no entity held system roles or group-to-role mappings. | New replicated `RoleAssignment` entity; `Project` and `RoleAssignment` added to the invalidation set; every page and document action applies the project liveness check. |
| Citation block ids were deterministic only for a given extractor version, so a citation did not resolve in a view rendered by another extractor build or after an upgrade. | Block ids derive from **source structure** (DOCX paragraph id or path, RTF paragraph ordinal, PDF page and item ordinal, Markdown heading path), stable across extractor versions and platforms, under a separately versioned `LocationSchemeVersion`; the `QuotedText` fallback is a tested path. *Chosen over recording the extractor version on the rendered view, which would have required keeping old extractors around.* |
| Project model policy did not say whether it governed embedding and rerank profiles, so a restricted project's text could go to an external embedding server. | The policy covers every profile role; a restricted project that omits its embedding profile is lexical-only and the dashboard says so; unverified embedding profiles are never used for restricted projects. |
| The Size layout "served the standard profile with a longer context", but a longer-context variant is its own profile, so switching layouts broke allow-lists and conversation defaults. | The Size layout serves a separate **Standard 12B long-context** profile; the layout-switch screen lists affected allow-lists and defaults and offers to add the new profile or keep one instance of the old. |
| The default reference layout did not fit by the document's own figures (0.7 GB left against 0.85 GB needed), and the Size layout's f16 statement was wrong. | The arithmetic is redone in GiB with a measured compute buffer: two 8K q8_0 slots fit with a 0.13 to 0.4 GiB margin; the selector may define the profile at 2 x 6K from the real file, and the profile is named by its computed context. f16 for the long-context profile fits and is offered; q8_0 remains the default for headroom. |

## Minor

Addressed: `DeletedHeads` are dependencies of the `Delete` and the "ancestor of one" clause is
dropped; deletes are a **grow-only set** of records so two concurrent deletes together cover both
heads (*chosen over a union of heads under a single last-writer-wins record, since the set keeps
the rule a pure function of the records and the restore register*); `EmbeddingSpace` is listed as
the third derived-id kind and its probe set is taken from the lowest site id; `FenceHlc` dropped
and the fence map is incarnation to sequence only; retired-stream cursors kept until the peer
acknowledges the same fence; retention of peer-origin change rows defined; the seed export carries
the exporter's own counter and `Change` is classified; the counter lock is taken as late as
possible with chunks inserted beforehand, and the wording corrected; one `MessageChannel` port per
frame load bound to the document, second handshake refused, pdf.js external links in a new window,
policy re-run on refresh; assistant links built only from citation rows, never from model-written
URL text; a DOCX reading view with images added to the browser suite; application CSP corrected to
`img-src 'self' <content host>` and `connect-src 'self'` with the WebAssembly note; internal tools
go through the web process's API; `llama-server` bound to loopback with a per-instance API key,
`--no-slots` and an explicit `--kv-unified`; probe vectors computed by the web process through the
router; chunk cap safety margin and deterministic truncation; `backup create` holds the pool lock
shared; the SQLite backup's write pause documented with a queue instead of busy failures; the
split-horizon DNS option removed in favour of per-site names; PostgreSQL restore merges the backup
configuration rather than overwriting it; vector blobs referenced by `Embedding` rows, not the
change; over-fetch bounded at sixteen times *k* with a partial-result flag; project delete versus
concurrent peer content flagged and hard deletion withheld; cross-project moves move the subtree;
isolated restore uses a read-only incarnation query with the serving endpoint off; the CPU
embedding throughput figure marked as an estimate to be measured.

## Internal inconsistencies

All fifteen were resolved in favour of the newer rule: ADR-0008 pinning wording; ADR-0007 and
ADR-0009 over-fetch; ADR-0002 and ADR-0012 Mermaid as a later phase; roadmap's four ingestion
states and five reviews; overview's assistant rendering rule, taint, scope and derived-id kinds;
security versus pipeline CSP values; the Size profile identity; "all projects must allow" versus the
intersection scope (the intersection rule stands, with the excluded projects shown to the user);
automatic versus explicit cut-over in the upgrade notes; batch versus change deferral granularity;
identity document's taint wording; `Change` in the replicated table.

## Unverified claims, and what changed

- Kestrel sets protocols per listener or per SNI host name, not per path. **Confirmed and
  applied:** the application host name is HTTP/1.1 only (the Blazor circuit uses it anyway); the
  content host name allows HTTP/2.
- The PostgreSQL "imported snapshot cannot write" sentence was not a PostgreSQL rule; reworded,
  since the design relies only on the read-only exporter.
- `--kv-unified` is now passed explicitly; `BackupDatabase` under a held `BEGIN IMMEDIATE`
  transaction is to be confirmed in phase 1 with the fallback documented; `/slots` is disabled
  outright so its content no longer matters.
- Still unverified: everything specific to Gemma 4; embedding throughput on CPU, GPU and integrated
  GPU; `System.Numerics.Tensors` throughput on `Half`; Vulkan hiding integrated GPUs; cgroup
  delegation needing `Delegate=yes`; CSP `'self'` in opaque-origin frames per browser.

## What the review confirmed from the fourth round

HLC never altered with bounded-skew deferral; the fence algebra (restore during a partition, gap-free
received sequences, stale-instance bounds, double restore on monotone clocks); self-fencing and
isolated-by-default; rendered views outside the blob pool; PostgreSQL and SQLite backup pinning;
per-backup directories and pool prune; strict current-revision search with per-generation
`EmbeddingsComplete`; the liveness projection's order independence; origin-wins for chunk rows;
attachment-aware index updates; the `MessageChannel` handshake direction, download headers and
image-free answers; per-action access evaluation and PAT scope intersection; single-counter
allocation; maintenance-mode restore; merge revisions with parents as dependencies; the KV-cache
figures.
