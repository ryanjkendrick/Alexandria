# P0-17, eighth part: the fuzzer's seventh round

**State: merged (pull request 65).** With every excuse of the sixth round lifted, 132 of the
fuzzer's 150 random histories ran clean (16, 62, 89, 122, then 132), and the whole suite passed
with the fuzzer's new fixed seeds. Eight shapes differed. The lead ruled; the product's engineer
(Opus, xhigh) and the modeller (Sonnet, high) changed their sides. The sentences the rulings
needed are decision 53.

## The product was wrong: four

| No. | Rule | What changed in the product |
|-----|------|-----------------------------|
| 113 | P-9, new | A responder that refused a request for the rule version kept the caller's whole report, its acknowledgements among it. A message refused for the rule version now records the peer's rule versions and nothing else. |
| 116 | G-6 | A generation of a deleted page was reported as full-text indexed. Full-text entries are only those of a source that is current and live. |
| 114 | G-6, new | A site not yet told what it serves reported the vectors its seed carried as semantically active. Selection is only in a space the site serves; what such a site keeps is unchanged. |
| 115 | T-8 | A load named the site of its highest HLC whether or not that HLC was ahead of the wall clock; it names no one when it is not. |

## The model was wrong: six

| No. | Rule | What changed in the model |
|-----|------|---------------------------|
| 115 | T-8 | At a load the name is the site written in the highest HLC loaded; the model carried over what the earlier instance remembered. |
| 117 | X-5, K-3 | The vectors of a generation no longer semantically active are removed by the reconciler, with the removal recorded, so a purge before that run records them; the model dropped them at once and recorded nothing. |
| 118 | I-9 | A forged delivery to an instance that has adopted no incarnation delivers nothing. |
| 119 | D-4, the contract | A local publication of a set of another text is refused. |
| 120 | G-7 | A site embeds locally once the grace period has run or the origin is out of reach; the model waited for a condition of its own. |
| 113 | P-9 | Tests for the responder's direction; the model already had it. |

## A sentence of the lead's that was too short

The ruling on finding 110 gave G-7 as "waits only while the origin serves the space, has been
reached within the timeout, and the grace period has not run". G-7 also says a source is
embedded locally "once its origin's backlog has passed it". The modeller dropped its own
condition for that to match the ruling. The product's engineer then showed the product has no
separate condition either: its grace period runs from when the site first held the source's
lexically active generation, which is its reading of the backlog having passed. The two agree,
and the sentence stands.

## Noted

- The read-only incarnation call of a restore carries no rule versions, so a load merges the
  incarnations of a peer it would refuse to replicate with. For the restore tool of phase 1A.
- Phase 0 has no search. The text of a deleted page stays stored at both sites until the page
  is purged, as designed; the product's engineer pinned that, and that an expunge removes it.
- A harness warning fired on the fuzzer's engineer for removing tests. The lead read the
  change: it emptied the list of excused disagreements and removed the skips of the sixth
  round, as it had been told to, which makes the fuzzer compare more.
- The product's engineer disclosed that a text search of the test tree returned matching lines
  from files of the reference model, which it may not read; it opened none.

## Tests

Tests of the round through the contract, in `tests/Alexandria.Replication.Tests/Model/`; all
model tests pass against both implementations. Tests of the product's own for each of its four
findings, failing on the product as it stood.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product, the pull-request guard, and the
specification and model tests against the reference model.
