# P0-19: review record, part 3 (the scans under the counter)

**State: merged (pull requests 82 and 83); the long work under the timeouts follows in a
pull request of its own.** Part 3 asked what a writer makes the database read while it holds the
counter, whether an index is missing, and what the long work of a site costs under the timeouts.
An engineer (Opus, high) built a guard and measured; a reviewer (Opus, xhigh) attacked the result
with a PostgreSQL 19 of its own; a second engineer (Opus, high) made the review's changes. The
figures and the table of scans are in
[the evidence](../evidence/P0-19-scans-under-the-counter-2026-12-04.md).

## What was shown

- **No index is missing.** A whole run on PostgreSQL sends 217 distinct statements under the
  counter (96 reads, 121 writes). Nineteen of them read a growing table whole, or by a condition
  no ordinary index serves well. None is cured by an index: each needs another query or another
  table, and each is listed with its cost and the phase that owns it.
- **One query was changed.** Each stream's lowest sequence was found by grouping the whole
  change log, under the counter in the responder's handshake. It is now found by stepping
  through the log's index, one probe for each stream and each origin. On a log of a million
  changes that had never been pruned, the handshake held the counter for about 20 ms where it
  had held it for 82 to 89 ms.
- **One index was removed.** Nothing reads the generation store by its source.
- **Every other index is needed.** With each of the twenty dropped in turn, the guard reports a
  statement of the product that then reads a table whole.

## The guard

On PostgreSQL every statement a writer sends under the counter is planned by the server with
sequential scans off, when the test's database is released. The test fails where a growing table
is read whole, or through an index whose first column the condition does not use, unless the
statement is one of the known scans, each named by its whole text. A pass shows that some index
serves the condition. It does not show the read is cheap: a condition met by most of a table
passes. The guard sees only what the suite runs on PostgreSQL.

## The review's findings and the rulings

All ten findings were accepted.

| # | Found | Ruling and change |
|---|-------|-------------------|
| 1 | The walk of the index never checked that a step had advanced. On SQLite an identifier stored in a form the product does not write compares after its own value, the same row is found again, and the walk goes on for ever holding the write lock. Shown by a test. | Each step must be after the last in the rules' order of identifiers, or the walk throws. |
| 2 | The guard took a whole index read as bounded wherever a limit stood above it, even through a sort or a join that reads all its input first. Shown by a test. | A limit bounds a read only through nodes that pass rows through. |
| 3 | A known scan was matched by table and condition, so a new statement reading the same table whole passed. Shown by a test. | Each known scan is named by its statement's whole text. |
| 4 | After a prune and until the next vacuum, the first probe of each stream passes over every removed entry: 89 to 194 ms for two streams of 300,000 changes, against 5 ms after a vacuum. No worse than the grouping it replaced. | The conditions of the measured figure are stated. The figure at the full volume is measured with the long work. Recording each stream's lowest sequence at a prune would be a new stored fact: to the gate 0 report. |
| 5 | The text said more of the guard than a pass proves, and did not say what it does not see. | Rewritten. |
| 6 | Three texts contradicted the code, among them the reason given for letting the walk order identifiers. | Corrected: both providers keep identifiers, as the product writes them, in the rules' order; the walk is let through because the set of streams it returns asks no rule's question of the order. |
| 7 | The counts of statements counted twice what two processes both sent. | Corrected to distinct statements. |
| 8 | One test passed with the change taken out. | It now checks the shape of the probe. |
| 9 | The removed index is unused. A database created before the change keeps it. | Nothing to change: no database of the product exists yet. |
| 10 | The walk costs one statement for each stream and each origin, plus one. | Noted. |

Found sound: the walk returns what the grouping returned on both providers, for data as the
product writes it; the allowance in the ordering guard matches three statements exactly.

## A ruling of the lead that the review made stronger

The lead ruled that the walk should fail on meeting a stream twice. The reviewer showed that a
step back to a stream not yet met would pass that check, and asked for a strict advance in the
rules' order instead. That is what was built.

## Long work under the timeouts: measured, and what follows

Measured on the development machine at a million changes. Any transaction that holds the
counter for more than five seconds fails every local write that arrives meanwhile, with the
retryable error.

| Work | Measured |
|------|----------|
| Seed load | Cannot complete: the server ends the session at the idle limit, inside the first flush |
| Re-projection at a release that changes the rule version | The counter held for more than 40 minutes, not finished |
| Activity audit retention | The counter held for 32 to 33 s |
| A puller's handshake with 5,000 changes buffered | The counter held for 20 to 23 s |
| Pruning a prefix of a million changes | The counter held for 17 s |
| One retention purge step | The counter held for 11 to 16 s |
| Seed export | A read held open for 35 s, the longest gap 14 s of the 30 s limit |

Ruled to be built now, each with a test and measured again: the re-projection's search by key
and its write of only what changed; the seed load's own limits and its receipts without a read
each; pruning in bounded transactions; audit retention as one query; the seed export's document
built after its read is closed; the buffer read by stream, reason and waiting identifier.

Carried to the gate 0 report with the figures: judging the whole buffer again at every handshake
(a question for the rules, T-4); work moved outside the counter (decision 56); the retention
purge step (phase 1B).

## Left open

- The design says SQLite runs with a write-ahead log; nothing in the product sets the journal
  mode. Outside this package; settled at gate 0 (decision 87): the provider sets it.
- One whole run on PostgreSQL on the development machine failed one test with a connection
  refused for want of a free local port, and passed when run again.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite on SQLite, the pull-request guard for each branch against the
one before, and the whole suite on PostgreSQL 19, each under a time limit.
