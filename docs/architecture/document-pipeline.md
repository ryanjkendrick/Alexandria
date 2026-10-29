# Document Pipeline

This document covers how content gets into Alexandria, how it is turned into searchable text, and
how it is shown in the browser.

## Content types

| Kind | Source | Editable in Alexandria | Rendered as |
|------|--------|-----------------------|-------------|
| Page | Written in the Markdown editor | Yes | HTML from Markdown |
| Document | Uploaded file | No (upload new version) | Format-specific viewer |
| Attachment | File attached to a page | No | Same viewers as documents |

## Ingestion pipeline

```mermaid
flowchart LR
    U[Upload or page save] --> S[Store blob<br/>SHA-256, dedupe]
    S --> R[Write Document/Page rows<br/>and Change row]
    R --> J[Enqueue ExtractJob]
    J --> X[Extract in disposable<br/>child process]
    X --> C[Chunk and publish generation:<br/>chunks, full-text index,<br/>PublishGeneration change,<br/>IndexChange event]
    C --> F1[Readable and<br/>lexically searchable]
    C --> E[Enqueue EmbedJob<br/>per embedding space]
    E --> V[Embed via Inference Host<br/>retried independently]
    V --> F2[Semantically searchable]
```

### Stages

1. **Store.** Uploads go to a plain multipart HTTP endpoint (not through the Blazor circuit, which
   is slow and size-limited for large files) and are streamed to a temporary file while the
   SHA-256 is computed. If the hash exists, the temporary file is discarded. Upload size limits and
   media-type allow-lists are enforced here. An optional scanning hook (`IUploadScanner`) lets
   deployments plug in a virus scanner via ICAP or a command line.
2. **Record.** Metadata rows and the `Change` row are committed atomically. The document is
   **readable** (viewable and downloadable) from this point.
3. **Extract.** The job runner spawns a **disposable child process** (`alexandria extract`) for
   each file, on both database providers. The child has no database access and no network: it
   receives the blob path and format hint, writes an `ExtractedDocument` (an ordered list of
   blocks: heading, paragraph, list item, table cell, code, image reference, each with a location)
   to a bounded output file, and exits. The parent enforces a wall-clock limit and a process memory
   limit (job object on Windows, cgroup or `RLIMIT_AS` on Linux), kills the child on breach and
   quarantines the version (`Failed: resource limit`). .NET cannot cap memory per task or abort a
   thread inside a process, so this is the only way a hostile file can be contained; it holds for
   the SQLite all-in-one deployment as much as for PostgreSQL. ZIP containers are opened with
   entry-count and decompression-ratio limits; all XML parsing uses `DtdProcessing.Prohibit` and a
   null resolver. Format is determined from magic bytes first and the file extension second.
4. **Chunk and publish.** Blocks are grouped into chunks of roughly 400 to 600 tokens, splitting on
   headings first and paragraphs second, with a one-sentence overlap. Each chunk keeps its heading
   trail. The chunks form a **derivation generation** (see below); the generation, its chunks, the
   full-text index entries, one `PublishGeneration` change for replication and one `IndexChange`
   event are committed in a single transaction. The source is now **lexically searchable**. This
   stage never waits for the inference host.
5. **Embed.** For each embedding space the site serves, an `EmbedJob` batches the generation's
   chunks to the inference host `/v1/embeddings` endpoint and stores vectors keyed by
   `EmbeddingSpaceId`, writing `IndexChange` events as batches land. This stage is retried
   independently with back-off; if the inference host is absent (a portal without the assistant,
   or phase 1), the job simply stays queued and the source remains lexically searchable. The
   source is **semantically searchable** in a space once all its chunks have vectors in that space.

`IngestionState` tracks the three states independently and the UI shows them.

### Derivation generations

A chunk's identifier must identify a deterministic derivation, not just a source. An extractor
upgrade can change text or reading order without changing the chunker, so two sites with
different extractor versions would otherwise write different text under the same identifier and
"idempotent" replacement would silently depend on arrival order.

A **generation** is therefore identified by `(SourceKind, SourceId, ExtractorVersion,
ChunkerVersion, ConfigHash)`, is immutable once complete, and owns its chunks (chunk id = hash of
generation id and ordinal). Two sites that derive the same generation produce identical rows and
the second `PublishGeneration` is a no-op. During a rolling upgrade, two sites can hold two
generations for one source; both are kept, and the **active** generation is selected by a
deterministic rule (complete generation with the highest version tuple, ties by identifier), so
every site activates the same one once both have arrived. Retired generations are kept while any
citation references them and while the retention window runs, then garbage-collected.

Ownership and eligibility are never written onto chunks: they are resolved from the current source
entity at query time ([data-model.md](data-model.md#search-eligibility)). A delayed ingestion
result therefore cannot restore an old project assignment after a move.

### Re-ingestion

Re-ingestion is triggered when an extractor or chunker version changes (a new generation) or when
an embedding space is added (new vectors for the active generation). It is throttled so that a
change on a large corpus progresses in the background. Old generations and old embedding spaces
stay active until the new ones are complete, so search never degrades to a mix. Expected
throughput for a 300M to 600M parameter embedding model at about 500 tokens per chunk is roughly
200 to 500 chunks per second on a single RTX 3080 and roughly 1 to 3 chunks per second on CPU. At
the design point of one million chunks that is about an hour on the GPU and days to weeks on CPU,
so the embedding model is placed on a GPU for any corpus above about 50,000 chunks and the
dashboard shows an estimated completion time.

### Index ownership

The serving process owns every in-memory index and consumes the durable `IndexChange` feed with a
cursor; the worker and the extraction child never touch in-memory state. Details are in
[data-model.md](data-model.md#index-ownership).

## Supported formats

| Format | Extensions | Extractor | Viewer | Dependency | Status |
|--------|-----------|-----------|--------|------------|--------|
| PDF | `.pdf` | PdfPig text extraction with reading-order heuristics | Bundled pdf.js viewer on the content host; citation highlighting through its text layer; native browser viewer as an option | PdfPig (Apache 2.0), pdf.js (Apache 2.0) | Version 1 |
| Word | `.docx` | Open XML SDK: paragraphs, headings, tables, lists, images | HTML generated from the extracted block model (reading view) | DocumentFormat.OpenXml (MIT) | Version 1 |
| Rich Text | `.rtf` | Built-in RTF tokenizer and converter (text, bold, italic, lists, tables) | HTML generated from the block model | None (own implementation) | Version 1 |
| Markdown | `.md`, `.markdown` | Stored as text | Rendered HTML with the same renderer as pages | Markdig (BSD-2) | Version 1 |
| Plain text | `.txt`, `.log`, `.csv`, `.tsv` | Stored as text | Monospace view; CSV/TSV as a table | None | Version 1 |
| HTML | `.html`, `.htm` | Parsed with AngleSharp; tag-stripped text with heading detection | Sanitised with HtmlSanitizer, shown as an inert document on the content host | AngleSharp (MIT), HtmlSanitizer (MIT) | Version 1 |
| Images | `.png`, `.jpg`, `.gif`, `.webp` | Metadata only (OCR is a planned extension) | Native | None | Version 1 |
| SVG | `.svg` | Metadata only | Sanitised (HtmlSanitizer, SVG rules) as an inert document, or served as an image | AngleSharp, HtmlSanitizer | Version 1 |
| Excel | `.xlsx` | Open XML SDK: sheet by sheet, row text | Table view per sheet | DocumentFormat.OpenXml (MIT) | Planned (phase 5) |
| PowerPoint | `.pptx` | Open XML SDK: slide titles and body text, notes | Slide outline with embedded images | DocumentFormat.OpenXml (MIT) | Planned (phase 5) |
| OpenDocument | `.odt`, `.ods`, `.odp` | ZIP plus XML parsing with `System.IO.Compression` and `System.Xml` | Generated HTML / table / outline | None | Planned (phase 5) |
| Legacy binary Office | `.doc`, `.xls`, `.ppt` | Not supported; stored and downloadable | Download only | - | Not planned |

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
  key ring. The frame URL carries the capability; sub-resources the viewer needs (page images,
  the PDF bytes, extracted images) are requested with the same capability. Knowing a blob hash
  grants nothing. Capabilities are not cached by shared caches (`Cache-Control: private,
  no-store`) and are re-issued on expiry by the parent page without user interaction.
- Two kinds of page are served from the content host, with different policies:

| Kind | Content | Sandbox attributes | Content Security Policy |
|------|---------|--------------------|-------------------------|
| **Inert document** | Generated HTML from the block model; sanitised uploaded HTML and SVG; text and CSV views | `sandbox` with no `allow-scripts` and no `allow-same-origin` | `default-src 'none'; img-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors <application origin>` |
| **Viewer** | Bundled pdf.js or Mermaid, loading data by capability | `sandbox="allow-scripts"` (no `allow-same-origin`; the frame runs in an opaque origin) | `default-src 'none'; script-src 'self'; worker-src 'self' blob:; connect-src 'self'; img-src 'self' blob: data:; style-src 'self' 'unsafe-inline'; font-src 'self'; frame-ancestors <application origin>` |

  Viewer code is Alexandria's own bundled asset; uploaded content never executes as script in
  either kind of page. Because an opaque origin cannot use same-origin fetches, viewers receive
  their data URL and capability via the frame URL and load bytes with CORS-enabled requests to
  the content host, and pdf.js is configured for a blob-URL worker. These header and attribute
  combinations are verified in a real browser as part of the test suite: a PDF loads, a citation
  highlights, Mermaid renders, and the frame cannot reach the application session or API.

### Viewer behaviour

- **Office, RTF and OpenDocument** are never sanitised as input HTML. The extractor produces the
  block model, and the renderer emits HTML from that closed set of block types, so only known
  elements with known attributes can ever appear.
- **Uploaded HTML and SVG** are the only cases where arbitrary markup enters, and they go through
  AngleSharp (a spec-compliant HTML5 parser) and HtmlSanitizer, both MIT, rather than an in-tree
  sanitiser.
- **Markdown** (pages and `.md` uploads) is rendered by Markdig with raw HTML disabled; the result
  is trusted markup from a closed grammar and may be shown in the application DOM. Mermaid blocks
  are rendered in a viewer frame with Mermaid's strict security level, because Mermaid parses user
  text.
- **PDF** is shown by the bundled pdf.js viewer. The browser's native viewer is an option, but it
  is often disabled by group policy on managed desktops and cannot highlight cited text.
- Converted output is produced once per document version, cached in the blob store under a key
  derived from the source hash and renderer version, and served from the content host by
  capability.
- **Citations** carry the chunk's location, so the viewer scrolls to and highlights the cited text
  (by block id in generated HTML, by page and text span in pdf.js).
- The application origin sends a strict, nonce-based Content Security Policy (Blazor Server needs
  a nonce for its own script).

## Pages and the editor

- Pages are Markdown with a small set of extensions: tables, task lists, fenced code with syntax
  highlighting (server-side, ColorCode, MIT), Mermaid diagrams, and wiki links (`[[Page Title]]`)
  that resolve within the project.
- The editor is a split view (Markdown source, live preview) built as a Blazor component with a
  plain `<textarea>` enhanced by a small amount of JavaScript interop for keyboard shortcuts and
  image paste. No third-party editor framework is required.
- Saving creates a `PageRevision` whose `ParentRevisionId` is the revision the editor loaded. If
  the current revision moved meanwhile (another user, or replication), the save is rejected with a
  three-way diff (DiffPlex, Apache 2.0, for line diffs; the merge itself is in-tree) so the author
  can merge. This is the same mechanism replication uses for cross-site conflicts.
- History view lists revisions with diffs and allows restore (which creates a new revision).
- Attachments are uploaded through the same blob pipeline and ingested like documents.

## Export and import

Any project (or the whole site) can be exported to a portable archive: a ZIP containing a JSON
manifest, pages as Markdown with front matter, documents in their original format and the revision
history. The archive imports into another Alexandria instance, which makes it the tool for moving
content between networks that have no link at all, as well as for migration and for long-term
archival independent of the database format.
