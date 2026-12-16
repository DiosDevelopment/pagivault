using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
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
        private readonly Dictionary<int, string> headingRoles = new Dictionary<int, string>();
        private readonly Dictionary<int, PdfValue> modifiedGrids = new Dictionary<int, PdfValue>();
        private readonly Dictionary<int, int> repairedMcids = new Dictionary<int, int>();
        private readonly HashSet<int> removedContainers = new HashSet<int>();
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
            if (!HasVisualEdits) return source.Incremental(changes);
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
            if (!IsHeading(tag.Dictionary.Get("S").Text) || !source.CanUseStandardRole(tag, proposed))
                throw new InvalidDataException("Select an existing standard H1–H6 tag outside custom role mappings and namespaces.");
            Patch(tag.Reference, tag.Dictionary, "S", "/" + proposed);
            headingRoles[tag.Reference.Number] = proposed;
            expectations[tag.Reference.Number + ":S"] = copy =>
            {
                var saved = copy.Resolve(tag.Reference);
                if (!ClassicPdf.Named(saved.Get("S"), proposed) ||
                    new[] { "K", "Pg" }.Any(key => RawValue(copy, saved, key) != RawValue(source, tag.Dictionary, key)))
                    throw new InvalidDataException("The heading role or its original content association did not survive reopening.");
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
            var leaf = source.Resolve(location.Leaf);
            var dictionary = PendingDictionary(location.Leaf, leaf);
            var entries = dictionary.Get("Nums").Items.Select(source.Raw).ToArray();
            var owners = dictionary.Get("Nums").Items[location.OwnersIndex].Items;
            if (owners[mcid].Kind != "null") throw new InvalidDataException("The draft already restores this ParentTree owner.");
            var references = owners.Select(source.Raw).ToArray();
            references[mcid] = DocumentAnalysis.ObjectLabel(tag.Reference);
            entries[location.OwnersIndex] = "[" + string.Join(" ", references) + "]";
            string expected = "[" + string.Join(" ", entries) + "]";
            Patch(location.Leaf, leaf, "Nums", expected);
            repairedMcids[tag.Reference.Number] = mcid;
            expectations[location.Leaf.Number + ":Nums"] = copy =>
            {
                if (RawValue(copy, copy.Resolve(location.Leaf), "Nums") != expected)
                    throw new InvalidDataException("The restored owner or an unrelated ParentTree entry changed during reopening.");
            };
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

        private void Set(PdfValue reference, PdfValue dictionary, string key, string value)
        {
            if (value.Length > 4096 || value.Contains("\0")) throw new InvalidDataException("Text is invalid or too long.");
            var encoded = new UnicodeEncoding(true, true, true).GetBytes(value);
            var hex = "<FEFF" + BitConverter.ToString(encoded).Replace("-", "") + ">";
            Patch(reference, dictionary, key, hex);
            expectations[reference.Number + ":" + key] = copy =>
            {
                var saved = copy.Resolve(reference).Get(key);
                if (saved == null || saved.Kind != "string" || saved.Text != value)
                    throw new InvalidDataException("The edited /" + key + " did not survive reopening.");
            };
        }

        internal void Move(PdfTag tag, int step)
        {
            var parent = ResolveTag(PendingDictionary(tag.Reference, tag.Dictionary).Get("P"));
            if (parent == null || !new[] { "Document", "Part", "Sect", "Div" }.Contains(parent.Role) || (step != 1 && step != -1))
                throw new InvalidDataException("Select a tag with a supported structure parent.");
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

        internal void ReparentLeaf(PdfTag tag, PdfValue target)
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
            var previous = SiblingOrder(oldParent);
            var next = SiblingOrder(newParent);
            int index = previous.FindIndex(item => ClassicPdf.Same(item, tag.Reference));
            if (index < 0 || next.Any(item => ClassicPdf.Same(item, tag.Reference)))
                throw new InvalidDataException("The structure leaf does not have a unique source membership.");
            previous.RemoveAt(index);
            next.Add(tag.Reference);
            SetSiblingOrder(oldParent, previous);
            SetSiblingOrder(newParent, next);
            Patch(tag.Reference, tag.Dictionary, "P", DocumentAnalysis.ObjectLabel(newParent.Reference));
            expectations[tag.Reference.Number + ":P"] = copy =>
            {
                if (!ClassicPdf.Same(copy.Resolve(tag.Reference).Get("P"), newParent.Reference))
                    throw new InvalidDataException("The edited structure parent did not survive reopening.");
            };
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
            preview.RequireOnlyContainerLinks(wrapper.Reference, parent.Reference, child.Reference);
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
            foreach (var tag in Flatten(source.Tags))
            {
                PdfTag saved;
                if (removedContainers.Contains(tag.Reference.Number))
                {
                    if (tags.ContainsKey(tag.Reference.Number))
                        throw new InvalidDataException("A removed structure container survived reopening.");
                    continue;
                }
                string role;
                if (!headingRoles.TryGetValue(tag.Reference.Number, out role)) role = tag.Role;
                int mcid;
                if (!repairedMcids.TryGetValue(tag.Reference.Number, out mcid)) mcid = tag.Mcid;
                if (!tags.TryGetValue(tag.Reference.Number, out saved) ||
                    !ClassicPdf.Same(tag.Reference, saved.Reference) || role != saved.Role || tag.Page != saved.Page || mcid != saved.Mcid)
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
