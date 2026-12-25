# Review of the specification tests of the P1A-1 follow-up

> **What became of this review.** Two readings by one adversarial reviewer, of the contract and the
> specification tests of the follow-up to P1A-1, before anything was built to them. Nothing was built or
> run for either.
>
> *First reading* (at `257fcf6`, the tests of decisions 126 to 134). Findings 1 and 2 became rules:
> decision 135 (a contradiction is judged before the dependencies) and decision 136 (what the two changes
> give; the embedding set carries its page; a wrong page named consistently is rejected). The three
> sentences at its end became decisions 137 and 138, and decision 139, which rules **against** what this
> reading recommends under (c): a purge released from the buffer does bound the judging, as X-4 already
> says of every purge. Findings 3 to 9, 11 and 13 were answered in the tests; 10 and 12 are the
> modeller's. Of the five points, 1 was ruled as recommended, and 2 to 5 stand as read.
>
> *Second reading* (at `856dbb1`, what was added: the tests of C-175 to C-180 and of decision 137, the
> interruption, and the answers to the first findings). Findings 14 to 19 were answered in the tests, and
> the two wrong products of finding 14 were then shown by a run to be caught. Finding 20 waits for a
> sentence in C-174. The known finding named under "Beside the request" was corrected in pull request 220.
> Two things cannot be asked through the contract and are owed as tests of the product, and of the model,
> themselves: a request that names no reporting incarnation (K-2), and that each part of a judging asks
> again whether the instance has adopted and has not gone back (X-4).
>
> Not settled by either reading: the runs named at the end of each. The tests of decision 130 and the
> contradictions of C-174 have never been seen to pass in full, and what the tests of C-176 and C-177
> assert after their first step has not run against a product that judges in parts.

Read by commit: `257fcf6` on `feature/p1a-1-follow-up-spec`, four commits on `53c2b1e`. Nothing was built and
nothing was run. Test files are under `tests/Alexandria.Replication.Tests/Spec/P1A-1/` unless a path is given.

**Answer.** The tests may be built to as they are. I followed every assertion of the seven files against the rules
and found none that a product keeping the rules would fail, the assertions nobody has seen pass among them. No test
passes for a wrong reason at a side that has not built the silent words. What is wrong is on the other side: a hole in
the rule of decision 131, two changes whose contents the two sides do not agree on, and a few places where a side
that breaks a decision passes. Findings 1 and 2 need a ruling, and it is cheapest before the two engineers begin.
None is high; three are medium; ten are low.

## Medium

**1. A rule's hole: a contradiction in the scope, met after the page is purged, waits for good.**
D-7 (the paragraph after the order of judgement), D-4 ("after step 2 and before step 3"), D-2, X-1;
`ContradictingChangeTests.cs:47-96` asks nothing of it.
B has expunged a page. A publication of the page's revision arrives whose scope names the revision alone. The purge
check finds nothing: the set is keyed by entity, and only the page was purged. At step 4 the source is missing,
because the purge took its row, and it is not in the purge set. So the change waits, before the step at which
131 would reject it. Nothing will ever bring the source. The watermark is held, D-10 reports lost history and tells
the operator to reseed, and a restore that must replay the change does not open. That is the very wait that
decision 131 was made to end. It is the same where the publication waits for its source when the page is purged
(X-5 stubs only a buffered change whose scope names the page), and for an embedding set whose scope leaves out the
page. D-7's "they depend on the change alone and on nothing the site holds, so every site gives the same answer in
every order" is then not true of these.
Ask of the rules: judge a contradiction after step 3 of D-7 and before step 4, since it needs nothing that step 4
waits for; D-4 then says "before its step 2" and C-174 gets the case. (The other way, a clause in D-2 that a
purged page satisfies a dependency on its source, needs the page to be read from the change and says more than is
needed.) The text, the form and the hash can stay after step 4: a publication with a sound scope is a no-op there.
Ask of the tests: `PublicationWithoutItsPageInScope` once more, with the page expunged at B before the pull. The
existing twelve rows stay as they are under either reading, since B holds the source and the space in all of them.

**2. The two sides do not carry the same values in these two changes, and nothing in the contract says which they
must.** `tests/Alexandria.Simulation/Actions.World.cs:402-427`; `src/Alexandria.Replication/Changes/Payloads.cs:195`
and `213`; `tests/Alexandria.Simulation/Reference/SiteLogic.Derived.cs:333-343` and `422-430`.
The product's publication gives the page; the model's does not (its page is in the scope only). The product's
embedding set gives the versions and the configuration and no page; the model's gives a page and neither versions
nor configuration. So the model cannot answer three rows of C-174 as its payloads stand: the page left out of a
publication's scope, a null for `SourceRoot`, and a set that names another generation than its versions give. That is
only work. But a set whose scope leaves out its page contradicts itself at the model, which gives a page, and does
not at the product, which gives none; both would be keeping D-7's words, and the fuzzer would find it.
Ask: one paragraph in the contract, at the forgeries or in `Semantics.cs`, that lists what a publication and a set
give of themselves, whatever each side calls it, and with it the ruling of point 1 of the five below.

**3. "Judged before the three cases" is asked only of a publication that would win.**
`DamagedReplayTests.cs:89-120`, the comment at 91-93.
With `ownRow`, the page is A's, so A's publication is the one from the origin of the source and wins G-3's contest.
A product that settles the contest first and looks at the text, the form and the hash only of a winner answers
`Rejected` here and passes. The comment says that the test catches "an independent creation that loses"; it does
not. The same product answers `Superseded` for a faulty loser, raises no alert, and may set the mark that the output
differed. The model's own test of this (`Model/ChunkFormModelTests.cs`, "of the receiver") uses the winner too.
C-174 does cover the loser for a contradiction, with `rowsHeld`.
Ask: the same steps where the source is B's own and both sites publish while apart. A's damaged publication would
lose; it is rejected and reported all the same, B's rows stay, and no alert says that the output differs. One fault
of the form and one of the hash are enough.

## Low

**4. No test asks for the second thing that decision 126 keeps from being served: a row above the received cursor.**
`ServedRejectionTests.cs:27-121`. The second test of C-167 asks for the first, a change turned away at admission. The
other is a sentence of D-5 and of the contract and stands in no test; I found none in the older suites. The nearest,
`Product/FuzzerRound4Tests.cs` (finding 76), asks that such a row is not pruned. Both sides keep the rule today, because
each serves a stream no further than its cursor (`src/Alexandria.Replication/Sites/SiteService.Exchange.cs`, `Serve`;
`tests/Alexandria.Simulation/Reference/SiteLogic.Exchange.cs:478`). But decision 126 has the model change its criterion
at line 230 of that file, and nothing would notice a mistake there. Ask, as a guard: B holds A's stream and, by
`DeliverForged`, a copy at coordinates beyond it, once one that B rejects and once one that it does not; A, restored from
an earlier backup, receives the genuine changes and not the copy, and opens. The other half of the sentence, "does not
count as where the stream is served from", cannot be seen in what a site does: where the copy is the only row left, a
puller that lacks something is refused either way and one that lacks nothing asks for nothing. It needs no test.

**5. The absence of an HLC is carried through a seed and a backup for the policy alone.**
`CreationRegistersTests.cs:73-104`. Decision 130 says it of three rows. A product whose seed or restore writes an HLC
for an unwritten `IsEnabled` or `IsDisabled` passes everything: in C-172 and C-173 the restored instance comes from a
backup taken before the rows exist (line 335 and line 201). The tables are three and so is the mapping. Ask: the same
test with a credential that has a password alone and with a principal that is not disabled.

**6. The tests of a text R-9 refuses, filed under C-166, take away the one sign that C-166 is untested.**
`tests/pending-cases.txt:95-98`; `DamagedReplayTests.cs:40-48`; `SeedChunkSetTests.cs:189-191`. See "The two filings".

**7. Four runs of the first C-149 test are two.** `CreationRegistersTests.cs:256-284`. B's form writes nothing, so
`AllOfB` is empty and `deliveredFromAFirst` changes nothing. Drop the parameter, or say in the comment that the second
order is there for a side that does write.

**8. A comment claims more than its test does.** `CreationRegistersTests.cs:73-74`: "the default stored under no HLC
and yet taken for a write that a lower one loses to". No write follows the seed or the restore. Either add one, with
an HLC lower than the row's and given to the seeded instance after it opens, or take the half sentence out. The one
place that asks something like it is C-173 with `disabledByTheEntry` and `laterAtA` both false.

**9. "A store takes none" is not true of every null.** `Actions.World.cs:327`, `SeedChunkSetTests.cs:153`. The columns
of a text and a count take no null, but a location and a heading trail are stored as JSON, and a null for a block's
identifier stands in such a value. Either `ForgeHeldChunks` allows that one and the backup test gets a row for
`NullBlock`, or the words say "the contract gives none" and not that a store cannot.

**10. The model delivers the original for a forgery it does not know.**
`tests/Alexandria.Simulation/Reference/SiteLogic.Observe.cs:147`. The product's host throws
(`Product/ProductSite.Exchange.cs:128`). No new test is fooled, since all go through `ForgeInLog`, which throws until it
is built. The fuzzer goes through `DeliverForged` and would compare a forged change with a sound one. Ask the modeller
for the throw before the fuzzer learns the six.

**11. Two things that decision 128 grants and no test asks.** `RejectedPublicationTests.cs:58-125`. Where B's own row
has the hash that A's has (`sameChunks`), A's embedding set applies at B, by step 6 of D-4; and the set that waits in
the third test holds B's pruning of the stream. The first is worth its row, because a product that lets every
set of a generation it once rejected wait, whatever its own row holds, passes today. The second is an old rule with a test of its own.

**12. The reasons `MalformedChunk` and `WrongOutputHash` are the contract's, and the model gives `Fault` for both.**
`Forging.cs:98`, `Semantics.cs` step 5, against `Model/ChunkFormModelTests.cs` ("of the receiver" and others). That is
work for the modeller and no fault of the tests, but it stands in no list that I saw: the model's tests of the reason
change with it.

**13. Small gaps.** `IsDisabled` of a directory group is in the contract and no test gives one. That a media type which
is given is not judged (decision 134) could have one row: `" text/plain "` stays as it is, so that a side which trims
is caught.

## The doubts named in the request

- **C-174 after the rejection.** The forged change stands at a label's place in A's stream; B serves the space and
  holds the source and the space, so it passes step 4 in every row. Rows, chunks and vectors as before, an empty buffer
  and both cursors at the change are each a sentence of D-5 or D-7. Afterwards the sound publication applies, and both
  generations' rows equal A's, because a publication that is applied stores its chunks whatever its rank (G-3). I found
  nothing the rules do not give. In the second test the wait, the watermark below the change and no rejection are D-9
  and D-5.
- **The 130 tests after the first look at an unwritten register.** The HLCs asked are those of the write that gave the
  value; the defaults are the data model's. In C-173 a directory entry that agrees with a held row writes nothing and
  one that differs writes one change: decision 130 says both.
- **Silent words.** A side that ignores them fails: C-171, C-172, C-173 and the creation test of C-149 compare
  `Unwritten` with a set that is not empty; `ChunkSetsAtFault` likewise, but in the backup test, which cannot run
  without `ForgeHeldChunks`; `Chunks` null is not equal to an empty list. The two rows of C-171's second test in which
  the later write says "not restricted" pass already, and rightly.
- **`Unwritten` with `default(Hlc)`** is enough for both orders. It shows the difference between a default that was
  written and one that was not, at each site, at the restored instance before and after it catches up, and for the policy
  through a seed (finding 5 for the others).
- **C-167.** It asks what 126 says of a rejected change and no more, and does not ask the row above the cursor
  (finding 4). *Turned away at admission by a route a real peer could take:* yes in substance. A pull asks from its
  cursor on, but the puller drops only what is of another stream or beyond what it asked for, not what lies at or below
  its cursor, so a faulty peer's answer reaches the same check as the forged delivery does. The delivery differs in that
  it moves no cursor, and here there is none to move.
- **C-169.** Nothing is asked of B's own publication that 128 does not grant: it commits, its row has its own
  coordinates and hash, A's row is unchanged, the alert stands.
- **C-170.** Superseded, empty and not held by the exporter are each caught by the comparison of the whole set of names.
  "A backup judges nothing" is tested by something that would fail: the faulty chunks and the vectors must be there,
  field by field. That the report names none would not be enough by itself, since a restore's report never gives any.

## The five points

1. **A set whose scope lacks its page.** D-7: "its purge scope does not name both its source and the page or document
   **it gives for it**". A set that gives no page cannot be judged on it, so as the product's payload stands only the
   source is judged; C-174 agrees and so do the tests. But X-5 says that a set "whose scope does not name its source, or
   the page or document the source belongs to, is rejected", which is then false, and such a set, stored in the log,
   escapes a purge of the page and is served on. I recommend that the set carry its page: one member, nothing has been
   released, the model has it already, and D-7, X-5 and X-9 are then true as they stand. C-174 gets the words and the
   test a row. If the payload is to stay, X-5 must be narrowed, D-7 say "for a set, its source alone", and the model
   lose the comparison.
2. **No reason for R-9.** Enough: the rules name no reason at all, and the test asks for the rejection, the report, the
   log and the rows. It does let any reason pass, `AboveFence` too. The package that builds R-9 should give it one and
   close `DamagedReplayTests.cs:122-130`.
3. **The backup clause without nulls.** Acceptable: what the clause must catch is a judgement at the restore, and five
   faults catch it. The reason given is not quite true (finding 9).
4. **"Obtains or derives".** Right. G-8 has the site derive, compare, and ask its peer where the hash is another; D-4
   says "derive them or fetch them". No rule forbids asking earlier, and the test does not ask when.
5. **A member the build does not know.** Right, and by the rule's own words: D-9 names it, and G-3 rests a later release
   on it ("by a new member or a new operation, so that an older build waits"). It is not a contradiction. A word in
   C-174 ("or with a member the build does not know") would make the case say what its test does.

## The two filings

- **Decision 134 under `P1A-1/blank-media-type`: sound.** Decision 118 made subjects for this, and the row of 134 says
  that no case has it. It holds both sides to it, since the model answers a subject that is not marked as the product's.
- **The R-9 parts under C-166: sound for C-168 and C-170, not for C-166.** To take them out lets the two cases close, and
  the comment beside each says so. But before this C-166 had no test, and `CatalogueChecks` reports a case of a phase
  without one, as a failure once the phase is enforced (`tests/Alexandria.Testing/CatalogueChecks.cs:180-184`). Now it
  has four test runs that cover a small part of its row, and the only thing between that and a closed case is a comment.
  On the day the line comes out, C-166 and rule R-9 count as tested, whatever was written of titles, comments,
  settings, the reasons of an expunge and the titles in a seed. Ask: file them under a subject, `P1A-1/refused-text` or
  one of the package that builds R-9, naming C-168 and C-170 in the comment. C-166 is then again a case without a test,
  which is the truth. The second best is a line in the brief of that package.

## The three sentences

- **(a) P-9 and K-2, a refused request from an instance not yet known to be older.** The two sentences do not agree by
  themselves: K-2 has the site tell the current incarnation from an old one, and P-9 says that nothing beyond the
  versions is read. The measure exists: K-1 counts an acknowledgement where the incarnation "is the peer's current one
  **as this site knows it**". By that, a request from an instance the site does not know to be old is recorded, and the
  next message of the current one puts it right. The model is right, and the product's puller says the same of a refused
  answer. The rules owe two clauses: "as this site knows it" in K-2, and in P-9 "but for the incarnation that the message
  names as its sender's, which tells whose versions they are and is merged into nothing".
- **(b) T-4 and D-5, one order for all that is released.** Yes, by the words: T-4 judges "the buffer" in every exchange
  and D-5 takes "the buffered changes in the order a pull takes them", with no exception for a reason. The separate pass
  for one stream before each of its batches (T-4) is another moment and not another order. "Whatever each of them waits
  for", in D-5, would end the question.
- **(c) D-5, a change that passes the skew check and then waits.** It is general: "as any change that waits for a
  dependency is" refers to the sentence before it, which speaks of every such change. So in the example, all of it
  released in one handshake, the revision is judged after the purge and is a no-op, as the product has it. One thing is
  not said. D-5 has a purge bound a part of a **batch** (X-4), and a handshake has no batch. If a released purge bounded
  the judging too, the revision would be judged before it, and applied. The rows end the same; the recorded disposition
  does not. Say it: "a purge released from the buffer bounds nothing: the buffer is judged in one transaction, and what
  waited is judged at its end". Whoever writes it should look at `docs/architecture/multi-site-replication.md` first,
  which says that each purge is a transaction of its own so that purging a large project never holds its thousands of
  locks at once (near line 328). A site that is upgraded and releases a project's purges, all waiting as unknown, does
  in the handshake what that sentence says never happens. That is not new here and I have not weighed it further.

## Runs that would settle a point

- **Finding 1:** after the follow-up is built, one test of the kind asked. On today's product the change waits as unknown,
  before the dependencies, so a run today shows nothing.
- **Finding 2:** the C-174 rows against the model as it stands, once it has `ForgeInLog`. I expect the three named to be
  the ones it cannot answer.
- **Finding 3:** C-168 against a product changed on purpose to judge the contest before the form and the hash for a row
  already held. I expect it to pass with `ownRow`.
- **Findings 4, 5 and 11:** the added rows, on both databases.
- **The assertions never seen to pass:** C-171 to C-174 and the two C-149 tests with the pending list ignored, against
  the product on both databases and against the model, before either engineer takes a line out. I have only followed them
  by reading.

## What I did not read

The model beyond the places cited, so I do not say how much of the contract's new words it lacks; the fuzzer, but for its
use of the forgeries; the documents beside the rules, the data model and the lines cited; the other tests of the package,
but for the sign-in name's; and the seed's format in the product. For findings 3 and 4 I searched the older suites by
word and did not read them through.

# Second reading

Read by commit: `856dbb1` on `feature/p1a-1-follow-up-spec` (pull request 222), what was added since `257fcf6`, against
decisions 135 to 139 and the rules and cases they changed. Nothing was built and nothing was run. Paths are as above.

**Answer.** The pull request may be merged as it is. I followed every new test to its end, the assertions that have
not run hardest, and found none that a product keeping the rules would fail. All the new cases are pending, so a gap
in one of them misleads nobody until its line goes. One gap is worth closing before that: finding 14, before the line
of C-178 is taken out. One finding is medium and six are low; none is high.

## Medium

**14. The four stops of C-178 pass over the two bounds the case speaks of.** `ReleasedPurgeTests.cs:289-327`, with
`parts` at line 298. What is released before the batch is, in order: the creation, the first purge, a change after
it, the second purge, a change after it, and then the batch's own purge. The test stops at the creation, at each purge
and at the batch's, and never looks at the two changes between, `BeforeSecond` and `LastDeferred`. So two wrong
sides pass all four rows, and the failure test beside them:
- one that commits the parts up to the second purge and puts the last released change into the transaction of the
  batch's purge. X-4 forbids exactly that ("What a judging before a batch releases is never in the transaction of a
  purge that the batch brings"), and the test's own comment claims to catch it. It is also the likeliest mistake, since
  today the judging before a batch runs inside the first transaction of the batch;
- one that begins a new part before a released purge and none after it, so that the change after a purge shares its
  transaction. "Then the purge alone" is asked of the override only (`OverrideStagesTests.cs:113` and `123`).

Ask: `parts` of six, `[Creation, First, BeforeSecond, Second, LastDeferred, OfTheBatch]`, a row for each, and
the comparisons at lines 321 and 322 with the new indices. Nothing else changes, and a side that keeps X-4 passes all six.

## Low

**15. "The purge alone, with what waited only for the entity it puts in the purge set" is asked of no handshake.**
`OverrideStagesTests.cs:56-60` stops the next exchange after the first creation and not after the purge;
`ReleasedPurgeTests.cs:136` has nothing released after the purge. The half about what waited is asked nowhere. One test
does both, and answers the second question below. B's build does not know a page's creation. A creates a page and B
holds the creation as unknown; a forged copy of an update B has (`ExtraDependency` on that page) waits for it. A, ahead,
purges the page and writes a label, and both are deferred. The clock passes, and a handshake is stopped at
`Settled(purge)`: the copy is settled too, as a replay, the creation has left the buffer as a no-op, and the label
is still held.

**16. T-6's "it is refused there or not at all" is asked only of an exception.** `OverrideStagesTests.cs:101-130`. A side
that runs each later part as a write, with the guard of T-5 in front of it, answers with a refusal when the clock jumps
between the parts, though its event stands. `Interrupted` can ask it as it is: `Interruption.Clock(JumpWallClock)` at
`OwnChange`. The override is then committed, nothing is still deferred and all is applied.

**17. A raise of the clock and its event in two transactions pass C-179.** `OverrideStagesTests.cs:37-39`. `OwnChange` shows
the event and nothing shows a raised clock, so a side that raises first and writes the event next is never stopped
between the two. That is the one state decision 139 orders the stages against. The comment claims the catch. Ask for a test the product owes of
itself, or a moment for the instance's last HLC; and until then take "a raised clock" out of the comment. The event
written last or after the changes is caught.

**18. The order among the changes judged at the end is in no test.** Decision 138 has them taken in rounds and says that the
model must change for it. C-180 asks only the clause on skew, and the two histories added to the fixed seeds have
nothing that waits for a dependency. It shows in a disposition. Three changes X, Y and W of one stream, in that
order, are released with a creation Z of a later stream: X waits for Y, Y and W wait for Z, and X and W write one title.
In rounds Y and W are judged first and X, the earlier, is superseded; a side that takes the lowest that is ready applies X
and then W. Ask for that test, under
C-180 with half a sentence, or under a subject of decision 138. Without it only a difference in the fuzzer
would show that the model has not followed.

**19. A `Stop` is a stop of the service and not a crash.** `Actions.Interruptions.cs:47-51` says "as a crash stops it: no further
transaction of it begins", and `Hosting/InjectedFaults.cs` that every later yield throws until the host is stopped. In
the engine the place is given up first (`SimulatedWorld.Interruptions.cs:69-72`) and the host is then stopped in the ordinary
way (line 90), which commits one transaction more: the running-time counter, as K-2 asks of a stop. A crash would lose
it. No new test measures an age across the stop, so none is wrong. Ask for the words, not the code: what is left is what was committed
and the counter stored as at any stop.

**20. What the optional test of C-174 shows is in no case.** `ContradictingChangeTests.cs:152-178`. See the third question.

## `Interrupted`

- **Does it bend the contract to one side's transactions?** No. Every host already had to await `Yield` before each
  transaction, for the races. The moment is read from what is committed, so more yields and more reads do no harm. A side
  that commits everything at once reaches the moment `AtTheEnd`, and every test of a bound asks for `BetweenTransactions`.
  A yield inside an open transaction, or parts made with savepoints, shows nothing committed, so it does not pass for a
  bound. A side that cuts finer than the rules does fail in places: a creation and what waited for it in two transactions,
  in C-177 and C-178. That is right, since D-5 has what waited judged "at the end of the part that released" it.
- **Is the moment always the bound the case means?** Yes, but for finding 14. C-177: the creation settled is the end of the
  first part, and the revision and the watermark are looked at there. C-178, the failure: `BeforeSecond` is settled in the
  part before the second purge, so the next transaction is that purge's; if a side reads first, the read fails in its
  place, and the state asked is the same. C-179: the event; then the first creation; then the purge, where the later
  creation must still wait, so the purge's part is shown to end there. C-180: at `Held(first change)` the clock moves
  between the parts of the batch, or after it at a side that has one part, and the test allows both. The product reads its
  wall clock inside the transaction, after the yield, so the step is seen by the next part.
- **After a `Stop`** the state is a committed prefix, on both databases: the exception comes where a transaction would
  begin, so none is open and none is in flight, and what the service held in memory goes with it. The tests take it for that
  and no more. It does not model a stop inside a transaction, which is the databases' own affair. For the counter see finding 19.
- **`StillDeferred`.** The contract's words are the right reading of T-6: how many *of the changes it accepted* are still
  deferred. The author's reading, all of the origin that wait for skew at that moment, is the same number unless a pull that runs
  beside the override defers a new change of that origin. The tests have no such pull and hold both readings. Keep the
  contract's words. It is right that null fails, and that none is 0.
- `InterruptionTests.cs` asks each interruption, a host that swallows the exception, a failure wrapped in another, both ends
  and nesting. `OwnChange` is there only as a mistake (line 221); C-179 would show it broken.

## The answers to the first findings

3, 5, 7, 8, 11 and 13 are answered as asked.
- **3** (`DamagedReplayTests.cs:40-70`). The source is B's own, so A's copy loses G-3's contest; both faults, the row, chunks and
  vectors as before, and no alert that two outputs differ. A side that settles the contest first gives `Superseded` and
  fails.
- **4** (`ServedRejectionTests.cs:123-157`). Both rows are there, the rejected copy and the replayed one, and what is served is
  compared as a whole list, so neither the copy nor a gap can pass.
- **6.** The check now says what is true. The refused text stands under `P1A-1/refused-text`, pending, with R-9 among its
  rules. C-166 has neither a test nor a line, so it is reported as a case without a test, and is enforced as one at the
  gate of its phase. When the package of R-9 takes the subject's line out, the rule will count as tested; C-166 will
  still be named until it has tests of its own.
- **9.** The words are right, and the new row of the backup test, a null block, is sound: a location is read back with options that
  do not hold a value to its nullable annotation, so it can be stored and read, and the restore keeps it.

Of the rows that have never run (C-174's new ones, C-169's addition, C-168 as in 3): `SetOfAnotherPage` with no rows held is the
one to watch. The generation's row is not there to compare with, so it catches a side that reads the page from that row and
not from the source's. In C-169, B's row has A's hash and B holds the chunks, so step 6 of D-4 applies the set. I found
nothing in them that the rules do not give.

## The three questions

1. **Two things that cannot be asked through the contract.** I agree, for both. `Interrupted` does not change this: its three
   interruptions act on one instance, and none alters a message or puts an instance back. The request with no
   incarnation needs a request made by hand and given to `Respond`, as `Product/ConcludesNothingDirectTests.cs` makes them.
   That each part asks again belongs beside `Product/GoneBackDirectTests.cs`, whose batch that is answered after the instance
   stopped is the same question. A fourth interruption, one that performs another action at the moment, would make it
   testable for both sides. It is not worth a word of the contract for one clause, but the model will have parts too, so the
   clause should be filed for the modeller as well.
2. **What waited only for the purged entity.** Worth half a sentence in C-178 or C-179 and the test of finding 15, which is
   needed anyway for the handshake. A side that leaves it for a later part ends with the same rows, so it is low.
3. **The optional test names D-7 and X-9 only.** It hides no loss of cover: D-10, X-2 and X-7 have tests of their own. What it hides
   is the behaviour: the one case that decision 136 leaves open, and that an expunge of the source ends the wait and takes the
   text, are in D-7, X-5 and D-10 and in no case, so a later reader could drop the test as an extra. Ask for one sentence in C-174 with
   D-10, X-5 and X-7 among its rules; the test then names them.

## Beside the request

`KnownFindingTests.cs`, `d5-a-change-waiting-beside-a-purge-released-with-what-it-waits-for`, and the passage on it in
`docs/implementation/fuzzer.md` ("One difference is left, and is the model's") came with the merge. That history is C-176's. By
decision 139 the model's answer is now the right one, the revision applied before the purge, and the product's is the one to change. The
sentence of D-5 they rest on has been replaced. Correct both before someone changes the model to agree with them.

## Runs that would settle a point

- **Finding 14:** C-178 as it is and with six stops, against a product changed on purpose to judge the last released change in the
  batch's first transaction. I expect the first to pass and the second to fail.
- **The assertions never seen to pass:** C-168, C-169, C-174 to C-180 and `P1A-1/refused-versions` with the pending list ignored, on
  both databases and against the model, before either engineer takes a line out.

## What I did not read, second reading

What the merge of develop brought besides: the model's changes and `Model/FuzzRange106001ModelTests.cs`, and the fuzzer but
for the two new histories on D-5, the known finding above and the oracle's part of the diff. The tests of races and the
older suites were searched for the override and for the order of a judging, and not read through; the tests of theirs that I opened
ask nothing that decision 139 changes. The generic plumbing of `SimulatedWorld.cs` was read only where it meets `Interrupted`.
