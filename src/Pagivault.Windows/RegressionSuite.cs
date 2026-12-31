using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace Pagivault.Windows
{
    internal static class RegressionSuite
    {
        private static void Require(bool ok, string error)
        {
            if (!ok) throw new InvalidDataException(error);
        }

        internal static async Task Run(string output)
        {
            if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Choose a new directory for the regression artifacts.");
            Directory.CreateDirectory(output);
            await Feasibility.Run(Path.Combine(output, "classic"));
            await TestModern(output);
            BuildObjectIndexFixture(output);
            TestAnalysis(output);
            await TestRepair(output);
            await TestMarkupAndFormats(output);
            await TestDirectText(output);
            await TestUntaggedPageText(output);
            await TestStandardFontText(output);
            await TestAutoTags(output);
            await TestInlineImages(output);
            await TestImageFormTags(output);
            await TestNativeFormTags(output);
            await TestAutoTagOrder(output);
            await TestAutoTagRoles(output);
            await TestAutoTagGeometry(output);
            await TestTaggedPageOrder(output);
            await TestStandardTagRoles(output);
            await TestBranchMoves(output);
            await TestSectionSplitMerge(output);
            await TestDocumentReadingOrder(output);
            await TestSpeechPreview(output);
            await TestPublicationTools(output);
            await TestViewingFallback(output);
            Console.WriteLine("Standalone checks passed: classic and compressed PDF workflows, page markup, five export formats, reporting, local classification, and EOF repair.");
        }

        private static void BuildObjectIndexFixture(string output)
        {
            var original = new ClassicPdf(ClassicPdf.ReadFile(Path.Combine(output, "classic", "original.pdf")));
            var changes = Enumerable.Range(20, 101).ToDictionary(number => number, number => "null");
            changes[120] = "(" + new string('A', 17000) + ")";
            File.WriteAllBytes(Path.Combine(output, "object-index.pdf"), original.Incremental(changes));
        }

        private static async Task TestUntaggedPageText(string output)
        {
            const string content = "BT /Body 16 Tf 80 Tz 20 TL 1 0 0 1 40 240 Tm (First untagged line) Tj " +
                "T* (Second line visible) Tj (Third line) ' ET\n";
            var widths = string.Join(" ", Enumerable.Repeat("600", 95));
            var bytes = Feasibility.BuildClassic(new[] {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /CropBox [0 0 300 300] /Contents 7 0 R /Resources << /Font << /Body 5 0 R >> >> >>",
                "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + content + "endstream",
                "<< /Type /Font /Subtype /TrueType /BaseFont /ArialMT /Encoding /WinAnsiEncoding /FirstChar 32 /LastChar 126 " +
                "/Widths [" + widths + "] /FontDescriptor 6 0 R >>",
                "<< /Type /FontDescriptor /FontName /ArialMT /Flags 32 /FontBBox [-665 -325 2000 1040] " +
                "/ItalicAngle 0 /Ascent 905 /Descent -211 /CapHeight 716 /StemV 85 >>",
                "[4 0 R]", "null", "null", "null", "<< /Title (Untagged multiline TrueType fixture) >>"
            });
            File.WriteAllBytes(Path.Combine(output, "untagged-text.pdf"), bytes);
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(bytes, token);
            var frame = await document.Display(0, 1, 0, token);
            using (frame.Image)
                Require(document.Snapshot.Tags.Length == 0 && frame.TextAreas.Select(item => item.Text).SequenceEqual(
                    new[] { "First untagged line", "Second line visible", "Third line" }) &&
                    frame.TextAreas[0].Y < frame.TextAreas[1].Y && frame.TextAreas[1].Y < frame.TextAreas[2].Y,
                    "A single untagged text object must expose all three independently positioned lines.");
            var draft = await document.Apply(new WorkerEdit { Kind = "replace-text", Page = 0, Number = frame.TextAreas[1].Id,
                Value = "Edited line" }, token, 0);
            using (draft.Image)
                Require(draft.TextAreas.Select(item => item.Text).SequenceEqual(
                    new[] { "First untagged line", "Edited line", "Third line" }), "Editing one untagged line affected the other lines.");
            var destination = Path.Combine(output, "untagged-text-edited.pdf");
            await document.Save(destination, token);
            var reopened = await SandboxDocument.Open(ClassicPdf.ReadFile(destination), token);
            var verified = await reopened.Display(0, 1, 0, token);
            using (verified.Image)
                Require(reopened.Snapshot.Tags.Length == 0 && verified.TextAreas[1].Text == "Edited line",
                    "The saved untagged PDF did not reopen with the edited visible text.");
        }

        private static async Task TestStandardFontText(string output)
        {
            var faces = new[] { "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic", "Helvetica", "Helvetica-Bold",
                "Helvetica-Oblique", "Helvetica-BoldOblique", "Courier", "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique", "Symbol", "ZapfDingbats" };
            var contents = new StringBuilder("BT\n");
            var expected = new List<string>();
            var resources = new StringBuilder();
            var fonts = new List<string>();
            for (int i = 0; i < faces.Length; i++)
            {
                string encoding = i == 1 ? " /Encoding /WinAnsiEncoding" : i == 2 ? " /Encoding /MacRomanEncoding" : "";
                fonts.Add("<< /Type /Font /Subtype /Type1 /BaseFont /" + faces[i] + encoding + " >>");
                resources.AppendFormat(CultureInfo.InvariantCulture, "/F{0} {1} 0 R ", i, i + 5);
                string run = "(Standard font line) Tj";
                string text = "Standard font line";
                if (i == 0) { run = "[(Times) -240 (Roman paragraph)] TJ"; text = "Times Roman paragraph"; }
                if (i == 1) { run = "<93436166E994> Tj"; text = "\u201cCaf\u00e9\u201d"; }
                if (i == 2) { run = "<4361668E> Tj"; text = "Caf\u00e9"; }
                if (i == 3) { run = "<496E6BA973> Tj"; text = "Ink's"; }
                if (i == 12) { run = "<61> Tj"; text = "\u03b1"; }
                if (i == 13) { run = "<21> Tj"; text = "\u2701"; }
                expected.Add(text);
                contents.AppendFormat(CultureInfo.InvariantCulture, "/F{0} 13 Tf 1 0 0 1 36 {1} Tm {2}\n", i, 492 - 30 * i, run);
            }
            contents.AppendLine("ET");
            var bytes = Feasibility.BuildClassic(new[] {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 320 530] /Resources << /Font << " + resources + " >> >> /Contents 4 0 R >>",
                TestStream(contents.ToString())
            }.Concat(fonts).ToArray());
            var original = new ClassicPdf(bytes);
            var times = TextEditFont.Open(original, ClassicPdf.Reference(5, 0));
            Require(Math.Abs(times.Advance(new byte[] { 65, 87 }, 10) - 16.66) < .001 &&
                times.Decode(new byte[] { 0 }) == null && times.Encode("\u2603") == null,
                "The built-in font reader accepted an undefined glyph or returned the wrong Times advances.");
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(bytes, token);
            var input = Path.Combine(output, "standard-font-source.pdf");
            File.WriteAllBytes(input, bytes);
            var proposal = await document.PreviewAutoTags(token);
            Require(proposal.CanApply && proposal.Pages.Single().Blocks.SelectMany(block => block.Children.Length == 0 ?
                new[] { block.Text } : block.Children.Select(child => child.Text)).SequenceEqual(expected),
                "The auto-tag proposal did not decode the full standard font fixture in order.");
            var tagged = Path.Combine(output, "standard-font-tagged.pdf");
            await document.SaveAutoTags(tagged, proposal.Approval, token);
            var annotated = new ClassicPdf(ClassicPdf.ReadFile(tagged));
            Require(expected.Select((text, i) => MarkedText.ReadForExport(annotated, 0)[i] == text).All(ok => ok),
                "Reopened marked text differed across standard fonts or lost a word gap.");
            var frame = await document.Display(0, 1, 0, token);
            using (frame.Image)
            {
                Require(frame.TextAreas.Select(area => area.Text).SequenceEqual(expected),
                    "Original-font editing did not expose the standard font runs.");
                var updated = await document.Apply(new WorkerEdit { Kind = "replace-text", Page = 0,
                    Number = frame.TextAreas[1].Id, Value = "Caf\u00e9" }, token, 0);
                updated.Image.Dispose();
            }
            var edited = Path.Combine(output, "standard-font-edited.pdf");
            await document.Save(edited, token);
            Require(MarkedText.ReadUntaggedPage(new ClassicPdf(ClassicPdf.ReadFile(edited)), 0).Contains("Caf\u00e9") &&
                bytes.SequenceEqual(ClassicPdf.ReadFile(input)), "The WinAnsi text change did not reopen correctly or the source was modified.");
        }

        private static async Task TestAutoTags(string output)
        {
            string intro = "BT /F1 24 Tf 1 0 0 1 30 370 Tm (Quarterly notes) Tj /F1 12 Tf " +
                "1 0 0 1 30 340 Tm (Work continued in April.) Tj 1 0 0 1 30 326 Tm (The second line follows.) Tj " +
                "1 0 0 1 42 295 Tm (1. Open the report) Tj 1 0 0 1 42 281 Tm (2. Check the figures) Tj ET\n";
            string table = "BT /F1 12 Tf " + string.Join(" ", new[] { "North", "East", "West" }.Select((name, i) =>
                string.Format(CultureInfo.InvariantCulture, "1 0 0 1 32 {0} Tm ({1}) Tj 1 0 0 1 175 {0} Tm ({2}) Tj", 245 - 19 * i, name, i + 15))) + " ET\n";
            string image = "q 50 0 0 36 46 100 cm /Im Do Q\n";
            string artifact = "/Artifact BMC .7 g 10 18 240 2 re f EMC\n";
            string columns = "BT /F1 12 Tf " + string.Join(" ", Enumerable.Range(0, 4).Select(i =>
                string.Format(CultureInfo.InvariantCulture, "1 0 0 1 24 {0} Tm (Left column line {1}) Tj 1 0 0 1 180 {0} Tm (Right column line {1}) Tj", 340 - 17 * i, i + 1))) + " ET\n";
            var bytes = AutoTagFixture(intro + table + image + artifact, columns + artifact);
            var path = Path.Combine(output, "auto-tag-source.pdf");
            File.WriteAllBytes(path, bytes);
            var cancellation = CancellationToken.None;
            var source = await SandboxDocument.Open(bytes, cancellation);
            var proposal = await source.PreviewAutoTags(cancellation);
            Require(proposal.CanApply && proposal.Approval == "tag-v1:" + Cli.Fingerprint(bytes) && proposal.Pages.Length == 3 &&
                proposal.Pages[0].Blocks.Select(block => block.Role).SequenceEqual(new[] { "H1", "P", "L", "Table", "Figure" }) &&
                proposal.Pages[0].Blocks[1].Children.Length == 2 && proposal.Pages[0].Blocks[2].Children.Length == 2 &&
                proposal.Pages[0].Blocks[3].Children.All(row => row.Role == "TR" && row.Children.Length == 2 && row.Children.All(cell => cell.Role == "TD")) &&
                proposal.Pages[0].Notes.Any(note => note.Contains("descriptions")) && proposal.Pages[0].Notes.Any(note => note.Contains("headers")) &&
                proposal.Pages[1].Blocks.Length == 2 && proposal.Pages[1].Blocks[0].Children.All(line => line.Text.StartsWith("Left column")) &&
                proposal.Pages[1].Blocks[1].Children.All(line => line.Text.StartsWith("Right column")) && proposal.Pages[2].Blocks.Length == 0,
                "The proposal did not expose the expected heading, paragraph, list, table, image and independent columns.");

            var changed = await SandboxDocument.Open(AutoTagFixture(intro + table + image + artifact, columns + artifact, true), cancellation);
            var rtl = await changed.PreviewAutoTags(cancellation);
            Require(rtl.CanApply && rtl.Pages[1].Blocks[0].Children.All(line => line.Text.StartsWith("Right column")),
                "The proposal did not honor the viewer's right-to-left column direction.");
            var rejected = Path.Combine(output, "auto-tag-refused.pdf");
            try { await changed.SaveAutoTags(rejected, proposal.Approval, cancellation); }
            catch (InvalidDataException error) { Require(error.Message.Contains("exact source"), "Unexpected approval error."); }
            Require(!File.Exists(rejected), "Approval for a different PDF published an output.");

            var outputPath = Path.Combine(output, "auto-tag-verified.pdf");
            await source.SaveAutoTags(outputPath, proposal.Approval, cancellation);
            var published = ClassicPdf.ReadFile(outputPath);
            var reopened = new ClassicPdf(published);
            Require(File.ReadAllBytes(path).SequenceEqual(bytes) && published.Take(bytes.Length).SequenceEqual(bytes) &&
                reopened.Tags.Single().Children.Count == 2 && reopened.InspectParentTree(0).Associations.Length == 12 &&
                reopened.InspectParentTree(1).Associations.Length == 8 && reopened.InspectParentTree(2).ParentKey == null &&
                PdfSyntax.Bytes.GetString(reopened.PageContentBytes(0)).Contains(artifact), "The tagged output changed the original or lost a page association or artifact.");
            Require(MarkedText.ReadForExport(reopened, 0)[0] == "Quarterly notes" &&
                MarkedText.ReadForExport(reopened, 1)[4] == "Right column line 1", "Logical reading order did not survive reopening.");
            var alreadyTagged = await SandboxDocument.Open(published, cancellation);
            Require(!(await alreadyTagged.PreviewAutoTags(cancellation)).CanApply, "The proposal was allowed to replace existing tags.");

            var uncertain = AutoTagFixture(intro, "q 20 20 40 40 re f Q\n");
            File.WriteAllBytes(Path.Combine(output, "auto-tag-uncertain.pdf"), uncertain);
            var unresolved = await SandboxDocument.Open(uncertain, cancellation);
            var refusal = await unresolved.PreviewAutoTags(cancellation);
            Require(!refusal.CanApply && refusal.Approval == null && refusal.Pages[0].Blocks.Length > 0 &&
                refusal.Pages[1].Notes.Any(note => note.Contains("ownership")), "An unresolved drawing did not block publishing the entire proposal.");
            try { await unresolved.SaveAutoTags(rejected, proposal.Approval, cancellation); }
            catch (InvalidDataException error) { Require(error.Message.Contains("no applicable"), "Unexpected unresolved-content error."); }
            Require(!File.Exists(rejected), "The worker published partial coverage of a document with unresolved paint.");

            var repeated = await SandboxDocument.Open(AutoTagFixture(intro, columns, false,
                "BT /F1 12 Tf 1 0 0 1 32 20 Tm (Quarterly publication) Tj ET\n"), cancellation);
            var marginReview = await repeated.PreviewAutoTags(cancellation);
            var margin = marginReview.ArtifactSuggestions.Single();
            Require(marginReview.CanApply && margin.Text == "Quarterly publication" && margin.Position == "Bottom margin" &&
                margin.Pages.SequenceEqual(new[] { 1, 2, 3 }) && marginReview.Pages[2].Blocks.Single().Text == margin.Text &&
                proposal.ArtifactSuggestions.Length == 0, "Artifact suggestions did not distinguish repeated margin text from body content.");
        }

        private static async Task TestInlineImages(string output)
        {
            const string raw = "BI /W 6 /H 1 /BPC 8 /CS /G ID  EI q  EI";
            const string hex = "BI /Width 3 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Filter /ASCIIHexDecode ID 0080FF> EI";
            const string ascii85 = "BI /W 4 /H 1 /BPC 8 /CS /G /F [/A85] ID z~> EI";
            string flate = "BI /W 4 /H 1 /BPC 8 /CS /G /F /Fl ID " +
                PdfSyntax.Bytes.GetString(Zlib(new byte[] { 0, 80, 160, 255 })) + " EI";
            string run = "BI /W 4 /H 1 /BPC 8 /CS /G /F /RL ID \u00fd\u0080\u0080 EI";
            string jpeg, framedJpeg;
            using (var tile = new Bitmap(4, 2))
            using (var raster = new MemoryStream())
            {
                tile.SetPixel(2, 0, Color.Crimson);
                tile.Save(raster, ImageFormat.Jpeg);
                var data = raster.ToArray();
                // A JPEG application segment can contain both false EOI and PDF delimiters.
                string framed = PdfSyntax.Bytes.GetString(data, 0, 2) + "\u00ff\u00ef\0\u0008\u00ff\u00d9 EI " +
                    PdfSyntax.Bytes.GetString(data, 2, data.Length - 2);
                const string definition = "BI /W 4 /H 2 /BPC 8 /CS /RGB /F /DCT ID ";
                jpeg = definition + PdfSyntax.Bytes.GetString(data) + " EI";
                framedJpeg = definition + framed + " EI";
            }
            string[] images = { raw, hex, ascii85, flate, run, jpeg };
            string content = "BT /F1 12 Tf 30 375 Td (Before inline images) Tj ET\n" +
                string.Join("\n", images.Select((image, i) => "q 60 0 0 24 30 " + (325 - i * 46) + " cm " + image + " Q")) +
                "\n/Artifact BMC q 30 0 0 12 160 60 cm " + hex + " Q EMC\n" +
                "BT /F1 12 Tf 30 42 Td (After inline images) Tj ET\n";
            var source = AutoTagFixture(content, "");
            var original = new ClassicPdf(source);
            bool complete;
            var audit = MarkedContentAudit.ReadTagCoverage(original, 0, out complete);
            Require(complete && audit.UncoveredPaint == 8 && audit.PaintOffsets.Count == 8,
                "The inline image scanner confused image bytes with operators or included artifact paint.");
            var framedSource = new ClassicPdf(AutoTagFixture("q 60 0 0 24 30 100 cm " + framedJpeg + " Q\n" +
                "BT /F1 12 Tf 30 42 Td (Text after JPEG application data) Tj ET\n", ""));
            var framedAudit = MarkedContentAudit.ReadTagCoverage(framedSource, 0, out complete);
            Require(complete && framedAudit.UncoveredPaint == 2 &&
                MarkedText.ReadUntaggedPage(framedSource, 0) == "Text after JPEG application data",
                "A fake JPEG end marker or inline delimiter interrupted page inspection.");
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(source, token);
            var preview = await document.PreviewAutoTags(token);
            Require(preview.CanApply && preview.Pages[0].Blocks.Count(block => block.Role == "Figure") == images.Length &&
                preview.Pages[0].Blocks.Last().Text == "After inline images", "The inline image proposal omitted mixed page content.");
            var inputPath = Path.Combine(output, "inline-images-source.pdf");
            var outputPath = Path.Combine(output, "inline-images-tagged.pdf");
            File.WriteAllBytes(inputPath, source);
            await document.SaveAutoTags(outputPath, preview.Approval, token);
            var candidate = ClassicPdf.ReadFile(outputPath);
            var saved = new ClassicPdf(candidate);
            var owners = saved.InspectParentTree(0).Associations;
            var text = MarkedText.ReadForExport(saved, 0);
            Require(candidate.Take(source.Length).SequenceEqual(source) && owners.Length == 8 && owners.All(owner => owner.Status == "matched") &&
                text.Values.OrderBy(line => line).SequenceEqual(new[] { "After inline images", "Before inline images" }) &&
                images.All(image => PdfSyntax.Bytes.GetString(saved.PageContentBytes(0)).Contains(image)),
                "Tagging did not preserve the inline bytes, exact ownership and surrounding text.");

            var figure = PdfEdits.Flatten(saved.Tags).First(tag => tag.Role == "Figure");
            var rootReference = saved.StructureRootReference;
            var root = saved.Resolve(rootReference);
            var tree = root.Get("ParentTree");
            var nums = tree.Get("Nums");
            var entry = nums.Items[1].Items[figure.Mcid];
            string missingSlot = PdfSyntax.Bytes.GetString(nums.Buffer, nums.Start, entry.Start - nums.Start) + "null" +
                PdfSyntax.Bytes.GetString(nums.Buffer, entry.End, nums.End - entry.End);
            var missingOwnerSource = saved.Incremental(new Dictionary<int, string> { { rootReference.Number,
                saved.Replace(root, "ParentTree", saved.Replace(tree, "Nums", missingSlot)) } });
            var repair = await SandboxDocument.Open(missingOwnerSource, token);
            await repair.Apply(new WorkerEdit { Kind = "repair-parent-owner", Number = figure.Reference.Number }, token);
            var repairedPath = Path.Combine(output, "inline-images-owner-repaired.pdf");
            await repair.Save(repairedPath, token);
            var repaired = new ClassicPdf(ClassicPdf.ReadFile(repairedPath));
            Require(repaired.InspectParentTree(0).Associations.All(owner => owner.Status == "matched") &&
                repaired.PageContentBytes(0).SequenceEqual(saved.PageContentBytes(0)), "Direct ParentTree repair changed inline page content.");

            var originalFrame = await document.Display(0, 1, 0, token);
            int editable;
            using (originalFrame.Image)
                editable = originalFrame.TextAreas.Single(area => area.Text == "After inline images").Id;
            var draft = await document.Apply(new WorkerEdit { Kind = "replace-text", Page = 0, Number = editable,
                Value = "Edited last line" }, token, 0);
            draft.Image.Dispose();
            var edited = Path.Combine(output, "inline-images-edited.pdf");
            await document.Save(edited, token);
            var recovered = new ClassicPdf(ClassicPdf.ReadFile(edited));
            Require((MarkedText.ReadUntaggedPage(recovered, 0) ?? "").Contains("Edited last line") &&
                images.All(image => PdfSyntax.Bytes.GetString(recovered.PageContentBytes(0)).Contains(image)) &&
                ClassicPdf.ReadFile(inputPath).SequenceEqual(source), "The inline images prevented native text editing or were modified during Save As.");

            byte[] brokenFlate = Zlib(new byte[] { 0, 80, 160, 255 });
            brokenFlate[brokenFlate.Length - 1] ^= 1;
            foreach (string damaged in new[] { raw.Replace("/W 6", "/W 60"), hex.Replace(" /Height", " /W 3 /Height"),
                "BI /W 4 /H 1 /BPC 8 /CS /G /F /Fl ID " + PdfSyntax.Bytes.GetString(brokenFlate) + " EI",
                "BI /W 1 /H 1 /BPC 8 /CS /G /F /LZW ID x EI" })
            {
                var invalid = AutoTagFixture(damaged + "\nBT /F1 12 Tf 30 42 Td (Trailing text) Tj ET\n", "");
                var bad = new ClassicPdf(invalid);
                MarkedContentAudit.ReadTagCoverage(bad, 0, out complete);
                Require(!complete && !new AutoTag(bad).Report.CanApply, "An unresolved inline image received an approval token.");
            }
        }

        private static async Task TestImageFormTags(string output)
        {
            const string outer = " /Type /XObject /Subtype /Form /FormType 1 /BBox [-4 0 76 74] /Matrix [1 0 0 1 5 0]" +
                " /Resources << /XObject << /Tile 7 0 R >> >>";
            const string tile = " /Type /XObject /Subtype /Form /BBox [0 0 80 72] /Matrix [.8 0 0 .8 4 6]" +
                " /Resources << /XObject << /Im 8 0 R >> /Font << /F1 9 0 R >> >>";
            const string tilePaint = "q 56 0 0 48 5 4 cm /Im Do Q\n";
            const string outerPaint = "q /Tile Do Q q 16 0 0 10 24 28 cm BI /W 2 /H 1 /CS /G /BPC 8 ID AB EI Q\n";
            const string artifact = "/Artifact BMC q .35 0 0 .35 20 20 cm /Outer Do Q EMC\n";
            const string firstPage = "BT /F1 14 Tf 1 0 0 1 30 272 Tm (Image Form report) Tj ET\n" +
                "q 1 0 0 1 42 158 cm /Outer Do Q\n" +
                "BT /F1 12 Tf 1 0 0 1 30 136 Tm (Separate caption) Tj ET\n" +
                "q 0 .8 -.8 0 245 48 cm /Outer Do Q\n" + artifact;
            var bytes = Feasibility.BuildClassic(new[] {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Count 2 /Kids [3 0 R 5 0 R] /Resources << /XObject << /Outer 6 0 R >> /Font << /F1 9 0 R >> >> >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 4 0 R >>",
                TestStream(firstPage),
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 10 0 R >>",
                MarkedStream(outerPaint, outer), MarkedStream(tilePaint, tile),
                MarkedStream("00A0F060>\n", " /Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceGray" +
                    " /BitsPerComponent 8 /Filter /ASCIIHexDecode"),
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                TestStream("q 1.1 0 0 1.1 35 62 cm /Outer Do Q\n"),
                "<< /Title (Nested image Form regression) >>"
            });
            var source = new ClassicPdf(bytes);
            var input = Path.Combine(output, "image-form-tags-source.pdf");
            File.WriteAllBytes(input, bytes);
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(bytes, token);
            var proposal = await document.PreviewAutoTags(token);
            Require(proposal.CanApply && proposal.Pages[0].Blocks.Select(block => block.Role).SequenceEqual(new[] { "P", "Figure", "P", "Figure" }) &&
                proposal.Pages[0].Notes.Any(note => note.Contains("single figure at its page placement")) &&
                proposal.Pages[1].Blocks.Single().Role == "Figure", "Nested images did not produce one Figure for each unmarked Form placement in reading order.");

            var target = Path.Combine(output, "image-form-tags-verified.pdf");
            await document.SaveAutoTags(target, proposal.Approval, token);
            var saved = ClassicPdf.ReadFile(target);
            var reopened = new ClassicPdf(saved);
            Require(File.ReadAllBytes(input).SequenceEqual(bytes) && saved.Take(bytes.Length).SequenceEqual(bytes) &&
                PdfSyntax.Bytes.GetString(reopened.PageContentBytes(0)).Contains(artifact) &&
                new[] { 6, 7, 8 }.All(id => source.DecodedStream(ClassicPdf.Reference(id, 0), 4096)
                    .SequenceEqual(reopened.DecodedStream(ClassicPdf.Reference(id, 0), 4096))),
                "Form tagging changed the source, an artifact or a shared resource stream.");
            var first = reopened.Tags.Single().Children[0].Children;
            var second = reopened.Tags.Single().Children[1].Children.Single();
            Require(first.Select(tag => tag.Role).SequenceEqual(new[] { "P", "Figure", "P", "Figure" }) &&
                first[1].Mcid != first[3].Mcid && second.Role == "Figure" && second.Page == 1 &&
                MarkedText.ReadForExport(reopened, 0)[first[2].Mcid] == "Separate caption" &&
                Enumerable.Range(0, 2).All(page => reopened.InspectParentTree(page).Associations.All(slot => slot.Status == "matched") &&
                    MarkedContentAudit.Inspect(reopened, page).Findings.Length == 0),
                "The reopened Figure placements lost reading order, paint coverage or exact page ownership.");

            var rejected = new[] {
                MarkedStream(tilePaint + "BT /F1 12 Tf 4 1 Td (Text clips at the boundary) Tj ET\n", tile),
                MarkedStream(tilePaint + "0 0 20 20 re f\n", tile),
                MarkedStream(tilePaint + "/Artifact BMC /Im Do EMC\n", tile),
                MarkedStream(tilePaint + "q\n", tile),
                MarkedStream(tilePaint, tile.Replace("[0 0 80 72]", "[0 0 0 72]")),
                MarkedStream(tilePaint, tile + " /Ref << /F (elsewhere.pdf) /Page 0 >>"),
                MarkedStream(tilePaint + "/Cycle Do\n", tile.Replace("/Im 8 0 R", "/Im 8 0 R /Cycle 6 0 R"))
            };
            foreach (var variant in rejected)
                Require(!new AutoTag(new ClassicPdf(source.Incremental(new Dictionary<int, string> { { 7, variant } }))).Report.CanApply,
                    "Automatic tagging accepted a mixed, malformed or externally referenced Form.");
            Console.WriteLine("Nested and reused image Forms passed preview, verified export and preservation checks.");
        }

        private static async Task TestNativeFormTags(string output)
        {
            const string outer = " /Type /XObject /Subtype /Form /BBox [0 0 210 108] " +
                "/Resources << /XObject << /Inner 7 0 R >> /Font << /F1 9 0 R >> >>";
            const string inner = " /Type /XObject /Subtype /Form /BBox [0 0 185 64] /Matrix [.9 0 0 .9 2 0]" +
                " /Resources << /Font << /F1 9 0 R >> /XObject << /Im 8 0 R >> >>";
            const string panel = "BT /F1 18 Tf 10 80 Td (Panel heading) Tj ET\nq 1 0 0 1 10 14 cm /Inner Do Q\n";
            const string details = "BT /F1 11 Tf 8 46 Td (First Form line) Tj 0 -19 Td (Second Form line) Tj ET\n" +
                "q 11 0 0 8 125 25 cm /Im Do Q\n";
            const string artifact = "/Artifact BMC q .4 0 0 .4 20 16 cm /Panel Do Q EMC\n";
            const string firstPage = "BT /F1 12 Tf 30 403 Td (Page introduction) Tj ET\n" +
                "q 1 0 0 1 36 250 cm /Panel Do Q\n" +
                "BT /F1 12 Tf 35 226 Td (Between panels) Tj ET\n" +
                "q .9 0 0 .9 55 101 cm /Panel Do Q\n" + artifact;
            var bytes = Feasibility.BuildClassic(new[] {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Count 2 /Kids [3 0 R 5 0 R] /Resources << /XObject << /Panel 6 0 R >> /Font << /F1 9 0 R >> >> >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 340 440] /Contents 4 0 R >>", TestStream(firstPage),
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 340 440] /Contents 10 0 R >>",
                MarkedStream(panel, outer), MarkedStream(details, inner),
                MarkedStream("0080AA22>\n", " /Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceGray" +
                    " /BitsPerComponent 8 /Filter /ASCIIHexDecode"),
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                TestStream("q 1.1 0 0 1.1 35 230 cm /Panel Do Q\n"), "<< /Title (Native Form tagging regression) >>"
            });
            var source = new ClassicPdf(bytes);
            var input = Path.Combine(output, "native-form-tags-source.pdf");
            File.WriteAllBytes(input, bytes);
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(bytes, token);
            var proposal = await document.PreviewAutoTags(token);
            Require(proposal.CanApply && proposal.Pages.All(page => page.Notes.Any(note => note.Contains("text inside Form placements"))),
                "Supported native text in nested Forms did not reach the proposal.");
            var target = Path.Combine(output, "native-form-tags-verified.pdf");
            await document.SaveAutoTags(target, proposal.Approval, token);
            var saved = ClassicPdf.ReadFile(target);
            var reopened = new ClassicPdf(saved);
            Require(File.ReadAllBytes(input).SequenceEqual(bytes) && saved.Take(bytes.Length).SequenceEqual(bytes) &&
                PdfSyntax.Bytes.GetString(reopened.PageContentBytes(0)).Contains(artifact) &&
                new[] { 6, 7, 8 }.All(id => source.DecodedStream(ClassicPdf.Reference(id, 0), 4096)
                    .SequenceEqual(reopened.DecodedStream(ClassicPdf.Reference(id, 0), 4096))),
                "Native Form tagging changed the original source, Form definitions or an artifact invocation.");
            var owners = Enumerable.Range(0, 2).Select(page => reopened.InspectFormOwners(page)).ToArray();
            Require(owners[0].Forms.Length == 4 && owners[1].Forms.Length == 2 && owners.All(report => report.Complete) &&
                owners.SelectMany(report => report.Forms).Select(form => form.ParentKey).Distinct().Count() == 6 &&
                owners.SelectMany(report => report.Forms).All(form => form.InvocationSites == 1 &&
                    form.Associations.All(slot => slot.ContentStatus == "sequence-present" && slot.OwnerStatus == "matched")) &&
                reopened.InspectParentTree(0).Associations.Length == 2 && reopened.InspectParentTree(1).ParentKey == null,
                "Each Form placement must have its own reachable stream-local parent array.");
            var blocks = DocumentExport.Extract(reopened, -1);
            Require(blocks.Select(block => block.Text).SequenceEqual(new[] { "Page introduction", "Panel heading", "First Form line",
                "Second Form line", "Between panels", "Panel heading", "First Form line", "Second Form line", "Panel heading",
                "First Form line", "Second Form line" }), "Export lost native Form text, duplicates, or interleaved reading order.");
            var broken = source.Incremental(new Dictionary<int, string> { { 7, MarkedStream(details + "0 0 5 5 re f\n", inner) } });
            Require(!new AutoTag(new ClassicPdf(broken)).Report.CanApply, "Unsupported paint in native Forms did not block publication.");
            Console.WriteLine("Native Form tagging passed nested and reused placement ownership, preserved artifacts, and tagged text export.");
            TestFormReadingOrder(reopened);
        }

        private static void TestFormReadingOrder(ClassicPdf pdf)
        {
            var regions = TaggedPageOrder.Read(pdf, 0).Regions;
            var allFigures = regions.Where(region => region.Role == "Figure").ToArray();
            var nested = regions.Where(region => region.Text == "First Form line").ToArray();
            Require(nested.Length == 2 && nested.All(region => region.Bounds != null) &&
                nested[0].Bounds.Y < nested[1].Bounds.Y && TaggedPageOrder.Read(pdf, 1).Regions.All(region => region.Bounds != null),
                "Authored Form reading order did not locate separate nested placements across pages.");
            Require(allFigures.Length == 2 && allFigures.All(region => region.Bounds != null) &&
                Math.Abs(allFigures[0].Bounds.X - 160.5 / 340) < .00001 &&
                Math.Abs(allFigures[0].Bounds.Y - 146.3 / 440) < .00001 &&
                Math.Abs(allFigures[0].Bounds.Width - 9.9 / 340) < .00001 &&
                Math.Abs(allFigures[0].Bounds.Height - 7.2 / 440) < .00001,
                "The authored Form figure did not compose both invocation transforms and the Form matrix.");

            var tags = PdfEdits.Flatten(pdf.Tags).ToArray();
            var heading = tags.Single(tag => tag.Reference.Number == regions.First(region => region.Text == "Panel heading").Number);
            var nestedTag = tags.Single(tag => tag.Reference.Number == nested[0].Number);
            var firstPage = pdf.Resolve(pdf.Pages[0]);
            var firstContents = firstPage.Get("Contents");
            var xobjects = pdf.Dereference(pdf.InheritedPageResources(0).Get("XObject"));
            var alias = xobjects.Entries.Single(pair => ClassicPdf.Same(pair.Value, heading.FormStream)).Key;
            string paint = PdfSyntax.Bytes.GetString(pdf.PageContentBytes(0));
            var repeated = new ClassicPdf(pdf.Incremental(new Dictionary<int, string> {
                { firstContents.Number, TestStream(paint + "q 1 0 0 1 10 10 cm /" + alias + " Do Q\n") }
            }));
            var ambiguous = TaggedPageOrder.Read(repeated, 0).Regions;
            Require(ambiguous.Single(region => region.Number == heading.Reference.Number).Bounds == null &&
                ambiguous.Single(region => region.Number == nestedTag.Reference.Number).Bounds == null &&
                ambiguous.Single(region => region.Number == nested[1].Number).Bounds != null,
                "A repeated ancestor gave one of its Form descendants an ambiguous outline.");
            var ordered = ReadingOrderComparison.Read(pdf, 0);
            var reused = ReadingOrderComparison.Read(repeated, 0);
            Require(!ordered.ContentOrderDiffers && ordered.Rows.All(row => row.Content == row.Logical) &&
                !reused.Rows.Single(row => row.Tag.Number == nested[0].Number).Content.HasValue &&
                reused.Rows.Single(row => row.Tag.Number == nested[1].Number).Content.HasValue,
                "The comparison did not expand unique calls at their operator offsets or exclude an ambiguous nested placement.");

            var form = pdf.Resolve(nestedTag.FormStream);
            string formPaint = PdfSyntax.Bytes.GetString(pdf.DecodedStream(nestedTag.FormStream, 4096));
            foreach (var wrong in new[] {
                pdf.Replace(form, "StructParents", "999"), pdf.Replace(form, "BBox", "[0 0 4 4]")
            })
            {
                var missing = new ClassicPdf(pdf.Incremental(new Dictionary<int, string> {
                    { nestedTag.FormStream.Number, wrong + "\nstream\n" + formPaint + "\nendstream" }
                }));
                var incomplete = TaggedPageOrder.Read(missing, 0).Regions;
                Require(incomplete.Single(region => region.Number == nestedTag.Reference.Number).Bounds == null &&
                    incomplete.Single(region => region.Number == nested[1].Number).Bounds != null,
                    "Unowned or clipped Form content did not remain listed independently of located tags.");
            }
            Console.WriteLine("Authored Form overlays passed composed transforms, multiple pages, clipping, owner checks and ambiguous ancestor reuse.");
        }

        private static async Task TestAutoTagOrder(string output)
        {
            var path = Path.Combine(output, "auto-tag-source.pdf");
            var bytes = ClassicPdf.ReadFile(path);
            var cancellation = CancellationToken.None;
            var document = await SandboxDocument.Open(bytes, cancellation);
            var original = await document.PreviewAutoTags(cancellation);
            var page = original.Pages[0];
            var paragraph = page.Blocks[1];
            var groups = new[] {
                new AutoTagSiblingOrder { Parent = page.OrderParent, Children = page.Blocks.Reverse().Select(block => block.OrderId).ToArray() },
                new AutoTagSiblingOrder { Parent = paragraph.OrderId, Children = paragraph.Children.Reverse().Select(block => block.OrderId).ToArray() }
            };
            var edit = new AutoTagReviewPlan { Basis = original.OrderBasis, Groups = groups };
            var reviewed = await document.PreviewAutoTags(cancellation, edit);
            Require(reviewed.Approval != original.Approval && reviewed.OrderBasis == original.OrderBasis &&
                reviewed.Pages[0].Blocks.Select(block => block.OrderId).SequenceEqual(groups[0].Children) &&
                reviewed.Pages[0].Blocks.Single(block => block.OrderId == paragraph.OrderId).Children.Select(block => block.OrderId)
                    .SequenceEqual(groups[1].Children) &&
                reviewed.Pages[1].Blocks.Select(block => block.OrderId).SequenceEqual(original.Pages[1].Blocks.Select(block => block.OrderId)),
                "Reviewed order lost an edited group, changed an unrelated page, or reused the initial approval.");
            var equivalent = new AutoTagReviewPlan { Basis = edit.Basis, Groups = groups.Reverse().ToArray() };
            Require((await document.PreviewAutoTags(cancellation, equivalent)).Approval == reviewed.Approval,
                "Equivalent sibling edits produced different approvals based on group ordering.");

            var failed = Path.Combine(output, "auto-tag-order-refused.pdf");
            try { await document.SaveAutoTags(failed, original.Approval, cancellation, edit); }
            catch (InvalidDataException error) { Require(error.Message.Contains("reading order"), "Unexpected order approval failure."); }
            Require(!File.Exists(failed), "The initial approval was allowed to publish an edited order.");
            try { await document.SaveAutoTags(failed, reviewed.Approval, cancellation); }
            catch (InvalidDataException error) { Require(error.Message.Contains("reading order"), "Unexpected omitted-plan failure."); }
            Require(!File.Exists(failed), "The edited approval was allowed to publish the original order.");

            var invalid = new[] {
                new AutoTagReviewPlan { Basis = "older proposal", Groups = groups },
                new AutoTagReviewPlan { Basis = edit.Basis, Groups = new[] { groups[0], groups[0] } },
                new AutoTagReviewPlan { Basis = edit.Basis, Groups = new[] {
                    new AutoTagSiblingOrder { Parent = paragraph.OrderId, Children = new[] { groups[1].Children[0], groups[1].Children[0] } } } },
                new AutoTagReviewPlan { Basis = edit.Basis, Groups = new[] {
                    new AutoTagSiblingOrder { Parent = paragraph.OrderId, Children = new[] { groups[1].Children[0], reviewed.Pages[1].Blocks[0].OrderId } } } },
                new AutoTagReviewPlan { Basis = edit.Basis, Groups = new[] {
                    new AutoTagSiblingOrder { Parent = paragraph.OrderId, Children = new[] { groups[1].Children[0] } } } }
            };
            foreach (var malformed in invalid)
            {
                try { await document.PreviewAutoTags(cancellation, malformed); }
                catch (InvalidDataException) { continue; }
                throw new InvalidDataException("A stale, repeated, missing or foreign sibling was accepted.");
            }

            var adjusted = Path.Combine(output, "auto-tag-adjusted-order.pdf");
            await document.SaveAutoTags(adjusted, reviewed.Approval, cancellation, equivalent);
            var tagged = ClassicPdf.ReadFile(adjusted);
            var reopened = new ClassicPdf(tagged);
            Require(reopened.Tags.Single().Children[0].Children.Select(tag => tag.Role).SequenceEqual(reviewed.Pages[0].Blocks.Select(block => block.Role)) &&
                DocumentExport.Extract(reopened, 0).Select(block => block.Text).SequenceEqual(ProposalText(reviewed.Pages[0].Blocks)) &&
                File.ReadAllBytes(path).SequenceEqual(bytes) && tagged.Take(bytes.Length).SequenceEqual(bytes) && document.Count == 0,
                "The reordered tree, nested text, or unchanged source did not survive the verified copy.");

            var nativePath = Path.Combine(output, "native-form-tags-source.pdf");
            var native = await SandboxDocument.Open(ClassicPdf.ReadFile(nativePath), cancellation);
            var nativeReview = await native.PreviewAutoTags(cancellation);
            var nativePage = nativeReview.Pages[0];
            var nativeEdit = new AutoTagReviewPlan { Basis = nativeReview.OrderBasis, Groups = new[] { new AutoTagSiblingOrder {
                Parent = nativePage.OrderParent, Children = nativePage.Blocks.Reverse().Select(block => block.OrderId).ToArray() } } };
            var nativeAdjusted = await native.PreviewAutoTags(cancellation, nativeEdit);
            var nativeTarget = Path.Combine(output, "native-form-adjusted-order.pdf");
            await native.SaveAutoTags(nativeTarget, nativeAdjusted.Approval, cancellation, nativeEdit);
            var nativeCopy = new ClassicPdf(ClassicPdf.ReadFile(nativeTarget));
            Require(DocumentExport.Extract(nativeCopy, 0).Select(block => block.Text).SequenceEqual(ProposalText(nativeAdjusted.Pages[0].Blocks)) &&
                nativeCopy.InspectFormOwners(0).Forms.All(form => form.Associations.All(slot => slot.OwnerStatus == "matched")),
                "Reordering Form placements changed their scoped owners or lost logical text order.");
            Console.WriteLine("Reviewed reading order passed page and nested permutations, distinct approval, stale-plan refusal and Form text export.");
        }

        private static IEnumerable<string> ProposalText(IEnumerable<AutoTagBlock> blocks)
        {
            foreach (var block in blocks)
            {
                if (block.Text != null) yield return block.Text;
                foreach (var text in ProposalText(block.Children)) yield return text;
            }
        }

        private static async Task TestAutoTagRoles(string output)
        {
            var source = ClassicPdf.ReadFile(Path.Combine(output, "auto-tag-source.pdf"));
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(source, token);
            var baseline = await document.PreviewAutoTags(token);
            var page = baseline.Pages[0];
            var heading = page.Blocks.Single(block => block.Role == "H1");
            var paragraph = page.Blocks.Single(block => block.Role == "P" && block.Children.Length == 2);
            var table = page.Blocks.Single(block => block.Role == "Table");
            var figure = page.Blocks.Single(block => block.Role == "Figure");
            var roles = new[] {
                new AutoTagRoleChange { Id = heading.OrderId, Role = "H2" },
                new AutoTagRoleChange { Id = paragraph.OrderId, Role = "H3" },
                new AutoTagRoleChange { Id = table.Children[0].Children[0].OrderId, Role = "TH", Scope = "Column" },
                new AutoTagRoleChange { Id = table.Children[0].Children[1].OrderId, Role = "TH", Scope = "Column" },
                new AutoTagRoleChange { Id = table.Children[1].Children[0].OrderId, Role = "TH", Scope = "Row" },
                new AutoTagRoleChange { Id = table.Children[2].Children[0].OrderId, Role = "TH", Scope = "Both" }
            };
            var review = new AutoTagReviewPlan { Basis = baseline.OrderBasis, Roles = roles, Groups = new[] {
                new AutoTagSiblingOrder { Parent = paragraph.OrderId, Children = paragraph.Children.Reverse().Select(block => block.OrderId).ToArray() }
            } };
            var visible = await document.PreviewAutoTags(token, review);
            Require(visible.Approval.StartsWith("tag-review-v1:", StringComparison.Ordinal) &&
                visible.Pages[0].Blocks.Select(block => block.Role).SequenceEqual(new[] { "H2", "H3", "L", "Table", "Figure" }) &&
                visible.Pages[0].Blocks[1].Children[0].Text == "The second line follows." &&
                visible.Pages[0].Blocks[3].Children[1].Children[0].HeaderScope == "Row" &&
                baseline.Pages[0].Blocks[3].Children[1].Children[0].Role == "TD",
                "The combined preview omitted a selected role, scope or order.");
            var invalid = new[] {
                new[] { new AutoTagRoleChange { Id = figure.OrderId, Role = "P" } },
                new[] { new AutoTagRoleChange { Id = table.Children[0].OrderId, Role = "TH", Scope = "Column" } },
                new[] { new AutoTagRoleChange { Id = roles[2].Id, Role = "TH" } },
                new[] { new AutoTagRoleChange { Id = roles[2].Id, Role = "TH", Scope = "Invalid" } },
                new[] { new AutoTagRoleChange { Id = heading.OrderId, Role = "H2", Scope = "Row" } },
                new[] { roles[0], roles[0] }
            };
            foreach (var changes in invalid)
            {
                try { await document.PreviewAutoTags(token, new AutoTagReviewPlan { Basis = baseline.OrderBasis, Roles = changes }); }
                catch (InvalidDataException) { continue; }
                throw new InvalidDataException("An invalid tag role or table scope was accepted.");
            }

            byte[] older = (byte[])source.Clone();
            older[7] = (byte)'4';
            var olderPreview = new AutoTag(new ClassicPdf(older));
            Require(olderPreview.Report.CanApply && !olderPreview.Report.Pages[0].Blocks.Single(block => block.Role == "Table")
                .Children[0].Children[0].AllowedRoles.Contains("TH"), "A PDF 1.4 table was offered a PDF 1.5 header attribute.");
            var changed = new AutoTagReviewPlan { Basis = review.Basis, Groups = review.Groups, Roles = roles.Take(2).ToArray() };
            string refused = Path.Combine(output, "auto-tag-roles-refused.pdf");
            try { await document.SaveAutoTags(refused, visible.Approval, token, changed); }
            catch (InvalidDataException error) { Require(error.Message.Contains("tag roles"), "Unexpected role approval refusal."); }
            Require(!File.Exists(refused), "A changed set of roles was published with stale approval.");
            string target = Path.Combine(output, "auto-tag-roles-verified.pdf");
            await document.SaveAutoTags(target, visible.Approval, token, review);
            var copy = ClassicPdf.ReadFile(target);
            var pdf = new ClassicPdf(copy);
            var tags = pdf.Tags.Single().Children[0].Children;
            var cells = tags.Single(tag => tag.Role == "Table").Children.SelectMany(row => row.Children).ToArray();
            var semantic = SemanticPreview.Build(pdf).Html;
            Require(copy.Take(source.Length).SequenceEqual(source) && tags[0].Role == "H2" && tags[1].Role == "H3" &&
                cells[0].Role == "TH" && DocumentAnalysis.HeaderScope(pdf, cells[0]) == "Column" &&
                cells[2].Role == "TH" && DocumentAnalysis.HeaderScope(pdf, cells[2]) == "Row" &&
                cells[4].Role == "TH" && DocumentAnalysis.HeaderScope(pdf, cells[4]) == "Both" &&
                semantic.Contains("<h2>Quarterly notes</h2>") && semantic.Contains("<h3>") &&
                semantic.Contains("scope=\"col\"") && semantic.Contains("scope=\"row\"") &&
                pdf.InspectParentTree(0).Associations.All(slot => slot.Status == "matched"),
                "Reviewed roles and header scopes failed to reopen or appear in semantic HTML.");
            Console.WriteLine("Role review passed heading and header changes, combined order, stale approval and invalid-role refusal.");
        }

        private static async Task TestAutoTagGeometry(string output)
        {
            var parsed = new ClassicPdf(AutoTagFixture("q 60 0 0 36 50 120 cm /Im Do Q\n", ""));
            var source = parsed.Incremental(new Dictionary<int, string> {
                { 3, "<< /Type /Page /Parent 2 0 R /CropBox [20 40 280 340] /Rotate 90 /Contents [6 0 R 8 0 R] >>" }
            });
            var path = Path.Combine(output, "auto-tag-geometry.pdf");
            File.WriteAllBytes(path, source);
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(source, token);
            var proposal = await document.PreviewAutoTags(token);
            var figure = proposal.Pages[0].Blocks.Single();
            var box = figure.Bounds;
            Require(proposal.CanApply && figure.Role == "Figure" && box != null &&
                Math.Abs(box.X - 80f / 300) < .001 && Math.Abs(box.Y - 30f / 260) < .001 &&
                Math.Abs(box.Width - 36f / 300) < .001 && Math.Abs(box.Height - 60f / 260) < .001 &&
                proposal.Pages[1].Blocks.Length == 0, "Proposal bounds did not account for the page crop and rotation.");
            using (var image = await document.RenderAutoTagPage(0, token))
            {
                Require(Math.Abs((double)image.Width / image.Height - 300d / 260d) < .02 &&
                    image.Width <= 1440 && image.Height <= 1440, "Proposal raster used a different visible page or exceeded its budget.");
                RequireBlueFigure(image, box, "Proposal geometry did not land on the actual rasterized figure.");
            }
            var text = await SandboxDocument.Open(ClassicPdf.ReadFile(Path.Combine(output, "auto-tag-source.pdf")), token);
            var first = await text.PreviewAutoTags(token);
            var table = first.Pages[0].Blocks.Single(block => block.Role == "Table");
            var cells = table.Children.SelectMany(row => row.Children).Select(cell => cell.Bounds).ToArray();
            Require(table.Bounds != null && cells.Length == 6 && cells.All(cell => cell != null) &&
                Math.Abs(table.Bounds.X - cells.Min(cell => cell.X)) < .00001 &&
                Math.Abs(table.Bounds.Y - cells.Min(cell => cell.Y)) < .00001 &&
                Math.Abs(table.Bounds.X + table.Bounds.Width - cells.Max(cell => cell.X + cell.Width)) < .00001 &&
                Math.Abs(table.Bounds.Y + table.Bounds.Height - cells.Max(cell => cell.Y + cell.Height)) < .00001,
                "The inferred table region did not cover its detected cells.");
            var adjusted = await text.PreviewAutoTags(token, new AutoTagReviewPlan { Basis = first.OrderBasis, Groups = new[] {
                new AutoTagSiblingOrder { Parent = first.Pages[0].OrderParent, Children = first.Pages[0].Blocks.Reverse().Select(block => block.OrderId).ToArray() },
                new AutoTagSiblingOrder { Parent = table.OrderId, Children = table.Children.Reverse().Select(row => row.OrderId).ToArray() }
            } });
            var updated = adjusted.Pages[0].Blocks.Single(block => block.OrderId == table.OrderId).Bounds;
            Require(updated.X == table.Bounds.X && updated.Y == table.Bounds.Y &&
                updated.Width == table.Bounds.Width && updated.Height == table.Bounds.Height,
                "Logical order changes moved the source geometry.");
            Console.WriteLine("Proposal geometry passed rendered crop and rotation, inferred table bounds, and stable reorder coordinates.");
        }

        private static async Task TestTaggedPageOrder(string output)
        {
            var original = ClassicPdf.ReadFile(Path.Combine(output, "auto-tag-verified.pdf"));
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(original, token);
            var first = await document.ReadTaggedOrderPage(0, token);
            var heading = first.Item1.Regions.Single(region => region.Text == "Quarterly notes");
            var figure = first.Item1.Regions.Single(region => region.Role == "Figure");
            Require(first.Item1.Page == 1 && heading.Bounds != null && figure.Bounds != null &&
                heading.MoveParent != null && heading.MoveParent == figure.MoveParent &&
                heading.Bounds.Y < figure.Bounds.Y && first.Item1.Regions.First().Number == heading.Number,
                "Authored reading order did not map the page heading and image to their source positions.");
            Size rasterSize;
            using (first.Item2)
            {
                rasterSize = first.Item2.Size;
                RequireBlueFigure(first.Item2, figure.Bounds, "Authored reading-order raster lost the source figure.");
            }
            var second = await document.ReadTaggedOrderPage(1, token);
            using (second.Item2)
                Require(second.Item1.Page == 2 && second.Item1.Regions.Any(region => region.Bounds != null &&
                    region.Text == "Right column line 1"), "Page two did not resolve its own tags and regions.");

            await document.Apply(new WorkerEdit { Kind = "move-after", Number = heading.Number, Generation = heading.Generation,
                TargetNumber = figure.Number, TargetGeneration = figure.Generation }, token);
            var moved = await document.ReadTaggedOrderPage(0, token);
            using (moved.Item2)
            {
                var last = moved.Item1.Regions.Last();
                Require(last.Number == heading.Number, "Draft order did not move the heading after the figure.");
                Require(last.Bounds != null && last.Bounds.X == heading.Bounds.X && last.Bounds.Y == heading.Bounds.Y &&
                    last.Bounds.Width == heading.Bounds.Width && last.Bounds.Height == heading.Bounds.Height,
                    "Draft order changed the heading's geometry.");
                // The exact full-page comparison runs during Save As in a single worker.
                Require(moved.Item2.Size == rasterSize, "Draft order changed the rendered page size.");
                RequireBlueFigure(moved.Item2, figure.Bounds, "Draft reading-order raster lost the source figure.");
            }
            var draftComparison = WorkerWire.Deserialize<ReadingOrderComparison>(
                await document.Text("compare-reading-order", token));
            Require(draftComparison.Rows.Last().Tag.Number == heading.Number && draftComparison.Rows.Last().Content == 1 &&
                draftComparison.Rows.Last().VisualInversions > 0, "The order comparison did not use the current structure draft.");
            await document.ChangeHistory(false, token);
            var undo = await document.ReadTaggedOrderPage(0, token);
            using (undo.Item2) Require(undo.Item1.Regions.First().Number == heading.Number, "Undo did not restore the authored overlay order.");
            await document.ChangeHistory(true, token);
            var destination = Path.Combine(output, "tagged-page-reordered.pdf");
            await document.Save(destination, token);
            var copy = ClassicPdf.ReadFile(destination);
            var reopened = new ClassicPdf(copy);
            var originalPdf = new ClassicPdf(original);
            var references = reopened.ObjectReferences().ToArray();
            Require(references.Select(DocumentAnalysis.ObjectLabel).SequenceEqual(originalPdf.ObjectReferences().Select(DocumentAnalysis.ObjectLabel)) &&
                references.Where(reference => reopened.Resolve(reference).Start >= original.Length)
                    .Select(DocumentAnalysis.ObjectLabel).SequenceEqual(new[] { heading.MoveParent }),
                "Verified order-only save revised objects outside the shared structure parent.");
            Require(copy.Take(original.Length).SequenceEqual(original) && TaggedPageOrder.Read(reopened, 0).Regions.Last().Number == heading.Number &&
                reopened.InspectParentTree(0).Associations.All(slot => slot.Status == "matched"),
                "Verified tagged-page output lost its logical order or ParentTree associations.");
            var comparison = ReadingOrderComparison.Read(reopened, 0);
            var movedHeading = comparison.Rows.Last();
            Require(comparison.ContentOrderDiffers && movedHeading.Tag.Number == heading.Number && movedHeading.Content == 1 &&
                movedHeading.Visual == 1 && movedHeading.VisualInversions == comparison.Rows.Length - 1,
                "Logical-only reordering changed the content or visual ranks or failed to identify the displaced heading.");
            var columns = ReadingOrderComparison.Read(originalPdf, 1);
            var rightColumn = columns.Rows.Single(row => row.Tag.Text == "Right column line 1");
            Require(columns.VisualLayout == "two-columns" && columns.ContentOrderDiffers &&
                rightColumn.Logical == 5 && rightColumn.Content == 2 && rightColumn.Visual == 5 &&
                columns.Rows.All(row => row.VisualInversions == 0),
                "Interleaved column paint created a false visual-order warning.");
            Console.WriteLine("Reading-order comparison passed reordered headings, aligned rows and interleaved two-column paint.");

            var rotated = await SandboxDocument.Open(ClassicPdf.ReadFile(Path.Combine(output, "auto-tag-geometry.pdf")), token);
            var review = await rotated.PreviewAutoTags(token);
            var rotatedTarget = Path.Combine(output, "tagged-page-rotated.pdf");
            await rotated.SaveAutoTags(rotatedTarget, review.Approval, token);
            var box = TaggedPageOrder.Read(new ClassicPdf(ClassicPdf.ReadFile(rotatedTarget)), 0).Regions.Single().Bounds;
            Require(box != null && Math.Abs(box.X - 80f / 300) < .001 && Math.Abs(box.Y - 30f / 260) < .001,
                "The authored image overlay lost intrinsic crop or rotation.");
            Console.WriteLine("Authored page order passed scoped text and image geometry, draft reorder, undo, redo and verified reopening.");
        }

        private static void RequireBlueFigure(Bitmap raster, AutoTagBounds box, string error)
        {
            var pixel = raster.GetPixel((int)((box.X + box.Width / 2) * raster.Width), (int)((box.Y + box.Height / 2) * raster.Height));
            Require(Math.Abs(pixel.R - 0x25) < 8 && Math.Abs(pixel.G - 0x63) < 8 && Math.Abs(pixel.B - 0xa0) < 8, error);
        }

        private static async Task TestStandardTagRoles(string output)
        {
            var path = Path.Combine(output, "auto-tag-verified.pdf");
            var bytes = ClassicPdf.ReadFile(path);
            var source = new ClassicPdf(bytes);
            var scope = PdfEdits.Flatten(source.Tags).First(tag => tag.Role == "Sect");
            var heading = scope.Children.Single(tag => tag.Role == "H1");
            var paragraph = scope.Children.Single(tag => tag.Role == "P");
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(bytes, token);
            await document.Apply(new WorkerEdit { Kind = "set-tag-role", Number = heading.Reference.Number, Value = "P" }, token);
            await document.Apply(new WorkerEdit { Kind = "set-tag-role", Number = paragraph.Reference.Number, Value = "H3" }, token);
            await document.Apply(new WorkerEdit { Kind = "set-tag-role", Number = scope.Reference.Number, Value = "Div" }, token);
            await document.ChangeHistory(false, token);
            Require((await document.ReadSemantics(token)).Html.Contains("<h3>"), "Undo removed a preceding role change.");
            await document.ChangeHistory(true, token);
            var outputPath = Path.Combine(output, "tag-roles-verified.pdf");
            await document.Save(outputPath, token);
            var reopened = new ClassicPdf(ClassicPdf.ReadFile(outputPath));
            var newScope = PdfEdits.Flatten(reopened.Tags).Single(tag => tag.Reference.Number == scope.Reference.Number);
            Require(newScope.Role == "Div" &&
                newScope.Children.Select(tag => tag.Reference.Number).SequenceEqual(scope.Children.Select(tag => tag.Reference.Number)) &&
                newScope.Children.Single(tag => tag.Reference.Number == heading.Reference.Number).Role == "P" &&
                newScope.Children.Single(tag => tag.Reference.Number == paragraph.Reference.Number).Role == "H3" &&
                reopened.InspectParentTree(0).Associations.All(slot => slot.Status == "matched") &&
                File.ReadAllBytes(path).SequenceEqual(bytes), "Role changes lost logical children, parent ownership or source bytes.");

            var form = new ClassicPdf(ClassicPdf.ReadFile(Path.Combine(output, "native-form-tags-verified.pdf")));
            var formHeading = PdfEdits.Flatten(form.Tags).First(tag => tag.Role == "H1" && tag.FormStream != null);
            var formEdit = new PdfEdits(form);
            formEdit.ChangeTagRole(formHeading, "P");
            Require(new TaggedTextReader(formEdit.Preview()).HasFormOwner(formHeading),
                "Renaming a Form-scoped heading changed its stream-local owner.");
            var attributed = new ClassicPdf(source.Incremental(new Dictionary<int, string> {
                { heading.Reference.Number, source.Replace(heading.Dictionary, "C", "/HeadingStyle") }
            }));
            bool refused = false;
            try
            {
                new PdfEdits(attributed).ChangeTagRole(PdfEdits.Flatten(attributed.Tags)
                    .Single(tag => tag.Reference.Number == heading.Reference.Number), "P");
            }
            catch (InvalidDataException) { refused = true; }
            Require(refused, "A role change accepted a tag with potentially role-specific class attributes.");
            Console.WriteLine("Standard tag roles passed draft history, verified reopening, attributes and scoped ownership.");
            await TestBulkRoleReplacement(output, source, heading, paragraph);
        }

        private static async Task TestBulkRoleReplacement(string output, ClassicPdf source, PdfTag heading, PdfTag paragraph)
        {
            var bytes = source.Incremental(new Dictionary<int, string> {
                { heading.Reference.Number, source.Replace(heading.Dictionary, "S", "/P") }
            });
            var path = Path.Combine(output, "replace-tag-roles-source.pdf");
            File.WriteAllBytes(path, bytes);
            var original = new ClassicPdf(bytes);
            var matching = PdfEdits.Flatten(original.Tags).Where(tag => tag.Role == "P").Select(tag => tag.Reference.Number).ToArray();
            Require(matching.Length >= 2, "Bulk role fixture must contain multiple matches.");
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(bytes, token);
            var change = new WorkerEdit { Kind = "replace-tag-roles", FromRole = "P", Value = "H2" };
            await document.Apply(change, token);
            Require(document.Count == 1 && (await document.ReadSemantics(token)).Html.Contains("<h2>"),
                "Bulk replacement did not apply as one draft edit.");
            await document.ChangeHistory(false, token);
            Require(document.Count == 0 && !(await document.ReadSemantics(token)).Html.Contains("<h2>"), "Undo did not revert every match.");
            await document.ChangeHistory(true, token);
            var target = Path.Combine(output, "replace-tag-roles-verified.pdf");
            await document.Save(target, token);
            var reopened = new ClassicPdf(ClassicPdf.ReadFile(target));
            Require(PdfEdits.Flatten(reopened.Tags).Where(tag => tag.Role == "H2").Select(tag => tag.Reference.Number).SequenceEqual(matching) &&
                reopened.InspectParentTree(0).Associations.All(slot => slot.Status == "matched") &&
                File.ReadAllBytes(path).SequenceEqual(bytes), "Bulk replacement lost tag order, scope, or original bytes.");

            var originalParagraph = original.Resolve(paragraph.Reference);
            var attributed = new ClassicPdf(original.Incremental(new Dictionary<int, string> {
                { paragraph.Reference.Number, original.Replace(originalParagraph, "C", "/KeepMyClass") }
            }));
            File.WriteAllBytes(Path.Combine(output, "replace-tag-roles-attributed.pdf"), attributed.Source);
            var journal = new PdfEdits(attributed);
            bool refused = false;
            try { journal.ReplaceTagRoles("P", "H2"); }
            catch (InvalidDataException) { refused = true; }
            Require(refused && !journal.HasChanges, "Bulk replacement partially applied when a later match was refused.");
            Console.WriteLine("Bulk tag role replacement passed atomic validation, Undo, Redo, and verified reopening.");
        }

        private static async Task TestBranchMoves(string output)
        {
            const string one = "/P <</MCID 0>> BDC BT /F1 13 Tf 28 140 Td (Inherited page association) Tj ET EMC\n" +
                "/P <</MCID 1>> BDC BT /F1 13 Tf 28 100 Td (Nested paragraph) Tj ET EMC\n";
            const string two = "/P <</MCID 0>> BDC BT /F1 13 Tf 28 140 Td (Destination page) Tj ET EMC\n";
            var bytes = Feasibility.BuildClassic(new[] {
                "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 8 0 R /Lang (en) /MarkInfo << /Marked true >> >>",
                "<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 270 160] /Contents 4 0 R /StructParents 1 /Resources << /Font << /F1 7 0 R >> >> >>",
                MarkedStream(one, ""),
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 270 160] /Contents 6 0 R /StructParents 2 /Resources << /Font << /F1 7 0 R >> >> >>",
                MarkedStream(two, ""),
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                "<< /Type /StructTreeRoot /K 9 0 R /ParentTree 17 0 R /ParentTreeNextKey 3 >>",
                "<< /Type /StructElem /S /Document /P 8 0 R /K [10 0 R 14 0 R] >>",
                "<< /Type /StructElem /S /Sect /P 9 0 R /Pg 3 0 R /K 19 0 R >>",
                "<< /Type /StructElem /S /Sect /P 10 0 R /K [12 0 R 13 0 R] >>",
                "<< /Type /StructElem /S /P /P 11 0 R /K 0 >>",
                "<< /Type /StructElem /S /Div /P 11 0 R /K [16 0 R] >>",
                "<< /Type /StructElem /S /Sect /P 9 0 R /Pg 5 0 R /K 18 0 R >>",
                "<< /Type /StructElem /S /P /P 14 0 R /K 0 >>",
                "<< /Type /StructElem /S /P /P 13 0 R /Pg 3 0 R /K 1 >>",
                "<< /Nums [1 [12 0 R 16 0 R] 2 [15 0 R]] >>",
                "[15 0 R]", "[11 0 R]"
            }, infoObject: null);
            var path = Path.Combine(output, "tag-branch-source.pdf");
            File.WriteAllBytes(path, bytes);
            var source = new ClassicPdf(bytes);
            var owner = ClassicPdf.Reference(14, 0);
            var branch = ClassicPdf.Reference(11, 0);
            var target = Path.Combine(output, "tag-branch-verified.pdf");
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(bytes, token);
            var edit = new WorkerEdit { Kind = "reparent-leaf", Number = 11, TargetNumber = 14 };
            await document.Apply(edit, token);
            Require(document.Count == 1 && document.Snapshot.Tags[0].Children[1].Children.Last().Number == 11,
                "The moved branch did not follow the existing destination children.");
            await document.ChangeHistory(false, token);
            Require(document.Count == 0 && document.Snapshot.Tags[0].Children[0].Children.Single().Number == 11,
                "Undo did not restore the original branch parent.");
            await document.ChangeHistory(true, token);
            await document.Apply(new WorkerEdit { Kind = "set-tag-role", Number = 11, Value = "Div" }, token);
            await document.Save(target, token);
            var saved = ClassicPdf.ReadFile(target);
            var reopened = new ClassicPdf(saved);
            var moved = PdfEdits.Flatten(reopened.Tags).Single(tag => ClassicPdf.Same(tag.Reference, branch));
            var originalBranch = PdfEdits.Flatten(source.Tags).Single(tag => ClassicPdf.Same(tag.Reference, branch));
            Require(moved.Role == "Div" && ClassicPdf.Same(moved.Dictionary.Get("P"), owner) &&
                ClassicPdf.Same(moved.Dictionary.Get("Pg"), source.Pages[0]) &&
                PdfEdits.Flatten(new[] { moved }).Select(tag => tag.Reference.Number)
                    .SequenceEqual(PdfEdits.Flatten(new[] { originalBranch }).Select(tag => tag.Reference.Number)) &&
                reopened.InspectParentTree(0).Associations.All(slot => slot.Status == "matched") &&
                reopened.InspectParentTree(1).Associations.All(slot => slot.Status == "matched") &&
                saved.Take(bytes.Length).SequenceEqual(bytes) && File.ReadAllBytes(path).SequenceEqual(bytes),
                "A branch move changed its authored order, marked-content owners, or source bytes.");

            var originalParent = source.Resolve(owner);
            var conflicting = source.Incremental(new Dictionary<int, string> {
                { owner.Number, source.Replace(originalParent, "Lang", "(de)") }
            });
            File.WriteAllBytes(Path.Combine(output, "tag-branch-language-conflict.pdf"), conflicting);
            var refused = await SandboxDocument.Open(conflicting, token);
            bool rejected = false;
            try { await refused.Apply(edit, token); }
            catch (InvalidDataException) { rejected = true; }
            Require(rejected && refused.Count == 0, "A branch move changed inherited language or left a partial edit.");

            var cycle = new PdfEdits(source);
            rejected = false;
            try { cycle.ReparentTag(originalBranch, ClassicPdf.Reference(13, 0)); }
            catch (InvalidDataException) { rejected = true; }
            Require(rejected && !cycle.HasChanges, "A branch accepted a descendant as its parent.");
            Console.WriteLine("Tag branch moves passed inherited page preservation, order, ownership, undo and cycle refusal.");
        }

        private static async Task TestSectionSplitMerge(string output)
        {
            var bytes = ClassicPdf.ReadFile(Path.Combine(output, "tag-branch-source.pdf"));
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(bytes, token);
            await document.Apply(new WorkerEdit { Kind = "split-section", Number = 11, TargetNumber = 13 }, token);
            var sections = document.Snapshot.Tags[0].Children[0].Children;
            Require(sections.Length == 2 && sections[0].Children.Single().Number == 12 &&
                sections[1].Children.Single().Number == 13 && sections[1].Role == sections[0].Role,
                "The split did not place the trailing children into a new sibling.");
            int created = sections[1].Number;
            var splitPath = Path.Combine(output, "tag-section-split-verified.pdf");
            await document.Save(splitPath, token);
            var split = new ClassicPdf(ClassicPdf.ReadFile(splitPath));
            Require(split.InspectParentTree(0).Associations.All(slot => slot.Status == "matched") &&
                split.InspectParentTree(1).Associations.All(slot => slot.Status == "matched"),
                "The saved split lost effective ownership.");

            await document.Apply(new WorkerEdit { Kind = "merge-sections", Number = 11, TargetNumber = created }, token);
            Require(document.Snapshot.Tags[0].Children[0].Children.Single().Children.Select(tag => tag.Number)
                .SequenceEqual(new[] { 12, 13 }), "Merging sections changed the order of their children.");
            await document.ChangeHistory(false, token);
            Require(document.Snapshot.Tags[0].Children[0].Children.Length == 2, "Undo did not restore both sections.");
            await document.ChangeHistory(true, token);
            string mergePath = Path.Combine(output, "tag-section-merge-verified.pdf");
            await document.Save(mergePath, token);
            var merged = new ClassicPdf(ClassicPdf.ReadFile(mergePath));
            Require(merged.InspectParentTree(0).Associations.All(slot => slot.Status == "matched") &&
                merged.InspectParentTree(1).Associations.All(slot => slot.Status == "matched") &&
                !PdfEdits.Flatten(merged.Tags).Any(tag => tag.Reference.Number == created),
                "The merge lost marked-content ownership or retained a second section in the logical tree.");

            var external = split.Incremental(new Dictionary<int, string> {
                { split.NextObjectNumber(), "<< /SE " + DocumentAnalysis.ObjectLabel(ClassicPdf.Reference(created, 0)) + " >>" }
            });
            File.WriteAllBytes(Path.Combine(output, "tag-section-external-ref.pdf"), external);
            var refused = new PdfEdits(new ClassicPdf(external));
            bool rejected = false;
            try { refused.MergeSections(ClassicPdf.Reference(11, 0), ClassicPdf.Reference(created, 0)); }
            catch (InvalidDataException) { rejected = true; }
            Require(rejected && !refused.HasChanges, "Merging a section discarded an outside reference.");

            var original = new ClassicPdf(bytes);
            var section = original.Resolve(ClassicPdf.Reference(11, 0));
            var amended = original.Incremental(new Dictionary<int, string> { { 11, original.Replace(section, "ID", "(section-id)") } });
            File.WriteAllBytes(Path.Combine(output, "tag-section-identified.pdf"), amended);
            refused = new PdfEdits(new ClassicPdf(amended));
            rejected = false;
            try { refused.SplitSection(ClassicPdf.Reference(11, 0), ClassicPdf.Reference(13, 0)); }
            catch (InvalidDataException) { rejected = true; }
            Require(rejected && !refused.HasChanges, "Splitting copied a unique section ID.");
            Console.WriteLine("Section splits and merges passed draft history, ownership, child order and outside-reference refusal.");
        }

        private static async Task TestDocumentReadingOrder(string output)
        {
            var original = new ClassicPdf(ClassicPdf.ReadFile(Path.Combine(output, "tag-branch-source.pdf")));
            var moved = ClassicPdf.ReadFile(Path.Combine(output, "tag-branch-verified.pdf"));
            var token = CancellationToken.None;
            var document = await SandboxDocument.Open(moved, token);
            var report = WorkerWire.Deserialize<DocumentReadingOrder>(await document.Text("document-reading-order", token));
            Require(report.SchemaVersion == 1 && report.PageCount == 2 &&
                report.Entries.Select(row => row.Page).SequenceEqual(new int?[] { null, 2, 1, 1 }) &&
                report.Entries[0].Kind == "Tag only" && report.BackwardTransitions == 1 &&
                report.Entries[2].Backward && report.Entries[2].Number == 12,
                "Document order did not preserve a backward page transition after the branch move.");

            var interleaved = original.Incremental(new Dictionary<int, string> {
                { 11, original.Replace(original.Resolve(ClassicPdf.Reference(11, 0)), "K",
                    "[<< /Type /MCR /Pg 5 0 R /MCID 0 >> 12 0 R null 13 0 R]") },
                { 14, original.Replace(original.Resolve(ClassicPdf.Reference(14, 0)), "K", "[]") },
                { 17, "<< /Nums [1 [12 0 R 16 0 R] 2 [11 0 R]] >>" }
            });
            File.WriteAllBytes(Path.Combine(output, "document-reading-order.pdf"), interleaved);
            report = DocumentOrderReader.Read(new ClassicPdf(interleaved));
            Require(report.Entries.Select(row => row.Number).SequenceEqual(new[] { 11, 12, 11, 16, 14 }) &&
                report.Entries.Select(row => row.Page).SequenceEqual(new int?[] { 2, 1, null, 1, null }) &&
                report.Entries[0].Mcid == 0 && report.Entries[2].Kind == "Unresolved item" && report.Entries[4].Kind == "Tag only",
                "The document inventory lost authored interleaving, an explicit page override, or unresolved entries.");

            var large = original.Incremental(new Dictionary<int, string> {
                { 12, original.Replace(original.Resolve(ClassicPdf.Reference(12, 0)), "K",
                    "[" + string.Join(" ", Enumerable.Repeat("0", 2401)) + "]") }
            });
            report = DocumentOrderReader.Read(new ClassicPdf(large));
            Require(report.Truncated && report.Entries.Length == 2400 && report.Entries.Last().Position == 2400,
                "Document order exceeded its bounded report size.");
            Console.WriteLine("Document reading order passed page transitions, interleaved content, unresolved items and report bounds.");
        }

        private static async Task TestSpeechPreview(string output)
        {
            var token = CancellationToken.None;
            var semanticBytes = ClassicPdf.ReadFile(Path.Combine(output, "semantic-preview.pdf"));
            var semantic = await SandboxDocument.Open(semanticBytes, token);
            var html = (await semantic.ReadSemantics(token)).Html;
            var presentation = SemanticHtmlDialog.Prepare(html, false);
            Require(presentation.Contains("headers=\"pdf-h-15-0\"") && presentation.Contains("&lt;img") &&
                presentation.Contains("pagivault-semantic-content"), "The HTML preview lost semantic markup or literal text.");
            foreach (var invalid in new[] {
                html.Replace("<main>", "<main src=\"external\">"),
                html.Replace("<main>", "<main><iframe></iframe>"),
                html.Replace("<main>", "<main><?foreign data?>")
            })
            {
                bool refused = false;
                try { SemanticHtmlDialog.Prepare(invalid, false); }
                catch (InvalidDataException) { refused = true; }
                Require(refused, "The semantic preview accepted markup outside its passive element and attribute rules.");
            }
            var labels = await semantic.ReadSpeechPreview(0, token);
            Require(labels.Page == 1 && !labels.Truncated &&
                labels.Text.Contains("<img src=x onerror=alert>") && labels.Text.Contains("Sample display label") &&
                labels.Text.Contains("row 2, column 1, headers Group") && !labels.Text.Contains("pdf-h-") &&
                !labels.Text.Contains("PRIVATE FIELD VALUE"),
                "Speech text did not preserve literal text and semantic labels or disclosed form values.");

            var path = Path.Combine(output, "auto-tag-verified.pdf");
            var bytes = ClassicPdf.ReadFile(path);
            var doc = await SandboxDocument.Open(bytes, token);
            var first = await doc.ReadSpeechPreview(0, token);
            var second = await doc.ReadSpeechPreview(1, token);
            var whole = await doc.ReadSpeechPreview(-1, token);
            Require(first.Text.StartsWith("Quarterly notes") && !first.Text.Contains("Right column line 1") &&
                second.Page == 2 && second.Text.StartsWith("Left column line 1") && !second.Text.Contains("Quarterly notes") &&
                !whole.Page.HasValue && whole.Text.Contains("Quarterly notes") && whole.Text.Contains("Right column line 1"),
                "The speech preview did not constrain the requested page or preserve logical column order.");
            var reopened = await SandboxDocument.Open(ClassicPdf.ReadFile(Path.Combine(output, "tagged-page-reordered.pdf")), token);
            var reordered = await reopened.ReadSpeechPreview(0, token);
            Require(reordered.Text.EndsWith("Quarterly notes") && reordered.Text.IndexOf("Quarterly notes", StringComparison.Ordinal) > 0 &&
                File.ReadAllBytes(path).SequenceEqual(bytes), "Reordered speech did not preserve its verified logical sequence.");

            var pdf = new ClassicPdf(bytes);
            var heading = PdfEdits.Flatten(pdf.Tags).Single(tag => tag.Page == 0 && tag.Role == "H1");
            string prolonged = string.Join(" ", Enumerable.Repeat("The publication proof is ready for a detailed review.", 280));
            File.WriteAllBytes(Path.Combine(output, "long-speech-preview.pdf"), pdf.Incremental(new Dictionary<int, string> {
                { heading.Reference.Number, pdf.Replace(heading.Dictionary, "ActualText", "(" + prolonged + ")") }
            }));
            string boundary = "FEFF" + BitConverter.ToString(Encoding.BigEndianUnicode.GetBytes(
                new string('a', SpeechPreviewData.CharacterLimit - 1) + "\U0001F4D6" + "remaining text")).Replace("-", "");
            var oversized = pdf.Incremental(new Dictionary<int, string> {
                { heading.Reference.Number, pdf.Replace(heading.Dictionary, "ActualText", "<" + boundary + ">") }
            });
            File.WriteAllBytes(Path.Combine(output, "limited-speech-preview.pdf"), oversized);
            var limited = SemanticPreview.Speech(new ClassicPdf(oversized), 0);
            Require(limited.Truncated && limited.Text.Length == SpeechPreviewData.CharacterLimit - 1 &&
                limited.Text.All(character => character == 'a'), "The preview limit emitted an incomplete Unicode character.");
            Console.WriteLine("Speech preview passed scoped pages, reading order, literal text, semantic labels and Unicode length limits.");
        }

        private static byte[] AutoTagFixture(string first, string second, bool rtl = false, string shared = "% shared blank stream\n")
        {
            return Feasibility.BuildClassic(new[] {
                "<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked false >>" + (rtl ? " /ViewerPreferences << /Direction /R2L >>" : "") + " >>",
                "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 /MediaBox [0 0 300 400] " +
                    "/Resources << /Font << /F1 9 0 R >> /XObject << /Im 10 0 R >> >> >>",
                "<< /Type /Page /Parent 2 0 R /Contents [6 0 R 8 0 R] >>",
                "<< /Type /Page /Parent 2 0 R /Contents [7 0 R 8 0 R] >>",
                "<< /Type /Page /Parent 2 0 R /Contents 8 0 R >>",
                TestStream(first), TestStream(second), TestStream(shared),
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 " +
                    "/Filter /ASCIIHexDecode /Length 7 >>\nstream\n2563A0>\nendstream",
                "<< /Title (Auto-tag regression) >>"
            });
        }

        private static async Task TestPublicationTools(string output)
        {
            var token = CancellationToken.None;
            var tiff = ResolutionTiff();
            File.WriteAllBytes(Path.Combine(output, "resolution-two-pages.tiff"), tiff);
            var image = await WorkerWire.Request<ImageResolutionReport>("image-info", null, tiff, null, token);
            Require(image.Format == "TIFF" && image.Frames.Length == 2 && image.Frames[0].DpiX == 300 &&
                image.Frames[0].DpiY == 150 && image.Frames[1].DpiX == 254 && image.Frames[1].DpiY == 127,
                "TIFF resolution did not preserve per-frame values and centimetre conversion.");
            tiff[8 + 2 + 11 * 12 + 8] = 1;
            var unspecified = ImageResolution.Inspect(tiff).Frames[0];
            Require(!unspecified.DpiX.HasValue && !unspecified.DpiY.HasValue, "Unitless image metadata acquired a fallback DPI.");
            tiff[8 + 2 + 12 * 12] = 8;
            try { ImageResolution.Inspect(tiff); throw new InvalidOperationException("Cyclic TIFF metadata was accepted."); }
            catch (InvalidDataException) { }
            using (var bitmap = new Bitmap(12, 9))
            using (var stream = new MemoryStream())
            {
                foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp, ImageFormat.Gif })
                {
                    stream.SetLength(0);
                    bitmap.Save(stream, format);
                    var bytes = stream.ToArray();
                    if (format == ImageFormat.Jpeg)
                    {
                        Require(PdfSyntax.Bytes.GetString(bytes, 6, 5) == "JFIF\0", "JPEG fixture lacks JFIF metadata.");
                        bytes[13] = 1; bytes[14] = 1; bytes[15] = 44; bytes[16] = 0; bytes[17] = 150;
                    }
                    if (format == ImageFormat.Bmp)
                    {
                        Buffer.BlockCopy(BitConverter.GetBytes(10000), 0, bytes, 38, 4);
                        Buffer.BlockCopy(BitConverter.GetBytes(5000), 0, bytes, 42, 4);
                    }
                    var frame = ImageResolution.Inspect(bytes).Frames.Single();
                    Require(frame.Width == 12 && frame.Height == 9 &&
                        (format != ImageFormat.Jpeg || frame.DpiX == 300 && frame.DpiY == 150) &&
                        (format != ImageFormat.Bmp || frame.DpiX == 254 && frame.DpiY == 127) &&
                        (format != ImageFormat.Gif || !frame.DpiX.HasValue && !frame.DpiY.HasValue),
                        "Image inspection reported incorrect resolution or dimensions for " + format + ".");
                }
            }

            string pixels = PdfSyntax.Bytes.GetString(Zlib(new byte[60000]));
            const string operators = "q 0 72 -36 0 85 70 cm /Im Do Q\nq 2 0 0 3 0 0 cm /Form Do Q\n" +
                "q 18 0 0 9 12 14 cm BI /W 2 /H 1 /CS /G /BPC 8 ID AB EI Q\n";
            const string form = "q 36 0 0 36 0 0 cm /Im Do Q\n";
            var source = Feasibility.BuildClassic(new[] {
                "<< /Type /Catalog /Pages 2 0 R /Outlines 7 0 R >>",
                "<< /Type /Pages /Count 1 /Kids [3 0 R] /Resources << /XObject << /Im 5 0 R /Form 6 0 R >> >> >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 720] /UserUnit 2 /Contents 4 0 R >>", TestStream(operators),
                "<< /Type /XObject /Subtype /Image /Width 300 /Height 200 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode /Length " +
                    pixels.Length + " >>\nstream\n" + pixels + "\nendstream",
                "<< /Type /XObject /Subtype /Form /BBox [0 0 36 36] /Matrix [.5 0 0 2 0 0] /Resources << /XObject << /Im 5 0 R >> >> /Length " +
                    form.Length + " >>\nstream\n" + form + "endstream",
                "<< /Type /Outlines /First 8 0 R /Last 10 0 R /Count 2 >>",
                "<< /Title (External chapter) /Parent 7 0 R /Next 10 0 R /First 9 0 R /Last 9 0 R /Count -1 /A << /S /URI /URI (https://example.invalid/) >> >>",
                "<< /Title (Nested chapter) /Parent 8 0 R /Dest [3 0 R /Fit] >>",
                "<< /Title (Last old chapter) /Parent 7 0 R /Prev 8 0 R /Dest [3 0 R /Fit] >>", "<< /Title (Publication tools) >>"
            });
            var input = Path.Combine(output, "publication-tools-source.pdf");
            File.WriteAllBytes(input, source);
            var dpi = await WorkerWire.Request<PdfImageDpiReport>("pdf-image-dpi", new WorkerRequest { Page = 0 }, source, null, token);
            Require(dpi.Complete && dpi.Images.Count == 3 && dpi.Images[0].DpiX == 150 && dpi.Images[0].DpiY == 200 &&
                dpi.Images[1].DpiX == 300 && Math.Abs(dpi.Images[1].DpiY - 200d / 6) < .0001 &&
                dpi.Images[2].DpiX == 4 && dpi.Images[2].DpiY == 4,
                "PDF DPI did not account for independent placements, Form transforms, inline images and UserUnit.");

            var parsed = new ClassicPdf(source);
            var multi = parsed.Incremental(new Dictionary<int, string> {
                { 2, "<< /Type /Pages /Count 4 /Kids [3 0 R 12 0 R 14 0 R 15 0 R] /Resources << /XObject << /Im 5 0 R /Form 6 0 R >> >> >>" },
                { 12, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 720] /Contents 13 0 R >>" },
                { 13, TestStream("q 144 0 0 72 15 15 cm /Im Do Q\n") },
                { 14, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 720] >>" },
                { 15, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 720] /Contents 16 0 R >>" },
                { 16, TestStream("q 36 0 0 144 15 15 cm /Im Do Q\n") }
            });
            File.WriteAllBytes(Path.Combine(output, "document-image-dpi.pdf"), multi);
            var all = await WorkerWire.Request<PdfDocumentImageDpiReport>("pdf-document-image-dpi", null, multi, null, token);
            Require(all.Complete && all.PageCount == 4 && all.Pages.Count == 4 && all.ImageCount == 5 &&
                all.Pages[1].Images.Single().DpiX == 150 && all.Pages[1].Images.Single().DpiY == 200 &&
                all.Pages[2].Images.Count == 0 && all.Pages[3].Images.Single().DpiX == 600 && all.Pages[3].Images.Single().DpiY == 100,
                "The document DPI inventory lost a page, reusable image placement or blank page.");
            var incomplete = new ClassicPdf(multi).Incremental(new Dictionary<int, string> {
                { 13, TestStream("q 144 0 0 72 15 15 cm /Im Do Q /Missing Do\n") }
            });
            File.WriteAllBytes(Path.Combine(output, "document-image-dpi-incomplete.pdf"), incomplete);
            var partial = await WorkerWire.Request<PdfDocumentImageDpiReport>("pdf-document-image-dpi", null, incomplete, null, token);
            Require(!partial.Complete && !partial.Pages[1].Complete && partial.Pages[1].Images.Count == 1 &&
                partial.Pages[3].Complete && partial.Pages[3].Images.Count == 1 && partial.ImageCount == 5,
                "An incomplete page lost already resolved placements or prevented later pages from being inspected.");
            var document = await SandboxDocument.Open(source, token);
            await document.Apply(new WorkerEdit { Kind = "add-chapter", Page = 0, Value = "Chapter \u03b2" }, token);
            var draft = WorkerWire.Deserialize<PdfChapter[]>(await document.Text("chapters", token));
            Require(draft.Length == 4 && draft[0].Page == null && draft[1].Depth == 1 && draft[1].Page == 1 &&
                draft[3].Title == "Chapter \u03b2" && draft[3].Depth == 0 && draft[3].Page == 1, "Chapter append damaged hierarchy or destination.");
            await document.ChangeHistory(false, token);
            Require(WorkerWire.Deserialize<PdfChapter[]>(await document.Text("chapters", token)).Length == 3, "Undo did not remove the added chapter.");
            await document.ChangeHistory(true, token);
            var target = Path.Combine(output, "publication-tools-chapter.pdf");
            await document.Save(target, token);
            var saved = new ClassicPdf(ClassicPdf.ReadFile(target));
            Require(saved.Source.Take(source.Length).SequenceEqual(source) && new PdfChapters(saved).Visible == 3 &&
                new PdfChapters(saved).Rows.Last().Title == "Chapter \u03b2", "Verified chapter copy changed the source or visible outline.");

            var blankOutline = await SandboxDocument.Open(AutoTagFixture("", ""), token);
            await blankOutline.Apply(new WorkerEdit { Kind = "add-chapter", Page = 1, Value = "First chapter" }, token);
            await blankOutline.Apply(new WorkerEdit { Kind = "add-chapter", Page = 2, Value = "Next chapter" }, token);
            var newOutline = Path.Combine(output, "new-chapter-outline.pdf");
            await blankOutline.Save(newOutline, token);
            Require(new PdfChapters(new ClassicPdf(ClassicPdf.ReadFile(newOutline))).Rows.Select(chapter => chapter.Page)
                .SequenceEqual(new int?[] { 2, 3 }), "The new outline did not preserve page targets for consecutive chapters.");
        }

        private static byte[] ResolutionTiff()
        {
            const int stride = 168;
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(new byte[] { 73, 73, 42, 0 }); writer.Write(8);
                for (int frame = 0; frame < 2; frame++)
                {
                    int start = 8 + stride * frame, rational = start + 150;
                    writer.Write((ushort)12);
                    int[,] entries = { { 256, 4, 1 }, { 257, 4, 1 }, { 258, 3, 8 }, { 259, 3, 1 }, { 262, 3, 1 },
                        { 273, 4, rational + 16 }, { 277, 3, 1 }, { 278, 4, 1 }, { 279, 4, 1 }, { 282, 5, rational },
                        { 283, 5, rational + 8 }, { 296, 3, frame + 2 } };
                    for (int i = 0; i < entries.GetLength(0); i++)
                    {
                        writer.Write((ushort)entries[i, 0]); writer.Write((ushort)entries[i, 1]);
                        writer.Write(1); writer.Write(entries[i, 2]);
                    }
                    writer.Write(frame == 0 ? start + stride : 0);
                    writer.Write(frame == 0 ? 300 : 100); writer.Write(1);
                    writer.Write(frame == 0 ? 150 : 50); writer.Write(1);
                    writer.Write((ushort)0);
                }
                return stream.ToArray();
            }
        }

        private static string TestStream(string body)
        { return "<< /Length " + body.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + body + "endstream"; }

        private static async Task TestViewingFallback(string output)
        {
            const string drawing = "0 .4 .5 rg 20 20 40 30 re f\n";
            var objects = new[] {
                "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 5 0 R >>",
                "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 4000 3000] /Contents 4 0 R >>",
                "<< /Length " + drawing.Length + " >>\nstream\n" + drawing + "endstream",
                "<< /Type /StructTreeRoot /K 6 0 R >>", "<< /Type /StructElem /S /P /P 7 0 R >>",
                "null", "null", "null", "null", "<< /Title (Fallback fixture) >>", "<<%\n>>"
            };
            var token = CancellationToken.None;
            byte[] initial = Feasibility.BuildClassic(objects);
            int padding = 417000 - initial.Length;
            objects[11] = "<<%" + new string('a', padding) + "\n>>";
            byte[] bytes = Feasibility.BuildClassic(objects);
            if (bytes.Length != 417000)
            {
                objects[11] = "<<%" + new string('a', padding + 417000 - bytes.Length) + "\n>>";
                bytes = Feasibility.BuildClassic(objects);
            }
            Require(bytes.Length == 417000, "The fallback fixture size changed.");
            File.WriteAllBytes(Path.Combine(output, "viewing-only-417kb.pdf"), bytes);
            var document = await SandboxDocument.Open(bytes, token);
            Require(document.Snapshot.PageCount == 1 && document.Snapshot.InspectionError != null &&
                document.Snapshot.Tags.Length == 0, "Unsupported PDF structure did not open in viewing mode.");
            var display = await document.Display(0, 1, 0, token, initial: true);
            using (display.Image)
                Require(display.Zoom < 1 && (long)display.Image.Width * display.Image.Height <= 16000000 &&
                    display.Regions.Length == 0 && display.TextAreas.Length == 0,
                    "The oversized reading-mode page did not render at a bounded initial zoom.");
            var thumbnails = await document.Thumbnails(0, 1, token);
            using (var thumbnail = thumbnails.Single())
                Require(thumbnail.Width > 0, "Reading-mode PDF thumbnail could not be displayed.");
            try
            {
                await document.Apply(new WorkerEdit { Kind = "language", Value = "en-US" }, token);
                throw new InvalidOperationException("Viewing-only PDF accepted an edit.");
            }
            catch (InvalidDataException) { Require(document.Count == 0, "An invalid edit changed the reading-mode draft."); }
        }

        private static async Task TestDirectText(string output)
        {
            var token = CancellationToken.None;
            var source = Feasibility.Fixture();
            var document = await SandboxDocument.Open(source, token);
            var initial = await document.Display(0, 1, 0, token);
            using (initial.Image)
            {
                var area = initial.TextAreas.Single();
                Require(area.Text == "Pagivault fixture" && area.Bounds.Contains(95, 282), "Editable PDF text bounds were not detected.");
                var edited = await document.Apply(new WorkerEdit { Kind = "replace-text", Page = 0, Number = area.Id,
                    Value = "Pagivault edit" }, token, 0);
                using (edited.Image)
                    Require(edited.TextAreas.Single().Text == "Pagivault edit" &&
                        !PdfEdits.RasterDigest(edited.Image).SequenceEqual(PdfEdits.RasterDigest(initial.Image)),
                        "Text replacement failed to update the draft raster and hit area.");
                var undo = await document.ChangeHistory(false, token, 0);
                using (undo.Image)
                    Require(undo.TextAreas.Single().Text == area.Text &&
                        PdfEdits.RasterDigest(undo.Image).SequenceEqual(PdfEdits.RasterDigest(initial.Image)),
                        "Undo did not restore original PDF text and appearance.");
                var redo = await document.ChangeHistory(true, token, 0);
                using (redo.Image) Require(redo.TextAreas.Single().Text == "Pagivault edit", "Redo did not restore the edited text.");
                try
                {
                    await document.Apply(new WorkerEdit { Kind = "replace-text", Page = 0, Number = area.Id,
                        Value = new string('W', 75) }, token, 0);
                    throw new InvalidOperationException("An overwide replacement was accepted.");
                }
                catch (InvalidDataException) { Require(document.Count == 1, "A rejected replacement modified the draft."); }
            }
            await document.Apply(new WorkerEdit { Kind = "box", Page = 0, X = .30, Y = .13, Width = .28, Height = .09 }, token);
            var path = Path.Combine(output, "direct-text-edited.pdf");
            await document.Save(path, token);
            var bytes = ClassicPdf.ReadFile(path);
            Require(bytes.Take(source.Length).SequenceEqual(source), "Direct edits did not preserve the source revision.");
            var reopened = await SandboxDocument.Open(bytes, token);
            Require((await reopened.ExportText(-1, token)).Single().Text == "Pagivault edit",
                "Saved PDF did not contain the replacement as recoverable text.");
        }

        private static async Task TestMarkupAndFormats(string output)
        {
            var token = CancellationToken.None;
            var fixture = Feasibility.Fixture();
            var document = await SandboxDocument.Open(fixture, token);
            var note = new WorkerEdit { Kind = "note", Value = "Reviewed (A & B)", Page = 0, X = 0.15, Y = 0.17 };
            var box = new WorkerEdit { Kind = "box", Page = 0, X = 0.12, Y = 0.14, Width = 0.46, Height = 0.12 };
            using (var original = await document.Render(0, 1, 0, token))
            {
                var initial = PdfEdits.RasterDigest(original);
                using (var draft = (await document.Apply(note, token, 0)).Image)
                    Require(!PdfEdits.RasterDigest(draft).SequenceEqual(initial), "Note was absent in draft preview.");
                using (var draft = (await document.ChangeHistory(false, token, 0)).Image)
                    Require(PdfEdits.RasterDigest(draft).SequenceEqual(initial), "Undo did not restore the original page appearance.");
                using (var draft = (await document.ChangeHistory(true, token, 0)).Image)
                    Require(!PdfEdits.RasterDigest(draft).SequenceEqual(initial), "Redo did not restore the note.");
                await document.Apply(box, token);
                var destination = Path.Combine(output, "visible-markup.pdf");
                await document.Save(destination, token);
                byte[] saved = ClassicPdf.ReadFile(destination);
                Require(fixture.SequenceEqual(saved.Take(fixture.Length)), "Visible edit did not preserve the original PDF revision.");
                var reopened = new ClassicPdf(saved);
                var figure = PdfEdits.Flatten(reopened.Tags).Single(tag => tag.Role == "Figure");
                Require(PageMapping.Find(reopened, figure, original.Size).HasValue, "Markup broke existing figure mapping.");
                var page = reopened.Resolve(reopened.Pages[0]);
                var form = page.Get("Resources").Get("XObject").Get("PagivaultMarkup");
                string commands = PdfSyntax.Bytes.GetString(reopened.DecodedStream(form, 65536));
                Require(commands.Contains(" re S") && commands.Contains("52657669657765642028412026204229"), "Both markup operations must persist.");
            }
            try
            {
                await document.Apply(new WorkerEdit { Kind = "note", Value = "Too near the edge", X = 0.999, Y = 0.1 }, token);
                throw new InvalidOperationException("Out-of-bounds text placement was accepted.");
            }
            catch (InvalidDataException)
            {
                Require(document.Count == 2 && !document.CanRedo, "An invalid mark changed the edit journal.");
            }
            foreach (string extension in new[] { ".png", ".jpg" })
            {
                string image = Path.Combine(output, "page-export" + extension);
                await DocumentExport.Save(document, image, 0, token);
                using (var decoded = Image.FromFile(image))
                    Require(decoded.Size == new Size(600, 720) &&
                        decoded.RawFormat.Guid == (extension == ".png" ? ImageFormat.Png.Guid : ImageFormat.Jpeg.Guid),
                        "Raster export has incorrect dimensions or format.");
            }
            var complex = await SandboxDocument.Open(Complex(), token);
            foreach (string extension in new[] { ".txt", ".html", ".docx" })
                await DocumentExport.Save(complex, Path.Combine(output, "text-export" + extension), -1, token);
            Require(File.ReadAllText(Path.Combine(output, "text-export.txt")).Contains("Test Methodology"),
                "Plain text export lost supported content.");
            Require(File.ReadAllText(Path.Combine(output, "text-export.html")).Contains("<h3>Test Methodology</h3>"),
                "HTML export did not preserve a heading.");
            using (var input = File.OpenRead(Path.Combine(output, "text-export.docx")))
            using (var zip = new ZipArchive(input, ZipArchiveMode.Read))
            {
                Require(zip.GetEntry("[Content_Types].xml") != null && zip.GetEntry("_rels/.rels") != null && zip.Entries.Count == 3,
                    "Word export is missing required package entries.");
                var xml = new XmlDocument { XmlResolver = null };
                using (var part = zip.GetEntry("word/document.xml").Open()) xml.Load(part);
                Require(xml.DocumentElement.InnerText.Contains("Test Methodology") &&
                    xml.GetElementsByTagName("outlineLvl", xml.DocumentElement.NamespaceURI).Count == 1,
                    "Word export failed to preserve editable heading text.");
            }
            const string cmap = "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n" +
                "1 beginbfchar\n<41> <03A9>\nendbfchar\n1 beginbfrange\n<42> <43> <0031>\nendbfrange\n" +
                "1 beginbfrange\n<44> <45> [<D83DDE00> <00660069>]\nendbfrange\n";
            const string text = "BT /F1 12 Tf 24 100 Td (AB) Tj (CDE) Tj ET\n";
            var untagged = Feasibility.BuildClassic(new[]
            {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 200] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
                "<< /Length " + text.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + text + "endstream",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /ToUnicode 6 0 R >>",
                "<< /Length " + cmap.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + cmap + "endstream",
                "null", "null", "null", "null", "<< /Title (Unicode mapping fixture) >>"
            });
            var unicode = await SandboxDocument.Open(untagged, token);
            var exportedText = await unicode.ExportText(0, token);
            Require(exportedText.Single().Text == "\u03A912\U0001F600fi",
                "Text export did not recover adjacent runs and Unicode font-map ranges.");
        }

        private static async Task TestModern(string output)
        {
            var original = Modern(new ClassicPdf(Feasibility.Fixture()));
            File.WriteAllBytes(Path.Combine(output, "modern.pdf"), original);
            var pdf = new ClassicPdf(original);
            var tags = PdfEdits.Flatten(pdf.Tags).ToArray();
            Require(tags.Length == 3 && tags[1].Mcid == 0 && tags[2].Role == "P", "Compressed objects did not resolve.");
            var journal = new EditJournal(pdf);
            journal.Apply(edit => edit.FigureAlt(tags[1], "Teal figure"));
            journal.Apply(edit => edit.FigureAlt(tags[1], "Filled teal rectangle"));
            journal.Apply(edit => edit.ActualText(tags[2], "Replacement — text"));
            journal.Apply(edit => edit.Move(tags[1], 1));
            journal.Undo();
            Require(journal.Preview.Tags.Single().Children[0].Role == "Figure" && journal.CanRedo, "Undo did not restore modern sibling order.");
            journal.Redo();
            Require(journal.Preview.Tags.Single().Children[1].Role == "Figure", "Redo did not restore modern sibling order.");
            using (var renderer = await WindowsRenderer.Open(original))
            {
                using (var bitmap = await renderer.Render(0, 1))
                    Require(PageMapping.Find(pdf, tags[1], bitmap.Size).HasValue, "Flate-compressed marked rectangle did not map.");
                var export = Path.Combine(output, "modern-edited.pdf");
                await journal.Save(export, renderer);
                var result = File.ReadAllBytes(export);
                var reopened = new ClassicPdf(result);
                Require(result.Take(original.Length).SequenceEqual(original) &&
                    reopened.Tags.Single().Children[1].Dictionary.Get("Alt").Text == "Filled teal rectangle" &&
                    reopened.Tags.Single().Children[0].Dictionary.Get("ActualText").Text == "Replacement — text",
                    "Modern incremental edit did not preserve original bytes and final text values.");
            }
        }

        private static void TestAnalysis(string output)
        {
            var source = Complex();
            File.WriteAllBytes(Path.Combine(output, "tagged-table-caption.pdf"), source);
            var pdf = new ClassicPdf(source);
            var structure = pdf.Catalog.Get("StructTreeRoot");
            var mapped = pdf.Replace(pdf.Resolve(structure), "RoleMap", "<< /H1 /P >>");
            File.WriteAllBytes(Path.Combine(output, "mapped-heading.pdf"),
                pdf.Incremental(new Dictionary<int, string> { { structure.Number, mapped } }));
            File.WriteAllBytes(Path.Combine(output, "unset-header-scope.pdf"), Complex(false));
            var header = ClassicPdf.Reference(15, 0);
            var shared = pdf.Replace(pdf.Resolve(header), "A", "21 0 R");
            File.WriteAllBytes(Path.Combine(output, "indirect-header-attributes.pdf"), pdf.Incremental(
                new Dictionary<int, string> { { 15, shared }, { 21, "<< /O /Table /Scope /Column >>" } }));
            WriteSpanFixtures(pdf, output);
            WriteMarkedContentFixtures(pdf, output);
            WriteFormOwnerFixtures(pdf, output);
            WriteAnnotationOwnerFixtures(pdf, output);
            WriteAssociatedFileFixtures(pdf, output);
            WriteTagInspectionFixtures(pdf, output);
            WriteLinkBindingFixtures(pdf, output);
            WriteLinkReviewFixtures(pdf, output);
            WriteAnnotationTabOrderFixtures(pdf, output);
            WriteAccessibleFormFixtures(pdf, output);
            var owners = pdf.Resolve(ClassicPdf.Reference(20, 0));
            var mismatched = pdf.Replace(owners, "Nums", "[3 [8 0 R null 9 0 R 16 0 R 42]]");
            File.WriteAllBytes(Path.Combine(output, "parent-tree-mismatches.pdf"),
                pdf.Incremental(new Dictionary<int, string> { { 20, mismatched } }));
            var duplicated = PdfSyntax.Bytes.GetString(pdf.PageContentBytes(0)) + "/Span <</MCID 1>> BDC EMC\n";
            string duplicateContent = "<< /Length " + duplicated.Length.ToString(CultureInfo.InvariantCulture) +
                " >>\nstream\n" + duplicated + "endstream";
            File.WriteAllBytes(Path.Combine(output, "parent-tree-duplicate-sequence.pdf"),
                pdf.Incremental(new Dictionary<int, string> { { 4, duplicateContent }, { 20, mismatched } }));
            File.WriteAllBytes(Path.Combine(output, "parent-tree-shared-key.pdf"),
                pdf.Incremental(new Dictionary<int, string> { { 20, mismatched }, { 21, "<< /StructParent 3 >>" } }));
            File.WriteAllBytes(Path.Combine(output, "tag-reparent-source.pdf"), pdf.Incremental(SectionFixture(pdf)));
            var emptyContainer = SectionFixture(pdf);
            emptyContainer[24] = "<< /Type /StructElem /S /Art /P 7 0 R >>";
            File.WriteAllBytes(Path.Combine(output, "tag-empty-no-kids.pdf"), pdf.Incremental(emptyContainer));
            emptyContainer[27] = "<< /SE 24 0 R >>";
            File.WriteAllBytes(Path.Combine(output, "tag-empty-referenced.pdf"), pdf.Incremental(emptyContainer));
            emptyContainer.Remove(27);
            emptyContainer[24] = "<< /Type /StructElem /S /Sect /P 7 0 R /K 0 >>";
            File.WriteAllBytes(Path.Combine(output, "tag-empty-claims-content.pdf"), pdf.Incremental(emptyContainer));
            emptyContainer[24] = "<< /Type /StructElem /S /Sect /P 7 0 R /ID (referenced-section) >>";
            File.WriteAllBytes(Path.Combine(output, "tag-empty-with-id.pdf"), pdf.Incremental(emptyContainer));
            File.WriteAllBytes(Path.Combine(output, "orphan-tags-source.pdf"), pdf.Incremental(new Dictionary<int, string> {
                { 28, "<< /Type /StructElem /S /P /P 7 0 R >>" },
                { 29, "<< /S /Span /P 7 0 R >>" },
                { 30, "<< /S /URI /P 3 0 R >>" },
                { 31, "<< /S /Span /P 7 1 R >>" },
            }));
            var referencedContainer = SectionFixture(pdf);
            referencedContainer[7] = pdf.Replace(pdf.Resolve(ClassicPdf.Reference(7, 0)), "K", "[8 0 R 12 0 R 13 0 R 24 0 R]");
            referencedContainer[9] = pdf.Replace(pdf.Resolve(ClassicPdf.Reference(9, 0)), "P", "24 0 R");
            referencedContainer[24] = "<< /Type /StructElem /S /Sect /P 7 0 R /K [9 0 R] >>";
            referencedContainer[27] = "<< /SE 24 0 R >>";
            File.WriteAllBytes(Path.Combine(output, "tag-container-referenced.pdf"), pdf.Incremental(referencedContainer));
            WriteHeaderAssociationFixtures(pdf, output);
            WriteHeadingBatchFixture(pdf, output);
            WriteSemanticFixtures(pdf, output);
            var table = PdfEdits.Flatten(pdf.Tags).Single(tag => tag.Role == "TH");
            Require(ClassicPdf.Named(DocumentAnalysis.TableAttribute(pdf, table, "Scope"), "Column"), "Table header scope missing.");
            var rules = DocumentAnalysis.Validate(pdf);
            Require(rules.Any(row => row.Rule == "PV-HEADING") && rules.Any(row => row.Rule == "PV-FIGURE") &&
                !rules.Any(row => row.Rule == "PV-TABLE-HEADERS"), "Validation did not report expected evidence.");
            var privacy = PrivacyInspection.Scan(pdf);
            Require(privacy.Any(row => row.Type == "Embedded file") && privacy.Any(row => row.Entry == "/URI") &&
                privacy.Any(row => row.Entry == "/Author") && !Cli.Json(privacy).Contains("Private Fixture Name"),
                "Privacy inspection omitted object evidence or exposed the metadata value.");
            var suggestions = LocalSuggestions.Analyze(pdf);
            Require(suggestions.Any(item => item.Kind == "Figure description" && item.EvidenceObject == "9 0 R" &&
                item.EvidenceText == "Figure 7: Blue rectangle showing baseline"), "Caption suggestion did not quote verified marked text.");
            Require(!LocalSuggestions.Analyze(new ClassicPdf(Feasibility.Fixture())).Any(item => item.Kind == "Figure description"),
                "Classifier produced an unsupported figure suggestion.");
            var predictor = new TextClassifier();
            Require(predictor.Classify("Figure 9: Violet sample area").Label == "Caption" &&
                predictor.Classify("The operator records three readings for each sample.").Label == "Body",
                "Unseen text controls were misclassified.");
            foreach (var extension in new[] { ".json", ".md", ".html" })
            {
                string path = Path.Combine(output, "validation" + extension);
                Reports.Export(pdf, path);
                Require(File.ReadAllText(path).Contains("PV-FIGURE"), "Exported report omitted figure evidence.");
            }
        }

        private static void WriteMarkedContentFixtures(ClassicPdf pdf, string output)
        {
            const string form = " /Type /XObject /Subtype /Form /BBox [0 0 10 10]";
            var page = pdf.Resolve(ClassicPdf.Reference(3, 0));
            var contents = pdf.Replace(page, "Contents", "[4 0 R 25 0 R]");
            var dictionary = PdfSyntax.Bytes.GetBytes(contents);
            var pageWithForms = pdf.Replace(new PdfSyntax(dictionary, 0, dictionary.Length).Read(), "Resources",
                "<< /XObject << /A 26 0 R /B 27 0 R /C 28 0 R >> >>");
            var edits = new Dictionary<int, string> {
                { 3, pageWithForms },
                { 4, MarkedStream("/P << /MCID 0 >> BDC 0 0 10 10 re f\n") },
                { 25, MarkedStream("EMC\n/Span << /MCID 0 >> BDC EMC\n/Artifact BMC /C Do 0 0 10 10 re f EMC\n/A Do /A Do /B Do\n0 0 m 2 2 l S\n") },
                { 26, MarkedStream("/P /Named BDC 0 0 10 10 re f EMC\n", form + " /Resources << /Properties << /Named 29 0 R >> >>") },
                { 27, MarkedStream("/P << /MCID 0 >> BDC EMC\n/P << /MCID 0 >> BDC EMC\n/P << /MCID -1 >> BDC EMC\n" +
                    "/P << /MCID 2.5 >> BDC EMC\n/P << /MCID 5 >> DP\n", form) },
                { 28, MarkedStream("0 0 10 10 re f\n", form) },
                { 29, "<< /MCID 0 >>" }
            };
            File.WriteAllBytes(Path.Combine(output, "marked-content-scopes.pdf"), pdf.Incremental(edits));
            edits[25] = MarkedStream("EMC\n/Artifact BMC /C Do EMC\n/A Do /A Do\n");
            File.WriteAllBytes(Path.Combine(output, "marked-content-clean.pdf"), pdf.Incremental(edits));
            edits[25] = MarkedStream("EMC\n/B Do BI /W 1 /H 1 /BPC 8 /CS /G ID x EI\n");
            edits[27] = MarkedStream("/B Do\n", form);
            File.WriteAllBytes(Path.Combine(output, "marked-content-incomplete.pdf"), pdf.Incremental(edits));
        }

        private static void WriteFormOwnerFixtures(ClassicPdf pdf, string output)
        {
            const string form = " /Type /XObject /Subtype /Form /BBox [0 0 10 10]";
            var page = pdf.Resolve(ClassicPdf.Reference(3, 0));
            var edits = new Dictionary<int, string> {
                { 3, pdf.Replace(page, "Resources", "<< /XObject << /A 26 0 R /B 27 0 R >> >>") },
                { 4, MarkedStream("/A Do /B Do\n") },
                { 7, "<< /Type /StructElem /S /Document /P 6 0 R /K [30 0 R 31 0 R] /Pg 3 0 R >>" },
                { 20, "<< /Nums [8 29 0 R 9 31 0 R] >>" },
                { 26, MarkedStream("/P << /MCID 0 >> BDC 0 0 10 10 re f EMC\n", form + " /StructParents 8") },
                { 27, MarkedStream("0 0 10 10 re f\n", form + " /StructParent 9") },
                { 29, "[30 0 R]" },
                { 30, "<< /Type /StructElem /S /P /P 7 0 R /K << /Type /MCR /Stm 26 0 R /MCID 0 >> >>" },
                { 31, "<< /Type /StructElem /S /Figure /P 7 0 R /K [33 0 R] >>" },
                { 33, "<< /Type /OBJR /Obj 27 0 R /Pg 3 0 R >>" }
            };
            File.WriteAllBytes(Path.Combine(output, "form-owners-clean.pdf"), pdf.Incremental(edits));
            edits[29] = "[null % keep this comment\n]";
            File.WriteAllBytes(Path.Combine(output, "form-repair-indirect.pdf"), pdf.Incremental(edits));
            edits[38] = "<< /Alias 29 0 R >>";
            File.WriteAllBytes(Path.Combine(output, "form-repair-shared-array.pdf"), pdf.Incremental(edits));
            edits.Remove(38);
            edits[20] = "<< /Nums [8 [null % keep this comment\n] 9 31 0 R] >>";
            File.WriteAllBytes(Path.Combine(output, "form-repair-direct.pdf"), pdf.Incremental(edits));
            edits[20] = "<< /Limits [8 9] /Nums [8 [null] 9 31 0 R] >>";
            edits[19] = "<< /Type /Annot /Subtype /Link /Rect [20 20 30 30] /StructParent 4 >>";
            edits[7] = "<< /Type /StructElem /S /Document /P 6 0 R /K [30 0 R 31 0 R 32 0 R] /Pg 3 0 R >>";
            edits[32] = "<< /Type /StructElem /S /Link /P 7 0 R /K << /Type /OBJR /Obj 19 0 R >> >>";
            File.WriteAllBytes(Path.Combine(output, "mixed-owner-repair.pdf"), pdf.Incremental(edits));
            edits.Remove(32);
            edits.Remove(19);
            edits[7] = "<< /Type /StructElem /S /Document /P 6 0 R /K [30 0 R 31 0 R] /Pg 3 0 R >>";
            edits[20] = "<< /Nums [8 [null % keep this comment\n] 9 31 0 R] >>";
            edits[19] = "<< /Type /Annot /Subtype /Stamp /Rect [20 20 30 30] /AP << /N 26 0 R >> >>";
            File.WriteAllBytes(Path.Combine(output, "form-repair-appearance-reuse.pdf"), pdf.Incremental(edits));
            edits[19] = "<< /Type /Annot /Subtype /Stamp /Rect [20 20 30 30] /AP << /N 39 0 R >> >>";
            edits[39] = MarkedStream("/A Do\n", form + " /Resources << /XObject << /A 26 0 R >> >>");
            File.WriteAllBytes(Path.Combine(output, "form-repair-nested-appearance-reuse.pdf"), pdf.Incremental(edits));
            edits.Remove(39);
            edits.Remove(19);
            edits[4] = MarkedStream("/Outer Do /Outer Do /B Do\n");
            edits[3] = pdf.Replace(page, "Resources", "<< /XObject << /B 27 0 R /Outer 36 0 R >> >>");
            edits[36] = MarkedStream("/A Do\n", form + " /Resources << /XObject << /A 26 0 R >> >>");
            File.WriteAllBytes(Path.Combine(output, "form-repair-nested-reuse.pdf"), pdf.Incremental(edits));
            edits.Remove(36);
            edits[3] = pdf.Replace(page, "Resources", "<< /XObject << /A 26 0 R /B 27 0 R >> >>");
            edits[4] = MarkedStream("/Artifact BMC /A Do EMC /B Do\n");
            File.WriteAllBytes(Path.Combine(output, "form-repair-covered.pdf"), pdf.Incremental(edits));
            edits[4] = MarkedStream("/A Do /B Do\n");
            edits[20] = "<< /Nums [8 [null 30 0 R] 9 31 0 R] >>";
            edits[26] = MarkedStream("/P << /MCID 0 >> BDC EMC /P << /MCID 1 >> BDC EMC\n", form + " /StructParents 8");
            edits[30] = "<< /Type /StructElem /S /P /P 7 0 R /K [<< /Type /MCR /Stm 26 0 R /MCID 0 >> << /Type /MCR /Stm 26 0 R /MCID 1 >>] >>";
            File.WriteAllBytes(Path.Combine(output, "form-repair-explicit.pdf"), pdf.Incremental(edits));
            edits[26] = MarkedStream("/P << /MCID 0 >> BDC 0 0 10 10 re f EMC\n", form + " /StructParents 8");
            edits[30] = "<< /Type /StructElem /S /P /P 7 0 R /K << /Type /MCR /Stm 26 0 R /MCID 0 >> >>";
            edits[29] = "[30 0 R]";
            edits[20] = "<< /Nums [8 29 0 R 9 31 0 R] >>";
            edits[27] = MarkedStream("0 0 10 10 re f\n", form + " /StructParent 8");
            File.WriteAllBytes(Path.Combine(output, "form-owners-shared-key.pdf"), pdf.Incremental(edits));
            edits[27] = MarkedStream("0 0 10 10 re f\n", form + " /StructParent 9");
            edits[7] = "<< /Type /StructElem /S /Document /P 6 0 R /K [30 0 R 31 0 R 32 0 R 34 0 R] /Pg 3 0 R >>";
            edits[20] = "<< /Nums [8 29 0 R 9 31 0 R 10 [34 0 R]] >>";
            edits[26] = MarkedStream("/P << /MCID 0 >> BDC EMC /P << /MCID 2 >> BDC EMC /P << /MCID 2 >> BDC EMC\n" +
                "/P << /MCID 3 >> BDC EMC /P << /MCID 4 >> BDC EMC /P << /MCID 5 >> BDC EMC\n", form + " /StructParents 8");
            edits[28] = MarkedStream("/P << /MCID 0 >> BDC EMC\n", form + " /StructParents 10");
            edits[29] = "[30 0 R 30 0 R 31 0 R null 32 1 R null]";
            edits[30] = "<< /Type /StructElem /S /P /P 7 0 R /K [<< /Type /MCR /Stm 26 0 R /MCID 0 >> 35 0 R] >>";
            edits[32] = "<< /Type /StructElem /S /P /P 7 0 R /K [<< /Type /MCR /Stm 26 0 R /MCID 2 >> " +
                "<< /Type /MCR /Stm 26 0 R /MCID 3 >> << /Type /MCR /Stm 26 0 R /MCID 4 >>] >>";
            edits[34] = "<< /Type /StructElem /S /P /P 7 0 R /K << /Type /MCR /Stm 28 0 R /Pg 3 0 R /MCID 0 >> >>";
            edits[35] = "<< /Type /MCR /Stm 26 0 R /MCID 1 >>";
            File.WriteAllBytes(Path.Combine(output, "form-owners-mismatches.pdf"), pdf.Incremental(edits));
        }

        private static void WriteAnnotationOwnerFixtures(ClassicPdf pdf, string output)
        {
            const string form = " /Type /XObject /Subtype /Form /BBox [0 0 10 10]";
            const string stamp = "<< /Type /Annot /Subtype /Stamp /Rect [20 20 30 30] /AP << /N << /On 27 0 R /Off 28 0 R >> /R 28 0 R >> ";
            var page = pdf.Resolve(ClassicPdf.Reference(3, 0));
            var edits = new Dictionary<int, string> {
                { 3, pdf.Replace(page, "Annots", "[19 0 R 26 0 R]") },
                { 4, MarkedStream("q Q\n") },
                { 7, "<< /Type /StructElem /S /Document /P 6 0 R /Pg 3 0 R /K [30 0 R 31 0 R] >>" },
                { 19, "<< /Type /Annot /Subtype /Link /Rect [2 2 10 10] /P 3 0 R /StructParent 8 >>" },
                { 20, "<< /Nums [8 30 0 R 9 [31 0 R]] >>" },
                { 26, stamp + "/AS /On >>" },
                { 27, MarkedStream("/P << /MCID 0 >> BDC 0 0 10 10 re f EMC\n", form + " /StructParents 9") },
                { 28, MarkedStream("0 0 10 10 re f\n", form) },
                { 30, "<< /Type /StructElem /S /Link /P 7 0 R /K << /Type /OBJR /Obj 19 0 R >> >>" },
                { 31, "<< /Type /StructElem /S /P /P 7 0 R /K [33 0 R] >>" },
                { 33, "<< /Type /MCR /Stm 27 0 R /StmOwn 26 0 R /MCID 0 >>" }
            };
            File.WriteAllBytes(Path.Combine(output, "annotation-owners-clean.pdf"), pdf.Incremental(edits));
            edits[20] = "<< /Nums [8 null % preserve owner comment\n9 [31 0 R]] >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-repair-null.pdf"), pdf.Incremental(edits));
            edits[20] = "<< /Kids [41 0 R 42 0 R] >>";
            edits[41] = "<< /Limits [8 8] /Nums [8 null] >>";
            edits[42] = "<< /Limits [9 9] /Nums [9 [31 0 R]] >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-repair-null-kids.pdf"), pdf.Incremental(edits));
            edits[41] = "<< /Limits [7 7] /Nums [7 null] >>";
            edits[42] = "<< /Limits [9 9] /Kids [43 0 R] >>";
            edits[43] = "<< /Limits [9 9] /Nums [9 [31 0 R]] >>";
            edits[20] = "<< /Limits [7 9] /Kids [41 0 R 42 0 R] >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-repair-branched.pdf"), pdf.Incremental(edits));
            edits[19] = "<< /Type /Annot /Subtype /Link /Rect [2 2 10 10] /P 3 0 R >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-repair-branched-allocate.pdf"), pdf.Incremental(edits));
            edits[19] = "<< /Type /Annot /Subtype /Link /Rect [2 2 10 10] /P 3 0 R /StructParent 8 >>";
            edits[41] = "<< /Limits [7 8] /Nums [7 null] >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-repair-missing-kids.pdf"), pdf.Incremental(edits));
            edits.Remove(41);
            edits.Remove(42);
            edits.Remove(43);
            edits[20] = "<< /Limits [9 9] /Nums [9 [31 0 R]] >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-repair-missing.pdf"), pdf.Incremental(edits));
            edits[26] = stamp + "/AS /On /StructParent 8 >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-repair-shared-key.pdf"), pdf.Incremental(edits));
            edits[26] = stamp + "/AS /On >>";
            edits[19] = "<< /Type /Annot /Subtype /Link /Rect [2 2 10 10] /P 3 0 R >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-repair-allocate.pdf"), pdf.Incremental(edits));
            edits[3] = pdf.Replace(page, "Annots", "[19 0 R 26 0 R 38 0 R]");
            edits[38] = "<< /Type /Annot /Subtype /Link /Rect [30 30 45 45] >>";
            edits[30] = "<< /Type /StructElem /S /Link /P 7 0 R /K [<< /Type /OBJR /Obj 19 0 R >> << /Type /OBJR /Obj 38 0 R >>] >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-repair-two-claims.pdf"), pdf.Incremental(edits));
            edits.Remove(38);
            edits[3] = pdf.Replace(page, "Annots", "[19 0 R 26 0 R]");
            edits[19] = "<< /Type /Annot /Subtype /Link /Rect [2 2 10 10] /P 3 0 R /StructParent 8 >>";
            edits[20] = "<< /Nums [8 30 0 R 9 [31 0 R]] >>";
            edits[30] = "<< /Type /StructElem /S /Link /P 7 0 R /K << /Type /OBJR /Obj 19 0 R >> >>";
            edits[33] = "<< /Type /MCR /Stm 27 0 R /MCID 0 >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-owners-inferred.pdf"), pdf.Incremental(edits));
            edits[3] = pdf.Replace(page, "Annots", "[19 0 R 26 0 R 38 0 R]");
            edits[38] = "<< /Type /Annot /Subtype /Stamp /Rect [50 50 60 60] /AP << /N 27 0 R >> >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-owners-shared.pdf"), pdf.Incremental(edits));
            edits.Remove(38);
            edits[3] = pdf.Replace(page, "Annots", "[19 0 R 26 0 R]");
            edits[26] = stamp + "/AS /Missing >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-owners-missing-state.pdf"), pdf.Incremental(edits));
            edits[26] = stamp + "/AS /On >>";
            edits[19] = "<< /Type /Annot /Subtype /Link /Rect [2 2 10 10] /P 3 0 R >>";
            edits[7] = "<< /Type /StructElem /S /Document /P 6 0 R /Pg 3 0 R /K [31 0 R 32 0 R] >>";
            edits[20] = "<< /Nums [9 [32 0 R] 10 32 0 R 11 [31 0 R]] >>";
            edits[27] = MarkedStream("/P << /MCID 0 >> BDC EMC /P << /MCID 0 >> BDC EMC\n", form + " /StructParents 9");
            edits[31] = "<< /Type /StructElem /S /P /P 7 0 R /K [33 0 R << /Type /MCR /Stm 37 0 R /StmOwn 26 0 R /MCID 0 >>] >>";
            edits[32] = "<< /Type /StructElem /S /Link /P 7 0 R /K << /Type /OBJR /Obj 35 0 R >> >>";
            edits[33] = "<< /Type /MCR /Stm 27 0 R /StmOwn 26 0 R /MCID 0 >>";
            edits[35] = "<< /Type /Annot /Subtype /Link /Rect [40 40 50 50] /StructParent 10 >>";
            edits[37] = MarkedStream("/P << /MCID 0 >> BDC EMC\n", form + " /StructParents 11");
            File.WriteAllBytes(Path.Combine(output, "annotation-owners-mismatches.pdf"), pdf.Incremental(edits));

            var active = Enumerable.Range(100, 270).ToArray();
            var large = new Dictionary<int, string> {
                { 3, pdf.Replace(page, "Annots", "[" + string.Join(" ", active.Select(number => number + " 0 R")) + "]") },
                { 40, "<< /N << " + string.Join(" ", Enumerable.Range(0, 64).Select(number => "/State" + number + " 28 0 R")) + " >> >>" },
                { 28, MarkedStream("0 0 10 10 re f\n", form) }
            };
            foreach (int number in active)
                large[number] = "<< /Subtype /Stamp /Rect [20 20 30 30] /AP 40 0 R /AS /State0 >>";
            File.WriteAllBytes(Path.Combine(output, "annotation-owners-budget.pdf"), pdf.Incremental(large));
        }

        private static void WriteLinkBindingFixtures(ClassicPdf pdf, string output)
        {
            var page = pdf.Resolve(ClassicPdf.Reference(3, 0));
            var edits = new Dictionary<int, string> {
                { 3, pdf.Replace(page, "Annots", "[19 0 R]") },
                { 4, MarkedStream("/Link << /MCID 0 >> BDC BT /F1 12 Tf 20 50 Td (First link label) Tj ET EMC\n" +
                    "/Link << /MCID 1 >> BDC BT /F1 12 Tf 20 25 Td (Second link label) Tj ET EMC\n") },
                { 7, "<< /Type /StructElem /S /Document /P 6 0 R /Pg 3 0 R /K [30 0 R 31 0 R] >>" },
                { 19, "<< /Type /Annot /Subtype /Link /Rect [20 50 110 64] /P 3 0 R /Border [0 0 0] " +
                    "/A << /S /URI /URI (https://example.invalid/test) >> /Contents (Fixture link) >>" },
                { 20, "<< /Limits [3 3] /Nums [3 [30 0 R 31 0 R]] >>" },
                { 30, "<< /Type /StructElem /S /Link /P 7 0 R /K 0 >>" },
                { 31, "<< /Type /StructElem /S /Link /P 7 0 R /K << /Type /MCR /Pg 3 0 R /MCID 1 >> >>" }
            };
            File.WriteAllBytes(Path.Combine(output, "link-binding.pdf"), pdf.Incremental(edits));
            string annotation = edits[19];
            edits[19] = annotation.Replace("(Fixture link)", "[ (Malformed description) ]");
            edits[30] = "<< /Type /StructElem /S /Link /P 7 0 R /K 0 /Alt /Malformed >>";
            File.WriteAllBytes(Path.Combine(output, "link-description-malformed.pdf"), pdf.Incremental(edits));
            edits[19] = annotation.Replace("(Fixture link)", "44 0 R");
            edits[30] = "<< /Type /StructElem /S /Link /P 7 0 R /K 0 /Alt 44 0 R >>";
            edits[44] = "(Shared link label)";
            File.WriteAllBytes(Path.Combine(output, "link-description-shared.pdf"), pdf.Incremental(edits));
            edits.Remove(44);
            edits[19] = annotation;
            edits[30] = "<< /Type /StructElem /S /Link /P 7 0 R /K 0 >>";
            edits[2] = "<< /Type /Pages /Kids [3 0 R 40 0 R] /Count 2 >>";
            edits[31] = "<< /Type /StructElem /S /Link /P 7 0 R /Pg 40 0 R >>";
            edits[40] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>";
            File.WriteAllBytes(Path.Combine(output, "link-binding-other-page.pdf"), pdf.Incremental(edits));
            edits.Remove(2);
            edits.Remove(40);
            edits[31] = "<< /Type /StructElem /S /Link /P 7 0 R /K << /Type /MCR /Pg 3 0 R /MCID 1 >> >>";
            edits[19] = "<< /Type /Annot /Subtype /Link /Rect [20 50 110 64] /P 3 0 R /Border [0 0 0] /Dest [3 0 R /Fit] >>";
            File.WriteAllBytes(Path.Combine(output, "link-binding-dest.pdf"), pdf.Incremental(edits));
            edits[6] = "<< /Type /StructTreeRoot /K 7 0 R >>";
            edits[3] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [19 0 R] >>";
            edits[30] = "<< /Type /StructElem /S /Link /P 7 0 R >>";
            edits[31] = "<< /Type /StructElem /S /Link /P 7 0 R >>";
            edits[4] = MarkedStream("q Q\n");
            File.WriteAllBytes(Path.Combine(output, "link-binding-no-parent-tree.pdf"), pdf.Incremental(edits));
            edits[7] = "<< /Type /StructElem /S /Document /P 6 0 R /K [30 0 R 31 0 R] >>";
            edits[31] = "<< /Type /StructElem /S /Link /P 7 0 R /K 0 >>";
            File.WriteAllBytes(Path.Combine(output, "link-binding-orphan-mcid.pdf"), pdf.Incremental(edits));
        }

        private static void WriteLinkReviewFixtures(ClassicPdf pdf, string output)
        {
            var page = pdf.Resolve(ClassicPdf.Reference(3, 0));
            const string catalog = "<< /Type /Catalog /Pages 2 0 R /Lang (en) /MarkInfo << /Marked true >> /StructTreeRoot 6 0 R " +
                "/Dests << /project [40 0 R /Fit] >> /Names << /Dests 53 0 R >> /URI << /Base (https://example.invalid/help/) >> >>";
            var edits = new Dictionary<int, string> {
                { 1, catalog },
                { 2, "<< /Type /Pages /Kids [3 0 R 40 0 R] /Count 2 >>" },
                { 4, MarkedStream("/Link << /MCID 0 >> BDC BT /F1 12 Tf 20 200 Td (Click) Tj ET EMC\n" +
                    "/Span << /MCID 1 >> BDC BT /F1 12 Tf 50 200 Td (here.) Tj ET EMC\n" +
                    "/Link << /MCID 2 >> BDC BT /F1 12 Tf 20 180 Td (Installation guide) Tj ET EMC\n" +
                    "/Link << /MCID 3 >> BDC BT /F1 12 Tf 20 160 Td (Account settings) Tj ET EMC\n" +
                    "/Link << /MCID 4 >> BDC BT /F1 12 Tf 20 140 Td (More) Tj ET EMC\n") },
                { 6, "<< /Type /StructTreeRoot /K 7 0 R /ParentTree << /Nums [3 [30 0 R 50 0 R 31 0 R 33 0 R 35 0 R] " +
                    "10 30 0 R 11 31 0 R 12 32 0 R 13 33 0 R 14 34 0 R 15 35 0 R 16 36 0 R 17 37 0 R 18 38 0 R] >> /ParentTreeNextKey 19 >>" },
                { 7, "<< /Type /StructElem /S /Document /P 6 0 R /Pg 3 0 R /K [30 0 R 31 0 R 32 0 R 33 0 R 34 0 R 35 0 R 36 0 R 37 0 R 38 0 R] >>" },
                { 40, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 360] >>" },
                { 50, "<< /Type /StructElem /S /Span /P 30 0 R /K << /Type /MCR /Pg 3 0 R /MCID 1 >> >>" },
                { 52, "(Account settings)" },
                { 53, "<< /Names [(account) << /D [40 0 R /Fit] >> (project home) [40 0 R /Fit]] >>" },
                { 54, "<< /R /P /T 54 0 R >>" }
            };
            var labels = new[] {
                "|0 50 0 R", "/Alt (Read more)|2", "/Alt 52 0 R|", "|3", "/ActualText (Account settings)|",
                "/Alt (Project home)|4", "/Alt (project home)|", "|", "/Alt (https://example.invalid/hidden)|"
            };
            var targets = new[] {
                "/Dest [3 0 R /Fit]", "/Dest [40 0 R /XYZ null null 0]", "/A << /S /GoTo /D (account) >>",
                "/Dest [3 0 R /Fit]", "/Dest /project", "/Dest (project home)", "/Dest [40 0 R /Fit]", "/Dest [40 0 R /FitB]", "/Dest [3 0 R /FitBH null]"
            };
            for (int i = 0; i < labels.Length; i++)
            {
                var parts = labels[i].Split('|');
                edits.Add(30 + i, "<< /Type /StructElem /S /Link /P 7 0 R " + parts[0] + " /K [" + parts[1] +
                    " << /Type /OBJR /Pg 3 0 R /Obj " + (60 + i) + " 0 R >>] >>");
                edits.Add(60 + i, "<< /Type /Annot /Subtype /Link /P 3 0 R /Rect [20 50 110 64] /StructParent " +
                    (10 + i) + " " + targets[i] + " >>");
            }
            var valid = Enumerable.Range(60, labels.Length).Select(id => id + " 0 R");
            edits[3] = pdf.Replace(page, "Annots", "[" + string.Join(" ", valid) + "]");
            File.WriteAllBytes(Path.Combine(output, "link-review-clean.pdf"), pdf.Incremental(edits));

            var untagged = new[] {
                "/Dest [99 0 R /Fit]", "/Dest (missing)", "/Dest [3 0 R /Fit] /A << /S /GoTo /D [3 0 R /Fit] >>",
                "/Dest [3 0 R /XYZ null null -1]", "/A << /S /URI /URI (https://bad host/) >>",
                "/A << /S /URI /URI (https://example.invalid/?token=fixture-secret) >>",
                "/A << /S /GoToR /F (external-fixture.pdf) /D [0 /Fit] >>",
                "/A << /S /GoToR /F (external-fixture.pdf) /D [-1 /Fit] >>",
                "/A << /S /JavaScript /JS (inert-script-fixture) >>", "/Dest [3 0 R /FitR 100 0 50 100]",
                "/A << /S /GoTo /D [3 0 R /Fit] /Next << /S /URI /URI (https://example.invalid/next) >> >>",
                "/A << /S /URI /URI (manual.html) >>", "/Dest [3 0 R /FitH]", "/A << /S /URI /URI (file:///C:/external.pdf) >>",
                "", "/Dest [40 0 R /FitH 0]", "/Dest [40 0 R /FitV 12]", "/Dest [40 0 R /FitBV null]",
                "/Dest null /A << /Type null /S /GoTo /D [3 0 R /Fit] /Next null >>", "/A null /Dest [40 0 R /FitR 0 0 200 200]",
                "/A << /S /GoToE /D (Chapter 1) /T << /R /C /N (child.pdf) >> >>",
                "/A << /S /GoToE /D (Chapter 1) >>", "/A << /S /GoToE /D (Chapter 1) /T 54 0 R >>",
                "/A << /S /GoTo /D [3 0 R /Fit] /Next 7 >>"
            };
            for (int i = 0; i < untagged.Length; i++)
                edits.Add(70 + i, "<< /Type /Annot /Subtype /Link /P 3 0 R /Rect [20 25 110 40] " + untagged[i] + " >>");
            var added = Enumerable.Range(70, untagged.Length).Select(id => id + " 0 R");
            edits[3] = pdf.Replace(page, "Annots", "[" + string.Join(" ", valid.Concat(added)) + "]");
            File.WriteAllBytes(Path.Combine(output, "link-review.pdf"), pdf.Incremental(edits));
            edits[53] = "<< /Kids [53 0 R] >>";
            File.WriteAllBytes(Path.Combine(output, "link-review-cyclic-names.pdf"), pdf.Incremental(edits));
        }

        private static void WriteAnnotationTabOrderFixtures(ClassicPdf pdf, string output)
        {
            const string catalog = "<< /Type /Catalog /Pages 2 0 R /Lang (en) /MarkInfo << /Marked true >> /StructTreeRoot 6 0 R";
            const string page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 360] /Contents 4 0 R /Annots 50 0 R";
            const string root = "<< /Type /StructTreeRoot /K 7 0 R /ParentTree << /Nums [10 30 0 R 11 30 0 R 12 31 0 R 13 33 0 R] >> >>";
            var edits = new Dictionary<int, string> {
                { 1, catalog + " >>" },
                { 3, page + " /Tabs /R >>" },
                { 4, MarkedStream("0.2 0.55 0.8 rg 20 150 180 12 re f\n") },
                { 6, root },
                { 7, "<< /Type /StructElem /S /Document /P 6 0 R /Pg 3 0 R /K [30 0 R 33 0 R] >>" },
                { 30, "<< /Type /StructElem /S /Link /P 7 0 R /Alt (Open report) /K 51 0 R >>" },
                { 31, "<< /Type /StructElem /S /Form /P 30 0 R /K << /Type /OBJR /Obj 62 0 R >> >>" },
                { 33, "<< /Type /StructElem /S /Annot /P 7 0 R /K << /Type /OBJR /Pg null /Obj 63 0 R >> >>" },
                { 50, "[61 0 R 64 0 R 60 0 R 63 0 R 62 0 R]" },
                { 51, "[<< /Type /OBJR /Obj 60 0 R >> 31 0 R 52 0 R]" },
                { 52, "<< /Type /OBJR /Pg 3 0 R /Obj 61 0 R >>" },
                { 60, "<< /Type /Annot /Subtype /Link /P 3 0 R /Rect [20 235 100 255] /StructParent 10 /Dest [3 0 R /Fit] >>" },
                { 61, "<< /Type /Annot /Subtype /Link /P 3 0 R /Rect [160 227 245 253] /StructParent 11 /Dest [3 0 R /Fit] >>" },
                { 62, "<< /Type /Annot /Subtype /Widget /P 3 0 R /Rect [20 90 100 111] /StructParent 12 /FT /Tx /T (Reference) /V (Fixture) /DA (/F1 12 Tf 0 g) >>" },
                { 63, "<< /Type /Annot /Subtype /Text /P 3 0 R /Rect [160 85 245 114] /StructParent 13 /Contents (Reviewer note) /Popup 64 0 R >>" },
                { 64, "<< /Type /Annot /Subtype /Popup /P 3 0 R /Rect [145 110 270 215] /Parent 63 0 R /Open false >>" }
            };
            const string form = " /AcroForm << /Fields [62 0 R] /DR << /Font << /F1 5 0 R >> >> /DA (/F1 12 Tf 0 g) >>";
            edits[1] = catalog + form + " >>";
            File.WriteAllBytes(Path.Combine(output, "tab-order.pdf"), pdf.Incremental(edits));
            var pdfTwo = pdf.Incremental(edits);
            Buffer.BlockCopy(PdfSyntax.Bytes.GetBytes("%PDF-2.0"), 0, pdfTwo, 0, 8);
            File.WriteAllBytes(Path.Combine(output, "tab-order-pdf2.pdf"), pdfTwo);
            edits[1] = catalog + form + " /ViewerPreferences << /Direction /R2L >> >>";
            edits[3] = page + " /Tabs /C >>";
            edits[2] = "<< /Type /Pages /Kids [3 0 R] /Count 1 /Rotate 90 >>";
            File.WriteAllBytes(Path.Combine(output, "tab-order-rotated.pdf"), pdf.Incremental(edits));
            edits.Remove(2);
            edits[3] = page + " >>";
            edits[1] = catalog + form + " >>";
            var pdfOld = pdf.Incremental(edits);
            Buffer.BlockCopy(PdfSyntax.Bytes.GetBytes("%PDF-1.4"), 0, pdfOld, 0, 8);
            File.WriteAllBytes(Path.Combine(output, "tab-order-legacy.pdf"), pdfOld);
            edits[1] = catalog + form + " /Version /1.7 >>";
            var pdfOverride = pdf.Incremental(edits);
            Buffer.BlockCopy(PdfSyntax.Bytes.GetBytes("%PDF-1.4"), 0, pdfOverride, 0, 8);
            File.WriteAllBytes(Path.Combine(output, "tab-order-override.pdf"), pdfOverride);
            edits[1] = catalog + form + " >>";
            edits[3] = page + " /Tabs /S >>";
            edits[6] = root.Replace("12 31 0 R", "12 null");
            File.WriteAllBytes(Path.Combine(output, "tab-order-missing-owner.pdf"), pdf.Incremental(edits));
            edits[6] = root;
            edits[50] = "[61 0 R 64 0 R 60 0 R 63 0 R 62 0 R 60 0 R]";
            File.WriteAllBytes(Path.Combine(output, "tab-order-duplicate.pdf"), pdf.Incremental(edits));
            edits[50] = "[61 0 R 64 0 R 60 0 R 63 0 R 62 0 R]";
            edits[1] = catalog + " /AcroForm << /Fields [62 0 R] /XFA 65 0 R >> >>";
            edits[65] = MarkedStream("<xfa/>\n");
            File.WriteAllBytes(Path.Combine(output, "tab-order-xfa.pdf"), pdf.Incremental(edits));
            edits[1] = catalog + form + " >>";
            edits[65] = "<< /Type /Sig /ByteRange [0 1 2 3] >>";
            File.WriteAllBytes(Path.Combine(output, "tab-order-signed.pdf"), pdf.Incremental(edits));

            edits.Remove(65);
            edits[1] = "<< /Type /Catalog /Pages 2 0 R /Lang (en) >>";
            edits[3] = page + " /Tabs /A >>";
            edits[50] = "[70 0 R 71 0 R]";
            edits[70] = "<< /Type /Annot /Subtype /Square /P 3 0 R /Rect [20 20 100 100] /F 4 /AP << /N 72 0 R >> >>";
            edits[71] = "<< /Type /Annot /Subtype /Square /P 3 0 R /Rect [40 40 120 120] /F 4 /AP << /N 73 0 R >> >>";
            const string appearance = " /Type /XObject /Subtype /Form /BBox [0 0 80 80] /Resources << >>";
            edits[72] = MarkedStream("0 0 1 rg 0 0 80 80 re f\n", appearance);
            edits[73] = MarkedStream("1 0 0 rg 0 0 80 80 re f\n", appearance);
            var painted = pdf.Incremental(edits);
            Buffer.BlockCopy(PdfSyntax.Bytes.GetBytes("%PDF-2.0"), 0, painted, 0, 8);
            File.WriteAllBytes(Path.Combine(output, "tab-order-overlap.pdf"), painted);
            edits[50] = "[71 0 R 70 0 R]";
            var reversed = pdf.Incremental(edits);
            Buffer.BlockCopy(PdfSyntax.Bytes.GetBytes("%PDF-2.0"), 0, reversed, 0, 8);
            File.WriteAllBytes(Path.Combine(output, "tab-order-overlap-reversed.pdf"), reversed);
        }

        private static void WriteAccessibleFormFixtures(ClassicPdf pdf, string output)
        {
            const string catalog = "<< /Type /Catalog /Pages 2 0 R /Lang (en) /MarkInfo << /Marked true >> /StructTreeRoot 6 0 R " +
                "/AcroForm << /Fields [14 0 R 62 0 R 63 0 R] /DR << /Font << /F1 5 0 R >> >> /DA (/F1 12 Tf 0 g) >> >>";
            const string root = "<< /Type /StructTreeRoot /K 7 0 R /ParentTree << /Nums [10 30 0 R 11 null 12 33 0 R] >> >>";
            var edits = new Dictionary<int, string> {
                { 1, catalog },
                { 3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 360] /Contents 4 0 R /Annots [60 0 R 61 0 R 62 0 R 63 0 R 64 0 R] >>" },
                { 4, MarkedStream("0.2 0.55 0.8 rg 20 150 180 12 re f\n") },
                { 6, root },
                { 7, "<< /Type /StructElem /S /Document /P 6 0 R /Pg 3 0 R /K [30 0 R 31 0 R 32 0 R 33 0 R] >>" },
                { 14, "<< /T (Customer) /FT /Tx /TU (Group tooltip) /Kids [42 0 R 43 0 R] >>" },
                { 30, "<< /Type /StructElem /S /Form /P 7 0 R /K << /Type /OBJR /Obj 60 0 R >> >>" },
                { 31, "<< /Type /StructElem /S /Form /P 7 0 R >>" },
                { 32, "<< /Type /StructElem /S /Form /P 7 0 R /K << /Type /OBJR /Obj 62 0 R >> >>" },
                { 33, "<< /Type /StructElem /S /Form /P 7 0 R /Alt (Tagged field description) /K << /Type /OBJR /Obj 63 0 R >> >>" },
                { 42, "<< /Parent 14 0 R /T (Name) /TU <FEFF004E006F006D00E9> /TM (export_name) /V (PRIVATE ENTRY) /Kids [60 0 R 61 0 R] >>" },
                { 43, "<< /Parent 14 0 R /T (Optional) >>" },
                { 60, "<< /Type /Annot /Subtype /Widget /Parent 42 0 R /P 3 0 R /Rect [20 250 110 270] /StructParent 10 >>" },
                { 61, "<< /Type /Annot /Subtype /Widget /Parent 42 0 R /P 3 0 R /Rect [140 250 230 270] >>" },
                { 62, "<< /Type /Annot /Subtype /Widget /P 3 0 R /Rect [20 195 110 220] /FT /Btn /Ff 65536 /T (Send) " +
                    "/TU (Action help) /MK << /CA (Send request) >> /Contents (Button description) /AA << /U << /S /JavaScript /JS (PRIVATE ACTION) >> >> /StructParent 11 >>" },
                { 63, "<< /Type /Annot /Subtype /Widget /P 3 0 R /Rect [140 195 230 220] /FT /Tx /T (InternalOnly) /StructParent 12 >>" },
                { 64, "<< /Type /Annot /Subtype /Widget /P 3 0 R /Rect [20 90 110 110] >>" }
            };
            File.WriteAllBytes(Path.Combine(output, "accessible-form.pdf"), pdf.Incremental(edits));
            edits[6] = "<< /Type /StructTreeRoot /K 7 0 R /ParentTree 50 0 R >>";
            edits[50] = "<< /Nums [10 30 0 R 11 null 12 33 0 R] >>";
            File.WriteAllBytes(Path.Combine(output, "accessible-form-indirect.pdf"), pdf.Incremental(edits));
            edits.Remove(50);
            edits[6] = root;
            edits[43] = "<< /Parent 14 0 R /T (Optional) /Kids [14 0 R] >>";
            File.WriteAllBytes(Path.Combine(output, "accessible-form-cycle.pdf"), pdf.Incremental(edits));
            edits[43] = "<< /Parent 14 0 R /T (Name) >>";
            File.WriteAllBytes(Path.Combine(output, "accessible-form-duplicate.pdf"), pdf.Incremental(edits));
            edits[43] = "<< /Parent 14 0 R /T (Optional) >>";
            edits[6] = root.Replace("11 null", "11 30 0 R");
            File.WriteAllBytes(Path.Combine(output, "accessible-form-conflict.pdf"), pdf.Incremental(edits));
            edits[6] = "<< /Type /StructTreeRoot /K 7 0 R >>";
            foreach (int number in new[] { 30, 32, 33 }) edits[number] = "<< /Type /StructElem /S /Form /P 7 0 R >>";
            foreach (int number in new[] { 60, 62, 63 })
                edits[number] = edits[number].Replace(" /StructParent " + (number == 60 ? 10 : number == 62 ? 11 : 12), "");
            File.WriteAllBytes(Path.Combine(output, "accessible-form-no-tree.pdf"), pdf.Incremental(edits));
        }

        private static string MarkedStream(string content, string fields = "")
        {
            return "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + fields + " >>\nstream\n" + content + "endstream";
        }

        private static void WriteSpanFixtures(ClassicPdf pdf, string output)
        {
            var table = pdf.Resolve(ClassicPdf.Reference(13, 0));
            var row = pdf.Resolve(ClassicPdf.Reference(14, 0));
            var header = pdf.Resolve(ClassicPdf.Reference(15, 0));
            var common = new Dictionary<int, string> {
                { 13, pdf.Replace(table, "K", "[14 0 R 21 0 R]") },
                { 15, pdf.Replace(header, "A", "<< /O /Table /Scope /Column >>") },
                { 21, "<< /Type /StructElem /S /TR /P 13 0 R /K [22 0 R] >>" },
                { 22, "<< /Type /StructElem /S /TD /P 21 0 R >>" },
            };
            File.WriteAllBytes(Path.Combine(output, "row-span-repair.pdf"), pdf.Incremental(common));
            common[14] = pdf.Replace(row, "K", "[15 0 R]");
            common[21] = "<< /Type /StructElem /S /TR /P 13 0 R /K [22 0 R 23 0 R] >>";
            common[23] = "<< /Type /StructElem /S /TD /P 21 0 R >>";
            common[20] = pdf.Replace(pdf.Resolve(ClassicPdf.Reference(20, 0)), "Nums", "[3 [8 0 R null 12 0 R]]");
            foreach (var section in SectionFixture(pdf)) common.Add(section.Key, section.Value);
            File.WriteAllBytes(Path.Combine(output, "column-span-repair.pdf"), pdf.Incremental(common));
        }

        private static Dictionary<int, string> HeaderIdObjects(ClassicPdf pdf)
        {
            var root = pdf.Resolve(ClassicPdf.Reference(6, 0));
            return new Dictionary<int, string> {
                { 6, pdf.Replace(root, "IDTree", "25 0 R") },
                { 25, "<< /Kids [26 0 R] >>" },
                { 26, "<< /Limits [<48454144002D41> <48454144002D41>] /Names [<48454144002D41> 15 0 R] >>" },
            };
        }

        private static void WriteSemanticFixtures(ClassicPdf pdf, string output)
        {
            var content = new StringBuilder(PdfSyntax.Bytes.GetString(pdf.PageContentBytes(0)));
            string[] roles = { "Caption", "TH", "TD", "TD", "LI", "LI", "Link" };
            string[] text = { "Measurements", "Group", "<b>7 & 9</b>", "Twenty", "First entry", "Second entry", "External address" };
            for (int i = 0; i < roles.Length; i++)
                content.AppendFormat(CultureInfo.InvariantCulture, "/{0} <</MCID {1}>> BDC\nBT /F1 9 Tf 45 {2} Td ({3}) Tj ET\nEMC\n",
                    roles[i], i + 3, 125 - i * 12, text[i]);
            var changes = HeaderIdObjects(pdf);
            changes[1] = pdf.Replace(pdf.Resolve(ClassicPdf.Reference(1, 0)), "AcroForm", "<< /Fields [41 0 R] >>");
            changes[3] = pdf.Replace(pdf.Resolve(ClassicPdf.Reference(3, 0)), "Annots", "[19 0 R 41 0 R]");
            changes[4] = "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + content + "endstream";
            var root = new PdfSyntax(PdfSyntax.Bytes.GetBytes(changes[6]), 0, changes[6].Length).Read();
            changes[6] = pdf.Replace(root, "ParentTreeNextKey", "5");
            changes[7] = "<< /Type /StructElem /S /Document /P 6 0 R /K [8 0 R 9 0 R 12 0 R 13 0 R 35 0 R 38 0 R 39 0 R] /Pg 3 0 R >>";
            changes[8] = "<< /Type /StructElem /S /Figure /P 7 0 R /K 0 /Alt (<img src=x onerror=alert>) >>";
            changes[13] = "<< /Type /StructElem /S /Table /P 7 0 R /K [33 0 R 30 0 R 31 0 R] >>";
            changes[14] = "<< /Type /StructElem /S /TR /P 30 0 R /K [15 0 R] >>";
            changes[15] = "<< /Type /StructElem /S /TH /P 14 0 R /K 4 /ID <48454144002D41> /A << /O /Table /Scope /Column /ColSpan 2 >> >>";
            changes[16] = "<< /Type /StructElem /S /TD /P 32 0 R /K 5 /A << /O /Table /Headers [<48454144002D41>] >> >>";
            changes[20] = "<< /Limits [3 4] /Nums [3 [8 0 R 9 0 R 12 0 R 33 0 R 15 0 R 16 0 R 34 0 R 36 0 R 37 0 R 38 0 R] 4 39 0 R] >>";
            changes[30] = "<< /Type /StructElem /S /THead /P 13 0 R /K [14 0 R] >>";
            changes[31] = "<< /Type /StructElem /S /TBody /P 13 0 R /K [32 0 R] >>";
            changes[32] = "<< /Type /StructElem /S /TR /P 31 0 R /K [16 0 R 34 0 R] >>";
            changes[33] = "<< /Type /StructElem /S /Caption /P 13 0 R /K 3 >>";
            changes[34] = "<< /Type /StructElem /S /TD /P 32 0 R /K 6 >>";
            changes[35] = "<< /Type /StructElem /S /L /P 7 0 R /K [36 0 R 37 0 R] /A << /O /List /ListNumbering /Decimal >> >>";
            changes[36] = "<< /Type /StructElem /S /LI /P 35 0 R /K 7 >>";
            changes[37] = "<< /Type /StructElem /S /LI /P 35 0 R /K 8 >>";
            changes[38] = "<< /Type /StructElem /S /Link /P 7 0 R /K 9 /A << /S /URI /URI (https://example.invalid) >> >>";
            changes[39] = "<< /Type /StructElem /S /Form /P 7 0 R /K << /Type /OBJR /Obj 41 0 R /Pg 3 0 R >> >>";
            changes[41] = "<< /Type /Annot /Subtype /Widget /FT /Tx /Rect [85 29 170 47] /P 3 0 R " +
                "/T (internal field name) /TU (Sample display label) /V (PRIVATE FIELD VALUE) /StructParent 4 >>";
            File.WriteAllBytes(Path.Combine(output, "semantic-preview.pdf"), pdf.Incremental(changes));
            string identifiers = changes[26];
            changes[26] = "<< /Limits [<48454144002D41> <48454144002D41>] /Names [<48454144002D41> 16 0 R] >>";
            File.WriteAllBytes(Path.Combine(output, "semantic-invalid-headers.pdf"), pdf.Incremental(changes));
            changes[26] = identifiers;
            changes[16] = "<< /Type /StructElem /S /TD /P 32 0 R /K 5 /ActualText (_x003D_ \"quoted\") >>";
            changes[34] = "<< /Type /StructElem /S /TD /P 32 0 R /K 6 /ActualText (=2+2) >>";
            File.WriteAllBytes(Path.Combine(output, "spreadsheet-table.pdf"), pdf.Incremental(changes));
        }

        private static void WriteHeadingBatchFixture(ClassicPdf pdf, string output)
        {
            string content = PdfSyntax.Bytes.GetString(pdf.PageContentBytes(0)) +
                "/H4 <</MCID 3>> BDC\nBT /F1 9 Tf 0 g 45 125 Td (Results) Tj ET\nEMC\n";
            var root = pdf.Resolve(ClassicPdf.Reference(7, 0));
            var owners = pdf.Resolve(ClassicPdf.Reference(20, 0));
            var changes = new Dictionary<int, string> {
                { 4, "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + content + "endstream" },
                { 7, pdf.Replace(root, "K", "[8 0 R 9 0 R 12 0 R 27 0 R 13 0 R]") },
                { 20, pdf.Replace(owners, "Nums", "[3 [8 0 R 9 0 R 12 0 R 27 0 R]]") },
                { 27, "<< /Type /StructElem /S /H4 /P 7 0 R /K 3 >>" },
            };
            File.WriteAllBytes(Path.Combine(output, "headings-batch.pdf"), pdf.Incremental(changes));
        }

        private static void WriteHeaderAssociationFixtures(ClassicPdf pdf, string output)
        {
            var changes = HeaderIdObjects(pdf);
            var header = pdf.Resolve(ClassicPdf.Reference(15, 0));
            changes[15] = pdf.Replace(header, "ID", "<48454144002D41>");
            File.WriteAllBytes(Path.Combine(output, "table-header-id.pdf"), pdf.Incremental(changes));
            changes[16] = pdf.Replace(pdf.Resolve(ClassicPdf.Reference(16, 0)), "ID", "<48454144002D41>");
            File.WriteAllBytes(Path.Combine(output, "table-header-id-duplicate.pdf"), pdf.Incremental(changes));
            changes.Remove(16);
            changes[26] = "<< /Limits [<48454144002D41> <48454144002D41>] /Names [<48454144002D41> 16 0 R] >>";
            File.WriteAllBytes(Path.Combine(output, "table-header-id-mismatched.pdf"), pdf.Incremental(changes));
        }

        private static void WriteTagInspectionFixtures(ClassicPdf pdf, string output)
        {
            var root = pdf.Resolve(pdf.StructureRootReference);
            var reference = ClassicPdf.Reference(7, 0);
            var tag = pdf.Resolve(reference);
            var changes = new Dictionary<int, string> {
                { pdf.StructureRootReference.Number, pdf.Replace(root, "ClassMap", "40 0 R") },
                { 7, ReplaceFixtureEntries(pdf, tag, new[] { "A", "C", "R" },
                    new[] { "[<< /O /Layout /Placement /Block >> 1 41 0 R]", "[/PrintClass 2]", "2" }) },
                { 40, "<< /PrintClass [<< /O /Layout /TextAlign /Center >> 42 0 R] >>" },
                { 41, "<< /O /Table /Scope /Column >>" },
                { 42, "<< /O /UserProperties /P [<< /N (Group) /V (Editorial) >>] >>" }
            };
            var bytes = pdf.Incremental(changes);
            File.WriteAllBytes(Path.Combine(output, "tag-attributes.pdf"), bytes);
            var report = StructureAttributes.Inspect(new ClassicPdf(bytes), reference);
            Require(report.Complete && report.TagRevision == 2 && report.Attributes.Length == 4 &&
                report.Attributes[0].Revision == 1 && report.Attributes[1].Object == "41 0 R" &&
                report.Attributes[2].ClassName == "/PrintClass" && report.Attributes[2].Revision == 2 &&
                report.Attributes[2].Syntax.Contains("/TextAlign /Center") && report.Attributes[3].Owner == "/UserProperties",
                "Structure attribute evidence lost order, revision, ownership or ClassMap provenance.");
            changes[7] = ReplaceFixtureEntries(pdf, tag, new[] { "A", "C", "R" },
                new[] { "[<< /O /Layout /Placement /Block >> 7 43 0 R]", "/Undefined", "2" });
            bytes = pdf.Incremental(changes);
            File.WriteAllBytes(Path.Combine(output, "tag-attributes-incomplete.pdf"), bytes);
            report = StructureAttributes.Inspect(new ClassicPdf(bytes), reference);
            Require(!report.Complete && report.Attributes.Length == 1 && report.Issues.Length == 3,
                "Structure attributes reported malformed entries as valid or lost readable evidence.");
            changes[7] = pdf.Replace(tag, "A", "[" + string.Join(" ", Enumerable.Repeat("41 0 R", 50)) + "]");
            report = StructureAttributes.Inspect(new ClassicPdf(pdf.Incremental(changes)), reference);
            Require(!report.Complete && report.Attributes.Length == 48, "Structure attribute inspection exceeded its record budget.");

            changes.Clear();
            changes[7] = pdf.Replace(tag, "S", "/CustomArticle");
            changes[pdf.StructureRootReference.Number] = pdf.Replace(root, "RoleMap", "40 0 R");
            changes[40] = "<< /CustomArticle /Intermediate /Intermediate /Document >>";
            bytes = pdf.Incremental(changes);
            File.WriteAllBytes(Path.Combine(output, "tag-role-map.pdf"), bytes);
            var roles = TagRoleMaps.Inspect(new ClassicPdf(bytes), reference);
            Require(roles.Complete && roles.TerminalRole == "Document" &&
                roles.Path.Select(step => step.Role).SequenceEqual(new[] { "CustomArticle", "Intermediate", "Document" }),
                "The default role map did not preserve the full authored path.");
            changes[40] = "<< /CustomArticle /Intermediate /Intermediate /CustomArticle >>";
            bytes = pdf.Incremental(changes);
            File.WriteAllBytes(Path.Combine(output, "tag-role-map-cycle.pdf"), bytes);
            roles = TagRoleMaps.Inspect(new ClassicPdf(bytes), reference);
            Require(!roles.Complete && roles.TerminalRole == null && roles.Issue.Contains("cycle") && roles.Path.Length == 3,
                "Cyclic role maps returned a terminal role.");

            changes[7] = ReplaceFixtureEntries(pdf, tag, new[] { "S", "NS" }, new[] { "/CustomArticle", "41 0 R" });
            changes[pdf.StructureRootReference.Number] = ReplaceFixtureEntries(pdf, root,
                new[] { "RoleMap", "Namespaces" }, new[] { "<< /Document /Sect >>", "[41 0 R 42 0 R]" });
            changes[41] = "<< /Type /Namespace /NS (urn:pagivault:original) /RoleMapNS 40 0 R >>";
            changes[42] = "<< /Type /Namespace /NS (urn:pagivault:target) /RoleMapNS << /Intermediate /Document >> >>";
            changes[40] = "<< /CustomArticle [/Intermediate 42 0 R] >>";
            bytes = pdf.Incremental(changes);
            File.WriteAllBytes(Path.Combine(output, "tag-role-map-namespaces.pdf"), bytes);
            roles = TagRoleMaps.Inspect(new ClassicPdf(bytes), reference);
            Require(roles.Complete && roles.TerminalRole == "Document" && roles.Path[0].MapObject == "40 0 R" &&
                roles.Path[1].NamespaceObject == "42 0 R" && roles.Path[1].Namespace == "urn:pagivault:target",
                "A role map crossing namespaces lost its target or reapplied the root map to the default namespace.");
            changes[40] = "<< /CustomArticle [/Intermediate 42 1 R] >>";
            roles = TagRoleMaps.Inspect(new ClassicPdf(pdf.Incremental(changes)), reference);
            Require(!roles.Complete && roles.Path[1].NamespaceObject == "42 1 R" && roles.TerminalRole == null,
                "A role map accepted a stale namespace reference.");
            Console.WriteLine("Tag inspection passed authored attributes, revision evidence, role chains and malformed cases.");
        }

        private static string ReplaceFixtureEntries(ClassicPdf pdf, PdfValue dictionary, string[] keys, string[] values)
        {
            string syntax = pdf.Raw(dictionary);
            for (int i = 0; i < keys.Length; i++)
            {
                byte[] bytes = PdfSyntax.Bytes.GetBytes(syntax);
                syntax = pdf.Replace(new PdfSyntax(bytes, 0, bytes.Length).Read(), keys[i], values[i]);
            }
            return syntax;
        }

        private static void WriteAssociatedFileFixtures(ClassicPdf pdf, string output)
        {
            var document = pdf.Resolve(ClassicPdf.Reference(7, 0));
            const string fileData = "year,total\n2026,18\n";
            var entries = new Dictionary<int, string> {
                { 7, pdf.Replace(document, "AF", "40 0 R") },
                { 40, "[41 0 R << /Type /Filespec /F (https://example.invalid/notes.txt) /AFRelationship /Supplement >>]" },
                { 41, "<< /Type /Filespec /F (totals.csv) /UF <FEFF0054006F00740061006C0073002003A9002E006300730076> " +
                    "/Desc (Annual totals) /AFRelationship /Data /EF << /UF 42 0 R >> >>" },
                { 42, MarkedStream(fileData, " /Type /EmbeddedFile /Subtype /text#2Fcsv") }
            };
            var bytes = pdf.Incremental(entries);
            File.WriteAllBytes(Path.Combine(output, "tag-associated-files.pdf"), bytes);
            var tagged = new ClassicPdf(bytes);
            var report = AssociatedFiles.InspectTag(tagged, ClassicPdf.Reference(7, 0));
            Require(report.Complete && report.DeclaredCount == 2 && report.Files[0].Relationship == "Data" &&
                report.Files[0].FileName == "Totals Ω.csv" && report.Files[0].Specification == "41 0 R" &&
                report.Files[0].Streams.Single().Object == "42 0 R" && report.Files[0].Streams[0].MediaType == "text/csv" &&
                report.Files[0].Streams[0].EncodedBytes == fileData.Length && report.Files[1].Storage == "external-reference",
                "The associated file inventory lost the tag's file specification or inert external reference.");
            Require(AssociatedFiles.InspectTag(tagged, ClassicPdf.Reference(8, 0)).DeclaredCount == 0,
                "An unrelated tag inherited the document structure's associated files.");

            entries[40] = "[99 0 R 41 0 R << /F (missing.txt) >> null]";
            entries[41] = entries[41].Replace("42 0 R", "42 1 R");
            var damaged = pdf.Incremental(entries);
            File.WriteAllBytes(Path.Combine(output, "tag-associated-files-incomplete.pdf"), damaged);
            var incomplete = AssociatedFiles.InspectTag(new ClassicPdf(damaged), ClassicPdf.Reference(7, 0));
            Require(!incomplete.Complete && incomplete.DeclaredCount == 4 && incomplete.Files[0].Specification == "99 0 R" &&
                incomplete.Files.All(file => file.Issues.Length > 0 && file.Streams.Length == 0),
                "Malformed or stale file specifications were treated as complete.");
            entries[40] = "42 0 R";
            Require(!AssociatedFiles.InspectTag(new ClassicPdf(pdf.Incremental(entries)), ClassicPdf.Reference(7, 0)).DeclaredCount.HasValue,
                "An indirect AF entry without an array was treated as readable.");
            entries[40] = "[" + string.Join(" ", Enumerable.Repeat("41 0 R", 65)) + "]";
            var bounded = AssociatedFiles.InspectTag(new ClassicPdf(pdf.Incremental(entries)), ClassicPdf.Reference(7, 0));
            Require(!bounded.Complete && bounded.DeclaredCount == 65 && bounded.Files.Length == 64 && bounded.Note != null,
                "Associated-file reporting exceeded its row limit or failed to report truncation.");
            Console.WriteLine("Structure associated files passed Unicode metadata, stream evidence, malformed entries and row limits.");
        }

        private static Dictionary<int, string> SectionFixture(ClassicPdf pdf)
        {
            var root = pdf.Resolve(ClassicPdf.Reference(7, 0));
            return new Dictionary<int, string> {
                { 7, pdf.Replace(root, "K", "[8 0 R 9 0 R 12 0 R 13 0 R 24 0 R]") },
                { 24, "<< /Type /StructElem /S /Sect /P 7 0 R /K [] >>" },
            };
        }

        private static async Task TestRepair(string output)
        {
            var source = Feasibility.Fixture();
            string input = Path.Combine(output, "missing-eof.pdf");
            string result = Path.Combine(output, "repaired.pdf");
            var truncated = source.Take(source.Length - 6).ToArray();
            File.WriteAllBytes(input, truncated);
            Require(PdfRepair.HasMissingEof(truncated) && !PdfRepair.HasMissingEof(source), "Repair recognition failed.");
            await PdfRepair.RestoreEof(input, result);
            var repaired = File.ReadAllBytes(result);
            Require(File.ReadAllBytes(input).SequenceEqual(truncated) && repaired.Take(truncated.Length).SequenceEqual(truncated) &&
                new ClassicPdf(repaired).Pages.Count == 1, "Repair altered original bytes or created an invalid output.");
        }

        private static byte[] Complex(bool includeHeaderAttributes = true)
        {
            const string content = "/Figure <</MCID 0>> BDC\n0 .4 .55 rg 45 195 110 65 re f\nEMC\n" +
                "/Caption <</MCID 1>> BDC\nBT /F1 9 Tf 0 g 45 175 Td (Figure 7: Blue rectangle showing baseline) Tj ET\nEMC\n" +
                "/H3 <</MCID 2>> BDC\nBT /F1 9 Tf 0 g 45 145 Td (Test Methodology) Tj ET\nEMC\n";
            return Feasibility.BuildClassic(new[]
            {
                "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R /MarkInfo << /Marked true >> /Names << /EmbeddedFiles << /Names [(notes.txt) 17 0 R] >> >> >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 360] /StructParents 3 /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R /Annots [19 0 R] >>",
                "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + content + "endstream",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                "<< /Type /StructTreeRoot /K 7 0 R /ParentTree 10 0 R /ParentTreeNextKey 4 >>",
                "<< /Type /StructElem /S /Document /P 6 0 R /K [8 0 R 9 0 R 12 0 R 13 0 R] /Pg 3 0 R >>",
                "<< /Type /StructElem /S /Figure /P 7 0 R /K 0 >>",
                "<< /Type /StructElem /S /Caption /P 7 0 R /K 1 >>",
                "<< /Kids [20 0 R] >>",
                "<< /Title (Tagged table fixture) /Author (Private Fixture Name) >>",
                "<< /Type /StructElem /S /H3 /P 7 0 R /K 2 >>",
                "<< /Type /StructElem /S /Table /P 7 0 R /K [14 0 R] >>",
                "<< /Type /StructElem /S /TR /P 13 0 R /K [15 0 R 16 0 R] >>",
                "<< /Type /StructElem /S /TH /P 14 0 R" +
                    (includeHeaderAttributes ? " /A << /O /Table /Scope /Column /ColSpan 2 >>" : "") + " >>",
                "<< /Type /StructElem /S /TD /P 14 0 R >>",
                "<< /Type /Filespec /F (notes.txt) /EF << /F 18 0 R >> >>",
                "<< /Type /EmbeddedFile /Length 6 >>\nstream\nNotes\nendstream",
                "<< /Type /Annot /Subtype /Link /Rect [45 40 100 55] /A << /S /URI /URI (https://example.invalid/) >> >>",
                "<< /Limits [3 3] /Nums [3 [8 0 R 9 0 R 12 0 R]] >>"
            });
        }

        private static byte[] Modern(ClassicPdf pdf)
        {
            using (var output = new MemoryStream())
            {
                var offsets = new int[14];
                int[] packed = Enumerable.Range(1, 11).Where(i => i != 4).ToArray();
                var listing = new StringBuilder();
                var values = new StringBuilder();
                foreach (int id in packed)
                {
                    listing.AppendFormat(CultureInfo.InvariantCulture, "{0} {1} ", id, values.Length);
                    values.Append(pdf.Raw(pdf.Resolve(ClassicPdf.Reference(id, 0)))).Append('\n');
                }
                Write(output, "%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n");
                var content = pdf.PageContentBytes(0);
                offsets[4] = (int)output.Position;
                WriteStream(output, 4, "", content);
                offsets[12] = (int)output.Position;
                WriteStream(output, 12, "/Type /ObjStm /N " + packed.Length + " /First " + listing.Length,
                    PdfSyntax.Bytes.GetBytes(listing.ToString() + values));
                offsets[13] = (int)output.Position;
                var table = new byte[14 * 7];
                for (int i = 0; i < 14; i++)
                {
                    int origin = i * 7, index = Array.IndexOf(packed, i);
                    int address = index < 0 ? offsets[i] : 12;
                    int auxiliary = index < 0 ? (i == 0 ? 65535 : 0) : index;
                    table[origin] = (byte)(i == 0 ? 0 : index < 0 ? 1 : 2);
                    for (int b = 0; b < 4; b++) table[origin + b + 1] = (byte)(address >> (3 - b) * 8);
                    table[origin + 5] = (byte)(auxiliary >> 8);
                    table[origin + 6] = (byte)auxiliary;
                }
                var prediction = new byte[14 * 8];
                for (int i = 0; i < 14; i++)
                {
                    prediction[i * 8] = 2;
                    for (int b = 0; b < 7; b++)
                        prediction[i * 8 + b + 1] = unchecked((byte)(table[i * 7 + b] - (i == 0 ? 0 : table[(i - 1) * 7 + b])));
                }
                WriteStream(output, 13, "/Type /XRef /Size 14 /W [1 4 2] /Root 1 0 R /Info 11 0 R /DecodeParms << /Predictor 12 /Columns 7 >>", prediction);
                Write(output, "startxref\n" + offsets[13].ToString(CultureInfo.InvariantCulture) + "\n%%EOF\n");
                return output.ToArray();
            }
        }

        private static void WriteStream(Stream output, int id, string entries, byte[] bytes)
        {
            var payload = Zlib(bytes);
            Write(output, string.Format(CultureInfo.InvariantCulture, "{0} 0 obj\n<< /Length {1} /Filter /FlateDecode {2} >>\nstream\n", id, payload.Length, entries));
            output.Write(payload, 0, payload.Length);
            Write(output, "\nendstream\nendobj\n");
        }

        private static byte[] Zlib(byte[] bytes)
        {
            using (var payload = new MemoryStream())
            {
                payload.WriteByte(0x78);
                payload.WriteByte(0x9c);
                using (var deflated = new DeflateStream(payload, CompressionMode.Compress, true)) deflated.Write(bytes, 0, bytes.Length);
                uint a = 1, b = 0;
                foreach (byte item in bytes) { a = (a + item) % 65521; b = (b + a) % 65521; }
                foreach (byte item in new[] { (byte)(b >> 8), (byte)b, (byte)(a >> 8), (byte)a }) payload.WriteByte(item);
                return payload.ToArray();
            }
        }

        private static void Write(Stream output, string text)
        {
            var bytes = PdfSyntax.Bytes.GetBytes(text);
            output.Write(bytes, 0, bytes.Length);
        }
    }
}
