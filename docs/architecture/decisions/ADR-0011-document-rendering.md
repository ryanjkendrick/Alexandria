# ADR-0011: Document rendering without external converters

**Status:** Accepted
**Date:** 2026-10-29

## Context

Uploaded PDF, DOCX, RTF, TXT and Markdown files (and more) must be readable in the browser.
Pixel-accurate rendering of Office formats normally requires a full office suite or a commercial
library. The dependency policy excludes copyleft and proprietary components, and offline bundles
should stay small.

## Options considered

1. **Convert everything to PDF server-side with LibreOffice**, then show in the browser. Accurate,
   but a multi-hundred-megabyte dependency under MPL/LGPL, a headless process to sandbox, and slow
   on large files.
2. **Commercial .NET rendering libraries.** Accurate, but licence terms excluded by policy.
3. **Browser-native PDF viewing plus server-side conversion to HTML for other formats** using
   permissively licensed parsers (Open XML SDK, PdfPig) and in-tree converters (RTF,
   OpenDocument), producing a faithful reading view rather than exact page layout.

## Decision

Option 3. PDFs are rendered by a bundled pdf.js viewer (Apache 2.0) inside the sandboxed content
frame, which works where group policy disables the browser's native viewer and provides a text
layer for citation highlighting; the native viewer remains an option. DOCX, RTF, ODT, XLSX and
PPTX are converted by extracting a block model and generating HTML from it (tables, lists,
headings, images, code) by Alexandria itself. The rendering is **site-local and produced on
demand** at whichever site displays the document (first view, arrival by replication, after a
restore), cached outside the blob pool and regenerated when evicted; it is neither replicated nor
backed up, because every site holds the extractor and the block ids it emits are deterministic, so
citations resolve identically everywhere. Markdown and text are rendered directly. Uploaded HTML
is the only input markup and is handled under [ADR-0012](ADR-0012-content-isolation.md). The
original file is always downloadable immediately; block-rendered formats become viewable when
their first render completes.

## Consequences

- No external converter is spawned. Extraction runs in Alexandria's own short-lived **extraction
  child process** (no database or network access) under a wall-clock limit and a memory limit
  enforced by the parent, because .NET cannot bound memory per task inside a process; a hostile
  file can only take down that disposable child. This holds on both database providers.
- Rendering fidelity for complex Office layouts (text boxes, floating objects, tracked changes)
  is reduced; the design accepts this for a documentation portal.
- The same conversion output drives text extraction for search, so what users read is what the
  assistant retrieves.
- Legacy binary formats (`.doc`, `.xls`, `.ppt`) are stored and downloadable but not rendered in
  version 1.
- OCR for scanned PDFs is a planned extractor extension, not part of the rendering path.
