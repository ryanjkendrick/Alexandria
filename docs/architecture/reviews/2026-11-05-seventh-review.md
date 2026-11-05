# Seventh Design Review, 2026-11-05

An independent review of `develop` at commit `3eeb3fb`, after the sixth review's fixes. Its
verdict: the structure is sound and should be retained (modular monolith, separate inference
processes, content-addressed storage, one access policy, independent lexical indexing, explicit
revision graphs, durable index events, isolated restore); the remaining risk is in the interaction
between replication, recovery, retention and permissions. Four high and two medium findings. All
were accepted. One reverses a rule the sixth round introduced; one adds a new decision record.

## High

| Finding | Disposition |
|---------|-------------|
| The sixth round made `PublishEmbeddings` depend on the **identifier of the `PublishGeneration` change** it embedded. Seeds carry no change log and the log is pruned, so a seeded site holding the generation row would buffer the embeddings for ever, and reseeding reproduced the gap. | The dependency is now over **generation state**, which seeds carry: the set is applied when the generation row holds the same hash, discarded when the row was published by the source's origin site (final) with a different hash, and buffered otherwise. This is the rule the sixth review proposed and I declined in favour of the change-identifier dependency; that choice was wrong, and the data model now states the general principle that no dependency or projection may refer to a change identifier. The replay counterexample still holds, and a prune-then-seed catch-up test is added. |
| `HasUnseenContent` compared deletion watermarks with the coordinates of the change that **created** each row, so a page that both sites already knew, moved into a project during a partition while the other site deleted that project, was never flagged and retention could destroy it. Attachments were not in the predicate. | The projection compares watermarks with **membership coordinates**: for a page or document, the coordinates of the change that last wrote its `ProjectId` register (`ProjectIdOrigin`, so a move in counts like a creation); for a revision, version or attachment, its creation coordinates. Moves and attachments are regression tests in both delivery orders. |
| History is filtered for the chosen chat profile, then query rewriting produces text from that history and the "at least one project allows the embedding profile" rule embedded it. A project permitting the chat profile but forbidding the embedding profile leaked its text into a query vector. | A rewritten query is **model-generated text with provenance**, not the user's own words: it carries the effective taint of the prompt that produced it and is sent to a destination profile only if every project in that taint allows it; otherwise the user's typed message is used for that destination and the rewrite serves full-text search alone. The user's-own-words exception from the sixth round is kept for typed text only. |
| The extraction child's "no database or network access" was a promise, not a mechanism: job objects and cgroups limit resources and do not restrict access, and the child ran as the worker. | New [ADR-0015](../decisions/ADR-0015-extraction-sandbox.md): an enforceable per-platform contract (files limited to the runtime, binaries and a per-job scratch directory; no network including loopback; no inherited handles, credentials or environment; resource limits; **refusal to extract** when the sandbox cannot be built, proven by an adversarial self-test). Windows: AppContainer with no capabilities inside a job object. Linux: user, network, mount and PID namespaces with a private root via util-linux `unshare` and `setpriv`, or a sandboxed systemd template unit under a polkit rule where unprivileged namespaces are disabled. Both mechanisms are marked for validation in phase 1. |

## Medium

| Finding | Disposition |
|---------|-------------|
| Two disconnected sites could both raise the chunking `ConfigVersion` to the same number with different settings; the version was in the generation identity and the settings hash was not, so one identity had two contents. | Chunking configurations are **immutable, content-addressed `ChunkingConfiguration` rows** (derived id), and the active one is a replicated last-writer-wins register. `ConfigId` replaces `ConfigVersion` in the generation identity, so different settings never share an identity. Activation ranks generations under the active configuration first, then by tool-chain version, with the configuration hash as the final tie-break; the losing configuration's generations retire. |
| Project-key suffixing was deterministic but not unique: two projects requesting `ops` became `ops` and `ops-2`, and a third requesting `ops-2` also became `ops-2`. | Keys are allocated **sequentially in HLC order over the whole keyspace**, generated suffixes included: each project takes its requested key if no earlier allocation holds it, else the first free `-2`, `-3`, ...; the third project becomes `ops-2-2`. The `ops`, `ops`, `ops-2` sequence with rename, deletion and restoration is a regression test. |

## Unverified claims, and what changed

- The sandbox mechanisms in ADR-0015 are the documented platform facilities but are to be
  validated in phase 1: the AppContainer's access to the runtime directory, `unshare` under each
  supported distribution's default restrictions, and the systemd fallback's latency.
- The review's closing point stands and the roadmap already says it: at this commit there is no
  runnable application or harness, so every capacity figure and platform behaviour in the documents
  is a hypothesis until measured. Its recommended next milestone matches phase 0 and the phase 1
  vertical slice.
- Still unverified from earlier rounds: everything specific to Gemma 4; embedding throughput on
  CPU, GPU and integrated GPU; `System.Numerics.Tensors` throughput on `Half`; Vulkan hiding
  integrated GPUs; cgroup delegation needing `Delegate=yes`; CSP `'self'` in opaque-origin frames
  per browser; the per-SNI ALPN mechanism in Kestrel; `BackupDatabase` under a held
  `BEGIN IMMEDIATE`.
