using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class LinkDestinationResult
    {
        internal string Identity, Level, Evidence;
    }

    internal sealed class LinkDestinationReader
    {
        private readonly ClassicPdf pdf;
        private readonly HashSet<string> pageReferences;
        private Dictionary<string, PdfValue> namedDestinations;
        private string nameTreeFailure;
        private bool readNameTree;

        internal LinkDestinationReader(ClassicPdf document)
        {
            pdf = document;
            pageReferences = new HashSet<string>(pdf.Pages.Select(DocumentAnalysis.ObjectLabel), StringComparer.Ordinal);
        }

        internal LinkDestinationResult Inspect(PdfValue annotation)
        {
            try
            {
                var destination = ReadEntry(annotation, "Dest");
                var action = ReadEntry(annotation, "A");
                if (destination != null && action != null) throw new InvalidDataException("The link declares both a destination and an action.");
                if (destination != null) return new LinkDestinationResult { Identity = LocalIdentity(destination) };
                if (action == null) return Manual("No primary link destination or action is recorded. Review the annotation's purpose.");
                var subtype = ReadEntry(action, "S");
                var actionType = ReadEntry(action, "Type");
                if (subtype == null || subtype.Kind != "name" || (actionType != null && !ClassicPdf.Named(actionType, "Action")))
                    throw new InvalidDataException("The primary link action has an invalid dictionary or subtype.");
                var next = ReadEntry(action, "Next");
                if (next != null && next.Entries == null && next.Items == null)
                    throw new InvalidDataException("The additional action chain is not a dictionary or array.");
                LinkDestinationResult result;
                switch (subtype.Text)
                {
                    case "GoTo": result = new LinkDestinationResult { Identity = LocalIdentity(action.Get("D")) }; break;
                    case "URI": result = InspectUri(action); break;
                    case "GoToR": result = InspectRemote(action); break;
                    case "GoToE": result = InspectEmbedded(action); break;
                    case "Named":
                        var name = pdf.Dereference(action.Get("N"));
                        if (name == null || name.Kind != "name") throw new InvalidDataException("The named action has no valid /N name.");
                        result = Manual("The link uses a viewer action. Review its behavior in the intended viewer.");
                        break;
                    default: result = Manual("The link uses an action that requires manual inspection. Pagivault does not execute PDF actions."); break;
                }
                if (next == null) return result;
                string summary = result.Evidence == null ? "The primary destination resolves." : result.Evidence;
                return Manual(summary + " Review the additional action chain separately.");
            }
            catch (InvalidDataException error)
            {
                return new LinkDestinationResult { Level = "Review", Evidence = error.Message };
            }
        }

        internal int? ChapterPage(PdfValue item)
        {
            var result = Inspect(item);
            const string prefix = "local:";
            if (result.Identity == null || !result.Identity.StartsWith(prefix, StringComparison.Ordinal)) return null;
            int separator = result.Identity.IndexOf(':', prefix.Length);
            string page = result.Identity.Substring(prefix.Length, separator - prefix.Length);
            int index = pdf.Pages.FindIndex(reference => DocumentAnalysis.ObjectLabel(reference) == page);
            return index < 0 ? (int?)null : index + 1;
        }

        private static LinkDestinationResult Manual(string evidence, string identity = null)
        {
            return new LinkDestinationResult { Identity = identity, Level = "Manual", Evidence = evidence };
        }

        private PdfValue ReadEntry(PdfValue dictionary, string key)
        {
            var value = pdf.Dereference(dictionary.Get(key));
            return value == null || value.Kind == "null" ? null : value;
        }

        private string LocalIdentity(PdfValue value)
        {
            var target = pdf.Dereference(value);
            if (target == null) throw new InvalidDataException("The local link has no destination.");
            if (target.Kind == "name" || target.Kind == "string")
            {
                target = ResolveNamed(target);
                if (target == null) throw new InvalidDataException("The named destination is missing from the document.");
                if (target.Entries != null) target = pdf.Dereference(target.Get("D"));
            }
            return "local:" + ExplicitIdentity(target, false);
        }

        private PdfValue ResolveNamed(PdfValue name)
        {
            if (name.Kind == "name")
            {
                var dictionary = ReadEntry(pdf.Catalog, "Dests");
                if (dictionary != null && dictionary.Entries == null) throw new InvalidDataException("The catalog /Dests entry is not a dictionary.");
                return dictionary == null ? null : pdf.Dereference(dictionary.Get(name.Text));
            }
            if (!readNameTree)
            {
                readNameTree = true;
                try
                {
                    var names = ReadEntry(pdf.Catalog, "Names");
                    if (names != null && names.Entries == null) throw new InvalidDataException();
                    var tree = names == null ? null : ReadEntry(names, "Dests");
                    namedDestinations = tree == null ? new Dictionary<string, PdfValue>(StringComparer.Ordinal) : PdfNameTree.Read(pdf, tree);
                }
                catch (InvalidDataException) { nameTreeFailure = "The document's destination name tree could not be resolved."; }
            }
            if (nameTreeFailure != null) throw new InvalidDataException(nameTreeFailure);
            PdfValue value;
            return namedDestinations.TryGetValue(PdfNameTree.ByteKey(name), out value) ? pdf.Dereference(value) : null;
        }

        private string ExplicitIdentity(PdfValue value, bool remote)
        {
            if (value == null || value.Items == null || value.Items.Count < 2)
                throw new InvalidDataException("The explicit destination is not a page and view array.");
            var items = value.Items;
            string page = ReadPage(items[0], remote);
            var view = pdf.Dereference(items[1]);
            if (view.Kind != "name") throw new InvalidDataException("The destination view is not a PDF name.");
            int arguments;
            switch (view.Text)
            {
                case "Fit": case "FitB": arguments = 0; break;
                case "FitH": case "FitV": case "FitBH": case "FitBV": arguments = 1; break;
                case "XYZ": arguments = 3; break;
                case "FitR": arguments = 4; break;
                default: throw new InvalidDataException("The destination uses an unrecognized view name.");
            }
            if (items.Count != arguments + 2) throw new InvalidDataException("The destination view has the wrong number of parameters.");
            var parameters = items.Skip(2).Select(item => ReadCoordinate(pdf.Dereference(item), view.Text != "FitR")).ToArray();
            if (view.Text == "FitR" && (parameters[0] >= parameters[2] || parameters[1] >= parameters[3]))
                throw new InvalidDataException("The destination rectangle has reversed or empty bounds.");
            if (view.Text == "XYZ" && parameters[2].HasValue)
            {
                if (parameters[2] < 0) throw new InvalidDataException("The destination zoom is negative.");
                if (parameters[2] == 0) parameters[2] = null;
            }
            return page + ":" + view.Text + ":" + string.Join(",", parameters.Select(item => item.HasValue ?
                item.Value.ToString("R", CultureInfo.InvariantCulture) : "null"));
        }

        private string ReadPage(PdfValue value, bool remote)
        {
            if (remote)
            {
                var number = pdf.Dereference(value);
                int page;
                if (number.Kind == "number" && int.TryParse(number.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out page) && page >= 0)
                    return page.ToString(CultureInfo.InvariantCulture);
                throw new InvalidDataException("The remote destination page must be a nonnegative integer.");
            }
            if (value.Kind == "reference")
            {
                string label = DocumentAnalysis.ObjectLabel(value);
                if (pageReferences.Contains(label)) return label;
            }
            throw new InvalidDataException("The local destination does not refer to an active page in this document.");
        }

        private static double? ReadCoordinate(PdfValue value, bool nullable)
        {
            if (nullable && value.Kind == "null") return null;
            if (value.Kind == "number") return value.Real();
            throw new InvalidDataException("A destination view parameter is not a supported number or null.");
        }

        private LinkDestinationResult InspectUri(PdfValue action)
        {
            string value = DocumentAnalysis.Text(pdf.Dereference(action.Get("URI")));
            Uri uri;
            if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 ||
                !Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out uri) || !uri.IsWellFormedOriginalString())
                throw new InvalidDataException("The link URI is missing or malformed.");
            if (!uri.IsAbsoluteUri)
            {
                var catalogUri = pdf.Dereference(pdf.Catalog.Get("URI"));
                string baseAddress = catalogUri == null ? null : DocumentAnalysis.Text(pdf.Dereference(catalogUri.Get("Base")));
                Uri baseUri;
                if (baseAddress == null || !Uri.TryCreate(baseAddress, UriKind.Absolute, out baseUri) ||
                    !baseUri.IsWellFormedOriginalString() || !Uri.TryCreate(baseUri, uri, out uri))
                    return Manual("The URI is relative. Review it against the document's intended base address.");
            }
            if (uri.Scheme != "https" && uri.Scheme != "http" && uri.Scheme != "mailto")
                return Manual("The link uses an external URI scheme that requires manual review.");
            return Manual("The external URI is syntactically valid. Availability needs manual review.", "uri:" + uri.AbsoluteUri);
        }

        private LinkDestinationResult InspectRemote(PdfValue action)
        {
            if (!HasFileSpecification(ReadEntry(action, "F")))
                throw new InvalidDataException("The remote go-to action has no usable file specification.");
            CheckExternalDestination(action, "remote");
            return Manual("The remote go-to target needs manual review in its destination document.");
        }

        private bool HasFileSpecification(PdfValue file)
        {
            if (file != null && file.Entries != null)
                file = ReadEntry(file, "UF") ?? ReadEntry(file, "F") ?? ReadEntry(file, "DOS") ?? ReadEntry(file, "Mac") ?? ReadEntry(file, "Unix");
            return !string.IsNullOrWhiteSpace(DocumentAnalysis.Text(file));
        }

        private void CheckExternalDestination(PdfValue action, string kind)
        {
            var target = ReadEntry(action, "D");
            if (target == null) throw new InvalidDataException("The " + kind + " go-to action has no destination.");
            if (target.Kind != "name" && target.Kind != "string") ExplicitIdentity(target, true);
        }

        private LinkDestinationResult InspectEmbedded(PdfValue action)
        {
            CheckExternalDestination(action, "embedded");
            var file = ReadEntry(action, "F");
            var target = ReadEntry(action, "T");
            if ((file != null && !HasFileSpecification(file)) || (file == null && target == null))
                throw new InvalidDataException("The embedded go-to action has no usable root file or target path.");
            var visited = new HashSet<PdfValue>();
            while (target != null)
            {
                if (!visited.Add(target) || visited.Count > 48)
                    throw new InvalidDataException("The embedded go-to target path is cyclic or exceeds the inspection limit.");
                var relation = ReadEntry(target, "R");
                var name = ReadEntry(target, "N");
                var page = ReadEntry(target, "P");
                var annotation = ReadEntry(target, "A");
                if (ClassicPdf.Named(relation, "P"))
                {
                    if (name != null || page != null || annotation != null)
                        throw new InvalidDataException("A parent step in an embedded target path contains child selectors.");
                }
                else if (!ClassicPdf.Named(relation, "C") || (name != null ? name.Kind != "string" || page != null || annotation != null :
                    !IsAttachmentSelector(page) || !IsAttachmentSelector(annotation)))
                    throw new InvalidDataException("The embedded target path has an invalid child or attachment selector.");
                target = ReadEntry(target, "T");
            }
            return Manual("The embedded go-to target path has valid syntax. Review the destination in the intended viewer.");
        }

        private static bool IsAttachmentSelector(PdfValue value)
        {
            int number;
            return value != null && (value.Kind == "string" || (value.Kind == "number" &&
                int.TryParse(value.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number) && number >= 0));
        }
    }
}
