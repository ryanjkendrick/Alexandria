# Security

Alexandria is designed for isolated networks, but it does not rely on isolation for security.
This document lists the controls built into the design.

## Network and transport

- All user traffic is HTTPS on Kestrel, with certificates from the organisation's internal
  certificate authority. HTTP is only offered as a redirect to HTTPS.
- Replication between sites uses **mutual TLS**: each site has a site certificate, and each peer is
  registered by issuing CA and subject, optionally pinned to a thumbprint. No shared passwords
  between sites.
- The inference host listens on a private interface and requires either mutual TLS or a per-site
  API key; it is never exposed to end users directly.
- The application makes **no outbound network calls** except to configured peers, the directory,
  the inference host and the database. There is no telemetry, update check, CDN or font download.
  All static assets are bundled.

## Authentication and sessions

- Directory authentication over LDAPS or Kerberos; local passwords hashed with PBKDF2-SHA256 and
  per-user salts (`Microsoft.AspNetCore.Identity` primitives, no third-party library).
- Cookie sessions with `HttpOnly`, `Secure`, `SameSite=Lax`, **host-only** (no `Domain`
  attribute), sliding expiry and server-side revocation. Host-only matters because the content
  host (below) must never receive the session cookie.
- Data-protection keys are stored per site in the data root and **protected with a certificate**
  from the organisation's PKI (`ProtectKeysWithCertificate`), not with DPAPI, so that a backup of
  the key ring is usable on replacement hardware. Nothing durable is encrypted with these keys
  except session cookies, anti-forgery tokens and content capabilities; a restore without the key
  ring therefore costs only active sessions. Secrets on disk (database password, directory service
  account, inference API key) live in a secrets file with filesystem permissions restricted to the
  service account, and are not encrypted with data-protection keys.
- Brute-force protection: progressive delays and lockout on local accounts; directory lockout
  policies apply to directory accounts.

## Authorisation

A single policy implementation decides every access (see
[identity-and-permissions.md](identity-and-permissions.md)). Blob URLs are never guessable public
links; every download is authorised against the referencing entity, never by hash alone. Project
existence is not revealed to non-members, including through key-collision notices. Search and
retrieval resolve eligibility through the current source entity at query time, so a lagging index
cannot return text under stale ownership.

## Content safety

The principle: **untrusted markup never enters the application's DOM, and nothing that renders it
holds the session.** Details are in [ADR-0012](decisions/ADR-0012-content-isolation.md) and the
document pipeline.

- Uploaded files are stored as opaque bytes and never executed or opened by an external program.
- Office, RTF and OpenDocument files are converted by generating HTML from a closed block model;
  no input HTML is sanitised, because none exists.
- Uploaded HTML and SVG are parsed by AngleSharp (spec-compliant HTML5 parser) and sanitised by
  HtmlSanitizer, both MIT. No in-tree sanitiser is written.
- All converted and uploaded markup, pdf.js and Mermaid are served from a **separate content host
  name** (not a port; browsers do not scope cookies by port) that carries no session cookie, and
  are displayed in `<iframe sandbox>` without `allow-same-origin`. Inert documents also run
  without `allow-scripts`; viewer frames allow scripts for Alexandria's bundled viewer code only.
  Access to content is granted by a short-lived, document-scoped **content capability** issued by
  the application after its own authorisation check; a blob hash on its own grants nothing.
- Two Content Security Policies are defined and tested in a real browser: a `default-src 'none'`
  policy for inert documents, and a viewer policy that permits only the bundled scripts, a
  blob-URL worker and capability-authenticated data requests. The application origin sends a
  nonce-based policy.
- Upload limits, media-type allow-lists and a pluggable scanning hook (`IUploadScanner`) are
  applied before storage.
- Extraction runs in a **disposable child process** with no database or network access, on both
  database providers, under wall-clock and memory limits enforced by the parent; a file that
  breaches them kills only that child and is quarantined. ZIP containers have entry and
  decompression-ratio limits; XML parsing prohibits DTDs and external entities.

## Assistant-specific controls

- Retrieval is permission-filtered before the model sees anything; the model has no tools and no
  network access.
- Conversation history is filtered on every turn by the user's **current** access: messages whose
  recorded retrieval scope includes a project the user can no longer access are excluded from
  query rewriting and prompt assembly, so the model never receives content from a revoked project
  even via history. The user still sees their own past messages, which are their retained record.
- Retrieved passages are marked as data in the prompt; the UI shows the sources used so a user can
  judge an answer. Prompt injection through documents can at worst produce a misleading answer, not
  an action.
- Conversations are private to their owner; the audit log records scope and cited sources, not
  question or answer text. Project-level "assistant review" is opt-in per conversation, limited to
  conversations scoped to exactly one project, and audited. Multi-project conversations are never
  reviewable, because free-text questions cannot be partitioned by project.

## Secrets and configuration

- Secrets are read from environment variables or the secrets file, never from the replicated
  settings table.
- The site certificate private key never replicates; peers exchange only CA, subject and
  optional thumbprints.

## Auditing

An append-only, replicated audit log records logins and failures, permission changes, project
creation, archive and deletion, page and document deletions, moves between projects, exports,
replication peer changes, incarnation changes (restore, seed, fence), model changes,
assistant-review opt-in and assistant queries (scope and cited sources). Audit entries are
visible to System Administrators and exportable.

## Supply chain

- Dependencies are few, pinned to exact versions, and listed with licences in
  [third-party-dependencies.md](third-party-dependencies.md). Bundled JavaScript (pdf.js,
  Mermaid) is audited with its transitive licence set at the pinned version.
- The offline bundle includes a manifest of every file with SHA-256 hashes and is signed, so an
  installation on an isolated network can be verified against the published hashes.
- Native `llama-server` binaries are built from a pinned llama.cpp commit by the bundle pipeline;
  the build is reproducible from the pinned commit.

## Operational hardening checklist

- Run the application, worker and inference host as dedicated service accounts with no interactive
  login; the extraction child runs under the worker's account with no additional privileges.
- Restrict the data root (database, blobs, keys, models) to those accounts.
- Place the database on the same host or a private network segment; require TLS to PostgreSQL
  when remote.
- Keep backups on separate storage with a copy offline (see
  [backup-and-disaster-recovery.md](backup-and-disaster-recovery.md)).
- Give the content host its own host name with its own certificate (or a certificate covering
  both names) and confirm in the browser that no application cookie accompanies content requests.
