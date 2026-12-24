# Third-party notices

The standalone Windows MSI and ZIP ship Pagivault's desktop and CLI executables, the [Pagivault Source-Available License](LICENSE) and the [font data notices](FONT_DATA_NOTICES.txt). The standard PDF font reader uses built-in numerical data for advances and glyph assignments. The host supplies .NET Framework, Windows Forms, the PDF renderer, AppContainer and Windows Installer. The packages contain no dependency wheels, third-party binaries, bundled font programs, model downloads or separate Microsoft runtime redistributable. The optional local classifier uses first-party training examples in the source.

The Python reference workbench has separate installation dependencies under the terms below. The [previous Windows redistribution review](docs/decisions/0002-windows-redistribution.md) applies to the former proposal to package those dependencies.

| Component | License and distribution notes |
| --- | --- |
| pikepdf | MPL-2.0. Keep the covered license, source availability and distribution notices when distributing its wheels. [Upstream wheel notices](https://github.com/pikepdf/pikepdf/tree/main/third-party-licenses) |
| qpdf | Apache-2.0, included with pikepdf wheels. Those wheels also include platform-specific libraries under their respective licenses. [qpdf license](https://github.com/qpdf/qpdf/blob/main/LICENSE.txt) |
| pypdfium2 and PDFium | Bindings use Apache-2.0 or BSD-3-Clause. PDFium uses a BSD-style license. The wheel carries notices for bundled libraries. [Upstream licensing overview](https://pypdfium2.readthedocs.io/en/stable/readme.html) |
| Pillow | MIT-CMU. Binary-wheel codec and runtime notices also apply. [Pillow license](https://github.com/python-pillow/Pillow/blob/main/LICENSE) |
| lxml | BSD-3-Clause with separately licensed code and resources. The reviewed Windows wheel includes GNU libiconv under LGPL and optional XSLT files that upstream identifies as unlicensed. See the redistribution review before including this wheel in an installer. [Versioned upstream license inventory](https://github.com/lxml/lxml/blob/lxml-6.2.1/LICENSES.txt) |
| packaging | Apache-2.0 or BSD-2-Clause. [Upstream license](https://github.com/pypa/packaging/blob/main/LICENSE) |
| Python and Tcl/Tk | Preserve CPython's complete runtime notice and the Tcl/Tk notices. Windows binaries include Microsoft Distributable Code under separate terms. [CPython Windows terms](https://github.com/python/cpython/blob/v3.14.2/PC/crtlicense.txt) · [Tk license](https://github.com/tcltk/tk/blob/main/license.terms) |
| veraPDF | Optional standalone test tool, dual MPL-2.0-or-later or GPL-3.0-or-later. [Upstream licensing](https://verapdf.org/home/) |

The reference dependencies use the FreeType Project and Independent JPEG Group software. Redistributing those dependencies would require the applicable upstream copyright and license texts. For a reference package that includes pikepdf's veraPDF profile data, keep pikepdf's attribution to the veraPDF Consortium, including the CC BY 4.0 license and upstream XML-to-JSON change notice.

The names and links above summarize the dependency terms. The extracted upstream license documents and the final installer-specific notices directory carry the full texts.
