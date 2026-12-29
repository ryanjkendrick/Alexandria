# Review of step 1 of part A of decision 122

> **What became of this review.** One reading by the adversarial reviewer of `654341f..a970c67`: the contract's two
> additions, the 51 new specification tests with their pending lines, and the model. No expected result was found
> wrong. Two clauses of the rules are not held by any specification test, and the product fails both (R1, R2): these
> should be added before the merge, since the product is built against these tests. One reading that the model and
> the product share is not the rules' (R3): it is a question for the architect and holds nothing up. The rest is
> small. The fuzzer's part of this step was not in front of the reviewer. Nothing is mended here.
>
> **Afterwards, in the same pull request.** The tests' author wrote R1 and R2, each under the pending line that was
> there, and all six of R5; kept the draw check of R4 to the model and SQLite; and mended the three sentences of R6.
> The model passes every one of them unchanged. R1's history stops when the restored site asks, and completes
> where the peer asks first, since nothing is concluded there by I-10: C-157's text wants a sentence for it. That
> sentence, R3 and R7 are the architect's, before part B. The brief has R1's row and R2's clause.

Read against K-1, K-2, K-4, I-5, I-7, I-9 and I-10, cases C-152 to C-158, C-163 to C-165, C-195 and C-196, rows 104,
122, 146 and 148 to 153 of the ledger, and the brief. The product was read too, and run. Then 83 changes were put
into the model, by a switch each, and the specification tests alone were run on each. The switches and the
reviewer's own tests are taken out again. SQLite only.

## In short

| Part | Word |
| --- | --- |
| Contract | Can merge after R6, which is three sentences of comment |
| Specification tests | What is there is right. R1 and R2 before the merge: two histories more. R4 before the merge, or as soon as a run on PostgreSQL shows that it is needed. R5 can go to step 2 |
| Pending lines | Can merge as they are. R1 and R2 fall under the lines of C-157 and C-164 |
| Model | Can merge as it is. It passes R1 and R2 |

## Before the merge

### R1. No test holds that a restore names the change at the retired stream's log start; two histories join in silence

- **Where:** I-10, "A restore gives it in the same way to the cursor of the incarnation it retires"; C-157 in
  `LogStartTests.cs`; the product's adoption in `SiteService.Restore.cs`, which gives the cursor the identifier of
  the row alone (`ReceivedChangeId = atReached?.Id`).
- **What I saw:** the brief names two places that *give* an identifier: a seed's starting cursor, and the cursor
  that a restore keeps for the incarnation it retires. C-158 holds the first. Nothing holds the second. With a
  switch that leaves the retired cursor without a name where its row was pruned, all 51 new tests pass, and so do
  the modeller's 61.
- **The history:** C-157, but the peer has received one change more than the site had written when it was backed up.
  A writes x1, x2 and x3, and B receives them. A is put back, deregisters B (at x1's sequence), writes y (at x2's)
  and prunes to there. It is backed up and restored, opens, and registers B, acknowledging 2. B reports the stream
  at x3's sequence, above the log start, where A#2 holds nothing, so the comparison is silent. A#2 then asks for the
  stream from y's sequence, and only the name of y in that request shows that the two have parted.
- **What each does:** the model stops A#2 as gone back, whichever side asks. With the switch, and **on the product
  today**, every exchange completes, A#2 stays open, it takes x3 and never gets x2, and neither site has an alert.
  That is what decision 122 is there to prevent.
- **Why it matters:** the product's engineer builds against these tests. The brief asks for the product's own test
  of "each of the two places that give an identifier", so there is a second net. But the brief's table of wrong
  readings does not have this one, and the fuzzer is given its histories from that table.
- **What to do:** the tests' author adds the history to C-157, from both sides, under the line that is there. The
  brief's table gets the row "the cursor of the retired stream names no change where the row was pruned", for the
  fuzzer. The modeller adds the same as a test of the model, or relies on that one. Whether C-157's text needs half
  a sentence for it is the architect's to say: C-155 has the peer that received more, and C-157 the site that
  pruned. The backup has to be taken before the registration again. After it the stream holds the row of that audit
  event, and the row names the change.
- **How sure:** certain, run on both sides and both ways.

### R2. The last sentence of C-164 is tested where it holds today, and not where it was built

- **Where:**
  `C164_after_a_registration_again_an_older_instance_that_shows_another_change_at_one_sequence_is_reported_at_once`,
  and the model's change in `616fdf8`.
- **What I saw:** C-164 is about a retired stream "whose incarnation it does not know". The test uses C-140's
  history, where the older instance does know the incarnation. That passes on the product today, behind the pending
  line. The modeller found that the rule asks for more: an older instance that does **not** know the incarnation, as
  in C-144, and that shows another change at one sequence, raises the alert too. The model was changed for that,
  with a test of its own.
- **On the product:** the same history through the contract fails, both ways. `GoneBackCheck.Judge` reads the
  streams of the incarnations that the peer knows, and not `UnknownStreams`; those are read for the alert above the
  fence and for what waits in the buffer. The alert for the sequence where the two differ never comes. Step 2 as the
  brief describes it does not change that, and the product's engineer does not read the model.
- **Is `616fdf8` right?** Yes. I-10 raises the alert where an older instance of the peer tells of another change in
  a stream that the site does not write under, and says in the same rule that a report "gives every stream it holds
  changes of, whether or not it knows the stream's incarnation". Only what lies above the fence waits for the report
  of the peer's current incarnation, because "the fence may still rise with that report". Two different changes at
  one sequence stay different whatever the fence does. No false stop comes of it: the change only raises an alert,
  and only where the reporter is known as an older instance and both sides have an identifier.
- **What to do:** the tests' author adds a theory with C-144's world. The modeller's
  `K4_another_change_at_one_sequence_at_an_older_instance_needs_no_report` can be driven through the contract as it
  is. The brief's list for the product gets the clause.
- **How sure:** certain, run on both sides.

## For the architect

### R3. Neither side listens where the reporter does not know the stream's incarnation, and no rule says so (8 b)

- **Where:** the model drops such entries before it compares (`Known`, used at both `ShowsGoneBack` calls of an
  exchange); the product's `Judge` never sees them. The model gives decision 104 as the reason.
- **What I saw:** B prunes the start of its stream, the creation of its `Site` row included, before A has received
  any of it. B#2 is restored from that, registers A and writes x1. A pulls: it receives the stream to x1, x1 waits
  for what was pruned, and A holds no row of B's site and so knows no incarnation of it. A shows pruned history. B#2
  is put back and writes y at x1's sequence. Now A tells B#2, in every exchange, that it holds x1 there.
  - *B#2 writes on under that incarnation.* Four exchanges complete, whichever side asks, and B#2 is open with no
    alert. It stops when it has written one change more and A asks for it from x1.
  - *B#2 is restored once more, as B#3, before that.* The stream is retired. Nothing ever shows it to B#3, which
    stays open with no alert.
- **Model and product do the same,** to the number of changes delivered in each exchange.
- **By the rules** both should stop. I-10 compares "what it is told of every stream of its own site". The report
  gives every stream "whether or not it knows the stream's incarnation". Of the stream the instance writes under any
  instance shows it, and of a retired one the peer's current incarnation does, which A is in this history. Row 104
  brought these entries for the alert above the fence. It does not say that the comparison leaves them out. Since
  `616fdf8` the model reads them for an older instance's word and not for the current one's, which is the wrong way
  round.
- **Reachable with part A's worlds:** yes, with the contract as it stands and two sites. It needs a peer without
  **this** site's row. It is the world of C-162 seen from the other side, so the ruling and its case belong to part
  B.
- **How bad:** milder than it looks. A cannot be served across the gap, and shows pruned history until one of the
  two is seeded. But the operator who reads that alert is told to seed, and B, which has gone back, says nothing. If
  A is seeded, x1 is lost without a word.
- **What I tried:** a switch that lets the comparison of an exchange read those entries. Both histories then stop at
  the first exchange, and the 2,657 specification and model tests all pass, so no false stop shows there. One
  variant stays silent even so: where A had received one change more than B#3 holds of the retired stream, B#3 has
  nothing to compare at that sequence, and does not ask A for a stream whose incarnation A does not know.
- **What to do:** a ruling, with a case, before part B is built. My advice is the letter of I-10. The fuzzer cannot
  find it, since both sides agree.
- **How sure:** certain of what both do, run. The reading of the rule is the architect's.

## Small

### R4. C-196 fails for a draw, and row 153 says that it passes in both orders

- **Where:** the last line of the first test in `DeregisteredMeanwhileTests.cs`.
- **What I saw:** the test asserts what holds in each order, and does that rightly. Then it fails if none of seeds 1
  to 8 drew the middle one. On SQLite seeds 3 and 4 do, on the model 3, 4 and 7, and of seeds 1 to 24 on the product
  only 3, 4, 13 and 21. The brief says "Lean on no race", and row 153 "the race may never draw the order". C-196 has
  no pending line, so the hosted checks run it on PostgreSQL in this step, where the turns are drawn otherwise. A
  failure there would say nothing about the product, and could come and go with a change that has nothing to do with
  it.
- **What the check is good for:** without it a race that stopped drawing the order would pass and show nothing. That
  is worth having.
- **What to do:** keep the check where the draw is the same each time, on the model and on SQLite, and let
  PostgreSQL pass without it. The rule stays held there by the direct tests that row 153 asks of the product. More
  seeds alone only make the failure rarer.
- **The second test** (a refusal as not registered) does not check that the order was drawn. It could not see a
  wrong reading there either (question 4). Its comment, "Catches: the alert ... raised after the deregistration", is
  not so: with that reading in the model it passes.
- **How sure:** certain on SQLite. PostgreSQL was not run.

### R5. Places that compare or keep, which the contract could hold and no specification test does

For each, the wrong reading was put into the model and the 51 tests passed. A history written through the contract
then showed the difference.

| What | Who holds it on the model today |
| --- | --- |
| (a) The number is counted **for each stream by itself**, and one stream never takes from another (K-4) | **nobody** |
| (b) The alert of a **parted stream** where the older instance names the change at the log start (I-10, K-1) | **nobody** |
| (c) The comparison at a **completion's** call and at an **enabling's**: C-156 has the start alone | the completion a test of the modeller, the enabling **nobody** |
| (d) A number given where **none is asked** is no reason to refuse (K-4; the contract: "registers at once") | **nobody** |
| (e) A seeded site keeps the log start of **its own retired** stream too (K-1, "each starting cursor above zero") | tests of the modeller |
| (f) Deregistering a peer leaves the log starts of **the peer's** streams (K-1) | a test of the modeller |

- **(a) is the one to write first.** It is the slip that a single `SUM` in SQL makes. The restored site of C-165
  registers B, acknowledging 2, and B goes on with the new stream, though it lacks those two for good. A#2 prunes
  the new stream by age to one below what B has acknowledged. It deregisters B and registers it again. K-4 asks for
  2. The sum over both streams gives 1, and with one row more left in the new stream it gives none and asks nothing.
- **(c), the enabling:** the site is restored isolated from C-156's backup with the peer cut off, and is enabled
  once the peer is back. The history shows the missing comparison only with `StopBeforeReplay`. Without that the
  first pull of the replay finds the same, before the site opens, so an enabling that does not compare is no danger.
  The completion is the same with rejoin, and there it matters: without the comparison it opens.
- **Why it matters:** the brief asks for the product's own test of "each place that compares", so (b) and (c) are
  covered on paper, and the others are not. A specification test costs less and binds both sides.
- **What to do:** a test of C-165 for (a); a row of C-164 that prunes the retired stream to the sequence in
  question; C-156 as a theory over start, completion and enabling; and one assertion each for (d), (e) and (f) in
  the last theory of C-165, in C-158 and in C-154. (a) is worth having in this step. What is not written now goes to
  step 2 by name.
- **How sure:** certain, run.

### R6. Three sentences of the contract say something else than the rules

- `Semantics.cs`, "Going back": "Nothing is concluded where ... the instance holds no change at the sequence
  reported, below its log start **or above what it has received**." The last words are new. I-10 says this "of two
  changes at one sequence". A peer that has received more of the stream the instance writes under than the instance
  has written "is evidence by the sequence alone", and that is the commonest way to be found. The bullet does not
  mention it, and now denies it. Begin the sentence with "Of two changes at one sequence", and add the other case.
- `Semantics.cs` in the same bullet, and `Pull` in `Actions.World.cs`: an older instance is asked for nothing "until
  the peer's current incarnation has reported to it since its load". Since decision 122 it is "since its load, or
  since it registered the peer again if that is later". C-164 tests just that.
- `ConfigurePeer`: "The fence of a refusal as deregistered stays". Row 153 took that out of row 122: a deregistered
  row holds no fence, and under one no registration is taken. What K-4 keeps is that no registration lifts a fence.
  This one misleads nobody who reads K-4, but the product's engineer might build a fence to keep.

The new members themselves (`AcknowledgedPrunedChanges`, `PrunedChanges`, `LogStarts`) say what K-1 and K-4 say, and
no more. The comments for decision 153 in the three files are right.

### R7. K-4 does not say what an enabling does whose call is not answered at all (question 8 a)

- By reading, both sides do the same. The product asks inside the enabling's transaction whether a peer is left
  (`EnableTransaction`: it stays isolated for want of an answer only where one is). The peer was deregistered
  meanwhile, so the site adopts and opens, with no alert.
- K-4 gives that for a call "so refused". The reason given holds as well for one not answered: the enabling "finds
  the peer deregistered, and goes on as one that began after the deregistration".
- **What to do:** K-4 gets the words "or not answered", and each side's direct test of the enabling one row more.
  Nothing changes in the code. It can go to step 2 or to part B.

## The points asked, one by one

1. **The expected results.** Each number was counted by hand from the history and K-4, and each is right.

   | Where | Number | From |
   | --- | --- | --- |
   | C-165, the restored site | 2, then 5 | the retired stream's log start is two above the acknowledgement in the peer's row, that is the deregistration and the project; then the new stream's three, two of its adoption and a project, none ever acknowledged |
   | C-165, no `Site` row | everything to the log start | nothing counts without the row, though the row of the peer keeps an acknowledgement two below |
   | C-165, an older giver; registered once more | the same | the giver is no longer current; the registration cleared the report |
   | C-165, the nine wrong pairs | refused with 1 and 2 | each differs from {1, 2} in one number at least, and five of them in one alone |
   | C-157 | 2; without the row, all | as above |
   | C-049 | 2 | two changes written since; the deregistration is too young to be pruned |
   | C-142 | 5 and 3 | the deregistration, two of the adoption and two projects; the project and two of the adoption |
   | `AnswersBesideEachOther` | 2, 3, 5, 8 | the 5 is the adoption, a project and the first deregistration, since nothing was reported after the first registration again; the 8 is four of each of B's two incarnations |
   | `DecisionSeventyEight`, `DecisionEighty` | 10; 3 and 7 | the whole of a first start with what followed; page, revision and deregistration, and those with the adoption and the project |
   | `FuzzRoundThree`, `FuzzRoundFive` | 1; 8 | the deregistration; the seven before it and itself |
   | `OlderInstanceGivesNoMark`, `PullAsTheInstanceStands` | 2 and 5; 3 | as their comments say |
   | `SecondCreation` | 1, 4 or 5 | the deregistration; adoption, creation, the audit event that some kinds write, deregistration |
   | `StoppedMidExchange` | 3 and 7 | the adoption, reported to nobody since the registration; a project, and a purge and its audit event three times |

   The "9 and not 2" asked about is `everything` in the test, which is asserted to be two above the acknowledgement.

2. **Independence.** The private copy bent nothing that I can find. A test bent towards a model would show as a
   number or an order that the rules do not give, and I found none. What the copy did was to leave gaps where its
   author's list of wrong readings had them: R1 is on neither author's list, nor on the brief's. Both sides agreeing
   at once is worth what the tests ask, and no more. The shared reading that the rules do not give is R3, and it is
   older than this step.
3. **The modeller's readings.**
   - *A seed's log start for the site's own retired stream counts:* right by the letter, "retired streams are
     counted too" and "counted from its first change". A site seeded by that same peer is asked about changes that
     the peer itself gave it, until the peer has asked once. That is too much asked and nothing lost.
   - *A forged row, or one above what was received, starts no log:* right (I-7, decision 126: "no part of the
     stream").
   - *A refusal for the rule version after a deregistration is recorded:* right. Row 153 names two refusals, and
     this one fences nothing.
   - *A first registration clears nothing and asks nothing:* right. The brief says so in as many words.
   - *`616fdf8`:* right, and no false stop. See R2.
4. **What nothing catches.**
   - *20b*, the refusal as not registered kept on the deregistered row: cannot be seen, on either side. A
     deregistered row raises no alert, and a registration writes a new one.
   - *A refused registration clears the peer's row:* not seen only because a refused write is rolled back. Where the
     refusal commits what it changed, four of the C-165 tests fail. They are strong enough for a product that
     commits, as to the row. That the report on the site's state is cleared so would not be seen.
   - *23*, a first registration clears the report: with that put in for an operator's registration and for a
     restore's too, all 2,657 specification and model tests pass. By reading there is no history worth a test. A
     restore whose rows hold no row of its peer registers it at the first answer at which it may write, and at that
     moment it seldom knows which instance is the peer's current one, so that no report counts yet. Where it does,
     the wrong reading costs one exchange more before it opens. The sentence in the brief is enough for the product.
   - The rest is in R1, R2 and R5.
5. **The pending lines.** Every test that fails on the product is behind a line. The one test behind a line that
   passes is the second of C-164 (R2). C-153, C-154, C-163 and C-196 pass on the product. **The false stop of C-154
   stays excluded** until step 2 and through it: its tests run on the product, and ten of them fail where the log
   start has the right sequence and a neighbour's identifier. They need no `LogStarts` for that.
6. **C-196.** The races give three outcomes and no fourth, and what is asserted for each is what K-4 gives. Left to
   each side's own host, as row 153 has it: the enabling, for either refusal; a refusal that comes after the peer
   was registered again; that the refused pull stores the counter; and the middle order of a refusal as not
   registered. The model has a test for each. **The product owes all four in step 2.** For the draw, R4.
7. **The contract's words.** R6.
8. **The two open points.** (a) is R7, (b) is R3.

## The trial changes

83 changes to the model, one at a time or two where the second is needed to show the first. On each the 51 new tests
were run with those of C-049 and C-142, 66 in all. The model as committed passes the 66.

**Caught, 58.** The log start kept and not compared; compared one too high or one too low; written one off either
way; with the identifier of a neighbour, of the first pruned, or none; taken from the head; written at the first
pruning alone; a peer below it taken for one that shows a site gone back; not compared by the puller, by the
responder to a report, by the responder to a request for its peer's stream, or at a load; no name in a seed; no log
start from a seed; only a site's own streams, only the current ones, only the peer's; dropped by a restore, for all
streams or for the retired one; dropped by a deregistration or a registration; the acknowledgement of an older
giver, without the row, by K-1's reading, or none at all; the rows pruned since the deregistration counted; the
peer's streams counted; retired ones, or those never acknowledged, not counted; any number, any higher, any lower;
one of two numbers enough; only the wrong one given back; zero in place of nothing; a first registration asked; the
older instance's word cleared; the acknowledgement, the heads, the versions, the last pull, the pruned streams or
the alert kept; the report on the site's state kept; and of decision 153 the refusal as deregistered recorded on the
state, as an alert alone, or on the row to act from the registration on.

**Not caught, 25.**

| Change | Word |
| --- | --- |
| The retired cursor without a name | R1. No test of the modeller either |
| `616fdf8` undone | R2. A test of the modeller |
| One total over all streams, not a number for each; the parted alert without the log start; no comparison at a completion, or at an enabling; a number refused where none is asked; no log start for a seeded site's own retired stream (put in twice); the peer's log starts dropped by a deregistration | R5 |
| An empty identifier taken for another change, two ways | Direct tests by the brief. The modeller has them |
| No comparison of a request for the site's own stream | The report of the same exchange shows it first. A test of the modeller |
| A forged row starts a log | A test of the modeller. The product owes one |
| An enabling so refused fences the site | Row 153 asks for a direct test. The modeller has it |
| A seed that asks the log start for another site's stream only by its row | The cursor has the same name. A test of the modeller |
| A first registration clears the report; a restore's does | Question 4 |
| A refused registration clears the row, or the report, or commits (three) | Rolled back, or nothing to see |
| The names of waiting changes kept; the number of purges kept; the flag of a refused version kept | Nothing reads them before they are written again |
| The refusal as not registered recorded | 20b |

Some were run over the whole of the specification and model tests as well: the two forms of a first registration
that clears, together; one total over all streams; and the switch of R3, which is none of the 83. All 2,657 pass in
each run.

## What was run

All on SQLite, each under a hard time limit, at `a970c67`:

- The three new classes with those of C-049 and C-142, 66 tests. On the model with the pending list ignored, 66
  passed. On the product with the list respected, 38 passed and 16 were skipped (a theory behind a line counts
  once); with it ignored, 40 passed and 26 failed, all of them behind a line.
- The 83 changes on those 66, and the 25 that they did not catch on the modeller's 61 new tests.
- Eleven histories of the reviewer's own through the contract, on the model and on the product, for R1, R2, R3, R5
  and the draws of R4.

The whole suite as committed was not run again: with the switch of R3 in, and the reviewer's tests beside, the count
of the run before this review, 2,657 passed and 89 skipped, came out the same.

## Not looked at

- PostgreSQL, in any way. R4 is a reading of what its races may draw.
- The fuzzer's part of this step, which was not there yet.
- Part B, but for R3.
- Whether `ChangeLogStart` as P1A-1 built it holds what step 2 needs. It was read and looks sufficient; nothing uses
  it.
