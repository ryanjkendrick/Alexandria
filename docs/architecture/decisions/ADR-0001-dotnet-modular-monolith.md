# ADR-0001: .NET 10 modular monolith with a separate inference host

**Status:** Accepted
**Date:** 2026-10-29

## Context

Alexandria must be built on the .NET stack wherever possible, run on isolated networks with no
external services, be operable by small teams, and support hardware from laptops to multi-GPU
servers. The functional scope (portal, ingestion, search, assistant, replication, backups) could
be split into many services or kept in one.

## Options considered

1. **Microservices** (portal, ingestion, search, assistant, replication as separate processes with
   a message broker). Maximum independence, but five or more services plus a broker to install,
   secure, monitor and back up on every site, which is a poor fit for offline installs and small
   teams, and adds inter-service dependencies on a network that may be partitioned.
2. **Single monolith including inference** via an in-process native binding. Simplest install,
   but a native crash or a GPU out-of-memory event takes down the portal, and the GPU box cannot
   be a separate machine.
3. **Modular monolith plus a separate inference host.** One .NET process for everything except
   model execution; the inference host is a second process that can run on the same or another
   machine.

## Decision

Option 3. `Alexandria.Web` hosts UI, API, jobs and replication as separate projects with inward-only
dependencies, so any module can be extracted later. `Alexandria.Inference` is a separate process
with a small HTTP contract (OpenAI-compatible plus admin).

.NET 10 (LTS) is the runtime for every process.

## Consequences

- One application binary with three roles (web, worker, extraction child) plus the inference
  host; one database; one data directory. On PostgreSQL the worker is a separate service; on
  SQLite it runs inside the web process because SQLite has one writer.
- The **extraction child process is mandatory on both providers**: .NET cannot cap memory or abort
  a thread per task, so untrusted file parsing happens in a short-lived process with no database
  or network access that the parent can kill. This is a process boundary inside the monolith, not
  a network service.
- Module boundaries are enforced by project references, not by network calls; tests run in one
  process.
- In-memory indexes are owned by the web process and kept current through a durable change feed,
  because the worker cannot update another process's memory.
- Native inference failures are isolated; the portal degrades to "assistant unavailable" while
  remaining fully searchable through full-text search.
- The inference contract allows any OpenAI-compatible engine to be substituted.
