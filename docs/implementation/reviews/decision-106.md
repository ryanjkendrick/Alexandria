# Decision 106: a seed that opens over waiting changes

The record of the point P1A-0 carried into phase 1A as decision 105 (seed 103,109), from the owner's decision to the hosted
runs on the merged work. Written by the lead. Decision 106 itself is in [the decisions log](../decisions.md); the rule is in
I-7, I-10 and D-10 of [the convergence rules](../../architecture/convergence-rules.md), with cases C-145 to C-148.

## What was decided

A site seeded from an exporter that holds a change waiting for a missing dependency could never reach its mark: no seed from
that exporter brings what the change waits for. The owner decided, on 2026-12-21:

- **Open and report it.** The seed opens short of its mark and reports the waiting changes as lost history.
- **Open at once.** It opens as soon as the exporter's current incarnation says it holds the same changes waiting, without
  waiting for D-10's bound of 24 hours, and reports the loss itself when it opens.
- **Seeded sites only.** A restore from a backup that rejoins and is kept short in the same way still does not open; it is
  reported and seeded, and that seed opens.

Not decided, and left open: an operator's action to give up such changes; and what completes an exchange for K-4's fence while
a change waits.

## The reading, checked before it was written

A reviewer read the lead's account of the point against the rules before the decision row was written, and corrected it in
three places:

- A seed carries no log (N-4). The seeded site pulls the waiting change from its exporter in replay (D-7); decision 105's
  wording, that the seed carries the change, was loose, and decision 106 says so.
- A seed that cannot reach its exporter already opens (I-6, C-130). The new exception is for a seed that can.
- The exporter is itself a lagging site under D-10, and reports at its bound as any other.

The lead's first wording of I-7 was too strict: it would have kept a seed closed over an embedding set that waits for its
generation, which holds no watermark (D-5). It was corrected in a second commit on the rules' pull request, with a one-line
change to the model.

## The pull requests

| Pull request | What |
|---|---|
| [169](https://github.com/ryanjkendrick/Alexandria/pull/169) | the rules: I-7, I-10, D-10, cases C-145 to C-148, the decision row |
| [171](https://github.com/ryanjkendrick/Alexandria/pull/171) | the data model: the columns of `SiteState` the rule needs |
| [170](https://github.com/ryanjkendrick/Alexandria/pull/170) | the case tests, the model, and the fuzzer's first part |
| [172](https://github.com/ryanjkendrick/Alexandria/pull/172) | the product |
| [173](https://github.com/ryanjkendrick/Alexandria/pull/173) | the model tests no longer wait for the product |
| [174](https://github.com/ryanjkendrick/Alexandria/pull/174) | the fuzzer's second part, and the ledger's correction |

## What went wrong on the way

- **Pull request 170 failed its checks at first.** The model opened the seed and the product on that branch did not yet, so two
  planted tests and two fixed histories of the fuzzer failed. The fuzzer's first part rebuilt both histories on a restore from a
  backup, which behaves the same before and after the product's change, and the pull request then passed. The lesson: a change
  to the model that alters a state the fixed set rests on needs the fuzzer changed in the same pull request, in a form that
  holds both before and after the product lands, because the guard keeps the fuzzer's files out of the product's pull request.
- **A corner where product and model differed.** A change the seed opened over, which a purge then names while that purge waits
  in the buffer: the product reported it with the purge at once, the model at the bound. The lead ruled for the model from
  D-10's text ("after the same bound"); the product was changed and a test of two rows holds it.
- **A count quoted wrong.** The lead gave 2,271 tests for the replication project on `develop` before this work; it was 2,272.

## Verification

**From a clean build, at the product's change** (`1ecd586`; the tree that merged as pull request 172 is identical):

| Run | Result |
|---|---|
| restore, build, format check | clean |
| SQLite | Core 182; Infrastructure 123 and 9 skipped; Fuzzing 477; Replication 2,277 and 25 skipped; none failed |
| the model | 1,311 passed, none skipped |
| PostgreSQL 19, first run | 3,098 tests, 1 failed |
| PostgreSQL 19, second run, on a quiet machine | 3,098 tests, none skipped, none failed; Replication 2,302 in 53 min 47 s |

The 34 tests skipped on SQLite each need PostgreSQL, and each ran there.

**The one failure.** `DerivedDataTests.A_random_history_of_derived_data_delivered_in_random_orders_keeps_the_selection_and_the_rows_held_sound(seed: 1)`
lost its database to the time limit of the test host while another test waited, after 5 min 18 s; the replication project took
61 minutes in that run. The machine was probably not quiet. The class then passed three times alone, and the whole PostgreSQL
part passed on a quiet machine. Not explained further: the same project took 47 min 44 s before this work, with 31 fewer tests.

**The engineers' own checks.** The modeller removed each condition of the rule in the model in turn, and each removal failed at
least one test. The product engineer removed sixteen conditions in turn; fifteen were caught. The sixteenth is the check that
only a seed opens so: no test fails without it, because a backup has no exporter whose report it could match.

## Seed 103,109 in full, and three rulings

With the rule, the seed ends in a state where two sites can each only be seeded from the other. One site's current instance is
a restore from a backup, held in replay over lost history (C-148); it answers nobody. The other site was seeded from it, could
not reach it, and opened with what the restore had applied, which is less than the restore had received. An older instance of
the first site holds the rest and turns the seeded site away at the pruned-history check. Product and model agree throughout.
The fuzzer's ledger reported eight committed changes as not received while an instance that answers holds them.

The lead ruled, and no reviewer checked these readings:

1. **No change to the rule.** By I-6 a seed that cannot reach its exporter opens, and not degraded (C-130). An exporter that
   does not answer because it is itself held in replay is out of reach like any other; the rule does not ask why.
2. **The ledger was wrong to count the older instance as able to serve.** A change held where every instance of the other site
   that answers turns the judged instance away for pruned history is counted apart, only where the judged instance shows the
   alert of pruned history naming that site. Without the alert it stays a finding.
3. **The same count covers a change whose only answering holder is an older instance of the judged instance's own site.** Such
   a holder exchanges with no instance of its own site and can reach the judged instance only through those that turn it away.

The state is a concrete case of the open question above: with an operator's action to give up the change that waits for lost
history, the restore would reach its mark, open, and serve what it holds.

## Hosted runs on the merged work

Run at `a5f8eba`, the head of pull request 174:

| Seeds | Clean | Compared to the end |
|---|---|---|
| 100,001 to 100,600 | 600 of 600 | 600 |
| 101,001 to 101,600 | 600 of 600 | 600 |
| 102,001 to 102,600 | 600 of 600 | 600 |
| 103,001 to 103,600 | 600 of 600 | 600 |
| 104,001 to 104,600, not seen before | 590 of 600 | 595 |

All 129 seeded faults that run were found within their budget, the seven of decision 106 among them. The baseline of 182
histories was clean.

**The fresh range.** Ten seeds of 104,001 to 104,600 were not clean at first sight. None has been replayed locally, and none
is ruled on:

| Seed | First sight |
|---|---|
| 104,069 | product and model disagree at step 131 (what a pull delivered) |
| 104,149 | product and model disagree at step 168 (what a pull delivered) |
| 104,187 | product and model disagree at step 111 (the outcome of an action) |
| 104,192 | product and model disagree at step 169 (the alerts reported) |
| 104,585 | product and model disagree at step 174 (the outcome of an action) |
| 104,136 | ledger, product and model alike: a change not received while an instance that answers holds it |
| 104,295 | ledger, the product alone: the same |
| 104,311 | ledger, product and model alike: the same |
| 104,362 | the sites differ after settling in their audit events, and the ledger names rows removed where they were held |
| 104,509 | the sites differ after settling in their audit events, and a change stays buffered for clock skew at rest |

The rate is 10 in 600, against 5 and 8 in the two fresh ranges before it, and five of the ten are disagreements between product
and model, where the range before had none.

**Decision 106 brought none of them.** The same range was run at `93cc572`, the last commit before this work: 590 of 600
clean, 595 compared to the end, and the same ten seeds, each with the same findings at the same steps. They are defects that
were there before, found because the range is new, and are taken up as ordinary defects alongside phase 1A.

## Open

- **The ten seeds of the fresh range**, above: there before this work, not replayed locally, not ruled on.
- **Every report reads the buffer.** Each report of how far a site has received reads the whole table of buffered changes
  once, the answer to a pull among them, to name what waits. Not measured.
- **The size of a report is not bounded.** It names every change that waits for a missing dependency.
- **The replication project's time on PostgreSQL**, above.
- **Nothing tests that only a seed opens so** by removing the check; the direct tests hold the behaviour.
- **Not tested in the model:** a seed that holds both a waiting change and an embedding set that waits for its generation. The
  product has a direct test.
- **The fuzzer:** seed 103,109 was not reduced to a small history; the convergence point has no step that seeds a restore held
  over lost history; no test covers, on its own, the case where no instance of the other site answers.
- **The three rulings on seed 103,109** were not checked by a reviewer.
- **Independence.** The product engineer saw, in a diff, eight lines of fact strings of fixed histories and some file names
  from folders barred to that role, and opened none of the files. The modeller saw file names of product tests in a search.
  Neither changed what was written.
- The points P1A-0 left open, other than the one this decision settles, stand as [its record](P1A-0.md) lists them.
