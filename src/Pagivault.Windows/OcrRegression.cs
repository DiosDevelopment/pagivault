using System;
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

            var fallback = (byte[])source.Clone();
            fallback[5] = (byte)'2';
            fallback[7] = (byte)'0';
            var viewing = await SandboxDocument.Open(fallback, token);
            if (viewing.Snapshot.InspectionError == null) throw new InvalidDataException("The OCR copy source must be viewing-only.");
            var copyPath = Path.Combine(output, "ocr-editing-copy.pdf");
            await viewing.SaveOcrCopy(copyPath, token);
            var copy = await SandboxDocument.Open(ClassicPdf.ReadFile(copyPath), token);
            if (copy.Snapshot.InspectionError != null || copy.Snapshot.PageCount != 2 ||
                !(await copy.RecognizeText(0, token)).Any(item => item.Text.Equals("SCANNED ENGLISH TEXT", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The reconstructed PDF did not preserve the visible text for OCR editing.");
            Console.WriteLine("Scanned PDF recognized, edited, undone, saved and independently re-recognized in the isolated renderer.");
        }

        private static byte[] Fixture(bool rotated = false, bool mixed = false)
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
