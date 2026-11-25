# P0-17, third part: the fuzzer's second round

**State: merged (pull request 60).** With the first round's fixes in, the fuzzer lifted its
excuses, checked the findings whose owners disputed them, and reduced the findings that both
implementations showed. One of those was a defect the product and the reference model shared.
The lead ruled; the product's engineer (Opus, xhigh) and the modeller (Sonnet, high) changed
their sides. The sentences the rulings needed are decision 48, in pull request 59. The fuzzer
itself is still not in this pull request.

## What the second round showed of the first

Twenty-one of the first round's findings no longer show with their excuses lifted. Finding 18
(a peer counted current after an answer of which nothing was applied) was the reducer's: it
matched on the name of the field that differed and kept a history in which both sides agree;
the reducer now requires a line of the same shape. Three of the four findings both
implementations showed were the oracle's (a restore not completed after the skew override; a
world set back to an older build before it was brought to rest); they are corrected there.

## A defect of both implementations

**A restored site that had deregistered its peer stayed replaying for good.** A deregisters B,
is backed up, and is restored with a rejoin. Its read-only incarnation call went to B, which
still held A registered and answered; the restore took a mark for B's stream from the answer;
but A's loaded rows hold B deregistered, so by K-4 it pulls nothing from B. The mark could
never be reached, the restore was never refused, and no action of the contract got it out. The
product and the model did the same thing, so no comparison of the two could show it: the
invariant that a restore opens or is refused did.

*Ruling (K-4, I-6):* a restore or a seed load asks nothing of a peer that its loaded rows hold
deregistered and takes no mark from its answer; what the loaded rows themselves hold of a
stream is its mark still. A site so left with no peer restores as a site with no peer does.
Built in both, for every call a load makes. The history now ends open. Neighbouring cases,
each with a product test: the peer deregistered after the backup was taken (the site asks it,
replays and opens); the peer holding this site deregistered (K-4's refusal: opens degraded and
fenced until registered again, as built in P0-16); both holding each other deregistered (asks
nothing, opens unfenced).

## Rulings on the other findings

| No. | Ruling | Who changed |
|-----|--------|-------------|
| 29 | I-3: a site's copy of another site's row shows the incarnations it has learned are retired. | The model. |
| 46 | I-7: the mark of a restored site's own retired stream is what the loaded rows hold of it. | The model. |
| 1 again | T-5: a seeded site's adoption is stamped above the newest HLC the seed holds, whoever stamped it. | The model. |
| 39 | K-3: deleting a conversation removes its rows where they are held, and the removal is recorded. | The model. |
| 40 | X-3: the rule version held for a peer is its latest report, its own pull request included. | The model. |
| 42 | A forged copy at other coordinates of a creation with a random identifier is rejected as a fault. | The model. |
| 43 | D-7: a change buffered for skew has not reached the dependency check and lists nothing missing. | The model. |
| seed 62 | A forged change built from a stub made the model throw; it is judged as any received change. | The model. |
| 13 | T-8, new: a received change that raises only the logical counter does not change which origin the alert names. | The model. |
| 38 | The contract, new: the age in the figure of changes held back by a peer is K-2's wall-clock age. | Both: the product had used the storing time alone. |
| 34 | The override's alert holds the origin's site among its subjects. | The model. |
| 37 | X-7, new: an expunge that named several entities has no single audit target. | The model. |
| 33 | New: the changes of a site's initialisation carry no actor. | The model. |
| 44 | P-5, X-2, G-5: a page orphaned by its project's purge is live and not embeddable. | The model. |
| 45 | D-1, new: a local write that names an entity the site does not hold is refused as invalid. | The product: four writes were not checked. |

**Finding 45, as first ruled, was wrong.** The sentence refused every local write naming an
entity not held, and a message may draw on a purged source (X-7; cases C-065 and C-105): the
product's engineer found thirteen tests against it. As ruled now: an entity in the purge set is
not one the site does not hold; a prompt source, a citation, or the page or document of one,
that the site never held and has not purged, is refused; an audit event may name any entity
(X-9); the generation a citation names is not checked, being derived data.

**From the cross-check,** the model's tests run against the product: the model gave a
restored site no mark at all for the deregistered peer's stream, where I-7 gives it what the
loaded rows hold; and the model refused a citation whose generation the site did not hold.
Both ruled for the product.

## Tests

Twenty-six tests of the round through the contract, in
`tests/Alexandria.Replication.Tests/Model/`; all eighty-one model tests pass against both
implementations. Twenty-one tests of the product's own, twelve of which fail on the product as
it stood. The engine's test that depended on timing, which failed three times under load, is
made independent of it here (the fuzzer's engineer's change, brought over).

## Left open

- **Seen by the fuzzer and not yet reduced:** the two sites' copies of a site row differing in
  many histories with restores (finding 29's shape, probably); a restore's mark (46's shape);
  differences in derived embeddings, in content projections, in project policies and pages, and
  in the step a restore reports. For the third round.
- **The fuzzer's fixed seeds** are to be chosen again so that they hold restores and seeds;
  until then four of ten seeded faults are not found, and the fuzzer is not merged.
- The model's seed now carries its exporter's newest HLC so that the adoption is stamped above
  it; whether the product stamps the same is for the fuzzer to show.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product, the pull-request guard, and the
specification and model tests against the reference model.
