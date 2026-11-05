# Roadmap

Phases are ordered so that each one produces something usable on its own. Dates are intentionally
absent; the phases describe scope and dependencies.

## Phase 0: Architecture and convergence model (this repository today)

- Architecture documents and ADRs, reviewed three times.
- Solution skeleton with project boundaries and an empty test suite per module.
- **Convergence and recovery model first:** registers, projections (tree, project key, revision
  heads, liveness with observed heads), dependency buffering with separate received and applied
  cursors, clock-skew deferral, incarnations with maximum-merged fences and automatic retirement of
  superseded incarnations, derivation generations with the origin-wins output-hash rule, and the
  two-phase blob collector are implemented against in-memory SQLite in
  `Alexandria.Replication.Tests` with every review counterexample as a test, before the portal
  schema is built. The rules shape the schema, not the reverse.

## Phase 1: One proven portal slice, then the single-site portal

Goal: prove the end-to-end contract on one vertical slice (authorised upload with dedup pin,
isolated extraction on both providers, durable text publication, full-text search, authorised
viewer on the content host with capability prefix, backup and restore), then widen to a usable
documentation portal on one machine, no assistant yet.

- `Alexandria.Web` with Blazor UI; `Alexandria.Core`, `Infrastructure`, `Documents`, `Jobs`;
  extraction child process with job-object and cgroup limits on both providers.
- PostgreSQL and SQLite providers, migrations, portable job leasing, SQLite single-writer mode with
  `BEGIN IMMEDIATE`.
- **Hybrid logical clock and sequence from one locked counter, site incarnation,
  dependency-declaring change log written on every mutation**, so that every row created in phase 1
  is orderable and replicable in phase 3.
- Derivation generations with output hashes, commit-ordered `IndexChange` feed and the three
  ingestion states (readable, lexically searchable, semantically searchable) from the start, even
  though embeddings arrive in phase 2.
- Local accounts, Active Directory (LDAPS form and Kerberos single sign-on on an HTTP/1.1
  endpoint), site-local group cache, group-to-role mappings, personal access tokens.
- Projects, page tree with id-based URLs, Markdown editor with preview, revisions with merge
  revisions and the heads projection, attachments, labels, archive and delete.
- Document upload (multipart endpoint), versioning, content-addressed blob store with two-phase
  garbage collection; site-local on-demand render job and rendered-view cache outside the pool.
- Extractors and viewers: PDF (pdf.js), DOCX, RTF, Markdown, text, CSV, HTML and SVG (AngleSharp
  and HtmlSanitizer), images; separate content host name, path-prefixed capabilities with
  message-channel refresh, hardened download headers, the two frame policies verified in Chrome,
  Edge and Firefox.
- Full-text search with the current, live-source predicate.
- **Backup create, verify, prune, scheduling and restore** as state machines with snapshot-scoped
  pinning per database engine, per-backup directories over a shared pool, isolated-by-default
  restore with explicit rejoin run via service stop and maintenance mode, fresh incarnation and
  dependency-aware replay; seed export; tombstone and blob retention tied to backup retention.
- Admin UI: users, projects, settings, audit log, backup status, directory reachability.
- Offline bundle for Windows and Linux with install scripts, content-host setup, vendor runtime
  option and prerequisite checks.

## Phase 2: Assistant

- `Alexandria.Inference`: model registry with metadata-derived VRAM budgets, `llama-server`
  supervision with per-instance device visibility, hardware profiles (Throughput, Size and
  initial-ingestion layouts), per-instance scheduler with priority classes, OpenAI-compatible
  facade, external endpoint support marked unverified, loading and restart status, certificate
  registration and heartbeat.
- Inference pool in the web process: any number of approved hosts per site, each with any number
  of instances pinned to device lists (dynamic-backend `llama-server`), routing by profile across
  instances to the least-loaded instance, host and instance dashboard, per-message model selection
  with fail-closed project and profile policies.
- Embedding spaces as immutable identities with probe vectors; active and warming space roles with
  explicit cut-over; embedding jobs retried independently of text publication at the bulk priority
  class, completing per generation; in-process exact vector index owned by the web process with
  snapshot-plus-catch-up from the `IndexChange` feed, attachment-aware ownership updates,
  over-fetch and database re-check of results; hybrid retrieval with reciprocal rank fusion;
  transitive history taint re-evaluated against current ownership; query rewriting on the chosen
  profile.
- Chat UI with streaming, assistant output rendered under the exfiltration-resistant rules,
  citations by source, generation, ordinal and location linked to viewer positions, "ask about
  this page".
- Model import tooling and documentation for obtaining suggested models, with their licences.

## Phase 3: Two-site replication

- `Alexandria.Replication`: peer protocol over mutual TLS with received and applied cursors,
  incarnation lists with fences, blob transfer with prefetch pins, replication apply mode,
  dependency buffering, register and projection rules, conflict UI, self-fencing.
- Site registration, seed export and seeding, replication dashboard, certificate rotation,
  per-SNI client certificates on shared ports.
- The phase 0 simulation harness extended to the real protocol, with the full regression set
  (out-of-order commit and HLC, double and concurrent restore, fenced incarnation's unreplicated
  changes, stale instance self-fencing, reverse-order LWW delivery, permanently buffered change,
  transient tree cycles, deleted and cross-project parents, key create-rename-reuse, merge
  revision before its parent, restore before a cross-site dependency, generations and embeddings in
  opposite orders).

## Phase 4: Operations maturity

- `alexandria export` and `import` portable archives.
- Content restore to a point in time from revision history.
- Mixed-version replication rules and upgrade tooling.
- Documented restore drills with the isolated restore mode.

## Phase 5: Breadth

- OpenID Connect provider.
- Page-level restrictions.
- XLSX, PPTX, OpenDocument viewers; OCR extractor.
- `pgvector` backend; optional reranking; per-project assistant instructions.
- Mermaid diagrams in a viewer frame; opt-in single-project assistant review; history search for
  Editors; conversation-affinity routing.
- Transitive forwarding and multi-peer retention for three or more sites.
- OpenTelemetry exporter.
- Container images and compose examples.

## Later ideas (not committed)

- Embedding on NPUs through an ONNX Runtime instance kind, qualified by the probe-vector check.
- Built-in device benchmark: embed a sample batch on each available device at install time and
  record measured throughput, so the profile selector proposes placements from numbers rather
  than assumptions.
- Assistant tools with approval (create page from conversation, summarise a project).
- Comments and mentions on pages.
- Speech input through a local speech-to-text model.
- Read-only public portal mode.
- Legacy binary Office formats (`.doc`, `.xls`, `.ppt`), if an estate of such files needs indexing.
