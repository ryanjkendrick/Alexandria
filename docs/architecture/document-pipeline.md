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
| **Derivation generation** (chunks for search and retrieval) | The worker at the **origin site** of the revision or version | Replicated, immutable, identified by its inputs | `DerivationGeneration`, `Chunk` tables |
| **Rendered view** (reading-view HTML and extracted images for block-rendered formats) | A **site-local render job** at whichever site needs to display the document: on first view (cache miss), on arrival by replication, after a restore or seed | Site-local cache, regenerated on demand, evicted by size and age | `<data-root>/cache/rendered/`, tracked by `RenderedArtifact` |

Rendered views are deliberately not replicated and not backed up: they are large, derived, and
every site has the extractor needed to rebuild them. Because block ids are deterministic for a
given extractor version and input, a `Citation.Location` produced at one site resolves to the same
block in a view rendered at another. The rendered cache is kept **outside the blob pool** so the
blob garbage collector, which derives liveness from replicated rows, never sees or deletes it.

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
   each file, on both database providers. The child has no database access and no network: it
   receives the blob path and format hint, writes an `ExtractedDocument` (an ordered list of
   blocks: heading, paragraph, list item, table cell, code, image reference, each with a
   deterministic block id and a location) to a bounded output file, and exits. The parent enforces
   a wall-clock limit and a memory limit. The memory limit is a Windows job object, or on Linux a
   cgroup v2 `memory.max` (via a delegated subtree or `systemd-run`) together with
   `DOTNET_GCHeapHardLimit` in the child; `RLIMIT_AS` is **not** used because the .NET garbage
   collector reserves a large virtual range at start-up and a realistic address-space limit stops
   the child from starting. On breach the parent kills the child and quarantines the version
   (`Failed: resource limit`). .NET cannot cap memory per task or abort a thread inside a process,
   so this is the only way a hostile file can be contained; it holds for the SQLite all-in-one
   deployment as much as for PostgreSQL. ZIP containers are opened with entry-count and
   decompression-ratio limits; all XML parsing uses `DtdProcessing.Prohibit` and a null resolver.
   Format is determined from magic bytes first and the file extension second. The same child
   process is used by the render job at any site.
4. **Chunk and publish.** Blocks are grouped into chunks of roughly 400 to 600 tokens, counted
   with a fixed, model-independent tokenizer whose identity is part of the generation's
   `ConfigHash`, splitting on headings first and paragraphs second, with a one-sentence overlap;
   chunk length is also capped at the shortest trained context of the embedding models in use
   (512 tokens for many 300M-class models), which the embedding profile declares. Each chunk keeps
   its heading trail. The chunks form a **derivation generation** (see below); the generation, its
   chunks, the full-text index entries, one `PublishGeneration` change for replication and one
   `IndexChange` event are committed in a single transaction. The source is now **lexically
   searchable**. This stage never waits for the inference pool.
5. **Embed.** An `EmbedJob` batches the generation's chunks to the pool's embedding instances at
   the bulk priority class, into the site's **active** embedding space (and into a warming space if
   one is being backfilled), and stores vectors keyed by `EmbeddingSpaceId`. When **every** chunk of
   the generation has a vector in a space, one `PublishEmbeddings` change (vector array as a blob)
   and one `IndexChange(EmbeddingsComplete)` event are committed together; nothing is emitted per
   batch, so a partially embedded generation never serves vector queries. This stage is retried
   independently with back-off; if no embedding instance exists (a portal without the assistant,
   or phase 1), the job simply stays queued and the source remains lexically searchable. The
   source is **semantically searchable** in a space once that event has been consumed.

`IngestionState` tracks readable, viewable, lexical and semantic states independently and the UI
shows them.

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
ChunkerVersion, ConfigHash)`, is immutable once complete, and owns its chunks (chunk id = hash of
generation id and ordinal). `ConfigHash` covers every input that influences the output, including
the chunk-size tokenizer and the chunk length cap. Each generation also records an **output
hash** over its chunk texts and locations. Two sites that derive the same generation should produce
identical rows and the second `PublishGeneration` is a no-op. If the output hashes differ, the
sites must still converge, so the publication from the **origin site of the source** wins (ties by
lowest site id): the losing site replaces its chunks with the winner's, discards any embeddings it
derived from the losing text, re-embeds, and raises an alert naming the source so the
platform-dependent extraction (text normalisation, for instance) is fixed rather than hidden.

During a rolling upgrade, two sites can hold two generations for one revision; both are kept.
Activation has two parts:

- The **lexically active** generation of a revision is a global projection: the complete
  generation with the highest version tuple, ties by identifier. Every site activates the same one
  once both have arrived.
- The **semantically active** generation of a revision in a given embedding space is site-local:
  the newest complete generation **of that same revision** that is fully embedded in that space.
  An extractor or chunker upgrade therefore does not drop a revision out of vector search; the
  previous generation keeps serving vector queries until the new one is embedded. (This does not
  extend across revisions: a new revision has no vectors until embedded, as described above.)

Retired generations are kept while any `Citation` references them (citations record the
generation and ordinal) and while the retention window runs, then garbage-collected.

Ownership and eligibility are never written onto chunks: they are resolved from the current source
entity at query time ([data-model.md](data-model.md#search-eligibility)). A delayed ingestion
result therefore cannot restore an old project assignment after a move.

### Re-ingestion and embedding-space migration

Re-ingestion is triggered when an extractor or chunker version changes (a new generation for
every current revision) or when the embedding model changes (a new embedding space). It is
throttled so that a change on a large corpus progresses in the background.

An embedding-space migration needs the old space to keep answering queries for days. That is only
possible if an instance keeps serving the **old** model for query embeddings, so the pool
distinguishes the site's **active** space (queries and new content are embedded into it; at least
one instance, a small CPU instance if nothing else, must serve it) from a **warming** space being
backfilled. New content is embedded into both while the warming space fills. Cut-over, which makes
the warming space active and retires the old one at this site, happens only when every current
live source is fully embedded in the new space, and is an explicit, audited step with a dashboard
estimate of completion. See [ai-assistant.md](ai-assistant.md#model-profiles-and-embedding-spaces).

Expected throughput for a 300M to 600M parameter embedding model at about 500 tokens per chunk is
roughly 50 to 250 chunks per second on a single RTX 3080 and roughly one to a few chunks per second
on CPU. At the design point of one million chunks that is a few hours on the GPU and days to weeks
on CPU, so a deployment with a large existing corpus uses the **initial-ingestion layout** (a
discrete GPU for embeddings) until the backlog clears ([ai-assistant.md](ai-assistant.md#embedding-placement)).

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
  the parent accepts it only if `event.source` is the frame's own `contentWindow`, and thereafter
  sends refreshed capabilities over that private channel. pdf.js is configured with a custom range
  transport whose requests substitute the latest capability prefix, since stock pdf.js binds one
  document URL for the life of the view.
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
  succeeds, a download of an uploaded HTML file does not execute, and the frame cannot reach the
  application session or API (Mermaid rendering joins the suite when it is added). If a browser
  fails the `'self'` check, the policy names the content host origin explicitly instead.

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
- **Assistant answers** use the same Markdown renderer with one further restriction: **image
  syntax is not rendered at all** (it is shown as plain text), because the model cannot produce a
  valid capability and an image would only ever be an exfiltration or request-forgery vector.
  Links in answers are limited to internal page and document targets.
- **PDF** is shown by the bundled pdf.js viewer. The browser's native viewer is an option, but it
  is often disabled by group policy on managed desktops and cannot highlight cited text.
- **Citations** carry the chunk's generation, ordinal and location, so the viewer scrolls to and
  highlights the cited text (by deterministic block id in the reading view, by page and text span
  in pdf.js).
- The application origin sends a strict Content Security Policy: `script-src 'self'` plus a nonce
  for the inline import map and any inline script (the Blazor script file itself loads under
  `'self'`), `img-src <content host>`, `connect-src 'self'`, `frame-src <content host>`,
  `object-src 'none'`.

## Pages and the editor

- Pages are Markdown with a small set of extensions: tables, task lists, fenced code with syntax
  highlighting (server-side, ColorCode), and wiki links (`[[Page Title]]`) that resolve within the
  project. Mermaid diagrams are a later-phase addition.
- Page URLs are **id-based** (`/p/{id}/{slug}`): the slug is cosmetic and need not be unique, so
  renames, moves and conflict resolution never change another page's URL
  ([ADR-0014](decisions/ADR-0014-id-based-page-urls.md)).
- The editor is a split view (Markdown source, live preview) built as a Blazor component with a
  plain `<textarea>` enhanced by a small amount of JavaScript interop for keyboard shortcuts and
  image paste. No third-party editor framework is required.
- Saving creates a `PageRevision` whose `ParentRevisionId` is the revision the editor loaded. If
  the current revision moved meanwhile (another user, or replication), the save is rejected with a
  three-way diff (DiffPlex, Apache 2.0, for line diffs; the merge itself is in-tree) so the author
  can merge. A merge revision names every current head (one as parent, the rest as merged-from),
  which resolves the conflict at every site by the projection rule in the replication document; a
  conflict with three or more heads resolves in one merge.
- Deleting a page records the revision heads the deleter could see; a revision written elsewhere
  during a partition that the deleter never saw keeps the page live and flagged, rather than being
  lost (rule in the replication document).
- History view lists revisions with diffs and allows restore (which creates a new revision).
- Attachments are uploaded through the same blob pipeline and ingested like documents.

## Export and import

Any project (or the whole site) can be exported to a portable archive: a ZIP containing a JSON
manifest, pages as Markdown with front matter, documents in their original format and the revision
history. The archive imports into another Alexandria instance, which makes it the tool for moving
content between networks that have no link at all, as well as for migration and for long-term
archival independent of the database format.
