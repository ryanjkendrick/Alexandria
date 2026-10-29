# AI Assistant and Model Hosting

The assistant answers questions using the documents a user is allowed to read. It is built from
three parts: the **Inference Host** that runs models, the **retrieval pipeline** that finds relevant
passages, and the **conversation layer** that the UI talks to.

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

## Inference Host (`Alexandria.Inference`)

A separate .NET process. It owns the GPUs and exposes two APIs on the internal network:

| API | Purpose |
|-----|---------|
| `/v1/chat/completions`, `/v1/embeddings`, `/v1/models` | OpenAI-compatible facade, proxied to the right engine instance. Used by the web application and usable by other internal tools. |
| `/admin/models`, `/admin/instances`, `/admin/health` | Model registry, load/unload, GPU assignment, live stats. Used by the admin UI and CLI. Authenticated with a shared key or mTLS. |

```mermaid
flowchart LR
    WEB[Alexandria.Web] -- "OpenAI-compatible HTTP" --> FAC[Facade and router]
    subgraph "Alexandria.Inference"
        FAC --> REG[Model registry]
        FAC --> SUP[Instance supervisor]
        SUP --> L1["llama-server: chat model<br/>GPU 0 (or both GPUs with tensor split)"]
        SUP --> L2["llama-server: embedding model<br/>GPU 1 (or CPU)"]
        SUP -. optional .-> EXT[External OpenAI-compatible endpoint]
    end
```

### Engine

The built-in engine is **llama.cpp** (`llama-server`), chosen because it is MIT-licensed, runs GGUF
models on CPU, NVIDIA CUDA, Vulkan, Apple Metal and AMD ROCm, supports splitting one model across
several GPUs, and already speaks the OpenAI-compatible protocol with continuous batching, prompt
caching and streaming. Alexandria ships prebuilt `llama-server` binaries per platform in the
offline bundle. See [ADR-0005](decisions/ADR-0005-inference-engine.md).

The supervisor starts one `llama-server` process per loaded model with parameters derived from the
model manifest and the hardware profile (`--n-gpu-layers`, `--tensor-split`, `--ctx-size`,
`--parallel`, `--flash-attn`, `--cache-type-k/v`). It monitors health, restarts on crash with
back-off, and reports VRAM use. Instances can be pinned to specific GPUs so that chat and
embedding models do not compete.

### Model registry and "bring your own model"

Models live in a directory (`<data-root>/models/<name>/`) with the GGUF file(s) and a `model.json`
manifest:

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

A `ModelProfile` (replicated) names a model and its generation parameters; a site-local override
says which registry entry and GPUs satisfy that profile at that site. This lets two sites with
different hardware serve the same **chat** profile with differently sized quantisations.

Embedding profiles are stricter, because vectors from different models are not comparable even
when their dimensionality matches. Every embedding is keyed by an **embedding space**: an
immutable identity derived from the model file hash and the pooling, normalisation and truncation
settings. A site-local assignment maps an embedding profile to the space it currently serves;
changing the model file or its settings creates a new space, triggers re-embedding into it, and
retires the old space only when the new one is complete. Replicated vectors are usable at a peer
only if the peer serves the same space.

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
- Streaming goes from the inference host to the web server over HTTP server-sent events and from
  the web server to the browser over the Blazor circuit.
- Admission control: each site has a concurrency limit derived from the engine's `--parallel`
  setting; additional requests queue with a visible position and a timeout. Long-running ingestion
  embedding jobs run at lower priority than interactive chat.
- Usage (tokens, latency) is recorded per message for capacity planning.

## Hardware guidance

The single source of truth for profiles, model size classes and VRAM arithmetic is
[deployment-and-hardware.md](deployment-and-hardware.md#hardware-profiles). In summary: the
reference target (two 10 GB GPUs) defaults to a 12B-class chat model on one GPU with the embedding
model (and optional reranker) on the other; a larger chat model across both GPUs is an opt-in
layout with reduced context and concurrency and the embedding model on CPU. Figures for Gemma 4
specifically are unverified until measured on the target hardware.

Suggested models and their licences are listed in
[third-party-dependencies.md](third-party-dependencies.md#model-licences). The registry does not
restrict which model is used.

## Future extensions (designed for, not built in version 1)

- Tool use (search tool, page creation) behind a per-project feature flag with an approval step.
- Reranking and query decomposition for multi-hop questions.
- Per-project assistant instructions ("project persona").
- OCR for scanned documents feeding the same chunk pipeline.
- Speech input through a locally hosted speech-to-text model.
