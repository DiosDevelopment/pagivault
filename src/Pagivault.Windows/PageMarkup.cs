using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Pagivault.Windows
{
    internal sealed class PageMarkup
    {
        private const double FontSize = 12;
        private readonly ClassicPdf source;
        private readonly int index;
        private readonly PdfValue reference, page, resources, xobjects;
        private readonly string[] contents;
        private readonly string name;
        private readonly double width, height;
        private readonly string matrix;
        private readonly List<RectangleF> bounds = new List<RectangleF>();
        private readonly StringBuilder drawing = new StringBuilder();

        internal PageMarkup(ClassicPdf source, int index)
        {
            this.source = source;
            this.index = index;
            if (index < 0 || index >= source.Pages.Count) throw new InvalidDataException("Choose an existing page.");
            reference = source.Pages[index];
            page = source.Resolve(reference);
            PdfValue media = null, crop = null, rotation = null;
            for (var node = page; node != null; node = source.Dereference(node.Get("Parent")))
            {
                var unit = source.Dereference(node.Get("UserUnit"));
                if (unit != null && unit.Real() != 1)
                    throw new InvalidDataException("Page markup requires standard PDF page units.");
                if (crop == null) crop = source.Dereference(node.Get("CropBox"));
                if (rotation == null) rotation = source.Dereference(node.Get("Rotate"));
                if (media == null) media = source.Dereference(node.Get("MediaBox"));
                if (resources == null) resources = source.Dereference(node.Get("Resources"));
            }
            if (media == null || media.Items == null || media.Items.Count != 4 ||
                (crop != null && (crop.Items == null || crop.Items.Count != 4)))
                throw new InvalidDataException("Page markup requires a valid PDF page box.");
            var box = media.Items.Select(item => item.Real()).ToArray();
            if (crop != null)
            {
                box[0] = Math.Max(box[0], crop.Items[0].Real());
                box[1] = Math.Max(box[1], crop.Items[1].Real());
                box[2] = Math.Min(box[2], crop.Items[2].Real());
                box[3] = Math.Min(box[3], crop.Items[3].Real());
            }
            int turn = rotation == null ? 0 : (rotation.Integer() % 360 + 360) % 360;
            double[] transform;
            switch (turn)
            {
                case 0: transform = new[] { 1d, 0, 0, 1, box[0], box[1] }; break;
                case 90: transform = new[] { 0d, 1, -1, 0, box[2], box[1] }; break;
                case 180: transform = new[] { -1d, 0, 0, -1, box[2], box[3] }; break;
                case 270: transform = new[] { 0d, -1, 1, 0, box[0], box[3] }; break;
                default: throw new InvalidDataException("Page markup requires a right-angle PDF page rotation.");
            }
            bool sideways = turn == 90 || turn == 270;
            width = sideways ? box[3] - box[1] : box[2] - box[0];
            height = sideways ? box[2] - box[0] : box[3] - box[1];
            matrix = string.Join(" ", transform.Select(item => item.ToString("0.######", CultureInfo.InvariantCulture)));
            if (!(width > 0 && width <= 14400 && height > 0 && height <= 14400))
                throw new InvalidDataException("Page markup requires a supported page size.");
            resources = resources ?? EmptyDictionary();
            xobjects = source.Dereference(resources.Get("XObject")) ?? EmptyDictionary();
            if (resources.Entries == null || xobjects.Entries == null)
                throw new InvalidDataException("Unsupported page resource dictionary.");
            name = "PagivaultMarkup";
            for (int suffix = 2; xobjects.Get(name) != null; suffix++) name = "PagivaultMarkup" + suffix.ToString(CultureInfo.InvariantCulture);
            var original = page.Get("Contents");
            if (original == null) contents = new string[0];
            else
            {
                var streams = source.ContentReferences(original);
                if (streams.Length > 62 || streams.Any(stream => stream.Kind != "reference"))
                    throw new InvalidDataException("Unsupported page content stream layout for markup.");
                contents = streams.Select(source.Raw).ToArray();
                if (contents.Length > 0) CheckGraphicsState(source.PageContent(index));
            }
        }

        internal void Add(WorkerEdit edit)
        {
            if (!(edit.X >= 0 && edit.X < 1 && edit.Y >= 0 && edit.Y < 1))
                throw new InvalidDataException("Place the mark inside the page.");
            double x = edit.X * width, top = edit.Y * height;
            double w, h;
            if (edit.Kind == "ocr-replace" || edit.Kind == "region-replace")
            {
                w = Math.Min(edit.Width * width, width - x);
                h = Math.Min(edit.Height * height, height - top);
                if (!(edit.Width > 0 && edit.Height > 0 && edit.X + edit.Width <= 1.000001 && edit.Y + edit.Height <= 1.000001 &&
                    w >= 1 && h >= 1 && edit.PaperColor >= 0 && edit.PaperColor <= 0xffffff))
                    throw new InvalidDataException("The replacement text region is outside the PDF page.");
                AddScanReplacement(edit, x, height - top - h, w, h);
            }
            else if (edit.Kind == "box")
            {
                w = edit.Width * width;
                h = edit.Height * height;
                if (!(w >= 3 && h >= 3 && x >= 1 && top >= 1 && x + w <= width - 1 && top + h <= height - 1))
                    throw new InvalidDataException("Draw a box at least 3 points across and clear of the page edges.");
                drawing.AppendFormat(CultureInfo.InvariantCulture, "0.06 0.44 0.40 RG 1.5 w {0:0.###} {1:0.###} {2:0.###} {3:0.###} re S\n",
                    x, height - top - h, w, h);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(edit.Value) || edit.Value.Length > 120 || edit.Value.Any(ch => ch < 32 || ch > 126))
                    throw new InvalidDataException("Enter a single line of 1–120 printable ASCII characters.");
                w = edit.Value.Length * FontSize * 0.6;
                h = FontSize + 3;
                if (x + w + 1 > width || top + h > height)
                    throw new InvalidDataException("The note does not fit on the page. Choose a position with more room.");
                string hex = BitConverter.ToString(Encoding.ASCII.GetBytes(edit.Value)).Replace("-", "");
                drawing.AppendFormat(CultureInfo.InvariantCulture,
                    "BT /PVNote 12 Tf 0.13 0.19 0.44 rg 1 0 0 1 {0:0.###} {1:0.###} Tm <{2}> Tj ET\n",
                    x, height - top - FontSize, hex);
            }
            bounds.Add(new RectangleF((float)(x / width), (float)(top / height), (float)(w / width), (float)(h / height)));
        }

        private void AddScanReplacement(WorkerEdit edit, double x, double y, double width, double height)
        {
            bool manual = edit.Kind == "region-replace";
            if (edit.Value == null || edit.Value.Length > (manual ? 4000 : 200))
                throw new InvalidDataException(manual ? "Enter up to 4,000 characters." : "Enter a single line of up to 200 characters.");
            var lines = edit.Value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            if (lines.Length > (manual ? 24 : 1) || lines.Any(line => line.Any(char.IsControl)))
                throw new InvalidDataException(manual ? "Enter up to 24 lines of printable text." : "Enter a single line of printable text.");
            byte[][] encoded;
            try
            {
                var encoding = Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                encoded = lines.Select(encoding.GetBytes).ToArray();
            }
            catch (EncoderFallbackException)
            {
                throw new InvalidDataException("The scanned text editor supports English and Windows-1252 punctuation.");
            }
            int red = (edit.PaperColor >> 16) & 255, green = (edit.PaperColor >> 8) & 255, blue = edit.PaperColor & 255;
            drawing.AppendFormat(CultureInfo.InvariantCulture,
                "q {0:0.###} {1:0.###} {2:0.###} {3:0.###} re W n {4:0.###} {5:0.###} {6:0.###} rg {0:0.###} {1:0.###} {2:0.###} {3:0.###} re f\n",
                x, y, width, height, red / 255d, green / 255d, blue / 255d);
            double row = height / lines.Length;
            if (manual && row < 3) throw new InvalidDataException("Choose a taller area or enter fewer lines.");
            double font = row * .89, pad = Math.Min(row * .08, width * .06);
            string color = red * .21 + green * .72 + blue * .07 < 128 ? "1" : "0.06";
            for (int i = 0; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                var text = encoded[i];
                double scale = Math.Min(100, (width - 2 * pad) * 100 / (font * Math.Max(1, text.Length) * .6));
                drawing.AppendFormat(CultureInfo.InvariantCulture,
                    "BT /PVScan {0:0.###} Tf {1:0.###} Tz {2} g 1 0 0 1 {3:0.###} {4:0.###} Tm <{5}> Tj ET\n",
                    font, scale, color, x + pad, y + height - row * (i + .78), BitConverter.ToString(text).Replace("-", ""));
            }
            drawing.Append("Q\n");
        }

        internal IEnumerable<RectangleF> ChangedBounds { get { return bounds; } }

        internal void CheckScan(SizeF renderedSize)
        {
            if (page.Get("Annots") != null || contents.Length == 0 ||
                Math.Abs(renderedSize.Width * .75 - width) > 1 || Math.Abs(renderedSize.Height * .75 - height) > 1)
                throw new InvalidDataException("Searchable OCR requires a supported scan page without annotations.");
            var syntax = source.PageContent(index);
            var operands = new List<PdfValue>();
            bool hasImage = false;
            while (syntax.Skip())
            {
                var token = syntax.Read();
                if (token.Kind != "keyword")
                {
                    operands.Add(token);
                    if (operands.Count > 6) throw UnsupportedScan();
                    continue;
                }
                switch (token.Text)
                {
                    case "q": case "Q":
                        if (operands.Count != 0) throw UnsupportedScan();
                        break;
                    case "cm":
                        if (operands.Count != 6 || operands.Any(value => value.Kind != "number")) throw UnsupportedScan();
                        break;
                    case "BI":
                        if (operands.Count != 0) throw UnsupportedScan();
                        syntax.ReadInlineImage(source, resources);
                        hasImage = true;
                        break;
                    case "Do":
                        if (operands.Count != 1 || operands[0].Kind != "name") throw UnsupportedScan();
                        var image = source.Dereference(xobjects.Get(operands[0].Text));
                        if (image == null || !ClassicPdf.Named(image.Get("Subtype"), "Image") || image.Get("OC") != null)
                            throw UnsupportedScan();
                        hasImage = true;
                        break;
                    default: throw UnsupportedScan();
                }
                operands.Clear();
            }
            if (!hasImage || operands.Count != 0) throw UnsupportedScan();
        }

        private static InvalidDataException UnsupportedScan()
        {
            return new InvalidDataException("Searchable OCR requires image-only page content. Existing text or unsupported drawing operators were found.");
        }

        internal Action<ClassicPdf> WriteSearchable(IDictionary<int, string> changes, ref int next, TextArea[] lines)
        {
            if (next < 1 || next > 999997) throw new InvalidDataException("The PDF has no supported object numbers for searchable OCR.");
            var fonts = source.Dereference(resources.Get("Font")) ?? EmptyDictionary();
            if (fonts.Entries == null) throw new InvalidDataException("Unsupported PDF font resource dictionary.");
            string font = "PagivaultOCR";
            for (int suffix = 2; fonts.Get(font) != null; suffix++) font = "PagivaultOCR" + suffix.ToString(CultureInfo.InvariantCulture);
            var graphics = new StringBuilder("n Q\nq ").Append(matrix).Append(" cm\n");
            var encoding = Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var extended = new SortedSet<byte>();
            foreach (var line in lines)
            {
                var text = line.Text.Trim();
                if (text.Any(char.IsControl)) throw new InvalidDataException("Recognized text contains unsupported control characters.");
                byte[] bytes;
                try { bytes = encoding.GetBytes(text); }
                catch (EncoderFallbackException)
                {
                    throw new InvalidDataException("The searchable English PDF font cannot encode some of the recognized text.");
                }
                extended.UnionWith(bytes.Where(code => code > 126));
                double lineHeight = line.Height * height, fontSize = lineHeight / .75;
                double scale = 100 * line.Width * width / (bytes.Length * fontSize * .6);
                double baseline = (1 - line.Y - line.Height) * height + lineHeight * .22;
                graphics.AppendFormat(CultureInfo.InvariantCulture,
                    "BT /{0} {1:0.######} Tf 3 Tr {2:0.######} Tz 1 0 0 1 {3:0.######} {4:0.######} Tm <{5}> Tj ET\n",
                    font, fontSize, scale, line.X * width, baseline, BitConverter.ToString(bytes).Replace("-", ""));
            }
            graphics.Append("Q\n");
            if (graphics.Length > 262144) throw new InvalidDataException("The page's searchable text exceeds the drawing budget.");
            int prefixNumber = next++, layerNumber = next++, mapNumber = next++;
            changes.Add(prefixNumber, Stream("q\n"));
            changes.Add(layerNumber, Stream(graphics.ToString()));
            changes.Add(mapNumber, Stream(SearchableFontMap(extended, encoding)));
            var updatedFonts = source.Replace(fonts, font,
                "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding /ToUnicode " + Reference(mapNumber) + " >>");
            var updatedResources = source.Replace(resources, "Font", updatedFonts);
            var updatedContents = new[] { Reference(prefixNumber) }.Concat(contents).Concat(new[] { Reference(layerNumber) }).ToArray();
            changes[reference.Number] = ReplacePageContents(updatedResources, updatedContents);
            var expectedText = string.Join("\n", lines.Select(line => line.Text.Trim()));
            return saved =>
            {
                CheckSavedPage(saved, updatedResources, updatedContents);
                if (MarkedText.ReadUntaggedPage(saved, index) != expectedText)
                    throw new InvalidDataException("The searchable PDF text did not survive reopening.");
            };
        }

        private static string SearchableFontMap(SortedSet<byte> extended, Encoding encoding)
        {
            var map = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n" +
                "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
                "/CMapName /PagivaultOCR def\n/CMapType 2 def\n" +
                "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n" +
                "1 beginbfrange\n<20> <7E> <0020>\nendbfrange\n");
            var codes = extended.ToArray();
            for (int start = 0; start < codes.Length; start += 100)
            {
                int count = Math.Min(100, codes.Length - start);
                map.Append(count.ToString(CultureInfo.InvariantCulture)).Append(" beginbfchar\n");
                foreach (byte code in codes.Skip(start).Take(count))
                {
                    var character = encoding.GetString(new[] { code })[0];
                    map.AppendFormat(CultureInfo.InvariantCulture, "<{0:X2}> <{1:X4}>\n", code, (int)character);
                }
                map.Append("endbfchar\n");
            }
            return map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString();
        }

        internal Action<ClassicPdf> Write(IDictionary<int, string> changes, ref int next, string textStream)
        {
            if (next < 1 || next > 999998) throw new InvalidDataException("The PDF has no supported object numbers for page markup.");
            int formNumber = next++, prefixNumber = next++, suffixNumber = next++;
            string formReference = Reference(formNumber);
            string prefix = Reference(prefixNumber), suffix = Reference(suffixNumber);
            string graphics = drawing.ToString();
            if (graphics.Length > 262144) throw new InvalidDataException("The page's visible edits exceed the drawing budget.");
            string form = string.Format(CultureInfo.InvariantCulture,
                " /Type /XObject /Subtype /Form /BBox [0 0 {0:0.######} {1:0.######}] /Matrix [{2}] " +
                "/Resources << /Font << /PVNote << /Type /Font /Subtype /Type1 /BaseFont /Courier >> " +
                "/PVScan << /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >> >> >>",
                width, height, matrix);
            changes.Add(formNumber, Stream(graphics, form));
            changes.Add(prefixNumber, Stream("q\n"));
            changes.Add(suffixNumber, Stream("n Q\n/Artifact BMC /" + name + " Do EMC\n"));
            string updatedObjects = source.Replace(xobjects, name, formReference);
            string updatedResources = source.Replace(resources, "XObject", updatedObjects);
            var updatedContents = new[] { prefix }.Concat(textStream == null ? contents : new[] { textStream }).Concat(new[] { suffix }).ToArray();
            changes[reference.Number] = ReplacePageContents(updatedResources, updatedContents);
            return saved =>
            {
                CheckSavedPage(saved, updatedResources, updatedContents);
                if (!saved.DecodedStream(ClassicPdf.Reference(formNumber, 0), 262144).SequenceEqual(PdfSyntax.Bytes.GetBytes(graphics)))
                    throw new InvalidDataException("Page markup did not survive reopening with the original content streams.");
            };
        }

        private string ReplacePageContents(string updatedResources, string[] updatedContents)
        {
            byte[] dictionary = PdfSyntax.Bytes.GetBytes(source.Replace(page, "Resources", updatedResources));
            return source.Replace(new PdfSyntax(dictionary, 0, dictionary.Length).Read(), "Contents", "[" + string.Join(" ", updatedContents) + "]");
        }

        private void CheckSavedPage(ClassicPdf saved, string resources, string[] contents)
        {
            var reopenedPage = saved.Resolve(saved.Pages[index]);
            var savedContents = reopenedPage.Get("Contents");
            var savedResources = reopenedPage.Get("Resources");
            if (savedContents == null || savedContents.Items == null || !savedContents.Items.Select(saved.Raw).SequenceEqual(contents) ||
                savedResources == null || saved.Raw(savedResources) != resources)
                throw new InvalidDataException("Page resources or original content stream references changed during export.");
        }

        internal static void VerifyRaster(Bitmap before, Bitmap after, IEnumerable<RectangleF> allowed)
        {
            if (before.Size != after.Size) throw new InvalidDataException("Page dimensions changed during export.");
            var areas = allowed.Select(box => Rectangle.Inflate(Rectangle.Ceiling(new RectangleF(box.X * before.Width,
                box.Y * before.Height, box.Width * before.Width, box.Height * before.Height)), 4, 4)).ToArray();
            var seen = new bool[areas.Length];
            var frame = new Rectangle(Point.Empty, before.Size);
            var left = before.LockBits(frame, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var right = after.LockBits(frame, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int[] previous = new int[frame.Width], current = new int[frame.Width];
                    for (int y = 0; y < frame.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(left.Scan0, y * left.Stride), previous, 0, frame.Width);
                        Marshal.Copy(IntPtr.Add(right.Scan0, y * right.Stride), current, 0, frame.Width);
                        for (int x = 0; x < frame.Width; x++)
                        {
                            if (previous[x] == current[x]) continue;
                            bool expected = false;
                            for (int i = 0; i < areas.Length; i++)
                                if (areas[i].Contains(x, y)) expected = seen[i] = true;
                            if (!expected) throw new InvalidDataException("Page pixels changed outside the requested edits.");
                        }
                    }
                }
                finally { after.UnlockBits(right); }
            }
            finally { before.UnlockBits(left); }
            if (seen.Any(value => !value)) throw new InvalidDataException("A requested visual edit produced no visible change.");
        }

        private void CheckGraphicsState(PdfSyntax syntax)
        {
            if (syntax == null) throw new InvalidDataException("The original page content is outside the markup parser's bounds.");
            int stack = 0, marks = 0;
            bool text = false;
            while (syntax.Skip())
            {
                var token = syntax.Read();
                if (token.Kind != "keyword") continue;
                switch (token.Text)
                {
                    case "q": stack++; break;
                    case "Q": stack--; break;
                    case "BMC": case "BDC": marks++; break;
                    case "EMC": marks--; break;
                    case "BT": if (text) throw UnsupportedGraphics(); text = true; break;
                    case "ET": if (!text) throw UnsupportedGraphics(); text = false; break;
                    case "BI":
                        if (text) throw UnsupportedGraphics();
                        syntax.ReadInlineImage(source, resources);
                        break;
                    case "ID": case "EI": throw UnsupportedGraphics();
                }
                if (stack < 0 || stack > 48 || marks < 0 || marks > 48) throw UnsupportedGraphics();
            }
            if (stack != 0 || marks != 0 || text) throw UnsupportedGraphics();
        }

        private static InvalidDataException UnsupportedGraphics()
        {
            return new InvalidDataException("The page uses invalid or unbalanced graphics operators. Markup was refused.");
        }

        private static PdfValue EmptyDictionary()
        {
            return new PdfSyntax(PdfSyntax.Bytes.GetBytes("<<>>"), 0, 4).Read();
        }

        private static string Reference(int number) { return number.ToString(CultureInfo.InvariantCulture) + " 0 R"; }

        private static string Stream(string content, string fields = "")
        {
            return "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + fields + " >>\nstream\n" + content + "endstream";
        }
    }
}
