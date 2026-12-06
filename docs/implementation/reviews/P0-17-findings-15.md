# P0-17, sixteenth part: the fuzzer's fifteenth round, the first against decision 62's fixes

**State: open (pull request 91).** A fresh engineer (Opus, high) merged round fourteen's fixes into
the fuzzer and ran it. Every difference of round fourteen was gone at its history. Three surveys of
150 histories ran 446 clean and compared to their ends; the four that differed were one race. The
engineer then built 23 shapes the earlier rulings had asked for, 22 of which agreed, and reduced the
eight seeds that had been left. The lead ruled from the traces; a modeller and a product engineer
(Opus, medium) changed their sides, and each found, while there, something the fuzzer had not met.
The sentences are decisions 63 and 64.

The gate is not met. The fixed seeds ran clean and the planted-difference tests passed; every floor
was met, three of them only by fixed histories built to reach them; 27 of 28 seeded faults were
caught. The two timed runs were not made. **The fuzzer has not run against the fixes below**, and
the changes to the instrument that this round's rulings ask for are being made on its own branch.

## The model was wrong: seven

| Found | Rule | What changed in the model |
|---|---|---|
| l62, the whole history | I-9, K-2 | A job ran at an instance that had adopted no incarnation: the reconciler queued a revision for embedding, collection removed chunks, and retention and pruning stored the counter. No job runs there. |
| shape, an enable never adopted | the contract | The report of a refused `EnableReplication` named the incarnation the loaded rows held, at an instance that had adopted none. It names none. |
| the modeller, in that shape's trace | I-9 | An instance whose adoption was refused still pulled and applied, and took a forged delivery. It is out of reach, as the instance stopped by the pruned-history check before its adoption already was. |
| the modeller | the contract | An enable whose fresh adoption was refused left the instance in maintenance, refusing every write as not adopted, with each later completion reporting an uncorroborated clock whatever had refused it. A refused enable changes nothing: the instance stays opened isolated under its incarnation. |
| the modeller's test, against the product | T-5, new | An enable's fresh adoption was judged as after a reboot, and refused as uncorroborated at an instance that had run without a restart since its time was accepted. It is judged by the guard as a write of a running site is. |
| the same | the contract, new | The report of an enable refused at its fresh adoption said `Replaying` and no incarnation. It names the step the instance stays at, the refusal and the incarnation it keeps. |
| the product engineer's probe | I-9, I-7 | A restore stopped by the pruned-history check during its replay, after its adoption, still pulled and took a forged delivery. It is out of reach. |

## The product was wrong: three

| Found | Rule | What changed in the product |
|---|---|---|
| seed 268 | T-6, new | The audited override of T-6 ran at a replaying instance that its peer had refused as deregistered, and wrote its audit event. The check before it returned the first refusal that applied; maintenance ranked above the fence of K-4, and the override set that one result aside, so the fence beneath was never read. Both routes to the fence were passed over: the replay's pull and the load's read-only incarnation call. The override now lifts the refusal of maintenance and no other. A retired incarnation, the guard and an exhausted counter were refused already. |
| the engineer's probe | I-9, I-7 | A restore stopped by the pruned-history check during its replay still opened pulls and applied what they brought, and applied a forged delivery: the check for taking part in an exchange read only "has an incarnation" and "not opened isolated". It is out of reach as a puller and to a delivery, as it was as a responder. |
| the engineer's reading, then built | the contract, R-7 | A restore that opened degraded while fenced as deregistered wrote its own row again where the row was stale: that write judged the guard and no fence. It writes nothing where a write would be refused. |

## The fuzzer was wrong: five, four of them one cause

- **Identifiers minted in one millisecond.** Each instance of each world draws its version-7
  identifiers from its own seeded source, the two implementations draw in different numbers and
  orders, and so two identifiers of one millisecond fell in an order that was each world's own.
  Every rule that orders by identifier then gave each world its own answer: the order a pull takes
  incarnations in, the tie of two HLCs, the order of a project's pages in an expunge. Seeds 197,
  242, 221 and 297 and the surveys' one race are read as this; decision 52's fourth item and round
  fourteen's open order were the same. Ruled to be cured at the source: the fuzzer's worlds mint
  identifiers that order, within a millisecond, as they were minted. To be confirmed by running the
  histories again.
- **A tie that falls to a derived identifier** (seed 151). N-2 fixes the method by which a derived
  identifier is made and not its bytes, so the last element of P-8's tuple orders two
  configurations differently in the two worlds. Ruled: no comparison across the worlds there, and a
  check in each world against its own identifiers.

## Rulings and inferences that did not stand

- **"The model never stops there."** The fuzzer's engineer read seed 297 as a race in which the
  model could not stop an expunge after one page. The trace shows the model stopping after two
  purges under several schedules, as the product does; the two pages differ, because three pages
  created in one millisecond sort differently in the two worlds. The engineer's reading was the
  natural one from the oracle's message and was wrong.
- **What a refused enable leaves.** The lead ruled that a re-adoption refused at an enable is
  "reported by its own cause afterwards". The contract already said "A refused enable changes
  nothing", which the lead had not weighed: nothing is left pending to report. The modeller said
  so, as every ruling asks, and built to the contract.
- **A fault that cannot be observed.** The fault that drops the audit event of a stopped expunge
  was to be caught by a history. A stop is caused by the site beginning to refuse writes, and the
  event is written only where the refusal has ended again, which a race of two operations has no
  third event to bring about. It is withdrawn and replaced by one on the same path that a history
  observes.

## Settled without a change

- **A site that holds no row for its peer** raises no alert for pruned history or for a rule
  version, on both sides: the alert reads the peer's last report, which is kept with the peer's
  row. It is sent nothing across a gap meanwhile, and meets the check at the first exchange after
  it registers the peer.
- **An instance whose adoption was refused** took part in no exchange in the product already.
- **The fence of a refusal as deregistered carried through a restore**, opened degraded with no
  answer from the peer, and the same met by a refusal as not registered: both sides agree, as
  decision 62 ruled.
- **A forged change at the largest logical counter and a restart of a site with no peer:** both
  sides agree at the three shapes built. None reached the restart that T-5 leaves open.

## Open after this round

- **The fuzzer has not run against these fixes.** Its next turn merges them and runs the surveys,
  every fault and the two timed runs.
- **Shapes owed:** an exchange in each direction at a restore stopped by the pruned-history check
  during its replay; a fenced site's own row at its opening; an enable refused at its fresh
  adoption; the restart that T-5 leaves open, which the shape built for it did not reach.
- **Not tested on the model's side:** a fenced site's own row at its opening. The contract gives
  no route to a stale row there without a replay; the model's check was read and not run. The
  product's test makes the row stale by a write to the database.
- **Not ruled:** whether the exchange whose handshake shows pruned history to a replaying restore
  still fetches the peer's other streams. Both engineers left it as it was.
- **Carried:** a forged partial embedding set needs a kind of forgery the contract does not have.
  It is not added in this task and goes to the gate 0 report as not covered.
- **The fuzzer's own changes of this round** (an allowance at the convergence point where an
  acceptance of the skew cannot be stamped, a convergence point that lifts a fence at a site with
  no row for its peer, the order of an expunge's purges compared in full) have not been reviewed.

## Independence

The modeller ran one search that listed lines of the product's tests, a path the brief did not
exclude; no file there was opened. Neither engineer read the other side's code, and neither used
the shared stash. The lead reads both sides, and read the product's override before ruling on it.

## Verification

Before the pull request, from a clean checkout of the branch with the product's and the model's
changes together: the locked restore, the build with warnings as errors, the format check, the
whole suite on SQLite, the specification and model tests against the reference model, the guards,
and the whole suite on PostgreSQL 19 in a throwaway container. The figures are in the pull request.
