# Third-Party Dependencies and Licence Policy

## Policy

1. Prefer the .NET base class library, ASP.NET Core and EF Core (all MIT, maintained by Microsoft
   and the .NET Foundation) over any external package.
2. Any other dependency must satisfy all of:
   - a permissive licence with **no field-of-use restrictions** and no copyleft obligations on the
     combined work: MIT, BSD-2/3, Apache 2.0, ISC, PostgreSQL Licence, public domain or equivalent;
   - actively maintained, or small enough to maintain in-tree if abandoned;
   - works fully offline;
   - a clear reason it cannot reasonably be implemented in-tree.
3. Dependencies are pinned to exact versions. Every addition is reviewed against this list and
   recorded here with its licence. No package manager restore happens at runtime; the build output
   is self-contained.
4. Model weights are not dependencies of the software and are governed by their own licences.
   Operators choose models and are responsible for checking the model licence against their use.

Explicitly avoided: GPL and AGPL libraries (for example iText 7 for PDF, Ghostscript), LGPL
components that would need dynamic linking arrangements, and tools with proprietary or
non-commercial clauses.

## Runtime dependencies

| Component | Purpose | Licence | Alternative considered |
|-----------|---------|---------|------------------------|
| .NET 10 runtime, ASP.NET Core, Blazor, EF Core, SignalR | Platform | MIT | - |
| `Microsoft.AspNetCore.Authentication.Negotiate` | Kerberos single sign-on | MIT | Part of ASP.NET Core |
| `System.DirectoryServices.Protocols` | LDAP | MIT | Part of .NET |
| `Npgsql` and `Npgsql.EntityFrameworkCore.PostgreSQL` | PostgreSQL access | PostgreSQL Licence | - |
| PostgreSQL server | Production database | PostgreSQL Licence | SQLite (public domain) via `Microsoft.Data.Sqlite` (MIT) |
| `Microsoft.Data.Sqlite` and `Microsoft.EntityFrameworkCore.Sqlite` | Single-node database | MIT | - |
| llama.cpp (`llama-server`) | Model inference | MIT | In-process LLamaSharp (MIT) wrapper; vLLM (Apache 2.0, Python, heavy) |
| `DocumentFormat.OpenXml` (Open XML SDK) | DOCX, XLSX, PPTX reading | MIT | Hand-written parsing of the ZIP/XML (feasible but large) |
| `PdfPig` | PDF text extraction | Apache 2.0 | PDFsharp (MIT, weaker text extraction); iText (AGPL, excluded) |
| `Markdig` | Markdown to HTML | BSD-2 | In-tree CommonMark parser (possible later) |
| Mermaid (bundled JavaScript) | Client-side diagram rendering in pages | MIT | Server-side rendering not available without a browser engine |

## Optional runtime dependencies (off by default)

| Component | Purpose | Licence |
|-----------|---------|---------|
| `pgvector` PostgreSQL extension | Vector index for very large corpora | PostgreSQL Licence |
| OpenTelemetry .NET exporter | Metrics and traces to an internal collector | Apache 2.0 |
| Tesseract (via a thin P/Invoke wrapper) | OCR for scanned documents (planned) | Apache 2.0 |
| `HtmlSanitizer` | Alternative to the in-tree sanitiser if its rule set proves insufficient | MIT |

## Build and test dependencies

| Component | Purpose | Licence |
|-----------|---------|---------|
| xUnit | Tests | Apache 2.0 |
| `Microsoft.NET.Test.Sdk` | Test host | MIT |
| CUDA toolkit (build-time only, for `llama-server` CUDA binaries) | Native build | NVIDIA SDK licence; redistribution of runtime libraries permitted under its terms; not linked into Alexandria itself |

## Implemented in-tree to avoid dependencies

- RTF parser and converter.
- OpenDocument (`.odt`, `.ods`, `.odp`) reader.
- HTML sanitiser (allow-list).
- Hybrid logical clock, change log, replication protocol.
- Background job runner.
- Vector index (exact search with SIMD; HNSW).
- Markdown editor component.
- Backup, restore, export and import tooling.
- Hardware detection and `llama-server` parameter selection.
