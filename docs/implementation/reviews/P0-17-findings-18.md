# P0-17, nineteenth part: the fuzzer's eighteenth round, from its first long run

**State: merged (pull request 117).** The longest round: it began with the gate's first long run and
ends with 2,400 histories drawn on hosted runners, every one clean. Between them are twelve
decisions (70 to 81), the model's items M36 to M83, seven corrections of the product (findings 147
to 153, in four pull requests of their own) and the fuzzer's rulings F7 and F-1 to F-14.

The second adversarial review of the fuzzer's own changes was answered (rulings V1 to V8; its
record goes with the fuzzer's own pull request), and the two timed runs of the gate were made for
the first time. The fixed seeds and histories passed in 263 s against 300 s. The long run, asked
for 1800 s, stopped at 67 s on its second seed. Everything in this round comes from that run and
from what was built while its findings were followed: histories three to four times a survey's
length, and then shapes built by hand where the drawn histories are thin.

The lead ruled from the traces after reading both sides; the sentences are decisions 70 to 81.
The modeller (Opus, medium, then fresh ones at high) changed the model, and a product engineer
(Opus, xhigh) the product. The record follows the order of the work: the long run and the product's
own tests first (decisions 70 to 74, in which the product did not change), then each survey of
seeds no run had drawn and what it found.

The round has a second half that no history began. Twice in it a test of the product's own,
counted since the first part of P0-17 among those that "fail by design" against the reference
model, stopped failing when the model was corrected for another reason. Nothing recorded why each
of the rest failed. A reviewer who had written neither side (Opus, high) classified them, and
eleven held a defect of the model.

## The model was wrong, found from histories: five

| Found | Rule | What changed in the model |
|---|---|---|
| long run, seed 1001: a generation published with no chunks for a revision already superseded, then 91 days, then a collection | G-6, decision 70 | The collection took every inactive generation past the minimum age, an empty one included, and named it as collected. A generation whose output is empty is never collected. The product has done so since P0-15, pinned by a test of its own that the model had never run; that test now passes against the model, so the product tests that fail by design under the reference provider are 34, not 35. |
| the modeller, going through every place its model decides what a site holds of a chunk set | G-6, decision 71 | A seeded site held the empty set of a lexically active generation only. It holds the empty set of every generation its seed gives it whose output is empty. The lead read the product's seed import, which did. |
| survey seeds e139 and n73, met while ruling F7 was tried; reduced to nine steps | I-6, K-4, decision 72 | A completion took a pending mark from heads kept from an exchange, whether or not its own call was answered; where an older instance of the peer had answered the exchange, those heads were the backup's. In one shape the model opened a restore without changes an instance in reach held. A pending mark is taken only from the answer to a completion's call. |
| a shape built for it: a pending restore whose completion finds a newer incarnation of its own site at the peer | I-6, under the text | The model took the mark from the answer and did nothing else. It adopts afresh above the incarnation the peer holds, as it does when replication is enabled after an isolated restore. A restore that a pull has already told is retired stays retired (I-8); both sides did that, and decision 72 says so. The product's own test of the sentence was one of those counted as failing by design. |
| the same | the contract, decision 72 | The model's host asked, at a completion, the instance the restore was first pointed at, for good. Its link follows the instance of the peer site that last answered a pull, as a service's configured peer reaches whoever answers there now. The contract says so in one sentence at `CompleteRestore`. |

## The model was wrong, found by running the product's tests against it: eleven

The 33 failing results were 19 tests. The reviewer put each in one class with its evidence; the
lead read the rule text behind each and ruled; the modeller found each cause in its own code
before changing anything, and in every case it was the cause the ruling named.

| Test of the product | Rule | What changed in the model |
|---|---|---|
| an expunge, or a request for a principal's conversations, with a blank reason | X-7, decision 73 | It was committed. A reason that is empty or blank is none: refused as invalid, nothing kept. |
| an isolated restore whose rows hold its peer deregistered, then enabled | K-4, decision 48 | It went on waiting for a peer. It restores as a site with no peer does, and opens. |
| a pending mark taken when the peer cannot serve the site | I-7 | The completion took the mark without the pruned-history check. The check is made wherever a mark is taken. |
| a change waiting past the bound for an entity whose purge is deferred for skew | D-10, decision 73 | It got a report of its own, as beside a purge buffered as unknown. It joins that purge's report of skew and no other is made. |
| a message held for skew, its source expunged, released by the override after an upgrade | D-9 | The override judged it under the build it arrived with. It judges under the build the site now runs. |
| an embedding set arriving for a source orphaned since (two tests) | G-5 | Step 4 of D-4 did not treat an orphan as embeddable in no space. The set is discarded there. |
| a generation's chunks stored again after their collection | G-6 | The minimum age began again when the chunks were stored again. It runs from when the generation last was active. |
| a waiting set an older build reads as unknown | D-5, D-9 | It went on showing as waiting for its generation, and the watermark fell at the change of build, not at the exchange. |
| a deleted page's chunk text, searched for | the contract | The search for a marker never looked in chunk rows, nor in a seed export's chunk sets. |
| a seeded site not yet told what it serves, after ninety days (finding 114) | G-6, decisions 44, 53 and 73 | No space counted for keeping there, so the chunks under the vectors its seed carried were collected. Every space counts for keeping at such a site. |
| a conversations purge's removal declarations | the contract, decision 73 | The model named its handlers its own way and declared too few tables. A handler is named by its change type's text. |

## Ruled where no sentence fixed it: decision 73

- **A request whose period ends before it begins** is refused as invalid. The product did; the
  model committed it and matched nothing.
- **A conversation created at the issuing site between a request's purges** is purged with the
  rest: the request looks again after each purge. X-8 had said it "is flagged and not missed";
  the product's is the stronger reading and the text now says it. The flag is for what the request
  still did not find.
- **An instance that has adopted no incarnation shows none as its current one** (three tests).
  The contract had listed it among what is not defined while defining it elsewhere as the
  incarnation the instance writes under.

## What the fuzzer made of them: a shape for each, and two more differences (decision 74)

The fuzzer's engineer built a history for each of the eleven and ran it against the corrected model
and against the model as it had been. Every one is clean now. The old model was reported in every
one the oracle can reach: the reversed period, the request that looks again (in two race seeds of
five; in the other three the search of the model's race schedules found one that gave the same
outcome), the deregistered peer, the pruned-history check, the skew-deferred purge, the override,
the orphaned source, the minimum age, the unknown set, and the site not yet told what it serves.
It cannot reach four: a blank reason (the step carries none), an instance that has adopted nothing
(left out of the comparison, excuse E11), handler names, and the search for a marker, which the
oracle never makes.

Three neighbours the modeller had named and not changed were built too, and two differed:

| Shape | Rule | What changed in the model |
|---|---|---|
| an expunge that names no entity | X-7, decision 74 | It was committed, with an audit event of an expunge that purged nothing. It is refused as invalid and keeps nothing. |
| a message waiting for its conversation's creation, the site's build lowered to one that cannot read messages, the message's source expunged there | D-9, decision 74 | The waiting change was stored redacted at once, and applied under the build it had last been judged under where the creation then arrived. What a site does to a waiting change follows the build it runs now: it stays whole and waits as unknown. |
| forged copies at other coordinates of two neighbouring changes of one stream, the later first | the contract | Both forgeries were given the same coordinates and the second was rejected. Every forgery an instance is ever given has coordinates of its own, across a backup and restore too. |

The third neighbour, a seed export searched for a marker in its chunk sets, agreed.

The model's correction of the second took three turns, each checked by the lead with the fuzzer's
replay before the fuzzer was given it. The first showed the waiting change as unknown as soon as
the build was lowered, where the product shows it as waiting for its dependency until something
judges it; decision 74 gained the sentence that a change of build judges nothing by itself. The
second held the change whole against an expunge issued after the build was raised again; X-7 as
it stands settles that. As it is now: a purge acts on a waiting change in its own transaction,
under the build the site runs then; one that passed while the build could not read the change is
made up for only when the change is next judged. Seventeen histories compare clean to the end.
Left as it is and asked of the fuzzer: a waiting change whose dependency a local write supplies.

## The long weights again: three seeds, and decision 75

With the weights of the long run, seeds 1000 to 1059, 57 of 60 compared clean to the end. The three
that did not, and the shapes built beside them:

| What differed | Ruled for | Under | Model item |
|---|---|---|---|
| Seed 1049: a second copy of an update to a project's model policy; product `Replayed`, model `Superseded` | product | R-1 and D-7 as they stand | M57: the list of rows whose fields hold an HLC lacked a project's model policy, a profile's access entry and a setting |
| A shape from that reduction: a site receives an update of a row it lacks, then creates the row itself; the product leaves the update waiting until the next exchange, the model released it at the site's own write | product | D-5, a new sentence | M58 |
| Seed 1052: a forged change with a later sequence and an earlier time than a change of its stream held for skew; the product judged it on its own time, the model held it for skew | product | T-4, a new sentence | M59 |
| Seed 1031: a stub beside two purges deferred for skew, of two origins; the product lists it in one report of skew, the model in both | product | D-10, new sentences | M62 |
| The lead's variant of 1031's shortest form: the revision's purge applied, the page's waiting; the model lists a stub the purge set accounts for | product | D-10 as it stands | M61 |
| The modeller's own neighbour, built by the fuzzer's engineer: an update released from the buffer, older than the row the site created; product `Superseded`, model `Applied` where the update's site has the lower identifier | product | D-7 as it stands | M60 |

Seed 1031 took two passes. The first write-up said the change "waited at B"; it never entered a
buffer. It is a stub that an instance running beside a restore of its own site holds, and the two
sides part on which report of skew it joins after the bound: the product, the report of the first
waiting purge in the buffer's order; the model, the report of every origin whose deferred purge
names an entity of its scope. Twelve steps reproduce it. With the site identifiers the other way
round the product's choice moves; the order of receipt changes nothing.

After M57 to M59: 59 of 60 clean and compared to the end (1669 s, under load); only 1031 differs.

The fixture now runs its seeds and histories in two lanes. Three one-lane runs and four two-lane
runs gave the same 4902 lines of verdicts, counts, races, facts and counters. One lane 270 s, two
lanes 159 s, back to back on a machine otherwise idle as far as the engineer could see; the timed
run of the gate is still to be made.

Three of decision 75's sentences in D-10 (purges of both kinds beside a stub, a message held
redacted, a waiting change beside two purges) were first read from the product's code. Before the
decision was merged the fuzzer's engineer built a history for each, in both orders of site
identifier: in all eight runs the product did what the sentence says. The trace does not print
whether a message is held redacted, so that one case rests on the alerts and the rows.

M60 to M62 followed, and then M63, which no run had met: the modeller, asked to look for the
neighbours of M60, found that the model threw where an update of a directory principal was joined
before the principal's creation. Its sweep of every other kind of row found none that throws; a
local credential, a profile's access row and a setting come out `Superseded`, as M60 ruled for a
project's policy. The fuzzer's engineer then built the shape against the product for a principal
and for those three kinds, in both orders of HLC and of site identifier: the product gave one table
for all four, the model as corrected gives the same, and all sixteen runs compare to their end. One
path is left in the model as it was, outside what any origin writes: a forged second write of a
creation that is not a history row, arriving before a forgery of the same creation under other
coordinates, would throw for a project, a page, a document or a model profile.

At the head with M57 to M63 merged: seeds 1000 to 1059, 60 of 60 clean and compared to the end
(1498 s, under load). Fixed histories 63; seeded faults 59 patches, 57 run, each found by what its
line names (7993 s for the whole script). The fuzzing suite 187 of 187.

## Seeds no run had drawn: 1060 to 1179, and decision 76

Seeds 1060 to 1119 with the long weights: 55 of 60 clean, 57 compared to the end. (Part six's report
said "57 of 60 clean", and decision 76's row repeated it; the survey's own file says 55. Seeds 1073
and 1085 failed alike in both worlds and were not named. Decision 77 corrected the row.) Seeds
1060 to 1179 after decision 76's fixes: 116 of 120 clean, 118 compared to the end.

| Seed | What differed | Ruled for | Under | Item |
|---|---|---|---|---|
| 1091 | A message written in one conversation as a reply to a message of another: the product refuses it as invalid, the model commits it | product | D-1, a new sentence | M65 |
| 1097 | A build of another rule version and back, ten seconds apart, then a backup and a restore: the product's restored instance has run ten seconds longer | product | K-2 as it stands, with a clause that names the re-projection | M64 |
| 1089 | A pull raced against an expunge at the responder: outcomes, cursors and rows agree, and the puller's record of the responder's reported head differs by one | neither | X-7 allows both | the fuzzer now looks for another schedule of the model where the state after a race differs; the fifth tried gave the product's record |
| 1148 | A retired instance holds a page's creation and first revision waiting in its buffer; the page's purge applies and releases both as no-ops; the model records a removal of the revision's row, the product none | product | X-5, X-6 and the contract as they stand | M66 |
| 1161, 1199 | The same removals in both worlds; two chunks that read alike come in the opposite order, and the names given to unpaired identifiers follow | neither | the record is already compared without order; the order among items that read alike fell to each world's own identifier | the fuzzer: names that do not depend on either world's identifiers (the first ruling, that the record was compared by place, was wrong and is withdrawn) |
| 1073 | Both worlds alike: a wall clock that jumped 90 s is the earliest at the convergence point, the override of skew is refused read-only, and the site comparison and the invariant at rest fire | neither | T-5, T-6 as they stand | the convergence point puts a jumped clock right |
| 1085 | Both worlds alike: a rejoining restore left replaying beside a peer restored isolated, which cannot be enabled while the first is in maintenance | neither | finding 63 of round three, the backup document's known limit | the fuzzer: the invariant excuses the shape, no wider; the executor's skip missed a restore stopped before its replay and started at the convergence point |

The modeller's survey of what the model commits without storing the running-time counter, against
K-2's "every transaction the site commits", left two places where the model's reading and the
rule's words part and no run shows a difference: a start of the service (the counter equals what the
stop stored), and a restore's or a seed's refusal steps. To the gate 0 report.

## Part eight: seeds 1180 to 1239, and decision 77

At the fuzzer's head of part eight (code 9e228e2, with M66 merged), from the surveys' own summary
lines: seeds 1060 to 1179, 118 of 120 clean and 119 compared to the end (2789 s; not clean: 1161,
which differs, and 1085, which fails alike in both worlds). Seeds 1180 to 1239, drawn for the first
time: 55 of 60 clean, 55 compared to the end (1577 s; not clean: 1198, 1199, 1213, 1216, 1233).
Seeded faults at that head: the baseline clean, all 59 found by what each names (8872 s). The
mutant fails 13 of 25 planted tests. Timings under load.

| Seed | What differed | Ruled for | Under | Item |
|---|---|---|---|---|
| 1216 | A site whose profile for a space is retired publishes vectors there while its peer runs another profile of the space: the product refuses, the model commits | product | G-5, with the eligibility of the profile a site runs now in the sentence (decision 77) | M67 |
| 1198 | Replication enabled at a restore the pruned-history check had stopped: both refuse and change nothing; the product's report says replaying, the model's pruned history | model | the contract's report of where a restore stands; the backup document now says it (decision 77) | finding 147, the product |
| 1213 | A forged second write of a message held redacted, rejected in both worlds: held whole in the product, redacted in the model | neither | the two adapters forge unlike payloads for a second write, and each world's word is right for its own | the fuzzer leaves the held form of a forged second write out of the comparison |
| 1233 | A pull that fences an instance raced against an expunge: the product stops at the audit event with every purge kept; 24 schedules of the model gave every other stopping place | neither, if a run bears it out | X-7 allows it, and the model's code has that stopping place | the fuzzer's search covers the model's orders instead of drawing 24 at random |
| 1199 | as 1161 | | | |

For the gate 0 report from these: the two adapters forge unlike payloads for a second write, so the
product's handling of one that carries a message's own content and sources is not exercised; the
product decides a stored change's form from the change's own payload and the model from the message
it holds, which differ only for a change no correct stream carries; finding 63's limit, now reached
by a second path.

Rules pull request 106 (decision 77) merged on 2026-12-10.

Part nine, as far as the pause of 2026-12-10 (fuzzer head ae0c260; timings under load):

- 1161, 1199: items of an unordered list that read alike are no longer ordered by raw identifiers;
  the lines are sorted and named again until nothing moves. Planted tests each way.
- 1216 after M67: the whole seed met the naming again at step 209, three derived-row chunks with one
  removed again under a purge. The engineer's log of removals shows both worlds remove the same
  chunk. Items alike are now ordered first by where else their unpaired identifiers appear (7aa72b9).
- 1085: excused only under the ruling's three conditions, counted under a key of its own. The
  executor's check passed because the isolated restore was stopped when the rejoining one was made.
- 1213: the held form of a forged second write prints as one word in both worlds; the rest of the
  line is compared.
- 1233: under the order `S S S S F F F S F` the model gives the product's outcome (three changes, the
  refusal, no audit event), so the search was what failed. It now tries every distinct order where
  there are at most 252, else 24 distinct ones. The reduced history settles at the 28th order.
- Replays at that head: 1161, 1199, 1085, 1213, 1233 and 1216, each reduced and whole, clean and
  compared to the end.
- M67: fixed history `m67`, seeded fault `G9-G5-a-publication-by-a-retired-profile-accepted`.
- Finding 147: the lead's scratch merge has seed 1198 clean, reduced and whole, and the product's new
  test passes against the model in its four states.

Part nine finished at `7d4d717` (code as at `5ef94d0`):

- Finding 147: pull request 107, merged. Fixed history `f147` (seed 1198 reduced to 6 steps), seeded
  fault `I5-I7`, which puts the report back and is found by `f147` at step 94.
- Seeds 1060 to 1239 again, three shards of 60: 180 histories, 180 clean, 180 compared to the end.
  The seven seeds part eight left open there are clean.
- Seeds 1240 to 1359, first drawn, three shards of 40: 120 histories, 116 clean, 119 compared to the
  end. Not clean: 1248 (stopped comparing at step 118), 1300, 1345 and 1347. Each showed the same
  first finding again when replayed alone.
- The fixture in two lanes: every one of the 80 earlier items identical; `m67` and `f147` new;
  174.6 s under load, which judges nothing.
- The 25 seeded faults the part's changes touch: all found by what each names. The mutant fails 17
  of 34 planted tests. Fuzzing suite 214 of 214, core tests 182 of 182, build without warnings.
- Counts read from the files: 13 core seeds, 2 extended, 69 fixed histories, 63 patches, 61 faults.

## Wide runs on hosted runners (pull requests 108 and 109)

Surveys and the seeded faults can now be split over hosted Linux runners by a workflow started by
hand. Its first run, at `5ef94d0`:

- Seeds 1360 to 1959, 20 shards of 30: 600 histories, 588 clean, 590 compared to the end. Not
  clean: 1418, 1466, 1519, 1530, 1543, 1637, 1686, 1801, 1876, 1890, 1900, 1940.
- All 61 seeded faults, 12 shards: every shard's baseline 84 histories clean, every fault found by
  what its line names.
- These ran on Linux; everything before ran on Windows. Each of the twelve is replayed on Windows
  before it is ruled on.

So of 720 seeds no run had drawn, 16 are not clean: about one in 45. The long run draws about 70.

## Part ten: the sixteen seeds, and decision 78

The four seeds of 1240 to 1359 were ruled first: three to the fuzzer and
one to the model.

- **F-1 (seed 1300).** An instance that has adopted no incarnation, and whose acceptance of skew the
  convergence point saw refused as not adopted, is excused for what it holds for skew at rest.
- **F-2 (seed 1345).** The convergence point replays a restore from the newest answering instance
  that holds what its mark needs; one function now answers "holds what the mark needs" in both
  places that ask.
- **F-3 (seed 1347).** An older instance is left out of the comparison of sites while no instance
  of the other site answers.
- Each has planted tests both ways (7 new, 221 in the suite), its own coverage key with a ceiling
  of 0, and the two-lane fixture unchanged line for line (5,787 lines). Commits `ae1d7aa`,
  `86539f2`, `549555a`, `d913b4a`, `337cec6`.

The twelve seeds of the hosted run were replayed on Windows first: each gives the same step count
and the same first finding at the same step as on Linux (1801 differs only in the build paths of a
stack trace). Reduced and traced, they are ten causes:

| Cause | Seeds | What differs | Owner | Item |
|---|---|---|---|---|
| A | 1418, 1519, 1940 | a page created under a parent the site holds in another project: the product refuses, the model commits it displaced | model | M71, decision 78 (D-1) |
| B | 1466 | a P-8 tie on configuration identifiers carried into what collection takes | fuzzer | F-4 |
| C | 1637 | a project's delete ends semantic activity; the product's age for collection starts late | product | finding 148 |
| D | 1530 | the grace period counted from first held (product) or from last lacking (model) | model | M69, decision 78 (G-7) |
| E | 1801 | an attachment expunged again where only its purge row is held: the product refuses, the model throws | model | M70, decision 78 (X-6, X-7) |
| F | 1876 | the oracle's age check took the delete stored last, not the latest delete record | fuzzer | F-5 |
| G | 1543 | retention purged three pages in two orders | model | M72, decision 78 (X-3) |
| H | 1686 | a restore with a pending mark and a peer that has pruned: the product goes on replaying | product | finding 149 |
| I | 1890 | an enable refused as invalid had first asked the peer and recorded a deregistration | product | finding 150 |
| J | 1900 | an answer not credited to the peer's current incarnation cleared the model's record of what the peer had pruned | model | M73 |

Seed 1248 (M68, decision 78, G-7): an entry leaves the reconciler's queue at the site's own
publication and at the purge of its source.

Decision 78 is pull request 110. Three causes needed no sentence (C, H, I): the rule or the
contract already said which side was right.

What E11 hides was looked at for seed 1300: at an instance with no incarnation it leaves the
high-water mark (pending against captured) and the read-only reason uncompared. In the runs probed
no such instance was later compared in full. A coverage key now counts it: 1 over the fixed set,
0 over seeds 1240 to 1299.

**The fixes.**

- The model, M68 to M73 (`bd85a9b` to `f7c25b3`): seventeen tests for decision 78 and one for M73
  in `Model/`; nine of the seventeen failed before. The reference run keeps exactly the eleven
  recorded failures.
- The product, findings 148 to 150 (pull request 111): the notes of activity that start a source's
  age now take in a project's delete and restore, a document's delete, the model policy and a
  purged project (148); a restore with a pending mark stops at pruned history as one below its mark
  does (149); an enable that will be refused reads the instance's state first and asks the peer
  nothing (150). Thirteen new cases. Verified from clean at `08e4e3a`: SQLite 2,184 passed, 34
  skipped by provider, 0 failed; the specification and model tests against the reference model
  1,020 passed; PostgreSQL 19.0 2,218 ran, 0 failed, 0 pending, 0 excused.
- The fuzzer, F-4 and F-5 (`5621d57`, `ea4de37`): at a source tied under P-8 the report of a
  collection and `Derived` leave out what collection did to the tied generations; the oracle's age
  check takes the latest delete record. Five planted tests (226 in the suite).

## After decision 78: the second hosted survey, part twelve, and decision 79

A second hosted survey, seeds 1960 to 2559 at `69ecea0` (before the fixes): 600 histories, 589
clean, 591 compared to the end. Not clean: 1960, 1970, 1973, 2064, 2076, 2220, 2268, 2269, 2466,
2490, 2513. All 61 seeded faults found.

Both ranges again at `0e775ff`, with the fixes of decision 78 combined:

- 1360 to 1959: 600 histories, 596 clean, 596 compared to the end. Not clean: 1466, 1530, 1890,
  1900. All 61 seeded faults found.
- 1960 to 2559: 600 histories, 594 clean, 596 compared to the end. Not clean: 1970, 1973, 2076,
  2268, 2466, 2490.

So 1,190 of 1,200 clean, where 1,177 had been. Seed 1900 was M73. The other nine were replayed on
Windows (the same first finding, step for step), reduced and traced to eight causes. Three seeds
ruled under decision 78 were still not clean: each had a second cause behind the one its first
reduction had wandered to.

| Cause | Seeds | What differs | Owner | Item |
|---|---|---|---|---|
| S | 2490, 2268 | a pull told to stop after more changes than a batch of one purge holds: the product rolls the purge back, the model committed it | model | M74 |
| P | 2466 | one directory principal created at both sites as a user and as a group: the product keeps the kind from the lowest site id, the model the first by HLC | model | M75 (N-2) |
| R | 2076 | a restore completed at a site never restored: both answer open, the model stored the running-time counter | model | M76, decision 79 (K-2) |
| K | 1890 | the alert of a refusal as deregistered after an old instance's completed answer: the model ends it, the product kept it | product | finding 151 (K-4, decision 58) |
| G | 1530 | the reconciler at a site that has collected the chunks of a revision an expunge made current again: the product queued it | product | finding 152, decision 79 (G-7) |
| T | 1466 | F-4 did not reach the record of removals, nor an instance restored or seeded after the collection | fuzzer | F-6 |
| F | 1973 | a forged copy of a delete at other coordinates leaves a delete record no stream carries | fuzzer | F-7 |
| H | 1970 | a restore left replaying: its peer's newest instance is retired and no running instance holds the peer's current incarnation | fuzzer | F-8 |

Decision 79 is pull request 112. Three causes needed no sentence (S, P, K).

- **M74 to M76** (`853bb4f`, `61c8fc1`, `8d93565`, tests `92e09e9`): six tests in `Model/`, the
  three that name the items failed before. For N-2 the modeller looked at every row two sites can
  both create: the kind of a principal was the only field that is not a register and did not
  follow the lowest site id.
- **Findings 151 and 152** (pull request 113): an answer not credited to the peer's
  current incarnation now ends the alert of a refusal as deregistered and lifts no fence, at the
  handshake and at a restore's call; the not-registered alert is untouched. The reconciler queues
  a source only where the site holds the chunks of its lexically active generation. Five new
  cases, four failing before.
- **F-6 and F-7** (`cc61a45`, `89c0619`): nine planted tests (235 in the suite), each failing with
  its part switched off; the two-lane fixture unchanged line for line; the fourteen seeded faults
  the changes reach all found. Forged copies of other kinds of change were probed: an update, a
  move, a restore, an attachment's delete and a principal's creation are answered as replayed and
  leave nothing; only a delete of a page, a document or a project leaves the record.
- **Seed 1970 (F-8).** B was seeded twice from one export; the second seed could not reach its
  exporter, so I-6 gave it nothing to adopt above, and its incarnation tied with the first seed's
  on adoption HLC and lost on the identifier. Told so by its peer's request, it fenced itself
  (I-8). The site's current incarnation was then at a replaced instance, and I-7 lets the peer's
  part of a mark fall only with the current incarnation's report: the restore at the other site
  replays until an operator steps in, in both implementations. The rules give this; it goes to the
  gate report. F-8 (`570508d`, `4081984`) excuses a restore left replaying, under a key of its own,
  where the peer's newest instance runs and is fenced as retired, the incarnation the restore holds
  as the peer's current one is at no running instance, and no open instance in reach holds what
  the mark needs. Four planted tests.

Findings 151 and 152 were verified from clean at `fcf367f`: SQLite 2,189 passed, 34 skipped by
provider, 0 failed; the specification and model tests against the reference model 1,020 passed;
PostgreSQL 19.0 2,223 ran, 0 failed, 0 pending, 0 excused.

## The third hosted survey, part thirteen, and decision 80

Three hosted runs at `e0c5b59`, with the fixes of decision 79 combined:

- 1360 to 1959: 600 histories, 599 clean, 599 compared to the end. Not clean: 1385. All 61 seeded
  faults found.
- 1960 to 2559: 600 histories, 599 clean, 600 compared to the end. Not clean: 1970 (F-8, not built
  at that head).
- 2560 to 3159, never drawn: 600 histories, 592 clean, 594 compared to the end. Not clean: 2631,
  2718, 2727, 2843, 2896, 3031, 3120, 3148.

So about one unseen seed in 75. Each of the nine gave the same first finding at the same step on
Windows. Seed 1385 had been clean: a bisection put it, and the change of 2718's first finding, at
the merge of M73.

| Seeds | What differs | Owner | Item |
|---|---|---|---|
| 1385 | since M73 the model's restore read the record of what its peer had pruned, which an answer not credited no longer writes; a restore pulling an old instance went on replaying | model | M77 (I-7) |
| 2727, 3120 | the reconciler at a site that has deregistered its peer: the product queues at once, the model waited | model | M78, decision 80 (G-7) |
| 2896 | vectors published for a generation while an empty one ranks above it: the product committed them | product | finding 153 (G-5) |
| 2631 | a restore left replaying: what its mark needs is held for skew and the acceptance is refused for the logical counter, in both worlds | fuzzer | F-9 |
| 3148 | one acceptance of skew releases a revision's purge and its page's: the model did not record the removal of the stub row the first wrote | model | M80 (the contract of removals, decision 58) |
| 2843 | a restore with no peer row pulls an instance that has pruned what it needs: the model went on replaying | model | M81 (I-7) |
| 3031 | a seed taken from a retired instance; and the model's seed adopted above another site's adoption HLC | fuzzer, model | F-10, M79 (I-6) |
| 2718 | a site seeded four times from its peer's newest instance, which is retired and lacks what the open one holds | fuzzer | F-10 |

Decision 80 is pull request 114. It also settles a point held open since M69: a site that has
never reached a generation's origin does not wait for it.

- **M77 to M81** (`5db7c83`, `c4a9c14`, `826d750`, `9f17a40`, `ebe084b`; tests `dd9daa1`,
  `b56a9e8`): eight tests in `Model/`, six failing before. M73's own test still passes: the record
  of a peer is written only from its current incarnation's answer, and a restore's check now reads
  the handshake in front of it, with or without a peer row. The modeller found nothing else in a
  seed's rows that can stand above the exporter's last HLC, and that a restore from a backup does
  not share the function.
- **Finding 153** (pull request 115; verified from clean at `877e7ff`: SQLite 2,192 passed, 34
  skipped by provider; reference 1,020 passed; PostgreSQL 19.0 2,226 ran, 0 failed, 0 pending, 0
  excused): a local publication of vectors is
  refused as invalid unless the source is embeddable in the space. A received set is unchanged: it
  is applied on the chunks held and the reconciler's next pass removes it, which a test now pins.
- **F-9** (`14403d9`): the excuse of "buffered at rest" for skew the counter cannot stamp, carried
  to a restore whose mark needs only what it holds for that skew. Five planted tests; widening the
  excuse either way fails two of them.
- **F-10** (`ea6422f`): a convergence point seeds a site from its peer's newest instance that
  answers and is not fenced as retired, and from the newest only where there is none, as F7 and
  F-2 ruled for a replay. A coverage key counts where the choice differs. The fixed set does not
  meet it: the two-lane fixture is unchanged line for line.
- The fuzzing suite is at 246. At `ea6422f` six of the nine seeds were clean on Windows and three
  waited for M80, M81 and finding 153.

### Hosted runs at the combined head, `95210d9`

| Run | Seeds | Clean | Compared to the end | Not clean |
|---|---|---|---|---|
| 48827609802 | 1360 to 1959 | 600 | 600 | none |
| 48827633582 | 1960 to 2559 | 599 | 599 | 2556 |
| 48827657478 | 2560 to 3159 | 600 | 600 | none |

All twelve shards of the seeded faults passed in run 48827609802: each of the 61 caught by what
its entry names. Seed 1970 and the nine seeds of part thirteen are clean on Linux. Seed 2556 was
clean at `e0c5b59` and differs at step 122 at `outcome.QueuedForLocalEmbedding`.

A survey of seeds never drawn, 3160 to 3759, at `eabf592` (before M79 to M81 and finding 153):
run 48824603267, 592 clean, 596 compared to the end; not clean 3206, 3393, 3439, 3441, 3454, 3498,
3599, 3755. The same range at `95210d9`: run 48839886615, 595 clean, 599 compared to the end; not
clean 3206, 3393, 3439, 3454, 3755. Seeds 3441, 3498 and 3599 were the restore's stop that needed a
peer row, fixed by M81 between the two runs: with M81 reversed each fails again as before.

### Part fourteen: the six seeds left, and decision 81

The fuzzer engineer replayed the nine seeds whole on Windows at `95210d9` (each as the hosted
report shows it), reduced the six still failing and traced each. Pull request 115 (finding 153)
merged meanwhile; develop at `681ce14`.

| Seed | Cause | Ruled |
|---|---|---|
| 2556 | a restore that no peer answered: the model cleared what it held of reaching the peer, and M78 read the cleared value as an origin never reached; the product waits on the time its restored row carries | model, M83; decision 81 (G-7) |
| 3439, step 87 | both sites publish a generation with different output, one prunes its log, the other's publication arrives afterwards: the product raises G-3's alert, the model builds it from the log | model, M82 (no sentence) |
| 3206, 3454 | the fuzzer's invariant over ties took in a source no longer current, which G-6 does not keep a generation for | fuzzer, F-11 |
| 3393 | an unknown operation buffered at an older instance stopped at pruned history, which the remedy at a convergence point (a seed, to the newest instance) never reaches | fuzzer, F-12 |
| 3755 | the put-right at a convergence point skipped an instance in maintenance whose clock had jumped; once opened it was read-only and held its peer's change for skew | fuzzer, F-13 |
| 3439, step 109 | a site fenced as deregistered whose row for its peer is disabled never pulls in a settle, so the fence never lifts | fuzzer, F-14 |

M83 is a regression of this round's own M78, moved by decision 80's sentence: the third time in
the round that a fix went further than its ruling (M73, M78). Decision 81 adds to G-7 that a site
restored from a backup takes both measures from the backup, as it takes the counter.

Noticed by the engineer and asked about, not ruled: at an older instance stopped at pruned history
the product shows read-only reason Maintenance and an empty high-water mark, the model no reason
and a mark, and no comparison reports it. The engineer's answer: this is the known allowance E11
(an instance that adopted no incarnation, or is stopped at pruned history, "shows nothing defined
but its restore step and its alert"), and F-13 showed that its clock readings are left out too.
It stays on the list for the gate report.

As built:

- **M82** (`42af7c0`): a publication joined to the rows is compared with the output hash the site
  holds for the generation, and the origin's own publication onto a row another site published
  likewise; the comparison no longer depends on the log. Two tests, the arriving publication the
  loser and the winner, each after the site pruned its own; both failed before. Reasoned and not
  tested: a received publication folded away, and a restore or a seed between the two. A contest
  the exporter had seen is not carried by a seed, in the model; no rule decides it.
- **M83** (`063e6d8`): the adoption with no peer answer no longer clears when the site last reached
  each origin; that value is read by the reconciler alone, so what a restored instance reports of
  its peer is untouched. Two tests, one failing before. A seeded site holds a fresh record of its
  exporter with no reach and embeds at once until it has pulled; unchanged.
- The model's checks at `042bdbc`: Model filter 479 passed; reference provider 11 failed (the
  recorded eleven), 1,996 passed, 25 skipped; no provider 2,007 passed, 25 skipped. The message of
  `42af7c0` names decision 80 where it means the ruling beside decision 81.
- **F-11 to F-14** (`6a4adf6`, `8bd78db`, `32a86f5`): each tested both ways, and each shape test
  fails on its seed's own finding with the ruling switched off. F-12 is counted under a key with
  ceiling 0, F-13 and F-14 under keys with none. **F-13 is narrower than ruled:** taking every
  instance in maintenance set a clock right in the model's world alone at an instance under E11
  (the product shows no corroborated clock there), in seed 3393 and in the fixture's `l62-probe`,
  so an instance under E11 is left out. The two-lane fixture is unchanged line for line; the
  fuzzing suite is at 255; eleven chosen seeded faults are each found by what they name.
- On Windows at the fuzzer's own head: 3206, 3393, 3454, 3755 clean and compared to the end; 3439
  and 2556 not clean, each with only the model's finding left.

Combined at `005f8ae` (develop `681ce14`, the model's `042bdbc`, the fuzzer's `32a86f5`), built
with no warnings. The six seeds replayed whole there on Windows (2556, 3439, 3206, 3393, 3454,
3755): each clean and compared to the end.

### Hosted runs at the combined head, `005f8ae`

| Run | Seeds | Clean | Compared to the end | Not clean |
|---|---|---|---|---|
| 48862672897 | 1360 to 1959 | 600 | 600 | none |
| 48862686848 | 1960 to 2559 | 600 | 600 | none |
| 48862701862 | 2560 to 3159 | 600 | 600 | none |
| 48862716971 | 3160 to 3759 | 600 | 600 | none |

All twelve shards of the seeded faults passed in run 48862672897: each of the 61 caught by what
its entry names. A fifth run, of seeds 3760 to 4359 that no run had drawn, was not finished when
this was written; its result goes with the fuzzer's own record.

## Still failing against the model, each for a reason now written down: two

- **`FuzzerRound4Tests`, finding 67,** reads the lag that an instance stopped by the
  pruned-history check shows of its peer. The contract leaves that not defined (finding 86).
- **`DerivedDataTests`, the random history of derived data** (ten seeds) works out chunk
  identifiers with the product's own routine. N-2 fixes how a derived identifier is made (a tag,
  the inputs in a fixed order each preceded by its length, SHA-256, a version-8 UUID) but not the
  bytes: the model writes each input as text with a 32-bit length before it. Two sites both run
  the product, so nothing diverges; but the encoding is fixed only by the product's code. For the
  gate 0 report.

## The product was wrong: seven (findings 147 to 153)

Findings 148 to 150 (pull request 111) are under part ten above, 151 and 152 (pull request 113)
under part twelve, and 153 (pull request 115) under part thirteen, each with its verification.

**Finding 147 (pull request 107).** Enabling replication at an instance that is not opened isolated
is refused as invalid and changes nothing. The refusal's report was built from the stored restore
phase alone, so for a restore that the pruned-history check had stopped it said the restore was
replaying; completing the same instance already said pruned history. Seed 1198 of the long weights
met it: the model reported pruned history. Decision 77 fixed the sentence in the backup document,
and the product now reports pruned history where the check stopped the restore and it is not open.
It still stores nothing, and an instance opened isolated is untouched. A test of four states
(loaded and stopped, adopted and stopped, replaying and not stopped, open) holds it; the first two
failed before the change, and all four pass against the model too.

Verified from clean at `1f9793a`: SQLite 2,171 passed, 34 skipped by provider, 0 failed; the
specification and model tests against the reference model 1,020 passed; PostgreSQL 19.0 2,205 ran,
0 failed, 0 pending, 0 excused. Taken on a machine that may have been under load.

**Where the text was wrong, not the product.**

Decision 72 was ruled for the product and against the text: I-6 had said a pending mark is taken
"at a completion or in an exchange, whichever comes first" (decisions 59 and 61). The second half
was the lead's, written in round thirteen from K-4's sentence for a site with no peer row, and it
described the model. The product has taken a mark only at a completion since P0-11. It is
withdrawn: the mark exists so that a restore does not open without its own site's later writes,
the answer at the completion is the freshest there is, and one place that takes a mark is simpler
than two with an order between them.

## The fuzzer was wrong in the long run: one

The rulings that followed from the surveys, F-1 to F-14, are under the parts above.

| Found | What changed |
|---|---|
| long run, seed 1013: two older instances of one site, both open and neither told it was retired, compared with each other while the newest instance of each site was replaying and waiting on the other (decision 57's limit) | Ruling F7. The convergence point pulls a newest instance in maintenance from the newest instance of the other site that is running and neither in maintenance nor isolated, as an operator would point a stuck restore at an instance that answers. The excuse for two restores that wait on each other holds only where no open instance of the peer is in reach, and is counted with a ceiling of zero over the fixed set. A fixed history asserts the world comes to rest; a planted difference shows the comparison of sites still reports two open instances that differ. |

Both worlds agreed throughout that history. Not chosen: leaving the older instances out of the
comparison, which would have hidden their unmerged writes.

## Why no survey had met them

- **The empty generation.** A drawn publication is empty about once in twelve, and the shape also
  needs its revision superseded, ninety days and a collection at a site that holds it: about one
  history in 150 at the long run's length, none at a survey's. No fixed history published without
  chunks.
- **The pending mark.** A drawn restore leaves its mark pending only where every instance of its
  peer happens to be out of reach: 1 to 7 histories in 150. In none was the answering instance then
  put out of reach before the completion. Six shapes were built by hand; the two worlds differed in
  every one where the instance that answered the pull was not the one that answered the completion,
  and agreed only in the control.

## Settled without a change

- **The shapes left of the pending mark after M38 and M39.** A completion that nobody answers stays
  replaying with no mark; with the acknowledgement it opens degraded; and where an older instance
  of the peer answered last, it is the one asked. Each is a fixed history now (`mark-s1-unanswered`,
  `mark-s2-degraded`, `mark-s4`) and the two worlds agree in each.
- **The shapes owed of an empty generation.** Built by hand and replayed with every comparison,
  before decision 74's model was merged and after it: a seed taken from a site that was itself
  seeded and holds empty sets (two forms); publications of one generation from both sites out of
  order, and a replacement under G-3, with the empty output winning and losing (four); a
  re-derivation at a site that is not the origin against an empty row (two); an expunge that makes
  an older revision with an empty generation current again, and the same with a seed between the
  collection and the expunge. Every one was clean and compared to its end both times.

## Open after this round

- **Not covered by the fuzzer, named in its write-up.** The oracle never searches for a marker, so
  that purged text is gone from every place rests on the product's own tests. Its search of the
  model's race schedules compares outcomes without order or place, and hid a fault of ordering
  inside a race in three seeds of five. Of an instance that has adopted nothing it compares the
  restore's step, the pruned-history alert and now the current incarnation, and nothing else.
- **Not ruled:** whether a site may ask its peer for an empty chunk set under G-8, or raise G-8's
  alert for one. The modeller finds no way left to reach a site that holds an empty generation's
  row without its set.
- **For the gate 0 report.** A restore that has pulled everything its peer had, and whose peer is
  out of reach when it is completed, does not open until the peer answers, or opens degraded on the
  acknowledgement. Where both sites' newest instances are replaying and wait on each other, an
  older instance still open is the way out, and until a restore is pointed at it the older
  instances go on accepting writes without knowing they are retired. The corner of a pending mark
  rests on hand-built histories.
- **For the gate 0 report, from part twelve.** A seed loaded while its exporter is out of reach can
  lose I-5's contest to an earlier incarnation of its site that the export did not know. It then
  fences itself, the site has no current incarnation at any running instance, and a restore at the
  peer that waits on that incarnation's stream replays until an operator restores or seeds again.
  What the model reads where the product does not: an entry leaves the queue for a publication of
  the lexically active generation only (the product at any own publication for the source and
  space). (A site that has never reached a generation's origin was the second such point; decision
  80 settled it.)
- **Noticed in part thirteen, not ruled.** One acceptance of skew releases every change it held in
  one transaction, two purges among them, in both implementations; X-4 gives each purge of a
  received batch a transaction of its own. And in the model a record of what the peer had pruned
  that a backup carries in can stop a restore at its completion though no handshake of the restore
  showed the gap.
- **Noticed by the modeller, not changed:** `PublishEmbeddings` does not refuse a set of no vectors
  for a non-active empty generation of an embeddable source.
- **Noticed in part fourteen, not ruled.** At an instance that has adopted no incarnation, or is
  stopped at pruned history, the comparison leaves out the high-water mark, the read-only reason
  and the clock readings, and the two implementations do show them differently there (seed 3393).
  A seeded site treats its exporter as never reached and embeds at once until it has pulled, in
  the model; the product was not checked. A contest under G-3 that the exporter had seen is not
  carried by a seed, in the model. For a source that is no longer current each world's projection
  still names a generation under P-8; since F-11 the fuzzer's invariant over ties takes a current
  source only.
- **Linux and Windows.** Every survey before 2026-12-11 ran on Windows; the hosted ones run on
  Linux. Every seed replayed on both gave the same first finding at the same step.
- **Owed before the gate.** Fixed histories and seeded faults for the items of decisions 78 to 81;
  then, at one commit, the fixed set within its time, the whole of the seeded faults, the planted
  tests and the mutant, and the long run of 1800 s.

## Independence

The modeller read nothing of the product's code, nor of the fuzzer. For the second half the lead
let the fresh modeller read the nineteen tests of the product that the model failed: they are
written against the contract, and the lead had ruled what each expects. One search of its own
returned ten lines of a shared type under `src/Alexandria.Core` (a change type's text), which the
model already reaches through the contract; it reported that and opened nothing else there. The
lead reads both sides, and read the product's completion, its capture of a mark and its host's link, and the
model's exchange, completion and host, before ruling on the mark.

One lapse, reported by the modeller itself in its turn on M63: a search for a word of the contract
was scoped to the simulation's whole folder and returned four lines of the product's harness (the
switch that builds each kind of forged change). It read no more of that file, worked from the
model's own forgery code and the contract's text, and scoped every later search away from the
product's folder. The four lines hold nothing of how the product judges a change.

## Verification

Before the pull request, from a clean checkout of the branch: the locked restore, the build with
warnings as errors, the format check, the whole suite on SQLite, the specification and model tests
against the reference model, the guards, and the whole suite on PostgreSQL 19 in a throwaway
container. The figures are in the pull request.
