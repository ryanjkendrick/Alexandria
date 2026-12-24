# Review of the specification tests of P1A-1

> **What became of this review.** The findings were ruled on as decision 123. The tests were changed in
> pull request 196 and the rules and the data model in pull request 195. Two things in the text below did
> not stand. Ruling d said that a received change with such a character is unreadable and waits (D-9); the
> reading of the documents change overturned that twice, and the rule as merged (R-9) applies such a change
> with the character replaced and reports it, and rejects a publication. Finding 12 said that only the
> expunge reports a checkpoint's result; the request for every conversation of a principal reports it too.
> The parts of pull request 192 that this review did not read, the model's tests and the fuzzer's changes,
> have had no reader of their own; the hosted run of the seeded faults at that head found every fault.

Read at commit `b454e16` (pull request 192), against the brief, the decisions 107 to 122, the data model
and the rules. Nothing was built or run. What is said of behaviour is read from the source; where a run
would settle a point, the end of the document says which.

Short paths: *Spec* is `tests/Alexandria.Replication.Tests/Spec/P1A-1`, *Repl* is
`src/Alexandria.Replication`.

**In short.** Most of the tests ask what the design says. One set of them cannot all pass with any
straightforward product, because nobody has said who makes the schema of a new site (1). Two of the
package's goals are asked for only in part: the new fields of a chunk are never shown to reach a table
(2), and the greater reading of the running time is asked of one path out of about ten (3). The rest are
gaps and sentences.

A comparison of the source with the document, made by a script with the parser's own rules, gives as
missing from today's model exactly the slice's ten tables and its fields, those of decision 122 included,
and nothing in the model that the document lacks. So the document, the test's parser and its lists of
exceptions agree, and `data-model` can be met.

## High

### 1. No simple product passes the tests that make a schema

*Where.* `Spec/MigrationTests.cs:93` to `:105` (nothing under `src` calls `CreateSchema`);
`Spec/SqliteFiles.cs:126` to `:128` and `Spec/CheckpointTests.cs:278` to `:280` (`CreateSchema`, then
`Initialise`); `Spec/MigrationTests.cs:57` to `:59` (`DirectSite.Create`, `Migrate`, then `Initialise`);
`Spec/RunningTimeTests.cs:194`, `Spec/IndexFeedTests.cs:117` and every test on `SliceWorld` (`Initialise`
or `LoadSeed` on an empty database).

*What is wrong.* Today `SiteService.Initialise` (`Repl/Sites/SiteService.cs:45`) and `LoadSeed`
(`SiteService.Seed.cs:148`) call `CreateSchema` themselves. The architecture test forbids that. Two
simple products are left, and each fails:

- They call `Migrate`. Then every `FileSite` fails, and so does the checkpoint test in memory: the schema
  was made by `CreateSchema`, which writes no history, and the baseline runs its create script over tables
  that exist. The inventory says so (section 4: "a database made so cannot be migrated afterwards").
  `StartRaceTests.cs:115` of phase 0 fails in the same way. It is also what answer 14 rejected as
  alternative (b), a migration for each of thousands of test databases.
- They call neither. Then every site made by `DirectSite` or by the contract's host has no tables. If
  `DirectSite` is changed to create them, `MigrationTests.cs:58` migrates a database that has tables and
  no history.

What does pass is a `Migrate`, or an `Initialise`, that takes whatever tables it finds for its own. That
is the wrong thing to lead an engineer to, who may not edit these files.

*Change.* Rule who makes the schema, and write it at decision 113 or in the brief. I would say:
`Initialise` and `LoadSeed` make none and expect a current one; the host at its start, or the command,
runs `Migrate` first, as the data model has it. Then, by the test author, before the engineer starts:
`DirectSite.Open`, for a new database and not for a restored one, and the contract's host call
`CreateSchema`; and `A_site_runs_on_a_migrated_database…` takes a database of its own from
`TestDatabases.Provider` and `FileSite.Service(store)`, not `DirectSite.Create()`. `Migrate` on a database
with tables and no history must fail and say why; one test of that belongs here.

### 2. Nothing shows that a chunk's heading, location and token count are stored, sent, served or seeded

*Where.* `Spec/OutputHashTests.cs:28` to `:68` ask two pure functions; `:72` to `:88` go through the
contract, whose chunks are texts; `ProductSlice.cs:103` to `:109` publishes texts only.

*What is wrong.* Every chunk any test publishes has no heading, scheme 0 and a count of 0. A product that
hashes correctly and then

- writes empty `Heading` and `Location` into `Chunk`, or
- leaves them out of the payload (`Repl/Changes/Payloads.cs:194`, today a list of texts), or
- leaves them out of what a peer serves under G-8 (`Repl/Protocol/Messages.cs:280`, today a list of
  texts, filled at `Repl/Sites/SiteService.Derived.cs:221`), or
- judges a received publication by its texts alone (`Repl/Apply/DerivedRules.cs:85`)

passes everything. Decision 109 put the chunk's payload first because it alone moves a hash, and that is
the part with no test. The fault would show in P1A-9, after the payload is said to be settled: a served
set without its headings has another hash than the row records, so G-8 would never store it.

*Change.* A member of `ProductSlice` that publishes `DerivedChunk`s, and four tests on a pair of sites:

1. after a publication with headings, a location of two blocks and pages, and a token count, the row
   `Chunk` holds each field at the origin and, after a pull, at the peer;
2. a site that has lost its chunks and asks its peer for them (G-8) holds the same;
3. a site loaded from a seed holds the same;
4. a publication whose payload was altered in one heading, or in one offset, and not in its hash is not
   applied by the receiver.

### 3. The greater reading is asked of local writes only, and rows with a reading too low are removed early

*Where.* `Spec/RunningTimeTests.cs:59` to `:74`: the two writes it looks at both go through
`StampedWriter`. The brief (goal 6) names two places to change, `Stamp.Complete` and `SiteService.Stop`.

*What is wrong.* K-2: the greater of the two readings "goes into every row" a transaction writes. The
product takes its process's own reading in about ten places outside `StampedWriter`: the receiver
(`Repl/Sites/SiteService.Exchange.cs:774`), the last success of a peer (`:738`), derived data
(`SiteService.Derived.cs:289`), retention (`SiteService.Retention.cs:169` and `:273`), the acceptance of a
skew (`SiteService.Skew.cs:68`), a restore (`SiteService.Restore.cs:406`, `:1103`, `:1157`) and a seed.
`KeepingRunTime` corrects the counter for all of them and the rows for none. An engineer who changes the
two places named passes every test, and a process that is behind goes on writing readings below the
counter into received changes, their receipts, the buffer and the record of inactive generations. A
reading too low makes a row look older than it is, so it is removed sooner than K-2 allows. That is the
direction the rule exists to prevent.

*Change.* The same test on a pair, with the process that is behind doing the pull: after the web process
has stored 1:00:00, the tool pulls a batch that brings a page, a delete and an audit event, and one change
that waits for a dependency. Every change row stored, both receipts, the buffered row's
`BufferedRunTime`, `GenerationStore.HeldSinceRunTime` where a generation came, and the peer's
`LastSuccessRunTime` are 1:00:00. In the brief's goal 6, name the rule ("wherever a transaction takes a
reading") and not two places.

## Medium

### 4. Nothing asks that a site-local write stores the running time, and the test's seam goes round it

*Where.* `Spec/IndexFeedTests.cs:88` to `:99`; `ProductSlice.cs:57`.

Decision 116 begins with it: every write transaction of a site stores the running time, a site-local one
included. The one site-local write of this package that a test can reach is the append to the feed. The
test compares the next sequence and the last HLC and says nothing of the counter's running time. And
`AppendIndexEvents` takes an `EfSiteStore`, whose `Transactions` is the bare allocator: what keeps the
running time is private to `SiteService` (`SiteService.cs:158`). An append built as the signature
suggests breaks K-2 and passes. The packages that write sessions, jobs, pins and cursors will copy it.

*Change.* The member takes the `SiteService`. After an append a minute after the last store, the counter
stands at the process's reading; with two processes, at the greater one. The engineer has then to give
site-local writes a way through the service, which P1A-4, P1A-5, P1A-6 and P1A-10 need.

### 5. A lease left standing, and "a second backup waits while a lease runs"

*Where.* Decision 121 (3); `docs/architecture/data-model.md:151`;
`docs/architecture/backup-and-disaster-recovery.md`, "Pinning for a backup".

The ruling leaves `LeaseExpiresRunTime` as it was when the backup ends. The data model says that a second
backup waits while a lease runs, without saying whose. Read together, a second backup waits for the
lease of one that has completed or failed. The lease is longer than the whole copy, so that is a long
wait for nothing. The backup document means the right thing ("if that backup completes or fails, … the new
one goes on") and begins with the same loose words ("finds another's lease running").

*Change.* Keep the ruling. In both documents: a lease counts only while its record stands at *Barrier* or
*Pinned*. P1A-14's brief gets a test with a completed record whose lease still runs.

### 6. What decision 122 needs of these tests and of the inventory

Nothing in these tests contradicts decision 122. `data-model` already asks for its table and its field:
`DataModelTests.cs:53` and `:99` read the document as it is checked in, which has `ChangeLogStart` and
`SiteState.LastReportedIncarnationsWithoutPeerRow`. So the subject cannot come off the list without them,
while neither the brief nor the inventory tells the engineer that they belong to this package. Missing:

- `DataModelTests.cs:138`: a line for the key of `ChangeLogStart`, `OriginSiteId` and `OriginIncarnation`.
- `DataModelTests.cs:174`: `ChangeLogStart.ChangeId` may be null and `Sequence` may not;
  `SiteState.LastReportedIncarnationsWithoutPeerRow` may be null, unless the engineer is to store an empty
  list, which the document should then say.
- `SqliteFileTests.cs:52` to `:82`: `PRAGMA synchronous` is 2 on every connection, beside the two
  settings read there; the comment says "both". This is part of the schema package by the data model
  ("SQLite specifics") and no test of any package has it.
- A test for PostgreSQL that every connection the store opens, for reading and for writing, new and taken
  from the pool again, has `synchronous_commit` on where the role's own default is off. The test of the
  limits on writer connections is the pattern. And the check of the server's `fsync` at the start.
- "Where the slice ends" and the inventory: the table, the field, the two settings, each with "1A, by
  decision 122". The brief's goal 3 names two settings of a connection and should name three.
- 122 among the decisions the attributes name.

The behaviour (C-152 to C-165), what a seed's load writes and what a restore keeps are those cases' own.
The second acknowledgement belongs to the contract and not to the schema.

### 7. Ingestion state goes with its source, and no package has it

X-5 names "the site-local rows kept about any of these (generation stores, ingestion state)"; answer 18
says so again. No test here asks it, and the list for later packages gives P1A-9 only the outcomes and
the codes. The table is made here and the purge's rule is Convergence code that this package's engineer
may touch. *Change:* either a test here, that a purge of a page and of one revision, made here and
received, leaves no `IngestionState` row of theirs, or a line for P1A-9 with the role that reads it.

### 8. No SQLite file is ever migrated

`MigrationTests` runs on the run's provider, which for SQLite is in memory. The data model asks for
things only a file has: `BEGIN IMMEDIATE` for the migrate command too, the framework's lock kept as a
table, the write-ahead log set where it is missing. *Change:* a file as a third case of
`A_site_runs_on_a_migrated_database…`: a new file, migrated, has the write-ahead log, runs a site, and is
migrated again beside another connection that reads.

### 9. The values of an enumeration are never compared

`DataModelDocument.cs:46` drops what stands in parentheses, which is where the document lists the values.
`BackupRecord.Step`, `BlobPin.OwnerKind`, `IngestionState.Extraction`, `Session.Method`, `Job.Status` and
the kinds of `IndexChange` could lack one, or be stored as numbers, and pass. `IndexFeedTests.cs:45` only
counts how many differ. A missing step or kind is found by the package that needs it, which may not
change the schema. *Change:* a theory with a line for each such column, giving its values in words, that
holds the column's enumeration to them, but for the feed's kinds that come with vector search, and holds
the column to be text.

### 10. The named-writers test has two holes

*Where.* `Spec/NamedWritersTests.cs:22` and `:57` to `:72`. The list itself is complete against decision
111: all eight writers and the callers of the context are in it, and I found no line without its rule.

- A handler that makes an `ApplyContext` and calls a change rule's `Apply` on it writes rows and logs no
  change, and adds no line: neither the constructor nor `ChangeRule.Apply` is a way to write in the test,
  and the rules' own calls are listed already. *Change:* list the callers of both. Today the
  context is made by the receive transaction, `StampedWriter` and five places in the site service, and a
  rule is applied by the receiver and `StampedWriter` alone.
- A call made on the concrete `SiteDataAccess` is not seen, since its declaring type is not the port's.
  Only `Alexandria.Infrastructure` can make one, and that is where this package's new code goes.
  *Change:* count a method of any type that implements `ISiteWriter`, by the interface method it
  implements.

Only three assemblies are read. `Alexandria.Jobs` references the core and so the port; the hosts reference
everything. They write nothing today. Read every assembly under `src`, as the test of `CreateSchema` does
with the source, or the first package that writes from one of them is not seen.

### 11. The reach of the pending cases: nullability, and the half of C-149 that is ready

- `CasesOfLaterPackagesTests.cs:6` to `:8` says that the same columns "are held by the subject data-model,
  which is not pending once this package is done". That is true of their existence and not of whether they
  may be null. `BackupRecord.Step`, `StartedAt`, `StartedRunTime`, `Blob.WithoutGrace` and
  `LocalLoginState.RequireReset` are asserted only in C-150 and C-151, which stay skipped until P1A-14.
  Move them to `DataModelTests.cs:174`. The columns no test gives a nullability are, of those the
  decisions settle: a job's `LeaseOwner`, `LeaseExpiresRunTime`, `FinishedAt` and `Error` (null until there
  is one), `IngestionState.Error`, `BackupRecord.CompletedAt` and `Manifest`, `LocalLoginState.LockedUntil`
  and `LastLoginAt`.
- `SignInNameTests.cs:18` to `:59` asks only for registers, which this package finishes, and is skipped
  until P1A-4. Both orders of the HLCs with both orders of delivery, and the holder that is disabled, then
  run nowhere for two packages. Give the body a second test under `P1A-1/sign-in-name`.

### 12. What the documents have to say after decisions 120 and 121

The five rulings of 120 and the three of 121 agree with the rules. 120 (1) to (4) are in the documents
already: the ordinal, scheme 0 and the timeout in the data model and the pipeline document, the interval
in K-2. Still to write:

- **Data model, "After a purge".** "The purge does not wait for it" and "a purge's result says whether its
  own checkpoint succeeded" cannot both stand. Say: the purge waits for one try, made after its last
  transaction, which gives up at once where something stands in its way; it waits for no repeat.
- The same place: the alert's hour runs from the first try that was blocked since the last checkpoint
  that succeeded, in each process for itself, and starts again with the process. A process that restarts
  every fifty minutes never raises it; that is a limit to state.
- **Which handlers report.** Decision 120 (5) says "a purge's handler". The tests ask an expunge only.
  Say whether the owner's deletion of a conversation, the purge of all of a principal's and a run of
  retention report too. I would say the expunge alone, since it is the one an operator reads.
- **What the result is where there is no such log.** On PostgreSQL and in memory it is neither yes nor
  no. The seam's `bool LogTruncated` (`ProductSlice.cs:115`) allows only those two. Make it "not
  applicable", so that the command does not claim on PostgreSQL what the backup document says it cannot.
- **`BlobPin` and `BackupRecord`:** the two expiries and the lease are never empty; the lease sentence of
  finding 5.
- **X-6** lists "the author, the file name, the blob reference". The size and the media type go too, as
  the tests and the lead's edit have it.

## Low

13. `ChangeBesideRowTests.cs:19` and `FilesByHashTests.cs:28`: the brief asks for each handler of the
    slice. Missing: a version added to a document (it has its own stub, `ProductSlice.cs:75`), the update,
    move, deletion and restoration of a document, the deletion of a project and of an attachment, a member
    of a local group, a sign-in name, an expunge, the registration of a peer.
14. `CheckpointTests.cs:292` looks for "checkpoint" among the statements the framework's interceptor sees.
    Answer 10 lets the connection's own set-up send it, which that interceptor does not see. The assertion
    then holds whatever is sent. The half about the alert is sound. Ask the driver (its trace), or drop
    the half and say so.
15. `DataModelTests.cs:229`: four fragments of type names. `jsonb`, `inet`, `citext` and `interval` pass.
    List the types that are allowed. `:71` removes `OriginHlc` from what is held, so a table that lacks it
    passes; assert that it is there.
16. `IndexFeedTests.cs:66`: the proof given, reading the field in `Prepare`, can fail on PostgreSQL only.
    On SQLite `Prepare` runs in the immediate transaction already, as `WriterQueueTests.cs:175` shows. Say
    so, or an engineer who tries the proof on SQLite will think the test worthless.
17. `CheckpointTests.cs:359`: 40 milliseconds of real time for each minute. On a loaded machine tries slip,
    and `Assert.Single` at the 62nd minute can find none. Wait for the effect, as the rest of the file does.
18. `tests/Alexandria.Infrastructure.Tests/SqliteJournalModeTests.cs:8`: "No statement of the product sets
    it" becomes false with this package.

## Tests that pass for the wrong reason; the six subjects that pass today

- `data-model-held`, `writer-queue-held`, `running-time-held`, `output-hash-held` and
  `change-beside-row-held` hold for a reason: each asks something phase 0 built, and I can name for each
  the change of the product that fails it.
- `named-writers-held` was written from the code as it is, and holds for that reason. It is still right:
  the list was compared with decision 111. Finding 10 says what it does not see.
- Against the stubs: every pending subject has tests that fail today for the right reason, a stub that
  throws, a table, a field or a behaviour that is not there. Two of `writer-queue` need no stub and may pass
  today by the timing of the driver's own waiting: the order of the writers (`WriterQueueTests.cs:46`) and
  the cancelled writer (`:85`). That does no harm, as the subject is pending as a whole. The first half of
  finding 14 is the one assertion that could not fail once its subject is off the list.

## The mechanism of decisions 118 and 121

- **I found no way for a test to escape the pending list or the count** beyond those the decision states,
  reflection and data attributes. A skip made while a test runs, a plain fact and a test project outside
  the scan are caught by the older rules about test sources. Fixtures of a class or a collection are not
  followed either; that is harmless while a test that uses one names its type. Add them to the decision's
  sentence.
- **What the mark hides from the model.** Three things. The clause of K-2 on two processes: accepted by
  the decision, and rightly, since the contract has one process to an instance. C-150 and C-151: pending,
  see ruling g. And one that nobody has written down: two sites that publish **the same texts under
  different headings or locations**. That is a contest under G-3 like any other, and the contract cannot
  express it, because its chunks are texts and `ChunkOf` gives them all scheme 0. The model will never be
  asked for a difference that two builds of an extractor can well have. The contract's publication
  should take headings and locations when P1A-9 makes real ones. Put it in that brief.

## The lead's own edit

`tests/Alexandria.Replication.Tests/Spec/P0-13/RevisionPurgeTests.cs:138` is right. The data model gives an
expunged version a stub "with exactly what X-6 lists, and nothing else", and the hash, the size and the
type are not in that list. It passes before the package because the product shows none of the three.

## Rulings on the open behaviours

**a. A contested name written again by the credential it does not belong to.** It writes nothing and
succeeds, as the model has it. P-10 has two sentences that meet here: a write of a name "a credential
already holds" writes nothing, and one that "another credential held at the site already holds" is refused.
The first must win. The register does not change, so there is nothing to refuse, and a form that saves
another field of that account would otherwise be refused for a name nobody touched. *Carried by* P-10, one
clause after "writes nothing": "also where another credential holds it too". C-149 gets the other
credential's rewrite beside the holder's, and `sign-in-name` a test.

**b. No name written over no name.** It writes nothing, so the model changes
(`Reference/SiteLogic.Writes.cs:714`). P-10's reason is that a higher HLC could do harm, and here it does:
a form saved unchanged at one site would take away the name given at the other a moment before. A name and
none are treated alike: a write that leaves the register as it is writes nothing. *Carried by* P-10, in the
same sentence, and a test.

**c. An empty comment or summary.** None. One that is empty or blank is stored as null, by the handler,
before the payload is made. X-7 already treats a reason so. Two forms of nothing would make two screens
and two filters differ over a difference no person made. A received change is applied as it is, since no
correct site writes another form. *Carried by* the data model, at
`PageRevision.Summary` and `DocumentVersion.Comment` ("may be empty" becomes "null where the author gave
none, or only blanks"), and a test through the contract at both sites.

**d. Half a surrogate pair, and U+0000.** One rule for both. A handler that takes a text refuses it as
invalid where it holds U+0000 or half a surrogate pair, and writes nothing. That covers titles, page
texts, names, comments, summaries, messages, reasons, settings, file names, folder paths and published
chunks. It never replaces a character silently; only the pipeline does that, to extracted text, where no
person typed it. A publication is refused and not thrown, since a job tries again what was thrown. A
received payload that holds one is a payload the build cannot read (D-9): it waits and is reported, on both
databases alike. Without that, a title with U+0000 written at a site on SQLite stops every pull of a peer
on PostgreSQL, because the row's column refuses it each time. Half a pair is harder to find: as far as I
know, and not run, the serialiser replaces it on the way into the payload, so the text kept is not the text
given. *Carried by* a new rule, **R-9** (free; the rules end at R-8), with a case, **C-166**
(free; the cases end at C-165), and a clause at G-3. The decisions call this a defect older than the
package, so a pull request of its own, before any screen takes a text: P1A-13 at the latest.

**e. The vectors' hashes.** Leave the list empty while the vectors travel in the payload, as the product
does too. The replication document says that a blob a change names must be present before the change is
applied. A hash named with no blob behind it would hold every set back for bytes nobody can serve, once
P1A-5 checks. Phase 2 adds the name together with the blob. *Carried by* a sentence in the data model at
`Embedding` and in the replication document at `BlobHashes` ("from phase 2; until then the vectors are in
the payload"), and the comment at `Repl/Changes/Payloads.cs:209`, which still says phase 1A.

**f. `Page.Slug` and `Attachment.UpdatedHlc` in the model's description.** Remove both
(`Reference/ReferenceModel.cs:40` and `:42`). Decision 115 and "Where the slice ends" put them out of the
document altogether, and the product has neither. A description that lists a column nobody has can only hide
a real difference. *No document changes.*

**g. The console exception of I-9 and the break-glass condition of C-151.** Leave them unmodelled in this
package, which builds neither. They may not stay so: by decision 121 a case is closed by a test the model
answers, so P1A-14 cannot close C-151 with marked tests. *Carried by* the briefs of P1A-14 and P1A-4 and by
the comment in `tests/pending-cases.txt`, which should name the modeller's part: the mark of a console
write on the credential's action, the refusals and their order, the event of the reset in the adoption, and
the condition for opening. C-150 is alike: it needs a collector and a backup's steps in the model, or a
ruling that a case of that kind may close without it. That ruling is better made before P1A-5 than at
P1A-14.

**The media type.** `application/octet-stream`, whatever the name. Goal 5 and answer 24 say that the
handlers guess nothing, and the contract says it in words. The product's guess
(`Repl/Sites/Writes.Portal.cs:48`) goes with the change of the handlers. One sentence of answer 24 is
wrong and misleads here: "The harness's adapter does the measuring and the guessing that the handlers do
now". It does the measuring. Judging a type against what is allowed belongs to the endpoint that takes the
upload (the pipeline document, stage 1).

## What I would have run

1. The two throwaway projects the brief asks for before the engineer starts, if they have not been.
2. The data-model subject with the pending list ignored, to see that the differences are the ones listed
   under finding 6 and the slice's, and no other.
3. The proofs the comments name, once the product is there: the queue removed, the immediate transaction
   put back, the pause under a backup removed, the comparison of readings removed.
4. Secure delete on a row with overflow pages, and a checkpoint beside an open reader with the driver's
   timeout at 30 seconds, before the engineer builds on them. `CheckpointTests.cs:24` says that both are
   judged there for the first time.
5. For ruling d: a title with U+0000 at a site on SQLite whose peer is on PostgreSQL, and half a pair in a
   title on either.

## What I did not read

- `tests/Alexandria.Replication.Tests/Model`, `tests/Alexandria.Fuzzing`, `tools/fuzz` and
  `docs/implementation/fuzzer.md`, as told. The pull request changes all of them but `tools/fuzz` (its list
  of known disagreements among them), so those parts have had no reader here.
- The insides of `tests/Alexandria.Simulation/Reference` beyond what the pull request changes in it.
- `tests/Alexandria.Testing/CheckReport.cs`, the ledger, and the untracked progress file in the worktree.
- The tests of phase 0, beyond the changed line, `DirectSite`, and the places finding 1 names.
- Whether the framework runs a migration without a snapshot, or keeps two sets apart: that is a run.
- Decision 122 as a rule, which was not to be reviewed again.
