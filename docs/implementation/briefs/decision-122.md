# Brief: the build of decision 122

**Roles:** the author of the specification tests, the modeller, a Convergence engineer (the product) and
the fuzzer's engineer, each Opus, high; one adversarial reviewer, Opus, highest effort, for each part.
**Branches:** one for each pull request, named in the ledger as they open.

## Goal

Two histories can join today and nobody is told. A site is put back to an earlier state, gives the last
sequence its peer has received to another change, prunes by age to exactly there, and the two exchange
again. The peer needs nothing that was pruned, so the pruned-history check is silent; no row is left to
compare, so I-10 is silent too. Seeds 104,362 and 105,422 are this. The rules close it since decision 122
(row 122 of the [log](../decisions.md); rules K-1, K-4, I-5, I-7 and I-10; cases C-152 to C-165), and
nothing of the behaviour is built.

What the row rules, in five parts:

1. **The log start.** For each stream a site keeps the sequence and the identifier of the last change
   below its rows: the last one pruned, or the one a seed's starting cursor names. Every comparison of
   I-10 takes it as a row that is held.
2. **A site without its peer's `Site` row takes no answer for the current incarnation's.** Until it holds
   the row, no answer lifts a fence, ends the alert of a refusal as not registered, or lowers a mark. The
   transaction that applies the row judges the answer of the exchange it belongs to.
3. **A peer registered again starts with no report.** What its current incarnation said last is cleared.
   The fence of a refusal, and what an older instance said of its own stream, stay.
4. **Registering again asks a second question:** how many changes of the site's own streams are pruned
   that the peer never acknowledged. The request acknowledges exactly that number.
5. **Commits are durable** on both databases.

## What exists, and what later rows added

By the ledger, the data model and [the decisions of P1A-1](../P1A-1-decisions.md), P1A-1 built three
things of decision 122:

| Built by P1A-1 | What it is | What is missing |
|---|---|---|
| The table `ChangeLogStart` | keyed by `OriginSiteId` and `OriginIncarnation`; `Sequence`; `ChangeId`, the only column that may be null | nothing writes it and nothing reads it |
| The field `SiteState.LastReportedIncarnationsWithoutPeerRow` | may be null; the last answer of a peer that this site has not registered | the same |
| The settings of durable commits | `synchronous=FULL` on every SQLite connection; `synchronous_commit` on, as a startup parameter, on every PostgreSQL connection; a check of the server's `fsync` that a program can call at its start | part 5 of the row is closed here. The programs that call the check are the hosts', by the review of P1A-1 |

No other table or field was built for the cases below. **No schema change is expected in this package.** The
number of changes is counted when the request is judged and is not stored. Whoever finds that a field is
missing stops and says so. A database pruned before this change has no log start and stays silent until
its next pruning; nothing is released, so nothing is migrated.

Later rows and reviews sent these to this package:

| From | What | Part |
|---|---|---|
| Row 122 | the contract needs a second pair of acknowledgement and refusal. The tests of C-142 and C-049, `Finding_55` of the fuzzer's third round, the fuzzer's registration step and the reduced history of seed 104,362 acknowledge the number. The retention histories, which register again and assert nothing, acknowledge it and assert | A |
| Row 146 (5) | the exchange that lifts a fence registers the peer in the same transaction. Without the `Site` row that is the transaction that applies the row: it lifts the fence, then registers, then records the kept report | B |
| Review of 146 and 147, R3; row 148 (2) | without the row, an older instance lowers a mark that the current one gave, and the restore opens whole without what the current one wrote. Both sides do it today | B |
| Row 148 (1) | a restore without the row knows an older instance, for the pruned-history check and for whether its peer is out of reach, by the kept reports and that instance's answer. The new clauses of C-161 | B |
| Row 148 (1), the data model | `OlderPeerAnswered`: without the row, an answer that is not shown to be an older instance's clears it, so that the last answer counts | B |
| Row 148 (1), the model | it keeps every report in its order, as I-5 says, and not the last word for each incarnation; the ruling holds also at a completion that asks nobody | B |
| Row 150 (2) | an older instance answers the second completion at a restore without the row, whose mark stands. Two rows on each side. Nothing fails today when the model's condition is taken out | B |
| The author of the specification tests | a load that rejoins, without the row, replays on both sides where row 148 (1) has it open degraded. A test needed one more answer to get past that. The extra answer goes once part B is in | B |
| The fuzzer's document | `s105422-two-histories-joined-past-a-pruned-stream` leaves the known findings for the fixed set | A |
| The fuzzer's document | `i10-no-identifier` holds that a seed of a pruned head names no change. A seed names it now, so the facts are stated again. The seeded fault I19-I10 is found by that history alone and wants another | A |

The owner accepted decision 122 without a second number for the highest head a site ever offered. That
is settled and is not raised again.

## The cases

"Contract" means a specification test through the shared contract. Each entry of that column is by reading
the rules and the coverage document, and is the first thing the test's author establishes. Where a clause
cannot be driven so, the author says which, and each side holds it by tests on its own host.

| Case | What it asks | Who can show it | Part |
|---|---|---|---|
| C-152 | put back, deregistered, pruned to exactly the peer's position, registered again: the site stops as gone back, whichever side asks | contract, once it has the second number | A |
| C-153 | the same, pruned past that position: pruned history at the peer, and no stop as gone back | contract | A |
| C-154 | two sites that have pruned every row they held: no alert, also after a registration again and after a first seed | contract. It is the case against a false stop | A |
| C-155 | a restore asks its peer from the peer's own log start: the peer holds another change there, and the restore stops | contract, twice: the peer pruned its copy, and the peer was seeded there | A |
| C-156 | a backup taken after the registration: the restore stops before its adoption | contract | A |
| C-157 | a backup taken before the registration: the new instance stops at the next exchange, by the log start of a stream it no longer writes under | contract; the last sentence wants two sites initialised apart | A |
| C-158 | a seed's starting cursor names its change from the exporter's log start | contract | A |
| C-159 | without the row, an older instance's answer lifts no fence, before the row is applied or after; the current one's does | contract, with two instances of the peer; a handshake alone, then a pull, shows both moments | B |
| C-160 | the same of the alert of a refusal as not registered; a row that the override applies decides nothing | contract; the last sentence wants the row held for skew | B |
| C-161, first half | without the row, an older instance lowers no mark; the current one's next report does | contract | B |
| C-161, the clauses of row 148 (1) | what an older instance has pruned does not stop the restore, and it opens degraded on the acknowledgement | contract where the pull does not bring the row. Where it does, by row 148, the older instance has to be a restore itself, or each side has a direct test | B |
| C-162 | the peer has pruned its own `Site` row: the alert of pruned history, also at a site that has not registered that peer, and the refusal's alert or fence beside it | contract, with two sites initialised apart. Its second half needs the number of part A | B |
| C-163 | an alert of pruned history after a registration again: gone until the current incarnation reports, there at once for an older one's word | contract | A |
| C-164 | after a registration again, an older instance that asks first is not heard of a retired stream until the current one has reported | contract, with an older instance that holds no row of the site, as in C-144 | A |
| C-165 | the number: refused until exactly that number is given; both numbers; nothing changed by a refusal; 100 and not 1000 at a restored site | contract, once it has the second number | A |
| Row 150 (2) | see above | **not through the contract:** both completions have asked before either is answered, and the contract cannot have a third action done between two others. Tests on the model's own host and on the product's | B |
| Part 5 of row 122 | the commit is on disk before the answer | no test shows a power cut. The settings are read back, by P1A-1's tests | closed |

Seed 105,422 is a first registration, which asks no number, at a site put back after its seed was
exported. No case has it. See the first open question: it is settled before the tests of part A.

## The parts and their pull requests

**Two parts, one after the other, each with one round of each engineer.** Durable commits are no part.

- **Part A, the log start and the registration again:** C-152 to C-158, C-163 to C-165, both seeds.
- **Part B, a site without its peer's row:** C-159 to C-162, and rows 146 (5), 148 (1) and 150 (2).

Part A goes first. It closes the silent divergence, which is the worst of what is open and the one that
surveys keep meeting. The second half of C-162 acknowledges the number that part A brings. And part B
works in the restore code that decisions 146 to 150 have just changed, where a round of its own keeps the
review readable. Nothing in part A waits for part B.

Each part merges in this order. The guard refuses a pull request that changes `Spec` or a design document
beside production code; the hosted checks run every specification test against the model with the pending
list ignored, so the tests cannot merge before the model passes them.

| Step | Pull request | Waits for | Pending |
|---|---|---|---|
| 0 | the rules: what the open questions change. For part B also the sentence of the data model on `OlderPeerAnswered`, which changes no field, just before B2 | the rulings | a new case gets no line here: a line without a test fails the meta-test |
| 1 | the contract, the simulator, the specification tests and the model together, with what the fuzzer allows while the model is ahead. Nothing under `src` | 0 | one line for each case of the part, which the product takes off |
| 2 | the product, its simulation host and its own tests; the fuzzer's allowances out, its new histories in | 1, the review, the from-clean run | every line of the part comes off |
| 3 | the seeded faults | 2 | none |

**The tests that exist already and register a peer again** (C-142, C-049) are not put on the pending list:
their cases pass today and must go on doing so. They give the number as a literal, in step 1. Until step 2
the product's host takes the number and passes over it. A test that expects the *refusal* is one of C-165
and is pending.

## What each side builds

**The contract and the simulator** (the author of the specification tests; the simulator's side with them).
Part A: registering a peer takes a second acknowledged number and its refusal gives both, each on its own;
the words of the action say what the number counts. Part B: what `RestoreBackup` and `CompleteRestore` say
of an older instance at a restore without the row is brought up to row 148 (1), where it is not already.

**The product.** Part A:

- Every transaction that prunes writes the log start with the rows it removes, for each stream, the
  copies of the peer's included. The load of a seed writes one for each starting cursor above zero, with
  no identifier where the seed names none. A backup carries the table and a restore keeps it.
- The comparison of I-10 asks it in every place: either side's handshake; a request for changes, at the
  responder; the answer to the incarnation call, at a load, an enabling, a completion and a start.
- The identifier a site *gives* comes from it too: with each starting cursor of a seed, and with the
  cursor that a restore keeps for the incarnation it retires.
- Registering again counts the number, refuses, and only then clears. The clearing covers the row's
  reports and the three `PeerReported...` fields of `SiteState`, as the data model lists them. It keeps the
  row's own fence, which today is set from the site's state alone, and `OlderInstancesServeFrom`.

Part B:

- No answer lifts, ends or lowers anything while the `Site` row is not held. The transaction that applies
  the row, a batch or a release from the buffer in an exchange, merges what was kept, then judges the answer
  of its own exchange, then lifts, registers and records, in that order.
- The last answer of a peer that is not registered is kept in the field above, and the alert of pruned
  history is judged from it. Registering the peer moves it to the peer's row.
- The check of a restore, at the adoption, at a completion and at a handshake, knows an older instance by
  the kept reports and the answer. `OlderPeerAnswered` follows the same judgement. An enabling's check stays.

**The model**, from the rules and the contract, never reading the product: the same behaviour, and every
report kept in its order. Its tests of its own host hold what the contract cannot drive.

**The fuzzer:** below.

## What to watch

- **Two rows are called the peer's.** The `Site` row is replicated and says which incarnation is current.
  The `ReplicationPeer` row is site-local and says that the peer is registered. Part B is about a site
  without the *first*. The three fields `...WithoutPeerRow` are about a site without the *second*. All four
  combinations occur, and C-162 asks for a site that holds neither row. Name in each test which is missing.
- **What is kept, and where.** Every report on incarnations is kept in its order until the row arrives
  (`PendingIncarnations`). Where the peer serves its streams from, and what it acknowledged, is kept once,
  the last answer replacing the one before, an older instance's included. The judgement of row 148 (1)
  reads the first. Read from the second it fails in the case that matters: the current instance reports,
  the older one answers after it, and the knowledge is gone.
- **Without the row an older instance is known for two things only:** the pruned-history check of a
  *restore*, and whether its peer is out of reach. Its answer still gives the mark, and it is not dropped
  as a report. A seed and an enabling are not covered. To use the judgement anywhere else is a fault.
- **The answer belongs to its exchange.** The row is judged with the answer of the exchange that applies
  it. Where no exchange applies it (the override of T-6), nothing is judged. The mark is not lowered in that
  transaction: it falls with the current incarnation's next report.
- **The registration inside that transaction writes an audit event.** It comes after the merge and after
  the fence is lifted, and only where nothing else refuses the site's writes. The merge may have just told
  the site that it is retired.
- **Below, at and above the log start are three answers.** Above, the rows are compared. At it, the
  identifier. Below it nothing is concluded by I-10, and the alert of pruned history is the peer's. An
  empty identifier is no evidence, on either side.
- **No false stop.** This is the worst that part A can do: a healthy site that stops for good. C-154 is
  the test, and each place that compares wants it. The admission of a received change goes on reading the
  rows alone (D-7).
- **The log start does not fall and is not touched by deregistering or registering.** It is the start of
  the log beside it: a backup brings its own, a seed brings none but its starting cursors.
- **Which acknowledgement the number uses.** The peer's row as it stands, whichever incarnation of *this*
  site recorded it: K-1's reading gives 1000 in C-165 where 100 is right. It counts for nothing where the
  *peer's* instance that gave it is no longer current. The site's retired streams count, and a stream never
  acknowledged counts from its first change. So a peer registered, not heard, deregistered and registered
  once more is asked about everything pruned. That is meant.
- **The registration of a restore uses the same write.** Only a registration that finds a deregistered
  row clears anything; a restore's first one must not lose the answer it has just heard.
- **The pruned-history check of a restore asks no stored fence** (rows 149 and 150). The alert at an open
  site does (row 84). Part B touches both.
- **Lean on no race.** By decision 151 the model lacks the turn between a completion's decision to ask and
  the answer; the generator gets no race of a completion, an enabling or two pulls until that package is
  built. Nothing here waits for it: what needs two calls under way is held by tests on each side's own host.
  A finding of a race written by hand is read by the two conditions of row 151.
- **`WaitsForCurrentInstance`** stays as inexact as the review of decisions 146 and 147 found it (R6). The
  package of the restore tool settles its sense. Here only what row 148 (1) says of `OlderPeerAnswered` changes.

## What the fuzzer can show

- **By comparison:** a fault in one side alone, and both seeds. While both sides are wrong in the same way
  it says nothing.
- **At a convergence point:** that two sites hold different changes at the same coordinates, which is how
  104,362 was found.
- **Not at all today:** that a restore opened without what its peer's current instance wrote (R3). The
  sites have settled by the time the ledger asks. Only a fact at the opening shows it.
- **Not at all:** durable commits, and row 150 (2).

Its histories, each held by facts. Each is run once with the wrong reading beside it in product and model
alike, and a fact fails; without that it is not finished.

| History | The wrong reading |
|---|---|
| seeds 104,362 and 105,422, reduced | the log start is kept and not compared |
| C-153 | a peer below the log start shows that the site has gone back |
| C-154 | the log start is one off; an empty identifier counts as another change |
| C-155, the peer seeded and the peer pruned | only a site's own stream has a log start |
| C-158, and `i10-no-identifier` stated again | a seed names no change where the exporter pruned the row |
| C-165: a number too low, too high, exact, both numbers; and the restored site | any number that is high enough does; K-1's reading of the acknowledgement; retired streams are not counted |
| C-163 and C-164 | the registration clears nothing; it clears the older instance's word too |
| C-159 and C-160 | any answer lifts and ends without the row; nothing lifts or ends once the row is there |
| C-161, R3's own history | an older instance lowers the mark. The fact is the mark after its answer, and the step of the next completion |
| C-161 with pruning, with the acknowledgement and without | without the row no older instance is known; only the last report is kept |
| C-162 at a site that has not registered its peer | the alert rests on a registered peer's row alone |

The convergence point and the registration step give both numbers where both are asked. The generator gains
one macro for part A (deregistered, put back, written, pruned, registered again), behind a new first seed so
that no known seed draws anything else, with a counter and a floor.

## Done when

For each part, in the ledger's words and not in counts alone:

- **Specification tests:** every case of the part has at least one, from the side that asks and from the
  side that answers where the case says "whichever side asks"; they pass on the model and on the product,
  and no line of the part is pending.
- **The model's own tests and the product's own:** every clause that the author of the specification tests
  could not drive, named; for part B the rows of row 150 (2), each shown to fail where the condition is
  taken out; and for the product each place that compares, each place that gives an identifier, and that a
  prune and its log start commit together or not at all.
- **The wrong readings** in the table above are each excluded by a named test on each side, and not by a
  history alone.
- **The fuzzer:** its histories with their facts, both seeds clean and in the fixed set, no allowance left,
  the whole project and the long seeds clean.
- **The seeded faults**, one at least for each row of the table, each found by what its line names. I19-I10
  has a history again.
- **The adversarial review** of model, product and tests together, its findings answered.
- **A from-clean verify** on SQLite and on PostgreSQL, before the product merges.
- **A hosted survey** at the product's head: a range that is known clean, and one never drawn. Whatever the
  new one finds is ruled on, not explained away.

## Rules of the work

As in [the brief of P0-8](P0-8.md) and the independence of section 3 of the
[implementation plan](../../implementation-plan.md): the product's engineer reads neither the model nor the
fuzzer; the modeller reads neither the product nor its tests; the fuzzer's engineer finds and does not fix.
No new package. Every run under a hard time limit; PostgreSQL only where the lead says; nothing sent
outside. Whoever finds a rule silent or wrong says so and stops at that point.

## Open questions

Kept apart from the brief: none is decided by it.

1. **Seed 105,422 needs a case, before step 1 of part A** (the lead; the architect writes it). The rules
   already give the answer (K-1, I-10; K-4 on a first registration), so no rule changes. But no case has a
   site that is put back after its seed was exported and then prunes, and a specification test must name
   one. *Recommended:* a pull request of the rules alone.
2. **Which acknowledgement counts where the registering site holds no `Site` row of the peer** (the lead;
   the architect writes it). K-4 takes it "as the row gives it"; K-1 counts none until the row arrives.
   There an older instance's report may have replaced the current one's, and a higher number of it would
   keep the question from being asked. *Recommended:* K-1's reading, so that the number counts from the
   first change; one clause of K-4, with the first question. That point of part A waits; the rest does not.
3. **Should the shared contract show the log start of each stream** (the lead, before step 1 of part A)? *Recommended:* yes, in what
   it shows of replication, beside the cursors. Every history then compares it after each pruning, where
   today only a rare one would tell that it is wrong. No specification test may rest on it alone.
4. **Whether the two generator macros of decision 151's package are built first** (the lead). The one that
   puts a site back beside an older instance of its peer would reach C-164's surroundings. *Recommended:* no;
   the histories hold it, and neither part should wait.
5. **The question at a seed** (the owner). Row 122 leaves open whether the seed command first makes one
   exchange with a database of this site that it finds on the machine. Nothing here needs the answer.
   *Recommended:* it is asked with the brief of the package that writes that command, as the row has it.
6. **Who calls the check of `fsync`** (the lead). By the review of P1A-1 no program does yet.
   *Recommended:* it stays in the hosts' brief, and the ledger's row for decision 122 says so.
