# Specification-test groups

Which package each phase 0 case's tests belong to. A case belongs to the group of the package
that implements the **last** of its rules, in the order of the spine (P0-8 to P0-16) of the
[implementation plan](../implementation-plan.md), except for the few cases placed by hand below.
The table is computed from the case table of the
[rules document](../architecture/convergence-rules.md) and is redone when a case or the
assignment of a rule changes.

A case's tests can pass only when every rule it cites is implemented, and some cases also need a
procedure that a later package builds (a seed, a restore). Such a case stays on the pending list
until that package lands, whatever its group; the group decides only who writes its tests and in
which wave.

How tests are attached, since the pending list is keyed by case and a case leaves it only when
every test attached to it passes:

- **A case's own test stays with its case**, even when the case's text needs a later package; the
  case then stays pending until that package lands.
- **A rule test beyond a case is attached to a case of the package at which it can first pass**,
  naming the rule of that package it exercises. A test that spans packages is split. A test is
  never hung on the nearest case if that case would then wait for a later package.
- **A clause of a case that needs a later package** may be tested on a case of that package whose
  rules list the rule the clause exercises; the case's other clauses stay with it, so that the
  case can leave the pending list at its own package.
- **Tests of the packages before P0-12 assert convergence on registers** and write no delete.
  Projections arrive with P0-12, and a delete records the heads the deleting site can see, which
  is a projection (P-5, P-6); that projections equal their recomputation is asserted from P0-12 on.

## Rules by package

| Package | Rules |
|---------|-------|
| P0-8 | N-1 to N-5; T-1, T-2, T-3, T-5, T-7; R-6 |
| P0-9 | D-1, D-2, D-3, D-5, D-7, D-9; R-1 to R-5, R-7, R-8 |
| P0-10 | T-4, T-6, T-8 |
| P0-11 | I-1 to I-9 |
| P0-12 | P-1 to P-7, P-9 |
| P0-13 | X-1, X-2, X-4, X-5, X-6, X-9 |
| P0-14 | X-7, X-8 |
| P0-15 | G-1 to G-8; D-4; P-8 |
| P0-16 | K-1 to K-4; X-3; D-10 |
| Phase 1A | D-6, D-8, K-5 |

The issuing of a purge of a named entity by an administrator is built by P0-13, with the purge
itself, so that its tests can purge through the contract's expunge action. P0-14 builds what an
expunge does beyond the purge: the redaction of the messages that drew on the source, and
conversations. The release of seed-export pins and condemnation without the grace period need the
blob collector, which is phase 1A.

## Cases by group

| Wave | Group | Cases | Count |
|------|-------|-------|-------|
| 1 | P0-8 | C-001, C-003, C-005, C-052, C-125, C-129 | 6 |
| 1 | P0-9 | C-013, C-014, C-015, C-016, C-017, C-032, C-054, C-056, C-058, C-059, C-066, C-067, C-068, C-109, C-118, C-119, C-120, C-121 | 18 |
| 1 | P0-10 | C-002, C-004, C-071 | 3 |
| 2 | P0-11 | C-007, C-008, C-009, C-010, C-011, C-012, C-033, C-111, C-117, C-122, C-126, C-127, C-130 | 13 |
| 2 | P0-12 | C-019, C-021, C-022, C-024, C-025, C-026, C-027, C-028, C-029, C-030, C-031, C-050, C-051, C-108 | 14 |
| 2 | P0-13 | C-020, C-023, C-041, C-042, C-043, C-044, C-045, C-046, C-047, C-048, C-064, C-069, C-084, C-085, C-088, C-089, C-090, C-094, C-095, C-097, C-098, C-099, C-102, C-103, C-110, C-115 | 26 |
| 3 | P0-14 | C-053, C-065, C-078, C-079, C-080, C-081, C-082, C-091, C-092, C-093, C-100, C-105 | 12 |
| 3 | P0-15 | C-034, C-035, C-036, C-037, C-038, C-039, C-040, C-062, C-063, C-072, C-073, C-074, C-076, C-087, C-106, C-107, C-112, C-124 | 18 |
| 3 | P0-16 | C-006, C-049, C-057, C-060, C-061, C-070, C-075, C-077, C-083, C-096, C-101, C-104, C-116, C-123, C-128 | 15 |

125 cases in all. The groups are uneven: P0-13 has 26 cases and is split between two authors if
its author reports that it is too much for one context.

C-125 to C-130 were added after the second wave, from its rulings and those of the review of
P0-8. The groups they join had already been written: C-125 and C-129 (P0-8) and C-126, C-127 and
C-130 (P0-11) need tests of their own, written by a test author in a pull request of its own;
C-128 is written with the group of P0-16.

**Placed by hand.** Five cases sit at the package where they can first pass, not where the last
of their rules is implemented:

| Case | Its rules alone place it at | Placed at | Why |
|------|-----------------------------|-----------|-----|
| C-119 | P0-8 | P0-9 | It needs the exchange, which carries the peer's clock |
| C-121 | P0-8 | P0-9 | It needs rows written by a change, and the exchange to carry them to the peer |
| C-122 | P0-9 | P0-11 | It needs a seed |
| C-124 | P0-9 | P0-15 | It needs an embedding space, as well as the exchange |
| C-127 | P0-9 | P0-11 | It needs a restore, whose new incarnation creates the row again |

The cases that list a later phase as well (25 of the 125) get their phase 0 tests here; the tests
of their later phases are written when those phases are cut into packages.
