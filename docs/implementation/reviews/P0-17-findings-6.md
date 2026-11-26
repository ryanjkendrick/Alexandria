# P0-17, seventh part: the fuzzer's sixth round

**State: merged (pull request 64).** 122 of the fuzzer's 150 random histories ran clean (16,
62, 89, then 122). Twelve shapes differed, one of them the fuzzer's own. The lead ruled; the
product's engineer (Opus, xhigh) and the modeller (Sonnet, high) changed their sides. The
sentences the rulings needed are decision 52. From this round the fuzzer's engineer finishes the
instrument, with the shapes still open excused by name.

## The model was wrong: nine

| No. | Rule | What changed in the model |
|-----|------|---------------------------|
| 101 | G-3 (decision 51) | An applied publication stores its chunks whatever the state of its source; the model stored them only for a current and live source. |
| 102 | I-9, new | An instance that has adopted no incarnation refuses every write as not adopted, before any other refusal. |
| 103 | the contract | One alert of pruned history for a peer, naming it; the model raised a second with no origin. |
| 105 | the contract | An instance refused by the pruned-history check takes part in no exchange and reports no incarnation. |
| 106 | K-2 | Serving a pull records the puller's report, a committed site-local transaction, and so stores the counter. |
| 107 | T-7, I-7 | A seeded site reports a lag for each stream its seed's cursors cover. |
| 109 | P-9 | With no report held from a peer there is no alert that it is below the minimum. |
| 111 | T-4 | A creation deferred for skew that a purge then made a no-op was still named as deferred. |
| 110 | G-7, new | A site waits for an origin's vectors only while the origin's row says it serves the space; the model waited out the grace period for an origin that served none. |

## The product was wrong: two

| No. | Rule | What changed in the product |
|-----|------|-----------------------------|
| 108 | T-8, new | After a load the HLC-ahead alert names the origin of the highest HLC the loaded rows hold; a site seeded from an exporter whose clock was ahead named itself. |
| 104 | the contract, new | A local publication of embeddings that writes no vector is refused as invalid whatever the reason; where D-4 would discard the set the product committed with nothing written. The model wrote the set; both changed. |

## T-8, said exactly

Three rounds each added a sentence on which site the HLC-ahead alert names, and the last did
not cover a received change that was not ahead when it arrived. Decision 52 replaces them: a
received change, or a load, counts only if its HLC was ahead of the site's wall clock when it
was taken, and its origin is then named; the site's own stamp that is ahead when made names the
site; where the HLC is ahead only because the wall clock was set back afterwards, the site names
itself; an event that raises only the logical counter changes nothing. The product recorded a
sender only when its change arrived ahead; the model recorded it whenever the physical time
rose. The model changed.

## The fuzzer's own

Finding 112: each implementation mints its own identifiers for what a history creates, so
X-4's ascending order differs between the two worlds. The fuzzer checks the order inside each
world.

## Tests

Tests of the round through the contract, in `tests/Alexandria.Replication.Tests/Model/`, each
from the fuzzer's own history; all model tests pass against both implementations. Five tests of
the product's own, each failing on the product as it stood.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product, the pull-request guard, and the
specification and model tests against the reference model.
