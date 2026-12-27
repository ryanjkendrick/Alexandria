# Review of the product's part of decisions 146 and 147

> **What became of this review.** One reading by the adversarial reviewer of the product's part of decisions
> 146 and 147, `e646b62..908ab8a`. The code does what both rows ask, in every place they name. Two things are
> to be mended before the verify (R1 and R2): the specification tests of both decisions are still skipped on
> this branch, and two parts of the change are held by no test. The other five are for a ruling, for the
> package of decision 122, or small. Nothing is mended here.
>
> **What followed.** R1: the lines of both decisions came off the pending list on this branch. R2: the author
> of the specification tests wrote four tests, named under the finding; the reviewer undid each part again,
> and each now fails one of the four. One claim of R2 was wrong and is corrected in place. R3 goes with the
> package of decision 122, as decision 148 (1) has it. Decision 148 rules R4 and R5: the rules stand. R6 is
> owed to the package that builds the restore tool. R7: the fuzzer's second round moved the history to its
> fixed set, where it is compared to the end.

Read against decisions 146 and 147 and the rules they change, together with the specification tests, the
contract and the model. The parts of the change were then undone one at a time, by a switch in the product that is
taken out again, to see which test fails. SQLite only.

## Before the verify

### R1. The specification tests of both decisions do not run on this branch

- **Where:** `tests/pending-cases.txt`, the two blocks of decisions 146 and 147: C-143, C-193, C-194 and the
  subjects `enabling-by-an-older-instance`, `mark-of-an-older-instance`, `pruned-by-an-older-instance`,
  `registered-where-the-fence-is-lifted` and `stopped-at-pruned-history`.
- **Found:** the file says that the change that makes the later of the two sides follow takes the lines out.
  Both sides follow at `908ab8a`, and the lines are still there. Eighteen tests, a theory counted once, are
  reported as skipped. A verify of the branch as it stands passes without them, and all that holds four parts
  of the change is among them: the refusal of the override, the order of C-135, the enabling that an older
  instance alone answers, and what such an instance has pruned (the table below).
- **With the lines out:** the sixteen classes named at the end pass whole on the product, 229 tests, and the
  ten specification classes pass whole on the model, 132 tests.
- **How sure:** certain, it was run both ways.

### R2. Two parts of the change are held by no test

Each was undone, and nothing failed in the sixteen classes or in thirty-six more. Each shows in a short history,
which passes as the product is and fails with the part undone.

- **The giver that an enabling writes.** `EnableTransaction` writes `MarkGivenBy` with the mark. The history: a
  backup that knows nothing of the peer's newer instance is opened isolated; the older instance answers the
  enabling; a pull brings all that it holds; a handshake alone with the newer one shows whose word the mark
  was; a completion that reaches nobody answers that the restore replays. Without the giver it opens whole,
  and lacks what the newer instance wrote. That is C-193's harm by way of an enabling.
- **The pruned-history check, "any stream while the mark is pending", in the derived sense.**
  `ReplayNeedsWhatIsPruned` asks `MarkIsPending`. The history: the older instance gives the mark and a pull
  reaches it; the newer one's handshake says that it has pruned changes of its own stream, of which the mark
  asks nothing. The restore stops at that handshake (I-7). With the stored field asked instead it does not.
- **How sure:** certain, both were run. The product is right in both; what is missing is a test.

One more that no test holds, for which I ran no history: the exemption of seeds in `ReplayNeedsWhatIsPruned`.
The exemption in `MarkIsPending` has its test.

*Corrected after the review.* This paragraph first named the exemption of seeds in `AdoptUnderExclusion` as
well. That was wrong: the condition stands twice there, and with both undone
`A_seed_takes_its_mark_from_the_older_instance_that_exported_it_and_keeps_it` fails, so a test did hold it.

*Written since, for this finding,* in `OlderInstanceTests`:
`A_mark_that_an_enabling_took_from_the_older_instance_is_pending_again_once_the_current_one_is_known`,
`The_handshake_that_makes_the_mark_pending_again_stops_the_restore_for_what_the_current_instance_has_pruned_of_its_own_stream`,
`A_seed_keeps_the_mark_of_the_older_instance_that_exported_it_and_opens_on_it` and
`What_the_older_instance_has_pruned_of_its_own_stream_stops_the_seed_that_it_exported`. With each part of this
finding undone again, one of the four fails.

Not counted, since no history tells them apart from the product as it is:

- The stored `MarkPending` in `LowerMarkToReport` and in `MarkFallsToReceived`: a mark whose giver is retired
  is not read again before another is taken, so its fall shows nowhere.
- The mark withheld in `AdoptUnderExclusion`: with the giver written beside it, the same mark is pending in the
  derived sense from the start.

## Histories that open or stop wrongly, on both sides

### R3. An older instance lowers a mark at a restore that does not hold the peer's row yet (C-161)

- **Where:** `PullerHandshake` calls `LowerMarkToReport` where `CreditedToCurrent` says so, and that counts any
  instance while the row of the peer's site is not held. The model does the same (`LowerMarkTo`, at a site
  that holds no row for the peer).
- **The rule:** K-1, from decision 122 (2): until a site holds that row, "none lowers a mark". C-161 is the
  case.
- **The history:** a backup of A from before it held the row of B's site, restored with rejoin. B's newer
  instance answers the completion and gives the mark, which asks for what it wrote. It goes out of reach, and
  B's older instance answers the next pull. The mark of the newer one's stream falls to nothing, since the
  older one does not report that stream. The pull brings the row, and A learns which is the current one. The
  giver is still the newer instance, so the mark is not pending. A handshake alone with the newer one brings
  its report, and the next completion opens the restore whole, without what it wrote.
- **How sure:** certain, run on the product and on the model, with a pull and with a handshake first, and with
  the operator's acknowledgement as without.
- **Not this branch's fault:** decision 122 is in the ledger as rules merged and nothing built. It is written
  here because the end is the one that decision 146 was made to prevent, and nothing in the change stands in
  its way: `MarkGivenBy` names who gave the mark, not who lowered it.
- **For that package:** the same words of K-1 say that no answer lifts the fence of a refusal as deregistered
  before the row is held. `PullerHandshake` lifts it, and registers after it, before the row is there. When the
  lifting moves to the transaction that applies the row, the registration of decision 146 (5) has to move with
  it.

### R4. An older instance's pruning stops such a restore for good

- **Where:** `ReplayNeedsWhatIsPruned` and `Unservable` exempt an instance that the site knows to be an older one
  of its peer. Without the row it knows none.
- **The history:** as in R3, but the older instance has pruned a change of its own stream that the newer one
  still serves. The newer one answers the completion; the older one answers the next pull; the restore stops at
  pruned history in the handshake of the pull that would have brought the row. The newer one, in reach again,
  can do nothing for it.
- **What the rules say:** by the letter this is right (I-5, I-7: "known"). But decision 146 exempts such an
  instance because the stop is for good and its pruning says nothing of the current one, and decision 122 (2)
  lets nothing that cannot be undone rest on an instance that the same pull can show to be an older one. Both
  reasons hold here. The remedy is to cut the older instance off and restore again, and nothing says so.
- **How sure:** certain of what happens, run on both sides. Whether it is a fault is for the architect, best
  with decision 122's package.

### R5. A completion whose own answer was taken can still open degraded

- **Where:** `OpenCheckTransaction.MarkStood`, set only where the completion asked nobody.
- **The history:** a restore with the acknowledgement. The older instance, not known as one yet, answers the
  completion and gives the mark. Before the open check a handshake of a pull beside it is answered by the newer
  one. The mark is pending by then, and the restore opens degraded, though both instances of the peer have just
  answered.
- **What the rules say:** I-6 excepts a completion that "found a mark standing, and so asked nobody". This one
  asked, so the letter is kept. The reason given for the exception, that the peer has not been found out of
  reach, holds as well.
- **What it costs:** the site opens for its users in degraded mode where another completion would have waited. It
  loses nothing. It takes a race of two transactions.
- **How sure:** certain of what happens, staged in a direct test. The model takes a completion as one step and
  has no such history. For the architect: "whose mark is pending by its end though an answer gave it one".

## Small

### R6. `WaitsForCurrentInstance` is not set exactly where the tool is to say it

The backup document has the tool say that it waits for the peer's current instance where the restore goes on
though an older one has pruned something. The field says it in the common history, where the mark is pending.
It is not exact in three others:

- **Missing where the mark stands.** The current instance gave the mark and its report, and since then only the
  older one answers. The restore waits for the current one, whose changes the mark asks for. The field is
  false, because `heard` is true. Run. The second place that sets the field, in the branch of a standing mark,
  asks for no report heard; I found no history that reaches it, and undoing it fails no test.
- **Said when nobody answered.** `OlderPeerAnswered` stays from the last answer that set it. A completion that
  is given no peer, or reaches none, says that the restore waits for the current instance because an older one
  answered a pull before. Run. It is true of the restore, and not what the comment on the field says of it.
- **Missing at the load.** A load whose call the older instance alone answered says nothing; the next completion
  does. By reading.

None of the three does harm while no tool reads the field. The package that builds the tool should settle which
sense it wants; "an older instance answered last, and the restore has not opened" is one that covers all.

### R7. The fuzzer's known finding is clean

Row 147 has `d146-a-pull-that-stops-its-puller-while-it-wants-chunks` go out with the product's change. It is
still in `KnownFindingTests` and in `fuzzer.md`. Run here, it says that it is clean now and belongs in the fixed
set. It does not fail, so nothing will ask for it again. The allowances for a model ahead of the product, on the
fuzzer's own branch, end with this change as well.

## The parts undone

What failed when each was undone, with the pending lines out. The first four are those that the engineer had not
undone. On the branch as it stands every test named for them is skipped (R1).

| Part undone | What fails |
| --- | --- |
| The refusal of the override at a restore stopped at pruned history | `StoppedRestoreTests.A_restore_that_has_stopped_at_pruned_history_refuses_the_override_as_in_maintenance` |
| The registration after the lifting of the fence | `C135_the_exchange_that_lifts_the_fence_of_a_refused_enabling_registers_the_peer`, both rows |
| The enabling that an older instance alone answers: it goes ahead, or it answers "unreachable" in place of `OlderInstanceAlone` | the same seven for either: four of `OlderInstanceTests`, its test of pruning by an enabling, the C-138 test and the C-183 test |
| The exemption of what an older instance has pruned, at a load and a completion (`Unservable`); at a handshake (`ReplayNeedsWhatIsPruned`) | `What_the_older_instance_has_pruned_of_its_own_stream_stops_no_restore`: by the load and by a completion; by the load and by a pull |
| How the instance stands at the end of a pull: gone back; stopped | one row of `StoppedInstanceTests`; four rows there and three of C-194 |
| The stop asked in a batch; for chunk sets; in a part of a judging; the handshake that stands when a part was left out | one row of `StoppedInstanceTests` each for the first two; two rows of `JudgingPartsTests` and the C-176 test; one row there and the C-176 test |
| The derived sense in the report; before a completion asks; for the answer to it; at the open check | 8, 8, 6 and 5 tests, those of C-193 and C-143 among them |
| The answer judged as if merged | the test of the two completions |
| The exemption of seeds from the derived sense | `A_seed_takes_its_mark_from_the_older_instance_that_exported_it_and_keeps_it` |
| An answer at a stopped restore ends the alert alone | `An_answer_that_comes_after_the_restore_stopped_at_pruned_history_ends_the_alert_alone` |
| No mark from an older instance at a completion | two of `OlderInstanceMarkTests` |
| `MarkStood` | `A_completion_that_asked_nobody_does_not_open_the_restore_degraded_on_a_mark_that_became_pending_meanwhile` |
| The stored mark withdrawn at a degraded opening | that test and two of C-193 |
| The giver written at an adoption; at a completion; at an enabling | 4; 9; none at the review (R2), one of the four tests written since |
| The derived sense in the pruned-history check; the exemption of seeds there and in an adoption | none at the review (R2), but for the exemption in an adoption, which the seed's test above held; each fails one of the four tests written since |
| The fall of a stream that the peer no longer reports | `Finding_n101` of `FuzzerRound12Tests` alone |

## The points asked

- **Readers of the mark.** The stored `MarkPending` is read in `MarkIsPending` alone. The stored `HighWaterMark` is
  read in `ReplayNeedsWhatIsPruned`, `MarkFallsToReceived`, `LowerMarkToReport`, the report and the open check, each
  after the derived sense is asked, and in `WaitingAtTheExporterToo`, for a seed alone. None asks the wrong sense.
- **Steps beside each other.** Every step that decides reads the state again under the exclusion. The reads
  outside it, before a completion asks and at the end of a pull, lead to one question too many at worst: a
  completion's is judged again, and a pull's is a single read of one row after its last transaction. An answer
  that finds a mark standing or the instance open merges, ends the alert and registers, and brings no mark and no
  report; one at an instance stopped at pruned history ends the alert alone. A start that finds the restore
  adopted goes the way of a completion's answer. `PullerHandshake` asks whether the instance takes part before it
  looks at the rule versions. A refusal stays the pull's answer. A load that replaces the database under a pull
  makes that pull's peer out of reach. R5 is the one thing found.
- **The stored state after a degraded opening on a mark pending again.** The rules bear the reading that the mark
  stays not shown: I-6 has it pending "from then on", and a restore that has opened "stays as it is". The
  sentence in the contract on `HighWaterMark` limits when learning of a newer instance has effect. It says
  nothing of a mark that was pending before the opening, and would be clearer if it did. The model keeps the same
  two facts. Nothing is misled by the stored mark: the report asks the derived sense, the open check, the falls
  and the pruned-history check ask for a restore in its replay, a load writes the state afresh, and a seed
  carries none of it.
- **A peer whose row is not held.** That no instance is known as an older one until the row is applied is what
  I-5 and C-193 say, and what the model does. R3 and R4 are what follows.
- **`WaitsForCurrentInstance`:** R6.
- **The schema.** The field is in the row type, both baselines, the data model and the table of fields. An
  adoption, an enabling and a completion write it with the mark, a load of a backup or a seed starts without it,
  and the two falls keep it. No path writes a mark and leaves an earlier giver beside it. A standing mark with no
  giver comes of an answer that named none, or of no peer asked, and stands as before. A backup from before this
  change holds a baseline of another name, and the start refuses it with the message for a migration it does not
  know; no build has been released. The field would be cleared by the load in any case.
- **The revised tests.** None was weakened to pass. The test of the two completions asserts more than it did, and
  `JudgingPartsTests` covers the second kind of stop. The test of a handshake that lowers a mark and finds pruned
  history has a new set-up, a peer put back, and the same assertions. `Finding_c49` no longer shows the mark fall:
  its peer is seeded, and the giver is an older instance now. Its comment says so. Its last assertion on the mark,
  nothing asked of the old stream, holds also where the mark is empty. The fall that it held is held by
  `Finding_n101` alone. The change in `DirectSite` moves a helper and changes no test.

## What was run

All on SQLite but for the model's. Every run was of named classes, under a time limit.

- **The branch as it stands,** sixteen classes: 194 passed, 18 skipped, none failed.
- **With the pending lines out:** the same sixteen, 229 passed; the ten specification classes on the model, 132
  passed.
- **Thirty-five trial changes,** one run of the sixteen classes each: thirty-three that undo a part, and two that
  tried a mend of R3. The nine undone parts that failed nothing there were run in thirty-six more classes as well
  (427 passed and 7 skipped with nothing undone).
- **Trial histories** for R2 to R6, those of R3 and R4 on the model as well.
- **`KnownFindingTests`** of the fuzzer: 2 passed.

The sixteen: `ConcludesNothingTests`, `CurrentIncarnationFirstTests`, `PeerRegistrationTests`,
`OlderInstanceTests`, `RefusedEnablingTests`, `ReleasedPurgeTests`, `StoppedPullTests`, `StoppedRestoreTests`,
`AnswerToTheCallTests`, `RefusedCompletionTests`, `OlderInstanceMarkTests`, `StoppedInstanceTests`,
`PeersIncarnationsOfAnAnswerTests`, `JudgingPartsTests`, `FuzzerRound13Tests` and `LastAnswerDirectTests`.

Every trial change is undone, the trial histories with them.

## Not looked at

- PostgreSQL: its baseline was read and not run.
- No whole project was run, and nothing of the fuzzer but its two known findings.
- Races only as far as a direct test stages them between two transactions. Nothing was run under load.
- What the tests of the model alone hold, and the model's part beyond the places that a finding led to.
- What a restore tool will do with `PeerCall` and `WaitsForCurrentInstance`, since there is none.
