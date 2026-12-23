# ADR-0001: .NET modular monolith with a separate inference host

**Status:** Accepted; the runtime version was changed from .NET 10 to .NET 11 by
[ADR-0017](ADR-0017-target-dotnet-11.md)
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

.NET 11 is the runtime for every process. This record originally chose .NET 10 for its
long-term support; [ADR-0017](ADR-0017-target-dotnet-11.md) records why that reason lapsed.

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
- **A site runs exactly one web process.** The in-memory vector index, the router's per-profile
  queues, the per-process `IndexChange` cursor and the invalidation of cached access decisions in
  open circuits all assume it, and nothing in version 1 coordinates two. Two mechanisms enforce it,
  because either alone has a gap. A **start-up lock** makes a second process refuse to start: a
  session advisory lock held on a dedicated connection on PostgreSQL, an exclusively locked file in
  the data root on SQLite. Both are released by the database or the operating system when the
  holder dies, so a crash never blocks a restart. A lock of that kind can be lost silently when its
  connection drops, so a **fencing token** covers the rest: a process that takes the lock writes a
  fresh instance identifier to `SiteCounter.WebInstanceId`, and every web process checks that the
  identifier is still its own in each write transaction it makes (under the counter lock it already
  takes), on each cycle of its `IndexChange` consumer, on each replication cycle before it sends
  watermarks or applies a batch, and on each heartbeat cycle of the inference router, so that a
  process that serves without writing is covered as well. Every write transaction takes the counter's
  lock, a site-local one included, because each stores the running time (K-2); a site-local write
  takes no sequence and no HLC. A process that finds another identifier stops serving at once and
  exits. The lock connection is itself watched, with keepalives and a periodic query: a process that
  cannot confirm that its session still holds the lock stops serving and exits, without waiting for
  a second process to appear. The worker and the CLI are not web processes and do not take the lock.
  One test starts a second instance, and another drops the lock connection. What follows from this
  is accepted and stated to operators:
  - there is no web-tier redundancy inside a site; the second site is the redundancy, reached by
    its own address;
  - a restart or upgrade of the web service is an outage for that site's interactive users for
    as long as it takes. The service first asks open sessions to pause, and they resume when it
    is back (ADR-0017, to be confirmed in phase 1); a session that cannot resume reconnects, and
    unsaved editor text is kept by the browser's draft autosave;
  - requests waiting in the router's queue live in memory and are lost on restart, to be retried
    by the client; ingestion work is in the durable job table and resumes;
  - the number of users a site can hold is what one process can hold. The figure of 500 concurrent
    users is an estimate, to be measured.
  Running several web processes behind one address would need a shared index, a shared queue and
  cross-process invalidation, and is out of scope.
- Native inference failures are isolated; the portal degrades to "assistant unavailable" while
  remaining fully searchable through full-text search.
- The inference contract allows any OpenAI-compatible engine to be substituted.
