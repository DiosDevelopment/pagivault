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
                findings.Add(new Finding("PV-LANG", "Review", "Catalog /Lang is absent, empty or uses an unsupported value.", "ISO 32000-1 §14.9.2"));
            if (string.IsNullOrWhiteSpace(Title(pdf)))
                findings.Add(new Finding("PV-TITLE", "Review", "Document information has no nonblank /Title.", "ISO 32000-1 §14.3.3"));
            if (pdf.Tags.Count == 0)
                findings.Add(new Finding("PV-STRUCTURE", "Review", "No logical tags were resolved.", "ISO 32000-1 §14.7"));
            else
                findings.Add(new Finding("PV-READING-ORDER", "Manual", "Review the tag tree against the intended reading order.", "W3C PDF3"));
            int previous = 0;
            foreach (var tag in PdfEdits.Flatten(pdf.Tags))
            {
                if (tag.Role == "Figure")
                {
                    var alt = Text(tag.Dictionary.Get("Alt"));
                    var actual = Text(tag.Dictionary.Get("ActualText"));
                    if (string.IsNullOrWhiteSpace(alt) && string.IsNullOrWhiteSpace(actual))
                        findings.Add(new Finding("PV-FIGURE", "Review", "Figure has no nonblank /Alt or /ActualText.", "W3C PDF1", tag));
                    else
                        findings.Add(new Finding("PV-FIGURE", "Manual", "Check whether the recorded text describes the figure's purpose.", "W3C PDF1", tag));
                }
                if (tag.Role.Length == 2 && tag.Role[0] == 'H' && tag.Role[1] >= '1' && tag.Role[1] <= '6')
                {
                    int level = tag.Role[1] - '0';
                    if (level > previous + 1)
                        findings.Add(new Finding("PV-HEADING", "Review", "Heading level skips from " + previous + " to " + level + ".", "W3C PDF9", tag));
                    previous = level;
                }
                if (tag.Role == "Table" && !PdfEdits.Flatten(tag.Children).Any(child => child.Role == "TH"))
                    findings.Add(new Finding("PV-TABLE-HEADERS", "Review", "The table subtree has no resolved /TH tag.", "W3C PDF6", tag));
                if (tag.Role == "TH" && TableAttribute(pdf, tag, "Scope") == null && TableAttribute(pdf, tag, "Headers") == null)
                    findings.Add(new Finding("PV-HEADER-ASSOCIATION", "Manual", "Header has no directly resolved /Scope or /Headers. Review cell associations.", "ISO 32000-1 §14.8.5", tag));
            }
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

        internal static string RenderFindings(ClassicPdf pdf)
        {
            var text = new StringBuilder();
            text.AppendLine("Local accessibility findings").AppendLine();
            foreach (var row in Validate(pdf))
            {
                text.Append(row.Rule).Append("  ").AppendLine(row.Level);
                if (row.Object != null)
                    text.Append(row.Object).Append(row.Page.HasValue ? "  Page " + row.Page : "").AppendLine();
                text.AppendLine(row.Evidence).AppendLine(row.Reference).AppendLine();
            }
            text.AppendLine("Scope: targeted checks of parsed objects. Human review and independent validation are required for conformance.");
            return text.ToString();
        }
    }
}
