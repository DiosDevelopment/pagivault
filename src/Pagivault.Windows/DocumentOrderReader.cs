using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class DocumentOrderEntry
    {
        public int Position { get; set; }
        public int? Page { get; set; }
        public int Number { get; set; }
        public int Generation { get; set; }
        public string Role { get; set; }
        public string Kind { get; set; }
        public int? Mcid { get; set; }
        public string Scope { get; set; }
        public bool PageChange { get; set; }
        public bool Backward { get; set; }
    }

    internal sealed class DocumentReadingOrder
    {
        public int SchemaVersion { get; set; }
        public int PageCount { get; set; }
        public int BackwardTransitions { get; set; }
        public bool Truncated { get; set; }
        public DocumentOrderEntry[] Entries { get; set; }
    }

    internal sealed class DocumentOrderReader
    {
        private const int MaxEntries = 2400;
        private readonly ClassicPdf pdf;
        private readonly Dictionary<int, int> pageIndices;
        private readonly List<DocumentOrderEntry> entries = new List<DocumentOrderEntry>();
        private int? previousPage;
        private bool truncated;

        private DocumentOrderReader(ClassicPdf pdf)
        {
            this.pdf = pdf;
            pageIndices = pdf.Pages.Select((reference, index) => new { reference.Number, Index = index })
                .ToDictionary(item => item.Number, item => item.Index);
        }

        internal static DocumentReadingOrder Read(ClassicPdf pdf)
        {
            var reader = new DocumentOrderReader(pdf);
            foreach (var root in pdf.Tags)
            {
                if (reader.truncated) break;
                reader.Visit(root);
            }
            return new DocumentReadingOrder {
                SchemaVersion = 1, PageCount = pdf.Pages.Count, Truncated = reader.truncated,
                BackwardTransitions = reader.entries.Count(entry => entry.Backward), Entries = reader.entries.ToArray()
            };
        }

        private void Visit(PdfTag tag)
        {
            var kids = tag.Dictionary.Get("K");
            var contents = Resolve(kids);
            var items = contents != null && contents.Items != null ? contents.Items : null;
            if (kids == null || (items != null && items.Count == 0))
            {
                Add(tag, null, "Tag only", null, null);
                return;
            }
            var children = tag.Children.ToDictionary(child => child.Reference.Number);
            foreach (var item in items ?? new List<PdfValue> { kids })
            {
                if (entries.Count == MaxEntries)
                {
                    truncated = true;
                    break;
                }
                VisitChild(tag, item, children);
                if (truncated) break;
            }
        }

        private void VisitChild(PdfTag tag, PdfValue item, Dictionary<int, PdfTag> children)
        {
            // /K interleaves content items and structure children in authored order.
            PdfTag child;
            if (item.Kind == "reference" && children.TryGetValue(item.Number, out child) && ClassicPdf.Same(child.Reference, item))
            {
                Visit(child);
                return;
            }
            var content = Resolve(item);
            if (content == null)
            {
                Add(tag, null, "Unresolved reference", null, ReferenceLabel(item));
                return;
            }
            var type = content.Get("Type");
            if (content.Kind == "number")
            {
                int? mcid = MarkNumber(content);
                Add(tag, mcid.HasValue && tag.Page >= 0 ? (int?)tag.Page + 1 : null, "Page content", mcid, null);
            }
            else if (ClassicPdf.Named(type, "MCR"))
            {
                var stream = content.Get("Stm");
                int? mcid = MarkNumber(Resolve(content.Get("MCID")));
                Add(tag, mcid.HasValue ? DeclaredPage(tag, content) : null, stream == null ? "Page content" : "Stream content",
                    mcid, ReferenceLabel(stream));
            }
            else if (ClassicPdf.Named(type, "OBJR"))
            {
                var referenced = content.Get("Obj");
                Add(tag, ReferenceLabel(referenced) == null ? null : DeclaredPage(tag, content),
                    "Object reference", null, ReferenceLabel(referenced));
            }
            else
                Add(tag, null, "Unresolved item", null, ReferenceLabel(item));
        }

        private int? DeclaredPage(PdfTag tag, PdfValue content)
        {
            var reference = content.Get("Pg");
            if (reference == null) return tag.Page < 0 ? (int?)null : tag.Page + 1;
            int index;
            return reference.Kind == "reference" && pageIndices.TryGetValue(reference.Number, out index) &&
                ClassicPdf.Same(reference, pdf.Pages[index]) ? (int?)index + 1 : null;
        }

        private void Add(PdfTag tag, int? page, string kind, int? mcid, string scope)
        {
            if (entries.Count == MaxEntries)
            {
                truncated = true;
                return;
            }
            bool changed = page.HasValue && previousPage.HasValue && previousPage.Value != page.Value;
            string role = tag.Role;
            if (role.Length > 96)
            {
                int length = char.IsHighSurrogate(role[95]) ? 95 : 96;
                role = role.Substring(0, length) + "\u2026";
            }
            entries.Add(new DocumentOrderEntry {
                Position = entries.Count + 1, Page = page, Number = tag.Reference.Number, Generation = tag.Reference.Generation,
                Role = role, Kind = kind, Mcid = mcid, Scope = scope, PageChange = changed,
                Backward = changed && page.Value < previousPage.Value
            });
            if (page.HasValue) previousPage = page;
        }

        private PdfValue Resolve(PdfValue value)
        {
            try { return pdf.Dereference(value); }
            catch (InvalidDataException) { return null; }
        }

        private static int? MarkNumber(PdfValue value)
        {
            int result;
            return value != null && value.Kind == "number" &&
                int.TryParse(value.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result) && result >= 0
                ? (int?)result : null;
        }

        private static string ReferenceLabel(PdfValue value)
        {
            return value != null && value.Kind == "reference" ? DocumentAnalysis.ObjectLabel(value) : null;
        }
    }
}
