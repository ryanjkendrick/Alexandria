# P0-6, shared support: review record

The helpers and the nine example tests that every specification-test author builds on, by the
author of the simulation contract (Opus, high). Reviewed by the reviewer of the contract (Opus,
xhigh), who tried each shorthand of the coverage file against the entries that use it. Everything
here is under a `Spec` directory and is frozen from its merge.

| Finding | What was done |
|---------|---------------|
| **H1. The helper that reads a delivered change returned its release from the buffer ahead of its arrival.** A change buffered and released within one exchange, as in C-024, C-032, C-035 and C-076, would have read as applied where the test asserts buffered, and a correct engine would have failed the test. | It returns the arrival, and the release only when the change did not arrive in that exchange. The release has a helper of its own. A delivered change carries no set of missing dependencies and the contract is frozen, so the legend says how to assert one: split the pull. |
| **H2. The convergence helpers compared the first instance of each site when none was named.** After a restore or seed that is a stopped instance against a live peer; about twenty cases restore or seed. Naming one instance compared nothing and passed. | The instances are named, at least two, by the helpers' signatures. A default of the newest open instance was rejected: it would pick the fenced loser of a restore and so decide what the test should state. |
| **M1.** A helper read a stream's head from the log, which pruning empties. | Removed. The legend says where a head is read from. |
| **M2.** The seed helper exported at the moment it seeded, so a seed taken earlier could not be loaded later. | Export and load are separate helpers as well. |
| **M3.** The helper that completes a restore promised that one pull reaches the high-water mark. | Its documentation states when that holds. |
| **Low.** Shorthands with no named helper; an asserting helper that also settles; a text check that passed with no running instance; an unstable order in a printed difference. | Each fixed. |

The reviewer judged all nine examples correct for their cases as the documents stand, passable by
a correct engine, and good patterns to copy. It asked for no further pass.

One note for whoever reads the library later: the factory the helper unit tests use is internal to
the test project, and the specification tests are in the same project, so nothing but review
keeps a specification test from using it. It builds a world over the simulation in which nothing
is implemented, so a test that used it could not pass.
