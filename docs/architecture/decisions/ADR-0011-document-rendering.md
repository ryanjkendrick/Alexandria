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

Option 3. PDFs are served inline and rendered by the browser's built-in viewer. DOCX, RTF, ODT,
XLSX, PPTX, Markdown, HTML and text are converted to sanitised HTML (tables, lists, headings,
images, code) by Alexandria itself and cached per document version. The original file is always
downloadable.

## Consequences

- No external process is spawned to render documents; extraction and conversion run in-process
  under time and memory limits.
- Rendering fidelity for complex Office layouts (text boxes, floating objects, tracked changes)
  is reduced; the design accepts this for a documentation portal.
- The same conversion output drives text extraction for search, so what users read is what the
  assistant retrieves.
- Legacy binary formats (`.doc`, `.xls`, `.ppt`) are stored and downloadable but not rendered in
  version 1.
- OCR for scanned PDFs is a planned extractor extension, not part of the rendering path.
