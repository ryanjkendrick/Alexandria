# Roadmap

Phases are ordered so that each one produces something usable on its own. Dates are intentionally
absent; the phases describe scope and dependencies.

## Phase 0: Architecture (this repository today)

- Architecture documents and ADRs, reviewed.
- Solution skeleton with project boundaries and an empty test suite per module.

## Phase 1: Single-site portal with replication-ready storage and backups

Goal: a usable documentation portal on one machine, no assistant yet, with the storage foundations
that later phases cannot retrofit.

- `Alexandria.Web` with Blazor UI; `Alexandria.Core`, `Infrastructure`, `Documents`, `Jobs`.
- PostgreSQL and SQLite providers, migrations, portable job leasing, SQLite single-writer mode.
- **Hybrid logical clock, locked sequence allocator, site epoch and change log written on every
  mutation**, so that every row created in phase 1 is orderable and replicable in phase 3.
- Local accounts, Active Directory (LDAPS form and Kerberos single sign-on with the `/auth/sso`
  flow), site-local group cache, group-to-role mappings, personal access tokens.
- Projects, page tree, Markdown editor with preview, revisions and three-way merge, attachments,
  labels, archive and delete.
- Document upload (multipart endpoint), versioning, content-addressed blob store, worker process
  with extraction watchdog.
- Extractors and viewers: PDF (pdf.js), DOCX, RTF, Markdown, text, CSV, HTML and SVG (AngleSharp
  and HtmlSanitizer), images; separate content origin and sandboxed frame.
- Full-text search with project filtering.
- **Backup create, verify and restore** with epoch bump; tombstone and blob retention tied to
  backup retention.
- Admin UI: users, projects, settings, audit log, backup status, directory reachability.
- Offline bundle for Windows and Linux with install scripts, content-origin setup and prerequisite
  checks.

## Phase 2: Assistant

- `Alexandria.Inference`: model registry with metadata-derived VRAM budgets, `llama-server`
  supervision, hardware profiles (both reference layouts), OpenAI-compatible facade, external
  endpoint support, loading and restart status.
- Embedding pipeline with old-model embeddings kept live during re-embedding; in-process vector
  index with warm-up state; hybrid retrieval with reciprocal rank fusion.
- Chat UI with streaming, citations by source and location linked to viewer positions (pdf.js text
  layer, block ids), "ask about this page".
- Admission control and usage metrics; conversation privacy and opt-in project review.
- Model import tooling and documentation for obtaining suggested models, with their licences.

## Phase 3: Two-site replication

- `Alexandria.Replication`: peer protocol over mutual TLS with cursor acknowledgement, blob
  transfer, replication apply mode, conflict rules including page-tree cycle handling, conflict UI.
- Site registration, snapshot-based seeding, replication dashboard, certificate rotation.
- Multi-site simulation test harness with property-based convergence tests and the specific
  regression cases (out-of-order commit, restore with epoch bump, reverse-order LWW delivery,
  tree cycles).

## Phase 4: Operations maturity

- Backup prune and scheduling, dashboard warnings, documented restore drills.
- `alexandria export` and `import` portable archives.
- Content restore to a point in time from revision history.
- Mixed-version replication rules and upgrade tooling.

## Phase 5: Breadth

- OpenID Connect provider.
- Page-level restrictions.
- XLSX, PPTX, OpenDocument viewers; OCR extractor.
- `pgvector` backend, then HNSW; optional reranking; per-project assistant instructions.
- Cross-origin causal ordering for three or more sites.
- OpenTelemetry exporter.
- Container images and compose examples.

## Later ideas (not committed)

- Assistant tools with approval (create page from conversation, summarise a project).
- Comments and mentions on pages.
- Speech input through a local speech-to-text model.
- Read-only public portal mode.
