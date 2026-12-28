# Review of the build of decision 148 (6)

> **What became of this review.** One reading by the adversarial reviewer of the seven commits
> `4fbac5a..3a95d7a`: the model, the product and the fuzzer's part of decision 148 (6), with the model's turn at
> the end of a whole pull (decision 147 (3)) and two histories for decision 148 (4). The product's line and the
> model are right. The fuzzer is still an independent judge: nothing in it takes its expected result from the
> product so that a wrong product would pass. Its part should be mended in one place before it merges (R2: one
> history does not state the situation that it is held by) and need not be redone. R1 is for whoever merges. The
> other four are small. Nothing is mended here.

Read against I-6, I-7, I-9 and I-10, cases C-192 and C-193, rows 146 to 148 of the ledger, the contract, and the
specification tests of `feature/decision-146-spec` at `1e3a18a`. Parts were then changed one at a time by a switch
in the product, the model or both, which is taken out again. SQLite only.

## The question asked first: is the fuzzer still an independent judge?

Yes. The engineer had read parts of `SiteService.Restore.cs` and three classes of product tests, so each thing in
the fuzzer's part was asked for what it rests on, and the two acknowledgement histories were run with **both** sides
made wrong in the same way. The comparison is then clean, as it must be, and the facts of both histories fail.
That is what a judge that had copied the product could not do.

| Part | What it rests on | Redo? |
| --- | --- | --- |
| `…-opens-no-pending-mark`: facts and two counters | The rules alone. The expected step is the last sentence of C-193, almost word for word. Its facts hold its situation: the mark of nothing at step 12 shows that the current instance answered. | No |
| `…-opens-no-standing-mark`: facts | The expected step follows from I-6: a restore that holds no row "counts no such report: there the last answer decides", and it "opens degraded or waits". The set-up is that of the product engineer's test. What came from the product is the choice of the place, not the answer. Its facts do not hold its situation (R2). | Mend |
| The floors, 10, 1 and 2 | Counts of what the set reaches. No expected result. | No |
| `WorldRun.cs`, `StoppedAndOlder.cs` | The contract: the action, its report, the mode and the mark that an instance shows. Nothing of the product's state. | No |
| `Oracle.cs`, `RaceOrders.cs` | The model's own schedules and arithmetic (below, and R5). | No |
| `Facts.RacedPulls`, and the fact of `d147-gone-back-after-…` | The report. The rules allow two answers there, and which one comes at seed 17 is the product's schedule. It fails for a wrong product (R3). | Reword |
| `PlantTests.cs`, `InstrumentTests.cs` | The number of orders of so many turns: 10, 36, 210. | No |
| The removal in `KnownFindingTests.cs` | The same history, seed and steps are in the fixed set, clean. The finding was the model's, and the model was mended from I-9. | No |
| The two seed histories | I-7 and decision 148 (4). | No |

**Can the wider race search accept what the rules forbid?** Not by being wider. A schedule is accepted only where one
run of the model gives the product's outcome and, in that same run, a state in which the comparison finds nothing;
that run's world then becomes the model's. So every schedule accepted is one that the model really produces. The
trial comparison leaves no mark, and a seed is passed over only where its order is one already run. Counting the
points as the most that a schedule has shown leaves out no order. What the search still cannot see is a wrong answer
that looks like a right one under another schedule of the model. That is so at the first schedule as at the last,
and comes of the rules and not of this change (R3).

## Before the merge

### R1. The pending line of this subject is not taken out, though the commit says so

- **Where:** the message of `6bfde46`: "The subject's line leaves the pending list." No commit of the branch touches
  `tests/pending-cases.txt`. The line `P1A-1/acknowledgement-of-a-load` is on `feature/decision-146-spec`, which this
  branch does not hold.
- **Why it matters:** once both are merged the line stands, unless somebody takes it out, and
  `An_acknowledgement_given_with_an_isolated_load_opens_nothing_once_the_site_is_enabled` is skipped. Outside
  the fuzzer it is the only test of what the product's completion does while the mark is pending: the engineer's own
  class holds there only what the load records. The previous review found the same of decisions 146 and 147.
- **What to do:** whoever merges the later of the two takes the line out and writes the sentence that the other
  decisions have there. The verify should then show that test run and not skipped.
- **How sure:** certain. With the three files of `1e3a18a` laid over this head and no line for them, the two classes
  pass whole: 55 on the product and 55 on the model.

### R2. The history of the standing mark does not hold the situation that it was built for

- **Where:** `d148-the-acknowledgement-of-an-isolated-load-opens-no-standing-mark` in `FixedSeedTests.cs`. `fuzzer.md`
  says of it: "Held by its facts."
- **What I saw:** as written it does its work: with the acknowledgement kept, it differs at step 16. But the fact at
  step 14, where the older instance answers, is only that A is adopted with a mark of three streams. That was so
  before the step. I let steps 13 and 14 change places, so that the pull reaches nobody. The history is then clean,
  performs its twenty steps, meets all four facts and its counter, **and stays so with the fault in**: without the
  older instance's answer a restore waits at step 16 whatever was acknowledged.
- **Why it matters:** it is the only history of that place, it has no counter of its own, and the specification tests
  do not reach the place either. With the fault in that place alone, what fails on the product is this history and
  three rows of the product engineer's own class. A later change of a guard or of a pull could empty the history,
  and nothing would say so. That is what the facts are for.
- **What to do:** the fuzzer's engineer states the outcome of the pulls at steps 11 and 14 (`Facts.Outcome("A")`):
  completed, with what they brought. Both follow from the rules. A counter of a completion that waits so, the older
  instance the last to answer, would do as well.
- **And, so that somebody who has not read the product holds this place on the product:** the author of the
  specification tests adds the isolated load to a history in which the mark stands and is reached and the older
  instance answered last. `AcknowledgementOfALoadModelTests` has the place already, by another way than the
  product's test: there the older instance brings the row. That set-up would serve.
- **How sure:** certain, both were run.

## Small

### R3. The document says that no history can show a pull completed at an instance gone back; one does

- **Where:** `fuzzer.md`, "Not found" of I59 in the new section, and the changed line in the section on decisions 146
  and 147.
- **What I saw:** with the fault in, `d147-gone-back-after-the-last-batch-of-another-pull` is clean in its comparison, as
  the document says. Its fact at step 14 fails, "pull Completed with 4" for "pull Unreachable with 4", and its
  counter falls to nought. So `A_fixed_history_reaches_what_it_was_built_for` finds the fault. The faults script does
  not, since it reads findings alone; that part of the text is right.
- **What it rests on:** I-9 allows both answers, by whether the pull ended before or after the other found the
  instance gone back. At seed 17 the product's pull ends after it. If the product comes to take another number of
  transactions, the fact can fail with nothing wrong, and is then to be read against the order of the race and
  given another seed, not simply rewritten.
- **What to do:** the fuzzer's engineer corrects the two passages and says the second point at the fact.
- **How sure:** certain of the first, run. The second is by reading.

### R4. The model says of a refused handshake what I-9 does not

- **Where:** `ReferenceHost.PullEverything`, the turn after a handshake that the peer refused, and the row
  `(RefusedHandshake, GoneBackMeanwhile)` of `I9_another_exchange_may_come_between_the_last_step_of_a_whole_pull_and_its_end`.
- **What I saw:** the model answers there that the peer is out of reach. I-9 and row 147 (3) speak of a pull "whose
  handshake was completed", and the test quotes those words. The product keeps to them: a refused handshake is the
  answer, and it reads nothing after it. The contract says it of "every pull", as the model does.
- **Why it matters little:** the product has no transaction between the refusal and its answer, so nothing can come
  between and no caller sees a difference. The fuzzer cannot show one, since the model has the other answer too.
- **What to do:** the architect says in I-9 which is meant, or the contract and the row are narrowed.
- **How sure:** certain of the model, run without the turn and with it. The product and the texts by reading.

### R5. Two bounds of the search

- **The number of orders overflows.** `RaceOrders` multiplies the orders of the repetitions before it caps them, and
  `Oracle.Orders` has no cap. Two repetitions of 20 and 40 turns, or of 12 and 60, give a number below nought. The
  search then ends at once and says "1 distinct order(s) of -1347265795565609655, all of them". So does one repetition
  of 31 and 31. It can only be a false finding, never a false acceptance. No race that I ran is near it: the
  longest took six turns and four. A cap before each multiplication ends it.
- **Up to 924 replays have no limit of time.** Each replays the model's world from the start: 2.5 s for the steps of
  the long seed 108064, without its convergence points. A true finding in such a race could take 38 minutes, more
  than the 2,100 s after which the faults script kills a run, and its report would be lost. It was at most 252. A
  finding written before the search begins, or a budget inside it, would do.
- **Two repetitions are searched together for a state,** so their orders multiply. Two of six turns and three are 7,056,
  past the limit, and the search then stops after 24 schedules as it did before. That too can only be a false finding.
- **How sure:** the first was run on the class alone. The second is reckoned from one timing, the third by reading.

### R6. Three statements to put right with R2 and R3

- **A comment gives the wrong step.** `d148-what-an-older-exporter-has-pruned-of-its-own-stream-stops-its-seed` says
  that B#1 "is an older instance to A once B#2 has answered (14)". A knows it from the load (11): B#1 names B#2 in
  its answer, which is why the mark is of three streams there. With steps 13 and 14 exchanged, so that B#2 has not
  answered, the history still finds the fault that it was made for. The history is right.
- **The table of races in `fuzzer.md`** has six core seeds that hold a race. Seeds 135 and 136 hold none as the fixed
  set draws them, and 16 and 50 skip theirs, since what the race would act on was never made. Two are run, 124 and
  100013. What the table says of the turn stands, but the core seeds say little about races; the fixed histories do.
- **The second acknowledgement counter** is said to count a completion "where the acknowledgement would have opened the
  site degraded". It counts each that goes on replaying and shows no mark, which can also be one that found a mark
  standing and saw it become pending. The history that it is for does reach what it says. By reading.

## The other points asked

- **The product's line.** It is the only place that writes the acknowledgement, and the two branches of the open check
  are the only places that read it. A load writes the state row afresh and carries four named things over from the
  loaded one, not this; so a second load records its own word, whichever way round the two are, also where the
  backup is of a restore that had the acknowledgement. I ran six such pairs. An adoption, an enabling, an enabling
  that adopts afresh and a completion that makes a refused adoption copy the field as it stands. An enabling
  goes ahead only at a site opened isolated, which a load that rejoined never is. A seed's load leaves the field not
  given. Clearing it at the enabling in place of the load would not have been enough: an enabling that adopts afresh
  goes another way, and a specification test fails for it.
- **The eight tests.** Some of them fail for each wrong reading that I tried (the table). They do not hold what a
  completion does while the mark is pending, which their comment leaves to the specification tests (R1), nor a
  second load, for which there is nothing to go wrong as the load is written.
- **The model's turn** is what I-9 and decision 147 (3) ask, but for R4. I-9 judges a pull by how the instance stands
  "by the time a pull ends", "whatever was completed before". The model read that in the same turn as the last
  commit, so that nothing could come between for a pull with nothing left to ask, and it could not show its own
  rule. The reasoning in the commit and in the tests is from the text, and names nothing of the product. It was not
  bent toward the product: R4 is the one place where the two differ, and there the model goes its own way. A turn too
  many could only add schedules, and each that it adds has another exchange between two steps that the rules let it
  come between.
- **The two seed histories** say what the rules say. I-7: a seed "is stopped by what an older instance has pruned of a
  stream that it is asked for", and not by one "it is not asked for (I-10)". In the first, the mark asks for a change
  of B#1's own stream, which B#1 may be asked for, and it stops, though B#2 holds the change too: decision 148 (4)
  calls that a choice. In the second, the change is of A's own old stream, which is withheld from an older instance
  while less of it is held than the current one reported. With both sides made to stop no seed for an older
  instance, the facts of the first fail with the comparison clean.
- **What neither history has** is the third half, which I-7 also says: a stream that the older exporter is asked for,
  pruned above what the mark asks, stops nothing. It is the same condition for every restore, and is not this
  decision's.

## The trial changes

"By its facts" means that a stated fact or counter of the history fails; "by the comparison", that product and model
differ. Where a place of the open check was closed, the tests that need it for a load that rejoins fail as well, and
are left out here.

| Changed | What fails |
| --- | --- |
| Product: the acknowledgement kept at an isolated load | both acknowledgement histories, by the comparison (steps 14 and 16) and by their facts; three of the eight tests; three rows of the specification test |
| The same in the product **and** in the model | both histories, by their facts alone |
| The same in the product, the standing place opening nothing | the history of the pending mark alone; three rows of the specification test |
| The same in the product, the pending place opening nothing | the history of the standing mark alone; of the tests, three of the eight. The specification test does not see it: its row of a fresh adoption fails, but only since its set-up needs the place that was closed |
| The same in the model alone | both histories; four of the six rows of `AcknowledgementOfALoadModelTests`; three rows of the specification test on the model |
| Product: the acknowledgement kept at the load and cleared at an enabling that adopts nothing | two of the eight tests; the specification test's row of a fresh adoption |
| Product: the acknowledgement never recorded | the other three of the eight; seventeen rows of the specification classes |
| Model: never recorded | both controls of its test, and three more |
| Product: a pull completed at an instance gone back (I59) | `d147-gone-back-after-…` by its fact and counter; one row of `StoppedInstanceTests` |
| Model: the turn at the end taken out | `d147-gone-back-after-…`, no outcome in all 56 orders; the twelve rows and the race of the model's test |
| Product: an older instance's pruning stops no seed | the first seed history, by the comparison and its facts |
| The same in the product and in the model | the first seed history, by its facts alone |
| Product: it stops a seed for a stream not asked for (I29) | the second seed history, by the comparison and its facts |
| The history of the standing mark with steps 13 and 14 exchanged, without a fault and with the first | nothing (R2) |

## What was run

All on SQLite but for the model's. Named classes and named histories, under a time limit.

- **As committed:** the four d148 histories, the two d147 histories of an instance gone back, and eight more that hold
  a race: clean, compared to their ends, with every fact and counter. The core seeds 16, 50, 124 and 100013: clean.
  `InstrumentTests`, 16, `PlantTests`, 108, and `KnownFindingTests`, 1: all passed.
- **Tests as committed:** the eight of the product and the specification classes `OlderInstanceTests` and
  `AnswerToTheCallTests` of `1e3a18a`, 63 passed on the product and the 55 of the specification on the model; three
  classes of model tests, 73 passed.
- **Thirteen trial changes** and one changed history, as in the table; six pairs of loads, one over the other.

Every trial change is undone, the files of the specification branch with them.

## Not looked at

- PostgreSQL. No whole project was run, so the floors were not counted: that they are met is the engineer's run.
- The 51 long seeds, the 120 seeds that were run and not kept, and the table of what the turn changed in the races:
  read, and not run again but for the histories named.
- The model's `Reference` beyond the two changes and what they call.
- The faults script and the patches, which are on another branch. The faults here were made by hand.
- Decision 148 (1), which is not built.
