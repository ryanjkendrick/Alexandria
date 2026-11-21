# ADR-0018: General chat is a separate kind of conversation, offered per site

**Status:** Accepted
**Date:** 2026-11-21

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

1. **Documents only.** Nothing changes. The capability the site has paid for stays unused for
   everything outside the corpus.
2. **Loosen the prompt**, so the model falls back on its own knowledge when the passages fall
   short. No switch to explain, but a reader can no longer tell which sentences rest on a source,
   and every answer loses the property that made it checkable.
3. **A switch on each message** within one conversation. A grounded answer then follows ungrounded
   turns and is conditioned on them, and the conversation as a whole is neither kind. The history
   rule keeps it safe, but it is hard to explain and hard to audit.
4. **A separate kind of conversation**, fixed when it is created, which a site offers only if its
   administrator says so.

## Decision

Option 4.

### Two kinds of conversation

`Conversation.Kind` is `Documents` (the default) or `General`. It is set when the conversation is
created and never changes. A general conversation has an empty project scope, which cannot be
widened. "Ask about this page" always starts a documents conversation.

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
- carries a fixed label, "General answer, not drawn from your documents", in the conversation, in
  the conversation list and in anything printed or exported. The label comes from `Kind`, never
  from the model's output.

### Offered per site, off by default

A **site setting**, `GeneralChatProfileIds`, lists the chat profiles the site offers for general
chat. It is **empty by default**, and an empty list means the site offers no general chat: the
option to start one is not shown and the API refuses one. Only a System Administrator changes the
list, and each change is an administrative audit event.

A user may send a general message to a profile that is in the list, is served at this site by an
approved, healthy instance, and is not withheld from the user by `ModelProfileAccess`. Project
model policies are not consulted, because no project's stored text enters the prompt. An
unverified external profile is offered for general chat only when an administrator has listed it.

The list is a site setting and not a replicated one because it is a fact about one site (rule R-7
in [convergence-rules.md](../convergence-rules.md#registers-and-sets)): the two sites may have
different hardware, serve different profiles and have different capacity to spare. Being
site-local, it is written by one site only and is not a replicated collection, so rule R-8 does
not apply to it.

### History

The history rule of the retrieval pipeline is **not skipped**. It runs against the general
conversation's empty scope, so a message that carries any prompt source is excluded. No message
written in a general conversation has one, and the rule is what guarantees that this stays true
whatever arrives by replication.

When the eligible history no longer fits the profile's per-slot context, the oldest turns are left
out and the composer shows the message from which the model is reading.

### Load

General chat is its own **priority class**, below document questions. It uses the same slots of
the same chat instances, and the router dispatches a general request only when no document
question is waiting for that profile. The per-principal caps count both classes together. A
stream, once started, is not interrupted.

### Replication, audit and review

`Kind` is part of the conversation's creation and is never written again, so it needs no register.
General conversations replicate like any other. At a site that offers no general profile the user
may use, a general conversation can be read but not continued, and the composer says why.

The audit log records that a user sent a general message and to which profile, not the text. Usage
is reported by kind, so an administrator can see what general chat costs. A general conversation
belongs to no project and is never open to assistant review.

### Tests named by this record

- A general message makes no call to search, embedding, rewriting or reranking.
- A message carrying a prompt source, placed in a general conversation, is excluded from the
  prompt.
- With an empty list, starting a general conversation and sending a general message are refused,
  in the UI and through the API.
- `Kind` cannot be changed and a general conversation's scope cannot be widened.
- With a document question and a general request waiting for one profile, the document question
  is dispatched first.

## Not in version 1

- Mixing the two kinds in one conversation, or converting one into the other.
- Attaching a file to a general conversation. Content is asked about where it is stored and
  permission-checked.
- A permission for general chat separate from profile access. Restricting a listed profile with
  `ModelProfileAccess` restricts it for document questions as well.

## Consequences

- A site that leaves the list empty behaves exactly as before this record.
- Users can get answers that no source backs. The label says so on every answer; it does not make
  the answer right.
- Text a user types or pastes into a general conversation goes to the chosen profile, as a typed
  question already does in a documents conversation. Project model policies govern a project's
  stored text and have never governed the user's own words.
- An expunge finds messages through their recorded sources, so it does not find text a user
  pasted into a question. That was already true of documents conversations.
- A long general answer holds its slot until it finishes, so a document question can wait behind
  one. The lower class and the per-principal caps bound this. If measurement in phase 2 shows
  document questions waiting, the next step is a slot per profile that general chat may not take,
  as embedding instances already reserve one for interactive queries.
- The model, the instance and the rendering path are the ones the assistant already has. The
  change adds one field, one site setting, one priority class and one system prompt.
