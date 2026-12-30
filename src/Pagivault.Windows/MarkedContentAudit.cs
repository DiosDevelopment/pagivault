using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class MarkedContentFinding
    {
        public string Kind { get; set; }
        public string Scope { get; set; }
        public int? Offset { get; set; }
        public int? Mcid { get; set; }
        public string Message { get; set; }
    }

    internal sealed class MarkedContentReport
    {
        public int Page { get; set; }
        public bool Complete { get; set; }
        public int Scopes { get; set; }
        public MarkedContentFinding[] Findings { get; set; }
    }

    internal sealed class MarkedContentAudit
    {
        private const int StreamLimit = 1024 * 1024;
        private const int FindingLimit = 512;
        private const int ScopeLimit = 96;
        private static readonly HashSet<string> PaintOperators = new HashSet<string> {
            "S", "s", "f", "F", "f*", "B", "B*", "b", "b*", "sh", "Tj", "TJ", "'", "\""
        };

        internal sealed class Scope
        {
            internal readonly string Name;
            internal readonly PdfValue Reference;
            internal readonly Dictionary<int, int> Identifiers = new Dictionary<int, int>();
            internal readonly HashSet<int> Duplicates = new HashSet<int>();
            internal readonly HashSet<Scope> UncoveredForms = new HashSet<Scope>();
            internal readonly Dictionary<Scope, int> FormCalls = new Dictionary<Scope, int>();
            internal readonly HashSet<Scope> CoveredFormCalls = new HashSet<Scope>();
            internal HashSet<int> PaintOffsets;
            internal Dictionary<int, PdfTransform> FigureForms;
            internal Dictionary<int, Scope> FormSites;
            internal Dictionary<int, int> FirstPaint;
            internal byte[] Content;
            internal PdfValue Resources;
            internal bool ImageOnly, HasImages;
            internal int ImageGraphicsDepth;
            internal PdfTransform FigureBox;
            internal PdfTransform FormMatrix;
            internal bool HasFormGeometry;
            internal bool Complete = true;
            internal int InvocationSites;
            internal int? FirstUncoveredPaint;
            internal int UncoveredPaint;

            internal Scope(PdfValue reference)
            {
                Reference = reference;
                Name = DocumentAnalysis.ObjectLabel(reference);
            }

            internal void CaptureTagPaint()
            {
                PaintOffsets = new HashSet<int>();
                FigureForms = new Dictionary<int, PdfTransform>();
                FormSites = new Dictionary<int, Scope>();
            }
        }

        private readonly ClassicPdf pdf;
        private readonly bool repair;
        private readonly Dictionary<string, Scope> forms = new Dictionary<string, Scope>(StringComparer.Ordinal);
        private readonly HashSet<Scope> open = new HashSet<Scope>();
        private readonly List<MarkedContentFinding> findings = new List<MarkedContentFinding>();
        private int bytesRemaining = 8 * StreamLimit;
        private bool complete = true;

        private readonly bool capturePaint, captureGeometry, captureOrder;

        private MarkedContentAudit(ClassicPdf pdf, bool repair, bool capturePaint = false, bool captureGeometry = false,
            bool captureOrder = false)
        {
            this.pdf = pdf;
            this.repair = repair;
            this.capturePaint = capturePaint;
            this.captureGeometry = captureGeometry;
            this.captureOrder = captureOrder;
        }

        internal static Scope ReadTagCoverage(ClassicPdf pdf, int page, out bool complete)
        {
            var audit = new MarkedContentAudit(pdf, false, true);
            var scope = audit.ReadPage(page);
            complete = audit.complete && audit.findings.Count == 0 && scope.UncoveredPaint <= 8000;
            return scope;
        }

        internal static MarkedContentReport Inspect(ClassicPdf pdf, int page)
        {
            if (page < 0 || page >= pdf.Pages.Count) throw new InvalidDataException("Choose an existing page.");
            var audit = new MarkedContentAudit(pdf, false);
            var root = audit.ReadPage(page);
            audit.ReportUncovered(root, new HashSet<Scope>());
            return new MarkedContentReport {
                Page = page + 1, Complete = audit.complete, Scopes = 1 + audit.forms.Count, Findings = audit.findings.ToArray()
            };
        }

        internal static Scope[] ReadForms(ClassicPdf pdf, int page, out bool complete)
        {
            var audit = new MarkedContentAudit(pdf, false);
            audit.ReadPage(page);
            complete = audit.complete;
            return audit.forms.Values.OrderBy(scope => scope.Reference.Number).ThenBy(scope => scope.Reference.Generation).ToArray();
        }

        internal static Scope ReadGeometry(ClassicPdf pdf, int page, bool captureOrder = false)
        {
            var audit = new MarkedContentAudit(pdf, false, captureGeometry: true, captureOrder: captureOrder);
            var scope = audit.ReadPage(page);
            return audit.complete ? scope : null;
        }

        internal static Scope ReadAppearance(ClassicPdf pdf, int page, PdfValue reference, ref int remaining, out bool complete)
        {
            var audit = new MarkedContentAudit(pdf, false);
            int allowance = Math.Min(8 * StreamLimit, remaining);
            audit.bytesRemaining = allowance;
            var root = new Scope(pdf.Pages[page]);
            var form = pdf.Resolve(reference);
            var resources = pdf.InheritedPageResources(page);
            var scope = audit.ReadForm(root, reference, form, 0, resources, 0);
            remaining -= allowance - audit.bytesRemaining;
            complete = audit.complete;
            return scope;
        }

        internal static void RequireUniqueSequence(ClassicPdf pdf, int page, int mcid)
        {
            var audit = new MarkedContentAudit(pdf, true);
            var scope = audit.ReadPage(page);
            if (!audit.complete || audit.findings.Any(item => item.Kind != "duplicate-mcid" || item.Mcid == mcid) ||
                !scope.Identifiers.ContainsKey(mcid))
                throw new InvalidDataException("The selected MCID must occur in exactly one supported page marked-content sequence.");
        }

        internal static void RequireUniqueFormSequence(ClassicPdf pdf, int page, PdfValue form, int mcid)
        {
            int remaining = 32 * StreamLimit;
            for (int index = 0; index < pdf.Pages.Count; index++)
            {
                var audit = new MarkedContentAudit(pdf, false);
                int allowance = Math.Min(8 * StreamLimit, remaining);
                audit.bytesRemaining = allowance;
                var root = audit.ReadPage(index);
                remaining -= allowance - audit.bytesRemaining;
                if (!audit.complete || remaining < 0)
                    throw new InvalidDataException("Form invocation could not be verified across all pages within the inspection limits.");
                Scope target;
                audit.forms.TryGetValue(DocumentAnalysis.ObjectLabel(form), out target);
                if (index != page)
                {
                    if (target != null) throw new InvalidDataException("The Form is also invoked on another page.");
                    continue;
                }
                if (target == null || !target.Identifiers.ContainsKey(mcid) || target.Duplicates.Contains(mcid) ||
                    audit.findings.Any(item => item.Scope == target.Name && item.Kind == "invalid-mcid") ||
                    CountInvocations(root, target, new Dictionary<Scope, int>()) != 1)
                    throw new InvalidDataException("The Form MCID requires one valid sequence and one invocation outside marked content.");
            }
        }

        private static int CountInvocations(Scope scope, Scope target, Dictionary<Scope, int> memo)
        {
            if (scope == target) return 1;
            int count;
            if (memo.TryGetValue(scope, out count)) return count;
            count = 0;
            foreach (var call in scope.FormCalls)
            {
                int nested = CountInvocations(call.Key, target, memo);
                if (nested == 0) continue;
                if (scope.CoveredFormCalls.Contains(call.Key)) return 2;
                count = Math.Min(2, count + call.Value * nested);
            }
            memo.Add(scope, count);
            return count;
        }

        private Scope ReadPage(int page)
        {
            var reference = pdf.Pages[page];
            var scope = new Scope(reference);
            if (capturePaint) scope.CaptureTagPaint();
            if (captureGeometry) scope.FormSites = new Dictionary<int, Scope>();
            try
            {
                var node = pdf.Resolve(reference);
                var contents = pdf.Dereference(node.Get("Contents"));
                if (contents == null || contents.Kind == "null" || (contents.Items != null && contents.Items.Count == 0)) return scope;
                var bytes = pdf.PageContentBytes(page);
                if (bytes == null)
                {
                    Incomplete(scope, null, "The page content could not be decoded within inspection limits.");
                    return scope;
                }
                var resources = pdf.InheritedPageResources(page);
                Scan(scope, bytes, resources, resources, 0);
            }
            catch (InvalidDataException error) { Incomplete(scope, null, error.Message); }
            return scope;
        }

        private void Scan(Scope scope, byte[] bytes, PdfValue resources, PdfValue pageResources, int depth)
        {
            if (capturePaint || captureGeometry)
            {
                scope.Content = bytes;
                scope.Resources = resources;
            }
            bytesRemaining -= bytes.Length;
            var syntax = new PdfSyntax(bytes, 0, bytes.Length);
            var operands = new List<PdfValue>();
            var marks = new Stack<bool>();
            var sequenceIds = captureOrder ? new Stack<int>() : null;
            if (captureOrder) scope.FirstPaint = new Dictionary<int, int>();
            const int artifact = -2;
            int active = -1;
            bool covered = false, inText = false;
            while (syntax.Skip())
            {
                var token = syntax.Read();
                if (token.Kind != "keyword")
                {
                    operands.Add(token);
                    if (operands.Count > 32) throw new InvalidDataException("Marked-content operands exceed the inspection limit.");
                    continue;
                }
                if (scope.ImageOnly) CheckFigureOperator(scope, token.Text, operands);
                if (active >= 0 && (PaintOperators.Contains(token.Text) || token.Text == "BI" || token.Text == "Do") &&
                    !scope.FirstPaint.ContainsKey(active)) scope.FirstPaint.Add(active, token.Start);
                switch (token.Text)
                {
                    case "BI":
                        try
                        {
                            if (inText || operands.Count != 0) throw new InvalidDataException("Unexpected inline image inside a text object or after operands.");
                            syntax.ReadInlineImage(pdf, resources);
                        }
                        catch (InvalidDataException error)
                        {
                            Incomplete(scope, token.Start, error.Message);
                            return;
                        }
                        if (!covered) CountPaint(scope, token.Start);
                        scope.HasImages = true;
                        break;
                    case "ID": case "EI":
                        Incomplete(scope, token.Start, "Unexpected inline image delimiter.");
                        return;
                    case "BMC": case "BDC": case "MP": case "DP":
                        bool sequence = token.Text == "BMC" || token.Text == "BDC";
                        int mcid;
                        bool mark = ReadMark(scope, resources, operands, token, sequence, out mcid);
                        if (sequence)
                        {
                            if (marks.Count >= 64) throw new InvalidDataException("Marked-content nesting exceeds the inspection limit.");
                            marks.Push(covered);
                            covered |= mark;
                            if (captureOrder)
                            {
                                sequenceIds.Push(active);
                                if (operands.Count != 0 && operands[0].IsName("Artifact")) active = artifact;
                                else if (active != artifact && mcid >= 0) active = mcid;
                            }
                        }
                        break;
                    case "EMC":
                        if (operands.Count != 0 || marks.Count == 0)
                        {
                            Incomplete(scope, token.Start, "Invalid or unmatched end of marked content.");
                            return;
                        }
                        covered = marks.Pop();
                        if (captureOrder) active = sequenceIds.Pop();
                        break;
                    case "Do":
                        ReadObject(scope, resources, pageResources, depth, token, operands, covered);
                        break;
                    case "BT": inText = true; break;
                    case "ET": inText = false; break;
                    default:
                        if (!covered && PaintOperators.Contains(token.Text)) CountPaint(scope, token.Start);
                        break;
                }
                operands.Clear();
            }
            if (marks.Count != 0 || operands.Count != 0)
                Incomplete(scope, syntax.Position, "Unclosed marked content or trailing operands.");
            if (scope.ImageGraphicsDepth != 0) scope.ImageOnly = false;
        }

        private static void CheckFigureOperator(Scope scope, string op, List<PdfValue> operands)
        {
            switch (op)
            {
                case "q":
                    scope.ImageGraphicsDepth++;
                    scope.ImageOnly = operands.Count == 0 && scope.ImageGraphicsDepth <= 48;
                    break;
                case "Q":
                    scope.ImageGraphicsDepth--;
                    scope.ImageOnly = operands.Count == 0 && scope.ImageGraphicsDepth >= 0;
                    break;
                case "cm":
                    try { scope.ImageOnly = PdfTransform.Read(operands).Invertible; }
                    catch (InvalidDataException) { scope.ImageOnly = false; }
                    break;
                case "Do": case "BI": break;
                default: scope.ImageOnly = false; break;
            }
        }

        private bool ReadMark(Scope scope, PdfValue resources, List<PdfValue> operands, PdfValue token, bool sequence, out int mcid)
        {
            mcid = -1;
            bool properties = token.Text == "BDC" || token.Text == "DP";
            if (operands.Count != (properties ? 2 : 1) || operands[0].Kind != "name")
            {
                Incomplete(scope, token.Start, "Invalid marked-content operands.");
                return true;
            }
            bool artifact = operands[0].IsName("Artifact");
            if (!properties) return artifact;
            var dictionary = operands[1];
            if (dictionary.Kind == "name" && !repair)
                dictionary = Resource(resources, "Properties", dictionary.Text);
            if (dictionary == null || dictionary.Entries == null)
            {
                Incomplete(scope, token.Start, "The marked-content property dictionary could not be resolved.");
                return true;
            }
            var id = dictionary.Get("MCID");
            if (id == null) return artifact;
            int number;
            try { number = id.Integer(); }
            catch (InvalidDataException) { number = -1; }
            if (!sequence || number < 0 || artifact)
            {
                Add(scope, "invalid-mcid", token.Start, number >= 0 ? (int?)number : null,
                    "Expected a nonnegative integer MCID on a non-artifact marked-content sequence.");
                return true;
            }
            int first;
            if (scope.Identifiers.TryGetValue(number, out first))
            {
                scope.Duplicates.Add(number);
                Add(scope, "duplicate-mcid", token.Start, number, "The same scope already declares this MCID at decoded offset " + first + ".");
            }
            else scope.Identifiers.Add(number, token.Start);
            mcid = number;
            return true;
        }

        private PdfValue Resource(PdfValue resources, string category, string name)
        {
            var dictionary = pdf.Dereference(resources == null ? null : resources.Get(category));
            return dictionary == null ? null : pdf.Dereference(dictionary.Get(name));
        }

        private void ReadObject(Scope scope, PdfValue resources, PdfValue pageResources, int depth,
            PdfValue token, List<PdfValue> operands, bool covered)
        {
            if (repair || operands.Count != 1 || operands[0].Kind != "name")
            {
                Incomplete(scope, token.Start, "XObject operators are unsupported in this inspection mode or have invalid operands.");
                return;
            }
            var dictionary = pdf.Dereference(resources == null ? null : resources.Get("XObject"));
            var reference = dictionary == null ? null : dictionary.Get(operands[0].Text);
            var value = pdf.Dereference(reference);
            if (reference == null || reference.Kind != "reference" || value == null)
            {
                Incomplete(scope, token.Start, "The invoked XObject could not be resolved.");
                return;
            }
            if (ClassicPdf.Named(value.Get("Subtype"), "Image"))
            {
                if (!covered && value.Get("StructParent") == null) CountPaint(scope, token.Start);
                if (scope.ImageOnly)
                {
                    var width = pdf.Dereference(value.Get("Width"));
                    var height = pdf.Dereference(value.Get("Height"));
                    scope.ImageOnly = value.Get("OC") == null && value.Get("OPI") == null &&
                        width != null && width.Integer() > 0 && height != null && height.Integer() > 0;
                    scope.HasImages |= scope.ImageOnly;
                }
                return;
            }
            if (!ClassicPdf.Named(value.Get("Subtype"), "Form"))
            {
                Incomplete(scope, token.Start, "The invoked XObject type could not be inspected.");
                return;
            }
            if (value.Get("Ref") != null)
            {
                Incomplete(scope, token.Start, "External-reference Form XObjects are outside the inspected content scope.");
                return;
            }
            var child = ReadForm(scope, reference, value, token.Start, pageResources, depth + 1);
            if (child == null) return;
            if (captureGeometry)
            {
                if (scope.FormSites.Count >= 512) Incomplete(scope, token.Start, "Form placement geometry exceeds the inspection budget.");
                else scope.FormSites.Add(token.Start, child);
            }
            int count;
            scope.FormCalls.TryGetValue(child, out count);
            scope.FormCalls[child] = Math.Min(2, count + 1);
            if (covered || value.Get("StructParent") != null) scope.CoveredFormCalls.Add(child);
            else
            {
                scope.UncoveredForms.Add(child);
                if (child.ImageOnly && child.Complete && child.HasImages && scope.FigureForms != null)
                {
                    CountPaint(scope, token.Start);
                    if (scope.UncoveredPaint <= 8000) scope.FigureForms.Add(token.Start, child.FigureBox);
                }
                else if (capturePaint)
                {
                    if (scope.FormSites.Count == 512) Incomplete(scope, token.Start, "Form placement inspection exceeds the tagging budget.");
                    else scope.FormSites.Add(token.Start, child);
                }
            }
            if (scope.ImageOnly)
            {
                scope.ImageOnly = child.ImageOnly && child.Complete;
                scope.HasImages |= child.HasImages;
            }
        }

        private Scope ReadForm(Scope caller, PdfValue reference, PdfValue value, int offset, PdfValue pageResources, int depth)
        {
            string name = DocumentAnalysis.ObjectLabel(reference);
            Scope scope;
            if (forms.TryGetValue(name, out scope))
            {
                scope.InvocationSites++;
                if (!open.Contains(scope)) return scope;
                Incomplete(caller, offset, "A Form XObject calls itself through the page content graph.");
                return null;
            }
            if (forms.Count >= ScopeLimit - 1 || depth > 16 || bytesRemaining <= 0)
            {
                Incomplete(caller, offset, "Form XObject traversal exceeds the inspection limits.");
                return null;
            }
            scope = new Scope(reference) { InvocationSites = 1 };
            forms.Add(name, scope);
            open.Add(scope);
            try
            {
                var resources = pdf.Dereference(value.Get("Resources")) ?? pageResources;
                if (capturePaint)
                {
                    scope.CaptureTagPaint();
                    scope.HasFormGeometry = TryFigureBox(value, out scope.FormMatrix, out scope.FigureBox);
                    scope.ImageOnly = scope.HasFormGeometry;
                }
                if (captureGeometry)
                {
                    scope.FormSites = new Dictionary<int, Scope>();
                    scope.HasFormGeometry = TryFigureBox(value, out scope.FormMatrix, out scope.FigureBox);
                }
                var bytes = pdf.DecodedStream(reference, Math.Min(bytesRemaining, StreamLimit));
                Scan(scope, bytes, resources, pageResources, depth);
            }
            catch (InvalidDataException error) { Incomplete(scope, null, error.Message); }
            finally { open.Remove(scope); }
            return scope;
        }

        private bool TryFigureBox(PdfValue form, out PdfTransform transform, out PdfTransform box)
        {
            transform = box = PdfTransform.Identity;
            if (form.Get("OC") != null || form.Get("OPI") != null || form.Get("StructParent") != null ||
                (!captureGeometry && form.Get("StructParents") != null) || form.Get("F") != null || form.Get("FFilter") != null ||
                form.Get("FDecodeParms") != null) return false;
            try
            {
                var bounds = pdf.Dereference(form.Get("BBox"));
                if (bounds == null || bounds.Items == null || bounds.Items.Count != 4) return false;
                var type = pdf.Dereference(form.Get("FormType"));
                if (type != null && type.Integer() != 1) return false;
                var matrix = pdf.Dereference(form.Get("Matrix"));
                transform = matrix == null ? PdfTransform.Identity : PdfTransform.Read(matrix.Items);
                double left = bounds.Items[0].Real(), bottom = bounds.Items[1].Real();
                double width = bounds.Items[2].Real() - left, height = bounds.Items[3].Real() - bottom;
                if (!(width > 0 && height > 0)) return false;
                box = transform.Then(new PdfTransform { A = width, D = height, X = left, Y = bottom });
                return box.Invertible;
            }
            catch (InvalidDataException) { return false; }
        }

        private static void CountPaint(Scope scope, int offset)
        {
            if (!scope.FirstUncoveredPaint.HasValue) scope.FirstUncoveredPaint = offset;
            scope.UncoveredPaint++;
            if (scope.PaintOffsets != null && scope.UncoveredPaint <= 8000) scope.PaintOffsets.Add(offset);
        }

        private void ReportUncovered(Scope scope, HashSet<Scope> visited)
        {
            if (!visited.Add(scope)) return;
            if (scope.FirstUncoveredPaint.HasValue)
                Add(scope, "unmarked-paint", scope.FirstUncoveredPaint, null,
                    scope.UncoveredPaint + " paint operator(s) outside recognized markup or an artifact. Review content ownership.");
            foreach (var child in scope.UncoveredForms) ReportUncovered(child, visited);
        }

        private void Incomplete(Scope scope, int? offset, string reason)
        {
            scope.Complete = false;
            complete = false;
            Add(scope, "incomplete", offset, null, reason);
        }

        private void Add(Scope scope, string kind, int? offset, int? mcid, string message)
        {
            if (findings.Count >= FindingLimit - 1)
            {
                complete = false;
                if (findings.Count == FindingLimit - 1)
                    findings.Add(new MarkedContentFinding { Kind = "incomplete", Scope = scope.Name, Message = "Finding limit reached." });
                return;
            }
            findings.Add(new MarkedContentFinding { Kind = kind, Scope = scope.Name, Offset = offset, Mcid = mcid, Message = message });
        }
    }
}
