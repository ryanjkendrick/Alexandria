# P0-17, twelfth part: the fuzzer's eleventh round

**State: merged (pull request 75).** With the tenth round's fixes, 114 of round nine's 150
histories ran clean (93 before), 146 of the earlier 150, and 104 of 150 from this round's wider
generator. Every counter the gate asks for was reached in a clean history, the logical counter
exhausted among them, through a forged change at the largest counter; all nineteen seeded
faults were caught as before. The fuzzer found about twenty groups of difference, most of them
single shapes. The lead ruled six from the text and the rest with both owners' accounts; the
modeller (Opus, high) and the product's engineer (Opus, xhigh) changed their sides. The
sentences are decision 58.

## The product was wrong: five

| Found | Rule | What changed in the product |
|-------|------|-----------------------------|
| 142, c8 | I-5, K-1, new | What an exchange said of a site's incarnations while that site's row was not held was dropped, and learned again only if another exchange came. Where none came, an old instance that should have fenced itself stayed open and writable. Every such report is kept, in the order it came, and merged by the rule that creates the `Site` row, in whichever transaction applies it. Keeping only the last report was tried first and was not enough. |
| e68 | decision 51 | The alert of pruned history named nobody where the restore held no peer row. It names the peer that answered, which the answer to the incarnation call now carries. |
| n70, by reading | K-2, new | A pruning that found nothing to prune and an audit retention that removed nothing rolled back and stored no running time. A job that runs to its end commits and stores the counter; a write that is not refused but keeps nothing stores it in a transaction of its own. |
| by reading | I-5 | The kept reports were merged only at a batch's end and at a puller's handshake; a `Site` row released from the buffer by a write that accepts skew is merged then too. |
| c62 | the contract | The test adapter numbered forgeries for each instance, so a restored instance reused the coordinates of a forgery it already held. Each instance's forgeries have a span of their own. |

## The model was wrong: seventeen

| Found | Rule | What changed in the model |
|-------|------|---------------------------|
| n2 | G-8, new | The alert of unsupplied chunks was raised at a site that still held the chunks under the recorded hash. It needs that the site holds none. |
| n52 | G-8, new | A site whose derivation differed asked its peer for the chunk set though it still held it. It asks only for what it lacks. |
| n134 | K-4, the contract | The alert of a refusal as deregistered outlived a later refusal of another kind. It follows the peer's last answer; the fence lifts only when an exchange completes. |
| n111 | G-5 | A purged revision stayed due for local embedding. |
| n38 | K-1, the contract, new | The report of a row kept for a waiting embedding set named no origin. It names the set's origin, one report for each. |
| n27 | T-5, X-3 | Retention issued purges while the clock guard refused writes. Found by the modeller while tracing. |
| n126 | the contract | The reconciler removed the vectors of a generation no longer semantically active without reporting them. Found by the modeller while tracing. |
| n70, e132 | K-2, new | The running-time counter was stored only where a fingerprint of some state had changed. The fingerprint is gone and the rule's reach is listed in the decision. |
| n33 | G-4, the contract, new | The origin's own embedding set was refused where a received one was held. It is refused as already held only where it would replace nothing. |
| e143 | X-4, decision 55 | A stub row made by one purge and removed by the next in the same pulled batch was not recorded as removed. |
| n119 | I-7, new | A restore's step moved to pruned history only when the restore was next completed. It moves at the handshake that shows it. |
| n129 | I-7, the contract, new | Where one handshake showed the instance both retired and at pruned history, the step shown was the retirement. Pruned history is shown, with the retirement beside it. |
| n87 | the contract | The alert of an uncorroborated time was looked at again only at a write or an exchange. It stands while a write now would be refused. |
| e26 | N-3, new | A setting's creation that tied but for the site was recorded as superseded where it moved the row's recorded origin. It is applied. |
| c42 | K-1, K-4, new | A completed exchange answered by an old instance of the peer cleared the alert of a refusal as not registered. |
| c146 | K-4, decision 48, new | A restore at a site with no peer row took its mark from its loaded rows. It asks the peer it was pointed at, and with that peer out of reach its mark is pending. |
| c60 | I-7, new | The order of streams in a pull came from a comparer the model did not own. It is stated: site, then incarnation, as bytes. |

## A regression the whole suite caught

The product's change for running time gave every local write that keeps nothing a
transaction of its own in which to store the counter, the check an expunge runs before its
purges among them. Four tests of the product that stop the clock at a numbered transaction
of an expunge then stopped it one purge early, and failed. The engineer's own runs had not
included those classes; the lead's run of the whole suite did. The check of an expunge, and
of a request on a principal's conversations, stores nothing of its own: it is a step of a
write whose purges and audit event store the counter. Three test classes number
transactions (`ExpungeTests`, `ConversationTests`, `RetentionDirectTests`) and are run after
any change to what stores the counter.

## What both do

- **n101, a restore that can never complete.** A restored instance's mark asks for more of its
  peer's old stream than the peer holds, because the peer was rebuilt from a seed the restored
  instance itself exported. Both implementations leave it replaying. Not ruled: whether such a
  restore should stop, as it stops at pruned history, or is a limit whose remedy is to restore
  again. For the gate 0 report either way.

## Open after this round

- **n107 and c60.** The owners' accounts of the order in which the streams arrive do not
  agree with each other, though both sides order identifiers the same way. In n107 the model
  records two removals of derived rows that the product does not; in c60 one side records a
  publication as superseded and the other as applied. The fuzzer traces both with the order
  of application shown for each side.
- **n61:** a removal lost at one side when an old instance pruned its change log. The modeller
  could not reproduce it from the rule.
- **A crash inside a pulled batch that holds a purge.** The contract says the batch rolls
  back; X-4 makes each purge a transaction of its own, so a purge applied before the crash
  stays. The contract's sentence changes, and the fuzzer builds the shape.
- **Whether an old instance's answer lifts the fence of a deregistered site.** By the ruling on
  c42 it should not. Neither side was changed for it.
- **A restoring site with no peer row** records nothing of a peer that later answers, so in the
  model it never takes its mark; the product asks the peer its restore was pointed at.
- **The fuzzer's own:** the pairing of retention's two audit events, and the fixed seeds, to be
  chosen again.

## Tests

Tests of the round through the contract, in `tests/Alexandria.Replication.Tests/Model/`, built
from the fuzzer's own histories and from the owners' probes; all model tests pass against both
implementations. Tests of the product's own for each of its changes, each failing on the
product as it stood.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product, the pull-request guard, and the
specification and model tests against the reference model.
