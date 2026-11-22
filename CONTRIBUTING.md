# Contributing to Alexandria

Thank you for your interest. This document covers the branching model, coding conventions and
the rules for dependencies.

## Branching: Gitflow

| Branch | Purpose | Branches from | Merges into |
|--------|---------|---------------|-------------|
| `main` | Released code only. Every commit on `main` is a tagged release (`vX.Y.Z`). | - | - |
| `develop` | Integration branch; always buildable. | `main` | - |
| `feature/<name>` | New work. | `develop` | `develop` |
| `release/<version>` | Stabilising a release: version bumps, docs, fixes only. | `develop` | `main` and `develop` |
| `hotfix/<version>` | Urgent fix to a release. | `main` | `main` and `develop` |

Rules:

- Merge with `--no-ff` so that the history shows each feature as a unit.
- Open a pull request for every merge into `develop` or `main`; at least one review. While the
  project has a single maintainer, that review is the recorded adversarial review of the change,
  kept under `docs/implementation/reviews/` and linked from the pull request (see the
  [implementation plan](docs/implementation-plan.md)).
- Delete feature branches after merging.
- Tag releases on `main` with annotated tags.

Typical feature flow:

```bash
git checkout develop
git pull
git checkout -b feature/page-history-diff
# work, commit
git push -u origin feature/page-history-diff
# open a pull request targeting develop
```

## Commits

- Imperative subject line, under 72 characters, with a body explaining why when it is not obvious.
- One logical change per commit.

## Code conventions

- .NET 11 and C# 15, with nullable reference types and implicit usings enabled, warnings as
  errors. No preview language or runtime features, and no prerelease packages.
- `dotnet format` clean; an `.editorconfig` in the repository defines the style.
- Projects depend inwards only (see the solution layout in the architecture overview).
- Every write to replicated data goes through a domain handler that records a `Change`.
- Access decisions go through `ProjectAccessPolicy`; never re-implement an access check.
- Tests: xUnit. New behaviour comes with tests; replication changes must pass the multi-site
  simulation harness. A test of replicated behaviour names the rules and the case it covers.
- Specification tests live in a `Spec` directory of their test project and are written before
  the code, by someone other than its author. A pull request does not change a `Spec` directory
  and production code together. More generally, a pull request that changes production code
  changes besides it only ordinary test source, removals from the pending list and the working
  records; `tools/ci/pr-guards.sh` lists what is allowed and checks it. Project and build files,
  the test catalogue, architecture tests, the CI definition and design documents change in pull
  requests of their own.
- A test is skipped only through `tests/pending-cases.txt`. CI fails on any other skip.
- Production code takes the time, new identifiers and random numbers from an injected source,
  never from the platform directly.

## Dependencies

Adding a package requires:

1. A permissive licence with no field-of-use restrictions (MIT, BSD, Apache 2.0, ISC,
   PostgreSQL, public domain). No copyleft.
2. Offline operation.
3. A justification for why it is not implemented in-tree.
4. An entry in `docs/architecture/third-party-dependencies.md` with the licence.
5. An exact version pin.

## Architecture decisions

Significant design changes are recorded as ADRs in `docs/architecture/decisions/`. Copy the
template from the README there, number sequentially, and link from the index. Superseded ADRs are
kept and marked.

## Documentation

Architecture documents live in `docs/architecture/`. Diagrams are Mermaid in Markdown so they
render on GitHub and need no tooling. Keep documents in plain language; expand acronyms on first
use.

## Reporting issues

Use GitHub issues. For anything security-related, please open a private security advisory on
the repository instead of a public issue.
