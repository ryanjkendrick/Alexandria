# ADR-0006: Pluggable identity providers, Active Directory first

**Status:** Accepted
**Date:** 2026-10-29

## Context

Login must initially be handled by Active Directory. Other methods may be required later. The
project runs on Windows or Linux, and should remain usable with no directory at all for
evaluation and small installs.

## Options considered

1. **Windows authentication only** (IIS or Negotiate). Simplest for domain-joined Windows clients,
   but not usable from non-domain browsers, and ties deployment to Windows or to Kerberos
   configuration on Linux.
2. **External identity broker** (for example Keycloak) in front of everything. Powerful, but
   another service to install and operate offline, and overkill for the initial requirement.
3. **Pluggable providers inside Alexandria**: LDAP bind (`System.DirectoryServices.Protocols`),
   Kerberos single sign-on (ASP.NET Core Negotiate), local accounts, and OpenID Connect later; all
   resolving to one `Principal` model keyed by a stable external identifier.

## Decision

Option 3. Active Directory is supported two ways from the start: Kerberos single sign-on where the
browser can negotiate, and an LDAPS username/password form otherwise. Local accounts exist for
bootstrap and break-glass use. OpenID Connect is the planned route to AD FS, Entra ID, Keycloak
and similar.

## Consequences

- Principals are keyed by directory `objectGUID`, so the same person is one principal across
  renames and across sites.
- Group membership is captured at login and refreshed by a sync job; role mappings from directory
  groups are replicated configuration.
- No dependency beyond ASP.NET Core and the .NET base class library for version 1.
- SAML is not planned unless a permissively licensed, maintained library becomes necessary.
