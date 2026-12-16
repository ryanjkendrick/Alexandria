# Gate 0: the report

**State: five of the six conditions are met; the sixth, a proof for each race test, is not met for
seven of them, which the owner has accepted by name (decision 93). The outside review is in: phase 1A may
begin, on conditions ("The outside review").** Gate 0
closes phase 0: the replication protocol and its rules, proved in a simulation harness before any
page, file or search exists. The terms are those of "Gate 0" in the
[implementation plan](../../implementation-plan.md). Nothing here is a product a person can use yet.

## What was to be demonstrated

| Condition | Result |
|---|---|
| Every case marked phase 0 passes on SQLite and on PostgreSQL, and none is pending | Met. The figures are under "Verification" |
| The meta-test passes in its enforcing mode | Met. `tests/gate.txt` now lists phase 0. The meta-test reads 71 rules and 130 cases and reports for phase 0 no case without a test, none pending and no rule due without a test that runs. With C-001 put back on the pending list it fails and names the case |
| The fuzzer finds every seeded fault | Met at `ab0feb8`: 95 of 95, each by what its entry names |
| Every coverage counter is above its floor | Met at `ab0feb8`: 132 floors and 16 ceilings |
| The engine and the reference model agree over the fixed seeds and one long run | Met at `ab0feb8`: 13 seeds and 106 fixed histories in 210 s; 76 histories in 1,809 s; all clean and compared to the end |
| The race tests pass, each with its proof | They pass. **Not met** for the proofs: seven have none, listed below |

The fuzzer's commit and this one hold the same product code, model and fuzzer. The commits between
change documents, the gate file and one test of the infrastructure.

**The races without a proof** ([P0-19](P0-19.md), "The proofs, and where there is none"). For three
no change was found that makes them fail on real threads alone: C-081, the product's request test,
and the test that two applies and a local write never deadlock. Two prove nothing as races: D-5, which
has one writer at the site, and the replicated-retention case of C-105. Two have no database mechanism
to take away: X-7, and an expunge against a clock jump. The plan asks for a proof of each race, so this
condition is not met, and the owner is asked to accept these seven or to have them taken further.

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
product, and 91 corrections of the model, M1 to M91. By the log's own words most of the rule
changes complete a rule that was silent, and fewer correct one that was wrong. The rule version
stays 1, as nothing is deployed (decision 3).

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
  sites, within what the harness can express. That they end alike is shown; **that nothing was lost on
  the way is not**. No check follows a committed change to the end, so a loss that the rules themselves
  prescribe, the same at both sites and in both implementations, is seen by nothing (review, M2).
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

The two sides were written by agents told not to read each other's code. The lapses are few and
are recorded ([P0-17](P0-17.md), "Independence"); in one the lead let a modeller read nineteen
tests of the product. Both sides share the rules document and the lead. A mistake in a rule both
follow shows only where an invariant or the comparison of the two sites catches it.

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
| A database put back outside the restore tool (a virtual machine reverted, a file copied back) goes on under its old incarnation and reuses sequences. The design tells the operator not to, and nothing detects it (review, M1) | P1A-0 |
| While a peer is deregistered, retention waits for nobody. What the peer did meanwhile to something purged here is lost when it returns (decision 88; review, M3) | P1A-0 |
| A peer has one address, and an old instance's late writes are kept only if the peer can still pull from it (review, M4; not shown) | Phase 1B, before the transport |
| A site restored or seeded without its peer loses the last write to every HLC that ran ahead (T-8) | The operator's documentation |
| Purged text stays in the database files until the engine reuses the space | The operator's documentation |
| A site whose build cannot read a message keeps and serves its content until it is upgraded | The upgrade documentation |
| A source whose chunks no site can supply holds a cut-over until the tool chain is raised | Phase 2 |

**Time under the counter**, at a million changes on the development machine, a debug build: a
re-projection holds it for 19 to 36 s, one purge step of retention for 11 to 16 s, a handshake
with 5,000 changes buffered for about 20 s, and a transaction of activity audit retention for up
to 3.4 s. Writers wait meanwhile, and a wait beyond 5 s is refused as retryable. Three ways to cut
these were left: moving work outside the counter (decision 56), not judging the whole buffer at
every handshake (T-4), and storing the audit class on the receipt. The last is a column, so it
belongs to P1A-1.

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
- The restore histories under the other order of incarnations, and mutants of the byte order of
  incarnations and streams, were never run, though I-7's outcomes depend on that order.

About a dozen small questions were noticed and not ruled, as no run shows a difference that matters.
They are in the same records.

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

## The outside review

By a fresh reviewer (Opus, xhigh) who had built and ruled nothing, reading only: the rules on
incarnations, restores and retention against the product's code, and this report against the files it
cites. It did not read the model, the fuzzer, derived data, expunge, or the PostgreSQL allocators. The
lead checked the findings M1, M2, M3 and m1 against the text and the code before ruling; M4 was not
shown, by the reviewer or since.

| # | Finding | Ruling |
|---|---|---|
| M1 | A database rolled back outside the restore tool keeps its incarnation and gives used sequences to new changes. The peer rejects them, or once it has pruned takes them for replays and says nothing, and the sites differ for good. The peer's answer already says how much of this site's stream it holds, and nobody compares | **Accepted.** A rule, a check at a start and in each exchange (the peer holds more of this site's current stream than the site does: fence, and an alert that a restore is required), and a harness step that reverts a database without the tool. P1A-0 |
| M2 | No check that nothing was lost. The fuzzer compares the sites and the implementations with each other, so a loss both make is not seen; the report did not say so | **Accepted.** The report says so now. A ledger in the harness that follows each committed change to a convergence point: present at every newest instance, or accounted for by a purge or a named loss. P1A-0, before further fresh ranges are reported as a rate |
| M3 | K-4 promises that a deregistered peer's changes survive if it is registered again in time. They do not where this site purged the entity meanwhile | **Accepted.** K-4 is corrected now (decision 88). Reporting the purges issued meanwhile and asking for an acknowledgement at the registration, and whether a restored site that names a peer has that peer for retention: P1A-0 |
| M4 | The harness links instances, the product addresses a site by one address. An old instance left without an address is never pulled again | **Accepted as a question.** To be shown or refuted with the harness's links made by site, before phase 1B builds the transport |
| M5 | The headline said every condition was met; independence was overstated; four limits recorded elsewhere were left out | **Accepted**, and corrected above. One part is not taken: the seed load of 1.2 to 1.9 GB is the size from which the load needs the limits lifted, which the product does, and not a size at which it fails |
| m1 | The fence from a stored cursor in the middle of a batch cannot be reached through an exchange, for five reasons the reviewer gives, but `PullChanges` is public and checks no fence, so a later caller could reach it | **Accepted.** The received position counts what the batch has admitted, and a check at commit that no fence is below its received cursor. P1A-0 |
| m2 | P1A-14 is given limits of two sites in a phase of one; some items were given to nobody | **Accepted**, in the cut below |
| m3 | The rules are past what prose can keep right. Two simplifications: a clock accepted without a peer as a site-local fact or an operator's command, not an event in the first write that can be stamped; and no fresh adoption when replication is enabled | **Accepted as a question to settle in P1A-0**, the first before any handler of phase 1A is written, since each would inherit it |

The reviewer's verdict: phase 1A may begin on these conditions, and none of them blocks a slice on one
site; M1, M3 and M4 must be settled before a second site is deployed.

## The cut of phase 1A

The sixteen packages of section 9 of the plan stand, and one is put before them:

- **P1A-0** (what gate 0 left): rules first, then the product, the model and the harness. The fence of
  m1; the rollback check of M1; the ledger of M2; the registration of M3; the ruling on m3's two
  simplifications. It ends with a survey of known seeds and a fresh range under the new ledger.

Four packages gain something:

- **P1A-1** (schema): the audit class on the receipt; a check of the journal mode whenever a database
  file is opened (decision 87); SQLite reads that do not take the write lock; if a database host
  exists, the owner's run of the load tool first.
- **P1A-4** (access): the role of the principal who expunges.
- **P1A-14** (backup and restore): a restore says what it waits for and what the operator can do; a
  backup whose counter disagrees with its rows is refused; the online backup under a held write
  transaction is tried first, as nobody has confirmed it. The limits above that need two sites are
  shown by histories in the harness: a completion its peer answers later, and a start while the peer
  can be reached.
- **P1A-16** (end to end): a fresh range of the fuzzer's seeds at the gate's commit, reported as a
  rate.

Phase 1B takes M4, judging the whole buffer at every handshake (T-4) and work moved outside the counter
(decision 56).

## What is asked of the owner

1. Accept the seven race tests without a proof, or have them taken further.
2. Confirm the cut of phase 1A as above, P1A-0 first, or change it.
3. Run the load tool on the intended database host before P1A-1, if one exists.
4. For phase 1A, as the plan lists: approve the download of the PDF viewer, `sudo` in the Linux
   distribution for the systemd sandbox path, and a second Linux distribution.

## Verification

The lead's, from a clean checkout at `69f09d6`, with phase 0 enforced: the restore in locked mode, the
build with warnings as errors, the format check and the pull-request guard each exit 0. On SQLite 2,732
tests passed, 34 were skipped by provider and none failed. Against the reference model 1,200 passed. On
PostgreSQL 19 in a throwaway container 2,766 ran, none failed, none pending, none excused; the
replication tests are 2,114 of 2,114. The commits after it change documents only. The fuzzer's gate was
not taken again, as the product's code, the model and the fuzzer are those of `ab0feb8`.
