# Ledger

The state of every work package of the [implementation plan](../implementation-plan.md). The lead
reads this at the start of every working session and before every delegation, and updates it in
the pull request that changes a package's state.

States: not started, briefed, tests frozen, in implementation, in review, merged.

## Phase 0

| Package | State | Branch | Pull request | Model, effort used | Review record | Evidence | Open findings |
|---------|-------|--------|--------------|--------------------|---------------|----------|---------------|
| P0-0 | merged | `feature/implementation-plan` | - | Lead | [P0-0](reviews/P0-0.md) | document checks, 2026-11-22 | The phase column is checked by P0-4 |
| P0-1 | merged | `feature/p0-1-skeleton` | [1](https://github.com/ryanjkendrick/Alexandria/pull/1) | Haiku, low; finished by the lead | [P0-1](reviews/P0-1.md) | CI did not exist yet; the lead's clean-checkout run, 2026-11-22 | - |
| P0-2 | merged | `feature/p0-2-ci` | [2](https://github.com/ryanjkendrick/Alexandria/pull/2) | Sonnet, medium | [P0-2](reviews/P0-2.md) | the checks of pull request 2: both runners and the freeze check passed | - |
| P0-3 | merged | `feature/p0-3-catalogue` | [3](https://github.com/ryanjkendrick/Alexandria/pull/3) | Sonnet, medium; reviewed twice by Opus, high; guards by the lead | [P0-3](reviews/P0-3.md) | the checks of pull request 3 | - |
| P0-4 | merged | `feature/p0-4-contract` | [5](https://github.com/ryanjkendrick/Alexandria/pull/5) | Opus, xhigh; reviewed three times by Opus, xhigh | [P0-4](reviews/P0-4.md) | the checks of pull request 5 | none. The contract is frozen. The rules it changed merged as pull requests [4](https://github.com/ryanjkendrick/Alexandria/pull/4) and [6](https://github.com/ryanjkendrick/Alexandria/pull/6) |
| P0-5 | merged | `feature/p0-5-engine` | [9](https://github.com/ryanjkendrick/Alexandria/pull/9) | Opus, high; reviewed by Opus, high | [P0-5](reviews/P0-5.md) | the checks of pull request 9 | None. The seam has nothing behind it yet: [engine.md](engine.md) lists what must exist before a test can run, which P0-8 provides |
| P0-6 | merged | `feature/p0-6-spec-<group>` | support: [8](https://github.com/ryanjkendrick/Alexandria/pull/8), [10](https://github.com/ryanjkendrick/Alexandria/pull/10); P0-9 group: [11](https://github.com/ryanjkendrick/Alexandria/pull/11); P0-10 group: [12](https://github.com/ryanjkendrick/Alexandria/pull/12); P0-8 group: [15](https://github.com/ryanjkendrick/Alexandria/pull/15); P0-12 group: [17](https://github.com/ryanjkendrick/Alexandria/pull/17); P0-11 group: [18](https://github.com/ryanjkendrick/Alexandria/pull/18); P0-13 group: [19](https://github.com/ryanjkendrick/Alexandria/pull/19), [20](https://github.com/ryanjkendrick/Alexandria/pull/20); corrections of two frozen tests: [23](https://github.com/ryanjkendrick/Alexandria/pull/23), [27](https://github.com/ryanjkendrick/Alexandria/pull/27); P0-14 group: [28](https://github.com/ryanjkendrick/Alexandria/pull/28); P0-15 group: [31](https://github.com/ryanjkendrick/Alexandria/pull/31); the added cases: [32](https://github.com/ryanjkendrick/Alexandria/pull/32); P0-16 group: [34](https://github.com/ryanjkendrick/Alexandria/pull/34) | Opus, high, one author per group; each group reviewed by Opus | [support](reviews/P0-6-support.md), [wave 1](reviews/P0-6-wave-1.md) | the checks of each pull request | Wave 1 is merged: the groups of P0-8, P0-9 and P0-10, with the seven cases the wave added (C-118 to C-124). Waves 2 and 3 not started ([groups](spec-groups.md)) |
| P0-7 | merged | `feature/p0-7-reference-model` | stages 1 and 2: [24](https://github.com/ryanjkendrick/Alexandria/pull/24); stage 3: [26](https://github.com/ryanjkendrick/Alexandria/pull/26); stage 4: [30](https://github.com/ryanjkendrick/Alexandria/pull/30); stage 5: [33](https://github.com/ryanjkendrick/Alexandria/pull/33); retention and CI: [35](https://github.com/ryanjkendrick/Alexandria/pull/35) | Sonnet, high | [P0-7](reviews/P0-7.md) | the checks of pull request 24, with the default provider | [Brief](briefs/P0-7.md). The model covers every member of the seam, passes every specification test (700 runs) and runs in CI. Owed: a read of the recomputation against the rules before P0-17 |
| P0-8 | merged | `feature/p0-8-log-clock` | [21](https://github.com/ryanjkendrick/Alexandria/pull/21) | Opus, high; reviewed by Opus, xhigh, in two passes | [P0-8](reviews/P0-8.md), which arrives with the rule changes that follow | the checks of pull request 21 | Left to P0-11: an adoption that is refused cannot be resumed, and the host reports it as replaying. Left to P0-19: the consistent read takes SQLite's write lock; the lock, isolation and timeouts on PostgreSQL are unproven |
| P0-9 | merged | `feature/p0-9-apply` | [36](https://github.com/ryanjkendrick/Alexandria/pull/36) | Opus, xhigh; reviewed by Opus, xhigh, in two passes with mutants and randomised convergence probes | [P0-9](reviews/P0-9.md) | the checks of pull request 36 | C-032 stays pending: its own test restores a backup (P0-11). Left to P0-11: the selection of a pull bounded by the fence the puller holds. Left to P0-18 and P0-19: the cost of judging the buffer again at every handshake. Owed: two specification tests and an architecture test named in the record |
| P0-10 | merged | `feature/p0-10-skew` | [39](https://github.com/ryanjkendrick/Alexandria/pull/39) | Opus, high; reviewed by Opus, xhigh, with mutants and randomised probes under skewed clocks | [P0-10](reviews/P0-10.md) | the checks of pull request 39 | Left to P0-11: the override on an instance that is replaying and for a site's own retired stream. Left to P0-18 and P0-19: the unindexed query behind the skew-accepted alert |
| P0-11 | merged | `feature/p0-11-incarnations` | [43](https://github.com/ryanjkendrick/Alexandria/pull/43) | Opus, xhigh; reviewed by Opus, xhigh, in two passes with mutants and randomised probes with restores | [P0-11](reviews/P0-11.md) | the checks of pull request 43 | Known limits, for the restore tool of phase 1A and for gate 0: two sites both isolated, or both rejoining, wait on each other; a restore that waits for its peer does not say why. Left to P0-16: the pruned-history check extended to pruning; deregistration at a load |
| P0-12 | merged | `feature/p0-12-projections` | [46](https://github.com/ryanjkendrick/Alexandria/pull/46) | Opus, xhigh; reviewed by Opus, xhigh, with mutants of the projections and of the incremental path and randomised probes | [P0-12](reviews/P0-12.md) | the checks of pull request 46 | Fourteen cases off the pending list. No rule changed. Left to P0-13: a removed row must reach the incremental projection. Left to P0-16: the report of D-10, which covers a delete waiting for a head it observed |
| P0-13 | merged | `feature/p0-13-purge` | [48](https://github.com/ryanjkendrick/Alexandria/pull/48); rules: [47](https://github.com/ryanjkendrick/Alexandria/pull/47) | Opus, xhigh; reviewed in two passes by two reviewers (Opus, xhigh) with mutants, an order probe with restored observers and races | [P0-13](reviews/P0-13.md) | the checks of pull request 48 | Twenty-three cases off the pending list; C-064, C-087, C-097 and C-103 wait for P0-14 to P0-16. For gate 0: nothing checks the role of the principal who expunges until authorisation arrives in phase 1A; purged text stays in the database files until the engine reuses the space (P0-19) |
| P0-14 | in implementation | `feature/p0-14-redaction` | - | Opus, xhigh | - | - | [Brief](briefs/P0-14.md). Its specification tests are the P0-14 group of P0-6, frozen |
| P0-15 | not started | - | - | - | - | - | - |
| P0-16 | not started | - | - | - | - | - | - |
| P0-17 | not started | - | - | - | - | - | - |
| P0-18 | not started | - | - | - | - | - | - |
| P0-19 | not started | - | - | - | - | - | - |

## Notes for whoever picks this up

- Briefs are in [briefs/](briefs/). A brief is the whole instruction for a package apart from
  the owner's rules for what may be written in this repository, which the lead gives each agent
  directly.
- A package's row is set to merged, with its pull request, in the last commit pushed to that
  pull request, so that the ledger on `develop` is never behind.
- Pull requests begin with P0-1. P0-0 was merged as the design-review rounds were, before any
  continuous integration existed.
