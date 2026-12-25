using System;
using System.Collections.Generic;
using System.IO;

namespace Pagivault.Windows
{
    internal struct PdfTransform
    {
        internal double A, B, C, D, X, Y;
        internal static PdfTransform Identity { get { return new PdfTransform { A = 1, D = 1 }; } }
        internal PdfTransform Then(PdfTransform inner)
        {
            return new PdfTransform { A = A * inner.A + C * inner.B, B = B * inner.A + D * inner.B,
                C = A * inner.C + C * inner.D, D = B * inner.C + D * inner.D,
                X = A * inner.X + C * inner.Y + X, Y = B * inner.X + D * inner.Y + Y };
        }
    }

    internal sealed class PdfImagePlacement
    {
        public string Image { get; set; }
        public string Scope { get; set; }
        public int Offset { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double WidthInches { get; set; }
        public double HeightInches { get; set; }
        public double DpiX { get; set; }
        public double DpiY { get; set; }
    }

    internal sealed class PdfImageDpiReport
    {
        public int Page { get; set; }
        public bool Complete { get; set; }
        public List<PdfImagePlacement> Images { get; set; }
        public string Notice { get; set; }
    }

    internal sealed class PdfImageDpi
    {
        private readonly ClassicPdf pdf;
        private readonly PdfImageDpiReport report;
        private readonly HashSet<string> forms = new HashSet<string>(StringComparer.Ordinal);
        private readonly double inchesPerUnit;
        private int remaining = 8 * 1024 * 1024;

        private PdfImageDpi(ClassicPdf pdf, PdfImageDpiReport report, double inchesPerUnit)
        { this.pdf = pdf; this.report = report; this.inchesPerUnit = inchesPerUnit; }

        internal static PdfImageDpiReport Inspect(ClassicPdf pdf, int page)
        {
            if (page < 0 || page >= pdf.Pages.Count) throw new InvalidDataException("Choose an existing page.");
            var result = new PdfImageDpiReport { Page = page + 1, Complete = true, Images = new List<PdfImagePlacement>() };
            try
            {
                var reference = pdf.Pages[page];
                var dictionary = pdf.Resolve(reference);
                var unit = pdf.Dereference(dictionary.Get("UserUnit"));
                double units = unit == null ? 1 : unit.Real();
                if (!(units > 0 && units <= 75000)) throw new InvalidDataException("Invalid page user-space scale.");
                var contents = pdf.Dereference(dictionary.Get("Contents"));
                if (contents == null || contents.Kind == "null" || contents.Items != null && contents.Items.Count == 0) return result;
                var bytes = pdf.PageContentBytes(page);
                if (bytes == null) throw new InvalidDataException("The page contents exceed the image inspection scope.");
                var scan = new PdfImageDpi(pdf, result, units / 72d);
                scan.Scan(bytes, pdf.InheritedPageResources(page), PdfTransform.Identity, DocumentAnalysis.ObjectLabel(reference));
            }
            catch (InvalidDataException error) { result.Complete = false; result.Notice = error.Message; }
            return result;
        }

        private void Scan(byte[] bytes, PdfValue resources, PdfTransform transform, string scope)
        {
            remaining -= bytes.Length;
            if (remaining < 0) throw new InvalidDataException("Image placement inspection exceeds the content budget.");
            var lexer = new PdfSyntax(bytes, 0, bytes.Length);
            var stack = new Stack<PdfTransform>();
            var operands = new List<PdfValue>();
            while (lexer.Skip())
            {
                var token = lexer.Read();
                if (token.Kind != "keyword")
                {
                    operands.Add(token);
                    if (operands.Count > 32) throw Invalid();
                    continue;
                }
                switch (token.Text)
                {
                    case "q":
                        if (operands.Count != 0 || stack.Count == 48) throw Invalid();
                        stack.Push(transform);
                        break;
                    case "Q":
                        if (operands.Count != 0 || stack.Count == 0) throw Invalid();
                        transform = stack.Pop();
                        break;
                    case "cm": transform = transform.Then(Matrix(operands)); break;
                    case "BI":
                        if (operands.Count != 0) throw Invalid();
                        Add(lexer.ReadInlineImage(pdf, resources), transform, "Inline image", scope, token.Start);
                        break;
                    case "Do":
                        if (operands.Count != 1 || operands[0].Kind != "name") throw Invalid();
                        ScanObject(operands[0].Text, resources, transform, scope, token.Start);
                        break;
                    case "ID": case "EI": throw Invalid();
                }
                operands.Clear();
            }
            if (stack.Count != 0 || operands.Count != 0) throw Invalid();
        }

        private void ScanObject(string name, PdfValue resources, PdfTransform transform, string scope, int offset)
        {
            var objects = resources == null ? null : pdf.Dereference(resources.Get("XObject"));
            var reference = objects == null ? null : objects.Get(name);
            if (reference == null || reference.Kind != "reference") throw Invalid();
            var node = pdf.Resolve(reference);
            string label = DocumentAnalysis.ObjectLabel(reference);
            if (ClassicPdf.Named(node.Get("Subtype"), "Image")) { Add(node, transform, label, scope, offset); return; }
            if (!ClassicPdf.Named(node.Get("Subtype"), "Form") || node.Get("Ref") != null || forms.Count == 16 || !forms.Add(label))
                throw Invalid();
            var matrix = pdf.Dereference(node.Get("Matrix"));
            if (matrix != null) transform = transform.Then(Matrix(matrix.Items));
            var inner = pdf.Dereference(node.Get("Resources")) ?? resources;
            var bytes = pdf.DecodedStream(reference, Math.Min(remaining, 1024 * 1024));
            Scan(bytes, inner, transform, label);
            forms.Remove(label);
        }

        private void Add(PdfValue image, PdfTransform transform, string label, string scope, int offset)
        {
            var w = pdf.Dereference(image.Get("Width"));
            var h = pdf.Dereference(image.Get("Height"));
            int width = w == null ? 0 : w.Integer(), height = h == null ? 0 : h.Integer();
            double x = Math.Sqrt(transform.A * transform.A + transform.B * transform.B) * inchesPerUnit;
            double y = Math.Sqrt(transform.C * transform.C + transform.D * transform.D) * inchesPerUnit;
            double determinant = transform.A * transform.D - transform.B * transform.C;
            if (report.Images.Count >= 512 || width <= 0 || height <= 0 ||
                !(x > 0 && x < 1e12 && y > 0 && y < 1e12) || determinant == 0 || double.IsInfinity(determinant) || double.IsNaN(determinant) ||
                double.IsInfinity(width / x) || double.IsInfinity(height / y)) throw Invalid();
            report.Images.Add(new PdfImagePlacement { Image = label, Scope = scope, Offset = offset, Width = width, Height = height,
                WidthInches = x, HeightInches = y, DpiX = width / x, DpiY = height / y });
        }

        private static PdfTransform Matrix(IList<PdfValue> values)
        {
            if (values == null || values.Count != 6) throw Invalid();
            return new PdfTransform { A = values[0].Real(), B = values[1].Real(), C = values[2].Real(),
                D = values[3].Real(), X = values[4].Real(), Y = values[5].Real() };
        }

        private static InvalidDataException Invalid()
        { return new InvalidDataException("A PDF operator, image placement or resource could not be resolved safely."); }
    }
}
