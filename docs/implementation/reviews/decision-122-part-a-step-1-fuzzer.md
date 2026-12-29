# Review of the fuzzer's part of step 1 of part A of decision 122

> **What became of this review.** One short reading by the adversarial reviewer of `ef71401..911b1e2`: the harness's
> own count of the pruned changes that a registration again acknowledges, the allowances for a model that is ahead of
> the product, and the document. It can merge as it stands. The harness's count is wrong in three histories (F1 to
> F3), each time against a model that is right by K-4. They raise false alarms and hide nothing, but they should be
> mended before step 2 gives the same count to the product. The rest is small. Nothing is mended here.
>
> **Afterwards, in the same pull request.** The fuzzer's engineer checked F1 to F3 against the rules, agreed, and
> mended all three, each with a history that failed before the mend and is clean after it, and with its opposite
> case. F6 is narrowed to ten named differences, and F7's words agree in code and document. F4 and F5 stand by name
> in the fuzzer's document under what step 2 has to do.

Read against K-1, K-4, P-9 and I-7, cases C-157, C-165 and C-195, and rows 122, 126 and 152 of the ledger. Eight
histories, a race and three drawn seeds were run in a test file of the reviewer's own, which is taken out again.
SQLite only.

## In short

| Part | Word |
| --- | --- |
| The count (`RegisteredAgain`) | The rules' and not the model's. Wrong in F1, F2 and F3, and in a race that only a hand can write (F4) |
| The allowances | No fault of the product gets past them, but for one step of one known finding (F6). The model's shown log starts are held by nothing in a drawn seed (F5) |
| The literals | Those of `m73`, `c142`, `k1-holder` and `s101596` are right, counted by hand |
| The search for step 2 | Finds every allowance, if the right words are searched for (F7) |

**Before the hosted survey is read:** a finding "a registration again without the number of pruned changes is not
refused with the harness's count", or "a refusal of a registration again gives another number", may be the harness's
fault. Look for F1 to F3 in the seed before the model is asked to change.

## The count

### F1. An acknowledgement given before the site held the peer's row is never counted, though the row has come since

- **Where:** `RegisteredAgain.Reported`. It keeps who gave the report only if the responder knows the puller's
  incarnation as current at that moment.
- **The history:** A creates a project; B pulls A twice; A pulls B, which brings the row of B's site; A deregisters B;
  91 days; A prunes; A registers B.
- **What I saw:** the harness counts 9, the model refuses with 1. A's peer row shows B's acknowledgement at 8, on both
  sides. The run has 15 findings, and its convergence point cannot register B.
- **Who is right:** the model. K-4 looks at whether the site holds the row when the request is judged: "it counts for
  nothing where the instance that gave it is no longer the peer's current one as this site knows it, nor at a site
  that holds no row of the peer's site". Here the giver is current and the row is held. Without the pull that brings
  the row both count 9, which is right too.
- **Can a drawn seed meet it?** Yes, seldom. Every history settles at its third step, so it takes a world that begins
  unregistered (one in ten), and no further pull by B in between.
- **What to do:** keep the giver also where the responder knows no current incarnation of the puller's site. `Pruned`
  asks the rest when it counts.
- **How sure:** certain, run. With that change both sides count 1 and the history is clean.

### F2. A request refused for the rule version is taken for a report

- **Where:** the same method. It leaves out three results and not `RefusedRuleVersion`.
- **The history:** the two settle; B is backed up and restored while the link is down, and opens degraded; A pulls B#2
  and so knows it as current; A's build asks for rule version 9; B#2 pulls A and is refused; A deregisters B; 91 days;
  A prunes; A registers B.
- **What I saw:** the harness counts 1, the model refuses with 9.
- **Who is right:** the model. By P-9 a refused request records the peer's rule versions "and nothing else of what it
  reports". The acknowledgement in A's row is B#1's, and B#1 is no longer current.
- **Mind the other refusal:** where the puller refuses the answer, the result is the same word, and the responder has
  recorded the report. I ran that too: 1 is right there. So leaving the result out as a whole would be wrong. The
  responder refused where the puller's version is below the responder's minimum, and both instances show their rules.
- **Can a drawn seed meet it?** Yes, seldom: the builds that refuse are drawn (`Rules:2:2`).
- **How sure:** certain, run both ways.

### F3. A rejected change at the bottom of a retired stream is counted as pruned

- **Where:** `RegisteredAgain.Pruned`, the filter `Disposition is not { Kind: Rejected }` on the rows held.
- **The history:** A's eleventh change is one that B rejects. A is restored from a backup that holds the first ten,
  and gets the eleventh from B a month later. A#2 deregisters B, and prunes when the ten are old enough and the
  eleventh is not. A#2 registers B.
- **What I saw:** the harness counts 3, the model refuses with 2: the two changes of the adoption.
- **Who is right:** the model. A change that was admitted and then rejected is "a change of its stream as any other"
  (decision 126; C-167 has one as the lowest row held). It is still held, so the log start is 10, which B has
  acknowledged.
- **Can a drawn seed meet it?** I do not know. I made the rejected change with `ForgeInLogStep`, which no generator
  draws.
- **What to do:** take the filter out. The forged rows it is there for lie above what the site has received, and the
  next clause (`s <= received`) leaves those out already.
- **How sure:** certain, run.

**The three changes tried together:** my eight histories are clean, and so are the 35 fixed histories that state a
number or hold a forged change, each with the numbers it states. Of the drawn seeds I ran only 108,407 with them, and
it is clean.

### F4. A race of a pull and a registration is counted in the order they are written

- **Where:** `Oracle`, after a race: `After(first)`, then `After(second)`, whatever order they ran in.
- **What I saw:** B's pull beside A's registration of B, the pull written first. In three of eight seeds the
  registration ran first and the pull's report was kept by A; the harness then clears it. At the next registration it
  counts 11 and the model 3.
- **Why it is small:** the generator draws no race with a registration, and no fixed history has one.
- **What to do:** a sentence at the call, or give the two in the order they committed.

### What is right in the count

Each stream has its own floor of zero, so an acknowledgement above one stream's start takes nothing from another. The
retired streams are counted, and a stream never acknowledged is counted from its first change. A giver that is no
longer current counts for nothing, and neither does any giver where the row is not held. Which incarnation of the site
recorded the acknowledgement plays no part, and a backup carries what the harness keeps. A pull that ends in
`GoneBack` is rightly taken for a report: it is the puller that stopped, and its request had arrived (by reading). I
suspected one thing more and was wrong: a forged change is never the first pruned of the stream a site writes under,
since pruning takes a stream from its start.

It is a third reading and not the model's: it takes a retired stream's start from the rows held, and F1 to F3 are all
places where it departs from the model. The correction after seed 108,407 is right, by reading.

## The allowances

### F5. In a drawn seed nothing compares the log starts that the model shows

- **What I saw:** I made the model show every log start five too high, at every instance, in seeds 104,100, 104,101
  and 108,407 (120 steps drawn). All three were compared to the end and found nothing.
- **What holds them:** the stated facts, in two fixed histories; the specification tests; and, for the site's own
  streams, the number at a registration again. That last one holds what the model keeps and not what it shows.
- **What to do:** nothing need be done for the merge. If a cheap net is wanted, `Pruned` already works out the start
  of each own stream and could hold the shown sequence to it. In step 2 the allowance has to go at the start of the
  work and not at its end: a product that forgets every log start at one instance, a seeded one for example, is
  excused by it.

### F6. One step of the known finding 105,422 excuses every difference

- **Where:** `KnownFindingTests`, `f.Comparison == "product-model" && f.Step == known.Parted?.Step`.
- **What it lets through:** any difference of the two at step 61 of that history, in any field. The facts hold the
  instances and one alert, and nothing of the rows. By reading, not run.
- **What to do:** nothing if step 2 is near. Otherwise state the signatures of that step, as for the rest.

I found no other way past an allowance. A product that shows one log start of two is compared, since the line that
says "none" is then not there. The pruned number is excused only as the product's null against a number, and the kind
of the refusal and the number of purges stay compared. The alert of `s100403` is excused as one exact line in one
history.

## What a drawn seed no longer shows

- **Three of 53 seeds are compared only until the model stops, refuses or raises an alert where the product does
  not.** If the survey is like the sample, that is about 34 seeds of 600. This is the larger loss of this step. The
  document names the three, and not what they mean for the survey. Each such seed has to be read: "the product has not
  built it yet" is a likely answer, and it is also where a fault of the product's own would be filed by mistake.
- **A wrong number is never drawn.** The harness always gives the right one. One too high, one too low, and one of the
  two numbers without the other are for the histories of step 2.
- **The product's answer to a request without the number** is not looked at until step 2. The document says so.
- The first request, made of the model alone, disturbs nothing that I could see: the histories that make it are clean
  to the end, clocks and identifiers included.

## The search for step 2

### F7. Two checks do not say what the document says every allowance says

- "Every one of them, in the code and here, says 'Taken out by: decision 122, part A, step 2'". The two checks made of
  the model alone say "Held of both by" and "Asked of both by". Search for `decision 122, part A, step 2` alone: it
  finds every allowance and both checks.
- That search does not find these, which step 2 makes untrue or idle: the comment "The product keeps no log start yet"
  at `i10-no-identifier` in `FixedSeedTests.cs`; the row of that history and the bracket "(The model has the rule
  since decision 122 …)" in `fuzzer.md`, which say "step 2 of" part A; the two uses of `Ahead`, which the compiler
  finds once the type goes; and `KnownDisagreement.WhereProduct`, which nothing else uses.
- `LogStartAllowanceTests` says of the whole class that it is taken out. The document says that the test of a wrong
  number stays. Say it at that test, or it goes with the rest.

## The literals, by hand

| History | Count | Right? |
| --- | --- | --- |
| `m73`, step 43 | A's start 7, the deregistration 1, the adoption of the first restore 2; B never pulled; the second restore's own two are not pruned | 10, yes |
| `c142-retired-instance-pruned-its-own-stream`, step 15 | B#1's stream pruned to 4, of which A acknowledged 3; B#2's own stream pruned to 4 (adoption 2, projects 2), none acknowledged | 5, yes |
| `k1-holder-pruned-past-the-cursor`, the convergence point | B's start 3 and the deregistration; A never pulled | 4, yes |
| `s101596-lost-at-a-put-back-not-pruned`, step 11 | B's start 3, acknowledged at the settling; the deregistration | 1, yes |

## Not looked at

- The 53 seeds and the seeded faults were not run again, nor was the project's whole suite.
- The literals of `d142`, `s100477`, `s101245` and `s103347` were run, with the three changes in, and not counted by
  hand. The one in `PlantTests` was neither run nor counted.
- How often a drawn seed meets F1, F2 or F3; what I say of it is from reading the generator. By the document nine of
  the 53 seeds meet the count, and none of them shows one of the three.
- PostgreSQL. The count reads only what the contract shows, so I expect no difference.
