using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class FormAccessibilityReport
    {
        public bool HasAcroForm { get; set; }
        public bool HasXfa { get; set; }
        public bool Complete { get; set; }
        public bool Review { get; set; }
        public FormAccessibilityField[] Fields { get; set; }
        public FormAccessibilityWidget[] UnassociatedWidgets { get; set; }
        public string[] Notes { get; set; }
    }

    internal sealed class FormAccessibilityField
    {
        public string Object { get; set; }
        public string QualifiedName { get; set; }
        public string MappingName { get; set; }
        public string Tooltip { get; set; }
        public string Role { get; set; }
        public string TypeSource { get; set; }
        public bool DuplicateName { get; set; }
        public FormAccessibilityWidget[] Widgets { get; set; }
    }

    internal sealed class FormAccessibilityWidget
    {
        public string Object { get; set; }
        public int? Page { get; set; }
        public string Membership { get; set; }
        public string Caption { get; set; }
        public string Description { get; set; }
        public string Label { get; set; }
        public string LabelSource { get; set; }
        public string FormTag { get; set; }
        public string StructureDescription { get; set; }
        public string StructureStatus { get; set; }
    }

    internal sealed partial class ClassicPdf
    {
        internal FormAccessibilityReport InspectFormAccessibility()
        {
            var notes = new HashSet<string>(StringComparer.Ordinal);
            var walker = new FormFieldWalker(this, notes);
            bool hasForm = false, hasXfa = false;
            try
            {
                var form = ReadTabEntry(Catalog, "AcroForm");
                hasForm = form != null;
                if (form != null)
                {
                    hasXfa = ReadTabEntry(form, "XFA") != null;
                    var roots = ReadTabEntry(form, "Fields");
                    if (form.Entries == null || roots == null || roots.Items == null)
                        notes.Add("The interactive form has no readable field array.");
                    else walker.Read(roots.Items, null, null, null, null, null, 0);
                }
            }
            catch (InvalidDataException) { notes.Add("The interactive form dictionary could not be read."); }

            int appearanceBudget = 0;
            var annotations = ReadAnnotationLinks(notes, ref appearanceBudget, false);
            var widgetReferences = walker.WidgetFields.Keys.Concat(annotations.Where(item => Named(item.Value.Dictionary.Get("Subtype"), "Widget"))
                .Select(item => item.Key)).Distinct(StringComparer.Ordinal).ToArray();
            if (widgetReferences.Length > FormFieldWalker.ReportingLimit) notes.Add("The widget report exceeds its inspection limit.");
            var claims = new List<FormClaim>();
            Dictionary<int, int> keys = null;
            var tags = PdfEdits.Flatten(Tags).ToDictionary(tag => DocumentAnalysis.ObjectLabel(tag.Reference), StringComparer.Ordinal);
            if (structure != null && widgetReferences.Length != 0)
            {
                var ownershipNotes = new List<string>();
                try
                {
                    claims = ReadContentClaims(tags.Values, -1, ownershipNotes);
                    keys = ReadFormParentKeys(ownershipNotes);
                    if (parentEntries == null) PrepareParentTree();
                }
                catch (InvalidDataException)
                {
                    keys = null;
                    ownershipNotes.Add("Widget structure ownership could not be completely inspected.");
                }
                foreach (var note in ownershipNotes) notes.Add(note);
            }
            var byWidget = claims.Where(claim => claim.Whole).ToLookup(claim => DocumentAnalysis.ObjectLabel(claim.Target), StringComparer.Ordinal);
            var widgetsByField = new Dictionary<FormAccessibilityField, List<FormAccessibilityWidget>>();
            var unassociated = new List<FormAccessibilityWidget>();
            foreach (string id in widgetReferences.Take(FormFieldWalker.ReportingLimit))
            {
                AnnotationLinks pageEntry;
                annotations.TryGetValue(id, out pageEntry);
                FormAccessibilityField field;
                walker.WidgetFields.TryGetValue(id, out field);
                var dictionary = pageEntry == null ? Resolve(walker.WidgetReferences[id]) : pageEntry.Dictionary;
                FormAccessibilityWidget row;
                try { row = DescribeAccessibleWidget(id, dictionary, field, pageEntry, byWidget[id].Take(2).ToArray(), keys, tags); }
                catch (InvalidDataException)
                {
                    notes.Add("Widget " + id + " contains unreadable accessibility metadata.");
                    row = new FormAccessibilityWidget { Object = id, Membership = "unverified", StructureStatus = "unverified" };
                }
                if (field == null) unassociated.Add(row);
                else
                {
                    List<FormAccessibilityWidget> rows;
                    if (!widgetsByField.TryGetValue(field, out rows)) widgetsByField.Add(field, rows = new List<FormAccessibilityWidget>());
                    rows.Add(row);
                }
            }
            foreach (var field in walker.Fields)
            {
                List<FormAccessibilityWidget> rows;
                field.Widgets = widgetsByField.TryGetValue(field, out rows) ? rows.ToArray() : new FormAccessibilityWidget[0];
            }
            foreach (var group in walker.Fields.Where(field => field.QualifiedName != null).GroupBy(field => field.QualifiedName, StringComparer.Ordinal))
                if (group.Skip(1).Any()) foreach (var field in group) field.DuplicateName = true;
            return new FormAccessibilityReport { HasAcroForm = hasForm, HasXfa = hasXfa, Complete = notes.Count == 0 && !hasXfa,
                Review = notes.Count != 0 || hasXfa || unassociated.Count != 0 || walker.Fields.Any(field => field.DuplicateName ||
                    field.Role == "unknown" || field.Widgets.Length == 0 || field.Widgets.Any(widget =>
                        widget.Label == null || widget.Membership != "on-page" || widget.StructureStatus != "matched")),
                Fields = walker.Fields.ToArray(), UnassociatedWidgets = unassociated.ToArray(), Notes = notes.OrderBy(note => note, StringComparer.Ordinal).ToArray() };
        }

        private FormAccessibilityWidget DescribeAccessibleWidget(string id, PdfValue dictionary, FormAccessibilityField field,
            AnnotationLinks pageEntry, FormClaim[] claims, Dictionary<int, int> keys, Dictionary<string, PdfTag> tags)
        {
            int? page = pageEntry != null && pageEntry.Pages.Count == 1 ? (int?)pageEntry.Pages[0] : null;
            var declared = dictionary.Get("P");
            string membership = pageEntry == null ? "not-on-page" : !page.HasValue ? "multiple-page-entries" :
                declared != null && declared.Kind != "null" && !Same(declared, Pages[page.Value]) ? "page-mismatch" : "on-page";
            var appearance = ReadTabEntry(dictionary, "MK");
            var row = new FormAccessibilityWidget { Object = id, Page = page + 1, Membership = membership,
                Caption = appearance == null ? null : ReadFormLabel(appearance, "CA"), Description = ReadFormLabel(dictionary, "Contents"),
                StructureStatus = claims.Length == 0 ? "no-claim" : "unverified" };
            if (field != null)
            {
                row.Label = field.Role == "push-button" ? row.Caption ?? field.Tooltip : field.Tooltip;
                if (row.Label != null) row.LabelSource = field.Role == "push-button" && row.Caption != null ? "MK/CA" : "TU";
            }
            if (claims.Length > 1) row.StructureStatus = "multiple-claims";
            else if (claims.Length == 1)
            {
                row.FormTag = DocumentAnalysis.ObjectLabel(claims[0].Owner);
                var owner = tags[row.FormTag];
                row.StructureDescription = ReadFormLabel(owner.Dictionary, "Alt");
                var rawKey = dictionary.Get("StructParent");
                PdfValue mapped;
                string status = ResolveFormOwnerKey(ReadFormInteger(rawKey), rawKey, false, ReadTabEntry(dictionary, "StructParents") != null,
                    keys, out mapped, "annotation");
                row.StructureStatus = owner.Role != "Form" ? "non-form-owner" :
                    membership != "on-page" || claims[0].Page != page + 1 ? "page-mismatch" :
                    status != "object-owner" ? status : Same(mapped, claims[0].Owner) ? "matched" : mapped.Kind == "null" ? "missing-owner" : "owner-mismatch";
            }
            return row;
        }

        private string ReadFormLabel(PdfValue dictionary, string key)
        {
            var value = ReadTabEntry(dictionary, key);
            if (value == null) return null;
            string text = DocumentAnalysis.Text(value);
            if (text == null) throw new InvalidDataException("A form label is not a PDF string.");
            text = DocumentExport.Clean(text);
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (text.Length <= 512) return text;
            return text.Substring(0, char.IsHighSurrogate(text[511]) ? 511 : 512) + "…";
        }

        private sealed class FormFieldWalker
        {
            internal const int ReportingLimit = 1024;
            private readonly ClassicPdf pdf;
            private readonly HashSet<string> notes;
            private readonly HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            private int budget = 10000;
            internal readonly List<FormAccessibilityField> Fields = new List<FormAccessibilityField>();
            internal readonly Dictionary<string, FormAccessibilityField> WidgetFields = new Dictionary<string, FormAccessibilityField>(StringComparer.Ordinal);
            internal readonly Dictionary<string, PdfValue> WidgetReferences = new Dictionary<string, PdfValue>(StringComparer.Ordinal);

            internal FormFieldWalker(ClassicPdf pdf, HashSet<string> notes) { this.pdf = pdf; this.notes = notes; }

            internal void Read(IEnumerable<PdfValue> references, PdfValue parent, string prefix, string inheritedType,
                string inheritedTypeSource, int? inheritedFlags, int depth)
            {
                foreach (var reference in references)
                {
                    if (--budget < 0 || depth > 48 || Fields.Count >= ReportingLimit)
                    { notes.Add("The AcroForm field tree exceeds its inspection limit."); return; }
                    if (reference.Kind != "reference") { notes.Add("The AcroForm field tree contains a non-reference child."); continue; }
                    string id = DocumentAnalysis.ObjectLabel(reference);
                    if (!seen.Add(id)) { notes.Add("The AcroForm field tree contains a repeated or cyclic reference."); continue; }
                    try
                    {
                        var field = pdf.Resolve(reference);
                        if (field.Entries == null || !ParentMatches(field, parent))
                        { notes.Add("Field " + id + " has an invalid dictionary or parent reference."); continue; }
                        string partial = pdf.ReadFormLabel(field, "T");
                        string name = prefix == null ? partial : partial == null ? prefix : prefix + "." + partial;
                        if (name != null && name.Length > 512) name = name.Substring(0, char.IsHighSurrogate(name[511]) ? 511 : 512) + "…";
                        var type = pdf.ReadTabEntry(field, "FT");
                        string fieldType = type == null ? inheritedType : type.Kind == "name" ? type.Text : null;
                        string typeSource = type == null ? inheritedTypeSource : id;
                        var flags = pdf.ReadTabEntry(field, "Ff");
                        int? fieldFlags = flags == null ? inheritedFlags : flags.Integer();
                        var kids = pdf.ReadTabEntry(field, "Kids");
                        bool merged = Named(field.Get("Subtype"), "Widget");
                        if (kids != null && (kids.Items == null || merged))
                        { notes.Add("Field " + id + " has an invalid child array."); continue; }
                        var childWidgets = new List<PdfValue>();
                        var childFields = new List<PdfValue>();
                        if (kids != null)
                        {
                            if (kids.Items.Count > 10000 || kids.Items.Count > budget) { notes.Add("The AcroForm child array exceeds its inspection limit."); continue; }
                            foreach (var child in kids.Items)
                            {
                                try
                                {
                                    var node = child.Kind == "reference" ? pdf.Resolve(child) : child;
                                    bool separate = Named(node.Get("Subtype"), "Widget") && pdf.ReadTabEntry(node, "T") == null &&
                                        pdf.ReadTabEntry(node, "FT") == null && pdf.ReadTabEntry(node, "Kids") == null;
                                    (separate ? childWidgets : childFields).Add(child);
                                }
                                catch (InvalidDataException) { notes.Add("Field " + id + " has an unresolved child reference."); }
                            }
                        }
                        if (childFields.Count != 0)
                        {
                            if (childWidgets.Count != 0) notes.Add("Field " + id + " mixes child fields and separate widgets.");
                            Read(childFields, reference, name, fieldType, typeSource, fieldFlags, depth + 1);
                            continue;
                        }
                        var row = new FormAccessibilityField { Object = id, QualifiedName = name, Tooltip = pdf.ReadFormLabel(field, "TU"),
                            MappingName = pdf.ReadFormLabel(field, "TM"), Role = FieldRole(fieldType, fieldFlags.GetValueOrDefault()), TypeSource = typeSource };
                        Fields.Add(row);
                        if (merged) AddWidget(reference, row);
                        foreach (var widget in childWidgets)
                        {
                            if (--budget < 0) { notes.Add("The AcroForm field tree exceeds its inspection limit."); return; }
                            if (widget.Kind != "reference" || !seen.Add(DocumentAnalysis.ObjectLabel(widget)) || !ParentMatches(pdf.Resolve(widget), reference))
                            { notes.Add("Field " + id + " has a repeated widget or a widget with the wrong parent."); continue; }
                            AddWidget(widget, row);
                        }
                    }
                    catch (InvalidDataException) { notes.Add("Field " + id + " contains unreadable accessibility metadata."); }
                }
            }

            private bool ParentMatches(PdfValue field, PdfValue expected)
            {
                var actual = field.Get("Parent");
                return expected == null ? actual == null || actual.Kind == "null" : Same(actual, expected);
            }

            private void AddWidget(PdfValue reference, FormAccessibilityField field)
            {
                string id = DocumentAnalysis.ObjectLabel(reference);
                WidgetReferences.Add(id, reference);
                WidgetFields.Add(id, field);
            }

            private static string FieldRole(string type, int flags)
            {
                switch (type)
                {
                    case "Tx": return "text";
                    case "Sig": return "signature";
                    case "Ch": return (flags & (1 << 17)) != 0 ? "combo-box" : "list-box";
                    case "Btn": return (flags & (1 << 16)) != 0 ? "push-button" : (flags & (1 << 15)) != 0 ? "radio-button" : "check-box";
                    default: return "unknown";
                }
            }
        }
    }
}
