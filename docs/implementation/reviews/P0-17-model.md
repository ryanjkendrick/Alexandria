# P0-17, first part: the reference model brought to the rules

**State: merged (pull request 56).** Before the fuzzer compares the product with the reference
model, the model had to follow the rules as they stand after the spine. By the modeller of P0-7
(Sonnet, high), who read no production code; the product's side by the engineer of P0-16 (Opus,
xhigh). The rulings below are decision 46, in pull request 55.

## Why

The rules changed in every package from P0-9 to P0-16 (decisions 34 to 45), and no frozen
specification test tells the old readings from the new: the model passed all 690 while it
drifted. Two alert kinds were owed to the contract (dispute 5).

## What the modeller did

It read the model against the rules function by function and listed twenty-one departures
before changing anything, then built each from the rule text:

- **Identity and clocks:** a directory principal created again under another name is an update
  (N-2); deferred changes are released by stream in sequence order (T-4, D-7); the override is
  refused where nothing is deferred and allowed on an instance that is replaying (T-6); no
  stored reading exceeds the stored counter (K-2).
- **Incarnations and restore:** a batch stops at a change above a fence, and the cursor passes a
  reused coordinate (D-5, I-2); adoption takes only this site's own adoption times (I-6); the
  high-water mark is a head and never a fence (I-7); a refused adoption is tried again when the
  load is completed.
- **Purge and redaction:** stubs are left out of membership and live content (P-6); the replay
  of a redacted creation onto a row held whole redacts it and is recorded as applied (D-7, X-7);
  a message whose change waits as unknown is left as it arrived (D-9); the purge of a revision
  whose row and changes are gone is built from the record of its removal (X-6); an expunge that
  stops part-way keeps and reports what it committed (X-7).
- **Derived data:** a set waiting under step 9 does not hold the watermark (D-4, D-5); only
  served spaces count, and grace and timeout run on running time (G-5 to G-8).
- **Retention:** freshness on both clocks, a completed pull and whose pull counts (X-3); the
  acknowledgement by a site of its own stream, and every report tied to both incarnations
  (K-1); pruning by prefix with what it keeps; no batch across a gap and the replay that stops
  at pruned history (I-7); the bound of D-10 from when a change began to wait, a purge deferred
  for skew, a seeded site's redacted message.
- **Missed by the read and found from its own report:** the model had never removed activity
  audit events (K-3 b). Built, with the two-year period of the security design on both clocks.

**The contract** gained two alert kinds, `RedactionWithoutExpunge` and `RowKeptForEmbeddingSet`,
and a sentence on the retention job's removal of activity audit events, on which it had been
silent. Nothing else in it changed.

**Tests:** 29, in `tests/Alexandria.Replication.Tests/Model/`, written through the contract so
that they run against either implementation, each named for its rule. They are not attached to
cases.

## The product run against them

The lead ran the model's tests against the product; the engineer mapped the two alert kinds
through the adapter. The two implementations, written apart from the rule text, agreed on all
but three points:

| No. | Difference | Ruling |
|-----|------------|--------|
| 1 | The model pruned the change log at a restoring site that had not opened; the product prunes nothing in maintenance. The rules said neither. | The product. K-1: a site in maintenance prunes nothing, as it purges nothing by retention and removes no audit event. The model and its test changed. |
| 2 | The redaction's alert: the model named the prompt sources and, at a seeded site, nothing that said which message; the product named the message, its sources and the pages or documents they belong to. | Neither. It names the message and its prompt sources as the message names them. Both changed. |
| 3 | The alert for a kept row: the product named the set among the subjects as well as its source. | The contract: the sets are the changes, their sources the subjects. The product changed. |

After these, all 29 pass against both. One test of the product was added: a site in maintenance
prunes nothing, purges nothing and removes no audit event, each guard shown to fail it.

## What the contract cannot express

Listed by the modeller, for the fuzzer's brief: a payload or member a build cannot read (D-9);
a cut-over waiting for chunks (G-8); completing a restore with a peer that answers only later;
a request from a build that names no reporting incarnation; where a stream is served from; the
fields of the record of a removed row; an expunge stopped between its steps other than by a
race; the configured period for audit events, which is fixed at its default.

## Left open

- **Readings the modeller chose where the rules do not say,** all agreeing with the product so
  far as the tests reach: a request starting exactly at the lowest row held is served; one
  audit event for an expunge, not one for each purge; a row recorded as rejected is neither
  served nor counted in where a stream is served from; audit events are removed in the last
  step of the retention job, so a job that stops earlier removes none.
- **Departures fixed with no test,** because the contract cannot show them or the setup was not
  reached: the record of a rejection above a fence; the mark that is never a fence; stubs left
  out of membership; the redacted replay onto a row held whole; the arithmetic of time spent
  buffered for another reason; the order deferred changes are released in; served spaces and
  the running-time grace. The fuzzer's comparison is what covers these.
- No adversarial review was made of the model: its check is the agreement above, and the
  fuzzer.

## As merged

Verified by the lead from a clean state: restore in locked mode, build with warnings as errors,
the format check, the whole suite against the product (1495 tests ran, none pending), the
pull-request guard, and the specification and model tests against the reference model (719).
