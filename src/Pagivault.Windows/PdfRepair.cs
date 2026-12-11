using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Pagivault.Windows
{
    internal static class PdfRepair
    {
        internal static bool HasMissingEof(byte[] bytes)
        {
            int start = Math.Max(0, bytes.Length - 1024);
            return Regex.IsMatch(PdfSyntax.Bytes.GetString(bytes, start, bytes.Length - start),
                @"(?:\r\n|\r|\n)startxref[\r\n\t ]+[0-9]{1,10}[\r\n\t ]*\z",
                RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }

        internal static async Task RestoreEof(string input, string output)
        {
            if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase) ||
                File.Exists(output)) throw new IOException("Choose a new destination separate from the source.");
            var bytes = ClassicPdf.ReadFile(input);
            var repaired = await RepairedBytes(bytes);
            await VerifiedOutput.Publish(output, repaired, staged => Task.FromResult(0));
        }

        internal static async Task<byte[]> RepairedBytes(byte[] bytes)
        {
            if (!HasMissingEof(bytes))
                throw new InvalidDataException("This repair requires an intact final startxref with only a missing EOF marker.");
            var repaired = bytes.Concat(Encoding.ASCII.GetBytes("\n%%EOF\n")).ToArray();
            var document = new ClassicPdf(repaired);
            if (document.Catalog.Get("Perms") != null || document.Catalog.Get("AcroForm") != null ||
                document.ObjectReferences().Select(document.Resolve).Any(value => value.Get("ByteRange") != null ||
                    ClassicPdf.Named(value.Get("Type"), "Sig") || ClassicPdf.Named(value.Get("Type"), "DocTimeStamp")))
                throw new InvalidDataException("PDF repair refused because a form or possible signature is present.");
            using (var renderer = await WindowsRenderer.Open(repaired))
            {
                if (renderer.PageCount != document.Pages.Count)
                    throw new InvalidDataException("The recovered PDF's page counts disagree.");
                for (int page = 0; page < renderer.PageCount; page++)
                    using (await renderer.Render(page, 1)) { }
            }
            return repaired;
        }
    }

    internal static class VerifiedOutput
    {
        internal static async Task Publish(string destination, byte[] candidate, Func<byte[], Task> verify)
        {
            var path = Path.GetFullPath(destination);
            var staged = Path.Combine(Path.GetDirectoryName(path), ".pagivault-" + Guid.NewGuid().ToString("N"));
            bool created = false;
            try
            {
                using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    created = true;
                    file.Write(candidate, 0, candidate.Length);
                    file.Flush(true);
                    var read = ClassicPdf.ReadFile(staged, FileShare.ReadWrite);
                    if (!candidate.SequenceEqual(read))
                        throw new InvalidDataException("Staged output differs from the requested bytes.");
                    await verify(read);
                }
                File.Move(staged, path);
                created = false;
            }
            finally { if (created) File.Delete(staged); }
        }
    }
}
