using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Transform = Pagivault.Windows.PdfTransform;

namespace Pagivault.Windows
{
    internal sealed class PageTextEditor
    {
        private sealed class Part
        {
            internal PdfValue Operand;
            internal bool Array;
            internal int Start, OperatorOffset, End;
        }

        private sealed class Line
        {
            internal int Id;
            internal TextEditFont Font;
            internal double Size, FirstX, Baseline, EndX, Scale, Height;
            internal RectangleF Bounds;
            internal readonly List<Part> Parts = new List<Part>();
            internal readonly StringBuilder Text = new StringBuilder();
            internal string Replacement;
            internal byte[] Bytes;
        }

        private struct TextState
        {
            internal Transform Canvas;
            internal TextEditFont Font;
            internal bool ExternalGraphics;
            internal double Size, Leading, Horizontal, CharacterSpacing, WordSpacing, Rise, Rendering;
            internal bool Supported { get { return CharacterSpacing == 0 && WordSpacing == 0 && Rise == 0 &&
                Rendering == 0 && Horizontal >= 10 && Horizontal <= 1000; } }
        }

        internal sealed class FormPlacement
        {
            internal PdfValue Name;
            internal Transform Canvas;
        }

        private readonly ClassicPdf source;
        private readonly int page;
        private readonly List<Line> lines = new List<Line>();
        private readonly byte[] content;
        private readonly bool planTags;
        private readonly bool mapMarked;
        private readonly Dictionary<int, int> markedPaint = new Dictionary<int, int>();
        private readonly HashSet<int> repeatedMarks = new HashSet<int>();
        private readonly HashSet<int> vectorOffsets = new HashSet<int>();
        private readonly MarkedContentAudit.Scope scope;
        private readonly RectangleF? formClip;
        internal readonly Dictionary<int, FormPlacement> FormPlacements = new Dictionary<int, FormPlacement>();
        private double leftEdge, bottomEdge;
        private int pageTurn;
        private readonly List<TagPaint> figures = new List<TagPaint>();
        private bool foreignMarks;

        internal PageTextEditor(ClassicPdf source, int page, MarkedContentAudit.Scope scope = null,
            Transform? formTransform = null, RectangleF? formClip = null, bool mapMarked = false)
        {
            this.source = source;
            this.page = page;
            this.scope = scope;
            this.formClip = formClip;
            this.mapMarked = mapMarked;
            planTags = scope != null && !mapMarked;
            bool positioned = planTags || mapMarked;
            if (page < 0 || page >= source.Pages.Count) throw new InvalidDataException("Choose an existing PDF page.");
            try
            {
                var dictionary = source.Resolve(source.Pages[page]);
                PdfValue media = null, crop = null, resources = null, turn = null;
                for (var node = dictionary; node != null; node = source.Dereference(node.Get("Parent")))
                {
                    if (!positioned && node.Get("UserUnit") != null) return;
                    if (turn == null) turn = source.Dereference(node.Get("Rotate"));
                    if (crop == null) crop = source.Dereference(node.Get("CropBox"));
                    if (media == null) media = source.Dereference(node.Get("MediaBox"));
                    if (resources == null) resources = source.Dereference(node.Get("Resources"));
                }
                if (media == null || media.Items == null || media.Items.Count != 4) return;
                var box = media.Items.Select(item => item.Real()).ToArray();
                pageTurn = turn == null ? 0 : (turn.Integer() % 360 + 360) % 360;
                if (pageTurn % 90 != 0 || (!positioned && (pageTurn != 0 || box[0] != 0 || box[1] != 0))) return;
                if (crop != null)
                {
                    if (crop.Items == null || crop.Items.Count != 4) return;
                    var clip = crop.Items.Select(item => item.Real()).ToArray();
                    if (!positioned && !clip.SequenceEqual(box)) return;
                    for (int i = 0; i < 4; i++) box[i] = i < 2 ? Math.Max(box[i], clip[i]) : Math.Min(box[i], clip[i]);
                }
                leftEdge = box[0]; bottomEdge = box[1];
                double width = box[2] - leftEdge, height = box[3] - bottomEdge;
                if (!(width > 0 && width <= 14400 && height > 0 && height <= 14400)) return;
                if (scope != null) resources = scope.Resources;
                var fonts = resources == null ? null : source.Dereference(resources.Get("Font"));
                if (!positioned && (fonts == null || fonts.Entries == null)) return;
                content = scope != null ? scope.Content : source.PageContentBytes(page);
                if (content != null) Scan(fonts, width, height, resources, formTransform ?? Transform.Identity);
            }
            catch (InvalidDataException) { lines.Clear(); figures.Clear(); FormPlacements.Clear(); foreignMarks = true; }
        }

        internal bool HasForeignMarks { get { return foreignMarks; } }
        internal Dictionary<int, RectangleF> MarkedBounds()
        {
            var geometry = new Dictionary<int, RectangleF>();
            foreach (var block in TagItems)
                foreach (int offset in block.Offsets) geometry[offset] = block.Bounds;
            var result = new Dictionary<int, RectangleF>();
            foreach (var group in markedPaint.Where(pair => !repeatedMarks.Contains(pair.Value)).GroupBy(pair => pair.Value))
            {
                if (!group.All(pair => geometry.ContainsKey(pair.Key))) continue;
                result.Add(group.Key, group.Select(pair => geometry[pair.Key]).Aggregate(RectangleF.Union));
            }
            return result;
        }

        internal bool HasSingleVectorMark(int mcid)
        {
            if (foreignMarks || repeatedMarks.Contains(mcid)) return false;
            var offsets = markedPaint.Where(pair => pair.Value == mcid).Select(pair => pair.Key).Take(2).ToArray();
            return offsets.Length == 1 && vectorOffsets.Contains(offsets[0]);
        }
        internal IEnumerable<TagPaint> TagItems
        {
            get
            {
                return lines.Select(line => new TagPaint { Text = line.Text.ToString(), Bounds = line.Bounds, Size = line.Height,
                    Start = line.Parts[0].Start, End = line.Parts[line.Parts.Count - 1].End,
                    Offsets = line.Parts.Select(part => part.OperatorOffset).ToArray() }).Concat(figures);
            }
        }

        internal bool HasEdits { get { return lines.Any(line => line.Replacement != null); } }
        internal IEnumerable<RectangleF> ChangedBounds { get { return lines.Where(line => line.Replacement != null).Select(line => line.Bounds); } }
        internal IEnumerable<TextArea> Areas
        {
            get { return lines.Select(line => new TextArea { Id = line.Id, Text = line.Replacement ?? line.Text.ToString(),
                X = line.Bounds.X, Y = line.Bounds.Y, Width = line.Bounds.Width, Height = line.Bounds.Height }); }
        }

        internal void Replace(int id, string value)
        {
            var line = lines.FirstOrDefault(item => item.Id == id);
            if (line == null) throw new InvalidDataException("Choose a detected editable line.");
            if (string.IsNullOrWhiteSpace(value) || value.Length > 200 || value.Any(char.IsControl))
                throw new InvalidDataException("Enter a nonblank single line of up to 200 characters.");
            var encoded = line.Font.Encode(value);
            if (encoded == null) throw new InvalidDataException("The PDF's original font does not contain every character in the replacement.");
            if (line.FirstX + line.Font.Advance(encoded, line.Size) * line.Scale > line.EndX + 0.01)
                throw new InvalidDataException("The replacement is wider than the original line in the PDF font.");
            line.Replacement = value == line.Text.ToString() ? null : value;
            line.Bytes = encoded;
        }

        internal string Write(IDictionary<int, string> changes, ref int next, bool updatePage, out Action<ClassicPdf> verify)
        {
            if (next < 1 || next > 1000000) throw new InvalidDataException("The PDF has no supported object numbers for text editing.");
            int number = next++;
            string reference = number.ToString(CultureInfo.InvariantCulture) + " 0 R";
            var raw = PdfSyntax.Bytes.GetString(content);
            var output = new StringBuilder(raw.Length);
            int cursor = 0;
            foreach (var line in lines.Where(item => item.Replacement != null))
                for (int i = 0; i < line.Parts.Count; i++)
                {
                    var part = line.Parts[i];
                    output.Append(raw, cursor, part.Operand.Start - cursor);
                    if (part.Array) output.Append('[');
                    output.Append('<');
                    if (i == 0) output.Append(BitConverter.ToString(line.Bytes).Replace("-", ""));
                    output.Append('>');
                    if (part.Array) output.Append(']');
                    cursor = part.Operand.End;
                }
            output.Append(raw, cursor, raw.Length - cursor);
            string edited = output.ToString();
            changes.Add(number, "<< /Length " + edited.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + edited + "\nendstream");
            if (updatePage)
                changes[source.Pages[page].Number] = source.Replace(source.Resolve(source.Pages[page]), "Contents", reference);
            var expected = PdfSyntax.Bytes.GetBytes(edited);
            verify = reopened =>
            {
                if ((updatePage && !ClassicPdf.Same(reopened.Resolve(reopened.Pages[page]).Get("Contents"), ClassicPdf.Reference(number, 0))) ||
                    !reopened.DecodedStream(ClassicPdf.Reference(number, 0), 2 * 1024 * 1024).SequenceEqual(expected))
                    throw new InvalidDataException("The rewritten page text did not survive reopening.");
            };
            return reference;
        }

        private void Scan(PdfValue fonts, double width, double height, PdfValue resources, Transform initial)
        {
            var xobjects = (planTags || mapMarked) && resources != null ? source.Dereference(resources.Get("XObject")) : null;
            var blocked = new HashSet<int>(PdfEdits.Flatten(source.Tags).Where(tag => tag.Page == page &&
                tag.Dictionary.Get("ActualText") != null &&
                (formClip.HasValue && mapMarked ? ClassicPdf.Same(tag.FormStream, scope.Reference) : tag.Mcid >= 0))
                .Select(tag => formClip.HasValue && mapMarked ? tag.FormMcid : tag.Mcid));
            var syntax = new PdfSyntax(content, 0, content.Length);
            var operands = new List<PdfValue>();
            var graphics = new Stack<TextState>();
            var marked = new Stack<bool>();
            var markers = new Stack<int>();
            var seenMarkers = new HashSet<int>();
            var knownFonts = new Dictionary<string, TextEditFont>();
            var state = new TextState { Canvas = initial, Horizontal = 100 };
            var matrix = Transform.Identity;
            Line line = null;
            int id = 0;
            bool eligible = false, independent = false, styleChanged = false;
            bool cursorKnown = true;
            double advance = 0;
            Action<int> capture = offset =>
            {
                if (mapMarked && markers.Count != 0 && markers.Peek() >= 0) markedPaint.Add(offset, markers.Peek());
            };
            Action finish = () =>
            {
                if (line != null && eligible && lines.Count < (planTags || mapMarked ? 600 : 160) && line.Parts.Count > 0 &&
                    !string.IsNullOrWhiteSpace(line.Text.ToString())) AddIfOnPage(line, width, height);
            };
            Action begin = () =>
            {
                if (line == null || line.Parts.Count != 0 || !eligible) line = new Line { Id = ++id };
                eligible = mapMarked ? markers.Count != 0 && markers.Peek() >= 0 : marked.Count == 0 || !marked.Peek();
                styleChanged = false;
            };
            Action<double, double> move = (x, y) =>
            {
                if (line == null) throw Invalid();
                if (y != 0)
                {
                    finish();
                    begin();
                }
                var shift = Transform.Identity;
                shift.X = x;
                shift.Y = y;
                matrix = matrix.Then(shift);
                advance = 0;
                cursorKnown = true;
                independent = true;
            };
            while (syntax.Skip())
            {
                var value = syntax.Read();
                if (value.Kind != "keyword")
                {
                    operands.Add(value);
                    if (operands.Count > 32) throw Invalid();
                    continue;
                }
                string op = value.Text;
                switch (op)
                {
                    case "BI":
                        if (line != null || operands.Count != 0) throw Invalid();
                        syntax.ReadInlineImage(source, resources);
                        capture(value.Start);
                        if ((planTags && marked.Count == 0) || (mapMarked && markedPaint.ContainsKey(value.Start) && !state.ExternalGraphics))
                            AddTagFigure(state.Canvas, width, height, value.Start, value.Start, syntax.Position);
                        break;
                    case "ID": case "EI": throw Invalid();
                    case "q": if (graphics.Count >= 48 || line != null) throw Invalid(); graphics.Push(state); break;
                    case "Q": if (graphics.Count == 0 || line != null) throw Invalid(); state = graphics.Pop(); break;
                    case "cm": if (line != null) throw Invalid(); state.Canvas = state.Canvas.Then(Transform.Read(operands)); break;
                    case "BMC": case "BDC":
                        if (marked.Count >= 48 || operands.Count != (op == "BMC" ? 1 : 2)) throw Invalid();
                        var property = op == "BDC" ? operands[1] : null;
                        if (mapMarked && property != null && property.Kind == "name" && resources != null)
                        {
                            var properties = source.Dereference(resources.Get("Properties"));
                            property = properties == null ? property : source.Dereference(properties.Get(property.Text)) ?? property;
                        }
                        var mcid = property == null ? null : property.Get("MCID");
                        if (mapMarked && line != null) finish();
                        marked.Push((marked.Count > 0 && marked.Peek()) || operands[0].IsName("Artifact") ||
                            (mapMarked && operands[0].IsName("OC")) ||
                            (property != null && (property.Entries == null || property.Get("ActualText") != null)) ||
                            (mcid != null && blocked.Contains(mcid.Integer())));
                        if (planTags && !operands[0].IsName("Artifact")) foreignMarks = true;
                        if (mapMarked)
                        {
                            int marker = mcid == null ? -1 : mcid.Integer();
                            if (marker >= 0 && !seenMarkers.Add(marker)) repeatedMarks.Add(marker);
                            if (marked.Peek() || (marker >= 0 && markers.Count != 0 && markers.Peek() >= 0))
                            {
                                if (marker >= 0) repeatedMarks.Add(marker);
                                if (markers.Count != 0 && markers.Peek() >= 0) repeatedMarks.Add(markers.Peek());
                                marker = -1;
                            }
                            else if (marker < 0 && markers.Count != 0) marker = markers.Peek();
                            markers.Push(marker);
                            if (line != null) { line = new Line { Id = ++id }; begin(); }
                        }
                        else if (line != null) eligible = false;
                        break;
                    case "EMC":
                        if (marked.Count == 0) throw Invalid();
                        if (mapMarked && line != null) finish();
                        marked.Pop();
                        if (mapMarked)
                        {
                            markers.Pop();
                            if (line != null) { line = new Line { Id = ++id }; begin(); }
                        }
                        else if (line != null) eligible = false;
                        break;
                    case "BT":
                        if (line != null) throw Invalid();
                        begin();
                        matrix = Transform.Identity; advance = 0; independent = true;
                        cursorKnown = true;
                        break;
                    case "ET":
                        if (line == null) throw Invalid();
                        finish();
                        line = null;
                        break;
                    case "Tf":
                        if (line == null || operands.Count != 2 || operands[0].Kind != "name") throw Invalid();
                        string name = operands[0].Text;
                        TextEditFont font;
                        if (!knownFonts.TryGetValue(name, out font))
                        {
                            try { font = fonts == null ? null : TextEditFont.Open(source, fonts.Get(name)); }
                            catch (InvalidDataException) { font = null; }
                            knownFonts.Add(name, font);
                        }
                        state.Font = font;
                        state.Size = operands[1].Real();
                        break;
                    case "Tm":
                        if (line == null) throw Invalid();
                        finish(); begin();
                        matrix = Transform.Read(operands); advance = 0; independent = true;
                        cursorKnown = true;
                        break;
                    case "Td": case "TD":
                        if (operands.Count != 2) throw Invalid();
                        double dy = operands[1].Real();
                        if (op == "TD") state.Leading = -dy;
                        move(operands[0].Real(), dy);
                        break;
                    case "T*":
                        move(0, -state.Leading);
                        break;
                    case "TL": case "Tz": case "Tr": case "Ts": case "Tc": case "Tw":
                        if (operands.Count != 1) throw Invalid();
                        double parameter = operands[0].Real();
                        switch (op)
                        {
                            case "TL": state.Leading = parameter; break;
                            case "Tz": state.Horizontal = parameter; break;
                            case "Tr": state.Rendering = parameter; break;
                            case "Ts": state.Rise = parameter; break;
                            case "Tc": state.CharacterSpacing = parameter; break;
                            case "Tw": state.WordSpacing = parameter; break;
                        }
                        if (op != "TL" && line != null && line.Parts.Count != 0) styleChanged = true;
                        break;
                    case "'": case "\"": case "Tj": case "TJ":
                        capture(value.Start);
                        if (line == null) throw Invalid();
                        if (op == "'" || op == "\"") move(0, -state.Leading);
                        if (op == "\"")
                        {
                            if (operands.Count != 3) throw Invalid();
                            state.WordSpacing = operands[0].Real();
                            state.CharacterSpacing = operands[1].Real();
                        }
                        else if (operands.Count != 1) throw Invalid();
                        var origin = state.Canvas.Then(matrix);
                        origin.A *= state.Horizontal / 100;
                        bool supported = (!mapMarked || (cursorKnown && !state.ExternalGraphics)) &&
                            state.Supported && state.Font != null && state.Size >= 2 && state.Size <= 180 &&
                            Math.Abs(origin.B) < 0.00001 && Math.Abs(origin.C) < 0.00001 && origin.A > 0 && origin.D > 0;
                        var piece = operands[operands.Count - 1];
                        bool accepted = eligible && supported && !styleChanged &&
                            AddPart(line, state.Font, state.Size, origin, piece, op == "TJ", ref advance);
                        if (!accepted && independent)
                        {
                            finish();
                            begin();
                            accepted = eligible && supported &&
                                AddPart(line, state.Font, state.Size, origin, piece, op == "TJ", ref advance);
                        }
                        if (accepted && (planTags || mapMarked))
                        {
                            var part = line.Parts[line.Parts.Count - 1];
                            part.Start = operands[0].Start;
                            part.OperatorOffset = value.Start;
                            part.End = value.End;
                        }
                        eligible = accepted;
                        cursorKnown = accepted;
                        independent = false;
                        break;
                    case "Do":
                        capture(value.Start);
                        if (line != null) { eligible = false; independent = false; }
                        else if (mapMarked && scope != null && marked.Count == 0 && !state.ExternalGraphics &&
                            state.Supported && state.Horizontal == 100 && state.Leading == 0 && scope.FormSites.ContainsKey(value.Start))
                            FormPlacements.Add(value.Start, new FormPlacement { Name = operands[0], Canvas = state.Canvas });
                        else if (mapMarked && markedPaint.ContainsKey(value.Start) && !state.ExternalGraphics &&
                            xobjects != null && operands.Count == 1 && operands[0].Kind == "name")
                        {
                            var image = source.Dereference(xobjects.Get(operands[0].Text));
                            if (image != null && image.Get("OC") == null && image.Get("OPI") == null && ClassicPdf.Named(image.Get("Subtype"), "Image"))
                                AddTagFigure(state.Canvas, width, height, operands[0].Start, value.Start, value.End);
                        }
                        else if (planTags && marked.Count == 0 && xobjects != null && operands.Count == 1 && operands[0].Kind == "name")
                        {
                            Transform box;
                            var xobject = source.Dereference(xobjects.Get(operands[0].Text));
                            if (scope.FigureForms.TryGetValue(value.Start, out box))
                                AddTagFigure(state.Canvas.Then(box), width, height, operands[0].Start, value.Start, value.End, formFigure: true);
                            else if (xobject != null && ClassicPdf.Named(xobject.Get("Subtype"), "Image"))
                                AddTagFigure(state.Canvas, width, height, operands[0].Start, value.Start, value.End);
                            else if (scope.FormSites.ContainsKey(value.Start) && !state.ExternalGraphics && state.Supported &&
                                state.Horizontal == 100 && state.Leading == 0)
                                FormPlacements.Add(value.Start, new FormPlacement { Name = operands[0], Canvas = state.Canvas });
                        }
                        break;
                    case "gs": case "W": case "W*":
                        state.ExternalGraphics = true;
                        if (formClip.HasValue) foreignMarks = true;
                        if (line != null) { eligible = false; independent = false; }
                        break;
                    case "g": case "rg": case "k": case "G": case "RG": case "K":
                        if (line != null && line.Parts.Count != 0) styleChanged = true;
                        break;
                    default:
                        if (mapMarked && VectorPaint.Contains(op))
                        {
                            capture(value.Start);
                            vectorOffsets.Add(value.Start);
                        }
                        if (line != null) { eligible = false; independent = false; }
                        break;
                }
                operands.Clear();
            }
            if (line != null || graphics.Count != 0 || marked.Count != 0 || operands.Count != 0) throw Invalid();
        }

        private static readonly HashSet<string> VectorPaint = new HashSet<string> { "S", "s", "f", "F", "f*", "B", "B*", "b", "b*", "sh" };

        private static bool AddPart(Line line, TextEditFont font, double size, Transform origin, PdfValue operand, bool array, ref double advance)
        {
            var items = array ? (IEnumerable<PdfValue>)operand.Items : new[] { operand };
            if (items == null || line.Parts.Count >= 40) return false;
            var text = new StringBuilder();
            double length = 0;
            foreach (var item in items)
            {
                if (array && item.Kind == "number")
                {
                    double adjustment = item.Real();
                    double spacing = -adjustment / 1000;
                    if (Math.Abs(spacing) > 0.35) return false;
                    if (MarkedText.IsWordGap(adjustment)) text.Append(' ');
                    length += spacing * size;
                }
                else
                {
                    if (item.ByteString == null || item.ByteString.Length > 400) return false;
                    string decoded = font.Decode(item.ByteString);
                    if (decoded == null || decoded.Any(char.IsControl)) return false;
                    text.Append(decoded);
                    length += font.Advance(item.ByteString, size);
                }
            }
            double x = origin.X + advance * origin.A;
            double em = size * origin.D;
            if (line.Parts.Count == 0)
            {
                line.Font = font; line.Size = size; line.Scale = origin.A;
                line.FirstX = x; line.Baseline = origin.Y; line.Height = em;
            }
            else if (font != line.Font || size != line.Size || Math.Abs(origin.A - line.Scale) > 0.00001 ||
                Math.Abs(em - line.Height) > 0.001 || Math.Abs(origin.Y - line.Baseline) > 0.01 ||
                Math.Abs(x - line.EndX) > size * origin.A * 0.35) return false;
            if (line.Text.Length + text.Length > 200 || length < 0) return false;
            line.Parts.Add(new Part { Operand = operand, Array = array });
            line.Text.Append(text);
            line.EndX = x + length * origin.A;
            advance += length;
            return true;
        }

        private void AddIfOnPage(Line line, double width, double height)
        {
            if (formClip.HasValue)
            {
                var clip = formClip.Value;
                if (line.FirstX < clip.Left || line.EndX > clip.Right ||
                    line.Baseline - line.Height * .25 < clip.Top || line.Baseline + line.Height > clip.Bottom) return;
            }
            double x = line.FirstX - leftEdge, end = line.EndX - leftEdge, y = line.Baseline - bottomEdge;
            double left = Math.Max(0, x - line.Height * 0.13), right = Math.Min(width, end + line.Height * 0.15);
            double top = Math.Max(0, height - y - line.Height * 1.02), bottom = Math.Min(height, height - y + line.Height * 0.32);
            if (!(x >= 0 && end <= width && right > left && bottom > top && end > x)) return;
            line.Bounds = ViewBounds(left, top, right, bottom, width, height);
            lines.Add(line);
        }

        private RectangleF ViewBounds(double left, double top, double right, double bottom, double width, double height)
        {
            float x1 = (float)(left / width), x2 = (float)(right / width), y1 = (float)(top / height), y2 = (float)(bottom / height);
            switch (pageTurn)
            {
                case 90: return RectangleF.FromLTRB(1 - y2, x1, 1 - y1, x2);
                case 180: return RectangleF.FromLTRB(1 - x2, 1 - y2, 1 - x1, 1 - y1);
                case 270: return RectangleF.FromLTRB(y1, 1 - x2, y2, 1 - x1);
                default: return RectangleF.FromLTRB(x1, y1, x2, y2);
            }
        }

        private void AddTagFigure(Transform matrix, double width, double height, int start, int paint, int end, bool formFigure = false)
        {
            if (figures.Count >= 200) return;
            var xs = new[] { matrix.X, matrix.X + matrix.A, matrix.X + matrix.C, matrix.X + matrix.A + matrix.C };
            var ys = new[] { matrix.Y, matrix.Y + matrix.B, matrix.Y + matrix.D, matrix.Y + matrix.B + matrix.D };
            double x1 = xs.Min(), x2 = xs.Max(), y1 = ys.Min(), y2 = ys.Max();
            if (formClip.HasValue)
            {
                var clip = formClip.Value;
                x1 = Math.Max(x1, clip.Left); x2 = Math.Min(x2, clip.Right);
                y1 = Math.Max(y1, clip.Top); y2 = Math.Min(y2, clip.Bottom);
            }
            double left = Math.Max(0, x1 - leftEdge), right = Math.Min(width, x2 - leftEdge);
            double top = Math.Max(0, height - y2 + bottomEdge), bottom = Math.Min(height, height - y1 + bottomEdge);
            if (right > left && bottom > top)
                figures.Add(new TagPaint { Bounds = ViewBounds(left, top, right, bottom, width, height),
                    Start = start, End = end, Offsets = new[] { paint }, Image = true, FormFigure = formFigure });
        }

        private static InvalidDataException Invalid() { return new InvalidDataException("Unsupported page text operators."); }
    }
}
