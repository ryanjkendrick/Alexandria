# ADR-0009: Hybrid search with database full-text and in-process vectors

**Status:** Accepted
**Date:** 2026-10-29

## Context

Search serves both the portal's search box and the assistant's retrieval. Documentation queries
mix exact terms (identifiers, codes) and natural language. The deployment must stay small: no
separate search cluster, and permissive licences only.

## Options considered

1. **Dedicated search engine** (Elasticsearch, OpenSearch). Powerful but a separate JVM service to
   operate per site. Elasticsearch's licence is excluded by policy; OpenSearch is Apache 2.0 and
   would be acceptable, but is still a separate service to run on every site.
2. **Lucene.NET** (Apache 2.0) in-process. Capable, but a large dependency, index files to manage
   and replicate, and the database already offers full-text search.
3. **Database full-text search** (PostgreSQL `tsvector`, SQLite FTS5) for lexical matching, plus an
   **in-process vector index** loaded from the `Embedding` table (exact cosine similarity with
   SIMD via `System.Numerics.Tensors`) with an optional `pgvector` backend on PostgreSQL for
   corpora that do not fit in memory. Results fused by reciprocal rank fusion.

## Decision

Option 3. It needs no additional service, keeps the access predicate in one query layer, and
performs well at the design scale (about one million chunks). Both halves are behind interfaces
(`IFullTextIndex`, `IVectorStore`) so larger deployments can switch the vector half to `pgvector`
without touching callers.

## Consequences

- Exact vector search is linear in corpus size; at 768 dimensions and one million chunks a query
  scans about 1.5 GB of float16 values, which SIMD handles in well under a second on the reference
  hardware by estimate. **One million chunks is the in-process ceiling until measured**: ten
  million would be 15 GB of float16 inside the web process and about ten minutes of lexical-only
  start-up, so phase 2 benchmarks latency, memory and load time at one and ten million chunks,
  int8 first and float16 second, and the ceiling is restated from the result. An in-tree HNSW index was
  considered and **dropped**: it would still be memory-resident (roughly 1.5 KB per chunk) and so
  would not raise the ceiling, while incremental inserts and deletes make it a substantial
  component. `pgvector` is the disk-resident path beyond the in-memory range.
- The vector index is owned by the web process, loaded from a snapshot at start-up (about a minute
  per million chunks) and kept current from the commit-ordered `IndexChange` feed. Until it is
  loaded, or when no embedding instance is healthy for the query space, retrieval is full-text only
  and the dashboard reports it. The index caches source and project per chunk for the pre-filter;
  the search over-fetches and re-checks candidates against the database until *k* verified results
  are collected or a bound is reached, so it neither returns stale text nor starves the result set.
- With `pgvector`, an HNSW index scan combined with the project predicate post-filters and can
  return fewer than *k* results for a narrow scope; the implementation requires `pgvector` 0.8 or
  later for iterative scans, or falls back to exact search for small scopes.
- Language-specific stemming depends on the database; PostgreSQL offers more languages than
  SQLite FTS5's default tokenizer.
- Reranking is an optional later stage that uses the inference host.
