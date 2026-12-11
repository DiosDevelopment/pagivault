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
4. **Findings** displays targeted accessibility checks. **Report** exports JSON, Markdown or HTML. These are review aids for the implemented rules. Formal accessibility evaluation also requires independent validation and human review.

Use **View** for thumbnails, zoom, rotation and marked-text search. Search covers text recovered from supported marked content and can omit untagged text or text with unsupported font encodings. Each open document keeps its own edits and view state. **Escape** cancels active PDF processing. **File → Recent documents** controls optional path history. Recent paths are off by default.

### Edit existing page text

Pagivault looks for editable text when it renders a page, including pages with no accessibility tags. On an untagged PDF with editable text, the first page's outlines turn on automatically. Use **Edit page text** or **Ctrl+E** to toggle the outlines. Blue outlines edit original PDF text and amber outlines rebuild text detected through OCR. Click an outline, type in the inline field, and press **Enter** to apply. **Esc** cancels typing or exits text mode. Use **Undo**, **Redo**, or **Save verified copy** as with other edits. **Tag replacement text (ActualText)** is the accessibility command for a selected structure tag.

This workflow replaces the actual text in the PDF page's content stream using the original font. The replacement must fit the original line and use characters available in that font. Supported horizontal text can use Helvetica, Courier, simple TrueType and Type 1 fonts with compatible encodings and explicit widths, or supported embedded Identity-H fonts with two-byte Unicode maps. The editor can expose multiple independently positioned lines inside one text object. For scanned pages, outlines, or unsupported fonts and positioning, use the OCR workflow below.

### Edit scanned or outlined English text

**Edit page text** combines direct editing and English OCR on the same page. OCR follows page navigation while the mode is active. Choose **Edit → Show OCR text only** or press **Ctrl+Shift+E** when an original font cannot encode a replacement and you want to rebuild that line instead. Review the recognized text, type a replacement, and press **Enter**.

For text without an outline, choose **Edit → Replace text in area** or press **Ctrl+Shift+R**. Drag a tight rectangle around the text, then enter the replacement. This works without OCR and accepts up to 24 lines. Both OCR and manual edits rebuild the selected rectangle using an estimated paper color and new PDF text. The texture and typeface can change within that area. The original content remains underneath and in earlier revisions.

OCR uses the Windows English recognition component locally. Recognition depends on the scan's clarity and orientation. A missing English recognizer produces an availability message. [Microsoft OCR API reference](https://learn.microsoft.com/en-us/uwp/api/windows.media.ocr)

For a PDF that opens in **Viewing only**, choose **Make OCR copy…** to save a separate image-only PDF, then edit recognized lines in that copy. Rebuilding preserves the rendered page dimensions, with page images in place of the original tags, text layer, links, and forms. The copy supports up to 100 pages and must fit the 64 MiB PDF limit.

### Add visible page markup

Choose **Edit → Add visual text note**, then click where the note should start. Enter one line of up to 120 printable ASCII characters. To outline an area, choose **Edit → Draw a box on page** and drag inside the PDF page. Escape cancels placement. Both edits appear immediately in the draft and work with **Undo**, **Redo**, and **Save verified copy**. The saved PDF retains its original revision, and the new content is marked as a visual artifact. Use the structure tools for accessibility edits. Use this workflow to add marks and notes to the page.

Markup requires a supported unencrypted page with standard PDF units. Right-angle PDF rotation and crop boxes are supported. Inline images, unbalanced page operators, forms and suspected signatures can block direct markup. A note must fit on the page. Incremental markup keeps the original PDF content.

### Export a page or editable text

Use **File → Export as…**. PNG and JPEG export the current page, including draft marks, at 1.5× the default raster size. A page image uses the PDF's own orientation.

TXT, HTML, and Word DOCX export supported text. Tagged PDFs use recoverable tag order and replacement text, and supported headings become outline headings in DOCX and headings in HTML. Some embedded Unicode font maps and simple untagged pages are supported. Use `ocr-text` to extract recognized text from the rendered page. Layout and images stay in the raster export. Whole-document text export supports up to 500 pages.

In the desktop design preview, use **Ctrl+K** to search commands, **Ctrl+Tab** or **Ctrl+Shift+Tab** to switch documents, and the structure tree's context menu to edit the selected tag. **Help → Switch light or dark theme** changes the workspace palette. Windows **Accessibility → Visual effects → Animation effects** controls page and progress motion.

Pagivault accepts supported unencrypted PDFs up to 64 MiB. If a PDF's structure is outside Pagivault's inspection scope but Windows can render it, the preview opens it in **Viewing only** mode. The Inspector shows the reason. Page navigation, thumbnails, zoom and raster export stay available within the raster budget. Large pages may open at a reduced zoom. Windows must allow the local AppContainer worker to start.

## Privacy, diagnosis and local suggestions

- **Privacy** lists sensitive structures reachable from the current catalog and information dictionary without printing metadata values. Encrypted PDFs, historical revisions, unreachable objects and stream payloads are outside this review. Attachment data and action targets are left unopened.
- **Repair EOF** accepts a specific corruption pattern with an intact terminal cross-reference pointer and missing EOF marker. It writes a new verified copy.
- **Suggestions** runs an optional first-party classifier on supported tagged Latin text. It can flag likely headings, quote an adjacent marked caption for a figure-description review and flag a simple rectangle ordering discrepancy. It abstains where the evidence fails its checks. The scores describe the classifier output, and the labels and descriptions require human review.

## CLI

```powershell
.\Pagivault-Cli.exe inspect document.pdf
.\Pagivault-Cli.exe structure document.pdf
.\Pagivault-Cli.exe validate document.pdf --output findings.html
.\Pagivault-Cli.exe batch folder
.\Pagivault-Cli.exe diff original.pdf edited.pdf --visual
.\Pagivault-Cli.exe privacy document.pdf
.\Pagivault-Cli.exe diagnose document.pdf
.\Pagivault-Cli.exe repair-eof damaged.pdf repaired.pdf
.\Pagivault-Cli.exe suggest document.pdf
.\Pagivault-Cli.exe export document.pdf page.png --page 2
.\Pagivault-Cli.exe export document.pdf editable.docx
.\Pagivault-Cli.exe text-areas document.pdf 1
.\Pagivault-Cli.exe replace-text document.pdf revised.pdf 1 3 "Revised text"
.\Pagivault-Cli.exe ocr-text scanned.pdf 1
.\Pagivault-Cli.exe replace-ocr-text scanned.pdf revised-scan.pdf 1 1 "Revised line"
.\Pagivault-Cli.exe make-ocr-copy original.pdf image-copy.pdf
.\Pagivault-Cli.exe mark document.pdf reviewed.pdf --page 1 --note 12 20 "Reviewed"
.\Pagivault-Cli.exe mark document.pdf outlined.pdf --page 1 --box 10 15 35 20
```

Commands emit JSON by default. Common exit codes are 0 for successful completion, 1 for identified review items or scoped differences, and 2 for a command or document error. Batch processes top-level PDFs, includes per-file failures and exits 2 if any file failed. Suggestions exit 0 after analysis, including an empty suggestion list. Only compare supported document pairs. A diff can report matching structures and page rasters while the file hashes differ.

Markup coordinates and sizes are percentages measured from the page's top-left. Page arguments start at 1. Image exports without a page number use page 1. Export and markup commands require a new destination file.

Use the area IDs reported by `text-areas` for the same PDF and page in `replace-text`. The reported bounds are pixels in the default page rendering.

Use the line IDs from `ocr-text` for `replace-ocr-text` on the same PDF and page. OCR bounds are normalized from the top-left of the rendered page.
