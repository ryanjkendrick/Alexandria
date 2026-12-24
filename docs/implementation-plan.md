# Implementation Plan

How Alexandria is built from the design in [architecture/](architecture/overview.md), by a lead
and a team of delegated agents. The [roadmap](roadmap.md) says **what** each phase contains; this
document says **how** the work is cut, who does each piece, in what order, and what has to be
true before the next piece starts.

**Status:** approved by the owner on 2026-11-22, with the five recommended defaults of section 7.
Progress is recorded in the [ledger](implementation/ledger.md).

## 1. Scope

The product the requirements describe is complete at the end of **phase 3**: a portal, an
assistant and two writable sites. This plan covers phases 0 to 3. Phases 4 and 5 are not planned
here.

Phases 0 and 1A are planned as work packages. Phases 1B, 2 and 3 are planned as tracks, and are
cut into packages at the gate before each, from what the earlier phase measured. Sixteen reviews
found defects that reading could reach one at a time; the harness of phase 0 will find more, and a
plan that fixed every later package today would be planning on rules that are about to change.

Two things are deliberately outside every phase planned here: an accessibility audit of the
portal, and localisation of its text. Both are noted so that their absence is a decision and not
an oversight.

## 2. Principles

1. **The rules come first and tests name them.** Every test of replicated behaviour carries the
   identifiers of the rules it exercises and of the case it settles. A meta-test fails the build
   when a rule has no test or a case in the case table has none.
2. **Whoever writes the tests does not write the code, and the build enforces it.** For
   correctness-critical work, one agent writes tests from the documents alone and a different
   agent makes them pass. Specification tests are frozen files; section 4 says how that is
   enforced and who settles a disputed test.
3. **The documents are the contract, and they are changed first.** When implementation shows a
   rule is wrong, incomplete or unbuildable, work on it stops, the lead changes the rule or the
   decision record, and the work resumes against the new text. No agent quietly builds something
   other than what is written.
4. **Phase 0 builds the product, not a model of it.** The code that passes the rule tests is the
   code that ships. The harness drives it and contains none of it.
5. **One vertical slice before breadth.** Upload, isolated extraction, search, authorised viewing,
   backup and restore are proved end to end on both database providers before the portal is
   widened.
6. **A guarantee is a design statement until a test demonstrates it.** Every gate reports which
   items moved from the "unverified" lists of the review logs to "demonstrated", with the test
   that did it.
7. **Dependencies are the lead's decision.** No agent adds a package. A package needs a
   permissive licence without field-of-use restrictions, an exact version, no prerelease, and an
   entry in [third-party-dependencies.md](architecture/third-party-dependencies.md).
8. **APIs are checked, not remembered.** .NET 11 and C# 15 are weeks old. An agent that uses an
   API new in them confirms it against the installed SDK or Microsoft's documentation, and says
   which.
9. **What the lead must remember is in the repository.** The lead's context is summarised as it
   grows, and an agent's context ends with the agent. Briefs, the state of every package, open
   findings, disputes and decisions are committed files (section 5), not recollection.
10. **Time, identifiers and chance are injected.** No production code reads a clock, creates an
    identifier or draws a random number except through a source it was given, so that the harness
    can control all three. A test enforces it.

## 3. The team

The lead is the session that holds this plan. Every other role is a delegated agent, started with
a brief, a model and an effort level chosen for the task. Model is chosen by **what a subtle
mistake would cost and how much the task leaves unsaid**; effort by **how far the agent has to
search before it can be sure**.

| Role | Model | Effort | What it does |
|------|-------|--------|--------------|
| **Lead architect and integrator** | Fable (this session) | n/a | Writes briefs, interprets rules, changes documents and decision records, settles disputes, reviews every package and personally reviews the incarnation, apply and purge packages, opens and merges pull requests, decides at gates, reports to the owner |
| **Convergence engineer** | Opus | xhigh | The rule engine: clocks, incarnations, registers, apply and buffering, projections, purge, derived-data rules, retention; the persistence that carries them; later the replication protocol and the restore state machine |
| **Specification-test author** | Opus | high | Turns rules and case-table rows into tests, from the documents and the simulation contract only, before the implementation exists |
| **Reference modeller** | Sonnet | high | Writes a deliberately naive second implementation of the rules, from the documents alone, against which the real one is compared. A different model from the one that writes the engine, on purpose |
| **Security engineer** | Opus | high | Extraction sandbox on both platforms, content isolation and capabilities, the access policy, identity and Kerberos, anything that decides who or what may read |
| **Platform engineer** | Sonnet | high | Blob store and collector, job runner, load and benchmark tools, backup tooling, CI, inference host supervision |
| **Feature engineer** | Sonnet | medium | Portal features, Blazor screens, extractors and viewers per format, CLI commands, admin pages |
| **Mechanic** | Haiku | low | Solution skeleton, project files, boilerplate, link and table upkeep in the documents |
| **Explorer** | Haiku | low | Finds where something is and summarises it, so that no other agent spends its context searching |
| **Adversarial reviewer** | Opus | high (xhigh for convergence and security) | Reads one package's diff, or one group of specification tests, against the rules it names, in a fresh context, looking for counterexamples. Reads only; changes nothing |
| **Verifier** | Sonnet | medium | Builds, runs the suites on both providers and both platforms where it can, and reports the raw outcome without interpreting it |
| **Claims checker** | Sonnet | medium | Runs the verification spikes of section 11 that need outside documentation: engine options, database behaviour, platform APIs |

**Why not the strongest model everywhere.** Most of the portal is well-specified work whose
mistakes a test or a reviewer catches cheaply. The convergence rules and the security boundaries
are where a plausible wrong answer survives a casual check and costs data or a leak, so that is
where the strongest models and the deepest effort go, twice over: once to write, once to attack.

**Shared blind spots.** One model family writing the tests, the code and the review can be wrong
the same way three times. Three things are set against that: the reference model, written by a
different model and compared with the engine on every fuzzer run; the lead's own review of the
packages where a mistake is costliest; and an outside review at each gate, by a reviewer of the
owner's choosing, as the design reviews were.

**When a test fails and the implementer thinks the code is right.** The failure is one of three
things, and the implementer does not decide which. It files a dispute (section 5) with its
argument and carries on with other tests. The lead rules:

- *the code is wrong*: back to the implementer;
- *the test is wrong*: a specification-test author corrects it, never the implementer;
- *the rule is wrong or silent*: the lead changes the document first (section 4, "A rule that
  changes mid-phase").

**Escalation.** A package that fails review once is retried at the next effort level. One that
fails twice moves up a model (Haiku to Sonnet, Sonnet to Opus, Opus to Fable). One that fails at
the top is a design problem and returns to the lead as a question about the documents.

## 4. How a package runs

Every work package follows the same path. The lead does steps 1 and 8; agents do the rest.

1. **Brief.** A committed file (section 5): goal, the rule and case identifiers and document
   sections that govern it, the files and projects it may touch, what it must not touch, the
   tests that define done, and what is known to be unverified. A brief points at documents and
   does not restate them. The owner's rules for what may be written in this repository, and the
   attribution line for commits, go to every agent with its brief.
2. **Specification tests**, for the packages marked so. A specification-test author, in a
   worktree and branch of its own, writes the tests under a `Spec` directory of the test
   project. Each carries its case and rule identifiers.
3. **Review of the tests.** An adversarial reviewer checks each group against the rules: does
   every test assert what the rule says, no more and no less, and is every case of the group
   covered? Then the tests merge into `develop` as **pending**: the identifiers of the cases not
   yet implemented are listed in a pending file outside the `Spec` directory, and the test
   runner skips them. `develop` stays buildable and green.
4. **Implementation**, in a git worktree of its own on `feature/<package>`. Every agent that
   writes anything has its own worktree, so no two share a working tree. The implementer removes
   case identifiers from the pending file as it makes them pass, and keeps a short progress note
   in its worktree so that a replacement agent can take over.
5. **Self-check.** The implementer runs the build with warnings as errors, the formatter in
   verify mode and the tests, and reports the output as it is.
6. **Verification.** A verifier checks the branch out clean, **restores the `Spec` directory from
   `develop`**, and runs the suites on SQLite and on PostgreSQL. An edit to a frozen test
   therefore cannot make it pass.
7. **Adversarial review.** A reviewer attacks the diff. Findings are written to the package's
   review record and go back to the same implementer, which still has its context, and steps 5
   to 7 repeat.
8. **Merge.** The lead reads the diff, opens a pull request that links the review record, waits
   for continuous integration on Windows and Linux, and merges into `develop` with a merge
   commit, as the contributor guide requires. The ledger is updated in the same pull request.

**Frozen specification tests.** Continuous integration rejects a pull request that changes both
a `Spec` directory and anything under `src/`. A change to a specification test arrives in a pull
request of its own, written by a test author, and names the dispute or the rule change that
caused it.

**What judges the code is guarded the same way.** A pull request that changes production code
may change besides it only test source outside `Spec`, `Architecture` and the catalogue library,
removals from the pending list, the exception lists of architecture tests, and
`docs/implementation`. The catalogue, the gate file, the meta-test, architecture tests, project
and build files, the CI definition and design documents each change in a pull request of their
own. The guard is `tools/ci/pr-guards.sh`; it runs from the base branch, so a pull request
cannot relax the check it is subject to.

**Only the pending list skips.** It is the one way to skip a test that names a rule or a case.
The meta-test fails on any other skip it can see in the code, and CI reads the test results and
fails on any test that did not run for another reason, however that came about.

**Pending, then enforced.** Before a phase's gate the meta-test **reports** the cases of that
phase that are still pending. From the gate on it **fails** on any.

**A rule that changes mid-phase.** Work on the affected package stops. The lead changes the rule
in [convergence-rules.md](architecture/convergence-rules.md) and adds or amends cases, each with
a new identifier, in a pull request of its own. A test author revises the affected tests, the
reference modeller revises the model, and the decision log records what changed and why. The
**rule version stays at 1** until the first release: no site exists that computed anything under
an earlier text.

**Races need proof that the test can fail.** A test of a lock, a fence or an ordering guarantee
is accepted only with a demonstration that it fails when the mechanism is removed. A race test
that passes with and without the lock proves nothing.

**How much runs at once.** At most **three implementers**, on packages that touch different
projects, with one reviewer and one verifier. The development machine has eight cores, and more
parallel builds than that slow every agent. Specification-test authors are counted apart, up to
three at a time: until the implementation exists their tests compile and do not run. A stage of
many independent pieces of one shape, such as one group of specification tests per package or
one extractor per format, is run in waves of three.

## 5. Working records

Everything below lives in `docs/implementation/` and is committed.

| File | Holds |
|------|-------|
| `ledger.md` | One row per package: state (not started, briefed, tests frozen, in implementation, in review, merged), branch, pull request, the model and effort actually used, review record, the CI run that is its evidence, open findings |
| `briefs/<package>.md` | The brief of step 1, as given to the agent |
| `reviews/<package>.md` | Each adversarial finding and what was done about it |
| `disputes.md` | Each disputed test: the case, the implementer's argument, the lead's ruling and its reason |
| `decisions.md` | Dependencies added, mechanisms chosen, rules changed, escalations, scope cut |
| `spikes.md` | Each verification spike of section 11: the claim, how it was checked, the result |
| `contract-coverage.md` | For each phase 0 case, the sequence of simulation-contract calls that expresses it (package P0-4) |
| `evidence/` | Raw verifier logs that a gate cites and that no CI run holds |

The lead reads the ledger at the start of every working session and before every delegation. A
gate's evidence is **CI run identifiers and raw logs**, never a summary of them.

## 6. Environment and what can be verified where

| Need | State on the development machine | Plan |
|------|----------------------------------|------|
| .NET 11 SDK | Installed on Windows (11.0.100); absent in WSL | Version fixed in `global.json`. Installed in WSL under the owner's approval (section 7). Development builds only; no bundle is produced from 11.0.0 (ADR-0017) |
| PostgreSQL server | An old local service, unsuitable | The current major release in a container, the image pinned by digest. The test fixture takes a **connection string** and does not start anything itself. The local service is left alone |
| PostgreSQL client tools | None on the path | The backup tests need `pg_dump` at the server's version; they use the tools inside the same container image, and CI installs the matching client |
| Continuous integration | None yet | GitHub Actions on a Windows and a Linux runner; actions pinned by commit; lock files for every restore |
| GPU | One 8 GB card; the reference machine has one of 10 GB | The same shape of layout as the reference machine with a smaller model or context: functional tests of the assistant and indicative figures. Performance figures are taken on the reference hardware by the owner. No machine available has two cards, so a layout that splits a model across cards is built from the engine's documentation and stays unverified |
| Processor | Eight cores and sixteen threads with AVX2; the reference machine's i9-10850K has ten and twenty | Figures bound by the processor are indicative here and a little below the reference machine's. A figure bound by a drive's flush, such as the counter's wait (P0-18), says nothing about the reference machine's drive and is taken there by the owner |
| Active Directory | None | See the matrix below |
| Browsers | Chrome through the lead's browser tools | Automated tests in three browser engines (section 7, decision 3) |

Not every combination can be checked by a hosted CI runner, and the first draft assumed some
that cannot. This is where each is actually verified.

| What | Linux CI runner | Windows CI runner | Development machine | Owner |
|------|-----------------|-------------------|---------------------|-------|
| Suites on SQLite | yes | yes | yes | - |
| Suites on PostgreSQL | yes, service container | **no**: hosted Windows runners cannot run Linux containers. Whether the runner's own PostgreSQL can serve is a spike | yes, Windows process against the container; the log is gate evidence | - |
| Linux sandbox, namespace path | only if the runner allows unprivileged user namespaces; a spike | - | WSL | - |
| Linux sandbox, systemd path with slot accounts | no: needs root and a service manager | - | WSL with systemd, under `sudo` (section 7) | a second distribution |
| Windows sandbox | - | if the runner permits creating AppContainers; a spike | yes | - |
| Frame policies and viewer in three browsers | automated | automated | automated | - |
| LDAPS, and Kerberos from a Linux client | a directory controller in a container | - | the same | - |
| Kerberos single sign-on from a domain-joined Windows browser | no | no | no | **yes, on a real domain** |
| Performance and capacity figures | no | no | indicative only | **yes, on the reference hardware** |

**Supported Linux distributions** are those on which the sandbox self-test has been seen to
pass, and no others. The candidates are the current Ubuntu long-term release and one Enterprise
Linux 9 rebuild. The list is fixed at gate 1A from what was run.

## 7. What is needed from the owner

**Decisions.** Each has a recommended default, which this plan assumes until the owner says
otherwise.

1. **Standing approval for a named set of downloads.** Without it phase 0 stops at its first
   command. *Recommended: approve the set below; anything outside it is asked for one item at a
   time.*
   - NuGet packages, each at one exact stable version recorded in the central package file and
     in [third-party-dependencies.md](architecture/third-party-dependencies.md): the EF Core
     SQLite provider and `Microsoft.Data.Sqlite`, `Npgsql` and its EF Core provider, xUnit and
     its runner, `Microsoft.NET.Test.Sdk`, FsCheck. All are already on the dependency list.
     **This is the whole package set of phase 0.**
   - The official PostgreSQL container image, pinned by digest.
   - The .NET 11 SDK inside the WSL distribution, from Microsoft's own feed.
2. **Review of pull requests.** The contributor guide asks for a review of every pull request,
   and one account cannot approve its own. *Recommended: amend the guide so that the recorded
   adversarial review, linked from the pull request, is the review, until there is a second
   maintainer.* The alternative is that the owner reviews each one.
3. **Browser tests.** *Recommended: automated,* with Microsoft's Playwright library (Apache 2.0)
   as a test-only dependency and its browser downloads. The alternative is a checklist the owner
   runs by hand at each gate.
4. **Builds before the first release are disposable.** *Recommended: yes.* No upgrade path
   between development builds; the schema may change freely; migrations are squashed to one
   baseline at the first release.
5. **An outside review at each gate.** *Recommended: yes,* commissioned by the owner as the
   design reviews were.

**Actions, and when.**

| When | What |
|------|------|
| Before phase 0 | The decisions above. `sudo` in WSL when the SDK is installed |
| After gate 0 | Run the counter load tool of package P0-18 on the intended database host, if one exists yet; that makes the choice of counter mechanism final |
| Phase 1A | Approve the PDF viewer download. `sudo` in WSL for the systemd sandbox path. A second Linux distribution, as a WSL import or a virtual machine |
| Gate 1A | Watch the demonstration |
| Phase 1B | A real directory domain and a domain-joined Windows client, for single sign-on |
| Start of phase 2 | Accept model licences and approve the engine binaries. Supply representative documents and questions for the evaluation set, or approve a public stand-in |
| Gate 2 | Performance runs on the reference hardware |
| Gate 3 | Two hosts on separate subnets, or agreement that two processes on one machine stand in |

## 8. Phase 0: skeleton and convergence kernel

Goal: every rule in [convergence-rules.md](architecture/convergence-rules.md) that phase 0 can
demonstrate implemented in the product's own projects, and every case of that phase a passing
test, on SQLite and on PostgreSQL, before any portal feature exists. Three rules wait for
phase 1A, where the machinery they need arrives: D-6 and K-5 for the blob collector, D-8 for the
first evaluation of a permission.

**Where the code lives.** Phase 0 writes production code:

- `Alexandria.Core`: the types (change, coordinates, HLC, incarnation, register, grow-only set,
  purge record, purge scope, stub) and every rule that is a pure function, the projections
  among them.
- `Alexandria.Infrastructure`: the EF Core model of the **replicated core** (the change log, the
  counter, cursors, the buffer, incarnations and fences, the purge set, and the rows the rules
  name with the fields the rules read), for both providers.
- `Alexandria.Replication`: apply, buffering, cursors, purge, retention, and the **product
  procedures** that a transport, a restore command and a seed command will later call: what a
  responder reports and serves, what a puller selects and how it evaluates the reply, how a
  restored or seeded database adopts its incarnation, how a seed is taken from rows and loaded,
  and the full re-projection. The handshake merge, selection up to fences, corroboration by the
  peer's clock, the refusals of a peer below the minimum rule version or deregistered, merge
  before adopt, a seed's starting cursors, chunks served only under a matching hash and the
  re-projection are all rules (I-3, I-5, I-7, T-5, P-9, K-4, I-6, G-8, P-1), and phase 0 has no
  transport, restore command or seed command to hold them, so they are product code that the
  harness calls directly. Phase 1A wraps the restore and seed procedures in state machines and
  files; phase 3 puts a transport between puller and responder.
- The tests and the harness: `Alexandria.Replication.Tests`, and a simulation library beside it
  that holds the contract and the scheduler. The harness calls the production code through its
  public surface and implements no rule. Phase 0 worlds have two sites.

Later phases **extend** these projects: they add portal fields, handlers and a transport. They
do not re-implement a rule, and a later package that needs a rule to behave differently raises
it with the lead.

**Not every case belongs to phase 0 alone.** Package P0-0 gives every case a stable identifier
and the phases that demonstrate it. Of the 124 cases, 119 are shown in phase 0 at the level of
the rules; five cannot be shown at all without the blob collector, a real backup or an access
decision; and 25 of the 119 also name a mechanism that arrives later (a job, a file, a transfer,
the platform's clock) and are extended in that phase under the same identifier. Each gate is held
to the cases that list its phase. A rule is held to the earliest gate at which one of its cases is
due.

| Package | Content | Role (model, effort) | Needs |
|---------|---------|----------------------|-------|
| **P0-0** | In the rules document: an identifier (`C-001` onwards) and a "demonstrated in" phase for every case. The contributor guide amended per decision 2. The working records of section 5 created | Lead, with an Explorer | - |
| **P0-1** | Solution, projects and test projects of the layout in the overview; `global.json`; central package versions and lock files; nullable and warnings-as-errors; `.editorconfig` | Mechanic (Haiku, low) | - |
| **P0-2** | CI as section 6 describes it: both runners, actions pinned by commit, the fixture's connection string, the check that freezes `Spec` directories | Platform (Sonnet, medium) | P0-1 |
| **P0-3** | Rule catalogue: reads rule identifiers, case identifiers and phases from the rules document; the test attribute that carries them; the pending file; the meta-test in its reporting and enforcing modes; the tests of inward dependency direction and of principle 10 | Platform (Sonnet, medium) | P0-0, P0-1 |
| **P0-4** | Core types, and the **simulation contract**: one compiled interface through which every test acts and observes. Operations (create, edit, move, delete and restore of each kind of row; memberships, labels and policies; purge and expunge; generations and embedding sets; conversations; backup, restore and seed; registering and deregistering a peer; a retention run) and observations (projections, buffer, cursors, fences, the purge set, flags and alerts), with wall clocks and running-time clocks under the test's control. Every operation compiles and throws "not implemented". Accepted when `contract-coverage.md` shows every phase 0 case expressed in it | Convergence (Opus, xhigh); coverage checked by a reviewer (Opus, high) | P0-0, P0-1 |
| **P0-5** | The harness engine behind the contract: two sites in one process, each on its own in-memory SQLite database; a deterministic scheduler; partitions; delivery in chosen orders and in random orders from a seed; a site stopped and brought back from a snapshot. It reaches the product through one seam, the **site host**, and implements no rule; when it merges the seam has nothing behind it, and the spine fills it in package by package | Convergence (Opus, high) | P0-4 |
| **P0-6** | Specification tests, one group for each of the packages P0-8 to P0-16, written in three waves of three groups; the groups are in [spec-groups.md](implementation/spec-groups.md). First, once, the shared support: the shorthand of the contract coverage as helpers, and one worked example per rule group, by the author of the contract. Every test is attached to a case, so that the pending list, which is keyed by case, covers it: a case's own test to its case, and a rule test beyond a case to a case of the package at which it can first pass. Tests of the packages before P0-12 assert convergence on registers and write no delete. Each group is reviewed before it merges | Support: Convergence (Opus, high). Test authors (Opus, high); reviewer (Opus, high) | P0-3, P0-4 |
| **P0-7** | The reference model: every site's state recomputed from nothing out of the set of changes it has received, with no incremental apply and no database. Covers the rules that are functions of that set (R, P, X, G and the D rules of ordering). It is a second implementation of the site host of P0-5, so the same engine drives both and their states are compared | Reference modeller (Sonnet, high) | P0-5 |
| **P0-8** | The log, the counter and the clock: change rows and coordinates, one locked counter, sequence and HLC in commit order, the clock-jump guard (N-1 to N-5; T-1, T-2, T-3, T-5, T-7; R-6). The peer's clock, one of the guard's two corroborating sources, is injected here and supplied by the exchange of P0-9. The counter sits behind an interface that admits either mechanism. So that a two-site world can exist at all, P0-8 also provides a first form of: site initialisation, peer registration, seed export, seed load with the adoption of a new incarnation, the answer to the read-only incarnation call, the check that opens a site, and the replication observation; P0-11 completes incarnations, restore and seed. And one local write, the creation of a project, so that the clock guard has something to refuse | Convergence (Opus, high) | P0-5, P0-6 |
| **P0-9** | Apply, cursors, buffering, registers and sets (D-1, D-2, D-3, D-5, D-7, D-9; R-1 to R-5, R-7, R-8). Of the product procedures: the exchange, that is what a responder reports and serves, and what a puller selects and how it evaluates and applies the reply, and the product's own pull loop, which the engine calls for an ordinary pull. The handlers that create and update; those that delete arrive with P0-12, since a delete records the heads its site can see. The record of every removal of a replicated row and its cause, kept where rows are stored and not by each handler's report, so that an empty record shows that nothing was removed | Convergence (Opus, xhigh) | P0-8 |
| **P0-10** | Skew deferral, the override and the drift alert, which need the buffer (T-4, T-6, T-8) | Convergence (Opus, high) | P0-9 |
| **P0-11** | Incarnations: fences, the fixed evaluation order, merge before adopt, retired streams, self-fencing, no write before adoption (I-1 to I-9). Of the product procedures: the handshake merge of incarnations and the selection of streams up to their fences in the exchange, how a restored or seeded database adopts its incarnation, and how a seed is taken from rows and loaded with its starting cursors | Convergence (Opus, xhigh) | P0-10 |
| **P0-12** | Projections: tree, keys, heads and conflict, liveness of pages, documents, projects and attachments, the rule version (P-1 to P-7, P-9). The handlers that delete and restore content, which need the projections. Of the product procedures: the full re-projection | Convergence (Opus, xhigh) | P0-11 |
| **P0-13** | Purge, first part: the purge set and its merge, scope, stubs, later changes, the single-revision purge, atomicity of a write with a purge (X-1, X-2, X-4, X-5, X-6, X-9). It builds the issuing of a purge of a named entity by an administrator, which is the purge itself, so that its tests can purge through the contract's expunge action | Convergence (Opus, xhigh) | P0-12 |
| **P0-14** | Purge, second part: what an expunge does beyond the purge, that is the redaction of the messages that drew on the source, and conversations (X-7, X-8). The release of seed-export pins and condemnation without the grace period need the blob collector and arrive with P1A-5 | Convergence (Opus, xhigh) | P0-13 |
| **P0-15** | Derived data: generations, origin-wins, the embeddable predicate, the nine-step judgement of an embedding set, the lexically active generation (G-1 to G-8; D-4; P-8) | Convergence (Opus, xhigh) | P0-14 |
| **P0-16** | Retention: the log's minimum life, ages on two clocks, the enumerated removals, peers and holds, retention purge, lost history (K-1 to K-4; X-3; D-10). What keeps a blob, for a buffered change or otherwise, needs the collector: D-6 and K-5 are implemented in P1A-5 | Convergence (Opus, xhigh) | P0-15 |
| **P0-17** | The oracle and the fuzzer. It owns the generators of random histories. Three comparisons after every run: incremental state against a full re-projection; the engine against the reference model; site against site. A reducer that shrinks a failing schedule. **Seeded faults**: a fixed list of deliberate defects (a check moved, a step dropped, a comparison weakened), each of which the fuzzer must find within its CI budget. **Coverage counters**: every step of D-4, every case of D-7, every reason for buffering and every branch of X-2 reached | Convergence (Opus, high) | P0-7, P0-12 |
| **P0-18** | The counter load tool on PostgreSQL: the target rate, a frozen lock holder that the timeouts must clear, both mechanisms behind the interface of P0-8. Delivered as a tool the owner can run elsewhere | Platform (Sonnet, high) | P0-8 |
| **P0-19** | PostgreSQL proofs: the whole specification suite on the same model through Npgsql; the purge lock raced against local and replicated writers at read committed; deadlock handling. Every race test with its proof that it can fail | Convergence (Opus, high), reviewed at xhigh | P0-13 |

**Order.** P0-0 first. P0-1, then P0-2, P0-3 and P0-4 together. Then P0-5 and the shared
support of P0-6 together; then P0-7 and the first wave of P0-6 while the spine begins; the later
waves follow, each ahead of the packages it serves.
P0-8 to P0-16 are a spine, each built on the one before and each with its own reviewer. P0-17
and P0-18 run beside it from the packages they need, and P0-19 from P0-13, extended as the
spine grows.

**Gate 0.** Demonstrated:

- every case marked phase 0 passes on SQLite and on PostgreSQL, and none is pending;
- the meta-test passes in its enforcing mode;
- the fuzzer finds every seeded fault, every coverage counter is above its floor, and the
  engine and the reference model agree over the fixed seeds and one long run;
- the race tests pass, each with its proof.

Decided and recorded: the counter's mechanism, **provisionally**, from figures taken in a
container on this machine. The interface keeps the other mechanism available until the owner
has run the tool on a real database host. Reported to the owner: every rule the harness proved
wrong and how the document changed; every dispute and its ruling; what moved from unverified to
demonstrated; the cost so far by role. Then the outside review, and the cut of phase 1A is
confirmed or changed.

## 9. Phase 1A: one proven slice

Goal: authorised upload, isolated extraction, durable text, full-text search, an authorised
viewer on the content host, backup and restore, on PostgreSQL and SQLite, on one site.

| Package | Content | Role (model, effort) | Spec tests first |
|---------|---------|----------------------|------------------|
| **P1A-0** | What [gate 0](implementation/reviews/gate-0.md)  left (decisions 89 to 92; [brief](implementation/briefs/P1A-0.md)): a fence that counts the batch in hand (I-3); a site that has gone back is found and stops (I-10); registering a peer again, and a restore that names a peer (K-4); a ledger in the harness that shows no committed change was lost | Convergence (Opus, high), reviewed at xhigh; the modeller and the fuzzer's engineer for their parts | yes |
| **P1A-1** | The schema of the whole slice, added to the phase 0 model in one package so that it has **one owner**: documents, versions, blobs, jobs, sessions, site-local tables; the first migrations; SQLite as a file with single-writer transactions; every handler writing its change. Later packages ask the lead for a schema change and do not make one | Convergence (Opus, high), reviewed at xhigh | yes |
| **P1A-2** | Logging conventions before there is much to log: identifiers and never content, event identifiers, capabilities removed from recorded paths, and a test that searches all output for marker strings | Platform (Sonnet, medium) | no |
| **P1A-3** | The sandbox contract: the launcher interface, the clauses of ADR-0015 as one platform-neutral set of hostile fixtures, including two jobs at once, and the refusal to run when the sandbox cannot be built | Security (Opus, high) | they are the tests |
| **P1A-4** | Local accounts and sessions; `ProjectAccessPolicy` as the single place an access decision is made; replicated changes applied without re-evaluating the actor's permissions (D-8, with case C-055, which phase 0 could not fail because nothing evaluated a permission there) | Security (Opus, high) | yes |
| **P1A-5** | Blob store, two-phase collector, pins, the serialised sweep decision, condemnation without the grace period, the blobs of buffered changes (K-5, D-6). Race tests with proof | Platform (Sonnet, high), reviewed at xhigh | yes |
| **P1A-6** | Job runner with lease tokens and fenced effects | Platform (Sonnet, high) | yes |
| **P1A-7** | Sandbox on Windows: an AppContainer per job, with a profile only if a container does not start without one, the job object, read access for the container to the extractor's own files | Security (Opus, high) | from P1A-3 |
| **P1A-8** | Sandbox on Linux: the namespace launcher, and the systemd path with slot accounts | Security (Opus, high) | from P1A-3 |
| **P1A-9** | Extractors for the slice (plain text, Markdown, PDF text), the block model, chunking configurations, generations with output hashes; a test that the same input gives the same output hash on Windows and on Linux | Feature (Sonnet, medium); Convergence reviews the generations | yes, for the hashes |
| **P1A-10** | Full-text search on both providers with the current, live-source predicate; the commit-ordered index feed | Platform (Sonnet, high); **Security reviews**, since the predicate decides what can be found | yes |
| **P1A-11** | The content host: its separate name, path capabilities and their refresh, the frame policies, hardened download headers | Security (Opus, high) | yes |
| **P1A-12** | The start-up lock and fence that keep one web process per site | Platform (Sonnet, high), reviewed at xhigh | yes |
| **P1A-13** | The pages of the slice: sign-in, upload, search, viewer | Feature (Sonnet, medium) | no |
| **P1A-14** | Backup create, verify and restore as state machines, with the backup barrier and no replicated write before the new incarnation | Convergence (Opus, high), reviewed at xhigh | yes |
| **P1A-15** | Browser tests in three engines for the frame policies and the viewer | Feature (Sonnet, medium) | they are the tests |
| **P1A-16** | The end-to-end test on both providers, and the four validation cases of the sixteenth review. The expunge in the third of them is issued through its handler; the command and the screen for it are phase 1B | Verifier (Sonnet, medium), then the lead in a browser | n/a |

**Order.** P1A-0, then P1A-1, P1A-2 and P1A-3. Then P1A-4, P1A-5 and P1A-6. Then P1A-7, P1A-8 and
P1A-9. Then P1A-10, P1A-11 and P1A-12. Then P1A-13 and P1A-14. Then P1A-15, and P1A-16 last.

**Gate 1A.** A demonstration to the owner in a browser, on both providers. The sandbox self-test
passing on Windows and on each candidate distribution, which fixes the supported list. A restore
drill. The phase 1A cases of the case table passing. The spikes of this phase closed or stated
as still open. Then the outside review, and phase 1B is cut into packages.

## 10. Phases 1B, 2 and 3: tracks

Each track is cut into packages at the gate before it. The roles show where the strong models
go. Every item of the roadmap's phase appears in one track.

**Phase 1B, the single-site portal.**

- **Pages.** Projects, the page tree with identifier-based addresses, the Markdown editor with
  preview and browser-local drafts, revisions, merge revisions and the heads projection in the
  UI, attachments, labels, archive and delete (Feature; Convergence reviews).
- **Identity.** Replicated credentials with site-local lockout and break-glass passwords;
  directory login by LDAPS and Kerberos; the group cache; role assignments and group mappings;
  removal of members and labels as values; personal access tokens; per-action evaluation and its
  invalidation set (Security).
- **Formats.** DOCX, RTF, CSV, HTML, SVG and images (PNG, JPEG, GIF, WebP), one package each;
  document versions; the on-demand render job and its cache (Feature, in waves; Security reviews
  HTML and SVG).
- **Deletion.** Retention purge and expunge down to one revision or version, their commands
  resolving projects by identifier, collection of the chunks of superseded revisions
  (Convergence).
- **Site clocks.** The running-time counter, the clock-jump guard's acceptance after a
  corroborated reboot, the drift alert, on both platforms (Platform; Convergence reviews).
- **Operations.** Backup scheduling and pruning; seed export, by link and on removable media;
  the admin screens; the audit log with class-based retention and export; orphaned content;
  the graceful pause before a restart and the measurement of paused tabs (Platform and Feature).
- **Delivery.** The offline bundle and install scripts for Windows and Linux with their
  prerequisite and processor checks; the first operator guides under `docs/operations/`:
  installation, configuration, backup and restore (Mechanic, then Platform).

**Phase 2, the assistant.**

- **Inference host.** Model registry and memory budgets, engine supervision, hardware profiles,
  the per-instance scheduler, the compatible facade, external endpoints, certificate
  registration and heartbeat, model import tooling (Platform).
- **Router.** The pool of hosts and instances, one queue per profile and class, fairness
  between principals, the dashboard, model selection with fail-closed policies (Platform,
  reviewed at xhigh).
- **Embeddings.** Spaces and probe vectors, active and warming roles, cut-over, the reconciler,
  the embeddable predicate at its three points (Convergence).
- **Vector index.** The in-process index, snapshot and catch-up from the feed, and the
  benchmark that sets the supported ceiling (Platform).
- **Retrieval.** Hybrid retrieval and fusion, history taint, query rewriting, the context
  budget and trimming (Security for taint and provenance, Feature for the rest).
- **Chat.** Streaming, constrained rendering of answers, citations, "ask about this page",
  general chat, conversation deletion with the usage record and the marker-string test
  (Feature; Security for rendering; Convergence for rule X-8).
- **Answer quality.** The evaluation set, from which the defaults for chunking, fusion, history
  share and prompts are set (Claims checker builds it; the lead judges it).

**Phase 3, two sites.** The peer protocol over mutual TLS with both cursors; incarnation lists
and the read-only query; blob transfer with prefetch pins; the puller and applier with the purge
locks; registration, seeding, deregistration and certificate rotation; the rule version and the
backlog on the exchange; the chunk-set endpoint; self-fencing and the skew override; the
conflict screens and the dashboard. The phase 0 harness is pointed at two real processes on two
databases, with the case table as the regression set. This phase is Convergence work
throughout, reviewed at xhigh.

## 11. Verification spikes

The review logs end in lists of claims nobody has checked. Each has an owner here and a phase
in which it is settled; the result goes in `spikes.md`. A spike that fails is a design change,
made in the documents first.

| Phase | Claim to check | Who |
|-------|----------------|-----|
| 0 | Advisory-lock behaviour at read committed and deadlock detection in PostgreSQL; the counter's rate and its timeouts | P0-18, P0-19 |
| 0 | EF Core 11 and Npgsql 11 behaviour the model relies on; whether a hosted Windows runner offers a usable PostgreSQL | Claims checker |
| 1A | SQLite secure delete, the full-text secure-delete option and the truncating checkpoint in the bundled build | Claims checker, then P1A-1 |
| 1A | Whether an AppContainer starts without a profile; if it does not, the cost of a profile per job and that deleting it removes its storage; whether a hosted runner may create one | P1A-7 |
| 1A | The systemd options the fallback names, slot accounts, and unprivileged user namespaces on each candidate distribution | P1A-8 |
| 1A | Snapshot-scoped pinning on each database engine; the backup barrier and the per-blob sweep lock under the harness's interleavings | P1A-5, P1A-14 |
| 1A | The PostgreSQL logging settings that keep content out of the server log | Claims checker |
| 1B | The two .NET 11 circuit capabilities the roadmap names; Kerberos with the application host name on HTTP/1.1 | Claims checker, then the tracks that use them |
| 1B | The two monotonic clocks the rules need on each platform: one that counts time suspended (T-5), one that does not (K-2), and a boot identity | Claims checker, then the site-clocks track |
| 2 | The engine's options for context shift, shared cache, prompt cache, slot saving and prompt logging; the per-slot context read-back; token counting through the host | Claims checker, then the inference host track |
| 2 | The vector index at one and ten million chunks | Vector index track |
| 3 | The freshness window of rule X-3; client certificates per server name on shared ports | Phase 3 |

Agents that consult outside documentation send nothing about this repository or its owner.

## 12. What done means

A package is done when all of these hold, and the ledger points at the evidence for each:

- its tests pass on SQLite and on PostgreSQL, on Windows and on Linux, wherever section 6 says
  that combination can be run;
- the `Spec` directory it was verified against is the one on `develop`;
- the build has no warnings and the formatter makes no change;
- every test of replicated behaviour names its rules and its case, and the meta-test passes;
- every race test has its proof that it can fail;
- the adversarial review has no open finding, or the finding is recorded as a known limit in
  the documents;
- no dependency was added outside principle 7;
- the documents say what the code does.

## 13. Risks

| Risk | What is done about it |
|------|-----------------------|
| **The harness proves rules wrong.** Expected. | Principle 3 and the procedure of section 4. Time for it is part of phase 0, and each change is a rule change with a case, not a patch in code |
| **Tests, code and review share one blind spot.** | The reference model by a different model, the lead's own review of the costliest packages, the outside review at gates |
| **A clean fuzzer run that searched nothing.** | Seeded faults it must find and coverage counters it must fill |
| **The lead forgets.** | Section 5 |
| **An agent builds from memory of an older .NET.** | Principle 8; the build on the installed SDK is the check |
| **Agents drift from the documents on a long package.** | Small packages, briefs that point at sections, rule identifiers in tests, a reviewer who reads the rules and not the implementer's account |
| **Concurrency tests that pass by luck.** | Races are run many times from seeds, on PostgreSQL as well as SQLite, each with proof that it can fail, and a failing seed is kept as a regression |
| **A combination no one can run.** | The matrix of section 6 names where each is verified, and the owner's part of it is scheduled in section 7 |
| **Scope.** The system owns a replication protocol, a recovery protocol, a collector, a job runner, a scheduler, a vector index and a sandbox, on two providers. | Scope is cut at gates and recorded in the decision log. The order in which things would go: general chat; more than one inference host per site; seeds on removable media; external model endpoints; then formats beyond PDF, DOCX, Markdown and text. Nothing that a rule depends on is on the list |
| **Cost.** Deep effort on strong models is expensive. | It is spent only on the roles of section 3 that need it; mechanical work goes to the smallest model; each gate reports cost by role; nothing beyond the current phase is started without the gate's approval |

## 14. First steps on approval

1. The lead does P0-0 and commits it with this plan. *Done on 2026-11-22.*
2. P0-1, then P0-2, P0-3 and P0-4 together.
3. Report at gate 0 before anything in phase 1A begins.
