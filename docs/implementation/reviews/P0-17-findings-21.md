# P0-17, twenty-second part: the fuzzer's twenty-first round, six seeds of 1,200 never drawn

**State: closed; the gate is met at `ab0feb8`.** The gate was met again at `91b556d` (the
twenty-first part). The hosted runs that gave that gate its surveys drew 1,200 seeds no run had
drawn before, and six of them were not clean. A fuzzer's engineer (Opus, high) traced and reduced
each; the lead ruled (decision 84, pull request 125). Two are defects of the product (findings 155
and 156, pull request 126) and four are corrections of the model (M88 to M91, pull request 127);
three of the four follow a sentence the rules or the contract lacked. A seventh difference came
from no seed: the fuzzer's engineer built a history by hand beside decision 84's sentence on an
enable, and the two sides parted there. The lead ruled it (decision 85, pull request 128) and the
product was corrected (finding 157, pull request 129). With those fixes in, the gate's conditions
were met at `630ddad`, and 600 more seeds never drawn left one not clean, 6817. The owner chose to
have it traced before closing: it is a defect of the product (decision 86, pull request 130;
finding 158, pull request 131), and the gate was taken again after it. This is the last round
P0-17 is held open for: the task closes with it, and what later ranges find is handled as ordinary
defects (see "Closing the task").

## The survey

At `91b556d`, 600 seeds a run, on hosted runners; the table is in the twenty-first part. Every one
of the 4,200 seeds drawn before (1360 to 5559) was clean and compared to the end. Of 1,200 never
drawn (5560 to 6759), 1,194 were clean and six were not: 5658, 5722, 6001 and 6062 in run
48956060205, 6341 and 6527 in run 48956062512.

The lead replayed the six on Windows at `91b556d`: each gave the same first finding at the same
step and place.

## The six seeds

The engineer replayed each with a trace, cut it at its finding and reduced it, and read both sides
at the places the trace named. Four reductions stopped at the reducer's limit of 15 minutes and
are not minimal. The lead did not run the traces or the reductions again; the lead read the rules,
the decisions they came from and both sides' code at each place before ruling.

| Seed | First difference | Reduced to | Ruling |
|---|---|---|---|
| 5658 | step 116: a seeded site adopts above a stub's HLC in the model, at its exporter's clock in the product | 26 steps, at the limit | for the product, with a sentence (T-5); M89 |
| 6001 | step 151: a seeded site adopts below its own earlier incarnation in the product | 94 steps, at the limit | against the product, with a sentence (T-5, I-6); finding 155 |
| 5722 | step 128: a released set of embeddings says the clock moved in the product, not in the model | 32 steps, at the limit | for the product, no sentence; M88 |
| 6062 | step 123: an isolated restore that has restarted adopts at its enable in the product only | 10 steps | for the product, with a sentence (T-5); M90 |
| 6341 | step 148: the product raises the alert of pruned history for a stream above the site's own fence | 45 steps, at the limit | against the product, with a sentence (I-7); finding 156 |
| 6527 | step 121: a generation that names another page as its root is refused by the product, committed by the model | 8 steps | for the product, with a sentence in the contract; M91 |

### Seeds 5658 and 6001: what a load's last HLC is (T-5, I-6; M89, finding 155)

Both are a seed's adoption, and both turn on what "the last HLC its loaded rows hold" means. They
were ruled together and came out on opposite sides.

In 5658 the exporter had expunged a revision that still waited in its buffer for skew. The stub it
kept carries the revision's own HLC, 300 seconds ahead of either wall clock. The model took every
HLC of every row of a seed and adopted above the stub's; the product adopted at the exporter's
clock. T-3 keeps a stub from moving a receiver's clock, so that nothing stamped ahead carries a
clock past the skew check. A seed that counted the stub would carry it there by another door, and
would be the override nobody ran. The product is right. Round two's ruling, "above the newest HLC
the seed holds, whoever stamped it", was made of the exporter's newest HLC and is kept as that.

In 6001 the exporter was a restore still replaying, which refuses the incarnation call. Its rows
held the seeded site's own earlier incarnation, learned by report, with an adoption HLC three
hours ahead. The product merges that HLC when the exporter reports it and merged nothing here, so
the new incarnation adopted below its own site's earlier one. I-6 says what the merge is for: the
new incarnation adopts above every other incarnation of its site. What an instance reads in its
own rows it knows as surely as what it is told. The model is right.

T-5 now says the last HLC of loaded rows is the last HLC of the instance they were taken from,
which a backup and a seed carry, raised by one thing the rows hold: the adoption HLC they give for
an incarnation of the loading site itself. A stub's HLC does not raise it. I-6 says a load merges
that adoption HLC from its own rows whether or not anyone answers.

M89: the model's load takes the exporter's or the backup's last HLC and raises it only by the
adoption HLCs the rows give for the loading site's incarnations; a restore does as a seed does.
The walk over every HLC of every row is gone. One thing went with it that no sentence covers: the
HLC of the register of served embedding spaces on the site's own row is no longer counted.

Finding 155: the product's two loads start the clock from the last HLC carried, raised by the
adoption HLC the loading site's own row gives. The engineer confirmed a restore had the same gap,
where the backup's instance had learned a sibling incarnation by report, and covered it. Nothing
new is stored. Six tests; three fail without the fix and three are controls (the exporter answers;
a stub ahead of the exporter's clock; another site's adoption HLC).

Three readings the product engineer made and the lead kept:

- The raised HLC is also what T-5 judges the adoption against. The sentence says the rows' HLC
  "raises" the last HLC, and the model judges against the same value.
- The product merges at the load and the model at the adoption. For an instance that has loaded
  and not adopted, the two could show different clocks; the six seeds whole are clean with both
  sides in, and no history has been built to look for it.
- The own row's adoption HLC is merged even where that incarnation is already retired in the rows.

### Seed 5722: whether a released change moved the clock (M88)

A handshake judged a buffer again and released, in one transaction, a set of embeddings that
passed the skew check and then waited for a generation released beside it. The product's entry
said the clock moved; the model's did not. The contract on the outcome already says a change that
passes the skew check in a transaction says so in the one entry that transaction gives it. The
model's release of a change that had waited for a generation never set the flag. Ruled against the
model with no new sentence.

M88: the release says the clock moved where the change passed the skew check in this transaction,
and not where it passed in an earlier one. Left alone and not checked against "one entry": a
change that arrives in a pulled batch, waits and is released at the batch's end has two entries in
the model, as before.

### Seed 6062: an enable while a time awaits corroboration (T-5, M90)

An instance restored isolated was superseded by a rejoining restore of its site, then rebooted with
its wall clock 91 days past its last HLC and the operating system's flag off, so its time awaited
corroboration. The convergence point enabled it. The product accepted its time on the peer's
clock, from the answer to the call the enable makes, and adopted afresh; the model refused the
adoption as uncorroborated.

Decision 64's sentence judges such an adoption "as a write of a running site is" because the
instance "has not restarted since its time was accepted". Here it had. The rules did not say how
an enable is judged while a time awaits. An isolated instance takes part in no exchange, so under
the model's reading nothing but the flag could ever corroborate it, at the one moment it has its
peer's clock in hand. T-5 now says the answer to the enable's call shows the instance its peer's
clock as an exchange does: within the bound the time is accepted and the adoption judged as a
write of a running site; otherwise the time goes on awaiting.

M90: the model's enable takes the peer's clock from the answer where the instance's time awaits,
whether or not it adopts afresh; where a fresh adoption is then refused, the acceptance goes back
with the rest of the enable. Not ruled and not built: whether the answer is also a corroboration
for an instance whose time does not await. The path that takes the acceptance back has no test.

The engineer also noted how the seed gets there: the oracle's convergence point enables every
running instance that is open isolated, not only the newest of its site, which is how an older
instance came to supersede a newer one. That is the oracle doing what an operator could do, and it
is left as it is.

### Seed 6341: need up to the fence (I-7, finding 156)

A restore opened degraded knew its own retired incarnation to sequence 9. Its peer's request
reported that stream to 12, served from above 10. The product raised the alert of pruned history
at once, for changes it would have rejected as above the fence (I-2); the model capped what is
needed at the fence the site knows and raised nothing. An alert the site could not end by
receiving what it names is not an alert of something it needs. I-7 now says a site needs nothing
of a retired incarnation's stream above the fence it knows when it is asked, whatever head the
report gives, and the need begins when that fence rises.

Finding 156: for a retired stream the product's alert bounds the reported head by the fence its
rows hold when the alert is judged. Two tests; the one for the retired stream fails without the
fix and the control (a stream that is not retired) passes either way.

Not changed and not ruled: a restore's stops at pruned history (at its adoption, at an enable, at
the capture of a pending mark and at the replay handshake) still read the reported head as it is.
The product engineer read them: at an enable and at the capture of a pending mark the stop can
show one step earlier than the new sentence would have it, with the same outcome.

### Seed 6527: a generation's root (the contract, M91)

The generator gave two pages one symbol: a draw inside a race rewinds its counter when a purge
draw returns nothing, and in this history two runs of step ids occur twice. A generation was then
published naming, as its source's root, a page the source does not belong to. The product refused
it as invalid; the model committed it. The contract named the root only so that a write could be
refused as purged; the data model already calls it the page or document the source belongs to.
The contract's comment now says a call that names another is refused as invalid.

M91: the model refuses such a call as invalid, after the refusal as purged. The generator is left
as it is: ingestion cannot produce the call, and the repeated ids harm nothing else that was seen.

### A history built by hand: an enable that adopts nothing afresh (T-5, decision 85, finding 157)

Seed 6062's enable adopted afresh. The fuzzer's engineer, adding that seed's fixed history, asked
what the same enable does where nothing is adopted afresh, and built it in eleven steps: a site
restored isolated over itself and opened; 91 days pass; it is rebooted with the flag off, so its
time awaits corroboration; `replication enable` runs with the peer in reach and no later
incarnation of the site at the peer. The model accepted the time on the answer, as M90 had built
it. The product committed the enable and left the time awaiting, with the alert of an
uncorroborated clock standing until the replay's first exchange: it read the peer's clock in the
answer only in the guard of a fresh adoption.

Decision 84's sentence says the answer "shows the instance its peer's clock as an exchange does"
and then speaks of the adoption. The lead read T-5, the product's enable and the model's, and ruled
for the model: the answer is the same answer whether or not an adoption follows, and an instance
that has its peer's clock in hand and agrees with it has nothing left to wait for. T-5 now says an
enable that adopts nothing afresh accepts an awaiting time on its answer likewise, and that an
enable that is refused, at the pruned-history check or at its fresh adoption, accepts nothing: a
refused enable changes nothing.

Finding 157: an enable that keeps its incarnation and commits accepts the time where the answer's
clock agrees within the bound, the bound included. The acceptance is the one an exchange makes,
drawn out into a helper both call. Nothing new is stored and there is no migration. Nine tests;
two fail without the fix (the history as built; the clocks exactly the bound apart) and seven are
controls.

Three choices the product engineer named, which decision 85 does not settle:

- Agreement is judged on the call's own two clock readings, as the fresh adoption's guard judges
  it; an exchange compares against the clock read inside its transaction.
- Where the time does not await, the enable records no corroboration; an exchange would. The model
  does nothing there either.
- A time within the bound after a reboot, not yet accepted, is accepted by the enable as within the
  bound; the model's enable acts only where the time awaits.

Not ruled and not changed: a completion's call that captures a pending mark accepts a time only
where it adopts afresh.

**The three choices, probed.** A second fuzzer's engineer built a history by hand for each place
the product engineer named, and for the completion; each was clean and compared to its end, and
the engineer read each trace to confirm the history reached its case (its runs, on Windows; the
lead read its report and did not repeat them).

- *A time within the bound, not yet accepted.* A reboot that leaves the clock within the bound is
  accepted at the reboot by both sides, so the case needs the clock set back: the reboot leaves it
  91 days in error with the flag off, and it is then set to 30 seconds past the last HLC with no
  write between. The alert ends on both sides and the last corroboration is still the restore's.
  At the enable both sides accept: the product by its guard's verdict of a time within the bound,
  the model because its record that the time awaits stands until something accepts it. The same
  result by two means.
- *A time that does not await.* With no reboot, and with the flag on at the reboot and ten seconds
  before the enable, neither side records a corroboration at the enable.
- *A completion's call with a pending mark.* A rejoining restore with the link down, 91 days, a
  reboot with the flag off, the link healed, the restore completed. The completion takes its mark
  from the answer and opens; neither side accepts the time on that answer, both stay read-only as
  uncorroborated, the alert stands and a write is refused alike. The two sides agree. T-5 names an
  exchange's answer and an enable's call, not a completion's, and decision 85's reason would read
  the same there: it is left for the gate 0 report, not ruled.

The lead had the first and the third added to the fixed set (`enable-set-back`, 7 steps, and
`completion-awaiting`, 10 steps), so that a change on one side alone shows. They hold agreement
and have no seeded fault. The third's comment says it is not ruled and that a ruling may change
its fact.

### Seed 6817: when a kept report is merged (I-3, I-5, decision 86, finding 158)

The lead traced this one, and reduced it from 150 steps to five: a backup of B; a seed exported
from A; B seeded from it; the backup restored beside, stopped before its replay; the convergence.
A, which had registered nobody, held no row of B. The restore asked A first, so A kept what that
request said of B's incarnations, as decision 58 has it. A then pulled the seeded instance's whole
stream of three changes in one batch, B's row first.

The product merged the kept report in the rule that creates the row. The later incarnation was
current by it, so the older one was retired there, with a fence read from the stored cursor, which
a batch advances only when it is done. The fence was zero; the second change was above it, was
rejected with an alert, and ended the batch; and the transaction committed a received cursor of 1
beside a fence of 0, which I-3 forbids. The model merged the report at the transaction's end and
took all three. Decision 58 said which transaction merges the report and not when in it. Ruled
against the product, with the sentence: at its end, after every change it brings. In the seed the
changes came again at a later exchange. Had the older instance been lost first, what it had handed
over would have been refused for good.

Finding 158: the rule notes the site, and the merge runs in the step every transaction that
receives or releases changes ends with. Five tests; three fail without the fix.

Left as it is: the rule for a row already held reads the stored cursor too, so a change retiring
the incarnation of its own stream in the middle of a batch could set a fence too low. The product
engineer found no way to reach it, since the handshake before a pull has by then told the site.

## The model's tests

Seventeen, in one file. By the modeller's runs, the eight that assert the new behaviour fail with
the model's changes reverted, each on its final assertion, and the nine controls pass either way.
The whole histories of 5722 and 5658 were not built as model tests; smaller shapes were.

## With the fixes

**Before the fuzzer's changes.** At develop with findings 155 and 156, combined with the model's
branch in a scratch commit of the same tree as the fuzzer's branch began from, the lead replayed
the six whole on Windows: each clean and compared to the end.

**The fuzzer's first part** (an engineer on Opus, high; its runs, on Windows and possibly under
load, not repeated by the lead, who read the diff). Six fixed histories and six seeded faults, one
pair for each correction:

| History | From | Steps | Fault | Found at |
|---|---|---|---|---|
| f155 | seed 6001, shortened from 94 steps | 51 | `I14-I6`: a load merges no adoption HLC its own rows give | step 151 |
| f156 | seed 6341, shortened from 45 | 13 | `I15-I7`: a retired stream's need runs past its fence | step 148 |
| m88 | seed 5722, shortened from 32 | 16 | `T8-T3`: a set released for its generation says it moved nothing | step 128 |
| m89 | seed 5658, shortened from 26 | 16 | `T6-T5`: a seed adopts above a stub's HLC | step 116 |
| m90 | seed 6062, as reduced | 10 | `T7-T5`: a fresh adoption takes no peer clock from its call | step 123 |
| m91 | seed 6527, as reduced | 8 | `G18`: a generation naming another root accepted | step 121 |

Each history was clean and compared to its end as things were, and each fault was found by the
history its line names, at the step in the table, by the script's single-fault form (baseline 117
histories in 372 s, 117 clean and compared to the end). Two facts were added for the histories
(what a transaction released, and the alerts that name a site). No floor, ceiling or planted test
was added, and no counter fell. The fuzzing suite passed 325 tests.

**The fuzzer's second part** (a second engineer on Opus, high; its runs, on Windows and possibly
under load, not repeated by the lead, who read the diff), on the fuzzer's branch with decision 85
and finding 157 merged in.

- The history built by hand, replayed whole with the fix: 11 steps, clean and compared to the end.
- Fixed history `f157`: the same history, reduced under its fault from 11 steps to 5 (a backup, an
  isolated restore that replaces the site's instance, 91 days, a reboot with the flag off, the
  enable stopped before the replay). Its fact at the enable: no alert, the last corroboration at
  the wall clock, the restore adopted, one current and one retired incarnation. A fact was added
  for it (how long before the wall clock the last corroboration was taken, since the existing one
  showed the time of day only and the two corroborations are 91 whole days apart).
- Seeded fault `T9-T5`: an enable that keeps its incarnation accepts nothing on its answer. Found
  by `f157` at step 9, at the site's alerts; the 117 fixed items that run before it were clean
  under the fault, so no older item finds it.
- Finding 157 rewrote the line that the older fault `T5-T5` changes, so its patch no longer
  applied. It was rewritten in the helper the fix drew out. It now reaches the enable as well as
  the exchange, since both call the helper; that is the same fault, because before finding 157 an
  enable that kept its incarnation accepted nothing and so left a time within the bound to the
  next write, as the fault's line says of an exchange. It is found as before, first by `n61`
  (step 74).
- The two first-part faults that patch the file the fix changed were run again: `I14-I6` found by
  `f155` (step 151) and `T7-T5` by `m90` (step 123). Baseline 118 histories in 358 s, 118 clean
  and compared to the end; "Every seeded fault was found within its budget". All 96 patches pass
  `git apply --check`.

- Two histories that hold agreement, from the probes above: `enable-set-back` and
  `completion-awaiting`, each clean and compared to its end, each with its fact the same on both
  sides. Neither could be shortened: the reducer keeps a removal only while a finding stands.

**Counts at `630ddad`** (round twenty's in brackets). 105 fixed histories (96), 96 fault patches
of which 94 are listed (89 and 87), 132 floors, 16 named ceilings and 79 planted tests
(unchanged), 331 tests in the fuzzing suite (313). No floor was lowered and no ceiling raised; no
counter fell in the first part, and the second did not compare the counters.

**The mutant**, the lead's runs at `630ddad` and `ab0feb8` in a scratch copy on the planted tests
alone: 23 of 79 fail, as at round twenty.

**After seed 6817.** The lead wrote this part, with no second reader: fixed history `f158`, the
five steps above, and seeded fault `I16-I5`, which merges the kept report as the row is applied.
The fault is found by `f158` at step 67, by what its line names; the 120 other items are clean
under it (baseline 121 histories in 398 s, all clean and compared to the end). Seed 6817 whole,
its 150 steps, is clean and compared to its end with the fix. The counts now: 106 fixed
histories, 97 patches of which 95 are listed, all applying, and 333 tests in the suite; floors,
ceilings and planted tests unchanged.

## The gate again

All five conditions at one commit, `ab0feb8`, nothing excused. The fix for finding 158 is in it; the
merge that brought that fix to `develop` changed no file further. The commits after it are this
record's and change documents only.

| Condition | Figure at `ab0feb8` |
|---|---|
| 1. Fixed seeds and histories within 300 s (target 270 s) | 210 s for the test run alone; the fixed set's 228 tests pass |
| 2. Floors and ceilings | met: the test of the 132 floors and 16 named ceilings is one of the fixed set's tests and counts over the same run |
| 3. The seeded faults | 95 of 95 listed, each found by what its entry names, on hosted runners in twelve shards (run 49727206638). Not run whole on Windows |
| 4. Planted tests and mutant | 79 of 79 pass; with the mutant 23 of the 79 fail |
| 5. The long run of 1800 s | 76 histories in 1,809 s; 76 clean, 76 compared to the end, from seed 1000 |

Rows 1 and 5 are the lead's runs on Windows, on a machine its owner had said could be used for
them, each under a hard time limit and with the build made beforehand.

The surveys, on hosted runners (Linux), 600 seeds a run:

| Run | Seeds | Clean | Compared to the end | Not clean |
|---|---|---|---|---|
| 49727206638 | 1360 to 1959 | 600 | 600 | none |
| 49727210489 | 1960 to 2559 | 600 | 600 | none |
| 49727214232 | 2560 to 3159 | 600 | 600 | none |
| 49727218497 | 3160 to 3759 | 600 | 600 | none |
| 49727221980 | 3760 to 4359 | 600 | 600 | none |
| 49727225569 | 4360 to 4959 | 600 | 600 | none |
| 49727229345 | 4960 to 5559 | 600 | 600 | none |
| 49727233138 | 5560 to 6159 | 600 | 600 | none |
| 49727236820 | 6160 to 6759 | 600 | 600 | none |
| 49727240525 | 6760 to 7359 | 600 | 600 | none |

All 6,000 had been drawn before this commit, so they say that what was found is settled and not
how often a new seed finds something; for that see "Closing the task".

The conditions were met once before in this round, at `630ddad`: the fixed set's 226 tests in
255 s, the long run 74 histories in 1,817 s, all clean and compared to the end, 94 of 94 faults
(run 49040649408), and 5,400 of 5,400 seeds drawn before. The fixed set's time has been 205 s at
`91b556d`, 255 s there and 210 s now, with more histories each time: the 255 s is not explained by
what was added and was not looked into.

## Closing the task

The owner decided on 2026-12-12 to close P0-17 after this round, and then to hold the close until
seed 6817 was settled. What closes it is the gate, met at one commit with every difference the fuzzer
has found ruled and settled. It does not say that no difference is left. Seeds never drawn before:

| Survey | Never drawn | Not clean |
|---|---|---|
| round nineteen | 600 | 1 |
| round twenty | 1,200 | 5 |
| this round, at `91b556d` | 1,200 | 6 |
| this round, at `630ddad` (6760 to 7359, run 49040671645) | 600 | 1 |
| together | 3,600 | 13, one in 277 |

So a new range of 600 can be expected to show about two more, in histories of some 150 steps that
mix restores, seeds, incarnations and lost sites far more densely than use would. No range was
drawn after 7359. From here fresh ranges run on hosted runners beside phase 1A, and what they find
is traced, ruled and fixed as any other defect, with a fixed history and a seeded fault.

## For the gate 0 report

Besides what the fuzzer's record and the twenty-first part list:

- A restore's stops at pruned history read a retired stream's reported head as it is, not bounded
  by the fence (finding 156 changed the alert only). At an enable and at the capture of a pending
  mark the stop can show a step early, with the same outcome. Untested for another site's retired
  incarnation at an adoption.
- Whether the answer to an enable's call corroborates an instance whose time does not await is not
  ruled; neither side records one there.
- An enable judges agreement on the call's own two clock readings; an exchange compares against
  the clock read inside its transaction.
- A completion's call that captures a pending mark accepts an awaiting time only where it adopts
  afresh; not ruled.
- M90's path that takes an acceptance back after a refused adoption has no test.
- The model gives two entries to a change that arrives in a pulled batch, waits and is released at
  the batch's end; not checked against the contract's "one entry".
- The product merges a loaded own-site adoption HLC at the load, the model at the adoption.
- The HLC of the register of served embedding spaces on a site's own row no longer raises the
  model's load; no sentence says whether it should.
- The rule for a site row already held computes a fence from the stored cursor in the middle of a
  batch; no way to reach a wrong fence by it was found (finding 158).
- The generator repeats step ids in some histories (seed 6527).
- The convergence point enables every running isolated instance, not only the newest of its site
  (seed 6062).
- The reductions of 5658, 6001, 5722 and 6341 stopped at the reducer's limit.

## Independence

The modeller read nothing of the product's code, of the fuzzer or of the engineer's traces: its
tests are built from the shapes as the lead described them. The product engineer read nothing of
the model or of the fuzzer. The fuzzer's engineers read both sides and changed neither. The lead
read both sides before ruling, and told each owner to change nothing and say why if its side's
reason was another one; neither did.

## Verification

Before each of the five code pull requests (126, 129 and 131 the product, 127 the model, 132 the
fuzzer), from a clean checkout of its branch: the locked restore, the build with warnings as
errors, the format check, the whole suite on SQLite, the specification and model tests against the
reference model, the guards, and the whole suite on PostgreSQL 19 in a throwaway container. At the
fuzzer's head `ab0feb8`: 2,731 passed on SQLite with 34 skipped by provider and none failed; 1,200
passed against the reference model; 2,765 ran on PostgreSQL with none failed, none pending and
none excused. The guard failed there once, while the fix for finding 158 was not yet on `develop`
and so counted as the branch's own; with pull request 131 merged it passes. The other figures are
in the pull requests. The three rules pull requests (125, 128 and 130) change documents only and
went through the checks of the repository.