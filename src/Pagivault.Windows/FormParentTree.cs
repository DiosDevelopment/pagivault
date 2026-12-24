using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pagivault.Windows
{
    internal sealed class FormOwnerClaim
    {
        public string Owner { get; set; }
        public int? Page { get; set; }
    }

    internal sealed class FormOwnerAssociation
    {
        public int? Mcid { get; set; }
        public string ContentStatus { get; set; }
        public string OwnerStatus { get; set; }
        public string MappedOwner { get; set; }
        public FormOwnerClaim[] Claims { get; set; }
    }

    internal sealed class FormOwnerScope
    {
        public string Object { get; set; }
        public int InvocationSites { get; set; }
        public int? ParentKey { get; set; }
        public string KeyStatus { get; set; }
        public FormOwnerAssociation[] Associations { get; set; }
    }

    internal sealed class FormOwnerReport
    {
        public int Page { get; set; }
        public bool Complete { get; set; }
        public string[] Notes { get; set; }
        public FormOwnerScope[] Forms { get; set; }
    }

    internal sealed class FormOwnerRepair
    {
        internal ClassicPdf.ParentTreeEntry Entry;
        internal PdfValue Form;
        internal int Page;
        internal int Mcid;
    }

    internal sealed partial class ClassicPdf
    {
        private sealed class FormClaim
        {
            internal PdfValue Target, Owner, StreamOwner;
            internal int? Page, Mcid;
            internal bool Whole, Supported;
        }

        internal FormOwnerRepair FindMissingFormOwner(PdfTag tag, PdfValue target, int? mcid)
        {
            var notes = new List<string>();
            var claims = ReadFormClaims(PdfEdits.Flatten(Tags), tag.Page, notes)
                .Where(claim => Same(claim.Owner, tag.Reference) && !claim.Whole &&
                    (target == null || (Same(claim.Target, target) && claim.Mcid == mcid))).ToArray();
            if (notes.Count != 0 || claims.Length != 1 || !claims[0].Supported)
                throw new InvalidDataException("Choose a tag with one supported Form MCID claim, or specify its Form object and MCID.");
            var match = claims[0];
            int page = match.Page.Value - 1;
            var association = CheckFormRepairAssociation(page, match.Target, match.Mcid.Value, tag.Reference, "missing-owner");
            var entry = parentEntries[association.ParentKey.Value];
            var array = Dereference(entry.Owners);
            if (entry.Leaf == null || array.Items == null || match.Mcid.Value >= array.Items.Count || array.Items[match.Mcid.Value].Kind != "null")
                throw new InvalidDataException("Repair requires an explicit null slot in an existing Form owner array on an indirect number-tree leaf.");
            if (entry.Owners.Kind == "reference")
            {
                var links = ActiveValues().Where(value => Same(value.Item3, entry.Owners)).Take(2).ToArray();
                if (links.Length != 1 || !Same(links[0].Item1, entry.Leaf) || links[0].Item2 != "Nums")
                    throw new InvalidDataException("The indirect Form owner array is shared by another reference.");
            }
            MarkedContentAudit.RequireUniqueFormSequence(this, page, match.Target, match.Mcid.Value);
            RequireNoAnnotationAppearanceInvocation(match.Target);
            return new FormOwnerRepair { Entry = entry, Form = match.Target, Page = page, Mcid = match.Mcid.Value };
        }

        internal FormOwnerScope CheckFormRepairAssociation(int page, PdfValue target, int mcid, PdfValue owner, string ownerStatus)
        {
            var report = InspectFormOwners(page);
            var scope = report.Forms.SingleOrDefault(form => form.Object == DocumentAnalysis.ObjectLabel(target));
            var slot = scope == null ? null : scope.Associations.SingleOrDefault(item => item.Mcid == mcid);
            string label = DocumentAnalysis.ObjectLabel(owner);
            if (!report.Complete || scope == null || scope.KeyStatus != "owner-array" || slot == null ||
                slot.ContentStatus != "sequence-present" || slot.OwnerStatus != ownerStatus ||
                slot.Claims.Length != 1 || slot.Claims[0].Owner != label || slot.Claims[0].Page != page + 1)
                throw new InvalidDataException("Form owner repair requires one reachable sequence, an unshared key and one matching structure claim.");
            return scope;
        }

        internal FormOwnerReport InspectFormOwners(int page)
        {
            if (page < 0 || page >= Pages.Count) throw new InvalidDataException("Choose an existing page.");
            bool contentComplete;
            var scanned = MarkedContentAudit.ReadForms(this, page, out contentComplete);
            var notes = new List<string>();
            if (!contentComplete) notes.Add("Some page or Form content could not be inspected. Reachability and content status may be incomplete.");
            var tags = PdfEdits.Flatten(Tags).ToArray();
            var tagReferences = new HashSet<string>(tags.Select(tag => DocumentAnalysis.ObjectLabel(tag.Reference)), StringComparer.Ordinal);
            var claimed = ReadFormClaims(tags, page, notes);
            var byScope = claimed.ToLookup(claim => DocumentAnalysis.ObjectLabel(claim.Target));
            var scannedByScope = scanned.ToDictionary(scope => scope.Name);
            var candidates = scanned.Select(scope => scope.Reference).Concat(claimed.Where(claim => claim.Page == page + 1).Select(claim => claim.Target))
                .GroupBy(DocumentAnalysis.ObjectLabel).Select(group => group.First()).OrderBy(reference => reference.Number).ThenBy(reference => reference.Generation).ToArray();
            const int scopeLimit = 96;
            if (candidates.Length > scopeLimit) notes.Add("Additional Form references were omitted at the inspection limit.");
            var keys = candidates.Length == 0 ? new Dictionary<int, int>() : ReadFormParentKeys(notes);
            if (structure != null && candidates.Length != 0 && parentEntries == null) PrepareParentTree();
            int rowBudget = 4096;
            var forms = new List<FormOwnerScope>();
            foreach (var reference in candidates.Take(scopeLimit))
            {
                string name = DocumentAnalysis.ObjectLabel(reference);
                MarkedContentAudit.Scope scope;
                scannedByScope.TryGetValue(name, out scope);
                var report = ReadFormOwnerScope(reference, scope, byScope[name].ToArray(), page, contentComplete,
                    keys, tagReferences, ref rowBudget, notes);
                if (report != null) forms.Add(report);
                if (rowBudget == 0)
                {
                    notes.Add("Additional associations may have been omitted at the inspection limit.");
                    break;
                }
            }
            return new FormOwnerReport { Page = page + 1, Complete = notes.Count == 0, Notes = notes.ToArray(), Forms = forms.ToArray() };
        }

        private List<FormClaim> ReadFormClaims(IEnumerable<PdfTag> tags, int page, List<string> notes)
        {
            return ReadContentClaims(tags, page, notes).Where(claim => Named(Resolve(claim.Target).Get("Subtype"), "Form"))
                .Select(claim => {
                    claim.Supported &= claim.Whole || claim.StreamOwner == null;
                    return claim;
                }).ToList();
        }

        private List<FormClaim> ReadContentClaims(IEnumerable<PdfTag> tags, int page, List<string> notes)
        {
            var claims = new List<FormClaim>();
            var pageNumbers = Pages.Select((reference, index) => new { Name = DocumentAnalysis.ObjectLabel(reference), Page = index + 1 })
                .ToDictionary(item => item.Name, item => item.Page, StringComparer.Ordinal);
            int budget = 30000;
            foreach (var tag in tags)
            {
                var kids = Dereference(tag.Dictionary.Get("K"));
                foreach (var kid in Children(kids))
                {
                    if (--budget < 0)
                    {
                        notes.Add("Structure content references exceeded the inspection limit.");
                        return claims;
                    }
                    var dictionary = Dereference(kid);
                    bool whole = Named(dictionary.Get("Type"), "OBJR");
                    if (!whole && !Named(dictionary.Get("Type"), "MCR")) continue;
                    var target = dictionary.Get(whole ? "Obj" : "Stm");
                    if (target == null) continue;
                    var explicitPage = dictionary.Get("Pg");
                    int number;
                    int? claimPage = explicitPage == null || explicitPage.Kind == "null" ? (tag.Page >= 0 ? (int?)tag.Page + 1 : null) :
                        (explicitPage.Kind == "reference" && pageNumbers.TryGetValue(DocumentAnalysis.ObjectLabel(explicitPage), out number) ? (int?)number : null);
                    PdfValue value;
                    try { value = target.Kind == "reference" ? Resolve(target) : null; }
                    catch (InvalidDataException) { value = null; }
                    if (value == null)
                    {
                        if (claimPage == page + 1 && !notes.Contains("A structure content reference does not resolve to an active object."))
                            notes.Add("A structure content reference does not resolve to an active object.");
                        continue;
                    }
                    var mcid = whole ? null : ReadFormInteger(dictionary.Get("MCID"));
                    claims.Add(new FormClaim {
                        Target = target, Owner = tag.Reference, Page = claimPage, Mcid = mcid, Whole = whole, StreamOwner = dictionary.Get("StmOwn"),
                        Supported = claimPage.HasValue && (whole || mcid >= 0)
                    });
                }
            }
            return claims;
        }

        private Dictionary<int, int> ReadFormParentKeys(List<string> notes)
        {
            var keys = new Dictionary<int, int>();
            try
            {
                foreach (var entry in ActiveValues())
                {
                    CountFormParentKey(keys, entry.Item3.Get("StructParent"));
                    CountFormParentKey(keys, entry.Item3.Get("StructParents"));
                }
                return keys;
            }
            catch (InvalidDataException)
            {
                notes.Add("Document-wide ParentTree key uniqueness could not be established.");
                return null;
            }
        }

        private void CountFormParentKey(Dictionary<int, int> keys, PdfValue value)
        {
            var key = ReadFormInteger(value);
            if (!key.HasValue || key.Value < 0) return;
            int count;
            keys.TryGetValue(key.Value, out count);
            keys[key.Value] = count + 1;
        }

        private int? ReadFormInteger(PdfValue value)
        {
            try { return value == null ? (int?)null : Dereference(value).Integer(); }
            catch (InvalidDataException) { return null; }
        }

        private FormOwnerScope ReadFormOwnerScope(PdfValue reference, MarkedContentAudit.Scope scope, FormClaim[] claims,
            int page, bool contentComplete, Dictionary<int, int> keys, HashSet<string> tagReferences, ref int rowBudget, List<string> notes)
        {
            var form = Resolve(reference);
            var arrayKey = form.Get("StructParents");
            var objectKey = form.Get("StructParent");
            bool arrayMode = arrayKey != null || claims.Any(claim => !claim.Whole) || (scope != null && scope.Identifiers.Count != 0);
            bool objectMode = objectKey != null || claims.Any(claim => claim.Whole);
            if (!arrayMode && !objectMode) return null;
            var report = new FormOwnerScope {
                Object = DocumentAnalysis.ObjectLabel(reference), InvocationSites = scope == null ? 0 : scope.InvocationSites,
                ParentKey = ReadFormInteger(arrayKey ?? objectKey)
            };
            PdfValue mapped;
            report.KeyStatus = ResolveFormOwnerKey(report.ParentKey, arrayMode ? arrayKey : objectKey, arrayMode, arrayMode && objectMode, keys, out mapped);
            if (mapped != null && (arrayMode ? mapped.Items == null : mapped.Kind != "reference"))
                report.KeyStatus = arrayMode ? "invalid-owner-array" : "invalid-object-owner";
            var valid = claims.Where(claim => claim.Supported).ToArray();
            if (valid.Length != claims.Length)
                notes.Add("Form " + report.Object + " has unsupported references or an unresolved claim page.");
            var rows = new List<FormOwnerAssociation>();
            if (arrayMode)
            {
                var slots = mapped == null ? null : mapped.Items;
                var byId = valid.Where(claim => !claim.Whole).ToLookup(claim => claim.Mcid.Value);
                var ids = scope == null ? Enumerable.Empty<int>() : scope.Identifiers.Keys;
                var populated = slots == null ? Enumerable.Empty<int>() : Enumerable.Range(0, slots.Count).Where(index => slots[index].Kind != "null");
                foreach (int id in ids.Union(byId.Select(group => group.Key)).Union(populated).OrderBy(number => number).Take(rowBudget))
                {
                    var slot = slots != null && id < slots.Count ? slots[id] : null;
                    string content = scope == null ? (contentComplete ? "form-not-invoked" : "unverified") :
                        scope.Duplicates.Contains(id) ? "duplicate-sequence" : !scope.Complete ? "unverified" :
                        scope.Identifiers.ContainsKey(id) ? "sequence-present" : "missing-sequence";
                    rows.Add(FormAssociation(id, content, byId[id].ToArray(), slot, slots != null, page, tagReferences));
                }
            }
            if (objectMode && rows.Count < rowBudget)
            {
                string content = scope != null ? "form-invoked" : contentComplete ? "form-not-invoked" : "unverified";
                rows.Add(FormAssociation(null, content, valid.Where(claim => claim.Whole && claim.Page == page + 1).ToArray(),
                    arrayMode ? null : mapped, !arrayMode && mapped != null, page, tagReferences));
            }
            rowBudget -= rows.Count;
            report.Associations = rows.ToArray();
            return report;
        }

        private string ResolveFormOwnerKey(int? key, PdfValue raw, bool arrayMode, bool conflict, Dictionary<int, int> keys, out PdfValue owner,
            string scope = "form")
        {
            owner = null;
            if (conflict) return "conflicting-ownership-modes";
            if (raw == null) return "missing-" + scope + "-key";
            if (!key.HasValue || key.Value < 0) return "invalid-" + scope + "-key";
            if (keys == null) return "unverified-" + scope + "-key";
            int count;
            if (!keys.TryGetValue(key.Value, out count) || count != 1) return "shared-" + scope + "-key";
            if (parentEntries == null || structure.Get("ParentTree") == null) return "missing-parent-tree";
            ParentTreeEntry entry;
            if (!parentEntries.TryGetValue(key.Value, out entry)) return "missing-number-tree-entry";
            try { owner = arrayMode ? Dereference(entry.Owners) : entry.Owners; }
            catch (InvalidDataException) { return "invalid-owner-array"; }
            return arrayMode ? "owner-array" : "object-owner";
        }

        private static FormOwnerAssociation FormAssociation(int? id, string content, FormClaim[] claims,
            PdfValue slot, bool resolved, int page, HashSet<string> tagReferences)
        {
            var mapped = slot != null && slot.Kind == "reference" ? DocumentAnalysis.ObjectLabel(slot) : null;
            string status = !resolved ? "unresolved-form-mapping" :
                slot != null && ((mapped == null && slot.Kind != "null") || (mapped != null && !tagReferences.Contains(mapped))) ? "invalid-owner" :
                claims.Length == 0 ? (mapped != null ? "unclaimed-slot" : "unclaimed-content") :
                claims.Length > 1 ? "conflicting-claims" : mapped == null ? "missing-owner" :
                !Same(claims[0].Owner, slot) ? "different-owner" : claims[0].Page != page + 1 ? "claim-on-other-page" : "matched";
            return new FormOwnerAssociation { Mcid = id, ContentStatus = content, OwnerStatus = status, MappedOwner = mapped,
                Claims = claims.Select(claim => new FormOwnerClaim { Owner = DocumentAnalysis.ObjectLabel(claim.Owner), Page = claim.Page }).ToArray() };
        }
    }
}
