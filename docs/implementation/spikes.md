# Verification Spikes

Claims the design makes that nobody had checked, from section 11 of the
[implementation plan](../implementation-plan.md) and the lists at the end of the review logs.
A spike that fails is a design change, made in the documents first.

| No. | Phase | Claim | How it was checked | Result | Date |
|-----|-------|-------|--------------------|--------|------|
| 1 | 0 | A hosted Windows runner offers a PostgreSQL that the tests could use | Read the published description of the `windows-2025` runner image | **Partly.** It carries PostgreSQL 17 as a disabled service, two major versions behind the 19 the tests use. Not relied on: the Windows job has no database, and Windows with PostgreSQL is verified on the development machine against the container, as the plan's matrix says | 2026-11-22 |

