using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class PrivacyFinding
    {
        public string Type { get; private set; }
        public string Object { get; private set; }
        public string Entry { get; private set; }
        public string Description { get; private set; }

        internal PrivacyFinding(string type, string location, string entry, string description)
        {
            Type = type; Object = location; Entry = entry; Description = description;
        }
    }

    internal static class PrivacyInspection
    {
        internal const string Scope = "Current catalog and document information. Stream payloads, historical revisions and unreachable objects are outside this review.";
        private static readonly HashSet<string> ActiveActions = new HashSet<string>(StringComparer.Ordinal)
        {
            "JavaScript", "Launch", "URI", "GoToR", "GoToE", "SubmitForm", "ImportData", "Rendition", "RichMediaExecute"
        };

        private sealed class Node
        {
            internal PdfValue Value;
            internal string Owner;
            internal int Depth;
        }

        internal static List<PrivacyFinding> Scan(ClassicPdf document)
        {
            var findings = new List<PrivacyFinding>();
            var queue = new Stack<Node>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var info = document.Trailer.Get("Info");
            if (info != null)
            {
                var dictionary = document.Dereference(info);
                if (dictionary.Entries != null)
                {
                    foreach (var key in dictionary.Entries.Keys.OrderBy(item => item, StringComparer.Ordinal))
                        findings.Add(new PrivacyFinding("Document information", info.Kind == "reference" ? DocumentAnalysis.ObjectLabel(info) : "Trailer",
                            "/" + key, "A metadata field is present. Review its contents before sharing."));
                    queue.Push(new Node { Value = info, Owner = "Trailer" });
                }
            }
            queue.Push(new Node { Value = document.Trailer.Get("Root"), Owner = "Trailer" });
            int visited = 0;
            while (queue.Count > 0)
            {
                var current = queue.Pop();
                if (++visited > 120000 || current.Depth > 128)
                    throw new InvalidDataException("Privacy inspection exceeded its object budget.");
                var value = current.Value;
                var location = current.Owner;
                if (value.Kind == "reference")
                {
                    location = DocumentAnalysis.ObjectLabel(value);
                    if (!seen.Add(location)) continue;
                    try { value = document.Resolve(value); }
                    catch (InvalidDataException)
                    {
                        findings.Add(new PrivacyFinding("Unresolved object", location, "", "The parser could not inspect this reference."));
                        continue;
                    }
                }
                if (value.Entries != null)
                {
                    Add(findings, value, location, "Metadata", "XMP metadata", "A metadata stream is referenced.");
                    Add(findings, value, location, "EmbeddedFiles", "Attachments", "An embedded-files name tree is present.");
                    Add(findings, value, location, "AF", "Associated files", "Associated file references are present.");
                    Add(findings, value, location, "EF", "Embedded file reference", "This file specification references bundled data.");
                    Add(findings, value, location, "JavaScript", "JavaScript name tree", "Document JavaScript may be present.");
                    Add(findings, value, location, "OpenAction", "Open action", "The object defines an action on opening.");
                    Add(findings, value, location, "AA", "Additional actions", "Actions tied to document or field events are present.");
                    var action = value.Get("S");
                    if (action != null && action.Kind == "name" && ActiveActions.Contains(action.Text) && value.Get("P") == null)
                        findings.Add(new PrivacyFinding("Action", location, "/" + action.Text, "Action metadata is present. Pagivault did not invoke it."));
                    if (ClassicPdf.Named(value.Get("Type"), "EmbeddedFile"))
                        findings.Add(new PrivacyFinding("Embedded file", location, "/Type", "An embedded file stream is present."));
                    if (ClassicPdf.Named(value.Get("Subtype"), "Redact"))
                        findings.Add(new PrivacyFinding("Redaction annotation", location, "/Subtype", "Review whether the underlying content was removed."));
                    if (ClassicPdf.Named(value.Get("Subtype"), "FileAttachment"))
                        findings.Add(new PrivacyFinding("Attachment annotation", location, "/Subtype", "A file attachment annotation is present."));
                    foreach (var child in value.Entries.OrderByDescending(pair => pair.Key, StringComparer.Ordinal))
                        queue.Push(new Node { Value = child.Value, Owner = location, Depth = current.Depth + 1 });
                }
                else if (value.Items != null)
                    for (int i = value.Items.Count - 1; i >= 0; i--)
                        queue.Push(new Node { Value = value.Items[i], Owner = location, Depth = current.Depth + 1 });
                if (findings.Count > 10000) throw new InvalidDataException("Privacy findings exceeded their output budget.");
            }
            return findings;
        }

        private static void Add(ICollection<PrivacyFinding> findings, PdfValue value, string location, string key, string type, string description)
        {
            if (value.Get(key) != null) findings.Add(new PrivacyFinding(type, location, "/" + key, description));
        }
    }
}
