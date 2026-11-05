# Sixth Design Review, 2026-11-05

An independent, adversarial review of `develop` at commit `2497f90`, after the fifth review's
fixes. Its verdict: every critical and major finding of the fourth round was properly resolved and
the fifth round's additions are well integrated; the new findings are edge cases in the rules the
fifth round introduced. Two critical, four major, four minor. All were accepted; two were resolved
by a different rule than the one proposed, noted below.

## Critical

| Finding | Disposition |
|---------|-------------|
| Pruning a retired incarnation's `ReplicationCursor` once both sites held the same fence contradicted the grow-only retired map: on the next cycle the site read the fence, found no cursor, took its received sequence as zero and re-pulled the stream from the start, failing the pruned-history check every time. Separately, "already superseded when first seen" was judged before the incoming retired map was applied, so a second restore on a slow clock that explicitly retired the first restore's incarnation could itself be retired by that incarnation's higher HLC, leaving no current incarnation. | Cursors for retired incarnations are **never pruned** (one row per restore or seed, a few dozen bytes); `PeerAcknowledgedFence` is dropped. A complete retired stream is a no-op until its fence rises above the received sequence. The **evaluation order** on every incarnation update is fixed: merge the retired map by per-key maximum, remove its keys from the candidates, then choose the highest `(CurrentIncarnationHlc, IncarnationId)` among the remaining candidates and retire the rest. Both cases are regression tests. |
| Discarding a `PublishEmbeddings` whose output hash differed from the stored generation's dropped vectors of the **winning** text when streams replayed out of order: a restored site applying the peer's losing generation, then the peer's embeddings of the winning text (discarded as a mismatch), then its own winning generation ended with no vectors while the peer had them. | A `PublishEmbeddings` **depends on the `PublishGeneration` change** (by change identifier) whose text it embedded, so the existing dependency buffer holds it until that generation is applied and the output-hash check runs only then. *Chosen over a special-case rule keyed on whether the stored generation came from the origin site: the dependency mechanism already exists, is tested, and gives the same outcome without a second buffering path.* The replay interleaving is a regression test. |

## Major

| Finding | Disposition |
|---------|-------------|
| "Deleted with unseen content" was defined by content *arriving into* a deleted project, which depends on arrival order: the site where the content arrived first saw nothing arrive into a deleted project and would hard-delete it, while the other withheld. | Project deletion is a **projection** like page liveness: `Project.Deletes` is a grow-only set of `(DeletedHlc, ObservedWatermarks)`, the deleting site's applied watermark per origin incarnation. `IsDeleted` is "any record later than `RestoreHlc`"; `HasUnseenContent` is "some live content in the project has origin coordinates above every record's watermark for its incarnation". Every replicated row now records the `(OriginSiteId, OriginIncarnation, Sequence)` of the change that created it, so the projection needs no change log. Confirming the deletion appends a covering record; restoring writes `RestoreHlc`. |
| The liveness rule said a new revision "clears the deletion", but a revision does not touch `RestoreHlc`, so the delete record stayed in *D* and the delete-conflict banner could never be cleared by editing; had every revision written `RestoreHlc`, a concurrent partition edit would have suppressed the conflict instead. | Two explicit projections: `IsDeleted` (records cover every head) and `IsDeleteConflicted` (records exist but do not). **Only `Restore` writes `RestoreHlc`**; a replicated revision never does, so a concurrent edit always raises the banner. The banner's keep action, and a UI save on an entity the user can see is deleted or conflicted, write `RestoreHlc` in the revision's transaction. Documents follow the same rule. |
| Effective taint over `PromptSourceIds` failed open on a naive join: a purged or not-yet-arrived source simply vanished from the join and the message looked untainted. User follow-up messages carried no taint, so a question that quoted a tainted answer went to a profile the answer's project forbade. | Resolution is **fail-closed**: every id must resolve to a live source in a live project within scope and the resolved count must equal the set size. **User messages inherit** the prompt sources of every earlier message in the conversation, so taint is monotone along it and the model receives the **longest eligible prefix**. Documented in the data model, assistant, security, identity and overview documents and ADR-0007. |
| Cut-over and the embedding reconciler demanded vectors for "every current live source", so one lexical-only project, one image or one quarantined file blocked cut-over for ever and made the reconciler retry endlessly. Restricting a policy did not withdraw vectors already computed. The review also asked that the user's query not be embedded when a project in scope forbids the embedding profile. | An **embeddable live source** predicate (current, live, complete generation with at least one chunk, project policy allows the serving profile) governs both cut-over and the reconciler. Restricting a policy deletes the project's `Embedding` rows in that space and emits `IndexChange(EmbeddingsWithdrawn)`. *The query-embedding point is resolved by a different rule:* the policy protects the project's **stored text**, not the user's own words; the same question already goes to whichever chat profile the user chose, which a project in scope may forbid, with that project excluded and listed. The query is therefore embedded whenever at least one project in scope allows the profile, lexical-only projects contribute lexical matches, and the composer shows which they are. Skipping vector search for the whole scope would have degraded retrieval for every allowed project because of one restricted one. |

## Minor

Addressed: the restore kept clearing peer thumbprints in step 1, which would have made steps 2 to
4 of a `--rejoin` connect unpinned or fail, so **peer registrations and pins are kept**, a
`--rejoin` restore prints the peer's identity and thumbprints for console confirmation, and a new
`--reset-peers` flag clears them (incompatible with `--rejoin`; the site opens isolated and the
peer is re-registered in the admin UI); `Embedding` gains `VectorBlobHash`, and a blob named by
**any unpruned `Change` row** is live to the collector, so a vector blob is never swept while the
change naming it can still be served to a peer or a restoring site, at a cost bounded by change
retention; the deployment and security documents name the Kestrel mechanism for per-SNI protocols
(the TLS handshake callback's `ApplicationProtocols` list per host name, decided by ALPN, not
`ListenOptions.Protocols`), marked for confirmation in phase 1; ADR-0013's "every project in scope
allows" sentence is replaced by the at-least-one rule with excluded projects listed.

## Unverified claims, and what changed

- The per-SNI ALPN mechanism in Kestrel is the documented approach but is to be confirmed against
  the pinned .NET version in phase 1, together with the `BackupDatabase` question from the fifth
  round.
- Still unverified from earlier rounds: everything specific to Gemma 4; embedding throughput on
  CPU, GPU and integrated GPU; `System.Numerics.Tensors` throughput on `Half`; Vulkan hiding
  integrated GPUs; cgroup delegation needing `Delegate=yes`; CSP `'self'` in opaque-origin frames
  per browser.

## What the review confirmed from the fifth round

The origin-side clock-jump guard and `accept-skew`; source-structure block ids; rendered views
outside the blob pool; `PromptSourceIds` as the taint carrier; active and warming embedding spaces
with explicit cut-over; the site-local credential reset on restore; and the resolution of every
critical and major finding of the fourth round.
