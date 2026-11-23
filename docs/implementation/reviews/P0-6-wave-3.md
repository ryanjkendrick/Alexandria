# P0-6, third wave of specification tests: review record

**State: in progress.** The tests of the groups of P0-14 (redaction and conversations), P0-15
(derived data) and P0-16 (retention), each written by its own author (Opus, high) from the
documents and the frozen contract. This file is the lead's working record until the wave merges.

## Group P0-14: redaction and conversations

Commit `126834b` on `feature/p0-6-spec-p0-14`. Three files, 25 test methods, for the twelve cases
of the group and the rules beyond them. From a clean state every check passes; 292 tests are
skipped as pending and nothing else is skipped. Eight cases can pass at P0-14; C-080 and C-093
need a citation (P0-15), and C-091 and C-105 need a retention purge (P0-16).

Left to later phases, as the cases' phase cells say: the release of a seed-export pin (C-065),
the condemnation of blobs (C-091), cancelling an answer that is being generated (C-082), and the
assistant's own pipeline (C-105).

Where the author left the coverage sketch: C-053 is tested as a message stored before the
revision it drew on, with prompt sources and not a citation, so that it passes at P0-14 (the
sketch's first half, a requested parent, is on C-032 already); the case's own test of C-093 is
written, since the test an earlier group had attached to it is a clause of C-053; C-081's refused
dismissal uses a conversation that is not flagged; C-091 runs both HLC orders.

### Readings the author had to choose, and the lead's rulings

| No. | Open point | Ruling |
|-----|------------|--------|
| 1 | A message written locally after its source was expunged. X-2 says it is stored as X-5 and X-7 require; the contract's summary of a refusal says a purged purge reference refuses the write. | It commits and is stored redacted. X-2 has two kinds of purge reference: the sources and citations of a message change what the write stores; only the project a page or document is created in or moved into refuses the write. The contract's summary of a refusal names neither kind and is to say "of the second kind". |
| 2 | Whether a message depends on its prompt sources. | It does not: D-1 names only its conversation. |
| 3 | A restored site that receives a message's redacted change before the purge. | It stores the message redacted, with no content: X-7 says a site sent the change stores the redacted message. |
| 4 | What a redacted change keeps. | Everything but its payload: actor, dependencies, blob hashes, scope and identity. |
| 5 | The actor of a retention purge. | The jobs principal. |
| 6 | What the period of a request to purge a principal's conversations selects. | A conversation falls within the period when one of its messages was written in it. The tests separate conversations by ten days, so they hold under any reading; X-8 will say so. |
| 7 | A delete or a restore that names a conversation. | Refused as invalid: a conversation has no deleted state. |
| 8 | Whether a message's prompt sources include those of earlier messages in its conversation. | Not relied on: every message that must stay whole is in a conversation of its own. |
| 9 | The order within a race whose two orders end in the same state. | Classified by HLC, the purging site's clock being set ahead; accepted. |
| 10 | A retention run that finds its peer not current during a pull and purges nothing. | Accepted as an outcome; the end state is asserted after a last run. |

Not written here: that retention never purges a conversation, which needs P0-16 and belongs on
C-096 in that group.

### Adversarial review

Verdict: freeze as it stands. The reviewer was told of the two frozen tests the reference model
had found wrong and looked for the same kind of fault, a setup whose premise the rules as they now
stand undo: it compared the rules and the contract on develop with the branch's older copies and
went through each change (a seed registers its exporter; a second registration is refused; the
guard at an adoption; writes into a deleted project; forgeries) against every setup, and none
bites. It walked the request to purge a principal's conversations with its flags, the restored
site of C-079, the exact equalities of C-053 and C-065, and all six races, and found the
classification of a race by HLC sound under T-2, T-3 and the skew bound.

No finding in the tests. Three things for the documents, none of which changes a test:

- The contract's summary of a refusal as purged says "among its purge references", which read
  literally refuses a message that drew on a purged source. X-2 and the message action's own
  comment say otherwise. The three places are to say "of the second kind".
- X-7 calls a redaction a state each site derives from the message and the purge set. A restored
  site can receive a change already in redacted form before the purge; X-7 is to add that case.
- X-8 does not say what a request's period selects; ruling 6 above settles it.

Merged as pull request 28.

## Group P0-15: derived data

Commit `9dca9e7` on `feature/p0-6-spec-p0-15`. Seven files (one of shared setup), 39 test methods,
for the eighteen cases of the group and the rules beyond them; none thinned. From a clean state
every check passes; 307 tests are skipped as pending and nothing else is skipped. Every test
first passes at P0-15 but the test of C-036, which prunes a change log (P0-16).

Left to later phases, as the phase cells say: the reconciler's real job and its backlog (C-063,
C-073), the chunk-set procedure over the real protocol (C-072), vector search (C-074), that a
vector blob is not kept (C-087), and that the router never sends a restricted project's text to a
disallowed profile (C-107).

Where the author left the coverage sketch: in C-063 the origin never embeds before it stops
serving the space, or its peer would have nothing to wait for; C-036 uses two sources; the seed
variant of C-106 makes the exporter collect the older generation's chunks before it exports, so
that what the seed lacks is certain and not assumed; C-076 warms a second space, so that step 3
is shown per space; C-107 asserts that no vector is left after the reconciler and not what a job
reports removing; C-112's two arrival orders use a restored observer.

### Readings the author had to choose, and the lead's rulings

| No. | Open point | Ruling |
|-----|------------|--------|
| 1 | Which site raises the alert of G-3 when two generations differ. Asserted only at the site whose text lost. | As the author read it, subject to the review. |
| 2 | Which site raises the alert of G-8 when no site holds chunks with the recorded hash. Asserted at both, after each derived a differing text and asked its peer. | As the author read it, subject to the review. |
| 3 | Whether a peer queues a source at once when its origin stops serving the space (G-7). The tests let the grace period pass, exchange, then run the reconciler, and so cannot tell a reconciler that reads the site's row from one that only waits. | Accepted with that weakness noted. |
| 4 | When a superseded generation stops being active (G-6). | From the moment its revision is superseded, as the data model says. |
| 5 | Which job removes a generation's vectors once a newer one is embedded. | Not fixed; the tests assert after both jobs. |
| 6 | Whether a seed carries chunks. | It does: the chunks and vectors of current sources, the lexically active generation of each, as the data model says. Two tests rest on it (see the review). |
| 7 | After C-073, the origin keeps its own vectors and its peer keeps those it computed itself for the same chunks: the origin's set was discarded at the peer and is never sent again, so G-4 never reconciles them. The contract says vectors both sites hold have one origin. | G-4 decides between sets that meet at one site; it is not a claim across sites. A site's vectors are what it indexed (R-7), and what converges is selection. After that history the two sites hold different vectors for the same chunks, and that is correct. The contract's comment that says otherwise, and G-4, are to be corrected. Making vectors converge would need the peer to fetch the origin's set before it embeds, as G-8 does for chunks: a mechanism, not a ruling. |

The contract cannot name the generation or source of an embedding set in its view, and a test
cannot compute an output hash; the tests tell sets apart by the hash a publication returns and
by coordinates.

### Adversarial review

Verdict: freeze after two small changes. No test would fail on a correct engine. Every "which
publication wins" test separates the origin of the source from first arrival, lowest identifier
and latest HLC, in both orders of the site identifiers and both arrival orders; for every
discarded set the step asserted is right against D-4's order and no earlier step could have
discarded it in that setup; the shared setup file is correct. The reviewer checked each setup
against the rule changes made since the branch was cut, and none bites.

| Finding | Ruling or fix |
|---------|---------------|
| **M1.** Two tests assert a set applied after one pull at a seeded site, which holds only if the seed carried the chunks; ruling 6 had said that was not relied on. | The ruling is replaced: a seed carries them, as the data model says. The tests stand and say so. |
| **M2.** A reconciler that never waits for the origin passes every test: each asserts that the peer queues the source after the grace period, none that it does not before. | One assertion added to the test of C-073. |
| **Low.** Two helpers that assert without saying so; rule tests named without their case. | Renamed. |

Reading 3 stays a weakness: G-7 calls the site's row a hint and never says what reading it
changes, so no test can tell a reconciler that reads it from one that waits out the period.
Not caught by any test: a waiting set judged again when a generation of its source is collected
(only publication is tested); G-4's tie by lowest site identifier, which two sites cannot build.

**Second pass.** Commit `98731e3`: the assertion that the peer's reconciler does not queue the
source before the grace period, with the reasons nothing else could queue it then; the renames;
the comments that state the two rulings. Read by the lead; names and one assertion only. Merged
as pull request 31, with G-4 and the contract's comment on derived state corrected to the ruling
on reading 7.

## The five cases added after the second wave

Commit `72d5bcd` on `feature/p0-6-spec-new-cases`, by the author of the P0-11 group. Three new
files, eleven test methods: C-125 and C-129 in the folder of P0-8, and C-126, C-127 and C-130 in
that of P0-11.

**Two of these cases run for real.** P0-8 is merged, so the tests of C-125 (the guard at a seed's
adoption) and C-129 (a clock set back and put right) ran against the product: all thirteen rows
pass, the two cases are not on the pending list, and no dispute arose. From a clean state 395
tests ran and 252 are pending. C-126, C-127 and C-130 are pending until P0-11.

| No. | Reading the author chose | Ruling |
|-----|--------------------------|--------|
| 1 | A seeded instance takes the operating system's flag from its site's spec, not from the machine it replaces. | Subject to the review. |
| 2 | C-125's seeds stop before their replay, since a replay is an exchange, and open at once because the exporter wrote nothing since the export. | Subject to the review. |
| 3 | A refused adoption is shown through the report, the open check, the log and a refused write; the step's name is not asserted, and the replication observation is not used, since the harness throws for an instance with no incarnation. | As instructed. |
| 4 | The losing creation of C-127, arriving second, is recorded as superseded. | Subject to the review. |
| 5 | That C-125's exporter appears as a peer is not asserted: it is K-4, which C-128 covers. | Accepted. |

Left out: that a corroboration by an exchange later in the boot does not move the guard's second
reference, and corroboration by a later pull, both of which need the exchange (P0-9) and belong
on C-119; the variant of C-127 at a seeded site.

**Adversarial review**, by the reviewer of P0-8. It built twelve mutants of the product's clock
code in a scratch copy and ran the tests of C-125, C-129, C-003 and C-005 against each. Verdict:
C-126, C-127 and C-130 freeze as they are; C-125 and C-129 after one added row each. Every reading
of the author holds.

| Wrong engine | Caught? |
|--------------|---------|
| C-129: the last-HLC reference only; the boot reference only; the stricter of the two; the boot reference not carried forward | Yes |
| C-129: the last-HLC reference **not carried forward** by elapsed time | **No**, by no test of C-129, C-003 or C-005: wherever time passes, the boot reference alone accepts. One elapse added to the third test catches it. |
| C-125: judged as a site with no peer; the answer's clock ignored; the exporter's clock compared with the seed's HLC; the bound strict, too generous, or checked one way; the adoption written and then refused | Yes |
| C-125: judged against **the export time** and not the last HLC the loaded rows hold | **No**: in every row the exporter writes and exports at once. One row added, and the theory renamed, since its name stated the wrong criterion. |

Also: a row of C-127 held only because the skew bound is inclusive, and is moved off the bound;
the sketch of C-125 kept the flag of the replaced machine, where the contract gives a new instance
the flag of its site's spec; and the row of C-125 in the rules said "after its export", which is
corrected to the last HLC the loaded rows hold.

**What the review found in the product**, for the packages that follow:

- The guard reads its first reference from the site's clock, stamped or observed, paired with the
  reading of the site's own last stamp. The moment P0-9's apply records an observed HLC, a received
  HLC becomes the first reference, against T-5 as it now reads. P0-9 keeps "the last HLC the site
  itself stamped" apart; its engineer has been told.
- An adoption is judged against the seed's clock merged with the peer's adoption HLCs, which is
  more lenient than "the last HLC its loaded rows hold" whenever the peer's are higher. No test
  shows it. Carried to P0-11.

**Tests added from this review**, on C-119 (T-5, a case of P0-9), since each needs an exchange:
that a received change does not move the guard's first reference; that a change applied while a
time awaits corroboration is no evidence; that a corroboration by an exchange does not move the
second reference; and corroboration of an awaited time by a later exchange, on either side.
