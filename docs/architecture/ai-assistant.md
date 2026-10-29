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
        SUP --> L1["llama-server: chat model<br/>GPU 0 + GPU 1 (tensor split)"]
        SUP --> L2["llama-server: embedding model<br/>GPU 1 or CPU"]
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
  "contextLength": 32768,
  "chatTemplate": "auto",
  "recommended": { "minVramGb": 18, "cpuOnly": false },
  "defaults": { "temperature": 0.2, "topP": 0.9 },
  "licence": "See accompanying model licence file"
}
```

Dropping a folder with a GGUF and a manifest into the directory (or importing it through the admin
UI) registers the model. The manifest is deliberately small; missing values fall back to what the
GGUF metadata reports. Chat templates come from the GGUF metadata by default, with an override for
models that lack one.

External engines are registered the same way with `"backend": "openai-compatible"` and an endpoint
URL, which covers Ollama, vLLM, LM Studio, text-generation-inference and hosted gateways inside the
network.

Model files are not part of this repository and are governed by their own licences, which are
separate from the MIT licence of Alexandria. Operators should check that a model's terms permit
their intended use before deploying it.

### Model profiles

A `ModelProfile` (replicated) names a model and its generation parameters; a site-local override
says which registry entry and GPUs satisfy that profile at that site. This lets two sites with
different hardware serve the same profile with differently sized quantisations.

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

- **Scope** is enforced as a SQL predicate (`Chunk.ProjectId IN (...)`) for full-text search and as
  a pre-filter on the candidate set for vector search, so neither path can return out-of-scope
  chunks. "Ask about this page" conversations narrow the scope to one page or document.
- **Hybrid search** matters because documentation queries are often exact (error codes, part
  numbers, acronyms) where lexical search wins, and often paraphrased where vectors win. Reciprocal
  rank fusion combines the two without tuning.
- **Vector search** is an in-process index over the `Embedding` rows for the configured model:
  exact cosine similarity using `System.Numerics.Tensors` for corpora up to a few million chunks,
  with an HNSW index available when a corpus grows beyond that, and `pgvector` as an alternative on
  PostgreSQL. See [ADR-0009](decisions/ADR-0009-hybrid-search.md).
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
which is another reason the assistant has no tools in version 1.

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

## Hardware guidance for the default model

| Hardware profile | Chat model size class | Embedding model | Expected interactive performance |
|------------------|----------------------|-----------------|----------------------------------|
| CPU only, 16 GB RAM | 1B to 4B, 4-bit | Small (100M to 300M) | Usable for short answers; slow on long contexts |
| One consumer GPU, 8 to 12 GB | 4B to 12B, 4-bit | Small or medium | Good |
| Two consumer GPUs, 2 x 10 GB (reference target) | 12B at 8-bit, or roughly 25B to 30B at 4-bit with tensor split | Medium (300M to 600M) on the second GPU | Good; several concurrent users |
| Workstation GPU, 24 GB or more | 30B at 4-bit or larger | Medium | Very good |
| Apple Silicon, 32 GB unified or more | 12B to 30B at 4-bit via Metal | Medium | Good |

Suggested embedding models with permissive licences include nomic-embed-text (Apache 2.0) and
bge-m3 (MIT). Suggested chat alternatives to Gemma 4 with permissive licences include the Qwen,
Mistral and Phi families. The registry does not restrict which model is used; this table is
guidance only. See [deployment-and-hardware.md](deployment-and-hardware.md) for full profiles.

## Future extensions (designed for, not built in version 1)

- Tool use (search tool, page creation) behind a per-project feature flag with an approval step.
- Reranking and query decomposition for multi-hop questions.
- Per-project assistant instructions ("project persona").
- OCR for scanned documents feeding the same chunk pipeline.
- Speech input through a locally hosted speech-to-text model.
