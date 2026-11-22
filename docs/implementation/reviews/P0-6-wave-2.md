# P0-6, second wave of specification tests: review record

**State: complete.** Merged as pull requests 17 (P0-12), 18 (P0-11), 19 and 20 (P0-13). The tests of
the groups of P0-11 (incarnations), P0-12 (projections) and P0-13 (the purge), each written by its
own author (Opus, high) from the documents and the frozen contract, with the brief as amended after
the first wave.

## Group P0-12: projections

Commit `b159ce8` on `feature/p0-6-spec-p0-12`. Eight files, 34 test methods, for the fourteen
cases of the group and the rules beyond them. From a clean state every check passes; 180 tests
are skipped as pending and nothing else is skipped. Every new test first passes at P0-12: none
purges or expunges; restores and builds that do not know an operation come from earlier
packages.

The author used a restored observer wherever a case asks for delivery orders at one receiver,
ran both HLC orders where a rule is about HLCs and both where it must not be (a rule based on
watermarks must not depend on HLC order), and listed which clauses of P rules need a purge and
so belong to the group of P0-13.

### Readings the author had to choose, and the lead's rulings

| No. | Open point | Ruling |
|-----|------------|--------|
| 1 | P-3 compares keys "in normalised form" and does not define it. The tests use lower-case ASCII with hyphens. | A key is ASCII letters, digits and hyphens; its normalised form is its lower-case form. P-3 will say so. |
| 2 | Whether deleting a page inside a deleted project, and moving a page out of one, are among the local writes refused. The test asserts both are. | They are. Every local write to a deleted project or anything in it is refused but the three exceptions; the project is restored first. As the author read it. |
| 3 | "The sequence that incarnation had reached", for a site's own retired incarnation in a project's delete record. Read as the site's applied watermark for that stream when it deletes, which after a replay includes what the peer returned. | As the author read it. P-6 will say "its applied watermark for that stream". |
| 4 | Whether the revisions of a deleted page are live content of its project. Read as not. | As the author read it; P-6 already says "of one" that is not deleted. |
| 5 | Whether a revision may be added on a head that is not the current one. Assumed valid. | Valid. The rules do not restrict the parent, and that is how a conflict is worked on. |
| 6 | Whether an exchange that is only a handshake carries the rule version. Assumed so. | It does: the version travels in every exchange. |
| 7 | Whether a requested parent that is delete-conflicted is live for P-2. Not tested. | It is live: delete-conflicted is not deleted. P-2 will say so. |
| 8 | Whether deleting a project makes its attachments deleted under P-7, which says an attachment "takes the project". Not tested. | No. An attachment takes its page's project, as a membership, and its page's liveness. A project's deletion is the project's own projection and changes no liveness below it. P-7 will say so. |
| 9 | Whether a project delete's watermark for the deleting site's own stream includes the delete itself. Not tested. | It is the sequence of the delete's own change. Nothing can observe the difference. |

### What could not be expressed

The ties of P-2 and P-3 by lowest identifier, since no write stamps two compared registers with
one HLC. And the random runs of C-050: there is no generator of histories until P0-17, so the
case is shown on a scripted history over six seeds, with a restored observer replaying in random
order; states inside one random-order replay cannot be observed.

### Adversarial review

The reviewer worked every test by hand: the order of HLCs, what each pull reaches, what is
buffered and released, and the projection at each step. Its verdict: freeze after three fixes.
One test would fail on a correct engine; no test is attached where it cannot pass; no assertion
goes beyond a rule. All accepted.

| Finding | Ruling or fix |
|---------|---------------|
| **H1.** Two tests of C-108 compare the sites while one still buffers an attachment it does not know how to apply. | The comparison is removed; each test ends by upgrading that site and checking convergence. |
| **M1.** Nothing tells "covered by any delete record" from "covered by the newest": in every project test the newest record covers everything. | A test in which content is covered only by the older of two records. |
| **M2.** That content arriving after a confirming delete raises the flag again was untested; a confirm that latched the flag down for good would pass. | A write after the confirm. |
| **M3.** Rulings 1, 7 and 8 had no test. | One each. |
| **M4.** C-050 says "after every random run" and the test runs a scripted history; its six seeds change only an interleaving. | Accepted as what P0-12 can show. The comparison after every random run is the generator's of P0-17, and the test says so. One page is now left deleted in the history. |
| **Low.** An equality in C-051 that holds only while "version 2" is a label on the same rules; ruling 9 asserted nowhere; a version in a deleted project untested; helpers that assert without saying so. | Each fixed. |

One reading the author had missed: what becomes of a requested key that holds a character outside
those a key may have. **Ruling:** the request is refused as invalid.

### Second pass

Commit `547cb39`. The group has 38 test methods. Every finding is fixed as ruled but M2, which
could not be done as written: after a confirm and a settle both sites see the project deleted, so
nothing new can be written into it. The content that raises the flag again is therefore written
at the other site before it has pulled the confirm, and reaches the confirming site by explicit
pulls; a second confirm then clears the flag. Accepted: a confirm that held the flag down for
good still fails.

## Group P0-11: incarnations

Commit `14022fd` on `feature/p0-6-spec-p0-11`. Four files, 22 test methods, for the ten cases of
the group and the rules beyond them. From a clean state every check passes; 168 tests are skipped
as pending and nothing else is skipped. Every test first passes at P0-11 but one, which is about
a peer that was never registered and is attached to a case of P0-16.

The author found the coverage sketch wrong in two places that matter: restoring one backup twice
needs a settle between the restores, or the peer never hears of the first restore's incarnation
and cannot fence it; and the slow-clock case needs time to pass between the backup and the first
restore, or the slow clock changes nothing and a merge before adoption cannot be told from none.

### Readings the author had to choose, and the lead's rulings

| No. | Open point | Ruling |
|-----|------------|--------|
| 1 | Whether a pull request announces the puller's own incarnation. The contract lists the watermarks, the clock and the retired map. | It does. Each side of an exchange tells the other its current incarnation with its adoption HLC, and its retired map. I-5 speaks of "the incoming" candidate and that is where it comes from. I-8 and the contract's semantics will say so. |
| 2 | Whether an instance that has fenced itself goes on pulling and applying. | It may. It stops writing changes of its own; it still serves its streams and still applies what it pulls, which stamps nothing of its own. |
| 3 | Whether an exchange reports again that the responder fenced itself when it had done so already. | No. The exchange in which it fenced itself reports it; afterwards its alert says so. |
| 4 | Whether the alert of a fenced instance stands for good. | It stands while the instance is fenced, which is for good. |
| 5 | What a site's current incarnation is after a request retires it and before it knows the new one: no candidate remains, though I-5 says the highest remaining is current. | None is current until the next update brings one. I-5 will say that when no candidate remains there is no current incarnation. |
| 6 | Whether an instance that learns during its replay that its incarnation is retired then opens. | It does not open. It is fenced. |
| 7 | A restore whose peer refuses it as not registered opens degraded, on the operator's acknowledgement. | As the author read it: such a peer is one it cannot reach. |

### What could not be expressed

That nothing is written before adoption can be shown only through the logs afterwards, since a
restore is one action. The evaluation order of I-5 on its own cannot be isolated: any restore
that knows of an incarnation has already merged its HLC. That a cursor is never pruned needs the
pruning of P0-16.

### Adversarial review

The reviewer walked every test with a table of instances, links, fences and HLCs. Its verdict:
freeze after two high and three medium fixes. The author's two corrections to the coverage sketch
are right, every clause of the ten cases is asserted but the phase 1A parts of C-111, and no test
deletes, purges or asserts a projection.

| Finding | Ruling or fix |
|---------|---------------|
| **H1.** In one row of the test of two restores of one backup, the restore with the higher adoption HLC completes first; the other then learns in its own completing pull that it is retired, and under ruling 6 does not open, where the test asserts that it does. | The restore with the lower adoption HLC completes first in both rows. |
| **H2.** Four tests settle after a seed and expect the seeded instance to exchange in both directions. The contract starts it with empty site-local tables, and the registration of a peer is site-local, so the exporter's pulls from it would be refused as not registered. Two frozen tests of the first wave assume the same. | Ruling 8 below: the tests are right and the contract was silent. |
| **M1.** The test of a restore whose peer refuses it as not registered is attached to a case of P0-16, and needs nothing later than P0-11. | Attached to C-008, naming I-6. |
| **M2.** Two clauses are claimed and not exercised: a responder that ignores the retired map of a request passes, because the request's own incarnation retires the same incarnation at the same fence (ruling 1); and the branch of I-3 in which a lower fence is reported later is never reached, because the responder merges the request's map before it answers. | The lower-fence test becomes a theory over which side pulls first: one row shows a responder taking a fence above its own from the request, the other a fence that a lower report does not lower. The test that could not tell the two apart is retargeted or dropped. |
| **M3.** The race of C-117 asserts that both orders occurred, which on PostgreSQL is decided by real time. | Kept, as in the first wave: every such assertion is settled in P0-19 at once, through a member of the support library. |
| **Low.** Helpers that assert without saying so; a comment that says the answer reports the fence of the backup, where under I-8 it reports the head. | Each fixed. |

**Rulings added by the review**

| No. | Open point | Ruling |
|-----|------------|--------|
| 8 | Whether a seeded site knows its exporter as a peer. Both architecture documents say its site-local tables start empty, and K-4 says only that seeding does not register the seeded site at the exporter. | Loading a seed registers the exporter at the seeded site as an enabled peer; nothing else of the site-local tables is filled. The command names the peer, the catch-up pulls from it, and a seeded site with no peer would run its retention as a site with no peer (K-4) until an operator registered one. The engine's world build no longer registers the first site at the second. In a world built without registrations only the first site is then a site with no peer. The rules, both architecture documents, the contract's comments, the engine's world build and the product's seed load follow. |
| 5, amended | The contract's two views of a current incarnation cannot say "none". | When no candidate remains none is current, and the `Site` row goes on showing the incarnation it showed last; the list of known incarnations shows it retired. The current incarnation in an instance's replication state is the incarnation it writes under, or wrote under before it was fenced. Comments only; no type changes. |
| 6, amended | What a restore reports when it is retired during its replay. | The step `Replaying`, with the refusal read-only, incarnation retired; completing it again answers the same. |

### Second pass

Commit `816389b`. Every fix does what was ruled and nothing else changed; the reviewer walked the
reordered test of two restores, the new test of the restore that completes second and is retired
during its replay, and both rows of the lower-fence theory, and found each correct. The row in
which the peer pulls first is what separates a responder that merges the request's retired map
from one that does not. The same pass read the fix commit of the P0-12 group and found every new
and changed test correct, and the author's reason for reshaping M2 right. Both groups are frozen.

Three things no test can catch, as the author said: the step order of I-5 on its own, the
refusal before adoption, and a cursor that is never pruned (P0-16). One more is left for P0-17's
fuzzer: a fence of zero read as no fence.

## Group P0-13: the purge

The group's 26 cases are split between two authors: the purge set, later changes, scope and
atomicity (X-1, X-2, X-4, X-9; fifteen cases), and what a purge removes and the purge of a single
revision (X-5, X-6; eleven cases).

### First half: the purge set, later changes, scope and atomicity

Commit `4ae3b67` on `feature/p0-6-spec-p0-13a`. Four files, 36 test methods (91 runs with the
theory rows), for the fifteen cases and the rules beyond them. From a clean state every check
passes; 182 tests are skipped as pending and nothing else is skipped. Every test first passes at
P0-13 but two, on C-087, which need a generation (P0-15). The four races each assert that both
outcomes occurred, with the comment about P0-19.

Where the author left the coverage sketch: C-085 pulls the edit to the peer before the purge, or
the peer would receive it as a stub and never stub it itself; C-095 needs no cut, since nothing
moves without a pull; C-110 races on a project with a page in it, so that the expunge has more
than one transaction to interleave with.

| No. | Open point | Ruling |
|-----|------------|--------|
| 1 | The clauses of C-094 and C-102 about derived data need P0-15. The author put their tests on C-087, so that both cases leave the pending list at P0-13. | Accepted. A clause of a case that needs a later package may be tested on a case of that package whose rules list the rule; the case's other clauses stay with it. |
| 2 | The second half of C-041, and C-115's check that no text is left, rest on X-5, which those cases do not list. | Kept: X-5 is in the same package, and the tests name only rules their cases list. |
| 3 | A stub that arrives where the purge is known already. | A no-op as a stub, not as a change to a purged entity: the order of the contract's semantics. |
| 4 | Whether a purge's payload is null. | It is not: the reason travels with it, and a purge is never a stub (X-2). |
| 5 | Which entity a refusal names when the write's scope holds two. | The purged one. |
| 6 | Whether a fenced instance lists its own incarnation with the raised fence. | It does, as the P0-11 group's tests already assert. |
| 7 | Whether a second administrator, granted the role, may expunge in phase 0. | Yes. |
| 8 | The order of the purges in an expunge's result. | The order of their changes. |
| 9 | Whether edits to an orphaned page commit. | They do. Only a creation in, or a move into, the purged project is refused: a page's project is not in its scope. |

Not expressible before P0-16: that the expunged mark stays when a retention purge meets an
expunge, and that the purge set is never pruned.

**Adversarial review.** Verdict: freeze after one fix. The reviewer walked the three
restored-observer tests, the scope theories against the table of X-9 kind by kind, the refusal
orders of C-094 and the four races (each can produce both outcomes, every assertion holds in each
order, and the step between repetitions leaves the world right), and found every attachment
right and the author's three departures from the sketch sound.

| Finding | Ruling or fix |
|---------|---------------|
| **High.** The model test of C-090 asserts that no column of any table is undeclared; the contract defines an undeclared column only for a replicated table. | Restricted to replicated tables, by the lead, as the schema tests of P0-9 do. |
| **Low.** The stub mark is looked for on any table; one theory of C-020 differs across its rows only in an HLC order no step reads; C-090 cannot see a change type that the model omits and the run never writes. | Left as they are. |

Two silences, ruled: a local audit event that names a purged entity commits, since an audit
event's scope is empty even when it concerns a purged entity (X-9); and where more than one
entity of a write's scope or purge references is purged, the refusal names one of them, and
which is not specified.

### Second half: what a purge removes, and single revisions

Commit `b529fa2` on `feature/p0-6-spec-p0-13b`. Two files, 24 test methods (34 runs), for the
eleven cases and the rules beyond them. From a clean state every check passes; 208 tests are
skipped as pending and nothing else is skipped. Eight cases can pass at P0-13; C-064 and C-097
need derived data and redaction (P0-15), and C-103 needs retention (P0-16).

Where the author left the coverage sketch: C-064 purges by expunge and not by retention, so that
it passes at P0-15, and puts its marker in a file name and not in an attachment's bytes, which
the blob collector of phase 1A removes; C-097 leaves the retention variant to C-103; C-069 gains
a delete that observed the purged revision, so that "liveness equal to the peer's" compares a
delete-conflicted page and not a trivial one.

| No. | Open point | Ruling |
|-----|------------|--------|
| 1 | How a buffered change that leaves the buffer on a purge is recorded. | As a no-op for a purged entity: it arrived whole. Its stored form is a stub. |
| 2 | The disposition of a revision's purge at a site where its page is purged already. X-6 says it is merged into the purge set and creates nothing. | Applied: the revision was not yet in the set. It adds its entry and creates no stub row. "Merged" is the disposition of a purge of an entity already in the set. |
| 3 | When changes buffered for a dependency are judged again. | Not fixed by a rule beyond D-5; the tests exchange once more before they assert. |
| 4 | The projection of a purged attachment. | It has none: no row, no projection. |
| 5 | Whether a peer is current for X-3 when the retaining site has not pulled its newest change. | As the author read it, subject to the review: the last pull was fresh and covered the heads reported then. |

Not expressible with two sites: a revision's own change arriving whole after its purge, since
every site that applies the purge stubs its copy; the clause is shown in its stub form.

The test that an expunge stays available while rule versions differ (P-9) is not written: no
case of this half lists P-9. It goes to the group of P0-16, on C-075.

**Adversarial review.** Verdict: freeze as it stands. The reviewer worked the graph after each
purge by hand against P-4 and P-5, found all four delivery orders of C-069 real (the purge is on
one stream and the revision, the delete and the child on another), went through every field of
the registers against what an expunge changes for the exact equality of C-097, and checked that
every marker sits in a row or a payload and never in a blob's bytes. Every placement is right:
eight cases at P0-13, C-064 and C-097 at P0-15, C-103 at P0-16. All five rulings were upheld;
the fifth matches the words of X-3.

One gap, closed by a test added on C-044: nothing showed that a seed taken after the purge of a
single revision carries the revision's stub row. **Ruling:** it does. A stub row is a replicated
row and travels in a seed, as the purge set does.
