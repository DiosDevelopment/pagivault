using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pagivault.Windows
{
    internal static class OcrRegression
    {
        internal static async Task Run(string output)
        {
            Directory.CreateDirectory(output);
            var token = CancellationToken.None;
            var source = Fixture();
            WriteNew(Path.Combine(output, "scanned-edit-source.pdf"), source);
            WriteNew(Path.Combine(output, "mixed-text-source.pdf"), Fixture(mixed: true));
            var document = await SandboxDocument.Open(source, token);
            var original = await document.Display(0, 1, 0, token);
            using (original.Image)
            {
                if (original.TextAreas.Length != 0) throw new InvalidDataException("The scan fixture unexpectedly has a direct text layer.");
                var recognized = await document.RecognizeText(0, token);
                var title = recognized.SingleOrDefault(area => area.Text.Equals("SCANNED ENGLISH TEXT", StringComparison.OrdinalIgnoreCase));
                if (title == null || !recognized.Any(area => area.Text.IndexOf("Second line stays", StringComparison.OrdinalIgnoreCase) >= 0))
                    throw new InvalidDataException("Windows OCR missed the known English lines in the image-only PDF.");
                var draft = await document.Apply(document.ScanReplacement(0, title.Id, "Revised English line"), token, 0);
                using (draft.Image)
                    if (PdfEdits.RasterDigest(original.Image).SequenceEqual(PdfEdits.RasterDigest(draft.Image)))
                        throw new InvalidDataException("The scanned line did not change visually.");
                var undo = await document.ChangeHistory(false, token, 0);
                using (undo.Image)
                    if (!PdfEdits.RasterDigest(original.Image).SequenceEqual(PdfEdits.RasterDigest(undo.Image)))
                        throw new InvalidDataException("Undo did not restore the original scanned appearance.");
                var redo = await document.ChangeHistory(true, token, 0);
                redo.Image.Dispose();
                var saved = Path.Combine(output, "scanned-text-edited.pdf");
                await document.Save(saved, token);
                var bytes = ClassicPdf.ReadFile(saved);
                if (!bytes.Take(source.Length).SequenceEqual(source)) throw new InvalidDataException("Original scan bytes changed.");
                var reopened = await SandboxDocument.Open(bytes, token);
                var proof = await reopened.RecognizeText(0, token);
                if (proof.Any(area => area.Text.IndexOf("SCANNED ENGLISH TEXT", StringComparison.OrdinalIgnoreCase) >= 0) ||
                    !proof.Any(area => area.Text.IndexOf("Revised English line", StringComparison.OrdinalIgnoreCase) >= 0) ||
                    !proof.Any(area => area.Text.IndexOf("Second line stays", StringComparison.OrdinalIgnoreCase) >= 0))
                    throw new InvalidDataException("The saved page did not OCR as the new line and its retained neighbor.");
            }
            var manual = await SandboxDocument.Open(source, token);
            var manualBounds = new RectangleF(.086f, .36f, .44f, .087f);
            var region = await manual.RegionReplacement(0, manualBounds, "Manually replaced", token);
            var manualDraft = await manual.Apply(region, token, 0);
            manualDraft.Image.Dispose();
            var manualPath = Path.Combine(output, "scanned-manual-edit.pdf");
            await manual.Save(manualPath, token);
            var manualCopy = await SandboxDocument.Open(ClassicPdf.ReadFile(manualPath), token);
            if (!(await manualCopy.RecognizeText(0, token)).Any(item =>
                item.Text.IndexOf("Manually replaced", StringComparison.OrdinalIgnoreCase) >= 0))
                throw new InvalidDataException("The manually selected area did not retain its new text.");
            var rotated = await SandboxDocument.Open(Fixture(rotated: true), token);
            var rotatedAreas = await rotated.RecognizeText(0, token);
            var rotatedTitle = rotatedAreas.Single(item => item.Text.Equals("SCANNED ENGLISH TEXT", StringComparison.OrdinalIgnoreCase));
            var rotatedDraft = await rotated.Apply(rotated.ScanReplacement(0, rotatedTitle.Id, "Revised rotated text"), token, 0);
            rotatedDraft.Image.Dispose();
            await rotated.Save(Path.Combine(output, "scanned-crop-rotation-edited.pdf"), token);

            var scan = new ClassicPdf(source);
            var catalog = scan.Trailer.Get("Root");
            var fallback = scan.Incremental(new Dictionary<int, string> {
                { catalog.Number, scan.Replace(scan.Catalog, "StructTreeRoot", DocumentAnalysis.ObjectLabel(catalog)) }
            });
            var viewing = await SandboxDocument.Open(fallback, token);
            if (viewing.Snapshot.InspectionError == null) throw new InvalidDataException("The OCR copy source must be viewing-only.");
            var viewingRegion = await viewing.RecognizeText(0, token, new TextArea { X = .06f, Y = .16f, Width = .69f, Height = .17f });
            if (viewingRegion.Length != 1 || viewingRegion[0].Text != "SCANNED ENGLISH TEXT")
                throw new InvalidDataException("Viewing-only regional recognition did not return the selected title.");
            var copyPath = Path.Combine(output, "ocr-editing-copy.pdf");
            await viewing.SaveOcrCopy(copyPath, token);
            var copy = await SandboxDocument.Open(ClassicPdf.ReadFile(copyPath), token);
            if (copy.Snapshot.InspectionError != null || copy.Snapshot.PageCount != 2 ||
                !(await copy.RecognizeText(0, token)).Any(item => item.Text.Equals("SCANNED ENGLISH TEXT", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The reconstructed PDF did not preserve the visible text for OCR editing.");
            Console.WriteLine("Scanned PDF recognized, edited, undone, saved and independently re-recognized in the isolated renderer.");
            await VerifySearchable(output, source, Fixture(rotated: true), token);
            var inline = Fixture(inline: true);
            WriteNew(Path.Combine(output, "inline-scan-source.pdf"), inline);
            var inlineDocument = await SandboxDocument.Open(inline, token);
            var inlineTarget = Path.Combine(output, "inline-scan-searchable.pdf");
            await inlineDocument.SaveSearchableScan(inlineTarget, 0, token);
            var inlineSaved = new ClassicPdf(ClassicPdf.ReadFile(inlineTarget));
            if (!inlineSaved.Source.Take(inline.Length).SequenceEqual(inline) ||
                !(MarkedText.ReadUntaggedPage(inlineSaved, 0) ?? "").Contains("SCANNED ENGLISH TEXT") ||
                MarkedText.ReadUntaggedPage(inlineSaved, 1) != null)
                throw new InvalidDataException("Searchable OCR failed to preserve the inline scan or exceeded the selected page.");
            Console.WriteLine("Searchable OCR verified on an inline JPEG scan without changing page pixels.");
            await VerifyRegions(output, source, Fixture(rotated: true), token);
        }

        private static async Task VerifyRegions(string output, byte[] straight, byte[] rotated, CancellationToken token)
        {
            const string heading = "SCANNED ENGLISH TEXT";
            const string body = "Second line stays intact.";
            var head = new TextArea { X = .06f, Y = .16f, Width = .69f, Height = .17f };
            var lower = new TextArea { X = .06f, Y = .32f, Width = .69f, Height = .19f };
            foreach (var bytes in new[] { straight, rotated })
            {
                bool cropped = bytes == rotated;
                int page = cropped ? 1 : 0;
                var document = await SandboxDocument.Open(bytes, token);
                var first = (await document.RecognizeText(page, token, head)).Single();
                var second = (await document.RecognizeText(page, token, lower)).Single();
                var all = await document.RecognizeText(page, token);
                if (first.Text != heading || second.Text != body || !ScannedText.Selection(head).Contains(first.Bounds) ||
                    !ScannedText.Selection(lower).Contains(second.Bounds) || !all.Any(line => line.Text == heading) ||
                    !all.Any(line => line.Text == body))
                    throw new InvalidDataException("Regional OCR mixed selections or mapped recognized text outside the chosen display area.");
                var target = Path.Combine(output, cropped ? "searchable-region-rotated.pdf" : "searchable-region.pdf");
                await document.SaveSearchableScan(target, page, token, lower);
                var published = ClassicPdf.ReadFile(target);
                var copy = new ClassicPdf(published);
                var original = new ClassicPdf(bytes);
                if (!published.Take(bytes.Length).SequenceEqual(bytes) || copy.Pages.Count != 2 ||
                    !copy.PageContentBytes(1 - page).SequenceEqual(original.PageContentBytes(1 - page)) ||
                    MarkedText.ReadUntaggedPage(copy, page) != body)
                    throw new InvalidDataException("The searchable copy added OCR outside the selected page or text region.");
            }

            var scan = await SandboxDocument.Open(straight, token);
            string refused = Path.Combine(output, "searchable-region-refused.pdf");
            foreach (var invalid in new[] { new TextArea { X = .99f, Width = .2f, Height = .2f },
                new TextArea { X = .82f, Y = .68f, Width = .12f, Height = .12f } })
            {
                try
                {
                    await scan.SaveSearchableScan(refused, 0, token, invalid);
                    throw new InvalidOperationException("Invalid or empty regional OCR was accepted.");
                }
                catch (InvalidDataException) { }
                if (File.Exists(refused)) throw new InvalidDataException("Invalid or empty regional OCR published an output.");
            }
            try
            {
                await scan.SaveSearchableScan(refused, 0, new CancellationToken(true), head);
                throw new InvalidOperationException("Cancelled regional OCR was accepted.");
            }
            catch (OperationCanceledException) { }
            if (File.Exists(refused)) throw new InvalidDataException("Cancelled regional OCR published an output.");

            const string content = "BT /F1 23 Tf 45 13910 Td (LARGE PAGE AREA) Tj 550 0 Td (OUTSIDE THE SELECTION) Tj ET\n";
            var large = Feasibility.BuildClassic(new[] {
                "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 14000 14000] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
                "<< /Length " + content.Length + " >>\nstream\n" + content + "endstream",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", "null", "null", "null", "null", "null",
                "<< /Title (Large page selection fixture) >>"
            });
            var widePage = await SandboxDocument.Open(large, token);
            var wideSelection = await widePage.RecognizeText(0, token, new TextArea { X = .002f, Y = .003f, Width = .024f, Height = .011f });
            if (wideSelection.Length != 1 || wideSelection[0].Text != "LARGE PAGE AREA")
                throw new InvalidDataException("Rendering a small selection on a large page did not isolate the printed text.");
            Console.WriteLine("Regional OCR verified isolation, display coordinates, rotated/cropped pages, extracted text and unchanged page pixels.");
        }

        private static async Task VerifySearchable(string output, byte[] straight, byte[] rotated, CancellationToken token)
        {
            foreach (var source in new[] { straight, rotated })
            {
                bool cropped = source == rotated;
                var document = await SandboxDocument.Open(source, token);
                var cancelledPath = Path.Combine(output, "searchable-cancelled.pdf");
                try
                {
                    await document.SaveSearchableScan(cancelledPath, 0, new CancellationToken(true));
                    throw new InvalidDataException("The cancelled searchable scan was accepted.");
                }
                catch (OperationCanceledException) { }
                if (File.Exists(cancelledPath)) throw new InvalidDataException("The cancelled searchable PDF was published.");
                var outputPath = Path.Combine(output, cropped ? "searchable-rotated.pdf" : "searchable-document.pdf");
                await document.SaveSearchableScan(outputPath, cropped ? 1 : -1, token);
                var bytes = ClassicPdf.ReadFile(outputPath);
                if (!bytes.Take(source.Length).SequenceEqual(source))
                    throw new InvalidDataException("Searchable OCR did not preserve the original PDF bytes.");
                var saved = new ClassicPdf(bytes);
                if (saved.Pages.Count != 2 || saved.PageContentBytes(0).SequenceEqual(new ClassicPdf(source).PageContentBytes(0)) != cropped)
                    throw new InvalidDataException("Searchable OCR modified the wrong page scope.");
                var reopened = await SandboxDocument.Open(bytes, token);
                var search = await reopened.Text("search-text", token, "SCANNED ENGLISH TEXT", page: 1);
                if (!search.Contains("Page 2\r\n") || search.Contains("Page 1\r\n") == cropped)
                    throw new InvalidDataException("Find did not return exactly the pages that gained searchable text.");
                for (int page = cropped ? 1 : 0; page < saved.Pages.Count; page++)
                {
                    var text = await reopened.ExportText(page, token);
                    var rendered = await reopened.Display(page, 1, 0, token);
                    var original = await document.Display(page, 1, 0, token);
                    using (original.Image)
                    using (rendered.Image)
                    {
                        if (text.Length != 1 || !text[0].Text.Contains("SCANNED ENGLISH TEXT") ||
                            !text[0].Text.Contains("Second line stays intact") || rendered.TextAreas.Length != 0 ||
                            !PdfEdits.RasterDigest(original.Image).SequenceEqual(PdfEdits.RasterDigest(rendered.Image)))
                            throw new InvalidDataException("The OCR layer was visible, editable as native text, or unsearchable.");
                    }
                    string operators = PdfSyntax.Bytes.GetString(saved.PageContentBytes(page));
                    var matrix = cropped ? "q 0 1 -1 0 312 20 cm\nBT" : "q 1 0 0 1 0 0 cm\nBT";
                    if (!operators.Contains(matrix) || !operators.Contains(" Tf 3 Tr ") || !operators.Contains(" Tm <"))
                        throw new InvalidDataException("The searchable layer lost its display-to-page transform or invisible text state.");
                }
            }
            var accentedSource = new ClassicPdf(straight);
            var accentedScan = new PageMarkup(accentedSource, 0);
            int next = accentedSource.NextObjectNumber();
            var changes = new Dictionary<int, string>();
            const string punctuation = "\u201cCaf\u00e9\u201d \u2014 \u00a32.50";
            var verify = accentedScan.WriteSearchable(changes, ref next, new[] {
                new TextArea { Text = punctuation, X = .1f, Y = .2f, Width = .3f, Height = .08f } });
            var accentedSaved = new ClassicPdf(accentedSource.Incremental(changes));
            verify(accentedSaved);
            if (MarkedText.ReadUntaggedPage(accentedSaved, 0) != punctuation)
                throw new InvalidDataException("English OCR punctuation changed in the Unicode mapping.");
            Console.WriteLine("Searchable OCR verified across a full scan and a selected rotated/cropped page with unchanged rasters.");
        }

        private static byte[] Fixture(bool rotated = false, bool mixed = false, bool inline = false)
        {
            const int width = 1000, height = 600;
            byte[] picture;
            using (var bitmap = new Bitmap(width, height))
            using (var drawing = Graphics.FromImage(bitmap))
            using (var title = new Font("Arial", 44, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var body = new Font("Arial", 34, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var paper = new SolidBrush(Color.FromArgb(250, 248, 239)))
            using (var stream = new MemoryStream())
            {
                drawing.FillRectangle(paper, 0, 0, width, height);
                drawing.DrawString("SCANNED ENGLISH TEXT", title, Brushes.Black, 90, 120);
                drawing.DrawString("Second line stays intact.", body, Brushes.Black, 90, 220);
                bitmap.Save(stream, ImageFormat.Jpeg);
                picture = stream.ToArray();
            }
            string page = rotated ? "q 0 500 -300 0 312 20 cm /Scan Do Q\n" : "q 500 0 0 300 0 0 cm /Scan Do Q\n";
            if (inline) page = page.Replace("/Scan Do", "BI /W 1000 /H 600 /CS /RGB /BPC 8 /F /DCT ID " +
                PdfSyntax.Bytes.GetString(picture) + " EI");
            if (mixed) page += "BT /Native 17 Tf 0 g 48 55 Td (Direct PDF line) Tj ET\n";
            string geometry = rotated ? "/MediaBox [0 0 340 550] /CropBox [12 20 312 520] /Rotate 90" : "/MediaBox [0 0 500 300]";
            string pageObject = "<< /Type /Page /Parent 2 0 R " + geometry +
                " /Contents 4 0 R /Resources << /XObject << /Scan 5 0 R >> /Font << /Native 8 0 R >> >> >>";
            return Feasibility.BuildClassic(new[] {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Count 2 /Kids [3 0 R 7 0 R] >>",
                pageObject,
                "<< /Length " + page.Length + " >>\nstream\n" + page + "endstream",
                "<< /Type /XObject /Subtype /Image /Width 1000 /Height 600 /ColorSpace /DeviceRGB /BitsPerComponent 8 " +
                    "/Filter /DCTDecode /Length " + picture.Length + " >>\nstream\n" + PdfSyntax.Bytes.GetString(picture) + "\nendstream",
                "null", pageObject, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                "null", "null", "<< /Title (English page editing fixture) >>"
            });
        }

        private static void WriteNew(string filename, byte[] bytes)
        {
            using (var stream = new FileStream(filename, FileMode.CreateNew)) stream.Write(bytes, 0, bytes.Length);
        }
    }
}
