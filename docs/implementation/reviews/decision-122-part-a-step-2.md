# Review of step 2 of part A of decision 122

> **What became of this review.** One reading by the adversarial reviewer of `0eba8ba..8e5d7cf`: the product's build of
> the log start, of the registration again and of decisions 153 and 155, with the model's part of decision 155. The
> silent divergence of seeds 104,362 and 105,422 is closed in every place that was found to compare. Nothing of
> decisions 154 and 157 is built ahead. Three things are to be mended or ruled (S1 to S3), and none of them opens the
> divergence again. The rest is tests that are missing and words. Nothing is mended here.
>
> **Since then.** The product's engineer mended S1 and S2, wrote the tests that S4 and S5 name, and put the comment of
> `ResponderGoneBack` right (S6). The modeller mended S3. A second reading, of `8e5d7cf..1bef825`, finds the mends right
> and is at the end. It leaves S7 to S12, none of which need hold the merge. Of S6 the words of K-4 are open.

Read against K-1, K-2, K-4, I-5, I-6, I-7 and I-10, cases C-152 to C-158, C-163 to C-165, C-195 and C-196, rows 48,
122 and 152 to 157 of the ledger, and the brief. SQLite and the model only.

## In short

| | Finding | Whose | When |
| --- | --- | --- | --- |
| S1 | "No peer left" is asked of all rows at once. With a second row an enabling is closed for good, or a restore opens having asked nobody | the product | before the merge, or by a ruling |
| S2 | A seed names the row at its starting cursor before the cursor's own change. After a faulty peer every seed is then refused as gone back | the product | this step: one line |
| S3 | The model does not compare at the load of a seed; the product does | the model, and half a sentence of the rules | before the fuzzer meets it |
| S4 | A path where the report cleared at a first registration does harm, and no test holds it | a test | this step |
| S5 | What nothing catches: twelve sentences, five of them worth a test now | tests | as each says |
| S6 | Words | comments, K-4 | any time |

## Findings

### S1. "No peer left" is asked of every row at once, and not of the peer that was called

- **Where:** `NoPeerLeft` in `SiteService.Restore.cs`, `peers.Count != 0 && peers.All(p => !p.IsPeer)`, used by the
  load, by the enabling's first look, by its transaction (new in this step), and by the open check. The model asks
  whether the site holds the row of the peer it called, and whether that row says deregistered.
- **Can a site hold two rows?** Yes. `RegisterPeerWrite` takes any identifier but the site's own, so an operator who
  mistypes one has registered a site that does not exist. Deregistering it leaves its row. No seed leaves one: a
  seeded site starts with its exporter's row alone. The contract cannot say any of this, since it names a peer by an
  instance, so neither the specification tests nor the fuzzer can meet it.
- **What I ran, the mistaken row registered.** A holds B and a mistaken site, both registered. It is restored
  isolated and enabled, and deregisters B while the call is under way. B's current incarnation answers and holds one
  change more.
  - With B's row alone the enabling goes on without B, completes, and opens. That is decision 155.
  - With the second row there, the answer is taken: the site is in maintenance with B's mark. It pulls nothing from
    B, the completion answers `Replaying` each time, and registering B again is refused as read-only. This is the
    harm that row 155 was written against, "a site that was open and writing is closed until it is restored again".
  - The same comes when B was deregistered **before** the enabling began. That is older than this step (row 48): K-4
    says that nothing is asked of such a peer, and the product asks.
- **What I ran, the mistaken row deregistered and none held of B.** A is restored from that and pointed at B, which is
  up and has A registered.
  - With rejoin: B is never asked, no peer is registered, and the restore opens at its completion, not degraded.
    Without the mistaken row the same restore asks B, registers it and waits for its mark. K-4: "a site that holds no
    peer row at all is not so left: it asks the peer its restore was pointed at". Of a row for some third site it
    says nothing, but B is not a peer that the "loaded rows hold deregistered".
  - Isolated and then enabled: B is not asked either. It is registered all the same, and no mark is taken from it.
- **Why it matters:** the first is a dead end, and only a further restore leads out of it. The second skips the wait
  for what the site itself wrote after the backup and only B holds (I-7), and the comparison before adoption, and says
  nothing of either. Both need a slip of an operator first. It is one that nothing corrects: the row of a mistaken
  site cannot be removed.
- **Whose fault:** the product's. Row 155 asks for "one look ... whether the site has deregistered the peer", and row
  157 says what that means: "the site holds the peer's row, and that row says deregistered". Part B builds row 157 on
  the same question, so the wrong reading would spread to the open check.
- **What to do:** ask of the row of the peer that is called. An answer names its site (`Responder`), and a load knows
  the site it was pointed at. For a call that is not answered, the link alone does not say who was called, and the
  site it is pointed at would have to be handed to the enabling as it is to the load. A smaller way is to refuse a
  second peer while the product has one (K-4 would need the sentence). It ends the first history. It does not end
  the second, where the mistaken row is deregistered already.
- **How sure:** certain of what the product does, run. The model by reading: its contract cannot make the state.

### S2. A seed names the row at its starting cursor before the change the cursor itself names

- **Where:** `SiteService.Seed.cs`, `ChangeAtCursor(cursor.Stream, at) ?? (cursor.ReceivedSequence == at ?
  cursor.ReceivedChangeId : null)`. The model takes the cursor's own name first where the two positions meet, and
  the row or the log start only where they do not.
- **When the two differ:** a row stands at a sequence that this site had not received yet, as only a faulty peer
  brings one. The genuine change then arrives there, and is turned away as coordinates reused. The cursor passes it
  and names it (D-5), and the row stays the other one.
- **What I ran:** a change is forged at B's next coordinates and reaches A first. A pulls the genuine one, which is
  rejected. A exports a seed, and B is seeded from it.
  - The model: the seed opens.
  - The product: the load stops as gone back, having adopted nothing, whether or not A has pruned its rows. The seed
    names the forged change, B keeps it as its log start, and A's answer to the call names the genuine one. For
    as long as A receives nothing more of that stream, every further seed from A stops in the same way.
- **New in this step.** The seed named the row before too, but the seeded site had nothing at that sequence to compare
  with, and so concluded nothing.
- **A second trace of the same:** A's own log start names the forged change once its rows are pruned, where the
  model's stays below it. The product cannot know of a row that it was forged. At the head it can: the cursor names
  what was received there.
- **Why it matters:** a false stop at the last remedy, a seed, after a fault of another kind. It needs a faulty or
  hostile peer, and the contract keeps this forgery to a receiver that holds the original, so the fuzzer will not
  bring it.
- **What to do:** the cursor's own name first, where `ReceivedSequence == at`. With that change put in, both seeds
  open. A direct test beside `A_seed_names_the_change_at_each_starting_cursor_whose_row_is_pruned...`. For I-10, "in
  its row of that change, with its own cursor, or at the stream's log start", the row meant is that of the change
  received, and the words can stay.
- **How sure:** certain, run on both sides.

### S3. The model does not compare at the load of a seed

- **Where:** `LoadSeed` in the model's `SiteLogic.Restore.cs` calls no `ShowsGoneBack`, and the start and the
  completion of a load that has not adopted ask `pending.Restore is not null` first. The product compares at every
  load (`AdoptUnderExclusion`).
- **Since when it matters:** a seed brings no log, so until decision 122 there was nothing to compare. Its log starts
  are something.
- **What I ran:** A and B are backed up. B writes x, A receives it and exports a seed. Both databases are put back. B
  writes y at x's sequence, and A receives y. Now the seed is loaded for B. It names x where A holds y.
  - The product stops the load as gone back before it adopts: `NotAdopted`, and A learns of nothing.
  - The model adopts. A learns the new incarnation and retires B's old one. The first exchange then stops the site
    as gone back, and it refuses writes as read-only for that.
- **Who is right:** the product. The two histories have parted, neither site would ever get what the other holds
  there, and both sides stop. I-10 has an instance compare "what it is told of every stream of its own site", names
  the answer to the incarnation call among what tells it, and speaks of "a load that has adopted nothing yet". Only
  its sentence on where the stop comes says "a restore".
- **Why it matters:** the drawn histories have backups put back and seeds exported early, so the fuzzer may meet this
  as a difference between the two, and it would look like a fault of the product.
- **What to do:** the model compares at the load of a seed, and at the start and the completion of one that has not
  adopted. "A restore, or the load of a seed, that finds so of its loaded rows" in I-10 and in `Semantics.cs`. A
  specification test with this history binds both sides.
- **How sure:** certain, run on both sides.

### S4. A first registration that comes after the report, and not with it

- **The question (f):** the engineer found no test that fails where a **first** registration clears the report too, and
  holds that every restore path writes the state it holds after it registers.
- **What I found:** true of the four paths of a restore, by reading: the adoption, the enabling, the completion that
  takes its mark, and the exchange that registers the peer it waits for. It is not true of the registration that an
  operator makes by hand.
- **The history, run:** A's backup holds B's `Site` row and no peer row. It is restored isolated and pointed at B. B's
  current incarnation answers the load's call, and its report is kept. The operator registers B by hand, as K-4
  allows. The report is still there. With the wrong reading put in, it is gone, and all the other tests that were run
  pass. The `Site` row was put into the backup directly, as the engineer's own test does. By reading, a real history
  gets there where a restore that rejoins has exchanged with B while its clock did not let it write, so that it could
  not register B yet, and the operator accepts the time and registers B first.
- **What it costs where it is wrong:** until the next exchange the site asks no older instance for its own retired
  streams, and a restore that rejoins does not open. An exchange mends it.
- **What to do:** nothing in the code, which is right. This history as a direct test, and the comment of
  `A_first_registration_keeps_the_report_of_the_answer_that_brought_it` pointing to it for the write's own part.
- **How sure:** certain, run.

### S5. What nothing catches

Each wrong reading was put into the product by itself, and nineteen classes that bear on this step were run on it, 341
tests. Six were caught (see "What was run"). These were not:

| The rule's sentence | The wrong reading | What to do |
| --- | --- | --- |
| I-10: "Where it concludes nothing of that stream ... it serves nothing of the stream and says that it holds another change there", where the change is the one at the log start | The responder's second comparison (`Differs` in `ResponderGoneBack`) asks the row alone. It then answers with nothing and says nothing, so that a restore that asks "would otherwise wait for good", and the alert of a parted stream does not come | **The one to write first.** `The_responder_compares_a_request_for_changes_with_its_log_start` has only the case that stops. Beside it: a restored site, its retired stream pruned to its head, asked from there by an instance that it does not know, naming another change. I ran that history: right as committed, wrong with the reading in |
| I-10: "An instance compares what it is told of every stream of its own site", at the load of a seed | A seed's load compares nothing | A specification test, with S3 |
| K-4: "a first registration" keeps the report | It clears it | S4 |
| K-4, row 155: "whether the site has deregistered the peer" | Any row that says deregistered counts | S1: a direct test with two rows |
| I-10: a seed names the change "in its row of that change, with its own cursor, or at the stream's log start" | The order of the three, either way round | S2 |
| K-4: "it records nothing of the refusal" | A refusal for the rule version is recorded on the deregistered row | One more row in `A_pull_refused_after_the_site_deregistered_the_peer_records_nothing_and_stores_the_counter` |
| I-10: "Told of such a stream by an older one", a stream whose incarnation it does not know: of a stream that the instance does **not** write under | The stream it writes under raises the alert of a parted stream too | Leave it. Decision 154 rules this case anew, and C-197 has it in part B |
| The same sentence: by an **older** instance | The current one's word raises that alert too | The same: C-197 and C-198 |
| K-4: "it counts for nothing where the instance that gave it is no longer the peer's current one" | The second half of the condition, that the giver is not in the retired map, left out | Leave it. The first half is held by C-165. The model has no second half, and I found no history in which a site's row names one incarnation as current and as retired |
| K-1: "It never falls", for a second change pruned at the same sequence | The first is kept. The product replaces it, the model keeps it | Leave it. By reading no row is stored at or below what was received, so there is no second one |
| K-1: "The transaction that prunes writes it with the rows it removes" | Not a wrong reading but half a test: `What_is_pruned_and_the_log_start_are_kept_together_or_not_at_all` has the row lock alone | A theory over both mechanisms, as the first test of that class is. I ran it with the single committer, and it passes |
| K-4: a registration again is refused with a number, and otherwise committed | `RetentionHistoryTests` passes over any other refusal | See (g) |

### S6. Words

- `ResponderGoneBack`: "Where the row has been pruned meanwhile nothing is concluded and the answer is empty". Since
  this step something is concluded where the row pruned was the last one, at the log start.
- K-4 on decision 153 says "as deregistered or as not registered", and the product records no refusal of any kind.
  "Of whatever kind" would say what both sides show (see (b)).
- `NoPeerLeft`: its summary says "Phase 0 has one peer". Nothing holds the site to one (S1).

## The points asked, one by one

### (a) Every place of the comparison

All go through `GoneBackCheck.HeldAt`, by reading each caller:

| Place | How |
| --- | --- |
| The puller, of the answer to its handshake | `Judge` |
| The responder, of a handshake | `Judge` |
| The responder, of a request for changes, of the puller's stream and of its own | `Differs`, and again under the exclusion `ShownOf` and `Differs` |
| The answer to the incarnation call at a load, at a start, and at the completion of a load not adopted | `Judge` in `AdoptUnderExclusion` |
| The same at an enabling | `Judge` in `EnableTransaction` |
| The same at a completion with its mark pending or standing, and at a start or a completion that finds the site adopted | `Judge` in `CaptureMarkTransaction` |

The puller that is told `HoldsAnother` takes the responder's word and compares nothing. The admission reads the rows
alone, as D-7 has it. In every place the comparison comes before the rule version is looked at.

**A false stop.** None in a site that has not gone back and whose peers are sound. Tried or read:

- *a log start of a peer's stream copied:* a restore keeps it with the cursor beside it, and a seed carries none, only
  its cursors;
- *a seed whose cursor names no change:* the log start then names none and is no evidence;
- *a retired stream after two restores, with pruning before each:* run on both sides (the second world of (e)), with
  exchanges both ways afterwards. Nobody stops. The one alert is the peer's, of pruned history, which is right there;
- *a pass cut between its parts:* each part writes the log start of what it removed itself;
- *a backup between the prune and the log start:* there is no such state. By reading: the rows go by `ExecuteDelete`,
  the log start by the `SaveChanges` that ends the transaction. With the row lock both are in one database
  transaction, on either provider, and where the save fails the transaction is rolled back. With the single
  committer both are inside one savepoint, and what is undone is undone to it. On SQLite both were run (S5).
  PostgreSQL was read, not run;
- *a row above what was received:* counts for nothing, and does not move a log start.

The one false stop found needs a faulty peer first (S2).

### (b) The engineer's two readings

- **A pruned row above the stream's head does not move the log start.** Right, and no ruling is needed. I-10 has it, "or
  above what it has received: neither is evidence", and I-7 with decision 126 has such a row for no part of the
  stream. The model does the same, by its mark on a forged change. The two differ in one place, a foreign row at
  or below the head (S2).
- **No kind of refusal is recorded at a deregistered row.** Right in what it does. The sides differ inside and nowhere
  else. I ran a refusal for the rule version that comes after the deregistration on both: the pull answers with it,
  the peer's row is unchanged on the product, and what the contract shows is unchanged on the model, which does note
  the versions in its record. No alert on either. Where the puller finds by itself that the versions do not fit, both
  write it on the deregistered row, by reading. K-4 has the reason: "While a site is deregistered nothing it
  reported is read", and a registration starts the peer with no report. No ruling is needed. Three words in K-4 would
  make it the rule's (S6).
- **Beside it:** a handshake that *completes* after the deregistration is recorded on the deregistered row, on both
  sides alike: the time of the last success moves. No decision reads it, and the registration again clears it.

### (c) The third giving place

Right by the rules: I-10, "a restore gives it in the same way to the cursor of the incarnation it retires", and K-4,
"enabling replication after an isolated restore is such a restore". The model gives the same identifier there, the one
it keeps of its own last change. **There is no fourth.** Every write of a cursor in `src` was read: the receiver's
names the change that comes in; the load's, the third place and the seed's load name what they hold or are given; the
merge of incarnations writes none. The creation time beside the identifier is still read from the row alone at both
places of a restore and in the seed, so it is missing where the row was pruned. It serves the lag of T-7 and nothing
else, was so before, and is so in the model.

### (d) Decision 155, side by side

- The conditions differ where the site holds more than one row, and only there: S1. With one row or none the two are
  the same: a row that says deregistered sets the answer aside, a registered one and none do not.
- **The order.** Nothing is made of the answer before the look on either side, by reading. The product compares, which
  only reads, and then clears the call; no clock is merged, no counter stored, and no report kept. A refusal is
  recorded in a transaction of its own before that, which at a deregistered row records nothing. The model compares,
  looks, and takes nothing.
- **The peer's report kept from the answer.** Nothing can read it, on either side. What reads it is what may be asked
  of an older instance, which needs an exchange, and no exchange is made with a deregistered peer; and the open
  check, which on both sides asks first whether a peer is left. The registration again clears it on both. The
  product's tests hold that it is not kept.

### (e) The number at a registration again

Counted by hand first, and then run. The product and the model gave the same number in each.

| World | By hand | Both |
| --- | --- | --- |
| Two retired streams, each acknowledged to two below its log start, and the present one, of which nothing is pruned | 2 + 2 | 4 |
| The same, once the present stream is pruned to its head, 3, and none of it was ever acknowledged | 2 + 2 + 3 | 7 |
| B is seeded, and its exporter has asked it nothing. It deregisters the exporter and registers it again. Its earlier stream starts at 4, by the seed | 4 | 4 |
| The same, once the exporter has pulled twice | 0 | nothing asked |
| B first acknowledges while A holds no `Site` row of B, and the row comes with a later exchange. The log start is 10, the acknowledgement 7 | 3 | 3 |
| B is restored and A does not know it yet: the word of B's earlier instance counts | 9 - 7 | 2 |
| The same, once A has learned of the new instance and deregisters B again | 9, from the first change | 9 |

The third is much asked for nothing lost, and is by the letter of K-4, as the review of step 1 said.

### (f) The report cleared at a first registration

S4.

### (g) The tests that were changed

- **`FuzzerRound3Tests`, finding 55.** What the rules ask. A prunes two changes that B never acknowledged, and K-4 asks
  for the number, 2: the deregistration and the change after it. What the test is there for is as it was.
- **`ConcludesNothingDirectTests`, `The_alert_is_not_raised_where_nothing_lies_above_the_fence`.** What the rules ask.
  The test had an older instance name a **forged** change at the fence and expected silence, which I-10 and C-164 do
  not allow. It now names the change that is held there. The other half, another change at the fence, is asserted by
  the C-164 tests.
- **`RetentionHistoryTests`.** Right, with one hole left open. A first refusal as unacknowledged is answered with the
  numbers given, and that is asserted. A first refusal of any other kind passes unseen, as it did before, and the
  history then goes on with B deregistered. Assert that the outcome is either committed or unacknowledged.

### (h) Decisions 154 and 157

Not there. `Judge` reads the streams whose incarnation the peer does not know from an older instance only, and only
those the site does not write under. `Heard` keeps nothing of them. The open check is as it was.

### (i) What is not tested

S5.

## What was run

All on SQLite unless it says the model, each under a hard time limit, at `8e5d7cf`, filtered to classes:

- The nineteen classes as committed, 341 tests: all pass.
- Fifteen changes to the product, each by itself, on those 341. **Caught, six:** an acknowledgement that counts
  whoever gave it; a row above what was received taken for one that is held; the report of the answer that is set
  aside kept; the cursor of the third place named from the row alone; the cursor of a load named from the row alone;
  a log start moved by a row above the head. **Not caught, eight,** all in S5: the report cleared at a first
  registration; the retired map left out of the count; the two clauses on the streams whose incarnation the peer does
  not know; the responder's second comparison by the row alone; a refusal for the rule version recorded; a seed's load
  that compares nothing; any deregistered row taken for "no peer left". The fifteenth is the remedy of S2, with which
  all pass.
- The tests of the prune's port as committed, with the first log start kept at an equal sequence, and with the single
  committer: six pass each time.
- Histories of the reviewer's own: the seven counts of (e), S2 and S3 through the contract, on the product and on the
  model; S1, S4, the first row of S5 and the refusal for the rule version of (b) on the product's own sites; that last
  one on the model's own host too.

The changes and the reviewer's tests are taken out again.

## Not looked at

- PostgreSQL was not run. What is said of it is by reading.
- The fuzzing project, which another engineer is changing for this step.
- Part B, but to see that nothing of it is there.
- The command line and the pages: what an operator is shown of the two numbers was read in the product's text alone.

## Second reading

Of `8e5d7cf..1bef825`: the product's mends of S1 and S2 and its tests for S4 and S5, and the model's mend of S3. Read as
before, and run on SQLite and on the model at `1bef825`.

**In short.** The three findings are mended as the rules have it, and the silent divergence stays closed. S2 and S3 are
done. S1 is done wherever something names the peer. It leaves states in which nothing names it, or in which two things
name it differently. In one of them a restore that opened before the mend no longer does (S7), and one is new (S9). Each
needs two slips of an operator, or a link that nobody has built yet. Nothing here need hold the merge. S7 has a small
mend that needs no stored field.

| | Finding | Whose | When | How sure |
| --- | --- | --- | --- | --- |
| S7 | A completion that is given the link of a deregistered peer, and finds the mark pending, does nothing: the restore never opens | the product | before part B builds row 157, and now if it is cheap | certain, run, the remedy too |
| S8 | The load takes a mark from an answer whose site is deregistered here, and so does the completion. The enabling does not | the product | with S7, a few lines | the load certain, run; the completion by reading |
| S9 | A link that names no site, or another than the restore's peer, is passed over in silence | the product | when the first real link is built, at the latest | certain, run |
| S10 | The model still asks all rows at once for a restore's mark and for its opening | the model | with row 157, in part B | by reading |
| S11 | Words: I-10 and the contract speak of a restore alone | documents | their next change | certain |
| S12 | Two parts of the mend of S1 are held by no test | tests | this step | certain, run |

### S7. The gap that the engineer reports

- **The state.** The loaded rows hold B deregistered and another site registered. The restore adopts while nothing names
  its peer, so all rows are asked, one is registered, and the mark is pending. From then on a completion with B's link
  finds B deregistered, asks nothing and writes nothing. The open check finds the mark pending and answers `Replaying`,
  each time.
- **There is more than one way in,** and it needs no refusal for the clock. Each of these was run:
  - the adoption is refused, and tried again by a completion or a start with no link;
  - the load is given neither a link nor a peer, and adopts at once;
  - the load is pointed at the other site, which does not answer, and the completion is given B's link.
- **Against `8e5d7cf`,** whose question is the one from before this step. There the completion asks B and takes its
  mark.

  | B | Before the mend | Now |
  | --- | --- | --- |
  | holds nothing that the restore lacks | opens | never opens |
  | holds more | never opens | never opens |
  | has deregistered this site too | never opens, and the other site's row carries the refusal | never opens, and no refusal is recorded |

  So it is worse in the first case and no worse in the others. With the acknowledgement the restore opens degraded,
  before the mend and now. The way out is to restore again, by reading.
- **What the rules say.** K-4 answers it: a restore "asks nothing of a peer that its own loaded rows hold deregistered",
  what its rows hold "is its mark still", and "a site so left with no peer restores as a site with no peer does". The
  mend needs no ruling.
- **A mend without a stored field.** Where the completion finds the mark pending and the site of its link deregistered
  here, it writes what the adoption would have written: the mark from its own rows, not pending, with no giver. I put
  that in, as one transaction that looks again under the exclusion and leaves alone a restore that has a peer yet to
  register, some twenty lines. With it and the mend of S8 every history above opens at the first completion with B's
  link, and the 55 tests that were run beside them pass.
- **What the stored field would add.** A restore tried again with no link would know its peer without being told, and in
  the third way in it could tell a restore that waits for the other site from one that is left with nobody: with the
  small mend that one opens on the word of the completion's link. The model stores the site. The field can wait for the
  next change of the schema. The dead end need not.

### S8. The site that answers is looked at by the enabling alone

- **Where:** `AdoptUnderExclusion` and `CaptureMarkTransaction`. The summary of `NoPeerLeft` has "the peer meant is the
  one that answered, or the one ... pointed at". That is so in the enabling's transaction and in no other.
- **What I ran:** B deregistered here, another site registered, and a load over a link that names no site, or a wrong
  one. B answers and names itself, and the load takes its mark. Where B holds one change more the restore never opens,
  as in S1. An enabling in the same state goes on without B, as it should.
- **K-4:** a load "takes no mark from its answer".
- **What to do:** after the comparison of I-10, ask for the row of `call.Responder`, and set the answer aside as the
  enabling does. I ran that at the load.

### S9. A link may say nothing, and it may contradict

- **It says nothing.** `IPeerLink.Site` is null unless a link gives it. For such a link the old question over all rows
  stands, and each harm of S1 with it. Run: with a mistaken row deregistered and none of B, the load asks nobody and
  opens. Where B is deregistered while an enabling's call is under way, and the call is not answered, the site stays
  isolated; where it is refused, the refusal goes to the other site's row and fences this one. No link in `src` exists
  yet, so nothing says that the real one must give its site. **Do:** make the member required.
- **It contradicts the peer that the restore was given. This is new.** The rows hold B registered and a mistaken site
  deregistered. The restore is given the mistaken identifier as its peer, and B's link. The peer given wins: nobody is
  asked, no mark is taken, and the restore opens, not degraded, before it has what B holds of the site's own writes.
  Before the mend B was asked. By the letter of K-4 it is right, since the restore was pointed at a site that its rows
  hold deregistered. **Do:** refuse a load whose peer and link name two sites.
- **It names a wrong site, and the peer refuses.** The refusal is kept on the state, as where no row of the peer is
  held, though B's row is there. No exchange with B lifts that fence: after three that completed, the site was still
  read-only. Before the mend it was on B's row, and was lifted. **Do:** let the real link take the site from the peer's
  certificate, and not from what an operator typed.

### S10. The model's other places

A correction to S1. "The model asks whether the site holds the row of the peer it called" is so of its calls and of its
enabling. For the mark of a restore, for a time that is not corroborated, and at the open check it asks
`LeftWithNoPeer`, which is over all rows. A world has two sites, so no test through the contract can show it. Part B
builds row 157 on this question. It should then be asked of the site that the restore was pointed at, which the model
holds.

### S11. Words

"A restore that finds so of its loaded rows" in I-10, and the same sentence in `Semantics.cs`, leave out the load of a
seed, which both sides now stop (S3).

### S12. What nothing catches now

New, each put in by itself, on 29 classes, 418 tests, which all passed:

- **A refusal of a load's call recorded on every registered row** (`refusedBy` without the asked peer). The enabling's
  is held, the load's is not. What it costs, run: B and a mistaken site registered, and B refuses the load. B registers
  the site again, the restore replays and opens, and is read-only for good. The mistaken row keeps its fence, no
  exchange lifts it, and the fence refuses to deregister that site. One test, with the write at its end.
- **The enabling asks by the link alone,** and not by the site that answers (`pointedAt` alone, without
  `call?.Responder`). One test with a link that names nobody, at the enabling and, once S8 is mended, at the load and
  the completion.

Of the table in S5 these remain, all to be left as said there: the two clauses on the streams whose incarnation the peer
does not know (part B); the retired map in the count; the second change pruned at one sequence. S3's history has no
specification test. Each side holds it by a test of its own, and its steps need nothing outside the contract, so one
test through the contract could take the place of both. The rest of the table is held now: each wrong reading was put in
again, and each time a test failed. The two that were tests with half missing were read, and are whole.

### The points asked

- **(a)** S1, S2 and S3 are mended as the rules have it, but for S7 to S9. With the peer named, a site that holds none,
  one or two rows does what K-4 says, and so does a restart between the load and the attempt that adopts, where that
  attempt is given the link. Each place that asks S1's question was put back to the old one by itself, the load's two,
  the enabling's two, the completion's and the open check's, and each time tests failed. **The open check** takes no
  site for one left with no peer that is not: it would where an answer names no incarnation, but an instance that has
  none is in maintenance and answers no one. It misses the state of S7, and no other that I found.
- **S2** is right, and so is the fallback where the cursor stands there and names nothing: I-10 has the seed name the
  change "where the exporter holds it". The existing test that needs it takes the cursors' names away by hand. By
  reading, such a cursor comes only from a peer or a seed that gave no name, so it matters little that nothing on the
  model's side holds it.
- **(b)** S7. There is more than one way in. It is worse than before in one case of three. It should not hold the merge,
  and it need not wait for the architect.
- **(c)** Right by K-4: the fence belongs to "the peer that refuses it", and on another site's row nothing could lift it
  (S12). Nothing relies on the old way. What it loses is in S9.
- **(d)** No. The refusals with the peer's row alone, the link naming the peer or nobody, gave the same on `8e5d7cf` and
  now, and the tests from before the mends pass. Where the one row held is another site's, the peer is now asked, which
  is what S1 wanted.
- **(e)** It stops nothing that the rules let through. Nine histories were run through the contract on both sides: A
  holds another change where the seed names one, with and without a stop before the replay; the same change; less, with
  and without the stop; another change with one more above it; A out of reach, with and without the stop; and the seed
  of a world that has just begun. **The two sides gave the same in all nine:** step, refusal, incarnation, mode, alerts,
  what A learns, and the exchanges after it. The first two stop before the adoption and A learns of nothing. The one
  with a change above it adopts and stops in its replay, on both sides: the answer names only the highest change, of
  which a seed holds nothing.
- **(f)** S12.
- **(g)** S9 and S12.

### What was run

Each under a hard time limit, on SQLite unless it says the model.

- As committed: 29 classes that bear on the step and its mends, 418 tests; on the model the same with its own four, 487;
  the tests of the prune's port, 8. All pass.
- Twenty-three changes to the product, each by itself, on 17 of those classes, 266 tests, or on the port's 8. Caught,
  sixteen. Not caught, seven: the two of S12, which were run on the 418 too; the four that are left of S5; and the open
  check with its look at the rows left out, which is a safeguard for an answer that no build gives.
- Three changes to the model, S3's comparison left out at the load, the start and the completion. All caught.
- Histories of the reviewer's own on the product's sites, at `1bef825` and with the product's source of `8e5d7cf`: 14 of
  the gap and of links that name nobody or a wrong site, 5 with the mistaken row alone, 10 enablings, 5 with a restart
  or a contradiction, 6 refusals with one row. Two refusals with two rows, as committed and with the change of S12. The
  remedies of S7 and S8, on the gap, the mistaken row alone and the refusals with one row.

The changes and the reviewer's tests are taken out again. PostgreSQL and the fuzzing project were not run.
