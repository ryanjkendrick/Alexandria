# Brief P1A-1 follow-up: what the review of P1A-1 decided

**Roles:** the specification-test author, the modeller, a Convergence engineer and the fuzzer engineer (each
Opus, high), and one adversarial reviewer (Opus, highest effort). **Branches:** one for each part, named in
the ledger as they open.

## Goal

Decisions 126 to 134 came out of the review of P1A-1 and of the reference model's work on decision 125.
Decisions 135 to 139 came out of the review of this package's own specification tests and of the model's
work on a survey's findings. Decisions 140 and 141 came out of building the model to the others: the
sentences the rules did not say where the model had to choose, and the rounds at the end of a judging. This
package builds them all, and closes cases C-167 to C-181 and what decision 130 adds to C-149.

**Where it stands.** The specification tests, the contract's new words and the model are built and are one
change (the model passes every test of the package with the pending list ignored); the fuzzer follows a
model that is ahead of the product, with each difference recorded against its decision. The product is the
part still to build, and the table's first column is its work.

**Decision 130 is a defect of the code on `develop`, in the product and the model alike**, and is the reason
this package comes before any further package of phase 1A that writes a creation. A creation stamps the
defaults nobody chose with the creation's HLC. While two sites are apart, one restricts the profiles a
project may use and the other sets only that project's default profile: after the merge the restriction is
gone. In the same way a password is emptied or a disabled account enabled.

| Decision | Product | Model | Tests |
|---|---|---|---|
| 126, a rejected change is served like any other | nothing changes, by reading | serves by the received cursor, not by "forged and rejected" | C-167; a product test of a restored origin that is served a rejected publication |
| 127, the rejection comes before the three cases of D-7 | nothing changes, by reading | nothing changes | C-168 |
| 128, the receiving site may publish the generation itself | nothing changes | the invariants of G-6 and N-3 leave out what the rule names | C-169 |
| 129, the load of a seed judges its chunk sets | the load judges each set, stores neither chunks nor vectors of a faulty one, and names the generation | the same | C-170 |
| 130, a creation writes only what it was given | three payloads with optional fields; a row can hold a register with no HLC, also through a seed; a creation that gives nothing writes nothing | the same | C-171, C-172, C-173, C-149's addition, each in both orders |
| 131, a change that contradicts itself is rejected | the comparisons leave "cannot read" and become a rejection as a fault, asked before the wait; two more comparisons (a publication's identifier, the generation a set names) | the same | C-174 |
| 132, K-2 | nothing changes | what an instance with no incarnation commits stores the counter, and so does its service when it stops | the model's own test changes |
| 133, tables beside an empty history | the migration looks for tables first, then reads the history; on PostgreSQL its own question for tables | none | the product's migration tests |
| 134, a blank media type is not given | nothing changes | a blank is stored as the default | the contract's words; the fuzzer's known finding moves to the fixed set |
| 135, a contradiction is judged before the dependencies | the check stands between "cannot read" and the missing dependencies, not in the rule's own application and not after the wait | the same place in its own order | C-175, and C-174 as before |
| 136, what the two changes give; a wrong page is rejected | the embedding set's payload gains the page or document of its source; a publication or a set that gives another page or document than its source has is rejected after the dependencies; check how the page of an attachment whose row is gone is found (see below) | the publication gives its page, the set its two versions and its configuration; the same rejection; removals by a purge then agree with the product's | C-174's new lines |
| 137, a refused message's versions | one condition in each of the two refused branches: record unless the sender is known to be an old instance | the same condition | tests of a refused request and a refused answer |
| 138, one order and one turn | the buffer is judged in one pass and then what waited, in rounds; a change held for skew at its turn is not asked again in that judging, nor are the later ones of its stream whose HLC is no lower | at the end, rounds and not "the lowest ready one, then look again"; a dependency released from skew before a change's turn does not send it to the end | C-180 |
| 139, a purge released from the buffer bounds the judging | the buffer in parts at a handshake, before a batch and at the override, as a batch is cut today; the override raises the clock and writes its event first | what waited is judged before a released purge; a stop between two parts must be possible | C-176 to C-179 |
| 140, what the model's choices showed | the rule-version check judges by the site's own minimum alone, and the branch for a refused answer is reached for the first time; the directory's flag is optional and compared; the order of the reasons; a null entry of a list or a map waits; a second write the build cannot read waits; a purge is never judged at the end of a transaction; a completion after a stop asks nothing (each under "What to watch") | a completion compares what was received; the counter where a stop is recorded | the tests the row owes, pending for the product |
| 141, the rounds | what waits for a change of one round is of a later round, found by look-up; an embedding set that waits for a generation is judged after the last round | built | C-181, two histories |

## Order

The parts were written in the order below, but they merge in two: the tests, the contract, the model and the
fuzzer's following of the model together and first, with no production code, because the hosted checks run
the specification tests against the model with the pending list ignored and a test cannot merge before the
model meets it; then the product, with its own tests and with the pending lines taken out, after the review
and the from-clean run.

1. **The contract and the specification tests.** The shared contract cannot say most of this yet. It gains:
   a publication with whole chunks (heading, location, token count); forgeries for a malformed chunk, a
   wrong hash, a null, a member the build does not know, a scope that does not name its source, a wrong
   identifier; a served chunk set at fault; a fault in a seed's chunk set, and where the load's result names
   the generations; creations that say which fields were given; a way to see that a register has no HLC
   (the harness shows such a register under the row's HLC today). `Semantics.cs` is brought up to the
   rules, as the section below says. The tests of the new cases are
   written against the contract, pending for product and model, with their lines in
   `tests/pending-cases.txt`. They are reviewed against the rules before anything is built to them.
   For decisions 138 and 139 the contract also needs a stop between two parts of one judging and a failure
   at a named part; one variant of C-180 needs a wall clock that moves within an exchange, which a world
   whose clock stands still cannot show.
2. **The model**, on its own, never reading the product.
3. **The product**, never reading the model. The model's and the product's sides of the new contract words
   are each their own engineer's.
4. **The fuzzer.** The generator draws what the contract can now say: chunks with their fields, the
   forgeries, creations with fields not given at two sites apart, blank media types. New seeded faults for
   130 (a default stamped), 131 (the contradiction waits) and 129 (a faulty set loaded).
5. **The review**, one adversarial reading of product, model and tests together, and a from-clean run on
   SQLite and PostgreSQL before the product merges.

## What to watch

- **What counts as given** (130). A value that is given is written, also where it equals the default. No
  sign-in name is no value. A form passes only the fields the person set: the administration pages' briefs
  owe this, and no page exists yet.
- **Existing tests create a credential or a policy with no value and expect a change.** They must give a
  value or expect nothing written. Known places: `Model/DecisionSeventyFiveModelTests.cs` and
  `Model/FuzzRoundThreeModelTests.cs` among the model's tests, `Product/FuzzerFindingTests.cs` among the
  product's. That list came from a search for one-line calls only; search again, the generator of the
  fuzzer and the policy's equivalents included.
- **The payloads change** (130). Nothing has been released, so no old payload needs reading; say so in the
  code where a reader might expect it.
- **A seed and a restore carry registers with no HLC** (130). The session's check that a credential has not
  changed since sign-in compares against "none" too (data model, `Session`).
- **The limits the rules state are limits, not work:** under 128 the origin's embedding sets wait and hold
  pruning; under 131 a faulty change that does not name its source keeps its text in the log after a purge.
  No code closes either.
- **When a site other than the origin derives unasked** is open (128) and is not decided here.
- **The buffer in parts** (139). Three judgings release a purge: the handshake's, the one of a stream's
  deferred changes before a batch of it, and the override's. What was released before the purge is
  committed first, with what waited for it; then the purge alone, with what waited only for the entity it
  purges; then the judging goes on from where it stopped, never from the start. Each later part asks again,
  under the lock, that the instance has not gone back (decision 140: only that; a null check of the
  incarnation may stay as a guard and needs no test); the parts after a stop at pruned history run. A
  stream's deferred changes are judged once before its batch, not at each part of it. A
  judging with no purge in it stays one transaction: that is not ruled here.
- **The override in two stages** (139, T-6). First every check and refusal, the clock raised over every
  deferred change of the origin, and the audit event, in one transaction; then the judging in parts. The
  event can give only how many were deferred; the answer is built after the parts and, where a later part
  fails, says the changes were accepted and how many are still deferred. It is not a refusal.
- **One turn** (138). The product goes over the whole buffer again today for as long as anything leaves it,
  so a change held for skew can pass in the same handshake once another has moved the clock. The rule is one
  turn.
- **Where an expunge finds its page** (136). The page of an attachment whose row is gone is found today from
  the changes that name the attachment. A faulty publication names a wrong page there. Prefer the
  attachment's own creation, or the record of its removal, so that the expunge D-10 now recommends cannot
  take the wrong page as its root.
- **The limit of 136:** where the right page was purged before a change that gives a wrong one arrived, the
  change waits and is reported as lost history is; an expunge of its source ends the wait. No code closes
  it.
- **The rule-version check is one-sided** (140, P-9). A site refuses only a peer below its own minimum; one
  that finds itself below the minimum a request gives answers the request as any other and records what it
  reports. `RulesStated.Refuses` loses its second half, in the puller and in the responder. The puller's
  branch for a refused answer is then reached for the first time, and by reading it is wrong twice: it
  records the versions only when the sender is the peer's current incarnation, where decision 137 has it
  record them unless the sender is known to be an old instance (a sender not heard of, or a message that
  names none, counts); and for an old instance it leaves the alert of a refusal as not registered standing,
  which K-4 ends at an exchange refused for a rule version, whichever instance answers.
- **The order of the reasons** (140, D-7): a contradiction with itself, the form of G-3, a text R-9 refuses,
  the hash, another page or document. The product has the form and the hash today. **The text is asked
  before the hash in every place that hashes chunks**, a received publication, a loaded seed and a served
  set: the hash throws on half a surrogate pair, and a throw fails the batch for good. The reason for a
  refused text, for another page and for a contradiction is `Fault`; a set at fault in a seed or an answer
  is not named so but left out.
- **What cannot be read** (140, D-9). A null entry of a list waits as unknown (the vectors of a set, a
  message's prompt sources and citations), and so does a null chunk or heading of a publication: the reader
  must find it before the publication's own rule does, which would reject it. A null entry of a map (the
  retired incarnations of a site's row, the observed watermarks of a project's delete) leaves the read check
  as an exception today and fails the batch each time; it must mean "cannot be read". A second write to a
  row of user history whose payload the build cannot read waits (step 3 of D-7 comes before R-5); today its
  rule answers that every payload can be read. A publication with half a surrogate pair waits as unknown
  today because the strict reader cannot read the escape; that one stays until the package of R-9.
- **The page of a received embedding set** (136) is compared with the one its *source's* row has, not with
  the generation's row, which may be absent.
- **The directory's entry** (140, R-2). The flag is optional in the request. A creation writes it only
  where the entry says disabled; today it always writes "not disabled". At a held row the name and the flag
  are compared and what differs is written in one update; today only the name is compared. What the entry
  does not say is neither compared nor written.
- **A completion after a stop** (140, I-7, I-9, K-2). A restore that stopped at pruned history with its mark
  still pending asks its peer again at the next completion today, and where the peer can serve again it
  takes the mark and clears the stop; an adoption stopped by that check before it adopted is attempted
  again. The rules have such a restore stay stopped until it is seeded: a completion after a stop asks
  nothing and only answers so. `PendingMarkPrunedHistoryTests` looks only at the step. What the product
  has already and must keep: the mark is compared with what was *received*, and the counter is stored at a
  completion or a refused enabling that records a stop, each time; an enabling that cannot reach its peer
  stores nothing.
- **The rounds** (141, D-5). At the end of a transaction a round takes, in the common order, every change
  whose wait has ended as the round begins; what waits for one of them, whatever else it waited for, is of
  a later round. Today `JudgeWaitingAgain` takes such a change in the same round where it comes later in the
  order, and `JudgeBufferAgain` at a handshake takes in the same pass a change that waited for one of the
  pass alone. Only the recorded disposition differs by it, no register; the rule is kept so that tests and
  the comparison with the model have one order. Its cost: every page with a parent, in a project whose
  creation waited, now goes level by level, so a round is found by looking up what the last one brought,
  never by going over the rest again; "waits for nothing more" is asked of the rows and not of the recorded
  list, since a row the site made itself (N-2) is on that list and is here; and the list of what a change
  still waits for need not be written for a change that a later round of the same transaction takes.
- **A purge is never judged at the end of a transaction** (140, D-5, X-4): one whose turn went by while it
  waited for a dependency, which only a forgery gives it, is judged at its turn at the next exchange. An
  **embedding set that waits for a generation** is judged after the last round (141), and when one is
  applied the others of its source are looked at again (D-4), as the product does today.
- **Not in this package:** decision 122's behaviour (seed 104,362) and rule R-9, which are packages of their
  own.

## What `Semantics.cs` should say

The contract's own account of how a change is received is behind the rules. It is the specification-test
author's file.

- **"Every rejection is reported":** R-9 and G-3 join I-2, R-5 and D-7.
- **Step 3:** an unknown type or operation, a payload this build cannot read (a member it does not know, or
  a null where a value must be), or a purge of a removal version the receiver does not implement (D-9), is
  buffered as an unknown operation. A text that R-9 refuses is no such payload, nor is a publication or a set
  that contradicts itself.
- **Step 4:** a publication or a set that contradicts itself is rejected after step 3 of D-7 and before the
  dependencies, so before step 2 of D-4 (decision 135): it waits neither for its source nor for its
  generation.
- **Step 5:** rejected as a fault are D-7's case 3; a publication with a text R-9 refuses, a chunk without
  the form of G-3, or chunks that do not give its hash; and a publication or a set that gives another page
  or document than its source has (decision 136; for a set after step 2 of D-4 and before its step 3).
  These are judged before the three cases of D-7, so a replay with a damaged copy is rejected and not
  replayed. A second write stays R-5's.
- **The judging of the buffer:** the turns of decision 138, the parts at a released purge of decision 139,
  and the override's two stages and its answer. What each of the two changes gives is the data model's
  table; point to it.
- **New:** a change rejected at step 5 has a row in the log, and is acknowledged, pruned and served. One
  turned away at admission has none and is not served.

## Rules of the work

As in every package: the independence of product, model and fuzzer; no new package; every run under a hard
time limit; PostgreSQL only at `127.0.0.1` and only where the lead says; nothing sent outside; commit as you
go; hand back at a token limit.

## Done when

- C-167 to C-181 and C-149's addition have tests that pass against the model and against the product on
  SQLite and PostgreSQL, and their lines are gone from the pending list.
- The fuzzer's two known findings of decisions 138 and 139 (a second turn for a change held for skew; a
  change waiting beside a purge released with what it waits for) are in the fixed set.
- Every difference the fuzzer recorded while the model was ahead of the product is taken out again, and
  nothing is left of them.
- The fuzzer's known finding of decision 134 is in the fixed set, and a hosted survey of a fresh range and
  the seeded faults, the new ones included, are clean or their findings recorded.
- The review's findings are answered, and the from-clean run is green.
