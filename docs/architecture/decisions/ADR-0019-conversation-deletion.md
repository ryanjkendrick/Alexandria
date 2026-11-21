# ADR-0019: A conversation is deleted by purge, at once

**Status:** Accepted
**Date:** 2026-11-21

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
   gives an undo. It also keeps the text the owner wanted gone for three months, and brings the
   whole liveness machinery (delete records, restore registers, delete conflicts) to an entity
   that has no revision graph and one writer.
2. **Delete as a removed value on a kept row** (rule R-3): mark the conversation deleted and hide
   it. The text stays in the database, the change log, every seed and every backup. This is not
   deletion.
3. **Delete is a purge**, final when issued, replicated through the purge set like every other
   purge. No undo and no waiting.
4. **Option 3 with a short local delay**, during which the owner can cancel before the purge is
   issued. An undo without replicated state, at the cost of a pending-delete state at one site
   that the other does not know about.

## Decision

Option 3.

### What a delete is

A conversation has **no tombstone state**. Its owner's delete is a `Purge` of the conversation
(rule X-8 in [convergence-rules.md](../convergence-rules.md#purge)), recorded in the purge set
with the reason `OwnerDelete`. It is final when issued and at every site that applies it. It waits
for no acknowledgement and no age, compares no clock and reads no projection, so it stays
available while the two sites run different rule versions.

The UI asks for confirmation and says that the deletion cannot be undone. "Delete all my
conversations" issues one purge for each conversation the site holds.

### What it removes

- the conversation row, with its title and scope;
- every message of the conversation, and every citation of those messages, with their quoted
  text;
- the payloads of the change-log rows that carried them, which are replaced by stubs, so that no
  peer and no seed is sent the text again;
- changes buffered for the conversation, and the token counts cached for its messages.

Nothing is kept as a stub row. A revision keeps a stub because other revisions hang from it in a
graph; nothing hangs from a message.

### What it does not remove

- **The purge record itself**: the conversation's identifier, the actor, the reason and the time.
  It is a few dozen bytes, it is never pruned, and it is what makes the deletion final.
- **Audit events.** The log already records that the user asked the assistant, the kind, the
  scope, the profile and the sources cited, never the text. Those events stay for their retention
  period, and the deletion adds one.
- **Usage figures.** Capacity planning must not change when users tidy up, so usage is no longer
  read from message rows. Each site writes a site-local `UsageRecord` when it generates an answer
  (time, principal, profile, instance, kind, token counts, latency) with no conversation or
  message identifier, kept for a configurable period.
- **Backups taken before the deletion**, as for any purge: they are immutable, they still hold
  the conversation until they are pruned, and restoring one brings it back only until replay
  re-applies the purge.
- **Anything already copied out** of the application.

### Messages written at the other site

A message that arrives for a purged conversation is a recorded no-op, and its change is stored
without its payload. So if the owner deletes a conversation at one site and, before the purge
arrives, sends a message in it at the other, the message is removed at both sites, whichever
change arrives first. Delete wins. The owner is one person and asked for the deletion; there is no
second author whose work is lost.

### Expunge by an administrator

A System Administrator may expunge a conversation without reading it:

- **by its identifier**, which the owner can read from the conversation's address and report;
- **for a principal**, every conversation that principal owns, optionally limited to one kind or
  to those with a message in a given period. The command lists what it will remove by identifier,
  kind, dates and message count, never by title or text, and asks for confirmation.

It is the purge above with the reason `Expunge`, it carries a reason in words and it is an
administrative audit event. An expunge names what it removes (rule X-4): a conversation that
reaches the site from its peer after the command ran was not named and is not removed, so the
report says whether replication was up to date, and the command is run again if it was not.

The owner is not told by the system that an administrator removed a conversation; the reason is
in the audit log.

### What an administrator may see

For each conversation: its identifier, owner, kind, creation time, time of the last message and
message count. The audit log already holds as much. Titles are derived from what was asked and
are treated as content: an administrator never sees one.

### Tests named by this record

- A conversation deleted at one site while a message is sent in it at the other, in both orders
  of arrival: it is gone at both, and the late message's change is stored without a payload.
- A restored site that receives the purge before the conversation and its messages ends with
  nothing.
- After a deletion, no row, change payload, buffered change or seed holds the conversation's
  text.
- Usage figures for the period are the same before and after a deletion.
- The administrator's listing and the expunge command show no title and no text.
- An expunge for a principal removes the conversations the site holds and reports one that
  arrives afterwards.

## Not in version 1

- **An undo.** Option 4 is the way to add one.
- **Deleting or redacting a single message.** History is built from turns, so removing one
  message is a different operation from removing a conversation, with its own rule to write.
- **Retention by age**, which would purge conversations nobody has touched for a configured
  period. It needs a condition that no site holds a newer message the purging site has not seen,
  which the owner's own delete does not need.
- **Telling the owner** that an administrator removed a conversation.

## Consequences

- A user can remove what they pasted, at both sites, without asking anyone and without waiting.
- There is no way back from a mistaken delete except a backup, and a backup restores a whole
  site, not one conversation.
- A message sent at the other site during a partition can be lost to a delete made here. That is
  the intended outcome.
- The purge set gains one row for every deleted conversation, for the life of the deployment. A
  site whose five hundred users each delete a thousand conversations holds half a million rows of
  a few dozen bytes.
- The text remains in older backups until they are pruned, as with every purge. A site restored
  alone from such a backup has the conversation again until it rejoins a peer that holds the
  purge, or for good if it has no peer.
- An inference host may keep the last prompt sent to a slot in memory until that slot is used
  again. The host starts the engine with no on-disk prompt cache, so nothing of a prompt outlives
  the engine process; the option that ensures this is confirmed against the bundled build in
  phase 2.
- An administrator can remove a user's conversations without the user's consent. It is audited,
  with a reason, and it cannot be done quietly.
