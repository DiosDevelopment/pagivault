using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Pagivault.Windows
{
    internal sealed class Finding
    {
        public Finding() { }
        public string Rule { get; set; }
        public string Level { get; set; }
        public string Evidence { get; set; }
        public string Reference { get; set; }
        public int? Page { get; set; }
        public string Object { get; set; }

        internal Finding(string rule, string level, string evidence, string reference, PdfTag tag = null)
        {
            Rule = rule;
            Level = level;
            Evidence = evidence;
            Reference = reference;
            if (tag != null)
            {
                Page = tag.Page < 0 ? (int?)null : tag.Page + 1;
                Object = DocumentAnalysis.ObjectLabel(tag.Reference);
            }
        }
    }

    internal static class DocumentAnalysis
    {
        internal const string RuleSetVersion = "2";
        internal const string LinkTextRule = "PV-LINK-TEXT", LinkDestinationRule = "PV-LINK-DESTINATION";
        private const string LanguageRule = "PV-LANG", TitleRule = "PV-TITLE", StructureRule = "PV-STRUCTURE",
            OrderRule = "PV-READING-ORDER", FigureRule = "PV-FIGURE", HeadingRule = "PV-HEADING",
            TableHeadersRule = "PV-TABLE-HEADERS", HeaderAssociationRule = "PV-HEADER-ASSOCIATION";
        internal static readonly string[] RuleIdentifiers = { LanguageRule, TitleRule, StructureRule, OrderRule,
            FigureRule, HeadingRule, TableHeadersRule, HeaderAssociationRule, LinkTextRule, LinkDestinationRule };
        internal static bool MatchesTagType(string type, string role, string query)
        {
            return string.Equals(type, query, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(role, query, StringComparison.OrdinalIgnoreCase);
        }

        internal static string TagTypeQuery(string value)
        {
            string query = (value ?? "").Trim();
            if (query.StartsWith("/", StringComparison.Ordinal)) query = query.Substring(1);
            if (query.Length == 0 || query.Length > 1024)
                throw new System.IO.InvalidDataException("Enter a PDF structure tag type or role.");
            return query;
        }

        internal static object[] FindTagType(ClassicPdf pdf, string value)
        {
            string query = TagTypeQuery(value);
            return PdfEdits.Flatten(pdf.Tags).Where(tag => MatchesTagType(tag.Dictionary.Get("S").Text, tag.Role, query))
                .Select(tag => (object)new { identifier = ObjectLabel(tag.Reference), type = tag.Dictionary.Get("S").Text,
                    role = tag.Role, page = tag.Page < 0 ? (int?)null : tag.Page + 1 }).ToArray();
        }
        internal static OrphanTagReport FindOrphanTags(ClassicPdf pdf)
        {
            var known = PdfEdits.Flatten(pdf.Tags).ToDictionary(tag => tag.Reference.Number, tag => tag.Reference);
            var root = pdf.StructureRootReference;
            var result = new List<OrphanTag>();
            int unreadable = 0;
            foreach (var reference in pdf.ObjectReferences())
            {
                if (known.ContainsKey(reference.Number) || ClassicPdf.Same(reference, root)) continue;
                PdfValue value;
                try { value = pdf.Resolve(reference); }
                catch (System.IO.InvalidDataException) { unreadable++; continue; }
                var type = value.Get("Type");
                var role = value.Get("S");
                var parent = value.Get("P");
                bool explicitType = ClassicPdf.Named(type, "StructElem");
                PdfValue knownParent;
                bool hasStructureParent = parent != null && parent.Kind == "reference" &&
                    (ClassicPdf.Same(parent, root) ||
                        (known.TryGetValue(parent.Number, out knownParent) && ClassicPdf.Same(knownParent, parent)));
                if (!explicitType && !(type == null && role != null && role.Kind == "name" && hasStructureParent)) continue;
                result.Add(new OrphanTag { Object = ObjectLabel(reference),
                    Parent = parent != null && parent.Kind == "reference" ? ObjectLabel(parent) : null,
                    Role = role != null && role.Kind == "name" ? role.Text : null,
                    Evidence = explicitType ? "StructElem dictionary outside the resolved tag tree" :
                        "Dictionary with a standard structure shape and a resolved structure parent" });
                if (result.Count > 5000) throw new System.IO.InvalidDataException("Orphan tag inspection exceeded its reporting budget.");
            }
            return new OrphanTagReport { Tags = result.ToArray(), UnreadableObjects = unreadable };
        }

        internal static FindingDelta CompareFindings(ClassicPdf baseline, ClassicPdf current)
        {
            var before = Validate(baseline);
            var after = Validate(current);
            var introduced = Difference(after, before);
            return new FindingDelta {
                SchemaVersion = 1, Scope = Reports.Scope, Introduced = introduced, Resolved = Difference(before, after),
                UnchangedCount = after.Count - introduced.Length };
        }

        private static Tuple<string, string, string, int?, string, string> FindingKey(Finding finding)
        {
            return Tuple.Create(finding.Rule, finding.Level, finding.Object, finding.Page, finding.Reference, finding.Evidence);
        }

        private static Finding[] Difference(IEnumerable<Finding> left, IEnumerable<Finding> right)
        {
            var matches = right.GroupBy(FindingKey).ToDictionary(group => group.Key, group => group.Count());
            var differences = new List<Finding>();
            foreach (var finding in left)
            {
                var key = FindingKey(finding);
                int count;
                if (matches.TryGetValue(key, out count) && count > 0) matches[key] = count - 1;
                else differences.Add(finding);
            }
            return differences.ToArray();
        }

        internal static string ObjectLabel(PdfValue reference)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} {1} R", reference.Number, reference.Generation);
        }

        internal static string Text(PdfValue value)
        {
            return value != null && value.Kind == "string" ? value.Text : null;
        }

        internal static string Title(ClassicPdf pdf)
        {
            var info = pdf.Dereference(pdf.Trailer.Get("Info"));
            return info == null ? null : Text(pdf.Dereference(info.Get("Title")));
        }

        internal static List<Finding> Validate(ClassicPdf pdf)
        {
            var findings = new List<Finding>();
            if (string.IsNullOrWhiteSpace(Text(pdf.Catalog.Get("Lang"))))
                findings.Add(new Finding(LanguageRule, "Review", "Catalog /Lang is absent, empty or uses an unsupported value.", "ISO 32000-1 §14.9.2"));
            if (string.IsNullOrWhiteSpace(Title(pdf)))
                findings.Add(new Finding(TitleRule, "Review", "Document information has no nonblank /Title.", "ISO 32000-1 §14.3.3"));
            if (pdf.Tags.Count == 0)
                findings.Add(new Finding(StructureRule, "Review", "No logical tags were resolved.", "ISO 32000-1 §14.7"));
            else
                findings.Add(new Finding(OrderRule, "Manual", "Review the tag tree against the intended reading order.", "W3C PDF3"));
            int previous = 0;
            foreach (var tag in PdfEdits.Flatten(pdf.Tags))
            {
                if (tag.Role == "Figure")
                {
                    var alt = Text(tag.Dictionary.Get("Alt"));
                    var actual = Text(tag.Dictionary.Get("ActualText"));
                    if (string.IsNullOrWhiteSpace(alt) && string.IsNullOrWhiteSpace(actual))
                        findings.Add(new Finding(FigureRule, "Review", "Figure has no nonblank /Alt or /ActualText.", "W3C PDF1", tag));
                    else
                        findings.Add(new Finding(FigureRule, "Manual", "Check whether the recorded text describes the figure's purpose.", "W3C PDF1", tag));
                }
                if (PdfEdits.IsHeading(tag.Role))
                {
                    int level = tag.Role[1] - '0';
                    if (level > previous + 1)
                        findings.Add(new Finding(HeadingRule, "Review", "Heading level skips from " + previous + " to " + level + ".", "W3C PDF9", tag));
                    previous = level;
                }
                if (tag.Role == "Table" && !PdfEdits.Flatten(tag.Children).Any(child => child.Role == "TH"))
                    findings.Add(new Finding(TableHeadersRule, "Review", "The table subtree has no resolved /TH tag.", "W3C PDF6", tag));
                if (tag.Role == "TH" && TableAttribute(pdf, tag, "Scope") == null && TableAttribute(pdf, tag, "Headers") == null)
                    findings.Add(new Finding(HeaderAssociationRule, "Manual", "Header has no directly resolved /Scope or /Headers. Review cell associations.", "ISO 32000-1 §14.8.5", tag));
            }
            pdf.AddLinkFindings(findings);
            return findings;
        }

        internal static PdfValue TableAttribute(ClassicPdf pdf, PdfTag tag, string key)
        {
            var value = pdf.Dereference(tag.Dictionary.Get("A"));
            if (value == null) return null;
            foreach (var entry in value.Items == null ? new[] { value } : value.Items.ToArray())
            {
                var dictionary = pdf.Dereference(entry);
                if (dictionary != null && ClassicPdf.Named(dictionary.Get("O"), "Table"))
                {
                    var attribute = dictionary.Get(key);
                    if (attribute != null) return attribute;
                }
            }
            return null;
        }

        internal static string TableDetails(ClassicPdf pdf, PdfTag tag)
        {
            if (tag.Role == "Table")
            {
                var descendants = PdfEdits.Flatten(tag.Children).ToArray();
                return string.Format("Table: {0} rows, {1} headers, {2} data cells\r\n",
                    descendants.Count(item => item.Role == "TR"), descendants.Count(item => item.Role == "TH"),
                    descendants.Count(item => item.Role == "TD"));
            }
            if (tag.Role != "TH" && tag.Role != "TD") return "";
            return string.Join(Environment.NewLine, new[] { "Scope", "Headers", "RowSpan", "ColSpan" }.Select(key =>
            {
                var value = TableAttribute(pdf, tag, key);
                var rendered = value == null ? "Unspecified" : pdf.Raw(value);
                return key + "  " + (rendered.Length > 512 ? rendered.Substring(0, 512) + " …" : rendered);
            })) + Environment.NewLine;
        }

        internal static string HeaderScope(ClassicPdf pdf, PdfTag tag)
        {
            var scope = tag.Role == "TH" ? TableAttribute(pdf, tag, "Scope") : null;
            if (scope == null || scope.Kind != "name") return null;
            return scope.Text == "Row" || scope.Text == "Column" || scope.Text == "Both" ? scope.Text : null;
        }

        internal static int? ReadTableSpan(ClassicPdf pdf, PdfTag tag, string key)
        {
            if (tag.Role != "TH" && tag.Role != "TD") return null;
            var attribute = TableAttribute(pdf, tag, key);
            if (attribute == null) return 1;
            int span;
            return attribute.Kind == "number" && int.TryParse(attribute.Text, NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out span) && span > 0 ? (int?)span : null;
        }

        internal static string[] HeaderIdentifiers(ClassicPdf pdf, PdfTag tag)
        {
            if (tag.Role != "TH" && tag.Role != "TD") return null;
            var attribute = TableAttribute(pdf, tag, "Headers");
            if (attribute == null || attribute.Items == null || attribute.Items.Count > 64 ||
                attribute.Items.Any(item => item.Kind != "string" || item.ByteString == null || item.ByteString.Length > 1024))
                return null;
            return attribute.Items.Select(item => Convert.ToBase64String(item.ByteString)).ToArray();
        }

        internal static string RenderFindings(IEnumerable<Finding> findings)
        {
            var text = new StringBuilder();
            text.AppendLine("Local accessibility findings").AppendLine();
            foreach (var row in findings)
            {
                text.AppendLine(RenderFinding(row)).AppendLine();
            }
            text.AppendLine(Reports.Scope);
            return text.ToString();
        }

        internal static string RenderFinding(Finding finding)
        {
            var text = new StringBuilder();
            text.Append(finding.Rule).Append("  ").AppendLine(finding.Level);
            if (finding.Object != null) text.AppendLine(finding.Object + (finding.Page.HasValue ? "  Page " + finding.Page : ""));
            return text.AppendLine(finding.Evidence).Append(finding.Reference).ToString();
        }
    }

    internal sealed class OrphanTag
    {
        public OrphanTag() { }
        public string Object { get; set; }
        public string Parent { get; set; }
        public string Role { get; set; }
        public string Evidence { get; set; }
    }

    internal sealed class OrphanTagReport
    {
        public OrphanTagReport() { }
        public OrphanTag[] Tags { get; set; }
        public int UnreadableObjects { get; set; }
    }
}
