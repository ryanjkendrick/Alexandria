# Eleventh Design Review, 2026-11-21

An independent review of the changes between commits `bfe7a3d` and `b92f79f`: general chat
([ADR-0018](../decisions/ADR-0018-general-chat.md)) and the context budget with history trimming
in [ai-assistant.md](../ai-assistant.md#retrieval-pipeline). The reviewer was asked for concrete
counterexamples to the permission and policy claims, the site setting, the scheduling and the
trimming rule, to check the claims about the inference engine against llama.cpp's own pages, and
to find what the two changes left stale elsewhere.

Its verdict: no leak through the conversation's kind, through replication or through the record of
prompt sources under trimming, but one high finding, ten medium and eight low, with ten stale
passages. All but one suggestion were accepted. The rule count stays at 68: nothing here is a
replication rule.

## High

| Finding | Disposition |
|---------|-------------|
| **An unverified external profile reached users' text with no project Admin involved.** In a documents conversation a profile can be chosen only when a project in scope allows it, and an external profile is on no allow-list until a project's Admin adds it. The general-chat list removed that step with one edit by a System Administrator, and general chat is where a user pastes a paragraph to be reworded: a member of a restricted project could paste its text into a conversation with a server the project forbids. | **Verified local profiles only.** A profile is offered for general chat only if it is built-in, identity-verified, a chat profile and not retired, checked when the list is used. An external profile cannot be listed in version 1. ADR-0018 records this as the decision (its option 5) and restates the consequence plainly: pasted text reaches the listed profile, which runs on the site's own approved hosts. |

## Medium

| Finding | Disposition |
|---------|-------------|
| **Continuing at the other site sent the whole history to a profile the user never chose**, because a last profile not offered there was "replaced by the first one in this site's list"; read as a write, it also made the replicated register flip as the conversation was opened at each site. | No replacement. The composer proposes the last profile only where the site offers it; otherwise the user chooses and is told why. `LastModelProfileId` is written only when a message is sent. |
| **One principal's waiting document questions blocked all general chat while slots sat idle**, since questions held back by that principal's own cap still counted as waiting. | General chat is dispatched when no document question *that could itself be dispatched* is waiting. The text now says that general chat can starve under sustained document load, and what the user sees. |
| **"The per-principal caps bound this" was wrong.** The caps are per principal, so several users can hold every slot; the bound is the time one answer of the maximum length takes. On a profile with one slot, one general answer holds back every document question. | The bound is restated, the single-slot case is named and the admin screen warns when such a profile is listed. The remedy held in reserve is specified per instance, since admission is. |
| **A restore brought back a profile an administrator had removed from the list.** | A restore empties the list with the other site-local security state, and removals are replicated audit events re-applied from the peer's stream, as revocations and host disables already are. |
| **Trimming "in steps" needed state that no document defined**, with no stated outcome for a profile switch, a revocation that shortens the eligible prefix, or a message arriving late from the other site. | The run is now **a pure function of the eligible prefix and the profile's context**, recomputed for every message, with nothing stored. It always lies inside the eligible prefix and may be empty. |
| **On the reference hardware's slot sizes the stepping rule stepped on nearly every turn**, and the prompt-cache benefit it was for needs conversation affinity, which is deferred. | Stepping is removed and listed with affinity under future extensions. The share for history is marked as a default to set from measurement, with the 6K case stated. |
| **History could contain two messages of one role in a row** (an unanswered question, an excluded answer, two sites' messages interleaved), which Gemma-family chat templates reject. | History is built from **turns**: a question and its complete answer, linked by the new `Message.InReplyToId` and ordered by the question's HLC. A question without a complete answer is not history. |
| **"The engine refuses an over-long prompt" covered less than it said.** It holds for the prompt on a recent build with context shift off and a per-slot context that matches the profile; it does not cover an answer that runs out of room, and it does not hold for external servers. | The engine's start options are stated by intent (unified KV buffer off, context shift off) and the host **reads back the per-slot context** before registering an instance. An answer cut off by a full context is stored incomplete (`Message.Outcome`), shown with a notice and never used as history. External profiles are stated to have neither guarantee. |
| **Counting with the chunking tokenizer and a margin is unsound for a chat prompt**: the ratio to a model's own tokenizer varies by model, the chat template adds tokens, and passage counts omit what the prompt adds around a passage. | Built-in profiles are counted by the model's own tokenizer with its template applied, through a count call on the host that takes no generation slot. The fixed tokenizer with a margin remains only for external profiles. |
| **The record played down that an expunge cannot find text pasted into a general conversation.** | Stated in ADR-0018, the assistant document and the security document. Nothing in the design deletes or expunges a conversation; that is now an open design item on the roadmap. A sweep of message text by an administrator was not added, because administrators do not read conversations. |

## Low

Addressed: a general conversation's scope is **the empty set because of its kind, whatever
`ProjectScope` holds**, and the empty set never means "all accessible"; a personal access token
needs **a scope of its own** for general chat, and a user needs no project membership; a System
Administrator revoked at the other site during a partition is mentioned; the list is **checked
when used** (chat role, built-in, verified, not retired), and retiring a profile removes it from
each site's list so that reversing the retirement does not bring general chat back; for a model
with no system role the instructions are sent as **an opening exchange of their own**, so passages
never share a turn with them even when the history is empty; "never reads a conversation with a
hole in it" is replaced by what is true, and the conversation marks the last turn the model reads
as well as the first; "a site that leaves the list empty behaves exactly as before" is corrected.

Promises that nothing defined are now defined or withdrawn: the label is on the answer and in the
conversation list, and the claim about printed or exported conversations is removed; usage
recorded per message includes the kind; the refusal is by the web process, in the UI and through
its API; the composer's message is given; the maximum answer length is one of a profile's
generation parameters and so part of its identity; the over-long question rule covers a general
conversation.

## Not adopted

- **Recommending a dedicated general-only profile** restricted with `ModelProfileAccess`. Whether
  two profiles may share one model identity is not defined, so the record does not recommend it.

## Stale text corrected

ADR-0013's "every prompt they receive contains retrieved passages"; ADR-0007's "longest eligible
prefix" without trimming; the audit list in the security document, which lacked the kind and
changes to the general-chat list; the same document's "taint only grows along a conversation",
which the assistant document contradicts; the prompting section, which described the documents
prompt as the only one; the pipeline diagram's history step; the "profile unavailable" answer for
a general conversation; the `Message` row's "in a general conversation it is empty"; ADR-0018's
"one field, one site setting, one priority class and one system prompt", which understated the
change; and the reason given for stepping.

ADR-0018's options are restated: the first is described without advocacy, and two that the record
had not considered are added (verified local profiles only, which is now the decision, and general
chat with no history, which is rejected).

## External claims

The reviewer checked llama.cpp's server documentation and found: an option to turn context shift
on or off, off by default; a unified KV buffer that is enabled when the slot count is automatic; a
`truncated` field in responses; and endpoints that tokenise text and apply a chat template. From
summaries of changes, not from the source: an over-long prompt is refused with an error whose form
changed between builds, and with context shift off a full context ends generation without an
error.

Unverified, and confirmed in phase 2 before any document relies on them:

- the option names for the KV buffer and context shift in the bundled build, and the form of the
  engine's refusal there;
- where the engine reports its per-slot context, and that the figure is `--ctx-size` divided by
  `--parallel` with the unified buffer off;
- that the tokenise and template endpoints take no generation slot, and what a count costs;
- what each external server does with an over-long prompt (the reviewer's account of three of them
  was from general knowledge);
- that Gemma-family templates reject non-alternating roles, and the effect on answer quality of an
  opening exchange that carries the instructions;
- the default share of the context given to history.

Still unverified from earlier rounds: the list at the end of the
[tenth review](2026-11-20-tenth-review.md).
