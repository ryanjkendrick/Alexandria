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

## Which numbers decide, and which do not

**The choice between the row lock and the single committer is made on figures that the project's
owner takes on the reference machine, with the published tool, and on no others.** The reference
machine's processor is an Intel Core i9-10850K (ten cores, twenty threads). Its drive is not yet
known, and until it is, nothing in this document says what the drive will do.

The development machine, on which the tool was written and first run, has eight cores and sixteen
threads. Its figures, recorded below under "A first reading, on the development machine", are
**indicative only**. They show that the tool works and what its report looks like; they decide
nothing. Two things make a figure from one machine a poor guide to another. The wait for the counter
is bound by the drive's flush at each commit more than by the processor: with `synchronous_commit` on,
a commit does not return until the server has flushed its write-ahead log to the drive, and drives
differ in that by a large factor (a drive with a protected write cache, a consumer drive without one,
a spinning disk). And a server in a container on a development machine is reached through the
container runtime's own network layer, which can add to every round trip the product's write makes,
and a write makes many. So a figure from the development machine's drive decides nothing about the
reference machine, in either direction.

"The owner's run on the reference machine" below says what to copy, what must be there, the one
command for each mode and mechanism, where the report lands, what to send back, and how to read
pass or fail.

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
4. Run each mode for each mechanism: "The owner's run on the reference machine", below, lists the
   twelve commands. Run them at the production settings of the server, and again with a bulkier
   write if the product's writes are bulkier (`--bulky-share`, `--chunks`, `--chunk-characters`).

**It is safe to point at a server.** It creates a database (or a schema) with a random name,
`alexandria_load_<hex>`, works only there, and removes it at the end, when interrupted (Ctrl+C,
`SIGTERM`, `SIGHUP`) and when the process exits. It prints the name at the start: if the process is
killed, which nothing can clean up after, the name says what to drop. It reads and reports the
server's version and the settings that decide the result (`synchronous_commit`, `fsync`,
`wal_sync_method`, `full_page_writes`, `synchronous_standby_names`, the timeouts), and the machine's
processor count. **A run with `synchronous_commit` off (or `fsync` off) is reported as not a
measurement of the target**, in a note, in the verdict and in the JSON.

## The owner's run on the reference machine

This is the run that chooses between the mechanisms (see "Which numbers decide, and which do not").
Nothing else is needed than what is on this page.

### What to copy

One file, and nothing else: the tool published for the platform the reference machine runs.

- Windows x64: `counter-load.exe`
- Linux x64: `counter-load`

Whoever publishes it (`pwsh tools/counter-load/publish.ps1`, see "Running it on another host") should
say which commit of the repository it was published from, and should publish from the commit that is to
be judged. The file is self-contained: the reference machine needs no .NET and no copy of the
repository, and the file writes nothing outside the directory it is run in (the reports) and the
database it creates on the server. On Linux, mark it executable (`chmod +x counter-load`); if it stops
at start with a complaint about ICU, install `libicu` or set `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`.
Windows may ask before it runs a file it has not seen.

### What must already be there

- **A PostgreSQL server of the version the project will run** (19 at the time of writing), running as
  it will in service, **with its data directory on the drive that is to be judged**, and reachable from
  the machine the tool runs on. Run the tool on the reference machine itself, with the server on it
  too, if that is how it will be deployed: the report then notes that the two share the machine.
  A server in a container on that machine is not reported as being on the same machine; say so when
  you send the results back.
- **The server's settings as they will be in service.** `synchronous_commit` and `fsync` must be `on`
  (their defaults); a run with either off is reported as not a measurement of the target. Do not
  change the server to suit the tool.
- **A role that may create a database** (`CREATEDB`; it need not be a superuser). The tool creates a
  database of its own with a random name, `alexandria_load_<hex>`, works only there and drops it at the
  end. It needs a few hundred megabytes free on the data drive while it runs.
- **A connection string for that role**, in an environment variable or a file; never on the command
  line. For example, in PowerShell:

  ```
  $env:ALEXANDRIA_LOAD_POSTGRES = 'Host=localhost;Port=5432;Username=<role>;Password=<password>;Database=postgres'
  ```

  or in `sh`:

  ```
  export ALEXANDRIA_LOAD_POSTGRES='Host=localhost;Port=5432;Username=<role>;Password=<password>;Database=postgres'
  ```

  or write that one line to a file that only you can read and add `--connection-file <path>` to each
  command. The tool never prints it, and the reports do not carry it.
- **A quiet machine**: other programs closed, the power plan at its high-performance setting (on a
  laptop, on mains), no backup or scan running. The tool keeps one processor busy to keep its schedule.
- **A note of the drive**, which the tool cannot read: its make and model, how it is attached (NVMe,
  SATA, other), and whether the server's data directory is on it (`show data_directory;` in `psql`
  says where the directory is). On Windows, `Get-PhysicalDisk` lists the drives; on Linux,
  `lsblk -d -o NAME,MODEL,ROTA,SIZE` does.

### The commands

Make an empty directory, change into it, and run these **one after another, never at the same time**.
Each takes the design's target as its default (200 a second for 60 seconds, after 5 seconds of warm-up),
so nothing but the mechanism and the mode is named. Put the drive and the machine in the label, between
quotes, so that it travels with every report. On Windows the file is `counter-load.exe`; on Linux it is
`./counter-load`.

| Mode, mechanism | The command | About |
|---|---|---|
| `rate`, row lock | `counter-load rate --mechanism rowlock --label "<label>" --json rate-rowlock.json` | 2 minutes |
| `rate`, committer | `counter-load rate --mechanism committer --label "<label>" --json rate-committer.json` | 2 minutes |
| `max`, row lock | `counter-load max --mechanism rowlock --label "<label>" --json max-rowlock.json` | 2 minutes |
| `max`, committer | `counter-load max --mechanism committer --label "<label>" --json max-committer.json` | 2 minutes |
| `fault`, row lock, idle holder | `counter-load fault --mechanism rowlock --holder idle --label "<label>" --json fault-rowlock-idle.json` | 1 minute |
| `fault`, row lock, suspended holder | `counter-load fault --mechanism rowlock --holder suspend --label "<label>" --json fault-rowlock-suspend.json` | 1 minute |
| `fault`, row lock, stalled holder | `counter-load fault --mechanism rowlock --holder stall --label "<label>" --json fault-rowlock-stall.json` | 1 minute |
| `fault`, row lock, hung holder | `counter-load fault --mechanism rowlock --holder hang --label "<label>" --json fault-rowlock-hang.json` | 1 to 2 minutes |
| `fault`, committer, idle holder | `counter-load fault --mechanism committer --holder idle --label "<label>" --json fault-committer-idle.json` | 1 minute |
| `fault`, committer, suspended holder | `counter-load fault --mechanism committer --holder suspend --label "<label>" --json fault-committer-suspend.json` | 1 minute |
| `fault`, committer, stalled holder | `counter-load fault --mechanism committer --holder stall --label "<label>" --json fault-committer-stall.json` | 1 minute |
| `fault`, committer, hung holder | `counter-load fault --mechanism committer --holder hang --label "<label>" --json fault-committer-hang.json` | 1 to 2 minutes |

Save what each command prints as well as the file it writes: add `| tee rate-rowlock.txt` in `sh`, or
`| Tee-Object rate-rowlock.txt` in PowerShell, to the end of the command, with the name of the run.
The whole set takes about twenty minutes. If a run is interrupted (Ctrl+C), the tool drops its database
before it exits; if it is killed, it said at the start which database it made (`alexandria_load_...`),
and that one is to be dropped by hand.

### Where the report lands

Each run prints its readable summary on the terminal, and writes the same report as JSON, with every
parameter of the run in it, **to the file named by `--json`, in the directory the command was run in**
(without `--json`, to `counter-load-<mode>-<mechanism>-<time>.json` there). The JSON holds the
server's version and settings, the machine's processor count, the label, and no connection string.

### What to send back

Everything in that directory, so: the twelve `.json` files, the twelve `.txt` files of what the
commands printed, and a few lines of your own that the tool cannot know:

1. the make, model and attachment of the drive the server's data directory is on (and whether that is
   the drive the application's data will be on);
2. whether the tool and the server were on the same machine, and whether the server was in a container;
3. the revision the tool was published from, and anything the server's settings differ in from what
   will be in service;
4. anything else that was running, or any run that was repeated, and why.

Look the files over before sending them if you like: they carry no password and no address. Two
reports from different machines, or from before and after a change, can be compared by their
parameters, which are in each.

### How to read pass or fail against the target

Read the end of each report; the files hold the same as the text.

| Run | Pass | Where to see it |
|---|---|---|
| `rate` | the verdict is `TargetMet`: 200 commits a second sustained (at least 99% of them, 198), the 99th percentile of the wait for the counter under 50 ms, and no write failed | The line `Verdict against the target:`, then its reasons; in the JSON, `verdict.verdict`. The exit status is 0 whatever the verdict, since a miss is a result and not a failure of the tool. |
| `rate`, not valid | `NotAMeasurement` is neither pass nor fail: `synchronous_commit` or `fsync` was off, or the run offered less than 200 a second. Put it right and run it again. | The same line and the notes marked `**`. |
| `fault` | the line `Fault verdict: writes resumed within the timeouts.` and the exit status 0; the writes that waited failed with `retryable: CounterUnavailable` at about the lock timeout, and the timeouts allowed 36 s (the idle-in-transaction timeout, the lock timeout and a second) | The `Fault verdict:` line; in the JSON, `failed` is false and `fault.resumedWithinBound` is true. |
| `max` | nothing: it judges nothing. It says how many commits a second each mechanism can sustain, and how the wait grows with the writers. | The table and `Highest sustained rate`. |

`fault` with `--holder hang` is **expected to fail for the single committer**, and the failure is a
finding and not a fault of the run: see "What the numbers choose", point 4.

### What the results choose

Read the two `rate` verdicts and the `fault` verdicts together, by the rules under "What the numbers
choose" below. In short: if the row lock is `TargetMet` and its `idle`, `suspend` and `stall` faults
resume within the timeouts, **the row lock stays and nothing is built**. If the row lock misses and the
committer is `TargetMet` with its `idle`, `suspend` and `stall` faults resuming, the committer is the
choice, with the work that point 4 names. If both miss, read the table of the parts of the write (the
part under the exclusion and the time from its end to the answer) before choosing anything, as point 2
says: the cost may be in the product's write and not in the mechanism.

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

## A first reading, on the development machine

**These figures are not the deciding ones.** They were taken on the development machine, with the
tool built in the Release configuration, on 27 November 2026, to show that every mode works for both
mechanisms and what a report holds. The reference machine's processor and drive are not these, and
the counter's wait is bound by the drive's flush more than by the processor (see "Which numbers
decide, and which do not"). The deciding figures are the owner's run, above.

**What it was taken on.**

- The machine: eight cores and sixteen threads (an AMD Ryzen 7 3700X), Windows 11, .NET 11.
- The server: the official PostgreSQL 19.0 image, by the digest the continuous integration job pins,
  in a container under Docker Desktop, published on `127.0.0.1` only, with the server's default
  settings: `synchronous_commit` on, `fsync` on, `wal_sync_method` `fdatasync`, `shared_buffers`
  128 MB, `max_connections` 100. The tool ran on the same machine, outside the container.
- The drive: the container's data directory sits inside Docker Desktop's virtual disk, a file
  (`docker_data.vhdx`) on a consumer NVMe solid-state drive of the machine. So a flush from the server
  goes through the container's virtual disk to that file, which is not the way a server on the
  reference machine will reach its drive, and the flush time of the drive itself is not separated
  from that of the virtualisation in these figures.
- Nothing else of note was running, and the runs were taken one after another.

**`rate`, 200 a second for 60 seconds after 5 seconds of warm-up.** Neither mechanism kept up, so
both missed the target by a wide margin, and the waits are the queue that grew through the whole run:

| Mechanism | Commits a second | Wait for the counter, 50th | 99th | Failed | Verdict |
|---|---|---|---|---|---|
| Row lock | 55.8 | 38.6 s | 63.6 s | 2234 (the pool's wait for a connection timed out) | `TargetMissed` |
| Single committer | 69.3 | 37.8 s | 61.4 s | 0 (6421 unanswered at the end) | `TargetMissed` |

**`rate`, 50 a second (a run at a rate that both kept up with, not the target and so
`NotAMeasurement`), to show the waits when there is no backlog:**

| Mechanism | Commits a second | Wait, 50th | 99th | 99.9th | Part under the exclusion, 50th | From its end to the answer, 50th and 99th |
|---|---|---|---|---|---|---|
| Row lock | 50.1 | 2.1 ms | 119 ms | 364 ms | 6.0 ms | 4.3 ms, 10.5 ms |
| Single committer | 50.0 | 2.3 ms | 52 ms | 79 ms | 5.7 ms | 5.1 ms, 37.4 ms |

**`max`**, commits a second at 1, 2, 4, 8, 16 and 32 writers:

| Mechanism | 1 | 2 | 4 | 8 | 16 | 32 | Highest |
|---|---|---|---|---|---|---|---|
| Row lock | 70.5 | 77.7 | 73.7 | 66.9 | 67.0 | 65.1 | 77.7, with 2 writers |
| Single committer | 69.6 | 77.7 | 62.2 | 45.7 | 61.5 | 79.3 | 79.3, with 32 writers |

**What these show, and no more.** Here both mechanisms top out at about 70 to 80 commits a second, and
one writer alone reaches 70: a write takes about 11 to 14 ms from start to answer, of which about 6 ms
is the part under the exclusion (the product's own round trips) and about 4 to 5 ms is the commit and
its flush. A mechanism can hold the exclusion for no less than the part under it, and the committer
runs those parts one after another too, so it does not do better than the row lock here: what it saves
is the flush, shared by a batch, which is the smaller part. Where it did better (the 50 a second run,
and under overload) the gain was in the tail. Whether the flush is the larger part on the reference
machine (on a slower drive it would be), and so whether the committer pays there, is for the owner's
run to say.

**`fault`**, with the design's timeouts (lock timeout 5 s, idle-in-transaction timeout 30 s, so that
writes must resume within 36 s), writers at 20 a second, a holder taking the counter 5 s into the run:

| Mechanism | Holder | No write committed for | Within 36 s | What the waiting writers got |
|---|---|---|---|---|
| Row lock | idle | 30.0 s | yes | 315 failed with the retryable error (median 8.7 s from schedule, longest 15.5 s); 286 committed after the session ended |
| Row lock | suspended | 30.0 s | yes | 315 failed, as above |
| Row lock | stalled, hung | 30.0 s | yes | 310 failed, the rest committed; for the row lock `hang` is the same as `stall`, since nothing in the process holds more than the database session |
| Single committer | idle | 30.5 s | yes | 129 failed with the retryable error (median 13.4 s, longest 20.2 s: each batch failed after its own lock timeout); 480 committed after the session ended |
| Single committer | suspended | 30.7 s | yes | 129 failed, as above |
| Single committer | stalled | 30.7 s | yes | the stalled write failed with the server's error that its session was ended (not the retryable error); 614 others waited in the queue, with no error, for 19.8 s at the median and 30.0 s at most, and committed |
| Single committer | hung | 90.5 s | **no** | no write failed; 1810 waited, 55 s at the median, and committed when the tool let the holder go at its hold limit of 90 s. The tool exited with status 1, by design |

In every case that ended without the holder's code, the server ended the holder's session at the
idle-in-transaction timeout (30.1 s after it took the counter), whether it was idle or its process was
suspended by the operating system. **A holder whose network path is cut without a close was not
run** (see "The modes"). The published Windows single file was run for `rate` and for `fault` with a
suspended holder (which starts a copy of the same file as the holder), and it behaved as the build from
source does.
