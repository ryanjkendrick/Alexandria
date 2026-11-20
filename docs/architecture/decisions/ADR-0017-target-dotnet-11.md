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
   migration fewer. The release is days old, and the PostgreSQL provider for EF Core 11 was
   published as stable only on the day of this record.
3. **Start on .NET 10 and move to 11 later.** A migration with no benefit over option 2.

## Decision

Option 2. **.NET 11 and C# 15 are the runtime and language for every process**, under four
conditions.

- **A servicing release, not 11.0.0.** Builds and bundles use the latest servicing release of
  .NET 11. An air-gapped site patches rarely, so it should not start on the first build of a
  runtime.
- **No prerelease package in a release.** EF Core and the Npgsql provider are taken at version
  11. The provider's first stable release, 11.0.0, was published on 20 November 2026, the day of
  this record, so the fallback first written here (the version 10 data packages for phase 0) is
  not needed. The rule stays for the next package that lags a runtime.
- **No optional runtime feature that is not yet the default.** Runtime async is no longer a
  preview in .NET 11, and the framework's own libraries are built with it, but it is opt-in for
  application code. It stays off here by choice: it changes how every asynchronous method is
  compiled, and the project gains nothing by being early. Nothing marked experimental is adopted
  (the Blazor AI components, device-bound session credentials, vector search in EF Core).
- **The move to the next long-term release is planned, not discovered.** .NET 12 is expected in
  November 2027, which leaves a year of overlap before support for .NET 11 ends. The upgrade is a
  roadmap item.

### What the design uses from .NET 11

Each item is in Microsoft's release notes, which the tenth review checked. Reading a note is not
the same as seeing the behaviour, so each is exercised in the phase named before a document relies
on it.

| Feature | Use here | Status |
|---------|----------|--------|
| The server can ask browsers to pause their circuits gracefully | Softens the one cost ADR-0001 accepts most reluctantly: a restart or upgrade of the single web process. The service asks open sessions to pause, restarts, and they resume, instead of dropping | In the notes; whether a paused session resumes after the process has restarted is not stated there and is tested in phase 1 |
| Opt-in pause of circuits whose tab is inactive, through the separate package `Microsoft.AspNetCore.Components.Server.AutoPause` | Lowers memory per idle user, which bears on the per-site user ceiling. Listed as an optional dependency and adopted only if measurement shows it pays | In the notes; measured in phase 1 |
| Circuits receive refreshed identity claims without reconnecting | A group change reaches an open session sooner | In the notes; exercised in phase 1 |
| Channel binding applied automatically for Negotiate on Kestrel | Hardens Kerberos single sign-on against relay | In the notes; exercised in phase 1 |
| Request-forgery protection on by default; the `Virtualize` component without inline styles | Fits the strict content security policy. The notes show the inline-style change for that one component only, so no wider claim is made | In the notes; exercised in phase 1 |
| Zstandard in `System.IO.Compression` | Seed exports and SQLite backup files, with no third-party library; adopted where measurement shows it pays | Read in Microsoft's announcement |
| Request tracing emitted by ASP.NET Core itself | The optional OpenTelemetry exporter needs one package fewer | In the notes; exercised when the exporter is built |
| Union types in C# 15 | Change operations and rule outcomes (the six outcomes of rule D-4, for instance) are closed sets the compiler checks for completeness | Read in Microsoft's announcement |

### What it does not change

- **Vector search.** The vector search in EF Core 11 is experimental and aimed at another
  database. The in-process index and the later `pgvector` backend are unchanged.
- **Float16 arithmetic.** On x86-64, converting between half and single precision uses F16C,
  which nearly every processor in use has, while arithmetic directly on halves needs AVX10.1,
  which few have. Storing vectors as float16 and computing in float32 is therefore well
  accelerated, and computing in float16 is not. The phase 2 benchmark still decides between int8
  and float16.
- **The per-SNI ALPN mechanism** for the application and content host names is still unverified
  and is confirmed against .NET 11 in phase 1.

## Consequences

- Support ends on the same day it would have on .NET 10, and the project moves to .NET 12 inside
  the overlap year.
- The runtime has little servicing history. The servicing-release condition is the mitigation; it
  can first be met by 11.0.1, so development starts on 11.0.0 and no bundle is produced from it.
- The data-access packages were the one thing that lagged the runtime, by ten days. They are
  pinned at their stable version 11 releases from the first commit.
- The minimum x86-64 baseline rises to x86-64-v2 and the precompiled code targets x86-64-v3 on
  Windows and Linux, as Microsoft's compatibility note states. A processor without v2 cannot run
  Alexandria; one without AVX2 runs it with a slower start. The Arm64 minimum on Linux is
  unchanged. The deployment document states this as a prerequisite and the install scripts check
  it.
- Processes are published self-contained, so the runtime's availability in a distribution's
  package feed does not matter to an installation.
- The contributor guide, the technology summaries and the dependency list name .NET 11 and C# 15.
