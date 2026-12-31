using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class TagRoleMapReport
    {
        public int SchemaVersion { get; set; }
        public string Tag { get; set; }
        public string TerminalRole { get; set; }
        public bool Complete { get; set; }
        public string Issue { get; set; }
        public TagRoleMapStep[] Path { get; set; }
    }

    internal sealed class TagRoleMapStep
    {
        public string Role { get; set; }
        public string Namespace { get; set; }
        public string NamespaceObject { get; set; }
        public string MapObject { get; set; }
    }

    internal static class TagRoleMaps
    {
        private const int MaxSteps = 32;

        internal static TagRoleMapReport Inspect(ClassicPdf pdf, PdfValue reference)
        {
            var tag = PdfEdits.Flatten(pdf.Tags).FirstOrDefault(item => ClassicPdf.Same(item.Reference, reference));
            if (tag == null) throw new InvalidDataException("Choose an active structure tag.");
            var root = Resolve(pdf, pdf.StructureRootReference);
            var map = root == null ? null : root.Get("RoleMap");
            var namespaces = root == null ? null : Resolve(pdf, root.Get("Namespaces"));
            var report = new TagRoleMapReport { SchemaVersion = 1, Tag = DocumentAnalysis.ObjectLabel(tag.Reference) };
            var steps = new List<TagRoleMapStep>();
            var seen = new HashSet<Tuple<int, int, string>>();
            string role = tag.Dictionary.Get("S").Text;
            var ns = tag.Dictionary.Get("NS");
            while (steps.Count < MaxSteps)
            {
                var step = new TagRoleMapStep { Role = Bound(role), NamespaceObject = ReferenceLabel(ns) };
                steps.Add(step);
                PdfValue activeMap = map;
                if (ns != null)
                {
                    var dictionary = Resolve(pdf, ns);
                    if (dictionary == null || dictionary.Entries == null || namespaces == null || namespaces.Items == null ||
                        !namespaces.Items.Any(item => ClassicPdf.Same(item, ns)))
                    {
                        report.Issue = "The namespace reference is unreadable or absent from the structure root's Namespaces array.";
                        break;
                    }
                    var name = DocumentAnalysis.Text(Resolve(pdf, dictionary.Get("NS")));
                    if (string.IsNullOrEmpty(name))
                    {
                        report.Issue = "The namespace dictionary has no readable name.";
                        break;
                    }
                    step.Namespace = Bound(name);
                    activeMap = dictionary.Get("RoleMapNS");
                }

                var key = Tuple.Create(ns == null ? 0 : ns.Number, ns == null ? 0 : ns.Generation, role);
                if (!seen.Add(key))
                {
                    report.Issue = "The role mapping contains a cycle.";
                    break;
                }
                step.MapObject = ReferenceLabel(activeMap);
                var dictionaryMap = Resolve(pdf, activeMap);
                if (activeMap != null && (dictionaryMap == null || dictionaryMap.Entries == null))
                {
                    report.Issue = "The active role map does not resolve to a dictionary.";
                    break;
                }
                var mapping = dictionaryMap == null ? null : dictionaryMap.Get(role);
                if (mapping == null)
                {
                    report.TerminalRole = step.Role;
                    report.Complete = true;
                    break;
                }
                var target = Resolve(pdf, mapping);
                if (ns != null && target != null && target.Items != null && target.Items.Count == 2)
                {
                    ns = target.Items[1];
                    target = Resolve(pdf, target.Items[0]);
                }
                else if (ns != null)
                {
                    ns = null;
                    map = null;
                }
                if (target == null || target.Kind != "name" || string.IsNullOrEmpty(target.Text))
                {
                    report.Issue = "The mapped role is unreadable or has an unsupported form.";
                    break;
                }
                role = target.Text;
            }
            if (!report.Complete && report.Issue == null) report.Issue = "The role path exceeded 32 entries.";
            report.Path = steps.ToArray();
            return report;
        }

        private static string ReferenceLabel(PdfValue value)
        {
            return value != null && value.Kind == "reference" ? DocumentAnalysis.ObjectLabel(value) : null;
        }

        private static string Bound(string text)
        {
            const int max = 320;
            int length = Math.Min(text.Length, max);
            if (length < text.Length && char.IsHighSurrogate(text[length - 1])) length--;
            return new string(text.Take(length).Select(ch => char.IsControl(ch) || ch == '\u2028' || ch == '\u2029'
                ? '\ufffd' : ch).ToArray()) + (length < text.Length ? "\u2026" : "");
        }

        private static PdfValue Resolve(ClassicPdf pdf, PdfValue value)
        {
            try { return pdf.Dereference(value); }
            catch (InvalidDataException) { return null; }
        }
    }
}
