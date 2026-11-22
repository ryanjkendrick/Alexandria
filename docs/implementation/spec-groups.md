# Specification-test groups

Which package each phase 0 case's tests belong to. A case belongs to the group of the package
that implements the **last** of its rules, in the order of the spine (P0-8 to P0-16) of the
[implementation plan](../implementation-plan.md). The table is computed from the case table of
the [rules document](../architecture/convergence-rules.md) and is redone when a case or the
assignment of a rule changes.

A case's tests can pass only when every rule it cites is implemented, and some cases also need a
procedure that a later package builds (a seed, a restore). Such a case stays on the pending list
until that package lands, whatever its group; the group decides only who writes its tests and in
which wave.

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

## Cases by group

| Wave | Group | Cases | Count |
|------|-------|-------|-------|
| 1 | P0-8 | C-001, C-003, C-005, C-052 | 4 |
| 1 | P0-9 | C-013, C-014, C-015, C-016, C-017, C-032, C-053, C-054, C-056, C-058, C-059, C-066, C-067, C-068, C-109 | 15 |
| 1 | P0-10 | C-002, C-004, C-071 | 3 |
| 2 | P0-11 | C-007, C-008, C-009, C-010, C-011, C-012, C-033, C-111, C-117 | 9 |
| 2 | P0-12 | C-019, C-021, C-022, C-024, C-025, C-026, C-027, C-028, C-029, C-030, C-031, C-050, C-051, C-108 | 14 |
| 2 | P0-13 | C-020, C-023, C-041, C-042, C-043, C-044, C-045, C-046, C-047, C-048, C-064, C-069, C-084, C-085, C-088, C-089, C-090, C-094, C-095, C-097, C-098, C-099, C-102, C-103, C-110, C-115 | 26 |
| 3 | P0-14 | C-065, C-078, C-079, C-080, C-081, C-082, C-091, C-092, C-093, C-100, C-105 | 11 |
| 3 | P0-15 | C-034, C-035, C-036, C-037, C-038, C-039, C-040, C-062, C-063, C-072, C-073, C-074, C-076, C-087, C-106, C-107, C-112 | 17 |
| 3 | P0-16 | C-006, C-049, C-057, C-060, C-061, C-070, C-075, C-077, C-083, C-096, C-101, C-104, C-116 | 13 |

112 cases in all. The groups are uneven: P0-13 has 26 cases and is split between two authors if
its author reports that it is too much for one context.

The cases that list a later phase as well (25 of the 112) get their phase 0 tests here; the tests
of their later phases are written when those phases are cut into packages.
