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
   pinned version.
4. Model weights are not dependencies of the software and are governed by their own licences,
   which may be more restrictive than this policy (see "Model licences" below). Operators choose
   models and are responsible for checking the model licence against their use.

Explicitly avoided: GPL and AGPL libraries (for example iText 7 for PDF, Ghostscript), LGPL and
MPL components that would need linking or distribution arrangements, EPL (weak copyleft) and tools
with proprietary or non-commercial clauses.

## Runtime dependencies

| Component | Purpose | Licence | Alternative considered |
|-----------|---------|---------|------------------------|
| .NET 10 runtime, ASP.NET Core, Blazor, EF Core, SignalR | Platform | MIT | - |
| `Microsoft.AspNetCore.Authentication.Negotiate` | Kerberos single sign-on | MIT | Part of ASP.NET Core |
| `System.DirectoryServices.Protocols` | LDAP | MIT | Part of .NET (needs `libldap` on Linux) |
| `Microsoft.Extensions.Hosting.WindowsServices`, `Microsoft.Extensions.Hosting.Systemd` | Service integration | MIT | - |
| `System.Numerics.Tensors` (NuGet package) | SIMD vector similarity | MIT | In-tree `Vector<T>` loops |
| `Npgsql` and `Npgsql.EntityFrameworkCore.PostgreSQL` | PostgreSQL access | PostgreSQL Licence | - |
| PostgreSQL server | Production database | PostgreSQL Licence | SQLite |
| `Microsoft.Data.Sqlite`, `Microsoft.EntityFrameworkCore.Sqlite` (transitively `SQLitePCLRaw`, Apache 2.0; SQLite itself public domain) | Single-node database | MIT | - |
| llama.cpp (`llama-server`) | Model inference | MIT | In-process LLamaSharp (MIT); vLLM (Apache 2.0, Python, heavy) |
| `DocumentFormat.OpenXml` (Open XML SDK) | DOCX, XLSX, PPTX reading | MIT | Hand-written parsing of the ZIP/XML (feasible but large) |
| `PdfPig` | PDF text extraction | Apache 2.0 | PDFsharp (MIT, weaker text extraction); iText (AGPL, excluded) |
| pdf.js (bundled JavaScript) | PDF viewing with text layer, inside the sandboxed content frame | Apache 2.0 | Native browser viewer (kept as an option; often disabled by policy, cannot highlight) |
| `Markdig` | Markdown to HTML | BSD-2 | In-tree CommonMark parser (possible later) |
| `AngleSharp` | Spec-compliant HTML5 parsing of uploaded HTML and SVG | MIT | In-tree parser (rejected: security-sensitive) |
| `HtmlSanitizer` | Allow-list sanitising of uploaded HTML and SVG | MIT | In-tree sanitiser (rejected: security-sensitive) |
| `ColorCode` | Server-side syntax highlighting in pages | MIT | In-tree highlighter for a few languages |
| `DiffPlex` | Line and word diffs for history and merge views | Apache 2.0 | In-tree Myers diff |
| Mermaid (bundled JavaScript) | Client-side diagram rendering in pages, inside the sandboxed content frame | MIT (core); transitive packages must be audited at the pinned version, and the ELK layout package (EPL) is excluded | Server-side rendering not available without a browser engine |

## Optional runtime dependencies (off by default)

| Component | Purpose | Licence |
|-----------|---------|---------|
| `pgvector` PostgreSQL extension | Disk-resident vector index for corpora that do not fit in memory | PostgreSQL Licence |
| OpenTelemetry .NET exporter | Metrics and traces to an internal collector | Apache 2.0 |
| Tesseract (via a thin P/Invoke wrapper) | OCR for scanned documents (planned) | Apache 2.0 |
| ONNX Runtime (`Microsoft.ML.OnnxRuntime`) | Embedding instances on NPUs via vendor execution providers (planned, not version 1) | MIT. Vendor execution providers differ: OpenVINO is Apache 2.0; DirectML and the Qualcomm and AMD providers are under vendor terms and must be checked against this policy before being bundled |

## Build and test dependencies

| Component | Purpose | Licence |
|-----------|---------|---------|
| xUnit | Tests | Apache 2.0 |
| `Microsoft.NET.Test.Sdk` | Test host | MIT |
| FsCheck | Property-based tests for the replication harness | BSD-3 |
| CUDA toolkit (build-time only, for `llama-server` CUDA binaries) | Native build | NVIDIA SDK licence; redistribution of the listed runtime libraries is permitted under its terms; not linked into Alexandria itself |

## Model licences

Models are chosen by the operator. This table records the licence of each model the
documentation mentions, so the choice is informed; it is not an endorsement and is not
exhaustive.

| Model | Licence | Notes |
|-------|---------|-------|
| Gemma family (suggested default) | Gemma Terms of Use | Includes a prohibited-use policy and pass-through obligations; not a permissive open-source licence. Operators must confirm the terms fit their use. |
| Phi family | MIT | Permissive |
| Qwen3 family | Apache 2.0 | Earlier Qwen releases include some models under a separate Qwen licence; check per model |
| Mistral family | Varies per model | Some releases are Apache 2.0; others use research or non-production licences; check per model |
| nomic-embed-text (embedding) | Apache 2.0 | Permissive |
| bge-m3 (embedding) | MIT | Permissive |

## Implemented in-tree

- RTF parser and converter (to the block model, never to raw HTML).
- OpenDocument (`.odt`, `.ods`, `.odp`) reader (planned phase).
- HTML generation from the extracted block model.
- Hybrid logical clock, sequence allocator, change log, replication protocol, conflict rules.
- Three-way merge of Markdown revisions (on top of DiffPlex line diffs).
- Background job runner with portable leasing.
- Vector index: exact search with SIMD; HNSW with incremental insert and delete (non-trivial, and
  still memory-resident; `pgvector` is the disk-resident path).
- Markdown editor component.
- Backup, restore, export and import tooling.
- Hardware detection and `llama-server` parameter selection.
