# ADR-0019: A conversation is deleted by purge, at once

**Status:** Accepted
**Date:** 2026-11-21 (revised the same day after the twelfth review)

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
leaked token cannot destroy anything.

### What it removes

- the conversation row, with its title and scope;
- every message of the conversation, and every citation of those messages, with their quoted
  text. Citations are written in the same change as their message;
- the payloads of the change-log rows of the conversation, its messages and their citations,
  which become stubs, so that no peer and no seed is sent the text again;
- changes buffered for the conversation, which become stubs too.

Nothing is kept as a stub row. A revision keeps a stub because other revisions hang from it in a
graph; nothing hangs from a message.

### A write that is under way

A purge can arrive while its conversation is in use: the owner deletes it in one tab while
another, at either site, is waiting for an answer.

- **A local write to a purged conversation is refused.** The handler checks the purge set in the
  transaction that would store the message, so an answer that finishes after the purge was
  applied stores nothing.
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

Each such request is recorded as an audit event carrying the principal, the time of the request
as an HLC, and any limits. From then on, at either site, a conversation of that principal that
exists, was created before the request and falls within its limits is **flagged**: to
administrators on the dashboard, by identifier, for a further expunge; and to the owner, in the
conversation list, after a "delete all". The flag is a query over replicated rows, so both sites
show the same thing for as long as both hold the event. Nothing is purged without a new request, and the owner may dismiss the
notice.

### What it does not remove

Stated to the person deleting, not left to be discovered:

- **The purge record**: the conversation's identifier, the reason and the time. It is never
  pruned, and it is what makes the deletion final. For an owner's delete it does not record who
  deleted; for an expunge it records the administrator.
- **Audit events.** The log already records that the user asked the assistant, the kind, the
  scope, the profile and the sources cited, never the text. An owner's delete is itself an
  **activity** event and expires with the others; an expunge is an administrative event and is
  kept.
- **Backups and seed exports made before the deletion.** Both are immutable. The deletion's
  report lists the backups in the pool and the seed exports this site wrote that still hold the
  conversation; the operator prunes or destroys them. Restoring such a backup brings the
  conversation back until replay re-applies the purge.
- **Archived database logs**, where point-in-time recovery is enabled for PostgreSQL, until the
  archive window has passed. They are reported with the backups.
- **Anything already copied out** of the application.

### What is closed by configuration

- **Deleted bytes in the database file.** SQLite runs with secure delete on, so freed content is
  overwritten. On PostgreSQL the purge is followed by a vacuum of the tables it touched.
- **The engine's memory.** The host starts the engine with no on-disk prompt cache or slot save
  path, and with its in-memory cache of earlier prompts turned off, so a prompt lives only in the
  slot that served it until that slot is used again, and never outlives the engine process. The
  cache would only pay with conversation affinity, which is deferred.
- **Engine and host logs.** The engine runs at a verbosity that does not log prompt text and
  writes no log file of its own.
- **Session state.** A conversation view keeps no message text in the state Blazor persists for
  a paused or disconnected session. On resume it reloads from the database, so a deleted
  conversation does not reappear on screen.

The option names, the engine's default cache and what each verbosity logs were read from
llama.cpp's and Microsoft's documentation by the twelfth review and are confirmed against the
bundled builds in phase 2.

### What an administrator may see

Through the application, for each conversation: its identifier, owner, kind, creation time, time
of the last message and message count. The audit log already holds as much. Titles are derived
from what was asked and are treated as content: the application never shows an administrator
one. Whoever holds a backup, a seed export or the database itself holds the text; that is a
matter of custody, not of the application's permissions.

### Usage figures

Capacity planning must not change when users tidy up, so usage is not read from message rows.
Each site keeps a site-local `UsageRecord` **per hour, principal, profile, instance and kind**:
the number of answers, the tokens in and out, and the total and longest latency. It holds no
conversation or message identifier.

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
  change payload, no buffered change, no seed taken later, no engine or host log and, on SQLite,
  nowhere in the database file.
- A session paused with a conversation open and resumed after the conversation was deleted shows
  no message.
- Usage figures for the period are the same before and after a deletion.
- The administrator's listing and the expunge command show no title and no text.
- After an expunge for a principal, a conversation of that principal arriving from the peer is
  flagged at both sites and not purged.
- A personal access token cannot delete a conversation.

## Not in version 1

- **An undo** (option 2).
- **Reaching backups and seed media** (option 7).
- **Deleting or redacting a single message.** History is built from turns, so removing one
  message is a different operation from removing a conversation, with its own rule to write.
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
- The text remains in older backups, seed exports and archived database logs until they are
  pruned. A site restored alone from such a backup has the conversation again until it rejoins a
  peer that holds the purge, or for good if it has no peer.
- The usage record is a new per-principal history that administrators can read in aggregate.
- An administrator can remove a user's conversations without the user's consent. It is audited,
  with a reason, and it cannot be done quietly. An administrator who expunges their own
  conversations leaves the same record.
