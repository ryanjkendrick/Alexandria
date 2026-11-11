# Roadmap

Phases are ordered so that each one produces something usable on its own. Dates are intentionally
absent; the phases describe scope and dependencies.

## Phase 0: Architecture and convergence model (this repository today)

- Architecture documents and ADRs, reviewed eight times.
- Solution skeleton with project boundaries and an empty test suite per module.
- **Convergence and recovery model first:** registers, projections (tree, project key, revision
  heads, liveness and the delete-conflict banner over a grow-only set of delete records with
  observed heads, project liveness and the unseen-content flag over delete records with observed
  watermarks compared with membership coordinates including moves and attachments, project keys
  allocated sequentially over the whole keyspace and held by deleted projects until purged), hard
  deletion as a replicated, final purge in a grow-only set with orphaned content by projection,
  dependency buffering with separate received and applied cursors and buffered-change blob
  liveness, clock-skew deferral with the origin-side clock-jump guard (boot-scoped monotonic
  evidence, corroboration after a reboot) and the receiver override, incarnations with maximum-merged fences, "retired is
  final" with the fixed evaluation order and never-pruned cursors, content-addressed chunking
  configurations named by a replicated register, derivation generations with the origin-wins
  output-hash rule and embedding sets judged against generation state (never a change identifier,
  so seeded sites converge), and the two-phase blob collector are implemented against
  in-memory SQLite in `Alexandria.Replication.Tests` with every review counterexample as a test,
  before the portal schema is built. The rules shape the schema, not the reverse.
- **Counter load test on PostgreSQL.** The in-memory harness cannot show flush cost or a lock
  convoy, so the sequence counter is driven on a real PostgreSQL instance at its target (200
  stamped commits per second, 99th-percentile wait under 50 milliseconds) and with a frozen lock
  holder that the timeouts must clear. The result decides between the row lock and the
  single-committer fallback before any schema depends on either.

## Phase 1: One proven portal slice, then the single-site portal

Goal: prove the end-to-end contract on one vertical slice (authorised upload with dedup pin,
isolated extraction on both providers, durable text publication, full-text search, authorised
viewer on the content host with capability prefix, backup and restore), then widen to a usable
documentation portal on one machine, no assistant yet.

- `Alexandria.Web` with Blazor UI; `Alexandria.Core`, `Infrastructure`, `Documents`, `Jobs`;
  extraction child process in the operating-system sandbox of ADR-0015 on both providers
  (AppContainer and job object; namespaces or the systemd template unit), with the adversarial
  self-test fixture and refusal when the sandbox cannot be built, validated on Windows and on each
  supported Linux distribution.
- PostgreSQL and SQLite providers, migrations, portable job leasing, SQLite single-writer mode with
  `BEGIN IMMEDIATE`.
- **Hybrid logical clock and sequence from one locked counter (taken as late as possible in the
  transaction, with lock, statement and idle-in-transaction timeouts and batched audit events),
  site incarnation, clock-jump guard with automatic acceptance after a corroborated reboot,
  dependency-declaring change log written on every mutation**, so that every row created in
  phase 1 is orderable and replicable in phase 3.
- Derivation generations with output hashes and content-addressed chunking configurations,
  source-structure block ids with a versioned location scheme and the quoted-text fallback,
  commit-ordered `IndexChange` feed and the four ingestion states (downloadable, viewable,
  lexically searchable, semantically searchable) from the start, even though embeddings arrive in
  phase 2.
- Local accounts, Active Directory (LDAPS form and Kerberos single sign-on, with the application
  host name on HTTP/1.1 per SNI), site-local group cache, role assignments and group-to-role
  mappings, personal access tokens, per-action access evaluation with the full invalidation set.
- Projects, page tree with id-based URLs, Markdown editor with preview and browser-local draft
  autosave, revisions with merge revisions and the heads projection, attachments, labels, archive
  and delete; retention purge and on-demand expunge (ADR-0016), with destructive commands resolving
  projects by id.
- Document upload (multipart endpoint), versioning, content-addressed blob store with two-phase
  garbage collection; site-local on-demand render job and rendered-view cache outside the pool.
- Extractors and viewers: PDF (pdf.js), DOCX, RTF, Markdown, text, CSV, HTML and SVG (AngleSharp
  and HtmlSanitizer), images; separate content host name, path-prefixed capabilities with
  message-channel refresh, hardened download headers, the two frame policies verified in Chrome,
  Edge and Firefox.
- Full-text search with the current, live-source predicate.
- **Backup create, verify, prune, scheduling and restore** as state machines with snapshot-scoped
  pinning per database engine, per-backup directories over a shared pool with shared and exclusive
  pool locks, isolated-by-default restore that opens isolated (and so works for a single site) with
  explicit rejoin run via service stop and maintenance mode, the site-local credential reset on
  restore with peer registrations kept and confirmed on the console (`--reset-peers` to clear
  them), fresh incarnation adopted after merging the peer's clocks, and dependency-aware replay;
  seed export including the exporter's own counter; blob retention tied to backup retention, and
  the expunge report of backups that still hold purged content.
- Admin UI: users, projects, settings, audit log with class-based retention and export, backup
  status, directory reachability, orphaned content.
- Offline bundle for Windows and Linux with install scripts, content-host setup, vendor runtime
  option and prerequisite checks.

## Phase 2: Assistant

- `Alexandria.Inference`: model registry with metadata-derived VRAM budgets, `llama-server`
  supervision with per-instance device visibility and loopback-only `llama-server` processes,
  hardware profiles (Throughput, Size and initial-ingestion layouts, with the layout-switch
  check of affected allow-lists), per-instance scheduler with priority classes, OpenAI-compatible
  facade, external endpoint support marked unverified, loading and restart status, certificate
  registration and heartbeat.
- Inference pool in the web process: any number of approved hosts per site, each with any number
  of instances pinned to device lists (dynamic-backend `llama-server`), routing by profile across
  instances to the least-loaded instance, **one router-owned queue per profile and class** that
  drains across every instance of the profile (instances admit or refuse; the worker submits
  through the web process), host and instance dashboard, per-message model selection with
  fail-closed project and profile policies.
- Embedding spaces as immutable identities with probe vectors checked by the web process; active
  and warming space roles with explicit cut-over and the embedding reconciler, both over the
  embeddable-source predicate; project model policy applied to embedding profiles, with the
  embeddable predicate evaluated at apply time, at query time and by the reconciler rather than on
  an event; embedding jobs retried independently of text publication at the bulk priority class,
  completing per generation with the output hash and judged against generation state; in-process
  exact vector index owned by the web process with snapshot-plus-catch-up from the `IndexChange`
  feed, attachment-aware ownership updates, bounded over-fetch and database re-check of results;
  **a benchmark of that index at one and ten million chunks, int8 first and float16 second, which
  sets the supported ceiling (one million until then) and decides whether `pgvector` moves
  earlier**; hybrid retrieval with reciprocal rank fusion;
  prompt-source history taint on user and assistant messages, resolved fail-closed and
  re-evaluated against current ownership, with the longest-eligible-prefix history rule; query
  rewriting on the chosen profile, with the rewrite's provenance checked against every destination
  profile.
- Chat UI with streaming, assistant output rendered under the exfiltration-resistant rules (no
  images, no model-written links), citations by source, generation, ordinal and location linked to
  viewer positions, "ask about this page".
- Model import tooling and documentation for obtaining suggested models, with their licences.

## Phase 3: Two-site replication

- `Alexandria.Replication`: peer protocol over mutual TLS with received and applied cursors,
  incarnation lists with fences and the read-only incarnation query, blob transfer with prefetch
  pins, replication apply mode, dependency buffering, register and projection rules, conflict UI,
  self-fencing, the `accept-skew` override.
- Site registration, seed export and seeding, replication dashboard, certificate rotation,
  per-SNI client certificates on shared ports.
- The phase 0 simulation harness extended to the real protocol, with the full regression set
  (out-of-order commit and HLC, forward clock jump and override, double and concurrent restore
  including a slow-clock second restore that explicitly retires the first, fenced incarnation's
  unreplicated changes, a fence rising after a cursor completed and a complete retired stream not
  re-pulled, stale instance self-fencing, reverse-order LWW delivery, permanently buffered change
  and its condemned blob, transient tree cycles, deleted and cross-project parents, key
  create-rename-reuse, merge revision before its parent, concurrent deletes with different heads,
  a replicated revision after a delete raising rather than clearing the banner, a project deleted
  with content created at, moved to or attached within it at the peer in both orders, requested
  keys `ops`, `ops` and `ops-2` in different orders, concurrent chunking-configuration changes,
  restore before a cross-site dependency, seed cursor for the exporter's own stream, generations
  and losing-text embeddings in opposite orders, winning-text embeddings replayed before their
  generation, embedding catch-up at a seeded site after the generation's change was pruned, a purge
  before and after a late edit, restore or move, a move into a project purged meanwhile, key
  allocation across delete, restore and purge, a reboot longer than the skew bound with and
  without corroboration).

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
- Container images and compose examples, with extraction in its own network-less, read-only
  container per ADR-0015, since the namespace and systemd sandboxes are not available inside a
  default container.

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
