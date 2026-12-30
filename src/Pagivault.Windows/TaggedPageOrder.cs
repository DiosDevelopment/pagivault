using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class TaggedOrderRegion
    {
        public int Number { get; set; }
        public int Generation { get; set; }
        public string Role { get; set; }
        public string Text { get; set; }
        public string MoveParent { get; set; }
        public AutoTagBounds Bounds { get; set; }
        internal int ContentMcid;
        internal string ContentScope;
    }

    internal sealed class TaggedPageOrder
    {
        public int Page { get; set; }
        public bool Truncated { get; set; }
        public TaggedOrderRegion[] Regions { get; set; }

        internal static TaggedPageOrder Read(ClassicPdf pdf, int page)
        {
            if (page < 0 || page >= pdf.Pages.Count) throw new InvalidDataException("Choose an existing page.");
            var geometry = PdfEdits.Flatten(pdf.Tags).Any(tag => tag.Page == page && tag.FormStream != null)
                ? MarkedContentAudit.ReadGeometry(pdf, page) : null;
            return Read(pdf, page, geometry);
        }

        internal static TaggedPageOrder Read(ClassicPdf pdf, int page, MarkedContentAudit.Scope geometry)
        {
            var editor = new PageTextEditor(pdf, page, geometry, mapMarked: true);
            var bounds = editor.MarkedBounds();
            var forms = new Dictionary<string, Dictionary<int, RectangleF>>(StringComparer.Ordinal);
            if (geometry != null) MapForms(pdf, page, geometry, editor, null, forms);
            var reader = new TaggedTextReader(pdf, 48);
            var regions = new List<TaggedOrderRegion>();
            bool truncated = false;
            int vectorBudget = 32;
            foreach (var root in pdf.Tags)
                Read(root, null, pdf, page, editor, bounds, forms, reader, regions, ref truncated, ref vectorBudget);
            return new TaggedPageOrder { Page = page + 1, Truncated = truncated, Regions = regions.ToArray() };
        }

        private static void MapForms(ClassicPdf pdf, int page, MarkedContentAudit.Scope scope, PageTextEditor editor,
            RectangleF? clip, Dictionary<string, Dictionary<int, RectangleF>> forms)
        {
            foreach (var site in editor.FormPlacements)
            {
                var child = scope.FormSites[site.Key];
                // A reused ancestor also repeats all of its descendant placements.
                if (child.InvocationSites != 1 || !child.HasFormGeometry) continue;
                var box = site.Value.Canvas.Then(child.FigureBox);
                bool aligned = (box.B == 0 && box.C == 0) || (box.A == 0 && box.D == 0);
                if (!aligned || !box.Invertible) continue;
                var nextClip = RectangleF.FromLTRB((float)(box.X + Math.Min(0, box.A + box.C)),
                    (float)(box.Y + Math.Min(0, box.B + box.D)), (float)(box.X + Math.Max(0, box.A + box.C)),
                    (float)(box.Y + Math.Max(0, box.B + box.D)));
                if (clip.HasValue) nextClip = RectangleF.Intersect(clip.Value, nextClip);
                if (!(nextClip.Width > 0 && nextClip.Height > 0) || float.IsInfinity(nextClip.Width) ||
                    float.IsInfinity(nextClip.Height)) continue;
                var mapped = new PageTextEditor(pdf, page, child, site.Value.Canvas.Then(child.FormMatrix), nextClip, mapMarked: true);
                if (child.Identifiers.Count != 0) forms.Add(child.Name, mapped.MarkedBounds());
                MapForms(pdf, page, child, mapped, nextClip, forms);
            }
        }

        private static void Read(PdfTag tag, PdfTag parent, ClassicPdf pdf, int page, PageTextEditor editor,
            Dictionary<int, RectangleF> mapped, Dictionary<string, Dictionary<int, RectangleF>> forms,
            TaggedTextReader reader, List<TaggedOrderRegion> regions, ref bool truncated, ref int vectorBudget)
        {
            if (tag.Page == page && (tag.Children.Count == 0 || tag.Mcid >= 0 || tag.FormStream != null))
            {
                if (regions.Count == 600) { truncated = true; return; }
                RectangleF box = RectangleF.Empty;
                int mcid = tag.Mcid;
                string scope = null;
                if (tag.FormStream != null)
                {
                    try
                    {
                        if (reader.HasFormOwner(tag))
                        {
                            scope = DocumentAnalysis.ObjectLabel(tag.FormStream);
                            mcid = tag.FormMcid;
                            Dictionary<int, RectangleF> placements;
                            if (forms.TryGetValue(scope, out placements)) placements.TryGetValue(mcid, out box);
                        }
                    }
                    catch (InvalidDataException) { }
                }
                else if (!mapped.TryGetValue(tag.Mcid, out box) && tag.Mcid >= 0 && vectorBudget > 0 && editor.HasSingleVectorMark(tag.Mcid))
                {
                    vectorBudget--;
                    box = PageMapping.Find(pdf, tag, new Size(1, 1)) ?? RectangleF.Empty;
                }
                string text = null;
                try { text = reader.Read(tag); }
                catch (InvalidDataException) { }
                if (text != null && text.Length > 140) text = text.Substring(0, 140);
                regions.Add(new TaggedOrderRegion { Number = tag.Reference.Number, Generation = tag.Reference.Generation,
                    Role = tag.Role.Length <= 100 ? tag.Role : tag.Role.Substring(0, 100), Text = text,
                    ContentMcid = mcid, ContentScope = scope,
                    MoveParent = parent != null && PdfEdits.CanReorderChildren(parent.Role) ? DocumentAnalysis.ObjectLabel(parent.Reference) : null,
                    Bounds = box.IsEmpty ? null : new AutoTagBounds { X = box.X, Y = box.Y, Width = box.Width, Height = box.Height } });
            }
            foreach (var child in tag.Children)
            {
                if (truncated) break;
                Read(child, tag, pdf, page, editor, mapped, forms, reader, regions, ref truncated, ref vectorBudget);
            }
        }
    }
}
