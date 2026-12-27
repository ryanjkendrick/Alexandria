# Review of the product's part of decisions 142 to 144

> **What became of this review.** One reading by the adversarial reviewer of the product's part of decisions
> 142, 143 and 144. It found nothing that stops the merge, and seven things to mend. All seven are mended in
> the product, on the same branch, each with a test of the product's own that failed before the mend. Four
> things were left, with the architect and the modeller. Decision 145 has ruled on the three that were the
> architect's; the last section says what the product built for it. The mends have run on SQLite only.

Read against decisions 142 to 144 and the rules they change, together with the specification tests.

## Mended

### R1. An instance that has gone back still took the chunk sets of the exchange

- **Found:** the last step of an exchange asked only whether the instance had an incarnation. One found gone
  back after the last batch still asked its peer, and then stored the chunks, or recorded that the peer
  lacks them, and judged the waiting sets again (I-10).
- **Done:** `PullChunkSets` sends no request from an instance that takes part in no exchange, and
  `ObtainChunkSets` asks again under the exclusion, and rolls back. Both answer that the peer is out of
  reach. An exchange that wants no chunk set still completes, as before: it asks nothing.
- **Test:** `DerivedFaultTests.A_served_chunk_set_is_not_taken_by_an_instance_found_gone_back_while_it_was_asked_for`.

### R2. A refusal in an exchange was recorded at an instance that had gone back

- **Found:** a refusal on its way when the instance stopped was recorded after the stop had ended both
  alerts, and nothing could end it any more (K-4, decision 143 (4), I-10).
- **Done:** `RefusalRecord` reads the state under the exclusion and rolls back; the exchange answers that the
  peer is out of reach. That covers the refusal for a rule version too.
- **Test:** `LastAnswerDirectTests.A_refusal_that_comes_to_an_instance_found_gone_back_meanwhile_is_not_recorded`.

### R3. The same at the call of an enabling and of a completion

- **Found:** `DeregisteredRefusal` did not ask either.
- **Done:** the same condition. The caller is told that the instance has gone back, as it was before.
- **Test:** `LastAnswerDirectTests.A_refusal_of_the_call_of_an_enabling_or_a_completion_is_not_recorded_at_an_instance_found_gone_back_meanwhile`.

### R4. A completion dropped its answer where a start had adopted meanwhile

- **Found:** a start whose call reached nobody could adopt while the call of a completion was with the peer.
  The completion then found nothing to adopt and dropped the answer: the alert stood, the mark stayed
  pending, and the restore could open degraded though its peer had answered (K-4, I-6). The branch is older
  than this work.
- **Done:** `AdoptTransaction` goes on, in the same transaction, with what a completion does with an answer
  while the mark is pending. Where none is, as of an isolated restore, the answer ends the alert. A refusal
  as deregistered was dropped in the same branch, and is recorded now.
- **Test:** `LastAnswerDirectTests.What_the_peer_answers_a_completion_is_taken_though_a_start_that_reached_nobody_adopted_meanwhile`,
  for the answer and for the refusal, and for an isolated restore.

### R5. A purge could undo its own stub

- **Found:** a change of a message that names the purged entity both in its scope and in its payload was made
  a stub, and then given the redacted form of what it had been, because the second read did not see the
  first write (X-5). Only a faulty build writes such a change; decision 144 widened it from creations to
  every change of a message.
- **Done:** `PurgeLog.Apply` writes the stubs before it reads the messages.
- **Test:** `RedactionTests.A_change_of_a_message_that_names_the_purged_page_in_its_scope_as_well_as_in_its_sources_stays_a_stub`,
  for a change in the log and for one in the buffer.

### R6. A purge missed a change that spells an identifier in another way

- **Found:** a purge finds the changes of a message by the text of the reference, in the spelling this build
  writes. The reader takes capitals, the other forms of a UUID, and escapes in a JSON string. A change so
  spelled was read, judged and kept, and a later purge left its text in the log (X-5, X-7).
- **Not the reader:** no rule calls such a payload malformed. A payload the build cannot read waits as unknown
  (D-9), so a narrower reader would make a change wait for good that is applied or rejected today, hold the
  watermark of its stream, and keep its text through a purge.
- **Not the query:** one that ignores case still misses the forms without hyphens, the hexadecimal form and
  the escapes, and one that misses none has to read the payload of every message in each purge.
- **Done:** `PurgeForms.Stored`, through which every change of a message passes before it is stored and each
  time it is judged again, writes a payload that it has read in the spelling of this build. The change is
  applied or rejected as before, with the same values; what differs is the text in this site's log, and so
  what it serves. A change that waits unread keeps the form it came in, as D-9 says. No query changed.
- **Limit:** a row stored by an earlier build keeps its spelling. None has been released, and a seed carries
  no log.
- **Test:** `RedactionTests.An_expunge_reaches_a_change_of_a_message_however_it_spells_the_page_it_names`, for a
  creation and for a second write.

### R7. A completion that stops at pruned history did not register its peer

- **Found:** the restore stopped with its peer still to register, though the peer had answered. A handshake
  that stops there registers the peer first.
- **The rule:** K-4 registers it at the peer's first answer at which the site may write, and says that the
  answer to a completion's call is one.
- **Done:** `CaptureMarkTransaction` registers the peer, with its audit event, before the stop. It does not where
  the answer names an incarnation of the site adopted above the restore's own: the site may not write there,
  since what it wrote would lie above its fence (I-2, I-6).
- **Test:** `LastAnswerDirectTests.A_completion_that_stops_at_pruned_history_registers_the_peer_that_answered_it_where_the_site_may_write`.

## Left

- For the modeller: the model does not yet keep a restore retired that a pull has told so, where the peer names a still later incarnation (I-6, I-8).
- For the architect: a rejected second creation received redacted holds pruning and has no report.
- For the architect: a completion can open degraded a minute after one whose fresh adoption was refused.
- For the architect: an answer to the incarnation call that does not name its responder is left as it is.

## What decision 145 ruled, and what was built for it

On the points left above:

- **A second creation received redacted, at other coordinates,** is as any second write: it is rejected,
  redacts nothing, holds no pruning and is owed no report but that of its rejection (X-7, K-1, D-10). The
  product did all of that but one thing: its hold asked for any creation in the redacted form. It asks now for
  the creation that the message's row records (`LostHistory.UnaccountedRedaction`). The row is read, by its
  key, only for a creation in the redacted form that no expunge accounts for. Test:
  `RedactionTests.A_second_creation_of_a_message_that_comes_redacted_redacts_nothing_and_holds_no_pruning_and_the_recorded_one_does`.
- **A completion that opens degraded after one whose fresh adoption was refused** is right: the refusal is not
  remembered (I-6). Nothing to build.
- **An answer that does not name its responder** needs no rule, since every build names it. Nothing to build.

On the mends:

- **R6** is the rule now (R-5): a site may keep a payload as its own build writes it, and has to find a change
  in any spelling that it reads. What is to stay as it came does, and has a test now: a payload that the build
  cannot read (`RedactionTests.A_change_of_a_message_that_the_build_cannot_read_is_kept_as_it_came`) and a
  publication rejected for its text (`PublicationHashTests.A_publication_rejected_for_its_text_is_kept_as_it_came`).
- **R2 and R3** are the rule now (I-10, K-2). Their tests ask of the counter too, which such an instance does
  not store.
- **R7** is confirmed, with its exception (K-4). An enabling that is refused registers no peer, as it was.

And one thing that the review had not found, **what an answer says of incarnations** (I-5):

- **The rule:** what the answer to the read-only incarnation call says of the site's own incarnations is
  merged only by an adoption made on it. What it says of another site's is merged as from an exchange, or kept
  until that site's row comes, by a completion that the answer does not stop and by an enabling that is not
  refused as well.
- **Before:** a completion and an enabling that adopted nothing merged none of it. The restore had its mark and
  its report from a newer instance of its peer and did not know that instance, so the older one passed for the
  current one at the next pull, and could lower the mark (C-192).
- **Done:** `MergeOtherSites`, which the adoption had in its own body, is called by `CaptureMarkTransaction`, also
  where the fresh adoption is refused, by `EnableTransaction` where it enables, and where another attempt has left no
  mark to capture (M1 and M2 below). A stop, a refused enabling and a load that adopts nothing do not call it.
- **Tests:** `PeersIncarnationsOfAnAnswerTests`, on the rows, for each of these; and the history of C-192 through
  a completion and through an enabling.

## The second reading

The same reviewer read the mends and what was built for decision 145. Nothing stopped the merge. Two things
were to mend, and one change of the product mends both.

### M1. An answer that came after another attempt had adopted was used without being judged

- **Found:** where a start adopted an isolated restore while the call of a completion was with the peer, the
  answer was merged and ended the alert, and was never compared with the site's log (I-10). A restore whose
  loaded rows had gone back so opened isolated and took writes until its enabling. Without the start the same
  answer stops the load before it adopts.

### M2. A completion dropped its answer where there was no mark to take

- **Found:** where another completion had opened the restore degraded meanwhile, or had taken the mark from
  another instance's answer, the answer was rolled back. The alert stood until the next exchange (K-4). A
  newer instance of the peer stayed unknown, and the restore opened on the older one's word (I-5).
- **Done, for both:** `CaptureMarkTransaction` compares every answer first, and stops an instance that has gone
  back. Where there is no mark to take, the answer ends the alert, registers the peer that a restore which
  rejoins has yet to register (K-4), stops a replay that still needs what the peer has pruned (I-7), and is
  merged where it does not stop it. The branch of R4 that did a part of this is gone. At a restore that had
  stopped at pruned history meanwhile the answer ends the alert alone.
- **How K-2 is read:** the completion of an instance that is open already records nothing, because it asks
  nothing. One that asked before the instance opened had something to complete, and its answer is recorded.
- **Not recorded there:** the peer's report (I-10). That of a newer instance than the one that gave the mark
  would open the restore on that mark, without what the newer one holds. The next exchange brings it.
- **Tests:** the last part of `PeersIncarnationsOfAnAnswerTests`.

Left alone:

- For the architect: a mark can be taken from an instance known to be older after a newer one's report was
  kept. The model does the same.
- For the modeller: the model does not have R1 for a restore that stopped at pruned history.
- For the architect, a wording: a start whose adoption another attempt has made merges its answer and takes a
  mark, where the rules name a completion alone.
- A change's form is derived from purges found by identifier alone (`PurgeForms.Stored`), while a purge finds
  the changes by kind and identifier. Only a faulty build's change tells the two apart, and it is older than
  this work.
