# The oracle and the fuzzer (P0-17)

Random histories written through the simulation contract, run against the product and against the
reference model in lockstep, with three comparisons after every step, a reducer, seeded faults and
coverage counters. It finds; it fixes neither side. The code is `tests/Alexandria.Fuzzing/`, the
scripts `tools/fuzz/`.

## How it runs

| Entry point | What | Budget |
|-------------|------|--------|
| `dotnet test` (the ordinary suite) | `FixedSeedTests`: the 15 core fixed seeds of `FixedSeedRuns.Seeds` and the 331 fixed histories of `FixedSeedRuns.Histories` (since round eighteen; each compared to its end, and each history held to the steps it performs and skips and to the facts of its situation), each a test, run once per test run against both implementations with every comparison. Nothing is excused, by name or otherwise, since step 2b of part B of decision 122; the coverage floors over them; that every step kind and every mode of restore was performed; and `EntryPoints.Long_run` as a smoke run of one seed | budget 400 s alone, in four lanes (see "Budgets"). **The suite does not run the extended seeds** (`ExtendedSeeds`: 22 and 198, since 3 left), and two seeded faults are found only by them: C1 by 22 and G3 by 198. A change that breaks what C1 or G3 stands for passes the suite and is found only by the faults script (ruling V4 of the second review). |
| `pwsh tools/fuzz/run-long.ps1` | the long run: seeds from 1000 on until the time budget is spent or a history fails; prints each seed, and for a failure the seed, the finding and the history; `-Reduce` shrinks it and writes it as a test | `-Seconds`, 1800 by default |
| `pwsh tools/fuzz/run-seeded-faults.ps1` | the seeded faults: the core and extended seeds and the 331 fixed histories first without any fault (they must find nothing), then each of the 217 patches `faults.txt` lists of `tools/fuzz/faults/` applied to a scratch copy of the committed tree, built there, and the same runs made with the comparisons the fault names, until the first finding; every fault must be found, and by the finding its line names (round fourteen); every run has a budget of 1,800 s (`-Budget`) and is killed at 2,100 s (`-Limit`), and a baseline that does not finish fails | see "Seeded faults found" |

The fixed seeds are regression seeds: each was chosen because it ran clean, product and model compared to its end, and
each is replaced when the code under it changes; they hold what was found, and what finds new differences is the surveys
and the long run.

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
| Builds | 4 | a build not knowing a change type (page update, revision, message, page purge, embedding set), a lower removal version, a higher rule version with and without a raised minimum, and back to the current build |
| Restore | 8 | backups at any instance; restores rejoining or isolated, stopped before the replay or not, replacing the instance or not, opening degraded or not, on a machine whose clock is off; seeds exported at any instance, including a stale one, loaded stopped or not; completion, `replication enable`, stops and starts |
| Exchange | 24 | pulls of everything, in batches, delivered twice, stopped part-way; handshakes; through a change, in an order, one batch of a stream, interleaved by a seed; settles; links cut and healed; forgeries of every kind |
| Races | 2 | a content write, a message or a pull raced through the scheduler against a purge |
| Shapes | 6 | the macros of round eight: one of eleven short shapes per draw |
| MoreShapes | 4 | the macros of round nine and of round fourteen (a skew of 59, 60, 61, 119 or 120 seconds reaching a receipt; retention meeting an aged, a delete-conflicted and a young delete; a user's conversations a month apart expunged by period): one of twelve per draw |
| Unregistered | 10 | the chance in hundredths that the world's first site registers no peer |
| GoneBack | 10 | from seed 100,001 up: instances put back in place, and peers registered again with the purges acknowledged (P1A-0) |
| SliceFields | 10 | from seed 106,001 up: shapes of the fields of P1A-1, which the steps of every family are given too ("Phase 1A: the fields of P1A-1") |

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
Collections are compared as multisets after renaming, except the lists whose order the contract fixes,
which are compared by place at every depth (round fourteen, R4): a write's changes ("the HLC of the
write's last transaction"; X-4 for an expunge's), a message's prompt sources and citations. An expunge's
purges, in its outcome and its changes, are compared by the sequence of their kinds (pages, then
documents, then the project, for an expunge of projects; purges then the audit event, for entities
named together or a principal's conversations, among which the contract fixes no order) and as a
multiset within it: X-4 orders a kind by identifier, and each
implementation mints its own identifiers, so they are paired by the entity each purges, their
coordinates and HLCs print as one token per expunge, and the order within a kind is checked inside
each world (the invariant X-4 below; finding 112). A retention run's `PurgesIssued` is a multiset: X-3
fixes no order among what retention purges. An identifier nobody paired prints as `?` with an ordinal
by its first appearance in that world's rendering (`?1`, `?2`), so two different unpaired identifiers
never render alike. Items of an unordered list that read alike with unpaired identifiers as `?` are not
ordered by either world's raw identifiers. Since round eighteen's part nine such items are ordered first by
where else in the list their unpaired identifiers appear: for each unpaired identifier of the item, the other
items of the list that hold it, read under `?` (the lead's check of seed 1216 after M67, so that of three chunks
removed alike the one purged again sorts apart). Where that still ties (seeds 1161 and 1199), the lines are
rendered again with such items ordered by their text under the ordinals the last rendering gave, and named
again, until the ordinals no longer move, at most 8 times (`Canon.Marked`). A pairing that meets an identifier already paired otherwise is a finding
(`pairing`), but for four conflicts benign by construction: the purges of one batch, paired by what
each concerns; what an instance with no incarnation shows as current (E11); forged coordinates,
which print alike (E4); and an item of a list whose identifiers are all named already, which adds
nothing to the pairing (a reconciler's removals or a collection's chunks, in an order neither fixes). What is compared:

- after every step: the step's outcome; at every instance, `State` (registers and projections),
  `Report` (alerts and figures) and `Replication` (mode, read-only reason, clocks, LastHlc,
  incarnations, cursors, buffer, peers, restore step, high-water mark);
- at every convergence point and at the end, besides: `Log` (each row's identifier, coordinates, HLC,
  creation time, entity, type, stub flag, purge scope, dependencies, actor, graph fields, removal
  version, purge root, purged stub, whether it holds a payload, form, stored time and running time,
  disposition; the form of a change a forged second write delivered was left out from round eighteen's part
  nine until the product kept decisions 126 to 141, and is compared again), `Derived`, and
  `Removals`.

What is left out, and why. None was added to make a run pass; each is listed here and named in code.

- The identifiers each side mints (UUID v7 of rows and changes, incarnations), compared through the
  pairing; a chunk's identifier, which no change names, prints as `?`.
- Orders the contract leaves open: every list but those above. Since round fourteen (R5) an exchange
  that delivered several streams is compared like one of a single stream, dispositions included, in
  the log too: I-7 fixes the order of streams (ascending site, then incarnation identifier). R5 kept one
  exception, an exchange whose order of streams differed between the worlds by construction (two
  incarnations of one site whose identifiers, each world's own, sorted differently in the two worlds);
  it is gone since round fifteen (ruling F5): the worlds' incarnations order as they were adopted, the
  same in both, so every exchange is compared whole (`OutcomeLines` and `LogView` in `Oracle.cs`).
- A change's payload, which is each implementation's encoding; whether it holds one is compared, and
  what it carries is compared where it lands, in `State`. Its blob hashes (blobs are phase 1A).
- A race whose two worlds' outcomes differ at the step's seed is run again in a model world replayed to
  that step, under other seeds (round fourteen, R1): where one gives the product's outcome,
  the model's world becomes that one and the history goes on compared; where none does, the history
  ends with the finding "a race outcome the model did not produce in N schedules (k distinct order(s) of
  M[, all of them])". Since round eighteen's part nine (seed 1233) each seed tried gives an order of the
  model's points not tried before (the points of each action being the most that a schedule has shown, the
  order read from the seed as the cooperative scheduler draws); where the distinct orders are at most 924
  (252 until decision 148's round), every one is tried before giving up, otherwise up to 24. A summary says how
  many histories were compared to their end. A refused outcome carries no `Hlc`, checked in each world
  at every step. Since round eighteen's part seven, a race whose outcomes agree and whose compared state
  differs at the step's seed is treated the same way: the race is run again under other seeds, as many
  distinct orders as for the outcome (up to 24 seeds, whatever orders they gave, until decision 148's round),
  until one gives the product's outcome and a state with no difference, and where none does the history
  ends with the finding "a race state the model did not produce in N schedules (k distinct order(s) of
  M[, all of them])", which shows the difference met at the step's seed. The searches of one history take
  180 s together at most, after which each ends once it has run 24 schedules, and the finding says "stopped
  by its limit of time" (decision 148's round, below, with a known limit of a race of several repetitions).
  Each candidate is compared in a trial that leaves no mark unless it is taken;
  the summary counts these races apart from R1's.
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
- E8 (only generations lexically active for a current and live source, in `Derived`): dropped in round
  six. Decision 51 has an applied publication store its chunks whatever its rank; run with E8 off, the
  150 survey histories differed in `Derived` only by finding 101, which is excused by name.
- E9: in `Derived`, a vector's content, which each implementation generates as its own from the set's
  seed; which vectors, of what text and origin, are compared.
- The known disagreements in `KnownDisagreements.cs`, each cancelling only lines of the exact shape it
  was reduced to (round three: F47 only; rounds four and five: none; round six: the eleven of "Named
  excuses" below, the lead's worklist, each to come out when its fix lands; phase 1A: four, while P1A-1 was built;
  decision 122: two, while its part A was built, and nine, with two partings, while its part B was). None stands now
  ("Decision 122, part B, step 2b").
- F104 and F105, left out of histories rather than excused, because each changes what the worlds hold
  afterwards: a publication of embeddings that would write no vector (another text, a source not
  current and live, a generation whose vectors in the space the site holds; decision 52 has both refuse
  it as invalid), and a pull, completion or forged delivery involving an instance that has adopted no
  incarnation (the model takes part; decision 51). Each is counted as `Excluded F104/F105: ...`.
- F63, a shape left out of histories rather than of comparison: the executor skips a restore that
  would leave two restores of the two sites waiting on each other, one isolated and one rejoining,
  while the other site's newest instance is in maintenance or open isolated (finding 63, a known
  limit kept for gate 0: completing a restore whose peer answers only later). The skip is counted as
  the coverage key `Excluded F63: two restores would wait on each other`: drawn 9 times in the 150
  histories of round four's survey. The check reads the other site's newest instance as it stands when the
  restore is drawn, so it does not see an isolated restore that was stopped before its replay and is started
  only at the convergence point (seed 1085). Since round eighteen's part nine the invariant "a restore left
  replaying" excuses the path seed 1085 took, no wider than the ruling: the instance is the newest of its
  site, in maintenance, replaying, not retired nor stopped at pruned history; the newest instance of its peer
  is opened isolated; and the convergence point's enable of that instance left it opened isolated with no
  refusal (its call was not answered). Counted as `Excluded F63: a restore left replaying beside its peer's
  isolated restore, whose enable was not answered`, ceiling 0.
- Also skipped, as the contract defines them only so (rulings of round three): `ExportSeed` from an
  instance that has adopted no incarnation or was refused by the pruned-history check (59), and
  `Forgery.SecondWrite` of anything but a creation of a row of user history.
- E11 (decision 51, finding 86; it replaced decision 50's E10, which left out only the figures about
  peers): at an instance refused by the pruned-history check, or loaded and not adopted, only its
  restore step, its alert of pruned history and, since decision 73 (M46), its current incarnation (none, or
  the one it names, unpaired) are compared, besides the outcomes; each such comparison is counted as
  `E11 current incarnation compared`.
- F73, with F63 (decision 50): a rejoining restore whose only peer is itself waiting to be seeded or
  restored (its newest instance has adopted no incarnation or was refused by the pruned-history
  check) is skipped and counted as `Excluded F73: ...`.

**3. Site against site.** At each convergence point (`ConvergeStep`) a world is brought to rest by fixed
rules, from what it observes: the newest instance of each site started; every build put on the current
one with the highest removal versions any instance ran (a purge issued under a higher version waits as
unknown at a lower one, D-9); a running instance that refuses writes for a jumped clock, or (ruling F-13, round
eighteen's part fourteen b, seed 3755) one in maintenance, whose read-only reason hides a jumped clock, has its wall
clock set to what its own last corroboration gives, carried forward (the ruling on seed 1073), the second counted as
`Convergence F-13: ...`, no ceiling; not an instance in maintenance under E11 (adopted no incarnation, or stopped at
pruned history), whose readings of the clock the contract does not define; every wall clock set to the earliest among running instances (a backward
jump needs no guard); every link up; the other site registered and enabled at every running instance
not fenced as retired (round five: a stale instance that had deregistered its peer would otherwise
never learn it is retired); every restore or seed in maintenance that has adopted an incarnation
pulled from its peer and completed (twice), every isolated
one enabled; settled; a site the pruned-history check refused seeded again from its peer; then, until
nothing changes and at most three times, peers registered again (a restore that opened may hold its
peer deregistered), a machine rebooted whose site, open since its restore, refuses writes for the true time (T-5, seed 106,817),
the skew deferred anywhere accepted (T-6, also at an instance still replaying),
every instance still in maintenance replayed and completed, and settled. The newest instance of a site
is replayed from the newest instance of the other site that answers (runs, neither in maintenance nor open
isolated) and holds what its mark still needs; failing one, from the newest that answers; failing any, from
the newest instance (ruling F7, and since round eighteen's part ten ruling F-2, which uses for "holds what
the mark needs" the one test decision 57's excuse reads). A site the pruned-history check refused is seeded from
the newest instance of the other site that answers and is not fenced as retired, and replays from it; failing one,
from the newest instance (ruling F-10, round eighteen's part thirteen c: the counterpart for a seed of F7 and F-2,
counted as `Convergence F-10: ...`, no ceiling, since it excuses nothing). A site fenced as deregistered by its peer
that holds no row for the peer (round fifteen, seed 183) or, by ruling F-14 (round eighteen's part fourteen b, seed
3439), a row that is not enabled, is never a puller in a settle and may not register or enable the peer while fenced;
it pulls from the peer explicitly, and once the fence lifts registers the peer, or enables it where its row is
disabled (the second kind counted as `Convergence F-14: ...`, no ceiling). Then every open instance
(open or degraded, not fenced as retired) of each world agrees with every other on `State`: every
register, projection, purge set and selection. Left out: the activity audit events either site
removed on its own schedule (K-3 b); and, while an open instance holds changes for skew because its
acceptance could not be stamped (T-5, seed 91) and its wall clock has not moved since, the pairs that
include that instance, each pair counted as `Excluded: a pair of sites left out while one holds skew on an
acceptance the counter cannot stamp` (ruling V5 of the second review; before it the whole comparison was
left out at such a step). The other open instances are still compared; a planted test shows a difference
between two of them reported beside a third holding skew, and not reported by the oracle before the ruling.
Also left out (ruling F-3, round eighteen's part ten, seed 1347): an open instance that is not the newest of
its site while no instance of the other site answers (each stopped, in maintenance or open isolated); such
an instance has exchanged nothing since and may never learn it is retired. Each is counted as `Excluded F-3:
an older instance left out of the comparison of sites while no instance of the other site answers`, ceiling 0.
Also left out (ruling F-7, round eighteen's part twelve, seed 1973): a delete record (of a page, a document or a
project) whose coordinates are those of a forgery at other coordinates (`Forgery.OtherCoordinates`) the harness
itself delivered in that world. No stream holds those coordinates, so no exchange carries the record beyond the
instance it was forged at, and the claim of convergence is over what streams carry. The rest of the entity is
compared as before; each record left out is counted as `Excluded F-7: ...`, ceiling 0.

**Ceilings.** Every `Excluded` counter has a ceiling over the fixed set (`Floors.Ceilings`, ruling V6): F63
at 2, F-15 at 1 (round twenty: the fixed history `f15-unknown-held`), every other at 0 (F-6 and F-7 among them), what the
fixed set gave when they were set. The floors test fails when one rises
above its ceiling, and a counter not named there has a ceiling of 0.

**Invariants.** After every step: every stream every instance stores runs without a gap from its
lowest row to its highest (T-1, K-1); a refused outcome shows no `Hlc` (round fourteen, R1). Around every
retention run: nothing is purged while the site reported a registered peer not current, and what is
purged was due (X-3): a deleted page or document neither delete-conflicted nor orphaned, a deleted
project without unseen content, or the content of a project purged in the same run (so never what a
current peer restored and this site applied); and the latest delete of each (by the order of the writes, its
HLC with the tie by site and incarnation: ruling F-5, seed 1876; before it, the row stored last) was stored, by its log row,
at least the minimum age before on both clocks of K-2 (round fourteen, R9; the row is stored when
received, so the check may miss a delete that waited in the buffer and never accuses one, and the
running time is compared only where the row's reading is not ahead of the site's). After every expunge
that names a project, in each world: its purges took the pages first, then the documents, each kind in
ascending order of identifier as RFC 9562 byte strings, then the project (X-4, decision 50). After a chunk collection, a
world that collected the generation its own P-8 names lexically active, at a source tied on configuration identifier
(rulings F2 and F-4) that is current in that world's state, is reported; a source no longer current has no lexically
active generation to keep (G-6; ruling F-11, round eighteen's part fourteen b, seeds 3206 and 3454), and one the
projection does not hold is still reported. At every convergence point: nothing is buffered as unknown (except, by
ruling F-12 of round eighteen's part fourteen b, seed 3393, at an instance that is not the newest of its site and is
stopped at pruned history: the convergence point's remedy, a seed, goes to the newest, so it never completes an
exchange and never judges its buffer again, R9's reason; counted as `Excluded F-12: ...`, ceiling 0; and, by ruling F-15 of
round twenty, seed 5025, at an instance that has adopted no incarnation, its adoption refused because the logical counter
cannot stamp and its wall clock not moved since, the counterpart of the excuse a restore left replaying has under decision
61: it takes part in no exchange and can release nothing, I-9 and T-5; counted as `Excluded F-15: ...`, ceiling 1), nor for skew at an
instance that could run the override (one fenced as retired cannot, I-8; nor, by ruling F-1 of round
eighteen's part ten, one that has adopted no incarnation and whose acceptance of the skew at the
convergence point the world refused `NotAdopted`, I-9, counted as `Excluded F-1: ...`, ceiling 0), and no newest instance is
left in maintenance unless refused (pruned history, uncorroborated, fenced), adoption refused by the
counter with no step since (decision 61), waiting on the other site's restore under decision 57's
limit (both newest, both replaying, neither isolated), or waiting on the other site's isolated restore
whose enable at the convergence point was not answered (finding 63's shape, round eighteen's part nine), or
(ruling F-8, round eighteen's part twelve, seed 1970) waiting beside the other site's newest instance, which runs
fenced because its incarnation is retired, while the incarnation of the other site the instance holds as current is
no running instance's and no running, open instance of the other site holds what its mark still needs (a limit of
decision 57's family, with an operator's way out; counted as `Excluded F-8: ...`, ceiling 0), or (ruling F-9, round
eighteen's part thirteen, seed 2631) replaying while what its mark still needs of each stream it has received and holds
in its buffer for skew, its last acceptance of the skew refused because the logical counter cannot stamp (T-5) and its
wall clock not moved since: the counterpart of the excuse that skew held at rest has (counted as `Excluded F-9: ...`,
ceiling 0).

Not checked, and why (R9): the order of retention's purges (X-3 fixes none), and of entities named
together in one expunge or a principal's conversations (neither X-4 nor the contract fixes one); a lost suffix of a stream
(the gap invariant sees one instance's rows only; the comparison of logs at a convergence point shows a
suffix one implementation lost and the other kept, not one both lost); and at an instance refused by the
pruned-history check, or loaded and not adopted, anything but its restore step, its alert of pruned
history and its current incarnation (E11, with decision 73: the contract defines nothing else there; its refusals and that it takes part in no exchange
are compared in the outcomes). Whether an instance has adopted is the world's record: set from every restore report, and
since round twenty also after every start of the service (a start, a restart or a reboot), where an instance recorded as not
adopted now shows a current incarnation (decision 83: a start attempts a refused adoption again and reports nothing).
Since round eighteen's part ten the coverage key `E11 left: an instance compared
in full after E11 applied to it or to the instance its backup came from` counts, once per instance, the day an
instance E11 applied to, or one restored from a backup of such an instance, is compared in full.
## The reducer (deliverable 3)

`Reducer.Reduce` removes steps by halves, quarters and so on down to single steps, keeping a removal
after which the history still fails with the same finding: since round fourteen (R8) the same
comparison and signature, every one of the target's differing lines by its shape (numbers masked) on
its own side, and for an exception the same message. `Reducer.AsTest` prints the result as a test for
the suite, with the options the reduction ran with (comparisons, stop at first, excuses by name), which
fails while the disagreement stands. Every disagreement below was reduced this way.

**The oracle's own tests** (round fourteen, R2): `PlantTests` runs a short history with a difference
planted in what the model's world reports (`PlantedWorld`, through `OracleOptions.Plant`; nothing in
`src` or `Reference` is touched), one per comparison and invariant, and checks that the named
comparison reports it by kind and signature and that the history is clean without it. `CanonTests` and
`ReducerTests` test the canonical form, the pairing and `SameFinding`. With the reviewer's mutant (the
comparison of lines returns nothing) nine of them failed in round fourteen; at `acfe58f` (round eighteen, part
fifteen) 22 of the 75 planted tests fail under it. The mutant empties `Canon.Diff`, which decides comparison 2
only: comparison 1 and comparison 3 decide by equality and use the lines only to name the place, and the invariants
and the counted exclusions do not use them, so the planted tests of comparisons 1 and 3, of the invariants, of
what is left out and of the convergence point's own choices pass under it by construction; they are held by their own assertions, not by this mutant. A
scratch copy for the mutant must not sit inside another repository's working tree: there `git apply` resolves the
patch's paths against that repository and skips every file ("Skipped patch") while exiting zero; part fifteen's
first attempt did so, and the patch was applied again with `GIT_CEILING_DIRECTORIES` set to the scratch copy's
parent, and checked in the source before building. Since part seven of round eighteen two of the planted tests plant a difference of state after a
race whose outcomes agree, through `PlantedWorld.Raced` (the seed of each race a world runs): one that only the
step's own seed gives, which another schedule of the model settles, and one that every schedule gives, which is
still reported.

## Seeded faults (deliverable 4)

`tools/fuzz/faults/` holds 242 patches, and `faults.txt` lists the 217 run (nine for decisions 129 to 131 joined last, under "The model ahead of the product, and the product caught up"; the nine `OF` faults are the review's, round fourteen; OF2 withdrawn and replaced by OF2b in its follow-up, OF7 by OF7b in round fifteen, both patches kept; MA, PF1, PF2, PF2b, PF4, PF5 and MX7 joined after the second review, rulings V1 to V3; G4 to G8, I3, I4, X4 to X6, D3 and D4 in round eighteen, one for each history built for decisions 70 to 74; R3-D7, D5-D5, T3-T4, N-N3, X7-D10, D6-D10 to D9-D10 and N2-N3 for decision 75, K3-K2 and D10-D1 for decision 76, G9-G5 (M67) and I5-I7 (finding 147) for decision 77; twenty-two in round eighteen, part fifteen, one for each history built for findings 148 to 153 and the model's M68 to M84 but M79, under decisions 78 to 82; four in round twenty, one for each of finding 154 and the model's M85 to M87, under decision 83; six in round twenty-one, one for each of findings 155 and 156 and the model's M88 to M91, under decision 84, and one in its second part, for finding 157, under decision 85; three in P1A-0 for the ledger, L1 to L3, and seven for going back and registering again, I17 to I20 and K7 to K9, with I21 kept and not run, under "P1A-0", and two after decision 97, I22 and I23, under "P1A-0, after decision 97"; the later ones under the P1A-0 sections that follow, K11 to K13 under "P1A-0, after decisions 101 and 102", K14 under "P1A-0, the open seeds of the hosted surveys", and D104a, D104c and D104d, with D104b kept and not run, under "P1A-0, decision 104", and D106a to D106g under "Decision 106, part two"): two or three for each rule family (T, I, R, P, D, X, G, K), one
for comparison 1 (incremental against recomputed) and one for comparison 3 (site against site); the
family faults prove comparison 2. The script applies each to a scratch copy of the committed tree (no
hook in `src`), builds it and runs the fixed seeds with only the comparisons named, until the first
finding, and fails if a patch no longer applies or a fault is not found. Every patch applies to the
tree after the merge of round six's fixes. Round seven rewrote R2 and P2 and replaced G2 and X2 (now X3),
below.

A list of the same faults seeded into the reference model behind a switch in `Reference/` would be a
cheaper second proof; it is proposed, not built.

## Seeded faults found

The latest runs are P1A-0's (under "P1A-0"): I17 to I21 and K7 to K9, each against its own history, and I21 by `-Only`; before them L1 to L3, and the five faults made again with I8-I7, each by `-Only`. Before them, round twenty-one's third part's (under "Round twenty-one, third part"): the new fault I16-I5, found by what
its line names, by `-Only`. Before it, round twenty-one's second part's (under "Round twenty-one, second part"): the new fault
T9-T5, the mended T5-T5 and two that patch the same file, each found by what its line names, by `-Only` (not the whole script). Before them,
round twenty-one's first part's (under "Round twenty-one"): the six new faults, each found by what its line names, by
`-Only`. Before them, round twenty's (under "Round twenty"): the four new faults and two that ran
before, each found by what its line names, by `-Only`. Before them, round eighteen's (under "Round eighteen"): the
twelve new faults, each found by what its line names, by `-Only`. Before them, the second review's (under "The second review of the
fuzzer"): all 35 found, each by what its line names. Before it, round seventeen's (under "Round seventeen, after the model's fixes for the expunge's
outcome and the second adoption"): all 28. The table below is round fourteen's.

Round fourteen's run (`pwsh tools/fuzz/run-seeded-faults.ps1 -Limit 900`, nothing excused, `-Out` outside every checkout; the 20 core seeds of round fourteen and extended seed 3, then 22 added): the baseline found nothing (21 histories, 261 s; 22 histories, 280 s with seed 22). A fault counts only when the first finding is the comparison or check its line names (R3). **25 of the 28 are caught that way; G3, OF2 and OF7 are not, and the script exits non-zero.** Twenty-two were caught at commit `2a27e47`; OF1, C1 and D2 again at the next commit, after a pairing conflict was moved behind its step's comparisons (OF1 had been caught first by the `pairing` finding its difference brought) and seed 22 joined the extended set. Only extended seeds catch D2 (seed 3) and C1 (seed 22).

| Fault | Breaks | Seed | Histories | Seconds | Found by |
|-------|--------|-----:|----------:|--------:|----------|
| T-receiver-clock-does-not-advance | T-3 | 148 | 1 | 7 | product against model |
| T2-two-stamps-share-an-hlc | T-3 | 148 | 1 | 6 | product against model |
| I-fence-merged-by-minimum | I-3 | 135 | 7 | 64 | product against model |
| I2-fence-not-raised-to-the-received-sequence | I-3, I-5 | 135 | 7 | 65 | product against model |
| R-higher-write-loses-a-field | R-1, R-2 | 148 | 1 | 7 | **the product's own check throws** |
| R2-a-replay-counted-as-applied | D-7, R-1 | 20 | 4 | 43 | product against model |
| P-key-suffix-starts-at-3 | P-3 | 110 | 2 | 29 | product against model |
| P2-keys-compared-without-normalising | P-3 | 110 | 2 | 28 | product against model |
| D-waiting-change-not-judged-in-the-batch | D-5 | 31 | 3 | 32 | product against model |
| D2-an-update-before-its-row-is-not-held | D-1 | 3 (extended) | 21 | 212 | product against model (before the product's check, for the first time) |
| X-attachment-purge-keeps-its-row | X-5, X-6 | 79 | 5 | 46 | product against model |
| X3-a-received-stub-moves-the-clock | X-2, T-3 | 148 | 1 | 12 | product against model |
| G-lower-extractor-ranks-higher | P-8, G-6 | 110 | 2 | 24 | product against model |
| G2-the-inactive-configuration-ranks-higher | P-8 | 50 | 8 | 72 | product against model |
| G3-the-lower-chunker-ranks-higher | P-8 |  | 22 | 212 | **not found**; nor in 100 more clean histories of seeds 1 to 150 |
| K-pruning-before-the-minimum-age | K-1, K-2 | 148 | 1 | 10 | product against model |
| K2-pruning-without-acknowledgement | K-1 | 56 | 10 | 99 | product against model |
| C1-incremental-tree-only-on-creation | comparison 1 | 22 (extended) | 22 | 142 | incremental against recomputed alone |
| C3-received-page-update-not-applied | comparison 3 | 31 | 3 | 25 | site against site alone |
| OF1-X8-period-start-ignored | X-8 | 132 | 15 | 149 | product against model |
| OF2-X3-retention-purges-a-delete-conflicted-page | X-3, P-5 |  | 22 | 209 | **not found, and cannot be**: P-5 makes delete-conflicted the opposite of deleted (`ContentLiveness.Of` returns `(deleted, !deleted)`), so the condition the patch drops is always true where it is read |
| OF3-I6-restore-opens-before-its-mark | I-6 | 148 | 1 | 18 | product against model |
| OF4-T4-skew-bound-doubled | T-4 | 16 | 18 | 165 | product against model |
| OF5-D7-superseded-recorded-applied | D-7 | 148 | 1 | 8 | product against model |
| OF6-D9-buffered-unknown-alert-drops-a-change | D-9 | 148 | 1 | 12 | product against model |
| OF7-X7-stopped-expunge-writes-no-audit-event | X-7 |  | 22 | 213 | **not found**: an expunge stopped part-way is reached only in histories that first meet F-R1a or F-R1b (below); nor in 97 more clean histories |
| OF8-X3-retention-ignores-the-minimum-age | X-3, K-2 | 66 | 6 | 55 | product against model |
| OF9-T4-skew-exactly-at-the-bound-deferred | T-4 | 16 | 18 | 164 | product against model |

G3 was found by extended seed 3 in round thirteen; the widened generator draws seed 3 otherwise. A seed among 151 to 300 was not searched for it. OF2 is the review's own fault and changes nothing a history can observe; widening the generator cannot reach it (R3.3 asks for the generator, not the fault, to change). OF7 waits on F-R1a and F-R1b.

Earlier: round ten's run found every fault by the same seed and comparison as round eight's, below (the
baseline 23 histories in 336 s, the machine shared). Round eight's run (`pwsh tools/fuzz/run-seeded-faults.ps1`, on the merged code of
`feature/p0-17-model-fixes-7`, over the 21 core and 2 extended seeds): the baseline found nothing (23
histories, 281 s), and **every fault run was found; the script exits zero.** Nineteen of the twenty
patches run; the restored original X2 is kept out with its reason (below). Seconds are the fuzzer's run,
after the build; each run stops at the first finding.

| Fault | Breaks | Comparisons | Seed | Histories | Seconds | Found by |
|-------|--------|-------------|-----:|----------:|--------:|----------|
| T-receiver-clock-does-not-advance | T-3 | product-model | 108 | 1 | 7 | product against model |
| T2-two-stamps-share-an-hlc | T-3 | product-model | 108 | 1 | 6 | product against model |
| I-fence-merged-by-minimum | I-3 | product-model | 13 | 7 | 64 | product against model |
| I2-fence-not-raised-to-the-received-sequence | I-3, I-5 | product-model | 13 | 7 | 65 | product against model |
| R-higher-write-loses-a-field | R-1, R-2 | product-model | 108 | 1 | 8 | **the product's own check throws** |
| R2-a-replay-counted-as-applied | D-7, R-1 | product-model | 115 | 4 | 40 | product against model |
| P-key-suffix-starts-at-3 | P-3 | product-model | 108 | 1 | 11 | product against model |
| P2-keys-compared-without-normalising | P-3 | product-model | 115 | 4 | 42 | product against model |
| D-waiting-change-not-judged-in-the-batch | D-5 | product-model | 108 | 1 | 12 | product against model |
| D2-an-update-before-its-row-is-not-held | D-1 | product-model | 90 (extended) | 22 | 209 | **the product's own check throws** |
| X-attachment-purge-keeps-its-row | X-5, X-6 | product-model | 108 | 1 | 10 | product against model |
| X3-a-received-stub-moves-the-clock | X-2, T-3 | product-model | 35 | 12 | 99 | product against model |
| G-lower-extractor-ranks-higher | P-8, G-6 | product-model | 115 | 4 | 43 | product against model |
| G2-the-inactive-configuration-ranks-higher | P-8 | product-model | 134 | 17 | 145 | product against model (the shape `GenerationsUnderTwoConfigurations`) |
| G3-the-lower-chunker-ranks-higher | P-8 | product-model | 265 (extended) | 23 | 218 | product against model |
| K-pruning-before-the-minimum-age | K-1, K-2 | product-model | 37 | 5 | 48 | product against model |
| K2-pruning-without-acknowledgement | K-1 | product-model | 130 | 2 | 28 | product against model |
| C1-incremental-tree-only-on-creation | comparison 1 | incremental only | 116 | 14 | 79 | incremental against recomputed alone |
| C3-received-page-update-not-applied | comparison 3 | site-site only | 106 | 10 | 45 | **site against site alone** |
| X2-quoted-text-kept-when-the-root-is-purged | X-5 | withdrawn (decision 54) | | | | no history reaches the line it changed: a message arriving after its cited source's page was purged has that page in its purge scope and is stored as a stub, and a local write citing a purged page is refused as purged; X and X3 stand for the family |

Sixteen are found by a comparison: fourteen by the product-against-model comparison alone, C1 by the
incremental-against-recomputed comparison alone, C3 by the site-against-site comparison alone. **R and
D2** are still found only because the product's own check throws: with the shapes, R at the first
seed (108, also 24 in round seven), D2 at seed 90 (also 67 and 132 before); no history tried found
either by a comparison first, since the check runs at the first write the fault touches.

History of the faults: round one wrote ten; round six added the second of each family and C3; round
seven rewrote R2 and P2 (they changed nothing the search reaches) and replaced G2 and X2, whose shapes
no history held; round eight restored G2, now reached by its shape, kept the replacement as G3, and
restored X2, which stays out of the run for the reason above.

## Budgets

Measured on the development machine (Windows, SQLite in memory), each world built afresh per history:

- **Fixed seeds and histories in four lanes (P1A-1): the budget is 400 s alone**, by the lead's ruling; it was 300 s, with a target of
  270 s, and what is below speaks of that. 175 histories and 15 seeds took 336 s on a quiet machine. When the set grows past 400 s, histories move to the hosted run by the
  V8 criteria (no seeded fault's first finder, and no floor held alone).
- **Fixed seeds and histories in two lanes (round eighteen, part four):** 13 core seeds and 53 histories took 270 s
  in one lane and 159 s in two, back to back with the machine otherwise idle as far as could be seen (166 s to
  200 s for two lanes and 280 s to 721 s for one while another engineer's suites ran). Within the budget of 300 s
  alone and the target of 270 s, in two lanes; this machine has 16 logical processors, and with fewer than two the lanes gain nothing.
- **Fixed seeds and histories (round eighteen), under load:** one run of the 17 core seeds and 47 histories took
  604 s (the seeds 306 s, the histories 298 s; the twenty new histories 90 s). The faults script's baseline over
  14 core seeds, 2 extended and 48 histories (64 runs) took 405 s, and after decision 74's merge over 13 core
  seeds, 2 extended and 53 histories (68 runs) 323 s, both under load. Expected alone, by the per-item
  proportions of the first run, with 13 seeds and 53 histories: about 344 s, over the budget of 300 s (see "Round
  eighteen"). Not measured alone.
- **Fixed seeds and histories (the second review):** the 17 core seeds and 26 fixed histories took 257 s in
  the suite's fixture alone (with 18 seeds, 273 s, so 72 left; see the review's V8); the whole fuzzing
  project, 115 tests, 271 s. The budget is 300 s alone; the target for room is 270 s. The faults script's
  baseline over 18 core, 3 extended and 26 histories (47 runs, before 72 and 3 left), 322 s; the whole
  script, baseline and 35 faults, about 4250 s (71 minutes, from its files' times).
- **Fixed seeds and histories (round seventeen):** the 18 core seeds and 22 fixed histories took 260 s
  in the suite's fixture, possibly under load (with 15 histories 252 s, the seeds 211 s and the
  histories 41 s; with 20 histories 257 s); with 20 seeds and nine histories they had taken 279 s and
  292 s. The budget is 300 s alone; the target for room is 270 s. The faults script's baseline, core,
  extended and the histories, 313 s (43 histories).
- **The surveys (the second review):** 1451 s to 2313 s (e the cheapest, n the dearest), one at a time,
  possibly under load.
- **The surveys (round seventeen):** 150 histories of 40 steps each, 1433 s to 2303 s (survey e the
  cheapest, n the dearest), one at a time, possibly under load.
- **The seeded faults (round seventeen):** the whole script, baseline and 28 faults, 2530 s.
- **Fixed seeds (round fourteen):** the 20 core seeds took 237 s in the suite's test and 252 s alone with
  the machine busy; the faults script's baseline over core and extended, 261 s to 280 s. The budget is
  300 s alone.
- **Fixed seeds (round eight):** the core set, 21 histories of 40 drawn steps with the shapes, both
  implementations in lockstep with every comparison after every step, is what the suite runs: about
  200 s to 240 s, measured while another run shared the machine (203 s in the test, 238 s as the faults
  script's baseline). The budget is 300 s alone; the core holds every restore mode and every floor, so
  CI's slower machine has some room. The extended set (90, 265) is run only by the faults script: core
  and extended together took 281 s there. Round seven's 30 seeds took 290 s alone, which is why the set
  was split. Inside the whole suite the fuzzing project runs beside the replication tests (about 15
  minutes) and does not lengthen it: in round eight's final run the fuzzing project took 8 min 57 s
  beside the replication tests' 16 min 13 s, and the whole suite, 1759 tests, 16 min 20 s.
  (Round one's 28 seeds took 110 s alone, 5 min 45 s inside the whole suite, budget 150 s;
  the histories now restore, seed and converge much more, and cost about twice as much each.)
  The smoke run of the long entry point adds one history (about 5 s).
- **A history** costs 4 to 15 s with both implementations and every comparison (2 to 4 s in round one), about a third of that
  with the product alone; the first in a process pays for compilation (about 5 s more).
- **The long run:** 1800 s by default; round thirteen's ran 73 histories (default weights, 60 steps), round fourteen's 72.
- **The seeded faults:** a scratch copy restored and built once (about 1 minute), the baseline over the
  fixed seeds, then per fault a build of the changed project (under a minute) and the fixed seeds until
  the first finding. Measured times are under "Seeded faults found".
- **The reducer:** at most 20 minutes per history; the reductions above took 1 to 20 minutes.

## The ledger (P1A-0)

The comparisons above set two things side by side: product against model, site against site. A change that both
worlds, or both sites, lose alike is invisible to every one of them. The ledger (`Ledger.cs`, the comparison
`Ledger`) is the harness's own record, kept in each world from what that world's engine reports as it happens; it
asks neither the product nor the model what should have happened.

**What it notes.** After every action, and after a race, it reads every instance's replication state and log.
A row of an instance's own current stream that it has not seen before is a change that instance committed: its
coordinates, identifier and envelope (entity, operation, HLC, payload) are noted with the instance that wrote it,
and whether that instance had gone back (I-10) when it wrote it. A change forged by `DeliverForged` is never noted.
For every instance it keeps what the instance has held, and for every artefact what it holds: a backup holds what
its instance held when it was taken, a seed what its exporter held up to the seed's starting cursors, a restored or
seeded instance starts with its artefact's holding, and `PutBack` replaces the instance's holding with the
backup's.

**What it judges.** At each convergence point, at every newest instance that is open (or open and degraded):

- every row it holds, not forged and not rejected, is a noted change, with the identifier, coordinates and, where
  both are whole, the content that was committed;
- every noted change is received by the cursor of its stream and held, or held in another form where its purge is
  held there too (`Ledger a stub or purged`), or is named, from the ledger's own record, as exactly one of:
  - **written after going back** (`Ledger written after going back`): its writer had gone back when it wrote it;
  - **above a fence** (`Ledger above a fence`): the instance judged holds the writer's incarnation retired with a
    fence below the change, and no instance of any other site ever held it: the writer never reported it (I-8);
  - **lost with its instance** (`Ledger lost with its instance`): every instance that held it is stopped, gone
    back, replaced or put back, or no longer holds it.
  - **held only where it cannot be served from** (`Ledger held only where it cannot be served from`): the only holders that
    answer exchanges have pruned the stream below the instance judged's next sequence (their lowest row of it is above the
    cursor plus one), so they cannot serve it (I-7, K-1); a holder that can serve still makes it a finding.
  - a change held as a stub whose purge is a noted change named above a fence or lost with its instance is counted as
    `Ledger a stub whose purge is lost`, not found.

  Before any name is given, the ledger asks who could still give the change, and to whom: if an instance that
  answers exchanges (open or degraded) holds its row, the change is not lost, and not receiving it is a finding.
  An older instance of the writer's own site is not counted as such a holder where the change was written before its writer went back,
  the instance judged is past its sequence and the writer shows GoneBack (seed 104,136, under P1A-0): it has a name of its own.
  One holder is not asked (decision 97): an older instance of the other site that holds a change written after going
  back, where the instance judged holds another noted change at its coordinates; neither serves the other anything of
  that stream, so the change is named written after going back.
  A change held only at a newest instance that is in maintenance or isolated is left out and counted
  (`Excluded ledger: ...`, with a ceiling). A cursor at or past a change whose row the instance never held, with
  no other noted change at those coordinates held there, is a finding, as is a change held above its cursor.
  One more is a finding, not a name: a change whose row was removed at a newest instance that is open and once held it
  (X-3 removes a row only once the peer has received it). A change lost with its instance at or below the fence the
  instance judged holds is counted apart as well (`Ledger lost with its instance, at or below a fence held`): I-7 lets a
  fence name changes nobody can give, since a mark set there falls with what the peer reports.

A newest instance that is not open is not judged, and is counted by its mode. Each name has a counter, and each
counter a floor over the fixed seeds; the ledger's findings come after every other comparison's at a convergence
point, so a fault another comparison finds keeps its first finding.

**What it cannot see.** The contract gives a cursor no identifier (`StreamCursor` has none), so where no row is
kept the ledger cannot tell which change a cursor counted, only whether a noted change sits at that sequence; a
backup's or a seed's contents are not observable, so they are taken from the instance when the artefact is made
(a seed only up to its starting cursors); and whether an instance reported a change before it was lost is not
observable either: the ledger takes "held at an instance of another site" for "reported". A change committed and
lost within one action would never be noted; no action does that today.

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
  fixed seeds were chosen around it, and the fixed seeds of round one stand only as a smoke run. The
  lead ruled (decision 49): `reviews/P0-17-findings-3.md`.
- **Round four** lifted round three's excuse (F47); `KnownDisagreements.All` is empty. Following the
  rulings, the executor exports a seed only from an instance that has adopted an incarnation and was
  not refused by the pruned-history check (59), forges a second write only from a creation of a row
  of user history (`Forgery.SecondWrite`), and leaves finding 63's shape out by name (below, under
  "Exclusions"; since round eighteen's part nine the invariant excuses the path past that check that seed
  1085 took). 62 of the 150 survey histories are clean; what still differs is in "Round four: what
  still differs". It is more than eight shapes, so again no fixed seeds were chosen, no seeded fault
  was run, and the floors stand at round one's. Ruled as decision 50: `reviews/P0-17-findings-4.md`.
- **Round five** merged the fixes of round four (decision 50), registered the peer at every running
  instance at a convergence point, and added E10 and F73. 89 of 150 are clean; what still differs,
  with findings 70 and 72 traced and 55 reproduced, is in "Round five: what still differs". It is
  again more than eight shapes, so the instrument was not finished. Ruled as decision 51:
  `reviews/P0-17-findings-5.md`.
- **Round six** merged the fixes of round five (decision 51), replaced E10 by E11, compared the
  policy row's origin and ran the survey with E8 off. 122 of 150 are clean; twelve shapes differ,
  one of them the oracle's ("Round six: what still differs"). After the rulings (decision 52) the
  fuzzer mended its own (112), excused the others by name, dropped E8, chose the fixed seeds again,
  raised the floors and ran every seeded fault (12 of 18 found). Then both sides' fixes for round six
  were merged and every excuse lifted: 132 of 150 are clean, and eight shapes still differ ("After the
  fixes of round six"), so it stopped there again. Ruled as decision 52: `reviews/P0-17-findings-6.md`.
- **Round seven** (the eight shapes, ruled as decision 53: five the model's, 113 the product's, 114 and
  116 being traced) left them unexcused, since no fixed seed meets them, and finished the instrument
  around them: the faults not found were reached ("Seeded faults found"), the counters the fixed seeds
  missed were reached where a clean history holds them, and the fixed seeds were extended within the
  budget. The reference model's own record is `reviews/P0-17-model.md`.
- **Round fourteen** answered the adversarial review of the fuzzer (rulings R1 to R10); nothing is
  excused. Its record is "Round fourteen" below.
- **Round fifteen** merged the fixes of decision 62, compared an expunge's purges in full order and
  added fixed histories; nothing is excused. After the lead's rulings the worlds mint identifiers of
  one millisecond in the order the history gives, a tie of P-8 decided by `ConfigId` is held per world,
  OF7 gave way to OF7b, the shape for T-5 reached its point, and incarnations order as adopted, the same
  in both worlds, so R5's exception is gone. Its record is "Round fifteen" below.
- **The second review of the fuzzer** (rulings V1 to V8): identifiers of one millisecond fall as minted on a
  share of histories, four fixed histories and seven seeded faults joined, every hand-built history asserts
  what it reaches, the site comparison leaves out only the pairs with an instance holding skew, the exclusions
  have ceilings, and 72 and extended seed 3 left. Its record is "The second review of the fuzzer" below.
- **Round eighteen** (decisions 70 to 74, ruling F7): twenty-four fixed histories and twelve seeded faults joined,
  one of each for every difference ruled; E11 compares the current incarnation of an instance that adopted none;
  26, 63, 107 and 150 left the core under V8, their floors held by `floors18` and `floors18-derived`; the model's
  fixes for decision 74 were merged and the surveys run again. Its record is "Round eighteen" below.
- **Round twenty** (decision 83, ruling F-15): the five seeds a hosted survey found not clean were ruled, and a fixed
  history and, but for the oracle's own, a seeded fault joined for each; F-15 leaves out what an instance whose adoption
  the logical counter refused holds as unknown; the oracle's record of adoption sees an adoption at a start of the
  service. Its record is "Round twenty" below.
- **Round twenty-one** (decision 84): the six seeds of two ranges never drawn that were not clean were ruled; for each a
  fixed history and a seeded fault joined, four of the histories shortened under their faults. A history built by hand
  found one more difference, ruled as decision 85 and fixed in the product as finding 157; its history and fault joined in
  the second part. One seed of the next range (6817) was ruled as decision 86 and fixed as finding 158: the third part. Its record is "Round twenty-one" below.

## Round six: what still differs

Changes to the instrument: E11 replaces E10 (decision 51, finding 86): at an instance refused by the
pruned-history check, or loaded and not adopted, only its restore step and its alert of pruned
history are compared, besides the outcomes (that it refuses writes and takes part in no exchange).
`ProjectModelPolicyView.Origin` is compared as part of the state. `ALEXANDRIA_FUZZ_E8=off` switches
E8 off; the trace of `ALEXANDRIA_FUZZ_TRACE_TYPE` names each log row's entity.

Survey of seeds 1 to 150 with E8 off: **122 clean**. Findings 99 and 100 did not recur (their seeds
are clean). F63 was drawn 9 times, F73 twice. Each shape is reduced; its trace (both sides, every
step) is `u<seed>\trace-1.txt` beside the reduced test `w<seed>\reduced-test.cs` in the run's
scratch directory.

| No. | Reduced history | Product | Model | Rule | Wrong |
|-----|-----------------|---------|-------|------|-------|
| 101 | page at A, settle; attachment at B; B deletes the page; chunking configuration; settle; generation of the attachment at B; settle (seed 14; also 34, 42, 46, 130, and the two embedding removals of seed 12) | the publication applied at A, its chunks held | applied, no chunks held | decision 51 (81): an applied publication stores its chunks whatever the generation's rank | model |
| 102 | backup A; 91 days; settle; B prunes; restore A rejoining, stopped (refused); a write at A#2 (seed 65; also 63, 68, 89, 119) | refused `NotAdopted` | refused `ReadOnly`, `Maintenance` | decision 51 (86) says it refuses every write, not with which refusal | to rule |
| 103 | seed exported at B; configuration at A; converge; 91 days; B prunes; A seeded from the old seed (refused) (seed 131; also 81, 82) | one `PrunedHistory` alert, origin B | two: origin null and origin B | decision 51 (96): the alert names the peer on every path | model |
| 104 | space, profile, role at A; settle; page at B; settle; generation at A; a new revision at A; `PublishEmbeddings(A)` for the old revision (seed 117; seed 25 the same for a page in a project A deleted; also 74, 86) | committed with no change | writes the set | G-5 (only a current and live source is embeddable); decision 51 (85) refuses a publication that writes no vector | to rule |
| 105 | audit at A; backup B; 91 days; settle; A prunes; restore B rejoining (refused); convergence (seed 11; also 83) | the convergence's pull from B#2 is unreachable; completing it reports no incarnation | the pull completes; completing reports incarnation #3 | decision 51 (86): such an instance takes part in no exchange | model |
| 106 | 10 seconds; A pulls from B; backup B; restore it isolated, beside (seed 64) | B#2's running time 10 s | 0 | decision 50 (K-2): the counter is stored with every transaction the site commits; serving the pull stores A's report at B | model, to check |
| 107 | settle; 91 days; A prunes; link down; seed exported at A; B seeded from it, not reaching A (seed 71) | `Lag[A/#1] = 0` | no lag entry | T-7 and decision 51 (89) | to rule |
| 108 | B restored rejoining and completed; B#2's clock 90 s ahead; B deregisters A; 91 days; B prunes; page at B#2; convergence (seed 51) | the seeded A#2's HLC-ahead alert names A | names B | decision 51 (83); A#2's HLC took its physical time from its exporter at the seed, then its own stamp | to rule |
| 109 | converge; B on rules 2, minimum 2; seed exported at A; B seeded from it, stopped; B pulls from A (refused in maintenance) (seed 47) | no alert at B#2 | `PeerBelowMinimumRuleVersion` for A, though B#2 holds no report from A (`ReportedRules` null) | the alert is about the peer's reported rules | model, to check |
| 110 | project, settle; space, profile, role at A; page at B; settle; generation (extractor 2) at B; settle; the embedding reconciler at A (seed 77) | queues the page's revision for local embedding | queues nothing | G-7 | to check |
| 111 | project; converge; A 3 hours ahead; page, attachment and second revision at B; settle; expunges at A; the same at A; settle; expunge at B (seed 41; also 87) | the skew alert names the deferred changes | also names a change that is not deferred (`A/#1#15`) | decision 51 (95) | model |
| 112 | project, settle; A reboots an hour ahead (synchronised); pages at B; label at A; converge; page at B; settle; expunge the project at A (seed 143) | purges the two pages in the ascending order of its identifiers | in the ascending order of its own | each implementation mints its own random identifiers, so the order of two pages created in the history differs between the worlds | the oracle's: it must not pair purge coordinates across worlds within one expunge, and should check X-4's order in each world as an invariant |

**E8.** With E8 off the only differences in `Derived` are row 101's: the model does not hold the
chunks of an applied publication of a generation whose source is not live. Nothing else in the 150
histories needs E8, so it was dropped and 101 is excused by name.

## P1A-0

Part D, first half: the ledger (above), its planted tests, three seeded faults of its own, the twelve tests that waited for
C-135 run again, and five faults made again on the product's moved code. The generator did not change, and no seed draws
anything other than it did. Timings were taken while other test runs shared the machine; none judges a budget.

**Planted tests** (`LedgerTests.cs`, model worlds driven directly). Each name is reached where it is due, and planted where
it is not, through a plant at the observation that hides rows, lowers or keeps a cursor, shows rows as stubs, or adds a
fence or a row:

| Name or check | Reached by | Planted wrongly, and what objects |
|---|---|---|
| lost with its instance | backup, write, put back, settle | the change hidden from the peer while an instance that holds it answers: "a committed change not received while an instance that answers holds it" |
| above a fence | backup, write, restore replacing the instance, settle | the restored instance shown without a change the peer received, with a fence below it: the same finding |
| written after going back | backup, write, settle, put back, write, settle | put back to the state it had, so nothing went back, and the peer shown without the change: the same finding |
| a stub or purged | page, settle, expunge, settle | a stub shown where no purge is held: "a change held in another form where its purge is not held" |
| received by its cursor | every settled change | rows hidden from before a settle, the cursor kept: "the received cursor passed a committed change the instance never stored" |
| committed with the content held | every held row | a row no instance committed: "a change stored that no instance committed" |

**Seeded faults.** Each is put into the product and the model alike, so it loses a change at both sites and in both worlds.
The fixed history `ledger-stale-tail` (9 steps) holds them: A is restored beside its running instance; the old instance,
not yet told, creates a page and updates it; the peer, on a build that does not know a page update, pulls from it, and the
old instance fences itself in that pull and reports what it wrote (I-8). With each patch applied, that history with every
comparison but the ledger runs clean to its end, and the ledger finds the change lost:

| Fault | What it breaks | The ledger's finding in `ledger-stale-tail` | `-Only` (comparison `Ledger`, fixed seeds) | Without the ledger, at the seed that found it |
|---|---|---|---|---|
| L1-I8 | an instance whose incarnation is retired gives its own fence one below what it wrote | a committed change not received while an instance that answers holds it | found at seed 135 | 135 clean; 148 clean |
| L2-D5 | the received cursor of another site's retired incarnation is moved to its fence as the fence is merged | the received cursor passed a committed change the instance never stored | found at seed 148 | 148 clean; 135 found by the invariant "a restore left replaying" |
| L3-D1 | a change that would wait for an entity not held, or for a kind not known, is dropped from its batch and the cursor passes it | the same two findings | found at seed 148 | 148 found first by the invariant "a stream stored with a gap"; 135 clean |

L3 is planted at both reasons for waiting because, with two sites, a change of an instance's stale tail cannot wait for an
entity the peer does not hold: both sites hold every entity the old instance knew. The history reaches it through the kind
the peer's build does not know (D-9).

While L1 was made, a first form of it set the instance's own fence one below its head where it merges. The model's commit
check of I-3 (`AssertNoFenceBelowItsCursor`) threw at once, since it reads the instance's own stream as received to its
head; the product's (`SiteDbContext.CheckFencesBeforeCommit`) reads cursor rows only, so it holds no row for the
instance's own stream and passed. Left for the lead. A first form of L2 that kept the cursor's identifier made the old
instance find it had gone back at the convergence point; there the product showed no `SelfFenced` alert and the model kept
it active beside `GoneBack`. That was reached only under the fault, and is left for the lead, not reduced.

**The five faults made again**, and I8-I7, each run alone by `-Only`:

| Fault | Found by | Seed | Histories run | Seconds | First finding |
|---|---|---|---|---|---|
| I5-I7 | `f147`, as its line names | 1198 | 83 | 246 | outcome differs at outcome.Step |
| I7-I6 | `f150`, as its line names | 1890 | 87 | 253 | Report differs at Report.Alerts |
| T4-T5 | `m85`, as its line names | 4546 | 108 | 282 | Replication differs at Replication |
| T5-T5 | `n61`, as its line names | 61 | 24 | 174 | State differs at State.Registers.AuditEvents |
| T7-T5 | `m90`, as its line names | 6062 | 116 | 303 | outcome differs at action |
| I8-I7 | `m73`, as its line names | 1900 | 96 | 263 | Report differs at Report.Alerts |

Each run's baseline, the fixed seeds and histories with every comparison and the ledger, found nothing (122 histories,
392 to 570 s). The first runs of T5-T5, T7-T5 and I8-I7 failed before their baseline, on a path too long for the native
SQLite library under an output directory named after the fault; with a short `-Out` each ran as above.

**Measures.** The fixed set whole (its seeds and histories, 122 in all, run one after another as the faults script runs
way): with every comparison but the ledger, 122 histories in 366 s, all clean and compared to the end; with the ledger,
390 s, the same. The ledger costs about 7% there, most of it in reading every instance's log after each action. In the
suite, where the fixed set runs in lanes, it took 496 s and reached 4,026 received, 142 a stub or purged, 14 above a fence,
8 lost with its instance, none written after going back, nothing left out, and two newest instances not judged while
in maintenance. The long run's seeds 1 to 60 (`run-long.ps1`, default weights) under the ledger: 1 to 51 in 1,435 s
within its budget of 1,400, then 52 to 60 in 255 s; all 60 clean and compared to the end, with 21,111 received, 1,151 a
stub or purged, 304 above a fence, 120 lost with its instance, and six newest instances not judged in maintenance. The
ledger found nothing in the product, the model or a rule in either set.

### Part D, second half: going back and registering again

**Steps.** `PutBack` puts the instance a backup was taken of back to that backup in place (no restore, the same
incarnation; I-10). `RegisterPeer` registers a peer with a number of purges acknowledged: none, the exact number, one
too high or one too low. The number is worked out when the step runs, from the last `Unacknowledged` refusal the
instance gave for that peer (no observation shows the count), and is the same in both worlds; with no refusal shown
the step is skipped ("no number of purges shown"). `ExportSeed` at an instance gone back is outside the contract and is
skipped. A forged change that reuses coordinates (`DeliverForged`, `ReusedCoordinates`) is now also skipped where the
receiver has not received the stream through the original (decision 95): a put back can leave an original held where
the cursor no longer passes it.

**Seeds' boundary.** The new steps are a family of their own, `GoneBack`, drawn only from
`Generator.FirstSeedThatGoesBack` (100,001) up; below it the family's weight is 0 whatever the weights say, and no other
draw reads anything new, so every seed known before draws what it drew (`GeneratorBoundaryTests` compares the drawn
histories of the fixed and extended seeds, seeds 1 to 400 and 100,000 with the family weighted 0 and 50). From 100,001
up the family has weight 10 and draws, out of ten: a put back that loses a change its peer received, then writes before
the next exchange, then an exchange (three); a put back that loses nothing (one); a seed taken from a site and that site
put back (one); a peer deregistered, a page deleted (and now and then another expunged), 91 days, retention (and now and
then pruning), then the peer registered with no number, with one drawn, and, two times in three, with the exact one
(two); a backup of any instance (one); a put back of any backup taken (two). A site put back is replaced, now and then,
by a restore of a backup of it or a seed from its peer before the next convergence.

**Oracle.** An instance gone back (`Mode GoneBack`) is left out of the checks at rest like a stopped one
(`Gone back at rest: ...`). At a convergence point the newest gone-back instance is replaced as an operator would, by a
seed exported from its peer's newest instance, then pulled and completed (`Convergence I-10: ...`); where the peer has
no instance that answers and has adopted, it is left (`Excluded I-10: ...`, ceiling 0). A peer deregistered is
registered again, and where its refusal showed a number, registered with that number (`Convergence K-4: ...`). Two
invariants: no instance is gone back (mode or restore step) without a put back in its own past or in the past of an
instance its artefact came from; and at rest no open instance holds, in its own current stream, another change than an
open instance of the other site holds at the same coordinates (forged sequences and rejected rows aside). A restore
that stops before its adoption because its loaded rows have gone back is compared as one not adopted (E11), with its
mode and its `GoneBack` alert. Each has a planted test (`PlantTests`).

**Fixed histories.** Nine, each held to its steps and facts:

| History (seed, steps) | What it holds |
|---|---|
| `i10-responder-identifier` (7002, 13) | A put back after B received a page, and another page written at the same sequence; B pulls: A, the responder, finds by identifier that it has gone back (step 8); then A's pruning and retention remove nothing and a label is refused `ReadOnly/GoneBack` |
| `i10-responder-sequence` (7003, 8) | A put back before a page B received; B pulls a handshake only: A, the responder, finds by sequence alone that B holds more of its stream (step 7) |
| `i10-restore-before-adoption` (7004, 11) | a restore rejoining from a backup of an instance that went back: the answer to its call shows it, and it stops at `GoneBack` before adoption, its writes refused `NotAdopted` (steps 9, 10) |
| `i10-restore-in-replay` (7005, 12) | the same found in the replay, after adoption: the writes refused `ReadOnly/GoneBack` (steps 10, 11) |
| `i10-seeded-puller-identifier` (7006, 12) | B seeded from A's export, A put back and written at; B's newest instance, the puller, finds by identifier that A has gone back (step 11) |
| `f159-fenced-then-gone-back` (7007, 12) | finding 159 with no planted fault: B, fenced by its own restore beside, is put back; both `SelfFenced` and `GoneBack` stand (steps 9, 11) |
| `k4-acknowledge` (7008, 14) | retention purges one entity after B is deregistered; registering B with no number, one too high and one too low is refused `Unacknowledged (1 purged)`; the exact one registers it (steps 9 to 13) |
| `k4-restore-registers` (7009, 13) | a restore that rejoins degraded with no row for its peer registers it at the peer's first answer (step 8); a second such restore, whose wait an operator ends by registering the peer by hand (step 11) |
| `i10-no-identifier` (7010, 13) | B seeded from A after A pruned its head, so B holds no identifier for A's last change; A put back to a backup of that state: nothing is concluded, and both pulls complete (steps 11, 12). Since decision 122 the seed names that change from A's log start, and it is the change A still holds, so nothing is concluded all the same; the name is kept from before |

The ledger's name `written after going back` is reached by the I-10 histories (14 there), and its floor raised from 0.

**Seeded faults.** Each in the product alone, found by `ProductAgainstModel` in the history its line names, run alone
against that history (`run-seeded-faults.ps1` does the same over the whole fixed set):

| Fault | What it breaks | Found by | First finding |
|---|---|---|---|
| I17-I10 | the puller compares nothing of the answer | `i10-seeded-puller-identifier`, step 11 | outcome differs at delivered |
| I18-I10 | the responder compares nothing of the request | `i10-responder-identifier`, step 8 | outcome differs at exchange |
| I19-I10 | where the peer names no change, a row held at that sequence is taken for another | `i10-no-identifier`, step 11, until decision 122; no history since ("Decision 122, part A, step 2") | outcome differs at exchange |
| I20-I10 | an instance gone back still purges and prunes | `i10-responder-identifier`, step 10 | outcome differs at outcome.ChangesPruned |
| K7-K4 | the number is ignored: a peer is registered whatever retention purged | `k4-acknowledge`, step 10 | outcome differs at outcome.Changes |
| K8-K4 | any number at least the count acknowledges | `k4-acknowledge`, step 11 (one too high) | outcome differs at outcome.Changes |
| K9-K4 | a restore that rejoins registers no peer its rows lack | `k4-restore-registers`, step 8 | State differs at State.Registers.AuditEvents |
| I21-I3 | a fence counts the received cursor, not what the transaction in hand admitted | `run-seeded-faults.ps1 -Only` over the whole fixed set: not found (baseline 131 histories in 524 s, clean; with the fault, 131 histories in 399 s, clean) | |

I21 is kept as a patch and not run. Every exchange the contract has begins with a handshake, in which the responder's
fence is merged before any batch, so no batch the harness can bring holds more of a stream than its fence counts; the
case decision 92 covers is `PullChanges` called with no handshake before it, which no action reaches. All 108 patches
apply (`git apply --check`).

**Ledger.** The finding of a change whose row was removed where it was held has a planted test (`LedgerTests`). After
the rulings below, a change at or below a fence with nothing left to give it is no finding: it is lost with its
instance and counted apart, and its test holds that.

**What was found.** Six shapes, each reduced by the reducer (the seed, then the history as it left it; the numbers are
the steps' identifiers). None is excused; each is left for the lead. The search stopped at six, as the brief asks.

1. *A restore's replay source put back before the replay* (seed 100014, 6 steps, registered by hand): A creates a
   project (2), a backup b9 (9), a page (11); b9 is restored isolated, replacing, stopped before the replay (13); b9 is
   put back on the old instance (40), which is started again; the convergence (42). Both worlds agree. The new instance
   holds A's old incarnation retired with a fence of 8, the page's sequence, which no instance holds any more; the
   ledger: "a committed change not received at or below a fence, and nothing left to give it", at A#2 and at B's newest
   instance.
   Rules: I-10 names a restore whose loaded rows have gone back, not one whose replay source went back after the fence
   was read; silent here.
2. *Enable at an instance gone back* (seed 100015, 7 steps): A creates a project (2), a backup b56 (56), a page (57);
   B pulls it (60); b56 is put back (62); a settle (74), in which A finds it has gone back; `EnableReplication` at A
   (75). The product refuses `ReadOnly/GoneBack` and reports the step `GoneBack`; the model refuses `Invalid` (A was
   not restored isolated) and reports `Open`. Contract: which refusal comes first is not written.
3. *A rejoining restore whose only peer has gone back* (seed 100023, 8 steps): B takes b14 (14), writes a label
   (16); a settle (17); b14 put back (18); A takes b22 (22); a settle (26), in which B finds it has gone back; b22
   restored rejoining, replacing, stopped before the replay (27); the convergence (80). Both worlds agree: A#2 stays
   in maintenance at `Replaying`, since its peer answers nobody, and B can be seeded only from A, which has no instance
   that answers. The invariant "a restore left replaying". Rules: what an operator does here is not written
   (decision 80 waits for no origin deregistered or never reached; one gone back is neither).
4. *A change lost by a put back nobody noticed, its coordinates written again* (seed 100018, 7 steps; 100027 and
   100032 reduce to the same): A takes b19 (19), creates a conversation (25) that B never receives; b19 put back
   (26), which goes back past nothing B received; A creates a chunking configuration (28) at the conversation's
   sequence; A takes b77 (77) and restores it rejoining, replacing (81); the convergence (90). Both worlds hold the
   configuration at those coordinates, and every cursor passes it. The ledger names the lost conversation "not received
   at or below a fence, and nothing left to give it". Here the ledger is wrong: no instance waits for it, since
   another change is held at its coordinates; it is lost with its instance. A fix in `Ledger.cs` (ask first whether
   the instance holds another noted change at those coordinates, and if so name it lost with its instance) is not
   made: the brief leaves an objection of the ledger to the lead.
5. *A seed replaces an instance that alone held its site's earlier incarnation* (seed 8, the long run's own range,
   6 steps, registered by hand): A creates an embedding space (6); B takes b31 (31) and restores it rejoining,
   replacing (35); 91 days pass (38); A prunes (42); the convergence (144) seeds B from A, since A pruned what B's
   restore needed. B's first incarnation's first four changes were held only by B#2, which A never pulled; the fence
   of 4 at A and at B#3 names them, and nothing is left to give them. Both worlds agree; the ledger objects as in 1.
   This seed was clean under the first half's ledger: the finding was added after it (`2e02ad6`), not by this half.
6. *The build after a put back* (seed 100081, 5 steps): B's build removes pages at version 2 (94); the convergence
   (137), after which A runs that build too; A takes b157 (157); A's build is set to one that does not know a page
   update (168); b157 put back (177). The product keeps the build set at 168; the model goes back to the backup's.
   Contract: `PutBack` says what the database stored goes back with it and that the service starts again in the same
   boot; whether the build is the database's or the machine's is not written.

**Rulings.** 1, 4 and 5: the ledger's check was wrong. I-7 lets a fence name changes nobody can give, since a mark
set there falls with what the peer reports; such a change is lost with its instance, counted apart as
`Ledger lost with its instance, at or below a fence held`. 2: the product is right; an instance gone back answers every
restore step, an enable included, for that, before any other reason; the model is to follow. 3: no rule changes; I-6
answers it. The convergence point now restores the same backup again, rejoining, replacing and opening degraded,
registers the peer by hand if K-4's wait needs it, and then seeds the peer's site from it
(`Convergence I-6: a restore left replaying beside a peer gone back, restored again degraded`); a seed left so is
counted (`Excluded I-10: a seed left replaying beside a peer gone back`, ceiling 0). 6: `PutBack`'s comment says the
build stays; the product is right and the model is to follow. Shapes 2 and 6 are not excused in the code. The reduced
histories of 1, 3, 4 and 5 run clean after these changes.

**After the rulings** (`ed466e1`): the 150 again, as a survey in chunks of fifteen, two at a time: 141 of 150 clean,
143 compared to the end. By first finding: restore step differs 3 (100043, 100104, 100141; the product shows
`OpenIsolated`, the model `GoneBack`, at an instance restored isolated, a peer seeded from it, then put back), the
build after a put back 2 (shape 6), the enable's refusal 2 (shape 2), a change buffered at rest at a stale instance 1
(100142, no put back in it; not reduced within 18 minutes), and the ledger's "not received while an instance that
answers holds it" 1 (100143: B#2, open beside the newest after a restore beside, alone holds B's first changes once A
is put back and replaced by a seed). Reached: `Convergence I-6` 9, `Convergence I-10` 93, `Excluded I-10: a site gone
back ...` 5 (from 29; not traced), `Excluded I-10: a seed left ...` 1, `Ledger lost with its instance, at or below a
fence held` 288. Seeds 1 to 30: 30 of 30 clean and compared to the end. The fixed set alone, the machine quiet:
`FixedSeedTests`, 250 tests, 259 s.

One more was the harness's own and is mended: at a convergence point, a site that met pruned history was seeded from
its peer's instance even where that instance had gone back before its adoption, and the product, rightly, refused the
export (seed 100082). The convergence now leaves both, and the instance gone back is counted as left.

**Measures.** Timings were taken with up to five test runs sharing the machine; none judges a budget alone.

- The fixed set as the faults script runs it (13 seeds, 2 extended, 116 histories; one lane): 131 histories in 524 s,
  clean. With seeds 100013 and 100028, as a survey in one lane: 133 histories in 575 s, all clean and compared to the
  end; the two seeds took 12.5 s and 12.4 s there, the nine histories 57 s alone.
- Seeds 1 to 30, the long run's weights, unchanged: `run-long.ps1` stopped at seed 8, its first failure; as a survey,
  28 of 30 clean, all 30 compared to the end. Seeds 8 and 28 fail on the ledger's finding at or below a fence (shape 5
  above for 8; 28 not reduced). Both fail the same way at `7a236c8`, before anything of this half: that finding is newer
  than the first half's run of seeds 1 to 60.
- Seeds 100,001 to 100,150, the long run's weights, as a survey in chunks of ten, two at a time, 59 minutes: 117 of 150
  clean, 143 compared to the end. By first finding: the ledger at or below a fence 16 (shapes 1, 4 and 5 among them),
  a restore left replaying 6 (shape 3), enable at an instance gone back 2 (shape 2; one refused `NotAdopted` by the
  product), the build after a put back 2 (shape 6), the harness's refused export 2 (mended), and, not reduced since the
  search had stopped, restore steps that differ 3, a change buffered at rest 1 and the ledger's "not received while an
  instance that answers holds it" 1.
- Reached over those 150 (totals): `Step PutBack` 432, `Step RegisterPeer` 240, `Mode GoneBack` 5,636,
  `Alert GoneBack` 208, `Exchange GoneBack` 96, `Restore GoneBack refused NotAdopted` 24, `... ReadOnly/GoneBack` 9,
  `Refusal ReadOnly/GoneBack` 356, `Refusal Unacknowledged` 151, `Convergence I-10` 88, `Convergence K-4` 21,
  `Ledger written after going back` 1,149, `Gone back at rest` 90, `Excluded I-10` 29.

**Floors.** Set from the fixed set with the two seeds (about two thirds, at least 1): `Ledger written after going back`
16 (24), `Alert GoneBack` 6, `Exchange GoneBack` 2, `Mode GoneBack` 32, `Read-only GoneBack` 29,
`Refusal ReadOnly/GoneBack` 7, `Refusal Unacknowledged` 3, `Restore GoneBack refused NotAdopted` 2,
`Restore GoneBack refused ReadOnly/GoneBack` 1, `Step PutBack` 7, `Step RegisterPeer` 4, `Convergence I-10` 5,
`Gone back at rest` 1. `Convergence K-4` is not reached by the fixed set and has no floor; `Excluded I-10` has the
ceiling 0 every excluded key has.

**Budget.** The whole fuzzing project, 371 tests with the fixed set in its two lanes, took 6 min 28 s, with other runs on
the machine; the first half's measure of the fixed set in the suite was 496 s, also under load. The additions are the
two seeds (about 12 s each in one lane) and the nine histories (57 s in one lane), roughly 40 s in two lanes. Not measured
alone: whether the set stays within 300 s alone is open, as it was after the first half.

### P1A-0, after decision 97

On the product and model of decision 97 (merged at `cc7e237`).

**Ledger.** An older instance of the peer that still runs is not asked for a change written after going back where it
has parted from the instance judged in that stream: it holds a change written after going back at coordinates where the
instance judged holds another noted change (at the change's own coordinates or anywhere else in the stream). Neither serves the other
anything of that stream (I-10), so nobody owes the change; it is named written after going back. Seed 100,143 needed
the second form: A#2 and B#4 hold A's page at 21 and 22, the older B#2 holds what A wrote after going back at 21 to 25,
and the ledger had found 23 to 25 owed.

**At rest.** An instance opened isolated, not the newest of its site, which the convergence point enabled and which is
still isolated (its call unanswered or refused), takes part in no exchange and never judges its buffer again. What it
holds as an unknown operation is left out and counted (`Excluded: an unknown operation held at rest by an older instance
opened isolated, whose enabling at the convergence point left it isolated`, ceiling 0; the fixed set does not reach it).
Seed 100,142: B#5, restored isolated and replaced, holds two purges of a page as unknown operations; its enabling at the
convergence point left it isolated.

**Fixed histories.** Two more, each held to its steps and facts:

| History (seed, steps) | What it holds |
|---|---|
| `c136-older-peer-instance` (7011, 17) | B restored beside its running instance; A writes a page that B#2 alone receives, is backed up, put back, and writes another at its sequences, which the older B receives; B#2 shows A that it has gone back (13); A is replaced by its backup, rejoining (14); the older B stops the new A neither as puller (15) nor as responder (16). With a seed in place of the backup this history would not reach the check: the seeded instance holds no row of the lost instance's stream to compare, and is told only of the change at its position there, where the older instance holds more. That case is in the specification tests of C-136 |
| `f161-enable-gone-back` (7012, 15) | A put back below what B received and written past it; a backup of that restored isolated with B out of reach (11); enabling finds the loaded rows have gone back and stops, the step shown `GoneBack` (13); a write refused `ReadOnly/GoneBack` (14) |

**Seeded faults.** Each in the product alone, found by `ProductAgainstModel` in its history run alone:

| Fault | What it breaks | Found by | First finding |
|---|---|---|---|
| I22-I10 | an instance hears any instance of the peer, not only its current incarnation, of a stream of its own site it does not write under | `c136-older-peer-instance`, step 15 | outcome differs at exchange |
| I23-I10 | an enabling that finds the loaded rows have gone back stores the step of an isolated restore | `f161-enable-gone-back`, step 13 | Replication differs at Replication.RestoreStep |

I17 and I18 were made again on the product's moved checks (their calls gained the peer and the sender). All 110 patches
apply (`git apply --check`).

**Seeds.** Replayed one at a time, each clean and compared to the end: 100,043, 100,081, 100,090, 100,142 (one left out
by the new exclusion) and 100,143.

**Excluded I-10.** The convergence point now counts, beside `Excluded I-10: a site gone back with no instance of its peer
to seed it from`, the instance of the peer it would have seeded from and that instance's mode
(`Convergence I-10: a site gone back left beside ...`). The five of the 150 after the rulings (four in seeds 100,001 to
100,015, one in 100,106 to 100,120; the survey counts by chunk) are not yet named: finding them here meant running thirty
seeds, which waits for the hosted runners, whose next survey names each. By the code, the peer's instance is gone back
too, still in maintenance or opened isolated after the convergence point's rounds, or not adopted. The first is right,
since nothing of the peer can seed it and I-10's remedy is a backup restored by hand; the other three are not, if the
peer's instance is waiting on the site gone back, since decision 97 has an operator restore again, degraded, and the
convergence point does that only for a restore in maintenance.

**Floors.** `Ledger lost with its instance, at or below a fence held` is not reached by the fixed set (133 runs): it needs
an instance whose changes nobody pulled to be retired with a fence its own report did not give (a restore replayed from a
source put back, or a seed replacing an instance beside a restore, shapes 1 and 5), and no fixed seed or history does that.

**Measures.** The fixed set in the suite (`FixedSeedTests`, its two lanes), with a long verification sharing the machine:
254 tests passed, the 15 seeds and 118 histories all clean and compared to the end; the floors' run took 374 s. The
whole project, 375 tests, exceeded 600 s under that load and was run in two parts: the fixed set, and the other 121 tests (7 min 2 s), all passed.

### P1A-0, the 600 histories (seeds 100,001 to 100,600)

Of 600 histories eight were left unexplained; each was traced. Five of them, by four causes, were the harness's; the other
three (seeds 100,190, 100,356 and 100,403) belong to decision 98's rules and stay failing. The four corrections, each with a planted test beside the
existing ones of its kind that shows what it counts and what it still finds, and a fixed history from the seed's reduction:

| Seed | What the harness did wrong | Correction | Planted test | Fixed history (seed, steps) |
|---|---|---|---|---|
| 100,477, 100,561 | The ledger called a change owed by an instance that answers exchanges but has pruned the stream below what the instance judged needs next (its lowest row of the stream is above the cursor plus one: it serves a stream only from where it holds it without a gap, I-7, K-1) | Such a holder is not one who can serve (`Ledger.CanServe`). Where no holder can, the change is counted as `Ledger held only where it cannot be served from`, with a floor of 1; a holder that can serve still makes it a finding | `LedgerTests.A_change_held_only_by_an_instance_that_has_pruned_the_rows_before_it_is_counted_apart_and_one_that_can_serve_is_found` (the older B shown whole, shown from the row the peer needs next, and from the row above it) | `k1-holder-pruned-past-the-cursor` (7013, 6), from 100,477 |
| 100,372 | A change held as a stub whose purge is a noted change that the ledger itself names lost (above a fence, lost with its instance) was a finding | `Ledger a stub whose purge is lost`, floor 1: the stub's scope names an entity a noted purge is committed for, that purge is not held here, and the ledger classifies it above a fence or lost. A stub whose purge is owed (an instance that answers holds it) or has no noted purge stays a finding | `LedgerTests.A_change_held_as_a_stub_whose_purge_is_lost_is_counted_apart_and_one_whose_purge_is_owed_is_found` | `x2-stub-whose-purge-is-above-a-fence` (7014, 12), from 100,372 |
| 100,366 | `RestoreAgainBesideGoneBack` counted as "another instance" any peer that runs, one in maintenance included, which answers nobody | It counts the peers that answer (`Answers`) | `PlantTests.A_restore_in_maintenance_beside_a_peer_gone_back_and_an_instance_that_answers_nobody_is_restored_again` and, with an instance of B restored beside after the put back, which runs and answers, `..._and_an_instance_that_answers_is_not_restored_again` | `i6-restore-again-beside-a-peer-that-answers-nobody` (7016, 18 performed, 1 skipped; the seed's reduction, 17 steps after a further reduction of 25 minutes in a scratch copy of the tree before the correction) |
| 100,282 | A seed carries only the chunks of the active generation of a source (G-6), and where its generations tie on configuration identifiers each world's own P-8 names another: the exclusion of F-4 reached only an instance restored from a backup, or an instance that had collected | At an `ExportSeed` the sources tied at the exporter (read in that world, as it prints them) join the lineage the exporter's collections gave (`_tiedTaken`), so the instance seeded inherits them. **Also** for a seed the convergence point makes itself (to replace a site gone back or a site refused at pruned history), which no step exports: the lineage is taken from the seed's exporter when the point ends, and a restore the point makes again inherits its backup's | `PlantTests.An_instance_seeded_from_an_export_taken_where_generations_tie_inherits_the_exclusion_though_nothing_was_collected` and `Chunks_that_differ_at_an_instance_seeded_where_generations_do_not_tie_are_still_reported` (the second generation at a higher extractor version, a difference planted) | `f4-seed-inherits-the-tie` (7015, 8), from 100,282 |

The reduction of 100,282 (8 steps) needed only the first part. The whole seed failed again after it at step 110, at
instances seeded by the convergence point's own `SeedSite`, whose export is made outside the listed actions: the second part
was found by running the whole seed; its test is the whole seed (replayed below), and the planted test above covers the
export a step makes.

**The ceiling changed.** The history for 100,282 reaches `Excluded: P-8 decided by configuration identifiers each
implementation derives its own way`, which the fixed set did not reach (ceiling 0); its ceiling is now **4**, what that
history gives. Nothing else about a floor or ceiling moved: the two new ledger names have a floor of 1.
`Ledger lost with its instance, at or below a fence held` is now reached by `k1-holder-pruned-past-the-cursor` (2); it has no floor.

**The planted fault I11-I7 on its own.** The history set (a world with no peer registered): A restored beside itself with the
link down (A#2, its adoption unanswered, no row for B); B writes; A restored again (A#3, a minute later) adopts, completes
its replay, and B pulls from it; 91 days; B prunes its log; A#2's link up and its first pull. B holds A#3 as A's current
incarnation and has pruned past what A#2 holds, so A#2 is retired (`SelfFenced`, read-only `IncarnationRetired`) and stopped
at pruned history with no peer row. It finds the fault: in a scratch copy with the patch applied, run alone with
`ProductAgainstModel`, it stops at step 16 (`outcome differs at delivered`: the product receives B's five rows, the model
stops). Without the fault it runs clean and compared to its end. Two earlier tries did not: with the second restore at the same wall
clock as the first (equal adoption HLCs) B did not retire the first restore at its pull, and with the first restore's link healed
by the step meant for the second's the pull completed and replayed all of B's rows. Added as `i11-first-restore-retired-at-its-first-pull`
(7017, 17), with the fact of step 16 held. `faults.txt` is unchanged; `m81`, which found the fault
before, no longer does, since decision 95 registers the peer before it meets pruned history. The faults script was not run, since no patch or product code was touched.

**What the counter "a site gone back left beside ..." showed.** It was counted at the first pass of the point's replacing
of a site gone back, not at its end. In seed 100,108 (`A#3: Maintenance`) and in the 100,366 of the first part (`A#3: Maintenance`,
before the correction above) the peer's instance was still replaying at that first pass, and the rounds that follow
completed it; the site gone back was then replaced after all. It is now counted when the point ends, for a site still gone
back (`world.GoneBackLeft` and `GoneBackLeftBeside` are filled from what remains). In seeds 100,001 to 100,061 and 100,106 to
100,120 (76 seeds, with the four corrections) the only entries left are both sites gone back (an end the rules allow); none was left beside
an instance in maintenance or opened isolated after the point, and **no run showed an instance opened isolated at all**, so
there was nothing to widen and nothing was. By the code an isolated peer would arise where its enabling is unanswered
because its peer is the instance gone back; the remedy would be the restore again that `RestoreAgainBesideGoneBack` makes
for an instance in maintenance, extended to `OpenIsolated` (a three-line change to its mode test; `RestoredBy` already
returns the restore), and a history built by hand to exercise it. A peer in maintenance that is a seed (not a restore) is left
and counted as `Excluded I-10: a seed left replaying beside a peer gone back`, as before: its exporter is gone back and
nothing else can seed it. That counter is still counted at each pass.

**A finding that the corrections uncovered.** After the correction to `RestoreAgainBesideGoneBack`, seed 100,561 takes another
path and parted at step 82: the report of lost history at A named two pages in the product, and in the model also a project that A
had purged. The model was wrong: a purged entity settles a dependency (D-2), as the model's own buffer shows. Each of its reports
of a waiting change worked out afresh what was missing and left the purge set out. They now show what the buffer shows; a rule test on
C-057 fails without the correction.

**Measures.** The whole `tests/Alexandria.Fuzzing` project: 391 tests passed, none failed (12 min 46 s under load), the fixed set (15 seeds and
123 histories, the new ones 7013 to 7017) all clean and compared to the end, the floors and ceilings holding. Seeds 100,282,
100,366, 100,372, 100,477 and 100,142: clean and compared to the end; 100,561: compared until step 82, where the finding above
stood, and clean and compared to its end once the model was corrected. Seeds 100,001 to 100,030: 30 clean, 30 compared to the end (1781 s); the "left beside" counter there
shows both sites gone back only (2 entries). The build has 0 warnings and `dotnet format` finds nothing to change. No patch or product code was
touched, so the faults script was not run.

### P1A-0, after decisions 98 and 99

On the product and model of decisions 98 and 99 (I-10: nothing is taken from an older instance of the peer, of a stream of
the site's own that it does not write under, until the peer's current incarnation has reported since the load; a restore
that rejoins opens only after such a report; decision 99: a report counts only while the incarnation that gave it is
still the peer's current one).

**Fixed histories changed.** `mark-s4`: step 17 now opens degraded (`restore OpenDegraded`), since the older B#1's answer
gives the mark but not the opening. `m73`: an isolated restore pointed at a peer it holds no row for now waits for it, so
the history is rebuilt in a registered world with B deregistered before the backup and registered again (13 steps); it
still finds I8-I7. `i11-first-restore-retired-at-its-first-pull`: the backup now holds B's site row (B writes, A pulls,
before it), so the first restore is again stopped at pruned history; it finds I11-I7 alone. The seed-2718 plant histories
(`PlantTests.SeedBesideARetiredNewest`) are rebuilt the same way as m73. `c136-older-peer-instance` now holds the
StreamParted alert and the ledger's parted name in place of "written after going back".

**Ledger (C-140, seeds 100,190 and 100,403).** A change held only by an older instance from which its stream parted is
named `Ledger parted from an older instance, reported by StreamParted` where the instance judged, or the newest instance of
the stream's site, raises StreamParted for that stream at or below the change's sequence, or at a sequence the older
instance's divergence explains (every sequence from the change's to the alert's holds a noted change the older instance
holds and the alerting one lacks). Where no instance raises the alert it stays a finding. Planted both ways in
`LedgerTests.A_change_held_only_by_an_older_instance_from_which_its_stream_parted_is_named_so_only_where_the_alert_reports_it`
(the alert hidden, and moved 1000 above). Seed 100,190 is now clean.

**Seed 100,403 stayed a finding, by the rules of then** (settled by decision 100, next section). Reduced to 9 steps: B restored beside its running instance (B#2 current,
B#1 older); A writes an audit event that only B#1 receives; A is put back and writes again at that sequence; at the
convergence point B#1 shows A that it has gone back and A is replaced by a **seed** from B#2. The seeded A holds no row of
the lost instance's stream, so B#1's change at that sequence is no evidence ("Of two changes at one sequence nothing is
concluded where either side has no identifier to give or the instance no longer holds a row there"), no StreamParted alert
is raised in either implementation, and the change is held by B#1 alone, lost without an alert. `c140-written-before-going-back`
is the same shape with a **restore** from a backup in place of the seed: there the alert is raised and the ledger names it.
Whether a change lost so needs an alert is for the rules; the ledger reports it as the brief asks.

**Seed 100,356 was the harness's.** B#4, restored rejoining, stayed replaying beside A#5 gone back, because
`RestoreAgainBesideGoneBack` counted the retired, older A#4 as an instance that answers. It now counts as "others" only peers
that answer and that the restoring instance does not know as older; a restore beside only an older one is restored again
and counted (`Convergence I-6: a restore restored again beside a peer gone back and an older instance of it that answers`,
no floor: only that seed reaches it). The seed is clean and compared to the end.

**New fixed histories**, each clean and compared to its end unless said:

| History (seed, steps) | What it holds |
|---|---|
| `c137-isolated-restore-waits-for-its-peer` (7018, 13) | A's backup holds no row of B; restored isolated, replacing; B changes a page A deletes; 91 days; retention and pruning at A remove nothing (10, 11); enabling registers B (12) and B's change is not lost |
| `c138-older-instance-answers-first` (7019, 20) | A restored rejoining from a backup with B#2 out of reach; the older B#1 answers (15, Adopted); the completion stays replaying with its mark reached (16); with B#2 in reach its pull opens it (19) |
| `c138-older-instance-answers-first-degraded` (7019, 20) | the same, acknowledged: opens degraded at 16 |
| `c139-gone-back-backup-without-a-peer-row` (7020, 13) | a backup of an instance gone back, holding no row of B, restored rejoining: the pull with B's row stops it gone back (9) and nothing is written. **Fails**: see the difference below |
| `c140-written-before-going-back` (7021, 15) | what A wrote before going back held by B#1 alone; A restored from a backup; B#1 tells the new A of the parted stream; A goes on and raises StreamParted (13) |
| `c141-peer-put-back-during-a-restore` (7022, 10) | A stopped before its replay with a mark from B; B put back below it; the mark falls to B's current stream as reported (8) and A opens (9) |
| `i10-older-instance-not-asked-first` (7023, 16) | a label only the older B#1 holds; A restored from before it with B#2 out of reach; its pull from B#1 takes nothing of A's old stream (10); after B#2 reports (13) the label comes from B#1 (14) |

Decision 99 is held by `m87`, clean since the model's correction, which finds I28 below.

**Counters and floors.** `Alert StreamParted` (floor 1), `Ledger parted from an older instance, reported by StreamParted`
(floor 1) and `Restore replaying with its mark reached, waiting for the peer's current incarnation` (floor 1, counted at a
completion that stays replaying with nothing buffered, the incarnation not retired and every stream of the mark applied).
`Ledger written after going back` keeps its floor of 16.

**Seeded faults**, each found alone by `ProductAgainstModel` in its history, in a scratch copy with the patch applied:

| Fault | What it breaks | Found by | First finding |
|---|---|---|---|
| K10-K4 | an isolated restore does not wait for the peer it holds no row for | `c137`, step 10 | outcome differs at outcome.PurgesIssued |
| I24-I10 | an older instance is asked before the current one has reported | `i10-older-instance-not-asked-first`, step 10 | outcome differs at delivered |
| I25-I10 | a restore opens without the current incarnation's report | `c138-older-instance-answers-first`, step 16 | outcome differs at outcome.Step |
| I26-I10 | no StreamParted alert | `c136`, step 15; `c140`, step 13 | Report differs at Report.Alerts |
| I27-I7 | the mark does not fall for the peer's current stream | `c141`, step 8 | Replication differs at Replication.HighWaterMark |
| I28-I10 | a stale report still counts (decision 99) | `m87`, step 123 | outcome differs at delivered |

c138 and c136 do not find I24: in both the older instance holds nothing above what the restore holds of the old stream.
An instance gone back that still applies a batch under way (finding 162) has no fault here: the simulation never runs two
exchanges at once, so no history can stop an instance in the middle of one; the product's direct test holds it.

Eight patches no longer applied and were made again on the moved code (I17, I18, I23, I9, K4, K9, OF3, X10); all 116
apply. Each was run alone and found by its history again (I17 by `i10-seeded-puller-identifier`, I18 by
`i10-responder-identifier`, I23 by `f161-enable-gone-back`, K4 by `f151`, K9 by `k4-restore-registers`, X10 by `m74`, OF3 by
core seed 148 of the fixed set, I22 by `c136`), except **I9-I7**: `m77`, which found it, runs clean and compared to its end
with I9 applied (the model now skips what I9 skips; see below), so nothing finds it alone. G16-G3, which named m77 first, is
found by `m82`.

**Differences found** (both settled by decision 100; see the next section).

1. `m77`, step 175 (`outcome differs at action`). A#2, an isolated restore in maintenance (Adopted), holds A's old stream to 8
   with a mark of 19; B#1, an older instance that has pruned that stream below 17, answers its pull while B#2's current
   incarnation has not reported to it. The product's pruned-history check judges every stream the answer reports and stops
   A#2 at pruned history, and the convergence point then seeds A from B#2. The model first skips the streams it may not ask
   an older instance for (decision 98) and keeps replaying. I-7 says "The check is made at every handshake and the restore
   stops at the handshake that shows it… It stops only for what its replay still needs"; I-10 (decision 98) says an instance
   "asks an older instance of the peer for nothing, and admits nothing from one, until the peer's current incarnation has
   reported". Neither says whether a stream withheld so is one the replay "still needs" at that handshake.
2. `c139`, step 9 (`Replication differs at Replication.Peers`). A#2, a restore rejoining, stops gone back in its replay at
   its pull from B. The product then shows B not current (its stored mode is maintenance); the model shows B current (its
   mode is `GoneBack`, which its X-3 test does not exclude). X-3: "A site opened isolated or in maintenance takes part in no
   exchange and treats no peer as current"; I-10: an instance that has gone back "takes part in no exchange". The rules do
   not say in so many words that an instance gone back treats no peer as current.

**Measures.** The whole `tests/Alexandria.Fuzzing` project: 406 tests, 403 passed, 3 failed (7 min 46 s): `m77` (both its
tests) and `c139` (finds nothing), the two differences above; the floors and ceilings hold. Seeds 100,190 and 100,356: clean
and compared to the end. Seed 100,403: compared to the end, not clean (the ledger's finding above). Seeds 100,001 to 100,060:
60 clean, 60 compared to the end. The faults script was not run; each new or touched fault was run alone as above.
`dotnet format` finds nothing to change.

### P1A-0, after decision 100

Decision 100 settled the three open points: what an older instance of the peer has pruned of a stream it is not asked for
(I-10) stops no restore, at adoption, enabling or replay (the model was right in `m77`); an instance that has gone back treats
no peer as current, whatever mode it stopped in (the product was right in `c139`); and the alert GoneBack of the instance that
stopped is also the notice that what it wrote before may be held by an older instance of the peer alone (seed 100,403).

**Harness.** With the first ruling both worlds left m77's A#2 replaying: the convergence point replayed it only from the older
B#1, which it chose as the instance holding what the mark needs, and never let B's current incarnation report. A replay at the
point now pulls the peer's newest instance first, where it answers and the instance chosen is an older one (`ReplayFrom`,
counted as `Convergence I-10: a replay pulled the peer's newest instance before an older one`, floor 1, held by m77). B#2 has
pruned the stream too, so A#2 stops at pruned history there and A is seeded; m77's fact now reads a mark of 4 streams. c139
runs clean as it stands.

**Ledger.** `Ledger written before going back, held by an older instance, reported by GoneBack` (floor 1): a change its writer
committed before a put back, above the state put back to, held only by an older instance of the other site, where the writer's
report shows GoneBack. It stays a finding where the writer raised no GoneBack, where the change is at or below the state put back
to (no put back lost it), and where the peer's newest instance holds it (it is then owed). Planted in
`LedgerTests.A_change_written_before_going_back_held_only_by_an_older_instance_is_named_so_only_where_GoneBack_reports_it`
(GoneBack hidden: a finding). Seed 100,403's reduction was kept for it as `s100403-written-before-going-back-seeded` (100403, 9).
Since decision 122 the seed that replaces A names, at A#2's log start, another change than the one B#1 holds there, so that history raises the alert of a parted stream too, and the ledger names the audit event by it
(`Ledger.PartedAndReported`). `s100403-written-before-going-back-and-two-after` (100403, 10) has A write once more after the put back: the log start then lies above that sequence, no stream is shown to have parted, and
the name and the test above are held by it.

**Fixed histories.** `i7-older-instance-shows-the-peers-own-stream-pruned` (7024, 14): A#2, stopped before its replay, hears
B#2 by a handshake; 91 days on, B#1 prunes B's page that A#2's mark needs, and its answer stops A#2 at pruned history (14),
since B's own stream may be asked of an older instance. `i7-older-instance-pruned-a-stream-not-asked-for` (7025, 16): B#1
prunes A's label, which B#2 also holds; A#2's pull from B#1 stops nothing (12) and it replays the label from B#2 and opens (15).

**Seeded faults**, each found alone:

| Fault | What it breaks | Found by | First finding |
|---|---|---|---|
| I9-I7 (finder again) | the pruned-history check only at a credited handshake | `i7-older-instance-shows-the-peers-own-stream-pruned`, step 13 | Replication differs |
| I29-I7 | an older instance's pruned stream it is not asked for stops a restore | `i7-older-instance-pruned-a-stream-not-asked-for`, step 12 | Replication differs |
| X12-X3 | an instance gone back, open when it stopped, treats its peer as current | `i10-responder-identifier`, step 8 | Replication differs at Replication.Peers |

m77 does not find I29 now: B#2 has pruned the stream too, so the restore stops either way. c139 does not find X12: its
instance stopped in maintenance, which no peer is current in anyway. I6, I9, I11 and K4 were made again on the moved code
and found again alone (I6 by `f149`, I11 by `i11-first-restore-retired-at-its-first-pull`, K4 by `f151`); all 118 patches
apply.

**A difference found here, the model's error (seed 100,654).** Reduced to 12 steps (an unregistered world): B deregisters A, prunes 91 days
on and registers it again; A is restored isolated (A#2) and its enabling stops at pruned history; B is seeded from A#2; A#2 is
backed up and that backup restored rejoining (A#3). B's old incarnation is retired with a fence of 3, which A#3 holds, and
A#3 adopts from B's seeded instance. The model shows A#3 an alert of pruned history from B (the loaded peer record keeps the
old report of B's retired incarnation, head 5, served from 4, and judges the need against that head); the product shows
none (it caps the need at the fence it knows). The sentence that decides: "Nor does it need what it would not admit: of a
retired incarnation's stream it needs nothing above the fence it knows when it is asked (I-2), whatever head the report
gives, and the need begins when that fence rises". The product was right. The model's record of the report kept the need as it
was when the report came; it now keeps the head, and judges the need when asked. A rule test of I-7 (Spec/P0-16) fails without
that.

**Measures.** The whole `tests/Alexandria.Fuzzing` project: 413 tests passed, none failed (7 min 44 s); the floors and ceilings
hold. Seeds 100,190, 100,356 and 100,403: each clean and compared to the end. Seeds 100,601 to 100,660: 59 clean, 59 compared
to the end, and 100,654 compared until step 254 (the difference above, before the model was corrected). The faults script was not run; each new or touched
fault was run alone. `dotnet format` finds nothing to change.

### P1A-0, two hosted surveys after decision 100

Two hosted surveys left seventeen histories with findings; each was replayed here and found the same. By cause:

**Harness, the ledger (seeds 100,382, 101,200, 101,468).** A change of a stream of the writer's site, held only by an older
instance of the other site. The newest instance of the holder's site exchanges with no instance of its own site, and the newest
instance of the writer's site may ask that older one nothing of the stream, since it has received as much of it as the peer's
current incarnation reported (I-10, decision 98). Nothing ever serves it, and the writer's GoneBack is the notice (decision
100). `Ledger held by an older instance the newest may not ask (I-10), reported by GoneBack` (floor 1) names it so only where
the writer's report shows GoneBack, the writer's newest has received at least what the other site's newest has, and both newest
instances are open, and the writer's newest holds no row at that sequence (a seed holds none; where it holds one the identifiers are compared and StreamParted is the notice, `c136-older-peer-instance`). Seed 100,382 is kept reduced as `s100382-written-after-going-back-held-by-an-older-instance` (100382, 11).
Planted in `LedgerTests.A_change_held_by_an_older_instance_the_newest_may_not_ask_is_named_so_only_where_GoneBack_reports_it`:
GoneBack hidden, or the writer's newest shown behind, and it is a finding again.

**Harness, decision 57's limit beside an older instance (seeds 100,091, 100,170, 100,226, 100,270).** Two rejoining restores
replay at once, each waiting on the other, while an older instance of one peer answers and holds what the other's mark needs.
Ruling F7 counted that holder as a way out; since decision 98 a rejoining restore takes nothing of its own site's stream from
an instance it knows as older, and opens only after the current incarnation reports, so it is none. `WaitingOnEachOther` now
passes over a holder known as older, counted as `Excluded: a restore left replaying under decision 57's limit beside an older
instance of the peer (decision 98)`. Seed 100,091 is kept reduced as `s100091-two-restores-beside-an-older-peer-instance`
(100091, 8). Planted in `PlantTests`: with A#2 shown knowing no current incarnation of B, B#1 is a way out and the restore
left replaying is reported. These four were clean in the run of 100,001 to 100,600, before decision 98.

**Harness, the convergence point's replay (seeds 100,086, 101,234).** `ReplayFrom` took the peer's newest instance by number;
there the newest by number is an older incarnation (retired by a later adoption), and the current one is another instance.
The restore pulled only the older one and stayed replaying. It now prefers an instance holding what the mark needs that the
restore does not know as older (`Convergence I-10: a replay from the peer's current instance, passing over a newer-numbered
older one`).

**Harness, an isolated instance beside a peer gone back (seed 101,429).** B's only instance went back while A's newest was
open isolated, so no seed could replace B and A#4 held a purge as unknown for good. `RestoreAgainBesideGoneBack` now restores
an isolated newest again too, as it did one in maintenance (`Convergence I-6: an isolated restore beside a peer gone back,
restored again degraded`), as foreseen under "P1A-0, after decision 100".

**For the lead.** Seed 101,100 (reduced to 14 steps): A#1, revived by a put back of its own backup after A was replaced, never
registered B and is fenced as retired, so B's pulls are refused as not registered and A#1's changes reach nobody; I-8 ("its
peer still pulls from it") against K-4 ("Every replication request from a site that was never registered is refused"); a rules
question. Seed 101,502: the model raises A#3's mark of B's stream to 13 at a fall, the product keeps 8; I-7 says "The fall is
of that part alone: a mark never falls below what the site itself has received", which lowers and never raises: the model's
error, not reduced. Seeds 101,373, 101,559, 101,259, 101,109 and 101,467 are traced but not reduced; see the report.

### P1A-0, the open findings of the two hosted surveys

**Seed 101,559, for the lead (no change here).** B deregisters A (step 4), purges a page by retention and is refused registering
A again (9, 10); B is backed up there (12). At step 128 that backup is restored rejoining (B#6, incarnation #98), its loaded rows
holding A deregistered, and writes #98/1..2 (its adoption's Site Update and audit event); A#2's pulls from it are refused as
deregistered. 91 days on, B#6's pruning removes #98/1..2, since no registered peer holds them (K-4); A is registered again with
the purge acknowledged (147, reporting 0 unreceived). At the convergence point A#2, which knows B's #61 as current, fences B#6 in
its first exchange (#98 retired, fence 3) and opens. A#2 never pulls #98 and is shown no PrunedHistory, in product and model
alike: the served-from report that would show the gap is B#6's, and a site keeps only the report of the incarnation it knows as
the peer's current one (K-1, "a report from any other instance is not kept"), so the pruned-history check never sees it. The
only alert is B#6's SelfFenced. I-7 and I-8 say the peer still pulls a retired stream up to its fence, and K-4 says a peer that
needs what was pruned returns only by being seeded: nobody is told.

**Seed 101,259 (ledger).** The restored B holds a purged page's changes as stubs while the purge waits in its own buffer for skew.
`Ledger a stub whose purge waits in its own buffer` (floor 1) names it held; kept reduced as
`s101259-stub-whose-purge-waits-in-the-buffer` (12 steps), planted with the buffered entries hidden.

**Seed 101,100, decision 101 (ledger).** `Ledger held by its writer, retired before it registered its peer, reported by
SelfFenced (decision 101)` (floor 1): held only by its writer, whose incarnation is retired, whose report shows SelfFenced and
which holds no row of its peer. Kept reduced as `s101100-retired-before-registering-its-peer` (14 steps), planted with
SelfFenced hidden.

**Seeds 101,109 and 101,467 (no change here).** Project #19 is A's p2 (#1/7). The world is unregistered: A never registered B,
so B's pulls are refused (PeerNotRegistered at B) and B holds A's first stream only to 6; A, which never registered B, prunes #1/7..17
after 91 days (K-4). A's restored instance writes a page in p2, which B and A's next restore admit and buffer for the missing
project for good. B is told: PrunedHistory in 101,109, LostHistory naming Project #19 in 101,467.

**Seed 101,373, for the lead.** A#2's pull at step 117 is refused as deregistered while A#2 is in maintenance (no alert shown
there, in either). At the convergence point B#2 registers A#2 and answers its pull, which stops A#2 as gone back. The model
keeps DeregisteredByPeer and shows it once A#2 is out of maintenance; the product ends it. K-4: "a later answer of another kind
ends the alert and lifts nothing". Reduced to 16 steps.

**Histories for the replay and the restore made again.** `s101234-replay-from-the-current-instance-not-the-newest-numbered`
(101234, 55 steps) holds `Convergence I-10: a replay from the peer's current instance, passing over a newer-numbered older one`
and `s101429-isolated-restore-beside-a-peer-gone-back` (101429, 52 steps) holds `Convergence I-6: an isolated restore beside a
peer gone back, restored again degraded`, each with a floor of 1; both are the reducer's, run with the change switched off.
Planted in `PlantTests`, in both worlds alike: with A#2 shown knowing no current incarnation of B, the restore left replaying is
reported; with the isolated instance shown open, what it holds as unknown at rest is reported.

### P1A-0, after decisions 101 and 102

**Why seed 101,559 is clean (decision 102 (1)).** Not by a ledger name, and not because the history took another course
by chance: the new alert does it. At step 148 A#2 now shows PrunedHistory naming B (B#6 reports serving its own stream #98
from 3), and the convergence point, as an operator would, seeds a site that shows pruned history (`SeedWherePruned`). Every
instance of B is fenced as retired, so the seed comes from B's newest, B#6, the writer itself, whose seed starts #98 at 3:
the new A holds what B#6 wrote, and the ledger counts it received. Before the decision A#2 showed nothing, was not seeded,
and the ledger found #98/1..2 "its row removed where it was held". The case the lead asked about, where the seed cannot help,
is C-142's shape, in which the peer's current incarnation is another instance that never held those changes.

**Ledger.** `Ledger pruned by an older instance of its own stream, held by nobody else, reported by PrunedHistory (decision
102)` (floor 1): a change not received, not written after going back and above what the instance judged has received of its
stream, of the stream its writer still writes under, the writer an instance of the other site
that answers, the site judged knowing that incarnation as retired with a fence at or above the change (so it needs it, I-7),
the writer holding no row of it or only past a gap it pruned, and no other instance holding it. Named so only where the
instance judged shows PrunedHistory naming the writer's site; otherwise it is a finding (`a committed change an older instance
pruned of its own stream, not received, and no alert of pruned history names its site`). It is checked before every other name,
so `Lost`, `CannotServe` and `Removed` no longer absorb this shape silently.

**Fixed history** `c142-retired-instance-pruned-its-own-stream` (7026, 18 steps), C-142 built by hand from
`RetiredPrunedHistoryTests`: A shows PrunedHistory naming B after its pull from B#2 (16) and after hearing B#3 again (17); at
the convergence point A is seeded from B#3, which never held what B#2 wrote, the new A meets B#2 again and shows the alert
again, four times, until the convergence point's rounds run out; the ledger names B#2's six changes (two adoption rows, three
projects, the registration) reported. Planted in `LedgerTests.A_change_an_older_instance_pruned_of_its_own_stream_is_named_so_only_where_PrunedHistory_reports_it`:
with PrunedHistory hidden the convergence point does not seed A, and the finding is back.

**Decision 102 (2).** Seed 101,373's reduction (16 steps) meets the refusal while A#2 is in maintenance, where the alert of
the refusal is never shown, and its two pulls named changes this tree no longer has (both skipped): with the fault below it
stays clean, so it cannot serve. `k4-refusal-alert-ended-by-the-gone-back-answer` (7027, 11 steps): A writes a page B
receives, B deregisters A, A is put back before the page; A, open, is refused (DeregisteredByPeer, step 8); B registers A
again and A's next pull shows A it has gone back (10): GoneBack alone stands.

**Decision 102 (3), D-10 (seeds 101,109 and 101,467).** `Excluded D-10: a restore left replaying whose mark needs only changes
buffered for dependencies no running instance holds (decision 102)` (floor 1): the newest instance of its site, replaying;
every stream its mark still needs received to the mark; on each, the first change not applied waits for missing
dependencies, and every other one up to the mark is so waiting or held applied; no running instance of either site holds a
change of an entity they wait for that is not itself waiting in its buffer (the page waiting for the project is lost with it).
Seed 101,109 reduced (12 steps) is kept as `s101109-restore-held-by-lost-history` (101109, 13 steps) with one more step:
25 hours on every clock, after which A#3 is still replaying and shows LostHistory naming A, in product and model alike (a fact
of the history): the other half of D-10's sentence holds in both. Planted in `PlantTests`: with each waiting change shown
waiting for an entity B holds applied, the restore left replaying is reported again. Seeds 101,109, 101,467 and 101,559 run
clean and compared to the end. The excuse has a ceiling of 1 over the fixed set, and `Excluded ledger: a change held only at
an instance that no exchange reaches at rest` a ceiling of 3 (0 before): the three changes that history's restore writes as it
adopts, held only by it while it is left replaying.

**Seeded faults**, each found alone by `ProductAgainstModel` in its history, in a scratch copy with the patch applied:

| Fault | What it breaks | Found by | First finding |
|---|---|---|---|
| K11-K1 | where an older instance serves its own stream from is not kept | `c142-retired-instance-pruned-its-own-stream`, step 16 | Report differs at Report.Alerts |
| K12-K1 | that entry dropped at the next report of the peer's current incarnation | the same, step 17 | Report differs at Report.Alerts |
| K13-K4 | the refusal's alert kept past the answer that shows the site it has gone back | `k4-refusal-alert-ended-by-the-gone-back-answer`, step 10 | Report differs at Report.Alerts |

The D-10 excuse has no fault of its own: nothing in product or model changes.

**Seeds 101,001 to 101,060.** The run's summary: `60 histories in 2668 s; 56 clean, 60 compared to the end`. All four
findings (seeds 101,009, 101,022, 101,024 and 101,044) were the new ledger name's, too wide in its first form: in 101,022 the
change was one of A#1's at a sequence of A's first stream that B#3 had received to 50 (the change at 17), holding another
change at that sequence;
the name now leaves out a change written after going back or at or below what the instance judged has received of its stream.
Run again, the four are clean and compared to the end (`4 histories in 187 s; 4 clean, 4 compared to the end`). The 56 were
not run again: the change only narrows the name.

### P1A-0, the three hosted surveys after decision 102

Twelve seeds failed in the three hosted surveys (100,001 to 100,600, 101,001 to 101,600 and 102,001 to 102,600, on
decisions 101 and 102). Each was replayed here and failed the same way.

**The harness's own, corrected.**

- Seeds 100,561, 101,596 and 102,205: decision 102's ledger name was too wide. The changes it named were lost at a put back,
  not pruned. K-1 says the alert reports changes "its writer has pruned"; the name now also needs the writer to hold the
  change still, by the ledger's record. `s101596-lost-at-a-put-back-not-pruned` (12 steps) keeps it, and its changes are
  named `Ledger lost with its instance, at or below a fence held`. Seed 100,561 failed in the product and the model alike: replayed
  with the wide name put back, it gives nine findings in each. This account first said that it failed at the product only, read from
  a summary that ended at the product's first five. Neither side raises the alert.
- Seed 100,477: the convergence point asked B#8 for a seed while B#8 was stopped at pruned history and had adopted nothing.
  Decision 49 defines an export only at an adopted instance, so the product threw (`InvalidOperationException`: "the
  contract's ExportSeed has no refusal to carry it"). The case became reachable when decision 102 (1)'s alert brought A#6 to
  PrunedHistory naming B. `SeedWherePruned` now leaves such a site as it is: `Convergence I-9: a site at pruned history not
  seeded from a peer instance that has adopted nothing` (floor 1), with `s100477-no-seed-from-an-instance-at-pruned-history`
  (12 steps, 2 skipped).
- Seed 100,290: seed 101,429's isolated restore again (added after this range last ran) restored A again while an older
  instance of B (B#1) had answered A's enabling. The new A#3 adopted below what B#1 knew current and was retired at its first
  exchange with B#1 (I-5). B#3, seeded from A#3, was retired too, and the label only B#1 held was lost, because A may not ask
  B#1 for it (I-10, decision 98). The isolated path is now skipped where an older instance answers: `Convergence I-6: an
  isolated restore beside a peer gone back left as it was, an older instance of the peer having answered it` (floor 1). The
  history is `s100290-isolated-beside-an-older-peer-instance` (14 steps). `Excluded I-10: a site gone back with no instance of
  its peer to seed it from` has a ceiling of 1 (0 before).
- Seed 102,521: B expunged a page, A received a message that cites it in its redacted form but not the purge, and B was
  seeded over from A, so the purge was lost with B#1. As for a stub whose purge is lost, `Ledger a message in another form
  whose purge is lost` (floor 1) is counted and nothing is named. The history is `s102521-redacted-where-the-purge-is-lost`
  (10 steps).

Run again with the changes, the six seeds (100,290, 100,477, 100,561, 101,596, 102,205 and 102,521) are each clean and
compared to the end.

**Product, model, or not settled.** Reported to the lead with the reduced histories: 102,163 (the product keeps K-4's
alert and fence after completed exchanges with B's current incarnation), 102,462 (the model holds X-3's purge for K-1's fence
hold) and 102,598 (the convergence point puts a jumped clock right from a corroboration, which T-5 says moves no reference;
the harness's own, not corrected). 102,143, 102,547 and 102,571 are on both sides and not classified yet.

**Seeded faults brought back.** I13-I7, I17-I10, I9-I7 and K4-K4 no longer applied after the exchange code moved. Each was
made again in a scratch copy and was found alone by `ProductAgainstModel` over the fixed set:

| Fault | Found at | First finding |
|---|---|---|
| I13-I7 | core seed 110, step 81 | Report differs at Report.Alerts |
| I17-I10 | core seed 100,028, step 70 | outcome differs at exchange |
| I9-I7 | `i7-older-instance-shows-the-peers-own-stream-pruned`, step 13 | Replication differs at Replication |
| K4-K4 | `f151`, step 172 | Report differs at Report.Alerts |

K4-K4 now removes only the two calls. The method stays because the gone-back answer of decision 102 (2) calls it.

**After the rulings (decision 103).**

- **Seed 102,462.** The model was corrected (decision 103: X-3 and K-3 (b) read the acknowledgement alone). The reduced
  history is kept as `s102462-purge-read-from-the-acknowledgement-alone` (14 steps). Its fact is the purge B's retention
  issues at step 71 (`job Retention: 1 purged, …`). By the first trace, the old model issued nothing there, so the fact would
  fail on the old model.
- **Seed 102,598: the true time.** The convergence point now puts a jumped clock right as an operator who knows the true time
  would. It reads `WorldRun.TrueTime`, which is the harness's own record, never a reading the site keeps of itself.
  - World time moves with a clock step on every instance. An instance is ahead of world time by the time that steps naming
    it let pass (elapse, suspend, a restart's or a reboot's downtime). It is also ahead by whatever it took from the
    instance it replaced: a restore that replaces, or a seed, takes the replaced machine's clock unless an offset is given.
  - A jump, a set, a reboot's wall-clock error and a restore's or seed's offset move the wall clock alone, not the true time.
  - The clock is set back only where it is ahead of the true time. A clock behind the true time is not jumped, and setting
    it forward could make it so.
  - Before the change, a corroboration by B#2's clock (which T-5 lets move the corroborated reading, not the second
    reference) left A's clock "put right" to its jumped time. A then refused every write and never had B's expunge.
  - The history is kept as `s102598-jumped-clock-put-right-to-the-true-time` (9 steps), with facts at step 55 (corroborated
    00:01:30, read-only ClockJumped) and step 58 (corroborated 00:00:00, read-only no).
  - The planted test `A_jumped_clock_left_as_it_is_is_reported` shows the model's A, when it shows no jumped clock, left as
    it is and reported (site-site, "Model sites differ"). It replaces the planted test that hid the corroborated reading,
    which no longer decides anything.
  - `m86` keeps its point, but its accepted time is now 23:58:30, because A's clock, 90 s behind, is left behind.
- **Seed 102,571: not classified.**
  - Reduced to 13 steps: A is put back after B was seeded from it, then writes on; B is restored rejoining, stopped before
    its replay; A is restored isolated.
  - B#3's mark asks for siteA/#1 to 10. It holds a cursor at 9 and no row of the stream, which is A#1's first history,
    received by the seed. A#2 holds another history of #1 to 10 and serves nothing of it, on either side.
  - I-10's comparison of identifiers ("nothing is concluded where either side has no identifier to give") is where I
    stopped.
- **Seeds 102,143 (57 steps) and 102,547 (not reduced):** not looked at again.

### P1A-0, the open seeds of the hosted surveys

**Seed 102,547: a peer's writes held only by an older instance that cannot learn they are fenced; the rules do not say.**
Reduced with the ledger alone from 165 to 18 steps, then replayed with every comparison and traced. The product and the model
agree on every report, and the ledger alone finds it, in both, at step 165. In outline:

- A creates a project and is backed up (b29). It is restored rejoining (A#2), pulls B, and B prunes its log. A is put back
  to b29 (step 77), so A#1 runs again beside A#2. At the convergence point A#1 learns it is retired and fences itself
  (SelfFenced). It also holds no row of site B: B's creation was pruned before A#1 could pull it, so A#1 shows PrunedHistory,
  and every later Site.Update of B waits in A#1's buffer for `Site:siteB`.
- B is restored rejoining (B#2, incarnation #29) and opens. The link between A#2 and B goes down. B#2 is backed up (b141,
  B/#29 at 2) and writes a page (B/#29 3 and 4). At the next settle only A#1 pulls it, and applies the page.
- B is restored from b141 (B#3). A#2 is out of reach, so B#3 opens degraded on the operator's acknowledgement (I-6). B#3,
  and A#2 after it, hold #29 retired with fence 2.

At step 165, B#3 and A#2 hold B/#29 to 2, and A#1 alone holds 3 and 4. B#3 pulls from A#1 and completes with nothing to
deliver, because a complete retired stream is not asked for until its fence rises (I-7). Under I-3, the fence would rise
to 4 the moment A#1 learned #29 was retired, since A#1 has received 4. But I-5 lets a site merge incarnation reports only
into a Site row it holds, and A#1 holds none, so it never learns it. So nothing moves, and no alert names the two changes. The
only notices are B#3's degraded acknowledgement, which accepts that the restore "may lack its own site's later writes, which
the peer holds" (I-6), and A#1's SelfFenced and PrunedHistory alerts.

The ledger finds `a committed change not received while an instance that answers holds it` at A#2 and at B#3, and names
A#1 as the holder. Its `AboveAFence` name applies only where the writer's site alone holds the change, and here A#1 holds it too.
No decision covers this case:

- Decision 98's excuse (an older instance of the peer, never asked) needs the writer to have raised GoneBack, and B#2 did not
  go back. It was replaced by a degraded restore.
- Decision 101's excuse (SelfFenced) is for the writer itself, not for a holder.
- Decision 102 (1) is for a stream the writer pruned.

The case is neither a model fault nor a product fault. The harness should not excuse it until a rule says the loss is accepted.

**Question for a ruling.** I-8 promises that a peer "takes everything the instance wrote". I-3 and I-5 together leave
another site's later writes, held only by an older instance with no Site row of their writer, below no fence that will ever
rise. Which outcome is right?

- (a) The loss is accepted. Then the ledger needs a name for it: held only by an older instance of the other site that knows
  no Site row of the writer, above the fence the newest instances hold. The notice would be the degraded acknowledgement,
  and I-10's advice to stop older instances before a restore.
- (b) The instance should report it. For example, an instance with incarnation reports waiting on a missing Site row
  reports the heads it holds of that site's streams, so the puller raises its fence or reports the gap as a rejection (I-2,
  D-7).

The reduced history (unregistered world) is below. It is not added as a fixed history, because it fails on this build and
waits for the ruling:

```
CreateProject(2, A, p2); TakeBackup(29, A, b29); RestoreBackup(36, b29, rejoining); EnableReplication(64, A);
Pull(65, A <- B, Everything); Elapse(67, 7,862,400 s); RunJob(71, B, ChangeLogPruning); PutBack(77, b29); Converge(78);
TakeBackup(79, B, b79); RestoreBackup(84, b79, rejoining); CompleteRestore(86, B); Link(128, A, B, down);
TakeBackup(141, B, b141); CreatePage(143, B, g143 in p2); Settle(144, 20); RestoreBackup(145, b141, degraded);
Converge(165)
```

**Seed 102,143: D-10's excuse was too narrow (the harness's own); corrected.** Reduced from 57 to 18 steps:

- B creates a project, is backed up, and writes a label. A is seeded from B, and the seed's cursor of B's stream names the
  label.
- B is put back and writes on under the same incarnation, so the project's creation now survives only in A#2's seeded state.
  That state holds no row of it.
- A#2 sets the project's policy. At the first convergence point A is restored again (A#4) and B is seeded from it, and A#2 is
  retired. A#4 is backed up and restored as A#5. B#2 and A#5 receive the policy and buffer it for the project.

A#5 is the restore left replaying, in product and model alike. That is decision 102 (3)'s shape: lost history, which D-10
reports. Twenty-five hours later both sides show LostHistory naming A at A#5. The excuse missed it for two reasons:

- It matched a dependency by identifier alone. A project's policy has the project's identifier, and A#2 holds the policy's own
  change applied, so the excuse took that row for a holder of the project.
- It counted a stream whose mark is 0 and which has no cursor (B's first stream) as one the mark still needs.

It now matches by kind and identifier, and a stream counts only where the mark is above what has been applied. The history is
kept as `s102143-restore-held-by-a-project-only-a-seed-held` (19 steps: the 18 and the 25 hours). It has the excuse's counter,
and a fact at step 139: replaying, LostHistory naming A. The ceilings rise: the excuse's from 1 to 2, and `Excluded ledger: a
change held only at an instance that no exchange reaches at rest` from 3 to 5 (the two changes A#5 writes as it adopts). Seed
102,143 replays clean and compared to the end (`1 histories in 39 s; 1 clean, 1 compared to the end`).

It is not the same cause as seed 102,571. There, nothing waits in a buffer. Both have a peer put back after the other site
was seeded from it, but in 102,143 the restore waits for a lost dependency, which D-10 reports. In 102,571 it waits for a
stream that the only answering instance will not serve, and nothing reports it. F-9's excuse (`ReplayHeldForCounter`) counts
a mark of 0 the same way; no history needs it, and it is left as it is.

**Seed 102,163, after the product's correction.** The reduced history (6 steps) is kept as
`s102163-refusal-moved-to-the-registered-row`. A holds no row for B; B deregisters A; A's pull is refused as deregistered,
kept on A's state (fact at step 79: DeregisteredByPeer); B registers A again; A is backed up and restored rejoining, and
registers B as it adopts (fact at step 89: peers B Enabled); at the convergence point A#2 opens with no alert (fact at step
118). Seeded fault K14-K4 is the product's correction taken out (`git diff 3980f0d 3980f0d^ -- src`). Applied to a scratch copy,
built there, and run with `ProductAgainstModel` on this history alone, it is found at step 118 (`Report differs at
Report.Alerts`: the product keeps DeregisteredByPeer at A#2, the model shows none). The whole fixed set was not run with it.

**K-4, the product engineer's open case.** The case was a site that holds its peer as deregistered and is then refused as
deregistered by that peer, so that the refusal lands on that row and registering the peer again replaces the row without its
fence. Through the contract's steps the refusal cannot reach such a row, in the product or in the model:

- a site that holds its peer deregistered does not call it (a pull is `Unreachable`), and a restore or seed load asks nothing
  of a peer its loaded rows hold deregistered (K-4);
- a site already fenced by the refusal refuses the deregistration and the registration as read-only (`DeregisteredByPeer`).

`k4-fenced-site-neither-deregisters-nor-registers-its-peer` (11 steps) holds both, as facts at steps 6, 7 and 10. The
generator draws every step involved, but no order of them reaches the row. A race of a deregistration against an exchange in
flight could reach it, and the generator draws no such race.

**Seed 102,571: a restore left replaying with no notice to anyone; the rules do not say.** The history has 13 steps:

- A writes a page (A/#1, 8 and 9). B is seeded from A, and the seed's cursor of A/#1 at 9 carries the identifier of that change.
- A is put back to before the page and writes on under the same incarnation: a label and a page at A/#1, 8 to 10. No
  exchange happens meanwhile, so nobody finds that A has gone back.
- B is backed up and restored rejoining (B#3, replaying). A is backed up and restored rejoining. B#3 is in maintenance, so it
  is out of reach, and A#2 opens degraded on the operator's acknowledgement (I-6).

At the convergence point B#3 replays from A#2, A's current incarnation, which reports A/#1 to 10. B#3 asks from 9 and names
its change there. A#2 holds another change at 9, so the request is for a stream of A#2's own site that A#2 does not write
under. A#2 holds no row of site B, because A never received anything from B. So A#2 knows no incarnation of B (I-5), and
cannot hear B#3 as the peer's current incarnation (I-10, decision 97). It concludes nothing, and serves nothing of A/#1. The
product answers with an empty batch (`ResponderGoneBack`, rolled back). The model answers `HoldsAnother`, which the puller
ignores for a stream of another site. A#2 cannot get B's row either, since B#3 serves nothing while it replays.

So B#3 stays at its replay for good, and neither site shows an alert. This is not D-10's shape (decision 102 (3)): nothing
waits in a buffer, and no bound ever reports it. The oracle must not excuse it under that name. Serving A/#1 10 would be
wrong, because it would join two histories of one stream. The rules say nothing of the puller here. I-10 judges only the
streams of a site's own site, and I-7 lets a mark fall only where the peer reports less.

**Question for a ruling.** In the restore, the peer's current incarnation, as B#3 knows it, holds another change of the
peer's own stream at a sequence B#3 has received. Should that count as evidence that the peer has gone back? If so, the
restore would treat the peer as out of reach (I-10: "to a restore, a peer that has gone back is one it cannot reach") and raise
an alert that names the peer and the stream, so that the operator restores again degraded and seeds A from it. The other way
is to accept the wait and add a notice for it. Either way, the responder would have to tell the puller that it holds another
change: the model already does, and the product does not.

### P1A-0, decision 104

Decision 104 rules both open seeds (C-143, C-144), and the product and the model follow it. On that build each seed replays
clean and compared to its end: 102,571 (`167 steps, 133 performed, 34 skipped`) and 102,547 (`190 steps, 172 performed, 18
skipped`). Both reductions are clean too.

**Seed 102,571 (C-143): no new name.** The mark falls, B#3 opens, and A#2 finds that it has gone back. A#2 then holds B's row,
and it is rebuilt from a seed of B. The ledger names what is lost with the existing names ("lost with its instance" and
"written after going back"), and the convergence counts "a site gone back replaced by a seed from its peer". The fall itself
is held by facts. `s102571-mark-falls-on-the-peer-holding-another` (18 steps) is the 13-step reduction, with the convergence
point split into steps. A registers B (167), and B#3 pulls A (169). B#3's first completion takes A#2's mark of A's earlier
stream, 10 (170). The next pull is told that A#2 holds another change there, and the mark falls to the 9 that B#3 has
received (171: `marks A 3, A 9, B 3`). The completion then opens B#3 (172). A new fact, `Marks`, gives the high-water mark by
site and value.

**Seed 102,547 (C-144): a ledger name.** The change B#2 wrote above the fence, held only by A#1, was excused under decision
98's existing name, because B#3 now raises StreamParted. That name is wider than this rule, so a narrower one is counted
first: `Ledger above the fence at an older instance that does not know its incarnation, reported by StreamParted (decision
104)`. All of these must hold:

- the change is of a retired stream of the alerting instance's own site, above the fence that instance holds;
- the alert names exactly the first sequence above that fence;
- the older instance that holds the change does not know its incarnation.

It has a floor of 1. `s102547-parted-above-the-fence-at-an-older-instance` (19 steps: the reduction, whose one step 64 became a pull and a completion when the simulator was mended; see "The simulator replays no refused enabling") counts it. It has facts at
step 145 (`no stream parted`) and step 165 (`parted stream of B fence+1 naming A`), from a new fact, `Parted`.

**Seeded faults.** Each is applied to a scratch copy, built there, and run with `ProductAgainstModel`:

| Fault | What it breaks | Found by |
|-------|----------------|----------|
| D104a | the restore's mark does not fall | `s102571-mark-falls-on-the-peer-holding-another`, step 171, `Replication.HighWaterMark` |
| D104c | the alert above the fence is never raised | `s102547-parted-above-the-fence-at-an-older-instance`, step 165, `Report.Alerts` |
| D104d | streams of known incarnations reported as unknown, so the alert is raised for an older instance that knows the incarnation | `s102143-restore-held-by-a-project-only-a-seed-held`, step 88, `Report.Alerts` (whole fixed set, the first finding) |
| D104b | the mark falls on an older instance's word | nothing in the fixed set (170 histories clean); kept, not run |

D104b needs a restore in replay that pulls an older instance of the peer holding another change. A directed history was
tried. A `Pull` named at `A#1` (registered, its link up) is `Unreachable` in both the product and the model, and the engine
offers no other step that makes it. No other path through the contract was found, and the history was dropped.

**Patches remade.** Two patches no longer applied to this product, and both were remade to the same meaning:

- L1-I8: the model's incarnation entries changed.
- I13-I7: the request handler moved.

Every other patch applies (`git apply --check`). Run alone on the fixed set, I13 is still found by core seed 110 (step 81, `Report.Alerts`), and L1 is still found by the ledger (step 59).

### P1A-0, the fresh range 103,001 to 103,600

The hosted survey of this range found five seeds; the other 595 were clean. Each reproduces locally on this build with the
same finding, and each was reduced and traced.

**Seed 103,213: the model's (T-8).** Product and model disagree at step 157, `Report.Alerts`: the alert of an HLC ahead names B
in the product and A in the model. Reduced to 14 steps (two of them skipped):

```
Restart(39, B, +60 s); Elapse(52, 91 days); CreateProject(63, A); Settle(64); CreatePage(65, B); Settle(66);
TakeBackup(73, A, b73); RestoreBackup(81, b73, isolated, stop); CompleteRestore(83, A); RestoreBackup(85, b73, rejoining);
SetClock(132, B); Converge(157)
```

- B's clock is 60 s ahead. B's page reaches A, so A's last HLC is B's, 60 s ahead of A's wall clock and within the skew bound.
- A#2 is loaded from b73 at 00:00:00, below that HLC. So the load names B: "a load counts likewise, by the highest HLC the
  loaded rows hold: it names the site written in that HLC ... when that HLC is ahead of the wall clock at the load". Product and
  model both name B at the load, and A#2 opens isolated.
- At the convergence point A#2's wall clock is set back to 3 January and its replication is enabled. The enable adopts afresh
  (#36), and the adoption is A#2's own stamp, which raises only the logical counter (060000.2).
- The product keeps B. The model takes the enable's adoption for a load of its own last HLC (060000.1@A#26) and names A.

T-8 says "A stamp of the site's own that raises only the logical counter changes nothing in who is named". So the product
follows the rule. Nor does "where the HLC is ahead only because the wall clock was set back afterwards, the site names
itself" apply, since the HLC was already ahead at the load. In the model, `SiteLogic.Restore.cs` passes `Store.LastHlc` to
`Adopt` as the last HLC loaded at an enabling that adopts afresh, and `Adopt` sets the origin as at a load. Left failing for the
model.

**Seeds 103,300 and 103,347: the fuzzer's own, one cause; corrected.** Both differ after settling at `Registers.AuditEvents`, in
product and model alike: A#2 holds audit events that B#2 lacks. 103,347 reduces to 7 steps (deregister; prune; back up B; restore
it twice from one backup, the second beside the first; converge), and 103,300 to 12. In both, B's newest-numbered instance, B#3,
is fenced as retired. B#2, the instance that answers and is not fenced, shows PrunedHistory naming A, because A#2 cannot serve
B's retired stream. A site at pruned history "returns only by a seed" (K-4, I-7), but the convergence point checked the newest
instance alone, so it never seeded B. Now, where the newest is fenced as retired, it checks the newest instance that answers and
is not fenced, as `SeedExporter` already chooses, and counts `Convergence K-4: a site seeded where its current instance, not its
newest-numbered, met pruned history` (floor 1). The fixed history `s103347-pruned-history-at-the-current-not-the-newest` holds it.
Both seeds replay clean and compared to the end (`144 steps, 128 performed`; `158 steps, 144 performed`).

**Seed 103,091: product and model agree; ruling needed (I-10).** The ledger finds, at A#3, the two changes A#2 wrote as it adopted
(A/#20, 1 and 2) not received while instances that answer hold them: A (instance 1, fenced) and B#4. Reduced to 14 steps:

```
ExportSeed(28, A, e28); Converge(69); TakeBackup(74, A, b74); RestoreBackup(78, b74, rejoining, A left running);
Settle(102); TakeBackup(104, A#2, b104); CreateLabel(105, A); Pull(108, B <- A); PutBack(110, b104); Pull(113, B <- A);
SeedSite(117, e28, B); TakeBackup(122, B, b122); RestoreBackup(131, b122, rejoining, replace); Converge(135)
```

- A#2 is put back after B received its label, so A#2 has gone back.
- B#3, restored from b122, adopts #34 and is left replaying beside A#2. The convergence point restores B again degraded from b122
  (B#4, #39). That restore does not know #34, and it is fenced as soon as A (instance 1) reports #34 as B's current incarnation.
- A#2 is replaced by a seed from B#4 (A#3), exported before B#4 had A/#20. A#3 knows #20 retired at fence 2 and holds nothing of
  it.
- B's current incarnation, #34, is B#3's, which is stopped. I-10: "an instance asks an older instance of the peer for nothing
  ... until the peer's current incarnation has reported to it since its load". That report never comes, so A#3 never asks B#4.

No ledger name covers this: decision 98's needs the newest instance of the other site to stand for the peer's current
incarnation, and here it does not. The question: is this the loss I-10 accepts ("None of this helps a site that does not know
that a newer instance of its peer exists"), to be named, or is the convergence point's second degraded restore of B (from the
same backup, beside an instance whose incarnation was already reported) an operator step the rules would not take? Left failing.

**Seed 103,109: product and model agree; ruling needed (D-10).** At step 180 B#3 is a seed left replaying, in product and model
alike: "a restore left replaying". The ledger's stub finding of the full seed is gone from the reduction. Reduced to 17 steps:

```
CreateProject(2, A); Settle(3); TakeBackup(4, A, b4); CreateEmbeddingSpace(9, A); Settle(23); Elapse(24, 91 days);
RunJob(28, B, pruning); RunJob(29, A, pruning); CreatePage(62, A, g62); Settle(64); AddRevision(68, B, on g62);
RestoreBackup(83, b4, rejoining, degraded, A left running); TakeBackup(97, B, b97); CreateLabel(98, B); Settle(100);
PutBack(101, b97); Converge(180)
```

- B#3 is a seed from A#3 (A#3 is restored from b4, from before the page). It holds B's revision of the page (B/#3 4) waiting for
  the page and its first revision (A/#1 9 and 10).
- A#3 has A/#1 only to 8 and cannot serve them. The only running instance that holds them is A (instance 1): left running at the
  restore, fenced as retired, and never the instance a replay is pointed at.
- D-10's excuse (`ReplayHeldForLostDependency`) does not apply, because it counts any instance that is not stopped as a holder.

D-10 calls a dependency lost when it "never arrives", and here it never does. But A (instance 1) serves its streams up to its
fence (I-8), and I-10 asks that an older instance be "stopped, or cut off, before a restore". The question: does D-10's lost
history cover a dependency held only by a running older instance of the peer that the replay is never pointed at, so that the
excuse should count only the instances the replay can reach? Or should the convergence point point the replay at that instance?
Left failing.

**After the rulings on 103,091 and 103,109.**

*103,091: corrected.* The ruling: a site with no running instance that is not fenced as retired, whose current incarnation is a
stopped instance's, has no current instance, and "the remedy is another restore" (I-6, I-8). The convergence point now restores
such a site again, from the backup its newest instance was restored from, rejoining and opening degraded where the peer is out
of reach. It counts `Convergence I-6: a site with no current instance restored again` (floor 1), and the fixed history
`s103091-restored-again-without-a-current-instance` (the 14-step reduction) holds it. The restore itself does not come out
current: B#5 stops at the pruned-history check, because A#3, a seed, holds none of B's earlier streams. The existing seeding of
a site at pruned history then seeds B from A#3 (B#6), and B#6 opens as B's current incarnation. Once it has reported, A#3 takes
A/#20 1 and 2 at the fence, and the ledger finding goes. The full seed replays clean and compared to the end (`160 steps, 137
performed, 23 skipped`).

*103,109: turned away by K-1; not changed.* The ruling has the convergence point pull, for a replay, from every running instance
of the peer, fenced older ones included. Tried: B#3's pull from A (instance 1) completes, but it brings nothing. A (instance 1)
holds A/#1 only from 10 (`log siteA/#1 10..11`), because its own log pruning at step 29 removed 9, the embedding space, after B
had received it. B#3 asks from 9. K-1: a site "serves a stream only from where it holds it without a gap ... a request from
below its lowest row is answered with nothing". So the page and its first revision (A/#1 10 and 11) cannot reach B#3 from A's
first instance. The only other holders of 9 are B's instances, all stopped (B is put back and goes back). The pull was not kept,
since nothing reaches it. The shortest steps are the 17-step reduction above. B#3's mark of A/#1 is 8, so the pruned-history
check stops nothing (I-7: "It stops only for what its replay still needs"), and B/#3 4 waits for good. D-10's excuse counts A's
first instance as a holder of the page (`ReplayHeldForLostDependency` reads its log rows), although that instance cannot serve
it across its gap.

The ledger's stub finding of the full seed stands after the change (`a change held in another form where its purge is not held`,
at A#4, on a conversation and a message). Reduced by the ledger alone to 18 steps, it has the same shape:

- B writes a conversation and a message, and A expunges them after a settle.
- A is restored from b4, from before the purge, with its first instance left running.
- B is put back and goes back.
- A#3 holds the conversation and message as stubs. The purge that made them stubs is held only by A's first instance, past the
  same pruned gap, and by B's stopped instances.

The ledger's `PurgeIsLost` counts A's first instance as holding the purge, so it does not name it lost. Both findings are the
fuzzer's reading of a holder that K-1 keeps from serving. In the product and the model alike, nothing can serve A/#1 past 9 to
anyone who lacks 9. The question: is a change held only by an instance that can serve it to no one across a gap it pruned lost
(D-10's lost history, and lost for the ledger), so that both should count a holder only where it can serve from the asker's
cursor? Left failing until ruled.

*103,091, ruled.* The change stands. The site returns by the seed that follows: the restore stops at the pruned-history
check, and the seed then brings it back. That is the rules' own sequence (I-7, K-4).

*103,109, ruled: lost history; corrected.* The ruling: a change is lost to an asker where no instance that still takes part in
exchanges can serve it to that asker without a gap (K-1). The loss is the one I-10 names, where one site has gone back and the
other was restored: what the stopped site "had received of the restored one, and the backup lacks, is then held by the stopped
site alone", here A/#1 9 to 11. D-10 covers the waiting change. Two names now count a holder only that way:

- D-10's excuse (`ReplayHeldForLostDependency`) counts a holder's row only where the instances that are neither stopped nor gone
  back between them hold that stream at every sequence from just above the restore's cursor up to the row. Where only such rows
  remain, the restore is held, and `Convergence D-10: a restore held by a dependency held only past a gap` is counted.
- The ledger's stub branch names a stub `Ledger a stub whose purge is held only past a gap` where the purge's holders cannot
  between them serve it the same way. It is checked before the existing `a stub whose purge is lost`, and that name and the
  redacted form's are unchanged.

Each new name has a floor of 1. The fixed histories `s103109-restore-held-by-a-dependency-past-a-gap` (17 steps) and
`s103109-stub-whose-purge-is-past-a-gap` (18 steps) hold them. The ceilings rise: D-10's excuse from 2 to 3, and `Excluded
ledger: a change held only at an instance that no exchange reaches at rest` from 5 to 8 (the restore's three adoption
changes). The full seed now replays clean and compared to the end (`178 steps, 147 performed, 31 skipped`).

An open point, stated and not solved: after D-10's report the remedy is a seed. A#3 holds B's revision (B/#3 4) in its log
while it waits in its own buffer for the page. A seed of B from A#3 carries A#3's cursor of B/#3 (received 5, applied 3), and
the replay pulls B/#3 4 again from A#3. In the trace, every seed of B from A#3 (B#2, B#3) buffers it again, waiting for the
page, in product and model alike, and so every such seed is left replaying again.
Decision 106 settles it (see "Decision 106, part one").

*103,213, after the model's correction.* The full seed replays clean and compared to the end (`151 steps, 142 performed, 9
skipped`), and so does the reduction. It is kept, without its two skipped steps, as `s103213-enable-adopting-afresh-keeps-the-name`
(12 steps). Its fact at step 157 is `alerts HlcAheadOfWallClock naming B`, in both.

*Cost.* The whole fixed set without and with the two changes (Release, survey mode): every history that was there performs and
skips the same steps and is compared to the end. Every coverage count that differs (`Alert PrunedHistory` 50 to 53, `D-7
Applied` 3,183 to 3,240, and others) differs by exactly the counts of the two new histories run alone. No existing fixed history
changed. 103,300 and 103,347 replay clean and compared to the end, as before.

**The hosted ranges at 4accc55: seeds 100,246 and 101,245.** 102,001+600 and 103,001+600 ran 600 clean and 600 compared to
the end, and every seeded fault that runs was found within budget. 100,001+600 and 101,001+600 each ran 599 clean, with all
600 compared to the end. Both ranges were clean at 2db67fc. Both findings reproduce locally. Both come from the convergence
step that restores again a site with no current instance (e05b4ee, for 103,091): they are clean at d2a1890, and they fail at
e05b4ee and after.

- *100,246*: `[invariant] step 125: a restore left replaying` (A#4), product and model.
- *101,245*: `[invariant] step 136: Product buffered at rest for ClockSkew`, five times.

*The cause: the fuzzer's own (I-6; ruling F-8).* Each site is restored, and both restores are left replaying. At the
convergence point B is restored again beside A's restore, as before. The new instance is fenced as retired at once, because
A#4 holds as B's current incarnation the incarnation of B#2, which is now stopped. That is ruling F-8's state, and before
e05b4ee it was left as it is and excused (`Excluded F-8: a restore left replaying beside its peer's retired newest instance,
the peer's current incarnation held by no running instance`). The new step reads the same state as "a site with no current
instance" and restores B again in every round. Each new instance is retired in the same way, so the step's remedy cannot
work there. In 100,246 it restored B four times and left A#4 replaying. In 101,245 it restored B three times and left B's
change buffered for skew at A's newest instance. Neither outcome is excused.

*The correction.* The step no longer restores again a site whose peer's newest instance is in the state ruling F-8 leaves as
it is: the peer is a restore left replaying, this site's newest instance is retired, and the incarnation the peer holds as
this site's current belongs to no running instance (the excuse's own test, `RetiredPeerHolderGone`). The state is counted as
`Convergence F-8: a site with no current instance not restored again beside a restore F-8 leaves replaying` (floor 1) and
left to F-8, as the procedure before e05b4ee left it. 103,091 still restores again and replays clean (its peer was not in
F-8's state).

*Fixed histories.* Two reductions are kept: `s100246-no-current-instance-left-to-f8` (25 steps) and
`s101245-no-current-instance-left-to-f8-skew` (22 steps, 2 skipped). Two ceilings rise: `Excluded F-8` from 0 to 2 (one from
each history), and `Excluded ledger: a change held only at an instance that no exchange reaches at rest` from 8 to 15 (the
seven changes the two histories leave at instances no exchange reaches). Both full seeds replay clean and compared to the end
(`143 steps, 128 performed, 15 skipped`; `158 steps, 142 performed, 16 skipped`). So do 103,091, 103,109, 103,213, 103,300
and 103,347, with their counts unchanged.

*Cost.* The whole fixed set: 177 histories, all clean and compared to the end. Every history that was there performs and
skips the same steps. Every coverage count that differs differs by exactly the counts of the two new histories run alone.

**The fixed set's budget, then.** 507 s for 334 tests in two lanes, alone, against 300 s. Ruled since: four lanes and 400 s ("Budgets").

### Decision 106, part one

Decision 106 settles the open point under seed 103,109: a seed kept short of a mark only by changes its exporter holds waiting
too now opens (I-7, D-10); a restore from a backup does not (C-148). The model came first, so until the product followed, the two
differed by design at such a seed. The fixed set must pass with the old product and with the new one, and so rests on no such seed.

*What broke.* With the new model and the old product, 175 of the 177 fixed runs were clean. The two that differed each ended
with a seed left replaying: `s101109-restore-held-by-lost-history` (step 55) and
`s103109-restore-held-by-a-dependency-past-a-gap` (step 180). Two plant tests built on the first failed with it. With both
sides new, all 177 were clean, but those two seeds opened, so what the two histories were built to reach was no longer reached.

*What replaced it.* Both keep their names, their counters and what they hold, on a restore that rejoins:

- `s101109-...` (still 13 steps): A is backed up before it writes the project, and is restored from that backup where it was put
  back before. A#3 replays the page from B and waits for the project. Its fact at step 56 is unchanged. The plant tests are
  unchanged and pass.
- `s103109-...` (17 steps to 24): what the convergence point did (A restored again, B seeded from it) is now done by steps. B#2
  is backed up before it buffers the revision; B#3, restored from that backup, is held past the same gap, while A#3 holds the
  revision waiting too, which is C-148's state. A new fact holds B replaying at step 180.

*Ceilings.* `Excluded ledger: a change held only at an instance that no exchange reaches at rest` falls from 15 to 14, since the
second history now leaves two such changes, not three. No other floor or ceiling changed, and neither did the oracle.

*Runs.* The fixed set, 177 runs, is clean and compared to the end with either product, with every coverage count the same in the
two. The suite passes 477 with either. No other history changed: every count that differs from the last record is accounted
for by the two histories run alone, before and after.

*Left for part two, once the product has merged:* fixed histories in which the seed opens (the two histories as they were run
clean with both sides new, and can come back under names of their own); D-10's excuse narrowed to restores from a backup, since
it still excuses a seed left replaying, which the rule now opens; seed 103,109 in full; the convergence point's use of the new
opening; the seeded faults of decision 106; the hosted ranges. Four patches of `tools/fuzz/faults` do not apply over the
product's change and need remaking: `D3-D10-a-wait-on-a-skew-deferred-purge-reported-as-unknown`,
`I25-I10-a-restore-opens-without-a-report-of-the-current-incarnation`, `OF3-I6-restore-opens-before-its-mark` and
`T5-T5-the-first-write-with-no-peer-looks-at-the-flag-alone`.

### Decision 106, part two

The product now follows the rule, and the fuzzer holds both sides to it.

*D-10's excuse.* `ReplayHeldForLostDependency` still excuses a restore from a backup. An instance made by a seed is excused only
where the rule leaves it replaying (`SeedMustOpen`). It is a finding ("a restore left replaying"), whatever the other side does,
where it has received every stream to its mark and every change it holds waiting at or below a mark, embedding sets that wait
for their generation apart:

- waits for a missing dependency,
- waits for no entity named by a purge held as unknown or for skew, and
- is held, waiting for a missing dependency too, by the instance whose incarnation the seed knows as the exporter's current one.

The simulation does not show what a report named, so the last point is read from the exporter's buffer at rest. Two plant tests
hold it: a seed shown kept closed is reported, and the same seed is excused once its exporter is shown holding the changes for
skew.

*The convergence point.* It seeds a site for pruned history and for a site gone back, not as D-10's remedy, and no step of it
existed only because such a seed stayed in replay. Nothing was removed. It now counts, at rest, the newest instance of a site
made by a seed and open short of a mark over changes that all wait for a missing dependency: `Convergence I-7: a seed open short
of a mark, over changes that wait for a missing dependency`.

*Fixed histories.* Five are new, 165 in all:

| History | Steps | What it holds |
|---|---|---|
| `s101109-seed-opens-over-lost-history` | 13 | the old form of `s101109-restore-held-by-lost-history`: the seed opens (55) and reports at once; the exporter reports past its bound (56); both keep the changes in the buffer (C-145) |
| `s103109-seed-opens-over-a-dependency-past-a-gap` | 18 | the old form of `s103109-restore-held-by-a-dependency-past-a-gap`, with a day more at its end: the same, for a page held only past a gap (180, 181) |
| `d106-seed-opens-and-the-dependency-arrives` | 24 | the seed stays in replay before it has received a stream to its mark (15, 17), opens once it has (19), and after the first instance of B runs again both sites apply the page and then the update, and no report is left (23) (C-146) |
| `d106-seed-held-by-a-change-its-exporter-does-not-name` | 18 | the exporter holds one of the two changes for skew, so the seed stays in replay (17) until the skew is accepted and the exporter names both (18) (C-147) |
| `d106-older-instance-of-the-exporter-names-the-change` | 26 | an older instance of the exporter names both changes to the seed, which stays in replay (25) until the current one does (26) |

*Floors and ceilings.* The new count has a floor of 4, one for each of the five but the third. No other floor and no ceiling
changed.

*Seeds in full.* 100,246, 101,245, 103,091, 103,213, 103,300 and 103,347 are clean and compared to the end, and so is 103,109 after
the rulings below.

*103,109: product and model agree; ruled.* With the new rule it runs `149 performed, 29 skipped`, and the ledger reported at
step 180 "a committed change not received while an instance that answers holds it": B/#52 9 to 13, not
held at B#11. At the end:

- A#6 is a restore from a backup, held in replay by a lost dependency (C-148). It is A's current instance, answers nobody, and
  has received B/#52 to 16, applied to 8. B/#52 9 waits in its buffer.
- B is seeded from A#6 by the convergence point, each time it meets pruned history at A's older instance; the last seed is B#11.
  A seed carries what its exporter has applied, so B#11 starts at 8. No current instance of A answers it, so its mark is what it
  holds, 8, and it opens there. It knows B/#52 retired with a fence of 16.
- B#11 cannot get B/#52 9 to 16. A#6 is unreachable to it, and A (instance 1) turns it away for pruned history: that instance has
  pruned A/#1 to 16, and B#11 holds it to 8. A further pull from either, after step 180, brings nothing.
- B#11 reports only the pruned history. A day later A#6 reports B/#52 9 as lost history. D-10's remedy for A#6 is a seed from B#11,
  which would drop what A#6 has received above 8, the changes not lost among them.

The lead's ruling: product and model are right to open B#11 at 8. I-6 has a seed that cannot reach its exporter open, not degraded
(C-130), and an exporter held in replay itself is out of reach like any other. The state under it, two sites that can each only be
seeded from the other, is recorded apart, as a case of the open item on giving up changes that wait for lost history.

The ledger counted A (instance 1) as able to serve the changes, because it judged their own stream alone. By the ruling it now
judges the whole exchange. A change held by an instance that answers is counted as `Ledger held only where the instance judged is
turned away for pruned history, reported by PrunedHistory`, and is no finding, where all of this holds:

- at least one instance of the other site answers, whether or not it holds the change,
- every instance of the other site that answers has pruned what the instance judged needs of some stream (at or below any fence it
  knows; what an older instance has pruned of a stream of the judged instance's own site is not counted), and
- the instance judged shows the alert of pruned history naming that site.

A holder of the judged instance's own site does not alter this, and may be the only holder: it exchanges only with those same
instances. The name has no floor, since nothing in the fixed set reaches it. Three ledger tests hold it: with the alert, without
it, and with an older instance of the judged instance's own site as the only holder, both ways.

The seed now replays clean and compared to the end. B/#52 9 to 16 are counted so. The label at 16 is the one held by an instance of
B's own site alone (B#6): A (instance 1) holds it too, but under the name that B#2's GoneBack reports.

*Seeded faults.* The four patches that no longer applied were remade, each the same fault, and seven are new. All eleven were run
through the script over `fixed` with product against model, and each was found by the finding its line names, within its budget
(the baseline: 182 runs, clean, 1,030 s, with another run beside it):

| Fault | Found by | Seconds |
|---|---|---|
| D3-D10 | `m47` | 371 |
| I25-I10 | `x7` | 264 |
| OF3-I6 | seed 148 | 23 |
| T5-T5 | `n61` | 305 |
| D106a: a seed opens over a change the exporter did not name | `d106-seed-held-by-a-change-its-exporter-does-not-name`, step 17 | 481 |
| D106b: a seed opens before a stream is received to its mark | `d106-seed-opens-and-the-dependency-arrives`, step 17 | 473 |
| D106c: a restore from a backup opens so | `s101109-restore-held-by-lost-history`, step 55 | 434 |
| D106d: a report names a change deferred for skew | `d106-seed-held-by-a-change-its-exporter-does-not-name`, step 17 | 478 |
| D106e: a report names no waiting change | `s101109-seed-opens-over-lost-history`, step 55 | 472 |
| D106f: a seed does not report at its opening | `s101109-seed-opens-over-lost-history`, step 55 | 474 |
| D106g: what an older instance of the exporter named counts | `d106-older-instance-of-the-exporter-names-the-change`, step 25 | 490 |

All 133 patches apply over this tree, and 129 are run. The other 122 lines were not run again here.

*Runs.* The suite passes 492: the 477 before, two for each of the five histories, the two plant tests and the three ledger tests. The fixed set, now 182
runs, is clean and compared to the end; no history that was there before changed a step or a count.

**Seeds 104,001 to 104,600: ten with findings, traced.** All ten replay as the hosted survey reported them. Causes in the fuzzer
are corrected here, and nothing outside the fuzzer was changed. The seeds of the causes marked open stay found until the model or the
rule is corrected.

| Seeds | What was found | Side |
|---|---|---|
| 104,069 and 104,149 | an instance that knows no incarnation of its peer pulls from an older instance of it, and learns the current one in the same pull; the product admits nothing more from it (I-10), the model judges only at the handshake | A: the model; open |
| 104,192 | the peer's row is deregistered and registered again; the model drops the fact that an older instance pruned a needed change, and with it the PrunedHistory alert (decision 102, K-1) | B: the model; open |
| 104,136 | a change held only by an older instance of its writer's own site, its coordinates used again after going back; the ledger's names spoke only of an instance of the other site | C: an accepted loss; the ledger names it |
| 104,362 | a site put back in place deregisters its peer, prunes past the peer's cursor and registers it again: at the cursor it holds no row, so nothing shows that it went back, and two histories join in silence (I-10) | D: the rule; open |
| 104,187 and 104,585 | the convergence point decided from the peer rows of an instance that has adopted nothing | E: the fuzzer; corrected |
| 104,295 and 104,311 | the convergence point left a site without a current instance | F: the fuzzer; corrected |
| 104,509 | the convergence point left a site stopped as a jumped clock with its clock at the true time | G: the fuzzer; corrected |

*The rulings.*

- A (I-10) and B (decision 102): the model is wrong on both, and is to be corrected, with a point of K-4 met on the way: on a seed
  it writes the exporter's peer row before the adoption, not in it. 104,069, 104,149 and 104,192 stay found until then.
- C: an accepted loss, that of decision 100 (3) with a holder of the writer's own site. The ledger counts it apart, only where the
  writer shows its GoneBack alert; without that alert it stays a finding.
- D: to be closed by a change of the rule, in a decision of its own: a site keeps the identifier of the last change it pruned from
  its own stream. 104,362 stays found until then, and has no name in the ledger or in the comparison of the sites.
  (Both sides have the rule since decision 122's part A.)
- E, F and G: accepted as corrected. F and G add operator steps to the convergence point.
- T-5, met in G: a site that accepted its time on a slow clock stops when the clock is corrected, and stays stopped until a reboot.
  Recorded as a question; nothing changes.

*The ledger's name for C.* A change its writer committed before it was put back, above the state it was put back to, is counted as
`Ledger written before going back, held by an older instance of the writer's own site, reported by GoneBack` where the only holders
that answer are older instances of the writer's own site, the instance judged has received the stream at or past the change's
sequence, and the writer shows GoneBack. In 104,136 and in its fixed history the writer is by then stopped, replaced by a restore
of its own backup: the alert is read there, as for decision 100 (3), and the site's newest instance shows none. A ledger test holds
the name: with the alert hidden, or with the newest instances shown to have received nothing, the change is a finding.

*Histories for A, B and D.* They find something today, so they are not in the fixed set, and the tree has no place for saved
histories outside it. Their steps:

- A (13 steps, the peers unregistered, B the lower site): one second passes; A is backed up and restored as A#2 beside A#1; A#2 pulls
  B#1 and completes; B#1 pulls A#2; B is backed up and restored as B#2 beside B#1; B#2 pulls A#2 and completes; A#2 pulls B#2; B#1
  pulls A#2; A#1 pulls B#1. In the last pull the model takes A#2's three changes and the product none.
- B (18 steps): the first 16 steps of `c142-retired-instance-pruned-its-own-stream`; then A deregisters B
  and registers it again. The PrunedHistory alert then shows in the product only.
- D (14 steps, A the lower site): one second passes; A creates a project; settle; A is backed up, writes a page, settles and is put
  back; A deregisters B and creates a label; 91 days pass; A prunes its change log and registers B again; settle; converge. B holds
  the page, A does not, and no alert says so.

*The convergence point, corrected.* Each step is one an operator has, and the last three are counted:

- It registers no peer at an instance that has adopted nothing. Such an instance refuses every write, and what it shows of its peers
  is not compared (I-9, E11).
- Where the newest-numbered instance of a site is fenced as retired and a running one that holds the site's current incarnation has
  gone back, the one that has gone back is replaced by a seed (I-10; 104,311).
- A site with no current instance that was only ever seeded has no restore to repeat, and is seeded again (I-6, after the ruling on
  103,091; 104,295).
- A site stopped as a jumped clock whose wall clock is not ahead of the true time is rebooted, its operating system reporting the
  clock synchronised. T-5 lets it write again "once a time is accepted after a reboot" (104,509).

*Fixed histories.* Five are new, 170 in all: `s104136-written-before-going-back-held-at-the-writers-site` (22 steps),
`s104187-registers-nothing-at-an-unadopted-site` (9),
`s104311-current-gone-back-behind-a-retired-newest` (20), `s104295-only-ever-seeded-and-no-current-instance` (13) and
`s104509-the-true-time-a-jumped-clock` (11). Each found what its seed found before the correction, and is clean after it. The
three counts and the ledger's new name have a floor of 1. In the 66 earlier fixed histories that put an instance back, seed a site
or set a clock none of the three steps is taken, and all 66 are clean.

*Runs.* The whole of `FixedSeedTests` passes, 358 tests in 571 s, over the budget of 300 s as before; `InstrumentTests`, `LedgerTests`
and `PlantTests` pass, 131. 104,136 is clean and compared to the end. The seeded faults were not run for this change.

## Seeds 106,001 to 106,600: four with findings, traced

The hosted survey drew the first range whose steps carry the fields of P1A-1 (see "Phase 1A: the fields of P1A-1"), over the tree of
P1A-1 as merged: 596 clean, 597 compared to the end. Its seeded faults were all found, and each of the twelve baselines ran 192 histories, in
439 s to 864 s. The four are three faults of the model, recorded then in `KnownFindingTests` and since corrected ("The model follows the range
106,001", below), and one of the fuzzer's own, corrected here. None needs the new fields, none is a point of decisions 126 to 134, and the product keeps the rules in all four.

| Seed | What was found | Side | Steps |
|---|---|---|---|
| 106,221 | the convergence point never asks the instance that a restore knows as its peer's current one, so the restore waits for ever | the fuzzer; corrected | 19 |
| 106,242 | the rule version of a request from an older instance of the peer is kept | the model (K-1, X-3, P-9) | 6 |
| 106,393 | a creation replayed onto its own row is recorded as superseded | the model (D-7) | 9 |
| 106,516 | a change released from the buffer is a no-op because of a purge that is released after it | the model (D-5, X-2) | 9 |

*106,221.* B#2's incarnation is B's current one. B#2 is put back, writes another change where A holds the lost one, and does not know
that it has gone back. B#3, restored from it, opens degraded while A is stopped, and has gone back by A's next pull; A learns nothing of
it. A writes a change that the older B#1 alone receives, and is restored from before it. The restore knows B#2's incarnation as B's
current one and may not open before that has reported to it, "whatever its mark says" (I-6, I-10). Both sides leave it in replay, and
rightly. An operator would point it at B#2. The convergence point asked B#3, the newest, and B#1, which holds what the mark needs, and
never B#2; and since B#2 still answered, it did not restore A again either. The invariant is right to ask that a restore ends, given a convergence
point that does what an operator can.

*The correction.* Where a rejoining restore would be replayed from an instance it knows as an older one, and the peer's newest does not answer,
the instance that answers and writes under the incarnation the restore knows as current is pulled first (`CurrentBehindANewer`). It is
counted as `Convergence I-10: a replay pulled the peer's current instance, behind a newest that answers nobody, before an older one`,
with a floor of 1. Here B#2 is shown that it has gone back, A is restored again, degraded, and B is replaced by a seed: the steps the
point has for that already. The reduced history is in the fixed set, 176 in all then, as
`s106221-the-current-instance-behind-a-newest-gone-back`. It and the whole seed are clean and compared to the end, with every comparison.

*106,242.* B is backed up; A is restored beside itself; the older A#1 pulls from B, which fences it and tells it of A#2. B is put back to
the backup, so it knows A#1 as current again. A#1 pulls once more, and its request names A#2's incarnation. K-1 keeps "the last report made
by the incarnation it knows as that peer's current one, once it has merged what the request says of incarnations", and X-3 holds the rule
version of a request to the same. The product decides after the merge and keeps nothing. The model writes the version a first time by what
it knew before the merge, which is right only for a request refused for its version (P-9), and never takes it back. It is seen only where the
site holds no version of the peer, or another one.

*106,393.* B cannot read one change of A's and buffers it. A then creates a row and writes it again, and is seeded from B. The seed
holds the row, and A pulls the stream again from before the buffered change, the creation in it. D-7: "The row is present with the same
origin coordinates: skipped. Only the coordinates are compared." The product records it as replayed. The model compares coordinates only
for the kinds whose view shows an origin; for the others it asks whether a register still holds the creation's HLC, and where later
writes took them all it says superseded. The seed shows it for a credential, whose registers were all taken by a creation at the other site.
One site and nine steps show it for a credential, a profile's access restriction, a setting and a project's model policy, and the
recorded history (19 steps) holds all four. Only the record of the change differs, no row. Decision 130 does not cause it and will make it more
common: a credential's creation will write fewer registers, so fewer later writes take them all.

*106,516.* A cannot read `PageRevision.AddRevision`, and its peer implements a higher removal version for a page. A buffers a page's
revision and then the page's purge, and both are released when its build is changed. D-5 has a buffer judged "by site, then incarnation, then
sequence", so the revision comes first, and X-2 makes a change a no-op when what it names "is in the purge set", which it is not yet. The
product applies the revision, then the purge, which removes its row and records the removal. The model takes every purge that is ready into
the purge set before it judges anything, so the revision is a no-op and no removal is recorded. The rows end the same; the disposition and
the record of removals do not.

*How they were recorded.* Until the model followed, each had an entry of `KnownFindingTests` that took its finding only where the model's lines, the one value read as the rule
has it, are the product's lines: the disposition of a creation of those four kinds; the version of a peer of which nothing else is held;
the disposition of a revision, and the one removal of its row.

*What the seeds mean.* `GeneratorBoundaryTests` now holds the histories of 106,001 to 106,600 by their hash, as it does the range before.

*Runs.* The project's 542 tests pass, 370 of them `FixedSeedTests`, in 859 s. `FixedSeedTests` alone took 350 s, beside another
engineer's run for a part of it. The correction acts in one fixed history, the new one. The seeded faults were not run again, and of the
range only 106,221 was run with the correction.

## The model follows the range 106,001

The modeller agreed with the three readings and corrected the model. The three histories are clean with every comparison and are in the
fixed set under the names they had, each with the facts of its situation: the four creations recorded as replayed; the rule version kept
from A#1's first request and none kept from its second; the revision applied and then removed by the purge released after it. Of the other
two entries of `KnownFindingTests`, 105,422 and `d134-blank-media-type` are found as recorded still.

**What leaves the buffer at one handshake.** The model used to release what waited for skew ahead of everything else in the buffer. It now
takes it in the one order of D-5, by site, incarnation and sequence, as the product does. No seed showed this, so histories made by hand
asked it. A receiver has one peer, so two streams meet in its buffer only where one is its own older incarnation's: A writes a revision,
is restored from before it, and has it back from B, which purges the page.

| Released at one handshake | Order | Product and model |
|---|---|---|
| a revision that waits as unknown, the purge of its page that waits for skew | the revision first (two streams; one stream) | agree: applied, then purged |
| the same | the purge first (two streams) | agree: the revision is a no-op |
| a revision that waits for skew, the purge that waits as unknown (for its type, and for its removal version) | the revision first | agree: applied, then purged |
| the same | the purge first | agree: the revision is a no-op |
| a publication that waits as unknown or for skew, the later purge of its page that waits for skew or a removal version | the publication first (one stream) | agree: applied, and its rows' removal recorded |
| a revision that waits for a page and a revision still in the buffer, and the later purge of that page | see below | differ in one of the two orders, by the product's fault |

Two of them, one in each order, are in the fixed set (`d5-released-at-one-handshake-…`), chosen so that a side that took skew first would
be found. With the model as it was before, eight of these histories were run again and seven gave a finding, all of them the model's.

**One difference is left, and is the product's.** A page is created at B and A adds a revision to it. A is restored from before both and
cannot read `Page.Create`, so the creation waits as unknown, and A's old revision, which is of the lower site and comes first, waits for the
page. The purge of the page waits too, for skew or for its removal version. One handshake releases all of them:

```
[product-model] step 16: outcome differs at released
product only: ... Disposition=ChangeDisposition{... Kind=NoOpPurged ...}, Type=PageRevision.AddRevision
model only:   ... Disposition=ChangeDisposition{... Kind=Applied ...}, Type=PageRevision.AddRevision
```

The product went through the buffer in order, found that the revision still waited, applied the creation and the purge, and judged the
revision in its next pass, when the page is in the purge set: all in one transaction. The model takes the revision as soon as the page's own
rows exist, which puts it before the purge. This was first read as the model's fault, by the sentence of D-5 that judges what waits "at the
end of that transaction". That reading is superseded by decision 139: a purge released from the buffer bounds the judging, as one bounds a
batch, since X-4 gives each purge a transaction of its own. So the transaction whose end the revision waits for is the one before the purge.
The revision is applied there, and the purge then removes it, as the model has it. The rows end the same; the disposition differs, and one
row's removal is not recorded by the product. With the purge's site the lower one the two agree. The history was in `KnownFindingTests` as
`d5-a-change-waiting-beside-a-purge-released-with-what-it-waits-for`. The product has since followed decision 139, both sides now give what the
model gave, and the history is in the fixed set.

The same page, revision and purge show the rule's own argument where the purge does not wait: A can read the creation again, and one exchange
releases it and the revision and brings the purge in its batch. Both sides apply the revision and then remove it. That history is in the fixed set as
`d139-a-purge-in-the-batch-behind-what-the-handshake-released`. All three in one batch cannot be had from a peer: a site that holds the
purge sends what it removed as stubs.

*What the generator gives.* Next to nothing of this. In seeds 106,001 to 106,020, 28 transactions released something from a buffer; none
released a change that waited for skew beside one that waited as unknown, and one released a change that waited for a dependency beside a
purge. Six seeds with the weight on content, purges, clocks, builds, restores and exchanges gave 16 such transactions, the first shape in
none and the second in one. The difference that is left needs three things in one history: a site restored behind a change of its own that names
what its peer created, a build that cannot read what that change waits for, and a purge that waits as well. A build that is changed lasts for
a few steps at most, and none of the kinds it is drawn to miss is the creation of a page. It would take a shape of its own, a few steps like the
histories above with the two reasons, the two orders and the kind of the change drawn; it was not added, since it would have found the known
difference until the product followed decision 139. It has followed, and the shape is still not drawn.

**The fuzzer's own: a forgery at an instance that has adopted nothing.** The sixth of those seeds, 107,006, stopped where one world skipped a
`ForgeStep` that reuses coordinates. The guard of that step asks whether the receiver has received the stream through the original, by its
cursors; the receiver had stopped at pruned history, where E11 says that nothing but its restore step and its alert is defined, and
the two sides show different cursors there. The step is now skipped, in both worlds, for an instance that has adopted no incarnation or is at pruned
history. 107,006 is clean and compared to the end with it, and was found with the model as it was before too.

**Seeds 106,601 to 107,200, a first reading.** The hosted survey ran them over the tree of the trace, without the model's corrections: 597
clean, 598 compared to the end, three with findings. Run again with both corrections:

| Seed | Now | First reading |
|---|---|---|
| 106,661 | clean, compared to the end | the forgery above, at an instance that has gone back and adopted nothing |
| 106,817 | found as before, at step 181 | the convergence point. A#3 is in maintenance when the clocks are looked at, which hides that it takes the true time for a jumped clock, so its machine is not rebooted. Once open it refuses every write for the jump (T-5), the acceptance of the skew among them (T-6), and the five changes that B#4 wrote two hours ahead stay deferred, rightly (T-4). The site rows differ for that reason alone |
| 107,156 | found as before, at steps 110, 196 and 225 | the invariant. A#4 and B#2 are both replaying and wait on each other (decision 57's limit), so nobody answers and no buffer is judged. A#4, the newest, is excused for the purge it holds as unknown; A#3, an older instance left replaying beside it, holds the same purge for the same reason and is not |

Neither of the last two is one of the four of the range before. Both have been corrected since ("Seeds 106,817 and 107,156", below).

*Runs.* The project's 550 tests pass, 380 of them `FixedSeedTests`, in 1,422 s beside another engineer's runs. Seeds 106,001 to 106,020 were run with
the default weights on the model's tree, before the guard of the forgery was changed: 20 clean, all compared to the end, in 1,343 s with traces
written. The seeded faults were not run.

## Seeds 106,817 and 107,156: the convergence point and the invariant, corrected

Both were the fuzzer's own (the table above). Each has a history of its own in the fixed set, made by hand from what the trace showed, which
gave the seed's findings on both sides before the correction and is clean after it; so is each seed, with every comparison.

*106,817, the convergence point* (`s106817-a-jumped-clock-behind-maintenance`, 9 steps). A is restored on a machine 100 seconds slow and left
before its replay; its clock is put right, which its guard takes for a jump (T-5); B writes two hours ahead. The clocks are looked at
once, near the start, where a machine is rebooted if its site refuses writes for the jump at the true time (seed 104,509). A site in
maintenance shows that as its reason instead. The look is now taken again in each of the last rounds, before the skew is accepted, and
counted apart: `Convergence T-5: a machine rebooted whose site, open since its restore, calls the true time a jumped clock`, floor 1.

What it lets through that it did not: a site that has opened, refuses its writes with `ClockJumped`, and has its wall clock at or behind the
true time is given the reboot that T-5 names as the remedy. The condition is the one of 104,509, unchanged; only when it is asked is new. An
instance still in maintenance is left, a clock ahead of the true time is put right and not rebooted, and no refusal for another reason is
touched. What can be hidden: a side that refuses writes for a jump only after a restore opens, and wrongly, would now be rebooted out of it on
both sides alike. The counter shows how often it is done, and a side that alone refuses is still found by the comparison of the two.

*107,156, the invariant* (`s107156-an-older-restore-left-replaying`, 12 steps). Decision 57's limit: two restores wait on each other, nobody
answers, and no buffer is judged. The excuse for what is held as unknown at rest covered the newest instance of a site only. It now covers an
older one too (`OlderReplayingUnanswered`), counted as `Excluded: an unknown operation held at rest by an older instance left replaying under
decision 57's limit`, ceiling 1. All of these must hold: the instance is itself in maintenance and replaying, and no isolated restore; its
peer's newest instance is the same; and no instance of the peer answers, however old. The last is stricter than for the newest, which passes over a holder
known as an older one: any exchange judges a buffer, a handshake too (T-4).

What it lets through that it did not: a change held as unknown at such an instance and nothing else. What it holds for skew is reported,
and so is a restore that is left. What can be hidden: a side that fails to release such a change when an exchange does come would not be seen at
this instance while the limit lasts; it is seen at any instance that is answered. `PlantTests` shows that it refuses the same buffer at an
instance shown open, at one shown not replaying, at one whose peer's newest answers, at one whose peer's older instance answers, and for skew.

One shape near it is reported still, on purpose: an older instance that is open, never replaced, beside a newer one, with a purge it could not read when
its peer was restored and stopped answering. The reducer met it on the way from 107,156.

*Runs.* Seeds 106,661, 106,817 and 107,156 are clean and compared to the end with every comparison; the first takes neither correction, the
second the reboot once, the third the excuse at each of its three convergence points. In the fixed set each correction acts in its own history alone, and the
ceiling of the excuse of decision 57 itself is 4, from 2, since the history of 107,156 is that limit at both newest instances. The eight
tests of `PlantTests` for the two take under a minute.

## Two judgings of the buffer that differed

Two histories made by hand differed at one judging of the buffer, and in both the product was at fault. Since it keeps decisions 138 and 139 they
agree in full, and both are in the fixed set.

| History | Rule | The product then | The model, and now both |
|---|---|---|---|
| `d5-a-change-waiting-beside-a-purge-released-with-what-it-waits-for` | X-4 and decision 139: a purge released from the buffer bounds the judging | the revision a no-op, after the purge | applied, then removed by the purge |
| `d138-a-change-held-for-skew-tried-again-in-the-same-handshake` | decision 138: "Each change has one turn" | the first change applied | held for skew until the next exchange |

The first is told under "The model follows the range 106,001".

*The second.* A writes a label and is restored from before it; its old change and one of B's come back to it, both too far ahead. At the
next handshake A's change, of the lower site and so first, is 100 seconds ahead of A's wall clock, and B's is 50. The bound is 60. A's
change is held at its turn; B's passes and moves A's last HLC to 50 seconds ahead, from where 100 is within the bound (T-4). Decision 138: "A
change that the skew check holds at its turn has had its turn", and stays held "though the clock has moved meanwhile". The product went over
the whole buffer again while anything left it, so it applied A's change in the same handshake.

*Runs.* The project's 566 tests pass, 386 of them `FixedSeedTests`, in 1,121 s, with the model as it was before any change for decisions 138 and
139. Seeds 106,661, 106,817 and 107,156 are clean with it and compared to the end, with every comparison. The seeded faults were not run.

## The model ahead of the product, and the product caught up

For a time the reference model had built decisions 126 to 141 and the product none of them. What differed for it was allowed for in one file,
`ModelAhead.cs`, so that the search could go on. The product now keeps those decisions, and the file and its tests are deleted, with the guard of
`WorldRun`, the comparisons of `Oracle.cs` that read the model's side as the product showed it, the entry of `KnownDisagreements.All`, the count
of steps not performed and the floors. Nothing of it is left: product and model are compared in full.

**What the comparison shows with each allowance out.**

| Decision | What was allowed for | With it out |
|---|---|---|
| 130 | the default a creation stamped in a register it was not given, and the same default where it beat a value given before it at the other site | one difference, which is the model's and not the product's: the flag of a local principal (below). For directory principals, credentials and policies, none |
| 130 | the step of a creation of a credential or a policy that gives nothing, left out of both worlds | performed again; both log nothing and make no row |
| 139 | an override's answer that said nothing where the model said 0 | none |
| 139 | a change that left the buffer beside a released purge said to have moved the clock | none |
| 129 | the chunks of a generation, which the product's adapter did not show | shown, and the same field by field |
| 140 (2) | at a site asked by a caller whose minimum is above its version: the corroboration, the watermarks and how long a change is held back | none |

*The model's fault: the flag of a local principal.* It shows at step 1 of every history, in the Administrator's row and then in every
local principal's: the product has `IsDisabled` false under the creation's HLC, the model has the register unwritten. Decision 130 is of "the creation
of a row that another site can also create", and names of a principal "A directory principal: `IsDisabled`"; "The payload of the others does not
change." A local principal's identifier is random and one site creates it, so its creation gives the flag, as the product has it. The model leaves
it out for every principal (`CreatePrincipal`, and the Administrator and the principal for jobs in `Initialise`). The allowance hid it: it took a
default stamped by the product, whatever the kind of principal. Nothing is allowed for it here, so **until the model gives the flag to a local
principal, every history differs at its first step**, the suite fails, and the faults script stops at its baseline. The runs below were
made in a scratch copy in which the model gives it at those three places and nothing else differs from this tree.

*The held form of a forged second write, compared again.* It was left out because the product's adapter gave such a change a payload of no
kind. The adapter now gives it the payload of its kind, so the reason is gone, and so is what was left out. What it hid is two
findings, each a history in `KnownFindingTests` until the product followed decision 144, and in the fixed set since; neither was excused in any other run:

- *The product: a second write of a message keeps its text after an expunge* (`x7-a-second-write-of-a-message-whose-source-is-expunged`, 8 steps). A message
  draws on a page; a second write of it reaches B, which rejects it (R-5) and keeps it in its log; B expunges the page. The model has the
  rejected change redacted, the product has it whole, with its text. X-7: "The payload of its change is replaced by the redacted form ... so that a site
  sent the change stores the redacted message"; X-5, of quoted text: "the payload of a change that carries such a citation loses that quoted text
  too". The product looks at creations alone (`PurgeForms.IsMessage`). It is read as the product's fault. "Its change" in X-7 could be read as the
  creation alone, so it wanted a ruling: decision 144 (1) is that the model is right, and the product now does the same. No site that keeps the rules writes such a change.
- *The product's adapter: no second write of a redacted message* (`r5-a-second-write-of-a-redacted-message`, 8 steps). The contract defines `SecondWrite`
  for every creation of a row of user history. The adapter looks for a text to alter and throws for a message created redacted, which has none;
  the model gives such a message the other role. With an adapter that does the same, which was tried in a scratch copy, what is
  left was the difference above. A drawn seed that forged one was reported for it (seed 1213 had it). The adapter now writes the other role.

**New in the fixed set**, eight, each compared in full and with nothing excused: the two of the section above, and six made by hand.

| History | What it holds |
|---|---|
| `d130-registers-a-creation-left-out` | a directory principal, a credential and a policy created without some registers, which show as unwritten at both sites and take a later value |
| `d130-one-credential-made-at-two-sites` | a credential and a policy created at both sites unseen: a value given at one is not beaten by the later creation that did not give it |
| `d130-a-creation-that-gives-nothing` | a write of a credential or a policy that gives nothing, before the row is there and after: nothing logged |
| `d129-a-seed-with-a-chunk-set-at-fault` | a seed whose chunks of one generation are another text than its row's hash: the seed opens, that set is absent and named, and another is held |
| `d131-changes-that-contradict-themselves` | a publication and a set with a scope that names nothing, and with another identifier: rejected as faults, and so is a set whose generation the site cannot read, which would otherwise wait |
| `d140-a-request-below-its-callers-minimum` | a site asked by a caller whose minimum is above its version answers it as any other, and takes the time from it |

What the fuzzer learnt for them, none of it a word of the generator's, so every seed draws what it drew: the forgeries `Scope` and
`Identifier` of `ForgeStep`; `ForgeSeedStep`, which puts other texts in place of the chunks a seed carries; that such a seed holds for the ledger what the one it was made
from held; and the number of chunk sets at fault in a restore's outcome, read by the facts (the comparison read it already).

**Nine seeded faults** for the three decisions, by the script's own mechanism:

| Fault | Rule | Found by |
|---|---|---|
| `G19-G8-a-seeds-chunk-set-at-fault-stored` | G-8 | `d129-a-seed-with-a-chunk-set-at-fault`, step 18 |
| `G20-G8-a-seeds-chunk-set-at-fault-not-named` | G-8 | the same, step 18 |
| `R4-R2-a-credentials-creation-stamps-a-register-it-was-not-given` | R-2 | `p10-one-name-at-two-sites`, step 6 |
| `R5-R2-a-policys-creation-stamps-a-register-it-was-not-given` | R-2 | core seed 135, step 21 |
| `R6-R2-a-directory-principals-creation-stamps-the-flag` | R-2 | core seed 31, step 5 |
| `R7-R2-a-credential-given-nothing-is-created` | R-2 | `d130-a-creation-that-gives-nothing`, step 3 |
| `D14-D7-a-publication-under-another-identifier-accepted` | D-7 | `d131-changes-that-contradict-themselves`, step 16 |
| `D15-D7-a-set-with-another-scope-accepted` | D-7 | the same, step 17 |
| `D16-D7-a-contradiction-judged-after-the-wait` | D-7 | the same, step 23 |

*Fifteen patches made again.* The product's code had moved under fifteen patches, fourteen of them listed, and they no longer applied:
`D-waiting`, `D5-D5`, `G5-G6`, `G18`, `I9-I7`, `I21-I3` (kept, not listed), `K4-K4`, `K13-K4`, `L3-D1`, `N3-N2`, `T3-T4`, `T4-T5`, `T5-T5`, `T6-T5` and
`X10-X3`. Each breaks what its line in `faults.txt` says, as before. `K4-K4` no longer touches the refusal for a rule version, which now ends that
alert by the rule. A sixteenth, `D12-D10`, still applied and was found no more: it remembered within one transaction that a stub's row was made there,
and the product now gives each released purge a transaction of its own (X-4, decision 139). It now records the removal of any stub's row
by a purge as no purge's.
A patch that applies and builds is so no proof that its fault is still one: the whole list is still to be run once on this tree.

*Runs with the scratch copy, on SQLite.* The whole fuzzing project: 613 passed in 1,166 s. Twenty-nine faults: the nine above, the fourteen listed ones made again, and
six more of receiving, the buffer and the override (`T-receiver`, `D4-D9`, `D12-D10`, `T8-T3`, `OF4-T4`, `OF6-D9`). The baseline found nothing (221
histories, 870 s). Twenty-seven were found at once by what their lines name. `T3-T4` and `D12-D10` were not: the first remake of `T3-T4` broke a condition that no
history meets, and `D12-D10` is told above. Both were corrected and run again (baseline 902 s), and
found: `T3-T4` by `m59`, step 105, `D12-D10` by core seed 110. The other 109 listed faults were not run on this tree. Seeds 107,315 to 107,330 under the long weights: 16
clean and compared to the end, in 820 s. Seeds 108,401 to 108,412, drawn for the first time: 12 clean and compared to the end, in 532 s.

*Eighteen seeds of the survey of 107,801 to 108,400.* That survey ran against a product that did not yet keep these decisions, and
eighteen of its 600 seeds were not clean. Run again here under the same weights, in 865 s:

- Clean and compared to the end, fifteen: 107,831, 107,845, 107,995, 107,998, 108,072, 108,088, 108,128, 108,197, 108,251, 108,262, 108,287, 108,313, 108,315,
  108,337 and 108,380.
- 108,057, step 134: the then known finding `n3-a-creation-before-the-one-a-seed-carried`, the model's fault, since mended (decision 143 (8)).
- 108,080, step 205, at A#4, and 108,324, step 85, at B#2, one shape: the product shows the alert `DeregisteredByPeer` and the model does not. An
  instance restored beside another, opened isolated and refused as deregistered, is registered again and enabled at a convergence point; the
  peer answers, and the enabling is refused at pruned history (I-7). K-4: "An enabling that is answered ends the alert and leaves the fence", also "where it is
  refused at pruned history". The product keeps the alert. It is the product's fault, and known work: decision 142 (1), which it has yet to
  build. Nothing was allowed for it then. Built since ("Decisions 142 to 144: what was allowed for, and what ended it").

*Runs while the model was ahead, on SQLite.* The whole fuzzing project: 611 passed in 1,204 s. Twelve of the seeded faults, chosen for what the
allowances touched, each found. The baseline before them took 1,683 s of its budget of 1,800 s on a developer's machine; the machine was why (below).

*The model's mend of waiting sets and of the second write.* The model now judges a set that waits for its generation at its turn in an exchange,
after the last round of the part the turn came in, and at an event of its own source, as D-4 and D-5 say, and no longer whenever anything changed
that a judging would read. Nothing in the project differed for it and no allowance came or went: the product judged such a set so already, and
the fixed set had met no other case. Six histories now hold it, and both sides agree in each: a source superseded by a batch
(`d5-a-waiting-set-whose-source-is-superseded`, the one of the six that the model before the mend fails, at step 17), a space retired, a later
revision released after the set in one judging, the set between two released purges and before the purge of its own page (`x4-...`), and
a generation the site derives again (`d4-...`). `Forgery.SecondWrite` now throws where a change has no text to alter. The guard already
forges it from nothing but creations of user history, and `r5-a-second-write-of-each-kind-of-history` asks it of each: a page's revision,
a document's first and later version, a message, an audit event, and a revision's stub, which is delivered as it is (`NoOpStub`).
(A redacted message stood there too, and has a history of its own now, `r5-a-second-write-of-a-redacted-message`.)

*The baseline's time.* The fixed set one history after another, as the faults script runs it, each alone on a quiet machine: the fuzzer and model of
`0faf5c5`, before decisions 126 to 141, 204 histories in 801 s; the model before the mend 205 in 801 s; the mended model 205 in 817 s; with the
seven new histories 212 in 822 s, in the script itself. So neither the model nor the comparison was the cause of the 1,683 s, which leaves the
load on the machine that day. The slowest hosted baseline so far took 1,039 s for 190 histories; in proportion this set takes such a runner about
1,160 s. `-Budget` 1,800 s and `-Limit` 2,100 s stand.

*Runs with the mend.* The whole fuzzing project: 625 passed in 1,057 s. Seeded faults, chosen for what the mend touches (waiting changes, sets
and their generations, redaction, what a release records): `D-waiting`, `G6-G6`, `G7-G5`, `D4-D9`, `D5-D5`, `D12-D10`, `D13-D10`, `T8-T3` and `G18`, every
one found by the comparison its line names, in 35 s to 462 s. Long histories: the 16 seeds 107,315 to 107,330, clean and
compared to the end. The other faults were not run.

*Not met by any history yet*, since the generator draws none of the new words: the forgeries of decisions 135 and 136, texts R-9
refuses, an override that stops part-way (139), rounds (141), and the refusals of an enabling and of a
completion after a stop of decision 140 (7). Decisions 129 and 131 are met by the two histories above alone.

## Seeds 107,201 to 107,800: three with findings, traced

The hosted survey found 597 clean. In all three seeds product and model do what the rules require, and the fuzzer was wrong: in its convergence
point, in an excuse and in the ledger. They are three causes, though two show the same finding. Each has a history made by hand in the fixed set,
which gave the seed's finding on both sides before the correction.

*107,463, the convergence point* (`s107463-a-seed-beside-its-exporter-gone-back`, 14 steps). A is seeded from B#2 with the link to it down.
The older B#1 answers the seed's call, so by I-6 ("whoever answers is a holder in reach") the seed takes its mark from it, which asks for a change of A's
former stream that B#1 alone received. By I-10 it may not ask an older instance for that until the peer's current incarnation has
reported. B#2 is put back to before the seed, and stops for good at the first exchange. So the seed waits, as it must, for a report nobody can
give. I-10 names what ends it: "the restore or seed that replaces" the instance gone back. The convergence point knew only the seed, which
the waiting site cannot give. It now restores B#2 from the backup it was put back to, rejoining and opening degraded, and the
seed replays from that and opens. (B#3 then asks A for rows a seed does not carry, reports pruned history, and is seeded from A, as the
convergence point did before: I-7.) Counted as `Convergence I-10: a site gone back restored from the backup it was put back to, beside a seed that
waits for it`, floor 1.

What it lets through that it did not: a seed that cannot leave its replay only because its exporter has gone back is no longer a
finding, once the exporter is replaced and the seed then opens. Nothing is excused: a seed that still does not open is found. A seed
beside an instance gone back without such a backup is left as before, and found.

*107,497, an excuse* (`s107497-an-isolated-restore-behind-a-retired-newest`, 17 steps). B#2, an isolated restore, is enabled and takes a fresh
incarnation, which retires the newest instance B#3; it is then put back to before that and stands isolated again. A is
restored from a backup that lacks its last change. I-6: "A restore that rejoins does not open before the peer's current incarnation has reported to
it", and "while only an instance answers that the site knows to be an older one of its peer, the peer is out of reach, and the restore
opens degraded or waits". No instance writes under that incarnation now, and A was not allowed to open degraded, so it waits; B#2's
enabling waits for A, which answers nobody. That is finding 63's limit, excused where the isolated restore is the peer's
newest instance. Here it stands behind a retired one. A second excuse covers it, `Excluded F63: a restore left replaying beside its peer's
isolated restore behind a retired newest instance`, ceiling 1. All of these must hold: the instance is the newest of its site,
made by a restore that rejoins, and replaying; the peer's newest is retired; an instance of the peer is isolated, left so by
the convergence point's own enabling with no refusal; and every instance of the peer that answers is one the restore knows as older.
Ruling F-8 does not cover it, since B#3 holds what the mark asks for; F-8 is unchanged. The way out is the limit's: with A restored again,
opening degraded, the history is clean.

What it lets through that it did not: such a restore left replaying. What can be hidden: a side that keeps it there for another reason while all of
that holds, on both sides alike.

*107,598, the ledger* (`s107598-each-site-to-be-seeded-from-the-other`, 26 steps). The state recorded with seed 103,109, "two sites that can each
only be seeded from the other". A's restore holds a page of a former stream whose project is lost, so it stays in replay (D-10: it "does not open: it is
reported as any other site is, and is seeded"). B is seeded from it. A seed starts at what its exporter has applied, so B#3 lacks the page and what
follows it in the stream; it can have them only from A, whose one instance answers nobody. It opens, which is right (I-6). The older B#1
holds the page and answers, but never to an instance of its own site. B#3 then writes a label and is restored beside itself from a
backup of before it, so B#4 lacks the label in the same way. The ledger took B#1 and B#3 for holders in reach. For 103,109 it was told of the case where
the other site's instances answer and turn the instance away; here none answers. Such a change is now left out, as `Excluded ledger: a change held at
its own site by an instance that answers, where the peer has no open instance and its newest is kept in replay by lost history`, ceiling 3,
where all of this holds: only instances of the judged instance's own site answer with the change; no instance of the other site is
open; and the other site's newest is replaying and has in its buffer, at or below the mark of its stream, a change that waits for a missing
dependency. Whether the other site's newest holds the change does not matter: the seed itself shows both, at its two convergence points.

It is no loss. The history goes on with D-10's remedy, a seed of A from B#4: the page and the label reach both sites, and a day later both hold
the page in the buffer and report the lost project.

What it lets through that it did not: a change that an open instance lacks while the only site that could pass it on is in that
state. What can be hidden: a loss that shows only once that instance is replaced; the ledger judges it then. A replay kept for a wrong
reason is still found, by the invariant. `LedgerTests` shows that the change is owed where the other site's newest is shown open, not replaying,
or waiting for skew instead.

*Runs, on SQLite.* The three seeds, every comparison: clean and compared to the end; 107,598 now goes past step 185, where its findings ended it
before. The whole fuzzing project: 579 passed in 989 s. The seeded faults and the rest of the range were not run again after the corrections.

## Seeds 107,801 to 108,400: one with findings, traced

The hosted survey, made with the code before decisions 126 to 141, found 599 clean. Seed 108,057 still differs, at the same step 134, with
the model of those decisions, and what differs was none of what was then allowed for them. It shows two causes at that one convergence point.

*The model: a creation that comes after a seed* (`n3-a-creation-before-the-one-a-seed-carried`, 9 steps; a known finding until the model kept the HLC with the row, and in the fixed set since). A creates an embedding
space, and B receives it. A is restored from a backup of before that and creates the same space again, under a new incarnation and with a higher
HLC. B is seeded from A before A has its former stream back, and the first creation then reaches B from A.

| At B, once the first creation has come | Product | Model |
|---|---|---|
| the disposition of `EmbeddingSpace.Create` at siteA/#1#8 | `Applied` | `Superseded` |
| the coordinates the space records | siteA/#1#8, the first creation | siteA/#22#3, the second |

The model is at fault. N-2: "between two creations from one site, the one with the lowest HLC wins". N-3: "Both sites therefore record the same
coordinates, whichever creation each saw first". D-7 has a creation that changes only the coordinates recorded as applied. The model has the
creation's HLC only from its log, takes a row a seed delivered to have none, and counts it as the lowest (`Recomputation.LowerOrigin`). So its
own two sites end with different coordinates, which is found too. The product keeps the HLC in the row, and a seed carries it. The same history gives
the same difference for a label, a chunking configuration, a directory principal, a role assignment and a project's model policy, which are the
other callers of that function. For a space the model leaves the rest of the row to the winner as well, so the probe vectors would differ
where the two creations hold different ones (read from its code, not tried). C-127 is this case without the seed. Every line that differed was pinned in `KnownFindingTests`, and
nothing was excused in any other run. The model has since taken the HLC of a creation for a part of the row, and the history agrees.

*The fuzzer: its convergence point* (`s108057-a-replay-waiting-for-a-current-incarnation-stopped-behind-one-gone-back`, 18 steps; "a restore left
replaying" on both sides). A#3 is a restore from a backup so old that its incarnation ranks below that of A#2, which it replaced and stopped. It is
retired, and A's current incarnation is that of an instance that no longer runs. B#2 has gone back and is seeded from A#3, the instance of A that
answers. By I-10 the seed asks A#3, an older instance, for nothing of B's former streams "until the peer's current incarnation has reported to
it", and I-6 does not let it open before; so it waits for ever, rightly. The remedy was known: another restore of A (I-6), which is what the
convergence point does for seed 103,091. It did not do so here because A#1, older still, had gone back and runs, and a site with an instance gone back was left
to the step that seeds it from its peer. That peer is the one that waits. Now A is restored again there too. Counted as `Convergence I-10: a site
with no current instance restored again beside an older one gone back, for a replay that waits for it`, floor 1. All of this must hold:
every running instance of the site is retired or gone back, and one at least is retired; the current incarnation the retired ones know is a stopped
instance's; the peer's newest instance is replaying; no instance of the peer answers that is not retired; and the state is not ruling F-8's.

What it lets through that it did not: such a replay is no longer a finding, once the peer is restored again and the replay then opens. Nothing is
excused: a replay that still does not open is found (`PlantTests`). `Excluded I-10: a seed left replaying beside a peer gone back`, a count that
excuses nothing, now counts a seed only if it is still in maintenance when the convergence point ends, not each time it is met on the way. With the correction the seed shows the model's fault alone. It is not compared
after step 134, so what the later steps would show between product and model is not known.

*Runs, on SQLite.* The whole fuzzing project: 630 passed in 1,100 s. The seeded faults and the rest of the range were not run again after the
correction.

## Decisions 142 to 144: what was allowed for, and what ended it

For a time the model kept decisions 142 to 144 and the product none of their product work. Six allowances, in one file, let the search go on. The
product now keeps those decisions; `ModelAhead.cs` and `ModelAheadTests.cs` are deleted with every place that used them and their floors, and
product and model are compared in full. **No allowance is still needed**: with all six out, every fixed history and the 36 long seeds below are clean.

| Allowance | Clause | What ended it: the product now | Held by |
|---|---|---|---|
| `EnablingsCallNotSaid` | 143 (2) | says in `RestoreReport.PeerCall` of an enabling whether its peer was out of reach or refused it as not registered | `s107497-...`, `s101429-...`, `s100290-...` |
| `DeregisteredPastEnabling` | 142 (1) | ends the alert at each answered enabling that it records, one refused at pruned history included | `d142-the-alert-ended-by-an-enabling-refused-at-pruned-history` |
| `DeregisteredPastCompletion` | 142 (2) | ends it at each answered call of a completion | `d142-the-alert-ended-by-an-answered-completion` |
| `DeregisteredPastLoad` | 143 (1) | records the answer also where the load then adopts nothing | `d143-the-alert-ended-by-a-load-that-adopts-nothing` |
| `NotRegisteredPastCall` | 142 (8) | ends the alert of a refusal as not registered at a call that the peer's current incarnation answers | `m84`, core seed 50 |
| `RefusalPastTheStop` | 143 (4) | ends the alert of either refusal wherever an instance stops as gone back | `d143-the-alert-ended-by-the-stop-as-gone-back` |

**Second writes of a message, by what they were forged from.** A second write forged from a message that has no text left has none either, whatever a
product does at a purge, so it proves nothing of X-7. The counters now tell the kinds apart (`Oracle.CountSecondWrite`), and only the first three
rows count for X-5 and X-7. The table is of the 15 core seeds and the fixed histories:

| Counter | Counted | Floor |
|---|---|---|
| X-7 second write of a message forged from a whole copy | 4 | 4 |
| of those, redacted by an expunge (once an instance) | 3 | 3 |
| of those, their quoted text blanked by a purge (X-5) | 1 | 1 |
| R-5 second write of a message forged without its text | 1 | 1 |
| R-5 second write of other user history | 5 | 4 |

**New in the fixed set**, seven, each compared to its end:

| History | What it holds |
|---|---|
| `x7-a-second-write-of-a-message-whose-source-is-expunged` | from the known findings: the rejected second write loses its text at the expunge (decision 144 (1)) |
| `r5-a-second-write-of-a-redacted-message` | from the known findings: the second write of a redacted message has another role and stays redacted |
| `x7-two-sources-of-a-second-write-purged-in-turn` | retention purges the page the message cites, which blanks the quoted text of its second write and leaves the content; an expunge of the page it drew on then redacts it |
| `x7-a-second-write-that-arrives-after-the-expunge` | a second write forged whole that arrives once the source is expunged: rejected, and stored redacted |
| `d143-a-completion-whose-fresh-adoption-is-refused` | a completion that the peer answers and whose fresh adoption is refused for the clock: the restore replays, with the refusal (decision 143 (1)) |
| `k4-a-completion-stopped-at-pruned-history-registers-its-peer` | the peer its loaded rows lack is registered before the stop. Such an instance holds no incarnation, so its peers are not compared (E11): the fact of the history holds it |
| `k4-a-refusal-as-deregistered-after-one-as-not-registered` | what `m84` was built for (decision 82). An answered call now ends the alert in `m84` before its pull |

The ceiling of `Excluded ledger: a change held only at an instance that no exchange reaches at rest` goes from 18 to 20: the two changes that the restore of
`d143-a-completion-...` wrote as it first adopted, held only by it while it stays replaying.

**Known findings**, two at the time, neither excused in any other run.

- `d143-a-refused-fresh-adoption-of-a-restore-stopped-before-its-replay`, new, 11 steps, at step 10. A restore stopped before its replay is completed,
  the peer answers with a later incarnation of the site, and the fresh adoption is refused. Both sides answer `Replaying` with the refusal. The step the
  instance then shows (`Replication.RestoreStep`) is `Replaying` in the product and `Adopted` in the model, which puts back the step it had. Read as the
  model's fault: I-6 has "the completion answers that the restore replays, with the refusal", and the contract has `RestoreStep` of a load whose adoption was
  refused show "`Replaying`, as its report does, until an adoption succeeds". Neither sentence is of this case by name, so it wants a ruling. Nothing
  is allowed for it, so a drawn seed that meets it is reported; none of the 36 below did. Decision 145 has the model show `Replaying`, and the history is in the
  fixed set since ("Decision 145").
- `s105422-two-histories-joined-past-a-pruned-stream`: a limit of I-10 from before decision 122, on both sides alike, as before.

*Runs, on SQLite.* The whole fuzzing project: 633 passed in 1,096 s. The long seeds, under the long weights and with no allowance, 36 clean and compared to the end in 1,719 s:

- 107,801, 107,872, 108,010, 108,057, 108,080, 108,099, 108,324 and 108,365, the eight that were not clean in the survey of 107,801 to 108,400. Five of
  them had ended at the adapter's exception and had never been seen past it; nothing after it differs.
- 107,315 to 107,330, and 108,401 to 108,412.

**The seeded faults, read against this product.** Of the 138 that `faults.txt` lists, nine patches no longer apply to `src`. Each was made again under its own name,
and none has become impossible to plant.

| Fault | What moved |
|---|---|
| `I3-I6-...`, `I5-I7-...`, `I7-I6-...` | what a call was answered is one value with its failure, no longer a pair |
| `I4-I6-...` | whether the answer names a later incarnation is worked out earlier in the transaction |
| `I14-I6-...` | only the comment beside it |
| `I17-I10-...` | only the comment beside it |
| `I23-I10-...` | the stop goes through `GoneBackCheck.Stopped` |
| `K13-K4-...` | the end of the alert moved from two places of the puller into `GoneBackCheck.Stopped`, so the fault now covers every stop |
| `K4-K4-...` | the method that ends the alert is `EndAlertOfRefusal`, of both refusals |

New faults, each tried alone in a scratch copy against the history written for it:

| Fault | Rule | Found by |
|---|---|---|
| `K15-K4-a-stop-keeps-the-not-registered-alert` | K-4, decision 143 (4) | `d143-the-alert-ended-by-the-stop-as-gone-back`, step 9 |
| `K16-K4-an-enabling-stopped-at-pruned-history-keeps-the-alert` | K-4, decision 142 (1) | `d142-the-alert-ended-by-an-enabling-refused-at-pruned-history`, step 9 |
| `K17-K4-a-completion-drops-an-answered-call` | K-4, decision 142 (2) | `d142-the-alert-ended-by-an-answered-completion`, step 11 |
| `K18-K4-a-refused-adoption-drops-the-answered-call` | K-4, decision 143 (1) | `d143-the-alert-ended-by-a-load-that-adopts-nothing`, step 16 |
| `K19-K4-an-answered-call-keeps-the-not-registered-alert` | K-4, decision 142 (8) | `m84`, step 99 |
| `K20-K4-an-enabling-does-not-say-why-its-peer-gave-no-answer` | K-4, decision 143 (2) | `s107497-an-isolated-restore-behind-a-retired-newest`, step 17 |
| `K21-K4-a-completion-stopped-at-pruned-history-registers-no-peer` | K-4, I-7 | `k4-a-completion-stopped-at-pruned-history-registers-its-peer`, step 13 |
| `I30-I6-a-refused-fresh-adoption-lets-the-restore-open` | I-6, decision 143 (1) | `d143-a-completion-whose-fresh-adoption-is-refused`, step 10 |
| `X11-X7-a-second-write-keeps-its-text-through-a-purge` | X-7, X-5, decision 144 (1) | the three `x7-...second-write...` histories |
| `G21-I10-a-stopped-instance-stores-a-chunk-set` | I-10 | **not found**: clean over the whole fixed set. By reading, it wants an instance that stops while a chunk set it lacks is wanted or on its way, and no fixed history has that |

Forty-four faults that touch the files the product's work changed, and whose patches apply, were tried too, each against the histories its line names, `OF3-...` over the fixed
set: all are found. Two of their lines want another history: `K6-K4-...` is found by `k4-a-refusal-as-deregistered-after-one-as-not-registered` and no longer by
`m84`, and `I13-I7-...` by a core seed and no longer by `m87`. The other 85 were not tried, and the faults script was not run.

## Decision 145

Product and model both keep it, and nothing was allowed for on the way. With the tests as they stood before it, the whole project passed over both: 633 in 1,570 s.
`d143-a-refused-fresh-adoption-of-a-restore-stopped-before-its-replay` came out clean and moved from the known findings to the fixed set. One known finding is left,
`s105422-...`.

**Whether the fuzzer draws what the decision rules.** Four situations have a counter each. No core seed and no earlier history meets any of them: each
count over the fixed set is of the histories written for it, and each has its floor there. None of the 36 long seeds met one either.

| Situation | Could it be drawn | Counted in the fixed set | Held by |
|---|---|---|---|
| A second creation of a message that comes redacted, at a site that holds the message whole (1) | no: a forgery was delivered only where the receiver's log holds the original, and there the whole copy is what is forged. A forgery of a message at other coordinates, or a second write of one, now goes also to a site whose row records that creation, as a seeded one's does | 2 | `d145-a-redacted-second-creation-of-a-message-held-whole` |
| The same with a place in a stream, so that it could hold the pruning (1) | no. `ForgeInLogStep` puts it in a log; no generator draws that step, and the ledger follows such a change nowhere, as any forgery | in the row above | `d145-a-redacted-second-creation-holds-no-pruning` |
| A restore answered by a newer instance of its peer and then by an older one, C-192 (10) | yes, by the steps the generator has | completion 1, enabling 1 | `d145-an-older-peer-instance-after-a-completion`, `...-after-an-enabling` |
| A quoted text served blank before its purge (9) | yes, by a pull that takes the message alone; not one inside a settle, which brings the purge in the same step | 1 | `d145-a-quoted-text-blank-before-its-purge` |
| What an answer says of the site's own incarnations (10) | yes; not counted | - | `d145-the-sites-own-incarnation-in-the-answer-to-a-completion`, `...-to-an-enabling` |
| What a completion refused at its fresh adoption learns of the peer's incarnations (10) | yes; not counted | - | `d145-the-peers-new-incarnation-learned-at-a-refused-fresh-adoption` |

*The log is compared more often.* It was compared at a convergence point and at the last step alone, by which time a blank quoted text has its purge and both sides
show it alike. It is now compared also at each pull or forgery that brings a creation of a message, at the instance that takes it.

**Runs**, on SQLite. The nine histories (eight new, one moved in) are clean, compared to the end, and end as their facts say in the product and in the model.

| Run | Result |
|---|---|
| The 36 long seeds of the section above, with the forgery's wider guard and the new counters; the last three histories were added after it, and nothing else of the runs changed | 36 clean, 36 compared to the end, in 2,410 s |
| The whole fuzzing project, 225 fixed histories | 650 passed, none failed, in 1,058 s |

**Seeded faults.** Each was tried alone in a scratch copy, against the history named.

| Fault | Rule | Found by |
|---|---|---|
| `X13-K1-any-redacted-creation-holds-the-pruning` | K-1, X-7 (1) | `d145-a-redacted-second-creation-holds-no-pruning`, step 14 |
| `I31-I5-a-completion-merges-nothing-of-other-sites` | I-5, I-10 (10) | `d145-an-older-peer-instance-after-a-completion`, step 11 |
| `I33-I5-an-enabling-merges-nothing-of-other-sites` | I-5, I-10 (10) | `d145-an-older-peer-instance-after-an-enabling`, step 11 |
| `I34-I5-a-completion-refused-afresh-merges-nothing-of-other-sites` | I-5, I-6 (10) | `d145-the-peers-new-incarnation-learned-at-a-refused-fresh-adoption`, step 12; the two `d143-...` histories of a refused fresh adoption do not find it, their peer having no new incarnation |
| `I36-I5-a-completion-merges-the-sites-own-incarnations` | I-5 (10) | `d145-the-sites-own-incarnation-in-the-answer-to-a-completion`, step 10 |
| `I32-I5-an-enabling-merges-the-sites-own-incarnations` | I-5 (10) | `d145-the-sites-own-incarnation-in-the-answer-to-an-enabling`, step 10 |
| `I35-I5-a-completion-refused-afresh-merges-the-sites-own-incarnations` | I-5, I-6, I-8 (10) | `d143-a-completion-whose-fresh-adoption-is-refused`, step 10 |

Of the nineteen patches of the section above, sixteen apply as they are; `I30-I6-...`, `K17-K4-...` and `X11-X7-...` were remade, the lines beside them having moved, and so were
`K-pruning-before-the-minimum-age` and `K2-pruning-without-acknowledgement`. All are found at this code but `G21-I10-...`, which was not run again: a pull asks for chunk sets only after
its own exchange has ended as completed, and a stopped instance's does not. By reading, finding it wants a race of two pulls in which one stops the instance after the other has begun,
the other's own handshake not showing that the instance has gone back. No fixed history has such a race, and none was written. Twenty-eight more of the list, those that touch a file decision 145 changed and still apply, were tried too, and all are found. The rest of the list was not
tried, and the faults script was not run.

**After the second review's mend.** The product now judges every answer to a completion's call first, and uses it also where it finds no mark to take, another attempt having
adopted or opened meanwhile; the model records nothing of an exchange at an instance that takes part in none. Runs at that code, on SQLite, the tests unchanged:

| Run | Result |
|---|---|
| The whole fuzzing project, 225 fixed histories | 650 passed, none failed, in 1,059 s |
| Eight of the long seeds (107801, 107872, 108010, 108057, 108080, 108099, 108324, 108365) | 8 clean, 8 compared to the end, in 420 s |

So the model's new answers "out of reach" differ from the product's nowhere in these. Whether they are met there was not counted.

Three patches no longer applied and were remade; each is found by the history its line names: `I4-I6-...` by `fresh-adoption`, `I6-I7-...` by `f149`, `I11-I7-...` by
`i11-first-restore-retired-at-its-first-pull`. None plants its fault in more places than its line says. The check that stops a replay at pruned history is one method for a handshake
and for an answer with no mark to take. `I11-I7-...` is planted in the handshake's part alone; `I6-I7-...` is planted in the shared method, but its condition is of a pending mark, which
the second caller never has; `I4-I6-...` is planted after that answer has gone its own way.

*An answer that finds no mark to take, dropped* (the product before the mend) is **not found**, and is not in the list. No core seed and no fixed history reaches such an answer: with an
exception planted at that place all of them stay clean. The fuzzer can reach it, by a `RaceStep` of two completions of a restore adopted while its peer was stopped; tried by hand,
product and model agree there. But the fault is not seen in that race: both calls bring the same answer, and the first to be used has left nothing for the second. Seeing it wants an answer that
changes between the two calls, which a race of two steps does not give. Tests outside the fuzzer hold the mend.

## A pull that stops its own puller while it wants a chunk set

A survey of 600 seeds from 107,801 on the hosted runners, at the code of decision 145 with its mends, found three that differ, all as "outcome differs at exchange": 107,940 at step 87,
108,064 at step 211 and 108,353 at step 156. The rest were clean. Run again here on SQLite, each differs at the same step. They are **one finding, and it is the product's**.

| Seed | Step | The pull | The puller before | The puller after, on both sides | Product | Model |
|---|---|---|---|---|---|---|
| 107,940 | 87, a convergence point | B#2 from A | restored, replaying, below its mark | stopped at pruned history, with the alert | out of reach | completed |
| 108,064 | 211, a convergence point | A#2 from B#4 | the same | the same | out of reach | completed |
| 108,353 | 156, a convergence point | A#3 from B#2 | the same, put back to a backup at step 153 | the same, and fenced by the same pull | out of reach | completed |

The handshake completes, and in it the restore learns that its peer has pruned what it needs, and stops. It selects no stream. The restore also wants a chunk set, its own derivation having given
another text than the row records. The last part of the exchange (`PullChunkSets`) asks the peer for nothing, since the restore takes part in no exchange any more. That is right on both sides (I-9, G-8).
But the product answers there that the peer is out of reach, and `Pull` gives that as the outcome of the whole exchange. The model answers as the handshake did. A restore stopped in the same way that
wants no chunk set is answered with "completed" by the product too, so its outcome says what the site wants and not what became of the exchange.

Decision 146 (6) (c) settles it for the model: a part left out because the restore has stopped at pruned history "does not turn a completed handshake into a peer out of reach". The state of the two
sides is the same after the step; only the outcome differs. The product has answered so since the mends of the review of decisions 142 to 144, which gave `PullChunkSets` its question whether the site takes
part; the model's four later commits do not change what it answers here. In a scratch copy in which
that one answer is "completed", the three seeds and the history below are clean and compared to the end.

**Known finding**: `d146-a-pull-that-stops-its-puller-while-it-wants-chunks` (18 steps), held in `KnownFindingTests` until the product was mended, and in the fixed set since.

*Why the earlier runs did not meet it.* It wants a restore that is still replaying when its peer prunes what it needs, and that wants a chunk set at the same time; no core seed, no fixed history and none
of the 36 long seeds has both in one pull.

*By reading, not met.* An instance that goes back while its request for chunk sets is under way is, to its caller, one whose peer is out of reach (decision 146 (6)). The product says so; the
model's `PullEverything` answered "completed" whatever became of that request, and says so too since it follows decision 147. It wants two requests that run beside each other.

## Seeds 109,001 to 109,600: two with findings, traced

The hosted survey at the head of step 2b of part B of decision 122: 600 ran, 598 clean, 599 compared to the end. Both seeds show the same findings at the same steps at the head of step 2a, so neither comes from step 2b. Run again here, both are found at the same steps, with the same lines.

| Seed | Step | Whose fault | The rule | What is to be done |
|---|---|---|---|---|
| 109,077 | 75 | the model's | N-2, N-3, D-7 | ruled (decision 170 (1)); the model is to follow |
| 109,412 | 158 | the harness's, the ledger | I-10, K-1, I-7 | corrected |

**109,077, a forged copy before the creation.** A, its clock 61 s ahead, writes the creation of a setting (step 13). B holds it for skew (18), is backed up, put back and restored from a backup that holds the buffer, as B#2. At 48 a forged copy of that creation reaches B#2: the same site, the same HLC, other coordinates (a
sequence that A never gives). B#2 has no row of the setting, so both sides apply the copy, and the row records the copy's coordinates. At 75 the creation itself leaves the buffer. The product records `Applied`, the model `Replayed`.

- *The rules.* The value and its HLC are the same, so only the coordinates can change. The seed asked for a sentence that the rules lacked, since no origin gives two creations of one row one HLC (T-3), and decision 170 (1) rules it. N-2: where a forged copy does, "the one with the lowest coordinates wins, by incarnation and then by sequence, whichever came first". R-1: a write whose HLC a field
  holds is recorded "as replayed, or as applied where it changes the coordinates that the row records". The creation has the lower coordinates, so it is applied.
- *The product* (`CreationOrder.Precedes`) orders two creations by site, then HLC, then the lower coordinates, so that the order is total. The row moves to the creation's coordinates, and the change is applied.
- *The model* has two orders. Its judgement (`SiteLogic.ComesFirst`) asks for the site and the HLC only, finds that neither comes first, and says replayed. The row it works out (`SiteLogic.Hidden`) joins the changes by HLC and then coordinates, so it records the lower coordinates: they move there too, and the disposition does not say it. For a label, whose view shows the
  coordinates, the model compares the row before and after, and gives `Applied`. The same
  judgement is made of a profile's access row, a credential and a site's own row, so they should go as the setting does (read, not tried).
- *Open.* The model follows by another piece of work. The ruling reaches further than a setting (generations and vectors, `ProjectIdOrigin`, an attachment's `DeletedOrigin`, the purge set); no history asks for those yet.

**109,412, a parting below a log start that a seed brought.** Both sides agree, and both are right. The first instance of A was replaced (26) and its machine started again (71), so it still runs, and answers. B#2 writes a label, number 40 of its stream (136), which only that older instance receives (137), holding it for skew. B#2 is put back to before it (138) and gives
number 40 to a page and 41 to its revision (139). A#3, the newest of A, has received the stream to 24 and takes 25 to 41 (140): nothing shows it that B#2 went back. B is seeded from A#3 as B#3 (142) and B#2 stops, before the older instance of A has met it again. At the convergence point A#3 and B#3 have the page, the older instance alone the label.

- *The rules.* This reading was checked against I-10, K-1 and I-7. K-1: a log start is "the last one pruned, or the one a seed's starting cursor names". B#3's is 41, and the older instance has received 40. I-10: "A side that has received a stream only to below the other's log start lacks changes that were pruned, and the alert of pruned history shows that (I-7). It does not show whether the two histories had parted as well, which nothing left can show:
  before the one is seeded from the other, what it alone holds is looked for, and carried over by hand." The older instance raises that alert, naming B, from step 154 on, on both sides. So no exchange owes the label to anyone.
- *The ledger* has this case since 110,315, as a parting below the log start, but only where the writer itself pruned past the position while its peer was deregistered. Here the writer is stopped with its rows, and it is its replacement whose log starts above. The ledger asks for what the rules do not give.
- The first instance of B, which also runs, does raise `StreamParted` for number 40, at the convergence point: it takes 26 to 41 from A#3 and then meets the older instance of A. So where such an instance runs something does show the parting. The ledger counts that alert only at the instance judged and at the newest of each site.

**The ledger's correction** (`Ledger.PartedBelowASeededLogStart`). It names such a change reported, and not owed, where all of this holds:

- its writer lost it at a put back and never stopped as gone back, since its own alert would be the notice then (decision 100; without this the change of `s100403-written-before-going-back-and-two-after` was passed over with its `GoneBack` hidden, which `LedgerTests` showed), and the instance judged has the stream past its sequence;
- its holder is an older instance of the other site that shows an active alert of pruned history naming the writer's site;
- the newest instance of the writer's site is another than the writer, was seeded after the loss, and has its log start of the stream, by the seed's own starting cursor, above what the holder has received, with no row at or below that;
- no completed pull, whichever of the two asked, went before between the writer and any instance of the other site that should have stopped the writer and did not. I-10 has the writer stop whichever instance shows it, and its alert would be the notice of everything it lost there. First written for the holder alone, the condition passed over a change whose
  writer should have been stopped by another instance, which held an earlier one that was lost with it;
- nor one between the holder and an instance of the writer's site that held another change there, that should have shown the parting and did not. Such an instance stops as gone back or raises `StreamParted`. As first proposed any such exchange spoiled it. In 109,412 itself the first instance of B has one and does raise the alert, which reports the loss twice and hides nothing.

The excuse of 110,315, a parting below a log start that the writer itself pruned to, asked for a missed stop with the holder alone too, and is narrowed in the same way.

Counted as `Ledger written before going back, held by an older instance, the parting below a log start that a seed brought, reported by PrunedHistory`, floor 1, and printed with a survey's other counters. `LedgerTests` has a history of 22 steps with an older instance of B in it, as the seed has: clean as it stands, and the change owed again with the
alert of pruned history hidden or naming another site, with `StreamParted` hidden at the older instance of B, and with a pull that found the writer out of reach shown as answered. Another, of 26 steps, has a second instance of A that held the earlier of two lost changes, asked B out of its reach and was replaced: both changes are
reported, and owed again with that pull shown as answered. So is the change of 110,315 with such a pull of a second instance of B. And `i10-parted-at-the-log-start-a-seed-brought`, with `StreamParted` hidden at the newest instance of B, is owed: the excuse does not take the place of that alert.

What it could hide, on both sides alike:

- a loss of such a change for another reason while that alert stands;
- a stop or an alert missed in an exchange whose two sides came to hold different changes within that same action, since what each holds is read before an action;
- an alert missed in a pull that a restore, a seed or an enabling made of its own, since no report names those (a stop missed there is noted where the writer's record of its peer changed by it);
- a stop or an alert missed in a pull that was answered and not completed. One that ends with its puller stopped had its handshake answered and compared; one refused for the rule version may have been compared too, since I-10 compares before that refusal;
- a parted-stream alert that names a wrong sequence. By the rule it is the lowest it was told of, so no higher than what the holder has received; only that the alert names the stream is asked;
- an alert missed at an instance that has received less of the stream than the holder, which is not counted among those that should have been told.

Where it is stricter than the rules, a false finding is to be expected and not a hidden one: the newest instance of the writer's site is a restore of a backup of the seeded one (K-1: a restore keeps the log start); its log start rose since by ordinary pruning; the writer's first instance held the change too; the instance that raised `StreamParted` was itself put back afterwards; the seed was loaded in a race, which is not followed.

**The histories.** Each states what the rules give as a fact.

| History | Reduced from | Where | The product | The model | What the rules give |
|---|---|---|---|---|---|
| `n3-a-forged-copy-of-a-setting-before-its-creation` (12257, 9 steps) | 109,077 | `KnownFindingTests` | as ruled | `Replayed` | 8: `Setting.Create`, released, is applied |
| `n3-a-forged-copy-of-a-label-before-its-creation` (12258, 8) | its neighbour | the fixed set | as ruled | as ruled | 7: `Label.Create`, released, is applied |
| `i10-parted-below-the-log-start-a-seed-brought` (12259, 14) | 109,412 | the fixed set since the correction; before it the ledger's finding, on both sides | as ruled | as ruled | 14: the older instance of A shows the alert of pruned history naming B |
| `i10-parted-at-the-log-start-a-seed-brought` (12260, 13) | its neighbour, with one change fewer after the put back | the fixed set | as ruled | as ruled | 14: B shows the alert of a parted stream naming A |

The fuzzer forges a copy only of a change that its receiver holds, so the two of N-3 need the creation waiting in the buffer, as the seed had it. First written without the wait, they skipped the forgery and were clean for nothing; each has a fact now that the copy was applied.

*How the one left is switched on.* `KnownFindingTests` says so when both sides show its facts. Then its history goes to `FixedSeedRuns.Histories`, its facts to an entry of `FixedSeedRuns.Expected` with the steps it performs and skips (9 and 0), and its entry out. Where the sides agree on something else, the test says that instead.

*Runs, on SQLite.* With the model on both sides: the four histories as above, and the fixed set, `LedgerTests` and `KnownFindingTests`, 714 passed and 7 failed. The seven are the facts of six histories with a race in them, which fall another way without a database, and the floors of two counters of races; the same seven fail without this work.
With the product: 109,412 is clean and compared to its end, where the correction counts 2, one for each instance that had the finding; 109,077 differs at step 75 as before, until the model follows. The whole fuzzing project: 928 passed, none failed or skipped. These are the runs with the narrowed condition; 109,412 and the two histories of I-10 showed the same before it. Over the fixed set the correction counts 2, both in its own history (taken with the model on both sides).
The rest of the range was not run again after the correction, nor were the seeded faults.

## Decision 122, part B, step 2b: nothing is allowed for any more

The product follows part B, decisions 161 to 168 and decision 166 with them, and the harness says so without an allowance: the fixed set, the whole project and the seeds that had stopped run clean and are compared to their end. No difference was found.

**The invariant, first.** The oracle's own check of a retention run asked that nothing was purged before its minimum age, that nothing was purged that was not due, and that no peer was not current. It did not ask for the acknowledgement: where both sides purge beside a delete that no peer has seen, no comparison says so. It asks now, of each purge beside a registered peer:

- every latest delete record of the entity, the one with the highest HLC or each of several that share it (X-3, decision 166), by the entity's own records and not by the log;
- of each, that no watermark is taken to pass what is no part of its stream as the site holds it: above what the site has written of the stream it writes under, or has received of any other (D-5);
- of each, that the peer has acknowledged it: by its last acknowledgement where that counts (K-1: not without the row of the peer's site, and not where an instance gave it that is no longer the peer's current one), or by having written it under the incarnation that the site knows as its current one.

A site without a peer, or that has deregistered it, is asked for the age alone (K-4), and the content that goes with a purged project for neither (X-4). The age is asked of each latest delete record too, and of a purged project. How far a site has written its own stream is counted from its rows without a gap, so a forged row above a gap does not count.
A run raced with an exchange is not judged. The code is `RegisteredAgain.OfRetention` and `NotPassed`, and `Oracle.CheckRetention`; the finding reads "X-3 retention purged on a delete a registered peer had not acknowledged".

It was written from the rules, the decisions and the model, run with the model on both sides (338 histories, clean) and committed before the product ran under it. The counter `X-3 retention purged beside a registered peer` has a floor of 10, for 15 with the model. Six planted cases find it: the peer shown to have acknowledged less, a newer instance of the peer known that has not reported, the row of the peer's site missing,
and a purge claimed in each of the three histories of decision 166.

**What came out.** All nine allowances of `KnownDisagreements` and both partings, which the next section names, and what served them alone: `Expectation.Ahead`, `ExcusesOf`, `PartingOf`, the excuse of a parting and the following of rule versions in `Oracle`, the excuse given by step and instance, what the reducer printed of them, and `ModelAheadAllowanceTests`.
Each fixed history states one text for both sides and is compared to its end, the four that had parted among them. Nothing marked for this step was left.
`KnownDisagreement` itself and the older named ones, which no run is given, stay as they were.

**Seven histories are new**, each written from the rules and the model and committed before the product ran it.

| History | Rule | What it holds |
|---|---|---|
| `x3-a-start-on-another-rule-version-alone` (12250, 12 steps) | X-3, decision 163 | the start alone holds a purge back (13), until the next pull (14, 15). Only a test of the allowance had held it |
| `x3-a-start-on-another-rule-version-and-a-pull-that-an-older-instance-answers` (12251, 10) | X-3, decision 163 | such a pull completes and does not end that (7); the current instance's does (9) |
| `k1-the-row-comes-beside-rule-versions-and-no-acknowledgement` (12252, 6) | K-1, decision 162 (5) | the row of the peer's site comes to a site that holds the peer's rule versions and no acknowledgement, left by a handshake: the pull that brings it counts (4) |
| `k1-the-row-comes-beside-rule-versions-that-a-refused-request-left` (12253, 8) | K-1, P-9 | the same, left by a request refused for its rule version |
| `k1-the-row-that-lifts-the-fence-comes-beside-rule-versions-and-no-acknowledgement` (12254, 9) | K-1, K-4 | the same, where the pull that brings the row lifts the fence of a refusal too |
| `k2-an-enabling-that-the-check-refuses-keeps-nothing-of-the-report` (12255, 24) | I-10, K-2, decision 168 (3) | the peer holds one change more of a retired stream of the site, whose incarnation it does not know. The refused enabling raises the alert of pruned history and says nothing of what the site lacks |
| `i10-an-enabling-that-goes-ahead-says-what-the-site-lacks-of-its-own` (12256, 21) | I-10, decision 154 (4) | the same where the peer has pruned nothing: the site opens and raises the alert `OwnChangesLacked` |

In 12252 to 12254 the model shows the peer as current from the pull that brings the row, and the product does the same. K-1 has it so: "Where no acknowledgement is kept, such a pull goes on counting."
In 12255 and 12256 the restore is loaded out of reach of its peer. With the peer in reach, the load's own call brings the report, and the model shows the alert at the site open isolated at once: so 12255 would tell a side that kept the report of the refused enabling.

**The seeds that had stopped.** Each is compared to its end now.

| Seeds | Where they stopped | Rule |
|---|---|---|
| 107,933 and 108,489 | steps 42 and 142 | K-1, decision 167 |
| 108,949 | step 152 | X-3, decision 166 |
| 107,861, 108,064 and 108,544 | steps 60, 148 and 99 | K-1 and K-4, decision 168 (2) |
| 110,286, 110,320, 110,357, 110,376 and 110,450 | steps 83, 59, 106, 162 and 126 | K-4, I-7 and D-10, decision 157 |
| 110,240 | step 105 | G-7, decision 78: no part of part B, and mended before this step (decision 158) |

The 29 drawn seeds that set a build of another rule version and had been run while the allowance of decision 163 stood (110,006 to 110,182), 16 of which had met it, were run again: clean, and compared to the end.

**Patches that no longer apply.** Of the 217 listed, 43, tried with `git apply --check` in a copy of the committed tree; all 217 applied before the product's step. They are left for step 3, as are the faults that decisions 161 to 168 want. That the other 174 still break what they name was not tried: 113 of them apply at other lines than they were made for.

D-waiting, OF2b, OF3, OF8, I3, I4, I5, I8, I9, I13, I15, I23, I25, I27, I28, I48, I49, I50, I51, I57, I62, I76, I78, I79, I82, I85, K4, K9, K11, K12, K14, K16, K20, K22, K42, K44, K45, K47, K48, D104a, D106c, D106f and D106g.

Until they are made again the faults script names each of them and fails.

**Not held here.** Of what the product was changed for, no history shows a pull that is given a batch without the answer of its handshake, since the contract has no such step; nor that the peer's word is kept by what the site has received where that differs from what it needs, which wants a fence that rises later (decision 168 (2)); nor the two points of decision 165 that are named under "Of decisions 165 to 168" in the next section. Of decision 154 only the alert has a history here, not the three cases C-197 to C-199; and decision 157 (C-200) is held by the five drawn seeds above and by no fixed history.
No survey over fresh seeds was run.

**Runs of step 2b**, on SQLite alone, on a machine shared with another engineer's work:

| Run | Result | Seconds | Limit (s) |
|---|---|---|---|
| The set of the faults script (338 histories) with the model on both sides, under the new invariant, before the product | 338 clean and compared to the end | 200 | not noted |
| 12235 to 12253, `f147`, and the three histories of 100,091, 105,038 and decision 146 that had an allowance, each by its name and so with its facts | 23 clean and compared to the end | 77 | 590, its budget 290 |
| 12254, then 12255 and 12256, the same way | 3 clean and compared to the end | 6 and 24 | 170 each, the budget 60 |
| The whole fuzzing project, before 12255 and 12256 were written | 909 passed, none failed, none skipped | 1,742 | 7,200 |
| The six seeds of the surveys that had stopped | 6 clean and compared to the end | 397 | 1,800, its budget 1,500 |
| The five seeds of decision 157, and 110,240 | 6 clean and compared to the end | 591 | 1,500, its budget 1,200 |
| The 29 seeds named above | 29 clean and compared to the end | 1,783 | 3,000, its budget 2,700 |
| The whole fuzzing project, with all seven new histories | 913 passed, none failed, none skipped | 2,244 | 7,200 |
| The extended seeds 22 and 198, which the suite does not run | 2 clean and compared to the end | 298 | 600, its budget 300 |

No seeded fault was run.

## Decision 122, part B, steps 1 and 2a: the model ahead of the product

*As it stood until step 2b.* The allowances named here are taken out, with their tests.

Since step 2a the model follows decisions 165 to 168 too, and the product none of what they change in it. Decision 166 is an ordinary defect and no part of part B; its allowance comes out with the others.

The model has the whole of part B: a site that does not hold its peer's `Site` row credits no answer, and judges the exchange that brings the row in the transaction that applies it (K-1, K-4, I-7). The product has none of it
and follows in step 2b. Until then the search went on with the allowances below. Every one of them, in the code and here, said "Taken out by: decision 122, part B, step 2b". One stood for every run, since any history in which a site changes its rule version can show it (decision 163). The others were given to a
history by its name, each at one step and one instance (one of them in the answer of one step), in the suite, in the faults script and to the reducer, which prints them in the reduced test too (`FixedSeedRuns.ExcusesOf`, `PartingOf`); a drawn seed that showed what those cover was not excused.

**What was allowed for, by name.**

| Name | What it allows | Where | Rule and case | Taken out by |
|---|---|---|---|---|
| `D122B-report-of-an-older-instance-kept` (`KnownDisagreements.ReportOfAnOlderInstanceKept`) | one view of a peer, current on neither side, that differs only in the last success with its heads: the product shows it, the model shows it as never given. The acknowledgement and the rule versions are the same on both sides | `s100091-two-restores-beside-an-older-peer-instance`, step 75, A#2; `s105038-the-newest-fenced-beside-a-restore-left-to-f8`, step 17, A#2 | K-1 (decision 122 (2)): "A report kept from an instance that the row shows to be an older one is dropped" | decision 122, part B, step 2b |
| `D122B-acknowledgement-of-an-older-instance-kept` (`KnownDisagreements.AcknowledgementOfAnOlderInstanceKept`) | one view of a peer whose acknowledgement the product shows and the model shows as never given, and which is current in the product alone or on neither side; every other member is the same | in `RegisteredAgainTests`, the row "an acknowledgement the row shows to be an older instance's", steps 4 to 7, A | the same sentence, and decision 162 (5): "where the acknowledgement kept is an older instance's, the last pull counts no more for X-3" | decision 122, part B, step 2b |
| `D122B-pull-under-another-rule-version-counted` (`KnownDisagreements.PullUnderAnotherRuleVersionCounted`) | one view of a peer that the product shows as current and the model does not, every other member the same, from an instance's start on another rule version to its next completed pull that the peer's current incarnation has answered, by the step's own outcome and whatever the model shows then (`Oracle`, `FollowRuleVersions`). Nothing at an instance that has gone back, is in maintenance or is open isolated, on either side | every run | X-3 and P-9 (decision 163), C-075 as amended | decision 122, part B, step 2b |
| `D122B-mark-lowered-without-the-row` (`KnownDisagreements.MarkLoweredWithoutTheRow`) | a mark of one stream that both sides show, lower in the product | `s105038-the-newest-fenced-beside-a-restore-left-to-f8`, step 17, A#2 | C-161, by K-1 and I-7: without the row no answer lowers a mark | decision 122, part B, step 2b |
| `D122B-pruned-history-without-the-peer` (`KnownDisagreements.PrunedHistoryWithoutThePeer`) | the alert of pruned history that the model alone raises, at a site that the product shows with no alert at all | `c162-pruned-history-at-a-site-that-has-registered-no-peer`, step 7, A; `c162-pruned-history-at-a-site-that-holds-the-row-and-never-registered-its-peer`, step 8, A | C-162, by K-1, K-4 and I-7: it is raised "also where it has not registered the other", without the `Site` row (decision 122 (2)) and with it (K-1, decision 167) | decision 122, part B, step 2b |
| `D122B-pruned-history-once-registered-again` (`KnownDisagreements.PrunedHistoryOnceRegisteredAgain`) | the same two lines | `c163-registered-again-without-the-row-of-the-peer`, step 9, A | K-4 and K-1 (decision 165 (2)), C-163: without the row a registration again keeps where the instance that reported last serves the stream it writes under | decision 122, part B, step 2b |
| `D122B-word-of-an-instance-learned-to-be-older` (`KnownDisagreements.WordOfAnInstanceLearnedToBeOlder`) | the same two lines | `c163-the-word-of-an-instance-learned-later-to-be-an-older-one`, steps 17, 18 and 20, A#2; `c163-registered-again-beside-an-older-word-that-the-report-showed-too`, step 13, A; `c163-a-peer-seeded-from-the-site-that-holds-an-older-word`, steps 13 and 14, A | K-1 and K-4 (decision 168 (2)), C-163: the word of an older instance on its own stream outlasts the next report and a registration again | decision 122, part B, step 2b |
| `D122B-first-word-of-an-older-instance-kept` (`KnownDisagreements.FirstWordOfAnOlderInstanceKept`) | the same alert the other way round: the product's alone, at a site that the model shows with no alert at all | `c163-the-later-word-of-an-instance-learned-later-to-be-an-older-one`, step 18, A#2 | K-1 (decision 168 (2)), C-163: what the instance says later of that stream takes the place of what it said before, also in the report that the site still keeps | decision 122, part B, step 2b |
| `D122B-enabling-refused-where-pruned-history-stopped` (`KnownDisagreements.EnablingRefusedWherePrunedHistoryStopped`) | a refusal as invalid that names nothing, which the product gives and the model does not, in the answer of that step. The step and the incarnation of the answer are compared | `k2-an-enabling-where-the-restore-stopped-at-pruned-history-after-its-adoption`, step 14; `k2-an-enabling-where-the-restore-stopped-at-pruned-history-before-its-adoption`, step 11; `f147`, step 94 | K-2 (decision 165 (1)): it "reports that step, with the incarnation where one was adopted, and no refusal" | decision 122, part B, step 2b |
| `D166-purged-beside-a-second-copy-of-its-delete` (`Parting`) | the lines that differ at step 9, exactly those of one purge (31, 33 and 33), after which the two worlds are no longer compared | `x3-a-second-copy-of-a-delete-at-the-site-that-wrote-it`, `x3-a-second-copy-of-a-delete-at-the-site-that-received-it` and `x3-a-forged-delete-alone-the-latest-in-the-stream-of-the-peer` | X-3 (decision 166): "every peer's applied watermark has to have passed each", and none passes a record that is no part of its stream | decision 122, part B, step 2b |
| `D122B-d146-fence-lifted-and-peer-registered-without-the-row` (`Parting`) | the nine lines that differ at step 9, exactly those, after which the two worlds are no longer compared | `d146-a-peer-registered-in-the-exchange-that-lifts-the-fence` alone | C-159, by K-1 and K-4, and decision 146 (5): without the row no answer lifts the fence, and the peer is registered in the transaction that applies the row | decision 122, part B, step 2b |
| `ModelAheadAllowanceTests` | nothing: they hold them to what they say | | | the class goes with them |

**What the two sides did there**, the product before step 2b; the model does it still, and the product does the same now.

- `s100091`, step 75, its last: A#2 is restored from a backup without B's row, and is answered by B#1, whose answer brings the row. That row shows B#1 to be older than B#2, so the model drops what it kept of B#1, the last success with its heads. The rule versions last heard stay (decision 162 (5)).
  The acknowledgement stays on both sides: B#2 gave it, which is B's current instance as A#2 then knows.
- `s105038`, step 17, its last: the same, and A#2's mark of a stream of B stays at 2 in the model, where the product lowers it to 0 on the older instance's answer.
- `RegisteredAgainTests`, step 4: A's pull brings the row with B#2 as B's current instance, and the acknowledgement B#1 gave is dropped. The last pull was answered by B#2 and counts no more all the same, so B is current in the product alone. From step 5 on, where A has deregistered B, it is current on neither side, and the acknowledgement still differs until B is registered again (8). The number to acknowledge is 8 in both worlds all the same.
- `c162-pruned-history-at-a-site-that-has-registered-no-peer` (12234, 7 steps), its last: B has deregistered A before A received anything, has pruned by age all it wrote (6 changes) and has registered A again with that number. A, which has registered no peer, pulls, is answered and gets nothing: the model raises
  the alert of pruned history, naming B, and the product raises none. It was written from the case, and its facts stood before it was run. Two drawn seeds were taken for it at first; they are the next one.
- `c162-pruned-history-at-a-site-that-holds-the-row-and-never-registered-its-peer` (12235, 8 steps), its last: the same with one answered pull of A first, so that A holds B's `Site` row and knows its incarnation as current (decision 167). No pull of A was refused, so no fence is in question. This is what seeds 107,933 and 108,489 met.
- `x3-a-second-copy-of-a-delete-at-the-site-that-wrote-it` (12236) and `x3-a-second-copy-of-a-delete-at-the-site-that-received-it` (12237), 9 steps each, their last: the site holds the delete of the page twice, once at the coordinates it was written at and once at others, above all that the site has of the stream. The model
  waits for both, and nobody can ever acknowledge the second; the product judges the latest record by HLC alone, of two with one HLC the first, and purges. This is what seed 108,949 met.
- `x3-a-forged-delete-alone-the-latest-in-the-stream-of-the-peer` (12247, 9 steps), its last: the copy has a later HLC, and is the latest record by itself. Here the product does judge the forged record, and takes it as acknowledged, since it claims the stream that the peer writes. A product mended only to judge every record of the set would still purge here.
- `k2-an-enabling-where-the-restore-stopped-at-pruned-history-after-its-adoption` (12241, 14 steps) and `k2-an-enabling-where-the-restore-stopped-at-pruned-history-before-its-adoption` (12242, 11), their last: an enabling at a restore that the check has stopped, and that is not open isolated. Both sides report the
  step, and the incarnation where one was adopted; the product puts a refusal as invalid beside it. The completion just before gives none on either side.
- `c163-registered-again-without-the-row-of-the-peer` (12244, 10 steps), step 9: A has registered B and holds no row of B's site. The alert ends with the deregistration, and stands again from the registration on in the model; in the product it comes back with the next exchange (10).
- `c163-the-word-of-an-instance-learned-later-to-be-an-older-one` (12245, 21 steps), steps 17, 18 and 20: A#2 is restored from a backup that holds the word of B#1, B's current instance then. Both sides raise the alert on it at the load (16). B#2 reports (17), and the product forgets what B#1 had pruned of its own stream; a registration
  again (20) does the same.
- `c163-registered-again-beside-an-older-word-that-the-report-showed-too` (12248, 13 steps) and `c163-a-peer-seeded-from-the-site-that-holds-an-older-word` (12249, 14), from step 13 on: B#2 is restored in B#1's place from a backup taken after B#1 had pruned, so that its own report shows the gap too, and both sides raise the alert on that (11). K-1 keeps B#1's word
  beside it all the same. Then B#2's report goes, by a registration again in the one and by the report of a B#3 seeded from A in the other, and B#1's word alone raises the alert. A side that kept the older word only where the newer report shows no gap would pass 12245 and be found here. This is what seeds 107,861, 108,064 and 108,544 met.
- `c163-the-later-word-of-an-instance-learned-later-to-be-an-older-one` (12246, 20 steps), step 18: B#1, put back to before it pruned, says in a handshake that it serves everything it holds. The alert ends there in the model, and in the product with B#2's report (19). Without the put-back it stands on both sides at 18, which shows that it is that word that ends it.
- `d146-a-peer-registered-in-the-exchange-that-lifts-the-fence`, step 9, a handshake alone: the product lifts the fence and registers B there; the model does both at step 10, with the row.

**Compared how far, until step 2b.** Every fixed history was compared to its end but four. `d146-a-peer-registered-in-the-exchange-that-lifts-the-fence` is **not compared from step 9 on**: a registration at another step is another change, with another HLC, and the two worlds stay apart.
Its facts at steps 9 and 10 are still asked of each side, and the invariants of each world to the end. The three of decision 166 (12236, 12237 and 12247) part at step 9 too, which is their last, so that nothing of them goes uncompared but what the parting names; their facts are asked of each side there.

**Histories of step 2a that needed no allowance.** Four, whose facts hold both sides to the rules already:

| History | Rule | What it holds |
|---|---|---|
| `x3-the-purge-comes-from-the-site-without-the-second-copy` (12238, 11) | X-3, decision 166 | "The purge can still come from a site that does not hold the record": A's retention purges the page (9), and B, which holds the copy, purges it on A's word (10) |
| `x3-a-start-on-another-rule-version-and-a-pull-too-long-ago` (12239, 14) | X-3, decision 163 | after the two starts the last pull is out of the freshness window too: no peer is current (11), retention purges nothing (12), and it does once a pull has completed (14) |
| `x3-a-start-on-another-rule-version-and-a-change-that-waits` (12240, 17) | X-3, decision 163 | the same where a change of the peer waits for skew over the two starts (12, 13), until it is applied (16) |
| `k2-an-enabling-at-a-site-open-isolated-that-the-check-refuses` (12243, 12) | K-2, decision 168 (3) | the step of pruned history, the incarnation that the site goes on writing under, no refusal, and a site still open isolated that writes and may be enabled again |

Two kinds of fact are new with the histories of this step: `Facts.PeersCurrent`, which peers a site shows as current, and `Facts.Answer`, what a load, a completion or an enabling reports, with the instance whose incarnation it names. The first twelve histories of this step were written from the rules, the decisions and the model, and run with the model on both sides, before the product was run or read for it. The thirteenth (12247) was written and run so too, before the product was run with it, but after the product had run the other twelve and two of them had shown that it purges beside such a record. Two more (12248 and 12249) came from the surveys after it: they were written from K-1 and K-4 and committed before the product was run with them, but after the three drawn seeds that have their shape had been run and traced.
No counter was added and no floor moved: the 1,200 drawn seeds below met decision 167's situation twice, decision 166's once and that of decision 168 (2) three times, and the other shapes are held by facts.

**The facts that part B changes.** Two. At step 94 of `f147` the enabling "refused Invalid" is now one without a refusal, restated from K-2 (decision 165 (1)) once the set was run and the history stopped there; fault I5-I7 is found by the step of the same answer, which is compared as before. The other is of `d146-a-peer-registered-in-the-exchange-that-lifts-the-fence`, and was restated from the rules and the model before `src` was opened. At step 9 that history stated "A#2 OpenDegraded, B Open; peers B Enabled": decision 146 (5) registered the peer in the handshake "now", and
"in the transaction that applies the peer's `Site` row once decision 122 (2) is built". It states now that the fence stands and no peer is registered at step 9, and that the fence is lifted and B registered at step 10. The product's own text at step 9 stood beside it until step 2b.
The two tests of `PlantTests` and the row of `RegisteredAgainTests` keep what they state.

**Seeded fault K22-K4** (the exchange that lifts the fence does not register the peer) was found at step 9 of that history while the worlds parted there. The product registers the peer with the row now, at step 10, and the patch applies no longer.

**A pull answered under another rule version** (decision 163). From a start on a build of another rule version, later or earlier, the last pull from each peer counts no more for retention, and the next that completes counts again. The product went on counting it until step 2b. What showed was one
field, `PeerView.IsCurrent`, from the change of build to the next pull that completes and that the peer's current incarnation, as the site knows it, has answered.
A pull that an instance known to be an older one of the peer answers completes and ends nothing: X-3 counts a pull only if the peer's current incarnation answered it, so the last pull is still the one before the start. An instance that has gone back, is in
maintenance or is open isolated treats no peer as current whatever it has pulled. The set of the faults script showed the difference in eight runs: core seed 66 (from step 17), the extended seed 198, `m64` (11), `m81` (117), `x3-a-start-on-another-rule-version-and-a-pull-too-long-ago` (8 and 9), `d140-a-request-below-its-callers-minimum` (3), `d149-a-pull-refused-for-the-rule-version-and-then-gone-back` (11) and
`d149-gone-back-before-it-refuses-an-answer-for-the-rule-version` (11); and so does the row of `RegisteredAgainTests` of a request refused for the rule version (7). A refusal for the rule version is not what it takes: only the change of build. Of 2,000 drawn histories (110,001 to 112,000) 326 set a build of another rule version, about one in six.

**What the allowances could hide** went with them. While they stood, a product that showed the same line for another reason than the missing rule was not told from one that was merely behind, and in the faults script, which asks no facts, a seeded fault whose only sign was such a line passed as clean.
The runs of step 2b were made without them.

**A start that reaches its peer.** The simulator counted an instance as not running until its start had returned, so a call it made in its start reached nobody. It reaches the peer now, and of the fixed histories one fact changed: `m85`, step 96, where the start attempts again an adoption that was refused. I-6 says that "a start of the
service attempts an adoption as a completion does", and that a restore takes its mark from the answer: the mark names 2 streams, A's and the one of B's earlier instance, where the history had stated none. Both sides show it. No floor moved, and T4-T5 is found there as before.

**The contract's new members.** `PlantedWorld` passes `AdministratorOf` on to the world beneath, so a world whose second site is initialised by itself (`WorldSpec.SecondSiteInitialised`) can be planted in. The generator draws no such world.

**The simulator replays no refused enabling.** An enabling at a restore that has adopted and waits is refused as invalid and names the step it stands at (K-2). The simulated world followed that answer with a pull and a completion, as it does after a restore that has just adopted, and gave the completion's report for the enabling's. Both sides went through it alike, so no comparison said anything. A report with a refusal is now left as it is.

The mend can reach only a step that reports a refusal at "adopted" and does not stop before the replay. Every trace of the fixed set on the mended simulator was searched for such an answer, and the surveys' counter `Restore Adopted refused Invalid` beside them. Five runs have one:

- seeds 22 (step 102) and 136 (step 55) ask for the stop before the replay, so the simulator never replayed there, and nothing changed;
- `s102547-parted-above-the-fence-at-an-older-instance` and `c164-a-change-above-the-fence-waits-for-the-current-again`, step 64: "replaying" before, refused now. B's row no longer came a pull earlier, so B pruned nothing at step 71, the older instance of A held B's row, and the alert of a parted stream was raised on neither side: the facts at step 165 of the first and at steps 150 and 152 of the second failed;
- `s101234-replay-from-the-current-instance-not-the-newest-numbered`, step 18: "open isolated" before, refused now. 44 steps were performed and 11 skipped for 43 and 12, and the replay that passes over an older instance with a higher number no longer came.

The three were not given other facts, since what they hold follows from I-10 and K-4 and has not changed. What was wrong is how they carried the restore on. They do it now as K-2 has it: a pull and a completion (steps 63 and 64) in the first two, and in the third, which is isolated and can pull nothing, a completion. With that each fact is met as it was written, first with the model on both sides and then by the product.

The shape of seed 2718 in `PlantTests`, which is not in the fixed set, had the same enabling at step 17. Refused, it left A's second instance waiting and not open isolated, so that nothing was pruned at step 24, and the 10 pruned changes that step 25 states were counted as none on both sides: a finding of the harness's own count, and right. It has a completion there now, and the 10 stands. Every other enabling written in this project stands at a restore that did not stop before its replay, or after a completion, or asks for the stop itself.

`f147`, whose step 94 is an enabling, is unchanged, with the same six lines under its allowance: its restore has stopped at pruned history, so the answer does not name "adopted". The four histories that race an enabling against a deregistration have the same traces to the byte on both simulators. No floor, no allowance and no place where a comparison ends has moved, and the sides differ nowhere that they did not before. No fixed history holds the refusal itself with a fact; the specification does.

**The drawn seeds are another matter.** The generator puts an enabling after every isolated restore of its restore shape, whether or not the restore stops before its replay (half of them do), and draws enablings at any instance besides. So the surveys made before the mend carried many a history on past a refusal that the product and the model had both given, and their seeds can run otherwise now: none has been drawn again on the mended simulator but those that are in the fixed set. The generator was left as it is, since a change there makes another history of every seed.

**Of decisions 165 to 168 no history here holds**, each for the reason given:

- 165 (1), two enablings side by side. The specification tests race them, and in each race one enables the site and the other is refused as invalid. The generator draws no such race: what it races is a write or a pull against an expunge. A `RaceStep` can carry two enablings, and no fixed history has one, since those tests hold what such a race can show.
  What the contract has no way to is the second of the two that finds the restore stopped at pruned history by the first: the first has to adopt and meet the gap in its own replay while the other's call is under way, and a race gives no such order by name;
- 165 (2), the row of the peer's site arriving between a registration again and the next report. The contract can drive it: the row waits for clock skew, and `AcceptSkew` lets it pass in no exchange. The harness has that step and not the world for it: the row has to lie ahead of the other site from its initialisation on, and every world here begins with both clocks together (`WorldRun.SpecFor`); a clock moved later does
  not help, since the site's own HLC stands where the row does. It was left so, since the specification tests hold it in the skewed world of C-160, with the instance that reported last as the current one and as an older one;
- 166, a stream that grows to the coordinates of a forgery, which the contract never lets it;
- 168 (2), a message that does not say from where its sender serves a stream: no build sends one.

These could be driven and are left to the specification tests: a seed load stopped at pruned history and then enabled (165 (1)), an attempt to adopt with the clock out (165 (3)), the age of a second copy at a site that has deregistered its peer (166), a fence learned only after the newer instance has reported (168 (2)), a kept word at a completion that asks nobody (168 (1)) and
the backup of a stopped restore (168 (5)).

**Runs of step 2a**, on SQLite alone, on a machine shared with another engineer's work:

| Run | Result | Seconds | Limit (s) |
|---|---|---|---|
| The fixed set and the extended seeds with every comparison and no fault, as a survey, before `f147` was given its allowance and before 12247 was written (335 histories) | 334 clean, 331 compared to the end; `f147` stops at step 94, and seeds 8160, 12236 and 12237 at step 9 as they are to | 1,510 | 2,900, its budget 2,700 |
| `f147` and 12247 with their allowances, every comparison | 2 clean, 1 compared to the end; 12247 stops at step 9 as it is to | 8 | 180, its budget 60 |
| The whole fuzzing project | 931 passed, none failed, none skipped | 1,769 | 4,800 |
| K22-K4, I5-I7 and X12-X3, each alone against its history, `ProductAgainstModel` | all found: at step 9, at step 94 (`outcome.Step`) and at step 8 | 12, 8 and 9 | 180, 180 and 120, the budget 60 |
| The three seeds of the surveys that stopped, 107,933, 108,489 and 108,949 | stopped at steps 42, 142 and 152, by the differences they showed before | 128 | 800, its budget 600 |

The whole set was not run again in one piece after `f147` and 12247 were given their allowances; the whole project runs every fixed history with its own. All 217 listed patches still apply; none but the three named was run.

**Runs on the simulator that replays no refused enabling**, on SQLite alone, on a machine shared with another engineer's work:

| Run | Result | Seconds | Limit (s) |
|---|---|---|---|
| The set of the faults script with every comparison and no fault, before the histories were corrected (15 core seeds, 2 extended, 321 fixed histories) | 338 clean, 334 compared to the end; seeds 8160, 12236, 12237 and 12247 stop at step 9, as before. No fact is asked there but of a named history, so the two histories that had lost their alert passed it | 3,223 | 4,200, its budget 3,900 |
| The three histories and `f147`, and the four races of an enabling, each group on the simulator before the mend and after it, with traces | the three differ as said above; the other five are the same | 59 and 60; 24 and 24 | 400 and 300 |
| The three corrected, with the model on both sides, then with the product | 3 clean and every fact met, both times | 9 and 59 | 390 and 170 |
| The whole fuzzing project, with the three corrected | stopped by hand after the shape of seed 2718 in `PlantTests` failed | | 7,200 |
| The whole fuzzing project, with that shape corrected too | 939 passed, none failed, none skipped | 1,763 | 7,200 |
| K22-K4, I5-I7 and X12-X3, each alone against its history, `ProductAgainstModel` | all found: at step 9 (`Replication.ReadOnly`), at step 94 (`outcome.Step`) and at step 8 (`Replication.Peers`) | 80 for the five | 240 each, the budget 60 |
| D104c and I80, which the two corrected histories catch, the same way | both found: at step 165 and at step 145 (`Report.Alerts`) | | the same |

**Runs after the surveys of step 2a**, with 12248 and 12249, on SQLite alone, on a machine shared with another engineer's work:

| Run | Result | Seconds | Limit (s) |
|---|---|---|---|
| The whole fuzzing project | 939 passed, none failed, none skipped | 2,037 | 5,400 |
| The three seeds that stopped in them for the first time, 107,861, 108,064 and 108,544 | stopped at steps 60, 148 and 99, by the differences the surveys showed | 158 | 890, its budget 690 |

**Runs of step 1 with the narrower allowances, and with a start that reaches its peer**, on SQLite alone, on a machine shared with another engineer's work:

| Run | Result | Seconds | Limit (s) |
|---|---|---|---|
| The set of the faults script with every comparison and no fault (323 histories) | 323 clean, 322 compared to the end; seed 8160 stops at step 9, as before | 1,263 | 3,300, its budget 2,700 |
| The whole fuzzing project | 890 passed, none failed, none skipped. The run before it had failed `m85` alone, whose fact is restated above | 1,663 | 4,800 |
| 29 drawn seeds that set a build of another rule version, from 110,006 to 110,182 | 29 clean and compared to the end; the allowance of decision 163 met in 16 | 1,561 | 1,700, its budget 1,500, which ended it |
| K22-K4, X12-X3 and T4-T5 (a start does not attempt the adoption again), each alone against its history, `ProductAgainstModel` | all found: at step 9, at step 8 and at step 96 | 9, 8 and 12 | 180 each, the budget 60 |
| The three seeds of the surveys that stopped, 107,933, 108,489 and 108,949, before the start reached its peer and after | stopped at the same step, by the same difference, both times | 133 after | 800, its budget 600 |

The baseline ran before `m85`'s fact was restated, which it does not ask; nothing in the harness changed after it. Nothing that the wider allowance had let pass came to light. All 217 listed patches still apply.

**Runs with decisions 162 and 163 merged in**, before the allowances were narrowed, on SQLite alone, on a machine shared with another engineer's work:

| Run | Result | Seconds | Limit (s) |
|---|---|---|---|
| The set of the faults script with every comparison and no fault (322 histories) | 322 clean, 321 compared to the end; seed 8160 stops at step 9, as before | 1,393 | 2,400, its budget 1,800 |
| The whole fuzzing project | 875 passed, none failed, none skipped | 1,598 | 4,200 |
| 27 drawn seeds that set a build of another rule version, from 110,006 to 110,171 | 27 clean and compared to the end; the allowance of decision 163 met in 15 | 1,604 | 1,700, its budget 1,500 |
| K22-K4 and X12-X3 (an instance gone back treats a peer as current), each alone against its history, `ProductAgainstModel` | both found: at step 9 and at step 8 | 5 and 5 | 180 each, the budget 60 |

All 217 listed patches still apply.

**Runs before decisions 162 and 163 were merged in**, on SQLite alone, on a machine shared with another engineer's work:

| Run | Result | Seconds | Limit (s) |
|---|---|---|---|
| The set of the faults script with every comparison and no fault (322 histories: the fixed set and the extended seeds) | 322 clean, 321 compared to the end; seed 8160 (`d146-a-peer-registered-in-the-exchange-that-lifts-the-fence`) stops at step 9 | 1,482 | 2,100, its budget 1,800 |
| The whole fuzzing project | 873 passed, none failed, none skipped | 1,659 | 3,600 |
| K22-K4 alone against its history, `ProductAgainstModel` | found at step 9 | 7 | 320, its budget 200 |
| The 23 drawn seeds 110,201 to 110,223, before there was any allowance | 23 clean and compared to the end: none shows a difference of part B | 1,504 | 1,700, its budget 1,500, which ended it |

Of the seeded faults only K22-K4 was run.

**What a survey of fresh seeds shows.** While the model was ahead this place listed the first differences that said no more than that. They are findings now, each of them, in a drawn history as in a fixed one. Of 1,200 drawn seeds run with the model ahead (107,801 to 108,400 and 108,401 to 109,000), six stopped by one: three after step 1, and after step 2a, with the model at decision 168, the same three and three more.

**The six seeds of those 1,200 that stopped**, each traced to its clause; the last three since step 2a alone. What they do now is said under step 2b:

| Seed | Where it stopped | What it is |
|---|---|---|
| 107,933 | step 42, `Report.Alerts` | the model ahead, decision 167 (K-1, the last clause of C-162): A holds B's `Site` row from an earlier pull and has never registered B. It has received B's stream to 3 and pulls from B, whose log of that stream starts at 11. The model raises the alert of pruned history at A and the product none |
| 108,489 | step 142, `Report.Alerts` | the same rule. A#1, fenced as retired in that pull, holds B's row with its four incarnations, has registered no peer and has received B's first stream alone; B's fourth instance, which answers, holds the next one from 9 on |
| 108,949 | step 152, `outcome.PurgesIssued` of a retention run at B | the model ahead since it follows decision 166 (X-3). No part of it follows a change of rule version: the peer is current on both sides, and both run rule version 1. See below |
| 107,861 | step 60, `Report.Alerts` at B#2 | the model ahead, decision 168 (2), at a registration again (K-4). B#2 holds A's stream to 6 and A#1 had pruned it below 13, which A#1 said as the current instance (24). A#2, restored from a backup, took its place with a report that shows the same gap (41). B deregisters A (55) and registers it again (60): A#2's report goes, and the model keeps A#1's word |
| 108,064 | step 148, `Report.Alerts` at A | the same row, at a next report (K-1). B#2 pruned its stream, of which A holds 8 of 19, and said so as the current instance (122); the restored B#3 showed the same gap (137). B is seeded from A after a put-back, and the report of the seeded instance shows none |
| 108,544 | step 99, a convergence point, `outcome differs at action` | the same, inside the convergence point. B has gone back and is replaced by a seed from A, whose report shows no gap. A lacks 4 to 22 of B's first stream, which its writer pruned below 10. The model shows the alert still, so that the harness seeds A as well; the product shows none, and it does not. All the other differences follow from that seed |

The last three were followed past that step, in a scratch copy. With that one alert allowed for at every step from there on, and their convergence points left out, 107,861 and 108,064 are compared to their end and show nothing else. 108,544 agrees at step 99 and on to its next convergence point (149) once the alert is hidden at A in the model; with it hidden the worlds
then part there, since by then both raise it. The product kept an older instance's word only where that instance was known as an older one when it spoke, and took nothing from a report that another replaces: that is what decision 168 (2) had it change. `c163-registered-again-beside-an-older-word-that-the-report-showed-too` and `c163-a-peer-seeded-from-the-site-that-holds-an-older-word` hold the two shapes.

The first two were filed under C-162 without that clause, as a site that lacks the row. In both the site holds it, which the trace of the step shows in its `incarnations`. Run again at the head of step 2a, the first three stop at the same steps by the same lines.

**Not held by any history here:** a site that asks while its peer has it deregistered, and is fenced, and whose next pull is answered and brings nothing. Whether that exchange lifts the fence is open (decision 106), and no fact of these histories expects it to stand or to lift.

**Two deletes with one HLC (seed 108,949), ruled by decision 166.** The harness delivered a forgery at other coordinates of a page's delete (`ForgeStep` "Other") to the instance that wrote it. The instance then holds two delete records of the page with the same HLC: the one of its stream, which the peer has applied, and the forged one,
at a sequence that no peer can ever acknowledge. X-3 asked whether every peer's applied watermark "has passed its latest delete record", and no rule said which of two equal ones that is: the product took the first it holds, and purges the page, and the model took the last. X-3 now says that "each of them is its latest", and that "no applied watermark passes a delete record whose
coordinates are no part of their stream as this site holds it". So nothing may be purged there while the site has a registered peer; the purge comes from the other site. The model followed it first, and the product since step 2b: an ordinary defect, as old as retention, that the seed would have met before part B too. What else differs at that step (the audit event of the purge, the site's HLC and the pairing of
what is then written) follows from it. Nine steps show it alone (12236), and nine more at the site that received the delete (12237), where the product purges too. Ruling F-7 already leaves such a record out of the comparison of sites, because no stream holds its coordinates.

## Decision 158: what an entry of the queue asks for

G-7 says since decision 158 that an entry of the queue for local embedding asks for the vectors of the generation that is its source's lexically active one when they are published. The product took the entry off at any vectors of the source; the model read the generation already. The contract shows the queue (`DerivedDataState.DueForLocalEmbedding`), so a history can hold the sentence. Two do, written from
the rule, the decision and the model before `src` was opened.

| History | The decision's letters | The facts |
|---|---|---|
| `g7-vectors-of-the-generation-before-leave-the-source-due` (12232, 15 steps) | (b), (c) | step 10: one source queued; step 13, B's own vectors of the generation that was active at the pass: 1 due; step 14, those of the one active now: nothing due |
| `g7-vectors-of-the-first-of-two-generations-leave-the-source-due` (12233, 15) | (a) | step 11: one source queued, the second generation active already; step 12, vectors of the first: 1 due; step 13, the next pass: 1 due; step 14, vectors of the second: nothing due |

The counter `G-7 own vectors of a generation not lexically active, the source due` counts such a publication by what stood before it, whatever became of the entry. Its floor is 2. That the entry of another space of the same source stays, which the decision says of each letter, has no history here: both have one space.

**With the same wrong reading in product and model** nothing differs, and the facts alone hold the rule: step 13 of the first history and step 12 of the second give `nothing due` on both sides where `1 due` is wanted. Every other fact stays as it is, step 13 of the second too, since the pass queues the source again.

**The queue is compared at each publication of vectors now.** The oracle compared what a site has derived at the convergence point and at the last step alone. Over the whole fixed set it did not find the fault below: in both histories the last publication takes the entry off in either reading, and the end is the same. So the two sides' queues are compared
at the publishing site after every such step (`Oracle`, "Derived.DueForLocalEmbedding"). That was added once `src` was open; it says nothing of which side is right. A difference in the queue that a raced publication makes, or anything but a publication, is still seen at the end alone.

**G22-G7 is the reading the product had.** It is found by the first of the two histories, at step 13, by that comparison; alone against the second it is found at step 12.

**Three listed patches no longer applied**, and are made again with the same meaning:

| Patch | Why it no longer applied | Found by |
|---|---|---|
| G12-G5 | the product's publication keeps, two lines below the check that the patch takes out, whether the generation is the active one. The patch took out the reading of the active generation with the check; it leaves that reading now | `f153`, as before |
| G13-G7 | the line that the patch takes out stands under the new condition. The patch takes out both | `m68`, as before |
| L2-D5 | it changes product and model alike, and its place in the product is as it was. In the model, the line after its place is the head of the loop over the sites, which decision 160 changed. What it adds is the same | the core seed 148, as before |

**Runs**, each fault alone in a scratch copy over its seeds with the comparisons of its line, a budget of 1,800 s and a limit of 2,100 s, on a machine shared with another run:

| Run | Found by | Seconds |
|---|---|---|
| G22-G7 | `g7-vectors-of-the-generation-before-leave-the-source-due`, step 13, `[product-model] Derived.DueForLocalEmbedding` | 1,492 |
| G12-G5 | `f153`, step 123, `[product-model] outcome.Changes` | 432 |
| G13-G7 | `m68`, step 114, `[product-model] Derived` at `Derived.DueForLocalEmbedding` | 393 |
| L2-D5 | core seed 148, step 56, `[ledger]` the received cursor passed a committed change the instance never stored | 18 |
| none, every comparison | nothing: 322 histories clean and compared to the end | 1,382 |

G22-G7 comes late because its history is the last but one of the set.

## Decision 122, part A, step 3: the seeded faults

Each sentence that part A, decision 153 and decision 155 add to the product has the fault that breaks it, where a history can show it. The histories and the invariant below came first, from the rules alone, and were committed before any place of `src` was opened for the patches; the three named further down were written later.

**The patches that no longer applied** were seventeen of those listed: I17, I18, I19, I23, I25, I3, I42, I7, OF3, T4, I48, I49, K14, K20, K6, K7 and K8. Sixteen are made again, each the same fault, and each was found alone in the history its line names: OF3 by core seed 148, as before, and I25 by `x7`. The line of I25 named `c138-older-instance-answers-first`, which has not found it
since an older instance of the peer gives a restore no mark (decision 146): the restore there waits for its mark, and the report is not asked about. K14 is a little wider than it was: the refusal now stays on the state at every registration, since one place moves it for all of them. **I19-I10 is withdrawn**, its patch with it: "Decision 122, part A, step 2" says why. OF7-X7 was withdrawn in round fifteen, and `faults.txt` says so; OF7b stands for it. Its patch is kept and applies no longer.

**The new faults.** Every one was run alone against the history it names, and was found there. Over the whole set an earlier history may find one first, as `m73` does K32. `[invariant]` is the harness's own count (`RegisteredAgain`): it is read before the two sides are compared, so the faults of the second number are found by it.

| Fault | Rules | What it breaks | Found by | The finding begins with |
|---|---|---|---|---|
| `K23` | K-1, decision 122 | a prune removes the rows and does not write where the log now starts | `c152-put-back-and-pruned-to-its-peers-position-the-site-asks` | `[product-model]` |
| `K24` | K-1, decision 122 | a prune writes where the log now starts in a transaction of its own, after the one that removes the rows | `k1-a-prune-beside-the-export-of-a-seed` | `[product-model]` |
| `K25` | K-1, decision 122 | a prune writes the log start one above the last change it removed | `c152-put-back-and-pruned-to-its-peers-position-the-site-asks` | `[product-model]` |
| `K26` | K-1, decision 122 | a prune writes the log start one below the last change it removed | `c152-put-back-and-pruned-to-its-peers-position-the-site-asks` | `[product-model]` |
| `K27` | K-1, I-10, decision 122 | the log start names the first change that the prune removed, not the last | `c152-put-back-and-pruned-to-its-peers-position-the-site-asks` | `[product-model]` |
| `K28` | K-1, I-10, decision 122 (C-155) | a prune writes a log start for the streams of its own site only | `c155-a-restore-asks-a-peer-that-pruned-its-copy-to-there` | `[product-model]` |
| `K29` | K-1, I-10, decision 122 (C-158) | the load of a seed writes no log start at its starting cursors | `c158-a-seed-of-a-pruned-head-the-seeded-site-asks` | `[product-model]` |
| `K30` | K-1, D-7, decision 122 | a change stored beyond what was received of its stream, as only a forged one is, moves the log start when it is pruned | `k1-a-forged-change-beyond-the-head-moves-no-log-start` | `[product-model]` |
| `I67` | I-10, K-1, decision 122 (C-152) | where no row stands at the sequence, the comparison does not read the log start | `c152-put-back-and-pruned-to-its-peers-position-the-site-asks` | `[product-model]` |
| `I68` | I-10, K-1, decision 122 (C-153) | the comparison takes the change at the log start for the one held at every sequence below it | `c153-put-back-and-pruned-past-its-peers-position` | `[product-model]` |
| `I69` | I-10, decision 122 (C-155) | a peer asked for changes compares the change named only with a row, not with its log start | `c155-a-restore-asks-a-peer-that-pruned-its-copy-to-there` | `[product-model]` |
| `I70` | I-10, decisions 96 and 104 | a peer asked for changes compares nothing with the change the request names | `c155-a-restore-asks-a-peer-that-pruned-its-copy-to-there` | `[product-model]` |
| `I71` | I-10, K-1, decision 122 (C-158) | the export of a seed names no change at a starting cursor whose row the exporter has pruned | `c158-a-seed-of-a-pruned-head-the-exporter-asks` | `[product-model]` |
| `I73` | I-10, K-1, decision 122 (C-157) | a restore whose loaded rows have their last own change pruned asks for its old stream without naming the change its log start names | `c157-the-peer-has-received-one-change-more` | `[product-model]` |
| `I75` | I-10, decisions 94 and 122 (C-156) | a load that is answered does not compare what the answer reports with its log | `c156-backed-up-registered-again-and-restored` | `[product-model]` |
| `I76` | I-10, decisions 97 and 122 | an enabling that is answered does not compare what the answer reports with its log | `i10-an-enabling-meets-the-log-start-alone` | `[product-model]` |
| `I77` | I-10, decisions 97 and 122 | a completion that is answered does not compare what the answer reports with its log | `i10-a-completion-meets-the-log-start-alone` | `[product-model]` |
| `I78` | I-10, decision 122 (C-164) | what an older instance of the peer reports of a retired stream whose incarnation it does not know is not compared | `c164-another-change-of-a-stream-the-older-instance-does-not-know` | `[product-model]` |
| `I79` | I-10, decision 122 (C-164) | another change that an older instance of the peer shows at one sequence raises no alert before the peer's current incarnation has reported | `c164-another-change-of-a-stream-the-older-instance-does-not-know` | `[product-model]` |
| `I80` | I-10, decision 122 (C-164) | what an older instance of the peer has received above the fence raises the alert before the peer's current incarnation has reported | `c164-a-change-above-the-fence-waits-for-the-current-again` | `[product-model]` |
| `K32` | K-4, decisions 122 and 152 (C-165) | a peer is registered again whatever this site has pruned that it had not acknowledged | `c165-the-number-and-no-other` | `[invariant]` |
| `K33` | K-4, decisions 94 and 152 (C-165) | any number at least the count acknowledges the changes pruned | `c165-the-number-and-no-other` | `[invariant]` |
| `K34` | K-4, decision 152 (C-165) | a request that acknowledges the purges is not refused over the changes pruned | `c165-the-number-and-no-other` | `[invariant]` |
| `K35` | K-4, decision 152 (C-165) | a refusal that gives the number of purges does not give that of the changes pruned | `c165-the-number-and-no-other` | `[invariant]` |
| `K36` | K-4, decision 152 (C-165) | what the peer acknowledged to an earlier incarnation of this site counts for nothing, as in K-1 | `c165-a-restored-site-is-asked-above-the-acknowledgement` | `[invariant]` |
| `K37` | K-4, decision 152 (C-165) | only the stream this site writes under is counted, not its retired ones | `c165-a-restored-site-is-asked-above-the-acknowledgement` | `[invariant]` |
| `K38` | K-4, decision 152 (C-165) | an acknowledgement counts at a site that holds no row of the peer's site | `c165-without-the-row-of-the-peers-site` | `[invariant]` |
| `K39` | K-4, decision 152 (C-165) | the acknowledgement of an instance that is no longer the peer's current one counts | `c165-the-instance-that-acknowledged-is-no-longer-current` | `[invariant]` |
| `K40` | K-4, decision 152 | the changes pruned of the peer's own streams are counted with this site's | `c154-both-sites-pruned-to-their-heads` | `[invariant]` |
| `K41` | K-4, decision 152 | the first registration of a site is refused until the changes pruned are acknowledged | `s105422-two-histories-joined-past-a-pruned-stream` | `[invariant]` |
| `K42` | K-4, I-10, decision 122 (C-163, C-164) | a peer registered again keeps what its current incarnation last reported of this site's streams | `c164-nothing-of-another-stream-before-the-current-reports` | `[product-model]` |
| `K44` | K-4, K-1, decision 122 | the row of a peer registered again starts with what the peer had acknowledged before | `c154-both-sites-pruned-to-their-heads` | `[product-model]` |
| `K45` | K-4, K-1, decisions 102 and 122 (C-163) | a registration again drops from where an older instance of the peer serves its own stream | `c163-an-older-instances-word-stands-from-the-registration-on` | `[product-model]` |
| `K46` | K-4, decision 153 (C-196) | a pull refused as deregistered records the fence and the alert though the site has deregistered the peer meanwhile | `c196-a-refusal-as-deregistered-beside-the-deregistration` | `[race] a race` |
| `K47` | K-4, decision 153 (C-196) | the alert of a refusal as not registered is shown of a peer that the site has deregistered | `k4-the-alert-of-a-refusal-as-not-registered-ends-with-the-deregistration` | `[product-model]` |
| `K48` | K-4, decisions 153 and 155 | an enabling refused as deregistered records the fence and the alert on the row of a peer that the site has deregistered meanwhile | `k4-an-enabling-refused-beside-the-deregistration` | `[race] a race` |
| `K49` | K-4, decision 153 | a refusal as deregistered from a peer that the site has deregistered meanwhile is kept on the state, as at a site that holds no row | `k4-an-enabling-refused-beside-the-deregistration` | `[race] a race` |
| `I82` | K-4, I-6, decision 155 | an enabling that finds its peer deregistered meanwhile takes the mark from the answer all the same | `k4-an-enabling-answered-beside-the-deregistration` | `[race] a race` |
| `I85` | K-4, I-6, decision 155 | an enabling that finds its peer deregistered meanwhile stays isolated where the peer refused it as deregistered | `k4-an-enabling-refused-beside-the-deregistration` | `[race] a race` |

K46 and K48 change two places each: the row of a peer that the site has deregistered is read for no fence, and is given none. Either alone keeps the sentence. A refusal as not registered recorded on such a row shows nowhere for the same reason; K47 takes away the place that would show it.

**What the script does not find.** The patches are kept, with a line each in `faults.txt`. I72, I74, I81, K31, I83, I84, K43 and K50 were put into one scratch copy together and run over the whole fixed set by product against model: 320 histories, clean and compared to the end. I86 to I89 the same.

| Fault | The sentence | Why no history shows it | What would |
|---|---|---|---|
| I72 | a seed's starting cursor names the change received there, before the row | a forgery of the harness stands at a place its origin never reaches, so nothing genuine is ever received beside one | a direct test of the product; or a forgery at a place that the origin reaches later, which decision 95 leaves undefined |
| I81 | a row above what was received of its stream is no change held | the same | the same |
| I74 | a fresh adoption names the change at the log start of the isolated instance's stream | the contract shows no cursor's identifier, and no history has an isolated instance prune its own stream before it is enabled afresh | a direct test; or the identifier among what the contract shows of a cursor |
| K31 | the log start never falls | a change that arrives below it is skipped as replayed and leaves no row | a direct test |
| I83, I84 | an enabling that finds its peer deregistered goes on where an older instance answered, or nothing did | left isolated, it looks as if it had ended before the deregistration, which is an order of the two | the suite finds both, in `k4-an-enabling-an-older-instance-answers-beside-the-deregistration` and `k4-an-enabling-unanswered-beside-the-deregistration`, whose facts say that the site opened while the two ran at once. An answer of the current instance (I82) and a refusal (I85) leave another trace, and the script finds them |
| I89 | the enabling's comparison comes before its look at the deregistration | the model has no turn between an enabling's call and its transaction (decision 151) | a direct test, or that turn |
| I86, I87, I88 | a load whose given peer and link name two sites is refused; the site that answers is looked at, not the one pointed at; "no peer left" is asked of the peer meant | a world has two sites | direct tests; a third site in the harness |
| K43 | a first registration clears no report | a restore writes the state it holds after the registration, and a site that registers by hand for the first time has heard none | nothing: the two callers make it idle |
| K50 | a fence of a deregistered peer does not hold | it is the second of two checks (K46, K48) | nothing by itself |

**K-1 held by the harness.** "Of each stream this site holds rows of, the longest prefix of rows each of which every registered peer has acknowledged": the oracle now checks it at every prune that ran by itself, on both sides (`Oracle.CheckPruning`, `RegisteredAgain.NotAcknowledged`), from what the site's row of the peer showed before the run. A row pruned above what the peer had acknowledged to this incarnation, or at an
acknowledgement that no longer counts, is a finding: `K-1 pruned what a registered peer had not acknowledged`. Product against model saw such a prune only where one side made it. A run raced with an exchange is not judged, since the report may have come within it. The counter `K-1 pruned beside a registered peer` has a floor of 1. Two planted tests hold it: five prunes past what
was acknowledged, and one on what a restored site's loaded rows record.

**Correction F's condition** of the seeds of 110,001, that the judged instance is past the change's sequence, has its planted case in `LedgerTests` (`the instance judged below the change`). Without the condition that case alone fails.

**A seed exported in a race** was followed by neither the ledger nor the lineage, so that an instance made from it seemed to have passed changes it never stored. No generator draws one and no history had one. Both take it now from the seed's own starting cursors, wherever in the race the export fell.

**The new histories.**

| History | The sentence |
|---|---|
| `c156-backed-up-registered-again-and-restored` (12218, 12 steps) | C-156: the restore stops before its adoption, by the log start in the backup |
| `i10-an-enabling-meets-the-log-start-alone` (12219, 16) | I-10, "in every comparison of this rule": at an enabling |
| `i10-a-completion-meets-the-log-start-alone` (12220, 15) | the same at a completion |
| `k1-a-prune-beside-the-export-of-a-seed` (12221, 8) | K-1: no state has the pruned rows gone and the log start not written |
| `c165-the-instance-that-acknowledged-is-no-longer-current` (12222, 13) | C-165, K-4: the acknowledgement of an older instance counts for nothing |
| `c196-a-refusal-as-deregistered-beside-the-deregistration`, `-as-not-registered-` (12223, 12224; 11 and 3) | C-196 and decision 153: a pull refused while the site deregisters the peer |
| `k4-the-alert-of-a-refusal-as-not-registered-ends-with-the-deregistration` (12229, 5) | decision 153: the alert recorded before |
| `k4-an-enabling-answered-`, `-unanswered-`, `-refused-beside-the-deregistration`, `k4-an-enabling-an-older-instance-answers-beside-the-deregistration` (12225, 12226, 12227, 12228; 9, 9, 8 and 12) | decision 155, whatever became of the call |
| `c164-another-change-of-a-stream-the-older-instance-does-not-know` (12230, 25) | C-164, I-5: the alert is raised at once. In `c164-another-change-at-one-sequence-does-not-wait` the older instance knows the incarnation |
| `k1-a-forged-change-beyond-the-head-moves-no-log-start` (12231, 9) | K-1: a row beyond the stream's head is no part of the stream |

The last two and `k1-a-prune-beside-the-export-of-a-seed` were written once the patches were, for faults that the histories before them did not find; their sentences are the rules' own, and `src` was open by then. The race of the last has its seed chosen with fault K24 planted, so that the export falls between the two transactions of that fault; another number of transactions in a prune can move it, and the faults script is what would tell.


## Seeds 110,001 to 110,600: fourteen with findings, traced

The hosted survey found 586 clean. In seven seeds the sides differ: five meet a rule that is ruled and not yet built, one is a fault of the product, and one is the model's. In the other seven both sides are alike and right, and the
harness misjudged them in four ways. Those are corrected, each with a history in the fixed set that gave the finding on both sides before. Nothing is allowed for in the seven that differ: they show until the sides are mended.

*Since then* the model is mended for group C (seed 110,502). The hosted survey at the head that holds the mend shows six seeds: 594 are clean and compared to the end, and 110,240 and the five of group A differ at the steps below. Since step 2b of part B of decision 122 those six are clean too and compared to the end.

| Seed | Step | Group | Whose fault | The rule | What is to be done |
|---|---|---|---|---|---|
| 110,286 | 83 | A | not yet built, part B (decision 157) | K-4, I-7, D-10 (C-200) | both sides: open over what waits |
| 110,320 | 59 | A | the same | the same | the same |
| 110,357 | 106 | A | the same | the same | the same |
| 110,376 | 162 | A | the same | the same | the same |
| 110,450 | 126 | A | the same | the same | the same |
| 110,240 | 105 | B | the product's | G-7, decision 78 | the product: an entry leaves the queue for the vectors it asked for only |
| 110,502 | 180 | C | the model's | I-6, decisions 49 and 146 | mended since: an isolated restore keeps no giver of a mark |
| 110,343 | 91 | D | the harness's, the invariant of I-10 | I-10 | corrected |
| 110,230 | 251 | E | the harness's, an excuse | D-10, K-1, I-7 | corrected |
| 110,315 | 135 | F | the harness's, the ledger | I-10, K-1, K-4 | corrected |
| 110,419 | 204 | F | the harness's, the ledger | the same | corrected |
| 110,076 | 232 | F | the harness's, the ledger | the same | corrected |
| 110,227 | 222 | G | the harness's, the convergence point | I-5, I-6, K-4 | corrected; a sentence of the rules is asked for |
| 110,221 | 205 | G | the harness's, the convergence point | the same | the same |

**A, a restore left with no peer over a buffer.** A backup's rows hold the peer deregistered and a change that waits. The restore asks nobody (K-4) and is to open over it. Decision 157 rules that for part B, on both sides; neither has it whole. Where the load runs through, the model opens and the product stays replaying, which is the difference. Smallest, 7 steps: settle;
B's clock two hours ahead; B creates a label; A pulls, and holds it for skew; A deregisters B; a backup of A; a restore of it with rejoin. The same with a change that waits for a missing dependency (11 steps) and with one of an unknown
operation (7 steps). The rest no difference shows. Where the backup is restored isolated and then enabled, both sides stay replaying, and C-200 wants both open. By reading only, the model stays replaying too after a rejoin stopped before its replay, and after one whose refused
adoption is attempted again. At a load over a missing dependency the model does not report the lost history at once.

**B, vectors of another generation.** G-7 takes an entry off the reconciler's queue at "the site's own publication of the vectors the entry asked for". The product takes it off for vectors of any generation of the source. Smallest, 13 steps: a page with two
generations of its revision, the second lexically active; the reconciler runs and asks for the second; the site publishes vectors of the first. The model keeps the entry. With vectors of the second there is no difference. Two orders depart from the letter of the sentence, both with an entry made for the first
generation and the second published after. The first's vectors arrive: the product takes the entry off, the model keeps it. The second's arrive: both sides take it off, though the entry did not ask for them. Both are the architect's to rule.

**C, a mark on an isolated restore.** An isolated restore takes no mark (decision 49). The model clears the mark at such a load and keeps which instance of the peer gave it. Once that instance is known as an older one, the mark counts as pending, and the completion takes one. Smallest, 7 steps:
settle; a backup of B; a seed exported by B; the backup restored isolated, stopped before its replay; A seeded; B pulls from A; B's completion.

**D, the invariant** (`s110343-gone-back-by-another-instance-put-back`). An instance that goes back must have been put back, or be made from one that was: so the invariant said. I-10 has an instance compare "every stream of its own site", so it may go back by a stream that another instance of its site writes, when that one
was put back. The rule sets two conditions, and the harness asks both. It has gone back "where the instance holds another change at the sequence reported": an instance of the peer's site and this one must hold different changes at one sequence that both have received, by a row or at a log start. And "of a stream of its own site that the
instance does not write under, only the peer's current incarnation shows it, as this site knows that incarnation once the report is merged (I-5)": that instance of the peer must write under the incarnation this one knows as current, or a later one it did not know, and must not have shown itself retired before the step. The harness sees the state after a step, not the
exchange that stopped the instance. So what can be hidden, on both sides alike, is a false stop made by something else in the step where the peer's current instance shows a different change too, or one by an instance that learned in that same step that it was retired.

**E, the excuse of a restore kept in replay by lost history** (`s110230-restore-held-the-waiting-change-applied-elsewhere`). A change that waits for the creation of its own entity is itself a change of that entity. Where an older instance held it applied, the harness took it for a holder of what was missing. A change that waits for a missing dependency in the restore's own buffer
no longer counts as one; a change that waits there for skew, or as unknown, still does. And the restore is not excused at all where one of its changes waits though the restore itself has everything it waits for: the rows of it, live or as a tombstone, or its purge (D-2). A creation it has received and does not hold waiting was a holder before and still is. What can be hidden: a restore whose
changes wait for something it neither holds nor was ever sent, where both sides name the wrong thing as missing.

**F, the ledger** (`s110315-parted-below-the-log-start`). A site is put back, writes on, deregisters its peer, prunes past all of that, and registers the peer again. "Below the log start it is pruned history, which does not say that the site has gone back" (I-10). So no GoneBack is raised, and a change from before the
put back that older instances alone hold is owed by no exchange. It is not settled by that: the alert "does not show whether the two histories had parted as well", and "what it alone holds is looked for, and carried over by hand". The ledger leaves it out where all of this holds: its writer lost it at a put back; the instance judged is past its sequence; its holder is neither the writer nor a
newest instance; an instance of the other site that received it raises PrunedHistory naming the writer's site, its position in the stream below everything the writer's log still keeps; the writer pruned past that position while it held its peer deregistered, by age alone (K-4), since with a registered peer it may prune only what was acknowledged (K-1); and the writer had no answered exchange with any
instance of the other site that should have stopped it (since 109,412; with that instance alone before). (Without the condition on the position the ledger also passed over the change of `s100403-written-before-going-back-and-two-after` with its GoneBack hidden, which `LedgerTests` showed.) What can be hidden: a loss of such a change for another reason while that alert stands; a stop that both sides missed in a pull which a restore, a seed or an
enabling made of its own, where the answer left the writer's record of its peer as it was, since no report names those pulls; and a prune past an acknowledgement anywhere else, which nothing here judges (since step 3 of part A the oracle does, at every prune that ran by itself).

**G, the convergence point** (`s110227-restored-below-what-the-peer-knows`). A restore whose rows hold the peer deregistered asks nothing, and takes its adoption from what those rows know and from the site's own clock. Where the peer knows a later adoption, it retires the new instance at the first exchange (I-5, I-8). Another restore of that backup loses in the same way while the site's clock is below that
adoption: in the history B#2 adopts with its clock two hours ahead, and B#3 at the true time. The convergence point repeated the same restore up to four times. It now has the site seeded, which asks the exporter, where an instance it restored is retired in its turn, its loaded rows held the peer deregistered, and the incarnation that retired it was adopted later than its own. Any other is repeated as
before. The same backup also wins once the clock has passed that adoption, or restored isolated with the peer registered before the enabling, which then asks the peer and adopts above (decision 157 names that way out). I-6 says that "the remedy is another restore"; it does not say that one of the same backup, made in the same way, loses while the site's clock is below that adoption.
What can be hidden: an adoption that both sides stamped too low, or rows that both wrongly hold deregistered.

**The histories against a wrong reading.** Each was run in a scratch copy with one wrong reading in the product and in the model alike.

| History | The wrong reading in both sides | The fact that fails | The comparison |
|---|---|---|---|
| `s110343-gone-back-by-another-instance-put-back` | only the stream the instance writes under is compared | 12: B#1 is Open | the ledger finds it |
| `s110315-parted-below-the-log-start` | a report from below the log start shows that the site has gone back | 12: A is GoneBack | finds nothing |
| `s110227-restored-below-what-the-peer-knows` | a load asks a peer its rows hold deregistered | 8: B#3 is in maintenance | the invariant finds it |
| `s110230-restore-held-the-waiting-change-applied-elsewhere` | a restore opens over what its peer holds waiting too, as a seed does | 180: B is Open | finds nothing |

**Plants for the width.** Each was found again after the conditions were narrowed, and passed over before.

| Correction | What is shown falsely | What is found |
|---|---|---|
| D | the instance received nothing of the other's stream, or only the adoption both histories share; it knows a later incarnation of the peer; the peer's instance was retired before | the invariant |
| E | the restore holds the project its change waits for | a restore left replaying |
| F | the alert hidden, or naming another site; the peer registered while the writer prunes; a pull before the prune answered | the change is owed |
| G | the restored rows hold no peer deregistered; the adoption that retired it is earlier than its own | the sites differ at rest, as before |

(D's first and F's first two were found before the narrowing too.) That the judged instance must be past the change's sequence (F) had no test of its own; since step 3 of part A `LedgerTests` has one.

*Runs, on SQLite.* With the narrowed conditions: the fourteen seeds with every comparison, of which the seven alike are clean and compared to the end, and the other seven still differ at the steps above and show nothing else; the first 12 seeds of the known range 107,801, clean and compared to the end; and the whole fuzzing project, which passes. The new history of seed 110,230 raised two
ceilings: its restore stays replaying by lost history, and alone holds the two changes it wrote as it adopted. The rest of both ranges and the seeded faults were not run again.

**A race's turn and the wall clock.** `The_purges_beside_a_deregistration_are_counted_from_it` failed once on a hosted Windows runner: at its eighth seed the race left no fact, and the test read one. A race leaves none only where the history ends at it with a finding: an action threw, a turn took longer than the engine's bound of 10 s, or no schedule of the
model gave the product's race. The runner's finding was not printed, so which it was is inferred. The product's schedule and outcome at the eighth seed are those of the second, which had passed in the same process, and 208 runs of these histories held to one or two processors found nothing, their longest turn 0.2 s. That leaves something outside the history, and the bound is what reads the wall
clock there. One turn held for 12 s in a scratch copy gave the runner's failure line by line. The bound is now the 60 s that the engine gives a race on two threads (`WorldRun.RaceTurnBound`): it decides only whether a race fails, never what happens in it, and a race that does stall is found that much later. With it the same hold passes. The three tests that read a race's facts now fail with what the run
found where there are none, which a hold of 63 s showed.

## Decision 122, part A, step 2: both sides have it

The product keeps where its log of each stream starts, compares it, names the change of a seed's cursors from it, and asks for the number of pruned changes at a registration again. Nothing is excused any more, in a history or in a drawn seed.

**What came out**: both allowances of `KnownDisagreements` (its list is empty), the excuse of one history (`Expectation.Ahead`) and what stood behind it, the two conditions on the model
(`WorldRun.AskedForNothing`, `WorldRun.WrongNumbers`), the two texts of `i10-no-identifier`'s facts, `LogStartAllowanceTests`, and the entry of 105,422 in `KnownFindingTests`, which holds none now.

**The request made first without the number stays**, of both sides. That both refuse alike does not make it idle: it is what tells a pair of sides that both ask from a pair neither of which does. A site that counts nothing takes any
number, the right one among them, and is then in the same state as one that asked for it, so nothing the two sides show would differ. The fixed histories of C-165 show it by facts; in a drawn seed only this request does. Beside it the harness now looks at the other half: a
registration that takes another number than it counts is a finding, whichever side takes it.

**The count after a race (F4).** `RegisteredAgain` took the two actions of a race in the order they are written in. It takes them now in the order the rule gives: a registration or a deregistration first, then the other action. A pull that was answered came after the registration beside it, since the site would have refused it before; a retention beside a deregistration has purged after it only what lies above the deregistration's sequence; and a pull refused as deregistered part-way has still reported if the row says so. `RegisteredAgainTests` holds five cases; of the first four, three failed before the change (the pull that ran first, and
both of the retention), and the fifth was written with the last mend. Two things no instance shows, and the count does not claim them: which of two instances of the peer reported last, where both did in one race at a site that holds no row of the peer's
site; and a report of a new instance whose watermarks are the ones of the instance before. The generator draws no such race, and no fixed history has one.

**The histories.** Each was run with the wrong reading in the product and in the model alike, in a scratch copy, and at least one of its facts failed there. The comparison of the two sides cannot see such a reading; the finding that it did report in most of them is the harness's own (its count, or two sites apart at rest).

| History | Case | The wrong reading in both sides | The fact that fails |
|---|---|---|---|
| `s104362-put-back-and-pruned-to-its-peers-position` (104362, 15) | C-152 | the log start is not compared | 111: A does not stop |
| | | its sequence is one too high; one too low | 107, 108, 110: the log start, and the number asked; 111 |
| `s105422-two-histories-joined-past-a-pruned-stream` (105422, 9) | C-195 | the log start is not compared | 61: A is not replaced, no alert |
| `c152-put-back-and-pruned-to-its-peers-position-the-site-asks`, `-the-peer-asks` (12201, 12202; 11 each) | C-152 | the log start is not compared; one too high; one too low | 10; 8 to 10; 8 to 10 |
| `c153-put-back-and-pruned-past-its-peers-position` (12203, 14) | C-153 | a peer below the log start shows that the site has gone back | 11 to 13: A stops, whichever side asks |
| `c154-both-sites-pruned-to-their-heads` (12204, 14) | C-154 | the log start names the change before the one it lies at | 6, 7, 10, 11, 13: B stops at the first exchange |
| `c155-a-restore-asks-a-peer-that-pruned-its-copy-to-there` (12205, 13), `c155-a-restore-asks-a-peer-that-was-seeded-to-there` (12206, 11) | C-155 | only a site's own streams have a log start | 8 and 6: B shows none of A's stream; 12 and 11: the restore opens |
| `c157-the-peer-has-received-one-change-more` (12207, 15) | C-157 | the cursor of the retired stream names no change where its row was pruned | 14: A#2 does not stop, and takes the label |
| `c158-a-seed-of-a-pruned-head-the-exporter-asks`, `-the-seeded-site-asks` (12208, 12209; 13 each), `i10-no-identifier` | C-158 | a seed names no change where the exporter pruned the row | 9: the log start names none; 12: A does not stop. In `i10-no-identifier` 9 and 11 |
| `c165-the-number-and-no-other` (12210, 14) | C-165 | any number high enough does | 11: one more of the pruned registers B |
| | | the log start one too high; one too low | 8 to 11; 8 to 13 |
| `c165-a-restored-site-is-asked-above-the-acknowledgement` (12211, 13) | C-165 | K-1's reading of the acknowledgement, which counts only under the incarnation that recorded it | 10: 11 is taken |
| | | a retired stream is not counted | 10: 3 is asked for; 11 |
| `c165-without-the-row-of-the-peers-site` (12212, 9) | C-165 | the acknowledgement counts as the peer's row gives it | 7: 1 is taken |
| `c163-an-alert-of-pruned-history-ends-with-the-registration` (12213, 11) | C-163 | the registration keeps what the row had | 9: the alert stands |
| `c163-an-older-instances-word-stands-from-the-registration-on` (12214, 14) | C-163 | the registration clears the older instance's word too | 13: no alert |
| `s108408-nothing-of-another-stream-before-the-current-reports` (108408, 12), `c164-nothing-of-another-stream-before-the-current-reports` (12215, 13) | C-164 | the registration keeps what the peer's current instance had reported | 166: A#1 has taken the purges; 10 |
| `c164-a-change-above-the-fence-waits-for-the-current-again` (12216, 26) | C-164 | the same | 150: the alert before the current one has reported |
| `c164-another-change-at-one-sequence-does-not-wait` (12217, 15) | C-164 | another change at one sequence waits for that report too | 14: no alert |

The three of C-164 and the reductions of 104,362 and 108,408 were written after the places of `src` for the readings above had been opened; their facts are from C-152, C-164 and I-10 and were read off neither. All the others were committed before. 104,362 and 108,408 were reduced against a model with the
wrong reading, since on the mended pair they are clean; as committed they are clean on both sides. The histories of C-164 have the older instance as the one asked in the first and as the one asking in the second and third, not each both ways.

A number stated by hand was wrong once: 5 for the reduction of 104,362, where the harness and both sides have 12. By K-4 they are right. B's report came after the backup that A is put back to, so A knows of no acknowledgement and counts from the first change.

**`RegisterPeerStep.PrunedOff`** gives a number beside the right one on purpose. Both sides have to refuse it.

**No history for "an empty identifier counts as another change", and seeded fault I19-I10 leaves the fuzzer.** Since a seed and a restore name their change from the log start, nothing in the contract brings a side without an identifier to a comparison. With that reading planted in the product alone, the sixteen histories named `i10-`,
`c152-`, `c153-`, `c155-`, `c157-` and `c158-` are clean, their facts too. The product's direct test, with a cursor or a seed that names no change, holds the fault; step 3 took it off the list of the script. `i10-no-identifier` stays, for C-158.

**The generator's shape** (`Family.PrunedPeers`, weight 6): a peer deregistered, what it may lack pruned, and the peer registered again, now and then with a number one below, one above or seven above first, or left to the convergence point. In half of them the site was put back before, with a change its peer has received given up; what it writes around the deregistration
moves its log start past that change or leaves it there; and in one of four a restore comes between. It is drawn from seed 110,001 up alone (`Generator.FirstSeedThatPrunesAndRegisters`), and `GeneratorBoundaryTests` holds the seeds below, 107,801 to 108,400 by the hash of what the hosted run judged.
Two counters, each with a floor of 1: `K-4 a peer not registered again with another number of pruned changes`, and `I-10 a site gone back whose log start names another change than its peer holds there`, which is what the shape is for.
Decision 155's case, an enabling that finds its peer deregistered at its transaction, is not reached: a race is drawn of a write or a pull beside a purge, an expunge or a deletion of conversations, never of an enabling.

Seen on the way and left: about one drawn history in seven (421 of 105,001 to 108,000) has a step whose number is not above the one before it, because a macro that ends by returning a step numbers it before the steps it added. The two sides run the same steps, so nothing is compared wrongly, but a finding "at step 184" can mean two steps. To mend it changes
what every seed draws.

*Runs.* On SQLite. The whole fuzzing project: 801 passed in 1,758 s, none skipped and none failing by design. 104,362, 105,422 and 108,408 in full: clean and compared to the end (206 s). Long seeds, nothing excused: 107,801 to 107,812, twelve clean and compared to the end (1,151 s); the
eight others of the sample of step 1 that register a peer again past pruned changes (107,324, 107,326, 108,057, 108,064, 108,324, 108,401, 108,407, 109,007), eight and eight (487 s); and 110,001 to 110,030, with the new shape, thirty and thirty (2,141 s). In these thirty, counted at the product, 95 registrations again were past pruned
changes, 30 requests with another number were refused, and ten sites went back whose log start alone told it or told it too. The seeded faults were not run: twelve patches, eleven of them listed, no longer apply to this source, which step 3 has to mend.

## Decision 122, part A, step 1: the model ahead of the product

(As it stood in step 1. Every allowance below is out since step 2, above.)

The model has the whole of part A; the product ignores the number of pruned changes, shows no log start and has none of the rule. The product
follows in step 2. Until then the search goes on with the allowances below. In the code each of them says "Taken out by: decision 122, part A, step 2", and so does whatever else goes with that step, the two checks made of the model
alone among it: that one search finds all there is to take out.

**What is allowed for, by name.**

| Name | What it allows | Where | Case | Taken out by |
|---|---|---|---|---|
| `D122A-log-starts-the-product-does-not-write-yet` (`KnownDisagreements.LogStartsOfTheModelAlone`) | the lines of `Replication.LogStarts` that the model shows, at an instance where the product shows none at all | every run | K-1 | decision 122, part A, step 2 |
| `D122A-pruned-changes-the-product-does-not-give-yet` (`KnownDisagreements.PrunedChangesOfTheModelAlone`) | the member `outcome.Refusal.PrunedChanges` of a refusal, only a null of the product's paired with one number of the model's | every run, not in a race | C-165 | decision 122, part A, step 2 |
| `D122A-s100403-stream-parted-at-a-log-start` (`Expectation.Ahead`) | the one alert of a parted stream, as it stands, at an instance where the product's report has no alert | `s100403-written-before-going-back-seeded` alone, in the suite and in the faults script | C-140, by the log start of the instance seeded in the lost one's place | decision 122, part A, step 2 |
| `s105422-two-histories-joined-past-a-pruned-stream` (`KnownFindingTests`, `Parting`) | the model stops as gone back at step 61 and is replaced; the product goes on, and has the two findings it had; ten observations differ there, each named with its instance and the number of lines of each side | that history alone | C-195 | decision 122, part A, step 2: it is then clean and belongs in the fixed set |
| `i10-no-identifier` (`Expectation.Ahead`) | nothing: its facts of the log starts are stated for each side | that history alone | C-158, that a seed names the change | decision 122, part A, step 2: one text for both |
| `LogStartAllowanceTests` | nothing: they hold the first three to what they say | | | decision 122, part A, step 2: the class goes whole. The tests of the harness's own count are in `RegisteredAgainTests` and stay |

What a side does because of a log start is excused nowhere else: a stop, a refusal or an alert of the model alone is a finding, in a drawn seed too. The third row is not of that kind: both sides refuse, for
the purges, and the model says one thing more.

**The number a registration again gives** (K-4, decisions 122 and 152). `RegisteredAgain` counts it for each world from the words of the rule: of each stream of the site's own that it does not
write under, the changes below the lowest row it holds, or all it has received where it holds none; of the one it writes under, those it pruned; each above what the peer's row says it acknowledged; that acknowledgement counts only where the instance that gave it
is still the peer's current one as the site knows it, and where the site holds the row of the peer's site. What no instance shows, the harness keeps itself: which instance of the peer gave
the last report, the last change pruned of the stream the site writes under, and the entities retention purged since the deregistration; a backup carries the three with it. It reads neither the
number a refusal gives nor the log starts. A side that counts another number refuses what it is given, and one that asks where the harness counts none refuses too: a difference where the other side registers, and where both refuse
alike, the sites are left apart at a convergence point. A side that counts none would take any number, so a right one alone would hide it: wherever the harness counts one, the same request is
made first without it, outside the history, and has to be refused with that very count. In step 1 the product passes the number over, so nothing is excused for it, and the first request is made
of the model alone; it is made of both from step 2 on (`WorldRun.AskedForNothing`: the condition on the model is taken out by decision 122, part A, step 2).
Every registration again gives it, by `ConfigurePeerStep`, by `RegisterPeerStep` whatever its word for the purges, and at the convergence point, which gives the number of purges with it where both are asked.
A history built by hand states its number as a literal (`PrunedChanges`) with the reason; a literal that is not the count is a finding, and a fixed history that meets a number without
stating it fails (`Expectation.PastPruned`). No weight of the generator changed, and every seed draws what it drew.

A request with no number of purges, or a wrong one, at a site that has pruned as well is refused by both sides, and the model's refusal gives both numbers and the product's one (C-165). About one long seed in eight
meets that and was compared no further, so the member is allowed for. The comparison then no longer holds the model's number, and the harness does: in every refusal of the model it has to be the
harness's count, or none where it counts none (`WorldRun.WrongNumbers`: that it is held of the model alone is taken out by decision 122, part A, step 2).

**Three wrong counts, found by a review of the step and corrected.** In each the model was right by K-4, and the harness would have called the product wrong in step 2. `RegisteredAgainTests` holds histories whose
number is counted by hand from the rules, six of them for these; the harness failed three of the six before the correction, and the model has the number in each.

| History | Number | The harness before | Why |
|---|---|---|---|
| an acknowledgement given before the row of the peer's site came | 1 | 8 | K-1: the report is kept, and counts once the row has come. The peer acknowledged A's 7 changes; the deregistration is left |
| an acknowledgement at a site without the row of the peer's site | 8 | 8 | K-4: it counts for nothing as long as the row is not there |
| an acknowledgement the row shows to be an older instance's | 8 | 8 | K-1: such a report is dropped when the row comes |
| a request refused for the rule version reports nothing | 8 | 1 | P-9: nothing else of what the request reports is recorded, so the peer's new instance has acknowledged none of A's 7 changes and the deregistration |
| an answer refused for the rule version leaves the report | 1 | 1 | P-9: here the puller refuses, and the responder has recorded the report. The result of the exchange is the same as in the row above; the versions of the two instances tell which refused |
| a rejected change that is the lowest held of a retired stream | 3 | 4 | decision 126, C-167: the rejected change belongs to the stream and is still held. Pruned are the one before it that the peer has not acknowledged, and the 2 of the adoption |

**A fourth, found by a survey of 600 seeds** (107,801 to 108,400), in four of them. K-1 has a watermark "reported on every pull", and a restore, a seed and an enabling replay by pulls of their own, which their report does not
name. The harness heard only of the pulls that are steps, so the acknowledgement stayed with the peer's instance before, which is no longer the current one and counts for nothing. Most histories pull or settle after a
restore, which hides it.

| Seed | The history before the registration | By K-4, and the model | The harness before |
|---|---|---|---|
| 107,949 (step 73) | B pruned 1 to 3 of its stream (10). A was restored and replayed (68): its new instance reported 3. B deregistered A (70) and pruned nothing more | none | 3 |
| 108,031 (67) | B was restored and replayed (58): its new instance reported 37 of A's stream. A deregistered B (60), wrote 38 to 40 and pruned all 40 (66) | 3 | 40 |
| 108,109 (the convergence point, 136) | B pruned 1 to 18 of its stream (31). A was restored and replayed twice (121, 123): its last instance reported 25. B deregistered A (126) | none | 18 |
| 108,226 (the convergence point, 132) | A, a seed, holds none of its retired stream and starts it at 6. B was restored and began its replay (79): its new instance reported 6. A deregistered B (130) | none | 6 |

What differed besides at each of those steps followed from the wrong number. Where the model counts none, the request made first without a number registered the peer there, and the step's own was then refused as invalid; at 108,031 the
model refused the 40. The product takes any number yet.

The harness now looks, after each of those three actions, at what the instances of the peer show: one that has learnt of the new incarnation in the action, or whose row of the peer shows another acknowledgement than before, has
been reported to. A call for the incarnations alone, that of a load or a completion, changes neither, and reports nothing. Six histories more in `RegisteredAgainTests`:

| History | Number | The harness before |
|---|---|---|
| a restore that replays has reported; a seed that replays has reported; a restore enabled later has reported | 2, 2, 2 | 9, 9, 9 |
| a restore that has reported to a site without the row, which comes afterwards | 1 | 8 |
| a restore that only asks has not reported (stopped before its replay, then completed) | 2 | 2 |
| an enabling that pulls nothing reports nothing | 8 | 8 |

One case is still not told: at a site without the row of the peer's site, two restores of the peer from one backup, each reporting the same watermarks by its replay alone, and the row coming then by a pull of the site's own. The
site shows nothing of the second report, so the harness leaves the acknowledgement with the first and counts too many. No seed has shown it.

**The registrations again past pruned changes in the fixed set**, eleven, and one in `PlantTests`. No core seed has one.

| History | Step | Number | Why |
|---|---|---|---|
| `m73` | 43 | 10 | B never pulled: A's 7 changes of its start, the deregistration, and the 2 of the first restore |
| `c142-retired-instance-pruned-its-own-stream` | 15 | 5 | A acknowledged 3 of B's first stream, not the deregistration; and none of the 4 the restored instance pruned |
| `s101596-lost-at-a-put-back-not-pruned` | 11 | 1 | the deregistration |
| `d142-the-alert-ended-by-an-enabling-refused-at-pruned-history` | 8 | 1 | the deregistration |
| `k1-holder-pruned-past-the-cursor`, `s100477-no-seed-from-an-instance-at-pruned-history` | the convergence point | 4 | A never pulled: B's 3 changes of its start and the deregistration |
| `s101245-no-current-instance-left-to-f8-skew` | the convergence point | 1 | the deregistration |
| `s103347-pruned-history-at-the-current-not-the-newest` | the convergence point, four times | 4 | as `k1-holder-pruned-past-the-cursor` |
| `SeedBesideARetiredNewest` (`PlantTests`) | 25 | 10 | as `m73` |

**No wider than they say** (`LogStartAllowanceTests`). Without the first allowance `i10-no-identifier` finds the log starts and nothing else. With it: a cursor wrong on either side, or a peer's
state wrong in the model, in the same observation is found; a log start the product shows is compared, a wrong one and one of two missing; and a log start wrong in the model alone (its
sequence, its change, no change named, none shown) passes the comparison and fails the history's stated fact. The alert of `s100403` is found without its excuse, with another position, and beside another alert.
A history that states 4 or 6 where the number is 5 is found by the harness for each side, and refused by the model.
A model made to ask for nothing there, or for 4, and to take the right number, is found by the request made first (`RegisteredAgainTests`, both).
For the pruned number of a refusal, `k4-acknowledge` with A's log pruned after its retention run, where 8 are counted: without the allowance it finds that member at step 10 and nothing else, with it it is clean to its end.
With it these are found, on either side: a refusal where the other registers, another kind of refusal, another number of purges; and a number that the product gives and that differs. A number wrong in the model alone is found by the harness's count, in
the request made first and in the step's own refusal, also where none was pruned.
The parting of 105,422 passes the ten observations named and no other: with one alert more at the model's A, `KnownFindingTests` finds it. What it passes over is another value in a line that differs anyway; the instances
and their modes, and the alerts of A, are stated for each side.

**`i10-no-identifier` and seeded fault I19-I10.** By the rules the seed of a pruned head names the change there, from the exporter's log start, and the exporter put back holds the row of that same change, so
nothing is concluded and both pulls complete, as before. The model's seeded site shows both log starts (A's stream at 10, B's at 3), and at step 11 they name A's rows. The product's seed still names none, so the fault,
which takes a row for another change where none is named, is found there as before: step 11, "outcome differs at exchange", its patch and its line unchanged. After step 2 no seed of this history names
none, so it finds the fault no longer; the fault then needs a history of its own or goes.

**A sample of drawn seeds**: the 51 long seeds of the rounds before (107,315 to 107,330; eleven of 107,801 to 108,365; 108,401 to 108,412; 109,001 to 109,012, with the fields of P1A-1), kept so that what is new in it is this step's,
and 104,362 and 105,422 in full. Nine of the 53 register a peer again past pruned changes, all by a step and none at a convergence point: 104,362, 107,324, 107,326, 108,057, 108,064, 108,324, 108,401, 108,407 and 109,007.
Before the pruned number of a refusal was allowed for, 44 were clean and compared to the end, and nine stopped comparing where the model does what part A asks:

| Seed | The model | The product | Case |
|---|---|---|---|
| 107,324 (step 22), 107,326 (84), 108,057 (142), 108,064 (118), 108,324 (45), 109,007 (89) | a refusal for the purges gives the number of pruned changes too | it gives the purges alone | C-165 |
| 104,362 (108, then 111) | the same; then A stops as gone back | the purges alone; A goes on | C-165, then C-152 |
| 105,422 (61) | A stops as gone back and is replaced | A goes on, and the sites differ at rest | C-195 |
| 108,408 (166) | A, which has registered B again, takes nothing of its own site's newer stream from an older instance of B before B's current one has reported | A takes it | C-164 |

No difference is of another kind. With the allowance the six of the first row are clean and compared to the end, and 104,362 stops at step 111, where A stops as gone back (C-152). So 50 of the 53 are clean, and three stop, at C-152, C-164 and C-195.

The sample found one fault of the harness's own: at 108,407 a forged change at a sequence far above A's stream, logged there and pruned with the rest, was counted as the last change A had pruned. The request
made first without the number showed it (the model asked for 3). It is corrected, and the seeds 108,401 and 108,407 are clean since.

**What step 2 has to do**, beside building the rule:

- Take out what the search finds. The allowance of the log starts comes out first, at the start of the work and not at its end (**F5**). In a drawn seed nothing else compares the log starts: with every one the model shows made five too
  high, three seeds ran clean to the end. In step 1 the facts of two histories hold them, and that is enough; in step 2 the allowance would excuse a product that shows none at one instance, having lost them all.
- Give the harness's count the order in which the two actions of a race ran, or keep such races out (**F4**). `RegisteredAgain` takes them in the order the race is written in, whichever ran first; with a pull beside
  a registration the count was wrong in 3 of 8 seeds. The generator draws no such race and no fixed history has one: a race drawn is a write or a pull beside a purge.
- Give seeded fault I19-I10 a history of its own, or take it out (above).

*Runs.* The whole fuzzing project passed at the end of the step, 762 tests in 1,365 s. The set of the faults script (281 histories) was clean but for `s100403-written-before-going-back-seeded`, before that had its excuse. I19-I10 was found with its patch in a scratch copy; the other
seeded faults were not run. The 53 seeds took 3,096 s, before the correction of the count; the nine that register again past pruned changes ran again after it, seven of them once more with the allowance as committed (400 s).
After the three counts were corrected: the eight fixed histories that state a number are clean, with the numbers they had; of the nine seeds eight are clean and compared to the end, and 104,362 stops at step 111 as before
(488 s); and the whole project passes, 769 tests in 1,452 s.
After the fourth: its four seeds are clean and compared to the end, the nine are as before (the thirteen in 628 s), and the whole project passes, 775 tests in 1,293 s.

## The rules of decision 149

The model, the product and the simulator each changed for one of its three rulings. Nothing is allowed for: the fixed set as it was is clean on the three together, and compared to its end.

### What the three changes altered in the races

The eleven fixed histories that hold a race, and the four core seeds that draw one, were run before the changes and after them, the fuzzer the same. No history and no seed changed its result.

| History | What became of its race |
|---|---|
| `d147-a-pull-under-way-when-another-finds-its-instance-gone-back` | the model's pull that finds the instance gone back at its handshake takes one turn less; the same outcome and state, after the same number of schedules |
| `d147-gone-back-after-the-last-batch-of-another-pull` | the same turn less, so that the race has fewer orders; the model's outcome and state are found after one schedule fewer |
| `d147-a-later-request-of-a-pull-refused`, `r1-a-race-whose-outcome-and-then-whose-state-want-another-schedule` | the model's pull takes one turn less in those schedules that the search tries in which it is refused at its handshake; the same schedule is taken in the end |
| `d146-a-mark-pending-again-while-a-completion-is-under-way` | the simulator conducts its pull, a handshake, and now takes a turn before that pull's end, for product and model alike; the same outcome and state |
| Seed 100013 | the model's pull, refused at its handshake in both repetitions, takes one turn less; the same result. The turn that the section below says it takes is gone again |
| `x7`, `x7b`, `n61`, `m42-race`, `race-1089`, `s101429-...`, seed 124 | nothing |
| Seeds 16 and 50 | nothing: their race is skipped, as before |

### The histories

Sixteen, each clean and compared to its end, and each held by facts. For each a copy with two of its steps exchanged was run too, and a fact fails in each; the second table says which.

| History | What it holds |
|---|---|
| `d149-a-pull-refused-by-its-peer-and-then-gone-back`, `d149-a-pull-refused-for-the-rule-version-and-then-gone-back` | (1): A's pull is refused by B#2, or refuses B#2's answer itself for the rule version. Beside it A asks the older B#1, and is found gone back once the refusal is recorded. The refusal is the pull's answer |
| `d149-gone-back-before-its-peers-refusal-arrives`, `d149-gone-back-before-it-refuses-an-answer-for-the-rule-version` | the same races in another order: A is found gone back while the answer that it would be refused by, or would refuse, is under way, and the peer is out of reach |
| `d149-a-pull-refused-by-its-peer-and-then-stopped` | (1): the other pull stops A, a seed, at pruned history |
| `d149-a-restore-without-the-peers-row-whose-giver-is-lost-is-made-again` | (2): the only instance of the peer gives the mark and is lost. The restore waits, though a degraded opening is acknowledged; made again, it opens degraded |
| `d149-a-restore-without-the-peers-row-is-made-again-as-it-stands`, `d149-a-restore-whose-giver-is-lost-is-made-again-as-it-stands` | (2), without and with the row: a backup of the site as it stands, restored, opens degraded and holds the label that the lost instance had handed over |
| `d149-a-restore-whose-giver-is-lost-goes-on-with-the-peers-new-instance` | (2): the peer is restored, its new instance gives a mark that does not reach what is lost, and the restore opens |
| `d149-a-seed-whose-exporter-is-lost-is-loaded-again`, `d149-a-seed-whose-exporter-is-lost-goes-on-from-a-backup-as-it-stands` | (2), of a seed: loaded again it opens, without what was handed over; from a backup as it stands it opens degraded, and holds it |
| `d149-a-seed-told-at-its-load-of-what-its-exporter-has-pruned`, `d149-a-seed-told-so-by-an-older-exporter` | (3): the seed adopts, a completion answers that it replays, and the first handshake stops it |
| `d149-a-seed-adopted-by-one-of-two-completions` | (3): the seed's adoption is refused for its clock, the exporter prunes, the clock is put right, and two completions ask beside each other. One adopts; the answer to the other does not stop the seed, nor does a later completion. The first handshake does |
| `d149-a-completion-beside-the-pruning-of-what-its-restore-lacks` | (3), of a restore: the peer prunes once it has answered the completion. The restore takes its mark and replays, and the next handshake stops it. A whole pull after that asks nobody, and is answered as out of reach and not as completed (I-9) |
| `d149-two-completions-of-a-restore-whose-peer-has-pruned` | (3), of a restore: both completions ask while the mark is pending, and both answer pruned history. No mark is taken |

| History (`d149-` left out) | Exchanged | Facts that fail, by step |
|---|---|---|
| `a-pull-refused-by-its-peer-and-then-gone-back` | B deregisters A (11), and the race (14) | 14 |
| `a-pull-refused-for-the-rule-version-and-then-gone-back` | A's build (11), and the race (14) | 14 |
| `gone-back-before-its-peers-refusal-arrives` | B deregisters A (11), and the race (14) | 14 |
| `gone-back-before-it-refuses-an-answer-for-the-rule-version` | A's build (11), and the race (14) | 14 |
| `a-pull-refused-by-its-peer-and-then-stopped` | the older B#1 prunes (12), and the race (17) | 17 |
| `a-restore-without-the-peers-row-whose-giver-is-lost-is-made-again` | the restore (11), and the giver is lost (12) | 11, 13 |
| `a-restore-without-the-peers-row-is-made-again-as-it-stands` | the pull that hands over the label (15), and the giver is lost for good (16) | 17, 19 |
| `a-restore-whose-giver-is-lost-is-made-again-as-it-stands` | the same pull (15), and the backup (18) | 17, 19 |
| `a-restore-whose-giver-is-lost-goes-on-with-the-peers-new-instance` | the peer's restore (18), and the handshake (19) | 19, 20 |
| `a-seed-whose-exporter-is-lost-is-loaded-again` | the pull (7), and the exporter is lost (8) | 9 |
| `a-seed-whose-exporter-is-lost-goes-on-from-a-backup-as-it-stands` | the pull (7), and the backup (10) | 9, 11 |
| `a-seed-told-at-its-load-of-what-its-exporter-has-pruned` | the pruning (7), and the load (8) | 8 |
| `a-seed-told-so-by-an-older-exporter` | the pruning (11), and the load (12) | 12 |
| `a-seed-adopted-by-one-of-two-completions` | the pruning (15), and the race (19) | 19 |
| `a-completion-beside-the-pruning-of-what-its-restore-lacks` | the race (13), and the handshake (14); also the handshake, and the whole pull (15) | 13, 14, 15; 14, 15 |
| `two-completions-of-a-restore-whose-peer-has-pruned` | the pruning (11), and the race (14) | 11, 14 |

**Two of them passed at first without what they are named for.** A review found it. In `d149-gone-back-before-its-peers-refusal-arrives` nothing said that anybody refused A: with the deregistration left out, every fact held. And both of the two that go back first held them too where A's pull began after A had stopped, with no
answer under way, which race seeds 1 and 2 give. The fact of a race of two pulls now says whether both were under way at once, as that of two completions does, and the first says beside the race that B has deregistered A. With step 11 left out a fact fails at step 14 in each of the two, and at race seed 1 as well. A build
that the older B#1 was given in the two histories of the rule version is gone: what B#1 answers is compared with A's log before its rule version is judged (P-9), so that it changed nothing.

The four that were changed were run with the wrong reading that each is there to shut out in product and model alike (the rule below). In each the comparison is clean, and a fact fails.

| History | The reading, in both sides | Fact that fails |
|---|---|---|
| `d149-gone-back-before-its-peers-refusal-arrives` | a refusal that arrives once the instance has gone back is still the pull's answer | 14: "RefusedDeregistered" for "Unreachable" |
| `d149-gone-back-before-it-refuses-an-answer-for-the-rule-version` | an instance that has gone back still refuses an answer for its rule version | 14: "RefusedRuleVersion" for "Unreachable" |
| `d149-a-pull-refused-for-the-rule-version-and-then-gone-back`; `d149-a-pull-refused-by-its-peer-and-then-gone-back` with it, unchanged | a pull that was refused at its handshake answers by how its instance stands at its end | 14: "Unreachable" for the refusal, and the counter |
| `d149-a-completion-beside-the-pruning-of-what-its-restore-lacks` | a whole pull of a restore that had stopped at pruned history before is completed | 15: "Completed" for "Unreachable" |

The first two show also that the answer is under way in these two races: the readings change nothing where A asks nobody. With the step left out that makes its situation, a fact fails in each: 11 in the first three, and in the last the handshake that stops the restore (14).

*Two counters have a floor*, each held by two of these. *A pull refused at its handshake beside the exchange that finds its instance gone back* can be met by no generated history, whatever its seed: both actions of its race are pulls, and the second action of every race that the generator draws is an expunge or a purge
(`DrawRace`, and the two shapes that hold a race). *A seed adopted though a running instance of its exporter's site has pruned what the seed needs next* could be met and is not, by no core seed and by none of the 51 long ones; `m77`, a fixed history from before, meets it too. It wants a seed exported, a write at the
exporter after it, received and acknowledged by the other site, then the minimum age, the exporter's pruning, and only then the load of that seed, with nothing between that replaces the exporter or exports again. The generator draws each of these steps, and no macro of it puts them in that order.

To reach these places the generator would need a race of two pulls, or of two completions, of one instance; a macro that puts a site back beside an older instance of its peer; and a macro of the seed's sequence. That is work of its own and not part of this round. Until then these rulings rest on the histories above.

*A seed refused for the clock* wants a machine that runs behind. The simulated operating system says of itself that it is synchronised, so that a machine that runs ahead is believed at a load. A forged page uses up the logical counter of the last HLC in the seed, and the machine is so far behind that this
HLC is still the highest: no stamp can be given until the clock is put right.

**What no race holds.** Two completions of a restore ask while its mark is pending, the first takes the mark, the peer then prunes what the restore lacks below it, and the second is answered. That is three actions beside each other. A race of the fuzzer has two, as one of the specification tests has: it is
a `RaceStep` of a first and a second step, and what an interruption adds to an action is not run in a race. A completion that finds a mark standing when it begins asks nobody, so that the two cannot be taken one after the other either. A start beside a completion cannot be had through the contract, where one instance runs or does not: it would have to
run for the one and be stopped for the other. The last two histories of the first table are the halves of the situation.

*Decision 150's first row asks for such a history, and it is not here.* A writes a change after its backup and B receives it. A is restored rejoining with nobody in reach, and two completions ask. The first answered takes the mark, above the fence that A knows for its own old stream; B prunes the change; the second answer finds the mark
standing, and the restore stops there. It was built on a copy, to say what it needs:

- *A third action.* One of the two of a race has to be able to do two things in order: a completion, and then the pruning. The scheduler of a race stays as it is, and so do its schedules of F and S. New are an action of the simulator that performs two actions one after the other, and a step of the fuzzer that builds it.
- *A turn in the model.* The model's completion sees that its mark is pending and has its peer's answer in one turn, so that nothing can take the mark and prune between the two. The product has turns there. Without a turn in the model the product stops the restore as the decision says, and the fuzzer reports an outcome that the model
  has in none of its ten orders. With one, a turn before the completion's call, the history is clean at each of the three race seeds of the first 47 at which the product gets there, and its fact holds: the one completion stops at pruned history, beside the other that replays.
- *That turn is a change to every race of a completion*, whose schedules at a given seed become others. The histories of decisions 146 to 149 were run with it and stay clean with their facts; nothing else was.

Both the action and the turn lie in the simulator and the model, outside the fuzzer's project, so that they are to be decided and not taken along here. *The comparison would not find I64 even then.* With that fault in, both completions replay, which the model has in another order of the same race; the comparison accepts that order, and
finds nothing to the end of the history. The fact at the race fails. So the history would rest on its fact.

### Runs

SQLite only, on a machine shared with other work.

| Run | Result | Time |
|---|---|---|
| Whole project on the three changes, the fuzzer as it was | 704 tests, all passed | 1,614 s |
| The eleven race histories, before the changes and after | 11 and 11 clean, compared to the end | 78 s, 82 s |
| The four core seeds that draw a race, as the fixed set draws them, before and after | 4 and 4 clean, compared to the end | 117 s, 124 s |
| Whole project with the new histories, as committed | 736 tests, all passed; the one known finding found as recorded | 1,131 s |
| The 51 long seeds of the rounds before | 51 clean, 51 compared to the end | 2,491 s |
| After the review's mends: whole project | 736 tests, all passed | 1,663 s |
| After the review's mends: the same 51 long seeds | 51 clean, 51 compared to the end | 3,523 s |

### Seeded faults

Each was tried alone in a scratch copy, against the histories that should find it and no others, and taken off again. The patches and their lines are no part of this change, as before.

| Fault | What it breaks | Found by |
|---|---|---|
| `I66-I9-a-refused-handshake-is-answered-by-a-plain-read-of-how-the-instance-stands` | I-9, decision 149 (1): a pull whose handshake was not completed answers by how its instance stands, so that one of a restore already stopped at pruned history, which asked nobody, is completed | `d149-a-completion-beside-the-pruning-of-what-its-restore-lacks`, step 15 |
| `I63-I7-a-seed-is-checked-on-the-answer-that-finds-it-adopted` | I-7, decision 149 (3): the answer to a completion that finds the seed adopted meanwhile stops it for what its exporter has pruned | `d149-a-seed-adopted-by-one-of-two-completions`, step 19: an outcome that none of the model's 6 orders has |

**Found by the suite, and not by the comparison**: *a refused handshake is answered by how the instance stands* (I65). The pull asks in a transaction of its own, after the refusal, whether the instance has gone back, and then answers out of reach. That is what it would answer had the instance gone back
first, with the same state, and the model has that schedule. So the faults script, which reads the comparison alone, would not find it. `A_fixed_history_reaches_what_it_was_built_for` does: with the fault in, the facts at step 14 of the first two histories say "pull Unreachable" on the product's side for
the refusal, and their counter falls to nought. As with I59, that rests on the order of the race.

Whoever gives either of these two histories another race seed runs I65 against it again. The first finds it at its own seed, 10, and not at seeds 3 and 4, where the turn that the fault adds follows at once upon the refusal.

*The same with a plain read* (I66) was first reported here as found by nothing. No race shows it: the read begins no transaction, so that nothing comes between the refusal and the read, and with the fault in, the product took the same turns as without it at each of twenty-four race seeds. It needs no race. A restore that has
stopped at pruned history before its pull asks nobody, and the fault answers that this pull is completed. The history in the table has that pull now, and the comparison finds it.

**Not found**: *a restore is not checked on an
answer that finds its mark standing* (I64), which wants the three actions above, and which only a fact would find even with them. The two histories of a restore, and `d146-a-mark-pending-again-while-a-completion-is-under-way`, are clean with it.

### What the fuzzer's engineer may read, and when

Before the rest, when a history is finished:

**A new history is not finished until it has been run with the same wrong reading in both sides, and a fact has failed.** The wrong reading is the one that the history is there to shut out, put into the product and into the model by hand, each in its own words. The comparison is then clean at that step, or it proves nothing. If no fact
fails, the history leans on the comparison: give it a fact, or say in the document that it has none and why. The document names the reading that was tried and the fact that failed.

A history is also run with the step that makes its situation left out, and a fact has to fail there too.

For this the place in `src` and in the model where the reading lives may be opened, once the history is committed. The change is undone after, and the place is listed in the hand-back. The hand-built histories from before decision 149 have not all had this check; they get it in a round of their own.

The rule for a round that follows the product, in order:

1. Histories, facts, counters and floors come from the rules, the decisions and the model alone. They are written and committed before anything under 2 or 3 is done.
2. For a seeded fault, the smallest place of `src` that the patch touches may then be read, and nothing else of `src`.
3. To say whose a difference between product and model is, both sides may be read at the place of the difference, once the history that shows it is committed.
4. Never the product's tests, never what a specification test expects as a source for a history, never the review files.
5. The engineer changes the fuzzer, this document, and patches in a scratch folder. It finds and does not mend.

The hand-back lists every file of `src` that was opened, and why. Earlier rounds worked under a narrower sentence, that the only product text to be seen is what a patch itself shows. It could not be kept: a patch cannot be written without reading the place it changes, and places in `src` were read for patches
and to trace differences, more of them than the smallest.

## The model's turn at the end of a pull, and decision 148 (6)

**The model's fault of the round before is mended**, and `d147-gone-back-after-the-last-batch-of-another-pull` is in the fixed set, clean and compared to its end. The model now takes a turn between the last step of a whole pull and its end, whichever step was the
last. One known finding is left, `s105422-...` (decision 122).

**With the turn alone the history was still found, and that was the harness's doing.** The outcome came at the 14th of the model's schedules. The state after it differed: in that schedule the older B#1 was asked once A knew of B#2, and so learned that it is retired, which it did
not in the product's. The model has the product's state too, under another order. But the search for a state stopped after 24 seeds, whatever orders they gave, where the search for an outcome tries every distinct order there is, 210 here. Both searches now go through
the orders in the same way (`RaceOrders.cs`), and the state is found at the 44th schedule. With that:

- *The points of an action are the most that a schedule has shown.* They were read from the first schedule alone. A pull that finds its instance gone back at once ends after one turn, so that the search could take five orders for all there are.
- *Up to 924 distinct orders are each tried*, six turns against six; it was 252, five against five. A whole pull takes one turn more, which would have left out races that were tried in full.
- The finding of a race's state says how many distinct orders were tried, as that of an outcome does.
- *The searches of one history take 180 s together at most*, 24 schedules each at least. A schedule of a long history can take 2.5 s, so that 924 of them take 38 minutes, more than the 2,100 s after which the faults script kills a run and loses its report. That limit leaves 300 s for the history
  under way when the budget is spent. A finding written before the search began would have saved the report and not the time, and would have had to be taken back where the search succeeds. The finding of a search that ran out of time says so: it may be a false one, and is to be looked at alone.
- *The number of orders is counted to a most*, 2,147,483,647, and is then followed by "or more". Two repetitions of 20 and 40 turns, say, came to a number below nought, and the search ended at once as if it had tried all.

A known limit: the search for a state runs the repetitions of a race together, so that their orders multiply. Two repetitions of six turns and three have 7,056, past the 924, and the search stops after 24 schedules as it did before. That can only be a false finding, never a difference let through. Of
the fixed set `race-1089` is such a race, its orders past the 924 too, and is settled at the fifth schedule.

Sixty other seeds each of the race of two whole pulls and of the race of a whole pull with a deregistration, run beside this and not kept, were all clean. Three of the 120 found the product's state after more than 24 schedules (29, 40 and 112), and would have been reported for nothing.

**What the turn changed in the races.** The eleven fixed histories that hold a race were run on the model without the turn and with it, everything else the same, and so were the two core seeds that run one.

| History | What became of its race |
|---|---|
| `d147-gone-back-after-the-last-batch-of-another-pull` | no outcome in all of its 56 orders before; the outcome at the 14th schedule now, and the state at the 44th |
| `x7`, `x7b`, `d147-a-pull-under-way-when-another-finds-its-instance-gone-back`, `d147-a-later-request-of-a-pull-refused`, `r1-a-race-whose-outcome-and-then-whose-state-want-another-schedule` | the model's whole pull takes one turn more; the same outcome and state, after the same number of schedules |
| `n61`, `m42-race`, `race-1089`, `s101429-...`, `d146-a-mark-pending-again-while-a-completion-is-under-way` | nothing: they race no whole pull. The pull of `race-1089` is one that the harness conducts, and that of the last a handshake |
| Seed 100013 | the model's pull takes one turn more; the same result. It is refused at its handshake, in both repetitions |
| Seed 124 | nothing: it races no pull |

So the fixed histories test the turn, and the core seeds do not. As the fixed set draws them, seeds 16 and 50 hold a race that is skipped, since what it would act on was never made, and no other core or extended seed holds one. This table named 135 and 136 too at first, and ran all six with the
generator's own weights, which draw other histories.

**Decision 148 (6): the acknowledgement counts only with a load that rejoins.** Product and model moved together, so nothing is allowed for. Two counters see it, at every command, those of a convergence point among them: an enabling that goes on after an isolated load
given the acknowledgement, and a completion after it that goes on replaying and shows no mark. The second counts a completion whose mark was pending when it began, and also one that found a mark standing and saw it become pending; it does not say that the acknowledgement would have opened the site.

Restored isolated with the acknowledgement and enabled after, by a step or by a convergence point, each compared to its end: nine fixed histories that were there before (`n61`, `m65`, `m90`, `f151`, `k1-holder-pruned-past-the-cursor`, `s100403-...`, `s100477-...`, `s101259-...` and
`s105382-...`) and the core seeds 50, 136 and 148. Of the 51 long seeds, 108064, 108407, 108412, 109001 and 109008 do so, compared to the end too. None comes
to a completion that the acknowledgement would have opened: the counter stays at nought in all of them, and with the fault below in, the nine histories and the three seeds are clean. So the ruling has two histories:

- `d148-the-acknowledgement-of-an-isolated-load-opens-no-pending-mark`: enabled on an older instance's answer, whose mark is pending again once the current one has answered. Nobody answers the completion, and the site replays.
  `d146-a-degraded-opening-once-the-mark-is-pending-again` is the same of a restore that rejoined, and opens degraded.
- `d148-the-acknowledgement-of-an-isolated-load-opens-no-standing-mark`: the other place (I-10). The restore holds no row of its peer's site when the current instance gives the mark, so that no report of it counts; the mark is reached, and only an older instance has answered since. Held by its facts, which say of both pulls that they are completed and what they brought. Without them the history proved nothing:
  with its steps 13 and 14 exchanged the older instance does not answer, the completion waits whatever was acknowledged, and all was as expected with the fault in as well. Exchanged so, the fact at step 14 fails now.

### Runs

SQLite only.

| Run | Result | Time |
|---|---|---|
| The eleven race histories, the model without the turn; with it; with it and both searches over every order | 10, 10 and 11 clean | 79 s, 78 s, 78 s |
| Whole project, as committed | 694 tests, all passed; the one known finding found as recorded | 1,068 s |
| The 51 long seeds of the round before | 51 clean, 51 compared to the end | 2,433 s |
| The 17 core and extended seeds as the fixed set draws them, for the races and the restores above | 17 clean, 17 compared to the end | 402 s |
| Whole project, with the search's two bounds and the facts of the pulls | 704 tests, all passed | 1,085 s |

### Seeded faults

The patches and their lines are no part of this change, as before.

| Fault | What it breaks | Found by |
|---|---|---|
| `I62-I6-an-isolated-loads-acknowledgement-is-kept` | I-6, decision 148 (6): the acknowledgement given with a load that does not rejoin is recorded | both d148 histories, steps 14 and 16 |

**Not found**: *a pull is answered as completed at an instance gone back* (I59) by the comparison, tried again now that the model takes the turn. With the fault the product's pull has brought everything, and is completed. A pull that ended just before the other found the instance gone back answers the same and leaves the
same state, and that is a schedule the model has. So the known finding's history is clean with the fault in, and so are 60 other seeds of the same race. No history can show it to the comparison, which is all that the faults script reads: a pull that still has something to ask for finds the peer out of reach by the step that asks.
**The suite finds it all the same.** With the fault in, `A_fixed_history_reaches_what_it_was_built_for` fails for `d147-gone-back-after-the-last-batch-of-another-pull`: its fact at step 14 is "pull Completed with 4" on both sides, for "pull Unreachable with 4", and its counter falls to nought. That
rests on the order of the race at seed 17, where the product's pull ends after the other found the instance gone back. I-9 allows both answers, so that the fact can also fail with nothing wrong, if the product's number of transactions changes. It is then to be read against the order of the race and
given another seed, not simply rewritten.
`StoppedInstanceTests.A_pull_that_had_nothing_left_to_ask_for_answers_by_how_its_instance_stands` holds it, by reading.

### Two older faults that decision 146 hid

`I9-I7-a-restore-reads-only-a-credited-handshake` and `I29-I7-an-older-instances-pruned-stream-not-asked-for-stops-a-restore` were found by nothing on the product that follows decisions 146 and 147. Their patches apply, and the histories their lines named still reach the check: at
`i7-older-instance-shows-the-peers-own-stream-pruned`, step 13, and `i7-older-instance-pruned-a-stream-not-asked-for`, step 12, a restore from a backup hears an instance that it knows for an older one. Since decision 146 (1) the check passes such an instance over before it looks at any stream. What I9 leaves
out would do nothing there, and what I29 changes is not come to. With either fault in, both sides go on with the restore, as they should. A probe in a scratch copy showed it, one line written at each of the places the patches touch.

**A seed is the exception**, and the rule stands there: what an older instance has pruned stops a seed where the stream is one that it is asked for (decision 148 (4)), and only there. No history had a seed whose exporter is an older instance and prunes something the mark asks for between the load and a
handshake. Two have it now, and find both faults, whose patches are as they were:

| Fault | Found by | What differs |
|---|---|---|
| I9 | `d148-what-an-older-exporter-has-pruned-of-its-own-stream-stops-its-seed`, step 15 | the model stops the seed at pruned history, the product goes on |
| I29 | `d148-what-an-older-exporter-has-pruned-and-is-not-asked-for-stops-no-seed`, step 15 | the product stops the seed, the model takes the change from the current instance and opens |

Each is clean and compared to its end without a fault, and each finds the one fault only. Such a seed takes its mark at its load, so the exporter has to answer that call and to prune after it; with the exporter out of reach the mark is what the seed itself carries, and nothing is wanted. A seed exported
before B#2 was restored also lacks what B#2 wrote at its adoption, which B#1 has pruned as well and may be asked for; so the second history exports after it, and the label alone is pruned beyond the seed.

The whole fuzzing project with them: 698 tests, all passed, 1,287 s, on SQLite and a shared machine. Neither fault was run against the whole fixed set again, nor through the faults script.

## The product follows decisions 146 and 147

**Nothing is allowed for any more.** `ModelAhead.cs`, its tests and every use of it are gone, and the facts it listed are the histories' own. With that alone, over the whole fixed set, product and model
differed nowhere. Five tests failed, none of them for a difference: two for the known finding, moved in and without its entry yet, and three for counters that decision 146 leaves unreached (below).

`d146-a-pull-that-stops-its-puller-while-it-wants-chunks` is in the fixed set, clean. Two known findings are left: `s105422-...` (decision 122), and one of this round, the model's (mended since, the section above).

**The finding: a pull whose instance is found gone back after its last batch** (`d147-gone-back-after-the-last-batch-of-another-pull`, in `KnownFindingTests` until the model was mended, and in the fixed set since). Two pulls of one site run beside each other, each whole. The first has brought all there is when the second
finds the instance gone back. Decision 147 (3), I-9, answers a pull by how its instance stands when it ends, so the first finds the peer out of reach. **The product does so and is right.** The model has the same rule (`AsTheInstanceStands`) and answers so wherever it
can come to that state; but where no chunk set is wanted it takes no turn between its last batch and its end, so that nothing can come between, and none of its 56 schedules has the product's outcome. No product code is to change for it. What ends it is a turn there in the reference model
(`ReferenceHost.PullEverything`), which this round may not touch; the history then belongs in the fixed set.

**What the two decisions rule and the histories did not meet.** The first seven have a counter with a floor (`StoppedAndOlder.cs`); the others are held by their facts. Each history is compared to its end.

| Situation | Clause | Held by |
|---|---|---|
| An enabling that a known older instance alone answers. The site stays open isolated and records nothing; once the current instance is in reach the enabling goes on | 146 (1), I-6 | `d146-an-enabling-an-older-instance-alone-answers` |
| A mark given by an older instance, reached, and pending again once a pull's handshake shows whose it was: a completion then opens nothing, and the current instance gives the mark. The mark of a load's call, of an enabling, of a completion | 146 (1), C-193 | `d146-the-mark-of-an-older-instance-pending-again`, `...-after-an-enabling`, `...-after-a-completion` |
| A restore that a known older instance does not stop by what it has pruned: at its load, at a completion and at a pull | 146 (1), I-7 | `d146-what-an-older-instance-has-pruned-stops-no-restore` |
| A pull that stops its restore at pruned history, answered as completed: with changes left behind; with a chunk set left behind | 147 (3), C-194 | `d147-a-pull-completed-at-the-stop-with-changes-left-behind`; `d146-a-pull-that-stops-its-puller-while-it-wants-chunks` |
| A pull under way at an instance that a second pull finds gone back: out of reach, with the changes it had brought | 147 (3), I-10 | `d147-a-pull-under-way-when-another-finds-its-instance-gone-back`, a race |
| A pull whose later request is refused | 147 (3), K-4 | `d147-a-later-request-of-a-pull-refused`, a race |
| A restore that opens degraded once its mark is pending again, and shows none | 146 (1), I-6 | `d146-a-degraded-opening-once-the-mark-is-pending-again` |
| A completion that found a mark standing and asked nobody, the mark pending by its open check: it does not open degraded | 146 (1), I-6 | `d146-a-mark-pending-again-while-a-completion-is-under-way`, a race |
| What the current instance has pruned stops a restore whose standing mark is an older one's, though that mark asks for none of it | 146 (1), I-7 | `d146-the-current-instance-has-pruned-what-an-older-mark-leaves-out` |
| A judging of the buffer left out by the stop at pruned history, the pull completed | 146 (6), X-4 | `d146-a-judging-left-out-at-the-stop` |
| The acceptance of a clock skew refused at a restore stopped there | 146 (6), T-6 | `d146-the-override-at-a-restore-stopped-at-pruned-history` |
| The exchange that lifts a fence registers the peer | 146 (5), K-4 | `d146-a-peer-registered-in-the-exchange-that-lifts-the-fence` |

Of the 51 long seeds, 108057, 108403 and 108408 meet the mark pending again, and none meets another of the first seven. The counters do not look at a pull inside a settle or a convergence point.

*A race must pull whole.* With a batch size the harness conducts a pull itself, and what the product answers at the end of its own (`SiteService.Pull`) is not run. The two d147 races were first written so; their seeded faults were not found, and showed it.

*The harness looks further for a race.* In the last race the refusal can also come at the first request after the handshake. The outcome is then that of a pull refused at its handshake, and only what the puller recorded of the handshake
tells the two apart. The search for the model's schedule stopped at the first with the product's outcome and reported a difference of state. The two searches now follow each other: by the outcome, and then, where the state differs, by the state.
`r1-a-race-whose-outcome-and-then-whose-state-want-another-schedule` holds it. It was no finding: the model has the product's state under another schedule.

**Three counters that decision 146 left unreached.**

- *A site only ever seeded, with no current instance, seeded again* (`s104295-...`). The peer's restore opened on an older instance's mark, and gave the seed. It now waits for an incarnation that nothing brings back, the peer's newest instance is retired, and no instance is left to export one.
  `i6-only-ever-seeded-and-no-current-instance` has the seed made again.
- *A replay that asks the peer's current instance, which is not its newest, before an older one* (`s106221-...`). The older instance gives a restore no mark now, so nothing asks for what it alone holds. A seed keeps its exporter's mark, whichever instance that is:
  `i10-a-seed-of-an-older-instance-behind-a-newest-open-isolated`.
- *A restore replaying with its mark reached, waiting for the peer's current incarnation* (decision 98). It no longer comes about: a mark that stands is the current instance's, and came in the answer that reported it. The counter now takes a completion that leaves the mark
  pending beside an older instance that answers, which is how that wait looks since.

**An older instance that lowers a mark while the row of the peer's site is not held** (K-1, C-161; R3 of `reviews/decisions-146-147-product.md`; decision 122). Both sides do it, so the comparison says nothing. No check of the fuzzer would say it either, by reading. There is none that asks, at each step, whether a site
that has just opened lacks what its peer's current instance wrote. The ledger asks that at a convergence point alone ("a committed change not received while an instance that answers holds it"), and by then the sites have settled and the missing changes have come, with the peer's current instance in reach. It would be reported only where something
else keeps them away for good, and then as that. Should a seed report it, it is a known finding of decision 122's part B, as `s105422-...` was of its part A.

### Runs

SQLite only, on a machine shared with other work.

| Run | Result | Time |
|---|---|---|
| Whole project, nothing allowed for, the histories of the round before | 652 tests, 5 failed, none for a difference | 1,154 s |
| The 51 long seeds of the last rounds: 107801, 107872, 107940, 108010, 108057, 108064, 108080, 108099, 108324, 108353, 108365, 107315 to 107330, 108401 to 108412, 109001 to 109012 | 51 clean, 51 compared to the end, 107940, 108064 and 108353 among them | 2,579 s |
| Whole project, as committed | 687 tests, all passed; the two known findings found as recorded | 1,109 s |

The long seeds ran before the last histories were added; nothing else of the runs changed after.

### Seeded faults

Each was tried alone in a scratch copy, against the history named, and taken off again. The patches and their lines are no part of this change: they come in a pull request of their own. They were not run through the faults script, nor against the
whole fixed set, so that an earlier history of the set may report one first.

| Fault | What it breaks | Found by |
|---|---|---|
| `I37-I6-a-completion-does-not-say-who-gave-the-mark` | I-6, decision 146 (1): a completion takes its mark from an answer and does not record which instance gave it | `d146-the-mark-of-an-older-instance-pending-again-after-a-completion`, step 17 |
| `I38-I6-an-adoption-does-not-say-who-gave-the-mark` | I-6, decision 146 (1): an adoption takes its mark from an answer and does not record which instance gave it | `d146-the-mark-of-an-older-instance-pending-again`, step 13 |
| `I39-I6-an-enabling-does-not-say-who-gave-the-mark` | I-6, decision 146 (1): an enabling takes its mark from an answer and does not record which instance gave it | `d146-the-mark-of-an-older-instance-pending-again-after-an-enabling`, step 13 |
| `I40-I6-the-report-shows-an-older-instances-mark` | I-6, decision 146 (1): the report shows a mark whose giver is known by now to be an older instance of the peer | `d146-the-mark-of-an-older-instance-pending-again`, step 13 |
| `I41-I6-a-completion-opens-on-an-older-instances-mark` | I-6, decision 146 (1): a completion opens a restore on the mark of an instance known by now to be an older one | `d146-the-mark-of-an-older-instance-pending-again`, step 15 |
| `I42-I6-a-completion-asks-nobody-once-a-mark-was-given` | I-6, decision 146 (1): a completion asks nobody where a mark was once given, though an older instance gave it | `d146-the-mark-of-an-older-instance-pending-again`, step 17 |
| `I43-I6-a-seeds-mark-is-withdrawn-too` | I-6, I-7, decision 146 (1): a seed's mark is withdrawn too where its exporter turns out to be an older instance | `i10-a-seed-of-an-older-instance-behind-a-newest-open-isolated`, step 13 |
| `I46-I6-a-degraded-opening-keeps-the-withdrawn-mark` | I-6, decision 146 (1): a restore that opens degraded keeps showing the mark that an older instance gave it | `d146-a-degraded-opening-once-the-mark-is-pending-again`, step 15 |
| `I47-I6-a-completion-that-asked-nobody-opens-degraded` | I-6, decision 146 (1): a completion that found a mark standing, and so asked nobody, opens degraded where the mark is pending by its open check | `d146-a-mark-pending-again-while-a-completion-is-under-way`, step 15 |
| `I48-I6-an-older-instances-answer-lets-an-enabling-go-on` | I-6, K-2, K-4, decision 146 (1): an enabling goes on with a known older instance's answer | `d146-an-enabling-an-older-instance-alone-answers`, step 9 |
| `I49-K4-an-enabling-says-out-of-reach-of-an-older-instance` | I-6, K-4, decision 146 (1): an enabling that a known older instance alone answered says that the peer is out of reach | `d146-an-enabling-an-older-instance-alone-answers`, step 9 |
| `I50-I7-an-older-instances-pruning-stops-a-load-or-a-completion` | I-7, decision 146 (1): what a known older instance has pruned stops a restore at its load or its completion | `d146-what-an-older-instance-has-pruned-stops-no-restore`, step 13 |
| `I51-I7-an-older-instances-pruning-stops-a-pull` | I-7, decision 146 (1): what a known older instance has pruned stops a restore at a pull | `i7-older-instance-shows-the-peers-own-stream-pruned`, step 13 |
| `I52-I7-the-pruned-check-asks-the-stored-mark` | I-7, decision 146 (1): the pruned-history check takes a mark for standing whose giver the same answer shows to be an older instance | `d146-the-current-instance-has-pruned-what-an-older-mark-leaves-out`, step 16 |
| `K22-K4-the-exchange-that-lifts-the-fence-does-not-register` | K-4, decision 146 (5): the exchange that lifts the fence of a refusal does not register the peer in the same transaction | `d146-a-peer-registered-in-the-exchange-that-lifts-the-fence`, step 9 |
| `T10-T6-the-override-taken-at-pruned-history` | T-6, I-9, decision 146 (6): a restore stopped at pruned history takes the acceptance of a clock skew | `d146-the-override-at-a-restore-stopped-at-pruned-history`, step 18 |
| `I54-I9-a-judging-goes-on-after-the-stop` | I-9, X-4, decision 146 (6): the parts of a judging go on at a restore that the handshake has stopped at pruned history | `d146-a-judging-left-out-at-the-stop`, step 19 |
| `I57-I9-a-judging-left-out-makes-the-pull-out-of-reach` | I-9, X-4, decision 146 (6): a judging left out at a restore stopped at pruned history makes the pull say that the peer is out of reach | `d146-a-judging-left-out-at-the-stop`, step 19 |
| `I58-I9-a-pull-that-stopped-its-restore-is-out-of-reach` | I-9, decision 147 (3): a pull that stopped its restore at pruned history says that the peer is out of reach | `d146-a-pull-that-stops-its-puller-while-it-wants-chunks`, step 18 |
| `I60-I9-a-later-refusal-is-hidden-as-out-of-reach` | I-9, K-4, decision 147 (3): the refusal of a later request of a pull is answered as a peer out of reach | `d147-a-later-request-of-a-pull-refused`, step 9 |
| `G21-I10-a-stopped-instance-stores-a-chunk-set` | I-10, I-9, G-8, decision 146 (6): a restore that a pull has stopped goes on to ask for the chunk set it wants, and stores it | `d146-a-pull-that-stops-its-puller-while-it-wants-chunks`, step 18 |

`G21-I10-...`, not found until now, is found, and its line "Not run" can go. Eleven older patches no longer applied and were remade: `D104b-I10`, `G21-I10`, `I31-I5`, `I36-I5`, `I4-I6`, `I6-I7`, `I8-I7`, `K16-K4`, `K17-K4`, `K4-K4` and `T5-T5`. All but the first are found by the histories their lines
name. `OF7-X7-...` applies no longer either; it was withdrawn before, `OF7b` in its place.

**Not found**, neither by the whole fixed set (260 histories, seeds and all) nor by the 15 core seeds, and not in the list:

- *An older instance gives the mark, at a completion* (I44) *and in an adoption* (I45), and *a mark that is pending again falls* (I53). By reading, none of them can be seen: the giver is recorded with the mark, every reader takes the mark for pending because of it, and the next one replaces it.
- *An answer is not judged as if it were merged where a completion takes its mark* (I61). It wants a mark that another attempt has taken since from another instance than the one that answers this one; two completions of one restore ask the same instance here.
- *A batch* (I55) *and a chunk set* (I56) *stored after another pull has stopped the restore*. A race of a pull of an older instance with a handshake of the current one was tried with 60 seeds each. What is stored just after the stop looks as if it had been stored just before it, which is a schedule the model has. Tests outside the fuzzer hold both.
- *A pull is answered as completed at an instance gone back* (I59). It shows only after a pull's last batch, and there the model gave the wrong answer too (the finding above). The comparison does not find it since the model takes a turn there either, for the reason of I55 and I56. A fixed history's fact and counter do (the section above).
- `D104b-I10-the-mark-falls-on-an-older-instances-word`, as before. An older instance that holds another change of a stream of its site is itself shown to have gone back by the request, and answers nothing after.

## The model ahead of the product by decisions 146 and 147

**Ended.** The product follows both decisions, and what this section says is allowed for is allowed for no more (the section above). It is kept as the record of that round.

The reference model follows both decisions and the product follows neither. What differs for that is expected and is allowed for in **one place**, `tests/Alexandria.Fuzzing/ModelAhead.cs`, as it was for
decisions 142 to 144. **The product's pull request takes all of it out**: with `ModelAhead.cs` and `ModelAheadTests.cs` deleted, the build fails at each place that uses them. Nothing else is excused,
and no difference met in this round was a finding.

Unlike those of decisions 142 to 144, most of these differences are of state: one side opens a restore and the other goes on replaying. An allowance is therefore one of two kinds. Two are of a **field**, and the
comparison goes on beside it. Three send the two worlds different ways for good; there the comparison of the two **parts**, the step and the clause are reported (`RunReport.Parted`), and each world
is still held to its own checks (invariants, projections against their recomputation, sites against each other, the ledger) to the end. What is not looked at after a parting is the comparison of product and model, and only that.

| Clause | Rule | What is allowed for, and no more | What ends it in the product |
|---|---|---|---|
| Mark (field) | 146 (1), I-6 | The high-water mark, at an instance that knew the giver of its mark for an older one of its peer before it opened: none in the model, or one that another instance gave. For as long as the instance shows that mark, open or stopped | `SiteState.MarkGivenBy`, and the derived sense of `MarkPending` at every reader; no mark from such an answer in `CaptureMarkTransaction` and `AdoptUnderExclusion`, but for a seed |
| Completion on that mark (parts) | 146 (1), I-6 | A completion of such an instance, or a completion or a load whose own call an older instance answered, that comes to another step; or the first pull that a convergence point chooses for such an instance by its mark | `CompleteRestore` reads `MarkPending` in the derived sense before it asks and at its open check |
| Enabling (parts) | 146 (1), K-2, K-4 | An enabling whose call a known older instance answered, where the model leaves the instance open isolated and says `OlderInstanceAlone` | `EnableTransaction` treats such an answer, after the comparison of I-10, as a peer out of reach |
| Stop at pruned history (parts) | 146 (1), I-7 | A load, a completion, an enabling or a pull that stops the product's restore at pruned history on the word of a known older instance, and does not stop the model's | The pruned-history check of a restore passes over what such an instance has pruned |
| Pull of a stopped restore (field) | 147 (3), I-9 | The result of an exchange whose puller stands at pruned history on both sides: out of reach in the product, completed in the model | `SiteService.Pull` reads at its end how the instance stands |

Which instance gave a mark, and whether the one that answers is an older one "as if the answer were merged", is read in the product's own world (`PeerAnswers`), never from the model.

**Held so that it cannot hide more.** The six fixed histories that part are listed with their step and clause (`ModelAhead.Partings`), and one that parts elsewhere, or no longer, fails; no fixed seed may part. The facts the model shows
otherwise are listed word for word (`ModelAhead.ModelShows`, 15 facts of nine histories); the product is held to the facts the histories state. Four clauses have a floor. Two counters are reached
only after a parting, and their floors count what the product reached there (`ModelAhead.ReachedAfterParting`). `ModelAheadTests` runs each clause's history with the allowance and without it, and plants eight wider
differences, each still reported: a mark of the peer's only instance, another field beside a withdrawn mark, another word of a completion, and the like. The clause of the enabling is met by no fixed history and no long seed of this round; its history is
in those tests, and no floor holds it.

| Parts | Step | Clause |
|---|---|---|
| `replays-waiting-older-peer-open` | 69 | completion on that mark |
| `m81` | 68 | completion on that mark |
| `i10-older-instance-not-asked-first` | 15 | completion on that mark |
| `s104295-only-ever-seeded-and-no-current-instance` | 174 | completion on that mark |
| `s106221-the-current-instance-behind-a-newest-gone-back` | 22 | the pull chosen by that mark |
| `i7-older-instance-shows-the-peers-own-stream-pruned` | 13 | stop at pruned history |

**The rulings that no difference was met for.** An answer to a completion's call that finds a mark standing or the instance open; a start that finds the restore adopted; a late answer at an instance that has stopped; the parts of an exchange under way; the
override at a restore stopped at pruned history; a refusal of a later request of a pull; an unanswered request for chunk sets at an instance that takes part; the registration in the exchange that lifts a fence. The first four want requests that run beside each other, which a history has only in a race.
None is allowed for: the first history that meets one reports it.

**One rule of the harness follows decision 146 for good.** A convergence point leaves a restore as it is where no instance in reach can bring what its mark needs (ruling F-8, `RetiredPeerHolderGone`). It took any instance that answers for a way
out where the mark is pending. A known older instance gives no mark now, so it is none. Before that, the model's side restored the peer again and again in `s100246-no-current-instance-left-to-f8` and
`s101245-no-current-instance-left-to-f8-skew`, each restore retired at its first exchange. It is no part of `ModelAhead` and stays.

**To change with the product's pull request**, beside the deletion: the facts named in `ModelShows`, to what the model shows; and
`PlantTests.A_restore_in_maintenance_beside_a_peer_gone_back_and_an_instance_that_answers_is_not_restored_again`, whose instance that answers is an older one, so that the restore is made again.

### The known findings

- `d146-a-pull-that-stops-its-puller-while-it-wants-chunks`: the product's, found as recorded. C-194 covers it too. `KnownFindingTests` runs without the allowances, so it stays found until the product follows, and then goes to the fixed set.
- `s105422-two-histories-joined-past-a-pruned-stream`: both sides', found as recorded (decision 122).
- `s100290-isolated-beside-an-older-peer-instance` is no finding but a fixed history, and is clean and compared to its end with no allowance. The older instance answers A's *pull*; the call of the enabling goes to B's newest instance, which has gone back, and gets no answer
  on either side. So decision 146 withdraws nothing it rests on. Its comment said that the older instance answered the enabling, and is mended.

### What the generator meets of what the decisions rule

Counted by a probe that was not kept, over the product alone: the 15 core seeds, and the whole fixed set (17 seeds and the 225 fixed histories). "Beside" says that the peer's current instance is open at that moment; the others have it stopped, in maintenance or gone back.

| Situation | Core seeds | Whole fixed set |
|---|---|---|
| A completion's call answered by a known older instance | 0 | 5, of them 2 beside the current one |
| A load's call so answered: a restore; a seed | 0; 0 | 10, of them 5 beside; 4, of them 3 beside |
| An enabling's call so answered | 0 | **0** |
| A pull at a restore not yet open, answered by a known older instance | 0 | 53, of them 14 beside |
| A pull at an instance that has opened, or was never restored, so answered | 2, of them 1 beside | 11, of them 9 beside |
| A restore that a pull stopped at pruned history | 0 | 5: 4 with changes left behind, 2 of them answered as out of reach by the product |
| A restore stopped there at its load; at a completion | 2; 0 | 12; 3 |
| A pull refused at its first request; at a later one | 8; 1 | 24; 1 |

So every situation but one can be drawn from the steps there are, and the fixed set holds it; the core seeds alone hold almost none. For the product's round these want a history each: the enabling that an older instance answers (the generator can draw it: a restore beside, an
isolated restore of a backup taken since, a link down, an enabling; `ModelAheadTests.Enabling` is such a one), a pull stopped at pruned history that leaves a chunk set behind (the history of the known finding is one), and a second one of a later request refused, whose one core
seed is all there is. What needs a request under way (a late answer) can be drawn only as a race of a pull or a completion with another step.

### Runs

SQLite only, on a machine shared with other work, so the times say little.

| Run | Result | Time |
|---|---|---|
| Whole project, the model ahead and nothing allowed for | 651 tests, 50 failed, all from 25 fixed histories; every difference is of the five clauses or of the harness's rule above | 1,164 s |
| Whole project, with the allowances | 664 tests, 1 failed: the plant below | 1,572 s |
| Twenty long seeds, with the allowances: 107801, 107872, 107940, 108010, 108064, 108099, 108353, 108365 and 109001 to 109012 | 20 clean, 20 compared to the end | 1,554 s |
| Whole project, as committed | 664 tests, all passed | 1,360 s |

Of the long seeds five needed an allowance, each of a field: the pull of a stopped restore in 107940, 108064, 108353 and 109006, the mark in 109010. None parted, so the clauses that part are shown by the fixed histories and `ModelAheadTests` alone.

**The plant that changed its answer.** With seed 107,497's isolated restore shown open, a restore left replaying was reported. The restore knows that instance as an older one, so by decision 146 (1) its answer gives no mark, open or isolated, and ruling F-8
excuses the state. The case is a test of its own now, which reads F-8's count and finds none of finding 63's. To read it there, a report keeps what the model reached after the comparison stopped (`UncomparedModelCoverage`), as it did for the product.

## Phase 1A: the fields of P1A-1

**No excuse stands.** While the model was ahead of the product, four known disagreements excused what P1A-1 (the schema) added: the
register of a sign-in name (decision 108), the file of a version and of an attachment (decision 115), and the output hash (decisions
109 and 120). Each came out with the part of the package that built it, and `KnownDisagreements.All` is empty. The mechanism stays
for the next disagreement that must be ruled on while the search goes on. A change row is compared in the files it names as well
(`ChangeEnvelope.BlobHashes`, K-5).

*The hash of an output.* Ruling F-6 (`Oracle.ChunkCounts`) counts the chunks of a tied generation by the hash of its output, which
`PublishedOutput` computes for a history's texts by neither the product's function nor the model's.

*Tests.* `SliceFieldTests`, which was `KnownDisagreementTests`, runs one short history and plants thirteen wrong values, on one side
at a time, in those fields; each is found.

**What the generator gives.** From seed 106,001 (`Generator.FirstSeedThatNamesFields`) the steps carry these fields, in two ways: a
family of shapes (`SliceFields`, weight 10), and the same fields given to the steps every other family draws, from a random stream of
their own once the history is drawn, so that they move nothing else in it. `SliceFields=0` gives none of either.

| Field | Values | Where |
|---|---|---|
| Sign-in name (P-10, decisions 108 and 123) | five names that are three in lower case; none | two fifths of the credentials the other families write, and a fifth cleared. Shapes: one name given to two people at two sites apart, then the holder's own name again, a third person, a clearing and the name given back; one credential named and cleared at two sites apart; a name held here given to another, in the other case, now and then with a text that is no name (a space, the form of a UUID, 65 characters, a letter outside ASCII) |
| A version's comment and a revision's summary (decision 123) | something, with spaces kept, two lines, characters outside ASCII and outside the basic plane; four blanks (empty, spaces, a tab and a line end, a no-break space); absent | half the documents, versions and revisions |
| Media type (decision 115) | four, one with a parameter and capitals; not given | half the documents, versions and attachments |
| Size of a file | none, a few bytes, more bytes than characters, over 3,000, and the same bytes in several files | a third of the documents, versions and attachments |
| Texts of chunks (G-3) | another line end, characters of more than one byte or code unit, 900 spaces in front; one text becomes one other text throughout a history, so what is published twice stays the same. A shape: one generation derived at two sites from texts that look alike (a letter composed or not, an empty chunk more) | half the texts |

Not given, and why:

- *Headings, locations and counts of tokens of a chunk.* The contract cannot say them: `PublishGeneration.Chunks` is a list of texts,
  each of which stands for a chunk with no heading, in scheme 0, its tokens not counted. The product takes whole chunks
  (`ProductSlice.PublishChunks`), the model has no such door, and a view of a chunk would be needed to compare the count of tokens,
  which the hash does not cover. See "What the contract cannot express".
- *A malformed chunk received* (decision 125): in a later round, once the model follows.
- *A blank media type.* The two sides differ, by one history of a document given the type `" "`: the product stores
  `application/octet-stream` (`FileUpload.TypeOrUnknown` takes a blank for none), the model stores the blank. Decision 134: one that
  is empty or blank is not given and is stored as `application/octet-stream`, so the product is right. The generator draws blank ones
  once the model follows. (It has since, and the history is in the fixed set.) Until then the history was in `KnownFindingTests` (`d134-blank-media-type`), which excuses nothing: it takes
  the finding only where the model's lines, their blank read as the decision has it, are the product's lines.
- *`StoreRunningTime`* (K-2): the action is in the contract and no step names it yet.

**What a seed means.** Every seed below 106,001 draws what it drew before, by the hash of the histories of the fixed and extended
seeds and of 104,362 and 105,001 to 105,600, taken before this change and held by `GeneratorBoundaryTests`. No recorded history
changes: the fixed set, `s105131-a-credential-for-a-group`, 105,422 in `KnownFindingTests` and 104,362 stand as they were. A step that
gives none of the fields is saved and printed as before.

**Two fixed histories** hold the counters (`Field ...`), each with a floor of 1: `p10-one-name-at-two-sites` (16 steps) and
`fields-of-files-and-texts` (17 steps). They make 175.

*Runs.* Seeds 106,001 to 106,020 with the default weights: 20 clean, all compared to the end, 901 s. In the product's world they gave
a sign-in name 81 times, had one refused 90 times and cleared one 43 times, gave 5 comments and 9 summaries, 11 and 16 blank ones,
29 media types, and 12 files of no bytes. Nothing new was found but the blank media type above, which no seed draws. The project's 535
tests (526 before) pass: 368 of `FixedSeedTests` and 167 others.

*The fixed set's time.* `FixedSeedTests`, 368 tests, alone on a quiet machine: 446 s in two lanes, and 336 s in four, which it
now has, within its budget of 400 s. The 190 runs take 888 s one after another by their own clocks in two lanes: the 15 seeds 283 s,
the 175 histories 605 s, the two new ones 14 s.

**The seeded faults.** Four patches no longer applied after P1A-1 moved the code under them (`P2-keys-compared-without-normalising`,
`G6-G6-the-minimum-age-runs-from-chunks-stored-again`, `G18-a-generation-naming-another-root-accepted` and
`K3-K2-the-reprojection-stores-no-running-time`); each is made again at the same place, plants the same fault, and is found: P2 by seed
110 at step 88 (`State.Registers.Projects`), G6 by `m50` at step 26 (the generations collected), G18 by `m91` at step 121 (the outcome's
changes) and K3 by `m64` at step 59 (the running time). Of the other patches, the 125 `faults.txt` lists apply. Two it does not list do not:
`I21-I3-the-batch-in-hand-not-counted` (not found, below) and `OF7-X7-stopped-expunge-writes-no-audit-event` (its place taken by OF7b).

*A baseline cut short.* `run-seeded-faults.ps1` gave the fuzzer 1,200 s, and a run that spends its budget starts no
further history. The script took such a baseline for a clean one. The entry point now says what it did not reach (`[stopped at its budget] of
...`), the script fails on a baseline that did not finish, whatever stopped it, and a fault not found by a run cut short is named as
not finished.

*The two numbers.* `-Budget`, 1,800 s, is the fuzzer's: no history starts after it. `-Limit`, 2,100 s, is the script's: the process is
killed then, whatever it is doing. The 300 s between them are for the start of the process and the history under way when the budget
is spent. With less between them the script warns at its start, since the limit may then kill a run inside its budget. The error names
the one that ended the run. Before this the hosted baselines, 190 histories, took 410 s to 1,039 s.

## Seeds 105,001 to 105,600: four with findings, traced

The hosted survey drew the range with the excuses above in place: 596 clean, 599 compared to the end. All four replay as it reported
them. The two that are the fuzzer's own are corrected here; the model is corrected for 105,131 (decision 124); 105,422 is a known
finding (`KnownFindingTests`), recorded with what it finds and why.

| Seed | What was found | Side | Steps |
|---|---|---|---|
| 105,422 | a site that never registered a peer is put back, writes another change at the sequence its peer was seeded to, and prunes it: two histories join in silence (I-10) | the rule, already changed by decision 122; as 104,362 | 9 |
| 105,131 | a credential set for a group: the product refuses it as invalid, the model writes it | the model (decision 124); corrected | 3 |
| 105,382 | the convergence point does not replace a site gone back to before its current incarnation, so the peer's restore waits for ever | the fuzzer; corrected | 16 |
| 105,038 | the ledger judges a retired instance whose only peer is a restore that ruling F-8 leaves replaying | the fuzzer; corrected | 7 |

Three of the four are the same in the product and the model; 105,131 was the one disagreement.

*The summary of a run.* It prints the first five findings, and one world's are added after the other's, so a ledger finding could look
like the product's alone where the model has it too: 105,038 was read so. Where it leaves findings out it now ends with a line such as
`[cut off] 11 more finding(s) not shown: 0 of the product, 11 of the model, 0 of neither alone`. The hosted survey's report copies the
line, since it starts as a finding does. A run stops at the end of the step that brings it to ten findings; where that is not the last
step, the seed's line and the survey's list of seeds that stopped comparing now say so, and the seed no longer counts as compared to
the end. Of the 599 above, 105,422 was one such: it ends at step 96 of 126 with twelve findings, so 598 were.

*105,422.* A is backed up, creates a label (its change 7) and exports a seed; B is seeded from it, so B's cursor names the label's
change at 7. A is put back to its backup and creates a group, its change 7 again. 91 days pass and A prunes its log: it has no
peer registered, so age alone counts (K-4), and row 7 goes. A then registers B. B asks from 7, A holds no row there and concludes
nothing (I-10), and B takes change 8. B keeps the label, A the group, and no alert says so. By decision 122 A's log start keeps the
identifier of the last pruned change, which is not the one B names, so A would stop as gone back. That was read from the rule, not
run: neither side had it yet, and no case had a seed exported before the exporter is put back. It is C-195 now, and both sides stop there ("Decision 122, part A, step 2").

*105,131.* A directory group and a directory user with one external identifier derive one principal (N-2), which stays a group. The
history then sets its credential. A local group shows the same in two steps. It is not the case of no name over no name (decision
123). It is rare because the generator sets credentials for users only. By decision 124 a credential is set on a user only:
the product was right, and the model now refuses it as invalid too. The history and the whole seed are clean and
compared to the end, and the history is in the fixed set, 173 in all, as `s105131-a-credential-for-a-group` (3 steps), held to the
refusal by a fact. It needs no count. With it `FixedSeedTests` and `KnownFindingTests` pass, 365 tests, on a busy machine.

*105,382.* B#2, an isolated restore, is enabled, and its new incarnation becomes B's current one. B#2 is put back to a backup from
before that, is enabled again and stops as gone back, with its alert; B#3, the newest, is retired. No instance holds B's current
incarnation. A then loses a change that B#3 holds, and A's restore may not ask B#3 for it until B's current incarnation reports
(I-10), which it never does. I-10's remedy is to replace the instance gone back by a seed. The convergence point did so only where
that instance wrote under the current incarnation.

*105,038.* B#1 creates a label after its backup. B is restored beside it as B#2, whose incarnation becomes B's current one. A is
restored and stopped before its replay. B is restored again from the same backup in place of B#2: A does not answer, so B#3 opens
degraded below B#2's incarnation, and A's restore fences it. Nobody holds B's current incarnation, and A's restore waits (F-8). The
label is held by B#1 alone, an instance of B#3's own site; the two never exchange, and A, which could pass it on, answers nobody.
The ledger called B#1 "an instance that answers". An operator has a way out: with A restored again opening degraded and B restored
again after it, a longer form of the history (24 steps) is clean.

*The corrections.*

- 105,382: where the newest instance of a site is retired and no running instance of the site writes under its current incarnation,
  the convergence point replaces the newest-numbered instance that has gone back (`GoneBackWhereNewestIsRetired`), and counts it as
  `Convergence I-10: an instance gone back to before the current incarnation, behind a retired newest, replaced by a seed`. While a
  running instance does write under it, nothing changes.
- 105,038: where the newest instance is retired and no instance of the other site is open, a change that only instances of its own
  site answer with is not owed to it. Each is counted as `Excluded ledger: a change held only at its own site, by an instance that
  answers, where the instance judged is retired and no instance of its peer is open`, with a ceiling of 1 over the fixed set. The first form
  left such an instance out of the ledger altogether, and it hid a fault: L2-D5 in the history of 100,246 is found by the ledger at just
  such an instance, whose cursor passed a change it never stored. So only that one finding is excused, and the rest is judged as before.
  A ledger test holds it there: with the instance shown as not retired, with the peer's restore shown open, or with the instance's
  cursors shown past what it stored, there is a finding.

The two reduced histories are in the fixed set, 172 in all with them: `s105382-gone-back-to-before-the-current-incarnation` (16 steps) and
`s105038-the-newest-fenced-beside-a-restore-left-to-f8` (7). Each new count has a floor of 1. The second also raises three
ceilings: those of rulings F-3 and F-8, whose states it is in, by one each, and by two that of the changes held only at an instance no
exchange reaches.

*Seeded faults.* Eleven that touch the ledger or the convergence point were run, and each is found by the comparison its line names.
Over the fixed set, in the first form of the ledger's correction, by the script: `L1-I8`, `L2-D5` and `L3-D1`, the three only the ledger
catches; `C3`, caught by the comparison of the sites after a convergence point; and `OF3-I6`, a restore that opens before its mark, as one
that waits at the convergence point must not. By `ProductAgainstModel` in the history their line names and in the two new ones, since
they break the rules the convergence point's replacing rests on (I-10): `I20`, `I22`, `I23`, `I24`, `I25` and `I28`. The three ledger
faults were also run, in the last form, over the four histories in whose state the corrections act: L2-D5 and L3-D1 are found in that of
105,382 and L2-D5 in that of 100,246; the rest find nothing there, and with the correction switched off they find nothing
more but the excused change itself. The other faults were not run.

The script gives each run 1,200 s, and on a machine shared with other runs that no longer reaches the end of the fixed set: its
baseline ended clean after 155 of 189 histories, and I20, whose history comes late, was not reached in 1,200 s. This is why the six
were run by name.

*Runs.* `FixedSeedTests` passes, 362 tests in 696 s, beside another engineer's test runs, so the time judges no budget; it is past the
300 s as before. The ledger, instrument, plant, reducer, known-disagreement and known-finding tests pass, 158.
Of the range, 56 seeds (105,057 to 105,112) are clean and compared to the end, with the ledger's first form; neither correction acts in
any of them, so they show only that nothing else moved. The whole seeds 105,038 and 105,382, where they act, and 100,246 and 101,245,
which are in ruling F-8's state too, are clean and compared to the end with the last form.

*Known findings.* `KnownFindingTests` holds 105,422 (and, since, the blank media type of decision 134, and two of judgings of the buffer, all three in the fixed set by now). It fails only where a history finds something else than recorded, and
says so when one is clean, which then belongs in the fixed set. The histories of A, B and D of the seeds 104,001 to 104,600 could go there too; they were not added.

## Round twenty-one

Against decision 84, at the fuzzer branch with the product's fixes for findings 155 and 156 and the model's M88 to M91
merged (`01a4df0`). At the gate's commit the 4,200 seeds drawn before were clean, and two ranges never drawn (5560 to
6759) left six seeds not clean; the first part of this round traced and reduced each, and the lead ruled. Nothing under
`src`, `Reference`, `Product` or the replication tests changed, the generator did not change, and the oracle did not
change, so the six seeds were not replayed again here (the lead replayed each whole at this tree: clean and compared to
its end). Every timing here was taken on a machine other people may have been using; none judges a budget.

| Seed | Ruled | What changed | Fixed history (steps) | Fault |
|---|---|---|---|---|
| 6001 | product wrong: a load merges the adoption HLC its rows give for the loading site, answered or not (T-5, I-6) | the product (finding 155) | `f155` (51) | I14-I6 |
| 6341 | product wrong: nothing is needed of a retired stream above the fence known (I-7) | the product (finding 156) | `f156` (13) | I15-I7 |
| 5722 | model wrong: a released change says it moved the clock (the contract on `MovedClock`) | the model (M88) | `m88` (16) | T8-T3 |
| 5658 | model wrong: a stub's HLC in loaded rows raises nothing (T-5) | the model (M89) | `m89` (16) | T6-T5 |
| 6062 | rules silent, the product's reading written down: the answer to an enable's call corroborates a time still awaiting (T-5) | the model (M90) | `m90` (10) | T7-T5 |
| 6527 | contract silent, the product's reading written down: a generation's root is the source's page or document, else refused as invalid | the model (M91) | `m91` (8) | G18 |

**Fixed histories.** `m90` and `m91` are their seeds' reductions from the first part as they stand. The other four
reductions had reached the reducer's limit, so each was reduced again under its fault, from the first part's reduction,
within a limit of its own (6001 in 20 minutes, 6341 in 15, 5658 and 5722 in 12; 1,225 s, 827 s, 577 s and 536 s, about
53 minutes in all): 6001 from 94 steps to 51, 6341 from 45 to 13, 5658 from 26 to 16, 5722 from 32 to 16. Each shortening
was then run at this head without a fault: clean and compared to its end. None of them, and none of the six histories,
met any of the three places where the two sides are known to be built differently and no seed has shown it (where a load
merges its own adoption HLC, the answer to an enable's call at an instance whose time is not awaiting, and a restore's
stops at pruned history reading a retired stream's head unbounded): each runs clean.

| History | What it asserts |
|---|---|
| `f155` | step 151: the seeded A#4 adopts above its own rows' adoption HLC, B#2 (still replaying) not answering the call: the alert of an HLC ahead names A, not B; one incarnation current, three retired |
| `f156` | step 148: after B's pull reports A's retired stream past the fence A#2 knows, A#2 raises no alert and stays open degraded |
| `m88` | step 128: the set of embeddings released from the old A's buffer is applied, and its entry says it moved the clock |
| `m89` | step 116: the seeded A adopts at the exporter's clock, not above the stub's HLC, and accepts its own changes' skew: alerts of an HLC ahead and of skew accepted, both naming A |
| `m90` | step 123: B#2, enabled at the convergence point, adopts afresh, its time corroborated; B#3 runs fenced as retired |
| `m91` | step 121: B's publication of a generation naming another page as its root is refused as invalid |

Two new facts: `Released`, the changes of one type an exchange released from the buffer, each with what became of it
and whether its entry says it moved the clock; and `AlertsNaming`, the alerts of a site with the site each names.

**Seeded faults.** One for each item, by the convention of round twenty: a product item's fault puts the product's fix
back; a model item's fault makes the product do what the model did before its fix. A fault could be written for each of
the six, M88 and M91 among them.

- *I14-I6*: a load's clock starts at the last HLC of the instance the rows were taken from and merges nothing its own
  rows give; only an answer to the incarnation call merges the site's own adoption HLCs.
- *I15-I7*: the alert of pruned history reads a retired stream's reported head as it is, not bounded by the fence the
  site knows.
- *T8-T3*: a set released from skew that waits for its generation in the same transaction leaves with its entry saying it
  moved nothing, as the model's retry of sets awaiting a generation did.
- *T6-T5*: a seed's load raises the clock it adopts above by the HLC of every stub of a revision or a version the seed
  carries: the nearest the product comes to the model before M89, which took every HLC of a seed's rows (by reading, not
  by a run: the HLCs other than stubs' and adoption HLCs are at or below the exporter's clock, so the stubs are what it
  added). A restore is not
  touched; the model before M89 took only the backup's last HLC there too.
- *T7-T5*: a fresh adoption is judged with no peer clock from the answer to its call, so an instance whose time awaits
  corroboration is refused as uncorroborated at its enable. It also touches the fresh adoption at a completion's answer,
  which is the same code.
- *G18*: a publication of a generation is refused as invalid only where the site holds no row of its source, or only a
  stub; the root it names is not compared with the source's.

Each new history was first run alone against a build with its fault applied, in a scratch copy: `f155` stops at step
151 (`outcome` at `action`), `f156` at step 148 (`Report.Alerts`), `m88` at step 128 (`outcome` at `released`), `m89` at
step 116 (`outcome` at `delivered`), `m90` at step 123 (`outcome` at `action`) and `m91` at step 121 (`outcome` at
`outcome.Changes`), each at its seed's step. `m89` and `m90` differ there with the two sides' places exchanged (the fault
makes the product do what the model did, and the model now does what the product did), so the first line of the
difference sorts to another place than the seed's first finding (`action` for 5658, `delivered` for 6062).

`run-seeded-faults.ps1 -Only` with the six (not the whole script), under a limit of 1,200 s a run, at `3f927e6`; the
baseline found nothing (117 histories, 376 s by the script, 372 s by the run's own line):

| Fault | Found | By what it names | First found by | Histories run | Seconds |
|---|---|---|---|---:|---:|
| I14-I6 | yes | yes | `f155` (seed 6001), step 151 | 112 | 281 |
| I15-I7 | yes | yes | `f156` (seed 6341), step 148 | 113 | 281 |
| T6-T5 | yes | yes | `m89` (seed 5658), step 116 | 115 | 294 |
| T7-T5 | yes | yes | `m90` (seed 6062), step 123 | 116 | 295 |
| T8-T3 | yes | yes | `m88` (seed 5722), step 128 | 114 | 285 |
| G18 | yes | yes | `m91` (seed 6527), step 121 | 117 | 294 |

Each is found first by its own history, and the new histories run last, after the core seeds, the extended seeds and
the 96 histories before them: so no older fixed item finds any of the six (each ran clean and compared to its end under
the fault). Whether the other new histories find a fault was not run, since each run stops at its first finding.

**Counters.** No floor, ceiling or planted test was added or raised: every counter the six histories reach was reached
before, and none of them is the sole holder of a counter. The floors test, with its output shown, at `01a4df0` (in a
scratch copy) and with the histories in: every counter rose or stayed, none fell, and no counter is new. Among them
`Alert PrunedHistory` rose from 15 to 19, `Alert SkewAccepted` from 12 to 16, `Alert HlcAheadOfWallClock` from 33 to 40,
`Restore PrunedHistory` from 9 to 12, `Mode OpenIsolated` from 57 to 68, `Step SeedSite` from 8 to 10; no `Excluded`
counter moved.

**Checks** at `3f927e6`, with this record the only change after it: `dotnet restore --locked-mode` exits 0; `dotnet build
-warnaserror --no-incremental` of the whole solution gives 0 warnings and 0 errors; `dotnet format --verify-no-changes`
exits 0; the fuzzing suite passes 325 of 325 (313 before, 12 new: two for each of the six histories; 6.8 minutes). No test
process was left after any run.

**The fixed set's time.** The fixture (the 13 core seeds and 102 histories), the floors test alone: 268 s, against 256 s
at `01a4df0` measured the same way in a scratch copy, both possibly under load (205 s was the gate's figure at `91b556d`).
Within the suite, beside its other classes, 328 s. Over 240 s, so the dearest items, from the fixture's own lines in one
run (each item's time in its lane): the core seeds 16 (29.0 s), 110 (25.9 s), 56 (23.5 s), 31 (22.8 s), 50 (22.6 s),
148 (21.9 s) and 136 (20.5 s); among the histories `n61` (18.8 s) and `m81` (14.8 s). The six new histories cost 32 s of
lane time between them (`f155` 11.3 s, `m89` 6.2 s, `m88` 5.2 s, `m90` 4.2 s, `f156` 3.9 s, `m91` 1.2 s), about 16 s of the
fixture in two lanes.

**Not checked.** The whole seeded-faults script and the long run (both at the gate). Whether any new history but its own
finds each new fault.

**Ruled as decision 85, fixed as finding 157.** Reading M90 beside the product's enable, a history of eleven steps was built
by hand and run at this head (the oracle not changed): a page settled; B restored isolated over itself and opened; 91 days;
B stopped and rebooted with the flag off, so its time awaits corroboration; `replication enable` at B#2, stopped before the
replay, with no fresh adoption called for, since A holds no later incarnation of B. At step 9, the enable, both committed
`Adopted` under the same incarnation, but the model accepted the time on A's clock in the answer (its last corroboration the
enable's wall clock, no alert) and the product did not (its last corroboration stayed at the time before the reboot, and it
raised `ClockUncorroborated`): the first finding was `Report.Alerts` at B#2, with
`Replication.Clocks.LastCorroboratedWallClock` beside it. None of the six histories, and none of their shortenings, reaches
this path; it is not one of the three places named before this round. The lead ruled the model right (decision 85: the
answer to the call an enable makes shows the instance its peer's clock whether or not the enable then adopts afresh, and an
enable that adopts nothing afresh accepts an awaiting time on it; a refused enable accepts nothing), and the product's
engineer fixed it as finding 157: the enable that keeps its incarnation now accepts the time through the helper an
exchange's corroboration uses. The history, shortened, joined as `f157` with the fault T9-T5, in the second part below.

### Round twenty-one, second part (finding 157)

Against decision 85, at the fuzzer branch with `develop` (decision 85) and the product's fix for finding 157 merged
(`6564fb2`). Nothing under `Reference`, `Product` or the replication tests changed but the product's own tests of the fix,
the generator did not change, and the oracle did not change. Every timing here was taken on a machine other people may
have been using; none judges a budget.

**The probe.** The hand-built history of the first part, replayed whole at `6564fb2`: "seed 1: 11 steps, 11 performed, 0
skipped, 6.1 s; compared to the end"; at step 9 both sides show B#2 with no alert and its last corroboration the enable's
wall clock.

**Fixed history `f157`.** The probe, reduced by the reducer under the fault T9-T5 (11 steps to 5, 23 s): a backup of B; B
restored isolated over itself, replacing it, and opened; 91 days; B rebooted with the flag off; `replication enable` at B,
stopped before the replay. The project, the settle, the stop before the reboot, the completion and the write after were
not needed. At this head it runs clean and compared to its end (5 steps, 5 performed).

| History | What it asserts |
|---|---|
| `f157` | step 9: no alert at B#2; its last corroboration 0 s before its wall clock (the enable's); in maintenance, restore `Adopted`, a mark of 2 streams; its own incarnations 1 current and 1 retired, writing under the current one (nothing adopted afresh) |

A new fact, `CorroboratedBefore`, says how long before the site's wall clock its last corroboration was taken: `Clock`
gives only the time of day, and in `f157` the corroboration before the reboot and the enable's are 91 whole days apart at
the same time of day.

**Seeded faults.** *T9-T5*: an enable that keeps its incarnation accepts nothing on the answer to its call (finding 157's
fix taken back in `EnableTransaction`), so a time awaiting corroboration after a reboot goes on awaiting and its alert
stands.

*T5-T5 mended.* Finding 157 moved the line T5-T5 changed in an exchange's corroboration into the helper
`AcceptedOnAgreeingPeerClock`, so the patch's hunk there no longer applied; the other 95 patches applied. Rewritten: the
helper accepts nothing where the guard finds the time within the bound (it returns nothing, and an exchange then records its
corroboration as before), its other hunks unchanged. Since the enable that keeps its incarnation now calls the same helper,
the mended fault reaches the enable as well as the exchange, and that is the same fault: before finding 157 that enable
accepted nothing at all, so it too left a time within the bound to the next write, which is what the fault's line says of
an exchange. Its line in `faults.txt` now says so.

`run-seeded-faults.ps1 -Only` with the four (not the whole script), under a limit of 1,200 s a run, `-Out` outside every
repository, at `a79c2fb`; the baseline found nothing ("118 histories in 358 s; 118 clean, 118 compared to the end"; 361 s
by the script). A first attempt with `-Out` under a folder inside the repository's working tree had every patch skipped and
reported as not applied, as "The reducer" warns of a scratch copy inside another working tree; it was run again.

| Fault | Found | By what it names | First found by | Histories run | Seconds |
|---|---|---|---|---:|---:|
| T9-T5 (new) | yes | yes | `f157` (seed 1), step 9, `Report.Alerts` | 118 | 299 |
| T5-T5 (mended) | yes | yes | `n61` (seed 61), step 74, `State.Registers.AuditEvents` | 24 | 173 |
| I14-I6 (patches `SiteService.Restore.cs`) | yes | yes | `f155` (seed 6001), step 151, `outcome` at `action` | 112 | 291 |
| T7-T5 (patches `SiteService.Restore.cs`) | yes | yes | `m90` (seed 6062), step 123, `outcome` at `action` | 116 | 299 |

`f157` ran last in that run (before the two histories below joined after it), after the core seeds, the extended seeds and
the 102 histories before it, and the 117 before it ran clean
and compared to their end under T9-T5: no older fixed item finds it. T5-T5 is found first where it was in round twenty.
`git apply --check` (in a scratch copy, with `GIT_CEILING_DIRECTORIES` set): 96 of 96 patches apply.

**Three probes built by hand**, where the product's engineer said the two sides may be built differently and nothing had
run; each replayed at this head and traced, the oracle not changed (two of them joined the fixed set afterwards, at the
lead's word: below). Each is clean and compared to its end, and each was read in its trace to see that it reached its case:

- (a) The wall clock within the bound of the last HLC after a reboot, the flag off, and nothing having accepted the time,
  then the same enable. Built first with a reboot whose downtime leaves the clock 30 s past the last HLC: both sides accept
  that time at the reboot itself, so the enable 20 s later records nothing in either (7 steps). Built again so that the time
  awaits at the reboot (the wall clock 91 days in error) and is then set back to 30 s past the last HLC, no write between
  (decision 83's "set back since"): the alert ends in both and the last corroboration stays the restore's; at the enable both
  accept, the last corroboration the enable's (7 steps). The product through the guard's verdict within the bound, the model
  because its record that the time awaits stands until something accepts it.
- (b) The time not awaiting, then the same enable: with no reboot (91 days in one boot), and with a reboot after 91 days
  with the flag on (the time accepted at the reboot on the flag, then 10 s before the enable). Neither side records a
  corroboration at the enable in either (6 and 8 steps).
- (c) A rejoining restore with its peer out of reach, its mark pending; 91 days; a reboot with the flag off, so its time
  awaits; the link healed; the restore completed (not enabled). The completion takes its mark from the answer (A's stream to
  8, B's old one to 3) and opens, and neither side accepts the time on that answer: both stay read-only as uncorroborated
  with the alert standing, and a write after it is refused alike (10 steps). T-5 names the answers to an exchange and to an
  enable's call as corroborating, not a completion's; the two sides agree, and this is not ruled.

**Two probes joined the fixed set**, at the lead's word, as built: the reducer keeps a removal only where the same finding
stands, and with no fault either runs clean, so neither was shortened. Each holds the two sides' present agreement, so **no
seeded fault was written for either, and no line in `faults.txt` names them**. At this head each runs clean and compared to
its end ("seed 1: 7 steps, 7 performed, 0 skipped" and "seed 1: 10 steps, 10 performed, 0 skipped").

| History | Built from | What it asserts |
|---|---|---|
| `enable-set-back` | probe (a), second form | step 9 (after the set-back): no alert at B#2, its last corroboration 30 s before its wall clock (still the restore's); step 10 (the enable): its last corroboration 0 s before its wall clock (the enable's), in maintenance, restore `Adopted`, a mark of 2 streams. It holds the choice of finding 157 that a time within the bound, not yet accepted, is accepted at an enable that adopts nothing afresh; the product does it through its guard's verdict within the bound and the model through its record that the time awaits, different means to one result |
| `completion-awaiting` | probe (c) | step 10 (the completion): restore `Open`; B#2 open, a mark of 2 streams taken from the answer; its last corroboration 91 days before its wall clock, read-only as uncorroborated, the alert standing. **Not ruled**: T-5 names the answer to an exchange and to an enable's call, not a completion's; the history holds the two sides' present agreement so that a change on one side alone shows, and a ruling may change the fact |

**Counters.** No floor, ceiling or planted test was added or raised. `f157`, `enable-set-back` and `completion-awaiting`
reach no counter the fixed set did not reach before as far as their steps go (backups, restores, reboots, clock jumps,
enables, completions and writes, all reached many times); the counters were not compared before and after.

**Checks** at `a79c2fb`, with this record the only change after it: `dotnet restore --locked-mode` exits 0; `dotnet build
-warnaserror --no-incremental` of the whole solution gives 0 warnings and 0 errors; `dotnet format --verify-no-changes`
exits 0; the fuzzing suite passes 327 of 327 (325 before, 2 new for `f157`; 6.7 minutes); the core tests pass 182 of 182.
No test process was left after any run. With `enable-set-back` and `completion-awaiting` in: restore, build and format as
above (0 warnings, 0 errors, exit 0), and the fuzzing suite passes 331 of 331 (327 before, 4 new: two for each; 6.7
minutes). No test process was left.

**The fixed set's time.** The fixture (the 13 core seeds and 103 histories), the floors test alone: 268 s, the same as at the
first part's head measured the same way, possibly under load. With the two in (105 histories), the same way: 269 s;
within the whole suite, beside its other classes, 328 s. In the suite's run `f157` took 0.9 s, `enable-set-back` 1.2 s and
`completion-awaiting` 1.6 s by their own lines. The faults script's baseline would now run 120 items (13 core seeds, 2
extended and 105 histories); it was not run again after the two joined.

**Not checked.** The whole seeded-faults script and the long run (both at the gate). Whether any other fault finds `f157`'s
case first, beyond the four run. The counters before and after.

### Round twenty-one, third part (finding 158)

At `630ddad` the 5,400 seeds drawn before were clean on the hosted runners, and of 600 never drawn (6760 to 7359) one was
not: 6817, at step 67 (the convergence), `outcome` at `delivered`. The lead replayed it on Windows to the same step, traced
it and ruled (decision 86, against the product: finding 158), and wrote this part; no second reader has checked it. Neither
the generator, the oracle nor the model changed. Timings here were taken on a machine other people may have been using.

**Fixed history `f158`.** Seed 6817 as the reducer left it (150 steps to 5, inside its limit): a backup of B; a seed exported
from A; B seeded from it; the backup restored beside, stopped before its replay; the convergence. A has registered nobody and
holds no row of B. The restore asks A first, so A keeps what that request says of B's incarnations, then pulls the seeded
instance's whole stream in one batch with B's row first.

| History | What it asserts |
|---|---|
| `f158` | step 67: no alert at A; of B's two later instances each knows 1 incarnation of its own site current and 2 retired, the older writing under a retired one and the newer under the current one |

The fact says where both sides end, which the product reached before its fix too; the comparison of what each exchange
delivered is what fails without the fix.

**Seeded fault.** *I16-I5*: what exchanges said of a site's incarnations before its row was held is merged as the row is
applied, so the fence it sets does not count the batch in hand. By `run-seeded-faults.ps1 -Only`, under a limit of 1,200 s a
run, at `3217131`: the baseline found nothing ("121 histories in 398 s; 121 clean, 121 compared to the end"); the fault was
found by what its line names, by `f158` at step 67, after 121 histories in 325 s of which the 120 others ran clean, so no
older fixed item finds it. `git apply --check`: 97 of 97 patches apply.

**Seed 6817 whole**, with the fix: 150 steps, 124 performed, 26 skipped, clean and compared to its end.

**Counts.** 106 fixed histories, 97 patches of which 95 are listed, 333 tests in the suite. No floor, ceiling or planted test
was added or raised, and the counters were not compared before and after.

## Round twenty

Against decision 83, at the fuzzer branch with the product's fix for finding 154 and the model's M85 to M87 merged
(`7df6820`). A hosted survey at the gate's commit found five seeds not clean among the 1,200 never drawn before (4360 to
5559); the first part of this round traced and reduced each, and the lead ruled. Nothing under `src`, `Reference`,
`Product` or the replication tests changed, and the generator did not change. Every timing here was taken on a machine
other people may have been using; none judges a budget.

| Seed | Ruled | What changed | Fixed history (steps) | Fault |
|---|---|---|---|---|
| 4546 | product right; T-5 now says a start attempts a refused adoption again | the model (M85); the oracle's record of adoption (below) | `m85` (10) | T4-T5 |
| 4861 | product wrong (D-10: a redaction's bound runs from when the message was applied) | the product (finding 154) | `f154` (13) | D13-D10 |
| 5025 | the oracle's: product and model agree | the oracle (ruling F-15) | `f15-unknown-held` (11) | none: the planted tests hold it |
| 5419 | product right; T-5 says the first write accepts an owed time within the bound with no event | the model (M86) | `m86` (6) | T5-T5 |
| 5520 | product right; I-7 says need is judged against what the site holds when asked | the model (M87) | `m87` (13) | I13-I7 |

**Ruling F-15 (5025).** The invariant that nothing is buffered as unknown at a convergence point leaves out an instance
that has adopted no incarnation, whose adoption was last refused because the logical counter cannot stamp, with no step
since that has moved its wall clock (the world's record of decision 61, the same test the check of a restore left
replaying makes, now one helper for both). Such an instance takes part in no exchange and can release nothing (I-9,
T-5). The UnknownOperation branch only; keyed on that refusal, not on an instance not adopted for any reason; the
convergence point is not changed to move the clock instead. Counted as `Excluded F-15: an unknown operation held at
rest by an instance whose adoption the logical counter refused`, ceiling 1, which `f15-unknown-held` gives. Planted
tests on 5025's reduction (11 steps): the shape is clean and counted in both worlds; with the model's reports of B#2's
refused adoption shown adopting, and shown refused as uncorroborated instead of for the counter, the model's buffer is
reported each time. In scratch builds, removed afterwards: with F-15 switched off all three fail (the shape test on the
seed's own finding, the other two because the history without a plant is no longer clean); keyed on not adopted in
general, the test of the other refusal fails (only the restore left replaying is reported); keyed on the refusal alone,
without "adopted nothing", all three pass, since the world's record of the refusal is cleared by any report that adopts.
The words of the ruling are kept all the same.

**The record of adoption.** `WorldRun` records whether an instance has adopted from restore reports only, and a start
reports nothing, so an instance adopted at a start (4546's B#2, agreed behaviour since decision 83) stayed recorded as
not adopted. Every use of the record, and what it did with such an instance:

- E11 (`NoIncarnation`, the comparison of worlds and the pairing of current incarnations): only the restore step, the
  current incarnation and the alert of pruned history were compared, for good. **Blind**: its state, log, replication,
  report and outcomes' effects went unseen.
- The convergence point: the put-right pass skipped its clock (as under E11), and it was not pulled for and completed as
  an adopted instance in maintenance; one refused for the counter was completed anyway by the check of an adoption due
  again (the clock had moved), but one refused as uncorroborated would have been left in maintenance and then reported as
  a restore left replaying. **Wrong** in that case, which no history has reached.
- The executor's guards: a seed export from it was skipped as not adopted, and a rejoining restore of the other site
  skipped under F73. **Narrower** than defined, alike in both worlds.
- The backup taken of it was counted as an E11 backup, so its restores counted `E11 left` when compared in full. Only that counter; no verdict
  hangs on it.
- F-1 needs a refusal `NotAdopted` at the convergence point, which an adopted instance does not give; F-15 and the check
  of decision 61 read the record of the counter's refusal. **Unchanged** in effect, but that record too is cleared now.

Now, after every start of the service (a start, a restart or a reboot, of one instance or all), each running instance
recorded as not adopted that shows a current incarnation is recorded as adopted, and its refusal for the counter as over,
as a completion that adopted would leave them; each is counted as `Restore adopted at a start of the service`. Planted
test (4546 reduced): the shape is clean and counted in both worlds, and the model's B#2, once it shows a current
incarnation, shown a second ahead is reported at the restart by the comparison of replication; with the record as it was,
the test fails.

**Fixed histories.** Each is its seed's reduction from the first part, but `m87`: 5520's reduction (68 steps, stopped at
the reducer's limit) less its steps after the finding's (59), reduced again under the fault I13-I7 within the limit
(975 s, the reducer's own limit 25 minutes) to 13 steps; at this head it runs clean and compared to its end, and B#2's alert still rises at step 115 and
ends at step 123 on an answer from A, open but fenced as retired, not credited to A's current incarnation.

| History | What it asserts |
|---|---|
| `f154` | step 126: A's only alert `BufferedUnknown`, naming one change (the purge, not the message applied redacted after its wait) |
| `m85` | step 96: B#2 in maintenance, restore `Adopted`, writing under its current incarnation, with a mark of 2 streams (of 0 until the simulator let a start reach its peer: "Decision 122, part B, step 1"); the counter of an adoption at a start |
| `m86` | step 167: no `ClockAcceptedWithoutPeer` in A's log, A's time corroborated and not read-only |
| `f15-unknown-held` | step 131: B#2 holds the purge as unknown, in maintenance, replaying; `Excluded F-15` counted |
| `m87` | step 115: B#2's alert of pruned history; step 123: no alert, the instances' modes; the counter of an alert ended |

A new fact, `AuditLogged`, counts the audit events of an action in a site's log.

**Seeded faults.** One for each item, by the convention of part fifteen: a product item's fault puts the product's
fix back; a model item's fault makes the product do what the model did before its fix. The convention has its place for
these, so none is a patch of the model; a patch of `Reference/` would apply the same way, but such faults stay proposed
(under "Seeded faults").

- *D13-D10*: the report of a redaction no expunge accounts for measures from the storing of the message's change (its
  receipt) where the change row is held, and from the row kept when the message was applied redacted only where it is not.
- *T4-T5*: a start of the service does not attempt the adoption of a loaded instance again.
- *T5-T5*: the nearest the product comes, since it keeps no record that an acceptance is owed. A local write, a
  completion's opening or an acceptance of skew that finds a time within the bound after a reboot looks at the
  operating system's flag alone, and failing it accepts with the event of a site with no peer; an exchange whose peer's
  clock agrees leaves such a time to that write. A first form, which changed the guard only where the site had no peer,
  was not found: by the write in `m86` the convergence point had registered the peer and an exchange had accepted the
  time.
- *I13-I7*: a puller's report, kept from its request, keeps each stream it could not serve what the site then held as
  one it can never serve, and each it could as one it serves whole: the need judged when the report arrived. The
  responder's side only, which is `m87`'s. A first form, judging an answer's report too, was found first by core seed 110
  (a report judged before the answer's batch was applied, where the model before its fix judged after it).

`run-seeded-faults.ps1 -Only` (not the whole script), each under a limit of 1,200 s, the baseline finding nothing each
time (111 histories, 365 s and 359 s):

| Fault | Found | By what it names | First found by | Seconds |
|---|---|---|---|---|
| D13-D10 | yes | yes | `f154` (seed 4861) | 293 |
| T4-T5 | yes | yes | `m85` (seed 4546) | 291 |
| T5-T5 | yes | yes | `n61` (seed 61, 24 histories), State at step 74: B#2 writes the event of a site with no peer | 182 |
| I13-I7 | yes | yes | core seed 110 (2 histories), Report at step 81: A#2's alert of pruned history | 32 |
| I4-I6 (run again: the record of adoption) | yes | yes | `fresh-adoption` (seed 7) | 224 |
| PF2b-T5 (run again: the same guard as T5-T5) | yes | yes | `awaiting-invalid-nopeer` (seed 1) | 221 |

Each new history was also run alone against a build with its fault applied: `f154` stops at step 126 (`Report.Alerts`),
`m85` at step 96 (`Replication`), `m86` at step 167 (`outcome` at `delivered`, the first part's finding), `m87` at step 123
(`Report.Alerts`), each at the step and on the comparison its seed's first finding had. T5-T5 and I13-I7 are found first
elsewhere because each is the nearest the product comes to what the model did, and does a little more: T5-T5 also at a
site with a peer whose time awaited and came back within the bound (`n61`), I13-I7 also where the model before its fix
had judged otherwise in seed 110.

**Counters.** Two new floors, each 1, each held by one history: `Restore adopted at a start of the service` (`m85`) and
`Alert PrunedHistory ended` (`m87`; any instance that showed the alert active at the step before and does not now). One
new ceiling, F-15's, at 1. No floor was lowered and no ceiling raised. Not counted, since the contract shows neither: a
write that accepts an owed time within the bound (the contract does not show that an acceptance is owed, nor by what a
time was corroborated), and a redaction reported from its application after a wait (no observation tells a message
applied after a wait from one applied on arrival); `m86` and `f154` assert them by their facts.

**Counters moved.** The floors test alone, with its output shown, at `7df6820` (in a scratch tree, removed afterwards)
and at `4930e95`: every counter rose or stayed, none fell. Four are new: the two floors above, `Excluded F-15` (1) and
`Convergence F-13: a wall clock put right at an instance in maintenance` (1; it had been counted on whole seeds only).
`E11 left` rose from 1 to 2, `Alert PrunedHistory` from 13 to 15, `Alert BufferedUnknown` from 10 to 14, `Restore
Replaying refused ReadOnly/LogicalCounterExhausted` from 2 to 4; `Excluded F63` stays 1.

**Checks** at `4930e95`, the last commit before this record: `dotnet restore --locked-mode` exits 0; `dotnet build
-warnaserror` of the whole solution (the core, model and specification tests among it) gives 0 warnings and 0 errors;
`dotnet format --verify-no-changes` exits 0; the fuzzing suite passes 313 of 313 (299 before, 14 new: two for each of the five
fixed histories and four planted tests; 5 m 23 s). The fixture (the 13 core seeds and 96 histories, the floors test alone)
took 193 s, against 190 s at `7df6820` in the same way; one earlier run, beside other work, took 264 s. The reviewer's
mutant, `Canon.Diff` giving nothing, fails 23 of the 79 planted tests (in a scratch build, removed afterwards); the new
test of an adoption at a start is among them, and the three of F-15 pass under it, since an invariant does not go through
`Canon.Diff`. No test process was left after any run.

**Seeds**, each replayed whole as a survey of one at `4930e95`, one at a time: 4546 (102 steps, 75 performed), 4861
(199, 198), 5025 (131, 122; `Excluded F-15` counted 1), 5419 (167, 143), 5520 (176, 161), 1900 (132, 112), 2556 (164,
147), 3439 (197, 185) and 4296 (197, 160) are each "1 histories; 1 clean, 1 compared to the end".

**Not checked.** The whole seeded-faults script (kept for the gate on hosted runners). Whether the convergence point
should move the clock past the forged millisecond rather than F-15 excusing what is held (ruled not to). The seed
import's branch of finding 154 (a message a seed carried redacted, measured from the import), which the product's own
tests hold and no fixed history reaches. That the product's adoption at a start makes the pruned-history check a
completion makes (decision 83 says it does; `m85`'s peer has pruned nothing).

## Round eighteen

Against decisions 70 to 73 and ruling F7, with the model's fixes M38 to M52 merged; the product did not change.
Nothing under `src`, `Reference`, `Product` or the replication tests changed, and the generator did not change:
what it cannot draw is recorded below, not added. **Every timing in this section was taken under load**
(another engineer's test suites ran on the machine throughout); none judges a budget.

**Fixed histories.** Twenty joined, each short, each asserting the steps it performs and skips and a fact of its
situation, the same text in both worlds (ruling V3):

| History | Decision | What it asserts |
|---------|----------|-----------------|
| `empty-generation-kept` | 70 (seed 1001 of the long run) | a chunk collection after 91 days takes the superseded generation with a chunk and keeps the one with none, whose empty set stays held |
| `seed-holds-empty-sets` | 71 | B seeded from A holds the lexically active set and the empty one, not the third |
| `mark-q5`, `mark-q4` | 72 | e139 reduced: the completion of A#3, its mark pending, after a pull from the retired, open B#1 (q5) or after a handshake only (q4); the mode, restore step and the high-water mark's streams |
| `mark-s1-unanswered`, `mark-s2-degraded`, `mark-s4` | 72 | the residual shapes: a completion unanswered stays replaying with no mark (s1); with the acknowledgement it opens degraded (s2); the older B#1 answers last and is asked (s4) |
| `fresh-adoption`, `fresh-adoption-pull-first` | 72 (I-6, I-8) | a completion's answer showing a newer incarnation of its own site adopts afresh (one current, three retired); with a pull answered first, the completion is refused `IncarnationRetired` and adopts nothing |
| `m41-period` | 73 (M41) | a reversed period refused as invalid, nothing logged; a whole one commits |
| `m42-race` | 73 (M42) | the race of a creation against a conversations request, at the race seed where the old model was reported; the purges of each run |
| `m44` to `m52` | 73 (M44 to M52) | one for each of the model's fixes the oracle can reach (`m46-pruned` is E11's, below) |

Against the model as it was before M41 to M52 (the build of round eighteen's first part), every history of
decision 73 is still reported, each at its step: `m41-period` 5, `m42-race` 8 (a race outcome), `m44` 6,
`m45` 13, `m47` 13 (alerts), `m48` 12, `m49` 21, `m50` 26, `m51` 26 (lag), `m52` 19. The histories of
decision 72 are clean on that build, which already holds M38 to M40. The twenty cost about 90 s of the
fixture's 604 s under load (15 per cent).

**E11 narrowed** (M46, decision 73: an instance that has adopted no incarnation shows none as its current one).
At such an instance the oracle now compares `CurrentIncarnation` beside the restore step, as "none" where there
is none, and nothing more. A planted incarnation at an instance refused by the pruned-history check is reported
by the comparison of replication (`PlantTests`); `m46-pruned` holds the counter `E11 current incarnation
compared` (floor 1; it gives 3). Over the whole fixed set the comparison found no difference.

**Seeded faults.** Ten joined, one for each history built for decisions 70 to 73. Each was first run against its
history alone with every comparison (each reported there; I4's first patch left a parameter unread and did not
build with warnings as errors, and now asks the superseded check about no incarnation instead), then through the
faults script with `-Only`:

| Fault | Rule | First found by | Runs | Seconds | Found by |
|-------|------|----------------|-----:|--------:|----------|
| G4-G6-an-empty-generation-is-collected | G-6, decision 70 | `empty-generation-kept` | 44 | 699 | product against model |
| G5-G6-a-seed-holds-no-empty-set-of-a-generation-not-lexically-active | G-6, decision 71 | `seed-holds-empty-sets` | 45 | 293 | product against model |
| I3-I6-an-unanswered-completion-takes-its-mark-from-what-it-received | I-6, decision 72 | `floors17`, step 30 (its rejoining restore with B out of reach), before `mark-s1-unanswered` | 28 | 223 | product against model |
| I4-I6-no-fresh-adoption-at-a-completions-answer | I-6, decision 72 | `fresh-adoption` | 51 | 236 | product against model |
| X4-X8-a-reversed-period-accepted | X-8, decision 73 | `m41-period` | 53 | 279 | product against model |
| X5-X8-a-conversations-request-does-not-look-again | X-8, decision 73 | the race of `m42-race` (24 schedules of the model) | 54 | 766 | a race outcome the model did not produce |
| G6-G6-the-minimum-age-runs-from-chunks-stored-again | G-6, decision 73 | `m50` | 61 | 310 | product against model |
| G7-G5-a-set-for-an-orphaned-source-passes-step-4 | G-5, D-4, decision 73 | `m49` | 60 | 289 | product against model |
| G8-G6-no-space-counts-for-keeping-at-a-site-not-told | G-6, decision 73 | `m52`, step 18 (the reconciler, before the collection) | 63 | 256 | product against model |
| D3-D10-a-wait-on-a-skew-deferred-purge-reported-as-unknown | D-10, decision 73 | `m47` | 58 | 255 | product against model |
| X6-X7-an-expunge-naming-nothing-accepted | X-7, decision 74 | `n1-empty` | 65 | 262 | product against model |
| D4-D9-an-expunge-redacts-a-waiting-change-the-build-cannot-read | D-9, decision 74 | `n2-oracle` | 66 | 263 | product against model |
Times under load. G4 to D3 ran before decision 74's merge: the baseline (14 core seeds, 2 extended, 48 histories:
64 runs) found nothing in 405 s, and the ten took 4091 s in all. X6 and D4 ran after it, with 13 core seeds and 53
histories: the baseline (68 runs) found nothing in 323 s, and the two took 862 s. Both runs exited zero. **No core seed finds any of the new faults first**: each is found by a history, which is
why each history was built.

The first finders of the faults that were there before are those of the last whole run (the second review's),
unchanged: 148 finds T, T2, R, K, X3, OF3, OF5 and OF6; 135 I and I2; 110 P, P2 and G; 31 D and C3; 79 X;
20 R2; 56 K2; 50 G2; 132 OF1; 16 OF4 and OF9; 66 OF8. Outside the core: D2 at `x7b`, C1 at extended seed 22,
G3 at extended seed 198, OF2b at `of2b`, OF7b by the race of `x7`, MA by the race of `n61`, and PF1, PF2,
PF2b, PF4, PF5 and MX7 at their histories. 26, 150, 136, 124, 107 and 63 found none first
(26, 63, 107 and 150 have since left the core, below).

**Shapes owed, reported and not fixed.** Each was built by hand and replayed with every comparison, before the
merge of decision 74's model and after it; every one is clean and compared to its end both times, the two worlds
alike at every step:

- a seed taken from a site that was itself seeded and holds empty sets (`a`: B seeded from A, whose revision has
  the active generation with a chunk, an empty one and one with a chunk below it; then A seeded from B's seed;
  `a2`: the same with the active generation the empty one);
- out-of-order publications of one generation from both sites while cut off: the origin A's empty output wins
  (`b1`: B's publication superseded at A, A's applied at B, `GenerationOutputDiffers` raised in both worlds), and
  A's output with a chunk wins over B's empty one (`b2`, the same dispositions); a G-3 replacement, B publishing
  first and A, the origin, publishing again, empty over B's chunk (`b3`, the empty output wins) or with a chunk
  over B's empty one (`b4`, the empty output loses): applied at both sites in both worlds;
- a re-derivation at B, not the origin, against A's empty row, with a chunk (`c1`) or empty again (`c2`), then
  91 days, a collection at B and a convergence;
- an expunge that makes an older revision with an empty generation current again (`d`: the empty generation was
  kept by the collection), and the same with B seeded between the collection and the expunge (`d2`).

**The fixed seeds' budget (ruling V8).** The last measure with the machine quiet was 314 s for 17 seeds and 27
histories, over the budget of 300 s alone. In one run under load (604 s in all) the twenty histories of decisions
70 to 73 took 90 s; by that run's own proportions the fixture would take about 369 s quiet with them. 26, 63, 107
and 150 left: each is the first finder of no seeded fault, and what each gave toward a floor is now held by a
short history:

| Seed | Time under load | What it gave toward the floors | Held now by |
|-----:|----------------:|--------------------------------|-------------|
| 63 | 28.3 s | `Refusal Purged` and `X-2 local write refused as purged` (each 1 of 7) | `floors18`: two writes to an expunged page |
| 107 | 13.2 s | `D-4 Rejected(CoordinatesReused)` (alone), `D-4 step 6 applied` 2 of 11, `D-7 Rejected(CoordinatesReused)` 1 of 2, `Refusal ReadOnly/Stopped` 3 of 15 | `floors18-derived`: two embedding sets pulled by B, a copy of the first delivered again at its own coordinates, three writes at B stopped |
| 26 | 11.5 s | `Restore Replaying refused ReadOnly/IncarnationRetired` 1 of 2, `Exchange Unreachable` 3 of 20 | a second, refused completion in `fresh-adoption-pull-first`; `floors18` |
| 150 | 10.4 s | `Restore mode isolated, through, beside` (alone), `Exchange RefusedDeregistered` 3 of 6, `Exchange Unreachable` 5 of 20, `Mode OpenIsolated`, `Refusal Purged`, `X-2 local write refused as purged` | `floors18`: eight pulls from B stopped, three refused as deregistered, a restore isolated, through, beside, written at |

Every floor was checked over the 13 seeds left and every fixed history. **The expected total is about 344 s
alone** (by the same run's proportions: 563 s of its 604 s, times 314 over 513.5), still over the budget: the
round's histories cost more than four seeds saved. Of the first finders of nothing, 124 and 136 remain, each
alone holding a floor that needs a history built for it (`Alert RedactionWithoutExpunge`; `Restore Adopted
refused Invalid`); leaving both would save about 14 s more. The rest needs a ruling: which of the new histories
the suite runs, or a budget that counts them.

### Round eighteen, after decision 74

Decision 74: an expunge naming no entity is refused as invalid and keeps nothing (X-7); a waiting change the
site's current build cannot read is waiting as unknown, and a purge neither redacts it nor blanks its quoted text
(D-9); a change of build judges nothing by itself, what a waiting change is recorded as waiting for and what is
reported of it staying as they were until it is next judged, under the build then, and a purge acting on a waiting
change in its own transaction under the build then. The model's fixes (M54 to M56) were merged at `1d6ee4b`, a
merge commit.

**Replayed** with every comparison after the merge: `n1-empty`, `n2-oracle`, the lead's five histories for D-9's
sentence and the 36 of the round's earlier replay list (the 30 restore shapes, `fa-norow`, `fa-deg`, `fa-again`
and long-run seeds 1001 and 1013): **all 43 clean and compared to their end**. Before the merge, the seven seeds
named (66, 99, 21, 49, 140, 146 and 149 of survey c) were run against the old build: clean and compared to the end,
seven of seven; no survey history meets `m50`'s or `m52`'s shape in them.

**Fixed histories** joined: `n1-empty` (the expunge refused `Invalid`, nothing logged), `n2-oracle` (after the
expunge at the lowered build the waiting message is stored whole and waits for its conversation), and two of the
lead's: `n2-raised-then-expunge` (the build raised before the expunge: stored redacted at once) and
`n2-unrelated-purge` (the source expunged at the lowered build, the build raised, an unrelated page expunged:
still whole). Each asserts its fact, the same in both worlds. The generator cannot draw `n1-empty`'s expunge (it
draws only target lists that are not empty); a history can hold it, so no contract change was needed.

**Seeded faults** joined: X6 (an expunge naming no entity accepted) and D4 (a purge redacts a waiting change the
build cannot read; the patch keeps the build check and drops its skip, so the tree still builds with warnings as
errors). Their rows are in the table above.

**The forgery collision (M56).** Forged copies at other coordinates of two neighbouring changes of A's stream,
delivered to B, the later first (`forge-k1-k-held`: the page's creation, then the project's; `forge-k1-k-page`: the
revision, then the page). Against the build before the merge: **the model rejected the second as
`CoordinatesReused`, the product as `Fault`**, reported at step 6. After M56 both reject both as `Fault`, clean.
In the other order (`forge-k-k1-held`) and with B not yet holding the originals (`forge-k1-k-unheld`, both
forgeries skipped) both builds are clean. No survey drew it: before M56 the model's forged sequence was the
original's plus 10^9 plus the receiver's count of forgeries, so two forgeries collide only when the second is the
next forgery at that receiver and its original is exactly one below the first's in the same stream. The generator
draws a forgery as one of four kinds, from any change of the history, in the exchange family's last branch, so two
consecutive `Other` forgeries of adjacent changes of one stream, the later first, are too rare to meet in 150
histories.

**One shape more, reported and not fixed** (the lead's): a change waiting for a dependency that a local write at
the receiving site then supplies. B creates a membership of a user in a project (B#1's stream), is backed up and
restored replacing, and B#2 changes the membership's role; A pulls only that change, which waits at A for the
membership row (`MissingDependencies`), since B#1's creation is in another stream; A then creates the same
membership itself (the row's identifier is derived from the project and the user, so both sites mint the same
one); then a label at A; then a pull of everything.

| Moment | `local-supplies` (the build as it was): product | model | `local-supplies-lowered` (A's build lowered to one that cannot read membership changes before the local write): product | model |
|---|---|---|---|---|
| after the local write | still waiting, `MissingDependencies` on the row (cursor applied 2 of 3) | released in the local write's transaction, with no disposition recorded (cursor applied 3 of 3) | still waiting, `MissingDependencies`, no alert | judged again: waiting as `UnknownOperation`, nothing missing, `BufferedUnknown` raised |
| after one more local write | the same | the same | the same | the same |
| after the next exchange | released at the handshake, `Superseded` | (released before) | judged again at the handshake: `UnknownOperation`, `BufferedUnknown`; B#1's creation then waits `UnknownOperation` too | the same as the product |

**Both differ at the local write** (step 11), and agree again after the next exchange. The question is whether a
local write that supplies what a waiting change waits for judges it: the model judges it there (under the build
then), the product only at an exchange. Decision 74's added sentence says a waiting change is judged when it is
next judged; it does not say whether a local write is such a moment. Not excused; neither history is a fixed one.


**Surveys after the merge** (survey mode, nothing excused, one at a time, under load):

| Survey | Weights | Clean | Compared to the end | Time | Excluded |
|--------|---------|------:|--------------------:|-----:|----------|
| c | the default, with the shapes, seeds 1 to 150 | 150 (100 %) | 150 (100 %) | 2239 s | F63 9; decision 57's limit 8 |
| e | no shapes, seeds 1 to 150 | 150 (100 %) | 150 (100 %) | 1466 s | F63 9; F73 2 |
| n | round nine's generator, seeds 1 to 150 | 150 (100 %) | 150 (100 %) | 2336 s | F63 12; F73 3; decision 57's limit 10 |
| long | the long run's weights, seeds 1000 to 1059 | 57 of 60 (95 %) | 57 of 60 (95 %) | 1546 s | F63 5; F73 1; a P-8 tie decided by configuration identifiers 6 |

The convergence of ruling F7 (a newest instance replayed from an older instance of its peer) ran 1, 1, 7 and 2
times. **Three long-run seeds differ**, each the same against the build before the merge (so not the merge's), each
reduced with every comparison; none is excused:

- **1049** (reduced to six steps: a project, an embedding space and profile, a policy entry naming the profile at
  A, settled; a copy of the policy entry's change forged to B at other coordinates): B judges the copy, whose HLC
  equals the original's. **The product records it `Replayed`, the model `Superseded`**; both move the clock. D-7's
  case of an update with an equal HLC, for a relation row's write that arrives a second time under other
  coordinates.
- **1052** (reduced to eleven steps: B restored beside and degraded, so B#1 and B#2 both run; a page and a
  revision at B, the revision expunged; 91 days; A's clock stepped back an hour; an audit event at B; a
  convergence; a copy of the expunge's purge forged to the old instance B#1 with a dependency that never arrives):
  **the product buffers it `MissingDependencies` (on the page that never arrives) and moves the clock; the model
  buffers it `ClockSkew` and does not**, and B#1's `ClockSkewDeferred` alert differs accordingly. Which check comes
  first for a change that is both ahead and missing a dependency (T-4 against D-1).
- **1031** (reduced from 189 to 128 steps in 1164 s): at step 164 B's `ClockSkewDeferred` alert for origin A
  lists, **in the model, one change more than in the product**: a change of B's own stream (`siteB/#158#10`).
  It is not a waiting change, as first said here, but a stub B holds; see "Round eighteen, part four".

### Round eighteen, part four

Rulings: 1049 is the model's (D-7, M57); 1052 the product's (T-4: the skew check reads the change's own time and
nothing of its stream; decision 75, M59); the local write's shape the product's (D-5: a write of the site's own
judges nothing in the buffer; decision 75, M58). Timings under load, as before.

**Seed 1031, the cause on each side.** From the reduction's trace (the change the long run numbered `#183
siteB/#158#10` is `#128 siteB/#103#10` there, made at the same step):

- step 124: B#3 (incarnation #103, made by the restore of step 104) adds revision `r124` to page `g118`: a
  `PageRevision.AddRevision`, scope (X-9) the revision and its page;
- step 130: B#3 expunges `r124`; the purge (`siteB/#103#11`) stubs the revision's change in B#3's log;
- step 152 (a convergence): B#1 and B#2 receive B#3's stream; the revision's change arrives as a stub,
  `NoOpStub`, stored, the cursor past it. **It never enters the buffer.** The purge and what follows it wait
  `ClockSkew` (an hour past B's wall clock);
- step 155/156: A's expunge of the project (the race's second action) purges every page of it, `g118` among
  them; B#1 and B#2 receive the purges, which wait `ClockSkew`;
- step 164: 90000 s pass; the stub has been stored more than the bound of D-10 (24 h of running time, counted
  from step 152). Both add it to the alert of origin B (whose purge names the revision); **the model adds it to
  the alert of origin A too** (whose purge names the page), the product does not.

| | Product (`LostHistory.Report`, `Retention.cs`) | Model (`ClockAlerts` and `StubsNaming`, `SiteLogic.Clock.cs`) |
|---|---|---|
| what is reported | every stub row (`IsStub`), own included, with no entity of its scope in the purge set | every record not the site's own that was received as a stub (`NoOpStub`); the purge set is not read |
| the bound | running time since the stub was stored, past the bound | the same |
| the purges | those waiting in this instance's buffer as unknown or for skew | for each origin, its changes deferred for skew that are purges |
| naming | a purge names the stub when the entity it purges is in the stub's scope | the same |
| which alert | **the first such purge in the buffer's order** (by coordinates, so the origin with the lower site identifier first): that one purge's alert alone (line 461, `FirstOrDefault`) | **every origin** whose deferred purges name it (lines 511 to 520) |

They part at `Retention.cs` line 461 against `SiteLogic.Clock.cs` lines 511 to 520: one alert against every
origin's. The same split stands in the code, not met yet, for a change waiting on a missing dependency
(`Retention.cs` line 344, skew-deferred purges, the first; the model's `WaitingNaming`, per origin) and for a
message held redacted (line 400; `RedactedNaming`).

**The shortest history** (built by hand, twelve steps, the same difference): a project and a page at A,
settled; B backed up and restored beside (rejoining, degraded), so B#1 and B#2 both run; B#2 adds a revision to
the page; B#1's clock stepped back an hour; 120 s; B#2 expunges the revision and A the page; a settle (B#1 receives
the revision's change as a stub through A, and both purges, which wait for skew); 90000 s. At the last step the
model's alert for origin A at B#1 holds the stub, the product's does not. With A given the lower identifier the
product puts the stub in A's alert alone and the difference moves to B's; with A's purge received first the
product still picks B's (the buffer is read in coordinate order, not in order of receipt). **Why no survey of 40
steps met it**: it needs two origins whose purges are deferred for skew at one instance at once, which in a world
of two sites only an instance beside a restore can have (it receives its own site's newer incarnation); a revision
written and expunged there before anything carries it, so that it travels as a stub; that instance behind both
purges by more than the skew bound; and a day of running time with both still deferred. In 1031 these took steps
104 to 164; the generator draws them from separate families, with no shape that puts them together.

**Two lanes in the fixture.** What a run shares with another in the same process was read in the fuzzer, the
simulation and the product: every run builds its own worlds, product, model and oracle, and its own counters;
the fuzzer's project holds no mutable static state. What the simulation keeps for the whole process is a set of
keys taken by atomic increments (the names of the in-memory SQLite databases, of the model's stores, and the
tokens of the model's vault of seeds), held in concurrent dictionaries, which no comparison reads; the product's
static state is caches built once or per asynchronous flow. The environment read during a run names only what is
off in the suite (the trace, the race log, the statement inventory, the faults' mutations). The `Expected` checks
read each item's own report. The test classes of this assembly already run beside each other, each running the
oracle. So nothing shared needed a change: `FixedSeedRuns` now runs the set in **two lanes** (`Lanes = 2`, fixed),
each taking the next seed or history in the set's order, and gathers the reports and sums the counters in the set's
order whichever lane ran them; with one lane it is the old fixture. **Proof**: a scratch test wrote every item's
verdict, performed, skipped and compared counts, races, facts, its product, model and uncompared counters, the
summed counters in the order first counted and the floors' description, from three runs of one lane and four of
two: all seven identical (4902 lines). **Times**, one run at a time: one lane 721 s and 280 s, two lanes 200 s and
173 s, while another engineer's suites ran; then, back to back with the machine otherwise idle as far as could be
seen, **one lane 270 s, two lanes 159 s** (and 166 s just before). The cooperative race's watchdog (10 s of wall
time per turn) is the one wall-clock bound a run holds; no run came near it.

### Round eighteen, after decision 75

Decision 75: a copy of a write whose HLC the row holds is replayed, for every kind of row (D-7, R-1; M57); a write
of the site's own judges nothing in the buffer (D-5; M58); the skew check reads the change's own time and nothing of
its stream (T-4; M59). The model's fixes were merged at `00b8105`, a merge commit.

**Replayed** with every comparison after the merge: the reductions of 1049 and 1052, `local-supplies` and
`local-supplies-lowered`, and the 43 of decision 74's replay list: **all 47 clean and compared to their end**.
1031's twelve-step history differs as before, at its last step (the lead found the same of its reduction).

**Fixed histories** joined, each asserting its facts, the same text in both worlds:

| History | Fix | What it asserts |
|---------|-----|-----------------|
| `m57` | M57 (1049 reduced) | the forged copy of the policy entry's write: `ProjectModelPolicyEntry.SetMember Replayed` |
| `m58` | M58 (the lead's local-write shape) | after A's own write of the membership and after one more write, the change still waits `MissingDependencies`; the next pull releases it `Superseded` and the buffer is empty |
| `m59` | M59 (1052 reduced) | the forged purge at B#1 is buffered `MissingDependencies`, and B#1 alerts two `ClockSkewDeferred` of one change each, not of the purge |

`local-supplies-lowered` (the same as `m58` with A's build lowered) was replayed clean and is not a fixed history.
For `m59` the fact names the alerts and not the buffer: the product lists its buffer in coordinate order, the model
in its own, and the fact must be one text in both.

**Seeded faults** joined (one run through the faults script with `-Only`; baseline 71 runs, nothing found, 286 s;
the whole run 817 s, under load at times):

| Fault | Rule | First found by | Runs | Seconds | Found by |
|-------|------|----------------|-----:|--------:|----------|
| R3-D7-a-copy-of-a-policy-entry-write-whose-hlc-the-row-holds-superseded | D-7, R-1, decision 75 | `m57` | 69 | 232 | product against model |
| D5-D5-a-local-write-judges-the-buffer | D-5, decision 75 | core seed 31, step 29 (`m58` also finds it) | 3 | 33 | product against model |
| T3-T4-the-skew-check-reads-the-stream | T-4, decision 75 | `m59` | 71 | 249 | product against model |

D5's patch makes every local write judge the whole buffer, under the build the write names or the current one. A
first patch judged only what waits for an entity the write made exist, as a derived write does, and was not
found: an ordinary write names no build, so nothing was judged.

**One shape more, reported and not fixed** (the modeller's): an update of a project's model policy that comes before
the row's creation in HLC order, reached as `m58`'s shape is. B sets p2's policy (restricted), is backed up and
restored replacing, and B#2 sets it unrestricted; A pulls only that change, which waits for the row; A then sets the
policy itself (the row is created at A, later in HLC order), writes a label, and pulls everything. With A holding the
lower site identifier both worlds agree (the update `Superseded`, clean to the end), whether A wrote restricted or
unrestricted. **With B holding the lower identifier they differ at the last pull: the product records the released
update `Superseded`, the model `Applied`**, in the pull's outcome and in A's log; the row's fields agree. Not
excused; not a fixed history.

**Long-run seeds 1000 to 1059 again** (the long run's weights, survey mode, nothing excused, under load): **59 of 60
clean and 59 compared to their end**, in 1669 s; 1049 and 1052 are now clean; **1031 differs as before**, at step
164 (unruled; the cause on each side is above). Excluded: F63 5, F73 1, a P-8 tie decided by configuration
identifiers 6; the convergence of ruling F7 ran twice.

### Round eighteen, decision 75's second and third parts

Decision 75 (merged on `develop` in pull request 104) ruled the product's side of five more shapes, and the model
followed in two heads: M60 to M62 (`1d27470`, merged here at `e9444ac`) and M63 (`f5a7f97`, merged at `4a8efb6`).
M60: an update of a project's model policy that joins before the row's creation in HLC order holds no place of the
row's, and is superseded. M61: a stub the purge set accounts for, and a message held redacted an expunge accounts for,
join no report. M62: nothing is reported twice; a stub, a message held redacted or a waiting change goes with the
first waiting purge in D-5's order, and a waiting change named by purges of both kinds only to the report beside the
unknown ones. M63: the same as M60 for a directory principal (the model threw there). All timings below were taken
while another engineer's suites ran; none judges a budget.

**Replayed** with every comparison after the first merge: the 47 of part four, 1031's twelve-step history and its
lead variant, the shapes `s5a`, `s6`, `pol1`, `pol1b`, `pol2`, `pol2b`, part five's eight (`c1a` to `c4b`) and the
128-step reduction of 1031: **all 64 clean and compared to their end** (1746 s in all).

**Fixed histories** joined, each asserting its facts, the same text in both worlds:

| History | Fix | Shape | What it asserts |
|---------|-----|-------|-----------------|
| `m60` | M60 | part four's `pol2b` (B the lower site) | A's last pull: `from the buffer ProjectModelPolicy.Update Superseded` |
| `m61` | M61 | the lead's `s7-accounted` | B#1's alerts: one `ClockSkewDeferred` of 2, no stub |
| `m62-stub` | M62 | 1031's twelve steps (`s5`) | B#1's alerts: `ClockSkewDeferred` of 2 and of 3 (the stub once) |
| `m62-kinds` | M62 | part five's `c1a` | `BufferedUnknown` of 2 and `ClockSkewDeferred` of 2 (the stub with the unknown purge only) |
| `m62-message` | M62 | part five's `c2a` | `ClockSkewDeferred` of 2 and of 3 (the message once) |
| `m62-waiting` | M62 | part five's `c4a` | `BufferedUnknown` of 3, `ClockSkewDeferred` of 2, `WaitingForUnknownPurge` of 2 |
| `m63` | M63 | the principal shape below (A the lower site) | A's last pull: `Principal.Create Superseded; from the buffer Principal.Update Superseded` |

For `m62-waiting` the fact names the alerts and not the buffer, which each world lists in its own order. None of the
four M62 histories was dropped: each finds a fault no other of them finds (below). The fixture in two lanes took
173.0 s before the six histories of M60 to M62 and 179.3 s after (one run each, back to back); `m63` adds a few seconds.

**Seeded faults** joined, each a patch of `src` the script applies to a scratch copy:

| Fault | Rule | Found by (first, then also) |
|-------|------|-----------------------------|
| N-N3-a-released-policy-update-older-than-the-row-takes-its-coordinates | N-3, D-7 (M60) | `m60` |
| X7-D10-a-stub-the-purge-set-accounts-for-joins-a-waiting-purge | D-10 (M61) | `m61` (`m62-stub` does not find it) |
| D6-D10-a-stub-joins-every-waiting-purge-of-its-scope | D-10 (M62) | `m62-stub`, then `m62-kinds` and `m62-waiting` (`m62-message` does not) |
| D7-D10-a-stub-joins-the-first-waiting-purge-of-each-kind | D-10 (M62) | `m62-kinds` (`m62-stub` does not) |
| D8-D10-a-redacted-message-joins-every-waiting-purge-of-its-sources | D-10 (M62) | `m62-message` |
| D9-D10-a-change-waiting-for-an-unknown-purge-joins-a-skewed-one-too | D-10 (M62) | `m62-waiting` (`m62-kinds` does not) |
| N2-N3-a-released-principal-update-older-than-the-row-takes-its-coordinates | N-3, D-7 (M63) | `m63` |

The "found by" column is each history run alone with the patch applied. In the whole script each is found first by its own history: no history before it in the set finds it.

**The principal's shape** (M63; histories `qb`/`qa` in the round's working folder). B creates a directory user
(`ext0`), is backed up and restored replacing, and B#2 renames it, in its own stream; A pulls only that change; A
creates the same user (same directory key) itself; A writes a label; A pulls everything. Pulled alone the rename
waits for the row and moves A's clock, so A's creation comes after it in HLC order. For the other order, B#2's wall
clock is an hour ahead after a reboot when it renames: the change is deferred for skew at A (moving no clock), A's
creation comes before it, and an hour later the pull releases it. What the product records at the last pull:

| Order | Rename (B#2's) | B's creation, A the lower | B's creation, B the lower |
|-------|----------------|---------------------------|---------------------------|
| rename before A's creation | `Superseded`; it waited `MissingDependencies` | `Superseded` | `Applied` |
| rename after A's creation | `Applied`; it waited `ClockSkew` | `Superseded` | `Applied` |

At `e9444ac` the model threw (`KeyNotFoundException`) at the last pull in the first order, both site orders; at
`4a8efb6` all four are clean to their end. The modeller's sweep named three more kinds that can meet the shape; the
same shape built for each (a local user's credential, set again by B#2; a profile's access row; the active chunking
configuration, a setting) gives the same table at `4a8efb6`, all twelve clean to their end: the change written
first by B#2 is `Superseded` where its HLC comes before A's creation and `Applied` where it comes after, and B's own
creation is `Superseded` with A the lower site and `Applied` with B the lower. Everything here follows D-7 and N-3
(registers by HLC, the row's coordinates to the lower site).

**Long-run seeds** (the long run's weights, survey mode, nothing excused). **1000 to 1059 at `4a8efb6`: 60 of 60
clean and compared to their end** (1498 s); 1031 is clean. **1060 to 1119** (never drawn before), at `e9444ac`
(before M63; the product is the same at both heads): **55 clean, 57 compared to the end** (1411 s; corrected in part
eight: this line first read "57 of 60 clean"); 1089, 1091 and 1097 differ, and differ the same at `4a8efb6`; 1073
and 1085 fail in both worlds alike (the survey's own file names them; this account first left them out). Each was reduced and traced at `4a8efb6`; nothing is ruled, nothing proposed.

- **1097** (7 steps: 91 days pass; a settle; A's build set to rules `2:1`; 10 s; A's build set back to the current
  one; A backed up; restored replacing, stopped). A#2's running time after the restore: **product 91 days 10 s,
  model 91 days 0 s.** Setting a build of another rule version runs the product's re-projection step (P-9) in a
  transaction of its own (`SiteService.Upgrade`), which stores the running-time counter as every transaction does
  (K-2), so the backup holds 91 days 10 s. The model's `SetBuild` is a transaction that stores nothing ("a build
  replaced, as at a start: its re-projection is not a job", decision 58), so its backup holds the counter last stored
  at the settle. Without the first build change there is no re-projection and both agree.
- **1089** (12 steps: two restores replacing, then a race of A#2's pull of B#2, in batches of 3, delivered twice,
  stopping after one batch, against B#2's expunge of the project). Both worlds give the same outcome in both runs of
  the race, the same cursors and the same rows; **A#2's record of the head B#2 reported for B#2's stream differs:
  product 5, model 6.** The schedules took different numbers of turns (product 12 and 5, model 9 and 4). The race is
  compared by its outcome, which agreed, so no other schedule of the model was tried. B#2's expunge writes four
  changes (sequences 3 to 6); a reported head of 5 would mean the product's responder read its heads after three of
  them were stored, which is my reading of it and not traced further (the wire log was not taken).
- **1091** (15 steps). A's message x52 in conversation c15; A creates conversation c54; after a converge, B (B#2)
  writes x113 in c54 **in reply to x52, a message of another conversation.** **The product refuses it `Invalid`**
  (`Writes.Assistant.cs`: a reply must name a message of the same conversation); **the model commits it**: its check
  (`SiteLogic.Writes.cs`) asks only that the message replied to be held (D-1). The data model says a message holds
  `InReplyToId` and the assistant's architecture builds history from a question and the answer `InReplyToId` links,
  without a sentence on another conversation's message. The unreduced seed goes on to differ in the clock and a
  pairing conflict, which follow from the one write.

The whole faults script at `f8e8d01` (the final head's code): the baseline, 78 runs (13 core seeds, 2 extended, 63 histories), found
nothing in 290 s; **every one of the 57 faults was found by what its line names**; 7993 s in all. With the
reviewer's mutant, 11 of the 23 planted tests fail, as before.

### Round eighteen, part seven

Decision 76 (open as pull request 105, not merged when this was written) ruled seeds 1089, 1091 and 1097 of the
long run. Two were for the model (M64: the re-projection a build
of another rule version carries is a transaction the site commits and stores the running-time counter, K-2 and P-9;
M65: a message naming as its question a message of another conversation is refused as invalid, D-1). The third,
1089, was for the fuzzer: the comparison of a race. Every timing here was taken while another engineer's suites
ran; none judges a budget.

**The comparison of a race's state** (`Oracle.cs`, `TrialCompare` and `SearchModelRaceState`). R1 gave the model
another schedule only where the two worlds' outcomes of a race differed. Each implementation yields at its own
transactions, so one seed does not give the two worlds one interleaving, and a field that follows the interleaving
can differ while every outcome agrees. Now, where the outcomes agree and the state compared after the race differs
at the step's seed, the model's world is replayed to the step and the race run under up to 24 other seeds: the
n-th candidate runs every repetition under the n-th seed R1 would try for it (the step's own being the 0th). The
first candidate that gives the product's outcome and a state with no difference becomes the model's world; the
step is then compared once, against it. Where none does, the history ends with the finding `[race] a race state
the model did not produce in N schedules`, which shows every difference met at the step's seed and keeps their
lines for the reducer. A difference here is a finding of the comparison of product and model, or a conflict of the
pairing. Each candidate, and the step's own seed, is compared in a trial that pairs into a copy of the pairing
(`Pairing.Copy`) and puts back the findings, the excuses, the coverage and the state of the comparison as they
were, so a candidate not taken leaves no mark. The summary counts these races apart from R1's ("k of n race
state(s) settled by another schedule of the model (m schedules)"). R1 itself is unchanged: where the outcomes
differ, it still takes the first schedule that gives the product's outcome, and a state difference after it is a
finding of the comparison of product and model as before. Where R1's text of the runs agrees but the comparison of
the outcome itself differs (the outcome of one operation in the race), the outcomes do not agree, nothing is
searched, and the step's comparison reports it (`32b695e`; the first version took these over, and the whole
seeded-faults script showed it, below).

Two planted tests sit beside the oracle's others. A race of a revision at B against an expunge at A, whose outcomes
do not depend on the schedule; the model's pages are hidden in its state once a race has run in its world under
the seeds a function names (`PlantedWorld.Raced`). Hidden under the step's own seed only, the race's state is
settled by the first other schedule and the history is clean and compared to its end; hidden under every seed, it
is reported by the new finding, after 24 schedules. With the reviewer's mutant (the comparison of lines returns
nothing), **13 of the 25 planted tests fail**: the eleven of before and both new ones (the trial finds no
difference, so nothing is searched and nothing reported).

**Seed 1089** with the comparison (at `3a8f055`, before the model's fixes). The reduction (12 steps) and the whole seed
(141 steps) are both clean and compared to their end: one race state settled by another schedule of the model, the
fifth tried (seeds 12484112295958684125 and 18263469283141733790 for the two repetitions). The product's run
strings are `F S S S S S F S F F F F` and `F S S S S`; the model's at the step's seed `F S S S S S F F F` and
`F S S S`, and in the schedule taken `S F S S S F F F S` and `F S S S`. With it, A#2 records 5 as the head B#2
reported for its own stream in both worlds (the product's 5, where the model's step's seed gave 6), and every
outcome is the product's. So a schedule of the model gives the product's record, as the lead's reading of the
trace expected: a responder may report its heads between the expunge's last purge and its audit event. Nothing else
ends differently: the fixture in two lanes gives the same result for each of its 78 items, coverage included,
before (`3180b16`) and after (`3a8f055`); the extended seeds 22 and 198 are clean with no race replayed for state;
and of seeds 1000 to 1119 only 1089 meets the new comparison (seeds 1044, 1046, 1056 and 1104 meet R1, as before).
Of those 120, 116 are clean; 1091 and 1097 fail as decision 76 expected before the model's fixes, and 1073 and 1085
fail in both worlds alike, as they do on the build before the comparison and on part six's builds (below).
The fixture took 262.0 s before and 185.9 s after, one run each under a load that changed between them: the two
figures judge nothing.

**The model's fixes** M64 and M65 (`3b370fd`, merged at `cf1cf64`). Replayed with every comparison at the merge:
`red-1097`, `red2-1091` and `red-1089`, the whole seeds 1091, 1097 and 1089, and the 64 histories part six replayed:
**all 70 clean and compared to their end** (1134 s in all; 1089 and its reduction each with one race state settled,
five schedules).

| History | Fix | Shape | What it asserts |
|---------|-----|-------|-----------------|
| `m64` | M64 | seed 1097 reduced (7 steps) | A#2's running time after the restore: `running time 91.00:00:10` |
| `m65` | M65 | seed 1091 reduced (15 steps) | B#2's message answering another conversation's message: `refused Invalid, nothing logged` |
| `race-1089` | the comparison of a race's state | seed 1089 reduced (12 steps) | after the race, the heads A#2 records B reported: `heads reported 2, 5, 5, 10` |

`race-1089` holds the comparison steady: both implementations are deterministic for a history, so the product's
schedule at the race's seed and the model's search give the same result each run; without the comparison of a race's
state the history fails at its race. It has no seeded fault: what it holds is the oracle's, not a rule of `src`
(the planted tests hold the comparison against a mutant of the oracle).

| Fault | Rule | Found by |
|-------|------|----------|
| K3-K2-the-reprojection-stores-no-running-time | K-2, P-9 (M64) | `m64` (`m65` and `race-1089` do not) |
| D10-D1-a-reply-to-another-conversations-message-accepted | D-1 (M65) | `m65` (`m64` and `race-1089` do not) |

**Long-run seeds** at `cf1cf64` (the long run's weights, survey mode, every comparison, nothing excused): **1060 to
1179, 116 of 120 clean, 118 compared to their end** (2811 s). 1089 and 1165 each settle one race state with another
schedule of the model (5 and 11 schedules); 1104, 1124 and 1157 meet R1 as before. At `32b695e` (below), which only
narrows when the comparison of a race's state runs, 1089 and 1165 give the same lines. Four fail; each was reduced
(at `cf1cf64`) and the two of product against model traced; nothing is ruled, nothing proposed.

- **1148** (31 steps after reduction; the difference is shown at the history's last step, where `Removals` is
  compared). B#1, an instance left retired and self-fenced by B's restore beside, holds A#2's creation of page g78
  and its revision buffered for the project. A expunges g78; at a settle B#1 receives the message that draws on r78
  and then the purge: in both worlds the purge applies and releases the creation and the revision as `NoOpPurged`.
  **The model records a removal of the revision's row** at B#1 (`Purge` of the page, table `Revision`, the
  revision's row only, not the page's); **the product records none** there: B#1 never applied the creation of g78
  or of r78, which left the buffer only as `NoOpPurged`. The model writes such a record in `RecordStubRowRemovals`
  (X-6, X-5, K-3, decision 55: "a stub row held before a transaction and gone after it, because the purge of the
  entity it belongs to applied, is a removal recorded under that purge"; and "the record of removals names rows the
  instance held") and in the recomputation of the purge set (`Recomputation.cs`); I did not trace which of the two
  wrote it, nor how the model's B#1 came to count a row of r78 as held. The product's reading rests on the same
  words: the instance held no row of r78.
- **1161** (61 steps after reduction; at the last step, `Removals` at A). Both worlds record the same removals; the
  two chunk removals of the purge of revision #58 are listed in opposite orders (the product first lists the chunk
  removed once already as derived rows, the model the other). A chunk's identifier is each implementation's and
  unpaired. (Corrected in part eight: the record is not compared by place; see part eight.) The contract says of
  the record "every removal of a replicated row at the site so far, with its cause (K-3)", and fixes no order among
  the removals of one transaction.
- **1073** (6 steps) and **1085** (6 steps) fail in **both worlds alike** (no difference between product and model):
  the comparison of sites and the invariants at rest. In 1073, A restarts after two hours' downtime and writes; B's
  wall clock jumps 90 s forward, so B is read-only for the jump; the convergence point sets A's clock back to B's,
  A's changes reach B deferred for skew, and the acceptance of the skew at B is refused (`ReadOnly/ClockJumped`):
  the convergence point has no step that ends a jump's read-only state, and the invariant expects the override to
  run at every instance not fenced. In 1085 (B backed up and restored, B stopped, A backed up and restored
  rejoining, then the convergence point), both worlds report "A#2 left Replaying" after settling; I did not trace
  why the convergence point leaves it so. Both look like the instrument's matter, not a difference of the two
  implementations. Part six's own survey file names both as failed at `e9444ac` (55 clean, 57 compared to the
  end); its account read "57 of 60 clean". Nothing changed between the two parts (corrected in part eight).

**The whole seeded-faults script.** At `cf1cf64` (8635 s): the baseline found nothing (81 histories, 298 s) and
58 of 59 faults were found by what each names; MA-X4 was found by `n61` at step 98 as before, but as `[race] a race
state the model did not produce in 24 schedules`: R1's text of the race's runs agreed, the outcome of its second
operation did not, and the comparison of a race's state took the difference over. `32b695e` restricts that
comparison to races whose outcomes agree in full (above). At `e7848bf` (code as `32b695e`; 8501 s): the baseline
finds nothing (81 histories, 298 s) and **all 59 faults are found by what each names**, MA-X4 again as
`[product-model] outcome differs at second` (history 24, seed 61), K3-K2 by `m64` and D10-D1 by `m65`. At
`32b695e`, seeds 1089 and 1165 give the lines they gave at `cf1cf64`.

**The checks** at `32b695e`, outside the repository: the whole solution builds with `-warnaserror`, 0 warnings;
`dotnet format --verify-no-changes` finds nothing; the fuzzing suite passes 195 of 195 (182 s); `Alexandria.Core.Tests`
passes 182 of 182; the reviewer's mutant fails 13 of the 25 planted tests, the same 13 as at `3a8f055`. No test process
was left. Every time here was taken under another engineer's load.

### Round eighteen, part eight

The lead's rulings on the four seeds part seven left (1148 for the model as M66, decision 77; 1161 and 1073 for the
fuzzer; 1085 to be traced). Every timing here was taken under another engineer's load; none judges a budget. A
survey is given in its own two figures, clean and compared to the end, with every seed that is not clean named.

**Seed 1161: not changed, and why.** The ruling reads the record of removals as compared by place. It is not:
`Canon.Render` renders the record as an unordered list (`SortUnordered`): its items are sorted by their text with
unpaired identifiers read as `?`, then by how often each occurs, then by the text itself, which still holds each
world's own identifier. The two chunk removals of one purge read alike under `?`, so their order falls to the last
key, each world's identifiers, and the ordinals the line then gives (`?1`, `?2` by first appearance) follow that
order. The 1161 lines show it: both lists run `DerivedRows` first, then purges of `Attachment`, `Page`,
`PageRevision`, in the order of the text, not of the record. So the record is compared as a multiset already, paired
items included (their order is not compared now, which the ruling assumed it was), and the difference comes from how
ties among items alike under `?` are broken and numbered. The ruling's premise differs from the instrument's reason,
so, as the ruling asks, nothing was changed. Seed 1199 (part eight's survey) fails the same way at a page's purge.

**Seed 1073: the convergence point puts a jumped clock right** (`ba00225`, `Oracle.PutRight`). Built in the ruling's
first form, since what it needs is shown by both worlds: `ClockReadings` gives the wall clock read at the last
corroboration or acceptance and the suspend-counting clock read beside it, so the time the instance's own references
give is that wall clock plus the suspend-counting clock's advance since. Before the wall clocks are set to the
earliest, a running instance whose `ReadOnly` is `ClockJumped` has its wall clock set to it; where either reading is
not shown, or the suspend-counting clock stands below the one read then (an earlier boot), nothing is done. In 1073,
B (wall 00:01:31, corroborated 00:00:01 at 91.00:00:01, suspend-counting clock 91.00:00:01) is set to 00:00:01. The
reduction (6 steps) and the whole seed (151 steps) are clean and compared to their end. The fixture in two lanes
gives the same result for every one of its 81 items (verdicts, counters and coverage, so the floors and ceilings
too) before (`1a3d02c`'s code, 220 s) and after (`ba00225`, 261 s): no fixed seed or history meets a jumped clock at
a convergence point.

**Seed 1085: traced, not ruled, nothing changed.** The convergence point starts B#2 (B restored isolated, stopped
before its replay), heals every link, and in its two rounds: pulls B#2 into A#2 (`Unreachable`) and completes A#2
(`Replaying`); pulls A#2 into B#2 (`Unreachable`) and completes B#2 (`OpenIsolated`); pulls into A#2 again
(`Unreachable`), completes it (`Replaying`); enables B#2 (`OpenIsolated`, no refusal); then each settle is followed by
one more pull and completion of A#2, `Unreachable` and `Replaying` each time. The same in both worlds. The simulation's
semantics: an instance in maintenance "is unreachable as a responder", and an instance opened isolated "takes part in
no exchange until `EnableReplication`", whose first step is the incarnation call to the peer. A#2 (in maintenance,
replaying) needs B#2 to answer its replay; B#2 answers nothing until enabled; its enable needs an instance of A to
answer, and the only running one is A#2, in maintenance; A#1 and B#1 are stopped, and the convergence point starts only
the newest instance of each site. No order of the convergence point's present steps opens A#2: what would have to
happen first is that some instance of A answers B#2's enable, or A#2 completes without its replay. That the enable
stopped at the incarnation call is read from its outcome and the semantics; the trace does not show the call itself.

**M66** (`09d1fda`, merged at `67298b6`): `red-1148` (31 steps) and the whole seed 1148 (146 steps) are clean and
compared to their end. Fixed history `m66` (seed 1148 reduced, 27 steps performed, 4 skipped) asserts after the settle
at step 85 that B#1 records `no removal`. No seeded fault was added: the product's path for a change released from the
buffer as a no-op for a purged entity holds no row (`PurgeEffects.Apply`), and its record of removals is written only
where a row is removed (`ISiteWriter.Remove`), so a slip of the product that records a removal there would have to make
up a row; a fault that left the change buffered instead would be found first by many other histories, not by `m66`.

**Long-run seeds** at `9e228e2` (code as `67298b6`, the merge of M66; survey mode, every comparison, nothing
excused). **1060 to 1179: 118 clean, 119 compared to the end** (2789 s): 1073 and 1148 are now clean; 1161 differs
(as above, unchanged) and 1085 fails in both worlds alike (as above). 1089 and 1165 each settle one race state (5 and
11 schedules); 1104, 1124 and 1157 meet R1. **1180 to 1239** (never drawn before): **55 clean, 55 compared to the
end** (1577 s); 1184, 1204, 1216, 1221, 1231 and 1233 meet R1. Five differ; four were reduced and traced at
`9e228e2` (1199 is 1161's shape and was not reduced); nothing is ruled, nothing proposed.

- **1198** (6 steps: A backed up; 91 days; a settle; B prunes its log; A restored rejoining from the old backup,
  which the pruned-history check refuses in both worlds; then `replication enable` at A#2, asking to stop before the
  replay). Both refuse the enable as invalid (A#2 is not opened isolated). **The product reports the step as
  `Replaying`, the model as `PrunedHistory`**, while both worlds' A#2 shows restore step `PrunedHistory` after it.
  The product's `EnableTransaction` answers an invalid enable with `Progress(state, counter)`, built from the stored
  restore phase alone, without the mark of pruned history its adapter reads for that step (`ProductSite`: "stopped at
  step 3 reports `PrunedHistory`"); the model answers with the step the instance stands at. The words: the contract's
  `RestoreReport`, "where a restore or seed stands, with the instance it produced", and on `EnableReplication`, "a
  refused enable changes nothing".
- **1213** (8 steps: a conversation; a project and a page; the project expunged; a message citing the purged page's
  revision, stored redacted in both worlds; then a forged second write of that message's creation, rejected as a
  second write in both). **The product stores the rejected forged update `Whole`, the model `Redacted`.** The product
  derives a message change's form from its own payload (`PurgeForms.IsRedacted`: a payload read as a message payload,
  with its redacted flag); the model's `Scrub` stores redacted every change of a message it holds redacted
  (`redactedMessages.Contains(change.EntityId)`) and stores as such a change that arrived already redacted (X-7, "a
  message ... that drew on an expunged entity is stored redacted"). I did not establish which of the product's
  readings gives `Whole` for the forged update (its payload not readable as a message payload, or read with no flag).
- **1216** (12 steps: at A a space s6 whose active embedder is profile f7; f7 retired at A; settled; at B a second,
  external, embedding profile f40 for s6; a page and its generation published at B; settled; A publishes the
  generation's embeddings in s6). **The product refuses it as invalid, the model commits it.** The product judges the
  profile A runs for the space (`PublishEmbeddingsWrite.Validate`: `Embeddability.MayCompute` of the policy and the
  profile the space's role names, f7, and `Allows` is false for a retired profile): G-5, "the project's policy does not
  allow the profile this site runs for it, to which alone the text may be sent". The model's `PublishEmbeddings` checks
  the space served (active or warming) and the source's embeddability in the space, which holds through f40 (a profile
  allowed for the space), and does not judge the profile this site runs.
- **1233** (7 steps; a race of B#1's pull of A, which fences B#1 as retired, against B#1's expunge of a project with
  two pages, run twice). In the first run the product's expunge is stopped after its third purge (the project) and
  refused read-only, `IncarnationRetired`, with three changes and no audit event. In 24 schedules the model's expunge
  lists 0, 1, 2 or 4 changes (4: committed with its audit event), never three: the model yields only before a
  transaction (`ReferenceHost.Transact`) and each step of its expunge is one transaction, so the last purge and the
  audit event fall in one step there, while the product commits them apart and the fence can fall between them. The
  words: X-4 (each purge a transaction of its own) and X-7 (an expunge stopped part-way, its audit event). Read from
  the outcomes tried and the code; I did not trace the model's expunge step by step.
- **1199** (not reduced): `Removals` at A at step 125, the two chunk removals of a page's purge in opposite orders,
  the shape of 1161.

**The whole seeded-faults script** at `2dcf98b` (code as `9e228e2`; 8872 s): the baseline finds nothing (82
histories, 298 s) and **all 59 faults are found by what each names**, each by the same seed or history and the same
finding as at part seven's head: the convergence point's new step changes what no fault meets.

**The checks** at `517c5ca` (code as `9e228e2`), outside the repository: the whole solution builds with
`-warnaserror`, 0 warnings; `dotnet format --verify-no-changes` finds nothing; the fuzzing suite passes 197 of 197
(200 s); `Alexandria.Core.Tests` passes 182 of 182; the reviewer's mutant fails 13 of the 25 planted tests. No test
process was left. Every time here was taken under another engineer's load.

### Round eighteen, part nine

The lead's rulings on the seeds part eight left (1161 and 1199, 1085, 1213 and 1233 for the fuzzer; 1216 for the model
as M67; 1198 for the product as finding 147; all under decision 77). Every timing here was taken while other people
used the machine; none judges a budget. A survey is given in its own two figures, clean and compared to the end, with
every seed that is not clean named.

**What changed, and why.**

- *Seeds 1161 and 1199: unordered items named apart from raw identifiers* (`Canon.Marked`, `SortUnordered`). Items of an
  unordered list that read alike with unpaired identifiers as `?` were ordered by the text itself, which holds each
  world's own identifier, so the names `?1`, `?2` followed each world's minting. They are now ordered first by where
  else in the list their unpaired identifiers appear (the context key: for each unpaired identifier of the item, the
  other items holding it, read under `?`), added after the lead's check of seed 1216, where three chunks removed alike
  as derived rows, one of them purged again, otherwise sorted by identifier; and where that still ties, by their text
  under the ordinals the last rendering gave, rendering and naming again until nothing moves (at most 8 times).
  Planted tests: the 1199 shape in two orders compares equal; `D x, P x, P y` against `D x, P y, P z` is still found;
  the 1216 shape compares equal and the same shape where the other world's purge repeats no chunk is still found.
- *Seed 1085: finding 63's shape excused at rest* (`WaitingOnIsolatedPeer`), under its own coverage key with ceiling 0,
  as described under "Exclusions". No fixed item meets it.
- *Seed 1213: the held form of a forged second write is not compared* (`LogView` prints `form-of-a-forgery`); the rest
  of the line is. (Lifted since: "The model ahead of the product, and the product caught up".)
- *Seed 1233: the race search covers the orders*: each schedule tried gives an order of the model's points not tried
  before; up to 252 distinct orders every one is tried, otherwise 24.
- *M67* (merged at `af0b129`): fixed history `m67` (seed 1216 reduced, 12 steps) and seeded fault G9-G5.
- *Finding 147* (the product's fix, merged at `9f051b4`): the reduction of 1198 (6 steps) and the whole seed (139 steps)
  are clean and compared to their end. Fixed history `f147` (seed 1198 reduced) asserts at step 94 that A's refused
  enable reports `PrunedHistory` and the instance stands at pruned history, in both worlds; seeded fault I5-I7 puts the
  product's answer back to the stored restore phase and is found by `f147` at step 94 (`outcome.Step`, `Replaying`
  against `PrunedHistory`). No other fixed item meets a refused enable at pruned history, so without `f147` nothing
  would catch it.

**Counts**, read from the files: 13 core fixed seeds, 2 extended, 69 fixed histories; `tools/fuzz/faults/` holds 63
patches and `faults.txt` lists 61 (OF2 and OF7 are kept and not run).

**The fixture in two lanes** at `5ef94d0` (174.6 s): every one of the 80 items of part nine's earlier run gives the same
verdict, counters, coverage and facts; `m67` and `f147` are new, and every sum that changed changed by exactly their
counters.

**Seeded faults: the 25 the changes can reach** (`run-seeded-faults.ps1 -Only`, the tree as `5ef94d0`; 5580 s). The
baseline finds nothing (84 histories, 389 s), and **all 25 are found by what each names**. Chosen because their
catching passes through a changed part: the findings in unordered records of changes, alerts, generations, prunings,
purges or audit events, where items alike under `?` meet (OF6, D3, D5, X7-D10, D6-D10 to D9-D10, T2, G4, G5, G6, G8, K,
K2, OF2b, OF8); the findings in `Log` (PF5, D4-D9); the race search (OF7b, X5-X8, and MA, found inside a race); the
invariants at rest (MX7, the only fault run with them); and the two faults of decision 77 (G9-G5, I5-I7). The 23 that
ran before are found by the same seed or history and the same finding as at part eight's head; the race findings now
read "210 schedules (210 distinct order(s) of 210, all of them)" for OF7b (24 schedules before) and "15 schedules (15
distinct order(s) of 15, all of them)" for X5-X8. G9-G5 is found by `m67`, I5-I7 by `f147`. Since `m67` and `f147`
stand after `race-1089` and before `m66`, and no fault was caught later than `m65` at part eight, their place changes
which item catches no other fault.

**Long-run seeds** (survey mode, every comparison, nothing excused), from copies of one build of `5ef94d0`, run as
shards of one range at a time. **1060 to 1239: 180 clean, 180 compared to the end** (three shards of 60, each "60
clean, 60 compared to the end"): 1085, 1161, 1198, 1199, 1213, 1216 and 1233 are clean. **1240 to 1359** (never drawn
before): **116 clean, 119 compared to the end** (shards "39 clean, 39 compared to the end", "39 clean, 40 compared to
the end", "38 clean, 40 compared to the end"). Four are not clean; each shows its first finding again when replayed
alone, and each was reduced and traced. Nothing is ruled and nothing changed for them.

- **1248** (11 steps): B's reconciler queues a source for local embedding (`QueuedForLocalEmbedding` alike in both);
  B then publishes that source's embeddings itself, committed alike. **The product then shows nothing due, the model
  still the source** (`Derived.DueForLocalEmbedding`). The product removes the entry when a site's own publication
  commits (`PublishEmbeddingsWrite`, `RemoveDueEmbedding`); the model rebuilds the queue only when its reconciler runs.
  The contract's field is "what the reconciler has queued for local embedding (G-7)"; G-7 does not say whether a site's
  own publication takes a source off it.
- **1300** (60 steps, 45 performed): both worlds alike, though the survey printed only the product's lines (it lists
  the first findings). At the convergence point an older instance of B, stopped by the pruned-history check, in
  maintenance and with no incarnation adopted, holds changes for skew; the convergence point's acceptance of the skew
  there is refused `NotAdopted` in both (I-9). The invariant "nothing buffered at rest" excuses an instance fenced as
  retired and one whose acceptance the counter cannot stamp, not this one.
- **1345** (34 steps, 26 performed): both worlds alike, "a restore left replaying". Both sites' newest instances replay.
  The convergence point replays A's from the newest answering instance of B (`ReplayPeer`), which holds nothing of the
  stream the mark still needs; the excuse of decision 57 does not apply because `OpenHolderInReach` finds an older
  instance of B, open and fenced as retired, that holds it. The fuzzer's two choices of a holder disagree. In a scratch
  build where `ReplayPeer` prefers an answering instance that holds what the mark needs, the whole seed is clean and
  compared to its end; that change is not made.
- **1347** (64 steps, 54 performed): both worlds alike, "sites differ after settling". Both sites' newest instances
  replay under decision 57's limit, A's only other instance is stopped, and two older open instances of B, which no
  instance of A answers, are never told that they are retired; comparison 3 compares them with each other.

**Checks** in a scratch tree at `3a77904`, removed afterwards: `dotnet build tests/Alexandria.Fuzzing -c Debug
-warnaserror` gives 0 warnings and 0 errors; `dotnet format --verify-no-changes` on `FixedSeedTests.cs` exits 0; the
fuzzing suite passes 214 of 214 (191 s); `Alexandria.Core.Tests` passes 182 of 182. The reviewer's mutant, applied at
`3a77904`, fails 17 of the 34 planted tests, among them the part-nine tests of records of removals, the forged second
write's held form and the race search. No test process was left.

**Not covered.** The whole seeded-faults script was not run at this head (it is kept for the gate): of its 61 faults,
the 25 the changes above can reach were run and 36 were not. No fixed item meets finding 63's shape at rest, so the new
exclusion is counted (ceiling 0) and not exercised by the fixture. The four seeds of 1240 to 1359 above are open.

### Round eighteen, part ten

The twelve seeds the hosted survey of 1360 to 1959 left (600 planned, 600 ran, 588 clean, 590 compared to the end), and
the lead's rulings F-1, F-2 and F-3 on part nine's 1300, 1345 and 1347. Every timing here was taken while other people
used the machine; none judges a budget. Nothing was changed for the twelve and no ruling is proposed for them.

**The twelve, replayed alone on this machine** (from one build of `5ef94d0`): each shows the same step count and the same
first finding at the same step as the hosted run's file, and each seed's whole block, times removed, is the same text as
the hosted shard's; for 1801 the only difference is the source paths in the model's stack trace. No seed differs between
the two platforms. Each was reduced (at most four at once) and the reduced history replays to the same first finding.
Grouped by cause, as traced; nothing below is ruled.

- **1418, 1519, 1940** (5, 5 and 5 steps): a page created with a requested parent the site holds in another project. The
  product refuses `Invalid` (`CreatePageWrite.Validate`); the model commits the page displaced at its project's root
  (P-2). The contract lists no such refusal.
- **1466** (10 steps): P-8 decided by configuration identifiers (no active configuration, equal versions); each world
  collects the generation its own identifiers make inactive. The exclusion of such ties leaves out `State` and `Derived`,
  not the chunk collection's outcome. A gap of the fuzzer's exclusion.
- **1637** (13 steps): a project deleted with a source whose older generation has chunks; 91 days later chunk
  collection. The model's inactive time starts at the delete and it collects; the product notes no source for a project
  row's write, so its time starts at the collection's own refresh, and it collects nothing (G-6). With a collection
  added just after the delete, the history is clean to its end.
- **1530** (15 steps): B first held a generation 91 days before; its source stopped and started again lacking vectors.
  The product counts the grace period from when the site first held the generation (G-7's text) and queues; the model
  counts from when the source last began lacking and waits. With an hour added before the reconciler, clean. Not 1248's
  cause (1248 turns on a site's own publication and the queue).
- **1801** (11 steps): an attachment expunged again at a seeded instance that knows it only by its purge set. The model
  throws ("The root of a purge of a Attachment is Page", from its purge-root fallback); the product refuses `Invalid`.
  The reduction has no forged step, so this is not the model's known open point about forged second writes.
- **1876** (9 steps): a page deleted at both sites at the same HLC; A's delete wins the tie and was stored first. Both
  worlds age from the winning delete and purge alike; the retention invariant ages from the delete stored last and
  accuses. A gap of the fuzzer's invariant.
- **1543** (98 steps, at the reducer's 20-minute cap): one retention run purges the same three pages in both worlds, two
  in swapped order (the product by identifier, the model by creation coordinates); X-4 fixes an order only within one
  project's content. The purge coordinates then pair different pages.
- **1686** (13 steps): a restore with its mark pending pulls a peer that has pruned. The model stops at pruned history;
  the product stays replaying, counting only streams below the mark (I-7: "or any stream while the mark is pending").
- **1890** (2 steps): an enable at a site that is not isolated, refused `Invalid` in both; the product had first asked
  the peer, recorded that the peer deregistered it and raised the alert. The contract: a refused enable changes nothing.
- **1900** (9 steps): cause not found. After the convergence point's first settle, at which every exchange is alike,
  the product's B shows an active pruned-history alert and the model's does not yet, so the convergence point seeds B in
  the product's world only. Which stream raises the product's alert was not identified.

**Part nine's 1300: what E11 leaves out.** With a scratch probe beside E11 (not committed), on 1300 and on the survey
1240 to 1299: at every instance stopped by the pruned-history check with no incarnation, in both worlds, E11 leaves out
the clocks' last corroboration, the product's cursor of its own retired stream, the lag, the age held back by the peer,
the read-only reason (`Maintenance` against none) and, in 1263 and 1296, the mark (pending against captured). Seven of
those 60 seeds met such an instance; none left E11, and the three backups of one that were restored (1245, 1273, 1300)
gave instances again under E11, so none of those differences was ever compared later. Not ruled.

**What changed, and why** (the lead's rulings).

- *F-1 (seed 1300)*: the invariant's ClockSkew branch excuses an instance that has adopted no incarnation and whose
  acceptance of the skew at the convergence point the world refused `NotAdopted` (as the world answered it), counted as
  `Excluded F-1: ...`, ceiling 0. Planted tests: the 1300 shape (to its convergence point) is excused and counted; the
  same shape with the acceptance refused `Invalid`, or not refused, is reported.
- *F-2 (seed 1345)*: `ReplayPeer` takes, among the other site's instances that answer, the newest that holds what the
  mark still needs; failing one, the newest that answers; failing any, the newest instance. One function
  (`HoldsWhatTheMarkNeeds`) serves it and `OpenHolderInReach`. Planted tests: the 1345 shape settles and is compared to
  its end; the model's A#2 shown still replaying beside an answering holder is reported. The fixture in two lanes gives,
  item by item, the same text as part nine's run at `5ef94d0` (0 differences); seeds 1013 and 1345, replayed whole, are
  clean and compared to their end.
- *F-3 (seed 1347)*: the comparison of sites leaves out an open instance that is not the newest of its site while no
  instance of the other site answers, counted as `Excluded F-3: ...`, ceiling 0. Planted tests: the 1347 shape is left
  out and counted; with the model's A#2 shown open once the convergence point has settled for the last time, the older
  instances of B are compared and a difference planted at B is found. (Starting A's stopped instance instead dissolves
  the shape: both newest instances complete and the older ones of B are retired.)
- Every new planted test fails with the three changes switched off, each on its shape's own finding.
- No fixed history: each ruling's ceiling of 0 says the fixed set does not reach its shape; a fixed history that did would
  raise the counter above it.

**Counts**, read from the files: 13 core fixed seeds, 2 extended, 69 fixed histories; 63 patches, 61 run.

**Checks** in a scratch tree at the head before the format fix (the fix moves one initialiser to its own line): `dotnet
build tests/Alexandria.Fuzzing -c Debug -warnaserror` gives 0 warnings and 0 errors; `dotnet format --verify-no-changes`
on the four changed files exits 0 after the fix; the fuzzing suite passes 221 of 221; `Alexandria.Core.Tests` passes 182
of 182.

**Seeded faults: the 16 the changes can reach** (`run-seeded-faults.ps1 -Only`, the tree as `337cec6`; 2864 s). The
baseline finds nothing (84 histories, 323 s), and **all 16 are found by what each names**, each by the same first
finding at the same step as the hosted run of all 61. Chosen because their catching passes through a changed part: the
two first found by the invariant or the comparison of sites (MX7, C3); those of restores and marks, whose histories
pass the convergence point's replay (I, I2, I3-I6, I4-I6, I5-I7, OF3-I6); and those of skew and its acceptance, near
the invariant's ClockSkew branch (OF4, OF9, T3-T4, PF1, PF2, PF2b, D3-D10, D9-D10).

### Round eighteen, part eleven

The lead's rulings F-4 (seed 1466) and F-5 (seed 1876), the count of what leaves E11, and seed 1900, which part ten
left without a cause. Every timing here was taken while other people used the machine; none judges a budget.

**Seed 1900: the stream.** Found with a scratch probe (not committed) logging, in both implementations, what each side
of an exchange keeps of the other's report. At the convergence point A#3 (a restore in maintenance) pulls B; its request
reports A#2's retired incarnation's stream held to 2 and served from 3, and B holds that stream at 0: both worlds' B keep
the report and stand at pruned history from A (the product through `CannotServe`, the model in its peer record). In the
first settle B pulls A's oldest instance, whose incarnation B holds retired; its answer says the stream is held to 0.
The product keeps a report only when the peer's current incarnation answered it (`CreditedToCurrent`), so its alert,
read from the last kept report, stands; the model clears and recomputes what it holds of the peer's pruned streams from
every answer, credited or not, and the alert goes. So the convergence point seeds B at once in the product's world and
a round later in the model's. Not one of the causes part ten listed; not ruled.

**What changed, and why** (the lead's rulings).

- *F-4 (seed 1466)*: F2 carried through to chunk collection. For a source whose lexically active generation P-8 decides
  by configuration identifier, which of its tied generations a collection reports collected is not compared; nor, at
  such a source where either world collected one, the chunks its tied generations hold and the vectors of their output.
  An invariant reports a world that collected the generation its own P-8 names lexically active. Counted under F2's
  key. Planted tests: the 1466 shape is clean and counted; the model shown collecting the other generation is reported;
  at a source with no tie, a difference in what collection collected is reported.
- *F-5 (seed 1876)*: the retention age check takes an entity's latest delete by the order of the writes (its HLC, whose
  order breaks a tie by site and incarnation, as both implementations take X-3's latest delete record), not the row
  stored last. Planted tests: the 1876 shape is not accused; a purge before the minimum age of the latest delete is
  accused, an older delete of the same page beside it.
- *E11*: the coverage key `E11 left: ...` counts, once per instance, one compared in full at a step after one at which
  E11 applied to it or to the instance whose backup it was restored from. Over the fixed set it is 1, in
  `nopeer-adoption-first` (A#2's adoption refused by the counter, then made at the completion of step 18, after which
  the instance is compared in full); over the survey shard 1240 to 1299 it is 0, though nine of its seeds met E11.
- With the two rulings' changes switched off, four of the five new planted tests fail, each on its shape's own finding;
  the fifth (no tie, still reported) passes either way, as a guard that the change goes no wider.

**The fixture in two lanes** at `ec622ff`: item by item the same text as part ten's run, but for the three lines of the
new key's count in `nopeer-adoption-first`. **Survey 1240 to 1299** at `ec622ff`: "60 histories; 59 clean, 59 compared
to the end"; the one not clean is 1248, with part nine's finding (M68, not yet in).

**Seeded faults: the 14 the changes can reach** (`run-seeded-faults.ps1 -Only`, the tree as `ec622ff`; 3070 s). The
baseline finds nothing (84 histories, 774 s), and **all 14 are found by what each names**, each by the same first finding
at the same step as the hosted run of all 61: the faults of P-8's ranking and of chunk collection (G, G2 to G9) and those
of retention and pruning (K, K2, K3-K2, OF2b, OF8).

**Checks** in a scratch tree at `ec622ff`: `dotnet build tests/Alexandria.Fuzzing -c Debug -warnaserror` gives 0
warnings and 0 errors; `dotnet format --verify-no-changes` on the changed files exits 0; the fuzzing suite passes 226 of
226; `Alexandria.Core.Tests` passes 182 of 182. Counts unchanged: 13 core fixed seeds, 2 extended, 69 fixed histories;
63 patches, 61 run.

### Round eighteen, part twelve b

The lead's rulings F-6 (seed 1466) and F-7 (seed 1973), and an account of seed 1970. Every timing here was taken while
other people used the machine; none judges a budget.

**Seed 1970: why A#2 replays without end** (an account; not ruled). Reduced to seven steps: B is seeded twice from
the same export, the second seed stopping the first instance; the two new incarnations adopt at the same HLC (no time
has passed on B's clock and the exporter has been stopped since). At the convergence point A#2's request names the
first seed's incarnation as B's current; the identifiers decide the tie and the first is the higher, so B's newest
instance fences itself as retired when it answers (I-8), in both worlds at the same step. A#2's mark needs B's first
seeded incarnation, which only that stopped instance holds; the convergence point starts only the newest instance of
each site, so B's current incarnation as A#2 knows it never reports, and I-7's fall of the mark never comes. With that
instance started before the convergence point, the whole seed is clean.

**What changed, and why** (the lead's rulings).

- *F-6 (seed 1466)*: F-4 carried to the record of removals at the instance (the removals of the chunks and vectors of
  the tied generations one world's collection removed and the other's did not: the stretch the collection added, at
  most the chunks of those generations and the vectors of their output) and across a backup or export taken after such
  a collection: the instance restored or seeded inherits the sources and, where its record of removals begins with the
  one taken, the stretches. Counted as `Excluded F-6: ...`, ceiling 0. Planted tests: the removals of a tied
  generation only one world collected are not compared, and counted; a removal beside them is still reported; a
  restored instance and a seeded one each inherit the exclusion; a restored instance inherits the removals left out;
  an instance restored from a backup taken before the collection is compared in full.
- *F-7 (seed 1973)*: in the comparison of sites, a delete record whose coordinates are those of a forgery at other
  coordinates the harness delivered is left out, and the rest of the entity compared as before; pages, documents and
  projects alike. Counted as `Excluded F-7: ...`, ceiling 0. The generator is unchanged. Planted tests: the 1973 shape
  is clean and counted; a delete record missing at one site that no forgery explains is still reported; another
  register of the same document differing is still reported.
- With each change switched off, the tests of its clean shapes fail on their shapes' own findings, and the guards pass
  either way.
- Forged copies of other kinds of change at other coordinates, each in a nine-step history of 1973's shape: an update
  of a page or a document, a move, a restore, a delete of an attachment and a creation of a principal are `Replayed`
  at the instance (the row holds the original's HLC) and leave nothing; a creation of a label is `Superseded`; a
  creation of a page or a conversation is rejected. None leaves a difference between sites; the exclusion is not
  widened.

**Seeds 1466 and 1973** at `89c0619`, each drawn as a survey of one: "1 histories; 1 clean, 1 compared to the end",
with `Excluded F-6` counted 2 in 1466 and `Excluded F-7` counted 1 in 1973; their reductions replayed are clean and
compared to the end too. **The fixture in two lanes** at `89c0619`: the same text as part eleven's run, line for line.

**Seeded faults: the 14 the changes can reach** (`run-seeded-faults.ps1 -Only`, the tree as `89c0619`; 3060 s): the
faults of P-8's ranking and of chunk collection (G, G2 to G9), the attachment purge (X), the comparison of sites (C3)
and the delivery of copies (I2, OF5-D7, R3-D7). The baseline finds nothing (84 histories, 448 s), and **all 14 are found
by what each names**; the nine G faults each by the same seed and history as in part eleven.

**Checks** in a scratch tree at `793d633`: `dotnet build tests/Alexandria.Fuzzing -c Debug -warnaserror` gives 0
warnings and 0 errors; `dotnet format --verify-no-changes` on the changed files exits 0; the fuzzing suite passes 235 of
235 (part eleven's 226 and the nine new planted tests); `Alexandria.Core.Tests` passes 182 of 182.

**Seed 1970 ruled: F-8.** Both implementations do what I-4 to I-8 give; the finding is the fuzzer's own, since the
convergence point takes the newest instance of each site to speak for it and here that instance is retired. The
invariant "a restore left replaying" excuses the shape no wider than the ruling's four conditions (section 3, Invariants),
counted as `Excluded F-8: ...`, ceiling 0; the convergence point and the generator are unchanged. Planted tests (seed
1970 reduced, seven steps): the shape is excused and counted; with the holder started before the convergence point it
completes and counts nothing; with the model's newest B shown not retired, and with the model's stopped holder shown
running and open under another incarnation (an open holder in reach, built by a plant: no history drawn so far gives a
running, open instance of the other site holding the current incarnation's stream without being of that incarnation),
it is still reported. With the excuse switched off, the first fails, and so do the two guards, each of which first
runs the unplanted shape and requires it clean; the holder-started test passes either way. At the merged head with
F-8 (`570508d`) the nine seeds of part twelve, each drawn as a survey of one, are each "1 clean, 1 compared to the end"
(1970 with `Excluded F-8` counted 1); the fixture in two lanes gives part eleven's text, line for line.

### Round eighteen, part thirteen b

Accounts of four seeds not clean on hosted runners, and the lead's ruling F-9 (seed 2631). Every timing here was taken
while other people used the machine; none judges a budget.

**Accounts** (not ruled; nothing changed for them).

- *3148*: one acceptance of the skew releases a revision's purge and its page's purge in one transaction. The product
  records the removal of the stub row the first purge created and the second removed; the model records stub rows held
  before a transaction and gone after it, and splits a transaction per purge only for a pulled batch (decision 58). No
  rule says how a release by acceptance is split. The whole seed shows the same at step 61.
- *2843*: a restore whose peer registration was refused in maintenance pulls from an instance that serves none of a
  stream its mark needs and knows its incarnation retired. The product stops at pruned history; the model notes the
  pruned stream only against a peer row, so it does not stop and is refused as retired. The answer is credited, so the
  model's fix M77 does not bear on it; the model needed a peer row before M73 too. The whole seed shows the same.
- *2718*: the fuzzer's own. The convergence point seeds a site from the other site's newest instance, here one fenced
  as retired that lacks rows the current instance holds. Exporting instead from an instance of the other site that is
  open and not retired (a scratch probe, not committed) makes the reduction and the whole seed clean. The first finding
  moved from product against model to site against site at the merge of the model's fix M73.
- *3031*: the same choice of exporter, a retired instance in maintenance holding another instance's changes in its
  buffer for skew; the seed's rows carry that instance's adoption HLC in its site row, above the exporter's last HLC. The
  model adopts above the newest HLC its loaded rows hold (T-5), the product above the exporter's clock and its own site's
  adoption HLCs only (I-6, T-3). With the exporter an open, not retired instance the reduction and the whole seed are
  clean (the same scratch probe).

**Seed 2631 ruled: F-9.** A restore left replaying at a convergence point is excused when what its mark still needs of
each stream it has received and holds in its buffer for skew, its last acceptance of the skew was refused because the
logical counter cannot stamp (T-5), and its wall clock has not moved since: the counterpart of the excuse skew held at
rest has (section 3, Invariants). Counted as `Excluded F-9: ...`, ceiling 0; the convergence point and the generator are
unchanged. Planted tests (seed 2631 reduced, nine steps): the shape is excused and counted; with the model's restore
shown with a mark one above what it received, with the lowest needed change shown held as unknown, with its acceptances
shown refused for maintenance, and with its wall clock shown a second later after each refusal, it is still reported.
With the excuse switched off all five fail (the four guards each first run the unplanted shape and require it clean);
with the test of the mark dropped the first two guards fail, and with the test of the counter and the clock dropped the
last two. At the commit with F-9 the whole seed 2631, drawn as a survey of one, is "1 histories; 1 clean, 1 compared to
the end" with `Excluded F-9` counted 1, and its reduction likewise; the other eight seeds of part thirteen show the
same first findings as before; the fixture in two lanes gives the text of its run with F-8, line for line.

### Round eighteen, part thirteen c

The lead's ruling F-10 (seeds 2718 and 3031). Every timing here was taken while other people used the machine.

**What changed, and why.** The convergence point seeded a site the pruned-history check refused from the other
site's newest instance, whatever its state; in 2718 and 3031 that instance was fenced as retired (in 3031 also in
maintenance), lacked what the current instance held, and an operator would not have seeded from it. It now seeds from
the newest instance of the other site that answers (runs, neither in maintenance nor open isolated) and is not fenced
as retired, and the seeded instance replays from the same one; failing one, from the newest instance, as before. Each
seed exported from another instance than the newest is counted as `Convergence F-10: ...`, with no ceiling: it is a
choice of the convergence point, not an exclusion. The generator is unchanged. Tests (seed 2718 reduced, seven steps):
the shape comes to rest with the sites agreeing, counted in both worlds; with the model's other instance shown fenced
as retired once B has met pruned history, the model's world seeds from the newest and counts nothing while the
product's counts its choice. With the change switched off both fail: the first on the shape's own finding (the sites
differ at the audit events), the second because nothing is counted.

**Seeds.** At the commit with F-10, each drawn as a survey of one: 1385, 2631, 2718, 2727, 3031 and 3120 are "1
histories; 1 clean, 1 compared to the end" (2718 and 3031 with `Convergence F-10` counted 1, 2631 with `Excluded F-9`
counted 1); 3031 no longer reaches the adoption above another site's incarnation that the model's M79 is to settle.
2843, 2896 and 3148 still stop at their first findings, awaiting the model's M80 and M81 and ruling G-5. The
reductions of 2718 and 3031 are clean, F-10 counted 1 in each. **The fixture in two lanes** gives part thirteen b's
text, line for line: no fixed item seeds beside a newest instance that does not answer or is retired.

### Round eighteen, part fourteen b

The lead's rulings F-11 to F-14 on part fourteen's seeds, each no wider than the scratch probe that cleared its seed.
Every timing here was taken while other people used the machine.

- *F-11 (3206, 3454)*: the invariant on the collection of a tied generation reports only where the source is current in
  that world's state; one the projection does not hold is still reported. Tests (3454 reduced, 11 steps): the shape is
  clean; with the model's projections shown holding every source current once its collection has run, the collection is
  reported.
- *F-12 (3393)*: an unknown operation held at rest by an instance that is not the newest of its site and is stopped at
  pruned history is left out, counted as `Excluded F-12: ...`, ceiling 0. Tests (3393 reduced, 15 steps; the reduction
  of part fourteen, 62 steps, reduced again): the shape is clean and counted; with the model's older instance shown
  replaying instead, and with the model's newest instance shown holding what the older one holds as unknown, each is
  reported. With F-12 switched off the shape test fails on the seed's own finding (buffered at rest for an unknown
  operation, both worlds).
- *F-13 (3755)*: the first put-right pass of a convergence point also takes an instance in maintenance, counted as
  `Convergence F-13: ...`. Built as the probe first, it set the clocks apart in 3393 and in the fixture's `l62-probe`:
  there the pass read the clock of an instance under E11 (stopped at pruned history, or adopted no incarnation), whose
  readings the two worlds show differently and which E11 does not compare (3393's B#3: none in the product, a
  corroboration of March in the model). Such an instance is now left as before; that is narrower than the probe. Tests
  (3755 reduced, six steps): the shape comes to rest agreeing, counted in both worlds; with the model's instance shown
  with no corroborated wall clock it is left jumped, and what it holds for skew is reported.
- *F-14 (3439, step 109)*: the explicit pull at a site fenced as deregistered by its peer applies also where its row
  for the peer is not enabled; once the fence lifts the peer is enabled (or registered, where the row is deregistered),
  counted as `Convergence F-14: ...`. Tests (eight steps): B disables A, A deregisters B, B's pull meets the refusal, A
  registers B again and writes; the shape comes to rest agreeing, counted in both worlds; with the model's B shown fenced
  for a jumped clock instead, nothing is pulled for it and the sites are reported apart.

With F-11, F-13 and F-14 switched off together, their three shape tests fail on the seeds' own findings (the collection
invariant at step 98; the sites apart at the conversations with skew held at rest; the sites apart at step 9).

### Round eighteen, part fifteen

One short fixed history and one seeded fault for each of the product's findings 148 to 153 and the model's M68 to M83,
ruled under decisions 78 to 81, at the fuzzer branch with every fix merged (`005f8ae`). Each history is its seed's
reduction (rounds eighteen part nine to fourteen), except `m72`, built by hand. A product item's fault puts the
product's fix back; a model item's fault makes the product do what the model did before its fix. Every timing here was
taken while other people used the machine (their tests kept the processor about three quarters busy); none judges a
budget.

| Item | History (seed, steps) | What it asserts | Fault | Found by its history at | Also found by |
|---|---|---|---|---|---|
| 148 | `f148` (1637, 13) | step 85: the collection collects one generation, `n22` absent, `n24` held | G10-G6 | step 85, `outcome.GenerationsCollected` | none |
| 149 | `f149` (1686, 13) | step 99: the restore stands at pruned history | I6-I7 | step 99, `Replication` | none |
| 150 | `f150` (1890, 2) | step 168: the enable refused `Invalid`, no alert | I7-I6 | step 168, `Report.Alerts` | none |
| 151 | `f151` (1890, 8) | step 172: no alert, read-only `DeregisteredByPeer` | K4-K4 | step 172, `Report.Alerts` | none |
| 152 | `f152` (1530, 14) | step 144: nothing queued, `n113` absent | G11-G7 | step 144, `outcome.QueuedForLocalEmbedding` | none |
| 153 | `f153` (2896, 11) | step 123: the publication refused `Invalid` | G12-G5 | step 123, `outcome.Changes` | none |
| M68 | `m68` (1248, 11) | step 103: one source queued; step 114: B's publication, nothing due | G13-G7 | step 114, `Derived.DueForLocalEmbedding` | none |
| M69 | `m69` (1530, 15) | step 144: one source queued | G14-G7 | step 144, `outcome.QueuedForLocalEmbedding` | none |
| M70 | `m70` (1801, 11) | step 157: the expunge refused `Invalid` | X8-X7 | step 157, `[exception] product threw` | none |
| M71 | `m71` (1519, 5) | step 67: the creation refused `Invalid` | D11-D1 | step 67, `outcome.Changes` | none |
| M72 | `m72` (by hand, 11) | step 10: retention purges `g4`, then `g3` | X9-X3 | step 11, `outcome` (`delivered`) | none |
| M73 | `m73` (1900, 11; rebuilt at P1A-0, since a restore that rejoins now registers its peer) | steps 44 and 45: the alert of pruned history at B, before and after the answer of A's oldest instance; step 56: no alert at B, the instances' modes | I8-I7 | step 45, `outcome`, seen again with the fault in the model | none |
| M74 | `m74` (2490, 5) | step 25: the pull stopped (`PullerStopped`) | X10-X3 | step 25, `Replication.Cursors` | none |
| M75 | `m75` (2466, 3) | step 123: `u70` and `u74` a group at both sites | N3-N2 | step 123, `State.Registers.Principals` | none |
| M76 | `m76` (2076, 8) | steps 92 and 98: the running time 122 days, then 91 | K5-K2 | step 98, `Replication.Clocks.RunningTime.Elapsed` | none |
| M77 | `m77` (1385, 39; 36 performed) | step 175: A's restore open, the instances' modes | I9-I7 | step 175, `outcome` (`action`) | none |
| M78 | `m78` (2727, 12) | step 49: one source queued | G15-G7 | step 49, `outcome.QueuedForLocalEmbedding` | none |
| M80 | `m80` (3148, 8) | step 61: two removals, each the page's purge | D12-D10 | step 61, `Removals` | none |
| M81 | `m81` (2843, 49; 38 performed) | step 116: A's restore open, the instances' modes | I11-I7 | step 116, `outcome` (`action`) | none |
| M82 | `m82` (3439, 27) | step 87: the publication superseded, the alert `GenerationOutputDiffers` | G16-G3 | step 87, `Report.Alerts` | `m77`, step 175, `Report.Alerts` (first in order) |
| M83 | `m83` (2556, 14) | step 122: nothing queued | G17-G7 | step 122, `outcome.QueuedForLocalEmbedding` | none |
| M84 | `m84` (4296, 6) | step 171: no alert at B#2, read-only `Maintenance` | K6-K4 | step 171, `Report.Alerts` | none |

"Also found by" is the fixture in two lanes with the fault applied: every fixed seed and history, each to its first
finding. Every finding above is `[product-model]` but X8-X7's.

- *M79 has neither.* Its seed's reduction (3031) no longer reaches a seed adopting above another site's adoption: since
  F-10 the convergence point exports only from an instance that is open and not retired, and that shape needs an
  exporter whose rows hold another instance's adoption HLC above its own clock. Its fault, written first, was not found
  by the reduction and is not kept.
- *`m72`* is built by hand: two pages of one project created at A in one millisecond with identifiers falling, both
  deleted, and 91 days later retention at A. The oracle compares a job's purges and the log as sets, so the order of the
  two purges shows only in what a peer receives first; the history ends with B pulling one batch of two changes of A's
  stream (step 11), the first purge's transaction. Without that step X9-X3 changed only the fact at step 10, which the
  suite's assertion sees and the faults script does not.
- *X8-X7* makes the product take an attachment held only by its purge row as its own root, where the model before M70
  committed the expunge; the product's purge then throws, so the finding is the exception, at the same step.
- *D12-D10* is the nearest the product comes to the model before M80: the product's storage records every removal, so
  the removal of the stub row one release both made and removed is recorded as no purge's (cause `Other`) rather than not
  at all; `Removals` differs at step 61.
- *M84* was built last, after the model's fix (decision 82) was merged into the fuzzer branch (`e52a5e8`): `m84` is
  seed 4296's reduction. The fix was the model's alone, the product already right, so its natural fault would be in the
  model; K6-K4 is the nearest in the product: a pull refused as deregistered, or for a rule version, leaves a recorded
  refusal as not registered on the peer row, and with it the alert. At the merged head seed 4296 replays clean,
  compared to the end (197 steps, 160 performed, 37 skipped).
- *Facts*: `Purged` reads a job's report too; `Due` (what is queued for local embedding at a site) and `PrincipalKind`
  are new.

**Counts**, read from the files: 13 core fixed seeds, 2 extended, 91 fixed histories; 85 patches, 83 run.

**The fixture in two lanes**: 179.3 s at `005f8ae` and 215.2 s at `ea2ce47`, the second with the 21 histories, both
under load; `m84` was not in that run. Every item that ran before gives the same verdict; the new ones are clean and
compared to their end, with the steps and facts their expectations hold. No floor and no ceiling moved: every counter rose or stayed, the excluded
counters are unchanged (`Excluded F63` 1), and `Convergence F7` rose from 1 to 2, by `m77`.

**The seeded faults**: `run-seeded-faults.ps1 -Only` with the 21 new names, at `ea2ce47`: the baseline finds nothing
(105 histories, 606 s), and every one of the 21 is found, by the finding its line names, at the seed of its own history
but G16-G3's, which `m77` finds first (each 264 s to 512 s, all under load). K6-K4 at `c2817b6`, the merged head:
the baseline finds nothing (106 histories, 533 s) and K6-K4 is found at seed 4296 by the finding its line names (323 s,
under load). The whole script was not run.

**Checks** in a scratch tree at `ea2ce47`, and again at `c2817b6`, removed afterwards: `dotnet build tests/Alexandria.Fuzzing -c Debug
-warnaserror` gives 0 warnings and 0 errors, and so does each build with a fault applied; `dotnet format
--verify-no-changes` on `FixedSeedTests.cs` and `Facts.cs` exits 0; the fuzzing suite passes 297 of 297 (8 m 46 s,
beside the seeded-faults run), and 299 of 299 at `c2817b6` (7 m 57 s, under load); `Alexandria.Core.Tests` passes 182 of
182 at both. No test process was left.

**Not covered.** The whole seeded-faults script was not run (it is kept for the gate): the 21 new faults were, and the
61 that ran before were not. M79 has no history and no fault. The fixture's time with `m84` was not measured.

**Seeds.** At the commit with the narrowed F-13, each drawn as a survey of one: 3206, 3393, 3454 and 3755 are "1
histories; 1 clean, 1 compared to the end" (3393 with `Excluded F-12` counted 2, 3755 with `Convergence F-13` counted 1);
3439 stops only at its step-87 finding (G-3's alert after pruning, the model's M82) and 2556 at its step 122 (G-7, the
model's M83). **The fixture in two lanes** gives part thirteen c's text, line for line (with F-13 as the probe,
`l62-probe` failed at step 169 and `Convergence F-13` was counted once in the model).

## The second review of the fuzzer (rulings V1 to V8)

An independent reviewer attacked the changes of rounds fifteen to seventeen (findings F-A to F-H); the lead
ruled V1 to V8. Nothing under `src`, `Reference`, `Product` or the replication tests changed; the seeded faults
are patches the script applies and takes out. Timings were taken on the development machine, one run at a time,
possibly under load.

**V1 (F-A): identifiers of one millisecond fall as minted on a share of histories.** Rulings F1 and F5 had both
worlds mint identifiers of one millisecond in rising order, so mint order and identifier order were always the
same, and a product that kept insertion order where a rule asks for identifier order passed everything (the
reviewer's mutant kept a project's pages in insertion order for X-4 and passed the fixed set). The shipped
identifier source is random within a millisecond, so both orders occur in production. Now
`WorldSpec.OrderedIdentifiersFall` has the ordered identifier source count down within the millisecond (the
counter's complement), in both worlds alike; the fuzzer draws it from the seed (`WorldRun.IdentifiersFall`, from
its own derived stream, apart from the incarnation order: all four pairings occur among seeds 1 to 64), and a
history may name it (`History.IdentifiersFall`, kept in its JSON). The generator is unchanged: seeds 1 to 150
draw the same steps as before in each of the three surveys' weights (compared step by step). What the worlds do
with those steps differs wherever a tie falls to an identifier.

- Which order runs where. Core seeds falling: 148, 31, 79, 135, 26, 56, 136, 124, 132, 107, 63; rising:
  110, 20, 66, 50, 150, 16. Extended: 198 falling, 22 rising. Hand-built histories: `x7` and `x7b` name
  rising (the order under which they catch OF7b and D2); `x4-one-ms` names falling; every other history's seed
  (1, 31, 61, 62) draws falling. A test asserts both orders among the core seeds and among the histories.
- The fixed history `x4-one-ms`: three pages and two documents of a project created in one millisecond, then
  the project expunged; with identifiers falling, X-4's order is the reverse of insertion. Its fact is the purge
  order, `g5, g4, g3, d7, d6, p2`.
- The reviewer's mutant is the seeded fault `MA-X4-pages-kept-in-insertion-order`, found by product against
  model. **Its first finder is the race of the fixed history `n61`** at step 98 (250 s into its run of the
  faults script), which meets it in passing; **its holder is `x4-one-ms`**, the history built for it. Shown
  with MA applied over the 26 histories alone (every comparison): `x4-one-ms` fails at step 8, its expunge,
  by the X-4 invariant (`Product X-4 an expunge purged out of order`) and by product against model (the
  product purges its pages and documents in insertion order, the model in X-4's); `n61` fails at step 98; the
  other 24 run clean. With `x4-one-ms`'s identifiers set rising, MA passes it, compared to the end: the
  falling order is what catches it.
- The N-1 tie mutants (`ThenBy(Id)` dropped in the revision graph's head order, and in the page tree's cycle
  break) and the P-3 key tie (the lowest project identifier keeps a contested key) were each run over the
  whole fixed set (core, extended and the 26 histories, 47 runs, about 307 s each): **none was caught**. All
  three decide between rows whose HLCs are equal, and an HLC is unique per transaction (physical time, logical
  counter, site, incarnation), so a tie needs two such rows logged in one transaction. No write of the contract
  and no forgery logs two revision heads of one page, two parent registers forming a cycle, or two key
  registers of projects in one transaction. A shape that would reach them: a write or forgery that logs two
  such rows under one HLC, which the contract does not offer. They are not seeded faults.

**V2 (F-B): the rules of rounds fifteen to seventeen.** Two fixed histories from the reviewer's probes:
`d1-second-writes` (a label assignment, a role assignment and a group membership created at A, settled and
written again at B; a project's policy and a profile's access restriction each written twice; each later write
lists nothing its row's creation listed) and `x7-classes` (an expunge naming a page before a revision of another
page purges the revision first). Five seeded faults from the review's patches, and a sixth for the no-peer arm:

| Fault | Breaks | Found by | First at | Seconds (faults script) |
|-------|--------|----------|----------|---------:|
| PF1-T5-an-empty-write-accepts-the-time | T-5, decision 68 | product against model | `empty-update-peer`, step 10 | 255 s |
| PF2-T5-a-refused-write-accepts-the-time | T-5, decision 67 | product against model | `awaiting-invalid-peer`, step 10 | 247 s |
| PF2b-T5-a-refused-write-accepts-the-time-without-a-peer | T-5, decision 67 (the no-peer arm) | product against model | `awaiting-invalid-nopeer`, step 14 | 265 s |
| PF4-X7-the-expunge-outcome-drops-the-acceptance-event | X-7, decision 69 | product against model | `nopeer-expunge-first`, step 13 | 256 s |
| PF5-D1-a-label-assignment-update-lists-again | D-1, decision 69 | product against model | `d1-second-writes`, step 21 (its log) | 264 s |
| MX7-X7-the-expunge-ignores-the-classes | X-7, decision 62 | the X-4 invariant (`[invariant] Product X-4`) | `x7-classes`, step 7 | 129 s |

The sentence on D-1's update rule under "Round seventeen, after the model's fixes" is corrected: when written,
only a credential and a project membership held it.

**V3 (F-C): each hand-built history shows it reaches what it was built for.** `FixedSeedTests.Expected` holds,
for every hand-built history, the steps it performs and skips, exactly, and for those of rounds fifteen to
seventeen, `of2b`, `l62-probe` and the new ones a fact of its situation at the step that matters (the others,
`x7`, `x7b`, `e31`, `n61`, `d4-stub`, `g8-chunks` and `floors17`, a counter they were built to reach),
read in both worlds through `OracleOptions.Watch` (`Facts.cs`: the outcome, with what it logged; the clock's
corroboration and read-only reason; the restore's mode and mark; the buffer; the purge order). The test
`A_fixed_history_reaches_what_it_was_built_for` asserts both; `Every_fixed_history_states_what_it_reaches` that
none is left out. Shown: with the key step turned into one refused in both worlds (`nopeer-label`, its write
refused `Invalid`) the fact fails; with it skipped in both (`nopeer-expunge-first`, its expunge naming nothing
resolved) the count fails (15 performed and 1 skipped against 16 and 0). `awaiting-invalid-nopeer` is a fixed
history; PF2's no-peer arm alone (`PF2b`, the peer arm left right) fails it at step 14 and nothing earlier.
Incarnation order of the fixed histories, drawn from their seeds: rising for `x7`, `l62-probe` and `e31`; falling
for every other, among them the restore histories `x7b`, `n61`, `floors17`, `nopeer-adoption-first`,
`completion` and `completion-nopeer`. None also runs under the other order: the budget does not allow it (V8).

**V4 (F-D): D2.** The extended seeds' comment and "D2 at 77" above now name `x7b`, which finds D2 first, by
product against model (`relation-absent-row` also reaches it, by the product's own check). Extended seed 3 was the first finder of no seeded fault in this review's faults run (D2 first at `x7b`), so it left; the extended set is 22 and 198. The
gate's description ("How it runs") says the suite does not run the extended seeds, and that C1 and G3 are found
only by them. Shown: the C1 and G3 patches run over the suite's own set (the core seeds and the 26 histories, 43 runs) found nothing (142 s and 214 s); the faults script finds them at 22 and 198.

**V5 (F-E):** described under the oracle's site comparison: only the pairs that include the instance holding
skew are left out, each counted; a planted test (`Two_sites_planted_apart_beside_one_holding_skew_...`) is
reported by the comparison of sites, and fails against the oracle before the ruling.

**V6 (F-G):** described under the oracle: a ceiling per `Excluded` counter over the fixed set (F63 at 2, every
other at 0), the floors test failing on a rise. Over the fixed set now: F63 2, every other 0, each at its ceiling.

**Limits (V6's F-F and V7, not changed).**

- *The derived consequences of a P-8 tie.* Where two generations of one source tie under P-8 and each world
  decides by its own configuration identifiers, both worlds have their lexically active generation and
  `EmbeddableIn` blanked in state, and `FullTextIndexed`, `SemanticallyActive` and `DueForLocalEmbedding`
  blanked in derived rows. Each world's choice is held to its own identifiers by an invariant, but nothing
  checks those derived rows against the choice. No survey and no fixed history has reached a tie; the ceiling
  of 0 on `Excluded: P-8 decided by configuration identifiers ...` is what shows the day one does. (Since ruling
  F-4 of round eighteen's part ten, what chunk collection does to such a source's tied generations is left out and
  held to each world's own identifiers the same way; the hosted survey of 1360 to 1959 reached a tie in seed 1466.)
- *The ordered random source answers every 16-byte fill.* `WorldOrderedRandomSource` orders incarnation
  identifiers by giving every 16-byte draw the world's counter, so it also answers 16-byte draws that are not
  incarnations (the product's password salt is one), and those advance the shared counter in one world only.
  Harmless today: only relative order is kept, within a world, and the worlds are paired by names, never by
  the counter's values; a password hash, its salt with it, is each implementation's encoding and is not compared
  (E7). It would matter if a 16-byte draw that is not an
  incarnation came to be compared across the worlds, or ordered against one.

**V8: the budget.** With V1 to V3 the fixture took 273 s alone (18 seeds, 26 histories), over the target of 270 s. The
criteria of round seventeen were applied: a seed may leave if it is the first finder of no seeded fault and every
floor it alone held is held by a short history. The faults run below names the first finders among the core: 148,
135, 110, 31, 79, 20, 50, 56, 132, 16 and 66; the others are 26, 150, 136, 72, 124, 107 and 63. A scratch test
listed what each seed alone holds: 135 holds nothing alone but finds I and I2; of the seven that find nothing, 72
(about 7 s) alone held one floor, `Refusal ReadOnly/Stopped` (17 against 15, 3 from 72), which a write at a stopped
instance reaches; 136 alone holds `Restore Adopted refused Invalid`, which no short history reaches; the others
hold two or more. **72 left**, and `floors17` gained three steps (B stopped, two labels written there and refused
`ReadOnly Stopped`), which hold that floor (16 now). The fixture then took **257 s alone** (17 seeds, 26
histories); the whole fuzzing project 271 s, the fixture sharing the machine with the plant and instrument tests.
The restore histories were not also run under the other incarnation order: the budget does not allow it.
Possibly under load.

**Run after all of the above, nothing excused:** the build with warnings as errors (no warning); the fuzzing project, 115
tests, 271 s; the core tests, 182.

**Surveys** of seeds 1 to 150 (survey mode, nothing excused), the first under falling identifiers on a share of
histories:

| Survey | Weights | Clean | Compared to the end | Time | Excluded |
|--------|---------|------:|--------------------:|-----:|----------|
| c | the default, with the shapes | 150 | 150 | 2127 s | F63 9 |
| e | no shapes | 150 | 150 | 1451 s | F63 9, F73 2 |
| n | round nine's generator | 150 | 150 | 2313 s | F63 12, F73 3 |

No survey left out a pair of sites for skew, and none reached a P-8 tie.

**Seeded faults** (`run-seeded-faults.ps1 -Limit 900`, nothing excused, `-Out` outside every checkout; the 18
core seeds and 3 extended seeds before 72 and 3 left, then the 26 histories): the baseline found nothing (47
runs, 322 s); **all 35 found, each by the comparison or check its line names; the script exits zero.** The 28
of before are found where round seventeen's run found them: T, T2, R, K, X3, OF3, OF5 and OF6 at 148; I and I2
at 135; P, P2 and G at 110; D and C3 at 31; X at 79; R2 at 20; K2 at 56; G2 at 50; OF1 at 132; OF4 and OF9 at
16; OF8 at 66; D2 at `x7b`; C1 at extended seed 22; G3 at extended seed 198; OF2b at `of2b`; OF7b by the race of
`x7`. Neither 72 nor 3 was the first finder of any, so their leaving changes no fault's finder. The new seven are
in the tables of V1 and V2. The slowest: PF2b 265 s, PF5 264 s, PF4 256 s, PF1 255 s, MA 250 s.

**Floors:** every counter reaches its floor over the 17 seeds and 26 histories, and every exclusion is at or
under its ceiling. At their floor exactly (above 1): `Alert GenerationOutputDiffers` 5, `Exchange Unreachable`
20, `G-7 queued for local embedding` 2, `Refusal Purged` 7, `Restore OpenDegraded` 2, `Restore mode rejoining,
through, replacing` 4, `X-2 local write refused as purged` 7, `X-3 retention purged` 4.

**The fixed set as it stands.** Core seeds (17): 148, 110, 31, 20, 79, 66, 135, 50, 26, 56, 150, 136, 124, 132,
107, 63, 16. Extended (the faults script only): 22, 198. Fixed histories (26), run by the suite and by the faults
script after the extended seeds: `of2b`, `x7`, `x7b`, `t5-unstampable`, `t5-osflag`, `t5-peer-osflag`,
`l62-probe`, `e31`, `n61`, `d4-stub`, `g8-chunks`, `floors17`, `awaiting-invalid-peer`, `empty-update-peer`,
`empty-update-nopeer`, `nopeer-label`, `credential-update`, `relation-absent-row`, `nopeer-expunge-first`,
`nopeer-adoption-first`, `completion`, `completion-nopeer`, `awaiting-invalid-nopeer`, `x4-one-ms`,
`x7-classes`, `d1-second-writes`.

**Not reached** (of what the reviewer listed, and still not reached here): the M27 reversal; byte-order
comparator mutants on incarnation and stream order (I-7); the whole fixed set run with the shipped identifier
source (V1 runs both orders of the ordered source instead); the extended seeds under the reviewer's own mutants
(the faults run includes them, stopping at each fault's first finder). The P-3 and N-1 tie mutants are now run,
not inferred (V1), and each hand-built history's situation is asserted as a fact in both worlds (V3).

## Round seventeen

Against the model's change of round seventeen (decision 67: a write that ends refused, for whatever
reason, accepts no time; the model rolls such a write, and an expunge step that ends refused, back
whole). The product did not change. Timings possibly under load.

**Checked:** the build with warnings as errors (no warning); the core tests (182); the fuzzing suite
(69, 300 s). **Replayed:** `awaiting-invalid-peer` and `awaiting-invalid-nopeer`, clean and compared to
the end. `awaiting-invalid-peer` is not yet a fixed history: it costs under 2 s, but the fixed seeds and
histories have no room until the budget below is settled.

**Three shapes not ruled**, both worlds side by side:

- **An update of a project that sets no field, at a site with a peer out of reach whose time awaits**
  (`empty-update-peer`): after the reboot both are read-only `ClockUncorroborated` and refuse a write
  so; with the flag set both lift it; the empty update commits with no change in both, and there they
  differ: the model takes it as corroboration (its last corroboration becomes the update's wall clock,
  00:05:01), the product records nothing (it stays at 00:00:01). With the flag cleared the product is
  `ClockUncorroborated` again, the model is not; **the next write**: the product refuses it,
  `ReadOnly ClockUncorroborated`; the model commits the label (one change, no event). **Differs.**
- **The same update at a site with no peer whose acceptance is owed** (`empty-update-nopeer`; T-5's
  point, the clock moved past the forged stamp; the flag never set): **the product's empty update
  commits one change, `ClockAcceptedWithoutPeer`**, and accepts the time there; the next write is the
  label alone. **The model's empty update commits nothing** and accepts nothing; the next write commits
  the event first, then the label. **Differs.** With the flag set at the empty update and cleared after
  (`empty-update-nopeer-flag`) the worlds agree: neither empty update writes or accepts anything, and the
  next write commits the event first, then the label, in both.
- **An expunge whose later step is refused after an earlier one committed, at a site with a peer out of
  reach, its time awaiting and its flag set**: the contract gives no route with the peer out of reach.
  Clearing the flag in a race against the expunge (`expunge-flag-race`) refuses no later step in either
  world: every purge and the audit event commit. The only route to a later step refused is an exchange
  that retires the instance mid-expunge (`x7`'s race), which reaches the peer. That nearest form
  (`expunge-retired-race`: `x7` with 300 s, a reboot of A#1 and its flag set before the race, the flag
  cleared after) agrees to the end: two purges commit, then the expunge is refused `IncarnationRetired`,
  and a later write at A#1 is refused so in both.

**The fixed seeds' budget.** None of the three slowest seeds can leave without a floor falling: each
alone holds a counter whose floor is 1 (125 `D-4 stub`, 19 s; 148 `Restore mode isolated, through,
replacing`, 19 s, and 148 is also the finder of eight seeded faults; 21 `G-8 chunk set obtained`,
18 s). Nothing was moved. Every other core seed but 20 and 56 likewise holds some floor alone, and 20
and 56 are the finders of R2 and K2.

The surveys, faults and floors were not run: two shapes differ.

### Round seventeen, against the model's fixes M28 and M29

Decision 68 rules both `empty-update` differences for the product: in a write, a time is accepted only
where the write commits a change, and a site with no peer whose acceptance is owed writes its event in
the first write it can stamp even where that write would change nothing else. The model changed (M28: a
write that commits no change puts its clock acceptance back; M29: a no-peer site whose acceptance is
owed and whose flag is clear writes the event as the only change of an otherwise empty write). The
product did not change. Timings possibly under load.

**Checked:** the build with warnings as errors (no warning); the core tests (182); the fuzzing suite
(69, 294 s). **Replayed, each clean and compared to its end:** `empty-update-peer`,
`empty-update-nopeer`, `empty-update-nopeer-flag`, `awaiting-invalid-peer`, `awaiting-invalid-nopeer`.

**The fixed set.** Seeds 21 and 125 left the core: neither is the first finder of a seeded fault, and
each alone held one counter whose floor is 1. Two short fixed histories hold those now: `d4-stub` (a
page at A, a generation and an embedding set for it, the page expunged before B has any of it; B
receives the set's change as a stub; 0.9 s in the fixture) and `g8-chunks` (a generation at A, settled;
a newer revision; the chunks collected at A after 91 days; the revision expunged, so the older is
current again; A derives the generation again with other text, stores nothing and obtains the recorded
chunks from B; 1.3 s). Taking the two seeds out also put seven floors above 1 below their floor (`Alert
GenerationOutputDiffers` 2 of 5, `D-7 Merged` 9 of 10, `G-7 queued for local embedding` 1 of 2, `Mode
OpenDegraded` 5 of 14, `Restore OpenDegraded` 1 of 2, `Restore mode rejoining, through, replacing` 3 of
4, `X-3 retention purged` 3 of 4); a third history, `floors17` (40 steps, 4.2 s), gives them back: one
generation published at both sites with differing text; another superseded after B embedded it, so B
embeds locally after the grace period; one page expunged at both; one deleted and purged by retention
after 91 days; A restored rejoining with B out of reach, opened degraded, and written at while
degraded. Every floor holds over the 18 seeds and 15 histories. 148, `n61` and `e31` are unchanged.

**Fixed histories added** (their time in the fixture): `awaiting-invalid-peer` (1.2 s),
`empty-update-peer` (1.1 s), `empty-update-nopeer` (1.3 s). The fixture took 252 s, from 279 s.

**Empty writes, ruled by decision 68.** At the `empty-update-peer` site (peer out of reach, time
awaiting, flag set, the writes, flag cleared, an ordinary write), with each world's last corroboration
read after every step:

- an update of a page, of a document and of a principal that sets no field; a credential and a project's
  policy set with no field; the creation of a label that is there, of a chunking configuration and of
  an embedding space that are there; the publication of a generation already published with the same
  text: each commits nothing and accepts nothing, in both worlds, and the ordinary write after the flag
  is cleared is refused `ClockUncorroborated` in both. Both follow the sentence.
- a credential's `IsEnabled` set to what it is, a project's policy set to what it is, a model profile's
  access set to what it is, and a second local user of a name already used: each commits a change in
  both worlds (a register written again, or a new row), so each accepts the time on the flag in both.
  They are not empty writes in either world.

At the `empty-update-nopeer` site (no peer, its acceptance owed after a forgery at the largest counter
and a reboot, the clock past the forged stamp, the flag never set):

- an update of a page that sets no field, and a project's policy set with no field (`nopeer-policy2`):
  both worlds commit the event `ClockAcceptedWithoutPeer` as the only change and accept the time there.
  Both follow the sentence.
- **the creation of a label that is there** (`nopeer-label`) and **the publication of a generation
  already published** (`nopeer-gen`): **the product commits nothing and accepts nothing**, and writes
  the event first in the next write; **the model commits the event alone and accepts the time there**.
  **Differs; the model follows the sentence.** The product's label and generation writes decide whether
  to commit on what they wrote themselves (`CreateLabelWrite` commits only where the label was absent,
  `PublishGenerationWrite` only where it stored something), not on what the transaction logged, so the
  acceptance's event, logged by the stamped writer, is rolled back with them; the other writes commit
  where the transaction logged anything.

**Found beside:** an update of a local credential's registers (`cred-same`, `cred-other`: a local user,
its password set, then `IsEnabled` set) is logged by the product with no dependencies and by the model
with the principal as a dependency; the two differ at the next convergence. The credential's creation
lists the principal in both. D-1: the row an update changes is required without being listed, and the
list holds the entities it names and no others. The generator draws `SetCredential` in 7 of seeds 1 to
150 and never a second one on the same local user, so no survey reached it. Not judged here.

**One shape not ruled**, both worlds side by side, judged by nothing: the opening of a restore at an
instance that rebooted after its adoption (the restore stopped before its replay, 300 s, the peer out of
reach, a reboot, a write refused for maintenance, the flag set, the completion, the flag cleared, an
ordinary write). No opening wrote anything in either world.

- **opened isolated** (`isolated`): neither world keeps an acceptance from the opening; with the flag
  cleared both are `ClockUncorroborated` and refuse the ordinary write. Agrees.
- **a completion that opens** (`completion`, the restore rejoining) and **one that opens degraded**
  (`degraded`, the peer out of reach at the restore, the operator's acknowledgement given): **the model
  keeps an acceptance from the opening** (its last corroboration becomes 00:05:01 there) and commits the
  ordinary write; **the product keeps none**, is `ClockUncorroborated` once the flag is cleared and
  refuses the write. Differs at the opening.
- **in a world with no peer** (`completion-nopeer`, `isolated-nopeer`): the worlds differ already at the
  reboot of the instance in maintenance: the model accepts the time there with the event
  `ClockAcceptedWithoutPeer`, the product writes nothing and accepts nothing until the ordinary write
  after the opening, which commits the event first, then the label. Neither keeps anything from the
  opening itself.

The surveys and the seeded faults were not run: two empty writes differ. The floors were checked with
the fixed set above.

### Round seventeen, against decision 69

Decision 69 rules what the second turn found. The product changed: a transaction that carries the event
of an acceptance without a peer commits whatever the write decides for itself (the check that begins an
expunge, the check of a conversations request and a retention pass that purges nothing are not writes
and write no event; the first purge writes it first). The model changed: an opening that writes
nothing looks at no clock; a no-peer instance started in maintenance accepts nothing at that start; and
D-1: an update does not list again what the row's creation listed (a credential's update, a project
policy's, which lists only a default profile it names, a profile access restriction's, and every later
write to a relation row), and a later relation write that arrives where the row is absent waits for it.
Timings possibly under load.

**Checked:** the build with warnings as errors (no warning); the core tests (182); the fuzzing suite
(73, 265 s). **Replayed, each clean and compared to its end:** `nopeer-label`, `nopeer-gen`,
`nopeer-page`, `nopeer-policy2`, `cred-same`, `cred-other`, `cred-settled`, the three `many-peer` runs,
`completion`, `degraded`, `isolated`, `completion-nopeer`, `isolated-nopeer`, and the five shapes of the
first turn. The openings now keep no acceptance in either world: with a peer out of reach both refuse
the write after the flag is cleared; with no peer both write the event first in that write.

**New shapes**, both worlds side by side:

- **A retention pass at the no-peer site, its acceptance owed and its flag clear.** With nothing to purge
  (`a1-retention-none`) neither world writes or accepts anything; the next write commits the event
  first, then the label, in both. With a page deleted 91 days before (`a2-retention-purge`) the purge's
  transaction commits three changes in both, the event among them, and the time is accepted there in
  both. Both follow the sentence.
- **An expunge as the first thing done there** (`b1-expunge-first`, a page) **and a conversations
  request** (`b2-conversations`, a principal's one conversation): both worlds write the same
  transactions, the event and the purge in the first, the audit event of the expunge in the second, and
  accept the time at the purge. **They differ in the expunge's outcome**: the product lists the event
  among the changes the expunge logged (three), the model lists the purge and the audit event (two).
  What is written follows decision 69 in both; the outcome's list, "the changes it logged in order"
  (the contract's `WriteOutcome`), is followed by the product.
- **A second write to each relation row** (`c-relations`: a membership, a group membership, a label
  assignment, a role, a policy entry and an access entry each created at A, settled, then written again
  at B; a project's policy and a profile's access restriction written twice): clean and compared to the
  end. With a scratch build that traces each logged row's dependencies (not committed): each relation's
  creation lists the entities it relates, each later write lists nothing; a policy's update lists the
  default profile it names and nothing without one; an access restriction's update and a credential's
  update list nothing. The same in both worlds.
- **A later relation write arriving where the row is absent** (`d-absent-row`): a membership created at A
  after a backup and written again at B; A restored rejoining pulls B's write alone: both buffer it for
  `MissingDependencies` naming the membership's row; the pull of everything brings the creation and
  releases it, applied, in both.
- **A no-peer instance in maintenance whose first write is an adoption** (`e-adoption-first`: A's backup
  after the forgery restored isolated, the adoption refused for the counter; a reboot; 60 s; the
  completion attempts the adoption again): the adoption's transaction writes the site row and
  `IncarnationAdopted` in both worlds, no `ClockAcceptedWithoutPeer` in either, and the time is accepted
  there in both; with 600 s in place of 60 (`e2-adoption-owed`) the same. **The worlds differ at the
  completion in its high-water mark**: the product's is empty, the model's names both streams
  (`siteA/#1` 7, `siteB/#3` 6), for a restore that is isolated. The build before this merge differs the
  same way: it is not of decision 69. Not judged here.

**Fixed histories added** (their time in the fixture): `nopeer-label` (1.3 s), `credential-update`
(0.6 s), `relation-absent-row` (1.8 s), `completion` (1.6 s), `completion-nopeer` (1.6 s). The fixture took
257 s with 18 seeds and 20 histories; every floor holds.

**What the generator reaches** (drawn, seeds 1 to 150, not changed): no second `SetCredential` on one
user, and no second write to a membership, group membership, label assignment or role, in any of the
three surveys. Second writes drawn: survey c, a project's policy in 3 seeds (38, 78, 122), an access
restriction in 1 (37), a policy entry in 2 (123, 126), an access entry in 1 (107, a core seed); survey e,
a policy in 5, an access restriction in 1, a policy entry in 6; survey n, a policy in 1, an access
restriction in 2, a policy entry in 4. Drawn is not performed: a write may be refused or skipped.

The surveys and the seeded faults were not run: the new shapes differ.

### Round seventeen, after the model's fixes for the expunge's outcome and the second adoption

The two differences above were ruled the model's, and the model changed: an expunge's outcome lists
every change the expunge logged, the acceptance's event in its place; an isolated restore adopted at a
second attempt leaves no high-water mark, clears its pending mark and is marked isolated, as at a first
attempt. That neither world writes `ClockAcceptedWithoutPeer` at that adoption is settled as agreeing.
No rule changed and the product did not change. Timings possibly under load.

**Checked:** the build with warnings as errors (no warning); the core tests (182); the fuzzing suite
(78, 279 s). **Replayed, each clean and compared to its end** (28): `b1-expunge-first`,
`b2-conversations`, `e-adoption-first`, `e2-adoption-owed`, `a1-retention-none`, `a2-retention-purge`,
`c-relations`, `d-absent-row`, and the twenty of the turn before (the `nopeer-`, `cred-` and `many-peer`
runs, the five openings, the three `empty-update` runs and the two `awaiting-invalid` runs).

**Fixed histories added:** `nopeer-expunge-first` (from `b1-expunge-first`: the first purge writes the
event first, and the outcome lists the three changes; 1.5 s in the fixture) and `nopeer-adoption-first`
(from `e-adoption-first`: the adoption at a second attempt leaves no high-water mark; 1.7 s). The
fixture took 260 s with 18 seeds and 22 histories; every floor holds.

**The fixed set as it stands.** Core seeds (18): 148, 110, 31, 20, 79, 66, 135, 50, 26, 56, 150, 136,
72, 124, 132, 107, 63, 16. Extended seeds, run only by the faults script: 3, 22, 198. Fixed histories
(22): `of2b`, `x7`, `x7b`, `t5-unstampable`, `t5-osflag`, `t5-peer-osflag`, `l62-probe`, `e31`, `n61`,
`d4-stub`, `g8-chunks`, `floors17`, `awaiting-invalid-peer`, `empty-update-peer`,
`empty-update-nopeer`, `nopeer-label`, `credential-update`, `relation-absent-row`,
`nopeer-expunge-first`, `nopeer-adoption-first`, `completion`, `completion-nopeer`. The holders of the
floors are listed under "Coverage counters".

**Surveys** of seeds 1 to 150, nothing excused, 40 steps, a convergence every 20:

| Survey | Weights | Clean | Compared to the end | Time |
|--------|---------|------:|--------------------:|-----:|
| c | the default, with the shapes | 150 | 150 | 2125 s |
| e | no shapes | 150 | 150 | 1433 s |
| n | round nine's generator | 150 | 150 | 2303 s |

**Seeded faults** (`run-seeded-faults.ps1 -Limit 900`, nothing excused): the baseline found nothing (43
histories, 313 s); **all 28 found, each by the comparison or check its line names**, the same seeds as
round sixteen's run: T, T2, R, K, X3, OF3, OF5 and OF6 at 148; I and I2 at 135; P, P2 and G at 110; D and
C3 at 31; X at 79; R2 at 20; K2 at 56; G2 at 50; OF1 at 132; OF4 and OF9 at 16; OF8 at 66; D2 at the fixed history `x7b` (the 24th history of the run; corrected by ruling V4 of the second review, which read this as a seed); C1
at extended seed 22; G3 at extended seed 198; OF2b at its fixed history; OF7b by the race of `x7`. R is
found by the product's own check, as its line names; C1 by the incremental comparison alone, C3 by the
site comparison alone. The slowest: D2 216 s, OF2b 215 s, OF7b 215 s, G3 204 s.

**Floors:** every counter reaches its floor over the 18 seeds and 22 histories. At their floor exactly
(above 1): `Alert GenerationOutputDiffers` 5, `G-7 queued for local embedding` 2, `Refusal Purged` 7,
`Restore OpenDegraded` 2, `Restore mode rejoining, through, replacing` 4, `X-2 local write refused as
purged` 7, `X-3 retention purged` 4.

**What the surveys cannot reach.** The generator was not changed, and it draws no second
`SetCredential` on one local user and no second write to a membership, a group membership, a label
assignment or a role (drawn, seeds 1 to 150, in each of the three surveys). The second writes it does
draw are few: survey c, a project's policy in 3 seeds, an access restriction in 1, a policy entry in 2,
an access entry in 1; survey e, 5, 1, 6 and none; survey n, 1, 2, 4 and none. D-1's rule for an update
(it lists nothing the row's creation listed) was held, when this was written, only for a credential and
a project membership, by the fixed histories `credential-update` and `relation-absent-row`; `c-relations`, the
one shape with the other rows, was never a fixed history nor committed (corrected by ruling V2 of the second
review, which found the sentence overstated). Since that review the fixed history `d1-second-writes` holds it
for a label assignment, a role assignment, a group membership, a project's policy and a profile's access, with
PF5 beside it. The surveys and the long run do not reach it. Nor do the surveys draw the shapes of T-5 at a site with no peer (a forgery
at the largest counter, a reboot and the clock past the forged stamp); those are held by the fixed
histories named for them.

## Round sixteen

Against the model's changes of round sixteen (decision 66: the first write a site with no peer can
stamp reads the flag as it stands then; a write refused for the exhausted counter accepts no time; an
adoption attempted again makes the pruned-history check). The product did not change. Timings on a
quiet machine, possibly under some load.

**Checked:** the build with warnings as errors (no warning); the core tests (182); the fuzzing suite (66).

**Replayed, each clean and compared to its end:** round fifteen's shapes (d) `t5-unstampable-osflag`,
`-osflag-cleared`, `-osflag-at-write` and `t5-peer-awaiting-osflag`; the probe of l62 and its 42-step
reduction; l62's full history.

**Fixed histories added:** `t5-osflag` (shape d), `t5-peer-osflag` (shape D) and `l62-probe` (the
reduction). They add about 8 s: the fixed seeds and histories took 279 s and 292 s in two runs (the
seeds 249 s, the nine histories 30 s), inside the 300 s budget with little room. If room is needed, the
slowest seeds are 125, 148 and 21 (18 s to 19 s each); `n61` (12 s) and `e31` (7 s) are the dearest
histories but hold the floors of `D-7 Merged (from the buffer)` and `D-4 Superseded`.

**Two shapes not ruled**, each both worlds side by side:

- `awaiting-invalid-nopeer` (no peer; T-5's point: a forgery at the largest counter, a reboot): the
  write after the reboot is refused for the counter in both; once the clock passes the forged stamp both
  lift the read-only state; the flag is set; a project with an invalid key is refused `Invalid` in both;
  the flag is cleared; the next write commits two changes in both, `ClockAcceptedWithoutPeer` first,
  then the label. They agree: neither took the refused write as the acceptance.
- `awaiting-invalid-peer` (a peer out of reach; a reboot beyond the bound of the last stamp; no
  forgery): both read-only `ClockUncorroborated` and refuse the write so; with the flag set both lift
  the read-only state; the invalid project is refused `Invalid` in both, and there they first differ:
  the product's `LastCorroboratedSinceBoot` stays 00:00:01, the model's becomes 00:00:00. With the flag
  cleared the product is read-only `ClockUncorroborated` again, the model is not. **The next write:** the
  product refuses it, `ReadOnly ClockUncorroborated`; the model commits the label (one change, no
  event). **Not ruled.**

**A seed whose adoption is refused for the counter, then its peer prunes** (`seed-refused-then-pruned`,
and two variants with B#1's acknowledgement delivered and a later write at A): the seed of A, which
holds a forgery at the largest counter, is loaded into B one second behind; the adoption is refused for
the counter in both; 91 days; A prunes; the completion adopts and replays in both, and the convergence
point opens it. In all three A pruned only up to its last change before the export, so the
pruned-history check was not met; I found no route that makes it.

**Surveys** of seeds 1 to 150, nothing excused: c 150 clean (2,132 s), e 150 (1,417 s), n 150
(2,421 s); all compared to the end; no tie of P-8 met. **Faults:** 28 of 28 found by what their line
names; without a fault the 32 histories of the baseline find nothing (376 s). **Floors:** none below;
every counter rose or held, by what the three new histories add.

## Round fifteen

The fixes of decision 62 merged without conflict. Nothing is excused. Readings below are mine.

**Changes to the instrument:**

- **An expunge's purges in full order (X-7, decision 62).** Each purge of an expunge of named
  entities is labelled by the place of its entity in the request, so the comparison of outcomes and of
  the log holds the whole order, and X-4's order is an invariant of each world for any expunge: the
  named entities in their three classes, each in the order named, a project's pages then documents
  (ascending identifier) before the project. Two planted tests: one swaps two purges in the model's
  outcome (caught by the comparison of outcomes; with the old labelling it passed), one swaps two in
  the log (caught by the invariant).
- **Seed 91 (T-5, M4).** Both worlds refuse the acceptance of skew read-only, `LogicalCounterExhausted`,
  where the audit event cannot be stamped, so what waits for skew waits on. Where the acceptance was so
  refused and the wall clock has not moved since, the convergence point's site comparison and the
  check at rest leave the skew buffer out, counted.
- **Fixed histories.** `FixedSeedRuns.Histories`, run beside the core by the suite and after the
  extended seeds by the faults script (`fixed`): `of2b` (built by hand for OF2b, which no drawn history
  reaches: a scan of 40,000 seeds found one aged undelivered delete at retention, never with a current
  peer); `x7`, `e31` and `n61`, which reach the three counters no core seed reaches (below).
- **The generator** threw on seeds whose label assignment drew a page where only documents existed
  (seeds 1215, 2405); every other draw is unchanged.
- **A refused restore command** (invalid, not adopted) no longer resets what the executor knows of an
  instance's adoption (the shape `enable-not-adopted` was reported as a restore left replaying).
- **The convergence point** lifts the fence of a site fenced as deregistered that holds no row for
  its peer: such a site cannot register the peer (it is read-only) and never pulls in a settle, so
  both worlds stayed apart (seed 183). It pulls once the peer has registered it again, then registers
  the peer.

**The contract's new sentences**, read against the oracle: `DeliveredChange.MovedClock` is in every
delivered and released line, so it is compared; a captured mark is compared as part of `Replication`;
the replaying step of a refused load is compared, also under E11; the order of purges, above. The
dispositions of decision 62's M8 are compared in outcomes and in the log.

**Round fourteen's histories**, replayed (reduced and full): r1-75, r1-77, r5-93, c36, c101, l59, c37,
l20, l37, l46, e53, n61, and the shapes s2, s2b, s3, s4b, s5, s6 run clean and compared to their end.
Seed 91 (reduced and full) no longer differs between the worlds (above). l62 reduced is clean; **l62's
full history differs**, reduced to 15 steps (`q-l62g`): a page and a generation at B, B serving the
space; the forged largest counter reaches B; B backed up and restored rejoining, stopped; the adoption
is refused (`LogicalCounterExhausted`); the embedding reconciler at the restored instance. The model
queues the page's revision for local embedding; the product runs no job at an instance with no
incarnation. engine.md (decision 58): "an instance that has adopted no incarnation runs no job". The
model departs; `RunJob`'s contract says nothing of it.

**Seed 151 and the seven** (`Steps=40,ConvergeEvery=20`, each reduced and traced, `q-s<seed>`,
`t-s<seed>`):

| Seed | Reduced | Product | Model | Reading |
|------|---------|---------|-------|---------|
| 151 | 11 steps: two chunking configurations, none active; a generation of one revision under each, same versions | the generation under one configuration is lexically active | the other | P-8 falls to `ConfigId`, a derived identifier each implementation hashes with its own tag and inputs (N-2 fixes the method, not the bytes), so the order is each world's own. The oracle's. Not mended. |
| 183 | 4 steps (world not registered): A's project; B deregisters A; A pulls B | both worlds apart after the convergence | the same | The oracle's: mended (above). Clean now. |
| 197, 242 | 29 steps (197; 242 not reduced, the same finding): two incarnations of B minted in one millisecond, their `Site.Update` deferred for skew at A, then accepted | releases one incarnation's first (both applied) | the other's first (one superseded) | R5's case (UUID v7 of one millisecond, each world's random bits), reached through a release by `AcceptSkew`, which the exception does not cover. The oracle's. Not mended. |
| 221 | 7 steps: three restores of B in one millisecond | `LastHlc` names one incarnation | another, same time and counter | The same family: the tie of two HLCs falls to incarnation identifiers each world mints. The oracle's. Not mended. |
| 246 | clean | | | |
| 268 | 8 steps: A deregisters B; B restored rejoining, stopped; its replay pull refused as deregistered; `AcceptSkew` at the replaying B#2 | accepts | refuses, read-only `DeregisteredByPeer` | T-6 lets the override run while replaying; Semantics says a load meeting that refusal "opens fenced"; both show read-only `Maintenance` before. To rule; the text leans to the product. |
| 297 | 9 steps: three pages of a project at B; B restored rejoining, beside; a race of the retired B#1's pull against an expunge of the project at B#1 | stops after one page's purge | in 24 schedules never stops there | X-7 allows a stop between any two transactions. To rule (also survey seeds c 38, n 23, 40, 57). |

**Shapes built** (`shapes\<name>.json`, traced in `sh-<name>`): all reached their point.

- `s2c`, `s2c-through` (the backup taken after a refusal as deregistered; restored rejoining with the
  link down, completed or through): both open degraded and fenced, refuse writes, and lift the fence
  at the pull after the peer registers them again. **Agree** (K-4, decision 59).
- `s3b` (a restore's call refused as not registered while its loaded rows hold the fence): opens
  degraded, no alert from the call; the next pull raises `PeerNotRegistered`, the fence stays.
  **Agree** (decision 62's K-4 sentence).
- `t5-deferred`, `t5-deferred-ahead`, `t5-applied` (the forged largest counter deferred for skew, or
  rejected, then a reboot of the site with no peer): **agree**; the deferred change never moved the
  clock, and the site writes after the reboot.
- `m12-archived|setting|profile-pruned|seeded` (a received change after the receiver pruned, and at a
  site rebuilt from its own seed): **agree** (D-7, N-3).
- `m8-credential`, `m8-credential-password`, `m8-credential-pruned`, `m8-siterow`,
  `m8-siterow-unpulled`: **agree** (N-2, N-3, D-7 case 2).
- `skew-handshake-batch`, `skew-later-exchange`: the changes deferred for skew carry `MovedClock`
  false in both; **agree** (decision 62's flag sentence).
- `norow-rules-a`, `norow-rules-b` (a site with no row for its peer refused by rule version): no
  alert, not read-only, in both. **Agree**; no sentence names the case.
- `norow-pruned` (a site with no row for its peer pulls after the peer pruned what it needs): the pull
  completes with nothing, and no alert, in both; only once the convergence point registers the peer
  does the site meet pruned history and get seeded. **Agree**, but K-1 says a puller that needs what
  was pruned learns it at every handshake. To rule.
- `enable-not-adopted` (`EnableReplication` on a load whose adoption was refused): refused invalid in
  both; the product's report names no incarnation, the model's names one. `RestoreReport.Incarnation`
  is "the incarnation adopted, once adoption is done". **The model departs.**
- Not built: *a site with no peer row meeting a refusal as not registered* cannot be reached: every
  instance of B holds A registered or deregistered (B registers A when the world is built, and a seed
  registers its exporter). *A forged partial embedding set*: the contract's `Forgery` has no kind that
  alters a payload (`ReusedCoordinates`, `OtherCoordinates`, `SecondWrite`, `ExtraDependency`,
  `MaximalCounter`); it needs a kind and a forger on both sides.

**Surveys** (seeds 1 to 150, `Steps=40,ConvergeEvery=20`, nothing excused, before the mend of seed
183):

| Histories | Clean | Compared to the end | What differs |
|-----------|------:|--------------------:|--------------|
| n (round nine's generator) | 147 | 147 | the race of a retired instance's pull against an expunge (23, 40, 57) |
| e (no macros) | 150 | 150 | nothing |
| c | 149 | 149 | the same race (38) |

**Floors.** No core seed reaches `D-4 Superseded`, `D-7 Merged (from the buffer)` or `X-7 expunge
stopped part-way kept its purges`; the fixed histories `e31`, `n61` and `x7` do, and the floors test
passes. Their floors stay at one.

**After the rulings (F1 to F4).**

- **Identifiers ordered across the world (F1).** `WorldSpec.OrderedIdentifiers`, off by default (the
  replication suite's worlds are unchanged), on in every world the fuzzer builds, the model's replays
  of a race included: every instance draws its version 7 identifiers from
  `Engine.WorldOrderedIdentifierSource`, the instance's wall clock, then a 42-bit counter every
  instance of the world shares and that only rises, then 32 random bits. Identifiers of one
  millisecond order as minted, so both worlds order them as the history gives. An instrument test
  checks the order and that each is a valid version 7. Incarnation identifiers are not minted by it:
  both implementations draw them as 16 random bytes (`IncarnationId.NewRandom`), so an order of
  incarnations stays each world's own.
- **Decision 52's allowance removed.** A project's pages and documents in an expunge were compared by
  kind alone (finding 112); now each is labelled by its name, so X-4's order is compared across the
  worlds in full as well as held in each world. A planted test swaps two pages in the model's outcome;
  it fails with the allowance and passes without it. R5's exception stayed then (it is gone since F5,
  below): it concerns the order of incarnations, which F1 does not reach. Its guard reads the first 48 bits of two incarnations as a
  millisecond, which random identifiers almost never share, so it has hidden no exchange in any survey.
- **P-8 decided by `ConfigId` (F2).** Where two published generations of a source tie on the active
  configuration and both versions, the lexically active generation (and what follows from it: G-5's
  spaces, which generation is full-text indexed, semantically active or due for embedding) is not
  compared across the worlds, counted (`Excluded: P-8 decided by configuration identifiers each
  implementation derives its own way`); an invariant holds each world to the generation P-8 names by its
  own identifiers. A planted test (seed 151 reduced) has the model choose the other. Ruling F-4 (round
  eighteen, part ten, seed 1466) carries it through to chunk collection: of such a source, which tied
  generations a collection reports collected is not compared, nor, at such a source where either world
  collected one, the chunks its tied generations hold and the vectors of their output; an invariant reports a
  world that collected the generation its own P-8 names lexically active. Counted under the same key.
  Ruling F-6 (round eighteen, part twelve, seed 1466) carries F-4 to the record of removals at that instance (the
  removals of the chunks and vectors of the tied generations the collection removed, counted as `Excluded F-6: ...`,
  ceiling 0) and across a restore or seed taken after the collection: the instance restored or seeded inherits what
  the exclusion knew of the instance its backup or export was taken of.
- **OF7 withdrawn, OF7b in its place (F3).** OF7's patch dropped the audit event of an expunge stopped
  part-way, which X-7 writes only where the site accepts it; a stop comes from the site starting to
  refuse writes, and a race of two operations has nothing to end that, so no history observes it.
  OF7b writes that audit event although the site refuses writes; the fixed history `x7` catches it
  (`[race]`: the product's stopped expunge carries an audit event no schedule of the model gives).

**The eight histories of F1 again** (`Steps=40,ConvergeEvery=20`):

| History | Now | Why |
|---------|-----|-----|
| 297 (full and reduced), races c 38, n 23, 40, 57 | clean | pages of one millisecond now order as created in both worlds |
| 197 (full and reduced) | differs (step 47, the same `Site.Update`; now the product supersedes it) | two incarnations of B: their order is random bits, untouched by F1 |
| 242 | differs (step 116, the same finding) | as 197 |
| 221 | the full seed differs (step 103, `LastHlc` of a tie); the reduced history runs clean by chance, its draws having moved | the tie falls to incarnation identifiers |
| 151 (full and reduced) | clean, the tie counted | F2 |

For 197, 242 and 221 the ruling's reading of the cause did not hold, and nothing changed for them
under F1: they needed incarnation identifiers ordered as drawn. F5, below, gives that.

**T-5's point (F4)**, the shape `t5-unstampable`: a world not registered; A stamps a label; five
minutes; B's clock 50 s ahead; B's page reaches A and its forgery at the largest counter follows
(rejected as a fault, the clock moved, in both); A reboots with its clock right, so its wall clock is
more than the bound past its own last stamp but short of the forged one. The product is read-only for
the exhausted counter, refuses the next write so, and once its clock passes the forged stamp accepts
the time with the audit event and writes. The model holds the time as awaiting corroboration, since
the acceptance's audit event cannot be stamped, and refuses every write after that until the next
start (its own reading; no rule says which). **They differ: to rule.**

**Checked after F1** (every world of the fuzzer changed): the build with warnings as errors; the core
tests (182); the whole replication suite with no provider set (1,771 pass, the 25 on PostgreSQL skip;
the option is off there and nothing set it, so its worlds are as they were); the fuzzing suite (61).
The surveys of seeds 1 to 150, nothing excused: c 150 clean (seed 38's race gone), e 150, n (round
nine's generator) 150 (the races of 23, 40 and 57 gone); all compared to the end, no tie of P-8 met.
**Floors:** over the fixed seeds and histories every counter is what it was before F1 (counted from
the commit before it in a scratch copy); none is below its floor, and `D-4 Superseded`, `D-7 Merged
(from the buffer)` and `X-7 expunge stopped part-way kept its purges` are still reached by the fixed
histories alone (1, 1, 2), so their floors stay at one.
**Faults:** 28 of 28 found by what their line names, OF7b by the race comparison of the fixed history
`x7`; the fixed seeds and histories find nothing without a fault (28 histories).

**Incarnations ordered across the world (F5).** I-1 gives an incarnation a fresh random identifier,
and both implementations draw it as one fill of 16 bytes from the random source the world gives the
instance (`IncarnationId.NewRandom`). Where `OrderedIdentifiers` is on, that source
(`Engine.WorldOrderedRandomSource`) answers a fill of exactly 16 bytes with the world's counter in its
first 8 bytes, then 8 bytes of the instance's own source; every other fill passes through. A second
option, `WorldSpec.OrderedIncarnationsFall`, takes the counter's complement, so the later incarnation
sorts lower; the fuzzer draws it from the seed (`WorldRun.IncarnationsFall`), the same in both worlds,
so both orders are run (197 rises, 221 and 242 fall). The product's password salt of 16 bytes takes
such a value too; nothing reads its order. An instrument test holds the assumption for both hosts: in
the product's world and in the model's, B#2's incarnation, adopted after B#1's, orders as the option
says and carries the counter in its leading bytes, over two seeds of each option; it fails if either
side stops drawing an incarnation as one 16-byte fill.

- **197, 242, 221:** the full seeds and the reduced 197 and 221 run clean, compared to the end. Run
  again with the option inverted (a build not committed), they are clean as well.
- **Floors** against the figures before F5: `D-7 Applied` 1,240 to 1,237, `D-7 Applied (from the
  buffer)` 52 to 53, `D-7 Superseded` 16 to 18, `D-7 buffered MissingDependencies` 15 to 16, `T-3 moved
  the clock` 1,339 to 1,338; none is below its floor. The fixed histories `of2b`, `x7`, `x7b`, `e31` and
  `n61` run clean and still reach what they were built for (`D-4 Superseded` 1, `D-7 Merged (from the
  buffer)` 1, `X-7 expunge stopped part-way kept its purges` 2, `X-3 retention purged` unchanged): none
  pins the order.
- **R5's exception removed.** Its case, an exchange of two incarnations of one site whose order by each
  world's own identifiers differed once paired, cannot arise now that both worlds order incarnations as
  they were adopted; and with the counter in the leading bytes its guard (two incarnations sharing their
  first 48 bits) would hold for every pair, so had it stayed it would hide any such difference. Every
  exchange's deliveries, releases and log dispositions are compared as for any other. A planted test
  records the last change of a pull of two incarnations of B as superseded in the model's outcome, and
  the comparison of outcomes reports it. Unlike decision 52's, this test cannot be made to fail with the
  exception in place: the exception's condition is the order of each world's own identifiers, which a
  plant on what a world reports cannot change. What it rested on is held by the instrument test above.
- **Checked:** the build with warnings as errors; the fuzzing suite (64). No survey and no fault run was
  made after F5.

### Round fifteen, against the model's and the product's fixes

The fixes of round fifteen (decision 65 among them) merged without conflict; every fault's patch still
applies. Timings were taken on a machine possibly in use.

**Checked first:** the build with warnings as errors (no warning); the core tests (182); the fuzzing
suite (64); the whole replication suite with no provider set (1,836: 1,811 pass, the 25 on PostgreSQL
skip, none fails).

**Replayed:** seed 268 (as drawn and as saved in full), the shapes `enable-not-adopted` and
`t5-unstampable`: clean, compared to the end. **l62's full history** no longer differs between the
worlds: both now leave B#4 replaying at the convergence point (step 169), and the invariant on a restore
left replaying fires in each. B#4 is a rejoining restore whose adoption was refused for the exhausted
logical counter (steps 107 and 110, alike in both). The clock moves at step 163 and no completion
follows. The convergence point completes only an instance that has adopted an incarnation, so the
adoption decision 61 attempts again at each completion is never attempted; the invariant excuses such
an instance only while its clock has not moved. That is the instrument's own: its convergence point and
its invariant disagree. **Left as it is, to rule.** A completion added before the convergence point
(a probe, `l62` plus one step) makes the worlds differ: the product runs the pruned-history check
at the adoption, stops at `PrunedHistory` with no incarnation and the alert, A having pruned what the
replay needs; the model adopts and reports `Replaying`, no alert. Reduced to 42 steps (a forgery at
the largest counter at B, B's backup, its restore refused for the counter, 91 days, A's pruning, the
completion). **To rule.**

**`t5-unstampable` is a fixed history of the suite**, so what the product does at T-5's point is held
where the model's own test of decision 65 cannot reach.

**The shapes owed by the findings of round fifteen:**

| Shape | What it does | Both worlds |
|-------|--------------|-------------|
| `pruned-after-adoption` | A restored rejoining, stopped, adopts; B prunes; A#2's pull meets pruned history; a pull by it, a pull from it, a forgery delivered to it, a write | agree: `PrunedHistory` with its alert; both pulls unreachable; the forgery delivers nothing; the write refused for maintenance |
| `fenced-degraded-own-row` | B restored rejoining, stopped, degraded; its replay brings B#1's later change of its own row; A deregisters it; the refused pull fences it; link down; completion | agree: it opens `Open`, not degraded (the replay had completed), writes nothing at the opening, and refuses the write as `DeregisteredByPeer` |
| `enable-refused-fresh-adoption` | B#2 isolated, the flag off; B#3 rejoins beside; B#2's clock jumps 300 s; enable; completion; write; jump back; completion; write | agree: the enable refused `ClockJumped`, the incarnation kept; the completion `OpenIsolated`; the write refused `ClockJumped`; with the clock put right the write commits |
| `t5-unstampable-osflag` | T-5's point; after the reboot the flag reports the clock synchronised; the clock passes the forged stamp; a write | **differ**, below |
| `t5-unstampable-peer` | the same with a peer registered in place of the flag | agree, but the registration is itself a write and is refused for the counter, so no peer is registered meanwhile |

For the fenced site's own row the contract gives no route to a stale row at a degraded opening: to open
degraded, a restore must not have heard from its peer since it began, and only a replay from the peer
(or a write to the database) brings a later change of its own row. The shape above is the nearest with a
replay; `s2c`, run again, is the nearest degraded opening while fenced (it opens `OpenDegraded`, writes
nothing at the opening; both agree). For the peer, the nearest is `t5-unstampable-peer-after`: the
registration made once the clock has passed the forged stamp, as the first write that can be stamped.
Both worlds commit it with two audit events, the acceptance's first (by each side's code), and agree.

**`t5-unstampable-osflag`, the two worlds:** both refuse the write after the reboot as read-only for the
exhausted counter, and again once the flag is set (the clock still short of the forged stamp), with the
alert `LogicalCounterExhausted`; once the clock passes it both lift the read-only state. At the write
then, the product commits the label alone and never writes `ClockAcceptedWithoutPeer`; the model writes
that event first, then the label, in the same write. **To rule.**

**Surveys** of seeds 1 to 150, nothing excused (`Steps=40,ConvergeEvery=20`): c 150 clean (2,085 s), e
150 (1,394 s), n with round nine's generator 150 (2,223 s); all compared to the end, no tie of P-8 met.
**Faults:** 28 of 28 found by what their line names; without a fault the fixed seeds and histories find
nothing (29 histories, `t5-unstampable` the new one). **Floors:** none below its floor; against the
figures after F5 no counter fell, and those that rose rose by what `t5-unstampable` adds (a forgery,
three labels, two pulls, five clock steps, `LogicalCounterExhausted` read-only and refused).

**Before the timed runs:** l62's point is the instrument's and the generator can draw it again (l62
came from a survey), so a timed run may stop on it; it waits for a ruling on which of the convergence
point and the invariant moves.

**Ruled:** (d) and the probe are the model's departures (decision 66; T-5, I-7 as they stand); l62's
point is the instrument's. **F6:** the convergence point completes a restore whose adoption was refused
for the exhausted counter, as an operator would, once its wall clock has moved since the refusal (before
that the attempt could only be refused again, and the invariant excuses it); an instance stopped by the
pruned-history check is still left to its seed. The invariant and its excuse are unchanged. An
instrument test (a backup holding a forged change at the largest counter, restored rejoining; a second;
the convergence point) fails without F6 with the restore left replaying in both worlds, and with it
sees the completion adopt and the restore open. The fuzzing suite: 66 pass.

With F6, **l62's full history differs at the convergence point** as the probe did: the product's
completion of B#4 finds pruned history and adopts nothing; the model adopts, pulls and stays
`Replaying`, and the incarnation it adopted then shows as retired in the sites' rows and peers. It waits
for the model's change (M25).

**Three more shapes around decision 66** (each side by side; the model as it stands, before M24):

| Shape | The steps after the reboot | Product | Model |
|-------|---------------------------|---------|-------|
| `t5-unstampable-osflag-cleared` | write refused; flag set; write refused; flag cleared; the clock passes the forged stamp; write | event first, then the label | the same: agree |
| `t5-unstampable-osflag-at-write` | write refused; write refused; the clock passes the forged stamp; flag set; write | the label alone, no event | `ClockAcceptedWithoutPeer` first, then the label: differ, as (d) |
| `t5-peer-awaiting-osflag` | registered world, link down; reboot; write; flag set; write; flag cleared; the clock passes the forged stamp; write | see below | see below |

The site with a peer, step by step: after the reboot both are read-only `ClockUncorroborated` and refuse
the write so; once the flag is set both are read-only `LogicalCounterExhausted` and refuse the next
write so. At that refused write they first differ: the product's `LastCorroboratedSinceBoot` stays
00:05:01, the model's becomes 00:00:00. With the flag cleared the product returns to
`ClockUncorroborated`; the model stays `LogicalCounterExhausted`, and once the clock passes the forged
stamp is read-only no more. **The last write:** the product refuses it, `ReadOnly ClockUncorroborated`; the
model commits the label (one change, no event). At the convergence point the link heals and both lift
the state. **Not ruled.**

## Round fourteen

`origin/develop` merged. The round answers the adversarial review of the fuzzer (`reviews` keeps the
lead's rulings R1 to R10). What the review found, in short: three core seeds compared nothing after a
race and floors were met on steps not compared; a switched-off comparison passed the suite; nine
faults of its own went uncaught; a top-level list was compared as a multiset, unpaired identifiers
printed alike and hundreds of pairing conflicts per seed went unread; dispositions of an exchange of
several streams were hidden as "order open"; counters counted draws and standing alerts; the reducer
kept any finding of the same comparison; the invariants were narrower than this page said. Changes to
the instrument:

- **Races (R1).** Where the two worlds' outcomes of a race differ at the step's seed, the model's world
  is replayed to that step and the race run again under up to 24 other seeds; the first that gives the
  product's outcome (compared as a multiset of lines) becomes the model's world and the history goes on
  compared. Where none does, the finding `race` ("a race outcome the model did not produce in 24
  schedules") ends the history. A floor counts compared steps only. A refused outcome showing an `Hlc`
  is an invariant of each world at every step. Each summary gives the histories compared to their end.
- **Order open (R5).** The dispositions of an exchange of several streams are compared, in the outcome
  and in the log; the one exception, counted, is two incarnations of one site minted in the same
  millisecond.
- **Canonical form and pairing (R4).** Lists whose order the contract fixes are compared in order at
  every depth; an expunge's purges by the sequence of their kinds where X-4 fixes one (a project's);
  unpaired identifiers render as ordinals; a pairing conflict is a finding, but for four benign by
  construction (above, "The oracle"). The hundreds per seed were the purges of one blurred batch
  paired by their coordinates; they are gone.
- **Counters (R6).** A step counts when performed, a restore's mode where accepted, an alert when it
  becomes active.
- **The oracle's own tests (R2)**, **the reducer (R8)** and **the invariants (R9)**: above. The trace's
  bringing transaction is kept by the first change that stored an entity, never overwritten; it is still
  looked up by entity, since a dependency names a row, not a change.
- **Seeded faults (R3).** The review's nine (`OF1` to `OF9`) joined; each line names the comparison or
  check that must catch it; the script stops every run at `-Limit`, checks the reverse apply and clears
  the variables that would change a run. The generator gained a period's first day drawn across the
  range and three macros (`MoreShapes`): skews of 59, 60, 61, 119 and 120 seconds reaching a receipt,
  retention meeting aged, young and delete-conflicted deletes, a user's conversations a month apart
  expunged by period.
- **The marks' excuse (R7)** is gone; nothing is excused anywhere in this round.
- **This page (R10)**: the corrections the review listed, the weights, the coverage table of the
  current core.

**Round thirteen's histories**, traced again with nothing excused (`t14b-<name>` in the round's held
folder): M1 (e22, c38, n94), M2 (c49, c101), M3 (c19), n126, l20 (M4), l39, l53, l59 and the shapes
`fence-isolated`, `link-reg`, `link-reg-stopstart` now run clean. **l62 is not gone**: after the
forged largest counter reaches B, B is backed up and restored rejoining, stopped, degraded, beside;
B#2's `Replication.RestoreStep` is `Replaying` in the product and null in the model. My reading: the
model departs (it loses the restore step of the refused adoption); trace `t14b-l62`.

**What differs** (with nothing excused; `q14<tag><seed>` reduced, `t14<tag><seed>` traced, in the
round's held folder). Readings are mine.

| Shape | Seeds | Reduced | Product | Model | Reading |
|-------|-------|---------|---------|-------|---------|
| F-R1a, a stopped expunge's `Hlc` | core seed 75 of round thirteen (7 steps, `q14r1-75`); c 38, 40, 47, 68, 147 | three pages of a project at A; backup A; A restored rejoining, degraded, beside; a race of a pull by the retired A#1 against an expunge of the project at A#1 | refused `IncarnationRetired`, no `Hlc` | refused, with the `Hlc` of its last transaction | `Outcomes.cs`: "null when refused", a stopped expunge included. The model departs. |
| F-R1b, a race the model does not produce | core seed 77 of round thirteen (8 steps, `q14r1-77`) | three pages of a project at B; backup B; B restored rejoining, degraded, beside; A pulls B; a race of a pull by B#1 against an expunge at B#1 | purges the three pages and the project, then is refused `IncarnationRetired` before its audit event | in 24 schedules never stops between the project's purge and the audit event | X-7 allows a stop between any two transactions; the model has no yield there (inference). To rule. |
| F-93, an update to a row not held | core seed 93 of round thirteen (8 steps, `q14r5-93`); c 37 the same shape (inference) | chunking configuration made active at A; A pulls B; backup A; A restored rejoining, stopped, replacing; completion; the configuration made active again; convergence | buffers the update until its row arrives (D-1) | applies it, then supersedes the row's creation when it arrives | D-1 and decision 47: the change waits for the row. The model departs. Surfaced by R5. |
| F-91d, the model's exception at a convergence | seed 91 with the default weights (`r5-default`) | not reduced | accepts the skew | throws "logical counter would overflow" in its skew override | An exception is the model's; it should refuse. |
| F-36, a flag after change-log pruning | c 36 (13 steps, `q14c-36`) | a user and a conversation at B; settle; A expunges the user's conversations from day 150 (nothing purged; the request written); 182 days; settle; A prunes its log; a page and a revision at B; A pulls them; a message at A in the conversation, citing the revision | flags the conversation for the request (`Report.ConversationsFlaggedForFurtherRequest`) | flags nothing | X-8: a flag is computed "from the rows and audit events the site holds"; K-1 pruned the request's log row, not its audit event. The model reads the requests from its log and loses them when pruned. The model departs. |
| F-101 | c 101 | not reduced | at a convergence, a pull delivers an audit event, `LastHlc` and `Lag` move | the event is not delivered | Not read further. |

The oracle's own, found and mended this round: an expunge of named entities ordered by kind (c 102),
coordinates of forgeries used to pair (c 148, 32), and items named already paired again by place (c 60,
98, 126). None of them is a difference of the implementations.

**Distinct shapes** stayed at twelve or fewer through part one, so the stop rule did not apply.

**Fixed seeds chosen again.** The core is `148, 110, 31, 20, 79, 66, 135, 50, 26, 56, 150, 136, 72, 124,
132, 107, 63, 16, 21, 125`: all clean and compared to their end (20 histories in 237 s, the faults
script's baseline 261 s); every step kind and every mode of restore performed. Extended: 3 (catches
D2) and 22 (catches C1). Round thirteen's core is replaced whole: the widened generator draws other
histories from the same seeds, and seeds 75, 77, 93 and 47 of the old core meet F-R1a, F-R1b and F-93.
The floors are two thirds of what the new core reaches on compared steps. Three counters, among them
two of R1's nine, are reached by no clean history compared to its end, and fail the floors test:
`D-4 Superseded` (F-93's shape stands in the way), `D-7 Merged (from the buffer)` (F-R1a, seed 47) and
`X-7 expunge stopped part-way kept its purges` (F-R1a and F-R1b). The other seven of R1's nine are
reached on compared steps of the core.

**Surveys** (seeds 1 to 150, `Steps=40,ConvergeEvery=20`, nothing excused; n is round nine's generator
on this round's code, e this round's without the macros, c this round's):

| Histories | Clean | Compared to the end | What differs |
|-----------|------:|--------------------:|--------------|
| n | 136 (91 %) | 141 (94 %) | F-R1a 12 (9, 23, 40, 41, 57, 62, 72, 75, 91, 106, 112, 114); n38, the removals of chunks (below); n61, a publication released from the buffer, `Superseded` without moving the clock in the product, `Applied` moving it in the model |
| e | 149 (99 %) | 149 (99 %) | e53: two changes released from the buffer, `MovedClock` false in the product, true in the model |
| c | 142 (95 %) | 143 (95 %) | F-R1a 5 (38, 40, 47, 68, 147); F-93's shape (37); F-101 (101); F-36 (36) |

n38 (and the long run's seed 4) is, I think, the oracle's own: both worlds remove one chunk twice
among six, and list the removals in another order, so the ordinals of the unpaired chunk identifiers
(R4) fall on different places (`?2, ?2` against `?3, ?3`); the multiplicities agree. Not mended this
round. n61, e53 and F-101 were not reduced; readings of them are not given.

**Shapes built** (`shapes\<name>.json`, traced in `t14shape-<name>`):

- *An isolated restore whose backup holds the alert of a refusal as not registered, the peer having
  registered the site since* (`s1`): **agree**. Both carry `PeerNotRegistered` (origin A) into B#2 and
  clear it at the convergence.
- *An answered call when replication is enabled, and at a completion whose mark is pending, with the
  alert of a refusal as deregistered standing and no exchange after* (`s2`, `s2b`): both run alike, but
  **neither reached its point as built**: no instance carried `DeregisteredByPeer` into the restore
  (the backups were taken before the refusal). Not built again.
- *A restore's call refused as not registered while its loaded rows hold the alert of a refusal as
  deregistered* (`s3`): runs alike in both; that the restore met the refusal was not checked in the trace.
- *A change that waits for skew and then for a missing dependency* (`s4`): **not reached**. With two
  sites a missing dependency lies in another stream, and a pull through a change brings its stream's
  earlier changes with it; what was built waits for skew only (and agrees). A jump of the wall clock
  makes the site read-only; a synchronised reboot ahead was used instead.
- *l62's history with a completion after the clock has moved* (`s5`) and *a load whose call is refused
  as deregistered and whose adoption is refused, completed with the peer out of reach* (`s6`):
  **differ**, at the restore itself, as l62 does (B#2 `Replaying` in the product, no restore step in
  the model), before either reaches its point.

**The gate**, at the last commit (the machine ran a game throughout the timed runs: about 55 to 65 %
of the processor was busy before they started; the times may be high):

- The fixed seeds: the 20 core seeds run clean, each compared to its end, in 252 s alone (237 s in the
  suite's test earlier, quieter): **holds**, within 300 s.
- Every floor met on compared steps: **does not hold**. Three counters stay at zero (above).
- All 28 faults caught by what each names: **does not hold**: 25. G3 not found; OF2 cannot be; OF7
  waits on F-R1a and F-R1b.
- The planted-difference tests in the suite pass, and the reviewer's mutant fails nine of them: **holds**.
- A long run of 1800 s meets no difference: **does not hold**. Default weights, seeds from 1: 72
  histories in 1810 s (4 in long mode until seed 4 differed, then 68 in survey mode), 60 clean, 61
  compared to their end. What differs: F-R1a (17, 38, 40, 47, 68), the removals' ordinals (4, 51; the
  oracle's, I think), F-36's shape (36), a log row at a convergence (37, likely F-93's shape), a page
  held by the product only (20), a mark of 0 for a stream in the product and none in the model (46,
  round thirteen's M1 shape on another path), read-only `DeregisteredByPeer` in the model and not in the
  product (59, round thirteen's l59 shape). None of these was reduced.

**Not reached this round:** reductions of n38, n61, e53, F-101 and the long run's 20, 37, 46, 59; a
search of seeds above 150 for G3; the shapes s2, s2b and s4 as intended; the mending of the ordinals in
an unordered list (n38); the forged partial embedding set (carried to a later round by the brief).

### Round fourteen, the follow-up

After the lead's rulings on round fourteen (M1 to M6 for the model; nothing ruled for the product yet),
the fuzzer's follow-up reduced and traced the nine histories left, mended the ordinals, replaced OF2
and ran the faults and the shapes again. Nothing in `src` or `Reference` changed; nothing is excused.
Reductions ran with a budget of 8 minutes (`ALEXANDRIA_FUZZ_REDUCE_MINUTES`); where it ran out the
history is the smallest found then. Reduced histories are `m-q-<name>`, traces `m-t-<name>`, in the
round's held folder. Readings are mine.

| History | Reduced | What differs | Sentence | Reading |
|---------|---------|--------------|----------|---------|
| c 101 | 7 steps | unregistered; A restored rejoining, stopped; B seeded from A#2; B#2 deregisters A; A#2 pulls (refused as deregistered, in maintenance); at the convergence B#2 registers A, A#2's pull completes and A#2 opens; A#2 then registers B: committed in the product, refused read-only `DeregisteredByPeer` in the model | K-4: "only a completed exchange answered by the peer's current incarnation lifts the fence ... It lifts when the peer has registered the site again and an exchange with that peer completes" | the model departs: it keeps the fence of a site that holds no peer row for the peer after a completed exchange |
| l 59 | 4 steps | unregistered; B deregisters A; A pulls (refused, fenced, alert); B registers A; A pulls, completed: the model ends the alert and keeps the fence | K-4, as for c 101 | the model departs; the same shape as c 101. Round thirteen's l59 fixed the product's raising of the fence at a site with no peer row; this is the lifting of it, in the model |
| e 53 | 48 steps (budget ran out) | at an old instance of B running beside, changes of the current incarnation released from the skew buffer: `MovedClock` false in the product, true in the model; the product's own clock ends at those changes' HLC | `Outcomes.cs` (`DeliveredChange`): "every change that passed the skew check does, whatever became of it afterwards"; T-3 | the product departs: its report contradicts its own clock |
| n 61 | 72 steps (budget ran out) | at the old instance B, a publication of B#2 released from the skew buffer before A's publication of the same generation: `Superseded`, `MovedClock` false in the product; `Applied`, true in the model | `MovedClock` as for e 53; D-7: "as superseded only when it alters nothing" | the product departs on `MovedClock` (the e 53 shape); on the disposition, I think the product departs as well: the receiver held no publication of that generation when it was released (the product's own journal releases it first) |
| l 20 | 9 steps | one expunge naming a page and its second revision at B; A pulls with a batch of two and stops after the first purge: the product's first purge is the revision's, the model's the page's | X-4 orders the purges of a project's expunge only | neither departs: the contract leaves the order of an expunge of named entities open, and the history shows it. To rule: fix the order, or the fuzzer must treat a pull stopped inside such an expunge as an open order |
| l 37 | 91 steps (budget ran out) | B#3 receives A's `ModelProfileAccess.Update` before B#2's creation of the row: the product buffers it (D-1) and applies the creation, the model applies the update and supersedes the creation | D-1 | F-93's shape (ruled M3), on a row keyed by its profile |
| c 37 | 8 steps | B#2 and A each set a profile's access; at B#2, A's later creation of the row: `Applied` in the product, `Superseded` in the model; the states agree | N-3: the row records "the lowest site id and then the lowest HLC"; D-7: "a received creation that changes them and nothing else has altered the row, and is recorded as applied" | not F-93's shape. The model departs: A has the lower site id, so its creation moves the row's coordinates |
| l 46 | 13 steps | B#4 seeded, stopped, from A#2's seed, which holds B#3's incarnation with nothing received of it: the product's mark for that stream is 0, the model shows none | I-7: the mark is "what the loaded rows hold and the head the peer reports"; `State.SiteLocal.cs` does not say whether a mark of 0 is shown | to rule; round thirteen's M1 family (the mark from the loaded rows) on a seed's path. I lean to the product, since the loaded rows hold a cursor for the stream |
| 91 (F-91d) | 7 steps | a forged change with the largest logical counter, deferred for skew at B; at the convergence B accepts the skew: the product refuses read-only `LogicalCounterExhausted`, three times; the model throws | T-5; ruled M4 | the model departs, as ruled. The oracle now traces the step that threw (commit "Oracle: a step that throws is traced") |

**Ordinals (R4).** Committed before this follow-up was taken over: an unordered list is sorted by its
items with every unpaired identifier read alike, then by multiplicity, before the ordinals are given
(`CanonTests`). n 38 and the long run's seeds 4 and 51, replayed from their saved histories: **gone**
(each clean and compared to its end).

**Faults.** OF2 is withdrawn (its line stays in `faults.txt`, commented, with the reason). In its place
**OF2b** drops K-4's acknowledgement from X-3's test of a delete record, so retention purges a deleted
page, document or project whose latest delete record a registered peer has not acknowledged. A
history observes it: page at A; settle; A deletes it; 91 days; A pulls from B (B fresh, but it has
not received the delete); retention at A purges the page in the product only (`PurgesIssued`, then
the state). That history, built by hand, is clean without the fault. No fixed seed reaches it, nor
any of seeds 151 to 300 (searched with the fault applied): the generator draws no aged delete with a
fresh peer that has not received it. **G3** is caught by seed 198, found by a search of 151 to 300,
now an extended seed (260 also catches it). The run at the last commit (`-Limit 900`, nothing
excused): baseline 23 histories in 289 s; **26 of the 28 caught by what each names**, the seeds and
comparisons as in the table above, with G3 by extended seed 198 (23 histories, 227 s). Not caught:
OF2b (above) and OF7 (it waits on M1 and M2).

**Shapes built again** (`shapes\<name>.json`, traced in `m-shape-<name>`):

- `s2` (a rejoining restore, stopped, its link down, from a backup taken after the refusal; A
  registers B; the completion is answered with the mark pending): **agree**, but the restored B#2
  carries neither the alert nor the fence of the refusal in either, though K-4 says "a restore that
  takes no answer from its peer keeps what its loaded rows hold of the peer's last answer, the fence
  and the alert alike". So it did not reach its point, and both may depart from that sentence. To rule.
- `s2b` (the same backup restored isolated, then enabled after A registers B): **agree**, and reached:
  B#2 carries the alert and the fence; the enable's answered call lifts both.
- `s3` (a rejoining restore whose call meets "not registered" while its loaded rows hold the
  deregistered alert): **differ** at the restore. The product raises `PeerNotRegistered` at B#2, the
  model raises nothing; neither keeps the loaded `DeregisteredByPeer` alert. K-4: "A site that is
  loading a seed or restoring treats 'not registered' as a peer it cannot reach (I-6). A running site
  that receives it does the same for that exchange and raises an alert". I read the product as
  departing on the alert. Whether the refusal is an answer of another kind that ends the loaded alert
  or no answer at all, which keeps it, the contract does not settle; to rule.
- `s4b` (a forgery with an extra dependency of a change B holds deferred for skew; the skew accepted):
  **agree**, and reached. The change waits again for `Page:never`, and its `ReceivedAt` becomes the
  acceptance's time, as D-10 and `BufferEntry` say. `s4` as first built forged a change B did not
  hold, which the fuzzer skips.

**Seeds 151 to 300** (searched with G3 or OF2b applied, neither of which touched these): 140 clean.
Seed 151 differs at head without any fault too (a source's lexically active generation); 183, 197,
221, 242, 246, 268 and 297 differ with a fault applied and were not run at head. None was reduced.

## Round thirteen

`origin/develop` merged (the rules through decision 59, both sides' fixes of round twelve, P0-19). The
fuzzing project's lock file was brought up to the merged simulation's dependencies. Changes to the
instrument:

- **The trace shows each release from the buffer in the transaction that made it.** A journal looks at
  every running instance before each transaction either implementation begins (the product through
  its transaction interceptor, the model at the start of each of its transactions: the same yield
  point the race scheduler uses) and once more after each step, and writes what changed in each
  instance's log and buffer as one numbered transaction: what it received and with which disposition,
  what it wrote of its own, and what it released from the buffer, with the reason the change waited
  and, for each dependency it waited for, the transaction that brought it (`product tx N at X:` and
  `model tx N at X:` lines under each step). A test of the instrument
  (`InstrumentTests`) replays a restore that buffers a page's revision for its page and its project,
  pulls them whole and in batches of one, and checks on both sides that the release is in the
  transaction that brought the last of them, and that nothing after it releases anything. Both sides
  release there. A history traced and untraced finds the same.
- **A restore whose peer was rebuilt from a seed it exported** is no longer counted apart: decision 59
  lets its mark fall, so a restore left replaying there fails the invariant like any other.
- **`ALEXANDRIA_FUZZ_EXCUSES`** names diagnostic excuses to add to a run and its reduction. The one
  there is, `R13-high-water-marks`, covers every high-water mark line; it is never one of the suite's
  excuses. The surveys below were run without it, then their differing histories again with it, to
  see what lies behind the round's first difference.

**The fixed seeds are not clean.** Core seeds 143, 73, 135 and 56 (and the smoke run at 143) differ at
`Replication.HighWaterMark` (M1 below); the other 17 run clean and the floors hold. The extended seeds
were not run in the suite. With M1 excused the core and extended seeds run clean (the faults script's
baseline below). They were not chosen again.

**Surveys** (seeds 1 to 150, `Steps=40,ConvergeEvery=20`; sets as in round twelve):

| Histories | Round twelve | Now | Behind M1 |
|-----------|-------------:|----:|-----------|
| Round nine's generator (n) | 134 | **116** | 33 of 34 clean; n126 (both sides, below) |
| The earlier generator (e) | 147 | **121** | 29 of 29 clean |
| This round's generator (c) | 127 | **99** | 48 of 51 clean; c19, c49, c101 |

Nothing was counted apart.

**What differs** (`q13<set><seed>` reduced, `t13<set><seed>` traced, in the round's held folder):

| Shape | Seeds | Reduced (seed) | Product | Model | Reading |
|-------|-------|----------------|---------|-------|---------|
| M1, the value of a restore's mark | n 33, e 29, c 51 (every differing history but n126 first differs here) | unregistered: project at A; backup A; project at A; A restored rejoining, stopped, replacing; A#2 pulls B's changes one at a time (e22). Also c38 (B restored isolated after a race; convergence) and n94 (A restored isolated, that instance backed up and restored rejoining; convergence) | the mark is what the peer reports: 6 (e22), 4 (c38), 0 for a stream the peer never received (n94) | what the loaded rows hold where that is more: 7, 6, 2 | I-7's first sentence takes the mark from "what the loaded rows hold and the head the peer reports"; decision 59's fall is for a peer seeded since, which none of these peers is. My reading: the product departs; but decision 59's "a mark is what the peer's current incarnation reports" can be read the product's way. Behind it, nothing else differs in these histories, and both open at the same step. |
| M2, a restore with no peer row whose peer was seeded from it since | c 49, 101 | unregistered: backup A; A restored rejoining, stopped, replacing (mark siteB/#3 = 3, from B's answer); seed exported at A#2; B rebuilt from it; convergence (c49) | A#2's mark of B's old stream falls to what B#2 reports (0); A#2 opens and writes; B#2 receives its write | the mark stays 3; A#2 replays for ever | Decision 59 (I-7): where the peer, seeded since, reports less of a retired stream than the mark asks for, the mark is what it now reports. My reading: the model departs on this path (no peer row; n101's path, with a peer row, now completes in both). |
| M3, the actor of `ClockAcceptedWithoutPeer` | c 19 | unregistered: … A restored isolated, replacing; A#2 reboots 90 s off; … (c19, 19 steps; the reduction ran out of its 20 minutes) | the audit event has no actor | its actor is the site, as a principal | Both now name the site as the target (decision 59). R-7 gives the changes of a first start and of an adoption no actor, "not a principal"; a reboot's acceptance is neither, and no rule names its actor. My reading: the model departs; to rule. |

Both sides also fail one invariant together: **n126** (reduced: an embedding set buffered as an unknown
operation at B; B restored; A restored; convergence). At rest B#2 and A#2 are both replaying and wait on
each other (decision 57's known limit, which the oracle allows for), and B#2 still holds the set buffered
as unknown though the convergence made its build current. The oracle's check of buffers at rest does not
allow for that limit; whether a replaying instance judges its buffer again when its build changes is not
written. Left as a finding for the lead.

Round twelve's gate shapes, at the same seeds: running time at a refused exchange (n150, c43), read-only
after a refusal by rule version (n134, c134), a retired restore meeting pruned history (e77, e85), e10,
the stream order of an enable replay (c60, c100), a restore with no peer row (c146), collection after a
forged copy (c23), `NoChunksWithRecordedHash`, and n61/n107 are **gone**. The target of
`ClockAcceptedWithoutPeer` is gone; c19 now differs on its actor (M3), and c49 on M2.

**Shapes built** (`shapes\<name>.json`, traced in `t13shape-<name>`, and with M1 excused in
`t13shapex-<name>`):

- *A refusal by rule version from an old instance* (`rv-old`, `rv-current`, `rv-none`, `rv2-old`,
  `rv2-current`): B restored rejoining beside, A on rules 3 (or 2), 30 s at A, then a pull by B#1 (old),
  B#2 (current) or nobody, then A backed up and restored to read what it stored. **Agree.** Both store
  the running time at the refusal, from the old instance as from the current one (31 s; 1 s with no
  pull). Both record the caller's rule versions (2, minimum 1) when the caller is the current instance,
  and keep the current instance's (1, 1) when it is the old one.
- *A peer row's fence carried in a backup and restored* (`fence-rejoin`, `fence-rejoin-stopped`,
  `fence-isolated`): B refused as deregistered and backed up fenced; A registers B again and a pull
  lifts the fence; B restored from the fenced backup. Rejoining (with or without a stop): **agree**, the
  restore's call to A completes and B#2 opens writable. Isolated: **differ**. Both carry the fence
  (read-only `DeregisteredByPeer`) until the enable's replay from A lifts it; the product carries the
  alert too (`DeregisteredByPeer`, active), the model none. K-4: the alert stands for as long as the
  peer's last answer was that refusal, and the loaded row's last answer is the refusal. My reading: the
  model departs; whether an isolated restore carries an alert is not written.
- *A restore's link to its peer across a stop and a start* (`link-unreg`, `link-unreg-stopstart`,
  `link-reg`, `link-reg-stopstart`): A restored rejoining, replacing, while the link is down; with or
  without a stop and a start; link up; completion; pull; completion; a write; settle. Unregistered:
  **agree** but for M1. Registered: **differ**, with or without the stop and start: the product takes
  its mark at the first completion after the link comes up and opens there; the model takes it only at
  the completion after a pull. I-6 and K-4: when the peer answers, "at a completion or in an exchange",
  the restore takes its mark. My reading: the model departs. The model forgetting the link across a stop
  and a start was not seen.
- *A forged partial embedding set*: **not built.** The contract's forgeries (`Reused`, `Other`, `Second`,
  `ExtraDependency`, `MaximalCounter`) hold no partial set, and adding one means a forgery kind in both
  forgers, one of them in the reference model, which this round does not touch.

**More shapes, met by the gate's long run** (default weights; with M1 excused; `q13l<seed>`, `t13l<seed>`):

| Seed | Reduced | Product | Model | Reading |
|------|---------|---------|-------|---------|
| l20 (M4) | B's clock an hour ahead; page at A; settle; A's build does not know `AddRevision`; a revision at B; A pulls it (buffered for skew); 31 days; settle (it waits on as unknown) | the buffer entry's `ReceivedAt` and running time are taken again (31 days) | they stay at the receipt (0) | D-10 says the time buffered for skew or as unknown does not count if the change then waits for a missing dependency; for skew to unknown it says nothing. The contract's name is the receipt. My reading: the product departs; to rule. |
| l39 | a local user and a general conversation of theirs at A, with no message; settle; at B, an expunge of that user's conversations to day 400 | purges nothing; writes the request | purges the conversation | X-8: a conversation falls within a period "when one of its messages was written in it". My reading: the model departs. |
| l53 | 85 steps (the reducer ran out of its 20 minutes): restores of A, then a project deleted at A#6 | the delete record's `ObservedWatermarks` leaves out A's retired incarnation #26 | records it at 0 | P-6: the delete records, for an incarnation of its own that it has retired, its applied watermark for that stream. My reading: the product departs, by leaving out a zero; not traced further. |
| l59 | unregistered: B deregisters A; A pulls from B (refused as deregistered on both) | A neither fenced nor alerted | A read-only `DeregisteredByPeer`, alert active | K-4: a site that receives that refusal fences itself and raises an alert; nothing excepts a site with no peer row. My reading: the product departs. |
| l62 | page at A; B pulls it; a forged copy with the largest logical counter reaches B (read-only `LogicalCounterExhausted` on both); backup B; restore it rejoining, stopped, degraded, beside | not seen: the run stops at the model's exception | throws (`The logical counter would overflow`) in the adoption's stamp | An exception is the model's. My reading: the model departs; what the adoption should do (refuse, or adopt above the counter) is not written. |

**Seeded faults**, run with M1 excused (`ALEXANDRIA_FUZZ_EXCUSES=R13-high-water-marks`), since without it
the baseline fails at core seed 143: every one of the nineteen found (baseline 23 histories in 259 s, the
machine quiet), by the same histories as in round twelve: T, T2, I, I2, R, P, P2, G, K, X3 by core seed
143; D, R2 by 95; X, G2, K2 by 33; C1 by 63 (incremental alone); C3 by 31 (site against site alone); D2 by
93 and G3 by 3 (extended). R and D2 still only by the product's own check. The first run of the script
found none: its `-Out` lay inside a checkout, where `git apply` skips every path outside the current
directory and still succeeds, so every fault ran unseeded. The script now fails a fault whose patch is
skipped.

**Where the gate stands.** Not met.

- The fixed seeds are not clean: four core seeds meet M1. With M1 excused, the 21 core and 2 extended
  seeds run clean, and the core alone took 230 s with the machine quiet (under the 300 s budget).
- The long run of 1800 s (default weights) meets M1 in its first history (seed 1, 40 s). With M1 excused
  it ran 20 histories in 505 s and met M4 at seed 20; the rest of the 1800 s, in survey mode from seed
  21, ran 53 histories in 1295 s and met four more (l39, l53, l59, l62): 5 of 73 histories differ besides
  M1.
- Clean shares of the surveys: 77 %, 81 % and 66 %; with M1 excused, 99 %, 100 % and 98 %.
- What is left: the rulings on M1 (the value of a mark), M3, M4 and the isolated restore's alert, and
  fixes on each side for the others: M2, the registered restore's mark at a completion, l39 and l62 the
  model's; l53 and l59 the product's. n126 wants a ruling on the oracle's check (or on a replaying
  instance's buffer).

**Not reached this round:** the fixed seeds were not chosen again (asked not to, and none needs it: every
fault is still found); the forged partial embedding set; the reduction of l53 and of c19 below 19 steps;
what the product does in l62.

## Round twelve

`origin/develop` merged (the rules through decision 58, every fix round through the eleventh, P0-18).
Changes to the instrument:

- **Audit events of one batch pair by their target alone** (n1): one implementation's retention audit
  event names the project a page was purged for besides the page, the other's does not, so pairing on
  every identifier in the payload paired nothing.
- **A restore whose peer was rebuilt from a seed it exported itself** (n101) is counted apart
  (`Apart: a restore whose peer was rebuilt from its own seed`) and does not fail the invariant, until it
  is ruled: its mark asks for more of a stream than the peer's current instance holds, and that instance
  was seeded from this site.
- **The trace** shows every delivered change with its disposition in the order of application, for
  every exchange, and each instance's log extent and record of removals.
- **The fixed seeds are chosen again** (below), now with every family drawn.

**Surveys** (seeds 1 to 150, `Steps=40,ConvergeEvery=20`):

| Histories | Round eleven | Now | Counted apart |
|-----------|-------------:|----:|--------------:|
| Round nine's generator | 114 | **134** | 2 (101, 150) |
| The earlier generator | 146 | **147** | 0 |
| This round's generator | 104 | **127** | 4 (49, 50, 101, 150) |

In this round's 150, in clean histories: `Exchange NotRegistered` and `PeerNotRegistered` 11,
`WaitingForUnknownPurge` 11, `LogicalCounterExhausted` 13.

**What differs** (`q12<set><seed>`, `t12<set><seed>`; sets as in round eleven):

| Seeds | Reduced (seed) | Product | Model |
|-------|----------------|---------|-------|
| n 2, 18, 25, 40, 47, 66, 102, 110, 124, 126, 136, 147; c 2, 18, 25, 35, 36, 40, 66, 78, 102, 106, 107, 110, 116, 130, 136 | A's generation; revisions at both; 91 days; both collect; A republishes with other text; settle; A publishes a newer generation (extractor 2) (n2) | no alert | `NoChunksWithRecordedHash` at A, raised at the step the generation stops being its source's lexically active one |
| n 61, 107 | (traced below) | | |
| n 150; c 43 | the counter at a refused exchange: n150 B deregisters A, 23 days, settle, backup, restore; c43 unregistered, 31 days, settle, backup, restore | the restored instance's running time 0 | 23 days; 31 days. The rule's list stores the counter at a responder's refusal and at a refusal recorded where no peer row is held |
| n 134; c 134 | A on rules 2 deregisters B; B refused; A registers B; settle refused by rule version (n134) | B no longer read-only | B still read-only `DeregisteredByPeer` (the fence lifts only when an exchange completes) |
| e 77, 85 | A restored twice (the first stopped and retired); B prunes; convergence (e77) | the retired A#2's step stays `Replaying` through four completions | `PrunedHistory` at the first pull's handshake |
| e 10 | B restored beside, degraded; 91 days; A prunes; convergence (e10) | B#2 completes and opens | B#2 stops at `PrunedHistory` at the convergence's first pull |
| c 60, 100 | (c60 traced below) | | |
| c 19, 49 | unregistered: A reboots with its clock 90 s off (c19) | the `ClockAcceptedWithoutPeer` audit event has no target | its target is A's site |
| c 146 | unregistered: link down; A restored stopped; convergence (c146) | A#2 takes its mark from B's later answer and opens | A#2 never takes its mark (the shape of step 4's third history) |
| c 23 | generations at both; collection at A after 91 days; a forged copy of A's generation; 91 days; collection again (c23) | collects nothing | collects the generation again |

**Traced with the order of application.**

- *n107* (`q12n107`, `t12n107`). At A#2, in the settle of step 90, both sides take the streams in the
  same order: A's old stream 21 to 23 (its generation and set wait for a missing dependency), then B's 4 to
  10 and B#2's 1 and 2, then the two waiting changes released. Just before the release both hold B's
  generation (applied) and B's set (two vectors). The two creations of the generation row carry HLCs equal
  but for the site, A's site lower. The product records A's generation `Superseded` and discards its set
  at D-4 step 7; the model applies both, replacing B's two vectors, which are the two removals it
  records. The order agrees; the judgement of the released creation differs.
- *c60* (`q12c60`, `t12c60`, and `trace-generation-rows.txt` there with the generation rows in each
  log's order). The two creations (A's and B's) of one generation row carry HLCs equal but for the site,
  B's site lower. At A and at B#4 both sides record the same. B#3, opened isolated, is enabled at the
  convergence and replays from A, which serves both streams; that replay's deliveries are not in any
  outcome the contract gives, but the dispositions stored show the order: the product stores B's creation
  `Superseded` and A's `Applied`, so it applied A's stream first; the model stores both `Applied`, so it
  applied B's (the lower site) first, as decision 58 orders.
- *n61* (`q12n61`, `t12n61`). The pruning at step 106 is B#2's (its log drops B's old stream and the first
  two of its own) and changes neither record; removals are compared only at a convergence and at a
  history's last step, so the difference shows there. It was made at step 103: the old B, retired, held
  changes of both streams in its buffer for skew, and the 91 days released them in different orders. The
  product released B's stream first (the attachment's creation applied), then A's (its purge applied: the
  removal recorded). The model released A's first (the purge applied, nothing held), then the attachment's
  creation (`NoOpPurged`): no removal.

**Shapes built** (`q12shape-<name>`, `t12shape-<name>`):

- *A crash inside a pulled batch holding a purge* (`crash1` to `crash6`: B pulls A's revision, its purge,
  the purge's audit event and a page, crashing after k). k = 1: the same. k = 2: the product keeps the
  revision's change (cursor 19), the model nothing (18). k ≥ 3: the product keeps the revision and its
  purge (purge set, cursor 20), the model nothing. The product commits each purge as a transaction of its
  own (X-4); the model rolls the whole batch back, as the contract's sentence on `StopAfterApplying` says.
- *An old instance's answer and the fence* (`fence`): B refused as deregistered, A registers it again, A
  restored beside; B pulls from the old A#1, which completes. The product's B stays read-only
  (`DeregisteredByPeer`) until an exchange with A#2; the model's fence lifts at A#1's answer and B writes.
- *A restoring site with no peer row* (`nopeer`, unregistered): A restored while the link is down, then
  the link up. The product takes its mark at the next completion and opens at the one after; the model
  never takes its mark and stays replaying.
- *The running-time counter* (`rt-*`: 30 s at A, then a derivation of the same text, of another text that
  stores nothing, an idempotent creation, an expunge, or nothing, then a backup and a restore). Both agree
  in every case: 31 s after any of the writes, 1 s with none.

**Fixed seeds** chosen again (the table under "Coverage counters"): 21 core seeds with the default weights;
the floors set again at two thirds of what they reach. The core ran clean in 328 s with the machine
shared. The extended set is now 3 (finds G3) and 93 (finds D2, by the product's own check), found by
running each fault over the clean histories outside the core; 90 and 265 found them only under the old
weights.

**Seeded faults** with the new seeds: every one of the nineteen found (baseline 23 histories, 687 s on a
machine shared with another suite). T, T2, I, I2, R, P, P2, G, K, X3 by core seed 143; D, R2 by 95; X, G2,
K2 by 33; C1 by 63 (incremental alone); C3 by 31 (site against site alone); D2 by 93 and G3 by 3
(extended). R and D2 still only by the product's own check.

**Where the gate stands.** The 21 core and 2 extended seeds run clean, in the suite and as the faults
script's baseline. Clean shares of the surveys: 89 % (round nine's generator), 98 % (the earlier), 85 %
(this round's), with 3 % counted apart. A long run of 1800 s, about 100 histories of this generator,
would still meet a difference: in 150 histories 15 meet `NoChunksWithRecordedHash` first and 8 something
else, in eight shapes.

## Round eleven

`feature/p0-17-model-fixes-10` merged (decision 57: round ten's differences fixed on both sides; every
report of D-10 is one alert for each origin; a site merges what an exchange says of incarnations only
into a `Site` row it holds; the model now does after each pulled batch what it did at the next
transaction). Changes to the instrument:

- **The invariant on a restore left replaying** also excuses an instance whose peer's current instance is
  itself in maintenance at `Replaying` and was not restored isolated: two rejoining restores at once wait
  on each other (finding 137, a known limit of both implementations, carried to the gate report). With
  the two excuses it had, nothing else.
- **The convergence looks for pruned history after every settle**, not once (finding 139).
- **`Forgery.MaximalCounter`** (contract, both adapters' forgers, the reference one in its forger only):
  a copy of a change whose HLC carries the largest logical counter. `CounterAtItsLargest` joins the
  more-shapes family (nine shapes): the receiver pulls a page's creation, receives the forged copy, writes
  in the same millisecond (refused, read-only `LogicalCounterExhausted`), then a second later (committed).
  Both implementations agree on that.

**Surveys** (seeds 1 to 150, `Steps=40,ConvergeEvery=20`):

| Histories | Clean before | Clean now |
|-----------|-------------:|----------:|
| Round nine's generator, every shape | 93 | **114** |
| The earlier rounds' (`Shapes=0,MoreShapes=0`) | 148 | **146** (26, 68, 132, 143) |
| This round's generator (every shape, `Unregistered` in 10 of 100) | | **104** |

In this round's 150: `Exchange NotRegistered` and `PeerNotRegistered` in 21 histories (6 clean),
`WaitingForUnknownPurge` in 14 (8 clean), `LogicalCounterExhausted` in 17 (11 clean). Every gate counter is
now reached in a clean history.

**What differs, reduced and traced** (`q11<set><seed>\reduced-test.cs`, `t11<set><seed>\trace-1.txt`;
set `n` round nine's generator, `e` the earlier one, `c` this round's):

| Seeds (first difference) | Reduced (seed) | Product | Model |
|--------------------------|----------------|---------|-------|
| n 2, 3, 18, 25, 40, 47, 66, 110, 124, 136, 147; c 18, 35, 36, 48, 66, 78, 102, 106, 107, 110, 116, 130, 136 | A publishes a generation; B a newer revision; 91 days; B collects the chunks; A publishes the same generation with other text (`ChunksStored` false); settle (n2) | no alert | `NoChunksWithRecordedHash` at A; no exchange obtained a chunk set, and A, which never ran collection, still holds the chunks it published |
| n 38, 68, 83, 102; c 2, 25, 40, 68 | `RowKeptForEmbeddingSet` after both sites expunge their revision (n38) | origin A | origin none |
| n 52, 81, 140; c 81, 140 | generations of one source under differing texts at both sites, a restore, settle (n52) | no chunk set obtained | both exchanges obtain the chunk set of the generation |
| n 70, 73, 145; e 132; c 17, 43, 70, 93 | A's clock runs 30 s; chunk collection at A; backup; restore (n70) | A#2's running time 30 s | 0 |
| n 33, 37; c 33, 37, 100, 128 | B publishes the set of a generation whose set A published and B already received (n33) | commits it | refuses it `Invalid` |
| n 129, 149; c 80; n 119 | A restored twice (the second beside, degraded); 91 days; B prunes; convergence (n129); or a handshake from A#2 after B pruned (n119) | A#2 stops at `PrunedHistory` | A#2 completes (n129), or stays `Adopted` (n119) |
| n 107, 61; e 143 | restores, publications, expunges (n107, n61, e143) | n107: no removal at A#2; n61, e143: records the removal of an attachment, or a revision, under its purge | n107: two removals of embeddings (`DerivedRows`); n61, e143: none |
| n 1, 31; c 1, 19, 31 | a project and page deleted; 91 days; retention at B (n1) | both issue the same two purges in the same order; the two `RetentionPurge` audit events pair the other way round | — probably the oracle's pairing of one run's audit events |
| n 101 | backup A; project at A; settle; page at B; A restored stopped; a pull crashing after one change; a seed of B exported by A#2; convergence (n101) | **both** leave A#2 at `Replaying`: its mark asks for B's old stream up to 5, and B, rebuilt from A#2's own seed, holds it up to 4 | the same |
| n 111; c 111 | a generation at B; B expunges the project; the reconciler at A; convergence (n111) | nothing due | the purged revision still due for local embedding |
| n 27; c 27 | A's clock a day ahead; B deletes a page; 91 days; retention at A (n27) | purges nothing | purges the page |
| n 126; c 23, 105, 126 | sets of two generations of one source at B and A; the reconciler at B (n126) | removes the source's vectors in the space | removes none |
| n 87 | two rejoining restores; the old B rebooted 90 s off; convergence (n87) | no alert | `ClockUncorroborated` at B |
| n 134 | A on rules 2; A deregisters B; B pulls; A registers B again; settle (refused by rule version) (n134) | no alert | `DeregisteredByPeer` still |
| e 26 | unregistered: both sites create and activate a chunking configuration; convergence (e26) | applies each site's `Setting` creation at the other | supersedes B's at A |
| e 68 | unregistered: A restored again after B pruned (e68) | `PrunedHistory` with no origin | origin B |
| c 8, 49, 101 | unregistered: B restored, A prunes, convergence (c8) | A's row of B retires nothing | retires B's two earlier incarnations |
| c 42 | unregistered: A restored twice, the link down, settle (c42) | `PeerNotRegistered` at B | none |
| c 146 | unregistered: link down; A restored stopped (c146) | A#2's mark pending (`{}`) | captured, A's own stream at 6 |
| c 60 | a long history (c60) | B#3 logs its generation as superseded | applied |
| c 62 | a `MaximalCounter` forgery at B#2 restored from a backup holding an earlier forgery (c62) | rejected `CoordinatesReused`, clock not moved | rejected `Fault`, clock moved |
| 142 (the reduced history of round ten's 126) | B restored beside, degraded, A rejoining beside; convergence | the old A never learns B's new incarnation, so the old B is never fenced | the old A merges what B#2's request said once B's row arrives, and fences the old B |

The c62 row is an adapter's: the product adapter numbers its forgeries per instance, so a restored
instance that holds an earlier forgery gets the same coordinates again; the contract gives every forgery
coordinates of its own.

**The two points found by reading.**

- *A puller with no peer row keeps the answer's report (model) or nothing (product).* Built twice
  (`q11report`): A pulls from B with no row for B, under rules below its minimum, then registers B. No
  difference shows: with no peer row there is no `PeerView` and no alert on either side, and after the
  registration both show no reported heads or rules until the next exchange. Not observable through the
  contract as it stands.
- *The model merges what earlier exchanges said of a site's incarnations when the site's row arrives; the
  product at the next exchange.* **Shows** (`q11incarnation`): B restored rejoining (B#2 tells A of its
  incarnation before A holds B's row); A pulls through B's first change. The model's A then knows B#2's
  incarnation and the old one's fence; the product's knows only B's first incarnation, until its next pull
  from B#2. 142 is the same, and lasting: there the only instance that could tell the product's A again is
  B#2, which stays replaying, so the old B is never fenced and keeps writing.

**Seeded faults.** The nineteen run again on this round's merged code: the baseline finds nothing (23
histories, 278 s), and every fault is found by the same seed and comparison as in rounds eight and ten;
R and D2 still only by the product's own check.

**Where the fixed seeds stand.** The 21 core and 2 extended seeds run clean (the suite and the faults
script's baseline). A random survey runs clean in 69 of 100 histories with this round's generator (104 of
150), 76 with round nine's, 97 with the earlier one's. A long run of 1800 s draws about 100 histories, so
it would meet a difference within minutes until the rows above are ruled and fixed; the largest groups
are `NoChunksWithRecordedHash` (13 of this generator's 46) and `RowKeptForEmbeddingSet` (4), one
sentence each.

## Round ten

`feature/p0-17-model-fixes-9` merged (the ninth round's fixes on both sides; the model now throws rather
than record a removal its own list does not declare). Changes to the instrument:

- **The invariant on a restore left replaying** excuses an instance whose incarnation is retired (it
  knows its own incarnation as not current, or holds `SelfFenced`) and one stopped at pruned history
  (its restore step, or its alert `PrunedHistory`), and nothing else.
- **A world whose sites are not registered with each other**: `History.Unregistered` builds the world
  with `RegisterPeers = false` (as the frozen case C-008 does), so an exchange meets `NotRegistered` and
  the alert `PeerNotRegistered`; drawn in a tenth of histories (`Weights.Unregistered`, 10 in 100), and
  printed by the reducer. The fixed seeds draw none (`FixedSeedRuns.Weights` sets it to 0), so their
  histories stay as chosen.
- **`RevisionWaitingOnAnUnknownPurge`** joins the more-shapes family (eight shapes now, equal chance):
  a revision of a page waits at the receiver for the page, and the page's purge arrives at a build that
  cannot read it; the bound passes. Two things learned building it: a pull delivers a change with all of
  its stream before it, so the waiting change must be in another stream than the page (the origin is
  restored between the two, a new incarnation); and a message waits on nothing, since what it draws on or
  cites is not among its dependencies (round nine's shape, and a first try this round that cited a
  generation, both delivered the message with nothing missing).
- **The trace** renders a race's two outcomes as outcomes; it threw on a refused write in a race.

**Survey again.** No history made the model throw.

| Histories | Clean (round nine) | Clean now |
|-----------|-------------------:|----------:|
| Round nine's 150 with every shape (seeds 1 to 150, `Steps=40,ConvergeEvery=20`, the generator before this round's changes, so the same draws) | 66 | **93** |
| The 150 of the earlier rounds (the same, `Shapes=0,MoreShapes=0`) | | **148** (122 and 143 differ, both at `Removals`) |

What differs in the 57, grouped by the first difference, with the reduced history and both sides' trace
for each group reduced (`q10<seed>\reduced-test.cs`, `t10<seed>\trace-1.txt` in the run's scratch
directory):

| No. | Seeds | Reduced history (seed) | Product | Model |
|-----|-------|------------------------|---------|-------|
| 134 | 2, 18, 25, 38, 40, 52, 68, 83, 102, 110, 136 | a generation at A, its set at B; both sites add a revision; 91 days; chunk collection at both; A expunges its new revision (the old one is current again); A pulls the set alone (2) | buffers the set `AwaitingGeneration` at A; no alert | buffers it the same; raises `NoChunksWithRecordedHash` at A naming the revision, though A derived the generation with the recorded hash and has not asked B for the chunks |
| 136 | 3, 17, 24, 47, 63, 66, 67, 69, 76, 79, 94, 118, 128, 146, 148 | a page at B; A on a build that cannot read `Page.Purge`; B expunges the page; settle (66) | stores the page and its revision as stubs, buffers the purge; `BufferedUnknown` names the purge only | the same; `BufferedUnknown` names the two stubs and the purge |
| 137 | 29, 35, 42, 73, 87, 101, 127, 145; and 126 (below) | backup of A; A restored rejoining, stopped, replacing; backup of B; B restored the same; convergence (29) | A#2 and B#2 both in maintenance at `Replaying`; every pull between them unreachable | the same |
| 140 | 126 (also 27, 33, 37 differ at `LastHlc` or `Changes`; not reduced) | a generation at A; B pulls; B publishes a set carrying the hash of another text (126) | refuses it `Invalid` | commits it and stores its vectors |
| 143 | 4, 50, 81, 120, 124, 140, 147 | a generation published at A; the same generation published again at A with other text (4) | commits nothing, returns the hash of the text it was just given | commits nothing, returns the hash its row records |
| 144 | 16 | B's clock 61 s ahead; a page, a conversation and a message drawing on the page at B; B expunges the page; A pulls through the message; 31 days; a write at A (16) | the message waits at A in the buffer for skew; no alert | the same; raises `RedactionWithoutExpunge` for it, origin B |
| 145 | 61, 134 | B restored isolated, stopped, beside, degraded; settle; B#2 pulls; settle; A deregisters B; settle (61) | the old B, retired, refused as deregistered: `SelfFenced` only | `SelfFenced` and `DeregisteredByPeer` |
| 146 | 122, 143 (earlier histories) | two restores of A, a stale write at B's old instance, expunges and retention (122, 31 steps) | at A#3 records the removal of the page's revision row under the page's purge | does not |

Not reduced: `RunningTime` (70, 73, 145), `AuditEvents` (1, 31), a refusal in a replication step (119,
129, 149), `Removals` (107, 121), `ReadOnly` (134), `DueForLocalEmbedding` (111).

**The invariant.** Seed 63, the retired shape, is now excused in both implementations (its first
difference is 136's). Seed 60 runs clean. Seed 126, the product alone left replaying, was reduced on the
invariant alone: two restores at once, B degraded beside after a build that cannot read sets, then A
rejoining beside from an older backup; both A#2 and B#2 are left at `Replaying` in **both**
implementations, each unreachable to the other, which is 137's shape. It showed in the product alone
because the comparison with the model stopped at the history's first difference (step 40, 140). So
what the invariant still finds is one shape, both sides: **two rejoining restores at once wait on each
other.** F63 skips such a restore only when one of the two is isolated; the backup document's known
limit (completing a restore whose peer answers only later) covers this case too. Whether to widen F63,
or to let an instance replaying answer its peer's replay, is for the lead.

In the trace of 126's reduced history, a further difference (142, not yet reduced on its own): at the
convergence the model's settle runs exchanges between the two old instances of A and B (B fenced in
it, A learning B's new incarnation), the product's settle runs none.

**Counters not reached before.**

| Counter | Reached now | How |
|---------|-------------|-----|
| `Exchange NotRegistered`, `PeerNotRegistered` | yes | `History.Unregistered`: in a trial of 6 histories (`MoreShapes=100,Unregistered=100`) every history met both |
| `WaitingForUnknownPurge` | yes | `RevisionWaitingOnAnUnknownPurge`: in a trial of 16 histories of the family, 11 raised it, in both implementations |
| `LogicalCounterExhausted` | no | the counter of an HLC runs out only when more stamps than its range share one physical millisecond, or a received change carries the largest counter; the clock steps cannot hold time still for that many writes, and no forgery sets a change's HLC. A forgery that does (`Forgery.MaximalCounter`) is the smallest addition. |

With the default weights and this round's generator (seeds 1 to 80, `Steps=40,ConvergeEvery=20`; these
draws differ from round nine's): 39 of 80 clean; `Exchange NotRegistered` and `PeerNotRegistered` in 11
histories, `WaitingForUnknownPurge` in 9, `LogicalCounterExhausted` in none; none of the three in a
clean history (the unregistered ones meet 138 first in 5 of 11), so none can go into the fixed seeds
until 138 and 141 are settled.

The new field and shape meet three more differences:

| No. | Shape | Product | Model |
|-----|-------|---------|-------|
| 138 | unregistered world: a generation at A; A pulls from B, which completes (2) | A knows only its own incarnation | A also knows B's incarnation #3 |
| 139 | unregistered world: A prunes (no registered peer holds it back); A restored; convergence (1) | B meets pruned history in the convergence's first settle and is seeded from A#2 | B meets it only in a later round, after the convergence's one look for pruned history, so it is left unseeded and the sites differ (comparison 3 of the model) |
| 141 | `RevisionWaitingOnAnUnknownPurge` | `WaitingForUnknownPurge` with origin A, subjects the page and the revision the change misses | origin none, subject the page only (the entity the purge names) |

139 is partly the oracle's: the convergence looks for a site stopped at pruned history once; looking
again in its last rounds would seed the model's B too. Not changed, since the two sides also differ in
when B meets it.

**Seeded faults.** The nineteen run again (`pwsh tools/fuzz/run-seeded-faults.ps1`, on this round's
merged code): the baseline found nothing (23 histories, 336 s, sharing the machine with the survey), and
every fault was found, by the same seed and the same comparison as in round eight (table below). R and
D2 are still found only by the product's own check.

## Round nine

Decision 54: 121 the product's, 122 and 123 the model's; the original X2 withdrawn from the fault list
(`faults.txt` says why, and its patch is removed), so nineteen faults stand, and all run. The fixed seeds were
not chosen again: the core and extended sets are unchanged, and their histories with them.

**124 to 133, reduced and traced** (reduced tests `q9<seed>\reduced-test.cs`, traces of both sides at
every step `t9<seed>\trace-1.txt`). None collapses into another or into 122 or 123: each has its own
reduced history, though 123 and 129 both concern chunk collection.

| No. | Reduced history (seed) | Product | Model | Rule | Wrong |
|-----|------------------------|---------|-------|------|-------|
| 124 | a page whose second revision A expunges (its stub row stays); A restored after B pruned, so seeded again by the convergence point; B expunges the project (36) | the seeded A#3 records no removal of the stub row | records the stub row's removal under the page's purge | decision 51 (92): a stub row is a replicated row and its purge's removal is recorded; what a seed carries of stub rows decides it | to check (the seed) |
| 125 | one generation published at both sites with differing text; 91 days; settle; A prunes (40) | `GenerationOutputDiffers` stands | the alert ends with the pruned change rows | decision 52 (64): the alert stands while the generation is lexically active; pruning changes nothing of that | model |
| 126 | A on a build that cannot read revisions; a page and a revision at B; A pulls (16) | the buffered revision lists no missing dependency | lists its parent revision | the contract's `BufferEntry`: what an unknown change's missing dependencies are, when it is not judged | to rule |
| 127 | a conversation expunged at A while B#2 pulls; a message at B; a forged `SecondWrite` of it (5) | the delivered stub's type `Message.Update` | `Message.Create` | the contract: `SecondWrite` writes "by an operation that is not a creation" | model |
| 128 | B on a build that cannot read revisions; backup A; a page at A; A restored beside, completed; 91 days; settle; A prunes (44) | prunes rows 1 to 8 of A's retired stream | prunes none | K-1 (a retired stream's rows kept until the peer's cursor reaches the fence) | to check |
| 129 | a generation and its set at A; settle; a newer revision at A; 91 days; chunk collection at A (46) | collects the generation | collects nothing | G-6: a generation that stopped being active is collected after the minimum age, from when it stopped | model, to check |
| 130 | B three hours ahead; a page at A; settle; B deletes it; settle; 91 days; settle; retention at A (21) | issues no purge | purges the page | X-3, K-2: the age is measured from the latest of the delete's times, three hours ahead | to check |
| 131 | backup A; restore it stopped and replay a page out of order; link B-A down; restore A again from the same backup; convergence (63) | A#3's high-water mark holds three streams | holds none | decision 50 (66): a pending mark shows nothing, a captured one shows the mark | to check (whether the convergence captured it) |
| 132 | backups of B and A; A deregisters B; B restored beside, rejoining; A restored rejoining, stopped, degraded; convergence (4) | the convergence completes B#2 and exchanges with it | does not | K-4, I-6: a restore whose peer has deregistered it | to check |
| 133 | a page in a project at A; link down; a generation and its set at A; B deletes the project; link up; settle; later B seeded (107) | B#3 holds the generation's chunks and the set's vectors | holds neither | decisions 52 (101) and 53 (114): an applied publication stores its chunks; a seed carries chunks and vectors of current sources only | to check |

**Shapes added: the more-shapes family** (`Generator.DrawMoreShape`, weight 4, seven shapes with equal
chance). The fixed seeds draw none (`FixedSeedRuns.Weights` sets `MoreShapes = 0`), so their histories
stay as chosen; surveys and long runs draw them.

| Shape | Built from | Reaches (in a trial of the family alone, 8 histories) |
|-------|-----------|------------------------------------------------------|
| `SetBeforeItsGenerationAtARestore` | C-035: a restored site replays its peer's set before its own generation | D-4 step 9, then 6 (`AwaitingGeneration` entered and left) |
| `SetOfTheWinningTextAtARestore` | C-035: the generation at both sites with differing text; the origin, restored, meets the other's row first | D-4 step 9, then 6 |
| `SetForChunksNoSiteCanSupply` | C-106: a set for a generation whose chunks no site can supply, then a newer generation | D-4 step 9; `NoChunksWithRecordedHash` |
| the same, kept waiting | C-106, with the minimum age passed and both sites pruning while the set waits | `RowKeptForEmbeddingSet` |
| `ChangeWaitingOnAnUnknownPurge` | a message drawing on a page, pulled before the page, its purge at a build that cannot read it | `BufferedUnknown`; not `WaitingForUnknownPurge` (below) |
| `RedactionArrivingBeforeItsExpunge` | a message redacted by its page's expunge reaching the other site before the expunge, and the bound passing | `RedactionWithoutExpunge` |
| `ExpungeStoppedByAFence` | the self-fencing race (SelfFencingTests): an expunge of a project at a stale instance raced against the exchange that fences it, then the expunge issued again | `X-7 expunge stopped part-way kept its purges` |

**The alert of a change waiting on an unknown purge.** Round eight's shape sent the purge alone, with
no change waiting on it, so neither side could raise it: the shape was wrong. The new shape has a
message wait on the page its unknown purge names. Neither side raises `WaitingForUnknownPurge` then
either; the model reports the waiting changes in the `Changes` of the purge's `BufferedUnknown` alert,
the product reports the purge alone there (finding 136 below). Which alert the contract wants for
this case is for the lead: the contract's text for `RedactionWithoutExpunge` sends such a message to
the purge's `BufferedUnknown` alert, which is what the model does.

**New differences the more-shapes family meets** (trial histories, weights `MoreShapes=100`, others 0):

| No. | Shape | Product | Model |
|-----|-------|---------|-------|
| 134 | `NoChunksWithRecordedHash` after both sites derive another text (C-106) | no alert at the site that is not the origin | the alert |
| 135 | `RedactionWithoutExpunge` | names the message's origin | names none (as 122) |
| 136 | `BufferedUnknown` with changes waiting on the unknown purge | names the purge only | names the purge and the changes waiting on it |

**Survey with every shape** (seeds 1 to 150, the default weights with `Steps=40,ConvergeEvery=20`, so
both shape families drawn; these histories differ from round eight's, since the new family changes
every draw): **66 clean.** Besides 122 to 136, the new shapes meet a restore left replaying in both
implementations (the invariant, seeds 29, 35, 42, 73, 87, 101, 127, 145; in the product alone at 60
and 126), not yet reduced. What the new shapes reach, in all histories and in the clean ones:

| Counter | Histories | Clean |
|---------|----------:|------:|
| D-4 step 9 buffered (`AwaitingGeneration`) | 35 | 12 |
| `AwaitingGeneration` entered and left | 14 | 2 |
| D-4 step 7 discarded | 11 | 3 |
| D-4 step 8 discarded | 12 | 2 |
| X-7 expunge stopped part-way kept its purges | 7 | 6 |
| Alert StubWithoutPurge | 18 | 2 |
| Alert NoChunksWithRecordedHash | 12 | 0 (meets 134) |
| Alert RedactionWithoutExpunge | 13 | 0 (meets 135) |
| Alert RowKeptForEmbeddingSet | 5 | 0 |
| Alert WaitingForUnknownPurge | 0 | 0 (see above) |

So every gate counter but `WaitingForUnknownPurge` is now reached by the search, and step 9, steps 7
and 8 and the partial expunge in clean histories, which the next choice of the fixed seeds can take.

**Not reached this round:** `Exchange NotRegistered` and `PeerNotRegistered`: every history starts
from a world whose sites register each other (`WorldSpec.TwoSites`); the frozen case C-008 builds it
with `RegisterPeers = false`, which a history cannot ask for today. The smallest addition: a field of
the history choosing that world, drawn now and then. `LogicalCounterExhausted`: no shape yet.

## Round eight

`feature/p0-17-model-fixes-7` merged (all eight shapes of round seven fixed on both sides; decision
53). Changes to the instrument:

- **Embedding removals** are compared by kind, cause and count: each implementation names an embedding
  row from its chunk and space, so the row prints as `Embedding:?` in both (decision 53).
- **Purges paired by what they concern** (112) now also for an expunge raced against a write and for a
  retention run (whose purges and their audit events follow identifiers each world mints), and a
  retention run's `PurgesIssued` is compared as a set.
- **The shapes family of macros** (`Generator.DrawShape`, weight 6 of 114, each of its eleven shapes
  drawn with equal chance; `Shapes=0` in `ALEXANDRIA_FUZZ_WEIGHTS` draws exactly the histories of round
  seven):

  | Shape | What it builds | For |
  |-------|----------------|-----|
  | `GenerationsUnderTwoConfigurations` | one source's generations under two chunking configurations, the active one changed between them, and back | P-8, G-2; the original fault G2 |
  | `CitedSourcePurged` | a message citing a source whose page is then expunged, or deleted and purged by retention after the minimum age, or expunged at the other site while the link is down | X-5; the original fault X2 |
  | `SetForASourceNotEmbeddableAtTheReceiver` | a set published while the link is down, and at the receiver meanwhile a newer revision, a delete of the page, a delete of its project, or its project restricted | D-4 step 4 (not current, not live, orphaned, forbidden) |
  | `SetBelowAHigherGenerationEmbedded` | a set of a lower generation arriving where a higher one is fully embedded | D-4 step 5 |
  | `SetOfAnotherText` | the site that is not the origin publishing the generation with another text and embedding it, apart from the origin | D-4 step 7 |
  | `SetWithoutItsChunks` | a set for a generation that is not the lexically active one at a receiver that collected its chunks after the minimum age | D-4 step 8 |
  | `SetBeforeItsGeneration` | a set pulled before its generation; the wait ends when the generation arrives or the page is expunged | D-4 step 9 |
  | `ExpungeStoppedPartWay` | an expunge of a project raced against a write in it, then issued again | X-7 |
  | `RefusedExchanges` | a peer deregistered, pulls both ways, registered again | K-4; refused exchanges, `DeregisteredByPeer` |
  | `PurgeUnknownToTheReceiver` | a page purge at a site whose peer runs a build that cannot read it | D-9; `WaitingForUnknownPurge` |
  | `StubWithoutItsPurge` | a revision expunged after its page reached the peer, its stub pulled before its purge, and the bound passed | D-10; `StubWithoutPurge` |

- **The original faults G2 and X2** restored beside G3 (the lower chunker version ranks higher, the
  round-seven G2) and X3. The original X2 is kept out of the run, with its reason in `faults.txt`: it
  changes the form a message takes when it arrives after its cited source's page was purged, but such a
  message has that page in its purge scope and is stored as a stub, and a local write citing a purged
  page is refused as purged, so no history reaches the line it changes. Nineteen faults run.

**Survey without the shapes** (seeds 1 to 150, nothing excused; the same histories as round seven):
**149 clean.** One shape differs, finding 121, reduced (`q68`) and traced (`v868`): A backed up; 91
days; settle; B prunes; A restored rejoining (refused by the pruned-history check); a forged copy of
the project's creation delivered to A#2. Both deliver nothing to A#2 (118 is fixed), but the product
records the exchange `Completed`, the model `Unreachable`. Rule: decision 52 (105): an instance with no
incarnation takes part in no exchange, a pull into it is unreachable. Wrong: product, to check.

**Survey with the shapes** (seeds 1 to 150): **108 clean.** The shapes reach what no history reached
before and meet twelve shapes of difference, none of them in a fixed seed (they are findings for the
next round, not excused; seeds in brackets):

| No. | Shape | Seeds |
|-----|-------|-------|
| 122 | the `StubWithoutPurge` alert: the product names the stub's origin site, the model none. Reduced (seed 32): project, page and a second revision at A; expunge the revision at A; B pulls only the revision's change (a stub); 31 days. Decision 52 (82) named the origin for the lost-history alert; nothing says it for this one: to rule | 32, 34, 60, 62, 69, 72, 75, 100, 109, 112, 114, 129, 132, 141 |
| 123 | removals of derived rows (`Cause=DerivedRows`, chunks and embeddings collected) recorded by the product, not by the model. Reduced (seed 24): a page at B with generations of extractor 1 and 2; settle; 91 days; the chunk collection at A, which collects the lower generation's chunks: the product records two chunk removals, the model none. K-3, `RowRemoval`: model, to check | 24, 42, 51, 59, 65, 68, 78, 83, 102, 143 |
| 124 | a page revision's removal under the page's purge recorded by the model only | 36, 81 |
| 125 | `GenerationOutputDiffers` raised by one side only | 40, 54, 89, 125 |
| 126 | a change buffered as of an unknown type: the model lists its missing dependencies, the product none | 16, 58 |
| 127 | a forged stub's change type: the product `Update`, the model `Create` | 5, 9 |
| 128 | `ChangesPruned` differs | 44, 56 |
| 129 | `GenerationsCollected` differs | 46 |
| 130 | a retention run's `PurgesIssued`: the model purges a page the product does not | 21 |
| 131 | a restored instance's high-water mark | 63 |
| 132 | the convergence point's actions (a restore completed by one side only) | 4, 88 |
| 133 | `Derived.Embeddings` | 107 |

122 and 123 are reduced and traced (`q832`/`v832`, `q824`/`v824`); the others are listed by their first
difference only.

## After the fixes of round six: what still differs

`feature/p0-17-model-fixes-6` merged (both sides' fixes for 101 to 111, and the later rulings on 110,
T-8 and 104). Every named excuse and by-name skip of round six was lifted (`KnownDisagreements.All`
is empty; the guards F104 and F105 are gone; the convergence point still completes only instances
that adopted an incarnation, since one refused by the pruned-history check can only be seeded).
Survey of seeds 1 to 150: **132 clean**. Eight shapes differ, each reduced (`q<seed>\reduced-test.cs`)
and traced on both sides at every step (`v6<seed>\trace-1.txt`):

| No. | Reduced history | Product | Model | Rule | Wrong |
|-----|-----------------|---------|-------|------|-------|
| 115 | A suspended an hour; space at A (its own stamp, at its wall clock); convergence (A's wall clock set back an hour; A receives B's change `…200000.1@B`, which raises only the logical counter over A's `…200000.0@A`; A names itself); backup A; restore it rejoining, stopped, replacing (seed 72; also 11, 22, 44, 53, 94, 127, 134, 150, in both directions) | A#2's HLC-ahead alert names B, the origin of the highest loaded HLC | names A | T-8 as said exactly: a load names its origin only if its HLC was ahead of the site's wall clock when taken; an event that raises only the logical counter changes nothing. The highest loaded HLC raised only the counter when A took it | to rule (which "when taken" a load reads) |
| 116 | project, page at A, settle; B deletes the page; chunking configuration; B pulls; generation of the revision at B (seed 46; also 25, 86) | the generation at B is full-text indexed | not indexed | P-8, G-6: what is indexed is the lexically active generation of a current and live source | product, to check |
| 117 | seed 12's history (page, two generations at B, an embedding set at B for the lower one applied at A, A's own set for the higher, expunge of the project at A) | records the removal of two embedding rows (B's set) under the page's purge | records none, though it applied the set (both dispositions `Applied`) | X-5, K-3, decisions 51 and 52 (79, 92, 101) | model |
| 118 | project; backup A; 91 days; settle; B prunes; restore A rejoining (refused); a forged copy of the project's creation delivered to A#2 (seed 68) | nothing delivered | judged and rejected as a fault | decision 51 (86, 105): such an instance takes part in no exchange | model (105's forged deliveries) |
| 119 | space, profile, role, page, generation at A; `PublishEmbeddings(A)` of another text (seed 74) | refused, invalid | committed | decision 52 (104): a publication that writes no vector is refused, D-4's discard included | model |
| 120 | space and roles at both; page and generation (extractor 2) at B; settle; 91 days; project at A, settle; page at B in it; A pulls in order; the embedding reconciler at A (seed 77) | queues B's revision for local embedding | queues nothing | ruling 110: a site waits for an origin's vectors only while the origin's row says it serves the space (B does), and then only for the grace period | to check (the timeout after 91 days) |
| 113 | converge; B on rules 2, minimum 2; seed exported at A; B seeded from it, stopped; completed; settle (both exchanges refused for the rule version) (seed 47) | B#2's view of A shows the acknowledgement `B/#3 => 3` from the seed | none | K-1: a restored site counts no acknowledgement its loaded rows record; nothing says what a seeded site's peer view shows | to rule (it is not one of 101 to 111: found in round six once those were excused) |
| 114 | as in round six (seed 119) | B#3 holds A's revision semantically active | nothing | what a seeded site holds of derived data | to rule |

Eight is more than about five, so, as instructed, the fuzzer stopped here: the named excuses were not
put back. The fixed seeds were checked against the merge: seed 94 now meets 115 and was replaced by
seed 70; the others run clean without any excuse.

## Named excuses of round six (lifted after the merge)

Round six's rulings (decision 52, `p17_rulings6.md`) and how each stands in the fuzzer. Each excuse
maps only lines of the shape it was reduced to (`KnownDisagreements.cs`), and comes out when its fix
lands; the guards are in `WorldRun.Guard` and counted.

| Finding | Ruling | Wrong | In the fuzzer |
|---------|--------|-------|---------------|
| 101 | decision 51 (81): an applied publication stores its chunks whatever the generation's rank and the state of its source | model | `F101-chunks-of-an-applied-publication`: a held generation differing only in its chunks, and embedding removals under a page's purge |
| 102 | new (I-9): an instance with no incarnation refuses every write as not adopted, before any other refusal | model | `F102-refused-as-not-adopted`: `NotAdopted` against `ReadOnly`/`Maintenance` |
| 103 | decision 51 (96): one pruned-history alert for a peer, naming it | model | `F103-second-pruned-history-alert`: a second alert with no origin |
| 104 | new (the contract, G-5): a local publication that writes no vector is refused as invalid, whatever the reason | both | guard F104: such publications are not drawn into histories |
| 105 | decision 51 (86): an instance refused by the pruned-history check takes part in no exchange and has adopted no incarnation | model | guard F105: no pull, completion or forged delivery involving such an instance; the convergence point completes only instances that adopted one |
| 106 | K-2 (decision 50): the counter is stored with every committed transaction, serving a pull included | model | `F106-running-time-stored-with-site-local-commits`: running time and log rows' running-time readings (the widest excuse) |
| 107 | T-7, I-7, decision 51 (89): a seeded site reports a lag for each stream its seed's cursors cover | model | `F107-lag-of-a-seeded-site`: a lag entry the product alone reports |
| 108 | new (T-8): after a load the alert names the origin of the highest loaded HLC until a later physical time | product | `F108-hlc-ahead-origin-after-a-load`: that alert differing only by origin |
| 109 | P-9 (decision 47): no below-minimum alert without a report held | model | `F109-below-minimum-without-a-report`: that alert in the model alone |
| 110 | to trace before a ruling | open | `F110-reconciler-queues-for-local-embedding`: a source queued by the product alone |
| 111 | decision 51 (95): the skew alert names only deferred changes | model | `F111-skew-alert-changes`: that alert differing only by its changes |
| 112 | the fuzzer's own | fuzzer | mended: purges of an expunge paired by entity, X-4 checked in each world |
| 113 | not yet ruled: at a seeded instance stopped before its replay, with no exchange as itself, the product's peer view shows the acknowledgements its loaded rows record, the model's none (K-1: a restored site counts none) | to rule | `F113-acknowledgements-shown-from-loaded-rows` (found once the others were excused; seed 47) |
| 114 | not yet ruled. Reduced (seed 119): space, profile, role at A; backup B; restore it isolated, stopped, beside; page at A; settle; a generation at A and the same with other chunks at B; embeddings at A; two backups of A; 91 days; both prune; 5 minutes; convergence (which seeds B again). At B#3 the product holds A's revision semantically active in the space, the model nothing (`Derived.SemanticallyActive`): what a seeded site holds of derived data (G-7, R-7) | to rule | not excused; seed 119 is the only survey history of 150 that still differs with the excuses above, and is not a fixed seed |

With these, 149 of the 150 survey histories run clean.

## Round five: what still differs

Changes to the instrument: the convergence point registers (or enables) the peer at every running
instance that is not fenced as retired, not only at the newest; exclusion E10 (decision 50, finding
67): at an instance that has adopted no incarnation (loaded and not adopted, or refused by the
pruned-history check) `Report.Lag`, `Report.OldestHeldBackByPeer` and `PeerView.IsCurrent` are not
compared; exclusion F73 (with F63): a rejoining restore is skipped while the other site's newest
instance has adopted no incarnation or was refused by the pruned-history check (counter `Excluded
F73: ...`). `ALEXANDRIA_FUZZ_TRACE_TYPE` adds raw site ids, clocks, a policy row's registers and the
log rows of a change type with their payloads to the trace.

Survey of seeds 1 to 150, no excuse: **89 clean**. Still differing, each reduced (rows 81 on are
new numbers; "wrong" is the fuzzer's view):

| No. | Reduced history | Product | Model | Rule | Wrong |
|-----|-----------------|---------|-------|------|-------|
| 70 | as round four (seed 54) | A's policy creation applied at B | superseded | see below | to rule |
| 72 | as round four (seed 109) | B#2 running time 0 | 25 hours | decision 50, K-2 | model (see below) |
| 55 | A deregisters B; 91 days; A prunes; convergence (seed 40) | B refused by the pruned-history check, seeded | B's exchanges complete with nothing; its cursor stays at A/#1 7 while A holds only row 9; no alert | I-7, K-1 | model |
| 81 | space, profile, roles at A and B; page at B; generation (extractor 1) at B, (extractor 2) at A; embeddings at B for the first; settle (seed 41; 9 seeds) | A applies B's set | discards it at D-4 step 8 | D-4 step 8 (A must not hold the chunks); E8 hides which side holds them | to check |
| 82 | project; forged lost history of it at A; 25 hours (seed 118; 8 seeds) | `LostHistory` origin A | origin null | the contract names no origin for this alert | to rule |
| 83 | B 5 minutes ahead; page at B; converge; A suspended 3 days; revision at A; converge (seed 130; also 134) | `HlcAheadOfWallClock` origin A | origin B | T-8 | to check |
| 84 | principal at B; `ExpungeConversationsOf(A, it)` before A holds it (seed 36) | refused, invalid | committed, nothing purged | P-6 | to rule |
| 85 | space, profile, role at B; page and generation at B; embeddings at B twice for one generation and space (seed 21; likely 25, 74, 86, 92) | the second refused | committed | G-4, decision 50 (68) | to rule |
| 86 | backup A; 91 days; settle; B prunes; restore A rejoining, stopped (refused) (seed 65; 11, 68, 83, 89) | clocks never corroborated, no current incarnation, cursor A/#1 7 | corroborated at 00:00, current #1, no cursor | decision 50 (67) covers only the peer figures | to rule (extend E10?) |
| 87 | backup A; restore rejoining, stopped, replacing; link B-A down; backup A; restore it so; convergence (seed 7; 100, 104, 143) | mark of A#2's stream: 2 | 0 | I-7 | to check |
| 88 | link down; backup B; restore rejoining, stopped, beside, with the acknowledgement; complete (seed 8; also 90) | opens degraded | stays replaying | decision 50 (73) | model |
| 89 | settle; link down; 1 hour; seed exported at A; B seeded from it (seed 71; also 63, 82, 119, 47) | lag 1 hour | 0 | T-7 | to rule |
| 90 | four restores of A; B deregisters A; race of a pull and an expunge (seed 98; also 81) | no alert | `DeregisteredByPeer` at A#5 | K-4 | to check |
| 91 | backups of B and A; A restored rejoining; converge; B restored isolated, replacing (seed 5) | B#2 knows A only as #1 | knows A#2 current, #1 retired at 7 | decision 50 (65), I-9 | product, to check |
| 92 | page, attachment and second revision at B; expunges; delete; race; retention; delete a conversation (seed 128; also 12) | a removal of the page's first revision under the page's purge | none | K-3, `RowRemoval` | to check |
| 93 | space, profile, role at A; forged copy at other coordinates of the role's site update (seed 123) | replayed | superseded | D-7 | to rule |
| 94 | backup A; space, profile, role; settle; restore A rejoining, replacing; settle (seed 132) | A#2's site update superseded at B | applied | D-7 | to check |
| 95 | A suspended 3 days; project; backup B; expunge at A; restore B rejoining, beside, +1 day (seed 133) | the skew alert names two changes | three | T-6 | to check |
| 96 | backup A; 91 days; settle; B prunes; restore A isolated, stopped, beside; convergence (seed 85) | `PrunedHistory` alert at A#2 | none | decision 50 (69): "the alert says why" | model |
| 97 | backup A; restore rejoining, stopped; clock set a day ahead (seed 49) | no alert | `ClockJumped` | T-5, T-6 | to rule |
| 98 | project, settle; page; restores of the project at both; A suspended an hour; page; settle; expunge its revision; convergence (seed 72) | the stub at B applied | `NoOpPurged` | X-2, D-7 | to check |
| 99 | three restores, two a day ahead; convergence (seed 139) | the convergence brings and delivers B's writes | does not | to trace | to trace |
| 100 | (seed 122, not reduced: the invariant needs both worlds) | opens | a restore left replaying | I-6 | model |

**Finding 70, traced** (`ALEXANDRIA_FUZZ_TRACE_TYPE=ProjectModelPolicy`). A's site id is
`00000000-0000-0000-0000-000000000001`, B's `ffffffff-0000-0000-0000-000000000001`; the two
creations are `1767225600000.3@A/#1` and `1767225600000.3@B/#3`. Ordered as RFC 9562 byte strings,
A's is the lower, and both implementations order them so: when B's creation reaches A, both move A's
registers to B's HLC. At B, before and after A's creation arrives, in both implementations alike:
`IsRestricted = false @ .3@B`, `DefaultProfile = null @ .3@B`; A's creation changes no register. The
payloads: A's `{"IsRestricted":false,"DefaultProfileId":null}` in the product,
`{"Project":…,"IsRestricted":false}` in the model; B's (no field given)
`{"IsRestricted":false,"DefaultProfileId":null}` in the product, `{"Project":…}` in the model. The
product records A's creation applied although no register changed; the model records it superseded.
What A's creation can alter at B is the row's coordinates: by N-3 the creation from the lowest site id
wins them, and that is A's. `ProjectModelPolicyView` carries no origin, so the fuzzer cannot see it;
the smallest addition is that field. The ruling's premise that `…3@A` is the higher HLC does not
hold for these identifiers.

**Finding 72, traced.** B reboots one hour ahead with the operating system not synchronised: both
mark it read-only (`ClockUncorroborated`); 25 hours pass; the audit write at B (step 12) is refused by
both, alike; the backup and the isolated restore follow. No write commits at B after the reboot on
either side, and the two worlds agree at every step until the restore, so there is no refusal against
commit in this history. B's last commit was the world's build at running time 0; by decision 50's
K-2 sentence its backup holds 0, as the product shows. The model's restored instance shows the
running value, 25 hours.

**Finding 55, reproduced.** A deregisters B (row A/#1 8); 91 days; A prunes rows 1 to 8 (B, being
deregistered, holds nothing back); at the convergence point A registers B again (row 9) and the sites
settle. B's cursor of A/#1 is 7 and the lowest row A holds is 9. The product refuses B by the
pruned-history check, raises `PrunedHistory` and the convergence point seeds B. In the model every
exchange completes with nothing delivered; B's cursor stays at 7 while A's reported head is 9; A
counts B's acknowledgement as 7; no alert.

## Round four: what still differs

Seeds 1 to 150 with the review macros (`Steps=40,ConvergeEvery=20`), no excuse. 62 clean. Each
shape is reduced (the reduced histories are in `Steps.cs` terms); "wrong" is the fuzzer's view.

| No. | Reduced history | Product | Model | Rule sentence | Wrong |
|-----|-----------------|---------|-------|---------------|-------|
| 64 | page r at A, settle; generation (extractor 1) at A, the same generation with other chunks at B, generation (extractor 2) at A; settle (seeds 17, 51; 66 survey seeds) | no alert at A | `GenerationOutputDiffers` for r | G-3 "an alert names the source", which says nothing of when it ends; the product ends it once the contested generation is no longer lexically active | to rule |
| 65 | backup B; restore it rejoining beside; converge; restore the same backup isolated (seed 37; also 11, 89) | the isolated restore reaches the peer: adopts above B#2 (HLC .4), knows B#2 retired, takes the fence of B's old stream from the peer's head (7) | does not: adopts at .3, knows no B#2, fence from the loaded rows (5) | `RestoreBackup`: "adopts a fresh incarnation ... merging the peer's HLCs first if it is reachable (I-6)"; I-7 "The fence of that incarnation is the highest sequence known (the loaded rows' own, the peer's head and its fence)" | model. The survey's retired entries with fence 0, cursors at 0 for retired incarnations and the adoption audit events held at the peer (seeds 4, 5, 10, 33, 39, 40, 61, 83, 94) reduce to this |
| 66 | link B-A down; backup A; restore it rejoining, stopped (seed 7; also 8, 15, 81, 90, 103, 104, 122) | high-water mark `{}` | `{A/#1: 7}` | I-6 "a restore whose mark was pending because its peer was out of reach"; I-7 the mark is "what the loaded rows hold and the head the peer reports"; the contract does not say what a pending mark shows | to rule |
| 67 | settle; principal at B; backup A; 91 days; settle; B prunes; restore A rejoining, stopped (seed 65; also 10, 33, 40, 63, 68, 71, 82) | `Lag[A/#1] = 0` and `OldestHeldBackByPeer[B] = 91 days` at A#2 | neither | ruling 50 (only rows the peer's report has not reached) against K-1 "a restored site counts no acknowledgement its loaded rows record" | to check |
| 68 | project, settle; chunking configuration and embedding space at A; page at B, settle; generation at B; `PublishEmbeddings(B)` into the space, which B does not serve (seed 21; also 36, 74, 86, 92, 108, 119) | refused, invalid | committed | `PublishEmbeddings` "as this site's embedding job would", which runs only for a space the site serves; nothing says a publication into another is invalid | to rule |
| 69 | write at A; backup B; restore it isolated beside; 91 days; settle; A prunes; convergence (seed 4; also 10, 33, 40) | `replication enable` refused by the pruned-history check leaves B#2 at `OpenIsolated` | leaves it at `PrunedHistory` (the convergence then completes and pulls, where the product enables again) | `EnableReplication` runs "the pruned-history check, then the replay"; nothing says where a refusal leaves an isolated instance | to rule |
| 70 | `SetProjectPolicy(A, restricted false)`, `SetProjectPolicy(B)` with no field, settle (seed 54; also 123, 132): finding 57, unchanged | A's creation of the policy row, delivered to B, applied | superseded | D-7 "A change that alters anything at the receiver is recorded as applied"; detail below | model, to rule on the empty creation |
| 71 | settle; A on rules 2, minimum 2; A deregisters B (seeds 3, 95) | `ProjectionsMayDiffer` false | true (the model counts the deregistered peer's reported rules) | ruling 49, K-4 terms: "A peer is a registered site that has not been deregistered" | model |
| 72 | B reboots; 25 hours; an audit event at B; backup B; restore it isolated beside, stopped (seed 109; also 80) | running time at B#2: 0 | 25 hours, the backup's | K-2: "a backup never holds a reading that its restored site has yet to reach" | product |
| 73 | B backed up early; 91 days; settle; A prunes; restore B rejoining (refused, pruned history); backup A; restore it rejoining, stopped; convergence (seed 63, invariants) | A#2 left replaying: its replay waits on B, which waits for a seed | opens | finding 63's kind: two restores at once, one waiting on the other; the exclusion covers only an isolated and a rejoining restore | to rule whether 63's exclusion covers it |
| 74 | page r21, revision r23, expunge r21, settle (seed 125; also 73) | r23 buffered for its dependency, then released with `MovedClock` true | released with `MovedClock` false | T-3, `DeliveredChange.MovedClock`: a change moves the clock when it passes the skew check, which it did at its receipt (both say true there) | product |
| 75 | project, settle; page at B; 25 hours; page at A; settle; expunge the project at A (seed 12) | the purge of B's page first (.1), then A's (.2) | the other order | no rule orders the purges of one expunge; if the order is free, the oracle must compare without it | to rule |
| 76 | project, settle; forged copy of its creation at other coordinates at A; backup A; restore it rejoining; complete; 91 days; settle; A prunes (seed 102) | the forged row is kept | pruned | K-1: "A change row is pruned only when every peer has acknowledged it"; the forged coordinates are beyond anything the peer acknowledges | model, to check |
| 77 | backup B; restore it isolated; backup B (of B#2); restore it rejoining beside, stopped; complete (seed 145) | opens | opens isolated | `RestoreBackup`: with `Rejoin` it replays and opens | model |
| 78 | backup A; A on removal version Page 2; restore A rejoining, stopped, replacing (seed 100) | A#2 keeps the removal version, and knows no incarnation of B | no removal version; knows B#3 | the contract does not say which build a restored instance runs | to rule |
| 79 | space, profile, role at A; settle; role at B; page; generations at A and B with one text and at B with a second extractor; embeddings at A; attachment at B; settle; expunge the attachment at A; B pulls; expunge the page at B (seed 52; also 111) | B records the removals of two embedding rows of A's set | records none | the contract's `RowRemoval`; E8 hides which side holds a set for a generation not lexically active | to check |
| 80 | settle; backup A; restore it rejoining, stopped; A#2 reboots synchronised after an hour (seed 85; also 44, 33, 65, 68) | `LastCorroboratedWallClock` stays 00:00 | 01:00 | T-5: a time after a reboot is accepted on the operating system's flag | product, to check |

**Finding 57 (row 70) in detail.** Both creations of the policy row carry the same HLC but for the
site, 1767225600000.3@A/#1 and 1767225600000.3@B/#3. At the settle B's creation reaches A first and
is applied on both sides; then A's creation reaches B: the product applies it, the model supersedes
it, and both deliver A's audit event applied. At that step, on both sides alike: A holds cursor
`{B/#3: applied 5, received 5}`, B `{A/#1: applied 10, received 10}`; nothing was pruned, so the
lowest row held of each stream is its first (A/#1 rows 1 to 10, B/#3 rows 1 to 5); A's peer view
acknowledges `A/#1: 10`, B's `B/#3: 5`; no buffer, no alert. The only difference is the disposition
of `ch(A/#1 #9)`, `ProjectModelPolicy.Create`.

**Finding 55** did not recur in a form the survey could tell apart.

**Content projections differing after settling** (seeds 51, 81, 95) follow from earlier
differences. Seed 81's is the model's alone, at a restored instance the model holds deregistered
(row 66's mark), and the site-against-site comparison over the product alone passes. Seed 95's,
reduced on that comparison alone, is the oracle's: a stale instance running beside a rejoining
restore, which had itself deregistered its peer, never exchanges again and so never learns that it
is retired (I-8), and the convergence point re-registers peers only at the newest instances. Both
implementations do the same. The convergence point is to register the peer at every running instance
in the next round; that is not done here.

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

The current table is `Floors.cs`: 132 floors (`Floors.All`) and 16 named ceilings (`Floors.Ceilings`), each set
from what the fixed set gave, over the 13 core seeds and the 96 fixed histories, on the steps at which product and
model were compared (R1). Round fourteen's table of values over 20 core seeds, which stood here, is not current and is
removed. To print the counters with their floors over the current fixed set, run the floors test alone with its output
shown: `dotnet test tests/Alexandria.Fuzzing --filter "FullyQualifiedName~Every_counter_reaches_its_floor_over_the_fixed_seeds"
--logger "console;verbosity=detailed"` (it writes `Coverage.Describe(Floors.All)`: each counter's value, with its floor
where it has one). The lists below are of earlier rounds and say so.

Which fixed seed holds what among the 20 (round fourteen; chosen from the clean histories of seeds 1 to 150 compared to their end, `Steps=40,ConvergeEvery=20`, nothing excused: the fewest, cheapest per new counter first, over every counter, steps included). What only that seed holds of the gate's list and the restore counters:

- 148: Restore mode isolated, through, replacing
- 110: D-7 NoOpPurged; X-2 whole change with a purged scope
- 31: D-4 deferred before judgement (UnknownOperation); D-4 step 4 discarded; D-7 Discarded(step 4); D-7 Discarded(step 4) (from the buffer); Refusal ReadOnly/DeregisteredByPeer
- 20: nothing alone
- 79: Refusal NotAdopted
- 66: Alert PeerBelowMinimumRuleVersion; D-4 step 8 discarded; D-7 Discarded(step 8); Exchange RefusedRuleVersion
- 135: Alert ClockUncorroborated; Refusal ReadOnly/ClockUncorroborated
- 50: Alert PeerNotRegistered; D-4 step 2 buffered; Exchange NotRegistered
- 26: Restore Replaying refused ReadOnly/IncarnationRetired
- 56: nothing alone
- 150: Restore mode isolated, through, beside
- 136: Restore Adopted refused Invalid; Restore mode isolated, stopped before the replay, replacing
- 72: Exchange PullerStopped
- 124: Alert RedactionWithoutExpunge
- 132: D-7 Rejected(SecondWrite)
- 107: D-4 Rejected(CoordinatesReused)
- 63: D-7 Superseded (from the buffer)
- 16: D-7 Rejected(Fault) (from the buffer)
- 21: G-8 chunk set obtained (left the core in round seventeen; now held by the fixed history `g8-chunks`)
- 125: D-4 stub (left the core in round seventeen; now held by the fixed history `d4-stub`)

Round seventeen: the 18 core seeds above, less 21 and 125, and the 22 fixed histories hold every
floor. The histories that hold a floor no seed holds: `d4-stub` (D-4 stub), `g8-chunks` (G-8 chunk set
obtained) and `floors17`, which keeps seven floors above 1 at their value since 21 and 125 left (`Alert
GenerationOutputDiffers`, `D-7 Merged`, `G-7 queued for local embedding`, `Mode OpenDegraded`,
`Restore OpenDegraded`, `Restore mode rejoining, through, replacing`, `X-3 retention purged`). The
histories of T-5, D-1 and decision 69 were added for their shapes, not for a floor.


Which fixed seed holds what (round twelve; the core set of the suite, chosen from the 124 histories of
seeds 1 to 150 that run clean with every family drawn, both families of macros and the unregistered world
included (`FixedSeedRuns.Weights` is now the default weights), nothing excused and none counted apart: the
fewest, cheapest per new counter first, that reach every counter a clean history reaches). What only
that seed holds among the 21; 143 and 91 hold nothing alone and were chosen first for their breadth:

| Seed | Holds |
|------|-------|
| 143 | breadth: chosen first, for the most counters per second |
| 77 | `RowKeptForEmbeddingSet`; a set waiting for its generation (step 9) and released; a chunk set obtained (G-8) |
| 148 | an isolated restore through, replacing |
| 91 | breadth (also `LogicalCounterExhausted` and `StubWithoutPurge`) |
| 95 | `D-7 Replayed`; a restore opened degraded; an isolated restore stopped, replacing |
| 89 | `D-7 Discarded(step 3)`; also `Exchange NotRegistered` and `PeerNotRegistered` |
| 31 | D-4 step 4 (also from the buffer); a set deferred as unknown before judgement; a write refused as deregistered |
| 135 | `WaitingForUnknownPurge`; a change above the fence; a no-op for a purged scope from the buffer; a buffered change made a stub |
| 33 | D-4 step 8 |
| 108 | `PrunedHistory` (alert and restore step); a write refused as not adopted; a backup over 90 days old |
| 75 | D-4 step 7; a stub embedding set |
| 13 | the clock jumped (alert and refusal) |
| 72 | a stopped puller |
| 63 | a superseded write released from the buffer |
| 12 | `PeerBelowMinimumRuleVersion`; D-4 step 2 |
| 73 | `D-7 NoOpPurged`; a whole change with a purged scope |
| 30 | a second write rejected |
| 37 | D-4 superseded |
| 47 | a merge released from the buffer |
| 32 | an isolated restore stopped, beside; also the unregistered world |
| 56 | `D-7 Discarded(step 3)` released from the buffer |

Not held by the core (round twelve): `NoChunksWithRecordedHash` (every history that raises it meets a
difference first, the largest group of the round); `Restore Adopted refused Invalid`, which round eight's
core held and no clean history of this round's generator reaches; the restore counted apart (n101's
shape).

Which fixed seed held what in round eight (the core set of the suite then, chosen from the 108 histories of
seeds 1 to 150 that run clean with the shapes in and nothing excused: the fewest, cheapest per new
counter first, that reach every counter of the gate's list a clean history reaches, every restore
mode, a seed, backups of every age and the jobs after them; the extended set, run by the faults
script besides, holds 90, which finds D2, and 265 (of seeds 151 to 300), which finds G3). What each
holds that few others do:

| Seed | Holds |
|------|-------|
| 108 | a change above the fence (`D-7 Rejected(AboveFence)`); a rejoining restore stopped and completed, replacing |
| 130 | a change waiting for its dependency (D-4 step 2) and released; a buffered change made a stub; a no-op for a purged scope from the buffer; isolated and rejoining restores run through, replacing; a backup over 90 days old |
| 139 | the clock uncorroborated (alert and refusal); a write refused at a retired instance; a rejoining restore through, beside |
| 115 | D-4 step 5; `D-7 NoOpPurged`, `Replayed`; a whole change with a purged scope |
| 37 | a write refused for a jumped clock |
| 41 | a forged fault rejected; an isolated restore stopped, replacing; a restore refused by the pruned-history check |
| 13 | coordinates reused (rejected); an isolated restore through, beside; a backup up to 90 days old |
| 110 | an exchange refused as deregistered, `DeregisteredByPeer` alert and refusal; an isolated restore stopped, beside |
| 87 | D-4 step 4 |
| 106 | D-4 step 5; a restore opened degraded |
| 96 | a seed exported and loaded |
| 35 | the lost-history alert |
| 10 | a stopped puller; restores stopped, isolated and rejoining |
| 116 | an embedding set deferred for skew before judgement |
| 94 | an exchange refused as deregistered; a set deferred as unknown before judgement |
| 25 | `GenerationOutputDiffers`; a seed loaded |
| 134 | a merge from the buffer; the original fault G2's shape (two configurations) |
| 86 | D-4 step 4; a stub embedding set; a replay refused at a retired instance |
| 45 | a superseded write released from the buffer; a seed |
| 85 | a second write rejected; restores of several modes; a backup over 90 days old |
| 15 | a write refused as not adopted; a restore refused by the pruned-history check; a seed |

**Not reached by the core seeds** (round eight), each with why:

- Reached by the shapes only in histories that meet a difference, so no clean seed holds them: D-4 step
  7 and step 8 (`SetOfAnotherText`, `SetWithoutItsChunks`; 7 and 6 histories, all meeting finding
  123 or 125 first), `D-7 Discarded(step 3) (from the buffer)`, `D-7 Discarded(step 8) (from the
  buffer)`, the alert `StubWithoutPurge` (14 histories, all meeting finding 122). Each goes into the
  core when its finding is fixed.
- Reached by no history: D-4 step 9 (`AwaitingGeneration`): a set pulled before its generation waits
  as a missing dependency (D-4 step 2, which the core holds), because the set depends on the
  generation's row; step 9 needs a generation row that exists but does not settle the set, which the
  shapes do not build yet. An expunge stopped part-way (`X-7`): the race the shape draws completed or
  was refused whole in every history. `Exchange NotRegistered` and the alert `PeerNotRegistered`: no
  step makes a site unknown to its peer. The alerts `WaitingForUnknownPurge` (the shape built for it did
  not raise it in any history; why is not yet traced), `RedactionWithoutExpunge`, `RowKeptForEmbeddingSet`, `NoChunksWithRecordedHash`,
  `LogicalCounterExhausted`. A shape of a few steps for each is the next step. (Round eight's list;
  rounds nine and ten reached each of these but `LogicalCounterExhausted`: see "Round ten".)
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
| A received change at the largest logical counter (T-3, `LogicalCounterExhausted`) | closed in round eleven: the clock steps cannot hold one millisecond for the counter's whole range, so the forgery `MaximalCounter` was added (a copy of a change whose HLC carries the largest counter; the macro `CounterAtItsLargest`), and the alert has a floor of 1 in `Floors.cs`, reached by fixed histories (`t5-unstampable`, `l62-probe` and others) | made: `ForgeStep` of kind `MaximalCounter` |
| A blank reason (X-7, decision 73; round eighteen) | an expunge or a conversations request whose reason is empty or blank, refused as invalid: neither step carries a reason (the executor gives one), so the refusal is never generated; only the product's own tests run against the model found the model's fault | a `Reason` on `ExpungeStep` and `ExpungeConversationsOfStep` |
| What an instance has adopted beyond its current incarnation (I-6, M46; round eighteen) | E11 now compares the current incarnation of an instance that has adopted none (shown as none), and nothing more: the incarnations it adopted and retired are not in the replication state, so a fault that records an adoption there and leaves the current incarnation alone is not seen | `ReplicationState.Adopted`: the incarnations the instance has adopted, current or retired |
| The model's handler names and removal declarations (M43; round eighteen) | the oracle never reads them: removals are compared by cause and row with the table left out (E5), and a declaration the model lacks shows only as the model's own exception | the handler's name on `RowRemoval` |
| A search for a marker (`FindText`; round eighteen) | the contract defines it (whether content survives anywhere, rows or payloads) and the oracle never calls it, so text left in chunk rows or in a seed's chunk sets after an expunge is not looked for | none in the contract: a `FindText` of each expunged page's markers after each expunge and collection, in the oracle |
| Delivery outside an exchange (D-9, decision 74; round eighteen) | a change reaches a site only in a pull, and every pull opens with a handshake that judges the whole buffer again; a forgery of a change the receiver lacks is skipped, so a waiting change judged again by a lone arrival is never generated | a `Deliver` step: one change, delivered with no handshake |
| A chunk's headings, location and count of tokens (G-3, decision 109; P1A-1) | every chunk of a history is a bare text, so a hash that leaves out a heading or a page, or a count of tokens lost on the way to the peer, is not found here; the specification tests of P1A-1 hold them on the product alone | chunks with those fields on `PublishGeneration`, beside the list of texts, and the stored chunks of a generation in what a site shows |

## Not reached, and next

What this package did not reach, said plainly:

- **After round eighteen:** the generator cannot draw an expunge that names no entity (it draws only target lists
  that are not empty) nor a reversed period (it draws the end after the start); each is held only by a history
  built by hand (`m41-period`, `n1-empty`). R1 hides order inside a
  race: its search compares outcomes without order or places, so the request that does not look again (M42, the
  fault X5) is reported in two race seeds of five; `m42-race` is one of the two. The fixture was over its budget
  (about 344 s alone expected; "Round eighteen") until it ran in two lanes (159 s; "Round eighteen, part four"). What the contract cannot express gained five rows. Three
  long-run seeds (1031, 1049, 1052) differed after decision 74's merge; decision 75 ruled 1049, 1052 and the
  lead's local-write shape, and after its merge only 1031 differed; decision 75's second and third parts ruled it
  and the policy shape, and at the round's last head seeds 1000 to 1059 are all clean. Of the new seeds 1060 to
  1119, 1089 (a race's reported head), 1091 (a reply to another conversation's message) and 1097 (the running
  time a re-projection stores) differ, unruled ("Round eighteen, decision 75's second and third parts").
- **After round seven:** every seeded fault is found and the faults script exits zero; the counters
  the fixed seeds missed in round six are reached. Still not reached: two shapes no clean history of
  seeds 1 to 301 holds (one source's generations under two configurations with the active one changed
  between; a message citing a source whose page is purged afterwards), so their faults were replaced;
  the D-4 steps 4, 5, 7, 8 and 9; R and D2 are found only by the product's own check. Each wants a macro,
  which changes every seed's history and so the fixed seeds: the next step. The eight shapes of round
  seven are unexcused (no fixed seed meets them) and ruled as decision 53.
- **After round six** (the fixes merged, every excuse lifted): eight shapes differ ("After the fixes of
  round six"), so the fuzzer stopped before excusing them. Done: 112 mended, E8 dropped, the fixed
  seeds chosen again (checked after the merge; 94 replaced by 70), the floors raised, all 18 faults
  run (12 found). Not done: the six faults not found (R2, P2, D2, X2, G2, C1) each need a fixed seed
  or a macro holding its shape, so the faults script exits non-zero; `Alert ClockUncorroborated`,
  `Refusal ReadOnly/ClockUncorroborated` and `Exchange PullerStopped` are not reached by the new seeds;
  the seeded faults were not run again after the merge.
- **After round five** the same holds: more than eight shapes still differ, so nothing below was
  reached in that round either.
- **After round four** (more than eight shapes still differ, so it stopped as asked): the fixed seeds
  are still round one's 28 and hold no restore in each mode, seed, observer, backups of several ages
  or retention job chosen for them; the eight second faults of each family (`T2` to `K2`) and the
  site-only fault `C3` are written but not run, and the faults script still exits non-zero; the floors
  are round one's; the convergence point does not yet register the peer at a stale instance (see
  "Round four").

- **Most disagreements are found, not excused.** Fifteen of the thirty-two are excused or guarded so
  that the search could go on; the others are reported and their seeds are left out of the fixed set.
  The comparison of product and model stops, in each history, at its first disagreement that no
  excuse covers, so a history that meets one early compares little after it.
- **Races** are compared across implementations only while both schedules give the same outcomes:
  each implementation yields at its own transactions, so the seeded scheduler interleaves them
  differently, and a race whose outcomes differ stops the comparison for the rest of that history.
- **Histories the reviews asked for are reached by chance, not by construction**: a restored observer
  replaying both streams in every order, a seed exported at a stale instance with retention and pruning
  at every instance, an expunge stopped part-way combined with pruning, D-5's falling watermark after
  pruning, an embedding set waiting under step 9 at a site that then downgrades, the reconciler's grace
  period apart from its timeout (`m69` holds the grace period counted from when the site first held the
  generation, G-7; whether its origin is still within the timeout there is not readable from its steps, so
  this one stays). The generator can draw each (the families above); none has a macro that makes it
  likely, as the derived set-up and the age-and-jobs macro now do for theirs. Two the reviews asked for are
  held by construction since round eighteen: both sites restored (`f149`, `mark-s4`, `race-1089`,
  `replays-waiting-older-peer-open`), and a peer restored more than once (`m73` and `mark-q4` restore A twice,
  `f151` B twice).
- **PostgreSQL** (P0-19) and the **seeded faults in the reference model** (proposed above).
- The counters not reached are listed under "Coverage counters".

Next, in order: rule on the disagreements and lift each excuse as its fix lands, then re-select the
fixed seeds from 1 to 90; macros for the review lists above; the contract additions of the previous
section; the faults seeded into the model; a nightly long run with reduction.
