# Review of step 2a of part B of decision 122

> **In one paragraph.** One reading by the adversarial reviewer of the change up to `c6e02e1c`: the specification
> tests, the model and the fuzzer for decisions 165 to 168. No expected result was found wrong, and no wrong reading
> was found in the model. The row of `RegisteredAgainWithoutTheRowTests` that was changed is right as it is now, by a
> derivation of its own (below). What is wrong is what the tests let through. Step 2b is held by the specification
> tests, since the model's own tests never run on the product, and the wrong readings of findings 1 to 7 pass every
> one of them. Each was put into the model and is told by a history given here, and all but one of these were run
> through the contract, one of them against what the coverage document says. These should be added before the product
> is built to the rows. The rest is small. Nothing is mended here.

Read against rows 165 to 168 of the ledger of decisions, and 106, 122, 145, 146, 148, 154, 155, 162 and 164 where
those rest on them; rules T-4, T-5, I-3, I-5 to I-10, P-5, P-9, X-3, X-4, X-7, K-1, K-2 and K-4; cases C-159 to C-163,
C-196 and C-197; the backup document, the data model, and the brief. Every change made to try something is taken out
again.

**How a wrong reading was tried.** One alteration of the model at a time, then the specification and model tests of
the phase 1A classes and of the older classes that touch replication (3,000 cases in round numbers, 89 of them skipped
for the provider), with the pending list ignored. "Spec 0, model 2" says how many cases of each kind failed. "Trial"
is a test of mine, written for this reading and not kept; its history is given so that it can be written again.

## In short

| Part | Word |
| --- | --- |
| Specification tests | What is expected is right. Findings 1 to 7 before the product is built to the rows |
| Model | Right at every point that was read or tried |
| Pending list | The four subjects fail on the product for the reasons their lines give. One line hides two cases that pass (10) |
| Simulator's engine | It hides the refusal of an enabling at one step (8). Older than this change, and in the way of 165 (1) |
| Coverage document | Two of the things it says cannot be driven can be (2, 8) |
| Fuzzer | The allowances are as narrow as the document says. Its text needs four small mends (11) |

## Findings

### 1. The last answer of a peer that was never registered: five clauses without a test that the product has to pass

- **Row:** 167 and 168 (2), K-1, K-4. A site that holds its peer's row and never registered it keeps the last answer
  and judges the alert from it. "An older instance's answer counts there for the stream it writes under alone, which
  the field keeps beside that answer." The next answer that is kept replaces the last. What an instance says later of
  its own stream takes the place of what it said, "also in the report that the site still keeps of it". And "it is the
  same for the last answer of a peer that the site has never registered" as for a report: what an instance learned
  later to be older said of its own stream stays.
- **Where:** `WithoutThePeersRowTests`, `C162_a_site_that_holds_the_row_and_never_registered_the_peer_...`, and
  `KeptWordTests`, `The_same_holds_of_the_last_answer_of_a_peer_never_registered`. In both the alert ends by a seed at
  most, the instance that prunes is the current one as far as the site knows when it answers, and no
  registration comes between the word of an instance and the report of a newer one. The tests of a later word, and of
  an alert that ends, have a registered peer.
- **What I did:** each clause left out of the model, one at a time.

| Left out | Spec | Model |
| --- | --- | --- |
| an answer of an instance that is known for older counts | **0** | 1 |
| the next answer replaces the last, so that the alert ends | **0** | **0** |
| an instance's later word takes the place of the one in the answer that is still kept | **0** | **0** |
| a first registration keeps whose word it was, so that it outlasts the newer one's report: by a command | **0** | **0** |
| the same by the adoption of a restore that the newer one answers | **0** | **0** |

- **Why it matters:** the product has no part of this yet. It is all to be built in step 2b, beside the peer's row,
  where the same rules stand already, and a copy that leaves one out is what one would expect. The second leaves an
  alert that asks for a seed and never ends.
- **Trials.** All pass on the model and fail on the model with that clause left out. On today's product they fail at
  their first alert, for want of decision 167. `setup` is that of the test named above: A registers nobody, and holds
  the word of B#1 that it has pruned what A lacks; a = TakeBackup(A); B#2 = Restore(a backup of before that) beside
  B#1; "fence" is hs A<-B#2, hs A<-B#1.

```
known   A registers nobody, B registers A; pull A<-B; B#2 = Restore(TakeBackup(B)){Rejoin} beside B; pull A<-B#2
        B#1 deregisters A, writes, 91 days, prune B#1, registers A with the number; A: no alert
        hs A<-B#1, twice: active; hs A<-B#2: active still
next    setup; B#1 put back to before its pruning registers A; hs A<-B#1: none
later   setup; fence; A put back to a: active; hs A<-B#1, which knows that it is retired: active, and A knows B#2 for
        the current one
        B#1 put back to before its pruning registers A; hs A<-B#1: none; nobody registered throughout
first   setup; fence; hs A<-B#2; stop B#1; A put back to a registers B, or A#2 = Restore(a){Rejoin, stop}, answered by
        B#2, which registers B: active; hs with B#2, which tells the fence: active still
```

- **A mend has to hold:** the four histories.

### 2. Two places where "received" may be built as "needs", and the document says one cannot be driven

- **Row:** 168 (2), K-1, K-4: "The condition is what the site has received, and not what it needs then, because a
  fence may rise after the word is kept". It names three moments: the word as the report is replaced; the word of an
  instance that is known for older when it speaks; and the word at a registration again.
- **What I did:** each of the three judged by need in the model, one at a time.

| Judged by need | Spec | Model |
| --- | --- | --- |
| as the next report replaces it | 4 | 4 |
| as an instance known for older says it | **0** | 2 |
| at a registration again, while the older one's report is the kept one | **0** | 2 |

- **Why it matters:** today the product does judge the second by what it has received
  (`KeepWhereOlderInstanceServesFrom`), though its comment says "above what this site then needs", as K-1 did until
  row 168. Step 2b opens that method. A product that came to do what its own comment says would forget the word, and
  nothing would tell.
- **What the coverage document says** of the third is not so: "Only the newer one can tell it so, and after its answer
  the peer is in reach (I-6), so the site does not open to register anybody." A third instance of the peer, older than
  both, can tell it. It learns from the site of the newest one and of the fence as that one put it, and its answer to
  the call of a load leaves the peer out of reach.
- **Trial** of the third. It passes on the model, and with the third place judged by need it is the only case of a
  specification test that fails:

```
setup   B#1 = Restore(TakeBackup(B#0)){Rejoin} beside B#0; pull A<-B#1, pull B#1<-A; b = TakeBackup(B#1)
        B#1 deregisters A, writes, 91 days, prune B#1, registers A with the number; hs A<-B#1: PrunedHistory
        a = TakeBackup(A); B#2 = Restore(b){Rejoin} beside both; cut A from B#0 and B#1; hs A<-B#2
        heal A-B#0; hs B#0<-A, hs A<-B#0 (B#0 knows of B#2, and of B#1's fence, which is low); cut A|B#2
        A#2 = Restore(a){Rejoin, acknowledged, stop} beside A, answered by B#0; cut it from all three;
        CompleteRestore:
        OpenDegraded. A#2 knows B#2 for the current one, and B#1's report is the kept one still. No alert
act     A#2 deregisters B and registers it again
        hs A<-B#1 (it learns that it is retired and tells its fence), hs A<-B#2, hs A#2<-B#2: the fence rises
assert  PrunedHistory active at A#2, naming B
```

  Without the two commands the alert stands as well. Today's product fails it for want of 168 (2), as it should.
- **Trial** of the second. It passes on both sides today, and with the second place judged by need it is the only case
  of a specification test that fails:

```
setup   B#2 = Restore(TakeBackup(B)){Rejoin} beside B; pull A<-B#2 (A knows B#1 for older); cut A|B#1
        B#1 deregisters A, writes, 91 days, prune B#1, registers A with the number
        heal; hs B#1<-A: B#1 says from where it serves and does not know yet that it is retired. The fence is low: no
        alert
        a = TakeBackup(A); hs A<-B#1, which tells its fence: active; hs A<-B#2, hs B#2<-A
act     A#2 = Restore(a){Rejoin, stop} beside A, cut from B#1; hs A#2<-B#2, which brings the fence and can serve
        nothing up to it
assert  PrunedHistory active at A#2, naming B
```

  The same trial holds that the load of a backup keeps an older instance's word (9).
- **A mend has to hold:** both places with a low fence that rises afterwards, and the sentence of the document taken
  out.

### 3. The order of the checks is held for a restore and a clock, and not for a seed, nor for the counter at a start

- **Row:** 165 (3), I-10: the comparison, then pruned history, then "the clock and the counter", "at a load, a
  completion, an enabling and a start alike". T-5: a seed's load, and a completion or a start after it, adopt as a
  restore does.
- **Where:** `OrderOfAnAdoptionTests`. Every row loads a backup. The coverage document says that the start has "the
  clock out" alone, and does not say that the seed is left out.
- **What I did:** the clock, or the counter, judged first in the model, in one place at a time.

| Judged first | Spec | Model |
| --- | --- | --- |
| clock, at the load of a seed | **0** | 1 |
| clock, at a completion after a seed's load that it refused | **0** | **0** |
| clock, at a start after one | **0** | **0** |
| counter, at a start | **0** | **0** |
| clock, at a completion, or a start, after a restore's load that it refused | 3 each | 2 each |

- **Why it matters:** a seed's adoption is another path of the code on both sides, and the row names the load without
  saying of what. An instance so refused has its operator put the clock right at a site that has gone back.
- **Trials**, both of which pass on both sides today:

```
seed    A's operating system does not vouch for its clock; settle; a, b = TakeBackup(A), TakeBackup(B); A writes
        "lost"; settle;
        held = TakeBackup(B); [A put back to a, B to b; A writes "since"; settle;] s = ExportSeed(B); B put back to
        held; 2 h
        A#2 = Seed(s, A){stop, 5 minutes off}, answered by B
          bracket in: GoneBack, NotAdopted; out: Replaying, ReadOnly ClockUncorroborated
        the same with the load answered by nobody, and then a completion, or a start, that B answers
counter as in the tests of the counter at a completion, with a stop and a start in the place of the completion, B cut
        off after it: GoneBack; PrunedHistory; both: GoneBack; neither: Replaying
```

- **A mend has to hold:** the six rows of the seed and the four of the counter at a start. The two attempts that adopt
  afresh were not tried with the counter.

### 4. Nothing holds that a stop takes the place of the refusal that was recorded

- **Row:** 165 (3): "In the first two the stop takes the place of the reason an earlier attempt recorded."
- **Where:** `OrderOfAnAdoptionTests` asserts the step and the refusal of the report after the attempt, and no test
  starts the instance again, or asks again once the peer shows nothing any more.
- **What I did:** the model made to leave the refused adoption standing beside the stop at pruned history. At a
  completion: **spec 0, model 0**. At a start: **spec 0, model 0**. So a product passes whose next start attempts the
  adoption again at a restore that has stopped for good, and adopts where nothing is in the way by then.
- **Trial**, which passes on both sides today and fails on each altered model:

```
setup   A's operating system does not vouch for its clock; a = TakeBackup(A); B deregisters A, writes; b =
        TakeBackup(B); 91 days;
        prune B; B registers A with the number; B cut off; A#2 = Restore(a){Rejoin, 5 minutes off}: refused for the
        clock
act     B in reach: a completion, or a stop and a start: PrunedHistory
        B put back to b registers A; A#2's clock put right; A#2 stopped and started
assert  PrunedHistory still, no incarnation, and the same of a completion
```

- **A mend has to hold:** both attempts that stop it, and a later start that would succeed if it attempted anything.

### 5. What the older instance says later may be built to clear all that is kept of it

- **Row:** 168 (2), K-1: "What the instance says later of that stream, on either side of an exchange, takes the place
  of what it said before, wherever that is kept". Of that stream, and of no other.
- **What I did:** the model made to clear the whole of the kept report when its giver, known for older by now, says
  something of its own stream. **Spec 0, model 0**: nothing on either side tells it.
- **Why it matters:** the alert then ends though the site still lacks what that instance has pruned of another stream,
  and "raises the alert whole until the next report that is kept replaces it" is broken by a handshake that is not
  one.
- **Trial**, in `KeptWordTests` and with its own helpers, passes on both sides today and is the only test that fails
  on the altered model, whichever side asks:

```
setup   as in What_it_pruned_of_another_stream_stands_until_the_newer_one_reports_...: A#2 restored, the older one
        alone in reach
        at its load, the older one having pruned a stream of its site that it does not write under, and nothing of its
        own
act     hs between A#2 and the older one
assert  PrunedHistory still; hs A#2<-the newer one: none
```

- **A mend has to hold:** exactly that, both sides asking.

### 6. A held test of decision 166 does not catch what its comment says

- **Row:** 166, X-3: retention waits for the records that share the *highest* HLC, and for no other.
- **Where:** `ForgedDeleteRecordTests`, `A_later_delete_of_the_stream_lets_the_site_purge` (held): "Catches: a site
  held up for good by a record that is not the latest."
- **What I did:** the model made to wait for every delete record of the entity. **Spec 0, model 0.** The page is
  restored between the two deletes, and the restoration takes the earlier records out, the copy among them (P-5). So
  the later delete stands alone, and the test passes whatever the product asks of the earlier ones.
- **Trial**, which passes on both sides today and fails on the altered model:

```
setup   a page at both sites; cut; B deletes it; a minute passes; A deletes it; heal; settle (two deletes, neither has
        seen the other)
        DeliverForged(A, B's delete, OtherCoordinates), applied; 91 days; settle
assert  Retention(A) purges the page; the same without the copy
```

- **A mend has to hold:** two deletes made apart, a copy of the *earlier* one, and a purge at the site that holds it.

### 7. Decision 166 may be built into the pruning of the log too

- **Row:** 166, X-3: "All this is asked for a purge alone: what is pruned from the log stays as K-1 has it."
- **Where:** `ForgedDeleteRecordTests`. One row prunes the holder's log before the retention run, and asserts nothing
  of what the run pruned.
- **What I did:** the model's acknowledgement altered in the place that both jobs ask, so that the log keeps what no
  peer can have passed. **Spec 0, model 4.** The product has one such place as well
  (`RetentionFacts.AcknowledgedByEveryPeer`), which is where a hurried mend would go. Its log would then keep the
  copy's row, and with it the rest of that stream, for good.
- **A mend has to hold:** that the log pruning of the holder removes the copy's row. I wrote no trial of it. The model
  test (`EqualDeleteRecordsModelTests`) asserts it in one line, and nothing in it needs the model.

### 8. The engine hides the refusal of an enabling at a restore that waits before its replay

- **Row:** 165 (1), K-2: at a site that is not open isolated, and has not stopped at pruned history, an enabling is
  refused as invalid.
- **Where:** `SimulatedWorld.Restore.cs`, `Replay`: a report whose step is `Adopted` is followed by a pull and a
  completion unless the action stops before the replay. It does not look at the refusal. An enabling at a restore that
  has adopted and waits gives `Adopted` with `Invalid`, and the world then replays the restore and answers `Open` with
  no refusal. Older than this change.
- **Shown:** `Restore(bk){Rejoin, stop}`, then `EnableReplication`, on both sides: `Open`, no refusal. With
  `StopBeforeReplay`: `Adopted`, `Invalid`. `EnablingElsewhereTests` has a row `Replaying`, whose mark is pending, and
  no row for this one.
- **What follows from it:** the coverage document says of the second of two enablings that "a `Race` has no order". It
  has one that a seed draws, and the suite uses that already (`DeregisteredMeanwhileTests`, C-196). What hid the
  answer is the above. Two enablings in a `Race` at a site open isolated, both with `StopBeforeReplay`, seeds 1 to 12,
  give on the model and on SQLite, in every one, one report `Adopted` and one `Adopted` with `Invalid`, and either
  comes first under some seed. A model whose second enabling reports `Adopted` and no refusal fails that trial and no
  other specification test.
- **Still not driven:** the second one where the first has stopped at pruned history meanwhile, and the second one
  whose answer shows that the site has gone back. Both want a third action between the two. The model's own tests hold
  those.
- **A mend has to hold:** `Replay` leaves a report with a refusal as it is; the row in `EnablingElsewhereTests`; and
  two enablings side by side, exactly one of them refused. The fuzzer runs through the same engine, so its fixed set
  is to be run again with it.

### 9. Smaller clauses that the model's tests alone hold

| Row | The wrong reading | Spec | Model |
| --- | --- | --- | --- |
| 168 (2) | as the report is replaced, what the older one pruned of *every* stream is kept beside the next one, if it pruned some of its own too | 0 | 2 |
| 168 (1) | the load of a backup, or the adoption after it, drops what it holds of an *older* instance's word. The current one's is held | 0 | 1 |
| 168 (5) | the backup of a site open isolated whose *enabling* was refused at pruned history is loaded as one that the check has stopped | 0 | 2 |
| 165 (1), 162 (4) | the second of two enablings side by side stores what its call brought | 0 | 1 |
| 165 (1), 164 (2) | its answer is not compared first | 0 | 2 |

  For the first, the test that says it catches "the word on the other stream kept beyond the report" has a giver that
  pruned nothing of its own, so there is no entry to keep the other beside. One more row, whose giver has pruned both,
  would hold it. The second is held by the trial above (2). For the third, the tests of the backup of a stopped
  restore have one stopped at its load and one at an exchange, and can take the refused enabling as a third. The last
  is what row 165 says that the product owes; its own test has to come with step 2b, since no specification test can
  ask for it.

### 10. The pending list

- `P1A-1/forged-delete-records` hides two cases that pass on the product today:
  `A_site_whose_single_latest_delete_record_is_no_part_of_its_stream_purges_nothing(TheWriter)` and
  `At_a_site_with_no_peer_the_age_has_to_have_passed_since_each_record_by_its_own_times(TheOriginal)`. Until the
  product's change a product that loses either is not told. They belong to the held subject.
- The comment on `P1A-1/learned-later-to-be-older` says "Both sides owe it". The model passes all of it. The coverage
  document says the same in its text to C-163 ("until both sides have it").
- All other pending cases fail for the reason their line gives. Two come to their point late: the row
  `The_same_holds_...(registered: False)` fails in its setup for want of decision 167, as its comment says, and the
  three rows of `What_is_kept_stands_when_the_row_arrives_before_the_next_report` fail at the alert that comes before
  the row does. So what those rows are for is not shown on the product until the first step of each is built.

### 11. The fuzzer's document

- It says that "all thirteen histories of this step were written from the rules, the decisions and the model ...
  before the product was run with them or read", and in the next sentence that the thirteenth came after the product
  had run the other twelve. The fact of 12247 does follow from X-3, and from nothing that only the product shows: a
  record alone at the highest HLC is the latest, and no watermark passes one outside its stream. The first sentence
  should say twelve.
- The table of runs says that the ordinary suite compares "every comparison and nothing excused". Since step 1 it runs
  with the allowances given by name.
- In "Compared how far", the sentence on the three histories of decision 166 was put before "Its facts at steps 9 and
  10", which speak of another history.
- "The contract has no way to it" is not so of 165 (2)'s row that arrives between a registration again and the next
  report: `RegisteredAgainWithoutTheRowTests` drives it with `AcceptSkew`, and the fuzzer has a step for that. Nor is
  it so of the second enabling as far as 8 goes.

### 12. Comments beside the contract that are behind the rows

- `Actions.World.cs`, on `EnableReplication`: "the read-only incarnation call, a fresh adoption if the peer holds a
  higher incarnation of this site (I-6), the pruned-history check, then the replay". By 165 (3) the pruned-history
  check comes before the fresh adoption, and the comparison before both.
- `Semantics.cs`, on a refused `EnableReplication`: that it "changes and stores nothing, and reports where the restore
  stands". By K-2 it stores a refusal as deregistered, and the counter with a stop; by 168 (3) at a site open isolated
  the restore stands at `OpenIsolated` and the report says pruned history.

## The row that was changed

`RegisteredAgainWithoutTheRowTests`, the row in which an older instance's word is kept and the peer's row then
arrives. Derived again without the model:

1. A has received B#1's stream up to H, and the row of B's site waits in its buffer.
2. B#2 was restored from a backup that held that stream up to H0, adopted, and says so in every report: B#1 is retired
   at the sequence it held, H0. A heard that before B#1 spoke again. By I-5 a site keeps what each report says of an
   incarnation, in the order it came, also where it holds no row; nothing of B#1 withdraws it.
3. B#1 does not know that it is retired, so it tells no fence of its own. So once the row is applied and the reports
   that were kept are merged, the one fence that A can know of that stream is the one of B#2, at what A has received
   itself.
4. B#1 has pruned above that only. By I-7 a site needs nothing of a retired stream above its fence. So nothing that it
   lacks is needed, and the alert ends with the row. B#2's next report says the same of the fence.
5. In the row that was added B#1 had learned of B#2 and told its own fence, which is its head. That is the higher one,
   and a fence only rises (I-5, I-7). The pruned changes lie under it, A lacks them, and the alert stands.

Both rows are right as they stand, and so is the model test beside them.

## The fuzzer's allowances

- **Drawn seeds.** None reaches an allowance given by name: `ExcusesOf` and `PartingOf` answer a seed without a name
  with the one standing allowance of decision 163 and with no parting, and an allowance that has not been bound to a
  step covers nothing. By reading.
- **What can hide.** Each new allowance covers the lines of one difference, at its step and its instance. The class
  that holds them (`ModelAheadAllowanceTests`, 40 cases) passes, and its neighbouring differences are the right ones.
  What the document says can hide behind each is complete, as far as I could find.
- **One planted in the product:** its retention made to ask for no acknowledgement at all. The three histories of the
  parting run clean with it, with the same number of lines excused, and their facts hold too, since those state the
  purge. 12238, which stands beside them, is clean as well. This is what the document says of that parting, and it is
  no more than it says.
- **What goes unseen after the parting.** In the three histories step 9 is the last, so what is lost is the comparison
  at the end of the run alone.
- **In the faults script** the fixed set runs with the allowances and without the facts, which are watched only for a
  history that is named. So a seeded fault whose only sign lies under an allowance is told by the ordinary suite and
  not there. The document could say so beside what can hide. It matters for no fault that is listed today.
- **f147, step 94.** The enabling reports the step of pruned history and no refusal. That is what K-2 gives by 165
  (1), whatever the product does. Fault I5-I7 reports another step there, and the step is compared as before, so the
  fault means what it meant.
- **The facts of the thirteen histories** are what the rules give, each read against its rule.

## What was tried and held

- **The model at each of the four rows**, by reading, and by 67 alterations. Those not named above were caught by the
  specification tests: among them the later word that leaves the first in place, or is put beside it alone; the kept
  word dropped at the replacement, at the first registration or at a registration again; what is kept without the row
  given by an older instance; the row's arrival that drops it; a stop at a completion on a kept word; the alert shown
  only at an open site; the report of an enabling that is refused at pruned history, with a refusal, or kept; the
  incarnation of a gone-back report; the clock before the two checks at a restore; the watermark of a peer's own
  current stream; one record of two; the age of one of two.
- **Alterations that the nearest classes did not catch and that change nothing anybody can see:** a later word put in
  the kept report alone; a word kept without the row only where it is needed; the check of what was carried instead of
  what was pruned, with one peer; an applied watermark for a received one in the acknowledgement. Three more could be
  seen and were not given a history: a newer report that clears what older instances said, and a word that puts out
  another instance's, which both need two older instances side by side; and the age of a second delete record taken by
  one of the two clocks of K-2 alone, which needs the two to part.
- **A message that does not say from where its sender serves a stream:** the model keeps what it has, and its own test
  holds that. The contract has no such message, as the document says. The product drops the word there today
  (`KeepWhereOlderInstanceServesFrom`), so step 2b has to bring a test of its own for it.
- **A seed answered by an older instance at a second attempt:** I suspected that a stale note of which peer waits
  could lower a mark. Such an attempt takes as its marks what the seed holds, and nothing at or below a mark can wait.
- **What a restore shows as the reason it is read-only** differs between the sides where it stopped at pruned history
  before it adopted: the product says maintenance, the model nothing. It writes under no incarnation there and refuses
  as not adopted, and the harness leaves all but the step, the incarnation and the alert out of the comparison at such
  an instance (its exclusion E11). Older than this change.
- **Decision 106.** No new test and no fact expects the fence to stand or to lift after an answered pull that brings
  nothing.
- **Independence.** No sign that an expected result was taken from the product or the model, beyond the sentence in
  11.

## Runs

On SQLite or the model, in this tree alone, one run at a time, each under a limit. Every build was made with warnings
as errors and gave none.

| Run | Result |
| --- | --- |
| The eight new or changed specification classes on the model, pending ignored; again at the end on the clean tree | 144 of 144 passed, both times |
| The same on SQLite, pending ignored | 83 passed, 61 failed, all in the pending subjects and the cases that the list names |
| The whole test project on the model | Stopped by me after six minutes: 4,315 passed, 16 failed, all 16 in classes that test the product alone and do not hold for the model |
| The model's tests and the classes of P1A-1, P0-15 and P0-16 on the clean model | 2,491 passed, 89 skipped, none failed |
| 67 alterations of the model | Most first against the classes that are nearest (260 cases). Those that findings 1 to 9 count as not caught, against 2,580 to 3,242 cases |
| The trials, 28 cases | On the model all pass. On SQLite 21 pass, and 7 fail for want of decisions 167 and 168 (2) |
| `ModelAheadAllowanceTests` | 40 of 40 passed, 174 s |
| Four histories of decision 166 with a fault planted in the product's retention | 4 clean |

## What was not reached

- The whole test project was not run to its end, and the fuzzer's fixed set, its extended seeds and its seeded faults
  were not run at all. Of the thirteen histories I ran four, and those that the class of the allowances runs.
- Wrong readings were tried in the model, since the product has none of the four rows yet. What the product will do in
  the same place is another reading, with step 2b.
- At the load of a backup and at an enabling, the clock or pruned history judged before the comparison was not
  planted. There are rows for the load in `OrderOfAnAdoptionTests`, and the second clause is held at a completion and
  a start.
- The counter at the two attempts that adopt afresh was neither driven nor planted.
- Nothing was run on PostgreSQL.
