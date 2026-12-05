# P0-19: review record, the long work under the timeouts

**State: open (pull request 84).** Part 3 measured what
the long work of a site costs while it holds the counter, at a million changes, and six changes
were ruled to be built ([part 3](P0-19-part-3.md)). An engineer (Opus, high) built them and
measured again; a reviewer (Opus, xhigh) attacked the result on SQLite and on a PostgreSQL 19 of
its own; the same engineer made the review's changes and measured what the review found
unmeasured. The figures are in
[the evidence](../evidence/P0-19-scans-under-the-counter-2026-12-04.md).

None of the six changes what a transaction writes, the order in which a site judges, or which
rule applies. Each does the same work with fewer statements, or in more than one transaction
where no rule asks for one.

## What was built, and what it measured

On the development machine, PostgreSQL 19 in a container with default settings, a debug build,
a million changes. "Held" is the time the counter was held.

| Work | Before | After |
|------|--------|-------|
| a. Re-projection | Held for more than 40 minutes, not finished | Rows are found by key and only those that differ are written: 18.6 s held where 12,280 rows differed; 36.1 s where all 147,600 did. Still one transaction |
| b. Seed load | Ended by the server at the idle limit | Completes. The load asks for no statement or idle limit of its own, and inserts its receipts without a read for each. 110 s held in the first measurement, 223 to 260 s in the second (see "Not shown") |
| c. Pruning a prefix of a million changes | One transaction, 16.9 s held | 101 transactions of at most 10,000 rows, the longest held 645 ms; the pass takes 36.7 s where it took 17 s |
| d. Activity audit retention, nothing due | 33.1 s held | 37 ms held: only the receipts old enough on the wall clock are read |
| d. The same, 61,500 events due and acknowledged | Not measured | 31 transactions of at most 2,000 events, the longest held 3.4 s; the pass takes 42.8 s |
| e. Seed export | A read held open for 34.9 s, the longest gap 13.7 s of the 30 s limit | The document is built after the read has ended: the read 7.4 s, the longest gap 0.9 s |
| f. A batch received with 5,000 changes buffered | The whole buffer read, 13 ms a statement | The buffer read by stream, reason and waiting identifier, 3 ms; the batch's time is unchanged, as it is the batch's own changes |

Two settings arrive with their defaults: the most rows one transaction of pruning removes
(10,000), and the most activity audit events one transaction of retention removes (2,000).

## The review's findings and the rulings

All twelve findings were accepted.

| # | Found | Ruling and change |
|---|-------|-------------------|
| 1 | No pass of activity audit retention that removes events had been measured, and the removal searched every tracked row once for each event and forgot each receipt by a statement of its own: 31.9 s for 4,000 events on a test database. | Each event is found by its key; receipts are forgotten 500 to a statement (1.7 s for the same 4,000). Measured at the volume it still held the counter for 15.7 s in one transaction, so the events one transaction removes are bounded. |
| 2 | Setting pruning's bound to the largest integer overflowed, and every prune threw. Shown by a test. | Computed without overflow; the test is kept. |
| 3 | The test of the retention period skipped the exact tick at which an event falls due. | The exact tick is tested. |
| 4 | The new read of receipts takes every audit receipt older than the period, of either class, so on a site older than the period it grows with the administrative events, which are never removed. | Measured: 121 to 132 ms for 68,882 receipts, the pass 551 to 582 ms held. Narrowing it needs the class stored on the receipt, a new stored fact: to the gate 0 report. |
| 5 | Nothing showed that lifting the limits is what lets the seed load complete. | Measured with only that call taken out: the load completes too, its longest gap 20 s of the 30 s limit. The first failure was of an older build. The lift stays, as the gap grows with the seed; by these runs it would reach the limit at a seed of 1.2 to 1.9 GB (an estimate). |
| 6 | The port said only a seed load asks for the lift, and nothing enforced it; under the single committer the limits stayed lifted for the parts that followed; two texts said the load holds the counter, which on PostgreSQL it does not, as an empty site has no counter row to lock. | The lift throws where the database holds a counter. The single committer puts the limits back as the part that asked commits. The texts are corrected. Each has a test that fails without the change. |
| 7 | The test of the lift could not tell one that ends with the transaction from one that lasts the session, as the pool resets a returned connection. | The test reads the limits on the load's own connection as its commit returns, before the reset; it fails with a lift that lasts the session. |
| 8 | The re-projection figure did not say how many rows were written, and each row written cost a read by key. | The rows are counted, the case where every row differs is measured, and the rows to write are read 500 to a statement (60 statements where there were 12,314). |
| 9 | The handshake after a prune was measured only with the whole log pruned, where the prune itself marks the dead entries. | Measured with half of a stream pruned, before a vacuum: 28 to 32 ms held, within the spread of a log never pruned in the same container; the walk's probe 5 to 6 ms, against 1 ms after a vacuum. |
| 10 | Three of the new tests passed with their change taken out. | Noted: the condition was one failing test for each change, and it was met. One of the three now fails as well. |
| 11 | The guard passed the new receipt read without naming it, and the entry for the whole-buffer read named the wrong owner. | The description of the engine lists the read; the entry names its three readers and the owner of each. |
| 12 | Three small errors in the texts, one of them in a commit message. | Corrected, the commit message by the message of a later commit. |

Found sound by the review: the writes of a re-projection are the same; the seed's receipts need
no read, as the load refuses a database that has a counter and a failed load rolls back whole;
each part of a prune is a whole judgement of the prefix from the stream's first row, so writers
between the parts give what successive passes would give; the read of receipts old enough on the
wall clock is a superset of what the old pass removed; the seed export reads nothing after its
snapshot; the buffer's rows are judged in the same order. No existing test was changed.

## What the changes did not reach

- **A transaction of activity audit retention is not under a second.** Each one reads every due
  receipt and every due event again before it removes its 2,000. With a smaller bound the
  transactions are more and the read is the same. Reading the due events a page at a time would
  need the database to order identifiers or text, which the ordering guard refuses, or the class
  stored on the receipt (finding 4). To the gate 0 report with finding 4.
- **A re-projection is still one transaction**, 19 to 36 s at this volume. Moving it outside the
  counter is the question of decision 56, carried to the gate 0 report by part 3.
- **A puller's handshake with 5,000 changes buffered still holds the counter for about 20 s.**
  It judges the whole buffer again (T-4), a question for the rules.
- **Pruning in parts takes twice as long in all**, as each part reads the facts, the buffer and
  the purge rows again. The longest hold is what was asked for.

## Not shown

- **Why the seed load took twice as long in the second measurement.** The first measured 110 s;
  the second, on a volume built again in a new container on the same day, 201 to 260 s in five
  runs, with and without the later changes. The engineer puts it down to the machine: the seed
  export's read, whose code did not change, was slower by a fifth to a half that evening. The
  lead's whole run on PostgreSQL was slower too (49 minutes against 33 for the branch before),
  so the lead timed the same five classes of existing tests on PostgreSQL at the commit before
  the long work and at the commit after the review's changes, one after the other on a fresh
  container: 937 s and 920 s. Run again in the same container, the first commit took more than
  1,200 s. The code is not slower by that measure. The machine was in other use during the
  second measurement and the lead's runs, which the lead learned afterwards; every figure
  marked as taken after the review may be higher than a quiet machine would give. The seed
  load was not measured again.
- The bounded activity pass was not measured on SQLite at the volume.
- The handshake after a half prune, and the seed load without the lift, are one run each; the
  volume has two streams only.
- Every figure is from a container on a development machine. None is of the reference hardware.

## Found by the lead's verification

The first whole run failed one architecture test, on both databases: the call that lifts the
limits sent the product's first raw statements, from the class that makes every replicated
write, and the test that keeps raw SQL away from replicated rows refuses any it is not told
of. The engineer and the reviewer had run only the two test projects they changed. The
statements set two session parameters and name no table. An engineer (Sonnet) moved them into
a type of their own, and that type alone is listed in the test's exceptions, so that the
exception covers nothing added later to the class that writes. The test fails again with the
line taken out. Recorded as decision 60, with the ordering allowance for the walk of the
index and the seed load's own limits.

The second whole run failed the check of what was skipped: one new test that needs a PostgreSQL
server stood outside the folder whose tests may be skipped where there is no server, which is
the Windows runner. It was moved there; the list of allowed skips is unchanged.

## Left open

- One whole run of the engineer's on PostgreSQL failed one test of derived data delivered in
  random orders, which the harness judged stalled; it passed when run again alone. It did not
  recur in the lead's three whole runs on PostgreSQL.
- One of those three runs failed one test with a connection refused for want of a free local
  port, as one run of part 3 did. Twice now in about six whole runs on the development
  machine, never on the runner: the harness opens connections faster than that machine's
  system frees their ports. The last run had no failure.

## As verified

By the lead from a clean state, each step under a time limit: restore in locked mode, build with
warnings as errors, the format check, the pull-request guard, the whole suite on SQLite
(2,000 tests ran; 34 that need a PostgreSQL server were skipped) and on PostgreSQL 19 (2,034
tests, none failed, none skipped).
