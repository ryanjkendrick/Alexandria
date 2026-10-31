# ADR-0005: llama.cpp as the built-in inference engine behind an OpenAI-compatible abstraction

**Status:** Accepted
**Date:** 2026-10-29

## Context

The assistant must run on local hardware ranging from CPU-only machines to multi-GPU servers, with
Gemma 4 as a suggested default and support for user-supplied models. Dependencies must be
permissively licensed and work offline. The project prefers .NET.

## Options considered

1. **In-process .NET binding to llama.cpp** (LLamaSharp, MIT). Fully managed API surface, but a
   native crash or GPU memory exhaustion takes down the host process, and the GPU must be in the
   same machine as the web application.
2. **ONNX Runtime GenAI** (MIT). Good Windows and NVIDIA story and a Microsoft-maintained .NET API,
   but model availability in its format is narrower, multi-GPU splitting of one model is limited,
   and the community model ecosystem is GGUF-centric.
3. **vLLM or text-generation-inference.** High throughput on server GPUs, but Python stacks with
   large dependency trees, weaker consumer-GPU and CPU support, and awkward to bundle offline.
4. **Ollama.** Convenient wrapper around llama.cpp with its own model registry; MIT. It adds a Go
   binary and a registry format, and its model download workflow assumes internet access.
5. **llama.cpp `llama-server`** supervised by a small .NET service, accessed through its
   OpenAI-compatible API. MIT, GGUF models, CPU/CUDA/Vulkan/Metal/ROCm, multi-GPU tensor split,
   continuous batching, prompt caching, embeddings and reranking endpoints.

## Decision

Option 5 as the built-in engine, with the inference host exposing an OpenAI-compatible contract so
that options 3 and 4 (or any other compatible server) can be used instead by configuration.
`Alexandria.Inference` manages model files, process lifecycle, GPU assignment and health in .NET.

## Consequences

- The offline bundle must include `llama-server` binaries per platform and backend, built from a
  pinned commit; the bundle pipeline owns that build.
- Bring-your-own-model means dropping a GGUF file and a small manifest in the models directory, or
  pointing at an external endpoint.
- Alexandria never calls the engine directly from the web process; all inference goes through an
  inference host, which keeps the GPU dependency isolated and optional. A site may run any number
  of hosts ([ADR-0013](ADR-0013-inference-pool.md)).
- Model licences are the operator's responsibility and are separate from Alexandria's MIT licence.
- Features that depend on engine specifics (reranking endpoint, KV-cache quantisation) are
  feature-detected and degrade gracefully on other engines.
