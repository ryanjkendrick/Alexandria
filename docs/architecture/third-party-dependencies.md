# Third-Party Dependencies and Licence Policy

## Policy

1. Prefer the .NET base class library, ASP.NET Core and EF Core (all MIT, maintained by Microsoft
   and the .NET Foundation) over any external package.
2. Any other dependency must satisfy all of:
   - a permissive licence with **no field-of-use restrictions** and no copyleft obligations on the
     combined work: MIT, BSD-2/3, Apache 2.0, ISC, PostgreSQL Licence, public domain or equivalent;
   - actively maintained, or small enough to maintain in-tree if abandoned;
   - works fully offline;
   - a clear reason it cannot reasonably be implemented in-tree, **or** a clear reason it should
     not be (security-sensitive parsing and sanitising is the main example).
3. Dependencies are pinned to exact versions. Every addition is reviewed against this list and
   recorded here with its licence. No package manager restore happens at runtime; the build output
   is self-contained. Bundled JavaScript is audited with its full transitive licence set at the
   pinned version. **No prerelease package ships in a release**: a package that has no stable
   version for the current runtime is used at its last stable version until it has one.
4. **Exception class: model weights.** Models are not dependencies of the software and are governed
   by their own licences, which may be more restrictive than this policy (see "Model licences").
   Operators choose models and are responsible for checking the model licence against their use.
5. **Exception class: hardware vendor runtimes.** GPU inference needs the vendor's runtime
   libraries (for CUDA: the CUDA runtime and cuBLAS), which are proprietary but redistributable
   under the vendor's terms, and the vendor's driver, which the operator installs. These are listed
   here explicitly, never linked into Alexandria's own code, loaded only by the engine's backend
   library, and the bundle offers an install-time step for operators who prefer to supply them
   rather than receive them in the bundle. Operators should confirm the vendor's terms fit their
   context. Vulkan and CPU backends need no vendor runtime beyond the driver.

Explicitly avoided: GPL and AGPL libraries (for example iText 7 for PDF, Ghostscript), LGPL and
MPL components that would need linking or distribution arrangements, EPL (weak copyleft) and tools
with proprietary or non-commercial clauses, other than the two exception classes above.

## Runtime dependencies

| Component | Purpose | Licence | Alternative considered |
|-----------|---------|---------|------------------------|
| .NET 11 runtime, ASP.NET Core, Blazor, EF Core, SignalR | Platform | MIT | .NET 10 (same end of support; see [ADR-0017](decisions/ADR-0017-target-dotnet-11.md)) |
| `Microsoft.AspNetCore.Authentication.Negotiate` | Kerberos single sign-on | MIT | Part of ASP.NET Core |
| `System.DirectoryServices.Protocols` | LDAP | MIT | Part of .NET (needs `libldap` on Linux) |
| `Microsoft.Extensions.Hosting.WindowsServices`, `Microsoft.Extensions.Hosting.Systemd` | Service integration | MIT | - |
| `System.Numerics.Tensors` (NuGet package) | SIMD vector similarity | MIT | In-tree `Vector<T>` loops |
| `Npgsql` and `Npgsql.EntityFrameworkCore.PostgreSQL` | PostgreSQL access | PostgreSQL Licence | - |
| PostgreSQL server | Production database | PostgreSQL Licence | SQLite |
| `Microsoft.Data.Sqlite`, `Microsoft.EntityFrameworkCore.Sqlite` (transitively `SQLitePCLRaw`, Apache 2.0; SQLite itself public domain) | Single-node database | MIT | - |
| llama.cpp (`llama-server`, dynamic-backend build) | Model inference | MIT | In-process LLamaSharp (MIT); vLLM (Apache 2.0, Python, heavy) |
| CUDA runtime and cuBLAS libraries (loaded by the llama.cpp CUDA backend) | NVIDIA GPU inference | NVIDIA EULA (proprietary, redistribution of the listed runtime libraries permitted) | **Exception class 5.** Vulkan backend (no vendor runtime) for operators who decline |
| `DocumentFormat.OpenXml` (Open XML SDK) | DOCX, XLSX, PPTX reading | MIT | Hand-written parsing of the ZIP/XML (feasible but large) |
| `PdfPig` | PDF text extraction | Apache 2.0 | PDFsharp (MIT, weaker text extraction); iText (AGPL, excluded) |
| pdf.js (bundled JavaScript) | PDF viewing with text layer, inside the sandboxed content frame | Apache 2.0 | Native browser viewer (kept as an option; often disabled by policy, cannot highlight) |
| `Markdig` | Markdown to HTML (raw HTML and generic attributes disabled) | BSD-2 | In-tree CommonMark parser (possible later) |
| `AngleSharp` | Spec-compliant HTML5 parsing of uploaded HTML and SVG | MIT | In-tree parser (rejected: security-sensitive) |
| `HtmlSanitizer` | Allow-list sanitising of uploaded HTML and SVG | MIT | In-tree sanitiser (rejected: security-sensitive) |
| `ColorCode-Universal` (`ColorCode.Core`) | Server-side syntax highlighting in pages | MIT (the original ColorCode was Ms-PL, which is not accepted; the pinned package is verified at adoption) | In-tree highlighter for a few languages |
| `DiffPlex` | Line and word diffs for history and merge views | Apache 2.0 | In-tree Myers diff |

## Optional and later-phase dependencies (off by default or not yet adopted)

| Component | Purpose | Licence |
|-----------|---------|---------|
| `pgvector` PostgreSQL extension | Disk-resident vector index for corpora that do not fit in memory | PostgreSQL Licence |
| OpenTelemetry .NET exporter | Metrics and traces to an internal collector | Apache 2.0 |
| `Microsoft.AspNetCore.Components.Server.AutoPause` | Pauses the circuit of an inactive browser tab to free server memory; adopted only if phase 1 measurement shows it pays ([ADR-0017](decisions/ADR-0017-target-dotnet-11.md)) | MIT |
| Tesseract (via a thin P/Invoke wrapper) | OCR for scanned documents (planned) | Apache 2.0 |
| Mermaid (bundled JavaScript) | Client-side diagram rendering in pages, inside a sandboxed viewer frame (later phase) | MIT (core). Transitive packages must be audited at the pinned version: DOMPurify is dual-licensed MPL-2.0 OR Apache-2.0 and the **Apache-2.0 election is recorded**; the ELK layout package (EPL) is excluded |
| ONNX Runtime (`Microsoft.ML.OnnxRuntime`) | Embedding instances on NPUs via vendor execution providers (planned, not version 1) | MIT. Vendor execution providers differ: OpenVINO is Apache 2.0; DirectML and the Qualcomm and AMD providers are under vendor terms and would fall under exception class 5 only after explicit review |

## Build and test dependencies

| Component | Purpose | Licence |
|-----------|---------|---------|
| xUnit version 3, in the variant without the newer test platform (`xunit.v3.mtp-off`), with `xunit.runner.visualstudio`, and its `xunit.v3.extensibility.core` part referenced directly by the shared test-support library | Tests | Apache 2.0 |
| `Microsoft.NET.Test.Sdk` | Test host | MIT |
| FsCheck | Property-based tests for the replication harness | BSD-3 |
| CUDA toolkit (build-time, for the `llama-server` CUDA backend) | Native build | NVIDIA SDK licence; the runtime libraries it produces are the exception-class entry above |

## Model licences

Models are chosen by the operator. This table records the licence of each model the
documentation mentions, so the choice is informed; it is not an endorsement and is not
exhaustive.

| Model | Licence | Notes |
|-------|---------|-------|
| Gemma 4 family (suggested default) | Apache 2.0 | Permissive, as published for the Gemma 4 releases checked on 2026-11-24. Earlier Gemma releases are under the Gemma Terms of Use, which include a prohibited-use policy and pass-through obligations and are not a permissive open-source licence; check per model. |
| Phi family | MIT | Permissive |
| Qwen3 family | Apache 2.0 | Earlier Qwen releases include some models under a separate Qwen licence; check per model |
| Mistral family | Varies per model | Some releases are Apache 2.0; others use research or non-production licences; check per model |
| nomic-embed-text (embedding) | Apache 2.0 | Permissive; requires query and document prefix templates, which are part of the embedding space identity |
| bge-m3 (embedding) | MIT | Permissive |

## Implemented in-tree

- RTF parser and converter (to the block model, never to raw HTML).
- OpenDocument (`.odt`, `.ods`, `.odp`) reader (planned phase).
- HTML generation from the extracted block model.
- Hybrid logical clock, sequence allocator, change log, replication protocol, registers and
  projections, dependency buffering, incarnation fencing.
- Three-way merge of Markdown revisions (on top of DiffPlex line diffs).
- Background job runner with portable leasing.
- Vector index: exact search with SIMD. (An in-tree HNSW index was considered and dropped; exact
  search up to a ceiling to be measured in phase 2, taken as one million chunks until then, plus
  `pgvector` beyond it covers the range.)
- Markdown editor component.
- Backup, restore, seed export and import tooling, two-phase blob garbage collection.
- Hardware detection and `llama-server` parameter selection; instance scheduler with priority
  classes.
