# Alexandria

**A self-hosted documentation portal with a built-in AI assistant, designed for networks with no
internet access.**

Alexandria is named after the Library of Alexandria. It gives a team a wiki-style portal for pages
and uploaded documents, readable in the browser, searchable, and backed by a locally hosted
language model that answers questions from the documents each person is allowed to see.

> **Status:** architecture and design phase. No runnable code yet. See
> [docs/roadmap.md](docs/roadmap.md).

## What it will do

- **Projects, pages and documents.** Markdown pages in a tree, uploaded files (PDF, DOCX, RTF, TXT,
  Markdown, HTML and images first; spreadsheets, presentations and OpenDocument planned) with
  version history, labels and search.
- **Read in the browser.** PDFs through a bundled viewer; Office and RTF formats converted to a
  clean reading view; the original is always downloadable.
- **AI assistant, fully local.** Chat grounded in your documents with citations. Runs on your own
  hardware with a bundled inference engine (llama.cpp). Gemma 4 is the suggested default; bring
  any GGUF model or point at any OpenAI-compatible server. Run as many inference hosts as you have
  machines, serve different models on different hardware, and let users pick the model per prompt.
  Optionally, general chat with the model alone, labelled as not drawn from your documents and
  off until an administrator offers it.
- **Project-scoped permissions.** People and the assistant only see content from projects they
  belong to. Enforced once, before retrieval, for the UI, the API, search and chat.
- **Directory login.** Active Directory via Kerberos single sign-on or LDAPS, with local accounts
  for bootstrap and OpenID Connect planned.
- **Two writable sites.** Run a site per location, each on its own address, each fully writable.
  Sites replicate to each other and keep working when the link between them is down. (Version 1
  supports two sites; the groundwork for more is in the design, with the remaining pieces deferred.)
- **Backup and disaster recovery built in.** Consistent, incremental backups; verified restores;
  rebuild a site from a peer; portable export archives.
- **Runs on what you have.** From a CPU-only laptop to multi-GPU servers; Windows or Linux; offline
  installation bundle.

## Technology

.NET 11 throughout: ASP.NET Core, Blazor, EF Core with PostgreSQL or SQLite. The only native
component is the inference engine (llama.cpp, MIT) and the GPU vendor runtime it loads. Third-party
dependencies are kept to a minimum and must be permissively licensed, with model weights and vendor
runtimes as documented exceptions; see
[docs/architecture/third-party-dependencies.md](docs/architecture/third-party-dependencies.md).

## Documentation

| Document | Contents |
|----------|----------|
| [Architecture overview](docs/architecture/overview.md) | Goals, constraints, system context, modules, key flows |
| [Data model](docs/architecture/data-model.md) | Entities, replicated versus site-local data, storage mapping |
| [Document pipeline](docs/architecture/document-pipeline.md) | Ingestion, supported formats, in-browser viewing, editor |
| [AI assistant](docs/architecture/ai-assistant.md) | Inference host, bring-your-own-model, retrieval, prompting |
| [Identity and permissions](docs/architecture/identity-and-permissions.md) | Providers, roles, enforcement |
| [Multi-site replication](docs/architecture/multi-site-replication.md) | Change log, peer protocol, conflict outcomes, partitions |
| [Convergence rules](docs/architecture/convergence-rules.md) | The numbered, normative rules that make two writable sites converge |
| [Backup and disaster recovery](docs/architecture/backup-and-disaster-recovery.md) | Objectives, backup sets, restore scenarios, runbook |
| [Deployment and hardware](docs/architecture/deployment-and-hardware.md) | Topologies, hardware profiles, offline bundle |
| [Security](docs/architecture/security.md) | Transport, content safety, assistant controls, auditing |
| [Architecture decisions](docs/architecture/decisions/README.md) | ADRs |
| [Roadmap](docs/roadmap.md) | Delivery phases |

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). The project uses Gitflow: `main` for releases, `develop`
for integration, `feature/*`, `release/*` and `hotfix/*` branches.

## Licence

MIT. See [LICENSE](LICENSE). Language models are not part of this repository and are governed by
their own licences.
