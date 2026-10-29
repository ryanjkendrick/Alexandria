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
    R --> J[Enqueue IngestJob]
    J --> D[Detect format<br/>magic bytes then extension]
    D --> X[Extract text and structure<br/>in the worker process]
    X --> C[Chunk]
    C --> E[Embed via Inference Host]
    E --> I[Write chunks, embeddings,<br/>full-text index, ChunksReplaced change]
    I --> F[Mark indexed]
```

### Stages

1. **Store.** Uploads go to a plain multipart HTTP endpoint (not through the Blazor circuit, which
   is slow and size-limited for large files) and are streamed to a temporary file while the
   SHA-256 is computed. If the hash exists, the temporary file is discarded. Upload size limits and
   media-type allow-lists are enforced here. An optional scanning hook (`IUploadScanner`) lets
   deployments plug in a virus scanner via ICAP or a command line.
2. **Record.** Metadata rows and the `Change` row are committed atomically.
3. **Detect.** Format is determined from magic bytes first (ZIP containers are inspected for
   `word/document.xml`, `content.xml` and so on) and the file extension second. Mismatches are
   logged and the content-based result wins.
4. **Extract.** The matching `ITextExtractor` produces an `ExtractedDocument`: an ordered list of
   blocks (heading, paragraph, list item, table cell, code, image reference) each with a location
   (page number for PDF, block index for Office formats, line for text). Extraction runs in the
   **worker process**, not in the web process, under a watchdog: .NET cannot cap memory per task
   or abort a thread, so a malformed or hostile file must be allowed to kill only a disposable
   process. The watchdog enforces a wall-clock limit and a process memory limit, kills the worker
   on breach, quarantines the version (`Failed: resource limit`) and restarts the worker. ZIP
   containers are opened with entry-count and decompression-ratio limits; all XML parsing uses
   `DtdProcessing.Prohibit` and a null resolver.
5. **Chunk.** Blocks are grouped into chunks of roughly 400 to 600 tokens, splitting on headings
   first and paragraphs second, with a one-sentence overlap. Each chunk keeps its heading trail
   ("Chapter 3 > Installation > Prerequisites") so retrieval results are self-describing. Chunk
   identifiers are deterministic (source version, chunker version, ordinal), so ingesting the same
   version anywhere yields the same rows.
6. **Embed.** Chunks are batched to the inference host `/v1/embeddings` endpoint. Embeddings are
   stored with the `ModelId` that produced them.
7. **Index.** Chunks are written with their full-text index entries; the in-process vector index is
   updated incrementally; one `ChunksReplaced` change is logged for replication.

Ingestion runs at the origin site of a revision or version; peers receive the chunks by
replication and only re-embed if their embedding model differs.

### Re-ingestion

Re-ingestion is triggered when an extractor, chunker or embedding model version changes. It is
throttled so that a model change on a large corpus progresses in the background, and the previous
model's embeddings stay live until the new set is complete, so search never degrades to a mix of
models. Expected throughput for a 300M to 600M parameter embedding model at about 500 tokens per
chunk is roughly 200 to 500 chunks per second on a single RTX 3080 and roughly 1 to 3 chunks per
second on CPU. At the design point of one million chunks that is about an hour on the GPU and
days to weeks on CPU, so the embedding model is placed on a GPU for any corpus above about 50,000
chunks and the dashboard shows an estimated completion time.

## Supported formats

| Format | Extensions | Extractor | Viewer | Dependency | Status |
|--------|-----------|-----------|--------|------------|--------|
| PDF | `.pdf` | PdfPig text extraction with reading-order heuristics | Bundled pdf.js viewer in a sandboxed frame; citation highlighting through its text layer; native browser viewer as an option | PdfPig (Apache 2.0), pdf.js (Apache 2.0) | Version 1 |
| Word | `.docx` | Open XML SDK: paragraphs, headings, tables, lists, images | HTML generated from the extracted block model (reading view) | DocumentFormat.OpenXml (MIT) | Version 1 |
| Rich Text | `.rtf` | Built-in RTF tokenizer and converter (text, bold, italic, lists, tables) | HTML generated from the block model | None (own implementation) | Version 1 |
| Markdown | `.md`, `.markdown` | Stored as text | Rendered HTML with the same renderer as pages | Markdig (BSD-2) | Version 1 |
| Plain text | `.txt`, `.log`, `.csv`, `.tsv` | Stored as text | Monospace view; CSV/TSV as a table | None | Version 1 |
| HTML | `.html`, `.htm` | Parsed with AngleSharp; tag-stripped text with heading detection | Sanitised with HtmlSanitizer, shown in the sandboxed frame | AngleSharp (MIT), HtmlSanitizer (MIT) | Version 1 |
| Images | `.png`, `.jpg`, `.gif`, `.webp` | Metadata only (OCR is a planned extension) | Native | None | Version 1 |
| SVG | `.svg` | Metadata only | Sanitised (HtmlSanitizer, SVG rules) in the sandboxed frame, or served as an image | AngleSharp, HtmlSanitizer | Version 1 |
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
in the application's own DOM.** It is served from a separate content origin (a second host name
or port that carries no session cookie) and displayed inside an `<iframe sandbox>` without
`allow-same-origin`. Even a sanitiser bypass therefore cannot reach the user's session, the Blazor
circuit or the API. See [ADR-0012](decisions/ADR-0012-content-isolation.md).

- **Office, RTF and OpenDocument** are never sanitised as input HTML. The extractor produces the
  block model (`ExtractedDocument`), and the renderer emits HTML from that closed set of block
  types, so only known elements with known attributes can ever appear. Images are extracted to
  blobs and referenced by hash on the content origin.
- **Uploaded HTML and SVG** are the only cases where arbitrary markup enters, and they go through
  AngleSharp (a spec-compliant HTML5 parser) and HtmlSanitizer, both MIT, rather than an in-tree
  sanitiser. Hand-written sanitisers are a well-known source of vulnerabilities.
- **Markdown** (pages and `.md` uploads) is rendered by Markdig with raw HTML disabled; the result
  is trusted markup from a closed grammar and may be shown in the application DOM. Mermaid
  diagrams in pages are rendered client-side in the sandboxed frame with Mermaid's strict security
  level, because Mermaid parses user text.
- **PDF** is shown by a bundled pdf.js viewer inside the sandboxed frame. The browser's native
  viewer is an option, but it is often disabled by group policy on managed desktops and cannot
  highlight cited text. Citations link to a page and a text span.
- Converted output is produced once per document version, cached in the blob store under a key
  derived from the source hash and renderer version, and served from the content origin after
  authorisation of the referencing document.
- **Citations** carry the chunk's location, so the viewer scrolls to and highlights the cited text
  (by block id in generated HTML, by page and text span in pdf.js).
- The application origin sends a strict, nonce-based Content Security Policy (Blazor Server needs
  a nonce for its own script); the content origin sends `default-src 'none'; img-src 'self';
  style-src 'self' 'unsafe-inline'` (Mermaid and pdf.js need inline styles) and
  `frame-ancestors <application origin>`.

## Pages and the editor

- Pages are Markdown with a small set of extensions: tables, task lists, fenced code with syntax
  highlighting (server-side, ColorCode, MIT), Mermaid diagrams (rendered client-side by a bundled,
  MIT-licensed renderer in the sandboxed frame), and wiki links (`[[Page Title]]`) that resolve
  within the project.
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
