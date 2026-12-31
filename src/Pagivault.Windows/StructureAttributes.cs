using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class StructureAttributeReport
    {
        public int SchemaVersion { get; set; }
        public string Tag { get; set; }
        public int? TagRevision { get; set; }
        public bool Complete { get; set; }
        public string[] Issues { get; set; }
        public StructureAttributeRow[] Attributes { get; set; }
    }

    internal sealed class StructureAttributeRow
    {
        public string Source { get; set; }
        public int Slot { get; set; }
        public string ClassName { get; set; }
        public int? Revision { get; set; }
        public string Object { get; set; }
        public string Owner { get; set; }
        public string Namespace { get; set; }
        public string Syntax { get; set; }
    }

    internal static class StructureAttributes
    {
        private const int RecordLimit = 48;
        private const int SyntaxLimit = 1024;

        internal static StructureAttributeReport Inspect(ClassicPdf pdf, PdfValue reference)
        {
            var tag = PdfEdits.Flatten(pdf.Tags).FirstOrDefault(item => ClassicPdf.Same(item.Reference, reference));
            if (tag == null) throw new InvalidDataException("Choose an active structure tag.");
            var issues = new List<string>();
            var rows = new List<StructureAttributeRow>();
            var revision = tag.Dictionary.Get("R");
            int? tagRevision = revision == null ? 0 : ReadRevision(Resolve(pdf, revision));
            if (!tagRevision.HasValue) issues.Add("The tag's revision is unreadable.");
            ReadAssignments(pdf, tag.Dictionary.Get("A"), "A", tagRevision, rows, issues);
            ReadAssignments(pdf, tag.Dictionary.Get("C"), "C", tagRevision, rows, issues);
            return new StructureAttributeReport {
                SchemaVersion = 1, Tag = DocumentAnalysis.ObjectLabel(tag.Reference), TagRevision = tagRevision,
                Complete = issues.Count == 0, Issues = issues.ToArray(), Attributes = rows.ToArray()
            };
        }

        private static void ReadAssignments(ClassicPdf pdf, PdfValue entry, string source, int? tagRevision,
            List<StructureAttributeRow> rows, List<string> issues)
        {
            if (entry == null) return;
            var assignment = Resolve(pdf, entry);
            if (assignment == null)
            {
                issues.Add("/" + source + " does not resolve.");
                return;
            }
            var values = assignment.Items;
            var items = values == null ? new[] { entry } : values.Take(RecordLimit).ToArray();
            if (values != null && values.Count > RecordLimit)
                issues.Add("/" + source + " inspection is limited to the first 48 entries.");
            PdfValue classMap = null;
            if (source == "C")
            {
                var root = Resolve(pdf, pdf.StructureRootReference);
                classMap = root == null ? null : Resolve(pdf, root.Get("ClassMap"));
            }
            for (int i = 0; i < items.Length; i++)
            {
                int slot = i + 1;
                var value = Resolve(pdf, items[i]);
                string position = "/" + source + " entry " + slot;
                if (value == null || (source == "A" ? value.Entries == null : value.Kind != "name"))
                {
                    issues.Add(position + " is not a readable " + (source == "A" ? "attribute object." : "class name."));
                    continue;
                }
                int? revision = null;
                if (i + 1 < items.Length)
                {
                    var following = Resolve(pdf, items[i + 1]);
                    if (following != null && following.Kind == "number")
                    {
                        i++;
                        revision = ReadRevision(following);
                        if (!revision.HasValue || (tagRevision.HasValue && revision.Value > tagRevision.Value))
                            issues.Add(position + " has an invalid attribute revision.");
                    }
                }
                if (source == "A") AddAttribute(pdf, items[slot - 1], source, slot, null, revision, rows, issues);
                else
                {
                    var definition = classMap == null ? null : classMap.Get(value.Text);
                    var attribute = Resolve(pdf, definition);
                    if (attribute == null || (attribute.Entries == null && attribute.Items == null))
                    {
                        issues.Add(position + " has no readable ClassMap definition for " + Evidence(value, issues) + ".");
                        continue;
                    }
                    var attributes = attribute.Items == null ? new[] { definition } : attribute.Items.Take(RecordLimit).ToArray();
                    if (attribute.Items != null && attribute.Items.Count > RecordLimit)
                        issues.Add(position + " has more than 48 class attributes.");
                    foreach (var member in attributes)
                        if (!AddAttribute(pdf, member, source, slot, Evidence(value, issues), revision, rows, issues)) return;
                }
                if (rows.Count >= RecordLimit && i + 1 < items.Length)
                {
                    issues.Add("The report is limited to 48 attribute records.");
                    return;
                }
            }
        }

        private static bool AddAttribute(ClassicPdf pdf, PdfValue entry, string source, int slot, string className,
            int? revision, List<StructureAttributeRow> rows, List<string> issues)
        {
            if (rows.Count >= RecordLimit)
            {
                issues.Add("The report is limited to 48 attribute records.");
                return false;
            }
            var dictionary = Resolve(pdf, entry);
            if (dictionary == null || dictionary.Entries == null)
            {
                issues.Add("/" + source + " entry " + slot + " contains an unreadable attribute object.");
                return true;
            }
            var owner = Resolve(pdf, dictionary.Get("O"));
            var ns = dictionary.Get("NS");
            if (owner == null || owner.Kind != "name")
                issues.Add("/" + source + " entry " + slot + " has no attribute owner name.");
            if (ClassicPdf.Named(owner, "NSO") && (ns == null || !HasDictionary(pdf, ns)))
                issues.Add("/" + source + " entry " + slot + " has no readable owner namespace.");
            rows.Add(new StructureAttributeRow {
                Source = source, Slot = slot, ClassName = className, Revision = revision,
                Object = entry.Kind == "reference" ? DocumentAnalysis.ObjectLabel(entry) : null,
                Owner = owner != null && owner.Kind == "name" ? Evidence(owner, issues) : null,
                Namespace = ns == null ? null : Evidence(ns, issues),
                Syntax = Evidence(dictionary, issues)
            });
            return true;
        }

        private static string Evidence(PdfValue value, List<string> issues)
        {
            bool truncated = value.End - value.Start > SyntaxLimit;
            if (truncated && !issues.Contains("Long PDF syntax was shortened."))
                issues.Add("Long PDF syntax was shortened.");
            return ClassicPdf.RawPrefix(value, SyntaxLimit) + (truncated ? "\u2026" : "");
        }

        private static int? ReadRevision(PdfValue value)
        {
            int result;
            return value != null && value.Kind == "number" &&
                int.TryParse(value.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result) && result >= 0
                ? (int?)result : null;
        }

        private static bool HasDictionary(ClassicPdf pdf, PdfValue value)
        {
            var resolved = Resolve(pdf, value);
            return resolved != null && resolved.Entries != null;
        }

        private static PdfValue Resolve(ClassicPdf pdf, PdfValue value)
        {
            try { return pdf.Dereference(value); }
            catch (InvalidDataException) { return null; }
        }
    }
}
