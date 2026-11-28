# P0-17, eleventh part: the fuzzer's tenth round

**State: merged (pull request 73).** With the ninth round's fixes, 93 of that round's 150
histories ran clean (66 before) and 148 of the earlier 150; all nineteen seeded faults were
caught as before, and no history made the model refuse a removal its list does not declare.
The fuzzer reached two of the three counters it had never reached, and the shapes built for
that met new differences. Twelve were reduced and are ruled here. The lead ruled five from the
rule and the contract's text and five with both owners' accounts; the modeller (Opus, high)
and the product's engineer (Opus, xhigh) changed their sides. No ruling was corrected in this
round. The sentences are decision 57.

## The product was wrong: two

| No. | Rule | What changed in the product |
|-----|------|-----------------------------|
| 145 | K-4, the contract, new | An instance already retired and then refused as deregistered showed its retirement alone, because alerts were raised from the one reason a write is refused now. The alert of the refusal stands beside it, at an instance that has an incarnation and is not in maintenance, for as long as its peer's last answer was that refusal. |
| 141, and by reading | D-10, the contract, new | Lost history, and a change waiting on a purge buffered as unknown, were reported once for each waiting change. Each is one alert for each origin of the waiting changes. |

## The model was wrong: nine

| No. | Rule | What changed in the model |
|-----|------|---------------------------|
| 134 | G-8, the contract, new | The alert that no site can supply chunks with the recorded hash was raised whenever no site held them. It needs a derivation at this site that gave another hash than the row records, and a peer that was asked and did not supply. |
| 136 | D-10, the contract, new | A stub, and a message held redacted, were named in the alert of a buffered purge at once. They join it only once the bound has passed, as they would start their own alert. |
| 140 | the contract | A local embedding set carrying another text's hash was committed where a site other than the origin had published the row. It is refused as invalid: it would write no vector, since only a set carrying the row's hash is applied and chunks are held only under that hash. |
| 143 | the contract, new | A derivation that publishes nothing returned the hash the row records. `GenerationPublished.OutputHash` is the hash of the text the call derived. |
| 144 | D-10, K-2, the contract, new | A message waiting in the buffer for skew was counted as held in the redacted form. The bound of the redaction's alert runs from when the message was applied. |
| 138 | I-5, K-1, decision 47 | A puller merged the answer's incarnations though it held no row of the responder's site. A site merges what an exchange says of incarnations only into a `Site` row it holds, on both sides; it keeps the report meanwhile and counts no acknowledgement from it. |
| 139 | K-1, decision 51 | Pruned history was looked for only by a puller reading an answer. A report counts wherever it arrived, so a responder learns from its puller's request that the puller serves a stream only from above the responder's cursor. |
| 141 | D-10, the contract, new | The alert of a change waiting on a purge buffered as unknown had no origin, one alert in all, and as subjects only the entity the purge names. It has lost history's shape. |
| 146 | decision 55 | The removal of a stub row by a purge that arrived in a pull was not recorded: a pulled batch was applied outside the wrapper every other transaction runs through. It runs through it now, and with that the model does after each batch what it did only at the site's next transaction. |

## What both do, and the fuzzer's own

- **137, two rejoining restores at once.** Both implementations leave both instances replaying,
  each out of reach of the other, and that is what the rules give: a restore completes on its
  peer's answer (I-6), and a replaying instance answers nobody. It is a limit for the gate 0
  report, with its remedy: restore one, then the other, or restore one of them isolated. The
  fuzzer's invariant will excuse it.
- **139, the oracle** looked for pruned history once in a convergence; it will look after every
  settle.

## Reached, and not

- **Reached for the first time:** a world whose sites have not registered each other (the
  refusals `NotRegistered` and `PeerNotRegistered`), through a new field of a history; and a
  change waiting on a purge buffered as unknown, through a new shape. A message can never so
  wait, since a pull delivers all of its stream before it and a message's sources are not
  dependencies: the shape restores the origin and writes a revision from its new stream.
- **Not reached:** the logical counter exhausted. It needs a forged change at the largest
  counter, which is taken with the next round.

## Open after this round

- **142:** at a convergence the model's settle runs an exchange between two old instances and
  the product's runs none. Not reduced.
- **Groups not reduced:** running time, audit events, a refusal in a replication step, two
  histories of removals, read-only state, and what is due for local embedding.
- **Two points found by reading, with no history yet.** The product keeps a peer's report only
  in a peer row it holds, so a site that has not registered its responder keeps nothing. And
  where the model merges what an earlier exchange said of a site's incarnations when that
  site's row arrives, the product merges at the next exchange.
- **A forged embedding set covering part of a generation** is a sound addition to the contract
  and needs a rule sentence first.

## Tests

Tests of the round through the contract, in `tests/Alexandria.Replication.Tests/Model/`, built
from the fuzzer's own histories and from the owners' probes; all model tests pass against both
implementations. Tests of the product's own for its two changes, each failing on the product
as it stood.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product, the pull-request guard, and the
specification and model tests against the reference model.
