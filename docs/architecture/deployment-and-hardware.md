# Deployment Topologies and Hardware Profiles

## Processes

| Process | Role | Required |
|---------|------|----------|
| `alexandria` (`Alexandria.Web`) | UI, API, background jobs, replication | Yes |
| `alexandria-inference` (`Alexandria.Inference`) | Model hosting | Yes for the assistant; the portal works without it |
| PostgreSQL | Database | Recommended; SQLite built in as the alternative |

Both Alexandria processes run as Windows services or systemd units. Each is a self-contained .NET
publish (no runtime to install) for `win-x64`, `linux-x64` and `linux-arm64`, with `osx-arm64` for
development and small installs.

## Topologies

### All-in-one (reference target)

One machine runs everything. This matches the reference hardware (i9, 64 GB RAM, two RTX 3080s):

```mermaid
flowchart TB
    subgraph "One server"
        W[alexandria service]
        I[alexandria-inference service]
        P[(PostgreSQL)]
        S[(Blob store on local disk)]
        G0[GPU 0] --- I
        G1[GPU 1] --- I
        W --> P
        W --> S
        W --> I
    end
```

### Split: application server plus GPU host

The web application (and database) run on an ordinary server; the inference host runs on a GPU
machine. Only the OpenAI-compatible port crosses between them. Several application instances or
sites can share one GPU host if desired, though each site is then dependent on it for the
assistant only.

### Multi-site

Each site is an all-in-one or split deployment with its own address. Sites are peers; see
[multi-site-replication.md](multi-site-replication.md). Nothing is shared.

### Developer laptop

SQLite, local blob directory, CPU-only inference with a small model, Kerberos disabled, local
account. `dotnet run` on the two projects.

## Hardware profiles

The bundle ships `llama-server` builds for CPU (AVX2 and AVX-512), CUDA 12, Vulkan and Metal, and the
inference host chooses the build and parameters from a detected or configured **hardware profile**.

| Profile | Example hardware | Engine build | Chat model class | Embedding model | Notes |
|---------|------------------|--------------|------------------|-----------------|-------|
| `cpu-small` | 4 cores, 16 GB | CPU | 1B to 4B, Q4 | 100M to 300M | Portal fully usable; assistant slow but functional |
| `cpu-large` | 16+ cores, 64 GB | CPU | 7B to 12B, Q4 | 300M | Acceptable for a few users |
| `gpu-single-8` | One 8 to 12 GB GPU | CUDA or Vulkan | 4B to 12B, Q4 | 300M (same GPU) | Most common small-team setup |
| `gpu-dual-10` | **Two RTX 3080 (10 GB each)** | CUDA, tensor split | 12B at Q8 or roughly 25B to 30B at Q4 across both GPUs; or 12B Q4 on GPU 0 with embeddings and a reranker on GPU 1 | 300M to 600M on GPU 1 | Reference target. Two layouts are provided; the second gives better concurrency, the first a smarter model |
| `gpu-single-24` | One 24 GB GPU | CUDA or ROCm | 30B at Q4 | 600M | Workstation |
| `gpu-multi-pro` | 2 x 48 GB or more | CUDA | 70B at Q4 or larger | 600M | Large deployments |
| `apple-silicon` | M-series, 32 GB+ | Metal | 12B to 30B, Q4 | 300M | Development and small installs |

Rough guidance for the reference target: a roughly 27B-class model at 4-bit uses about 16 to 18 GB
across the two GPUs with a 16K context, leaving little room for a co-located embedding model, which
then runs on CPU. The 12B-class layout leaves GPU 1 free for embeddings and keeps ingestion fast.
Operators choose in the admin UI; both layouts are preconfigured.

Memory rules of thumb used by the profile selector:

- Weights: parameters x bits / 8 (a 12B model at Q4_K_M is about 7.5 GB).
- KV cache: scales with context length x layers x heads; the selector computes it from GGUF metadata
  and caps the context length to what fits.
- Keep 1 GB per GPU free for the driver and fragmentation.

## Offline installation bundle

Because target networks have no internet access, the release artefact is a single archive per
platform containing:

- the two self-contained applications;
- `llama-server` binaries for every supported backend on that platform;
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
| Static | Listening addresses, certificate paths, database connection, data root, directory server | `appsettings.json`, environment variables, secrets file |
| Site settings | Peers, model assignments, hardware profile, backup target and schedule | Database (site-local), admin UI |
| Global settings | Branding, default roles, group mappings, feature flags | Database (replicated), admin UI |

## Ports (defaults)

| Port | Process | Purpose |
|------|---------|---------|
| 443 | alexandria | HTTPS for users and API |
| 8443 | alexandria | Replication endpoint (mTLS); may share 443 |
| 9443 | alexandria-inference | OpenAI-compatible and admin API, private interface |
| 5432 | PostgreSQL | Database, local or private segment |

## Upgrades

- Releases follow semantic versioning. Replication is backwards compatible across one minor version
  so sites can be upgraded one at a time.
- Database migrations are forward-only and applied by the CLI (`alexandria migrate`) or at
  start-up when enabled.
- Extractor, chunker and embedding changes carry version numbers; after an upgrade the ingestion
  job re-processes affected content in the background.
- A backup is taken automatically before migrating.

## Capacity planning

| Users per site | Suggested application server | Database |
|----------------|------------------------------|----------|
| Up to 50 | 4 cores, 16 GB (shared with inference on the reference target) | PostgreSQL on the same host or SQLite |
| 50 to 500 | 8 cores, 32 GB | PostgreSQL, separate host optional |
| 500+ | 16 cores, 64 GB; consider the split topology | PostgreSQL on its own host |

The inference host is sized by the hardware profile table above; interactive chat throughput is
the usual bottleneck, and the admission queue makes overload degrade gracefully.
