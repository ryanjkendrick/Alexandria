# Contract coverage

Every case of the [case table](../architecture/convergence-rules.md#cases) whose phase cell lists
`0` (110 cases), written as calls on the simulation contract in `tests/Alexandria.Simulation`:
how it is set up, the action, and the observations that assert what its rules require. Where a
case also lists a later phase, the last line says what is left to it. Cases whose required outcome
the rules leave open are marked **Q** with the number of the question in "Rule questions" at the
end; the pseudo-code then follows the reading given there. After them come where the data
model and the rules disagree, the phase column, and, last, what is not expressible in phase 0.

This file was written from the documents before any harness exists. It is the evidence that the
contract can express every case, not a specification of the tests: the test authors of P0-6 write
the tests from the rules, and may express a case differently.

## Notation

```
w = TwoSites              WorldSpec.TwoSites: A and B, peers, connected; admin = w.Administrator
w = World(A+90s, B)       a world whose site A has WallClockOffset = 90 s
X(A, ...)                 await w.Act(new X(A, admin, ...)); the actor is admin unless "as u"
  .ok / .refused(K)       WriteOutcome: IsCommitted, or Refusal.Kind == K
  .ch                     the ChangeRef the write logged (Changes[0]; Changes[i] when several)
pull B<-A [sel]           Pull(B, A, sel); sel defaults to Everything
settle                    Settle()
cut A|B, heal A|B         SetLink.Partition / SetLink.Heal
clock A <step>            ChangeClock(A, step); "clock *" moves every site
job A <kind>              RunJob(A, SiteJob.kind)
S(A) R(A) D(A) L(A) Rep(A) Observe.State / Replication / Derived / Log / Report
S'(A)                     Observe.RecomputedState(A)
txt(A, m)                 Observe.FindText(new TextScope.Site(A), m)
A#2                       the instance a RestoreBackup or SeedSite returned
fresh                     the case is repeated in a fresh world for each order listed
fresh-ok                  S(A) == S(B) after settle, and S(x) == S'(x) at both
```

Every case ends, unless it says otherwise, with `settle; fresh-ok`, which is not repeated below.
`p`, `q` are pages, `r0, r1` revisions, `P` a project, `c` a conversation, `g` a generation, `s` an
embedding space, `u` a principal. Markers such as `"M1"` are unique strings placed in content.

## Cases

### C-001 Transactions that commit out of allocation order (T-1, T-2)
```
setup   w = TwoSites; P = CreateProject(A); p, q = CreatePage(A, P)
act     Race(UpdatePage(A, p){Title}, UpdatePage(A, q){Title}) x100, then pull B<-A each time
assert  L(A) own stream: sequences gap-free; sequence order == Hlc order == commit order
        R(B).Cursors[A].Applied == head; no change of A missing at B
```
The scheduler offers every commit order; on SQLite one writer serialises them, so the case bites
on PostgreSQL threads (P0-19), where allocation and commit can be in different orders.

### C-002 A site clock 90 seconds fast (T-3, T-4)
```
setup   w = World(A+90s, B); p = CreatePage(A, P); settle
act     a = UpdatePage(A, p){Title="a"}.ch; pull B<-A
assert  delivered a: Buffered(ClockSkew); R(B).Buffer has a; Rep(B) ClockSkewDeferred Origin=A
        R(B).Cursors[A].Applied < a.Sequence
act     clock * Elapse(31 s); pull B<-A          // A's HLC now within 60 s of B's wall clock
assert  a Applied, its Hlc unaltered: S(B).Pages[p].Title == Register("a", a.Hlc)
act     UpdatePage(B, p){Title="b"}; settle
assert  S(A).Pages[p].Title == S(B).Pages[p].Title == "b"; B's write not Superseded at A
```

### C-003 A clock that jumps thirty days forward while running (T-5)
```
setup   w = TwoSites; p = CreatePage(A, P)
act     clock A JumpWallClock(+30 d); UpdatePage(A, p){Title}
assert  .refused(ReadOnly), ReadOnlyReason == ClockJumped; Rep(A) ClockJumped active
        L(A) has no new change; R(A).LastHlc unchanged
```

### C-004 A deferred stream accepted with the override (T-4, T-6)
```
setup   w = World(A+1h, B); a = UpdatePage(A, p){Title}.ch; pull B<-A    // a buffered, skew
act     AcceptSkew(B, origin A).ok; pull B<-A
assert  a Applied with a.Hlc unaltered; R(B).LastHlc >= a.Hlc; Rep(B) SkewAccepted
act     b = UpdatePage(B, p){Title}.ch; pull A<-B
assert  b Applied at A, not Buffered; R(A).Buffer empty; no second AcceptSkew run
```

### C-005 A reboot longer than the skew bound; a service restart (T-5)
```
corroborated     clock A Reboot(2 h, OperatingSystemSynchronised=true); UpdatePage(A, p).ok
uncorroborated   cut A|B; clock A Reboot(2 h, false); UpdatePage(A, p).refused(ReadOnly,
                 ClockUncorroborated); Rep(A) ClockUncorroborated
                 heal A|B; pull A<-B HandshakeOnly; UpdatePage(A, p).ok   // peer's clock agrees
no peer          w = World(A) single site; Reboot(2 h, false); UpdatePage(A, p).ok;
                 Rep(A) ClockAcceptedWithoutPeer; S(A).AuditEvents has the acceptance
restart          clock A RestartService(2 h); UpdatePage(A, p).ok     // same boot, evidence kept
restart + jump   clock A RestartService(2 h); clock A JumpWallClock(+1 h); refused ClockJumped
```
Later (1B): the platform's real boot clock and synchronisation flag.

### C-006 A backward clock jump at the origin followed by a delete (K-2, X-3)
```
setup   w = TwoSites; p = CreatePage(A, P); settle
act     clock A JumpWallClock(-100 d); d = Delete(A, p).ch; settle
        loop: clock * Elapse(1 d); settle; job B Retention
assert  no purge of p at B before 90 d have passed on B's wall clock since the latest of
        (d.CreatedAt, B's StoredAt for d, d.Hlc physical) and 90 d of B's running time since
        stored: JobReport.PurgesIssued empty on every day < 90, == [p] on the first day >= 90
        job A Retention issues nothing meanwhile (A's wall clock is behind its own HLC)
```

### C-007 Restoring the same backup twice; two concurrent restores (I-1, I-4, I-5)
```
setup   w = TwoSites; bk = TakeBackup(A); writes at A; settle
twice   A#2 = RestoreBackup(bk){Rejoin}; A#3 = RestoreBackup(bk){Rejoin}; settle
assert  A#2.Incarnation != A#3.Incarnation; at R(B), R(A#3): exactly one KnownIncarnation of A
        IsCurrent (A#3's); A#2's and the original's have Fence == B's received sequence for them
concurrent  A#2 = RestoreBackup(bk){Rejoin, ReplaceInstance=false};
            A#3 = RestoreBackup(bk){Rejoin, ReplaceInstance=false}; settle
assert  one current incarnation everywhere; the other instance R().ReadOnly ==
        IncarnationRetired; its changes up to its fence are at B and at the current instance
```
Later (1A): the real backup and restore commands.

### C-008 A second restore on a slow clock retires the first (I-4, I-5, I-6)
```
setup   w = TwoSites; bk = TakeBackup(A); A#2 = RestoreBackup(bk){Rejoin}; settle
reach   A#3 = RestoreBackup(bk){Rejoin, ReplaceInstance=false, WallClockOffset=-1 h}
assert  R(A#3) AdoptionHlc of A#3 > A#2's (I-6 merged B's CurrentIncarnationHlc first)
isolate cut A#3|B before restoring: AdoptionHlc of A#3 < A#2's, A#2's in A#3's retired map
        then heal; settle
assert  in both variants: exactly one current incarnation (A#3's) at A#3, A#2 and B;
        A#2 self-fenced (C-012); no site has zero writable incarnations
```

### C-009 A restore performed while the link is down, then reconnection (I-2, I-3)
```
setup   w = TwoSites; A writes to seq 5; bk = TakeBackup(A); A writes 6..10; settle
act     cut A|B; A#2 = RestoreBackup(bk){Rejoin, OpenDegradedIfUnreachable}
assert  Step == OpenDegraded; R(A#2) fence of the old incarnation == 5
act     heal A|B; settle
assert  fence == 10 at A#2 and at B (I-3: max of reported and received); A#2 holds 6..10,
        pulled from B as its own retired stream; A#2's writes while degraded are at B
```

### C-010 A retired incarnation's unreplicated backup changes reach the peer (I-2)
```
setup   w = TwoSites; A writes 1..5; pull B<-A Batch(A-stream, 3); bk = TakeBackup(A)
act     A#2 = RestoreBackup(bk){Rejoin}; settle
assert  fence of the old incarnation == 5; B applied 4 and 5 from A#2 (at or below the fence)
act     DeliverForged(B, ref of 5, OtherCoordinates(old incarnation, seq 6))
assert  Rejected (above the fence)
```

### C-011 A fence that rises after its cursor was complete (I-3, I-7)
```
setup   w = TwoSites; A writes 1..10; bk taken at 5; settle      // B received 10
act     cut A|B; A#2 = RestoreBackup(bk){Rejoin, OpenDegradedIfUnreachable}
assert  R(A#2) old incarnation: Fence 5, Cursor Received == Applied == 5 (complete)
act     heal A|B; pull A#2<-B
assert  fence rose to 10; this pull delivered 6..10 of the old incarnation
act     pull A#2<-B again
assert  Delivered has no change of the old incarnation (complete stream not re-pulled);
        R(A#2).Cursors still has the old incarnation's cursor (never pruned)
```

### C-012 A stale instance fencing itself (I-8)
```
setup   w = TwoSites; bk = TakeBackup(A)
act     A#2 = RestoreBackup(bk){Rejoin, ReplaceInstance=false}; settle
assert  R(A).ReadOnly == IncarnationRetired; Rep(A) SelfFenced; UpdatePage(A, p).refused(ReadOnly)
        L(A) gains no change; pull B<-A brings nothing above the fence
```

### C-013 Last-writer-wins with changes delivered in reverse order (R-1, R-2)
```
setup   w = TwoSites; p; settle; cut A|B
act     a = UpdatePage(A, p){Title="a"}; clock * Elapse(1 s); b = UpdatePage(B, p){Title="b"}
        UpdatePage(A, p){Position="x"}; UpdatePage(B, p){Title="b2"}
        fresh: heal; pull A<-B first then B<-A, and the reverse
assert  Title == "b2" with B's Hlc at both; a delivered to B: Superseded; Position == "x"
```
**Q9**: "reverse order" can only mean across origins; one stream is always applied in order.

### C-014 Member removed at one site, re-added at the other (R-1, R-3)
```
setup   w = TwoSites; P; u; SetMember(A, ProjectMembership(P, u, Editor)); settle; cut A|B
act     x = SetMember(A, ProjectMembership(P, u, None)); y = SetMember(B, ProjectMembership(P, u,
        Viewer)); both HLC orders (Elapse between, either first); fresh: both delivery orders
assert  S().Relations has one row for (P, u) at both, same id; Role == the higher-HLC value
late    SetMember(B, (P,u,Contributor)) at h1; then SetMember(A, (P,u,None)) at h2 > h1
        delivered to B after its own older update: Role == None at both
```

### C-015 Local group member and label removed and re-added concurrently (R-3)
```
setup   w = TwoSites; G = CreatePrincipal(A, LocalGroup); u; l = CreateLabel(A, "x"); settle
        SetMember(A, LocalGroupMembership(G, u, true)); SetMember(A, LabelAssignment(l, p, true))
act     cut; A removes both (false); B re-adds both (true) with higher HLC, and the reverse
assert  one row per relation at both; IsMember / IsAssigned == the higher-HLC value
```

### C-016 Password changed at one site, account disabled at the other (R-2, R-3)
```
setup   w = TwoSites; u local; SetCredential(A, u){Password="p1", IsEnabled=true}; settle; cut
act     SetCredential(A, u){Password="p2"}; SetCredential(B, u){IsEnabled=false}
assert  S().Credentials[u]: PasswordHash == A's new hash, IsEnabled == false, at both;
        neither field reverted (each has its own Hlc)
```

### C-017 One permanently buffered change, then more than a batch (D-5)
```
setup   w = TwoSites; SetBuild(B, Current{UnknownChangeTypes={Attachment.Create}})
act     x = AddAttachment(A, p).ch; then 25 other writes at A; pull B<-A {BatchSize=10}
assert  x Buffered(UnknownOperation); R(B).Cursors[A].Received == head;
        Applied == x.Sequence - 1; the 25 later writes are in S(B)
```
The settle-and-compare default does not apply: x stays buffered.

### C-019 A transient page-tree cycle across a partition, every permutation (P-2)
```
setup   w = TwoSites; p, q, r roots of P; settle; cut
act     c1 = UpdatePage(A, p){RequestedParent=q}; c2 = UpdatePage(B, q){RequestedParent=r};
        c3 = UpdatePage(A, r){RequestedParent=p}
        fresh for every order of {c1, c2, c3} that keeps c1 before c3: heal;
        pull A<-B and B<-A InOrder(that order)
assert  exactly one of p, q, r has Parent == null and IsDisplaced: the one whose
        RequestedParent register has the highest Hlc; the others parented; equal at both;
        every register unchanged
```

### C-020 A requested parent deleted, purged or moved to another project (P-2, X-2)
```
setup   w = TwoSites; q root; p = CreatePage(A, P){RequestedParent=q}; settle
deleted Delete(A, q)                      -> S().Pages[p]: Parent == null, IsDisplaced
purged  Expunge(A, Of(q))                 -> same; RequestedParent register still q
moved   Move(A, q, P2)                    -> p a displaced root of P, q in P2
assert  in each, equal at both; restoring q (deleted variant) un-displaces p
```

### C-021 A key created, renamed and concurrently reused (P-3)
```
setup   w = TwoSites; P1 = CreateProject(A, "ops"); settle; cut
act     UpdateProject(A, P1){RequestedKey="infra"}; P2 = CreateProject(B, "ops"); heal; settle
assert  Key(P1) == "infra", Key(P2) == "ops" at both
reuse   cut; P3 = CreateProject(B, "ops") while P1 still holds it at B; heal; settle
assert  Key by register-Hlc order: earlier holder "ops", later "ops-2"; Rep(owner side) KeyTaken
        whose Subjects name only the suffixed project, never the holder
```

### C-022 Keys `ops`, `ops`, `ops-2` across create, rename, delete, restore (P-3)
```
setup   w = TwoSites; cut; P1 = CreateProject(A, "ops"); P2 = CreateProject(B, "ops");
        P3 = CreateProject(A, "ops-2"); register Hlcs h1 < h2 < h3
        fresh: deliver in each order of the three streams' changes
assert  Key: P1 "ops", P2 "ops-2", P3 "ops-2-2" at both
act     Delete(A, P1); settle      -> no key moves;   Restore(B, P1); settle -> no key moves
act     UpdateProject(A, P1){RequestedKey="x"}; settle
assert  P1 "x"; P2 "ops"; P3 "ops-2" at both
```

### C-023 Key allocation across delete, restore and purge (P-3, X-1)
```
setup   w = TwoSites; P1 = CreateProject(A, "ops"); Delete(A, P1); settle
act     P2 = CreateProject(B, "ops"); settle   -> Key(P2) == "ops-2" (P1 keeps its key)
act     Expunge(A, Of(P1)); settle             -> Key(P2) == "ops" at both
act     Restore(B, P1).refused(Purged); a replicated restore of P1 is NoOpPurged
```

### C-024 A merge revision arriving before one of its parents (D-3, P-4)
```
setup   w = TwoSites; p with r0; bk = TakeBackup(B); settle; cut
        r1 = AddRevision(A, p, r0); r2 = AddRevision(B, p, r0); heal; pull A<-B
        rM = AddRevision(A, p, r1){MergedFrom=[r2]}; pull B<-A    // B holds r2, r1, rM
act     B#2 = RestoreBackup(bk){Rejoin}     // r2 is now in B's retired stream held by A
        pull B#2<-A InOrder([rM.ch, r2.ch])
assert  rM Buffered(MissingDependencies {r2}) until r2 arrives, then AppliedFromBuffer;
        S(B#2).Pages[p].Content: EffectiveHeads {rM}, not in conflict, equal to S(A)
```
With three sites the same case is simpler (C merges, B pulls from C first); see Q2.

### C-025 A merge arriving where the current head differs from its first parent (P-4)
```
setup   w = TwoSites; p with r0; cut; r1 = AddRevision(A, p, r0); r2 = AddRevision(B, p, r0)
        (r2 later Hlc: current at B is r2); heal; pull A<-B
act     rM = AddRevision(A, p, r1){MergedFrom=[r2]}; pull B<-A
assert  S(B).Pages[p].Content: EffectiveHeads {rM}, CurrentRevision rM, IsInConflict false
```

### C-026 A delete concurrent with an unseen revision (P-5)
```
setup   w = TwoSites; p with r0; settle; cut
act     r1 = AddRevision(A, p, r0); Delete(B, p)         // heads seen by B: {r0}
        variants: delete Hlc below and above r1's; fresh: both delivery orders
assert  at both: IsDeleted false, IsDeleteConflicted true, CurrentRevision r1;
        Deletes == {(dHlc, {r0})}; RestoreHlc unchanged
```

### C-027 Two concurrent deletes observing different heads (P-5, R-4)
```
setup   w = TwoSites; p with r0; settle; cut
act     r1 = AddRevision(A, p, r0); r2 = AddRevision(B, p, r0); Delete(A, p); Delete(B, p)
assert  Deletes has both records {r1} and {r2} at both; IsDeleted true; not delete-conflicted
```

### C-028 A replicated revision after a delete raises the banner; keep clears it (P-5)
```
setup   w = TwoSites; p with r0; settle; cut
act     Delete(A, p); r1 = AddRevision(B, p, r0){ThroughEditor=true}  // p live at B
        heal; settle
assert  at both: IsDeleteConflicted true; RestoreHlc unchanged by r1's application
act     Restore(A, p); settle                                         // the keep action
assert  IsDeleted false, IsDeleteConflicted false at both
```
**Q3**: what a local save that is not through the editor does on a deleted page.

### C-029 A concurrent drag-reorder of a deleted page (P-5)
```
setup   w = TwoSites; p; settle; cut
act     Delete(A, p); clock * Elapse(1 s); UpdatePage(B, p){Position="z"}; heal; settle
assert  IsDeleted true at both; Position register == "z" (metadata never affects liveness)
```

### C-030 A project deleted after content was created, moved or attached within it (P-6, N-3)
```
setup   w = TwoSites; P with p0; P2 with q; settle; cut
act     one of: CreatePage(B, P) | Move(B, q, P) | AddAttachment(B, p0); and Delete(A, P)
        fresh: both delivery orders
assert  at both: S().Projects[P].IsDeleted, HasUnseenContent; equal ProjectView;
        for the move, the unseen coordinates are q's ProjectIdOrigin
act     Delete(A, P) again after settle (the confirming delete)
assert  HasUnseenContent false at both
```
**Q14**: what counts as live content.

### C-031 An attachment deleted at one site and restored at the other (P-7)
```
setup   w = TwoSites; a = AddAttachment(A, p); Delete(A, a); settle; cut
act     Restore(B, a); Delete(A, a); both Hlc orders
assert  IsDeleted == (DeletedHlc > RestoreHlc), registers each at their maximum, equal at both;
        deleting p makes a deleted too (it takes its page's liveness)
```

### C-032 A restored site receiving its own page before the peer's project (D-1, D-2)
```
setup   w = TwoSites; bk = TakeBackup(A); P = CreateProject(B); settle; p = CreatePage(A, P); settle
act     A#2 = RestoreBackup(bk){Rejoin}; pull A#2<-B InOrder([p.ch, P.ch])
assert  p Buffered(MissingDependencies {P}); after P: AppliedFromBuffer; never failed;
        S(A#2) == S(B)
```

### C-033 A seed export's cursor for the exporter's own stream (I-1, D-5)
```
setup   w = TwoSites; writes at A; settle; long enough and job A ChangeLogPruning to prune
act     sd = ExportSeed(A); Seed(sd).StartingCursors[A's stream] == A's head sequence
        C = SeedSite(sd, NewSite("C"))
assert  Step == Open (no pruned-history stop); the first pull C<-A delivers only later changes
```
Later (1B): the seed export file and the command.

### C-034 Different output hashes, and embeddings of the losing text, in both orders (G-3, D-4)
```
setup   w = TwoSites; space s active at both; p, r created at A (origin A); settle; cut
act     gA = PublishGeneration(A, r, 1, 1, cfg, ["X"]); gB = PublishGeneration(B, r, 1, 1, cfg,
        ["Y"]); PublishEmbeddings(B, gB.Generation, s)          // B's set, hash of "Y"
        fresh: pull A<-B then B<-A, and the reverse
assert  gA.Generation == gB.Generation; at both Generations[g]: OutputHash == hash("X"),
        PublishedBySiteId == A; D(B) chunks hash == hash("X"); B's set Discarded at A (step 7)
        and no vector of hash("Y") at either; Rep() GenerationOutputDiffers naming r
```

### C-035 Peer's embeddings of the winning text replayed before the generation (D-4)
```
setup   w = TwoSites; s active at both; r at A; bk = TakeBackup(A)
        g = PublishGeneration(A, r, ...); settle; e = PublishEmbeddings(B, g, s); settle
act     A#2 = RestoreBackup(bk){Rejoin}; pull A#2<-B InOrder([e, g])   // g in A's retired stream
assert  e Buffered (EmbeddingStep 9, no generation row); after g: AppliedFromBuffer;
        D(A#2).Embeddings for g's chunks have OutputHash of g; buffer empty
```
**Q7**: the buffer reason of a set waiting at step 9.

### C-036 Generation published, its log entry pruned, a site seeded, catch-up (D-4, N-4)
```
setup   w = World(A, B); s active at both; g = PublishGeneration(A, r, ...); settle
        clock * Elapse(91 d); settle; job A ChangeLogPruning      // g's change pruned at A
        cut A|B; e = PublishEmbeddings(B, g, s)
act     sd = ExportSeed(A); C = SeedSite(sd, NewSite("C")); pull C<-B
assert  e Applied at C (step 6: row from the seed, chunks from the seed); nothing buffered
```

### C-037 An embedding set for a source superseded or made lexical-only meanwhile (D-4, G-5)
```
setup   w = TwoSites; s active; r1, g1 at A; settle; cut; e = PublishEmbeddings(B, g1, s)
superseded  AddRevision(A, p, r1); heal; pull A<-B     -> e Discarded (step 4)
lexical     Move(A, p, P2) where P2 is restricted with no allowed profile of s; pull A<-B
            -> e Discarded; S(A).Sources[r1].EmbeddableIn excludes s
assert  no vectors of g1 at A; when p becomes embeddable again, job A EmbeddingReconciler
        queues r1 after the grace period (G-7)
```
**Q12**: where "has at least one chunk" comes from.

### C-038 Two sites embedding the same chunk in the same space (G-4)
```
setup   w = TwoSites; s active at both; g of r (origin A) held at both; cut
act     PublishEmbeddings(A, g, s){VectorSeed=1}; PublishEmbeddings(B, g, s){VectorSeed=2}
assert  D().Embeddings for each chunk: OriginSiteId == A, the same Vector, at both
```

### C-039 The chunking configuration changed differently at both sites (G-2, P-8)
```
setup   w = TwoSites; r; cut
act     c1 = CreateChunkingConfiguration(A, s1); c2 = CreateChunkingConfiguration(B, s2);
        SetGlobalSetting(A, Active, c1); clock * Elapse(1 s); SetGlobalSetting(B, Active, c2);
        g1 = PublishGeneration(A, r, 1, 1, c1, ...); g2 = PublishGeneration(B, r, 1, 1, c2, ...)
assert  Settings[Active] == c2 at both; Sources[r].LexicallyActiveGeneration == g2 at both
```

### C-040 A superseded revision's chunks collected at one site only (G-6)
```
setup   w = TwoSites; r1, g1; r2, g2; settle; clock * Elapse(91 d)
act     job A ChunkCollection
assert  D(A).Generations[g1].ChunksPresent false, D(B) true; S(A).Sources == S(B).Sources with
        LexicallyActiveGeneration of r2 == g2 and the same OutputHash
```

### C-041 A purge delivered before and after a late edit, restore or move (X-1, X-2)
```
setup   w = TwoSites; p (deleted for the restore variant); settle; cut
act     Expunge(A, Of(p)); at B one of: UpdatePage(B, p) | Restore(B, p) | Move(B, p, P2) |
        AddRevision(B, p, r0){"M1"}; fresh: both delivery orders
assert  PurgeSet has p at both; no row of p; B's change NoOpPurged at A and Form Stub at
        both; txt(*, "M1") empty
```

### C-042 A page moved into a project that is purged meanwhile (X-2, X-4)
```
setup   w = TwoSites; P2 with nothing; p in P; settle; cut
act     Expunge(A, Of(P2)); Move(B, p, P2); heal; settle
assert  p kept at both, ProjectId register == P2, Content.IsOrphaned; Rep().Orphaned has p
```

### C-043 The same entity purged at both sites (X-1)
```
setup   w = TwoSites; p; settle; cut
act     Expunge(A, Of(p)); Expunge(B, Of(p)); fresh: both delivery orders
assert  PurgeSet[p] equal at both: PurgedHlc the lower, its reason, actor and coordinates;
        each peer's purge delivered as Merged
```
**Q11**: the merged purge row against R-5.

### C-044 The head revision expunged (X-6, P-4)
```
setup   w = TwoSites; p: r0 -> r1; settle
act     Expunge(A, Of(r1))
assert  Revisions[r1].IsStub, Parent r0; EffectiveHeads {r0}; CurrentRevision r0 at both;
        PurgeSet[r1].Stub carries r1's edges, Hlc and coordinates
```

### C-045 A middle revision expunged (X-6, P-4)
```
setup   r0 -> r1 -> r2; act Expunge(A, Of(r1))
assert  EffectiveHeads {r2}; Revisions[r2].Parent == r1 (stub keeps the graph connected)
```

### C-046 A merge revision expunged (X-6, P-4)
```
setup   r1, r2 heads; rM merges them; act Expunge(A, Of(rM))
assert  EffectiveHeads {r1, r2}; IsInConflict true at both
```

### C-047 The observed head of a deleted page expunged (X-6, P-5)
```
setup   r0 -> r1; Delete(A, p) (heads {r1}); settle; act Expunge(A, Of(r1))
assert  EffectiveHeads {r0}, covered as an ancestor of r1: IsDeleted true at both
```

### C-048 A late revision naming an expunged revision as its parent (X-6, D-2)
```
setup   r0 -> r1; settle; cut; Expunge(A, Of(r1)); r2 = AddRevision(B, p, r1)
act     fresh: both delivery orders
assert  r2 Applied (r1 satisfied by the purge set; not in r2's scope); EffectiveHeads {r2}
```

### C-049 A peer deregistered with unacknowledged changes (K-4, K-1)
```
setup   w = TwoSites; cut; B writes 3 changes; A writes; clock * Elapse(91 d)
act     job A ChangeLogPruning      -> nothing pruned (B has not acknowledged)
        ConfigurePeer(A, B, Deregister).ok, UnreceivedChanges == 3
        job A ChangeLogPruning      -> A's old changes pruned
        heal; pull B<-A             -> ExchangeResult RefusedDeregistered (see C-077)
assert  B returns only by seeding: SeedSite(ExportSeed(A), Rebuild(B)) opens and replicates
```

### C-050 Incremental projections against a full recomputation (P-1)
```
for seed in fuzzer seeds: w = TwoSites{Seed}; random actions at random sites, random pulls,
        partitions and restores (P0-17's generators); after every action and at the end:
assert  S(x) == S'(x) for every running instance x; after settle S(A) == S(B)
```

### C-051 A rule-version change: both sites re-project and agree (P-9)
```
setup   w = TwoSites; random history; settle
act     SetBuild(A, Rules(2, min 1)); assert Rep(A), Rep(B) ProjectionsMayDiffer
        SetBuild(B, Rules(2, min 1)); settle
assert  S(A) == S'(A), S(B) == S'(B) (re-projection == recomputation); S(A) == S(B);
        ProjectionsMayDiffer false at both
```
Only partly honest: no rule version 2 exists, so the re-projection recomputes under the same
rules. See "Not expressible in phase 0".

### C-052 Identifiers never collide; independently created derived rows are one row (N-1, N-2)
```
setup   w = TwoSites; cut
act     at A and at B: 200 creations of pages, revisions, conversations; and the same
        CreatePrincipal(DirectoryUser("ad", "corp", "g1", "U")), CreateChunkingConfiguration(s1),
        CreateEmbeddingSpace(spec); heal; settle
assert  every N-1 identifier distinct (row counts == creation counts); one row each for the
        principal, configuration and space, with equal ids at both; EmbeddingSpaces[s]
        .ProbeSiteId == min(A, B) and Origin == that site's creation, at both
```

### C-053 A change stored before the row it references; a referenced row purged (N-5, D-1)
```
before  as C-032: the page is buffered, then applied; no exception from the harness
purged  q = CreatePage(A, P){RequestedParent=p}; c with a message citing r of p ("Q1")
        Expunge(A, Of(p)); settle
assert  q kept with RequestedParent register == p (same Hlc), Parent null, IsDisplaced;
        the message is redacted and its citation's QuotedText blank (X-5, X-7), nothing else
        of it changed; the purge committed
```

### C-054 A batch delivered twice; a crash mid-batch and a replay (D-7)
```
setup   w = TwoSites; 30 writes at A including revisions, messages and audit events
twice   pull B<-A {BatchSize=10, DeliverTwice=true}
assert  second deliveries SkippedSeen; S(B) equals S(B) of a fresh world pulled once
crash   pull B<-A {BatchSize=10, StopAfterApplying=5} -> PullerStopped; StartInstance(B);
        pull B<-A
assert  L(B) holds each change once; S(B) as above; Cursors[A] at head
```

### C-055 A change applied before the membership that authorised it (D-8)
```
setup   w = TwoSites; u; bk = TakeBackup(B); m = SetMember(B, ProjectMembership(P, u, Editor))
        settle; x = UpdatePage(A, p as u){Title}.ok; settle
act     B#2 = RestoreBackup(bk){Rejoin}; pull B#2<-A InOrder([x.ch, m.ch])
assert  x Applied at B#2 before m arrives (not buffered, not rejected); then m Applied
```

### C-056 An unknown operation, buffered and applied after the upgrade (D-9)
```
setup   w = TwoSites; SetBuild(B, Current{Unknown={Attachment.Create}})
act     x = AddAttachment(A, p).ch; 5 more writes at A; pull B<-A
assert  x Buffered(UnknownOperation); Received cursor past x; later writes applied;
        Rep(B) BufferedUnknown, not LostHistory, even after clock * Elapse(25 h)
act     SetBuild(B, Current); pull B<-A
assert  x AppliedFromBuffer; buffer empty
```

### C-057 A dependency that never arrives, reported after the bound (D-10)
```
setup   w = TwoSites; x = UpdatePage(A, p).ch; settle
act     DeliverForged(B, x, ExtraDependency(Page:never)) -> Buffered(MissingDependencies)
        clock * Elapse(23 h)  -> Rep(B) no LostHistory
        clock * Elapse(2 h)   -> Rep(B) LostHistory, Subjects {Page:never}
```
A forgery stands in for real lost history, which needs a lost stream (Q2).

### C-058 A second write to a revision, a message or an audit event is rejected (R-5)
```
setup   w = TwoSites; r1, a message m, an audit event e at A; settle
act     for each x in {r1, m, e}: DeliverForged(B, x.ch, OtherContent(KeepCoordinates=false))
assert  Rejected; Rep(B) ApplyFault naming the row; S(B) row unchanged
```
**Q1**: with KeepCoordinates=true, D-7 makes the forged change a replay, not a fault.

### C-059 Schema check: no count and no fact about one site on a replicated row (R-6, R-7)
```
m = Model()
assert  no column of a replicated table has Role Count or SiteFact; blob presence, a site's
        default profiles and what it indexed are columns of site-local tables only
```
Later: run again at every phase as the model grows.

### C-060 Schema check: every relation has a removed value; three removals only (R-3, K-3)
```
m = Model()
assert  every replicated table with a Relation has a RemovalColumn and RemovedValue;
        every RowRemovalDescription has Kind Purge, ActivityAuditRetention or DerivedRows
```
Later: run again at every phase.

### C-061 A stream stamped far in the future, accepted by override (T-7, K-2)
```
setup   w = World(A+30d, B); writes at A; pull B<-A (deferred); AcceptSkew(B, A)
assert  Rep(B).Lag[A] == B's wall clock - CreatedAt of the change at the watermark (not the Hlc)
act     d = Delete(A, p); settle; then daily: clock * Elapse(1 d); settle; job B Retention
assert  no purge at B before 90 d since the latest of (CreatedAt, StoredAt, Hlc physical),
        which is 30 d later than StoredAt: the removal is delayed, never hastened
```
**Q15**: what lag is reported for a stream stamped in the future.

### C-062 The same generation derived at both sites with identical output (G-1, D-7)
```
setup   w = TwoSites; r at A (origin A); cut
act     PublishGeneration(B, r, 1, 1, cfg, ["X"]); PublishGeneration(A, r, 1, 1, cfg, ["X"])
        heal; settle
assert  one row at both: OutputHash hash("X"), PublishedBySiteId A, Origin A's coordinates;
        A's publication delivered to B as Resolved; at B nothing else of the row or chunks changed
```
**Q13**: publisher and coordinates both change.

### C-063 Origin cuts over, retires a space or is restored; the peer embeds locally (G-7)
```
setup   w = TwoSites; s active at both; r at A, embedded at A; settle
act     one of: SetEmbeddingRole(A, s, prof, Retired) | cut-over to s2 | A restored from a
        backup taken before it served s; settle; clock * Elapse(grace); job B EmbeddingReconciler
assert  SiteRows[A].ServedEmbeddingSpaces excludes s at both; (r, s) in D(B)
        .DueForLocalEmbedding or embedded at B already
```
Later (2): the reconciler's real job and the backlog reported on exchanges.

### C-064 A page purged: everything gone, payloads stubs, seed clean (X-5, T-1)
```
setup   w = TwoSites; p with r0, r1 ("M1"), attachment a, g of r1 with chunks and vectors in s,
        c with a message citing r1 (quoted "M1"); Delete(A, p); settle
        clock * Elapse(91 d); settle; job A Retention       -> PurgesIssued [p]
assert  at both: no Page, Revision, Attachment, Generation of p or its sources; D(): no chunks
        or vectors of them; the citation kept with QuotedText ""; txt(*, "M1") empty;
        every change with p in its scope Form Stub; per stream sequences gap-free
act     sd = ExportSeed(B); FindText(SeedExport(sd), "M1") empty
```
Later (1B): the seed export file and blob transfer.

### C-065 An expunge redacts messages at both sites (X-7)
```
setup   w = TwoSites; c with m whose PromptSources include r of p; settle; sd = ExportSeed(A)
act     Expunge(A, Of(p)); settle
assert  S().Messages[m].IsRedacted, Content null, at both; L() m's change Form Redacted at both
```
Later (1B): the seed-export pin and its release, which phase 0 cannot observe.

### C-066 The same system role granted at both sites, then revoked once (R-3, N-2)
```
setup   w = TwoSites; u; cut
act     SetMember(A, RoleAssignment(u, SystemAdministrator, false)); same at B; heal; settle
assert  one Relations row, same id at both
act     SetMember(A, RoleAssignment(u, SystemAdministrator, true)); settle -> revoked at both
```

### C-067 An allow-list entry removed at one site while another is added (R-8, R-3)
```
setup   w = TwoSites; P restricted; prof1 allowed; settle; cut
act     SetMember(A, ProjectModelPolicyEntry(P, prof1, false));
        SetMember(B, ProjectModelPolicyEntry(P, prof2, true)); heal; settle
assert  prof1 IsAllowed false, prof2 true, at both
again   the same with ModelProfileAccessEntry(prof, u1, false) and (prof, u2, true)
```

### C-068 Schema check: no granting list register; relations have derived ids (R-8, N-2)
```
m = Model()
assert  no column with Role ListRegister and Grants; every table with a Relation has Identity
        Derived; Conversation.ProjectScope is a ListRegister without Grants
```
Later: run again at every phase.

### C-069 A restored site receives a revision's purge before it and its child (X-6, D-3, P-4)
```
setup   w = TwoSites; p with r0; bk = TakeBackup(A); r1 = AddRevision(A, p, r0);
        r2 = AddRevision(A, p, r1); settle; Expunge(B, Of(r1)); settle
act     A#2 = RestoreBackup(bk){Rejoin}; pull A#2<-B InOrder([purge r1, r1.ch, r2.ch])
assert  the purge creates r1's stub; r1's AddRevision is NoOpStub or NoOpPurged; r2 Applied;
        S(A#2).Pages[p].Content (heads, liveness) == S(B)'s
```

### C-070 Reboot a hundred days fast, time accepted (K-2, T-5)
```
setup   w = TwoSites; Delete(A, p); settle; clock * Elapse(1 d)
act     clock A Reboot(1 h, OperatingSystemSynchronised=true){WallClockError=+100 d}
        UpdatePage(A, q).ok; job A Retention; job A ChangeLogPruning
assert  nothing purged, nothing pruned
act     loop: clock * Elapse(1 d); settle; job A Retention
assert  p purged by A only once 90 d of A's running time have passed since it stored the delete
```
Later (1B): the platform clocks.

### C-071 A clock gaining fifty seconds every few minutes (T-8)
```
setup   w = World(A, B){A OperatingSystemSynchronised=false}
act     20 times: clock * Elapse(3 min); clock A JumpWallClock(+50 s);
        UpdatePage(A, p).ok; settle
assert  no write refused, nothing buffered; once the drift exceeds 60 s: Rep(A) WallClockParted
        and Rep(B) HlcAheadOfWallClock active, with the figure
```
**Q5**: which T-8 condition each site raises, and the need for the flag to be off.

### C-072 Collected generation, revision current again, re-derivation differs (G-8, G-3)
```
setup   w = TwoSites; r1 at A; g1 = PublishGeneration(A, r1, ["X"]); r2, g2; settle
        clock * Elapse(91 d); job A ChunkCollection; job B ChunkCollection
act     Expunge(A, Of(r2)); settle                 // r1 current again
        PublishGeneration(A, r1, ["X"]) -> ChunksStored true
        PublishGeneration(B, r1, ["Y"]) -> ChunksStored false
        pull B<-A
assert  ChunkSetsObtained has g1; D(B).Generations[g1].ChunksHash == hash("X")
```
Later (3): the real chunk endpoint over the protocol.

### C-073 Source deleted and restored while its origin's set is in flight (D-4, G-7)
```
setup   w = TwoSites; s active; r at A; g; settle; e = PublishEmbeddings(A, g, s)
act     Delete(B, p); pull B<-A Through(e) -> e Discarded (step 4); Restore(B, p)
        clock * Elapse(1 h + 1 min); job B EmbeddingReconciler
assert  (r, s) in D(B).DueForLocalEmbedding; PublishEmbeddings(B, g, s).ok fills it
```
Later (2): the real backlog figures and embedding job.

### C-074 A tool-chain upgrade keeps the older generation answering (G-6, P-8)
```
setup   w = TwoSites; s active; r; g1 (extractor 1) embedded at both; settle
act     g2 = PublishGeneration(A, r, 2, 1, cfg, ...); settle
assert  LexicallyActiveGeneration == g2 at both; D(x).SemanticallyActive[(r, s)] == g1
act     PublishEmbeddings(A, g2, s); settle -> SemanticallyActive == g2 where embedded
```
Later (2): vector search itself.

### C-075 Different rule versions; retention purges nothing; a peer below minimum (P-9, X-3)
```
setup   w = TwoSites; p deleted, aged, acknowledged, peers current
act     SetBuild(B, Rules(2, min 1)); job A Retention; job B Retention
assert  no purge at either; Rep() ProjectionsMayDiffer at both
act     SetBuild(B, Rules(2, min 2)); pull B<-A
assert  RefusedRuleVersion; Rep(B) PeerBelowMinimumRuleVersion
```
The divergence itself (deleted at one site, delete-conflicted at the other) cannot be built
(see "Not expressible in phase 0"). Later (3): the real handshake.

### C-076 A set before its space row; a set for a space not served (D-4)
```
before  bk = TakeBackup(A); s = CreateEmbeddingSpace(A); SetEmbeddingRole(A and B, s, Active)
        e = PublishEmbeddings(B, g, s); settle; A#2 = RestoreBackup(bk){Rejoin}
        pull A#2<-B InOrder([e, s.ch]) -> e Buffered (EmbeddingStep 2), then applied
unserved  s2 served by B only; e2 = PublishEmbeddings(B, g, s2); pull A<-B -> e2 Discarded
```

### C-077 A deregistered peer that keeps running (K-4, I-8)
```
act     ConfigurePeer(A, B, Deregister); pull B<-A
assert  RefusedDeregistered; R(B).ReadOnly == DeregisteredByPeer; Rep(B) DeregisteredByPeer;
        UpdatePage(B, p).refused(ReadOnly)
```
Later (3): the refusal over the real protocol.

### C-078 A conversation deleted while a message is sent in it (X-8, X-2)
```
setup   w = TwoSites; c owned by u at A; settle; cut
act     DeleteConversation(A as u, c); m = AddMessage(B as u, c, User, "M2"); fresh: both orders
assert  no Conversation or Message of c at both; PurgeSet[c] Reason OwnerDelete, ActorId null;
        m's change NoOpPurged at A, Form Stub at both; txt(*, "M2") empty
```

### C-079 A restored site receives a conversation's purge before its creation (X-8, X-1, D-2)
```
setup   w = TwoSites; bk = TakeBackup(A); c, messages at A; settle; DeleteConversation(B, c)
act     A#2 = RestoreBackup(bk){Rejoin}; pull A#2<-B InOrder([purge, c.ch, messages])
assert  no row of c ever stored at A#2; the late changes NoOpStub or NoOpPurged; Form Stub
```

### C-080 A conversation purged, with a buffered change for it (X-8, X-5)
```
setup   w = TwoSites; c with messages ("M3"); SetBuild(B, Current{Unknown={Message.Create}})
        x = AddMessage(A, c, "M3x"); pull B<-A        // x Buffered(UnknownOperation)
act     DeleteConversation(A, c); pull B<-A
assert  x left the buffer as a stub; no row of c or its messages or citations at both;
        their changes Form Stub, sequences gap-free; txt(*, "M3") empty;
        FindText(SeedExport(ExportSeed(B)), "M3") empty
```
Later (2): the conversation layer of the portal.

### C-081 A request to purge every conversation of a principal (X-8, X-4, X-7)
```
setup   w = TwoSites; u; c1, c2 at A; settle; cut; c3 = CreateConversation(B as u)
act     Expunge(A, ConversationsOf(u)).Purged == [c1, c2]; heal; settle
assert  c1, c2 purged (Expunged) at both; c3 kept at both;
        Rep(A) and Rep(B).ConversationsFlaggedForFurtherRequest == {c3}
```
**Q4**: the rules do not say from which replicated rows each site derives the flag.

### C-082 A purge applied while an answer is generated; a question from an old view (X-8, X-2)
```
setup   w = TwoSites; c at A; q = AddMessage(A, c, User); settle
act     DeleteConversation(B, c); pull A<-B
        AddMessage(A, c, Assistant){InReplyTo=q}.refused(Purged)   // the answer finishing late
        AddMessage(A, c, User).refused(Purged)                     // the old view's question
race    Race(AddMessage(A, c, Assistant), pull A<-B Through(purge)) x100: answer refused or
        removed with c
assert  nothing of c at either site; L(A) has no message change of c that is not a stub
```
Later (2): cancelling the generation in flight.

### C-083 An answer after its conversation's purge, its question never received (X-2, D-1, D-10)
```
setup   w = TwoSites; c; settle; cut; DeleteConversation(B, c)
        q = AddMessage(A, c, User); m = AddMessage(A, c, Assistant){InReplyTo=q}
act     heal; pull B<-A
assert  q and m NoOpPurged at once; neither Buffered; clock * Elapse(25 h); Rep(B) no LostHistory
```
**Q8**: reading of "whose question was never received".

### C-084 A restored site meets a stub before the purge that caused it (X-2, X-1)
```
setup   w = TwoSites; p created at A; bk = TakeBackup(A); r1 = AddRevision(A, p); settle
        Expunge(B, Of(p)); settle                     // B stubbed r1's change
act     A#2 = RestoreBackup(bk){Rejoin}; pull A#2<-B InOrder([r1.ch, purge])
assert  r1 delivered as a stub: NoOpStub; then the purge removes p at A#2; S(A#2) == S(B)
```

### C-085 A purge replayed from the peer's copy of the site's own retired stream (X-2, X-5, X-1)
```
setup   w = TwoSites; p created at A; bk = TakeBackup(A); x = Expunge(A, Of(p)).ch; settle
act     A#2 = RestoreBackup(bk){Rejoin}; settle          // A#2 holds p from the backup
assert  L(B) x Form Whole while p's other changes are Stub; x Applied at A#2; p gone at A#2
```

### C-087 A generation and an embedding set for a page purged meanwhile (X-9, X-2, D-4)
```
setup   w = TwoSites; s active; r of p at A; settle; cut
act     Expunge(B, Of(p)); g = PublishGeneration(A, r); e = PublishEmbeddings(A, g, s);
        heal; pull B<-A
assert  g and e NoOpPurged; neither Buffered; L(B) both Form Stub with BlobHashes empty;
        DeliveryReport.BlobsFetched has no vector blob
```
Later (1A): that the collector does not keep the vector blob.

### C-088 A revision buffered for a missing parent when its page is purged (X-5, D-5)
```
setup   w = TwoSites; p; bk = TakeBackup(B); r1 = AddRevision(B, p); settle
        r2 = AddRevision(A, p, r1); x = Expunge(A, Of(p)).ch; settle
act     B#2 = RestoreBackup(bk){Rejoin}; pull B#2<-A Through(r2.ch)
assert  r2 Buffered(MissingDependencies {r1})
act     pull B#2<-A Through(x)
assert  r2 left the buffer as a stub; R(B#2).Buffer empty; Cursors[A].Applied == x.Sequence
```

### C-089 An audit event and a label assignment after the purge (X-9)
```
setup   w = TwoSites; p; l; settle; cut
act     Expunge(A, Of(p)); WriteAuditEvent(B, Activity, "viewed"){Target=p};
        SetMember(B, LabelAssignment(l, p, true)); heal; settle
assert  the audit event in AuditEvents at both; the label assignment NoOpPurged at A,
        removed at B; no Relations row for (l, p)
```

### C-090 Schema check: every change type has a purge scope; every stub is marked (X-9, X-2)
```
m = Model()
assert  every change type the product writes has a ChangeTypeDescription with a ScopeRow;
        Change has a StubFlag column; and in any run, every L(x) row of Form Stub has IsStub
```
Later: run again at every phase.

### C-091 Retention at one site, expunge at the other (X-1, X-7)
```
setup   w = TwoSites; p deleted; c with m drawing on r of p; aged; settle
act     job A Retention -> [p]; cut immediately; Expunge(B, Of(p)); heal; settle
assert  PurgeSet[p] equal at both: lower PurgedHlc with its reason, Expunged with B's details;
        m redacted at both
```
Later (1B, and 1A for the collector): the same blobs condemned.

### C-092 Owner's delete at one site, administrator's expunge at the other (X-1, X-8)
```
setup   w = TwoSites; c of u; settle; cut
act     DeleteConversation(A as u, c); Expunge(B, Of(c)); both Hlc orders
assert  PurgeSet[c] equal at both, Expunged, PurgedHlc the lower of the two
```

### C-093 A message that drew on an expunged source arrives after the expunge (X-7, X-5)
```
setup   w = TwoSites; p with r; c; settle; cut
act     Expunge(A, Of(p)); m = AddMessage(B, c, Assistant){PromptSources=[r,p],
        Citations=[(r, p, g, 0, "Q2")]}; heal; settle
assert  at both: Messages[m].IsRedacted, its citation QuotedText ""; L() m Form Redacted;
        txt(*, "Q2") empty
restored  the same at A#2 restored from a backup before m, replaying the purge first
```

### C-094 An editor saving into a purged page; an embedding job for a purged source (X-2)
```
setup   w = TwoSites; p with r, g; Expunge(A, Of(p))
act     AddRevision(A, p, r).refused(Purged); PublishEmbeddings(A, g, s).refused(Purged)
assert  L(A) gains nothing; a refusal is an outcome (no exception)
```
Later (2): that the job is recorded as finished and not retried.

### C-095 A local writer raced against applying a purge (X-2)
```
Race(prepare: fresh p at A and B; cut; Expunge(B, Of(p)); heal,
     First = AddRevision(A, p, r){"M4"}, Second = pull A<-B Through(purge)) x100
verify  S(A) no row of p; txt(A, "M4") empty; the write refused or its change Form Stub
```
On SQLite the scheduler interleaves at transaction boundaries; the read-committed window is
shown on PostgreSQL (P0-19).

### C-096 A purge with a removal version the receiver does not implement (D-9, D-10, X-8)
```
setup   w = TwoSites; SetBuild(A, Current{RemovalVersions={Conversation: 2}}); c; settle
act     x = DeleteConversation(A, c).ch; pull B<-A -> x Buffered(UnknownOperation)
        m = AddMessage(B, c, User).ok; clock * Elapse(25 h)
assert  Rep(B) BufferedUnknown, no LostHistory
act     SetBuild(B, Current{RemovalVersions={Conversation: 2}}); settle
assert  x applied whole; c and m gone at both; m's change NoOpPurged at A
```

### C-097 Quoted text and redaction are the only changes to a referring row (N-5, X-5)
```
setup   q with RequestedParent p; c with m1 citing r of p (expunge variant) and m2 (retention)
act     before = S(A); purge p (Expunge, or retention); after = S(A)
assert  every row of before not in p's purge equals after, except Citations.QuotedText ("")
        and, for the expunge, IsRedacted / Content of messages drawing on p
```

### C-098 A replicated revision applied while an expunge of its page runs (X-2)
```
Race(prepare: fresh p; cut; x = AddRevision(B, p){"M5"}; heal,
     First = pull A<-B Through(x), Second = Expunge(A, Of(p))) x100
verify  S(A) no row of p; txt(A, "M5") empty (rows and payloads); x Form Stub at A
```

### C-099 A page purged at one site, one of its revisions at the other (X-6, X-5, X-1)
```
setup   r0 -> r1; settle; cut; Expunge(A, Of(p)); Expunge(B, Of(r1)); fresh: both orders
assert  PurgeSet has p and r1 at both; Revisions has no stub of r1 at either
```

### C-100 A project expunged (X-4, X-7)
```
setup   P with p1, p2; c with m drawing on r of p1; settle; cut
act     Move(B, p2, P2); Expunge(A, Of(P)).Purged == [p1, p2, P] (pages first); heal; settle
assert  p1, p2, P purged and Expunged at both (p2 though moved at B); m redacted at both
```

### C-101 A change waiting for an entity whose purge is buffered as unknown (D-9, D-10)
```
setup   w = TwoSites; SetBuild(A, Current{RemovalVersions={PageRevision: 2}}); p with r0; cut
        r1 = AddRevision(A, p, r0); Expunge(A, Of(r1)); r2 = AddRevision(A, p, r1); heal
act     pull B<-A           // r1 arrives as a stub, the purge Buffered(UnknownOperation)
assert  r2 Buffered with WaitingForPurge == the purge; clock * Elapse(25 h);
        Rep(B) WaitingForUnknownPurge, no LostHistory
act     SetBuild(B, Current{RemovalVersions={PageRevision: 2}}); pull B<-A
assert  purge applied (r1 stub created), r2 applied; buffer empty
```

### C-102 A page orphaned by its project's purge (X-2, X-9, X-4)
```
setup   as C-042: p orphaned in P2 at both
act     UpdatePage(B, p){Title}; AddRevision(B, p, ..); PublishGeneration(B, r); settle
        SetMember(B, ProjectMembership(P2, u, Editor)) made before B received the purge
assert  edits and derived data applied at both; the membership NoOpPurged at A, removed at B
```

### C-103 A cited source purged by retention (X-5)
```
setup   c with m citing r of p, quoted "Q3"; Delete(A, p); aged; settle; job A Retention; settle
assert  at both: Citations QuotedText "", m not redacted; txt(*, "Q3") empty (row and payload)
```

### C-104 A delete acknowledged, then a partition in which the peer restores (X-3, X-1)
```
setup   w = TwoSites; Delete(A, p); settle; cut
act     Restore(B, p); UpdatePage(B, p); clock * Elapse(91 d); job A Retention -> nothing
        (B not current); heal; settle; job A Retention -> nothing (p live)
isolated  A#2 = RestoreBackup(bk) (no Rejoin), p deleted and aged in the backup:
          job A#2 Retention -> nothing (its peer is not current)
```

### C-105 An answer and a replicated message raced against expunge and retention (X-2, X-5, X-7)
```
Race(First = AddMessage(A, c, Assistant){Citations=[(r, p, g, 0, "Q4")]},
     Second = pull A<-B Through(B's expunge of p)) x100
Race(First = pull A<-B Through(B's message citing p), Second = Expunge(A, Of(p))) x100
the same two with retention: p deleted and aged, Second = job A Retention
verify  txt(A, "Q4") empty; every message citing p redacted (expunge) or blank (retention)
```
Later (2): the assistant's own pipeline.

### C-106 Sets left behind by an upgrade or a seed; chunks no site can supply (D-4, G-6, G-8)
```
upgrade  cut; e1 = PublishEmbeddings(A, g1, s); g2 (extractor 2) published and embedded at B;
         heal; pull B<-A -> e1 Discarded (step 5)
seed     C = SeedSite(ExportSeed(B)); pull C<-A Through(e1) -> Discarded (step 8)
no chunks  g published by A, its chunks held nowhere (collected, re-derivations differ):
         Rep() NoChunksWithRecordedHash; e buffered at step 9; g3 (tool chain raised) published
assert  e Discarded once g3 is published and embedded; buffers empty; Applied == head
```

### C-107 Two profiles of one space, one allowed, the allowed one retired (G-5)
```
setup   s; prof1, prof2 embedding profiles of s; P restricted, allows prof1 only; r in P
        SetEmbeddingRole(A, s, prof2, Active); SetEmbeddingRole(B, s, prof1, Active)
assert  Sources[r].EmbeddableIn has s; job A EmbeddingReconciler never queues r at A;
        job B EmbeddingReconciler queues it at B (after the grace period if not origin)
act     UpdateModelProfile(A, prof1){IsRetired=true}; settle
assert  EmbeddableIn excludes s at both; reconcilers remove r's vectors and queue nothing
external  CreateEmbeddingSpace(External, "https://x") has an id unlike any built-in space
```
Later (2): that the router never sends the text.

### C-108 Project deleted with a change buffered, after retiring an incarnation (P-6, I-7)
```
buffered  SetBuild(B, Current{Unknown={Attachment.Create}}); AddAttachment(A, other);
          p = CreatePage(A, P); pull B<-A; Delete(B, P)   // ObservedAbove lists p
          settle -> HasUnseenContent false at both
retired   A#2 = RestoreBackup(bk){Rejoin}; settle; Delete(A#2, P2)
          -> ObservedWatermarks names A's retired incarnation; HasUnseenContent false
later     cut; CreatePage(B, P2); heal; settle -> HasUnseenContent true at both;
          Delete(A#2, P2) again -> false
```

### C-109 A seed taken while a change is buffered at the exporter (D-7, R-5)
```
setup   w = TwoSites; SetBuild(A, Current{Unknown={Label.Create}}); x = CreateLabel(B);
        then a revision, a message, an audit event at B; pull A<-B   // x buffered at A
act     C = SeedSite(ExportSeed(A), NewSite("C")); settle
assert  the later three delivered to C as SkippedReplay; C's Cursors[B].Applied == head
act     DeliverForged(C, revision.ch, OtherContent(KeepCoordinates=false)) -> Rejected
```
Later (1B): the seed command. **Q1** applies to KeepCoordinates=true.

### C-110 A local creation or move raced against an expunge of the project (X-2, X-4)
```
Race(First = CreatePage(A, P), Second = Expunge(A, Of(P))) x100
Race(First = Move(A, q, P), Second = Expunge(A, Of(P))) x100
verify  the write refused, or its page among Expunge's Purged; Rep(A).Orphaned empty
```

### C-111 A backup at sequence 100 restored while the peer holds later changes (I-9, I-1)
```
setup   w = TwoSites; A writes to seq 100; bk; A writes 101..120; settle
act     A#2 = RestoreBackup(bk){Rejoin}       -> Step WaitingForBreakGlassPasswords
        SetCredential(A#2, breakglass){Password}.ok; settle
assert  L(A#2): the credential-reset audit event and the password change are in A#2's new
        incarnation; no change of A#2 in the old incarnation above 100; no coordinates name
        two different changes across L(A#2) and L(B)
```
Later (1A): the restore command and the console.

### C-112 The same generation published at both sites, identical and differing (D-7, G-3, N-3)
```
identical  as C-062; differing as C-034; each in both arrival orders
seed       B publishes g; C = SeedSite(ExportSeed(B)); A's publication of g reaches C
assert  no publication Rejected (Resolved); at every site the same OutputHash and
        PublishedBySiteId (the origin's)
```

## Rule questions

Places where a rule, or the rules together, leave a case's outcome open. None is resolved here;
each says which reading the coverage above follows.

- **Q1. Same coordinates, other content (D-7; C-058, C-109).** D-7 judges in order: case 1, a row
  present with the same origin coordinates, is skipped; case 3 rejects a random-id row "named with
  other coordinates or other content". A change with the same coordinates and other content meets
  case 1 first and is skipped, which makes "or other content" unreachable. Readings: case 1
  compares coordinates only (the forged write is silently skipped); or case 1 also requires equal
  content (it is a fault). Coverage uses forgeries with new coordinates, which both readings reject.
- **Q2. Does a responder serve a third site's stream?** The peer protocol pulls "every incarnation
  it knows" from the peer, and I-7 has the peer serve the puller's own retired streams, which is
  relaying; the replication document says transitive forwarding is not implemented. In a world of
  three sites, a dependency held only by the third site either arrives through the second or never
  does (C-024, C-055, C-057 are simpler with three sites). Coverage stays with two sites and builds
  cross-stream order from restores.
- **Q3. A local save not through the editor on a deleted page (P-5; C-028).** Only a save "made
  through the UI on an entity the user can see is deleted or conflicted" writes `RestoreHlc`. A save
  through the API, or `content restore --before`, on a deleted page then adds a revision no delete
  covers, so the page becomes delete-conflicted rather than live. Readings: intended; or every local
  save by a user who sees the state restores. The contract has `AddRevision.ThroughEditor`; coverage
  uses only `true`.
- **Q4. The flag for a further request (X-8; C-081).** "Flagged at both sites", but the request is
  not a replicated entity and no rule says from which replicated rows a site derives the flag: by a
  replicated audit event of the request and conversations of that principal not covered by it (which
  needs coverage like P-6's watermarks, or every later conversation is flagged), or by something
  else. Coverage asserts the flag at both sites without a mechanism.
- **Q5. Which drift alert fires where (T-8; C-071).** At the site whose clock gains, its own HLC
  follows its wall clock, so only "the wall clock has parted from the monotonic clock since last
  corroborated" can fire; if the operating system's synchronised flag counts as corroboration, as it
  does for T-5, a site whose flag stays on never raises it. At the peer, "an HLC it receives is
  ahead of its wall clock" fires. Coverage sets the flag off at the gaining site.
- **Q6. Does running time count suspend? (K-2.)** The counter "advances only from the
  suspend-counting monotonic clock while the service runs"; a suspended service is neither running
  nor switched off. No phase 0 case depends on it; `ClockStep.Suspend` needs an answer before the
  harness can implement it.
- **Q7. The buffer reason of an embedding set waiting at D-4 step 9 (C-035, C-106).** The reasons
  are missing dependencies, unknown operation and clock skew. A set waiting for the chunks of the
  lexically active generation, whose row exists, has no missing dependency. If recorded as
  `MissingDependencies`, D-10 reports a slow derivation as lost history after 24 hours. Coverage
  observes `BufferEntry.EmbeddingStep` and asserts no reason.
- **Q8. "Whose question was never received" (C-083).** Reading followed: the question arrives as a
  no-op, so its row never exists, and the answer must not wait for it. The other reading, the
  question's change absent altogether, would need a forgery that drops a change from a stream.
- **Q9. "Delivered in reverse order" (C-013).** One stream is always applied in sequence order
  (T-1, D-7), so reverse order can only be across origins. Coverage follows that.
- **Q10. Can retention purge a deleted attachment? (X-3, X-6.)** X-3's first condition names P-7,
  attachment liveness; X-6 says only an expunge purges a single attachment and retention purges
  whole pages and documents. `PurgeRecord` in Core leaves this open. No phase 0 case runs retention
  on an attachment alone.
- **Q11. Purge records are immutable, and they merge (R-5, X-1).** R-5 lists purge records as
  history, never modified except as X-5, X-6 and X-8 define; X-1 requires the row's `PurgedHlc`,
  reason, actor, coordinates and `Expunged` to change as later purges merge (C-043, C-091, C-092,
  C-099). Readings: X-1 is a missing exception in R-5; or the stored row is per purge and the merged
  row a projection. Coverage observes the merged row.
- **Q12. "Has at least one chunk" at every site (G-5, G-6, R-6).** G-5 is a predicate over
  replicated rows, but chunks are kept by a site-local predicate and R-6 forbids replicating a
  count. The contract exposes `GenerationView.HasChunks`, a flag; where it comes from is open.
- **Q13. "Changes nothing but the recorded publisher" (C-062, D-7, N-3).** D-7 case 2 says that
  where the content was identical "only the coordinates can change", and N-3 that both sites record
  the winner's coordinates; C-062 names the publisher. Coverage asserts that both change, and
  nothing else.
- **Q14. "Live content" in P-6 (C-030, C-108).** A revision, version or attachment counts by its own
  creation coordinates, but has no liveness of its own. Reading followed: it counts while its page
  or document is live.
- **Q15. Lag from a clock in the future (C-061).** Lag is "now minus `CreatedAt`" (T-7 forbids the
  HLC), which is negative for an accepted stream stamped thirty days ahead. The rules do not say
  what is reported. Coverage asserts only that lag is computed from `CreatedAt`.

## Data model against the rules

- **Delete records lack their coordinates and their age inputs (X-3, K-2, K-1, N-4).** X-3 needs
  every peer's applied watermark to have passed the latest delete record, so the record needs its
  coordinates; K-2 needs, for that record, the origin's `CreatedAt`, the deciding site's `StoredAt`
  and its running-time reading at storage. The `Deletes` elements of `Page`, `Document` and
  `Project` hold an HLC and observed heads or watermarks only, and `Attachment.DeletedHlc` is a bare
  register. The values exist only on the `Change` row, which K-1 may prune at the same age, and N-4
  says no rule needs the log. `StoredAt` and the running-time reading are site-local (R-7), so they
  need a site-local table, with seeded rows counted as stored at the import.
- **Activity audit events lack their age inputs (K-3, K-2).** `AuditEvent` has `CreatedAt` only.
- **Incarnation candidates have nowhere to live (I-4, I-5).** The rules pick the current incarnation
  among candidates by `(CurrentIncarnationHlc, IncarnationId)` and retire the others with fences;
  `Site` holds a single `CurrentIncarnation` and `CurrentIncarnationHlc`, and `ReplicationCursor`
  no adoption HLC. A concurrent restore's candidate is lost if the `Site` row is a register.
- **The last corroboration is not recorded (T-8).** "Since the wall clock was last corroborated"
  needs the wall and monotonic readings at that moment; `SiteCounter` keeps the boot and reading at
  the last stamp only.
- **A generation's having chunks (G-5, Q12).** `DerivationGeneration` has no such field.
- **No buffer reason for D-4 step 9 (Q7).** `BufferedChange.Reason` has three values.
- **What a stub keeps (X-2).** X-2 lists the identifier, coordinates, HLC, entity type, entity,
  purge scope, operation and graph fields. `Change` also has `CreatedAt`, `ActorId`,
  `Dependencies`, `StoredAt` and `StoredRunTime`; whether a stub keeps them is unstated, though lag
  reads `CreatedAt` at the watermark, which may be a stub.
- **Purge columns (D-9).** The notes say a `Purge` carries its removal version and root, but neither
  is in `Change`'s columns. A receiver that does not implement the version must still read it, so it
  cannot depend on understanding the payload.
- **Coordinates on every row (N-3).** The tables list origin coordinates only on `PurgedEntity` and
  as `ProjectIdOrigin`. `Embedding` keeps `OriginSiteId` only, `Chunk` nothing.
- **Rows keyed by an owner (N-2, D-7).** `ProjectModelPolicy` (by project), `ModelProfileAccess` (by
  profile), `LocalCredential` (by principal), global `Setting` (by key) and `Site` are neither
  random (N-1) nor in N-2's list, yet two sites can create one independently (the first policy write
  or setting at both during a partition). Which case of D-7 applies is unstated.
- **One clock for a conversation's fields (R-2).** `Conversation` has a single `UpdatedHlc` over
  `Title`, `ProjectScope` and `LastModelProfileId`. Sending a message writes the last, so a rename
  at one site is lost to a message sent at the other.
- **Stub fields of a revision (X-6).** `PageRevision`'s note keeps identifier, edges and HLC; X-6
  also keeps the owning entity and the origin coordinates. `DocumentVersion`'s note leaves
  `MediaType`, `SizeBytes` and `CreatedAt` unstated in a stub.
- **`Document.Deletes`** is "a grow-only set" with no element shape.
- **The conversations-of request (X-8, Q4)** and its flag are recorded nowhere.
- **Head sequences reported by the peer (X-3)** are needed by the retention job, which runs apart
  from the pull; `ReplicationPeer` does not keep them.
- **Ordering of tool-chain versions (P-8).** `ExtractorVersion` and `ChunkerVersion` have no type.
  The contract uses integers.
- **Identifier width.** `ChunkingConfiguration`, `DerivationGeneration` and `Chunk` identifiers are
  full SHA-256 values in the data model; directory principals are "UUID v5-style". Core's
  `EntityId` is 128 bits for every row, so derived identifiers would be truncated hashes. The type
  of `Site.Id`, and the order "lowest site id" means, are unstated; Core uses a 128-bit identifier
  ordered by its big-endian bytes.
## The phase column

- **C-086 could start in phase 0.** Its X-2 half (the late attachment change is stored as a stub,
  names no blob, is not buffered, and `DeliveryReport.BlobsFetched` shows no fetch) needs nothing
  from phase 1A; only "not kept live by it" needs the collector. Suggested cell: `0, 1A, 3`.
- **C-018, C-113 and C-114** need the blob collector, pins and a real backup: `1A` is right.
- **C-091 names the collector.** "Condemn the same blobs" needs the collector of phase 1A, but its
  later phase is `1B`. Suggested cell: `0, 1A, 1B`.
- **C-065** releases a seed-export pin, which phase 0 cannot observe; its `1B` covers that.

## Not expressible in phase 0

- **C-051, in part.** Re-projection under a changed rule needs a second rule version, and none
  exists (decision 3 keeps the version at 1). The harness may not supply a variant rule, since it
  implements none. What can be shown: the version exchange, the suspended equality claim, and that
  the re-projection equals the full recomputation under the same rules. The case's point, two sites
  agreeing after a real change, waits for the first real rule change.
- **C-075, in part.** "An entity one computes as deleted and the other as delete-conflicted" needs
  two implementations of P-5; with one, equal inputs give equal projections. What can be shown:
  retention issues nothing while the declared versions differ, and the refusal below the minimum.
- **Honest only on PostgreSQL.** C-001, C-095, C-098, C-105 and C-110 run on SQLite, but its single
  writer serialises whole transactions, so the windows they guard (allocation against commit, a
  purge between check and commit at read committed) exist only on PostgreSQL, in P0-19.
- **Honest only as far as the description is derived.** C-059, C-060, C-068 and C-090 assert over
  `Model()`. They prove something only if the description is read from the EF Core model and the
  handlers' registrations, not maintained by hand beside them.
