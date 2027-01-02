// Semantics of the simulation contract. This file holds documentation only, no code, so that
// it travels with the contract and is checked with it.
//
// # The simulation contract
//
// The one vocabulary through which a specification test of the convergence rules acts on simulated
// sites and observes them. Actions are values performed by `ISimulation.Act`; outcomes are values;
// observations are read-only snapshots with value equality (`ISimulationObserver`). An exception
// from the contract means the harness is broken, never that a rule said no. Nothing here exposes a
// database, an EF Core type or a production service, and the same tests run on in-memory SQLite
// and on PostgreSQL.
//
// What follows states the semantics the types alone cannot, precisely enough that two test authors
// writing from it express a case the same way.
//
// ## Sites and instances
//
// - **Two sites.** A phase 0 world has exactly two sites. Restores and seeds make new instances of
//   those two sites; nothing makes a third site identifier. `SiteSpec.Id` lets a test choose which
//   site has the lower identifier.
// - **An instance** is one running copy of a site's database on a machine of its own. A site has
//   one instance at the start. `RestoreBackup` adds one (`A#2`); with `ReplaceInstance` (the
//   default) the earlier instance is stopped first. Without it both run: the earlier one is a
//   stale instance (I-8), or two restores of one backup coexist (I-5). `SeedSite` rebuilds a site
//   into a new instance and always stops the earlier one.
// - **Links are between instances.** A new instance takes the links of the instance it replaces.
//   Without replacement, it takes the links that the instance the backup was taken from
//   (`BackupRef.Site`) has at that moment, whatever other instances of its site exist. Two
//   instances of one site are never linked and never pull from each other.
// - **A new instance's machine** has the operating-system flag its site's `SiteSpec` gives, and a
//   restored or seeded instance is judged by T-5 as after a reboot.
// - **A stopped instance** takes part in no exchange (`ExchangeResult.Unreachable`), refuses every
//   write (`ReadOnly`, `Stopped`), and can still be observed. `StartInstance` starts it within the
//   same boot; `RestartService` and `Reboot` start it too when the step names it, but not when the
//   step is on every instance (see "Clocks").
// - **An instance in maintenance** (a restore or seed stopped before its replay) is unreachable as
//   a responder and is never a puller in `Settle`; explicit pulls drive its replay. **An instance
//   opened isolated** takes part in no exchange until `EnableReplication`.
// - **`PutBack`** puts an instance's database back, in place, to what a backup taken of that very
//   instance holds (I-10): no restore, the same instance, links, machine, build and incarnation. The
//   instance is stopped if it runs, its database is overwritten, and its service starts again within
//   the same boot; the machine's clocks are not moved, while everything the database stored (the
//   last HLC with its evidence, the running-time counter, cursors, log starts, peers and their
//   reports) is the backup's. The host is not told. Nothing is found until an exchange shows it.
// - **An instance that has gone back** (I-10) is stopped for good, `SiteMode.GoneBack`: it serves
//   readers, refuses every write (`ReadOnly`, `GoneBack`; not adopted first where it adopted
//   nothing), takes part in no exchange in either role and applies nothing of one under way when it
//   stopped, is never in a pair of `Settle`, receives no
//   forged delivery (`Unreachable`), purges and prunes nothing, and raises `AlertKind.GoneBack`
//   naming the peer. Its incarnation stays as it was, current where it was current: the restore or
//   seed that replaces it retires it.
// - **Principals.** `ISimulation.Administrator` exists at both sites from the start; it is a local
//   principal whose credential is not break-glass. No break-glass account exists unless a test
//   creates one with `SetCredential { IsBreakGlass = true }`. `ISimulation.Jobs` is the actor of
//   background jobs. Where the second site is initialised by itself
//   (`WorldSpec.SecondSiteInitialised`), each site has an administrator and a jobs principal of its
//   own, from its own first start; the other site holds neither until an exchange brings them. A
//   test then names the actor by the site: `ISimulation.AdministratorOf(site)`.
//
// ## Changes move only through Pull and Settle
//
// Nothing happens on its own: there are no background pulls, no hints, and no jobs. Time passing
// changes nothing until a test pulls or runs a job (`RunJob`).
//
// - **`Pull`** is one exchange from a puller to a responder, through the product's procedures. The
//   request carries the puller's applied watermarks (its acknowledgement), the puller's wall clock,
//   the incarnation it writes under, and every incarnation it knows, of every site: the current one,
//   where it knows one, with its adoption HLC, and the retired ones with their fences. The responder
//   merges them as any incarnation update (I-5, I-8, decision 160). The answer comes first with the
//   handshake: protocol and rule versions, the responder's wall clock, and every incarnation the
//   responder knows, of every site, in the same way, with the heads of the streams.
//   Then the selected changes are applied in batches, then any chunk sets the puller asks for
//   under G-8. Each side sees the other's wall clock, so either side may be corroborated (T-5).
// - **`PullSelection.Everything`** is what the product's puller selects: every stream the
//   responder holds, whoever its origin, each to its head, or to its fence for a retired
//   incarnation (I-7). The other selections narrow that. One stream is always applied in sequence
//   order (T-1, D-7): naming a change delivers whatever of its stream precedes it. The test
//   chooses only the order across streams. With two sites, each site's own arrival order is
//   therefore fixed; a case that needs every permutation uses a restored instance as its observer,
//   replaying both streams in the order it chooses (`StopBeforeReplay`).
// - **Refusals in the handshake.** The responder has deregistered the puller's site: the puller
//   fences itself (K-4, `RefusedDeregistered`), and the deregistering site pulls nothing more from
//   it. The responder never registered the puller's site: it refuses the request as not
//   registered (K-4, `NotRegistered`), and the read-only incarnation call too. That refusal is
//   distinct: the puller does not fence itself, but treats the responder as unreachable for that
//   exchange and raises `PeerNotRegistered`. The alert clears at an answer credited to the peer's
//   current incarnation (K-1), the answer to a read-only incarnation call included (decision 142),
//   and at an exchange refused in another way, as deregistered or for a
//   rule version (whichever side finds it), whichever instance of the peer answers it, and at a
//   restore's, a completion's, an enabling's or a seed's read-only call refused as deregistered; a completed exchange answered by
//   an old instance of the peer does not clear it (K-4, decision 82). A site that holds no `Site` row
//   of the peer credits no answer: see "A site without its peer's row", below. A site loading a seed or
//   restoring, and one being enabled, treats the refusal as not registered as a peer it cannot reach
//   (I-6): it records nothing, so it raises no alert and ends none, and a seed then opens, not
//   degraded. A site that stops because it has gone back ends its alert of either refusal as it
//   stops, whichever instance of the peer showed it and whichever side asked, and keeps the fence of
//   a refusal as deregistered (I-10, decision 143). A refusal by the peer, whatever its kind, the one
//   for a rule version included, that is recorded once
//   the puller has itself deregistered the responder, and not registered it again, leaves nothing
//   (K-4, decisions 153 and 161): no fence and no alert, though the pull still answers with it; and an
//   enabling whose call was so refused goes on as at a site with no peer. The alert of a refusal
//   as not registered ends too when the site deregisters that peer. Where the refusal as
//   deregistered was recorded first, the site is read-only and refuses the deregistration as any
//   write. A rule version is below the other side's
//   minimum (P-9, `RefusedRuleVersion`). Nothing else refuses an exchange.
// - **A site without its peer's row** (K-1, decisions 122, 146, 148, 161 and 162). Two rows are called the
//   peer's. The `Site` row is replicated, arrives with a pull and says which incarnation is current
//   (`ReplicationState.Incarnations` names one of the peer's site only once it is held); the peer row
//   is site-local and says whether the site has the peer registered (`ReplicationState.Peers`). While
//   a site does not hold the first, whether or not it has the second, it cannot tell which instance
//   of the peer answers it, and credits no answer: none lifts the fence of a refusal as deregistered,
//   none ends the alert of a refusal as not registered, and none lowers a mark. Two answers end that
//   alert there all the same, since nobody is credited by either: one that shows that the site has
//   gone back (I-10), and one that the site itself refuses for the rule version (P-9). A refusal by
//   the peer is no answer in this sense: one of another kind ends that alert there as at any site (K-4). The alert of a
//   refusal as deregistered rests on no credit and ends at the next answer of any other kind. The
//   transaction that applies the row, in a batch or as a release from the buffer, merges what the site
//   has kept and then judges the answer of the exchange it belongs to as at a site that held the row:
//   it may lift the fence, and then registers the peer where a restore waits to. That answer counts as of
//   its handshake: it lifts, ends and replaces nothing recorded since, neither a refusal nor the answer of
//   another exchange. Of a report kept from an instance that the row shows to be an older one there go its
//   acknowledgement, its heads, the pull it answered, and its word on from where it serves any stream but the
//   one it writes under; that one word stays, where the site needs what lies below, and so do a refusal by the
//   peer and the rule versions heard last. Where the acknowledgement kept was an older instance's, the last pull
//   counts no more, whoever answered it (`PeerView.LastSuccessAt`). A mark falls only
//   with the next report of the peer's current incarnation. A row that `AcceptSkew` applies belongs
//   to no exchange, and the next exchange decides. Where the peer has pruned the row no exchange
//   brings it: the fence and the alert stand until the site is seeded, beside `PrunedHistory`, which
//   names the peer that answered whether or not the site has it registered. A restore there knows an
//   older instance of its peer for two things alone: see `RestoreBackup`.
// - **A stale instance is pulled from, and fences itself in the exchange** (I-8; ruling D1
//   withdrew N3). A responder that finds its own current incarnation in the retired map of the
//   request fences itself before it answers: under the same exclusion that allocates sequences
//   (T-1) it stops writing and sets its fence to what it has written (I-3), so no write of its own
//   commits above that fence. It reports the fence in the same answer, and the puller merges it
//   before it admits the changes, so the puller takes everything the instance wrote, a purge
//   included (`DeliveryReport.ResponderFenced`). A puller that finds its own current incarnation
//   retired in the answer fences itself the same way (`DeliveryReport.PullerFenced`). Both are
//   facts reported, not refusals.
// - **Going back (I-10).** Whatever either side reports of how far it has received a stream gives
//   the identifier of the change received there, kept with the cursor, and a request for a stream's
//   changes names the change the puller holds where it asks from. Each side compares what it is
//   told of the streams of its own site with its own log, under the exclusion that allocates
//   sequences and before anything else the exchange brings is merged. It compares every stream of its
//   own site that the other reports, also one whose incarnation the other does not know because it
//   holds no `Site` row of this site (decision 154); such an entry gives no mark, raises no
//   fence, and is not asked for. A puller that finds it has
//   gone back stops, and the exchange ends `GoneBack`. A responder that finds it has gone back stops
//   before it serves anything, and the puller finds it out of reach (`Unreachable`). A responder
//   that finds a stream of the puller's site has gone back serves nothing of it and says so, and the
//   puller, told so, has gone back. In each of these comparisons a side holds the change at a stream's
//   log start (K-1, `ReplicationState.LogStarts`) as it holds one whose row is there. A peer that has
//   received more of the stream the instance writes under than the instance has written shows by the
//   sequence alone that the instance has gone back. Of two changes at one sequence nothing is
//   concluded where either side has no identifier to give or the instance holds no change there,
//   below its log start or above what it has received. A forged change (`DeliverForged`) moves no
//   cursor and is no part of what is reported. Of a stream of its own site that it does not write under, only the peer's current incarnation shows it; an older
//   instance that shows a change other than the one held at a sequence is reported
//   (`AlertKind.StreamParted`), and the instance goes on. It asks an older instance for nothing of
//   such a stream until the peer's current incarnation has reported to it since its load, or since it
//   registered the peer again if that is later (K-4, decision 122), nor while it has received less of
//   the stream than that incarnation last reported (decision 98), whether or not that one knew the
//   stream's incarnation (decision 154). Where the peer's current incarnation reports more of a stream
//   of the instance's site that it does not write under than the instance has received, and does not
//   know the incarnation, no exchange brings the rest: the instance goes on, and once it is open raises
//   `AlertKind.OwnChangesLacked`.
// - **`Settle`** runs rounds. In each round, for every ordered pair (X, Y) of open instances of
//   different sites (running, neither in maintenance nor opened isolated nor gone back) whose link is up and
//   where X's site has Y's site registered as an enabled peer, X pulls `Everything` from Y. Pairs
//   go in order of site name, then instance number, puller first. It stops after a round that
//   brought no change, fence or incarnation, or after `MaxRounds`.
// - **The buffer is judged again in every exchange in which the site pulls**, one that is only a
//   handshake included (T-4, decision 164). A site that is asked judges nothing in its buffer, nor does
//   one whose pull is refused, by the peer or by the site itself for the rule version (P-9): what waits
//   there waits on, and its alerts stand, until the site's next answered pull.
//   Within an exchange a change waiting for a dependency is judged again at the end of the
//   transaction that brings what it waits for, not at the moment that arrives: after every change
//   of the batch, or of the part of a batch that a purge bounds (X-4). A batch's own changes are
//   applied in their order first, and what waited does not go ahead of them (D-5, decision 59); an
//   embedding set waiting for a generation comes after all else there (decision 141). The changes of
//   a stream deferred for skew are judged again before each batch of that stream, never in the
//   middle of one (T-4). Otherwise only `AcceptSkew` judges anything again (see "The turns and the
//   parts of a judging", below). D-4 adds one case of its
//   own: an embedding set buffered at step 9 is judged again, outside its turn, whenever a generation
//   of its source is published, embedded or collected at the site, or chunks of one that the site did
//   not hold come to be held there, fetched or derived, including by a local write or a job, and in
//   the transaction that does it. Nothing else judges it outside its turn: not that its space is
//   retired, that a later revision of its source arrives, or that the site derives once more a
//   generation whose chunks it holds (decision 142). Nothing is judged when
//   a build changes (`SetBuild`) or when time passes: a test pulls after `SetBuild` to see a
//   buffered change apply. A buffered change is never judged before one it
//   depends on. Outside a pulled batch (a forged delivery, the handshake, a local write), a change
//   that has just arrived is judged first and what it releases right after it (D-5, decision 59).
//   D-4's case above aside, a write of the site's own judges nothing in the buffer (D-5, decision
//   75): where the site
//   itself creates the row a buffered change waits for, the change goes on waiting, and shows as it
//   did, until the site's next pull judges the buffer, or until something it waits for arrives.
// - **The turns and the parts of a judging** (D-5, X-4; decisions 138 to 142). Whenever a site judges
//   its buffer again, it takes the buffered changes in the order a pull takes them: ascending site
//   identifier, then incarnation identifier, then sequence, not in the order they arrived, and
//   whatever each waits for, clock skew included. Each has one turn.
//   - One whose dependency was released before its turn is judged at its turn. One that at its turn
//     depends on a change still in the buffer is judged at the end of the transaction that releases
//     that, after every change that had its turn there. Those so judged are taken in rounds. A round
//     takes, in the same order, every one of them that waits for nothing more as the round begins; what
//     waits for one of these, whatever else it waited for, is of a later round, until nothing more is
//     released. An embedding set that waits for a generation has its turn like any other change, and is
//     judged after the last round of the part in which that turn came; one judged outside its turn (D-4's
//     own case, above) after the last round of that transaction. Where a set is so applied, the others that
//     wait for its source are judged again, in the same order, until none is applied (decision 142). A purge is
//     never judged there: one that is released bounds the judging, as below, and one whose turn went by
//     while it waited for a dependency, which no origin writes, is judged at its turn when the buffer is next judged.
//   - One that the skew check holds has had its turn. It stays held until the buffer is next judged for
//     skew, though the clock has moved meanwhile, and so does every later change of its stream whose HLC
//     is no lower, in the buffer or in the batch.
//   - A purge that is released bounds the judging, as one bounds a batch. What was released before it is
//     committed first, with what waited for that, also where the turn of what waited would come after the
//     purge; then the purge alone, with what waited only for the entity it puts in the purge set; then the
//     judging goes on with the next change, and does not start again. A purge that goes on waiting bounds
//     nothing. An embedding set that waits for a generation counts as released where its turn comes, though
//     it goes on waiting, or though the build can no longer read it and it waits as unknown from then on: a
//     part in which one has had its turn ends before a released purge, and one whose turn comes after a
//     released purge is of the next part (X-4, decision 142). This holds of the handshake's judging, of that of a stream's deferred changes before a batch,
//     and of the override's; what a judging before a batch releases is never in the transaction of a purge
//     that the batch brings. The last two take only changes deferred for skew, so the turns are theirs.
//     Where the handshake stops a restore or a seed load at pruned history, its transaction is finished with the
//     first part in it, and the parts after it do not run: what they would have judged stays in the buffer. The
//     exchange answers as that transaction did, whether or not a part was left out (X-4, I-9, decision 146).
//     So it is with the changes and the chunk sets of that pull: a restore or a seed load that has stopped at
//     pruned history, by that handshake or by another exchange since, asks for no more of them and takes nothing of
//     an answer under way, and the pull is `Completed` all the same. A refusal that the peer gives is recorded and is
//     the answer; the next pull finds the peer out of reach (I-9, decision 147).
//   - `AcceptSkew` first raises the site's HLC over the changes of the named origin that are deferred for
//     skew and writes its audit event, in one transaction, and is refused there or not at all. They are then
//     judged in parts, and pass the skew check because the reference time has reached them; nothing else is
//     passed, so their judgement continues (T-6). Where the store fails in a later part, the write is committed all the
//     same, with the changes it logged, and `WriteOutcome.StillDeferred` says how many are deferred still.
// - **Between two transactions.** `Interrupted` performs an action and, once, at the first place between two
//   transactions of one instance at which what it has committed shows a named moment, stops the instance,
//   lets the transaction it is about to begin fail, or steps its clocks. The moment is of the change log (a
//   change settled, a change held, a change of the instance's own) or of the instance's HLC, so that a test
//   says where without knowing how a side divides its work: a side that commits everything at once
//   reaches the moment only at the end of the action, and the outcome says so. The engine does it at
//   `IInterleaving.Yield`, which every host awaits before each transaction.
// - **`DeliverForged`** gives a receiver a change no correct stream carries, at coordinates its
//   origin will never reach. It is admitted and judged like any received change and moves no
//   cursor. On a retired incarnation's stream its coordinates are above the fence, so it is
//   rejected at admission (I-2) before D-7 is consulted: a test of D-7 or R-5 forges on a current
//   stream. `SecondWrite` forges an operation that is not a creation (R-5); `OtherCoordinates` a
//   creation (D-7 case 3); `ExtraDependency` the same change with the original's HLC. The forgeries
//   of a publication or an embedding set (`Publication`, `NullValue`, `OtherScope`, `OtherSourceRoot`,
//   `OtherIdentifier`, `OtherGeneration`) and `UnknownMember` alter what the change says and
//   nothing else. What each of the two changes gives of itself, so that a forgery can alter it and D-7
//   can hold the change to it, is the table "What a publication and an embedding set give of themselves"
//   in docs/architecture/data-model.md: both sides carry every value of it (decision 136).
// - **`ForgeInLog`** puts such a change into a stream: the row an instance's log holds of a change
//   is given a forged content under the same identifier, coordinates and HLC, and nothing else at the
//   instance changes. Whoever pulls the stream receives it at its place: its cursor passes it, its
//   log holds what it says, in the spelling that the site's own build gives those values (R-5, decision 145;
//   a payload the build cannot read stays letter for letter as it came, D-9), and it serves it on. A test
//   that needs a rejected change to be a part of a stream uses this and not `DeliverForged`, whose
//   change is in the receiver's log but at coordinates above its cursor, so it is no part of the stream
//   and is served to nobody (D-5).
// - **Faulty chunk sets.** `ForgeServedChunks` makes an instance answer for one generation with chunks
//   of the test's choosing, `ForgeSeed` gives a copy of a seed with one generation's chunks replaced,
//   and `ForgeHeldChunks` puts them into the rows an instance holds, for a backup of them. In all
//   three the generation's row and the hash it records are untouched, unless `ForgeSeed` is given a
//   hash for the row. A null in the rows an instance holds can stand only in a location or a heading
//   trail, which a store keeps as JSON; a seed and an answer can carry one anywhere in a chunk.
//
// ## Admission and the order of judgement at apply (D-7, ruling N1)
//
// Before it is judged, a received change is admitted or turned away, in this order:
//
// 1. above the fence of a retired incarnation: `Rejected` (`AboveFence`, I-2);
// 2. already seen by its identifier: `Replayed`, and not stored again;
// 3. its coordinates held in the log under another identifier: `Rejected` (`CoordinatesReused`,
//    ruling Q1);
// 4. at or below the received cursor of its stream with no log row left to compare (seeded, or
//    pruned): `Replayed`.
//
// Every rejection is reported (`AlertKind.ChangeRejected`), whichever rule turned the change away,
// at admission or after it (I-2, R-5, R-9, G-3, D-7): a rejected change is a fault or a forgery.
//
// A change rejected at step 4 or 5 below was admitted: it has a row in the log, holding what the
// change says, as the site's own build writes it (R-5, decision 145; a publication rejected for its text
// keeps the payload that came, R-9), with that disposition, and is a change of its stream as any other.
// The cursor and the watermark pass it, it is acknowledged, pruned and served, and the site that
// receives it judges it for itself. A change turned away at admission has no row in the log and is not
// served; where its coordinates are held under another identifier, the change that holds them is (D-5,
// decision 126).
//
// An admitted change is judged in this fixed order, and the first that applies decides:
//
// 1. The purge check (X-2): a stub is a no-op (`NoOpStub`); a whole change with an entity of its
//    purge scope in the purge set is a no-op (`NoOpPurged`). A purge itself is never either.
// 2. The skew check of T-4: buffered with `ClockSkew`.
// 3. An unknown type or operation, a payload this build cannot read (a member it does not know, or a
//    null where a value must be), or a purge of a removal version the receiver does not implement
//    (D-9): buffered with `UnknownOperation`. A payload with a text that R-9 refuses is no such
//    payload, nor is a publication or an embedding set that contradicts itself: both can be read.
// 4. A publication or an embedding set that contradicts itself: `Rejected` (`Fault`). Its purge scope
//    does not name both its source and the page or document it gives for it, or an identifier in it is
//    not the one that the values beside it give. D-7 judges this after its step 3 and before its step 4,
//    so before step 2 of D-4: such a change waits for no source, space or generation, also where a purge
//    of the page took the source (decisions 131 and 135). Then dependencies (D-1), step 4 of D-7:
//    buffered with `MissingDependencies`. For an embedding set, D-4's steps 1 and 2 are the purge check
//    and the dependencies; its steps 3 to 9 follow (step 9 buffers with `AwaitingGeneration`).
// 5. Applied by its own rule: `Applied` when it altered anything at the receiver (for a purge, its
//    entity was not yet in the purge set; the losing creation of a relation row whose write still
//    wins the register is applied), `Merged` (a purge of an entity already in it), `Replayed` (a
//    creation whose row is present with the same coordinates, D-7 case 1; an update whose HLC a
//    field it writes already holds, the same write arriving again, R-1), `Superseded` only when it
//    altered nothing (every field it wrote lost to a higher HLC, or it is the losing creation of a
//    row that two sites, or two incarnations of one site, created and changed nothing there, D-7
//    case 2), `Discarded` with the step of D-4, or `Rejected` with its reason: `SecondWrite` for R-5;
//    `Fault` for D-7 case 3, and for a publication or an embedding set that gives another page or
//    document than its source has, which the source's row, held by now, shows (for a set after step 2
//    of D-4 and before its step 3; decision 136); `MalformedChunk` for a publication with a chunk that
//    has not the form of G-3; `Fault` for one with a text that R-9 refuses; and `WrongOutputHash` for one
//    whose chunks do not give the hash it carries. Where more than one of these holds, the reason is the
//    first in this order: a contradiction, the form, a refused text, the hash, another page or document
//    (decision 140). All but the last depend on the change alone. All of them are judged before D-7's three
//    cases are told apart, so a replay whose copy is at fault is rejected, not replayed, and the row it
//    finds stays as it is (decision 127). Where the page the source has was purged first, the source's
//    row is gone, nothing shows that the page given is another, and the change waits for its source
//    (D-7, D-10). An update that arrives again after a higher write overwrote it
//    cannot be told from a losing write and is `Superseded` (R-1). The purge of a revision whose
//    page is purged already is `Applied`: the revision was not yet in the purge set, and no stub
//    row is created (X-6). A buffered change that a purge turns into a stub leaves the buffer as
//    `NoOpPurged`, since it arrived whole (X-5).
//
// A change that writes a row with a derived identifier says whether it created the row at its
// origin. Only a creation contests the row's coordinates: a later write to a row the receiver
// already holds is an update, and leaves them (D-7, N-3).
//
// A receiver's HLC advances with every change that passed the skew check, whatever became of it
// afterwards, buffered changes included (T-3; `DeliveredChange.MovedClock`). A change turned away
// at admission, a no-op of X-2, a stub and a change buffered for skew do not move it. Only a no-op
// of X-2 and a stub are never buffered for skew; a discarded embedding set is judged after the
// skew check. The override alone raises the clock over a deferred change that then proves to be a no-op
// (T-3, T-6).
//
// ## Writes
//
// - **One transaction, one HLC.** A write's changes are listed, in order, on its "Logs:" line. One
//   transaction stamps every change and register it writes with one HLC; no two transactions share
//   one (ruling N10). Each change's HLC is on its `ChangeRef`; `WriteOutcome.Hlc` is that of the
//   write's last transaction. An expunge or a retention run is several transactions (X-4).
// - **A creation of a row that another site can also create writes only what it was given** (R-2,
//   decision 130): of a project's model policy, a credential and a directory principal's
//   `IsDisabled`. A register nobody has written has no HLC, holds its default, and is named in the
//   view's `Unwritten`, where the register shows `default(Hlc)`; any write to it stands. Two sites
//   that agree agree on `Unwritten` too, and so do a seeded and a restored site.
// - **A creation carries no content with a scope of its own** (ruling N2). Creating a page logs
//   the page and its first revision; a document, the document and its first version. A
//   conversation is created empty, and each message is a change of its own (ruling D7).
// - **Refusals.** When several apply, the first in this order is given (finding H3): read-only or
//   not yet adopted; then purged, whenever an entity in the write's scope, or the project a page
//   or document is created in or moved into, is in the purge set, whether or not its rows
//   remain; then forbidden; then invalid. A purged source or citation of a message refuses
//   nothing: the message is stored as X-5 and X-7 require (X-2).
//   Every local write to a project the site sees as deleted, or to anything in it, is invalid
//   (P-6, rulings N11, D7), except three: the project's own restore, its confirming delete, and
//   any purge (X-3, X-7).
//
// ## Clocks
//
// Each instance's machine has a wall clock, two monotonic readings of the current boot (one
// including time suspended, used by T-5 and T-8, and one of awake time only), and the running-time
// counter of K-2. Running time advances with the awake reading, and only while the service runs
// (ruling Q6).
//
// What each step moves (d is its duration):
//
// - `Elapse`, running: the wall clock, both monotonic readings and running time, by d.
// - `Elapse`, stopped: the wall clock and both monotonic readings by d; running time stays.
// - `JumpWallClock`, `SetWallClock`: the wall clock only.
// - `Suspend`: the wall clock and the suspend-counting reading by d; awake time and running time
//   stay.
// - `RestartService`: the wall clock and both monotonic readings by d; running time stays.
// - `Reboot`: the wall clock by d plus its error; a new boot whose monotonic readings start at
//   zero; running time stays.
//
// A step on one instance moves that instance only, and `RestartService` or `Reboot` naming a
// stopped instance starts it. `ChangeClock` with no site moves every instance's clocks, running or
// stopped, but restarts only the instances that were running: a stopped or replaced instance stays
// down. So one site rebooting while the other runs is two steps:
// `ChangeClock(A, Reboot(d, ...))` and `ChangeClock(B, Elapse(d))`. Without the second, A's wall
// clock ends d ahead of B's. A clock that is ahead of the peer without any downtime is
// `Reboot(TimeSpan.Zero, OperatingSystemSynchronised: true) { WallClockError = +x }`.
//
// The clock guard of T-5 is judged at each write and is not latched: a site refuses a write while
// its wall clock is too far ahead, and writes again once the clock is put right or a time is
// accepted after a reboot.
//
// Corroboration is an event, not a state (T-5; rulings Q5, D2). It happens when a site first
// starts, which is at the creation of the world, and a first start never awaits corroboration;
// when T-5 accepts a time after a reboot or at an adoption; and whenever an exchange shows the
// peer's clock agreeing with this site's within the bound, the bound included. Either side of an
// exchange may be corroborated by it: the request carries the puller's wall clock and the answer
// the responder's. After a reboot, a wall clock no further ahead of the last HLC than the skew
// bound is accepted at once (ruling N8). One further ahead awaits corroboration, and writes are
// refused meanwhile: the site looks at the operating system's flag when it starts and at every
// write, and at its peer's clock at every exchange, and a site with no peer accepts it with an
// audit event. A received change applied meanwhile moves the HLC but corroborates nothing. A
// restored or seeded instance is judged at its adoption as after a reboot, against the last HLC its
// loaded rows hold: beyond the bound its time is accepted on the flag or on the peer's clock in the
// answer to the read-only incarnation call (a seeded site's peer is its exporter), a site with no
// peer accepts it with an audit event, and otherwise the adoption is refused as uncorroborated.
// Once a time is accepted, the flag is not read again until the next reboot. Within a boot the
// guard measures from the last HLC, or from the time accepted when the boot began (a first start,
// an acceptance after a reboot, an adoption), each plus the time elapsed, whichever puts the wall
// clock less far ahead; a corroboration by an exchange later in the boot does not move that
// reference. T-8 measures
// how far the wall clock and the suspend-counting reading have parted since the last
// corroboration, in either direction. Two sites whose wall clocks move together corroborate each
// other and raise neither condition of T-8.
//
// ## Product procedures the harness calls (principle 4)
//
// The simulation library implements no rule. Where an action involves a rule-level procedure, it
// calls the product's procedure in `Alexandria.Replication` directly, with no transport between
// them in phase 0:
//
// - `Pull`, `Settle`: what a responder reports and serves; what a puller selects (I-7) and how it
//   evaluates the reply: the fence merge (I-3), the evaluation order (I-5), self-fencing and the
//   raised fence (I-8), corroboration by the peer's clock (T-5), the refusals of P-9 and K-4; and
//   applying changes (the D, R, X and G rules). Chunk sets are served only under the recorded hash
//   (G-8), a procedure phase 0 builds and C-072 shows.
// - `RestoreBackup`, `EnableReplication`: adopting an incarnation after a backup is loaded,
//   merging before adopting (I-6, I-9), the pruned-history check, the high-water mark.
// - `SeedSite`, `ExportSeed`: taking a seed from rows with its starting cursors, loading it,
//   adopting.
// - `CompleteRestore`: the open check, that the high-water mark is reached and nothing is buffered
//   below it.
// - `SetBuild`, `Observe.RecomputedProjections`: the full re-projection (P-1, P-9).
// - Identifiers are ordered as RFC 9562 byte strings, which is the order of their canonical text
//   form, and never by a platform's in-memory layout. That order breaks every tie the rules give to an
//   identifier: two HLCs equal in time and counter (the site), the lowest site identifier of N-3, the
//   ascending order of X-4 (finding 70).
// - An instance refused by the pruned-history check, or loaded and not adopted, can only be seeded or
//   restored again. Its current incarnation (`ReplicationState.CurrentIncarnation`) is shown as none,
//   the default identifier: it has adopted none, and writes under none. Beyond that, its restore step,
//   its alert, and that it refuses every write and takes part in no exchange, what it shows is not
//   defined: the figures about peers (lag, the changes held back,
//   whether a peer is current) among it, which finding 67 first named; tests and generators do not
//   compare it (finding 86, which widens decision 50's sentence on peer figures).
// - A view of a row that two sites can create (N-2) carries the coordinates the row records as its
//   origin (N-3), as `ProjectModelPolicyView.Origin` does. A received creation that changes those
//   coordinates and nothing else has altered the row, and is recorded as applied, not superseded
//   (D-7; finding 70). The views of such rows that carry no origin field today are `CredentialView`,
//   `SiteRowView` and `ModelProfileAccessView`. For the disposition the question is closed: D-7's
//   sentence is of every row N-3 covers, these three among them, so a received creation that moves the
//   origin one of them records is recorded as applied (round fourteen, M8: c37). The views still carry
//   no origin, so the state does not show it. N-3 holds for a setting's
//   row as for any row: its recorded origin is the creation that comes first (the lowest site, then the
//   lowest HLC), and a creation that moves it has changed the row and is recorded as applied, though the
//   value the higher HLC wrote stands; the settings map does not show that origin (decision 58, finding e26).
// - An instance restored from a backup and stopped before its replay, whose peer cannot be reached and
//   whose operator acknowledged the degraded opening when the restore started, with a load that rejoins,
//   opens degraded when it is completed (I-6; finding 88; decision 148). A seed's cursors carry the creation time of the change at each
//   watermark, from which the lag of a freshly seeded site is measured (T-7; finding 89). After a
//   refused `EnableReplication` the instance stays opened isolated and its alert stands (finding 96).
//   A refused `EnableReplication` changes and stores nothing but three things: a refusal as deregistered, which fences the
//   instance, and a stop, as gone back or at pruned history, each with the counter (K-2, K-4). At a site open isolated that the
//   pruned-history check refuses, the restore stands open isolated and may be enabled again, and the report says `PrunedHistory`,
//   with no refusal (decision 168); at a restore that has stopped there the report says so too (decision 77, finding 147;
//   decision 165). Anywhere else that is not open isolated it is refused as invalid, and stores nothing.
//   The pruned-history check is made at every handshake that reports where a stream is served from,
//   not at a restore only (I-7; finding 55).
// - A publication of a generation that is applied stores the chunks it carries, whatever the generation's
//   rank; only collection removes them, after the minimum age (G-6). So at step 6 of D-4 a site that has
//   applied the publication holds its chunks and applies an embedding set for it, though a higher
//   generation is the lexically active one (finding 81).
// - When a restored or seeded site opens (after a replay, degraded, or isolated and then enabled), it
//   writes its own row again, with a fresh HLC above everything it replayed, if and only if the row
//   does not already say what the site now is (its name and the spaces it serves). The test is on the
//   row's content, not on whether the replay brought more of an own retired stream: a site whose row
//   is already right writes nothing, as at every world's build; a site whose row was made stale by
//   any path writes. Where the site may not write at that moment (its clock is uncorroborated, it is
//   fenced), it writes nothing then. The write carries no actor (R-7, I-9; finding 94).
// - An instance that has adopted no incarnation (one refused by the pruned-history check, or loaded and
//   not adopted) refuses every write as not adopted, and that refusal comes before any other
//   (maintenance, read-only): the refusal an operator sees names the cause, which is that nothing has
//   been adopted (I-9; finding 102).
// - The origin the HLC-ahead alert names (T-8; findings 83 and 108, decision 52):
//   - a received change counts only if its HLC was ahead of this site's wall clock when it was taken:
//     then its origin is named, until a later event of this list;
//   - a load counts likewise: if the highest HLC the loaded rows hold is ahead of the site's wall
//     clock at the load, its origin is named (a site seeded from an exporter whose clock was ahead
//     names the exporter). The name is the site written in that HLC, whatever raised it: a load does
//     not ask whether the change that carries the highest HLC raised the physical time or only the
//     counter when the earlier instance took it, and it does not carry over what the earlier
//     instance remembered. One rule for a restore and for a seed (finding 115);
//   - the site's own stamp that is ahead of its wall clock when made names the site;
//   - where the site's HLC is ahead only because its wall clock was set back afterwards, and none of
//     the above put it there, the site names itself;
//   - an event that raises only the logical counter changes nothing in who is named.
// - A request or an answer refused for the rule version records the versions of the peer that sent it, so
//   that the alert of P-9 can stand, and nothing else of what it reports: not its applied watermarks, heads
//   or incarnations. It does so unless the site knows the sender to be an old instance of the peer; a sender
//   whose incarnation it has not heard of, or that names none, counts as any other. A refusal received
//   from the peer names no sender, and nothing of it is recorded. Two things more are read of a refused
//   message and merged into nothing: what it reports of the site's own streams (I-10), judged first, and
//   the incarnation it names as its sender's (P-9, K-2; finding 113, decision 137).
// - A site waits for an origin's vectors only while the origin's own row says it serves the space
//   (`Site.ServedEmbeddingSpaces`, which each site writes about itself, R-7), the origin has been
//   reached within the timeout, and the grace period has not run; an origin that does not serve the
//   space has no backlog to wait for, and the site embeds locally at once (G-7; finding 110).
// - A site's initialisation, its first start, writes its changes with no actor: no principal exists
//   before them (ruling of P0-17, finding 33). So do the changes of an adoption, its audit event
//   included: the site adopts, not a principal (finding 47). An isolated restore asks its peer for
//   no mark and captures none, and completing it leaves it opened isolated (findings 60, 62); a
//   restore refused by the pruned-history check has adopted no incarnation and reports none (59).
// - `RunJob`: the retention, pruning, collection and reconciler jobs.
//   The retention job also removes activity audit events (K-3 b), after its purges: see "Where to
//   assert a fact".
// - Every `SiteWrite`: the domain handlers.
//
// Loading a backup or a seed file into a fresh database, copying it, and stopping and starting an
// instance are mechanisms, which the harness does itself.
//
// ## Restore and seed steps in phase 0
//
// 1. **Load.** The harness loads the backup's database (or the seed's rows) into a fresh database.
//    A restore merges its peer's incarnations and HLCs first whenever the peer can be reached, an
//    isolated restore included (it captures no mark and replays nothing); what the answer says of a
//    site whose row the loaded rows do not hold is learned when the row arrives (I-9; findings 65, 78).
//    A restore or a seed load asks nothing of a peer that its loaded rows hold deregistered and
//    takes no mark from it: for the load that site is not a peer, and a site so left with no peer
//    restores as a site with no peer does (K-4, I-6; ruling of P0-17, round two).
//    The site-local security reset of step 1 (tokens, hosts, sessions, the reset requirement on
//    local accounts) is phase 1A.
// 2. **Adopt.** The product's adoption procedure: with the peer reachable, the read-only
//    incarnation call and its HLCs merged first (I-6); on its answer first the comparison of I-10, then the check of
//    step 3, and only then the time and the counter judged by T-5 (decision 165; a refused adoption
//    makes no replicated write); the old incarnations retired with their fences; the site's own
//    retired cursors recorded at what the loaded rows hold, with the fence and the high-water mark
//    at the highest sequence known (I-7); the `Site` row re-asserted; at a seed, the exporter
//    registered as an enabled peer (K-4). Writes before adoption are refused as `NotAdopted` (I-9).
//    Adoption logs in the new incarnation the creation of the site's own `Site` row where the
//    loaded rows hold none (the first seed of a new site) and `Site.Update` otherwise, an
//    administrative audit event (`AuditActions.IncarnationAdopted`), and at a seed the audit event
//    of the exporter's registration.
// 3. **Pruned-history check**, with `Rejoin` and the peer reachable; on failure the report says
//    `PrunedHistory`, and nothing is adopted or replayed. A seed is checked at its handshakes alone (I-7).
// 4. **Replay** to the high-water mark captured at the start of this step. An instance that the site knows
//    to be an older one of its peer gives a restore no mark, and one that it gave before the site knew it is
//    pending again; a seed takes its exporter's, whichever instance gives it (I-6, decision 146).
//    With `StopBeforeReplay` the mark is captured and the action returns (`RestoreStep.Adopted`): the instance is in
//    maintenance, refuses writes as `ReadOnly` (`Maintenance`), and the test replays with explicit
//    pulls. A site that the exporter had deregistered should be registered again there before the
//    seed is loaded; if it is not, the read-only incarnation call meets the deregistered refusal,
//    the load treats the exporter as a peer it cannot reach, and the instance opens fenced as
//    deregistered until it is registered again and an exchange completes (K-4).
//    A mark falls with the report of the peer's current incarnation, of any stream: also of a retired
//    one of the restoring site, and also where the peer no longer reports the stream or reports it
//    without knowing its incarnation (I-7, decision 154).
// 5. **Open.** `CompleteRestore`, or the action itself without `StopBeforeReplay`: open once the
//    high-water mark is reached and nothing below it is buffered; otherwise `Replaying`. A seed
//    also opens, `Open` and not degraded, where it has received every stream to its mark and all it
//    holds in the buffer at or below a mark are changes that wait for a missing dependency there and
//    that the exporter's current incarnation names as waiting so too (I-7, D-10, I-10, decision
//    106): `HighWaterMark`, `Cursors` and `Buffer` stay as they are, and `Report(x)` shows those
//    changes as `LostHistory` from then. What a side names as waiting is not observed by itself.
//    A restore that rejoins, or an enabling, whose rows hold the peer deregistered is left with no peer
//    and opens over whatever waits in the buffer, `Open` and not degraded (K-4, I-7, decision 157). The
//    buffer stays as it is; `Report(x)` shows what waits for a missing dependency as `LostHistory` from
//    then, and what waits for clock skew or as unknown under the alert of that.
//
// A restore, or the load of a seed, that finds its loaded rows have gone back (I-10, decision
// 161), from the answer to the read-only
// incarnation call or in its replay, stops where it stands and does not open: it reports
// `RestoreStep.GoneBack` with the refusal its writes meet, shows `SiteMode.GoneBack` and the alert,
// and every later completion answers the same.
//
// An isolated restore runs steps 1 and 2 and opens isolated. The wait for break-glass passwords
// (`WaitingForBreakGlassPasswords`) sits between steps 4 and 5 and is phase 1A; in phase 0 no step
// waits for it.
//
// ## Where to assert a fact
//
// Some facts can be read in two places. A test asserts the first place named here:
//
// - a register's value and HLC, a delete record, a purge record, a revision stub:
//   `State(x).Registers`; the change log only shows how it got there;
// - what a site did with a received change: `Log(x)`, `StoredChange.Disposition`; `DeliveryReport`
//   mirrors it for the exchange that brought it;
// - an outcome decided at admission (a change already seen, one rejected for reused coordinates or
//   above a fence), which leaves no log row of its own: `DeliveryReport`;
// - a stub that no purge accounts for: `Report(x)`, `StubWithoutPurge`; while the purge waits in
//   the buffer the stub is in that purge's alert (`BufferedUnknown` or `ClockSkewDeferred`)
//   instead;
// - a message held in the redacted form that no expunge accounts for: `Report(x)`,
//   `RedactionWithoutExpunge`; while a purge naming one of its prompt sources, or the page or
//   document one belongs to, waits in the buffer, the message's creation is in that purge's alert
//   instead; a row kept in the change log for an embedding set waiting under step 9 of D-4, once
//   every peer has acknowledged it and the minimum age has passed: `Report(x)`,
//   `RowKeptForEmbeddingSet`;
// - the removal of activity audit events (K-3 b): the retention job (`SiteJob.Retention`) does it
//   after its purges, at a site that is not in maintenance. An activity event is removed at a site
//   once the configured period (two years by default) has passed on both clocks of K-2 and every
//   registered peer has acknowledged its change as K-1 counts acknowledgements; a site with no
//   peer has only the age. Administrative events are never removed. Each site removes on its own
//   schedule and nothing replicates it: `Removals(x)` shows it with cause `ActivityAuditRetention`,
//   and the other site keeps its copy until its own job removes it;
// - the form a change row is stored in (whole, stub, redacted, quoted text blanked): `Log(x)`,
//   `StoredChange.Form`; on a stub `Payload` is null, and a revision stub's payload of graph
//   fields is `RevisionGraph`;
// - incarnations and fences as the site evaluates them: `Replication(x).Incarnations`; the
//   `SiteRows` of the registers are the replicated input;
// - a projection: `State(x).Projections`, compared with `RecomputedProjections(x)` for P-1;
// - whether content survives anywhere, rows or payloads: `FindText`.
