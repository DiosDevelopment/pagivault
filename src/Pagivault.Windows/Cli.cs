using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Pagivault.Windows
{
    internal static class Cli
    {
        internal static bool Handles(string command)
        {
            return new[] { "inspect", "structure", "validate", "batch", "diff", "privacy", "diagnose", "repair-eof", "suggest", "export", "mark",
                "text-areas", "replace-text", "ocr-text", "replace-ocr-text", "make-ocr-copy", "--help" }.Contains(command);
        }

        internal static string Json(object value)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 24 * 1024 * 1024, RecursionLimit = 160 };
            return serializer.Serialize(value);
        }

        internal static void Help()
        {
            Console.WriteLine("Usage: Pagivault-Cli inspect|structure|validate <file.pdf>");
            Console.WriteLine("       Pagivault-Cli batch <directory>");
            Console.WriteLine("       Pagivault-Cli diff <before.pdf> <after.pdf> [--visual]");
            Console.WriteLine("       Pagivault-Cli privacy|diagnose <file.pdf>");
            Console.WriteLine("       Pagivault-Cli repair-eof <file.pdf> <new-file.pdf>");
            Console.WriteLine("       Pagivault-Cli suggest <file.pdf>");
            Console.WriteLine("       Pagivault-Cli validate <file.pdf> --output <report.json|report.md|report.html>");
            Console.WriteLine("       Pagivault-Cli export <file.pdf> <new.png|jpg|txt|html|docx> [--page N]");
            Console.WriteLine("       Pagivault-Cli mark <file.pdf> <new.pdf> --page N --note X Y \"text\" | --box X Y WIDTH HEIGHT");
            Console.WriteLine("       Mark coordinates are percentages from the top-left of the page.");
            Console.WriteLine("       Pagivault-Cli text-areas <file.pdf> <page>");
            Console.WriteLine("       Pagivault-Cli ocr-text <file.pdf> <page>");
            Console.WriteLine("       Pagivault-Cli replace-ocr-text <file.pdf> <new.pdf> <page> <ocr-line-id> \"replacement\"");
            Console.WriteLine("       Pagivault-Cli make-ocr-copy <file.pdf> <new.pdf>");
            Console.WriteLine("       Pagivault-Cli replace-text <file.pdf> <new.pdf> <page> <area-id> \"replacement\"");
            Console.WriteLine("Exit 0: checks complete, no review findings or differences in scope");
            Console.WriteLine("Exit 1: review findings or differences | 2: usage, I/O or document error");
        }

        internal static async Task<int> Run(string[] args)
        {
            using (var cancellation = new CancellationTokenSource())
            {
                ConsoleCancelEventHandler abort = (sender, input) => { input.Cancel = true; cancellation.Cancel(); };
                Console.CancelKeyPress += abort;
                try { return await Run(args, cancellation.Token); }
                finally { Console.CancelKeyPress -= abort; }
            }
        }

        private static async Task<int> Run(string[] args, CancellationToken cancellation)
        {
            try
            {
                if (args.Length == 0 || (args.Length == 1 && args[0] == "--help")) { Help(); return 0; }
                switch (args[0])
                {
                    case "inspect":
                    case "structure":
                    case "suggest":
                        if (args.Length != 2) break;
                        Console.WriteLine(WorkerWire.Text(await WorkerWire.Data(args[0], null, ReadBytes(args[1]), cancellation)));
                        return 0;
                    case "validate":
                        if (args.Length != 2 && (args.Length != 4 || args[2] != "--output")) break;
                        if (args.Length == 4)
                        {
                            var report = await WorkerWire.Request<ReportData>("report-data", null, ReadBytes(args[1]), null, cancellation);
                            Reports.Write(args[3], Reports.Build(report, Path.GetExtension(args[3])));
                            return report.Findings.Any(finding => finding.Level == "Review") ? 1 : 0;
                        }
                        var validation = await WorkerWire.Request<WorkerText>("validate", new WorkerRequest(),
                            ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(validation.Body);
                        return validation.ExitCode;
                    case "batch":
                        if (args.Length != 2) break;
                        return await Batch(args[1], cancellation);
                    case "diff":
                        if (args.Length < 3 || args.Length > 4 || (args.Length == 4 && args[3] != "--visual")) break;
                        var difference = await WorkerWire.Request<WorkerText>("diff", new WorkerRequest { Visual = args.Length == 4 },
                            ReadBytes(args[1]), ReadBytes(args[2]), cancellation);
                        Console.WriteLine(difference.Body);
                        return difference.ExitCode;
                    case "privacy":
                    case "diagnose":
                        if (args.Length != 2) break;
                        var checkedDocument = await WorkerWire.Request<WorkerText>(args[0], null, ReadBytes(args[1]), null, cancellation);
                        Console.WriteLine(checkedDocument.Body);
                        return checkedDocument.ExitCode;
                    case "repair-eof":
                        if (args.Length != 3) break;
                        await SandboxDocument.Repair(args[1], args[2], cancellation);
                        Console.WriteLine(Json(new { status = "verified", repair = "Restored the terminal EOF marker", file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "export":
                        if (args.Length != 3 && (args.Length != 5 || args[3] != "--page")) break;
                        int page = args.Length == 5 ? ReadPage(args[4]) : -1;
                        var export = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        await DocumentExport.Save(export, args[2], page, cancellation);
                        Console.WriteLine(Json(new { status = "exported", file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "ocr-text":
                        if (args.Length != 3) break;
                        var ocr = await WorkerWire.Data("ocr-text", new WorkerRequest { Page = ReadPage(args[2]) }, ReadBytes(args[1]), cancellation);
                        Console.WriteLine(WorkerWire.Text(ocr));
                        return 0;
                    case "text-areas":
                        if (args.Length != 3) break;
                        int textPage = ReadPage(args[2]);
                        var outlined = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        if (textPage >= outlined.Snapshot.PageCount) throw new InvalidDataException("Choose an existing page.");
                        var frame = await outlined.Display(textPage, 1, 0, cancellation);
                        using (frame.Image) Console.WriteLine(Json(new { page = textPage + 1, areas = frame.TextAreas }));
                        return 0;
                    case "replace-text":
                        if (args.Length != 6 ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var editable = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        await editable.Apply(new WorkerEdit { Kind = "replace-text", Page = ReadPage(args[3]),
                            Number = ReadPage(args[4]) + 1, Value = args[5] }, cancellation);
                        await editable.Save(args[2], cancellation);
                        Console.WriteLine(Json(new { status = "verified", file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "replace-ocr-text":
                        if (args.Length != 6 ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var scanned = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        int scanPage = ReadPage(args[3]), lineId = ReadPage(args[4]) + 1;
                        await scanned.RecognizeText(scanPage, cancellation);
                        await scanned.Apply(scanned.ScanReplacement(scanPage, lineId, args[5]), cancellation);
                        await scanned.Save(args[2], cancellation);
                        Console.WriteLine(Json(new { status = "verified", file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "make-ocr-copy":
                        if (args.Length != 3 || !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var imageCopy = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        await imageCopy.SaveOcrCopy(args[2], cancellation);
                        Console.WriteLine(Json(new { status = "verified", file = Path.GetFileName(args[2]) }));
                        return 0;
                    case "mark":
                        bool note = args.Length == 9 && args[5] == "--note";
                        bool box = args.Length == 10 && args[5] == "--box";
                        if ((!note && !box) || args[3] != "--page" ||
                            !string.Equals(Path.GetExtension(args[2]), ".pdf", StringComparison.OrdinalIgnoreCase)) break;
                        var change = new WorkerEdit { Kind = note ? "note" : "box", Page = ReadPage(args[4]),
                            X = ReadPercent(args[6]), Y = ReadPercent(args[7]), Value = note ? args[8] : null,
                            Width = box ? ReadPercent(args[8]) : 0, Height = box ? ReadPercent(args[9]) : 0 };
                        var marked = await SandboxDocument.Open(ReadBytes(args[1]), cancellation);
                        await marked.Apply(change, cancellation);
                        await marked.Save(args[2], cancellation);
                        Console.WriteLine(Json(new { status = "verified", page = change.Page + 1, file = Path.GetFileName(args[2]) }));
                        return 0;
                }
                Help();
                return 2;
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Cancelled.");
                return 2;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                return 2;
            }
        }

        private static byte[] ReadBytes(string path) { return ClassicPdf.ReadFile(path); }

        private static int ReadPage(string value)
        {
            int page;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out page) || page < 1)
                throw new InvalidDataException("Enter a positive page number.");
            return page - 1;
        }

        private static double ReadPercent(string value)
        {
            double percent;
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out percent) || !(percent >= 0 && percent <= 100))
                throw new InvalidDataException("Enter a coordinate or size from 0 to 100 percent.");
            return percent / 100;
        }

        internal static WorkerText Diagnose(byte[] bytes)
        {
            try
            {
                var pdf = new ClassicPdf(bytes);
                int count = 0;
                var objectKinds = new Dictionary<string, int>();
                foreach (var reference in pdf.ObjectReferences())
                {
                    var value = pdf.Resolve(reference);
                    int kindCount;
                    objectKinds.TryGetValue(value.Kind, out kindCount);
                    objectKinds[value.Kind] = kindCount + 1;
                    count++;
                }
                var tags = PdfEdits.Flatten(pdf.Tags).ToArray();
                return new WorkerText { ExitCode = 0, Body = Json(new { status = "parsed", version = pdf.Version, pages = pdf.Pages.Count, objectsResolved = count,
                    revisionsNewestFirst = pdf.RevisionKinds, kinds = objectKinds, tagsResolved = tags.Length,
                    tagsWithPageMcid = tags.Count(tag => tag.Mcid >= 0),
                    scope = "Current xref entries and object syntax; stream payloads and conformance are outside this check" }) };
            }
            catch (InvalidDataException error)
            {
                return new WorkerText { ExitCode = 1, Body = Json(new { status = "review", parser = error.Message, candidateForEofRepair = PdfRepair.HasMissingEof(bytes) }) };
            }
        }

        internal static WorkerText Validation(ClassicPdf document)
        {
            var findings = DocumentAnalysis.Validate(document);
            return new WorkerText
            {
                ExitCode = findings.Any(finding => finding.Level == "Review") ? 1 : 0,
                Body = Json(new { scope = Reports.Scope, findings = findings })
            };
        }

        internal static WorkerText Privacy(ClassicPdf document)
        {
            var sensitive = PrivacyInspection.Scan(document);
            return new WorkerText
            {
                ExitCode = sensitive.Count > 0 ? 1 : 0,
                Body = Json(new { scope = PrivacyInspection.Scope, findings = sensitive })
            };
        }

        internal static object Overview(ClassicPdf pdf)
        {
            var data = new
            {
                version = pdf.Version, pages = pdf.Pages.Count, bytes = pdf.Source.Length,
                sha256 = Fingerprint(pdf.Source), title = DocumentAnalysis.Title(pdf),
                language = DocumentAnalysis.Text(pdf.Catalog.Get("Lang")),
                tagCount = PdfEdits.Flatten(pdf.Tags).Count(), objects = pdf.ObjectReferences().Count()
            };
            return data;
        }

        internal static object Structure(PdfTag tag)
        {
            return new {
                identifier = DocumentAnalysis.ObjectLabel(tag.Reference), type = tag.Dictionary.Get("S").Text, role = tag.Role,
                page = tag.Page >= 0 ? tag.Page + 1 : (int?)null, mcid = tag.Mcid >= 0 ? tag.Mcid : (int?)null,
                alt = DocumentAnalysis.Text(tag.Dictionary.Get("Alt")), actualText = DocumentAnalysis.Text(tag.Dictionary.Get("ActualText")),
                children = tag.Children.Select(Structure).ToArray()
            };
        }

        private static async Task<int> Batch(string directory, CancellationToken cancellation)
        {
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("Batch directory does not exist.");
            var files = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                .Where(path => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
                .Take(10001).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length > 10000) throw new InvalidDataException("Batch exceeds the 10,000 PDF file budget.");
            if (files.Length == 0) throw new InvalidDataException("Batch directory contains no PDF files.");
            var rows = new List<object>();
            bool warnings = false, errors = false;
            foreach (var path in files)
            {
                cancellation.ThrowIfCancellationRequested();
                var name = Path.GetFileName(path);
                try
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Batch skips reparse points.");
                    var findings = await WorkerWire.Request<BatchSummary>("batch-row", null, ReadBytes(path), null, cancellation);
                    warnings |= findings.Review > 0;
                    rows.Add(new { file = name, review = findings.Review, manual = findings.Manual, rules = findings.Rules });
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    errors = true;
                    rows.Add(new { file = name, status = "error", reason = error.Message });
                }
            }
            Console.WriteLine(Json(new { scope = "Top-level PDF files and targeted Pagivault checks", files = rows }));
            return errors ? 2 : warnings ? 1 : 0;
        }

        internal static async Task<WorkerText> Compare(ClassicPdf before, ClassicPdf after, bool visual)
        {
            var structureChanges = new List<object>();
            var original = PdfEdits.Flatten(before.Tags).Select(TagProperties).ToArray();
            var modified = PdfEdits.Flatten(after.Tags).Select(TagProperties).ToArray();
            for (int i = 0; i < Math.Max(original.Length, modified.Length); i++)
            {
                var left = i < original.Length ? original[i] : null;
                var right = i < modified.Length ? modified[i] : null;
                if (Json(left) != Json(right)) structureChanges.Add(new { position = i + 1, before = left, after = right });
            }
            var imageChanges = new List<int>();
            if (visual)
            {
                using (var left = await WindowsRenderer.Open(before.Source))
                using (var right = await WindowsRenderer.Open(after.Source))
                {
                    if (left.PageCount != before.Pages.Count || right.PageCount != after.Pages.Count)
                        throw new InvalidDataException("Renderer and parser disagree on page counts.");
                    for (int page = 0; page < Math.Min(left.PageCount, right.PageCount); page++)
                    {
                        using (var a = await left.Render(page, 1))
                        using (var b = await right.Render(page, 1))
                            if (a.Size != b.Size || !PdfEdits.RasterDigest(a).SequenceEqual(PdfEdits.RasterDigest(b)))
                                imageChanges.Add(page + 1);
                    }
                }
            }
            var oldLanguage = DocumentAnalysis.Text(before.Catalog.Get("Lang"));
            var newLanguage = DocumentAnalysis.Text(after.Catalog.Get("Lang"));
            var oldTitle = DocumentAnalysis.Title(before);
            var newTitle = DocumentAnalysis.Title(after);
            bool changed = before.Pages.Count != after.Pages.Count || oldLanguage != newLanguage || oldTitle != newTitle ||
                structureChanges.Count > 0 || imageChanges.Count > 0;
            return new WorkerText { ExitCode = changed ? 1 : 0, Body = Json(new {
                scope = "Title, language, page count and pre-order tag properties; optional Windows page rasters",
                before = new { pages = before.Pages.Count, title = oldTitle, language = oldLanguage, sha256 = Fingerprint(before.Source) },
                after = new { pages = after.Pages.Count, title = newTitle, language = newLanguage, sha256 = Fingerprint(after.Source) },
                structuralChanges = structureChanges, visualEvaluated = visual, changedPageRasters = imageChanges
            }) };
        }

        internal static string Fingerprint(byte[] source)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(source)).Replace("-", "").ToLowerInvariant();
        }

        private static object TagProperties(PdfTag tag)
        {
            return new {
                type = tag.Dictionary.Get("S").Text, role = tag.Role, page = tag.Page >= 0 ? tag.Page + 1 : (int?)null, marker = tag.Mcid,
                childCount = tag.Children.Count, alt = DocumentAnalysis.Text(tag.Dictionary.Get("Alt")),
                actualText = DocumentAnalysis.Text(tag.Dictionary.Get("ActualText"))
            };
        }
    }
}
