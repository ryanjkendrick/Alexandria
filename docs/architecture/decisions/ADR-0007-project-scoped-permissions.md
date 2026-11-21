# ADR-0007: Project-scoped permissions enforced at retrieval

**Status:** Accepted (amended 2026-11-05: eligibility is resolved through the source entity at
query time rather than denormalised onto chunks; model policy and history taint added)
**Date:** 2026-10-29

## Context

People, and the assistant acting for them, must only see documents from their own projects. The
assistant retrieves passages from an index that spans all projects.

## Options considered

1. **Filter after generation.** Let the model see everything and strip disallowed citations from
   the answer. Unsafe: the answer itself leaks content.
2. **Separate index per project.** Strong isolation, but cross-project questions require querying
   many indexes, and the number of indexes grows with projects.
3. **One index with a mandatory access predicate resolved through the source.** Every retrieval
   query, lexical or vector, applies the current, live-source predicate (active generation, current
   revision or version, not deleted, project accessible, project's model policy allows the chosen
   profile) by looking up the chunk's source entity at query time, and the same
   `ProjectAccessPolicy` is used by UI, API, search and assistant.

## Decision

Option 3. The project is the permission boundary in version 1. Role resolution combines direct
membership, directory group membership and project visibility, in one implementation in
`Alexandria.Core`. The model receives only passages that passed the predicate, only history whose
effective taint (the current projects of every source that entered it, cited or not) lies within
the current scope, and only through approved inference hosts; the rendered answer cannot load
external resources or link where the model chooses.

## Consequences

- There is exactly one place that decides access; tests target it directly.
- Chunks carry **no** ownership columns. Eligibility is read from the source entity at query time,
  so a move, delete or revocation can never leave stale ownership on derived rows; a page-level
  restriction later is a second check on the same lookup.
- The in-memory vector index caches source and project per chunk for a cheap pre-filter; the
  search over-fetches and re-checks candidates against the database until *k* verified results
  (or a bound) before any text is returned, so a lagging index can neither return stale text nor
  starve the result set; `pgvector` queries combine the predicate with the index scan.
- Each message, user or assistant, records its prompt sources (every source whose passage fed it,
  cited or not, plus those of every earlier message in the conversation); their current projects,
  resolved fail-closed so a missing source excludes the message, are the message's effective taint,
  each message is checked on its own, and the model receives the longest eligible prefix of the
  conversation, or the most recent whole turns of it that fit the model's context. Model policies per
  project and per profile are fail-closed and cover embedding and rerank profiles as well as chat;
  restricting a policy withdraws vectors already computed, and the policy governs the project's
  stored text rather than the user's own typed question. Model-generated intermediate text (a
  rewritten query) is not the user's own words: it carries the taint of the history it was produced
  from and is checked against every destination profile, with the user's typed words substituted
  where a project in that taint forbids the destination.
- The access cache on a circuit is invalidated by changes to memberships, role assignments,
  principals and projects (visibility and liveness), so no cached decision outlives the fact it
  was based on.
- Permission changes propagate across sites with replication lag; during a partition the two
  sites may briefly disagree, which is documented.
