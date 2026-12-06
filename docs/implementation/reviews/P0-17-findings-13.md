# P0-17, fourteenth part: the fuzzer's thirteenth round

**State: merged (pull request 86).** A new engineer for the fuzzer (Opus, high) merged round
twelve's fixes and surveyed again. Every difference of round twelve was gone at its seed. Of
the three surveys, 116, 121 and 99 of 150 histories ran clean (134, 147 and 127 before): one
new difference, the value shown for a restore's high-water mark, was the first in 113
histories, and four of the 21 core fixed seeds met it. With that one excused for the
diagnosis, 149, 150 and 147 ran clean and all nineteen seeded faults were caught; a long run
of thirty minutes met five more differences in 73 histories. The lead ruled; a new engineer
for the product and a new modeller (both Opus, high) changed their sides. The sentences are
decision 61.

The fuzzer's trace now lists, under each step, every transaction of each side with what it
received, wrote and released from the buffer, and which transaction brought what a release
waited for. That cures the fault behind the three rulings withdrawn in round twelve, and a
test of the instrument shows it.

## The product was wrong: seven

| Found | Rule | What changed in the product |
|-------|------|-----------------------------|
| e22, c38, n94 and 110 more | I-7, new | When the peer's part of a restore's mark fell, the mark was set to what the peer reported, and to nothing for a stream it no longer reported, without a look at what the site itself held. The reason was decision 59's own sentence, "a mark is what the peer's current incarnation reports". A mark never falls below what the site has received. Only the value shown differed: both sides opened at the same step. |
| l20 | D-10, new | A buffered change took the time of its receipt again whenever its reason changed. It is taken again only where a change that waited as unknown or for skew begins to wait for a missing dependency. |
| l53 | P-6, new | A project's delete record left out every stream whose watermark was zero. It names every incarnation the site keeps a cursor for. The coordinates covered were the same. |
| l59 | K-4, new | A site that held no row for the peer recorded nothing when that peer refused it as deregistered: no fence, no alert. A restore with no peer row whose call met the refusal was not fenced either. Both are, and the fence lifts as K-4 says. The site state gains two stored facts for it. |
| the fence shape | K-4, the contract | An isolated restore that reached its peer merged the answer's incarnations and kept the alert of the refusal its backup carried. An answer of another kind ends the alert and lifts nothing. |
| found by reading | I-7 | A handshake that lowered a restore's mark and also found pruned history wrote the old mark back: the second step read the state without seeing the first step's change. Found by the product's engineer while answering a question, shown by a test, fixed. |
| found by a model test | K-4 | A load whose call was refused as deregistered, and whose adoption was refused, kept nothing of the refusal: a later completion with the peer out of reach opened it unfenced, and it wrote. The modeller found the same gap in the model, mended it and wrote the test that then failed against the product. The refusal is kept across a refused adoption, for a restore and for a seed, with a peer row and without. |

## The model was wrong: nine

| Found | Rule | What changed in the model |
|-------|------|---------------------------|
| c49, c101 | I-7 | A restore with no peer row let its mark fall only while the mark was pending, so one whose peer had been rebuilt from its own seed replayed for good. Decision 59 was built on the path with a peer row alone. |
| the mark's floor | I-7, new | The mark fell to the peer's report even below what the site had received. |
| c19 | T-5, R-7, new | The audit event of a time accepted without a peer named the operator as its actor. Nobody acts: it carries none. |
| the link shapes | I-6, K-4, new | A registered restore whose peer had been out of reach took its mark only in an exchange. It takes it when the peer answers, at a completion or in an exchange. |
| l39 | X-8, new | An expunge limited to a period purged a conversation that had no message. Any change naming the conversation had counted as written in the period; only its messages do. |
| l62 | T-5, new | The adoption threw an exception where the logical counter could not stamp. It is refused, as the product refuses it. |
| a refused adoption | I-6, I-7 | A load whose adoption was refused showed no read-only reason, the backup's mark and the old incarnation, and a later completion used the peer's first answer again. It shows maintenance, no mark and no incarnation, and each completion asks the peer again. |
| the time shown | D-10, the contract, new | A buffered change always showed its receipt, the start of the bound being kept apart. It shows the time the bound runs from, which is what the product keeps. |
| found by reading | K-4 | A refusal as deregistered met at the call of a load whose adoption was refused was dropped when a later attempt adopted, so the instance opened unfenced. Found by the modeller in its own code. |

## One ruling of the lead that did not stand

- **The fence restored isolated.** The lead ruled that an isolated restore asks its peer
  nothing, and so keeps the alert of a refusal with the fence, and that the model, which showed
  no alert, was wrong. The contract says a restore merges its peer's incarnations first whenever
  the peer can be reached, "an isolated restore included"; an older sentence of the same
  document said it "asks no peer". The modeller refused the ruling and quoted both. The answered
  call is an answer of another kind, which ends the alert and lifts nothing (K-4): the product
  was the side that departed. The older sentence is corrected: an isolated restore asks its
  peer for no mark.

Decision 59's sentence on the mark was the lead's too, and was the cause of the round's largest
group: it said more than it meant, and the product was built to it.

## Settled without a change

- **A restore's adoption while the logical counter is exhausted (l62), on the product's side.**
  Asked what the product does, its engineer showed by a test that it refuses the adoption as a
  write is refused, writes nothing replicated, and adopts at a later completion once the clock
  has moved. The rule now says so (T-5).
- **A refusal by rule version from an old instance.** Both sides store the running time and
  record the caller's rule versions only where the caller is the peer's current incarnation.
  The rules now say which (K-2, P-9). Round twelve left open a ruling that such a refusal
  stores nothing, built in neither side; it is withdrawn. The refusal is one step whoever
  calls, and the counter it stores is true running time.
- **A change buffered as unknown at an instance left replaying (n126).** Both sides hold it at
  rest though the build now knows it: two restores that wait on each other never complete an
  exchange, and so never judge their buffers again. Whether such an instance should when its
  build changes is not written. The fuzzer's check allows for it.
- **Refused as not registered, with no peer row.** Both sides record nothing, the product by a
  test and the model by its owner's reading. No change: the alert speaks of a peer the site was
  set up to replicate with.
- **A fence restored rejoining, and a restore's link across a stop and a start:** the same on
  both sides.

## Open after this round

- **The fuzzer has not run against these fixes.** Its engineer next removes the diagnostic
  excuse of the marks, lets the check of buffers at rest allow for an instance left replaying,
  runs the fixed seeds, the faults and the long run again, and says whether the gate is met.
- **Shapes for that round:** a forged partial embedding set, not built for want of a forgery
  kind in the contract; an isolated restore whose backup holds the alert of a refusal as not
  registered, the peer having registered the site since; an answered call when replication is
  enabled and at a completion whose mark is pending, with an alert standing and no exchange
  after; a restore's call refused as not registered while its rows hold the alert of a refusal
  as deregistered; l62's history with a completion after the clock has moved.
- **Two reductions ran out of time**, at 19 and 85 steps (c19, l53). Both were settled from
  their traces.
- **The fuzzer itself is still unreviewed** and on its own branch.

## Independence

The modeller twice ran a search whose exclusion was wrong and saw a few lines of the product's
adapter (constants, two enum mappings, part of a comment); it opened none of the files and
reported both. The product's engineer read and ran one test of the model at the lead's word, to
reproduce the last difference, and changed nothing there; it read nothing of the model itself.

## Tests

Twelve tests of the round through the contract, in
`tests/Alexandria.Replication.Tests/Model/FuzzRoundThirteenModelTests.cs` (nineteen cases),
built from the fuzzer's histories and shapes. All run against both implementations but one,
whose state is reached through a hook of the model's own provider. Fifteen tests of the
product's own for its changes, in `Product/FuzzerRound13Tests.cs`, each failing on the product
as it stood. No existing test was changed.

## As verified

By the lead from a clean state, each step under a time limit: restore in locked mode, build with
warnings as errors, the format check, the pull-request guard, the whole suite against the
product on SQLite (2,043 tests ran; 34 that need a PostgreSQL server were skipped) and on
PostgreSQL 19 (2,077 tests, none failed, none skipped), and the specification and model tests
against the reference model (937). The fuzzer was not run against these changes: that is the
next round.
