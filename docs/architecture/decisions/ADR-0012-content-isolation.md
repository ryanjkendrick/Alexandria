# ADR-0012: Untrusted markup is isolated on a separate origin, never sanitised in-tree

**Status:** Accepted
**Date:** 2026-10-29

## Context

Alexandria shows user-supplied content in the browser: converted Office and RTF files, uploaded
HTML and SVG, Markdown with Mermaid diagrams, and PDFs. The UI is Blazor with interactive server
rendering, where a single cross-site scripting bypass gives an attacker the victim's SignalR
circuit and therefore every in-process operation the victim may perform, across every project
they can read. That would defeat the project-scoped permission model entirely. .NET has no HTML5
parser in the base class library, and hand-written sanitisers are a well-known source of
vulnerabilities (mutation XSS, parser differentials, namespace tricks).

## Options considered

1. **In-tree allow-list sanitiser, output placed in the application DOM.** Fewest dependencies;
   highest blast radius on failure.
2. **Third-party sanitiser (AngleSharp plus HtmlSanitizer), output in the application DOM.**
   Much better parsing, but a bypass still reaches the circuit.
3. **Generate HTML from a closed block model for converted formats; parse and sanitise only
   genuinely uploaded markup with AngleSharp and HtmlSanitizer; serve all of it, plus pdf.js and
   Mermaid, from a separate content origin without session cookies, displayed in
   `<iframe sandbox>` without `allow-same-origin`.**

## Decision

Option 3. Two MIT dependencies (AngleSharp, HtmlSanitizer) are accepted as an explicit exception
to the "implement in-tree" preference, because the policy's purpose is to limit risk and an
in-tree sanitiser would increase it. The content origin is a configuration requirement (second
host name or port) and the installation scripts set it up.

## Consequences

- Even a sanitiser bypass cannot reach the session, the circuit or the API; the damage is limited
  to the sandboxed frame.
- Office and RTF conversion never touches input HTML: the renderer can only emit the elements
  the block model knows.
- Markdown pages, rendered by Markdig with raw HTML disabled, remain in the application DOM; their
  Mermaid blocks render in the content frame with Mermaid's strict security level.
- Deployments need the extra origin; a single-origin mode is not offered because it would reopen
  the risk silently.
- The application origin can use a strict nonce-based Content Security Policy without exceptions
  for viewer scripts.
