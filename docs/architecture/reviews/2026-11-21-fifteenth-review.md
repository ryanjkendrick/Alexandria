# Fifteenth Design Review, 2026-11-21

An external review of `develop` at commit `11c2b26`, across all eleven architecture documents, all
nineteen decision records, the roadmap and the logs of reviews ten to fourteen. Reviews eleven to
fourteen had each looked at one round's changes; this one read the design whole, and most of what
it found lies where two documents meet or in rules older than those rounds.

Its verdict: four high findings, eight medium and eight low, with seven proposed additions to the
case table. All were accepted. The rule count stays at 70.

## High

| Finding | Disposition |
|---------|-------------|
| **H-1. A retention purge could destroy content restored during a partition.** X-3 required that the peer had acknowledged the delete, which shows that the peer saw it, not that the peer left the entity deleted. A page deleted at one site and acknowledged, then restored and edited at the other during a partition, was purged by the first site when ninety days had passed, and the restore and the edits became no-ops at both. The same happened at a site restored and opened isolated, where peer registrations are kept and jobs resume. | Rule **X-3** gains a condition: every registered peer is **current**. Replication with it is enabled, a pull has completed within a freshness window (default five minutes), this site's applied watermarks cover the head sequences the peer reported, and nothing from it is buffered. A site that cannot reach a registered peer, or is isolated, purges nothing by retention. The rule states the residue: a restore made inside the window can still lose, as one made a moment after the purge would. |
| **H-2. A message written while a source it cites was being expunged escaped redaction.** A message's purge scope is its conversation, so the writer locked the conversation and the expunge locked the page; neither waited for the other, the expunge's redaction did not see the uncommitted message, and the message committed with its text, its citations' quoted text and its change payload intact, at one site only. | Rule **X-2** adds **purge references**: entities outside a write's scope whose purge changes what the write stores. A message's are the page or document of every prompt source and citation it carries. The write is atomic with their purge too, and stores the message as X-5 and X-7 require. The mechanism takes shared locks on them. |
| **H-3. An embedding set for a generation the site would never hold buffered for ever.** D-4 discarded a set whose *source* was superseded, not one whose *generation* was. After a tool-chain upgrade or a seed, a set for the older generation of a current revision passed every discard and waited at the last step for chunks that would never come, holding the applied watermark and with it log pruning and retention, keeping its blob alive and raising a false report of lost history. The remedy of G-8 could not clear it, and nothing triggered the fetch even when the chunks were wanted. | Rule **D-4** is rewritten with nine steps. A set is discarded when a higher-ranked generation of the source is already embedded in the space, and when the site lacks the chunks of a generation that is not the lexically active one. Buffering is no longer passive: waiting for the chunks of the lexically active generation makes the site derive or fetch them, and every buffered set for a source is judged again whenever a generation of that source is published, embedded or collected. |
| **H-4. A project's model policy could be bypassed where several embedding profiles share a space.** G-5 asked whether the policy allows *a* profile of the space. With one profile allowed and another forbidden, or the allowed one retired, a site running the other profile judged the source embeddable and sent the project's text to a profile the project forbids. | Rule **G-5** separates holding from computing. A site may **hold** a source's vectors when the policy allows an eligible profile of the space: not retired, and verified for a restricted project. It may **compute** them only by sending text to the exact profile it runs (`SiteEmbeddingSpaceState.EmbeddingProfileId`), and only if the policy allows that profile. An external profile's space is derived from its endpoint identity, so it never shares a space with a built-in one. |

## Medium

| Finding | Disposition |
|---------|-------------|
| **M-1. A deleted project's unseen-content flag could never be cleared** while an unrelated change was buffered in the same stream, since the delete recorded an applied watermark below content the site had already applied; and after a site retired its own incarnation, for which it kept no cursor, all of its older content counted as unseen. | Rule **P-6**: a delete record also lists the coordinates of the project's live content that the site holds above its watermarks, and covers them. Rule **I-7** and the restore procedure: a site keeps a cursor for an incarnation of its own that it retires. |
| **M-2. The systemd fallback of the extraction sandbox fell short of its own contract**: a read-only host file system is still a visible one, a private network does not isolate a Unix socket reached through the file system, a dynamic user cannot be granted a per-job directory safely, and output went to the journal. | ADR-0015: a dedicated unprivileged account, an empty root with only the runtime, the installation directory and the scratch directory bound in, no address families, the runtime's diagnostic socket off, `/proc` hidden, and output to size-limited files in the scratch directory. |
| **M-3. A seed taken while a change was buffered made catch-up replay the creation of immutable rows** the seed already held, which the rule against a second write would reject. | Rules **D-7** and **R-5**: the creation of an immutable row already present with the same coordinates is skipped; a conflicting one is rejected and reported. |
| **M-4. The endpoint through which the worker submits embedding batches to the web process was documented nowhere**, and three diagrams showed the worker calling hosts directly. | The endpoint is on the private listener that takes host registrations, accepts only the worker's own client certificate and only the bulk class. It is in the ports table, the assistant and security documents, and the three diagrams are corrected. |
| **M-5. The order of the purge lock and the site counter was unspecified**, and the applier's batches conflicted with one transaction per purge. | Advisory locks first, in key order, then the counter. A purge does its bulk work under its advisory lock and takes the counter only for its final rows. The applier commits its batch before a purge and starts another after it. |
| **M-6. A local creation or move into a project could race that project's expunge and leave a local orphan**, and a purge of an attachment did not name the page to lock. | The project a page or document goes into is a purge reference (X-2), locked shared. Rule **X-4**: the issuing site writes a project's own purge only when the project holds nothing more there. Every `Purge` names the root of the entity it purges. |
| **M-7. Enabling replication after an isolated restore replayed with users admitted**, before the peer's revocations had arrived, and could lose the isolated writes where the restore had not merged the peer's incarnations. | The command returns the site to maintenance mode until replay reaches its high-water mark. It first makes the read-only incarnation call, and where the isolated incarnation would be superseded it adopts a fresh one, which retires the isolated incarnation at its own counter so that its changes are kept. |
| **M-8. The single-web-process fence left site-local writes uncovered and did not notice a lost lock** when no second process had started. | ADR-0001: the instance identifier is also checked on each replication cycle and each router heartbeat cycle, and the lock connection is watched; a process that cannot confirm its lock stops serving. |

## Low

Addressed: the history rule checks an attachment's own liveness (L-1); X-5 lists label
assignments, policy entries and the site-local rows about a purged entity (L-2); a caller who is
not a member always receives "not found", and "forbidden" goes only to a member without the role,
where one document had made it a project setting (L-3); the embedding backlog is compared by the
origin's sequence, not by time across sites, and the document notes that a large import can hold
the oldest-waiting figure back (L-4); cached token counts are keyed by model file, chat template
and system role (L-5); an administrator may dismiss a flagged conversation, through an audit event
that clears it at both sites (L-6); a directory user's personal access tokens stop working when
the cached group membership expires (L-7).

The last group (L-8): rule ranges in ADR-0004, the overview and the replication document now end
at T-8, R-8 and G-8; the pull is `POST /replication/pull`, since it records the puller's
watermarks and carries a map that only grows; the restore's handling of connection strings is
stated without contradiction; P-3 says that keys are compared in normalised form and that the
order is total; `RoleAssignment.SubjectKind` is user or group; a citation's source may be an
attachment; the change-log table names the running-time field; the content security policy has a
style directive, with highlighting by CSS class; and SQLite's secure delete is set on every
connection, being per connection.

## Cases

The seven proposed cases are added: a restore during a partition against a retention purge; a
message written against an expunge of its source; an embedding set for a generation left behind;
two profiles of one space under a restricted project; a project deleted beside a buffered change
and after a self-retired incarnation; a seed taken while a change was buffered; and a local
creation or move against a project's expunge.

## Unverified

- That a five-minute freshness window is short enough to matter and long enough not to suspend
  retention on a healthy link.
- The systemd options of ADR-0015 on the supported distributions, which its self-test confirms in
  phase 1.
- That shared advisory locks on a message's sources, taken with the conversation's, cost little
  enough on the assistant's write path.
- Whether the bundled SQLite provider lets the secure-delete setting be applied to every
  connection it pools.

Still unverified from earlier rounds: the lists at the end of reviews
[ten](2026-11-20-tenth-review.md) to [fourteen](2026-11-21-fourteenth-review.md).
