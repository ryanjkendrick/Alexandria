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
// - **Links are between instances.** A new instance takes the links of the instance it replaces,
//   or, without replacement, the links its site's earlier instance has at that moment. Two
//   instances of one site are never linked and never pull from each other.
// - **A stopped instance** takes part in no exchange (`ExchangeResult.Unreachable`), refuses every
//   write (`ReadOnly`, `Stopped`), and can still be observed. `StartInstance` starts it within the
//   same boot; `RestartService` and `Reboot` start it too.
// - **Principals.** `ISimulation.Administrator` exists at both sites from the start; it is a local
//   principal whose credential is not break-glass. No break-glass account exists unless a test
//   creates one with `SetCredential { IsBreakGlass = true }`. `ISimulation.Jobs` is the actor of
//   background jobs.
//
// ## Changes move only through Pull and Settle
//
// Nothing happens on its own: there are no background pulls, no hints, and no jobs. Time passing
// changes nothing until a test pulls or runs a job (`RunJob`).
//
// - **`Pull`** is one exchange from a puller to a responder, through the product's procedures. The
//   handshake comes first: protocol and rule versions, the responder's wall clock (T-5
//   corroboration), every incarnation it knows with heads, adoption HLCs and fences, and the
//   puller's applied watermarks (its acknowledgement). Then the selected changes are applied in
//   batches, then any chunk sets the puller asks for under G-8.
// - **`PullSelection.Everything`** is what the product's puller selects: every stream the
//   responder holds, whoever its origin, each to its head, or to its fence for a retired
//   incarnation (I-7). The other selections narrow that. One stream is always applied in sequence
//   order (T-1, D-7): naming a change delivers whatever of its stream precedes it. The test
//   chooses only the order across streams. With two sites, each site's own arrival order is
//   therefore fixed; a case that needs every permutation uses a restored instance as its observer,
//   replaying both streams in the order it chooses (`StopBeforeReplay`).
// - **Refusals in the handshake.** The responder has deregistered the puller's site: the puller
//   fences itself (K-4, `RefusedDeregistered`). A rule version is below the other side's minimum
//   (P-9, `RefusedRuleVersion`). The puller holds the responder's current incarnation as retired:
//   it takes nothing, and the responder, told so, fences itself (ruling N3, `ResponderRetired`).
//   The responder reports the puller's incarnation as retired: the puller fences itself and takes
//   nothing (I-8, `PullerRetired`).
// - **`Settle`** runs rounds. In each round, for every ordered pair (X, Y) of running instances of
//   different sites whose link is up and where X's site has Y's site registered as an enabled
//   peer, X pulls `Everything` from Y. Pairs go in order of site name, then instance number,
//   puller first. It stops after a round that brought no change, fence or incarnation, or after
//   `MaxRounds`.
// - **`DeliverForged`** gives a receiver a change no correct stream carries. It is judged like any
//   received change and moves no cursor.
//
// ## Admission and the order of judgement at apply (D-7, ruling N1)
//
// Before it is judged, a received change is admitted or turned away, in this order:
//
// 1. above the fence of a retired incarnation: `Rejected` (`AboveFence`, I-2);
// 2. already seen by its identifier: `Replayed`, and not stored again;
// 3. its coordinates held in the log under another identifier: `Rejected` (`CoordinatesReused`),
//    and reported (ruling Q1);
// 4. at or below the received cursor of its stream with no log row left to compare (seeded, or
//    pruned): `Replayed`.
//
// An admitted change is judged in this fixed order, and the first that applies decides:
//
// 1. The purge check (X-2): a stub is a no-op (`NoOpStub`); a whole change with an entity of its
//    purge scope in the purge set is a no-op (`NoOpPurged`). A purge itself is never either.
// 2. The skew check of T-4: buffered with `ClockSkew`.
// 3. An unknown type, or a purge of a removal version the receiver does not implement (D-9):
//    buffered with `UnknownOperation`.
// 4. Dependencies (D-1): buffered with `MissingDependencies`. For an embedding set, D-4's steps 1
//    and 2 are the purge check and this one; its steps 3 to 9 follow (step 9 buffers with
//    `AwaitingGeneration`).
// 5. Applied by its own rule: `Applied` (for a purge, its entity was not yet in the purge set),
//    `Merged` (a purge of an entity already in it), `Replayed` (a creation whose row is present
//    with the same coordinates, D-7 case 1), `Superseded` (every field it wrote lost), `Discarded`
//    with the step of D-4, or `Rejected` with its reason (`Fault` for D-7 case 3, `SecondWrite`
//    for R-5).
//
// A receiver's HLC advances with every change that passed the skew check, whatever became of it
// afterwards, buffered changes included (T-3; `DeliveredChange.MovedClock`). A change turned away
// at admission, a no-op of X-2, a stub and a change buffered for skew do not move it. Only a no-op
// of X-2 and a stub are never buffered for skew; a discarded embedding set is judged after the
// skew check.
//
// ## Writes
//
// - **One transaction, one HLC.** A write's changes are listed, in order, on its "Logs:" line. One
//   transaction stamps every change and register it writes with one HLC (`WriteOutcome.Hlc`); no
//   two transactions share one (ruling N10). An expunge or a retention run is several transactions
//   (X-4).
// - **A creation carries no content with a scope of its own** (ruling N2). Creating a page logs
//   the page and its first revision; a document, the document and its first version; a
//   conversation, the conversation and its first message.
// - **Refusals.** When several apply, the first in this order is given (finding H3): read-only or
//   not yet adopted; then purged, whenever an entity in the write's scope or among its purge
//   references is in the purge set, whether or not its rows remain; then forbidden; then invalid.
//   A write into a project the site sees as deleted is invalid (ruling N11).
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
// `ChangeClock` with no site moves every instance, running or stopped. Corroboration is an event,
// not a state (ruling Q5): it happens when an instance first starts and when T-5 accepts a time
// after a reboot. After a reboot, a wall clock no further ahead of the last HLC than the skew
// bound is accepted at once (ruling N8); beyond it, the operating system's flag is read at that
// moment, or the peer's clock corroborates on the next handshake, or a site with no peer accepts
// it with an audit event. T-8 measures how far the wall clock and the suspend-counting reading
// have parted since the last corroboration.
//
// ## Product procedures the harness calls (principle 4)
//
// The simulation library implements no rule. Where an action involves a rule-level procedure, it
// calls the product's procedure in `Alexandria.Replication` directly, with no transport between
// them in phase 0:
//
// - `Pull`, `Settle`: what a responder reports and serves; what a puller selects (I-7) and how it
//   evaluates the reply: the fence merge (I-3), the evaluation order (I-5), self-fencing (I-8,
//   N3), corroboration by the peer's clock (T-5), the refusals of P-9 and K-4; and applying
//   changes (the D, R, X and G rules). Chunk sets are served only under the recorded hash (G-8).
// - `RestoreBackup`, `EnableReplication`: adopting an incarnation after a backup is loaded,
//   merging before adopting (I-6, I-9), the pruned-history check, the high-water mark.
// - `SeedSite`, `ExportSeed`: taking a seed from rows with its starting cursors, loading it,
//   adopting.
// - `CompleteRestore`: the open check, that the high-water mark is reached and nothing is buffered
//   below it.
// - `SetBuild`, `Observe.RecomputedProjections`: the full re-projection (P-1, P-9).
// - `RunJob`: the retention, pruning, collection and reconciler jobs.
// - Every `SiteWrite`: the domain handlers.
//
// Loading a backup or a seed file into a fresh database, copying it, and stopping and starting an
// instance are mechanisms, which the harness does itself.
//
// ## Restore and seed steps in phase 0
//
// 1. **Load.** The harness loads the backup's database (or the seed's rows) into a fresh database.
//    The site-local security reset of step 1 (tokens, hosts, sessions, the reset requirement on
//    local accounts) is phase 1A.
// 2. **Adopt.** The product's adoption procedure: with the peer reachable, the read-only
//    incarnation call and its HLCs merged first (I-6); the old incarnations retired with their
//    fences; the site's own retired cursors recorded (I-7); the `Site` row re-asserted. Writes
//    before adoption are refused as `NotAdopted` (I-9). Adoption logs `Site.Update` and an
//    administrative audit event (`AuditActions.IncarnationAdopted`) in the new incarnation.
// 3. **Pruned-history check**, with `Rejoin` and the peer reachable; on failure the report says
//    `PrunedHistory` and nothing is replayed.
// 4. **Replay** to the high-water mark captured at the start of this step. With `StopBeforeReplay`
//    the action stops here (`RestoreStep.Adopted`): the instance is in maintenance, refuses writes
//    as `ReadOnly` (`Maintenance`), and the test replays with ordinary pulls.
// 5. **Open.** `CompleteRestore`, or the action itself without `StopBeforeReplay`: open once the
//    high-water mark is reached and nothing below it is buffered; otherwise `Replaying`.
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
// - the form a change row is stored in (whole, stub, redacted, quoted text blanked): `Log(x)`,
//   `StoredChange.Form`;
// - incarnations and fences as the site evaluates them: `Replication(x).Incarnations`; the
//   `SiteRows` of the registers are the replicated input;
// - a projection: `State(x).Projections`, compared with `RecomputedProjections(x)` for P-1;
// - whether content survives anywhere, rows or payloads: `FindText`.
