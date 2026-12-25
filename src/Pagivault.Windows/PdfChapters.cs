using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class PdfChapter
    {
        public string Object { get; set; }
        public string Title { get; set; }
        public int Depth { get; set; }
        public int? Page { get; set; }
    }

    internal sealed class PdfChapters
    {
        private readonly ClassicPdf pdf;
        private readonly LinkDestinationReader destinations;
        private readonly HashSet<int> seen = new HashSet<int>();
        internal readonly List<PdfChapter> Rows = new List<PdfChapter>();
        internal readonly PdfValue Root, Last;
        internal readonly int Visible;

        internal PdfChapters(ClassicPdf pdf)
        {
            this.pdf = pdf;
            destinations = new LinkDestinationReader(pdf);
            Root = Entry(pdf.Catalog, "Outlines");
            if (Root == null) return;
            if (Root.Kind != "reference") throw Invalid();
            var root = pdf.Resolve(Root);
            var type = root.Get("Type");
            if (root.Entries == null || (type != null && !type.IsName("Outlines"))) throw Invalid();
            seen.Add(Root.Number);
            Last = Entry(root, "Last");
            Visible = Walk(Root, root, 0);
        }

        private int Walk(PdfValue parent, PdfValue container, int depth)
        {
            var item = Entry(container, "First");
            var last = Entry(container, "Last");
            if (item == null && last == null) return 0;
            if (item == null || last == null || depth == 32) throw Invalid();
            int visible = 0;
            PdfValue previous = null;
            while (item != null)
            {
                if (item.Kind != "reference" || !seen.Add(item.Number) || Rows.Count >= 2000) throw Invalid();
                var node = pdf.Resolve(item);
                var title = pdf.Dereference(node.Get("Title"));
                if (node.Entries == null || !ClassicPdf.Same(Entry(node, "Parent"), parent) ||
                    !SameOptional(Entry(node, "Prev"), previous) || title == null || title.Kind != "string" || title.Text.Length > 1024)
                    throw Invalid();
                Rows.Add(new PdfChapter { Object = DocumentAnalysis.ObjectLabel(item), Title = title.Text, Depth = depth,
                    Page = destinations.ChapterPage(node) });
                int descendants = Walk(item, node, depth + 1);
                var count = Entry(node, "Count");
                visible += 1 + (count != null && count.Integer() > 0 ? descendants : 0);
                previous = item;
                item = Entry(node, "Next");
            }
            if (!ClassicPdf.Same(previous, last)) throw Invalid();
            return visible;
        }

        private static PdfValue Entry(PdfValue node, string key)
        { var value = node.Get(key); return value == null || value.Kind == "null" ? null : value; }

        private static bool SameOptional(PdfValue value, PdfValue expected)
        { return expected == null ? value == null : ClassicPdf.Same(value, expected); }

        private static InvalidDataException Invalid()
        { return new InvalidDataException("The PDF chapter outline is malformed or exceeds the inspection limit."); }
    }
}
