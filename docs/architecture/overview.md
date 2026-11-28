# Alexandria Architecture Overview

Alexandria is a self-hosted documentation portal with a built-in AI assistant. It is designed for
networks that have **no internet access**, runs entirely on hardware you own, and keeps every
document, embedding and conversation inside your network.

This document is the entry point to the architecture. Deep-dive documents cover each area:

| Area | Document |
|------|----------|
| Domain and data model | [data-model.md](data-model.md) |
| Document ingestion, formats and in-browser viewing | [document-pipeline.md](document-pipeline.md) |
| AI assistant, model hosting and retrieval | [ai-assistant.md](ai-assistant.md) |
| Identity and permissions | [identity-and-permissions.md](identity-and-permissions.md) |
| Multi-site replication | [multi-site-replication.md](multi-site-replication.md) |
| Convergence rules (normative, numbered) | [convergence-rules.md](convergence-rules.md) |
| Backup and disaster recovery | [backup-and-disaster-recovery.md](backup-and-disaster-recovery.md) |
| Deployment topologies and hardware profiles | [deployment-and-hardware.md](deployment-and-hardware.md) |
| Security | [security.md](security.md) |
| Third-party dependencies and licence policy | [third-party-dependencies.md](third-party-dependencies.md) |
| Architecture decision records | [decisions/](decisions/README.md) |

## 1. Goals and constraints

### Functional goals

1. **Documentation portal.** Projects contain a tree of wiki pages (Markdown) and uploaded documents
   (PDF, DOCX, RTF, TXT, MD and more). Pages are versioned; documents are versioned. Everything is
   searchable.
2. **In-browser reading.** Uploaded documents are readable in the browser without a desktop
   application.
3. **AI assistant.** A chat assistant answers questions grounded in the documents the user is
   allowed to see, with citations. It is backed by a locally hosted model. Gemma 4 is the suggested
   default; any model in a supported format can be used instead ("bring your own model"). Where
   an administrator offers it, a user can also chat with a locally hosted model alone, in a
   conversation labelled as not drawn from the documents.
4. **Project-scoped permissions.** People, and the assistant acting on their behalf, only see
   content from projects they are members of.
5. **Directory login.** Active Directory (LDAP and Kerberos) is the first identity provider. Others
   (OpenID Connect, local accounts) plug into the same abstraction.
6. **Two writable sites.** Two sites, each with its own address, each fully writable,
   cross-replicating. A site keeps working when the inter-site link is down and converges when it
   returns. More than two sites is designed for and deferred.
7. **Backup and disaster recovery** as first-class, built-in features.

### Non-functional constraints

| Constraint | Consequence |
|------------|-------------|
| Air-gapped operation | No outbound calls, no CDN assets, no telemetry, no package downloads at runtime. Everything ships in an offline bundle. |
| .NET wherever possible | Server, UI, background jobs, CLI, replication and inference supervision are all .NET 11. The only native component is the inference engine. |
| Minimal third-party dependencies | Prefer the .NET base class library and ASP.NET Core. Every dependency must have a permissive licence without field-of-use restrictions (MIT, BSD, Apache 2.0, PostgreSQL, public domain). No copyleft runtime dependencies. Two documented exception classes: model weights, and hardware vendor runtimes such as the CUDA libraries, which are governed by their own terms. See [third-party-dependencies.md](third-party-dependencies.md). |
| Varied hardware | From a CPU-only laptop to multi-GPU servers. Reference target: one machine with an Intel Core i9-10850K (ten cores, twenty threads), 64 GB RAM and one NVIDIA RTX 3080 GPU (10 GB), with no room for a second card. |
| Open source, MIT | Design and code must be useful outside the original deployment. |

## 2. System context

```mermaid
flowchart LR
    subgraph Users
        B[Browser]
    end
    subgraph "Site A"
        WA[Alexandria App]
        IA[Inference hosts]
        DA[(Database)]
        FA[(Blob Store)]
        WA --- DA
        WA --- FA
        WA --> IA
    end
    subgraph "Site B"
        WB[Alexandria App]
        IB[Inference hosts]
        DB[(Database)]
        FB[(Blob Store)]
        WB --- DB
        WB --- FB
        WB --> IB
    end
    AD[(Active Directory)]
    B -- HTTPS --> WA
    B -- HTTPS --> WB
    WA <-- "mTLS replication" --> WB
    WA -. LDAP / Kerberos .-> AD
    WB -. LDAP / Kerberos .-> AD
```

Each site is a complete, independent deployment. Users reach a site directly by its own address.
There is no shared database, shared storage or load balancer between sites; the only inter-site
dependency is the replication link, and the system is designed to tolerate its absence. Directory
login at a site depends on a domain controller being reachable from that site's subnet, which is a
deployment prerequisite (the diagram shows one directory; in practice each subnet has its own
controller).

## 3. Architectural style: modular monolith plus inference host

Alexandria is a **modular monolith**: one .NET application binary hosts the UI, the HTTP API,
background jobs and the replication engine, in three roles. The **web** role serves users and owns
the in-memory indexes; the **worker** role runs long jobs (a separate service on PostgreSQL, a
thread pool inside the web process on SQLite); and the short-lived **extraction child** parses one
untrusted file at a time with no database or network access, so that a hostile file can only take
down a disposable process. Modules are separate projects with clear boundaries, so any of them
can be split further later, but a default install is one binary, one database and one data
directory to back up. A site runs **exactly one** web process; what that costs is recorded in
[ADR-0001](decisions/ADR-0001-dotnet-modular-monolith.md).

The one deliberate exception is the **inference host** (`Alexandria.Inference`), a separate .NET
process that supervises the native model runtime. A site runs **one or more** of them, on mixed
hardware, each serving the model profiles whose files it holds; the web process routes requests
by profile and balances load across hosts serving the same profile
([ADR-0013](decisions/ADR-0013-inference-pool.md)). It is a separate process because:

- native GPU code must not be able to take down the web application;
- GPU memory is managed per process, and model loading and unloading is simpler in isolation;
- inference hosts live on whichever machines have the GPUs, and capacity is added by adding hosts;
- it lets an external engine (any OpenAI-compatible server) replace the built-in one.

```mermaid
flowchart TB
    subgraph "Alexandria.Web process"
        UI[Blazor UI]
        API[HTTP API]
        AUTH[Identity and Authorization]
        PORTAL[Portal module: projects, pages, documents]
        DOCS[Documents module: extract, render]
        ASSIST[Assistant module: retrieval, prompting, chat]
        SEARCH[Search module: full-text and vector]
        REPL[Replication module]
        JOBS[Jobs module: ingestion, indexing, backup]
        PERSIST[Persistence: EF Core]
        BLOB[Blob store]
    end
    subgraph "Alexandria.Inference processes (one or more hosts)"
        SUP[Model supervisor and registry]
        LLAMA[llama.cpp llama-server instances]
        SUP --> LLAMA
    end
    UI --> API
    API --> AUTH
    API --> PORTAL
    API --> ASSIST
    PORTAL --> DOCS
    PORTAL --> PERSIST
    PORTAL --> BLOB
    DOCS --> JOBS
    JOBS --> SEARCH
    ASSIST --> SEARCH
    ASSIST -- "OpenAI-compatible HTTP" --> SUP
    JOBS -- "embeddings, through the router" --> ASSIST
    REPL --> PERSIST
    REPL --> BLOB
    SEARCH --> PERSIST
```

## 4. Technology choices at a glance

| Concern | Choice | Why |
|---------|--------|-----|
| Runtime | .NET 11, C# 15 | Required stack; cross-platform; same end of support as .NET 10, with a planned move to the next long-term release ([ADR-0017](decisions/ADR-0017-target-dotnet-11.md)). |
| Web UI | Blazor (interactive server rendering, with WebAssembly available for selected components) | Stays in .NET, no JavaScript toolchain, streaming chat over the existing SignalR circuit. [ADR-0002](decisions/ADR-0002-blazor-ui.md) |
| HTTP API | ASP.NET Core minimal APIs | Same process as the UI; also used by the CLI and by replication peers. |
| Database | PostgreSQL (production) or SQLite (single node, small teams); accessed through EF Core | Both permissive; both have built-in full-text search; SQLite makes a laptop install trivial. [ADR-0003](decisions/ADR-0003-database.md) |
| File storage | Content-addressed blob store on the local filesystem | Immutable, deduplicated, trivially replicable and backup-friendly. [ADR-0008](decisions/ADR-0008-content-addressed-blobs.md) |
| Search | Database full-text search plus an in-process exact vector index (SIMD cosine similarity), with `pgvector` for corpora that do not fit in memory | No search server to run; eligibility resolved in one place. [ADR-0009](decisions/ADR-0009-hybrid-search.md) |
| Inference | llama.cpp `llama-server` supervised by `Alexandria.Inference`, any number of hosts per site routed by profile; any OpenAI-compatible endpoint as alternative | MIT, runs GGUF models on CPU, CUDA, Vulkan, Metal and ROCm; multi-GPU tensor split; capacity grows by adding hosts. [ADR-0005](decisions/ADR-0005-inference-engine.md), [ADR-0013](decisions/ADR-0013-inference-pool.md) |
| Identity | Pluggable providers; AD via LDAP and Kerberos plus local accounts first; OIDC next | [ADR-0006](decisions/ADR-0006-identity-providers.md) |
| Replication | Application-level, multi-master, change-log based, with hybrid logical clocks | Database replication cannot give two writable sites that survive partition with sane conflict handling. [ADR-0004](decisions/ADR-0004-application-level-replication.md) |
| Document rendering | Bundled pdf.js for PDF; HTML generated from an extracted block model for Office and RTF; everything untrusted served from a separate content host name by short-lived capability, in a sandboxed frame | No external converter processes; a rendering bug cannot reach the session. [ADR-0011](decisions/ADR-0011-document-rendering.md), [ADR-0012](decisions/ADR-0012-content-isolation.md) |

## 5. Solution layout

```
Alexandria.slnx
src/
  Alexandria.Core/            Domain model, value objects, module interfaces, permission evaluation.
                              No infrastructure dependencies.
  Alexandria.Infrastructure/  EF Core persistence (PostgreSQL, SQLite), blob store, identity
                              providers, full-text and vector search, hybrid logical clock.
  Alexandria.Documents/       Format detection, text extractors, HTML renderers, chunking.
  Alexandria.Assistant/       Retrieval pipeline, prompt assembly, conversation management,
                              citation tracking, inference client.
  Alexandria.Replication/     Change log, peer protocol, conflict resolution, blob transfer.
                              Its puller is hosted by the web role; it is not a job.
  Alexandria.Jobs/            Background job runner and the jobs themselves (ingestion,
                              indexing, backups, retention).
  Alexandria.Web/             Blazor UI, HTTP API, SignalR hubs, host composition root.
  Alexandria.Inference/       Separate process: model registry, llama-server supervision,
                              OpenAI-compatible facade, admin API.
  Alexandria.Inference.Contracts/  The few types the web role and the inference host share.
  Alexandria.Cli/             Administration CLI: backup, restore, export, import, site
                              bootstrap, model management, local user bootstrap.
tests/
  Alexandria.Core.Tests/
  Alexandria.Infrastructure.Tests/ Runs against both database providers.
  Alexandria.Documents.Tests/
  Alexandria.Assistant.Tests/
  Alexandria.Jobs.Tests/
  Alexandria.Replication.Tests/   The rule and case tests, run through the simulation harness.
  Alexandria.Simulation/          The multi-site simulation harness: the contract tests act
                                  through, and the scheduler. A library; it implements no rule.
  Alexandria.Testing/             Shared test support: the catalogue of rules and cases read
                                  from the rules document, and the attributes tests carry.
  Alexandria.Inference.Tests/
  Alexandria.Web.Tests/
tools/
  bundle/                     Scripts that produce the offline installation bundle.
docs/
```

Dependency direction is strictly inwards: `Web` and `Cli` depend on everything; `Infrastructure`,
`Documents`, `Assistant`, `Replication` and `Jobs` depend on `Core`; `Core` depends on nothing but
the .NET base class library. `Inference` is independent and shares only a small contracts
project.

## 6. Core concepts

| Concept | Description |
|---------|-------------|
| **Site** | One deployment of Alexandria with its own database, blob store and address. Identified by a stable `SiteId`. |
| **Project** | The unit of organisation and of permission. Contains pages and documents. Users are members of projects with a role. |
| **Page** | A Markdown wiki page in the project page tree. Every save creates an immutable `PageRevision`. |
| **Document** | An uploaded file. Every upload of a new version creates an immutable `DocumentVersion` pointing at a blob. |
| **Blob** | Immutable bytes identified by their SHA-256 hash. |
| **Derivation generation** | An immutable set of chunks derived from one revision or version by one extractor and chunker version. The active generation per source is chosen deterministically. |
| **Chunk** | A passage of extracted text within a generation, with position information, used for search and retrieval. Ownership is resolved through the source at query time. |
| **Embedding** | A vector for a chunk in a named embedding space (an immutable identity of model file and settings, verified by probe vectors on every instance that serves it). |
| **Conversation** | A chat between a user and the assistant. A documents conversation is scoped to a set of projects; a general conversation uses a model without the documents. |
| **Change** | An entry in the site change log describing a mutation; the unit of replication. |

## 7. Key request flows

### 7.1 Reading a page

1. Browser requests the page; the Blazor circuit resolves the current user.
2. `ProjectAccessPolicy` checks the user has at least `Viewer` on the page's project.
3. The current `PageRevision` is loaded and the stored Markdown is rendered to sanitised HTML.

### 7.2 Uploading a document

1. The upload goes to a multipart HTTP endpoint and is streamed to the blob store; the SHA-256 is
   computed on the fly. If the hash already exists the bytes are discarded and the existing blob is
   reused.
2. A `Document` (or new `DocumentVersion`) row and a `Change` row are written in one transaction.
3. The worker spawns an extraction child process that writes the extracted block model and exits;
   the worker chunks it into an immutable derivation generation and commits chunks, full-text
   entries, a `PublishGeneration` change and an `IndexChange` event together. The document is now
   searchable by text, without any dependency on the inference host. The reading view for
   block-rendered formats is produced by a site-local render job on first view, at every site.
4. A separate, independently retried job embeds the generation into the site's active embedding
   space and publishes the vectors when complete; the web process consumes the `IndexChange` feed
   to update its vector index. The UI shows the states: downloadable, viewable, lexically
   searchable, semantically searchable.

### 7.3 Asking the assistant

1. The user sends a message in a conversation scoped to one or more projects, choosing the model
   profile that should answer (or accepting the conversation's default).
2. The assistant computes `allowedProjects = conversationScope ∩ user.accessibleProjects ∩
   projects whose model policy allows the chosen profile`, and selects the longest prefix of the
   conversation whose effective taint (the current projects of every source that entered each
   earlier prompt, cited or not, resolved fail-closed) lies within it.
3. Hybrid retrieval runs with `allowedProjects` as a hard pre-filter: full-text search and vector
   similarity (over-fetched and re-checked against the database until *k* verified results), fused
   by reciprocal rank fusion.
4. The top passages are assembled into a prompt within the profile's per-slot context budget, each
   tagged with a citation index, after the history so the conversation prefix stays stable.
   History is built from whole turns, a question with its complete answer, and those that do
   not fit its share of the budget are left out, oldest first.
5. The router picks the least-loaded approved instance serving that profile and the instance
   streams tokens back; the UI renders them live with image syntax shown as text and no link built
   from model-written URLs, the citation markers being the only links, resolved from the persisted
   citation rows to the source page or document and highlighting the passage.
6. The message, the answer, their prompt sources (the user's message inherits every earlier
   message's) and the citation list are persisted (and replicated like any other change).

In a general conversation, where the site offers one, the scope in step 2 is empty and steps 3
and 4 do not run: nothing is retrieved, the prompt is the history and the question, and the
answer is labelled as not drawn from the documents
([ai-assistant.md](ai-assistant.md#general-chat)).

The model never receives content outside `allowedProjects`, directly or through history, and the
rendered answer cannot send what the model saw anywhere else.

### 7.4 Replicating a change

1. Every mutation writes a `Change` row in the same transaction as the domain rows (outbox pattern).
2. On a schedule, and when a peer sends a "changes available" hint, the replication module pulls
   from each peer the changes it has not yet applied, per originating site.
3. Any blobs referenced by incoming changes are fetched first and verified by hash.
4. Changes are applied idempotently through the same domain handlers used locally (in replication
   mode, which skips the actor's permission checks), with conflict rules described in
   [multi-site-replication.md](multi-site-replication.md).
5. Derivation generations and embeddings arrive as changes; the full-text index is rebuilt
   locally, and a periodic reconciler embeds locally any current source whose vectors for this
   site's active space have not arrived from an origin that currently serves that space. Changes
   whose dependencies have not yet arrived are buffered, and their blobs stay live meanwhile.

## 8. Cross-cutting concerns

- **Identifiers.** Entities use UUID version 7 (time-ordered) generated at the originating site,
  so two sites never allocate the same identifier without coordination. Rows that two sites can
  create independently for the same thing are the exception: directory principals, derived rows,
  embedding spaces, labels and relation rows take a derived identifier, a version-8 UUID holding
  the first 122 bits of the SHA-256 of their inputs, and rows that belong to one thing (a
  project's model policy, a site's own row) are keyed by it (rule N-2). Every identifier is 128
  bits; blob addresses and output hashes are full SHA-256 values.
- **Convergence rules.** The rules that make two writable sites converge (registers, grow-only
  sets, projections, dependencies, incarnations, purge, derived data, retention) are stated once,
  numbered, in [convergence-rules.md](convergence-rules.md). Every other document refers to them by
  identifier, and every harness test names the rules it covers.
- **Registers and projections.** Mutable fields are last-writer-wins registers, a removal is a
  value on a row that is kept, and structures that cannot always honour every register at once
  (the page tree, unique keys, the current revision, liveness) are deterministic projections,
  never repaired in place.
- **Time.** Every change carries a hybrid logical clock timestamp, robust to modest clock skew
  between sites, and every mutable row stores the timestamp of its last write. Timestamps are
  never altered; skew and clock jumps are handled by holding changes and refusing writes, not by
  rewriting (rules T-3 to T-8). NTP (or the domain time service) is still recommended. HLC is
  present from the first release even on a single site.
- **Versioning.** Page revisions and document versions are immutable and append-only. What is
  current, what is in conflict and what is deleted are projections over the revision graph, which
  keeps replication conflicts small, reversible and order-independent (rules P-4 to P-6).
- **Jobs.** A lightweight in-process job runner (persistent queue table, leased execution fenced by
  a lease token, at-least-once with retries) avoids a separate message broker. Jobs are site-local;
  they are not replicated.
- **Configuration.** Static configuration in `appsettings.json` and environment variables; runtime
  settings in the database, split into site-local settings (addresses, model assignments) and
  replicated settings (branding, default roles).
- **Observability.** Structured logging, `/health` endpoints, metrics via `System.Diagnostics.Metrics`,
  and an admin dashboard (replication lag, job queues, inference load). An OpenTelemetry exporter is
  optional and off by default.
- **Audit.** Security-relevant actions (logins, permission changes, deletions, exports, assistant
  queries by scope and cited sources but not text) are written to an append-only audit table that
  is replicated.

## 9. What is deliberately out of scope for version 1

- Real-time collaborative editing of a single page. (Revisions plus conflict detection instead.)
- Page-level permissions within a project. (Designed for; see the permissions document.)
- Agentic assistant features that execute tools. (An assistant with no tools first.)
- OCR of scanned documents. (Extractor interface allows adding it.)
- Load balancing or shared sessions across sites. (Each site has its own address, host names and
  service principal name by design; users are directed to their local site by address.)
- Mermaid diagrams, assistant review, history search for Editors, conversation-affinity routing
  and an in-tree HNSW index. (Deferred as not needed to meet the requirements; see the roadmap.)
- More than two sites. (Dependency buffering is in; transitive forwarding is deferred.)
- More than one web process within a site. (The in-memory index and the router's queues assume
  one; the second site is the redundancy.)

## 10. Roadmap

See [../roadmap.md](../roadmap.md).
