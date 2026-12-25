# Deployment Topologies and Hardware Profiles

## Processes

| Process | Role | Required |
|---------|------|----------|
| `alexandria` (`Alexandria.Web`) | UI, API, replication, job scheduling, owner of in-memory indexes and of the inference router's queues | Yes, **exactly one per site** |
| `alexandria --worker` (same binary) | Long-running jobs: chunking and publication, embedding requests, backups, retention | Separate service on PostgreSQL; runs in-process on SQLite (single-writer constraint) |
| `alexandria extract` (the command-line program, not the web host; short-lived child) | Parses one file and writes the extracted block model inside the operating-system sandbox of ADR-0015 (AppContainer and job object on Windows; namespaces or a sandboxed systemd unit on Linux): no database, no network including loopback, no files beyond the runtime and a per-job scratch directory; killed by the parent on time or memory breach | **Always**, on both providers; this is the isolation boundary for untrusted files, and the worker refuses to extract without it |
| `alexandria-inference` (`Alexandria.Inference`), **one or more per site** | Model hosting. Each host registers with its own client certificate, is approved by an administrator, and serves the profiles whose model files it holds; hosts may differ in hardware and in which profiles they serve, and belong to exactly one site | Yes for the assistant; the portal, including full-text search, works without any |
| PostgreSQL | Database | Recommended; SQLite built in as the alternative |

Monitoring and installation describe this topology: the web service, the worker (as a service or
as a thread pool inside the web service on SQLite), the extraction child processes it spawns, and
the inference host. Each has its own health signal on the dashboard.

**One web process per site.** The in-memory vector index, the router's queues, the `IndexChange`
cursor and the invalidation of cached access decisions in open circuits all assume a single
`Alexandria.Web` process. A start-up lock makes a second one refuse to start, and a fencing token
checked in every write makes one that has lost the lock stop serving (both described in ADR-0001). What follows is recorded in
[ADR-0001](decisions/ADR-0001-dotnet-modular-monolith.md): there is no web-tier redundancy inside
a site (the other site is the redundancy), a restart or upgrade of the web service is a short
outage for that site's users, requests waiting in the router's queue are lost on restart and
retried by the client, and the per-site user ceiling is what one process can hold.

All Alexandria processes run as Windows services or systemd units (`Microsoft.Extensions.Hosting`
WindowsServices and Systemd integrations). Each is a self-contained .NET publish for `win-x64`,
`linux-x64` and `linux-arm64`, with `osx-arm64` for development and small installs.

**Processor baseline.** .NET 11 does not start on an x86-64 processor without the x86-64-v2
instruction set (SSE4.2 and POPCNT), which excludes only processors that left vendor support
around 2013. Its precompiled code targets x86-64-v3 on Windows and Linux, so a processor without
AVX2 runs Alexandria but compiles more at start-up and starts more slowly. The Arm64 minimum on
Linux is unchanged. The install scripts check the processor and say which case applies
([ADR-0017](decisions/ADR-0017-target-dotnet-11.md)).

### Operating system prerequisites

| Platform | Needed on the host |
|----------|--------------------|
| Windows Server 2019 or later | NVIDIA driver supporting CUDA 12 (for GPU inference) |
| Linux (x64 glibc distributions) | `libicu` (or run with invariant globalisation), `libssl`, `libldap` (for `System.DirectoryServices.Protocols`), `krb5` / `libgssapi` (for Kerberos single sign-on), NVIDIA driver supporting CUDA 12 or a Vulkan-capable driver |
| All | Internal CA certificate for HTTPS covering both the application host name and the **content host name** (a separate name, not a port: browsers do not scope cookies by port; see the security document); for directory login, a reachable domain controller on each site's subnet |

### Directory prerequisites

- A domain controller reachable from each site's subnet, with Active Directory Sites and Services
  configured so each subnet prefers its local controller. Without this, a link failure also
  disables new logins at the far site.
- A service account for Alexandria with a service principal name per site address
  (`HTTP/site-a.example`, `HTTP/site-b.example`) and, on Linux, a keytab for it.
- Browsers configured to trust both site addresses for Negotiate.

## Topologies

### All-in-one (reference target)

One machine runs everything. This matches the reference hardware (an Intel Core i9-10850K, 64 GB
RAM and one RTX 3080 with 10 GB, in a case with no room for a second card), shown in its default
layout:

```mermaid
flowchart TB
    subgraph "One server"
        W[alexandria service]
        K[alexandria worker]
        I[alexandria-inference service]
        P[(PostgreSQL)]
        S[(Blob store on local disk)]
        G0[GPU: chat-12b instance, two slots] --- I
        C[CPU: embed-base instance] --- I
        W --> P
        K --> P
        W --> S
        K --> S
        W --> I
        K -- "embedding batches" --> W
    end
```

**What the reference machine settles.** The i9-10850K has ten cores and twenty threads, AVX2 and
no AVX-512, an integrated GPU and two channels of DDR4 memory, and the machine holds one graphics
card and cannot take another. For this layout:

- **One card.** Everything that needs a discrete GPU shares 10 GiB. By the arithmetic below that
  is one instance of the standard chat profile with two slots, and nothing beside it: no second
  instance, no larger model, and no card to lend to embeddings while chat runs. More chat
  capacity for a site with this machine comes from another inference host (the split topology
  below), not from another card.
- **Instruction set.** The processor meets the x86-64-v3 level the precompiled code targets, so
  nothing is compiled again at start-up. The engine's CPU backend loads its AVX2 variant, and
  every CPU embedding figure for this machine is an AVX2 figure.
- **Cores.** Ten cores serve the web process, the worker, PostgreSQL, the extraction sandbox and
  the CPU embedding instance together, and the chat instance keeps about one busy while it
  generates. If the application is given the four cores the capacity table suggests for up to 50
  users, at most five are left for the embedding instance's thread cap. The cap counts cores,
  not threads: the engine gains little from the second thread of a core. Its default is set from
  measurement in phase 2.
- **Integrated GPU.** This part has one (the F-suffix parts do not). A display, if one is
  attached, is driven from it, so that the card's memory is all the model's. It is also the
  opt-in embedding device of the assistant document, where the conditions still apply: a board
  may disable it when a discrete card is fitted, it is a small one, and it stays opt-in after
  measurement.
- **Memory.** Two channels bound what the CPU can do with a large model, which is why chat stays
  on the GPU of this machine and only embedding models run on its CPU.

### Split: application server plus one or more GPU hosts

The web application, worker and database run on an ordinary server; inference hosts run on GPU
machines. Only the OpenAI-compatible port and the registration endpoint cross between them. A site
may run any number of inference hosts on mixed hardware: for example two dual-GPU boxes both
serving the standard chat profile for throughput, and a workstation-class box serving a larger
profile. The web process routes requests by profile and balances load across hosts that serve the
same profile ([ADR-0013](decisions/ADR-0013-inference-pool.md)). A host belongs to exactly one site:
sharing a GPU host between sites would hand one machine both sites' prompts and put two admission
controllers over one set of slots, so it is not supported.

```mermaid
flowchart LR
    subgraph "Application server"
        W[alexandria web]
        K[alexandria worker]
        P[(PostgreSQL)]
    end
    subgraph "GPU host A: 2 x 10 GB"
        IA[inference host] --> MA1[chat-12b x2]
        IA --> MA2[embed-base on CPU]
    end
    subgraph "GPU host B: 2 x 10 GB"
        IB[inference host] --> MB1[chat-12b x2]
    end
    subgraph "GPU host C: 48 GB"
        IC[inference host] --> MC1[chat-70b]
    end
    W -- "routes by profile" --> IA
    W --> IB
    W --> IC
    K -- "embedding batches" --> W
```

### Multi-site

Each site is an all-in-one or split deployment with its own address. Sites are peers; see
[multi-site-replication.md](multi-site-replication.md). Nothing is shared. Version 1 supports two
sites. Load is spread by directing each subnet's users to their local site by the address they are
given; either site can take the whole population when the other is down. Each site has its own
application, content and replication host names and its own service principal name. A single name
resolved differently per subnet is not supported, because sessions, content capabilities and
Kerberos service principal names are each bound to one site.

### Developer laptop

SQLite, local blob directory, CPU-only inference with a small model, Kerberos disabled, local
account. `dotnet run` on the two projects. Extraction needs the sandbox of ADR-0015 here as
anywhere else: on Linux, `tools/dev/install-extract-sandbox.sh` installs the systemd template unit
for the developer's own account with one `sudo`, which is the simplest route on distributions
that restrict unprivileged user namespaces by default (Ubuntu from 23.10; the AppArmor profile of
ADR-0015 is the alternative). Without it, uploads are
stored and downloadable but not extracted, and nothing else is affected.

## Hardware profiles

The bundle ships llama.cpp's **dynamic-backend** `llama-server`: one binary per platform that
loads the CPU (AVX2 and AVX-512), CUDA 12, Vulkan and Metal backends at runtime and exposes every
device by name, so a single host can pin different instances to different kinds of device (a
discrete GPU, the integrated GPU through Vulkan, the CPU). AMD GPUs are served by the Vulkan
backend; a ROCm (HIP) backend is not included by default but the build pipeline can produce one.
The inference host proposes instance placements from a detected or configured **hardware
profile**; the operator can adjust them and save named layouts.

| Profile | Example hardware | Engine build | Default layout | Notes |
|---------|------------------|--------------|----------------|-------|
| `cpu-small` | 4 cores, 16 GB | CPU | Chat 1B to 4B at Q4; embeddings 100M to 300M | Portal fully usable; assistant slow but functional; corpora above about 50,000 chunks will take days to embed |
| `cpu-large` | 16+ cores, 64 GB | CPU | Chat 7B to 12B at Q4; embeddings 300M | Acceptable for a few users |
| `gpu-single-8` | One 8 GB GPU | CUDA or Vulkan | Chat 4B to 9B at Q4 with 8K context, 2 parallel slots; embeddings 300M on the same GPU | Most common small-team setup |
| `gpu-single-10` | **One RTX 3080 (10 GB)**, i9-10850K; the CPU's integrated GPU if enabled. Any single card of 10 to 12 GB | CUDA for the discrete GPU, CPU backend for embeddings, Vulkan for the integrated GPU if opted in | **Standard (default):** one instance of the **"Standard 12B"** profile at Q4_K_M with **2 slots of up to 8K context and a q8_0 KV cache** (flash attention on), the exact per-slot context computed by the selector from the real file at install time (see the arithmetic below; 2 x 8K is expected to fit narrowly, 2 x 6K otherwise); embeddings 300M to 600M on the CPU, thread-capped. **Long context (opt-in):** the separate **"Standard 12B long-context"** profile with 1 slot of 16K and a q8_0 KV cache; embeddings on the CPU. **Initial ingestion (temporary):** the embedding model on the GPU and no chat instance, until a large backlog is cleared | **Reference target.** The card holds one chat instance and nothing beside it. The long-context variant is a **different profile**, as in the row below, so the layout-switch screen lists the project allow-lists and conversation defaults that name the standard profile and offers to add the new one; it cannot keep an instance of the old, because there is no second card. It has one slot, so the one-slot rule for general chat applies to it. During initial ingestion the assistant is out of service at that site, and pages, uploads and full-text search work as usual; the alternative is to embed on the CPU and wait. The integrated GPU is an opt-in embedding device after measurement. The arithmetic below shows why the KV cache must be quantised on a 10 GB card and why the embedding model does not share it with chat |
| `gpu-dual-10` | **Two RTX 3080 (10 GB each)**, i9 CPU; the CPU's integrated GPU if present and enabled | CUDA for the discrete GPUs, CPU backend for embeddings, Vulkan for the integrated GPU if opted in | **Throughput (default):** two instances of the **"Standard 12B"** profile at Q4_K_M, one per discrete GPU, each with **2 slots of up to 8K context and a q8_0 KV cache** (flash attention on), the exact per-slot context computed by the selector from the real file at install time (see the arithmetic below; 2 x 8K is expected to fit narrowly, 2 x 6K otherwise); embeddings 300M to 600M on the CPU, thread-capped. **Size (opt-in):** one instance of either a **"Large 27B"** profile at Q3 or IQ3 with 8K per slot, or a separate **"Standard 12B long-context"** profile with 4 slots of 16K, split across both discrete GPUs with q8_0 KV; embeddings on the CPU. **Initial ingestion (temporary):** one Standard 12B instance on GPU 0, embeddings on GPU 1, until a large backlog is cleared | Not measured: the reference machine was first described with two cards and holds one, and no machine with two has been available, so every figure in this row is arithmetic until someone measures it. Throughput gives twice the slots for the standard profile; Size gives a larger model or more context from a single instance at some cost in PCIe traffic. Because per-slot context is part of the profile identity, the long-context variant is a **different profile**: switching to Size without keeping a Standard 12B instance removes the profile that project allow-lists and conversation defaults may name, and the layout-switch screen lists those and offers to add the new profile or keep one instance of the old. The integrated GPU is an opt-in embedding device after measurement (see the assistant document for why it may be absent or hidden). The arithmetic below shows why the KV cache must be quantised on 10 GB cards |
| `gpu-single-24` | One 24 GB GPU | CUDA or Vulkan | Chat 27B to 32B at Q4, 16K context, 4 slots; embeddings on the same GPU | Workstation |
| `gpu-multi-pro` | 2 x 48 GB or more | CUDA | Chat 70B at Q4 or larger | Large deployments |
| `apple-silicon` | M-series, 32 GB+ unified | Metal | Chat 12B to 27B at Q4; embeddings 300M | Development and small installs |

### VRAM arithmetic

The profile selector computes the budget from GGUF metadata rather than from this table. All
figures below are in **GiB** (a "10 GB" card has 10 GiB of memory):

- Weights: parameters x bits per weight / 8. A 12B-class model at Q4_K_M is about 6.8 to 7.0 GiB;
  a 27B-class model at Q4_K_M is about 15.4 GiB, which already fills two 10 GiB cards once headroom
  is subtracted, hence Q3 or IQ3 for it.
- KV cache: `context length x parallel slots x layers x KV heads x head dim x 2 x bytes`, read from
  the model's metadata, with sliding-window layers counted at their window size. For a 12B-class
  model with 48 layers of which 8 are global, 8 KV heads of 256 and a 1024-token window, two 8K
  slots are about 1.64 GiB in f16 and about 0.87 GiB in q8_0; two 6K slots are about 0.66 GiB in
  q8_0; for a 27B-class model one 16K slot is on the order of 1.5 to 2 GiB in f16.
- Compute buffers and CUDA context: a measured quantity, not a constant. With a micro-batch of 512
  the compute buffer for a 12B-class model is roughly 0.6 to 0.9 GiB, plus about 0.3 GiB of CUDA
  context; 0.8 GiB per GPU is kept free for the driver and fragmentation. A vision projector, if
  the model has one and it is loaded, adds roughly another 0.8 GiB and is **not** loaded by the
  chat profiles.

Worked example for one 10 GiB card, which is the reference machine's Standard layout and each
card of the dual Throughput layout, at the pessimistic end of each range:
10.0 minus 0.8 (driver headroom) minus 1.2 (compute and context) minus 7.0 (weights) leaves
**1.0 GiB** for the KV cache. Two 8K slots in q8_0 (0.87 GiB) fit, with about 0.13 GiB to spare;
at the optimistic end (6.8 GiB weights, 0.9 GiB compute) the margin is about 0.4 GiB. An f16 cache
(1.64 GiB) does not fit at either end, which is why the KV cache is quantised on these cards. The
margin is narrow enough that the selector, working from the real file and a measured compute
buffer at install time, may define the Standard 12B profile at 2 x 6K instead; the profile created
at install is named by its computed context and the figure here is the expectation, not a
guarantee.

On the same card, by the same formula, one 16K slot is about 0.70 GiB in q8_0, so the
long-context profile with one slot fits with about 0.3 GiB to spare at the pessimistic end. One
8K slot is about 0.44 GiB, which leaves about 0.56 GiB; an embedding instance is a second engine
process with its own CUDA context of about 0.3 GiB, and a 300M embedding model is about 0.3 GiB
of weights at 8 bits before its buffers. The two do not fit together at the pessimistic end,
which is why the initial-ingestion layout of a single card stops the chat instance and does not
shrink it. The selector works from the real files: where it computes that one slot and the
embedding model both fit, it offers that as a variant of the layout.

The Size layout's long-context profile at 4 slots of 16K needs about 3.5 GiB of q8_0 KV across the
two cards, or about 6.6 GiB in f16; with about 7.0 GiB of weights and two sets of compute buffers
in roughly 17 GiB usable, **both fit**, and q8_0 is the default for headroom rather than because
f16 is impossible. The 27B-class Size profile at Q3 or IQ3 (about 11 to 12 GiB of weights) leaves
room for one 8K slot in q8_0 and little else.

The selector computes these figures from the GGUF and caps context length, slots and KV type so
that the sum fits, and reports the result. Because per-slot context and KV type are part of the
profile identity, the selector proposes a profile definition rather than silently changing one.
Figures for any particular model, Gemma 4 included, are unverified until measured on the hardware;
the manifest's VRAM requirement is derived from the actual file at import time, not typed by hand.

## Offline installation bundle

Because target networks have no internet access, the release artefact is a single archive per
platform containing:

- the self-contained applications (web/worker and inference host);
- the dynamic-backend `llama-server` binary with every supported backend library for that
  platform;
- bundled viewer assets (pdf.js) with their licence files;
- the hardware vendor runtime libraries the CUDA backend loads, under the vendor's redistribution
  terms, or an install-time step for the operator to supply them (see the dependency document);
- database migrations for PostgreSQL and SQLite;
- the admin CLI;
- installation scripts (PowerShell and Bash) that create service accounts, services, data root,
  firewall rules and a first-run configuration;
- documentation;
- a signed manifest with SHA-256 for every file.

Models are **not** in the bundle (size and licensing); the documentation lists where to obtain
suggested models and how to import them with `alexandria model import`.

Container images (one per process), with `docker compose` and Podman examples and importable from
a tarball for offline use, are planned for a later phase (see the roadmap).

## Configuration

| Layer | Examples | Where |
|-------|----------|-------|
| Static | Listening addresses, certificate paths, application and content host names, database connection, data root, directory servers, extraction limits | `appsettings.json`, environment variables, secrets file |
| Site settings | Peers, model assignments, the profiles offered for general chat, hardware profile, backup target and schedule | Database (site-local), admin UI |
| Global settings | Branding, default roles, group mappings, feature flags | Database (replicated), admin UI |

A PostgreSQL server for the product runs with `fsync` on, which is its default. A server with it off
is not supported: a power cut could take back commits that the other site has already received (rule
I-10 in [convergence-rules.md](convergence-rules.md)). The web process, the worker and the commands
that write to the database ask the server for it when they start, and refuse to go on where the
answer is not `on`, naming the setting. It is asked at the start only, so a server changed while
they run is found at the next start.

## Ports (defaults)

| Port | Process | Purpose |
|------|---------|---------|
| 443 | alexandria | HTTPS for users and API on the application host name, and for the content host name (converted documents, pdf.js, capability-authenticated, no session cookie). Kestrel serves both names on one port; the names must differ. Protocols are configured **per SNI host name** (Kestrel cannot set them per path): the application host name is HTTP/1.1 only, which Negotiate single sign-on requires and which the Blazor WebSocket circuit uses anyway; the content host name allows HTTP/2 for its many small sub-resources. The mechanism is not `ListenOptions.Protocols`, which is per listener: the listener's TLS handshake callback (`UseHttps` with a `ServerOptionsSelectionCallback`) returns `SslServerAuthenticationOptions` per host name whose `ApplicationProtocols` list offers only HTTP/1.1 for the application name and HTTP/2 then HTTP/1.1 for the content name, and ALPN decides the protocol per connection. To be confirmed against the pinned .NET version in phase 1 |
| 8444 | alexandria | Replication endpoint (mTLS); may share 443 with client certificates requested only for the replication host name |
| 9443 | alexandria-inference (each host) | OpenAI-compatible and admin API, mTLS, private interface |
| 8445 | alexandria | Inference host registration and heartbeat endpoint (per-host client certificates), and the internal router endpoint through which the worker submits embedding and rerank batches (the worker's own client certificate, bulk class only); private interface |
| 5432 | PostgreSQL | Database, local or private segment |

## Upgrades

- Releases follow semantic versioning. Replication is compatible across one minor version so sites
  can be upgraded one at a time; unknown change types are buffered, never dropped (see the
  replication document).
- Database migrations are forward-only and applied by the CLI (`alexandria migrate`) or at start-up
  when enabled. A new site needs one of the two as well: the schema must be there before the site is
  initialised or its seed is loaded, because neither makes one. A database that has tables other
  than the framework's own and no migration in its history, whether the history is missing or empty,
  is refused and left as it was, and so is one whose history holds a migration that this build does
  not have.
- Extractor and chunker changes carry version numbers and a chunking-configuration change creates a
  new content-addressed configuration that an administrator makes active; after an upgrade
  the ingestion job re-processes affected content in the background, and the previous generation
  of each revision keeps serving until the new one is embedded. An embedding model change creates
  a **warming** space that is backfilled in the background; the switch to it is an explicit,
  audited cut-over by an administrator, not automatic (see the assistant document).
- A backup is taken automatically before migrating.
- Upgrading the web service is an outage for that site's interactive users, because a site runs
  one web process. The service first asks open sessions to pause and they resume when it is back
  (a .NET 11 capability, to be confirmed in phase 1); requests waiting for a model are retried.
  Sites are upgraded one at a time, and users can be pointed at the other site's address.
- A release that changes a projection rule raises the rule version and runs a re-projection step
  at start-up (rule P-9 in [convergence-rules.md](convergence-rules.md#projections)); its release
  notes say whether the two versions may replicate with each other in the meantime.

## Capacity planning

| Users per site | Suggested application server | Database |
|----------------|------------------------------|----------|
| Up to 50 | 4 cores, 16 GB (shared with inference on the reference target) | PostgreSQL on the same host or SQLite |
| 50 to 500 | 8 cores, 32 GB | PostgreSQL, separate host optional |
| 500+ | 16 cores, 64 GB; consider the split topology | PostgreSQL on its own host |

Inference hosts are sized by the hardware profile table above; interactive chat throughput is
the usual bottleneck. Capacity for a profile is added by placing its model file on another host or
device, and the router's per-profile, per-class queues, which drain across every instance of a
profile, make overload degrade gracefully.
