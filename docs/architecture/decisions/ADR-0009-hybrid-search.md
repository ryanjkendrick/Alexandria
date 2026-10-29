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
   SIMD via `System.Numerics.Tensors`, with an HNSW implementation for very large corpora and an
   optional `pgvector` backend on PostgreSQL). Results fused by reciprocal rank fusion.

## Decision

Option 3. It needs no additional service, keeps the access predicate in one query layer, and
performs well at the design scale (about one million chunks). Both halves are behind interfaces
(`IFullTextIndex`, `IVectorStore`) so larger deployments can switch the vector half to `pgvector`
without touching callers.

## Consequences

- Exact vector search is linear in corpus size; at 768 dimensions and one million chunks a query
  scans about 1.5 GB of float16 values, which SIMD handles in well under a second on the reference
  hardware. HNSW reduces query latency but is still memory-resident (roughly 1.5 KB per chunk, so
  ten million chunks need about 15 GB); `pgvector` is the only disk-resident path and is the
  answer beyond that scale. Implementing HNSW with incremental inserts and deletes is a
  substantial in-tree component and is scheduled after `pgvector` support, not before.
- The vector index is loaded from the database at start-up (about a minute per million chunks over
  the database connection) and updated incrementally afterwards. Until it is loaded, retrieval is
  full-text only and the dashboard reports the index as warming.
- With `pgvector`, an HNSW index scan combined with the project predicate post-filters and can
  return fewer than *k* results for a narrow scope; the implementation requires `pgvector` 0.8 or
  later for iterative scans, or falls back to exact search for small scopes.
- Language-specific stemming depends on the database; PostgreSQL offers more languages than
  SQLite FTS5's default tokenizer.
- Reranking is an optional later stage that uses the inference host.
