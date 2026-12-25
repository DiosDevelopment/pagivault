<h1 align="center">Pagivault</h1>

<p align="center">A local Windows workbench for editing, inspecting, and exporting PDFs.</p>

<p align="center">
  <a href="https://github.com/DiosDevelopment/pagivault/releases/tag/v1.3.1"><img src="https://img.shields.io/badge/Download%201.3.1-14675E?style=for-the-badge" alt="Download Pagivault 1.3.1"></a>&nbsp;
  <a href="https://paypal.me/thatonefalcon"><img src="https://img.shields.io/badge/Love%20it%3F%20Support%20it%21-003087?style=for-the-badge&amp;logo=paypal&amp;logoColor=white" alt="Love it? Support it! via PayPal"></a>&nbsp;
  <a href="docs/user-guide/standalone.md"><img src="https://img.shields.io/badge/User%20guide-304057?style=for-the-badge" alt="User guide"></a>&nbsp;
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-304057?style=for-the-badge" alt="License"></a>
</p>

<p align="center">
  <img src="docs/images/workbench.png" width="1080" alt="Pagivault editing scanned text and native PDF text on the same page, with separate amber and blue outlines">
</p>

## Download for Windows

| Architecture | Per-user installer | Portable ZIP |
| --- | --- | --- |
| x64 | [Download MSI](https://github.com/DiosDevelopment/pagivault/releases/download/v1.3.1/Pagivault-1.3.1-Windows-x64.msi) | [Download ZIP](https://github.com/DiosDevelopment/pagivault/releases/download/v1.3.1/Pagivault-Windows-x64.zip) |
| x86 | [Download MSI](https://github.com/DiosDevelopment/pagivault/releases/download/v1.3.1/Pagivault-1.3.1-Windows-x86.msi) | [Download ZIP](https://github.com/DiosDevelopment/pagivault/releases/download/v1.3.1/Pagivault-Windows-x86.zip) |

Each package contains the desktop app, CLI, license, and font data notices. The release includes SHA-256 checksums. The same packages are in [dist/](dist/). The binaries are unsigned.

Use x64 on Windows 11 x64. The x86 build targets 32-bit Windows 10 22H2 and was verified as a 32-bit process on Windows 11 x64. Native 32-bit Windows 10 remains unverified. English OCR uses the Windows language component. [Installation and verification instructions](docs/user-guide/standalone.md)

## What you can do

- **Edit PDF text and scans.** Make original-font changes to supported text, use English OCR on rendered text, or draw a region and type a replacement.
- **Tag an untagged PDF.** Preview suggested headings, paragraphs, lists, figures, tables, and reading order before saving a verified copy.
- **Make supported scans searchable.** Add an aligned English OCR text layer to an image-only PDF and keep the original page artwork.
- **Check image DPI.** Inspect stored resolution in TIFF, JPEG, PNG, and BMP files or calculate effective DPI for image placements on a PDF page.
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
