# Brief P0-6, first step: the shared support for specification tests

**Role:** Convergence engineer (the author of the contract). **Branch:**
`feature/p0-6-spec-support`, cut from `develop`.

## Goal

Nine authors are about to write specification tests against the contract, three at a time. The
[contract coverage](../contract-coverage.md) expresses every case in a shorthand (`hs B<-A`,
`pull ... InOrder(...)`, `complete`, `skew A +d`, `disp(site, change)`, `S(A) == S(B)`). If each
author turned that shorthand into code separately there would be nine dialects. This package
turns it into code once.

## Deliver

In `tests/Alexandria.Replication.Tests/Spec/Support/`:

1. **Helpers for every shorthand the coverage file uses**, as extension methods or small static
   classes over the contract's types: creating the usual worlds; the forms of pull and handshake;
   `Settle`; the skew and reboot shorthands exactly as `Semantics.cs` defines them; restore and
   seed with the stop before replay, and the `complete` sequence that pulls everything and then
   completes; reading a disposition, a delivered change, a buffer entry; convergence assertions
   that compare the snapshots the contract says are comparable and print a readable difference
   when they are not; marker strings and `FindText` for the "no content left" assertions.
2. **A base or fixture through which every test obtains its world** from the single entry point
   that package P0-5 provides in `tests/Alexandria.Replication.Tests` (if P0-5 has not merged
   when you start, create that entry point yourself as one static member returning the
   contract's not-implemented factory, outside `Spec`, and say so; P0-5 will replace its body).
3. **Assertion helpers for outcomes**: a write that succeeded, one refused with a given kind, an
   exchange that reported a given fact; each failing with a message that names what was expected
   in the words of the rules.
4. **One worked example per rule group** (nine short tests, in a file under `Support/Examples`),
   each a real case test with its attribute, written the way authors should write theirs, and
   listed on the pending list. Choose small cases. These are part of the specification suite.
5. The legend of the coverage file updated to point at the helper that implements each
   shorthand.

## Rules

- The helpers add vocabulary, not behaviour: none may decide anything a rule decides, hide an
  assertion a test should state, or make a test pass when the product is wrong. A helper that
  asserts must say in its name that it asserts.
- No helper may skip, sleep, read a real clock or draw randomness.
- The contract is frozen. If writing the helpers shows a gap in it, stop and report.
- Change nothing under `src/`, `tests/Alexandria.Testing`, any `Architecture` folder,
  `.github/` or `tools/ci/`.

## Done when

The four commands pass from a clean state, with the nine example tests skipped as pending and
nothing else skipped; `tools/ci/pr-guards.sh origin/develop` passes; the meta-test reports no
failure.

Report: the commit hash; the helpers, one line each; the nine examples; any shorthand of the
coverage file you could not implement as written, and why.
