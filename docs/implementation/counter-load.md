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

**It also checks what it wrote.** After every run, in every mode, the tool reads back the site's change
log and holds it to the order that T-1 and T-2 demand: the sequences are 1, 2, 3 and so on with no gap
and no repeat, and the HLC never falls as the sequence rises. The changes of one write share its HLC, and
those the run's setup wrote are of writes that made several; but every write the tool issues makes
exactly one change, so **between the changes of the run's own writes the HLC must rise strictly**, and
two of them stamped alike are a fault. It also counts: the log must have gained exactly as many changes
as the writes the run was told committed; where some writes failed or had no answer when the log was
read, those may or may not have committed, and the count is only bounded by them.

It also **looks for its own writes in the log**, whatever the count: each audit event the tool writes
carries a marker of its own (the identifier of its target, which is a made-up one), and each bulky write
is known by the generation it publishes. Each write the run was told committed must be in the log, and
each write the product refused (the share `--refused-share` asks for) must not have a change in it.
What this does **not** catch: a write that failed, or had no answer when the log was read, is not looked
for, since it may or may not have committed; so in a run where some writes failed or are unanswered, the
count alone cannot tell a write told committed whose change is missing from a failed write whose
change is present (the count is right and the writes are swapped), and only the looking-for of each
write told committed can, which it does. A write told committed that the tool does not know by anything
it carries cannot be looked for; the tool's own two shapes all can. A log that breaks the order, or a
count or a write that does not fit, fails the run (exit status 1) whatever its figures, and the report
says so. Since no test of the repository may need PostgreSQL, this is the one
place the order is checked on the server the mechanism is meant for, under load, in the continuous
integration job as well as in the owner's run.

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

The writes counted are **every write scheduled in the measured window, whatever became of it**: one
that was committed or refused counts at the wait it had; one that failed before it reached the
exclusion counts at the time it had waited when it failed; one that had no answer when the run ended
counts at the time it had waited by then. A percentile of waits that left out the slowest writes would
be a figure that only a run that was not struggling could meet.

What it includes, and it is **not all waiting**:

- **The tool's lateness and the product's own procedure.** The time from the scheduled time includes
  how late the tool began to issue the write (the report shows it separately, and it should be about a
  millisecond) and the time the product's procedure takes before it hands its transaction to the
  allocator (shown as "product: before the allocator"). Neither is in the list below, and neither is
  waiting. This errs towards a miss and never a false pass, but it is the same quantity for both
  mechanisms only as far as those two are the same for both.

- **Row lock**: waiting for a pooled connection, the round trip that begins the transaction, saving
  what `Prepare` wrote, and the statement that takes the counter: the wait for the previous holder to
  commit, which is the wait the target is about, and the statement's own round trip, and the read of
  the counter after it.
- **Single committer**: the time in the queue, every batch ahead of the write, the part of its own
  batch that ran before it (the `Prepare` and the part under the exclusion of each transaction ahead
  of it in the batch, and their saves), the batch's begin and counter statement, and the savepoint
  taken for the write. Its own `Prepare` runs on the committer's connection, inside the batch, and is
  subtracted.

**What the wait leaves out for the committer.** The wait ends where the write's own part under the
exclusion begins. For the committer the rest of the write's own batch, and the commit that makes the
whole batch durable, come after that, so a caller is acknowledged later than its wait says: "from its end
to the answer" holds that time (up to a batch of the bound's size, each ahead of the commit, and the
flush), and "whole write" has it in. For the row lock the commit follows at once. So a committer judged
on the wait alone looks better than it is; read its whole write beside it, and judge the committer on
the whole write as well as on the wait.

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
  50 ms, no write failed, and **every write scheduled in the window was answered**;
- `TargetMissed`, with every reason. A write left without an answer when the run ended is a reason by
  itself: it is the slowest write there is, and the target is about a tail;
- `NotAMeasurement`: `synchronous_commit` or `fsync` is off (the target is about the flush at each
  commit), or the run offered less than 200 a second, or it was interrupted, or it included writes the
  product refuses (`--refused-share`, used by the continuous integration job to undo transactions);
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
database (`stall`: the server ends the session; the caller whose transaction was running hears the
server's own error, every other caller of that batch hears the retryable `CounterUnavailableException`
with that error inside it, and the committer goes on with the next batch) or code that never returns
(`hang`: the server ends the session too, but the committer is waiting for the code, and every write
behind it waits, for as long as the code does, with no error to the callers and no retryable failure at
the lock timeout, since they wait in the queue and not on a lock). Another process holding the counter
(`idle`, `suspend`) makes the committer's batches fail with the retryable error, each after the lock
timeout. Only the first kind is in the design's timeouts. The numbers of a `hang` run show the cost of
the second, which a committer needs a deadline of its own for; see "Before the single committer may be
chosen" below.

**What each caller of a failed batch hears.** A transaction that throws is undone alone and its caller
hears its own exception, and no one else does. A batch that cannot go on before its commit is attempted
(the counter cannot be taken, a savepoint cannot be rolled back, the connection is lost) committed
nothing: every caller taken into it hears `CounterUnavailableException`, retryable, with the first
error inside it, whether its own transaction had been kept, refused or not yet run (a refusal is
computed from the writes of earlier members that did not commit, so it is not a truth to deliver). The
one exception is the caller whose own transaction threw the error that ended the batch, who hears it.
A commit that throws is told to every caller as it is, since its outcome may be unknown and a write
whose outcome is unknown is not safe to try again.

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

A lock timeout of zero turns `lock_timeout` off, and a wait for the counter then ends at the statement
timeout (SQLSTATE 57014), which is **not** mapped to the retryable error: a caller sees the provider's own
exception. Do not set it to zero where the retryable error is wanted.

The startup parameters need a server or a pooler that accepts them: PgBouncer in transaction mode
refuses unknown startup parameters unless it is told to ignore them.

**Two pools.** The writer connections and the reader connections have different connection strings
(the writer's carries `lock_timeout` and `statement_timeout`, which a long consistent read must not
have), and Npgsql keeps one pool for each string. A process may therefore open up to twice the pool's
bound, and the server's `max_connections` must allow both. The tool's `--connections` is the bound of
**each** of the two pools; it reads `max_connections` and the reserved connections before it creates
anything, prints what it found, takes the largest bound that fits (at most 64) when none is asked for,
and refuses a bound the server cannot have, naming the largest that fits (the tool itself holds six more
connections).

### Do the timeouts cut work the product does legitimately?

Every transaction of the product (everything that goes through `ISequenceAllocator`) runs on a writer
connection, which carries all the timeouts; reads (`Read`, `ReadConsistent`) and the creation of the
schema run on reader connections, which carry the idle-in-transaction limit, the keepalives and
`tcp_user_timeout` but no statement timeout. Read from the code, for each path that uses a connection
for a statement that could run past 30 seconds, or sit idle in a transaction for 30 seconds:

| Path | Where | What could be cut | What was done |
|---|---|---|---|
| Pruning a stream's change log (retention) | `SiteService.Retention.cs` (`PruneStream`), `SiteDataAccess.PruneChanges` | One `DELETE` of the whole prefix below the line. A log that has gone unpruned for long (at 200 changes a second, 17 million a day) holds millions of rows below it, and one statement over them can pass 30 s on a writer connection and end the whole retention transaction. | **Cut clearly; fixed.** The prefix is removed in statements of at most 10,000 rows, each ending at the sequence of the last row of its chunk and **starting after the one before** (without that lower bound each statement reads again the rows the transaction has deleted already, which on PostgreSQL stay in the index until it ends, and the whole costs the square of its size: 187 s for three million rows against 3 to 4 s for the one statement; with it, 5.4 s in 600 statements, measured on PostgreSQL 19 on the development machine). The same rows go. Tests (`PruneChangesTests`) show more than one statement, none over 10,000 rows, the lower bound moving from statement to statement, and the rest of the log left. The prune still holds the exclusion for as long as it takes, which is for P0-19 with the other long work. |
| Loading a seed; re-projecting after a release | `SiteService.Seed.cs` (`LoadSeedTransaction`), `SiteService.Projections.cs` (`ReprojectTransaction`), `Reprojection.Store` | Each table is read whole in one `SELECT` on a writer connection, then every projection is computed in the process with the transaction open, then stored. A statement could pass 30 s only for a table of many gigabytes; the computation between the last read and the first store sits idle in the transaction, for a time that grows with the size of the site. | **Arguable; left.** Neither is likely to pass 30 s on the site this product is for, but a seed is a whole site, and its size is the owner's to know. If one can, the load needs a limit of its own, which is a decision about the product's port for writers (a transaction would have to say so), not about a setting. |
| Applying a batch of replicated changes | `Apply/ReceiveTransaction.cs` | One transaction per batch: each change is judged with short statements and an in-process judgement between them. The batch is bounded by the protocol. Re-judging the buffer and refreshing the activity read whole tables (as the derived-data jobs do). | **Arguable; left**, for the same reason as the whole-table reads above. |
| Purging an entity; activity audit retention; collecting chunks; the embedding reconciler | `SiteService.Retention.cs`, `Writes.Purge.cs`, `SiteService.Derived.cs` | Many short statements in one transaction, with nothing between them but in-process work. There is no limit on a whole transaction (there is no `transaction_timeout` set), so a long one is not cut; it holds the exclusion for its whole length, which is another matter. | None cut. |
| Restore from a backup; adoption; the open check | `SiteService.Restore.cs` | A few small statements. The backup itself is the database's own tool and does not use the product's connections. | None cut. |
| Creating the schema | `EfSiteStore.CreateSchema` | One statement a table, on a reader connection, which has no statement timeout. | None cut. |
| Exporting a seed; serving a peer's request for changes | `SiteService.Seed.cs` (`ExportSeed`), `SiteService.Exchange.cs`, on `ReadConsistent` | Reader connections: no statement timeout. The idle limit applies, and in-process work after the last read and before the transaction ends (building the seed's rows) sits idle in the transaction; a gap over 30 s ends the session and the export fails with a connection error. | **Arguable; left**, as the seed load above. |

Nothing in a transaction waits for anything outside the database (a peer, an inference service, a file,
the user): the only waits are for the server, so the idle limit can be met by a transaction that does
its in-process work between statements and no more. A write that hashes a password does it under the
exclusion (`Writes.Access.cs`): a cost to the exclusion of a few tenths of a second, not a timeout.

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
- **A `max_connections` that allows the tool's two pools.** The tool reads it before it creates
  anything, prints what it found and the bound it uses for each pool (45 where `max_connections` is the
  default 100), and refuses a `--connections` the server cannot have. If the production server is set
  higher, run at its own setting and say so.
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

Make an empty directory, **copy the file into it, change into it**, and run these from there **one after
another, never at the same time**. A shell does not look for a program in the directory it is in, so the
file is called by its path: `.\counter-load.exe` in PowerShell, `./counter-load` in `sh`. (The commands
below are written `counter-load`; write the one that suits.) Each takes the design's target as its
default (200 a second for 60 seconds, after 5 seconds of warm-up), so nothing but the mechanism and the
mode is named. Put the drive and the machine in the label, between quotes, so that it travels with every
report.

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

Save what each command prints as well as the file it writes. The tool prints its report on standard
output and the name of the database it works in, and every failure message, on standard error, so
join the two: add `2>&1 | tee rate-rowlock.txt` in `sh`, or `2>&1 | Tee-Object rate-rowlock.txt` in
PowerShell, to the end of the command, with the name of the run. **Piping through `tee` hides the
tool's exit status**, so where this page says the exit status, read the line it names instead (the
`Fault verdict:` line, and the `Change log checked:` line, which says `ORDER BROKEN` if a run failed
for that). The whole set takes about twenty minutes. If a run is interrupted (Ctrl+C), the tool drops
its database before it exits; a second Ctrl+C ends it after one last try at the drop. If it is killed,
it said at the start which database it made (`alexandria_load_...`), and that one is to be dropped by
hand; if the drop at the end fails, the message names it.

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
| `rate` | the verdict is `TargetMet`: 200 commits a second sustained (at least 99% of them, 198), the 99th percentile of the wait for the counter under 50 ms, no write failed and none was left without an answer | The line `Verdict against the target:`, then its reasons; in the JSON, `verdict.verdict`. The exit status is 0 whatever the verdict, since a miss is a result and not a failure of the tool. |
| `rate`, not valid | `NotAMeasurement` is neither pass nor fail: `synchronous_commit` or `fsync` was off, or the run offered less than 200 a second, or was interrupted. Put it right and run it again. | The same line and the notes marked `**`. |
| `fault` | the line `Fault verdict: writes resumed within the timeouts.`; the writes that waited failed with `retryable: CounterUnavailable` at about the lock timeout, and the timeouts allowed 36 s (the idle-in-transaction timeout, the lock timeout and a second). For the committer the waiters must also **fail retryably at about the lock timeout**: waiters that sat in the queue with no error until the holder ended (a `stall` run, as the first reading shows) are not a pass of the design's sentence, whatever the verdict line says. | The `Fault verdict:` line; in the JSON, `failed` is false and `fault.resumedWithinBound` is true; the `errors by kind` of the writes in flight during the fault. |
| every run | `Change log checked:` says the sequences have no gap and no repeat, the HLCs never fall and rise between the run's writes, the count of changes fits the writes told committed, and each write told committed was found and each refused one was not. A run that says `ORDER BROKEN` has failed, and is a finding about the mechanism, whatever its figures. | The `Change log checked:` line; in the JSON, `order.ok`. |
| `max` | nothing: it judges nothing. It says how many commits a second each mechanism can sustain, and how the wait grows with the writers. | The table and `Highest sustained rate`. |

`fault` with `--holder hang` is **expected to fail for the single committer**, and the failure is a
finding and not a fault of the run: see "Before the single committer may be chosen".

### What the results choose

Read the two `rate` verdicts and the `fault` verdicts together, by the rules under "What the numbers
choose" below. In short: if the row lock is `TargetMet` and its `idle`, `suspend` and `stall` faults
resume within the timeouts, **the row lock stays and nothing is built**. If the row lock misses and the
committer is `TargetMet` with its `idle`, `suspend` and `stall` faults resuming, the committer is a
candidate, and **may be chosen only once the work under "Before the single committer may be chosen" is
done**. If both miss, read the table of the parts of the write (the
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
| `--connections` | the largest that fits, at most 64 | the bound of **each** of the product's two pools (writers and readers), so up to twice that many connections, and the tool's own six more; it is read against the server's `max_connections` and a bound the server cannot have is refused. The writer pool bounds the writes in flight |
| `--refused-share` | 0 | the share of writes the product refuses (an audit event with no action), so that transactions are undone as often; for the continuous integration job, which makes the run not a measurement of the target |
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
   `stall` and `idle` fault runs resume within the timeouts **with the waiters failing retryably at about
   the lock timeout**, the committer is a candidate. Judge it on the whole write as well as on the wait
   (see "What the wait leaves out for the committer"). Its `max` curve shows where a batch pays: with one
   writer a batch is one write and it costs the hand-over without saving a flush.
4. **A `hang` run decides what the committer needs besides.** The committer's `hang` result is a failure
   by construction: a stopped transaction stops every write, and the server's timeouts cannot return its
   code.

## Before the single committer may be chosen

Nothing selects the single committer: the row lock is the default, and the figures above are what would
change that. **The committer is not fit to be chosen as it stands.** Each of these must be done first,
and none of them is done:

- **A deadline for each transaction it runs.** Code that never returns (a stuck `Prepare` or
  `UnderExclusion`) stops every write at the site for as long as it does, with no error to the callers,
  and disposing the store waits for it too. The server's timeouts end the session but cannot return the
  code. The committer needs a deadline for each transaction from an injected `TimeProvider` (the
  committer reads no clock of its own); on expiry it closes the batch's connection, every caller of the
  batch hears the retryable error, and it goes on with a fresh connection. (A transaction that calls
  `Run` from inside its own part, which would wait for itself, is refused at once, and only while that
  transaction is running: work it starts that writes after it has ended is queued as any other write.
  That half is done. A nested call made with the flow of control suppressed, or from a worker that
  exists already and that the transaction waits for, cannot be recognised by any guard, and only this
  deadline ends it.)
- **A deadline for a request from when it is queued, and a bound on the queue.** `lock_timeout` applies
  only to the batch's own statement that takes the counter. A caller waits in the queue behind every
  batch ahead of it for as long as they take, with no error and no limit, and under overload the queue
  grows without limit (the first reading shows more than 6,000 writes left unanswered). The design says a request
  that cannot take the counter in time fails with a retryable error; under the committer it must fail at
  its own deadline, and a full queue must refuse at once.
- **How a whole request is bounded.** `lock_timeout` bounds each wait for a lock and not the request
  (see above), under both mechanisms; PostgreSQL 19's `transaction_timeout` could bound a whole
  transaction. Which of these is the design's sentence is a decision for the owner of the design, and
  the committer's queue wait is on top of it.
- **The specification suite and the fuzzer are brought to it.** The suite's race tests rely on two
  transactions interleaving, which a committer never does, and the fuzzer's races must be recast as
  orders of queueing.

Two things to know besides. **One committer per site** means one per store, and a site's web process and
its worker each have their own against the one database: each batch takes the counter row's lock, so two
committers are two writers under the same exclusion and the order holds, contending on the row as
row-lock writers do. And **the order of locks** is for P0-19: the committer takes the counter before any
other lock, because the counter is taken as a batch begins, which is the reverse of the design's order
(advisory locks first, then the counter) once a write takes an advisory lock (none does yet); another
connection that takes an advisory lock and then the counter could deadlock with it. P0-19 decides this
for both mechanisms.

The first pull request's tests show that both mechanisms take sequences and HLCs in the order the
writes ran and keep one write's failure to itself; the numbers are what the owner's run adds.

## A first reading, on the development machine

**These figures are not the deciding ones.** They were taken on the development machine, with the
tool built in the Release configuration, on 27 November 2026, from the code as it stands after the
review of the first pull requests (the figures of the first version of this section were taken before
the fixes, with a tool that left failed and unanswered writes out of its percentiles, and are replaced
by these). They show that every mode works for both mechanisms and what a report holds. The reference
machine's processor and drive are not these, and the counter's wait is bound by the drive's flush more
than by the processor (see "Which numbers decide, and which do not"). The deciding figures are the
owner's run, above.

**What it was taken on.**

- The machine: eight cores and sixteen threads (an AMD Ryzen 7 3700X), Windows 11, .NET 11.
- The server: the official PostgreSQL 19.0 image, by the digest the continuous integration job pins,
  in a container under Docker Desktop, published on `127.0.0.1` only, with the server's default
  settings: `synchronous_commit` on, `fsync` on, `wal_sync_method` `fdatasync`, `shared_buffers`
  128 MB, `max_connections` 100. The tool ran on the same machine, outside the container, and bounded
  each of its two pools at 45 connections, which is what `max_connections` of 100 allows.
- The drive: the container's data directory sits inside Docker Desktop's virtual disk, a file
  (`docker_data.vhdx`) on a consumer NVMe solid-state drive of the machine. So a flush from the server
  goes through the container's virtual disk to that file, which is not the way a server on the
  reference machine will reach its drive, and the flush time of the drive itself is not separated
  from that of the virtualisation in these figures.
- Nothing else of note was running, and the runs were taken one after another. **The figures move
  from run to run on this machine more than the differences between the mechanisms do**: the same
  `rate` run at 50 a second, taken a second time after twenty-five minutes of heavy writing in the same
  session, had a 99th percentile of the wait of 2.0 s for the row lock and 4.6 s for the committer
  (the 99th percentile of the commit and its flush alone was 1.8 s), where the run below, taken a few minutes later,
  had 83 ms and 69 ms. A flush that stalls for seconds is what a virtual disk under a long load does.
  Read the shape and not the digits.

**`rate`, 200 a second for 60 seconds after 5 seconds of warm-up.** Neither mechanism kept up, so
both missed the target by a wide margin, and the waits are the queue that grew through the whole run.
The percentiles count every write scheduled in the window: those that failed at the time they failed
and those without an answer at the time the run ended.

| Mechanism | Commits a second | Wait for the counter, 50th | 99th | Failed | Unanswered | Verdict |
|---|---|---|---|---|---|---|
| Row lock | 40.5 | 52.2 s | 61.7 s | 2939 (the pool's wait for a connection timed out) | 6042 | `TargetMissed` |
| Single committer | 69.9 | 42.8 s | 63.1 s | 0 | 6708 | `TargetMissed` |

**`rate`, 50 a second (a run at a rate that both kept up with, not the target and so
`NotAMeasurement`), to show the waits when there is no backlog:**

| Mechanism | Commits a second | Wait, 50th | 99th | 99.9th | Part under the exclusion, 50th | From its end to the answer, 50th and 99th |
|---|---|---|---|---|---|---|
| Row lock | 50.1 | 2.3 ms | 83 ms | 202 ms | 6.1 ms | 4.1 ms, 6.2 ms |
| Single committer | 50.0 | 2.6 ms | 69 ms | 112 ms | 6.0 ms | 5.2 ms, 46 ms |

**`max`**, commits a second at 1, 2, 4, 8, 16 and 32 writers:

| Mechanism | 1 | 2 | 4 | 8 | 16 | 32 | Highest |
|---|---|---|---|---|---|---|---|
| Row lock | 61.9 | 67.7 | 66.1 | 59.1 | 54.7 | 53.1 | 67.7, with 2 writers |
| Single committer | 57.1 | 58.6 | 71.5 | 66.7 | 67.2 | 70.7 | 71.5, with 4 writers |

**What these show, and no more.** Here both mechanisms top out at about 60 to 70 commits a second, and
one writer alone reaches 60: a write takes 13 to 15 ms from start to answer, of which about 6 to 7 ms
is the part under the exclusion (the product's own round trips) and about 4 to 5 ms is the commit and
its flush. A mechanism can hold the exclusion for no less than the part under it, and the committer
runs those parts one after another too, so it does not do better than the row lock here: what it saves
is the flush, shared by a batch, which is the smaller part. The committer's gain, where there is one,
is in the tail and under overload, where it has no connection per write to run out of. Whether the
flush is the larger part on the reference machine (on a slower drive it would be), and so whether the
committer pays there, is for the owner's run to say.

**`fault`**, with the design's timeouts (lock timeout 5 s, idle-in-transaction timeout 30 s, so that
writes must resume within 36 s), writers at 20 a second, a holder taking the counter 5 s into the run:

| Mechanism | Holder | No write committed for | Within 36 s | What the waiting writers got |
|---|---|---|---|---|
| Row lock | idle | 30.0 s | yes | 220 failed with the retryable error (median 10.6 s from schedule, longest 18.4 s); 381 committed after the session ended |
| Row lock | suspended | 30.0 s | yes | 220 failed, as above |
| Row lock | stalled, hung | 30.0 s | yes | 215 failed, the rest committed; for the row lock `hang` is the same as `stall`, since nothing in the process holds more than the database session |
| Single committer | idle | 30.4 s | yes | 129 failed with the retryable error (median 13.4 s, longest 20.2 s: each batch failed after its own lock timeout); 478 committed after the session ended |
| Single committer | suspended | 30.4 s | yes | 129 failed, as above |
| Single committer | stalled | 30.5 s | yes | **no writer failed**: the 610 in flight waited in the queue, with no error, for 18.3 s at the median and 30.1 s at most, and committed once the committer went on. That is the committer's missing deadline for a request, below, and not the retryable failure at the lock timeout that the design describes |
| Single committer | hung | 90.7 s | **no** | no write failed; 1814 waited (56.9 s at the median) and committed when the tool let the holder go at its hold limit of 90 s. The tool exited with status 1, by design |

In every case that ended without the holder's code, the server ended the holder's session at the
idle-in-transaction timeout (30.0 to 30.1 s after it took the counter), whether it was idle or its
process was suspended by the operating system. **A holder whose network path is cut without a close was
not run** (see "The modes"). Every one of these runs read the change log back afterwards: the
sequences have no gap and no repeat, the HLCs never fall, and the number of changes fits the writes
told committed (exactly, in the `rate` and `max` runs that answered every write). The published Windows
single file was run for `rate` (also with `--isolation schema` into a database that already held a
table) and for `fault` with a suspended holder (which starts a copy of the same file as the holder), and
it behaved as the build from source does.
