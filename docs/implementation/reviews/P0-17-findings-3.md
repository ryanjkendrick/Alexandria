# P0-17, fourth part: the fuzzer's third round

**State: merged (pull request 61).** With the second round's fixes in and its excuses lifted,
the fuzzer found seventeen shapes of difference in 150 random histories, and confirmed that the
defect both implementations had shared (a restore left replaying for good) now ends open in
both. The lead ruled; the product's engineer (Opus, xhigh) and the modeller (Sonnet, high)
changed their sides. The sentences the rulings needed are decision 49, in pull request 59. The
fuzzer itself is still not in this pull request.

## The model was wrong: eleven

| No. | Rule | What changed in the model |
|-----|------|---------------------------|
| 49 | K-4 | The alert of a peer below the minimum rule version is dropped when the peer is deregistered. |
| 51 | R-1 (decision 47) | An update that sets no field writes nothing, in each of seven handlers. |
| 53 | P-6 | A membership, a policy entry and a label assignment naming a deleted project are refused. |
| 54 | X-3 | Any change buffered from the peer, but a set waiting under step 9, makes the peer not current. |
| 57 | D-7 | A received creation of a policy row that raises a register's HLC is applied. |
| 58 | the contract | A forged copy of a purge made the model throw; it is judged as any received change. |
| 60, 62 | I-6, I-7 | An isolated restore asks no peer, captures no mark, and completes as opened isolated. |
| 61 | X-5, K-3 | A page's purge records the removal of its generations and their chunks under the page's purge. |
| 59 | the restore steps | The pruned-history check comes before the adoption writes anything: a refused restore has adopted nothing. |
| 50 | the contract | The figure of changes held back by a peer counted rows a fence was keeping; it counts the rows the peer's report has not reached. |

Three of these were rulings of earlier rounds that the model had met in one handler and not in
its neighbours (the empty update, the exception on a forged input, the write into a deleted
project). The modeller went through every handler each sentence covers; the lists are in its
report. Finding 55 (a deregistered peer catching up after pruning) it could not reproduce: in
its history the model already refuses. The fuzzer checks it again.

## The product was wrong: two

| No. | Rule | What changed in the product |
|-----|------|-----------------------------|
| 52 | P-5, P-4 | After a head was expunged, a delete recorded the stub among the heads it observed. The one place that built the revision graph by hand now reads it as the projections do, and a stub is transparent. Every other reader of heads was checked and was right. |
| 59 | the contract | Exporting a seed from a site with no incarnation threw. The product refuses it as not adopted. Every action of the contract was run on an instance loaded and not adopted, and on one refused by the pruned-history check: each gives an outcome or a refusal. |

The contract's seed export cannot carry a refusal, so it now says that exporting is defined
only for an instance that has adopted an incarnation.

## Ruled between them, and where the contract was silent

| No. | Ruling | Who changed |
|-----|--------|-------------|
| 47 | R-7, new: the changes of an adoption, its audit event included, carry no actor. | The model. |
| 48 | G-6: a restored site serves what its backup says it served; the contract's text on setting a role, which said otherwise, is corrected. | The model and the contract. |
| 56 | New: every forged change has coordinates of its own; a second write is forged only from a creation of user history. | The model and the contract. |
| 63 | Two sites restored at once, one isolated and one rejoining, wait on each other: the known limit of the backup document, for the restore tool of phase 1A and for gate 0. | Nobody: the fuzzer leaves the shape out by name. |

## Tests

Tests of the round through the contract, in `tests/Alexandria.Replication.Tests/Model/`, one
for each finding the contract can observe; all model tests pass against both implementations.
Tests of the product's own for its two findings, failing on the product as it stood, and one
for each of nine behaviours the rulings confirmed and nothing had pinned.

## Noted

- The modeller ran a command to list the production source folder, which it may not read. The
  permission check refused it and nothing ran.
- Sixteen of the fuzzer's 150 histories ran clean in this round. Its fixed seeds, its seeded
  faults and its floors are still those of the first round, and it is not merged.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product, the pull-request guard, and the
specification and model tests against the reference model.
