# Contract coverage

Every case of the [case table](../architecture/convergence-rules.md#cases) whose phase cell lists
`0` (125 cases), written as calls on the simulation contract in `tests/Alexandria.Simulation`:
how it is set up, the action, and the observations that assert what its rules require. Where a
case also lists a later phase, the last line says what is left to it. The semantics the calls rely
on (instances, links, delivery, admission and judgement, clocks, refusals, restore steps) are in
`tests/Alexandria.Simulation/Semantics.cs`. After them come the phase 1A cases of decision 122: the
twelve of part A, for which the contract gained two additions, and the eight of part B, for which it
gained a world whose second site is initialised by itself and one kind of alert. No other case of a
later phase is here.

This file follows the rules as amended after the three reviews of this package (the rulings of
[the review record](reviews/P0-4.md), D1 to D7 and the third pass among them), and after the first
wave of specification tests ([its record](reviews/P0-6-wave-1.md)). It is the evidence
that the contract can express every case, not a specification of the tests: the test authors of P0-6
write the tests from the rules, and may express a case differently. After the cases come the rule
questions of the reworks, the phase column, and, last, what phase 0 cannot express.

## Notation

```
w = TwoSites              A and B, peers, connected; admin = w.Administrator
X(A, ...)                 await w.Act(new X(A, admin, ...)); the actor is admin unless "as u"
  .ok / .refused(K)       WriteOutcome committed, or Refusal.Kind == K
  .ch[i], .hlc            the i-th change it logged (its Logs line, from 0; .ch[last] the last),
                            and the HLC of its last transaction (each ChangeRef has its own)
p, r0 = CreatePage(A, P)  p the page, r0 its first revision; .ch[0] the page, .ch[1] the revision
c = CreateConversation(A as u, Documents)   an empty conversation (ruling D7)
PublishGeneration(A, r, v1, v2, cfg, chunks)   new PublishGeneration(A, admin, r, root of r, v1,
                            v2, cfg, chunks): the root is the source's page or document (N-H1)
PublishEmbeddings(A, g, s) new PublishEmbeddings(A, admin, source of g, its root, g, s)
pull B<-A [sel]           Pull(B, A, sel); sel is Everything unless given
hs B<-A                   Pull(B, A, HandshakeOnly): still an exchange in which B pulls, so B's
                            buffer is judged again, and not A's (T-4, decision 164); it may corroborate either side's time (T-5)
settle; cut A|B; heal A|B Settle; SetLink.Partition; SetLink.Heal
clock A <step>            ChangeClock(A, step); "clock *" moves every instance
skew A +d                 clock A Reboot(TimeSpan.Zero, OperatingSystemSynchronised: true)
                            { WallClockError = +d }: A's clock d ahead, accepted by T-5
job A <kind>              RunJob(A, SiteJob.kind)
S(A).R, S(A).P            State(A).Registers, State(A).Projections; P'(A) RecomputedProjections
R(A) D(A) L(A) Rep(A)     Replication, Derived, Log, Report
disp(A, ch)               the Disposition of ch's row in L(A); got(ch) the DeliveredChange of a pull
Applied, Superseded       Applied when the change altered anything at the receiver, Superseded
  Replayed                  only when it altered nothing; Replayed when already held, or for an
                            update whose HLC a field it writes already holds (R-1, D-7)
txt(A, m)                 FindText(Site(A), m); "txt(*, m) empty" means at every running instance
A#2 = Restore(bk){..}     RestoreBackup(bk){..}.Instance; "stop" is StopBeforeReplay = true
complete X                pull X<-(the other site's open instance) Everything, so the replay
                            reaches the high-water mark; then CompleteRestore(X).Step == Open
seed B from A             SeedSite(ExportSeed(A), Rebuild: B) -> B#2; a seed is always taken at
                            the other site
Unknown(T), Removal(K:n)  SiteBuild.Current with UnknownChangeTypes {T} / RemovalVersions {K: n}
fresh                     the case is repeated in a fresh world for each order listed
fresh-ok                  settle; S(A) == S(B), and S(x).P == P'(x) at every running instance;
                            before P0-12, which brings projections, S(A).R == S(B).R only
```

Every case ends, unless it says otherwise, with `fresh-ok`, which is not repeated below. `p`, `q`
are pages, `r0, r1` revisions, `P` a project, `c` a conversation, `g` a generation, `s` an embedding
space with an embedding profile `prof` of it, `u` a principal. Markers such as `"M1"` are unique
strings placed in content.

Three facts shape many entries:

- **A clock ahead of the peer's HLCs is made after creation.** The second site of a world is
  seeded from the first and adopts after merging its HLCs (I-6), so a wall-clock offset given at
  creation is absorbed. A case that needs a site's HLCs ahead of the other's uses `skew`, a
  reboot with no downtime. A clock step moves one instance only: a site rebooting for d while
  the other runs is `clock A Reboot(d, ..)` and `clock B Elapse(d)`.
- **With two sites, each site's arrival order is fixed**: it receives only the other's stream, in
  sequence order. A case that needs every order uses a restored observer: `B#2 = Restore(bk)
  {Rejoin, stop}` from a backup taken before the changes, which then receives both streams (its
  own old one is held by A, I-7) in the order the test names, and `complete B#2`.
- **A restored or seeded instance serves no embedding space it did not serve in its backup**, and
  a seeded one serves none at all, until `SetEmbeddingRole` says so.

## Helpers

Each shorthand is implemented once, in `tests/Alexandria.Replication.Tests/Spec/Support`: the
fixture `SpecWorld` and its members, the extensions of `Reading`, `OutcomeAssertions` and
`ConvergenceAssertions`, and `Builds`, `Marker` and `Orders`. A member whose name contains
`Assert` asserts; no other member does, except that `AssertFreshOk` settles first.

- `w = TwoSites`, `w = TwoSites { .. }`: `SpecWorld.TwoSites(configure)`; a chosen order of site
  identifiers: `SpecWorld.TwoSitesWithLowerIdentifier("A" or "B")`.
- `X(A, ...)`: `w.Act(new X(A, w.Admin, ...))`; a setup write that must commit:
  `w.ActAssertCommitted(...)`; `P = CreateProject(A); p, r0 = CreatePage(A, P)`:
  `w.CreateProjectWithPageAssertCommitted(A)`, whose key defaults to "ops" (a test of P-3 passes
  its keys explicitly).
- `.ok`, `.refused(K)`: `AssertCommitted()`, `AssertRefused(kind, readOnlyReason)`.
- `.ch[i]`, `.ch[last]`, `.hlc`: `outcome.Changes[i]`, `outcome.Last()`, `outcome.Hlc`; each
  change's own HLC is `ChangeRef.Hlc`.
- `PublishGeneration(..)`, `PublishEmbeddings(..)`: the contract's records, naming the source and
  its root.
- `pull B<-A [sel]`: `w.Pull(B, A)`, `w.Pull(B, A, selection, options)`, `w.PullInOrder`,
  `w.PullThrough`, `w.PullBatch`; `hs B<-A`: `w.Handshake(B, A)`.
- `settle`, `cut A|B`, `heal A|B`: `w.Settle()`, `w.Cut(A, B)`, `w.Heal(A, B)`; a forgery:
  `w.DeliverForged`; `StopInstance`, `StartInstance`: `w.StopInstance(x)`, `w.StartInstance(x)`.
- `clock A step`, `clock * step`: `w.Clock`, `w.ClockEverywhere`, `w.Elapse(d)`,
  `w.Elapse(A, d)`; `skew A +d`: `w.Skew(A, d)`; `clock A Reboot(d, ..); clock B Elapse(d)`:
  `w.RebootWhileOtherRuns(A, B, d, synchronised)`; `clock A RestartService(d); clock B
  Elapse(d)`: `w.RestartServiceWhileOtherRuns(A, B, d)`.
- `job A kind`: `w.RunJob(A, kind)`; `Unknown(T)`, `Removal(K: n)`, `Rules(n, min m)`:
  `Builds.Unknown`, `Builds.Removal`, `Builds.Rules`, with `w.SetBuild`.
- `PutBack(bk)`: `w.PutBack(bk)`, the instance the backup was taken of put back in place (I-10).
- `bk = TakeBackup(A)`, `A#2 = Restore(bk){..}`: `w.TakeBackup(A)`,
  `w.Restore(new RestoreBackup(bk) { .. })`; `complete X`: `w.CompleteAssertOpen(X, from)`, which
  holds only when `from` holds everything up to the high-water mark; otherwise the test first
  pulls from the instance that does.
- `sd = ExportSeed(A)`: `w.ExportSeed(A)`; a seed from it: `w.SeedFrom(sd, B, stop)`; `seed B
  from A`, exporting at that moment: `w.SeedFrom(A, B, stop)`; `Seed(sd)`: `w.SeedContents(sd)`.
- `S(A)`, `S(A).R`, `S(A).P`, `P'(A)`: `w.State`, `w.Registers`, `w.Projections`,
  `w.RecomputedProjections`; `R(A)`, `D(A)`, `L(A)`, `Rep(A)`: `w.Replication`, `w.Derived`,
  `w.Log`, `w.Report`; `Removals(A)`: `w.Removals(A)`; `Model()`: `w.Model()`.
- `disp(A, ch)`: `w.Disposition(A, ch)`; a change row and its form: `w.StoredChange(A, ch)` and
  its `Form`.
- `got(ch)`: `report.Got(ch)`, the change as delivered in that exchange (the second delivery
  after `DeliverTwice`), or, if it was not delivered in it, as it left the buffer; also over a
  settle's reports. `FromBufferOf(ch)` and "in FromBuffer": `report.FromBufferOf(ch)`. Both are
  asserted with `AssertDisposition`, `AssertBuffered`, `AssertMovedClock`.
- `R(B).Buffer has ch`, a buffer entry: `AssertBufferHolds(ch, reason)`, `AssertBufferEmpty()`,
  `BufferEntryOf(ch)`. A delivered change carries no missing-dependency set: a test that asserts
  the set splits the pull (through the dependent change, read the buffer entry's
  `MissingDependencies`, then through the dependency), as C-024 and C-032 do.
- `A's stream`, `Cursors[..]`: `w.CurrentStream(A)`, `CursorOf(stream)`; `A's head`: the
  sequence of the last write's `ChangeRef.Coordinates`, or the peer's `ReportedHeads` in
  `PeerOf(siteId)`; the log is no source for it, since K-1 prunes it; a known incarnation and its
  fence: `IncarnationOf(id)`; a peer as a site sees it: `PeerOf(siteId)`.
- `LogStart(A, stream)`: `R(A).LogStarts[stream]` (K-1, decision 122): the sequence and the
  identifier of the last change below the rows A holds of that stream; a stream held from its first
  change and never pruned has no entry.
- `Register{n}`, `Register{n, purges m}`: `ConfigurePeer(..., Register)` with
  `AcknowledgedPrunedChanges = n` and `AcknowledgedPurges = m`; `.refused(Unacknowledged){n, m}`: the
  refusal's `PrunedChanges` and `PurgedEntities`, each null where it is not asked for.
- `Rep(A) kind active`, `no kind`: `AssertAlertActive(kind)`, `AssertNoActiveAlert(kind)`; an
  exchange's result and facts: `AssertExchange`, `AssertResponderFenced`, `AssertPullerFenced`.
- `txt(A, m)`, `txt(*, m) empty`: `w.FindText`, `w.AssertNoText`, `w.AssertNoTextAnywhere`; in a
  seed export: `w.FindTextInSeed`, `w.AssertNoTextInSeed`; markers such as `"M1"`:
  `Marker.Of("M1")`.
- `S(A) == S(B)`, `S(A).R == S(B).R`, `S(x).P == P'(x)`: `w.AssertConverged(first, second, ..)`,
  `w.AssertRegistersEqual`, `w.AssertProjectionsMatchRecomputation`; `fresh-ok`:
  `w.AssertFreshOk(first, second, ..)`, which settles first. Both take the instances to compare,
  at least two; after a restore or seed the test names the instances it expects to agree.
  `AssertConverged`, `AssertFreshOk` and `AssertProjectionsMatchRecomputation` need the projections
  of P0-12; a test of an earlier package settles and asserts registers with
  `AssertRegistersEqual`. "Every running instance": `w.RunningInstances()`.
- `fresh` over orders: a theory, or a loop with a new world each time, over
  `Orders.Interleavings` (the orders a restored observer can receive streams in) or
  `Orders.Permutations`.
- `Race(prepare, First, Second) xN; verify`: `w.Race(name, prepare, verify, repetitions)`.

## Cases

### C-001 Transactions that commit out of allocation order (T-1, T-2, T-3)
```
setup   w = TwoSites; P = CreateProject(A); p, _ = CreatePage(A, P); q, _ = CreatePage(A, P)
act     Race(UpdatePage(A, p){Title}, UpdatePage(A, q){Title}) x100; after each: pull B<-A
verify  L(A), own stream: sequences gap-free from 1 (I-1); sequence order == .hlc order; no two
        .hlc equal; R(B).Cursors[A's stream].Applied == A's head; every change of A is in L(B)
T-3     with no time passing: a1, a2 = CreateProject(A) twice; b1 = CreateProject(B)
assert  a1.hlc and a2.hlc name R(A).Site and R(A).CurrentIncarnation, b1.hlc B's; a2.hlc >
        a1.hlc; b1.hlc equals neither
```
T-3's tie-break between rows of one transaction cannot be shown: no write of the contract stamps
two rows that a rule compares. The pull half, what B's received cursor may pass, is tested on C-017
(D-5), whose package first has the exchange; C-001's own tests write at one site and do not pull.
Honest only with real concurrency: phase 0 demonstrates it in the PostgreSQL run of P0-19.

### C-002 A site clock 90 seconds fast (T-3, T-4)
```
setup   w = TwoSites; p, _ = CreatePage(A, P); settle
act     skew A +90 s; a = UpdatePage(A, p){Title="a"}; pull B<-A
assert  got(a): Buffered ClockSkew, MovedClock false; R(B).Buffer has a; Rep(B) ClockSkewDeferred
        with Origin A; R(B).Cursors[A].Applied < a.ch[0].Sequence
act     clock * Elapse(31 s); pull B<-A            // a is now 59 s ahead of B's wall clock
assert  FromBufferOf(a) Applied, MovedClock true; S(B).R.Pages[p].Title == ("a", a.hlc)
act     b = UpdatePage(B, p){Title="b"}; UpdatePage(A, p){Position="x"}; settle
assert  b.hlc > a.hlc; Title == ("b", b.hlc) at both; disp(A, b) Applied; S(A).R == S(B).R
```

### C-003 A clock that jumps thirty days forward while running (T-5)
```
setup   w = TwoSites; p, _ = CreatePage(A, P)
act     clock A JumpWallClock(+30 d); UpdatePage(A, p){Title}
assert  .refused(ReadOnly), ReadOnlyReason ClockJumped; Rep(A) ClockJumped active;
        L(A) gains no change; R(A).LastHlc unchanged
```

### C-004 A deferred stream accepted with the override (T-4, T-6)
```
setup   w = TwoSites; p; settle; skew A +1 h; a = UpdatePage(A, p){Title}; pull B<-A
        // got(a) Buffered ClockSkew
act     AcceptSkew(B, origin A).ok     // no pull: the override passes a through the skew
                                       // check, and its judgement continues there and then
assert  disp(B, a) Applied with a.hlc unaltered; R(B).Buffer empty; R(B).LastHlc >= a.hlc;
        Rep(B) SkewAccepted, no ClockSkewDeferred; S(B).R.AuditEvents has one with Action
        SkewAccepted
act     b = UpdatePage(B, p){Title}; pull A<-B
assert  got(b) Applied, not Buffered; R(A).Buffer empty; no second AcceptSkew
```

### C-005 Reboots and a service restart (T-5)
```
setup   w = TwoSites; p
beyond, corroborated    clock A Reboot(2 h, OperatingSystemSynchronised: true);
                        clock B Elapse(2 h); UpdatePage(A, p).ok
beyond, uncorroborated  cut A|B; clock A Reboot(2 h, false); clock B Elapse(2 h)
                        UpdatePage(A, p).refused(ReadOnly, ClockUncorroborated); Rep(A)
                        ClockUncorroborated
                        heal A|B; hs A<-B                 // the peer's clock agrees
                        UpdatePage(A, p).ok
within the bound        clock A Reboot(30 s, false); clock B Elapse(30 s); UpdatePage(A, p).ok
no peer                 w = TwoSites { RegisterPeers = false }; clock A Reboot(2 h, false);
                        UpdatePage(A, p).ok; S(A).R.AuditEvents has ClockAcceptedWithoutPeer
restart                 clock A RestartService(2 h); clock B Elapse(2 h); UpdatePage(A, p).ok
restart then jump       clock A RestartService(2 h); clock B Elapse(2 h);
                        clock A JumpWallClock(+1 h); UpdatePage(A, p).refused(ReadOnly,
                        ClockJumped)
```
After each accepted time, and after the exchange in which B's clock agreed, R(A).Clocks
.LastCorroboratedWallClock is that time (rulings Q5, D2). Later (1B): the platform's boot clock and
synchronisation flag.

### C-006 A backward clock jump at the origin followed by a delete (K-2, X-3)
```
setup   w = TwoSites; p; settle
act     clock A JumpWallClock(-100 d); d = Delete(A, p); settle
        daily: clock * Elapse(1 d); settle; job B Retention
assert  B's PurgesIssued is empty on every day before 90 d have passed on B's wall clock since
        the latest of (d's CreatedAt, B's stored time for d, d.hlc physical) and in B's running
        time since stored, and == [p] on the first day both have
        job A Retention issues nothing meanwhile: A's wall clock is behind its own HLC
```
A backward jump needs no guard (T-5), so A's writes are accepted throughout.

### C-007 Restoring the same backup twice; two concurrent restores (I-1, I-4, I-5)
```
setup   w = TwoSites; bk = TakeBackup(A); writes at A; settle
twice   A#2 = Restore(bk){Rejoin}; A#3 = Restore(bk){Rejoin}     // A#3 replaces A#2
assert  A#2's incarnation != A#3's; at R(B) and R(A#3) exactly one KnownIncarnation of A is
        current (A#3's); the original's and A#2's are retired with Fence == B's received
        sequence for each
concurrent  A#2 = Restore(bk){Rejoin, ReplaceInstance=false, stop}
            A#3 = Restore(bk){Rejoin, ReplaceInstance=false, stop}
            // neither adoption is known to B when the other reads B's incarnations; both take
            // the links of A, the instance the backup was taken from
            complete A#2; complete A#3; writes at both; settle
assert  at B, A#2 and A#3 exactly one incarnation of A is current: the higher
        (adoption HLC, incarnation id); the other instance learned in an exchange that it is
        retired (ResponderFenced or PullerFenced), has ReadOnly IncarnationRetired and Rep
        SelfFenced; its fence is what it wrote, and every change it wrote is at B and at the
        current instance; the original instance A is fenced the same way; S(B) equals S of the
        current instance
```
Later (1A): the real backup and restore commands.

### C-008 A second restore on a slow clock (I-4, I-5, I-6)
```
setup   w = TwoSites; bk = TakeBackup(A); A#2 = Restore(bk){Rejoin}; settle
reach   UpdatePage(A#2, p); A#3 = Restore(bk){Rejoin, ReplaceInstance=false,
        WallClockOffset=-1 h}; settle
assert  A#3's AdoptionHlc > A#2's (I-6 merged B's CurrentIncarnationHlc first) and A#3 holds
        A#2's incarnation in its retired map; exactly one current incarnation (A#3's) at A#3
        and B; A#2 ReadOnly IncarnationRetired; A#2's write is at B and A#3
unreachable  cut A#2|B; cut A|B    // A#3 takes the links of A, the instance bk was taken from
             A#3 = Restore(bk){Rejoin, ReplaceInstance=false, WallClockOffset=-1 h,
             OpenDegradedIfUnreachable}
             w3 = UpdatePage(A#3, q){Title="degraded"}        // written while degraded
             heal A#2|B; heal A#3|B; settle
assert  A#3 could not know A#2's later incarnation: its AdoptionHlc < A#2's; A#2 stays the one
        current incarnation at B and A#2; A#3 learned it is retired, raised its fence to what
        it wrote and went read-only (Rep SelfFenced); w3 is at B and at A#2 under that fence,
        and S(A#2) == S(B), Title of q "degraded" at both
```

### C-009 A restore performed while the link is down, then reconnection (I-2, I-3)
```
setup   w = TwoSites; A writes to sequence 5; bk = TakeBackup(A); A writes 6..10; settle
act     cut A|B; A#2 = Restore(bk){Rejoin, OpenDegradedIfUnreachable}    // takes A's cut link
assert  Step OpenDegraded; R(A#2) fence of A's old incarnation == 5
act     UpdatePage(A#2, p).ok; heal A#2|B; settle
assert  fence == 10 at A#2 and at B (I-3: the maximum of reported and received); A#2 holds
        6..10, pulled from B as its own retired stream; A#2's degraded write is at B
```

### C-010 A retired incarnation's unreplicated backup changes reach the peer (I-2)
```
setup   w = TwoSites; A writes 1..5; pull B<-A Batch(A's stream, 3); bk = TakeBackup(A)
act     A#2 = Restore(bk){Rejoin, ReplaceInstance=false}      // A keeps running, stale
        pull B<-A#2
assert  B's fence of A's old incarnation == 5 (max of the backup's 5 and B's received 3);
        B applied 4 and 5 from A#2's copy of the old stream (at or below the fence)
act     x = UpdatePage(A, p)          // the stale instance writes 6 before it learns
        pull B<-A
assert  ResponderFenced: A raised its fence to 6 and went read-only; got(x) Applied: it is at
        or below the raised fence (I-3, I-8)
act     DeliverForged(B, c5, OtherCoordinates)   // c5: A's fifth change, a creation; the forged
                                                 // coordinates are beyond any A reached
assert  got Rejected(AboveFence) at admission (I-2), before D-7 is consulted; Rep(B)
        ChangeRejected naming it: every rejection is reported
```

### C-011 A fence that rises after its cursor was complete (I-3, I-7)
```
setup   w = TwoSites; A writes 1..10, with bk = TakeBackup(A) taken at 5; settle   // B has 10
act     cut A|B; A#2 = Restore(bk){Rejoin, OpenDegradedIfUnreachable}
assert  R(A#2), old incarnation: Fence 5, Cursor Received == Applied == 5
act     heal A#2|B; pull B<-A#2                  // B learns the retirement: fence max(5, 10)
        pull A#2<-B
assert  R(A#2) fence of the old incarnation == 10; this pull delivered 6..10 of it
act     pull A#2<-B
assert  Delivered has no change of the old incarnation; R(A#2).Cursors still holds its cursor
```

### C-012 A stale instance fencing itself (I-8)
```
setup   w = TwoSites; bk = TakeBackup(A)
act     A#2 = Restore(bk){Rejoin, ReplaceInstance=false}; x = UpdatePage(A, p); settle
assert  an exchange with A reported ResponderFenced or PullerFenced; R(A).ReadOnly
        IncarnationRetired; Rep(A) SelfFenced; x, written before A learned, is at B;
        UpdatePage(A, p).refused(ReadOnly, IncarnationRetired)
```

### C-013 The two sites' changes delivered in either order (R-1, R-2)
```
setup   w = TwoSites; p; settle; cut A|B
act     a = UpdatePage(A, p){Title="a"}; clock * Elapse(1 s); b = UpdatePage(B, p){Title="b"};
        x = UpdatePage(A, p){Position="x"}; heal A|B
        fresh: pull A<-B then pull B<-A, and pull B<-A then pull A<-B
assert  Title == ("b", b.hlc), Position == ("x", x.hlc) at both; disp(B, a) Superseded;
        disp(B, x) Applied; disp(A, b) Applied
```
One stream always applies in sequence order, so each site receives the other's in order.

### C-014 A member removed at one site and re-added at the other (R-1, R-3)
```
setup   w = TwoSites; P; u = CreatePrincipal(A, LocalUser); SetMember(A, ProjectMembership(P,
        u, Editor)); settle; cut A|B
act     y = SetMember(B, ProjectMembership(P, u, Viewer)); clock * Elapse(1 s);
        x = SetMember(A, ProjectMembership(P, u, None)); heal; settle
        and the reverse HLC order (A first, B later)
assert  one Relations row for (P, u) at both, with the same identifier; Role == the value with
        the higher HLC; the lower-HLC change Superseded where it arrived second
late    cut; v = SetMember(B, (P, u, Contributor)); clock * Elapse(1 s);
        z = SetMember(A, (P, u, None)); heal; settle
assert  at B the removal z arrived after B's older update v: Role == (None, z.hlc) at both
```

### C-015 A local group member and a label removed and re-added concurrently (R-3)
```
setup   w = TwoSites; G = CreatePrincipal(A, LocalGroup); u; l = CreateLabel(A, "x"); p;
        SetMember(A, LocalGroupMembership(G, u, true)); SetMember(A, LabelAssignment(l, p, true))
        settle; cut A|B
act     A writes both false; clock * Elapse(1 s); B writes both true; and the reverse order
assert  one row per relation at both, same identifiers; IsMember / IsAssigned == the value with
        the higher HLC
```

### C-016 A password changed at one site and the account disabled at the other (R-2, R-3)
```
setup   w = TwoSites; u = CreatePrincipal(A, LocalUser); SetCredential(A, u){Password="p1",
        IsEnabled=true}; settle; cut A|B
act     a = SetCredential(A, u){Password="p2"}; b = SetCredential(B, u){IsEnabled=false}
assert  S().R.Credentials[u]: PasswordHash register has a.hlc (A's new hash), IsEnabled ==
        (false, b.hlc), at both; MustChangePassword unchanged
```

### C-017 One permanently buffered change followed by more than a batch (D-5)
```
setup   w = TwoSites; SetBuild(B, Unknown(Attachment.Create))
act     x = AddAttachment(A, p); 25 UpdatePage writes at A; pull B<-A {BatchSize=10}
assert  got(x) Buffered UnknownOperation; R(B).Cursors[A]: Received == A's head,
        Applied == x.ch[0].Sequence - 1; the 25 later writes are in S(B).R; Rep(B)
        BufferedUnknown
```
`fresh-ok` does not apply: x stays buffered.

### C-019 A transient page-tree cycle across a partition, every delivery order (P-2)
```
setup   w = TwoSites; p, q, r roots of P at A; settle; bk = TakeBackup(B); cut A|B
        c1 = UpdatePage(A, p){RequestedParent=q}; c2 = UpdatePage(B, q){RequestedParent=r};
        c3 = UpdatePage(A, r){RequestedParent=p}; heal; settle
act     fresh for each order of {c1, c2, c3} with c1 before c3:
        B#2 = Restore(bk){Rejoin, stop}; pull B#2<-A InOrder(that order); complete B#2
assert  after each pull S(B#2).P == P'(B#2); finally S(B#2) == S(A): exactly one of p, q, r has
        Tree Parent null and IsDisplaced, the one whose RequestedParent register has the highest
        HLC; the others parented; every register unchanged
```
A tie between parent registers needs one transaction writing two of them; the product's only
multi-page write, `Move { WithDescendants }`, writes `ProjectId` registers, so it cannot arise.

### C-020 A requested parent deleted, purged or moved to another project (P-2, X-2)
```
setup   w = TwoSites; q root of P; p, _ = CreatePage(A, P){RequestedParent=q}; settle
deleted   Delete(A, q)                      -> S().P.Tree[p]: Parent null, IsDisplaced
          Restore(A, q)                     -> Parent q, not displaced
purged    Expunge(A, Of(q))                 -> Parent null, IsDisplaced; S().R.Pages[p]
                                               .RequestedParent still (q, its hlc)
moved     Move(A, q, P2){WithDescendants=false} -> p a displaced root of P; q in P2
subtree   Move(A, q, P2)                    -> p moved with q, in P2, parented, not displaced
```

### C-021 A key created, renamed and concurrently reused (P-3)
```
setup   w = TwoSites; P1 = CreateProject(A, "ops"); settle; cut A|B
act     UpdateProject(A, P1){RequestedKey="infra"}; P2 = CreateProject(B, "ops")
assert  at B before the heal: S(B).P.Projects[P2] == (Key "ops-2", KeyTaken true); the
        projection names no holder
act     heal; settle
assert  Key(P1) == "infra", Key(P2) == "ops", KeyTaken false, at both
```
The owner is told by the projection's `KeyTaken`, not by an alert.

### C-022 Keys `ops`, `ops` and `ops-2` across create, rename, delete, restore (P-3)
```
setup   w = TwoSites; bk = TakeBackup(B); cut A|B
        P1 = CreateProject(A, "ops"); clock * Elapse(1 s); P2 = CreateProject(B, "ops");
        clock * Elapse(1 s); P3 = CreateProject(A, "ops-2"); heal; settle
assert  Key: P1 "ops", P2 "ops-2", P3 "ops-2-2" at both
orders  fresh for each order of {P1, P2, P3} with P1 before P3: B#2 = Restore(bk){Rejoin,
        stop}; pull B#2<-A InOrder(that order); complete B#2 -> the same keys, and
        S(B#2).P == P'(B#2) after each pull
act     Delete(A, P1); settle -> no key moves; Restore(B, P1); settle -> no key moves
act     UpdateProject(A, P1){RequestedKey="x"}; settle
assert  P1 "x", P2 "ops", P3 "ops-2" at both
```

### C-023 Key allocation across delete, restore and purge (P-3, X-1)
```
setup   w = TwoSites; P1 = CreateProject(A, "ops"); Delete(A, P1); settle
act     P2 = CreateProject(B, "ops"); settle    -> Key(P2) == "ops-2": P1 keeps its key
act     cut A|B; z = Restore(B, P1).ok; Expunge(A, Of(P1)); heal; settle
assert  Key(P2) == "ops" at both; disp(A, z) NoOpPurged; P1 absent, in the purge set
        Restore(A, P1).refused(Purged)          // purged, though its rows are gone (H3)
```

### C-024 A merge revision arriving before one of its parents (D-3, P-4)
```
setup   w = TwoSites; p, r0 = CreatePage(A, P); settle; bk = TakeBackup(B); cut A|B
        r1 = AddRevision(A, p, r0); r2 = AddRevision(B, p, r0); heal; settle
        rM = AddRevision(A, p, r1){MergedFrom=[r2]}; settle
act     B#2 = Restore(bk){Rejoin, stop}    // r2 is now in B's old stream, held by A
        pull B#2<-A Through(rM.ch[0])
assert  got(rM) Buffered MissingDependencies; R(B#2).Buffer entry of rM: MissingDependencies {r2}
act     pull B#2<-A Through(r2.ch[0])
assert  got(r2) Applied; FromBufferOf(rM) Applied
act     complete B#2
assert  S(B#2).P.Content[p]: EffectiveHeads {rM}, CurrentRevision rM, not in conflict;
        S(B#2) == S(A)
```

### C-025 A merge arriving where the current head differs from its first parent (P-4)
```
setup   w = TwoSites; p, r0; settle; cut A|B; r1 = AddRevision(A, p, r0); clock * Elapse(1 s);
        r2 = AddRevision(B, p, r0)           // at B the current revision is r2
        heal; pull A<-B
act     rM = AddRevision(A, p, r1){MergedFrom=[r2]}; pull B<-A
assert  got(rM) Applied; S(B).P.Content[p]: EffectiveHeads {rM}, CurrentRevision rM,
        IsInConflict false
```

### C-026 A delete concurrent with an unseen revision (P-5)
```
setup   w = TwoSites; p, r0; settle; bk = TakeBackup(B); cut A|B
act     r1 = AddRevision(A, p, r0); d = Delete(B, p)      // B saw heads {r0}
        variants: d's HLC below r1's and above it (Elapse between, in either order)
        heal; settle; and fresh: B#2 = Restore(bk){Rejoin, stop};
        pull B#2<-A InOrder([r1, d]) and InOrder([d, r1]); complete B#2
assert  at every site: S().P.Content[p]: IsDeleted false, IsDeleteConflicted true,
        CurrentRevision r1; S().R.Pages[p].Deletes == {(d.hlc, {r0}, d's coordinates and
        CreatedAt)}; RestoreHlc null
```

### C-027 Two concurrent deletes observing different heads (P-5, R-4)
```
setup   w = TwoSites; p, r0; settle; cut A|B
act     r1 = AddRevision(A, p, r0); r2 = AddRevision(B, p, r0); Delete(A, p); Delete(B, p)
assert  Deletes holds both records, heads {r1} and {r2}, at both; IsDeleted true,
        IsDeleteConflicted false
```

### C-028 A replicated revision after a delete raises the banner; keep clears it (P-5)
```
setup   w = TwoSites; p, r0; settle; cut A|B
act     Delete(A, p); r1 = AddRevision(B, p, r0)        // through the editor; p live at B
        heal; settle
assert  at both: IsDeleteConflicted true; RestoreHlc null (r1's application wrote none)
act     Restore(A, p); settle                            // the keep action
assert  IsDeleted false, IsDeleteConflicted false at both
api     on a deleted page: AddRevision(A, p, r0){ThroughEditor=false}.ok -> delete-conflicted,
        RestoreHlc unchanged (Q3)
```

### C-029 A concurrent drag-reorder of a deleted page (P-5)
```
setup   w = TwoSites; p; settle; cut A|B
act     Delete(A, p); clock * Elapse(1 s); UpdatePage(B, p){Position="z"}; heal; settle
assert  IsDeleted true at both; Position register == "z" (metadata never affects liveness)
```

### C-030 A project deleted after content was created in, moved to or attached within it (P-6, N-3)
```
setup   w = TwoSites; P with p0; P2 with q; settle; bk = TakeBackup(B); cut A|B
act     x = one of CreatePage(B, P) | Move(B, q, P) | AddAttachment(B, p0); d = Delete(A, P)
        heal; settle; and fresh: B#2 = Restore(bk){Rejoin, stop};
        pull B#2<-A InOrder([x.ch[last], d.ch[0]]) and InOrder([d.ch[0], x.ch[last]]);
        complete B#2                     // x.ch[last]: the page's first revision, for a creation
assert  at every site: S().P.Projects[P]: IsDeleted, HasUnseenContent; S().R.Projects[P] equal;
        for the move, the uncovered coordinates are S().R.Pages[q].ProjectIdOrigin, those of x
act     Delete(A, P) again                               // the confirming delete
assert  HasUnseenContent false at every site
```
B writes into P before it has seen the delete; afterwards a local write into P is invalid (D7).
The confirming delete is one of the three writes to a deleted project that P-6 does not refuse.

### C-031 An attachment deleted at one site and restored at the other (P-7)
```
setup   w = TwoSites; a = AddAttachment(A, p); Delete(A, a); settle; cut A|B
act     Restore(B, a); clock * Elapse(1 s); Delete(A, a); and the reverse order
assert  S().R.Attachments[a]: Deleted and RestoreHlc each hold their maximum;
        S().P.AttachmentIsDeleted[a] == (DeletedHlc > RestoreHlc), equal at both
act     Delete(A, p); settle -> AttachmentIsDeleted[a] true (it takes its page's liveness)
```

### C-032 A restored site receiving its own page before the peer's project (D-1, D-2)
```
setup   w = TwoSites; bk = TakeBackup(A); P = CreateProject(B); settle;
        p, r0 = CreatePage(A, P); settle
act     A#2 = Restore(bk){Rejoin, stop}; pull A#2<-B Through(p.ch[1])
assert  got(p.ch[0]) and got(p.ch[1]) Buffered MissingDependencies; R(A#2).Buffer entries:
        p's creation {P}, r0 {p}
act     pull A#2<-B Through(P.ch[0])
assert  got(P.ch[0]) Applied; FromBufferOf(p.ch[0]) and FromBufferOf(p.ch[1]) Applied; no
        exception from the harness
act     complete A#2
```

### C-033 A seed export's cursor for the exporter's own stream (I-1, D-5)
```
setup   w = TwoSites; writes at A; settle; clock * Elapse(91 d); settle;
        job A ChangeLogPruning                       // A's early changes are pruned
act     sd = ExportSeed(A); Seed(sd).StartingCursors[A's stream] == A's head
        more writes at A; B#2 = SeedSite(sd, Rebuild: B)
assert  Step Open, no PrunedHistory; the catch-up delivered only A's changes after the export
```
Later (1B): the seed export file and the command.

### C-034 Different output hashes, and embeddings of the losing text, in both orders (G-3, D-4)
```
setup   w = TwoSites; SetEmbeddingRole(A and B, s, prof, Active); p, r = CreatePage(A, P)
        (origin A); settle
peer first  gB = PublishGeneration(B, r, 1, 1, cfg, ["Y"]); eB = PublishEmbeddings(B, g, s);
            pull A<-B                        // A now holds g's row, published by B, and eB
            gA = PublishGeneration(A, r, 1, 1, cfg, ["X"])   // the origin derives (R2)
            pull B<-A
assert  gA logged a publication though the row existed: the origin's replaces B's (G-3, R2);
        D(A) chunks of g hash("X"), and A dropped eB's vectors; got(gA) at B Applied; D(B)
        chunks hash("X"), no vector with OutputHash hash("Y") at either site
partition  in a fresh world: cut A|B; gA = PublishGeneration(A, r, 1, 1, cfg, ["X"]);
           gB = PublishGeneration(B, r, 1, 1, cfg, ["Y"]); eB = PublishEmbeddings(B, g, s);
           heal; settle
assert  disp(A, gB) Superseded; disp(A, eB) Discarded(7); disp(B, gA) Applied; no vector of
        hash("Y") anywhere
both    S().R.Generations[g]: OutputHash hash("X"), PublishedBySiteId A, Origin gA's
        coordinates, at both; Rep(B) GenerationOutputDiffers names r
```
Phase 0 asserts rows and selection; the chunk set itself moves in C-072.

### C-035 Peer's embeddings of the winning text replayed before the generation (D-4)
```
setup   w = TwoSites; SetEmbeddingRole(A and B, s, prof, Active); p, r (origin A);
        bk = TakeBackup(A)                           // A serves s in the backup
        g = PublishGeneration(A, r, ...); settle; e = PublishEmbeddings(B, g, s); settle
act     A#2 = Restore(bk){Rejoin, stop}; pull A#2<-B InOrder([e, g])   // g in A's old stream
assert  got(e) Buffered AwaitingGeneration (D-4 step 9: no generation row yet); after g is
        Applied, FromBufferOf(e) Applied (step 6); D(A#2).Embeddings for g's chunks have
        OutputHash g's; R(A#2).Buffer empty
act     complete A#2
```
D-4 step 4 reads currency, liveness and policy only, so a set with no generation row reaches
step 9.

### C-036 Generation published, its log entry pruned, a site seeded, catch-up (D-4, N-4)
```
setup   w = TwoSites; SetEmbeddingRole(A and B, s, prof, Active); p, r (origin A);
        g = PublishGeneration(A, r, ...); settle; clock * Elapse(91 d); settle;
        job A ChangeLogPruning                       // g's change is pruned at A
act     B#2 = seed B from A {stop}; complete B#2     // the seed holds g's row and chunks, no log
        e1 = PublishEmbeddings(A, g, s); pull B#2<-A
assert  got(e1) Discarded(3): the seeded instance serves no space yet; nothing buffered
act     SetEmbeddingRole(B#2, s, prof, Active); e2 = PublishEmbeddings(A, g, s); pull B#2<-A
assert  got(e2) Applied (D-4 step 6): judged against the generation row from the seed; L(B#2)
        holds no DerivationGeneration change for g; nothing waits for a change (N-4)
```

### C-037 An embedding set for a source superseded or made lexical-only meanwhile (D-4, G-5)
```
setup   w = TwoSites; SetEmbeddingRole(A and B, s, prof, Active); p, r1 (origin A);
        g1 = PublishGeneration(A, r1, ...); settle; cut A|B; e = PublishEmbeddings(B, g1, s)
superseded  AddRevision(A, p, r1); heal; pull A<-B         -> disp(A, e) Discarded(4)
lexical     SetPolicy(A, ProjectModelPolicy(P2){IsRestricted=true}); Move(A, p, P2);
            heal; pull A<-B -> disp(A, e) Discarded(4); S(A).P.Sources[r1].EmbeddableIn lacks s
assert  D(A) holds no vector of g1; once p is back in P, job A EmbeddingReconciler queues
        (r1, s) at once, r1 having originated at A (G-7)
```

### C-038 Two sites embedding the same chunk in the same space (G-4)
```
setup   w = TwoSites; SetEmbeddingRole(A and B, s, prof, Active); g of r (origin A) held at
        both; cut A|B
act     a = PublishEmbeddings(A, g, s){VectorSeed=1}; b = PublishEmbeddings(B, g, s)
        {VectorSeed=2}; heal; settle
assert  D().Embeddings for each chunk of g: OriginSiteId A, the same Vector, Origin a's
        coordinates, at both; disp(B, a) Applied; disp(A, b) Superseded
```

### C-039 The chunking configuration changed differently at both sites (G-2, P-8)
```
setup   w = TwoSites; p, r; cut A|B
act     c1 = CreateChunkingConfiguration(A, s1); c2 = CreateChunkingConfiguration(B, s2);
        SetGlobalSetting(A, ActiveChunkingConfigurationId, c1); clock * Elapse(1 s);
        SetGlobalSetting(B, ActiveChunkingConfigurationId, c2);
        g1 = PublishGeneration(A, r, 1, 1, c1, ...); g2 = PublishGeneration(B, r, 1, 1, c2, ...)
        heal; settle
assert  S().R.Settings[Active] == c2 at both (one row, its identifier derived from the name);
        S().P.Sources[r].LexicallyActiveGeneration == g2 at both
```

### C-040 A superseded revision's chunks collected at one site only (G-6)
```
setup   w = TwoSites; p, r1; g1; r2 = AddRevision(A, p, r1); g2; settle; clock * Elapse(91 d)
act     job A ChunkCollection
assert  D(A).Generations[g1].ChunksPresent false, D(B) true; S(A).P.Sources == S(B).P.Sources,
        with LexicallyActiveGeneration of r2 == g2 and its OutputHash equal at both
```

### C-041 A purge delivered before and after a late edit, restore or move (X-1, X-2)
```
setup   w = TwoSites; p, r0 (deleted, for the restore variant); settle; cut A|B
act     Expunge(A, Of(p)); x = one of UpdatePage(B, p) | Restore(B, p) | Move(B, p, P2) |
        AddRevision(B, p, r0, "M1"); heal; pull A<-B; settle
assert  at A x arrived after the purge: got(x) NoOpPurged with MovedClock false, disp(A, x)
        NoOpPurged; at B the purge arrived after x and removed what x wrote; x's row Form Stub at
        both; p in the purge set and no row of p at both; txt(*, "M1") empty
```

### C-042 A page moved into a project that is purged meanwhile (X-2, X-4)
```
setup   w = TwoSites; P2 empty; p in P; settle; cut A|B
act     Expunge(A, Of(P2)); Move(B, p, P2); heal; settle
assert  p kept at both, S().R.Pages[p].ProjectId == P2, S().P.Content[p].IsOrphaned;
        Rep().Orphaned has p, at both
```

### C-043 The same entity purged at both sites (X-1)
```
setup   w = TwoSites; p; settle; cut A|B
act     a = Expunge(A, Of(p)); b = Expunge(B, Of(p)); heal; settle
assert  S().R.PurgeSet[p] equal at both: PurgedHlc the lower of the two, with its reason, actor
        and coordinates; at each site the other's purge arrived as Merged
```

### C-044 The head revision expunged (X-6, P-4)
```
setup   w = TwoSites; p: r0 -> r1; settle
act     x = Expunge(A, Of(r1))
assert  S().R.Revisions[r1].IsStub, Parent r0; EffectiveHeads {r0}, CurrentRevision r0 at both;
        PurgeSet[r1].Stub carries r1's edges, HLC and coordinates, as x's PurgedRevision does
```

### C-045 A middle revision expunged (X-6, P-4)
```
setup   p: r0 -> r1 -> r2; act Expunge(A, Of(r1))
assert  EffectiveHeads {r2}; Revisions[r2].Parent == r1 (the stub keeps the graph connected)
```

### C-046 A merge revision expunged (X-6, P-4)
```
setup   r1, r2 heads of p; rM = AddRevision(A, p, r1){MergedFrom=[r2]}; act Expunge(A, Of(rM))
assert  EffectiveHeads {r1, r2}; IsInConflict true at both
```

### C-047 The observed head of a deleted page expunged (X-6, P-5)
```
setup   p: r0 -> r1; Delete(A, p) (heads {r1}); settle; act Expunge(A, Of(r1))
assert  EffectiveHeads {r0}, covered as an ancestor of r1: IsDeleted true at both
```

### C-048 A late revision naming an expunged revision as its parent (X-6, D-2)
```
setup   p: r0 -> r1; settle; cut A|B
act     Expunge(A, Of(r1)); r2 = AddRevision(B, p, r1); heal; settle
assert  at A r2 arrived after the purge: Applied, r1 satisfied by the purge set (D-2) and not
        in r2's scope; at B the purge arrived after r2; EffectiveHeads {r2} at both
```

### C-049 A peer deregistered with unacknowledged changes (K-4, K-1)
```
setup   w = TwoSites; settle; B writes 3 changes; hs A<-B       // A learns B's head
        cut A|B; A writes 2 changes; clock * Elapse(91 d)
act     job A ChangeLogPruning -> A's 2 unacknowledged changes are not pruned
        ConfigurePeer(A, B, Deregister).ok, UnreceivedChanges == 3
        job A ChangeLogPruning -> they are pruned now
        heal; pull B<-A -> RefusedDeregistered; R(B).ReadOnly DeregisteredByPeer (C-077)
act     ConfigurePeer(A, B, Register{2}) // at the surviving site, before the seed is loaded:
                                        // loading makes the read-only incarnation call (K-4);
                                        // it acknowledges the 2 changes pruned (decision 122)
        B#2 = seed B from A {stop}; complete B#2; settle
assert  B#2 open and replicating; no exchange with B#2 refused; S(A) == S(B#2)
```

### C-050 Incremental projections against a full recomputation (P-1)
```
for each fuzzer seed: w = TwoSites { Seed }; random actions at random sites, random pulls,
        partitions and restores (P0-17's generators); after every action and at the end:
assert  S(x).P == P'(x) at every running instance; after settle, S(A) == S(B)
```

### C-051 A rule-version change: both sites re-project and agree (P-9)
```
setup   w = TwoSites; a random history; settle
act     SetBuild(A, Rules(2, min 1)); hs A<-B; hs B<-A
assert  Rep(A) and Rep(B) ProjectionsMayDiffer; S(A).R == S(B).R; S(A).P == P'(A)
act     SetBuild(B, Rules(2, min 1)); settle
assert  S(x).P == P'(x) at both (the re-projection equals the recomputation); S(A) == S(B);
        ProjectionsMayDiffer false at both
```
Machinery only: no second rule version exists, so the re-projection runs the same rules.

### C-052 Identifiers generated at two disconnected sites never collide (N-1)
```
setup   w = TwoSites; cut A|B
act     200 CreateProject(A) and 200 CreateProject(B), alternating, with no time passing
assert  the 400 identifiers are distinct, and each is a UUID v7 (version 7, the RFC variant)
```
No settle: the case passes at P0-8, which has no exchange, and projects are its only writes. The
other rows with random identifiers are shown UUID v7 on C-121 and C-112. The case's former second
clause, independent creations of derived rows being one row, is now C-124; that a derived
identifier differs whenever its inputs do is shown on C-066 and C-124.

### C-053 A change stored before the row it references; a referenced row purged (N-5, D-1, X-5, X-7)
```
before  P, q at A; settle; SetBuild(B, Unknown(Page.Create)); p2 = CreatePage(A, P);
        u = UpdatePage(A, q){RequestedParent=p2}; pull B<-A -> got(u) Buffered
        MissingDependencies {p2}, no row of p2 at B; SetBuild(B, Current); pull B<-A -> p2 and u
        Applied, q's RequestedParent == (p2, u.hlc); no exception from the harness
purged  q, _ = CreatePage(A, P){RequestedParent=p}; g of r (a revision of p);
        c = CreateConversation(A, Documents); m = AddMessage(A, c, Assistant, "a")
        {Citations=[(r, p, g, 0, "Q1")]}; settle      // r becomes a prompt source of m too
act     Expunge(A, Of(p)); settle
assert  q kept with RequestedParent register == (p, its hlc), Tree Parent null, IsDisplaced;
        m kept, IsRedacted (X-7), its citation's QuotedText "" (X-5); nothing else of q or m
        changed; Removals(A) lists only rows with Cause Purge
```
Group P0-14: the purged half needs the redaction of X-7. Each clause is also tested where it can
first pass: the buffering on C-032 (D-1), the purge on C-097 (N-5, X-5), and the redaction on
C-093 (X-7, X-5).

### C-054 A batch delivered twice; a crash mid-batch and a replay (D-7)
```
setup   w = TwoSites; 30 writes at A including revisions, messages and audit events
twice   pull B<-A {BatchSize=10, DeliverTwice=true}
assert  the second deliveries are Replayed and MovedClock false; S(B) equals S(B) in a fresh
        world pulled once
crash   pull B<-A {BatchSize=10, StopAfterApplying=5} -> PullerStopped; StartInstance(B);
        pull B<-A
assert  L(B) holds each change once; S(B) as above; R(B).Cursors[A] at A's head
```

### C-056 An unknown operation, buffered and applied after the upgrade (D-9)
```
setup   w = TwoSites; SetBuild(B, Unknown(Attachment.Create))
act     x = AddAttachment(A, p); 5 more writes at A; pull B<-A
assert  got(x) Buffered UnknownOperation, MovedClock true (it passed the skew check);
        Received cursor past x; the later writes applied; clock * Elapse(25 h):
        Rep(B) BufferedUnknown, no LostHistory
act     SetBuild(B, SiteBuild.Current); pull B<-A
assert  FromBufferOf(x) Applied; R(B).Buffer empty
```

### C-057 A dependency that never arrives, reported after the bound (D-10)
```
setup   w = TwoSites; x = UpdatePage(A, p); settle
act     DeliverForged(B, x.ch[0], ExtraDependency(Page:never)) -> Buffered MissingDependencies
        clock * Elapse(23 h)       -> Rep(B) no LostHistory
        clock * Elapse(2 h)        -> Rep(B) LostHistory, Subjects {Page:never}
jump    in a fresh world, after the forgery: clock B JumpWallClock(+2 d) -> no LostHistory; the
        bound is measured in running time (N7)
```
A forgery stands in for real lost history, which needs a stream that is lost for good.

### C-058 A second write to a revision, a message or an audit event is rejected (R-5)
```
setup   w = TwoSites; r1 = AddRevision(A, p, r0); m = AddMessage(A, c, User, "q");
        e = WriteAuditEvent(A, Activity, "viewed"){Target=p}; settle
act     for each x of r1, m, e: DeliverForged(B, x.ch[0], SecondWrite)
assert  Rejected(SecondWrite); Rep(B) ChangeRejected naming the change; S(B).R row unchanged
fault   DeliverForged(B, x.ch[0], OtherCoordinates) -> Rejected(Fault) (D-7 case 3)
reused  DeliverForged(B, x.ch[0], ReusedCoordinates) -> Rejected(CoordinatesReused): B's log
        holds the original (Q1)
```

### C-059 Schema check: no count and no fact about one site on a replicated row (R-6, R-7)
```
m = Model()
assert  no column of a replicated table has Role Undeclared, Count or SiteFact; blob presence, a
        site's default profiles and what it indexed are columns of site-local tables only
```
Later: run again at every phase as the model grows.

### C-060 Schema check: every relation has a removed value; three removals only (R-3, K-3)
```
m = Model()
assert  every replicated table with a Relation has a RemovalColumn and a RemovedValue; no column
        is Undeclared; every RowRemovalDescription has Kind Purge, ActivityAuditRetention or
        DerivedRows
run     after a fuzzer run with purges, chunk collection and reconciler passes, at every site:
        every entry of Removals(x) has Cause Purge, ActivityAuditRetention or DerivedRows
```
Later: run again at every phase.

### C-061 A stream stamped far in the future, accepted by override (T-7, K-2)
```
setup   w = TwoSites; p; settle; skew A +30 d; writes at A; pull B<-A    // deferred
act     AcceptSkew(B, origin A); pull B<-A
assert  Rep(B).Lag[A's stream] == 0 (never negative: B's wall clock is behind the CreatedAt at
        the watermark); Rep(B) HlcAheadOfWallClock names A's stream
act     d = Delete(A, p); settle; daily: clock * Elapse(1 d); settle; job B Retention
assert  no purge by B before 90 d have passed on B's wall clock since the latest of
        (d's CreatedAt, B's stored time, d.hlc physical), about 30 d after it stored d: the
        removal is delayed, never hastened
```
A purges at day 90 by its own consistent clock, which hastens nothing; the job is run at B only.

### C-062 The same generation derived at both sites with identical output (G-1, D-7)
```
setup   w = TwoSites; p, r (origin A); cut A|B
act     gB = PublishGeneration(B, r, 1, 1, cfg, ["X"]); gA = PublishGeneration(A, r, 1, 1, cfg,
        ["X"]); heal; settle
assert  one row at both: OutputHash hash("X"), PublishedBySiteId A, Origin gA's coordinates;
        disp(B, gA) Applied (the winner: publisher and coordinates change, nothing else);
        disp(A, gB) Superseded (the loser: nothing changes)
```

### C-063 Origin cuts over, retires a space or is restored; the peer embeds locally (G-7)
```
setup   w = TwoSites; SetEmbeddingRole(A and B, s, prof, Active); p, r (origin A), embedded at A;
        bk taken before A served s; settle
act     one of: SetEmbeddingRole(A, s, prof, Retired) | a cut-over at A to s2 |
        A#2 = Restore(bk){Rejoin}; settle; clock * Elapse(1 h + 1 min);
        hs B<-(A's open instance: A, or A#2 after the restore); job B EmbeddingReconciler
assert  S().R.SiteRows[A].ServedEmbeddingSpaces excludes s at both; (r, s) in
        D(B).DueForLocalEmbedding, unless B already holds vectors for r in s
```
Later (2): the reconciler's real job and the backlog figures.

### C-064 A page purged: everything gone, payloads stubs, seed clean (X-5, T-1)
```
setup   w = TwoSites; SetEmbeddingRole(A and B, s, prof, Active); p, r0; r1 = AddRevision(A, p,
        r0, "M1"); a = AddAttachment(A, p, "f", "M1"); g = PublishGeneration(A, r1, ...);
        PublishEmbeddings(A, g, s); c = CreateConversation(A, Documents);
        m = AddMessage(A, c, Assistant, "a"){Citations=[(r1, p, g, 0, "M1")]}
        Delete(A, p); settle; clock * Elapse(91 d); settle
act     job A Retention -> PurgesIssued [p]; settle
assert  at both: no Page, Revision or Attachment of p, no Generation of its sources; D(): no
        chunk or vector of them; m kept, not redacted (retention is not an expunge), its
        citation's QuotedText ""; m's change Form QuotedTextBlanked; every change with p in its
        scope Form Stub; sequences gap-free per stream; txt(*, "M1") empty
act     sd = ExportSeed(B); FindText(SeedExport(sd), "M1") empty
```
Later (1B): the seed export file and blob transfer.

### C-065 An expunge redacts the messages that drew on the source at both sites (X-7)
```
setup   w = TwoSites; p, r; c = CreateConversation(A, Documents);
        m = AddMessage(A, c, Assistant, "M2"){PromptSources=[(r, p)]}; settle
act     Expunge(A, Of(p)); settle
assert  S().R.Messages[m].IsRedacted, Content null, at both; m's change Form Redacted at both;
        txt(*, "M2") empty
```
Later (1B): the release of the seed-export pin, which phase 0 cannot observe.

### C-066 The same system role granted at both sites, then revoked once (R-3, N-2)
```
setup   w = TwoSites; u; cut A|B
act     SetMember(A, RoleAssignment(u, SystemAdministrator, false)); the same at B; heal; settle
assert  one Relations row at both, same identifier, Origin the coordinates of the lowest site
        id's creation (N-3)
act     SetMember(A, RoleAssignment(u, SystemAdministrator, true)); settle -> IsRevoked at both
```

### C-067 An allow-list entry removed at one site while another is added (R-8, R-3)
```
setup   w = TwoSites; P; SetPolicy(A, ProjectModelPolicy(P){IsRestricted=true});
        SetMember(A, ProjectModelPolicyEntry(P, prof1, true)); settle; cut A|B
act     SetMember(A, ProjectModelPolicyEntry(P, prof1, false));
        SetMember(B, ProjectModelPolicyEntry(P, prof2, true)); heal; settle
assert  prof1 IsAllowed false, prof2 true, at both
again   the same with ModelProfileAccessEntry(prof, u1, false) at A and (prof, u2, true) at B
```

### C-068 Schema check: no granting list register; relation rows have derived ids (R-8, N-2)
```
m = Model()
assert  no column is Undeclared; no column with Role ListRegister and Grants; every table with
        a Relation has Identity Derived; Conversation.ProjectScope is a ListRegister without Grants
```
Later: run again at every phase.

### C-069 A restored site receives a revision's purge before it and its child (X-6, D-3, P-4)
```
setup   w = TwoSites; p, r0; bk = TakeBackup(A); r1 = AddRevision(A, p, r0);
        r2 = AddRevision(A, p, r1); settle; x = Expunge(B, Of(r1)); settle
        // B's own purge stubbed its copy of r1's change
act     A#2 = Restore(bk){Rejoin, stop}; pull A#2<-B InOrder([x.ch[0], r2.ch[0]])
assert  x Applied (it creates r1's stub); r1's change arrives as a stub: NoOpStub; r2 Applied
        (r1 is satisfied by the purge set); S(A#2).P.Content[p] == S(B).P.Content[p]
act     complete A#2                  // the expunge's audit event and the rest are pulled first
```

### C-070 Reboot a hundred days fast, time accepted (K-2, T-5)
```
setup   w = TwoSites; Delete(A, p); settle; clock * Elapse(1 d)
act     skew A +100 d; UpdatePage(A, q).ok; job A Retention; job A ChangeLogPruning
assert  nothing purged, nothing pruned
act     daily: clock * Elapse(1 d); settle; job A Retention
assert  p purged by A only once 90 d of A's running time have passed since it stored the delete
```
B defers A's later changes for skew meanwhile, which X-3 at A does not read. Later (1B): the
platform clocks.

### C-071 A clock gaining fifty seconds every few minutes, with frequent traffic (T-8)
```
setup   w = TwoSites
act     20 times: { 60 times: clock * Elapse(3 s); UpdatePage(A, p).ok; settle }
                  clock A JumpWallClock(+50 s); UpdatePage(A, p).ok; settle
assert  no write refused, nothing buffered: each change is at most about 53 s ahead of B's
        last HLC, which traffic every few seconds keeps close behind
        after the first jump (drift 50 s) every exchange shows B's clock agreeing within the
        bound, so A's corroboration readings are re-taken with the drift at 50 s (D2)
        at the second jump (drift 100 s): Rep(B) HlcAheadOfWallClock active with its figure; B's
        clock no longer agrees with A's, so A is corroborated no more; Rep(A) not yet parted
        at the third jump: Rep(A) WallClockParted active, its parting since the readings at
        50 s now 100 s, past the bound
```

### C-072 Collected generation, revision current again, re-derivation differs (G-8, G-3)
```
setup   w = TwoSites; p, r1 (origin A); g1 = PublishGeneration(A, r1, 1, 1, cfg, ["X"]);
        r2 = AddRevision(A, p, r1); g2; settle; clock * Elapse(91 d);
        job A ChunkCollection; job B ChunkCollection          // g1's chunks gone at both
act     Expunge(A, Of(r2)); settle                             // r1 current again
        PublishGeneration(A, r1, 1, 1, cfg, ["X"]) -> ChunksStored true, no change logged
        PublishGeneration(B, r1, 1, 1, cfg, ["Y"]) -> ChunksStored false, no change logged
        pull B<-A
assert  ChunkSetsObtained has g1; D(B).Generations[g1].ChunksHash == hash("X")
```
Later (3): the chunk request over the real protocol.

### C-073 Source deleted and restored while its origin's set is in flight (D-4, G-7)
```
setup   w = TwoSites; SetEmbeddingRole(A and B, s, prof, Active); p, r (origin A); g; settle;
        e = PublishEmbeddings(A, g, s)
act     Delete(B, p); pull B<-A Through(e.ch[0]) -> got(e) Discarded(4); Restore(B, p)
        clock * Elapse(1 h + 1 min); hs B<-A; job B EmbeddingReconciler
assert  (r, s) in D(B).DueForLocalEmbedding; PublishEmbeddings(B, g, s).ok fills it
```
Later (2): the real backlog figures and embedding job.

### C-074 A tool-chain upgrade keeps the older generation answering (G-6, P-8)
```
setup   w = TwoSites; SetEmbeddingRole(A and B, s, prof, Active); p, r; g1 (extractor 1)
        embedded at both; settle
act     g2 = PublishGeneration(A, r, 2, 1, cfg, ...); settle
assert  LexicallyActiveGeneration of r == g2 at both; D(x).SemanticallyActive[(r, s)] == g1
act     PublishEmbeddings(A, g2, s); settle -> SemanticallyActive == g2 where it is embedded
```
Later (2): vector search itself.

### C-075 Different rule versions; retention purges nothing; a peer below minimum (P-9, X-3)
```
setup   w = TwoSites; p deleted, aged past 90 d, acknowledged; settle
act     SetBuild(B, Rules(2, min 1)); hs A<-B; hs B<-A      // N9: versions are known by exchange
        job A Retention; job B Retention
assert  no purge at either; Rep() ProjectionsMayDiffer at both
act     SetBuild(B, Rules(2, min 2)); pull B<-A
assert  RefusedRuleVersion; Rep(B) PeerBelowMinimumRuleVersion
```
Machinery only: one implementation of P-5 cannot compute deleted at one site and
delete-conflicted at the other. Later (3): the real handshake.

The moment that decision 163 adds, a start on another rule version, and a load onto one:
```
setup   w = TwoSites; SetBuild(A, Rules(v, 1)), SetBuild(B, Rules(u, 1)), (v, u) = (1, 2) and (2, 1)
        p deleted at A, aged past 91 d, acknowledged; settle: A counts B's pull, B's version u heard last
start   SetBuild(A, Rules(u, 1)): PeerOf(B) the same but not IsCurrent; job A Retention: no purge; the same after
        pull B<-A, and after B writes and hs A<-B; pull A<-B; job A Retention: p purged; fresh-ok
back    bk = TakeBackup(A) before the start; PutBack(bk): as at a start
same    both at version 2; SetBuild(A, Rules(2, 2) and a type unknown): PeerOf(B) the same; p purged
refused A at Rules(2, 2); B#2 and B#3 from one backup, B#2 unheard by A; B#3 at 2 answers A; pull B#2<-A at 1 ->
        RefusedRuleVersion, version 1 heard last; SetBuild(A, Rules(1, 1)): as at a start; pull A<-B#3 at 2: no
        purge; B#3 at 1; pull A<-B#3: p purged
load    A and B at v; bk = TakeBackup(A), or a seed from B; both at u; A#2 loaded; pulls both ways; B at v; pull
        B<-A#2; SetBuild(A#2, v): as at a start
        refused, with A at Rules(2, 2) as Restore(bk), bk taken under version 1
no row  the skewed world of C-160: pull A<-B, the row waits; SetBuild(A, Rules(u, 1)): PeerOf(B) the same; AcceptSkew(A, B)
        applies the row: not IsCurrent; hs A<-B: IsCurrent
```
These stand under subjects, `P1A-1/pull-under-another-rule-version` and `P1A-1/loaded-under-another-rule-version`,
with what holds today under `P1A-1/rule-version-of-a-pull-held`, until both sides have the moment; a pending line
for C-075 would skip what the case holds already. Then the first two become tests of C-075.

### C-076 A set before its space row; a set for a space not served (D-4)
```
before  w = TwoSites; p, r (origin A); g; settle; bk = TakeBackup(A);
        s = CreateEmbeddingSpace(A); settle; SetEmbeddingRole(A and B, s, prof, Active);
        e = PublishEmbeddings(B, g, s); settle
        A#2 = Restore(bk){Rejoin, stop}; pull A#2<-B InOrder([e.ch[0], s.ch[0]])
assert  got(e) Buffered MissingDependencies (step 2: no space row); when s's row arrives in the
        same pull, e is judged again: FromBufferOf(e) Discarded(3), A#2 having been restored from
        before it served s
act     complete A#2                  // A's old SetEmbeddingRole changes are pulled first
unserved  s2 served by B only; e2 = PublishEmbeddings(B, g, s2); pull A<-B -> Discarded(3)
```

### C-077 A deregistered peer that keeps running (K-4, I-8)
```
act     ConfigurePeer(A, B, Deregister); pull B<-A
assert  RefusedDeregistered; R(B).ReadOnly DeregisteredByPeer; Rep(B) DeregisteredByPeer;
        UpdatePage(B, p).refused(ReadOnly)
```
Later (3): the refusal over the real protocol.

### C-078 A conversation deleted while a message is sent in it (X-8, X-2)
```
setup   w = TwoSites; u; c = CreateConversation(A as u, Documents); AddMessage(A as u, c, User,
        "M2a"); settle; cut A|B
act     DeleteConversation(A as u, c); m = AddMessage(B as u, c, User, "M2"); heal; settle
assert  no Conversation or Message of c at both; PurgeSet[c] Reason OwnerDelete, ActorId null;
        at A m arrived after the purge: NoOpPurged; at B the purge arrived after m; m's row
        Form Stub at both; an activity audit event ConversationDeleted at both;
        txt(*, "M2") and txt(*, "M2a") empty
```
The two sites give the two delivery orders.

### C-079 A restored site receives a conversation's purge before its creation (X-8, X-1, D-2)
```
setup   w = TwoSites; u; bk = TakeBackup(A); c = CreateConversation(A as u, Documents);
        m1 = AddMessage(A as u, c, User, "q"); settle; x = DeleteConversation(B as u, c); settle
act     A#2 = Restore(bk){Rejoin, stop}; pull A#2<-B InOrder([x.ch[0], m1.ch[0]])
assert  x Applied; c's creation and m1 delivered as stubs: NoOpStub; no row of c is ever stored
        at A#2; their rows Form Stub
act     complete A#2
```

### C-080 A conversation purged, with a buffered change for it (X-8, X-5)
```
setup   w = TwoSites; u; c = CreateConversation(A as u, Documents); AddMessage(A as u, c, User,
        "M3"); settle; SetBuild(B, Unknown(Message.Create)); x = AddMessage(A as u, c, User,
        "M3x"); pull B<-A                          // got(x) Buffered UnknownOperation
act     DeleteConversation(A as u, c); pull B<-A
assert  x left the buffer as a stub (NoOpPurged, Form Stub); no row of c, its messages or
        citations at both; their changes Form Stub; sequences gap-free; txt(*, "M3") empty;
        FindText(SeedExport(ExportSeed(B)), "M3") empty
```
Later (2): the conversation layer of the portal.

### C-081 A request to purge every conversation of a principal (X-8, X-4, X-7)
```
setup   w = TwoSites; u; c1 = CreateConversation(A as u, Documents); c2 likewise; settle;
        cut A|B; c3 = CreateConversation(B as u, Documents); clock * Elapse(1 s)
act     o = Expunge(A, ConversationsOf(u)); o.Value.Purged == [c1, c2]; the request is the audit
        event o logged last (ConversationsOfExpunged), after its purges; req = that event
        clock * Elapse(1 s); c4 = CreateConversation(B as u, Documents); heal; settle
assert  c1, c2 in the purge set, Expunged, at both; c3 and c4 kept at both; req at both, with HLC
        o.ch[last].Hlc; Rep(A) and Rep(B).ConversationsFlaggedForFurtherRequest == {(c3, req)}:
        c3's CreatedHlc is below req's HLC, c4's above
act     o2 = Expunge(A, ConversationsOf(u2)) for another principal; req2 its request
        DismissConversationFlag(A, c3, req2).refused(Invalid): c3 is not flagged for req2;
        (c3, req) still flagged at both
        DismissConversationFlag(A, c3, req).ok; settle -> no flag at either site (D5)
```

### C-082 A purge applied while an answer is generated; a question from an old view (X-8, X-2)
```
setup   w = TwoSites; u; c = CreateConversation(A as u, Documents); q = AddMessage(A as u, c,
        User, "q"); settle
act     x = DeleteConversation(B as u, c); pull A<-B
        AddMessage(A as u, c, Assistant, "M4"){InReplyTo=q}.refused(Purged)   // a late answer
        AddMessage(A as u, c, User, "M4q").refused(Purged)                    // an old view
race    Race(prepare: a fresh c at both and x at B, AddMessage(A, c, Assistant, "M4"),
        pull A<-B Through(x.ch[0])) x100
verify  nothing of c at either site after settle; txt(*, "M4") empty
```
Honest only with real concurrency (P0-19). Later (2): cancelling the generation in flight.

### C-083 An answer after its conversation's purge, its question's row absent (X-2, D-1, D-10)
```
setup   w = TwoSites; u; c = CreateConversation(A as u, Documents); settle; cut A|B
        DeleteConversation(B as u, c)
        q = AddMessage(A as u, c, User, "q"); a = AddMessage(A as u, c, Assistant, "a")
        {InReplyTo=q}
act     heal; pull B<-A
assert  got(q) and got(a) NoOpPurged at once, MovedClock false; neither Buffered, though q's row
        does not exist at B; clock * Elapse(25 h): Rep(B) no LostHistory
```

### C-084 A restored site meets a stub before the purge that caused it (X-2, X-1)
```
setup   w = TwoSites; p, r0 at A; bk = TakeBackup(A); r1 = AddRevision(A, p, r0); settle
        x = Expunge(B, Of(p)); settle               // B's purge stubbed its copy of r1's change
act     A#2 = Restore(bk){Rejoin, stop}             // A#2 holds p and r0 from the backup
        pull A#2<-B InOrder([r1.ch[0], x.ch[0]]); complete A#2
assert  got(r1) NoOpStub, MovedClock false; then x Applied and p gone at A#2; S(A#2) == S(B)
```

### C-085 A purge replayed from the peer's copy of the site's own retired stream (X-2, X-5, X-1)
```
setup   w = TwoSites; p, r0 at A; bk = TakeBackup(A); x = Expunge(A, Of(p)); settle
        // B applied x and stubbed its copies of p's other changes
act     A#2 = Restore(bk){Rejoin}; settle            // A#2 held p from the backup
assert  L(B): x's row Form Whole, p's other changes Form Stub; disp(A#2, x) Applied; p gone and
        in the purge set at A#2
```

### C-087 A generation and an embedding set for a page purged meanwhile (X-9, X-2, D-4)
```
setup   w = TwoSites; SetEmbeddingRole(A and B, s, prof, Active); p, r (origin A); settle;
        cut A|B
act     Expunge(B, Of(p)); g = PublishGeneration(A, r, ...); e = PublishEmbeddings(A, g, s);
        heal; pull B<-A
assert  got(g) and got(e) NoOpPurged at once, MovedClock false; neither Buffered; L(B) both
        Form Stub with BlobHashes empty
```
Phase 0 asserts rows. Later (phase 2, when the vector blob exists): that the collector does not keep it.

### C-088 A revision buffered for a missing parent when its page is purged (X-5, D-5)
```
setup   w = TwoSites; p, r0 at A; settle; bk = TakeBackup(B); r1 = AddRevision(B, p, r0); settle
        r2 = AddRevision(A, p, r1); settle
act     B#2 = Restore(bk){Rejoin, stop}; pull B#2<-A Through(r2.ch[0])
assert  got(r2) Buffered MissingDependencies; R(B#2).Buffer entry of r2: MissingDependencies {r1}:
        r1 is in B's old stream, not yet pulled
act     x = Expunge(A, Of(p)); pull B#2<-A Through(x.ch[0])
assert  x Applied; r2 left the buffer as a stub (FromBufferOf(r2) NoOpPurged, Form Stub);
        R(B#2).Buffer empty;
        R(B#2).Cursors[A].Applied == x.ch[0].Sequence
act     complete B#2                  // pulls B's old stream, r1 now a no-op, and the rest
```

### C-089 An audit event and a label assignment after the purge (X-9)
```
setup   w = TwoSites; p; l = CreateLabel(A, "x"); settle; cut A|B
act     Expunge(A, Of(p)); e = WriteAuditEvent(B, Activity, "viewed"){Target=p};
        y = SetMember(B, LabelAssignment(l, p, true)); heal; settle
assert  e in AuditEvents at both, Target p; disp(A, y) NoOpPurged; no Relations row for (l, p)
        at either site
```

### C-090 Schema check: every change type has a purge scope; every stub is marked (X-9, X-2)
```
m = Model()
assert  every change type the product writes has a ChangeTypeDescription with a ScopeRow; the
        Change table has a StubFlag column; no column Undeclared; and in any run, every L(x) row
        of Form Stub has Envelope.IsStub
```
Later: run again at every phase.

### C-091 Retention at one site, an expunge at the other (X-1, X-7)
```
setup   w = TwoSites; p, r; c = CreateConversation(A, Documents); m = AddMessage(A, c, Assistant,
        "a"){PromptSources=[(r, p)]}; Delete(A, p); settle; clock * Elapse(91 d); settle
act     job A Retention -> PurgesIssued [p]; cut A|B; Expunge(B, Of(p)); heal; settle
assert  S().R.PurgeSet[p] equal at both: PurgedHlc the lower of the two, with its reason and
        actor, Expunge holding B's details; m redacted at both
```
Later (1A): the same blobs condemned.

### C-092 An owner's delete at one site, an administrator's expunge at the other (X-1, X-8)
```
setup   w = TwoSites; u; c = CreateConversation(A as u, Documents); settle; cut A|B
act     DeleteConversation(A as u, c); clock * Elapse(1 s); Expunge(B, Of(c)); heal; settle
        and the reverse order
assert  S().R.PurgeSet[c] equal at both: Expunged, PurgedHlc the lower, Reason that purge's
        (OwnerDelete with no actor, or Expunge with the administrator)
```

### C-093 A message that drew on an expunged source arrives after the expunge (X-7, X-5)
```
setup   w = TwoSites; p, r; g; c = CreateConversation(A, Documents); bk = TakeBackup(A); settle;
        cut A|B
act     x = Expunge(A, Of(p)); m = AddMessage(B, c, Assistant, "a"){Citations=[(r, p, g, 0,
        "Q2")]}; heal; settle                     // r is a prompt source of m (N-M5)
assert  at both: Messages[m].IsRedacted, its citation's QuotedText ""; m's change Form Redacted;
        txt(*, "Q2") empty
restored  A#2 = Restore(bk){Rejoin, stop}; pull A#2<-B InOrder([x.ch[0], m.ch[0]]);
          complete A#2 -> the same at A#2
```

### C-094 An editor saving into a purged page; an embedding job for a purged source (X-2)
```
setup   w = TwoSites; SetEmbeddingRole(A, s, prof, Active); p, r; g; Expunge(A, Of(p))
act     AddRevision(A, p, r, "x").refused(Purged); PublishEmbeddings(A, g, s).refused(Purged)
assert  Purged though p's rows are gone (H3); L(A) gains nothing; no exception
```
Later (2): that the job is recorded as finished and not retried.

### C-095 A local writer raced against applying a purge (X-2)
```
Race(prepare: a fresh p, r at both; cut A|B; x = Expunge(B, Of(p)); heal,
     First = AddRevision(A, p, r, "M5"), Second = pull A<-B Through(x.ch[0])) x100
verify  S(A).R holds no row of p; txt(A, "M5") empty; the write was refused (Purged) or its
        change is Form Stub
```
Honest only with real concurrency (P0-19).

### C-096 A purge with a removal version the receiver does not implement (D-9, D-10, X-8)
```
setup   w = TwoSites; SetBuild(A, Removal(Conversation: 2)); u; c = CreateConversation(A as u,
        Documents); settle
act     x = DeleteConversation(A as u, c); pull B<-A -> got(x) Buffered UnknownOperation
        m = AddMessage(B as u, c, User, "M6").ok; clock * Elapse(25 h)
assert  Rep(B) BufferedUnknown, no LostHistory
act     SetBuild(B, Removal(Conversation: 2)); pull B<-A   // the buffer is judged in an exchange
assert  x applied whole at B (FromBufferOf(x) Applied); after settle: c and m gone at both;
        disp(A, m) NoOpPurged; txt(*, "M6") empty
```

### C-097 Quoted text and redaction are the only changes to a referring row (N-5, X-5)
```
setup   q with RequestedParent p; c with m1 citing r of p, and m2 drawing on r (prompt source)
act     before = S(A).R; purge p by Expunge, and in a fresh world by retention; after = S(A).R
assert  every row of before outside p's purge equals its row in after, except the citations'
        QuotedText ("") and, for the expunge only, IsRedacted and Content of m1 and m2;
        Removals(A) lists only Cause Purge; the purge committed
```

### C-098 A replicated revision applied while an expunge of its page runs (X-2)
```
Race(prepare: a fresh p at both; cut A|B; x = AddRevision(B, p, r, "M7"); heal,
     First = pull A<-B Through(x.ch[0]), Second = Expunge(A, Of(p))) x100
verify  S(A).R holds no row of p; txt(A, "M7") empty, rows and payloads; x's row at A Form Stub
```
Honest only with real concurrency (P0-19).

### C-099 A page purged at one site, one of its revisions at the other (X-6, X-5, X-1)
```
setup   w = TwoSites; p: r0 -> r1; settle; cut A|B
act     Expunge(A, Of(p)); Expunge(B, Of(r1)); heal; settle
assert  PurgeSet holds p and r1 at both; Revisions holds no stub of r1 at either site
```
The two sites give the two orders.

### C-100 A project expunged (X-4, X-7)
```
setup   w = TwoSites; P with p1, p2; c = CreateConversation(A, Documents);
        m = AddMessage(A, c, Assistant, "a"){PromptSources=[(r of p1, p1)]}; settle; cut A|B
act     Move(B, p2, P2); o = Expunge(A, Of(P)); heal; settle
assert  o.Value.Purged holds p1 and p2, in some order, and then P, last; p1, p2 and P in the
        purge set and Expunged at both (p2 though B moved it out); m redacted at both
```

### C-101 A change waiting for an entity whose purge is buffered as unknown (D-9, D-10)
```
setup   w = TwoSites; SetBuild(A, Removal(PageRevision: 2)); p, r0; settle; cut A|B
        r1 = AddRevision(A, p, r0); x = Expunge(A, Of(r1)); r2 = AddRevision(A, p, r1); heal
act     pull B<-A
assert  got(r1) NoOpStub (A's purge stubbed it); got(x) Buffered UnknownOperation; got(r2)
        Buffered MissingDependencies; R(B).Buffer entry of r2: MissingDependencies {r1};
        clock * Elapse(25 h): Rep(B) WaitingForUnknownPurge
        naming r2 and x; r1's stub is reported with x, in x's BufferedUnknown alert, and not
        as StubWithoutPurge; no LostHistory
act     SetBuild(B, Removal(PageRevision: 2)); pull B<-A
assert  x Applied (r1's stub created), then r2 Applied; R(B).Buffer empty
```

### C-102 A page orphaned by its project's purge (X-2, X-9, X-4)
```
setup   w = TwoSites; P2 empty; p, r0 in P; u; settle; cut A|B
act     Expunge(A, Of(P2)); Move(B, p, P2); y = SetMember(B, ProjectMembership(P2, u, Editor));
        heal; settle                               // p orphaned at both, as C-042
        UpdatePage(B, p){Title}; r1 = AddRevision(B, p, r0); PublishGeneration(B, r1, ...);
        settle
assert  the edits and the generation applied at both; disp(A, y) NoOpPurged and y's row Form
        Stub at both; S().P.Content[p].IsOrphaned at both
```

### C-103 A cited source purged by retention (X-5)
```
setup   w = TwoSites; p, r; g; c = CreateConversation(A, Documents);
        m = AddMessage(A, c, Assistant, "a"){Citations=[(r, p, g, 0, "Q3")]}; Delete(A, p);
        settle; clock * Elapse(91 d); settle
act     job A Retention; settle
assert  at both: m's citation QuotedText "", m not redacted (retention is not an expunge, though
        r is a prompt source of m); m's change Form QuotedTextBlanked; txt(*, "Q3") empty
```

### C-104 A delete acknowledged, then a partition in which the peer restores (X-3, X-1)
```
setup   w = TwoSites; p; bk = TakeBackup(A) after Delete(A, p); settle; cut A|B
act     Restore(B, p); UpdatePage(B, p); clock * Elapse(91 d); job A Retention -> nothing
        (R(A).Peers[B].IsCurrent false); heal; settle; job A Retention -> nothing (p is live)
isolated  in a fresh world: A#2 = Restore(bk) without Rejoin -> OpenIsolated; clock *
          Elapse(91 d); job A#2 Retention -> nothing (its peer is not current)
```

### C-105 An answer and a replicated message raced against expunge and retention (X-2, X-5, X-7)
```
Race(First = AddMessage(A, c, Assistant, "a"){Citations=[(r, p, g, 0, "Q4")]},
     Second = pull A<-B Through(B's expunge of p)) x100
Race(First = pull A<-B Through(B's message citing p, "Q4"), Second = Expunge(A, Of(p))) x100
and both again with retention: p deleted and aged, Second = job A Retention
verify  txt(A, "Q4") empty; every message citing p is redacted (expunge) or has blank quoted
        text (retention); no change payload holds "Q4"
```
Honest only with real concurrency (P0-19). Later (2): the assistant's own pipeline.

### C-106 Sets left behind by an upgrade or a seed; chunks no site can supply (D-4, G-6, G-8)
```
upgrade   SetEmbeddingRole(A and B, s, prof, Active); p, r (origin A); g1 (extractor 1);
          settle; cut A|B; e1 = PublishEmbeddings(A, g1, s); g2 = PublishGeneration(B, r, 2, 1,
          cfg, ...); PublishEmbeddings(B, g2, s); heal; pull B<-A -> got(e1) Discarded(5)
seed      SetEmbeddingRole(A, s, prof, Active); p, r; g1 and g2 published at A, neither
          embedded; settle; B#2 = seed B from A
                                                     // the seed carries g2's chunks only
          e3 = PublishEmbeddings(A, g1, s); pull B#2<-A -> Discarded(3): B#2 serves no space;
          SetEmbeddingRole(B#2, s, prof, Active); e4 = PublishEmbeddings(A, g1, s);
          pull B#2<-A -> got(e4) Discarded(8)
no chunks SetEmbeddingRole(A and B, s, prof, Active); p, r1 (origin A); g =
          PublishGeneration(A, r1, 1, 1, cfg, ["X"]); settle; e = PublishEmbeddings(B, g, s);
          cut A|B at once                            // A has not received e
          r2 = AddRevision(A, p, r1); r3 = AddRevision(B, p, r1); clock * Elapse(91 d);
          job A ChunkCollection; job B ChunkCollection     // g's chunks gone at both
          Expunge(A, Of(r2)); Expunge(B, Of(r3)); heal; pull A<-B Through(e.ch[0])
assert  got(e) Buffered AwaitingGeneration: at A, r1 is current, g lexically active, its chunks
        not held (step 9)
act     settle; PublishGeneration(A, r1, 1, 1, cfg, ["Z"]) and PublishGeneration(B, r1, 1, 1,
        cfg, ["W"]) -> ChunksStored false at both; settle -> Rep() NoChunksWithRecordedHash
        names r1; g3 = PublishGeneration(A, r1, 2, 1, cfg, ...)      // tool chain raised
assert  disp(A, e) Discarded(8): the local publication of g3 judged it again (not an exchange,
        so not FromBuffer); R(A).Buffer empty; R(A).Cursors[B].Applied == B's head
```

### C-107 Two profiles of one space, one allowed, the allowed one retired (G-5)
```
setup   w = TwoSites; s; prof1, prof2 built-in embedding profiles of s; P restricted, allowing
        prof1 only; p, r in P (origin A); g; SetEmbeddingRole(A, s, prof2, Active);
        SetEmbeddingRole(B, s, prof1, Active); settle
assert  S().P.Sources[r].EmbeddableIn has s; job A EmbeddingReconciler never queues (r, s);
        clock * Elapse(1 h + 1 min); hs B<-A; job B EmbeddingReconciler queues (r, s)
act     UpdateModelProfile(A, prof1){IsRetired=true}; settle
assert  EmbeddableIn lacks s at both; reconcilers remove r's vectors in s and queue nothing
external  CreateEmbeddingSpace(A, External, "https://x", settings of s) has an identifier unlike
          every built-in space; CreateModelProfile(A, External ...) has IdentityVerified false
```
Later (2): that the router never sends the text.

### C-108 A project deleted while a change is buffered, after retiring an incarnation (P-6, I-7)
```
buffered  w = TwoSites; P; p0 in another project P0; SetBuild(B, Unknown(Attachment.Create));
          x = AddAttachment(A, p0); p, r0 = CreatePage(A, P)   // at A, where P is live
          pull B<-A                     // x buffered; p and r0 held above the applied watermark
          d = Delete(B, P); settle
assert  d's record lists in ObservedAbove the coordinates of p's creation (its ProjectIdOrigin)
        and of r0's; HasUnseenContent false at both
retired   bk = TakeBackup(A); writes in P2 at A; A#2 = Restore(bk){Rejoin}; settle;
          cut A#2|B; Delete(A#2, P2)
assert  its record names A's retired incarnation at the sequence it had reached (I-7), so the
        older content is covered
later     CreatePage(B, P2)                           // at B, which has not seen the delete
          heal; settle -> HasUnseenContent true at both
          Delete(A#2, P2) again; settle -> HasUnseenContent false at both
```

### C-109 A seed taken while a change is buffered at the exporter (D-7, R-5)
```
setup   w = TwoSites; SetBuild(A, Unknown(Label.Create)); x = CreateLabel(B, "l"); then at B a
        revision rv, a message m and an audit event e; pull A<-B   // x buffered at A
act     B#2 = SeedSite(ExportSeed(A), Rebuild: B)
        // its cursor for B's old stream starts at A's applied watermark, below x
assert  x Applied at B#2; rv, m and e Replayed (their rows are in the seed, same coordinates);
        R(B#2).Cursors[B's old stream].Applied == its head; Step Open
act     DeliverForged(B#2, rv.ch[0], SecondWrite) -> Rejected(SecondWrite)
        DeliverForged(B#2, rv.ch[0], ReusedCoordinates) -> Rejected(CoordinatesReused): the
        catch-up stored rv's row
        DeliverForged(B#2, rv0.ch[0], ReusedCoordinates), rv0 a revision B wrote before x, at or
        below the seed's cursor -> Replayed: B#2 has no log row to compare it with (Q1)
```
Later (1B): the seed command.

### C-110 A local creation or move raced against an expunge of the project (X-2, X-4)
```
Race(First = CreatePage(A, P), Second = Expunge(A, Of(P))) x100
Race(First = Move(A, q, P), Second = Expunge(A, Of(P))) x100
verify  the write was refused (Purged), or its page is among the expunge's Purged;
        Rep(A).Orphaned empty
```
Honest on SQLite and PostgreSQL: its interleaving is at transaction boundaries.

### C-111 A backup at sequence 100 restored while the peer holds later changes (I-9, I-1)
```
setup   w = TwoSites; A writes to sequence 100; bk = TakeBackup(A); A writes 101..120; settle
act     A#2 = Restore(bk){Rejoin}; SetCredential(A#2, admin){Password="p2"}.ok; settle
assert  A#2's adoption logged Site.Update and IncarnationAdopted in its new incarnation;
        L(A#2) holds no change written by A#2 in the old incarnation above 100; the password
        change is in the new incarnation; no coordinates name two change identifiers across
        L(A#2) and L(B); S(A#2) == S(B)
```
Phase 0 asserts rows. Later (1A): the credential reset's audit event and the break-glass wait.

### C-112 The same generation published at both sites, identical and differing (D-7, G-3, N-3, N-1)
```
setup   w = TwoSites; SetEmbeddingRole(A and B, s, prof, Active); p, r (origin A); settle
peer first  gB = PublishGeneration(B, r, 1, 1, cfg, ["Y"]); pull A<-B   // A holds B's row
            gA = PublishGeneration(A, r, 1, 1, cfg, ["X"])               // the origin (R2)
            pull B<-A
assert  gA logged a publication, not a re-derivation; got(gA) at B Applied (D-7 case 2, the
        winner), not Rejected; at both OutputHash hash("X"), PublishedBySiteId A, Origin gA's
        coordinates
identical   the same with ["X"] at both: the row's content does not change, its publisher and
            coordinates become A's at both
partition   as C-034's partition variant: disp(A, gB) Superseded, disp(B, gA) Applied
seed        gB = PublishGeneration(B, r, 1, 1, cfg, ["Y"]); settle; sd = ExportSeed(A)
            // A holds B's row; the seed carries it with no log
            gA = PublishGeneration(A, r, 1, 1, cfg, ["X"]); B#2 = SeedSite(sd, Rebuild: B)
assert  disp(B#2, gA) Applied, not Rejected (the seed did not stop, so the outcome is read from
        the log); at both OutputHash hash("X"), PublishedBySiteId A, Origin gA's coordinates
rows    in a fresh world: c = CreateConversation(A, General); m = AddMessage(A, c, User, "Q");
        p, r at A; cfg, s, prof at A; settle; SetEmbeddingRole(A and B, s, prof, Active);
        g = PublishGeneration(A, r, 1, 1, cfg, ["first", "second"]); settle;
        e = PublishEmbeddings(A, g, s); settle
assert  at A and B: the Origin of c, m, cfg, s and g is the coordinates of the change that created
        it, and every vector of e has e's (N-3); c's and m's identifiers are UUID v7 (N-1)
```

### C-115 A stale instance expunges before it learns it is retired (I-8, I-3, X-1)
```
setup   w = TwoSites; p, r0 at A, content "M8"; settle; bk = TakeBackup(A)
act     A#2 = Restore(bk){Rejoin, ReplaceInstance=false}   // A keeps running, stale
        cut A|B; pull B<-A#2                                // B learns A's retirement
        x = Expunge(A, Of(p)).ok      // the stale instance, unaware, purges and stubs its copies
        heal A|B; pull B<-A
assert  ResponderFenced: A raised its fence to what it wrote (x's sequence) and went read-only;
        R(A).ReadOnly IncarnationRetired, Rep(A) SelfFenced; got(x) Applied at B; the fence of
        A's old incarnation at B == x.ch[last].Coordinates.Sequence
act     pull A#2<-B                   // B serves A's old stream to A#2 (I-7)
assert  p in the purge set and no row of p at B and at A#2; txt(B, "M8") and txt(A#2, "M8")
        empty; S(A#2) == S(B)
```

### C-116 A purge lost after its stubs were served (X-2, D-10)
```
setup   w = TwoSites; settle; p, r0 = CreatePage(A, P, "M9")   // B has not pulled them
act     x = Expunge(A, Of(p))         // A's purge stubs its copies of p.ch[0] and p.ch[1]
        pull B<-A Batch(A's stream, 2)                // the two stubs, not the purge
assert  got(p.ch[0]) and got(p.ch[1]) NoOpStub; p not in B's purge set
act     StopInstance(A)               // for good: the purge is never served
        clock B Elapse(23 h) -> Rep(B) no StubWithoutPurge
        clock B Elapse(2 h)  -> Rep(B) StubWithoutPurge active, Changes {p.ch[0], p.ch[1]},
                                Subjects {p, r0}: the entities of the stubs' purge scopes ({p}
                                for the page's creation, {r0, p} for its first revision)
jump    in a fresh world, after the stubs: clock B JumpWallClock(+2 d) -> no StubWithoutPurge;
        the bound is measured in running time
```
`fresh-ok` does not apply: A is stopped for good. The remedy (an expunge at B, or a reseed) is the
administrator's; the case asserts the report.

### C-117 A write racing the moment a stale instance fences itself (I-8, T-1)
```
Race(prepare (each repetition): S = A's current instance; bk = TakeBackup(S);
        N = Restore(bk){Rejoin, ReplaceInstance=false}; pull B<-N    // S is now stale, and B
                                                                    // holds its incarnation retired
     First = UpdatePage(S, p){Title}                // the stale instance writes
     Second = pull B<-S) x100                       // the exchange in which S fences itself
verify  the second reported ResponderFenced; the write committed or was refused (ReadOnly,
        IncarnationRetired); no change of S's incarnation in L(S) has a sequence above the
        fence R(B) holds for it, which is the fence S reported; after one more pull B<-S every
        change of that incarnation in L(S) is in L(B): none above the fence, none unserved
```
Honest only with real concurrency (P0-19): on SQLite the write and the fencing are serialised
whole, so only their two orders are exercised.

### C-118 One transaction, one HLC, at origin and peer; a receiver stamps above it (T-2, T-3, D-7)
```
setup   w = TwoSites; settle; P2 = CreateProject(A); user = CreatePrincipal(A, LocalUser)
one     P = CreateProject(A); p, r0 = CreatePage(A, P); p2, _ = CreatePage(A, P);
        u = UpdatePage(A, p){Title, Position}; mv = Move(A, p2, P2){WithDescendants=false};
        s = SetMember(A, (P2, user, Editor)); settle
assert  every .ch[i].Hlc == its write's .hlc, and the change's Envelope.Hlc in L(A) and L(B) too;
        at A and B every register and field each wrote holds its .hlc: P's RequestedKey, Name,
        Visibility; r0's row, p's ProjectId and RequestedParent; p's Title and Position == u.hlc;
        p2's ProjectId == (P2, mv.hlc); the relation's Role and s's audit event == s.hlc
moved   SetBuild(B, Unknown(Attachment.Create)); skew A +30 s; a = UpdatePage(A, p){Title};
        x = AddAttachment(A, p); pull B<-A
assert  got(a) Applied and got(x) Buffered UnknownOperation, both MovedClock true;
        R(B).LastHlc >= x.hlc; y = UpdatePage(B, p){Position}: y.hlc > x.hlc
lost    cut A|B; a = UpdatePage(A, p){Title="older"}; clock * Elapse(1 s);
        UpdatePage(B, p){Title="newer"}; heal A|B; pull B<-A -> got(a) Superseded, MovedClock true
kept    skew A +30 s; a = UpdatePage(A, p){Title}; v = AddRevision(A, p, r0); pull B<-A
assert  at B Title == (.., a.hlc), v's row's Hlc == v.hlc, the stored change's Envelope.Hlc ==
        a.ch[0].Hlc; b = UpdatePage(B, p){Position}; settle -> at both Title still (.., a.hlc),
        Position (.., b.hlc)
```
Each variant in a fresh world. Group P0-9, so convergence is asserted on registers. That a change
deferred for skew does not move the clock is shown on C-002.

### C-119 A rebooted time corroborated by an exchange, as puller or responder (T-5)
```
pulled  w = TwoSites; settle; cut A|B; clock A Reboot(2 h, false); clock B Elapse(2 h)
        CreateProject(A).refused(ReadOnly, ClockUncorroborated); Rep(A) ClockUncorroborated;
        L(A) and R(A).LastHlc unchanged
        heal A|B; hs A<-B -> Completed
assert  R(A).Clocks.LastCorroboratedWallClock == R(A).Clocks.WallClock and
        LastCorroboratedSinceBoot == SinceBootIncludingSuspend; CreateProject(A).ok
answered  the same with B rebooted: hs A<-B corroborates B, the responder; CreateProject(B).ok
apart   cut A|B; clock A Reboot(2 h, false)       // B's clock stands still: 2 h behind A's
        heal A|B; hs A<-B -> CreateProject(A).refused(ReadOnly, ClockUncorroborated)
        clock B Elapse(2 h - 60 s); hs A<-B       // exactly the bound behind: agreement
assert  A corroborated now; CreateProject(A).ok
no peer w = TwoSites { RegisterPeers = false }; clock A Reboot(2 h, false); CreateProject(A).ok;
        S(A).R.AuditEvents has one with Action ClockAcceptedWithoutPeer and Site A
```
Each variant in a fresh world. Group P0-9, the first with an exchange. Corroboration by the
operating system's flag is on C-005.

### C-120 Lag: zero when caught up, else from the creation time at the watermark (T-7, D-5)
```
setup   w = TwoSites; p at A; settle; except in caught, SetBuild(B, Unknown(Attachment.Create)),
        so that h, buffered as unknown, holds the applied watermark back (D-5)
caught  x = UpdatePage(A, p); clock * Elapse(10 min); pull B<-A -> got(x) Applied;
        Rep(B).Lag[A's stream] == 0
behind  l = UpdatePage(A, p); clock * Elapse(5 min); h = AddAttachment(A, p); UpdatePage(A, p);
        clock * Elapse(10 min); pull B<-A -> got(h) Buffered UnknownOperation
assert  R(B).Cursors[A's stream].Applied == l's sequence; Rep(B).Lag[A's stream] ==
        R(B).Clocks.WallClock - CreatedAt of l == 15 min
hlc     skew B +30 s; z = UpdatePage(B, p); pull A<-B; y = UpdatePage(A, p) // y.hlc > z.hlc
        h = AddAttachment(A, p); clock * Elapse(10 min); pull B<-A
assert  y's CreatedAt is A's wall clock at the write; Lag == 10 min 30 s, from that CreatedAt
        (read from y.hlc's physical time it would be 10 min)
ahead   skew A +30 s; x = UpdatePage(A, p); h = AddAttachment(A, p); pull B<-A
assert  x at the applied watermark, its CreatedAt ahead of B's wall clock: Lag == 0, never negative
```
Each variant in a fresh world. Group P0-9. A stream of which nothing is applied has no entry in
`Lag`.

### C-121 Rows record the coordinates of the change that created them (N-1, N-3)
```
setup   w = TwoSites; settle
act     at A: P = CreateProject; p, r0 = CreatePage(P); d, v0 = CreateDocument(P);
        at = AddAttachment(p); l = CreateLabel; u = CreatePrincipal(LocalUser);
        m = SetMember((P, u, Viewer)); e = WriteAuditEvent(Activity){Target=p}; settle
assert  at A and B: each row's Origin is the coordinates of the change that created it (.ch[0];
        .ch[1] for r0 and v0), and p's and d's ProjectIdOrigin is their .ch[0]; the identifiers of
        P, p, r0, d, v0, at, u and e are UUID v7 (N-1)
later   at B: UpdateProject(P), UpdatePage(p), UpdateDocument(d), UpdatePrincipal(u),
        SetMember((P, u, Editor)); settle -> every Origin as before
moves   in a fresh world, P, p, d, P2, P3 at A; settle; cut A|B;
        Move(p, P3){WithDescendants=false} and Move(d, P3) at one site;
        clock * Elapse(1 s); Move(p, P2) and Move(d, P2) at the other; heal A|B; settle
assert  at both ProjectId == (P2, the later move's hlc), ProjectIdOrigin == the later move's
        coordinates; again with the sites the other way round
```
Group P0-9; convergence is asserted on registers. A subtree move is on C-030.

### C-122 A seeded site applies a change whose dependencies arrived as rows (N-4, D-2)
```
setup   w = TwoSites; P; p, r0 = CreatePage(A, P); settle
act     B#2 = seed B from A          // Open; L(B#2) holds neither p.ch[0] nor p.ch[1]
        v = AddRevision(A, p, r0); c = CreatePage(A, P){RequestedParent=p}; pull B#2<-A
assert  got(v) Applied and got(c.ch[0]) Applied, their dependencies being rows of the seed;
        R(B#2).Buffer empty; settle -> S(A).R == S(B#2).R
```
Group P0-11, the first with a seed.

### C-123 The change log pruned at both sites changes nothing (N-4, K-1)
```
setup   w = TwoSites; P; p, r0 = CreatePage(A, P); settle; clock * Elapse(91 d); settle
act     sA = S(A); sB = S(B); job A ChangeLogPruning; job B ChangeLogPruning
assert  A's ChangesPruned has p.ch[0], and L(A) no longer holds it; S(A) == sA, S(B) == sB;
        S(x).P == P'(x) at both
act     v = AddRevision(A, p, r0); pull B<-A -> got(v) Applied
```
Group P0-16, the first that prunes.

### C-124 Principal, configuration and space created at both sites are one row (N-2, D-7)
```
ids     CreateChunkingConfiguration(A, s1), (A, s2); CreateEmbeddingSpace(A, sp1), (A, sp2):
        each identifier a version-8 UUID, distinct where the inputs differ
setup   w = TwoSites with SiteSpec.Id set so that L is the lower, L in {A, B}; settle; cut A|B
act     at one site, then 1 s later at the other, both orders: CreatePrincipal(DirectoryUser("ad",
        "corp", "g1", "User at X")), CreateChunkingConfiguration(s1), CreateEmbeddingSpace(sp1);
        heal A|B; settle
assert  both sites' creations returned equal identifiers; one row each at both (counts + 1);
        each row's Origin is the coordinates of L's creation; the principal's DisplayName is the
        later write (a register merges as a register); the space's ProbeSiteId == L and its
        ProbeVectors are those L computed
```
Group P0-15, the first with an embedding space. The case was the second clause of C-052.

### C-125 A seed adopted beyond the skew bound: exporter's clock, flag, or refused (T-5)
```
setup   w = TwoSites; settle; sd = ExportSeed(A); clock * Elapse(2 h)  // the seed's HLC is 2 h old
        // the flag is off in B's site spec: a new instance takes its flag from the spec, not from
        // the machine it replaces
agree   B#2 = SeedSite(sd, Rebuild: B) -> Open         // A's clock in the incarnation answer agrees
assert  R(B#2).Clocks.LastCorroboratedWallClock is the wall clock at the adoption; R(B#2).Peers
        has A, enabled (K-4); CreateProject(B#2).ok
flag    the same with cut A|B before the load and clock B SetOperatingSystemSynchronised(true):
        B#2 Open (not OpenDegraded, C-130), corroborated by the flag
refused cut A|B; the flag false: B#2 = SeedSite(sd, Rebuild: B) -> Refusal (ReadOnly,
        ClockUncorroborated); no incarnation adopted; L(B#2) holds no change of its own;
        CompleteRestore(B#2) answers the same; again with A reachable and
        SeedSite(sd, Rebuild: B){WallClockOffset = +2 h}, so that A's clock disagrees
```
Each variant in a fresh world. Group P0-8, which builds the first form of seed load and adoption.
Which `RestoreStep` a refused adoption reports is P0-11's to settle; the sketch asserts the
refusal.

### C-126 A re-seeded site whose peer holds more of its retired stream than the seed (I-7, I-3)
```
setup   w = TwoSites; settle; B writes 3 changes; settle      // A holds B's stream to its head h
        sd = ExportSeed(A); B writes 2 more; pull A<-B        // A holds B's stream to h + 2
act     B#2 = SeedSite(sd, Rebuild: B){stop}
assert  R(B#2).Cursors[B's old stream].Received == h (what the seed holds); R(B#2).Incarnations
        has B's old incarnation retired with Fence == h + 2; R(B#2).HighWaterMark[B's old stream]
        == h + 2; CompleteRestore(B#2) -> Replaying
act     pull B#2<-A -> the two changes Applied; CompleteRestore(B#2) -> Open
assert  S(B#2).R holds the rows of the two changes; settle -> S(A).R == S(B#2).R
```
Group P0-11, the first with a re-seed that retires an incarnation of the site.

### C-127 One derived row created by two incarnations of one site (N-2, N-3, D-7)
```
setup   w = TwoSites; settle; bk = TakeBackup(A); l1 = CreateLabel(A, "x"); settle
        // A's incarnation a1 created the label after the backup; B holds it
act     A#2 = Restore(bk)                 // isolated: A#2's rows lack the label
        l2 = CreateLabel(A#2, "x")        // the same derived identifier, under a2, higher HLC
        EnableReplication(A#2) -> Open; settle
assert  at A#2 and B one row; its Origin is l1.ch[0]'s coordinates (the lower HLC); l2 and l1
        are each Applied or Replayed where they arrived, never Rejected
lower   again with A#2 = Restore(bk){WallClockOffset = -1 h} and A unreachable at the restore,
        so that l2.hlc < l1.hlc: both sites record l2's coordinates
```
Group P0-11, placed by hand: it needs a restore. Under N-2, the lowest site id decides first; both
creations being A's, the lower HLC decides.

### C-128 A seeded site has its exporter as a peer: retention and the exporter's pulls (K-4, K-1)
```
setup   w = TwoSites { RegisterPeers = false }  // A never registered B; B's load registered A
assert  R(B).Peers has A, enabled; R(A).Peers has no B
act     x = CreateProject(B); clock * Elapse(91 d); job B ChangeLogPruning
assert  x.ch[0] not in ChangesPruned: B waits for A's acknowledgement (K-1)
act     ConfigurePeer(A, B, Register); pull A<-B -> Completed, got(x.ch[0]) Applied
        job B ChangeLogPruning -> x.ch[0] in ChangesPruned
```
Group P0-16, the first that prunes. Until A registers B, B's own pulls from A are refused as not
registered (K-4), which the sketch does not need.

### C-129 A clock set back and then put right within one boot (T-5)
```
setup   w = TwoSites; CreateProject(A).ok
act     clock A JumpWallClock(-90 s); clock A Elapse(60 s); CreateProject(A).ok
        // stamped on the logical counter: the last HLC is still the first write's time
        clock A Elapse(180 s); clock A JumpWallClock(+100 s); CreateProject(A).ok
assert  committed: 70 s ahead of the last HLC plus the time elapsed, but 10 s ahead of the time
        accepted when the boot began plus the time elapsed; Rep(A) no ClockJumped
act     clock A JumpWallClock(+120 s); CreateProject(A).refused(ReadOnly, ClockJumped)
```
Group P0-8. That a corroboration by an exchange later in the boot does not move the second
reference needs the exchange, and is a rule test on C-119.

### C-130 A seed whose exporter is out of reach, or refuses it as not registered (I-6)
```
unreach w = TwoSites; settle; sd = ExportSeed(A); cut A|B
        B#2 = SeedSite(sd, Rebuild: B) -> Open, not OpenDegraded
        UpdatePage(A, p); heal A|B; settle -> S(A).R == S(B#2).R
refused w = TwoSites { RegisterPeers = false }: B, seeded at the world's build, is Open and not
        OpenDegraded; ConfigurePeer(A, B, Register); settle -> S(A).R == S(B).R
```
Each variant in a fresh world. Group P0-11. A restore in the same position opens only degraded,
on the operator's acknowledgement, as C-008 and C-009 show.

## Cases of decision 122, part A

The cases of phase 1A on the log start and on registering a peer again. `x` is what A wrote before it
was put back and B holds, `y` what A gave the same sequence to afterwards; `prune A` is `clock *
Elapse(91 d); job A ChangeLogPruning`. "Either asks" repeats the case in a fresh world with the pull
from the other side. `A stops` is a pull by A that ends `GoneBack`, or a pull by B that ends
`Unreachable`, then R(A).Mode GoneBack, Rep(A) GoneBack active naming B, and nothing written since
taken by B. C-153, C-154 and C-163 say nothing of `LogStarts`, which their results do not rest on.

`gone back` stands for: settle; bk = TakeBackup(A); CreateProject(A) x2, the last is x; pull B<-A;
PutBack(bk); ConfigurePeer(A, B, Deregister); CreateProject(A), which is y; prune A. A's log starts at
y; of what it pruned, B acknowledged neither the event of its deregistration nor y.

### C-152 A site put back that pruned to exactly its peer's position (I-10, K-1, K-4)
```
setup   w = TwoSites; gone back; ConfigurePeer(A, B, Register{2}).ok
assert  LogStart(A, A's stream) == y; either asks: A stops
```

### C-153 A site put back that pruned past its peer's position (I-10, I-7, K-1, K-4)
```
setup   as C-152, with one more project written before prune A; Register{3}
assert  either asks: Completed; Rep(B) PrunedHistory active naming A; B takes nothing of the stream;
        A and B open, no GoneBack, no StreamParted
act     seed A from B, or seed B from A -> Open; settle -> no PrunedHistory; fresh-ok
```

### C-154 Two sites that agree and have pruned every row (K-1, I-10, I-7)
```
setup   w = TwoSites; CreateProject(A); CreateProject(B); settle x2; prune A; prune B
then    nothing; or A deregisters and registers B; or A#2 = Restore(TakeBackup(A)){Rejoin};
        or B#2 = seed B from A
assert  exchanges both ways, either first: Completed, no GoneBack, StreamParted or PrunedHistory;
        later changes of both are taken; fresh-ok
first   w = TwoSites { RegisterPeers = false }; CreateProject(A); prune A, or not; seed B from A;
        ConfigurePeer(A, B, Register); the same assertions
```

### C-155 A restore that asks from its peer's log start naming another change (I-10, K-1)
```
setup   w = TwoSites; settle; bk = TakeBackup(A); x = CreateProject(A)
pruned  settle; clock * Elapse(91 d); settle; above = CreateProject(A); pull B<-A;
        job B ChangeLogPruning
seeded  B = seed B from A; above = CreateProject(A); pull B<-A
        PutBack(bk); y = CreateProject(A); bk2 = TakeBackup(A)
act     A#2 = Restore(bk2){Rejoin}
assert  LogStart(B, A's stream) == x; Step == GoneBack; R(A#2).Mode GoneBack; Rep(A#2) GoneBack
        active; a write refused(ReadOnly, GoneBack); above not at A#2, y not at B
```

### C-156 A backup taken after the registration (I-10, K-1)
```
setup   as C-152; A#2 = Restore(TakeBackup(A)){Rejoin}
assert  Step == GoneBack, no incarnation adopted; a write refused(NotAdopted); Rep(A#2) GoneBack
        active; B knows no further incarnation of A
later   the same backup restored with B out of reach, {Rejoin} or isolated; heal
        CompleteRestore, or EnableReplication{StopBeforeReplay} -> GoneBack, with no pull before it
```

### C-157 A backup taken before the registration (I-10, K-1, K-4)
```
setup   w = TwoSites; gone back; A#2 = Restore(TakeBackup(A)){Rejoin} -> Open
        LogStart(A#2, the retired stream) == y; ConfigurePeer(A#2, B, Register{2}).ok
assert  either asks: A#2 stops
norow   w = TwoSites; pull B<-A x2, so that A holds no Site row of B; gone back without its settle;
        A#2 as above; Register{y's sequence}
        pull B<-A#2 -> Completed; pull A#2<-B -> Completed, and brings the row; no GoneBack
        then either asks: A#2 stops
ahead   as the first, but B has received three projects and A writes one after the deregistration, so
        that y has the sequence before the last that B received; Register{2}
        pull B<-A#2, or not -> Completed, nothing concluded; pull A#2<-B -> A#2 stops: its request
        names y where it asks from
```

### C-158 A seed names the change at its exporter's log start (I-10, K-1)
```
setup   w = TwoSites; settle; bk = TakeBackup(A); x = CreateProject(A); settle x2; prune A
        B#2 = SeedSite(ExportSeed(A)); LogStart(B#2, A's stream) == LogStart(A, ..) == x
        LogStart(B#2, the stream B wrote before) == its last change
        PutBack(bk); LogStart(A, ..) absent; y = CreateProject(A)
assert  either asks: A stops
first   the same with RegisterPeers = false; y is the event of ConfigurePeer(A, B, Register)
```

### C-163 An alert of pruned history across a registration again (K-4, K-1, I-7)
```
current w = TwoSites; settle; ConfigurePeer(B, A, Deregister); CreateProject(B); prune B;
        ConfigurePeer(B, A, Register{2}); pull A<-B -> Rep(A) PrunedHistory active
        A deregisters B -> none; A registers B -> none, and R(A)'s row of B holds no report
        either asks (hs) -> active again
older   the history of C-142: the alert rests on the word of an older instance of B
        A deregisters B -> none; A registers B -> active at once; the row holds no report
```
What the case says of a site that holds no row of B's site has the subject `P1A-1/registered-again-without-the-row` until the
product has it (decision 165 (2)), and is below with decision 165. Its last four sentences have the subject
`P1A-1/learned-later-to-be-older` (decision 168 (2)) until the product has them, and are below with decision 168. The model has both.

### C-164 An older instance's word after a registration again (I-10, K-4)
```
fence   the history of C-144; B#3 pulls A's current instance; B#3 deregisters and registers A
        an exchange with the older A, either asks -> no StreamParted
        an exchange with the current A, then one with the older -> StreamParted active
differs the history of C-140; A#2 deregisters and registers B
        an exchange with the older B, either asks -> StreamParted active at once
unknown the history of C-144, but B#2 is put back after the older A received its page, and writes
        another before the backup of B#3: both hold a change at that sequence, and the older A does
        not know the incarnation. Then as differs, at B#3
start   as differs, with the older B's change at the log start: A#2 prunes the retired stream to it
        while B is deregistered, and registers B with the number
```

### C-165 The number of pruned changes (K-4, K-1)
```
exact   w = TwoSites; settle; ConfigurePeer(A, B, Deregister); y = CreateProject(A); prune A
        Register with none, 0, 1, 3, 1000 -> .refused(Unacknowledged){2}, and nothing changes
        CreateProject(A); prune A; Register{2} -> .refused{3}; Register{3}.ok; no report kept
        the same after TakeBackup(A), a change that B receives, and PutBack
both    a page deleted and acknowledged; after 91 d job A Retention purges it; prune A
        any pair but {2, purges 1} -> .refused{2, 1}; Register{2, purges 1}.ok
restore A#2 = Restore(TakeBackup(A)){Rejoin} -> asked 2, from the acknowledgement that the old
        instance recorded; three changes of A#2's own pruned as well -> asked 5
norow   A holds no Site row of B, and its row of the peer an acknowledgement -> asked everything
older   B is restored out of reach, and A pulls from it before it asks for anything -> asked
        everything: the acknowledgement is an older instance's
each    A#2 = Restore(TakeBackup(A)){Rejoin}; Register{2}.ok; CreateProject(A#2) x1, or x2; B
        acknowledges them; A#2 prunes its new stream to below them; Deregister -> asked 2, those of
        the retired stream, and nothing is taken off for the new one
unheard Register{2}.ok; Deregister; Register{2} -> asked everything
        A's log start of B's stream stays through each registration and deregistration
none    B acknowledged all that is pruned, or a first registration -> not asked, and .ok also where
        the request gives numbers
```

### C-195 A site put back after its seed was exported (I-10, K-1, K-4)
```
setup   w = TwoSites { RegisterPeers = false }; bk = TakeBackup(A); x = CreateProject(A)
        B#2 = SeedSite(ExportSeed(A)); PutBack(bk); y = CreateProject(A); prune A
        ConfigurePeer(A, B, Register).ok, nothing asked
assert  LogStart(A, ..) == y; LogStart(B#2, ..) == x; either asks: A stops
```

### C-196 A refusal beside the deregistration of the peer that gives it (K-4, K-2)
```
setup   w = TwoSites; settle; ConfigurePeer(B, A, Deregister)
act     Race(Pull(A, B), ConfigurePeer(A, B, Deregister)) x1, a fresh world for each seed 1 to 8
refused refused(ReadOnly, DeregisteredByPeer): R(A).ReadOnly and Rep(A) DeregisteredByPeer; B enabled
.ok     the pull RefusedDeregistered, or Unreachable where it began later; A writes, no alert;
        ConfigurePeer(A, B, Register).ok; A writes; pull A<-B -> RefusedDeregistered, and as above
then    ConfigurePeer(B, A, Register); pull A<-B -> Completed; A writes, no alert
other   w = TwoSites { RegisterPeers = false }: the same race of B's pull from A, which never
        registered B: the deregistration .ok, no alert, B writes
alert   pull B<-A -> NotRegistered, Rep(B) PeerNotRegistered; B deregisters A -> none; B registers A
        -> none; pull B<-A -> NotRegistered, active again
```
The test expects no order. On the model and on SQLite, where a seed draws the same turns each time, it
checks that one seed at least drew the deregistration between the refusal and its record; on PostgreSQL
the race may never draw it. No enabling is in this race, and a pull whose answer comes after the peer was
registered again is not drawn: the tests of each side's own host hold those answers back.

What the contract does not show of these cases: the words of the refusal (that the peer will have to
be seeded, and whether this site was put back); that a log start is written in one transaction with the
pruning; and a log start that names no change, which no seed written under these rules gives.

## Cases of decision 122, part B

The cases of phase 1A at a site that does not hold the `Site` row of its peer, and those of the rows
146 to 157 of the decisions log that came to the same package.

### Who acts at the second site of a world whose sites are initialised apart

C-160 and the first half of C-162 want two sites of which neither was seeded from the other, and
neither has registered the other. The contract said of a world that it has one administrator, created
at the first site before the second was seeded from it, and one principal that background jobs act as.
In such a world that principal does not exist at the second site.

**The second site is acted on by its own bootstrap administrator, and its jobs run as its own jobs
principal.** Nothing new is ruled for it: a first start creates both, in one transaction with the
site's row (I-1, decision 30; "a first-run wizard creates the bootstrap local administrator" in the
identity document), and `ISiteHost.Initialise` already answers with both. Each site of this world has
had a first start, so each has its own. What follows for a test:

- It names the actor by the site it writes at. The administrator of one site is unknown at the other
  until the two have exchanged, and a write as an unknown principal is no subject of these cases.
- An instance restored from a backup of a site has that site's administrator, which the backup holds.
  One that is seeded from the other site has what the other held, and its own former administrator
  only if the other had received it.
- `RunJob` names no actor, so nothing is said of one: each site's job acts as its own principal.

In the entries "the row" is the replicated `Site` row of the peer's site, and "registered" is said of the
site's own row of its peer: two rows, and a case may lack either. `B#2 beside` is Restore(TakeBackup(B))
{Rejoin, ReplaceInstance = false} with pull B#2<-A, so that B#2 is B's current instance, B runs on as the
older one, and A has kept B#2's report and holds no row. `prune B` is `clock * Elapse(91 d); job B
ChangeLogPruning`, and leaves the head of the stream alone. The names of what a pull may bring are those
of the notation.

### C-159 A fence at a site without the row (K-1, K-4, I-5)
```
setup   w = TwoSites; B#2 beside; ConfigurePeer(B#2, A, Deregister); pull A<-B#2 -> RefusedDeregistered
older   [hs A<-B;] pull A<-B brings the row; pull A<-B: fenced throughout, DeregisteredByPeer ended by
        the first answer
current B#2 registers A; [hs A<-B#2: fenced;] pull A<-B#2 brings the row: A writes again
then    older brings the row; B#2 registers A; hs A<-B#2: A writes again
none    w = TwoSites { RegisterPeers = false }; bk = TakeBackup(A); B deregisters A; A#2 = Restore(bk)
        {Rejoin, OpenDegradedIfUnreachable}: fenced; B registers A; hs A#2<-B: fenced, nobody registered
        pull A#2<-B brings the row: A#2 writes, has B registered with an event, LastSuccessAt not null
brought RegisterPeers = false; B#2 beside; hs A<-B#2, its report kept; bk; B#2 deregisters A; A#2 = Restore(bk), its call refused
        by B#2: OpenDegraded, fenced; [hs A#2<-B;] pull A#2<-B brings the row, x2: fenced, nobody registered
        B#2 registers A; hs A#2<-B#2: A#2 writes, has B registered
```

### C-160 A refusal as not registered at a site without the row (K-1, K-4, I-5, T-6)
```
setup   w = TwoSites { SecondSiteInitialised }; A registers B; bk = TakeBackup(B); B registers A
        cut A|B; B#2 = Restore(bk){Rejoin, ReplaceInstance = false, OpenDegradedIfUnreachable}
        clock B#2 JumpWallClock(1 h) -> R(B#2).ReadOnly ClockJumped; heal; pull B#2<-A registers nobody
        pull A<-B#2 -> NotRegistered, Rep(A) PeerNotRegistered
older   [hs A<-B;] pull A<-B brings the row; pull A<-B: active throughout
current clock B#2 JumpWallClock(-1 h); B#2 registers A; [hs A<-B#2: active;] pull A<-B#2: ended
skew    the world has B's clock 5 min ahead: the row waits at A; AcceptSkew(A, B) applies it: active
        hs A<-B -> active; or hs A<-B#2, which has registered A -> ended
```
The two exceptions of K-1 at a site without the row, an answer that shows that the site has gone back and
one that the site refuses for the rule version (decision 161, 5), both want a test through the contract and
have one, with a refusal by the peer for the rule version, which K-4 names. It is a subject and no case,
`P1A-1/ended-without-the-row-held`: it passes today, and a pending line for C-160 would keep it from running.
The same subject holds decision 162 (1): a refusal as deregistered, in an exchange, and at the call of an
enabling after an isolated restore, ends the alert too.

### C-161 A restore without the row that has kept a report (I-7, K-1, I-5, I-10)
```
setup   w = TwoSites; B#2 beside; bk = TakeBackup(A); x = CreateProject(A); pull B#2<-A
        A#2 = Restore(bk){Rejoin, stop}, answered by B#2: HighWaterMark of A's stream == x
older   [hs A#2<-B;] pull A#2<-B brings the row; pull A#2<-B: the mark the same; CompleteRestore Replaying
        pull A#2<-B#2; CompleteRestore Open, x held
less    B#2 put back to before x; the row brought by B, by B#2, or by B#2 after a handshake: the mark the
        same; pull A#2<-B#2: the mark is what A#2 holds; CompleteRestore Open, no GoneBack
pruned  B deregisters A; prune B; B registers A with the number, for a completion after the load, whose call B
        refuses and which so has no mark. B#2 serves the stream still
        B answers the load, a completion or a pull, which does not bring the row: not PrunedHistory, a mark there
        CompleteRestore Replaying; with OpenDegradedIfUnreachable OpenDegraded
last    as pruned, with the acknowledgement: hs A#2<-B#2; CompleteRestore Replaying; hs A#2<-B;
        CompleteRestore OpenDegraded
brings  the older instance is a seed of B, B#2, which received the stream with the row three months after
        its adoption: prune takes its own first changes and leaves the row's. B#3 beside is the current
        one. pull A#2<-B#2 brings the row: not PrunedHistory, the mark the same; completions as in pruned
newer   [hs A<-B, so that B is heard last;] bk; B#2 deregisters A; prune B#2; B#2 registers A with the number. B serves the
        streams still. B#2 answers the load, a completion or a pull: PrunedHistory naming B, Maintenance, no row
```
Of decision 148 (1), what an older instance of the peer has pruned, and what the current one has, is asked at a load, at a
completion and at a pull, where the site has kept reports of both and holds no row; and, for the older one, also where the pull
brings the row. C-135 has the site that knows one instance alone. Not asked here: an enabling, at a site without the row, that
either instance answers.

### C-162 A peer that has pruned the creation of its own row (K-1, K-4, I-7)
```
apart   w = TwoSites { SecondSiteInitialised }; A registers B; pull A<-B -> NotRegistered
        prune B; B registers A; pull A<-B x2 brings nothing: PrunedHistory naming B, PeerNotRegistered
seeded  w = TwoSites, or { RegisterPeers = false }; B deregisters A; pull A<-B -> RefusedDeregistered
        prune B; B registers A with the number; pull A<-B x2: PrunedHistory naming B, fenced
both    seed A from B: no alert, A writes
row     w = TwoSites { RegisterPeers = false }; pull A<-B: A holds the row, and has registered nobody. B deregisters A;
        CreateProject(B); prune B; B registers A with the number; only then pull A<-B x2, which bring nothing:
        PrunedHistory naming B, no fence, Open, A writes, the cursor as it was
        A registers B: PrunedHistory still; pull A<-B: the same; seed A from B: no alert (decision 167)
```
The history beside the last one, in which A asks while it is deregistered and holds the row, is not asserted: whether that
fence lifts is open since decision 106.

### C-197 A site put back whose peer does not know its incarnation (I-10, I-7)
```
setup   w = TwoSites; B deregisters A; prune B; B#2 = Restore(TakeBackup(B)){Rejoin}; B#2 registers A with
        the number; pull A<-B#2: A holds B#2's stream and no row, PrunedHistory
        bk = TakeBackup(B#2); x = CreateProject(B#2); pull A<-B#2
back    PutBack(bk); y = CreateProject(B#2), or nothing; either asks: B#2 stops, GoneBack naming A
restore PutBack(bk); y; Restore(TakeBackup(B#2)){Rejoin} -> GoneBack, no incarnation
lacks   the same where A received x2 after x; or Restore(bk) with nothing put back -> Open; then and after
        either asks: OwnChangesLacked (A, the stream, x2 or x), nothing held there
        seed A from B#3; settle: no alert; fresh-ok
later   PutBack(bk); y; cut A|B#2; Restore(TakeBackup(B#2)) reaches nobody: {Rejoin, stop}; isolated; or {Rejoin} on a machine 5 min
        ahead that nothing corroborates, which adopts nothing. heal; CompleteRestore; EnableReplication {stop}, so
        that no handshake of its replay compares in its place; or the clock put right, stop and start: GoneBack
two     lacks; bk3 = TakeBackup(B#3); z = CreateProject(B#3); pull A<-B#3; B#4 = Restore(bk3){Rejoin} -> Open: two OwnChangesLacked, at
        x and at z; B#4 deregisters A: none; registers it: none; either asks: both
seed    B#2 = Restore(TakeBackup(B)){Rejoin}; x = CreateProject(B#2); pull A<-B#2 Through(x), no row; s = ExportSeed(A)
        x2 = CreateProject(B#2); pull A<-B#2 Through(x2); B#3 = Seed(s){stop}: the mark of the stream is what B#3 holds
        pull B#3<-A; CompleteRestore Open; OwnChangesLacked at the first that B#3 does not hold
```
The seed's mark (decision 154, 2) stands under a subject, `P1A-1/reported-without-its-incarnation-held`: it passes today, and no
case says it. The alert of that seed is C-197's.

### C-198 An older instance that holds what the current one contradicts (I-10, I-7)
```
setup   w = TwoSites; bkA = TakeBackup(A); pull A<-B x2; pull B<-A; prune B, which takes the whole stream
        B#2 = Restore(TakeBackup(B)){Rejoin}; cut A|B#2
        A#2 = Restore(bkA){Rejoin, ReplaceInstance = false, OpenDegradedIfUnreachable} -> OpenDegraded
        bk = TakeBackup(B#2), before A#2 has reported to B#2 or after; x = CreateProject(B#2), A#2 alone
        receives it; PutBack(bk); y = CreateProject(B#2), A alone receives it
act     B#3 = Restore(bk){Rejoin}, answered by A#2 -> Open
assert  after exchanges with A, A#2, A, A#2, either asks: B#3 Open, y not held, OwnChangesLacked at x
        CreateProject(B#3) reaches A#2
```

### C-199 The mark of a site's own retired stream (I-7, I-10)
```
setup   w = TwoSites; bkA = TakeBackup(A); B#2 = Restore(TakeBackup(B)){Rejoin}; bk = TakeBackup(B#2)
        x = CreateProject(B#2); pull A<-B#2; B#3 = Restore(bk){Rejoin, stop}: the mark of the stream == x
act     PutBack(bkA); hs, or pull, B#3<-A
assert  the mark is what B#3 holds; CompleteRestore Open; no GoneBack; settle; fresh-ok
named   the same with bkA taken after pull A<-B#2 Through(x), so that A, put back, reports the stream
        without knowing its incarnation: the mark falls too; OwnChangesLacked at x until A has the row,
        and x is then pulled
```

### C-200 A restore left with no peer (K-4, I-7, D-10)
```
setup   w = TwoSites; settle; p = CreateProject(A); A#2 = Restore(TakeBackup(A)){Rejoin}
        q = CreatePage(A#2, p); pull B<-A#2 Through(q): q waits for p; B deregisters A
        B#2 from TakeBackup(B): Restore{Rejoin}; or {Rejoin, stop} and CompleteRestore; or isolated and
        EnableReplication
assert  Open, not degraded; q in the buffer; LostHistory at once, with q and p; A#2 knows no B#2
        B#2 registers A; pull B#2<-A#2: p and q Applied, buffer empty, no alert; fresh-ok
other   a label an hour ahead, or Unknown(Label Create) at B: Open, ClockSkewDeferred or BufferedUnknown, no
        LostHistory; an hour passes, or SetBuild(Current): it waits on; registered: it waits on; hs: Applied
purge   r2 waits for r1, whose purge waits as unknown: no LostHistory; after 25 h WaitingForUnknownPurge
        a purge forged with an ExtraDependency, and what waits for its entity: LostHistory names both
```
Decision 157 elsewhere than at a restore with no peer, which no case says, subject `P1A-1/waiting-purge-held`:
```
runs on the same buffer at B, open: nothing after 23 h; after 25 h LostHistory names both, no WaitingForUnknownPurge
seed    the seed of C-145, with the page's purge forged with an ExtraDependency: CompleteRestore Open, LostHistory names what waits
        for the page at once; after 25 h the purge too; no WaitingForUnknownPurge
```

### Decision 162 (3) and (5), which have no case

The alert for what a site lacks, where the site stops as gone back (I-10), subject `P1A-1/lacked-at-a-stop`:
```
setup   C-197, lacks: B#3 = Restore(bk){Rejoin} -> Open, OwnChangesLacked at x
open    bk3 = TakeBackup(B#3); z = CreateProject(B#3); pull A<-B#3; PutBack(bk3); z' = CreateProject(B#3), or
        nothing; either asks: GoneBack, and OwnChangesLacked at x as before
before  bk3; z' = CreateProject(B#3); bk4 = TakeBackup(B#3); PutBack(bk3); z = CreateProject(B#3) at the same sequence
        B#4 from bk4: A holds z, Restore{Rejoin}; or Restore{Rejoin, StopBeforeReplay}, or isolated and
        EnableReplication{StopBeforeReplay}, then A receives z, pull B#4<-A: GoneBack, no OwnChangesLacked
```
What goes and what stays of a report kept from an older instance (K-1, X-3), subjects
`P1A-1/kept-of-an-older-instance` and, for what holds today, `P1A-1/kept-of-an-older-instance-held`:
```
skew    the skewed world of C-160, each registers the other; B#2 beside, unheard by A, at version 2; pull A<-B#2
        then pull B#1<-A, or before it; or pull B#2<-A; or neither; AcceptSkew(A, B) applies the row
        LastSuccessAt, ReportedHeads, ReportedRules the same; AcknowledgedWatermarks stay if B#2's; IsCurrent is
        false where B#1 had asked, true otherwise
refused A at Rules(2, 2): pull B#1<-A at 1 -> RefusedRuleVersion; AcceptSkew: version 1 and
        PeerBelowMinimumRuleVersion stay; hs A<-B#2 ends it
older   w = TwoSites; B#2 beside, unheard; B#1 at version 2; pull B#2<-A; pull B#1<-A; hs A<-B#1
        pull A<-B#1 Through(the row's change): LastSuccessAt null, no heads, nothing acknowledged, version 2 stays;
        Deregister reports 0 not received
serves  the older instance is a seed of B, as in C-161, brings, and has pruned the start of its own stream; A has
        B registered, or not. hs A<-B#3; pull A<-B#2 brings the row: PrunedHistory naming B; after hs A<-B#3, and
        after the registration, the same; pull A<-B#3: ended
other   B#3, restored from that seed, has pruned the start of the seed's stream; B#4 is current. pull A<-B#3
        brings the row: no PrunedHistory; pull A<-B#4 brings what was pruned
```
A refusal by the peer stays when the row arrives: C-159 and C-160, older, hold that.

### Decision 164, which has no case
The subjects `P1A-1/judged-at-the-sites-own-pull-held` and `P1A-1/enabling-elsewhere-held`.
```
waits   B's label waits at A: an hour ahead, and then clock * Elapse(1 h); or Unknown(Label Create) at A, and then
        SetBuild(A, current)
asked   hs B<-A; pull B<-A: the same entry in A's buffer, its alert and A's cursor stand; hs A<-B: Applied
refused hs, and pull, A<-B refused: A deregistered at B; A not registered by B#2, restored from before B registered
        it; B at Rules(2, 2); A at Rules(2, 2): the same entry, alert and cursor; A is registered again, the builds
        are current: still the same; hs A<-B: Applied
row     the skewed world of C-160: pull A<-B, the row waits; clock * Elapse(1 h); hs B<-A; pull B<-A: the same entry, no row,
        no incarnation of B known; hs A<-B: Applied. A has B registered from the start, or it would refuse B's request (K-4)
cases   C-177, C-179, C-184, C-200: "the next exchange", and the first after the registration, are the site's own
        pull. In one test of each the peer pulls before it, and what waits waits on
enable  A is open, open degraded, adopted and waiting, replaying, or stopped at pruned history at its load or after it adopted; B
        deregisters A; clock * Elapse(1 h); EnableReplication(A) -> Invalid, or PrunedHistory where it has stopped;
        no PeerCall, no fence, no alert, nothing changed, the stored counter an hour behind
        A, open, has gone back and nobody has told it: EnableReplication(A) -> Invalid; A goes on writing; hs: GoneBack
race    A open isolated; Race(EnableReplication(A){stop}, EnableReplication(A){stop}) x1, a fresh world for each seed 1 to 12:
        one Adopted under A's incarnation, the other Invalid; pull; CompleteRestore Open
```

### Decision 165, which has no case but the last sentence of C-163
The subjects `P1A-1/enabling-where-stopped` and `P1A-1/registered-again-without-the-row`, which are pending, and
`P1A-1/refusal-of-one-gone-back-held`, `P1A-1/registered-again-without-the-row-held` and
`P1A-1/order-of-an-adoption-held`.
```
stopped a restore at its load, a restore after it adopted, a seed load after it adopted, each at pruned history:
        EnableReplication == CompleteRestore == (PrunedHistory, the incarnation where adopted, no refusal), twice
back    A has gone back, found by a load; by a completion; by an enabling; by an exchange of the open site. The
        report of that, and of each completion and enabling after it: (GoneBack, no incarnation, NotAdopted) where
        the load found it, (GoneBack, the incarnation it wrote under, ReadOnly GoneBack) otherwise, the open site that was
        never restored too, which is what a write meets (decision 168 (4))
retired A#1 has given the sequence of a change that B held to another; A#2 is current; B, put back to before that change, tells
        A#1 that it is retired; B is put back to where it held it, hs A#1<-B: GoneBack. The reports name A#1's incarnation
again   w = TwoSites; B deregisters A, which has received nothing and hears nothing of it; prune B; B registers A with
        the number; either asks (hs): PrunedHistory naming B, no row
        A deregisters B -> none; A registers B -> active at once, no report held; either asks x2: active
other   the same; B#2 = Restore(a backup of before all that) beside B, degraded; either asks: none; pull A<-B#2
        brings the row: none
stream  B deregisters A; prune B; B#2 = Restore(TakeBackup(B)){Rejoin}, which registers A: B#2 reports last and has
        pruned a stream that it does not write under. A deregisters, registers it: none; either asks: active
row     the skewed world of C-160: the row waits at A; B prunes what A lacks and asks; again; AcceptSkew(A, B)
        brings the row: active, no report held; pull A<-B: active
        the same with B#2, restored beside B before that and heard of by A, as the current one: none once the row is there, and
        none after pull A<-B#2. A knows B's stream retired at what it has received itself, and needs nothing above (I-7)
        the same where B had told A its fence, which is its head: active at both (B learns of B#2 from A's answer once A has let the
        row pass; A is then put back to where the row waits)
order   A's clock is out. The call of a load; of a completion, or a start, after a load whose adoption the clock
        refused; of a completion, or an enabling {stop}, that has to adopt afresh, A#3 having adopted since
        x neither: refused for the clock; gone back: GoneBack; B has pruned what A lacks: PrunedHistory, no refusal; both:
        GoneBack, and no alert of pruned history
counter A applies a copy of its own delete with MaximalCounter, and no time passes: the same four, at a load, and at a
        completion or a start after a load that the exhausted counter refused
seed    B holds lost; s = ExportSeed(B); A and B are put back to before it; A writes since; settle; or s alone. A's clock is out.
        Seed(s), answered; answered by nobody, and then a completion, or a start, that B answers
        x neither, or B has pruned what the seed lacks: refused for the clock, no alert; gone back, or both: GoneBack
stop    A's clock is out, and the load reaches nobody: refused for the clock. A completion, or a start, that B answers:
        PrunedHistory. B put back to before its pruning registers A; A's clock put right; a completion, or a start:
        PrunedHistory, no incarnation, NotAdopted. Another restore of the same backup adopts
```
After the start, B is cut off and a completion reports where the start has left the instance: a start gives no report.

### Decision 168, which has no case but the last four sentences of C-163
The subjects `P1A-1/learned-later-to-be-older` and `P1A-1/peer-never-registered`, which are pending, and `P1A-1/learned-later-to-be-older-held`,
`P1A-1/kept-word-stops-no-restore-held`, `P1A-1/enabling-refused-for-pruned-history-held` and
`P1A-1/backup-of-a-stopped-restore-held`.
```
setup   settle; B deregisters A, writes, prune B, B registers A with the number; hs A<-B: PrunedHistory. bk = TakeBackup(A)
        B#2 = Restore(a backup of before those writes) beside B. fence: hs A<-B#2; hs A<-B, which learns that it is retired and
        tells its fence
restore fence; hs B#2<-A; A#2 = Restore(bk){Rejoin, stop}: active; hs A#2<-B#2: active; CompleteRestore Open: active; A#2
        deregisters B: none; registers B, hs A#2<-B#2: active
rises   fence; A#2 = Restore(bk) beside A#1, answered by B#2, which does not know the fence: none; [A#2 registers B again:
        none;] hs A#1<-B#2; either asks (A#2, B#2): active
last    A#2 = Restore(bk){stop}, answered by B#2; B put back to before its pruning registers A; hs A#2<-B: none; hs A#2<-B#2:
        none; registered again: none. A#2 lacks the changes throughout, and knows a fence above them
again   fence; A#2 = Restore(bk){stop}, answered by B alone; nobody in reach: OpenDegraded, active; deregisters B: none;
        registers B: active, no report held; hs A#2<-B#2: active
never   fence; hs A<-B#2; A PutBack(bk): active; hs A<-B#2: active; registered (again, or for the first time): active
low     B#2, B#1 and the still older B#0; B#1 has pruned, A#1 has its word as the current one's, and is backed up. B#0 alone answers
        Restore(bk){stop} beside A#1, and tells of B#2 and of a low fence; nobody in reach: OpenDegraded, none; A#2 deregisters
        and registers B: none. hs A#1<-B#1, which tells its fence; hs A#1<-B#2; hs A#2<-B#2: active
two     B#2 has pruned the first stream of B and, later, its own; hs A<-B#2: active; B#3, from before either; hs A<-B#3: active;
        B#2 put back to between the two registers A; hs A<-B#2: none, though it serves the first stream from above what A has
nobody  w = TwoSites { RegisterPeers = false }: A registers nobody, and asks alone.
        pull A<-B; B#2 beside B; pull A<-B#2; B deregisters A, writes, prune B, registers A: none; hs A<-B x2: active; hs A<-B#2:
        active
        B has pruned, hs A<-B: active; B put back to before that registers A: active; hs A<-B: none
        setup; fence; A PutBack(bk): active; hs A<-B: active, and A knows B#2; B put back to before its pruning registers A; hs
        A<-B: none
        setup; fence; hs A<-B#2; A PutBack(bk) registers B, or Restore(bk){Rejoin, stop}, answered by B#2, does: active; hs A<-B#2:
        active
held    B#2 beside B, both known to A; B, cut off, prunes what it wrote and registers A; hs B<-A: none; bk; hs A<-B: active; hs A<-B#2,
        B#2<-A; Restore(bk){stop} beside A; hs A#2<-B#2: active
        fence: active; B put back to before its pruning registers A; either asks: none; hs A<-B#2: none
        B has pruned a stream that it does not write under, and the rest as in again: active; registered again: none; hs
        A#2<-B#2: none, registered again or not
        the same, and A#2 and the older one meet first, either asks: active; hs A#2<-B#2: none
stops   B#2 is current and A knows it; B#2 prunes what A lacks; bk; Restore(bk){Rejoin} answered by nobody, or by B: Replaying, or
        OpenDegraded where acknowledged, active; CompleteRestore x2 Replaying. hs A#2<-B#2: PrunedHistory, or OpenDegraded still
        B has pruned; bk; B put back to before that answers Restore(bk){stop}: active; CompleteRestore x2 Replaying, the mark
        above what A#2 has; hs: none; pull; CompleteRestore Open
        A holds no row; B#2 has pruned it; B gives the mark of Restore(bk){stop}: CompleteRestore x2 Replaying, active;
        hs A#2<-B#2: PrunedHistory
enable  A#2 isolated, B has pruned what it lacks: EnableReplication x2 -> (PrunedHistory, A#2's incarnation, no refusal),
        OpenIsolated, A#2 writes under the same incarnation
        C-197's setup, B#3 = Restore(bk) isolated, A has pruned what B#3 lacks: EnableReplication(B#3) x2 -> PrunedHistory, no
        OwnChangesLacked
backup  a restore stopped at its load, or at an exchange, or a site open isolated whose enabling was refused at pruned history;
        Restore(TakeBackup(it)), B out of reach: Replaying, OpenDegraded
        where acknowledged, or OpenIsolated; PrunedHistory active only after the exchange, whose report is kept
```

### Decision 166, which has no case and is no part of decision 122
The subjects `P1A-1/forged-delete-records`, which is pending under a line of its own, and
`P1A-1/forged-delete-records-held`. `copy` is `DeliverForged` of the delete with `OtherCoordinates`; `single`, with
`MaximalCounter`, which makes the copy alone the latest. Of `single` the row in which A is the holder, and of `age` the one in which
the original comes later, pass on the product and are under the second subject, with `log`, `project`, `later` and `apart`.
```
setup   A creates and deletes a page, a document or a project with a page; the holder of the copy is A, or B, which gets it
        after the original or before it. clock * Elapse(91 d); settle
copy    Retention(holder) none, also once its log is pruned; Retention(other) purges, and the purge reaches the holder
log     PruneChangeLog(holder) takes the original, and the copy at B, whose peer writes the stream; A keeps the copy (K-1)
single  Retention(holder) none; Retention(other) purges
alone   B gets the copy and not the original; A is put back to before the delete and edits the page: neither purges
both    a copy at each: neither purges; an expunge does
age     a site that has deregistered its peer, with a copy ten days after the original, the original ten days after
        the copy, or a single ten days after the original: none at 91 and 99 days from the first, the purge at 101
project the page has a copy, and its project is deleted: Retention(holder) purges the page and the project
later   the page is restored and deleted again: Retention(holder) purges
apart   cut A|B; Delete(B); clock * Elapse(1 min); Delete(A); heal; settle; a copy of B's delete at A, or none: Retention(A)
        purges
```

### I-7, a seed whose second attempt an older instance answers
The subject `P1A-1/seed-answered-by-an-older-instance-held`.
```
setup   A#1 is backed up and creates a label, which B holds; ForgeInLog(B, the label, ExtraDependency(never)); A#2 =
        Restore(backup){Rejoin}, degraded; pull A#2<-B: the label waits at A#2. bk = TakeBackup(A#2); s = ExportSeed(A#2)
        B#2 = Seed(s), its clock out, answered by A#2: refused for the clock
        A#3 = Restore(bk) beside A#2, which hears of it from B#1. B#2's clock put right
act     CompleteRestore(B#2), answered by A#2: adopted, Replaying; pull B#2<-A#2: the label waits; the mark is the label
        CompleteRestore, hs B#2<-A#2, twice: Replaying
        hs B#2<-A#3: CompleteRestore Open, the mark and the applied watermark as they were, LostHistory
```

### What of part B the contract does not show

- **Of decision 164 (2)**, that an enabling at a site that is not open isolated asks its peer nothing. The peer
  records nothing of an incarnation call, and `PeerCall` is null where the host does not say, so a call whose
  answer is dropped looks like no call. Shown instead: nothing is recorded or stored of an answer that an enabling
  would act on. The model counts the calls on its own host.
- **Of decision 165 (1)**, the second of two enablings side by side. A `Race` of the two is run, and needs no order of its own: in
  each one enables the site and the other is refused as invalid. What it does not show: whether the refused one had called its peer
  before the other ended, or began after it, since both are refused so; that its answer is compared before anything else is asked,
  since one peer answers both calls, and what shows the second that the site has gone back shows it to the first; and that it stores
  nothing of what its call brought, since the first has stored the same answer. Each side holds these on its own host. And the
  report of a start: the contract gives none, so that what a start found is read from the instance, and from a completion after it.
- **Of decision 165 (2)**, where the entry that is kept is stored, and that it names its giver: no view shows either. What it
  acknowledges, nothing, is read from the view of the peer. That what is kept goes once another instance has brought what was
  pruned is not shown either: the exchange that brings it is a report that replaces it.
- **Of decision 165 (3)**, that nothing is compared where nobody answers: what is shown is that the clock or the counter alone
  then decides. And the two attempts that have to adopt afresh, of a completion and of an enabling, with the counter in place of
  the clock: they have the clock out alone. So has a seed, whose counter is not tried.
- **Of decision 168 (2)**, a message that does not say from where a stream is served, which no build of the contract sends, and
  where the word is kept, which no view shows.
- **Of decision 168 (3)**, that nothing of the report is kept is seen only by the alert for what a site lacks of a retired stream of
  its own. The test holds the product once it has that alert (decision 154 (4)).
- **Of decision 168 (5)**, the two fields themselves: that they are empty is read from the step and the alert.
- **Of decision 166**, two records of one HLC that differ in the heads, or the watermarks, that they claim to have seen: every
  forgery of a delete carries the original's. And a stream that grows to the coordinates of the copy, which the contract rules
  out and the decision leaves open.
- **Decision 162 (2)**, a refusal recorded, or another exchange answered, between the handshake of a pull and
  the batch that brings the row, and **(4)**, an older instance's answer to a completion's call that finds a mark
  standing where another instance has answered meanwhile. Each needs two calls under way in a given order. A
  `Race` has two actions, and the seed and not the test gives the order; and `Interrupted` puts a stop, a failure or a clock step between two
  transactions, and no action. Each side holds them by tests on its own host.
- **K-4's sentence on an enabling refused as deregistered** after another enabling has taken the site out of open
  isolated: the peer has to answer the one call and to refuse the other, so that a third action comes between the two.
- **The retention run in the history of decision 162 (5).** In it another instance answers, and the older one asks,
  between the handshake and the batch of one pull. Every pull of the contract begins with a handshake, which
  makes the pull the responder's own. The row held for skew does not serve: what the current instance writes is
  stamped after the row that its backup held, so a delete of its own stream that has been applied for 90 days
  lets the row pass at the next exchange, and the last pull is such an exchange. The row held as unknown would serve only if the
  site judged its buffer when it is asked, and it does not (T-4, decision 164). Shown instead: the peer is not
  current once the row has arrived, which is the condition that retention reads.
- **Of decision 162 (5)**, who gave the acknowledgement and who recorded it, the incarnations beside the last
  pull and its reading of the running time, the word on incarnations once merged, and where the entry for a stream is stored: no view
  shows them. Nor does the contract send a request that names no reporting incarnation.
- **P-9's sentence that an instance exchanges nothing, and opens to nobody, on projections of another rule version.**
  One implementation computes the same under each version, so nothing read at the site tells. What is shown is
  what follows at the next start (C-075, load).
- **That the version and the last pull are set in one transaction** at a start (decision 163).
- **Row 150 (2)**, an older instance that answers the second of two completions at a restore without the
  row. Both have asked before either is answered, and the contract cannot do a third action between two
  others. Each side holds it by tests on its own host.
- **That one transaction** applies the row, lifts the fence, registers the peer and records the report
  (K-4), and that a fence or an alert was not lifted and set again within an exchange: the tests read the
  state after the exchange.
- **The order in which kept reports are merged** (I-5), beyond which incarnation is current afterwards.

**An answer more than the rules ask for.** `OlderInstanceTests`, *An acknowledgement given with an isolated
load opens nothing at a mark that stands and is reached either*: the older instance answers once more after
the pull that brought the row. By decision 148 (1) the load that rejoins opens degraded without that answer.
When the tests were written it replayed there on both sides, and the answer was given to get past that. It
goes once part B is in on both sides.

## Rule questions

The questions of the first pass, and R1 to R3 of the first rework, are ruled and the entries follow
the rulings: D-4 step 4 now reads currency, liveness and policy only (R1); the origin site of a
source publishes its own derivation over another site's row (R2, exercised by C-034 and C-112); a
seeded peer that had been deregistered is registered again before its first exchange (R3, D4).
The first wave of specification tests raised the questions its record rules on, and the entries
follow those rulings. Updating the entries for them raised no new question. The entries also follow
the rulings of the second wave ([its record](reviews/P0-6-wave-2.md)) and of the review of P0-8
([its record](reviews/P0-8.md)): among them, loading a seed registers the exporter at the seeded
site, so in a world built without registrations only the first site is a site with no peer.

## The phase column

As ruled: C-055 left phase 0 for phase 1A, because nothing evaluates a permission before package
P1A-4, so in phase 0 the case could not fail; its entry is removed. C-115 joined phase 0 and was
reworded when ruling N3 was withdrawn (D1); C-116 joined phase 0 with it, and C-117 in the third
pass. C-086 stays `1A, 3`; C-091 is `0, 1A`. C-087 and C-111 assert rows only; serving a chunk set
under a matching hash is shown in phase 0 by C-072. After the first wave of specification tests,
C-118 to C-124 joined phase 0, so that each clause of a rule of P0-8 has a case at the package where
it first becomes observable; C-052 kept its first clause, and its second became C-124. After the
second wave and the review of P0-8, C-125 to C-130 joined phase 0. The entries above cover the 125
cases whose cell lists `0`.

## Not expressible in phase 0

- **C-051 and C-075 show machinery only.** No second rule version exists and none is invented for
  the tests. C-051 shows the exchange of versions, the suspended claim and a re-projection equal to
  the recomputation; C-075 shows retention suspended while the versions differ, the refusal
  below the minimum and, under its subjects until both sides have it, that no pull answered before a start
  on another rule version counts after it (decision 163). That one implementation of P-5 computes deleted at one site and
  delete-conflicted at the other cannot be built.
- **Honest only with real concurrency.** C-001, C-082, C-095, C-098, C-105 and C-117 run on
  SQLite, whose single writer serialises whole transactions; their phase 0 demonstration is the
  PostgreSQL run of P0-19. C-110 is honest on both.
- **Honest only as far as the model is read, not declared.** C-059, C-060, C-068 and C-090 assert
  over `Model()`, read from the EF Core model and the handlers' registrations; an undeclared column
  of a replicated table fails them. C-060 also reads the run-time record of removals.
- **Clauses no contract step reaches.** T-1's clause that a reader never sees a sequence before
  every lower one is visible needs two writers and a reader at once, where a race has two actions;
  it is left to the proofs of P0-19. T-3's tie-break between rows of one transaction needs a write
  that stamps two rows a rule compares, and none does. The overflow of the logical counter (T-5)
  needs more stamps in one millisecond than a test can make.
- **Clauses of the incarnation rules no one test isolates.** The step order of I-5 on its own, since
  any restore that knows of an incarnation has merged its HLC already; that nothing is written
  before adoption, which a restore, being one action, shows only through the logs afterwards; and
  that a cursor is never pruned, which needs the pruning of P0-16. A fence of zero read as no fence
  is left to the fuzzer of P0-17.
- **C-050's random runs.** At P0-12 the case runs a scripted history over several seeds; the
  comparison after every random run is the generators' of P0-17.
- **A revision's own change arriving whole after its purge.** With two sites every site that
  applies the purge stubs its copy first, so the clause of X-6 is shown in its stub form.
