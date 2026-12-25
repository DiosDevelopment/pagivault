using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Pagivault.Windows
{
    internal static class OcrCopy
    {
        internal const int SearchablePageLimit = 12;

        internal static async Task<byte[]> Searchable(ClassicPdf document, WindowsRenderer source, int page, TextArea region)
        {
            if (source.PasswordProtected || source.PageCount != document.Pages.Count || document.StructureRootReference != null)
                throw new InvalidDataException("Searchable OCR requires an unencrypted, untagged scan with matching page counts.");
            if (page < -1 || page >= document.Pages.Count) throw new InvalidDataException("Choose an existing page for searchable OCR.");
            if (region != null && page < 0) throw new InvalidDataException("Choose a single page for searchable OCR of a region.");
            if (page < 0 && document.Pages.Count > SearchablePageLimit)
                throw new InvalidDataException("Whole-document searchable OCR accepts up to 12 pages. Choose an individual page.");
            document.RequireEditable();
            var pages = Enumerable.Range(Math.Max(0, page), page < 0 ? document.Pages.Count : 1).ToArray();
            var scans = new List<PageMarkup>();
            foreach (int index in pages)
            {
                var scan = new PageMarkup(document, index);
                scan.CheckScan(source.PageSize(index));
                scans.Add(scan);
            }
            var changes = new Dictionary<int, string>();
            var verify = new List<Action<ClassicPdf>>();
            var editedPages = new List<int>();
            int next = document.NextObjectNumber();
            for (int i = 0; i < pages.Length; i++)
            {
                var lines = await ScannedText.Recognize(source, pages[i], searchable: true, region: region);
                if (lines.Length == 0) continue;
                verify.Add(scans[i].WriteSearchable(changes, ref next, lines));
                editedPages.Add(pages[i]);
            }
            if (editedPages.Count == 0) throw new InvalidDataException(region == null ?
                "Windows OCR found no English text in the selected scan pages." : "Windows OCR found no English text in the selected area.");
            var candidate = document.Incremental(changes);
            if (candidate.Length > ClassicPdf.InputLimit)
                throw new InvalidDataException("The searchable PDF exceeds the 64 MiB PDF limit.");
            var saved = new ClassicPdf(candidate);
            if (!saved.Pages.Select(saved.Raw).SequenceEqual(document.Pages.Select(document.Raw)))
                throw new InvalidDataException("Page references changed in the searchable PDF.");
            foreach (var check in verify) check(saved);
            using (var reopened = await WindowsRenderer.Open(candidate))
            {
                if (reopened.PageCount != document.Pages.Count) throw new InvalidDataException("Windows could not reopen every page of the searchable PDF.");
                foreach (int index in editedPages)
                {
                    double zoom = source.InitialZoom(index);
                    using (var before = await source.Render(index, zoom))
                    using (var after = await reopened.Render(index, zoom))
                    {
                        if (before.Size != after.Size || !PdfEdits.RasterDigest(before).SequenceEqual(PdfEdits.RasterDigest(after)))
                            throw new InvalidDataException("Page pixels changed when adding searchable text.");
                    }
                }
            }
            return candidate;
        }

        internal static async Task<byte[]> Build(WindowsRenderer source)
        {
            int pages = source.PageCount;
            if (pages < 1 || pages > 100)
                throw new InvalidDataException("OCR copies accept PDFs with 1 to 100 pages.");
            using (var pdf = new MemoryStream())
            {
                var offsets = new List<long> { 0 };
                Write(pdf, "%PDF-1.4\n% Image-only Pagivault OCR copy\n");
                Object(pdf, offsets, "<< /Type /Catalog /Pages 2 0 R >>");
                var kids = string.Join(" ", Enumerable.Range(0, pages).Select(i => (3 + i * 3).ToString(CultureInfo.InvariantCulture) + " 0 R"));
                Object(pdf, offsets, string.Format(CultureInfo.InvariantCulture, "<< /Type /Pages /Count {0} /Kids [{1}] >>", pages, kids));
                for (int i = 0; i < pages; i++)
                {
                    var size = source.PageSize(i);
                    string width = (size.Width * .75).ToString("0.######", CultureInfo.InvariantCulture);
                    string height = (size.Height * .75).ToString("0.######", CultureInfo.InvariantCulture);
                    int content = offsets.Count + 1, image = content + 1;
                    Object(pdf, offsets, string.Format(CultureInfo.InvariantCulture,
                        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {0} {1}] /Resources << /XObject << /Scan {2} 0 R >> >> /Contents {3} 0 R >>",
                        width, height, image, content));
                    Object(pdf, offsets, "<<", Encoding.ASCII.GetBytes("q " + width + " 0 0 " + height + " 0 0 cm /Scan Do Q\n"));
                    using (var raster = await source.Render(i, source.ZoomForRaster(i, 2, 2200, 4000000)))
                    using (var encoded = new MemoryStream())
                    {
                        var codec = ImageCodecInfo.GetImageEncoders().Single(item => item.FormatID == ImageFormat.Jpeg.Guid);
                        using (var options = new EncoderParameters(1))
                        {
                            options.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
                            raster.Save(encoded, codec, options);
                        }
                        if (pdf.Length + encoded.Length > ClassicPdf.InputLimit - 65536)
                            throw new InvalidDataException("The generated OCR copy exceeds the 64 MiB PDF limit.");
                        Object(pdf, offsets, string.Format(CultureInfo.InvariantCulture,
                            "<< /Type /XObject /Subtype /Image /Width {0} /Height {1} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode",
                            raster.Width, raster.Height), encoded.ToArray());
                    }
                }
                long xref = pdf.Position;
                Write(pdf, "xref\n0 " + offsets.Count.ToString(CultureInfo.InvariantCulture) + "\n0000000000 65535 f \n");
                foreach (long offset in offsets.Skip(1))
                    Write(pdf, offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
                Write(pdf, string.Format(CultureInfo.InvariantCulture,
                    "trailer\n<< /Size {0} /Root 1 0 R >>\nstartxref\n{1}\n%%EOF\n", offsets.Count, xref));
                var candidate = pdf.ToArray();
                if (new ClassicPdf(candidate).Pages.Count != pages)
                    throw new InvalidDataException("The reconstructed PDF failed the page count check.");
                using (var reopened = await WindowsRenderer.Open(candidate))
                {
                    if (reopened.PageCount != pages) throw new InvalidDataException("Windows could not reopen every reconstructed page.");
                    for (int i = 0; i < pages; i++)
                    {
                        var original = source.PageSize(i);
                        var actual = reopened.PageSize(i);
                        if (Math.Abs(original.Width - actual.Width) > 1 || Math.Abs(original.Height - actual.Height) > 1)
                            throw new InvalidDataException("Page dimensions changed in the OCR copy.");
                    }
                }
                return candidate;
            }
        }

        private static void Object(Stream output, List<long> offsets, string dictionary, byte[] body = null)
        {
            int id = offsets.Count;
            offsets.Add(output.Position);
            Write(output, id.ToString(CultureInfo.InvariantCulture) + " 0 obj\n" + dictionary);
            if (body != null)
            {
                Write(output, " /Length " + body.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n");
                output.Write(body, 0, body.Length);
                Write(output, "\nendstream");
            }
            Write(output, "\nendobj\n");
        }

        private static void Write(Stream output, string value)
        {
            var bytes = Encoding.ASCII.GetBytes(value);
            output.Write(bytes, 0, bytes.Length);
        }
    }
}
