# Roadmap

Phases are ordered so that each one produces something usable on its own. Dates are intentionally
absent; the phases describe scope and dependencies.

## Phase 0: Architecture (this repository today)

- Architecture documents and ADRs.
- Solution skeleton with project boundaries and an empty test suite per module.

## Phase 1: Single-site portal

Goal: a usable documentation portal on one machine, no assistant yet.

- `Alexandria.Web` with Blazor UI; `Alexandria.Core`, `Infrastructure`, `Documents`, `Jobs`.
- PostgreSQL and SQLite providers, migrations, change log written on every mutation (so phase 3
  has history to replicate).
- Local accounts, Active Directory (LDAPS form and Kerberos single sign-on), group-to-role
  mappings.
- Projects, page tree, Markdown editor with preview, revisions and diff, attachments, labels.
- Document upload, versioning, content-addressed blob store.
- Extractors and viewers: PDF, DOCX, RTF, Markdown, text, CSV, HTML, images.
- Full-text search with project filtering.
- Admin UI: users, projects, settings, audit log.
- Offline bundle for Windows and Linux with install scripts.

## Phase 2: Assistant

- `Alexandria.Inference`: model registry, `llama-server` supervision, hardware profiles,
  OpenAI-compatible facade, external endpoint support.
- Embedding pipeline, in-process vector index, hybrid retrieval with reciprocal rank fusion.
- Chat UI with streaming, citations linked to viewer locations, "ask about this page".
- Admission control and usage metrics.
- Model import tooling and documentation for obtaining suggested models.

## Phase 3: Multi-site replication

- `Alexandria.Replication`: hybrid logical clock, peer protocol over mutual TLS, blob transfer,
  conflict rules, conflict UI (three-way merge for pages, version choice for documents).
- Site registration, seeding, replication dashboard.
- Multi-site simulation test harness with property-based convergence tests.

## Phase 4: Backup, recovery and portability

- `alexandria backup`, `verify`, `prune`, `restore`; scheduled backups; dashboard warnings.
- `alexandria export` and `import` portable archives.
- Content restore to a point in time from revision history.
- Documented restore drills.

## Phase 5: Hardening and breadth

- OpenID Connect provider.
- Page-level restrictions.
- XLSX, PPTX, OpenDocument viewers; OCR extractor.
- Optional reranking; per-project assistant instructions.
- `pgvector` and HNSW backends for large corpora.
- OpenTelemetry exporter.
- Container images and compose examples.

## Later ideas (not committed)

- Assistant tools with approval (create page from conversation, summarise a project).
- Comments and mentions on pages.
- Speech input through a local speech-to-text model.
- Read-only public portal mode.
