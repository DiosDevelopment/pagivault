using System;
using System.Collections.Generic;
using System.IO;

namespace Pagivault.Windows
{
    internal static class PdfNameTree
    {
        internal static Dictionary<string, PdfValue> Read(ClassicPdf pdf, PdfValue root)
        {
            if (root == null) throw new InvalidDataException("The PDF name tree is missing.");
            var values = new Dictionary<string, PdfValue>(StringComparer.Ordinal);
            var visited = new HashSet<int>();
            int nodes = 0;
            Visit(pdf, root, 0, values, visited, ref nodes);
            return values;
        }

        internal static string ByteKey(PdfValue value)
        {
            if (value == null || value.Kind != "string" || value.ByteString == null)
                throw new InvalidDataException("Expected a PDF byte string in the name tree.");
            return PdfSyntax.Bytes.GetString(value.ByteString);
        }

        private static Tuple<string, string> Visit(ClassicPdf pdf, PdfValue reference, int depth,
            Dictionary<string, PdfValue> values, HashSet<int> visited, ref int nodes)
        {
            if (depth > 48 || ++nodes > 10000 || (reference.Kind == "reference" && !visited.Add(reference.Number)))
                throw new InvalidDataException("The PDF name tree is cyclic or exceeds the inspection budget.");
            var node = pdf.Dereference(reference);
            var names = pdf.Dereference(node.Get("Names"));
            var children = pdf.Dereference(node.Get("Kids"));
            string first = null, last = null;
            if (names != null && children == null && names.Items != null && names.Items.Count % 2 == 0)
            {
                for (int index = 0; index < names.Items.Count; index += 2)
                {
                    string key = ByteKey(names.Items[index]);
                    if (values.Count >= 30000 || (last != null && string.CompareOrdinal(last, key) >= 0) || values.ContainsKey(key))
                        throw new InvalidDataException("The PDF name tree contains unordered, duplicate or excessive keys.");
                    values.Add(key, names.Items[index + 1]);
                    if (first == null) first = key;
                    last = key;
                }
            }
            else if (children != null && names == null && children.Items != null && children.Items.Count > 0)
            {
                foreach (var child in children.Items)
                {
                    var bounds = Visit(pdf, child, depth + 1, values, visited, ref nodes);
                    if (bounds.Item1 == null || (last != null && string.CompareOrdinal(last, bounds.Item1) >= 0))
                        throw new InvalidDataException("The PDF name tree contains unordered or empty child ranges.");
                    if (first == null) first = bounds.Item1;
                    last = bounds.Item2;
                }
            }
            else throw new InvalidDataException("The PDF name tree must contain Names or Kids entries.");
            var limits = pdf.Dereference(node.Get("Limits"));
            if ((depth > 0 && limits == null) || (limits != null &&
                (limits.Items == null || limits.Items.Count != 2 || ByteKey(limits.Items[0]) != first || ByteKey(limits.Items[1]) != last)))
                throw new InvalidDataException("The PDF name tree has invalid key limits.");
            return Tuple.Create(first, last);
        }
    }
}
