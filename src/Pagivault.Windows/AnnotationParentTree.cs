using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class AnnotationAppearanceOwner
    {
        public string Object { get; set; }
        public string[] States { get; set; }
        public bool NormalSelection { get; set; }
        public string Attachment { get; set; }
        public int? ParentKey { get; set; }
        public string KeyStatus { get; set; }
        public FormOwnerAssociation[] Associations { get; set; }
    }

    internal sealed class AnnotationOwnerRecord
    {
        public string Object { get; set; }
        public int Number { get; set; }
        public int Generation { get; set; }
        public string Subtype { get; set; }
        public string Membership { get; set; }
        public string Status { get; set; }
        public string Description { get; set; }
        public int? ParentKey { get; set; }
        public string KeyStatus { get; set; }
        public FormOwnerAssociation ObjectOwner { get; set; }
        public AnnotationAppearanceOwner[] Appearances { get; set; }
    }

    internal sealed class AnnotationOwnerReport
    {
        public int Page { get; set; }
        public bool Complete { get; set; }
        public bool Review { get; set; }
        public string[] Notes { get; set; }
        public AnnotationOwnerRecord[] Annotations { get; set; }
    }

    internal sealed class AnnotationOwnerRepair
    {
        internal PdfValue Annotation, Leaf;
        internal int Page, Key;
        internal int? ExistingSlot, NextKey;
        internal bool SetAnnotationKey, DirectRoot;
        internal readonly List<ParentTreeLimitEdit> Limits = new List<ParentTreeLimitEdit>();
    }

    internal sealed class LinkAnnotationBinding
    {
        internal int Page;
        internal PdfValue PriorOwner;
        internal AnnotationOwnerRepair Transfer;
    }

    internal sealed class ParentTreeLimitEdit
    {
        internal PdfValue Node;
        internal int Minimum, Maximum;
    }

    internal sealed partial class ClassicPdf
    {
        internal string ReadLinkDescription(PdfValue value)
        {
            try { return DocumentAnalysis.Text(Dereference(value)); }
            catch (InvalidDataException) { return null; }
        }

        internal PdfValue ResolveOwnedLinkAnnotation(PdfValue tag, PdfValue target)
        {
            var notes = new HashSet<string>(StringComparer.Ordinal);
            int budget = 16384;
            var annotations = ReadAnnotationLinks(notes, ref budget);
            AnnotationLinks annotation;
            string name = DocumentAnalysis.ObjectLabel(target);
            if (notes.Count != 0 || !annotations.TryGetValue(name, out annotation) || annotation.Pages.Count != 1 ||
                !Named(annotation.Dictionary.Get("Subtype"), "Link"))
                throw new InvalidDataException("Choose a Link annotation verified on one page.");
            int page = annotation.Pages[0];
            var claimNotes = new List<string>();
            var claims = ReadContentClaims(PdfEdits.Flatten(Tags), page, claimNotes)
                .Where(claim => claim.Whole && Same(claim.Target, target)).ToArray();
            var report = InspectAnnotationOwners(page);
            var record = report.Annotations.SingleOrDefault(item => item.Object == name);
            if (claimNotes.Count != 0 || claims.Length != 1 || !claims[0].Supported || claims[0].Page != page + 1 ||
                !Same(claims[0].Owner, tag) || !report.Complete || record == null || record.Status != "tagged" ||
                record.KeyStatus != "object-owner" || record.ObjectOwner.OwnerStatus != "matched")
                throw new InvalidDataException("Choose a Link annotation with one verified ownership claim from the selected tag.");
            return annotation.Dictionary;
        }

        internal LinkAnnotationBinding InspectLinkBinding(PdfValue target, bool move, string subtype = "Link")
        {
            var notes = new HashSet<string>(StringComparer.Ordinal);
            int linkBudget = 16384;
            var annotations = ReadAnnotationLinks(notes, ref linkBudget);
            AnnotationLinks annotation;
            string name = DocumentAnalysis.ObjectLabel(target);
            if (notes.Count != 0 || !annotations.TryGetValue(name, out annotation) || annotation.Pages.Count != 1 ||
                !Named(annotation.Dictionary.Get("Subtype"), subtype) || annotation.Dictionary.Get("StructParents") != null)
                throw new InvalidDataException("Choose a " + subtype + " annotation with verified membership on one page.");
            int page = annotation.Pages[0];
            var claimNotes = new List<string>();
            var claims = ReadContentClaims(PdfEdits.Flatten(Tags), page, claimNotes);
            var whole = claims.Where(claim => claim.Whole && Same(claim.Target, target)).ToArray();
            var report = InspectAnnotationOwners(page);
            var record = report.Annotations.SingleOrDefault(item => item.Object == name);
            if (claimNotes.Count != 0 || !report.Complete || record == null || record.Membership != "on-page" ||
                claims.Any(claim => !claim.Whole && Same(claim.StreamOwner, target)) ||
                record.Appearances.Any(appearance => appearance.Attachment != "attached" || appearance.KeyStatus != "no-structure-claims"))
                throw new InvalidDataException("The annotation's page or appearance ownership could not be established.");
            if (!move)
            {
                if (whole.Length != 0 || record.Status != "untagged" || annotation.Dictionary.Get("StructParent") != null)
                    throw new InvalidDataException("The annotation already has ownership data. Inspect its existing claim.");
                return new LinkAnnotationBinding { Page = page };
            }
            if (whole.Length != 1 || !whole[0].Supported || whole[0].Page != page + 1 || record.Status != "tagged" ||
                record.KeyStatus != "object-owner" || !record.ParentKey.HasValue || record.ObjectOwner.OwnerStatus != "matched")
                throw new InvalidDataException("Moving a link requires one verified OBJR claim and its matching ParentTree owner.");
            var entry = parentEntries[record.ParentKey.Value];
            if (entry.Leaf == null || !Same(entry.Owners, whole[0].Owner))
                throw new InvalidDataException("Moving a link requires an indirect ParentTree leaf with direct Nums.");
            RequireExclusiveAnnotationRepairLeaf(entry.Leaf);
            return new LinkAnnotationBinding { Page = page, PriorOwner = whole[0].Owner,
                Transfer = new AnnotationOwnerRepair { Annotation = target, Leaf = entry.Leaf, Page = page,
                    Key = record.ParentKey.Value, ExistingSlot = entry.OwnersIndex } };
        }

        internal bool CanInitializeLinkParentTree()
        {
            var notes = new List<string>();
            var uses = ReadFormParentKeys(notes);
            return notes.Count == 0 && uses != null && uses.Count == 0 && !PdfEdits.Flatten(Tags)
                .SelectMany(tag => Children(Dereference(tag.Dictionary.Get("K")))).Select(Dereference)
                .Any(kid => kid.Kind == "number" || Named(kid.Get("Type"), "MCR") || Named(kid.Get("Type"), "OBJR"));
        }

        internal AnnotationOwnerRepair FindMissingAnnotationOwner(PdfTag tag, PdfValue target, bool allowDirectRoot = false)
        {
            var notes = new HashSet<string>(StringComparer.Ordinal);
            int linkBudget = 16384;
            var annotations = ReadAnnotationLinks(notes, ref linkBudget);
            var claimNotes = new List<string>();
            var claims = ReadContentClaims(PdfEdits.Flatten(Tags), tag.Page, claimNotes);
            var matches = claims.Where(claim => claim.Whole && Same(claim.Owner, tag.Reference) &&
                (target == null || Same(target, claim.Target)) && annotations.ContainsKey(DocumentAnalysis.ObjectLabel(claim.Target))).ToArray();
            if (notes.Count != 0 || claimNotes.Count != 0 || matches.Length != 1 || !matches[0].Supported)
                throw new InvalidDataException("Choose one supported annotation OBJR claim from the selected tag.");
            var match = matches[0];
            if (claims.Count(claim => claim.Whole && Same(claim.Target, match.Target)) != 1)
                throw new InvalidDataException("The annotation must have exactly one whole-object structure claim.");
            int page = match.Page.Value - 1;
            var record = CheckAnnotationRepair(page, match.Target, tag.Reference);
            var annotation = Resolve(match.Target);
            if (annotation.Get("StructParents") != null || record.Subtype == "Popup" ||
                record.Appearances.Any(appearance => appearance.Attachment != "attached" || appearance.KeyStatus != "no-structure-claims"))
                throw new InvalidDataException("Repair requires a whole annotation with no competing appearance ownership.");

            var root = StructureRootReference;
            var tree = root == null ? null : Resolve(root).Get("ParentTree");
            if (tree == null || parentEntries == null) throw new InvalidDataException("Repair requires an existing ParentTree.");
            bool direct = allowDirectRoot && tree.Kind == "dictionary" && tree.Get("Nums") != null && tree.Get("Nums").Items != null &&
                tree.Get("Kids") == null && tree.Get("Limits") == null;
            if (record.ParentKey.HasValue && record.KeyStatus == "object-owner" && record.ObjectOwner.OwnerStatus == "missing-owner")
            {
                var entry = parentEntries[record.ParentKey.Value];
                if ((!direct && entry.Leaf == null) || entry.Owners.Kind != "null")
                    throw new InvalidDataException("Repair requires an explicit null entry on an indirect ParentTree leaf with direct Nums.");
                if (!direct) RequireExclusiveAnnotationRepairLeaf(entry.Leaf);
                return new AnnotationOwnerRepair { Annotation = match.Target, Leaf = direct ? root : entry.Leaf, Page = page, DirectRoot = direct,
                    Key = record.ParentKey.Value, ExistingSlot = entry.OwnersIndex };
            }
            bool allocate = annotation.Get("StructParent") == null;
            if (!allocate && record.KeyStatus != "missing-number-tree-entry")
                throw new InvalidDataException("The annotation key is shared, invalid or already mapped.");
            var validated = ReadAnnotationRepairTree(tree, new HashSet<int>(), 0, direct ? root : null);
            var keyNotes = new List<string>();
            var used = ReadFormParentKeys(keyNotes);
            if (used == null) throw new InvalidDataException("Could not establish the document's ParentTree key namespace.");
            long nextKey = Math.Max((long)validated.Maximum + 1, used.Keys.Select(key => (long)key + 1).DefaultIfEmpty(0).Max());
            var rawNextKey = Resolve(root).Get("ParentTreeNextKey");
            int? next = ReadFormInteger(rawNextKey);
            if (rawNextKey != null && (!next.HasValue || next.Value < 0)) throw new InvalidDataException("ParentTreeNextKey is invalid.");
            if (next.HasValue) nextKey = Math.Max(nextKey, next.Value);
            if (allocate && nextKey >= int.MaxValue) throw new InvalidDataException("No supported ParentTree key is available.");
            if (allocate) nextKey++;
            if (nextKey > int.MaxValue) throw new InvalidDataException("ParentTreeNextKey would exceed the supported integer range.");
            var repair = new AnnotationOwnerRepair { Annotation = match.Target, Page = page,
                SetAnnotationKey = allocate, Key = allocate ? (int)(nextKey - 1) : record.ParentKey.Value,
                NextKey = next == nextKey ? (int?)null : (int)nextKey, DirectRoot = direct };
            var path = new List<PdfValue>();
            for (var node = validated; ; )
            {
                path.Add(node.Reference);
                if (node != validated && (repair.Key < node.Minimum || repair.Key > node.Maximum))
                    repair.Limits.Add(new ParentTreeLimitEdit { Node = node.Reference,
                        Minimum = Math.Min(node.Minimum, repair.Key), Maximum = Math.Max(node.Maximum, repair.Key) });
                if (node.Children == null) { repair.Leaf = node.Reference; break; }
                node = node.Children.FirstOrDefault(child => child.Maximum >= repair.Key) ?? node.Children.Last();
            }
            if (!direct) RequireExclusiveAnnotationRepairPath(path);
            return repair;
        }

        private sealed class AnnotationRepairTreeNode
        {
            internal PdfValue Reference;
            internal int Minimum, Maximum;
            internal AnnotationRepairTreeNode[] Children;
        }

        private AnnotationRepairTreeNode ReadAnnotationRepairTree(PdfValue reference, HashSet<int> seen, int depth, PdfValue directRoot = null)
        {
            if (directRoot == null && (reference == null || reference.Kind != "reference" || depth > 48 || seen.Count >= 10000 || !seen.Add(reference.Number)))
                throw new InvalidDataException("ParentTree insertion requires a bounded tree of distinct indirect nodes.");
            var dictionary = directRoot == null ? Resolve(reference) : reference;
            var nums = dictionary.Get("Nums");
            var kids = dictionary.Get("Kids");
            var result = new AnnotationRepairTreeNode { Reference = directRoot ?? reference, Minimum = 0, Maximum = -1 };
            if (nums != null && kids == null && nums.Items != null && nums.Items.Count % 2 == 0)
            {
                for (int index = 0; index < nums.Items.Count; index += 2)
                {
                    int key = nums.Items[index].Integer();
                    if (key <= result.Maximum) throw new InvalidDataException("ParentTree keys must be sorted before inserting a mapping.");
                    if (index == 0) result.Minimum = key;
                    result.Maximum = key;
                }
            }
            else if (nums == null && kids != null && kids.Items != null && kids.Items.Count != 0)
            {
                var children = new List<AnnotationRepairTreeNode>();
                foreach (var kid in kids.Items)
                {
                    var child = ReadAnnotationRepairTree(kid, seen, depth + 1);
                    if (child.Minimum <= result.Maximum) throw new InvalidDataException("ParentTree ranges are out of order or overlap.");
                    if (children.Count == 0) result.Minimum = child.Minimum;
                    result.Maximum = child.Maximum;
                    children.Add(child);
                }
                result.Children = children.ToArray();
            }
            else throw new InvalidDataException("ParentTree insertion requires direct Nums and Kids arrays.");
            var limits = dictionary.Get("Limits");
            if (depth == 0 ? limits != null : result.Maximum < 0 || limits == null || limits.Items == null || limits.Items.Count != 2 ||
                limits.Items[0].Integer() != result.Minimum || limits.Items[1].Integer() != result.Maximum)
                throw new InvalidDataException("ParentTree insertion requires exact Limits on every non-root node.");
            return result;
        }

        internal AnnotationOwnerRecord CheckAnnotationRepair(int page, PdfValue target, PdfValue tag)
        {
            var report = InspectAnnotationOwners(page);
            var record = report.Annotations.SingleOrDefault(row => row.Object == DocumentAnalysis.ObjectLabel(target));
            if (!report.Complete || record == null || record.Membership != "on-page" || record.ObjectOwner.Claims.Length != 1 ||
                record.ObjectOwner.Claims[0].Owner != DocumentAnalysis.ObjectLabel(tag) || record.ObjectOwner.Claims[0].Page != page + 1)
                throw new InvalidDataException("Annotation repair requires one exact structure claim and verified membership on one page.");
            return record;
        }

        private void RequireExclusiveAnnotationRepairLeaf(PdfValue leaf)
        {
            RequireExclusiveAnnotationRepairPath(new[] { leaf });
        }

        private void RequireExclusiveAnnotationRepairPath(IEnumerable<PdfValue> path)
        {
            var references = path.ToDictionary(reference => reference.Number);
            var seen = new HashSet<int>();
            foreach (var link in ActiveValues())
            {
                PdfValue reference;
                if (link.Item3.Kind != "reference" || !references.TryGetValue(link.Item3.Number, out reference) || !Same(link.Item3, reference)) continue;
                if (!seen.Add(reference.Number) || (link.Item2 != "ParentTree" && link.Item2 != "Kids"))
                    throw new InvalidDataException("The ParentTree repair path is shared by another reference.");
            }
            if (seen.Count != references.Count) throw new InvalidDataException("The ParentTree repair path could not be verified.");
        }

        private sealed class AppearanceLink
        {
            internal PdfValue Reference;
            internal string State;
            internal bool NormalSelection;
        }

        private sealed class AnnotationLinks
        {
            internal PdfValue Reference;
            internal PdfValue Dictionary;
            internal readonly List<int> Pages = new List<int>();
            internal AppearanceLink[] Appearances;
        }

        internal void RequireNoAnnotationAppearanceInvocation(PdfValue target)
        {
            var notes = new HashSet<string>(StringComparer.Ordinal);
            int linkBudget = 16384;
            var annotations = ReadAnnotationLinks(notes, ref linkBudget);
            if (notes.Count != 0)
                throw new InvalidDataException("Annotation appearances could not be fully inspected for Form reuse.");
            int remaining = 8 * 1024 * 1024, scopeBudget = 128;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var annotation in annotations.Values)
            foreach (int page in annotation.Pages.Distinct())
            foreach (var appearance in annotation.Appearances)
            {
                if (!visited.Add(page + ":" + DocumentAnalysis.ObjectLabel(appearance.Reference))) continue;
                if (Same(appearance.Reference, target))
                    throw new InvalidDataException("The Form is also used as an annotation appearance.");
                var form = Resolve(appearance.Reference);
                if (--scopeBudget < 0 || !Named(form.Get("Subtype"), "Form") || form.Get("Ref") != null)
                    throw new InvalidDataException("Annotation appearances exceeded the inspection scope for Form repair.");
                bool complete;
                var root = MarkedContentAudit.ReadAppearance(this, page, appearance.Reference, ref remaining, out complete);
                if (!complete) throw new InvalidDataException("Annotation appearances could not be fully inspected for Form reuse.");
                var pending = new Stack<MarkedContentAudit.Scope>();
                var seen = new HashSet<MarkedContentAudit.Scope>();
                pending.Push(root);
                while (pending.Count > 0)
                {
                    var scope = pending.Pop();
                    if (!seen.Add(scope)) continue;
                    if (Same(scope.Reference, target))
                        throw new InvalidDataException("The Form is also invoked from an annotation appearance.");
                    foreach (var child in scope.FormCalls.Keys) pending.Push(child);
                }
            }
        }

        internal AnnotationOwnerReport InspectAnnotationOwners(int page)
        {
            if (page < 0 || page >= Pages.Count) throw new InvalidDataException("Choose an existing page.");
            var notes = new HashSet<string>(StringComparer.Ordinal);
            int linkBudget = 16384;
            var annotations = ReadAnnotationLinks(notes, ref linkBudget);
            var tags = PdfEdits.Flatten(Tags).ToArray();
            var owners = new HashSet<string>(tags.Select(tag => DocumentAnalysis.ObjectLabel(tag.Reference)), StringComparer.Ordinal);
            var claimNotes = new List<string>();
            var claims = ReadContentClaims(tags, page, claimNotes);
            foreach (var note in claimNotes) notes.Add(note);
            foreach (var target in claims.Where(claim => claim.Page == page + 1)
                .Select(claim => claim.Whole ? claim.Target : claim.StreamOwner).Where(target => target != null && target.Kind == "reference"))
            {
                string id = DocumentAnalysis.ObjectLabel(target);
                if (annotations.ContainsKey(id)) continue;
                var value = ResolveAnnotationTarget(target, notes);
                if (value != null && (Named(value.Get("Type"), "Annot") || (value.Get("Subtype") != null && value.Get("Rect") != null)))
                    annotations.Add(id, CreateAnnotationLinks(target, value, notes, ref linkBudget));
            }
            var attached = annotations.Values.SelectMany(row => row.Appearances.Select(link => new { Owner = row, Link = link }))
                .ToLookup(entry => DocumentAnalysis.ObjectLabel(entry.Link.Reference), entry => entry.Owner, StringComparer.Ordinal);
            var byAnnotation = claims.Where(claim => claim.Whole || claim.StreamOwner != null && claim.StreamOwner.Kind == "reference")
                .ToLookup(claim => DocumentAnalysis.ObjectLabel(claim.Whole ? claim.Target : claim.StreamOwner), StringComparer.Ordinal);
            var inferred = claims.Where(claim => !claim.Whole && claim.StreamOwner == null)
                .ToLookup(claim => DocumentAnalysis.ObjectLabel(claim.Target), StringComparer.Ordinal);
            var selected = annotations.Values.Where(row => row.Pages.Contains(page) ||
                byAnnotation[DocumentAnalysis.ObjectLabel(row.Reference)].Any(claim => claim.Page == page + 1)).OrderBy(row => row.Reference.Number).ToArray();
            var keyNotes = new List<string>();
            var keys = selected.Length == 0 ? null : ReadFormParentKeys(keyNotes);
            foreach (var note in keyNotes) notes.Add(note);
            if (selected.Length > 512) notes.Add("The page exceeds the annotation inspection limit.");
            if (structure != null && selected.Length != 0 && parentEntries == null) PrepareParentTree();
            int streamBudget = 8 * 1024 * 1024, rowBudget = 4096, appearanceBudget = 128;
            var result = new List<AnnotationOwnerRecord>();
            var scanned = new Dictionary<string, MarkedContentAudit.Scope>(StringComparer.Ordinal);
            foreach (var row in selected.Take(512))
            {
                var direct = byAnnotation[DocumentAnalysis.ObjectLabel(row.Reference)].ToArray();
                var appearances = new List<AnnotationAppearanceOwner>();
                var links = row.Appearances.GroupBy(link => DocumentAnalysis.ObjectLabel(link.Reference), StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
                var candidates = row.Appearances.Select(link => link.Reference).Concat(direct.Where(claim => !claim.Whole).Select(claim => claim.Target))
                    .GroupBy(DocumentAnalysis.ObjectLabel).Select(group => group.First());
                foreach (var reference in candidates)
                {
                    if (appearanceBudget == 0 || rowBudget == 0)
                    {
                        notes.Add("Additional annotation appearances exceeded the inspection limit.");
                        break;
                    }
                    appearanceBudget--;
                    string id = DocumentAnalysis.ObjectLabel(reference);
                    AppearanceLink[] matching;
                    links.TryGetValue(id, out matching);
                    int membership = attached[id].Distinct().Count();
                    var scopeClaims = direct.Where(claim => !claim.Whole && Same(claim.Target, reference)).ToList();
                    if (membership == 1 && matching != null) scopeClaims.AddRange(inferred[id]);
                    if (membership > 1 && inferred[id].Any()) notes.Add("A shared appearance has claims without an explicit annotation owner.");
                    var appearance = InspectAnnotationAppearance(page, reference, matching, scopeClaims.ToArray(), keys, owners,
                        membership, scanned, notes, ref streamBudget, ref rowBudget);
                    if (appearance != null) appearances.Add(appearance);
                }
                result.Add(InspectAnnotationRecord(page, row, direct.Where(claim => claim.Whole && (claim.Page == page + 1 || !claim.Page.HasValue)).ToArray(),
                    appearances.ToArray(), keys, owners, notes));
            }
            return new AnnotationOwnerReport { Page = page + 1, Complete = notes.Count == 0,
                Review = notes.Count != 0 || result.Any(record => record.Membership != "on-page" ||
                    (record.Status != "tagged" && record.Status != "supporting-annotation" && record.Status != "appearance-owned") || record.Appearances.Any(appearance =>
                        appearance.Attachment != "attached" || (appearance.KeyStatus != "owner-array" && appearance.KeyStatus != "no-structure-claims") ||
                        appearance.Associations.Any(item => item.OwnerStatus != "matched" || item.ContentStatus != "sequence-present"))),
                Annotations = result.ToArray(), Notes = notes.OrderBy(note => note, StringComparer.Ordinal).ToArray() };
        }

        private Dictionary<string, AnnotationLinks> ReadAnnotationLinks(HashSet<string> notes, ref int linkBudget, bool inspectAppearances = true)
        {
            var result = new Dictionary<string, AnnotationLinks>(StringComparer.Ordinal);
            int budget = 30000;
            for (int page = 0; page < Pages.Count; page++)
            {
                try
                {
                    var array = Dereference(Resolve(Pages[page]).Get("Annots"));
                    if (array == null || array.Kind == "null") continue;
                    if (array.Items == null) throw new InvalidDataException();
                    foreach (var reference in array.Items)
                    {
                        if (--budget < 0)
                        {
                            notes.Add("Document-wide annotation membership exceeded the inspection limit.");
                            return result;
                        }
                        if (reference.Kind != "reference")
                        {
                            notes.Add("A page annotation entry is not an indirect reference.");
                            continue;
                        }
                        string name = DocumentAnalysis.ObjectLabel(reference);
                        AnnotationLinks row;
                        if (!result.TryGetValue(name, out row))
                        {
                            var value = ResolveAnnotationTarget(reference, notes);
                            if (value == null) continue;
                            var type = value.Get("Type");
                            if (value.Entries == null || value.Get("Subtype") == null || value.Get("Subtype").Kind != "name" ||
                                value.Get("Rect") == null || (type != null && type.Kind != "null" && !Named(type, "Annot")))
                            {
                                notes.Add("An annotation reference does not resolve to an annotation dictionary.");
                                continue;
                            }
                            result.Add(name, row = inspectAppearances ? CreateAnnotationLinks(reference, value, notes, ref linkBudget) :
                                new AnnotationLinks { Reference = reference, Dictionary = value });
                        }
                        row.Pages.Add(page);
                    }
                }
                catch (InvalidDataException) { notes.Add("Some page annotation arrays could not be inspected."); }
            }
            return result;
        }

        private PdfValue ResolveAnnotationTarget(PdfValue reference, HashSet<string> notes)
        {
            try { return Resolve(reference); }
            catch (InvalidDataException)
            {
                notes.Add("An annotation or appearance reference does not resolve to an active object.");
                return null;
            }
        }

        private AnnotationLinks CreateAnnotationLinks(PdfValue reference, PdfValue dictionary, HashSet<string> notes, ref int linkBudget)
        {
            var result = new AnnotationLinks { Reference = reference, Dictionary = dictionary, Appearances = new AppearanceLink[0] };
            var links = new List<AppearanceLink>();
            try
            {
                var appearance = Dereference(dictionary.Get("AP"));
                if (appearance == null || appearance.Kind == "null") return result;
                if (linkBudget == 0)
                {
                    notes.Add("Document-wide appearance states exceeded the inspection limit.");
                    return result;
                }
                if (appearance.Entries == null || appearance.Get("N") == null) throw new InvalidDataException();
                var active = dictionary.Get("AS");
                foreach (string mode in new[] { "N", "R", "D" })
                {
                    var raw = appearance.Get(mode);
                    if (raw == null) continue;
                    var entry = Dereference(raw);
                    if (raw.Kind == "reference" && Entry(raw).StreamOffset >= 0)
                    {
                        links.Add(new AppearanceLink { Reference = raw, State = mode, NormalSelection = mode == "N" });
                        continue;
                    }
                    if (entry.Entries == null || entry.Entries.Count > 64) throw new InvalidDataException();
                    if (mode == "N" && (active == null || active.Kind != "name" || entry.Get(active.Text) == null))
                        notes.Add("A normal appearance state could not be selected from its state dictionary.");
                    foreach (var state in entry.Entries.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    {
                        if (state.Value.Kind != "reference" || Entry(state.Value).StreamOffset < 0) throw new InvalidDataException();
                        links.Add(new AppearanceLink { Reference = state.Value, State = mode + "/" + state.Key,
                            NormalSelection = mode == "N" && active != null && active.IsName(state.Key) });
                    }
                }
            }
            catch (InvalidDataException) { notes.Add("Some annotation appearance dictionaries or states could not be inspected."); }
            if (links.Count > linkBudget)
            {
                notes.Add("Document-wide appearance states exceeded the inspection limit.");
                linkBudget = 0;
                return result;
            }
            linkBudget -= links.Count;
            result.Appearances = links.ToArray();
            return result;
        }

        private AnnotationOwnerRecord InspectAnnotationRecord(int page, AnnotationLinks row, FormClaim[] claims,
            AnnotationAppearanceOwner[] appearances, Dictionary<int, int> keys, HashSet<string> owners, HashSet<string> notes)
        {
            var dictionary = row.Dictionary;
            string subtype = dictionary.Get("Subtype") == null ? "unknown" : dictionary.Get("Subtype").Text;
            var pageReference = dictionary.Get("P");
            string membership = row.Pages.Count == 0 ? "not-on-page" : row.Pages.Count != 1 ? "multiple-page-entries" :
                row.Pages[0] != page || pageReference != null && !Same(pageReference, Pages[page]) ? "page-mismatch" : "on-page";
            var rawKey = dictionary.Get("StructParent");
            var key = ReadFormInteger(rawKey);
            PdfValue mapped;
            var keyStatus = ResolveFormOwnerKey(key, rawKey, false, rawKey != null && dictionary.Get("StructParents") != null,
                keys, out mapped, "annotation");
            if (mapped != null && mapped.Kind != "reference" && mapped.Kind != "null") keyStatus = "invalid-object-owner";
            var validClaims = claims.Where(claim => claim.Supported).ToArray();
            var association = FormAssociation(null, membership, validClaims, mapped, mapped != null, page, owners);
            if (association.OwnerStatus == "unresolved-form-mapping") association.OwnerStatus = "unresolved-annotation-mapping";
            if (claims.Length != validClaims.Length) notes.Add("Some annotation claims have no resolved page.");
            bool appearanceOwned = appearances.Any(appearance => appearance.Attachment == "attached" &&
                appearance.Associations.Any(item => item.OwnerStatus == "matched" && item.ContentStatus == "sequence-present"));
            bool hasAppearanceClaim = appearances.Any(appearance => appearance.Associations.Any(item => item.Claims.Length != 0));
            string status = association.OwnerStatus == "matched" && membership == "on-page" ? "tagged" :
                rawKey != null || claims.Length != 0 ? "broken-object-ownership" :
                appearanceOwned ? "appearance-owned" : hasAppearanceClaim ? "broken-appearance-ownership" :
                subtype == "Popup" ? "supporting-annotation" : notes.Count == 0 ? "untagged" : "ownership-unverified";
            var contents = subtype == "Link" ? dictionary.Get("Contents") : null;
            string description = ReadLinkDescription(contents);
            return new AnnotationOwnerRecord { Object = DocumentAnalysis.ObjectLabel(row.Reference), Subtype = subtype, Membership = membership,
                Number = row.Reference.Number, Generation = row.Reference.Generation,
                Description = description != null && description.Length > 4096 ? description.Substring(0, 4096) : description,
                Status = status, ParentKey = key, KeyStatus = keyStatus, ObjectOwner = association, Appearances = appearances };
        }

        private AnnotationAppearanceOwner InspectAnnotationAppearance(int page, PdfValue reference, AppearanceLink[] links,
            FormClaim[] claims, Dictionary<int, int> keys, HashSet<string> owners, int membership,
            Dictionary<string, MarkedContentAudit.Scope> scanned, HashSet<string> notes, ref int streamBudget, ref int rowBudget)
        {
            var form = ResolveAnnotationTarget(reference, notes);
            if (form == null) return null;
            string name = DocumentAnalysis.ObjectLabel(reference);
            MarkedContentAudit.Scope scope = null;
            if (!Named(form.Get("Subtype"), "Form") || Entry(reference).StreamOffset < 0 || form.Get("Ref") != null)
                notes.Add("An annotation appearance is not a supported local Form stream.");
            else if (links != null && !scanned.TryGetValue(name, out scope))
            {
                bool complete;
                scope = MarkedContentAudit.ReadAppearance(this, page, reference, ref streamBudget, out complete);
                scanned.Add(name, scope);
                if (!complete) notes.Add("Some annotation appearance content could not be inspected.");
            }
            var scopeNotes = new List<string>();
            var owner = ReadFormOwnerScope(reference, scope, claims, page, links == null, keys, owners, ref rowBudget, scopeNotes);
            foreach (var note in scopeNotes) notes.Add(note);
            var associations = owner == null ? new FormOwnerAssociation[0] : owner.Associations;
            foreach (var item in associations)
                if (item.ContentStatus == "form-not-invoked") item.ContentStatus = "appearance-not-attached";
            return new AnnotationAppearanceOwner { Object = name, States = links == null ? new string[0] : links.Select(link => link.State).ToArray(),
                NormalSelection = links != null && links.Any(link => link.NormalSelection),
                Attachment = links == null ? "not-attached" : membership > 1 ? "shared-appearance" : "attached",
                ParentKey = owner == null ? null : owner.ParentKey, KeyStatus = owner == null ? "no-structure-claims" : owner.KeyStatus,
                Associations = associations };
        }
    }
}
