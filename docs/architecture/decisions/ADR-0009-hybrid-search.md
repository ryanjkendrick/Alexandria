# ADR-0009: Hybrid search with database full-text and in-process vectors

**Status:** Accepted
**Date:** 2026-10-29

## Context

Search serves both the portal's search box and the assistant's retrieval. Documentation queries
mix exact terms (identifiers, codes) and natural language. The deployment must stay small: no
separate search cluster, and permissive licences only.

## Options considered

1. **Dedicated search engine** (Elasticsearch, OpenSearch). Powerful but a separate JVM service to
   operate per site, and Elasticsearch's licence is excluded by policy.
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
  scans about 3 GB of floats, which SIMD handles in well under a second on the reference hardware.
  HNSW or `pgvector` are the path beyond that.
- The vector index is rebuilt from the database at start-up (seconds to minutes depending on
  size) and updated incrementally afterwards.
- Language-specific stemming depends on the database; PostgreSQL offers more languages than
  SQLite FTS5's default tokenizer.
- Reranking is an optional later stage that uses the inference host.
