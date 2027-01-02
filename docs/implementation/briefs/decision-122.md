# Brief: the build of decision 122

**Roles:** the author of the specification tests, the modeller, a Convergence engineer (the product) and
the fuzzer's engineer, each Opus, high; one adversarial reviewer, Opus, highest effort, for each part.
**Branches:** one for each pull request, named in the ledger as they open.

## Goal

Two histories can join today and nobody is told. A site is put back to an earlier state, gives the last
sequence its peer has received to another change, prunes by age to exactly there, and the two exchange
again. The peer needs nothing that was pruned, so the pruned-history check is silent; no row is left to
compare, so I-10 is silent too. Seeds 104,362 and 105,422 are this. The rules close it since decision 122
(row 122 of the [log](../decisions.md); rules K-1, K-4, I-5, I-7 and I-10; cases C-152 to C-165, and
C-195 by row 152 and C-196 by row 153), and nothing of the behaviour is built.

What the row rules, in five parts:

1. **The log start.** For each stream a site keeps the sequence and the identifier of the last change
   below its rows: the last one pruned, or the one a seed's starting cursor names. Every comparison of
   I-10 takes it as a row that is held.
2. **A site without its peer's `Site` row takes no answer for the current incarnation's.** Until it holds
   the row, no answer lifts a fence, ends the alert of a refusal as not registered, or lowers a mark. The
   transaction that applies the row judges the answer of the exchange it belongs to.
3. **A peer registered again starts with no report.** What its current incarnation said last is cleared.
   What an older instance said of its own stream stays. A fence there is none to keep, by row 153.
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
| The settings of durable commits | `synchronous=FULL` on every SQLite connection; `synchronous_commit` on, as a startup parameter, on every PostgreSQL connection; a check of the server's `fsync` that a program can call at its start | part 5 of the row is closed here. No program calls the check yet. That stays in the hosts' brief and is not owed here |

No other table or field was built for the cases below. **One new field is expected in this package, and one
changed stored form, both in part B.** The field is that of row 154. The changed form is that of
`ReplicationPeer.LastReportedIncarnations`: the column stays, and its value holds, beside the list, the
incarnation that the instance which gave the report writes under (row 165 (2)). The comparison of the data
model's fields does not see that change. The number of changes is counted when the request is judged and is
not stored. Whoever finds that a field is missing stops and says so. A database pruned before this change has
no log start and stays silent until its next pruning; nothing is released, so nothing is migrated.

Later rows and reviews sent these to this package:

| From | What | Part |
|---|---|---|
| Row 122 | the contract needs a second pair of acknowledgement and refusal. The tests of C-142 and C-049, `Finding_55` of the fuzzer's third round, the fuzzer's registration step and the reduced history of seed 104,362 acknowledge the number. The retention histories, which register again and assert nothing, acknowledge it and assert | A |
| Row 146 (5) | the exchange that lifts a fence registers the peer in the same transaction. Without the `Site` row that is the transaction that applies the row: it lifts the fence, then registers, then records the kept report | B |
| Review of 146 and 147, R3; row 148 (2) | without the row, an older instance lowers a mark that the current one gave, and the restore opens whole without what the current one wrote. Both sides do it today | B |
| Row 148 (1) | a restore without the row knows an older instance, for the pruned-history check and for whether its peer is out of reach, by the kept reports and that instance's answer. The new clauses of C-161 | B |
| Row 148 (1), the data model | `OlderPeerAnswered`: without the row, an answer that is not shown to be an older instance's clears it, so that the last answer counts | B |
| Row 148 (1), the model | it keeps every report in its order, as I-5 says, and not the last word for each incarnation; a completion that asks nobody checks nothing for pruned history, whatever the site keeps of an earlier report (I-7, row 168 (1)) | B |
| Row 150 (2) | an older instance answers the second completion at a restore without the row, whose mark stands. Two rows on each side. Nothing fails today when the model's condition is taken out | B |
| Row 152 | C-195, for seed 105,422; and the number at a site that holds no `Site` row of the peer, a clause of K-4 and of C-165 | A |
| Row 153 | C-196: a refusal that comes back after the site has itself deregistered the peer records nothing. It replaces what row 122 (3) says of the row's own fence | A |
| Row 154 | C-197: the comparison of I-10 reads the streams whose incarnation the peer does not know, also in the report of the peer's current incarnation. That report bounds what is asked of an older instance (C-198), and the site raises an alert for what it lacks. A mark falls for the site's own retired streams too (C-199) | B |
| Row 155 | an enabling that finds the peer deregistered here in its transaction goes on as at a site with no peer, whatever became of its call, unless the answer shows a going back. Both sides take a mark from the current incarnation's answer today, and stay isolated at an older one's | A |
| Row 157 | C-200: a restore left with no peer, or an enabling, opens over whatever waits in the buffer, and reports what waits for a missing dependency as lost history at once. Today it stays closed. A purge that waits for a missing dependency accounts for no change that waits for its entity; the model counts it, and follows | B |
| Row 162 | what the first step of part B left open at a site without the row: a refusal recorded between a handshake and the row, an answer that finds a mark standing, what is dropped of an older instance's report; and the alert of row 154 (4) at an instance that stops as gone back | B |
| Row 163 | from a start on another rule version the last pull counts no more for retention, at every site; C-075 is amended | B |
| Row 165 | an enabling at a restore stopped at pruned history reports the step and no refusal; without the `Site` row a registration again keeps one word of the last report, and C-163 is amended; going back is asked before the clock at every attempt to adopt | B |
| Row 167 | the alert of pruned history at a site that holds the `Site` row of its peer and never registered that peer, a clause of C-162. It is judged from the kept answer there as at a site without the row | B |
| Row 168 | what a site keeps of an earlier report stops no restore. The word of an instance learned later to be an older one, on the stream it writes under, outlasts the next report and a registration again, and C-163 is amended. What an enabling reports that the pruned-history check refuses, and that it keeps nothing of the peer's report, which the product keeps today; the incarnation of an instance that has gone back | B |
| The author of the specification tests | a load that rejoins, without the row, replays on both sides where row 148 (1) has it open degraded. A test needed one more answer to get past that. The extra answer goes once part B is in | B |
| The fuzzer's document | `s105422-two-histories-joined-past-a-pruned-stream`, a known finding that both sides share, is restated in step 1 as the product behind the model, and goes to the fixed set in step 2 | A |
| The fuzzer's document | `i10-no-identifier` holds that a seed of a pruned head names no change. A seed names it now, so the facts are stated again. The seeded fault I19-I10 is found by that history alone and loses it: see what the fuzzer can show | A |

The owner accepted decision 122 without a second number for the highest head a site ever offered. That
is settled and is not raised again.

## The cases

"Contract" means a specification test through the shared contract. Each entry of that column is by reading
the rules and the coverage document, and is the first thing the test's author establishes. Where a clause
cannot be driven so, the author says which, and each side holds it by tests on its own host. "The first site"
is the one a world initialises, and the second is seeded from it. The first holds no `Site` row of the second
until it first pulls from it, so most cases without the row need no other world.

| Case | What it asks | Who can show it | Part |
|---|---|---|---|
| C-152 | put back, deregistered, pruned to exactly the peer's position, registered again: the site stops as gone back, whichever side asks | contract, once it has the second number | A |
| C-153 | the same, pruned past that position: pruned history at the peer, and no stop as gone back | contract | A |
| C-154 | two sites that have pruned every row they held: no alert, also after a registration again and after a first seed | contract. It is the case against a false stop | A |
| C-155 | a restore asks its peer from the peer's own log start: the peer holds another change there, and the restore stops | contract, twice: the peer pruned its copy, and the peer was seeded there. The first site has pulled from the second before the backup | A |
| C-156 | a backup taken after the registration: the restore stops before its adoption | contract; the first site has pulled from the second before the backup | A |
| C-157 | a backup taken before the registration: the new instance stops at the next exchange, by the log start of a stream it no longer writes under. Where the peer had received one change more, it stops only when it asks itself (row 156) | contract; for the last sentence the site has not pulled from its peer before the backup | A |
| C-158 | a seed's starting cursor names its change from the exporter's log start | contract | A |
| C-159 | without the row, an older instance's answer lifts no fence, before the row is applied or after; the current one's does | contract, with two instances of the peer; a handshake alone, then a pull, shows both moments | B |
| C-160 | the same of the alert of a refusal as not registered; a row that the override applies decides nothing | contract, in a world whose second site is initialised by itself (below); the last sentence wants the row held for skew | B |
| C-161, first half | without the row, an older instance lowers no mark; the current one's next report does | contract | B |
| C-161, the clauses of row 148 (1) | what an older instance has pruned does not stop the restore, and it opens degraded on the acknowledgement | contract where the pull does not bring the row. Where it does, by row 148, the older instance has to be a restore itself, or each side has a direct test | B |
| C-162 | the peer has pruned its own `Site` row: the alert of pruned history, also at a site that has not registered that peer, and the refusal's alert or fence beside it | first half: the same world as C-160. Second half: contract as it stands; the first site has never pulled, the second deregisters it; needs the number of part A. Row 167's clause: the same with one answered pull first, and no pull while the site is deregistered | B |
| C-163 | an alert of pruned history after a registration again: gone until the current incarnation reports, there at once for an older one's word | contract | A |
| C-164 | after a registration again, an older instance that asks first is not heard of a retired stream until the current one has reported | contract, with an older instance that holds no row of the site, as in C-144. That history prunes and registers again, so it may meet the number as well | A |
| C-165 | the number: refused until exactly that number is given; both numbers; nothing changed by a refusal; 100 and not 1000 at a restored site; everything pruned at a site without the peer's `Site` row | contract, once it has the second number. The restored site has pulled from its peer before the backup. For the last clause the site has never pulled from its peer, which has pulled from it: it deregisters the peer, ages, prunes and registers it again. The peer's row keeps the acknowledgement meanwhile, so the wrong reading can be told | A |
| C-195 | put back after its seed was exported, pruned to exactly the seed's position, the seeded peer registered for the first time: the site stops as gone back, whichever side asks. It is seed 105,422 | contract; it needs no number | A |
| C-196 | a pull that the peer refuses as deregistered, beside the deregistration of that peer: read-only where the deregistration was refused, writing and free to register again where it was accepted | contract, as a race whose outcome is read afterwards; it expects neither order. What the race cannot promise is held by direct tests on each side, which hold the answer back (row 153): a pull, once for each refusal, let through after the deregistration; an enabling refused as deregistered, in the same way; and a pull refused as deregistered, let through after the peer was deregistered *and registered again*, which fences the site, with the alert | A |
| C-197 | the peer holds the site's changes and no row of it: a site put back stops at the first exchange, whichever side asks, and a restore of it before its adoption; where the peer has received one change more than the restore holds, the restore opens and raises an alert for what it lacks | contract as it stands, with two sites: the site prunes the creation of its row before the peer has received anything, is restored, and registers the peer again, which meets the number of C-165. It has pulled from the peer before the backup that is restored | B |
| C-198 | a restore from a sound backup asks an older instance for nothing of a stream that the current one reports without its incarnation, while it lacks it; no stop later | contract, by reading: the peer is the first site and is restored from before it first pulled, its older instance beside it. It is restored with the site out of reach and opens degraded; with the site in reach it stops at pruned history. The sound backup is taken once before the peer's current incarnation has reported and once after: the first shows that the alert may not rest on the peer's last report of incarnations | B |
| C-199 | the peer is put back during the replay to before it held the site's row: the mark of the site's own stream falls, and the restore opens | contract, by reading: the restore is stopped before its replay. The state the peer is put back to is taken after it has registered the site and before its first pull, and the peer has written nothing of its own since that the site received | B |
| C-200 | a restore with rejoin, and an enabling, whose rows hold the peer deregistered and a change waiting for what that peer holds: open at once, the change reported; applied after a registration again | contract, by reading: the peer creates a project, is backed up and restored, and writes a page in that project under its new incarnation. The site pulls through the page only, which brings the new stream and not the old one, so the page waits for the project. It deregisters the peer, is backed up, and is restored, once with rejoin and once isolated and then enabled. It registers the peer again and pulls everything | B |
| Row 150 (2) | see above | **not through the contract:** both completions have asked before either is answered, and the contract cannot have a third action done between two others. Tests on the model's own host and on the product's | B |
| Row 162 (2), (4) | a refusal recorded while a pull that will bring the row is under way, once with the same fence standing from before; an older instance's answer that finds a mark standing, and one of an instance not known so | **not through the contract**, for the same reason as row 150 (2): tests on each side's own host | B |
| Row 162 (5), the rule versions | the current instance, on another rule version, answers a handshake; then an older one on the site's own sends a request; then the row comes. Retention purges nothing of a delete in the current stream, held past the minimum age, until the current one has answered again and runs the site's version. Beside it: a first contact without an acknowledgement, whose pull goes on counting | the contract sets a site's rule version, so through it as far as the order can be driven, perhaps with the row held for skew and the override as in C-160; the test's author establishes that. Otherwise each side's own host | B |
| C-075, as row 163 amends it | a site started on another rule version purges nothing by retention before its next pull has completed; once to the peer's own version, and once back to an older one that it had refused | contract, by reading: a change of build is an action of it. The new moment is a test under a subject of its own until both sides have it, and then one of C-075: the pending list goes by case or subject and not by test, so a line for the case would skip what it holds today | B |
| C-163, as row 165 (2) amends it | without the row, the alert on what the instance that reported last, in an answer or a request, has pruned of its own stream stands from a registration again on, and goes with the next report if that says otherwise | contract. The new moment is a test under a subject of its own until both sides have it, as for C-075 | B |
| Row 165 (1), (3) | an enabling at a restore stopped at pruned history, once adopted and once not; an instance that holds another change than its peer and whose clock is out, at a load and at a start | contract, for the start too, since the simulator of this part's first step lets an instance reach its peer from its start; row 143 had asked for a test on each side's own host | B |
| C-163, as row 168 (2) amends it | at a site that holds the `Site` row, the alert on the report of an instance learned later to be an older one stands until the current one reports; on that instance's own stream it stands beyond that, and from a registration again on | contract, by reading: the peer deregisters the site, writes, prunes that by age and registers the site again; the site pulls, shows the alert and is backed up. The peer is restored from before those writes, its old instance beside it. The site pulls from the new instance, and then from the old one, which fences itself and reports its fence in the answer; the new one pulls from the site, which brings it the fence. The old instance and the site are lost, and the site is restored with rejoin from that backup. The alert is looked at after the load, after the first exchange with the new instance, and after a registration again. Two more: the new instance learns the fence only after it has answered the restored site, and the alert returns with the fence; and the old instance, put back so that it serves everything, says so to the site before the new one reports, in a handshake that brings none of the changes, and no alert comes of its first word. A subject of its own until both sides have it | B |
| Row 168 (1) | the word of the peer's current instance is in the backup, and only an older instance, or nobody, answers the load: no stop, at a completion either; degraded on the acknowledgement. Once the current one answers, a restore still replaying stops, and one open degraded keeps its alert. That passes also where a completion asks the kept word only of what lies below a mark that stands, as the model's did. Two more do not, where a completion comes before the first handshake of the replay, which replaces that word: the peer's current instance, put back to before its pruning, answers the load and serves everything, and the restore does not stop, at a completion that asks nobody either, and opens at its mark; and, at a restore without the peer's `Site` row, an older instance gives the mark, and a completion that finds that mark standing does not stop the restore on the current one's kept word | contract, by reading: the peer has been restored before, and the site knows both instances before it shows the alert and is backed up. The other two say what the rule gives, and not how a test is built | B |
| Row 168 (3), (4), (5) | an enabling refused by the pruned-history check reports the step, the site's incarnation and no refusal, and raises no alert of I-10; an open site never restored that has gone back names its incarnation, and one that was retired first its own; the backup of a restore stopped at pruned history, loaded with the peer out of reach, has not stopped | contract, by reading. For the alert, the peer holds changes of a retired stream of the site whose incarnation it does not know, as in C-197; it holds the product to the rule once that alert is built | B |
| Row 162 (1), (3), (5) | the alert of a refusal as not registered ends at a refusal of another kind without the row; the alert for what a site lacks, at an instance that stops; each item that goes and each that stays | contract, by reading, as far as it shows the item; otherwise each side's own host | B |
| Part 5 of row 122 | the commit is on disk before the answer | no test shows a power cut. The settings are read back, by P1A-1's tests | closed |

**The world of C-160 and of the first half of C-162.** In every world of today the second site holds the first
one's `Site` row and has it registered, so it can refuse it as deregistered and never as not registered. The
contract gains an option in step 1 of part B: the second site is initialised by itself, and neither registers
the other. A world has one administrator and one jobs runner, so **the author of the specification tests first
establishes who acts at the second site, and says so before building.** C-160 is then, with A the first site:

1. A registers B. B#1 is backed up, and only then registers A.
2. B#2 is restored from that backup with rejoin while A is out of reach, and opens degraded on the
   acknowledgement. It is B's current incarnation and has not registered A.
3. B#2 pulls from A, and A keeps its report. **B#2 must not be able to write at that answer:** K-4 has a
   restore that rejoins register its peer at the first answer at which the site may write, and B#2 would then
   refuse nobody. By the rules a wall clock ahead by more than the skew bound does it (T-5).
4. A pulls B#2 and is refused as not registered. A pulls B#1, which has A registered and brings the row: the
   alert stands.

For the second sentence of the case B#2's clock is put right, B#2 registers A, and A pulls B#2. This is by
reading the rules. If step 3 cannot be driven so, the author says so, and each side has a direct test.

## The parts and their pull requests

**Two parts, one after the other, each with one round of each engineer.** Durable commits are no part.

- **Part A, the log start and the registration again:** C-152 to C-158, C-163 to C-165, C-195,
  C-196, both seeds.
- **Part B, a site without its peer's row:** C-159 to C-162, C-197 to C-200, and rows 146 (5), 148 (1), 150 (2),
  154 and 157.

Part A goes first. It closes the silent divergence, which is the worst of what is open and the one that
surveys keep meeting. The second half of C-162 acknowledges the number that part A brings. And part B
works in the restore code that decisions 146 to 150 have just changed, where a round of its own keeps the
review readable. Nothing in part A waits for part B.

Each part merges in this order. The guard refuses a pull request that changes `Spec` or a design document
beside production code; the hosted checks run every specification test against the model with the pending
list ignored, so the tests cannot merge before the model passes them.

| Step | Pull request | Waits for | Pending |
|---|---|---|---|
| 0 | the rules. For part A, row 152 with this brief, and rows 153 and 155. For part B, rows 154 and 157; then, in the documents pull request of the field, just before step 2, the sentence of the data model on `OlderPeerAnswered`, which changes no field, and the field `SiteState.PeerReportedUnknown` of row 154 (4) | nothing | C-195 and C-196 get no line here: a line without a test fails the meta-test. The field's pull request brings a line for the data model's comparison, which fails on a field that is in the document and not in the product; step 2 takes it off |
| 1 | the contract, the simulator, the specification tests and the model together, with what the fuzzer allows while the model is ahead. Nothing under `src` | 0 | a line for each case of which a test fails on the product, which the product takes off |
| 2 | the product, its simulation host and its own tests; the fuzzer's allowances out, its new histories in | 1, the review, the from-clean run | every line of the part comes off |
| 3 | the seeded faults | 2 | none |

**The tests that exist already and register a peer again** (C-142, C-049) are not put on the pending list:
their cases pass today and must go on doing so. They give the number as a literal, in step 1. Until step 2
the product's host takes the number and passes over it. A test that expects the *refusal* is one of C-165
and is pending. The helper of C-142's tests registers again with whatever number the refusal gave, and serves
two histories whose numbers differ: it takes a literal for each.

**A case that passes on the product gets no line.** C-154 should pass today, since without a log start
nothing can stop falsely, C-196 by reading, and C-153 perhaps. A line would skip the test
against a false stop on the product just while the comparison is built.

## What each side builds

**The contract and the simulator** (the author of the specification tests; the simulator's side with them).
Part A: registering a peer takes a second acknowledged number and its refusal gives both, each on its own;
the words of the action say what the number counts. What the contract shows of an instance's replication
gains the log start of each stream, its sequence and its change, beside the cursors, so that every history
compares it; the model and the product's simulation host each fill it from their own. The contract's comment on
refusals in the handshake gains the exception of row 153. No
specification test rests on it alone: the outcome is what the rules promise. Part B: the world of C-160
above; and what `RestoreBackup` and `CompleteRestore` say of an older instance at a restore without the row is
brought up to row 148 (1), where it is not already; and the alert of row 154 (4).

**The product.** Part A:

- The table is there and nothing in the product reaches it: its ports gain the reading and the writing.
- Every transaction that prunes writes the log start with the rows it removes, for each stream, the
  copies of the peer's included. The load of a seed writes one for each starting cursor above zero, with
  no identifier where the seed names none. A backup carries the table and a restore keeps it.
- The comparison of I-10 asks it in every place: either side's handshake; a request for changes, at the
  responder; the answer to the incarnation call, at a load, an enabling, a completion and a start.
- The identifier a site *gives* comes from it too, in two places: with each starting cursor of a seed, and
  with the cursor that a restore keeps for the incarnation it retires.
- An older instance's word of another change at one sequence raises the alert at once, also where that
  instance does not know the stream's incarnation (C-164's last sentence; I-10: a report gives every stream,
  "whether or not it knows the stream's incarnation"). The product's check reads only the streams of the
  incarnations the peer knows today. Only what lies above the fence waits for the current incarnation's report.
  This is for an instance that the site knows to be older, and for a stream that the site does *not* write
  under.
  What any instance says of the stream the site writes under, where it does not know the incarnation, and the
  current incarnation's own word of a retired one, stop the site: both are part B's (row 154), and are not read
  in part A, as today. The model does the same.
- What a site reports of the head of its own stream is no third place. I-10 asks for an identifier from
  whatever says how far a side has *received* a stream, and each side compares only the streams of its own
  site, so nobody reads one there. It may stay empty where the log is pruned to the head. Nothing is built for
  it and no test asks for it.
- Registering again counts the number, refuses, and only then clears. The clearing covers the row's
  reports and the `PeerReported...` fields of `SiteState`, as the data model lists them. It keeps
  `OlderInstancesServeFrom`.
- A deregistered row never holds a fence, so a registration again has none to keep (row 153, which replaces
  row 122 there). The transaction that records a refusal, as deregistered or as not registered, looks whether
  the peer is deregistered here by then. If it is, it records nothing of the refusal, neither on the row nor on
  the site's state. A pull still stores the counter and answers with the refusal (I-9), not as out of reach.
- That check stands where a refused *call* is recorded as well as where a refused exchange is. At an enabling
  the product today takes a deregistered peer for one it holds no row of, fences the site's state, and opens
  read-only for good. The state is for a site that holds no row at all.
- An enabling looks in its transaction whether the site has deregistered the peer meanwhile, after the
  comparison of I-10 and before it makes anything else of the answer (row 155). If so, it goes on as at a site
  with no peer, the answer set aside whole, whoever gave it: no mark and no giver of one, no report, no
  incarnations, no check for pruned history. A site that holds no row for the peer is not meant: its enabling
  registers the peer at the answer, as it does today. Today an older instance's answer leaves the site
  isolated, and the current one's puts it into maintenance for good. A change that waits in
  the buffer still keeps such an enabling closed after this step: K-4 already says that it does not, but that
  is row 157, and part B's.
- The comparison of I-10 asks that a row lie no higher than what the site has received of the stream: a row
  above that is no evidence. Only a forged delivery puts one there.

Part B:

- No answer lifts, ends or lowers anything while the `Site` row is not held. The transaction that applies
  the row, a batch or a release from the buffer in a pull of the site's own, merges what was kept, then judges
  the answer of its own exchange, then lifts, registers and records, in that order.
  A site that its peer pulls from judges nothing in its buffer (T-4, row 164 (1)), so a row that waits there
  is not applied then.
  That answer counts as of its handshake (row 162 (2)). A refusal recorded since, by another exchange or call,
  stands, and under its fence the transaction does not register the peer. The same refusal met a second time is
  recorded since as well, though the state shows no difference, so comparing the fence before and after does not
  tell. A pull does not outlive its process, so the order may be kept in memory, as long as every pull,
  completion and enabling runs in the service that does the replication. For the enabling no document says so
  yet: that is owed by the package of the hosts, or else a stored order is.
- Where another exchange was answered since that handshake, whoever answered it, the transaction writes nothing
  of its own answer: not its pull, its heads or its versions. Where the transaction registers the peer, it moves
  the answer kept in the field below to the new row. If each handshake writes what it was answered there, the
  field always holds the latest and can simply be moved. An answer that this site refused for its rule version
  counts as one answered since. The answer to a call does not, and leaves no word on pruning in that field or
  on the peer's row (I-5).
- Where the peer was registered between that handshake and the transaction, for the first time or again, by an
  operator or at the answer to a restore's own call, the transaction writes nothing of its own answer to the
  peer's row: no pull, no heads, no versions (row 169). It records them only where it registers the peer itself
  and no other exchange was answered since. What the answer lifts and ends, it lifts and ends all the same. What
  a handshake recorded on a peer's row that stood then stays, unless the peer was registered again since.
- A refusal by the peer is not such an answer: as deregistered or for a rule version, it ends the alert of a
  refusal as not registered without the row too (row 162 (1)).
- What is dropped of a kept report when the row shows its sender to be an older instance is listed in K-1, item
  by item (row 162 (5)). Of its word on pruning, only that on the stream it writes under is kept. The rule
  versions last heard stand, whoever gave them: nothing names the giver, and no field is owed for it. But
  where the acknowledgement kept is an older instance's, seen after the merge, the last pull counts no more,
  whoever answered it: `LastSuccessIncarnation` is emptied, and the rest of the pull's record stays. Otherwise
  X-3 reads one instance's versions beside another's pull, and a purge can follow. Where no acknowledgement is
  kept, as at a first contact, the current instance's pull goes on counting. A pull that an older instance
  answered goes whole. A request that names no incarnation leaves no versions, but for a refused one; its word
  on incarnations is merged.
- At a start on a build whose rule version is not the one in `ProjectionRuleVersion`, later or earlier, the
  same field is emptied for every peer, in the transaction that sets that version (X-3, row 163). This holds
  at every site, and for a state that was put back.
- **The product:** the load of a backup, or its adoption, re-projects before the instance exchanges or opens,
  where the build's rule version differs from the one that the backup's projections were computed under, and
  sets `ProjectionRuleVersion` with it (P-9, row 163). Kept as the backup had it, that version is false until the
  next start. A start on a build of that same version, within the freshness window, then finds nothing to do,
  and retention can purge while the peer runs another.
- A refusal as deregistered that an enabling's call meets is recorded also where another enabling has
  taken the site out of open isolated since the call (K-4, row 162 (2)). An enabling at a site that was not
  open isolated before its call makes none, and records nothing (K-2, row 164 (2)).
- An enabling at a restore or a seed load that has stopped at pruned history, and is not open isolated, reports
  that step, with the incarnation where one was adopted, and no refusal. So does one that called while the
  site was open isolated and finds it so stopped after another enabling (K-2, row 165 (1)). But the answer to
  its call is compared first: one that shows that the instance has gone back stops it, whatever another enabling
  has made of the site meanwhile (I-10, row 164 (2)).
- A registration again at a site without the peer's `Site` row leaves one entry of `LastReportedIncarnations`:
  the incarnation the last reporter writes under and where it serves that stream from, where the site has not
  received every change below it. The next report replaces it. It is not moved to `OlderInstancesServeFrom`
  before the row shows that instance to be an older one, or no report would replace it (K-4, row 165 (2)).
  The product's field is a list of incarnations and does not name who gave the report, and it is written at an
  answer and at a request. `WatermarksReportedBy` and `LastSuccessAnsweredBy` do not tell which of the two
  came last. So the field has to hold the giver, as `UnregisteredPeerReport` does, in the one value and with
  no new column; the giver is the incarnation it writes under, and not the one it names as current. Dropping
  what an older instance reported, when the row comes, needs it as well (row 162 (5)).
- At a site that holds the `Site` row, the report of another instance replaces the kept one but for one entry:
  from where the old giver serves the stream it writes under, which goes to `OlderInstancesServeFrom`. It goes
  there only where the site has not received every change below it, asked once the new report is merged.
  Received is what counts, and not the fence, which may rise later: the need is judged when the alert is
  read, as it is for what an older instance says as one (K-1). While the old report is kept, what its giver
  says later of that stream, as an older instance, is written into it, also where nothing of it is then
  kept beside the report: so its last word is the one that moves. A message that does not say
  from where the stream of an incarnation that it reports is served is refused as malformed, or is an answer
  that cannot be read, whoever gives it, and replaces nothing, here or in `OlderInstancesServeFrom` (row
  170 (3)). A registration again there keeps
  the same entry where the giver is known as an older instance by then. Until the next report the kept one
  raises the alert whole. At a peer never registered the entry stays in the field of `SiteState` (row 168 (2)).
- An enabling that the pruned-history check refuses reports that step, the incarnation that the site goes on
  writing under, and no refusal. It stores nothing of what the peer's answer reports for I-10: none of the
  `PeerReported...` fields (row 168 (3)).
- A load of a backup starts with neither `PrunedHistory` nor `PrunedHistoryPeer` (row 168 (5)).
- On the answer to the call of a load, a completion, an enabling or a start, the comparison of I-10 comes
  first, then the pruned-history check where one is made there, then the clock and the counter (row 165 (3)).
- The last answer of a peer that is not registered is kept in the field above, and the alert of pruned history
  is judged from it, whether or not the site holds the peer's `Site` row (row 167). Registering the peer moves
  it to the peer's row. The same field holds, beside that answer and by incarnation, from where each older
  instance serves the stream it writes under, which the next answer does not replace and the registration
  moves to `OlderInstancesServeFrom` (row 162 (5)).
- The comparison of I-10 reads every stream of this site that a report names, at each place that compares
  (row 154): of the stream the site writes under, whichever instance reports it, one that the site knows as
  neither current nor older included; of a retired one, from the peer's current incarnation too. Such a stream,
  where the reporter does not know its incarnation, still gives a restore no mark, raises no fence and is not
  asked for.
- The head of such a stream is kept with the current incarnation's last report, in the field that is there.
  Until the site has received as much, an older instance is asked for nothing of it (C-198), and once the site
  is open the alert of row 154 (4) stands. Which streams the report named without knowing the incarnation goes
  into a new field, `SiteState.PeerReportedUnknown`, written and cleared with the heads, also at the answer to
  a call. The peer's last report of incarnations is not written there and does not serve.
  The stop as gone back does not end that alert, and an instance that never opened shows none (row 162 (3)).
  Nor does it stand while the peer is deregistered here, since nothing the peer reported is read then (K-4).
- A mark falls for this site's own retired streams as for the peer's; a stream reported without its
  incarnation, or not at all, leaves the mark at what the site has received (C-199).
- The open check of a restore, or an enabling, that is left with no peer passes over everything that waits in
  the buffer (C-200). It keeps in `OpenedOver`, as a seed's does, the changes that wait for a missing
  dependency, and so reports them at once, but for those that are reported with a purge that waits as unknown
  or for clock skew (D-10). What waits for skew or as unknown keeps its own alert and is not in the field.
- The check of a restore, at the adoption, at a completion and at a handshake, knows an older instance by
  the kept reports and the answer. `OlderPeerAnswered` follows the same judgement. An enabling's check stays.
  But an older instance's answer to a completion's call that finds a mark standing does not set the field; at a
  restore without the row one from an instance not known so clears it, as any other does (row 162 (4)).

**The model**, from the rules and the contract, never reading the product: the same behaviour, and every
report kept in its order. By row 153 it stops fencing a site that has deregistered the peer meanwhile, at a
pull and at an enabling, and by row 155 such an enabling makes nothing of the answer. Its
tests of its own host hold what the contract cannot drive.

**The fuzzer:** below.

## What to watch

- **Two rows are called the peer's.** The `Site` row is replicated and says which incarnation is current.
  The `ReplicationPeer` row is site-local and says that the peer is registered. Part B is about a site
  without the *first*. The three fields `...WithoutPeerRow` are about a site without the *second*. All four
  combinations occur: C-162 asks for a site that holds neither row, and its clause of row 167 for one that
  holds the first and not the second. Name in each test which is missing.
- **What is kept, and where.** Every report on incarnations is kept in its order until the row arrives
  (`PendingIncarnations`). Where the peer serves its streams from, and what it acknowledged, is kept once,
  the last answer replacing the one before, an older instance's included. The judgement of row 148 (1)
  reads the first. Read from the second it fails in the case that matters: the current instance reports,
  the older one answers after it, and the knowledge is gone.
- **Without the row an older instance is known for two things only:** the pruned-history check of a
  *restore*, and whether its peer is out of reach. Its answer still gives the mark, and it is not dropped
  as a report. A seed and an enabling are not covered. To use the judgement anywhere else is a fault.
- **The answer belongs to its exchange.** The transaction that applies the row judges the answer of the
  exchange it belongs to, and no earlier one, also where the row had waited in the buffer since another.
  Where it belongs to no exchange (the override of T-6), no answer is judged. The mark is not lowered in
  that transaction: it falls with the current incarnation's next report.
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
  acknowledged counts from its first change. At a site that holds no `Site` row of the peer no
  acknowledgement counts (row 152), and it is asked about everything pruned: it cannot tell whose word the
  kept one is. Whether the row is held is looked at when the request is judged. A peer registered, not
  heard, deregistered and registered once more is asked about everything pruned too. Both are meant.
- **The registration of a restore uses the same write.** Only a registration that finds a deregistered
  row clears anything; a restore's first one must not lose the answer it has just heard.
- **The pruned-history check of a restore asks no stored fence** (rows 149 and 150). The alert at an open
  site does (row 84). Part B touches both.
- **Lean on no race.** By decision 151 the model lacks the turn between a completion's decision to ask and
  the answer; the generator gets no race of a completion, an enabling or two pulls until that package is
  built. Nothing here waits for it: what needs two calls under way is held by tests on each side's own host.
  A finding of a race written by hand is read by the two conditions of row 151. C-196 is a race of a pull and
  an administrator's action, which races can hold today, and its test expects no order.
- **`WaitsForCurrentInstance`** stays as inexact as the review of decisions 146 and 147 found it (R6). The
  package of the restore tool settles its sense. Here only what row 148 (1) says of `OlderPeerAnswered` changes.

## What the fuzzer can show

- **By comparison:** a fault in one side alone, and so both seeds while the model has the rule and the
  product has not. From step 2 of part A on the contract's log starts are compared as well, and one that is
  wrong at one side shows after the pruning that wrote it. While both sides are wrong in the same way it says
  nothing.
- **At a convergence point:** that two sites hold different changes at the same coordinates, which is how
  104,362 was found.
- **Not at all today:** that a restore opened without what its peer's current instance wrote (R3). The
  sites have settled by the time the ledger asks. Only a fact at the opening shows it.
- **Not at all:** durable commits, and row 150 (2).

**In step 1 of part A the log start differs in every world:** the contract shows it, the seeded second site has
one at once, and the product writes none before step 2. The allowance therefore excuses that field, not single
histories, and nothing else: a stop that the model makes and the product does not is a difference still, and
is excused by the history's name. Seed 105,422 is one, and 104,362 another where it is run. Both allowances
go in step 2.

Its histories, each held by facts. Each is run once with the wrong reading beside it in product and model
alike, and a fact fails; without that it is not finished.

| History | The wrong reading |
|---|---|
| seeds 104,362 (C-152) and 105,422 (C-195), reduced | the log start is kept and not compared; its sequence is one off, and the stop does not come |
| C-157 where the peer had received one change more than the site had written at its backup | the cursor of the retired stream names no change where the row was pruned, and two histories join in silence |
| C-153 | a peer below the log start shows that the site has gone back |
| C-154 | the log start has the right sequence and a neighbouring change's identifier, which gives a false stop |
| C-155, the peer seeded and the peer pruned | only a site's own stream has a log start |
| C-158, and `i10-no-identifier` stated again | a seed names no change where the exporter pruned the row |
| C-165: a number too low, too high, exact, both numbers; and the restored site | any number that is high enough does; K-1's reading of the acknowledgement; retired streams are not counted; the log start's sequence is one off, and so is the number |
| C-165 at a site without the peer's `Site` row | the acknowledgement counts as the peer's row gives it |
| C-163 and C-164 | the registration clears nothing; it clears the older instance's word too |
| C-159 and C-160 | any answer lifts and ends without the row; nothing lifts or ends once the row is there |
| C-161, R3's own history | an older instance lowers the mark. The fact is the mark after its answer, and the step of the next completion |
| C-161 with pruning, with the acknowledgement and without | without the row no older instance is known; only the last report is kept |
| C-162 at a site that has not registered its peer | the alert rests on a registered peer's row alone |
| C-162 at a site that holds the `Site` row of its peer and has never registered it (row 167) | the kept answer is written, or judged, only where the `Site` row is lacking |
| C-197, put back and restored | a stream whose incarnation the reporter does not know is left out of the comparison |
| C-198 | such a stream is taken for one of which the current incarnation has received nothing |
| C-199 | only marks of the peer's own streams fall |
| C-200 | a site with no peer waits for what only a peer could bring |

**One wrong reading has no history: that an empty identifier counts as another change.** Once a seed and a
restore name their change from the log start, nothing in the contract brings a side without an identifier to a
comparison; only a database pruned before this change would. Each side holds it by a direct test, with a
cursor or a seed that names no change. The seeded fault I19-I10 plants that reading: it is given to the
product's direct test, or plants something else. The fuzzer's engineer says which.

The convergence point and the registration step give both numbers where both are asked. The generator gains
one macro for part A (deregistered, put back, written, pruned, registered again), behind a new first seed so
that no known seed draws anything else, with a counter and a floor. The two macros of decision 151's package
are not built first: C-164 rests on its history, and neither part waits for them.

## Done when

For each part, in the ledger's words and not in counts alone:

- **Specification tests:** every case of the part has at least one, from the side that asks and from the
  side that answers where the case says "whichever side asks"; they pass on the model and on the product,
  and no line of the part is pending.
- **The model's own tests and the product's own:** every clause that the author of the specification tests
  could not drive, named; for part B the rows of row 150 (2), each shown to fail where the condition is
  taken out; and for the product each place that compares, each of the two places that give an identifier,
  and that a prune and its log start commit together or not at all.
  For C-196, beside what its row names: the enabling for each kind of answer that row 155 lists, the
  counter that a refused pull stores, and a refusal as not registered recorded after the deregistration,
  which the race's second test cannot tell.
- **The wrong readings** in the table above, and the one below it that has no history, are each excluded by
  a named test on each side, and not by a history alone.
- **The fuzzer:** its histories with their facts, both seeds clean and in the fixed set, no allowance left,
  the whole project and the long seeds clean.
- **The seeded faults**, one at least for each row of the table, each found by what its line names. I19-I10
  is found by a direct test, or plants something else.
- **The adversarial review** of model, product and tests together, its findings answered.
- **A from-clean verify** on SQLite and on PostgreSQL, before the product merges.
- **A hosted survey** at the product's head: a range that is known clean, and one never drawn. Whatever the
  new one finds is ruled on, not explained away.

## Rules of the work

As in [the brief of P0-8](P0-8.md) and the independence of section 3 of the
[implementation plan](../../implementation-plan.md): the product's engineer reads neither the model nor the
fuzzer; the modeller reads neither the product nor its tests; the fuzzer's engineer finds and does not fix.
No new package. Every run under a hard time limit; PostgreSQL only where the lead says; nothing sent
outside. Whoever finds a rule silent or wrong says so and stops at that point. The fuzzer's engineer
follows the reading rule of [its document](../fuzzer.md): histories, facts, counters and floors come from the
rules, the decisions and the model, and are committed before anything else is read; and a new history is run
with the same wrong reading in both sides.

## The owner's question

Row 122 leaves one question to the owner: whether the seed command first makes one exchange with a database
of this site that it finds on the machine it loads into, and goes on only when acknowledged. Nothing here
needs the answer. It is asked with the brief of the package that writes that command.
