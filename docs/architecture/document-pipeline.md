# Document Pipeline

This document covers how content gets into Alexandria, how it is turned into searchable text, how
it is rendered for reading, and how it is shown in the browser.

## Content types

| Kind | Source | Editable in Alexandria | Rendered as |
|------|--------|-----------------------|-------------|
| Page | Written in the Markdown editor | Yes | HTML from Markdown |
| Document | Uploaded file | No (upload new version) | Format-specific viewer |
| Attachment | File attached to a page | No | Same viewers as documents |

## Two derived products, two lifecycles

The extraction child process produces one `ExtractedDocument` (the block model), and two things are
made from it with different lifecycles:

| Product | Made by | Lifecycle | Where it lives |
|---------|---------|-----------|----------------|
| **Derivation generation** (chunks for search and retrieval) | The worker at the **origin site** of the revision, version or attachment, in the ordinary course. Any other site may derive it as well and publish it where it holds no row of it (G-3), and derives where G-8 or step 9 of D-4 asks it to | Replicated, immutable, identified by its inputs | `DerivationGeneration`, `Chunk` tables |
| **Rendered view** (reading-view HTML and extracted images for block-rendered formats) | A **site-local render job** at whichever site needs to display the document: on first view (cache miss), on arrival by replication, after a restore or seed | Site-local cache, regenerated on demand, evicted by size and age | `<data-root>/cache/rendered/`, tracked by `RenderedArtifact` |

Rendered views are deliberately not replicated and not backed up: they are large, derived, and every
site has the extractor needed to rebuild them. Block ids are derived from the **source structure**
(the paragraph identifier or paragraph path in a DOCX, the paragraph ordinal in an RTF or a plain
text, page and text-item ordinal in a PDF, the ordinals of the headings and of the block in
Markdown), not from the extractor's output, so they are the same whichever extractor version or
platform produced the view and whichever produced the chunks. A `Citation.Location` made at one site
therefore resolves in a view rendered at another site on a newer build, and survives an upgrade that
evicts and regenerates the local cache. The id scheme carries its own `LocationSchemeVersion`,
changes rarely, and when a citation and a view disagree on it the viewer falls back to a
`QuotedText` search; that fallback is part of the browser test suite. The rendered cache is kept
**outside the blob pool** so the blob garbage collector, which derives liveness from replicated
rows, never sees or deletes it.

### Block identifiers and offsets

A location names a block and an offset in that block's text. What follows is location scheme 1, and it
is the same on every platform, because it uses ordinals and nothing that depends on a culture.
Scheme 0 is no location at all: an empty block id at the start and at the end, the offsets 0 and the
length of the text, no page and no heading. A chunk made from a bare text, with no extractor behind
it, carries it, and nothing is read from its block.

| Format | Block | Block id |
|--------|-------|----------|
| Plain text | A paragraph: an unbroken run of lines each of which holds something other than spaces and tabs. Its text is those lines, joined by a line feed | Its ordinal in the file, from 1: `12` |
| Markdown | A leaf of the document, in document order: a heading, paragraph, code block, table cell or image reference | The ordinals of the headings it stands under, from the outermost, joined by dots; a slash; and its ordinal under the last of them, from 1. `2.1/4` is the fourth block under the first heading inside the second. A heading is block 0 of itself, `2.1/0`, and what precedes the first heading has nothing before the slash, `/3` |
| PDF | A text item | Its ordinal in the extractor's content order on its page, from 1; the page stands beside it in the location |

- **A block is a leaf, also when it is empty.** A container (a list, a list item, a quotation, a table) is
  none, whatever it holds: its leaves are counted in their place. What stands inside a leaf belongs to it
  and is not counted again, so an image within a paragraph is part of that paragraph. Raw HTML is read as
  the text it is, as the renderer reads it.
- **A heading stands inside** the nearest heading before it of a higher rank, and is counted among those
  that stand directly inside the same one, whatever ranks were skipped between. A heading inside a
  quotation or a list item opens no path: it is a block like any other where it stands.
- **How a text file is read.** A byte order mark decides the encoding, and without one it is UTF-8. A
  carriage return with a line feed, a carriage return alone and a line feed alone each end a line, and
  nothing else does.
- **What makes a PDF's text item** is the one part of scheme 1 that is not settled here. Which operators
  make an item is fixed with the extractor, by tests on both platforms and against the viewer, before any
  generation of a PDF is published.
- **No id holds a word of the source.** A citation keeps its location when its source is purged and its
  quoted text is blanked (rule X-5), so a path made of the headings' words would keep them. The words are
  in the chunk's heading trail, which goes with the chunk.
- **An offset counts UTF-16 code units**, from 0, in the block's **extracted text**: for Markdown the text
  without its marks, not the source. In the extracted text a line ends with a line feed, however the
  file ends it, a byte order mark is not part of it, and what is not valid Unicode has been replaced by
  U+FFFD, and so has U+0000, which is valid Unicode and which PostgreSQL stores in no text. No chunk
  starts or ends inside a surrogate pair. The text of a chunk can therefore always be stored on both
  databases, and its output hash can always be taken.
- **A chunk's end** is always given in its last block, and never as the start of the block after it.

## Ingestion pipeline

```mermaid
flowchart LR
    U[Upload or page save] --> S[Store blob<br/>SHA-256, dedupe with pin]
    S --> R[Write Document/Page rows<br/>and Change row]
    R --> J[Enqueue ExtractJob]
    J --> X[Extract in disposable<br/>child process]
    X --> C[Chunk and publish generation:<br/>chunks, full-text index,<br/>PublishGeneration change,<br/>IndexChange event]
    C --> F1[Lexically searchable]
    C --> E[Enqueue EmbedJob<br/>for the active space]
    E --> V[Embed via inference pool<br/>retried independently]
    V --> F2[Semantically searchable<br/>when every chunk has a vector]
    X --> RV[Render view on demand<br/>site-local cache]
    RV --> F3[Viewable]
```

### Stages

1. **Store.** Uploads go to a plain multipart HTTP endpoint (not through the Blazor circuit, which
   is slow and size-limited for large files) and are streamed to a temporary file while the
   SHA-256 is computed. If the hash exists, a short-lived `BlobPin` is written in the same
   transaction as the dedup check and the temporary file is discarded; the pin closes the window in
   which garbage collection could remove the blob between the check and the row that references it
   (see the GC barrier in the backup document). Upload size limits and media-type allow-lists are
   enforced here. An optional scanning hook (`IUploadScanner`) lets deployments plug in a virus
   scanner via ICAP or a command line.
2. **Record.** Metadata rows and the `Change` row are committed atomically. The document is now
   **readable** in the sense of downloadable; PDFs, plain text and images are also immediately
   **viewable** because their viewers consume the original bytes. Block-rendered formats (DOCX,
   RTF and later ODT, XLSX, PPTX) become viewable when the render job has produced the reading view,
   which the UI shows as "preparing view" with the download available meanwhile.
3. **Extract.** The job runner spawns a **disposable child process** (`alexandria extract`) for
   each file, on both database providers, inside an **operating-system sandbox** whose contract is
   [ADR-0015](decisions/ADR-0015-extraction-sandbox.md). The parent copies the input into a
   per-job scratch directory (the child never sees the blob store, the database, the secrets file
   or the key ring), writes the extractor's name and the format hint in a small file beside it,
   gives the child an explicit
   minimal environment block, inherits nothing but the stdout and stderr pipes, and reads the
   `ExtractedDocument` (an ordered list of blocks: heading, paragraph, table cell, code block,
   image reference, each with a source-structure block id and a location) from a bounded output
   file in the same directory after the child exits. The sandbox denies **all** network access
   including loopback, and makes the scratch directory the only writable path and, with the runtime
   and extractor binaries, the only readable one: on Windows an **AppContainer** with no
   capabilities inside a job object, on Linux user, network, mount and PID namespaces with a
   private root (or a sandboxed systemd template unit where unprivileged namespaces are disabled).
   The parent enforces a wall-clock limit and a memory limit through the job object or cgroup v2
   `memory.max` together with `DOTNET_GCHeapHardLimit` in the child; `RLIMIT_AS` is **not** used
   because the .NET garbage collector reserves a large virtual range at start-up and a realistic
   address-space limit stops the child from starting. On breach the parent kills the child and
   quarantines the source (`IngestionState`), which only a newer extractor tries again. **If the
   sandbox cannot be established, the worker refuses to extract**: at start-up it runs an
   adversarial self-test fixture that tries to read the secrets file, read another blob, write
   outside the scratch directory and connect to the loopback replication port, and disables
   extraction with a dashboard alert if the sandbox cannot be built or any attempt succeeds;
   ingestion then stops at "readable". .NET cannot cap memory per task or abort a thread inside a
   process, so the child is the only way a hostile file can be contained; it holds for the SQLite
   all-in-one deployment as much as for PostgreSQL. ZIP containers are opened with entry-count and
   decompression-ratio limits; all XML parsing uses `DtdProcessing.Prohibit` and a null resolver.
   Format is determined from magic bytes first and the file extension second. The same child process
   is used by the render job at any site.
4. **Chunk and publish.** Blocks are grouped into chunks according to the **chunking
   configuration**: an immutable, content-addressed `ChunkingConfiguration` row (tokenizer
   identity, target length of roughly 400 to 600 tokens, token cap, overlap) named by a replicated
   active-configuration register, so both sites derive the same generation for the same source under
   the same settings and never the same generation under different ones. Splitting is on
   headings first and paragraphs second, with a one-sentence overlap. Tokens are counted with the
   configured fixed tokenizer, which is not the embedding model's tokenizer, so the cap is set with a
   safety margin below the shortest trained context of the embedding models in use (for a 512-token
   model, a cap of about 380 counted tokens plus room for the document prefix template), and the
   embedding stage handles any input that still exceeds the model's context **deterministically**
   under the space's declared truncation rule, so that two sites embed the same text. Code and
   non-Latin text tokenise less efficiently than prose, which is why the margin exists. Each chunk
   keeps its heading trail, and where it starts and ends in the source. The chunks are inserted
   first; then, under the counter lock, the generation row, the full-text entries' visibility, one
   `PublishGeneration` change and one `IndexChange` event are committed in the same transaction (see
   the allocation rule in the replication document). The source is now **lexically searchable**.
   This stage never waits for the inference pool.
5. **Embed.** An `EmbedJob` batches the generation's chunks to the pool's embedding instances at
   the bulk priority class, into the site's **active** embedding space (and into a warming space if
   one is being backfilled), and stores vectors keyed by `EmbeddingSpaceId`. The project's model
   policy applies to the embedding profile as to any other: a restricted project whose allow-list
   does not include the site's embedding profile is left lexical-only, and its dashboard says so.
   Whether a source may have vectors is the **embeddable predicate** (rule G-5 in
   [convergence-rules.md](convergence-rules.md#derived-data)), applied when a set arrives, at query
   time and by the reconciler, so withdrawal never depends on an event having fired; unverified
   external embedding profiles are never used for restricted projects. Only current sources are
   embedded: a revision that was superseded before its turn came is skipped. A generation with no
   chunks (an image, an empty page) has nothing to embed and is complete as it stands. When
   **every** chunk of the generation has a vector in a space, the vectors are written to the
   `Embedding` rows, the only place they are stored, and one `PublishEmbeddings` change (the
   vector array as a transport blob, carrying the generation's `OutputHash`, which a receiver
   judges by rule D-4)
   and one `IndexChange(EmbeddingsComplete)` event are committed together; nothing is emitted per
   batch, so a partially embedded generation never serves vector queries. This stage is retried
   independently with back-off; if no embedding instance exists (a portal without the assistant,
   or phase 1), the job simply stays queued and the source remains lexically searchable. The
   source is **semantically searchable** in a space once that event has been consumed.

The readable, viewable, lexical and semantic states are independent, and the UI shows them. The first
two are read from the blob and from the rendered view; `IngestionState` records the outcome of the
extraction and whether the source is indexed ([data-model.md](data-model.md)).

### What a user sees after an edit

The search predicate is strictly current-revision ([data-model.md](data-model.md#search-eligibility)).
When a page is saved or a new document version uploaded, the new revision is found through
full-text search as soon as stage 4 commits, and through vector search once stage 5 completes for
it. In the interval, the item appears in hybrid results through the lexical branch only; the
superseded revision's vectors are not used, because they would return stale text. This interval is
seconds on a GPU embedding instance and may be minutes on CPU; the UI shows "semantic index
pending" on the item.

### Derivation generations

A chunk's identifier must identify a deterministic derivation, not just a source. An extractor
upgrade can change text or reading order without changing the chunker, so two sites with
different extractor versions would otherwise write different text under the same identifier and
"idempotent" replacement would silently depend on arrival order.

A **generation** is therefore identified by `(SourceKind, SourceId, ExtractorVersion,
ChunkerVersion, ConfigId)`, is immutable once published, and owns its chunks (rule G-1 in
[convergence-rules.md](convergence-rules.md#derived-data)). `ConfigId` is the identifier derived
from the settings of the immutable `ChunkingConfiguration` the chunks were cut under (G-2, N-2),
so a configuration change is an upgrade like any other and activates the same new generation at
both sites, and two configurations created concurrently during a partition yield two
distinguishable generations rather than one identity with two contents. (A monotone version
number in the identity was the earlier design; both sites could raise it to the same value with
different settings.)

Each generation also records an **output hash** over its chunks' texts, heading trails and
locations, which are what a platform or a build can make differ (G-3); the data model gives the
bytes that are hashed. Two sites that derive the same generation should produce identical rows, and
the second `PublishGeneration` then changes nothing but, when it is the winner under G-3, the
recorded publisher and coordinates (D-7). If the hashes differ the sites must still converge, so one
publication wins by rule G-3: the losing site replaces its chunks, discards the embeddings it
derived from the losing text and re-embeds, and an alert names the source so the platform-dependent
extraction (text normalisation, for instance) is fixed rather than hidden. An embedding set carries
the output hash of the text it embedded and is judged by rule D-4. That rule is what stops a set the
losing site published before it learned it had lost from being kept against the winner's chunks, and
what makes a restoring site that replays the peer's stream ahead of its own buffer the peer's
vectors of the winning text instead of discarding them as a mismatch.

During a rolling upgrade, two sites can hold two generations for one revision; both are kept.
Activation has two parts:

- The **lexically active** generation of a revision is a projection (P-8), the same at every site
  once both generations have arrived: generations under the active configuration win, among the
  rest a newer tool chain wins, and the configuration hash is a final tie-break. When two sites
  activated different configurations during a partition, the register picks one, and the loser's
  generations are never active once the winner's are published.
- The **semantically active** generation of a revision in a given embedding space is site-local:
  the newest complete generation **of that same revision** that is fully embedded in that space.
  An extractor or chunker upgrade therefore does not drop a revision out of vector search; the
  previous generation keeps serving vector queries until the new one is embedded. (This does not
  extend across revisions: a new revision has no vectors until embedded, as described above.)

#### What is kept for superseded revisions

History is kept as text: every revision and every version stays until it is purged. Derived data
is not history. It is a cache that can be recomputed (rule G-6), and keeping all of it would make
storage and index size grow with the number of edits instead of with the content: a page edited
five hundred times would sit in the full-text index five hundred times.

- **Full-text entries** exist only for the lexically active generation of a current, live source,
  and **vectors** only for its semantically active generation in each space the site serves,
  which during an extractor upgrade is still the older generation until the newer one is embedded.
  Both go when a revision is superseded, and the vector index loads nothing else.
- **Chunks** of a generation that is no longer active are kept while a `Citation` held at this
  site refers to the generation, and otherwise until the minimum age (90 days, measured by rule
  K-2) has passed since it stopped being active, so a recent answer can still highlight its
  passage and a quick revert costs nothing. After that the collector removes them; a citation
  that arrives later still opens the right place through its `SourceId`, `Location` and
  `QuotedText`.
- **The generation row** (identity, output hash, publisher) is kept until the source is purged, so
  the rules that compare publications never lose their inputs.

Collection is site-local, so the two sites may hold different chunks for old revisions. What the
rules claim is that both select the same generation for every current source. If an expunge makes
an older revision current again, ingestion derives it again under the same identifiers, and
stores the chunks only if their hash equals the one the generation row records. If it differs
(the platform-dependent extraction that G-3 exists for), nothing is stored under that generation
and the chunk set is fetched from the peer (rule G-8).

Ownership and eligibility are never written onto chunks: they are resolved from the current source
entity at query time ([data-model.md](data-model.md#search-eligibility)). A delayed ingestion
result therefore cannot restore an old project assignment after a move.

### Re-ingestion and embedding-space migration

Re-ingestion is triggered when an extractor or chunker version changes (a new generation for every
current revision, derived by its origin site in the ordinary course) or when the embedding model
changes (a new embedding space). It is throttled so that a change on a large corpus progresses in
the background.

An embedding-space migration needs the old space to keep answering queries for days. That is only
possible if an instance keeps serving the **old** model for query embeddings, so the pool
distinguishes the site's **active** space (queries and new content are embedded into it; at least
one instance, a small CPU instance if nothing else, must serve it) from a **warming** space being
backfilled. New content is embedded into both while the warming space fills. Cut-over, which makes
the warming space active and retires the old one at this site, happens only when every
**embeddable** live source is fully embedded in the new space, and is an explicit, audited step
with a dashboard estimate of completion; it writes `Site.ServedEmbeddingSpaces` in the same
transaction. A source is *embeddable* in a space when it is current and live, its lexically active
generation is complete with at least one chunk, and its project's model policy allows the profile
serving the space. Sources outside that predicate (lexical-only by policy, image or empty sources
with no text, quarantined files) are not waited for, so one restricted project or one photograph
cannot block a cut-over for ever. See
[ai-assistant.md](ai-assistant.md#model-profiles-and-embedding-spaces).

Whether a site waits for vectors from the origin or embeds locally is **not** decided once at
arrival (rule G-7), because the origin may cut over, retire the space, or be restored to a state
from before it served it, and content would then stay lexical-only here for ever. An **embedding
reconciler** runs periodically at each site over the embeddable predicate, in both directions. It
removes the vectors of sources that are no longer embeddable, and it queues for local embedding
every embeddable source that lacks vectors in this site's active (or warming) space when waiting
for the origin is pointless: the source originated here; or the origin does not serve the space;
or the origin has been unreachable for longer than the timeout (default one hour); or the origin
reports a backlog that is not moving; or the origin's backlog has already passed this source (its
publication precedes the origin's oldest waiting one in the origin's own sequence, or the origin's
queue is empty) and no set
has been applied here within a grace period (default one hour). The last case covers vectors that
were discarded on arrival because the source was briefly deleted, or its project briefly
restricted: the origin still holds them and has no reason to publish them again.

A fixed timer on its own was the earlier rule, and it was wrong for a backlog. On CPU an initial
ingestion takes days, every source would time out at the peer after an hour, and both sites would
then embed the whole corpus in parallel on the scarcest hardware they have. Each site therefore
reports its **embedding backlog** per space on every replication exchange: how many sources are
queued, and the sequence of the oldest publication still waiting. That is a value the origin
assigned, so no clock is compared across sites. A source published after that one is simply
still in the origin's queue, and the reconciler leaves it
alone for as long as that queue keeps moving. The duplicate-vector rule (G-4) makes a race between
the reconciler and a late publication harmless. Because the origin takes embedding jobs in turn
across principals, one large import can hold its oldest-waiting figure back for days; a younger
source whose vectors were discarded on arrival waits that long for its local fallback and is
found lexically meanwhile.

The arrangement only pays if the two sites embed into the **same space**, since a vector answers
queries only in the space it was computed for. Running the same embedding profile at both sites is
the recommended configuration, a warming space is created at both before either cuts over, and
the dashboard warns while the sites' active spaces differ, because until they agree each site
embeds everything itself.

Expected throughput for a 300M to 600M parameter embedding model at about 500 tokens per chunk is
roughly 50 to 250 chunks per second on a single RTX 3080 and roughly one to a few chunks per second
on CPU; both figures are **unverified** estimates to be measured in phase 2 (CPU with AVX2 and a
100M to 300M model may do considerably better), and the roadmap's device benchmark would replace
them with measurements. At the design point of one million chunks the estimates give a few hours
on the GPU and days to weeks on CPU, so a deployment with a large existing corpus uses the
**initial-ingestion layout** (a discrete GPU for embeddings) until the backlog clears
([ai-assistant.md](ai-assistant.md#embedding-placement)). On a host with one card, as the
reference machine is, the assistant is out of service at that site meanwhile.

### Index ownership

The serving process owns every in-memory index and consumes the durable, commit-ordered
`IndexChange` feed with a cursor; the worker and the extraction child never touch in-memory state.
Page-level events update the cached ownership of the page's revisions and of all its attachments.
Details are in [data-model.md](data-model.md#index-ownership).

## Supported formats

| Format | Extensions | Extractor | Viewer | Dependency | Status |
|--------|-----------|-----------|--------|------------|--------|
| PDF | `.pdf` | PdfPig text extraction with reading-order heuristics | Bundled pdf.js viewer on the content host; citation highlighting through its text layer; native browser viewer as an option; viewable immediately | PdfPig (Apache 2.0), pdf.js (Apache 2.0) | Version 1 |
| Word | `.docx` | Open XML SDK: paragraphs, headings, tables, lists, images | Reading-view HTML rendered site-locally from the block model | DocumentFormat.OpenXml (MIT) | Version 1 |
| Rich Text | `.rtf` | Built-in RTF tokenizer and converter (text, bold, italic, lists, tables) | Reading-view HTML rendered site-locally from the block model | None (own implementation) | Version 1 |
| Markdown | `.md`, `.markdown` | Stored as text | Rendered HTML with the same renderer as pages | Markdig (BSD-2) | Version 1 |
| Plain text | `.txt`, `.log`, `.csv`, `.tsv` | Stored as text | Monospace view; CSV/TSV as a table; viewable immediately | None | Version 1 |
| HTML | `.html`, `.htm` | Parsed with AngleSharp; tag-stripped text with heading detection | Sanitised with HtmlSanitizer, shown as an inert document on the content host (site-local render) | AngleSharp (MIT), HtmlSanitizer (MIT) | Version 1 |
| Images | `.png`, `.jpg`, `.gif`, `.webp` | Metadata only (OCR is a planned extension) | Native, served from the content host; viewable immediately | None | Version 1 |
| SVG | `.svg` | Metadata only | Sanitised (HtmlSanitizer, SVG rules) as an inert document on the content host, or served as an image from the content host | AngleSharp, HtmlSanitizer | Version 1 |
| Excel | `.xlsx` | Open XML SDK: sheet by sheet, row text | Table view per sheet | DocumentFormat.OpenXml (MIT) | Planned (phase 5) |
| PowerPoint | `.pptx` | Open XML SDK: slide titles and body text, notes | Slide outline with embedded images | DocumentFormat.OpenXml (MIT) | Planned (phase 5) |
| OpenDocument | `.odt`, `.ods`, `.odp` | ZIP plus XML parsing with `System.IO.Compression` and `System.Xml` | Reading-view HTML / table / outline | None | Planned (phase 5) |
| Legacy binary Office | `.doc`, `.xls`, `.ppt` | Not supported; stored and downloadable | Download only | - | Not planned (product decision; revisit if an estate of legacy files needs indexing) |

Anything else is accepted as an opaque file: stored, versioned, downloadable, but not indexed. The
`ITextExtractor` and `IDocumentRenderer` interfaces are the extension points; adding a format is
adding two classes and a registration.

### Why no external converter

Tools such as LibreOffice or Ghostscript would give pixel-accurate rendering, but they are large,
carry licences outside the policy, and are awkward to ship and sandbox in an offline bundle. The
reading-view approach (faithful text, headings, lists, tables and images; not exact page layout)
is sufficient for a documentation portal, and the original file is always one click away. See
[ADR-0011](decisions/ADR-0011-document-rendering.md).

## Viewing in the browser

The rule for everything that is not plain text: **converted or uploaded markup is never placed
in the application's own DOM.** It is served from a separate **content host** and displayed inside
an `<iframe sandbox>`. See [ADR-0012](decisions/ADR-0012-content-isolation.md).

### The content host

- The content host is a **different host name** from the application (for example
  `docs-content.example` beside `docs.example`), not merely a different port: browsers do not
  isolate cookies by port, so a second port on the same host would still receive the session
  cookie. The application cookie is host-only (no `Domain` attribute), so it is never sent to the
  content host.
- The content host never sees the session. Authorisation is transferred by a **content
  capability**: when the application decides a user may view a document, it issues a short-lived
  (minutes), narrowly scoped token bound to that document version, signed with the data-protection
  key ring. The capability is a **path prefix**: the frame URL is
  `https://content-host/c/{capability}/{version}/index.html` and every sub-resource inside the
  document (images extracted from a DOCX, page images, the PDF bytes) is referenced by a **relative
  URL**, so it resolves under the same capability prefix without any script having to append a
  token. This is what lets inert documents, which have no script, load their images. The content
  host sends `Referrer-Policy: no-referrer` so capabilities never leak through referrers. Knowing a
  blob hash grants nothing. Capabilities are not cached by shared caches (`Cache-Control: private,
  no-store`).
- **Capability refresh.** A long-lived viewer (a large PDF with range requests) outlives a
  capability. A viewer frame has an **opaque origin**, so the parent cannot target it by origin
  with `postMessage`, and posting to `*` would deliver a capability to whatever the frame had
  navigated to. The handshake therefore runs the other way: on load, the viewer script creates a
  `MessageChannel` and posts one end to `window.parent` with the application origin as the target;
  the parent accepts it only if `event.source` is the frame's own `contentWindow`, accepts **one
  port per frame load** and binds it to the document version it opened the frame for, and
  thereafter sends refreshed capabilities over that private channel. `event.source` stays equal to
  `contentWindow` after the frame navigates, so a second handshake from the same frame is refused
  and the frame is torn down; pdf.js is configured to open external links in a new window (which
  the sandbox blocks), never by navigating the frame. Every refresh re-runs the access policy for
  the document, so a revoked user's long-lived viewer stops at the next refresh. pdf.js is also
  configured with a custom range transport whose requests substitute the latest capability prefix,
  since stock pdf.js binds one document URL for the life of the view.
- **Original-file downloads** are served by the application host with `Content-Disposition:
  attachment`, `X-Content-Type-Options: nosniff` and `Content-Security-Policy: default-src 'none';
  sandbox`, so an uploaded HTML or SVG file opened from a download link can never execute on the
  application origin. Images embedded in Markdown pages (page attachments, including SVG) are
  served **from the content host** by capability, never inline from the application host.
- Two kinds of page are served from the content host, with different policies:

| Kind | Content | Sandbox attributes | Content Security Policy |
|------|---------|--------------------|-------------------------|
| **Inert document** | Reading-view HTML from the block model; sanitised uploaded HTML and SVG; text and CSV views | `sandbox` with no `allow-scripts` and no `allow-same-origin` | `default-src 'none'; img-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors <application origin>` |
| **Viewer** | Bundled pdf.js (and later Mermaid), loading data by capability | `sandbox="allow-scripts"` (no `allow-same-origin`; the frame runs in an opaque origin) | `default-src 'none'; script-src 'self'; worker-src 'self' blob:; connect-src 'self'; img-src 'self' blob: data:; style-src 'self' 'unsafe-inline'; font-src 'self'; frame-ancestors <application origin>` |

  Viewer code is Alexandria's own bundled asset; uploaded content never executes as script in
  either kind of page. Because the viewer frame has an **opaque origin**, its module scripts, its
  worker and its data requests are cross-origin fetches: the content host answers them with
  `Access-Control-Allow-Origin: *` on viewer assets and capability-scoped data only (never on
  anything that depends on a cookie, of which there is none), exposes `Content-Range`,
  `Accept-Ranges` and `Content-Length` so that pdf.js range loading works, and pdf.js is configured
  for a blob-URL worker. Whether `'self'` in the viewer policy matches the URL origin inside an
  opaque-origin frame, and whether blob-URL workers construct there, differ between browsers and
  are **verified in a real browser as part of the test suite** for Chrome, Edge and Firefox: a PDF
  loads with range requests, a citation highlights, a capability refresh over the message channel
  succeeds, a second handshake from a navigated frame is refused, a DOCX reading view with
  extracted images loads under the inert policy (the same `'self'` question applies to it), a
  citation whose location scheme differs falls back to the quoted text, a download of an uploaded
  HTML file does not execute, and the frame cannot reach the application session or API (Mermaid
  rendering joins the suite when it is added). If a browser fails the `'self'` check, the policy
  names the content host origin explicitly instead.

### Viewer behaviour

- **Office, RTF and OpenDocument** are never sanitised as input HTML. The extractor produces the
  block model, and the renderer emits HTML from that closed set of block types, so only known
  elements with known attributes can ever appear. Rendering happens site-locally on demand and the
  result is cached (`RenderedArtifact`).
- **Uploaded HTML and SVG** are the only cases where arbitrary markup enters, and they go through
  AngleSharp (a spec-compliant HTML5 parser) and HtmlSanitizer, both MIT, rather than an in-tree
  sanitiser, at the site that displays them.
- **Markdown pages and `.md` uploads** are rendered by Markdig with raw HTML disabled **and
  without the generic-attributes extension**, so no attribute can be injected through Markdown
  syntax; link URLs pass a scheme and host allow-list (`https:` to the application and content
  hosts, internal page and document links, `mailto:`), and image URLs are rewritten to the content
  host, which removes `javascript:` and external URLs. The result may be shown in the application
  DOM. Mermaid is a later-phase feature; when added, Mermaid blocks render in a viewer frame with
  Mermaid's strict security level, because Mermaid parses user text.
- **Assistant answers** use the same Markdown renderer with two further restrictions: **image
  syntax is not rendered at all** (it is shown as plain text), because the model cannot produce a
  valid capability and an image would only ever be an exfiltration or request-forgery vector; and
  **no URL text written by the model is ever used**. The only links in an answer are the `[n]`
  citation markers, which the UI resolves from the persisted `Citation` rows to page and document
  ids. A Markdown link in the model's output is shown as its link text only, because even an
  "internal" path chosen by the model (`/p/{some page}/{anything}`) can carry data to whoever can
  read that page's view log.
- **PDF** is shown by the bundled pdf.js viewer. The browser's native viewer is an option, but it
  is often disabled by group policy on managed desktops and cannot highlight cited text.
- **Citations** carry the chunk's generation, ordinal and location, so the viewer scrolls to and
  highlights the cited text (by source-structure block id in the reading view, by page and text
  span in pdf.js), falling back to a `QuotedText` search when the location scheme differs.
- The application origin sends a strict Content Security Policy: `script-src 'self'` plus a nonce
  for the inline import map and any inline script (the Blazor script file itself loads under
  `'self'`; version 1 ships no WebAssembly on the application origin, and a component that needed
  it would add `'wasm-unsafe-eval'` explicitly), `style-src 'self'` (syntax highlighting emits CSS
  classes, never inline styles), `img-src 'self' <content host>` (`'self'` for the
  application's own branding and icons, the content host for every content image),
  `connect-src 'self'` (the application's own circuit and API; frames talk to the content host from
  inside their own policy), `frame-src <content host>`, `object-src 'none'`.

## Pages and the editor

- Pages are Markdown with a small set of extensions: tables, task lists, fenced code with syntax
  highlighting (server-side, ColorCode), and wiki links (`[[Page Title]]`) that resolve within the
  project. Mermaid diagrams are a later-phase addition.
- Page URLs are **id-based** (`/p/{id}/{slug}`): the slug is cosmetic and need not be unique, so
  renames, moves and conflict resolution never change another page's URL
  ([ADR-0014](decisions/ADR-0014-id-based-page-urls.md)).
- The editor is a split view (Markdown source, live preview) built as a Blazor component with a
  plain `<textarea>` enhanced by a small amount of JavaScript interop for keyboard shortcuts and
  image paste. No third-party editor framework is required. Because the editor runs over the
  Blazor circuit, a dropped circuit would otherwise lose unsaved text, so the same interop
  **autosaves the draft in the browser** (`localStorage` on the application origin, keyed by page
  and base revision, every few seconds and on every pause in typing), offers to restore it when
  the editor reopens on the same base revision, and clears it on save or discard. The draft never
  leaves the user's machine; a site setting turns the autosave off for shared workstations, where
  a draft left in the browser profile would be readable by the next user.
- Saving creates a `PageRevision` whose `ParentRevisionId` is the revision the editor loaded. If
  the current revision moved meanwhile (another user, or replication), the save is rejected with a
  three-way diff (DiffPlex, Apache 2.0, for line diffs; the merge itself is in-tree) so the author
  can merge. A merge revision names every effective head (one as parent, the rest as merged-from),
  which resolves the conflict at every site by rule P-4 in
  [convergence-rules.md](convergence-rules.md#projections); a
  conflict with three or more heads resolves in one merge.
- Deleting a page records the revision heads the deleter could see; a revision written elsewhere
  during a partition that the deleter never saw keeps the page live and flagged, rather than being
  lost, while two deletes that together saw every head delete the page (rule in the replication
  document).
- Moving a page to another project moves its **subtree**: the UI writes every descendant's
  `ProjectId` register in one transaction. A child added at the peer during the move is left behind
  as a displaced root in the old project and flagged by the tree rule; the editor re-parents it.
- History view lists revisions with diffs and allows restore (which creates a new revision).
- Attachments are uploaded through the same blob pipeline and ingested like documents.

## Export and import

Any project (or the whole site) can be exported to a portable archive: a ZIP containing a JSON
manifest, pages as Markdown with front matter, documents in their original format and the revision
history. The archive imports into another Alexandria instance, which makes it the tool for moving
content between networks that have no link at all, as well as for migration and for long-term
archival independent of the database format.
