# ADR-0017: Target .NET 11

**Status:** Accepted
**Date:** 2026-11-20

Amends the choice of runtime in [ADR-0001](ADR-0001-dotnet-modular-monolith.md). Everything else in
that record stands.

## Context

ADR-0001 chose .NET 10 for one reason: it was the long-term support release, and a network that
cannot patch casually wants the longest support window. Two things have changed since.

- .NET 11 was released on 10 November 2026.
- Standard-term releases are now supported for 24 months instead of 18. Microsoft's lifecycle table
  therefore gives .NET 10 and .NET 11 the **same end of support, 14 November 2028**. The
  long-term label no longer buys a longer window.

No code exists yet, so the choice costs nothing to change today and a migration later would cost
something.

## Options considered

1. **Stay on .NET 10.** One more year of servicing history behind it, and every package the design
   names has a stable release for it. Gives up the features below and ends support on the same
   day.
2. **Target .NET 11 from the first commit.** The features below, the same support end, and one
   migration fewer. The release is days old, and the PostgreSQL provider for EF Core 11 has no
   stable release at the time of writing.
3. **Start on .NET 10 and move to 11 later.** A migration with no benefit over option 2.

## Decision

Option 2. **.NET 11 and C# 15 are the runtime and language for every process**, under four
conditions.

- **A servicing release, not 11.0.0.** Builds and bundles use the latest servicing release of
  .NET 11. An air-gapped site patches rarely, so it should not start on the first build of a
  runtime.
- **No prerelease package in a release.** EF Core and the Npgsql provider are taken at version 11
  once the provider has a stable release. Until then the phase 0 work, which needs only SQLite in
  memory and a PostgreSQL counter test, uses the version 10 data packages on the .NET 11 runtime.
  The portal schema of phase 1 is not built on a prerelease provider.
- **No preview feature.** Runtime async stays off while it is a preview, and nothing marked
  experimental is adopted (the Blazor AI components, device-bound session credentials, vector
  search in EF Core).
- **The move to the next long-term release is planned, not discovered.** .NET 12 is expected in
  November 2027, which leaves a year of overlap before support for .NET 11 ends. The upgrade is a
  roadmap item.

### What the design uses from .NET 11

Items marked *to confirm* were taken from release notes read in part and are checked in the phase
named before the documents rely on them.

| Feature | Use here | Status |
|---------|----------|--------|
| The server can ask browsers to pause their circuits gracefully | Softens the one cost ADR-0001 accepts most reluctantly: a restart or upgrade of the single web process. The service asks open sessions to pause, restarts, and they resume, instead of dropping | Read in Microsoft's notes; behaviour across a process restart *to confirm* in phase 1 |
| Opt-in pause of circuits whose tab is inactive | Lowers memory per idle user, which bears on the per-site user ceiling | *To confirm* and to measure in phase 1 |
| Circuits receive refreshed identity claims without reconnecting | A group change reaches an open session sooner | *To confirm* in phase 1 |
| Channel binding applied automatically for Negotiate on Kestrel | Hardens Kerberos single sign-on against relay | *To confirm* in phase 1 |
| Request-forgery protection on by default; built-in components without inline styles | Fits the strict content security policy | *To confirm* in phase 1 |
| Zstandard in `System.IO.Compression` | Seed exports and SQLite backup files, with no third-party library; adopted where measurement shows it pays | Read in Microsoft's announcement |
| Request tracing emitted by ASP.NET Core itself | The optional OpenTelemetry exporter needs one package fewer | *To confirm* when the exporter is built |
| Union types in C# 15 | Change operations and rule outcomes (the six outcomes of rule D-4, for instance) are closed sets the compiler checks for completeness | Read in Microsoft's announcement |

### What it does not change

- **Vector search.** The vector search in EF Core 11 is experimental and aimed at another
  database. The in-process index and the later `pgvector` backend are unchanged.
- **Float16 arithmetic.** .NET 11 uses hardware half-precision instructions where the processor
  has them, and many desktop processors do not. The phase 2 benchmark still decides between int8
  and float16.
- **The per-SNI ALPN mechanism** for the application and content host names is still unverified
  and is confirmed against .NET 11 in phase 1.

## Consequences

- Support ends on the same day it would have on .NET 10, and the project moves to .NET 12 inside
  the overlap year.
- The runtime has little servicing history. The servicing-release condition is the mitigation.
- The data-access packages lag the runtime by however long the provider takes. Phase 0 does not
  depend on them; phase 1 waits for a stable provider if it has to.
- Coverage of the release reports a higher minimum x86-64 baseline (x86-64-v2). That was not
  confirmed from Microsoft's own pages. If it holds it excludes only very old processors, and the
  hardware prerequisites will say so once it is confirmed.
- Processes are published self-contained, so the runtime's availability in a distribution's
  package feed does not matter to an installation.
- The contributor guide, the technology summaries and the dependency list name .NET 11 and C# 15.
