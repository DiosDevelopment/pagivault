<p align="center"><img src="docs/images/pagivault-mark.png" width="64" height="64" alt=""></p>

<h1 align="center">Pagivault</h1>

<p align="center"><strong>A desktop PDF workbench for Windows</strong><br> Edit text and scans, review accessibility, and check print resolution. Your documents stay on your PC.</p>

<p align="center">
  <a href="#download-for-windows"><img src="docs/images/action-download.png" width="149" height="36" alt="Download Pagivault 1.3.2"></a>
  <a href="https://paypal.me/thatonefalcon"><img src="docs/images/action-support.png" width="174" height="36" alt="Love it? Support it! via PayPal"></a>
  <a href="docs/user-guide/standalone.md"><img src="docs/images/action-guide.png" width="121" height="36" alt="Read the user guide"></a>
</p>

<p align="center">
  <a href="docs/images/workbench.png"><img src="docs/images/workbench.png" width="1080" alt="Pagivault displays a publication proof with its tag tree on the left and effective image DPI for all three pages in the Inspector on the right."></a>
  <br><sub>Check effective image DPI across an entire PDF. <a href="docs/publication-proof.pdf">Open the sample PDF</a>.</sub>
</p>

## Download for Windows

| Architecture | Per-user installer | Portable ZIP |
| --- | --- | --- |
| x64 | [Download MSI](https://github.com/DiosDevelopment/pagivault/releases/download/v1.3.2/Pagivault-1.3.2-Windows-x64.msi) | [Download ZIP](https://github.com/DiosDevelopment/pagivault/releases/download/v1.3.2/Pagivault-Windows-x64.zip) |
| x86 | [Download MSI](https://github.com/DiosDevelopment/pagivault/releases/download/v1.3.2/Pagivault-1.3.2-Windows-x86.msi) | [Download ZIP](https://github.com/DiosDevelopment/pagivault/releases/download/v1.3.2/Pagivault-Windows-x86.zip) |

Both formats include the desktop app and CLI. Use the MSI to install per user, or unzip the portable build and run `Pagivault.exe`. The [release page](https://github.com/DiosDevelopment/pagivault/releases/tag/v1.3.2) provides SHA-256 checksums. The binaries are unsigned.

Use x64 on Windows 11 x64. The x86 build targets 32-bit Windows 10 22H2 and was verified as a 32-bit process on Windows 11 x64. Native 32-bit Windows 10 remains unverified. English OCR uses the Windows language component. [Installation and verification instructions](docs/user-guide/standalone.md)

## A closer look

<table>
  <tr>
    <td width="50%" valign="top">
      <a href="docs/images/text-editing.png"><img src="docs/images/text-editing.png" alt="Inline PDF title editor, with blue boxes around native text and amber boxes around OCR text in a chart."></a>
      <br><strong>Edit text on the page</strong>
      <br>Click a blue outline to edit supported native text, or an amber outline to replace recognized text.
    </td>
    <td width="50%" valign="top">
      <a href="docs/images/reading-order.png"><img src="docs/images/reading-order.png" alt="Numbered regions on the page follow the revised tag order, with the figure before its caption."></a>
      <br><strong>Review reading order visually</strong>
      <br>Drag numbered sibling tags into the right order and save a verified copy.
    </td>
  </tr>
</table>

<details>
<summary>Watch the reading-order demo</summary>
<br>
<img src="docs/images/reading-order-demo.gif" width="910" alt="The user selects the caption, drags it onto the figure region, and the ordered tag list updates so the figure comes first.">
<p>The caption moves from third to fourth in the tag order. It keeps its position on the printed page.</p>
</details>

## What you can do

- **Edit PDF text and scans.** Make original-font changes to supported text, use English OCR on rendered text, or draw a region and type a replacement.
- **Tag an untagged PDF.** Preview suggested headings, paragraphs, lists, figures, tables, and reading order before saving a verified copy.
- **Make supported scans searchable.** Add an aligned English OCR text layer to an image-only PDF and keep the original page artwork.
- **Check image DPI.** Inspect stored resolution in TIFF, JPEG, PNG, and BMP files or calculate effective DPI for image placements across a PDF.
- **Add PDF chapters.** Create named chapter bookmarks at the current page and navigate existing chapters.
- **Inspect and remediate PDF structure.** Browse indirect objects, follow findings to evidence, edit headings and table headers, and review page ParentTree associations.
- **Review reading order and compare revisions.** Preview tagged structure, apply local review policies, and compare accessibility findings alongside structural and raster differences.
- **Export pages, text, and tables.** Export PNG, JPEG, TXT, HTML, or DOCX, create semantic HTML from tags, and export supported table grids to CSV or XLSX.
- **Save a verified copy.** Reopen staged edits and check the page appearance before publishing the new file. Document processing runs in a local Windows AppContainer.

## Edit your first page

1. Open a PDF and press **Ctrl+E**. Blue outlines show directly editable text. Amber outlines show text recognized through OCR.
2. Click an outline and press **Enter** after editing. Press **Ctrl+Shift+R** to draw around an area that needs manual replacement.
3. Choose **Save verified copy** to write a separate PDF.

OCR and manual edits rebuild the selected area, so its appearance can change. If a document opens in **Viewing only** mode, choose **Make OCR copy** to start with an image-based copy. [Supported workflows and limits](docs/user-guide/standalone.md)

## Build from source

[![Windows build and PDF checks](https://github.com/DiosDevelopment/pagivault/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/DiosDevelopment/pagivault/actions/workflows/build.yml)

Use Windows with the .NET Framework C# compiler and the Windows SDK `Windows.winmd` metadata.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-windows.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-installer.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-windows.ps1 -OutputDirectory .\artifacts\verification -Desktop
```

Pass `-Architecture x86` to build or test the 32-bit version. Add `-Ocr` to the test command to run the OCR regression on a host with the Windows English recognizer. Build scripts write packages to `dist/`.

<details>
<summary>Python reference implementation</summary>

The Python 3.14 workbench is a development reference. It uses its own environment and dependencies.

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install --only-binary=:all: -r requirements.txt
.\.venv\Scripts\python.exe -m pagivault
.\.venv\Scripts\python.exe -m unittest discover -v
```

See the [reference user guide](docs/user-guide/workbench.md).

</details>

## Project resources

[License](LICENSE) · [Licensing guide](LICENSING.md) · [Changelog](CHANGELOG.md) · [Architecture](ARCHITECTURE.md) · [Contributing](CONTRIBUTING.md) · [Report a problem](https://github.com/DiosDevelopment/pagivault/issues/new/choose) · [Security](SECURITY.md)
