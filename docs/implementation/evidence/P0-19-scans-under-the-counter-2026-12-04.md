# P0-19, part 3: the statements a writer sends under the counter, and their plans

Every write at a site does all of its work while it holds the counter (decision 56), so a statement a
writer's transaction sends after the counter's runs while every other writer at that site waits. This
is the list of those statements as a whole run of the suite sends them, the plans PostgreSQL 19 chooses
for them at the volume stated below, and what was done about each scan of a table that grows.

## How the list was made

- **The statements.** The harness records every statement each product store sends, by where it runs
  (`StatementInventory`, switched on by `ALEXANDRIA_TEST_STATEMENT_INVENTORY`): in a writer's transaction
  after the counter's statement, before it, in a consistent read, or outside any transaction. A shape is
  the statement with its parameters named alike. A whole run of the suite on PostgreSQL recorded **231
  shapes under the counter (101 reads, 130 writes)**, 54 in consistent reads and 137 outside any
  transaction. Nothing a product writer sends comes before the counter's statement; the only statements
  recorded there are the counter's own, the store tests' deliberate writes before it (their stores are
  not checked, engine.md says why) and the test-only change that takes the counter away.
- **The plans.** Each shape was planned by the server as a generic plan (no parameter value bound),
  once as the server chooses and once with sequential scans disabled, so that an index is used wherever
  one can serve the statement's conditions. A scan of a growing table that stays sequential, or reads an
  index whole, or reads a many-column index without its first column, has no index to serve it.
- **The volume.** One site written through the product (ten units, each a project with twenty pages of
  four revisions, five attachments, four documents of two versions, a conversation of twenty messages,
  twenty audit events, a delete and an expunge), then copied in SQL 614 times with new identifiers,
  references kept consistent within each copy, and the site's own stream extended. **1,000,605 changes;
  467,400 page revisions; 130,380 audit events (61,500 of them activity events); 123,000 messages;
  116,850 pages; 49,200 document versions; 30,750 attachments and records of removal; 24,600 documents;
  6,150 projects, conversations and purged entities; 1.4 GB.** The derived-data tables, the buffer and
  the rejections were empty. The copies keep the text columns as they were, so HLCs do not rise with
  sequences across copies and the record of removals repeats its text keys: the volume is for plans and
  costs, not for the rules. The server is the image CI pins with its default settings (128 MB of shared
  buffers, so the change log does not fit in memory and is read from disk), in a container on the
  development machine. **Every time below is measured on that machine while other test runs were using
  it, and is noisy.** The tool and the script that build the volume are outside the repository.

## The guard

In a run on PostgreSQL every statement a writer sends under the counter is planned as above, once in a
process, when its database is released, and a scan of a growing table that no index serves fails the
release, and with it the test that sent it (`ScanGuard`; engine.md, "The guard on scans under the
counter"). The seventeen scans below that stay are named in `ScanGuard.KnownScans` with their reasons;
any other fails the suite until it is given one. A whole run with no scan named failed 1,396 tests, every
one on these seventeen and on nothing else.

`OnPostgreSql/ScanGuardTests` drops each index of the model in turn, in a transaction rolled back, over
a life of two sites that reaches the product's writers, and plans the statements again: the guard
reports every one of the twenty indexes as needed by a statement under the counter. Without the index:

| Index | What under the counter needs it |
|---|---|
| `IX_Attachment_PageId` | a page's attachments, noted as the sources of derived data on every write of content |
| `IX_AuditEvent_Action` | the audit event that names the principal background jobs act as, read by every retention step |
| `IX_BufferedChange_OriginSiteId_OriginIncarnation_Sequence` | the lowest buffered change of a stream (`LowestBuffered`), for its watermark, at every batch |
| `IX_BufferedDependency_Dependency` | what waits for an entity that has just arrived (`WaitingFor`), at every batch |
| `IX_Change_EntityType` | the message changes that may name a purged entity (`MessageChangesNaming`), in a purge |
| `IX_Change_OriginSiteId_OriginIncarnation_Sequence` | a change by its coordinates, a stream's batch, pruning, and the lowest of every stream (below) |
| `IX_Chunk_GenerationId` | a generation's chunks, in every write of derived data |
| `IX_Conversation_OwnerId` | a principal's conversations, in a request to expunge them |
| `IX_DerivationGeneration_Source` | the generations of a source, in every derived-data write |
| `IX_DerivationGeneration_SourceRoot` | the generations under a page or document, in its purge |
| `IX_DocumentVersion_DocumentId` | a document's versions, for its projections on every write of it |
| `IX_Document_ProjectId` | a project's documents, for its liveness (P-6) |
| `IX_Embedding_GenerationId` | a generation's vectors, in every write of derived data |
| `IX_LabelAssignment_Target` | the labels on a page or document, in its purge |
| `IX_Message_ConversationId` | a conversation's messages, in its purge |
| `IX_PageRevision_PageId` | a page's revisions, for its projections on every write of it |
| `IX_Page_ProjectId` | a project's pages, for the page tree on every write of a page |
| `IX_ProjectMembership_ProjectId` | a project's members, in its purge |
| `IX_ProjectModelPolicyEntry_ProjectId` | a project's model policy, in every write of derived data |
| `IX_RowRemoval_Row` | the record of a row's removal, for an expunge whose changes were pruned |

`IX_GenerationStore_Source` is removed (ruled in this package): no statement of the whole suite, on
either database, read the table by its source, and every write of the table kept it up to date.

**No index is added.** No statement under the counter has a condition that an ordinary index of the
model would serve and that none does.

## The one query changed: the lowest sequence of every stream

| | Before | After |
|---|---|---|
| Statement | `SELECT origin, incarnation, min(sequence) FROM "Change" GROUP BY origin, incarnation` | a walk of the index on the stream's coordinates: its first row, then for each row the first of the next incarnation of the same origin, or failing that of the next origin, each `ORDER BY ... LIMIT 1` |
| Where | both handshakes (the stream heads each side reports), pruning, the report | the same |
| Plan at the volume | Parallel Index Only Scan of the whole unique index: 1,000,605 entries | one Index Scan of the unique index with its condition and a limit for each step: 1 + streams + origins probes |
| Time at the volume, measured | 357 to 533 ms in the server (EXPLAIN ANALYZE). A warm responder handshake held the counter for 82 to 89 ms, of which this statement was 67 to 73 ms (136 to 162 ms and 116 to 139 ms with other test runs on the machine) | a warm responder handshake held the counter for 19.6 to 21.4 ms, no statement of it over 0.8 ms |
| Pruning the whole log, measured | 16.9 s holding the counter (the walk is not in the pruning transaction, so it does not change this) | 17.4 s |

It returns the same rows: the walk meets every stream that has a row, an incarnation no site row names
included (an out-of-stream change is stored whatever its incarnation). The walk orders identifiers, which
the guard on ordering refuses; the three statements are let through by their whole shape, because the
set of distinct streams does not depend on the order the database keeps identifiers in
(`SqlOrderingGuard.IndexWalks`). Tests: `LowestChangesTests` (what grouping the log gives, for several
origins, incarnations, gaps and rows out of order; a probe for each stream and each origin; no grouping);
the guard, which no longer knows the grouping and fails every test on PostgreSQL that reaches it with the
old query.

## The scans that stay

Each reads a growing table under the counter. Times are of the statement in the server at the volume
(EXPLAIN ANALYZE, warm), measured; the product then reads every row into memory, which costs more.
"Empty" means the table was empty at the volume and nothing was measured.

| # | Table: what | Where, how often | Plan, time at the volume | Why no index serves it | What would | Owner |
|---|---|---|---|---|---|---|
| 1 | `Change` by a purge's scope (`ChangesInScope`) | every purge, each in a transaction of its own | Parallel Seq Scan of 1,000,605 rows, 238 to 245 ms | `LIKE '%...%'` on JSON text: no ordinary index serves a substring | a table of each change's scope members, or a trigram index (an extension, and raw SQL) | phase 1B (deletion and retention) |
| 2 | `Message`, every one (`ApplyContext.MessagesNaming`) | every purge | Seq Scan of 123,000 rows, 31 to 44 ms | the sources are members of JSON columns, filtered in memory | a table of citations and prompt sources | phase 2 (the assistant) |
| 3 | `AuditEvent` by class (`AuditEventsOf`) | activity audit retention, a job | Seq Scan, 61,500 of 130,380 rows, 28 ms; then one receipt read for each event | half the table matches; an index on the class was tried, PostgreSQL used it, and the read took 55 ms | a query of only the events past the period, with their receipts in one statement | phase 1B |
| 4 | `BufferedChange`, all (`Buffer`) | every puller handshake (T-4); a batch's re-judging of skew; the release of waiting changes | Seq Scan; empty at the volume (item 3 measures it) | it is read whole and filtered in memory | queries by stream and reason, and by the identifiers waiting | the buffer is small unless something is wrong; with the exchange's later work |
| 5 | `Page`, every stored projection (`PagesProjected`) | every retention step (one purge each) | Seq Scan of 116,850 rows, 57 ms | read whole to find what may be purged | a query of the pages projected as deleted | phase 1B |
| 6 | `Document`, every stored projection | every retention step; re-projection | Seq Scan of 24,600 rows, 12 ms | as 5 | as 5 | phase 1B |
| 7 | `Project`, every one | re-projection; a write that creates a project or changes a key (P-3 allocates keys again from the earliest change) | Seq Scan of 6,150 rows, 6 ms | the allocation is over every project | an allocation from the changed key onward | operations, with P-3 |
| 8 | `Page`, every one | re-projection | Seq Scan of 116,850 rows, 59 ms | re-projection reads everything by its nature | moving it outside the counter (item 2) | operations |
| 9 | `PageRevision`, every one | re-projection | Seq Scan of 467,400 rows, 144 ms | as 8 | as 8 | operations |
| 10 | `DocumentVersion`, every one | re-projection | Seq Scan of 49,200 rows, 11 ms | as 8 | as 8 | operations |
| 11 | `Attachment`, every one | re-projection | Seq Scan of 30,750 rows, 7 ms | as 8 | as 8 | operations |
| 12 | `PurgedEntity`, every one | re-projection; retention | Seq Scan of 6,150 rows, 3 ms | the purge set is read whole | a query by the entities asked about | phase 1B |
| 13 | `DerivationGeneration`, every one | re-projection (P-8, G-5) | empty at the volume | as 8 | as 8 | phase 2 |
| 14 | `ProjectModelPolicy`, every one | re-projection | empty at the volume | as 8 | as 8 | phase 2 |
| 15 | `ProjectModelPolicyEntry`, every one | re-projection | empty at the volume | as 8 | as 8 | phase 2 |
| 16 | `GenerationStore`, every one | a change of an embedding space's role at the site; a seed load | empty at the volume | every source is noted | a query by the generations of the space | phase 2 |
| 17 | `DueEmbedding`, every row deleted | the embedding reconciler | empty at the volume | the reconciler replaces the whole list | a difference of the list | phase 2 |

**One more, which the guard counts as served.** `MessageChangesNaming` (every purge) reads the change
log through `IX_Change_EntityType` for the message changes and filters their payloads by substring; at
the volume, with one change in eight a message, PostgreSQL chooses a Parallel Seq Scan of the whole log
instead (414 to 418 ms, measured). A partial index on the type was tried and not used. It is the same
kind as 1 and 2, and belongs with them.

## What a peer waits on, not under the counter

A pull's answer (`Serve`) reads one stream's batch through the unique index on the stream's
coordinates, and the refusals from the peer rows and the site's state, small. A seed export and the
incarnation answer read every replicated table whole, by their nature, in a consistent read; the
incarnation answer read the whole index for the lowest of every stream, which the walk above replaces.
