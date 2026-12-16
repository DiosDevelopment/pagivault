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

        private static async Task TestViewingFallback(string output)
        {
            const string drawing = "0 .4 .5 rg 20 20 40 30 re f\n";
            var objects = new[] {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 4000 3000] /Contents 4 0 R >>",
                "<< /Length " + drawing.Length + " >>\nstream\n" + drawing + "endstream",
                "null", "null", "null", "null", "null", "null", "<< /Title (Fallback fixture) >>", "<<%\n>>"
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
            // A recognized PDF header outside the editing parser's supported version range.
            bytes[5] = (byte)'2';
            bytes[7] = (byte)'0';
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
            using (var payload = new MemoryStream())
            {
                payload.WriteByte(0x78);
                payload.WriteByte(0x9c);
                using (var deflated = new DeflateStream(payload, CompressionMode.Compress, true)) deflated.Write(bytes, 0, bytes.Length);
                uint a = 1, b = 0;
                foreach (byte item in bytes) { a = (a + item) % 65521; b = (b + a) % 65521; }
                foreach (byte item in new[] { (byte)(b >> 8), (byte)b, (byte)(a >> 8), (byte)a }) payload.WriteByte(item);
                Write(output, string.Format(CultureInfo.InvariantCulture, "{0} 0 obj\n<< /Length {1} /Filter /FlateDecode {2} >>\nstream\n", id, payload.Length, entries));
                payload.WriteTo(output);
                Write(output, "\nendstream\nendobj\n");
            }
        }

        private static void Write(Stream output, string text)
        {
            var bytes = PdfSyntax.Bytes.GetBytes(text);
            output.Write(bytes, 0, bytes.Length);
        }
    }
}
