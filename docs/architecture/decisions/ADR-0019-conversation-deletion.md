# ADR-0019: A conversation is deleted by purge, at once

**Status:** Accepted
**Date:** 2026-11-21 (revised the same day after the twelfth to fifteenth reviews)

## Context

Nothing in the design removed a conversation. A page or document can be deleted, purged by
retention and expunged ([ADR-0016](ADR-0016-replicated-purge.md)); a conversation could only grow.
The eleventh review made the gap matter:

- General chat ([ADR-0018](ADR-0018-general-chat.md)) is where a user pastes text to have it
  reworded. That text is in a message, at both sites, for good.
- An expunge finds messages through their recorded sources (rule X-7). A pasted paragraph has no
  recorded source, in either kind of conversation, so expunging the document it came from leaves
  the copy in the conversation.
- Administrators do not read conversations
  ([identity-and-permissions.md](../identity-and-permissions.md#conversation-privacy)), so they
  cannot go looking for such text, and the owner, who knows where it is, had no way to remove it.

## Options considered

1. **Delete as pages are deleted**: a delete record, a tombstone the owner can restore, and a
   purge by retention after the peer has acknowledged and 90 days have passed. Familiar, and it
   gives an undo. It keeps the text the owner wanted gone for three months, and brings the whole
   liveness machinery (delete records, restore registers, delete conflicts) to an entity that has
   no revision graph and one writer.
2. **Option 1 with a short age.** The 90 days protect late edits by other people, which a
   conversation does not have, so a tombstone could be purged a day after the peer acknowledged
   it. This gives an undo for that day. It still needs the delete and restore registers, a
   retention job for conversations, and a purge that waits for the peer, so a partition keeps the
   text at the deleting site for as long as it lasts.
3. **Delete as a removed value on a kept row** (rule R-3): mark the conversation deleted and hide
   it. The text stays in the database, the change log, every seed and every backup. This is not
   deletion.
4. **Delete is a purge**, final when issued, replicated through the purge set like every other
   purge. No undo and no waiting.
5. **Option 4 with a short local delay**, during which the owner can cancel before the purge is
   issued. An undo without replicated state, at the cost of a pending-delete state at one site
   that the other does not know about.
6. **A per-owner mark** for "delete all": one replicated register per owner meaning "every
   conversation this owner created up to this time is purged". It catches conversations that
   arrive later from the other site and costs one record per owner. It is a second way for an
   entity to be purged beside the purge set, and every message change would have to carry its
   conversation's owner and creation time for a site to judge a message whose conversation it no
   longer holds.
7. **Encrypt each conversation under its own key and destroy the key.** The only option that
   reaches backups and seed media. It needs a key store that replicates and is backed up apart
   from the data, and a restore that cannot find a key loses the conversation.

## Decision

Option 4. Option 2 is the route to an undo and option 7 the route to reaching backups, should
either be needed; neither is in version 1.

### What a delete is

A conversation has **no tombstone state**. Its owner's delete is a `Purge` of the conversation
(rule X-8 in [convergence-rules.md](../convergence-rules.md#purge)), recorded in the purge set
with the reason `OwnerDelete`. It is final when issued and at every site that applies it. It waits
for no acknowledgement and no age, compares no clock and reads no projection, so it stays
available while the two sites run different rule versions.

The UI asks for confirmation and says that the deletion cannot be undone. A delete needs a
signed-in session: **no personal access token can delete a conversation in version 1**, so a
leaked token cannot delete one.

### What it removes

- the conversation row, with its title and scope;
- every message of the conversation, and every citation of those messages, with their quoted
  text. Citations are written in the same change as their message;
- the payloads of the change-log rows of the conversation, its messages and their citations,
  which become stubs, so that no peer and no seed is sent the text again. The purge's own
  change is the exception: it keeps its payload, which holds no text, so that a restored site
  can replay it;
- changes buffered for the conversation, which become stubs too.

Nothing is kept as a stub row. A revision keeps a stub because other revisions hang from it in a
graph; nothing hangs from a message.

### A write that is under way

A purge can arrive while its conversation is in use: the owner deletes it in one tab while
another, at either site, is waiting for an answer.

- **A local write to a purged conversation is refused.** The handler checks the purge set in the
  transaction that would store the message, so an answer that finishes after the purge was
  applied stores nothing. No purge can commit between that check and the write (rule X-2).
- **Applying a conversation purge cancels the generations in flight for it** at that site. The
  usage of a cancelled generation is still recorded.
- A conversation view that is open shows that the conversation was deleted.

### Messages written at the other site

A message that arrives for a purged conversation is a recorded no-op, and its change is stored
without its payload. So if the owner deletes a conversation at one site and, before the purge
arrives, sends a message in it at the other, the message is removed at both sites, whichever
change arrives first. Delete wins. The owner is one person and asked for the deletion; there is no
second author whose work is lost.

### Expunge by an administrator

A System Administrator may expunge a conversation without reading it:

- **by its identifier**, which the owner can read from the conversation's address and report;
- **for a principal**, named by principal identifier (the command prints the name it resolved and
  asks for confirmation): every conversation that principal owns, optionally limited to one kind
  or to those with a message in a given period. The command lists what it will remove by
  identifier, kind, dates and message count, never by title or text. A person whose directory
  identity changed has two principals, and the command is run for each.

It is the purge above with the reason `Expunge`, it carries a reason in words and it is an
administrative audit event. The owner is not told by the system that an administrator removed a
conversation; the reason is in the audit log.

### "All of them", and what arrives later

"Delete all my conversations" and the expunge for a principal issue **one purge for each
conversation the site holds**. A purge names what it removes (rule X-4), so a conversation that
is at the other site and has not arrived yet is not removed.

Each such request is recorded as an audit event carrying the principal, the HLC of the request and
any limits. A conversation of that principal that exists, whose creation HLC
(`Conversation.CreatedHlc`) is below the request's, and that falls within the limits, is
**flagged**:

- **after an administrator's expunge**, to administrators on the dashboard, by identifier, for a
  further expunge. The event is administrative and is kept, so both sites flag the same
  conversations. An administrator may dismiss a flag, for a conversation legitimately created
  inside the clock-skew bound for instance; the dismissal is an audit event, so it clears the flag
  at both sites;
- **after an owner's "delete all", to the owner only**, in the conversation list. The dashboard
  does not put it in front of administrators. The audit log, which System Administrators can
  read, does record the request, as an activity event like every other use of the assistant.
  Each site removes activity events on its own schedule, so the notice can end at one site
  before the other; and the owner may dismiss it, which is remembered in their site-local
  profile.

The comparison is by HLC, so a conversation created within the clock-skew bound of the request
can fall on either side of it.

Nothing is purged without a new request.

### What it does not remove

The owner is told, when deleting, that copies may remain in backups and exports until those
expire. The inventory is an administrator's: it is in the report of an expunge and on the
dashboard, for this site's backups and exports; the peer's are on the peer's.

- **The purge record**: the conversation's identifier, the reason, the time and the coordinates
  of the purge. It is never pruned, and it is what makes the deletion final. For an owner's
  delete neither the record nor the change that carried it says who deleted; for an expunge both
  name the administrator.
- **Audit events.** The log already records that the user asked the assistant, the kind, the
  scope, the profile and the sources cited, never the text. An owner's delete is itself an
  **activity** event and expires with the others; an expunge is an administrative event and is
  kept. Audit details hold identifiers, never a title or text; the reason typed for an expunge
  is the one free text, and it is kept as written.
- **Backups and seed exports made before the deletion.** Both are immutable. The operator prunes
  or destroys them. Restoring such a backup brings the conversation back until replay re-applies
  the purge.
- **PostgreSQL's own files.** A deleted row stays in its table's file as dead space until the
  space is reused, and in the write-ahead log until those segments are recycled. The vacuum that
  follows a purge makes the space reusable; it does not overwrite it. A standby or a log archive
  holds the row for as long as it is kept. Alexandria does not manage an archive enabled for
  point-in-time recovery and cannot report what is in it.
- **The database server's log**, where the operator has turned on statement logging with
  parameter values, or where an error message quotes a row. It is the operator's, and no purge
  reaches it.
- **Memory, and what the operating system does with it.** The engine keeps a prompt in the slot
  that served it until the slot is used again, and a disconnected session stays in the web
  process's memory until Blazor releases it. Swap, hibernation files and crash dumps can hold
  either. They are the operator's to configure.
- **Anything already copied out** of the application.

### What is closed by configuration or by rule

- **SQLite's files.** SQLite runs with secure delete on, set on every connection because the setting
  is per connection, so freed content in its tables is overwritten, and the full-text index is
  created with its own secure-delete option, which the pragma does not cover. A purge is followed by
  a checkpoint that truncates the write-ahead log, retried while a reader or another process blocks
  it, with the log's size limit set to zero. Truncation releases the log's blocks to the file
  system; it does not overwrite them.
- **The engine's cache.** The host starts the engine with no on-disk prompt cache or slot save
  path, and with its in-memory cache of earlier prompts turned off. The cache would only pay with
  conversation affinity, which is deferred.
- **Logs.** The engine runs at a verbosity that does not log prompt text, writes no log file of
  its own and is given no directory to log prompts to, and the host does not keep the engine's
  output. The web process, the worker and the host never write message text, questions, search
  text, document text, titles or file names to a log or a trace; they write identifiers. The
  PostgreSQL settings that keep such text out of the server's log are listed in
  [security.md](../security.md#auditing).
- **Jobs and temporary files.** A job carries identifiers, never text, and no temporary file
  holds message text.
- **Session state.** A conversation view keeps no message text in the state Blazor persists for
  a paused or disconnected session. On resume it reloads from the database, so a deleted
  conversation does not reappear on screen.

The engine's options and defaults, what each verbosity logs, SQLite's behaviour and Blazor's
persistence were read from their documentation by the twelfth and thirteenth reviews and are
confirmed against the bundled builds in phase 2.

### What an administrator may see

Through the application, for each conversation: its identifier, owner, kind, creation time, time
of the last message and message count. The audit log already holds as much. Titles are derived
from what was asked and are treated as content: the application never shows an administrator
one. Whoever holds a backup, a seed export or the database itself holds the text; that is a
matter of custody, not of the application's permissions.

### Usage figures

Capacity planning must not change when users tidy up, so usage is not read from message rows.
Each site keeps a site-local `UsageRecord` **per hour, principal, profile, instance and kind**:
the number of answers completed and cancelled, the tokens in and out, and the latency of
completed answers as a total, a maximum and counts in fixed ranges, from which percentiles are
estimated. A cancelled generation counts its tokens and is left out of the latency figures. The
record holds no conversation or message identifier.

It is not anonymous. It is a history of each principal's use by the hour, and read beside the
audit log, which records each query with its conversation, an hour's figures can usually be
attributed to the conversations active in that hour. It is kept as long as activity audit events
are.

### Tests named by this record

- A conversation deleted at one site while a message is sent in it at the other, in both orders
  of arrival: it is gone at both, and the late message's change is stored without a payload.
- A purge applied while the site is generating an answer in the conversation: the generation is
  cancelled, nothing is stored, and usage is recorded.
- A restored site that receives the purge before the conversation and its messages holds no row
  of it.
- **A marker string**, sent as a question and then deleted, is found afterwards in no row, no
  change payload, no buffered change, no seed taken later, no log or trace of the web process,
  the worker, the host or the engine and, on SQLite, nowhere in the database file, its
  write-ahead log or its journal.
- A session paused with a conversation open and resumed after the conversation was deleted shows
  no message.
- Usage figures for the period are the same before and after a deletion.
- The administrator's listing and the expunge command show no title and no text.
- After an expunge for a principal, a conversation of that principal arriving from the peer is
  flagged to administrators at both sites and not purged; after an owner's "delete all" it is
  flagged to the owner and to no administrator.
- A site restored from a backup taken before a deletion, replaying its peer's copy of the
  purge, removes the conversation.
- A personal access token cannot delete a conversation.

## Not in version 1

- **An undo** (option 2).
- **Reaching backups and seed media** (option 7).
- **Deleting a single message, or redacting one at its owner's request.** History is built from
  turns, so removing one message is a different operation from removing a conversation, with
  its own rule to write. An expunge already redacts the messages that drew on its source (rule
  X-7), and the history rule leaves those out.
- **Retention by age**, which would purge conversations nobody has touched for a configured
  period. It needs a condition that no site holds a newer message the purging site has not seen,
  which the owner's own delete does not need.
- **Telling the owner** that an administrator removed a conversation.
- **Deletion through the API.**

## Consequences

- A user can remove what they pasted, at both sites, without asking anyone and without waiting.
- There is no way back from a mistaken delete except a backup, and a backup restores a whole
  site, not one conversation.
- A message sent at the other site during a partition can be lost to a delete made here. That is
  the intended outcome.
- A conversation under assistant review, a later-phase feature, is removed by its owner's delete
  like any other. Review does not hold a conversation against its owner.
- The purge set gains one row for every deleted conversation, for the life of the deployment.
  With its index a row is on the order of a hundred bytes, so a hundred thousand deleted
  conversations cost some tens of megabytes, in the database and in every seed.
- The text remains in older backups and seed exports until they are pruned, and on PostgreSQL
  in the database's own files and any log archive until that space is reused or expires. A site
  restored alone from such a backup has the conversation again until it rejoins a peer that
  holds the purge, or for good if it has no peer.
- The usage record is a new per-principal history that administrators can read in aggregate.
- An administrator can remove a user's conversations without the user's consent. It is audited,
  with a reason, and it cannot be done quietly. An administrator who expunges their own
  conversations leaves the same record.
