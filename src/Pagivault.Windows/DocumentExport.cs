using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace Pagivault.Windows
{
    internal static class DocumentExport
    {
        private const int TextLimit = 2 * 1024 * 1024;
        private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        internal static bool IsImage(string extension)
        {
            return extension == ".png" || extension == ".jpg" || extension == ".jpeg";
        }

        internal static async Task Save(SandboxDocument document, string path, int page, CancellationToken cancellation)
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (!IsImage(extension) && extension != ".txt" && extension != ".html" && extension != ".docx")
                throw new InvalidDataException("Choose .png, .jpg, .txt, .html or .docx for the export.");
            if (page < -1 || page >= document.Snapshot.PageCount)
                throw new InvalidDataException("Choose an existing page for the export.");
            if (File.Exists(path)) throw new IOException("Choose a new export filename.");
            byte[] bytes;
            if (IsImage(extension))
            {
                using (var raster = await document.Render(Math.Max(0, page), 1.5, 0, cancellation))
                using (var output = new MemoryStream())
                {
                    raster.Save(output, extension == ".png" ? ImageFormat.Png : ImageFormat.Jpeg);
                    bytes = output.ToArray();
                }
            }
            else
            {
                var blocks = await document.ExportText(page, cancellation);
                if (blocks == null || blocks.Length > 10000 || blocks.Any(block => block == null || block.Page < 1 ||
                    block.Page > document.Snapshot.PageCount || block.Role == null || block.Role.Length > 32 ||
                    block.Text == null || block.Text.Length > 64000) || blocks.Sum(block => (long)block.Text.Length) > TextLimit)
                    throw new InvalidDataException("Invalid text export data from the document worker.");
                if (blocks.Length == 0) throw new InvalidDataException("No supported text was found for this export.");
                if (extension == ".docx") bytes = Word(blocks);
                else if (extension == ".html") bytes = Encoding.UTF8.GetBytes(Html(blocks));
                else bytes = Encoding.UTF8.GetBytes(string.Join("\r\n\r\n", blocks.Select(block => block.Text)) + "\r\n");
            }
            cancellation.ThrowIfCancellationRequested();
            await VerifiedOutput.Publish(path, bytes, staged =>
            {
                cancellation.ThrowIfCancellationRequested();
                return Task.FromResult(0);
            });
        }

        internal static ExportTextBlock[] Extract(ClassicPdf document, int requested)
        {
            if (requested < -1 || requested >= document.Pages.Count)
                throw new InvalidDataException("Choose an existing page for the export.");
            if (requested < 0 && document.Pages.Count > 500)
                throw new InvalidDataException("Whole-document text export supports up to 500 pages. Export an individual page.");
            var result = new List<ExportTextBlock>();
            int total = 0;
            Action<int, string, string> append = (page, role, text) =>
            {
                if (text == null) return;
                text = Clean(text);
                if (string.IsNullOrWhiteSpace(text)) return;
                total += text.Length;
                if (total > TextLimit || result.Count >= 10000)
                    throw new InvalidDataException("Extracted text exceeds the export budget.");
                result.Add(new ExportTextBlock { Page = page + 1, Role = role, Text = text });
            };
            if (document.Tags.Count == 0)
            {
                int first = Math.Max(0, requested), end = requested < 0 ? document.Pages.Count : first + 1;
                for (int page = first; page < end; page++)
                    append(page, "P", MarkedText.ReadUntaggedPage(document, page));
            }
            else
            {
                var reader = new TaggedTextReader(document);
                var seen = new HashSet<Tuple<int, string, int>>();
                foreach (var tag in PdfEdits.Flatten(document.Tags))
                {
                    int id = tag.FormStream == null ? tag.Mcid : tag.FormMcid;
                    if (tag.Page < 0 || (requested >= 0 && tag.Page != requested) ||
                        id < 0 || tag.Role == "Figure") continue;
                    string text = reader.Read(tag);
                    if (text == null || !seen.Add(Tuple.Create(tag.Page,
                        tag.FormStream == null ? null : DocumentAnalysis.ObjectLabel(tag.FormStream), id))) continue;
                    if (text != null && text.Length > 64000) throw new InvalidDataException("One text block exceeds the export budget.");
                    string role = Heading(tag.Role) == 0 ? "P" : tag.Role;
                    append(tag.Page, role, text);
                }
            }
            return result.ToArray();
        }

        private static string Html(IEnumerable<ExportTextBlock> blocks)
        {
            var html = new StringBuilder("<!doctype html><html><head><meta charset=\"utf-8\"><title>PDF text export</title></head><body><main>\n");
            foreach (var block in blocks)
            {
                int level = Heading(block.Role);
                string tag = level == 0 ? "p" : "h" + level.ToString(CultureInfo.InvariantCulture);
                html.Append('<').Append(tag).Append('>').Append(WebUtility.HtmlEncode(block.Text)).Append("</").Append(tag).Append(">\n");
            }
            return html.Append("</main></body></html>\n").ToString();
        }

        private static byte[] Word(IEnumerable<ExportTextBlock> blocks)
        {
            using (var output = new MemoryStream())
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
                {
                    WriteEntry(zip, "[Content_Types].xml",
                        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                        "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                        "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
                    WriteEntry(zip, "_rels/.rels",
                        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
                    var document = new StringBuilder("<w:document xmlns:w=\"" + WordNamespace + "\"><w:body>");
                    foreach (var block in blocks)
                    {
                        int level = Heading(block.Role);
                        document.Append("<w:p>");
                        if (level != 0)
                            document.Append("<w:pPr><w:outlineLvl w:val=\"").Append(level - 1).Append("\"/></w:pPr>");
                        document.Append("<w:r>");
                        if (level != 0) document.Append("<w:rPr><w:b/></w:rPr>");
                        var lines = block.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                        for (int i = 0; i < lines.Length; i++)
                        {
                            if (i > 0) document.Append("<w:br/>");
                            document.Append("<w:t xml:space=\"preserve\">").Append(SecurityElement.Escape(lines[i])).Append("</w:t>");
                        }
                        document.Append("</w:r></w:p>");
                    }
                    WriteEntry(zip, "word/document.xml", document.Append("</w:body></w:document>").ToString());
                }
                return output.ToArray();
            }
        }

        private static int Heading(string role)
        {
            return role != null && role.Length == 2 && role[0] == 'H' && role[1] >= '1' && role[1] <= '6' ? role[1] - '0' : 0;
        }

        internal static string Clean(string text)
        {
            var result = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsSurrogatePair(text, i)) result.Append(text[i]).Append(text[++i]);
                else if (XmlConvert.IsXmlChar(text[i])) result.Append(text[i]);
            }
            return result.ToString();
        }

        internal static void WriteEntry(ZipArchive zip, string filename, string value)
        {
            using (var writer = new StreamWriter(zip.CreateEntry(filename, CompressionLevel.Optimal).Open(), new UTF8Encoding(false)))
                writer.Write(value);
        }
    }

    internal sealed class TaggedTextReader
    {
        private readonly ClassicPdf document;
        private readonly Dictionary<int, IDictionary<int, string>> pages = new Dictionary<int, IDictionary<int, string>>();
        private readonly Queue<int> cachedPages = new Queue<int>();
        private readonly Dictionary<int, FormOwnerReport> formReports = new Dictionary<int, FormOwnerReport>();
        private readonly Dictionary<Tuple<int, string>, IDictionary<int, string>> formTexts =
            new Dictionary<Tuple<int, string>, IDictionary<int, string>>();
        private int remainingScans;

        internal TaggedTextReader(ClassicPdf document, int maximumScans = int.MaxValue)
        {
            this.document = document;
            remainingScans = maximumScans;
        }

        internal string Read(PdfTag tag)
        {
            if (tag.Page < 0) return null;
            if (tag.FormStream != null) return ReadForm(tag);
            if (tag.Mcid < 0) return null;
            string actual = DocumentAnalysis.Text(tag.Dictionary.Get("ActualText"));
            if (!string.IsNullOrWhiteSpace(actual)) return actual;
            return Read(tag.Page, tag.Mcid);
        }

        internal bool HasFormOwner(PdfTag tag)
        {
            FormOwnerReport report;
            if (!formReports.TryGetValue(tag.Page, out report))
            {
                if (remainingScans == 0) return false;
                remainingScans--;
                if (formReports.Count == 16) formReports.Clear();
                formReports.Add(tag.Page, report = document.InspectFormOwners(tag.Page));
            }
            if (!report.Complete) return false;
            string name = DocumentAnalysis.ObjectLabel(tag.FormStream);
            var form = report.Forms.FirstOrDefault(scope => scope.Object == name && scope.InvocationSites == 1 && scope.KeyStatus == "owner-array");
            var owner = form == null ? null : form.Associations.FirstOrDefault(slot => slot.Mcid == tag.FormMcid);
            return owner != null && owner.ContentStatus == "sequence-present" && owner.OwnerStatus == "matched" &&
                owner.MappedOwner == DocumentAnalysis.ObjectLabel(tag.Reference);
        }

        private string ReadForm(PdfTag tag)
        {
            if (!HasFormOwner(tag)) return null;
            string actual = DocumentAnalysis.Text(tag.Dictionary.Get("ActualText"));
            if (!string.IsNullOrWhiteSpace(actual)) return actual;
            var key = Tuple.Create(tag.Page, DocumentAnalysis.ObjectLabel(tag.FormStream));
            IDictionary<int, string> values;
            if (!formTexts.TryGetValue(key, out values))
            {
                if (remainingScans == 0) return null;
                remainingScans--;
                if (formTexts.Count == 16) formTexts.Clear();
                formTexts.Add(key, values = MarkedText.ReadFormForExport(document, tag.Page, tag.FormStream));
            }
            string text;
            return values.TryGetValue(tag.FormMcid, out text) ? text : null;
        }

        internal string Read(int pageIndex, int mcid)
        {
            IDictionary<int, string> page;
            if (!pages.TryGetValue(pageIndex, out page))
            {
                if (remainingScans == 0) return null;
                remainingScans--;
                if (cachedPages.Count == 16) pages.Remove(cachedPages.Dequeue());
                pages.Add(pageIndex, page = MarkedText.ReadForExport(document, pageIndex));
                cachedPages.Enqueue(pageIndex);
            }
            string text;
            return page.TryGetValue(mcid, out text) ? text : null;
        }
    }
}
