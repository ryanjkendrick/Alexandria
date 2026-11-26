# P0-17, fifth part: the fuzzer's fourth round

**State: merged (pull request 62).** With every excuse lifted, 62 of the fuzzer's 150 random
histories ran clean (16 in the third round). Seventeen shapes still differed. The lead ruled;
the product's engineer (Opus, xhigh) and the modeller (Sonnet, high) changed their sides. The
sentences the rulings needed are decision 50. The fuzzer itself is still not in this pull
request.

## The product was wrong: two

| No. | Rule | What changed in the product |
|-----|------|-----------------------------|
| 74 | T-3 | A change released from the buffer reported again that it moved the clock. It moves it once, when admitted; only a change that was deferred for skew moves it at its release. |
| 80 | T-5 | The clock was judged only through a write, so an instance that refuses writes (one stopped before its replay, a fenced one) never recorded a corroboration after a reboot. It is judged at every start of an instance that has an incarnation. |

**Ruled against the product and withdrawn.** Finding 72 (a restored instance showing no running
time after its site had run twenty-five hours): the product stores the counter with every
committed transaction and at a stop, and in that history the site had committed nothing. No
reading the backup holds exceeds its counter, which is what K-2 asks; the lost hours delay
removals and hasten none. K-2 now says when the counter is stored.

## The model was wrong: eight

| No. | Rule | What changed in the model |
|-----|------|---------------------------|
| 65 | I-6, I-7 | A restore merges its peer's incarnations and HLCs whenever it can reach the peer, an isolated restore included. |
| 71 | K-4 | A deregistered site is no peer for the alert that projections may differ, nor for three other figures; every alert and figure about a peer was checked. |
| 73 | I-6 | A rejoining restore whose peer cannot be reached does not open without the acknowledgement. |
| 76 | K-1 | A row of a retired stream is acknowledged only when the peer's reported cursor has reached it. |
| 77 | the contract | A rejoining restore from the backup of an isolated instance replays and opens. |
| 78 | I-9 | The merge at an adoption learns nothing of a site whose row the loaded rows do not hold. |
| 79 | X-5, K-3 | A purge records the removal of the embedding rows it removes. |
| 75 | X-4, new | An expunge purges pages, then documents, in ascending order of identifier; the model had ordered them by origin coordinates. The product already had the ruled order. |

## Ruled between them, and where the contract was silent

| No. | Ruling | Who changed |
|-----|--------|-------------|
| 64 | G-3, new: the alert that two publications of a generation differ stands while that generation is lexically active; a newer one ends it. | The model. |
| 66 | New: a mark that is pending because the peer was out of reach shows nothing. | The model. |
| 68 | G-6, new: embeddings published into a space the site does not serve are refused. | The model. |
| 69 | Dispute 3: a refused `replication enable` leaves the instance opened isolated. | The model. |
| 78 | New: an instance restored or seeded for a site runs the build last set for it. | The model. |
| 71 | T-7, K-4, new: no lag is reported for a stream of a deregistered site. | Both. |
| 67 | New: the figures about peers are not defined at an instance that has adopted no incarnation. | The contract. |
| 70 | T-3, N-2, new: identifiers are ordered as RFC 9562 byte strings. | Neither: see below. |

**Two rulings assumed a cause that was not there.** For finding 70 (a received creation
recorded applied by the product and superseded by the model, the two HLCs equal but for the
site) the product's trace suggested the model ordered identifiers by an in-memory layout. The
modeller probed the shared types: both order identifiers the same way. For finding 72 the model
already stored the counter as ruled; in that history it had committed a write the product
refused. The sentence on identifier order stands, since nothing had said it, and both sides
now pin it with identifiers the two byte orders disagree on; the product was also checked for
any ordering by identifier left to the database, and has none. The real causes of both
findings are still to find, and are first in the fuzzer's fifth round.

**A ruling too wide.** Finding 76 as first ruled said a forged row beyond what the peer holds
is never acknowledged. K-1 says a change of the incarnation known as a peer's current one is
acknowledged by that peer, and stands as written.

**Left out of the fuzzer by name,** with finding 63: a rejoining restore whose only peer is
itself waiting to be seeded or restored (73). A known limit, for gate 0.

## Tests

Eighteen tests of the round through the contract, in
`tests/Alexandria.Replication.Tests/Model/`; all 119 model tests pass against both
implementations. Twenty-one tests of the product's own: three failing on the product as it
stood (74, 80, the lag of 71) and the rest pinning what the rulings confirmed.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product, the pull-request guard, and the
specification and model tests against the reference model.
