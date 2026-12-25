# Brief P1A-1 follow-up: what the review of P1A-1 decided

**Roles:** the specification-test author, the modeller, a Convergence engineer and the fuzzer engineer (each
Opus, high), and one adversarial reviewer (Opus, highest effort). **Branches:** one for each part, named in
the ledger as they open.

## Goal

Decisions 126 to 134 came out of the review of P1A-1 and of the reference model's work on decision 125.
The rules say them; nothing builds them. This package builds them, and closes cases C-167 to C-174 and what
decision 130 adds to C-149.

**Decision 130 is a defect of the code on `develop`, in the product and the model alike**, and is the reason
this package comes before any further package of phase 1A that writes a creation. A creation stamps the
defaults nobody chose with the creation's HLC. While two sites are apart, one restricts the profiles a
project may use and the other sets only that project's default profile: after the merge the restriction is
gone. In the same way a password is emptied or a disabled account enabled.

| Decision | Product | Model | Tests |
|---|---|---|---|
| 126, a rejected change is served like any other | nothing changes, by reading | serves by the received cursor, not by "forged and rejected" | C-167; a product test of a restored origin that is served a rejected publication |
| 127, the rejection comes before the three cases of D-7 | nothing changes, by reading | nothing changes | C-168 |
| 128, the receiving site may publish the generation itself | nothing changes | the invariants of G-6 and N-3 leave out what the rule names | C-169 |
| 129, the load of a seed judges its chunk sets | the load judges each set, stores neither chunks nor vectors of a faulty one, and names the generation | the same | C-170 |
| 130, a creation writes only what it was given | three payloads with optional fields; a row can hold a register with no HLC, also through a seed; a creation that gives nothing writes nothing | the same | C-171, C-172, C-173, C-149's addition, each in both orders |
| 131, a change that contradicts itself is rejected | the comparisons leave "cannot read" and become a rejection as a fault, asked before the wait; two more comparisons (a publication's identifier, the generation a set names) | the same | C-174 |
| 132, K-2 | nothing changes | what an instance with no incarnation commits stores the counter, and so does its service when it stops | the model's own test changes |
| 133, tables beside an empty history | the migration looks for tables first, then reads the history; on PostgreSQL its own question for tables | none | the product's migration tests |
| 134, a blank media type is not given | nothing changes | a blank is stored as the default | the contract's words; the fuzzer's known finding moves to the fixed set |

## Order

1. **The contract and the specification tests.** The shared contract cannot say most of this yet. It gains:
   a publication with whole chunks (heading, location, token count); forgeries for a malformed chunk, a
   wrong hash, a null, a member the build does not know, a scope that does not name its source, a wrong
   identifier; a served chunk set at fault; a fault in a seed's chunk set, and where the load's result names
   the generations; creations that say which fields were given; a way to see that a register has no HLC
   (the harness shows such a register under the row's HLC today). `Semantics.cs` is brought up to the
   rules, as the section below says. The tests of the new cases are
   written against the contract, pending for product and model, with their lines in
   `tests/pending-cases.txt`. They are reviewed against the rules before anything is built to them.
2. **The model**, on its own, never reading the product.
3. **The product**, never reading the model. The model's and the product's sides of the new contract words
   are each their own engineer's.
4. **The fuzzer.** The generator draws what the contract can now say: chunks with their fields, the
   forgeries, creations with fields not given at two sites apart, blank media types. New seeded faults for
   130 (a default stamped), 131 (the contradiction waits) and 129 (a faulty set loaded).
5. **The review**, one adversarial reading of product, model and tests together, and a from-clean run on
   SQLite and PostgreSQL before the product merges.

## What to watch

- **What counts as given** (130). A value that is given is written, also where it equals the default. No
  sign-in name is no value. A form passes only the fields the person set: the administration pages' briefs
  owe this, and no page exists yet.
- **Existing tests create a credential or a policy with no value and expect a change.** They must give a
  value or expect nothing written. Known places: `Model/DecisionSeventyFiveModelTests.cs` and
  `Model/FuzzRoundThreeModelTests.cs` among the model's tests, `Product/FuzzerFindingTests.cs` among the
  product's. That list came from a search for one-line calls only; search again, the generator of the
  fuzzer and the policy's equivalents included.
- **The payloads change** (130). Nothing has been released, so no old payload needs reading; say so in the
  code where a reader might expect it.
- **A seed and a restore carry registers with no HLC** (130). The session's check that a credential has not
  changed since sign-in compares against "none" too (data model, `Session`).
- **The limits the rules state are limits, not work:** under 128 the origin's embedding sets wait and hold
  pruning; under 131 a faulty change that does not name its source keeps its text in the log after a purge.
  No code closes either.
- **When a site other than the origin derives unasked** is open (128) and is not decided here.
- **Not in this package:** decision 122's behaviour (seed 104,362) and rule R-9, which are packages of their
  own.

## What `Semantics.cs` should say

The contract's own account of how a change is received is behind the rules. It is the specification-test
author's file.

- **"Every rejection is reported":** R-9 and G-3 join I-2, R-5 and D-7.
- **Step 3:** an unknown type or operation, a payload this build cannot read (a member it does not know, or
  a null where a value must be), or a purge of a removal version the receiver does not implement (D-9), is
  buffered as an unknown operation. A text that R-9 refuses is no such payload, nor is a publication or a set
  that contradicts itself.
- **Step 4:** a set that contradicts itself is rejected after step 2 of D-4 and before its step 3, so it
  never waits for its generation.
- **Step 5:** rejected as a fault are D-7's case 3; a publication with a text R-9 refuses, a chunk without
  the form of G-3, or chunks that do not give its hash; and a publication or a set that contradicts itself.
  The last two groups are judged before the three cases of D-7, so a replay with a damaged copy is rejected
  and not replayed. A second write stays R-5's.
- **New:** a change rejected at step 5 has a row in the log, and is acknowledged, pruned and served. One
  turned away at admission has none and is not served.

## Rules of the work

As in every package: the independence of product, model and fuzzer; no new package; every run under a hard
time limit; PostgreSQL only at `127.0.0.1` and only where the lead says; nothing sent outside; commit as you
go; hand back at a token limit.

## Done when

- C-167 to C-174 and C-149's addition have tests that pass against the model and against the product on
  SQLite and PostgreSQL, and their lines are gone from the pending list.
- The fuzzer's known finding of decision 134 is in the fixed set, and a hosted survey of a fresh range and
  the seeded faults, the new ones included, are clean or their findings recorded.
- The review's findings are answered, and the from-clean run is green.
