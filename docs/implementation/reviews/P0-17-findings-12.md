# P0-17, thirteenth part: the fuzzer's twelfth round

**State: merged (pull request 81).** With the eleventh round's fixes, 134 of round nine's 150
histories ran clean (114 before), 147 of the earlier 150, and 127 of 150 from the wider
generator. The fixed seeds were chosen again, now that every counter of the gate is reached in
a clean history, and run clean; all nineteen seeded faults are caught. The fuzzer traced the
three differences the owners' accounts had left open and built four shapes for the questions
of round eleven. The lead ruled; a new modeller and a new engineer for the product (both Opus,
high) changed their sides. The sentences are decision 59.

## The product was wrong: four

| Found | Rule | What changed in the product |
|-------|------|-----------------------------|
| n134 | K-4, the contract | One field held both the alert of a refusal as deregistered and its fence, so a later refusal by rule version lifted the fence with the alert, and the site wrote again. The fence is kept apart and lifts only at a completed exchange answered by the peer's current incarnation. |
| n101 | I-6, I-7, new | A restore whose peer had been rebuilt from a seed asked for changes that no longer existed anywhere, and replayed for ever. Its mark falls to what the peer's current incarnation reports. |
| c19 | the contract | The audit event of a clock accepted without a peer named no target. It names the site, as the site's other administrative events do. |
| n150 | K-2, new | A refusal found inside the responder's handshake committed and stored the running time, where the same refusal given from a read stored nothing. Neither stores. |

## The model was wrong: thirteen

| Found | Rule | What changed in the model |
|-------|------|---------------------------|
| n2 and the largest group | G-8, the contract, new | The alert of unsupplied chunks was raised when a newer generation replaced the one it named. It stands only while that generation is the lexically active one of its source. With the whole condition written as one sentence, the fifteen histories of the wider generator and the one kept from round nine's run clean. |
| e77, e85, e10 | I-7 | A restore stopped at pruned history whenever its peer had pruned any stream past what the instance held. It stops only where the peer has pruned what its replay still needs. Found by the modeller while tracing. |
| n101 | I-6, I-7, new | As the product; and a stream of the peer's own that the peer no longer reports counts as reported at nothing. |
| n107, c60, c100 | D-5, new | A change waiting for a dependency was judged again the moment the dependency arrived, in the middle of a batch. It is judged at the end of the transaction that brings what it waits for. |
| n61 | D-5, the contract, new | The buffer was judged again in the order its changes had arrived. It is judged in the order a pull takes streams. |
| c146 | K-4 | A restoring site that holds no peer row never took its mark. Its completion asks the peer the restore was pointed at. |
| the fence shape | K-4, K-1 | An exchange answered by an old instance of the peer lifted the fence of a deregistered site. |
| the crash shape | X-4, the contract, new | A crash inside a pulled batch rolled back the whole batch. Each purge is a transaction of its own, so it rolls back only to the last purge's boundary. |
| n150, c43 | K-2, new | A responder that refused as deregistered or as not registered stored the running time. |
| X-7 | K-2 | The step that notes a site began refusing writes in the middle of an expunge stored the running time. No test: the contract cannot let time pass there. |
| c23 | G-3, D-7 | A publication recorded as superseded still stored the chunks it carried. |

## Three rulings of the lead that did not stand

- **n107: who wins.** The lead ruled that the model had taken the lower site's creation of a
  generation as the winner. It had not. The fuzzer's trace listed the model's releases from
  the buffer at the end of an exchange, where the model had made them in the middle of a
  batch, and the ruling was read from the trace. The modeller refused the ruling and said what
  the difference was.
- **c60: the order of streams.** The product already took streams in the ruled order. Its
  engineer rebuilt the history and showed it was the same question as n107.
- **n61: the product's buffer.** It was already judged in the ruled order.

The question behind all three was one the rules had not put: when, within a batch, a waiting
change is judged again. D-5 said only "in the batch that brings it". It is ruled for the end
of the transaction: a batch's own changes are applied in their order first, and what waited
does not go ahead of them. The product's engineer measured the other way round: one test of
the whole suite changed.

## A correction to round eleven's list

Round eleven's list of what stores the running-time counter said a responder's refusal does.
That was true of one rare branch of the product and not of its ordinary path. A responder that
refuses as deregistered or as not registered records nothing and stores nothing; the puller
that is refused records the refusal and stores. A refusal by rule version records the peer's
rule versions and so stores.

## Open after this round

- **A refusal by rule version of a request from an old instance** of the caller records nothing
  and still commits in the product. By K-2 it stores nothing. Ruled; built in neither side yet.
- **A peer row's fence travels in a backup**, so a site restored from a backup taken while it
  was fenced starts fenced. No history yet.
- **The model forgets the link a restore was given** where its instance is stopped and started
  again, and then takes its mark at the next exchange.
- **The fuzzer's trace** is to show the model's releases from the buffer where they happen.
- **A forged embedding set covering part of a generation** still waits for its rule.

## Independence

Each of the two new owners ran one search early that showed it a few lines of the other
side's code (field names and short comments), opened none of the files, reported it, and
named its searches from then on.

## Tests

Tests of the round through the contract, in `tests/Alexandria.Replication.Tests/Model/`, built
from the fuzzer's own histories and shapes; all model tests pass against both
implementations. Tests of the product's own for each of its changes, each failing on the
product as it stood, and one that records how an enabled instance takes its streams.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product, the pull-request guard, and the
specification and model tests against the reference model, each under a time limit.
