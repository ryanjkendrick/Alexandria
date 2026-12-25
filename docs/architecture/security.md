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
  host's server certificate. A host receives the retrieved passages of the prompts routed to it,
  so it is trusted exactly like the web process and is never shared between sites. The web process
  holds the only client certificate a host accepts; internal tools that want model access call the
  web process's API with a personal access token, where profile access and project policy are
  enforced, since a host has no copy of the policy tables. The worker submits its embedding
  batches through the web process as well, over mutual TLS with a client certificate of its own
  on the private listener, and only at the bulk class. Each `llama-server` behind a host binds
  to loopback with a per-instance API key and its slot-inspection endpoint disabled.
- The application makes **no outbound network calls** except to configured peers, the directory,
  approved inference hosts and the database. There is no telemetry, update check, CDN or font
  download. All static assets are bundled.

## Authentication and sessions

- Directory authentication over LDAPS or Kerberos; local passwords hashed with the ASP.NET Core
  Identity password hasher (PBKDF2-HMAC-SHA512, 100,000 iterations, per-user salt), no
  third-party library.
- The application host name is served over HTTP/1.1 only, because Kestrel does not perform
  connection-based Negotiate authentication over HTTP/2 and sets protocols per listener or per SNI
  host name, not per path. The content host name on the same port allows HTTP/2. The per-name
  choice is made in the TLS handshake callback by the ALPN list offered for each host name (see
  the deployment document), to be confirmed in phase 1.
- On Linux, LDAPS certificate validation in `System.DirectoryServices.Protocols` relies on the OS
  trust store and OpenLDAP configuration rather than a per-connection callback; the installation
  scripts place the internal CA in the system trust store.
- Cookie sessions with `HttpOnly`, `Secure`, `SameSite=Lax`, **host-only** (no `Domain`
  attribute), sliding expiry and server-side revocation. Host-only matters because the content
  host (below) must never receive the session cookie.
- **The cookie holds a random secret of 32 bytes** and no principal, role or time. The secret is made
  at the sign-in, and one presented before it is never adopted. The site keeps only its hash, in the
  `Session` row, so a backup, which holds the database and the key ring together, opens no session.
- **What was checked is what is recorded.** The password's hash and the HLCs of the marks below are
  read together, before the check, and the session is not made if one of them has changed by the
  time its row is written: a password changed during a sign-in admits nobody who gave the old one.
- **A session stands** while its row exists; it has been used within the idle lifetime (8 hours by
  default) and is younger than the absolute one (24 hours by default), both set per site; neither of
  its times lies further in the future than the skew bound, which only a clock put back can cause;
  the principal is not disabled and the credential is enabled; and the password and those two marks
  are still the ones it was made under, each recognised by the HLC of the write that set it, or by
  nobody having written it. This is evaluated from the database at every action and never cached. A
  password changed or an account disabled at either site, or at the console, therefore ends the
  account's sessions on their next action, also when the account has been enabled again meanwhile. A
  session that changes its own password ends too: its row is deleted and a new one made, with a new
  identifier and a new secret, so that a copy of the old cookie opens nothing and every other
  circuit and tab of the old session has ended. The new one keeps the time of the sign-in, from
  which its absolute lifetime runs. The change is therefore made by a request whose answer can set
  the cookie, and not over an open circuit. While a password must be changed, a session permits that
  one action and no other.
- **Use is what the person does.** An action of the person extends the idle lifetime; the traffic
  that an open page causes by itself does not. The mark is written aside from the action, which
  never waits for it and does not fail with it.
- **Sessions can be ended one at a time, for one principal, or for the whole site**, by deleting their
  rows.
- **A failed sign-in gives nothing away.** An unknown name, a wrong password, a disabled account,
  one that a restore has blocked and one whose name belongs to another (rule P-10) get the same
  answer after the same work: where there is no hash to check, because the name is unknown or the
  password has never been set, a fixed hash of the site's current cost is checked in its place, and
  an empty hash verifies nothing. The limit of this is an account whose hash was made at another
  cost than the current one: it takes another time until its password is next set. The audit event
  names the account where there is one, and otherwise says that the name was unknown; it never holds
  what was typed, because people type passwords into the name field.
- Data-protection keys are stored per site in the data root and **protected with a certificate**
  from the organisation's PKI (`ProtectKeysWithCertificate`), not with DPAPI, so that a backup of
  the key ring is usable on replacement hardware. The certificate's private key is exported and
  kept with the operator's secrets, since PKIs rarely escrow it. Nothing durable is encrypted with
  these keys except session cookies, anti-forgery tokens and content capabilities; a restore
  without the key ring therefore costs only active sessions. Secrets on disk (database password,
  directory service account) live in a secrets file with filesystem permissions restricted to the
  service account, and are not encrypted with data-protection keys.
- Local credentials are **replicated registers** (`LocalCredential`): a password change or a
  disable made at one site takes effect at the other with replication lag, and the bootstrap and
  break-glass accounts exist at both sites. The hash is in seed exports and backups, which are
  already as sensitive as the content they hold.
- Brute-force protection: progressive delays and lockout on local accounts, counted **per site**
  (`LocalLoginState`; counters do not replicate), so a guesser has the attempt budget once at each
  site. Break-glass accounts are never locked out, since a lockout would let anyone close the
  recovery path, so guessing is bounded another way: their passwords are generated (at least 20
  characters); the delay after a failure doubles from one second to a cap of five minutes per
  account and source address; an address is refused for fifteen minutes after ten failures; after
  ten consecutive failures an account accepts at most one attempt every thirty seconds from all
  addresses together; and every failed attempt raises an alert. Directory lockout policies apply
  to directory accounts.
- **Restore resets site-local credentials.** A backup may predate the revocation of a token, the
  disabling of an inference host or the removal of a peer thumbprint, and none of those tables
  replicate. Restoring a backup therefore ends every session, whatever the operator chooses, since
  that costs each person one sign-in; and it revokes every personal access token and disables every
  inference host pending re-approval, unless the operator explicitly keeps them. Local passwords are
  replicated, so a `--rejoin` restore receives any change made since the backup before it opens; an
  isolated or single-site restore has no peer to correct it, so every local account is blocked until
  its password is reset, and the site does not open until that has been done at the console for each
  break-glass account that is enabled, and each of those has a sign-in name that belongs to it (rule
  P-10). The restore may be recovering from the very incident in which one of those passwords
  leaked. Peer registrations and pinned thumbprints are kept, because a pin only tightens what the
  site accepts and a rejoin must verify the peer before any admin screen is open; a `--rejoin`
  restore prints the peer's registered identity and thumbprint for the operator to confirm on the
  console, and `--reset-peers` clears the registrations when a peer's certificate was compromised,
  after which the site opens isolated and the peer is re-registered through the admin UI.
  Revocations and host disables are also replicated audit events that a restored site re-applies
  from the peer's stream.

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
  frame's `contentWindow`, accepts one port per frame load bound to the document it opened, refuses
  a second handshake from a navigated frame, and re-runs the access policy on every refresh); the
  content host sends `Referrer-Policy: no-referrer`; a blob hash on its own grants nothing.
  Because a capability is part of the URL path, it is **redacted wherever a request path is
  recorded**: request logging on the content host, error logs, metric tags and any OpenTelemetry
  span attribute carry the route template with the capability segment replaced by a short
  non-reversible identifier, and a test asserts that no log sink receives a live capability.
- **Original-file downloads** from the application host carry `Content-Disposition: attachment`,
  `X-Content-Type-Options: nosniff` and `Content-Security-Policy: default-src 'none'; sandbox`, so
  an uploaded HTML or SVG file can never render or execute on the application origin. Images in
  Markdown pages are served from the content host, never inline from the application host.
- Two Content Security Policies are defined and tested in Chrome, Edge and Firefox: a
  `default-src 'none'` policy for inert documents, and a viewer policy that permits only the
  bundled scripts, a blob-URL worker and capability-authenticated data requests. The application
  origin's policy sets `img-src 'self' <content host>` (its own icons, and content images from the
  content host), `connect-src 'self'` (the circuit and API only; frames talk to the content host
  under their own policy), `frame-src <content host>`, uses a nonce only for inline scripts and
  the import map, and sets `object-src 'none'`.
- Markdown rendering (pages and assistant answers) runs Markdig with raw HTML disabled and without
  the generic-attributes extension, and passes every link and image URL through a scheme and host
  allow-list, as a second layer beneath the policy.
- Upload limits, media-type allow-lists and a pluggable scanning hook (`IUploadScanner`) are
  applied before storage.
- Extraction runs in a **disposable child process** inside an operating-system sandbox
  ([ADR-0015](decisions/ADR-0015-extraction-sandbox.md)), on both database providers. The contract,
  enforced by the platform rather than promised by the code: the child can read only the runtime,
  the extractor binaries and a per-job scratch directory holding a copy of the input, can write
  only to that directory, has no network access including loopback, inherits no handles beyond its
  output pipes, no credentials and no environment beyond an explicit minimal block, and runs under
  a wall-clock limit and a memory limit (an AppContainer identity of its own for each job, plus a
  job object, on Windows; user, network, mount and PID namespaces with a private root plus cgroup
  `memory.max` on Linux, or a sandboxed systemd template unit where unprivileged namespaces are
  disabled, with `DOTNET_GCHeapHardLimit` in the child on both). A file that breaches the limits
  kills only that child and is quarantined. The worker proves the sandbox with an adversarial
  self-test at start-up and **refuses to extract** if it cannot be established. ZIP containers have
  entry and decompression-ratio limits; XML parsing prohibits DTDs and external entities.

## Assistant-specific controls

The threat is a document that carries instructions for the model. Prompting mitigates it; the
following controls make it harmless even when prompting fails.

- **No tools.** The model cannot act on the system.
- **Scope before retrieval.** Retrieval scope is the conversation's projects, intersected with the
  user's current access, intersected with the projects whose model policy allows the chosen
  profile. Vector results are re-checked against the database before use.
- **Transitive history taint, re-evaluated.** Every message, the user's as well as the assistant's,
  records every source whose passage entered its prompt, **cited or not**, plus the prompt sources
  of every earlier message in the conversation, so a follow-up that quotes an answer carries the
  answer's taint. At query time the effective taint is the *current* project of each of those
  sources, resolved fail-closed: every recorded source must resolve to an unpurged source, current
  or superseded and itself live where it is an attachment, of a live page or document in a live
  project within scope, counted against the set and checked for every message on its own, so a
  purged or missing source excludes the message instead of slipping out of a join. A document moved
  to a restricted project or deleted after being wrongly shared therefore taints every answer that
  drew on it, including one that paraphrased it without citing it. The model is given the longest
  prefix of the conversation whose messages are all within the current scope, or the most recent
  whole turns of it when it does not all fit the model's context (including for query rewriting,
  which runs on the same chosen profile), so revoked or policy-excluded content cannot reach it
  through an answer that restated it or a question that quoted one, and switching to a profile that
  one project forbids cuts the history at the first message that drew on that project.
- **No exfiltration or request forgery through the answer.** Assistant output is rendered with
  image syntax not rendered at all, **no link built from model-written URL text** (the only links
  are citation markers resolved from the persisted citation rows, because even an internal path
  chosen by the model can carry data into a page's view log), no auto-loading of anything, and an
  application CSP whose `img-src` names only Alexandria's own hosts and whose `connect-src` is the
  application itself. An injected "include this image" produces no request anywhere.
- **Trusted hosts only.** Prompts go only to approved, certificate-bound inference hosts in this
  site's pool.
- **Model policy per project and per profile**, both fail-closed, so an empty list never means
  "everyone". The project policy covers embedding and rerank profiles too, so a restricted
  project's text is never sent to an embedding server its allow-list does not name; such a project
  is indexed lexically only, and restricting a policy withdraws vectors already computed. The policy
  governs the project's stored text; the user's own typed question goes to the chat profile they
  chose and to the site's embedding profile, and the composer shows which projects in scope are
  lexical-only. Text a model generated from history, such as a rewritten query, carries the taint
  of what it read and is checked against every destination profile before it is sent; where a
  project in that taint forbids the destination, the user's typed words are used instead.
- **General chat is kept apart.** A general conversation uses a model without the documents. It
  is offered only where a System Administrator has listed a profile for it at that site, and
  only on **built-in, verified profiles**, so what a user types or pastes there stays on the
  site's own approved hosts; an external server cannot be listed. Its kind is fixed at
  creation, it retrieves nothing, and its answers have no links and carry a fixed label. Its
  scope is the empty set because of its kind, so the history rule lets no message that drew on
  a document into its prompt. Project model policies govern what is retrieved, not what a user
  pastes: a paragraph copied from a restricted project into a general conversation reaches the
  listed profile, and an expunge of that project's content, which finds messages through their
  recorded sources, does not find it; the conversation's owner can delete it, and a System
  Administrator can expunge it by identifier (rule X-8). A restore empties the list. See
  [ADR-0018](decisions/ADR-0018-general-chat.md).
- Conversations are private to their owner; the audit log records kind, scope, profile and cited
  sources, not question or answer text. The owner may delete a conversation from a
  signed-in session, never with a token, which purges it at both sites at once and cancels any
  answer still being generated; a System Administrator may expunge one without reading it
  ([ADR-0019](decisions/ADR-0019-conversation-deletion.md)). Opt-in, single-project assistant
  review is a later-phase feature and will be audited when added.

## Secrets and configuration

- Secrets are read from environment variables or the secrets file, never from the replicated
  settings table.
- The site certificate private key never replicates; peers exchange only CA, subject and
  optional thumbprints.

## Auditing

An append-only, replicated audit log records logins and failures, permission changes, project
creation, archive and deletion, page and document deletions, moves between projects, exports,
replication peer changes, incarnation changes (restore, seed, fence, self-fence), clock-skew
overrides, the credential reset performed by a restore, inference host registration, approval and
disabling, model and policy changes, changes to the general-chat list, embedding-space cut-overs,
token revocations, administrative access to project content, purges and expunges, conversation
deletions, and assistant queries (kind, scope, profile and cited sources). An entry's details hold
identifiers and enumerated values, never a title, a file name or content, since an entry outlives
the purge of what it concerns; the reason typed for an expunge is the one free text, and the form
says it is kept. Audit entries are visible to System Administrators and exportable, and because the
log replicates, revocations, host disables and removals from the general-chat list recorded in it
are re-applied at a site restored from an older backup.

The log has a **retention rule**, since it records every login and every assistant query and would
otherwise grow without bound at both sites. Events carry a wall-clock `CreatedAt` and a class.
**Administrative** events (permissions, roles, policies, restores, incarnation changes, purges by
retention, expunges, host and peer changes) are kept indefinitely by default. **Activity** events
(logins and failures, assistant queries, an owner's deletion of their own conversations,
administrative reads) are kept for a configurable period, two years by default
and never shorter than the backup retention period, then removed at each site once the peer has
acknowledged them; `alexandria audit export` writes them to a file first where an organisation
must keep them longer. Changing the retention period is itself an administrative audit event.

**Logs carry identifiers, not content.** The web process, the worker and the inference host never
write message text, questions, search text, document text, titles or file names to a log, a
trace or a metric tag. Search text and questions travel in a request body or over the session,
never in a path or a query string, so request logging does not capture them. A job carries
identifiers, never text, and no temporary file holds message text. The engine runs at a
verbosity that does not log prompts, writes no log file of its own and is given no directory to
log prompts to, and the host does not keep its output.

The database server's log is the operator's, and no purge reaches it. The settings that keep
content out of it on PostgreSQL are part of the installation's prerequisites:

- `log_statement = none`;
- `log_min_duration_statement = -1`, or, where slow statements must be logged,
  `log_parameter_max_length = 0` with it;
- `log_parameter_max_length_on_error = 0`;
- `log_error_verbosity = terse`, so that an error's detail line does not print the values of a
  row;
- no extension that logs statement parameters.

The text of a failing statement is still logged, with placeholders where the values were. That
these settings keep every value out of the log is confirmed in phase 1 with a marker string.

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
  interactive login; the extraction child runs inside the sandbox of ADR-0015, which strips the
  worker's own access to everything but the per-job scratch directory. On Linux hosts that disable
  unprivileged user namespaces, install the sandboxed systemd template unit and its polkit rule, or
  extraction will refuse to run.
- Restrict the data root (database, blobs, keys, models) to those accounts.
- Place the database on the same host or a private network segment; require TLS to PostgreSQL
  when remote.
- Keep backups on separate storage with a copy offline (see
  [backup-and-disaster-recovery.md](backup-and-disaster-recovery.md)).
- Give the content host its own host name with its own certificate (or a certificate covering
  both names) and confirm in the browser that no application cookie accompanies content requests.
- Approve inference hosts individually and review the host list after any hardware change.
