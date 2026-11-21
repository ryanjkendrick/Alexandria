# Fourteenth Design Review, 2026-11-21

An independent review of the changes between commits `c143b77` and `f1add00`: the fixes made after
the [thirteenth review](2026-11-21-thirteenth-review.md). The reviewer was asked to audit every
disposition of that review, to break the purge rules as they now stand (the purge scope table of
X-9, the merge of the purge row, redaction as a state, the lock that makes a write atomic with a
purge, the removal version, stubs), to check the storage and logging claims against the primary
documentation of SQLite, PostgreSQL and llama.cpp, and to find restatements of the purge rules
elsewhere that now disagree with them.

Its verdict: of the thirteenth review's four high findings, two are fully addressed and two
partly; the merge of the purge row is commutative, associative and idempotent; the scope table
agrees with the rules around it, including for content orphaned by a project's purge; and the seed
path is sound. One finding is high, eleven medium and ten low, most of them in the lock mechanism
the thirteenth round introduced and in claims about files and logs. All were accepted. The rule
count stays at 70.

## High

| Finding | Disposition |
|---------|-------------|
| **Replicated changes did not take the purge lock.** X-2 made the check and the write atomic for a local write only. With an administrator expunging a page at the moment the same site's applier applied an incoming revision of it, the applier checked the purge set, the expunge removed the page's rows and stubbed its changes without seeing the applier's uncommitted row, and the applier then committed: a revision and a full change payload of a purged page, kept for good at one site. | Rule **X-2**: every write that is not itself a purge, local or replicated, is atomic with a purge of any entity in its scope. The replication document's mechanism has the applier take the same lock as a local handler. A case races a replicated revision against a local expunge. |

## Medium

| Finding | Disposition |
|---------|-------------|
| **The lock named the wrong entities.** A purge's own scope is empty, so read literally it locked nothing, and "root" was undefined. | The root is defined as the page, document, project or conversation at the top of a scope. Writers lock the root of each entity in their scope, shared; the application of a purge locks the root of the entity it purges, exclusive. |
| **No isolation level was stated**, and under a snapshot taken before the wait a writer misses a purge that committed meanwhile. | Writers and the applier run at read committed and read the purge set in a statement issued after the lock is granted. |
| **What a refused writer rolls back was not said**, so a publication refused late could leave chunk rows of purged text. | The lock is taken at the start of the transaction, before any domain row is written; a refusal rolls the transaction back; a job records its outcome in a transaction of its own. A purge waits for at most one publication transaction. |
| **A page purge racing an expunge of one of its revisions left different stub rows** at the two sites. | Rule **X-6**: a stub row exists only while its page or document is not purged. X-5 removes stub rows with the rest. |
| **Expunging a project did not make the purges of its pages expunges**, so the messages that drew on them might not be redacted. | Rule **X-4**: when a project's purge is an expunge, so is the purge of each page and document it names. The rule also states that a page moved out of the project at the other site meanwhile was named and is purged at both. |
| **A redacted message's change could still carry the quoted passages** of the expunged source. | Rule **X-7**: the redacted form removes the content and the quoted text of its citations. Rule **X-5**: when a cited source is purged for any reason, the payload of a change that carries the citation loses the quoted text too. |
| **While a purge was buffered as unknown, a change depending on its entity was reported as lost history**, and the origin's stubs took effect before the purge did. | Rule **D-10**: such a change is reported with the buffered purge. Rule **D-9** acknowledges that the entity's other changes may fall silent first and says what a newer receiver does with a lower removal version. |
| **"Administrators are not shown that a user deleted their conversations" was contradicted by the audit log.** | Narrowed: the dashboard does not put it in front of them; the audit log, which they can read, records it as an activity event. |
| **Audit events outlive a purge, and nothing said what their details hold.** | Audit details hold identifiers and enumerated values, never a title, a file name or content; the reason typed for an expunge is the one free text and is kept. In the security document, the data model, rule X-9 and the limits of an expunge. |
| **The "recommended PostgreSQL settings" were listed nowhere**, and PostgreSQL logs the text of failing statements by default. | The settings are listed in the security document as prerequisites; the server's log is named among what a purge does not reach. |
| **Purging a large project in one transaction could exhaust PostgreSQL's lock table.** | Each purge is applied in its own transaction (X-4); locks are taken in key order and a deadlock is retried. |

## Low

Addressed: X-1 says how the purge row's coordinates and stub fields merge; the data model's stub
field list gains the graph fields, and its "rows are immutable" names the two exceptions; the
scope table gains the profile access restriction, and X-7 says a redaction is a derived state and
not a change; the retention job "does not issue" a purge for a purged entity, where the text said
it was refused; the SQLite claims are corrected (the full-text index needs its own secure-delete
option, the truncating checkpoint is retried while a reader blocks it, and truncation releases
blocks without overwriting them); a purge emits a `SourcePurged` index event so that an in-memory
index drops the vectors at once; the logs rule covers titles and file names, jobs and temporary
files, and keeps search text out of paths and query strings; the advisory lock uses a namespace
apart from the start-up lock; ADR-0019's "not in version 1" no longer contradicts X-7 on
redaction; and the flag for later arrivals states that it compares HLCs, so a conversation created
within the clock-skew bound can fall on either side, and that a dismissal is kept in the owner's
site-local profile.

## Stale text and cases

ADR-0016 and ADR-0004 cite X-1 to X-9, and ADR-0016's restatement of the no-op rule is marked as
the decision first taken, with a pointer to the purge scope. The case "no referring row is
touched" is corrected to agree with N-5 as amended. Six cases are added: a replicated revision
against a local expunge; a page purge against a revision's expunge; a project expunge; a change
waiting on a purge buffered as unknown; a page orphaned by its project's purge; and a cited source
purged by retention.

## External claims

Verified by the reviewer on the primary pages: SQLite's secure delete covers ordinary tables only,
its truncating checkpoint blocks on readers and reports busy, the write-ahead log is not truncated
after a checkpoint unless its size limit says so, and the full-text index has its own
secure-delete option from version 3.42; PostgreSQL logs bind values with statements unless
limited, logs the text of failing statements by default, takes a repeatable-read snapshot at the
first statement and a read-committed one per statement, and gives advisory locks a 64-bit key or
two 32-bit keys from a pool sized by its lock settings; llama.cpp's server has the cache, slot
save, verbosity and log-file options named, and an option that writes prompts to a directory.

Unverified, and confirmed in phases 0 and 1:

- that a terse error verbosity keeps row values out of PostgreSQL's log, and whether constraint
  errors print them otherwise;
- that PostgreSQL's deadlock detection covers advisory locks, and the cost of a shared lock per
  write;
- what llama.cpp logs at the verbosity chosen;
- the version of SQLite the data provider bundles, and so whether the full-text index's
  secure-delete option is available;
- what ASP.NET Core and the tracing exporter log of request paths and query strings by default.

Still unverified from earlier rounds: the lists at the end of the
[tenth](2026-11-20-tenth-review.md), [eleventh](2026-11-21-eleventh-review.md),
[twelfth](2026-11-21-twelfth-review.md) and [thirteenth](2026-11-21-thirteenth-review.md)
reviews.
