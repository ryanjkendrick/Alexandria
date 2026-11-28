# P0-17, sixth part: the fuzzer's fifth round

**State: merged (pull request 63).** 89 of the fuzzer's 150 random histories ran clean (16,
then 62, then 89). The round found the causes of the three findings whose owners could not
reproduce them, some twenty further shapes, and one gap in the rules. The lead ruled; the
product's engineer (Opus, xhigh) and the modeller (Sonnet, high) changed their sides. The
sentences the rulings needed are decision 51. The fuzzer itself is still not in this pull
request.

## The three that had been open

| No. | What it was | Who changed |
|-----|-------------|-------------|
| 70 | A received creation that changed no register of a row, only which creation the row records as its origin (N-3). The product recorded it applied, the model superseded. D-7, new: a row's origin coordinates are part of it. The contract's view of a project's model policy now shows them. | The model; the product's adapter fills the field. |
| 72 | The model's backup held the running-time counter as it ran, not as last stored; in the history nothing had committed since the reboot. | The model. |
| 55 | After a deregistration, a pruning and a registration again, the peer's cursor lay below the lowest row held. The product refused it by the pruned-history check; the model let every exchange complete with nothing delivered. It had no such check outside a restore. | The model. |

For three rounds the modeller's tests of these passed before and after its changes, because it
built histories of its own. From this round a test of a finding the owner cannot reproduce is
the fuzzer's own history.

## A gap in the rules

**A restored site's own row could say what its earlier incarnation was.** A restored site
writes its row at its adoption. If the incarnation it replaces wrote the row after the backup
was taken (serving an embedding space, in the history), that later write wins when the
restored site replays its own retired stream, and both sites then hold a row that says the
site serves a space it does not serve. Raised by the product's engineer from a trace.
*Ruling (R-7, I-9, new):* when a restored or seeded site opens, it writes its own row again,
above everything it replayed, if the row does not already say what the site now is. Built in
both.

## The product was wrong: five

| No. | Rule | What changed in the product |
|-----|------|-----------------------------|
| 91 | I-6, I-9 | An adoption merged only its own site's incarnations from the call, so an isolated restore never learned that its peer had been restored. It now merges what the call says of every site whose row it holds. |
| 97 | T-5 | The report raised one alert for the read-only reason, and maintenance came first, so a clock set a day ahead at a restoring instance raised nothing. The clock guard is now asked at every instance that has an incarnation. |
| 85 | D-4, new | A second local publication of embeddings that would write no vector committed nothing; it is refused. (The ruling had put this under the model.) |
| 96 | the contract | The alert of pruned history named no peer when a stopped restore or a refused `replication enable` raised it. |
| 94 | D-7 | A restored site's update of its own row, received where the handshake had already merged the adoption at the same HLC, was recorded superseded; it is replayed. Every other row already followed that sentence. |

**Expected the product's, and the product was right:** 98 (changes deferred for skew are judged
in stream order when the override passes them, so a revision deferred before its own purge is
applied and then stubbed) and 92 (a stub row is a replicated row, and the page's purge records
its removal).

## The model was wrong: thirteen

82 (the lost-history alert names the origin of the waiting change), 84 (expunging the
conversations of a principal not held is refused), 88 (a rejoining restore acknowledged at its
start opens degraded when completed with its peer out of reach), 89 (a seed's cursors carry the
creation time at each watermark, and lag is measured from it), 93 (a forged copy at an equal HLC
is replayed), 96 (the alert stands after a refused enable), 90 (the alert of being deregistered
stands from the moment the site opens), 81 (G-6, D-4, new: an applied publication stores its
chunks whatever the generation's rank), 83 (T-8, new: the origin named is that of the event
that gave the HLC its physical time), 87 (the loaded rows' marks at every capture), 95 (the
skew alert names only deferred changes), 98 and 92 as above.

## Not defined

What an instance refused by the pruned-history check, or loaded and not adopted, shows beyond
its restore step, its alert, and that it refuses every write and takes part in no exchange
(86). The fuzzer does not compare it.

## Tests

Twenty-one tests of the round through the contract, in
`tests/Alexandria.Replication.Tests/Model/`, each failing on the model as it stood; all model
tests pass against both implementations. Sixteen tests of the product's own, nine of which
fail on the product as it stood.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product, the pull-request guard, and the
specification and model tests against the reference model.
