using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Pagivault.Windows
{
    internal sealed class SemanticPreviewData
    {
        public SemanticPreviewData() { }
        public string Html { get; set; }
        public string ReadingOrder { get; set; }
        public string[] Notes { get; set; }
    }

    internal sealed class SpeechPreviewData
    {
        internal const int CharacterLimit = 24000;
        public int? Page { get; set; }
        public string Language { get; set; }
        public string Text { get; set; }
        public bool Truncated { get; set; }
    }

    internal sealed class SemanticPreview
    {
        internal const int Limit = 2 * 1024 * 1024;
        internal const string Doctype = "<!doctype html>\n";
        internal const string Metadata = "<meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" " +
            "content=\"default-src 'none'; base-uri 'none'; form-action 'none'\">";
        internal const string Notice = "Tagged reading-order preview. Review the PDF and test with assistive technology to assess accessibility.";
        private readonly ClassicPdf pdf;
        private readonly TaggedTextReader reader;
        private readonly Dictionary<int, PdfTag> tags;
        private readonly StringBuilder html = new StringBuilder();
        private readonly StringBuilder reading = new StringBuilder();
        private readonly SortedSet<string> notes = new SortedSet<string>(StringComparer.Ordinal);
        private readonly int? speechPage;
        private readonly HashSet<int> speechTags;
        private Dictionary<string, PdfValue> ids;
        private HashSet<string> duplicateIds;
        private bool readIds;

        private SemanticPreview(ClassicPdf pdf, int? speechPage = null)
        {
            this.pdf = pdf;
            this.speechPage = speechPage;
            reader = new TaggedTextReader(pdf);
            tags = PdfEdits.Flatten(pdf.Tags).ToDictionary(tag => tag.Reference.Number);
            if (speechPage >= 0)
            {
                speechTags = new HashSet<int>();
                foreach (var root in pdf.Tags) AddSpeechBranch(root, speechPage.Value, speechTags);
            }
        }

        internal static SemanticPreviewData Build(ClassicPdf pdf)
        {
            if (pdf.Tags.Count == 0) throw new InvalidDataException("A semantic preview requires a resolved PDF structure tree.");
            if (pdf.Pages.Count > 500) throw new InvalidDataException("Semantic preview supports up to 500 pages.");
            return new SemanticPreview(pdf).Build();
        }

        internal static SpeechPreviewData Speech(ClassicPdf pdf, int page)
        {
            if (page < -1 || page >= pdf.Pages.Count) throw new InvalidDataException("Choose an existing page.");
            if (pdf.Tags.Count == 0) throw new InvalidDataException("Read aloud requires a resolved PDF structure tree.");
            if (page < 0 && pdf.Pages.Count > 500)
                throw new InvalidDataException("Whole-document read aloud supports up to 500 pages. Choose the current page.");

            var preview = new SemanticPreview(pdf, page);
            foreach (var root in pdf.Tags) preview.Render(root, 0);
            var result = new SpeechPreviewData { Page = page < 0 ? (int?)null : page + 1,
                Truncated = preview.reading.Length > SpeechPreviewData.CharacterLimit };
            int end = Math.Min(preview.reading.Length, SpeechPreviewData.CharacterLimit);
            if (result.Truncated && char.IsHighSurrogate(preview.reading[end - 1])) end--;
            result.Text = preview.reading.ToString(0, end).Trim();
            string language = DocumentAnalysis.Text(pdf.Catalog.Get("Lang"));
            if (language != null && language.Length <= 64 && Regex.IsMatch(language, @"\A[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8})*\z"))
                result.Language = language;
            return result;
        }

        private static bool AddSpeechBranch(PdfTag tag, int page, HashSet<int> included)
        {
            bool relevant = tag.Page == page;
            foreach (var child in tag.Children) relevant |= AddSpeechBranch(child, page, included);
            if (relevant) included.Add(tag.Reference.Number);
            return relevant;
        }

        internal static Task Save(string path, SemanticPreviewData preview, CancellationToken cancellation)
        {
            if (!string.Equals(Path.GetExtension(path), ".html", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose an .html filename for the semantic export.");
            if (File.Exists(path)) throw new IOException("Choose a new export filename.");
            if (preview == null || string.IsNullOrEmpty(preview.Html) || preview.Html.Length > Limit)
                throw new InvalidDataException("The isolated worker returned invalid semantic HTML.");
            cancellation.ThrowIfCancellationRequested();
            return VerifiedOutput.Publish(path, Encoding.UTF8.GetBytes(preview.Html), staged =>
            {
                cancellation.ThrowIfCancellationRequested();
                return Task.FromResult(0);
            });
        }

        private SemanticPreviewData Build()
        {
            string title = DocumentAnalysis.Title(pdf);
            string lang = DocumentAnalysis.Text(pdf.Catalog.Get("Lang"));
            if (string.IsNullOrWhiteSpace(title)) title = "PDF semantic preview";
            Html(Doctype + "<html");
            if (lang != null && Regex.IsMatch(lang, @"\A[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8})*\z"))
                Html(" lang=\"" + lang + "\"");
            Html("><head>" + Metadata + "<title>");
            Text(title);
            Html("</title></head><body><main>\n");
            foreach (var tag in pdf.Tags) Render(tag, 0);
            Html("</main><aside aria-label=\"Preview limitations\"><p>");
            Text(Notice);
            Html("</p>");
            foreach (string note in notes)
            {
                Html("<p>");
                Text(note);
                Html("</p>");
            }
            Html("</aside></body></html>\n");
            return new SemanticPreviewData { Html = html.ToString(), ReadingOrder = reading.ToString(), Notes = notes.ToArray() };
        }

        private void Render(PdfTag tag, int depth)
        {
            if (speechTags != null && !speechTags.Contains(tag.Reference.Number)) return;
            switch (tag.Role)
            {
                case "Document":
                    RenderChildren(tag, depth);
                    return;
                case "Part":
                case "Sect":
                case "Div":
                case "Art":
                    Html("<section>");
                    RenderChildren(tag, depth);
                    Html("</section>\n");
                    return;
                case "Table":
                    RenderTable(tag, depth);
                    return;
                case "Figure":
                    RenderFigure(tag, depth);
                    return;
                case "Form":
                    RenderForm(tag, depth);
                    return;
                case "L":
                    RenderList(tag, depth);
                    return;
            }
            if (PdfEdits.IsHeading(tag.Role) || tag.Role == "P" || tag.Role == "Caption")
            {
                string element = PdfEdits.IsHeading(tag.Role) ? tag.Role.ToLowerInvariant() : "p";
                Html("<" + element + ">");
                bool simple = tag.Children.All(IsInlineTree);
                if (simple) Inline(tag, depth);
                else OwnText(tag, depth);
                Html("</" + element + ">\n");
                if (!simple) RenderChildren(tag, depth + 1);
                return;
            }
            if (tag.Role == "H") notes.Add("An unnumbered heading has no inferred HTML heading level.");
            else if (tag.Role == "Link") notes.Add("Link text is included without its destination.");
            else if (!IsInline(tag.Role)) notes.Add("Some structure roles appear as text without a matching HTML element.");
            string text = ReadText(tag);
            if (!string.IsNullOrWhiteSpace(text))
            {
                Html("<p>");
                Text(text);
                Html("</p>\n");
                Line(tag, text, depth);
            }
            RenderChildren(tag, depth + 1);
        }

        private void RenderChildren(PdfTag tag, int depth)
        {
            foreach (var child in tag.Children) Render(child, depth);
        }

        private static bool IsInline(string role)
        {
            return role == "Span" || role == "Link" || role == "Quote" || role == "Reference" ||
                role == "Code" || role == "Lbl" || role == "RB" || role == "RT" || role == "RP";
        }

        private static bool IsInlineTree(PdfTag tag) { return IsInline(tag.Role) && tag.Children.All(IsInlineTree); }

        private bool Inline(PdfTag tag, int depth)
        {
            if (tag.Role == "Link") notes.Add("Link text is included without its destination.");
            bool emitted = OwnText(tag, depth);
            foreach (var child in tag.Children)
            {
                if (emitted) Html(" ");
                emitted |= Inline(child, depth + 1);
            }
            return emitted;
        }

        private bool OwnText(PdfTag tag, int depth)
        {
            string text = ReadText(tag);
            if (string.IsNullOrWhiteSpace(text)) return false;
            Text(text);
            Line(tag, text, depth);
            return true;
        }

        private void RenderFigure(PdfTag tag, int depth)
        {
            string alt = DocumentAnalysis.Text(tag.Dictionary.Get("Alt"));
            if (string.IsNullOrWhiteSpace(alt)) alt = DocumentAnalysis.Text(tag.Dictionary.Get("ActualText"));
            Html("<figure>");
            if (string.IsNullOrWhiteSpace(alt)) notes.Add("A figure has no recorded description.");
            else
            {
                Html("<p>");
                Text(alt);
                Html("</p>");
                Line(tag, alt, depth);
            }
            notes.Add("Figure descriptions are included as text. Figure images are omitted.");
            var caption = tag.Children.LastOrDefault();
            foreach (var child in tag.Children)
            {
                if (child != caption || child.Role != "Caption") Render(child, depth + 1);
                else
                {
                    Html("<figcaption>");
                    RenderContents(child, depth + 1);
                    Html("</figcaption>");
                }
            }
            Html("</figure>\n");
        }

        private void RenderForm(PdfTag tag, int depth)
        {
            string label = DocumentAnalysis.Text(tag.Dictionary.Get("Alt"));
            if (string.IsNullOrWhiteSpace(label))
            {
                try
                {
                    var item = pdf.Dereference(tag.Dictionary.Get("K"));
                    if (ClassicPdf.Named(item == null ? null : item.Get("Type"), "OBJR"))
                    {
                        var widget = pdf.Dereference(item.Get("Obj"));
                        if (ClassicPdf.Named(widget == null ? null : widget.Get("Subtype"), "Widget"))
                        {
                            var chain = new List<PdfValue>();
                            var seen = new HashSet<int>();
                            for (int level = 0; widget != null && level < 32; level++)
                            {
                                chain.Add(widget);
                                var parent = widget.Get("Parent");
                                if (parent == null || parent.Kind != "reference" || !seen.Add(parent.Number)) break;
                                widget = pdf.Resolve(parent);
                            }
                            label = chain.Select(field => DocumentAnalysis.Text(field.Get("TU"))).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ??
                                chain.Select(field => DocumentAnalysis.Text(field.Get("T"))).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
                        }
                    }
                }
                catch (InvalidDataException) { }
            }
            if (string.IsNullOrWhiteSpace(label)) notes.Add("A form tag has no recoverable accessible label.");
            else
            {
                Html("<p>");
                Text("Form field: " + label);
                Html("</p>\n");
                Line(tag, label, depth);
            }
            notes.Add("Form labels are previewed as text. Field values and actions are omitted.");
            RenderChildren(tag, depth + 1);
        }

        private void RenderList(PdfTag tag, int depth)
        {
            if (tag.Children.Count == 0 || tag.Children.Any(item => item.Role != "LI"))
            {
                notes.Add("An irregular list is displayed in tag order without HTML list markup.");
                RenderChildren(tag, depth);
                return;
            }
            var attribute = pdf.Dereference(tag.Dictionary.Get("A"));
            var style = ClassicPdf.Named(attribute == null ? null : attribute.Get("O"), "List") ? attribute.Get("ListNumbering") : null;
            string kind = style != null && style.Kind == "name" ? style.Text : null;
            string numbering;
            switch (kind)
            {
                case "Decimal": numbering = "1"; break;
                case "UpperRoman": numbering = "I"; break;
                case "LowerRoman": numbering = "i"; break;
                case "UpperAlpha": numbering = "A"; break;
                case "LowerAlpha": numbering = "a"; break;
                default: numbering = null; break;
            }
            string container = numbering != null ? "ol" : kind == "Disc" || kind == "Circle" || kind == "Square" ? "ul" : "div";
            Html("<" + container + (numbering != null ? " type=\"" + numbering + "\"" : container == "div" ? " role=\"list\"" : "") + ">");
            string element = container == "div" ? "div" : "li";
            foreach (var item in tag.Children)
            {
                Html("<" + element + (container == "div" ? " role=\"listitem\"" : "") + ">");
                string text = ReadText(item);
                if (!string.IsNullOrWhiteSpace(text)) { Text(text); Line(item, text, depth); }
                RenderChildren(item, depth + 1);
                Html("</" + element + ">");
            }
            Html("</" + container + ">\n");
        }

        private void RenderTable(PdfTag tag, int depth)
        {
            TableGrid grid;
            try { grid = TableGrid.Read(pdf, tag.Reference); }
            catch (InvalidDataException)
            {
                notes.Add("A table with an unsupported grid is displayed in tag order without HTML table markup.");
                RenderChildren(tag, depth + 1);
                return;
            }
            Line(tag, grid.Rows + " row(s), " + grid.Columns + " column(s)", depth);
            var headers = grid.Cells.Where(cell => cell.Role == "TH").ToDictionary(cell => cell.Number);
            var rows = grid.Cells.ToLookup(cell => cell.Row);
            Html("<table>\n");
            string trailingCaption = null;
            var caption = tag.Children.FirstOrDefault(item => item.Role == "Caption");
            if (caption != null)
            {
                int before = reading.Length;
                Html("<caption>");
                RenderContents(caption, depth + 1);
                Html("</caption>\n");
                if (caption == tag.Children.Last())
                {
                    trailingCaption = reading.ToString(before, reading.Length - before);
                    reading.Length = before;
                }
            }
            foreach (var group in grid.Groups)
            {
                string element = group.Role.ToLowerInvariant();
                Html("<" + element + ">\n");
                for (int row = group.FirstRow; row < group.FirstRow + group.RowCount; row++)
                {
                    Html("<tr>");
                    foreach (var cell in rows[row]) RenderCell(cell, headers, depth);
                    Html("</tr>\n");
                }
                Html("</" + element + ">\n");
            }
            Html("</table>\n");
            if (trailingCaption != null) AppendReading(trailingCaption);
        }

        private void RenderCell(TableCellPosition cell, Dictionary<int, TableCellPosition> headers, int depth)
        {
            var tag = tags[cell.Number];
            bool heading = cell.Role == "TH";
            string element = heading ? "th" : "td";
            Html("<" + element);
            if (heading) Html(" id=\"" + HeaderId(cell) + "\"");
            if (cell.RowSpan > 1) Html(" rowspan=\"" + Format(cell.RowSpan) + "\"");
            if (cell.ColSpan > 1) Html(" colspan=\"" + Format(cell.ColSpan) + "\"");
            string scope = DocumentAnalysis.HeaderScope(pdf, tag);
            if (scope == "Row" || scope == "Column") Html(scope == "Row" ? " scope=\"row\"" : " scope=\"col\"");
            if (scope == "Both") notes.Add("A PDF header has Both scope. Review its HTML header relationships.");
            var linkedHeaders = Associations(tag, headers);
            string associated = linkedHeaders == null ? null : string.Join(" ", linkedHeaders.Select(HeaderId));
            if (!string.IsNullOrEmpty(associated)) Html(" headers=\"" + associated + "\"");
            Html(">");
            string context = "row " + cell.Row + ", column " + cell.Column;
            if (speechPage.HasValue && linkedHeaders != null)
            {
                var labels = linkedHeaders.Select(header => string.Join(" ", PdfEdits.Flatten(new[] { tags[header.Number] })
                    .Select(ReadText).Where(value => !string.IsNullOrWhiteSpace(value)))).Where(value => value.Length != 0).ToArray();
                if (labels.Length != 0) context += ", headers " + string.Join(", ", labels);
            }
            else if (associated != null) context += ", headers " + associated;
            Line(tag, context, depth + 1);
            RenderContents(tag, depth + 2);
            Html("</" + element + ">");
        }

        private void RenderContents(PdfTag tag, int depth)
        {
            if (tag.Children.All(IsInlineTree)) Inline(tag, depth);
            else
            {
                OwnText(tag, depth);
                RenderChildren(tag, depth + 1);
            }
        }

        private TableCellPosition[] Associations(PdfTag cell, Dictionary<int, TableCellPosition> headers)
        {
            var list = DocumentAnalysis.TableAttribute(pdf, cell, "Headers");
            if (list == null) return null;
            try
            {
                if (!readIds)
                {
                    readIds = true;
                    ids = pdf.ReadStructureIds();
                    duplicateIds = new HashSet<string>(PdfEdits.Flatten(pdf.Tags).Select(tag => tag.Dictionary.Get("ID"))
                        .Where(id => id != null && id.Kind == "string")
                        .GroupBy(PdfNameTree.ByteKey, StringComparer.Ordinal).Where(group => group.Count() > 1)
                        .Select(group => group.Key), StringComparer.Ordinal);
                }
                if (ids == null || duplicateIds == null || list.Items == null || list.Items.Count > 64)
                    throw new InvalidDataException("Unsupported header identifier list.");
                var result = new List<TableCellPosition>();
                foreach (var item in list.Items)
                {
                    string key = PdfNameTree.ByteKey(item);
                    PdfValue reference;
                    TableCellPosition header;
                    if (duplicateIds.Contains(key) || !ids.TryGetValue(key, out reference) || reference.Kind != "reference" ||
                        ClassicPdf.Same(reference, cell.Reference) || !headers.TryGetValue(reference.Number, out header) ||
                        header.Generation != reference.Generation || PdfNameTree.ByteKey(pdf.Resolve(reference).Get("ID")) != key)
                        throw new InvalidDataException("Unresolved header identifier.");
                    if (!result.Contains(header)) result.Add(header);
                }
                return result.ToArray();
            }
            catch (InvalidDataException)
            {
                notes.Add("Unresolved or unsupported explicit table header associations were omitted.");
                return null;
            }
        }

        private string ReadText(PdfTag tag)
        {
            if (speechPage >= 0 && tag.Page != speechPage.Value) return null;
            string text = reader.Read(tag);
            if (string.IsNullOrWhiteSpace(text) && tag.ClaimedMcid.HasValue)
                notes.Add("Some marked-content text could not be recovered.");
            return text;
        }

        private void Line(PdfTag tag, string content, int depth)
        {
            if (speechPage.HasValue)
            {
                if (speechPage >= 0 && tag.Page != speechPage.Value) return;
                string clean = DocumentExport.Clean(content);
                AppendReading(clean + Environment.NewLine);
                return;
            }
            reading.Append(' ', Math.Min(depth, 48) * 2).Append('/').Append(DocumentExport.Clean(tag.Role))
                .Append("  ").Append(DocumentAnalysis.ObjectLabel(tag.Reference));
            if (tag.Page >= 0) reading.Append("  Page ").Append(tag.Page + 1);
            reading.Append("  ").AppendLine(DocumentExport.Clean(content));
            if (reading.Length > Limit) throw new InvalidDataException("The reading-order preview exceeds its output budget.");
        }

        private void AppendReading(string value)
        {
            reading.Append(value);
            if (reading.Length > Limit) throw new InvalidDataException(speechPage.HasValue
                ? "The speech preview exceeds its output budget. Try the current page."
                : "The reading-order preview exceeds its output budget.");
        }
        private void Text(string value) { if (!speechPage.HasValue) Html(WebUtility.HtmlEncode(DocumentExport.Clean(value))); }
        private void Html(string value)
        {
            if (speechPage.HasValue) return;
            html.Append(value);
            if (html.Length > Limit) throw new InvalidDataException("The semantic HTML exceeds its output budget.");
        }
        private static string Format(int value) { return value.ToString(CultureInfo.InvariantCulture); }
        private static string HeaderId(TableCellPosition cell) { return "pdf-h-" + Format(cell.Number) + "-" + Format(cell.Generation); }
    }
}
