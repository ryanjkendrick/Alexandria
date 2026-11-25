# The oracle and the fuzzer (P0-17)

Random histories written through the simulation contract, run against the product and against the
reference model in lockstep, with three comparisons after every step, a reducer, seeded faults and
coverage counters. It finds; it fixes neither side. The code is `tests/Alexandria.Fuzzing/`, the
scripts `tools/fuzz/`.

## How it runs

| Entry point | What | Budget |
|-------------|------|--------|
| `dotnet test` (the ordinary suite) | `FixedSeedTests`: the 28 fixed seeds of `FixedSeedRuns.Seeds`, each a test, run once per test run against both implementations with every comparison; the coverage floors over them; and `EntryPoints.Long_run` as a smoke run of one seed | 110 s on SQLite, budget 150 s (see "Budgets") |
| `pwsh tools/fuzz/run-long.ps1` | the long run: seeds from 1000 on until the time budget is spent or a history fails; prints each seed, and for a failure the seed, the finding and the history; `-Reduce` shrinks it and writes it as a test | `-Seconds`, 1800 by default |
| `pwsh tools/fuzz/run-seeded-faults.ps1` | the seeded faults: each patch of `tools/fuzz/faults/` applied to a scratch copy of the committed tree, built there, the fixed seeds run with the comparisons the fault names; it must be found | about 15 minutes for the ten faults; it exits non-zero today, four faults not being found |

**What the workflow needs** (`.github/` is not edited by this package): the ordinary job already runs
the fixed seeds. For the other two, a job (nightly, or on demand) on Linux or Windows with the SDK of
`global.json` and PowerShell 7 that runs, from the repository root after `dotnet restore --locked-mode`
and `dotnet build --no-restore`: `pwsh tools/fuzz/run-seeded-faults.ps1` (it restores and builds its own
copy) and `pwsh tools/fuzz/run-long.ps1 -Seconds 1800 -Seeds <a seed that changes per run>+1000000 -Reduce -Out <dir>`,
and uploads `<dir>` as an artifact when it fails. Both exit non-zero on a failure.

The environment the entry point reads (`EntryPoints.cs`): `ALEXANDRIA_FUZZ_MODE` (`long`, `fault`,
`survey`), `ALEXANDRIA_FUZZ_SEEDS` (`first+count`, `fixed`, or a list), `ALEXANDRIA_FUZZ_SECONDS`,
`ALEXANDRIA_FUZZ_COMPARISONS`, `ALEXANDRIA_FUZZ_WEIGHTS` (`Family=n,...,Steps=n,ConvergeEvery=n`),
`ALEXANDRIA_FUZZ_HISTORY` (a saved history to replay), `ALEXANDRIA_FUZZ_REDUCE`, `ALEXANDRIA_FUZZ_OUT`.

## Histories (deliverable 1)

A history (`Steps.cs`) is a seed for the world, which site has the lower identifier, and a list of
steps. Each step is a value naming what it acts on by symbol; a step that creates something names its
symbols itself, and a change is `c<step>.<index>`, the index-th change that step's write logged. A
step naming a symbol that no earlier step produced in this run is skipped as unresolved, the same in
both worlds, so any subset of a history is a history (the reducer relies on it). A history prints as
JSON (`History.ToJson`), reads back (`History.FromJson`), and prints as C# (`Reducer.AsTest`).

The generator (`Generator.cs`) is designed from the rules and the contract, not from either
implementation. It keeps its own book of what it asked to create and never reads a world, so a
history is a pure function of its seed and weights. Every history begins by letting one second pass
(exclusion E2), creates a project at A and settles, then draws `Steps` steps by family, with a
convergence point every `ConvergeEvery` steps and at the end.

| Family | Default weight | Steps drawn |
|--------|---------------:|-------------|
| Content | 30 | projects (keys `ops`, `dev`, `OPS`, `ops-2`, `web`, `docs`, so keys collide and normalise), renames, visibility; pages under a parent or at the root; documents; revisions and versions on the head, on an older revision, as merges; title, position and re-parent; folder; moves between projects with and without descendants; attachments; deletes and restores of every kind including projects; labels (normalised names) |
| Access | 8 | local and directory users and groups; display name, disabled; credentials (password, enabled, break-glass, must-change); every relation of R-3 with its removed value; model profiles (built-in, external, chat or embedding), retired, verified; project policy (restricted, default profile); profile access; audit events, activity or administrative, with or without a target |
| Derived | 10 | chunking configurations, embedding spaces (built-in, external), the active configuration, roles of spaces at a site (active, warming, retired), generations with no, one, two or differing chunks, two tool-chain versions, embedding sets (with the held hash or another), the reconciler and the collection job |
| Conversations | 8 | conversations of either kind owned by the administrator or a user; messages with prompt sources and citations of generations, replies; the owner's delete |
| Purge | 7 | expunges of pages, documents, revisions, versions, attachments, two at once, projects, conversations; of every conversation of a principal, with kind and period; dismissal of a flag |
| Retention | 6 | the retention job, change-log pruning, idle time past the minimum age or the lost-history bound, peers registered, enabled, disabled, deregistered |
| Clocks | 6 | elapse at one instance or all; wall-clock jumps both ways (seconds to thirty days); suspends; service restarts after downtime; reboots with and without the operating system's flag and with a wall-clock error; the flag changed; the wall clock set; the accept-skew override |
| Builds | 3 | a build not knowing a change type (page update, revision, message, page purge, embedding set), a lower removal version, a higher rule version with and without a raised minimum, and back to the current build |
| Restore | 5 | backups at any instance; restores rejoining or isolated, stopped before the replay or not, replacing the instance or not, opening degraded or not, on a machine whose clock is off; seeds exported at any instance, including a stale one, loaded stopped or not; completion, `replication enable`, stops and starts |
| Exchange | 24 | pulls of everything, in batches, delivered twice, stopped part-way; handshakes; through a change, in an order, one batch of a stream, interleaved by a seed; settles; links cut and healed; forgeries of every kind |
| Races | 2 | a content write, a message or a pull raced through the scheduler against a purge |

The weights are per run (`Weights`, `ALEXANDRIA_FUZZ_WEIGHTS`). Older instances are named now and
then (`A#1` after A was restored), so stale instances write, pull and are pulled from.

## The oracle (deliverable 2)

`Oracle.cs` steps a product world and a model world together. After every step:

**1. Incremental against recomputed.** At every running instance of each world,
`State(x).Projections` equals `RecomputedProjections(x)`, by value. Nothing is excluded.

**2. Product against model.** Identifiers are compared through a pairing (`Pairing` in
`Canonical.cs`): whatever stands at the same place in the two worlds' outcomes of the same step, the
same symbol, the incarnation each instance writes under, and every change both store at the same
coordinates with the entity it concerns, gets one name; an identifier nobody paired prints as `?`.
Collections are compared as multisets after renaming, except the lists whose order the contract fixes
(a write's changes, the purges of an expunge or a retention run, a message's prompt sources and
citations). What is compared:

- after every step: the step's outcome; at every instance, `State` (registers and projections),
  `Report` (alerts and figures) and `Replication` (mode, read-only reason, clocks, LastHlc,
  incarnations, cursors, buffer, peers, restore step, high-water mark);
- at every convergence point and at the end, besides: `Log` (each row's identifier, coordinates, HLC,
  creation time, entity, type, stub flag, purge scope, dependencies, actor, graph fields, removal
  version, purge root, purged stub, whether it holds a payload, form, stored time and running time,
  disposition), `Derived`, and `Removals`.

What is left out, and why. None was added to make a run pass; each is listed here and named in code.

- The identifiers each side mints (UUID v7 of rows and changes, incarnations), compared through the
  pairing; a chunk's identifier, which no change names, prints as `?`.
- Orders the contract leaves open: every list but those above. An exchange that delivered more than
  one stream is compared on its result, fences, chunk sets and which changes it brought, not on what
  became of each, and those changes' dispositions are not compared in the log: the puller chooses
  the order across streams (Semantics.cs), and with it whether a write arrives applied or superseded,
  or waits a moment in the buffer.
- A change's payload, which is each implementation's encoding; whether it holds one is compared, and
  what it carries is compared where it lands, in `State`. Its blob hashes (blobs are phase 1A).
- A race whose two worlds' outcomes differ stops the comparison for the rest of the history: each
  implementation yields at its own transactions, so the seeded schedule interleaves them differently.
- E1, E2 and the SiteInitialised part of E3 (the build's extra row, HLCs in the build's millisecond):
  lifted in the second round, once findings 1, 2 and 30 were fixed; they remain in code, off, as
  `OracleOptions.ExcludeBuildDetails`.
- E3: what the world's initialisation writes beyond what the contract fixes of it (a bootstrap
  administrator that is a local principal with a local credential that is not break-glass, and a
  principal for the jobs): the administrator's other credential registers and the jobs principal's
  registers, in rows and in their change rows.
- E4: the coordinates of a forged change, "beyond any its origin will reach", are each
  implementation's choice and compare as `forged`.
- E5: the table named in a row removal.
- E6: an embedding space's probe vectors, which each implementation computes as its own (ruling N4);
  which site's probes were kept is compared.
- E7: a password hash, each implementation's encoding (finding 27).
- E8: in `Derived`, only generations lexically active for a current and live source: a site may keep
  more chunks than G-6 asks, and the claim is over selection (finding 41, ruled so).
- E9: in `Derived`, a vector's content, which each implementation generates as its own from the set's
  seed; which vectors, of what text and origin, are compared.
- The known disagreements in `KnownDisagreements.cs`, each cancelling only lines of the exact shape it
  was reduced to (round three: F47 only).

**3. Site against site.** At each convergence point (`ConvergeStep`) a world is brought to rest by fixed
rules, from what it observes: the newest instance of each site started; every build put on the current
one with the highest removal versions any instance ran (a purge issued under a higher version waits as
unknown at a lower one, D-9); every wall clock set to the earliest among running instances (a backward
jump needs no guard); every link up; the other site registered and enabled at the newest instance of
each; every restore or seed in maintenance pulled from its peer and completed (twice), every isolated
one enabled; settled; a site the pruned-history check refused seeded again from its peer; then, until
nothing changes and at most three times, peers registered again (a restore that opened may hold its
peer deregistered), the skew deferred anywhere accepted (T-6, also at an instance still replaying),
every instance still in maintenance replayed and completed, and settled. Then every open instance
(open or degraded, not fenced as retired) of each world agrees with every other on `State`: every
register, projection, purge set and selection. Left out: the activity audit events either site
removed on its own schedule (K-3 b).

**Invariants.** After every step: every stream every instance stores runs without a gap from its
lowest row to its highest (T-1, K-1). Around every retention run: nothing is purged while the site
reported a registered peer not current, and what is purged was due (X-3; so never what a current peer
restored and this site applied). At every convergence point: nothing is buffered as unknown, nor for
skew at an instance that could run the override (one fenced as retired cannot, I-8), and no newest
instance is left in maintenance unless refused (pruned history, uncorroborated, fenced).
## The reducer (deliverable 3)

`Reducer.Reduce` removes steps by halves, quarters and so on down to single steps, keeping a removal
after which the history still fails with the same comparison and signature. `Reducer.AsTest` prints
the result as a test for the suite, which fails while the disagreement stands. Every disagreement below
was reduced this way.

## Seeded faults (deliverable 4)

`tools/fuzz/faults/faults.txt` lists ten patches, one for each rule family (T, I, R, P, D, X, G, K) and
one for each comparison the family faults do not prove alone (1 and 3; the family faults prove 2). The script applies each to a scratch copy of the committed
tree (no hook in `src`), builds and runs the fixed seeds with only the comparisons named, and fails if
a patch no longer applies or a fault is not found. Results are in "Seeded faults found".

A list of the same faults seeded into the reference model behind a switch in `Reference/` would be a
cheaper second proof; it is proposed, not built.

## Seeded faults found

Run with `pwsh tools/fuzz/run-seeded-faults.ps1` on the committed tree; the baseline (no fault) over the
fixed seeds found nothing (115 to 307 s, by load). Seconds are the fuzzer's run, after the build.

| Fault | Breaks | Comparisons | Found | Seed, histories, seconds | By |
|-------|--------|-------------|-------|--------------------------|----|
| T-receiver-clock-does-not-advance | T-3 | product-model | yes | 5, 1, 7 | `Report.HlcAheadOfWallClock` differs |
| I-fence-merged-by-minimum | I-3 | product-model | **no** | 28 histories, 93 s | no fixed seed restores or seeds, so no retired map is merged |
| R-higher-write-loses-a-field | R-1, R-2 | product-model | yes | 5, 1, 9 | the product throws its own check ("a site's own update ... was Superseded") |
| P-key-suffix-starts-at-3 | P-3 | product-model | yes | 5, 1, 12 | `State.Projections.Projects` differs |
| D-waiting-change-not-judged-in-the-batch | D-5 | product-model | **no** | 28 histories, 91 s | no fixed seed buffers a change for a missing dependency (the counter is 0) |
| X-attachment-purge-keeps-its-row | X-5, X-6 | product-model | **no** | 28 histories, 92 s | no fixed seed applies a replicated purge of an attachment |
| G-lower-extractor-ranks-higher | P-8, G-6 | product-model | **no** | 28 histories, 91 s | no fixed seed has two generations of one source with different extractor versions |
| K-pruning-before-the-minimum-age | K-1, K-2 | product-model | yes | 5, 1, 8 | `JobReport.ChangesPruned` differs |
| C1-incremental-tree-only-on-creation | comparison 1 | incremental only | yes | 49, 11, 36 | the incremental `Tree` differs from its recomputation |
| C3-replicated-page-title-ignored | comparison 3 | site-site only | yes, **not by its comparison** | 5, 1, 9 | the product throws its own check before a convergence point compares the sites |

Four of the eight rule families are found (T, R, P, K), and comparisons 1 and 2. The four not found
are exactly what the counters show the fixed seeds do not reach (restores and seeds, buffering for a
dependency, the purge of an attachment applied at a peer, competing generations): the two proofs agree
on where the fixed seeds search nothing. Comparison 3 has no fault that it alone has found yet. Two
patches were rewritten once: the first T fault patched a function the product does not use for a
received change (it changed nothing), and the first K and C1 faults did not build (warnings are errors)
or changed nothing; a fault that changes nothing is a defect of the fault, and the script cannot tell it
from a miss.

## Budgets

Measured on the development machine (Windows, SQLite in memory), each world built afresh per history:

- **Fixed seeds:** 28 histories of 40 drawn steps (about 45 to 60 performed with the macros), both
  implementations in lockstep with every comparison after every step: 110 s alone, 5 min 45 s inside the
  whole suite, where it runs beside the replication tests (14 min 44 s) and does not lengthen it: the
  whole suite took 15 min 33 s. Budget: 150 s alone.
  The smoke run of the long entry point adds one history (about 5 s).
- **A history** costs 2 to 4 s with both implementations and every comparison, about a third of that
  with the product alone; the first in a process pays for compilation (about 5 s more).
- **The long run:** 1800 s by default, about 600 histories.
- **The seeded faults:** a scratch copy restored and built once (about 1 minute), the baseline over the
  fixed seeds, then per fault a build of the changed project (under a minute) and the fixed seeds until
  the first finding. Measured times are under "Seeded faults found".
- **The reducer:** at most 20 minutes per history; the reductions above took 1 to 20 minutes.

## Rounds

- **Round one** found the thirty-two differences of the table below. The lead ruled on each
  (decision 47) and both sides changed: `reviews/P0-17-findings-1.md`.
- **Round two** lifted every excuse of round one. Most were closed; it reported new and returning
  differences (13, 29, 33 to 46, the model's exception on a forgery from a stub) and one defect of both
  implementations: a restored site whose loaded rows hold its peer deregistered stayed replaying for
  good. Three of the four findings both implementations showed were the oracle's own mistakes, fixed
  in the oracle: the convergence point completed no restore after accepting skew, lowered the removal
  version below a purge that had been issued, and counted skew held at a fenced old instance. The lead
  ruled (decision 48) and both sides changed: `reviews/P0-17-findings-2.md`.
- **Round three** lifted round two's excuses. The shared defect's history now opens in both. What
  still differs is in "Round three: what still differs"; it is more than a handful of shapes, so no
  fixed seeds were chosen around it, and the fixed seeds of round one stand only as a smoke run.
## Round three: what still differs

Seeds 1 to 150 with the review macros, every excuse of round two lifted (one new one, F47, kept so
that the survey could see past it). Each is reduced; "wrong" is the fuzzer's view.

| No. | Reduced history | Product | Model | Rule sentence | Wrong |
|-----|-----------------|---------|-------|---------------|-------|
| 47 | the world's build; any adoption | the adoption's audit events carry no actor | they carry a principal | decision 48 ruled the initialisation only (33) | to rule |
| 48 | space, profile, role active at A; backup A; restore it rejoining, stopped (seeds 1, 4, 51) | the restored site's own row keeps the spaces served | serves none | the contract says both: `SetEmbeddingRole`: "A restored or seeded site serves no space until this is done"; `DerivedDataState.Spaces`: "a restored site serves what its backup says it served" | the contract |
| 49 | settle; A on rules 2, minimum 2; A deregisters B (seed 3) | no below-minimum alert for B | the alert stands | K-4 terms: "A peer is a registered site that has not been deregistered" | model |
| 50 | B backed up, a page at B, B restored beside its old instance; A pulls from B#1 (seeds 5, 131) | B's `OldestHeldBackByPeer` for A: 0 | 1 s | decision 48, K-2's wall-clock age | to check |
| 51 | `CreateProject(A)`, settle, `UpdateProject(B)` with no field (seed 10) | writes nothing | logs a change | decision 47 (20): such a write changes nothing and writes nothing | model |
| 52 | page r6, revision r8, expunge r8, settle, `Delete(B, page)` (seed 14) | the delete records the expunged r8 as an observed head | records r6 | P-5: the heads the deleting site could see are the effective heads of P-4 (a stub is transparent) | product |
| 53 | `CreateProject(A)`, `Delete(A, project)`, space, profile, `SetMember(A, policy entry, project, profile)` (seed 20) | refused as invalid | committed | P-6: a local write to a project the site sees as deleted, or to anything in it, is invalid | model |
| 54 | configuration at A; forged lost history of it at A; convergence (seed 31) | A counts B not current | current | X-3: "any buffered change but the set named above stops the purge" | model |
| 55 | A deregisters B; 91 days; A prunes; convergence (seed 40) | B is refused by the pruned-history check and seeded again | catches up | I-7, K-1: a responder serves a stream only from where it holds it without a gap | model, to check |
| 56 | project at A, settle; forged copy at other coordinates of its creation at B, then forged lost history of it (seed 52) | the second forgery waits for its dependency | rejected, coordinates reused (the model gave both forgeries one place) | the contract: forged coordinates are "beyond any its origin will reach" | contract silent |
| 57 | `SetProjectPolicy(A, restricted false)`, `SetProjectPolicy(B)` with no field, settle (seed 54) | B's creation of the policy row applied at A (it raises the registers' HLCs) | superseded | D-7 "A change that alters anything at the receiver is recorded as applied"; and both log a creation for a policy write with no field, which decision 47's sentence on empty writes does not name | model; to rule on the empty creation |
| 58 | page, attachment at B, expunge it, settle; forged reused-coordinates copy of the purge at A (seed 36) | judged | throws ArgumentException ("A purge carries its removal version") | an exception is never an answer (decision 48) | model |
| 59 | backup A; 91 days; settle; B prunes; restore A rejoining (seed 68) | the report carries no incarnation; a later `ExportSeed(A#2)` throws ("A site exports a seed only once it has an incarnation") | adopts and reports its incarnation | restore steps 2 then 3 (Semantics.cs): the adoption precedes the pruned-history check; an exception is never an answer | product |
| 60 | backup B; restore it isolated, beside its old instance (seeds 4, 145) | the high-water mark is empty | `{A/#1: 7, B/#3: 3}` | an isolated restore runs steps 1 and 2 and opens isolated: it captures no mark | model |
| 61 | a page with two generations at B, expunge the page at B (seed 111) | records the removals of the chunks and of the generations, all for the page's purge | no chunk removals; the generations' removals for the revision | K-3, the contract's `RowRemoval` ("every removal of a replicated row ... with its cause") | model, to rule |

| 62 | B restored isolated and stopped; A restored rejoining and stopped; convergence (seed 37) | completing B#2 opens it isolated | opens it **open**, not isolated | Semantics.cs, restore steps: "An isolated restore runs steps 1 and 2 and opens isolated" | model |
| 63 | the same history | A#2 is left replaying: its peer B#2 is isolated, and B#2's `replication enable` cannot reach A#2, in maintenance; each waits for the other | does not arise, because of 62 | I-6: a restore that cannot reach its peer opens degraded "only on the operator's acknowledgement", which the contract offers only when the restore is started, not when it is completed | the contract (the known gap "completing a restore with a peer that answers only later") |

Derived embeddings (seed 19) differed only in the vectors' content, which each implementation
generates as its own from the set's seed: an oracle mistake, now exclusion E9. The chunks held at seed
34 were another: E8 now keeps only generations lexically active for a current and live source.
## Disagreements found (round one)

Every one is between the product and the reference model unless it says otherwise; each was reduced
(the reduced history is given as the steps of `tests/Alexandria.Fuzzing/Steps.cs`; every history also
starts from the world of `WorldSpec.TwoSites` with the identifiers of `WorldRun.SpecFor`). "Wrong" is
the side the fuzzer's engineer thinks wrong; the lead rules. How each is kept out of the fixed seeds
is named: an excuse (`KnownDisagreements`, cancelling only lines of its shape), an exclusion of the
comparison (E1 to E7, above), or a guard that keeps the generator or the executor from the input
while it stands.

| No. | Reduced history | Product | Model | Rule sentence | Wrong | Kept out by |
|-----|-----------------|---------|-------|---------------|-------|-------------|
| 1 | The world's build: B seeded from A in A's millisecond | B's adoption is stamped above the HLCs its seed holds (`.2`) | B's adoption is stamped `.0`, below A's registration of B that the seed holds | T-5 "against the last HLC its loaded rows hold"; R-1 (a local write applies only above the stored HLC; C-002 "no local follow-up write is dropped") | model | E2 |
| 2 | The world's build | A logs a `SiteInitialised` audit event | no such event; A's later sequences are one lower | `AuditActions.SiteInitialised` ("the rules and the data model require") | model | E1, E3 |
| 3 | `Elapse 1s` | B's lag of A's stream, never pulled since the seed: 1 s | 0 | T-7 "zero when its applied watermark has reached the head the peer last reported; otherwise ... the creation time of the change at the applied watermark" | model (no head was reported) | excuse D3 |
| 4 | the same, after pruning or at a seeded site | a lag from the creation time the cursor keeps | no lag for the stream | T-7 "The cursor keeps that creation time, because the log is pruned and a seed carries none" | model | excuse D4 |
| 5 | `CreateDocument(B)` | `State` shows a version with no content | the version's bytes | the contract's `RevisionView.Content` (not said for a version) | contract silent; product's adapter | excuse D5 |
| 6 | `UpdateProject(B, key)`, `Delete(A, page)` | the change's dependencies: what D-1 lists | the row it writes as well | D-1 "Every change lists the entities it requires to exist: the project of a new page, ..." | to rule (the model's reading is stricter; no behaviour difference seen) | excuse D6 |
| 7 | `CreateProject(A)`, `Settle`, `UpdateProject(B, archived)`, `Converge` | the update applied at A | superseded | D-7 "A change that alters anything at the receiver is recorded as applied, and as superseded only when it alters nothing" | model | generator writes no archived flag |
| 8 | `CreatePrincipal(B, directory group g)`, `CreatePrincipal(B, user u)`, `SetMember(B, LocalGroupMembership g u)` | refused, invalid | committed | `Refusal.Invalid`: "the target is absent or of the wrong kind" | model | generator names local groups only |
| 9 | `CreateProject(A)`, `Settle`, `StopInstance(B)` | a stopped B counts A as not current | current | X-3 (what a stopped instance evaluates is not said) | contract silent | stopped instances' `IsCurrent` not compared |
| 10 | a race of `Delete(B, page)` with `Expunge(B, project)` | the expunge's audit event targets the project named | the first page purged | X-7 "Its audit event is written after its purges and names them" | to rule | excuse D10 |
| 11 | `Pull(B<-A, batch of B's own stream)` after A wrote | B records the exchange as A's last success | keeps the last completed pull | X-3 "A pull has completed when the peer has answered it and this site has applied up to the heads the peer reported in it" | product | excuse D11 |
| 12 | `Converge` after an accepted skew | the `SkewAccepted` alert names the origin's site | names none | the contract (subjects of that alert not said) | contract silent | excuse D12 |
| 13 | `Set B's clock +2 days`, `Pull`, `Reboot B`, `Expunge(B, project)`, `Converge` (accept-skew at A) | A's `HlcAheadOfWallClock` alert names B | names A | T-8 "the origin of the received change that last carried the site's clock ahead of its wall clock ... or the site itself when its own stamping put it there" | model | excuse D13 |
| 14 | `CreateProject`, `SetProjectPolicy(B, restricted)` | every register of the new policy row stamped; audit target the policy | the register not written has a zero HLC; audit target the project | R-1, N-2 (rows keyed by their owner) | model (a zero HLC on a register) | excuse D14 |
| 15 | `CreateEmbeddingSpace` | probe vectors of its own | probe vectors of its own | ruling N4 (distinct per site) | none: each computes its own | E6 |
| 16 | forged second write of a page's creation | an unreadable payload, buffered as unknown, kept for good | an update recorded as replayed | the contract's `SecondWrite` is for rows of user history only (R-5) | neither: the generator's input | generator forges second writes of history rows only |
| 17 | a forged change rejected | the `ChangeRejected` alert names the origin and the entity | names neither | the contract (not said) | contract silent | excuse D17 |
| 18 | `Pull(A<-B, handshake only)` at the world's start | A counts B as current | not current: B's heads 3 are not applied at A | X-3 "this site's applied watermarks cover the head sequences the peer reported in that pull" | **product** (retention may purge on it) | excuse D18 |
| 19 | `EnableReplication(A, stop)` on an open A | refused, invalid | adopts a fresh incarnation and stops for a replay | `EnableReplication`: "replication enable after an isolated restore" | model | executor enables only an isolated instance |
| 20 | `CreateProject(A)`, `UpdateProject(A)` with no field set | throws `InvalidOperationException` ("A site's own Project.Update ... was Superseded") | commits | the contract: an exception means the harness is broken, never a rule's answer | **product** | executor performs no empty update |
| 21 | `ConfigurePeer(A, B, Deregister)`, `Pull(A<-B)` | A pulls and applies B's changes | unreachable | K-4 "unlike a peer under I-8, the deregistering site pulls nothing more from it" | **product** | not excused: the seed is out of the fixed set |
| 22 | `Pull(B<-A, random order, batches of 3)` at the world's start | A, the responder, does not learn B's incarnation; B records A's heads and a last success | A learns it; B records neither | I-5 "each side of an exchange tells the other its own current incarnation"; X-3 "a pull has completed ..." | product (A's incarnations), model (B's record) | not excused |
| 23 | accept-skew, then 91 days | the `SkewAccepted` alert has cleared | still stands | the contract (how long it stands is not said) | contract silent | not excused |
| 24 | page with revisions r4, r8, r17; `Pull(B<-A)`; `Expunge(B, r17)` | no source projection for the purged r17 | a source for r17, live, not current | X-6 (a purged revision is a stub, transparent) | model | not excused |
| 25 | `PublishGeneration(A, version of B's document, ["chunk one", "other two"])` | output hash big-endian, as `GenerationOutput.Of` | little-endian lengths and ordinals | G-1, `GenerationOutput` ("its ordinal as a 32-bit big-endian integer") | model | excuse D25 |
| 26 | `SetBuild(A, rules 2, minimum 2)` | A raises `PeerBelowMinimumRuleVersion` for B at once, from B's last report | raises it at the next exchange | P-9 "The check is made in the handshake" | to rule | not excused |
| 27 | `SetCredential(A, user, password)` | a salted PBKDF2 hash | an unsalted SHA-256 | none: each implementation's encoding | none | E7 |
| 28 | `CreatePage(B)`, `Converge`, `AddRevision(B)`, forged second write of it delivered to A before A holds the revision | buffered for the missing revision | rejected as a second write | D-7 order: dependencies (step 4) before the change's own rule (R-5) | model | not excused |
| 29 | `ExportSeed(B)`, `SeedSite(seed, rebuild A)` | B, the responder of A's catch-up, learns A's new incarnation and retires the old | B still shows A's old incarnation | I-8 "every pull request carries the puller's current incarnation and its retired map ... which the responder merges" | model | not excused |
| 30 | the age-and-jobs macro: 91 days, settle, prune | A prunes its `SiteInitialised` row | has no such row | disagreement 2 again | model | E3 (the pruned build row) |
| 31 | the derived set-up: `CreateModelProfile(A, embedding, space s)`; `SetEmbeddingRole` | the profile's creation lists no dependency; the site's update of its own row lists none and no actor | lists the space; lists the site row and the administrator | D-1 (the list); the actor of a site's own row (not said) | to rule | excuse D31 |
| 32 | `CreateProject(A)`, `Settle`, `CreatePage(B)`, `Settle`, forged lost history of the page at B | B's `OldestHeldBackByPeer` is empty | A at 00:00:00 | the contract: "per peer, the age of the oldest change it is holding back" | contract silent | excuse D32 (the whole figure) |

## Coverage counters

`Coverage.cs` counts, from the contract's observations only: what became of every delivered and
released change (`D-7 <disposition>`, `D-7 buffered <reason>`), the step of D-4 at which each
embedding set ended, the branches of X-2 (a whole change with a purged scope, a stub received, a
buffered change made a stub, a local write refused as purged, a purge applied or merged), every
refusal with its read-only reason, every alert kind standing after any step at any instance, every
buffer reason entered and left (from the buffer before and after each step), every restore step,
every exchange result and fence, what each job did, and every step performed. `Floors.cs` holds the
floors; `FixedSeedTests.Every_counter_reaches_its_floor_over_the_fixed_seeds` fails below any.

Over the 28 fixed seeds (the floor in brackets):

| Counter | Value | Counter | Value |
|---------|------:|---------|------:|
| D-7 Applied | 776 (500) | Alert ChangeRejected | 207 (100) |
| D-7 Applied from the buffer | 2 (1) | Alert ClockJumped | 64 (40) |
| D-7 Merged | 18 (10) | Alert ClockSkewDeferred | 4 (2) |
| D-7 Replayed | 4 (2) | Alert ClockUncorroborated | 6 (3) |
| D-7 Superseded | 1 (1) | Alert HlcAheadOfWallClock | 19 (10) |
| D-7 NoOpStub | 14 (8) | Alert SkewAccepted | 5 (3) |
| D-7 Rejected(Fault) | 3 (2) | Alert WallClockParted | 95 (60) |
| D-7 Rejected(CoordinatesReused) | 6 (3) | Refusal Invalid | 31 (20) |
| D-7 buffered ClockSkew | 21 (12) | Refusal Purged | 11 (6) |
| T-3 moved the clock | 800 (500) | Refusal ReadOnly/Stopped | 18 (10) |
| D-4 step 6 applied | 1 (1) | Refusal ReadOnly/ClockJumped | 14 (8) |
| Buffer entered / left ClockSkew | 2 / 2 (1 / 1) | Refusal ReadOnly/ClockUncorroborated | 1 (1) |
| X-2 stub received | 14 (8) | Restore Open | 7 (4) |
| X-2 local write refused as purged | 11 (6) | Exchange Completed | 874 (500) |
| X-2 purge Applied / Merged | 18 / 18 (10 / 10) | Exchange Unreachable / PullerStopped | 18 / 1 (10 / 1) |
| X-3 retention purged | 2 (1) | K-1 pruned | 34 (20) |

**Not reached by the fixed seeds**, each with why. Where a survey of seeds 1 to 120 reached it, the
histories that did met a disagreement first and are not fixed seeds; they come in as those are fixed.

- Reached in the surveys only: `D-7 NoOpPurged` (a whole change with a purged scope),
  `D-7 buffered MissingDependencies` and `UnknownOperation` with their buffer entered and left,
  `Exchange RefusedRuleVersion`, `Alert BufferedUnknown`, `Alert PeerBelowMinimumRuleVersion`.
- Not reached at all: the D-4 steps but 6 (1, 2, 3, 4, 5, 7, 8, 9: one embedding set was applied; the
  generator's sets rarely meet a superseded, deleted or lower-ranked source, or a space not served);
  `D-7 Rejected(SecondWrite)` and `Rejected(AboveFence)`, `I-8` fences, an expunge stopped part-way, `Exchange RefusedDeregistered` and `NotRegistered`;
  every restore step but `Open` (no fixed seed restores or seeds, below); `X-2 buffered change became
  a stub`; the alerts `SelfFenced`, `DeregisteredByPeer`, `PeerNotRegistered`, `LostHistory`,
  `WaitingForUnknownPurge`, `StubWithoutPurge`, `RedactionWithoutExpunge`, `RowKeptForEmbeddingSet`,
  `GenerationOutputDiffers`, `NoChunksWithRecordedHash`, `PrunedHistory`, `LogicalCounterExhausted`;
  the refusals `NotAdopted` and `ReadOnly/IncarnationRetired`, `DeregisteredByPeer`, `Maintenance`.
- Not observable through the contract (listed as gaps): which case of D-7 a `Replayed` is; a
  `Forbidden` refusal and `WaitingForBreakGlassPasswords` (phase 1A).

## What the contract cannot express

Each kept a generator or a counter from existing; the smallest addition that would close it is given.

| Gap | What it keeps out | Smallest addition |
|-----|-------------------|-------------------|
| A payload or a member a build cannot read (D-9) | only whole change types can be unknown (`SetBuild`), so "buffered as unreadable" and its release are never generated | `SiteBuild.UnreadableMembers`: (change type, member) pairs the build cannot read |
| A cut-over waiting for chunks (G-8) | no counter of the wait | `DerivedDataState.CutOverWaitingFor`: the sources a cut-over waits for |
| Completing a restore with a peer that answers only later | the incarnation call and the replay are each one action | a `Pull` option, or a link state, that delivers the answer to the incarnation call after a given further action |
| A request from a build that names no reporting incarnation (K-1) | not generated | `SiteBuild.NamesReportingIncarnation = false` |
| Where a stream is served from | the gap-free invariant reads the log only, not what the handshake reports | `ReplicationState.ServedFrom`: per stream, the lowest row served |
| The record of a removed row (X-6) | a purge built from the record cannot be checked against the record | the recorded fields on `RowRemoval` |
| An expunge stopped between its steps other than by a race (X-7) | the partial expunge is reached only through races | `Expunge { StopAfterPurges = n }` |
| The configured period of activity audit events (K-3 b) | the removal needs two years of idle time, which histories rarely reach | `ReplicationSettings.ActivityAuditPeriod` |
| Which kind of replay a `Replayed` disposition is (D-7: already seen by identifier, at or below the cursor with no row, a creation with the same coordinates, an update with an equal HLC) | the four cases of D-7 that are all `Replayed` count as one | `ChangeDisposition.Replay` naming the case |
| A chunk's generation and ordinal on `EmbeddingView` | a chunk's identifier is minted by each side and named by no change, so the two worlds' vectors pair only as `?` | the generation and ordinal beside `Chunk` |
| What a stopped instance evaluates (X-3, `PeerView.IsCurrent`) | disagreement 9 | a sentence in Semantics.cs |
| The subjects and origins of the alerts of T-6 and the rejections | disagreements 12 and 17 | a sentence per alert kind |

## Not reached, and next

What this package did not reach, said plainly:

- **Most disagreements are found, not excused.** Fifteen of the thirty-two are excused or guarded so
  that the search could go on; the others are reported and their seeds are left out of the fixed set.
  The comparison of product and model stops, in each history, at its first disagreement that no
  excuse covers, so a history that meets one early compares little after it.
- **Races** are compared across implementations only while both schedules give the same outcomes:
  each implementation yields at its own transactions, so the seeded scheduler interleaves them
  differently, and a race whose outcomes differ stops the comparison for the rest of that history.
- **Histories the reviews asked for are reached by chance, not by construction**: a restored observer
  replaying both streams in every order, both sites restored, a peer restored more than once, a seed
  exported at a stale instance with retention and pruning at every instance, an expunge stopped
  part-way combined with pruning, D-5's falling watermark after pruning, an embedding set waiting
  under step 9 at a site that then downgrades, the reconciler's grace period apart from its timeout.
  The generator can draw each (the families above); none has a macro that makes it likely, as the
  derived set-up and the age-and-jobs macro now do for theirs.
- **PostgreSQL** (P0-19) and the **seeded faults in the reference model** (proposed above).
- The counters not reached are listed under "Coverage counters".

Next, in order: rule on the disagreements and lift each excuse as its fix lands, then re-select the
fixed seeds from 1 to 90; macros for the review lists above; the contract additions of the previous
section; the faults seeded into the model; a nightly long run with reduction.
