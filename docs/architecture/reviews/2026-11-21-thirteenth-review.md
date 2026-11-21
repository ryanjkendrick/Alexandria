# Thirteenth Design Review, 2026-11-21

An independent review of the changes between commits `c5cf165` and `c143b77`: the fixes made after
the [twelfth review](2026-11-21-twelfth-review.md). The reviewer was asked to audit every
disposition of that review against the documents, to break the rewritten rule X-2, which the
twelfth round had widened from conversations to every purged entity, to check the claims about
where deleted text can remain against the primary documentation of SQLite, PostgreSQL, llama.cpp
and Blazor, and to find stale text and cases that exercise nothing.

Its verdict: the conversation-specific fixes hold, but the widening of X-2 had three defects that
could leave a site holding purged content for good, and a fourth that let an expunge's effects
differ between sites. Four findings are high, eight medium and five low. All were accepted. Of the
twelfth review's dispositions it found two fully addressed, nine partly and one ineffective. The
rule count rises from 69 to 70.

## High

| Finding | Disposition |
|---------|-------------|
| **The rules could be read as turning the `Purge` change itself into a stub.** A purge's entity is the purged entity, so "the change-log rows of the entity become stubs" covered the purge's own row, and "a stub is a no-op at every receiver" then made it inert. A site restored from an older backup, replaying its own retired stream from its peer, received an empty purge and kept the content for ever, which also made "the purge follows" false. | Rule **X-2**: a `Purge` is never a no-op and never becomes a stub; its change keeps its payload for as long as the row is in the log. X-5 and X-8 except the purge's own row. A purge of an entity already purged is merged (X-1). A case replays the purge to a restored site. |
| **The purge check looked one level up.** A generation's or an embedding set's owner is a revision, and purging a page puts only the page in the purge set. Derived data in flight for a revision of a purged page passed the check, found its source absent and buffered for ever, keeping its vector blob alive and raising a false report of lost history. | New rule **X-9: every change has a purge scope**, the set of purgeable entities it belongs to, carried on the change (`Change.PurgeScope`) and given in a table for every kind of change. A revision's scope is itself and its page; derived data's is the source and the source's page or document. X-2 tests the whole scope, and D-4's first step names the page or document as well as the source. |
| **Changes already buffered when a page or document was purged were never cleared.** Only X-8 turned buffered changes into stubs. A revision waiting for a parent when its page was purged waited for ever, held the applied watermark, and with it acknowledgement, log pruning and retention. | The sentence moves to **X-5** and so covers every purge: a buffered change with the entity in its purge scope becomes a stub and leaves the buffer. |
| **An expunge's extra effects were skipped where another purge of the entity had arrived first.** With retention purging a page at one site while an administrator expunged it at the other, one site redacted the messages that drew on it and the other did not, and both could record the reason as retention. A message arriving later that drew on an expunged source was never redacted, and the payload of a redacted message's change still held the text. | Rule **X-1**: the purge row's fields merge in every order, and `Expunged` is true once any purge of the entity was an expunge. Rule **X-7**: its effects hold whenever that flag is set, whichever purge came first; redaction applies to a message whenever it arrives; and the payload of a redacted message's change is replaced by the redacted form. So that a message or citation can be judged after its source's rows are gone, each prompt source and each citation records the page or document the source belongs to. X-5 makes a citation's blank quoted text a state, not an event. |

## Medium

| Finding | Disposition |
|---------|-------------|
| **"A local write is refused" did not say where in the transaction**, so a purge could commit between the check and the write, and what any writer but the assistant does on refusal was undefined. | X-2 requires the check and the write to be atomic with respect to a purge, and says a refusal is an outcome, not a failure. The replication document gives the mechanism (a transaction-scoped lock on each root entity in the scope, taken by writers and by the application of a purge) and the behaviour of the editor, ingestion and embedding jobs, the assistant, the retention job and the API. Creating content in a purged project is refused by ordinary validation; orphaning is for content that arrives by replication. |
| **A receiver could not tell that it did not implement a purge in full**, since an older release knows the operation and the entity type. | Rule **D-9**: a `Purge` carries the removal version its origin implements for the entity type, and a receiver that implements a lower one treats it as an unknown operation. Rule **D-10** no longer reports a change buffered as unknown or for clock skew as lost history. |
| **"Owning entity" was undefined for several entity types**, and one reading made an audit event about a purged entity a no-op at one site only. | Replaced by the purge scope table of X-9, which gives audit events, purges and other rows that are never removed an empty scope, and a label assignment the entity it labels. |
| **A stub could not be told from a change that legitimately has no payload.** | `Change.IsStub`. X-2 says a stub is marked as one. |
| **The flag for later arrivals could not be computed**: a conversation had no creation HLC, the owner's dismissal had nowhere to live, and the two sites stop flagging at different times after an owner's request. | `Conversation.CreatedHlc`. After an administrator's expunge the flag rests on an administrative event, kept at both sites. After an owner's "delete all" the notice is the owner's only, may end at one site before the other, and its dismissal is remembered at that site; ADR-0019 says so, and the case names the administrator's expunge. |
| **An owner's delete was less private than claimed**: the security document still kept purges indefinitely, the change that carried the purge named the owner, and administrators were shown the flag after a user's "delete all". | The security document separates purges by retention and expunges (administrative) from an owner's deletion (activity). `ActorId` is empty on that purge's change as well as on its row. Administrators are not shown the owner's flag. `PurgedEntity` lists its origin coordinates. |
| **"Closed by configuration" overclaimed for the database.** A PostgreSQL vacuum marks space reusable and does not overwrite it, and the row remains in the write-ahead log, standbys and archives. SQLite's secure delete does not scrub the write-ahead log file. | PostgreSQL moves to "what it does not remove", in ADR-0019, the data model and the backup document. For SQLite a purge is followed by a checkpoint that truncates the write-ahead log, secure deletion is set for the full-text index as well, and the marker test covers the log and journal files. |
| **Archived database logs could not be "reported with the backups"**, since the archive is the operator's and unknown to the application. | Stated as the operator's responsibility; no report is promised. |

## Low

Addressed: the list of places text can live gains the database server's log, the web process's
and worker's logs and traces, the host's capture of engine output, jobs and temporary files
(closed by a rule that logs, traces and jobs carry identifiers and never content, now in the
security document) and disconnected sessions, swap, hibernation files and crash dumps (disclosed
as the operator's to configure); "a leaked token cannot destroy anything" is narrowed to what is
true; the usage record counts cancelled generations apart, leaves them out of latency and holds
latency counts in fixed ranges for percentiles; the deletion report is an administrator's and
covers this site, while the owner is told in general terms; rule N-5 no longer says a purge
changes no referring row, and names the two changes it makes.

## Stale text and cases

"Three limits" in the backup document introduces more than three; the change-log table in the
replication document gains the purge scope, the stub marker and the empty actor; X-1 no longer
says that no HLC comparison applies beside a rule that compares HLCs, and says instead that
membership alone decides whether an entity is purged.

The case table's last block is rewritten, twenty rows in all. New or corrected cases: a purge
replayed to a restored site after its entity's other changes were stubbed; derived data for a
revision of a purged page; a revision buffered when its page is purged; an audit event and a label
assignment arriving after a purge; a schema check over the scope table and stub markers; retention
racing an expunge; a redacted message arriving late; an editor and an embedding job refused; a
writer raced against a purge; a purge with a removal version the receiver lacks; and the two
changes a purge makes to referring rows.

## External claims

Verified by the reviewer against the primary pages: SQLite's secure delete overwrites deleted
content in the database file, the write-ahead log file is reused and not truncated unless
limited, and full-text shadow tables may keep traces; PostgreSQL's vacuum marks space for reuse
and does not overwrite it, and keeps a row version another transaction may still see; llama.cpp's
server keeps an in-memory prompt cache by default that an option disables, saves no slot to disk
unless given a path, and has options for verbosity and a log file; Blazor persists circuit state
by default, in server memory or a cache and, for a paused circuit, in the browser, and only for
members marked for it.

Unverified, and confirmed against the bundled builds in phase 2:

- what llama.cpp logs at the verbosity chosen;
- how SQLite's online backup interacts with the write-ahead log, and that a truncating checkpoint
  with secure delete leaves no purged content in any of its files, the full-text index included;
- PostgreSQL's behaviour for out-of-line storage, the write-ahead log and replication slots,
  which the page the reviewer read does not state;
- that an advisory lock per root entity gives the atomicity X-2 requires at an acceptable cost;
- how long Blazor holds a disconnected session in memory in .NET 11.

Still unverified from earlier rounds: the lists at the end of the
[tenth](2026-11-20-tenth-review.md), [eleventh](2026-11-21-eleventh-review.md) and
[twelfth](2026-11-21-twelfth-review.md) reviews.
