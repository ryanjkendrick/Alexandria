# The counter load tool

Every write at a site passes through one exclusion, under which it takes its sequences and its HLC
(rules T-1 and T-2). [The design](../architecture/multi-site-replication.md#sequence-and-hlc-allocation)
gives that exclusion a budget and a fallback, and says the choice between them is made on numbers from
PostgreSQL: **a sustained 200 stamped commits a second with a 99th-percentile wait for the counter
under 50 milliseconds, with `synchronous_commit` on**, and a fault test in which a holder of the
counter is frozen and writes resume within the timeouts the design names. If the target is missed, the
fallback is a single committer.

`tools/counter-load` is the console program that takes those numbers. It drives the product's own
writes through either mechanism of `ISequenceAllocator`, the row lock or the single committer, and
reports the rate, the waits and a verdict against the target; and in its fault mode it freezes a
holder and reports how long writes were stopped. The numbers that decide are the owner's, from the
intended database host. A run anywhere else shows that the tool works and gives a first reading.

## What it measures, and what it does not

It measures **the product's write path on a PostgreSQL server**, as the product makes it: it
initialises a site in a database of its own through `SiteService.Initialise`, then issues local writes
through `SiteService`. Two shapes of write, in a ratio the caller chooses:

- **small**: an audit event. One change, one row, and nothing written before the exclusion.
- **bulky**: the publication of a generation with its chunks (`PublishGeneration`), which writes one
  change whose payload and rows hold every chunk of text. The design wants this write to put its chunk
  rows in `Prepare`, before the counter is taken. **The product does not do that today**: no write
  overrides `Prepare`, so the chunk rows are written under the exclusion. The bulky shape measures what
  the product does.

The waits are measured by a decorator that the tool puts around the store's allocator. The product has
no hook for measuring and was given none.

It does **not** measure: a real mix of the product's writes (the two shapes stand for the cheapest
and one of the dearest); the web tier, authentication or the network between the product and its
users; replication (nothing pulls); a server under other load; a database in a different place than
the tool unless the tool is run there (see "Running it on another host").

## How the wait for the counter is defined

The wait is, for each write:

> the time from the write's scheduled time, to the start of its part under the exclusion, less the
> time spent in its own `Prepare`.

It is measured by wrapping each transaction as it passes the allocator. A second figure, **from
handing over**, starts at the moment the allocator was given the transaction and is reported beside it,
so that a tool that was late issuing a write shows. The figure the verdict uses is the first, **from
the scheduled time**.

What it includes, and it is **not all waiting**:

- **Row lock**: waiting for a pooled connection, the round trip that begins the transaction, saving
  what `Prepare` wrote, and the statement that takes the counter: the wait for the previous holder to
  commit, which is the wait the target is about, and the statement's own round trip, and the read of
  the counter after it.
- **Single committer**: the time in the queue, every batch ahead of the write, the part of its own
  batch that ran before it (the `Prepare` and the part under the exclusion of each transaction ahead
  of it in the batch, and their saves), the batch's begin and counter statement, and the savepoint
  taken for the write. Its own `Prepare` runs on the committer's connection, inside the batch, and is
  subtracted.

For both, the report also gives the time the part under the exclusion took, and the time from its end
to the answer (the save, the commit and its flush; for the committer, the rest of the batch). The
product's part under the exclusion is itself many round trips (the site's refusals, the clock guard,
the purge check, the write's own validation and rows, and the settling of derived data), and it is held
for all of them: a mechanism cannot take more commits a second than one over the sum of those times
unless several commit together, which only the committer does.

## The modes

Every mode takes `--mechanism rowlock|committer`.

### `rate`: an open loop

Arrivals are scheduled at `--rate` a second, evenly spaced, whatever the system does; every latency is
measured from the **scheduled** time, so that a stall counts against every write it delayed, and a
tool that waited for the system before it offered the next write cannot hide the stall (the error known
as coordinated omission). The schedule is kept by a thread that spins for the last twenty milliseconds
before each arrival, since on current Windows a timer cannot be asked for better than fifteen; it
occupies one processor. The report shows how late the tool itself issued each write; that should be
about a millisecond or less, and if it is not, the tool was starved and the run says nothing.

After `--warmup`, it measures `--duration` and reports: the commits achieved a second (answers that
came in the window), the wait for the counter and the whole write at the 50th, 99th and 99.9th
percentile and the maximum, errors by kind, and a verdict against the target.

The **verdict** is one of:

- `TargetMet`: commits achieved at least 99% of 200 a second, the 99th percentile of the wait under
  50 ms, and no write failed;
- `TargetMissed`, with every reason;
- `NotAMeasurement`: `synchronous_commit` or `fsync` is off (the target is about the flush at each
  commit), or the run offered less than 200 a second;
- `NoData`.

### `max`: a closed loop

For each number in `--writers`, that many writers issue their next write as soon as the last is
answered, for `--warmup` and `--duration`. The report gives the commits a second at each level and the
highest. It judges nothing against the target: with writers always waiting, the wait for the counter
is the queue of all of them.

### `fault`: a frozen holder

Writers run at `--rate` (a modest 20 by default). After `--fault-after` a holder takes the exclusion
and stops. The run reports:

- what each writer that arrived during the fault got, and after how long: the writes committed after
  waiting, and the writes that failed, by kind, with how long each took from its scheduled time (the
  retryable error is expected at the lock timeout);
- how long no write committed;
- what ended the holder: the holder's own connection is asked how it ended, and the server's backend
  process is watched until it disappears;
- whether writes resumed within the timeouts: the idle-in-transaction timeout and the lock timeout in
  force, and a second. If they did not, the run exits with status 1, whatever the rate achieved.

The holders (`--holder`):

| Holder | What it is | Cleared by |
|---|---|---|
| `idle` | A session of the tool, connected as the product's writers are, takes the counter row in a transaction and sends nothing more: a worker that idles in its transaction. | The server, at `idle_in_transaction_session_timeout`. |
| `suspend` | A child process of the tool does the same, and the tool suspends the whole process through the operating system. Its connection stays open and its kernel keeps answering the server, but nothing in it runs: a worker that freezes. | The server, at `idle_in_transaction_session_timeout`. |
| `stall` | A transaction run through the mechanism under test takes the counter and stops inside its part under the exclusion, as a worker whose call to the database is stuck does; it goes on when the server ends its session. | The server, as above. |
| `hang` | As `stall`, but it stops in the process for good, as code that never returns does, and is let go only at `--hold-limit`. | Nothing in the database can clear it. |

**What the fault means for the committer.** There is one committer at a site, and every write passes
through it, so the committer's own transaction is the holder. What can freeze it is a stuck call to the
database (`stall`: the server ends the session and the committer's batch fails, every caller in it with
the error, and the committer goes on) or code that never returns (`hang`: the server ends the session
too, but the committer is waiting for the code, and every write behind it waits, for as long as the
code does, with no error to the callers and no retryable failure at the lock timeout, since they wait
in the queue and not on a lock). Another process holding the counter (`idle`, `suspend`) makes the
committer's batches fail with the retryable error, each after the lock timeout. Only the first kind is
in the design's timeouts. The numbers of a `hang` run show the cost of the second, which a committer
needs a deadline of its own for; see "What the numbers choose" below.

**On each platform.** `suspend` suspends the child with `NtSuspendProcess` on Windows, which is the
path that was run while the tool was written, and with `SIGSTOP` and `SIGCONT` (`kill`, from libc) on
Linux and macOS. The Linux path is written to the same shape and is exercised by the continuous
integration run on Linux (which runs `suspend` as well as `idle`); it was not run on the machine the
tool was written on. **A holder whose network path is cut without a
close is not done.** Cutting a path without a close needs a packet filter on the holder's host or the
server's (an `iptables` or `nftables` rule that drops its packets, or a firewall rule), which needs
administrator rights and changes the machine's configuration; a proxy in the tool cannot do it, since
the proxy's own kernel keeps answering the server's keepalive probes, and the server then sees what
`suspend` shows it. The owner who wants it would run `idle`, and as soon as `The holder held the
exclusion` is printed, drop the holder's packets (or the server's, from the holder), and compare: what
should clear it is `tcp_user_timeout` and the keepalives on the server, since it has data to send, and
the client's keepalives on the holder's own side.

## The timeouts and what the tool does with them

The product sets them in `SiteDatabaseSettings` and applies them as startup parameters of the
PostgreSQL connection (the `options` of the startup packet), which the server keeps as the session's
defaults:

| Setting | Default | Parameter | Where |
|---|---|---|---|
| `CounterLockTimeout` | 5 s | `lock_timeout` | writer connections |
| `WriterStatementTimeout` | 30 s | `statement_timeout` | writer connections |
| `IdleInTransactionTimeout` | 30 s | `idle_in_transaction_session_timeout` | every connection |
| `TcpKeepAliveTime`, `TcpKeepAliveInterval` | 5 s, 2 s | Npgsql `Tcp Keepalive Time` and `Interval`; `tcp_keepalives_idle` and `interval` | every connection |
| `TcpKeepAliveCount` | 3 | `tcp_keepalives_count` | every connection |
| `TcpUserTimeout` | 10 s | `tcp_user_timeout` | every connection |

The tool takes `--lock-timeout`, `--statement-timeout` and `--idle-timeout` and passes them to the
product's settings, so the fault is cleared by the product's own settings and not by the tool's. It
reads the values in force from a connection made as a writer's is and prints them.

Two things to know when reading a fault run. `lock_timeout` is the limit of each wait for a lock, not
of the whole request: an `UPDATE` of a row that others hold waits for the row's tuple lock and then
for the holder's transaction, each under its own timeout, so a write failed after twice the lock
timeout or more (the longest seen was three times it, with several writers waiting at once). The
design's sentence, that a request which cannot take the counter within the timeout fails, holds for
each wait and not for the sum; the report shows the longest.

The startup parameters need a server or a pooler that accepts them: PgBouncer in transaction mode
refuses unknown startup parameters unless it is told to ignore them.

## Running it on another host

1. Publish: `pwsh tools/counter-load/publish.ps1` makes a self-contained single file for Linux x64
   (`publish/linux-x64/counter-load`) and for Windows x64 (`publish/win-x64/counter-load.exe`). It
   needs the .NET SDK of `global.json` and a package source with the runtime packs of those targets.
   `-FrameworkDependent` makes a single file that needs the .NET 11 runtime on the other machine. The
   script publishes from a temporary copy of the projects, because a restore for a runtime changes the
   lock files it restores.
2. Copy the file for the platform to the machine to run it on. **Run it on the machine that will host
   the application, pointed at the server the application will use**: the tool and the server on one
   machine share its processors and its disk, and the report says so when the server's address is a
   loopback address.
3. Give it a connection **in the environment** (`ALEXANDRIA_LOAD_POSTGRES`, or the variable that
   `--connection-env` names) **or in a file** (`--connection-file`). It is never taken from the command
   line, which other users of the machine can read, and it is never printed; anything the tool prints
   that could carry it is scrubbed. The role must be able to create a database, or with
   `--isolation schema`, a schema.
4. Run each mode for each mechanism, for example:

   ```
   counter-load rate  --mechanism rowlock   --rate 200 --duration 60s --label host-a
   counter-load rate  --mechanism committer --rate 200 --duration 60s --label host-a
   counter-load max   --mechanism rowlock   --writers 1,2,4,8,16,32
   counter-load fault --mechanism rowlock   --holder idle
   ```

   Run the same set at the production settings of the server, and again with a bulkier write if the
   product's writes are bulkier (`--bulky-share`, `--chunks`, `--chunk-characters`).

**It is safe to point at a server.** It creates a database (or a schema) with a random name,
`alexandria_load_<hex>`, works only there, and removes it at the end, when interrupted (Ctrl+C,
`SIGTERM`, `SIGHUP`) and when the process exits. It prints the name at the start: if the process is
killed, which nothing can clean up after, the name says what to drop. It reads and reports the
server's version and the settings that decide the result (`synchronous_commit`, `fsync`,
`wal_sync_method`, `full_page_writes`, `synchronous_standby_names`, the timeouts), and the machine's
processor count. **A run with `synchronous_commit` off (or `fsync` off) is reported as not a
measurement of the target**, in a note, in the verdict and in the JSON.

## The parameters

A duration is a number with `ms`, `s`, `m` or `h`. Every parameter of a run, the defaults included, is
in the report, so that two runs can be compared.

| Option | Default | Meaning |
|---|---|---|
| `--mechanism` | required | `rowlock` or `committer` |
| `--rate` | 200 (`fault`: 20) | writes a second offered |
| `--duration`, `--warmup` | 60 s, 5 s (`max`: 15 s, 3 s a level) | the measured time and the time before it |
| `--drain` | 30 s | how long to wait for answers after the last arrival |
| `--writers` | 1,2,4,8,16,32 | `max`: the writers of each level |
| `--bulky-share` | 0.1 | the share of writes that are bulky |
| `--chunks`, `--chunk-characters` | 100, 600 | the chunks of a bulky write |
| `--sources` | 32 | the pages the bulky writes publish generations of |
| `--lock-timeout`, `--statement-timeout`, `--idle-timeout` | 5 s, 30 s, 30 s | the product's timeouts |
| `--batch-limit` | 32 | the most transactions the committer runs in one database transaction |
| `--connections` | 64 | the pool's size, which bounds the writes in flight |
| `--isolation` | `database` | `database` or `schema` |
| `--holder` | `idle` | `fault`: `idle`, `suspend`, `stall` or `hang` |
| `--fault-after`, `--after-resume`, `--max-wait`, `--hold-limit` | 5 s, 5 s, 120 s, 90 s | `fault`: when the holder starts, how long to go on after writes resume, when to give up, when `hang` lets go |
| `--seed`, `--label`, `--json` | 1, none, `counter-load-<mode>-<mechanism>-<time>.json` | the choice of shape, a name for the run, the file for the JSON report |
| `--connection-env`, `--connection-file` | `ALEXANDRIA_LOAD_POSTGRES`, none | where the connection comes from |

## Reading the report

- **Machine and server** come first: what the numbers were taken on. Read the settings before the
  numbers. Notes marked `**` say what a reader must not conclude.
- **Commits achieved** is the rate sustained in the window. In `rate` mode it should equal the rate
  offered; if it is lower, the system could not keep up, and the queue grew for the rest of the run:
  the waits and the whole-write latencies from the scheduled time show how far.
- **Wait for the counter (from schedule)** is the figure of the target. Compare its 99th percentile
  with 50 ms. **From handing over** shows how much of it was the tool's own lateness.
- **Part under the exclusion** is the time the product holds the exclusion for its own work, and
  **from its end to the answer** is the commit. The sum bounds the rate of a mechanism that holds the
  exclusion across both (the row lock), and the first alone bounds one that shares the commit
  (the committer).
- **Errors by kind**: `retryable: CounterUnavailable` is the product's own error for a counter that
  could not be taken in time. Anything else is a failure.
- In `fault` mode, read the sentence with the verdict first: whether writes resumed within the
  timeouts. Then what the writers got in the window "while the exclusion was held".
- The JSON holds all of it, with the parameters, under camel-case names.

## What the numbers choose

1. **Take the row lock's numbers first.** Run `rate` at 200 for a minute, at production settings of the
   server. If it meets the target (`TargetMet`), and the fault runs resume within the timeouts, the row
   lock stays: there is nothing to build.
2. **If it misses, find why before choosing.** The table of latencies says whether the wait is the
   queue (a long part under the exclusion times the arrival rate near one) or the flush (the time from
   the end of that part to the answer). A part under the exclusion that is long because of the number of
   round trips it makes is a cost of the product's write, and the committer shares it: the committer
   runs those parts one after another too. What the committer saves is the flush, shared by a batch.
3. **Run the same under the committer.** If it meets the target where the row lock missed it, and the
   `stall` and `idle` fault runs resume within the timeouts, the committer is the choice. Its `max`
   curve shows where a batch pays: with one writer a batch is one write and it costs the hand-over
   without saving a flush.
4. **A `hang` run decides what the committer needs besides.** The committer's `hang` result is a
   failure by construction: a stopped transaction stops every write, and the server's timeouts cannot
   return its code. If the numbers choose the committer, it needs a deadline on the code it runs
   (which needs a clock, and so an injected one, and a deadline for what it runs) before the
   design's fault test can be met, and the specification suite and the fuzzer are brought to it then:
   the suite's race tests rely on two transactions interleaving, which a committer never does, and the
   fuzzer's races must be recast as orders of queueing.

The first pull request's tests show that both mechanisms take sequences and HLCs in the order the
writes ran and keep one write's failure to itself; the numbers are what the owner's run adds.
