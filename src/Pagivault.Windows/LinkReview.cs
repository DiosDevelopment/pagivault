using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Pagivault.Windows
{
    internal sealed partial class ClassicPdf
    {
        private const string LinkTextReference = "W3C WCAG 2.2 techniques G91, PDF11 and PDF13";
        private const string LinkDestinationReference = "ISO 32000-1:2008 §§12.3.2, 12.5.6.5 and 12.6.4";
        private const int LinkReportLimit = 4096;
        private static readonly HashSet<string> GenericLinkLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "here", "click", "click here", "tap here", "click this", "this", "this link", "link", "more", "more info",
            "more information", "learn more", "read more", "details", "read on", "see more", "continue", "open", "download", "go", "go here"
        };

        private sealed class LinkLabel
        {
            internal PdfTag Tag;
            internal string Text, Source;
            internal int? Page;
            internal string[] Destinations;
        }

        internal void AddLinkFindings(List<Finding> findings)
        {
            var tags = PdfEdits.Flatten(Tags).ToArray();
            var links = tags.Where(tag => tag.Role == "Link").ToArray();
            var notes = new HashSet<string>(StringComparer.Ordinal);
            int appearanceBudget = 16384;
            var annotations = ReadAnnotationLinks(notes, ref appearanceBudget, false).Values
                .Where(row => Named(row.Dictionary.Get("Subtype"), "Link")).OrderBy(row => row.Reference.Number).ToArray();
            if (annotations.Length == 0 && notes.Count == 0 && links.Length == 0) return;

            var resolver = new LinkDestinationReader(this);
            var destinations = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var annotation in annotations.Take(LinkReportLimit))
            {
                var page = annotation.Pages.Count == 1 ? (int?)annotation.Pages[0] + 1 : null;
                string id = DocumentAnalysis.ObjectLabel(annotation.Reference);
                var result = resolver.Inspect(annotation.Dictionary);
                if (result.Evidence != null)
                    findings.Add(new Finding(DocumentAnalysis.LinkDestinationRule, result.Level, result.Evidence, LinkDestinationReference) { Object = id, Page = page });
                destinations.Add(id, result.Identity);
            }
            if (notes.Count != 0 || annotations.Length > LinkReportLimit)
                findings.Add(new Finding(DocumentAnalysis.LinkDestinationRule, "Manual",
                    "Some link annotations could not be inspected within the available evidence and inspection limits. Review the remaining links.", LinkDestinationReference));
            if (links.Length == 0) return;

            var owners = MatchLinkDestinations(tags, annotations, destinations, notes.Count == 0);
            var byPage = Pages.Select((item, index) => new { Id = DocumentAnalysis.ObjectLabel(item), Index = index })
                .ToDictionary(item => item.Id, item => item.Index, StringComparer.Ordinal);
            var reader = new TaggedTextReader(this, 96);
            var labels = new List<LinkLabel>();
            int childBudget = 50000;
            foreach (var link in links.Take(LinkReportLimit))
            {
                string id = DocumentAnalysis.ObjectLabel(link.Reference);
                var matched = owners[id].ToArray();
                var label = new LinkLabel { Tag = link, Page = link.Page >= 0 ? (int?)link.Page + 1 : matched.Select(row => row.Item2).FirstOrDefault(),
                    Destinations = matched.Select(row => row.Item3).Where(value => value != null).Distinct(StringComparer.Ordinal).ToArray() };
                label.Text = ReadLinkLabel(link, reader, byPage, ref childBudget, out label.Source);
                if (label.Text == null)
                {
                    AddLinkTextFinding(findings, label, "The link label could not be recovered from the tagged content. Review the link text and its context.");
                    continue;
                }
                labels.Add(label);
                if (IsBareLinkAddress(label.Text))
                    AddLinkTextFinding(findings, label, label.Source + " consists of an address. Review whether it describes the purpose of the link.");
                else if (label.Text.Length == 0)
                    AddLinkTextFinding(findings, label, label.Source + " has no words after removing whitespace and punctuation. Review the intended label.");
                else if (GenericLinkLabels.Contains(label.Text))
                    AddLinkTextFinding(findings, label, label.Source + " “" + label.Text + "” may be ambiguous on its own. Review the surrounding text and destination.");
            }
            foreach (var group in labels.Where(label => label.Text.Length > 0 && label.Destinations.Length > 0)
                .GroupBy(label => label.Text, StringComparer.OrdinalIgnoreCase))
            {
                var matching = group.ToArray();
                if (matching.SelectMany(label => label.Destinations).Distinct(StringComparer.Ordinal).Take(2).Count() < 2) continue;
                string evidence = "The same link label leads to different recorded destinations. Review whether the links can be distinguished in context.";
                foreach (var label in matching) AddLinkTextFinding(findings, label, evidence);
            }
            if (links.Length > LinkReportLimit)
                findings.Add(new Finding(DocumentAnalysis.LinkTextRule, "Manual",
                    "The document exceeds the link label inspection limit. Review the remaining Link tags.", LinkTextReference));
        }

        private ILookup<string, Tuple<string, int?, string>> MatchLinkDestinations(PdfTag[] tags, AnnotationLinks[] annotations,
            Dictionary<string, string> destinations, bool complete)
        {
            var matched = new List<Tuple<string, int?, string>>();
            if (!complete || annotations.Length == 0 || structure == null) return matched.ToLookup(row => row.Item1, StringComparer.Ordinal);
            var notes = new List<string>();
            var claims = ReadContentClaims(tags, -1, notes).Where(claim => claim.Whole)
                .ToLookup(claim => DocumentAnalysis.ObjectLabel(claim.Target), StringComparer.Ordinal);
            var keys = ReadFormParentKeys(notes);
            if (notes.Count != 0 || keys == null) return matched.ToLookup(row => row.Item1, StringComparer.Ordinal);
            try { if (parentEntries == null) PrepareParentTree(); }
            catch (InvalidDataException) { return matched.ToLookup(row => row.Item1, StringComparer.Ordinal); }
            foreach (var annotation in annotations)
            {
                if (annotation.Pages.Count != 1) continue;
                int page = annotation.Pages[0];
                var dictionary = annotation.Dictionary;
                var explicitPage = dictionary.Get("P");
                if (explicitPage != null && !Same(explicitPage, Pages[page])) continue;
                string id = DocumentAnalysis.ObjectLabel(annotation.Reference);
                string destination;
                if (!destinations.TryGetValue(id, out destination)) continue;
                var matches = claims[id].Take(2).ToArray();
                if (matches.Length != 1 || !matches[0].Supported || matches[0].Page != page + 1) continue;
                var key = dictionary.Get("StructParent");
                PdfValue mapped;
                if (ResolveFormOwnerKey(ReadFormInteger(key), key, false, dictionary.Get("StructParents") != null, keys, out mapped) == "object-owner" &&
                    Same(mapped, matches[0].Owner))
                    matched.Add(Tuple.Create(DocumentAnalysis.ObjectLabel(mapped), (int?)page + 1, destination));
            }
            return matched.ToLookup(row => row.Item1, StringComparer.Ordinal);
        }

        private string ReadLinkLabel(PdfTag tag, TaggedTextReader reader, Dictionary<string, int> byPage, ref int budget, out string source)
        {
            source = "Alternate text";
            var alternate = ReadLinkDescription(tag.Dictionary.Get("Alt"));
            if (!string.IsNullOrWhiteSpace(alternate)) return NormalizeLinkLabel(alternate);
            source = "Replacement text";
            var actual = ReadLinkDescription(tag.Dictionary.Get("ActualText"));
            if (!string.IsNullOrWhiteSpace(actual)) return NormalizeLinkLabel(actual);
            source = "Tagged link text";
            var text = new StringBuilder();
            try { return AppendLinkLabel(tag, reader, byPage, text, ref budget) && text.Length != 0 ? NormalizeLinkLabel(text.ToString()) : null; }
            catch (InvalidDataException) { return null; }
        }

        private bool AppendLinkLabel(PdfTag tag, TaggedTextReader reader, Dictionary<string, int> byPage, StringBuilder text, ref int budget)
        {
            var replacement = ReadLinkDescription(tag.Dictionary.Get("ActualText"));
            if (string.IsNullOrWhiteSpace(replacement) && tag.Role == "Figure") replacement = ReadLinkDescription(tag.Dictionary.Get("Alt"));
            if (!string.IsNullOrWhiteSpace(replacement)) return AppendLinkLabelPiece(text, replacement);
            var children = tag.Children.ToDictionary(child => child.Reference.Number);
            foreach (var item in Children(Dereference(tag.Dictionary.Get("K"))))
            {
                if (item.Kind == "null") continue;
                if (budget-- <= 0) return false;
                PdfTag child;
                if (item.Kind == "reference" && children.TryGetValue(item.Number, out child) && Same(item, child.Reference))
                {
                    if (child.Role == "Link" || !AppendLinkLabel(child, reader, byPage, text, ref budget)) return false;
                    continue;
                }
                var content = Dereference(item);
                if (Named(content.Get("Type"), "OBJR")) continue;
                int page = tag.Page;
                var mcidValue = content;
                if (Named(content.Get("Type"), "MCR"))
                {
                    if (content.Get("Stm") != null || content.Get("StmOwn") != null) return false;
                    var pageReference = content.Get("Pg");
                    if (pageReference != null && (pageReference.Kind != "reference" || !byPage.TryGetValue(DocumentAnalysis.ObjectLabel(pageReference), out page))) return false;
                    mcidValue = content.Get("MCID");
                }
                var mcid = ReadFormInteger(mcidValue);
                if (page < 0 || !mcid.HasValue || mcid.Value < 0 || !HasOwner(page, mcid.Value, tag.Reference) ||
                    !AppendLinkLabelPiece(text, reader.Read(page, mcid.Value))) return false;
            }
            return true;
        }

        private static bool AppendLinkLabelPiece(StringBuilder text, string piece)
        {
            if (string.IsNullOrWhiteSpace(piece) || piece.Length + text.Length > 4096) return false;
            if (text.Length != 0) text.Append(' ');
            text.Append(piece);
            return true;
        }

        private static string NormalizeLinkLabel(string value)
        {
            if (value.Length > 4096) return null;
            var cleaned = DocumentExport.Clean(value).Normalize(NormalizationForm.FormKC);
            var text = new StringBuilder();
            bool space = false;
            foreach (char character in cleaned)
            {
                if (char.IsWhiteSpace(character)) { space = text.Length > 0; continue; }
                if (char.GetUnicodeCategory(character) == UnicodeCategory.Format) continue;
                if (space) text.Append(' ');
                text.Append(character);
                space = false;
            }
            int start = 0, end = text.Length;
            while (start < end && (char.IsPunctuation(text[start]) || char.IsWhiteSpace(text[start]))) start++;
            while (end > start && (char.IsPunctuation(text[end - 1]) || char.IsWhiteSpace(text[end - 1]))) end--;
            return text.ToString(start, end - start);
        }

        private static bool IsBareLinkAddress(string text)
        {
            Uri uri;
            return text.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && !text.Any(char.IsWhiteSpace) ||
                (Uri.TryCreate(text, UriKind.Absolute, out uri) && uri.IsWellFormedOriginalString() &&
                    (uri.Scheme == "http" || uri.Scheme == "https" || uri.Scheme == "mailto"));
        }

        private static void AddLinkTextFinding(List<Finding> findings, LinkLabel label, string evidence)
        {
            findings.Add(new Finding(DocumentAnalysis.LinkTextRule, "Manual", evidence, LinkTextReference, label.Tag) { Page = label.Page });
        }
    }
}
