# P0-17, eighteenth part: the fuzzer's seventeenth round, around a write that changes nothing

**State: merged (pull request 98).** The fuzzer's engineer (Opus, high) ran against round sixteen's
model changes. Every history that had differed was clean, three surveys of 150 histories ran 450
clean, all 28 seeded faults were caught and every floor was met. The engineer then built the shape
that round had left owed, and it differed. Each ruling after that left a neighbouring case open, and
the shape built for it differed in turn: five turns of the fuzzer, each replaying everything before
it clean and each finding something more. The lead ruled from the traces after reading both sides;
the sentences are decisions 67, 68 and 69. The modeller (Opus, medium) changed the model, and a
product engineer (Opus, xhigh) the product.

After the last of those changes the fuzzer replayed all 28 shapes of the round, each clean and
compared to its end. Three surveys of 150 histories (seeds 1 to 150, nothing excused) ran 450
clean. The baseline found nothing, and all 28 seeded faults were caught, each by what its entry
names and each by the seed or history that caught it in round sixteen. Every counter reaches its
floor. The fuzzer is on its own branch and is not in this pull request.

## The model was wrong: ten

| Found | Rule | What changed in the model |
|---|---|---|
| shape, a write refused as invalid at a site with a peer whose time awaits and whose flag is set | T-5, decision 67 | The look a write makes on its way in accepted the time, and nothing took that back when the write was then refused. A write that ends refused, for any reason and at whatever point of it, rolls back whole. |
| shape, an update that sets no field at the same site | T-5, decision 68 | A write that committed no change kept the time its look had accepted. It keeps what else it does (an idempotent creation's answer, chunks held) and its acceptance is put back as it was. |
| shape, the same update at a site with no peer whose acceptance is owed | T-5, decision 68 | The owed acceptance was settled only at a transaction's first appended change, so the event waited for the next write that changed something. A write that changes nothing else now writes the event as its only change, in a stamp of its own. |
| shape, the opening of a restore whose own row is fresh | T-5, R-7, under the text | The opening looked at the clock, and accepted on the flag, before it found it had nothing to write. It judges the row's freshness first; where the row is written, that write is judged as any write is. |
| shape, an instance in maintenance restarted in a world with no peer | T-5, decision 69 | It accepted the time at that start and wrote the event, where no write is allowed. It now leaves the acceptance owed; a local write, an adoption, the own-row write of an opening and the retention job's purge each settle it, the event first. |
| a second SetCredential on one user | D-1, decision 69 | The update of a credential listed the principal again, as its creation does. It lists nothing. |
| the modeller, looking for the same | D-1, decision 69 | The update of a project's policy listed its project again, and the update of a profile's access restriction its profile. They list only a default profile newly named, or nothing. |
| the product's engineer, going through every update | D-1, D-7, decision 69 | Every later write to a relation row listed what the row relates. The write that creates the row lists it; a later write lists nothing. |
| the modeller, while there | D-1 | A later relation write arriving where its row was absent was applied, and created the row from its body. It now waits for the row, named as missing. |
| shape, an expunge as the first write of a site that owes its acceptance | the contract | The expunge's outcome left out the acceptance's event its first purge had written. Each purge step reports every change of its transaction, in order. |

One more, older than this round and found by a shape built for it:

| Found | Rule | What changed in the model |
|---|---|---|
| shape, an isolated restore adopted at a second attempt | I-7, decision 66 | The second attempt kept the high-water mark the adoption captured from the loaded rows, left the pending mark set and did not mark the restore isolated. It now leaves what a first attempt leaves. An omission, as the modeller confirmed. |

## The product was wrong: three

| Found | Rule | What changed in the product |
|---|---|---|
| shapes, a label that is there and a generation already published, at a site with no peer whose acceptance is owed | T-5, decision 68 | The two writes decided whether to commit from what they wrote themselves, not from what their transaction logged, and so rolled the acceptance's event back; the other writes that can end empty kept it. A transaction that carries the event now commits whatever the write decides for itself, in one place, so the rule holds by construction. What is not a write keeps nothing, the event included: the check that begins an expunge, the check of a conversations request, and a pass of the retention job that finds nothing to purge. |
| the modeller's tests of the two updates | D-1, decision 69 | The update of a project's policy listed its project again and the update of a profile's access restriction its profile, though the update of a credential listed nothing. They list only what they newly name. |
| the engineer, going through every update | D-1, D-7, decision 69 | Every later write to a relation row listed what the row relates. As in the model. |

A site with a peer is not touched by the first: the guard never gives the no-peer verdict there.
Nothing a receiver does changes with the second and third: an update already waited for its row.

## The fuzzer was wrong: none

The instrument changed at the lead's asking. The fixed seeds and histories took 279 to 292 s
against 300 s. Seeds 21 and 125 left the fixed set, neither the first finder of a fault, both still
in the surveys' range; `d4-stub` and `g8-chunks` hold the two floors each seed held alone, and
`floors17` restores seven counters the two seeds had kept above their floors. With the shapes of
this round that became fixed histories, the fixed set is 18 seeds and 22 histories, and it ran
in 260 s, possibly under load.

## Corrections

- **Decision 68's row** says the opening of a restore is not a write and is not touched. Decision
  69 then rules it: an opening looks at the clock only where it writes its own row.
- **Rules pull request 97, as first amended,** said no other update lists what its creation did.
  The product's engineer found the relation rows; the third commit of that pull request says so.
- **The product's first fix** made a retention pass with nothing to purge write the acceptance's
  event. Ruled under decision 68's words, "the first write it can stamp": a pass that finds nothing
  to do is not a write. The fix was narrowed before it left its branch.

## Settled without a change

- **A write refused as invalid at a site with no peer whose acceptance is owed:** neither accepts
  at the refused write, and both write the event first in the next.
- **An update that sets no field at that site with the flag set, then cleared:** no event is owed
  on the flag and the write changes nothing, so neither accepts; both write the event first in the
  next write.
- **Nine kinds of write that change nothing, at a site with a peer:** none accepts, in both.
  Setting a credential's enablement, a project's policy or a profile's access to the value it has
  is not such a write in either: each commits a change.
- **A retention pass at a site with no peer that owes its acceptance:** with nothing to purge
  neither writes or accepts; with something to purge both write the event first in the purge's
  transaction.
- **An expunge refused part-way with the peer out of reach** cannot be built: clearing the flag
  during an expunge refuses nothing, and the one route to a later step refused reaches the peer.
  The nearest form agrees.
- **A seed whose adoption is refused for the counter, its peer then pruning:** agrees, and the
  pruned-history check is not reached in any of three forms.
- **An adoption as the first write of a restored instance in a world with no peer:** neither
  writes the no-peer event; the adoption begins a new incarnation and accepts the time itself.
- **A later relation write arriving where its row is absent,** after the model's change: both
  buffer it for the row and apply it when the creation arrives.

## Open after this round

- **The two timed runs have not been made.**
- **What the surveys cannot reach.** The generator, unchanged, never draws over seeds 1 to 150 a
  second SetCredential on one user, nor a second write to a membership, a group membership, a label
  assignment or a role. The fixed histories and the shapes hold those cases, and the two worlds'
  own tests.
- **Covered in the model's code and not by a test:** an owed acceptance settled by an adoption or
  by the own-row write of an opening. The contract does not reach either with the acceptance owed.
- **Noticed by the product's engineer, not changed:** the writes that commit on what the
  transaction logged no longer need to say so, the event being kept in one place; and a job's
  report does not carry the changes a retention pass wrote.
- **Carried:** the review of the fuzzer's own changes, which now include this round's fixed set;
  whether the exchange whose handshake shows pruned history to a replaying restore still fetches
  the peer's other streams; a forged partial embedding set, which goes to the gate 0 report as not
  covered.

## Independence

The modeller read nothing of the product's code or tests, and the product's engineer nothing of
the reference model or the fuzzer. Each found a case in the other's world by looking for a pattern
in its own, and the lead carried it across. The lead reads both sides, and read the product's
local write, its stamped writer, its start and its restore before ruling.

## Verification

Before the pull request, from a clean checkout of the branch: the locked restore, the build with
warnings as errors, the format check, the whole suite on SQLite, the specification and model tests
against the reference model, the guards, and the whole suite on PostgreSQL 19 in a throwaway
container. The figures are in the pull request.
