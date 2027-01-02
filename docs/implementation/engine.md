# The harness engine

The engine (`tests/Alexandria.Simulation/Engine`) implements the simulation contract. It builds
worlds, moves clocks and bytes and chooses orders, all from the world's seed. Everything a rule
decides is asked of the product through one seam, the site host (`Hosting/ISiteHost.cs`).
`Product/ProductSite.cs` is the product's host; every member the product does not have yet
throws `SiteHostNotImplementedException`, which the engine turns into the contract's
`NotImplementedException`. Tests obtain the engine from `Simulations.Factory`; the variable
`ALEXANDRIA_TEST_PROVIDER` (`sqlite`, the default, or `postgres` from P0-19) chooses the database.
The value `reference` chooses the reference model of P0-7 instead of the product: its own site host
and its own provider, whose "database" is only a key to an in-memory store (`tests/Alexandria.Simulation/Reference`).
A seed written by the model is a name for an immutable value held in a vault of the process: acceptable for now,
and the one place the model does not write its rows out as bytes.

## The seam, member by member

`ISiteProduct` (no instance): `CreateHost` P0-8; `Model` P0-9 (the tables, read from the EF Core
model with the role each column is mapped with, and the change types the handlers register with
their rows of the X-9 table), extended by each package that adds a table or a handler, and since
P0-13 the removals the purge rules declare (since P0-14 a conversation's purge, removing
conversations and messages, and the message's column `IsRedacted`); `DescribeSeed` and `FindText`
in a seed P0-11 (the seed's rows read as the host reads an instance's, and every text value of
every column); `FindText` in a database P0-13 (every column of every row of every table, as the
column stores it).

| `ISiteHost` member | Product procedure | Package |
|---|---|---|
| `Initialise` | starts the first site: first incarnation, bootstrap administrator | P0-8 |
| `Start`, `Stop` | restart after a stop; stop or crash. `Start` is never called on a new instance | P0-8 |
| `Write` | `ConfigurePeer` (register), `CreateProject` | P0-8 |
| | built in P0-9: `UpdateProject`, `CreatePage`, `UpdatePage`, `Move`, `AddRevision`, `CreateDocument`, `UpdateDocument`, `AddAttachment`, `CreateLabel`, `CreatePrincipal`, `UpdatePrincipal`, `SetCredential`, `SetMember` (every relation), `CreateModelProfile`, `UpdateModelProfile`, `SetPolicy` (both), `WriteAuditEvent`, `CreateConversation`, `AddMessage`, `SetGlobalSetting`, `ConfigurePeer` (enable, disable) | P0-9 |
| | built in P0-10: `AcceptSkew` (the override of T-6) | P0-10 |
| | built in P0-12: `Delete`, `Restore`, and `AddRevision` through the editor or the API | P0-12 |
| | built in P0-13: `Expunge` of named projects, pages, documents, revisions, versions and attachments | P0-13 |
| | built in P0-14: `Expunge` of named conversations and of every conversation of a principal, `DeleteConversation`, `DismissConversationFlag` | P0-14 |
| | built in P0-15: `CreateChunkingConfiguration`, `CreateEmbeddingSpace`, `SetEmbeddingRole`, `PublishGeneration`, `PublishEmbeddings` | P0-15 |
| | built in P0-16: `ConfigurePeer` (deregister) | P0-16 |
| `RunJob` | chunk collection and the embedding reconciler P0-15; retention and pruning P0-16 | P0-15 |
| `SetBuild` | unknown types and removal versions P0-9; the re-projection of a changed rule version P0-12 | P0-9 |
| `PullEverything` | the product's own pull loop (`SiteService.Pull`), built from the steps below | P0-9 |
| `OpenPull`, `PullChanges`, `PullChunkSets` | the steps of a pull (`SiteService.OpenPull`, `PullChanges`, `PullChunkSets`); the chunk sets of G-8 P0-15 | P0-9 |
| `Respond(caller, request)` | the read-only incarnation call, and the refusal of a site never registered | P0-8 |
| | the responder of the exchange: the handshake and batches, and the refusal while in maintenance or opened isolated; skew needed nothing of it (P0-10: the responder judges no buffer); the merge of the request's incarnations and fences and self-fencing before the answer P0-11; chunk sets P0-15; nothing served across a pruned gap P0-16 | P0-9 |
| `ReceiveForged` | the host builds the forgery from the original; `SiteService.ReceiveOutOfStream` admits and judges it, moving no cursor; refused before an adoption P0-11 | P0-9 |
| `LoadSeed` | first form: start, load rows and cursors, incarnation call, adopt, capture the mark; the restore state machine's load and adoption P0-11 | P0-8 |
| `CompleteRestore`, `ExportSeed` | first form: the open check against the mark; rows and starting cursors; the adoption attempted again, a pending mark, isolated, degraded and retired openings P0-11; an export refused as not adopted P0-17 | P0-8 |
| `RestoreBackup`, `EnableReplication` | the load and adoption of a restore, its isolated and degraded openings; enabling after isolation, with a fresh adoption where the peer holds a higher incarnation | P0-11 |
| `State` | registers P0-9 (purge set and revision stubs P0-13, a message's redaction P0-14, derived rows P0-15); projections P0-12 (orphaning P0-13, per source P0-15) | P0-9 |
| `Removals` | the record of every removal of a replicated row, kept where rows are stored; the purge's removals, each naming its purge, P0-13 | P0-9 |
| `RecomputedProjections`, `Derived` | P0-12; P0-15 | P0-12 |
| `Replication` | clocks, mode, read-only, last HLC, peers, incarnations from site rows, cursors | P0-8 |
| | cursors as the exchange moves them, the buffer, peers' reports, the build P0-9; fences, the fenced reason, the steps of a restore, an instance with no incarnation P0-11; a peer deregistered, whether each peer is current (X-3), the fence of the deregistered refusal P0-16 | |
| `Log`, `Report` | own rows and the alerts of T-5 P0-8; dispositions, rejections, a peer that has not registered this site, changes buffered as unknown, lag P0-9; deferral for skew, the override, both conditions of the drift alert with their figures and the dashboard figure P0-10; the alert of a fenced instance P0-11; that projections may differ and the alert of a peer below the minimum rule version P0-12; the forms whole, stub and quoted text blanked, and the orphans P0-13; the form redacted and the conversations flagged for a further request P0-14; the alerts of G-3 and G-8 P0-15; lost history, a wait on a purge buffered as unknown, stubs without a purge, the alert of the deregistered refusal, and the age of the oldest change each peer holds back P0-16 | P0-8 |

A host receives a `SiteHostContext`: its `SiteRef` and site identifier, the directory of site
names, its `SiteDatabase` (provider name and connection string, no EF Core type), its machine's
sources (`TimeProvider`, `IMonotonicClock`, `IClockSynchronisation`, `IIdentifierSource`,
`IRandomSource`), its build, the settings and `IInterleaving`. What crosses between instances is
bytes (`ExchangeMessage`, `SeedFile`) or the contract's immutable values. `Respond` is told the
calling site as a `SiteId`: a transport knows the site from its certificate, not which instance
calls, so no answer can depend on the engine's instance numbers. The reference model of P0-7
implements the same seam with a provider of its own whose "database" is a key to its store.

**A new instance is started by its procedure.** `Initialise`, `LoadSeed` and `RestoreBackup` each
start the service as part of the procedure, in the order the rules decide (I-9: nothing is
written under the old incarnation before adoption). `Start` is for restarts only.

**As built in P0-8.** The host composes one `SiteService` (`Alexandria.Replication.Sites`) on an
`EfSiteStore` (`Alexandria.Infrastructure.Persistence`) over the instance's database, with the
machine's sources. Every member it implements calls one procedure of the service and maps values;
the rules are in `Alexandria.Core` (the guard, the HLC, the stamp) and `Alexandria.Replication`.
The race scheduler's yield is `Product/InterleavingInterceptor.cs`, an EF Core
`DbTransactionInterceptor` the host passes in `SiteDatabaseSettings.Interceptors`; every write is
one transaction begun asynchronously, so each local write yields exactly once.

**As built in P0-9.** The host is split by the parts of the seam (`Product/ProductSite*.cs`).
Every write maps the contract's action to one handler of `SiteService`. A pull's steps are the
service's: the handshake is a transaction at each end; each batch is a request, answered from a
read transaction at the responder, then one transaction at the puller; nothing holds a
transaction while a message is in flight, so a pull yields once per transaction at either
instance. `StopAfterApplying` is a batch observer the host gives `PullChanges`, which throws
inside the batch's transaction after that many changes, so that it rolls back; the host then
answers `PullerStopped`. A forged change takes the sequence 2^62 plus a count of the host's
forgeries in its original's stream, a new identifier from the instance's source and the
original's HLC; a second write is an `Update` of the original's row with other content, and of a
message in the redacted form, which has none, with another role, the form kept. A batch
ends at a change rejected as above a fence, and the received cursor stays below it (lead's
ruling), so a second fetch of that stream is answered from the same place, which the engine fails
as a delivery that does not advance. Since P0-11 the handshake merges what the responder reports
before it selects, and selects every stream no further than the fence the puller then holds, so a
fetch the engine makes from the handshake's selection never asks for a change above a fence: a
batch meets one only when a faulty responder serves beyond what it was asked, or a fetch is made
without a handshake, and the rejection then stays one record however often it is fetched.

**As built in P0-10.** `Write(AcceptSkew)` maps the origin's `SiteRef` to its identifier and
calls `SiteService.AcceptSkew`, one transaction under the exclusion: the guard judged first, the
origin's deferred changes passed through the skew check and judged on, the watermarks, then the
audit event stamped from the clock they advanced. `Report` maps the new alert kinds, each alert's
figure, and the dashboard's `HlcAheadOfWallClock`. `Replication` needed nothing new: the buffer
already carries the reason `ClockSkew`. The skew check reads the wall clock once per transaction,
as the receiver did already, so a batch is judged against one reference time. Before a batch of
a stream is judged, that stream's changes held for skew are judged again in coordinate order, so
that no later change of the stream overtakes one held for skew (lead's ruling after the review).

**As built in P0-11.** Each side of an exchange merges, under the exclusion, the incarnations and
fences the other reports into its site rows (`IncarnationMerge`): the responder in the
transaction of its handshake, before it answers, and the puller in the transaction that evaluates
the answer, before it selects. A merge that retires the instance's own incarnation fences it at
what it has written; the answer says so once (`PullAnswer.Fenced`), and the host passes both flags
into the `PullHandshake` and the `DeliveryReport` of the product's loop. Every write reads the
fence under the same exclusion before it takes a sequence, which is what C-117 races. A site of
which no row is held yet has nothing to merge into; its row arrives with its own stream.

`RestoreBackup` starts the service on the database the engine restored and calls
`SiteService.RestoreBackup`: a load transaction of site-local rows only (the counter loses its
incarnation and its evidence, a cursor is kept for the incarnation the backup last wrote under,
and `SiteState` records the load, the options and the phase), the incarnation call, and the
adoption in one transaction. An isolated restore that does not stop is then completed by the
product itself and opens isolated; a restore that rejoins returns `Adopted`, and the engine
replays and completes it. The host keeps the channel it was given at a restore, a seed or an
enable, as a service keeps its configured peer: `CompleteRestore` and `Start` pass it, so that an
adoption refused as uncorroborated, or a load interrupted before its adoption, is attempted again
from the database alone, and a restore whose peer was out of reach captures its mark when the peer
answers, adopting afresh first where the peer now holds an incarnation of the site adopted above
its own, as enabling does. This is a limit of the harness, not of the product: the channel kept is
to one peer instance, so once that instance is replaced a retried adoption or a capture of the mark
sees the peer as out of reach, where a product that dials its configured peer would reach its new
instance. A refused adoption is reported `Replaying` with its refusal (lead's ruling), and an
instance loaded and not adopted is observed with the empty identifier as its current incarnation.

Since decision 98 a restore that rejoins, and an enabling, opens only once the peer's current
incarnation has reported to it since its load (I-10, I-6): `SiteState` keeps the last such report,
with the incarnation that gave it (`PeerReportedBy`, `PeerReportedHeads`), heard wherever this site
knew the sender as the peer's current incarnation as it compared (`GoneBackCheck.Judge`): in a
handshake on either side, or in the answer to the incarnation call. The heads include those of this site's
streams whose incarnation the peer does not know, which `PeerReportedUnknown` marks (decision 154): they are
compared and counted as any other, and a stream so marked, other than the one the site writes under, of which the
peer has received more than this site is the alert `OwnChangesLacked`. The report counts only while
that incarnation is still current here. An answer of an instance known to be older sets
`OlderPeerAnswered`, and the open check then opens degraded on the operator's acknowledgement, or
waits; a seed, and a restore whose rows hold the peer deregistered, are not held back. A backup that
holds no `Site` row of the peer therefore opens one exchange after the one that brought that row, and until then
knows an older instance, for the two things said below, by what is kept until the row comes. The same
report bounds what an older instance is asked for and admitted, of a stream of this site the
instance does not write under (`GoneBackCheck.Withheld`, in the handshake's selection and in each
batch's transaction). An older instance that shows such a stream has parted, in a handshake's
report, a request from another change or the answer "holds another", adds it to
`SiteState.PartedStreams`, one per stream at the lowest sequence told, which `Report` raises as
`StreamParted` with the stream and sequence as its `Position`; a restore of a backup keeps them, a
seed starts without. An isolated restore pointed at a peer its rows hold no row for keeps it as
`PeerToRegister` from its load, as a rejoining restore does, and registers it only when enabled.

Since decision 146 an instance known to be an older one of the peer gives a restore no mark, and what it
has pruned stops no restore. `SiteState.MarkGivenBy` keeps which incarnation gave the mark, and every
reader asks `SiteService.MarkIsPending` rather than the field `MarkPending`: at a restore that has not
opened the mark is pending as well once the peer's row shows its giver retired, or would with the answer
under judgement merged. The mark is not taken away when that is learned, since what tells the site may be
the row that a batch brings; a restore that opens degraded then sets the field. To an enabling the
answer of such an instance is none (`PeerCallFailure.OlderInstanceAlone`). `RestoreProgress.WaitsForCurrentInstance`
is what the restore tool has to say of a restore that only an older instance answers. An instance that has
stopped, gone back or at pruned history, applies nothing of an exchange that was under way
(`StoppedInstance`, asked in every transaction of one), and a pull answers by how the instance stands when
it ends (`SiteService.AsItStands`; decision 147). The direct tests are in `OlderInstanceMarkTests` and
`StoppedInstanceTests`.

A site that does not hold its peer's `Site` row knows no instance of the peer to be older or the current one, but
for two things a restore asks (decisions 148, 150 and 162): what an older instance has pruned stops no restore, and
its answer leaves the peer out of reach. For these `GoneBackCheck.OlderWithoutRow` merges the reports kept until
the row comes (`PendingIncarnations`), in their order, with the one in hand as the last. There the last answer
decides whether the peer is out of reach, but for an answer to a completion's call that finds a mark standing,
which can put the peer in reach and never out of it (`CaptureMarkTransaction.WithoutMark`). Of an exchange at such a
site the last answer and the last request are kept on the peer's row, whoever gave them (`ReportUse.Kept`), and lift
and end nothing but the alert of a refusal as deregistered. When a batch brings the row, its transaction ends with
what the handshake could not decide, in this order: the kept incarnations are merged (`IncarnationMerge.MergeKept`);
what an older instance gave goes, item by item (`PeerWord.RowArrived`); and, where the peer's current incarnation
answered the handshake of that pull, the fence lifts and the alert ends, but for a refusal recorded since, the peer a
restore has yet to register is registered, and its new row records the pull, unless another exchange was answered
since (`SiteService.JudgeWhereTheRowArrived`). Where an operator has registered the peer since the handshake, no pull
is recorded, as at a site that held the `Site` row all along. "Since" is read from `ExchangeOrder`, which is kept in
memory, and the caller hands the handshake's answer on (`HandshakeResult.Answer`, an argument of `PullChanges`): a batch without it
belongs to no pull and decides nothing. A restore whose own rows hold its peer deregistered opens as a site with no peer does, over anything
that waits in its buffer (decision 157). The direct tests are in `PeersRowArrivesDirectTests`.

Since decision 165 an attempt asks in one order, at a load, a completion, an enabling, a start and a seed: whether
the site has gone back, then whether the peer has pruned what is needed, then the clock and the counter. An
enabling that finds the restore stopped at pruned history, before its call or after it, reports that step, with the
incarnation where one was adopted, and no refusal, and stores nothing; one that the check itself refuses reports the
same and keeps nothing of the answer but the end of a refusal's alert (decision 168). The direct tests are in
`EnablingsSideBySideDirectTests` and `RefusedEnableReportTests`.

Of two attempts at one adoption, a start's and a completion's or two completions', the second may find that the first
has adopted, or that it has stopped the load at pruned history. It adopts nothing in either case, and what its own
call was told is recorded all the same (decisions 142 and 147): a refusal as deregistered with its fence and its
alert; an answer that shows that the site has gone back by stopping it as that; and any other answer by ending the
alert of an earlier refusal (`AdoptTransaction`, and its `FindsTheLoadStopped`). The direct tests are in
`AnswerThatFindsTheLoadAdoptedTests`.

Since decision 148 the operator's acknowledgement of a degraded opening counts only with a load that
rejoins (I-6). The load records `SiteState.OpenDegradedIfUnreachable` as not given where it does not
rejoin, rather than the open check asking `Rejoin`, which an enabling sets. The direct tests are in
`AcknowledgementOfALoadTests`.

Since decision 149 a seed is checked for pruned history at its handshakes alone (I-7). The answer to a call
that finds it adopted by another attempt meanwhile makes no such check
(`CaptureMarkTransaction.WithoutMark`); everything else that is done with that answer stays, and it is asked
first of all whether the site has gone back (I-10). A restore is checked at its adoption, at every
handshake, and on every answer to a completion's call: in `CaptureMarkTransaction` where its mark is
pending, and in `WithoutMark` where another attempt has taken the mark. A start's call that finds the
restore adopted goes the same way, through `AdoptTransaction`. The direct tests are in
`AnswerThatFindsTheLoadAdoptedTests`.

None of these checks asks the fence that the site's rows hold (I-7, decision 150): `PrunedHistoryCheck`
compares the head and the lowest sequence of the report with what was received, and
`ReplayNeedsWhatIsPruned` adds the mark. The alert of pruned history that an exchange's report raises at a site
does ask it (`SiteService.Observe.cs`). The direct tests at a mark that stands are in
`PrunedAtAStandingMarkTests`.

Since decision 106 a report of how far a side has received a stream names with it the changes of the
stream that side holds in the buffer for a missing dependency, each by its sequence and identifier
(`Waiting`, on `ReportedIncarnation` and on `ReceivedStream`; I-10). `SiteState` keeps what the peer's
current incarnation last named (`PeerReportedWaiting`) with the report above, and only as long as that:
the next report replaces it, one of a build that names nothing included, and an answer an adoption takes
its marks from ends what an earlier one named. It is kept so that the open check, a transaction of its
own that asks the peer nothing, can judge a seed after a restart too: a seed opens short of a mark where
it has received every stream to its mark and every change at or below a mark it holds in the buffer waits
for a missing dependency, for no entity a buffered purge names, and was named so by its exporter's
current incarnation (I-7; `OpenCheckTransaction.WaitingAtTheExporterToo`). An embedding set waiting for
its generation is no part of this. The changes a seed opens over are kept as `OpenedOver`, since the
buffer does not show which they are: `Report` gives them as lost history at once, and other waiting
changes at the bound (D-10). A change that comes to wait for anything else is taken out, so that a later
wait for a dependency is a new one, and a restore of a backup starts with none, since it is no seed. A
restore left with no peer records there what it opens over too (decision 157). The
direct tests are in `SeedOverWaitingDirectTests`.

The high-water mark of a stream is the highest sequence some holder in reach has received: what the
loaded rows hold and the head the peer reports; a fence bounds admission and never the mark (lead's
ruling). Step 3, the pruned-history check, is built for what phase 0 has: every report of an
incarnation, in the exchange and in the incarnation call, carries the lowest sequence of its
stream the reporting side can serve (its first change row, or the sequence after what it holds
where it holds no row, as after a seed). A restore that rejoins, and a site that enables, check it
on the incarnation call before anything is written: a stream the peer can serve only from above
what the site holds reports `PrunedHistory`, with no refusal, and the site stays where it was (in
maintenance and not adopted, or opened isolated). A running site never selects such a stream from
that peer, which would apply changes across a gap; the contract's alert `PrunedHistory` names the
peer and stands while the peer's last report shows one. Since P0-16 the same report answers from
what was pruned (see below). The alert is judged when it is asked, against what the site holds and
the fences its rows hold then: of a retired incarnation's stream the site needs nothing above the
fence it knows, whatever head the report gives, since a change above it is rejected (I-2), so the
alert begins only when that fence rises and something at or below it is still lacking and cannot
be served (I-7; decision 84, finding 156). The stops at step 3 (at an adoption, an enable, a
captured mark and a replay's handshake) still read the reported head as it is.
At an adoption the clock merges the adoption HLCs the peer reports for incarnations of this site
only (lead's ruling on I-6): another site's HLC reaches the clock only through changes that pass
the skew check. A load merges one more, whether or not anyone answers: the adoption HLC its own
rows give for an incarnation of this site, which the site's own `Site` row holds and which the
instance the rows were taken from may have learned by report without its clock moving (I-5). The
load's clock is the last HLC of that instance (a backup's counter, a seed's clock) raised by that
HLC (`SiteService.LoadedLastHlc`), and the adoption is judged against it (T-5) and stamped above it;
no other HLC of any row raises it, neither a stub's nor another site's adoption HLC (T-5, I-6;
decision 84, finding 155).
`EnableReplication` makes the incarnation call; it adopts afresh only where the peer reports an
incarnation of this site adopted above the isolated one, and otherwise keeps it; either way it
captures the mark and returns `Adopted`, so the engine replays and completes. A peer that cannot
be asked leaves the site opened isolated, with no refusal; a site not opened isolated is refused
as invalid before the peer is asked anything, so no answer of the peer is recorded (finding 150).
The answer's wall clock is evidence about the site's clock either way (T-5; decisions 84 and 85,
finding 157): a fresh adoption reads it in its guard, and an enable that keeps its incarnation,
once it commits, accepts on it a time that awaits corroboration after a reboot where it agrees
within the bound, the bound included, through what an exchange's corroboration uses
(`SiteService.AcceptedOnAgreeingPeerClock`). What is stored is the counter's accepted time and
the readings of that corroboration, as an exchange stores them; no audit event is written, nothing
replicated, and nothing a backup or a seed did not already carry. A time that does not await is
left as it is, with no corroboration recorded, as the fresh adoption's guard leaves it. An enable
stopped at step 3, or refused at its fresh adoption, accepts nothing; nor does one given no answer.
A completion's call that captures a pending mark accepts a time only where it adopts afresh, in
that adoption's guard; the capture alone accepts nothing (not ruled).

**As built in P0-12.** The projections of P-2 to P-7 are pure functions in
`Alexandria.Core.Projections`. Their results are stored where the data model keeps them, as
shadow columns of the replicated tables with the role `Projection` (the key, liveness and
unseen-content flag of a project; the effective parent, displacement and liveness of a page; the
liveness of a document), so that no row record a rule reads has a projected member; a change's rule
is given `IRuleContext`, which reads and writes rows only. The revision graphs (P-4) and the
liveness of attachments (P-7) are stored nowhere, as the data model says, and are computed where
they are read. After each change a rule applies, at a local write (`StampedWriter.Record`) or at a
receiver (step 5 of `Receiver.Judge`), `IncrementalProjection` recomputes, in the same transaction,
what the rows the change wrote could have changed, reading the stored projections of everything
else; `Reprojection` recomputes everything from rows alone, and is what `RecomputedProjections`
observes, what a seed load stores and what `SetBuild` stores when the rule version the stored
projections were computed under (kept in `SiteState`) is not the build's (`SiteService.Upgrade`;
a start does the same). In the same transaction `LastSuccessIncarnation` is emptied for every peer, so that no
pull answered under the earlier rules counts for X-3, and the rest of the last pull stays; and the load of a
backup stores them where its version is not the build's, before the instance asks its peer anything or opens
(P-9, decision 163; `RuleVersionDirectTests`). The two share the functions and the reading of rows as their inputs, and
nothing else. `State` maps the stored projections, and the projections per source (P0-15) and
orphaning (P0-13) stay empty until those packages. `Write(Delete)` and `Write(Restore)` call the
handlers of `Writes.Liveness.cs`; `AddRevision` passes `ThroughEditor`. `Report` maps
`ProjectionsMayDiffer`, from the rule versions the peers last reported, and the alert
`PeerBelowMinimumRuleVersion`.

**As built in P0-13.** The purge set is the replicated table `PurgedEntity` (`PurgedEntityRow`,
keyed by the purged entity), merged by `PurgeRecord.Merge` (X-1); `State` maps it to the contract's
`PurgeRecord`, and a purged revision's or version's stub row is the revision's own row with
`IsStub` set and its text, author, file name and creation time gone (X-6). A purge is a change type
of each purgeable kind (`PurgeRules`), with the row `Purge` of X-9; every change type takes its
purge scope from its rule's row (`PurgeScopes.Of`, through `StampedWriter.Record`), so the scope a
change carries is the one the model's description reports. The order of judgement
(`Receiver.Judge`): admission as before; then a stub is `NoOpStub`; then a whole change with a
purged entity in its scope is `NoOpPurged` and is stored as its stub; then skew, unknown and
dependencies, where an absent dependency in the purge set is satisfied (D-2); then the rule.
Neither no-op moves the clock. A received message is stored and applied with the quoted text of
any citation of a purged source or root blank (`PurgeForms`, X-5), and so is a local one.

Applying a purge, received or local, merges its record into the set and removes what X-5 lists
through tracked rows (`IRuleContext.Remove`), each removal recorded with the purge as its cause;
it reduces a revision to its stub row, or creates the stub row, while its owner is not purged;
blanks citations; and then (`PurgeLog`) replaces by its stub every change row with the entity in
its scope, purges excepted, takes buffered ones out of the buffer as `NoOpPurged` (reported in the
exchange's `FromBuffer`, their watermarks moved), and blanks the quoted text in message payloads.
A received purge is applied in a transaction of its own: a batch is applied in several
transactions, cut before and after each purge, with the batch observer counting across them. The
removals reach the incremental projections as `RowWrite`s with no row after: a removed page's
project's tree and liveness, a removed project's keys from its key HLC on, a stubbed or removed
revision's owner. Orphaning is computed where it is read, from the page's or document's project
register and the purge set, as the data model stores it nowhere; `Report.Orphaned` lists it.

A local write checks the purge set after the site's own refusals and the clock guard and before
its validation, under the exclusion, for the entities its changes' scopes hold and the project it
creates in or moves into (`LocalWrite.PurgeChecked`); an attachment whose row is gone finds its page
in the record of removals. `StampedWriter` throws on a change of its own whose scope names a purged
entity, a defect of the handler that let it through. The exclusion that allocates sequences is the lock of X-2: every
transaction that writes a replicated row (a local write, a batch, either handshake with its merge
and the puller's re-judging of the buffer, the override, a load and an adoption, a purge) runs
under it. `Write(Expunge)` calls `SiteService.Expunge`: a check under the exclusion that writes
nothing, then one purge per transaction (for a project, one page or document per transaction while
it holds any, then the project), then the audit event. Revisions, versions and attachments are
purged first, then pages and documents, then projects, so that a page named with its project is
purged once, as named. What a purge names besides its entity (`PurgeTarget`: the root whose lock it
takes, and for a revision or version the stub it carries) is read from the entity's row, or where
the row is gone, from its purge row or its changes: an attachment's page from its changes' scope,
a revision's or version's owner, edges, HLC and coordinates from its creation, whole or stubbed. So
a revision, version or attachment whose page or document is purged may be expunged: its purge adds
it to the set, removes nothing and makes no stub row, as the same purge does when received (X-6);
and a target the check accepted stays one whatever purge arrives before its own. The check refuses
an entity of which the site holds no row, purge row or change. An expunge that stops before any
purge commits is refused and keeps nothing. One stopped after a purge has committed (the site
turned read-only between its transactions: the clock guard, a fence, maintenance) keeps its purges,
which are final, and still writes its audit event, naming the purges it issued, if the site accepts
that write; its outcome carries the refusal with the purges in its result and the changes committed
in order, the audit event's when written, and no HLC. The host maps such an outcome to a refused
`WriteOutcome` carrying the result and the changes; every other refusal carries neither. Issued
again, the expunge merges what it purged and purges the rest. `FindText` in a database reads
every column of every row of every table through EF Core, as the column stores it
(`EfSiteStore.FindText`). `Log` reports a stub as `Stub` and a message change citing a purged
source as `QuotedTextBlanked`.

**As built in P0-14.** A message row has `IsRedacted`, and its `Content` is null exactly when it is
set; a message's payload (`MessagePayload`) has the same member, and the redacted form of the payload
has no content and no quoted text, everything else as written. A message is redacted, never by a
change of its own, at each of these moments: when it is stored, received or written locally, and a
prompt source of it, or the page or document the source belongs to, has a purge row with the
expunged flag (`PurgeForms.Stored`, the one place a message is judged on arrival); when it is stored
from a change received already in the redacted form, which is taken as it is
(`PurgeForms.Stored` keeps the form and drops any content it carries); when a purge is applied or
merged and the row it leaves carries the flag, whichever purge of the entity arrived first
(`PurgeRule.Apply` rewrites the rows, `PurgeLog.Apply` the payloads, buffered ones included); and
when the creation of a message the site holds whole is replayed to it in the redacted form, as to a
seeded site whose seed held the row (`AssistantRules.CreateMessage`, recorded `Applied` since it alters the row; a replay that alters nothing stays `Replayed`). Only a
build that reads a change decides its form: one waiting as unknown (D-9) is stored as it came and is
left alone by the purges applied while it waits (`PurgeForms.Readable`; a site's own changes and
those it applied are always rewritten), and whenever a buffered change is judged again (every
exchange's handshake, the batches of its stream, a release by an arrival, the override of T-6),
`Receiver.JudgeAgain` derives its form again from the purge set as it stands, under the exclusion,
and the log keeps that form in the same transaction, whatever the verdict. A redaction is never
undone. `Log` reports a message change whose stored payload is in the redacted
form as `Redacted`, before `QuotedTextBlanked`; a site serves and seeds what it stores.

A conversation's purge is a rule of `PurgeRules`: it removes the conversation's row and every
message of it (their citations are in the message rows), each removal recorded with the purge as
its cause, leaves no stub row, and `PurgeLog` makes stubs of the changes in its scope, buffered ones
leaving the buffer as no-ops; a received one is no longer unknown. `Write(DeleteConversation)` is one
transaction: the purge, reason `OwnerDelete` with no actor, then an activity audit event. An expunge
of named conversations is the expunge of named entities (`PurgeTarget` names a conversation's root as
itself). `Write(Expunge)` of a principal's conversations calls `SiteService.ExpungeConversationsOf`: a
check that writes nothing (the principal held, a reason, a period that does not end before it
begins), then one transaction after another, each looking under the exclusion for a conversation of
the principal within the request's limits (`ConversationRequests.NextHeld`): one found is purged,
an expunge; none found, the request's administrative audit event is written in that transaction,
carrying the principal, the limits, the reason and the purges. So a conversation created at the
issuing site before the audit event is purged by the request. Stopped part way it keeps, audits and
reports as an expunge of entities does. A conversation falls within a period when one of its
messages has its creation time within it, bounds included. The flags are computed where they are
read (`ConversationRequests.Flags`, in `Report`) from conversation rows, messages and the audit
events of requests and dismissals: a conversation held, owned by the request's principal, created
below the request's HLC and within its limits, and named with that request by no dismissal.
`Write(DismissConversationFlag)` judges the flag under the exclusion and writes an administrative
audit event naming the conversation and the request; one not raised is refused as invalid. The
storage gained queries of conversations by owner, messages by conversation and audit events by
action, each with an index.

**As built in P0-15.** Derived data are five replicated tables, `ChunkingConfiguration`,
`EmbeddingSpace`, `DerivationGeneration`, `Chunk` and `Embedding`, and three site-local ones:
`GenerationStore` (per generation row held: whether its chunks are, the hash a re-derivation found
when it differed, whether the peer lacked the chunks, since when the row is held on the running-time
counter, and since when the generation has been inactive on both clocks of K-2), `SiteEmbeddingSpaceState` (the role and profile
of each space here) and `DueEmbedding` (the reconciler's queue). Every identifier is derived
(`DerivedIds`, N-2, G-1): a configuration from its settings, a space from its backend, model identity
and settings, a generation from its source and tool-chain versions and configuration, a chunk from
its generation and ordinal, a vector from its chunk and space. A configuration and a space are
created as contested rows (D-7); the space keeps the winning creation's probe vectors. A generation's
publication carries its chunks; the rule (`DerivedRules`) creates the row, the chunks and the store
record, replays one of the same coordinates, and between two publications lets the origin's win, or
the earlier by D-7 (`OriginContest`): the winner replaces the row in place, the chunks by ordinal,
and removes the vectors of another hash (removals recorded `DerivedRows`), the loser is
`Superseded`. An embedding set carries its vectors (phase 0 has no transport blob), the generation's
key and the hash of the text embedded. Steps 1 and 2 of D-4 are the purge and dependency checks
every change passes (its dependencies are its source and space); steps 3 to 9 are
`EmbeddingSetJudgement.Decide` over the facts `EmbeddingSets.Judge` reads; step 9 is
`ChangeRule.Waits`, buffered `AwaitingGeneration` and indexed on the source. Such a set does not hold
its stream's applied watermark (decision 44): `Watermarks.HoldingTheWatermark` names the reasons that
do, every one but step 9, and passes them to the port (`ISiteReader.LowestBuffered`), so the restore's
open check, lag, the positions a pull acknowledges, a project delete's record and a seed's starting
cursors, which all read the watermark, pass it too. The watermark of a stream is recomputed in the
transaction in which a change of it enters the buffer, leaves it or changes its reason there: the
receiver adds the stream to those it recomputes whenever a change judged again waits on for another
reason, whichever caller judged it (a handshake, a batch's judging of its stream's skew, the
override, a release by an arrival, a local write or a job). It falls in one case only, when an older
build judges a waiting set again as unknown, and then at once. A waiting set is judged again by every
exchange's handshake, with the whole buffer (T-4), and in the transaction of
any generation event of its source (`ApplyContext.GenerationEvents`): a publication or replacement,
an embedding applied, a collection, a re-derivation that stores chunks, a chunk set obtained; a
receiver does it in `Receiver.JudgeWaitingAgain`, a local write in `StampedWriter.Settle`, and the
jobs and the chunk-set exchange in `SiteService.SettleDerived`. G-4 is decided per chunk.

P-8 (the lexically active generation) and G-5 (embeddability) are computed where they are read, as
the data model stores no column for them (`SourceProjections`, used by `Reprojection` and by the
stored projections' reading alike). An orphan (X-2), decided as the content projection decides it
(`ProjectionInputs.IsOrphaned`), is embeddable in no space (decision 44): the policy G-5 reads for it
(`PolicyFacts.Orphan`, through `DerivedFacts.Policy` and `SourceProjections`) allows no profile, so
step 4, the reconciler, a local embedding and a cut-over agree. The semantically active generation of
a source in a space is computed from the vectors held (`DerivedFacts`), and only in a space active or
warming here: one this site no longer serves makes no generation semantically active (decision 44).
A site that has never been given a role for any space, as a seeded site before its roles are set,
has not yet been told what it serves: it selects no generation as semantically active, but for
keeping every space counts (`DerivedFacts.KeptEmbedded`, decision 53), so its reconciler removes
nothing on that ground and the chunks and vectors its seed carried wait for the role; step 3 still discards a received
set, nothing is queued and a local embedding is still refused. Told is holding any role row, a
retired one included: a site that retires its only space loses that space's vectors at the
reconciler's next run, and a restored site holds its backup's roles. A first role, and a
retirement, are changes of role like any other.
G-6's record of inactivity is kept by triggers: the rows a transaction writes note what they could
change (`ActivityNotes`: a page row, a revision, an attachment, a document row, a version, a project
row whose liveness moved and a project's policy row or entry or purge, each with everything the
project holds, the active configuration's setting, a profile or a space row, every generation event,
and a change of a space's role here, which notes every source; whatever decides embeddability
decides semantic activity, finding 148), and the
records of the noted sources' generations are brought up to date as the transaction ends
(`DerivedActivity.Refresh`). `RunJob(ChunkCollection)` (`SiteService.CollectChunks`) refreshes every
record first, then removes the chunks and vectors of every generation inactive past the minimum age
on both clocks and cited by no message held. `RunJob(EmbeddingReconciler)`
(`SiteService.ReconcileEmbeddings`) removes the vectors of generations not embeddable in their space
or not kept there (semantically active, at a site told what it serves), among them every vector in a
space not served here, and queues
each source whose lexically active generation, whose chunks this site holds (decision 79, finding
152), is not fully embedded in a space served here that its
project's policy lets this site's profile compute, unless the origin serves the space, was reached
within the timeout and the grace period since the row was held has not passed, both measured on the
running-time counter (`GenerationStore.HeldSinceRunTime`, `ReplicationPeer.LastSuccessRunTime`;
decision 44). `PullChunkSets` asks the responder for the
chunk sets this site wants (a recorded hash its own derivation did not reproduce, where it lacks the
chunks; and the lexically active generation a buffered set waits for); the responder serves only
under the hash its row records, and a refusal is recorded, from which `Report` raises the alert of
G-8; `Report` also raises G-3's while a generation whose derivations differed is lexically active.
A purge removes the derived rows of the source or root it names, each removal naming the purge.
A seed carries every generation row and the chunks and vectors of the lexically active generation
of each current source; a seeded site serves no space until told, and a restored site serves what
its site-local roles say, reasserted at the adoption. The host maps the five writes (probe vectors and vectors are
SHA-256 stand-ins: of the site and the space, and of the seed, the chunk and its text), `Derived`, the
derived registers and the projections per source of `State`, the two jobs, and `Model` lists the
removals each rule and job may record as `DerivedRows` (`ChangeRule.ReplacesDerivedRowsOf`,
`SiteService.JobRemovals`). The settings of the harness give the minimum age, the grace period and
the timeout after which an origin counts as out of reach (`SiteEnvironment`).

**As built in P0-16.** Every removal's age is one predicate of `Alexandria.Core`
(`RemovalAge.HasPassed` over `RecordTimes`): the age has passed on the wall clock, less the latest of
the record's origin creation time, this site's storing of it and the physical part of its HLC, and on
the running-time counter, less its reading at the storing. Pruning, retention, the retention of
activity audit events and chunk collection all read it; a generation that stopped being active is a
site-local event, whose two readings are the site's own. When this site stored each delete record and
each audit event is kept apart from the change row, in the site-local table `Receipt` (kind, key,
stored time, running-time reading): written by the rule that stores the record, never replaced, by a
seed's load for every record it carries (counted as stored at the import), carried by a backup, and
forgotten when a purge removes the record's entity or retention the event. A message held redacted
has one too (`RedactedMessage`, keyed by the message), from which D-10 measures: written by the
message's rule where it applies the message redacted, as created or as a replay that redacts the row
held whole, at the transaction's clocks, so after any wait in the buffer (decision 57, the fuzzer's
154), and by a seed's load for every message it carries redacted, at the import; a conversation's
purge forgets it. A message redacted by an expunge applied here has none, and needs none: that
expunge accounts for it for good. It is a row of the existing table under an existing kind, so no
schema changes; a backup carries it as it carries every receipt, and a seed carries none.

`RunJob(ChangeLogPruning)` (`SiteService.PruneChangeLog`) is one transaction per stream under the
exclusion, at a site that has adopted an incarnation and is not in maintenance (decision 46: a site
in maintenance prunes nothing, purges nothing by retention and removes no audit event), which
prunes the longest prefix of the stream's rows each of which every registered peer
has acknowledged (`RetentionFacts.Acknowledged`: its last reported applied watermark, or, for the
peer's own current incarnation as this site knows it, the peer itself, which holds its own stream;
a report counts only while the incarnation of the peer that made it, which the responder's handshake
records from the request (`ReplicationPeer.WatermarksReportedBy`), is the peer's current one as this
site knows it, so that once it is known to be retired the peer has acknowledged nothing until its
current incarnation reports, `RetentionFacts.ReportedApplied`; the second review of P0-16, N1),
past the minimum age, and read by nothing any more: not buffered, not a stub of which no entity of its
scope is purged here, not a message's change redacted with no expunge here to account for it
(`Pruning.MayPrune`). A copy of a retired incarnation of a peer is kept whole until the peer's
reported cursor for it, as its current incarnation reported it, reaches the fence. The retention
purge, the retention of activity audit events, the report of a hold and the dashboard's
`OldestHeldBackByPeer` read acknowledgements the same way; the observation of a peer
(`AcknowledgedWatermarks`) shows its last report as it was made. A report is credited to the
incarnation the reporting instance writes under, which the pull request names (`PullRequest.Reporter`,
its counter's incarnation), so that an instance that has fenced itself acknowledges nothing for its
site's current incarnation; and the responder keeps a report, with the rule versions and the
incarnations it states, only once it has merged the request's incarnations and only if that
incarnation is then the caller's current one (`SiteService.UseOf`): a stale instance's report, fenced
or not, replaces nothing, and a request that names no incarnation is neither kept nor counted (the
recheck of P0-16, R1). Of a peer whose site row it does not hold yet, which the merge has nothing to
merge into, it knows no incarnation retired and keeps the report, whose acknowledgement counts for
nothing until the row arrives, and goes then if an older instance gave it. The puller treats an answer alike (`PullAnswer.Reporter`): a pull answered by
anything but the peer's current incarnation records no completed pull, no heads, no versions and
lifts no refusal. The completed pull keeps the incarnation of the peer that answered it
(`ReplicationPeer.LastSuccessAnsweredBy`), and X-3 counts it only while that incarnation is the
peer's current one as this site knows it, so that once this site learns it is retired the peer is
not current until its current incarnation has answered a pull (the last check of P0-16, R2); and
an acknowledgement keeps the incarnation of this site that took it
(`ReplicationPeer.WatermarksRecordedUnder`), counting only while it is this site's current one, so
that a restored site counts no acknowledgement its loaded rows record. The peer row states the
invariant these close: every field a decision reads is tied, at decision time, to the incarnation
of this site that recorded it and to the incarnation of the peer it came from, directly or behind a
check that is; G-7's wait for an origin and the record of a refusal stand apart by ruling. Pruning only a prefix keeps what a site holds of a stream
without a gap from its first row to its head, so the lowest sequence of P0-11's report is where the
site can serve it from, and the pruned-history check answers from what was pruned: a restore or
enable below it reports pruned history at its adoption, a running site never selects the stream, a
restore whose peer prunes what its replay needs after its adoption (its read-only call told the peer
nothing) stops at the check in the handshake that finds it (`StopReplayAtPrunedHistory`), for a
stream still below its mark or, while its mark is pending, for any stream (finding 149), and a
responder asked for a batch that would start above the gap serves nothing. The lowest sequence
reported is never beyond the stream's head. An embedding set waiting under step 9 of D-4 holds no
watermark, but its row is kept, and with it the rest of its stream; once the row is acknowledged by
every peer and past the minimum age, `Report` raises the product's `PruningHeldByWaitingSet`, the set's
change in its changes and the set's source in its subjects, until the set leaves the buffer
(`Pruning.ReportHolds`; the review of P0-16, F2), which the host maps to the contract's
`RowKeptForEmbeddingSet`.

`RunJob(Retention)` (`SiteService.RunRetention`) issues purges one transaction at a time
(`RetentionPurgeWrite`, a local write: the site's own refusals and the guard first), each deciding
under the exclusion: every registered peer current (`RetentionFacts.IsCurrent`: enabled; this site
neither opened isolated nor in maintenance; a pull from it completed within the freshness window on
both clocks, by the incarnation now current here, which the peer row records
(`ReplicationPeer.LastSuccessIncarnation`), so that a restored site counts no pull its backup
records and a seeded site none (the review of P0-16, F1); the heads it reported then covered by this
site's applied watermarks; nothing buffered that holds a watermark) and reporting the rule version
this site runs; then the first entity
`RetentionTargets.Next` allows: a deleted page, then document, neither delete-conflicted nor orphaned,
then a deleted project without unseen content, whose latest delete record every peer has acknowledged
and whose minimum age has passed on both clocks from its receipt. Where several records share the highest HLC each
is asked both, and no peer has acknowledged one that lies above what this site holds of its stream, a stream of the
peer's own included (decision 166; `RetentionFacts.AcknowledgedForAPurge`, which pruning does not ask). Of a project, its pages and documents
one per transaction, then the project. The purge goes through `RecordPurge` with reason `Retention`,
no expunge, by the principal background jobs act as (the one the first site's initialisation event
names), with an administrative `RetentionPurge` audit event in the same transaction. A pass the site
stops part way keeps what it committed. Then one transaction removes the activity audit events past the
configured period (`SiteEnvironment.ActivityAuditPeriod`, two years) that every peer has acknowledged,
each recorded as `ActivityAuditRetention`; administrative events, the requests and dismissals of X-8
among them, are kept. The harness has no setting for the period; its tests write the events with
`WriteAuditEvent` and let 731 days pass.

`Write(ConfigurePeer Deregister)` calls `SiteService.DeregisterPeer`: the row is kept, marked
deregistered and disabled, with an administrative audit event; its result counts, from the heads the
peer last reported for streams of its own, the changes not received. The responder's distinct refusal
was already built (P0-9); a site that receives it, in an exchange or in the read-only call of a seed's
or restore's load, records it on its peer row, and that record is the fence: every write is refused
`ReadOnly` (`DeregisteredByPeer`) and its alert raised until an exchange with that peer completes,
which the peer allows only once it has registered the site again. A seed or restore whose call met
the refusal treats the peer as out of reach for the load and is fenced from the moment it opens.
The deregistering site pulls nothing more from the peer it deregistered: its pull is a peer out of
reach (`OpenPull`; P0-17, the fuzzer's 21). A load whose rows hold every peer deregistered asks that
peer nothing and takes no mark from it (decision 48, the fuzzer's shared defect of round two): no
incarnation call at the adoption, no pending mark, none at `replication enable`, and so no replay to
pull; left with no peer, it adopts and opens as a site with no peer does (`LeftWithNoPeer` in
`SiteService.Restore.cs`). Only a restore meets this: a seed loads no peer row of its own. A backup taken before the deregistration still holds
the peer registered, so its restore rejoins as before; one whose call meets the deregistered refusal
opens fenced, as above; one whose rows hold the peer deregistered while the peer holds it
deregistered too asks nothing, so meets no refusal and opens unfenced.

`Report` raises the alerts of D-10 (`LostHistory.Report`), each measured in running time against the
bound: a change buffered for a missing dependency (a delete waiting for a head among them) past the
bound is `LostHistory` with what it misses, or `WaitingForUnknownPurge` with the purge where a purge
buffered as unknown names what it misses, or joins the `ClockSkewDeferred` alert of a purge deferred
for skew that names it (the review of P0-16, F4); one a seed opened over (`OpenedOver`, decision
106) is `LostHistory` before the bound too, while no purge in the buffer names what it misses, and
with such a purge is reported at the bound as any other; a stub of which no entity of its scope is
purged here, past the bound since it was stored, is `StubWithoutPurge`, or joins the alert of a purge
naming one of those entities that waits as unknown or for skew. A message held redacted that no expunge here
accounts for is `RedactionWithoutExpunge`, measured from its receipt: from when it was applied here
redacted, not from its change's storing, since a change that waited in the buffer for skew or as
unknown was not held meanwhile (decision 57, the fuzzer's 154), or, for one a seed carried, from the
import, even where the site stores its change later, replayed onto the row; naming the message and
its prompt sources as the message names them (not
the page or document a source belongs to) and its change where the site holds one; while a purge
that would account for it waits as unknown or for skew, that purge's alert takes the message's change
instead, or the message itself where the site holds no change of it.
`Report` also fills `OldestHeldBackByPeer`: per registered peer, the age of the oldest change row
among every row of any stream that the peer has not acknowledged by K-1's rule, a row beyond a gap
included, whatever else may also be keeping it (P0-17, the fuzzer's 32); the age is K-2's
wall-clock age, the wall clock less the latest of the row's creation time, its HLC's physical time
and this site's storing, never below zero (decision 48, the fuzzer's 38);
and `Replication` each peer's `IsCurrent`. An expunge of a revision, version or attachment whose row
went with its owner's purge and whose changes were pruned is built from the record of that row's
removal, which now keeps the owner and, of a revision or version, its stub fields (`RowRemovalRow`).
The settings of the harness give the freshness window and the bound of lost history.

**As built in P0-17 (the fuzzer's findings, decision 47).** An update that sets no field, of a
project, a page, a document, a principal, a local credential, a model profile or a project's model
policy, writes nothing and succeeds with no change: its handler logs nothing and the write commits
only what it logged. The `SkewAccepted` alert, which names the origin whose deferred changes were
accepted, is read from the override's audit event row, not from the log, and stands until the wall
clock has passed that event's HLC, through its last millisecond.

**As built in P0-17 (the fuzzer's second round, decision 48).** A local write that names an entity
this site does not hold is refused as invalid; the writes that did not check are now checked: an
embedding profile's space, a conversation's project scope, a message's model profile, and the active
chunking configuration set as a global setting, and a message's prompt sources and citations with
the page or document each belongs to. A replicated change naming them still applies (D-1), its
reference ineffective until the entity arrives. An entity in the purge set is not one the site does
not hold: a message may name a source, or the page or document of one, purged here (and a source
whose page or document is purged went with it), and is then stored as X-5 and X-7 say (C-065,
C-105); one never held and not purged is refused. A citation's generation is not checked. An audit
event's target stays unchecked: it may name any entity (X-9). The restore rule and the held-back age
are above.

**As built in P0-17 (the fuzzer's third round, decision 49).** The heads a delete of a page or
document records, and depends on, are its effective heads (P-4, P-5): `SiteSees.Heads` builds the
graph as the projections do (`ProjectionInputs.Node`), a stub a purged node, so after the head r8 is
expunged a delete observes r6, not the stub. No other reader of a page's or document's heads built
its own graph: the projections of conflict, current revision and delete-conflict, the restore and
the editor's save-and-restore (which read those projections), and a purge issued again (which reads
the revision's own graph fields, not its owner's heads). `SiteService.ExportSeed` answers a
`SeedExport`: an instance that has adopted no incarnation, loaded with its adoption refused or
stopped by the pruned-history check, is refused as not adopted instead of throwing. The contract's
`ExportSeed` answers a `SeedRef` and has no refusal to carry, so the product's adapter raises that
refusal as an error naming it until the contract gives the export one. Every other action of the
contract on such an instance gives an outcome or a refusal (`UnadoptedInstanceTests`): the writes
are refused `NotAdopted`; the jobs run and do nothing; it takes part in no exchange, as puller or
responder (`Unreachable`); `CompleteRestore` attempts the adoption again or reports
`PrunedHistory`; `EnableReplication` is refused as invalid. `OldestHeldBackByPeer` was traced in
the fuzzer's 50 and follows decisions 47 and 48 unchanged: after B#2 rejoins beside B#1 and A pulls
B#1's last changes, A counts for B the rows of B's retired stream above B#2's acknowledgement, each
aged from A's storing of it, which is the latest of its times.

**As built in P0-17 (the fuzzer's fourth round, decision 50).** A change moves the receiver's clock
once, when it is admitted (T-3): one judged again from the buffer reports no move unless it was
deferred for skew, the one reason under which it did not move the clock on arrival
(`Receiver.JudgeAgain`). A start judges the time it begins with at every instance with an
incarnation (T-5): after the start's clock acceptance write, which an open instance makes, a
site-local transaction (`SiteLocalClockAcceptance`) accepts a time within the bound or one the
operating system reports as synchronised and keeps its readings, so an instance in maintenance for
its replay, or fenced, is corroborated by a synchronised reboot as any other is; it writes nothing
replicated, so a site with no peer still accepts its time only by a write's audit event. The
running-time counter is stored by every transaction that commits and at every stop (K-2), and a
restore starts from the counter the database holds: a backup taken after running time that no
transaction stored holds the counter as last stored, and the restored instance starts from it, no
reading it holds exceeding it. An expunge of a project already purged its pages, then its
documents, each in ascending order of identifier (`GuidOrder`), then the project (X-4). The
round's confirmations are in `FuzzerRound4Tests`.

No lag is reported for a stream of a deregistered site, and its last report is not read for any
lag (T-7, K-4, decision 50). Identifiers are ordered as RFC 9562 byte strings, the order of their
canonical text, never by a platform's in-memory layout: every comparison of two identifiers in
`src` goes through the identifier types' `CompareTo`, which is `GuidOrder`, and the database is asked
to order only by sequences and removal numbers, never by an identifier column, with one exception: the
walk that finds each stream's lowest sequence (`LowestChanges`, P0-19 part 3) orders the change log by
origin and incarnation to step through its index from one stream to the next. What it returns, the set
of streams, asks no rule's question of the order, and it checks each step against `GuidOrder` and fails
if one does not advance; so SQLite's and PostgreSQL's orders of a uuid never decide anything. At an
instance that has adopted no incarnation
the figures about peers are not defined by the contract (decision 50); the product computes them
without throwing (`UnadoptedInstanceTests`).

**As built in P0-17 (the fuzzer's fifth round, decision 51).** An adoption whose incarnation call
reached the peer merges what the peer says of the incarnations of every other site whose row the
loaded rows hold, as an exchange merges it (`IncarnationMerge`, I-3, I-5, I-9): an isolated restore,
which replays nothing, learns them there; a site whose row it does not hold teaches it nothing. The
report raises the clock guard's alert (T-5) at every instance with an incarnation, whatever refuses
its writes first: a clock set a day ahead at an instance in maintenance for its replay raises the
jump, its read-only reason staying maintenance. A local publication of embeddings that would write
no vector, the site holding that generation's vectors in that space already, is refused as invalid
(`LocalWrite.RefusedWhileWriting`); one D-4's own rule would discard still publishes nothing. Two
findings were the product's by the rules and are pinned, not changed: a change deferred for skew is
judged before its later purge of the same stream (T-1, T-4, T-6), so it is applied, received whole,
and the purge then reduces its log row to a stub (X-5); and a page's purge records one removal for
each row it removes, a revision's stub row included (K-3, X-5, X-6). A received creation that
changes only a row's origin coordinates is applied (D-7); the adapter fills the contract's
`ProjectModelPolicyView.Origin` from `ProjectModelPolicyRow.Origin`. The round's tests are in
`FuzzerRound5Tests`.

The pruned-history alert names the peer whose history was pruned on every path that raises it: a
restore or an enable stopped at step 3 names the registered peer its check asked, as an open site's
alert names the peer whose report shows the stream it cannot serve. A received update of a site's own
row whose incarnation registers hold its HLC already, as when the handshake merged the restored
site's adoption first, is recorded as replayed (D-7, R-1): every row's registers already counted a
field holding a write's HLC as that write arriving again, and the site row's incarnation registers,
merged by I-5 rather than as fields, were the exception. When a restored or seeded site opens, after
its replay, degraded, or once enabled after opening isolated, it writes its own row again
(`OwnRowAgain`), with a fresh HLC above everything it replayed, where the row does not say what the
site now is: its name, and the spaces its site-local roles serve (R-7, I-9; decision 51). Nothing
reads a stale fact of a site's own row between its adoption and that write: the spaces a row says
its site serves are read only for another site, and its incarnation registers follow I-5.

**As built in P0-17 (the fuzzer's sixth round, decision 52).** A local publication of embeddings that
writes no vector is refused as invalid whatever the reason: D-4's judgement would discard the set
(a source superseded, deleted or orphaned, its project's policy forbidding the space, a
higher-ranked generation fully embedded) or the site holds that generation's vectors in that space
already. It is refused as invalid too where the source is not embeddable in the space under G-5,
which step 4 of D-4 does not read in full: a lexically active generation with no chunk makes the
source embeddable nowhere, whichever generation the set is of (decision 80, finding 153). A received
set is judged as before, step 4 on currency, liveness and policy only: applied at step 6 on the
chunks held, or discarded at step 8, and the reconciler removes the vectors of the source then
embeddable nowhere. After a load the alert of an HLC ahead names the origin of the highest HLC the loaded rows
hold (a seed's clock, a backup's counter, raised by the adoption HLC the rows give for an incarnation
of the site itself, whose origin is the site; decision 84), until an event gives the site's HLC a later physical
time: the load sets the counter's remembered origin to that HLC's site, and an adoption stamped
above it by the logical counter alone leaves it, as any stamp that raises only the logical counter
does (T-8). The embedding reconciler waits for an origin's vectors only while that origin's own row
says it serves the space, it was reached within the timeout, and the grace period has not run since
this site first held the source's lexically active generation; an origin that serves no space is
not waited for (G-7, R-7).

**As built in P0-17 (the fuzzer's seventh round, decision 53).** A request or an answer refused for
the rule version records the peer's rule versions, so that the alert of a peer below the minimum can
stand, and nothing else of what it reports: the responder that refuses a request keeps the caller's
versions alone, not its acknowledgement, the incarnation it is credited to or the incarnations it
reports, and the puller that refuses an answer keeps the answer's versions and its error alone, as
it already did (P-9). Either keeps them only when the message is credited to the incarnation it
knows as the peer's current one, and merges nothing. A refusal received records only its error.

A generation has full-text entries at a site exactly when it is the lexically active generation (P-8)
of a source that is current and live and the site holds its chunks (G-6's first sentence;
`DerivedFacts.FullTextIndexed`). The site keeps more than that as rows: the chunks of a deleted page's
current revision while it holds the page (chunk collection keeps the lexically active generation of
every current source, live or not), and a seed carries the chunks and vectors of the lexically active
generation of every current source (the data model). Phase 0 stores no full-text index and has no
search, so the figure is the only reader of that predicate; `FindText` is every place a text is
stored, and a deleted page's text is found until the page is purged.

Selection and keeping are two things (G-6; decisions 44 and 53). `DerivedFacts.SemanticallyActive`
is selection, over the spaces the site serves, active or warming, only: a site that has not yet been
told what it serves, holding no role row, has no semantically active generation, and it is what the
derived observation reports. `DerivedFacts.KeptEmbedded` is keeping: at a site told what it serves it
is the same, and at a site not yet told every space counts, so the reconciler removes nothing on the
ground of what the site serves and chunk collection keeps the generation whose vectors the seed
carried, past the minimum age and after a newer generation has become lexically active, until the
site is told. The reconciler and chunk collection's record of activity read keeping.

After a load, of a backup or a seed, the alert of an HLC ahead names the site written in the highest
HLC the loaded rows hold only when that HLC is ahead of the wall clock at the load, and no one
otherwise (`SiteCounter.LoadedOrigin`), so a wall clock set back after a load that was not ahead names
the site itself (T-8). Nothing the earlier instance remembered is carried over. Where the adoption HLC
the rows give for the site's own incarnation is that highest HLC, the load names the site itself, as
the merge of the same HLC from an answer to the incarnation call always did (decision 84).

**As built in P0-17 (the fuzzer's eighth round, decision 54).** A change delivered from no stream
(`SiteService.ReceiveOutOfStream`, a forgery's way in) reaches only an instance that takes part in
exchanges: one that has adopted no incarnation, or one opened isolated, is delivered nothing, and the
delivery is reported unreachable, as a pull into it is (I-9; decision 52). The removals of derived
rows are recorded with the cause of derived rows wherever the product removes one: chunk collection
(chunks and their vectors), the reconciler (vectors of a source no longer embeddable, of a generation
no longer kept, and in a space no longer served), and a winning publication over a generation held
with another text, received or local (the chunks of ordinals the winner does not have, and the
vectors of the losing text). A chunk of an ordinal the winner also has keeps its identifier (G-1) and
is replaced in place, and so is a vector replaced under G-4, whose identifier is its chunk's and its
space's: neither is a removal.

**As built in P0-17 (the fuzzer's ninth round, decision 55).** The host keeps its link to the peer as
a service keeps its configured peer, which reaches whichever instance of the peer site answers there
now: the link a restore, a seed or `replication enable` was given, then the responder of each later
exchange the instance reached (`ProductSiteHost.Reached`). Completing a restore whose mark is pending
asks the peer over that link, so once a peer site restored since then answers an exchange, the next
completion takes the mark from its answer and the load goes on as for any peer that was out of reach
(K-4, I-6; the fuzzer's 132, where a link bound for good to the instance the restore met asked a
replaced instance for ever). A restore is pending in four ways, each of which the first answer of its
peer to the incarnation call of a completion settles: its peer out of reach, refused as not
registered, or refused as deregistered (the mark pending; the answer captures it, finds pruned
history, or adopts afresh where the peer holds a later incarnation of this site); and its
incarnation retired by an answer (fenced; it replays for ever and only a new restore ends it, I-8).
A captured mark is left by a pull that applies through it.

The alert of a stub that no purge accounts for and the alert of a redaction that no expunge
accounts for are each one alert for each origin, holding every stub, or every message with its
prompt sources, of that origin, and the changes the log holds of them (D-10; decisions 54 and 55).
A generation is semantically active in a space only while its source is embeddable there (G-5),
whether or not the reconciler has yet removed its vectors: a superseded or deleted source, or one
its project's policy keeps from the space, selects nothing (`DerivedFacts.SemanticallyActive`), and
keeping reads the same term (`DerivedFacts.KeptEmbedded`), so chunk collection does not keep a
generation of such a source as semantically active, and its age runs from when its source stopped
being embeddable (decision 55).

**As built in P0-17 (the fuzzer's tenth round, decision 57).** An alert states a condition, not the
reason a write is refused: beside the alert of the one reason a write now would be refused, the
alert of a refusal as deregistered stands at an instance that has an incarnation and is not in
maintenance for as long as its peer's last answer was that refusal, so an instance already retired
shows both (K-4); any instance's answer of another kind ends it, an old instance's included, in a
pull's handshake or a load's incarnation call, and lifts no fence (decision 58, finding 151). The reports of lost history and of a wait on a purge buffered as unknown are, as
those of stubs and redactions, one alert for each origin of the waiting changes, naming that origin,
with every missing identifier those changes wait for, the waiting changes, and for the second each
such purge (D-10). A site merges what an exchange says of incarnations only into a `Site` row it
holds, puller and responder alike (I-5, I-9, K-1); a responder learns pruned history from its
puller's request, which carries where its sender serves each stream from, as an answer does. The
bound of a redaction's alert, alone or joined to a waiting purge's, runs from when the message was
applied here, which its receipt records, and not from when its change was received: a message that
waited in the buffer for skew or as unknown was not held meanwhile (finding 154).

**As built in P0-17 (the fuzzer's eleventh round, decision 58).** What an exchange says of the
incarnations of a site whose `Site` row is not held is kept, every report in the order it came (the
site-local `PendingIncarnations`), and merged into the row in that order in whichever transaction
applies it (a batch, a handshake, or a write that releases the row from the buffer), and the reports a registered
peer's row and the state keep are brought up to the row there too (`PeerWord.RowArrived`, decision 162). The rule that
creates the row only notes the site; the merge runs at the transaction's end, after every change it
brings and the received cursors moved over them, in the step every such transaction ends with
(`Receiver.UpdateWatermarks`, `IncarnationMerge.MergeKept`), so that a fence it sets counts the
whole batch (decision 86, finding 158). Before, it was dropped and learnt again only if another
exchange came, which may never happen (I-5, K-1). The answer to the incarnation call names the site
that answers, and every stop at the pruned-history check records the peer that answered, which its
alert names, a restore that holds no peer row included (decision 51). A job that runs to its end
commits and stores the counter whether it found anything or not, as does each step of an exchange,
and a write that is not refused but keeps nothing stores the counter in a transaction of its own
(K-2); an instance that has adopted no incarnation runs no job, and a responder's reads store
nothing. The test host gives each instance's forgeries a sequence span of their own, by instance
number, so that an instance restored from a backup holding a forgery is never given that forgery's
coordinates again.
What an older instance of the peer has pruned of a stream it is not asked for is left out of that
check, at the adoption, at an enabling and in the replay (`GoneBackCheck.Asked`, decision 100).

**As built in P1A-0 (decision 102, case C-142).** One thing of a report from an older instance of
the peer is kept, on either side of an exchange, once the message's incarnations are merged: from
where that instance serves the stream it writes under, which the message names (a fenced instance's
own, not the current incarnation it names), where the site has not received all that lies below. It
is kept on the peer's row (`OlderInstancesServeFrom`, by incarnation), which the report of the
peer's current incarnation does not touch; each older instance's next report replaces its own entry
alone, an entry below which the site has received everything is dropped at any exchange with the peer, a message that
names no reporting incarnation keeps nothing, one that does not say from where its giver serves the stream
replaces nothing, and a registration again carries the entries over. The
pruned-history alert reads it as it reads the current report, judged when asked
against the received cursor and the fence the site knows, so a fence merged in the same exchange
counts, and one that rises later too; it stops no restore and makes no peer current. A backup and its restore keep it; a seed
starts with none.

Since decisions 165, 167 and 168 the two, the last report with who gave it (`PeerReport`) and the entries of older
instances, are read and changed in one place, `PeerWord`. Where the site holds no row of the peer, as at one never
registered, both lie on its state (`SiteState.LastReportedIncarnationsWithoutPeerRow`), raise the same alert, and
move to the row with the registration. What the giver of the last report said there of its own stream goes to the
entries when that giver is learned to be an older instance: as the next report replaces it, as the peer's `Site` row
comes, or at a registration again. A registration again keeps nothing else of the last report; without the `Site` row
it leaves that one entry in the report, where the next one replaces it. The direct tests are in
`PeerWordDirectTests`. The answer that shows a site that it has gone back now ends the alert of a refusal
as deregistered, in the handshake and in a batch, as any other answer does (K-4). The direct tests
are in `OlderInstancePrunedDirectTests`.

**As built in P0-17 (the fuzzer's twelfth round, decision 59).** The fence of a refusal as
deregistered is kept on the peer row apart from the last refusal (`FencedAsDeregistered`). It is set
where that refusal is recorded and cleared only by a pull that the peer's current incarnation
answers. A later refusal of another kind, such as by rule version, ends the alert, which follows the
peer's last answer, and leaves the site read-only (K-4). A restore's high-water mark falls with the
report of the peer's current incarnation: at each handshake that incarnation answers, a mark entry
of a retired stream falls to what the peer now reports, and an entry of the peer's own stream that
it no longer reports falls to zero; since decision 98 (finding 163) an entry of any stream the peer
reports falls so, its own current one included, never below what the site holds. So a restore
whose peer was rebuilt from a seed, or put back, since the mark was taken can complete (I-6, I-7, K-1). The audit event of a time accepted where the site has no
peer targets the site (T-5). Two things the round asked about were already so: every pull, a
restore's or an enable's replay included, takes streams in ascending order of site and then of
incarnation; and every pass over the buffer (at a handshake, before a batch for changes held for
skew, after a batch or a local write for changes waiting for a dependency or for a generation, and
at an accepted skew) takes the buffered changes in ascending order of site, incarnation and
sequence. A change waiting for a dependency is judged again at the end of the transaction that
brings the dependency, not at the moment it arrives.

## What must exist before a test can run

Building a world calls, in order: `Initialise` at A; `Write(ConfigurePeer Register)` at A, with
`RegisterPeers`; `ExportSeed` at A; `LoadSeed` at B, whose adoption makes the read-only
incarnation call through `Respond` at A; `CompleteRestore` at B, which must answer `Open` (or
`LoadSeed` answers `Open` itself). Loading a seed registers the exporter at the seeded site as an
enabled peer, in the adoption and under the new incarnation (lead's ruling), so the engine does not
register A at B. Every request reads the peer's mode through `Replication`, every pull reads it at
both ends, and `Settle` reads the peers. So P0-8 provides a first form of each of these; P0-11
completes incarnations. With `RegisterPeers = false`, B's load calls an A that never registered B:
by the lead's ruling A refuses it as not registered and the loading site treats that as a peer it
cannot reach. B still registers A, so A is then the only site with no peer.

After the build B holds changes A has not pulled (what its adoption logged, its registration of
A), and A knows B's incarnation only once it pulls. The build does not settle, so that a world
needs no exchange to exist: a test that needs a converged start settles first.

## Delivery

An unqualified pull of everything (no batch size, no second delivery, no stop) is the product's
own loop, `PullEverything`, through the channel the engine gives it: every `Settle` and every
restore's replay is one, so the loop the background cycle uses is the one the tests exercise. It
must be built from the same steps the step-by-step members expose. Any other pull is conducted by
the engine. `OpenPull` evaluates the handshake and returns the puller's selection, each stream
with what it holds and how far it takes it. The engine then narrows and orders: `Through` and
`InOrder` stream by stream up to the named changes, `Batch` as one fetch, `RandomOrder` one batch
at a time from a stream drawn from its seed (so it interleaves by batch; `BatchSize = 1`
interleaves change by change). Each `PullChanges` asks for and applies one batch of one stream; a
delivery above the fetch's bound or limit, or one that does not advance, fails the pull.
`DeliverTwice` calls it again with a channel that replays the recorded answers.
A handshake that is not completed is the answer of the pull; after one that is, a conducted pull in a
race lets the other action run once more before the engine asks how its puller stands (I-9, decision 149).
`StopAfterApplying` goes with the first fetch; the host rolls back and the engine stops it. A
channel checks reachability at every request: link up, both running, the peer neither in
maintenance nor opened isolated. A forged delivery to a stopped or isolated instance is
unreachable.

## Clocks

The engine moves each machine's wall clock, boot and two monotonic readings exactly as
`Semantics.cs` says. Running time (K-2) is the product's to keep, derived from the awake reading
between a start and the next stop. Every transaction of the service ends through one wrapper of the
exclusion (`SiteService.KeepingRunTime`), which takes one reading as the transaction is given the
counter under the lock: a committing transaction stores the counter at least at that reading, not at
the time it ended at, and everything else it stores takes the same one, so no running-time reading a site stores (a change's storing, a
buffering, a removal, a holding, an inactivity, a peer's last contact) exceeds the counter it
stores, and a backup, a seed or a crash never holds a reading above its own counter (since P0-15). The engine guarantees the order: for `RestartService` and
`Reboot` it calls `Stop`, then moves the clocks, then calls `Start`, so the product never sees the
downtime while running. A step on every instance moves stopped instances' clocks too but starts
only the instances that were running, so a replaced or stopped instance stays down; this departs
from the letter of the `ClockStep` documents on purpose. World time, from which a new instance
without replacement or with an offset is set, moves only with steps on every instance: after
named steps alone, a restore without replacement starts at the world's earlier time.

## The queue of SQLite's writers

The writes of one process to a database on SQLite wait in a queue (`SqliteWriterQueue`; decision 112),
and each takes its turn as its transaction begins. A wait in the queue is bounded by
`CounterLockTimeout` and can be cancelled. The write at its head then asks for the file's own lock, which
another process may hold, and that wait is the driver's: it runs every statement synchronously and tries
again by itself, so the write **cannot be cancelled** there, and holds those behind it for up to the
connection string's `Default Timeout` (5 s in the web process, 30 s at the command line). Those behind it
still end at their own bound.

## Races

**What the product must provide.** On a provider with one writer (SQLite) two actions are run one
at a time, switching only where the host yields:

1. The host awaits `context.Interleaving.Yield()` immediately before beginning each database
   transaction at its instance. Recommended: the product site host registers an EF Core
   `DbTransactionInterceptor` on the instance's `DbContext` whose `TransactionStarting` awaits it
   (blocking in the synchronous variant). The product's only part is to accept interceptors, or a
   callback that configures its `DbContext` options, from its composition root.
2. When it yields, an action holds no open transaction and no lock or other resource the other
   action could wait for, at any instance and across any channel request.
3. Every write is in a transaction (`SaveChanges` is one). Work outside one is no yield point.
4. One action never yields from two pieces of work at once, and never yields from work that lost
   its execution context's flow. Both fail the race.

In production there is no interceptor. On PostgreSQL (P0-19) the two actions run on two threads and
`Yield` still holds each transaction's start until the scheduler lets it begin ("Races on two
threads", below); no test changes. Without any cooperation a race still runs, but only in its two
whole orders, which is what C-117 says SQLite can show.

**How it interleaves.** Both actions start parked. At every moment where the running action has
parked or ended, the scheduler picks among the parked ones with SplitMix64 seeded by the
repetition's seed. The schedule names the action given each turn (`F S S F`): an action's first
turn runs it to its first transaction, each later turn commits one transaction. Repetition 0 uses
`RaceSpec.Seed`; each next seed is derived from the one before. A watchdog fails the race when a
granted action neither parks nor ends within 10 seconds (a breach of obligation 2, or a hang). It
is the engine's only use of real time and decides only whether a race fails, never what happens
in it, so determinism is untouched.

**Limits.** Interleaving is at transaction starts only. Choices are random, not an enumeration, so
a hundred repetitions need not cover every order. A race that stops an instance the other action
is using is left to the host.

## Reproducing a failing run

A world is a function of `WorldSpec.Seed` and the test's actions: run the test again. A failing
repetition of a race fails it with a `RaceFailedException` naming the repetition's index and seed.
Repetitions share the world, so the faithful reproduction of repetition N is the same race with
its original `Seed` and `Repetitions = N + 1`. Setting `Seed` to the repetition's own seed with
`Repetitions = 1` replays the same schedule, but on a world without the earlier repetitions'
effects, and `Prepare` receives 0. `RandomOrder` carries its own seed. Site and boot identifiers
come from the world's seed, and each instance's identifiers and chance from the world's seed, its
site name and its instance number. `SimulatedWorld.Trace` lists every action, outcome, batch and
schedule, formatted without culture.

## PostgreSQL (P0-19)

`ALEXANDRIA_TEST_PROVIDER=postgres` runs every world on `PostgreSqlDatabaseProvider`, on the
server whose connection string is in `ALEXANDRIA_TEST_POSTGRES` (decision 7); with no connection
string the run fails at once and names the variable, and a value of the provider variable that
names no provider fails wherever it is read. `ProductSite` maps it to the product's PostgreSQL
provider with a site's default settings (the row lock, and the timeouts and keepalives of P0-18).
The product's own tests and the store's tests take their databases from the same choice
(`TestDatabases`), so that a run on PostgreSQL runs them there too.

**Runs and databases.** A process's first use of a server begins a run, named
`alexandria_harness_`, the server's time and a random number, which holds one session named after
it for the life of the process: that session says the run is alive. Each site gets a database
of its own, named after the run and a number, with a comment that says the harness made it. A
snapshot and a restore are `CREATE DATABASE ... TEMPLATE`. The product pools its connections as a
site does; every client names the connection strings it uses (`SiteDatabase.ConnectsWith`), and
the provider closes the idle connections of those pools before it copies a database. Disposing a
database closes them, ends any session left on it, empties it (its schemas dropped and made
again, its own settings reset) and renames it, so that a stale connection string reaches nothing;
the next new database is that one. Copies are always new, so a whole run makes about a thousand.

**The address it connects to.** The driver tries the addresses a host name resolves to in order,
each until the operating system gives up on it. A server bound to 127.0.0.1 alone and named
`localhost`, which resolves to ::1 first, does not answer on ::1 at all from a container on this
development machine, and Windows gives up only after about twenty-one seconds: every new connection
then waited that long, a test of many connections took minutes, and every bound of ten seconds or a
minute in a test failed (a run stopped after five hours, once the fuzzer's eleventh round was
merged, was this, and the commit before that round failed the same way). So a run's first contact tries each
address of the host once, for three seconds at most, and when the first that answers is not the
first address, every connection the run makes, the product's included, goes to that address
(`ServerAddress`). A host that is an address, several hosts, or a socket directory is used as it
is.

**No work at exit; leftovers by liveness.** A `DROP DATABASE` waits for a checkpoint of the whole
server, from one to eleven minutes under a run's load, and the test runner gives a process about
ten seconds to end: drops there marked every run failed. So a run drops nothing of its own. At its
first contact a run starts, in the background, the drop of the harness's databases whose run
holds no session (with the harness's comment, or none for a process killed between making and
marking one); no test waits for it, and nothing of a live run or of anyone else is touched.

**Connections.** Each pool of a site's database holds at most two connections. A test is admitted
at its first database only while the run's admitted tests, at twelve connections each (three
sites' databases, two pools of two), fit in the run's share of the server's `max_connections`:
less its reserved connections and what other clients hold, shared among the harness's live runs,
less the run's own nine. With the image's default of 100 a run alone admits seven tests at once,
whatever the machine. Twelve connections a test is an assumption, not a measurement: a test with
more instances at once may hold more, and the failure's message says so. A test that holds a
database never waits for room. One that finds no room waits, even when the server's share for its
run is nothing because other runs share the server; it fails at once only where even a run alone on
the server could not fit one test.

A wait for room is bounded by the run's progress (`RunAdmission`). An admission and a release are
progress; a test waits while there is some, for thirty minutes at most. When nothing has been
admitted or released for five minutes while a test waits, the run can no longer make progress on its
own, and it is judged stalled, once: that wait fails, naming each test that holds databases, how
many and since when; the databases of those tests are taken back (released as a disposal releases
them: their sessions ended, so a test stuck in a statement fails, emptied and renamed), and each such
test is told why when it disposes its database; and every later test of the run that is not yet
admitted fails at once with the same reason. One stuck test, or a few, then cost the run five
minutes, not half an hour for each test that comes after. Before that, while a test waits for room,
the databases of a test that has sent nothing to any of them, and been given none, for two minutes
are taken back in the same way (that release is progress, and the run goes on): a test that failed
before its `await using`, or left work behind, or is stuck outside any statement, gives back its
connections and its admission. (An attribute run after every test would have been the plain way to
release what a test leaves; the rule on test sources forbids such attributes, since they can skip a
test unseen.) A test that never returns at all still holds its thread: the run then ends at CI's
limit for the step (150 minutes), which fails the job with no results file, or at a hang timeout
given to `dotnet test`.

The sweep of ended runs lists the harness's databases before it reads which runs are alive: a run
opens its session of liveness before it makes any database, so a run that begins between the two
reads is seen alive and its databases are kept.

**The guard on ordering.** `ProductSite.SettingsOf` gives every store a recorder of the statements
it sends (`SiteDatabase.Executed`). As each PostgreSQL database is released, the statements sent to
it are read (`SqlOrderingGuard`) and any that orders, takes the least or greatest of, or compares
by size a column other than an integer, the HLC's bytes or a boolean, or a name that is no column,
fails the disposal, and with it the test that issued the statement.

**Races on two threads.** The provider says its writers run concurrently, so a race runs its two
actions on threads of their own against one server (`ThreadedRace`). No transaction begins without
the scheduler's leave: `Yield` holds each action at every transaction's start, as under the
cooperative scheduler, and the turns are drawn from the repetition's seed at the moments the
cooperative scheduler draws them, so that a serial repetition runs the schedule SQLite runs for that
seed. A granted action runs until it next waits at a transaction's start, ends, waits for an
instance's lifecycle that the other holds, or holds the exclusion: the statement that takes the
counter has returned (the host reports it, `IInterleaving.Holds`). When it holds the exclusion and
the next turn drawn is the other action's, waiting at a transaction's start, a coin drawn from a
stream of its own decides whether the turn is *serial* (the other begins once this transaction has
ended) or *overlapped* (the other begins now, while this one holds the counter; the schedule marks
the turn `+`). In an overlapped turn the holder, which waits inside the statement's interceptor for
the decision, goes on only once the other has sent its first statement, asked for the counter or
stopped (ten seconds at most), so that the two transactions meet by construction and not by luck of
timing. What is forced is which transaction begins when, and that an overlapped one has sent its
first statement while the holder still holds the counter. What is left to the server is everything
after: the second transaction's wait for the counter's row lock, which only the first's commit or
rollback ends, and what it reads once it holds it (read committed: what the first committed); every
statement outside a transaction, which never waits here; and all timing past those points. A
consistent read begun in an overlapped turn reads the state before the holder's commit, which only
real concurrency can give.

Each repetition's order is read from what the actions did: which entered first (held the counter or
began a consistent read) at the first site both entered, or, where they entered none in common,
which had the first turn. A race of more than one repetition that ran in one order only fails. The
engine also counts the repetitions with an overlapped turn and those in which an action asked for
the counter at a site where the other held it, so waited for its lock in the server. Each race
appends a line to the file `ALEXANDRIA_TEST_RACE_LOG` names: the provider, the race, the test, its
repetitions, the orders, the overlaps, the waits and its distinct schedules.

A race that makes no progress for the watchdog's bound (60 seconds on two threads unless the engine
is given another) fails with `RaceStalledException`, which says of each action whether it waits for
its turn, runs, holds the counter or waits for a lifecycle, the statement it waits at and its server
session, and what the server says of that session (`pg_stat_activity`: its state, what it waits for,
`pg_blocking_pids`) and of every session that blocks it. Every action still waiting for its turn is
then failed, so that nothing is left behind.

Whether an instance runs and its build are published to every thread at once, world time is kept
under the world's lock, and a stop, a start or a change of build of one instance is made one at a
time (`SimulatedWorld.Lifecycle`). A host may wait for its turn inside a stop, a start or a change
of build while the engine holds the lock; the other action, finding the lock held, tells the
scheduler it waits (`ThreadedParticipant.Blocking`), and the scheduler gives the holder its turn.
The cooperative scheduler takes no such lock. Disposing a world disposes every host and database
even when one fails, and rethrows after.

**The guard on a writer's order.** A store made by `ProductSite.SettingsOf` checks that the first
statement each writer's transaction sends is the one that takes the counter (`WriterOrderGuard`), and
the PostgreSQL provider fails a database's disposal with every statement that broke it. Exactly what
it covers:

- Every store of the simulation's instances, and every store of the product's own tests in
  `Alexandria.Replication.Tests` (`DirectSite`, the exchange tests' instances, the site service's
  tests), which run the product's own transactions.
- Not the store tests of `Alexandria.Infrastructure.Tests`: `StoreDatabase` opens all of them
  unchecked, because their transactions are the test kit's, some of which write before the counter
  on purpose, to test `ISiteTransaction.Prepare`, which no transaction of the product uses (decision
  56). The product's transactions are not run there.
- Only the row lock: product sites use it, and no test runs the single committer's order through the
  guard.
- Only a transaction that asks for read committed, which is how the allocator begins every writer's
  transaction. A write in EF's own implicit transaction (a `SaveChanges` outside the allocator, at an
  unspecified level) would not be checked; no path of the product writes outside the allocator today.
- Only on PostgreSQL: the SQLite provider keeps nothing.
- Not in a run with a change of the proofs that itself sends a statement before the counter's
  (`reads-before-the-exclusion` and `script`); every test of a run with any change set carries a
  warning that names it and says whether the guard is on.

**The guard on scans under the counter (P0-19, part 3).** A writer holds the counter for all of its
work (decision 56), so every statement it sends after the counter's runs while every other writer at
the site waits. The guard on a writer's order hands each of them to the database
(`SiteDatabase.SentUnderTheCounter`), and as a PostgreSQL database is released each is planned by the
server (`ScanGuard`): once in a process, as a generic plan with no parameter value bound (the statement
is passed to a function in the server as text, since a client that sends it must bind every parameter
and the plan then uses the values sent), with sequential scans disabled, so that an index is used
wherever one could serve the statement's conditions. A table that grows with the site's life (every
table but those `ScanGuard.SmallTables` names) read by a sequential scan, by an index read whole with
no limit that stops the read, or by a many-column index whose first column the condition does not use
(a skip scan, which reads the whole index when the first column has as many values as rows), has no
index to serve it, and fails the release, and with it the test that sent it. A limit stops a read only
through nodes that hand rows on as they come (`ScanGuard.PassRowsThrough`); a sort, an aggregate or a
join between them reads all of its input first. The scans known and left are `ScanGuard.KnownScans`,
each keyed by the whole shape of the statement that makes it (its text with every parameter named
alike), with the table and the columns of its condition, its reason, its cost at the volume and the
phase that owns it; the same scan in any other statement fails the suite until it is given an entry of
its own. The guard sees statements, not their callers: a known statement sent from a new place passes.

What a pass shows is that each statement under the counter has an index whose first column its
condition constrains, and that the generic plan on the test's small database uses it; not the plan
the server chooses at volume, nor its cost. Three reads pass on indexes of columns with few values:
the message changes that may name a purged entity (`MessageChangesNaming`, on `IX_Change_EntityType`),
which the server reads at the volume by a parallel sequential scan of the whole log instead (414 to
418 ms, in every purge); the audit events by action (on `IX_AuditEvent_Action`: 0.05 ms for a rare
action, 43 ms for one of 61,500 events); and the receipts of audit events stored by now less the
period (`AuditEventsStoredBy`, in every pass of activity audit retention, on the receipt's key, whose
first column, the kind, has three values). That read returns the receipts of administrative events
too, which K-3 never removes, so on a site older than the period it reads every one of them, and then
their events by key, at every pass: at the volume, once the activity events were gone, a pass that
removed nothing held the counter for 551 to 582 ms (149 statements: the 68,882 administrative receipts
read in 121 to 132 ms, then their events by key, none returned). Narrowing it needs a stored fact (the
receipt holds no class), which is left to the gate 0 report. An index condition that constrains the
first column by a range, with no limit, passes however much of the index it reads; that is a limit of
the guard, not
checked. What the guard does not see: anything on SQLite (it runs only on PostgreSQL); the statements
of stores that do not check a writer's order (every store of `Alexandria.Infrastructure.Tests`, as
above); a run with the changes `reads-before-the-exclusion` or `script`, where the guard on a writer's
order is off; code paths the suite does not reach; a database that is not released. A statement the
server cannot plan is an offence; any other failure of the check fails the release.

The list, the plans at a million changes and the reasons are in
`evidence/P0-19-scans-under-the-counter-2026-12-04.md`. The guard on ordering lets through, by their
whole shape, the three statements of the walk that finds each stream's lowest sequence
(`SqlOrderingGuard.IndexWalks`): they order identifiers only to step from one stream to the next, and
what the walk returns, the set of streams, asks no rule's question of the order. Both providers keep
identifiers, as the product writes them, in the rules' order (`GuidOrder`), and the walk fails if a
step does not advance in it.

**A seed load's limits (P0-19, part 3).** A writer's connection on PostgreSQL opens with a lock limit
of 5 s, a statement limit of 30 s and a limit of 30 s on time idle inside a transaction (P0-18). A seed
load is one transaction, and at a million changes it takes minutes, with long gaps while the client
builds the rows it takes in. A load of an older build was ended by the server after about a minute
(25P03, idle in transaction). So a seed load, and only a seed load, asks the writer's port for limits
of its own (`ISiteWriter.LiftStatementAndIdleLimits`), as its first act after the counter's statement.
On PostgreSQL that sets the statement limit and the idle limit to none with `set_config(..., true)`,
which lasts to the end of the transaction, committed or rolled back, so the pooled connection hands the
next transaction the limits it was opened with; the lock limit is not touched, so a load that meets a
held lock still fails after 5 s. On SQLite nothing is sent. The lift refuses, by throwing, where the
site's database already holds a counter: an empty site is the one state in which a seed load runs. In
that state the load takes no exclusion on PostgreSQL (there is no counter row for the counter's
statement to lock), and no other writer waits on it: the others are refused by their own checks, as the
site has adopted no incarnation, and an initialisation or a second load meets the load only at its
commit, which the lift makes later but does not cause. The load stays all or nothing, and inserts its
receipts with no read before each, since its database was empty. `SeedLoadLimitTests` probes the limits
in force at every statement of every writer transaction of a pair of sites, from the world's creation
through three rounds of writes and pulls (no retention, pruning, re-projection or restore): only the
load's, from the moment it asks, run without the two limits, and later transactions on its connection
have them; and on the load's own connection, read the moment its commit returns, outside any
transaction and before the pool's reset could restore anything, the limits are the writer's again (a
lift that lasted the session fails there). Under the single committer, which no site uses yet, the
limits are put back as the part that asked commits, before its savepoint is released, so the parts
after it in the same database transaction keep the writer's (`LiftedLimitsOnPostgreSqlTests`).

At the volume (an 811.5 MB seed) the load completes with the lift, and also without it. With it: 223
and 237 s from the counter's statement to the commit in two runs, 1,159 statements, the longest gap
19.1 and 20.5 s, the longest statement 3.2 and 6.1 s. With only the call that lifts the limits taken
out, one run: 260 s, the longest gap 20.2 s, the longest statement 6.2 s, both under the 30 s limits.
So at this size the lift is not what makes the load complete; the load that failed was of an older
build. The lift stays, since the gap grows with the seed: scaling the longest gap with the seed's size,
it would reach 30 s at a seed of about 1.2 GB by these runs, 1.9 GB by the first one's 12.8 s (an
estimate, not measured).

The other long work under the counter was cut down in the same part, with the same work done:
re-projection, and a seed load's store step, write only the projections that differ, and read the rows
to write by their keys, 500 to a statement; pruning takes a stream's prefix in transactions of at most
`SiteEnvironment.PruneTransactionRows` rows (10,000), each judging the stream from its first row with
the facts read in it; activity audit retention reads only the receipts stored, and the events created,
by now less the period, removes the events due by transactions of at most
`SiteEnvironment.ActivityAuditTransactionEvents` (2,000), each judging from the facts read in it, and
forgets their receipts 500 to a statement; a seed export builds its document once its read has ended;
and a batch reads the buffer by stream, reason and waiting identifier (the handshake still judges it
whole, T-4). The
figures before and after are in `evidence/P0-19-scans-under-the-counter-2026-12-04.md`.

**The inventory of statements.** With `ALEXANDRIA_TEST_STATEMENT_INVENTORY` naming a directory, every
product store records each distinct statement shape it sends (the text, every parameter named alike),
by where it runs: under the counter, in a writer's transaction before it, in a consistent read, in
another transaction or outside any; with how many times, and the product's frames on the stack the
first time (an async method's callers above its last resumption are not on the stack, so the frames are
the near end of the path). Each test process writes one JSON file there. It reads and changes nothing
of what is sent, and a failure to write the file never reaches the statement.

**Time.** The specification tests take about 127 minutes on one thread on PostgreSQL (measured on
the review's run, Docker Desktop). With the admission above a run uses at most seven threads'
worth of tests on a server of 100 connections, and otherwise as many as the runner's cores: about
32 minutes on a four-core runner, about 64 on a two-core one. CI's step allows 150 minutes, the
single-thread time with room, until a measurement on the runner sets it. With the races scheduled on
two threads (part 2) the whole suite took 53 minutes on the development machine, seven tests at a
time, against 43 for part 1's run; timings on that machine are noisy, since other test jobs ran on it.

## Proofs that a race can fail (P0-19, part 2)

A race test is worth what its mechanism being taken away would do to it. Each change below is made
from test code, never in the product: an interceptor added before the harness's own to every
instance's store (`ProductSite.Mutation`, `Product/Mutations.cs`), chosen for a whole run by
`ALEXANDRIA_TEST_MUTATION`, or a script over a scratch copy of the tree.

- `counter-locks-nothing`: the counter's statement is not sent and is reported as having found the
  counter. No writer locks anything before its work; the first lock it takes is its store of the
  counter at its end, after every read and decision.
- `purge-check-dropped`: a writer's read of the purge set is rewritten to find nothing.
- `consistent-read-at-read-committed`: a transaction the product begins at repeatable read is begun
  at read committed, so a consistent read is not one snapshot.
- `reads-before-the-exclusion`: a writer's first statement copies the purge set and the
  conversations, as committed then, into tables of its transaction before it takes the counter, and
  every later read of either reads the copy. The counter still locks, so sequences do not collide;
  only what a decision reads is moved before the exclusion.
- M7, a script over a scratch copy (`docs/implementation/evidence/P0-19-m7-sequence-outside-the-exclusion.py`):
  a project's creation takes its sequence in a short transaction of its own and then holds no lock,
  as a database sequence would.
- M2, a script over a scratch copy (`docs/implementation/evidence/P0-19-m2-read-before-exclusion.py`,
  run with the variable set to `script`): a local write's purge check reads the purge set before the
  transaction takes the counter, and decides under the exclusion on what it read then.

A value of the variable that names no change fails every store. Under a change that itself sends
a statement before the counter's (`reads-before-the-exclusion`, `script`) the guard on a writer's
order is off; under the others it stays on, and every test of a run with a change set carries a
warning that names the change and says whether the guard is on. The table of which change fails which race test,
and in how many repetitions, is `docs/implementation/evidence/P0-19-race-proofs-2026-11-28.log`.

## What a race cannot be on PostgreSQL

A template copy needs its source free of sessions, and fails after five seconds with the provider's
message if a transaction is open on it: no race can have `TakeBackup` or `PutBack` as an action there.
`PutBack` (P1A-0) renames the database aside and copies the backup under its name, so that its
connection string reaches the copy; the one set aside is emptied and freed as a released one is. The two
threads of a race share their test's admission, and a site's pools hold two connections each: at
most two writers of one site at once, which is what a race needs.

## Deadlocks on PostgreSQL

Every writer's first statement is the one that takes the counter (the guard above checks it on every
statement of every store of a run), and every transaction is at one site, so no two writers hold
locks in opposite orders. A reader takes no row lock: a consistent read and a plain read take only
the table locks every statement takes, which conflict with nothing but a change of schema. What is
left: the creation of the schema, which a site makes once, before its first write, and which two
initialisations of one empty database at once would race (an operator's error; the product's
transaction then meets a unique violation, not a deadlock); a test's own connection that holds
locks in another order (shown by the test of the deadlock's error); and, in the harness, an action
that waits for an instance's lifecycle while the other holds it, which the scheduler resolves.
PostgreSQL's report of a deadlock or a failure to serialise on a writer's transaction reaches the
caller as the retryable `CounterUnavailableException`, and nothing retries it (the change to the
row lock's allocator that part 2 of P0-19 makes in a pull request of its own).
