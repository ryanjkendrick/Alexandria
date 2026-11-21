# Twelfth Design Review, 2026-11-21

An independent review of the changes between commits `d84da87` and `c5cf165`: deletion and expunge
of conversations ([ADR-0019](../decisions/ADR-0019-conversation-deletion.md), rule X-8 in
[convergence-rules.md](../convergence-rules.md#purge)). The reviewer was asked for concrete
counterexamples to convergence in every delivery order, to test the general change the round made
to rule X-2, to enumerate every place a message's text can live and check each was covered, and to
examine the privacy claims, the scale of the purge set and the fairness of the options.

Its verdict: the purge converges in every order tried (purge before creation, seeds taken before,
during and after, an expunge for a principal run at both sites during a partition), and removing
citation rows is consistent with the rules on derived data. One finding is high, ten are medium
and six low. All were accepted, one of them with the smaller of the two fixes the reviewer
offered. The rule count stays at 69.

## High

| Finding | Disposition |
|---------|-------------|
| **No rule covered a local write to a conversation after its purge.** The owner asks a question at one site and, in another tab, deletes the conversation. The purge is applied while the answer is being generated; when the stream ends, the site stores the question, the answer and the citations into a conversation that X-8 has already removed. Nothing ever removes them, and at the other site the same change is a no-op, so the sites diverge and the deleted text stays. | Rule **X-2** now holds a local write to the same rule as a replicated one: the handler checks the purge set in the transaction that would write, and refuses. Rule **X-8** adds that applying a conversation purge cancels the generations in flight for it. The usage of a cancelled generation is still recorded. A case is in the table. |

## Medium

| Finding | Disposition |
|---------|-------------|
| **A late message could buffer for ever** and be reported as lost history: its question, named as a dependency, was removed with the conversation and is in no purge row. | X-2: every change names its owning entity (`Change.OwnerEntityId`), and **the purge check comes before the dependency check**. D-1 says so too. Citations are written in the same change as their message. |
| **What a site does when it receives a stub was undefined**, and the X-2 change made stubs travel between origins: a restored site could meet a stubbed message before the purge that caused it. | X-2 states what a stub keeps (identifier, coordinates, HLC, entity type, entity, owning entity, operation, and the graph fields of X-6) and that **a stub is a recorded no-op at every site that receives it**, with the reason that makes this safe: the purge set is never pruned, so the purge follows. |
| **"Discards changes buffered for it" could be read as deleting the site's copy of a peer's change**, leaving a gap in a stream the site must still be able to replay. | X-8: a buffered change becomes a stub and leaves the buffer. |
| **Text that survived and that the record did not mention**: seed exports already written, deleted bytes in the database file, archived database logs, the engine's in-memory cache of earlier prompts (larger than the "last prompt per slot" the record described), engine logs, and session state persisted by Blazor. | Four are closed by configuration: SQLite runs with secure delete on and a PostgreSQL purge is followed by a vacuum; the engine's cache of earlier prompts is turned off; the engine logs no prompt text and writes no log file; a conversation view keeps no message text in persisted session state and reloads on resume. Two are disclosed and reported like backups: seed exports this site wrote, and archived logs where point-in-time recovery is on. A marker-string test covers rows, change payloads, buffers, later seeds, logs and the SQLite file. |
| **Every owner delete became a permanent record about the user**, kept longer than the queries the conversation held: an administrative audit event, and a purge row naming the actor. | An owner's delete is an **activity** audit event and expires with the others. `PurgedEntity.ActorId` is empty for the reason `OwnerDelete`. An administrator's expunge stays administrative and named. |
| **`UsageRecord` was said to be untraceable to a conversation**, yet it joined to the audit log by principal and time and added the size of each prompt. | The claim is withdrawn. The record is now **hourly**, per principal, profile, instance and kind, and the documents say plainly that it is a per-principal history and that an hour's figures can usually be attributed with the audit log beside it. |
| **A conversation arriving after an expunge for a principal was "reported", by nothing.** The same gap existed for an owner's "delete all" during a partition. | Each such request is an audit event carrying the principal, an HLC and its limits. A conversation of that principal that exists, was created before the request and falls within its limits is **flagged** at both sites, to administrators and, after a "delete all", to the owner. The flag is a query over replicated rows. Nothing is purged without a new request. The reviewer's alternative, a replicated per-owner mark that purges by creation time, was **not adopted**: it is a second way to be purged beside the purge set and would require every message change to carry its conversation's owner and creation time. ADR-0019 records it as an option. |
| **No token scope was defined for deletion**, so a leaked token with any assistant scope could delete everything, irreversibly. | A delete needs a signed-in session. No personal access token can delete a conversation in version 1. |
| **A release without X-8 would accept a conversation's purge and remove only the row**, and nothing would re-run it after the upgrade. | Rule **D-9**: a `Purge` of an entity type whose removal the receiver does not implement in full is unknown, and is buffered whole. |
| **Two concurrent purges of one entity left different records at the two sites** (an owner's delete and an administrator's expunge, or "delete all" at both). | Rule **X-1**: the purge set is keyed by entity and the row with the lowest `PurgedHlc` is kept at both. |

## Low

Addressed: the expunge for a principal takes a **principal identifier**, prints the name it
resolved and asks for confirmation, and a person with two principals needs it run for each; the
**size of a purge row** is restated as on the order of a hundred bytes with its index, without
tying the estimate to the concurrent-user ceiling, and the sizing table gains rows for
conversations and the purge set; ADR-0019 gains the **options it had not considered** (a tombstone
with a short age, which is the route to an undo, and a key per conversation that is destroyed,
which is the only route to backups), and its first option no longer presents ninety days as
inherent; a conversation under **assistant review** is removed by its owner's delete like any
other; X-8 names the change-log rows it turns into stubs, the conversation's own among them, since
those carry the title; "an administrator never sees a title or text" is stated as **through the
application**, with custody of backups, exports and the database named separately.

## Stale text and cases

The case "nothing of it is stored" is corrected, since late changes are stored, as stubs. The case
that asserted a later arrival "is reported" now names the flag. Six cases are added: a purge
applied during a generation; an answer whose question was never received; a stub met before its
purge; a late change for a purged page that names a blob; a purge the receiver cannot apply in
full; and one conversation purged for two reasons at two sites. A stub names no blob, which
settles a tension the reviewer found between X-2, K-5 and X-7 that predates this round: a late
change for an expunged revision no longer keeps that revision's blob alive for the log's
retention period. The permissions document's description of what administrators see is brought up
to date.

Pruning a conversation's purge row once every peer has acknowledged it, which the reviewer was
asked to consider, was confirmed unsound: an older backup or a seed on removable media would bring
the conversation back with nothing left to remove it.

## External claims

The reviewer read llama.cpp's server documentation and Microsoft's page on Blazor server-side
state. From the first: slot saving to disk is off unless a path is given; the server keeps a cache
of earlier prompts in memory, several gigabytes by default, and saves idle slots into it; the slot
inspection endpoint is on by default; and there are options for verbosity and a log file. From the
second: circuit state persistence is on by default, kept in server memory for a period and, for a
paused circuit, in the browser, and only members marked for persistence are kept.

Unverified, and confirmed against the bundled builds in phase 2 before any document relies on
them:

- the names of the options that turn off the engine's cache of earlier prompts and its disk
  cache, and that no prompt is held anywhere else in the engine's memory;
- what the engine logs at the verbosity chosen;
- that SQLite's secure delete, with the write-ahead log in use, leaves no deleted content in the
  database files, and what a vacuum leaves on PostgreSQL;
- the behaviour of persisted session state on resume in .NET 11.

Still unverified from earlier rounds: the lists at the end of the
[tenth](2026-11-20-tenth-review.md) and [eleventh](2026-11-21-eleventh-review.md) reviews.
