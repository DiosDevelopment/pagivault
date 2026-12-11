# ADR 0003 · Standalone Windows distribution

The Windows distribution ships first-party code under the [Pagivault Source-Available License](../../LICENSE). Users need a Windows installation with the .NET Framework and Windows PDF APIs already present. The C# compiler and SDK metadata are build inputs. [Windows .NET Framework availability](https://learn.microsoft.com/en-us/dotnet/framework/install/on-windows-and-server) · [Windows PDF rendering API](https://learn.microsoft.com/en-us/uwp/api/windows.data.pdf.pdfpage.rendertostreamasync)

| Responsibility | Implementation |
| --- | --- |
| Desktop and image presentation | Windows Forms and System.Drawing, supplied by Windows |
| PDF rendering | Windows.Data.Pdf, supplied by Windows |
| PDF syntax and cross-references | First-party `PdfSyntax`, `ClassicPdf` and `PdfStreams` for classic tables, xref streams and compressed objects |
| Logical tags and marked-content ownership | First-party page tree, structure and ParentTree resolution |
| Supported overlay geometry | First-party recognition of a single painted rectangle in one bounded plain or Flate-compressed page stream |
| Save As and verification | First-party append-only classic cross-reference revision, staged file reopening and all-page raster comparison |
| Independent validators | Development-only evidence tools. The standalone app and self-test have no dependency on them. |
| Local suggestions | First-party supervised text classifier and supported geometry checks, invoked by the user. No model weights or inference framework ship separately. |

This decision avoids copying and redistributing Python, Tcl/Tk, PDFium, qpdf, lxml, GNU libiconv, Microsoft runtime DLLs or a packaging bootloader. The workbench uses Windows APIs, including Microsoft's PDF renderer. This is a standalone distribution on Windows with an operating-system rendering dependency. Replacing that renderer with a first-party engine would be a separate technical milestone.

The Python workbench remains a development reference with its own license notices and dependency setup. It still covers cases such as PDFium text/image overlays and owner-authenticated PDFs that the standalone path leaves outside its coverage.

The MIT, BSD and Apache families permit redistribution under stated conditions. GNU licenses vary, and GPL/LGPL obligations can include source availability and relinking provisions. A future shipped dependency needs component-specific review even if it carries a familiar license.
