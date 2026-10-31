# Roadmap

Phases are ordered so that each one produces something usable on its own. Dates are intentionally
absent; the phases describe scope and dependencies.

## Phase 0: Architecture and convergence model (this repository today)

- Architecture documents and ADRs, reviewed twice.
- Solution skeleton with project boundaries and an empty test suite per module.
- **Convergence and recovery model first:** the replication registers, projections, dependency
  buffering, incarnations and derivation generations are implemented against in-memory SQLite in
  `Alexandria.Replication.Tests` with the review counterexamples as tests, before the portal
  schema is built. The rules shape the schema, not the reverse.

## Phase 1: One proven portal slice, then the single-site portal

Goal: prove the end-to-end contract on one vertical slice (authorised upload, isolated extraction
on both providers, durable text publication, full-text search, authorised viewer on the content
host, backup and restore), then widen to a usable documentation portal on one machine, no
assistant yet.

- `Alexandria.Web` with Blazor UI; `Alexandria.Core`, `Infrastructure`, `Documents`, `Jobs`;
  extraction child process with watchdog on both providers.
- PostgreSQL and SQLite providers, migrations, portable job leasing, SQLite single-writer mode.
- **Hybrid logical clock, locked sequence allocator, site incarnation, dependency-declaring change
  log written on every mutation**, so that every row created in phase 1 is orderable and
  replicable in phase 3.
- Derivation generations, `IndexChange` feed and the three ingestion states (readable, lexically
  searchable, semantically searchable) from the start, even though embeddings arrive in phase 2.
- Local accounts, Active Directory (LDAPS form and Kerberos single sign-on with the `/auth/sso`
  flow), site-local group cache, group-to-role mappings, personal access tokens.
- Projects, page tree, Markdown editor with preview, revisions and three-way merge, attachments,
  labels, archive and delete.
- Document upload (multipart endpoint), versioning, content-addressed blob store, worker process
  with extraction watchdog.
- Extractors and viewers: PDF (pdf.js), DOCX, RTF, Markdown, text, CSV, HTML and SVG (AngleSharp
  and HtmlSanitizer), images; separate content host name, content capabilities, the two frame
  policies verified in a real browser.
- Full-text search with the current, live-source predicate; history search for Editors.
- **Backup create, verify and restore** as a state machine with GC barrier, fresh incarnation
  and dependency-aware replay; tombstone and blob retention tied to backup retention.
- Admin UI: users, projects, settings, audit log, backup status, directory reachability.
- Offline bundle for Windows and Linux with install scripts, content-origin setup and prerequisite
  checks.

## Phase 2: Assistant

- `Alexandria.Inference`: model registry with metadata-derived VRAM budgets, `llama-server`
  supervision, hardware profiles (both reference layouts), OpenAI-compatible facade, external
  endpoint support, loading and restart status, registration and heartbeat.
- Inference pool in the web process: any number of hosts per site, each with any number of
  instances pinned to device lists (dynamic-backend `llama-server`), routing by profile across
  instances with conversation affinity and least-load fallback, per-profile admission control,
  host and instance dashboard, named layouts (the reference Throughput and Size layouts),
  per-message model selection with project allow-lists and profile access restrictions.
- Embedding spaces as immutable identities; embedding jobs retried independently of text
  publication; old spaces kept live during re-embedding; in-process vector index owned by the web
  process with snapshot-plus-catch-up from the `IndexChange` feed; hybrid retrieval with
  reciprocal rank fusion; history filtered by current access.
- Chat UI with streaming, citations by source and location linked to viewer positions (pdf.js text
  layer, block ids), "ask about this page".
- Admission control and usage metrics; conversation privacy and opt-in project review.
- Model import tooling and documentation for obtaining suggested models, with their licences.

## Phase 3: Two-site replication

- `Alexandria.Replication`: peer protocol over mutual TLS with cursor acknowledgement and
  incarnation lists, blob transfer, replication apply mode, dependency buffering, register and
  projection rules, conflict UI.
- Site registration, snapshot-based seeding, fencing, replication dashboard, certificate rotation.
- The phase 0 simulation harness extended to the real protocol, with the full regression set
  (out-of-order commit, double restore, reverse-order LWW delivery, transient tree cycles, key
  create-rename-reuse, restore before a cross-site dependency, generations in opposite orders).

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
- Transitive forwarding and multi-peer retention for three or more sites.
- OpenTelemetry exporter.
- Container images and compose examples.

## Later ideas (not committed)

- Embedding on NPUs through an ONNX Runtime instance kind with validated embedding-space
  equivalence.
- Built-in device benchmark: embed a sample batch on each available device at install time and
  record measured throughput, so the profile selector proposes placements from numbers rather
  than assumptions.
- Assistant tools with approval (create page from conversation, summarise a project).
- Comments and mentions on pages.
- Speech input through a local speech-to-text model.
- Read-only public portal mode.
