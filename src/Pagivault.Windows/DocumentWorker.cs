using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Pagivault.Windows
{
    internal static class DocumentWorker
    {
        private const int HeaderLimit = 2 * 1024 * 1024;
        internal const int ReplyLimit = 96 * 1024 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal static async Task<byte[]> Call(string operation, string arguments, byte[] source, byte[] other,
            CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            using (var worker = SandboxProcess.Start())
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                var send = Task.Run(() =>
                {
                    using (var writer = new BinaryWriter(worker.Input, Utf8, true))
                    {
                        WritePart(writer, Utf8.GetBytes(operation), 64);
                        WritePart(writer, Utf8.GetBytes(arguments ?? ""), HeaderLimit);
                        WritePart(writer, source ?? new byte[0], ClassicPdf.InputLimit);
                        WritePart(writer, other ?? new byte[0], ClassicPdf.InputLimit);
                        writer.Flush();
                    }
                });
                var receive = Task.Run(() =>
                {
                    using (var reader = new BinaryReader(worker.Output, Utf8, true))
                    {
                        int status = reader.ReadInt32();
                        var bytes = ReadPart(reader, status == 0 ? ReplyLimit : 16384);
                        if (status != 0) throw new InvalidDataException(Utf8.GetString(bytes));
                        return bytes;
                    }
                });
                var completed = Task.WhenAll(send, receive);
                var cancelled = Task.Delay(Timeout.Infinite, timeout.Token);
                if (await Task.WhenAny(completed, cancelled).ConfigureAwait(false) != completed)
                {
                    worker.Abort();
                    try { await completed.ConfigureAwait(false); } catch (IOException) { } catch (InvalidDataException) { }
                    cancellation.ThrowIfCancellationRequested();
                    throw new TimeoutException("The isolated PDF worker exceeded its 60-second deadline.");
                }
                try { await completed.ConfigureAwait(false); }
                catch (EndOfStreamException) { throw new IOException("The isolated PDF worker exited before sending a complete result."); }
                return await receive.ConfigureAwait(false);
            }
        }

        internal static int RunChild()
        {
            if (!IsIsolated()) return 3;
            using (var reader = new BinaryReader(Console.OpenStandardInput(), Utf8))
            using (var writer = new BinaryWriter(Console.OpenStandardOutput(), Utf8))
            {
                try
                {
                    string operation = Utf8.GetString(ReadPart(reader, 64));
                    string arguments = Utf8.GetString(ReadPart(reader, HeaderLimit));
                    var source = ReadPart(reader, ClassicPdf.InputLimit);
                    var other = ReadPart(reader, ClassicPdf.InputLimit);
                    var answer = Execute(operation, arguments, source, other).GetAwaiter().GetResult();
                    writer.Write(0);
                    WritePart(writer, answer, ReplyLimit);
                    writer.Flush();
                    return 0;
                }
                catch (Exception error)
                {
                    writer.Write(1);
                    string message = (error is InvalidDataException || error is IOException || error is ArgumentException)
                        ? error.Message : "PDF processing failed in the isolated worker (" + error.GetType().Name + ", 0x" + error.HResult.ToString("X8") + ").";
                    WritePart(writer, Utf8.GetBytes(message.Length > 2000 ? message.Substring(0, 2000) : message), 16384);
                    writer.Flush();
                    return 1;
                }
            }
        }

        private static async Task<byte[]> Execute(string operation, string arguments, byte[] source, byte[] other)
        {
            if (operation == "probe-wait" && source.Length == 0 && other.Length == 0)
            {
                await Task.Delay(8000);
                return Utf8.GetBytes("Worker was not cancelled.");
            }
            if (operation == "probe" || operation == "probe-loopback")
            {
                if (operation == "probe-loopback")
                {
                    int port;
                    if (source.Length != 0 || other.Length != 0 || !int.TryParse(arguments, out port) || port < 1 || port > 65535)
                        throw new InvalidDataException("Invalid isolation network probe.");
                    bool connected = false;
                    using (var client = new TcpClient(AddressFamily.InterNetwork))
                    {
                        var connect = client.ConnectAsync(IPAddress.Loopback, port);
                        if (await Task.WhenAny(connect, Task.Delay(1500)) == connect)
                        {
                            try { await connect; connected = true; }
                            catch (SocketException) { }
                        }
                    }
                    return Utf8.GetBytes(connected ? "AppContainer: loopback reachable" : "AppContainer: loopback denied");
                }
                if (source.Length != 0 || other.Length != 0 || !Path.IsPathRooted(arguments))
                    throw new InvalidDataException("Invalid isolation probe.");
                bool denied;
                try { using (File.OpenRead(arguments)) { } denied = false; }
                catch (UnauthorizedAccessException) { denied = true; }
                return Utf8.GetBytes(denied ? "AppContainer: ambient file denied" : "AppContainer: ambient file accessible");
            }
            var request = WorkerWire.Deserialize<WorkerRequest>(arguments) ?? new WorkerRequest();
            if (operation == "image-info") return WorkerWire.Json(ImageResolution.Inspect(source));
            if (operation == "repair") return await PdfRepair.RepairedBytes(source);
            if (operation == "diagnose") return WorkerWire.Json(Cli.Diagnose(source));
            if (operation == "stress-parser") return WorkerWire.Json(ProductionChecks.Stress(source));
            if (operation == "auto-tag-preview" || operation == "auto-tag")
            {
                var proposal = new AutoTag(new ClassicPdf(source));
                if (operation == "auto-tag-preview") return WorkerWire.Json(proposal.Review(request.TagReview));
                return await proposal.Build(request.Approval, request.TagReview);
            }
            if (operation == "auto-tag-page")
                using (var renderer = await WindowsRenderer.Open(source))
                {
                    if (renderer.PasswordProtected || request.Page < 0 || request.Page >= renderer.PageCount)
                        throw new InvalidDataException("Choose an existing page in an unencrypted PDF for review.");
                    double zoom = renderer.ZoomForRaster(request.Page, 2, 1440, 1600000);
                    using (var raster = await renderer.Render(request.Page, zoom))
                        return WireFrame.Encode(raster);
                }
            if (operation == "ocr-text")
                using (var renderer = await WindowsRenderer.Open(source))
                {
                    if (renderer.PasswordProtected || request.Page < 0 || request.Page >= renderer.PageCount)
                        throw new InvalidDataException("Choose an existing page in an unencrypted PDF for OCR.");
                    return WorkerWire.Json(await ScannedText.Recognize(renderer, request.Page, region: request.Region));
                }
            if (operation == "ocr-copy")
                using (var renderer = await WindowsRenderer.Open(source))
                {
                    if (renderer.PasswordProtected) throw new InvalidDataException("Create OCR copies from unencrypted PDFs.");
                    return await OcrCopy.Build(renderer);
                }
            if (operation == "ocr-searchable")
            {
                var scan = new ClassicPdf(source);
                using (var renderer = await WindowsRenderer.Open(source))
                    return await OcrCopy.Searchable(scan, renderer, request.Page, request.Region);
            }
            bool viewing = operation == "display" || operation == "thumbnails" || operation == "render" ||
                operation == "sample-page-region" || operation == "tagged-order-page";
            ClassicPdf original = null;
            string inspectionError = null;
            try { original = new ClassicPdf(source); }
            catch (InvalidDataException error)
            {
                if ((!viewing && operation != "snapshot") || (request.Edits != null && request.Edits.Length != 0) ||
                    !HasPdfHeader(source)) throw;
                inspectionError = error.Message;
            }
            var journal = original == null ? null : Prepare(original, request.Edits);
            if (viewing || operation == "export" || original == null)
            {
                bool saving = operation == "export";
                var renderingSource = !saving && journal != null && journal.HasVisualEdits ? journal.Preview().Source : source;
                using (var renderer = await OpenForViewing(renderingSource, inspectionError))
                {
                    if (original != null && renderer.PageCount != original.Pages.Count)
                        throw new InvalidDataException("Parser and renderer disagree on page count.");
                    if (original == null && operation == "snapshot")
                        return WorkerWire.Json(new DocumentSnapshot {
                            PageCount = renderer.PageCount, InspectionError = inspectionError, Tags = new TagSnapshot[0] });
                    if (saving) return await journal.VerifiedBytes(renderer);
                    if (operation == "thumbnails") return await Thumbnails(renderer, request);
                    if (request.Page < 0 || request.Page >= renderer.PageCount)
                        throw new InvalidDataException("Choose an existing page.");
                    if (operation == "sample-page-region")
                        return WorkerWire.Json(await ScannedText.SamplePaper(renderer, request.Page, request.Region));
                    if (operation == "tagged-order-page")
                    {
                        if (journal == null) throw new InvalidDataException("The tagged reading-order preview requires an inspectable document.");
                        var order = TaggedPageOrder.Read(journal.Preview(), request.Page);
                        var scale = renderer.ZoomForRaster(request.Page, 2, 1440, 1600000);
                        using (var bitmap = await renderer.Render(request.Page, scale))
                            return DisplayPacket(WorkerWire.Json(order), WireFrame.Encode(bitmap), 1024 * 1024);
                    }
                    if (operation == "display" && request.CheckVisualDraft && journal != null)
                    {
                        var bounds = journal.VisualBounds(request.Page);
                        if (bounds.Length > 0)
                            using (var previous = await WindowsRenderer.Open(source))
                            using (var before = await previous.Render(request.Page, 1))
                            using (var after = await renderer.Render(request.Page, 1))
                                PageMarkup.VerifyRaster(before, after, bounds);
                    }
                    double zoom = request.InitialView ? renderer.InitialZoom(request.Page) : request.Zoom;
                    using (var page = await renderer.Render(request.Page, zoom))
                    {
                        switch (request.Rotation)
                        {
                            case 0: break;
                            case 90: page.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                            case 180: page.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                            case 270: page.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
                            default: throw new InvalidDataException("Invalid page rotation.");
                        }
                        var frame = WireFrame.Encode(page);
                        if (operation == "render") return frame;
                        request.Width = page.Width;
                        request.Height = page.Height;
                        var regions = WorkerWire.Json(new DisplayOverlays {
                            Zoom = zoom,
                            Tags = original == null ? new RegionSnapshot[0] : Regions(original, request),
                            Text = journal == null ? new TextArea[0] : TextAreas(journal, request) });
                        return DisplayPacket(regions, frame);
                    }
                }
            }
            var current = journal.Preview();
            switch (operation)
            {
                case "export-text": return WorkerWire.Json(DocumentExport.Extract(current, request.Page));
                case "chapters": return WorkerWire.Json(new PdfChapters(current).Rows);
                case "pdf-image-dpi": return WorkerWire.Json(PdfImageDpi.Inspect(current, request.Page));
                case "pdf-document-image-dpi": return WorkerWire.Json(PdfImageDpi.InspectDocument(current));
                case "semantic-preview": return WorkerWire.Json(SemanticPreview.Build(current));
                case "speech-preview": return WorkerWire.Json(SemanticPreview.Speech(current, request.Page));
                case "tagged-order-regions": return WorkerWire.Json(TaggedPageOrder.Read(current, request.Page));
                case "compare-reading-order": return WorkerWire.Json(ReadingOrderComparison.Read(current, request.Page));
                case "document-reading-order": return WorkerWire.Json(DocumentOrderReader.Read(current));
                case "snapshot": return WorkerWire.Json(Snapshot(current));
                case "object": return WorkerWire.Bytes(Snippet(current.Raw(current.Resolve(ClassicPdf.Reference(request.Number, request.Generation))), 16000));
                case "objects": return WorkerWire.Json(current.BrowseObjects(request.Page));
                case "object-json": return WorkerWire.Json(current.DescribeObject(ClassicPdf.Reference(request.Number, request.Generation)));
                case "table-grid": return WorkerWire.Json(TableGrid.Read(current, ClassicPdf.Reference(request.Number, request.Generation)));
                case "export-table": return WorkerWire.Json(TableExport.Read(current, ClassicPdf.Reference(request.Number, request.Generation)));
                case "parent-tree": return WorkerWire.Json(current.InspectParentTree(request.Page));
                case "form-owners": return WorkerWire.Json(current.InspectFormOwners(request.Page));
                case "annotation-owners": return WorkerWire.Json(current.InspectAnnotationOwners(request.Page));
                case "form-accessibility": return WorkerWire.Json(current.InspectFormAccessibility());
                case "annotation-order": return WorkerWire.Json(current.InspectAnnotationTabOrder(request.Page, request.Format));
                case "marked-content": return WorkerWire.Json(MarkedContentAudit.Inspect(current, request.Page));
                case "orphan-tags": return WorkerWire.Json(DocumentAnalysis.FindOrphanTags(current));
                case "tag-role-map": return WorkerWire.Json(TagRoleMaps.Inspect(current,
                    ClassicPdf.Reference(request.Number, request.Generation)));
                case "tag-attributes": return WorkerWire.Json(StructureAttributes.Inspect(current,
                    ClassicPdf.Reference(request.Number, request.Generation)));
                case "tag-associated-files": return WorkerWire.Json(AssociatedFiles.InspectTag(current,
                    ClassicPdf.Reference(request.Number, request.Generation)));
                case "find-tag-type": return WorkerWire.Json(DocumentAnalysis.FindTagType(current, request.Format));
                case "findings": return WorkerWire.Bytes(DocumentAnalysis.RenderFindings(DocumentAnalysis.Validate(current)));
                case "search-text": return WorkerWire.Bytes(SearchText(current, request.Format, request.Page));
                case "report-data": return WorkerWire.Json(new ReportData {
                    Pages = current.Pages.Count, Findings = DocumentAnalysis.Validate(current).ToArray() });
                case "privacy-text":
                    return WorkerWire.Bytes("Privacy inspection\r\n" + PrivacyInspection.Scope + "\r\n\r\n" +
                        string.Join("\r\n\r\n", PrivacyInspection.Scan(current).Select(item =>
                            item.Type + "  " + item.Object + "  " + item.Entry + "\r\n" + item.Description)));
                case "suggestions-text":
                    return WorkerWire.Bytes("Local suggestions\r\n" + LocalSuggestions.Scope + "\r\n\r\n" +
                        string.Join("\r\n\r\n", LocalSuggestions.Analyze(current).Select(item =>
                            item.Kind + "  " + item.Object + "\r\n" + item.Recommendation +
                            (item.EvidenceObject == null ? "" : "\r\nEvidence " + item.EvidenceObject + ": " + item.EvidenceText) +
                            (item.ModelScore.HasValue ? string.Format("\r\nClassifier score {0:P0}", item.ModelScore.Value) : ""))));
                case "inspect": return WorkerWire.Json(Cli.Overview(current));
                case "structure": return WorkerWire.Json(current.Tags.Select(Cli.Structure).ToArray());
                case "validate": return WorkerWire.Json(Cli.Validation(current));
                case "validate-profile": return WorkerWire.Json(ReviewProfile.Parse(request.Format).Evaluate(current));
                case "batch-row":
                    var findings = DocumentAnalysis.Validate(current);
                    return WorkerWire.Json(new BatchSummary {
                        Review = findings.Count(row => row.Level == "Review"), Manual = findings.Count(row => row.Level == "Manual"),
                        Rules = findings.Select(row => row.Rule).Distinct().ToArray() });
                case "privacy": return WorkerWire.Json(Cli.Privacy(current));
                case "suggest":
                    return WorkerWire.Json(new { scope = LocalSuggestions.Scope, suggestions = LocalSuggestions.Analyze(current) });
                case "diff": return WorkerWire.Json(await Cli.Compare(current, new ClassicPdf(other), request.Visual));
                case "compare-findings": return WorkerWire.Json(DocumentAnalysis.CompareFindings(new ClassicPdf(other), current));
                default: throw new InvalidDataException("Unknown PDF worker operation.");
            }
        }

        private static bool HasPdfHeader(byte[] source)
        {
            return source.Length >= 30 && PdfSyntax.Bytes.GetString(source, 0, Math.Min(1024, source.Length))
                .IndexOf("%PDF-", StringComparison.Ordinal) >= 0;
        }

        private static async Task<WindowsRenderer> OpenForViewing(byte[] source, string inspectionError)
        {
            if (inspectionError == null) return await WindowsRenderer.Open(source);
            WindowsRenderer renderer;
            try { renderer = await WindowsRenderer.Open(source); }
            catch (Exception error)
            {
                if (!(error is System.Runtime.InteropServices.COMException || error is ArgumentException ||
                    error is UnauthorizedAccessException || error is IOException)) throw;
                throw new InvalidDataException("Windows could not render this PDF. Inspection reported: " + inspectionError, error);
            }
            if (renderer.PageCount > 0 && !renderer.PasswordProtected) return renderer;
            renderer.Dispose();
            throw new InvalidDataException("Password-protected PDFs and PDFs with no readable pages cannot be opened.");
        }

        private static byte[] DisplayPacket(byte[] overlays, byte[] frame, int limit = 262144)
        {
            using (var output = new MemoryStream())
            using (var writer = new BinaryWriter(output, Utf8, true))
            {
                WritePart(writer, overlays, limit);
                writer.Write(frame);
                writer.Flush();
                return output.ToArray();
            }
        }

        private static async Task<byte[]> Thumbnails(WindowsRenderer renderer, WorkerRequest request)
        {
            if (request.Page < 0 || request.Page >= renderer.PageCount || request.Count < 1 || request.Count > 12)
                throw new InvalidDataException("Invalid thumbnail page range.");
            using (var packet = new MemoryStream())
            using (var output = new BinaryWriter(packet, Utf8, true))
            {
                int count = Math.Min(renderer.PageCount - request.Page, request.Count);
                output.Write(count);
                for (int index = request.Page; index < request.Page + count; index++)
                {
                    using (var bitmap = await renderer.Render(index, 0.2))
                        WritePart(output, WireFrame.Encode(bitmap), 4 * 1024 * 1024);
                }
                output.Flush();
                return packet.ToArray();
            }
        }

        private static PdfEdits Prepare(ClassicPdf original, WorkerEdit[] changes)
        {
            var journal = new PdfEdits(original);
            if (changes == null || changes.Length == 0) return journal;
            if (changes.Length > 250) throw new InvalidDataException("Worker edit history exceeds its budget.");
            var tags = PdfEdits.Flatten(original.Tags).ToDictionary(tag => tag.Reference.Number);
            var scanEdits = changes.Where(item => item != null && item.Kind == "ocr-replace")
                .GroupBy(item => Tuple.Create(item.Page, item.Number)).ToDictionary(group => group.Key, group => group.Last());
            foreach (var change in changes)
            {
                if (change == null) throw new InvalidDataException("Invalid worker edit.");
                if (change.Kind == "add-chapter")
                {
                    journal.AddChapter(change.Page, change.Value);
                    continue;
                }
                if (change.Kind == "language")
                {
                    journal.Language(change.Value);
                    continue;
                }
                if (change.Kind == "set-tab-order")
                {
                    journal.SetAnnotationTabOrder(change.Page, change.Value);
                    continue;
                }
                if (change.Kind == "move-annotation-tab")
                {
                    if (change.Value != "before" && change.Value != "after") throw new InvalidDataException("Choose before or after.");
                    journal.MoveAnnotationTabOrder(change.Page, ClassicPdf.Reference(change.Number, change.Generation),
                        ClassicPdf.Reference(change.TargetNumber, change.TargetGeneration), change.Value == "after");
                    continue;
                }
                if (change.Kind == "box" || change.Kind == "note" || change.Kind == "region-replace")
                {
                    journal.AddMarkup(change);
                    continue;
                }
                if (change.Kind == "ocr-replace")
                {
                    if (change.Number < 1 || change.Number > 320) throw new InvalidDataException("Choose a recognized text region.");
                    if (ReferenceEquals(scanEdits[Tuple.Create(change.Page, change.Number)], change)) journal.AddMarkup(change);
                    continue;
                }
                if (change.Kind == "replace-text")
                {
                    journal.ReplacePageText(change);
                    continue;
                }
                if (change.Kind == "replace-tag-roles")
                {
                    journal.ReplaceTagRoles(change.FromRole, change.Value);
                    continue;
                }
                if (change.Kind == "split-section" || change.Kind == "merge-sections")
                {
                    var first = ClassicPdf.Reference(change.Number, change.Generation);
                    var second = ClassicPdf.Reference(change.TargetNumber, change.TargetGeneration);
                    if (change.Kind == "split-section") journal.SplitSection(first, second);
                    else journal.MergeSections(first, second);
                    continue;
                }
                if (change.Kind == "heading-batch")
                {
                    foreach (var reference in ClassicPdf.ParseReferences(change.Value, 100))
                    {
                        PdfTag heading;
                        if (!tags.TryGetValue(reference.Number, out heading) || !ClassicPdf.Same(heading.Reference, reference))
                            throw new InvalidDataException("A heading selection refers to an unresolved tag.");
                        journal.HeadingLevel(heading, change.Step);
                    }
                    continue;
                }
                PdfTag tag;
                if (!tags.TryGetValue(change.Number, out tag) || tag.Reference.Generation != change.Generation)
                    throw new InvalidDataException("Worker edit refers to an unresolved tag.");
                switch (change.Kind)
                {
                    case "alt": journal.FigureAlt(tag, change.Value); break;
                    case "actual": journal.ActualText(tag, change.Value); break;
                    case "heading-level": journal.HeadingLevel(tag, change.Step); break;
                    case "set-tag-role": journal.ChangeTagRole(tag, change.Value); break;
                    case "header-scope": journal.HeaderScope(tag, change.Value); break;
                    case "cell-span": journal.CellSpan(tag, change.RowSpan, change.ColSpan); break;
                    case "cell-headers": journal.CellHeaders(tag, change.Value); break;
                    case "repair-parent-owner": journal.RepairParentOwner(tag); break;
                    case "repair-annotation-owner": journal.RepairAnnotationOwner(tag,
                        change.TargetNumber == 0 ? null : ClassicPdf.Reference(change.TargetNumber, change.TargetGeneration)); break;
                    case "repair-widget-association": journal.RepairWidgetAssociation(tag, ClassicPdf.Reference(change.TargetNumber, change.TargetGeneration)); break;
                    case "associate-link-annotation": case "move-link-annotation":
                        journal.BindLinkAnnotation(tag.Reference, ClassicPdf.Reference(change.TargetNumber, change.TargetGeneration),
                            change.Kind == "move-link-annotation"); break;
                    case "set-link-alt":
                        journal.EditLinkDescription(tag.Reference, null, change.Value); break;
                    case "set-link-description":
                        journal.EditLinkDescription(tag.Reference, ClassicPdf.Reference(change.TargetNumber, change.TargetGeneration), change.Value); break;
                    case "repair-form-owner": journal.RepairFormOwner(tag,
                        change.TargetNumber == 0 ? null : ClassicPdf.Reference(change.TargetNumber, change.TargetGeneration), change.Mcid); break;
                    case "reparent-leaf": journal.ReparentTag(tag, ClassicPdf.Reference(change.TargetNumber, change.TargetGeneration)); break;
                    case "wrap-leaf": journal.WrapLeaf(tag, change.Value); break;
                    case "unwrap-container": journal.UnwrapContainer(tag); break;
                    case "remove-empty-container": journal.RemoveEmptyContainer(tag); break;
                    case "move": journal.Move(tag, change.Step); break;
                    case "move-before": case "move-after":
                        journal.MoveRelative(tag, ClassicPdf.Reference(change.TargetNumber, change.TargetGeneration), change.Kind == "move-after");
                        break;
                    default: throw new InvalidDataException("Unknown PDF worker edit.");
                }
            }
            return journal;
        }

        private static DocumentSnapshot Snapshot(ClassicPdf document)
        {
            return new DocumentSnapshot
            {
                Title = Snippet(DocumentAnalysis.Title(document), 4000),
                Language = Snippet(DocumentAnalysis.Text(document.Catalog.Get("Lang")), 200),
                Version = document.Version, PageCount = document.Pages.Count,
                Catalog = Snippet(document.Raw(document.Catalog), 16000),
                Tags = document.Tags.Select(tag => Tag(document, tag)).ToArray()
            };
        }

        private static TagSnapshot Tag(ClassicPdf document, PdfTag tag)
        {
            return new TagSnapshot
            {
                Number = tag.Reference.Number, Generation = tag.Reference.Generation,
                Type = tag.Dictionary.Get("S").Text, Role = tag.Role, Page = tag.Page, Mcid = tag.Mcid,
                FormStream = tag.FormStream == null ? null : DocumentAnalysis.ObjectLabel(tag.FormStream),
                FormMcid = tag.FormStream == null ? (int?)null : tag.FormMcid,
                Alt = Snippet(tag.Role == "Link" ? document.ReadLinkDescription(tag.Dictionary.Get("Alt")) :
                    DocumentAnalysis.Text(tag.Dictionary.Get("Alt")), 4096),
                ActualText = Snippet(DocumentAnalysis.Text(tag.Dictionary.Get("ActualText")), 4096),
                Dictionary = Snippet(document.Raw(tag.Dictionary), 3000),
                TableDetails = DocumentAnalysis.TableDetails(document, tag),
                HeaderScope = DocumentAnalysis.HeaderScope(document, tag),
                RowSpan = DocumentAnalysis.ReadTableSpan(document, tag, "RowSpan"),
                ColSpan = DocumentAnalysis.ReadTableSpan(document, tag, "ColSpan"),
                Children = tag.Children.Select(child => Tag(document, child)).ToArray()
            };
        }

        private static string Snippet(string text, int limit)
        {
            return text == null || text.Length <= limit ? text : text.Substring(0, limit) + " …";
        }

        private static string SearchText(ClassicPdf document, string term, int currentPage)
        {
            if (string.IsNullOrWhiteSpace(term) || term.Length > 200)
                throw new InvalidDataException("Enter a search term of at most 200 characters.");
            if (document.StructureRootReference == null)
            {
                var untagged = new StringBuilder("Matches in supported page text (current page and up to 63 others)\r\n\r\n");
                var order = new[] { currentPage }.Concat(Enumerable.Range(0, Math.Min(64, document.Pages.Count)));
                bool matched = false;
                foreach (int page in order.Where(page => page >= 0 && page < document.Pages.Count).Distinct().Take(64))
                {
                    string text = MarkedText.ReadUntaggedPage(document, page);
                    if (text == null) continue;
                    int start = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                    if (start < 0) continue;
                    matched = true;
                    untagged.Append("Page ").Append(page + 1).AppendLine();
                    AppendSearchMatch(untagged, text, start);
                }
                if (!matched) untagged.AppendLine("No matches in the supported text.");
                return untagged.ToString();
            }
            var pages = new Dictionary<int, IDictionary<int, string>>();
            var result = new StringBuilder("Matches in supported page-scoped tagged text (first 64 referenced pages)\r\n\r\n");
            int hits = 0;
            foreach (var tag in PdfEdits.Flatten(document.Tags).Where(tag => tag.Page >= 0 && tag.Mcid >= 0))
            {
                IDictionary<int, string> content;
                if (!pages.TryGetValue(tag.Page, out content))
                {
                    if (pages.Count >= 64) continue;
                    content = MarkedText.Read(document, tag.Page);
                    pages.Add(tag.Page, content);
                }
                string text;
                if (!content.TryGetValue(tag.Mcid, out text)) continue;
                int start = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                if (start < 0) continue;
                result.Append("Page ").Append(tag.Page + 1).Append(" · ").AppendLine(DocumentAnalysis.ObjectLabel(tag.Reference));
                AppendSearchMatch(result, text, start);
                if (++hits >= 250) { result.AppendLine("Stopped at the 250-match reporting limit."); break; }
            }
            if (hits == 0) result.AppendLine("No matches in the supported text.");
            return result.ToString();
        }

        private static void AppendSearchMatch(StringBuilder result, string text, int start)
        {
            int clipped = Math.Max(0, start - 50);
            result.AppendLine(text.Substring(clipped, Math.Min(text.Length - clipped, 350))).AppendLine();
        }

        private static RegionSnapshot[] Regions(ClassicPdf pdf, WorkerRequest request)
        {
            bool sideways = request.Rotation == 90 || request.Rotation == 270;
            var size = sideways ? new Size(request.Height, request.Width) : new Size(request.Width, request.Height);
            if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 16000000)
                throw new InvalidDataException("Invalid overlay viewport.");
            var output = new List<RegionSnapshot>();
            foreach (var tag in PdfEdits.Flatten(pdf.Tags).Where(tag => tag.Page == request.Page && tag.Mcid >= 0).Take(160))
            {
                var result = PageMapping.Find(pdf, tag, size);
                if (!result.HasValue) continue;
                var rect = RotateRegion(result.Value, size, request);
                if (rect.Width <= 0 || rect.Height <= 0) continue;
                output.Add(new RegionSnapshot { Number = tag.Reference.Number, Generation = tag.Reference.Generation,
                    X = rect.X, Y = rect.Y, Width = rect.Width, Height = rect.Height });
            }
            return output.ToArray();
        }

        private static TextArea[] TextAreas(PdfEdits journal, WorkerRequest request)
        {
            bool sideways = request.Rotation == 90 || request.Rotation == 270;
            var size = sideways ? new Size(request.Height, request.Width) : new Size(request.Width, request.Height);
            var areas = journal.TextAreas(request.Page);
            foreach (var area in areas)
            {
                var bounds = RotateRegion(new RectangleF(area.X * size.Width, area.Y * size.Height,
                    area.Width * size.Width, area.Height * size.Height), size, request);
                area.X = bounds.X; area.Y = bounds.Y; area.Width = bounds.Width; area.Height = bounds.Height;
            }
            return areas.Where(area => area.Width > 0 && area.Height > 0).ToArray();
        }

        private static RectangleF RotateRegion(RectangleF rect, Size size, WorkerRequest request)
        {
            switch (request.Rotation)
            {
                case 0: break;
                case 90: rect = new RectangleF(size.Height - rect.Bottom, rect.Left, rect.Height, rect.Width); break;
                case 180: rect = new RectangleF(size.Width - rect.Right, size.Height - rect.Bottom, rect.Width, rect.Height); break;
                case 270: rect = new RectangleF(rect.Top, size.Width - rect.Right, rect.Height, rect.Width); break;
                default: throw new InvalidDataException("Invalid overlay rotation.");
            }
            return RectangleF.Intersect(new RectangleF(0, 0, request.Width, request.Height), rect);
        }

        private static byte[] ReadPart(BinaryReader reader, int limit)
        {
            int length = reader.ReadInt32();
            if (length < 0 || length > limit) throw new InvalidDataException("Worker message exceeds its protocol limit.");
            var bytes = reader.ReadBytes(length);
            if (bytes.Length != length) throw new EndOfStreamException("Incomplete worker message.");
            return bytes;
        }

        private static void WritePart(BinaryWriter writer, byte[] bytes, int limit)
        {
            if (bytes.Length > limit) throw new InvalidDataException("Worker message exceeds its protocol limit.");
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }

        private static bool IsIsolated()
        {
            SafeFileHandle token;
            if (!OpenProcessToken(GetCurrentProcess(), 8, out token)) throw new Win32Exception(Marshal.GetLastWin32Error());
            using (token)
            {
                int isAppContainer, needed;
                if (!GetTokenInformation(token, 29, out isAppContainer, sizeof(int), out needed))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                bool inJob;
                if (!IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out inJob))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if (isAppContainer == 0 || !inJob) return false;
                int bytes;
                GetTokenInformationBuffer(token, 30, IntPtr.Zero, 0, out bytes);
                if (bytes < sizeof(int) || bytes > 65536) throw new InvalidDataException("Could not inspect AppContainer capabilities.");
                var buffer = Marshal.AllocHGlobal(bytes);
                try
                {
                    if (!GetTokenInformationBuffer(token, 30, buffer, bytes, out needed))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    return Marshal.ReadInt32(buffer) == 0;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }

        internal static async Task Probe()
        {
            var path = Path.Combine(Path.GetTempPath(), "Pagivault-private-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var sentinel = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    sentinel.WriteByte(42);
                string message = Utf8.GetString(await Call("probe", path, null, null, CancellationToken.None));
                if (message != "AppContainer: ambient file denied") throw new InvalidDataException(message);
                var listener = new TcpListener(IPAddress.Loopback, 0);
                try
                {
                    listener.Start();
                    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                    var network = Utf8.GetString(await Call("probe-loopback", port.ToString(), null, null, CancellationToken.None));
                    if (network != "AppContainer: loopback denied") throw new InvalidDataException(network);
                }
                finally { listener.Stop(); }
                using (var bitmap = await SandboxDocument.RenderFile(Feasibility.Fixture(), CancellationToken.None))
                    if (bitmap.Width != 400 || bitmap.Height != 480)
                        throw new InvalidDataException("The isolated renderer did not return the expected raster.");
                Console.WriteLine(message + "; loopback denied; isolated WinRT PDF rendering passed.");
            }
            finally { File.Delete(path); }
        }

        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeFileHandle handle);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(SafeFileHandle token, int type, out int data, int size, out int needed);
        [DllImport("advapi32.dll", EntryPoint = "GetTokenInformation", SetLastError = true)]
        private static extern bool GetTokenInformationBuffer(SafeFileHandle token, int type, IntPtr data, int size, out int needed);
    }
}
