# ADR-0018: General chat is a separate kind of conversation, offered per site

**Status:** Accepted
**Date:** 2026-11-21 (revised the same day after the eleventh review)

## Context

The assistant is grounded and cited: every message runs retrieval, and the system prompt tells the
model to answer only from the retrieved passages and to say when they do not hold the answer
([ai-assistant.md](../ai-assistant.md#prompting)). A question the documents do not cover, such as
"explain this error", "reword this paragraph" or "write a regular expression for these part
numbers", therefore gets "the documents do not contain this".

On an air-gapped network there is no other model to turn to, and the hardware that could answer is
already running. Grounding protects something real, though: an answer with citations can be
checked against its sources, and an answer from a model's recollection cannot.

## Options considered

1. **Documents only.** Nothing changes. Every answer stays checkable, and questions outside the
   corpus go unanswered.
2. **Loosen the prompt**, so the model falls back on its own knowledge when the passages fall
   short. No switch to explain, but a reader can no longer tell which sentences rest on a source,
   and every answer loses the property that made it checkable.
3. **A switch on each message** within one conversation. A grounded answer then follows ungrounded
   turns and is conditioned on them, and the conversation as a whole is neither kind. The history
   rule keeps it safe, but it is hard to explain and hard to audit.
4. **A separate kind of conversation**, fixed when it is created, which a site offers only if its
   administrator says so, on any chat profile the administrator lists.
5. **Option 4, on verified local profiles only.** An external model server cannot be listed.
6. **Option 5 with no history**: each general question stands alone. This removes trimming, the
   continuation at the other site and most of the load, and it removes the follow-up question,
   which is most of what a chat is for.

## Decision

Option 5. Option 4 was accepted first and narrowed by review: see "Verified local profiles only".

### Two kinds of conversation

`Conversation.Kind` is `Documents` (the default) or `General`. It is set when the conversation is
created and never changes. "Ask about this page" always starts a documents conversation.

A general conversation's scope is **the empty set because of its kind, whatever `ProjectScope`
holds**. The empty set never means "all accessible", which is a value of its own. The rule is
applied where the scope is read and not where a change is applied, so nothing a peer sends can
alter it.

A message in a general conversation:

- runs **no retrieval**: no full-text search, no vector search, no query rewriting, no reranking,
  and the question is not embedded;
- is answered from a prompt of general system instructions, the conversation's history and the
  question. The instructions tell the model that it cannot see Alexandria's documents in this
  conversation, that it must not present anything as quoted from them, and that questions about
  stored content belong in a documents conversation;
- has **no citations**, so its answer contains no links at all. Every other rendering rule is
  unchanged: image syntax is shown as text, nothing is loaded, and no link is built from
  model-written text;
- carries a fixed label, "General answer, not drawn from your documents", on the answer and on
  the conversation in the list. The label comes from `Kind`, never from the model's output. Text
  copied out of the application carries no label.

### Offered per site, off by default

A **site setting**, `GeneralChatProfileIds`, lists the chat profiles the site offers for general
chat. It is **empty by default**, and an empty list means the site offers none: the option to
start one is not shown, and the web process refuses one in the UI and through its API. Only a
System Administrator changes the list, and each change is an administrative audit event.

A profile is offered for general chat only while **all** of these hold. They are checked when the
list is used, not only when it is written:

- it is in the list;
- it is a chat profile, built-in, with a verified identity, and not retired;
- it is served at this site by an approved, healthy instance;
- it is not withheld from the user by `ModelProfileAccess`.

Project model policies are not consulted, because no project's stored text is retrieved.

The list is a site setting and not a replicated one because it is a fact about one site (rule R-7
in [convergence-rules.md](../convergence-rules.md#registers-and-sets)): the two sites may have
different hardware, serve different profiles and have different capacity to spare. Being
site-local, it is written by one site only and is not a replicated collection, so rule R-8 does
not apply to it.

### Verified local profiles only

An unverified external profile cannot be listed in version 1.

In a documents conversation a user's words reach such a profile only after some project's Admin
has added it to that project's allow-list, because a profile can be chosen only when a project in
scope allows it. A site-wide list would remove that step with one edit, and nothing would appear
on any project's dashboard. General chat is also where a user pastes a paragraph to have it
reworded, so "the user's own words" cannot be assumed to be typed questions: a member of a
restricted project could paste its text into a conversation with a server the project forbids.

With the restriction, every listed profile runs on the site's own approved hosts, which already
receive that project's passages.

### Who may use it

Any signed-in user from whom the profile is not withheld, with or without project memberships. A
personal access token reaches general chat only when it was issued with a scope for it, which no
token has by default. An administrator who wants to limit general chat to a group restricts the
listed profile, which restricts it for document questions as well.

### Keeping the list true

- **Retirement.** When a profile is retired, each site removes it from its own list as it applies
  the change, and records the removal. Reversing the retirement therefore never brings general
  chat back by itself.
- **Restore.** A restore empties the list with the rest of the site-local security state, and
  removals from the list are replicated audit events that a restored site re-applies from its
  peer's stream ([backup-and-disaster-recovery.md](../backup-and-disaster-recovery.md)). A profile
  an administrator removed does not return with an old backup, except where the restore keeps
  the site's credentials and the removal had not yet reached the peer.
- **Partition.** A System Administrator whose role was revoked at the other site can change this
  site's list until the revocation arrives, as with any permission revoked during a partition.
  The change stands and is in the audit log.

### History

The history rule of the retrieval pipeline is **not skipped**. It runs against the empty scope, so
a message that carries any prompt source is excluded. No message written in a general conversation
has one of its own, and the rule is what keeps a sourced message out whatever arrives by
replication.

History is built from complete turns and trimmed as in a documents conversation
([ai-assistant.md](../ai-assistant.md#retrieval-pipeline)); with no passages to make room for, it
may use all the room the question and the answer leave.

### Load

General chat is its own **priority class**, below document questions, on the same slots of the
same chat instances. The router dispatches a general request only when no document question that
could itself be dispatched is waiting for that profile; a question held back by its own
principal's in-flight cap does not hold general chat back. The per-principal caps count both
classes together.

Two things follow, and the record does not hide them:

- **General chat can starve.** Under sustained document load a general request waits, with its
  position and the reason shown, and times out like any other request.
- **A document question can wait behind general answers** for as long as one answer of the
  maximum length takes to generate, because a stream that has started is not interrupted. The
  per-principal caps do not shorten this: several users can hold every slot between them. Where a
  profile has **one slot** at a site, as the large profile of the Size layout does, one general
  answer holds back every document question for that profile. The admin screen warns when such a
  profile is listed.

### At the other site

General conversations replicate like any other. Where a site offers no general profile the user
may use, a general conversation can be read but not continued, and the composer says "General
chat is not offered at this site". A site that lists nothing therefore still shows general
conversations begun at its peer.

The composer proposes a conversation's last profile only when this site offers it for general
chat. Otherwise the user chooses, and is told that the conversation was last answered by a model
this site does not offer. `LastModelProfileId` is written only when a message is sent, so opening
a conversation at each site in turn writes nothing.

### Audit and review

The audit log records that a user sent a general message, the kind and the profile, not the text.
Usage records include the kind, so an administrator can see what general chat costs. A general
conversation belongs to no project and is never open to assistant review.

### Tests named by this record

- A general message makes no call to search, embedding, rewriting or reranking.
- A message carrying a prompt source, placed in a general conversation, is excluded from the
  prompt; so is every message after it.
- A general conversation whose `ProjectScope` register holds "all accessible" still has an empty
  scope.
- With an empty list, starting a general conversation and sending a general message are refused,
  in the UI and through the API; a token without the scope is refused with a full list.
- An external, retired or non-chat profile placed in the list is not offered.
- Retiring a listed profile removes it from the list; reversing the retirement does not restore
  it. A restore empties the list.
- `Kind` cannot be changed.
- A document question held back by its principal's cap does not hold back a general request; one
  that can be dispatched goes first.
- Opening a general conversation at a site that does not offer its last profile writes nothing
  and proposes no profile.

## Not in version 1

- Mixing the two kinds in one conversation, or converting one into the other.
- Attaching a file to a general conversation. Content is asked about where it is stored and
  permission-checked.
- External profiles for general chat. If they are added, the addition needs something a project's
  Admins can see and refuse.
- A permission for general chat separate from profile access. Whether two profiles may share one
  model identity, which would give a general-only profile, is not defined, so this record does
  not recommend it.
- A slot kept back for document questions. If measurement in phase 2 shows them waiting, the
  remedy is per instance, because admission is: an instance with two or more slots keeps one that
  general chat may not take, and an instance with one slot does not serve general chat.

## Consequences

- A site that leaves the list empty offers no general chat. Its users can still read general
  conversations begun at a peer that offers it.
- Users can get answers that no source backs. The label says so on every answer; it does not make
  the answer right.
- **Text pasted into a general conversation reaches the chosen profile**, including text copied
  from a project whose policy would not send it there in a documents conversation. Project model
  policies govern what the system retrieves, not what a user pastes. The restriction to verified
  local profiles keeps that text on the site's own hosts.
- **An expunge of the document does not reach it.** An expunge finds messages through their
  recorded sources, and a general message has none. General chat makes pasting stored text an
  expected use, so this matters more than it did. The remedy is to remove the conversation: its
  owner can delete it, and a System Administrator can expunge it by identifier without reading
  it ([ADR-0019](ADR-0019-conversation-deletion.md)).
- General chat can starve under document load, and a document question can wait for one full
  answer, or for every general answer on a single-slot profile, as "Load" sets out.
- The change is not small. It adds a field and a rule for reading scope, a site setting with its
  checks, a priority class and a dispatch rule, a system prompt, a label, an audit action, a
  token scope, a restore step and a read-only state for a conversation that cannot be continued
  where it is opened.
