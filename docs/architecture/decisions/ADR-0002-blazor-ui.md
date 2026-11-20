# ADR-0002: Blazor for the web UI

**Status:** Accepted
**Date:** 2026-10-29

## Context

The UI needs a page editor with live preview, document viewers, a streaming chat interface and
admin dashboards. The project prefers .NET, minimal third-party dependencies and no runtime
network access (no CDN assets).

## Options considered

1. **JavaScript single-page application** (React, Angular, Vue) with an ASP.NET Core API. Rich
   ecosystem, but a second language and toolchain, hundreds of transitive npm dependencies to
   licence-check, and a separate build pipeline.
2. **Blazor WebAssembly only.** Stays in .NET, but large initial download, all data access through
   the API, and the model-streaming and document-rendering work happens server-side anyway.
3. **Blazor Web App with interactive server rendering** (and WebAssembly available per component).
   Components run on the server over a SignalR circuit; the browser receives DOM diffs.

## Decision

Option 3. Interactive server rendering by default: it keeps all logic in .NET, needs no JavaScript
build, streams assistant tokens naturally over the existing circuit, and renders quickly on modest
client machines. Small JavaScript interop modules (bundled, no CDN) cover editor keyboard
handling, image paste and PDF iframe control (and Mermaid rendering when that later-phase feature
is added). Components that benefit from client-side execution can opt into WebAssembly later
without changing the architecture; version 1 ships none, so the application origin's policy needs
no `'wasm-unsafe-eval'`.

## Consequences

- Each active browser tab holds a server circuit; memory per user is modest but the application
  server should be sized for the number of concurrent sessions (see capacity planning).
- Sessions are tied to one site, which matches the "separate addresses per site" model.
- A persistent connection is required; a brief network blip reconnects automatically. On .NET 11
  ([ADR-0017](ADR-0017-target-dotnet-11.md)) the server can also ask browsers to pause their
  circuits before a planned restart, and can pause the circuit of an inactive tab to free its
  memory; both are confirmed and measured in phase 1 before anything relies on them.
- The HTTP API exists independently for the CLI, replication and third-party integrations; the
  UI calls services directly in-process.
- Large uploads use a plain multipart HTTP endpoint rather than the circuit, which is slow and
  size-limited for file transfer.
- A single cross-site scripting bypass in a server-rendered component exposes the whole circuit,
  which is why untrusted markup is isolated on a separate origin ([ADR-0012](ADR-0012-content-isolation.md)).
- The one bundled JavaScript library in version 1 (pdf.js; Mermaid joins it in a later phase) is
  the only npm-origin code; its transitive licence set is audited at the pinned version, which is
  the small residue of the licence-checking burden this decision otherwise avoids.
