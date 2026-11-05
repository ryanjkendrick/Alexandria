# Fourth Design Review, 2026-11-05

An independent, adversarial review of `develop` at commit `642a41c`, after the third review's
fixes. Its verdict: the headline choices and the structural fixes hold, but four critical and
seven major issues remained that would cause divergence, broken backups, unviewable documents on
peers, semantic-search dropouts or isolation failures. All findings were accepted. Two of the
critical ones were introduced by the third round's fixes (HLC clamping; rendered views left in the
blob pool), which is a reminder that every fix needs its own counterexample.

## Critical

| Finding | Disposition |
|---------|-------------|
| Clamping a received HLC either leaves two sites with different timestamps for one write or makes the receiver's next local write sort before a change it has seen and be discarded. | HLCs are **never altered**. A batch whose physical time is too far ahead is **deferred** in the buffer with an alert until local time catches up. Harness test with a 90-second-fast site. |
| A restore performed while the link was down (or isolated and later rejoined) fenced the retired incarnation too low; two concurrent restores left the first one unfenced; `Site` lacked the HLC needed to compare current incarnations. | `CurrentIncarnationHlc` on `Site`; `RetiredIncarnations` is a grow-only map merged by **maximum** fence; every site raises a fence to cover its own received sequence; a superseded current incarnation is retired automatically; retired streams are pulled in every cycle up to their fence. |
| Reading-view HTML and extracted images were produced only at the origin, not replicated, not backed up, and stored in the blob pool where the collector would delete them, so block-rendered documents were unviewable at peers and after restore. | Rendering is a **site-local, on-demand job** at any site (first view, arrival, restore), cached under `<data-root>/cache/rendered/` outside the blob pool and tracked by `RenderedArtifact`; block ids are deterministic so citations resolve everywhere; "readable" split into downloadable and viewable. |
| Backup pinning inside the dump snapshot does not work as written on PostgreSQL (an imported snapshot cannot be used by a writing transaction; committing the exporter invalidates it) and races on SQLite. | PostgreSQL: a read-only exporting connection reads the hashes in the snapshot and stays open for the dump; a second connection commits the pins at once. SQLite: hold the writer lock for the online backup and read the hashes from the completed backup file. The grace period covers the gap. |

## Major

| Finding | Disposition |
|---------|-------------|
| The semantic activation rule only spanned generations of one revision, so every edit dropped the item out of vector search until embedded; per-batch `EmbeddingsAdded` events served partial generations. | Chosen: **strict current-revision** semantics, documented as a lexical-only window after an edit; `EmbeddingsComplete` is emitted only when every chunk of a generation has a vector. |
| Keeping an old embedding space live during a migration is useless unless an instance still embeds queries into it. | **Active** and **warming** space roles per site; at least one instance keeps serving the active space (a small CPU instance suffices); new content embedded into both; explicit audited cut-over when every current source is embedded in the new space. |
| Delete-versus-edit was imperative and arrival-order dependent, and a later delete silently destroyed a concurrent unseen edit. | Liveness is a **projection**: the delete records `DeletedHeads`; deleted only if the delete is later than any restore **and** every current head is covered; an unseen concurrent revision keeps the entity live and flagged. |
| Output-hash mismatch let each site keep its own chunks under one generation id, misaligning embeddings and citations. | The origin site's publication wins (ties by lowest site id); the loser replaces its chunks, discards derived embeddings and re-embeds; the alert remains. |
| Backup directory layout overwrote the manifest, keys and configuration of earlier backups. | Per-backup directories under `backups/<backup-id>/` over a shared blob and model pool. |
| The vector index cache missed attachments when their page moved, and the database re-check could starve the result set. | Page-level index events update all attachments of the page; the search over-fetches and re-checks until *k* verified results. |
| `postMessage` cannot target an opaque-origin frame by origin; downloads lacked attachment and nosniff headers; assistant answers rendered images. | Viewer frame hands a `MessageChannel` port to the parent, which verifies the frame's `contentWindow`; pdf.js uses a custom range transport; downloads carry `Content-Disposition: attachment`, `nosniff` and a sandboxing CSP; page images are served from the content host; assistant answers render no images at all. |

## Minor

Addressed: restore stops the services and runs the remaining steps in maintenance mode (fresh
database name on PostgreSQL); `PublishEmbeddings` named as the change operation with vectors as a
blob; duplicate-vector tie-break by lowest site id; replicated references carry no database foreign
keys; revision parents are dependencies; `MergedFromRevisionIds` is a list so wide conflicts merge
in one step; effective taint includes the current project of cited sources and excludes deleted
ones; access is evaluated per action on the circuit with cache invalidation on membership, group
and principal changes; personal access token scopes intersect the effective role; the stale
per-slot routing filter removed; query rewriting runs on the chosen profile.

## Still unverified

Everything specific to Gemma 4; embedding throughput figures; opaque-origin CSP and blob-worker
behaviour per browser until the suite exists; integrated-GPU availability on the reference board.
