# ADR-0012: Untrusted markup is isolated on a separate host, never sanitised in-tree

**Status:** Accepted
**Date:** 2026-10-29 (revised the same day after review)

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
3. **Separate origin by port.** Rejected on review: a different port is a different browser
   origin for scripts, but cookies are not scoped by port, so the session cookie would still
   accompany requests to the content port.
4. **Generate HTML from a closed block model for converted formats; parse and sanitise only
   genuinely uploaded markup with AngleSharp and HtmlSanitizer; serve all of it, plus pdf.js and
   Mermaid, from a separate content host name that never receives the session cookie, authorised
   by short-lived document-scoped capabilities, displayed in `<iframe sandbox>` without
   `allow-same-origin`, with distinct policies for inert documents and for viewer code.**

## Decision

Option 4. Two MIT dependencies (AngleSharp, HtmlSanitizer) are accepted as an explicit exception
to the "implement in-tree" preference, because the policy's purpose is to limit risk and an
in-tree sanitiser would increase it. The content host name is a configuration requirement; the
application cookie is host-only; the installation scripts set both up and the test suite verifies
in a real browser that no application cookie reaches the content host, that a blob hash alone
grants nothing, and that the two frame policies load a PDF, highlight a citation and render
Mermaid while denying access to the session and API.

## Consequences

- Even a sanitiser bypass cannot reach the session, the circuit or the API; the damage is limited
  to the sandboxed frame, which holds only a capability for the one document being viewed.
- Office and RTF conversion never touches input HTML: the renderer can only emit the elements
  the block model knows.
- Inert documents run with no script permission at all; viewer frames permit only Alexandria's
  bundled viewer scripts under a policy that names them explicitly. Uploaded content never
  executes as script in either.
- Markdown pages, rendered by Markdig with raw HTML disabled, remain in the application DOM; their
  Mermaid blocks render in a viewer frame with Mermaid's strict security level.
- Deployments need the extra host name and a certificate that covers it; a single-host mode is
  not offered because it would reopen the risk silently.
- The application origin can use a strict nonce-based Content Security Policy without exceptions
  for viewer scripts.
