using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Pagivault.Windows
{
    internal sealed class PdfEdits
    {
        private readonly ClassicPdf source;
        private readonly Dictionary<int, string> changes = new Dictionary<int, string>();
        private readonly Dictionary<string, Action<ClassicPdf>> expectations = new Dictionary<string, Action<ClassicPdf>>();
        private readonly Dictionary<int, List<PdfValue>> orders = new Dictionary<int, List<PdfValue>>();
        private readonly Dictionary<int, string> changedRoles = new Dictionary<int, string>();
        private readonly Dictionary<int, PdfValue> modifiedGrids = new Dictionary<int, PdfValue>();
        private readonly Dictionary<int, int> repairedMcids = new Dictionary<int, int>();
        private readonly HashSet<int> removedContainers = new HashSet<int>();
        private readonly HashSet<int> tabOrderPages = new HashSet<int>();
        private readonly Dictionary<int, HashSet<string>> widgetScope = new Dictionary<int, HashSet<string>>();
        private readonly Dictionary<int, PageMarkup> markup = new Dictionary<int, PageMarkup>();
        private readonly Dictionary<int, PageTextEditor> text = new Dictionary<int, PageTextEditor>();

        internal PdfEdits(ClassicPdf source) { this.source = source; }
        internal bool HasChanges { get { return changes.Count > 0 || HasVisualEdits; } }
        internal bool HasVisualEdits { get { return markup.Count > 0 || text.Values.Any(item => item.HasEdits); } }

        private PageTextEditor TextEditor(int page)
        {
            PageTextEditor editor;
            if (!text.TryGetValue(page, out editor))
                text.Add(page, editor = new PageTextEditor(source, page));
            return editor;
        }

        internal void ReplacePageText(WorkerEdit edit) { TextEditor(edit.Page).Replace(edit.Number, edit.Value); }
        internal TextArea[] TextAreas(int page) { return TextEditor(page).Areas.ToArray(); }

        internal RectangleF[] VisualBounds(int page)
        {
            PageTextEditor editor;
            PageMarkup marks;
            var areas = text.TryGetValue(page, out editor) ? editor.ChangedBounds : Enumerable.Empty<RectangleF>();
            if (markup.TryGetValue(page, out marks)) areas = areas.Concat(marks.ChangedBounds);
            return areas.ToArray();
        }

        internal void AddMarkup(WorkerEdit edit)
        {
            PageMarkup page;
            if (!markup.TryGetValue(edit.Page, out page))
                markup.Add(edit.Page, page = new PageMarkup(source, edit.Page));
            page.Add(edit);
        }

        private byte[] Candidate()
        {
            if (!HasVisualEdits)
            {
                var remaining = changes.Keys.Where(key => !widgetScope.ContainsKey(key)).ToArray();
                return source.Incremental(changes, remaining.Length != 0 && remaining.All(tabOrderPages.Contains),
                    widgetScope.Count == 0 ? null : widgetScope);
            }
            if (widgetScope.Count != 0) throw new InvalidDataException("Save the widget association edits before adding visual edits.");
            var pending = new Dictionary<int, string>(changes);
            var streams = new Dictionary<int, string>();
            int next = NextNewObjectNumber();
            foreach (var page in text.Where(item => item.Value.HasEdits).OrderBy(item => item.Key))
            {
                Action<ClassicPdf> check;
                streams.Add(page.Key, page.Value.Write(pending, ref next, !markup.ContainsKey(page.Key), out check));
                expectations["text:" + page.Key] = check;
            }
            foreach (var page in markup.OrderBy(item => item.Key))
            {
                string stream;
                streams.TryGetValue(page.Key, out stream);
                expectations["page:" + page.Key] = page.Value.Write(pending, ref next, stream);
            }
            return source.Incremental(pending);
        }

        internal static IEnumerable<PdfTag> Flatten(IEnumerable<PdfTag> tags)
        {
            foreach (var tag in tags)
            {
                yield return tag;
                foreach (var child in Flatten(tag.Children)) yield return child;
            }
        }

        internal void FigureAlt(PdfTag tag, string value)
        {
            if (tag.Role != "Figure" || !Flatten(source.Tags).Contains(tag))
                throw new InvalidDataException("Select a resolved figure tag.");
            var old = tag.Dictionary.Get("Alt");
            if (old != null && old.Kind != "string") throw new InvalidDataException("Existing alternate text must be a direct string.");
            Set(tag.Reference, tag.Dictionary, "Alt", value);
        }

        internal void Language(string value)
        {
            if (!Regex.IsMatch(value, @"\A[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8})*\z"))
                throw new InvalidDataException("Enter a language identifier such as en or en-US.");
            var current = source.Catalog.Get("Lang");
            if (current != null && current.Kind != "string") throw new InvalidDataException("Existing language must be a direct string.");
            Set(source.Trailer.Get("Root"), source.Catalog, "Lang", value);
        }

        internal void AddChapter(int page, string title)
        {
            if (page < 0 || page >= source.Pages.Count) throw new InvalidDataException("Choose an existing page for the chapter.");
            if (string.IsNullOrWhiteSpace(title) || title.Length > 200 || title.Any(char.IsControl))
                throw new InvalidDataException("Enter a chapter title of up to 200 printable characters.");
            source.RequireEditable();
            var draft = Preview();
            var outline = new PdfChapters(draft);
            int number = NextNewObjectNumber();
            if (number > 999997 || outline.Rows.Count >= 2000) throw new InvalidDataException("The PDF chapter limit was reached.");
            var chapter = ClassicPdf.Reference(number, 0);
            var rootRef = outline.Root ?? ClassicPdf.Reference(number + 1, 0);
            string chapterLabel = DocumentAnalysis.ObjectLabel(chapter);
            string rootLabel = DocumentAnalysis.ObjectLabel(rootRef);
            string previous = outline.Last == null ? "" : " /Prev " + DocumentAnalysis.ObjectLabel(outline.Last);
            changes.Add(number, "<< /Title " + PdfString(title) + " /Parent " + rootLabel + previous +
                " /Dest [" + DocumentAnalysis.ObjectLabel(draft.Pages[page]) + " /Fit] >>");
            if (outline.Root == null)
            {
                changes.Add(rootRef.Number, "<< /Type /Outlines /First " + chapterLabel + " /Last " + chapterLabel + " /Count 1 >>");
                Patch(draft.Trailer.Get("Root"), draft.Catalog, "Outlines", rootLabel);
            }
            else
            {
                var root = draft.Resolve(rootRef);
                if (outline.Last == null) Patch(rootRef, root, "First", chapterLabel);
                else Patch(outline.Last, draft.Resolve(outline.Last), "Next", chapterLabel);
                Patch(rootRef, root, "Last", chapterLabel);
                Patch(rootRef, root, "Count", (outline.Visible + 1).ToString(CultureInfo.InvariantCulture));
            }
            outline.Rows.Add(new PdfChapter { Object = chapterLabel, Title = title, Depth = 0, Page = page + 1 });
            expectations["chapters"] = copy =>
            {
                var saved = new PdfChapters(copy);
                if (saved.Rows.Count != outline.Rows.Count || saved.Visible != outline.Visible + 1 ||
                    !saved.Rows.Zip(outline.Rows, (a, b) => a.Object == b.Object && a.Title == b.Title && a.Depth == b.Depth && a.Page == b.Page).All(same => same))
                    throw new InvalidDataException("The chapter outline could not be verified after reopening.");
            };
        }

        internal void ActualText(PdfTag tag, string value)
        {
            if (!Flatten(source.Tags).Contains(tag) || tag.Children.Count != 0 || tag.Mcid < 0 ||
                tag.Role == "Figure" || tag.Role == "Table")
                throw new InvalidDataException("Select a resolved text leaf with page-scoped marked content.");
            var old = tag.Dictionary.Get("ActualText");
            if (old != null && old.Kind != "string")
                throw new InvalidDataException("Existing replacement text must be a direct string.");
            Set(tag.Reference, tag.Dictionary, "ActualText", value);
        }

        internal static bool IsHeading(string role)
        {
            return role != null && role.Length == 2 && role[0] == 'H' && role[1] >= '1' && role[1] <= '6';
        }

        internal void HeadingLevel(PdfTag tag, int level)
        {
            if (level < 1 || level > 6) throw new InvalidDataException("Choose a heading level from 1 to 6.");
            var proposed = "H" + level.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!IsHeading(PendingDictionary(tag.Reference, tag.Dictionary).Get("S").Text) || !source.CanUseStandardRole(tag, proposed))
                throw new InvalidDataException("Select an existing standard H1–H6 tag outside custom role mappings and namespaces.");
            SetRole(tag, proposed);
        }

        private static readonly string[] TextRoles = { "P", "H", "H1", "H2", "H3", "H4", "H5", "H6" };
        private static readonly string[] SectionRoles = { "Part", "Art", "Sect", "Div" };
        private static readonly HashSet<string> InlineRoles = new HashSet<string>(StringComparer.Ordinal) {
            "Span", "Link", "Quote", "Reference", "Code", "Lbl", "RB", "RT", "RP"
        };

        internal static string[] CompatibleRoleChoices(string role)
        {
            var family = TextRoles.Contains(role) ? TextRoles : SectionRoles.Contains(role) ? SectionRoles : new string[0];
            return family.Where(candidate => candidate != role).ToArray();
        }

        internal void ChangeTagRole(PdfTag tag, string proposed)
        {
            ValidateTagRoleChange(tag, proposed);
            SetRole(tag, proposed);
        }

        internal void ReplaceTagRoles(string current, string proposed)
        {
            if (!CompatibleRoleChoices(current).Contains(proposed))
                throw new InvalidDataException("Choose two compatible standard tag roles.");
            var draft = Preview();
            var matches = Flatten(draft.Tags).Where(tag => ClassicPdf.Named(tag.Dictionary.Get("S"), current)).Take(101).ToArray();
            if (matches.Length == 0) throw new InvalidDataException("No tags have the selected authored role.");
            if (matches.Length > 100) throw new InvalidDataException("Bulk role replacement supports up to 100 matching tags.");
            var original = Flatten(source.Tags).ToDictionary(tag => tag.Reference.Number);
            var targets = new List<PdfTag>();
            foreach (var match in matches)
            {
                PdfTag target;
                if (!original.TryGetValue(match.Reference.Number, out target) || !ClassicPdf.Same(match.Reference, target.Reference))
                    throw new InvalidDataException("Save and reopen the draft before replacing roles on newly created tags.");
                ValidateTagRoleChange(target, proposed);
                targets.Add(target);
            }
            foreach (var target in targets) SetRole(target, proposed);
        }

        private void ValidateTagRoleChange(PdfTag tag, string proposed)
        {
            var dictionary = PendingDictionary(tag.Reference, tag.Dictionary);
            string current = dictionary.Get("S").Text;
            if (!CompatibleRoleChoices(current).Contains(proposed) || !source.CanUseStandardRole(tag, proposed))
                throw new InvalidDataException("Choose a compatible standard role outside custom role mappings and namespaces.");
            if (dictionary.Get("A") != null || dictionary.Get("C") != null)
                throw new InvalidDataException("Review the tag's attributes and class assignments before changing its role.");

            var parentRef = dictionary.Get("P");
            var parent = ResolveTag(parentRef);
            bool groupParent = parent != null && (CanReorderChildren(parent.Role) || parent.Role == "Art") &&
                source.CanUseStandardRole(parent, parent.Role);
            if (!groupParent && !ClassicPdf.Same(parentRef, source.StructureRootReference))
                throw new InvalidDataException("Choose a tag under a standard document or section group.");
            if (TextRoles.Contains(current))
            {
                if (Flatten(tag.Children).Any(child => !InlineRoles.Contains(child.Role) ||
                    !source.CanUseStandardRole(child, child.Role)))
                    throw new InvalidDataException("A text role change requires standard inline descendants.");
            }
            else
            {
                var kids = source.Dereference(dictionary.Get("K"));
                var references = kids != null && kids.Items != null ? kids.Items.ToArray() :
                    dictionary.Get("K") == null ? new PdfValue[0] : new[] { dictionary.Get("K") };
                var known = new HashSet<string>(Flatten(source.Tags).Select(child => DocumentAnalysis.ObjectLabel(child.Reference)), StringComparer.Ordinal);
                if (references.Any(reference => reference.Kind != "reference" || !known.Contains(DocumentAnalysis.ObjectLabel(reference))))
                    throw new InvalidDataException("A section role change requires structure children without direct marked content.");
            }
        }

        private void SetRole(PdfTag tag, string proposed)
        {
            Patch(tag.Reference, tag.Dictionary, "S", "/" + proposed);
            changedRoles[tag.Reference.Number] = proposed;
            expectations[tag.Reference.Number + ":S"] = copy =>
            {
                var saved = copy.Resolve(tag.Reference);
                var expected = PendingDictionary(tag.Reference, tag.Dictionary);
                if (!ClassicPdf.Named(saved.Get("S"), proposed) ||
                    new[] { "K", "Pg" }.Any(key => RawValue(copy, saved, key) != RawValue(source, expected, key)))
                    throw new InvalidDataException("The structure role or its original content association did not survive reopening.");
            };
        }

        private static string RawValue(ClassicPdf pdf, PdfValue dictionary, string key)
        {
            var value = dictionary.Get(key);
            return value == null ? null : pdf.Raw(value);
        }

        internal void HeaderScope(PdfTag tag, string value)
        {
            var scope = new[] { "Row", "Column", "Both" }.FirstOrDefault(item =>
                string.Equals(item, value, StringComparison.OrdinalIgnoreCase));
            if (scope == null) throw new InvalidDataException("Choose Row, Column or Both for the header scope.");
            if (!ClassicPdf.Named(tag.Dictionary.Get("S"), "TH"))
                throw new InvalidDataException("Select a standard table header.");
            FindTable(tag, true);
            var attributes = TableGrid.DirectAttributes(PendingDictionary(tag.Reference, tag.Dictionary));
            var previousScope = attributes == null ? null : attributes.Get("Scope");
            if (previousScope != null && previousScope.Kind != "name")
                throw new InvalidDataException("The existing table header scope must be a direct name.");
            SetTableAttribute(tag, "Scope", "/" + scope);
        }

        internal void CellSpan(PdfTag tag, int height, int width)
        {
            if (height < 1 || height > TableGrid.Limit || width < 1 || width > TableGrid.Limit)
                throw new InvalidDataException("Table spans must be from 1 to 256.");
            var table = FindTable(tag, false);
            SetTableAttribute(tag, "RowSpan", height.ToString(System.Globalization.CultureInfo.InvariantCulture));
            SetTableAttribute(tag, "ColSpan", width.ToString(System.Globalization.CultureInfo.InvariantCulture));
            modifiedGrids[table.Number] = table;
        }

        internal void CellHeaders(PdfTag tag, string headerList)
        {
            var headers = ClassicPdf.ParseReferences(headerList, 64);
            var table = FindTable(tag, false);
            var preview = Preview();
            if (EnsureHeaderIdentifiers(preview, table, tag.Reference, headers)) preview = Preview();
            string values = ValidatedHeaderStrings(preview, table, tag.Reference, headers);
            SetTableAttribute(tag, "Headers", values);
            expectations[tag.Reference.Number + ":Headers"] = copy =>
            {
                if (ValidatedHeaderStrings(copy, table, tag.Reference, headers) != values)
                    throw new InvalidDataException("A referenced table header identifier changed during reopening.");
            };
        }

        private bool EnsureHeaderIdentifiers(ClassicPdf pdf, PdfValue table, PdfValue cell, PdfValue[] headers)
        {
            var selected = ResolveHeaderCells(pdf, table, cell, headers);
            var missing = headers.Zip(selected, (reference, dictionary) => new { reference, dictionary })
                .Where(item => item.dictionary.Get("ID") == null).Select(item => item.reference).ToArray();
            if (missing.Length == 0) return false;

            var rootReference = pdf.StructureRootReference;
            var root = pdf.Resolve(rootReference);
            var originalTree = root.Get("IDTree");
            if (originalTree != null && (originalTree.Entries == null || originalTree.Entries.Count != 1 ||
                originalTree.Get("Names") == null || originalTree.Get("Names").Items == null))
                throw new InvalidDataException("New identifiers require an absent IDTree or a direct root Names array.");
            var index = new SortedDictionary<string, PdfValue>(StringComparer.Ordinal);
            if (originalTree != null)
                foreach (var entry in pdf.ReadStructureIds()) index.Add(entry.Key, entry.Value);
            foreach (var assigned in Flatten(pdf.Tags).Where(item => item.Dictionary.Get("ID") != null))
            {
                string key = PdfNameTree.ByteKey(assigned.Dictionary.Get("ID"));
                PdfValue reference;
                if (key.Length == 0 || !index.TryGetValue(key, out reference) || !ClassicPdf.Same(reference, assigned.Reference))
                    throw new InvalidDataException("Existing structure identifiers must resolve before generating new ones.");
            }
            if (index.Count + missing.Length > 10000 || index.Any(entry => entry.Value.Kind != "reference" ||
                entry.Key != PdfNameTree.ByteKey(pdf.Resolve(entry.Value).Get("ID"))))
                throw new InvalidDataException("The existing identifier index contains unsupported entries.");
            foreach (var reference in missing)
            {
                string basis = "Pagivault." + reference.Number.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    "." + reference.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string key = basis;
                for (int suffix = 1; index.ContainsKey(key); suffix++)
                    key = basis + "." + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
                index.Add(key, reference);
                Patch(reference, source.Resolve(reference), "ID", HexString(key));
            }
            string tree = "<< /Names [" + string.Join(" ", index.Select(item => HexString(item.Key) + " " +
                DocumentAnalysis.ObjectLabel(item.Value))) + "] >>";
            Patch(rootReference, source.Resolve(rootReference), "IDTree", tree);
            expectations[rootReference.Number + ":IDTree"] = copy =>
            {
                if (RawValue(copy, copy.Resolve(rootReference), "IDTree") != tree)
                    throw new InvalidDataException("The edited structure identifier index did not survive reopening.");
            };
            return true;
        }

        private static PdfValue[] ResolveHeaderCells(ClassicPdf pdf, PdfValue table, PdfValue cell, PdfValue[] headers)
        {
            var grid = TableGrid.Read(pdf, table);
            if (!grid.Cells.Any(item => item.Number == cell.Number && item.Generation == cell.Generation))
                throw new InvalidDataException("The selected cell is outside the supported table grid.");
            var available = grid.Cells.Where(item => item.Role == "TH").ToDictionary(item => item.Number);
            return headers.Select(header =>
            {
                TableCellPosition location;
                if (ClassicPdf.Same(header, cell) || !available.TryGetValue(header.Number, out location) ||
                    location.Generation != header.Generation)
                    throw new InvalidDataException("Every association must refer to a different TH cell in the same table.");
                return pdf.Resolve(header);
            }).ToArray();
        }

        private static string ValidatedHeaderStrings(ClassicPdf pdf, PdfValue table, PdfValue cell, PdfValue[] headers)
        {
            var selected = ResolveHeaderCells(pdf, table, cell, headers);
            var index = pdf.ReadStructureIds();
            var identities = Flatten(pdf.Tags).Select(tag => tag.Dictionary.Get("ID")).Where(id => id != null)
                .ToLookup(PdfNameTree.ByteKey, StringComparer.Ordinal);
            var values = new List<string>();
            for (int i = 0; i < headers.Length; i++)
            {
                string key = PdfNameTree.ByteKey(selected[i].Get("ID"));
                PdfValue indexed;
                if (key.Length == 0 || key.Length > 1024 || identities[key].Count() != 1 ||
                    !index.TryGetValue(key, out indexed) || !ClassicPdf.Same(indexed, headers[i]))
                    throw new InvalidDataException("Every header must have a unique identifier mapped to that header in the structure IDTree.");
                values.Add(HexString(key));
            }
            return "[" + string.Join(" ", values) + "]";
        }

        private static string HexString(string key)
        {
            return "<" + BitConverter.ToString(PdfSyntax.Bytes.GetBytes(key)).Replace("-", "") + ">";
        }

        internal void RepairParentOwner(PdfTag tag)
        {
            var location = source.FindMissingParentOwner(tag);
            int mcid = tag.ClaimedMcid.Value;
            RestoreDirectOwnerSlot(location, mcid, tag.Reference, location.DirectRootLeaf);
            repairedMcids[tag.Reference.Number] = mcid;
        }

        internal void RepairFormOwner(PdfTag tag, PdfValue target, int? mcid)
        {
            var repair = source.FindMissingFormOwner(tag, target, mcid);
            var location = repair.Entry;
            if (location.Owners.Kind == "reference")
            {
                var reference = location.Owners;
                var array = PendingDictionary(reference, source.Resolve(reference));
                string expected = RestoreNullSlot(array, repair.Mcid, tag.Reference);
                changes[reference.Number] = expected;
                expectations[reference.Number + ":owners"] = copy =>
                {
                    if (copy.Raw(copy.Resolve(reference)) != expected)
                        throw new InvalidDataException("The restored owner array changed during reopening.");
                };
            }
            else RestoreDirectOwnerSlot(location, repair.Mcid, tag.Reference);
            expectations["form-owner:" + repair.Form.Number + ":" + repair.Mcid] = copy =>
            {
                copy.CheckFormRepairAssociation(repair.Page, repair.Form, repair.Mcid, tag.Reference, "matched");
                MarkedContentAudit.RequireUniqueFormSequence(copy, repair.Page, repair.Form, repair.Mcid);
                copy.RequireNoAnnotationAppearanceInvocation(repair.Form);
            };
        }

        internal void RepairAnnotationOwner(PdfTag tag, PdfValue target)
        {
            var draft = Preview();
            var current = Flatten(draft.Tags).SingleOrDefault(item => ClassicPdf.Same(item.Reference, tag.Reference));
            if (current == null) throw new InvalidDataException("The structure tag no longer exists in the draft.");
            ApplyAnnotationOwner(draft, draft.FindMissingAnnotationOwner(current, target), current.Reference);
        }

        internal void RepairWidgetAssociation(PdfTag tag, PdfValue target)
        {
            var draft = Preview();
            var current = Flatten(draft.Tags).SingleOrDefault(item => ClassicPdf.Same(item.Reference, tag.Reference));
            if (current == null || current.Role != "Form" || !ClassicPdf.Named(current.Dictionary.Get("S"), "Form") ||
                !draft.CanUseStandardRole(current, "Form"))
                throw new InvalidDataException("Select a standard Form structure tag.");
            var inventory = draft.InspectFormAccessibility();
            var widget = inventory.Fields.Where(field => field.Role != "unknown").SelectMany(field => field.Widgets)
                .SingleOrDefault(row => row.Object == DocumentAnalysis.ObjectLabel(target));
            if (!inventory.Complete || widget == null || widget.Membership != "on-page")
                throw new InvalidDataException("Choose a widget with verified membership in a standard AcroForm and on one page.");
            if (widget.StructureStatus == "no-claim")
            {
                var binding = draft.InspectLinkBinding(target, false, "Widget");
                var kids = draft.ReadTabEntry(current.Dictionary, "K");
                var children = TagChildValues(kids).ToArray();
                if ((current.Page >= 0 && current.Page != binding.Page) ||
                    children.Any(item => ClassicPdf.Named(draft.Dereference(item).Get("Type"), "OBJR")))
                    throw new InvalidDataException("Choose a Form tag on the widget's page without an existing object claim.");
                var root = draft.StructureRootReference;
                if (draft.ReadTabEntry(draft.Resolve(root), "ParentTree") == null)
                {
                    if (!draft.CanInitializeLinkParentTree())
                        throw new InvalidDataException("The document has existing ownership claims without a usable ParentTree.");
                    Patch(root, draft.Resolve(root), "ParentTree", "<< /Nums [] >>");
                    AllowWidgetKeys(root, "ParentTree");
                }
                string claim = "<< /Type /OBJR /Pg " + DocumentAnalysis.ObjectLabel(draft.Pages[binding.Page]) +
                    " /Obj " + DocumentAnalysis.ObjectLabel(target) + " >>";
                string updated = children.Length == 0 ? claim : "[" + string.Join(" ", children.Select(draft.Raw)) + " " + claim + "]";
                Patch(current.Reference, current.Dictionary, "K", updated);
                AllowWidgetKeys(current.Reference, "K");
                draft = Preview();
                current = Flatten(draft.Tags).Single(item => ClassicPdf.Same(item.Reference, tag.Reference));
            }
            else if (widget.FormTag != DocumentAnalysis.ObjectLabel(current.Reference))
                throw new InvalidDataException("The widget has an existing or ambiguous claim outside the selected tag.");

            ApplyAnnotationOwner(draft, draft.FindMissingAnnotationOwner(current, target, true), current.Reference, true);
            expectations["widget-field:" + target.Number] = copy =>
            {
                var verified = copy.InspectFormAccessibility();
                if (!verified.Complete || !verified.Fields.SelectMany(field => field.Widgets).Any(row => row.Object == widget.Object &&
                    row.Page == widget.Page && row.FormTag == DocumentAnalysis.ObjectLabel(tag.Reference) && row.StructureStatus == "matched"))
                    throw new InvalidDataException("The repaired widget association did not survive reopening.");
            };
        }

        private void AllowWidgetKeys(PdfValue reference, params string[] keys)
        {
            HashSet<string> allowed;
            if (!widgetScope.TryGetValue(reference.Number, out allowed)) widgetScope.Add(reference.Number, allowed = new HashSet<string>(StringComparer.Ordinal));
            allowed.UnionWith(keys);
        }

        internal void EditLinkDescription(PdfValue tag, PdfValue target, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("Enter a description that identifies the link.");
            var draft = Preview();
            var current = Flatten(draft.Tags).SingleOrDefault(item => ClassicPdf.Same(item.Reference, tag));
            if (!IsStandardLink(draft, current)) throw new InvalidDataException("Select a standard Link structure tag.");
            var dictionary = target == null ? current.Dictionary : draft.ResolveOwnedLinkAnnotation(tag, target);
            string key = target == null ? "Alt" : "Contents";
            var existing = dictionary.Get(key);
            if (existing != null && draft.ReadLinkDescription(existing) == null)
                throw new InvalidDataException("The existing /" + key + " description must resolve to a PDF string.");
            Set(target ?? tag, dictionary, key, value);
            if (target != null && !expectations.ContainsKey("link-annotation-content:" + target.Number))
                VerifyLinkAnnotationProperties(draft, target, dictionary, false);
        }

        internal void BindLinkAnnotation(PdfValue tag, PdfValue target, bool move)
        {
            var draft = Preview();
            var link = draft.InspectLinkBinding(target, move);
            var annotation = draft.Resolve(target);
            var tags = Flatten(draft.Tags).ToArray();
            var destination = tags.SingleOrDefault(item => ClassicPdf.Same(item.Reference, tag));
            if (!IsStandardLink(draft, destination) || !HasEditableLinkKids(draft, destination) || ClassicPdf.Same(link.PriorOwner, tag) ||
                (destination.Page >= 0 && destination.Page != link.Page) ||
                TagChildValues(destination.Dictionary.Get("K")).Any(item => ClassicPdf.Named(draft.Dereference(item).Get("Type"), "OBJR")))
                throw new InvalidDataException("Choose a standard Link tag on the annotation's page with no existing object claim.");
            string objectReference = "<< /Type /OBJR /Pg " + DocumentAnalysis.ObjectLabel(draft.Pages[link.Page]) +
                " /Obj " + DocumentAnalysis.ObjectLabel(target) + " >>";
            if (move)
            {
                var prior = tags.SingleOrDefault(item => ClassicPdf.Same(item.Reference, link.PriorOwner));
                if (!IsStandardLink(draft, prior) || !HasEditableLinkKids(draft, prior))
                    throw new InvalidDataException("The existing owner must be a standard Link tag with supported children.");
                var origin = prior.Dictionary.Get("K");
                var claim = TagChildValues(origin).Single(item =>
                {
                    var node = draft.Dereference(item);
                    return ClassicPdf.Named(node.Get("Type"), "OBJR") && ClassicPdf.Same(node.Get("Obj"), target);
                });
                var claimDictionary = draft.Dereference(claim);
                objectReference = claimDictionary.Get("Pg") == null && destination.Page != link.Page ?
                    draft.Replace(claimDictionary, "Pg", DocumentAnalysis.ObjectLabel(draft.Pages[link.Page])) : draft.Raw(claim);
                SetLinkKids(prior, origin.Items == null ? "[]" : ReplaceRange(origin, claim, " "));
            }
            else if (draft.Resolve(draft.StructureRootReference).Get("ParentTree") == null)
            {
                if (!draft.CanInitializeLinkParentTree())
                    throw new InvalidDataException("A new ParentTree can be initialized only when the document has no existing content ownership claims.");
                var tree = ClassicPdf.Reference(NextNewObjectNumber(), 0);
                changes.Add(tree.Number, "<< /Nums [] >>");
                Patch(draft.StructureRootReference, draft.Resolve(draft.StructureRootReference), "ParentTree", DocumentAnalysis.ObjectLabel(tree));
            }

            var children = destination.Dictionary.Get("K");
            string updated = children == null || children.Kind == "null" ? objectReference : children.Items == null ?
                "[" + draft.Raw(children) + " " + objectReference + "]" :
                PdfSyntax.Bytes.GetString(children.Buffer, children.Start, children.End - children.Start - 1) + " " + objectReference + "]";
            SetLinkKids(destination, updated);
            if (move) ApplyAnnotationOwner(draft, link.Transfer, tag);
            else RepairAnnotationOwner(destination, target);
            VerifyLinkAnnotationProperties(draft, target, annotation, !move);
        }

        private void VerifyLinkAnnotationProperties(ClassicPdf draft, PdfValue target, PdfValue annotation, bool addedOwnerKey)
        {
            string contentsEdit = target.Number + ":Contents";
            expectations["link-annotation-content:" + target.Number] = copy =>
            {
                var saved = copy.Resolve(target);
                bool changedContents = expectations.ContainsKey(contentsEdit);
                int additions = (addedOwnerKey ? 1 : 0) + (changedContents && annotation.Get("Contents") == null ? 1 : 0);
                if (saved.Entries.Count != annotation.Entries.Count + additions || annotation.Entries.Any(pair =>
                    !(changedContents && pair.Key == "Contents") && RawValue(copy, saved, pair.Key) != draft.Raw(pair.Value)))
                    throw new InvalidDataException("The link annotation's original properties changed during reopening.");
            };
        }

        private static bool IsStandardLink(ClassicPdf document, PdfTag tag)
        {
            return tag != null && tag.Role == "Link" && ClassicPdf.Named(tag.Dictionary.Get("S"), "Link") &&
                document.CanUseStandardRole(tag, "Link");
        }

        private static bool HasEditableLinkKids(ClassicPdf document, PdfTag tag)
        {
            var kids = tag.Dictionary.Get("K");
            return kids == null || kids.Items != null || document.Dereference(kids).Items == null;
        }

        private static IEnumerable<PdfValue> TagChildValues(PdfValue value)
        {
            return value == null ? Enumerable.Empty<PdfValue>() : value.Items ?? (IEnumerable<PdfValue>)new[] { value };
        }

        private void SetLinkKids(PdfTag tag, string children)
        {
            Patch(tag.Reference, tag.Dictionary, "K", children);
            expectations[tag.Reference.Number + ":K"] = copy =>
            {
                if (RawValue(copy, copy.Resolve(tag.Reference), "K") != children)
                    throw new InvalidDataException("The Link structure content changed during reopening.");
            };
        }

        private void ApplyAnnotationOwner(ClassicPdf draft, AnnotationOwnerRepair repair, PdfValue tag, bool widget = false)
        {
            var nodeDictionary = draft.Resolve(repair.Leaf);
            var leaf = repair.DirectRoot ? nodeDictionary.Get("ParentTree") : nodeDictionary;
            var nums = leaf.Get("Nums");
            string owner = DocumentAnalysis.ObjectLabel(tag);
            string expected;
            if (repair.ExistingSlot.HasValue)
                expected = ReplaceRange(nums, nums.Items[repair.ExistingSlot.Value], owner);
            else
            {
                int insertion = nums.End - 1;
                for (int index = 0; index < nums.Items.Count; index += 2)
                {
                    if (nums.Items[index].Integer() <= repair.Key) continue;
                    insertion = nums.Items[index].Start;
                    break;
                }
                string pair = " " + repair.Key.ToString(CultureInfo.InvariantCulture) + " " + owner + " ";
                expected = PdfSyntax.Bytes.GetString(nums.Buffer, nums.Start, insertion - nums.Start) + pair +
                    PdfSyntax.Bytes.GetString(nums.Buffer, insertion, nums.End - insertion);
            }
            string revised = ReplaceRange(leaf, nums, expected);
            changes[repair.Leaf.Number] = repair.DirectRoot ? ReplaceRange(nodeDictionary, leaf, revised) : revised;
            if (widget) AllowWidgetKeys(repair.Leaf, repair.DirectRoot ? "ParentTree" : "Nums");
            foreach (var change in repair.Limits)
            {
                var node = PendingDictionary(change.Node, draft.Resolve(change.Node));
                var limits = node.Get("Limits");
                string range = "[" + change.Minimum.ToString(CultureInfo.InvariantCulture) + " " +
                    change.Maximum.ToString(CultureInfo.InvariantCulture) + "]";
                changes[change.Node.Number] = ReplaceRange(node, limits, range);
                if (widget) AllowWidgetKeys(change.Node, "Limits");
                expectations[change.Node.Number + ":Limits"] = copy =>
                {
                    if (RawValue(copy, copy.Resolve(change.Node), "Limits") != range)
                        throw new InvalidDataException("ParentTree limits changed during reopening.");
                };
            }
            if (repair.SetAnnotationKey)
            {
                Patch(repair.Annotation, draft.Resolve(repair.Annotation), "StructParent", repair.Key.ToString(CultureInfo.InvariantCulture));
                if (widget) AllowWidgetKeys(repair.Annotation, "StructParent");
            }
            if (repair.NextKey.HasValue)
            {
                var root = draft.StructureRootReference;
                string nextKey = repair.NextKey.Value.ToString(CultureInfo.InvariantCulture);
                Patch(root, draft.Resolve(root), "ParentTreeNextKey", nextKey);
                if (widget) AllowWidgetKeys(root, "ParentTreeNextKey");
                expectations[root.Number + ":ParentTreeNextKey"] = copy =>
                {
                    if (RawValue(copy, copy.Resolve(root), "ParentTreeNextKey") != nextKey)
                        throw new InvalidDataException("The next ParentTree key changed during reopening.");
                };
            }
            expectations[repair.Leaf.Number + ":Nums"] = copy =>
            {
                var saved = copy.Resolve(repair.Leaf);
                if (RawValue(copy, repair.DirectRoot ? saved.Get("ParentTree") : saved, "Nums") != expected)
                    throw new InvalidDataException("The new annotation owner or an unrelated ParentTree entry changed during reopening.");
            };
            expectations["annotation-owner:" + repair.Annotation.Number] = copy =>
            {
                var saved = copy.CheckAnnotationRepair(repair.Page, repair.Annotation, tag);
                if (saved.ParentKey != repair.Key || saved.ObjectOwner.OwnerStatus != "matched" || saved.ObjectOwner.MappedOwner != owner)
                    throw new InvalidDataException("The restored annotation owner could not be verified after reopening.");
            };
        }

        private void RestoreDirectOwnerSlot(ClassicPdf.ParentTreeEntry location, int mcid, PdfValue owner, bool directRoot = false)
        {
            var reference = directRoot ? source.StructureRootReference : location.Leaf;
            var container = PendingDictionary(reference, source.Resolve(reference));
            var dictionary = directRoot ? container.Get("ParentTree") : container;
            var nums = dictionary == null ? null : dictionary.Get("Nums");
            if (nums == null || nums.Items == null)
                throw new InvalidDataException("The expected ParentTree leaf could not be found in the draft.");
            PdfValue owners = null;
            for (int index = 0; index < nums.Items.Count; index += 2)
                if (nums.Items[index].Integer() == location.Key) { owners = nums.Items[index + 1]; break; }
            if (owners == null || owners.Items == null || mcid >= owners.Items.Count)
                throw new InvalidDataException("The expected ParentTree owner slot could not be found in the draft.");
            string expected = ReplaceRange(nums, owners, RestoreNullSlot(owners, mcid, owner));
            string updated = ReplaceRange(dictionary, nums, expected);
            changes[reference.Number] = directRoot ? ReplaceRange(container, dictionary, updated) : updated;
            expectations[reference.Number + ":Nums"] = copy =>
            {
                var reopened = copy.Resolve(reference);
                if (directRoot) reopened = reopened.Get("ParentTree");
                if (reopened == null || RawValue(copy, reopened, "Nums") != expected)
                    throw new InvalidDataException("The restored owner or an unrelated ParentTree entry changed during reopening.");
            };
        }

        private static string RestoreNullSlot(PdfValue array, int mcid, PdfValue owner)
        {
            var slot = array.Items[mcid];
            if (slot.Kind != "null") throw new InvalidDataException("The draft already restores this ParentTree owner.");
            return ReplaceRange(array, slot, DocumentAnalysis.ObjectLabel(owner));
        }

        private static string ReplaceRange(PdfValue container, PdfValue value, string replacement)
        {
            return PdfSyntax.Bytes.GetString(container.Buffer, container.Start, value.Start - container.Start) + replacement +
                PdfSyntax.Bytes.GetString(container.Buffer, value.End, container.End - value.End);
        }

        private PdfValue FindTable(PdfTag tag, bool allowRowGroup)
        {
            if (!TableGrid.IsStandardCell(source, tag))
                throw new InvalidDataException("Select a standard TH or TD cell.");
            var rowReference = tag.Dictionary.Get("P");
            var row = source.Resolve(rowReference);
            var parentReference = row.Get("P");
            var parent = source.Dereference(parentReference);
            var role = parent == null ? null : parent.Get("S");
            if (allowRowGroup && (ClassicPdf.Named(role, "THead") || ClassicPdf.Named(role, "TBody") || ClassicPdf.Named(role, "TFoot")))
            {
                parentReference = parent.Get("P");
                parent = source.Dereference(parentReference);
            }
            if (!ClassicPdf.Named(row.Get("S"), "TR") || parent == null || !ClassicPdf.Named(parent.Get("S"), "Table"))
                throw new InvalidDataException("Select a cell in a supported table row.");
            return parentReference;
        }

        private void SetTableAttribute(PdfTag tag, string key, string value)
        {
            var dictionary = PendingDictionary(tag.Reference, tag.Dictionary);
            var original = TableGrid.DirectAttributes(dictionary);
            string attributes = original == null ? "<< /O /Table /" + key + " " + value + " >>" : source.Replace(original, key, value);
            changes[tag.Reference.Number] = source.Replace(dictionary, "A", attributes);
            var bytes = PdfSyntax.Bytes.GetBytes(attributes);
            var expected = new PdfSyntax(bytes, 0, bytes.Length).Read().Entries;
            expectations[tag.Reference.Number + ":A"] = copy =>
            {
                var saved = copy.Resolve(tag.Reference).Get("A");
                if (saved == null || saved.Entries == null || saved.Entries.Count != expected.Count ||
                    expected.Any(entry => RawValue(copy, saved, entry.Key) != source.Raw(entry.Value)))
                    throw new InvalidDataException("The edited table attributes did not survive reopening.");
            };
        }

        private PdfValue PendingDictionary(PdfValue reference, PdfValue dictionary)
        {
            string previous;
            if (!changes.TryGetValue(reference.Number, out previous)) return dictionary;
            var bytes = PdfSyntax.Bytes.GetBytes(previous);
            return new PdfSyntax(bytes, 0, bytes.Length).Read();
        }

        private void Patch(PdfValue reference, PdfValue dictionary, string key, string value)
        {
            changes[reference.Number] = source.Replace(PendingDictionary(reference, dictionary), key, value);
        }

        internal ClassicPdf Preview()
        {
            if (!HasChanges) return source;
            var preview = new ClassicPdf(Candidate());
            VerifyTableGrids(preview);
            return preview;
        }

        private void VerifyTableGrids(ClassicPdf pdf)
        {
            foreach (var reference in modifiedGrids.Values) TableGrid.Read(pdf, reference);
        }

        internal void SetAnnotationTabOrder(int page, string mode)
        {
            var draft = Preview();
            var report = draft.InspectAnnotationTabOrder(page, mode);
            if (!report.AllowedModes.Contains(mode)) throw new InvalidDataException("Choose a tab order supported by this PDF version.");
            if (!report.OrderKnown) throw new InvalidDataException("The selected tab order could not be established for this page. Inspect its annotation order before editing.");
            var reference = draft.Pages[page];
            Patch(reference, draft.Resolve(reference), "Tabs", "/" + mode);
            tabOrderPages.Add(reference.Number);
            expectations[reference.Number + ":Tabs"] = copy =>
            {
                var saved = copy.InspectAnnotationTabOrder(page);
                if (saved.Mode != mode || !saved.OrderKnown || !ClassicPdf.Same(reference, copy.Pages[page]))
                    throw new InvalidDataException("The page tab order could not be verified after reopening.");
            };
        }

        internal void MoveAnnotationTabOrder(int page, PdfValue annotation, PdfValue sibling, bool after)
        {
            var draft = Preview();
            var report = draft.InspectAnnotationTabOrder(page);
            if (!report.OrderKnown || (report.Mode != "A" && report.Mode != "W"))
                throw new InvalidDataException("Choose a page with a verified annotation-array or widgets-first order.");
            var rows = report.AnnotationArray.ToList();
            var from = rows.SingleOrDefault(row => ClassicPdf.Same(row.Reference, annotation));
            var anchor = rows.SingleOrDefault(row => ClassicPdf.Same(row.Reference, sibling));
            if (from == null || anchor == null || from == anchor || from.SupportingPopup || anchor.SupportingPopup ||
                (report.Mode == "W" && (from.Subtype == "Widget") != (anchor.Subtype == "Widget")))
                throw new InvalidDataException("Choose two different independent annotations in the same tab-order group.");
            rows.Remove(from);
            rows.Insert(rows.IndexOf(anchor) + (after ? 1 : 0), from);
            var reference = draft.Pages[page];
            string sequence = "[" + string.Join(" ", rows.Select(row => row.Object)) + "]";
            Patch(reference, draft.Resolve(reference), "Annots", sequence);
            tabOrderPages.Add(reference.Number);
            expectations[reference.Number + ":Annots"] = copy =>
            {
                var saved = copy.InspectAnnotationTabOrder(page);
                if (!saved.MembershipComplete || !saved.AnnotationArray.Select(row => row.Object).SequenceEqual(rows.Select(row => row.Object)))
                    throw new InvalidDataException("The annotation array order could not be verified after reopening.");
            };
        }

        private void Set(PdfValue reference, PdfValue dictionary, string key, string value)
        {
            if (value.Length > 4096 || value.Contains("\0")) throw new InvalidDataException("Text is invalid or too long.");
            Patch(reference, dictionary, key, PdfString(value));
            expectations[reference.Number + ":" + key] = copy =>
            {
                var saved = copy.Resolve(reference).Get(key);
                if (saved == null || saved.Kind != "string" || saved.Text != value)
                    throw new InvalidDataException("The edited /" + key + " did not survive reopening.");
            };
        }

        private static string PdfString(string value)
        {
            var encoded = new UnicodeEncoding(true, true, true).GetBytes(value);
            return "<FEFF" + BitConverter.ToString(encoded).Replace("-", "") + ">";
        }

        internal void Move(PdfTag tag, int step)
        {
            if (step != 1 && step != -1) throw new InvalidDataException("Choose an earlier or later position.");
            var parent = ReorderParent(tag);
            var items = SiblingOrder(parent);
            int index = items.FindIndex(item => ClassicPdf.Same(item, tag.Reference));
            int other = index + step;
            if (index < 0 || other < 0 || other >= items.Count)
                throw new InvalidDataException("The tag has no adjacent sibling in that direction.");
            var previous = items[other];
            items[other] = items[index];
            items[index] = previous;
            SetSiblingOrder(parent, items);
        }

        internal void MoveRelative(PdfTag tag, PdfValue target, bool after)
        {
            var parent = ReorderParent(tag);
            var items = SiblingOrder(parent);
            int from = items.FindIndex(item => ClassicPdf.Same(item, tag.Reference));
            int anchor = items.FindIndex(item => ClassicPdf.Same(item, target));
            if (from < 0 || anchor < 0 || from == anchor)
                throw new InvalidDataException("Choose a different tag in the same supported parent.");
            int insertion = anchor + (after ? 1 : 0) - (anchor > from ? 1 : 0);
            if (insertion == from) throw new InvalidDataException("The tag is already in the requested position.");
            items.RemoveAt(from);
            items.Insert(insertion, tag.Reference);
            SetSiblingOrder(parent, items);
        }

        internal static bool CanReorderChildren(string role)
        {
            return role == "Document" || role == "Part" || role == "Sect" || role == "Div";
        }

        private PdfTag ReorderParent(PdfTag tag)
        {
            var parent = ResolveTag(PendingDictionary(tag.Reference, tag.Dictionary).Get("P"));
            if (parent == null || !CanReorderChildren(parent.Role))
                throw new InvalidDataException("Select a tag with a supported structure parent.");
            return parent;
        }

        internal void ReparentTag(PdfTag tag, PdfValue target)
        {
            var draft = Preview();
            var tags = Flatten(draft.Tags).ToDictionary(item => item.Reference.Number);
            var branch = FindCurrentTag(tags, tag.Reference);
            if (branch == null) throw new InvalidDataException("Choose an active tag in the current draft.");
            if (branch.Children.Count == 0)
            {
                ReparentLeaf(tag, target);
                return;
            }

            var oldParent = FindCurrentTag(tags, branch.Dictionary.Get("P"));
            var newParent = FindCurrentTag(tags, target);
            if (!IsSectionGroup(draft, branch) || branch.Role == "Document" ||
                !IsSectionGroup(draft, oldParent) || !IsSectionGroup(draft, newParent) || newParent.Role == "Document")
                throw new InvalidDataException("Choose a standard section branch and a destination section container.");
            if (ClassicPdf.Same(oldParent.Reference, target) || ClassicPdf.Same(branch.Reference, target) ||
                Flatten(branch.Children).Any(child => ClassicPdf.Same(child.Reference, target)))
                throw new InvalidDataException("Choose a different container outside the selected branch.");

            var oldLineage = StructureLineage(tags, oldParent).ToArray();
            var newLineage = StructureLineage(tags, newParent).ToArray();
            if (!InheritedAttributes(draft, oldLineage).SequenceEqual(InheritedAttributes(draft, newLineage)) ||
                (branch.Dictionary.Get("Lang") == null && EffectiveLanguage(draft, oldLineage) != EffectiveLanguage(draft, newLineage)))
                throw new InvalidDataException("The proposed parent changes the branch's inherited language or attributes.");

            var previous = StructureChildren(draft, oldParent);
            var next = StructureChildren(draft, newParent);
            if (branch.Dictionary.Get("Pg") == null && branch.Page != newParent.Page)
            {
                if (branch.Page < 0)
                    throw new InvalidDataException("The proposed parent would give the branch a new inherited page.");
                Patch(branch.Reference, branch.Dictionary, "Pg", DocumentAnalysis.ObjectLabel(draft.Pages[branch.Page]));
            }
            MoveToContainer(branch, oldParent, newParent, previous, next);
        }

        private static PdfTag FindCurrentTag(Dictionary<int, PdfTag> tags, PdfValue reference)
        {
            PdfTag tag;
            return reference != null && reference.Kind == "reference" && tags.TryGetValue(reference.Number, out tag) &&
                ClassicPdf.Same(tag.Reference, reference) ? tag : null;
        }

        private static bool IsSectionGroup(ClassicPdf draft, PdfTag tag)
        {
            return tag != null && (CanReorderChildren(tag.Role) || tag.Role == "Art") &&
                ClassicPdf.Named(tag.Dictionary.Get("S"), tag.Role) && draft.CanUseStandardRole(tag, tag.Role);
        }

        private static IEnumerable<PdfTag> StructureLineage(Dictionary<int, PdfTag> tags, PdfTag parent)
        {
            for (var ancestor = parent; ancestor != null; ancestor = FindCurrentTag(tags, ancestor.Dictionary.Get("P")))
                yield return ancestor;
        }

        private static IEnumerable<Tuple<string, string>> InheritedAttributes(ClassicPdf draft, IEnumerable<PdfTag> lineage)
        {
            foreach (var ancestor in lineage)
                foreach (var key in new[] { "A", "C" })
                {
                    var entry = ancestor.Dictionary.Get(key);
                    if (entry != null) yield return Tuple.Create(key, draft.Raw(entry));
                }
        }

        private static string EffectiveLanguage(ClassicPdf draft, IEnumerable<PdfTag> lineage)
        {
            var language = lineage.Select(tag => tag.Dictionary.Get("Lang")).FirstOrDefault(value => value != null);
            var effective = draft.Dereference(language ?? draft.Catalog.Get("Lang"));
            if (effective == null) return null;
            return DocumentAnalysis.Text(effective) ?? draft.Raw(effective);
        }

        private static List<PdfValue> StructureChildren(ClassicPdf draft, PdfTag parent)
        {
            var kids = parent.Dictionary.Get("K");
            var resolved = draft.Dereference(kids);
            var entries = resolved == null ? new PdfValue[0] : resolved.Items != null ? resolved.Items.ToArray() : new[] { kids };
            if (entries.Length != parent.Children.Count ||
                !entries.Zip(parent.Children, (reference, child) => ClassicPdf.Same(reference, child.Reference)).All(matches => matches))
                throw new InvalidDataException("The source and destination must have only indirect structure children.");
            return entries.ToList();
        }

        private void ReparentLeaf(PdfTag tag, PdfValue target)
        {
            var currentDictionary = PendingDictionary(tag.Reference, tag.Dictionary);
            var oldParent = ResolveTag(currentDictionary.Get("P"));
            var newParent = ResolveTag(target);
            if (oldParent == null || newParent == null || ClassicPdf.Same(oldParent.Reference, target) || ClassicPdf.Same(tag.Reference, target) ||
                tag.Children.Count != 0 || tag.Page < 0 || (tag.Mcid < 0 && !repairedMcids.ContainsKey(tag.Reference.Number)) ||
                newParent.Page != tag.Page)
                throw new InvalidDataException("Choose a tagged page leaf and a different container resolving to the same page.");
            if (!new[] { "Document", "Part", "Sect", "Div" }.Contains(oldParent.Role) ||
                (newParent.Role != "Sect" && newParent.Role != "Div") ||
                tag.Dictionary.Get("S").Text != tag.Role || !source.CanUseStandardRole(tag, tag.Role) ||
                oldParent.Dictionary.Get("S").Text != oldParent.Role || newParent.Dictionary.Get("S").Text != newParent.Role ||
                !source.CanUseStandardRole(oldParent, oldParent.Role) || !source.CanUseStandardRole(newParent, newParent.Role))
                throw new InvalidDataException("The destination must be a standard Sect or Div with an explicit sibling array.");
            MoveToContainer(tag, oldParent, newParent, SiblingOrder(oldParent), SiblingOrder(newParent));
        }

        private void MoveToContainer(PdfTag tag, PdfTag oldParent, PdfTag newParent, List<PdfValue> previous, List<PdfValue> next)
        {
            int index = previous.FindIndex(item => ClassicPdf.Same(item, tag.Reference));
            if (index < 0 || next.Any(item => ClassicPdf.Same(item, tag.Reference)))
                throw new InvalidDataException("The structure tag does not have a unique source membership.");
            previous.RemoveAt(index);
            next.Add(tag.Reference);
            SetSiblingOrder(oldParent, previous);
            SetSiblingOrder(newParent, next);
            SetStructureParent(tag.Reference, tag.Dictionary, newParent.Reference);
        }

        private void SetStructureParent(PdfValue child, PdfValue dictionary, PdfValue parent)
        {
            Patch(child, dictionary, "P", DocumentAnalysis.ObjectLabel(parent));
            expectations[child.Number + ":P"] = copy =>
            {
                if (!ClassicPdf.Same(copy.Resolve(child).Get("P"), parent))
                    throw new InvalidDataException("The edited structure parent did not survive reopening.");
            };
        }

        internal void SplitSection(PdfValue sectionReference, PdfValue anchor)
        {
            var draft = Preview();
            var tags = Flatten(draft.Tags).ToDictionary(tag => tag.Reference.Number);
            var section = FindCurrentTag(tags, sectionReference);
            var parent = section == null ? null : FindCurrentTag(tags, section.Dictionary.Get("P"));
            if (!CanDivideSection(draft, section) || !IsSectionGroup(draft, parent))
                throw new InvalidDataException("Choose a standard section without section-specific metadata.");
            var children = StructureChildren(draft, section);
            int boundary = children.FindIndex(item => ClassicPdf.Same(item, anchor));
            if (boundary < 1) throw new InvalidDataException("Choose a child after the first child of the section.");

            var siblings = StructureChildren(draft, parent);
            int position = siblings.FindIndex(item => ClassicPdf.Same(item, sectionReference));
            if (position < 0) throw new InvalidDataException("The section has no verified sibling position.");
            draft.RequireOnlyContainerLinks(sectionReference, parent.Reference, children);
            var following = children.Skip(boundary).ToList();
            var created = ClassicPdf.Reference(NextNewObjectNumber(), 0);
            siblings.Insert(position + 1, created);
            SetSiblingOrder(parent, siblings);
            SetSiblingOrder(section, children.Take(boundary).ToList());
            SetSiblingOrder(new PdfTag { Reference = created, Dictionary = section.Dictionary }, following);
            foreach (var child in following) SetStructureParent(child, draft.Resolve(child), created);
        }

        internal void MergeSections(PdfValue firstReference, PdfValue secondReference)
        {
            var draft = Preview();
            var tags = Flatten(draft.Tags).ToDictionary(tag => tag.Reference.Number);
            var first = FindCurrentTag(tags, firstReference);
            var second = FindCurrentTag(tags, secondReference);
            var parent = first == null ? null : FindCurrentTag(tags, first.Dictionary.Get("P"));
            if (!CanDivideSection(draft, first) || !CanDivideSection(draft, second) || !IsSectionGroup(draft, parent) ||
                first.Role != second.Role || !ClassicPdf.Same(second.Dictionary.Get("P"), parent.Reference))
                throw new InvalidDataException("Choose two sibling sections with the same standard role and compatible metadata.");
            if (first.Page != second.Page ||
                (first.Page < 0 && RawValue(draft, first.Dictionary, "Pg") != RawValue(draft, second.Dictionary, "Pg")) ||
                new[] { "A", "C", "Lang", "R" }.Any(key => RawValue(draft, first.Dictionary, key) != RawValue(draft, second.Dictionary, key)))
                throw new InvalidDataException("The sections must share their page association, language and attributes.");

            var siblings = StructureChildren(draft, parent);
            int position = siblings.FindIndex(item => ClassicPdf.Same(item, firstReference));
            if (position < 0 || position + 1 >= siblings.Count || !ClassicPdf.Same(siblings[position + 1], secondReference))
                throw new InvalidDataException("Choose the immediately following section.");
            var children = StructureChildren(draft, first);
            var following = StructureChildren(draft, second);
            draft.RequireOnlyContainerLinks(secondReference, parent.Reference, following);
            siblings.RemoveAt(position + 1);
            children.AddRange(following);
            SetSiblingOrder(parent, siblings);
            SetSiblingOrder(first, children);
            foreach (var child in following) SetStructureParent(child, draft.Resolve(child), firstReference);
            removedContainers.Add(secondReference.Number);
        }

        private static bool CanDivideSection(ClassicPdf draft, PdfTag tag)
        {
            return IsSectionGroup(draft, tag) && tag.Role != "Document" &&
                !tag.Dictionary.Entries.Keys.Except(new[] { "Type", "S", "P", "Pg", "K", "Lang", "A", "C", "R" }).Any();
        }

        private PdfTag ResolveTag(PdfValue reference)
        {
            return Flatten(source.Tags).FirstOrDefault(item => ClassicPdf.Same(item.Reference, reference));
        }

        internal void WrapLeaf(PdfTag tag, string containerRole)
        {
            if (containerRole != "Sect" && containerRole != "Div")
                throw new InvalidDataException("Choose Sect or Div as the new container type.");
            var parent = ResolveTag(PendingDictionary(tag.Reference, tag.Dictionary).Get("P"));
            if (parent == null || tag.Children.Count != 0 || tag.Page < 0 ||
                (tag.Mcid < 0 && !repairedMcids.ContainsKey(tag.Reference.Number)) ||
                !new[] { "Document", "Part", "Sect", "Div" }.Contains(parent.Role) ||
                parent.Dictionary.Get("S").Text != parent.Role || tag.Dictionary.Get("S").Text != tag.Role ||
                !source.CanUseStandardRole(parent, containerRole) || !source.CanUseStandardRole(tag, tag.Role))
                throw new InvalidDataException("Choose a standard marked-content leaf under an existing structure container.");
            var siblings = SiblingOrder(parent);
            int index = siblings.FindIndex(item => ClassicPdf.Same(item, tag.Reference));
            if (index < 0) throw new InvalidDataException("The selected tag has no supported sibling position.");
            var wrapper = ClassicPdf.Reference(NextNewObjectNumber(), 0);
            string page = DocumentAnalysis.ObjectLabel(source.Pages[tag.Page]);
            changes.Add(wrapper.Number, "<< /Type /StructElem /S /" + containerRole + " /P " +
                DocumentAnalysis.ObjectLabel(parent.Reference) + " /Pg " + page + " /K [" + DocumentAnalysis.ObjectLabel(tag.Reference) + "] >>");
            siblings[index] = wrapper;
            SetSiblingOrder(parent, siblings);
            Patch(tag.Reference, tag.Dictionary, "P", DocumentAnalysis.ObjectLabel(wrapper));
            expectations[tag.Reference.Number + ":P"] = copy =>
            {
                var saved = copy.Resolve(wrapper);
                var children = saved.Get("K");
                if (!ClassicPdf.Named(saved.Get("S"), containerRole) || !ClassicPdf.Same(saved.Get("P"), parent.Reference) ||
                    !ClassicPdf.Same(saved.Get("Pg"), source.Pages[tag.Page]) || children == null || children.Items == null ||
                    children.Items.Count != 1 || !ClassicPdf.Same(children.Items[0], tag.Reference) ||
                    !ClassicPdf.Same(copy.Resolve(tag.Reference).Get("P"), wrapper))
                    throw new InvalidDataException("The new structure container did not survive reopening.");
            };
        }

        internal void RemoveEmptyContainer(PdfTag tag)
        {
            var preview = Preview();
            var tags = Flatten(preview.Tags).ToArray();
            var container = tags.FirstOrDefault(item => ClassicPdf.Same(item.Reference, tag.Reference));
            var children = container == null ? null : container.Dictionary.Get("K");
            if (container == null || !new[] { "Part", "Art", "Sect", "Div" }.Contains(container.Role) ||
                !ClassicPdf.Named(container.Dictionary.Get("S"), container.Role) ||
                !preview.CanUseStandardRole(container, container.Role) || container.Children.Count != 0 ||
                (children != null && (children.Items == null || children.Items.Count != 0)) ||
                container.Dictionary.Entries.Keys.Except(new[] { "Type", "S", "P", "Pg", "K" }).Any())
                throw new InvalidDataException("Choose an empty standard section container with no extra attributes.");

            var parent = tags.FirstOrDefault(item => ClassicPdf.Same(item.Reference, container.Dictionary.Get("P")));
            if (parent == null || !new[] { "Document", "Part", "Art", "Sect", "Div" }.Contains(parent.Role) ||
                !ClassicPdf.Named(parent.Dictionary.Get("S"), parent.Role) || !preview.CanUseStandardRole(parent, parent.Role))
                throw new InvalidDataException("Empty containers must be under a supported structure parent.");

            var siblings = SiblingOrder(parent);
            int index = siblings.FindIndex(item => ClassicPdf.Same(item, container.Reference));
            if (index < 0 || siblings.Count(item => ClassicPdf.Same(item, container.Reference)) != 1)
                throw new InvalidDataException("The selected container must have a unique sibling position.");
            preview.RequireOnlyContainerLinks(container.Reference, parent.Reference, new PdfValue[0]);
            siblings.RemoveAt(index);
            SetSiblingOrder(parent, siblings);
            removedContainers.Add(container.Reference.Number);
        }

        internal void UnwrapContainer(PdfTag tag)
        {
            var preview = Preview();
            var wrapper = Flatten(preview.Tags).FirstOrDefault(item => ClassicPdf.Same(item.Reference, tag.Reference));
            if (wrapper == null || (wrapper.Role != "Sect" && wrapper.Role != "Div") ||
                wrapper.Dictionary.Get("S").Text != wrapper.Role || !preview.CanUseStandardRole(wrapper, wrapper.Role) ||
                wrapper.Children.Count != 1 || wrapper.ClaimedMcid.HasValue ||
                wrapper.Dictionary.Entries.Keys.Except(new[] { "Type", "S", "P", "Pg", "K" }).Any())
                throw new InvalidDataException("Select a standard Sect or Div with one child and no content or extra attributes.");
            var child = wrapper.Children[0];
            var parent = ResolveTag(wrapper.Dictionary.Get("P"));
            if (parent == null || child.Children.Count != 0 || child.Mcid < 0 ||
                (child.Dictionary.Get("Pg") == null && parent.Page != child.Page) ||
                !new[] { "Document", "Part", "Sect", "Div" }.Contains(parent.Role) ||
                parent.Dictionary.Get("S").Text != parent.Role || !preview.CanUseStandardRole(parent, parent.Role))
                throw new InvalidDataException("Unwrapping must preserve the child tag's original page and marked-content association.");
            var children = wrapper.Dictionary.Get("K");
            if (children == null || children.Items == null || children.Items.Count != 1 ||
                !ClassicPdf.Same(children.Items[0], child.Reference))
                throw new InvalidDataException("The container must have a direct array with one indirect child reference.");
            preview.RequireOnlyContainerLinks(wrapper.Reference, parent.Reference, new[] { child.Reference });
            var siblings = SiblingOrder(parent);
            int index = siblings.FindIndex(item => ClassicPdf.Same(item, wrapper.Reference));
            if (index < 0) throw new InvalidDataException("The selected container has no supported sibling position.");
            siblings[index] = child.Reference;
            SetSiblingOrder(parent, siblings);
            Patch(child.Reference, source.Resolve(child.Reference), "P", DocumentAnalysis.ObjectLabel(parent.Reference));
            removedContainers.Add(wrapper.Reference.Number);
            expectations[child.Reference.Number + ":P"] = copy =>
            {
                if (!ClassicPdf.Same(copy.Resolve(child.Reference).Get("P"), parent.Reference))
                    throw new InvalidDataException("The unwrapped child did not keep its expected parent.");
            };
        }

        private int NextNewObjectNumber()
        {
            return Math.Max(source.NextObjectNumber(), checked(changes.Keys.DefaultIfEmpty(0).Max() + 1));
        }

        private List<PdfValue> SiblingOrder(PdfTag parent)
        {
            List<PdfValue> pending;
            if (orders.TryGetValue(parent.Reference.Number, out pending)) return pending.ToList();
            var order = parent.Dictionary.Get("K");
            if (order == null || order.Items == null || order.Items.Count != parent.Children.Count ||
                !order.Items.Zip(parent.Children, (reference, child) => ClassicPdf.Same(reference, child.Reference)).All(matches => matches))
                throw new InvalidDataException("This edit requires an array of indirect structure siblings.");
            return order.Items.ToList();
        }

        private void SetSiblingOrder(PdfTag parent, List<PdfValue> items)
        {
            Patch(parent.Reference, parent.Dictionary, "K", "[" + string.Join(" ", items.Select(DocumentAnalysis.ObjectLabel)) + "]");
            orders[parent.Reference.Number] = items;
            expectations[parent.Reference.Number + ":K"] = copy =>
            {
                var saved = copy.Resolve(parent.Reference).Get("K");
                if (saved == null || saved.Items == null || saved.Items.Count != items.Count ||
                    !saved.Items.Zip(items, ClassicPdf.Same).All(matches => matches))
                    throw new InvalidDataException("The edited sibling order did not survive reopening.");
            };
        }

        internal async Task Save(string destination, WindowsRenderer current)
        {
            if (!HasChanges) throw new InvalidDataException("There are no pending PDF edits.");
            if (File.Exists(destination)) throw new IOException("Choose a new destination filename.");
            byte[] candidate = Candidate();
            await VerifiedOutput.Publish(destination, candidate, staged => Verify(staged, current));
        }

        internal async Task<byte[]> VerifiedBytes(WindowsRenderer current)
        {
            if (!HasChanges) throw new InvalidDataException("There are no pending PDF edits.");
            var candidate = Candidate();
            await Verify(candidate, current);
            return candidate;
        }

        private async Task Verify(byte[] candidate, WindowsRenderer current)
        {
            var reopened = new ClassicPdf(candidate);
            if (reopened.Pages.Count != source.Pages.Count ||
                !reopened.Pages.Zip(source.Pages, ClassicPdf.Same).All(matches => matches))
                throw new InvalidDataException("Page references changed during export.");
            foreach (var check in expectations.Values) check(reopened);
            VerifyTableGrids(reopened);
            var tags = Flatten(reopened.Tags).ToDictionary(tag => tag.Reference.Number);
            if (removedContainers.Any(tags.ContainsKey))
                throw new InvalidDataException("A removed structure container survived reopening.");
            foreach (var tag in Flatten(source.Tags))
            {
                PdfTag saved;
                if (removedContainers.Contains(tag.Reference.Number)) continue;
                string role;
                if (!changedRoles.TryGetValue(tag.Reference.Number, out role)) role = tag.Role;
                int mcid;
                if (!repairedMcids.TryGetValue(tag.Reference.Number, out mcid)) mcid = tag.Mcid;
                if (!tags.TryGetValue(tag.Reference.Number, out saved) ||
                    !ClassicPdf.Same(tag.Reference, saved.Reference) || role != saved.Role || tag.Page != saved.Page || mcid != saved.Mcid ||
                    tag.FormMcid != saved.FormMcid || ((tag.FormStream != null || saved.FormStream != null) &&
                        !ClassicPdf.Same(tag.FormStream, saved.FormStream)))
                    throw new InvalidDataException("Tag identity or content association changed during export.");
            }
            using (var renderer = await WindowsRenderer.Open(candidate))
            {
                if (renderer.PageCount != current.PageCount || renderer.PageCount != source.Pages.Count)
                    throw new InvalidDataException("The PDF engines disagree on the page count.");
                for (int index = 0; index < renderer.PageCount; index++)
                {
                    using (var before = await current.Render(index, 1))
                    using (var after = await renderer.Render(index, 1))
                    {
                        var bounds = VisualBounds(index);
                        if (bounds.Length > 0) PageMarkup.VerifyRaster(before, after, bounds);
                        else if (before.Size != after.Size || !RasterDigest(before).SequenceEqual(RasterDigest(after)))
                            throw new InvalidDataException("Page " + (index + 1) + " changed visually during export.");
                    }
                }
            }
        }

        internal static byte[] RasterDigest(Bitmap pixels)
        {
            using (var raster = pixels.Clone(new Rectangle(Point.Empty, pixels.Size), PixelFormat.Format32bppArgb))
            using (var hash = SHA256.Create())
            {
                var data = raster.LockBits(new Rectangle(Point.Empty, raster.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var row = new byte[raster.Width * 4];
                    for (int y = 0; y < raster.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                        hash.TransformBlock(row, 0, row.Length, row, 0);
                    }
                    hash.TransformFinalBlock(new byte[0], 0, 0);
                    return hash.Hash;
                }
                finally { raster.UnlockBits(data); }
            }
        }
    }
}
