# Workbench

- Use **Open PDF** or launch Pagivault with a file path. Owner-authenticated encrypted PDFs open for inspection. Malformed and unsupported inputs surface an error.
- Use the viewer controls to change pages, zoom, fit the page or rotate. Select a logical tag to inspect it and highlight supported associations. Click marked page content to select its tag when the hit is unique.
- In **Objects**, open the trailer, catalog or selected tag, or enter an object identifier. Follow a reference from the dropdown. The stream viewer shows only the dictionary.
- **Findings** includes the rule result, evidence, guidance, technical reference and scope. Use **Export report** to write JSON, HTML or Markdown locally. The checks cover selected syntax and metadata properties and leave semantic review to the user.
- Choose **Edit in memory** to start an editing session. In **Edits**, change catalog language or a selected figure's alternate description. For supported sibling lists, move a tag one place at a time. Undo and redo are available from this tab and with Ctrl+Z or Ctrl+Y.
- **Save PDF as** requires a new filename. The export is reopened and compared to the edit state and original page appearance before publishing. Esc requests cancellation between page comparisons. Open the exported copy to inspect the result.

## Supported case boundaries

Page overlays use PDFium's approximate bounds for top-level text, paths and images with matching page-scoped MCIDs and ParentTree owners. Unresolved and ambiguous associations are shown separately. Forms, stream-scoped and annotation associations, elements spanning other pages and descendant union overlays are outside the current mapping.

Editing supports coherent unencrypted and unsigned PDFs without forms. Reordering supports all-structure sibling lists under a document, part, section or division. It changes logical sibling order and requires human review of the resulting meaning. PDF 2.0 namespace-based mappings, certified PDFs, interactive forms and damaged PDFs require wider verification.

The app uses one document session at a time. Recent file history, drag-and-drop, text search, thumbnails, assistive-technology compatibility checks, and a production installer remain future work.
