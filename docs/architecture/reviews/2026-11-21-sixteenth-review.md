# Sixteenth Design Review, 2026-11-21

An external, static review of `develop` at commit `114b6cb`: the architecture documents, the
convergence rules, the relevant decision records, the roadmap and the findings of earlier reviews.
The reviewed commit holds no runnable application and no test suite, so the findings concern the
proposed design and are not reproduced defects.

Its assessment: keep the architecture, and close the consistency and isolation gaps below before
treating it as a contract for implementation. The greatest risk lies where replication, deletion
and recovery meet, not in the choice of runtime, UI framework or database. Three findings are
high and two medium. Each is recorded below as accepted, rejected or needing a decision, as the
review asked. **All five are accepted**; none needed a decision from the owner. The rule count
rises from 70 to 71.

## Dispositions

| Finding | Disposition |
|---------|-------------|
| **H-1. The restore procedure permitted a replicated write before the fresh incarnation was allocated.** Step 1 required each break-glass password to be reset and described that reset as a new replicated write; allocation was step 2. Taken as written, a backup restored at sequence 100 could write the reset as sequence 101 of the old incarnation, coordinates the peer may already hold for another change. The audit event for the credential reset had the same defect. | **Accepted.** New rule **I-9**: between loading a backup or a seed and adopting the new incarnation, a site makes no replicated write of any kind. The restore procedure says that step 1 changes site-local state only, that the password command is accepted only after step 2, and that the audit events of the reset are written then. The password reset remains a condition for opening the site. The validation case is in the case table and in phase 1 of the roadmap. |
| **H-2. The Windows extraction sandbox did not isolate jobs that run together.** ADR-0015 used one AppContainer profile for the installation and granted its SID each job's scratch directory. Access follows the SID and the ACL, and two processes under one profile share the SID, so a compromised extractor could open another job's files by path. | **Accepted.** The profile is **per job**: created for the job, granted that job's scratch directory alone, and deleted with its own storage when the job ends. A fixed pool of slot profiles, one job at a time each and emptied between jobs, is the fallback if creation proves too slow. The contract gains an "other jobs" clause and the self-test a second concurrent fixture. The same reasoning was applied, on the architect's own inference and not the reviewer's, to the Linux systemd fallback, which the fifteenth round had put under one fixed account: it now uses a pool of slot accounts, one job at a time each. |
| **H-3. The rejection of a second write to an immutable row conflicted with the convergence of generations.** D-7, as amended in the fifteenth round, rejected a change that creates an existing immutable row with other coordinates or content. A derivation generation has a derived identifier and is legitimately published by both sites, with different coordinates even when the output is identical, and G-3 must choose a winner when it differs. An implementation applying D-7 first would never reach G-3. | **Accepted.** Rule **D-7** now distinguishes three cases in a fixed order: a replay (same coordinates, skipped); an independent creation of a row with a derived identifier (never rejected, resolved by that row's rule: G-1 and G-3, G-4, or N-2); and a fault (a random-identifier row named with other coordinates or content, rejected). Rule **N-3** says which provenance is recorded: the coordinates of the creation that wins, so both sites record the same. Rule **R-5** lists origin-wins replacement among the exceptions to immutability. |
| **M-1. An expunge swept without the grace period on which backup pinning relied.** A backup takes its snapshot and then publishes its pins through another connection; the interval was covered by the grace period. A document expunged just after the snapshot could have its blob removed before the pins existed. Verification would reject that backup, so it would not be marked good, but the barrier did not cover the case. The review also asked how pin acquisition and the final sweep decision are serialised, since a check and an insert in one transaction do not settle a concurrent file deletion. | **Accepted.** A **backup barrier**: a backup records that it is about to take its snapshot and commits, and while any backup stands between that record and its pins no sweep deletes anything, with or without the grace period (rules **K-5** and **X-7**). The final decision to delete a blob is serialised blob by blob: the sweep locks the blob's row, checks again, marks it (`Blob.SweepingAt`), then deletes the file and the row; every path that pins or references takes the same lock and treats a marked blob as absent. Two cases are added. |
| **M-2. Job leasing had no contract for a worker that outlives its lease.** Acquisition was atomic, but nothing stopped a worker that paused past expiry from publishing results or completing a job another worker had since taken. | **Accepted.** Execution is stated as at least once. `Job.LeaseToken` is incremented on each acquisition, and renewal and completion are conditional on it. Effects are fenced or idempotent by kind: database publications verify the token in their own transaction; files go under a content address or a scratch name carrying the token; calls to an inference host or a peer are repeatable. |

## Delivery recommendations

- **Scope.** The review's main architectural concern is how much Alexandria owns: a replication
  protocol, a recovery protocol, a blob collector, a job runner, an inference scheduler, a vector
  index and a platform sandbox, on two database providers. Accepted as an observation. No scope
  was cut in this round; the roadmap already puts the phase 0 harness and one proven vertical
  slice on both providers before anything else is widened, and the review's four validation
  cases are added to phase 1.
- **Answer quality.** The design specified the correctness of the system far more closely than
  the usefulness of its answers. An evaluation set of representative documents and questions is
  added to phase 2, scored for retrieval recall, citation accuracy, unsupported statements and
  behaviour when the evidence is absent.
- **Guarantee versus demonstration.** The roadmap now says that every guarantee in these
  documents is a design statement until a test demonstrates it.

## Decisions the review recommends preserving

The modular monolith with separate inference; authorisation at project level resolved through
source entities; the separate content origin and the constrained rendering of assistant output;
independent lexical and semantic indexing; and explicit conflict, purge and recovery rules that
give the simulation harness concrete obligations.

## Unverified

- The cost of creating and deleting an AppContainer profile for every job, and that deleting a
  profile removes all of its storage.
- That a pool of slot accounts under systemd isolates concurrent jobs as intended.
- That the backup barrier and the per-blob sweep lock hold under the interleavings the harness
  is to run.
- Everything in the lists at the end of reviews [ten](2026-11-20-tenth-review.md) to
  [fifteen](2026-11-21-fifteenth-review.md).
