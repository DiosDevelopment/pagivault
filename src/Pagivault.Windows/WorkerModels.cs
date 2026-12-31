using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Pagivault.Windows
{
    internal sealed class TagSnapshot
    {
        public TagSnapshot() { }
        public int Number { get; set; }
        public int Generation { get; set; }
        public string Type { get; set; }
        public string Role { get; set; }
        public int Page { get; set; }
        public int Mcid { get; set; }
        public string FormStream { get; set; }
        public int? FormMcid { get; set; }
        public string Alt { get; set; }
        public string ActualText { get; set; }
        public string Dictionary { get; set; }
        public string TableDetails { get; set; }
        public string HeaderScope { get; set; }
        public int? RowSpan { get; set; }
        public int? ColSpan { get; set; }
        public TagSnapshot[] Children { get; set; }
    }

    internal sealed class DocumentSnapshot
    {
        public DocumentSnapshot() { }
        public string Title { get; set; }
        public string Language { get; set; }
        public string Version { get; set; }
        public string Catalog { get; set; }
        public string InspectionError { get; set; }
        public int PageCount { get; set; }
        public TagSnapshot[] Tags { get; set; }
    }

    internal sealed class RegionSnapshot
    {
        public RegionSnapshot() { }
        public int Number { get; set; }
        public int Generation { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }
    }

    internal sealed class WorkerEdit
    {
        public WorkerEdit() { }
        public string Kind { get; set; }
        public int Number { get; set; }
        public int Generation { get; set; }
        public string Value { get; set; }
        public string FromRole { get; set; }
        public int Step { get; set; }
        public int RowSpan { get; set; }
        public int ColSpan { get; set; }
        public int TargetNumber { get; set; }
        public int TargetGeneration { get; set; }
        public int? Mcid { get; set; }
        public int Page { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public int PaperColor { get; set; }
        internal bool IsReplacement { get { return Kind == "replace-text" || Kind == "ocr-replace" || Kind == "region-replace"; } }
        internal bool IsVisual { get { return Kind == "note" || Kind == "box" || IsReplacement; } }
    }

    internal sealed class TextArea
    {
        public TextArea() { }
        public int Id { get; set; }
        public string Text { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }
        public int PaperColor { get; set; }
        internal bool FromOcr { get; set; }
        internal RectangleF Bounds { get { return new RectangleF(X, Y, Width, Height); } }
    }

    internal sealed class DisplayOverlays
    {
        public DisplayOverlays() { }
        public RegionSnapshot[] Tags { get; set; }
        public TextArea[] Text { get; set; }
        public double Zoom { get; set; }
    }

    internal sealed class ObjectIndexRow
    {
        public ObjectIndexRow() { }
        public int Number { get; set; }
        public int Generation { get; set; }
        public int? ByteOffset { get; set; }
        public int? ObjectStream { get; set; }
        public int? StreamIndex { get; set; }
    }

    internal sealed class ObjectIndexPage
    {
        internal const int PageSize = 100;
        public ObjectIndexPage() { }
        public int Page { get; set; }
        public int Total { get; set; }
        public ObjectIndexRow[] Objects { get; set; }
    }

    internal sealed class WorkerRequest
    {
        public WorkerRequest() { }
        public WorkerEdit[] Edits { get; set; }
        public int Page { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double Zoom { get; set; }
        public int Rotation { get; set; }
        public int Count { get; set; }
        public int Number { get; set; }
        public int Generation { get; set; }
        public string Format { get; set; }
        public string Approval { get; set; }
        public AutoTagReviewPlan TagReview { get; set; }
        public bool Visual { get; set; }
        public bool CheckVisualDraft { get; set; }
        public TextArea Region { get; set; }
        public bool InitialView { get; set; }
    }

    internal sealed class WorkerText
    {
        public WorkerText() { }
        public int ExitCode { get; set; }
        public string Body { get; set; }
    }

    internal sealed class BatchSummary
    {
        public BatchSummary() { }
        public int Review { get; set; }
        public int Manual { get; set; }
        public string[] Rules { get; set; }
    }

    internal sealed class ReportData
    {
        public ReportData() { }
        public int Pages { get; set; }
        public Finding[] Findings { get; set; }
    }

    internal sealed class FindingDelta
    {
        public FindingDelta() { }
        public int SchemaVersion { get; set; }
        public string Scope { get; set; }
        public int UnchangedCount { get; set; }
        public Finding[] Introduced { get; set; }
        public Finding[] Resolved { get; set; }
    }

    internal sealed class ExportTextBlock
    {
        public ExportTextBlock() { }
        public int Page { get; set; }
        public string Role { get; set; }
        public string Text { get; set; }
    }

    internal sealed class DisplayPage
    {
        internal Bitmap Image;
        internal RegionSnapshot[] Regions;
        internal TextArea[] TextAreas;
        internal double Zoom;
    }

    internal static class WorkerWire
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal static string Text(byte[] result) { return Utf8.GetString(result); }
        internal static byte[] Bytes(string value) { return Utf8.GetBytes(value); }
        internal static byte[] Json(object value) { return Bytes(Cli.Json(value)); }

        internal static T Deserialize<T>(string json)
        {
            return new JavaScriptSerializer { MaxJsonLength = DocumentWorker.ReplyLimit, RecursionLimit = 160 }.Deserialize<T>(json);
        }

        internal static async Task<T> Request<T>(string operation, WorkerRequest request, byte[] input, byte[] other, CancellationToken cancellation)
        {
            var packet = await DocumentWorker.Call(operation, Cli.Json(request ?? new WorkerRequest()), input, other, cancellation);
            return Deserialize<T>(Text(packet));
        }

        internal static async Task<byte[]> Data(string operation, WorkerRequest request, byte[] input, CancellationToken cancellation)
        {
            return await DocumentWorker.Call(operation, Cli.Json(request ?? new WorkerRequest()), input, null, cancellation);
        }
    }

    internal static class WireFrame
    {
        internal static byte[] Encode(Bitmap bitmap)
        {
            int width = bitmap.Width, height = bitmap.Height;
            Validate(width, height);
            var packet = new byte[width * height * 4 + 8];
            Buffer.BlockCopy(BitConverter.GetBytes(width), 0, packet, 0, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(height), 0, packet, 4, 4);
            var bounds = new Rectangle(0, 0, width, height);
            using (var pixels = bitmap.Clone(bounds, PixelFormat.Format32bppArgb))
            {
                var data = pixels.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < height; y++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), packet, 8 + y * width * 4, width * 4);
                }
                finally { pixels.UnlockBits(data); }
            }
            return packet;
        }

        internal static Bitmap Decode(byte[] packet)
        {
            if (packet.Length < 8) throw new InvalidDataException("The isolated worker returned an incomplete raster.");
            int width = BitConverter.ToInt32(packet, 0), height = BitConverter.ToInt32(packet, 4);
            Validate(width, height);
            if (packet.Length != width * height * 4 + 8)
                throw new InvalidDataException("The isolated worker returned an invalid raster length.");
            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            try
            {
                var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < height; y++)
                        Marshal.Copy(packet, 8 + y * width * 4, IntPtr.Add(data.Scan0, y * data.Stride), width * 4);
                }
                finally { bitmap.UnlockBits(data); }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        private static void Validate(int width, int height)
        {
            if (width < 1 || height < 1 || width > 16000 || height > 16000 || (long)width * height > 16000000)
                throw new InvalidDataException("The isolated raster exceeds the pixel limit.");
        }
    }

    internal sealed class SandboxDocument
    {
        private readonly byte[] source;
        private readonly List<WorkerEdit> history = new List<WorkerEdit>();
        private readonly Dictionary<int, TextArea[]> recognized = new Dictionary<int, TextArea[]>();
        private Tuple<DocumentSnapshot, ReportData> cachedReport;
        private Tuple<DocumentSnapshot, string, ProfileReview> cachedProfile;
        private int position;
        internal DocumentSnapshot Snapshot { get; private set; }
        internal int Count { get { return position; } }
        internal bool CanRedo { get { return position < history.Count; } }

        private SandboxDocument(byte[] source, DocumentSnapshot snapshot)
        {
            this.source = source;
            Snapshot = snapshot;
        }

        internal static async Task<SandboxDocument> Open(byte[] bytes, CancellationToken cancellation)
        {
            var snapshot = await WorkerWire.Request<DocumentSnapshot>("snapshot", new WorkerRequest(), bytes, null, cancellation);
            return new SandboxDocument(bytes, snapshot);
        }

        private WorkerRequest Current()
        {
            return new WorkerRequest { Edits = history.Take(position).ToArray() };
        }

        internal async Task<DisplayPage> Apply(WorkerEdit command, CancellationToken cancellation,
            int previewPage = -1, double zoom = 1, int rotation = 0)
        {
            if (position >= 250) throw new InvalidDataException("The edit history exceeds its budget.");
            var pending = history.Take(position).Concat(new[] { command }).ToArray();
            var snapshot = await WorkerWire.Request<DocumentSnapshot>("snapshot", new WorkerRequest { Edits = pending }, source, null, cancellation);
            var preview = command.IsVisual && previewPage >= 0
                ? await Display(new WorkerRequest { Edits = pending,
                    CheckVisualDraft = command.IsReplacement },
                    previewPage, zoom, rotation, cancellation) : null;
            if (CanRedo) history.RemoveRange(position, history.Count - position);
            history.Add(command);
            position++;
            Snapshot = snapshot;
            cachedReport = null;
            cachedProfile = null;
            return preview;
        }

        internal async Task<DisplayPage> ChangeHistory(bool forward, CancellationToken cancellation,
            int previewPage = -1, double zoom = 1, int rotation = 0)
        {
            int next = position + (forward ? 1 : -1);
            if (next < 0 || next > history.Count) return null;
            var events = history.Take(next).ToArray();
            var snapshot = await WorkerWire.Request<DocumentSnapshot>("snapshot", new WorkerRequest { Edits = events }, source, null, cancellation);
            var preview = previewPage >= 0 && history[Math.Min(position, next)].IsVisual
                ? await Display(new WorkerRequest { Edits = events }, previewPage, zoom, rotation, cancellation) : null;
            position = next;
            Snapshot = snapshot;
            cachedReport = null;
            cachedProfile = null;
            return preview;
        }

        internal async Task<Bitmap> Render(int page, double zoom, int rotation, CancellationToken cancellation)
        {
            var request = Current();
            request.Page = page;
            request.Zoom = zoom;
            request.Rotation = rotation;
            var packet = await WorkerWire.Data("render", request, source, cancellation);
            return WireFrame.Decode(packet);
        }

        internal Task<DisplayPage> Display(int page, double zoom, int rotation, CancellationToken cancellation, bool initial = false)
        {
            var request = Current();
            request.InitialView = initial;
            return Display(request, page, zoom, rotation, cancellation);
        }

        private async Task<DisplayPage> Display(WorkerRequest request, int page, double zoom, int rotation, CancellationToken cancellation)
        {
            request.Page = page;
            request.Zoom = zoom;
            request.Rotation = rotation;
            var packet = await WorkerWire.Data("display", request, source, cancellation);
            using (var bytes = new MemoryStream(packet, false))
            using (var input = new BinaryReader(bytes))
            {
                int length = input.ReadInt32();
                if (length <= 0 || length > 262144 || length >= bytes.Length - bytes.Position)
                    throw new InvalidDataException("Invalid display frame from worker.");
                var mapped = WorkerWire.Deserialize<DisplayOverlays>(WorkerWire.Text(input.ReadBytes(length)));
                var image = WireFrame.Decode(input.ReadBytes((int)(bytes.Length - bytes.Position)));
                if (mapped == null || !(mapped.Zoom > 0 && mapped.Zoom <= 5) ||
                    mapped.Tags == null || mapped.Text == null || mapped.Tags.Length > 160 || mapped.Text.Length > 160 ||
                    mapped.Tags.Any(region => region == null || !Inside(region.X, region.Y, region.Width, region.Height, image)) ||
                    mapped.Text.Any(area => area == null || area.Id < 1 || string.IsNullOrWhiteSpace(area.Text) || area.Text.Length > 200 ||
                        !Inside(area.X, area.Y, area.Width, area.Height, image)))
                {
                    image.Dispose();
                    throw new InvalidDataException("Invalid overlay bounds from worker.");
                }
                return new DisplayPage { Image = image, Regions = mapped.Tags, TextAreas = mapped.Text, Zoom = mapped.Zoom };
            }
        }

        private static bool Inside(float x, float y, float width, float height, Bitmap image)
        {
            return x >= 0 && y >= 0 && width > 0 && height > 0 && x + width <= image.Width + 1 && y + height <= image.Height + 1;
        }

        internal async Task<TextArea[]> RecognizeText(int page, CancellationToken cancellation, TextArea region = null)
        {
            TextArea[] cached;
            if (region == null && recognized.TryGetValue(page, out cached)) return cached;
            if (region != null && Count > 0) throw new InvalidDataException("Save and reopen your draft before recognizing a region.");
            var selection = region == null ? new RectangleF(0, 0, 1, 1) : ScannedText.Selection(region);
            selection.Inflate(.000002f, .000002f);
            var areas = await WorkerWire.Request<TextArea[]>("ocr-text", new WorkerRequest { Page = page, Region = region },
                source, null, cancellation);
            if (areas == null || areas.Length > 320 || areas.Select(area => area == null ? 0 : area.Id).Distinct().Count() != areas.Length ||
                areas.Any(area => area == null || area.Id < 1 || string.IsNullOrWhiteSpace(area.Text) || area.Text.Length > 200 ||
                    !(area.X >= 0 && area.Y >= 0 && area.Width > 0 && area.Height > 0 &&
                      area.X + area.Width <= 1.000001f && area.Y + area.Height <= 1.000001f) ||
                    !selection.Contains(area.Bounds) || area.PaperColor < 0 || area.PaperColor > 0xffffff))
                throw new InvalidDataException("The worker returned invalid text recognition data.");
            if (region == null) recognized.Add(page, areas);
            return areas;
        }

        internal TextArea[] RecognizedAreas(int page)
        {
            TextArea[] areas;
            return recognized.TryGetValue(page, out areas) ? areas : new TextArea[0];
        }

        internal WorkerEdit ScanReplacement(int page, int id, string value)
        {
            var area = RecognizedAreas(page).FirstOrDefault(item => item.Id == id);
            if (area == null) throw new InvalidDataException("Choose an OCR text line on this page.");
            return new WorkerEdit { Kind = "ocr-replace", Number = id, Page = page, Value = value,
                X = area.X, Y = area.Y, Width = area.Width, Height = area.Height, PaperColor = area.PaperColor };
        }

        internal async Task<WorkerEdit> RegionReplacement(int page, RectangleF bounds, string value, CancellationToken cancellation)
        {
            var request = Current();
            request.Page = page;
            request.Region = new TextArea { X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height };
            int paper = await WorkerWire.Request<int>("sample-page-region", request, source, null, cancellation);
            if (paper < 0 || paper > 0xffffff) throw new InvalidDataException("Invalid paper color from the document worker.");
            return new WorkerEdit { Kind = "region-replace", Page = page, Value = value,
                X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height, PaperColor = paper };
        }

        internal async Task SaveOcrCopy(string destination, CancellationToken cancellation)
        {
            await SaveVerifiedCopy("ocr-copy", destination, new WorkerRequest { Page = -1 }, cancellation);
        }

        internal async Task SaveSearchableScan(string destination, int page, CancellationToken cancellation, TextArea region = null)
        {
            if (Count > 0) throw new InvalidDataException("Save and reopen your draft before adding searchable OCR.");
            if (!string.Equals(Path.GetExtension(destination), ".pdf", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a .pdf filename for the searchable copy.");
            await SaveVerifiedCopy("ocr-searchable", destination, new WorkerRequest { Page = page, Region = region }, cancellation);
        }

        internal Task<AutoTagReport> PreviewAutoTags(CancellationToken cancellation, AutoTagReviewPlan review = null)
        {
            if (Count > 0) throw new InvalidDataException("Save and reopen your draft before proposing new tags.");
            return WorkerWire.Request<AutoTagReport>("auto-tag-preview", new WorkerRequest { TagReview = review }, source, null, cancellation);
        }

        internal async Task<Bitmap> RenderAutoTagPage(int page, CancellationToken cancellation)
        {
            var frame = await WorkerWire.Data("auto-tag-page", new WorkerRequest { Page = page }, source, cancellation);
            return WireFrame.Decode(frame);
        }

        internal async Task<Tuple<TaggedPageOrder, Bitmap>> ReadTaggedOrderPage(int page, CancellationToken cancellation)
        {
            var request = Current();
            request.Page = page;
            var packet = await WorkerWire.Data("tagged-order-page", request, source, cancellation);
            using (var bytes = new MemoryStream(packet, false))
            using (var input = new BinaryReader(bytes))
            {
                int length = input.ReadInt32();
                if (length <= 0 || length > 1024 * 1024 || length >= bytes.Length - bytes.Position)
                    throw new InvalidDataException("Invalid tagged reading-order frame from the worker.");
                var order = WorkerWire.Deserialize<TaggedPageOrder>(WorkerWire.Text(input.ReadBytes(length)));
                if (order == null || order.Page != page + 1 || order.Regions == null || order.Regions.Length > 600 ||
                    order.Regions.Any(region => region == null || region.Number <= 0 || string.IsNullOrEmpty(region.Role)))
                    throw new InvalidDataException("Invalid tagged reading-order data from the worker.");
                return Tuple.Create(order, WireFrame.Decode(input.ReadBytes((int)(bytes.Length - bytes.Position))));
            }
        }

        internal Task SaveAutoTags(string destination, string approval, CancellationToken cancellation, AutoTagReviewPlan review = null)
        {
            if (Count > 0) throw new InvalidDataException("Save and reopen your draft before creating a tagged copy.");
            if (!string.Equals(Path.GetExtension(destination), ".pdf", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a .pdf filename for the tagged copy.");
            return SaveVerifiedCopy("auto-tag", destination, new WorkerRequest { Approval = approval, TagReview = review }, cancellation);
        }

        private async Task SaveVerifiedCopy(string operation, string destination, WorkerRequest request, CancellationToken cancellation)
        {
            if (File.Exists(destination)) throw new IOException("Choose a new PDF output filename.");
            var candidate = await WorkerWire.Data(operation, request, source, cancellation);
            cancellation.ThrowIfCancellationRequested();
            await VerifiedOutput.Publish(destination, candidate, verified =>
            {
                cancellation.ThrowIfCancellationRequested();
                return Task.FromResult(0);
            });
        }

        internal string RecognizedText(int page, TextArea original)
        {
            var edit = history.Take(position).LastOrDefault(item => item.Kind == "ocr-replace" && item.Page == page &&
                item.Number == original.Id);
            return edit == null ? original.Text : edit.Value;
        }

        internal async Task<Bitmap[]> Thumbnails(int firstPage, int count, CancellationToken cancellation)
        {
            var request = Current();
            request.Page = firstPage;
            request.Count = count;
            var packet = await WorkerWire.Data("thumbnails", request, source, cancellation);
            var snapshots = new List<Bitmap>();
            try
            {
                using (var bytes = new MemoryStream(packet, false))
                using (var input = new BinaryReader(bytes))
                {
                    int frames = input.ReadInt32();
                    if (frames < 1 || frames > count || frames > 12)
                        throw new InvalidDataException("Invalid thumbnail count from worker.");
                    for (int i = 0; i < frames; i++)
                    {
                        int length = input.ReadInt32();
                        if (length < 8 || length > 4 * 1024 * 1024 || length > bytes.Length - bytes.Position)
                            throw new InvalidDataException("Invalid thumbnail frame from worker.");
                        snapshots.Add(WireFrame.Decode(input.ReadBytes(length)));
                    }
                    if (bytes.Position != bytes.Length) throw new InvalidDataException("Unexpected thumbnail data.");
                    return snapshots.ToArray();
                }
            }
            catch
            {
                foreach (var snapshot in snapshots) snapshot.Dispose();
                throw;
            }
        }

        internal async Task<string> Text(string operation, CancellationToken cancellation, string format = null, int number = 0, int generation = 0, int page = 0)
        {
            var request = Current();
            request.Format = format;
            request.Number = number;
            request.Generation = generation;
            request.Page = page;
            return WorkerWire.Text(await WorkerWire.Data(operation, request, source, cancellation));
        }

        internal async Task<ReportData> Report(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var snapshot = Snapshot;
            var cached = cachedReport;
            if (cached != null && cached.Item1 == snapshot) return cached.Item2;
            var report = await WorkerWire.Request<ReportData>("report-data", Current(), source, null, cancellation);
            if (snapshot == Snapshot) cachedReport = Tuple.Create(snapshot, report);
            return report;
        }

        internal async Task<ProfileReview> ValidateProfile(string profile, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var snapshot = Snapshot;
            string key = DocumentAnalysis.RuleSetVersion + ":" + Cli.Fingerprint(WorkerWire.Bytes(profile));
            var cached = cachedProfile;
            if (cached != null && cached.Item1 == snapshot && cached.Item2 == key) return cached.Item3;
            var request = Current();
            request.Format = profile;
            var report = await WorkerWire.Request<ProfileReview>("validate-profile", request, source, null, cancellation);
            if (snapshot == Snapshot) cachedProfile = Tuple.Create(snapshot, key, report);
            return report;
        }

        internal Task<FindingDelta> CompareFindings(byte[] baseline, CancellationToken cancellation)
        {
            return WorkerWire.Request<FindingDelta>("compare-findings", Current(), source, baseline, cancellation);
        }

        internal Task<ObjectIndexPage> BrowseObjects(int page, CancellationToken cancellation)
        {
            var request = Current();
            request.Page = page;
            return WorkerWire.Request<ObjectIndexPage>("objects", request, source, null, cancellation);
        }

        internal Task<TableGrid> ReadTableGrid(int number, int generation, CancellationToken cancellation)
        {
            var request = Current();
            request.Number = number;
            request.Generation = generation;
            return WorkerWire.Request<TableGrid>("table-grid", request, source, null, cancellation);
        }

        internal Task<TableExportData> ExportTable(int number, int generation, CancellationToken cancellation)
        {
            var request = Current();
            request.Number = number;
            request.Generation = generation;
            return WorkerWire.Request<TableExportData>("export-table", request, source, null, cancellation);
        }

        internal Task<ParentTreePage> ReadParentTree(int page, CancellationToken cancellation)
        {
            var request = Current();
            request.Page = page;
            return WorkerWire.Request<ParentTreePage>("parent-tree", request, source, null, cancellation);
        }

        internal Task<FormOwnerReport> ReadFormOwners(int page, CancellationToken cancellation)
        {
            var request = Current();
            request.Page = page;
            return WorkerWire.Request<FormOwnerReport>("form-owners", request, source, null, cancellation);
        }

        internal Task<AnnotationOwnerReport> ReadAnnotationOwners(int page, CancellationToken cancellation)
        {
            var request = Current();
            request.Page = page;
            return WorkerWire.Request<AnnotationOwnerReport>("annotation-owners", request, source, null, cancellation);
        }

        internal Task<FormAccessibilityReport> ReadFormAccessibility(CancellationToken cancellation)
        {
            return WorkerWire.Request<FormAccessibilityReport>("form-accessibility", Current(), source, null, cancellation);
        }

        internal Task<AnnotationTabOrderReport> ReadAnnotationTabOrder(int page, string mode, CancellationToken cancellation)
        {
            var request = Current();
            request.Page = page;
            request.Format = mode;
            return WorkerWire.Request<AnnotationTabOrderReport>("annotation-order", request, source, null, cancellation);
        }

        internal Task<MarkedContentReport> ReadMarkedContent(int page, CancellationToken cancellation)
        {
            var request = Current();
            request.Page = page;
            return WorkerWire.Request<MarkedContentReport>("marked-content", request, source, null, cancellation);
        }

        internal Task<TagRoleMapReport> ReadTagRoleMap(int number, int generation, CancellationToken cancellation)
        {
            var request = Current();
            request.Number = number;
            request.Generation = generation;
            return WorkerWire.Request<TagRoleMapReport>("tag-role-map", request, source, null, cancellation);
        }

        internal Task<StructureAttributeReport> ReadTagAttributes(int number, int generation, CancellationToken cancellation)
        {
            var request = Current();
            request.Number = number;
            request.Generation = generation;
            return WorkerWire.Request<StructureAttributeReport>("tag-attributes", request, source, null, cancellation);
        }

        internal Task<AssociatedFileReport> ReadTagAssociatedFiles(int number, int generation, CancellationToken cancellation)
        {
            var request = Current();
            request.Number = number;
            request.Generation = generation;
            return WorkerWire.Request<AssociatedFileReport>("tag-associated-files", request, source, null, cancellation);
        }

        internal Task<OrphanTagReport> ReadOrphanTags(CancellationToken cancellation)
        {
            return WorkerWire.Request<OrphanTagReport>("orphan-tags", Current(), source, null, cancellation);
        }

        internal Task<ExportTextBlock[]> ExportText(int page, CancellationToken cancellation)
        {
            var request = Current();
            request.Page = page;
            return WorkerWire.Request<ExportTextBlock[]>("export-text", request, source, null, cancellation);
        }

        internal Task<SemanticPreviewData> ReadSemantics(CancellationToken cancellation)
        {
            return WorkerWire.Request<SemanticPreviewData>("semantic-preview", Current(), source, null, cancellation);
        }

        internal Task<SpeechPreviewData> ReadSpeechPreview(int page, CancellationToken cancellation)
        {
            var request = Current();
            request.Page = page;
            return WorkerWire.Request<SpeechPreviewData>("speech-preview", request, source, null, cancellation);
        }

        internal async Task Save(string destination, CancellationToken cancellation)
        {
            await Publish("export", Current(), source, destination, cancellation);
        }

        internal static async Task<Bitmap> RenderFile(byte[] bytes, CancellationToken cancellation)
        {
            return WireFrame.Decode(await WorkerWire.Data("render", new WorkerRequest { InitialView = true }, bytes, cancellation));
        }

        internal static async Task Repair(string sourcePath, string destination, CancellationToken cancellation)
        {
            if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a new destination separate from the source.");
            var source = await Task.Run(() => ClassicPdf.ReadFile(sourcePath), cancellation);
            await Publish("repair", new WorkerRequest(), source, destination, cancellation);
        }

        private static async Task Publish(string operation, WorkerRequest request, byte[] source, string path, CancellationToken cancellation)
        {
            if (File.Exists(path)) throw new IOException("Choose a new PDF output filename.");
            var candidate = await WorkerWire.Data(operation, request, source, cancellation);
            if (candidate.Length <= source.Length || !candidate.Take(source.Length).SequenceEqual(source))
                throw new InvalidDataException("The worker output does not preserve the original bytes.");
            cancellation.ThrowIfCancellationRequested();
            await VerifiedOutput.Publish(path, candidate, bytes =>
            {
                cancellation.ThrowIfCancellationRequested();
                return Task.FromResult(0);
            });
        }
    }
}
