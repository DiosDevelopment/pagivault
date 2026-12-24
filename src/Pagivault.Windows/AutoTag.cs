using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Pagivault.Windows
{
    internal sealed class TagPaint
    {
        internal string Text;
        internal RectangleF Bounds;
        internal double Size;
        internal int Start, End;
        internal int[] Offsets;
        internal bool Image;
    }

    internal sealed class AutoTagReport
    {
        public bool CanApply { get; set; }
        public string Approval { get; set; }
        public AutoTagPage[] Pages { get; set; }
        public string[] Notes { get; set; }
        public AutoTagArtifact[] ArtifactSuggestions { get; set; }
    }

    internal sealed class AutoTagPage
    {
        public int Page { get; set; }
        public AutoTagBlock[] Blocks { get; set; }
        public string[] Notes { get; set; }
    }

    internal sealed class AutoTagBlock
    {
        public string Role { get; set; }
        public string Text { get; set; }
        public AutoTagBlock[] Children { get; set; }
    }

    internal sealed class AutoTagArtifact
    {
        public string Text { get; set; }
        public string Position { get; set; }
        public int[] Pages { get; set; }
    }

    internal sealed class AutoTag
    {
        private sealed class Element
        {
            internal string Role;
            internal TagPaint Paint;
            internal Element[] Children = new Element[0];
            internal int Id, Mcid = -1;

            internal IEnumerable<Element> Walk()
            {
                yield return this;
                foreach (var descendant in Children.SelectMany(child => child.Walk())) yield return descendant;
            }

            internal AutoTagBlock Preview()
            {
                return new AutoTagBlock { Role = Role, Text = Paint == null ? null : Paint.Text,
                    Children = Children.Select(child => child.Preview()).ToArray() };
            }
        }

        private sealed class PagePlan
        {
            internal byte[] Content;
            internal Element Section;
        }

        private static readonly Regex ListMarker = new Regex(@"^\s*(?:[•▪◦‣–-]|[0-9]{1,3}[.)]|[A-Za-z][.)])\s+\S", RegexOptions.CultureInvariant);
        private static readonly Regex Space = new Regex(@"\s+", RegexOptions.CultureInvariant);

        private readonly ClassicPdf pdf;
        private readonly PagePlan[] pages;
        internal readonly AutoTagReport Report;

        internal AutoTag(ClassicPdf pdf)
        {
            this.pdf = pdf;
            pages = new PagePlan[pdf.Pages.Count];
            var previews = new List<AutoTagPage>();
            var notes = new List<string>();
            Report = new AutoTagReport { Pages = new AutoTagPage[0], Notes = new string[0], ArtifactSuggestions = new AutoTagArtifact[0] };
            try
            {
                CheckSource();
                bool usable = true;
                int totalMarks = 0, totalBytes = 0;
                var preferences = pdf.Dereference(pdf.Catalog.Get("ViewerPreferences"));
                bool rtl = preferences != null && Named(preferences.Get("Direction"), "R2L");
                for (int page = 0; page < pages.Length; page++)
                {
                    var editor = new PageTextEditor(pdf, page, true);
                    var items = editor.TagItems.OrderBy(item => item.Start).ToArray();
                    bool complete;
                    var coverage = MarkedContentAudit.ReadTagCoverage(pdf, page, out complete);
                    var pageNotes = new List<string>();
                    var preview = new AutoTagPage { Page = page + 1, Blocks = new AutoTagBlock[0] };
                    previews.Add(preview);
                    if (!complete || editor.HasForeignMarks || coverage.Identifiers.Count != 0 || coverage.UncoveredForms.Count != 0 ||
                        !coverage.PaintOffsets.SetEquals(items.SelectMany(item => item.Offsets)) ||
                        (items.Length != 0 && !ValidRanges(editor.TagContent, items)))
                    {
                        usable = false;
                        pageNotes.Add("Page has paint or marked content whose ownership or reading order could not be established safely.");
                    }
                    else if (items.Length == 0) pageNotes.Add("No unmarked page content needs tags.");
                    else
                    {
                        totalMarks += items.Length;
                        totalBytes += editor.TagContent.Length;
                        if (totalMarks > 5000 || totalBytes > 8 * 1024 * 1024)
                            throw new InvalidDataException("The document exceeds the auto-tag proposal budget.");
                        var children = Layout(items, rtl, pageNotes);
                        pages[page] = new PagePlan { Content = editor.TagContent, Section = Group("Sect", children) };
                        preview.Blocks = children.Select(element => element.Preview()).ToArray();
                    }
                    preview.Notes = pageNotes.ToArray();
                }
                if (totalMarks == 0) notes.Add("No eligible text or images were identified to tag.");
                Report.CanApply = usable && totalMarks != 0;
                if (Report.CanApply) Report.Approval = "tag-v1:" + Cli.Fingerprint(pdf.Source);
                Report.ArtifactSuggestions = FindRepeatingMargins();
                notes.Add("Review the proposed reading order and roles. Layout rules infer structure from geometry and text patterns, and cannot confirm the author's intent.");
            }
            catch (InvalidDataException error) { notes.Add(error.Message); }
            Report.Pages = previews.ToArray();
            Report.Notes = notes.ToArray();
        }

        private void CheckSource()
        {
            pdf.RequireEditable();
            if (string.CompareOrdinal(pdf.Version, "1.4") < 0 || pages.Length > 200)
                throw new InvalidDataException("Auto-tag requires PDF 1.4 through 1.7 and at most 200 pages.");
            var markInfo = pdf.Dereference(pdf.Catalog.Get("MarkInfo"));
            var marked = markInfo == null ? null : pdf.Dereference(markInfo.Get("Marked"));
            if (pdf.StructureRootReference != null || (markInfo != null && markInfo.Entries == null) ||
                (marked != null && marked.Kind != "false"))
                throw new InvalidDataException("Auto-tag requires a document with no existing logical structure.");
            foreach (var reference in pdf.ObjectReferences())
            {
                var node = pdf.Resolve(reference);
                if (node.Get("StructParent") != null || node.Get("StructParents") != null)
                    throw new InvalidDataException("The document has existing structure-parent keys that require review.");
            }
            foreach (var page in pdf.Pages)
            {
                var annotations = pdf.Dereference(pdf.Resolve(page).Get("Annots"));
                if (annotations != null && (annotations.Items == null || annotations.Items.Count != 0))
                    throw new InvalidDataException("Page annotations require a separate tagging workflow.");
            }
        }

        private static bool Named(PdfValue value, string name) { return value != null && value.Kind == "name" && value.Text == name; }

        private AutoTagArtifact[] FindRepeatingMargins()
        {
            return pages.SelectMany((plan, page) => plan == null ? Enumerable.Empty<AutoTagArtifact>() :
                plan.Section.Walk().Select(element => element.Paint).Where(paint => paint != null && !paint.Image &&
                    paint.Text.Length <= 120 && (paint.Bounds.Bottom <= .10f || paint.Bounds.Top >= .90f))
                .Select(paint => new AutoTagArtifact { Text = Space.Replace(paint.Text.Trim(), " "),
                    Position = paint.Bounds.Bottom <= .10f ? "Top margin" : "Bottom margin", Pages = new[] { page + 1 } }))
                .GroupBy(item => new { item.Text, item.Position })
                .Where(group => group.Count() >= Math.Max(3, (pages.Length + 1) / 2) &&
                    group.SelectMany(item => item.Pages).Distinct().Count() == group.Count())
                .Select(group => new AutoTagArtifact { Text = group.Key.Text, Position = group.Key.Position,
                    Pages = group.Select(item => item.Pages[0]).ToArray() }).Take(50).ToArray();
        }

        private static bool ValidRanges(byte[] source, TagPaint[] items)
        {
            int end = 0;
            foreach (var item in items)
            {
                if (source == null || item.Start < end || item.End <= item.Start || item.End > source.Length ||
                    item.Offsets.Any(offset => offset < item.Start || offset >= item.End)) return false;
                end = item.End;
            }
            return true;
        }

        private static Element Group(string role, params Element[] children) { return new Element { Role = role, Children = children }; }
        private static Element Leaf(string role, TagPaint item) { return new Element { Role = role, Paint = item }; }

        private static Element[] Layout(TagPaint[] items, bool rtl, List<string> notes)
        {
            var text = items.Where(item => !item.Image).OrderBy(item => item.Size).ToArray();
            double body = text.Length < 3 ? double.PositiveInfinity : text[text.Length / 2].Size;
            var columns = Columns(items, body, rtl, notes);
            if (columns != null) return columns;
            var rows = new List<List<TagPaint>>();
            foreach (var item in items.OrderBy(Center).ThenBy(item => item.Bounds.Left))
            {
                var last = rows.LastOrDefault();
                if (last == null || item.Image || last[0].Image || Math.Abs(Center(item) - Center(last[0])) >
                    Math.Min(item.Bounds.Height, last[0].Bounds.Height) * .35)
                    rows.Add(new List<TagPaint> { item });
                else last.Add(item);
            }
            var blocks = new List<Element>();
            var flow = new List<TagPaint>();
            for (int row = 0; row < rows.Count;)
            {
                int end = row + 1;
                while (end < rows.Count && Aligned(rows[row], rows[end]) && Nearby(rows[end - 1][0], rows[end][0], 2.2)) end++;
                if (end - row >= 3)
                {
                    AddFlow(blocks, flow, body, rtl, notes);
                    flow.Clear();
                    blocks.Add(Group("Table", rows.Skip(row).Take(end - row).Select(cells => Group("TR",
                        Horizontal(cells, rtl).Select(cell => Leaf("TD", cell)).ToArray())).ToArray()));
                    if (!notes.Contains(TableNote)) notes.Add(TableNote);
                    row = end;
                }
                else
                {
                    flow.AddRange(Horizontal(rows[row], rtl));
                    row++;
                }
            }
            AddFlow(blocks, flow, body, rtl, notes);
            if (items.Any(item => item.Image)) notes.Add("Review the proposed figures. Image descriptions and any text printed within images need separate review.");
            return blocks.ToArray();
        }

        private const string TableNote = "Review aligned rows inferred as tables, including column order and which cells are headers.";
        private static float Center(TagPaint item) { return item.Bounds.Top + item.Bounds.Height / 2; }
        private static bool Nearby(TagPaint a, TagPaint b, double limit)
        { return Center(b) > Center(a) && Center(b) - Center(a) <= Math.Max(a.Bounds.Height, b.Bounds.Height) * limit; }
        private static IOrderedEnumerable<TagPaint> Horizontal(IEnumerable<TagPaint> row, bool rtl)
        { return rtl ? row.OrderByDescending(item => item.Bounds.Right) : row.OrderBy(item => item.Bounds.Left); }

        private static Element[] Columns(TagPaint[] items, double body, bool rtl, List<string> notes)
        {
            if (items.Length < 8 || items.Any(item => item.Image)) return null;
            var headings = items.Where(item => Heading(item, body)).OrderBy(Center).ToArray();
            var text = items.Except(headings).ToArray();
            if (text.Length < 8 || headings.Any(heading => Center(heading) >= text.Select(Center).Min())) return null;
            var ordered = text.OrderBy(item => item.Bounds.Left).ToArray();
            for (int split = 4; split <= ordered.Length - 4; split++)
            {
                var left = ordered.Take(split).ToArray();
                var right = ordered.Skip(split).ToArray();
                if (right[0].Bounds.Left - left.Max(item => item.Bounds.Right) < .035 ||
                    left.Count(item => item.Bounds.Width >= .18f) < 3 || right.Count(item => item.Bounds.Width >= .18f) < 3 ||
                    Math.Min(left.Select(Center).Max(), right.Select(Center).Max()) <=
                    Math.Max(left.Select(Center).Min(), right.Select(Center).Min())) continue;
                notes.Add("The proposal reads two text columns in sequence. Confirm the column order.");
                var blocks = headings.Select(heading => Leaf("H1", heading)).ToList();
                foreach (var column in rtl ? new[] { right, left } : new[] { left, right })
                    AddFlow(blocks, column.OrderBy(Center).ToList(), body, rtl, notes);
                return blocks.ToArray();
            }
            return null;
        }

        private static bool Aligned(List<TagPaint> first, List<TagPaint> next)
        {
            if (first.Count < 2 || next.Count != first.Count || first.Concat(next).Any(item => item.Image || ListMarker.IsMatch(item.Text))) return false;
            var left = Horizontal(first, false).ToArray();
            var right = Horizontal(next, false).ToArray();
            for (int i = 0; i < left.Length; i++)
            {
                if (Math.Abs(left[i].Bounds.Left - right[i].Bounds.Left) > .012) return false;
                if (i > 0 && (left[i].Bounds.Left - left[i - 1].Bounds.Right < .015 ||
                    right[i].Bounds.Left - right[i - 1].Bounds.Right < .015)) return false;
            }
            return true;
        }

        private static bool Heading(TagPaint item, double body) { return item.Size >= 1.25 * body && item.Text.Length <= 100; }
        private static bool SameFlow(TagPaint a, TagPaint b, bool rtl)
        { return Nearby(a, b, 1.85) && Math.Abs((rtl ? a.Bounds.Right - b.Bounds.Right : a.Bounds.Left - b.Bounds.Left)) <= .024; }

        private static void AddFlow(List<Element> blocks, List<TagPaint> flow, double body, bool rtl, List<string> notes)
        {
            if (flow.Zip(flow.Skip(1), (a, b) => !a.Image && !b.Image &&
                Math.Abs(Center(a) - Center(b)) < Math.Min(a.Bounds.Height, b.Bounds.Height) * .35).Any(same => same))
                notes.Add("Some lines share a row. Confirm whether they should be read across or down separate columns.");
            for (int i = 0; i < flow.Count;)
            {
                var first = flow[i];
                if (first.Image) { blocks.Add(Leaf("Figure", first)); i++; continue; }
                if (Heading(first, body)) { blocks.Add(Leaf("H1", first)); i++; continue; }
                bool list = ListMarker.IsMatch(first.Text);
                int end = i + 1;
                while (end < flow.Count && !flow[end].Image && !Heading(flow[end], body) &&
                    ListMarker.IsMatch(flow[end].Text) == list && SameFlow(flow[end - 1], flow[end], rtl) &&
                    Math.Abs(flow[end].Size - first.Size) < first.Size * .15) end++;
                var group = flow.Skip(i).Take(end - i);
                if (end == i + 1) blocks.Add(Leaf("P", first));
                else if (list) blocks.Add(Group("L", group.Select(item => Group("LI", Leaf("LBody", item))).ToArray()));
                else blocks.Add(Group("P", group.Select(item => Leaf("Span", item)).ToArray()));
                i = end;
            }
        }

        internal async Task<byte[]> Build(string approval)
        {
            if (!Report.CanApply) throw new InvalidDataException("This document has no applicable auto-tag proposal. Inspect its preview for details.");
            if (!string.Equals(approval, Report.Approval, StringComparison.Ordinal))
                throw new InvalidDataException("Approve the auto-tag preview for this exact source before saving a copy.");
            var changes = new Dictionary<int, string>();
            int next = pdf.NextObjectNumber(), root = next++, document = next++;
            var entries = new List<string>();
            for (int page = 0; page < pages.Length; page++)
            {
                if (pages[page] == null) continue;
                var plan = pages[page];
                var leaves = new List<Element>();
                WriteElement(plan.Section, document, pdf.Pages[page], changes, leaves, ref next);
                entries.Add(N(page) + " " + Refs(leaves.Select(element => element.Id)));
                int content = next++;
                changes.Add(content, Stream(plan.Content, leaves));
                var dictionary = pdf.Resolve(pdf.Pages[page]);
                changes.Add(pdf.Pages[page].Number, pdf.Replace(Parse(pdf.Replace(dictionary, "Contents", Ref(content))), "StructParents", N(page)));
            }
            changes.Add(root, "<< /Type /StructTreeRoot /K " + Ref(document) + " /ParentTree << /Nums [" +
                string.Join(" ", entries) + "] >> /ParentTreeNextKey " + N(pages.Length) + " >>");
            changes.Add(document, "<< /Type /StructElem /S /Document /P " + Ref(root) + " /K " +
                Refs(pages.Where(page => page != null).Select(page => page.Section.Id)) + " >>");
            var oldMarkInfo = pdf.Dereference(pdf.Catalog.Get("MarkInfo"));
            string markInfo = oldMarkInfo == null ? "<< /Marked true >>" : pdf.Replace(oldMarkInfo, "Marked", "true");
            changes.Add(pdf.Trailer.Get("Root").Number,
                pdf.Replace(Parse(pdf.Replace(pdf.Catalog, "MarkInfo", markInfo)), "StructTreeRoot", Ref(root)));
            var candidate = pdf.Incremental(changes);
            await Verify(candidate, document);
            return candidate;
        }

        private static PdfValue Parse(string value)
        {
            var bytes = PdfSyntax.Bytes.GetBytes(value);
            return new PdfSyntax(bytes, 0, bytes.Length).Read();
        }

        private static string N(int value) { return value.ToString(CultureInfo.InvariantCulture); }
        private static string Ref(int id) { return N(id) + " 0 R"; }
        private static string Refs(IEnumerable<int> ids) { return "[" + string.Join(" ", ids.Select(Ref)) + "]"; }

        private static void WriteElement(Element element, int parent, PdfValue page, Dictionary<int, string> changes,
            List<Element> leaves, ref int next)
        {
            element.Id = next++;
            string kids;
            if (element.Paint == null)
            {
                foreach (var child in element.Children) WriteElement(child, element.Id, page, changes, leaves, ref next);
                kids = Refs(element.Children.Select(child => child.Id));
            }
            else
            {
                element.Mcid = leaves.Count;
                leaves.Add(element);
                kids = N(element.Mcid);
            }
            changes.Add(element.Id, "<< /Type /StructElem /S /" + element.Role + " /P " + Ref(parent) + " /Pg " +
                N(page.Number) + " " + N(page.Generation) + " R /K " + kids + " >>");
        }

        private static string Stream(byte[] content, IEnumerable<Element> leaves)
        {
            string original = PdfSyntax.Bytes.GetString(content);
            var output = new StringBuilder(original.Length);
            int written = 0;
            foreach (var leaf in leaves.OrderBy(element => element.Paint.Start))
            {
                var item = leaf.Paint;
                output.Append(original, written, item.Start - written);
                output.Append("\n/").Append(leaf.Role).Append(" << /MCID ").Append(N(leaf.Mcid)).Append(" >> BDC\n");
                output.Append(original, item.Start, item.End - item.Start).Append("\nEMC\n");
                written = item.End;
            }
            output.Append(original, written, original.Length - written);
            return "<< /Length " + N(output.Length) + " >>\nstream\n" + output + "\nendstream";
        }

        private async Task Verify(byte[] candidate, int document)
        {
            var reopened = new ClassicPdf(candidate);
            if (reopened.Pages.Count != pages.Length || !reopened.Pages.Zip(pdf.Pages, ClassicPdf.Same).All(same => same) ||
                reopened.Tags.Count != 1 || reopened.Tags[0].Reference.Number != document || reopened.Tags[0].Role != "Document") throw VerificationError();
            var sections = reopened.Tags[0].Children;
            if (sections.Count != pages.Count(plan => plan != null)) throw VerificationError();
            int section = 0;
            for (int page = 0; page < pages.Length; page++)
            {
                var plan = pages[page];
                if (plan == null) continue;
                VerifyElement(plan.Section, sections[section++], document, page);
                var leaves = plan.Section.Walk().Where(element => element.Paint != null).ToArray();
                var tree = reopened.InspectParentTree(page);
                if (tree.ParentKey != page || tree.Associations.Length != leaves.Length ||
                    tree.Associations.Any(slot => slot.Status != "matched")) throw VerificationError();
                bool complete;
                var coverage = MarkedContentAudit.ReadTagCoverage(reopened, page, out complete);
                if (!complete || coverage.UncoveredPaint != 0 || coverage.UncoveredForms.Count != 0 || coverage.Duplicates.Count != 0 ||
                    !new HashSet<int>(coverage.Identifiers.Keys).SetEquals(leaves.Select(leaf => leaf.Mcid))) throw VerificationError();
                var text = MarkedText.ReadForExport(reopened, page);
                foreach (var leaf in leaves.Where(element => !element.Paint.Image))
                {
                    string read;
                    if (!text.TryGetValue(leaf.Mcid, out read) || Space.Replace(read.Trim(), " ") !=
                        Space.Replace(leaf.Paint.Text.Trim(), " "))
                        throw new InvalidDataException("Tagged text could not be recovered exactly from the verified copy.");
                }
            }
            using (var before = await WindowsRenderer.Open(pdf.Source))
            using (var after = await WindowsRenderer.Open(candidate))
            {
                if (before.PageCount != pages.Length || after.PageCount != pages.Length) throw VerificationError();
                for (int page = 0; page < pages.Length; page++)
                {
                    var size = before.PageSize(page);
                    if (size != after.PageSize(page)) throw VerificationError();
                    double zoom = before.ZoomForRaster(page, 1, 2400, 3500000);
                    using (var a = await before.Render(page, zoom))
                    using (var b = await after.Render(page, zoom))
                        if (a.Size != b.Size || !PdfEdits.RasterDigest(a).SequenceEqual(PdfEdits.RasterDigest(b)))
                            throw new InvalidDataException("Auto-tag verification found a page appearance change on page " + N(page + 1) + ".");
                }
            }
        }

        private static void VerifyElement(Element expected, PdfTag actual, int parent, int page)
        {
            var backlink = actual.Dictionary.Get("P");
            if (actual.Reference.Number != expected.Id || actual.Role != expected.Role || actual.Page != page ||
                backlink == null || backlink.Kind != "reference" || backlink.Number != parent ||
                actual.Mcid != expected.Mcid || actual.Children.Count != expected.Children.Length) throw VerificationError();
            for (int i = 0; i < expected.Children.Length; i++) VerifyElement(expected.Children[i], actual.Children[i], expected.Id, page);
        }

        private static InvalidDataException VerificationError()
        { return new InvalidDataException("The reopened copy did not match the approved structure and content coverage."); }
    }
}
