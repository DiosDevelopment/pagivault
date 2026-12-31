# Changelog

## 1.6.0

- Replace a compatible authored tag role across the document in one undoable edit.
- Move nested section branches while preserving their original page and marked-content associations.
- Split a section before a child, retaining its earlier children and creating a following section.
- Merge adjacent compatible sections and retain the order of their existing children.
- Review the authored reading sequence across pages, track backward jumps, and navigate from a content entry to its page.

## 1.5.0

- Change compatible paragraph, heading, and section tag roles and save a verified copy with the original marked content preserved.
- Remove empty section tags from the logical structure, with Undo and Redo in the desktop app.
- Inspect a tag's associated files, including Unicode names, relationships, and embedded stream metadata.
- Inspect authored tag attributes and ClassMap assignments with their owners, object references, and revision numbers.
- Follow the role mappings for a tag across aliases and namespaces, with evidence for cycles and unreadable entries.

## 1.4.0

- Added an in-app semantic HTML preview with rendered and source views and export of the same draft.
- Added local read-aloud for tagged pages and documents using installed Windows desktop voices.
- Added reading-order overlays for supported native text and images in nested Form XObjects.
- Added a sortable comparison of logical order, content-stream order, and estimated visual order on the current page.
- Added per-tag visual inversion counts and navigation to the affected tags in the Inspector.

## 1.3.2

- Added a document-wide effective image DPI inventory with per-page results and notices for incomplete coverage. The page inspector remains available.
- Added rendered reading-order review for existing tagged PDFs, including undoable sibling drag moves. Automatic-tag review now supports rendered proposal regions, scoped Form text, and edits to order and selected roles before approval.

## 1.3.1

- Added image resolution inspection for TIFF, JPEG, PNG, BMP, and GIF, including per-frame TIFF metadata and an unspecified result when physical DPI is absent.
- Added effective PDF image DPI calculation from pixel dimensions and placed size, including supported inline images and images inside standard Form XObjects.
- Added PDF chapter bookmarks with navigation, Undo and Redo, and verified Save As.
- Added selected-area OCR, searchable scan regions, and UTF-8 OCR text export.
- Improved inspection, native text editing, automatic tagging, and searchable OCR on PDFs with supported inline images. Added direct root ParentTree owner repair.

## 1.3.0

- Added automatic tagging for supported untagged PDFs, with a reading-order proposal, explicit approval, and verified Save As.
- Added font metrics and character mappings for the 14 standard PDF fonts, expanding original-font editing, extraction, and tag proposals for supported text.
- Added searchable English OCR for supported image-only scans, with whole-document and selected-page output.
- Added marked-content inspection and verified repairs for supported Form and annotation ownership. Added link label and destination review, link description edits, and supported widget association repair.
- Added annotation tab-order inspection, keyboard review, and supported order editing. Expanded tag navigation and supported moves, wraps, and unwrapping.

## 1.2.0

- Added an active PDF object browser and JSON export for individual indirect objects.
- Added tag search, category navigation, orphaned-tag reports, bulk heading edits, and verified moves, wraps, and unwrapping for supported structure tags.
- Added page ParentTree inspection and verified repair for an unambiguous missing owner.
- Added table grid inspection, header scope and span editing, and explicit header associations.
- Added a tagged reading-order preview, semantic HTML export, and tagged table export to CSV and XLSX.
- Added evidence navigation, findings comparison, and versioned local review profiles with severity and exclusion policies.

## 1.1.0

- Prepared source-available terms for the first public distribution, with free personal use and a one-time commercial royalty for businesses above USD 100,000 in annual gross revenue.
- Redesigned the Windows workbench and title bar.
- Added in-page text editing, English OCR, and manual text-region replacement with verified Save As.
- Added PNG, JPEG, TXT, HTML, and editable DOCX export.
- Added viewing-only compatibility for additional PDF structures, linearized PDF support, and OCR editing copies.
- Added x86 and x64 portable ZIPs and per-user Windows installers.

## 1.0.0

- Isolated desktop and CLI PDF processing in a capability-free Windows AppContainer with a Job Object, bounded IPC and cancellation.
- Added document tabs, thumbnails, marked-text search, zoom and rotation, keyboard controls and opt-in recent paths.
- Added ASCIIHex and ASCII85 content decoding and page-tree consistency checks.
- Added a per-user MSI alongside the portable ZIP. Both include the desktop, CLI and MIT license and use Windows-provided components.
- Added production verification for malformed inputs, sandbox access, resource bounds, performance and the installer lifecycle.

## 0.5.0

- Built a standalone Windows package containing the desktop and CLI executables, with no third-party binaries or separate runtime packages.
- Added compressed cross-reference and object stream support, table inspection, reversible accessibility edits and evidence reports.
- Added JSON commands for inspection, structure, validation, batch review, structural and visual diff, privacy and diagnostics.
- Added staged EOF repair and opt-in first-party semantic suggestions using supported marked caption text and page geometry.
- Verified the Windows PDF gate, the feature and CLI regression suite, and independent browser-produced PDF inspection.

## 0.1.0 development

- Added a standalone Windows x64 workbench with first-party classic PDF inspection and incremental structural edits, using Windows-provided rendering. The portable package contains only the MIT executable and license.

- Added a local PDF inspection workbench with a PDFium viewer and qpdf-backed object and logical structure inspection.
- Added bounded marked-content overlays, scoped accessibility checks and JSON, HTML and Markdown report exports.
- Added reversible language, figure description and limited sibling order edits with verified Save As.
- Added generated fixtures, an executable feasibility gate and a reproducible Python archive build.
