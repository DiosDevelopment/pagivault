using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Pagivault.Windows
{
    internal static class Feasibility
    {
        private static void Require(bool condition, string error)
        {
            if (!condition) throw new InvalidDataException(error);
        }

        internal static byte[] Fixture()
        {
            const string content = "/Figure <</MCID 0>> BDC\n0 .4 .55 rg 45 195 110 65 re f\nEMC\n" +
                "/P <</MCID 1>> BDC\nBT /F1 18 Tf 0 g 45 145 Td (Pagivault fixture) Tj ET\nEMC\n";
            var objects = new[]
            {
                "<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 6 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 360] /StructParents 0 /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
                "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + content + "endstream",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                "<< /Type /StructTreeRoot /K 7 0 R /ParentTree 10 0 R /ParentTreeNextKey 1 /RoleMap << /Diagram /Figure >> >>",
                "<< /Type /StructElem /S /Document /P 6 0 R /K [8 0 R 9 0 R] /Pg 3 0 R >>",
                "<< /Type /StructElem /S /Diagram /P 7 0 R /K 0 >>",
                "<< /Type /StructElem /S /P /P 7 0 R /K << /Type /MCR /Pg 3 0 R /MCID 1 >> >>",
                "<< /Nums [0 [8 0 R 9 0 R]] >>",
                "<< /Title (Engineering fixture) /Author (Pagivault tests) >>"
            };
            return BuildClassic(objects);
        }

        internal static byte[] BuildClassic(string[] objects, int? infoObject = 11)
        {
            var data = new StringBuilder("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n");
            var offsets = new int[objects.Length];
            for (int i = 0; i < objects.Length; i++)
            {
                offsets[i] = data.Length;
                data.AppendFormat(CultureInfo.InvariantCulture, "{0} 0 obj\n{1}\nendobj\n", i + 1, objects[i]);
            }
            int xref = data.Length;
            data.AppendFormat(CultureInfo.InvariantCulture, "xref\n0 {0}\n0000000000 65535 f \n", objects.Length + 1);
            foreach (var offset in offsets)
                data.AppendFormat(CultureInfo.InvariantCulture, "{0:D10} 00000 n \n", offset);
            string info = infoObject.HasValue ? " /Info " + infoObject.Value.ToString(CultureInfo.InvariantCulture) + " 0 R" : "";
            data.AppendFormat(CultureInfo.InvariantCulture, "trailer\n<< /Size {0} /Root 1 0 R{2} >>\nstartxref\n{1}\n%%EOF\n",
                objects.Length + 1, xref, info);
            return PdfSyntax.Bytes.GetBytes(data.ToString());
        }

        internal static async Task Run(string directory)
        {
            if (Directory.Exists(directory) || File.Exists(directory))
                throw new IOException("Choose a new directory for the gate artifacts.");
            Directory.CreateDirectory(directory);
            var input = Path.Combine(directory, "original.pdf");
            var output = Path.Combine(directory, "edited.pdf");
            var bytes = Fixture();
            using (var file = new FileStream(input, FileMode.CreateNew, FileAccess.Write))
                file.Write(bytes, 0, bytes.Length);
            var pdf = new ClassicPdf(bytes);
            var figure = PdfEdits.Flatten(pdf.Tags).Single(tag => tag.Role == "Figure");
            Require(figure.Mcid == 0 && figure.Page == 0, "Figure could not be associated with its page through the ParentTree.");
            Require(pdf.Pages.Count == 1 && pdf.Tags.Single().Children.Count == 2, "Fixture structure differs from expected values.");
            Require(pdf.Catalog.Get("Lang") == null && figure.Dictionary.Get("Alt") == null, "Fixture must start with missing language and figure description.");
            using (var renderer = await WindowsRenderer.Open(bytes))
            using (var raster = await renderer.Render(0, 1))
            {
                var bounds = PageMapping.Find(pdf, figure, raster.Size);
                Require(raster.Width == 400 && raster.Height == 480, "Unexpected Windows renderer raster size.");
                Require(bounds.HasValue && Math.Abs(bounds.Value.X - 60) < 0.01 && Math.Abs(bounds.Value.Y - 133.333) < 0.01 &&
                    Math.Abs(bounds.Value.Width - 146.667) < 0.01 && Math.Abs(bounds.Value.Height - 86.667) < 0.01,
                    "Figure mapping does not match the fixture's known rectangle.");
                var color = raster.GetPixel(120, 170);
                Require(color.R < 20 && color.G > 75 && color.G < 135 && color.B > 110 && color.B < 175,
                    "No rendered teal figure at the expected position.");
                raster.Save(Path.Combine(directory, "page.png"), ImageFormat.Png);
                using (var graphics = Graphics.FromImage(raster))
                using (var border = new Pen(Color.Turquoise, 3))
                    graphics.DrawRectangle(border, bounds.Value.X, bounds.Value.Y, bounds.Value.Width, bounds.Value.Height);
                raster.Save(Path.Combine(directory, "highlight.png"), ImageFormat.Png);
                var edits = new PdfEdits(pdf);
                edits.FigureAlt(figure, "Solid teal rectangle");
                edits.Language("en-US");
                edits.Move(figure, 1);
                await edits.Save(output, renderer);
                try
                {
                    await edits.Save(input, renderer);
                    throw new InvalidDataException("Save As replaced an existing input.");
                }
                catch (IOException error)
                {
                    if (error.Message != "Choose a new destination filename.") throw;
                }
            }
            var exported = ClassicPdf.ReadFile(output);
            Require(bytes.SequenceEqual(ClassicPdf.ReadFile(input)) && bytes.SequenceEqual(exported.Take(bytes.Length)),
                "Original bytes changed or are not preserved as the exact prefix.");
            var copy = new ClassicPdf(exported);
            var ordered = copy.Tags.Single().Children;
            Require(copy.Catalog.Get("Lang").Text == "en-US" && ordered[0].Role == "P" &&
                ordered[1].Dictionary.Get("Alt").Text == "Solid teal rectangle" && ordered[1].Mcid == 0,
                "Persisted edit state differs from the expected state.");
            var invalid = new ClassicPdf(Replace(bytes, "/StructParents 0", "/StructParents 1"));
            Require(PdfEdits.Flatten(invalid.Tags).Single(tag => tag.Role == "Figure").Mcid == -1,
                "An unowned MCID was accepted.");
            var unsupported = new ClassicPdf(Replace(bytes, " re f\n", " zz f\n"));
            var unsupportedTag = PdfEdits.Flatten(unsupported.Tags).Single(tag => tag.Role == "Figure");
            Require(!PageMapping.Find(unsupported, unsupportedTag, new Size(400, 480)).HasValue,
                "An unknown painting operator was mapped.");
            using (var sha = SHA256.Create())
                File.WriteAllText(Path.Combine(directory, "result.txt"),
                    "Windows PDF feasibility gate passed.\r\n" +
                    "One PDF page, one verified rectangle overlay, three persisted edits.\r\n" +
                    "Original PDF SHA-256: " + BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant() + "\r\n" +
                    "Source bytes preserved as output prefix. Page raster unchanged.\r\n");
        }

        private static byte[] Replace(byte[] bytes, string before, string after)
        {
            Require(before.Length == after.Length, "Negative fixtures must preserve the cross-reference offsets.");
            return PdfSyntax.Bytes.GetBytes(PdfSyntax.Bytes.GetString(bytes).Replace(before, after));
        }
    }
}
