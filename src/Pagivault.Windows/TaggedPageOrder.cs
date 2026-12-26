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
    }

    internal sealed class TaggedPageOrder
    {
        public int Page { get; set; }
        public bool Truncated { get; set; }
        public TaggedOrderRegion[] Regions { get; set; }

        internal static TaggedPageOrder Read(ClassicPdf pdf, int page)
        {
            if (page < 0 || page >= pdf.Pages.Count) throw new InvalidDataException("Choose an existing page.");
            var editor = new PageTextEditor(pdf, page, mapMarked: true);
            var bounds = editor.MarkedBounds();
            var reader = new TaggedTextReader(pdf, 48);
            var regions = new List<TaggedOrderRegion>();
            bool truncated = false;
            int vectorBudget = 32;
            foreach (var root in pdf.Tags)
                Read(root, null, pdf, page, editor, bounds, reader, regions, ref truncated, ref vectorBudget);
            return new TaggedPageOrder { Page = page + 1, Truncated = truncated, Regions = regions.ToArray() };
        }

        private static void Read(PdfTag tag, PdfTag parent, ClassicPdf pdf, int page, PageTextEditor editor,
            Dictionary<int, RectangleF> mapped, TaggedTextReader reader, List<TaggedOrderRegion> regions, ref bool truncated, ref int vectorBudget)
        {
            if (tag.Page == page && (tag.Children.Count == 0 || tag.Mcid >= 0 || tag.FormStream != null))
            {
                if (regions.Count == 600) { truncated = true; return; }
                RectangleF box;
                if (!mapped.TryGetValue(tag.Mcid, out box) && tag.Mcid >= 0 && vectorBudget > 0 && editor.HasSingleVectorMark(tag.Mcid))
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
                    MoveParent = parent != null && PdfEdits.CanReorderChildren(parent.Role) ? DocumentAnalysis.ObjectLabel(parent.Reference) : null,
                    Bounds = box.IsEmpty ? null : new AutoTagBounds { X = box.X, Y = box.Y, Width = box.Width, Height = box.Height } });
            }
            foreach (var child in tag.Children)
            {
                if (truncated) break;
                Read(child, tag, pdf, page, editor, mapped, reader, regions, ref truncated, ref vectorBudget);
            }
        }
    }
}
