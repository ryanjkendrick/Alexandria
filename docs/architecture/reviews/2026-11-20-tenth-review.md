# Tenth Design Review, 2026-11-20

An independent review of the changes between commits `ab0a2e4` and `d69c1ef`: the ninth round's
fixes, including the new [convergence-rules.md](../convergence-rules.md), and the switch to
.NET 11 ([ADR-0017](../decisions/ADR-0017-target-dotnet-11.md)). The reviewer was asked to break
the new and changed rules with concrete counterexamples, to look for contradictions between
documents, to find anything lost when the replication document and ADR-0004 were cut down, to
audit every disposition of the ninth review, and to check the .NET 11 claims against Microsoft's
own pages.

Its verdict: every ninth-round disposition is present in the documents, but six are only partly
adequate and two claimed more than they delivered. Two findings are high, eight medium, six low,
with eight contradictions or losses and five corrections to ADR-0017. All were accepted. The rule
count rises from 65 to 68.

## High

| Finding | Disposition |
|---------|-------------|
| **R-3 was wider than the schema.** The rule said removal rows are keyed by what they relate, but `RoleAssignment` and `Label` had random identifiers, so two sites granting the same role while disconnected made two rows and a revocation reached one. And `ProjectModelPolicy.AllowedProfileIds` and `ModelProfileAccess.PrincipalIds` were whole-list registers: a site editing an old copy of a list brought back an entry the other site had removed, which broke the fail-closed claim. | Relation rows now have identifiers **derived from what they relate** (N-2, R-3): `RoleAssignment` by subject and role, `ProjectMembership`, `LocalGroupMembership` and `LabelAssignment` by their pair, `Label` by its normalised name. New rule **R-8: a collection that grants is rows, not a list.** The two allow-lists become `ProjectModelPolicyEntry` and `ModelProfileAccessEntry`, one row per member. `Conversation.ProjectScope` stays a single register by stated choice, since only its owner writes it and it can only narrow. A schema check is in the case table. |
| **A purged revision's stub was never created when the purge arrived first.** A restored site replaying streams could apply `Purge(r2)` before `AddRevision(r2)`; the latter was then a no-op, the child `r3` was applied against a satisfied dependency, and the site saw `r1` and `r3` as two heads where its peer saw one. | Rule **X-6**: the `Purge` of a revision or version **carries the stub fields itself** and creates the stub when the revision is absent. D-3 notes the one case in which a graph node may name a parent that has not arrived. `PurgedEntity` gains `Stub`. The restore-replay case is in the case table. |

## Medium

| Finding | Disposition |
|---------|-------------|
| **K-2 claimed a clock error could only delay a removal.** It bounded the record's timestamps but not the deciding site's own clock: a site that rebooted a hundred days fast and accepted the time under T-5 would purge yesterday's deletes. | Rule **K-2** now requires the age to pass on **two clocks**: the wall clock, measured from the latest of three timestamps, and the site's own persisted **running-time counter**, which never reads the wall clock. `SiteCounter.RunTime` and `Change.StoredRunTime` are added. |
| **T-4's new reference time made skew a per-step bound**, so a clock gaining a little at a time was accepted at every step and both sites could ratchet hours ahead of real time unnoticed. | New rule **T-8**: a non-blocking alert and a dashboard figure whenever an HLC is ahead of the wall clock by more than the bound, or the wall clock has parted from the monotonic clock since it was last corroborated. Deferral and the guard are unchanged. |
| **Re-deriving a collected generation could produce a different text** than the hash its row records, after which vectors of one text would be applied to chunks of another. | New rule **G-8**: chunks are stored only under the hash the generation row records; on a mismatch the site stores nothing and fetches the chunk set from its peer through a new endpoint; if no site has it, the remedy is G-3's (fix the extraction, raise the tool-chain version). D-4 applies a set only where the chunks are held. |
| **Vectors discarded while a source was briefly deleted or restricted were never replaced**, because none of the reconciler's conditions fired when the origin still held them. | The reconciler gains a condition: the origin's backlog has passed the source and no set has been applied here within a grace period. G-7 states the guarantee. |
| **G-6 said vectors go when a generation "stops being active"**, which read literally drops a source out of vector search during an extractor upgrade. | G-6 and the pipeline document now say *lexically* active for full-text entries and *semantically* active for vectors. |
| **Retention could issue final purges while the sites ran different rule versions**, on projections they might compute differently. | Rule **P-9**: retention issues no purge while rule versions differ; X-3 lists it as a condition. Incompatibility is a minimum compatible rule version checked in the handshake, not a release note. |
| **Break-glass accounts opened with the backup's passwords after an isolated restore**, including one that had leaked and been rotated since. | The site does not open until each break-glass password has been set at the console. The delay curve for break-glass logins is specified (doubling to five minutes per account and address, an address refused after ten failures, a floor of one attempt per thirty seconds per account after ten consecutive failures) and their passwords are generated. |
| **The single-web-process lock had no mechanism** and no behaviour on losing it. | ADR-0001 names two: a start-up lock (session advisory lock on PostgreSQL, locked file on SQLite) and a **fencing token**, `SiteCounter.WebInstanceId`, checked in every write the web process makes; a process that finds another identifier stops serving and exits. Two tests are named. |

## Low

Addressed: a **deregistered peer** is now refused with a distinct answer, on which it fences itself
and alerts, and the command reports the changes that will be lost and asks for confirmation (K-4);
**K-3 and R-5** list the cases they had missed (derived rows replaced under G-3 and D-4; messages
redacted by an expunge); **K-2's starting point** is defined for site-local events, and audit
retention is measured by K-2; **D-4** makes the `EmbeddingSpace` row a dependency and discards a
set for a space the site does not serve, and G-5 is defined over profiles as replicated rows; the
**ninth review log** no longer has two contradictory sections on unverified claims; the
**router's caps** are counted per principal across all profiles and interactive classes, and
ingestion takes embedding jobs in turn across the principals whose content is waiting.

Two operational points from the reviewer's notes are also recorded: a password set at a restored
site replaces an older change at the peer by last-writer-wins, and a seed export's pin is extended
by the seeding site's catch-up pulls as well as by its fetches, so removable media may travel
slowly.

## Document contradictions and losses

Corrected: ADR-0016's "measured by `CreatedAt`"; the `EmbeddingSpace` row's reference to a rule
that no longer exists; the pipeline document's "current head" and its pointer to the replication
document; the deployment document's "only route" for restricted distributions; ADR-0008's
"replicated rows only"; the `ProjectModelPolicy` row's three places for a four-place predicate,
and the `Citation` note.

Restored, having been lost in the ninth round's cut-down: the owner of a suffixed project is told
only that the key was taken (P-3); a tombstone is not an input to any other entity's projection
except key allocation (P-1); a self-fencing instance raises an alert (I-8). The removal of
`DerivationGeneration.IsComplete` is now stated: a generation row exists only once its chunk set
is complete (G-1, P-8).

## ADR-0017

The reviewer confirmed on Microsoft's pages the release date, the shared end of support and the
listed features. Corrected in the record:

- The PostgreSQL provider for EF Core 11 was published as stable on 20 November 2026, so the
  fallback to the version 10 data packages is withdrawn. This was checked again when the fixes
  were applied.
- The x86-64-v2 baseline is confirmed by Microsoft's compatibility note, with precompiled code
  targeting x86-64-v3. It is now a stated prerequisite in the deployment document.
- Runtime async is no longer a preview. Keeping it off is restated as a choice.
- The inline-style change is shown for one component only, and the record now says so.
- The pause of inactive tabs is a separate package, now in the optional dependency list.
- Half-precision conversion is widely accelerated and half-precision arithmetic is not; the
  record's wording implied the reverse.

## Unverified claims, and what changed

- New and unverified: the suspend-counting monotonic clock as a persisted running-time counter on
  each platform; the session advisory lock and the locked file behaving as described when their
  holder dies; the defaults chosen for break-glass delays.
- Still not stated by Microsoft's notes: whether a paused Blazor session resumes after the web
  process has restarted. It is tested in phase 1 and nothing relies on it.
- Unresolved between two of Microsoft's pages: whether Windows on Arm64 now requires the LSE
  instructions. Alexandria publishes no Windows Arm64 build.
- The servicing-release condition of ADR-0017 can first be met by 11.0.1.
- Still unverified from earlier rounds: everything specific to Gemma 4; embedding throughput on
  CPU, GPU and integrated GPU; the counter's write-rate target on PostgreSQL; reading the
  time-synchronisation status from .NET; `System.Numerics.Tensors` throughput on `Half`; Vulkan
  hiding integrated GPUs; cgroup delegation needing `Delegate=yes`; CSP `'self'` in opaque-origin
  frames per browser; the per-SNI ALPN mechanism in Kestrel; `BackupDatabase` under a held
  `BEGIN IMMEDIATE`; both sandbox mechanisms of ADR-0015, the container pattern and the two routes
  on distributions that restrict user namespaces.
