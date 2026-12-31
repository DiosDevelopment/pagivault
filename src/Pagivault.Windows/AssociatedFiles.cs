using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class AssociatedFileReport
    {
        public int SchemaVersion { get; set; }
        public string Tag { get; set; }
        public int? DeclaredCount { get; set; }
        public bool Complete { get; set; }
        public string Note { get; set; }
        public AssociatedFileRow[] Files { get; set; }
    }

    internal sealed class AssociatedFileRow
    {
        public int Slot { get; set; }
        public string Specification { get; set; }
        public string FileName { get; set; }
        public string Description { get; set; }
        public string Relationship { get; set; }
        public string Storage { get; set; }
        public string[] Issues { get; set; }
        public AssociatedFileStream[] Streams { get; set; }
    }

    internal sealed class AssociatedFileStream
    {
        public string Key { get; set; }
        public string Object { get; set; }
        public string MediaType { get; set; }
        public int EncodedBytes { get; set; }
    }

    internal static class AssociatedFiles
    {
        private const int MaxFiles = 64;
        private static readonly string[] FileKeys = { "UF", "F", "DOS", "Mac", "Unix" };

        internal static AssociatedFileReport InspectTag(ClassicPdf pdf, PdfValue reference)
        {
            var tag = PdfEdits.Flatten(pdf.Tags).FirstOrDefault(item => ClassicPdf.Same(item.Reference, reference));
            if (tag == null) throw new InvalidDataException("Choose an active structure tag.");
            var report = new AssociatedFileReport {
                SchemaVersion = 1, Tag = DocumentAnalysis.ObjectLabel(tag.Reference),
                Complete = true, DeclaredCount = 0, Files = new AssociatedFileRow[0]
            };
            var entry = tag.Dictionary.Get("AF");
            if (entry == null) return report;
            var array = Resolve(pdf, entry);
            if (array == null || array.Items == null)
            {
                report.Complete = false;
                report.DeclaredCount = null;
                report.Note = "The tag's AF entry does not resolve to an array.";
                return report;
            }
            report.DeclaredCount = array.Items.Count;
            report.Files = array.Items.Take(MaxFiles).Select((item, index) => ReadFile(pdf, item, index + 1)).ToArray();
            report.Complete = array.Items.Count <= MaxFiles && report.Files.All(file => file.Issues.Length == 0);
            if (array.Items.Count > MaxFiles) report.Note = "Showing the first 64 associated-file entries.";
            return report;
        }

        private static AssociatedFileRow ReadFile(ClassicPdf pdf, PdfValue value, int slot)
        {
            var issues = new List<string>();
            var streams = new List<AssociatedFileStream>();
            var file = new AssociatedFileRow { Slot = slot, Storage = "unresolved" };
            if (value.Kind == "reference") file.Specification = DocumentAnalysis.ObjectLabel(value);
            var spec = Resolve(pdf, value);
            if (spec == null || spec.Entries == null)
            {
                issues.Add("The entry does not resolve to a file specification dictionary.");
            }
            else
            {
                var type = spec.Get("Type");
                var embeddedFiles = spec.Get("EF");
                if ((type != null || embeddedFiles != null) && !ClassicPdf.Named(Resolve(pdf, type), "Filespec"))
                    issues.Add("Expected a Filespec dictionary.");
                file.FileName = Bound(FileKeys.Select(key => DocumentAnalysis.Text(Resolve(pdf, spec.Get(key))))
                    .FirstOrDefault(name => !string.IsNullOrEmpty(name)));
                if (file.FileName == null) issues.Add("No file name string could be read.");
                file.Description = Bound(DocumentAnalysis.Text(Resolve(pdf, spec.Get("Desc"))));
                file.Relationship = Name(Resolve(pdf, spec.Get("AFRelationship")));
                if (file.Relationship == null) issues.Add("No AFRelationship name could be read.");

                if (embeddedFiles == null)
                    file.Storage = file.FileName == null ? "unresolved" : "external-reference";
                else
                {
                    var links = Resolve(pdf, embeddedFiles);
                    if (links == null || links.Entries == null || links.Entries.Count == 0)
                        issues.Add("The EF entry does not resolve to a populated dictionary.");
                    else
                    {
                        if (links.Entries.Keys.Except(FileKeys).Any()) issues.Add("The EF dictionary contains unsupported keys.");
                        foreach (string key in FileKeys)
                        {
                            var link = links.Get(key);
                            if (link != null) ReadStream(pdf, link, key, issues, streams);
                        }
                    }
                    if (streams.Count != 0) file.Storage = "embedded";
                }
            }
            file.Issues = issues.ToArray();
            file.Streams = streams.ToArray();
            return file;
        }

        private static void ReadStream(ClassicPdf pdf, PdfValue link, string key, List<string> issues, List<AssociatedFileStream> streams)
        {
            int length = 0;
            PdfValue stream = null;
            if (link.Kind == "reference")
                try { stream = pdf.StreamDictionary(link, out length); }
                catch (InvalidDataException) { }
            var type = stream == null ? null : stream.Get("Type");
            if (stream == null || stream.Get("F") != null ||
                (type != null && !ClassicPdf.Named(Resolve(pdf, type), "EmbeddedFile")))
            {
                issues.Add("EF /" + key + " does not resolve to a supported embedded stream.");
                return;
            }
            string mediaType = Name(Resolve(pdf, stream.Get("Subtype")));
            if (mediaType == null) issues.Add("EF /" + key + " has no media type.");
            streams.Add(new AssociatedFileStream {
                Key = key, Object = DocumentAnalysis.ObjectLabel(link), MediaType = mediaType, EncodedBytes = length
            });
        }

        private static PdfValue Resolve(ClassicPdf pdf, PdfValue value)
        {
            try { return pdf.Dereference(value); }
            catch (InvalidDataException) { return null; }
        }

        private static string Name(PdfValue value)
        {
            return value != null && value.Kind == "name" && !string.IsNullOrEmpty(value.Text) ? Bound(value.Text) : null;
        }

        private static string Bound(string text)
        {
            if (text == null) return null;
            const int limit = 320;
            int count = Math.Min(limit, text.Length);
            if (count < text.Length && char.IsHighSurrogate(text[count - 1])) count--;
            var line = new string(text.Take(count).Select(ch => char.IsControl(ch) || ch == '\u2028' || ch == '\u2029' ||
                char.GetUnicodeCategory(ch) == UnicodeCategory.Format ? '\ufffd' : ch).ToArray());
            return count < text.Length ? line + "\u2026" : line;
        }
    }
}
