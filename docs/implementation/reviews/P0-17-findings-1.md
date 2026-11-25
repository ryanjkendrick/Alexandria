# P0-17, second part: the fuzzer's first findings

**State: merged (pull request 58).** The fuzzer's first run through the contract against the
product and the reference model found thirty-two differences, twenty-seven of them between the
two implementations. The lead ruled on each; the product's engineer (Opus, xhigh) and the
modeller (Sonnet, high) each changed their own side without reading the other's. The rulings
that needed a sentence are decision 47, in pull request 57. The fuzzer itself is not in this
pull request: it is reviewed and merged after its second round.

The numbers are those of the table of disagreements in the fuzzer's description.

## The model was wrong: fourteen

| No. | Rule | What changed in the model |
|-----|------|---------------------------|
| 1 | T-5, R-1 | A seeded site's adoption is stamped above every HLC its seed holds. |
| 2, 30 | the contract's audit actions | The first site's initialisation writes its audit event. |
| 3, 4 | T-7 | Lag is zero only when a reported head is reached; the cursor keeps the creation time at the watermark. |
| 7 | D-7 | An update that alters the archived flag is applied, not superseded. |
| 8 | the contract's refusals | A local membership of a directory group is refused as invalid. |
| 10 | X-7 | The expunge's audit event targets the entity named and lists the purges. |
| 14 | R-1, N-2 | Every register of a new row is stamped; a policy write's audit event targets the policy row. |
| 19 | the contract | Enabling replication on a site not opened isolated is refused. |
| 24 | X-6 | A purged revision is a stub and has no source projection. |
| 25 | G-1 | The output hash is over big-endian lengths and ordinals. |
| 28 | D-7 | The dependency check comes before the change's own rule. |

Findings 13 (T-8, the origin an alert names) and 29 (I-5, a responder at a seed's catch-up) the
modeller could not reproduce in any history it built; it thinks 29 followed from 1. Both have a
test that passed before and after. The fuzzer checks them again.

## The product was wrong: two, and two more closed

| No. | Rule | What changed in the product |
|-----|------|-----------------------------|
| 20 | R-1, new | An update that sets no field threw. It now writes nothing and succeeds, in each of the seven handlers that could be given nothing to set. |
| 21 | K-4 | A site went on pulling from a peer it had deregistered. It now builds no request for such a peer. |
| 23 | T-6, new | The override's alert cleared at the millisecond of its audit event's HLC; it now stands through it. It never read the change log. |
| 32 | the contract, new | The figure of changes held back by a peer took only the first row above the acknowledgement; it now takes the oldest among all of them. |

**Not the product's after all.** Finding 18 (a peer counted current after an answer of which
nothing was applied): the engineer built five settings and found none where the product counts
the peer current with reported heads unapplied; where it does count it current, the fuzzer's
own prelude had settled the world. The fuzzer's engineer is to say which history was reduced.
Finding 22, first half (a responder not learning its puller's incarnation): the responder holds
no row of the puller's site at the start of a fresh world, and a site learns another's
incarnations only once it holds its row (I-9). The model changed: it keeps what the request said
and merges it when the row arrives.

## Ruled between them, and where the contract was silent

| No. | Ruling | Who changed |
|-----|--------|-------------|
| 11, 22 | X-3: a site records the last exchange its peer's current incarnation answered; completion is judged when a decision reads it. | The model. |
| 6, 31 | D-1: the listed dependencies are those the rule names; the row a change alters is required unlisted. | The model. |
| 31 | R-7: a change to a site's own row carries no actor; the audit event of the transaction says who acted. | The model. |
| 26 | P-9: the alert of a peer below the minimum stands from the peer's last report. | The model. |
| 5 | A version's view carries no content in phase 0. | The model. |
| 9 | A stopped instance counts no peer current. | The model. |
| 12, 17 | The override's alert and the rejected-change alert name the origin, and the second the entity. | The model. |

Findings 15, 16 and 27 are not disagreements (each side's own probe vectors, a forged input
outside the contract, each side's own password encoding).

## Tests

Twenty-six tests of the findings through the contract, in
`tests/Alexandria.Replication.Tests/Model/`, twenty-three of which failed on the model as it
stood; all fifty-five model tests pass against both implementations. Twenty-five tests of the
product's own, ten of which fail on the product as it stood.

## Left open

- **Not reduced, and seen in both implementations,** so the comparison of the two cannot catch
  them: sites differing after settling in settings, conversations and labels; a restore left
  replaying; a change buffered as unknown at rest; an exception in the model. First in the
  fuzzer's second round.
- **Four of ten seeded faults are not found,** because no fixed seed restores or seeds a site,
  buffers for a dependency, purges a replicated attachment or races two generations of one
  source.
- Setting a space to warming writes no audit event, so nothing records who did it: for the
  administrator's screens of phase 1A.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product, the pull-request guard, and the
specification and model tests against the reference model (745).
