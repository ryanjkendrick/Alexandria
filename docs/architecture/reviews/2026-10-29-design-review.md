# Design Review, 2026-10-29

An independent review of the architecture as merged to `develop` at commit `a1f476a`. This log
records each finding and what was done about it, so later readers know why the documents say what
they say.

## Verdict

The headline decisions held. The review blocked on four issues that would each have caused silent
data divergence or a security bypass, and listed thirteen major and about twenty-five minor
items. The dispositions below were applied in the documents. A
[second review](2026-10-29-second-review.md) later showed that several of these fixes were
incomplete (the tree cycle repair was itself non-convergent, SQLite still ran extraction
in-process, restore lacked dependency handling) and superseded them.

## Critical

| Finding | Disposition |
|---------|-------------|
| The change log sequence, if taken from a database sequence, is not in commit order, so a puller can skip a change that commits late. | Sequence is now allocated from a locked per-site counter row in the same transaction; harness test added to the plan. |
| A site restored from backup re-issues sequence numbers its peer already applied. | Added site epochs, bumped on every restore or seed; cursors are per origin and epoch; restore pulls back the site's own lost changes first. |
| Field-level last-writer-wins had no stored timestamp to compare against, so arrival order decided outcomes. | Every mutable row stores `UpdatedHlc`; independently merged fields carry a per-field HLC map; rows are described as LWW registers. |
| A hand-written HTML sanitiser with output in the Blazor Server DOM; one bypass exposes the whole circuit. | New ADR-0012: Office and RTF are rendered from a closed block model; uploaded HTML and SVG go through AngleSharp and HtmlSanitizer; all untrusted markup, pdf.js and Mermaid are served from a separate content origin in a sandboxed frame; nonce-based CSP. |

## Major

| Finding | Disposition |
|---------|-------------|
| Directory reachability per site was unaddressed, so "site keeps working when the link is down" did not hold for logins. | Added a directory availability section, the domain-controller-per-subnet prerequisite, per-site service principal names, the explicit single sign-on flow and the degraded behaviour. |
| The 27B-class layout on two 10 GB GPUs does not fit once KV cache per parallel slot is counted; documents disagreed on where embeddings run. | The 12B-on-GPU-0 plus embeddings-on-GPU-1 layout is the default; the larger model is an opt-in layout with reduced context and concurrency; VRAM arithmetic is specified and the manifest value is derived from the file. |
| Re-embedding and index load times were not quantified. | Throughput and start-up figures added; old embeddings stay live during re-embedding; the vector index has a warming state during which retrieval is full-text only; GPU embedding required above about 50,000 chunks. |
| Chunk and embedding replication contradicted itself; duplicate ingestion and dangling citations were possible; per-chunk change rows and JSON floats were too heavy. | Ingestion happens at the origin; chunk identifiers are deterministic; one `ChunksReplaced` change per source version with binary vectors; citations stored by source, location and quoted text. |
| Seeding from sequence zero contradicted log retention; retention needed acknowledgements the protocol lacked. | Seeding is a snapshot plus catch-up; pulls carry the puller's cursors as acknowledgements. |
| Directory group sync at both sites churned replicated rows; a replicated reference counter cannot converge. | Directory group membership is a site-local cache; the blob reference count is derived by query. |
| In-process extraction cannot be memory-capped in .NET. | Extraction runs in the worker process under a watchdog; ZIP and XML limits specified. |
| Native PDF viewing is often disabled by policy and cannot highlight citations. | pdf.js (Apache 2.0) is bundled as the default viewer. |
| The suggested default model's licence has use restrictions. | Model licences are documented per suggested model; the policy states explicitly that model weights are outside it and that the operator decides. |
| DPAPI-protected data-protection keys are not restorable on other hardware. | Keys are certificate-protected; nothing durable depends on them beyond sessions. |
| Cross-origin causal ordering was unspecified for three or more sites; apply mode and tree cycles were unaddressed. | Version 1 is scoped to two sites; replication apply mode is defined; cycle detection rule added. |
| Roadmap put HLC in phase 3 and backups in phase 4. | Both moved to phase 1. |
| SQLite concurrency was not designed. | WAL mode, busy timeout, single-writer queue, portable leasing, local disk requirement; worker process mode is PostgreSQL-only. |

## Minor

Addressed: conversation privacy versus audit contents; local accounts status; format support
status markers; ROCm availability; vector column type; chunk project id on move; blob
authorisation with shared blobs; key-collision notice leaking existence; missing personal access
token and attachment chunk source; missing dependencies (ColorCode, DiffPlex, FsCheck,
`System.Numerics.Tensors`, SQLitePCLRaw, hosting integrations, Mermaid transitive licences); HNSW
memory ceiling; pgvector filtered search; Linux native prerequisites; Gemma system role; model
load time; upload path; RTO wording; certificate rotation; mixed-version rules; slug collisions on
rename; project deletion semantics; test project list; OpenSearch licence; `tokenGroups` SID
resolution; backup verify privilege.

## Not verified

Everything specific to Gemma 4 (sizes, context, llama.cpp support, VRAM) remains unverified until
measured on the reference hardware. Embedding throughput figures are order-of-magnitude estimates.
