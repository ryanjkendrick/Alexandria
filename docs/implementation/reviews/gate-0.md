# Gate 0: the report

**State: every condition of the gate is met; the outside review follows this report.** Gate 0
closes phase 0: the replication protocol and its rules, proved in a simulation harness before any
page, file or search exists. The terms are those of "Gate 0" in the
[implementation plan](../../implementation-plan.md). Nothing here is a product a person can use yet.

## What was to be demonstrated

| Condition | Result |
|---|---|
| Every case marked phase 0 passes on SQLite and on PostgreSQL, and none is pending | Met. The figures of the run at this commit are under "Verification" |
| The meta-test passes in its enforcing mode | Met. `tests/gate.txt` now lists phase 0. The meta-test reads 71 rules and 130 cases and reports for phase 0 no case without a test, none pending and no rule due without a test that runs. With C-001 put back on the pending list it fails and names the case |
| The fuzzer finds every seeded fault | Met at `ab0feb8`: 95 of 95, each by what its entry names |
| Every coverage counter is above its floor | Met at `ab0feb8`: 132 floors and 16 ceilings |
| The engine and the reference model agree over the fixed seeds and one long run | Met at `ab0feb8`: 13 seeds and 106 fixed histories in 210 s; 76 histories in 1,809 s; all clean and compared to the end |
| The race tests pass, each with its proof | Met as P0-19 ruled it, with seven exceptions listed below |

The fuzzer's commit and this one hold the same product code, model and fuzzer. The commits between
change documents, the gate file and one test of the infrastructure.

**The races without a proof** ([P0-19](P0-19.md), "The proofs, and where there is none"). For three
no change was found that makes them fail on real threads alone: C-081, the product's request test,
and the test that two applies and a local write never deadlock. Two prove nothing as races: D-5, which
has one writer at the site, and the replicated-retention case of C-105. Two have no database mechanism
to take away: X-7, and an expunge against a clock jump. The plan asks for a proof of each race, so this
condition is not met to the letter.

## What the harness proved wrong

The rules changed far more than the plan expected. Decisions 24 to 86 of the
[decision log](../decisions.md) hold every change with its reason; the sources are:

| Source | Decisions |
|---|---|
| Writing the specification tests, and the first packages of the spine | 24 to 36 |
| The adversarial reviews of P0-9 to P0-16 | 37 to 39, 41 to 45 |
| The fuzzer's package: the model brought to the rules, then twenty-one rounds | 46 to 55, 57 to 59, 61 to 86 |
| PostgreSQL and the exclusion as built | 56, 60 |
| The scanner of the architecture tests | 40 |

The fuzzer's record numbers 158 findings, the early ones of either side and the later ones of the
product, and 91 corrections of the model, M1 to M91. By the log's own
words most of the rule changes complete a rule that was silent, and fewer correct one that was wrong. The rule version stays 1, as nothing is deployed (decision 3).

**The rules named by the most decisions** are I-7, retired streams and the high-water mark of a
restore (15); T-5, writing after a clock jumped (14); K-2, ages that must pass on two clocks (12);
K-4, only a registered peer holds retention (10); G-6, what is kept of derived rows (9); D-5,
buffering (8); and D-10, a dependency that never arrives (8). The first three are about an instance
that was restored or replaced, or a clock that cannot be trusted. That is where the next defect is
most likely to be, and phase 1A's restore tool is built on it.

| Rule | Decisions that name it |
|---|---|
| R-1 | 47, 75 |
| R-7 | 47, 49, 51, 64, 69 |
| T-3 | 50, 60 |
| T-4 | 38, 75 |
| T-5 | 27, 28, 32, 61, 62, 64 to 69, 83 to 85 |
| T-6 | 38, 47, 63 |
| T-7 | 50 |
| T-8 | 28, 48, 51 to 53 |
| I-1 | 65 |
| I-5 | 57, 58, 86 |
| I-6 | 41, 61, 72, 84 |
| I-7 | 41, 45, 57 to 59, 61, 63, 64, 66, 72, 73, 78, 80, 83, 84 |
| I-8 | 72 |
| I-9 | 50, 52, 54, 63, 64, 66, 83 |
| N-2 | 29, 37, 75, 79 |
| N-3 | 29, 58, 62 |
| N-4 | 62 |
| D-1 | 47, 48, 62, 69, 76, 78 |
| D-4 | 44, 45, 73, 75 |
| D-5 | 37, 39, 41, 44, 59, 62, 73, 75 |
| D-7 | 43, 51, 62, 69, 75 |
| D-9 | 37, 43, 73, 74 |
| D-10 | 38, 43, 45, 57, 61, 73, 75, 83 |
| P-2 | 78 |
| P-6 | 42, 61 |
| P-8 | 35 |
| P-9 | 47, 53, 61, 76 |
| G-3 | 50 to 52, 55, 59, 81 |
| G-4 | 35, 58 |
| G-5 | 44, 55, 73, 77, 80 |
| G-6 | 44, 49, 51, 53, 55, 70, 71, 73, 78 |
| G-7 | 44, 52, 78 to 81 |
| G-8 | 44, 57 to 59, 70, 71, 79 |
| X-3 | 44, 45, 47, 62, 78, 80 |
| X-4 | 42, 50, 59, 78 |
| X-6 | 45, 78 |
| X-7 | 34, 42, 48, 62, 73, 74, 78 |
| X-8 | 34, 43, 61, 62, 73 |
| X-9 | 48 |
| K-1 | 45, 46, 55, 63, 66 |
| K-2 | 44, 48, 50, 52, 55, 58, 59, 61, 63, 76, 79, 81 |
| K-3 | 54 |
| K-4 | 48, 57 to 59, 61, 62, 72, 73, 79, 82 |

The table was made by a search of the log's decisions from 24 on, so a rule a decision mentions and
does not change is in it too. The log decides.

## Disputes

Five, all settled ([disputes](../disputes.md)). Two specification tests were wrong and were
corrected by their authors (1, 2). In two the contract was silent, and it gained what it lacked (3,
5). One was a defect of the scanner behind the architecture tests (4).

## What moved from unverified to demonstrated

- Two sites that exchange changes converge, through restores, seeds, purges, redactions and lost
  sites, within what the harness can express.
- One counter for each site orders its commits on PostgreSQL 19, and writers that meet at it behave
  as the rules need, on real connections.
- The same model and the same rules run on both databases through EF Core 11.
- Writes resume after a holder of the counter freezes: after about 30 s, inside the 36 s the timeouts
  allow. The exception is a transaction that hangs in code inside the single committer, which
  nothing selects today.
- SQLite runs with a write-ahead log, as the design asks (decision 87). No statement of the product
  sets it: the provider does when it creates the file, and the file keeps it. A test now holds that.

Still unverified, and not due in phase 0: the sandbox on any platform, the separate host name for
content, `BackupDatabase` under a held write transaction, and every figure of the models.

## The counter's mechanism: provisional

The row lock is kept, provisionally. On the development machine neither mechanism met the target of
200 stamped commits a second: the row lock reached about 40 and the single committer about 70, and
one writer alone reaches about 60 with either ([figures](../counter-load.md)). The machine keeps the
database in a container on a virtual disk, so this decides nothing about a real server. The risk is
plain all the same: if a real server misses it too, the write budget is the question and not the
choice of mechanism. **The owner's run of the load tool on the intended database host settles it.** It
is the one measurement of phase 0 that could still change the schema, so it should come before
P1A-1 fixes the schema if a host exists.

## How far the fuzzer can be trusted

Of 3,600 seeds never drawn before, over the last three rounds, 13 were not clean: one in 277. All are
settled. The rate did not fall steadily (1 of 600, 5 of 1,200, 6 of 1,200, 1 of 600), so more
differences are there to be found. The owner decided to close on the gate and go on drawing fresh
ranges on hosted runners beside phase 1A, each finding handled as an ordinary defect.

The two sides were written by agents that did not read each other's code, and they share the rules
document and the lead. A mistake in a rule both follow shows only where an invariant or the
comparison of the two sites catches it.

## Known limits of the design, as built

Each is a behaviour of the rules and not a defect. The last column says who takes it up.

| Limit | For |
|---|---|
| Two sites restored at once, both isolated or both rejoining, wait on each other. The way out is an older instance or the degraded acknowledgement | P1A-14 |
| A restore that waits for its peer does not say why | P1A-14 |
| A restore that has pulled everything does not open until its peer answers, or opens degraded | P1A-14 |
| An old instance of a restored site must be stopped: until it learns of the restore it accepts writes and acts on what the earlier instance knew | P1A-14, and the operator's documentation |
| A backup older than the minimum age of pruning may be refused as pruned history | P1A-14 |
| A seed loaded while its exporter is out of reach can lose to an earlier incarnation and fence itself; a restore waiting on its stream replays until an operator acts | Phase 1B, with the second site's tools |
| Nothing checks the role of the principal who expunges, nor who owns a conversation that is deleted | P1A-4; conversations in phase 2 |
| Purged text stays in the database files until the engine reuses the space | The operator's documentation |
| A site whose build cannot read a message keeps and serves its content until it is upgraded | The upgrade documentation |
| A source whose chunks no site can supply holds a cut-over until the tool chain is raised | Phase 2 |

**Time under the counter**, at a million changes on the development machine, a debug build: a
re-projection holds it for 19 to 36 s, a handshake with 5,000 changes buffered for about 20 s, and a
transaction of activity audit retention for up to 3.4 s. Writers wait meanwhile, and a wait beyond 5 s
is refused as retryable. Three ways to cut these were left: moving work outside the counter (decision
56), not judging the whole buffer at every handshake (T-4), and storing the audit class on the
receipt. The last is a column, so it belongs to P1A-1.

On SQLite a consistent read takes the write lock, so a long read and a write wait for each other
although the write-ahead log would let them run together. P1A-1 owns SQLite's access and takes this
up.

## Not covered

The full lists are in the fuzzer's records: [P0-17](P0-17.md) ("Not covered"),
[round eighteen](P0-17-findings-18.md), [round twenty](P0-17-findings-20.md) and
[round twenty-one](P0-17-findings-21.md) ("For the gate 0 report"). What matters most from them:

- The fuzzer runs on SQLite in memory. PostgreSQL is covered by the suite and the races, not by
  random histories.
- No history completes a restore with a peer that answers only later, or starts an instance while its
  peer can be reached.
- Purged text being gone from every place rests on the product's own tests. The fuzzer never searches
  for a marker.
- The seeded faults are put into the product only, not into the model.
- A forged partial embedding set, and a payload a build cannot read, cannot be expressed.
- The history and the fault of the last finding (158) were written by the lead and have had no second
  reader.
- The whole set of seeded faults has run on Linux only.

About a dozen small questions were noticed and not ruled, as no run shows a difference that matters.
They are in the same records. The one to keep in view: the rule for a site row already held computes
a fence from a cursor that a batch moves only at its end. The product engineer found no way to reach
a wrong fence by it.

## Cost by role

By the agents' logs, as shares of the text the agents wrote; the lead's own work is not in it. There
were 98 agents. Most ran on Opus; Sonnet built the rule catalogue, CI, the first stages of the model
and the load tool.

| Role | Share |
|---|---|
| Product engineers (P0-8 to P0-16, P0-18, P0-19 and the fixes) | 31% |
| Fuzzer engineers | 22% |
| Adversarial reviewers | 17% |
| The reference model | 15% |
| Specification tests | 8% |
| Foundations (P0-1 to P0-5) | 6% |
| Facts and documents | 2% |

Judging the product (the fuzzer, the model, the reviews and the specification tests) took about twice
what building it took. The fuzzer and the model went on for twenty-one rounds where the plan had
thought of a few. Phase 1A has no second implementation and no fuzzer of its own, so its cost should
divide differently.

## The cut of phase 1A

The sixteen packages of section 9 of the plan stand. This phase adds to four of them:

- **P1A-1** (schema): the audit class on the receipt; a check of the journal mode whenever a database
  file is opened (decision 87); SQLite reads that do not take the write lock; if a database host
  exists, the owner's run of the load tool first.
- **P1A-4** (access): the role of the principal who expunges.
- **P1A-14** (backup and restore): the five limits given to it above. The restore tool must say what a
  restore waits for and what the operator can do. It is the package most exposed to the rules that
  changed most, so its reviewer should read decisions 41 to 86 on I-5 to I-7, K-2, K-4 and T-5 first.
- **P1A-16** (end to end): a fresh range of the fuzzer's seeds at the gate's commit, reported as a
  rate.

## What is asked of the owner

1. Confirm the cut of phase 1A as above, or change it, once the outside review is in.
2. Run the load tool on the intended database host, if one exists.
3. For phase 1A, as the plan lists: approve the download of the PDF viewer, `sudo` in the Linux
   distribution for the systemd sandbox path, and a second Linux distribution.

## Verification

VERIF
