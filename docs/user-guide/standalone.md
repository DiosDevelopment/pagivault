# Windows workbench

## Install or run from a folder

Open the MSI for your Windows architecture to install Pagivault for your Windows account. Open **Pagivault** for x64 or **Pagivault (32-bit)** for x86 from the Start menu. The executables are under `%LOCALAPPDATA%\Programs\Pagivault` for x64 or `%LOCALAPPDATA%\Programs\Pagivault-x86` for x86. To remove the installed app, open **Settings → Apps → Installed apps** and select **Uninstall**.

For a portable copy, extract the ZIP to a folder. Open `Pagivault.exe` for the desktop or run `Pagivault-Cli.exe` from that folder in a terminal. Both distributions run offline using Windows-provided components. The packages are unsigned. Compare the SHA-256 from `Get-FileHash -Algorithm SHA256 <package-path>` with the adjacent `.sha256` file from the same build.

The current software terms are in the package's `LICENSE.txt` and in **Help → Software license**. For business licenses and redistribution permissions, contact **dev653785@gmail.com**. [Licensing guide](../../LICENSING.md)

Use x64 packages on 64-bit Windows 11. The x86 formats target 32-bit Windows 10 22H2 and can also run in the 32-bit subsystem on Windows 11 x64. The x86 build was tested in that subsystem. A native 32-bit Windows host was unavailable. [Microsoft Windows architecture FAQ](https://support.microsoft.com/en-gb/windows/experience/compatibility/32-bit-and-64-bit-windows-frequently-asked-questions)

## Inspect and edit

1. Open or drop a PDF, then select a tag in the structure tree or click a supported marked rectangle on the page. The inspector shows the PDF object, mapped role, page association and supported marked content. For a table it lists rows, headers and data cells, and shows resolved cell attributes such as Scope and ColSpan.
2. Use **Figure /Alt**, **ActualText** or **Language** for supported text properties. **Earlier** and **Later** move a tag one position within its existing supported sibling list. **Undo** and **Redo** affect the local edit session.
3. **Save As** writes a separate PDF after reopening the staged file, checking the edits and comparing page rasters. Incremental edits preserve the earlier PDF revision. They are unsuitable for redaction and metadata removal.
4. **Findings** lists targeted accessibility checks. Select a row to read the evidence. Use **Go to evidence**, double-click or press **Enter** to open its object and associated page where available. **Report** exports JSON, Markdown or HTML. Formal accessibility evaluation requires independent validation and human review.

Choose **Tools → Compare accessibility findings…** and select a baseline PDF. Pagivault compares it with the current open document, including pending edits. Results group introduced and resolved findings and count unchanged findings. Matching uses the rule, review level, evidence text, reference, object and page. A rebuilt document can have different object or page identifiers, which can appear as resolved and introduced pairs. A change from **Review** to **Manual** still requires human review.

### Run a local review profile

Choose **Tools → Run accessibility review profile…** and open a local UTF-8 JSON file of up to 32 KiB. The profile applies organization severity choices and justified exclusions to Pagivault's built-in checks. Reports include the active and excluded evidence, the validator and rule-set versions, and a SHA-256 digest of the profile text with the UTF-8 BOM removed.

```json
{
  "schemaVersion": 1,
  "name": "Editorial review",
  "version": "2026.12",
  "rules": [
    {"rule": "PV-LANG", "severity": "warning"},
    {"rule": "PV-FIGURE", "exclude": true, "reason": "Figures have a separate manual review."}
  ]
}
```

Supported rule IDs are `PV-LANG`, `PV-TITLE`, `PV-STRUCTURE`, `PV-READING-ORDER`, `PV-FIGURE`, `PV-HEADING`, `PV-TABLE-HEADERS`, and `PV-HEADER-ASSOCIATION`. Specify each rule at most once. Severity values are `error`, `warning`, and `info`. Review findings default to error. Manual checks keep their Manual label and informational severity. The `version` field is optional. Each open document can reuse its latest review results until its draft or profile changes.

### Edit heading levels and table header scope

- Select an existing H1–H6 structure tag and choose **Edit → Change heading level…**. Choose a level from 1 to 6. The edit changes the tag role and preserves its content association. Namespaced or role-mapped headings and role-mapped target levels are outside this scope.
- Select a TH tag in a supported table row and choose **Edit → Change table header scope…**. Choose **Row**, **Column**, or **Both**. Pagivault adds or updates a direct Table attribute dictionary and preserves neighboring attributes such as ColSpan. Indirect, array and class-based attributes are outside this scope.
- Select a standard TH or TD tag and choose **Edit → Change table cell span…**. Enter its row and column spans, separated by a comma. Select the Table tag and choose **Tools → Inspect table grid** to see each cell's position, span, and object reference in logical row order.
- Select a standard TH or TD tag and choose **Edit → Assign table headers…**. Enter the object numbers of the associated TH tags in the same table, separated by commas. Use `number:generation` for a nonzero generation. The assignment replaces the cell's existing explicit header list. Pagivault validates each header's unique identifier against the structure IDTree. When identifiers are missing, it can create them and maintain an absent or direct root Names array. Review semantic coverage after assigning the headers. [ISO 32000-1:2008, Table 322](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=565) · [Table 349](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=618)
- Use **Undo**, **Redo**, and **Save verified copy** to manage and publish the draft. Check headings and header associations in context after changing them.

Grid inspection and span editing support directly tagged standard rows and cells, direct Table attributes, and grids up to 256 by 256. A proposed span must result in a complete rectangular grid without overlaps or cells outside the table. These checks cover logical structure. Compare the grid with the rendered table before publishing. The Table attribute model uses RowSpan and ColSpan with a default of one. [ISO 32000-1:2008, Table 349](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=618)

### Inspect page ParentTree associations

Open a page and choose **Tools → Inspect page ParentTree**. The report shows the page object, its StructParents key, and the matching number-tree entry. For each reported MCID, compare the tag objects that claim it with the ParentTree owner. The statuses distinguish missing and invalid owner slots, conflicting tag claims, and mappings to a different object.

The report compares claims from supported logical tags with the page owner array. Stream-local Form XObject mappings, annotation mappings, and verification that every claim is present in the page content stream require separate checks.

To restore a missing mapping, select the affected tag and choose **Edit → Restore missing ParentTree owner**. Pagivault can fill an existing null slot in a direct owner array when exactly one tag claims the MCID, exactly one supported marked-content sequence uses it on the page, and the key belongs exclusively to that page. It supports direct property dictionaries and owner arrays in an indirect number-tree leaf or in the direct root ParentTree produced by automatic tagging. Existing owners, shared keys, XObject paint operators, and ambiguous content prevent repair. The repair is undoable and goes through **Save verified copy**.

### Group or move an existing structure tag

- Drag a tag above or below another tag under the same supported parent. The line marks the insertion point. For keyboard changes, select a tag and use **Edit → Move tag earlier** or **Move tag later**. Both change reading order in the structure tree while keeping the page appearance and marked-content links. Use **Undo** or **Save verified copy** as with other edits.
- Select a standard leaf tag with a resolved page MCID. Choose **Edit → Move tag to a container…**, then enter the object number and optional generation of an existing Sect or Div on the same page. Pagivault appends the tag to that container's children.
- Choose **Edit → Wrap tag in a new container…** and enter **Sect** or **Div** to create a container at the leaf's current position. The child keeps its object number and marked-content relationship. Save and reopen a verified copy before using a newly created container as the target of a separate move.
- Select an existing Sect or Div and choose **Edit → Unwrap single-child container** to remove it from the logical tree and keep its child in place. Pagivault accepts a container with one marked-content leaf, no extra attributes and no outside reference. An incremental save retains the earlier PDF revision.
- Select an empty Part, Art, Sect, or Div and choose **Edit → Remove empty section tag**. The edit preserves its siblings and page content. Pagivault requires a supported structure parent and refuses containers with extra attributes or outside references. The CLI equivalent is `remove-empty-tag <file.pdf> <new.pdf> <container-number> [generation]`. An incremental save retains the earlier PDF revision.

### Inspect marked content

Choose **Tools → Inspect page marked content** to find invalid or repeated marked-content IDs (MCIDs) and paint operators outside recognized marked content or artifacts. The report identifies the page or Form XObject by object number and generation, with decoded byte offsets where available. Page content streams in a `/Contents` array share one scope. Each invoked Form XObject has its own scope, and painting the same form twice does not repeat its MCID definitions. [ISO 32000-1:2008, sections 14.6 and 14.7.4](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=561)

Review the findings with **Tools → Inspect page ParentTree**. The marked-content check inspects page operators, supported inline images, and reachable ordinary Form XObjects. Malformed or unsupported inline images, unresolved resources, cyclic calls, and inspection limits can leave a scope incomplete. Annotation appearances, patterns, and glyph streams are outside this check. Unmarked paint findings identify operators to review. A complete inspection within this scope does not establish accessibility conformance or verify that every MCID has a valid structure owner. The CLI returns `0` for a complete check with no findings, `1` for findings or incomplete coverage, and `2` for an input or command error.

### Inspect Form ParentTree ownership

Choose **Tools → Inspect Form ParentTree** to review the ownership of Form XObjects reached from the current page or claimed by its structure tags. The inspector shows which Form sequences exist, which tags claim them, the claim pages, and what the ParentTree points to. A Form sequence uses the Form's `/StructParents` array and its own MCID. An entire Form referenced as a structure item uses `/StructParent` and a single owner. [ISO 32000-1:2008, sections 14.7.4.2–14.7.4.4](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=569)

Content status and ownership status are shown separately. A matching owner can still claim a missing or duplicate sequence. The inspector reports shared keys, missing slots, invalid references, and claims for Forms that are not invoked on that page. It marks coverage incomplete when content or ownership cannot be established. The `form-owners` CLI returns `0` for a complete check without findings, `1` for discrepancies or incomplete coverage, and `2` for an input or command error.

To restore an empty slot for a Form sequence, select the claiming tag and choose **Edit → Restore missing Form owner**. Leave the prompt blank if the tag has one supported Form claim, or enter the Form object and MCID, such as `26:0 0`. The command requires one valid sequence, one invocation outside artifacts and MCID-bearing markup, and an unshared ParentTree key. It can fill an explicit `null` slot in a direct or unshared indirect owner array referenced from an indirect number-tree leaf with a direct `/Nums` array. It scans ordinary page content, annotation appearances, and nested Form calls on every page. Incomplete coverage in those streams blocks repair. Patterns and glyph streams remain outside invocation coverage. Use Undo or Save verified copy as with other structure edits. Whole-Form and appearance-stream owner repair remain open. The original **Restore missing ParentTree owner** command applies to page MCIDs.

### Inspect annotation ownership

Choose **Tools → Inspect annotation ownership** to find untagged annotations and inspect their ParentTree records. Pagivault checks page membership, exact object references in OBJR claims, and marked-content references in declared normal, rollover, and down appearance streams. For a normal appearance state dictionary, it shows the stream selected by `/AS`. A claim without `/StmOwn` can be associated with an appearance when that stream belongs to one annotation. Shared streams, disconnected references, and incomplete scans require review. [ISO 32000-1:2008, sections 12.5.5 and 14.7.4](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=397)

The report lists declared appearance streams and their mappings. It does not execute annotation actions or emulate interactive rendering. Popup annotations with no structure claims are shown as supporting annotations. Run `annotation-owners` for JSON with an exit code of `0` for a clear inspection, `1` for findings or incomplete coverage, and `2` for an input or command error.

To reconnect an annotation that already has a single OBJR claim, select the claiming tag and choose **Edit → Restore missing annotation owner**. Leave the prompt blank for a single claim or enter the annotation object with optional generation, such as `19:0`. Pagivault fills an explicit `null` value on supported indirect leaves. It can insert a missing mapping into a verified, sorted ParentTree and update the affected branch limits. Insertion requires indirect nodes, direct `/Nums` and `/Kids` arrays, and exact `/Limits` on non-root nodes. For an annotation without `/StructParent`, the command assigns an unused key and advances `/ParentTreeNextKey` as needed. The command requires verified membership on one page and refuses existing owners, conflicting claims or appearance ownership, and unsupported number-tree layouts. Undo and Redo work within the current draft. **Save verified copy** reopens the association and checks that page rasters are unchanged. [ISO 32000-1:2008, section 7.9.7](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=99)

### Associate or move a link annotation

Select the standard **Link** tag that contains the intended link content. Choose **Edit → Associate link annotation** and enter the annotation object number, with an optional generation such as `19:0`. Pagivault adds an OBJR and the corresponding ParentTree entry for a supported unclaimed Link annotation. If the tagged document has no ParentTree and no existing ownership keys or content claims, Pagivault can initialize an empty tree. [ISO 32000-1:2008, section 14.8.4.4.2](https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/PDF32000_2008.pdf#page=597)

For a link annotation with a verified owner, select the new Link tag and choose **Edit → Move link annotation to selected tag**. The command moves the OBJR and its ParentTree owner together. Each destination Link tag may receive one annotation. Action, destination, geometry, and original marked-content associations are preserved. Review the link label in the structure tree and use **Save verified copy** to publish the edit to a new PDF. Both commands support Undo and Redo.

Choose **Edit → Edit link alternate text** to set the selected standard Link tag’s `/Alt` text. Make it specific enough to describe the destination when read on its own. [W3C WCAG technique PDF13](https://www.w3.org/WAI/WCAG22/Techniques/pdf/PDF13.html)

Choose **Edit → Edit link annotation description** on a page with an annotation owned by the selected Link tag. This edits the annotation’s `/Contents` separately from the tag’s `/Alt`. If the tag owns several Link annotations on the current page, use **Tools → Inspect annotation ownership** to find the desired object number. The editor requires a verified OBJR and matching ParentTree owner. Both edits accept Unicode text, support Undo and Redo, and leave the page text and link destination intact when you use **Save verified copy**. Shared string objects are preserved when editing their use in a link. [PDF Association Tagged PDF Best Practice Guide, section 4.2.11](https://pdfa.org/wp-content/uploads/2023/07/Tagged-PDF-Best-Practice-Guide.pdf#page=42)

Use `set-link-alt <file.pdf> <new.pdf> <link-tag[:generation]> <text>` and `set-link-description <file.pdf> <new.pdf> <link-tag[:generation]> <annotation[:generation]> <text>` for the same edits from the CLI.

Open **Findings** to review generic labels such as “Click here,” bare addresses, unreadable labels, and identical labels associated with different recorded destinations. **Go to evidence** opens the Link tag and its page when available. Check the link’s purpose in context before editing its text. [W3C WCAG technique G91](https://www.w3.org/WAI/WCAG22/Techniques/general/G91) · [W3C WCAG technique PDF13](https://www.w3.org/WAI/WCAG22/Techniques/pdf/PDF13.html)

Destination findings open the Link annotation, including annotations outside the tag tree. Pagivault checks local page and view references, named destinations, and the syntax of supported URI, remote go-to and embedded go-to targets. External availability, embedded destination content, viewer actions, and action chains need manual review. Validation runs offline and keeps recorded addresses and action payloads out of the findings text. The same rules appear in CLI `validate`, exported reports, comparisons and review profiles as `PV-LINK-TEXT` and `PV-LINK-DESTINATION`. [ISO 32000-1:2008, sections 12.3.2 and 12.6.4](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=374)

### Review and change annotation tab order

Choose **Tools → Inspect annotation tab order** to see the page’s declared mode, annotation array, and verified structure order. Geometry previews use the page’s rotation and document reading direction. Viewers can differ in how they group overlapping rectangles and which annotations they visit, so check the result in the viewer you expect readers to use. [ISO 32000-1:2008, section 12.5.1](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=390) · [W3C WCAG technique PDF3](https://www.w3.org/WAI/WCAG22/Techniques/pdf/PDF3.html)

Choose **Edit → Change page tab order** for structure, row or column order on PDF 1.5 and later. PDF 2.0 also offers **Annotation array order** and **Widgets first**. A verified structure sequence requires a matching owner for every independent annotation. Use the existing tag move controls to arrange supported siblings in that sequence. For array order, use **Edit → Move annotation in tab order**. In widgets-first mode, move annotations within their widget or non-widget group. **Save verified copy** reopens the order and checks unchanged page appearance. Standard PDF forms are supported for these page-level changes. Protected and XFA documents remain outside the editing scope. [PDF Association Well-Tagged PDF, section 8.9.3.3](https://pdfa.org/wp-content/uploads/2024/02/Well-Tagged-PDF-WTPDF-1.0.pdf#page=43)

Choose **Tools → Review annotation keyboard sequence** to step through the order with **Tab** and **Shift+Tab**. **Enter** opens the focused annotation in the Inspector. This preview keeps PDF link and widget actions inactive.

The CLI commands are `annotation-order <file.pdf> <page> [S|R|C|A|W]`, `set-tab-order <file.pdf> <new.pdf> <page> S|R|C|A|W`, and `move-annotation-tab <file.pdf> <new.pdf> <page> <annotation[:generation]> before|after <sibling[:generation]>`.

### Inspect and repair accessible form fields

Choose **Tools → Inspect form accessibility** to compare AcroForm identifiers and export mapping names with the authored tooltip and pushbutton caption. It lists each widget’s page, description, and structure association. Separate widgets share the label of their terminal field. The report identifies missing labels, unassociated widgets, duplicate field identifiers, and incomplete form trees. Field values and actions stay out of the report. [W3C WCAG technique PDF10](https://www.w3.org/WAI/WCAG22/Techniques/pdf/PDF10.html) · [W3C WCAG technique PDF12](https://www.w3.org/WAI/WCAG22/Techniques/pdf/PDF12.html)

Select a **Form** tag and choose **Edit → Repair form widget association**. Enter the widget’s object number and optional generation from the inventory. Pagivault can attach a verified unclaimed widget or reconnect the selected tag’s existing OBJR to its missing ParentTree owner. A widget with competing ownership requires review. Undo and Redo work in the draft. **Save verified copy** reopens the association and compares page appearance. Signed, certified, and XFA forms remain outside the edit scope.

The CLI commands are `form-accessibility <file.pdf>` and `repair-widget-association <file.pdf> <new.pdf> <form-tag[:generation]> <widget[:generation]>`.
- The operations require direct arrays of structure siblings and support **Undo** and **Redo**. A logical move can change reading order. Review the result before saving a verified copy.

Use **View** for thumbnails, zoom, rotation and PDF text search. Tagged documents are searched through supported page-scoped marked content. For untagged documents, Find covers supported PDF text on the current page and up to 63 other pages. Unsupported font encodings may be omitted. Each open document keeps its own edits and view state. **Escape** cancels active PDF processing. **File → Recent documents** controls optional path history. Recent paths are off by default.

Choose **View → Expand or collapse structure by category…** to open or close matching branches. Categories use resolved tag roles, including headings, tables, lists, figures, links, form fields and sections.

Choose **View → Find tag type…** to search exact authored types or mapped roles, such as `Diagram` or `Figure`. Select a result to navigate to the tag and its associated page. Use **Edit → Change multiple heading levels…** to select up to 100 numbered headings and assign one level in a single undoable operation.

### Inspect tag attributes and role mappings

Select a structure tag and choose **Tools → Inspect tag attributes** to view its authored attribute records. The Inspector shows the owner, class, PDF syntax, and revision when present. Choose **Tools → Inspect tag role mapping** to follow the tag's authored role through the document's RoleMap or PDF 2.0 namespace maps. The Inspector shows each step and identifies cycles and unreadable references.

The CLI commands are `tag-attributes <file.pdf> <tag-number> [generation]` and `tag-role-map <file.pdf> <tag-number> [generation]`. They return a versioned JSON report and use exit code 1 when the report is incomplete.

### Inspect a tag's associated files

Select a tag in the Structure pane, then choose **Tools → Inspect tag associated files**. The Inspector lists the file specification, authored relationship, file name, and available embedded stream metadata. External file references appear as text. Pagivault reads the PDF metadata without opening referenced files or extracting embedded data. For a JSON report, run `tag-associated-files <file.pdf> <tag-number> [generation]`. Exit code 1 means the report contains unreadable or truncated evidence.

### Review reading order across pages

Choose **View → Review document reading order** to follow the authored sequence of tagged content throughout the PDF. The table shows each entry's declared content page, tag, and marked-content identifier when present. It flags backward page changes and keeps unlocated items in sequence. Select a row and choose **Go to entry** to inspect its tag and page. The CLI command `document-reading-order <file.pdf>` returns JSON and signals when the report reaches its 2,400-entry limit.

### Move a section branch

Select a standard section branch in the Structure pane and choose **Edit → Move tag to a container**. Enter the destination section's object number and optional generation. Pagivault appends the branch after the destination's existing children, preserves its internal order and page associations, and keeps the move in Undo history. A move must preserve inherited language and attributes. The same `reparent-tag` CLI command accepts either a supported leaf or a section branch.

### Split or merge section tags

Choose **Edit → Split section before selected tag** to put the selected child and following children into a new section. The original section keeps its earlier children. To combine adjacent sections of the same type, select the first and choose **Edit → Merge section with next**. Pagivault checks page associations and metadata before applying each edit. Both commands preserve the order and ownership of the existing content and support Undo.

The CLI commands are `split-tag-section <file.pdf> <new.pdf> <section[:generation]> <first-moved-child[:generation]>` and `merge-tag-sections <file.pdf> <new.pdf> <section[:generation]> <following-section[:generation]>`.

### Replace a standard tag role throughout a document

Choose **Edit → Replace tag roles** and select the authored role and its replacement. The dialog shows the number of matches. Pagivault checks every match before applying one undoable edit and supports up to 100 matches per operation. Select compatible paragraph, heading, or section roles. Save a verified copy after reviewing the draft. The CLI command is `replace-tag-roles <file.pdf> <new.pdf> <authored-role> <new-role>`.

### Change a standard tag role

Select a tag in the Structure pane and choose **Edit → Change tag role**. This works between compatible text roles (`P`, `H`, and `H1`–`H6`) or compatible section roles (`Part`, `Art`, `Sect`, and `Div`). For example, change a paragraph that introduces a section to an `H2` without changing its visible text. A tag with custom mappings, namespaces, explicit attributes, class assignments, or unsupported structure may require separate remediation.

The draft keeps the same structure object, children, and marked-content references. Use **Undo** or **Save verified copy** after checking the new role. The CLI equivalent is `set-tag-role <file.pdf> <new.pdf> <tag[:generation]> <role>`.

### Preview reading order and export semantic HTML

Choose **View → Preview tagged reading order** to read the resolved logical structure in the Inspector. The preview identifies tag roles, their PDF objects, and page locations when resolved. Use **View → Go to tagged element** for lists of resolved headings, links, tables, or tagged form fields.

For a rendered view of an already-tagged PDF, choose **View → Review page reading order**. Select a page to see its tags in logical order. Clicking a numbered region selects its entry. Drag between two regions in the same supported structure group, or use **Move earlier** and **Move later** from the list. Each move updates the draft. Use the workbench's **Undo**, **Redo**, or **Save verified copy** after closing the review.

The viewer can locate supported native text and images inside Form XObjects, including nested Forms with a unique placement on the page and verified marked-content ownership. Tags with uncertain geometry stay in the list as **position unavailable**. Examples include multiply placed Forms, optional layers, unsupported clipping or artwork, and marks with missing or conflicting ownership.

Choose **View → Compare page reading orders** to put three ranks next to each tag on the current page. **Logical** follows the current structure tree, including draft edits. **Content** follows the first recorded paint operation for each matched marked-content sequence in the page streams and uniquely placed Forms. **Visual** uses the located regions to estimate row, aligned-table or two-column flow. It uses the declared right-to-left preference when present.

Use the sort control to inspect a sequence, then choose **Go to tag** to return to its evidence. A visual inversion means two separate regions occur in opposite relative orders in the logical sequence and the visual estimate. The **Inversions** column counts those pairs for each tag. A different content sequence alone is common in multi-column pages. It does not indicate an accessibility defect. A dash indicates an unavailable rank, such as on an empty mark, an ambiguously owned sequence, or a tag without reliable geometry. A rank only describes the reported tags.

The CLI equivalent is `compare-reading-order <pdf> <page>`. With a report, exit code 1 indicates a difference, an empty result, or incomplete coverage. Exit code 2 indicates a command or document error.

### Read tagged text aloud

Choose **View → Read tagged text aloud** to preview the current tagged page or the whole document. The text follows the draft's logical order and includes supported figure descriptions, table header context, and form labels. It omits form values stored in field metadata and link destinations. The dialog displays the exact plain text it will send to the selected Windows desktop voice.

Choose a voice and press **Play**. **Pause**, **Resume**, and **Stop** control the current playback, and closing the dialog ends it. Pagivault uses Microsoft desktop voices already installed in Windows. If none is available, you can still read the preview. The preview is limited to 24,000 characters, and whole-document mode supports up to 500 pages.

The CLI command `speech-preview <pdf> [page]` returns the same plain text and scope in JSON for inspection. Omit the page number for the whole document. Exit code 1 accompanies an empty or truncated preview. The CLI does not play audio.

### Preview semantic HTML in the workbench

Choose **View → Preview semantic HTML** to see the draft's supported headings, lists, figure descriptions, and table relationships in the **Rendered** tab. **HTML source** shows the exact markup that **Export HTML** saves. Link destinations and interactive PDF content stay out of the preview. Windows provides the in-app HTML display. The source tab remains available if that display is unavailable.

Choose **File → Export semantic HTML…** to write the preview as an offline HTML file. For supported tags Pagivault exports numbered headings, paragraphs, lists, figure descriptions and table structure. Table output keeps valid spans, row groups, supported header scope, and same-table header relationships resolved through the PDF identifier tree. Tagged widget labels are available as text. Form values, clickable destinations, figure images, scripts and other interactive content are excluded. Review notes identify downgraded structure and missing evidence. [W3C WAI table guidance](https://www.w3.org/WAI/tutorials/tables/)

Select a Table tag and choose **Tools → Export tagged table…** for CSV or XLSX. CSV puts merged-cell contents in the first position and leaves the covered positions empty. It prefixes formula-like text with `Text: `. XLSX represents spans as merged cells and stores extracted values as text. Export any nested tables separately.

The preview requires a resolved tag tree and runs on documents up to 500 pages. It shows authored logical order and supported text. Verify results against the PDF and use assistive technology to assess accessibility.

Choose **Tools → Find orphaned structure tags** to audit active indirect objects outside the resolved structure tree. The results show candidate objects and their declared parents. Unreadable objects are counted separately. A container unwrapped by an incremental edit can appear in this report as a retained active object.

### Preview automatic PDF tags

Open an untagged PDF and choose **Tools → Preview automatic tags**. Read the proposed structure in page order, including any notes on column order, table headers, figures and repeated margin text. Choose **Approve and Save As** to create a separate verified PDF. Open the copy to inspect and refine the generated tags through the structure tools.

Select a page or block in the review tree to load the page and see numbered outlines in its proposed reading order. Click an outline or its number to select the corresponding block. To correct the order, drag a numbered region onto another region in its group. You can also use **Move up**, **Move down**, **Ctrl+Up**, or **Ctrl+Down** in the tree. Select a child in the tree to inspect a nested group, such as the rows of a detected table. Page sequence and hierarchy stay fixed. The outlines show inferred content regions, so use the rendered page and the text preview together when reviewing.

Select a paragraph, heading, or table cell to see its available roles. Choose a role and click **Apply role**. A paragraph or heading can use **P** or levels **H1–H6**. A data cell in PDF 1.5 or later can become a table header with **Row**, **Column**, or **Both** scope. The text preview shows the new role and order before approval. **Reset review** restores the generated proposal, and **Cancel** discards the review edits. [ISO 32000-1:2008, Table 349](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=618)

The proposal can use native text lines, direct and inline images, and supported Form XObjects to suggest headings, paragraphs, lists, tables, and figures. Each supported image-only Form placement gets one Figure. When an eligible Form contains native text, each placement gets its own stream and marked-content IDs in the verified copy. This lets reused and nested Forms contribute separate text blocks to reading order and text export. The Inspector identifies a scoped Form claim by its stream reference and MCID. Existing artifacts retain their markings.

Text in Forms requires supported fonts, readable line geometry and bounded transforms. Clipped text, vector artwork, inaccessible resources, and unsupported Form operators can make the proposal ineligible for Save As.

Pagivault recognizes aligned rows as possible tables and proposes their cells as data cells for you to review. Review figure descriptions and text printed inside images separately. Repeated margin text is flagged as a possible artifact while retaining it in the proposed reading order. Review the reading order and roles against the document's purpose and verify accessibility before distribution.

This workflow accepts supported untagged PDF 1.4–1.7 documents, up to 200 pages. Native text requires a supported font encoding and reliable glyph widths. Existing structure, annotations, form fields, protected files and page content with unresolved coverage can make a proposal unavailable. Every published copy must reopen with the proposed tags, matched page ownership, recoverable text and matching verification rasters.

### Edit existing page text

Pagivault looks for editable text when it renders a page, including pages with no accessibility tags. On an untagged PDF with editable text, the first page's outlines turn on automatically. Use **Edit page text** or **Ctrl+E** to toggle the outlines. Blue outlines edit original PDF text and amber outlines rebuild text detected through OCR. Click an outline, type in the inline field, and press **Enter** to apply. **Esc** cancels typing or exits text mode. Use **Undo**, **Redo**, or **Save verified copy** as with other edits. **Tag replacement text (ActualText)** is the accessibility command for a selected structure tag.

This workflow replaces the actual text in the PDF page's content stream using the original font. The replacement must fit the original line and use characters available in that font. Supported horizontal text can use the 14 standard PDF fonts, simple TrueType and Type 1 fonts with compatible encodings and explicit widths, or supported embedded Identity-H fonts with two-byte Unicode maps. The standard Times, Helvetica, and Courier families can use StandardEncoding, WinAnsi, or MacRoman. Symbol and Zapf Dingbats use their built-in character sets. The editor can expose multiple independently positioned lines inside one text object. For scanned pages, outlines, or unsupported fonts and positioning, use the OCR workflow below.

### Edit scanned or outlined English text

**Edit page text** combines direct editing and English OCR on the same page. OCR follows page navigation while the mode is active. Choose **Edit → Show OCR text only** or press **Ctrl+Shift+E** when an original font cannot encode a replacement and you want to rebuild that line instead. Review the recognized text, type a replacement, and press **Enter**.

For text without an outline, choose **Edit → Replace text in area** or press **Ctrl+Shift+R**. Drag a tight rectangle around the text, then enter the replacement. This works without OCR and accepts up to 24 lines. Both OCR and manual edits rebuild the selected rectangle using an estimated paper color and new PDF text. The texture and typeface can change within that area. The original content remains underneath and in earlier revisions.

OCR uses the Windows English recognition component locally. Recognition depends on the scan's clarity and orientation. A missing English recognizer produces an availability message. [Microsoft OCR API reference](https://learn.microsoft.com/en-us/uwp/api/windows.media.ocr)

For a PDF that opens in **Viewing only**, choose **Make OCR copy…** to save a separate image-only PDF, then edit recognized lines in that copy. Rebuilding preserves the rendered page dimensions, with page images in place of the original tags, text layer, links, and forms. The copy supports up to 100 pages and must fit the 64 MiB PDF limit.

### Check image DPI and add chapters

Choose **Tools → Inspect image DPI** and open a TIFF, JPEG, PNG, BMP, or GIF. Pagivault shows pixel dimensions and stored horizontal and vertical DPI. TIFF results are listed per frame. If the file provides no physical resolution, the inspector shows it as unspecified.

For a PDF, choose **Tools → Inspect all PDF image DPI** for one report grouped by page. Choose **Inspect PDF page image DPI** to focus on the current page. Pagivault calculates each supported image placement’s effective DPI using its pixel dimensions and size on the page. A reused image can have different DPI at different sizes. Unsupported or malformed content and inspection limits are reported, and results from other pages are retained. Coverage includes direct images, supported inline images, and images inside standard Form XObjects.

To create a chapter bookmark, go to its starting page and choose **Edit → Add chapter bookmark**. Enter a title, then use **File → Save verified copy** to save your changes. **View → PDF chapters** lists the outline, including nested bookmarks, and opens destinations within the document. New chapter bookmarks are added at the top level, after any existing outline entries.

### Save a searchable scan

Choose **File → Save searchable scan** for a document of up to 12 pages, or **File → Save scan with searchable current page** to add text to one page in a copy of the entire PDF. Supported image-only pages can use image objects or inline images, including JPEGs. Open the saved copy and use Find or export its text. Pagivault uses local Windows English OCR and adds invisible lines over the recognized text. It keeps the original image streams and checks page pixels and text extraction before publishing the copy.

Choose **Tools → Recognize text in an area** and drag a rectangle to read printed English within that part of a page. The text appears in the Inspector. Choose **File → Save a searchable scan region** and draw a rectangle to add a searchable text layer for that region alone. The original image-only page and the other pages stay in the new PDF. Draw around complete letters and words for best results. If you have an open draft, save and reopen it before selecting a region.

For CLI region commands, enter `X Y W H` as percentages of the displayed page from its top-left corner, using the PDF’s own rotation and crop. `ocr-text` returns JSON with page-relative positions by default. Pass `--output` with a new `.txt` filename for UTF-8 text.

This workflow supports untagged scans whose selected pages draw images directly. Pages with existing text, annotations, or unsupported drawing operations are rejected to avoid duplicate text or ambiguous placement. Signed and encrypted documents are unsupported. Save and reopen any pending edits before using this command. Review the recognized text before relying on it for search or extraction. The workflow does not create accessibility tags or certify PDF/A conformance.

### Add visible page markup

Choose **Edit → Add visual text note**, then click where the note should start. Enter one line of up to 120 printable ASCII characters. To outline an area, choose **Edit → Draw a box on page** and drag inside the PDF page. Escape cancels placement. Both edits appear immediately in the draft and work with **Undo**, **Redo**, and **Save verified copy**. The saved PDF retains its original revision, and the new content is marked as a visual artifact. Use the structure tools for accessibility edits. Use this workflow to add marks and notes to the page.

Markup requires a supported unencrypted page with standard PDF units. Right-angle PDF rotation and crop boxes are supported. Unbalanced page operators, forms, suspected signatures, and inline images with unresolved boundaries can block direct markup. A note must fit on the page. Incremental markup keeps the original PDF content.

### Export a page or editable text

Use **File → Export as…**. PNG and JPEG export the current page, including draft marks, at 1.5× the default raster size. A page image uses the PDF's own orientation.

TXT, HTML, and Word DOCX export supported text. Tagged PDFs use recoverable tag order and replacement text, and supported headings become outline headings in DOCX and headings in HTML. Some embedded Unicode font maps and simple untagged pages are supported. Use `ocr-text` to extract recognized text from the rendered page. Layout and images stay in the raster export. Whole-document text export supports up to 500 pages.

In the desktop design preview, use **Ctrl+K** to search commands, **Ctrl+Tab** or **Ctrl+Shift+Tab** to switch documents, and the structure tree's context menu to edit the selected tag. **Help → Switch light or dark theme** changes the workspace palette. Windows **Accessibility → Visual effects → Animation effects** controls page and progress motion.

Pagivault accepts supported unencrypted PDFs up to 64 MiB. If a PDF's structure is outside Pagivault's inspection scope but Windows can render it, the preview opens it in **Viewing only** mode. The Inspector shows the reason. Page navigation, thumbnails, zoom and raster export stay available within the raster budget. Large pages may open at a reduced zoom. Windows must allow the local AppContainer worker to start.

## Privacy, diagnosis and local suggestions

- **Privacy** lists sensitive structures reachable from the current catalog and information dictionary without printing metadata values. Encrypted PDFs, historical revisions, unreachable objects and stream payloads are outside this review. Attachment data and action targets are left unopened.
- **Repair EOF** accepts a specific corruption pattern with an intact terminal cross-reference pointer and missing EOF marker. It writes a new verified copy.
- **Suggestions** runs an optional first-party classifier on supported tagged Latin text. It can flag likely headings, quote an adjacent marked caption for a figure-description review and flag a simple rectangle ordering discrepancy. It abstains where the evidence fails its checks. The scores describe the classifier output, and the labels and descriptions require human review.

## Browse PDF objects

Choose **Tools → Browse PDF objects** or find it with **Ctrl+K**. The browser lists active indirect objects in ascending number order, including their generation and cross-reference location. Use **Previous** and **Next** for groups of 100. Select an object and press **Enter** to open it in the existing Inspector. The desktop lists the current draft while edits are pending.

A byte location points to an uncompressed object. A compressed object's location shows its containing object stream and zero-based position in that stream. The index covers the parser's effective cross-references, including active entries unreachable from the catalog. Free entries and superseded revisions are outside this view. An indexed object may fail to resolve if its body is malformed. PDFs in **Viewing only** mode report that inspection is unavailable.

Use `objects` to list an index page and `object` to inspect an individual object as JSON. Index pages start at 1. The default generation is 0. The `object` result contains `schemaVersion`, `index`, `kind`, `syntax`, `syntaxTruncated` and `streamLength`. Syntax shows at most 16,000 characters. The result includes an encoded stream's length when applicable. This view exposes PDF object values and may include sensitive document strings.

## CLI

```powershell
.\Pagivault-Cli.exe inspect document.pdf
.\Pagivault-Cli.exe objects document.pdf 1
.\Pagivault-Cli.exe object document.pdf 8 0
.\Pagivault-Cli.exe compare-findings baseline.pdf current.pdf
.\Pagivault-Cli.exe set-heading-level document.pdf headings.pdf 12 1
.\Pagivault-Cli.exe set-heading-levels document.pdf bulk-headings.pdf 2 "12,27:0"
.\Pagivault-Cli.exe find-tag-type document.pdf Figure
.\Pagivault-Cli.exe semantic-preview document.pdf
.\Pagivault-Cli.exe export-semantic-html document.pdf semantic.html
.\Pagivault-Cli.exe export-table document.pdf table.xlsx 13
.\Pagivault-Cli.exe orphan-tags document.pdf
.\Pagivault-Cli.exe set-header-scope document.pdf header-scope.pdf 15 Row
.\Pagivault-Cli.exe table-grid document.pdf 13
.\Pagivault-Cli.exe set-cell-span document.pdf cell-span.pdf 15 1 2
.\Pagivault-Cli.exe set-cell-headers document.pdf headers.pdf 16 15
.\Pagivault-Cli.exe parent-tree document.pdf 1
.\Pagivault-Cli.exe repair-parent-owner document.pdf restored-owner.pdf 9
.\Pagivault-Cli.exe reparent-tag document.pdf moved-tag.pdf 9 24
.\Pagivault-Cli.exe wrap-tag document.pdf grouped-tag.pdf 9 Div
.\Pagivault-Cli.exe move-tag document.pdf reordered.pdf 8 after 13
.\Pagivault-Cli.exe tagged-order-page document.pdf 1
.\Pagivault-Cli.exe marked-content document.pdf 1
.\Pagivault-Cli.exe form-owners document.pdf 1
.\Pagivault-Cli.exe annotation-owners document.pdf 1
.\Pagivault-Cli.exe repair-annotation-owner document.pdf repaired.pdf 30:0 19:0
.\Pagivault-Cli.exe associate-link-annotation document.pdf linked.pdf 30:0 19:0
.\Pagivault-Cli.exe move-link-annotation linked.pdf moved.pdf 31:0 19:0
.\Pagivault-Cli.exe repair-form-owner document.pdf repaired.pdf 30
.\Pagivault-Cli.exe repair-form-owner document.pdf repaired.pdf 30:0 26:0 0
.\Pagivault-Cli.exe unwrap-tag document.pdf unwrapped-tag.pdf 25
.\Pagivault-Cli.exe structure document.pdf
.\Pagivault-Cli.exe validate document.pdf --output findings.html
.\Pagivault-Cli.exe validate-profile document.pdf review-policy.json
.\Pagivault-Cli.exe batch folder
.\Pagivault-Cli.exe diff original.pdf edited.pdf --visual
.\Pagivault-Cli.exe privacy document.pdf
.\Pagivault-Cli.exe diagnose document.pdf
.\Pagivault-Cli.exe repair-eof damaged.pdf repaired.pdf
.\Pagivault-Cli.exe suggest document.pdf
$proposal = .\Pagivault-Cli.exe auto-tag-preview untagged.pdf | ConvertFrom-Json
$proposal | ConvertTo-Json -Depth 12
.\Pagivault-Cli.exe export document.pdf page.png --page 2
.\Pagivault-Cli.exe export document.pdf editable.docx
.\Pagivault-Cli.exe text-areas document.pdf 1
.\Pagivault-Cli.exe replace-text document.pdf revised.pdf 1 3 "Revised text"
.\Pagivault-Cli.exe ocr-text scanned.pdf 1
.\Pagivault-Cli.exe replace-ocr-text scanned.pdf revised-scan.pdf 1 1 "Revised line"
.\Pagivault-Cli.exe searchable-ocr scanned.pdf searchable-scan.pdf
.\Pagivault-Cli.exe searchable-ocr scanned.pdf searchable-page-2.pdf --page 2
.\Pagivault-Cli.exe ocr-text scanned.pdf 2 --region 6 16 69 17
.\Pagivault-Cli.exe ocr-text scanned.pdf 2 --region 6 16 69 17 --output selected-text.txt
.\Pagivault-Cli.exe searchable-ocr scanned.pdf searchable-region.pdf --page 2 --region 6 16 69 17
.\Pagivault-Cli.exe image-info scan.tiff
.\Pagivault-Cli.exe pdf-image-dpi document.pdf 1
.\Pagivault-Cli.exe pdf-image-dpi document.pdf --all
.\Pagivault-Cli.exe chapters document.pdf
.\Pagivault-Cli.exe add-chapter document.pdf with-chapters.pdf 3 "Chapter 1"
.\Pagivault-Cli.exe make-ocr-copy original.pdf image-copy.pdf
.\Pagivault-Cli.exe mark document.pdf reviewed.pdf --page 1 --note 12 20 "Reviewed"
.\Pagivault-Cli.exe mark document.pdf outlined.pdf --page 1 --box 10 15 35 20
```

Commands emit JSON by default. Common exit codes are 0 for successful completion, 1 for identified review items or scoped differences, and 2 for a command or document error. Batch processes top-level PDFs, includes per-file failures and exits 2 if any file failed. Suggestions exit 0 after analysis, including an empty suggestion list. Only compare supported document pairs. A diff can report matching structures and page rasters while the file hashes differ.

After reviewing the auto-tag proposal, run `.\Pagivault-Cli.exe auto-tag untagged.pdf tagged-copy.pdf $proposal.Approval` if `CanApply` is true. A preview that cannot be applied returns exit code 1 and includes review notes.

In the CLI preview, a block's `Bounds` gives its normalized `X`, `Y`, `Width`, and `Height` on the visible, intrinsically rotated page. The top-left corner is the origin. Recognized table, row, and other group bounds enclose the inferred regions of their children.

For CLI corrections, save a UTF-8 JSON file containing the preview's `OrderBasis` as `Basis` and at least one change in `Groups` or `Roles`. Each group lists a `Parent` ID and its complete `Children` list in the requested order. Use a page's `OrderParent` for its top-level blocks or a block's `OrderId` for its children. Use each sibling ID once. Each role change lists the block's `OrderId` as `Id` and a `Role` from its `AllowedRoles`. Include `Scope` with `Row`, `Column`, or `Both` for `TH`. A plan can include both order and role changes.

The following commands reverse the top-level blocks of a page with at least two blocks and request a new approval token.

```powershell
$page = $proposal.Pages[0]
$children = [int[]] $page.Blocks.OrderId
[Array]::Reverse($children)
@{ Basis = $proposal.OrderBasis; Groups = @(@{ Parent = $page.OrderParent; Children = $children }) } |
  ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 order.json
$reviewed = .\Pagivault-Cli.exe auto-tag-preview untagged.pdf --review order.json | ConvertFrom-Json
```

Review the adjusted proposal, then run `.\Pagivault-Cli.exe auto-tag untagged.pdf tagged-copy.pdf $reviewed.Approval --review order.json`. A changed plan requires a fresh preview and approval. The existing `--order` spelling also accepts the review file.

`compare-findings` exits 1 when the current PDF introduces a **Review** finding. Manual-only changes exit 0. Keep matched inputs under version control or another known revision history for stable object and page identities.

`orphan-tags` exits 1 when it lists a possible orphan or encounters an unreadable active object.

`validate-profile` emits JSON and exits 1 for active error findings and 2 for invalid inputs. Excluded findings and manual review evidence remain in the report.

Markup coordinates and sizes are percentages measured from the page's top-left. Page arguments start at 1. Image exports without a page number use page 1. Export and markup commands require a new destination file.

Use the area IDs reported by `text-areas` for the same PDF and page in `replace-text`. The reported bounds are pixels in the default page rendering.

Use the line IDs from `ocr-text` for `replace-ocr-text` on the same PDF and page. OCR bounds are normalized from the top-left of the rendered page.
