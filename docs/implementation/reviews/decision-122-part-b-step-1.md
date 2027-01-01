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
