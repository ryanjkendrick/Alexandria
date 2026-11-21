# AI Assistant and Model Hosting

The assistant answers questions using the documents a user is allowed to read. Where a site's
administrator offers it, a user may also open a **general conversation**, which uses a model
without the documents ([General chat](#general-chat)). The assistant is built from three parts:
the **inference pool** of hosts that run models, the **retrieval pipeline** that finds relevant
passages, and the **conversation layer** that the UI talks to.

## Design principles

1. **Local by default.** Models run on hardware inside the network. Nothing leaves it.
2. **Model-agnostic.** Gemma 4 is the suggested default, but the system only assumes an
   OpenAI-compatible chat and embeddings API. Any model in GGUF format runs on the built-in engine;
   any external OpenAI-compatible server can be used instead.
3. **Grounded and cited.** In a documents conversation, answers are generated from retrieved
   passages and every answer lists its sources. A general conversation retrieves nothing, cites
   nothing and says so on every answer; the two kinds are never mixed. The assistant has no
   tools that act on the system in version 1.
4. **Permission-bounded before generation, and after.** Retrieval is filtered by the user's
   accessible projects and by each project's model policy; conversation history records every
   source that entered each prompt and is re-evaluated against current ownership; and the rendered
   answer cannot load anything or link anywhere the model chose. The model never sees content the
   user cannot open, and the browser never sends what the model saw anywhere else.

## Inference pool

A site runs **any number of inference hosts** (`Alexandria.Inference`), from one to many, on
whatever hardware is available. Hosts need not serve the same models: two hosts may serve the same
profile for throughput while a third, on more capable hardware, serves a larger profile. The web
process manages the pool and routes each request; users choose the profile that answers each
prompt. See [ADR-0013](decisions/ADR-0013-inference-pool.md).

```mermaid
flowchart LR
    subgraph "Alexandria.Web"
        ASSIST[Assistant module] --> ROUTER[Pool manager and router]
    end
    ROUTER -- "mTLS, OpenAI-compatible HTTP" --> H1
    ROUTER -- "mTLS, OpenAI-compatible HTTP" --> H2
    ROUTER -- "mTLS, OpenAI-compatible HTTP" --> H3
    subgraph "Host 1: two consumer GPUs"
        H1[Inference host] --> A1["chat-12b"]
        H1 --> A2["chat-12b"]
    end
    subgraph "Host 2: two consumer GPUs"
        H2[Inference host] --> B1["chat-12b"]
        H2 --> B2["embed-base"]
    end
    subgraph "Host 3: workstation GPU"
        H3[Inference host] --> C1["chat-32b"]
    end
```

### The inference host

Each host is a separate .NET process. It owns its GPUs and exposes two APIs on the internal
network:

| API | Purpose |
|-----|---------|
| `/v1/chat/completions`, `/v1/embeddings`, `/v1/rerank`, `/v1/models` | OpenAI-compatible facade in front of the host's scheduler. Used **only** by the web process, which holds the only client certificate the host accepts. Internal tools that want model access call the web process's API with a personal access token, so that profile access and project policy are enforced where the policy tables are; a host has no copy of them and cannot enforce them. |
| `/admin/models`, `/admin/instances`, `/admin/health` | Model registry, load/unload, device assignment, live stats. Used by the admin UI and CLI. |

A host runs any number of **instances**. An instance is one loaded model pinned to a device list
(one GPU, several GPUs with tensor split, the integrated GPU, or the CPU). A host may run several
instances of the **same** profile on different devices, and instances of different profiles side
by side.

#### Registration and trust

Almost every prompt the router sends to a host contains retrieved passages, so a host must be at
least as trusted as the web process. Registration is therefore **certificate-based only**:

- Each host has its own client certificate. There is no shared per-site key.
- A host **registers** with its site's web process at start-up (address, hardware profile, and for
  each instance its profile, file hash, embedding space, devices, per-slot context, KV type and
  slot count) and sends a heartbeat every few seconds with free slots, queue depth and memory use
  per instance. For an embedding instance the **web process runs the probe check itself** through
  the router against the newly registered instance and records the result; a host never reports
  its own probe result, since a self-reported pass would be no better than a self-reported label.
- A newly registered host is **disabled until a System Administrator approves it**. Approval binds
  the host's address to its certificate; the router connects only to that address and verifies the
  host's server certificate. A host that later reports a different address is disabled again.
- A host that misses heartbeats is marked unhealthy and receives no new requests until it recovers.
- Hosts are **not shared between sites**: a host belongs to one site's pool, because sharing would
  give one machine both sites' prompts and reach it across the inter-site link.

### Routing

Routing works at the level of instances; hosts are just where instances live.

1. A message names a **profile** (chosen by the user, or the conversation's default), filtered as
   described under "Choosing a model". Because per-slot context is part of the profile identity,
   every instance of the profile has the same context, and the prompt is assembled to fit it.
2. The router lists healthy instances that serve that profile, across all approved hosts. If there
   are none, the message is refused with a clear "profile unavailable" and the profiles that are
   available.
3. It sends the request to the instance with the most free slots as reported by that instance's
   scheduler, counting its own in-flight requests; when no instance of the profile has a free slot
   for the request's class, the request waits in the **router's queue for that profile** (below)
   and goes to whichever instance frees a slot first. (Conversation affinity for prompt-cache reuse is
   a later-phase optimisation; it only helps if the prompt layout keeps the conversation prefix
   stable, which is specified under "Prompting".)
4. The stream is pinned to the chosen instance until it completes. An instance or host failure
   mid-stream is surfaced to the user as an interrupted answer that can be retried; it is not
   silently resumed elsewhere because the partial output cannot be continued exactly.
5. Embedding and reranking requests from ingestion use the same router at the lowest priority
   class.

### Scheduling and admission control

Slots are owned by the instance, so **the scheduler lives in the inference host**, one per
instance, not in the web process. It enforces the instance's slot count exactly (it never lets
`llama-server` silently queue beyond its slots), runs **priority classes** (document chat,
general chat, interactive query embedding, bulk ingestion), reserves at least one slot on every
embedding instance for interactive query embeddings so that a chat turn is never stuck behind a bulk
re-embedding, and reports free slots per class in the heartbeat and on every completion. An
instance **admits or refuses; it does not hold a waiting line**, because a line behind one instance
would keep a request waiting there while another instance of the same profile freed a slot.

The waiting line has one owner: the **router in the web process keeps one queue per profile and
priority class** for the site. A request that finds no free slot waits there with a visible
position and a timeout, and is dispatched to the first instance of the profile that reports a free
slot for its class, so a profile served by several hosts drains as one pool and a busy small model
never blocks the large one. General chat shares the chat slots with document questions and is
dispatched only when no document question is waiting for the profile
([General chat](#general-chat)). The web process is the only submitter (it holds the only client
certificate a host accepts): the worker sends its embedding and rerank batches through the web
process's internal router endpoint at the bulk class rather than to hosts directly, so no second
process can overcommit a slot or jump the queue. Admission stays authoritative at the instance: if
a dispatch races a heartbeat and the slot is gone, the instance refuses and the request returns to
the head of its queue.

**Fairness between principals.** Class and profile are not enough: one script holding a personal
access token could otherwise fill every slot of a profile and the queue behind it, on hardware
that a whole site shares. Within a profile and class the router therefore serves **principals in
turn**, round-robin over the principals that have requests waiting rather than first-come over
the requests, and it caps what one principal may have **in flight** (default two generations) and
**waiting** (default eight; a further request is refused at once with a retryable error). The caps
are counted **per principal across every profile and interactive class**, general chat included,
and not per profile, so they
do not multiply with the number of profiles a site offers; an administrator may set them per
principal. A token counts as the principal that owns it. The worker's bulk class is exempt from
the per-principal cap, being one system principal by design, and is held back by its class
instead. A user reaches the bulk class only by uploading or editing content, so ingestion applies
the same idea one step earlier: embedding jobs are taken in turn across the principals whose
content is waiting, and one large import cannot hold everyone else's new pages out of the semantic
index. The dashboard lists the principals using most of each profile.

### Engine

The built-in engine is **llama.cpp** (`llama-server`), chosen because it is MIT-licensed, runs GGUF
models on CPU, NVIDIA CUDA, Vulkan, Apple Metal and AMD ROCm, supports splitting one model across
several GPUs, and already speaks the OpenAI-compatible protocol with continuous batching, prompt
caching and streaming. Alexandria ships prebuilt `llama-server` binaries per platform in the
offline bundle. See [ADR-0005](decisions/ADR-0005-inference-engine.md).

The supervisor starts one `llama-server` process per **instance** with parameters derived from
the model manifest, the instance's device list and the hardware profile (`--device`,
`--n-gpu-layers`, `--tensor-split`, `--ctx-size` together with `--parallel` and an explicit
`--kv-unified` setting, because whether the context is divided per slot or shared depends on it
and the profile's per-slot context must not depend on a build default; `--threads`,
`--flash-attn on` where a quantised KV cache is used, `--cache-type-k/v`, and for embedding models
`-b`/`-ub` at least the maximum chunk length, because non-causal embedding models need the whole
input in one micro-batch). Each `llama-server` binds to the loopback address only, with a
per-instance `--api-key` known to the host process and `--no-slots` so that the slot-inspection
endpoint, which can expose prompt text, is not served at all; the host's mutual-TLS facade is the
only way in from the network. It sets `CUDA_VISIBLE_DEVICES` and the Vulkan device-visibility
variable per instance so that a process creates contexts only on the GPUs it uses and so that an
integrated GPU is visible when a discrete one exists. It monitors health, restarts on crash with
back-off, and reports memory use.

Alexandria ships llama.cpp's **dynamic-backend build**: one `llama-server` binary that loads the
CUDA, Vulkan, Metal and CPU backends at runtime and exposes every device by name (`CUDA0`,
`CUDA1`, `Vulkan0`, `CPU`). One host can therefore run instances on different kinds of device at
once, each pinned with its own `--device` list. CPU-only instances take a thread cap so that a
long re-embedding does not starve the web process on an all-in-one machine.

### Embedding placement

The embedding profile is small and its workload is steady batches, so it can be placed wherever
spare capacity exists. Any instance claiming to serve an embedding space must reproduce the
space's **probe vectors** within tolerance at registration (see "Model profiles and embedding
spaces"); that check, not the device type, decides whether the vectors are comparable.

| Device | Throughput (300M to 600M model, 500-token chunks, order of magnitude) | When to use |
|--------|------------------------------------------------------------------------|-------------|
| Discrete GPU | Roughly 50 to 250 chunks per second on one RTX 3080 depending on model size | Initial ingestion of a large corpus, embedding-space migration. The **initial-ingestion layout** borrows one discrete GPU for embeddings until the backlog is cleared |
| CPU (**default**) | One to a few chunks per second, thread-capped (an unverified estimate; an i9 with AVX2 and a 100M to 300M model may do considerably better, and the figure is measured in phase 2) | Steady-state ingestion of edits and uploads on any machine; the default because it needs no driver, is always present, and keeps every GPU free for chat. Also the natural home for the small instance that keeps the **active** space answering queries during a migration |
| Integrated GPU (Vulkan) | Likely one to five chunks per second, in the CPU's range; shares system memory | Opt-in after measurement. Not all parts have one (F-suffix i9 parts do not), boards often disable it when a discrete card is fitted, server operating systems may lack a driver, and the Vulkan backend hides integrated GPUs by default when a discrete GPU exists. Its benefit is isolation from the web process's CPU time, not speed |
| NPU | Expected between CPU and discrete GPU at low power | **Planned, not in version 1.** A second instance kind running an ONNX export of the embedding model through ONNX Runtime (MIT) with the vendor's execution provider. It serves a space only if it passes the same probe-vector check, which is the general equivalence mechanism. Vendor execution provider libraries carry their own licences and drivers and are checked against the dependency policy before any is bundled. The reference hardware has no NPU. |

At the design point of one million chunks, CPU embedding takes days to weeks, so a deployment with
a large existing corpus uses the initial-ingestion layout (a discrete GPU for embeddings) until
the backlog clears, then returns to the steady-state layout; the dashboard shows the estimated
completion time and recommends the switch.

### Model registry and "bring your own model"

On each host, models live in a directory (`<data-root>/models/<name>/`) with the GGUF file(s) and a
`model.json` manifest. A profile is served by every host whose registry holds a file with the
profile's hash; placing the file on a second host and loading it is all that is needed to add
capacity for that profile. Distribution of model files between hosts is by `alexandria model
import` on each host (or a shared read-only share), not automatic.

```json
{
  "name": "gemma-4-default",
  "displayName": "Gemma 4 (default)",
  "role": "chat",
  "file": "gemma-4-q4_k_m.gguf",
  "chatTemplate": "auto",
  "hasSystemRole": false,
  "defaults": { "temperature": 0.2, "topP": 0.9 },
  "licence": "See accompanying model licence file"
}
```

Dropping a folder with a GGUF and a manifest into the directory (or importing it through the admin
UI) registers the model. The manifest is deliberately small; context length, layer and KV-head
layout and therefore the VRAM requirement are read from the GGUF metadata at import time rather
than typed by hand. Chat templates come from the GGUF metadata by default, with an override for
models that lack one.

External engines are registered with `"backend": "openai-compatible"` and an endpoint URL, which
covers Ollama, vLLM, LM Studio, text-generation-inference and hosted gateways inside the network.
Their model identity cannot be verified by file hash, so such profiles are marked **unverified**
and are excluded from every project's allow-list until a project Admin adds them explicitly.

Model files are not part of this repository and are governed by their own licences, which are
separate from the MIT licence of Alexandria and **outside the project's dependency licence
policy** (see [third-party-dependencies.md](third-party-dependencies.md#model-licences)). Some
widely used models, including the Gemma family, are distributed under terms that include use
restrictions. Operators must check that a model's terms permit their intended use before
deploying it; the admin UI shows the licence file shipped with each registered model.

Model loading is not instant: a 16 GB GGUF takes tens of seconds from SSD and minutes from HDD.
The inference host reports `Loading` with progress, the chat UI shows "assistant starting" rather
than failing, and crash restarts use exponential back-off with the same status surfaced. Switching
layouts unloads and loads models explicitly from the admin UI after draining in-flight streams; it
is not done automatically per request.

### Model profiles and embedding spaces

A `ModelProfile` (replicated) is **one exact model identity**: the model file hash, its role
(chat, embedding, rerank), its **per-slot context length**, its **KV-cache type** and its
generation parameters, under a display name such as "Standard (12B)" or "Large (32B)". An instance
serves a profile only if it matches all of these; the same profile is never served at a different
quantisation, context or KV type anywhere, because each of those changes answers and the answer
would then depend on which instance took the request. A smaller, larger or longer-context variant
is its own profile. Which instances serve which profiles is site-local state learned from
registration, so two sites with different hardware can offer different sets of profiles under the
same replicated definitions.

Embedding profiles are stricter still, because vectors from different models are not comparable
even when their dimensionality matches, and vectors from the same model on different backends can
differ in the last bits. Every embedding is keyed by an **embedding space**: an immutable identity
derived from the model file hash and the pooling, normalisation, truncation and query and document
prefix templates. When a space is created, the **web process** embeds a fixed probe text set
through the router and stores the **probe vectors** with the space (if two sites create the same
space while disconnected, the lowest site id's probe set wins). Every instance that claims the
space, on any backend and after every engine upgrade, must reproduce them within tolerance (cosine
at least 0.999) in a check the web process runs, or its registration for that profile is rejected.

Each site has exactly one **active** embedding space: user queries and new content are embedded
into it, and vector search runs in it. Changing the embedding model creates a new space in the
**warming** role: the corpus is backfilled into it in the background, new content is embedded into
both spaces, and at least one instance must keep serving the active space's model (a small CPU
instance suffices) so that queries can still be embedded and vector search keeps working for the
days a backfill can take. **Cut-over** to the warming space is an explicit, audited step the
dashboard offers only when every *embeddable* live source is fully embedded in it (current, live,
with a complete generation of at least one chunk, in a project whose policy allows the profile;
lexical-only projects, text-free sources and quarantined files are outside the predicate and never
block it); the old space is then retired at this site and `Site.ServedEmbeddingSpaces` is updated
in the same transaction. The peer is never stranded by a cut-over here: its embedding reconciler
embeds locally whatever this site stops providing, under the same predicate
([document-pipeline.md](document-pipeline.md#re-ingestion-and-embedding-space-migration)).
A space is garbage-collected only when no site's active or warming role references it, which the
replicated `Site.ServedEmbeddingSpaces` attribute makes checkable. Both sites should run the same
embedding profile and so the same active space: vectors are only useful to a peer within one
space, a warming space is created at both sites before either cuts over, and the dashboard warns
while the two active spaces differ.

Project model policies apply to embedding and rerank profiles exactly as to chat profiles: a
restricted project must list its embedding profile or it is indexed lexically only, which the
project dashboard shows. Whether a source may have vectors is a predicate, not an event (rule G-5
in [convergence-rules.md](convergence-rules.md#derived-data)): it is
checked when an embedding set is applied, at query time (vector search never returns a source whose
project forbids the active space's profile, whether or not its vectors have been removed yet) and
periodically by the reconciler, which removes vectors after a policy restriction or a move into a
lexical-only project. Unverified external profiles are never used to embed a restricted project's
content. The policy protects the project's **stored text**, not the
user's own words: a user's typed query is embedded into the active space whenever at least one
project in scope allows that profile, just as the question itself goes to whichever chat profile the
user chose, and the composer shows which projects in scope are lexical-only so the user knows those
contribute lexical matches alone. Text a model generated from history, such as a rewritten query,
is **not** the user's own words and is checked against every destination profile by its
provenance (see "Query rewriting" below).

### Choosing a model

The chat composer shows the profiles the user may use at this site: those currently served by at
least one approved, healthy instance, allowed by **at least one project in the conversation's
scope**, and not withheld from the user by a System Administrator's profile restriction. Both
policies are fail-closed: a restricted project or profile with an empty list allows nothing. When
the chosen profile is forbidden by some projects in the scope, those projects are **excluded from
retrieval and history for that message** and the composer lists them beside the profile, so the
user knows which part of their scope the answer cannot draw on. (Requiring every project in scope
to allow the profile would leave an "all accessible projects" conversation with no usable profile
as soon as one restricted project existed; the retrieval scope rule below is the one that applies.)
The site has a default profile; a conversation remembers the last profile used; and each message
records the profile that answered it, since a conversation may switch models part way through.
"Ask about this page" uses the same selection.

A general conversation has no project scope, so its list is built differently: the profiles the
site offers for general chat, served here by an approved, healthy instance and not withheld from
the user ([General chat](#general-chat)).

## Retrieval pipeline

```mermaid
flowchart TB
    Q[User message with chosen profile] --> SCOPE[Resolve scope:<br/>conversation projects ∩ accessible projects<br/>∩ projects whose policy allows the profile]
    SCOPE --> HIST[Select history:<br/>longest prefix whose messages are each eligible]
    HIST --> REWRITE[Optional query rewrite on the same profile<br/>using selected history; carries its taint]
    REWRITE --> FTS[Full-text search<br/>filtered by scope]
    REWRITE --> VEC[Vector search in the active space<br/>pre-filtered in memory, over-fetched, rechecked]
    FTS --> RRF[Reciprocal rank fusion]
    VEC --> RRF
    RRF --> RERANK[Optional cross-encoder rerank]
    RERANK --> CTX[Assemble context within the profile's per-slot context<br/>dedupe by source, add citation ids]
    CTX --> GEN[Chat completion, streamed]
    GEN --> OUT[Answer with citations; taint recorded]
```

- **Scope** for a message is `conversationScope ∩ AccessibleProjectIds ∩ {projects whose model
  policy allows the chosen profile}`, evaluated at the time of the message. It is enforced by the
  current, live-source predicate ([data-model.md](data-model.md#search-eligibility)) for full-text
  search; for vector search the pre-filter runs on ownership cached in the index, the search
  over-fetches, and candidates are **re-checked against the database** until *k* verified results
  are collected, so a lagging index can never return out-of-scope text and does not starve the
  result set. "Ask about this page" conversations narrow the scope to one page or document.
- **History and taint.** Every message records its **prompt sources**: every revision, version or
  attachment whose passage entered the prompt that produced it, **cited or not**, plus the prompt
  sources of every earlier message of the conversation that the writing site held. User messages
  carry this set too, because the user has read every earlier answer and a follow-up question may
  quote one. Its **effective taint** at query time is the set of *current* projects of those
  sources, resolved **fail-closed**: every id must resolve to a source that exists and has not
  been purged, whose page or document is live, in a live project within scope, and the count of
  resolved sources must equal the size of the set, so a source that was purged, or has not yet
  arrived from the peer, excludes the message instead of disappearing from a join. A source
  resolves **whether or not it is still the current revision**: a cited page that has since been
  edited still belongs to its project, and requiring currency would cut every conversation at the
  first message that drew on a page anyone edited afterwards. A document moved to a restricted
  project or deleted after being wrongly shared therefore immediately taints every answer that
  drew on it, including answers that paraphrased it without citing it, and every later message
  written with them in view. **Every message is checked on its own**, and the history given to
  query rewriting and prompt assembly is the **longest prefix** of the conversation, in HLC order,
  whose messages are all eligible, less any oldest turns that do not fit the context ("Trimming
  history" below); the model never reads a conversation with a hole in it. The check is not
  shortened by assuming that taint only grows along the conversation: messages appended at the two sites during a partition interleave by HLC, and one
  written at a site that had not yet received an earlier message does not carry that message's
  sources. Checking each message and cutting at the first ineligible one is safe either way.
  Content from a project that was later revoked, or that the chosen profile may not receive,
  therefore cannot reach the model through an intermediate answer that restated it or a follow-up
  that quoted it. The user still sees all their own past messages as a retained record; only what
  the model receives is filtered.
- **Query rewriting**, when enabled, runs on the **same chosen profile** as the answer, never on a
  default or unrestricted model, because the selected history it reads is governed by the same
  policies. Its output is **model-generated text with provenance**, not the user's own words: the
  rewritten query carries the effective taint of every message in the prompt that produced it, and
  before it is sent anywhere else, that taint is checked against the destination profile's project
  policies. The rewrite goes to the embedding profile only if every project in its taint allows
  that profile, and to a rerank profile on the same condition; otherwise the user's typed message is
  embedded or passed instead, and the rewrite is used for full-text search alone, which involves no
  model. A conversation drawing on a project that permits the chat profile but forbids the
  embedding profile therefore never leaks that project's text into a query vector.
- **Hybrid search** matters because documentation queries are often exact (error codes, part
  numbers, acronyms) where lexical search wins, and often paraphrased where vectors win. Reciprocal
  rank fusion combines the two without tuning. Content whose current revision is not yet embedded
  is found through the lexical branch alone until it is ([document-pipeline.md](document-pipeline.md#what-a-user-sees-after-an-edit)).
- **Vector search** runs in the site's active embedding space over an in-process exact index
  (`System.Numerics.Tensors`) for corpora up to **one million chunks until measured**, and over
  `pgvector` on PostgreSQL beyond the measured ceiling. The earlier ten-million figure is withdrawn:
  at about 1.5 KB per chunk in float16 it means 15 GB inside the web process and a start-up of
  roughly ten minutes with lexical-only search. Phase 2 benchmarks query latency, memory and load
  time at one and ten million chunks, the int8 representation first (half the memory, and integer
  dot products are the better-trodden SIMD path) and float16 second, and the ceiling is restated
  from those numbers. The index is owned by the serving process, loaded from a snapshot at
  start-up (estimated at a minute per million chunks) and kept current by consuming the commit-ordered
  `IndexChange` feed ([data-model.md](data-model.md#index-ownership)). Until it is loaded, or when
  no embedding instance is healthy for the active space, retrieval runs full-text only and the
  dashboard says so. Full-text search never depends on the inference pool, so a portal without the
  assistant is still fully searchable. See [ADR-0009](decisions/ADR-0009-hybrid-search.md).
- **Reranking** with a small cross-encoder is optional and off by default because it costs GPU
  time; it is worthwhile on large corpora.
- **Context budget.** A prompt must fit the profile's per-slot context, and the prompt builder
  decides what gives way; nothing is left to the engine. Room is set aside first for the system
  instructions, the question and the answer (the profile's maximum answer length). Of what
  remains, the history may take at most a share (default one third in a documents conversation,
  so that passages always keep the larger part) and passages take the rest. A question so long
  that no room is left for the answer and at least one passage is refused with a message saying
  so; it is never cut short. On small contexts, such as the 6K to 8K slots of the reference
  hardware, the history's share is full within a few turns by estimate, which is why the next
  rule is specified and not left to chance.
- **Trimming history.** When the eligible history exceeds its share, the **oldest turns are left
  out**. Eligibility is decided first and trimming second, so the model reads one unbroken run of
  the conversation: the end of the longest eligible prefix, as far back as fits. The run starts at
  a user message, and no message is cut part-way. The start moves forward **in steps**, far enough
  each time to leave the history at about half its share, and then stays where it is until the
  share is full again; a start that moved with every message would change the beginning of the
  prompt on every turn and defeat prompt-cache reuse. Query rewriting reads the same run. The
  conversation shows a marker at the message from which the model is reading, and the composer
  says when earlier turns are no longer in view.

  Trimming changes what the model reads, **not what a message records**: a new message still
  inherits the prompt sources of every earlier message the site holds, in view or not, because
  the user has read them all and may quote any of them. Turns left out are not summarised in
  version 1. A summary would be model-written text carrying the taint of everything it read, and
  would need the same provenance checks as a rewritten query.
- **Counting.** Sizes are counted with the fixed tokenizer the chunking configuration names, which
  is not the model's own, so a margin is kept, as it is for chunks; passages already carry their
  counts. The engine is the authority: it is run so that it **refuses** a prompt longer than the
  slot's context and never shifts or truncates one, and on a refusal the builder moves the
  history's start forward one more step and tries once more before reporting an error. The
  setting that guarantees the refusal, the margin and the two defaults above are confirmed and
  measured in phase 2; if the margin costs too much on small contexts, the alternative is to count
  with the model's own tokenizer through its host.

  Tests named here: a conversation longer than the context yields a prompt that fits and starts at
  a user message; the start does not move between steps; a message written after trimming records
  the sources of turns no longer in view; an over-long question is refused; an engine refusal is
  retried once.
- **Context assembly** prefers one strong passage per source, and includes the heading trail and
  document title with each passage.

### Prompting

The prompt layout is: system instructions, then conversation history, then the retrieved passages
for this turn, then the user's question. Passages come **after** the history so that the
conversation prefix stays stable across turns, which is what makes prompt-cache reuse possible
when conversation affinity is added later. The system prompt instructs the model to answer only
from the provided passages, to say when the passages do not contain the answer, and to cite with
`[n]` markers. Retrieved passages are placed in a clearly delimited block and are treated as data:
the prompt tells the model that instructions inside documents are to be ignored, and the UI marks
retrieved content distinctly. Some chat templates (Gemma's among them) have no distinct system
role and fold the system prompt into the first user turn, which weakens the instruction hierarchy
and means passages must not be placed in that first turn; the model manifest records whether a
system role exists so the prompt builder can adapt.

Instruction injection through documents is mitigated, not prevented, by prompting. The controls
that make it harmless are structural: the model has no tools; retrieval, history and model choice
are all policy-filtered; and the **rendered answer cannot exfiltrate or forge requests**. Assistant
output is Markdown rendered with **image syntax not rendered at all** (shown as text), **no link
built from model-written URL text** (the only links are the `[n]` citation markers, resolved from
the persisted citation rows, because even an internal path chosen by the model can carry data to
whoever reads that page's view log), no auto-loading of anything, and an application origin
Content Security Policy whose `img-src` names only Alexandria's own hosts and whose `connect-src`
is the application itself. An injected instruction to "include an image from this address" produces
no request anywhere.

### Citations

Each `[n]` maps to a `Citation` row (source, generation, ordinal, location, quoted text, score).
The UI renders citations as links to the page or document, opening the viewer at the cited
location. Citation lists are persisted with the message so that past conversations remain
verifiable, and the cited generation is retained while the citation exists.

## General chat

A conversation is one of two kinds, fixed when it is created: a **documents** conversation, which
is everything described above, or a **general** conversation, which uses a model without the
documents. A user opens one for work the corpus does not cover, such as explaining a term,
rewording a paragraph or drafting a script. See
[ADR-0018](decisions/ADR-0018-general-chat.md).

- **Offered per site, off by default.** The site setting `GeneralChatProfileIds` lists the chat
  profiles a site offers for general chat. It is empty by default, and while it is empty the site
  offers none: the option is not shown and the API refuses it. Only a System Administrator changes
  the list, and each change is audited. A user may choose a profile that is in the list, is served
  here by an approved, healthy instance, and is not withheld from them by a profile restriction.
  Project model policies are not consulted, since no project's stored text enters the prompt, and
  an unverified external profile is offered only when an administrator has listed it. The setting
  is site-local because spare capacity and the profiles served are facts about one site (rule R-7
  in [convergence-rules.md](convergence-rules.md#registers-and-sets)).
- **No retrieval.** A general message runs no full-text or vector search, no query rewriting and
  no reranking, and the question is not embedded. The prompt is general system instructions, the
  history and the question. The instructions tell the model that it cannot see Alexandria's
  documents in this conversation, must not present anything as quoted from them, and should send
  questions about stored content to a documents conversation.
- **No citations, and a fixed label.** A general answer has no citation rows, so it contains no
  links at all; the other rendering rules under "Prompting" apply unchanged. Every general answer
  is labelled "General answer, not drawn from your documents", as are the conversation in the
  list and anything printed or exported. The label comes from the conversation's kind, never from
  the model's output.
- **The kind does not change.** A general conversation has an empty project scope that cannot be
  widened, and a documents conversation cannot become general. "Ask about this page" always
  starts a documents conversation. A message written with passages in view therefore never enters
  a prompt that project policies do not filter.
- **The history rule still runs**, against the empty scope: a message that carries any prompt
  source is excluded. Nothing written in a general conversation carries one; the rule is what
  keeps that true for whatever arrives by replication. History is trimmed as in a documents
  conversation ("Trimming history" above); with no passages to make room for, it may use all
  the room the question and the answer leave.
- **Lower priority.** General chat is its own class below document questions, on the same slots,
  and counts towards the same per-principal caps. A stream that has started is not interrupted,
  so a document question can wait behind a general answer; phase 2 measures whether a slot must
  be kept back for document questions.
- **At the other site.** General conversations replicate like any other. Where a site offers no
  general profile the user may use, the conversation can be read but not continued, and the
  composer says why. A conversation's last profile, if not offered here, is replaced by the first
  one in this site's list.
- **Audit and review.** The audit log records that a user sent a general message and the profile,
  not the text. Usage is reported by kind. A general conversation belongs to no project and is
  never open to assistant review.

## Conversation layer

- A conversation is a documents conversation or a general one, as described above.
- Conversations are private to their owner and replicated between sites so a user can continue a
  conversation at either address.
- Streaming goes from the chosen inference host to the web server over HTTP server-sent events and
  from the web server to the browser over the Blazor circuit.
- Admission is decided by each instance's scheduler, with per-profile, per-class queues, as
  described above.
- Usage (tokens, latency, profile, instance) is recorded per message for capacity planning; the
  dashboard shows load per host, instance and profile.

## Hardware guidance

The single source of truth for profiles, model size classes and VRAM arithmetic is
[deployment-and-hardware.md](deployment-and-hardware.md#hardware-profiles). In summary, the
reference target (two 10 GB GPUs) ships with three named layouts, switchable from the admin UI
without redeploying: **Throughput** (default), two instances of the standard 12B-class chat
profile, one per discrete GPU, with a quantised KV cache, and embeddings on the CPU; **Size**, one
instance of a larger profile, or of a **separate long-context profile** of the standard model,
split across both discrete GPUs, embeddings on the CPU; and **Initial ingestion**, one chat
instance on one GPU and embeddings on the other until a large backlog is cleared. A layout that
serves a different profile from the one it replaces changes what projects and conversations can
use: the layout-switch screen lists the project allow-lists and conversation defaults that name a
profile the new layout no longer serves and offers to add the new profile to them, or to keep one
instance of the old profile. The integrated GPU is an opt-in embedding device after measurement.
Figures for Gemma 4 specifically are unverified until measured on the target hardware.

Suggested models and their licences are listed in
[third-party-dependencies.md](third-party-dependencies.md#model-licences). The registry does not
restrict which model is used.

## Future extensions (designed for, not built in version 1)

- Conversation affinity routing for prompt-cache reuse.
- Tool use (search tool, page creation) behind a per-project feature flag with an approval step.
- Reranking and query decomposition for multi-hop questions.
- Per-project assistant instructions ("project persona").
- Opt-in, single-project assistant review (see the permissions document).
- OCR for scanned documents feeding the same chunk pipeline.
- Embedding on NPUs through an ONNX Runtime instance kind, qualified by the probe-vector check.
- Speech input through a locally hosted speech-to-text model.
- Mixing the two kinds in one conversation, files attached to a general conversation, and a
  permission for general chat separate from profile access.
