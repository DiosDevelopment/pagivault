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
            int next = source.NextObjectNumber();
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

        private void Patch(PdfValue reference, PdfValue dictionary, string key, string value)
        {
            string previous;
            if (changes.TryGetValue(reference.Number, out previous))
            {
                var bytes = PdfSyntax.Bytes.GetBytes(previous);
                dictionary = new PdfSyntax(bytes, 0, bytes.Length).Read();
            }
            changes[reference.Number] = source.Replace(dictionary, key, value);
        }

        internal ClassicPdf Preview()
        {
            return HasChanges ? new ClassicPdf(Candidate()) : source;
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
            var parent = Flatten(source.Tags).FirstOrDefault(item => ClassicPdf.Same(item.Reference, tag.Dictionary.Get("P")));
            if (parent == null || !new[] { "Document", "Part", "Sect", "Div" }.Contains(parent.Role) || (step != 1 && step != -1))
                throw new InvalidDataException("Select a tag with a supported structure parent.");
            var order = parent.Dictionary.Get("K");
            if (order == null || order.Items == null || order.Items.Count != parent.Children.Count)
                throw new InvalidDataException("Reorder requires an array of indirect structure siblings.");
            List<PdfValue> working;
            if (!orders.TryGetValue(parent.Reference.Number, out working)) working = order.Items;
            var items = working.ToList();
            int index = items.FindIndex(item => ClassicPdf.Same(item, tag.Reference));
            int other = index + step;
            if (index < 0 || other < 0 || other >= items.Count)
                throw new InvalidDataException("The tag has no adjacent sibling in that direction.");
            var previous = items[other];
            items[other] = items[index];
            items[index] = previous;
            Patch(parent.Reference, parent.Dictionary, "K", "[" + string.Join(" ", items.Select(source.Raw)) + "]");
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
            var tags = Flatten(reopened.Tags).ToDictionary(tag => tag.Reference.Number);
            foreach (var tag in Flatten(source.Tags))
            {
                PdfTag saved;
                if (!tags.TryGetValue(tag.Reference.Number, out saved) ||
                    tag.Role != saved.Role || tag.Page != saved.Page || tag.Mcid != saved.Mcid)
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
