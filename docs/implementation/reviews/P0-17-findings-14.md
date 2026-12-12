# P0-17, fifteenth part: the fuzzer's fourteenth round, after its first review

**State: merged (pull request 88).** Before this round the fuzzer itself was reviewed for the
first time, by a reviewer given the code and what to attack and none of the lead's conclusions
(Opus, xhigh). The review made ten findings against the instrument: floors counted on steps that
were never compared, races replayed on one schedule for the model, the dispositions of an
exchange of several streams not compared, lists compared without their order below the first
level, identifiers that paired by accident, and seeded faults caught by something other than what
each names. A new engineer (Opus, high) repaired it to the lead's ten rulings, and the repaired
instrument met what the old one had been hiding: about twenty differences in a round whose
predecessor ended with five. The lead ruled from the traces; two modellers and a product
engineer (Opus, high and medium) changed their sides. The sentences are decision 62.

The gate is not met. After the repair the twenty fixed seeds ran clean and to their ends, and the
planted-difference tests passed while the reviewer's mutant of the oracle failed. Three floors
stood at zero, 26 of 28 seeded faults were caught, and a long run of thirty minutes ran 60 of 72
histories clean. **The fuzzer has not run against the fixes below.**

## The model was wrong: fifteen

| Found | Rule | What changed in the model |
|---|---|---|
| r1-75 | the contract | A stopped expunge showed the HLC of its last change while refused. A refused write shows none; each change keeps its own. |
| r1-77 | X-7 | An expunge wrote its audit event at a site that had begun to refuse writes. The event is a write of its own after the purges: where the site refuses it, the purges stand, the refusal is reported and no event is written. |
| r5-93, l37 | D-1 | An update of a global setting, a project's model policy or a profile's access row was applied at a site that did not hold the row, and the creation that followed was superseded. It waits for the row, as every update did already for the other kinds. |
| seed 91 | T-5 | An acceptance of the skew whose audit event could not be stamped ended in an exception. It is refused read-only before it passes anything, by the one check that now serves every write. |
| c36 | X-8, N-4 | A conversation's flag was computed from the change log, so pruning removed it and a seeded site had none. What a flag reads of an audit event and of a message is kept when its change is pruned, and a seed carries it. |
| l62, two shapes | the contract | A load whose adoption was refused showed no restore step in its state. It shows the replaying step, as its report does, until an adoption succeeds. The lead's instruction of round thirteen had not named the step. |
| found by reading | X-9 | After a page was purged and pruning had taken the stub of its attachment's creation, a delete or restore of the attachment was refused as invalid. It is purged, naming the page. |
| l59, c101 | K-4 | A site with no row for its peer, fenced by a refusal as deregistered, ended the alert when an exchange completed and kept the fence. The fence lifts there as at any site. |
| c37 | N-3, D-7 | A received creation that moved only the recorded origin of a profile's access row, a credential's row or a site's own row was superseded. It has altered the row and is applied. The model now keeps those origins. |
| l20 | X-7, new | An expunge of several named entities purged them in the order named, and a page named with its project twice. The order is the rule's three classes, and an entity named twice is purged once. |
| l46 | I-7 | A captured mark left out every stream of which nothing had been received. It names every stream the site keeps a cursor for, at zero where nothing was received. |
| n61 | D-5 | A change released from the skew buffer that then waited for another buffered change was judged as soon as that change had left, ahead of changes released with it. It is judged at the end of the transaction. The same held at a batch and at an acceptance of the skew. |
| the modeller's reading | N-4 | A project's archived register, the origin of a setting's creation and the origin of a model profile's creation were read from the change log, and answered differently after pruning or at a seeded site. They are read from what the site holds. |
| shape s3 | K-4 | A restoring instance whose replay's pull was refused as not registered took the refusal for an answer: it ended the loaded alert of a refusal as deregistered and showed the alert of the new refusal at once. For such an instance the refusal is no answer. |
| the product engineer's question | the contract, new | A change that left skew deferral, waited and was stubbed by a purge in one transaction said it had not moved the clock. It did; and a change a purge has already made a no-op no longer moves it. |

## The product was wrong: three

| Found | Rule | What changed in the product |
|---|---|---|
| e53, n61 | T-3, the contract | The flag that says a delivered change moved the clock was computed from the reason its buffer row held when it was last judged. A change that left skew deferral, waited for a dependency and left the buffer in the same transaction said false. It says true. |
| the same, asked by the engineer | the contract, new | The same flag for a change stubbed by a purge after it left skew deferral in that transaction. |
| shape s3 | K-4 | An instance whose restore or seed load was not yet open recorded a refusal as not registered from its replay's pull as a running site does: it raised the alert and replaced what its loaded rows held of the peer's last answer. It records nothing; once open, it is a running site. |

## Rulings and inferences that did not stand

- **"Every seeded fault is caught."** The lead ruled that all 28 faults must be caught. One of the
  reviewer's own could not be: for content, deleted and delete-conflicted exclude each other, so
  the condition its patch drops is always true where it is read. The fuzzer's engineer showed it,
  the lead checked it in the code, and the fault is withdrawn and replaced by one a history can
  observe.
- **The review's cure for the dispositions of several streams** was to compare them as a
  multiset. The order is fixed by I-7 since decision 58, so they are compared in order; the
  oracle's reason for leaving it open was stale.
- **Why the model could not produce the stopped expunge.** The fuzzer's engineer inferred, and
  the lead repeated, that the model had no point between the last purge and the audit event where
  the other operation of a race could run. It had; it wrote the event at a site already refusing
  writes. The ruling stood on the rule's text; the inference was wrong.
- **Where the alert of shape s3 came from.** The lead ruled that the product raised it at the
  restore's read-only incarnation call. That call already records nothing: the alert came from the
  replay's pull. The product's engineer changed nothing and said so, as every ruling asks, and
  the lead ruled again from the right cause. The first ruling's note that the refusal was "an
  answer of another kind" at the restoring instance was wrong with it.
- **"In that exchange."** The lead's first words on the clock flag did not settle three further
  cases the product's engineer found. The contract now says the flag is of the transaction its
  entry comes from.

## Settled without a change

- **The order of the releases in n61** is the product's, which decision 59 already gave.
- **A change that leaves skew deferral in one transaction and the buffer in a later one** says it
  did not move the clock, on both sides: its move has no entry anywhere, as the moves of an
  acceptance of the skew have none.
- **The loaded alert of a refusal as deregistered at a restored instance in maintenance** is not
  shown on either side: the contract has it stand at an instance that is not in maintenance.
- **A forged change deferred for skew and then for a dependency that never arrives** takes the
  time of the acceptance as its time of receipt on both sides (D-10).

## Open after this round

- **The fuzzer has not run against these fixes**, and is on its own branch. Next it merges them,
  compares an expunge's purges in full order, and runs the surveys, every fault, the long run and
  the timed core again.
- **Not reduced or not run at its head:** seed 151 (a source's lexically active generation), and
  seven seeds that differed only in runs with an unrelated fault applied.
- **Shapes owed:** an instance that opens degraded with no answer from its peer while its loaded
  rows hold a fence; a forged change at the largest logical counter followed by a reboot of a site
  with no peer, which T-5 does not yet cover; a received change after a pruning for each of the
  three dispositions the model read from its log; `EnableReplication` refused as invalid on a load
  never adopted; a credential's row and a site's own row created at both sites; a forged partial
  embedding set, carried since round twelve.
- **A site with no row for its peer** records nothing of a refusal as not registered, of pruned
  history or of rule versions, on the model's side by its owner's reading. Round thirteen settled
  the first; the others have not been met by the fuzzer.
- **Tested on one path only:** the mark at zero (a seed), the order of judging (an exchange).
- **Five reductions ran out of time**, at 48, 72 and 91 steps and two smaller. All were ruled
  from their traces.

## Independence

The modeller of the second set ran two searches whose exclusion was wrong: one showed nothing of
the product's adapter, the other one line of it, the signature of a private helper. The product's
engineer ran two searches that did not exclude the reference model: one returned a count, the
other showed a few lines of four of its files, lists of released changes being collected. Neither
opened a file of the other side, and both reported it. The lead reads both sides, and read the
product's order of an expunge's purges before giving it as the rule's; the modeller was given the
rule's sentence and not the code.

## Verification

Before the pull request, from a clean checkout of the branch with the product's and the model's
changes together: the locked restore, the build with warnings as errors, the format check, the
whole suite on SQLite, the specification and model tests against the reference model, the guards,
and the whole suite on PostgreSQL 19 in a throwaway container. The figures are in the pull
request.
