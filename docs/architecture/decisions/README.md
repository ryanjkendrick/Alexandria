# Architecture Decision Records

Each record captures one significant decision: the context, the options considered, the decision
and its consequences. Records are numbered and never deleted; a superseded record links to its
replacement.

| ADR | Title | Status |
|-----|-------|--------|
| [0001](ADR-0001-dotnet-modular-monolith.md) | .NET modular monolith with a separate inference host | Accepted; runtime version amended by 0017 |
| [0002](ADR-0002-blazor-ui.md) | Blazor for the web UI | Accepted |
| [0003](ADR-0003-database.md) | PostgreSQL for production, SQLite for single-node, through EF Core | Accepted |
| [0004](ADR-0004-application-level-replication.md) | Application-level multi-master replication | Accepted |
| [0005](ADR-0005-inference-engine.md) | llama.cpp as the built-in inference engine behind an OpenAI-compatible abstraction | Accepted |
| [0006](ADR-0006-identity-providers.md) | Pluggable identity providers, Active Directory first | Accepted |
| [0007](ADR-0007-project-scoped-permissions.md) | Project-scoped permissions enforced at retrieval | Accepted |
| [0008](ADR-0008-content-addressed-blobs.md) | Content-addressed blob store | Accepted |
| [0009](ADR-0009-hybrid-search.md) | Hybrid search with database full-text and in-process vectors | Accepted |
| [0010](ADR-0010-gitflow-and-licensing.md) | Gitflow branching, MIT licence and dependency licence policy | Accepted |
| [0011](ADR-0011-document-rendering.md) | Document rendering without external converters | Accepted |
| [0012](ADR-0012-content-isolation.md) | Untrusted markup is isolated on a separate host, never sanitised in-tree | Accepted |
| [0013](ADR-0013-inference-pool.md) | Any number of inference hosts per site, routed by profile | Accepted |
| [0014](ADR-0014-id-based-page-urls.md) | Id-based page URLs; no slug uniqueness | Accepted |
| [0015](ADR-0015-extraction-sandbox.md) | Extraction runs in an operating-system sandbox, or not at all | Accepted |
| [0016](ADR-0016-replicated-purge.md) | Hard deletion is a replicated, final purge; expunge on demand | Accepted |
| [0017](ADR-0017-target-dotnet-11.md) | Target .NET 11 | Accepted |
| [0018](ADR-0018-general-chat.md) | General chat is a separate kind of conversation, offered per site | Accepted |
| [0019](ADR-0019-conversation-deletion.md) | A conversation is deleted by purge, at once | Accepted |

## Template

```markdown
# ADR-NNNN: Title

**Status:** Proposed | Accepted | Superseded by ADR-MMMM
**Date:** YYYY-MM-DD

## Context
## Options considered
## Decision
## Consequences
```
