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
        internal bool Image, FormFigure;
    }

    internal sealed class AutoTagReport
    {
        public bool CanApply { get; set; }
        public string Approval { get; set; }
        public string OrderBasis { get; set; }
        public AutoTagPage[] Pages { get; set; }
        public string[] Notes { get; set; }
        public AutoTagArtifact[] ArtifactSuggestions { get; set; }
    }

    internal sealed class AutoTagPage
    {
        public int Page { get; set; }
        public int OrderParent { get; set; }
        public AutoTagBlock[] Blocks { get; set; }
        public string[] Notes { get; set; }
    }

    internal sealed class AutoTagBlock
    {
        public string Role { get; set; }
        public int OrderId { get; set; }
        public string Text { get; set; }
        public string HeaderScope { get; set; }
        public string[] AllowedRoles { get; set; }
        public AutoTagBlock[] Children { get; set; }
        public AutoTagBounds Bounds { get; set; }
    }

    internal sealed class AutoTagBounds
    {
        public float X { get; set; }
        public float Y { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }
    }

    internal sealed class AutoTagReviewPlan
    {
        public string Basis { get; set; }
        public AutoTagSiblingOrder[] Groups { get; set; }
        public AutoTagRoleChange[] Roles { get; set; }

        internal string Approval()
        {
            var canonical = new StringBuilder(Basis);
            foreach (var group in (Groups ?? new AutoTagSiblingOrder[0]).OrderBy(group => group.Parent))
            {
                canonical.Append('\n').Append(group.Parent.ToString(CultureInfo.InvariantCulture)).Append(':');
                foreach (int child in group.Children)
                    canonical.Append(child.ToString(CultureInfo.InvariantCulture)).Append(',');
            }
            bool hasRoles = Roles != null && Roles.Length != 0;
            if (hasRoles)
            {
                canonical.Append("\nroles");
                foreach (var role in Roles.OrderBy(role => role.Id))
                    canonical.Append('\n').Append(role.Id.ToString(CultureInfo.InvariantCulture)).Append(':')
                        .Append(role.Role).Append(':').Append(role.Scope);
            }
            return (hasRoles ? "tag-review-v1:" : "tag-order-v1:") + Cli.Fingerprint(Encoding.UTF8.GetBytes(canonical.ToString()));
        }
    }

    internal sealed class AutoTagRoleChange
    {
        public int Id { get; set; }
        public string Role { get; set; }
        public string Scope { get; set; }
    }

    internal sealed class AutoTagSiblingOrder
    {
        public int Parent { get; set; }
        public int[] Children { get; set; }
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
            internal RectangleF Bounds;
            internal Element[] Children = new Element[0];
            internal string[] AllowedRoles = new string[0];
            internal int Id, OrderId, Mcid = -1;

            internal IEnumerable<Element> Walk()
            {
                yield return this;
                foreach (var descendant in Children.SelectMany(child => child.Walk())) yield return descendant;
            }

            internal AutoTagBlock Preview(ReviewEdits edits)
            {
                var edit = edits == null ? null : edits.RoleChange(this);
                var children = OrderedChildren(this, edits).Select(child => child.Preview(edits)).ToArray();
                return new AutoTagBlock { Role = edit == null ? Role : edit.Role, OrderId = OrderId,
                    Text = Paint == null ? null : Paint.Text, HeaderScope = edit == null ? null : edit.Scope, AllowedRoles = AllowedRoles,
                    Children = children, Bounds = Bounds.IsEmpty ? null :
                        new AutoTagBounds { X = Bounds.X, Y = Bounds.Y, Width = Bounds.Width, Height = Bounds.Height } };
            }
        }

        private sealed class ReviewEdits
        {
            internal readonly Dictionary<int, Element[]> Order = new Dictionary<int, Element[]>();
            internal readonly Dictionary<int, AutoTagRoleChange> Roles = new Dictionary<int, AutoTagRoleChange>();

            internal AutoTagRoleChange RoleChange(Element element)
            {
                AutoTagRoleChange change;
                return Roles.TryGetValue(element.OrderId, out change) ? change : null;
            }

            internal string Role(Element element)
            {
                var change = RoleChange(element);
                return change == null ? element.Role : change.Role;
            }
        }

        private static readonly string[] ParagraphRoles = { "P", "H1", "H2", "H3", "H4", "H5", "H6" };
        private static readonly string[] TableCellRoles = { "TD", "TH" };

        private sealed class PagePlan
        {
            internal Element Section;
            internal readonly List<TagStream> Streams = new List<TagStream>();
            internal readonly List<TagPaint> Items = new List<TagPaint>();
            internal readonly Dictionary<TagPaint, TagStream> Owners = new Dictionary<TagPaint, TagStream>();
        }

        private sealed class TagStream
        {
            internal MarkedContentAudit.Scope Scope;
            internal int Object, Key;
            internal readonly List<Element> Leaves = new List<Element>();
            internal readonly List<StreamPlacement> Placements = new List<StreamPlacement>();
        }

        private sealed class StreamPlacement
        {
            internal PdfValue Name;
            internal TagStream Child;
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
                int totalMarks = 0, totalBytes = 0, orderId = 0;
                var preferences = pdf.Dereference(pdf.Catalog.Get("ViewerPreferences"));
                bool rtl = preferences != null && Named(preferences.Get("Direction"), "R2L");
                for (int page = 0; page < pages.Length; page++)
                {
                    bool complete;
                    var coverage = MarkedContentAudit.ReadTagCoverage(pdf, page, out complete);
                    var pageNotes = new List<string>();
                    var preview = new AutoTagPage { Page = page + 1, Blocks = new AutoTagBlock[0] };
                    previews.Add(preview);
                    var plan = new PagePlan();
                    if (!complete || !PlanStream(page, coverage, plan, null, null, ref totalBytes))
                    {
                        usable = false;
                        pageNotes.Add("Page has paint or marked content whose ownership or reading order could not be established safely.");
                    }
                    else if (plan.Items.Count == 0) pageNotes.Add("No unmarked page content needs tags.");
                    else
                    {
                        totalMarks += plan.Items.Count;
                        if (totalMarks > 5000)
                            throw new InvalidDataException("The document exceeds the auto-tag proposal budget.");
                        var children = Layout(plan.Items.ToArray(), rtl, pageNotes);
                        plan.Section = Group("Sect", children);
                        foreach (var element in plan.Section.Walk())
                        {
                            element.OrderId = ++orderId;
                            if (element.Role == "P" || PdfEdits.IsHeading(element.Role))
                                element.AllowedRoles = ParagraphRoles;
                            else if (element.Role == "TD" && string.CompareOrdinal(pdf.Version, "1.5") >= 0)
                                element.AllowedRoles = TableCellRoles;
                        }
                        pages[page] = plan;
                        if (plan.Streams.Count > 1)
                            pageNotes.Add("Review the reading order for text inside Form placements.");
                        preview.OrderParent = plan.Section.OrderId;
                        preview.Blocks = children.Select(element => element.Preview(null)).ToArray();
                    }
                    preview.Notes = pageNotes.ToArray();
                }
                if (totalMarks == 0) notes.Add("No eligible text or images were identified to tag.");
                Report.CanApply = usable && totalMarks != 0;
                if (Report.CanApply)
                {
                    Report.Approval = "tag-v1:" + Cli.Fingerprint(pdf.Source);
                    Report.OrderBasis = OrderBasis(Report.Approval);
                }
                Report.ArtifactSuggestions = FindRepeatingMargins();
                notes.Add("Review the proposed reading order and roles. Layout rules infer structure from geometry and text patterns, and cannot confirm the author's intent.");
            }
            catch (InvalidDataException error) { notes.Add(error.Message); }
            Report.Pages = previews.ToArray();
            Report.Notes = notes.ToArray();
        }

        private string OrderBasis(string approval)
        {
            var shape = new StringBuilder(approval);
            foreach (var plan in pages.Where(item => item != null))
            {
                foreach (var element in plan.Section.Walk())
                {
                    shape.Append('\n').Append(N(element.OrderId)).Append(':').Append(element.Role).Append(':').Append(N(element.Children.Length));
                    if (element.Paint == null) continue;
                    var stream = plan.Owners[element.Paint];
                    shape.Append(':').Append(N(plan.Streams.IndexOf(stream))).Append(':').Append(N(element.Paint.Start)).Append(':').Append(N(element.Paint.End));
                }
            }
            return Cli.Fingerprint(Encoding.UTF8.GetBytes(shape.ToString()));
        }

        private ReviewEdits ValidateReview(AutoTagReviewPlan plan)
        {
            var edits = new ReviewEdits();
            if (plan == null) return edits;
            if (!Report.CanApply || !string.Equals(Report.OrderBasis, plan.Basis, StringComparison.Ordinal))
                throw new InvalidDataException("The review plan must match the current applicable preview.");
            var groups = plan.Groups ?? new AutoTagSiblingOrder[0];
            var roles = plan.Roles ?? new AutoTagRoleChange[0];
            if (groups.Length + roles.Length == 0 || groups.Length + roles.Length > 10000)
                throw new InvalidDataException("Include one or more sibling or role changes within the review limit.");
            var elements = pages.Where(page => page != null).SelectMany(page => page.Section.Walk()).ToDictionary(element => element.OrderId);
            foreach (var group in groups)
            {
                Element parent;
                if (group == null || !elements.TryGetValue(group.Parent, out parent) || edits.Order.ContainsKey(group.Parent) ||
                    parent.Children.Length < 2 || group.Children == null || group.Children.Length != parent.Children.Length)
                    throw InvalidOrder();
                var children = parent.Children.ToDictionary(child => child.OrderId);
                var reordered = new List<Element>(group.Children.Length);
                foreach (int id in group.Children)
                {
                    Element child;
                    if (!children.TryGetValue(id, out child)) throw InvalidOrder();
                    reordered.Add(child);
                    children.Remove(id);
                }
                edits.Order.Add(group.Parent, reordered.ToArray());
            }
            foreach (var role in roles)
            {
                Element element;
                if (role == null || !elements.TryGetValue(role.Id, out element) || edits.Roles.ContainsKey(role.Id) ||
                    !element.AllowedRoles.Contains(role.Role) ||
                    (role.Role == "TH" ? role.Scope != "Row" && role.Scope != "Column" && role.Scope != "Both" : role.Scope != null))
                    throw new InvalidDataException("Choose an allowed role for each distinct block and give a table header Row, Column or Both scope.");
                edits.Roles.Add(role.Id, role);
            }
            return edits;
        }

        private static InvalidDataException InvalidOrder()
        {
            return new InvalidDataException("Each reading-order group must list every current sibling exactly once.");
        }

        private static Element[] OrderedChildren(Element element, ReviewEdits edits)
        {
            Element[] children;
            return edits != null && edits.Order.TryGetValue(element.OrderId, out children) ? children : element.Children;
        }

        internal AutoTagReport Review(AutoTagReviewPlan plan)
        {
            if (plan == null) return Report;
            var edits = ValidateReview(plan);
            return new AutoTagReport { CanApply = Report.CanApply, OrderBasis = Report.OrderBasis, Approval = plan.Approval(),
                Notes = Report.Notes, ArtifactSuggestions = Report.ArtifactSuggestions,
                Pages = Report.Pages.Select(page => new AutoTagPage { Page = page.Page, OrderParent = page.OrderParent, Notes = page.Notes,
                    Blocks = pages[page.Page - 1] == null ? page.Blocks :
                        OrderedChildren(pages[page.Page - 1].Section, edits).Select(child => child.Preview(edits)).ToArray() }).ToArray() };
        }

        private bool PlanStream(int page, MarkedContentAudit.Scope scope, PagePlan plan, PdfTransform? initial,
            RectangleF? clip, ref int totalBytes)
        {
            if (!scope.Complete || scope.Identifiers.Count != 0 || plan.Streams.Count >= 80) return false;
            var editor = new PageTextEditor(pdf, page, scope, initial, clip);
            var items = editor.TagItems.OrderBy(item => item.Start).ToArray();
            totalBytes += scope.Content == null ? 0 : scope.Content.Length;
            if (totalBytes > 8 * 1024 * 1024) throw new InvalidDataException("The document exceeds the auto-tag proposal budget.");
            if (editor.HasForeignMarks || !scope.PaintOffsets.SetEquals(items.SelectMany(item => item.Offsets)) ||
                (items.Length != 0 && !ValidRanges(scope.Content, items)) ||
                !new HashSet<int>(scope.FormSites.Keys).SetEquals(editor.FormPlacements.Keys)) return false;

            var stream = new TagStream { Scope = scope };
            plan.Streams.Add(stream);
            plan.Items.AddRange(items);
            foreach (var item in items) plan.Owners.Add(item, stream);
            foreach (var site in scope.FormSites.OrderBy(item => item.Key))
            {
                var location = editor.FormPlacements[site.Key];
                var child = site.Value;
                var hit = location.Canvas.Then(child.FigureBox);
                if (!child.HasFormGeometry || !(hit.A > 0 && hit.D > 0 && Math.Abs(hit.B) < .00001 && Math.Abs(hit.C) < .00001))
                    return false;
                var childClip = new RectangleF((float)hit.X, (float)hit.Y, (float)hit.A, (float)hit.D);
                if (clip.HasValue) childClip = RectangleF.Intersect(clip.Value, childClip);
                if (childClip.Width <= 0 || childClip.Height <= 0) return false;
                int firstChild = plan.Streams.Count;
                int before = plan.Items.Count;
                if (!PlanStream(page, child, plan, location.Canvas.Then(child.FormMatrix), childClip, ref totalBytes) ||
                    !plan.Items.Skip(before).Any(item => !item.Image)) return false;
                stream.Placements.Add(new StreamPlacement { Name = location.Name, Child = plan.Streams[firstChild] });
            }
            return true;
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

        private static Element Group(string role, params Element[] children)
        {
            var bounds = RectangleF.Empty;
            foreach (var child in children)
            {
                if (child.Bounds.IsEmpty) continue;
                bounds = bounds.IsEmpty ? child.Bounds : RectangleF.Union(bounds, child.Bounds);
            }
            return new Element { Role = role, Children = children, Bounds = bounds };
        }

        private static Element Leaf(string role, TagPaint item)
        {
            return new Element { Role = role, Paint = item, Bounds = item.Bounds };
        }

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
            if (items.Any(item => item.FormFigure)) notes.Add("Each proposed image-only Form is tagged as a single figure at its page placement.");
            return blocks.ToArray();
        }

        internal static TagPaint[] EstimateVisualOrder(TagPaint[] items, bool rtl, out string layout)
        {
            var notes = new List<string>();
            var blocks = Layout(items, rtl, notes);
            layout = notes.Contains(ColumnNote) ? "two-columns" : notes.Contains(TableNote) ? "aligned-rows" : "rows";
            return blocks.SelectMany(block => block.Walk()).Where(item => item.Paint != null).Select(item => item.Paint).ToArray();
        }

        private const string TableNote = "Review aligned rows inferred as tables, including column order and which cells are headers.";
        private const string ColumnNote = "The proposal reads two text columns in sequence. Confirm the column order.";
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
                notes.Add(ColumnNote);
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

        internal async Task<byte[]> Build(string approval, AutoTagReviewPlan review = null)
        {
            if (!Report.CanApply) throw new InvalidDataException("This document has no applicable auto-tag proposal. Inspect its preview for details.");
            var edits = ValidateReview(review);
            var expectedApproval = review == null ? Report.Approval : review.Approval();
            if (!string.Equals(approval, expectedApproval, StringComparison.Ordinal))
                throw new InvalidDataException("Approve the auto-tag preview for this exact source, reading order and tag roles before saving a copy.");
            var changes = new Dictionary<int, string>();
            int next = pdf.NextObjectNumber(), root = next++, document = next++;
            var entries = new SortedDictionary<int, string>();
            int nextKey = pages.Length;
            for (int page = 0; page < pages.Length; page++)
            {
                if (pages[page] == null) continue;
                var plan = pages[page];
                foreach (var stream in plan.Streams)
                {
                    stream.Object = next++;
                    stream.Leaves.Clear();
                    stream.Key = stream == plan.Streams[0] ? page : nextKey++;
                }
                WriteElement(plan.Section, document, pdf.Pages[page], changes, plan, edits, ref next);
                foreach (var stream in plan.Streams)
                {
                    bool onPage = stream == plan.Streams[0];
                    if (stream.Leaves.Count > 0) entries.Add(stream.Key, Refs(stream.Leaves.Select(element => element.Id)));
                    WriteStream(stream, onPage, changes, edits);
                }
            }
            changes.Add(root, "<< /Type /StructTreeRoot /K " + Ref(document) + " /ParentTree << /Nums [" +
                string.Join(" ", entries.Select(pair => N(pair.Key) + " " + pair.Value)) + "] >> /ParentTreeNextKey " + N(nextKey) + " >>");
            changes.Add(document, "<< /Type /StructElem /S /Document /P " + Ref(root) + " /K " +
                Refs(pages.Where(page => page != null).Select(page => page.Section.Id)) + " >>");
            var oldMarkInfo = pdf.Dereference(pdf.Catalog.Get("MarkInfo"));
            string markInfo = oldMarkInfo == null ? "<< /Marked true >>" : pdf.Replace(oldMarkInfo, "Marked", "true");
            changes.Add(pdf.Trailer.Get("Root").Number,
                pdf.Replace(Parse(pdf.Replace(pdf.Catalog, "MarkInfo", markInfo)), "StructTreeRoot", Ref(root)));
            var candidate = pdf.Incremental(changes);
            await Verify(candidate, document, edits);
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
            PagePlan plan, ReviewEdits edits, ref int next)
        {
            element.Id = next++;
            string kids;
            string pageRef = N(page.Number) + " " + N(page.Generation) + " R";
            if (element.Paint == null)
            {
                var children = OrderedChildren(element, edits);
                foreach (var child in children) WriteElement(child, element.Id, page, changes, plan, edits, ref next);
                kids = Refs(children.Select(child => child.Id));
            }
            else
            {
                var owner = plan.Owners[element.Paint];
                element.Mcid = owner.Leaves.Count;
                owner.Leaves.Add(element);
                kids = owner == plan.Streams[0] ? N(element.Mcid) :
                    "<< /Type /MCR /Pg " + pageRef + " /Stm " + Ref(owner.Object) + " /MCID " + N(element.Mcid) + " >>";
            }
            var change = edits.RoleChange(element);
            string attributes = change != null && change.Scope != null ? " /A << /O /Table /Scope /" + change.Scope + " >>" : "";
            changes.Add(element.Id, "<< /Type /StructElem /S /" + edits.Role(element) + " /P " + Ref(parent) + " /Pg " +
                pageRef + " /K " + kids + attributes + " >>");
        }

        private void WriteStream(TagStream stream, bool onPage, Dictionary<int, string> changes, ReviewEdits review)
        {
            string original = PdfSyntax.Bytes.GetString(stream.Scope.Content);
            var edits = new List<Tuple<int, int, string>>();
            foreach (var leaf in stream.Leaves)
            {
                var item = leaf.Paint;
                edits.Add(Tuple.Create(item.Start, item.End, "\n/" + review.Role(leaf) + " << /MCID " + N(leaf.Mcid) + " >> BDC\n" +
                    original.Substring(item.Start, item.End - item.Start) + "\nEMC\n"));
            }
            var dictionary = pdf.Resolve(stream.Scope.Reference);
            if (stream.Placements.Count != 0)
            {
                var resources = stream.Scope.Resources;
                var xobjects = pdf.Dereference(resources.Get("XObject"));
                var usedNames = new HashSet<string>(xobjects.Entries.Keys, StringComparer.Ordinal);
                var additions = new StringBuilder();
                foreach (var placement in stream.Placements)
                {
                    string name = "PVForm" + N(placement.Child.Object);
                    while (!usedNames.Add(name)) name += "_";
                    additions.Append(" /").Append(name).Append(' ').Append(Ref(placement.Child.Object));
                    edits.Add(Tuple.Create(placement.Name.Start, placement.Name.End, "/" + name));
                }
                string resourceText = pdf.Replace(resources, "XObject", pdf.Raw(xobjects).Insert(xobjects.End - xobjects.Start - 2, additions.ToString() + " "));
                dictionary = Parse(pdf.Replace(dictionary, "Resources", resourceText));
            }
            var output = new StringBuilder(original.Length);
            int written = 0;
            foreach (var edit in edits.OrderBy(edit => edit.Item1))
            {
                if (edit.Item1 < written) throw VerificationError();
                output.Append(original, written, edit.Item1 - written).Append(edit.Item3);
                written = edit.Item2;
            }
            output.Append(original, written, original.Length - written);
            string streamDictionary;
            if (onPage)
            {
                streamDictionary = "<< /Length " + N(output.Length) + " >>";
                string page = pdf.Replace(dictionary, "Contents", Ref(stream.Object));
                if (stream.Leaves.Count != 0) page = pdf.Replace(Parse(page), "StructParents", N(stream.Key));
                changes.Add(stream.Scope.Reference.Number, page);
            }
            else
            {
                // The new stream contains decoded operators. Its original filter metadata belongs only to the source.
                var attributes = new StringBuilder("<< /Length ").Append(N(output.Length));
                foreach (var entry in dictionary.Entries.Where(entry => entry.Key != "Length" && entry.Key != "Filter" &&
                    entry.Key != "DecodeParms" && entry.Key != "DL"))
                {
                    attributes.Append(" /");
                    foreach (byte item in PdfSyntax.Bytes.GetBytes(entry.Key))
                        attributes.Append('#').Append(item.ToString("X2", CultureInfo.InvariantCulture));
                    attributes.Append(' ').Append(pdf.Raw(entry.Value));
                }
                if (stream.Leaves.Count != 0) attributes.Append(" /StructParents ").Append(N(stream.Key));
                streamDictionary = attributes.Append(" >>").ToString();
            }
            changes.Add(stream.Object, streamDictionary + "\nstream\n" + output + "\nendstream");
        }

        private async Task Verify(byte[] candidate, int document, ReviewEdits edits)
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
                VerifyElement(reopened, plan.Section, sections[section++], document, page, plan, edits);
                var rootStream = plan.Streams[0];
                var tree = reopened.InspectParentTree(page);
                if (tree.ParentKey != (rootStream.Leaves.Count == 0 ? (int?)null : page) ||
                    tree.Associations.Length != rootStream.Leaves.Count ||
                    tree.Associations.Any(slot => slot.Status != "matched")) throw VerificationError();
                bool complete;
                var coverage = MarkedContentAudit.ReadTagCoverage(reopened, page, out complete);
                if (!complete) throw VerificationError();
                VerifyCoverage(coverage, rootStream);
                var forms = plan.Streams.Count > 1 ? reopened.InspectFormOwners(page) : null;
                if (forms != null && !forms.Complete) throw VerificationError();
                foreach (var stream in plan.Streams.Where(item => item.Leaves.Count != 0))
                {
                    var reference = ClassicPdf.Reference(stream.Object, 0);
                    if (stream != rootStream)
                    {
                        var owner = forms.Forms.SingleOrDefault(item => item.Object == Ref(stream.Object));
                        if (owner == null || owner.KeyStatus != "owner-array" || owner.ParentKey != stream.Key ||
                            owner.InvocationSites != 1 || owner.Associations.Length != stream.Leaves.Count ||
                            owner.Associations.Any(slot => slot.ContentStatus != "sequence-present" || slot.OwnerStatus != "matched" ||
                                slot.Mcid == null || slot.Mcid < 0 || slot.Mcid >= stream.Leaves.Count ||
                                slot.MappedOwner != Ref(stream.Leaves[slot.Mcid.Value].Id))) throw VerificationError();
                    }
                    var text = stream == rootStream ? MarkedText.ReadForExport(reopened, page) : MarkedText.ReadFormForExport(reopened, page, reference);
                    foreach (var leaf in stream.Leaves.Where(element => !element.Paint.Image))
                    {
                        string read;
                        if (!text.TryGetValue(leaf.Mcid, out read) || Space.Replace(read.Trim(), " ") !=
                            Space.Replace(leaf.Paint.Text.Trim(), " "))
                            throw new InvalidDataException("Tagged text could not be recovered exactly from the verified copy.");
                    }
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

        private static void VerifyCoverage(MarkedContentAudit.Scope actual, TagStream expected)
        {
            if (!actual.Complete || actual.UncoveredPaint != 0 || actual.Duplicates.Count != 0 ||
                !new HashSet<int>(actual.Identifiers.Keys).SetEquals(expected.Leaves.Select(leaf => leaf.Mcid)) ||
                actual.FormSites.Count != expected.Placements.Count) throw VerificationError();
            var forms = actual.UncoveredForms.ToLookup(form => form.Name);
            foreach (var placement in expected.Placements)
            {
                var form = forms[Ref(placement.Child.Object)].SingleOrDefault();
                if (form == null || form.InvocationSites != 1 || actual.CoveredFormCalls.Contains(form)) throw VerificationError();
                VerifyCoverage(form, placement.Child);
            }
        }

        private static void VerifyElement(ClassicPdf pdf, Element expected, PdfTag actual, int parent, int page, PagePlan plan,
            ReviewEdits edits)
        {
            var backlink = actual.Dictionary.Get("P");
            var owner = expected.Paint == null ? plan.Streams[0] : plan.Owners[expected.Paint];
            bool form = owner != plan.Streams[0];
            var children = OrderedChildren(expected, edits);
            var change = edits.RoleChange(expected);
            if (actual.Reference.Number != expected.Id || actual.Role != edits.Role(expected) || actual.Page != page ||
                backlink == null || backlink.Kind != "reference" || backlink.Number != parent ||
                actual.Mcid != (form ? -1 : expected.Mcid) || actual.FormMcid != (form ? expected.Mcid : -1) ||
                (form && !ClassicPdf.Same(actual.FormStream, ClassicPdf.Reference(owner.Object, 0))) ||
                (change != null && DocumentAnalysis.HeaderScope(pdf, actual) != change.Scope) ||
                actual.Children.Count != children.Length) throw VerificationError();
            for (int i = 0; i < children.Length; i++)
                VerifyElement(pdf, children[i], actual.Children[i], expected.Id, page, plan, edits);
        }

        private static InvalidDataException VerificationError()
        { return new InvalidDataException("The reopened copy did not match the approved structure and content coverage."); }
    }
}
