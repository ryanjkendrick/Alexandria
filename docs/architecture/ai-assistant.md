# AI Assistant and Model Hosting

The assistant answers questions using the documents a user is allowed to read. It is built from
three parts: the **inference pool** of hosts that run models, the **retrieval pipeline** that finds
relevant passages, and the **conversation layer** that the UI talks to.

## Design principles

1. **Local by default.** Models run on hardware inside the network. Nothing leaves it.
2. **Model-agnostic.** Gemma 4 is the suggested default, but the system only assumes an
   OpenAI-compatible chat and embeddings API. Any model in GGUF format runs on the built-in engine;
   any external OpenAI-compatible server can be used instead.
3. **Grounded and cited.** Answers are generated from retrieved passages and every answer lists
   its sources. The assistant is retrieval-only in version 1; it has no tools that act on the
   system.
4. **Permission-bounded before generation.** Retrieval is filtered by the user's accessible
   projects. The model never sees content the user cannot open.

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
    ROUTER -- "OpenAI-compatible HTTP" --> H1
    ROUTER -- "OpenAI-compatible HTTP" --> H2
    ROUTER -- "OpenAI-compatible HTTP" --> H3
    subgraph "Host 1: two consumer GPUs"
        H1[Inference host] --> A1["chat-12b"]
        H1 --> A2["embed-base"]
    end
    subgraph "Host 2: two consumer GPUs"
        H2[Inference host] --> B1["chat-12b"]
        H2 --> B2["rerank-small"]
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
| `/v1/chat/completions`, `/v1/embeddings`, `/v1/rerank`, `/v1/models` | OpenAI-compatible facade, proxied to the right engine instance. Used by the web process and usable by other internal tools. |
| `/admin/models`, `/admin/instances`, `/admin/health` | Model registry, load/unload, GPU assignment, live stats. Used by the admin UI and CLI. Authenticated with mutual TLS or a per-site key. |

A host runs any number of **instances**. An instance is one loaded model pinned to a device list
(one GPU, several GPUs with tensor split, the integrated GPU, or the CPU). A host may run several
instances of the **same** profile on different devices, and instances of different profiles side
by side. A host **registers** with its site's web process at start-up (address, hardware profile,
and for each instance its profile, file hash, embedding space, devices and slot count) and sends a
heartbeat every few seconds carrying free slots, queue depth and memory use per instance. A host
that misses heartbeats is marked unhealthy and receives no new requests until it recovers.
Registration uses the same mutual TLS or key as the facade.

### Routing

Routing works at the level of instances; hosts are just where instances live.

1. A message names a **profile** (chosen by the user, or the conversation's default).
2. The router lists healthy instances that serve that profile, across all hosts. If there are
   none, the message is refused with a clear "profile unavailable" and the profiles that are
   available.
3. It prefers the instance that served the previous turn of the same conversation, because the
   llama.cpp prompt cache is per instance and reusing it avoids re-processing the conversation
   prefix; if that instance has no free slot it falls back to the instance with the most free
   slots.
4. The stream is pinned to the chosen instance until it completes. An instance or host failure
   mid-stream is surfaced to the user as an interrupted answer that can be retried; it is not
   silently resumed elsewhere because the partial output cannot be continued exactly.
5. Embedding and reranking requests from ingestion use the same router with the lowest priority.

### Admission control

Capacity for a profile is the sum of free slots across the healthy instances serving it (each
instance's `--parallel` setting). Requests beyond capacity queue **per profile**, with a visible
position and a timeout, so a busy small model never blocks the large one. Ingestion embedding runs
below interactive requests in the queue.

### Engine

The built-in engine is **llama.cpp** (`llama-server`), chosen because it is MIT-licensed, runs GGUF
models on CPU, NVIDIA CUDA, Vulkan, Apple Metal and AMD ROCm, supports splitting one model across
several GPUs, and already speaks the OpenAI-compatible protocol with continuous batching, prompt
caching and streaming. Alexandria ships prebuilt `llama-server` binaries per platform in the
offline bundle. See [ADR-0005](decisions/ADR-0005-inference-engine.md).

The supervisor starts one `llama-server` process per **instance** with parameters derived from
the model manifest, the instance's device list and the hardware profile (`--device`,
`--n-gpu-layers`, `--tensor-split`, `--ctx-size`, `--parallel`, `--threads`, `--flash-attn`,
`--cache-type-k/v`). It monitors health, restarts on crash with back-off, and reports memory use.

Alexandria ships llama.cpp's **dynamic-backend build**: one `llama-server` binary that loads the
CUDA, Vulkan, Metal and CPU backends at runtime and exposes every device by name (`CUDA0`,
`CUDA1`, `Vulkan0`, `CPU`). One host can therefore run instances on different kinds of device at
once, for example two chat instances on two discrete GPUs and an embedding instance on the
integrated GPU through Vulkan, each pinned with its own `--device` list. CPU-only instances take a
thread cap so that a long re-embedding does not starve the web process on an all-in-one machine.

### Embedding placement

The embedding profile is small and its workload is steady batches, so it can be placed wherever
spare capacity exists. All placements produce the same embedding space when the model file and
settings are identical; only speed differs.

| Device | Throughput (300M to 600M model, 500-token chunks, rough) | When to use |
|--------|-----------------------------------------------------------|-------------|
| Discrete GPU | Hundreds of chunks per second | Initial ingestion of a large corpus, model changes |
| Integrated GPU (Vulkan) | Low tens of chunks per second, in the same range as the CPU; shares system memory | Keeps every discrete GPU free for chat on the reference hardware; isolates embedding from the web process's CPU time. Measure before relying on it |
| CPU | One to a few chunks per second, thread-capped | Machines without a GPU; small corpora; fallback when GPUs are fully committed to chat |
| NPU | Expected between CPU and discrete GPU at low power | **Planned, not in version 1.** llama.cpp has no dependable NPU path, so this would be a second instance kind running an ONNX export of the embedding model through ONNX Runtime (MIT) with the vendor's execution provider. Because the ONNX artefact is a different file producing slightly different numbers, it is a different embedding space unless an operator records a **validated equivalence** (a measured agreement above a threshold on a sample corpus, audited). Vendor execution provider libraries carry their own licences and drivers and are checked against the dependency policy before any is bundled. The reference hardware has no NPU. |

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

External engines are registered the same way with `"backend": "openai-compatible"` and an endpoint
URL, which covers Ollama, vLLM, LM Studio, text-generation-inference and hosted gateways inside the
network.

Model files are not part of this repository and are governed by their own licences, which are
separate from the MIT licence of Alexandria and **outside the project's dependency licence
policy** (see [third-party-dependencies.md](third-party-dependencies.md#model-licences)). Some
widely used models, including the Gemma family, are distributed under terms that include use
restrictions. Operators must check that a model's terms permit their intended use before
deploying it; the admin UI shows the licence file shipped with each registered model.

Model loading is not instant: a 16 GB GGUF takes tens of seconds from SSD and minutes from HDD.
The inference host reports `Loading` with progress, the chat UI shows "assistant starting" rather
than failing, and crash restarts use exponential back-off with the same status surfaced. Switching
profiles unloads and loads models explicitly from the admin UI; it is not done automatically per
request.

### Model profiles and embedding spaces

A `ModelProfile` (replicated) is **one exact model identity**: the model file hash, its role
(chat, embedding, rerank) and its generation parameters, under a display name such as
"Standard (12B)" or "Large (32B)". A host either serves a profile or it does not; the same
profile is never served at a different quantisation on another host, because answers would then
depend on which host took the request. A smaller or larger variant is its own profile. Which
hosts serve which profiles is site-local state learned from registration, so two sites with
different hardware can offer different sets of profiles under the same replicated definitions.

Embedding profiles are stricter still, because vectors from different models are not comparable
even when their dimensionality matches. Every embedding is keyed by an **embedding space**: an
immutable identity derived from the model file hash and the pooling, normalisation and truncation
settings. Every host serving an embedding profile must report the same space at registration, or
its registration for that profile is rejected. Changing the model file or its settings creates a
new space, triggers re-embedding into it, and retires the old space only when the new one is
complete. Replicated vectors are usable at a peer only if the peer serves the same space.

### Choosing a model

The chat composer shows the profiles the user may use at this site: those currently served by at
least one healthy host, filtered by the project's allow-list (a project Admin can restrict a
project to certain profiles and set its default) and by any role or group restriction a System
Administrator has placed on a profile (for example, the large model only for one group). The site
has a default profile; a conversation remembers the last profile used; and each message records
the profile that answered it, since a conversation may switch models part way through. "Ask
about this page" uses the same selection.

## Retrieval pipeline

```mermaid
flowchart TB
    Q[User message] --> SCOPE[Resolve scope:<br/>conversation projects ∩ accessible projects]
    SCOPE --> REWRITE[Optional query rewrite<br/>using conversation history]
    REWRITE --> FTS[Full-text search<br/>filtered by project ids]
    REWRITE --> VEC[Vector search<br/>filtered by project ids]
    FTS --> RRF[Reciprocal rank fusion]
    VEC --> RRF
    RRF --> RERANK[Optional cross-encoder rerank]
    RERANK --> CTX[Assemble context within token budget<br/>dedupe by source, add citation ids]
    CTX --> GEN[Chat completion, streamed]
    GEN --> OUT[Answer with citations]
```

- **Scope** is enforced by the current, live-source predicate
  ([data-model.md](data-model.md#search-eligibility)), resolved through the source entity at query
  time, for full-text search and as a pre-filter on the candidate set for vector search, so
  neither path can return out-of-scope, deleted or superseded chunks even when an index lags.
  "Ask about this page" conversations narrow the scope to one page or document.
- **History** is filtered the same way on every turn: messages whose recorded retrieval scope
  includes a project the user can no longer access are left out of query rewriting and prompt
  assembly. The model therefore never receives content from a revoked project, directly or via
  history; the user's own past messages remain visible to them as a retained record.
- **Hybrid search** matters because documentation queries are often exact (error codes, part
  numbers, acronyms) where lexical search wins, and often paraphrased where vectors win. Reciprocal
  rank fusion combines the two without tuning.
- **Vector search** is an in-process index over the `Embedding` rows for the configured model:
  exact cosine similarity using `System.Numerics.Tensors` for corpora up to a few million chunks,
  with an HNSW index available when latency matters at that scale, and `pgvector` on PostgreSQL
  when the corpus no longer fits in memory. The index is owned by the serving process, loaded
  from a snapshot at start-up (about a minute per million chunks) and then kept current by
  consuming the durable `IndexChange` feed, so ingestion in the worker and restarts of the web
  process need no manual rebuild ([data-model.md](data-model.md#index-ownership)). Until it is
  loaded, retrieval runs full-text only and the dashboard shows the index as warming. Full-text
  search never depends on the inference host, so a portal without the assistant is still fully
  searchable. See [ADR-0009](decisions/ADR-0009-hybrid-search.md).
- **Reranking** with a small cross-encoder is optional and off by default because it costs GPU
  time; it is worthwhile on large corpora.
- **Context assembly** respects the model's context length, reserves room for the answer and the
  conversation history, prefers one strong passage per source, and includes the heading trail and
  document title with each passage.

### Prompting

The system prompt instructs the model to answer only from the provided passages, to say when the
passages do not contain the answer, and to cite with `[n]` markers. Retrieved passages are placed
in a clearly delimited block and are treated as data: the prompt tells the model that instructions
inside documents are to be ignored, and the UI marks retrieved content distinctly. This is the primary
safeguard against instruction injection via uploaded documents; it is a mitigation, not a guarantee,
which is another reason the assistant has no tools in version 1. Note that some chat templates
(Gemma's among them) have no distinct system role and fold the system prompt into the first user
turn, which weakens the instruction hierarchy; the model manifest records whether a system role
exists so the prompt builder can adapt.

### Citations

Each `[n]` maps to a `Citation` row (chunk id and score). The UI renders citations as links to the
page or document, opening the viewer at the cited location. Citation lists are persisted with the
message so that past conversations remain verifiable.

## Conversation layer

- Conversations are private to their owner and replicated between sites so a user can continue a
  conversation at either address.
- Streaming goes from the chosen inference host to the web server over HTTP server-sent events and
  from the web server to the browser over the Blazor circuit.
- Admission control is per profile across the pool, as described above.
- Usage (tokens, latency, profile, host) is recorded per message for capacity planning; the
  dashboard shows load per host and per profile.

## Hardware guidance

The single source of truth for profiles, model size classes and VRAM arithmetic is
[deployment-and-hardware.md](deployment-and-hardware.md#hardware-profiles). In summary, the
reference target (two 10 GB GPUs plus an integrated GPU) ships with two named layouts, switchable
from the admin UI without redeploying: **Throughput**, two instances of the standard 12B-class
chat profile, one per discrete GPU, with embeddings on the integrated GPU; and **Size**, one
instance of a larger profile (or the standard profile with far more context) split across both
discrete GPUs, with embeddings on the integrated GPU. Embeddings can be moved to the CPU in either
layout. Figures for Gemma 4 specifically are unverified until measured on the target hardware.

Suggested models and their licences are listed in
[third-party-dependencies.md](third-party-dependencies.md#model-licences). The registry does not
restrict which model is used.

## Future extensions (designed for, not built in version 1)

- Tool use (search tool, page creation) behind a per-project feature flag with an approval step.
- Reranking and query decomposition for multi-hop questions.
- Per-project assistant instructions ("project persona").
- OCR for scanned documents feeding the same chunk pipeline.
- Embedding on NPUs through an ONNX Runtime instance kind with validated embedding-space
  equivalence (see "Embedding placement").
- Speech input through a locally hosted speech-to-text model.
