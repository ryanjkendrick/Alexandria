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
    D --> X[Extract text and structure]
    X --> C[Chunk]
    C --> E[Embed via Inference Host]
    E --> I[Write chunks, embeddings,<br/>full-text index]
    I --> F[Mark indexed]
```

### Stages

1. **Store.** Uploads are streamed to a temporary file while the SHA-256 is computed. If the hash
   exists, the temporary file is discarded. Upload size limits and media-type allow-lists are
   enforced here. An optional scanning hook (`IUploadScanner`) lets deployments plug in a virus
   scanner via ICAP or a command line.
2. **Record.** Metadata rows and the `Change` row are committed atomically.
3. **Detect.** Format is determined from magic bytes first (ZIP containers are inspected for
   `word/document.xml`, `content.xml` and so on) and the file extension second. Mismatches are
   logged and the content-based result wins.
4. **Extract.** The matching `ITextExtractor` produces an `ExtractedDocument`: an ordered list of
   blocks (heading, paragraph, list item, table cell, code) each with a location (page number for
   PDF, paragraph index for Office formats, line for text). Extractors run in-process with a time
   and memory budget; a failing extractor marks the version `Failed` without blocking the rest of
   the queue.
5. **Chunk.** Blocks are grouped into chunks of roughly 400 to 600 tokens, splitting on headings
   first and paragraphs second, with a one-sentence overlap. Each chunk keeps its heading trail
   ("Chapter 3 > Installation > Prerequisites") so retrieval results are self-describing.
6. **Embed.** Chunks are batched to the inference host `/v1/embeddings` endpoint. Embeddings are
   stored with the `ModelId` that produced them.
7. **Index.** Chunks are written with their full-text index entries; the in-process vector index is
   updated incrementally.

Re-ingestion is triggered when an extractor, chunker or embedding model version changes, and is
throttled so that a model change on a large corpus progresses in the background without starving
interactive use.

## Supported formats

| Format | Extensions | Extractor | Viewer | Dependency |
|--------|-----------|-----------|--------|------------|
| PDF | `.pdf` | PdfPig text extraction with reading-order heuristics | Native browser PDF viewer (served inline) | PdfPig (Apache 2.0) |
| Word | `.docx` | Open XML SDK: paragraphs, headings, tables, lists | Server-side conversion to sanitised HTML (reading view) | DocumentFormat.OpenXml (MIT) |
| Rich Text | `.rtf` | Built-in RTF tokenizer and converter (text, bold, italic, lists, tables) | Converted HTML | None (own implementation) |
| Markdown | `.md`, `.markdown` | Stored as text | Rendered HTML with the same renderer as pages | Markdig (BSD-2) |
| Plain text | `.txt`, `.log`, `.csv`, `.tsv` | Stored as text | Monospace view; CSV/TSV as a table | None |
| HTML | `.html`, `.htm` | Tag-stripped text with heading detection | Sanitised HTML | None (own sanitiser) |
| Excel | `.xlsx` | Open XML SDK: sheet by sheet, row text | Table view per sheet | DocumentFormat.OpenXml (MIT) |
| PowerPoint | `.pptx` | Open XML SDK: slide titles and body text, notes | Slide outline with embedded images | DocumentFormat.OpenXml (MIT) |
| OpenDocument | `.odt`, `.ods`, `.odp` | ZIP plus XML parsing with `System.IO.Compression` and `System.Xml` | Converted HTML / table / outline | None |
| Images | `.png`, `.jpg`, `.gif`, `.svg` (sanitised), `.webp` | Metadata only (OCR is a planned extension) | Native | None |
| Legacy binary Office | `.doc`, `.xls`, `.ppt` | Not supported in version 1; stored and downloadable | Download only | - |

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

- **PDF** is streamed with `Content-Disposition: inline` and shown in an `<iframe>` so the browser's
  own viewer handles rendering, search and zoom. Deep links to a page (`#page=12`) are used for
  citations. A download link is always offered as a fallback.
- **Converted formats** are rendered once per document version, sanitised (allow-list of tags and
  attributes, no scripts, no external URLs), cached in the blob store under a derived key, and served
  as part of the Blazor page. Images inside Office documents are extracted to blobs and referenced by
  hash.
- **Citations** carry the chunk's location, so the viewer scrolls to and highlights the cited text
  (by block id in converted HTML, by page in PDF).
- All content is served with a strict Content Security Policy; converted HTML is placed in a
  sandboxed container.

## Pages and the editor

- Pages are Markdown with a small set of extensions: tables, task lists, fenced code with syntax
  highlighting (server-side), Mermaid diagrams (rendered client-side by a bundled, MIT-licensed
  renderer), and wiki links (`[[Page Title]]`) that resolve within the project.
- The editor is a split view (Markdown source, live preview) built as a Blazor component with a
  plain `<textarea>` enhanced by a small amount of JavaScript interop for keyboard shortcuts and
  image paste. No third-party editor framework is required.
- Saving creates a `PageRevision` whose `ParentRevisionId` is the revision the editor loaded. If
  the current revision moved meanwhile (another user, or replication), the save is rejected with a
  three-way diff so the author can merge. This is the same mechanism replication uses for
  cross-site conflicts.
- History view lists revisions with diffs and allows restore (which creates a new revision).
- Attachments are uploaded through the same blob pipeline and ingested like documents.

## Export and import

Any project (or the whole site) can be exported to a portable archive: a ZIP containing a JSON
manifest, pages as Markdown with front matter, documents in their original format and the revision
history. The archive imports into another Alexandria instance, which makes it the tool for moving
content between networks that have no link at all, as well as for migration and for long-term
archival independent of the database format.
