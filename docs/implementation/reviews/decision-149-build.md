# Review of the build of decision 149

> **What became of this review.** One reading by the adversarial reviewer of `5ddb097..f3e13fb`: the model, the
> product, the simulator, the specification tests and the fuzzer's part of decision 149. The product and the
> simulator are right as they are. The model has to be mended in one condition (R1), which decision 150 has ruled
> since, for the product's answer. The specification tests can merge; one of them says of itself that it catches what
> it does not (R5). The fuzzer's part should be mended in two places (R2, R3) and need not be redone: each of its
> sixteen histories fails by a fact when product and model are made wrong in the same way. The rest is small.
> Nothing is mended here.

Read against I-5, I-6, I-7, I-9, I-10, K-1, K-2, K-4, P-9 and T-5, rows 146 to 149 of the ledger, the contract and
the backup document; for R1 against row 150 too, which is on `develop` and not on this branch. Parts were then
changed one at a time by a switch in the product, the model, the simulator or several of them, which is taken out
again. SQLite only.

## In short

| Side | Word |
| --- | --- |
| Product | Can merge as it is. It owes nothing for decision 150 either |
| Model | Mend first: one condition, R1 |
| Simulator | Can merge as it is |
| Specification tests | Can merge as they are. R5 is one line and a comment |
| Fuzzer | Mend first: R2 and R3, and the sentences of R4 and R9. Nothing to redo |

## Before the merge

### R1. At a mark that stands, the model spares a restore for a fence that it should not ask (ruled by decision 150)

- **Where:** `PrunedBelowTheStandingMark` in the model's `SiteLogic.Restore.cs`, by way of `StillNeeded`, which
  reads the fence that the site has stored. The product's `ReplayNeedsWhatIsPruned` asks no fence, and neither does
  the model's own `PrunedBeyond`.
- **What I saw:** A writes after its backup, and B receives that. A is restored with nobody in reach, so that its old
  incarnation is retired with a fence at what the backup held. Two completions ask B. The first takes a mark above
  that fence, B prunes the change, and the second is answered. The product stops the restore at pruned history. The
  model says that it replays, and stops it at the next handshake, which raises the fence. Where a handshake was
  completed before, the two agree.
- **Why it matters:** the model is what the product is judged by, and here it is the one that is wrong. It is also
  the fault that the modeller tried and that nothing caught, "the fence not asked". The condition is not dead: it
  is where the two sides part. Every test and history of this place prunes only the peer's own stream, for which no
  fence is known.
- **What became of it:** ruled by decision 150: in this check the fence of a retired stream counts as no lower than
  the head that the report gives, and the restore stops at that answer.
- **What to do:** the modeller drops the stored fence there, and keeps `StillNeeded` for the alert and for a completion
  that asks nobody. With the fence dropped by a switch, the model stops in the history above, and the 196
  specification and model tests of these places that I ran still pass. The three rows on each side that decision 150
  names come with it.
- **The history that decision 150 asks of the fuzzer cannot be built as the fuzzer is.** The peer has to prune
  between the answers to two completions. That is three actions beside each other, and a `RaceStep` holds two;
  `fuzzer.md` says so itself under "What no race holds". Either a race learns to take a third action, which would
  also let the comparison find I64, or the architect says that the rows of tests hold the place alone.
- **How sure:** certain of the difference, run on both sides. Of the fuzzer's history by reading.

### R2. Two histories pass without the situation that they are named for

- **Where:** `d149-gone-back-before-its-peers-refusal-arrives` and
  `d149-gone-back-before-it-refuses-an-answer-for-the-rule-version`, and `Facts.RacedPulls`.
- **What I saw:** the first is about a refusal that arrives after A was found gone back. With the deregistration at
  step 11 moved behind the race, or left out, nobody refuses anything, and the history is clean with every fact met.
  Both also pass at race seeds 1 and 2, where the turns are `S S S F`: A has stopped before the pull begins, so that
  no answer is under way.
- **The repeat asked for** of the second, whose race `d7e26fb` moved from seed 8 to 9. At seed 9 the turns are
  `S S F S F F`, as wanted. A fact fails where A's build (step 11) comes after the race or is left out, where the
  put-back changes places with the pull before it, and where the race comes after the convergence. None fails for
  steps 10 and 11, 11 and 12, or 12 and the race. The alert that its fact names stands from step 11 on, before the
  race, and says nothing of it.
- **Why it matters:** `fuzzer.md` says that for each history a copy with two steps exchanged was run and a fact failed in
  every one. One exchange was run for each, and here another matters. The commit that moved the seed did so
  to have the two pulls run beside each other, and no fact holds that. A later change of a turn could empty both.
- **What to do:** the fuzzer's engineer lets `RacedPulls` say whether the two were under way at once, as
  `RacedRestores` does already; that shuts out `S S S F`. And a fact at step 11 of the first says that B has
  deregistered A.
- **How sure:** certain, run.

### R3. I66 is found, and the document says that it is not

- **Where:** `fuzzer.md`, "Not found", under the seeded faults.
- **What I saw:** I66 judges a refused handshake by how its instance stands, with a plain read. It is recorded as not
  found, since nothing can come between the refusal and the read. But the fault needs no race. A restore that has
  already stopped at pruned history and makes a whole pull asks nobody and is to answer out of reach; with the fault
  it answers "completed". Three rows of C-194 in `StoppedPullTests` fail for it on the product. The comparison finds
  it too, once a whole pull is added after step 14 of
  `d149-a-completion-beside-the-pruning-of-what-its-restore-lacks`: "outcome differs at exchange".
- **Why it matters:** a fault written down as impossible to find is not tried again.
- **What to do:** the fuzzer's engineer adds that pull, or a short history of it, runs I66 against it, and moves the
  fault to those that the script finds.
- **How sure:** certain, run on both.

## Small

### R4. No generated history can meet the first counter, and the document reads as if it were only rare

- **Where:** the two floors in `Floors.cs`, `StoppedAndOlder.cs`, and "No generated history meets either" in `fuzzer.md`.
- **What I saw:** the first counts a pull refused beside the exchange that finds its instance gone back, so both actions
  of its race are pulls. Every race that the generator draws has an expunge or a purge as its second action. So it
  cannot be met, with any seed. The second, a seed adopted though its exporter has pruned, can be met in
  principle, but wants an export, a write, an acknowledgement, ninety-one days, a pruning and the load of the old
  seed, in that order.
- **What the floors are worth:** they guard the fixed histories alone, which their own facts do already. The first is
  also met by a pull refused at a later request that had brought nothing, and by one that ended before the other
  began.
- **What to do:** the document says that the first cannot be met, and why. To reach these places the generator needs a
  race of two pulls or two completions of one instance, a macro that puts a site back beside an older instance of its
  peer, and a macro of the seed's sequence. That is work of its own and no reason to hold this back.
- **How sure:** by reading the generator, certain of the first.

### R5. A test says that it catches a wrong reading which it lets through

- **Where:** `A_pull_whose_handshake_was_completed_answers_as_its_instance_stands_at_its_end`, the second theory of
  `StoppedPullTests`. "Catches: a pull answered by what it completed, though its instance has stopped by its end; one
  that says it found that itself."
- **What I saw:** the second is caught, in all three rows, on both sides. The first is not, in any. With the pull
  answered by what its last step came to, in the product, in the model or in the simulator, all three rows pass. The
  test takes "completed" for right whenever it comes, since "whether the pull ended before that, nothing says".
- **Something does say it.** A pull that still has a turn to take has not ended. Where the last turn of the other
  exchange comes before the last of the pull, the instance had gone back by the pull's end, and I-9 leaves one
  answer. I put that in as one line on the schedule that the race reports: it passes as the branch stands, on both
  sides, and with the wrong reading it fails in each row whose pull is conducted by the side that was changed.
- **Why it matters little:** `StoppedInstanceTests`, the model's own tests and
  `d147-gone-back-after-the-last-batch-of-another-pull` hold the rule. But this is the only test of it that is
  written from the rules for both sides.
- **What to do:** the author of the specification tests adds the line, or takes the claim out of the comment.
- **How sure:** certain, run.

### R6. One of the two histories that find I65 does so only at some orders

- **Where:** `d149-a-pull-refused-by-its-peer-and-then-gone-back`.
- **What I saw:** at its own race seed, 10, its fact fails for I65. At seeds 3 and 4 its facts and its counter hold with
  the fault in. The turn that the fault adds then follows at once upon the refusal, and nothing comes between. The
  history of the rule version finds the fault at both seeds.
- **What it means:** to say that the pulls were under way at once does not help here, since they were. A right
  product does not show where a wrong one's extra turn would fall. The document says that this rests on the order
  of the race, and that is right.
- **What to do:** whoever gives either history another seed runs I65 against it again. The document can say so.
- **How sure:** certain, run at seeds 1 to 4 and 10.

### R7. The product's own tests have one of the neighbours that the rule names, the model's have five

- **Where:** `AnswerThatFindsTheLoadAdoptedTests`, against `AnswersBesideEachOtherModelTests`.
- **What I saw:** the product's own test has a change pruned below a standing mark, in four attempts at the load. It has
  none for a change that is pruned only after the answer, one above the mark, a restore that has opened meanwhile, or
  an instance known as an older one. I ran all five on the product with a test of my own, and it gave the model's
  answer in each: it stops for the first, and for no other.
- **What to do:** the product's engineer can add the four. Nothing waits for it.
- **How sure:** certain, run.

### R8. That the simulator takes its turn only in a race is held by no test

- **Where:** `AnswerAsThePullerStands` in `SimulatedWorld.Exchange.cs`.
- **What I saw:** without the turn, three rows of the engine's own race theory fail. With the turn taken outside a race
  too, none of the 192 tests that I ran fails. By reading, an action outside a race has nobody to give way to, so
  that only the fuzzer's trace would show it.
- **What to do:** nothing, or one test of the engine.
- **How sure:** certain of the runs.

### R9. Three statements to put right

- **`fuzzer.md`, "A start beside a completion cannot be had".** That is so of the contract, which has one instance run or
  not. Both sides' own tests have the pair. It should say "through the contract".
- **`fuzzer.md`, "in every one a fact fails"**: see R2. It should say which two steps were exchanged in each.
- **The backup document, step 3.** It says that the check runs before the replay, at an enabling, and when a restore
  first reaches a peer that was out of reach. By I-7 a restore can also be stopped later in its replay, by any
  handshake and by any answer to a completion's call. An operator who reads step 3 alone does not expect that. One
  clause would do, by the architect. Row 149 did not bring this about.

## The points asked, one by one

1. **The product's condition.** Right, and there is no other path. A seed is checked in the handshake's transaction
   alone: not at its adoption, not where an answer gives it a mark, for a seed never waits for one after its
   adoption, and not where an answer finds it adopted. A restore is checked at its adoption, at an enabling, at
   every handshake and at every answer to a completion's or a start's call. A seed still stops where that answer
   shows that it has gone back, and the rest of what the answer does stays; a test fails when either is taken away.
2. **The model's two changes.** The first is right: a refused handshake ends the pull with no turn after it. The second
   is right but for R1. Of the two faults that nothing caught, "the fence not asked" is R1. The other, that an older
   instance is judged as if its answer were merged, is dead today by reasoning: while the row of the peer's site is
   held, an answer that is the first to show its sender to be an older one shows as well that the mark is pending. It
   comes alive with decision 148 (1), and is to stay. Decision 150 (2) says the same, and that its test comes with
   decision 122's package.
3. **The two sides against each other.** The same answer and the same state in every neighbour that I ran, but for R1:
   see R7. Both keep the answer's other work, the alert of a refusal ended, the peer registered and the other
   sites' incarnations merged, and neither keeps its report.
4. **The simulator.** A refused handshake returns before the simulator parts a handshake alone, a pull in batches and a
   pull of named streams from each other, so it holds for each. The turn is taken only while a race runs and the
   puller does. Outside a race the change does nothing.
5. **The specification tests.** Their expected results follow from the rules, and each of them failed for the reading
   that it is meant to shut out, but for R5. `LostPeerTests` fails in all four of its restores for one that opens
   degraded at a standing mark, and in both seeds for one that opens. **The clock refusal:** no test claims one means
   and reaches the other. The specification tests and the product's reach a clock that nothing corroborates, and say
   so; the fuzzer's history uses up the logical counter, and its fact and the document say that.
6. **The fuzzer.** (a) R2, R3 and R6. Of the histories that are no races of pulls I exchanged steps in six, eleven
   exchanges. Nine break a fact. The two that do not are the same one: the completion before the giver is stopped and
   not after. That is no gap, since a completion that finds a mark standing asks nobody. (b) R4. (c) I63 is found by
   the comparison, as recorded. I64's reason is right. I65 is found by facts and a counter and not by the comparison,
   as recorded: confirmed. I66 is R3.
7. **What the engineer read:** the next section.

**The backup document**, step 5 and the seed's paragraph, against row 149: they say what (2) and (3) say, for a restore
with the row and without, from a backup as it stands, and for a seed loaded again. Nothing contradicts; R9 has the one
clause.

## What the fuzzer's engineer may read

**Nothing in this round takes its expected result from the product.** The histories, the facts and the counters were
committed (`75ff941`) before a file of the product was opened. That is the engineer's word, so I asked it of the
histories themselves. Each of the sixteen was run with the same wrong reading put into the product **and** the model.
The two then agree in what they get wrong, and only a fact can tell. In every one a fact fails (the second table).
The race seeds were chosen by looking at the product's schedule. That is allowed, since the rules permit both
answers and the seed only picks which; but a fact then has to state the order (R2).

**The five points of `fuzzer.md` are sound, and they are not enough.** They order what is read within a round. They
cannot undo what the same engineer read in the rounds before, and nobody else can check that they were kept. I would
put this in front of them:

> **A new history is not finished until it has been run with the same wrong reading in both sides, and a fact has
> failed.** The wrong reading is the one that the history is there to shut out, put into the product and into the
> model by hand, each in its own words. The comparison is then clean at that step, or it proves nothing. If no fact
> fails, the history leans on the comparison: give it a fact, or say in the document that it has none and why. The
> document names the reading that was tried and the fact that failed.

It asks for no trust in what anyone has read. With it, the engineer may read the place that a patch changes. That
somebody else writes the patches would be good, and is not needed. It took me a few lines on each side and a run of
about a minute for each reading. It does not find what R2 found: for that a history is run with the step that makes
its situation left out, and a fact has to fail there too.

**The earlier rounds need no second review, but this one check**, for the histories that were built by hand to hold a
ruled answer, in rounds in which the engineer had read the product or its tests. There are 26: the eight named
`d145-…`, the twelve named `d146-…`, the four named `d147-…`,
`r1-a-race-whose-outcome-and-then-whose-state-want-another-schedule`, and
`d148-what-an-older-exporter-has-pruned-and-is-not-asked-for-stops-no-seed`. All have facts. The other three of
decision 148 had the check in its review. It is not wanted for the histories that were cut down from a generated
seed: there the comparison made the finding, and no one's expectation did.

## The trial changes

"By the comparison" means that product and model differ, "by its facts" that a stated fact or a counter fails. The
suites of the first table are the specification classes of this decision with each side's own tests of it.

| Changed in one side | What fails |
| --- | --- |
| Product: a seed checked at an answer that finds it adopted | 8 tests: the race of `SeedCheckTests`, and seven of the engineer's own. The seed's race, by the comparison and its facts (step 19) |
| Product: no check at a standing mark | 4 of the engineer's own, one for each attempt. None of the three histories that race a completion |
| Product: an answer that finds a seed adopted dropped whole; the stop of a seed gone back left out | 1 test for each |
| Product: a seed checked at its adoption | 10 tests, the race of `SeedCheckTests` and one row of its theory among them. Three are owed to the switch, which reached isolated loads too |
| Product: a seed let open below its mark | 13 tests, both seeds of `LostPeerTests` and all of `SeedCheckTests` among them |
| Product: a restore opens degraded at a standing mark once that is acknowledged | 10 tests, the four restores of `LostPeerTests` among them |
| Product: the acknowledgement of an isolated load kept | 4 rows of `OlderInstanceTests`, the standing mark's among them |
| Product: an older instance's pruning stops a restore; what lies above the mark stops it | 2 tests for each, by way of a load or a handshake and not of this answer |
| Product: a refused handshake judged by its instance, in a transaction (I65); with a plain read (I66) | 2 rows of `StoppedPullTests`; 3 rows of C-194 (R3) |
| Product, a pull answered by what its last step came to; one that says "gone back" though another exchange found it | 3 rows of C-194, and none of the second theory (R5); 1 row of that theory |
| Model: no check at a standing mark; a seed checked there | 2 of its own tests; the race of `SeedCheckTests` |
| Model: the check made for an older instance; at one that has opened; above the mark | 1 of its own tests for each |
| Model: the fence not asked; an older instance judged before its answer is merged | nothing (R1; point 2) |
| Model: a turn after a refused handshake; no turn at the end of a pull | 19 tests; 11 tests |
| Model: a restore opens degraded at a standing mark once that is acknowledged | 9 tests. The four restore histories of (2), by the comparison (step 13) |
| Model: the acknowledgement of an isolated load kept | the same 4 rows as in the product |
| Model: a pull answered by what its last step came to; one that says "gone back" though another found it | as in the product |
| Simulator: a refused handshake judged by its instance | 9 tests on the product, 5 on the model |
| Simulator: no turn before the end; a turn outside a race too | 3 of the engine's tests, none on the model; nothing (R8) |
| Simulator: a pull answered by what its last step came to; one that says "gone back" though another found it | 3 rows of C-194, and none of the second theory (R5); 2 rows of that theory |
| All three: a pull answered by what its last step came to | of the five races of pulls, `…-refused-by-its-peer-and-then-stopped`, by the comparison and its fact |

| The same wrong reading in product and model | History | What tells it |
| --- | --- | --- |
| A refused handshake judged by how its instance stands at the end | both of a pull refused and its instance then gone back | facts and counter; the comparison clean |
| A refusal that hides behind "completed" at pruned history | `…-refused-by-its-peer-and-then-stopped` | fact; the comparison clean |
| A refusal that arrives after the instance has gone back is the answer | both of an instance gone back before | fact; the comparison clean |
| A restore opens degraded at a standing mark | the four restores of (2) | facts; the comparison clean |
| A seed opens below the mark of an exporter that is lost | the two seeds of (2) | facts; the comparison clean |
| A seed checked on the answer to its load's call | the two seeds told at their load | facts. For the one with the older exporter the product's switch did not reach it, and the comparison found the model alone |
| No check at a handshake | the same two, and the completion beside a pruning | facts, in both worlds alike. The comparison finds two of the three at a later step, where the switches differ |
| A seed checked at an answer that finds it adopted | the seed adopted by one of two completions | facts, at steps 19 to 21; the comparison clean |
| No check at an answer that gives the mark | the two completions of a restore | fact; the comparison clean |

## What was run

All on SQLite but for the model's. Named classes and named histories, each under a time limit.

- **As committed:** the sixteen histories, clean, compared to their ends, every fact and counter met. The specification
  classes of this decision with the product's own tests, 116, and with the model's, 196; the engine's tests with
  `StoppedPullTests` on the product, 192; `StoppedPullTests` on the model, 13. All passed.
- **The trial changes** of the two tables; the five races of pulls at race seeds 1 to 5 as well, and at 1 to 4 with
  I65; steps exchanged, left out or added in eleven of the histories.
- **Tests of my own**, taken out again: the history of R1 with and without a handshake before it, and the five
  neighbours of R7, on each side.

Every trial change is undone.

## Not looked at

- PostgreSQL. No whole project was run: that the floors are met and the 51 long seeds clean is the engineer's run.
- The rules' own text, which this review takes as given, but for what R1 brought to decision 150.
- The faults folder beyond the list of faults and their reasons. The faults here were made by hand.
- Decision 148 (1) and the rest of decision 122's package, which are not built.
- The 26 earlier histories: named above for the check, and not run.
