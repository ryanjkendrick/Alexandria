# P0-17, seventeenth part: the fuzzer's sixteenth round, the first against decision 65's fixes

**State: merged (pull request 94).** The fuzzer's engineer (Opus, high) merged round fifteen's fixes
into the fuzzer and ran it. Every difference of round fifteen was gone at its history. Three surveys
of 150 histories ran 450 clean and compared to their ends, all 28 seeded faults were caught, each by
what its entry names, and every floor was met. The engineer then built the shapes round fifteen had
left owed, and a probe of one history with one step added. Two of those differed, and one history
failed a check of the instrument's own in both worlds alike. The lead ruled from the traces, asked
for three shapes more, and ruled again; the modeller (Opus, medium) changed the model. The sentences
are decision 66. The product did not change.

The gate is not met. The two timed runs were not made, and **the fuzzer has not run against the
changes below**.

## The model was wrong: four

| Found | Rule | What changed in the model |
|---|---|---|
| shape, the flag set while the acceptance cannot be stamped | T-5, new | A site with no peer that could not stamp the event of its acceptance wrote that event in the first write it could stamp, whatever the operating system then reported. That write is judged as any write is: where the flag reports the clock synchronised then, the time is accepted on that report and no event is written. |
| a history with one completion added | T-5, I-7, K-1 | A restore whose adoption had been refused for the exhausted counter adopted at the next completion without the pruned-history check, after its peer had pruned what its replay needed. An adoption attempted again is the whole adoption: the check is made on what the peer answers then, and the restore stops there with no incarnation. An omission, as the modeller confirmed, and not a reading. |
| shape, the same at a site that has a peer | T-5, new | A write that looked at the flag, found it set and was then refused for the exhausted counter had accepted the time all the same, so a later write went through after the flag was cleared. A write refused for the exhausted counter accepts no time. The same held at a running site's fresh adoption. |
| the modeller, while there | the contract | A transaction that had begun and was then refused as invalid kept what it had appended, the counter alone being reset, so the acceptance's event could have been left in the log behind a refused write. The event is appended with the first change a transaction appends. |

## The product was wrong: none

## The fuzzer was wrong: one

- **The convergence point never attempted an adoption again.** It completed only instances that had
  an incarnation, so a restore whose adoption was refused for the counter stayed at its replay after
  the clock had moved, and both worlds failed the check on a restore left replaying. It now
  completes such a restore once the clock has moved since the refusal, as an operator would. A test
  of the instrument fails without the change. The history that showed it then showed the model's
  second row above.

## Corrections to round fifteen's record

- **"A peer registered meanwhile"** was left open as a case around decision 65. It cannot arise:
  registering a peer is itself a stamped write, and is refused for the exhausted counter in both
  worlds. Where the registration is the first write that can be stamped, both worlds agree.
- **The modeller's report of M23** said a refused write rolls back with its copy of the store. It
  does not, which is the fourth row above.

## Settled without a change

- **A restore stopped by the pruned-history check during its replay, after its adoption:** a pull
  by it and a pull from it find it out of reach, a forged delivery to it delivers nothing, and a
  write is refused for maintenance, in both worlds.
- **An enable refused at its fresh adoption by the guard:** both report the step the instance stays
  at and keep its incarnation; the next write is refused for the jumped clock and commits once the
  clock is put right.
- **The flag set at a refused write and cleared before the first write that can be stamped,** at a
  site with no peer: both write the acceptance's event first.
- **A fenced site's own row at an opening** could not be built as asked: the contract gives no
  route to a stale own row at a degraded opening while fenced. The nearest forms agree and write
  nothing at the opening.

## Open after this round

- **The fuzzer has not run against these changes.** Its next turn merges them, replays the shapes
  and histories above, and runs the surveys, every fault and the floors.
- **Not ruled.** A write refused for another reason than the counter (as forbidden, as invalid, as
  purged) at a site whose time awaits corroboration and whose flag is set: the model keeps the
  acceptance; what the product does was not run. Decision 66 names the counter only. A shape is
  owed.
- **Not ruled, and nothing found.** A seed's adoption attempted again makes no pruned-history
  check in the model, as a seed's first adoption makes none.
- **The model's tests of this round run on the model alone,** through the model's own hook, as
  decision 65's did. What the product does is held by the fuzzer's shapes, which are to become fixed
  histories of its suite. They sit in the round-fifteen file, whose setup they share.
- **Carried from round fifteen:** whether the exchange whose handshake shows pruned history to a
  replaying restore still fetches the peer's other streams; a forged partial embedding set, which
  goes to the gate 0 report as not covered; and the review of the fuzzer's own changes, which now
  include the convergence point's.

## Independence

The modeller read nothing of the product's code or tests. The lead reads both sides, and read the
product's guard and its stamping before ruling on the flag.

## Verification

Before the pull request, from a clean checkout of the branch: the locked restore, the build with
warnings as errors, the format check, the whole suite on SQLite, the specification and model tests
against the reference model, the guards, and the whole suite on PostgreSQL 19 in a throwaway
container. The figures are in the pull request.
