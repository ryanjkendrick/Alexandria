# Review of step 2b of part B of decision 122

> **In one paragraph.** One reading by the adversarial reviewer of the product's part, the nine commits after
> `9c3142de` up to `0f31f190`, with decision 166 beside it. Every sentence of decisions 161 to 168 that the product
> owes was found built, and as its row says. One place of the product is wrong by the rules, and it is older than
> this change: an attempt at an adoption drops what the peer answered where another attempt has stopped the load at
> pruned history (1). The rest is what the tests let through: ten wrong products pass every test that was run on them
> (2 to 9), one of them under a test whose name says that it holds just that (2). The engineer's open point is
> settled by the rules as far as safety goes, and the product's choice is safe on both sides. The changed test of the
> product's own is right. Nothing is mended here.

Read against rows 142, 145 to 148, 150, 153 to 155, 157 and 161 to 168 of the ledger of decisions; rules T-4, T-5,
I-5 to I-7, I-9, I-10, P-9, D-10, X-3, K-1, K-2 and K-4; the data model's rows for `ReplicationPeer` and `SiteState`;
the brief; and the model, where the two sides could be compared. `SiteService.*` is in
`src/Alexandria.Replication/Sites`.

**How a wrong product was tried.** One alteration of the product's code at a time, or a few that touch different
things together, in a copy of the sources. Then 735 cases on SQLite: the 26 classes of `Spec/P1A-1` and the 20
classes of the product's direct tests that this change concerns. Of a group that failed, each alteration that no
failing test accounts for was run again with fewer beside it. Each survivor that is named as a finding has a *trial*:
a test written for this reading, which passes on the product as it is and fails on the altered one. The trials are
not kept; their histories are given so that they can be written again. At the end all the survivors named below were
put into one copy together, and that was run against the wider set (see "What was run").

## In short

| Asked | Word |
| --- | --- |
| 1. Decisions 161 to 168 and the brief | Built, and as the rows say, by reading. Gaps in the tests: 2 to 9 |
| 2. Decision 166 | As the row says. Pruning asks what it asked before |
| 3. The engineer's open point | Safe both ways. The rules settle the safety and not the record itself (11) |
| 4. The changed test, n101 | Right. No true test was bent |
| 5. The overload of `PullChanges` | The one caller that pulls passes the answer. Without it things wait, and nothing is unsafe |
| 6. The two baselines | They agree with each other and with the data model |
| 7. Transactions and races | In order, but for finding 1 |
| 8. The product's new tests | They hold what they say, but for the load of finding 2. Gaps: 3 to 9 |
| 9. The pending list | Nothing hidden that fails. One comment points at nothing, and the coverage document lags (13) |
| 10. Comments and `engine.md` | `engine.md` agrees with the code. Five comments do not (14) |

## The product

### 1. Certain: what the peer answers a load that another attempt has stopped is dropped

- **Rule:** K-4, rows 142 and 147 (1): a refusal as deregistered is recorded at any call, with its fence and its
  alert, whatever becomes of the attempt. I-10: the answer is compared with the site's log before anything else is
  asked. I-9: an instance that has stopped at pruned history "applies and records nothing more, but for a refusal
  that its peer gives it", and an answer under way "does nothing else, unless it shows that the instance has gone
  back".
- **Where:** `SiteService.Restore.cs` 1016 to 1019, `AdoptTransaction`. Two attempts to adopt one load run side by
  side, a start and a completion or two completions. Where the first adopted, the second records what it was told
  (990 to 1009). Where the first was stopped at pruned history before its adoption, the second returns at 1018 and
  looks at nothing.
- **How I know:** run. A backup is loaded whose clock is not corroborated, so that it has not adopted. Two
  completions ask; the first one's answer shows that the peer has pruned what the load needs, and stops it.

| The second one's call | Should be | Is |
| --- | --- | --- |
| is refused as deregistered | fence and alert | no fence, no alert |
| shows that the site has gone back | stopped as gone back | stopped at pruned history alone |
| is answered | the alert of an earlier refusal ends | it has ended, but by the first one's answer |

- **What it does:** the peer row that the stopped load leaves behind says that the peer still has the site
  registered, and the operator is not told otherwise. An instance that has gone back is reported as one whose peer
  has pruned, which has another remedy. By reading the model does it right (`SiteLogic.Restore.cs`, `TakeAnswer`:
  what is heard first, then the comparison, then the stop).
- **Age:** the lines are of 25 December, before this change. No case drives it.
- The check itself is not idle: without it the second attempt might adopt a restore that has stopped. No test tells
  whether it is there.

## What the tests let through

Each of these is right in the product today. A product that is wrong there passes every test that was run on it.

### 2. Certain: the load that says it has re-projected and has not

- **Rule:** P-9 and row 163: the load of a backup under another rule version computes the projections again, before
  the instance asks its peer anything or opens.
- **Where:** `SiteService.Restore.cs` 894 to 899. `RuleVersionDirectTests`,
  `A_load_under_another_rule_version_re_projects_before_it_asks_its_peer_and_before_it_opens`, looks at
  `ProjectionRuleVersion` alone. So does the specification's pair of tests, by what a later start does.
- **Wrong product:** the call of `Reprojection.Store` taken out and the version still written. The site opens on the
  projections of the old rules, and no later start puts them right, since the version says that it is done.
- **Trial:** a page's stored projection is made wrong before the backup, as `LongWorkTests` does it for a start. The
  backup is loaded on a build of rule version 2, rejoining and isolated. Afterwards the stored projections equal the
  computed ones.

### 3. Certain: a refusal met by a completion's call between the handshake and the row

- **Rule:** K-1 and row 162 (2): "A refusal that another exchange or call has met meanwhile stands ... and while its
  fence stands the transaction registers no peer."
- **Where:** `SiteService.Restore.cs` 395, `MarkDeregistered`, where the order of the exchanges is told of it.
  `PeersRowArrivesDirectTests` has the refusal in another exchange only.
- **Wrong product:** that line taken out. The fence falls and the alert ends by an answer that is older than the
  refusal, and the site writes as if its peer had it registered.
- **Trial:** a restore without the peer's row; a handshake is answered; the call of a completion is refused as
  deregistered; the batch of that handshake's pull brings the row. Fence and alert stand.

### 4. Certain: the row that leaves the buffer in the handshake's own transaction

- **Rule:** K-1, T-4, rows 146 (5) and 164 (1): the transaction that applies the row, a release from the buffer among
  them, judges the answer of the exchange that it belongs to.
- **Where:** `SiteService.Exchange.cs` 997, the call at the end of `PullerHandshake`. Every test brings the row by a
  batch.
- **Wrong product:** that call taken out. The row is there and nothing is lifted, ended, registered or recorded until
  the next exchange.
- **Trial:** the peer's clock runs an hour ahead, so its row waits for skew; the site is refused, as deregistered and
  as not registered; the hour passes, and the next handshake is answered. That handshake alone ends the refusal.
- The same call in `JudgePart` (247), for a later transaction of one judging, can be taken out as well. I found no
  history with two sites that reaches it: a purge has to leave the buffer before the row does, and the one stream
  that could bring it is the site's own, which is withheld until the row is there.

### 5. Certain: an older instance's answer counts as one answered since

- **Rule:** K-1 and row 162 (2): "Where another exchange has been answered since, whoever answered it, the
  transaction writes nothing of its own answer".
- **Where:** `SiteService.Exchange.cs` 868. The test of it, `The_row_registers_the_peer_...(since: AnotherAnswer)`,
  has the same instance answer twice.
- **Wrong product:** the order does not count an answer of an instance that the site knows by its kept reports to be
  an older one. The earlier pull is then recorded.
- **Trial:** a restore under the fence, with the peer yet to be registered; the current instance answers a handshake,
  then the older one answers another; the first one's batch brings the row. The new peer row names no pull; without
  the second answer it names one.

### 6. Certain: when the pull was that the row's transaction records, and whether it counts

- **Rule:** K-1: the answer "counts as of its handshake". Row 162 (2): with a later request of the peer "what it gave
  stands, its acknowledgement and its versions, and the pull is the exchange's".
- **Where:** `SiteService.Exchange.cs` 320 to 325. Three alterations pass:

| Wrong product | What it does |
| --- | --- |
| the running time is that of the batch and not of the handshake | a pull looks fresher to X-3 than it is, by as long as the batch took |
| the exchange's versions are written over those of a later request | retention reads versions that the peer has given up since |
| the pull never counts where versions stand, an acknowledgement beside them or not | a purge waits for one more exchange. Safe |

- **Trials:** the clocks go on by 20 seconds between handshake and batch, and the two times are compared with those
  of the handshake; an operator registers the peer in between and the peer asks, by its current instance (it counts)
  and by an older one under another rule version (those versions stand, and it does not count).

### 7. Certain: an enabling that finds the site opened meanwhile, and that it has gone back

- **Rule:** I-10 and row 164 (2): an answer that shows that the site has gone back stops it where it stands, also
  where another enabling has taken the site out of open isolated.
- **Where:** `SiteService.Restore.cs` 1062. `EnablingsSideBySideDirectTests` looks at the stop and not at where the
  site stands.
- **Wrong product:** the step set to replaying in every case. A site that is open then shows a replay that never
  ends.
- **Trial:** while the call of an enabling is under way, another enables the site, and in a second row a completion
  opens it; the first one's answer shows another change at the site's head. Mode and step are what they were before
  the answer, and the site has gone back.

### 8. Certain: an enabling judges no older instance by what was kept without the row

- **Rule:** I-7: a restore without the row knows an older instance by the reports that it has kept, and "an enabling
  knows none so: where the check refuses it, the site stays open isolated".
- **Where:** `SiteService.Restore.cs` 1101, `isRestore: false`, and the remark on `Unservable` (810 to 816).
- **Wrong product:** `isRestore: true`. The enabling goes ahead on an instance that has pruned what the site lacks.
- **Trial:** a site without the row has heard from the current instance that an older one is retired; its backup is
  opened isolated; the older instance answers the enabling's call and has pruned its own stream. Refused at pruned
  history, and still open isolated.

### 9. Certain: an answer to a call ends no alert of a refusal as not registered without the row

- **Rule:** K-1: until the site holds the row, no answer "ends the alert of a refusal as not registered", with two
  exceptions, neither of which is an answer to a call that goes well.
- **Where:** `SiteService.Restore.cs` 450, `Credited`. The tests without the row have that alert in exchanges only.
- **Wrong product:** any answer to a call is credited where no row is held.
- **Trial:** a registered site without the row is refused as not registered; its backup is restored, and the peer
  answers the call. The alert stands.

### 10. Certain, and small: what nothing outside shows

These pass as well, and I found no history in which the contract shows the difference. They are named so that nobody
looks for them again: the word of a peer never registered left on the state by the adoption that registers the peer;
the refusal of an earlier adoption left on the state where step 3 stops the load; a message that names no giver
credited to the giver of the last report; such a message taken to say that the peer is in reach again; the streams
not known at the peer left on the state by a registration again, where the heads go.

## Questions of the brief that want more than a line

### 11. Doubt: a pull recorded on a row that an operator registered in between (the open point)

**What the rules settle.** Beside an acknowledgement that the row shows to be an older instance's the last pull
counts no more, whoever answered it, and the next one brings its own (K-1, row 162 (5)). That is the product's case,
met one step later: the acknowledgement has gone with the row, and what is left are versions that may have been that
instance's. Not to let the pull count is what the rule asks of a pull recorded before.

**Whether it is safe.** No purge comes too early: retention asks for an acknowledgement of the current instance and
for a pull that counts, and the pull does not. None is held for ever: the next completed handshake of the current
instance writes all of the pull again, its versions and the incarnation that made it, and no later step empties it
but one of the three that should. The product is stricter than it need be where the versions came with a request that
was refused for them. That costs one exchange.

**What the rules do not settle.** Whether anything is recorded there at all. K-1 says that the answer is judged "as
K-4 judges one at a site that held the row when the exchange began". I ran that site beside it:

| The operator registers the peer after the handshake, and the batch follows | Pull on the peer's row |
| --- | --- |
| the site held the peer's `Site` row at the handshake | none |
| the batch brings the row, in the product | recorded, and it counts where the current instance has acknowledged since |
| the batch brings the row, in the model, by reading | none: it records only where that transaction registers the peer |

The product is the odd one. It is safe by reading: the heads are those of the handshake, and an acknowledgement can
only have come later. The contract cannot drive it, so the two sides will not be seen to differ. Row or code should
say which is meant.

### 12. Doubt: an upgrade between the handshake and the batch, in one process

Row 163 has a pull count only under the rule version it was answered under. A service that is stopped, given another
build and started again as the same object, while a pull is under way, records the pull afterwards as one that counts
(run). A process that is restarted cannot do so, since the order of the exchanges is new with it.
`SiteService.Upgrade` offers just this, and the simulator uses it. The model, by reading, does the same where that
transaction registers the peer.

### The other points

- **Orders of decision 165 (3).** Read at a load, a completion, an enabling, a start and a seed: gone back first,
  then pruned history, and only then the clock and the counter. As the row says at each.
- **Decision 168 (2).** Kept by what was received: an alteration that keeps it by the fence is told by
  `KeptWordTests` and by `PeerWordDirectTests`. So are a later word of an older instance, and a message that does not
  say from where the stream is served.
- **Decision 166.** Every record at the highest HLC is asked for acknowledgement and for its own age. One above what
  the site has written of its own stream, or received of another, passes none; a site with no peer goes by the age
  alone. Asking pruning the same question fails `Log_pruning_takes_the_row_of_a_copy_as_it_does_any_other`.
- **The changed test.** K-1: until the row is held no answer "lowers a mark (I-7)"; I-6 and decision 146: a mark
  whose giver has turned out to be an older instance is pending again. The test now expects the first after the
  handshake and the second after the pull. The model passes the changed test as well (run). That a mark does fall
  with the next report once the row is held is told elsewhere: cases of C-161 and C-199 fail where no mark ever
  falls, and the changed test itself fails where one falls too early.
- **`PullChanges`.** `SiteService.Pull` passes the answer, and so does the judging of the buffer. The override passes
  none, as it should. In the tests the simulator's host passes the last handshake's, and
  `ConcludesNothingDirectTests` none. A caller without it has the row and what it merges, and waits for its next
  exchange for the fence, the alert, the registration and the pull. That is safe. The public overload without the
  answer is easy to call by mistake, and nothing would tell.
- **The baselines.** One column and the order of the names, the same in both, and as the data model has them. Read
  only.
- **Locks.** Each step reads and writes under the exclusion in one transaction. The refusal as deregistered of an
  enabling is a transaction of its own before the enabling's, as row 162 (2) needs. Refused enablings store nothing,
  but for the stop and the end of an alert where pruned history refuses them.

### 13. Certain: the pending list

- Lines 98 and 99 of `tests/pending-cases.txt`: "The new clauses of C-161 came with part B of decision 122, below."
  There is nothing of part B below any more. Part A has a comment that says that both sides have followed; part B has
  none.
- `docs/implementation/contract-coverage.md` still calls the subjects of decisions 165 to 168 pending (1779, 2070,
  2111, 2162). None is.
- The same document (1010 to 1012) has the two subjects of decision 163, `pull-under-another-rule-version` and
  `loaded-under-another-rule-version`, become tests of C-075 once both sides have the moment. Both have it now. The
  comment of the pending list that said the same is gone with the lines, so that paragraph alone still says that this
  is owed.
- No line hid a failure: every case that the eighteen lines skipped ran and passed.
- `tests/Alexandria.Fuzzing` still has its allowances "Taken out by: decision 122, part B, step 2b", in seven files.
  While they stand the fuzzer excuses what the product should no longer do. By reading only.

### 14. Certain: comments that say what the code no longer does

| Where | What is not so |
| --- | --- |
| `SiteLocalRows.cs` 505, `LastSuccessIncarnation` | Does not say that it is emptied, which three places now do, nor what an empty one means |
| `SiteLocalRows.cs` 559, `LastReportedRuleVersion` | "the peer's current incarnation reported": they stand whoever gave them (row 162 (5)) |
| `SiteLocalRows.cs` 409, `OlderPeerAnswered` | "that this site knew to be an older one": without the row it goes by the kept reports (row 148 (1)) |
| `SiteService.Exchange.cs` 1035, `RecordAnswerWithoutPeerRow` | "an answer of the peer's current incarnation": any answer does it there |
| `ReportsOfAStopTests.cs` 47 | "The product has no such alert yet" |

`KeptWordTests.cs` 600 and `ForgedDeleteRecordTests.cs` 172 say "today" of what is now so for good. The data model's
row for `ReplicationPeer` names two cases in which `LastSuccessIncarnation` is emptied; the product has the third of
finding 11.

## What was run

All on SQLite, on the product, built with warnings as errors, in a copy of the sources.

| Run | Total | Failed |
| --- | --- | --- |
| `Spec/P1A-1` and 16 classes of direct tests, unaltered | 1,238 | 0 (10 skipped by the pending list) |
| The narrow set of 46 classes, unaltered | 735 | 0 |
| The narrow set, 22 runs over 49 alterations | 735 each | as given above |
| The trials of findings 2 to 9, unaltered | 16 | 0 |
| The same, on each altered product by itself | 8 to 24 each | those written for it, and where they were run too the three of the next row |
| The trials of findings 1, 11 and 12, unaltered | 9 | 3: two rows of finding 1, one of finding 12 |
| `FuzzerRound12Tests` on the model | 5 | 0 |
| **The ten wrong products of findings 2 to 9 in one copy**, on the wide set | 2,237 | **0** (10 skipped) |
| The survivors of finding 10 and the check of finding 1, with two more, in one copy, on the wide set | 2,237 | 6, all by the two more |
| The five classes of those six, without the two | 61 | 0 |

The wide set is all of `Spec/P1A-1`, all the product's direct tests, and `Spec/P0-12` and `Spec/P0-16`.

**Not run:** the whole replication project at the head, PostgreSQL, the fuzzing project, and the model's own tests.
**Not read:** the fuzzing project beyond its allowances, and the PostgreSQL side beyond its baseline.
