# P0-17, tenth part: the fuzzer's ninth round

**State: merged (pull request 69).** The fuzzer reduced and traced the ten differences its new
shapes had left (124 to 133); none collapsed into another. With every shape in play 66 of 150
histories ran clean, so the new ground is far from walked. Four more differences (134 to 137)
were seen and not reduced, and belong to the next round. The lead ruled from the histories, the
traces and the rules; the product's engineer (Opus, xhigh) and the modeller (Opus, high) changed
their sides, and each then read its own code against the rulings, which found five differences
that no history had reached. The sentences the rulings needed are decision 55.

## The product was wrong: two, both found by reading

| Found | Rule | What changed in the product |
|-------|------|-----------------------------|
| with 122 and 135 | the contract | The alert of a stub that no purge accounts for, and of a redaction that no expunge accounts for, was raised once for each stub and each message. It is raised once for each origin, holding every stub or message of that origin. |
| with 129 | G-5, G-6, new | Semantic activity had no term for the source, so a superseded or deleted source was reported as selected until the reconciler ran. A generation is semantically active in a space only while its source is embeddable there. The same core decides what chunk collection keeps. |

## The product's test adapter was wrong: one

| No. | Rule | What changed |
|-----|------|--------------|
| 132 | K-4, I-6 | A restore begun while its peer refused the site stayed pending for good. The restore logic was right. The adapter kept the link it was given when the restore began, which pointed at an instance of the peer that was later replaced; it now takes as its link the responder of each later pull that reached its peer. Nothing under `src` changed. |

## The model was wrong: fourteen

| No. | Rule | What changed in the model |
|-----|------|---------------------------|
| 124 | the data model, new | A seed carries rows. A row purged at the exporter before the export never reaches the seeded site, which records no removal for it; the model recorded one. |
| 125 | G-3 | The alert of two publications that differ is read from what the site holds, so pruning the changes does not end it. |
| 126 | the contract's order of judgement | A change buffered as unknown has not been judged for dependencies and lists none. |
| 127 | the contract | `SecondWrite` forges an operation that is not a creation; the model's forged change was one. |
| 128 | K-1 | The hold of a retired stream until the peer's cursor reaches the fence is for the peer's retired streams. The model applied it to the site's own, and so pruned nothing of it. |
| 129 | G-6, new | A generation was counted semantically active while its vectors were held, whatever its source, so the chunks of a superseded revision were never collected. |
| 130 | K-2, new | A delete record and an audit event are stored when applied; a change row when received. A delete that waited in the buffer aged from its arrival. |
| 131 | the contract | The marks of a restore are what the peer's answer said, whether or not the same answer retires the instance; the model showed none. |
| 133 | G-6, the data model | A seed carried chunks and vectors only for a source that was current and live. It carries them for each current source, live or not, and nothing of a superseded source. |
| 135 | the contract, new | The alert of a redaction that no expunge accounts for names the origin of the message's creation, one alert for each origin. |
| by reading | G-6 | Chunk collection left the vectors on the chunks it took. It takes them, each recorded as a removal of derived rows. |
| by reading | the contract | The alert of a rejected change ended when its row was pruned. It stands, read from what the site recorded at the rejection, and ends only when a change rejected as above a fence is later admitted. A seeded site starts with none. |
| by reading | G-6, new | The chunks of a deleted page's current revision were collected once aged. Lexical activity is over a current source, live or not: a delete ends full-text entries and vectors, not chunks. |
| by running | K-3 | The model's declared list of removals had drifted from what it records. The list now names what is recorded, and the model refuses a removal its list does not declare. |

## Three rulings of the lead that were corrected

- **133.** The lead ruled that a seed carries every chunk and vector its exporter holds. The
  product's engineer showed that the data model already said "for current sources only", and
  that the finding was narrower: current and not live. The ruling was withdrawn and the model,
  which had been changed to it, changed back.
- **Lexical activity.** The lead's sentence on 129 said both kinds of activity are over a source
  the site would serve. For the lexical kind that contradicted G-6's own last paragraph, which
  keeps the chunks of a deleted page's current revision. The product's engineer found it by
  running one test against both implementations.
- **128.** The lead guessed the cause from the trace and guessed wrong. The ruling carried the
  instruction that a side whose reason was another should change nothing and say so; the
  modeller did, and the ruling was made on the real reason.

A ruling made from a trace says so, and tells the side it goes against to report and not
comply when the code's reason is another. All three corrections came that way.

## What an attachment's deletion means

P-7's words allow two readings of an attachment whose page is deleted. The contract has one:
it is deleted, by its own registers or with its page. Both implementations follow it, so such
an attachment is not current, its chunks go once aged and do not travel in a seed, and it gets
them back by G-8 when its page is restored. An attachment in a deleted project stays current
and is not live, and its chunks are kept and travel. Decision 55 makes G-5 say so.

## A path no history can reach

The model records a removal when a stored embedding set from another hash leaves a chunk
uncovered. The modeller showed that no history reaches it: chunks are held only under the hash
their row records, every set stored carries one vector for each held chunk, everything that
changes the held text drops the generation's vectors, and no forgery alters a set's vectors.
The entry stays in the list. A history could reach it only through a new action of the
contract that delivers a set covering part of a generation.

## Independence

The first modeller of the round was stopped part-way through its third part, and a new one
finished from the uncommitted changes, judging each against the rulings. Three of the new
modeller's searches returned a few lines of the product's test adapter (an enumeration mapping,
field reads, a job dispatch), none bearing on its changes. It reported each, and from then on
searched only named files and its own folder.

## What waits for the next round

- **134.** An alert that no chunks are held under the recorded hash, raised by the model only.
- **136.** What the alert of a change buffered as unknown lists, against the report of a change
  waiting for an unknown purge.
- **137.** A restore left replaying in both implementations. One shape is an instance whose
  incarnation is retired by its peer's first answer, which can never open; the fuzzer's
  invariant should excuse that and nothing else.
- The fuzzer's fault list was not rerun in this round.

## Tests

Tests of the round through the contract, in `tests/Alexandria.Replication.Tests/Model/`, built
from the fuzzer's own histories and from the differences found by reading; all model tests pass
against both implementations. Tests of the product's own for 132 and for its two changes, each
failing on the product as it stood.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product, the pull-request guard, and the
specification and model tests against the reference model.
