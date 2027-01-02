# Convergence Rules

**Status:** normative. **Rule version:** 1.

This is the one document in which the rules that make two writable sites converge are stated.
Every other document describes mechanisms, operations and reasons, and refers to a rule here by
its identifier instead of restating it. Where another document disagrees with this one, this one
is right and the other has a defect to be fixed.

Until the ninth design review these rules were paraphrased in five documents, and every review
found two copies that had drifted apart. The decision records keep the reasoning; the wording an
implementation or a test is held to is here.

## How the rules are used

- **Identifiers are stable.** A rule keeps its identifier for life. A rule that is replaced is
  marked withdrawn and keeps its number; numbers are never reused. A withdrawn rule's heading
  reads `Withdrawn.` in place of its title, with a sentence below it naming what replaced it.
  Numbers run without gaps within each letter.
- **Tests name rules.** Every test in `Alexandria.Replication.Tests` carries the identifiers of
  the rules it exercises as traits. A meta-test fails the build when a rule in this document has no
  test, or a test names a rule that does not exist. The [case table](#cases) maps each
  counterexample found in review to the rules that settle it, with an identifier of its own and
  the phase of the [roadmap](../roadmap.md) in which it is demonstrated.
- **The rule version is part of the protocol.** A change to any rule that alters what a site
  computes from the same replicated rows raises the rule version at the head of this document
  (rule P-9).
- **A mechanism is not a rule.** Which lock, which clock source, which timeout: those are described
  with the mechanism and may change without touching this document, provided the rule still holds.

Terms. The **origin** of a change is the site where it was made. An **incarnation** is one life of
a site between restores or seeds (I-1). The **coordinates** of a change are
`(OriginSiteId, OriginIncarnation, Sequence)`. A **watermark** is a site's applied sequence for one
origin incarnation. A **register** is a value stored with the HLC of the write that set it. A
**projection** is a value computed from registers, sets and graphs. A **tombstone** is an entity
that is deleted by projection and not purged. A **peer** is a registered site that has not been
deregistered (K-4).

## Identity

**N-1. Identifiers need no coordination.** Every row created by a user action has a UUID v7 key
generated at the origin. Every identifier is 128 bits, and a site's identifier is a UUID. Wherever
a rule compares identifiers (the lowest site id, the lowest row identifier), they are ordered as
unsigned big-endian bytes.

**N-2. Rows that two sites can create independently have derived identifiers.** Directory principals
(hash of provider, realm and external identifier), chunking configurations (hash of the settings),
derivation generations and chunks (hash of their inputs), embedding spaces (hash of the model file
and settings), labels (hash of the normalised name) and **relation rows** (hash of what they relate;
R-3, R-8) are the same row wherever they are created, so two creations are idempotent. A derived
identifier is a version-8 UUID holding the first 122 bits of the SHA-256 of its inputs. The inputs
are hashed in a fixed order, each preceded by its length, after a tag for the kind of row, so that
no two different inputs give the same bytes; the 122 bits sit in the UUID in the layout the
identifier type of `Alexandria.Core` implements. What these rows need is that nobody can construct a
second input for a given identifier, and 122 bits keep that out of reach. A blob's address and a
generation's output hash are not identifiers, and stay full SHA-256 values.

Rows keyed by what they belong to are likewise one row wherever they are created: a project's model
policy, a profile's access restriction, a principal's credential, a global setting by name, a
site's own row.

A local creation of such a row at a site that already holds it writes what differs and nothing
else: nothing where nothing differs, as for a label, and an update of the registers that differ,
as for a directory principal created again under another display name.

When two sites create one such row, a field that is a register merges as a register (R-1), and a
creation that did not write it has no say in it (R-2); every field that is not a register follows
the creation from the lowest site id, where the row's own rule does not say otherwise (G-3 for a
generation, G-4 for a vector). A space's probe vectors, which each creator computes independently,
are such a field. One site can also create a row twice, under two of its incarnations, as when a
restored site creates again what its earlier incarnation created after the backup: between two
creations from one site, the one with the lowest HLC wins. No origin gives two creations of one row
the same HLC (T-3). Where a forged copy does, the one with the lowest coordinates wins, by
incarnation and then by sequence, whichever came first: a copy forged above everything that its
origin has written in the stream loses to the original.

**N-3. Rows record origin coordinates.** Every replicated row created by a change of its own records
the coordinates of that change. Rows published as a set, the chunks of a generation and the vectors
of an embedding set, share the coordinates recorded for the set. The `ProjectId` register of a page
or document also records the coordinates of the write it holds (`ProjectIdOrigin`), not of the write
last applied, because only that converges. Of two writes to that register with one HLC, one of them
forged (T-3), it records the lower coordinates. So does what an attachment records of its delete
(`DeletedOrigin`, P-7). A row with a derived identifier that two sites, or two incarnations of one
site, created records the coordinates of the creation that wins under its rule: for a generation or
a vector the origin site of the source first (G-3, G-4), then for every such row the lowest site id,
then the lowest HLC, and then the lowest coordinates (N-2). The HLC of that creation is recorded
with its coordinates (a chunk's on its generation's row). Both are part of the row and not of the
log: a seed and a backup carry them, and pruning the change leaves them, so that another creation is
judged against the one recorded however the row came to the site, and no row counts as the earliest
because its change is not held. Both sites therefore record the same coordinates, whichever creation
each saw first. A setting's row is such a row: a creation that comes before every creation of it
already held moves the recorded coordinates, and so has changed the row, though the value written
under the higher HLC stands.

**N-4. Nothing refers to a change identifier.** No dependency, projection or rule names a change
or needs the change log to be evaluated. Seeds carry no log and the log is pruned, so a rule over
changes rather than rows could become unsatisfiable.

**N-5. Replicated references are not foreign keys.** A reference from one replicated row to another
is never a database constraint: a change may be stored before the row it names exists, and a
purge must not fail because of a referring row. The only referring rows a purge changes are those
X-5 and X-7 name: a citation loses its quoted text, and a message that drew on an expunged source
is redacted. Integrity comes from the D and P rules.

## Time and order

**T-1. The sequence follows commit order.** `Change.Sequence` is gap-free per origin incarnation,
and a change with sequence *n* is visible only after every change below *n* is visible or rolled
back.

**T-2. The HLC follows commit order.** The transaction's HLC is taken under the same exclusion as
the sequence and is stamped on every change, register and field the transaction writes. One
transaction therefore stamps everything it writes with one HLC. What a write's decisions read, its
validation and the clock guard of T-5 included, is read under that exclusion, so that no decision
rests on a state that another write changes before this one commits.

**T-3. An HLC is total and is never altered.** An HLC is (physical milliseconds, logical counter,
site id, incarnation), and no two transactions share one. Wherever a rule compares the HLCs of two
rows, or of registers on different rows, and finds them equal, the lower row identifier wins.
Identifiers are ordered as RFC 9562 byte strings, which is the order of their canonical text form,
and never by a platform's in-memory layout: that order settles the site in an HLC, the lowest site
id (N-3) and every ascending order of identifier the rules ask for. A site's clock advances with its
wall clock and with the HLC of every received change that has **passed the skew check** (T-4),
whatever becomes of the change afterwards. A recorded no-op of X-2 and a stub are judged before that
check and do not move it: otherwise a no-op stamped a month ahead would carry the receiver's clock
past T-4. Only the override, which someone ran, raises the clock over a deferred change that then
proves to be one (T-6). Once assigned, an HLC is not changed: not on the change, not on a row, and
not when a receiver advances its own clock.

**T-4. Skew is deferred, not rewritten.** A received change whose physical time is more than the
skew bound (default 60 seconds) ahead of the receiver's **reference time** is stored in the buffer
with reason `ClockSkew` and not applied; one exactly the bound ahead is accepted. The applied
watermark does not pass a deferred change. An alert names the origin; it stands while a change of
that origin is deferred for skew, and clears when none is. The buffer is judged again in every
exchange in which the site pulls, one that is only a handshake included, so a deferred change is
retried at each. A site that is asked judges nothing in its buffer: it receives no change in that
exchange, and no answer. Nor does one whose pull is refused, by the peer or by the site itself for
the rule version (P-9). The changes of a stream that are deferred for skew are also judged again, in
sequence order, before each batch of that stream is judged: the reference time moves between the
batches of one pull, and no later change of a stream passes the skew check while an earlier one is
held by it (D-7). Within a stream HLCs rise with sequences (T-2), so whenever a later change would
pass, the earlier one passes too. That is a consequence and not a second check: the skew check reads
the change's own physical time and nothing of its stream, so a change that claims a later sequence
and an earlier time than one held for skew, which no origin writes, passes it and goes on to the
checks that follow. Where one judging or one batch falls into several transactions (X-4), the
reference time can move between them, and D-5 says what then stays held. The reference time is the
later of the receiver's wall clock and the physical component of the receiver's own last HLC: if the
receiver's clock is already there, accepting the change costs nothing. The skew check comes after
the purge check and before every other judgement (D-7), so a recorded no-op of X-2 and a stub are
never buffered for skew.

**T-5. An origin does not stamp a write from a jumped clock.** A site refuses a write, and raises an
alert that stands while it refuses, when its wall clock is more than the skew bound ahead of its
reference. Within a boot the guard has two references, each carried forward by the time elapsed
since on a monotonic clock that counts suspend: the last HLC the site itself stamped, where it
stamped one in this boot (a received change raises the site's HLC and is no evidence about its own
clock), and the time accepted when the boot began (at a first start, at an acceptance after a
reboot, or at an adoption). It measures from whichever puts the wall clock less far ahead, so a
clock that was set back and is then put right is not a jumped clock. A corroboration by an exchange
later in the boot does not move the second reference; it serves T-8. The monotonic clock counts
suspend because the wall clock rightly moves while the machine is suspended. The guard is judged at
each write and is not a latched state: the site writes again once its clock is put right, or once a
time is accepted after a reboot.

When that elapsed-time evidence is gone (after a reboot), a wall clock no further ahead of the
last HLC than the skew bound is accepted without corroboration. One further ahead awaits
corroboration by an independent source: the operating system reports its clock synchronised, or
the peer's clock agrees within the bound, the bound included; a site with no peer accepts it with
an audit event, which names the site and carries no actor: the site accepts by rule, and no
principal acts (R-7). That acceptance is a write: where its audit event cannot be stamped, the
logical counter of the last HLC's millisecond being exhausted and the wall clock not yet past it,
the site refuses writes for the exhausted counter, not as uncorroborated, and accepts the time,
with that event first, in the first write it can stamp. Until then the time still awaits: that
write is judged as any write is, on what it finds then, so where the operating system reports its
clock synchronised then, the time is accepted on that report and no event is written; and where the
wall clock, set back since, is by then no further ahead of the last HLC than the skew bound, the
time is accepted without corroboration, as any such time is, and no event is written either. A write
that is refused accepts no time, whatever it is refused for (the exhausted counter, or as invalid
or forbidden), at a site with a peer as at one without, and whatever the flag reported when it was
judged: a refused write changes nothing. Nor does a write that changes nothing accept a time: in a
write, a time is accepted only where the write commits a change. The event of an acceptance without
a peer is itself a change, so a site with no peer writes it in the first write it can stamp even
where that write would change nothing else, and accepts the time there. A site with no peer that
may not write when it starts, its restore unfinished, accepts nothing at that start: the acceptance
waits, as it does for the exhausted counter, for the first write the site makes, with the event
first in it; and that write is judged in the same way, on what it finds then, so that it writes no
event where the flag or the wall clock then lets it accept the time without one.
While a time awaits corroboration the site looks at the operating system's
flag at every write and at its peer's clock at every exchange. Either side of an exchange may be
corroborated by it: the request carries the puller's wall clock and the answer the responder's.
Once a time is accepted, the flag is not read again until the next reboot. A received change
applied while a time awaits corroboration moves the site's HLC (T-3) but is no evidence about the
site's own clock, so the time goes on awaiting corroboration. After a reboot whose time is
accepted, the guard measures from the accepted time, since the monotonic time elapsed since the
last HLC is unknown.

A restored or seeded instance is judged as after a reboot, at its adoption, against the last HLC its
loaded rows hold. That is the last HLC of the instance the rows were taken from, which a backup and
a seed carry with them, and the adoption is stamped above it. One thing the rows hold raises it: the
adoption HLC they give for an incarnation of the loading site itself (I-6). The HLC of a stub does
not: it moved no clock where the rows were taken (T-3), and a load that counted it would be the
override nobody ran. A time no further ahead than the bound is accepted. One further ahead is
accepted when the operating system reports its clock synchronised, or when the peer's clock in its
answer to the read-only incarnation call (I-6) agrees within the bound; a seeded site's peer is its
exporter (K-4). A site with no peer accepts it with an audit event. Otherwise the adoption is
refused as uncorroborated, and the site makes no replicated write (I-9). An instance opened isolated
that adopts afresh when its replication is enabled (I-6) has not restarted since its time was
accepted: that adoption is judged by the guard as a write of a running site is, and not as after a
reboot. Where such an instance has restarted since, and its time still awaits corroboration, the
answer to the call its enable makes (I-6) shows it its peer's clock as an exchange does: where that
agrees within the bound, the bound included, the time is accepted on it, and the adoption is then
judged as a write of a running site is; where it does not agree the time goes on awaiting, and the
adoption is judged as any write is while it does. An enable that adopts nothing afresh has the same
answer in hand, and accepts an awaiting time on it likewise. An enable that is refused, at the
pruned-history check (I-7) or at its fresh adoption, accepts nothing: a refused enable changes
nothing that the guard reads.

Corroboration is an event, not a standing state: it happens when a site first starts, when a time is
accepted after a reboot or at an adoption, and whenever an exchange shows the peer's clock agreeing
with this site's within the bound. The site keeps the wall-clock and monotonic readings taken at the
last corroboration, with the boot they were taken in (T-8). A backward jump needs no guard: the HLC
continues from its last value on the logical counter. A logical counter that would overflow stops
writes rather than wrapping. An adoption is a write: a restore or a seed load whose adoption cannot
stamp is refused as a write is, for the same reason. It writes nothing replicated (I-9), shows no
alert of the guard while it has no incarnation, and its adoption is attempted again at each
completion, so that it goes on once the wall clock has passed the counter's millisecond. A start of
the service attempts it too. A loaded instance that has not adopted, its adoption refused as a write
is or as uncorroborated, or not finished, attempts the adoption when it starts, as the load did: it
asks its peer where it has one and makes every check an adoption makes, in their order: whether the
instance has gone back, the pruned-history check at a restore that rejoins (a seed is checked for
that at its handshakes alone, I-7), and then the clock and the counter (I-10). Where it is refused
again it goes on having adopted nothing, and records why (K-2) and what its peer answered (K-4).
Where it is stopped, the stop is what the instance reports from then on, and no longer why an
earlier attempt was refused. One that the pruned-history check has stopped is not attempted again
(I-9), nor is one that has gone back (I-10).

**T-6. A receiver may accept a deferred stream unaltered.** The audited `accept-skew` override
passes the changes deferred for skew through the skew check as they are, and does nothing else:
their judgement continues (D-7), so a deferred change of an unknown type then waits as unknown.
The receiver's HLC advances to every change the override passes (T-3). By T-4 the origin then
accepts the receiver's later writes without a second override. The override is not a standing
exemption for the origin: while the origin's clock still runs ahead, a later change more than the
bound past the receiver's reference time is deferred again. The remedy is to correct the origin's
clock. Its HLC then continues from its last value (T-5), and its changes stay within the bound of
the receiver, which the override brought up to it.

The override passes only the changes deferred for skew, and is refused as invalid when the named
origin has none, whatever else of that origin is buffered. It may run on an instance that has
adopted its incarnation and is still replaying, since a catch-up that meets a change beyond the
bound could otherwise not open until time passes; and it may name the site itself where the deferred
changes belong to an incarnation of the site that is retired, whose stream is an ordinary stream
(I-7). That permission lifts the refusal of maintenance and no other: an instance that would refuse
a write for another cause were it open, a fence (I-8, K-4) among them, refuses the override for that
cause while it replays. A restore or a seed load that the pruned-history check has stopped is not
replaying (I-7, I-9), and refuses the override as in maintenance. The override first raises the
site's HLC over every change of the named origin that is deferred for skew and writes its audit
event, stamped after them, in one transaction; it is refused there or not at all. Those changes are
then judged, each purge among them in a transaction of its own (X-4), and they pass the skew check
because the reference time has reached them (T-4). If the site stops in between, the rest stays
deferred until the site's next pull, or the override run again, judges it (T-4). A start in between
is such a stop, also where the process goes on (P-9). A failure of the store after that first
transaction is no refusal: the answer is that the changes were accepted, and how many are still
deferred. The caller of an override that a start has ended while the process goes on is answered the
same. A failure that is not of the store is a fault of the build and is not turned into that answer,
and a cancellation or any other stop is let out as it is; what is committed stands in each case. The
alert that the override was run names the origin and stands until the site's wall clock has passed
the HLC of that audit event, since until then the site's clock runs ahead because of it; it is
worked out from the audit event, which is kept, and not from the change log, which is pruned. The
site's own next stamps then follow from that HLC, and the guard of T-5 measures from them, as it
does after any applied change: the site never stamps further ahead than the HLC it already held plus
the bound.

**T-7. The HLC is not a date.** Nothing reads the physical component of an HLC as the time of day.
Ages are measured by K-2. Lag is read from wall-clock fields, never from an HLC, and is never
negative. A stream's lag is zero when its applied watermark has reached the head the peer last
reported; otherwise it is zero or the receiver's wall clock less the creation time of the change at
the applied watermark, whichever is greater. The cursor keeps that creation time, because the log is
pruned and a seed carries none. A stream of which nothing is applied has no lag to report. Nor has a
stream of a site that is deregistered (K-4): it is not a peer, nothing more is pulled from it, and
its last report is not read. A stream that is ahead is reported by T-4 or T-8, not as a lag.

**T-8. Accepted skew is still reported.** T-4 and T-5 each compare a step with the step before it,
so a clock that gains a little at a time passes both while changes keep arriving, and two sites can
ratchet each other's HLCs hours ahead of real time. A site therefore raises a non-blocking alert
under either of two conditions.

- **Its own HLC is ahead.** The physical component of the site's own HLC is ahead of its wall clock
  by more than the skew bound. The alert names the origin of the received change that last carried
  the site's clock ahead of its wall clock, which the site remembers, or the site itself when its
  own stamping put it there. What counts is who carried the clock ahead in time: a received change
  that raises only the logical counter, at a physical time the site's clock had already reached,
  leaves the name as it was. Said exactly: a received change counts only if its HLC was ahead of the
  site's wall clock when it was taken, and its origin is then named until a later event of this
  list; a load counts likewise, by the highest HLC the loaded rows hold: it names the site written
  in that HLC, whatever raised it and whatever the earlier instance remembered, when that HLC is
  ahead of the wall clock at the load, and no one otherwise, so that a site seeded from an exporter
  whose clock was ahead names the exporter; the site's own stamp that is ahead when made names the
  site; and where the HLC is ahead only because the wall clock was set back afterwards, the site
  names itself. A stamp of the site's own that raises only the logical counter changes nothing in
  who is named, as a received change that does so changes nothing. A change that never moved the
  clock raises nothing here: one deferred for skew is reported by the alert of T-4, and a recorded
  no-op or a stub raises nothing.
- **Its wall clock has parted.** The wall clock has parted from the suspend-counting monotonic
  clock by more than the bound since the last corroboration (T-5), in either direction, whatever
  the operating system's flag says meanwhile. A wall clock that falls behind is drift too.

Neither condition latches: each alert stands while its condition holds and clears when it no longer
does. Each alert carries the figure of its own condition, and the dashboard always shows the figure
of the first, the site's HLC less its wall clock, whatever its size. Nothing is refused on this
alert. Two sites whose wall clocks move together, as when both follow one faulty time source,
corroborate each other and raise neither condition: the alert does not see a drift that the sites
share. It exists so that the drift is seen while it is small, because a site restored or seeded
without its peer stamps from real time and loses last-writer-wins to every HLC that ran ahead.

## Incarnations

**I-1. Every restore and every seed is a new incarnation.** It allocates a fresh random 128-bit
identifier. Sequences and cursors are per `(site, incarnation)`. Cursors, watermarks and fences
start at zero, which means none: a watermark of zero is nothing applied, a fence of zero is
nothing accepted. The first change of an incarnation has sequence 1. The incarnation is part of
the HLC, so two incarnations of a site never produce equal HLCs.

**I-2. A fence is a high-water mark.** A change under a retired incarnation with a sequence at or
below that incarnation's fence is accepted from any holder; one above the fence is rejected and
reported, as every rejection is (D-7).

**I-3. Fences only rise.** `Site.RetiredIncarnations` is a grow-only map from incarnation to
fence, merged by per-key maximum. Whenever a site learns that an incarnation is retired, it sets
the fence to the maximum of the reported fence and its own received sequence for that incarnation,
which counts what the transaction in hand has admitted of that stream. No transaction commits a
fence below the received sequence it commits beside it.

**I-4. Retired is final.** An incarnation in the retired map is never current. A site's current
incarnation is the candidate with the highest `(CurrentIncarnationHlc, IncarnationId)` among those
not in the map.

**I-5. The evaluation order is fixed.** On every incarnation update: (1) merge the incoming retired
map into the local one; (2) remove every key of the merged map from the candidates for that site;
(3) the highest remaining candidate is current, and every other remaining candidate is retired with
a fence equal to the evaluating site's received sequence for it. The candidates are the stored
current incarnation and the incoming one, each with its adoption HLC (`CurrentIncarnationHlc`). The
incoming one comes from an exchange: each side of an exchange tells the other every incarnation it
knows, of every site: the current one, where it knows one, with its adoption HLC, and the retired
ones with their fences. An adoption HLC so told is kept beside its incarnation and moves no clock
(T-3): only an adoption merges one, and only one of its own site (I-6). A site merges what an
exchange says of a site's incarnations only into a `Site` row it holds, whichever side of the
exchange it is on: until that row arrives, as its site's own first change (I-9), it knows no
incarnation of that site (K-1). What exchanges say of that site meanwhile is kept, every report in
the order it came, and merged in that order by whichever transaction applies the row; it does not
wait for another exchange, which may never come. That transaction merges it at its end, after every
change it brings, so that a fence the merge sets (I-3) counts all of them and turns none of them
away. Afterwards at most one candidate remains, and every other is in the retired map. When none
remains, as when what is told retires the incarnation held as current and names as current none, or
one that is already retired here, no incarnation of that site is current until an update brings one;
the `Site` row goes on showing the incarnation it showed last, which the retired map holds. Only a
damaged or altered message brings that about. Whoever holds an incarnation as retired holds a
current one of its site adopted above it, and an adoption (I-6) and a merge both keep it so. The
answer to the read-only incarnation call is no exchange. What it says of the site's own incarnations
is taken in only by an adoption made on it (I-6, I-7): a completion or an enabling that adopts
nothing judges it as if it were merged, and learns it at its next exchange, if it has one. What it
says of another site's incarnations is merged as from an exchange, or kept where the site holds no
row of that site: by an adoption made on it, by a completion that it does not stop, though its fresh
adoption be refused (I-6), and by an enabling that goes ahead, unless the site has deregistered the
peer meanwhile (K-4). One that is refused, or that only an instance answers which the site knows to
be an older one (I-6), takes in nothing. A load that adopts nothing stores none of either. What else
is recorded of such an answer, the end of an alert and the registration (K-4), the mark (I-6) and
the report (I-10), is recorded as those rules say. What such an answer says of from where the peer
serves its streams is judged as it comes (I-7) and kept at no site, whether or not the peer is
registered there: the word on pruning that K-1 keeps is an exchange's.

**I-6. A restore merges before it adopts.** A restore that can reach the peer merges the
`CurrentIncarnationHlc` values the peer reports for incarnations of the restoring site into its own
HLC before adopting its new incarnation, and a seed does the same with its exporter. A load does the
same with its own rows: the adoption HLC they give for an incarnation of the loading site is merged
whether or not anyone answers, since the instance knows that incarnation as surely as if it had been
reported. So the new incarnation adopts above every other incarnation of its site that those rows or
an answer name. One that neither names may have been adopted above it. A restore that asks its peer
learns of such a one when the peer answers, as said below. One that is left with no peer (K-4) asks
nobody and opens, and it is retired (I-8) when it meets a peer, registered again, that knows of such
a one. The adoption HLCs of another site's incarnations are not merged: another site's clock reaches
this one only through changes that pass the skew check (T-4), or the merge would be an override
nobody ran. A restore whose mark was pending because its peer was out of reach makes the same check
when the peer answers, and adopts afresh where the peer holds an incarnation of the site with a
higher adoption HLC. Where that fresh adoption is refused, for the clock (T-5) as any write may be,
the completion answers that the restore replays, with the refusal, and the mark stays pending. It
does not open degraded, whatever the operator has acknowledged and whichever instance of the peer
answered: once the refusal has ended, a completion adopts an incarnation that stands. The next
completion asks again and is judged by its own call; the refusal is not remembered. Where that call
reaches nobody, the restore opens degraded on the operator's acknowledgement as any does. It is then
retired when it next meets its peer. The peer takes what it wrote when it pulls from it after that
(I-8), and only then is the restore to be restored again, as said below. Where the peer cannot pull
it, as where the restore had not registered that peer yet (K-4), a backup of the retired instance
itself, restored with rejoin, is tried first: the new instance retires that incarnation at what it
had written, and serves its stream to the peer as any retired one (I-7). What it wrote is carried
over by hand where neither brings it: where the instance is lost, or replaced in another way, before
the pull, or where the restore of its backup stops because the peer has pruned what it lacks (I-7),
which leaves only a seed. The peer answers when an instance of it answers the call a completion
makes, whether or not the restore holds a row for it (K-4), and the restore takes its mark from that
answer and does not wait for a pull. An instance that the site knows to be an older one of its peer,
judged as if what its answer says were merged (I-5), gives a restore no mark, neither at a
completion nor in an adoption: the peer's current incarnation may hold what the older one never
received. Its answer does all else that an answer does, a fresh adoption included, and the mark is
pending after it. To an enabling after an isolated restore its answer is no answer: unless it shows
that the site has gone back (I-10), the enabling records nothing and the site stays open isolated,
as where its peer is out of reach (K-2). Where the site has deregistered the peer meanwhile, it goes
on instead as at a site with no peer (K-4). At a restore that has not opened, a mark that an
instance gave before the site knew it to be an older one is pending again from then on. Where the
answer to a completion's call is what shows it, that answer gives the mark, unless its sender is
such an instance too; otherwise the next completion asks. A completion that found a mark standing,
and so asked nobody, does not open the restore degraded where that mark is pending by its end: it
answers that the restore replays. A restore that has opened stays as it is. A seed takes its mark
from the answer to its load's call, whichever instance gives it, and it is not pending again; it
falls as I-7 says. A start of the service attempts an adoption as a completion does (T-5); where it
finds the restore adopted meanwhile, the answer to its call counts as that to a completion's, here
as in I-5, I-7, I-10, K-2 and K-4. An exchange gives no mark: what a pull brings while the mark is
pending is applied, and the next completion still asks, unless that pull stopped the restore (I-7,
I-10). A completion whose call is not answered leaves the mark pending, whatever an exchange has
brought since. A restore that a pull has told that its incarnation is retired does not adopt afresh,
though a completion was answered before and its fresh adoption refused, and whatever later
incarnation of the site an answer names afterwards: it stays retired (I-8), and the remedy is
another restore, or a seed. The other restore has to learn of the later incarnation before its first
exchange, from an answer to its call or from its own rows, or it may be retired in the same way. A
backup whose rows hold the peer deregistered, restored with rejoin, asks nobody (K-4), and where its
rows do not name that incarnation it is retired again, until the site's clock has passed the later
adoption. Such a backup is restored isolated, and the peer is registered before the enabling, whose
call then asks it. Or a later backup is restored with rejoin, whose rows do not hold the peer
deregistered. A backup of the retired instance itself is such a one, and its rows name the later
incarnation too, since the exchange that retired it told it (I-5). A restore that rejoins does not
open before the peer's current incarnation has reported to it as I-10 asks, whatever its mark says.
While only an instance answers that the site knows to be an older one of its peer, the peer is out
of reach, and the restore opens degraded or waits. Where the current one has reported as I-10 asks
and the mark stands, the restore opens at its mark or waits for that one, also with the
acknowledgement and whoever answers meanwhile. A restore that holds no row of the peer's site counts
no such report: there the last answer decides, and the peer is out of reach where it came from an
instance known so (I-7). An answer to a completion's call that finds a mark standing (I-10) never
puts a restore's peer out of reach, whoever gave it: it may be older than the one that came with the
mark. At a restore without that row, such an answer from an instance not known so is the last answer
as any other is, and the peer is in reach. A peer that refuses the request as not registered (K-4),
or that a transport failure keeps out of reach, is one it cannot reach. A restore that cannot reach
its peer opens degraded, and only on the operator's acknowledgement, because it may lack its own
site's later writes, which the peer holds. The acknowledgement is given with a load that rejoins.
Given with one that does not, it counts for nothing, also once replication is enabled there. A seed
that cannot reach its exporter opens, and not degraded: it adopts a fresh incarnation from the
exporter's own state and lacks only what replication brings.

**I-7. Retired streams are ordinary streams.** Every cycle pulls every known incarnation of every
site up to its fence, including the puller's own retired incarnations held by the peer. A cursor is
never pruned: a complete retired stream is a no-op until its fence rises. A site keeps a cursor for
an incarnation of its own that it has retired as well, starting at the sequence that incarnation had
reached, so that its own earlier changes count as applied (P-6). At a restore that is the sequence
the backup holds; at a seed, the sequence of that stream the seed holds. The fence of that
incarnation is the highest sequence known (the loaded rows' own, the peer's head and its fence). The
high-water mark the replay drains to is the highest sequence a holder in reach has received: what
the loaded rows hold and the head the peer reports. An instance that the site knows to be an older
one of its peer is no such holder for a restore (I-6). Nor, for a restore or a seed, is any instance
of the peer one for a stream of the site's own whose incarnation that instance does not know (I-10).
A fence bounds what is admitted and never the mark: what lies between the peer's head and a fence
was never reported before its instance was lost (I-8), and a mark set there could never be reached.
Fence and mark are kept apart from the cursor, so that a stream the peer holds further than the
loaded rows is pulled from the cursor before the site opens. A mark is reached when the stream's
applied watermark (D-5) reaches it. A seed opens short of a mark in one case. It has received every
stream to its mark; and every change at or below a mark that it holds in the buffer, an embedding
set waiting under step 9 of D-4 apart, which holds no watermark (D-5), waits for a missing
dependency, for no entity named by a purge that waits in the buffer as unknown or for clock skew
(D-10), and is one that the exporter's current incarnation said, in the report the marks were taken
from or a later one, that it holds in the buffer for a missing dependency as well (I-10). No seed
from that exporter brings what such a change waits for, and waiting would keep the site closed for
nothing. The seed then opens, and not degraded: its marks and watermarks stay as they are, and the
changes stay in the buffer. One change at or below a mark that waits for anything else (clock skew,
an unknown version, such a purge), or that the exporter does not name, keeps the seed in replay. A
restore that is not a seed opens short of a mark only where it is left with no peer (K-4), and then
over whatever waits, whoever named it; any other is reported and seeded (D-10). A responder serves
every stream it holds, whoever its origin: that is what makes a site's own retired streams
reachable. A puller takes the streams a responder reports in ascending order of site identifier,
then of incarnation identifier, each to its extent, and a restore's replay takes them in the same
order: what a change finds when it joins depends on the order, so the order is fixed. It serves a
stream only from where it holds it without a gap (K-1): a request from below its lowest row is
answered with nothing, and the handshake reports where each stream is served from, so that a puller
which needs what was pruned learns it from the pruned-history check and is never sent changes across
a gap. A request says the same of its sender, and the report counts wherever it arrived (K-1): a
responder that needs what its puller has pruned learns it from the puller's request, and need not
wait until a pull of its own is answered. What a site needs is judged against what it holds when it
is asked, not against what it held when the report arrived: once it has received those changes, from
whichever instance served them and whether or not that instance's answer is credited to the peer, it
needs them no longer, and its alert of pruned history ends. Nor does it need what it would not
admit: of a retired incarnation's stream it needs nothing above the fence it knows when it is asked
(I-2), whatever head the report gives, and the need begins when that fence rises. In the check of a
restore or a seed that follows here, the fence of a stream, of whatever site, counts as no lower
than the head that the report gives. A handshake has merged the report before the check (I-3, I-5).
The answer to a completion's call moves no fence of the site's own incarnations, but for a fresh
adoption made on it (I-5). The mark is taken from such a head all the same, in that answer or an
earlier one, and the next exchange raises the fence to it: a site that learns that an incarnation is
retired sets the fence no lower than what it has received (I-3). So the fence spares a restore
nothing up to its mark. A restore whose peer has pruned, since the check at its adoption, what its
replay still needs stops at that check and is seeded; it does not replay for good. The check is made
at every handshake, and on the answer to a completion's call, also where that finds a mark standing
(I-6). The restore stops at the handshake or the answer that shows it, not when it is next
completed. What the site keeps of an earlier report (K-1), from before its backup or since its load,
stops no restore: it raises the alert alone, in maintenance too, for as long as K-1 keeps it and the
site needs those changes. A restore stops only for what its replay still needs: a stream of which it
has not yet received the changes up to its mark, or any stream while the mark is pending; what the
peer has pruned above the mark stops nothing, also while a change at or below the mark still waits
in the buffer: the site holds that change and needs nobody to serve it, though the mark may not be
reached, nor the restore open, before it leaves the buffer. Nor, at the adoption or in the replay,
does what an older instance of the peer has pruned of a stream it is not asked for (I-10), nor, at a
restore, what it has pruned of any stream: the peer's current incarnation may serve it, and shows it
itself where it cannot. While only such an instance answers, the restore waits as for a peer out of
reach. A restore that holds no row yet of its peer's site knows an older instance for this check and
for whether its peer is out of reach (I-6), and for nothing else: its answer still gives the mark
(K-1). It knows it by the reports that the site has kept and that instance's answer, merged in their
order (I-5), where they show its incarnation retired or another that wins over it. An enabling knows
none so: where the check refuses it, the site stays open isolated and may be enabled again. A seed
is stopped by what an older instance has pruned of a stream that it is asked for: the site has
written nothing since that would be lost, and another seed is the remedy. A seed is checked at its
handshakes alone: where the answer to its load's call shows already that its exporter has pruned
what it needs, it adopts all the same. A completion asks nobody once the seed has adopted, and
answers that it replays until a handshake shows it. Nor does the answer to a call that finds the
seed adopted meanwhile (I-6) stop it for what the exporter has pruned. The peer's part of a mark is
what the peer's current incarnation reports, and it falls with that report: where the peer reports
less of any stream than the mark asks for, its own current one included, or no longer reports a
stream at all, a retired one of the restoring site included, that part is what it now reports. A
stream of the restoring site whose incarnation the peer does not know, or no longer knows, counts
here as not reported (I-10). The peer was seeded since, or was put back to an earlier state (I-10),
and the changes above what it reports existed only in what it lost: no exchange with it can bring
them. A peer whose own stream falls so has gone back, and nothing more is made of it here: where
nobody received what it lost, what it writes there next parts from nothing. At a restore, a mark
whose giver the site has since learned to be an older instance does not fall: it is pending (I-6),
and the next completion takes another. A seed's falls, whichever instance gave it. The fall is of
that part alone: a mark never falls below what the site itself has received of the stream, the
loaded rows and what it has received since, which it holds already and has nothing to wait for. Nor
does it ever raise one: a site that has received more of a stream than its mark asks for, some of it
still waiting in its buffer, keeps the mark it has. The peer's part of the mark of a stream of the
peer's own site is nothing where the peer's current incarnation answers a request for that stream
that it holds another change at the sequence asked from (I-10): what it reports of the stream is of
another history than the site holds, no exchange with it can bring what would follow the site's own
rows, and the mark is what the site itself has received. Said while the mark is pending, it moves
none: the replay asks again once a completion has taken the mark. That peer has gone back, and
nothing more is made of it here: it is found as I-10 says once it knows this site's current
incarnation, which a restore that went on waiting could never show it. Where the same handshake
shows the instance retired, pruned history is the end that is shown, since a seed answers both; the
retirement is reported beside it. It is not forwarding between three live sites, which is out of
scope.

**I-8. A retired instance fences itself.** A running instance that learns its incarnation is retired
stops writing changes of its own and raises an alert, which stands while it is fenced, and that is
for good. It still serves its streams up to its fence, and its peer still pulls from it. It may
still pull, and applies what it pulls, which stamps nothing of its own. It learns in an exchange:
every pull request carries the incarnations the puller knows, the retired ones with their fences
(I-5), which the responder merges as it would any incarnation update, and a responder that finds its
own current incarnation retired there fences itself before it answers. Fencing sets the fence to
what the instance has written (I-3) and stops writing **under the same exclusion that allocates
sequences** (T-1), so that no write of its own commits above the fence it reports. It reports that
fence in the same answer, and the puller merges it before it admits the changes, so the peer takes
everything the instance wrote, a purge included. The exchange in which an instance fences itself
reports it, and later exchanges do not report it again; the alert says so meanwhile. A fenced
instance lists its own incarnation as retired, with the raised fence. A restored or seeded instance
that learns during its replay that its incarnation is retired does not open: it is fenced, and its
restore stays at the replay, refused as read-only because its incarnation is retired, however often
it is completed.

A restore therefore does not supersede an old instance that is still running: it merges with it,
however late that instance's writes arrive, provided the instance reports them before it is lost.
This is what lets a site that was restored while its peer was unreachable, opened degraded and
then lost the incarnation contest keep the writes it made meanwhile.

**I-9. A restored site writes nothing before it adopts.** Until it has adopted an incarnation it
refuses every write as not adopted, before any other refusal, and takes part in no exchange, so that
whatever calls it or delivers to it finds it out of reach; so does a restore or a seed load that the
pruned-history check has stopped, which can only be seeded or restored again. Of an exchange that
was under way when it stopped, such a restore or seed load applies and records nothing more, but for
a refusal that its peer gives it (K-2). Where the service was started since, that exchange has ended
(P-9), and the refusal is not recorded either: what stands is the stop, and the seed or the restore
that remedies it asks the peer for itself. An answer that it would itself have refused for the rule
version (P-9) is dropped as any other is, since it judges no answer of an exchange any more. An
answer to a completion's call that was under way ends the alert of a refusal (K-4), and does nothing
else, unless it shows that the instance has gone back (I-10). Where the instance has stopped by the
time a pull ends whose handshake was completed, the pull answers by that. Whether the instance has
gone back is asked first, of a restore that had stopped before as well: the pull in which that was
found ends there and answers so (I-10), and any other finds the peer out of reach, whatever was
completed before and whatever its own answer shows, also where the peer refuses it. At a restore or
seed load that the pruned-history check has stopped, by that handshake or by another exchange since,
the pull answers as completed, whatever was not asked for, was dropped or got no answer: parts of
the judging (X-4), changes or chunk sets (G-8); but a refusal that its peer gives it is its answer,
and is recorded as K-4 has it. A pull whose handshake is refused, by the peer or by the instance
itself for the rule version (P-9), ends with that refusal, which is its answer: what stops the
instance afterwards comes after the pull. An instance that had gone back before it took or made the
refusal records nothing of it (I-10) and finds the peer out of reach. A pull whose handshake is
answered after either stop finds the peer out of reach, and so does every later one, which asks
nothing: it is the instance that takes no part, and its step and its alert say why. An instance
opened isolated that the check refuses at its enabling stays opened isolated, and may be enabled
again (K-2). Between loading a backup or a seed and adopting the new incarnation (I-1), a site makes
no replicated write of any kind: no change, no audit event, no credential. What a restore has to
record is written afterwards, under the new incarnation. A write made earlier would take the next
sequence of the old incarnation, which the peer may already hold for a different change. The
adoption itself is the first write of the new incarnation: it logs the creation of the site's own
`Site` row where the loaded rows hold none, as at the first seed of a new site, and an update of
that row otherwise.

At an instance that has adopted its incarnation and is not open, setting a local password or a sign-in
name at the console, with its audit event, is accepted through the refusal of maintenance, because a
restored site may not open before it is done. Nothing else that a person or a command writes is, but
for the override of T-6: a write that also enables the account, or marks it as a break-glass one, is
refused. No other refusal is lifted, as with that override. What the restore itself records is not
refused as maintenance: the registration of K-4, and the audit event of its reset of the site's
credentials, which is written in the transaction of the adoption, so that no adopted site lacks it.

**I-10. A site does not go on from a state its peer has passed.** A database put back to an
earlier state without the restore procedure (a virtual machine reverted, a file copied back, a
server that lost its last commits) goes on under its old incarnation and gives sequences to other
changes than those it gave them to first. Its peer shows it. Whatever reports how far a side has
received a stream (either side of an exchange, the answer to the read-only incarnation call) gives
with that sequence the identifier of the change received there. The identifier is kept with the
cursor, since the change may since have been pruned, and a seed gives it with each starting cursor
where the exporter holds it: in its row of that change, with its own cursor, or at the stream's log
start (K-1) where that row was pruned. A restore gives it in the same way to the cursor of the
incarnation it retires (I-7). Such a report names as well the changes of that stream that the side
holds in the buffer for a missing dependency, each by its sequence and its identifier (I-7). A
request for the changes of a stream likewise names the change the
puller holds at the sequence it asks from.

An instance compares what it is told of every stream of its own site with its own log. In every
comparison of this rule, by whichever side and of whichever site's stream, an instance holds a
change at a sequence where it holds the row there, and at the stream's log start (K-1), whose
identifier it keeps though the row was pruned. It **has gone back** where the peer has received more
of the stream the instance writes under than the instance has written, where the instance holds
another change at the sequence reported, or where a responder says that it holds another change at
the sequence the instance asked from. A responder that finds so of a stream of the puller's site
serves nothing of it and says so; one that finds so of a stream of its own site has gone back
itself, and is judged before it serves anything. Where it concludes nothing of that stream, because
it does not know the puller as the peer's current incarnation, it serves nothing of the stream and
says that it holds another change there, as it does of a stream of the puller's site: a restore that
asked would otherwise wait for good on a mark that no exchange can bring (I-7). A peer that has
received more than the instance has written is evidence by the sequence alone. Of a stream of its
own site that the instance does not write under, only the peer's current incarnation shows it, as
this site knows that incarnation once the report is merged (I-5). A load that has adopted nothing
yet writes under none: its loaded rows may be behind what the peer has received, as those of any old
backup are, and only another change at one sequence shows that they have gone back. An older
instance of the peer that still runs may be the only one to hold what a lost instance of this site
wrote after it went back, and would otherwise stop every instance that replaces it, one after the
other. Told of such a stream by an older one, the instance goes on; neither then serves the other
anything of that stream, and the rest of the exchange is as any other. The instance so told in an
exchange raises an alert, which names the peer, the stream and the lowest sequence it was told of:
from somewhere at or below it on, the older instance holds other changes than this site does, and
they are lost with that instance unless they are carried over by hand. They may be what this site
wrote after it went back, or what it wrote before, where only the older instance had received that.
The alert stands for good, since nothing the site can see ends it; dismissing it is an operator's.
The same alert is raised for what an older instance of the peer alone has received and cannot offer.
A report of how far a side has received gives every stream it holds changes of, whether or not it
knows the stream's incarnation (I-5), and this rule compares each of them, whichever instance of the
peer reports. Of a stream of the instance's own site whose incarnation the reporter does not know,
neither a restore nor a seed takes a mark from such a report, no fence rises by it, and the site
does not ask the reporter for the stream on it (I-7). It is that incarnation's last report of the
stream all the same, for what may be asked of an older instance, as said below. Where the peer's
current incarnation so shows that it has received more of a retired stream than the instance has,
that is no going back, but the instance may lack what its own site wrote. Once it is open it raises
an alert, which names the peer, the stream and the first sequence it lacks, and stands for as long
as that is the peer's last report and the instance has received less. If the peer has yet to receive
the row of the instance's site, it will know the incarnation then and report its fence (I-3); the
alert ends, and the changes are pulled. If that row was pruned before the peer had it, no exchange
brings them: they are copied out by hand at the peer before it is seeded. Where an older instance of
the peer so shows, on either side of an exchange, that it has received more of a retired stream of
the instance's own site, whose incarnation it does not know, than the fence the instance holds once
that exchange is merged, the instance admits nothing above the fence (I-2) and reports it: the alert
names the first sequence above the fence. An older instance that knows the incarnation raises its
own fence to what it has received when it learns that the incarnation is retired, in that exchange
if not before, and reports it (I-3), so that nothing is left above and the instance takes it as
before: of such a stream nothing is reported, though the exchange that tells it shows more than the
fence. One that holds no row of the site can never learn that (I-5). The alert is not raised before
the peer's current incarnation has reported since the load, or since the peer was registered again
(K-4) if that is later: the fence may still rise with that report. A showing made before it is not
kept: the next exchange with the older instance makes it again. Of two changes at one sequence
nothing is concluded where either side has no identifier to give or the instance holds no change
there, below its log start or above what it has received: neither is evidence. A side that has
received a stream only to below the other's log start lacks changes that were pruned, and the alert
of pruned history shows that (I-7). It does not show whether the two histories had parted as well,
which nothing left can show: before the one is seeded from the other, what it alone holds is looked
for, and carried over by hand. The comparison is made under the exclusion that allocates sequences
(T-1), against the head at that moment, and before anything else the exchange brings is merged.

Of a stream of its own site that it does not write under, an instance asks an older instance of the
peer for nothing, and admits nothing from one, until the peer's current incarnation has reported to
it since its load, or since it registered the peer again (K-4) if that is later, and while it has
received less of the stream than that incarnation last reported. Such a report counts where the
site, as it makes the comparison, knows the instance that gave it as the peer's current incarnation,
and so holds the row of the peer's site (I-5); it may come in an exchange, whichever side asked, or
in the answer to the incarnation call. It counts while the instance that gave it is the peer's
current incarnation: a newer one has to report for itself. An answer to a completion's call that
finds a mark standing (I-6), judged as if what it says of the peer's incarnations were merged, or
that finds the instance open, brings no such report: it may be older than the one that came with the
mark. Nor does the answer to an enabling that is refused, whoever gave it: such an enabling leaves
the site as it was, but for what K-2 and K-4 have it record, and the next one asks again. Without
that report, what a lost instance wrote after it went back, received by an older instance alone,
could come in first, and the peer's current incarnation would then stop a site that was restored
from a sound backup. For the same reason a restore that rejoins opens only after such a report,
unless it opens degraded (I-6) or asks nothing of its peer (K-4): a restore whose loaded rows hold
no row of the peer's site needs one exchange more after that row has arrived, and a backup of a site
that had gone back is found by it before anyone writes. None of this helps a site that does not know
that a newer instance of its peer exists. An older instance of the peer that still runs is therefore
to be stopped, or cut off, before a restore.

An instance that has gone back stops for good. It refuses every write as read-only for that, before
any other reason, and answers a completion and an enabling for that too, before any other reason. A
report that a load, a completion, an enabling or a start gives of it carries the refusal that its
writes meet: as not adopted where it stopped before it adopted, and as read-only for that otherwise.
It names no incarnation where the instance had adopted none, and otherwise the one that the instance
wrote under when it stopped, also at a site that was never restored. A report of a stop at pruned
history carries no refusal (K-2). An instance that has gone back takes part in no exchange, so that
whatever calls it finds it out of reach, treats no peer as current (X-3), applies and records
nothing of one that was under way when it stopped, a refusal included (what the pull then answers,
I-9), gives no seed, purges, prunes and removes nothing by retention, ends its alert of a refusal as
not registered or as deregistered (K-4), and raises an alert that stands and names the peer. The
alert of what it lacks of a retired stream, said above, goes on standing where the instance had
raised it: the peer still holds those changes, and the instance takes in no report that could end
it. One that stops before it has opened, in the replay of an enabling included, shows none. It goes
on serving readers. It tells the peer nothing, and its incarnation is not retired by this: the
restore or seed that replaces it does that. What it wrote since it went back may exist nowhere else,
and is carried over by hand. So is what it wrote before, where an older instance of the peer that
still runs alone received it: the alert that stands is the notice of that loss too. A seed from the
peer's current instance does not bring it, and the comparison may not show it again once the seed
has replaced this instance. A restore or the load of a seed that finds so of its loaded rows, an
enabling after an isolated restore included, stops where it stands and does not open: before its
adoption where the answer to the incarnation call shows it, so that it adopts nothing and refuses
writes as not adopted (I-9), and in its replay otherwise; the remedy is a backup from before the
instance went back, or a seed, and for a seed so stopped one exported after the stop. The comparison
comes before the pruned-history check (I-7), which judges whether to go on from rows that this one
may show are wrong. Both come before the clock and the counter are judged for an adoption (T-5),
where the answer to a call is what the adoption rests on: at a load, a completion, an enabling and a
start alike, each as far as it makes the check. Neither reads the clock, and a clock put right mends
neither. So an instance that holds another change than its peer and whose clock is out stops as gone
back, and is not refused as uncorroborated. Where the call of a load, a completion or a start is not
answered nothing is compared, and the clock and the counter decide alone; an enabling then leaves
the site open isolated (K-2), but at a site left with no peer, where it goes on under the
incarnation that the site has (K-4). The read-only incarnation call tells the side that answers
nothing of what the caller has received, and judges nothing there.

To a restore, a peer that has gone back is one it cannot reach (I-6). Where one site has gone back
and the other is being restored, the operator restores again, opening degraded, and then seeds the
site that has gone back from it. What the stopped site had received of the restored one, and the
backup lacks, is then held by the stopped site alone. It is carried over by hand before the seed
replaces that site, as what it wrote itself is; until then it can be read there.

The check is as good as the exchange that makes it. What was written between going back and the next
exchange is not prevented, only found. Where the two sites have parted something is always shown,
however long that takes and whatever was pruned meanwhile; below the log start it is pruned history,
which does not say that the site has gone back. A site that was put back and has its peer
deregistered prunes by age alone (K-4), and may have pruned every row it wrote since. When it
registers the peer again, the peer has received the stream to a sequence above its log start, where
the rows are compared; to the log start, where the identifier kept there is compared; or to below
it, and then the peer raises the alert of pruned history.

## Registers and sets

**R-1. A mutable row is a last-writer-wins register.** It stores `UpdatedHlc`. A write, local or
replicated, is applied only when its HLC is higher than the stored one. A write whose HLC equals the
one a field it writes holds is that same write arriving again, since no two transactions share an
HLC (T-3), and is recorded as replayed, or as applied where it changes the coordinates that the row
records (N-3, D-7). Any other is recorded as superseded. A write that arrives again after a higher
one has overwritten it cannot be told from a losing write, and is recorded as superseded too, so
"replayed" is not a complete record of replays. The register therefore holds the requested value
with the highest HLC whatever the arrival order. A local update that sets no field changes nothing
and writes no change: it succeeds, as creating a directory principal again under the name it has
does (N-2). So does a local creation of a project's model policy or of a credential that gives no
value.

**R-2. Independent fields have independent clocks.** Where fields of a row are merged separately,
each has its own HLC (`FieldHlcs`) and R-1 applies per field. The creation of a row that another
site can also create (N-2) writes the registers it was given a value for, and no other. What a
directory's entry says of a principal it creates counts as a value for `IsDisabled` only where it
says that the principal is disabled. At a site that holds the row, what the entry says is written
where it differs from the stored value, the name and the flag in one update, and what the entry does
not say is neither compared nor written. A register nobody has written holds its default and has no
HLC, and any write to it stands.

**R-3. Removal is a value, not an absence.** No replicated row is deleted to express a removal.
Removing a member, a label, a role, an allow-list entry or an account writes a removed value to the
row's register, and the row is kept: `ProjectMembership.Role = None`,
`LocalGroupMembership.IsMember = false`, `LabelAssignment.IsAssigned = false`,
`RoleAssignment.IsRevoked`, `ProjectModelPolicyEntry.IsAllowed = false`,
`ModelProfileAccessEntry.IsAllowed = false`, `Principal.IsDisabled`, `LocalCredential.IsEnabled =
false`, `ModelProfile.IsRetired`. A row that expresses a relation has an identifier **derived from
what it relates** (N-2): project and principal; group and member; label and target; subject and
system role; project and profile; profile and principal. There is therefore exactly one row per
relation however many sites created it, a later re-add is a write to that same register, and R-1
decides between it and a concurrent removal. A deleted row would leave a concurrent re-add nothing
to compare against, and a row with a random identifier would let two sites grant the same thing as
two rows, of which a revocation reaches only one. Replicated rows leave only by X and K-3.

**R-4. Sets only grow.** Delete records, the retired-incarnation map and the purge set merge by
union (or per-key maximum) and never by last-writer-wins. An element leaves only when its entity
is purged.

**R-5. History is immutable.** Page revisions, document versions, derivation generations, messages,
audit events, purge records and changes are never modified once written, except as a purge defines
(X-5, X-6, X-8), as an expunge redacts messages (X-7), as the fields of a purge record merge (X-1),
as a text is replaced under R-9 when a change that waited is judged, and as origin-wins resolution
replaces a losing publication of a generation or a vector (G-3, G-4). A second write to a row of
user history is rejected and reported, as every rejection is (D-7); the replay of a row's own
creation is skipped, and the independent creation of a row with a derived identifier is resolved by
that row's rule (D-7). What is kept of a change's payload is what it says and not how it is spelled.
A site whose build can read a payload may store it, on arrival or when the change is judged again,
as that build writes the same values, and serves it so. Whatever looks for a change by what it
names, as a purge does (X-5, X-7), finds it in any spelling that the build reads. A payload that the
build cannot read (D-9), and a publication rejected for its text (R-9), are kept as they came.

**R-6. Counters do not replicate.** Nothing that is a count is replicated as a value; counts are
derived by query at each site, and per-site counters (failed logins) are site-local.

**R-7. A fact about one site is not stored on a shared row.** Whether a blob's bytes are present,
which profile a site offers by default, what a site has indexed: such facts live in site-local
tables, or on that site's own `Site` row, which only that site writes. A change to a site's own row
carries no actor, whatever caused it: the row re-asserts the site's own facts, and most of its
writes (the first start, an adoption) have no principal behind them. Where an administrator's action
changed it, the audit event of the same transaction says who. The other changes of a site's first
start and of an adoption, their audit events included, carry no actor either: the site starts and
adopts, not a principal. When a restored or seeded site opens, it writes its own row again, with an
HLC above everything it replayed, if the row does not already say what the site now is: a write its
earlier incarnation made after the backup was taken, which the replay brings back, must not stand as
the site's own fact.

**R-8. A collection that grants is rows, not a list.** A replicated collection whose members each
grant an access or permit a flow (the profiles a restricted project allows, the principals a
restricted profile admits, the members of a project or a group, the holders of a role) is stored as
one relation row per member under R-3, never as a list in a single register. A list register is
replaced whole by its last writer, so a site that edits an old copy of the list brings back a
member the other site removed. A list that only its owner writes, and that can only narrow what the
owner may already read (`Conversation.ProjectScope`), may stay a single register.

**R-9. A text that the two databases cannot both keep is refused.** A handler that takes a text
refuses the write as invalid, and writes nothing, where the text holds U+0000 or half a surrogate
pair. PostgreSQL stores no U+0000 in a text, and half a pair has no form in UTF-8, so neither can be
kept at both sites as it was given. The rule covers every text that a local write takes: titles,
page texts, names, file names, folder paths, comments, summaries, messages, reasons, settings, and
the texts of a publication (G-3). No handler replaces such a character in silence. The forms that
other rules give a text (the lower case of a key or a sign-in name, a blank comment that is none)
stand.

Three sources are cleaned before a handler is given their text, because nobody typed it and nobody
can correct it: what extraction takes from a file, a name that a directory gives, and what a model
answers. There each such character becomes U+FFFD. An identifier that a directory gives is never
changed at that border, since another text would name another principal (N-2); one that holds such a character is
refused.

A received change whose payload holds one is applied, with each such character replaced by U+FFFD,
and is reported as a fault of its origin, on both databases alike. Turned away, it would leave what
depends on it waiting for good or, for a `Purge`, would leave at this site what is gone at its
origin (X-1). The payload is read with the characters replaced, so that it is not taken for one that
the build cannot read (D-9), and the log keeps the change in the form it was applied in. The
replacement depends on the text alone, so every site that receives the change holds the same text.
A row whose identifier another rule derives from a text (N-2: a label, a setting, a chunking
configuration, an embedding space, a principal of a directory) keeps the identifier it came with:
nothing computes it again from the replaced text, and the report names the row.
The origin's own row differs until the field is written again there or, in a row of history, for as
long as the row is kept.

Derived data is the exception, because its text is bound to a hash (G-3, G-8) and can be made again.
A received publication that holds one is rejected and reported (D-7); an embedding set may wait for
it, which holds no watermark (D-4). A rejected publication is applied in no form, and the log keeps
it as it came, so that every site that is served it judges the same text. In the log such a
character is an escape of the payload's JSON, which both databases can store, the payload being kept
as text.

The load of a seed replaces such a character in a row in the same way, and names the row. The chunks
of a generation of which one holds it are not stored, nor the vectors on them, and neither is a
chunk set that a peer serves and that holds one. What follows for the source is in G-8.

## Projections

**P-1. A projection is a pure function.** Structures that cannot honour every register at once, or
that depend on a graph, are computed from replicated registers, sets, graphs and the purge set by
the rules below. They are never repaired in place and never stored as replicated pointers. Equal
inputs give equal projections at every site, whatever the arrival order. Recomputing every
projection from scratch gives the same result as the incremental computation on apply; the harness
uses the full recomputation as its oracle. A tombstone is not an input to any other entity's
projection, with one exception: a deleted project keeps its key (P-3).

**P-2. Page tree** (`Page.ParentPageId`, `Page.IsDisplaced`). Inputs: the `RequestedParentId`
registers, page liveness and each page's `ProjectId`. A requested parent is *effective* only if it
exists, is live, is not purged and is in the same project as the page; otherwise the page is
placed at its own project's root and flagged. A delete-conflicted parent is live, since
delete-conflicted is not deleted (P-5). Walk from each page up its effective parents. If the
walk enters a cycle, the cycle member whose parent register has the highest HLC (ties by lowest
page id) is placed at the root and flagged, and the walk is repeated. A flagged page keeps its
register; an editor re-parents it by writing a new value.

**P-3. Project key** (`Project.Key`). Inputs: the `RequestedKey` registers of every project that has
not been purged, live or deleted. A key is made of ASCII letters, digits and hyphens, and a request
for a key with any other character is refused as invalid. Keys are compared in their normalised
form, their lower-case form, which is the form stored. Projects are taken in the order of their key
registers' HLCs, ties by lowest project id, since one transaction stamps every register it writes
with one HLC (T-2, T-3). Each receives its requested key if no earlier allocation holds it,
otherwise the first of `<key>-2`, `<key>-3`, ... that no earlier allocation holds. A deleted project
keeps its key until it is purged. A key therefore moves only when its holder is purged or renamed,
never on a delete or a restore. The owner of a project whose key was suffixed is told only that the
key was taken, never by what, because the holder may be a project they cannot see.

**P-4. Current revision and conflict.** Inputs: the revision graph (every `PageRevision` or
`DocumentVersion` with its parent and merged-from edges) and the purge set. A purged revision stays
in the graph as a stub (X-6) and is transparent: the **effective heads** are the unpurged revisions
that have no unpurged descendant. The current revision is the effective head with the highest HLC.
The entity is in conflict when it has more than one effective head. A revision may name any revision
as its parent, not only the current one: that is how a conflict is worked on. A merge revision
naming every effective head resolves the conflict at every site. An entity with no unpurged revision
has no current revision and is shown as removed content. Neither the current revision nor the
conflict flag is a stored register.

**P-5. Liveness of a page or document** (`IsDeleted`, `IsDeleteConflicted`). Inputs: the grow-only
set `Deletes = {(DeletedHlc, DeletedHeads)}`, the register `RestoreHlc` and the revision graph. Each
`Delete` adds a record with its HLC and the heads the deleting site could see. Since a delete
records what the deleting site can see, the handlers that write one need the projections: the
effective heads of P-4. Let *D* be the records with `DeletedHlc > RestoreHlc`. A record *covers* a
revision when the revision is one of its `DeletedHeads` or an ancestor of one. `IsDeleted`: *D* is
non-empty and every effective head (P-4) is covered by a record in *D*. `IsDeleteConflicted`: *D* is
non-empty and the entity is not deleted. Only `Restore` writes `RestoreHlc`: the explicit restore,
the banner's keep action, and a save made through the UI on an entity the user can see is deleted or
conflicted (in the same transaction as the revision). A replicated `AddRevision` never writes it,
and nor does a save through the API: on a deleted entity it makes the entity delete-conflicted, as a
replicated revision does. The API has an explicit restore. Metadata changes never affect liveness.

**P-6. Liveness of a project** (`IsDeleted`, `HasUnseenContent`). Inputs: the grow-only set
`Deletes = {(DeletedHlc, ObservedWatermarks, ObservedAbove)}`, the register `RestoreHlc`, and the
membership coordinates of the project's content. Each `DeleteProject` records the deleting site's
applied watermark per origin incarnation: for its own stream, the sequence of the delete's own
change, and for an incarnation of its own that it has retired, its applied watermark for that
stream (I-7), which after a replay includes what the peer returned. A record names every
incarnation the site keeps a cursor for, one at zero included: a watermark it does not name is zero
all the same, but a record has one form. It also
records, in `ObservedAbove`, the membership coordinates of the live content of the project that the
site holds **above** those watermarks, which is empty unless an unrelated change in a stream is
buffered. As for a page, a project's delete records what the deleting site can see, so the handler
that writes it needs the projections: the liveness of the content (P-5, P-7). A record *covers*
coordinates that are at or below its watermark for their origin incarnation, or that it lists. The
**live content** of a project is every page and document in it that is not deleted (P-5), and every
revision, version and undeleted attachment (P-7) of one. A purged revision or version, of which
only the stub row remains (X-6), is not live content and has no membership coordinates.

Let *D* be the records with `DeletedHlc > RestoreHlc`. `IsDeleted`: *D* is non-empty.
`HasUnseenContent`: *D* is non-empty and some live content of the project has membership
coordinates that no record in *D* covers. Membership coordinates are, for a page or document, the
coordinates of the write its `ProjectId` register holds (N-3), so a move in counts like a
creation; for a revision, version or attachment, its own creation coordinates. A watermark for an
incarnation a record does not name is zero. While `HasUnseenContent` stands the project is not
purged (X-3); an Admin restores it or confirms the deletion with a new record, which covers
everything the confirming site holds, whatever else is buffered there.

A local write to a project the site sees as deleted, or to anything in it (a creation, a move in or
out, a delete, a revision, a version, an attachment, a change of metadata, a restore of a page or
document), is refused as invalid; the project is restored first. Three things are not refused: the
project's own restore, its confirming delete, and any purge (X-3, X-7). A replicated write is
applied (D-8) and raises unseen content.

**P-7. Liveness of an attachment.** An attachment has no revision graph, so `DeletedHlc` and
`RestoreHlc` are two registers that each keep their maximum, and the attachment is deleted when
`DeletedHlc > RestoreHlc`. The row records the coordinates and the origin's wall-clock time of the
delete that `DeletedHlc` holds, and of two with one HLC those of the one with the lower coordinates
(N-3). It also takes its page's project, as a membership, and its page's liveness. A purged
attachment has no row and so no projection. A project's deletion is the project's own projection
(P-6) and changes no liveness below it: deleting a project makes none of its pages, documents or
attachments deleted.

**P-8. Lexically active generation.** For a source, the published generation ranking highest by
`(ConfigId == active configuration, ExtractorVersion, ChunkerVersion, ConfigId)`. The two versions
are integers and compare as numbers, and `ConfigId` compares as an identifier (N-1). The tuple is
unique per source. The *semantically* active generation in an embedding space is site-local (the
newest generation of the same source fully embedded there) and is not claimed to converge. A
generation row exists only once its chunk set is complete (G-1), so a published generation is a
complete one.

**P-9. Projection rules are versioned.** The rule version at the head of this document, and the
lowest rule version a release can safely replicate with (its *minimum compatible* version), are
carried in every exchange, one that is only a handshake included. A release that raises the rule
version carries a **re-projection step** that recomputes every projection from registers, sets and
graphs under the new rules, which P-1 makes possible. An instance exchanges nothing, and opens to
nobody, on projections computed under another version than its build's: a start runs the step where
the two differ, and the load of a backup or a seed does no later than its adoption. Wherever that
step runs, at a start on an earlier version and on a state that was put back as well, the last pull
from each peer counts no more for retention from then on (X-3). A start, on whatever build, ends
every pull that the site has under way, from its first request on, also where its process goes on:
what the pull has committed stays, and nothing more of it is applied or recorded, a refusal and the
chunk sets it asked for included. The next pull asks again, from the received cursors. While two
sites run different rule versions: registers, sets and graphs still replicate; the claim that
projections are equal is suspended, and both dashboards say so; and **retention issues no purge**
(X-3) at either site, because a purge is final and its conditions are projections the two sites may
compute differently. An expunge names its entities and reads no projection, and stays available. A
release whose rule change would be unsafe even so (anything access decisions read: project liveness,
keys, tree placement across projects) sets its minimum compatible version above the old one, and a
site refuses to replicate with a peer below its minimum, as for a protocol mismatch. Each site
judges the other by its own minimum alone. A site that finds its own version below the minimum that
a request gives answers it as any other request, and records what it reports; the site that asked
refuses the answer. Where the versions do not fit, exactly one of the two sites refuses, whichever
asks, since no build's minimum is above its own version. The check is made in the handshake, not
left to release notes. The alert that a peer is below the minimum stands whenever the peer's last
report is below the minimum the site now runs, so it appears as soon as the site is upgraded and not
only at the next exchange. A request or an answer refused for the rule version records the peer's
rule versions, so that this alert can stand, and nothing else of what it reports. Two other things
in such a message are read: what it reports of this site's own streams, which I-10 compares before
this refusal is judged, and the incarnation it names as its sender's, which tells whose versions
they are. Neither is merged into anything. A refusal received from the peer names no sender, and the
versions in it are not recorded; the peer's own request brings them. A message from an instance that
this site knows to be an old one of the peer is refused the same and records none (K-2). From any
other the versions are recorded, also where this site has not heard of its incarnation, since a
refused message tells it of none. Where two instances of the peer run, each such message replaces
the versions the one before it left, until an exchange that is not refused tells this site that one
of them is old (I-5).

**P-10. Sign-in name.** Inputs: the `SignInName` registers of every local credential, enabled or
not. A name is made of 1 to 64 ASCII letters, digits, dots, hyphens and underscores, and does not
have the form of a UUID, with its hyphens or without them, so that whatever takes a name or an
identifier never mistakes one for the other. A write of any other name is refused as invalid. Names
are compared in their lower-case form, which is the form stored. A name belongs to the credential
whose register holds it with the lowest HLC, ties by lowest principal id. Nobody can sign in by a
name to a credential that holds it and that it does not belong to. Administrators are told of every
such credential, and whether it is a break-glass one, until it or the one the name belongs to is
renamed, or gives the name up. One that is disabled is not reported, and is again if it is enabled.
It is not given another name in the meantime, as a project is given another key (P-3), because its
owner would not know it. A disabled credential keeps its name. A local write that leaves the
register as it is writes nothing and succeeds, since a higher HLC could do harm. So it is with the
name the credential already holds, which it could lose by the write, also where another credential
holds the name too and it belongs to that one; and with no name for a credential that has none,
which could take away the name it was given at the other site a moment before. So it is with a
creation: one that gives no name writes no register for it. The register then has no HLC, so a name
given at either site stands, whichever was written first. A local write of any other name that
another credential held at the site already holds is refused as invalid, whichever of them the name
belongs to; a replicated one is applied (D-8). To whom a name belongs is computed when it is read
and is stored nowhere.

The credential a name belongs to may be a disabled one, so this rule can shut out every administrator
who could rename either. Two things answer that. The console can give a local account a sign-in name by
its principal identifier, as an ordinary write under this rule. And a restored site opens isolated or
degraded only when every enabled break-glass credential has a sign-in name that belongs to it; one
with no name does not pass.

## Dependencies and apply

**D-1. A change waits for what it needs.** Every change lists the entities it requires to exist
(`Dependencies`): the project of a new page, a requested parent, the page of a revision and its
parents, the document of a version and its parents, the heads a delete observed, the source of a
generation, the conversation of a message. The applier buffers a change whose dependencies are
absent; it never fails the change and never applies it against a placeholder. The list holds those
entities and no others. The row a change updates, deletes or restores is required without being
listed: such a change at a site that does not hold the row waits for it, with the row named as
missing. Nor does an update list again what the row's creation listed, the principal of a
credential, the project of a project's policy, the profile of a profile's access restriction or
what a relation row relates: it lists only what it newly names, a requested parent, the project a
move names or a default profile. A later write to a relation row is such an update (D-7). Waiting
is for received changes. A local write that names an entity the site does not hold
is refused as invalid, a model profile that names an embedding space the site does not hold among
them. So is a write that names, as a page's requested parent, a page the site holds in another
project than the page's own, or for a move than the project moved to: P-2 would place the page at
its project's root and flag it at once, and that is for what concurrent writes leave, not for what
one writer asks. The check is the writer's, at a creation, an update and a move alike; a received
change is applied as it is, and P-2 decides. So is a message that names, as the message it answers, a message of another conversation: an
answer is of its question's conversation, and history is built within one (data model). An entity
in the purge set is not one the site does not hold: a message's prompt sources and
citations, and the page or document one belongs to, may be purged, and the message is then stored as
X-5 and X-7 say; one the site never held and has not purged is refused like any other. An audit
event may name any entity (X-9), and the generation a citation names is not checked: it is derived
data, which a site may hold or not (G-6). Against that, the replicated creation of such a profile,
arriving before its space, applies, and the reference is ineffective until the space arrives. A
change with a purged entity in its purge scope (X-9) is not buffered: X-2 is checked first (D-7).

**D-2. What satisfies a dependency.** An entity that exists live, exists as a tombstone, or is in
the purge set.

**D-3. Graphs are never evaluated partially.** A revision's parent and merged-from revisions are
dependencies of its `AddRevision`, and the heads a `Delete` observed are dependencies of the
delete, so P-4 and P-5 are never computed over a graph that lacks them. The one exception is a stub
created by a purge (X-6), which may name a parent that has not arrived: that parent is absent from
the graph until it does, and the projections are recomputed then.

**D-4. An embedding set is judged against rows, in a fixed order.** For a `PublishEmbeddings` of
one generation in one space, carrying the output hash *h* of the text it embedded:

1. the set's purge scope names an entity that is purged, its source or its page or document:
   recorded no-op (X-2, X-9);
2. the source row or the `EmbeddingSpace` row is absent: buffered (D-1);
3. the space is neither active nor warming at this site: discarded and recorded, since no query
   here could use the vectors;
4. the source is superseded, deleted, or its project's policy allows no eligible profile of the
   space (G-5): discarded and recorded. This step reads the source's currency, its liveness and
   the policy only; whether a generation exists and has chunks is for steps 6 to 9. If the source
   becomes embeddable later, the reconciler supplies the vectors (G-7);
5. a higher-ranked generation of the same source (P-8) is already fully embedded in the space at
   this site: discarded and recorded, since the set could never be selected here (G-6);
6. the generation row exists and holds *h*, and this site holds the generation's chunks (G-8):
   applied, replacing any stored set computed from another hash;
7. the generation row exists, holds another hash, and was published by the origin site of the
   source: discarded, because *h* is a losing text here, and no publication of another site can make
   it the winner (G-3). An earlier publication of the origin site itself, under another incarnation,
   still can (N-2) where it has yet to arrive. The set is discarded then too: nothing at this site
   tells that such a one is to come, and a set that waited for it would as a rule wait for nothing
   and hold pruning (K-1). Where one does come, the reconciler supplies the vectors (G-7);
8. the generation row exists and holds *h*, this site does not hold its chunks, and the generation
   is not the lexically active one (P-8): discarded and recorded. A site keeps chunks only for the
   lexically active generation and for cited ones (G-6), so it will never hold these;
9. otherwise (no generation row yet, a row from a non-origin site with another hash, or the
   chunks of the lexically active generation not yet held here): buffered with reason
   `AwaitingGeneration` until that changes.

Steps 1 and 2 are the purge check and the dependency check that every change passes in the order of
D-7, so the skew check (T-4) and the check for an unknown type (D-9) fall between them. A set that
contradicts itself is rejected after both of those and before step 2 (D-7): none of the steps from 2
on is asked of it, and it waits neither for its source or its space nor under step 9. One that gives
another page or document than its source has is rejected after step 2 and before step 3.

Buffering under step 9 is never passive. A set that waits for the chunks of the lexically active
generation makes the site derive them or fetch them (G-8), and every set buffered for a source is
judged again whenever a generation of that source is published, embedded or collected at the site,
or the site comes to hold chunks of one that it did not hold, fetched from the peer or derived by
the site (G-8). Besides that it is judged at its turn whenever the site judges its whole buffer
again, which every exchange does in which the site pulls (T-4, D-5), and at no other moment: that
its space was retired, that the build was upgraded, that a later revision of its source arrived or
that the site derived once more a generation whose chunks it holds judges it only when its turn
comes. A set for a generation that a tool-chain upgrade, a seed or the remedy of G-8 has left behind
therefore ends at step 5 or step 8.

A set buffered under step 9 does not hold the applied watermark (D-5), however long it waits. What
it waits for is derived data, which converges by selection (G-6) and not by history. The set stays
in the buffer, durably held, and is judged again as above; lag, acknowledgement (K-1), retention
(X-3) and the replay of a restored site (I-7) go on as though it were not there. The one thing it
holds is the buffering site's own pruning of that stream, which stops at the set's row and is
reported once the row is acknowledged and past the minimum age (K-1). A seed's cursors and a pull's
acknowledgement pass it too, so a seeded site may never receive the set and its origin may prune it;
where it is missed, the reconciler supplies the vectors (G-7). Otherwise a set waiting for chunks
that no site can supply (G-8) would keep a restored site from opening, since a site that has not
opened derives nothing, until the tool chain was raised at its peer.

**D-5. Buffering never stalls a stream.** Each origin incarnation has two cursors. The *received*
cursor advances past every change that is durably stored, applied or buffered, and drives the next
pull. The *applied* watermark is the highest sequence below which nothing is buffered, an embedding
set waiting under step 9 of D-4 apart, and drives lag, acknowledgement and retention. A change
rejected at admission as above a fence (I-2) is none of the three, and the received cursor does not
pass it: a fence can rise later (I-3), and the change must then be pulled again. The batch that
meets one stops there, and the record of that rejection is removed when the change is admitted under
the raised fence, so that its alert stands only while a rejection stands. A change rejected because
its coordinates are held under another identifier is recorded as rejected, and the cursor may pass
it.

A change that was admitted and then rejected, for whatever reason (a second write, a fault, a
contradiction with itself, or a publication for its text, its form or its hash), is stored in the
log with that disposition, and is from then on a change of its stream as any other: the cursor and
the watermark pass it, it is acknowledged, pruned and served (K-1, I-7), in the form that a purge
leaves it in (X-5, X-7), and the site that receives it judges it for itself. A change rejected at
admission is not stored in this site's log and is not served from it: where its coordinates are held
under another identifier, the change that holds them is what stands in the log and is served. A row
above the received cursor of its stream, or above the last sequence written where the stream is the
site's own, is no part of the stream: it is not served, and does not count as where the stream is
served from.

A change buffered for a missing dependency is judged again when what it waits for arrives, in the
batch that brings it and not only at the next exchange, so that the applied watermark is held back
no longer than the wait itself. It is judged at the end of the transaction that brings or releases
what it waits for: after every change of the batch, or of the part that a purge bounds, of a batch
and of a judging of the buffer alike (X-4), and not in the middle, so that what waited does not go
ahead of changes that arrived in the same batch. An embedding set that waits for a generation waits
for no dependency, and is judged as said below. A site that judges its buffer again takes the
buffered changes in the order a pull takes them, by site, then incarnation, then sequence, and never
one before a change it depends on. Everything released at one judging takes that one order, whatever
each of them waits for, clock skew included. Each change has one turn in that order. One whose
dependency was released before its turn is judged at its turn, or, where a purge bounds the judging
before that turn comes, at the end of the part that released the last of what it waited for (X-4).
One that waits for skew or as unknown keeps its turn, since it does not wait for that dependency
yet. One that at its turn depends on a change still in the buffer, whatever that one was buffered
for, is judged at the end of the transaction that releases what it waits for, after every change
that had its turn there, and not as soon as that change has left the buffer. The changes so judged
are taken in rounds. A round takes, in the same order, every one of them that waits for nothing more
as the round begins; what waits for one of these, whatever else it waited for, is of a later round,
until nothing more is released. An embedding set that waits for a generation has its turn like any
other change, and is judged after the last round of the part in which that turn came. Outside its
turn it is judged only in a transaction, whatever that is for, in which one of the things that D-4
names happens to a generation of its own source, after the last round there too. A set so applied
embeds a generation, so the others that wait for its source are judged again, in the same order,
until none is applied. A purge is never judged there, since it has a transaction of its own (X-4):
it is judged at its turn, and one whose turn went by while it waited for a dependency, which no
origin writes, at its turn when the buffer is next judged (T-4). A change that the skew check holds
at its turn has had its turn: it is held until the buffer is judged for skew again (T-4), though the
clock has moved meanwhile, and so is every later change of its stream whose HLC is no lower, whether
that one waits for skew as well, or arrives in the batch before which the first was held or in the
one that brought it. Where only the changes deferred for skew are taken, those of a stream before a
batch of it (T-4) or those of the origin it names by the override (T-6), the turns are theirs alone,
and what else waits for one of them is judged at the end.

A write of the site's own judges nothing in the buffer, D-4's own case apart: where the write, a job
or a fetch of the site publishes, embeds or collects a generation, or comes to hold the chunks of
one that it did not hold, the embedding sets that wait for a generation of that source are judged
again. Where the site itself creates the row a buffered change waits for, as it can a row with a
derived identifier (N-2), the change goes on waiting, and shows as it did, until the next exchange
judges the buffer (T-4) or something it waits for arrives.

The applied watermark of a stream is recomputed in the transaction in which a change of it enters
the buffer, leaves it or changes its reason there, since the reason decides whether the change holds
it (D-4). It falls in one case only: a build older than the one that buffered a set under step 9 of
D-4 judges the set again as unknown (D-9), and the set holds the watermark from then. The set is
derived data and still held, so what read the higher watermark was told nothing false about history.

**D-6. A buffered change keeps its blobs.** Blobs named by a buffered change are live to the
collector while it is buffered, and every apply, including a retry from the buffer, re-checks that
they are present and re-fetches any that are missing under a pin.

**D-7. Apply is idempotent and ordered per origin.** Changes are applied in sequence order per
origin incarnation. Before a change is judged it is admitted or turned away, in this order:

- a change above the fence of a retired incarnation is rejected (I-2);
- a change already seen by `Id` is skipped;
- a change whose coordinates the site already holds in its log under another `Id` is a fault, the
  one I-9 exists to prevent: it is rejected;
- a change at or below the received cursor of its stream, whose log row the site no longer holds
  (it was seeded, or the row was pruned), cannot be told from a replay and is skipped.

Every rejection is reported, whichever rule turned the change away (I-2, R-5, R-9 or the faults of
this rule): a rejected change is a fault or a forgery.

**The order of judgement of an admitted change is fixed:**

1. the purge check (X-2): a change with a purged entity in its purge scope is a recorded no-op,
   and so is a stub, always;
2. the skew check (T-4);
3. an unknown entity type, operation or removal version (D-9);
4. dependencies (D-1).

After step 3 and before step 4 a received publication or embedding set is rejected where it
contradicts itself: its purge scope does not name both its source and the page or document it gives
for it (X-9), or an identifier in it is not the one that the values beside it give (G-1, N-2). What
each of the two gives of itself is listed in
[data-model.md](data-model.md#what-a-publication-and-an-embedding-set-give-of-themselves). Such a
change can be read, so it does not wait as unknown (D-9), and no later build would find that it
agrees with itself: a release that changes what a scope names or what an identifier is made of
changes the payload with it, as G-3 says of the hash. Nor does it wait for a dependency: where its
page was purged and its scope does not name the page, the purge took the source with it, and what
the change would wait for never comes. A null where a value must be is another matter: the build
cannot read it, a later one may, and it waits.

Only after step 4 is the change applied by its own rule. A received publication is rejected by that
rule where a text in it holds what R-9 refuses, a chunk in it has not the form G-3 gives, or its
chunks do not give the output hash it carries (G-3). A received publication or embedding set is
rejected after step 4, too, where the page or document it gives is not the one its source has. The
source's row is held by then, and its page or document never changes, so every site that comes to
this gives the same answer. One case remains: where the page or document the source has was purged
before this could be asked, the source's row is gone, nothing shows that the change gives another,
and it waits as one whose source has not arrived (D-10). These rejections, and that of a
contradiction, are judged before the three cases below are told apart. That of another page or
document reads the source's row, as said; the rest depend on the change alone and on nothing the
site holds. So every site that comes to judge the change for one of them gives the same answer in
every order, and a replay whose copy is at fault is reported and leaves the row it finds as it is.
Where more than one of these grounds holds of a change, the reason recorded is the first in this
order: a contradiction with itself, a chunk that has not the form of G-3, a text that R-9 refuses,
the hash, another page or document. Only what is reported depends on it. No site writes a change
that gives another page or document than its source has: a local publication or embedding set that
does is refused as invalid and stores nothing, and so is a local set of a generation of another
source. The site's clock moves with every change that has passed step 2 (T-3). A change that alters
anything at the receiver is recorded as applied, and as superseded only when it alters nothing; so
the losing creation of a relation row whose write still wins the register is applied. An update
whose HLC equals the one a field it writes already holds is recorded as replayed (R-1). The
coordinates a row records as its origin (N-3) are part of the row: a received creation that changes
them and nothing else has altered the row, and is recorded as applied, also where its HLC is the one
that the row holds. So is a received update that changes `ProjectIdOrigin` or `DeletedOrigin` and
nothing else. A creation that loses and alters nothing is recorded as R-1 has it: as replayed where
a field that it writes holds its HLC, and otherwise as superseded.

A change that writes a row with a derived identifier says whether it created the row at its
origin. Only a creation contests the row's coordinates: a later write to a row the receiver
already holds is an update, and leaves them. A change that creates a row which is already present
is one of three things, told apart by how the row is identified and by its coordinates, and they
are judged in this order:

1. **A replay.** The row is present with the same origin coordinates: skipped. Only the
   coordinates are compared. A seed taken while an earlier change in a stream was buffered holds
   rows that catch-up then replays, and a seeded site has no log to recognise them by. One replay
   is not skipped: a message's creation received in the redacted form, replayed onto a row held
   whole, redacts that row (X-7) and is recorded as applied, because a redaction is taken and
   never undone.
2. **An independent creation of a row with a derived identifier** (N-2). Two sites, or two
   incarnations of one site, made the same row, so the coordinates differ and neither change is a
   replay. This is not an error and is never rejected: the row's own rule decides. For a
   generation that is G-1 and G-3, for a vector G-4, and otherwise N-2. Both sites end with the
   content and the coordinates of the winner (N-3). Where the content was identical, only the
   coordinates and, for a generation, the recorded publisher can change, and they change only when
   the later creation is the winner.
3. **A fault.** A row with a random identifier (N-1), which only one site can have created, is
   named with other coordinates. The change is rejected and reported.

A second write to an existing row of user history is not a creation: R-5 rejects it.

**D-8. Apply runs the rules, not the permissions.** Replicated changes go through the domain
handlers in replication mode: structure, registers and projections are enforced, the actor's
permissions are not re-evaluated, because the membership that authorised the change may arrive
later.

**D-9. Unknown is buffered, never dropped.** A change with an unknown `EntityType` or `Operation` is
buffered without stalling the received cursor and applied once the site is upgraded. So is a change
of a known type whose payload the receiver's build cannot read, or whose payload carries a member
that build does not know: it is a change the build does not know how to apply, and applying it in
part would leave the two sites different on what was skipped. A release may therefore add a member
to a payload without a new operation; older builds wait. A null where a value must be, as an entry
of a list too, is a payload that the build cannot read. A publication or an embedding set that can
be read and contradicts itself is not such a change: it is rejected (D-7). A payload with a text
that R-9 refuses is not such a change: it is read with the characters replaced (R-9). A `Purge`
carries the **removal version** its origin implements for the entity type, and a receiver that
implements a lower one treats it as an unknown operation: it is buffered whole and never applied in
part. Writes the receiver accepts to that entity meanwhile are removed when the purge is applied.
The purge check (X-2) and the skew check (T-4) come before this one and the dependency check after
it (D-7), and the origin's stubs for the entity are no-ops as usual, so the entity's other changes
may fall silent before the purge can be applied; what the receiver holds of the entity stays until
then. A newer receiver applies a purge of a lower removal version by its own procedure.

A change that waits as unknown keeps the form it arrived in. A build that cannot read a message
cannot redact it or blank its quoted text (X-5, X-7), so while it waits the message holds the
content and the quoted text it came with, in the site's log and as served to a peer, though in no
row and in no seed; a purge of an entity in its purge scope still makes it a stub, since the scope
is carried on the change (X-9). It is given its form when a build that reads it judges it again: the
stored form of a buffered change is derived from the purge set, and from R-9, each time the change
is judged again, whichever route releases it, and a receiver that reads the change stores it in the
form its own purge set gives.

What a site does to a change that waits follows the build it runs now, not the build it ran when
the change arrived or was last judged. Where a site runs an older build than it did, a change that
waits for a dependency and that the build cannot now read is as one that waits as unknown: a purge
issued or applied meanwhile neither redacts it nor blanks its quoted text, and a dependency that
arrives meanwhile leaves it waiting, as unknown from then. A change of build judges nothing by
itself: what such a change is recorded as waiting for, and what is reported of it, stay as they
were until it is next judged, under the build the site runs then. It is given its form, and
applied, when a build that reads it judges it again.

A change that has been judged is not judged again. A purge gives it the form of X-5 and X-7 under
whatever build the site runs then, whether or not that build knows the change's type, so long as the
build can read the payload as that of a message. Where it cannot, because the site was put on an
older build than the one that judged the change, the payload stays in the log as it is, and is
served from it, until K-1 prunes the row or the conversation is purged (X-8). No later build makes
up for it. That is a limit of these rules.

**D-10. A dependency that never arrives is lost history.** A change buffered **for a missing
dependency** longer than a bound (default 24 hours) is reported with the missing identifiers. One
report is made for each origin of the waiting changes: it names that origin and holds the changes
and every identifier they wait for. The bound is measured in the site's running time (K-2) since the
change was buffered, so a clock that jumps does not turn every buffered change into lost history.
With purged entities settled by X-2 and D-2, what is left is lost history, or a faulty change such
as the one that D-7 names. The outcome of lost history is to reseed the lagging site. For the change
that D-7 names, an expunge of the source it names, at a site that can still name that source's purge
(X-6), ends its wait and removes what it carries (X-7, X-5). A restore that a change waiting so
keeps short of its mark does not open: it is reported as any other site is, and is seeded. One that
is left with no peer (K-4) opens over whatever waits. It reports the changes that wait for a missing
dependency when it opens, without waiting for the bound, but for those reported with a purge, as
said below. They stay in the buffer, and are applied if the peer is registered again and what they
wait for arrives. A seed is the exception where its exporter waits as it does: a seed that has
received every stream to its mark, and that only such changes keep short of one, opens where the
exporter's current incarnation holds each of them waiting too (I-7). A reseed is then no remedy at
either site. The seed reports those changes when it opens, without waiting for the bound, and the
exporter reports them at the bound as it does any other. Both keep them in the buffer, and each
applies them if what they wait for arrives; until then what is lost is carried over by hand (I-10).
A change buffered as unknown (D-9) or for clock skew (T-4) is reported as that, with its own remedy,
and never as lost history; and the time it spent so buffered does not count towards the bound if it
then waits on for a missing dependency: the bound runs from when it began to wait for that. That is
the only time taken again: a change that passes from waiting for skew to waiting as unknown, or
back, has no bound to restart and keeps the time of its receipt. An embedding set buffered under
step 9 of D-4 (`AwaitingGeneration`) is never reported as lost history either: it ends under D-4's
own re-judging. A change waiting for an entity named by a purge that waits in the buffer, as unknown
or deferred for skew, is reported with that purge, after the same bound, and not as lost history:
the purge settles it once it applies (D-2). Beside a purge buffered as unknown that report is one of
its own, with the shape of lost history's, one for each origin, with the purge beside the waiting
changes. Beside a purge deferred for skew it is that purge's own report of skew (T-4), which the
waiting change joins at the bound, and no other report is made. Where purges of both kinds name what
it waits for, the report beside the unknown ones is the one made; where more than one purge deferred
for skew names it, it joins the report of one, the first in the order in which the buffer is taken
(D-5). Its buffer reason stays the missing dependency; that it waits on such a purge is worked out
when it is reported, not stored.

The same bound covers a stub. A change received as a stub (X-2) is reported, with the entities of
its purge scope, once the bound has passed and no entity of that scope is in the purge set. The site
was sent a no-op in place of content and no purge accounts for it, which happens when the site that
purged the entity served the stubs and was lost before it served the purge. While a purge naming an
entity of the scope waits in this site's buffer, as unknown or for skew, the stub is reported with
that purge and not as unaccounted for. It joins the purge's report only once the bound has passed,
as it would start a report of its own; until then nothing is owed about it. Where more than one
such purge waits, the stub is reported with one of them and with no other: the first in the order
in which the buffer is taken (D-5), by site, then incarnation, then sequence, whether that purge
waits as unknown or for skew. Nothing is reported twice: any one of those purges accounts for the
stub once it applies. And a stub that a purge in the purge set accounts for is owed no report, so
it joins none, though a purge that waits names another entity of its scope. The remedy is an
administrator's: expunge the entity here too, or reseed.

The same bound covers a redaction taken from a received change (X-7). A message held in the redacted
form is reported, with its prompt sources, once the bound has passed since it was stored (at a
seeded site, since the import, K-2) and none of those sources, nor the page or document one belongs
to, has a purge row with the expunged flag. The site was sent a redacted message and no expunge
accounts for it, which happens when the site that expunged the source served the message and was
lost before it served the purge. While a purge naming one of those entities waits in this site's
buffer, the message is reported with that purge, and where more than one waits, with the first of
them, as a stub is. The bound runs from when the message was applied (K-2): one that waits in the
buffer, for skew or as unknown, is not held and is reported as what it waits for. The redaction
stands, since it is never undone; the remedy is an administrator's: expunge the source here too, or
accept the message as it is, which leaves a second write to it that came whole as it came (X-7).

## Purge

**X-1. Purged is final.** `Purge(entity)` is a replicated change that adds the entity to the
grow-only `PurgedEntity` set, which is never pruned and travels in seeds. Whether an entity is
purged is decided by membership alone: no HLC is compared, and once an entity is in the set it is
purged at every site that has the row, for good.

The set is keyed by entity, and the other fields of a row merge the same way in every arrival order.
`PurgedHlc` is the lowest among the purges of the entity that the site has seen, with that purge's
reason and actor. `Expunged` is true once any of them was an expunge (X-7) and then stays true, with
the reason and actor of the lowest-HLC expunge. Two sites that purge the same entity, for the same
reason or for different ones, therefore end with the same row. The row's origin coordinates and, for
a revision or version, its stub fields are those of the lowest-HLC purge; the stub fields of two
purges of one revision are equal, being taken from the revision. No origin writes two purges of one
entity with one HLC. Where a forged copy gives the site two, the one with the lowest coordinates
counts as the lowest. One case is left out. Where a lower purge that is no expunge holds the row,
the row keeps the HLC of its lowest expunge and not its coordinates: of two expunges with one HLC
the reason and the actor then stay as they came first, and nothing is promised for them. A `Purge`
is never a no-op (X-2): each one is merged.

**X-2. What happens to later changes.** A change is a recorded no-op when any entity in its
**purge scope** (X-9) is in the purge set, `Restore` included. The purge check is the first
judgement at apply (D-7), before the skew check (T-4), the check for an unknown type or removal
version (D-9) and the dependency check (D-1): such a change is a no-op whatever else it names, is
never buffered, for skew or for something that was removed with its entity, and does not move the
site's clock (T-3).

It is stored as a **stub**, so that content purged before it arrived is not kept in the log. A stub
is marked as one. It keeps the change's identifier, coordinates, HLC, creation time, entity type,
entity, purge scope and operation, and the time and running-time reading at which the site holding
it stored it. It keeps no actor and no dependencies, and names no blob, so it keeps none live
(K-5). For a revision or version its payload is exactly the graph fields of X-6; any other stub has
no payload. **A stub is a recorded no-op at every site that receives it**, whether or not the
purge has reached that site yet; where the purge is known already it is still judged as a stub,
not as a change to a purged entity. This is safe because a stub exists only when an entity in its
scope is in the purge set somewhere, the set is never pruned, and the purge that put it there is
never itself a stub, so the purge follows.

**A `Purge` is never a no-op and never becomes a stub.** Its change keeps its payload, which holds
at least the purge's reason, for as long as the row is in the log, whatever X-5 and X-8 do to the
entity's other changes. A purge of an entity that is already purged is merged under X-1 and has its
effects under X-7.

**Every write is atomic with a purge.** For a write that is not itself a purge, local or
replicated, the purge check and the write are atomic with respect to the application of a purge of
any entity in its scope or among its **purge references**: no such purge commits between the
check and the write's commit. A replicated write with a purged entity in its scope is the no-op
above. A local one is **refused**, and nothing it wrote in that transaction is kept. The refusal
names the purged entity; where more than one entity of the write's scope or purge references is
purged, it names one of them, and which one is not specified. A refusal is an outcome, not a
failure, and a background job that is refused has finished.

A purge reference is an entity outside a write's scope whose purge changes what the write stores.
There are two kinds. The first is the page or document of each prompt source and each citation of a
message: a change of a message that is written, received or judged after such a purge, whatever
becomes of it, is stored as X-5 and X-7 require, with the citation's quoted text blank and, after an
expunge, in the redacted form, and so is the row it creates, where it creates one. The second is the
project a page or document is created in or moved into: after that project's purge a local creation
or move is refused, and a replicated one leaves the content orphaned as below. Every other write to
orphaned content commits, an edit of an orphaned page for one, since a page's project is not in its
scope (X-9).

A dependency on a purged entity is satisfied (D-2). A reference to a purged entity is ineffective
by projection: a page whose requested parent is purged goes to the root (P-2), and content whose
project is purged is **orphaned**, visible only to System Administrators until one moves it to a
project or expunges it, and never purged by retention. The only thing a purge creates is the stub
row of X-6.

**X-3. When retention purges.** Retention purges whole pages, documents and projects, and nothing
else: a deleted attachment goes with its page, or by expunge (X-6). The retention job at either
site issues a purge for such an entity when all of these hold:

- it is deleted by projection and not delete-conflicted (P-5), and for a project it has no unseen
  content (P-6);
- every peer's applied watermark has passed its latest delete record (K-4);
- the minimum age (default 90 days, measured on both clocks of K-2) has passed since that record;
- **every registered peer is current**: replication with it is enabled, a pull from it has completed
  within the freshness window (default five minutes), this site's applied watermarks cover the head
  sequences the peer reported in that pull, and nothing from that peer is buffered (an embedding set
  waiting under step 9 of D-4 apart);
- every registered peer reported, in the last completed pull from it, the rule version this site
  runs (P-9).

Where several delete records of the entity share the highest HLC, which no origin writes (T-3), each
of them is its latest: every peer's applied watermark has to have passed each, and the minimum age
has to have passed since each, by that record's own times (K-2). No applied watermark passes a
delete record whose coordinates are no part of their stream as this site holds it (D-5): it is
served to nobody, and nothing that a peer acknowledges of the stream, or has written in it where the
stream is its own (K-1), shows that the peer has seen that record. While such a record is the
entity's latest, or one of them, the condition does not hold at a site with a registered peer, and
retention there purges the entity only where it purges the project that holds it (X-4). The purge
can still come from a site that does not hold the record, and an expunge waits for none of this
(X-7). All this is asked for a purge alone: what is pruned from the log stays as K-1 has it.

The acknowledgement shows that the peer saw the delete. It does not show that the peer has left the
entity deleted: during a partition the peer may have restored it and worked on it for months, and a
purge issued here would destroy that work for good (X-1). The freshness condition is what closes
this. A site that cannot reach a registered peer, or that was restored and opened isolated,
therefore purges nothing by retention until it is current again. A restore made at the peer inside
the freshness window can still lose to the purge, as one made a moment after the purge would.

The freshness window is measured on both clocks of K-2, the wall clock and the running-time counter,
and a pull stamped later than the deciding site's wall clock is not fresh: one clock alone must not
make a stale pull look fresh. A pull has completed when the peer has answered it and this site has
applied up to the heads the peer reported in it: an answer alone, or a pull stopped part-way, makes
no peer current. What a site records of a peer is the last exchange the peer's current incarnation
answered, with the heads it reported then, and whether that pull has completed is judged when a
decision reads it: a later answer whose heads are not yet applied makes the peer not current, though
an earlier pull completed inside the window. A pull counts only if the incarnation now current at
this site completed it, which the site records with the pull: a restored site counts no pull its
loaded rows record, and a seeded site has none, so each purges nothing by retention until an
exchange of its own has completed, however it opened. A pull counts, too, only if the peer's current
incarnation answered it, as this site knows once it has merged the answer: an answer from any other
instance of the peer, one that was not replaced at a restore or one that has fenced itself, still
delivers its changes and records nothing of the peer, neither a completed pull nor heads nor a rule
version, and the same holds for the rule version in a pull request that is not refused (K-1); what a
refused one records P-9 says. That is so at a site that holds the row of the peer's site. What a
site without it has kept is settled when the row comes (K-1): the rule versions stand, and where the
acknowledgement kept is an older instance's, the last pull counts no more, whoever answered it. A
pull counts, too, only if it was answered under the rule version that the site runs now: from a
start on a build of another one than its stored projections were computed under, later or earlier,
the last pull counts no more. In both cases when it was and what it reported stay, since T-7, K-4
and G-7 read them, but for a pull that the row shows an older instance to have answered, which goes
whole (K-1). And a completed pull counts only while the incarnation of the peer that answered it is
the peer's current one as this site knows it: once this site learns that incarnation is retired, the
peer is not current until its current incarnation has answered a pull. A site opened isolated or in
maintenance takes part in no exchange and treats no peer as current, nor does one that has gone back
(I-10). The rule version is the peer's latest report: the one in the pull this site last completed
from it, or the one in the peer's own pull request if that came later. While a site has one peer,
everything in its buffer came through that peer, and any buffered change but the set named above
stops the purge. Each retention purge is written with an administrative audit event that names the
entity purged, in the purge's transaction. A run of the retention job issues its purges in a fixed
order: deleted pages, then deleted documents, then deleted projects, each kind in ascending order of
identifier, and a project as X-4 says, its pages and documents before itself. The job looks again
after each purge, so the order is over what is due then.

**X-4. A purge names what it removes.** A purge lists entities explicitly: for a project, one purge
per page and document it holds, then the project, each applied in its own transaction. Pages are
purged before documents, each kind in ascending order of identifier. When the project's purge is an
expunge, so is each of those (X-7). The site that issues them writes the project's own purge only
when the project holds nothing more there, looking again under the atomicity of X-2 until that is
so, so that nothing created in or moved into the project at that site meanwhile is left behind. A
page that the other site moved out of the project meanwhile was named, and is purged at both. An
item that reaches a purged project afterwards was not named and is orphaned at both sites (X-2). An
expunge of a project already purged purges the content orphaned in it at the issuing site, as it
purges the content a project holds. An expunge reports its purges in the order of their changes. A
received batch that holds a purge is applied as the changes before it, then the purge alone, then
the rest, each in its own transaction, so a failure part-way rolls back only to the last purge's
boundary and what was applied before it stays. The buffer is judged in the same way wherever a
judging of it releases a purge: at a handshake and before a batch of a stream (T-4), and by the
override (T-6). What was released before the purge is committed first, with what waited for it
(D-5); then the purge alone, with what waited only for the entity it puts in the purge set (D-2);
and the judging then goes on with the next change in the order. An embedding set that waits for a
generation counts as released where its turn comes, though it may go on waiting, or though the build
can no longer read it and it waits as unknown from then on (D-9): a part in which one has had its
turn ends before a released purge, and one whose turn comes after a released purge is of the next
part, since it is judged at the end of its own (D-5). A purge that goes on waiting bounds nothing.
What a judging before a batch releases is never in the transaction of a purge that the batch brings.
Each part asks again, as a part of a batch does, that the instance has not gone back (I-10) and that
the pruned-history check has not stopped it (I-9). Where the handshake itself stops a restore at
pruned history (I-7), its transaction is finished as any is, the first part of the judging included,
and the parts after it do not run: what they would have judged stays in the buffer. The exchange
answers as that transaction did, whether or not a part was left out.

**X-5. What a purge removes.** The entity's rows, its revisions or versions with any stub rows among
them (X-6), attachments and label assignments, the memberships, model policy and policy entries of a
project, derivation generations, chunks, embeddings, rendered views, and the site-local rows kept
about any of these (generation stores, ingestion state). A citation of it keeps its row and loses
its quoted text, **whenever the citation arrives**: a site blanks a citation's quoted text exactly
when its source, or the page or document the source belongs to, is in the purge set there, and one
that came whole is whole until then; and the payload of a change that carries such a citation loses
that quoted text too. That holds of every change of a message in the site's log or its buffer,
whatever its operation and whatever the site did with it, a second write that was rejected (R-5)
included. Only a change that waits and that the site's build cannot read is passed over, until a
build that reads it judges it (D-9, which also states a limit for a change already judged). A quoted
text that arrives blank already, from a site that holds the purge, is stored as it came. Nothing
marks it, so it counts as blanked by a purge only once the site holds that purge itself. The
payloads of the entity's remaining change-log rows, the purge's own excepted (X-2), are replaced by
stubs, so sequences stay gap-free (T-1) and no peer or seed is sent the content again. One change
escapes the stub: a received publication or embedding set whose scope does not name its source, or
the page or document the source belongs to, is rejected (D-7), but for the one case that D-7 names,
and a purge of what the scope leaves out does not find it, whichever of the two came first, so its
payload stays in the log, and is served from it, until K-1 prunes the row; in that one case it stays
for as long as the change waits. A change in the buffer that has the entity in its purge scope
becomes a stub and leaves the buffer, so nothing waits for what the purge removed and the applied
watermark is not held back (D-5); it is recorded as a no-op for a purged entity, since it arrived
whole. Its blobs become unreferenced and pass through the collector (K-5).

**X-6. A single revision, version or attachment may be purged.** Only an expunge does this:
retention purges whole pages, documents and projects (X-3), so a purge record of a revision, a
version or an attachment is never a retention purge. A purged revision or version leaves a **stub**:
its identifier, its owning entity, its parent and merged-from edges, its HLC and its origin
coordinates. The `Purge` change **carries those fields itself**. Applying it reduces the revision to
the stub if the revision is there and creates the stub if it is not, so a site that receives the
purge before the revision (a restored site replaying streams in another order) ends with the same
graph as one that received them the other way round; the revision's own `AddRevision`, arriving
later, is the no-op of X-2. The revision's text and summary, a version's comment, the author, the
file name, the blob reference with the file's size and media type, and the derived data are removed
as in X-5, and the stub that replaces its `AddRevision` payload keeps the same fields as the stub
row. The stub keeps the graph connected, so P-4 treats the revision as transparent and P-5 still
finds its ancestors. A stub row exists only while its page or document is not purged: the purge of a
revision whose page is already purged adds the revision to the purge set (X-1) and creates no stub
row, and is recorded as applied, since the revision was not yet in the set; the page's purge removes
stub rows with the rest (X-5), so a page purge and the purge of one of its revisions leave the same
rows in either order. The purge of a revision, version or attachment whose row has gone with its
page or document, and whose changes have since been pruned (K-1), is built from what the site
recorded when it removed the row: the entity it belonged to and, for a revision or version, the stub
fields, which are the revision's own and so equal at every site that kept them. A site that holds
neither the row, nor its purge row, nor a change that wrote it, nor a record of its removal, refuses
the expunge as of something it never held; the other site's purge reaches it. The purge row of an
attachment does not name its page, as a revision's names what it belonged to, so a site that holds
of an attachment only its purge row, as one seeded after the purge, refuses another expunge of it in
the same way. An attachment has a purge row of its own only by an expunge (X-3), so the flag of X-7
is already set there and nothing is lost. A stub row is a replicated row, and travels in a seed as
the purge set does.

**X-7. Expunge is a purge issued at once.** A System Administrator, which is any principal holding
that role and not only the bootstrap administrator, may purge a live or deleted page, document,
revision, version, attachment or project without waiting for X-3, and a conversation under X-8. It
is named by entity id, never by key, carries a reason and is audited. A reason that is empty or
blank is none: the expunge, or the request of X-8, is refused as invalid and keeps nothing. So is
an expunge that names no entity: it has nothing to purge, and its audit event would record an
expunge that was none.

A revision, version or attachment whose page or document is already purged may still be expunged:
its purge adds it to the purge set and removes nothing (X-6), and carries the stub fields that the
stub of its own change kept. An entity already in the purge set may be expunged again, where the
site can still name what its purge carries (X-6), and the purge merges (X-1).

An expunge of several entities, or of a project, is a series of transactions (X-4): it is checked as
a whole before anything is written, so that an expunge naming something it cannot purge is refused
with nothing kept, and then each purge commits on its own and is final. Its purges are issued in
three classes: first every named entity that is not a page, a document or a project (a single
revision, version or attachment, a conversation), then the pages and documents, then the projects,
each class in the order named; an entity named twice is purged once. So every named entity has a
purge of its own, and a page named with its project is purged as named and not again as the
project's content. Its audit event is written after its purges and names them. It targets the entity
the administrator named, where the expunge named one; an expunge that named several has no single
target, and its details list them with the purges. An expunge that stops after some of its purges
have committed, because the site began to refuse writes meanwhile, keeps those purges; it reports
them with the refusal that stopped it, and still writes its audit event, naming the purges it
issued, where the site accepts that write. Where it does not, the purge rows themselves record who
expunged and why (X-1), and the expunge issued again purges the rest and is audited.

An expunge sets `Expunged` on the entity's purge row (X-1). The following hold at every site
**whenever that flag is set, whichever purge of the entity arrived first**:

- every message with a prompt source that is the entity, or belongs to it, is **redacted**, whether
  the message was there when the flag was set or arrives afterwards. The payload of its creation is
  replaced by the redacted form, with the content and the quoted text of its citations removed and
  everything else kept, so that a site sent the change stores the redacted message. So is the
  payload of every other change of a message in the site's log or its buffer that itself names such
  a prompt source, whatever its operation and whatever the site did with it: a second write that was
  rejected (R-5) stays in the log and is served from it (D-5), and keeps its disposition when its
  payload is replaced. Only a change that waits and that the site's build cannot read is passed
  over, until a build that reads it judges it (D-9, which also states a limit for a change already
  judged). Each is judged by the prompt sources it names itself. One that carries the text and names
  none of them is not found by an expunge of the source, as text pasted into another page is not:
  its payload stays in the log, and is served from it, until K-1 prunes the row or the conversation
  is purged (X-8). Until the expunge itself is applied at a site, a second write that came whole
  stays whole there, though the message's creation came redacted. A redaction is a state each site
  derives from the message and the purge set, or takes from the message's creation where it received
  that already in redacted form, as a restored site does when the message reaches it before the
  purge; it is not a change of its own. A second write, or a second creation at other coordinates
  (D-7), that is received in the redacted form is rejected as any other and redacts nothing;
- any seed-export pin on the entity's blobs is released;
- those blobs, where nothing else references them, are condemned for sweeping without the grace
  period, whether or not a pin holds them, and are swept once none does and no backup stands
  between taking its snapshot and publishing its pins (K-5).

So that a message or a citation can be judged after its source's rows are gone, each prompt source
and each citation records the page or document the source belongs to.

**X-8. A conversation is removed by purge alone.** A conversation has no tombstone: it is never
deleted by projection, and retention (X-3) never purges one. Its owner's delete, and a System
Administrator's expunge of it, are each a `Purge` of the conversation, final under X-1 as soon as
it is issued. It waits for no acknowledgement and no age and reads no projection, so it stays
available while rule versions differ (P-9).

Besides the conversation row it removes every message of the conversation and every citation of
those messages. As under X-5, the change-log rows of the conversation and its messages, the
purge's own excepted, become stubs, and so does a change buffered for it. No stub *row* is kept,
because nothing depends on a message's place in a graph. A citation is written in the change that
writes its message.

A message that arrives for a purged conversation is the no-op of X-2, so a message sent at one site
while the other deletes the conversation is removed at both, whichever arrives first. A local
write is refused under X-2, and applying the purge cancels any generation in flight for the
conversation, so an answer that finishes afterwards stores nothing.

A request for every conversation of a principal purges, one by one, those the site holds (X-4),
and looks again after each until it finds none, so that one created at the issuing site while the
purges ran is purged with the rest. One that arrives afterwards was not named, and stays. A request
whose period ends before it begins is refused as invalid and keeps nothing. An administrator's
request is an administrative audit event with an HLC, written **after** its purges, so that a
conversation the request still did not find is flagged and not missed. A conversation of that principal that is
not purged, whose `CreatedHlc` is below the request's HLC and that falls within the request's
limits (its kind, and a period, within which a conversation falls when one of its messages was
written in it, the bounds included; one with no message falls within no period, and only a request
without a period purges or flags it), is flagged at every site until a further request purges it or
a dismissal clears the flag. A dismissal is an audit event naming the conversation and the request,
and clears the flag of that conversation for that request only. A request that finds nothing to
purge is still written, because what arrives later is flagged from it. A conversation created
shortly before the request at a site whose clock runs ahead, by less than the skew bound, can carry
a `CreatedHlc` above the request's and so be neither purged nor flagged; where certainty matters
the request is repeated.

A flag is not stored: it is computed where it is read, from the rows and audit events the site
holds, so sites that hold the same rows raise the same flags. While a message of the conversation
waits in a site's buffer, the sites may differ on whether the conversation falls within a period.
A dismissal is checked only where it is written, against the flags that site raises, so it may be
refused at one site and accepted at the other meanwhile; a received dismissal always applies.

**X-9. Every change has a purge scope.** The scope is the set of purgeable entities a change
belongs to, carried on the change itself so that it can be judged when their rows are gone.

| The change concerns | Its purge scope |
|---------------------|-----------------|
| A project: creation, rename, delete, restore | the project |
| A membership, a model policy or a policy entry of a project | the project |
| A page or document: creation, metadata, placement, move, delete, restore | the page or document |
| A revision or version | the revision or version, and its page or document |
| An attachment | the attachment, and its page |
| A derivation generation with its chunks, or an embedding set | the source revision, version or attachment, and that source's page or document |
| A label assignment | the page or document it labels |
| A conversation, or a message with its citations | the conversation |
| A purge | empty: a purge is never a no-op (X-2) |
| An audit event, principal, credential, group membership, role assignment, label, model profile, profile access restriction or entry, chunking configuration, embedding space, site row or global setting | empty |

A creation never carries content that has a purge scope of its own. Creating a page writes two
changes in one transaction, the page and its first revision; likewise a document and its first
version. Otherwise expunging that revision would leave its text in the creation's payload. A
conversation is created empty, and each message is a change of its own.

A page's or document's project is **not** in its scope. A page can move between projects, and
content of a purged project is orphaned, not removed (X-2). An audit event has an empty scope
even when it concerns a purged entity, so the audit log is the same at both sites, and a local
audit event that names a purged entity commits; this is why an audit event's details hold
identifiers and never a title, a file name or content.

## Derived data

**G-1. A generation is identified by everything that determines its output.** Its derived
identifier (N-2) is the hash of `(SourceKind, SourceId, ExtractorVersion, ChunkerVersion,
ConfigId)`; a chunk's is the hash of its generation and ordinal. A generation is immutable once
published. The generation row is written in the same transaction that makes its complete chunk set
visible.

**G-2. Chunking settings are content-addressed.** A `ChunkingConfiguration` is immutable and its
derived identifier (N-2) is the hash of its settings. Which one is active is the replicated
register `GlobalSetting(ActiveChunkingConfigurationId)` (R-1).

**G-3. One text per generation, chosen by origin.** If two sites, or two incarnations of one site,
publish the same generation with different output hashes, the publication from the origin site of
the source wins (ties by lowest site id, and between two publications of one site by the lowest HLC,
N-2). The loser's chunks are replaced, embeddings derived from them are discarded, and an alert
names the source. The alert stands while that generation is the lexically active one of its source,
and is read from what the site holds and not from the log, so pruning the changes does not end it; a
newer generation, which is the remedy (G-8), ends it. A publication that is applied stores the
chunks it carries, whatever the generation's rank and whatever the state of its source, and one that
is superseded stores none (D-7); only collection removes them (G-6), so a site that has applied a
publication holds its chunks at step 6 of D-4. With equal output hashes the same publication wins:
the recorded publisher and coordinates follow it, and change only when the later publication is the
winner (D-7, N-3). The winner's chunks then take the place of those the site holds, with their token
counts and coordinates, and the vectors on them stay, since the text is the same. The output hash
covers everything a chunk holds that the generation's identifier does not already fix: its text, its
heading trail and its location, chunk by chunk in ordinal order, in the byte encoding that the data
model gives. A chunk's token count follows from its text and the configuration (G-1, G-2) and is not
covered, so the hash does not vouch for it: a site stores the count that came with the chunks it
stores, whether from a publication or from a peer that served them (G-8). A chunk has a form,
whatever its location scheme: the scheme's version and the token count are 0 or more, and at each
end of the location the page, where there is one, is 1 or more and the offset is 0 or more. A later
scheme gives no meaning to a page of 0 or to a negative number, so that a build which does not know
the scheme can still judge the form; one that needs more says it in a new member, for which an older
build waits (D-9). A local publication in which a chunk has not this form, or in which a chunk's
text, a heading or a block identifier holds what R-9 refuses, is refused as invalid and stores
nothing. The refusal is an answer that no further attempt changes, so the job that published is
failed at once and not tried again. A received publication whose chunks do not give the hash it
carries, or in which a chunk has not that form, is rejected and reported (D-7), and none of its rows
is stored: no generation and no chunk. The change itself is kept in the log, as any change is that
its own rule rejects. This site then has of the source what it had before: an older generation goes
on answering, and a source that has none is not found by search here. The site may publish that
generation itself, as any site may that holds no row of it, and where it had done so already its row
stands. The two sites' rows of the generation may then differ for as long as the source is kept, and
the claim of N-3 is not made of a generation that a site has rejected, nor that of G-6 of its source
while that generation is the lexically active one at either site. The alert of the rejection stands
and names the generation, and the remedy is that of G-8: the fault is mended at the origin and the
tool-chain version raised, and selection agrees again once the newer generation has arrived. Where
the site's own row holds another hash, the origin's embedding sets for that generation wait there
under step 9 of D-4 until the newer one is embedded, and hold that site's pruning of the stream
meanwhile (K-1). A release that changes what the hash covers therefore changes the payload with it,
by a new member or a new operation, so that an older build waits for its upgrade (D-9) and rejects
nothing.

**G-4. One vector per chunk and space, chosen by origin.** If two sites embed the same chunk in the
same space from the winning text, the row from the origin site of the source wins, ties by lowest
site id, and between two sets of one site the one with the lowest HLC (N-2), whichever arrived
first. The rule decides between sets that meet at one site and is no claim across sites: a site's
vectors are what it indexed (R-7), and a site that discarded the origin's set under D-4 and then
embedded for itself (G-7) keeps its own vectors, since a discarded set is not sent again. What
converges is which generation is selected (P-8), not the vector rows.

**G-5. Embeddable is a predicate, never an event.** A source is *embeddable* in a space when it is
current (P-4) and live (P-5, P-6, P-7), its lexically active generation (P-8) has at least one
chunk, and its project's model policy allows an **eligible** profile whose embedding space it is:
one that is not retired and, for a restricted project, has a verified identity. An attachment has no
revision graph: it is its own current source while it is not deleted, by its own registers or with
its page (P-7); in a deleted project it stays current and is not live. A generation has at least one
chunk exactly when its output hash is not the hash of the empty output, which is a constant; every
site holds the generation row (G-6), so every site can decide it. Profiles are replicated rows, so
the predicate is defined at every site whatever that site serves. It is applied in four places: when
an embedding set is applied (D-4); at query time, where vector search returns only embeddable
sources; periodically by the embedding reconciler, which embeds embeddable sources that lack vectors
and removes the vectors of sources that are no longer embeddable; and at cut-over, which waits only
for embeddable sources.

The predicate says whether a site may **hold** vectors of a source in a space, whoever computed
them. Whether a site may **compute** them is narrower and is decided where the text would be sent:
a site sends a source's text only to the exact profile it runs for the space, and only if that
profile is itself eligible and the project's policy allows it. Another eligible profile of the
space, which makes the source embeddable there, lets the site hold vectors and not compute them: a
site whose own profile for the space is retired computes nothing in it. Where it may not compute,
the site embeds nothing for the source, publishes no vectors of its own for it (a publication is
refused as invalid), waits for another site's vectors, and finds the source lexically meanwhile. An
external profile never shares a space with a built-in one: its space is derived from its endpoint
identity, because its file cannot be verified, so text allowed to a verified profile is never sent
to an unverified one on the strength of a shared space.

Orphaned content (X-2) is embeddable in no space. It has no project, and so no policy that could
allow a profile, whatever the policy of the project it was last in: a received set for it is
discarded at step 4 of D-4, the reconciler removes the vectors it had and embeds nothing, and it is
found lexically only, by those who may see it, until it is moved into a project. Its generations are
published and applied as any other source's.

**G-6. Derived rows are a cache of a deterministic function.** Chunks, full-text entries and
embeddings can be recomputed from a source, a tool chain and a configuration (G-1), so each site
keeps them by a site-local predicate. For every current and live source a site keeps its lexically
active generation (P-8) with its chunks and full-text entries, and, in each space it serves, the
vectors of the **semantically** active generation, which during a tool-chain upgrade is still the
older generation of that source until the newer one is embedded there. The full-text entries of a
generation go when it stops being lexically active, or when its source stops being current and live:
the full-text index is what search reads, and a deleted page is not found by search, though its text
stays stored until it is purged. Lexical activity is over a current source, live or not: a delete
ends the source's full-text entries and its vectors, not its chunks. Those the site keeps while it
holds the source; they travel in a seed, and they are what a restore of the page indexes again. Its
vectors in a space go when it stops being semantically active there, or when its source stops being
embeddable (G-5). A generation is semantically active in a space only while its source is embeddable
there, whether or not the reconciler has yet removed its vectors: selection is what a search reads,
and it never finds a source that is superseded or deleted. The chunks of a generation that is
neither are kept while a `Citation` held at this site references the generation, or until the
minimum age (K-2) has passed since it last was either. Collection takes with a generation's chunks
the vectors still on them, each recorded as the reconciler's removals are (K-3): a vector without
its chunk selects nothing. A generation whose output is empty is never collected: it has no chunk
to remove, and a site that holds its empty chunk set goes on holding it, so nothing has to be got
back for it under G-8. A seeded site holds the empty chunk set of every generation its seed gives
it whose output is empty, whether or not that generation is lexically active: a seed has no chunk
to carry for one. The `DerivationGeneration` row itself (identity, output hash, publisher) is kept
until its source is purged, so G-3 and D-4 never lose their inputs. The convergence claim is
therefore over **selection**: for a source both sites hold as current, both select the same
lexically active generation with the same output hash. It is not claimed that both sites retain the
same chunks of superseded revisions. A source that becomes current again (X-6) without chunks gets
them back by G-8.

A space that is neither active nor warming at a site is not served there. The site keeps no vectors
in it: the reconciler removes any it holds, recording each removal as it records those of a
generation that stopped being semantically active (K-3), and such a space makes no generation
semantically active, so the vectors of a space that was cut over from do not keep their chunks for
ever. A site that has never been given a role for any space, as a seeded site before it is told what
it serves (R-7), removes nothing on this ground: the vectors its seed carried wait for the role, and
go from every other space once it is given one. Until then they are kept and not selected: no
generation is semantically active at a site that serves no space, and a semantic search there finds
nothing. The chunks they sit on are kept with them: for keeping, every space counts at such a
site, and the generation of a current source that would be semantically active in a space, were
the site serving it, keeps its chunks as an active one does, past the minimum age and whether or
not it is still lexically active. Otherwise the role, once given, would find vectors on nothing. A site that retires its only space has been told, and keeps no vectors. A site may keep
more than this rule asks: what is kept beyond is never selected, and the claim is over selection.

**G-7. No site waits for another's vectors for ever.** `Site.ServedEmbeddingSpaces` is a hint
written by each site about itself (R-7). Whether a site waits for vectors from an origin or embeds
locally is re-decided periodically by the reconciler, never once at arrival. A site waits only while
the origin's own row says it serves the space, the origin has been reached within the timeout, and
the grace period has not run: an origin that does not serve the space has no backlog to wait for,
and the site embeds locally at once. An origin the site has deregistered, or has never reached, has
not been reached within the timeout, however lately it answered before: no exchange is bringing its
vectors, and the site embeds locally at once. In particular, an embeddable source that still has no
vectors at a site once its origin's backlog has passed it is embedded locally after a grace period,
so a set discarded under D-4 while its source was briefly not embeddable is always replaced. The
grace period, and the time after which an origin that cannot be reached is no longer waited for, are
measured on the site's running-time counter (K-2), from when the site first held the source's
lexically active generation and from when it last reached the origin: a wall clock that steps
neither lengthens nor shortens the wait. The counter does not advance while a site is stopped, so
after a stop a site waits up to one more such time before it treats its origin as out of reach. A
site restored from a backup takes both measures from the backup, as it takes the counter (K-2): the
restore neither starts either wait anew nor ends it. The grace period is counted once, from when the
site first held that generation: a source that stops being current or embeddable and is so again
later does not start it anew, and where it has run the site embeds locally at the reconciler's next
pass. What the reconciler has queued for local embedding is what its last pass decided and stays so
until the next, with two exceptions that take an entry off at once: the site's own publication of
the vectors the entry asked for, which is the work done, and the purge of its source, after which
there is nothing to embed. Vectors received from another site meanwhile leave the entry to the next
pass, which finds them. An entry names a source and a space and no generation: it asks for the
vectors, in that space, of the generation that is the source's lexically active one (P-8) when they
are published. Where another generation becomes that between two passes the entry stays; the site's
own vectors of the new one take it off, and those of the one before take nothing off. The next pass
decides anew, for the generation that is lexically active by then. The reconciler queues a source
only where the site holds the chunks of its lexically active generation: without them there is
nothing to embed, and a source that became current again after its chunks were collected gets them
back first (G-8).

**G-8. Chunks are stored only under the hash their generation records.** A site that derives a
generation whose row already exists (after collection under G-6, when an expunge makes an older
revision current again) compares its output hash with the row's. If they are equal and the site
lacks the chunks, it stores them; chunks it already holds stay as they are, with their token counts.
If they differ it stores nothing under that generation and, unless it still holds chunks under the
recorded hash, asks its peer for the generation's chunk set, which the peer serves only if what it
holds matches the row's hash. Where the site, when the answer comes, holds chunks under the hash its
row records by then, because a publication brought them or it derived them meanwhile, nothing of the
answer is needed: none of it is stored, the chunks held keep their token counts, and the generation
is reported neither as obtained nor as one the peer has not supplied. A served set that has a null
in it, or a chunk without the form of G-3, is not stored and counts as one the peer has not
supplied. The load of a seed judges the chunk set of each generation it carries in the same way:
where a chunk has not the form of G-3, a text in it holds what R-9 refuses, a null stands where a
value must be, or the chunks do not give the hash the row records, the row is loaded, neither the
chunks nor the vectors on them are stored, the load names the generation, and the site holds it as
one whose chunks it lacks, and for the lexically active generation of a current source gets them
back as this rule says. A generation for which the seed carries no chunk is at no fault and is not
named: a seed carries chunks for the lexically active generation of a current source alone, and only
where the exporter holds them; and one whose output is empty has none to carry, and is held as G-6
says. A chunk that is null as a whole names no generation. Where the seed carries no other chunk of
its generation, the load treats the generation as one whose exporter did not hold the chunks, though
vectors in the seed may show otherwise: it is not named, no vector on it is stored, and it is held
as one whose chunks the site lacks. Where the recorded output of a generation is empty, the site
lacks nothing of it, whatever chunks the seed carries for it, or none: it holds the empty chunk set
as G-6 says, and has nothing to get back. The load names such a generation where the seed carries a
chunk for it that is not null as a whole, since no chunk gives the hash of an empty output. The
restore of a backup judges nothing of the kind: it puts back the site's own rows as they were. If no
site can supply chunks with the recorded hash, which a site knows only once it holds none itself,
its own derivation has given another hash and its peer, asked, has not supplied them, the source has
no active generation of that identity, an alert names it, and the remedy is the one G-3 already
calls for: the extraction difference is fixed and the tool-chain version raised, which gives a new
generation identifier under which the source is derived afresh. Until then a cut-over waits for the
source as for any embeddable one (G-5), and the alert is what tells an administrator why. The alert
stands only while that generation is the lexically active one of its source: a newer generation,
which is the remedy, ends it, as it ends the alert of G-3. A site never holds chunks of one text
under a row that records another, and never applies vectors to chunks it does not hold (D-4). The
origin site of a source derives and publishes its generations in the ordinary course; any other site
may derive one as well, and publish it where it holds no row of it (G-3), and derives where this
rule or step 9 of D-4 asks it to. None of this overrides G-3: the origin site of a source publishes
its own derivation even when a row from another site is already there, its publication replaces that
one, and it stores its chunks under the hash the row then records.

## Retention and removal

**K-1. The change log outlives every acknowledgement and a minimum age.** A change row is pruned
only when every peer has acknowledged it (its applied watermark, reported on every pull) and the
minimum age has passed (default 90 days, by K-2). The same holds for a site's copies of its peer's
changes; for a retired incarnation of the peer they are also kept until the peer's cursor for that
stream has reached the fence, because the peer replays its own retired streams from them. That hold
is for the peer's retired streams alone. A site's own retired stream is replayed by the site from
its peer, not by the peer from the site: of it a site prunes what the peer's current incarnation
reports applied, once aged.

A site holds its own current stream and keeps no cursor for it to report: a change of the
incarnation known as a peer's current one is acknowledged by that peer. Once that incarnation is
known to be retired, only the cursor the peer reports counts, which after a restore may be lower
than before: an acknowledgement can fall, what was pruned on the higher one stands, and nothing
assumes that acknowledgements only rise. An acknowledgement counts only while the incarnation of the
peer that reported it is the peer's current one as this site knows it: once that incarnation is
known to be retired, the peer has acknowledged nothing, for pruning or for X-3, until its current
incarnation reports. The restored peer may never have seen what its earlier instance acknowledged.
It counts, too, only while the incarnation of this site that recorded it is current: a restored site
counts no acknowledgement its loaded rows record, and waits for the peer's next report. A report is
credited to the incarnation the reporting instance writes under, which its request names. An
instance that has fenced itself (I-8) names its site's current incarnation in what it says of
incarnations and still writes under its own, so it acknowledges nothing for the current one. A site
keeps for each peer the last report made by the incarnation it knows as that peer's current one,
once it has merged what the request says of incarnations: a report from any other instance is not
kept and replaces nothing, so an old instance that goes on pulling neither counts nor holds anything
up. A site keeps in the same way the last answer in an exchange of a peer that it has never
registered, and judges the alert of pruned history from it as from a registered peer's report (I-7).
One thing that an older instance of the peer says is kept beside that report or answer, on either
side of an exchange: from where it serves the stream it writes under itself, where this site has not
received every change below that. Its writer has pruned those changes, and the report of the peer's
current incarnation may never show it. The peer serves nothing of a stream across a gap, so what
that instance wrote afterwards does not come either. The site raises the alert of pruned history,
which names the peer and stands for as long as the site needs any of those changes: what that
instance wrote from there on is carried over by hand. Whether the site needs any of them is asked
when the alert is judged, and not when the word is kept: the need may begin later, as a fence rises
(I-7). What the instance says later of that stream, on either side of an exchange, takes the place
of what it said before, wherever that is kept: here, or in the last report or answer that the site
still keeps of it from when it was the peer's current one. This acknowledges nothing, holds no
retention, and stops nothing that I-7 does not stop. A site that holds no row yet for the peer's
site knows no incarnation of it to be retired, but for the pruned-history check of a restore and for
whether its peer is out of reach (I-7): it keeps the report, and counts no acknowledgement from it
until the row arrives. Nor does it take the answer for one of the peer's current incarnation: until
it holds that row, no answer lifts the fence of a refusal as deregistered; none ends the alert of a
refusal as not registered, but for one that shows that the site has gone back and one that the site
refuses for a rule version (K-4); and none lowers a mark (I-7). A refusal by the peer is no answer
in this sense, since it credits nobody: one that takes the place of a refusal as not registered ends
that alert here as at any site (K-4). The transaction that applies the row merges what was kept
(I-5). From then on the answer of the exchange it belongs to is judged as K-4 judges one at a site
that held the row when the exchange began. It counts as of its handshake: it lifts, ends and
replaces nothing that the site has recorded since. A refusal that another exchange or call has met
meanwhile stands, as it would at that site, until a later answer ends it, and while its fence stands
the transaction registers no peer. It makes a registration that waits only where it lifts such a
fence itself (K-4). Where another exchange has been answered since, whoever answered it, the
transaction writes nothing of its own answer: not its pull, its heads or its rule versions. Where it
registers the peer in that case, it moves the answer that was kept, and the peer is not current
until the next exchange (X-3). An answer that this site itself refuses for its rule version (P-9) is
an exchange's and counts here as one. The answer to a call is none: it leaves no word on pruning
(I-5), and holds back nothing of the transaction's own answer. Where the peer was registered since
that handshake, for the first time or again, by an operator or at the answer to a call, the
transaction writes nothing of its own answer to the peer's row, no pull, no heads and no rule
versions: at a site that held the row when the exchange began, the handshake would have found no
registered peer to record them for, or the registration would have cleared them (K-4), or a fresh
adoption since would have left the pull counting no more (X-3). What the answer lifts and ends it
does all the same. What stands on the peer's row by then stays, but for what is dropped below of an
older instance's report, and the peer is not current before a pull answered since that registration
has completed (X-3). A mark falls with the next report of the peer's current incarnation, which a
restore waits for in any case (I-10). If the instance that answered is an older one, its answer has
done nothing that has to be undone, but for a mark that it gave a restore, which is pending from
then on (I-6). Where the row is applied in no exchange, by the override of T-6, nothing is judged on
an earlier answer, and the next exchange decides. Where the peer has pruned the row, no pull can
bring it: the fence and the alert stand until the site is seeded, which the alert of pruned history
asks for; that alert names the peer that answered, also at a site that has not registered it. A
report kept from an instance that the row, as it arrives, shows to be an older one is dropped, but
for what is kept of an older instance above. What goes is what it acknowledged, the heads it
reported, the pull it answered (X-3), and what it said of incarnations, which is merged by then
(I-5), and of from where it serves any stream but the one it writes under. A refusal by the peer is
no report and stays. So do the rule versions last heard, whoever gave them, until a message that
records others. But where the acknowledgement kept is an older instance's, the last pull counts no
more for X-3, whoever answered it: the versions may have come with that acknowledgement, and X-3
would read them beside a pull of the current one. Without a pull that counts they permit nothing,
and the next one brings its own. When a pull of the current one was, and the heads it reported,
stay. Where no acknowledgement is kept, such a pull goes on counting. Until the row arrives the site
keeps the word on pruning of the last report alone, and after a registration again a part of it
(K-4). An older instance whose word another report has replaced says it again if it still runs; if
it is lost, the site is not told of what it had pruned. A site that holds the row judges an answer
once what it says of incarnations is merged. What the site does on that judgement stands: a newer
incarnation that it learns of later changes what it reads from then on, and undoes nothing but a
mark that the older one gave (I-6). So the older one's word on pruning in the report that the site
keeps, or in the last answer of a peer that it has never registered, goes on raising the alert as it
stands, while the site needs those changes (I-7), until the next report or answer that is kept
replaces it: the newer instance then shows itself what it cannot serve. What the older one said
there of the stream it writes under is kept beyond that as an older instance's, as said above and on
the same condition, asked once the new report or answer is merged: the newer one may never show it.
Every request that opens an exchange, its answer and every answer to a call says, of each
incarnation that it reports, from where its sender serves that stream (I-7). A stream whose
incarnation the sender does not know, a watermark, and a request for changes with its answer name a
stream without that, and are as they should be. A message that lacks it for an incarnation that it
reports is of no build that was ever released. Such a request is refused as malformed, and such an
answer is one that the site cannot read: it finds its peer out of reach, and so does the site whose
request is refused as malformed. That refusal comes last of four: a request that is to be refused as
not registered or as deregistered (K-4), or that meets a site that serves nobody (I-9), is answered
so, whatever it lacks. Either way nothing of the message is merged or recorded, whichever instance
of the peer gave it: what was kept stands, and a restore's check has had no answer. A request that
names no reporting incarnation, as an older build's does, is credited to none and leaves no report:
its rule versions are not kept either, unless it is refused for them (P-9). What it says of
incarnations is merged as what any other says (I-5). A peer on such a build acknowledges nothing and
is never current (X-3): pruning and retention wait for its upgrade. Until this site learns of the
restore it reads the old report: what it prunes then is met by the pruned-history check, and what it
purges then is the restore inside the freshness window that X-3 accepts. A backup older than the
minimum age may therefore need history its peer has pruned; it is then refused by the pruned-history
check and the site is seeded.

A row is kept, whatever its age, while something still reads it: while its change waits in the
buffer, for any reason; while it is a stub that no purge accounts for; and while it is the creation
that a message's row records (N-3), in the redacted form, and no expunge accounts for it (D-10).
Pruning takes each stream from its start and stops at the first row it keeps, so that a site holds
each stream without a gap from its lowest row to its head, which is where the pruned-history check
says it serves the stream from; where it holds no row of the stream, that is the sequence after its
head. Each of those holds but one has a report of its own (D-9, T-4, D-10). The one is an embedding
set waiting under step 9 of D-4, which D-10 never reports: a row that every peer has acknowledged
and that is past the minimum age, in which such a set waits, is reported with the set and its
source, until the set leaves the buffer. Purge changes, and stubs that a purge accounts for, are
pruned as any other row is: what is never pruned is the purge set (X-1).

For each stream it holds, its own and its copies of its peer's alike, a site keeps where its log of
the stream starts. The **log start** of a stream is the sequence and the identifier of the last
change below the site's rows of it: the last one pruned, or the one a seed's starting cursor names.
The transaction that prunes writes it with the rows it removes, so that no state of the database has
the one without the other. The load of a seed, which brings no log, writes it for each starting
cursor above zero. A stream that the site has written or received from its first change, and of
which it has pruned nothing, has none. It is site-local, and it is the start of the log beside it
and of no other. A backup therefore holds it, and a restore keeps it, for the stream of the
incarnation it retires as for any other; a database put back has the one it had then; and a seed
carries none of its exporter's, only the starting cursors. It never falls while the database runs
on, and neither deregistering a peer nor registering one changes it. It is one identifier for each
stream, however much is pruned, and it names a change without keeping anything of what the change
held. It acknowledges nothing and holds nothing. It is kept for the comparison of I-10: a peer that
has received a stream exactly to there needs none of what was pruned, so the pruned-history check is
silent, and no row is left that would show that the two hold different changes there. The admission
of a received change reads the rows alone (D-7).

A site in maintenance prunes nothing, as it purges nothing by retention (X-3) and removes no audit
event (K-3): the jobs that remove wait until it has opened. A restoring site gains nothing by
removing before it opens, and what it would decide on is what its loaded rows record.

**K-2. Destructive ages must pass on two clocks.** For any decision that removes data (X-3, K-1,
K-3, K-5, G-6), the minimum age must have passed on both of these:

- **Wall clock:** the deciding site's wall clock minus the **latest** of the origin's wall-clock
  `CreatedAt`, the deciding site's own `StoredAt` for the record, and the physical component of the
  record's HLC.
- **Running time:** the deciding site's *running-time counter* minus its reading when the site
  stored the record. The counter is persisted, advances only while the service runs and the machine
  is awake, from a monotonic clock that does not count suspend, and is never set from the wall
  clock. No reading a site stores exceeds the counter it stores: a transaction that stores a reading
  stores the counter at that reading, so a backup never holds a reading that its restored site has
  yet to reach. Each process that writes at a site measures from the counter it found when it
  started, and one knows nothing of what another has run since and not stored. A transaction
  therefore takes as its reading the greater of its process's own and the counter it reads under the
  lock. That one reading goes into every row it writes and into the counter, which is never lowered,
  by a process that stops no more than by any other. A process that reads a counter higher than its
  own reading goes on measuring from it, so that its readings do not stand still behind another's.
  The counter is stored with every transaction the site commits, the site-local ones included
  (recording a peer's report when a pull is served is one, and the re-projection step a build
  carries another, P-9), when its service stops, and at least every five minutes by each process
  that runs, in a transaction of its own where the process has stored nothing else in that time. A
  backup holds it as last stored: the time since then, five minutes at most in the ordinary course,
  is not counted after a restore, which delays removals and hastens none. A job that runs to its end
  commits, whether it found anything to do or nothing, and so does each step of an exchange that
  records anything, a refusal included; a write that is not refused but keeps nothing stores the
  counter in a transaction of its own. A refused write stores nothing, nor does a read served to a
  peer. Nor does the completion of a restore at an instance that is already open when the completion
  begins: it has nothing to complete, answers that the instance is open, and records nothing. One
  that began before, and whose call is answered after another attempt has opened the instance,
  records what the answer brings (I-5, I-10, K-4). Nor does the completion of a restore that had
  stopped before it, gone back (I-10) or at pruned history (I-7), whether or not it had adopted, nor
  an enabling at an instance that had gone back before it: each asks the peer nothing and only
  answers so. Any other completion of a restore that has adopted stores the counter, whatever it
  answers: the one at which the restore stops for either among them, and one that finds the instance
  retired (I-8). So does an enabling that is refused for either, also where one was refused at
  pruned history before, since the peer is asked and the refusal recorded again. One that the
  pruned-history check refuses on that answer (I-7) reports the step of pruned history, with the
  incarnation that the site goes on writing under, and no refusal: nothing is wrong with the
  command, and the site stays open isolated. An enabling that is refused for anything else, or that
  cannot reach its peer and leaves its site open isolated for that, records nothing and stores
  nothing; a refusal as deregistered is recorded as K-4 says. Whether the instance is open isolated
  is asked before the call: an enabling at one that is not asks the peer nothing, so that it meets
  no refusal by the peer, and records and stores nothing. Where the instance has gone back it
  answers that (I-10). Where its restore or seed load has stopped at pruned history it reports that
  step, with the incarnation where one was adopted, and no refusal, as a completion there does:
  nothing is wrong with the command, and the remedy is a seed. Anywhere else it is refused as
  invalid. Only one that called from an instance open isolated can find, when the answer comes, that
  another enabling has taken it out of that. Where the answer shows that the instance has gone back,
  it stops the instance, as any enabling does (I-10). Otherwise it answers as one that begins there
  would, and records nothing but a refusal as deregistered (K-4). An instance that has adopted no
  incarnation runs no job and makes no transaction at the interval, so neither stores anything
  there. What it does commit stores the counter as any transaction does: the load, an attempt at
  adoption that records why it was refused, an event of the index feed; and so does its service when
  it stops. A responder that refuses a request as deregistered or as not registered records nothing
  and stores nothing, wherever in its handling the refusal is found; the puller that is refused
  records the refusal and stores the counter, unless it has gone back meanwhile (I-10) or its
  service was started since, which ended the pull (P-9); where it has deregistered the peer
  meanwhile, it stores the counter and nothing of the refusal (K-4). A refusal by rule version
  stores it, and records the caller's rule versions (P-9) unless this site knows the caller to be an
  old instance of the peer: a request from one says nothing of what the peer now runs (K-1), and the
  versions recorded stay as they were.

A wrong timestamp on the record can then only delay a removal, because the first clock takes the
latest. A wrong wall clock at the deciding site cannot hasten one, because the second clock does
not read it: a site that reboots with its clock a hundred days fast, and accepts that time under
T-5, still removes nothing until it has actually run for the window. Time a site spends switched
off or suspended is not counted, which delays removals and loses nothing. Suspended time is left
out because a resumed virtual machine takes it from a clock that is in the end a wall clock, which
the second clock must not read; T-5, where the wall clock rightly moves during a suspend, keeps the
clock that counts it.

A delete record carries its origin's `CreatedAt`. The stored time and the running-time reading of
each delete record and each audit event are kept at the deciding site apart from the change row,
because they are needed once that row is pruned (K-1). A delete record and an audit event are stored
when they are applied, not when their change is received: the minimum age is the time the site's
users had to see a deletion and undo it, and they see it only once it is applied, so a delete that
waited in the buffer ages from when it left it. A change row is stored when it is received and is
aged from then for pruning; it is kept while it waits in the buffer, whatever its age (K-1). Where
the record is a site-local event with no change behind it (a generation that stopped being active,
G-6; a blob condemned, but for an expunge's, which waits for no age, X-7; a pin written or a backup
started, K-5), both clocks start at the site's own record of the event. Rows that arrived in a seed
count as stored at the import. This is the one use of the HLC in an age, and only as a bound (T-7).

**K-3. The only removals of replicated rows.** A replicated row leaves a site in exactly these ways:
(a) a purge (X); (b) retention of **activity** audit events, which are immutable, read by no
register or projection, and removed at each site on its own schedule after the configured period and
the peer's acknowledgement; (c) derived rows, removed under G-5 and G-6 and replaced under G-3 and
D-4. A derived row rewritten under its own identifier has been replaced and has not left: a chunk at
an ordinal the winning text also has (G-1), or a vector for the same chunk and space (G-4). When a
generation's text is replaced, what leaves is each chunk at an ordinal the winner lacks and each
vector of the losing text. Change rows are pruned by K-1 and are not replicated entities. Everything
else is kept, and a removal is a value (R-3).

**K-4. Only a registered peer holds retention.** K-1 and X-3 wait for every site in the
`ReplicationPeer` table that has not been deregistered; a peer that is disabled or unreachable still
holds. **Deregistering** a peer is an explicit, audited operation that releases its holds. It
reports how many of the peer's changes have not been received and asks for confirmation, because
those changes are lost unless the peer is re-registered while the pruned-history check still passes.
Even then a change to an entity that this site purged meanwhile is lost: retention waits for no
deregistered peer (X-3), so it may purge what the peer had restored and worked on, and a purge is
final (X-1, X-2). Registering such a peer again is therefore refused, with the number of entities
this site has purged by retention since it deregistered the peer (each purge its retention issued,
and not what a purge removed with it), until the request acknowledges that number and no other, as
it stands when the request is judged; where it is none, nothing is asked. It is refused in the same
way where this site no longer holds what the peer may lack: with the number of changes of this
site's own streams that lie at or below their log starts (K-1) and above what the peer last
acknowledged, which is read from the peer's row before the registration clears it. That
acknowledgement is taken as the row gives it, whichever incarnation of this site recorded it, unlike
in K-1; it counts for nothing where the instance that gave it is no longer the peer's current one as
this site knows it, nor at a site that holds no row of the peer's site and so knows none to be
current (K-1). The site's retired streams are counted too. A stream for which no acknowledgement of
the peer counts is counted from its first change. That refusal says that the peer will have to be
seeded, or this site seeded from it, unless the peer has received them all the same. It also asks
whether this site was put back to an earlier state since the two last exchanged: a peer that is
seeded at once never reports what it held before, so no comparison of I-10 is made and no alert is
raised. Each number is acknowledged by itself, in one request. Three histories are not asked about:
a first registration, since the site holds no acknowledgement of the peer to read, which is so too
at a site put back to before it first registered the peer; a peer that was never deregistered; and a
peer registered again before anything above its acknowledgement was pruned. All three matter only
where the peer is then seeded with no exchange. The refusal only asks. An operator who acknowledges
it without looking, and seeds the peer, loses what the peer alone held. After the pruned-history
check fails the peer returns only by being seeded, unless this site is seeded from it instead. Which
of the two is asked first: the one that is seeded loses what it alone holds, and if this site was
put back to an earlier state while the peer was deregistered, the peer may hold the only copy of
what this site lost (I-10; the backup document, under "Site put back without the restore tool").
Seeding the peer does not register it at the surviving site: it is registered there again explicitly
before the seed is loaded, because loading a seed makes the read-only incarnation call, which would
otherwise meet the refusal below. From then on the deregistering site answers the peer's replication
requests with a distinct refusal, and a site that receives that refusal fences itself read-only as
under I-8 and raises an alert, since anything it wrote from then on would reach nobody: unlike a
peer under I-8, the deregistering site pulls nothing more from it. That fence is not the retirement
of I-8: the site's incarnation is not retired and nothing it wrote is above a fence. An instance
that is retired as well reports both conditions: the alert of the refusal stands for as long as the
peer's last answer was that refusal, whatever else refuses its writes, unless the instance stops
because it has gone back, as said below. The fence is kept apart from the alert: a later answer of
another kind ends the alert and lifts nothing, the answer that shows the site that it has gone back
(I-10) included, and only a completed exchange answered by the peer's current incarnation lifts the
fence; an old instance's answer does not. It lifts when the peer has registered the site again and
an exchange with that peer completes; the site then writes again under the same incarnation, and
what it wrote before is pulled if the pruned-history check still passes. A seed load or a restore
whose read-only incarnation call meets this refusal, the call of a completion included, treats the
peer, for that call, as one it cannot reach (I-6), and is fenced by the refusal from the moment it
opens, until it is registered again and an exchange completes. A completion so refused records the
fence and the alert, leaves its mark pending, and answers as one whose peer is out of reach. One
whose call is answered ends the alert, whatever becomes of the restore, and leaves the fence. A
completion of a restore that had stopped asks nothing, and so records nothing (K-2); one of a
restore that has learned in its replay that it is retired still asks while its mark is pending, and
a refusal is recorded beside the retirement. An instance opened isolated is open, so this refusal of
the call its enabling makes fences it at once, and the alert stands at once. The fence refuses no
enabling. An enabling that is answered ends the alert and leaves the fence: where it enables the
site, with a fresh adoption or without, the site replays under the fence, and may open under it,
until an exchange completes; where it is refused at pruned history (I-7), or finds that the instance
has gone back (I-10), the site stays fenced where it stands. One that is refused at its fresh
adoption records nothing (K-2), and so keeps the alert as well as the fence. A completion whose
fresh adoption (I-6) is refused is no such exception: the alert has ended. What the peer answers any
other of these calls, a refusal as deregistered or an answer that ends an alert, is recorded no
later than what became of the attempt that made the call: the adoption; the reason where the
adoption is refused, at the load or at a later attempt by a completion or a start (T-5); or the
stop, where the instance stops before it adopts (I-7, I-10). The rows of an instance that has
adopted nothing therefore hold the peer's last answer, and so does a backup of it. A restore that
takes no answer from its peer keeps what its loaded rows hold of the peer's last answer, the fence
and the alert alike, until an answer changes them: the last answer its rows hold is the last it has.
While that fence stands no password can be set at the console either (I-9), and no sign-in name, so
such a site opens neither isolated nor degraded while an enabled break-glass account has to be given
either. There are two ways to open it. A restore that rejoins opens it once the peer has registered
it again and the high-water mark is reached, which ends the requirement for every account. A restore
with `--keep-site-credentials` requires no reset, and opens it read-only under its fence where every
enabled break-glass account has a name that belongs to it. A running site that holds no row for the
peer that refuses it fences itself and raises the alert as any site does, since what it writes
reaches nobody either. The other way round, a restore or a seed load asks nothing of a peer that its
own loaded rows hold deregistered, and takes no mark from its answer: what the loaded rows
themselves hold of a stream is its mark still (I-7), and is reached at once. A change that waits in
the buffer does not keep it closed, whatever it waits for: no exchange comes that would judge it
again (T-4), and a closed site could not register the peer again. The site opens over it, not
degraded (I-7). What waits for a missing dependency it reports at once, as lost history (D-10); what
waits for clock skew or as unknown keeps the alert of that. The first exchange in which the site
pulls from the peer, once that is registered again, judges them all (T-4). For the load that site is
not a peer, since the loaded site will pull nothing from it and a mark taken from its answer could
never be reached. A site so left with no peer restores as a site with no peer does. A site that
holds no peer row at all is not so left: it asks the peer its restore was pointed at, and while that
peer is out of reach its mark is pending (I-6). When that peer answers the call of a completion, the
restore takes its mark from the answer, as I-6 says, and goes on as any restore does. Registering a
peer makes it enabled. While a site is deregistered nothing it reported is read, and no alert of
pruned history rests on it. Where a peer refuses a call or a request, whatever the kind of the
refusal (as deregistered, as not registered, or for the rule version, P-9), and this site has
deregistered that peer by the time it records the refusal, and not registered it again, it records
nothing of the refusal: it is not fenced by it and raises no alert. It works without that peer by
its own choice, and under a fence it could not register the peer again. Once it has done so, the
next exchange tells it whether the peer still refuses it. An enabling that finds, when it comes to
its transaction, that the site has deregistered the peer meanwhile goes on as one that began after
the deregistration, at a site with no peer, whatever became of its call: refused, not answered, or
answered by any instance of the peer. It takes nothing from an answer, no mark and no word on
incarnations, but one that shows that the site has gone back stops it first (I-10). Where the
refusal as deregistered is recorded first, the site is read-only, and the deregistration is refused
as any write is. Registering a peer again starts it with no report. What its current incarnation
reported last is gone: the acknowledgement, the heads, the versions, from where it serves each
stream, the pull it answered last, its last refusal, and what it had received of this site's streams
(I-10). The fence of a refusal as deregistered is not a report, and no registration lifts it. A
first registration may be made under one, by a restore; a registration again finds none, as said
above. Whatever reads that report waits for the first exchange, whichever side asks, in which that
incarnation says it again; an alert of pruned history that rested on it returns there, if the site
still needs the changes. What an older instance of the peer said of the stream it writes under (K-1)
stays with the peer's row, and its alert stands from the registration on, because that instance may
never report again. So does what an instance said of that stream in the report that the site has
kept, where it was the peer's current one then and the site knows it by now as an older one; the
rest of that report goes. A site that holds no row of the peer's site cannot tell whether the
instance that reported last is such a one. Of that report it therefore keeps, in the same way, from
where that instance serves the stream it writes under, where the site has not received every change
below that; all else of the report goes. What is kept raises the alert from the registration on, and
is no report for anything else: it acknowledges nothing, and nothing that waits for a report is met
by it. The next report that the site keeps replaces it, whichever instance gives it (K-1). Where the
row arrives before that, it stands as an older instance's word if the row shows that instance to be
one, and otherwise until the current one reports. A site with no peer has no acknowledgement to wait
for, and only the age conditions apply.

Loading a seed registers the exporter at the seeded site as an enabled peer, in the adoption, with
the audit event that any registration writes; of the seeded site's site-local tables nothing else
is filled. The seeded site's retention therefore waits for its exporter from the start, and the
site is not a site with no peer, as it would otherwise be until an operator registered one. A
request to register a peer that is registered already is refused as invalid.

A restore that rejoins registers the peer it was pointed at in the same way, where its loaded rows
hold no row for it: in its adoption where the peer answers the incarnation call, and otherwise at
the peer's first answer at which the site may write, the row and its audit event in one transaction;
what that answer reports is then recorded as a registered peer's, a call's as far as I-5 has it
kept. An answer here is that of an exchange or of a completion's call, from any instance of the
peer; a refusal is none. Whether the site may write is asked when the answer comes, in an exchange
at its handshake; for the fence of a refusal as deregistered, see below. A registration that the
site's clock or counter refuses then waits for the next answer, also where the batch of that
exchange brings the row of the peer's site and the site may write by then. An answer that stops the
restore at pruned history (I-7), at a completion or in an exchange, is one too: the peer is
registered before the restore stops. So is one that lifts the fence of a refusal as deregistered:
the transaction that lifts it registers the peer once it has done so, where nothing else refuses the
site's writes, and what the answer reports is recorded after that, unless another exchange has been
answered since (K-1). An adoption whose call is answered, and that no stop comes before (I-10), is
judged by the clock and the counter alone, and registers the peer under that fence too. An answer
that names an incarnation of the site adopted above the restore's own registers the peer only in the
fresh adoption made on it (I-6). Enabling replication after an isolated restore is such a restore,
and registers the peer at the answer to the enable's call, where it adopts afresh or the site may
write; pointed at a peer its loaded rows hold no row for, it waits as below from its load on, while
it is open isolated too. An enabling that is refused registers nothing, and the site waits on. A row
that says the peer is deregistered is a row, and is left as it is. Until the peer is registered, the
site is not a site with no peer, for its clock (T-5) as for its retention: it purges, prunes and
removes nothing by retention. A peer that never answers is registered by an operator, which ends the
wait, and who may then deregister it. A restore pointed at no peer waits for none.

Every replication request from a site that was never registered is refused as not registered, the
read-only incarnation call included; a deregistered site gets the refusal above, which is distinct.
A site that is loading a seed or restoring treats "not registered" as a peer it cannot reach (I-6),
whichever request met it, and so does an enabling, which records nothing and leaves its site open
isolated (K-2), unless the site has deregistered the peer meanwhile, as said above. To them that
refusal is no answer: it raises no alert and ends none, so that the fence and the alert of an
earlier refusal as deregistered stand. Nor is the answer of an instance that the site knows to be an
older one of its peer an answer to an enabling, unless it shows that the site has gone back (I-6,
I-10): it ends no alert and registers nothing. A refusal as deregistered is not such an answer: it
names no sender (P-9), and is recorded whichever instance of the peer gives it, at an enabling as at
any other call or exchange, also where another enabling has taken the site out of open isolated
since the call was made. An enabling at a site that was not open isolated before its call makes none
(K-2). What an operator has to do is the same for both refusals: have the peer register the site. A
running site that receives it does the same for that exchange and raises an alert, and does not
fence itself: the other site has not registered it yet, which is a state of configuration and not a
fault. The alert ends at an answer credited to the peer's current incarnation (K-1), the answer to a
read-only incarnation call included; at an exchange refused in another way, as deregistered or for a
rule version; and at such a call refused as deregistered, whichever instance of the peer refuses:
that refusal takes its place, since the site has then been told something else of where it stands.
It ends as well when the site deregisters the peer. A completed exchange answered by an old instance
of the peer does not end it: it says nothing of whether the current one has registered this site. An
instance that stops because it has gone back (I-10) ends the alert of either refusal, as not
registered or as deregistered, as it stops, whichever instance of the peer showed it, in an answer
to a call or in an exchange, whichever side asked. The fence of a refusal as deregistered stands. No
answer is credited there, since nothing of what shows it is merged: the alert ends because what it
asks for no longer helps. The instance takes part in no exchange again, whoever registers it, so
nothing could end the alert later either, and the restore or seed that replaces it finds for itself
whether its site is registered. An instance that learns that it is retired before it has registered
its peer cannot register it any more, since a registration writes an audit event and a retired
instance writes nothing (I-8). It goes on refusing that peer, so what it wrote reaches nobody from
there. A restore of a backup of that instance brings it (I-6), and retires the incarnation that
retired this one. Where that incarnation is the one in use, as that of a seed that replaced the
instance and works beside it, no such restore is made, and what the instance wrote is carried over
by hand. The alert of its retirement, which stands for good, is the notice, and the peer it refuses
raises its own.

**K-5. What keeps a blob.** A blob is live while any entity row references it, while any unpruned
change row names it in `BlobHashes` (whatever the change kind), while a buffered change names it
(D-6), or while a pin holds it. **No blob is deleted, with or without the grace period, while a
backup stands between taking its snapshot and publishing its pins**: the grace period used to cover
that interval, and an expunge sweeps without it (X-7). A backup comes to stand there by a write
committed before its snapshot, and leaves only by a write: the one that publishes its pins, or one
that gives the backup up. No lapse of time ends it by itself. A backup that has been given up
publishes no pins and never becomes complete, however late it resumes. A condemnation is cleared by
a new reference, or by the pin of an upload or of a prefetch, which announces one, and an expunge's
mark goes with it. The pin of a backup or of a seed export holds the blob and clears nothing: when
it goes, the blob is condemned as it was. The grace period of a condemned blob has passed, and a pin
has expired, only when both clocks of K-2 say so, measured from this site's own record of the
condemnation or of the pin. What an expunge condemned has no grace period to wait for (X-7). The
final decision to delete a blob is serialised with every pin and every new reference to it, so the
bytes are present whenever a row or a pin says so. The `Blob` row is site-local and is written when
the bytes are stored and verified (R-7).

## Cases

Each row is a counterexample or scenario raised in a design review and kept as a regression test
named after the rules it exercises.

- **Identifiers are stable.** A case keeps its identifier for life, as a rule does. New cases
  take the next number; a case that is withdrawn keeps its number, and its Phase cell reads
  `withdrawn`. A test carries the identifier of its case beside the identifiers of its rules.
  Nothing live names a withdrawn rule or case.
- **The phase says where the case is demonstrated.** The first phase listed is where the outcome
  the rules require is shown, in the simulation harness for phase 0. A later phase in the same
  cell means the case also names a mechanism that arrives then (a job, a file, a transfer, the
  platform's clock), and its test is extended there under the same identifier. A case whose
  first phase is later than 0 cannot be shown at all without that mechanism. Phase 3 runs every
  case again over the real protocol, so it is listed only where it adds something.
- **A gate is held to its own phase.** The meta-test fails at the gate of a phase when a case
  listing that phase has no passing test. A rule is held to the earliest gate at which one of
  its cases is due.
- **No second rule version is invented for the tests.** None exists yet, so in phase 0 the
  cases C-051 and C-075 show the machinery only: the exchange of versions, retention suspended while
  they differ and from a change of version to the next pull, the refusal of a peer below the
  minimum, and a re-projection that equals a recomputation.
- **Some cases are honest only with real concurrency.** For six of them the phase 0
  demonstration is the PostgreSQL run of package P0-19 of the
  [implementation plan](../implementation-plan.md), and on SQLite they exercise orderings at
  transaction boundaries only. They are the cases C-001, C-082, C-095, C-098, C-105 and C-117.
  The case C-110 is honest on both, since its interleaving is at transaction boundaries.
- **Schema checks read the real model.** The cases C-059, C-060, C-068 and C-090 read the model
  description from the real model and the handlers, never from a declaration made by hand, and an
  undeclared column of a replicated table fails. The case C-060 also needs a record, made at run
  time, of every removal of a replicated row and its cause.
- **Phase 0 asserts rows and selection.** For the cases C-087 and C-111, the blobs fetched and the
  break-glass step belong to the later phases that their cells or the plan name. Serving a chunk
  set only under a matching hash (G-8) is a procedure phase 0 builds: C-072 shows it there, called
  directly, and again in phase 3 over the transport.

| Id | Case | Rules | Phase |
|----|------|-------|-------|
| C-001 | Transactions that commit out of allocation order | T-1, T-2, T-3 | 0 |
| C-002 | A site clock 90 seconds fast; no row ends with different HLCs at the two sites and no local follow-up write is dropped | T-3, T-4 | 0 |
| C-003 | A clock that jumps thirty days forward while running; the guard refuses the write | T-5 | 0 |
| C-004 | A deferred stream accepted with the override, after which the origin accepts the receiver's writes without a second override | T-4, T-6 | 0 |
| C-005 | A reboot longer than the skew bound, with and without corroboration; one within the bound, accepted without corroboration; a service restart within one boot | T-5 | 0, 1B |
| C-006 | A backward clock jump at the origin followed by a delete; the purge still waits the full minimum age | K-2, X-3 | 0 |
| C-007 | Restoring the same backup twice; two concurrent restores | I-1, I-4, I-5 | 0, 1A |
| C-008 | A second restore on a slow clock that explicitly retires the first; exactly one current incarnation remains | I-4, I-5, I-6 | 0 |
| C-009 | A restore performed while the link is down, then reconnection | I-2, I-3 | 0 |
| C-010 | A retired incarnation's unreplicated backup changes reaching the peer under the fence | I-2 | 0 |
| C-011 | A fence that rises after its cursor was complete; a complete retired stream not re-pulled | I-3, I-7 | 0 |
| C-012 | A stale instance fencing itself | I-8 | 0 |
| C-013 | Last-writer-wins with the two sites' changes delivered in either order; one stream always applies in sequence order | R-1, R-2 | 0 |
| C-014 | A member removed at one site and re-added at the other during a partition, in both HLC orders and both delivery orders; a removal arriving after an older update | R-1, R-3 | 0 |
| C-015 | A local group member and a label removed and re-added concurrently | R-3 | 0 |
| C-016 | A local password changed at one site and the account disabled at the other | R-2, R-3 | 0 |
| C-017 | One permanently buffered change followed by more than a batch of later changes | D-5 | 0 |
| C-018 | A buffered change whose blob is condemned while it waits | D-6, K-5 | 1A |
| C-019 | A transient page-tree cycle created across a partition, in every delivery permutation | P-2 | 0 |
| C-020 | A requested parent that is deleted, purged or moved to another project | P-2, X-2 | 0 |
| C-021 | A key created, renamed and concurrently reused | P-3 | 0 |
| C-022 | Requested keys `ops`, `ops` and `ops-2` through creation, rename, deletion and restoration in different delivery orders; deleting and restoring the first holder moves no key | P-3 | 0 |
| C-023 | Key allocation across delete, restore and purge | P-3, X-1 | 0 |
| C-024 | A merge revision arriving before one of its parents | D-3, P-4 | 0 |
| C-025 | A merge revision arriving at a site whose current head differs from the merge's first parent | P-4 | 0 |
| C-026 | A delete concurrent with an unseen revision, in both delivery orders and with the delete later than the edit | P-5 | 0 |
| C-027 | Two concurrent deletes observing different heads | P-5, R-4 | 0 |
| C-028 | A replicated revision arriving after a delete raises the banner and does not clear it; the keep action clears it | P-5 | 0 |
| C-029 | A concurrent drag-reorder of a deleted page | P-5 | 0 |
| C-030 | A project deleted at one site after content was created at, moved to or attached within it at the other, in both delivery orders; the flag is identical at both sites and cleared by a confirming delete | P-6, N-3 | 0 |
| C-031 | An attachment deleted at one site and restored at the other | P-7 | 0 |
| C-032 | A restored site receiving its own page before the peer's project | D-1, D-2 | 0 |
| C-033 | A seed export's cursor for the exporter's own stream | I-1, D-5 | 0, 1B |
| C-034 | Generations with different output hashes, and embeddings of the losing text, delivered in opposite orders | G-3, D-4 | 0 |
| C-035 | A restored site replaying the peer's embeddings of the winning text before its own winning generation | D-4 | 0 |
| C-036 | A generation published, its change-log entry pruned, another site seeded, and embedding catch-up completing there | D-4, N-4 | 0 |
| C-037 | An embedding set arriving for a source that was superseded, or moved into a lexical-only project, meanwhile | D-4, G-5 | 0 |
| C-038 | Two sites embedding the same chunk in the same space | G-4 | 0 |
| C-039 | The chunking configuration changed differently at both sites during a partition | G-2, P-8 | 0 |
| C-040 | A superseded revision's chunks collected at one site and still held at the other; selection for the current revision is identical | G-6 | 0 |
| C-041 | A purge delivered before and after a late edit, restore or move touching the purged entity | X-1, X-2 | 0 |
| C-042 | A page moved into a project that is purged meanwhile; orphaned at both sites | X-2, X-4 | 0 |
| C-043 | The same entity purged at both sites | X-1 | 0 |
| C-044 | The head revision of a page expunged: the parent becomes current at both sites | X-6, P-4 | 0 |
| C-045 | A middle revision expunged: no new head appears | X-6, P-4 | 0 |
| C-046 | A merge revision expunged: its parents are heads again and the page is in conflict | X-6, P-4 | 0 |
| C-047 | The observed head of a deleted page expunged: the page stays deleted | X-6, P-5 | 0 |
| C-048 | A late revision naming an expunged revision as its parent | X-6, D-2 | 0 |
| C-049 | A peer deregistered with unacknowledged changes; pruning resumes and the peer must be seeded. Registering it again for the seed acknowledges the number of those changes that are pruned (C-165) | K-4, K-1 | 0 |
| C-050 | Incremental projections compared with a full recomputation after every random run | P-1 | 0 |
| C-051 | A rule-version change: both sites re-project and agree | P-9 | 0 |
| C-052 | Identifiers generated at two disconnected sites never collide | N-1 | 0 |
| C-053 | A change stored before the row it references exists, and a referenced row purged; no constraint fails, and the referring row is changed only as X-5 and X-7 allow | N-5, D-1, X-5, X-7 | 0 |
| C-054 | A batch delivered twice, and a crash in the middle of a batch followed by a replay; every change is applied once | D-7 | 0 |
| C-055 | A change applied before the membership that authorised it arrives | D-8 | 1A |
| C-056 | A change with an operation the receiver does not know, buffered and applied after the upgrade | D-9 | 0 |
| C-057 | A change whose dependency never arrives, reported after the bound | D-10 | 0 |
| C-058 | A second write to a revision, a message or an audit event is rejected | R-5 | 0 |
| C-059 | Schema check: no replicated row carries a count or a fact about one site | R-6, R-7 | 0, then every phase |
| C-060 | Schema check: every replicated relation has a removed value, and no handler deletes a replicated row outside the three listed removals | R-3, K-3 | 0, then every phase |
| C-061 | A stream stamped far in the future and accepted by override; lag is still reported from wall-clock fields and is never negative, and removals are only delayed | T-7, K-2 | 0 |
| C-062 | The same generation derived at both sites with identical output; the recorded publisher and coordinates follow the winner under G-3, and change only when the second publication is the winner | G-1, D-7 | 0 |
| C-063 | An origin that cuts over, retires a space or is restored after its peer began waiting for its vectors; the peer embeds locally | G-7 | 0, 2 |
| C-064 | A page purged: its rows, revisions, attachments, generations, chunks and vectors are gone, citations are blanked, change payloads are stubs with sequences still gap-free, and a seed taken afterwards carries none of the content | X-5, T-1 | 0, 1B |
| C-065 | An expunge redacts the messages that drew on the source at both sites and releases a seed-export pin | X-7 | 0, 1B |
| C-066 | The same system role granted at both sites during a partition, then revoked once; there is one row and it is revoked at both | R-3, N-2 | 0 |
| C-067 | A profile removed from a restricted project's allow-list at one site while another is added at the other; the removed profile stays removed. The same for the principals of a restricted profile | R-8, R-3 | 0 |
| C-068 | Schema check: no replicated collection that grants is a single list register, and every relation row has a derived identifier | R-8, N-2 | 0, then every phase |
| C-069 | A restored site that receives the purge of a revision before the revision itself and before its child; effective heads and liveness equal the peer's | X-6, D-3, P-4 | 0 |
| C-070 | A site that reboots with its wall clock a hundred days fast and accepts the time; nothing is purged and no log is pruned until the window has passed in running time | K-2, T-5 | 0, 1B |
| C-071 | A clock gaining fifty seconds every few minutes at a site that writes and replicates every few seconds; every step is accepted and the drift alert fires at both sites | T-8 | 0 |
| C-072 | A superseded generation collected at both sites, its revision made current again by an expunge, and a site whose re-derivation gives another hash; it stores nothing and obtains the recorded chunks from its peer | G-8, G-3 | 0, 3 |
| C-073 | A source deleted and restored within a minute at one site while its origin's embedding set is in flight; the set is discarded and the reconciler replaces it | D-4, G-7 | 0, 2 |
| C-074 | A tool-chain upgrade; the older generation keeps answering vector queries until the newer one is embedded | G-6, P-8 | 0, 2 |
| C-075 | Two sites on different rule versions and an entity one computes as deleted and the other as delete-conflicted; retention purges nothing, and a peer below the minimum compatible version is refused. A site that is then started on a build of another rule version, its peer's own as last reported included, purges nothing by retention before its next pull has completed, whatever it pulled before | P-9, X-3 | 0, 3 |
| C-076 | An embedding set that arrives before its embedding space row, and one for a space this site does not serve | D-4 | 0 |
| C-077 | A deregistered peer that keeps running; it is refused, fences itself and alerts | K-4, I-8 | 0, 3 |
| C-078 | A conversation deleted at one site while a message is sent in it at the other, in both delivery orders; it is gone at both, and the late message's change is stored without its payload | X-8, X-2 | 0 |
| C-079 | A restored site that receives the purge of a conversation before its creation and its messages; no row of it is stored and the late changes are stubs | X-8, X-1, D-2 | 0 |
| C-080 | A conversation purged: its row, messages and citations are gone, change payloads are stubs with sequences still gap-free, buffered changes have become stubs, and a seed taken afterwards carries none of its text | X-8, X-5 | 0, 2 |
| C-081 | An administrator's request to purge every conversation of a principal; those held are purged, and one that arrives from the peer afterwards stays and is flagged at both sites | X-8, X-4, X-7 | 0 |
| C-082 | A purge applied while the site is generating an answer in the conversation, and a question sent from a view opened before the purge; nothing is stored at either site | X-8, X-2 | 0, 2 |
| C-083 | An answer that arrives after its conversation's purge, whose question's row does not exist at the receiver because the question was itself a no-op or is still to come; the purge check comes before the dependency check, so the answer is a no-op at once, is not buffered and is never reported as lost history | X-2, D-1, D-10 | 0 |
| C-084 | A restored site that meets a stubbed change before the purge that caused it; the stub is a no-op and the purge then removes the entity | X-2, X-1 | 0 |
| C-085 | A restored site replaying a purge from its peer's copy of its own retired stream, after the peer stubbed the entity's other changes; the purge kept its payload and the entity is removed | X-2, X-5, X-1 | 0 |
| C-086 | A late attachment change for a purged page that names a blob; it is stored as a stub, the blob is not kept live by it and is not fetched | X-2, K-5 | 1A, 3 |
| C-087 | A generation and an embedding set for a revision of a page that is purged meanwhile; both are no-ops at once, nothing is buffered and the vector blob is not kept | X-9, X-2, D-4 | 0, 2 |
| C-088 | A revision buffered for a missing parent when its page is purged; it becomes a stub, leaves the buffer, and the applied watermark advances | X-5, D-5 | 0 |
| C-089 | An audit event and a label assignment that arrive after the purge of the entity they concern; the audit event is stored at both sites and the label assignment is a no-op | X-9 | 0 |
| C-090 | Schema check: every change type has a purge scope in the table, and every stub is marked | X-9, X-2 | 0, then every phase |
| C-091 | Retention purges a page at one site while an administrator expunges it at the other; both sites end with the same purge row, redact the same messages and condemn the same blobs | X-1, X-7 | 0, 1A |
| C-092 | The same conversation purged by its owner at one site and expunged by an administrator at the other; both sites end with the same purge row, expunged, with the lower HLC | X-1, X-8 | 0 |
| C-093 | A message that drew on an expunged source and arrives after the expunge, at the peer and at a restored site; it is stored redacted, its citation has no quoted text, and the payload of its change is the redacted form | X-7, X-5 | 0 |
| C-094 | An editor saving into a page purged while it was open, and an embedding job publishing for a purged source; both are refused, and the job finishes without a retry | X-2 | 0, 2 |
| C-095 | A local writer and the application of a purge run against each other repeatedly; no row is ever left in a purged entity | X-2 | 0 |
| C-096 | A purge carrying a removal version the receiver does not implement; it is buffered as unknown and applied whole after the upgrade, writes accepted meanwhile are removed with it, and it is never reported as lost history | D-9, D-10, X-8 | 0 |
| C-097 | A citation's quoted text and a redaction are the only changes a purge makes to a row that refers to the purged entity; no purge fails because of a reference | N-5, X-5 | 0 |
| C-098 | A replicated revision applied at a site at the moment an administrator there expunges its page, run repeatedly; no row and no payload of the page is left | X-2 | 0 |
| C-099 | A page purged at one site while one of its revisions is expunged at the other; both sites hold both purge rows and no stub row | X-6, X-5, X-1 | 0 |
| C-100 | A project expunged: the purge of each of its pages is an expunge, the messages that drew on them are redacted at both sites, and a page moved out at the other site meanwhile is purged at both | X-4, X-7 | 0 |
| C-101 | A change that depends on an entity whose purge is buffered as unknown; it is reported with that purge and not as lost history, and applies after the upgrade | D-9, D-10 | 0 |
| C-102 | A page orphaned by the purge of its project: its later edits and derived data apply, a late membership of the project is a no-op, and both sites agree | X-2, X-9, X-4 | 0 |
| C-103 | A cited source purged by retention: the citation's quoted text is blank in its row and in the payload of the message's change, at both sites | X-5 | 0 |
| C-104 | A delete acknowledged by the peer, then a partition during which the peer restores the entity and the minimum age passes; the deleting site issues no purge until it is current again, receives the restore and purges nothing. The same for a site restored and opened isolated | X-3, X-1 | 0 |
| C-105 | An assistant's answer stored locally, and a replicated message applied, each raced repeatedly against an expunge and a retention purge of a page it cites; no unredacted message, quoted text or change payload survives at either site | X-2, X-5, X-7 | 0, 2 |
| C-106 | An embedding set for a generation that a tool-chain upgrade or a seed has left behind, and one for a generation whose chunks no site can supply and that a newer generation replaces; each is discarded, nothing stays buffered and the applied watermark advances | D-4, G-6, G-8 | 0 |
| C-107 | Two embedding profiles of one space, one allowed by a restricted project and one not, and the allowed one retired; a site running the other never sends that project's text to it, and an external profile never has a built-in profile's space | G-5 | 0, 2 |
| C-108 | A project deleted while an unrelated change in the same stream is buffered, and after the deleting site retired an incarnation of its own; confirming the deletion clears the unseen-content flag, and content that arrives later still raises it | P-6, I-7 | 0 |
| C-109 | A seed taken while a change is buffered at the exporter; catch-up replays revisions, messages and audit events the seed already holds and completes, and a conflicting write to an existing revision is rejected | D-7, R-5 | 0, 1B |
| C-110 | A local page creation and a move into a project, each raced against an expunge of that project; the write is refused or the page is purged with the project, and no orphan is left at the expunging site | X-2, X-4 | 0 |
| C-111 | A backup taken at sequence 100 is restored while the peer holds later changes of that incarnation; the credential reset is audited and a break-glass password set, both under the new incarnation; no coordinates are used for two changes and the sites converge after replay | I-9, I-1 | 0, 1A |
| C-112 | The same generation published at both sites, with identical and with differing output, in both arrival orders and after a seed; neither publication is rejected as a second write, and both sites end with the same output and the same recorded publisher | D-7, G-3, N-3, N-1 | 0 |
| C-113 | A backup paused just after its snapshot, an expunge of a document the snapshot references, a collection run, and the backup resumed; nothing is swept until the backup's pins exist, and the backup holds every byte it references | K-5, X-7 | 1A |
| C-114 | A dedup upload and a replication prefetch each raced against the final sweep of the blob they name; the bytes are present whenever a row or a pin says so | K-5 | 1A, 3 |
| C-115 | A stale instance that keeps running after a restore and expunges an entity before it learns it is retired; at the next exchange it fences itself and raises its fence to what it wrote, the peer pulls the purge with the rest, and the entity is purged at the peer and at the restored instance | I-8, I-3, X-1 | 0 |
| C-116 | An instance that expunges an entity, serves its peer the stubs of the entity's earlier changes and stops for good before the purge is served; after the bound the peer reports the stubs that no purge accounts for | X-2, D-10 | 0 |
| C-117 | A write racing the moment a stale instance fences itself, run repeatedly; no change of that instance is ever above the fence it reports, and none is left unserved | I-8, T-1 | 0 |
| C-118 | A transaction's changes, registers and fields all carry its one HLC, at the origin and at the peer; a receiver stamps its next write above every HLC it has accepted and never alters one it received | T-2, T-3, D-7 | 0 |
| C-119 | A site whose time awaits corroboration after a reboot accepts it when an exchange shows its peer's clock agreeing, whether it pulled or answered; a peer whose clock disagrees corroborates nothing | T-5 | 0 |
| C-120 | Lag is zero for a stream that is caught up, and otherwise the receiver's wall clock less the creation time of the change at the applied watermark; it is never negative and never read from an HLC | T-7, D-5 | 0 |
| C-121 | Every row created by a change of its own records that change's coordinates, the same at its origin and at its peer, and a later write to the row leaves them | N-1, N-3 | 0 |
| C-122 | A seeded site, which has no log of what came before, applies a change whose dependencies arrived as rows in its seed | N-4, D-2 | 0 |
| C-123 | After the change log is pruned at both sites, every register and projection is unchanged and later changes still apply | N-4, K-1 | 0 |
| C-124 | The same directory principal, chunking configuration and embedding space created at both sites are one row, with the probe vectors of the lowest site id | N-2, D-7 | 0 |
| C-125 | A seed loaded at a site whose wall clock is more than the skew bound ahead of the last HLC the seed's rows hold, and whose clock nothing has corroborated; its time is accepted when the exporter's clock in its answer to the incarnation call agrees within the bound, or when the operating system reports its clock synchronised, and otherwise the adoption is refused as uncorroborated and nothing replicated is written | T-5 | 0 |
| C-126 | A site re-seeded while its peer holds more of the site's retired stream than the seed does; the cursor of that stream starts at what the seed holds, its fence and the replay's high-water mark are the peer's, and the gap is pulled before the site opens | I-7, I-3 | 0 |
| C-127 | One row with a derived identifier created by two incarnations of one site, a restored site creating again what its earlier incarnation created after the backup; both sites record the creation with the lower HLC | N-2, N-3, D-7 | 0 |
| C-128 | A seeded site has its exporter as a registered, enabled peer; its retention waits for that peer's acknowledgement, and the exporter's pulls from it succeed once the exporter has registered it | K-4, K-1 | 0 |
| C-129 | A wall clock set back and then put right within one boot; the guard measures from the last HLC or from the time accepted when the boot began, each plus the time elapsed, whichever puts the wall clock less far ahead, so no write is refused | T-5 | 0 |
| C-130 | A seed whose exporter is out of reach at its load, or refuses it as not registered; it opens, not degraded, and catches up once the exporter is reached and has registered it | I-6 | 0 |
| C-131 | A database put back to an earlier state without the restore tool, the peer having received more than it now holds; at the next exchange, whichever side asks, the site stops, refuses writes, is found out of reach and raises the alert | I-10 | 1A |
| C-132 | The same, and the site has since written past what the peer had received; the next exchange finds another change at the peer's position, the site stops, and nothing it wrote since is taken for the stream the peer holds | I-10 | 1A |
| C-133 | A backup taken of an instance that had gone back and written, restored with rejoin; the restore stops and does not open, whether the peer holds more or less of the stream than the backup, where the peer's current incarnation shows it | I-10 | 1A |
| C-134 | A peer deregistered, an entity purged here by retention meanwhile that the peer had restored; registering the peer again is refused with the number until it is acknowledged, and is not refused for this where nothing was purged | K-4, X-3 | 1A |
| C-135 | A backup from before the peer was registered, restored with rejoin; the peer is registered in the adoption, or when it first answers, and until then nothing is purged or pruned. Where the backup is restored isolated, its enabling is refused as deregistered, and the peer then registers the site again, the next enabling registers the peer under the fence if it adopts afresh, and otherwise the pull that brings the row of the peer's site and lifts the fence registers it. A completion or a pull that the peer's first answer stops at pruned history has registered it, but not where that answer names a later incarnation of the site; an enabling after an isolated restore that is refused at pruned history has not, and the site waits on | K-4, X-3, K-1, I-7 | 1A |
| C-136 | A site that went back, wrote, and was replaced by a seed, meeting an older instance of its peer that received what it wrote after going back; the new instance goes on, whichever side asks, takes nothing of that stream from the older one, and stops where the peer's current incarnation shows the same | I-10, I-8 | 1A |
| C-137 | An isolated restore from a backup from before the peer was registered, pointed at that peer; it purges and prunes nothing while it is open isolated, and what the peer wrote meanwhile to an entity deleted here is not lost when replication is enabled | K-4, X-3, K-1 | 1A |
| C-138 | A site that went back and wrote, restored from a backup from before it went back; the restore takes nothing it wrote since from an older instance of its peer that received it, does not open before the peer's current incarnation has reported to it, is not stopped by what that older instance has pruned of it, and then opens and goes on | I-10, I-6, I-7 | 1A |
| C-139 | A backup of a site that had gone back and written, from before it held a row of its peer's site, restored with rejoin; the restore does not open before a comparison made with that row, and stops | I-10, I-5 | 1A |
| C-140 | A lost instance's stream parted between the peer's current incarnation and an older one, the older holding what was written before the site went back or after it; the instance that replaced the lost one goes on and raises the alert that names the stream and the sequence | I-10 | 1A |
| C-141 | A peer put back to an earlier state during a restore here, what it lost having been received by nobody; the mark falls to what it now reports, and the restore opens | I-7, I-10 | 1A |
| C-142 | A site restored from a backup that holds its peer deregistered, which writes, prunes what it wrote by age, registers the peer again, acknowledging what that asks (C-165), and learns from it that it is retired; the peer, which received none of it, raises the alert of pruned history, and the alert stands while the peer needs any of it | K-1, I-7, I-8, K-4 | 1A |
| C-143 | A site seeded from its peer, the peer then put back to before the seed and writing on under the same incarnation, and both restored: the site first, whose restore takes its mark from the peer's instance that was put back, and then the peer, whose new instance holds no row of the site. The restore's first exchange with the new instance shows it that the giver of its mark is an older one, and the mark is pending; a completion takes the mark from the new instance, and the restore replays. Asked in the next exchange for its own earlier stream, the new instance says that it holds another change there, and the restore's mark of that stream falls to what the restore has received; the next completion opens it. The peer's new instance, once it holds the site's row, finds that it has gone back and stops | I-7, I-10, I-6 | 1A |
| C-144 | An older instance of the peer, which holds no row of the site, alone received what an instance of the site wrote after a backup; the site, restored from that backup, admits none of it above its fence, and once the peer's current incarnation has reported raises the alert of a parted stream, which names the peer, the stream and the first sequence above the fence | I-10, I-5, I-2 | 1A |
| C-145 | A site seeded from a peer that holds in the buffer, for a missing dependency that no instance can serve, a change of the site's own earlier stream; in replay the seed receives that stream to its mark and buffers the change as the peer does, and the peer's current incarnation names the change among those it holds waiting; the seed opens, not degraded, with its mark and its watermark as they were, and reports the change as lost history at once; the peer reports it at the bound, and both keep it in the buffer | I-7, D-10, I-10 | 1A |
| C-146 | After C-145 an instance that holds the missing dependency without a gap is reached; each site applies the dependency and then the change that waited, and the two agree | D-10, D-5, I-7 | 1A |
| C-147 | A seed kept short of a mark by a change that its exporter does not name as waiting, or that waits at the seed for clock skew or as unknown, or a seed that has not yet received a stream to its mark; it stays in replay | I-7, D-10 | 1A |
| C-148 | A restore from a backup that rejoins, kept short of its mark by a change its peer holds waiting for the same missing dependency; it does not open and is reported, and the seed that follows opens | I-7, D-10, I-6 | 1A |
| C-149 | Two sites, while apart, give one sign-in name each to a local account of its own; in both orders of the HLCs and of delivery both rows stand at both sites and the name belongs at both to the account whose register holds it with the lower HLC, whether or not that account is disabled; the other cannot be signed in to by it and is reported at both, for as long as it is enabled; once either account is renamed, each is signed in to by its own name at both. Writing the name again to the account it belongs to writes nothing, and the name stays where it was; writing it again to the other writes nothing either and is not refused. An account without a name is given one at one site while a form that gives none is saved for it at the other: that write writes nothing, and the name stands at both; and so where the credential is created without a name at one site and with one at the other, in both orders | P-10, R-2, D-8 | 1A |
| C-150 | A backup that stops just after its snapshot, and an expunge of a document the snapshot references. While only the wall clock is put past the grace period, the backup still stands and nothing is swept. Once its lease has run out and the grace period has passed on both clocks, the collector gives the backup up and sweeps the blob; the backup, resumed, is refused when it would publish its pins, is recorded as failed and leaves no pin. Where a backup has published its pins before the expunge, they hold the blob, and it is swept without the grace period once they are released | K-5, K-2, X-7 | 1A |
| C-151 | A restore that does not rejoin, of a backup with an enabled break-glass account. Setting its password at the console is refused as not adopted before the adoption; after it, it is accepted with its audit event, under the new incarnation, and so is a sign-in name, while a write that also enables the account or marks it as a break-glass one, and any other local write but the override of T-6, is refused as maintenance. The adoption holds the audit event of the reset. The site opens once every enabled break-glass account has its password set and a name that belongs to it, and not while one has none. Where the loaded rows hold the fence of a site its peer deregistered, the password and the name are refused for that cause and the site does not open; restored with `--keep-site-credentials`, it opens read-only under that fence; a restore that rejoins, at a peer that has registered the site again, opens at its mark | I-9, K-4, P-10, T-6 | 1A |
| C-152 | A site put back to an earlier state without the restore tool, before any exchange shows it. It deregisters its peer, writes until it has given the last sequence the peer had received to another change, prunes its log by age to exactly that sequence, and registers the peer again, acknowledging what that asks (C-165); the registration's audit event is the one row it then holds of the stream. At the next exchange, whichever side asks, it finds another change at its log start than the peer names, stops as gone back and raises the alert, which names the peer; the peer takes nothing of the stream from it | I-10, K-1, K-4 | 1A |
| C-153 | As C-152, but the site has written and pruned past the last sequence the peer had received. Nothing is compared below its log start; whichever side asks, the peer is served nothing across the gap and raises the alert of pruned history, which names the site and stands until either is seeded from the other. Where the site is the one seeded, from the peer, what the peer had received of it before it was put back is there again | I-10, I-7, K-1, K-4 | 1A |
| C-154 | Two sites that are up to date have each pruned every row they held of every stream, so that each stream's log start is its head. Exchanges both ways conclude nothing and raise no alert. Nor do they after one has deregistered the other and registered it again, where it pruned nothing between and the other did not ask meanwhile, which would have fenced it. Later changes are taken as before. So it is with a first seed, and with a site that has never pruned, which has no log start for a stream it has held from its first change | K-1, I-10, I-7 | 1A |
| C-155 | A site that went back and wrote is backed up before any exchange shows it, and restored with rejoin. Its peer has received more of that stream than the backup holds, and its log start of it is exactly the backup's last sequence, whether it pruned its copy to there or was seeded there. Asked for the stream from that sequence, the peer says that it holds another change there and serves nothing of it; the restore stops and does not open | I-10, K-1 | 1A |
| C-156 | The site of C-152, backed up after it registered the peer again and before the next exchange, and restored with rejoin. The backup holds the log start and the row of the peer's site; the peer's answer to the incarnation call names another change there, and the restore stops before its adoption and adopts nothing | I-10, K-1 | 1A |
| C-157 | The site of C-152, backed up after it pruned and before it registered the peer again, and restored. The restore asks nothing of the peer and opens. The new instance registers the peer, acknowledging what that asks (C-165), and stops at the next exchange, whichever side asks, by the log start of the stream it no longer writes under. Where the site had given the sequence before the last that the peer had received to another change, and pruned to there, an exchange in which the peer asks concludes nothing and completes; the instance stops when it asks itself, since its request names the change at its log start and the peer says that it holds another there. Where the backup holds no row of the peer's site the stop comes at the first exchange that begins after that row has arrived | I-10, K-1, K-4 | 1A |
| C-158 | A site prunes its own stream to its head, once its registered peer has acknowledged all of it or while it has no peer, and exports a seed before it writes again. The starting cursor of that stream names the change there, from the exporter's log start, and is the seeded site's log start. The exporter is then put back to a state from before it wrote that change, in which the seeded site is already registered, or is registered there afterwards, and gives that sequence to another change. At the next exchange, whichever side asks, it finds another change there and stops as gone back | I-10, K-1 | 1A |
| C-159 | A site that holds no row of its peer's site has answered the peer's current incarnation, and kept its report. That incarnation then deregisters the site and refuses its pull, which fences it. An older instance of the peer, which still has the site registered, answers the next pull and brings the row: the fence stands, before the row is applied and after. Where the peer's current incarnation has registered the site again and answers the pull that brings the row, the fence lifts as it does at a site that held the row | K-1, K-4, I-5 | 1A |
| C-160 | A site that holds no row of its peer's site is refused as not registered by the peer's current incarnation, whose report it has kept. An older instance of the peer, which has it registered, answers the next pull and brings the row: the alert stands. Where the peer's current incarnation answers the pull that brings the row, the alert ends as it does at a site that held the row. Where the row waited in the buffer for clock skew and the override of T-6 applies it, the alert stands until the next exchange, which decides | K-1, K-4, I-5, T-6 | 1A |
| C-161 | A restore with rejoin whose loaded rows hold no row of the peer's site, but a report the site kept of the peer's current incarnation. That incarnation answers the call of the restore, which takes its mark. An older instance of the peer, which has received less of the restored site's streams, answers the next pull and brings the row: the mark does not fall, before the row is applied or after. Where the peer's current incarnation then answers and reports less than the mark asks for, it falls. Where the older instance has also pruned a change of its own stream that the mark asks for and that the current one still serves, its answer does not stop the restore at pruned history, whether or not that pull brings the row; while only the older one answers from then on, a completion answers that the restore replays, or opens it degraded on the operator's acknowledgement | I-7, K-1, I-5, I-10 | 1A |
| C-162 | Two sites initialised apart. One registers the other, pulls, and is refused as not registered. The other, which has no peer, prunes by age the first change of its stream, which created its `Site` row, and registers the first only then. The next pull is answered and can bring no change: the alert of pruned history is raised, and the alert of the refusal stands beside it until the first site is seeded from the other. The same where the other had registered and deregistered the first before the first had received anything, and registers it again after that pruning, acknowledging what that asks (C-165): its fence stands until it is seeded, and the alert of pruned history is raised, also where it has not registered the other. That alert does not rest on the lack of the row: where the first has never registered the other and holds its row from an earlier pull, and the other deregisters it, prunes changes that it lacks and registers it again, acknowledging what that asks (C-165), all before the first pulls again, its next pull is answered and raises the alert, and it is under no fence, since no pull of it was refused | K-1, K-4, I-7 | 1A |
| C-163 | A site that shows the alert of pruned history deregisters the peer it names, which ends the alert, and registers it again. Where the alert rested on the report of the peer's current incarnation, it returns at the next exchange, whichever side asks, and not before; where it rested on what an older instance of the peer has pruned of the stream it writes under, it stands again from the registration on. That is so at a site that holds the row of the peer's site. At one that holds none it stands again from the registration on, until another report replaces that one, where it rested on what the instance that reported last, whichever that is, has pruned of the stream it writes under; where it rested on what that one has pruned of another stream, it returns at the next exchange that shows it. At one that holds the row, the alert may rest on the report of an instance that was the peer's current one when it reported, and that the site has learned since to be an older one. It then stands, while the site still needs what was pruned, until the peer's current incarnation next reports. What the older one has pruned of the stream it writes under raises it after that report too, and from a registration again on, while the site still needs any of it. What the older one says later of that stream takes the place of what it said of it before | K-4, K-1, I-7 | 1A |
| C-164 | A restored site has heard a report of its peer's current incarnation, deregisters the peer and registers it again. An older instance of the peer asks first, and has received more than the fence of a retired stream of the site whose incarnation it does not know. The site admits nothing of it and raises no alert of a parted stream until the peer's current incarnation has reported again and the older one has shown the same once more. Where the older instance shows another change at one sequence, the alert is raised at once | I-10, K-4 | 1A |
| C-165 | A site deregisters its peer, writes, and prunes its own stream by age past what the peer last acknowledged. Registering the peer again is refused with the number of changes of its own streams that it no longer holds above that acknowledgement, until the request acknowledges that number and no other, as it stands then. It is refused so whether or not the site was put back meanwhile. Where retention has purged as well, the refusal gives both numbers and the request acknowledges both. A refused registration changes nothing, the peer's row included. The same at a site that holds the row of the peer's site and was restored after that peer acknowledged 900 changes of its stream and after that stream was pruned to 1000: the stream is retired and its log start is 1000, the peer's row still gives 900, and the number is 100, not 1000. At a site that holds no row of the peer's site, though the peer has acknowledged some of what was pruned, the number counts every change of its own streams up to their log starts. It is not refused for this where nothing was pruned above what the peer acknowledged, nor at a first registration | K-4, K-1 | 1A |
| C-166 | A title, a page's text, a comment, a setting and the reason of an expunge, each with U+0000 and each with half a surrogate pair, are refused as invalid, and nothing is written, at a site on either database; so is a publication that holds one in a chunk's text or heading. A received change whose payload holds one is applied with the character replaced by U+FFFD and reported, the same on both databases: a new title of a page both sites hold, and the creation of a document, whose first version then applies too. The applied watermark passes them, and nothing waits. A title written again at its origin with a good text is the same at both sites. A received purge whose reason holds one removes its entity and is reported. A received publication that holds one is rejected and reported, and the changes after it arrive and apply. A seed with such a title loads with the character replaced, and the load names the row | R-9, D-7, D-5, D-1, G-3, X-1 | 1A |
| C-167 | A site rejects three changes of one stream by their own rules: a second write to a revision, the creation of a page it holds under other coordinates, and a publication whose chunks do not give its hash; one of them is the lowest it holds of the stream and one the last. It acknowledges the stream to its end. The origin, restored from a backup taken before them, is served all three with the rest of the stream, without a gap, judges each for itself and opens. Once acknowledged and past the minimum age they are pruned as any other. A change that was turned away because its coordinates are held under another identifier is not served on by the site that turned it away: the change that holds them is | D-5, D-7, I-7, K-1, R-9 | 1A |
| C-168 | A seeded site holds a generation whose publication catch-up replays, and the copy that arrives has a chunk whose text is not what the hash was taken of; the same with a chunk without its form and with a text that R-9 refuses. Each is rejected and reported and not skipped as a replay, and the row, its coordinates, its chunks and its vectors stay as they were. The same copy gives the same answer at a site that holds no row of the generation and at one that holds a row of its own publishing | D-7, G-3, R-9 | 1A |
| C-169 | A publication by the origin of a source is rejected at the other site for its hash. An older generation of the source goes on answering there, and a source without one is not found. The other site then publishes that generation itself, and in the other order has published it before the rejected one arrives: its row stands and the source is found by it. The origin's row stays its own, the alert of the rejection stands and names the generation, and nothing is claimed of the two rows. Once the origin publishes a newer generation both sites select it, with the same output | G-3, G-8, G-6, N-3 | 1A |
| C-170 | A seed that carries, for each of several generations, a chunk set with one fault: a page of 0, a negative token count, a null where a value must be, a text that R-9 refuses, a text that does not give the hash; each with vectors on its chunks. Each row is loaded, none of the chunks nor of the vectors is, and the load names each generation and no other, not one of a superseded source, nor one whose chunks the exporter did not hold, nor one of which every chunk is null as a whole, nor one whose output is empty and for which the seed carries no chunk. The site obtains or derives the chunks as for any generation whose chunks it lacks. A generation whose recorded output is empty is named where the seed carries a chunk for it, and not where that chunk is null as a whole; in both cases it is held as empty, no chunk is stored, and nothing is asked of the peer or derived for it. A backup whose rows have the same faults, as far as a store can hold them, is restored as it is and names none: a column of the store that takes no null has none to restore, but a location and a heading trail are kept as JSON and can hold one | G-8, G-3, G-6, I-9, R-9 | 1A |
| C-171 | Two sites, while apart, each create the model policy of one project: one restricts the project and says nothing of a default profile, the other names a default profile and says nothing of a restriction. In both orders of the HLCs and in both orders of delivery the project is restricted at both sites and has that default profile. Where the other creation says that the project is not restricted, that is a write as any other, and the higher HLC decides. A creation that gives neither value writes nothing and succeeds | R-2, N-2, R-1 | 1A |
| C-172 | Two sites, while apart, each create the credential of one local account. One gives a password and says nothing else, the other disables the account and gives no password: in both orders of the HLCs and of delivery the account is disabled at both, with that password. The same where the other marks the account as a break-glass one, and where it asks for the password to be changed: the mark and the request stand at both beside the password. A creation that gives no value, or no sign-in name and nothing else, writes nothing and succeeds | R-2, N-2, R-3 | 1A |
| C-173 | A principal of a directory is created and disabled at one site, and is created for the first time at the other, while apart, by a directory entry that is not disabled. In both orders of the HLCs and of delivery it is disabled at both, until a site that holds the row finds that the directory says otherwise and writes it | R-2, N-2, R-3 | 1A |
| C-174 | A received publication whose purge scope leaves out its source, one whose scope leaves out the page or document it gives for the source, and one whose identifier is not what its source, versions and configuration give; an embedding set whose scope leaves out its source, one whose scope leaves out the page or document it gives for the source, one whose identifier is not what its generation and space give, and one that names another generation than its source, versions and configuration give; a publication that gives another page or document than its source has, and names that one in its scope; and an embedding set that does the same; each of the sets also where it would otherwise wait for its generation. Each is rejected and reported, stores nothing, and lets the applied watermark pass; the changes after it apply. Where the page or document the source has was purged at the receiving site before a change that gives another one arrives, nothing there shows the fault: the change waits for its source, and an expunge of the source at that site ends the wait, makes the change a stub, lets the applied watermark pass and leaves nothing of its payload in the log. A publication and a set with a null where a value must be, or with a member the build does not know, wait as unknown (D-9) | D-7, D-4, D-9, D-10, X-5, X-7, X-9, N-2 | 1A |
| C-175 | A page is expunged at a site. A publication of one of its revisions and an embedding set of the same revision then arrive, each with a purge scope that names the revision and not the page. Each is rejected and reported, and neither waits for the revision, which the purge took; the applied watermark passes them, nothing is reported as lost history, and a restore that must replay them opens. The same where each was held for clock skew, or as unknown, when the page was expunged, and is then judged again | D-7, D-4, D-2, X-5, X-9 | 1A |
| C-176 | At a site, a page's creation and its later purge wait as unknown, and a revision of the page waits for the creation, in a stream whose site is the lower, such as that of a retired incarnation of the site itself. The build is upgraded, and one handshake releases all three. The revision is judged after the creation and before the purge: it is recorded as applied, and the purge then removes it and records the removal, as when the same changes come in a batch. The same where the revision's site is the higher, so that its own turn would come after the purge's. A second purge, of another page, that this build still does not know bounds nothing and goes on waiting | X-4, D-5, D-9, X-5 | 1A |
| C-177 | The history of C-176, and the site stops after the first part of the judging. The page and its revision are there, the purge still waits, the applied watermark stands below it, and the site issues no purge of its own by retention. The next exchange applies the purge, and nothing released before the stop is judged again | X-4, D-5, T-4, X-3 | 1A |
| C-178 | A creation and two purges of one origin, deferred for skew, are released before a batch of that stream, which itself brings a purge. The creation is committed first, with what waited for it; then each purge has a transaction of its own, the batch's included, with what waited only for the entity it puts in the purge set, and nothing else released before the batch shares it. A failure at the second purge leaves the creation and the first purge applied, the second purge deferred, and the batch not received | X-4, D-5, T-4 | 1A |
| C-179 | The override is run for an origin of which a creation, a purge and a later creation are deferred for skew, and the site stops after the transaction that writes its audit event. The event stands, stamped above all three, with the alert that the override was run; nothing was refused; and the next exchange passes all three without a second override, the purge in a transaction of its own. Without the stop the same is done at once. Where the store fails in a part after the first, the answer says that the changes were accepted and how many are still deferred | T-6, X-4, T-4 | 1A |
| C-180 | Two streams have a change deferred for skew, that of the lower site stamped 100 seconds ahead of the wall clock and that of the higher 50 seconds ahead. At one handshake the second passes the check and moves the clock to within the bound of the first. The first stays deferred, with the later changes of its stream, whether the second was applied or then waited for something else, and also where a released purge lay between the two; the next judging for skew passes it. The same within one batch that a purge cuts in parts: a change just beyond the bound is deferred, the wall clock moves between the parts, and the purge and what follows it are deferred with it | D-5, T-4, T-3 | 1A |
| C-181 | Three changes of one stream wait, in this order: X, a new title of a page, for another page, which Y creates; Y, for a document; and W, a later title of the first page, for the same document. No origin gives a title or a page's creation such a dependency, so the three are forged. The document's creation Z is of a stream whose site is the higher, and waits as unknown. The build is upgraded, and one handshake releases them: Z, then Y and W, then X, which waited for Y. X is recorded as superseded, and the title is W's. The same where origins write it all, in the order Y, X, W: Y creates a page in a project, X moves another page into the project and beneath that one, W moves it into the same project once more, with no parent, which names the project again (a change of the parent alone would name nothing and would not wait), and Z creates the project. X waited for the project too, and is still judged after Y and W, and recorded as superseded | D-5, D-7 | 1A |
| C-182 | A restore that rejoins adopts while its peer is out of reach, and is interrupted before it opens, its mark pending; no enabled break-glass account has to be given a password or a name. The peer deregisters the site and is in reach again, and the restore is completed. Its call is refused as deregistered, and its mark stays pending. With the operator's acknowledgement it opens degraded, refuses every write as read-only for that cause, and the alert stands; once the peer has registered it again and an exchange completes, the fence and the alert are gone. Without the acknowledgement it answers that it is replaying, with no refusal, and the override, run for a change deferred for skew, is refused for that cause; once the peer has registered it again, a completion whose call is answered takes the mark, which the audit event of that registration puts above what the site holds: it goes on replaying, and the override is refused for that cause still. The next completed exchange lifts the fence, and once the mark is reached a completion opens the site, which writes. Where instead the peer was put back, without the restore tool, to a state from before it deregistered the site, in which it holds nothing that the restore lacks, and has written nothing since, the answered completion of such a restore with nothing deferred finds its mark reached and opens the site: the alert is gone, and every write is refused for that cause until an exchange completes | K-4, I-6, K-2, T-6 | 1A |
| C-183 | A site is restored isolated, and the peer that its rows hold deregisters it. The call of its enabling is refused as deregistered: it stays open isolated, refuses every write as read-only for that cause, and the alert stands, whichever instance of the peer refuses. Once the peer has registered it again, an enabling that is answered ends the alert and leaves the fence: where the site is enabled, with a fresh adoption or without, until an exchange completes; where it is refused at pruned history, for as long as it stays isolated, and it may be enabled again. An enabling that is refused at its fresh adoption changes neither. Where the rows hold instead the alert of a refusal as not registered, and the peer has registered the site since, an enabling that the peer's current incarnation answers ends that alert, also where it is refused at pruned history | K-4, K-2, I-7, I-9 | 1A |
| C-184 | The buffer of a site holds, in the order of one stream, the purge of a page, which waits as unknown, an embedding set of another page, which waits for its generation, and the purge of a third page, unknown as well. The site retires the set's space, and its build is upgraded: neither judges the set. One handshake releases the purges. Stopped once the first purge is applied, the set and the second purge wait still; stopped once the set is discarded, at step 3 of D-4, the second purge waits still; the next exchange goes on from there. Where a purge of the set's own page waits as unknown in another stream, which comes earlier in the order, the set has its turn after it and is a recorded no-op; in one stream no site writes a set for a page it has purged. A set whose source a later revision supersedes, which a batch brings, waits until its turn in the next exchange and is then discarded, at step 4; one that waits for chunks that the site fetches from its peer is judged in the transaction that stores them. A site that derives once more a generation whose chunks it holds judges no set by it. Where the build that reads the purges can no longer read the set, the set has its turn between them all the same, and waits as unknown from then on, and the second purge is applied after that, in a transaction of its own | D-5, D-4, D-9, X-4, X-2, G-8 | 1A |
| C-185 | A restore that rejoins has its adoption refused as uncorroborated at its load, whose call the peer has refused as deregistered; no enabled break-glass account has to be given a password or a name. A backup is taken of it before it adopts. The peer is then out of reach and the operating system reports the clock synchronised: completed with the operator's acknowledgement, the restore opens degraded under the fence, and the alert stands; the backup, restored isolated with the peer out of reach, opens under both as well. Where the loaded rows held the fence and the alert already and the peer, which has registered the site again, answers the load's call, the adoption being refused all the same, the fence stands in both and the alert in neither | K-4, T-5, I-9, I-6 | 1A |
| C-186 | In each of three histories a restore that rejoins has adopted while its peer was out of reach, and its mark is pending; no enabled break-glass account has to be given a password or a name. In the first two the peer deregisters the site after that; in the third it had done so before the backup was taken. In the first the restore has learned in its replay, before the site is deregistered, that a later restore of its site has retired it. Its completion, refused as deregistered, answers as before that it replays and is retired; a backup of it, restored isolated with the peer out of reach, opens under the fence with the alert. Once the peer has registered the site again and answered a completion, it is retired still, also where that answer names a yet later incarnation of the site, which the restore learns of only at its next exchange; and a backup of it, restored in the same way, opens under the fence without the alert. In the second the restore is of a backup of an instance that had gone back and had written since at least as far as the peer had received. Its completion is refused in the same way; the next one, which the peer answers after registering the site again, stops it as gone back: the alert of the refusal is gone, that of an instance that has gone back stands, and it refuses writes for that; a backup of it, restored in the same way, opens under the fence without the alert. In the third the peer has registered the site again since the restore adopted, and holds a later incarnation of it, of which the restore has not heard; the loaded rows held the fence and the alert, the operator has acknowledged a degraded opening, and the restore's wall clock has jumped ahead past the bound since it adopted. The completion that the peer answers says that the restore replays, with the refusal for the clock, and does not open it; a backup of it, restored in the same way with its clock right, opens under the fence without the alert. Once the clock is put right the next completion adopts afresh. Where that completion reaches nobody instead, the restore opens degraded on the operator's acknowledgement, under the fence; and where the peer had never deregistered the site, so that no fence stands, it writes once its clock is right, is retired at its next exchange with the peer, and the peer holds what it wrote once it has pulled from it after that. Where a pull has told it first that it is retired, it adopts nothing and stays retired | K-4, I-5, I-6, I-8, I-10, K-2, T-5 | 1A |
| C-187 | A site is refused as not registered, its database is copied while that alert stands, and its peer then registers it and receives what it writes. The database is put back to the copy, without the restore tool, and the alert stands again. At the next exchange, whichever side asks, the site stops as gone back: the alert of the refusal is gone and that of an instance that has gone back stands. So it is too where the refusal was as deregistered, the peer having registered the site again, completed an exchange with it and received what it wrote before the database is put back; a backup of the stopped site, restored isolated with the peer out of reach, then opens under the fence without the alert. After either refusal it is the same where an older instance of the peer, which still runs and has received what the site wrote, shows it. An enabling of a site open isolated that its peer refuses as not registered changes nothing: the site stays open isolated and writes, and shows no alert of that refusal where its loaded rows held none. Where an earlier enabling was refused as deregistered, and the peer was then put back to a state from before it first registered the site, the fence and the alert of the first refusal stand after the second | K-4, I-10, K-2, I-6 | 1A |
| C-188 | The origin site of a source publishes a generation and embeds it in a space. It is restored isolated from a backup taken before, or restored and opened degraded with its peer out of reach, and publishes and embeds the same again under its new incarnation, with a higher HLC. With the same output both sites end with the coordinates of the first publication, and a site to which both sets come, and which discards neither, with the vectors of the first, in either order of arrival. With another output the first publication wins at both sites, its text replaces the other, and at each site that has met both the alert of two outputs names the source. Where the other site had received the first publication and not its set, and embedded that text itself, its set, reaching the restored origin before the first publication does, is discarded there at step 7 of D-4; once that publication has arrived, the reconciler supplies the vectors there | G-3, G-4, D-4, N-2, N-3, G-7 | 1A |
| C-189 | One site creates a row with a derived identifier twice, under two incarnations, as in C-127. The other site holds one of the two creations without its change when the other creation arrives: from a seed; from a backup of a site so seeded; or with the change pruned. Whichever of the two it holds, and whichever has the lower HLC, it ends with the coordinates of the creation with the lower HLC, and with what follows that creation where the two differ in it: the output of a generation, the kind of a principal | N-2, N-3, D-7, K-1 | 1A |
| C-190 | Two sites hold a message that drew on a page and cites it, and the log of each holds a second write to that message: at one it stands in the site's own stream, the other received it and rejected it. The page is expunged at the second. At both sites the payload of the second write is then in the redacted form, with no content and no quoted text, as that of the message's creation is, and the message is redacted; at the second the rejection and its report stand. The first site, restored from a backup that holds the message and not the second write, is served it in that form before the purge reaches it, without a gap, and rejects it; its message stays whole until the purge arrives. A second write that arrives after the expunge is stored redacted and rejected; one that waits for clock skew when the page is expunged is redacted while it waits, and rejected once it is judged again. Where the page is purged by retention instead, the second write loses its quoted text and keeps its content; a site that is served it so before that purge reaches it shows it as a change that came whole, and as blanked once it holds the purge. Where the message cites a second page, which is purged after the first, by retention or by an expunge, the later purge takes out of the second write and of the creation what it would take out if it were the only one, and what the first took out stays out. A site that holds the message whole and no expunge rejects a second creation of it that comes redacted and at other coordinates: the message stays whole, the change is pruned as any other, and nothing is reported of it but the rejection | X-7, X-5, X-2, R-5, D-5, D-7, D-10, K-1 | 1A |
| C-191 | Two sites publish the same generation, while apart, with chunks that differ in their token counts alone. In both orders of arrival both sites end with the publisher, the coordinates and the token counts of the publication by the source's origin, no alert of two outputs is raised, and, where only the other site has embedded the generation, its vectors stay. A site that then derives the generation once more, with token counts of its own, keeps those it holds | G-3, G-8, N-3, D-7 | 1A |
| C-192 | The peer of a site was restored after the site's backup was taken, and has written since; its older instance still runs. The backup, which holds the row of the peer's site, is restored with rejoin while the peer is out of reach, and the operator has acknowledged no degraded opening. The peer's current incarnation answers a completion, which adopts nothing and takes its mark from that answer. The older instance answers the next pull. The mark does not fall, and the next completion answers that the restore replays; once the restore has pulled what the current incarnation holds, a completion opens it. The same where the backup is restored isolated, the peer out of reach then too, and the current incarnation answers the call of its enabling. The first history is the same with the operator's acknowledgement, where the current incarnation answers the call of the load: after the older instance's answer the next completion answers that the restore replays, and does not open it degraded | I-5, I-6, I-7, I-10 | 1A |
| C-193 | The peer of a site was restored after the site's backup was taken, and has written since; its older instance still runs. The backup, which holds the row of the peer's site, is restored with rejoin while the peer is out of reach. In each of three histories the restore pulls all that the older instance holds, has had a report of the newer one, and lacks what the newer one wrote; the next completion does not open it: it answers that the restore replays, or opens it degraded on the operator's acknowledgement. In the first the newer instance answers a handshake alone, and the older one the pull and the completion. In the second the newer one answers a completion and names a later incarnation of the site, the fresh adoption is refused for the clock, the clock is put right, and the older one answers the pull and the next completion. In the third the older one answers a completion first, which takes the mark from it, and the pull; the newer one then answers a handshake alone and is out of reach again. In the first and the third, where the restore replays, once a pull has brought what the newer one holds, a completion that it answers opens the restore. The mark is pending again as well where the backup holds no row of the peer's site, the older one answers a completion, the newer one then a handshake alone, and the older one the pull that brings the row: it is pending once the row is applied. The newer one then answers another handshake alone and is out of reach again, and the next completion does not open the restore. Where instead the backup was taken after the site had learned of the newer instance, and the older one alone answers the call of the load, that answer gives no mark. Once the newer one has answered a handshake alone and the restore has pulled all that the older one holds, the next completion does not open it. Such a backup restored isolated stays open isolated, with nothing changed, at an enabling that the older one alone answers. The third history is the same where its backup is restored isolated and the older one answers the enabling; there the completion that the newer one does not answer says that the restore replays, also where the operator's acknowledgement was given with the load | I-6, I-5, I-7, I-10, K-1 | 1A |
| C-194 | A restore that rejoins has adopted while its peer was out of reach, and its mark is pending. The peer has pruned a change that the restore lacks, and holds what the restore could still take: a later change of another stream, a chunk set that the restore wants, or both. The first pull that the peer answers stops the restore at pruned history in its handshake. That pull answers as completed, and brings neither the change nor the chunk set; the next one finds the peer out of reach | I-9, I-7, G-8 | 1A |
| C-195 | A site that has registered no peer is backed up, writes a change and exports a seed, from which its peer is seeded. It is then put back to that backup without the restore tool, gives the sequence of that change to another one, and prunes its log by age to exactly that sequence. It registers the peer, for the first time, which asks nothing. At the next exchange, whichever side asks, it finds another change at its log start than the peer names, stops as gone back and raises the alert, which names the peer; the peer takes nothing of the stream from it | I-10, K-1, K-4 | 1A |
| C-196 | A site pulls from its peer, which has deregistered it, while an administrator of the site deregisters that peer. What then holds follows from whether that deregistration was accepted. Refused, it was refused as read-only: the site is fenced, the alert of the peer's refusal stands, and the peer is still registered. Accepted, the site writes and no alert of a refusal stands; it registers the peer again and still writes; and only its next pull, refused as deregistered, fences it, with the alert. In both, once the peer has registered the site again and a pull from it completes, the site writes | K-4, K-2 | 1A |
| C-197 | The peer of a site holds changes of the stream the site writes under and no row of the site, since the site had pruned the change that created it before the peer received any, and was restored after that, so that its new stream reaches the peer; the peer shows the alert of pruned history. The site is put back without the restore tool to before the last change the peer received, and gives that sequence to another one. At the next exchange, whichever side asks, it stops as gone back and raises the alert, which names the peer; so it does where it has written nothing since. A backup of the site that gave the sequence to another change, taken before that exchange and holding the row of the peer's site, is restored with rejoin: the peer's answer to the incarnation call names another change there, and the restore stops before its adoption. Where the peer had received one change more of that stream than such a backup holds, the restore opens, takes none of it, and raises the alert that names the peer, the stream and the first sequence it lacks; the same where the backup is a sound one and the site was not put back. That alert ends once the peer has been seeded from the site and has reported | I-10, I-7 | 1A |
| C-198 | The peer of a site was restored from a backup from before it had received anything of the site, and its older instance, which holds the site's row, still runs. The peer's current incarnation cannot receive that row, whose change the site has pruned; it receives the stream the site writes under, since the site was restored after that pruning. A sound backup of the site is taken; the site then writes a change that the current incarnation receives, is put back without the restore tool, and gives that sequence to another change, which the older instance alone receives. The site is restored from the sound backup. Once the peer's current incarnation has reported, the restore takes nothing of that stream from the older instance, is stopped by no later exchange with either, and goes on; the alert of C-197 for changes it lacks stands | I-10, I-7 | 1A |
| C-199 | A restore that rejoins has taken its mark from the peer's current incarnation, which had received more of the site's retired stream than the backup holds. Before the restore has pulled it the peer is put back without the restore tool to a state in which it has the site registered and holds no row of it and no change of that stream; of what it lost of its own, nobody had received anything. With the peer's next report the mark of that stream falls to what the restore has received, and the next completion opens it | I-7, I-10 | 1A |
| C-200 | A site holds in the buffer a change that waits for a missing dependency, and has deregistered its peer, which holds what is missing. A backup of it is restored with rejoin. It asks nothing of the peer, opens, not degraded, keeps the change in the buffer and reports it as lost history at once. The same where the backup is restored isolated and its replication is then enabled. The site registers the peer again and pulls: what was missing is applied, then the change that waited, and the report ends. Where the change waits for clock skew or as unknown instead, the restore opens too, with the alert of that and no report of lost history, and the first exchange after the registration judges it | K-4, I-7, D-10 | 1A |
