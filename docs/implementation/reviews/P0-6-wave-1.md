# P0-6, first wave of specification tests: review record

**State: in progress.** The tests of the groups of P0-8, P0-9 and P0-10, each written by its own
author (Opus, high) from the documents and the frozen contract, before any implementation. This
file is the lead's working record until the wave merges.

## Group P0-10: skew deferral, the override, the drift alert

Commit `07ba9ac` on `feature/p0-6-spec-p0-10`. Three files, 3 case tests and 22 rule tests
attached to the cases C-002, C-004 and C-071. From a clean state every check passes; 33 tests are
skipped as pending and nothing else is skipped.

The rule tests go where the cases do not: exactly at the bound and one millisecond past it; each
side of the "later of" in the reference time; the retry without an override; a deferred stream's
later changes; a no-op and a stub stamped ahead; the skew check against the check for an unknown
operation and against the judgement of an embedding set; what the override does and does not
alter; each condition of the drift alert at its bound, its clearing, and the blind spot.

### Readings the author had to choose, and the lead's rulings

The rules go into the documents in a pull request of their own, with those of the other groups.

| No. | Open point | Ruling |
|-----|------------|--------|
| 1 | When the alert of T-4 clears. | It stands while a change of that origin is deferred for skew, and clears when none is. As the author read it. |
| 2 | Whether the first condition of T-8 latches. | It does not. It stands while the condition holds now. As the author read it. |
| 3 | Whether a change that never moved the clock (deferred for skew, a no-op, a stub) raises the first condition of T-8. The author asserted neither way. | It does not. The first condition is about the site's own HLC, which every accepted change has already moved (T-3). A deferred change is reported by T-4's alert, and a no-op or a stub raises nothing. T-8 is reworded to say "its own HLC", naming the origin whose change carried it there, or the site itself. |
| 4 | What the alert names. | The origin site. As the author read it. |
| 5 | The figures. | The dashboard always shows both figures, whatever their size: the site's HLC less its wall clock, and how far the wall clock has parted since the last corroboration. An alert carries the figure of its own condition. |
| 6 | What the override does with a deferred change of an unknown type. | The override passes the skew check and nothing else; judgement continues, so such a change waits as unknown. As the author read it. |
| 7 | Whether the wall clock "parting" counts in both directions. Not asserted. | Both directions. A wall clock that falls behind is drift too, and nothing is refused on this alert. |
| 8 | Whether the bounds are inclusive. | "More than the bound" defers; exactly the bound is accepted. "Agrees within the bound" includes the bound. |

**The override does not last, and that is intended.** The author pinned it with a test and asked.
The override accepts what is deferred; it is not a standing exemption for the origin. While the
origin's clock still runs ahead, a later change more than the bound past the receiver's reference
time is deferred again. The remedy is to correct the origin's clock: its HLC then continues from
its last value (T-5), and its changes stay within the bound of the receiver, which the override
brought up to it. T-6 will say so.

### Differences from the coverage sketch

Two, neither changing an outcome: the sketch of C-071 misstates how far ahead each change is; the
sketch of C-004 pulls after the override, though the override applies the changes itself.

### Adversarial review

The reviewer worked the clocks and HLCs of every test by hand. **No test would fail on a correct
engine; each boundary test lands on the side its name says; no assertion goes beyond a rule.** It
asked for four additions, each closing a hole a wrong implementation would pass through, and
corrected three of the lead's rulings. All accepted.

| Finding | What was done |
|---------|---------------|
| **M1.** Nothing tested the skew check against the dependency check (the second and fourth steps of D-7). | A theory with a forged extra dependency: ninety seconds ahead it is buffered for skew and does not move the clock; fifty seconds ahead it is buffered for the dependency and has moved it. |
| **M2.** Ruling 3 was asserted nowhere. | The alert for an HLC ahead is asserted absent while a change is deferred, and after a stub. |
| **M3.** Parting in both directions was untested. | Asserted in the test of a backward jump. |
| **M4.** Whether the alert for a parted clock clears without a corroboration was not ruled. | Ruled: it stands while it holds now, as the other condition does. A test added. |
| **Ruling 4** needed a definition: after the override the receiver's last HLC is its own audit event, yet the alert must name the origin. | The alert names the origin of the received change that last carried the site's clock ahead of its wall clock, which the site remembers, or the site itself when its own stamping put it there. |
| **Ruling 5** promised more than the contract shows. | Limited to the figure of the first condition on the dashboard; the other is carried by its alert. |
| **Ruling 9** contradicts the replication document, which says the override "is run once". | That sentence is amended with the rules. |
| An open reading nobody had noticed: whether an exchange that is only a handshake judges the buffer again. | It does: the buffer is judged again in every exchange. |

### After the fix round

Commit `8b5fb14`. The additions are in, with three more tests for points the reviewer had listed
as minor. Three tests moved to cases of the packages at which they can first pass (C-041 and
C-084 for the purge, C-076 for the embedding set).

**The author found something neither the lead nor the reviewer had.** Seven of its tests ended
with the helper that checks convergence by comparing projections with their full recomputation.
Projections arrive with P0-12, so none of those tests could have passed at P0-10. They now end
by comparing registers, which is what "no row ends with different HLCs" needs. The same applies
to every group before P0-12, and to the example test for C-013 in the frozen support library.

**Ruling.** Tests of the packages before P0-12 assert convergence on registers. That projections
equal their recomputation is asserted from P0-12 on, and after every random run by the fuzzer.
The example for C-013 is corrected by a test author in a pull request of its own; the other two
groups of this wave check their own tests.

### Second pass

The second pass found everything closed except one new test, which could not tell a reference
time carried by the receiver's own write from one carried by a received change, since both were
at the same instant; it is corrected by making the receiver's own write later. One gap is recorded
and not closed: two origin streams at one receiver, one deferred for skew and one not, needs a
retired incarnation, and is left to the group of P0-11. One point goes to the contract's comments:
a forged change with an extra dependency keeps the original's HLC, which the contract says only by
calling it "the same change".

## Group P0-8: identity, commit order, the clock guard

Commit `28f3184` on `feature/p0-6-spec-p0-8`. Seven files. Case tests for C-001 (two races, of
100 repetitions each), C-003, C-005 and C-052, and rule tests for T-1, T-2, T-3, T-7, N-3, N-4,
N-5 and R-6 attached to cases of this and of later groups. From a clean state every check passes;
46 tests are skipped as pending and nothing else is skipped.

### Readings the author had to choose, and the lead's rulings

| No. | Open point | Ruling |
|-----|------------|--------|
| 1 | I-1 says a new incarnation "starts at sequence 0"; is the first change numbered 0 or 1? The test accepts either. | **1.** Zero means "none": a watermark of zero is nothing applied, a fence of zero is nothing accepted. I-1 will say so, and the test is tightened. |
| 2 | Whether the write that first names a pair is the creation of its relation row. | Yes. As the author read it. |
| 3 | How a site leaves the read-only state of the clock guard. The author assumed a reboot whose time is corroborated clears it. | The guard is judged at each write; it is not a latched state. A site refuses while its wall clock is ahead beyond the bound, and writes again once the clock is put right or once a time is accepted after a reboot. T-5 will say so. |
| 4 | Which side of an exchange is corroborated by it. | Both. The request carries the puller's clock and the answer the responder's; each side sees the other's and either may be corroborated. |
| 5 | **A time that awaits corroboration.** The author's test says the operating system's flag is read at a reboot and never again, so that setting it while the site runs changes nothing. Taken that far, a site that starts before its clock is synchronised, with no peer in reach, would refuse writes until its next reboot. | **The lead's own earlier wording was too strong, and is corrected.** While a time awaits corroboration the site looks again at every write and every exchange, at the flag as well as at the peer. Once a time is accepted, the flag is not read again until the next reboot: it is not a standing corroboration for the readings of T-8. The test is corrected to say exactly that. |
| 6 | A site idle for longer than the bound that reboots briefly, without a synchronised clock, needs corroboration, since its wall clock is far ahead of its last HLC. The author asserted this and asked. | Confirmed. After a reboot the site cannot tell idle time from a jump. With ruling 5 the wait ends as soon as the clock is synchronised or a peer agrees. |
| 7 | Lag is read at the change at the applied watermark. | As the author read it. |

### What could not be expressed

Recorded, and accepted as limits: the tie-break of T-3 between rows of one transaction (no write
of the contract stamps two rows that a rule compares); the overflow of the logical counter (it
needs four thousand million writes in one millisecond); that per-site counters are site-local,
which only the schema check can show.

### A problem with how tests are attached, found in both groups so far

A case leaves the pending list only when every test attached to it passes. Both authors attached
rule tests to the nearest case even where the test needs a later package: in the P0-10 group,
tests about a purged entity, a stub and an embedding set hang on C-002; in this group, a test of
sixteen kinds of row hangs on C-030. C-002 would then stay pending until the derived-data package,
five packages after the one that implements it, and the spine would lose its plainest signal that
a package is done.

**Ruling.** A test is attached to a case of the package at which the test can first pass, naming
the rule of that package it exercises; a test that spans packages is split. The brief of P0-6 is
amended for the later waves, and the authors of this wave move the tests concerned.

### Adversarial review

The reviewer worked the arithmetic of the clock-guard tests by hand and checked the three pairs
of site identifiers against the three wrong orderings they are meant to expose: all sound. Its
verdict: freeze after fixes. All accepted.

| Finding | Ruling or fix |
|---------|---------------|
| **H1.** The test of the operating system's flag contradicts ruling 5: with a time awaiting corroboration, setting the flag makes the next write accepted, and the test asserts it is refused. | Corrected to ruling 5, and extended to show that a change of the flag in normal running does nothing. |
| **H2.** Thirteen tests on this group's cases cannot pass at P0-8, where there is no exchange and there are no registers: they pull, settle, read registers or end with the projection-based convergence check. | Each is split, moved or cut down as the reviewer lists, so that every test left on C-001, C-003, C-005 and C-052 can pass at P0-8. |
| **M1.** The gap check accepts a first sequence of 0 or 1. | Exactly 1 (ruling 1). |
| **M2, M3.** That the guard is not latched, and that the flag is not read again once a time is accepted, were untested. | Tests added. |
| **M4.** Neither race shows that it exercised more than one order: on a database with one writer, a hundred identical repetitions would pass. | Each race asserts that both orders occurred. |
| **M5.** Nothing tests that two different inputs of a derived identifier cannot give the same bytes. | A pair of inputs that collide if the fields are joined without lengths. |
| **M6.** That an exchange corroborates the responder as well as the puller was untested. | A test added. |
| **Low.** A test that the higher site's later write also satisfies; no test that a service restart leaves the corroboration readings alone. | Fixed and added. |

### What the review showed about the plan

**The attachment ruling could not be met for seven rules.** A rule of P0-8 often first becomes
observable only when a later package exists: what a receiver's clock does needs the exchange, a
row's coordinates need rows, lag needs a pull. The catalogue lets a test name a rule only on a
case that lists it, and the only cases listing those rules sit in much later packages. A wrong
T-3 would have been caught at P0-10, a wrong T-7 at P0-16.

**Ruling.** The case table gains a case for each of those clauses, with the rules it exercises,
and the table of groups places each by the package at which it can first pass:

| New case | Rules | First passes at |
|----------|-------|-----------------|
| A transaction's changes, registers and fields all carry its one HLC, at the origin and at the peer; a receiver stamps its next write above every HLC it has accepted and never alters one it received | T-2, T-3, D-7 | P0-9 |
| A site whose time awaits corroboration after a reboot accepts it when an exchange shows its peer's clock agreeing, whether it pulled or answered; a peer whose clock disagrees corroborates nothing | T-5 | P0-9 |
| Lag is zero for a stream that is caught up, and otherwise the receiver's wall clock less the creation time of the change at the applied watermark; it is never negative and never read from an HLC | T-7, D-5 | P0-9 |
| Every row created by a change of its own records that change's coordinates, the same at its origin and at its peer, and a later write to the row leaves them | N-3 | P0-9 |
| A seeded site, which has no log of what came before, applies a change whose dependencies arrived as rows in its seed | N-4, D-2 | P0-11 |
| After the change log is pruned at both sites, every register and projection is unchanged and later changes still apply | N-4, K-1 | P0-16 |
| The same directory principal, chunking configuration and embedding space created at both sites are one row, with the probe vectors of the lowest site id | N-2, D-7 | P0-15 |

The last is the second clause of C-052, which needs the exchange and an embedding space and so
could not pass before P0-15; C-052 keeps its first clause, which passes at P0-8. C-001 also
gains T-3 in its list, for the clauses of T-3 that one site alone can show.

**One clause of T-1 no test can show**: that a reader never sees a sequence before every lower
one is visible. It cannot happen on a database with one writer, and on PostgreSQL it needs two
writers and a reader, where the contract's race takes two actions. It is left to the proofs of
P0-19, which inject the interleaving.

### Rulings the review changed or added

- **Ruling 5 made exact.** While a time awaits corroboration the site looks at the operating
  system's flag at every write, and at its peer's clock at every exchange. The contract's
  comments on the reboot step and on setting the flag say otherwise and are corrected.
- **Ruling 4** needs the request of an exchange to carry the puller's wall clock; the contract's
  semantics say only the answer carries one, and are corrected.
- **After a reboot whose time is accepted, the guard measures from the accepted time.** The
  monotonic time since the last HLC is unknown.
- **A write that creates a relation row says that it created it.** Every such write is logged
  under one operation, so a receiver that already holds the row could not tell a competing
  creation, which contests the row's coordinates, from a later update, which must not. A test is
  added.
- **Lag, made exact.** It is zero when the applied watermark has reached the head the peer last
  reported. The cursor keeps the creation time of the change at its applied watermark, because
  the log is pruned and a seed carries none. A stream of which nothing is applied has no lag to
  report.
- **How a derived identifier's inputs are hashed.** In a fixed order, each with its length, under
  a tag for the kind of row, so that no two different inputs give the same bytes. The layout of
  the 122 bits is the one the Core type already implements and tests.

### After the fix round, and the second pass

Commit `66defb2`. The author moved or split the thirteen tests, wrote the tests of the four new
cases that are this group's rules (C-118 to C-121), and placed its tests of N-4 and of rows
created at both sites on C-122 to C-124. Every test left on C-001, C-003, C-005 and C-052 uses
only what P0-8 has: creating a project, the clock steps, the link, and the log, replication and
alert observations.

The reviewer's second pass re-worked the arithmetic of every new clock, corroboration and lag
test, confirmed each placement, and found no test a correct engine would fail. Two fixes before
freezing, both made:

- The test of the operating system's flag toggled it off and back on before its last write, so
  an engine that went on reading the flag after a time was accepted would still pass. The write
  is now made with the flag off.
- The check that a row made by a user action has a version-7 identifier covered only projects,
  because only C-052 listed N-1. **N-1 is added to C-121 and C-112**, whose tests create every
  other kind of row, and the check is made there, at the origin and at the peer. C-052 is reduced
  to its first clause, the only one P0-8 can show; that a derived identifier differs when its
  inputs do is shown on C-066 and C-124.

Recorded and left: both races assert that both orders occurred, which is certain on the
in-memory engine for its fixed seed and not on PostgreSQL, where the database decides the order;
P0-19 decides whether the assertion applies there. T-5 now says its alert stands while the site
refuses.

## Group P0-9: apply, buffering, cursors, registers and sets

Commit `d243f3a` on `feature/p0-6-spec-p0-9`. Eleven files, 56 test methods: every one of the 15
cases, and rule tests beyond the cases for every D and R rule of the group. From a clean state
every check passes; 65 tests are skipped as pending and nothing else is skipped.

### Readings the author had to choose, and the lead's rulings

| No. | Open point | Ruling |
|-----|------------|--------|
| 1 | A change delivered again while it waits in the buffer. | It was already seen by its identifier: replayed, and one buffer entry. As the author read it. |
| 2 | A register update replayed at a seeded site, which has no log to know it by: its HLC equals the HLC the register holds. R-1 says a write that does not win is superseded; the disposition says superseded means lost to a higher HLC. The author asserted only that the register is unchanged. | It is the same write, since no two transactions share an HLC, and it is recorded as replayed. R-1 will say that a write whose HLC equals the one the register holds is that write arriving again. |
| 3 | A rejection that the rules do not say is reported: a second write to history (R-5) and a change above a fence (I-2) are "rejected", while a fault under D-7 is "rejected and reported". The author asserted the report only where the rule has it. | Every rejection is reported. A rejected change is a fault or a forgery whichever rule turned it away. R-5 and I-2 will say so, and the tests assert it. |
| 4 | Whether a responder merges the retired map a puller sends. The author settled the world so as not to depend on it. | It does: it is an incarnation update like any other (I-5). I-8 will say so. |
| 5 | A site fact on a replicated row. The coverage sketch forbade any; the author exempted the site's own row. | The author is right: R-7 allows a site to state a fact about itself on its own `Site` row. |
| 6 | A crash in the middle of a batch. The author asserts only that the cursor never passes a change that was not stored. | Right: the rules do not promise that the whole batch rolls back. |
| 7 | A forged creation of a derived-identifier row under other coordinates of the same origin site. No test. | Left undefined. A correct origin does not create one row twice, and a forgery that does is outside what the rules must settle. |

### Attachment

The author thought about when each case can leave the pending list and says so, but three of its
rule tests still hold a case of this group until a much later package (C-027 until expunge, C-053
until a published generation, C-059 until the embedding role). The ruling recorded under the
P0-8 group applies: those tests move to a case of the package at which they can first pass.

### Differences from the coverage sketch

Eight, each resolved in favour of the rule: outcomes of D-7 asserted under a case that lists only
R-5; alerts the sketch asserted that belong to D-10; the comparison with a second world, replaced
by a comparison with the peer; and the like.

### Adversarial review

A second reviewer (Opus, high), with no part in the earlier reviews, walked every test step by
step: who writes, what each pull delivers and in which order, what is buffered and why. Its
verdict: not yet. Three tests would fail on a correct engine, two rulings were not asserted, and
ten tests were attached where they cannot first pass. All accepted.

| Finding | Ruling or fix |
|---------|---------------|
| **H1.** Two tests of C-054 compare the sites straight after one pull in a world that was never settled; the second site still holds its adoption changes. | The comparison is removed; the settle that follows covers it. |
| **H2.** The main test of C-109 leaves one site on a build that does not know a label, so the label stays buffered there and the sites cannot converge. | The site is upgraded before the final check. |
| **H3.** The schema check of C-059 requires three tables to exist that no rule requires, two of them not before phase 1A. | It checks only the tables that are present. |
| **M1, M2.** The rulings that every rejection is reported, and that a register update replayed with an equal HLC is recorded as replayed, were asserted nowhere. | Asserted. |
| **M3.** Ten tests attached to a case of this group need a later package: a restore or a seed (P0-11), the skew check (P0-10), an expunge and its stubs (P0-13), redaction (P0-14), a generation or an embedding role (P0-15). Two of them can be rewritten to need none, by buffering the dependency as an unknown operation in place of a restore. | Moved or rewritten as the reviewer lists. |
| **Low.** A crash test that accepts two dispositions where one is right; a private helper that asserts without saying so; two counts that could match a row of another kind; a name that promises more than its body. | Each fixed. |
| **Errors no test catches:** the row's own rule run before the dependency check; the clock moved for only some of the changes that passed the skew check; one applied watermark shared across streams; the purge check run before admission. | Tests added, each on a case of the package at which it can first pass. |

### Rulings the review changed or added

- **Ruling 2 completed.** An update is recorded as replayed when the HLC of a field it writes
  equals the HLC that field holds. One that arrives again after its register was overwritten by a
  higher HLC cannot be told from a losing write and is recorded as superseded, so "replayed" is
  not a complete record of replays.
- **Ruling 6 reworded.** The mechanism applies a batch in one transaction, which a crash rolls
  back, and the contract describes the harness's crash in those words. The rules require only
  that the received cursor never passes a change that was not stored, and the test asserts only
  that.
- **The attachment ruling amended.** It concerns the rule tests beyond a case. A case's own test
  stays with its case, and a case whose own text needs a later package (a restore, a seed) stays
  pending until that package lands, as the table of groups already says.
- **C-053 belongs to a later group.** Its text needs X-5 and X-7, which its list of rules did not
  name, so it was grouped with P0-9 though half of it cannot pass before redaction exists. The
  two rules are added to its list, which moves it to the group of P0-14; the half that needs only
  buffering is attached to C-032.
- **When a delete can be written.** A delete records the heads the deleting site can see, which
  is a projection of P0-12. So the handlers that delete arrive with P0-12, and no test of an
  earlier package deletes.
- **Three readings nobody had noticed.** A change that alters anything at the receiver is
  recorded as applied, and as superseded only when it alters nothing: so the losing creation of
  a relation row whose write still wins the register is applied. Site settings and global
  settings are two tables, since a table is replicated or it is not (R-7). And the page of a
  revision is among the dependencies D-1 lists.

### After the fix round

Commit `4abcdb8`. Every finding is addressed; 60 test methods. The author moved or split ten
tests, rewrote two without a restore, deleted one that duplicated a test of the P0-10 group, and
added four. No test on a case before P0-12 now ends with the projection-based convergence check
or writes a delete.

The author disputed one recipe of the reviewer's, rightly. Making the creation of a page unknown
would buffer the child as unknown too, since the check for an unknown type comes before the
dependency check; so the rewritten test has the child exist first and then writes its requested
parent with an update, which is what waits.

It also flagged that three tests on P0-9 cases assert that no replicated row was removed, through
the observation of removals. **Ruling:** the record of removals is part of what P0-9 builds, and
is empty until something is removed, so the observation answers from P0-9 and the assertions
stay. The brief of P0-9 will say so.

A second, limited pass by the same reviewer found nothing high or medium open, confirmed the
author's argument against its own recipe, walked the four new tests step by step, and said:
freeze. One caveat it added for the brief of P0-9: an assertion that the record of removals is
empty has teeth only if the record catches every deletion of a replicated row where it is
stored, and does not rely on each handler to report its own.

Merged as pull request 11.

## What changes in the documents

Every ruling above that the documents do not yet state, for the pull request that amends them.
The rule version stays at 1.

**The rules document**

- **I-1.** Cursors and fences start at zero, which means none; the first change of an incarnation
  has sequence 1.
- **I-2, R-5.** A rejection is reported, whichever rule turned the change away.
- **I-8.** A responder merges the retired map a puller sends, as any incarnation update (I-5).
- **T-4.** Its alert stands while a change of that origin is deferred for skew and clears when
  none is. More than the bound defers; exactly the bound is accepted. The buffer is judged again
  in every exchange, one that is only a handshake included.
- **T-5.** The guard is judged at each write and is not a latched state. While a time awaits
  corroboration the site looks at the operating system's flag at every write and at its peer's
  clock at every exchange; once a time is accepted the flag is not read again until the next
  reboot. Either side of an exchange may be corroborated by it: the request carries the puller's
  clock and the answer the responder's. After a reboot whose time is accepted, the guard measures
  from the accepted time. Agreeing within the bound includes the bound.
- **T-6.** The override passes the skew check and nothing else, so a deferred change of an
  unknown type then waits as unknown. It is not a standing exemption: while the origin's clock
  still runs ahead, a later change more than the bound past the receiver's reference time is
  deferred again, and the remedy is to correct the origin's clock.
- **T-7.** Lag as made exact above.
- **T-8.** The first condition is about the site's own HLC, and names the origin of the received
  change that last carried the site's clock ahead of its wall clock, which the site remembers, or
  the site itself. A change that never moved the clock raises nothing under it. Neither condition
  latches: each stands while it holds. Parting counts in both directions. The dashboard always
  shows the figure of the first condition; the figure of the second is carried by its alert.
- **R-1.** A write whose HLC equals the one a field holds is that write arriving again, recorded
  as replayed. One that arrives again after a higher write cannot be told from a losing write.
- **D-1.** The page of a revision, and the document of a version, are among the dependencies.
- **D-7.** A change that alters anything at the receiver is recorded as applied; as superseded
  only when it alters nothing. A change that wrote a row with a derived identifier says whether
  it created the row at its origin, and only creations contest the row's coordinates.
- **N-2.** How the inputs of a derived identifier are hashed.
- **P-5, P-6.** A delete records what the deleting site can see, so the handlers that delete
  need the projections.
- **The case table.** C-053 gains X-5 and X-7. C-001 gains T-3. C-052 keeps its first clause.
  The seven new cases above are added.

**Other documents**

- **The data model.** Site settings and global settings are two tables. The cursor keeps the
  creation time of the change at its applied watermark. The site-local counter row remembers
  which origin last carried the clock ahead. The values of a change's disposition say what
  "applied", "superseded" and "replayed" mean as ruled.
- **The replication document.** The override is not "run once" while the origin's clock still
  runs ahead. A request carries the puller's wall clock.
- **The contract's comments** on the reboot step, on setting the operating system's flag, on
  what an exchange carries, and on a forged change with an extra dependency, which keeps the
  original's HLC: corrected by a test author with the lead's approval, in a pull request of their
  own.
- **The plan, the table of groups and the brief of P0-6.** A rule test beyond a case is attached
  to a case of the package at which it can first pass; a case's own test stays with its case.
  Tests of packages before P0-12 assert convergence on registers and write no delete. P0-8
  provides a first form of site start-up, peer registration, seed export and load with adoption,
  the check that opens a site, and the replication observation. P0-9 builds the record of
  removals, where rows are stored and not by each handler's report.

## Rulings made while the documents were drafted

The drafter reported eight places where the rulings left a gap or overlapped existing text.

- **Not registered against deregistered (K-4).** A site that was never registered is refused as
  not registered; a deregistered site gets its own, distinct refusal and fences itself. A running
  site that is told "not registered" treats the peer as out of reach for that exchange and raises
  an alert, and does not fence itself: the other site has not registered it yet.
- **A first start** has no earlier HLC to judge its time against, so it cannot await
  corroboration; it is a corroboration event, as drafted.
- **The inputs of a derived identifier** are each preceded by their length, after the tag for the
  kind of row.
- **What P0-14 builds.** The redaction of messages, and conversations. The release of seed-export
  pins and condemnation without the grace period need the blob collector and arrive in phase 1A.
- The glosses the drafter added to P-5, P-6 and D-1, its wording of T-7, and the names it chose
  in the data model stand.
