using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Pagivault.Windows
{
    internal sealed class Suggestion
    {
        public string Kind { get; private set; }
        public string Object { get; private set; }
        public string EvidenceObject { get; private set; }
        public string EvidenceText { get; private set; }
        public string Recommendation { get; private set; }
        public double? ModelScore { get; private set; }

        internal Suggestion(string kind, PdfTag tag, PdfTag evidence, string text, string recommendation, double? score = null)
        {
            Kind = kind; Object = DocumentAnalysis.ObjectLabel(tag.Reference);
            EvidenceObject = evidence == null ? null : DocumentAnalysis.ObjectLabel(evidence.Reference);
            EvidenceText = text; Recommendation = recommendation; ModelScore = score;
        }
    }

    internal static class LocalSuggestions
    {
        internal const string Scope = "Optional first-party classifier for supported Latin tagged text, plus geometry checks. Suggestions require human review.";
        private static readonly TextClassifier Model = new TextClassifier();

        internal static List<Suggestion> Analyze(ClassicPdf document)
        {
            var suggestions = new List<Suggestion>();
            var pages = new Dictionary<int, IDictionary<int, string>>();
            Func<PdfTag, string> visible = tag =>
            {
                if (tag.Page < 0 || tag.Mcid < 0) return null;
                IDictionary<int, string> entries;
                if (!pages.TryGetValue(tag.Page, out entries))
                {
                    if (pages.Count >= 64) return null;
                    pages[tag.Page] = entries = MarkedText.Read(document, tag.Page);
                }
                string text;
                return entries.TryGetValue(tag.Mcid, out text) ? text : null;
            };
            int geometryBudget = 160;
            InspectSiblings(document, document.Tags, visible, suggestions, ref geometryBudget);
            return suggestions;
        }

        private static void InspectSiblings(ClassicPdf document, List<PdfTag> tags, Func<PdfTag, string> visible, List<Suggestion> result,
            ref int geometryBudget)
        {
            PdfTag previous = null;
            RectangleF? previousBounds = null;
            for (int index = 0; index < tags.Count && result.Count < 1000; index++)
            {
                var tag = tags[index];
                if (tag.Role == "Figure" && string.IsNullOrWhiteSpace(DocumentAnalysis.Text(tag.Dictionary.Get("Alt"))) &&
                    string.IsNullOrWhiteSpace(DocumentAnalysis.Text(tag.Dictionary.Get("ActualText"))))
                {
                    var candidates = new[] { index > 0 ? tags[index - 1] : null, index + 1 < tags.Count ? tags[index + 1] : null }
                        .Where(candidate => candidate != null && candidate.Role == "Caption" && candidate.Page == tag.Page)
                        .Select(candidate => new { tag = candidate, text = visible(candidate) })
                        .Where(candidate => !string.IsNullOrWhiteSpace(candidate.text)).ToList();
                    if (candidates.Count == 1)
                    {
                        var candidate = candidates[0];
                        var prediction = Model.Classify(candidate.text);
                        if (prediction.Label == "Caption" && prediction.Score >= 0.78)
                            result.Add(new Suggestion("Figure description", tag, candidate.tag, candidate.text,
                                "Review the adjacent caption as evidence for a figure description. Confirm it communicates the image's purpose.", prediction.Score));
                    }
                }
                if (tag.Role == "P" && tag.Children.Count == 0)
                {
                    var text = visible(tag);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        var prediction = Model.Classify(text);
                        if (prediction.Label == "Heading" && prediction.Score >= 0.85)
                            result.Add(new Suggestion("Possible heading", tag, tag, text,
                                "Review whether this paragraph introduces a section and needs a heading tag.", prediction.Score));
                    }
                }
                RectangleF? bounds = null;
                if (tag.Page >= 0 && tag.Mcid >= 0 && geometryBudget > 0)
                {
                    geometryBudget--;
                    bounds = PageMapping.Find(document, tag, new Size(1000, 1000));
                }
                if (previous != null && previousBounds.HasValue && bounds.HasValue && previous.Page == tag.Page &&
                    bounds.Value.Bottom + 8 < previousBounds.Value.Top &&
                    bounds.Value.Right > previousBounds.Value.Left && bounds.Value.Left < previousBounds.Value.Right)
                    result.Add(new Suggestion("Reading order", tag, previous, null,
                        "This marked rectangle is visually above its previous same-column sibling. Confirm intended logical order."));
                previous = tag;
                previousBounds = bounds;
                InspectSiblings(document, tag.Children, visible, result, ref geometryBudget);
            }
        }
    }

    internal sealed class Prediction
    {
        internal string Label;
        internal double Score;
    }

    internal sealed class TextClassifier
    {
        // Original, hand-labelled examples. The embedded corpus is small and English-only.
        private static readonly Dictionary<string, string[]> Samples = new Dictionary<string, string[]>
        {
            { "Caption", new[] {
                "Figure 1: The project timeline", "Fig. 2. Rectangle showing the boundary", "Table 3: Monthly totals",
                "Figure 4. Overview of the process", "Diagram 1: Pump controls", "Chart 5: Cost per unit",
                "Figure 2: Blue bars show the control group", "Plate 3. Cross section of the assembly",
                "Table 2. Sample characteristics", "Fig. 3: Reference image and expected position",
                "Figure 5: Green marker for initial conditions", "Diagram 8. Flow direction in the test"
            } },
            { "Heading", new[] {
                "Introduction", "Test Methodology", "Results and Discussion", "Experimental Setup", "Methods",
                "Access Requirements", "Next Steps", "Safety Considerations", "1. Scope and Purpose", "References",
                "Background", "Data Collection Procedure", "3.2 System Requirements", "Operating Instructions",
                "Limitations and Assumptions", "Project Overview"
            } },
            { "Body", new[] {
                "We measured the output at three intervals.", "The results are shown in the following section.",
                "This document describes how to configure the reader.", "The second sample gave a higher total.",
                "See the table for the values used in the calculation.", "We use the blue marks to check alignment.",
                "The following procedure applies to each page in the document.", "This effect was observed during the test.",
                "Each reviewer recorded their findings in a separate file.", "The control group completed the same exercise.",
                "Reset the unit before performing the next measurement.", "The number is reported as a percentage."
            } }
        };
        private readonly Dictionary<string, Dictionary<string, int>> counts = new Dictionary<string, Dictionary<string, int>>();
        private readonly Dictionary<string, int> totals = new Dictionary<string, int>();
        private readonly HashSet<string> vocabulary = new HashSet<string>();

        internal TextClassifier()
        {
            foreach (var category in Samples)
            {
                var features = category.Value.SelectMany(Features).ToArray();
                counts[category.Key] = features.GroupBy(feature => feature).ToDictionary(group => group.Key, group => group.Count());
                totals[category.Key] = features.Length;
                vocabulary.UnionWith(features);
            }
        }

        internal Prediction Classify(string text)
        {
            var observations = Features(text).Where(feature => vocabulary.Contains(feature)).ToArray();
            var scores = new List<KeyValuePair<string, double>>();
            foreach (var category in counts)
            {
                double score = 0;
                foreach (var feature in observations)
                {
                    int count;
                    category.Value.TryGetValue(feature, out count);
                    score += Math.Log((count + 1.0) / (totals[category.Key] + vocabulary.Count));
                }
                scores.Add(new KeyValuePair<string, double>(category.Key, score));
            }
            var best = scores.OrderByDescending(score => score.Value).First();
            return new Prediction { Label = best.Key, Score = 1 / scores.Sum(score => Math.Exp(score.Value - best.Value)) };
        }

        private static IEnumerable<string> Features(string text)
        {
            var tokens = Regex.Matches(text, "[A-Za-z]+").Cast<Match>().Select(match => match.Value).Take(40).ToArray();
            var normalized = text.ToLower(CultureInfo.InvariantCulture);
            foreach (var word in tokens.Select(token => token.ToLowerInvariant()).Distinct()) yield return word;
            if (tokens.Length <= 4) yield return "$brief";
            if (tokens.Length >= 7) yield return "$sentenceLength";
            if (tokens.Length > 0 && tokens.Count(token => char.IsUpper(token[0])) >= (tokens.Length + 1) / 2)
                yield return "$titleCase";
            if (normalized.EndsWith(".", StringComparison.Ordinal)) yield return "$terminalPeriod";
            if (normalized.Contains(":")) yield return "$colon";
            if (Regex.IsMatch(normalized, @"\A(?:fig(?:ure)?\.?|table|diagram|chart|plate)\s+[0-9]+"))
                yield return "$captionLabel";
            if (Regex.IsMatch(normalized, @"\A[0-9]+(?:\.[0-9]+)*\.?\s+")) yield return "$numberedHeading";
        }
    }
}
