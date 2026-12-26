using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pagivault.Windows
{
    internal sealed class TaggedOrderDialog : Form
    {
        private readonly SandboxDocument document;
        private readonly AutoTagPageCanvas canvas;
        private readonly ListBox list;
        private readonly NumericUpDown page;
        private readonly Label status;
        private readonly Button earlier, later;
        private TaggedOrderRegion[] regions = new TaggedOrderRegion[0];
        private CancellationTokenSource pendingRead;
        private bool editing;
        internal Task PageReady { get; private set; }
        internal Task EditReady { get; private set; }

        internal TaggedOrderDialog(SandboxDocument document, int initialPage)
        {
            this.document = document;
            Text = "Review tagged reading order";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(930, 640);
            MinimumSize = new Size(540, 390);
            MinimizeBox = false;
            PageReady = EditReady = Task.FromResult(0);
            page = new NumericUpDown { Minimum = 1, Maximum = document.Snapshot.PageCount,
                Value = initialPage + 1, Width = 76, AccessibleName = "Page number" };
            var navigation = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(8, 8, 8, 0) };
            navigation.Controls.Add(new Label { Text = "Page", AutoSize = true, Margin = new Padding(2, 6, 6, 2) });
            navigation.Controls.Add(page);
            status = new Label { AutoSize = true, Margin = new Padding(12, 6, 2, 2), AccessibleName = "Reading-order status" };
            navigation.Controls.Add(status);
            list = new ListBox { Dock = DockStyle.Left, Width = 300, IntegralHeight = false, HorizontalScrollbar = true,
                AccessibleName = "Tags in reading order" };
            canvas = new AutoTagPageCanvas { Dock = DockStyle.Fill, AccessibleName = "Rendered page and tagged reading order" };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(8, 6, 8, 0) };
            earlier = new Button { Text = "Move &earlier", AutoSize = true };
            later = new Button { Text = "Move &later", AutoSize = true };
            var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, AutoSize = true };
            actions.Controls.AddRange(new Control[] { earlier, later, close });
            Controls.Add(canvas);
            Controls.Add(new Splitter { Dock = DockStyle.Left, Width = 5, MinSize = 200, MinExtra = 220, TabStop = false });
            Controls.Add(list);
            Controls.Add(actions);
            Controls.Add(navigation);
            CancelButton = close;
            ActiveControl = list;
            Shown += (sender, args) => PageReady = LoadPage();
            page.ValueChanged += (sender, args) => PageReady = LoadPage();
            list.SelectedIndexChanged += (sender, args) => RefreshSelection();
            canvas.RegionSelected += index => list.SelectedIndex = index;
            canvas.RegionMoved += (from, to) => EditReady = MoveRegion(from, to);
            earlier.Click += (sender, args) => EditReady = MoveRegion(list.SelectedIndex, Adjacent(-1));
            later.Click += (sender, args) => EditReady = MoveRegion(list.SelectedIndex, Adjacent(1));
        }

        private async Task LoadPage(TaggedOrderRegion selection = null)
        {
            if (pendingRead != null) pendingRead.Cancel();
            var request = new CancellationTokenSource();
            pendingRead = request;
            int index = (int)page.Value - 1;
            regions = new TaggedOrderRegion[0];
            list.Items.Clear();
            RefreshSelection();
            canvas.SetPage(index + 1, null, "Rendering page " + (index + 1) + "\u2026");
            status.Text = "Reading page\u2026";
            try
            {
                var frame = await document.ReadTaggedOrderPage(index, request.Token);
                if (IsDisposed || request.IsCancellationRequested || pendingRead != request)
                {
                    frame.Item2.Dispose();
                    return;
                }
                regions = frame.Item1.Regions;
                canvas.SetPage(index + 1, frame.Item2, null);
                for (int i = 0; i < regions.Length; i++)
                {
                    var item = regions[i];
                    list.Items.Add((i + 1) + "  /" + item.Role + "  " + item.Number + " " + item.Generation + " R" +
                        (string.IsNullOrEmpty(item.Text) ? "" : "  " + item.Text) + (item.Bounds == null ? "  (position unavailable)" : ""));
                }
                if (selection != null)
                    list.SelectedIndex = Array.FindIndex(regions, item => item.Number == selection.Number && item.Generation == selection.Generation);
                status.Text = frame.Item1.Truncated ? "Showing the first 600 tags on this page." :
                    regions.Length == 0 ? "This page has no resolved tags to show." : "Move siblings here, then use Undo or Save As in the workbench.";
                RefreshSelection();
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!IsDisposed && pendingRead == request)
                {
                    canvas.SetPage(index + 1, null, "Page preview unavailable.");
                    status.Text = error.Message;
                }
            }
            finally
            {
                if (pendingRead == request) pendingRead = null;
                request.Dispose();
            }
        }

        private void RefreshSelection()
        {
            canvas.SetRegions(regions.Select(item => item.Bounds).ToArray(), list.SelectedIndex, !editing);
            earlier.Enabled = !editing && Adjacent(-1) >= 0;
            later.Enabled = !editing && Adjacent(1) >= 0;
        }

        private int Adjacent(int direction)
        {
            int selected = list.SelectedIndex;
            if (selected < 0 || selected >= regions.Length || regions[selected].MoveParent == null) return -1;
            for (int i = selected + direction; i >= 0 && i < regions.Length; i += direction)
                if (regions[i].MoveParent == regions[selected].MoveParent) return i;
            return -1;
        }

        private async Task MoveRegion(int from, int to)
        {
            if (editing || from < 0 || to < 0 || from == to || from >= regions.Length || to >= regions.Length) return;
            var source = regions[from];
            var target = regions[to];
            if (source.MoveParent == null || source.MoveParent != target.MoveParent)
            {
                status.Text = "Choose two tags in the same supported structure group.";
                return;
            }
            editing = true;
            page.Enabled = false;
            RefreshSelection();
            try
            {
                await document.Apply(new WorkerEdit { Kind = from < to ? "move-after" : "move-before", Number = source.Number,
                    Generation = source.Generation, TargetNumber = target.Number, TargetGeneration = target.Generation }, CancellationToken.None);
                PageReady = LoadPage(source);
                await PageReady;
            }
            catch (Exception error) { status.Text = error.Message; }
            finally
            {
                editing = false;
                page.Enabled = true;
                RefreshSelection();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (editing) e.Cancel = true;
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && pendingRead != null) pendingRead.Cancel();
            base.Dispose(disposing);
        }
    }
}
