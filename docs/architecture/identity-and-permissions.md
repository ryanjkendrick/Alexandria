# Identity and Permissions

## Identity providers

Authentication is abstracted behind `IIdentityProvider`. A deployment enables one or more
providers; each resolves a login to a `Principal` with a stable `ExternalId` and the set of
directory groups the user belongs to.

| Provider | Mechanism | Status |
|----------|-----------|--------|
| Active Directory (LDAP) | Username and password form; LDAP bind over LDAPS using `System.DirectoryServices.Protocols` (cross-platform); group membership read from `tokenGroups` (which returns SIDs, resolved to group principals and cached) for full nested expansion | Version 1 |
| Active Directory (Kerberos single sign-on) | ASP.NET Core Negotiate authentication (`Microsoft.AspNetCore.Authentication.Negotiate`); the application host name is served over HTTP/1.1 only (Kestrel sets protocols per listener or per SNI host name, not per path), which Blazor's WebSocket circuit uses in any case; works on Windows and on Linux with a keytab; falls back to the LDAP form when the browser cannot negotiate | Version 1 |
| Local accounts | Password hashed with the ASP.NET Core Identity hasher (PBKDF2-HMAC-SHA512); intended for bootstrap, break-glass administration and small installs without a directory | Version 1 |
| OpenID Connect | `Microsoft.AspNetCore.Authentication.OpenIdConnect`; covers AD FS, Keycloak, Entra ID and similar | Planned |
| SAML 2.0 | Only if required; no permissive, maintained .NET library is adopted yet | Not planned |

Design points:

- `ExternalId` for AD is the `objectGUID`, not the username, so renames do not create duplicate
  principals. The `Principal.Id` of a directory user or group is **derived** from
  `(IdentityProvider, Realm, ExternalId)` rather than generated at the origin site, so two sites
  that first see the same person while disconnected create the same row and every membership or
  conversation created at either site references one identity; on reconnection the duplicate
  `Create` changes are idempotent. `Realm` is the canonical domain name, so the provider namespace
  is the same at every site. Group principals also store their SID.
- A name that the directory gives is cleaned before it is stored (rule R-9): what the two databases
  cannot both keep becomes U+FFFD. The cleaned name is the one compared with the stored name, so that
  a synchronisation does not write it again each cycle. An identifier is never changed, and one that
  would need it is refused.
- Multi-domain forests: the LDAP provider is configured per domain (or against a global catalogue
  for lookups), and `tokenGroups` SIDs from trusted domains are resolved through the configured
  domain list. Users from untrusted domains cannot log in.
- Group membership is captured at login and refreshed by a periodic directory sync job so that
  removals from a group take effect within a bounded time even without a fresh login. The refresh
  interval is configurable (default 15 minutes) and a session can be forced to re-evaluate. The
  cache is **site-local** (each site talks to its own domain controller); only local group
  membership and role mappings replicate.
- Directory groups can be mapped to Alexandria roles (for example `ALEXANDRIA-ADMINS` to System
  Administrator, or a project group to Editor on that project). System-role mappings and directly
  held system roles are `RoleAssignment` rows; project-role mappings are `ProjectMembership` rows
  naming the group principal. Both are replicated.
- A local account is signed in to by its **sign-in name**, a register of its replicated credential.
  Letters, digits, dots, hyphens and underscores only, so that a directory name, which carries `@`
  or a backslash, is never taken for one, and never in the form of a UUID. A site refuses a name
  that is taken. Where two sites gave one name to two accounts while apart, the name belongs to the
  one whose name was written with the lower HLC. That is most often the account that was given it
  first, but not always: a slow clock, or a rename away and back, can give it to the later one,
  which may even be disabled. What holds in every case is that both sites name the same account, and
  that no write made after they have exchanged takes a name away from the account that has it. The
  other account cannot be signed in to by the name until an administrator renames one of them, or
  the console gives it another; the administration pages at both sites show that it is waiting, and
  whether it is a break-glass account (rule P-10). An account that is disabled is not shown as
  waiting, and is again if it is enabled: where both accounts turn out to be one person's, an
  administrator settles it by disabling the one that is not kept, after it has given the name up if
  the name belongs to it.
- Sessions use ASP.NET Core cookie authentication with the data-protection keys stored per site.
  The cookie holds a random secret and nothing else; what it stands for is a site-local `Session` row
  ([security.md](security.md#authentication-and-sessions)). A user who switches site addresses
  therefore logs in again (or is signed in silently by Kerberos).
- API access for scripts uses personal access tokens scoped to a user, stored hashed, issued by
  and valid at one site.

### Single sign-on flow

Negotiate authentication is not performed over the Blazor WebSocket. The flow is:

1. The browser loads the login page. A small script probes `/auth/sso`, an endpoint that requires
   Negotiate.
2. If the browser holds a Kerberos ticket for the site's service principal name, the probe
   succeeds, the server resolves the principal and group SIDs, issues the session cookie and
   redirects into the application.
3. If the probe fails (no ticket, browser not configured for the site's address, or the directory
   is unreachable), the login form is shown for LDAPS or local login.

Each site has its own address and therefore its own service principal name (`HTTP/site-a.example`
and `HTTP/site-b.example`) registered on the service account, and both addresses must be in the
browsers' trusted-for-Negotiate list (Intranet zone on Windows, `AuthServerAllowlist` or
`network.negotiate-auth.trusted-uris` on other browsers). One shared name resolving to a different
site per subnet is not supported: a service principal name belongs to one account and sessions
and content capabilities are issued by one site. The deployment guide covers this.

### Directory availability

A site that cannot reach a domain controller cannot authenticate directory users. To meet the
requirement that each site keeps working when the inter-site link is down, **each site's subnet
must have a reachable domain controller**, with Active Directory Sites and Services configured so
that clients and Alexandria on each subnet prefer the local controller. This is a deployment
prerequisite, listed in [deployment-and-hardware.md](deployment-and-hardware.md).

If the directory is nevertheless unreachable from a site:

- existing sessions continue, using the cached group membership until it expires (configurable;
  default 24 hours), after which the session is signed out;
- personal access tokens of directory users stop working at the same point: a token is evaluated
  with its principal's cached groups, and once those have expired it is refused, not evaluated
  on direct grants alone;
- new Kerberos and LDAPS logins fail with a clear "directory unavailable" message; no directory
  password is ever cached by Alexandria;
- local accounts flagged break-glass continue to work, at both sites: local credentials
  replicate, so the account and its current password exist wherever the link last carried them;
- the directory sync job skips its cycle and the dashboard shows the directory as unreachable.

## Authorisation model

### Roles

| Scope | Role | Capabilities |
|-------|------|--------------|
| System | **System Administrator** | Everything: sites, replication, models, identity configuration, inference host approval, and implicit Admin on all projects. Each access to project content under this implicit grant is audited as administrative access. |
| System | **Project Creator** | Can create projects (becomes Admin of what they create). |
| Project | **Admin** | Manage members and roles, project settings, archive or delete project, export. |
| Project | **Editor** | Create, edit, move, delete any page or document in the project; restore revisions. |
| Project | **Contributor** | Create pages and upload documents; edit pages and documents they created; comment. |
| Project | **Viewer** | Read pages and documents; download; use the assistant over the project. |

Project visibility adds one shortcut: an `Internal` project grants `Viewer` to every authenticated
user without explicit membership. `Private` projects require membership.

Project lifecycle: **archive** hides a project from navigation and search defaults while keeping it
readable to members; **delete** is a tombstone that makes the project and all its contents
inaccessible, reversible by a System Administrator until it is purged. A purge is a replicated,
final operation issued by retention once the peer has acknowledged the delete and the minimum age
has passed, or at once by an explicit, audited expunge. A deleted project keeps its key until then.

### Resolution

```
effectiveRole(user, project) = max(
    role of direct membership of user,
    roles of memberships held by any group the user belongs to (directly or nested),
    Viewer if project.Visibility == Internal,
    Admin if user is System Administrator
)
```

The set of accessible projects for a user is computed per **action** (a page navigation, a search,
an assistant turn, an API call), not per HTTP request, because in Blazor interactive server
rendering most actions travel over one long-lived circuit rather than as new requests. The result
is cached in memory per session and invalidated on any local or replicated change to
`ProjectMembership`, `LocalGroupMembership`, `RoleAssignment`, `Principal` (including
`IsDisabled`), `Project` (visibility, archive, delete and restore registers) or the directory group
cache, so a revocation, a project made private or a withdrawn administrator mapping takes effect on
the user's next action without a new login. Every page and document action runs the project
liveness check through the same policy, not only search. Whether the session itself still stands is
no part of this cache: it is read from the database at every action, so that a changed password or a
disabled account counts at once, whichever process or site wrote it.
For API calls authenticated by a personal access token, the token's `Scopes` are intersected with
the principal's effective role inside the same evaluation. General chat needs a scope of its
own, which no token has unless it was issued with it. The output is `AccessibleProjectIds`
with the role for each. Every query that returns content carries this set as a predicate. There is
one implementation, `ProjectAccessPolicy` in `Alexandria.Core`, used by the UI, the HTTP API,
search and the assistant; nothing else decides access.

### Where enforcement happens

| Path | Enforcement |
|------|-------------|
| Page and document pages in the UI | ASP.NET Core authorisation policy before rendering. |
| HTTP API | Same policy via endpoint filters. A caller who is not a member receives `404`, so that a project's existence is not revealed; `403` goes only to a member who lacks the role. |
| Blob download | Blob URLs are never public and never keyed by hash alone: a download is authorised against the referencing document, attachment or page, then streamed. Because blobs are deduplicated across projects, the hash is not evidence of access. The upload path never reveals whether a hash already exists to the uploader beyond "stored". |
| Search | The current, live-source predicate in [data-model.md](data-model.md#search-eligibility): active generation, current revision or version, not deleted, and `project.Id IN AccessibleProjectIds`, all resolved through the source entity at query time; vector candidates are pre-filtered in memory, over-fetched, and re-checked against the database until *k* verified results (or a bound) before any text is returned. |
| Assistant | Retrieval scope is `conversationScope ∩ AccessibleProjectIds ∩ {projects whose model policy allows the chosen profile}`, evaluated at the time of each message. Earlier messages, the user's as well as the assistant's, are included only if their effective taint (the **current** projects of every source that entered their prompt or any earlier prompt in the conversation, cited or not, resolved fail-closed so that a purged or missing prompt source excludes the message) is within that scope; every message is checked on its own and the model receives the longest eligible prefix (its most recent whole turns when it does not all fit the context), so revoked or policy-excluded content never reaches it through history or through a follow-up that quoted an answer. The user still sees all their own messages. Model policies are fail-closed and apply to embedding and rerank profiles as well as chat. A general conversation's scope is the empty set because of its kind, and it retrieves nothing; it may use only built-in, verified profiles that the site lists for general chat and that are not withheld from the user, who needs no project membership for it ([ADR-0018](decisions/ADR-0018-general-chat.md)). |
| Moves | Moving a page or document to another project requires Editor on both; the move rewrites `ProjectId` on the item. Chunks carry no ownership, so nothing derived can lag behind the move. |
| Replication | Not a user path; peers authenticate with mutual TLS, are trusted to replicate all data, and apply changes in replication mode without re-evaluating the actor's permissions (see the replication document). |
| Export | Requires Admin on the project; exports are audit-logged. |

### Page-level restrictions (planned)

The model reserves a `PageRestriction` entity (page id, principal id, allowed role) so that a
subtree within a project can be narrowed to a subset of members. Because eligibility is resolved
through the source entity at query time, adding a page-level check is a second predicate on the
same source lookup and does not change the architecture. It is deferred from version 1 to keep the
permission model easy to reason about.

## Conversation privacy

Conversations belong to their owner. Through the application, administrators see usage figures
(answers, tokens and latency per principal and hour) and a listing of conversations by
identifier, owner, kind, dates and message count, but not conversation content or titles. Whoever
holds a backup, a seed export or the database itself holds the text; that is custody, not a
permission. The audit log records that a user asked the assistant, the
conversation's kind and project scope and the sources cited, but **not** the question text or the
answer.

The owner may delete a conversation. The deletion is a purge, final at once and at both sites
(rule X-8, [ADR-0019](decisions/ADR-0019-conversation-deletion.md)). A System Administrator may
expunge a conversation by its identifier, or every conversation of a principal, without reading
any: the listing shows identifier, owner, kind, dates and message count, never a title or text.
The expunge carries a reason and is an administrative audit event. A delete needs a signed-in
session: no personal access token can delete a conversation. An owner's delete is an activity
event and its purge record does not name the owner.

"Assistant review", a **later-phase feature**, will let a project's Admins read conversations
about that project, for quality and training purposes. It will be available only when **both**
hold: the project has review enabled (audited and shown to the project's users), and the
conversation is scoped to exactly that one project and the user opted in when starting it.
Multi-project conversations are never reviewable, because a free-text question in a conversation
spanning projects A and B may itself contain B's content, and filtering the cited passages cannot
partition the question. The data model records the opt-in on the conversation and refuses to widen
the scope of an opted-in conversation. A general conversation belongs to no project and is never
reviewable.

Model policies are part of the permission model: a project's `ProjectModelPolicy` decides which
model profiles may receive its content, a profile's `ModelProfileAccess` decides who may use it,
and both are **fail-closed** (a restricted entry with an empty list allows nothing), so removing
the last entry can never widen access.

## Administration

- A first-run wizard creates the bootstrap local administrator and, optionally, the directory
  connection. Initialising the site writes, in one transaction, the site's row, the administrator
  and one administrative audit event: the bootstrap is audited like any other administrative act
  (see the data model). Local accounts can be disabled once directory login works, except for
  break-glass accounts flagged as such.
- Admins see effective permissions per user ("why can this person see this project?") including
  the group chain that granted it.
- Removing a member, a local group member, a label, a role or an allow-list entry writes a
  removed value and keeps the row, and there is exactly one row per relation however many sites
  created it (rules R-3 and R-8 in [convergence-rules.md](convergence-rules.md#registers-and-sets)). The view can
  therefore show who removed whom and when, and a removal is never undone by an older addition
  that arrives late.
- All permission changes, logins, failed logins, token creation and token revocation are written to
  the audit log; revocations are replicated audit events so that a restored site re-applies them.
- Restoring a site from a backup revokes every personal access token and ends every session at that
  site (see the backup document), because the backup may predate a revocation. Unless the restore
  rejoins a peer, which brings the replicated passwords up to date, it also blocks every local
  account until its password is reset, and does not open until that has been done at the console for
  each break-glass account that is enabled, and each of those has a sign-in name that belongs to it.

## Permission consistency across sites

Permission data (principals, project memberships, mappings) replicates like everything else.
During a link outage, a revocation made at one site is not visible at the other until the link
returns; the window is the replication lag. This is inherent to two independently writable sites
and is documented for operators in [multi-site-replication.md](multi-site-replication.md).
Membership changes are last-writer-wins by hybrid logical clock, with the audit log preserving
both sides. A removal is a value in the same register, not a deleted row, so a removal at one site
and a re-add or role change at the other are decided by the later write, identically at both
sites; neither can be lost or resurrected by the order in which the changes arrive. Directory group removals, by contrast, take effect at each site independently as soon
as that site's sync job sees them.
