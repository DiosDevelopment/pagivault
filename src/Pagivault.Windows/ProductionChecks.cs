using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pagivault.Windows
{
    internal static class ProductionChecks
    {
        internal static async Task Run(string directory)
        {
            if (Directory.Exists(directory) || File.Exists(directory))
                throw new IOException("Choose a new output directory for production checks.");
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, "scope-sample.pdf");
            var fixture = Feasibility.Fixture();
            File.WriteAllBytes(file, fixture);
            await DocumentWorker.Probe();
            using (var cancellation = new CancellationTokenSource())
            {
                var watch = Stopwatch.StartNew();
                var pending = DocumentWorker.Call("probe-wait", "", null, null, cancellation.Token);
                cancellation.CancelAfter(150);
                try
                {
                    await pending;
                    throw new InvalidDataException("The isolated worker ignored cancellation.");
                }
                catch (OperationCanceledException)
                {
                    if (watch.Elapsed.TotalSeconds >= 5)
                        throw new InvalidDataException("The worker exited too slowly after cancellation.");
                }
            }
            var malformed = await WorkerWire.Request<WorkerText>("stress-parser", null, fixture, null, CancellationToken.None);
            if (malformed.ExitCode != 0) throw new InvalidDataException(malformed.Body);
            File.WriteAllText(Path.Combine(directory, "robustness.json"), malformed.Body);

            var plain = await SandboxDocument.Open(fixture, CancellationToken.None);
            await plain.Apply(new WorkerEdit { Kind = "language", Value = "en-US" }, CancellationToken.None);
            var exported = Path.Combine(directory, "verified-export.pdf");
            await plain.Save(exported, CancellationToken.None);
            var repaired = await SandboxDocument.Open(ClassicPdf.ReadFile(exported), CancellationToken.None);
            if (repaired.Snapshot.Language != "en-US" || !ClassicPdf.ReadFile(exported).Take(fixture.Length).SequenceEqual(fixture))
                throw new InvalidDataException("Brokered save did not preserve the source and the requested edit.");

            var cases = new List<object>();
            foreach (int number in new[] { 1, 20, 120 })
            {
                byte[] bytes = number == 1 ? fixture : LongFixture(number);
                File.WriteAllBytes(Path.Combine(directory, "benchmark-" + number + "-pages.pdf"), bytes);
                var watch = Stopwatch.StartNew();
                var document = await SandboxDocument.Open(bytes, CancellationToken.None);
                if (document.Snapshot.PageCount != number) throw new InvalidDataException("Benchmark PDF page count differs.");
                double open = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                using (await document.Render(0, 1, 0, CancellationToken.None)) { }
                double firstRaster = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                using (await document.Render(number - 1, 1, 0, CancellationToken.None)) { }
                double navigation = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                await document.Text("findings", CancellationToken.None);
                double validation = watch.Elapsed.TotalMilliseconds;
                await document.Apply(new WorkerEdit { Kind = "language", Value = "en-GB" }, CancellationToken.None);
                watch.Restart();
                await document.Save(Path.Combine(directory, "benchmark-" + number + "-edited.pdf"), CancellationToken.None);
                cases.Add(new
                {
                    pages = number, sizeBytes = bytes.Length, openMilliseconds = open, firstRasterMilliseconds = firstRaster,
                    pageNavigationMilliseconds = navigation, validationMilliseconds = validation, exportMilliseconds = watch.Elapsed.TotalMilliseconds
                });
            }
            using (var current = Process.GetCurrentProcess())
                File.WriteAllText(Path.Combine(directory, "benchmarks.json"), Cli.Json(new
                {
                    scope = "Single run using generated one-page, 20-page and 120-page PDFs. Operation timings include isolated worker launch.",
                    brokerPeakWorkingSetBytes = current.PeakWorkingSet64, workerProcessCommitLimitBytes = 768L * 1024 * 1024, cases = cases
                }));
            Console.WriteLine("Production checks passed: isolation, cancellation, parser rejection corpus, verified brokered export and 1/20/120-page timing runs.");
        }

        internal static WorkerText Stress(byte[] input)
        {
            new ClassicPdf(input);
            int invalid = 0;
            for (int i = 0; i < 128; i++)
            {
                // All truncations precede the final startxref and EOF.
                var truncated = input.Take(i * (input.Length - 130) / 128).ToArray();
                try { new ClassicPdf(truncated); }
                catch (InvalidDataException) { invalid++; }
            }
            var rejected = new[]
            {
                new byte[0],
                PdfSyntax.Bytes.GetBytes("Pagivault: this file does not have a PDF header."),
                PdfSyntax.Bytes.GetBytes(PdfSyntax.Bytes.GetString(input).Replace("xref\n0", "xref\n9")),
                PdfSyntax.Bytes.GetBytes(PdfSyntax.Bytes.GetString(input).Replace("/Parent 2 0 R", "/Parent 9 0 R")),
                // A cycle in the structure tree, where the known /P precondition no longer holds.
                PdfSyntax.Bytes.GetBytes(PdfSyntax.Bytes.GetString(input).Replace("/K [8 0 R 9 0 R]", "/K [7 0 R 9 0 R]"))
            };
            int additional = 0;
            foreach (var fixture in rejected)
            {
                try { new ClassicPdf(fixture); }
                catch (InvalidDataException) { additional++; }
            }
            return new WorkerText { ExitCode = invalid == 128 && additional == rejected.Length ? 0 : 1,
                Body = Cli.Json(new { truncationsRejected = invalid, structuralVariantsRejected = additional,
                    expectedTruncations = 128, expectedVariants = rejected.Length }) };
        }

        private static byte[] LongFixture(int pages)
        {
            var objects = new List<string>();
            var children = string.Join(" ", Enumerable.Range(0, pages).Select(i => (12 + i * 2).ToString(CultureInfo.InvariantCulture) + " 0 R"));
            objects.Add("<< /Type /Catalog /Pages 2 0 R >>");
            objects.Add("<< /Type /Pages /Kids [" + children + "] /Count " + pages.ToString(CultureInfo.InvariantCulture) + " >>");
            objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
            while (objects.Count < 11) objects.Add("null");
            for (int i = 0; i < pages; i++)
            {
                int id = 12 + i * 2;
                var name = i.ToString(CultureInfo.InvariantCulture);
                string content = "BT /F1 12 Tf 50 120 Td (Pagivault benchmark page " + name + ") Tj ET\n" +
                    string.Concat(Enumerable.Range(0, Math.Min(80, pages)).Select(line =>
                        line.ToString(CultureInfo.InvariantCulture) + " 140 1 12 re f\n"));
                objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 360] /Resources << /Font << /F1 3 0 R >> >> /Contents " +
                    (id + 1).ToString(CultureInfo.InvariantCulture) + " 0 R >>");
                objects.Add("<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + content + "endstream");
            }
            return Feasibility.BuildClassic(objects.ToArray());
        }
    }
}
