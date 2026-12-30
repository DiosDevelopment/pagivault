using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class ReadingOrderRow
    {
        public TaggedOrderRegion Tag { get; set; }
        public int Logical { get; set; }
        public int? Content { get; set; }
        public int? Visual { get; set; }
        public int VisualInversions { get; set; }
    }

    internal sealed class ReadingOrderComparison
    {
        public int Page { get; set; }
        public bool Truncated { get; set; }
        public bool ContentOrderAvailable { get; set; }
        public bool ContentOrderDiffers { get; set; }
        public string VisualLayout { get; set; }
        public string Direction { get; set; }
        public ReadingOrderRow[] Rows { get; set; }

        internal static ReadingOrderComparison Read(ClassicPdf pdf, int page)
        {
            if (page < 0 || page >= pdf.Pages.Count) throw new InvalidDataException("Choose an existing page.");
            var geometry = MarkedContentAudit.ReadGeometry(pdf, page, captureOrder: true);
            var authored = TaggedPageOrder.Read(pdf, page, geometry);
            var rows = authored.Regions.Select((tag, index) => new ReadingOrderRow { Tag = tag, Logical = index + 1 }).ToArray();
            var preferences = pdf.Dereference(pdf.Catalog.Get("ViewerPreferences"));
            bool rtl = preferences != null && ClassicPdf.Named(preferences.Get("Direction"), "R2L");
            var conflicts = rows.Any(row => row.Tag.ContentMcid >= 0 && row.Tag.ContentScope == null)
                ? new HashSet<int>(pdf.InspectParentTree(page).Associations.Where(slot => slot.Status == "conflicting-claims").Select(slot => slot.Mcid))
                : new HashSet<int>();
            foreach (var row in rows.Where(row => row.Tag.ContentScope == null && conflicts.Contains(row.Tag.ContentMcid)))
            {
                row.Tag.ContentMcid = -1;
                row.Tag.Bounds = null;
            }
            string layout;
            EstimateVisual(rows, rtl, out layout);

            if (geometry != null)
            {
                var byScope = rows.Where(row => row.Tag.ContentMcid >= 0).GroupBy(row => row.Tag.ContentScope ?? geometry.Name)
                    .ToDictionary(group => group.Key, group => group.ToDictionary(row => row.Tag.ContentMcid), StringComparer.Ordinal);
                int position = 0;
                AssignContent(geometry, byScope, ref position);
            }
            MarkReviewCandidates(rows);
            var byContent = rows.Where(row => row.Content.HasValue).OrderBy(row => row.Content).Select(row => row.Logical).ToArray();
            return new ReadingOrderComparison { Page = authored.Page, Truncated = authored.Truncated, Rows = rows,
                Direction = rtl ? "R2L" : "L2R", VisualLayout = layout, ContentOrderAvailable = geometry != null,
                ContentOrderDiffers = !byContent.SequenceEqual(byContent.OrderBy(index => index)) };
        }

        private static void AssignContent(MarkedContentAudit.Scope scope,
            Dictionary<string, Dictionary<int, ReadingOrderRow>> byScope, ref int position)
        {
            Dictionary<int, ReadingOrderRow> matching;
            byScope.TryGetValue(scope.Name, out matching);
            var marks = matching == null || scope.FirstPaint == null ? new Dictionary<int, ReadingOrderRow>() :
                scope.FirstPaint.Where(mark => matching.ContainsKey(mark.Key) && !scope.Duplicates.Contains(mark.Key))
                    .ToDictionary(mark => mark.Value, mark => matching[mark.Key]);
            foreach (int offset in marks.Keys.Concat(scope.FormSites.Keys).Distinct().OrderBy(value => value))
            {
                ReadingOrderRow row;
                MarkedContentAudit.Scope child;
                if (marks.TryGetValue(offset, out row)) row.Content = ++position;
                if (scope.FormSites.TryGetValue(offset, out child) && child.InvocationSites == 1)
                    AssignContent(child, byScope, ref position);
            }
        }

        private static void EstimateVisual(ReadingOrderRow[] rows, bool rtl, out string layout)
        {
            var located = rows.Where(row => row.Tag.Bounds != null).ToDictionary(row =>
            {
                var box = row.Tag.Bounds;
                return new TagPaint { Bounds = new RectangleF(box.X, box.Y, box.Width, box.Height),
                    Text = row.Tag.Text ?? "", Size = box.Height, Image = string.IsNullOrWhiteSpace(row.Tag.Text) || row.Tag.Role == "Figure" };
            });
            var order = AutoTag.EstimateVisualOrder(located.Keys.ToArray(), rtl, out layout);
            for (int index = 0; index < order.Length; index++) located[order[index]].Visual = index + 1;
        }

        private static void MarkReviewCandidates(ReadingOrderRow[] rows)
        {
            var located = rows.Where(row => row.Visual.HasValue).ToArray();
            for (int i = 0; i < located.Length; i++)
                for (int j = i + 1; j < located.Length; j++)
                {
                    var before = located[i];
                    var after = located[j];
                    if (before.Visual > after.Visual && !Intersects(before.Tag.Bounds, after.Tag.Bounds))
                    {
                        before.VisualInversions++;
                        after.VisualInversions++;
                    }
                }
        }

        private static bool Intersects(AutoTagBounds left, AutoTagBounds right)
        {
            return left.X < right.X + right.Width && right.X < left.X + left.Width &&
                left.Y < right.Y + right.Height && right.Y < left.Y + left.Height;
        }
    }
}
