# ADR-0003: PostgreSQL for production, SQLite for single-node, through EF Core

**Status:** Accepted
**Date:** 2026-10-29

## Context

Alexandria needs relational storage with full-text search, JSON columns, and a licence compatible
with the dependency policy. It must be easy to run on a laptop and robust for hundreds of users.
Replication is handled by the application (ADR-0004), so the database does not need multi-master
features.

## Options considered

1. **SQL Server.** Natural in a .NET shop, but proprietary licensing, and Express editions have
   size and compute limits.
2. **PostgreSQL only.** Permissive licence, excellent full-text search, JSON, optional `pgvector`.
   Requires installing a server even for a laptop evaluation.
3. **SQLite only.** Zero-install, public domain, FTS5 full-text search. Single-writer, limited
   concurrency, not suited to hundreds of users.
4. **PostgreSQL and SQLite through one EF Core model.** Both permissive; EF Core abstracts most
   differences; provider-specific full-text search is isolated behind an interface.

## Decision

Option 4. PostgreSQL is the recommended production database; SQLite is supported for development,
evaluation and small single-node installs. EF Core owns the schema with migrations generated per
provider. Full-text search and optional vector indexing are the only provider-specific code paths.

## Consequences

- Two migration sets to maintain; the CI pipeline runs the test suite against both providers.
- No use of PostgreSQL-only features in core paths (for example array columns, `LISTEN/NOTIFY`,
  `SKIP LOCKED`) except behind the full-text, vector and sequence-allocator interfaces. Vectors
  are stored as binary columns, HLC maps as JSON, and job leasing uses a portable
  update-with-row-count pattern.
- SQLite runs in WAL mode with a busy timeout and a single in-process writer queue; the data root
  must be on local disk; the separate worker process mode is PostgreSQL-only.
- Sizing guidance states when to move from SQLite to PostgreSQL.
- Backups use `pg_dump` or the SQLite backup API respectively, wrapped by the CLI.
