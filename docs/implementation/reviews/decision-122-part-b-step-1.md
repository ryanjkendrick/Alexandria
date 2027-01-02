# Review of step 1 of part B of decision 122

> **What became of this review.** One reading by the adversarial reviewer of the change up to `83fe03c`: the
> contract, the specification tests with their pending lines, the model, and the fuzzer's allowances. No expected
> result was found wrong, and the model does what the rules say at every point that was read, but for one answer that
> the rules leave loose (M1). One test does not do what it says, and passes on the product as it is today (T1). Two
> clauses have no test on either side, and a wrong reading of each passes the whole of the new tests (T2, T3). One
> allowance of the fuzzer lasts longer than what is owed to it, and a defect was hidden behind it (F1). These four
> should be mended before the merge. The rest is small. Nothing is mended here.

Read against cases C-075, C-152, C-153, C-159 to C-162 and C-197 to C-200; rules T-4, I-5, I-6, I-7, I-10, P-9, D-10,
X-3, K-1, K-2 and K-4; rows 77, 122, 146, 148, 150, 154, 157 and 161 to 164 of the ledger of decisions; and the
brief. Doubts were settled by running single classes on the model and on SQLite, some with a line changed. All of
those changes are taken out again.

## In short

| Part | Word |
| --- | --- |
| Contract | Can merge. One sentence of comment goes with M1 |
| Specification tests | What is expected is right. T1 to T3 before the merge: one setup mended, two histories more. T4 is one line. T5 to T9 can go to step 2 |
| Pending list | Right as it is. The "-held" subjects are rightly not listed: they pass on the product |
| Model | Can merge as it is, once M1 is ruled. It passes T1 to T3 as they are proposed here |
| Fuzzer | F1 before the merge. F2 and F3 are small |

## Tests and contract

### T1. In C-161, the completion that the older instance is to answer asks nobody

- **How grave:** a test that passes on a wrong reading. It passes on the product today, which has the defect.
- **Rule:** C-161, I-7, decision 148 (1): what an older instance has pruned stops no restore that knows it for older.
- **Where:** `RestoreWithoutThePeersRowTests`,
  `C161_what_the_older_instance_has_pruned_stops_no_restore_without_the_row_and_it_opens_degraded_on_the_acknowledgement`:
  the two rows `Asked.ByACompletion`.
- **What I saw:** both links are cut before the load, and then the one to B is healed. But the host keeps the channel
  that the load was given, and the world chooses that channel at the load (`SimulatedWorld.PeerOf`): with every link
  down it is the one to the most recent instance, B#2. So the completion calls B#2, whose link is still down. Nobody
  answers, and the restore waits or opens degraded because its peer is out of reach. With `Assert.NotEmpty` on the
  high-water mark after the completion, these two rows fail on the model and the other four pass.
- **On the product:** these two rows are the only ones of the class's 14 that pass today, with the pending list
  ignored. Nothing in them tells whoever builds step 2 that the completion's own check is still wrong.
- **A history that does it**, run on both sides:

```
setup   w = TwoSites; B#2 beside, its report kept at A; bk = TakeBackup(A)
        B deregisters A; 91 days; prune B; cut A|B#2 alone
        A#2 = Restore(bk){Rejoin, stop}: its call goes to B and is refused as deregistered, no mark
        B registers A with the number
act     CompleteRestore(A#2), which B answers
assert  Replaying, or OpenDegraded with the acknowledgement; no row; the mark is not empty
        then as in the test: caught up from B#2
```

  The model passes both forms. The product fails both with `PrunedHistory`.
- **What to do:** use this setup for the two rows, and assert in every row that somebody answered (the mark is not
  empty). I read the other new tests that complete a restore or enable one for the same fault, and found it in none.

### T2. Nothing holds that the current instance's own pruning stops a restore that knows two instances

- **How grave:** a clause with no test, on either side. A wrong reading passes everything.
- **Rule:** decision 148 (1), I-7: "what the peer's current instance has pruned stops it at that one's own handshake".
- **What I saw:** the new tests have the older instance prune. C-135 has an instance that prunes where the site knows
  no other. No test has a restore without the row that has kept reports of two instances, and the newer one pruned.
- **The wrong reading:** "where the site has heard of more than one instance of the peer and holds no row, nothing
  pruned stops the restore". It was put into the model in its four places. All of `RestoreWithoutThePeersRowTests`,
  `PeerRegistrationTests`, `WithoutTheSiteRowModelTests`, `OlderInstanceTests` and `KeptOfAnOlderInstanceTests` passed.
  Such a product goes on with a restore that has to be seeded, since nobody can serve it what it lacks.
- **The history**, which the model passes in all six forms and the altered model fails in all six:

```
setup   w = TwoSites; B#2 beside, its report kept at A; then hs A<-B, or not, so that either was heard last
        bk = TakeBackup(A); B#2 deregisters A; 91 days; prune B#2; B#2 registers A with the number the refusal gives
        cut A|B; for a completion or a pull, cut A|B#2 too, and heal A#2|B#2 after the load
act     A#2 = Restore(bk){Rejoin, stop}; or then CompleteRestore(A#2); or then pull A#2<-B#2
assert  PrunedHistory; A#2 holds no row
```

- The coverage document says after C-161 "The clauses of decision 148 (1) are therefore driven whole". They are not.

### T3. Nothing holds that a seed takes no mark from a stream reported without its incarnation

- **How grave:** a clause with no test, on either side. A wrong reading passes everything.
- **Rule:** decision 154 (2), I-10, I-7: such an entry "gives no mark, neither to a restore nor to a seed".
- **What I saw:** the restore's half is held well. The seed's half is nowhere, and the coverage document does not
  say so. With the model changed so that a seed takes its mark from every reported entry, all of the specification
  and model tests of `ReportedWithoutItsIncarnation`, `LeftWithNoPeerTests`, `SeedOverWaitingChangeTests` and
  `SeedCheckTests` passed.
- **The history**, which the model passes and the altered model fails (a mark of 4, where the seed holds nothing):

```
setup   B#2 restored from a backup of B; x = CreateProject(B#2)
        pull A<-B#2 Through(x): A holds the stream and no row
        seed = ExportSeed(A); x2 = CreateProject(B#2); pull A<-B#2 Through(x2): still no row
act     B#3 = LoadSeed(seed){stop}, answered by A
assert  Adopted; the mark of B#2's stream is what B#3 holds of it; pull B#3<-A; CompleteRestore Open
```

- **Why it matters:** with that mark the seed waits for changes of B#2 that it does not ask A for, by the same
  decision, and B#2, which wrote them, is gone.

### T4. The first test of C-200 lets the release come one exchange late

- **How grave:** a test that passes on a wrong reading. One line.
- **Rule:** C-200: the site "registers the peer again and pulls: what was missing is applied, then the change that
  waited, and the report ends". One pull.
- **Where:** `LeftWithNoPeerTests`,
  `C200_a_restore_left_with_no_peer_opens_over_a_change_that_waits_for_a_missing_dependency_and_reports_it_at_once`:
  a handshake stands between the pull and the assertions, with the comment that the buffer is judged at an exchange.
  The coverage document has the same ("pull B#2<-A#2; hs").
- **What I saw:** without the handshake all three rows pass on the model. With it, a product that does not judge what
  waited for a change of the batch until the next exchange passes too, against D-5.
- **What to do:** take the handshake out of the test and of the coverage document.

### T5. Clauses that only the model is held to, though the contract can drive them

- **How grave:** clauses with no specification test. The product meets them only if its engineer thinks of them.
- **What I saw:** these tests use nothing but contract actions, and are among the model's own tests, which do not run
  on the product:

| Clause | Test on the model | What the specification tests have |
| --- | --- | --- |
| Decision 154 (1): a stream reported without its incarnation is compared at a completion, and at an enabling | `I10_a_site_that_holds_another_change_than_a_peer_that_does_not_know_the_streams_incarnation_stops` | The load and the exchange |
| Decision 154 (4): one alert for each stream; none while the peer is deregistered, nor after a registration until it has reported again | `I10_an_open_site_shows_one_alert_for_each_stream_of_its_own_that_it_lacks_and_none_while_the_peer_is_deregistered` | One stream, the peer registered throughout |
| Decision 157: a purge that waits for a missing dependency accounts for nothing, at a seed's opening and after the bound at a site that runs on | `D10_a_purge_that_waits_for_a_missing_dependency_accounts_for_nothing_wherever_lost_history_is_reported` | The restore alone |

- Decision 154 (1) also names the call at a start. No test on either side has that place.
- **What to do:** move the three to the specification tests, or write into the brief that step 2 owes each on the
  product. The start needs a test on each side's own host, or a line in the coverage document.

### T6. Smaller: "nothing was asked" is not what the assertion shows

The same C-200 test asserts that A#2 does not know B#2's incarnation, with the comment "K-4: nothing was asked". An
incarnation call tells the responder nothing, as the coverage document says itself, so a call that was made would pass
here. The assertion shows that no exchange was made. Either the comment says that, or the clause goes to the list of
what the contract does not show.

### T7. Smaller: no row waits in `JudgedAtTheSitesOwnPullTests`

Decision 164 asks for "a history that lets a change or a row wait, and then has only the peer pull". All of them
have a label. The row is the one that matters most to part B: a `Site` row that is ready and is applied while the site
is asked would have to lift, register and record with no answer to do it by. One row with the skewed world of C-160:
the row waits for skew, the time passes, the peer pulls. The row still waits, and nobody is registered.

### T8. Smaller: the row brought by an older instance while a newer one's fence stands, nobody registered

K-1 and K-4 register the peer in the transaction that lifts the fence, and an older instance's answer lifts none. The
tests have the older instance with the peer registered (the model's `Brings.TheOlderOneAfterAFence`), and an
unregistered peer only where the current instance brings the row. I found no test that fails for a product that
registers the peer whenever the row arrives. The model does it right by reading (`JudgeTheAnswerOf`).

### T9. Smaller: decision 163 without the row

Decision 163 holds "at every site, with the row of its peer's site and without". `RuleVersionOfAPullTests` has the row
in every test. Without it nobody is known to be older, and the last pull is kept with the instance that answered it.
One test in which A holds no row of B, is started under another rule version, and shows B as not current until its
next pull would do.

## The model

### M1. An enabling at a restore stopped at pruned history: the rules give the step, and no refusal as invalid

- **How grave:** smaller. It is the open question, and the two sides answer alike today.
- **Where:** `SiteLogic.EnableReplication`; `StoppedRestoreModelTests`,
  `K2_an_enabling_at_a_site_that_is_not_open_isolated_is_refused_before_its_call`, the row `HasStoppedAtPrunedHistory`;
  on the product, `EnableTransaction`. Each answers the step `PrunedHistory` with the refusal `Invalid` beside it.
- **What the rules say:** K-2: such an enabling is refused "as invalid **or** for where its restore has stopped".
  Decision 164 (2): one at a restore stopped at pruned history "answers with that **instead**". Decision 77: it "reports
  pruned history, **as its completion does**", and the completion gives the step and no refusal, as does an enabling
  that is stopped by its own call.
- **My reading:** the step `PrunedHistory`, the incarnation where one was adopted, and no refusal. An operator who is
  told "invalid" looks for a fault in the command, and the remedy is a seed.
- **What makes it loose:** the contract's comment on `RestoreReport.Refusal` says "when the state machine stopped
  (pruned history, or the command refused)", which reads as if pruned history came with one. It should be settled at
  the same time.
- **What to do:** one sentence in K-2, and both sides follow in step 2. `EnablingElsewhereTests` then asserts that
  there is no refusal; today it asserts the step alone, which is right while the question is open.

### M2. A question for the rules: an older instance's last word at a registration again, without the row

- **How grave:** smaller. The model is not wrong by any sentence of the rules.
- **Rule:** K-4: "What an older instance of the peer said of the stream it writes under (K-1) stays with the peer's row,
  and its alert stands from the registration on, because that instance may never report again."
- **The history:** B#2 is current and known at A by its request alone. B has pruned its stream, and answers A. A shows
  pruned history on B's word, and holds no row. A deregisters B's site and registers it again.
- **What the model does:** the alert is gone, and nothing brings it back if B is lost. Without the two writes it
  stands. At a first registration the word is moved to the new row and stays.
- **Why it is a question:** without the row nobody is known to be older, so the word is that of the one that answered
  last, and "what its current incarnation reported last is gone". But the reason the rule gives holds for it as well.
  C-163 does not say what a site without the row does. The product will choose by itself unless it is said.

### What was looked at for a reading that the model and the tests share

Nothing was found at these, each read in the code against the rule: the two calls under way of decision 162 (2) and (4);
the two enablings of K-4 and K-2, with I-10 first; the retention run of 162 (5); what goes and what stays of an older
instance's report; the registration that moves the kept entry; the comparison with the rule version that the site runs
now; the projections computed again at a start and at a load; and the buffer judged at the site's own answered pull
alone. T2 and T3 are the two places where the model is right and nothing would show it if it were not.

## The fuzzer

### F1. The allowance for the last pull goes on after the next pull has completed, and hides another defect

- **How grave:** a real defect of the product hides behind it, for the rest of a run. It stands for every run.
- **Rule:** decision 163: the last pull counts no more "until the next has completed". After that pull the two sides owe
  each other nothing.
- **Where:** `KnownDisagreements.PullUnderAnotherRuleVersionCounted`; `Oracle.FollowRuleVersions`, which takes a peer
  out only when the **model** shows it as current.
- **What I saw:** the peer can be not current in the model for another reason at that time, and stay so: a change that
  waits, heads that are not reached, an instance that has gone back. A product that is wrong about that reason is
  excused, with no end. The name's own text says "since its last pull", and `fuzzer.md` says "to the next pull that
  counts" and "a peer current in the product alone is found ... after the pull that follows one". Neither is so.
- **Run, twice.** The product was altered by a plant to show its peer as current where it is not:

| History | With the change of build | Without it |
| --- | --- | --- |
| Settle; A starts on rule version 2; B's clock an hour ahead; B writes a label; pull A<-B, where the label waits; A writes; pull again. From the first pull on, A shows B as current | No finding; 6 lines excused | Found at the first pull |
| Settle; backup of A; A writes, B pulls; A starts on rule version 2; A is put back; pull A<-B, gone back; B writes. A shows B as current while it has gone back | No finding; 4 lines excused | Found at that pull |

- The second is a defect that the seeded faults have already (X12-X3, "an instance gone back treats a peer as
  current"). By `fuzzer.md` about one drawn history in six sets such a build.
- **What to do:** end the entry for a peer at the site's next completed pull from it, by the step's outcome, whatever
  the model shows then; and give no allowance at an instance that has gone back, is in maintenance or is open isolated,
  where another rule decides. Add the two histories to `ModelAheadAllowanceTests` as differences that are found.

### F2. Smaller: the two allowances by name hold for every step and every instance

`D122B-report-of-an-older-instance-kept` and `D122B-mark-lowered-without-the-row` are given to a history, and not to a
step and an instance as the parting is. The first also covers an acknowledgement that the model alone has lost. In
`s100091` and `s105038` the acknowledgement stays on both sides, so there it covers what is not owed: with a model
altered to show no acknowledgement at all at A#2, both histories run to their end without a finding. Bind both to
their step and instance, and let the acknowledgement go only in the row of `RegisteredAgainTests` that needs it.

### F3. Smaller: the reducer is not given the parting

`fuzzer.md` says that what is given by name is given "to the reducer (`FixedSeedRuns.ExcusesOf`, `PartingOf`)".
`EntryPoints.cs` gives `Reducer.Reduce` and `Reducer.AsTest` the excuses alone. So a failure in the `d146` history may
be reduced to the difference that is expected. Give it the parting, or change the sentence.

### What is right about the allowances

Each says how it is taken out, and step 2 cannot leave one behind unseen: the facts that the model shows otherwise, and
the counts of what was excused, fail once the product follows. The purge that follows from decision 163 is not
excused, and is found. A state that is put back takes with it what the harness followed. The parting of the `d146`
history needs exactly its nine lines; that its two worlds are not compared from step 9 on is said where it stands,
and the facts of steps 9 and 10 and the invariants still run.

## What was run

On the model or on SQLite, each under a hard time limit:

- The build of the whole at `83fe03c`: no warning, no error.
- The eight new classes on the product with the pending list ignored. Passed, of all: `WithoutThePeersRowTests` 8 of 21,
  `RestoreWithoutThePeersRowTests` 2 of 14 (T1), `ReportedWithoutItsIncarnationTests` 0 of 22, `LeftWithNoPeerTests` 0
  of 11, `RuleVersionOfAPullTests` 2 of 12, `KeptOfAnOlderInstanceTests` 3 of 9, `JudgedAtTheSitesOwnPullTests` 10 of 10,
  `EnablingElsewhereTests` 6 of 6.
- The histories of T1 (model and product), and of T2, T3, T4 and M2 (model).
- The model altered for T2 and for T3, on the classes named there.
- The plants of F1 and F2, each as a single test.

## Not looked at

- PostgreSQL, in any way. No fuzz run, and no run of the whole suite or of the faults script.
- `docs/architecture/data-model.md`, and the text of D-4, D-5 and T-6. They were used only as the decisions quote them.
- The brief outside its part B, and the product's code but for its restore, completion and enabling.
- The bodies of the fuzzer's fixed histories, but for those named here.
- T7, T8 and T9 rest on reading. No altered model was run for them.

---

# Second reading: the mends

> **What became of it.** A second, shorter reading by the same reviewer, at `0592a2d`, of what was changed after the
> reading above: a change to the simulator's engine, the fourth pass of the specification tests, and the third pass of
> the fuzzer. Of the twelve findings F1 to F3 and T1 to T9, ten are taken and two in part: behind the narrower
> allowance of F1 another defect can still hide (S1), and one of the three rows that T5 added does not catch what it
> says it does (S2). The fuzzer's document gives two survey seeds to a case whose situation they do not have (S3). No
> expected result was found wrong, and nothing found here has to hold up the merge. Nothing is mended here.

M1 and M2 were ruled as decision 165, which is not built in this step. Tests that still expect what it changed are
known, and are not counted here.

## Each finding

| Finding | Word | What shows it |
| --- | --- | --- |
| F1 | Taken in part | Both plants of the first reading are found now, with the change of build and without. Four others are not: S1 |
| F2 | Taken | Each allowance by name holds at one step and one instance. The lost acknowledgement is a name of its own, given to the one history that needs it. One step or one instance aside it covers nothing |
| F3 | Taken | The reducer runs with the parting and prints it. Its two new tests pass |
| T1 | Taken | The completion is answered by the older instance now, and the mark is asserted in every row. Both rows fail on today's product, at the claim |
| T2 | Taken | The model altered to spare every instance where the row is not held: all six new rows fail |
| T3 | Taken | The model altered to take a seed's mark from such a stream: the new test fails, and so does the one of the seed's alert |
| T4 | Taken | The model altered to judge nothing that waits in the first exchange after a registration: the six rows of skew and unknown fail. The handshake is gone from the test and from the coverage document |
| T5 | Taken in part | One alert only, or one that rests on a deregistered peer: both rows fail. The comparison left out at a completion, or at a start: that row fails. Left out at an enabling: **nothing fails**, S2 |
| T6 | Taken | The comment says what the assertion shows |
| T7 | Taken | The model altered to judge the buffer when it is asked: the new test fails |
| T8 | Taken | The model altered to register the peer with the row whoever answered, with the fence lifted or not: both rows fail each time |
| T9 | Taken | The model altered to take the last pull back only where the row is held: both rows fail |

The third clause of T5, a purge that waits for a missing dependency, is taken whole: with any purge in the buffer
taken to account for what waits, the restore, the seed and the site that runs on all fail.

## Findings

### S1. The allowance for the last pull still hides a peer that is not current for another reason

- **How grave:** smaller than F1 was. The window is shorter, and a purge that follows from such a defect is a difference
  of its own, which is found (`A_purge_after_another_rule_version_is_found`). What hides is the field `IsCurrent`.
- **Rule:** X-3: a peer is current only if it is enabled, its last pull lies inside the freshness window, the heads it
  reported are applied, and nothing from it waits. Decision 163 adds one condition and takes none away.
- **Where:** `Oracle.FollowRuleVersions` and `OwesAPullUnderItsRuleVersion`. The entry ends at the site's next
  completed pull. Until then *every* reason is excused for which the model shows the peer as not current.
- **Run.** Each history was run clean, and then with the product altered by a plant to show B as current at A from the
  step named on. Product and model agree in every clean run, so the product is right today in all of them.

| After a settling, A starts on rule version 2; then | With the change of build | Without it |
| --- | --- | --- |
| an hour passes, so that the last pull is no longer fresh; A writes | No finding, 3 lines excused | Found at that step |
| A disables B; A writes | No finding, 3 excused | Found at that step |
| a pull from B is stopped after one of two changes, short of B's heads | No finding, 5 excused | Found at that step |
| B was restored beside itself before, and A knows the newer instance; the older one, its clock an hour ahead, writes; A pulls from it, and the change waits for skew; A writes, and pulls from it again | No finding, 6 excused | Found at that pull |

- **The departure from the wording of F1** (a completed pull that an older instance answered ends nothing) **is right.**
  X-3 counts a pull only if the peer's current incarnation answered it, and such an answer "records nothing of the
  peer". So the last pull is still the one before the start, the model rightly shows the peer as not current, and a
  product that does not know decision 163 yet differs, as expected. To end the entry there would report that
  difference as a new one. Where the site holds no row of the peer's site nobody is known to be older, and there the
  entry ends, which is right too.
- **Does it open the hole again? In part.** The fourth row above is the departure at work: any number of an older
  instance's pulls can pass, each can bring something that waits, and a product that overlooks it is excused. But the
  first three rows need no older instance. The cause is not the departure. It is that the allowance asks when the last
  pull was, and not whether that alone explains what is seen.
- **What to do:** excuse `IsCurrent` only where every other condition of X-3 holds as the model shows it: the peer
  enabled, its last success inside the window, its reported heads reached by the cursors, and nothing in the buffer but
  an embedding set that waits for its generation. The observation has all four. The end at the next completed pull can
  stay as it is. The four histories can join `s_notCurrentForAnotherReason`.
- **In the document:** "Such a line never comes from a step after the site's next completed pull" is not so where an
  older instance answered that pull. The paragraph on decision 163 says it right. And "found after a change of build as
  it is without one where a change of the peer waits for skew" holds only for a pull that the current instance answered.

### S2. The row of an enabling passes where the enabling does not compare

- **How grave:** small. One clause of decision 154 (1) is still held by nobody.
- **Rule:** I-10, decision 154 (1): the comparison holds for the answer to the incarnation call at a load, a
  completion, an enabling and a start.
- **Where:** `ReportedWithoutItsIncarnationTests`,
  `C197_a_backup_of_the_site_put_back_stops_at_the_first_call_that_the_peer_answers`, the row `OfAnEnabling`.
- **What I saw:** the model was altered so that an enabling compares only the streams whose incarnation the peer knows.
  This row passes, and so does every other specification and model test that had run when the time limit ended the run
  (2,950 results, no failure). The enabling goes on to its replay, whose handshake makes the comparison and stops the
  instance. Its step is gone back either way. The comment says the test catches an instance that replays.
- **What to do:** enable with `StopBeforeReplay = true`. Tried: the sound model still gives gone back, and the altered
  one gives `Adopted`, so that the row fails as it should.

### S3. Seeds 107,933 and 108,489 are not C-162, and nothing holds what they show

- **How grave:** small today, and a trap for step 2.
- **Rule:** C-162 and the sentence of K-1 that it rests on speak of a site *without* the row of its peer's site, whose
  peer has pruned that row: the alert "names the peer that answered, also at a site that has not registered it".
- **What I saw:** both seeds stop where the document says, by the difference it names. But in both the site **holds**
  the row. In 107,933 A has applied B's stream 1 to 3, the row's creation with it, and knows B's incarnation as
  current; what it lacks is 4 to 10. In 108,489 A knows all four incarnations of B's site. What B has pruned there is
  something else that A still needs.
- **Why it matters:** the model raises the alert at a site that has not registered the peer whether or not it holds the
  row. I think that is right: by I-7 a puller "which needs what was pruned learns it from the pruned-history check",
  and decision 122 (2) keeps the answer of a peer that is not registered "until the row shows it to be an older
  instance's", so also once the row is there. But no case says it in so many words, and both C-162 and the new fixed
  history have a site without the row. Step 2 can be built by the letter of C-162, pass all of that, and still stop at
  these seeds.
- **Run:** the new history with one pull by A put before its first step, so that A holds the row, eight steps in all.
  The model raises the alert and the product none, as in the seeds. Without that pull it is the fixed history.
- **What to do:** say in the document that the site holds the row and that I-7 is the rule; give step 2 this second
  history beside the first; and have the lead say whether C-162 is to name both.

### S4. Two comments that the change of the engine has made false

`DecisionEightyThreeModelTests`, above
`M85_a_start_attempts_an_adoption_refused_as_uncorroborated_and_a_refusal_again_leaves_it_as_it_was`, says that a start
cannot reach its peer in this harness. `LastAnswerDirectTests` says the same as its reason to stand beside the
simulation. Neither test is weaker for it: the first cuts the link itself, and the second drives the product directly.
The reason that the second gives for being there has gone.

## The change of the engine

**It is what T-5 and I-6 say.** A start of a loaded instance that has not adopted attempts the adoption as the load did,
and asks its peer. The mark of a restore is taken from that answer.

**It lets nothing through that the rules forbid**, as far as I could see:

- What decides whether an instance calls is the host, as it was. The product calls at a start only where the instance is
  loaded, not adopted, not gone back and not stopped at pruned history, and asks nobody where its rows hold the peer
  deregistered. The model has the same conditions. An instance that is open, open isolated or gone back makes no call.
- The peer has to run, and to be neither in maintenance nor open isolated nor gone back, as for every other call. An
  instance in its own start is not running, so nothing reaches it, and two that start together do not meet.
- The answer is applied in the one transaction of the attempt, as a completion's is. The flag falls when the start
  fails, too.

**No test passes for a new wrong reason.** With a line that wrote down each call that is answered during a start:

| What ran | Calls answered during a start |
| --- | --- |
| All specification and model tests on the model | Three: the other test of `M85`, `M35` with its first attempt refused, and the new row of C-197 |
| The specification and product tests whose classes restart an instance, on SQLite (36 classes) | One: `UnadoptedInstanceTests`, the loaded instance |

Each of the three older ones asserts what is still right with an answer. `M85` does not look at the mark, which is where
the answer shows.

**The restated fact of `m85` is what the rules give.** B's second instance was refused its adoption for its counter. At
step 96 its start attempts it again and asks A, and A reports two streams, its own and the one of B's first instance. By
I-6 the restore takes its mark from that answer, so the mark names two streams. The instance stays in maintenance,
since a start attempts the adoption and nothing after it. The old fact, none, rested on a call that reached nobody.

## The new history of C-162

Its facts follow from the case, K-1 and K-4, and from the specification test of the same case, which has the same steps.
The one number, 6, is what B has written when it prunes: the three changes of its initialisation, two labels and the
deregistration. A site without a peer prunes by age alone. I see nothing in it that could only have come from the
product's code, and nothing that turns on how retention purges. The allowance covers one alert, of one kind, at one step
and one instance, and only where the product shows no alert at all.

## The third seed

The account of 108,949 is borne out. Its nine steps, run as the document words them, give one purge in the product and
none in the model at the last step, with the peer enabled and no change of build. Without the forged copy both purge.

## What was run

On the model or on SQLite, one at a time, each under a hard time limit:

- The build at `0592a2d`: no warning, no error.
- The eight changed classes: on the model 119 of 119 pass; on the product, with the pending list ignored, 33 of 119. The
  new tests that fail there fail at what they claim and not in their setup. The three with a subject that ends in
  "-held" pass on both.
- Sixteen alterations of the model, one at a time, over the same classes. Thirteen are named above. Of the others, the
  comparison left out at the load of a backup is found by a test that was there before. Left out at the load of a seed,
  or at the completion of an instance that has not adopted, nothing finds it. Both are rare, and I ask for no test.
- Three of those (the enabling, the seed's load, that completion) over all specification and model tests as well. My
  time limit ended each run at about 2,950 results, with no failure among them.
- `ModelAheadAllowanceTests` and `ReducerTests`: 35 of 35.
- The histories of S1 and S3, and five histories of a forged change after a change of build, which found nothing.
- Seeds 107,933 and 108,489, and the nine steps of 108,949.

All changes made for a trial are taken out again.

## Not looked at

- PostgreSQL, in any way. No run of the whole suite, of the fuzzing project or of the faults script.
- Which fixed histories have a call answered during a start. The document says that `m85` alone changed a fact; I read
  `m85` and did not measure the others.
- Seed 108,949 itself. Only its nine steps were run.
- A change of build that races with a pull in one step, where the order of the two is not followed.
- Whether the documents of decision 165 are right, and decision 166.
