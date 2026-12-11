using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Pagivault.Windows
{
    internal sealed class PdfObject
    {
        internal int Offset;
        internal int Generation;
        internal PdfValue Value;
        internal int StreamOffset = -1;
        internal int StreamLength;
        internal int Container;
        internal int ContainerIndex;
        internal bool Reading;
    }

    internal sealed class PdfTag
    {
        internal PdfValue Reference;
        internal PdfValue Dictionary;
        internal string Role;
        internal int Page = -1;
        internal int Mcid = -1;
        internal readonly List<PdfTag> Children = new List<PdfTag>();
    }

    internal sealed class ClassicPdf
    {
        internal const int InputLimit = 64 * 1024 * 1024;
        private readonly Dictionary<int, PdfObject> objects = new Dictionary<int, PdfObject>();
        internal readonly byte[] Source;
        internal readonly PdfValue Trailer;
        internal readonly PdfValue Catalog;
        internal readonly string Version;
        internal readonly List<PdfValue> Pages = new List<PdfValue>();
        internal readonly List<PdfTag> Tags = new List<PdfTag>();
        internal readonly List<string> RevisionKinds = new List<string>();
        private readonly HashSet<int> tagIds = new HashSet<int>();
        private readonly int lastXref;
        private readonly PdfValue structure;
        private readonly Dictionary<int, PdfObject[]> objectStreams = new Dictionary<int, PdfObject[]>();
        private int decodedObjectBytes;
        private bool editingChecked;
        private Dictionary<int, PdfValue> parentEntries;
        private Dictionary<int, int> pageParentKeys;

        private sealed class LinearizedLayout
        {
            internal int FirstXref, MainEntry, Length;
        }

        internal static byte[] ReadFile(string path, FileShare share = FileShare.Read)
        {
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, share))
            {
                if (input.Length > InputLimit) throw new InvalidDataException("This build accepts inputs up to 64 MiB.");
                var data = new byte[checked((int)input.Length)];
                int read = 0;
                while (read < data.Length)
                {
                    var count = input.Read(data, read, data.Length - read);
                    if (count == 0) throw new EndOfStreamException();
                    read += count;
                }
                return data;
            }
        }

        internal ClassicPdf(byte[] source)
        {
            Source = source;
            if (source.Length < 30 || source.Length > InputLimit) throw new InvalidDataException("Invalid PDF input size.");
            var header = PdfSyntax.Bytes.GetString(source, 0, Math.Min(source.Length, 16));
            var version = Regex.Match(header, @"\A%PDF-(1\.[0-7])(?=[\r\n])");
            if (!version.Success) throw new InvalidDataException("This build supports classic PDF 1.x headers at byte zero.");
            Version = version.Groups[1].Value;
            int start = Math.Max(0, source.Length - 8192);
            var tail = PdfSyntax.Bytes.GetString(source, start, source.Length - start);
            var marker = Regex.Match(tail, @"startxref[\x00\t\r\n\f ]+([0-9]{1,10})[\x00\t\r\n\f ]+%%EOF[\x00\t\r\n\f ]*\z",
                                     RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
            if (!marker.Success || !int.TryParse(marker.Groups[1].Value, out lastXref))
                throw new InvalidDataException("A classic final startxref could not be resolved.");
            var linearized = ReadLinearizedLayout(source);
            int offset = lastXref;
            int entries = 0;
            var revisions = new HashSet<int>();
            do
            {
                if (offset <= 0 || offset >= source.Length || !revisions.Add(offset) || revisions.Count > 24)
                    throw new InvalidDataException("Invalid or excessive PDF cross-reference revisions.");
                var syntax = new PdfSyntax(source, offset, source.Length);
                PdfValue trailer;
                bool frontXref = linearized != null && offset == linearized.FirstXref;
                if (syntax.Word() == "xref")
                {
                    RevisionKinds.Add("Classic table");
                    trailer = ReadClassicTable(syntax, frontXref ? linearized.Length : offset, ref entries);
                }
                else
                {
                    RevisionKinds.Add("Cross-reference stream");
                    trailer = ReadCrossReferenceStream(offset, frontXref ? linearized.Length - 1 : offset, ref entries);
                }
                if (trailer.Entries == null || trailer.Get("XRefStm") != null || trailer.Get("Encrypt") != null)
                    throw new InvalidDataException("Hybrid cross-references, encrypted PDFs and malformed trailers are unsupported.");
                if (Trailer == null) Trailer = trailer;
                var previous = trailer.Get("Prev");
                if (previous == null) break;
                int next = previous.Integer();
                if (next <= 0 || (next >= offset && (!frontXref || !IsLinearizedMainXref(source, linearized, next))))
                    throw new InvalidDataException("Invalid prior PDF revision.");
                offset = next;
            } while (true);
            Catalog = Resolve(Trailer.Get("Root"));
            if (!Named(Catalog.Get("Type"), "Catalog")) throw new InvalidDataException("Invalid PDF catalog.");
            ReadPages(Catalog.Get("Pages"), null, new HashSet<int>(), 0);
            if (Pages.Count == 0) throw new InvalidDataException("The PDF has no supported pages.");
            var root = Catalog.Get("StructTreeRoot");
            if (root != null)
            {
                structure = Resolve(root);
                if (!Named(structure.Get("Type"), "StructTreeRoot"))
                    throw new InvalidDataException("Invalid logical structure root.");
                ReadTags(structure.Get("K"), root, null, Tags, 0);
            }
        }

        private static LinearizedLayout ReadLinearizedLayout(byte[] source)
        {
            try
            {
                var syntax = new PdfSyntax(source, 0, Math.Min(source.Length, 4096));
                syntax.ReadInteger();
                syntax.ReadInteger();
                syntax.Expect("obj");
                var dictionary = syntax.Read();
                var linearized = dictionary.Get("Linearized");
                if (linearized == null || linearized.Real() != 1) return null;
                var length = dictionary.Get("L");
                var main = dictionary.Get("T");
                if (length == null || main == null) return null;
                int fileLength = length.Integer(), mainEntry = main.Integer();
                syntax.Expect("endobj");
                if (!syntax.Skip() || !(syntax.Position < mainEntry && mainEntry < fileLength && fileLength <= source.Length)) return null;
                return new LinearizedLayout { FirstXref = syntax.Position, MainEntry = mainEntry, Length = fileLength };
            }
            catch (InvalidDataException) { return null; }
        }

        private static bool IsLinearizedMainXref(byte[] source, LinearizedLayout layout, int offset)
        {
            if (offset <= layout.FirstXref || offset >= layout.Length || Math.Abs(offset - layout.MainEntry) > 128) return false;
            try
            {
                var entry = new PdfSyntax(source, layout.MainEntry, layout.Length);
                if (entry.Skip() && entry.Position == offset) return true;
                if (offset >= layout.MainEntry) return false;
                var table = new PdfSyntax(source, offset, layout.Length);
                table.Expect("xref");
                table.ReadInteger();
                table.ReadInteger();
                return table.Skip() && table.Position == entry.Position;
            }
            catch (InvalidDataException) { return false; }
        }

        private PdfValue ReadClassicTable(PdfSyntax syntax, int addressLimit, ref int entries)
        {
                var revisionIds = new HashSet<int>();
                while (true)
                {
                    var old = syntax.Position;
                    if (syntax.Word() == "trailer") break;
                    syntax.Position = old;
                    int first = syntax.ReadInteger();
                    int count = syntax.ReadInteger();
                    if (first < 0 || first > 1000000 || count < 1 || count > 30000 - entries)
                        throw new InvalidDataException("PDF cross-reference table exceeded supported bounds.");
                    entries += count;
                    for (int i = 0; i < count; i++)
                    {
                        int address = syntax.ReadInteger();
                        int generation = syntax.ReadInteger();
                        string state = syntax.Word();
                        int number = first + i;
                        if (!revisionIds.Add(number) || address < 0 || generation < 0 || generation > 65535 ||
                            (state != "n" && state != "f") ||
                            (state == "n" && (number == 0 || address == 0 || address >= addressLimit || generation == 65535)))
                            throw new InvalidDataException("Invalid PDF cross-reference entry.");
                        if (!objects.ContainsKey(number))
                            objects.Add(number, new PdfObject { Offset = state == "n" ? address : -1, Generation = generation });
                    }
                }
                return syntax.Read();
        }

        private PdfValue ReadCrossReferenceStream(int offset, int addressLimit, ref int total)
        {
            var syntax = new PdfSyntax(Source, offset, Source.Length);
            int number = syntax.ReadInteger(), generation = syntax.ReadInteger();
            if (number <= 0 || number > 1000000 || generation < 0 || generation >= 65535)
                throw new InvalidDataException("Invalid cross-reference stream identity.");
            var stream = ReadUncompressedObject(number, generation, offset, false);
            var value = stream.Value;
            var width = value.Get("W");
            var size = value.Get("Size");
            if (!Named(value.Get("Type"), "XRef") || stream.StreamOffset < 0 || width == null ||
                width.Items == null || width.Items.Count != 3 || size == null)
                throw new InvalidDataException("Invalid xref stream dictionary.");
            var fields = width.Items.Select(item => item.Integer()).ToArray();
            if (fields.Any(field => field < 0 || field > 4) || fields.Sum() == 0)
                throw new InvalidDataException("Unsupported xref stream field widths.");
            int objectCount = size.Integer();
            var index = value.Get("Index");
            if (objectCount < 1 || objectCount > 1000001 || (index != null && index.Items == null))
                throw new InvalidDataException("Invalid xref stream ranges.");
            var ranges = index == null ? new[] { 0, objectCount } : index.Items.Select(item => item.Integer()).ToArray();
            if (ranges.Length == 0 || ranges.Length % 2 != 0) throw new InvalidDataException("Invalid xref stream ranges.");
            var data = PdfStreams.Decode(Source, stream.StreamOffset, stream.StreamLength, value, 1024 * 1024);
            int cursor = 0;
            var seen = new HashSet<int>();
            for (int r = 0; r < ranges.Length; r += 2)
            {
                int first = ranges[r], count = ranges[r + 1];
                if (first < 0 || count < 1 || first > objectCount || count > objectCount - first || count > 30000 - total)
                    throw new InvalidDataException("Cross-reference stream exceeded its inspection bounds.");
                total += count;
                for (int id = first; id < first + count; id++)
                {
                    if (!seen.Add(id) || data.Length - cursor < fields.Sum())
                        throw new InvalidDataException("Overlapping or incomplete xref stream entries.");
                    uint type = fields[0] == 0 ? 1 : ReadBinary(data, ref cursor, fields[0]);
                    uint address = ReadBinary(data, ref cursor, fields[1]);
                    uint auxiliary = ReadBinary(data, ref cursor, fields[2]);
                    if (type > 2 || (type == 0 && (address > 1000000 || auxiliary > 65535)) ||
                        (type == 1 && (id == 0 || address == 0 || address > addressLimit || auxiliary >= 65535)) ||
                        (type == 2 && (id == 0 || address == 0 || address >= objectCount || auxiliary >= 10000)))
                        throw new InvalidDataException("Invalid xref stream entry.");
                    if (!objects.ContainsKey(id))
                        objects.Add(id, new PdfObject { Offset = type == 1 ? (int)address : -1,
                            Generation = type == 2 ? 0 : (int)auxiliary, Container = type == 2 ? (int)address : 0,
                            ContainerIndex = type == 2 ? (int)auxiliary : 0 });
                }
            }
            if (cursor != data.Length) throw new InvalidDataException("Unexpected bytes after the xref stream table.");
            return value;
        }

        private static uint ReadBinary(byte[] bytes, ref int position, int width)
        {
            uint result = 0;
            for (int i = 0; i < width; i++) result = result << 8 | bytes[position++];
            return result;
        }

        internal static bool Named(PdfValue value, string name) { return value != null && value.IsName(name); }
        internal static bool Same(PdfValue a, PdfValue b)
        {
            return a != null && b != null && a.Kind == "reference" && b.Kind == "reference" &&
                a.Number == b.Number && a.Generation == b.Generation;
        }

        private PdfObject Entry(PdfValue item)
        {
            PdfObject entry;
            if (item == null || item.Kind != "reference" || !objects.TryGetValue(item.Number, out entry) ||
                (entry.Offset < 0 && entry.Container == 0) || entry.Generation != item.Generation)
                throw new InvalidDataException("Unresolved PDF reference.");
            if (entry.Value == null)
            {
                if (entry.Reading) throw new InvalidDataException("Cyclic PDF object resolution.");
                entry.Reading = true;
                try
                {
                    var resolved = entry.Container == 0
                        ? ReadUncompressedObject(item.Number, item.Generation, entry.Offset, true)
                        : ReadCompressedObject(item.Number, entry);
                    entry.Value = resolved.Value;
                    entry.StreamOffset = resolved.StreamOffset;
                    entry.StreamLength = resolved.StreamLength;
                }
                finally { entry.Reading = false; }
            }
            return entry;
        }

        private PdfObject ReadUncompressedObject(int number, int generation, int offset, bool indirectLength)
        {
                var syntax = new PdfSyntax(Source, offset, Source.Length);
                if (syntax.ReadInteger() != number || syntax.ReadInteger() != generation)
                    throw new InvalidDataException("PDF object disagrees with its cross-reference entry.");
                syntax.Expect("obj");
                var resolved = syntax.Read();
                var entry = new PdfObject { Value = resolved };
                var next = syntax.Word();
                if (next == "stream")
                {
                    var length = resolved.Get("Length");
                    if (length != null && length.Kind == "reference" && indirectLength) length = Resolve(length);
                    if (length == null || length.Kind != "number")
                        throw new InvalidDataException("Streams with indirect or missing lengths are outside this build's supported scope.");
                    int count = length.Integer();
                    int begin = syntax.StreamStart();
                    if (count < 0 || count > Source.Length - begin)
                        throw new InvalidDataException("Invalid PDF stream length.");
                    syntax.Position = begin + count;
                    syntax.Expect("endstream");
                    syntax.Expect("endobj");
                    entry.StreamOffset = begin;
                    entry.StreamLength = count;
                }
                else if (next != "endobj")
                    throw new InvalidDataException("PDF indirect object was not terminated.");
                return entry;
        }

        private PdfObject ReadCompressedObject(int number, PdfObject entry)
        {
            PdfObject[] parsed;
            if (!objectStreams.TryGetValue(entry.Container, out parsed))
            {
                PdfObject sourceEntry;
                if (!objects.TryGetValue(entry.Container, out sourceEntry) || sourceEntry.Offset < 0 || sourceEntry.Container != 0)
                    throw new InvalidDataException("Missing PDF object stream.");
                var container = Entry(Reference(entry.Container, sourceEntry.Generation));
                var value = container.Value;
                var countToken = value.Get("N");
                var firstToken = value.Get("First");
                if (!Named(value.Get("Type"), "ObjStm") || container.StreamOffset < 0 || countToken == null || firstToken == null)
                    throw new InvalidDataException("Malformed PDF object stream.");
                int count = countToken.Integer(), first = firstToken.Integer();
                if (count < 1 || count > 10000 || first < 1) throw new InvalidDataException("Invalid PDF object stream header.");
                var decoded = PdfStreams.Decode(Source, container.StreamOffset, container.StreamLength, value,
                    Math.Min(4 * 1024 * 1024, 32 * 1024 * 1024 - decodedObjectBytes));
                if (first >= decoded.Length) throw new InvalidDataException("PDF object stream header exceeds its length.");
                var header = new PdfSyntax(decoded, 0, first);
                var numbers = new int[count];
                var offsets = new int[count];
                var seen = new HashSet<int>();
                for (int i = 0; i < count; i++)
                {
                    numbers[i] = header.ReadInteger();
                    offsets[i] = header.ReadInteger();
                    if (numbers[i] <= 0 || !seen.Add(numbers[i]) || offsets[i] < 0 || offsets[i] >= decoded.Length - first ||
                        (i > 0 && offsets[i] <= offsets[i - 1]))
                        throw new InvalidDataException("Invalid compressed PDF object index.");
                }
                if (header.Skip()) throw new InvalidDataException("Unexpected content in the PDF object stream header.");
                parsed = new PdfObject[count];
                for (int i = 0; i < count; i++)
                {
                    var syntax = new PdfSyntax(decoded, first + offsets[i], i + 1 == count ? decoded.Length : first + offsets[i + 1]);
                    var member = syntax.Read();
                    if (syntax.Skip()) throw new InvalidDataException("Extra tokens after a compressed PDF object.");
                    parsed[i] = new PdfObject { Value = member, Container = numbers[i] };
                }
                objectStreams.Add(entry.Container, parsed);
                decodedObjectBytes += decoded.Length;
            }
            if (entry.ContainerIndex >= parsed.Length || parsed[entry.ContainerIndex].Container != number)
                throw new InvalidDataException("PDF object stream disagrees with its index.");
            return parsed[entry.ContainerIndex];
        }

        internal PdfValue Resolve(PdfValue item) { return Entry(item).Value; }

        internal IEnumerable<PdfValue> ObjectReferences()
        {
            foreach (var pair in objects.OrderBy(value => value.Key))
                if (pair.Value.Offset >= 0 || pair.Value.Container != 0)
                    yield return Reference(pair.Key, pair.Value.Generation);
        }

        internal PdfValue Dereference(PdfValue value)
        {
            return value != null && value.Kind == "reference" ? Resolve(value) : value;
        }

        internal static PdfValue Reference(int number, int generation)
        {
            return new PdfValue("reference", null, 0, 0) { Number = number, Generation = generation };
        }

        internal string Raw(PdfValue value)
        {
            return PdfSyntax.Bytes.GetString(value.Buffer, value.Start, value.End - value.Start);
        }

        private void ReadPages(PdfValue item, PdfValue parent, HashSet<int> seen, int depth)
        {
            if (item == null || item.Kind != "reference" || depth > 48 || seen.Count >= 10000 || !seen.Add(item.Number))
                throw new InvalidDataException("Invalid, cyclic or excessive PDF page tree.");
            var node = Resolve(item);
            var claimedParent = node.Get("Parent");
            if ((parent == null && claimedParent != null) || (parent != null && !Same(parent, claimedParent)))
                throw new InvalidDataException("The PDF page tree has an inconsistent parent reference.");
            if (Named(node.Get("Type"), "Page")) Pages.Add(item);
            else if (Named(node.Get("Type"), "Pages") && node.Get("Kids") != null && node.Get("Kids").Items != null)
            {
                int start = Pages.Count;
                foreach (var child in node.Get("Kids").Items) ReadPages(child, item, seen, depth + 1);
                var count = node.Get("Count");
                if (count == null || count.Integer() != Pages.Count - start)
                    throw new InvalidDataException("The PDF page tree has an inconsistent page count.");
            }
            else throw new InvalidDataException("Unsupported PDF page tree node.");
        }

        private static IEnumerable<PdfValue> Children(PdfValue value)
        {
            if (value == null) return new PdfValue[0];
            return value.Items != null ? value.Items.ToArray() : new[] { value };
        }

        private void ReadTags(PdfValue items, PdfValue parent, PdfValue page, List<PdfTag> results, int depth)
        {
            if (depth > 48 || tagIds.Count >= 10000)
                throw new InvalidDataException("Logical structure exceeded the inspection budget.");
            foreach (var item in Children(items))
            {
                if (item.Kind != "reference") continue;
                var node = Resolve(item);
                if (Named(node.Get("Type"), "MCR") || Named(node.Get("Type"), "OBJR")) continue;
                if (!tagIds.Add(item.Number) || !Same(node.Get("P"), parent) || node.Get("S") == null || node.Get("S").Kind != "name")
                    throw new InvalidDataException("Invalid or repeated structure element.");
                var currentPage = node.Get("Pg") ?? page;
                var tag = new PdfTag { Reference = item, Dictionary = node, Role = node.Get("S").Text,
                    Page = Pages.FindIndex(candidate => Same(candidate, currentPage)) };
                var roleMap = structure.Get("RoleMap");
                if (roleMap != null && roleMap.Kind == "reference") roleMap = Resolve(roleMap);
                var role = roleMap == null ? null : roleMap.Get(tag.Role);
                if (role != null && role.Kind == "name" && roleMap.Get(role.Text) == null) tag.Role = role.Text;
                var marked = node.Get("K");
                if (marked != null && tag.Page >= 0)
                {
                    var mcid = marked.Kind == "number" ? marked :
                        (Named(marked.Get("Type"), "MCR") && marked.Get("Stm") == null && marked.Get("StmOwn") == null &&
                         (marked.Get("Pg") == null || Same(marked.Get("Pg"), currentPage)) ? marked.Get("MCID") : null);
                    if (mcid != null && mcid.Integer() >= 0 && HasOwner(tag.Page, mcid.Integer(), item))
                        tag.Mcid = mcid.Integer();
                }
                results.Add(tag);
                ReadTags(node.Get("K"), item, currentPage, tag.Children, depth + 1);
            }
        }

        private bool HasOwner(int page, int mcid, PdfValue owner)
        {
            var pageKey = Resolve(Pages[page]).Get("StructParents");
            if (pageKey == null) return false;
            var key = pageKey.Integer();
            if (key < 0) return false;
            if (parentEntries == null) PrepareParentTree();
            int count;
            PdfValue owners;
            if (!pageParentKeys.TryGetValue(key, out count) || count != 1 ||
                !parentEntries.TryGetValue(key, out owners)) return false;
            owners = Dereference(owners);
            return owners.Items != null && mcid < owners.Items.Count && Same(owners.Items[mcid], owner);
        }

        private void PrepareParentTree()
        {
            parentEntries = new Dictionary<int, PdfValue>();
            pageParentKeys = new Dictionary<int, int>();
            foreach (var page in Pages)
            {
                var pageKey = Resolve(page).Get("StructParents");
                if (pageKey == null) continue;
                int key = pageKey.Integer();
                int count;
                pageParentKeys.TryGetValue(key, out count);
                pageParentKeys[key] = count + 1;
            }
            var root = structure.Get("ParentTree");
            if (root == null) return;
            var nodes = new Stack<PdfValue>();
            var seen = new HashSet<int>();
            nodes.Push(root);
            int traversed = 0;
            while (nodes.Count > 0)
            {
                var item = nodes.Pop();
                if (++traversed > 10000 || (item.Kind == "reference" && !seen.Add(item.Number)))
                    throw new InvalidDataException("Invalid or excessive PDF ParentTree nodes.");
                var node = Dereference(item);
                var nums = Dereference(node.Get("Nums"));
                var kids = Dereference(node.Get("Kids"));
                if (nums != null && kids == null && nums.Items != null && nums.Items.Count % 2 == 0)
                {
                    for (int i = 0; i < nums.Items.Count; i += 2)
                    {
                        int key = nums.Items[i].Integer();
                        if (key < 0 || parentEntries.ContainsKey(key) || parentEntries.Count >= 30000)
                            throw new InvalidDataException("Invalid or repeated PDF ParentTree keys.");
                        parentEntries.Add(key, nums.Items[i + 1]);
                    }
                }
                else if (kids != null && nums == null && kids.Items != null && kids.Items.Count + nodes.Count <= 10000)
                    foreach (var kid in kids.Items) nodes.Push(kid);
                else throw new InvalidDataException("Malformed PDF ParentTree node.");
            }
        }

        internal PdfSyntax PageContent(int index)
        {
            var bytes = PageContentBytes(index);
            return bytes == null ? null : new PdfSyntax(bytes, 0, bytes.Length);
        }

        internal byte[] DecodedStream(PdfValue reference, int maximum)
        {
            var entry = Entry(reference);
            if (entry.StreamOffset < 0) throw new InvalidDataException("Expected a PDF stream.");
            return PdfStreams.Decode(Source, entry.StreamOffset, entry.StreamLength, entry.Value, maximum);
        }

        internal byte[] PageContentBytes(int index)
        {
            var contents = Resolve(Pages[index]).Get("Contents");
            if (contents == null) return null;
            try
            {
                var references = ContentReferences(contents);
                if (references.Length == 0 || references.Length > 64) return null;
                using (var output = new MemoryStream())
                {
                    foreach (var reference in references)
                    {
                        var entry = Entry(reference);
                        if (entry.StreamOffset < 0 || entry.StreamLength > 1024 * 1024) return null;
                        int remaining = 1024 * 1024 - (int)output.Length - 1;
                        if (remaining < 0) return null;
                        var decoded = PdfStreams.Decode(Source, entry.StreamOffset, entry.StreamLength, entry.Value, remaining);
                        output.Write(decoded, 0, decoded.Length);
                        if (references.Length > 1) output.WriteByte(10);
                    }
                    return output.ToArray();
                }
            }
            catch (InvalidDataException) { return null; }
        }

        internal PdfValue[] ContentReferences(PdfValue contents)
        {
            if (contents == null) return new PdfValue[0];
            var array = Dereference(contents).Items;
            return array == null ? new[] { contents } : array.ToArray();
        }

        internal string Replace(PdfValue dictionary, string key, string replacement)
        {
            var value = dictionary.Get(key);
            int start = value == null ? dictionary.End - 2 : value.Start;
            int end = value == null ? start : value.End;
            return PdfSyntax.Bytes.GetString(dictionary.Buffer, dictionary.Start, start - dictionary.Start) +
                (value == null ? " /" + key + " " : "") + replacement + " " +
                PdfSyntax.Bytes.GetString(dictionary.Buffer, end, dictionary.End - end);
        }

        internal byte[] Incremental(IDictionary<int, string> changes)
        {
            RequireEditable();
            using (var stream = new MemoryStream())
            {
                stream.Write(Source, 0, Source.Length);
                Action<string> write = value =>
                {
                    var bytes = PdfSyntax.Bytes.GetBytes(value);
                    stream.Write(bytes, 0, bytes.Length);
                };
                var table = new StringBuilder("xref\n");
                write("\n");
                foreach (var pair in changes.OrderBy(item => item.Key))
                {
                    PdfObject entry;
                    int generation = objects.TryGetValue(pair.Key, out entry) ? entry.Generation : 0;
                    table.AppendFormat(CultureInfo.InvariantCulture, "{0} 1\n{1:D10} {2:D5} n \n", pair.Key, stream.Position, generation);
                    write(string.Format(CultureInfo.InvariantCulture, "{0} {1} obj\n{2}\nendobj\n", pair.Key, generation, pair.Value));
                }
                var xref = stream.Position;
                write(table.ToString());
                var excluded = new HashSet<string> { "Prev", "Size", "Type", "W", "Index", "Length", "Filter", "DecodeParms" };
                var footer = new StringBuilder("<<");
                foreach (var key in Trailer.Entries.Keys.Where(key => !excluded.Contains(key)))
                {
                    var escaped = string.Concat(PdfSyntax.Bytes.GetBytes(key).Select(b => "#" + b.ToString("X2", CultureInfo.InvariantCulture)));
                    footer.Append(" /").Append(escaped).Append(' ').Append(Raw(Trailer.Entries[key]));
                }
                int size = Math.Max(NextObjectNumber(), changes.Keys.DefaultIfEmpty(0).Max() + 1);
                footer.Append(" /Size ").Append(size.ToString(CultureInfo.InvariantCulture));
                footer.Append(" /Prev ").Append(lastXref.ToString(CultureInfo.InvariantCulture)).Append(" >>");
                write("trailer\n" + footer +
                    "\nstartxref\n" + xref.ToString(CultureInfo.InvariantCulture) + "\n%%EOF\n");
                return stream.ToArray();
            }
        }

        internal int NextObjectNumber()
        {
            var declared = Trailer.Get("Size");
            return Math.Max(declared == null ? 1 : declared.Integer(), objects.Keys.Max() + 1);
        }

        private void RequireEditable()
        {
            if (editingChecked) return;
            if (Catalog.Get("AcroForm") != null || Catalog.Get("Perms") != null || Catalog.Get("Version") != null)
                throw new InvalidDataException("Version overrides, forms and signatures are outside the edit scope.");
            foreach (var reference in ObjectReferences())
            {
                var node = Resolve(reference);
                if (Named(node.Get("Type"), "Sig") || Named(node.Get("Type"), "DocTimeStamp") ||
                    Named(node.Get("FT"), "Sig") || node.Get("ByteRange") != null)
                    throw new InvalidDataException("Possible digital signature. Save As was refused.");
            }
            editingChecked = true;
        }
    }
}
