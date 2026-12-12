# P0-17, twentieth part: the fuzzer's nineteenth round, one seed of 600 never drawn

**State: merged (pull request 119).** Round eighteen closed with 2,400 histories on hosted runners
all clean at the combined head `005f8ae`. A fifth run at that head, of seeds no run had drawn, left
one. The lead traced it and ruled; the sentence is decision 82. The modeller (Opus, high) changed
the model. The product did not change.

## The survey

Run 48862732613, seeds 3760 to 4359: 600 histories, 599 clean, 599 compared to the end. Not clean:
4296, product against model at step 171, `Report.Alerts`.

So at that head 2,999 of 3,000 hosted histories are clean. Of seeds never drawn, about one in 45
was not clean at the first hosted survey, one in 75 at the third, one in 120 at the fourth and one
in 600 at this one.

## Seed 4296

The lead replayed it on Windows with a trace: the same step and the same place.

- B#5 is a restore of site B, adopted and not yet replaying. Its loaded rows hold the alert that A
  has not registered B, active in both worlds: the backup was taken while the alert stood.
- A deregisters B (step 170). B#5 pulls A (step 171), and both worlds answer that B is
  deregistered.
- The product's B#5 then shows no alert. The model's still shows the alert of "not registered".
  Neither shows the alert of the deregistration, since the instance is in maintenance.

K-4 said the alert "ends only at an answer credited to the peer's current incarnation". By that
letter the model was right: a refusal is credited to nobody.

## The ruling: for the product, with a sentence (decision 82)

The sentence came from decision 58 and was written against one case: a completed exchange with an
old instance of the peer, which would otherwise have ended the alert and left nothing. It did not
consider a refusal of another kind.

- The two refusals describe states of the peer's table that exclude each other: no row for the
  site, or a row that is deregistered. A site that shows both says of its peer two things of which
  one is false. In this seed the false one was the older: A had registered B and then deregistered
  it.
- K-4 already takes a refusal as deregistered at its word from any instance of the peer for the
  heavier consequence, the fence.
- What decision 58 protected is kept: a completed exchange with an old instance still does not end
  the alert.

K-4 now says the alert ends at an answer credited to the peer's current incarnation, and at an
exchange refused in another way, as deregistered or for a rule version, whichever instance of the
peer answers it.

Not chosen: a second record at the product, so that the alert of "not registered" outlives the
other refusal. It follows the old letter, and shows an operator a statement the peer has just
contradicted.

## Checked before the decision was merged

The sentence was first read from the product's code, so the fuzzer's engineer (Opus, high) built a
history for each case by hand and ran it against the product and the model as they were:

| Shape | Product | Model, before M84 |
|---|---|---|
| 1. A running site holds the alert; its peer registers and then deregisters it; the site pulls | the alert ends, the alert of the deregistration stands | both alerts |
| 2. Seed 4296's form, a restore in maintenance (and the seed reduced to 6 steps) | no alert | the alert stays |
| 3. The peer's build refuses the site's request for its rule version | the alert ends | the alert stays |
| 4a. The site's build is the newer one; the peer's current instance answers | the alert ends | the alert stays |
| 4b. The same, an old instance of the peer answers | the alert ends | the alert stays |
| 5. An old instance of the peer, whose rows hold the site deregistered, refuses; then the current instance refuses as not registered | the alert ends at the first and is back at the second | the alert stays throughout |
| 6. The control: a completed exchange with an old instance | the alert stays | the alert stays |

One reading of the lead's was corrected by them: that a refusal for the rule version would end the
alert only where the answer came from the peer's current instance. The check of rule
versions is made by both sides and the responder makes it first, so the refusal reaches the site as
a refusal whichever instance answers, and ends the alert (4b). The sentence and the modeller's
instructions were written from what the histories showed.

Three shapes could not be built as first asked (4b, 5 and 6 with the peer restored isolated and
left so: such an instance is out of reach). They were built with the peer restored rejoining, and
isolated and then enabled; both forms gave the same facts.

## The model: M84

The model's record of a refusal as not registered now ends:

- at an exchange refused as deregistered, at a running site and at one in maintenance, whichever
  instance answers;
- at an exchange refused for a rule version, whichever instance answers and whichever side finds
  it;
- at a restore's read-only call refused as deregistered: at the load, at a completion that asks
  again after a refused adoption, and at a completion's call for a pending mark;
- at a completed answer credited to the peer's current incarnation, as before.

A seed's call refused as deregistered is handled the same and cannot show: a seeded site starts a
fresh record for its exporter. The contract's sentence on the alert says what K-4 now says.

Seven tests, one for each of shapes 1, 2, 3, 4b and 5, one for a restore's read-only call, and the
control. Against the model as it was, the six that are not the control failed and the control
passed. Shape 4a cannot be reached by the model's own tests, for the reason above.

Not tested: the call of a completion that asks again after a refused adoption, and the call of a
completion for a pending mark. The lead moved one comment in the model back above its method after
the modeller had finished; no code changed in it.

## With the fix

On Windows, the fuzzer at `005f8ae` combined with the model's change in a scratch commit: seed 4296
clean and compared to the end, and five seeds of earlier rounds that turn on a refusal or on a
restore (1890, 2556, 2727, 3439, 3755) clean and compared to the end.

## Open after this round

- The hosted surveys have not run again with M84. They follow once the fuzzer's branch carries it.
- Owed before the gate, as after round eighteen: fixed histories and seeded faults for the items
  of decisions 78 to 81, and now for decision 82; then, at one commit, the fixed set within its
  time, the whole of the seeded faults, the planted tests and the mutant, and the long run.
- What round eighteen left for the gate 0 report stands.

## Independence

The modeller read nothing of the product's code, nor of the fuzzer, nor the engineer's histories:
its tests are built from the shapes as the lead described them. The lead read both sides before
ruling.

## Verification

Before the pull request, from a clean checkout of the branch: the locked restore, the build with
warnings as errors, the format check, the whole suite on SQLite, the specification and model tests
against the reference model, the guards, and the whole suite on PostgreSQL 19 in a throwaway
container. The figures are in the pull request.
