# Deployment Topologies and Hardware Profiles

## Processes

| Process | Role | Required |
|---------|------|----------|
| `alexandria` (`Alexandria.Web`) | UI, API, replication, job scheduling, owner of in-memory indexes | Yes |
| `alexandria --worker` (same binary) | Long-running jobs: chunking and publication, embedding requests, backups, retention | Separate service on PostgreSQL; runs in-process on SQLite (single-writer constraint) |
| `alexandria extract` (same binary, short-lived child) | Parses one file and writes the extracted block model; no database or network access; killed by the parent on time or memory breach | **Always**, on both providers; this is the isolation boundary for untrusted files |
| `alexandria-inference` (`Alexandria.Inference`), **one or more per site** | Model hosting. Each host registers with the site's web process and serves the profiles whose model files it holds; hosts may differ in hardware and in which profiles they serve | Yes for the assistant; the portal, including full-text search, works without any |
| PostgreSQL | Database | Recommended; SQLite built in as the alternative |

Monitoring and installation describe this topology: the web service, the worker (as a service or
as a thread pool inside the web service on SQLite), the extraction child processes it spawns, and
the inference host. Each has its own health signal on the dashboard.

All Alexandria processes run as Windows services or systemd units (`Microsoft.Extensions.Hosting`
WindowsServices and Systemd integrations). Each is a self-contained .NET publish for `win-x64`,
`linux-x64` and `linux-arm64`, with `osx-arm64` for development and small installs.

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

One machine runs everything. This matches the reference hardware (i9, 64 GB RAM, two RTX 3080s):

```mermaid
flowchart TB
    subgraph "One server"
        W[alexandria service]
        K[alexandria worker]
        I[alexandria-inference service]
        P[(PostgreSQL)]
        S[(Blob store on local disk)]
        G0[GPU 0: chat model] --- I
        G1[GPU 1: embeddings, reranker] --- I
        W --> P
        K --> P
        W --> S
        K --> S
        W --> I
        K --> I
    end
```

### Split: application server plus one or more GPU hosts

The web application, worker and database run on an ordinary server; inference hosts run on GPU
machines. Only the OpenAI-compatible port and the registration endpoint cross between them. A site
may run any number of inference hosts on mixed hardware: for example two dual-GPU boxes both
serving the standard chat profile for throughput, and a workstation-class box serving a larger
profile. The web process routes requests by profile and balances load across hosts that serve the
same profile ([ADR-0013](decisions/ADR-0013-inference-pool.md)). Several sites can also share one
GPU host if desired, though each is then dependent on it for the assistant only.

```mermaid
flowchart LR
    subgraph "Application server"
        W[alexandria web]
        K[alexandria worker]
        P[(PostgreSQL)]
    end
    subgraph "GPU host A: 2 x 10 GB"
        IA[inference host] --> MA1[chat-12b]
        IA --> MA2[embed-base]
    end
    subgraph "GPU host B: 2 x 10 GB"
        IB[inference host] --> MB1[chat-12b]
    end
    subgraph "GPU host C: 48 GB"
        IC[inference host] --> MC1[chat-70b]
    end
    W -- "routes by profile" --> IA
    W --> IB
    W --> IC
    K --> IA
```

### Multi-site

Each site is an all-in-one or split deployment with its own address. Sites are peers; see
[multi-site-replication.md](multi-site-replication.md). Nothing is shared. Version 1 supports two
sites.

### Developer laptop

SQLite, local blob directory, CPU-only inference with a small model, Kerberos disabled, local
account. `dotnet run` on the two projects.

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
| `gpu-single-8` | One 8 to 12 GB GPU | CUDA or Vulkan | Chat 4B to 9B at Q4 with 8K context, 2 parallel slots; embeddings 300M on the same GPU | Most common small-team setup |
| `gpu-dual-10` | **Two RTX 3080 (10 GB each) plus the CPU's integrated GPU** | CUDA for the discrete GPUs, Vulkan for the integrated GPU | **Throughput (default):** two instances of the standard 12B-class chat profile at Q4_K_M, one per discrete GPU (about 7.5 GB weights each, roughly 8K context with 2 slots each within the remaining headroom); embeddings 300M to 600M on the integrated GPU; optional reranker on the CPU. **Size (opt-in):** one instance of a roughly 27B-class profile at Q3 or IQ3, or the 12B profile with 32K context and 4 slots, split across both discrete GPUs; embeddings on the integrated GPU | Reference target. Throughput gives twice the slots for the standard profile; Size gives a larger model or far more context from a single instance at some cost in PCIe traffic. Embeddings may be moved to the CPU in either layout. Integrated-GPU embedding speed is in the CPU's range and should be measured by the operator (an automatic device benchmark is a later feature); its benefit is keeping both discrete GPUs free for chat |
| `gpu-single-24` | One 24 GB GPU | CUDA or Vulkan | Chat 27B to 32B at Q4, 16K context, 4 slots; embeddings on the same GPU | Workstation |
| `gpu-multi-pro` | 2 x 48 GB or more | CUDA | Chat 70B at Q4 or larger | Large deployments |
| `apple-silicon` | M-series, 32 GB+ unified | Metal | Chat 12B to 27B at Q4; embeddings 300M | Development and small installs |

### VRAM arithmetic

The profile selector computes the budget from GGUF metadata rather than from this table:

- Weights: parameters x bits per weight / 8 (12B at Q4_K_M is about 7.5 GB; 27B at Q4_K_M is about
  16.5 GB, which already fills two 10 GB cards once headroom is subtracted).
- KV cache: `context length x parallel slots x layers x KV heads x head dim x 2 x bytes`, read from
  the model's metadata, with sliding-window layers counted at their window size. For a 27B-class
  model one 16K slot is on the order of 1.5 to 2 GB; four slots at 16K do not fit beside 16.5 GB
  of weights in 18 GB usable.
- Compute buffers and CUDA context: about 1 to 2 GB per model instance, plus 1 GB per GPU kept
  free for the driver and fragmentation.

The selector caps context length and parallel slots so that the sum fits, and reports the result.
Figures for any particular model, Gemma 4 included, are unverified until measured on the hardware;
the manifest's `minVramGb` is derived from the actual file at import time, not typed by hand.

## Offline installation bundle

Because target networks have no internet access, the release artefact is a single archive per
platform containing:

- the self-contained applications (web/worker and inference host);
- the dynamic-backend `llama-server` binary with every supported backend library for that
  platform;
- bundled viewer assets (pdf.js, Mermaid) with their licence files;
- database migrations for PostgreSQL and SQLite;
- the admin CLI;
- installation scripts (PowerShell and Bash) that create service accounts, services, data root,
  firewall rules and a first-run configuration;
- documentation;
- a signed manifest with SHA-256 for every file.

Models are **not** in the bundle (size and licensing); the documentation lists where to obtain
suggested models and how to import them with `alexandria model import`.

Container images (one per process) are also published for teams that prefer them, with
`docker compose` and Podman examples. Images are importable from a tarball for offline use.

## Configuration

| Layer | Examples | Where |
|-------|----------|-------|
| Static | Listening addresses, certificate paths, application and content host names, database connection, data root, directory servers, extraction limits | `appsettings.json`, environment variables, secrets file |
| Site settings | Peers, model assignments, hardware profile, backup target and schedule | Database (site-local), admin UI |
| Global settings | Branding, default roles, group mappings, feature flags | Database (replicated), admin UI |

## Ports (defaults)

| Port | Process | Purpose |
|------|---------|---------|
| 443 | alexandria | HTTPS for users and API on the application host name, and for the content host name (converted documents, pdf.js, Mermaid, capability-authenticated, no session cookie). Kestrel serves both names on one port; the names must differ |
| 8444 | alexandria | Replication endpoint (mTLS); may share 443 |
| 9443 | alexandria-inference (each host) | OpenAI-compatible and admin API, private interface |
| 8445 | alexandria | Inference host registration and heartbeat endpoint (mTLS or per-site key), private interface |
| 5432 | PostgreSQL | Database, local or private segment |

## Upgrades

- Releases follow semantic versioning. Replication is compatible across one minor version so sites
  can be upgraded one at a time; unknown change types are buffered, never dropped (see the
  replication document).
- Database migrations are forward-only and applied by the CLI (`alexandria migrate`) or at
  start-up when enabled.
- Extractor, chunker and embedding changes carry version numbers; after an upgrade the ingestion
  job re-processes affected content in the background, keeping the old embeddings live until the
  new ones are complete.
- A backup is taken automatically before migrating.

## Capacity planning

| Users per site | Suggested application server | Database |
|----------------|------------------------------|----------|
| Up to 50 | 4 cores, 16 GB (shared with inference on the reference target) | PostgreSQL on the same host or SQLite |
| 50 to 500 | 8 cores, 32 GB | PostgreSQL, separate host optional |
| 500+ | 16 cores, 64 GB; consider the split topology | PostgreSQL on its own host |

Inference hosts are sized by the hardware profile table above; interactive chat throughput is
the usual bottleneck. Capacity for a profile is added by placing its model file on another host,
and the per-profile admission queue makes overload degrade gracefully.
