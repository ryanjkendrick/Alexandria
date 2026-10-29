# ADR-0007: Project-scoped permissions enforced at retrieval

**Status:** Accepted
**Date:** 2026-10-29

## Context

People, and the assistant acting for them, must only see documents from their own projects. The
assistant retrieves passages from an index that spans all projects.

## Options considered

1. **Filter after generation.** Let the model see everything and strip disallowed citations from
   the answer. Unsafe: the answer itself leaks content.
2. **Separate index per project.** Strong isolation, but cross-project questions require querying
   many indexes, and the number of indexes grows with projects.
3. **One index with a mandatory access predicate.** Every chunk is denormalised with its
   `ProjectId`; every retrieval query, lexical or vector, includes `ProjectId IN
   (accessible projects)` before scoring, and the same `ProjectAccessPolicy` is used by UI, API,
   search and assistant.

## Decision

Option 3. The project is the permission boundary in version 1. Role resolution combines direct
membership, directory group membership and project visibility, in one implementation in
`Alexandria.Core`. The model receives only passages that passed the predicate.

## Consequences

- There is exactly one place that decides access; tests target it directly.
- Chunks carry `ProjectId` (and, in future, `PageId` for page-level restrictions) so that the
  predicate is cheap.
- Vector search candidates are pre-filtered by project before similarity scoring, which the
  in-process index supports natively; `pgvector` queries combine the predicate with the index
  scan.
- Permission changes propagate across sites with replication lag; during a partition the two
  sites may briefly disagree, which is documented.
