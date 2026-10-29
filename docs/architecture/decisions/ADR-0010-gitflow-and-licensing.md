# ADR-0010: Gitflow branching, MIT licence and dependency licence policy

**Status:** Accepted
**Date:** 2026-10-29

## Context

Alexandria is developed in the open and released under the MIT licence, while being deployed on
networks that cannot pull dependencies at runtime and that require permissively licensed
components. Releases must be identifiable and reproducible so that offline bundles can be
verified.

## Decision

- **Branching: Gitflow.** `main` holds released versions only, tagged `vX.Y.Z`. `develop` is the
  integration branch. Work happens on `feature/*` branches from `develop`, merged back with
  `--no-ff` through pull requests. `release/*` branches stabilise a version before merging to
  `main` and back to `develop`. `hotfix/*` branches from `main` for urgent fixes and merge to both.
- **Licence: MIT** for all code and documentation in this repository.
- **Dependency policy:** only permissive licences with no field-of-use restrictions (MIT, BSD,
  Apache 2.0, ISC, PostgreSQL, public domain); no copyleft runtime dependencies; exact version
  pinning; every dependency listed in `docs/architecture/third-party-dependencies.md` with its
  licence and justification. Model weights are outside the policy and outside the repository.
- **Reproducible releases:** every bundle carries a signed manifest of file hashes and the exact
  git tag and llama.cpp commit it was built from.

## Consequences

- Contributors follow the workflow in `CONTRIBUTING.md`; CI enforces that `main` only receives
  merges from `release/*` and `hotfix/*`.
- Adding a dependency requires an ADR-style note in the dependencies document.
- Some capabilities are implemented in-tree rather than taken from libraries with unsuitable
  licences (for example PDF rendering via the browser rather than a server-side AGPL library).
