# P0-17, twenty-first part: the fuzzer's twentieth round, five seeds of 1,200 never drawn

**State: merged (pull request 124).** The gate was met at `acfe58f` and the fuzzer merged (pull request 120). The same
hosted runs that gave the gate its surveys drew 1,200 seeds no run had drawn before, and five of
them were not clean. A fuzzer's engineer (Opus, high) traced and reduced each; the lead ruled.
Three are sentences of the rules that the model now follows (decision 83, pull request 121), one
is a defect of the product (finding 154, pull request 122) and one is an allowance the oracle
lacked (F-15).

## The survey

All at `acfe58f`, 600 seeds a run, on hosted runners:

| Run | Seeds | Clean | Compared to the end | Not clean |
|---|---|---|---|---|
| 48913174177 | 1360 to 1959 | 600 | 600 | none |
| 48913177195 | 1960 to 2559 | 600 | 600 | none |
| 48913180417 | 2560 to 3159 | 600 | 600 | none |
| 48913183260 | 3160 to 3759 | 600 | 600 | none |
| 48913185989 | 3760 to 4359 | 600 | 600 | none |
| 48913188579 | 4360 to 4959, never drawn | 598 | 598 | 4546, 4861 |
| 48913191366 | 4960 to 5559, never drawn | 597 | 598 | 5025, 5419, 5520 |

So every one of the 3,000 seeds drawn before is clean, and 1,195 of 1,200 new ones. Of seeds never
drawn the rate had fallen to one in 600 at round nineteen; here it is one in 240. A clean survey of
known seeds says the fixes hold. It does not say the next range is clean, and this round is the
measure of that.

The lead replayed the five on Windows at `acfe58f`: each gave the same first finding at the same
step and place.

## The five seeds

The engineer reduced each with the fuzzer's reducer and read both sides at the places the trace
named. The lead did not run the traces or the reductions again.

| Seed | First difference | Reduced to | Ruling |
|---|---|---|---|
| 4546 | step 96: the product adopts at a start of the service, the model stays as it was | 10 steps | for the product, with a sentence (T-5); M85 |
| 5419 | step 75: the model writes the event of a time accepted without a peer, the product accepts within the bound and writes none | 6 steps | for the product, with a sentence (T-5); M86 |
| 5520 | step 123: the model keeps an alert of pruned history that the product ends | 68 steps, the reducer stopped at its limit of 15 minutes | for the product, with a sentence (I-7); M87 |
| 4861 | step 126: the product reports a redacted message's history as lost before its bound | 13 steps | against the product, no sentence; finding 154 |
| 5025 | step 131: the invariant "buffered at rest" for an operation the build does not know, in product and model alike | 11 steps | the oracle; F-15 |

### Seed 4546: an adoption at a start (T-5, M85)

A restore's adoption is refused because the counter of its last HLC is exhausted and the wall clock
has not passed that millisecond. Two hours later the service restarts. The product attempts the
adoption again at the start, as its load did, and adopts. The model attempted it only at a
completion, and stayed loaded.

T-5 said the adoption "is attempted again at each completion" and named no start. The product's
reading is the better one: an instance that could adopt and does not, until an operator runs a
completion, is waiting for nothing. T-5 now says a start attempts it too, asks the peer where
there is one, makes every check an adoption makes, and leaves the instance as it was where it is
refused again; and that an instance refused by the pruned-history check is not attempted again
(I-9).

The engineer had not checked whether the product's start makes the pruned-history check. The lead
read it: the start calls the same adoption the load calls, and that one returns at once for an
instance already stopped at pruned history.

M85: the model's start attempts the adoption of a loaded instance refused as a write is or as
uncorroborated, and does not attempt one refused by the pruned-history check. A start does the
adoption only; the replay and the opening follow at a completion.

### Seed 5419: a time within the bound at the first write (T-5, M86)

A restore in maintenance, with no peer and the flag off, reboots with its wall clock far ahead: an
acceptance without a peer is owed at its first write (decision 69). Before that write the clock is
set back to within the skew bound of the site's last HLC. The product then accepts the time as any
time within the bound is accepted, and writes no event. The model looked at the flag alone and
wrote the event.

Decision 66 already says the write "is judged as any write is, on what it finds then". T-5 now
says so of both ways a time is accepted without an event, the flag and the bound.

M86: the model's first write accepts an owed time within the bound with no event. The modeller
read "the last HLC" as the last HLC the site stamped itself; the rule does not say which where a
received change has raised it, and that goes to the gate 0 report.

### Seed 5520: need judged when asked (I-7, M87)

A site's alert of pruned history is raised from a report of its peer's current instance. An old
instance of the peer, retired and still reachable, then serves everything the site lacked. Its
answer is credited to nobody, so the report the site keeps is unchanged. The product judges need
against what it holds when it is asked, and ends the alert. The model had judged it when the
report arrived, and kept it.

I-7 now says what a site needs is judged against what it holds when it is asked: once it has
received those changes, from whichever instance and whether or not the answer is credited, it
needs them no longer and the alert ends.

M87: the model judges the alert against what the site holds when it is asked. The record is still
written only from a credited report.

### Seed 4861: the bound of a redaction (finding 154)

D-10 runs a redacted message's bound "from when the message was applied". A message that waited in
the buffer for skew and was then applied redacted was measured by the product from when its change
was received, so the wait counted as time held and the report came early. The model measured from
the application. The rule is plain and needed no sentence.

The product engineer (Opus, extra high) confirmed it and found a neighbour with the same cause: a
seeded site that later stored the creation of a message its seed carried redacted measured from
that storing, not from the import. The product now writes a receipt when it applies a message
redacted, and the report reads that receipt alone. No schema change. Four test cases, each failing
before.

Not covered: a message that waited for a missing dependency and was then applied redacted; a
replay that redacts a row held whole after a wait. A message redacted by an earlier build has no
receipt and would never be reported; nothing is deployed, and it goes to the gate 0 report.

### Seed 5025: the oracle (F-15)

An instance restored isolated holds a purge its build does not know. Its adoption is refused
because the logical counter cannot stamp, and the convergence point leaves its wall clock behind
the forged millisecond, so the refusal stands. It takes part in no exchange and can release
nothing (I-9, T-5). Product and model agree on everything compared; the oracle's invariant that
nothing is buffered as unknown at rest fired. The check of a restore left replaying already
excused this instance (decision 61); the buffer's branch had no counterpart.

Ruling F-15: the branch for an unknown operation leaves out an instance that has adopted nothing,
whose adoption was last refused for the counter, with no step since that has moved its wall clock.
It keys on that refusal and not on "not adopted" in general, and the convergence point is not
changed to move the clock instead. Each use is counted, with a ceiling of 1, which the fixed
history gives.

A second fuzzer's engineer (Opus, high) built it, with three planted tests on the seed's
reduction: the shape is clean and counted; with the instance shown as adopted its buffer is
reported; with its adoption refused as uncorroborated instead, its buffer is reported. In scratch
builds: with F-15 off all three fail; keyed on "not adopted" alone the third fails; keyed on the
refusal alone all three pass, because any report that adopts clears the record of the refusal, so
the two conditions cannot be told apart by a test. The ruling's words are kept.

### The oracle's record of adoption

The first part noted that the oracle recorded an adoption only from a restore's report, and a
start reports nothing. An instance adopted at a start, which decision 83 makes agreed behaviour,
stayed recorded as not adopted. What that did, as the engineer read it:

- The comparison of such an instance was blind for good: only its restore step, its current
  incarnation and its alert of pruned history were compared.
- The convergence point skipped its clock and did not complete it as an adopted instance. One
  refused as uncorroborated and then adopted at a start would have been reported as a restore
  left replaying. No history has reached that case.
- Two of the executor's guards were narrower than defined, alike in both worlds.

The record now sees it: after every start, restart or reboot, a running instance recorded as not
adopted that shows a current incarnation is recorded as adopted. Each is counted, with a floor of
1. A planted test on seed 4546's reduction fails with the record as it was.

Seed 4546 is clean with the record changed as it was before, so the blindness hid no difference
in it; what it may have hidden in other seeds is what the surveys at the new head measure.

## The model's tests

Seven: two for M85 and its control (an instance refused by the pruned-history check is not
attempted), one for M86 and its control (the clock still ahead writes the event first), one for
M87 and its control (the alert stands while the site still lacks some of it). The four that are
not controls fail against the model as it was; the controls pass both ways.

Not tested, and why: in the harness a starting instance cannot reach its peer, since an instance
is marked as running only once its start has returned. So "asks its peer" at a start, and the
pruned-history check made at a start with a peer's answer, are coded in the model and not
exercised. A seed refused and then adopted at a start, and an isolated restore adopted at a start
and then completed, are coded and untested.

## With the fixes

**Before the oracle's changes.** At develop with finding 154, combined with the model's branch in a
scratch commit, the lead replayed whole on Windows: 4546, 4861, 5419, 5520 and 1900 (the seed
behind M73, which M87 touches) clean and compared to the end; 5025 still stopped at step 131.
Seed 4861 was also clean with the product's fix alone.

**At the fuzzer's head `4930e95`**, the engineer's runs, each seed whole and alone: 4546, 4861,
5025, 5419, 5520, 1900, 2556, 3439 and 4296 clean and compared to the end.

**Fixed histories**, one a seed, each clean at the head:

| History | Seed | Steps | Fails under its fault at |
|---|---|---|---|
| `m85` | 4546 | 10 | step 96, the comparison of replication |
| `f154` | 4861 | 13 | step 126, the report's alerts |
| `f15-unknown-held` | 5025 | 11 | no fault: the oracle's own, held by the planted tests; it failed at step 131 before F-15 |
| `m86` | 5419 | 6 | step 167, the outcome of a delivery |
| `m87` | 5520 | 13 | step 123, the report's alerts |

`m87` is the reduction of 68 steps cut to 59 and reduced again under its fault to 13.

**Seeded faults**, four, by the convention of part fifteen: a product item's fault puts the fix
back, a model item's fault makes the product do what the model did before its fix.

| Fault | Item | Found | By what its entry names | First found by |
|---|---|---|---|---|
| D13-D10 | finding 154 | yes | yes | `f154` |
| T4-T5 | M85 | yes | yes | `m85` |
| T5-T5 | M86 | yes | yes | `n61`, an earlier history |
| I13-I7 | M87 | yes | yes | core seed 110 |

T5-T5 and I13-I7 are each the nearest the product comes to what the model did, and do a little
more, so an earlier item finds them first; each entry names that item and its own history. The
product keeps no record that an acceptance is owed, so T5-T5 also fires at a site with a peer. A
first form of T5-T5 was not found and was replaced.

**Counts now.** 96 fixed histories (91), 89 fault patches of which 87 are listed (85 and 83), 132
floors (130), 16 named ceilings (15), 79 planted tests (75), 313 tests in the fuzzing suite (299).
No floor was lowered and no ceiling raised. Two paths are not counted because the contract shows
neither: an owed time accepted within the bound, and a redaction measured after a wait; `m86` and
`f154` assert them by their facts.

**The mutant**, the engineer's run on the planted tests alone: 23 of 79 fail. The new test of an
adoption at a start is among them; the three of F-15 pass under it, since an invariant does not go
through the comparison the mutant removes. The lead did not run it again.

## The gate again

All five conditions at one commit, `91b556d`, nothing excused. That commit is the fuzzer's head with
develop merged in; its code is that of `4930e95`, where the engineer's runs were made (the commits
between change the write-up only).

| Condition | Figure at `91b556d` |
|---|---|
| 1. Fixed seeds and histories within 300 s (target 270 s) | 205 s for the test run alone; the fixed set's 208 tests pass |
| 2. Floors and ceilings | met: the test of the 132 floors and 16 named ceilings is one of the fixed set's tests and counts over the same run |
| 3. The seeded faults | 87 of 87 listed, each found by what its entry names, on hosted runners in twelve shards (run 48956045130); each shard's baseline finds nothing in 111 histories. Not run whole on Windows |
| 4. Planted tests and mutant | 79 of 79 pass; with the mutant 23 of the 79 fail (the engineer's run at `4930e95`) |
| 5. The long run of 1800 s | 75 histories in 1,823 s from seed 1000; 75 clean, 75 compared to the end |

Rows 1 and 5 are the lead's runs on Windows, on a machine its owner had said was quiet, each under
a hard time limit and with the build made beforehand.

The surveys, on hosted runners (Linux), 600 seeds a run:

| Run | Seeds | Clean | Compared to the end | Not clean |
|---|---|---|---|---|
| 48956045130 | 1360 to 1959 | 600 | 600 | none |
| 48956047222 | 1960 to 2559 | 600 | 600 | none |
| 48956049444 | 2560 to 3159 | 600 | 600 | none |
| 48956051725 | 3160 to 3759 | 600 | 600 | none |
| 48956053675 | 3760 to 4359 | 600 | 600 | none |
| 48956055856 | 4360 to 4959 | 600 | 600 | none |
| 48956058114 | 4960 to 5559 | 600 | 600 | none |
| 48956060205 | 5560 to 6159, never drawn | 596 | 596 | 5658, 5722, 6001, 6062 |
| 48956062512 | 6160 to 6759, never drawn | 598 | 598 | 6341, 6527 |

So every one of the 4,200 seeds drawn before is clean and compared to the end, this round's five
among them, and 1,194 of 1,200 new ones.

## Open after this round

Six seeds never drawn before are not clean at `91b556d`. None is traced or ruled; what follows is
each one's first finding as the hosted survey printed it, and round twenty-one begins with them.

| Seed | Step | First finding |
|---|---|---|
| 5658 | 116 | the outcome differs at the action; with it the audit events, the report's alerts and the incarnations |
| 5722 | 128 | the outcome differs at what was released |
| 6001 | 151 | the outcome differs at the action; with it the audit events, the report's alerts and the incarnations |
| 6062 | 123 | the outcome of a delivery differs; with it the audit events, the report's lag and the cursors. The pairing of the logs has one conflict |
| 6341 | 148 | the report's alerts differ |
| 6527 | 121 | the outcome differs at its changes; with it the projection of sources and the last HLC |

Seeds 5658 and 6001 show the same places and may be one cause; that is a guess until traced.

Of seeds never drawn before, one in 600 was not clean at round nineteen, five in 1,200 at round
twenty and six in 1,200 now. The rate is not falling, and each round costs about a day. A clean
survey of known seeds says the fixes hold; it has never said the next range is clean. When to stop
drawing new ranges is a question for the gate 0 report, and the figures above are what it has to
go on.

For the gate 0 report, besides what the fuzzer's record lists:

- In the test harness an instance that starts cannot reach its peer, so decision 83's "asks its
  peer" and the pruned-history check at a start are not exercised by a history. The lead read the
  product's code for both: a start calls the adoption the load calls, and the adoption returns at
  once for an instance that needs pruned history.
- "The last HLC" for a clock within the bound is read by the modeller as the last HLC the site
  stamped itself.
- Finding 154 leaves untested a message that waited for a missing dependency and then applied
  redacted, a replay that redacts a row held whole after a wait, and the seed-import branch by a
  fixed history. A message redacted by an earlier build would have no receipt; no deployed data
  exists.
- T5-T5 and I13-I7 are found first by other items than their own histories.
- The mutant check is the engineer's run; the whole of the seeded faults has run on Linux only.

## Independence

The modeller read nothing of the product's code, of the fuzzer or of the engineer's traces: its
tests are built from the shapes as the lead described them. The product engineer read nothing of
the model or of the fuzzer. The fuzzer's engineer read both sides and changed neither. The lead
read both sides before ruling, and told each owner to change nothing and say why if its side's
reason was another one; neither did.

## Verification

Before each of the three pull requests (122 the product, 123 the model, 124 the fuzzer), from a
clean checkout of its branch: the locked restore, the build with warnings as errors, the format
check, the whole suite on SQLite, the specification and model tests against the reference model,
the guards, and the whole suite on PostgreSQL 19 in a throwaway container. At the fuzzer's head
`91b556d`: 2,672 passed on SQLite with 34 skipped by provider and none failed; 1,183 passed against
the reference model; 2,706 ran on PostgreSQL with none failed, none pending and none excused. The
other figures are in the pull requests.
