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
| `/v1/chat/completions`, `/v1/embeddings`, `/v1/rerank`, `/v1/models`, `/v1/count` | OpenAI-compatible facade in front of the host's scheduler, plus a token count that applies a profile's chat template and its model's tokenizer without taking a generation slot. Used **only** by the web process, which holds the only client certificate the host accepts. Internal tools that want model access call the web process's API with a personal access token, so that profile access and project policy are enforced where the policy tables are; a host has no copy of them and cannot enforce them. |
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
   available to that conversation (for a general conversation, those the site offers for
   general chat).
3. It sends the request to the instance with the most free slots as reported by that instance's
   scheduler, counting its own in-flight requests; when no instance of the profile has a free slot
   for the request's class, the request waits in the **router's queue for that profile** (below)
   and goes to whichever instance frees a slot first. (Conversation affinity for prompt-cache reuse is
   a later-phase optimisation; it only helps if the prompt layout keeps the conversation prefix
   stable, which is specified under "Prompting".)
4. The stream is pinned to the chosen instance until it completes. An instance or host failure
   mid-stream is surfaced to the user as an interrupted answer that can be retried; it is not
   silently resumed elsewhere because the partial output cannot be continued exactly. The partial
   answer is stored marked incomplete and is never used as history ("Trimming history"). Every
   answer, whole or partial, is cleaned before it is stored: each U+0000 and each half of a
   surrogate pair becomes U+FFFD (rule R-9), judged on the text as a whole, since a pair can be cut
   between two pieces of the stream.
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
dispatched only when no document question **that could itself be dispatched** is waiting for the
profile; a question held back by its own principal's in-flight cap does not hold general chat back
([General chat](#general-chat)). The web process is the only submitter (it holds the only client
certificate a host accepts): the worker sends its embedding and rerank batches through the web
process's internal router endpoint at the bulk class rather than to hosts directly, so no second
process can overcommit a slot or jump the queue. That endpoint is on the private listener that also
takes host registrations; it accepts only the worker's own client certificate and only the bulk
class. Admission stays authoritative at the instance: if a dispatch races a heartbeat and the slot
is gone, the instance refuses and the request returns to the head of its queue.

**Fairness between principals.** Class and profile are not enough: one script holding a personal
access token could otherwise fill every slot of a profile and the queue behind it, on hardware
that a whole site shares. Within a profile and class the router therefore serves **principals in
turn**, round-robin over the principals that have requests waiting rather than first-come over
the requests, and it caps what one principal may have **in flight** (default two generations) and
**waiting** (default eight; a further request is refused at once with a retryable error). The caps
are counted **per principal across every profile and interactive class**, general chat included,
and not per profile, so they do not multiply with the number of profiles a site offers; an
administrator may set them per principal. A token counts as the principal that owns it. The
worker's bulk class is exempt from the per-principal cap, being one system principal by design, and
is held back by its class instead. A user reaches the bulk class only by uploading or editing
content, so ingestion applies the same idea one step earlier: embedding jobs are taken in turn
across the principals whose content is waiting, and one large import cannot hold everyone else's
new pages out of the semantic index. The dashboard lists the principals using most of each profile.

### Engine

The built-in engine is **llama.cpp** (`llama-server`), chosen because it is MIT-licensed, runs GGUF
models on CPU, NVIDIA CUDA, Vulkan, Apple Metal and AMD ROCm, supports splitting one model across
several GPUs, and already speaks the OpenAI-compatible protocol with continuous batching, prompt
caching and streaming. Alexandria ships prebuilt `llama-server` binaries per platform in the
offline bundle. See [ADR-0005](decisions/ADR-0005-inference-engine.md).

The supervisor starts one `llama-server` process per **instance** with parameters derived from
the model manifest, the instance's device list and the hardware profile (`--device`,
`--n-gpu-layers`, `--tensor-split`, `--ctx-size` set to the profile's per-slot context times
`--parallel`, with the unified KV buffer turned off so that every slot gets exactly that context
and nothing depends on a build default, and context shift turned off so that the engine never
drops part of a prompt to make room; `--threads`,
`--flash-attn on` where a quantised KV cache is used, `--cache-type-k/v`, and for embedding models
`-b`/`-ub` at least the maximum chunk length, because non-causal embedding models need the whole
input in one micro-batch). Each `llama-server` binds to the loopback address only, with a
per-instance `--api-key` known to the host process and `--no-slots` so that the slot-inspection
endpoint, which can expose prompt text, is not served at all; the host's mutual-TLS facade is the
only way in from the network. It sets `CUDA_VISIBLE_DEVICES` and the Vulkan device-visibility
variable per instance so that a process creates contexts only on the GPUs it uses and so that an
integrated GPU is visible when a discrete one exists. It monitors health, restarts on crash with
back-off, and reports memory use. After each start the host **reads back the per-slot context the
engine reports** and does not register the instance if it differs from the profile's, so the
figure the prompt builder works to is the one the engine enforces. The option names for the KV
buffer and context shift, and where the engine reports the figure, are confirmed against the
bundled build in phase 2. No on-disk prompt cache or slot save path is configured, and the
engine's in-memory cache of earlier prompts is turned off, so a prompt lives only in the slot that
served it until that slot is used again and never outlives the engine process. That cache pays
only with conversation affinity and returns with it. The engine runs at a verbosity that does not
log prompt text, writes no log file of its own and is given no directory to log prompts to.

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
| Discrete GPU | Roughly 50 to 250 chunks per second on one RTX 3080 depending on model size | Initial ingestion of a large corpus, embedding-space migration. The **initial-ingestion layout** borrows one discrete GPU for embeddings until the backlog is cleared. On a host with one card, the reference machine included, that is the only card, and the chat instance is stopped for as long |
| CPU (**default**) | One to a few chunks per second, thread-capped (an unverified estimate; an i9 with AVX2 and a 100M to 300M model may do considerably better, and the figure is measured in phase 2) | Steady-state ingestion of edits and uploads on any machine; the default because it needs no driver, is always present, and keeps every GPU free for chat. Also the natural home for the small instance that keeps the **active** space answering queries during a migration |
| Integrated GPU (Vulkan) | Likely one to five chunks per second, in the CPU's range; shares system memory | Opt-in after measurement. Not all parts have one (F-suffix i9 parts do not; the reference machine's i9-10850K does), boards often disable it when a discrete card is fitted, server operating systems may lack a driver, and the Vulkan backend hides integrated GPUs by default when a discrete GPU exists. Its benefit is isolation from the web process's CPU time, not speed |
| NPU | Expected between CPU and discrete GPU at low power | **Planned, not in version 1.** A second instance kind running an ONNX export of the embedding model through ONNX Runtime (MIT) with the vendor's execution provider. It serves a space only if it passes the same probe-vector check, which is the general equivalence mechanism. Vendor execution provider libraries carry their own licences and drivers and are checked against the dependency policy before any is bundled. The reference hardware has no NPU. |

At the design point of one million chunks, CPU embedding takes days to weeks, so a deployment with
a large existing corpus uses the initial-ingestion layout (a discrete GPU for embeddings) until
the backlog clears, then returns to the steady-state layout; the dashboard shows the estimated
completion time and recommends the switch. On a host with a single card the switch takes the
assistant out of service at that site until it is switched back, and the screen says so before
the operator confirms. Pages, uploads and full-text search are unaffected, and the alternative
is to stay on the CPU and wait. An embedding-space migration is the same choice.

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
widely used models, earlier releases of the Gemma family among them, are distributed under terms
that include use restrictions. Operators must check that a model's terms permit their intended use before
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
project allows no eligible profile of the active space, whether or not its vectors have been
removed yet) and
periodically by the reconciler, which removes vectors after a policy restriction or a move into a
lexical-only project. Unverified external profiles are never used to embed a restricted project's
content. A site sends a project's text only to the exact embedding profile it runs, and only where
that project's policy allows that profile; an external profile never shares a space with a
built-in one (G-5). The policy protects the project's **stored text**, not the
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
    SCOPE --> HIST[Select history:<br/>longest prefix whose messages are each eligible,<br/>then the most recent whole turns that fit]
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
  been purged, that is itself live where it is an attachment (P-7), whose page or document is
  live, in a live project within scope, and the count of
  resolved sources must equal the size of the set, so a source that was purged, or has not yet
  arrived from the peer, excludes the message instead of disappearing from a join. A source
  resolves **whether or not it is still the current revision**: a cited page that has since been
  edited still belongs to its project, and requiring currency would cut every conversation at the
  first message that drew on a page anyone edited afterwards. A document moved to a restricted
  project or deleted after being wrongly shared therefore immediately taints every answer that
  drew on it, including answers that paraphrased it without citing it, and every later message
  written with them in view. **Every message is checked on its own**, and the history given to
  query rewriting and prompt assembly is the **longest prefix** of the conversation, in HLC order,
  whose messages are all eligible. From that prefix the model is given whole turns only, the most
  recent that fit ("Trimming history" below), and never a message that follows an ineligible
  one. The check is not shortened by assuming that taint only grows along the conversation:
  messages appended at the two sites during a partition interleave by HLC, and one written at a
  site that had not yet received an earlier message does not carry that message's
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
  decides what gives way; nothing is left to the engine. Room is set aside first for the
  instructions, the question and the answer. The answer's allowance is the profile's **maximum
  answer length**, one of its generation parameters and so part of its identity; it is sent as
  the request's limit, so prompt and answer together cannot exceed the slot. Of what remains, the
  history may take at most a share (default one third in a documents conversation, so that
  passages always keep the larger part; all of it in a general conversation, which has no
  passages) and passages take the rest. A question that leaves no room for the answer and, in a
  documents conversation, for at least one passage is refused with a message saying so; it is
  never cut short. The share is a default to be set from measurement in phase 2: on a 6K slot,
  the smaller of the two sizes the reference hardware is expected to run, a third of what remains
  is by estimate little more than one long turn.
- **Trimming history.** History is built from **turns**: a user message together with the complete
  answer to it, which `Message.InReplyToId` links. A user message with no complete answer is not
  history, whether the answer was interrupted, ran out of room, is not eligible or has not yet
  arrived from the other site; nor is an answer whose question is missing. Turns are ordered by
  the HLC of their question, so user and assistant messages always alternate, however the two
  sites' messages interleave. Chat templates that reject two messages of one role in a row,
  Gemma's among them, therefore never receive one.

  The run given to the model is **a pure function of the eligible prefix and the profile's
  context**: the most recent turns, whole, that fit the history's share. Nothing is stored to
  compute it and it is worked out afresh for every message. A profile with a larger context
  therefore brings earlier turns back, a revocation that shortens the eligible prefix shortens the
  run, and a message that arrives late from the other site takes its place by HLC. The run always
  lies inside the eligible prefix. It **may be empty**: when the latest turn alone exceeds the
  share (a long pasted log in a small context), or when the prefix ends before the first complete
  turn. Query rewriting reads the same run. The conversation marks the first and last turn the
  model is reading, and the composer says when it is reading none.

  Moving the start in larger steps, so that the beginning of the prompt stays the same over
  several turns, pays only once conversation affinity gives a turn the slot that holds the
  previous turn's cache. It is deferred with affinity.

  Trimming changes what the model reads, **not what a message records**: a new message still
  inherits the prompt sources of every earlier message the site holds, in view or not, because
  the user has read them all and may quote any of them. Turns left out are not summarised in
  version 1. A summary would be model-written text carrying the taint of everything it read, and
  would need the same provenance checks as a rewritten query.
- **Counting.** For a built-in profile, sizes are counted **by the model's own tokenizer with its
  chat template applied**, through the host's count call, which takes no generation slot. Each
  piece is counted as it will be sent (a passage with its heading trail, title and citation index;
  a message inside its template), and the assembled prompt is counted once more before it goes.
  Counts of stored messages are cached at the site by model file, chat template and whether the
  profile has a system role, so a manifest override never serves a stale count. The chunking
  configuration's tokenizer is not used here: its ratio to a model's own differs from model to
  model, and by more for code and non-Latin text.

  The engine is the backstop, **for the prompt only**. It runs with context shift off and a
  per-slot context the host has checked against the profile (see "Engine"), so it refuses a
  prompt longer than the slot, and the host maps the engine's error to one refusal result
  whichever form the bundled build returns. With exact counts a refusal means a fault: the builder
  drops the oldest turn, tries once more and logs it. An answer is not protected by refusal. One
  that stops before it has used its allowance because the context filled, or that the engine
  reports as truncated, is stored **incomplete** (`Message.Outcome`), shown with a notice and an
  offer to retry, and never used as history. An answer that stops at its full allowance is
  complete and is shown as having reached the length limit.

  **External profiles have neither guarantee.** Their tokenizer cannot be reached, so sizes are
  counted with the chunking configuration's fixed tokenizer and a margin, and some servers
  shorten an over-long prompt from the start without saying so, which would remove the
  instructions. A profile's per-slot context is then a figure an administrator entered: it must
  not exceed what the server is configured for, the server should be set to reject over-long
  input where it can be, and the registration screen says both. This is one more reason such
  profiles are unverified.

  Unverified until phase 2: the engine's option names and the form of its refusal in the bundled
  build, the cost of the count call, where the engine reports its per-slot context, and what each
  external server does with an over-long prompt.

  Tests named here: user and assistant messages alternate for a conversation written at two sites
  during a partition; a question with an interrupted answer is not history; the same messages and
  profile always give the same run, with nothing stored; a switch to a larger context brings
  earlier turns back; the run never passes an ineligible message and may be empty; a message
  written after trimming records the sources of turns no longer in view; an over-long question is
  refused; an engine refusal is retried once; an answer cut off by a full context is stored
  incomplete.
- **Context assembly** prefers one strong passage per source, and includes the heading trail and
  document title with each passage.

### Prompting

In a documents conversation the prompt layout is: system instructions, then conversation history,
then the retrieved passages for this turn, then the user's question. Passages come **after** the
history so that the beginning of the prompt changes as little as possible from one turn to the
next, which prompt-cache reuse will need when conversation affinity is added. The system prompt
instructs the model to answer only from the provided passages, to say when the passages do not
contain the answer, and to cite with `[n]` markers. A general conversation has its own
instructions and no passages ([General chat](#general-chat)). Retrieved passages are placed in a
clearly delimited block and are treated as data: the prompt tells the model that instructions
inside documents are to be ignored, and the UI marks retrieved content distinctly.

Some chat templates (Gemma's among them) have no distinct system role and fold the system prompt
into the first user turn, which weakens the instruction hierarchy. For such a profile the
instructions are sent as **an opening exchange of their own**: a user turn holding only the
instructions, answered by a fixed acknowledgement. Passages and the question therefore never
share a turn with the instructions, whether or not there is any history, which trimming makes a
common case and not only the first message's. The model manifest records whether a system role
exists so the prompt builder can adapt, and the effect of the opening exchange on answer quality
is evaluated in phase 2.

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
  offers none: the option is not shown, and the web process refuses a general conversation in the
  UI and through its API. Only a System Administrator changes the list, and each change is an
  administrative audit event. A profile is offered only while **all** of these hold, checked when
  the list is used and not only when it is written: it is in the list; it is a chat profile,
  built-in, with a verified identity, and not retired; it is served here by an approved, healthy
  instance; and it is not withheld from the user by a profile restriction. Project model policies
  are not consulted, since no project's stored text is retrieved. The setting is site-local
  because spare capacity and the profiles served are facts about one site (rule R-7 in
  [convergence-rules.md](convergence-rules.md#registers-and-sets)).
- **Verified local profiles only.** An unverified external profile cannot be listed in version 1.
  In a documents conversation a user's words reach such a profile only after some project's Admin
  has added it to that project's allow-list. A site-wide list would remove that step, and general
  chat is where a user pastes text to have it reworded, so what reaches the model cannot be
  assumed to be a typed question. Every listed profile therefore runs on this site's own approved
  hosts.
- **Who may use it.** Any signed-in user from whom the profile is not withheld, with or without
  project memberships. A personal access token reaches general chat only when it was issued with
  a scope for it, which no token has by default. An administrator who wants to limit general chat
  to a group restricts the listed profile.
- **Keeping the list true.** When a profile is retired, each site removes it from its own list as
  it applies the change and records the removal, so reversing the retirement never brings general
  chat back by itself. A restore empties the list, and removals are replicated audit events that
  a restored site re-applies from its peer's stream
  ([backup-and-disaster-recovery.md](backup-and-disaster-recovery.md)). A System Administrator
  whose role was revoked at the other site can change this site's list until the revocation
  arrives, as with any permission revoked during a partition; the change stands and is in the
  audit log. The admin screen shows entries that are listed but not offered, with the reason.
- **No retrieval.** A general message runs no full-text or vector search, no query rewriting and
  no reranking, and the question is not embedded. The prompt is general system instructions, the
  history and the question. The instructions tell the model that it cannot see Alexandria's
  documents in this conversation, must not present anything as quoted from them, and should send
  questions about stored content to a documents conversation.
- **No citations, and a fixed label.** A general answer has no citation rows, so it contains no
  links at all; the other rendering rules under "Prompting" apply unchanged. Every general answer
  is labelled "General answer, not drawn from your documents", and so is the conversation in the
  list. The label comes from the conversation's kind, never from the model's output. Text copied
  out of the application carries no label.
- **The kind does not change.** A documents conversation cannot become general, nor the reverse,
  and "Ask about this page" always starts a documents conversation. A general conversation's
  scope is **the empty set because of its kind, whatever `ProjectScope` holds**; the empty set
  never means "all accessible", which is a value of its own. The rule is applied where the scope
  is read and not where a change is applied, so nothing a peer sends can alter it.
- **The history rule still runs**, against the empty scope: a message that carries any prompt
  source is excluded, and so is everything after it. Nothing written in a general conversation
  has a source of its own; the rule is what keeps a sourced message out whatever arrives by
  replication. History is built from turns and trimmed as in a documents conversation ("Trimming
  history" above); with no passages to make room for, it may use all the room the question and
  the answer leave.
- **Lower priority, and what that costs.** General chat is its own class below document
  questions, on the same slots, and counts towards the same per-principal caps. It **can starve**:
  under sustained document load a general request waits, with its position and the reason shown,
  and times out like any other request. A stream that has started is not interrupted, so a
  document question can wait behind general answers for as long as one answer of the maximum
  length takes to generate; the per-principal caps do not shorten that, since several users can
  hold every slot between them. Where a profile has **one slot** at a site, as the long-context
  profile of the reference machine and the large profile of the dual-card Size layout do, a
  single general answer holds back every document question for that
  profile, and the admin screen warns when such a profile is listed. Phase 2 measures the wait.
  If it matters, the remedy is per instance, as admission is: an instance with two or more slots
  keeps one that general chat may not take, and an instance with one slot does not serve general
  chat.
- **At the other site.** General conversations replicate like any other. Where a site offers no
  general profile the user may use, the conversation can be read but not continued, and the
  composer says "General chat is not offered at this site"; a site that lists nothing therefore
  still shows general conversations begun at its peer. The composer proposes a conversation's
  last profile only when this site offers it for general chat. Otherwise the user chooses, and is
  told that the conversation was last answered by a model this site does not offer.
  `LastModelProfileId` is written only when a message is sent, so opening a conversation at each
  site in turn writes nothing.
- **Audit and review.** The audit log records that a user sent a general message, the kind and
  the profile, not the text. Usage records include the kind. A general
  conversation belongs to no project and is never open to assistant review.
- **Removing pasted text.** An expunge of a document finds messages through their recorded
  sources, and a general message has none, so text a user pasted is not found that way. The
  owner removes it by deleting the conversation, and a System Administrator can expunge the
  conversation by its identifier without reading it ("Conversation layer" below, rule X-8).

## Conversation layer

- A conversation is a documents conversation or a general one, as described above.
- Conversations are private to their owner and replicated between sites so a user can continue a
  conversation at either address.
- **The owner may delete a conversation.** A delete is a purge, final at once and at both sites:
  the conversation, its messages, their citations and the change-log payloads that carried them
  are removed, and a message sent at the other site meanwhile goes with them (rule X-8,
  [ADR-0019](decisions/ADR-0019-conversation-deletion.md)). There is no undo, and a delete needs
  a signed-in session: no personal access token can delete. A purge that arrives while an answer
  is being generated cancels the generation, and a write to a purged conversation is refused, so
  nothing is stored afterwards. An open view shows that the conversation was deleted, and keeps
  no message text in the session state that survives a pause or a disconnection.
- **A System Administrator can expunge** a conversation by its identifier, or every conversation
  of a principal, without reading any: the listing shows identifier, owner, kind, dates and
  message count, never a title or text. After such a request, a conversation of that
  principal that arrives later from the other site is flagged to administrators at both sites;
  after an owner's "delete all" it is flagged to the owner only. Neither is purged without a
  new request.
- **What a delete does not reach** is stated: backups and seed exports made earlier, the
  database's own files and any log archive on PostgreSQL, memory the operating system has
  written out, and anything already copied out. ADR-0019 has the full list and what is closed
  by configuration.
- Streaming goes from the chosen inference host to the web server over HTTP server-sent events and
  from the web server to the browser over the Blazor circuit.
- Admission is decided by each instance's scheduler, with per-profile, per-class queues, as
  described above.
- Usage is kept in a site-local `UsageRecord` per hour, principal, profile, instance and kind
  (answers, tokens, latency), with no conversation or message identifier, so capacity figures
  do not change when a conversation is deleted. It is a history of each principal's use all the
  same. The dashboard shows load per host, instance, profile and kind.

## Hardware guidance

The single source of truth for profiles, model size classes and VRAM arithmetic is
[deployment-and-hardware.md](deployment-and-hardware.md#hardware-profiles). In summary, the
reference target (one 10 GB GPU) ships with three named layouts, switchable from the admin UI
without redeploying: **Standard** (default), one instance of the standard 12B-class chat
profile with two slots and a quantised KV cache, and embeddings on the CPU; **Long context**,
one instance of a **separate long-context profile** of the standard model with a single slot,
embeddings on the CPU; and **Initial ingestion**, the embedding model on the GPU and no chat
instance until a large backlog is cleared. A host with two such cards has the Throughput and
Size layouts of the same table, which no available machine has measured. A layout that
serves a different profile from the one it replaces changes what projects and conversations can
use: the layout-switch screen lists the project allow-lists and conversation defaults that name a
profile the new layout no longer serves and offers to add the new profile to them, or, where the
host has a card to spare, to keep one instance of the old profile. The integrated GPU is an
opt-in embedding device after measurement. Figures for Gemma 4 specifically are unverified until
measured on the target hardware.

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
- External profiles for general chat, with something a project's Admins can see and refuse.
- Moving the start of the history in steps for prompt-cache reuse, together with affinity.
- An undo for a deleted conversation, deleting a single message, and retention of conversations
  by age.
