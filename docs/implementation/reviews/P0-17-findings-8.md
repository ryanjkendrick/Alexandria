# P0-17, ninth part: the fuzzer's eighth round

**State: merged (pull request 67).** On the histories of the earlier rounds the two
implementations agreed in 149 of 150 (16, 62, 89, 122, 132, then 149). The fuzzer's new shapes,
short macros built to reach what the random search had not, opened new ground: with them 108 of
150 histories ran clean and thirteen shapes differed. Three were reduced and are ruled here;
ten wait for a reduced history and a trace and belong to the next round. The lead ruled; the
product's engineer (Opus, xhigh) and the modeller (Sonnet, high) changed their sides. The
sentences the rulings needed are decision 54.

## The product was wrong: one

| No. | Rule | What changed in the product |
|-----|------|-----------------------------|
| 121 | I-9 | A forged delivery to an instance that has adopted no incarnation delivered nothing, as it should, and was reported as a completed exchange. It is reported unreachable, as a pull into such an instance is. |

## The model was wrong: four

| No. | Rule | What changed in the model |
|-----|------|---------------------------|
| 122 | the contract, new | The alert of a stub that no purge accounts for names the origin of the stub's change, one alert for each origin, as the alert of lost history names the origin of the waiting change. |
| 123 | K-3 | Chunk collection removes derived rows and records each; the model recorded none. |
| 123, the sweep | K-3, new | A derived row rewritten under its own identifier is replaced and is not a removal. The model, brought to record every removal, recorded every chunk of a losing text; it records the chunks at ordinals the winning text lacks, and each vector of the losing text. |
| 123, the sweep | K-3 | The vectors the reconciler removes in a space no longer served were recorded and then dropped by a guard against equal records. Each removal is recorded as it happens. |

## The sweep of removals

Finding 123 was one place of a class, so the modeller listed every place the model removes a
derived row, and the product's engineer said what the product records at each and probed both
implementations with one history. What both record now, all as removals of derived rows except
the purge:

| Place | Recorded |
|-------|----------|
| Chunk collection (G-6) | each chunk |
| A generation's text replaced by a winning publication, received or local (G-3) | each chunk at an ordinal the winner lacks; each vector of the losing text; nothing for a chunk rewritten under its own identifier |
| A stored vector replaced by another for the same chunk and space (G-4) | nothing |
| The reconciler: a source no longer embeddable (G-5) | each vector |
| The reconciler: a space no longer served | each vector |
| The reconciler: a generation no longer semantically active | each vector |
| A purge of a generation (X-5) | chunks, vectors and the generation row, with the purge as cause |

The product's engineer found no history that reaches the fourth place with a vector of another
text: D-4 discards a set whose text differs from the row's, and G-3 removes the vectors of a
losing text when it replaces the generation.

## The fuzzer

- **A fault withdrawn.** The original fault of the X-2 family changed how a message is stored
  when it arrives after its cited source's page was purged. No history reaches that line: such a
  message has the page in its purge scope and is stored as a stub, and a local write citing a
  purged page is refused. It left the list with that reason; two faults stand for the family.
- **Step 9 of D-4** was reached by no history, because a set pulled before its generation waits
  at step 2. The shape is to be built from the specification tests of C-035 and C-106.

## A report of the modeller's that was wrong

The modeller's list said the model recorded the vectors removed in a space no longer served.
It had checked that with one embedding for each chunk and space; the probe embedded twice, and
the guard dropped the second removal as equal to the first. The product's engineer's probe on
both implementations found it. A list of what code does is checked by running it.

## Tests

Tests of the round through the contract, in `tests/Alexandria.Replication.Tests/Model/`, built
from the fuzzer's own histories and from the probe; all model tests pass against both
implementations. A test of the product's own for finding 121, failing on the product as it
stood.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product, the pull-request guard, and the
specification and model tests against the reference model.
