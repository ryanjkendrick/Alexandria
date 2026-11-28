# Roadmap

Phases are ordered so that each one produces something usable on its own. Dates are intentionally
absent; the phases describe scope and dependencies.

## Phase 0: Architecture and convergence model (this repository today)

- Architecture documents and ADRs, reviewed sixteen times. Every guarantee in them is a design
  statement until a test demonstrates it; the review logs list what is still unverified, and
  the phases below are where each item is demonstrated.
- **One normative rules document.** [convergence-rules.md](architecture/convergence-rules.md)
  states every convergence rule once, numbered; the other documents refer to it by identifier.
- Solution skeleton on .NET 11 ([ADR-0017](architecture/decisions/ADR-0017-target-dotnet-11.md))
  with project boundaries and an empty test suite per module, on EF Core 11 and the stable
  PostgreSQL provider for it.
- **Convergence and recovery model first:** every rule in that document (identity, time and
  order, incarnations, registers and sets with removal as a value, projections, dependencies and
  apply, purge down to a single revision, derived data, retention) is implemented against
  in-memory SQLite in `Alexandria.Replication.Tests`. Every case the document's case table
  assigns to this phase is a test that names the rules it covers, a meta-test fails when a rule
  has no test, and a full re-projection is the oracle for the incremental one. This is built
  before the portal schema is. The rules shape the schema, not the reverse. The
  [implementation plan](implementation-plan.md) says how the work is cut and who does it.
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
- Relation rows with derived identifiers and allow-lists stored as one row per member (rules
  R-3 and R-8); the running-time counter that destructive ages must also pass (K-2); the drift
  alert (T-8); the processor-baseline check in the install scripts.
- Local accounts with replicated credentials and site-local lockout, break-glass passwords set at
  the console before a restored site opens, Active Directory (LDAPS form
  and Kerberos single sign-on, with the application
  host name on HTTP/1.1 per SNI), site-local group cache, role assignments and group-to-role
  mappings, removal of members, group members and labels as register values on kept rows, personal access tokens, per-action access evaluation with the full invalidation set.
- Projects, page tree with id-based URLs, Markdown editor with preview and browser-local draft
  autosave, revisions with merge revisions and the heads projection, attachments, labels, archive
  and delete; retention purge and on-demand expunge (ADR-0016), down to a single revision or
  version, with destructive commands resolving projects by id.
- Document upload (multipart endpoint), versioning, content-addressed blob store with two-phase
  garbage collection; site-local on-demand render job and rendered-view cache outside the pool.
- Extractors and viewers: PDF (pdf.js), DOCX, RTF, Markdown, text, CSV, HTML and SVG (AngleSharp
  and HtmlSanitizer), images; separate content host name, path-prefixed capabilities with
  message-channel refresh, capabilities redacted from every recorded request path, hardened
  download headers, the two frame policies verified in Chrome, Edge and Firefox.
- Full-text search with the current, live-source predicate; full-text entries kept for current
  sources only, and site-local collection of the chunks of superseded revisions once uncited and
  past the minimum age.
- A start-up lock and a fencing token so that exactly one web process runs per site; a graceful pause of
  open sessions before a planned restart, and the pause of inactive tabs measured against the
  per-site user ceiling (both .NET 11 capabilities, confirmed here before anything relies on them).
- **Backup create, verify, prune, scheduling and restore** as state machines with snapshot-scoped
  pinning per database engine, per-backup directories over a shared pool with shared and exclusive
  pool locks, isolated-by-default restore that opens isolated (and so works for a single site) with
  explicit rejoin run via service stop and maintenance mode, the site-local credential reset on
  restore with peer registrations kept and confirmed on the console (`--reset-peers` to clear
  them), fresh incarnation adopted after merging the peer's clocks, and dependency-aware replay;
  seed export including the exporter's own counter, with blobs pinned at the exporter and
  transferred resumably over the link or on removable media; blob retention tied to backup
  retention, the reset requirement on local passwords after a restore that does not rejoin, and
  the expunge report of backups that still hold purged content.
- Admin UI: users, projects, settings, audit log with class-based retention and export, backup
  status, directory reachability, orphaned content.
- Offline bundle for Windows and Linux with install scripts, content-host setup, vendor runtime
  option and prerequisite checks.
- Validation cases from the sixteenth review, as executable tests: a restore whose credential
  reset and password writes land under the new incarnation; two extractors running together
  that cannot reach each other's files, on both platforms; a backup paused after its snapshot
  while a document it references is expunged; a worker suspended past its lease that can neither
  complete nor publish.

## Phase 2: Assistant

- `Alexandria.Inference`: model registry with metadata-derived VRAM budgets, `llama-server`
  supervision with per-instance device visibility and loopback-only `llama-server` processes,
  hardware profiles (the single-card Standard, Long context and initial-ingestion layouts of the
  reference machine, and the dual-card Throughput and Size layouts, which no available machine
  can measure; with the layout-switch check of affected allow-lists), per-instance scheduler with
  priority classes, OpenAI-compatible facade, external endpoint support marked unverified, loading
  and restart status, certificate registration and heartbeat.
- Inference pool in the web process: any number of approved hosts per site, each with any number
  of instances pinned to device lists (dynamic-backend `llama-server`), routing by profile across
  instances to the least-loaded instance, **one router-owned queue per profile and class** that
  drains across every instance of the profile (instances admit or refuse; the worker submits
  through the web process), fairness between principals (served in turn within a class, with caps
  on what one principal has in flight and waiting), host and instance dashboard, per-message model selection with
  fail-closed project and profile policies.
- Embedding spaces as immutable identities with probe vectors checked by the web process; active
  and warming space roles with explicit cut-over and the embedding reconciler, both over the
  embeddable-source predicate, the reconciler guided by the backlog each site reports rather than
  by a fixed timer; vectors stored once, in rows, with the blob as transport only; project model policy applied to embedding profiles, with the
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
- Context budget: room set aside for instructions, question and answer, a share for history;
  history built from complete turns and trimmed by a stateless rule; sizes counted by the
  model's own tokenizer and template through the host's count call; the engine run with context
  shift off and its per-slot context read back, refusing an over-long prompt; answers cut off
  by a full context stored incomplete; the opening exchange for models with no system role;
  the share and the engine's options measured and confirmed.
- Chat UI with streaming, assistant output rendered under the exfiltration-resistant rules (no
  images, no model-written links), citations by source, generation, ordinal and location linked to
  viewer positions, "ask about this page".
- General chat ([ADR-0018](architecture/decisions/ADR-0018-general-chat.md)): the conversation
  kind fixed at creation, the per-site list of built-in, verified profiles (empty by default,
  emptied by a restore, pruned on retirement), the token scope, the general prompt with no
  retrieval, the fixed label, the priority class below document questions with its dispatch
  rule, and a measurement of how long document questions wait behind general answers.
- Conversation deletion by its owner and expunge by an administrator, as a purge issued at
  once ([ADR-0019](architecture/decisions/ADR-0019-conversation-deletion.md), rule X-8), and the
  hourly site-local usage record that keeps capacity figures independent of message rows;
  cancellation of an answer in flight, the flag for conversations that arrive after an
  "all of them" request, and the marker-string test that the text is gone from rows, logs and
  the database file.
- **An evaluation set for answers**, beside the performance benchmarks: representative documents
  and questions, some of which the documents cannot answer, scored for retrieval recall,
  citation accuracy, unsupported statements and behaviour when the evidence is absent. The
  design specifies correctness of the system far more closely than usefulness of the answers;
  the defaults for chunking, fusion, history share and prompts are set from this set.
- Model import tooling and documentation for obtaining suggested models, with their licences.

## Phase 3: Two-site replication

- `Alexandria.Replication`: peer protocol over mutual TLS with received and applied cursors,
  incarnation lists with fences and the read-only incarnation query, blob transfer with prefetch
  pins, replication apply mode, dependency buffering, register and projection rules, conflict UI,
  self-fencing, the `accept-skew` override.
- Site registration, seed export and seeding, replication dashboard, certificate rotation,
  per-SNI client certificates on shared ports.
- Peer deregistration, releasing a decommissioned peer's retention hold and fencing that peer;
  the rule version, the minimum compatible rule version and the embedding backlog on the
  replication exchange, with retention suspended while rule versions differ; the chunk-set
  endpoint of rule G-8.
- The phase 0 simulation harness extended to the real protocol, with the
  [case table](architecture/convergence-rules.md#cases) of the rules document as its regression
  set.

## Phase 4: Operations maturity

- `alexandria export` and `import` portable archives.
- Content restore to a point in time from revision history.
- The move to the next long-term support release of .NET, inside the year in which it overlaps
  with .NET 11.
- Mixed-version replication rules and upgrade tooling, including the re-projection step and the
  rule-version compatibility declaration of rule P-9.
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
