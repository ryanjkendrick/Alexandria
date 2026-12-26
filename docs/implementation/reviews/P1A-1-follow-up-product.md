# Review of the product's part of the P1A-1 follow-up

> **What became of this review.** One reading by the adversarial reviewer, of the product's part of the
> follow-up to P1A-1 (decisions 126 to 141) together with the model and the specification tests, with runs
> on SQLite. It found no fault that loses a change, gives one two turns, moves a watermark too far or lets
> the sites end apart.
>
> *Mended in the product* (`d0382ed`, `999584d`): finding 1 in the host, for the four kinds C-058 takes;
> finding 3, since X-4 already says "alone", with the review's history as a test; findings 5 (a), 6, 7 and 8;
> and finding 12, whose query no PostgreSQL server has yet planned or run. The replication had no log
> before findings 5 (a) and 8: it now has one, with two events.
>
> *Mended in the model* (its fourth round): finding 4, where the product follows the text of D-4 and D-5
> and the model did not, the model's side of finding 3, and the model's side of finding 1.
>
> *Run since.* Finding 2: every test project ran from clean on a PostgreSQL 19 server at `b80671b`, the
> migration tests of decision 133 and the query of finding 12 among them. All passed but one test of the
> model, which could not connect to the server; its class passed when run again alone.
>
> *Later.* Three sentences are owed to the rules and wait for the next change of them: one in D-5 on the
> turn of a set that waits for a generation (findings 3 and 4), "of the store" in T-6 (finding 5 (b)), and
> one in G-8 on a seed's generation whose only chunk is null (finding 10). Finding 9 joins the note for the
> package that brings R-9. Findings 11 and 13 are cost and are not mended here: 11 was so before this work,
> and 13, a release with no purge in it being one transaction with no bound, needs a ruling of its own.

Read against decisions 126 to 141 and the rules they change, together with the model and the specification tests.

**Outcome.** No fault found that loses a change, gives one two turns, moves a watermark too far or lets the sites end apart. Two things before the merge (1 finding, 1 check not yet made); eleven that may follow.

## What was run

All on SQLite in memory, at `5d45d05`, each under a hard time limit.

| Run | Result |
| --- | --- |
| `Spec.P1A_1`, the whole folder | 487 passed, 10 skipped, 0 failed |
| The changed or new product classes: JudgingParts, NullEntries, DerivedFault, CreatedRegisters, UnnamedSender, FuzzerRound4, 5 and 14, ExchangeTests | 85 passed, 0 skipped, 0 failed |
| `MigrateSqliteTests` | 23 passed |
| `RefusedTextTests` | 2 passed |
| Throwaway tests for findings 3 and 4 (product, and the model with the provider set to `reference`) | results in the findings |
| Throwaway measurements for findings 11 to 13 | results in the findings |

The throwaway tests are deleted, no tracked file was changed, and the worktree is clean. Two slips: one throwaway test ran for some seconds beside my own measurement run, because that run was moved to the background; and I stopped one of my own measurement runs, by its process ids, because it took too long. The fuzzing runs on the machine were not touched, and they make the times below rough.

**Not done.** Nothing on PostgreSQL. The whole test project was not run. "Read only" below means no run shows it.

---

## Before the merge

### 1. The product host's `SecondWrite` forgery no longer writes other content, so C-058 asks less

- **Where:** `tests/Alexandria.Simulation/Product/ProductSite.Exchange.cs:284`; the test is `Spec/P0-9/HistoryTests.cs:19-47`.
- **Against:** the contract, `Actions.World.cs` on `SecondWrite`: "writing **other content** to the row the original created". The model alters the member `Content` where the row's kind has one (`SiteLogic.Forging.cs:82-88`), and otherwise sends the original payload as well.
- **What goes wrong:** the host changes only the operation and sends the original payload. C-058 says "rejected **and the row is unchanged**". A product that rejected the change and wrote it to the row all the same would write the values the row already has, and the test would pass. The half about the disposition still holds.
- **Also uses the forgery:** `ApplyTests.cs:214` and `SeedCatchUpTests.cs:70` ask for the disposition alone and lose nothing. `RejectionReasonsTests.cs:101` and `ServedRejectionTests.cs:48` forge from another revision's change, so their content differs already.
- **Sure:** certain of the code; read only.
- **Mend:** alter one text member of the payload in the host, so that the payload keeps the form of the creation and says something else, for each of the four kinds that C-058 takes (revision, message, audit event, document version). The model needs the same for the kinds without `Content`. No test changes.

### 2. The question of decision 133 has not run on a PostgreSQL server (a check, not a fault)

- **Where:** `Persistence/Migrations/PostgreSqlDatabase.cs:24-31`; `OnPostgreSql/MigrateOnPostgreSqlTests.cs`.
- **By reading it is right:** it counts tables, partitioned tables, foreign tables, views and materialised views, and leaves out the server's schemas, what extensions brought, and the framework's own history. The test on the query's text shows only that the provider can translate it, not that a server accepts the comparison with a column of type `"char"` or gives the right answer.
- **What it needs:** the migration tests on a server once, the changed lock-timeout test among them, before the merge.
- **The lock-timeout test keeps its point:** the history exists and is empty, a reader withholds the lock, and the migration must fail on the lock timeout. Its old start, an emptied history beside existing tables, is now refused by decision 133, so it had to change.
- **A nit that may stay:** another session's temporary tables would count as tables (schemas `pg_temp_n`), where the history holds no migration.

---

## May follow

### 3. A purge can share its transaction with an embedding set that had its turn before it

- **Where:** `Apply/Receiver.cs:211-216` and `:221`; reached from `JudgingPart.cs`.
- **Against:** X-4 and decision 139: what was released before the purge is committed first, "then the purge **alone**, with what waited only for the entity it puts in the purge set".
- **What goes wrong:** at its turn a set that waits for a generation is only noted (`_setsHadTheirTurn`), and `_altered` stays false. The purge after it therefore counts as the first thing in the transaction, is taken, and the set is judged after it in the same transaction.
- **History:** the buffer holds, in order, purge 1, a set waiting for its generation, purge 2, the purges waiting as unknown. The site retires the set's space, so the set can be judged (D-4 step 3). The build is upgraded, and one handshake follows. It needs a part in which nothing else altered anything, so it is rare.
- **Shown by a run:** stopped at the moment the set is settled, purge 1 is applied, the set is discarded at step 3, and purge 2 is **applied already**. By the rule purge 2 still waits there.
- **Harm:** the boundary of a transaction, and at most the recorded disposition. No convergence is lost.
- **Mend:** end the part before a released purge also when `_setsHadTheirTurn` is not empty. The purge is then at the head of the next part, so the loop goes on. Settle it together with finding 4.

### 4. Product and model judge waiting sets at different moments, and record different dispositions

- **Where:** the model's `JudgeWhatWaited` calls `RetryAwaiting` for **every** waiting set at the end of every transaction (`SiteLogic.Judging.cs:161`, `SiteLogic.Derived.cs:753`). The product judges a set at its turn, or when a generation of its source is published, embedded or collected (`Receiver.cs:303`).
- **Against:** D-5 ("Each change has one turn in that order") and D-4 ("judged again whenever a generation of that source is published, embedded or collected"). The product follows the text; the model judges more often and ahead of the turn.
- **History a, shown by a run on both:** the buffer holds a purge of a page, waiting as unknown, and after it a set on that page's revision, waiting for its generation. The space is retired, the build upgraded, and one handshake follows. Product: the set is `NoOpPurged`. Model: `Discarded(step 3)`. The difference is in the log for good.
- **History b, shown by a run on both:** a set waits, and a batch brings a later revision of its source. After the pull the product still holds the set and the model has discarded it at step 4. After the next handshake they agree.
- **Harm:** none at a site. But the fuzzer's list says that no excuse stands, so it will report either history when it draws one.
- **Mend:** in the model, give a waiting set its turn and otherwise judge it only on the three events of D-4. One sentence in D-5 would settle it: a set that waits for a generation has its turn like any other change, and is judged at the end of the part in which that turn came.

### 5. The override's answer after a later part fails

- **Where:** `Sites/SiteService.Skew.cs:54-57` and `:81`.
- **Against:** T-6: a failure after the first transaction is no refusal, and the answer is that the changes were accepted and how many are still deferred.
- **What is right:** the event and the raised clock stand, the count is of what the buffer holds, and a cancellation or a stop is let out. That agrees with C-179 and C-180 and with the model.
- **Two gaps:** (a) the failure of the store is dropped without a line in the log, so an operator sees a count and no cause; (b) a failure that is not of the store comes out as an exception, though the acceptance is committed. T-6 says "a failure" and does not limit it to the store.
- **Sure:** read only. Whether (b) is a fault is a matter of reading; a fault of the code is arguably better loud.
- **Mend:** log the failure in (a). For (b), one clause in T-6 that says "of the store".

### 6. The flag "moved the clock" is asked for its true case on one route of three

- **Where:** `Product/FuzzerRound14Tests.cs`; the new test is in `Product/ExchangeTests.Skew.cs`.
- **What changed:** the new expectations are right under decision 139: the flag is of the transaction the entry comes from, and the purge has its own. But the old theory asked for "true" on the override's and the batch's routes as well, and the new test asks for it at the handshake only.
- **Sure:** read only. The risk is low, since all three routes share the code in `Receiver`.
- **Mend:** make the new test a theory over the three routes.
- `FuzzerRound4Tests` and `FuzzerRound5Tests` keep their point, the tie broken by the site's identifier. They now give a value at the creation because nobody writes the register otherwise (decision 130).

### 7. A local publication of embeddings is held to the generation's root, not to the source's

- **Where:** `Sites/Writes.Derived.cs:340`.
- **Against:** D-7 (decisions 136 and 140): what gives another page or document "than its source has". The rule for a received set and the model both ask the source's row.
- **When it matters:** only where the site holds a generation row with a wrong root, which a loaded seed could bring, since its rows are not checked for that.
- **Sure:** read only. **Mend:** ask the source's row, as `EmbeddingSetRule.Refuses` does.

### 8. The names of a seed's faulty chunk sets can be lost

- **Where:** `Sites/SiteService.Seed.cs:151-152`.
- **What goes wrong:** the load commits, and then the adoption runs. If the adoption throws or the process stops there, `ChunkSetsAtFault` is returned to nobody and is stored nowhere. The site still knows that it lacks the chunks and fetches them, so G-8 holds; only the word that they were at fault is gone.
- **Sure:** read only. **Mend:** a line in the product's log as the load commits.

### 9. Half a surrogate pair is caught by the JSON reader before `RefusedText` is asked

- **Where:** the reading of a seed, a served chunk set and a publication's payload.
- **What goes wrong:** the reader fails on such an escape. A publication then waits as unknown, a served answer counts as unreadable, and a seed cannot be read at all, where R-9 and G-8 would name the one generation. In practice `RefusedText` works for U+0000 alone on these routes.
- **Known in part:** the brief says so of a publication and leaves it to the package that brings R-9. The seed and the served set belong in the same note.
- **Sure:** read only. No correct site writes one.

### 10. A seed's generation whose only chunk is null is not named (the engineer's own limit)

- **Judged:** not against G-8 or C-170. Nothing wrong is stored, and the generation is held as lacking its chunks and gets them back. A null row names no generation, so the file cannot be told from one whose exporter did not hold the chunks.
- **Mend:** one sentence in G-8 saying so.

### 11. Cost: what a stream has deferred is judged again before every batch of it

- **Where:** `ReceiveTransaction.cs`, `TurnsOfDeferred`; a batch holds 100 changes (`Messages.cs:382`).
- **The path is quadratic:** N deferred changes and N/100 batches give about N²/200 judgings. The code before this work did the same, so it is no step back.

| Changes, all deferred | The first pull |
| --- | --- |
| 1,000 | 1.5 s |
| 2,000 | 5.7 s |
| 4,000 | 15.1 s |

- **When it matters:** from about 10,000 changes, which would take about a minute and a half (estimated from the table). It takes an import at a site whose clock is ahead of the bound.
- **Mend:** once the lowest change of a stream is held, every later one with an HLC no lower is held too, by decision 138, and the held map already says so. Judging can skip those without a query.

### 12. Cost: each transaction reads every buffered row of a stream to find the lowest

- **Where:** `src/Alexandria.Infrastructure/Persistence/SiteDataAccess.cs`, `LowestBuffered`.
- **What changed:** the read is old, but each released purge now has a transaction and so a read of its own: purges times buffered rows of the stream.
- **Measured:** 40 purges released beside 4,000 changes that go on waiting took 1.26 s, of which about 0.3 s is this. That is about 2 µs a row for each purge.
- **When it matters:** about 1,000 purges beside 10,000 waiting changes, some 20 s in all, spread over the transactions (estimate).
- **Mend:** ask the database for the minimum with the reasons in the condition.

### 13. Cost: the rounds are linear, but what they apply is not, and it is one transaction

- **The rounds themselves:** each is found through the index by what the last one brought, and a waiting change is looked at once in each round that brings one of its dependencies. I see no quadratic path in `JudgeWaitingAgain` or in `Take`.
- **What dominates is, as far as I can tell, the projections.** Applying a page reads every page of its project, and applying a project reads every project (`Projections/IncrementalProjection.cs:254` and `:297`). I did not profile it. I conclude it because releasing took as long as writing the same rows at the origin, where nothing is buffered:

| Released at one handshake | Changes | Written at the origin | Released |
| --- | --- | --- | --- |
| 200 pages of one project | 401 | 2.8 s | 3.0 s |
| 400 pages of one project | 801 | 9.8 s | 9.8 s |
| 800 pages of one project | 1,601 | 39.6 s | 35.6 s |
| 1,000 projects with a page each | 3,000 | 14.1 s | 13.0 s |
| 2,000 projects with a page each | 6,000 | 44.2 s | 41.8 s |

- **Why it matters here:** a release with no purge in it is one transaction with no bound, as decision 139 says, and it holds the counter throughout. 800 pages of one project hold every write of the site for over half a minute; a batch of 100 does not.
- **Not caused by this work,** and not ruled. It deserves a row of its own: a bound on the size of a part, or projections brought up to date once per transaction.

---

## The eleven points, answered

1. **Stage 5.** Sharing one transaction between what a stream's skew judging released last and the batch's first changes is within decisions 138, 139 and 141, and the model does the same. A purge on either side separates them. A crash or stop between parts loses nothing: turns are never stored, what still waits is in the buffer and has its turn at the next exchange, and each part recomputes the watermark from the buffer. No change gets two turns within one judging. `TookNoPart` answering `Unreachable` with no streams, while keeping what the first part released, is right: what is committed is reported and nothing more is asked. The exception is finding 3.
2. **The override.** It says what C-179 and C-180 say. See finding 5.
3. **Stage 6.** The strict reader applies only where a payload is read strictly, so stored rows, messages and seeds read as before. A second write that has the form of the row's creation is what D-7 and D-9 ask, and an unreadable one has its own test. A start leaves a stopped adoption alone. For the forgery see finding 1.
4. **Stage 4.** Right on both sides: the one-sided check, what is recorded "unless known old", nothing recorded of a refusal received, and a refusal for the rule version ending the "not registered" alert whichever instance answered. The fence for a deregistered site is kept apart.
5. **Stage 3.** The order of reasons is D-7's, and the text is asked before the hash on all three routes. See findings 8, 9 and 10.
6. **Stage 2.** Right: creations write what they were given, a merge reads a missing clock as never written, a write that gives nothing writes nothing, and the directory entry follows R-2.
7. **Stage 7.** Right on SQLite. See finding 2 for PostgreSQL.
8. **Changed product tests.** Each kept its point but for the two routes of finding 6.
9. **Named writers.** All three are legitimate under decision 111. `JudgingPart` applies received changes through the receiver, `JudgePart` runs that transaction, and the override's first transaction applies no change any more.
10. **Pending lines.** No test of C-167 to C-181 or of the six subjects is skipped. The ten skipped are three of C-149, one each of C-150 and C-151, one of the ingestion state, and four of `P1A-1/refused-text`, all by lines that stay by order. I found none passing for the wrong reason but the half of C-058 in finding 1.
11. **Cost.** Findings 11 to 13.

"What to watch" in the brief: I found nothing claimed done that is not, but for the server run of finding 2.
