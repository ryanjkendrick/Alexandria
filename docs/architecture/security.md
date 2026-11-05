# Security

Alexandria is designed for isolated networks, but it does not rely on isolation for security.
This document lists the controls built into the design.

## Network and transport

- All user traffic is HTTPS on Kestrel, with certificates from the organisation's internal
  certificate authority. HTTP is only offered as a redirect to HTTPS.
- Replication between sites uses **mutual TLS**: each site has a site certificate, and each peer is
  registered by issuing CA and subject, optionally pinned to a thumbprint. No shared passwords
  between sites. When replication shares port 443 with users, client certificates are requested
  only on the replication host name (per-SNI), so browsers are never prompted for one.
- **Inference hosts** authenticate to the web process with **per-host client certificates**; there
  is no shared per-site key. A new host is disabled until a System Administrator approves it, which
  binds its address to its certificate; the router connects only to that address and verifies the
  host's server certificate. A host receives the retrieved passages of every prompt routed to it,
  so it is trusted exactly like the web process and is never shared between sites. Internal tools
  that want to call a host use a separate administrator-issued credential subject to the same
  profile access rules.
- The application makes **no outbound network calls** except to configured peers, the directory,
  approved inference hosts and the database. There is no telemetry, update check, CDN or font
  download. All static assets are bundled.

## Authentication and sessions

- Directory authentication over LDAPS or Kerberos; local passwords hashed with the ASP.NET Core
  Identity password hasher (PBKDF2-HMAC-SHA512, 100,000 iterations, per-user salt), no
  third-party library.
- The Negotiate single sign-on endpoint is pinned to HTTP/1.1, because Kestrel does not perform
  connection-based authentication over HTTP/2.
- On Linux, LDAPS certificate validation in `System.DirectoryServices.Protocols` relies on the OS
  trust store and OpenLDAP configuration rather than a per-connection callback; the installation
  scripts place the internal CA in the system trust store.
- Cookie sessions with `HttpOnly`, `Secure`, `SameSite=Lax`, **host-only** (no `Domain`
  attribute), sliding expiry and server-side revocation. Host-only matters because the content
  host (below) must never receive the session cookie.
- Data-protection keys are stored per site in the data root and **protected with a certificate**
  from the organisation's PKI (`ProtectKeysWithCertificate`), not with DPAPI, so that a backup of
  the key ring is usable on replacement hardware. The certificate's private key is exported and
  kept with the operator's secrets, since PKIs rarely escrow it. Nothing durable is encrypted with
  these keys except session cookies, anti-forgery tokens and content capabilities; a restore
  without the key ring therefore costs only active sessions. Secrets on disk (database password,
  directory service account) live in a secrets file with filesystem permissions restricted to the
  service account, and are not encrypted with data-protection keys.
- Brute-force protection: progressive delays and lockout on local accounts; directory lockout
  policies apply to directory accounts.

## Authorisation

A single policy implementation decides every access (see
[identity-and-permissions.md](identity-and-permissions.md)). Blob URLs are never guessable public
links; every download is authorised against the referencing entity, never by hash alone. Project
existence is not revealed to non-members; a project-key collision notice says only that the key
was taken. Search and retrieval resolve eligibility through the current source entity at query
time and re-check vector results against the database, so a lagging index cannot return text under
stale ownership. System Administrators implicitly hold Admin on every project; every such access to
project content is audited as administrative access.

## Content safety

The principle: **untrusted markup never enters the application's DOM, and nothing that renders it
holds the session.** Details are in [ADR-0012](decisions/ADR-0012-content-isolation.md) and the
document pipeline.

- Uploaded files are stored as opaque bytes and never executed or opened by an external program.
- Office, RTF and OpenDocument files are converted by generating HTML from a closed block model;
  no input HTML is sanitised, because none exists.
- Uploaded HTML and SVG are parsed by AngleSharp (spec-compliant HTML5 parser) and sanitised by
  HtmlSanitizer, both MIT. No in-tree sanitiser is written.
- All converted and uploaded markup, pdf.js and (later) Mermaid are served from a **separate
  content host name** (not a port; browsers do not scope cookies by port) that carries no session
  cookie, and are displayed in `<iframe sandbox>` without `allow-same-origin`. Inert documents also
  run without `allow-scripts`; viewer frames allow scripts for Alexandria's bundled viewer code
  only. Access to content is granted by a short-lived, document-scoped **content capability** used
  as a path prefix, issued by the application after its own authorisation check and refreshed over
  a `MessageChannel` that the viewer frame itself hands to the parent (the parent verifies the
  frame's `contentWindow` before using it, since an opaque-origin frame cannot be targeted by
  origin); the content host sends `Referrer-Policy: no-referrer`; a blob hash on its own grants
  nothing.
- **Original-file downloads** from the application host carry `Content-Disposition: attachment`,
  `X-Content-Type-Options: nosniff` and `Content-Security-Policy: default-src 'none'; sandbox`, so
  an uploaded HTML or SVG file can never render or execute on the application origin. Images in
  Markdown pages are served from the content host, never inline from the application host.
- Two Content Security Policies are defined and tested in Chrome, Edge and Firefox: a
  `default-src 'none'` policy for inert documents, and a viewer policy that permits only the
  bundled scripts, a blob-URL worker and capability-authenticated data requests. The application
  origin's policy restricts `img-src` and `connect-src` to the application and content hosts, uses
  a nonce only for inline scripts and the import map, and sets `object-src 'none'`.
- Markdown rendering (pages and assistant answers) runs Markdig with raw HTML disabled and without
  the generic-attributes extension, and passes every link and image URL through a scheme and host
  allow-list, as a second layer beneath the policy.
- Upload limits, media-type allow-lists and a pluggable scanning hook (`IUploadScanner`) are
  applied before storage.
- Extraction runs in a **disposable child process** with no database or network access, on both
  database providers, under a wall-clock limit and a memory limit (job object on Windows, cgroup
  `memory.max` plus `DOTNET_GCHeapHardLimit` on Linux); a file that breaches them kills only that
  child and is quarantined. ZIP containers have entry and decompression-ratio limits; XML parsing
  prohibits DTDs and external entities.

## Assistant-specific controls

The threat is a document that carries instructions for the model. Prompting mitigates it; the
following controls make it harmless even when prompting fails.

- **No tools.** The model cannot act on the system.
- **Scope before retrieval.** Retrieval scope is the conversation's projects, intersected with the
  user's current access, intersected with the projects whose model policy allows the chosen
  profile. Vector results are re-checked against the database before use.
- **Transitive history taint, re-evaluated.** Every message records the projects whose passages
  entered its prompt plus the taint of every earlier message in that prompt. At query time the
  effective taint also includes the *current* project of every cited source, and messages citing a
  deleted source are excluded, so a document moved to a restricted project or deleted after being
  wrongly shared taints the history that drew on it. Only messages whose effective taint is within
  the current scope are given to the model (including to query rewriting, which runs on the same
  chosen profile), so revoked or policy-excluded content cannot reach it through an answer that
  restated it, and switching to a profile that one project forbids excludes that project's history
  as well as its passages.
- **No exfiltration or request forgery through the answer.** Assistant output is rendered with
  image syntax not rendered at all, links limited to internal page and document targets, no
  auto-loading of anything, and an application CSP whose `img-src` and `connect-src` name only
  Alexandria's own hosts. An injected "include this image" produces no request anywhere.
- **Trusted hosts only.** Prompts go only to approved, certificate-bound inference hosts in this
  site's pool.
- **Model policy per project and per profile**, both fail-closed, so an empty list never means
  "everyone".
- Conversations are private to their owner; the audit log records scope, profile and cited
  sources, not question or answer text. Opt-in, single-project assistant review is a later-phase
  feature and will be audited when added.

## Secrets and configuration

- Secrets are read from environment variables or the secrets file, never from the replicated
  settings table.
- The site certificate private key never replicates; peers exchange only CA, subject and
  optional thumbprints.

## Auditing

An append-only, replicated audit log records logins and failures, permission changes, project
creation, archive and deletion, page and document deletions, moves between projects, exports,
replication peer changes, incarnation changes (restore, seed, fence, self-fence), inference host
registration and approval, model and policy changes, administrative access to project content, and
assistant queries (scope, profile and cited sources). Audit entries are visible to System
Administrators and exportable.

## Supply chain

- Dependencies are few, pinned to exact versions, and listed with licences in
  [third-party-dependencies.md](third-party-dependencies.md). Bundled JavaScript (pdf.js) is
  audited with its transitive licence set at the pinned version.
- Hardware vendor runtimes that the engine loads (the CUDA runtime and cuBLAS) are a documented
  exception class in the dependency policy, redistributed under the vendor's terms or supplied by
  the operator at install time; see the dependency document.
- The offline bundle includes a manifest of every file with SHA-256 hashes and is signed, so an
  installation on an isolated network can be verified against the published hashes.
- Native `llama-server` binaries are built from a pinned llama.cpp commit by the bundle pipeline;
  the build is reproducible from the pinned commit.

## Operational hardening checklist

- Run the application, worker and inference hosts as dedicated service accounts with no
  interactive login; the extraction child runs under the worker's account with no additional
  privileges.
- Restrict the data root (database, blobs, keys, models) to those accounts.
- Place the database on the same host or a private network segment; require TLS to PostgreSQL
  when remote.
- Keep backups on separate storage with a copy offline (see
  [backup-and-disaster-recovery.md](backup-and-disaster-recovery.md)).
- Give the content host its own host name with its own certificate (or a certificate covering
  both names) and confirm in the browser that no application cookie accompanies content requests.
- Approve inference hosts individually and review the host list after any hardware change.
