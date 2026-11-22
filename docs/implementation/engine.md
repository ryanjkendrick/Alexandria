# The harness engine

The engine (`tests/Alexandria.Simulation/Engine`) implements the simulation contract. It builds
worlds, moves clocks and bytes and chooses orders, all from the world's seed. Everything a rule
decides is asked of the product through one seam, the site host (`Hosting/ISiteHost.cs`).
`Product/ProductSite.cs` is the product's host; today every member throws
`SiteHostNotImplementedException`, which the engine turns into the contract's
`NotImplementedException`. Tests obtain the engine from `Simulations.Factory`; the variable
`ALEXANDRIA_TEST_PROVIDER` (`sqlite`, the default, or `postgres` from P0-19) chooses the database.

## The seam, member by member

`ISiteProduct` (no instance): `CreateHost` P0-8; `Model` P0-9, extended by each package that adds
a table; `DescribeSeed` and `FindText` in a seed P0-11; `FindText` in a database P0-13.

| `ISiteHost` member | Product procedure | Package |
|---|---|---|
| `Start`, `Stop` | the service on its database; T-5 judges the time at start | P0-8 |
| `Initialise` | first site: first incarnation, bootstrap administrator | P0-8 |
| `Write` | every `SiteWrite`: `ConfigurePeer` (register), `CreateProject`, `CreatePage`, `UpdatePage` | P0-8 |
| | the other domain handlers | P0-9 |
| | `AcceptSkew` P0-10; `Expunge` P0-13; `DeleteConversation`, `DismissConversationFlag` P0-14; derived-data writes P0-15; deregistration P0-16 | |
| `RunJob` | chunk collection and reconciler P0-15; retention and pruning | P0-16 |
| `SetBuild` | unknown types and removal versions P0-9; re-projection P0-12 | P0-9 |
| `OpenPull`, `PullChanges`, `PullChunkSets`, `Respond` | the exchange; extended for skew P0-10, fences and self-fencing P0-11, chunk sets P0-15, K-4 P0-16 | P0-9 |
| `ReceiveForged` | admission and judgement of a forged change; above a fence P0-11 | P0-9 |
| `RestoreBackup`, `EnableReplication`, `CompleteRestore`, `ExportSeed`, `LoadSeed` | adoption, pruned-history check, high-water mark, open check, seed | P0-11 |
| `State` | registers P0-9; projections P0-12 | P0-9 |
| `RecomputedProjections`, `Derived`, `Removals` | P0-12, P0-15, P0-13 | |
| `Replication` | clocks and mode P0-8; cursors, buffer, peers P0-9; incarnations P0-11 | P0-8 |
| `Log`, `Report` | rows P0-8, dispositions P0-9, forms P0-13; alerts from P0-8 on | P0-8 |

**Building a world needs more than P0-8's own rules.** It calls `Start`, `Initialise`,
`Write(ConfigurePeer)` at both sites, `ExportSeed`, `LoadSeed`, `CompleteRestore`, `Respond` if
the load calls the peer, and `Replication` (every request checks the peer's mode). Every pull reads
`Replication` at both ends, and `Settle` the peers too. So P0-8 must ship minimal seed, adoption
and observation members, or no two-site test runs before P0-11. Its brief should say which.

A host receives a `SiteHostContext`: its `SiteRef` and site identifier, the directory of site
names, its `SiteDatabase` (provider name and connection string, no EF Core type), its machine's
sources (`TimeProvider`, `IMonotonicClock`, `IClockSynchronisation`, `IIdentifierSource`,
`IRandomSource`), its build, the settings and `IInterleaving`. What crosses between instances is
bytes (`ExchangeMessage`, `SeedFile`) or the contract's immutable values. The reference model of
P0-7 implements the same seam with a provider of its own whose "database" is a key to its store.

## Delivery

A pull is conducted by the engine. `OpenPull` sends the handshake over the channel, evaluates the
answer and returns the puller's selection, each stream with what it holds and how far it takes it.
The engine then narrows and orders: `Everything` in the puller's order, `Through` and `InOrder`
stream by stream up to the named changes, `Batch` as one fetch, `RandomOrder` one batch at a time
from a stream drawn from the selection's seed. Each `PullChanges` asks for and applies one batch of
one stream. `DeliverTwice` calls it again with a channel that replays the recorded answers.
`StopAfterApplying` goes with the first fetch; the host rolls back and the engine stops it.
Then `PullChunkSets`. A channel checks reachability at every request: link up, both running, the
peer neither in maintenance nor opened isolated.

## Races

**What the product must provide.** On a provider with one writer (SQLite) two actions are run one
at a time, switching only where the host yields:

1. The host awaits `context.Interleaving.Yield()` immediately before beginning each database
   transaction at its instance. Recommended: the product site host registers an EF Core
   `DbTransactionInterceptor` on the instance's `DbContext` whose `TransactionStarting` awaits it
   (blocking in the synchronous variant). The product's only part is to accept interceptors, or a
   callback that configures its `DbContext` options, from its composition root.
2. An action holds no open transaction when it yields: no transaction is kept open across a
   channel request or while a transaction at another instance begins. A breach shows as a SQLite
   lock timeout, not a hang.
3. Every write is in a transaction (`SaveChanges` is one). Work outside one is no yield point.
4. One action's work never runs in parallel: the action is found from its asynchronous flow.

In production there is no interceptor. On PostgreSQL (P0-19) `Yield` returns at once and the two
actions run on two threads; no test changes. Without any cooperation a race still runs, but only
in its two whole orders, which is what C-117 says SQLite can show.

**How it interleaves.** Both actions start parked. At every moment where the running action has
parked or ended, the scheduler picks among the parked ones with SplitMix64 seeded by the
repetition's seed. The schedule names the action given each turn (`F S S F`): an action's first
turn runs it to its first transaction, each later turn commits one transaction. Repetition 0 uses
`RaceSpec.Seed`; each next seed is derived from the one before.

**Limits.** Interleaving is at transaction starts only. Choices are random, not an enumeration, so
a hundred repetitions need not cover every order. Repetitions share the world, so a repetition
replayed alone runs the same schedule on a world without the earlier repetitions' effects, and its
`Prepare` receives 0. A race that stops an instance the other action is using is left to the host.

## Reproducing a failing run

A world is a function of `WorldSpec.Seed` and the test's actions: run the test again. For a race,
take `RaceRun.Seed` of the failing repetition and set `RaceSpec.Seed` to it with
`Repetitions = 1`; `RaceRun.Schedule` shows the turns. `RandomOrder` carries its own seed. Site and
boot identifiers come from the world's seed, and each instance's identifiers and chance from the
world's seed, its site name and its instance number. `SimulatedWorld.Trace` lists every action,
outcome, batch and schedule, formatted without culture.
