# ADR-0015: Extraction runs in an operating-system sandbox, or not at all

**Status:** Accepted
**Date:** 2026-11-05

## Context

Every uploaded file is parsed by `alexandria extract`, a short-lived child of the worker. The
design has always promised that the child has "no database or network access", but until this
record the only enforced measures were a memory limit, a wall-clock limit and running under the
worker's own account. Those contain a file that exhausts resources; they do nothing against a
parser bug that gives the file's author code execution inside the child. Such a child, running as
the worker, could read the secrets file, the data-protection key ring, every blob and the SQLite
database, and could connect to the loopback replication, inference or database ports. A job object
limits resources; it is not a security boundary, and Microsoft's documentation says so. The
promise must be made true by the operating system or withdrawn.

Alexandria ships for Windows and Linux without third-party native dependencies, on an isolated
network, so the mechanisms must be ones the operating systems provide.

## Options considered

1. **Resource limits only** (the previous position). Contains denial of service, not compromise.
2. **A second service account for the child.** Keeps the child out of the worker's files if the
   data root is ACLed, but needs the worker to hold that account's credential, does nothing about
   network access, and leaves every world-readable file on the machine readable.
3. **Platform sandboxes:** a Windows AppContainer inside a job object; Linux user, network, mount
   and PID namespaces with a private root, with a sandboxed systemd unit as the fallback where
   unprivileged namespaces are disabled. No credential to hold, network denied by the kernel,
   file view reduced to what the sandbox is given.
4. **A separate sandboxing product** (a container runtime, bubblewrap, gVisor). Adds a dependency
   with its own licence and installation story on an isolated network, for what option 3 provides
   with operating-system primitives.

## Decision

Option 3. The child runs only inside a sandbox that provides every clause of the contract below;
if the sandbox cannot be established on a machine, extraction is **disabled** with a dashboard
alert and ingestion stops at "readable" (download only) rather than running unsandboxed.

### The contract (both platforms)

- **Files.** The child can read the .NET runtime, the Alexandria binaries and one per-job scratch
  directory containing a copy of the input, and can write only inside that directory. The blob
  store, database, secrets file, key ring, configuration and every other path are not visible or not
  accessible. The parent copies the input in and reads the bounded output out after exit, and the
  launcher deletes the directory before the job ends. The directory has a limit in bytes and in files, which the system imposes
  (a file system of a fixed size, or a quota on the identity the job runs under): a count taken by
  listing misses a file unlinked while it is open and a named stream, a limit on one file's size
  does not bound a directory of many, and a limit applied only once the child has ended is no limit.
  Nor may a sandbox rely on the signal by which Unix ends a process whose file grows too large: a
  hostile child ignores it and goes on with the next file, and the child of the self-test does the
  same. A limit is in time when the child is ended soon after it has gone beyond. How long it wrote
  before that and how long the clearing takes do not count: the self-test counts the time from a
  sign the child gives when it is beyond. Limits that come with a job, and the whole limit where the
  system has none to give, are held by the launcher's own count, and a launcher that limits by
  counting says how often it counts. The size of the system's limit is part of the sandbox's
  configuration, and the self-test sizes its attempt from it. Where a platform has no such limit for
  room held by a file deleted while open, its package says so as a gap: the wall clock bounds how
  long it lasts, not how much it is. A directory that cannot be removed is set aside, out of every
  child's reach, and counted. The launcher names it to the parent before the job ends, however the
  job ends, a cancelled or broken-off one included; the parent adds it up at once, and past a bound
  on what is set aside extraction closes. The parent also looks for itself for the directory the launcher
  named: one that is still there when the job is over, and that nobody said was set aside, closes
  extraction. The worker can see the scratch directory while the child runs, whatever the child's
  own view of the file system is: the self-test reads signs there that its child gives, and leaves
  others for it. The parent trusts nothing it finds there: it follows no link, opens nothing that is
  not an ordinary file, reads nothing beyond its limit, and treats the directory itself as hostile
  when it removes it. There is no second writable place: the child's temporary directory is the
  scratch directory, and its root, its home and its working directory are not writable. Storage that
  the mechanism itself gives a child (an AppContainer profile's own) is denied to writing, and where
  the mechanism can do without such storage none is made; the self-test tries it, and a write there
  is a breach. The child may also read what the runtime cannot start without and the platform shows
  to every confined process: on Linux a fixed list of system libraries, bound read-only, and on
  Windows the system directories granted to all application packages. Nothing of the installation's
  configuration or data is among them.
- **Network.** No network access of any kind, including loopback, so the child cannot reach the
  replication, inference, registration or database ports on the same machine. That covers both
  address families, datagrams, a socket in the file system (the database's is one), an abstract
  socket, a named pipe, and listening as well as connecting.
- **Inheritance.** The child inherits only its stdout and stderr (stdin empty or closed), as pipes or, where
  the service manager is the launcher, as files in the scratch directory, an explicit
  minimal environment block (runtime settings such as `DOTNET_GCHeapHardLimit`, nothing from the
  worker's environment), and no credentials, tokens or connection strings. The block is exact: the
  runtime's settings, the temporary-directory variables, which point at the scratch directory, and
  on Windows `SystemRoot`, without which a process can open no socket and a blocked network cannot
  be told from a broken child. A launcher that adds variables of its own removes them, and where
  the platform sets some for a confined process whatever the launcher asks, the launcher states
  them, so that the block the child finally sees is compared whole, name and value. They are stated
  in the configuration, a value there may stand for the job's scratch directory, and a stated
  variable replaces the expected one of the same name. The command
  line carries the scratch directory and nothing else: the extractor's name and the format reach
  the child in a small file the parent writes beside the input, and the child accepts each only as
  a plain token. The `extract` verb is a separate minimal entry point that never loads
  configuration, data-protection keys or a database context. It is hosted by the command-line
  program and not by the web host, whose start-up is where configuration is loaded.
- **Resources.** A wall-clock limit, a memory limit and a limit on the number of processes (of
  tasks, where the platform counts threads), with `DOTNET_GCHeapHardLimit` set in the child so the
  garbage collector fails cleanly before the operating system kills it. The memory limit and the
  limit on processes belong to the sandbox's configuration and not to a job, since some launchers
  can only fix them when they are installed. When a limit ends a job, every process of the job has
  ended before the launcher says so, and after every job, a cancelled or abandoned one included, the
  parent itself looks for the child the launcher named: while one is still there extraction is
  closed and no self-test runs. What that child started the parent cannot name; that it too has
  ended is what the self-test tries. The wall clock runs from the child's start, and waiting for a
  free identity, copying the input in and clearing up have bounds of their own. A process that
  detaches from its parent's group or job is ended like any other. No crash dump or core file of a
  child is written anywhere: a core limit of zero is not enough where the system pipes cores to a
  handler, so the launcher has to keep them from the handler as well, and on Windows error reporting
  is off for the child.
- **Other jobs.** A child cannot read, write, inspect or signal another job's child or scratch
  directory, whether that job runs at the same time or ran before it. Containment is to one uploaded
  file, not to the set of files being extracted at the moment. The worker counts as another job.
  That a process number exists may be seen; a process's command line, environment or owner may not.
  Where a launcher runs jobs under a fixed set of identities, the contract holds in each of them,
  and each serves one job at a time, until that job's directory has been cleared or named as set
  aside: the end of the child alone does not free it. A single name means that all jobs share it and
  are kept apart by other means. Nothing a job leaves in a shared place (a temporary directory,
  shared memory, an identity's own storage) reaches the next job.
- **Refusal.** At start-up, and whenever the sandbox configuration changes, the worker runs an
  **adversarial self-test**: a fixture extractor that attempts to read the secrets file, read a
  blob outside its scratch directory, write outside it, and connect to the loopback replication
  port, together with a second fixture, running at the same time, that attempts to read and write
  the first one's scratch directory and to find what an earlier job left behind. If the sandbox
  cannot be constructed or any attempt succeeds, extraction is disabled and the reason shown. The
  same fixture is a test in the continuous build on both platforms.

  The self-test is judged by the parent wherever the parent can judge: that a file was not changed,
  that a listener saw no connection, that the child and everything it started have gone, that the
  scratch directory was removed, that an output made into a link gave nothing back. A child's own
  word that it was refused is taken only where nothing else can be had. It tries the installation's
  real secrets file, configuration, key ring and ports, each of which is named to it or stated to
  be absent with the reason, and places outside the data root as well as inside it, so that a
  sandbox which hides only the data root does not pass. An attempt that could not be made is a
  failure, with two exceptions that only the parent may grant: where the machine has no loopback
  address of one family, reaching that address is not applicable; and where the worker itself finds no
  address and no route beyond loopback, reaching another address is not applicable. The machine's
  set of addresses is part of the configuration that was tested, so a new address closes
  extraction until the self-test has run again. No job runs while the self-test runs, nor under a
  configuration other than the one that passed. A document that is not extracted for this cause is
  told so in a few fixed words; what a child was able to do is shown to administrators only.

  The fixture is a program of its own that ships beside the product's, so that one grant covers
  both. It has no more rights than whoever runs it, does nothing without orders, and its orders are
  bounded in what they can ask. The orders carry the paths it is to try, which are the self-test's
  decoys and the installation's named targets. A file it makes outside its scratch directory has a
  name of one fixed form; outside that directory it changes or removes only files that hold the
  self-test's own marker text; it connects only to this machine, and takes no path that leads to
  another; it ends only a process of its own program that the
  orders marked; and it caps the time, memory and output it will use, in the program and before
  any act. Run by hand, it can do nothing its caller could not do without it.

  The configuration that was tested is named by what it consists of: the launcher, a digest of the
  unit's or the profile's settings, the system's version, the limits the system holds (memory,
  processes or tasks, scratch), the identities jobs run under (their names, or that each job has one
  of its own), the variables the platform sets, and the machine's addresses. A change in any of them
  is a change of configuration. The limits that come with each job are tried at the self-test's own
  values. The launcher says which identity ran a job, once the child runs under it, and the parent
  checks that against the owner of the child's process: against the names where they are fixed, and
  otherwise that it is not the worker's. Unless a single name is shared by all, it is also not one
  that another job still holds, because its child is there or its directory has been neither cleared
  nor named as set aside. The self-test tries every fixed identity, and lets the launcher
  choose for two jobs at once. An owner that cannot be read, because the child had gone before the
  parent could look, gives up that one job: it returns no output, and nothing is wrong with the
  document or shown of the sandbox. Where the child is still there and its owner cannot be read,
  extraction closes. The self-test wants one reading for each fixed identity, or one that stands for
  all where each job has its own, and one of each of the two whose identity the launcher chose.

### Windows

The child is started with `CreateProcess` using an extended start-up information block carrying
`PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES` for an **AppContainer** with **no capabilities**:
without `internetClient` and `privateNetworkClientServer` the container has no network, and
AppContainers are denied loopback by default.

The container is **per job**, not per installation. Access in this model follows the container's SID
and the ACL on each object, and a second process under the same SID has the same access, so an
identity shared by every job would let one job's child open another's scratch directory if it knew
the path. The SID is made from a name derived from the job's identifier, and read and write on that
job's scratch directory are granted to that SID alone. The installer grants read on the installation
directory to `ALL APPLICATION PACKAGES`, since it holds binaries and nothing secret; nothing else is
granted, so the data root and secrets are inaccessible whatever the worker account could read.

A container **profile** brings writable storage of its own, files and a registry key, and the
contract allows no second writable place and has none made where the mechanism can do without. So
the worker makes no profile if a container can be started from the derived SID alone. Whether it can
is not known and is the first thing P1A-7 measures. If it cannot, the worker makes a profile for
each job (`CreateAppContainerProfile`), denies the child writing to all of its storage, and deletes
the profile when the job ends (`DeleteAppContainerProfile`); profiles left by a crash are removed
when the worker starts. That writing can be denied there, the registry key included, and that the
deletion removes the storage, are to be measured too. If it cannot be denied, the clause of the
contract comes back for a change before anything is built on it.

If a profile has to be made and one for every job proves too slow, which phase 1 measures, the
fallback is a fixed pool of slot profiles. They are fixed identities: each is used by one job at a
time, until that job's directory has been cleared or named as set aside, and nothing may be written
to their storage either.

The handle list attribute (`PROC_THREAD_ATTRIBUTE_HANDLE_LIST`) restricts inheritance to the two
pipes. The process is placed in a **job object** with `JOB_OBJECT_LIMIT_PROCESS_MEMORY`,
`JOB_OBJECT_LIMIT_ACTIVE_PROCESS` of one, `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`,
`JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION` and `JOB_OBJECT_UILIMIT_ALL`, and the parent kills the
job on timeout. All of this is P/Invoke into Windows APIs; no library is added.

### Linux

The primary mechanism is **namespaces** through `unshare(1)` and `setpriv(1)` from util-linux,
present on every supported distribution: a new user namespace mapping the worker's uid to root
inside it (a privilege that reaches nothing outside the namespace), a new **network namespace**
containing only a down loopback interface, a new mount namespace in which the launcher builds a
private root on a tmpfs with the runtime and binaries bind-mounted read-only and the scratch
directory read-write, then `pivot_root`, and a new PID namespace with `--fork --kill-child` so the
tree dies with the launcher. The private root is made read-only before `exec`, so that it is no
second writable place. A new IPC namespace keeps shared memory from outliving a job, and the old
root is unmounted after the pivot, so that nothing of the host is readable at another path. Before
`exec`, `setpriv` drops every capability from the bounding and inheritable sets and sets
`no_new_privs`. Memory, process and wall-clock limits come from a cgroup v2 `memory.max` and
`pids.max` on a delegated subtree and a parent timer; the scratch directory's room is limited by a
file system of a fixed size, whose maker is an open point below; no core of the child is written or
handed to a handler, for which a core limit of zero is not enough; and a `/proc` of the new PID
namespace is mounted, without which a process there cannot name its own. `--kill-child` covers the
launcher's death and not the worker's, and the launcher has to die with the worker too, or a worker
that crashes would leave a child running without a timer. `setpriv --pdeathsig` is the means at hand
and an open point below. .NET cannot call `unshare` on itself, because the runtime is multi-threaded
before `Main` and `CLONE_NEWUSER` requires a single-threaded caller, which is why the launcher is an
external tool rather than a P/Invoke.

Where unprivileged user namespaces are disabled (`user.max_user_namespaces` of zero, the
`kernel.unprivileged_userns_clone` sysctl, or a distribution's AppArmor restriction on unprivileged
user namespaces), the installer offers the fallback: a **systemd template unit**
`alexandria-extract@.service`, started by the worker over D-Bus under a polkit rule that lets the
worker account start and stop exactly that template. The unit:

- runs as one of a small pool of dedicated unprivileged **slot accounts** (`alexandria-extract-1`
  and so on) that own nothing, one job at a time each, the instance name being the slot. Two
  jobs running together therefore never share a user, and cannot signal or inspect each other.
  `DynamicUser=` is not used: the worker cannot grant an unpredictable user access to a per-job
  directory without making it writable by everyone. The worker creates the scratch directory
  with the group of the slot's account and no access for others. When the job ends the directory
  is emptied as the slot's account, since the worker cannot remove what that account's own
  directories hold, and then removed. The emptying is a second template unit,
  `alexandria-extract-clean@.service`, which the same polkit rule lets the worker start: it runs
  as the slot's account, takes no argument, and removes what the scratch directory of its slot
  holds, by the entries' own names, whatever bytes those are;
- sets `TemporaryFileSystem=/:ro` with `BindReadOnlyPaths=` for the runtime, the
  installation directory and the fixed list of system libraries, and `BindPaths=` for the one
  scratch directory, so the rest of the
  host's file system, the sockets under `/run` included, is not there at all. `ProtectSystem=`
  alone would leave it readable;
- sets `PrivateNetwork=yes` and `RestrictAddressFamilies=none`, with `DOTNET_EnableDiagnostics=0`
  in the child so that the runtime opens no diagnostic socket. A private network does not
  isolate a Unix socket reachable through the file system, such as the database's;
- sets `ProtectProc=invisible`, `ProtectHome=yes`, `NoNewPrivileges=yes`, an empty
  `CapabilityBoundingSet=`, `SystemCallFilter=@system-service`, `SystemCallErrorNumber=EPERM` (so
  that a filtered call is refused and does not kill the child), `MemoryMax=`, `TasksMax=` (which
  counts threads, so the limit on processes is stated there in tasks), `LimitCORE=0` (not enough by
  itself, see the contract), `PrivateIPC=yes` and `RuntimeMaxSec=`, and gives the unit a `/proc` of
  its own. The scratch limit is a file system of a fixed size for each slot, made at installation,
  or a quota on the slot's account. `LimitFSIZE=` is not set: it bounds no directory, since a limit
  on each file is no limit on the room, and a small one may keep the runtime from starting, which
  has not been tried. A child that is ended for a file's size all the same is reported as over its
  scratch limit. `PrivateTmp=` is not set: under a temporary root there is no host `/tmp` to hide,
  and a private one would be a second writable place outside the scratch directory and its limit.
  The unit removes the variables the service manager adds to the environment, and takes no argument
  but its instance name, the extractor and format being read from the scratch directory. Transient
  units are not used, since the right to start one is the right to run anything as root;
- sets `StandardInput=null` and directs `StandardOutput=` and `StandardError=` to files in the
  scratch directory, never to the journal, since a parser may print fragments of a document when it
  fails. Their size is limited by the scratch directory's own limit alone; the parent reads only
  their start.

The option names and their behaviour on the supported distributions are confirmed by the
adversarial self-test in phase 1. If
neither mechanism is available, extraction refuses to run.

**Distributions that restrict unprivileged user namespaces by default.** Ubuntu from 23.10 applies
an AppArmor restriction to unprivileged user namespaces, on desktop and server installs alike, so
on a stock install the namespace launcher fails and the "fallback" above is the normal path. The
installer detects the restriction and installs the systemd template unit and its polkit rule,
which needs root once, at install time, as the service units themselves do. The alternative it
offers is an AppArmor profile for the launcher that grants `userns`, which keeps the namespace
mechanism. Which of the two is the default on such distributions is decided when both have been
validated; both are unverified today.

**Development machines.** `dotnet run` on a developer's Linux machine has no installer, so the
repository carries `tools/dev/install-extract-sandbox.sh`, which installs the same template unit
and polkit rule for the developer's own account with one `sudo`. Without it, on a machine where
namespaces are restricted, extraction refuses to run: uploads are stored, downloadable and shown
as "not extracted: sandbox unavailable", and everything that does not need extraction works. There
is deliberately no switch that runs the extractor unsandboxed, in development or anywhere else,
because a switch that exists is a switch that ends up set in production. macOS has neither
mechanism, so there extraction does not run at all; it is a platform for developing everything
else.

### Containers

Neither Linux mechanism can be assumed inside a container: a default container runtime usually
forbids creating user namespaces and runs no systemd, so an application container built naively
would refuse to extract. The container images planned for a later phase therefore use the
**container boundary itself as the sandbox**. Extraction runs in a dedicated container, separate
from the application container, started with no network (`--network none`), a read-only root
filesystem, every capability dropped, `no-new-privileges`, a memory limit, and one volume: a
scratch volume shared with the worker and nothing else (no data root, no secrets, no database
socket). The worker places a job directory on the scratch volume and the extraction container
runs one child per file and writes the result back; there is no network path between them. Each
extraction container processes **one job at a time** and the scratch volume holds only that job,
so a compromised child cannot read another file in flight; throughput is added with replicas, each
with its own volume. The contract and the adversarial self-test are unchanged, and the worker
still refuses to extract if the self-test fails. This pattern is validated when the images are
built; until then containers are not a supported deployment.

## Consequences

- The "no database or network access" promise is enforced by the kernel, not by the absence of
  code paths, and a parser compromise is contained to a copy of one file and an empty directory.
- The installer gains platform checks (AppContainer availability, `unshare` and user-namespace
  availability, systemd and polkit for the fallback) and installs the template unit and polkit rule
  on Linux when needed; the prerequisite checks report which mechanism will be used.
- Start-up is slightly slower per extraction (container and namespace set-up, expected to take tens of
  milliseconds), which is irrelevant against parsing time.
- The self-test fixture is part of the test suite and of every installation, so a regression in
  sandboxing is detected before an untrusted file is parsed. A program whose purpose is to attempt
  what must be refused therefore ships; the bounds on its orders in the contract are what make
  that acceptable.
- Both mechanisms are to be validated in phase 1 against the pinned .NET version and the supported
  distributions, in particular the AppContainer's access to the runtime directory, the behaviour of
  `unshare` under each distribution's default restrictions, and the latency of the systemd path.

## Open points and duties of the sandbox packages

What follows is not settled by this record, or is owed by whoever builds a sandbox. What else these
packages owe is listed in [the review record of P1A-3](../../implementation/reviews/P1A-3.md).

Both packages:

- The name of a scratch directory ends with the job's identifier as 32 digits, one for each run, and
  the directory lies where the worker can list it, so that the parent knows at once whose directory
  it sees. The self-test refuses a sandbox that names one otherwise.
- A child is ended at once, and not by the slow stop of a service, which asks first and waits. That
  holds for the unit's `RuntimeMaxSec=` as well.
- No attempt of the self-test covers crash dumps, so each package shows by a test of its own that
  none is written.
- A launcher ends what an earlier run of the worker left, and shows that by a test of its own too.
- A job that ends before its child starts, such as one whose input is too large, names no directory.
  Each package shows by a test that it leaves nothing of the document behind.

Windows (P1A-7), to be measured:

- Whether a container starts without a profile; if it does not, whether writing to all of the
  profile's storage can be denied, and whether deleting the profile removes that storage.
- What the platform sets in the environment of a confined child. A variable that points into a
  profile's storage cannot be stated today, since a stated value can stand for the job's scratch
  directory only.
- Whether room held by a file that is deleted while open can be bounded. If it cannot, the package
  states the gap.
- What a datagram `connect` to another address answers in a correct container. The self-test counts
  success as a breach.
- Whether a directory that another program holds open stays listed for a moment after it is removed.
  The parent looks once, at once, and would close extraction for a sound sandbox.

Linux (P1A-8), open:

- **Who makes the file system of a fixed size** for the namespace launcher. What an unprivileged
  launcher can make lies in memory and counts against the memory limit, and it may be visible only
  in the child's own mount namespace. The worker would then have no way to read the output after the
  child has ended, nor to exchange files with a held child during the self-test, and the contract
  wants the worker to see the directory while the child runs.
- **How the launcher dies with the worker.** The setting that `setpriv --pdeathsig` makes follows
  the thread that started the launcher and not the process, so the end of a pool thread could kill a
  healthy child. Whether the setting survives the new user namespace is not known either. The
  package shows by a test that a child ends with the worker, and that a long job outlives the thread
  that started it.
- **What keeps a core from the system's handler**, in both mechanisms, where the system pipes cores
  to one.
- **How the unit learns the name of the scratch directory.** The name ends with the job's
  identifier, so it is a directory of the job's own inside the slot's file system, and the unit
  takes no argument but the slot's name. What is set aside inside a slot's file system takes that
  slot's room, and is in the next child's reach if the unit is given the whole of it.
- **The worker sees the processes of the slot accounts.** A process that is hidden from the worker
  looks gone, and the parent's look for a child that stays rests on seeing it.
