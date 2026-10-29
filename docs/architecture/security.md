# Security

Alexandria is designed for isolated networks, but it does not rely on isolation for security.
This document lists the controls built into the design.

## Network and transport

- All user traffic is HTTPS on Kestrel, with certificates from the organisation's internal
  certificate authority. HTTP is only offered as a redirect to HTTPS.
- Replication between sites uses **mutual TLS**: each site has a site certificate, and each peer is
  registered with the thumbprint it must present. No shared passwords between sites.
- The inference host listens on a private interface and requires either mutual TLS or a per-site
  API key; it is never exposed to end users directly.
- The application makes **no outbound network calls** except to configured peers, the directory,
  the inference host and the database. There is no telemetry, update check, CDN or font download.
  All static assets are bundled.

## Authentication and sessions

- Directory authentication over LDAPS or Kerberos; local passwords hashed with PBKDF2-SHA256 and
  per-user salts (`Microsoft.AspNetCore.Identity` primitives, no third-party library).
- Cookie sessions with `HttpOnly`, `Secure`, `SameSite=Lax`, sliding expiry and server-side
  revocation.
- Data-protection keys are stored per site in the data root (encrypted at rest with DPAPI on
  Windows or a configured key file on Linux) and are included in backups.
- Brute-force protection: progressive delays and lockout on local accounts; directory lockout
  policies apply to directory accounts.

## Authorisation

A single policy implementation decides every access (see
[identity-and-permissions.md](identity-and-permissions.md)). Blob URLs are never guessable public
links; every download is authorised. Project existence is not revealed to non-members.

## Content safety

- Uploaded files are stored as opaque bytes and never executed or opened by an external program.
- Converted HTML (from DOCX, RTF, Markdown, HTML uploads) is produced by Alexandria's own
  renderers and passed through an allow-list sanitiser; scripts, event handlers, external resource
  references and `javascript:` URLs are removed. SVG uploads are sanitised the same way.
- Converted content is rendered inside a sandboxed container with a strict Content Security Policy
  (`default-src 'self'`, no inline scripts, `frame-ancestors 'self'`).
- Upload limits, media-type allow-lists and a pluggable scanning hook (`IUploadScanner`) are
  applied before storage.
- Extraction runs with time and memory budgets per document so malformed files cannot exhaust
  the ingestion worker.

## Assistant-specific controls

- Retrieval is permission-filtered before the model sees anything; the model has no tools and no
  network access.
- Retrieved passages are marked as data in the prompt; the UI shows the sources used so a user can
  judge an answer. Prompt injection through documents can at worst produce a misleading answer, not
  an action.
- Conversations are private to their owner; administrators can see usage metrics but not
  conversation content unless a project-level policy enables review and the audit log records it.

## Secrets and configuration

- Secrets (database password, directory service account, inference API key, site certificate key)
  are read from environment variables or a secrets file with restricted permissions, never from
  the replicated settings table.
- The site certificate private key never replicates; peers exchange only thumbprints.

## Auditing

An append-only, replicated audit log records logins and failures, permission changes, project
creation and deletion, page and document deletions, exports, replication peer changes, model
changes and assistant queries (question text and cited sources, not the answer). Audit entries
are visible to System Administrators and exportable.

## Supply chain

- Dependencies are few, pinned to exact versions, and listed with licences in
  [third-party-dependencies.md](third-party-dependencies.md).
- The offline bundle includes a manifest of every file with SHA-256 hashes and is signed, so an
  installation on an isolated network can be verified against the published hashes.
- Native `llama-server` binaries are built from a pinned llama.cpp commit by the bundle pipeline;
  the build is reproducible from the pinned commit.

## Operational hardening checklist

- Run the application and inference host as dedicated service accounts with no interactive login.
- Restrict the data root (database, blobs, keys, models) to those accounts.
- Place the database on the same host or a private network segment; require TLS to PostgreSQL
  when remote.
- Keep backups on separate storage with a copy offline (see
  [backup-and-disaster-recovery.md](backup-and-disaster-recovery.md)).
