# ADR-0012: Untrusted markup is isolated on a separate host, never sanitised in-tree

**Status:** Accepted
**Date:** 2026-10-29 (revised the same day after review)

## Context

Alexandria shows user-supplied content in the browser: converted Office and RTF files, uploaded
HTML and SVG, Markdown (with Mermaid diagrams in a later phase), and PDFs. The UI is Blazor with interactive server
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
   genuinely uploaded markup with AngleSharp and HtmlSanitizer; serve all of it, plus pdf.js (and
   later Mermaid), from a separate content host name that never receives the session cookie, authorised
   by short-lived document-scoped capabilities, displayed in `<iframe sandbox>` without
   `allow-same-origin`, with distinct policies for inert documents and for viewer code.**

## Decision

Option 4. Two MIT dependencies (AngleSharp, HtmlSanitizer) are accepted as an explicit exception
to the "implement in-tree" preference, because the policy's purpose is to limit risk and an
in-tree sanitiser would increase it. The content host name is a configuration requirement; the
application cookie is host-only; the installation scripts set both up and the test suite verifies
in a real browser that no application cookie reaches the content host, that a blob hash alone
grants nothing, and that the two frame policies load a PDF with range requests, load a DOCX
reading view with extracted images, highlight a citation (including the quoted-text fallback),
refresh a capability once per frame load and refuse a second handshake, while denying access to
the session and API (Mermaid rendering joins the suite in the phase that adds it).

## Consequences

- Even a sanitiser bypass cannot reach the session, the circuit or the API; the damage is limited
  to the sandboxed frame, which holds only a capability for the one document being viewed.
- The capability is a URL path prefix so that inert documents, which run no script, can reference
  their images by relative URL; the content host sends `Referrer-Policy: no-referrer`. Because a
  sandboxed viewer frame has an opaque origin, the parent cannot address it by origin: the viewer
  posts one end of a `MessageChannel` to the parent on load, the parent verifies the sender is the
  frame's own `contentWindow`, accepts one port per frame load bound to the opened document and
  refuses a second handshake (a navigated frame still reports the same `contentWindow`), re-runs
  the access policy on every refresh, and refreshed capabilities travel over that private channel;
  pdf.js uses a custom range transport so later range requests carry the latest capability and
  opens external links in a new window, never by navigating the frame.
- Assistant answers contain no link built from model-written URL text; the citation markers,
  resolved from persisted citation rows, are the only links, because even an internal path chosen
  by the model can carry data into a page's view log.
- Original-file downloads from the application host are served with `Content-Disposition:
  attachment`, `nosniff` and a sandboxing CSP, so an uploaded HTML or SVG never executes on the
  application origin; page images, including SVG, are served from the content host.
- Assistant answers do not render image syntax at all, since the model cannot produce a valid
  capability and an image would only ever be a request-forgery or exfiltration vector.
- Viewer frames have an opaque origin, so their scripts, worker and data are cross-origin fetches:
  the content host answers viewer assets and capability-scoped data with permissive CORS headers
  and exposes the range headers pdf.js needs. Whether `'self'` matches inside an opaque frame and
  whether blob-URL workers construct there is browser-dependent and is verified in Chrome, Edge and
  Firefox by the test suite, with an explicit-origin policy as the fallback.
- Markdown in the application DOM (pages and assistant answers) is rendered without raw HTML and
  without generic attributes, with link and image URLs passed through a scheme and host allow-list,
  and the application CSP restricts images and connections to Alexandria's own hosts; this is what
  stops an injected answer from exfiltrating retrieved content.
- Office and RTF conversion never touches input HTML: the renderer can only emit the elements
  the block model knows.
- Inert documents run with no script permission at all; viewer frames permit only Alexandria's
  bundled viewer scripts under a policy that names them explicitly. Uploaded content never
  executes as script in either.
- Markdown pages remain in the application DOM under the rules above; Mermaid is a later-phase
  feature and, when added, renders in a viewer frame with Mermaid's strict security level.
- Deployments need the extra host name and a certificate that covers it; a single-host mode is
  not offered because it would reopen the risk silently.
- The application origin can use a strict nonce-based Content Security Policy without exceptions
  for viewer scripts.
