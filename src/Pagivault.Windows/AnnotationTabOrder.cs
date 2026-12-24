using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class AnnotationTabEntry
    {
        internal PdfValue Reference;
        public string Object { get; set; }
        public int Number { get; set; }
        public int Generation { get; set; }
        public string Subtype { get; set; }
        public string Owner { get; set; }
        public int? Flags { get; set; }
        public bool SupportingPopup { get; set; }
    }

    internal sealed class AnnotationTabOrderReport
    {
        public int Page { get; set; }
        public string PageObject { get; set; }
        public string Version { get; set; }
        public string Mode { get; set; }
        public string OrderSource { get; set; }
        public string Direction { get; set; }
        public int? Rotation { get; set; }
        public bool OrderKnown { get; set; }
        public bool StructureComplete { get; set; }
        public bool MembershipComplete { get; set; }
        public string[] AllowedModes { get; set; }
        public string[] StructureOrder { get; set; }
        public string[] EffectiveOrder { get; set; }
        public AnnotationTabEntry[] AnnotationArray { get; set; }
        public string[] Notes { get; set; }
    }

    internal sealed partial class ClassicPdf
    {
        private sealed class TabRectangle
        {
            internal string Object;
            internal double Left, Right, Top, Bottom;
        }

        internal PdfValue ReadTabEntry(PdfValue dictionary, string key)
        {
            var value = Dereference(dictionary.Get(key));
            return value == null || value.Kind == "null" ? null : value;
        }

        private bool PreservesTabAnnotationMembership(PdfValue original, PdfValue updated)
        {
            if (original == null || updated == null) return original == updated;
            if (Raw(original) == Raw(updated)) return true;
            var prior = Dereference(original);
            if (updated.Items == null || prior.Items == null || updated.Items.Count != prior.Items.Count ||
                updated.Items.Any(item => item.Kind != "reference") || prior.Items.Any(item => item.Kind != "reference")) return false;
            var originalMembers = new HashSet<string>(prior.Items.Select(DocumentAnalysis.ObjectLabel), StringComparer.Ordinal);
            return originalMembers.Count == prior.Items.Count && originalMembers.SetEquals(updated.Items.Select(DocumentAnalysis.ObjectLabel));
        }

        private System.Version EffectiveTabVersion()
        {
            var header = new System.Version(Version);
            var declared = ReadTabEntry(Catalog, "Version");
            if (declared == null) return header;
            System.Version version;
            if (declared.Kind != "name" || !System.Version.TryParse(declared.Text, out version) || version.Build != -1 ||
                !((version.Major == 1 && version.Minor <= 7) || (version.Major == 2 && version.Minor == 0)))
                throw new InvalidDataException("The catalog declares an unsupported PDF version override.");
            return header >= version ? header : version;
        }

        internal AnnotationTabOrderReport InspectAnnotationTabOrder(int page, string requestedMode = null)
        {
            if (page < 0 || page >= Pages.Count) throw new InvalidDataException("Choose an existing page.");
            var reference = Pages[page];
            var pageDictionary = Resolve(reference);
            var notes = new List<string>();
            var report = new AnnotationTabOrderReport { Page = page + 1, PageObject = DocumentAnalysis.ObjectLabel(reference),
                AllowedModes = new string[0], StructureOrder = new string[0], EffectiveOrder = new string[0] };
            try
            {
                var version = EffectiveTabVersion();
                report.Version = version.ToString();
                if (version.Major == 2) report.AllowedModes = new[] { "S", "R", "C", "A", "W" };
                else if (version.Minor >= 5) report.AllowedModes = new[] { "S", "R", "C" };
            }
            catch (InvalidDataException error) { notes.Add(error.Message); }
            try
            {
                var declared = ReadTabEntry(pageDictionary, "Tabs");
                report.Mode = requestedMode ?? (declared == null ? null : declared.Kind == "name" ? declared.Text : "invalid");
            }
            catch (InvalidDataException) { report.Mode = requestedMode ?? "invalid"; }

            bool complete;
            var rows = TabAnnotationMembership(page, pageDictionary, notes, out complete);
            report.AnnotationArray = rows.ToArray();
            report.MembershipComplete = complete;
            var candidates = rows.Where(row => !row.SupportingPopup).ToArray();
            if (rows.Any(row => row.SupportingPopup)) notes.Add("A supporting popup is listed with its parent outside the independent tab sequence.");
            if (rows.Any(row => row.Flags.HasValue && (row.Flags.Value & 35) != 0))
                notes.Add("Annotation visibility flags can affect which entries a viewer visits.");
            if (candidates.Length != 0)
            {
                try { report.StructureOrder = ReadVerifiedTabStructure(page, candidates, notes); }
                catch (InvalidDataException) { notes.Add("The structure ownership evidence could not be inspected."); }
            }
            report.StructureComplete = report.MembershipComplete && report.StructureOrder.Length == candidates.Length;

            if (report.Mode == null) notes.Add("The page has no explicit tab order. Viewers choose the order.");
            else if (!report.AllowedModes.Contains(report.Mode)) notes.Add("The declared tab order is unsupported for this PDF version.");
            else if (report.MembershipComplete)
            {
                switch (report.Mode)
                {
                    case "S":
                        report.OrderSource = "structure";
                        report.EffectiveOrder = report.StructureOrder;
                        report.OrderKnown = report.StructureComplete;
                        if (!report.OrderKnown) notes.Add("The sequence is partial. Verify and correct unplaced annotations before applying structure order.");
                        break;
                    case "A": case "W":
                        report.OrderSource = "annotation-array";
                        report.EffectiveOrder = (report.Mode == "W" ? candidates.OrderBy(row => row.Subtype != "Widget") :
                            candidates.AsEnumerable()).Select(row => row.Object).ToArray();
                        report.OrderKnown = true;
                        break;
                    case "R": case "C":
                        report.OrderSource = "geometry-preview";
                        try
                        {
                            report.EffectiveOrder = ReadGeometryTabOrder(pageDictionary, candidates, report);
                            report.OrderKnown = true;
                            notes.Add("Geometry groups use rotated annotation rectangles. Check overlapping or misaligned groups in the intended viewer.");
                        }
                        catch (InvalidDataException error) { notes.Add(error.Message); }
                        break;
                }
            }
            if (candidates.Length == 0) notes.Add("The page has no independent annotations to order.");
            report.Notes = notes.Distinct(StringComparer.Ordinal).ToArray();
            return report;
        }

        private List<AnnotationTabEntry> TabAnnotationMembership(int page, PdfValue dictionary, List<string> notes, out bool complete)
        {
            var entries = new List<AnnotationTabEntry>();
            complete = true;
            try
            {
                var array = ReadTabEntry(dictionary, "Annots");
                if (array == null) return entries;
                if (array.Items == null) throw new InvalidDataException();
                var indexNotes = new HashSet<string>(StringComparer.Ordinal);
                int unusedAppearanceBudget = 0;
                var index = ReadAnnotationLinks(indexNotes, ref unusedAppearanceBudget, false);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                complete = indexNotes.Count == 0 && array.Items.Count <= 512;
                foreach (var item in array.Items.Take(512))
                {
                    if (item.Kind != "reference") { complete = false; continue; }
                    string id = DocumentAnalysis.ObjectLabel(item);
                    AnnotationLinks annotation;
                    if (!seen.Add(id) || !index.TryGetValue(id, out annotation) || annotation.Pages.Count != 1 || annotation.Pages[0] != page)
                    { complete = false; continue; }
                    var annotationPage = annotation.Dictionary.Get("P");
                    if (annotationPage != null && annotationPage.Kind != "null" && !Same(annotationPage, Pages[page]))
                    { complete = false; continue; }
                    string subtype = annotation.Dictionary.Get("Subtype").Text;
                    var parent = annotation.Dictionary.Get("Parent");
                    AnnotationLinks support;
                    bool popup = subtype == "Popup" && parent != null && parent.Kind == "reference" &&
                        index.TryGetValue(DocumentAnalysis.ObjectLabel(parent), out support) && support.Pages.Count == 1 && support.Pages[0] == page &&
                        Same(support.Dictionary.Get("Popup"), annotation.Reference);
                    entries.Add(new AnnotationTabEntry { Reference = annotation.Reference, Object = id, Subtype = subtype, SupportingPopup = popup,
                        Number = annotation.Reference.Number, Generation = annotation.Reference.Generation, Flags = ReadFormInteger(annotation.Dictionary.Get("F")) });
                }
                if (!complete) notes.Add("Annotation membership is incomplete. The array may contain invalid, repeated, shared, or uninspected entries.");
            }
            catch (InvalidDataException)
            {
                complete = false;
                notes.Add("Annotation membership could not be read from the page array.");
            }
            return entries;
        }

        private string[] ReadVerifiedTabStructure(int page, AnnotationTabEntry[] entries, List<string> notes)
        {
            if (structure == null || ReadTabEntry(structure, "ParentTree") == null) return new string[0];
            var claimNotes = new List<string>();
            var claims = ReadContentClaims(PdfEdits.Flatten(Tags), page, claimNotes).Where(claim => claim.Whole)
                .ToLookup(claim => DocumentAnalysis.ObjectLabel(claim.Target), StringComparer.Ordinal);
            var keys = ReadFormParentKeys(claimNotes);
            if (claimNotes.Count != 0 || keys == null)
            {
                notes.AddRange(claimNotes);
                return new string[0];
            }
            if (parentEntries == null) PrepareParentTree();
            var order = new List<string>();
            var owners = new Dictionary<string, PdfValue>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                var matches = claims[entry.Object].Take(2).ToArray();
                if (matches.Length != 1 || !matches[0].Supported || matches[0].Page != page + 1) continue;
                var dictionary = Resolve(matches[0].Target);
                var key = dictionary.Get("StructParent");
                PdfValue mapped;
                if (ResolveFormOwnerKey(ReadFormInteger(key), key, false, ReadTabEntry(dictionary, "StructParents") != null,
                    keys, out mapped, "annotation") != "object-owner" || !Same(mapped, matches[0].Owner)) continue;
                owners.Add(entry.Object, mapped);
                entry.Owner = DocumentAnalysis.ObjectLabel(mapped);
            }
            int budget = 30000;
            foreach (var tag in Tags) AppendTabStructure(tag, owners, order, ref budget);
            return order.ToArray();
        }

        private void AppendTabStructure(PdfTag tag, Dictionary<string, PdfValue> owners, List<string> order, ref int budget)
        {
            var children = tag.Children.ToDictionary(child => child.Reference.Number);
            foreach (var raw in Children(Dereference(tag.Dictionary.Get("K"))))
            {
                if (--budget < 0) throw new InvalidDataException("Annotation traversal exceeds its limit.");
                PdfTag child;
                if (raw.Kind == "reference" && children.TryGetValue(raw.Number, out child) && Same(child.Reference, raw))
                {
                    AppendTabStructure(child, owners, order, ref budget);
                    continue;
                }
                var item = Dereference(raw);
                if (!Named(item.Get("Type"), "OBJR")) continue;
                var reference = item.Get("Obj");
                if (reference == null || reference.Kind != "reference") continue;
                string id = DocumentAnalysis.ObjectLabel(reference);
                PdfValue owner;
                if (owners.TryGetValue(id, out owner) && Same(owner, tag.Reference)) order.Add(id);
            }
        }

        private string[] ReadGeometryTabOrder(PdfValue dictionary, AnnotationTabEntry[] entries, AnnotationTabOrderReport report)
        {
            int rotation = 0;
            for (var node = dictionary; node != null; node = ReadTabEntry(node, "Parent"))
            {
                var item = ReadTabEntry(node, "Rotate");
                if (item == null) continue;
                rotation = (item.Integer() % 360 + 360) % 360;
                if (rotation % 90 != 0) throw new InvalidDataException("The page has an invalid rotation for geometry order.");
                break;
            }
            var preferences = ReadTabEntry(Catalog, "ViewerPreferences");
            var direction = preferences == null ? null : ReadTabEntry(preferences, "Direction");
            bool rightToLeft = Named(direction, "R2L");
            if (direction != null && !rightToLeft && !Named(direction, "L2R"))
                throw new InvalidDataException("The viewer preferences specify an invalid reading direction.");
            report.Direction = rightToLeft ? "R2L" : "L2R";
            report.Rotation = rotation;
            var positions = entries.Select(entry => TabPosition(entry, rotation)).ToArray();
            bool rows = report.Mode == "R";
            Func<TabRectangle, double> start = item => rows ? item.Top : rightToLeft ? -item.Right : item.Left;
            Func<TabRectangle, double> end = item => rows ? item.Bottom : rightToLeft ? -item.Left : item.Right;
            Func<TabRectangle, double> across = item => !rows ? item.Top : rightToLeft ? -item.Right : item.Left;
            var ordered = new List<string>();
            var group = new List<TabRectangle>();
            double overlapEnd = double.NegativeInfinity;
            foreach (var item in positions.OrderBy(start).ThenBy(across))
            {
                if (start(item) >= overlapEnd)
                {
                    ordered.AddRange(group.OrderBy(across).Select(member => member.Object));
                    group.Clear();
                    overlapEnd = end(item);
                }
                else overlapEnd = Math.Min(overlapEnd, end(item));
                group.Add(item);
            }
            ordered.AddRange(group.OrderBy(across).Select(member => member.Object));
            return ordered.ToArray();
        }

        private TabRectangle TabPosition(AnnotationTabEntry entry, int rotation)
        {
            var dictionary = Resolve(entry.Reference);
            var rect = ReadTabEntry(dictionary, "Rect");
            if (rect == null || rect.Items == null || rect.Items.Count != 4)
                throw new InvalidDataException("Geometry order requires a valid rectangle for every annotation.");
            var xy = rect.Items.Select(value => Dereference(value).Real()).ToArray();
            if (xy[0] == xy[2] || xy[1] == xy[3]) throw new InvalidDataException("Geometry order requires nonempty annotation rectangles.");
            var left = Math.Min(xy[0], xy[2]); var right = Math.Max(xy[0], xy[2]);
            var bottom = Math.Min(xy[1], xy[3]); var top = Math.Max(xy[1], xy[3]);
            switch (rotation)
            {
                case 90: return new TabRectangle { Object = entry.Object, Left = bottom, Right = top, Top = left, Bottom = right };
                case 180: return new TabRectangle { Object = entry.Object, Left = -right, Right = -left, Top = bottom, Bottom = top };
                case 270: return new TabRectangle { Object = entry.Object, Left = -top, Right = -bottom, Top = -right, Bottom = -left };
                default: return new TabRectangle { Object = entry.Object, Left = left, Right = right, Top = -top, Bottom = -bottom };
            }
        }
    }
}
