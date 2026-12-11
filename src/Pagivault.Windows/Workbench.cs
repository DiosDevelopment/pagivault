using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pagivault.Windows
{
    internal sealed class Workbench : Form
    {
        private sealed class TabState
        {
            internal string File;
            internal SandboxDocument Document;
            internal int Page, Rotation;
            internal double Zoom;
            internal TagSnapshot Selection;
            internal bool EditingPageText;
            internal bool EditingScan;
            internal bool OcrOnly;
        }

        private readonly TreeView tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.None,
            ShowLines = false, FullRowSelect = true, DrawMode = TreeViewDrawMode.OwnerDrawAll, ItemHeight = 27 };
        private readonly WorkspaceCanvas viewport = new WorkspaceCanvas { Dock = DockStyle.Fill, AutoScroll = true };
        private readonly PageView pageView = new PageView { Location = new Point(16, 16) };
        private readonly TextBox details = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical, WordWrap = true,
            AccessibleName = "PDF inspection details" };
        private readonly TextBox query = new TextBox { Width = 75, AccessibleName = "PDF object number" };
        private readonly ToolStripStatusLabel status = new ToolStripStatusLabel("Open a PDF document.");
        private readonly ToolStripStatusLabel documentState = new ToolStripStatusLabel();
        private readonly ToolStripLabel position = new ToolStripLabel();
        private readonly ToolStrip tools = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(12, 5, 12, 5) };
        private readonly ToolStrip viewerTools = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(8, 4, 8, 4) };
        private readonly MenuStrip menu = new MenuStrip();
        private readonly DocumentTabs tabs = new DocumentTabs { Dock = DockStyle.Top, Height = 37, AccessibleName = "Open documents", Visible = false };
        private readonly ToolStripMenuItem recentMenu = new ToolStripMenuItem("Recent documents");
        private readonly Label structureInfo = new Label();
        private readonly Label inspectorInfo = new Label();
        private readonly FlowLayoutPanel inspectorTools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 41, WrapContents = false, Tag = "pane" };
        private readonly DocumentMark brand = new DocumentMark { Dock = DockStyle.Left, Width = 34 };
        private readonly Icon windowIcon = DocumentMark.CreateWindowIcon();
        private readonly DocumentMark emptyMark = new DocumentMark { Size = new Size(60, 60) };
        private readonly Panel welcome = new Panel { Size = new Size(350, 203) };
        private readonly Button welcomeOpen = new Button { Text = "Open PDF", Size = new Size(114, 36), AccessibleName = "Open PDF" };
        private readonly Panel progress = new Panel { Dock = DockStyle.Bottom, Height = 3 };
        private readonly System.Windows.Forms.Timer motion = new System.Windows.Forms.Timer { Interval = 16 };
        private readonly System.Diagnostics.Stopwatch elapsed = new System.Diagnostics.Stopwatch();
        private WorkspaceTheme palette;
        private ToolStripButton undoButton, redoButton, saveButton, validateButton, reportButton, exportButton, editTextButton, findButton;
        private ToolStripMenuItem editMenu;
        private bool CanInspect { get { return document != null && document.Snapshot.InspectionError == null; } }
        private bool editTextMode;
        private bool scannedMode;
        private bool ocrOnly;
        private string ocrIssue;
        private TextArea[] directTextAreas = new TextArea[0];
        private TextBox inlineText;
        private string markupTool;
        private Point? dragStart;
        private readonly RecentDocuments recent;
        private DocumentTab activeTab;
        private bool changingTab;
        private SandboxDocument document;
        private string sourcePath;
        private TagSnapshot selected;
        private int page;
        private int rotation;
        private double zoom = 1;
        private bool busy;
        private bool automated;
        private bool dark = !SystemInformation.HighContrast;
        private RegionSnapshot[] hitRegions = new RegionSnapshot[0];
        private CancellationTokenSource cancellation;
        private readonly ToolStripButton cancel = new ToolStripButton("Cancel") { Enabled = false };
        private CancellationToken Token { get { return cancellation == null ? CancellationToken.None : cancellation.Token; } }

        internal Workbench(string path, bool testMode = false)
        {
            automated = testMode;
            recent = automated ? null : new RecentDocuments(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pagivault"));
            Text = "Pagivault";
            Icon = windowIcon;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            Font = new Font("Segoe UI", 9F);
            ClientSize = new Size(1280, 800);
            MinimumSize = new Size(860, 560);
            details.Font = new Font("Consolas", 10F);
            var statusBar = new StatusStrip { SizingGrip = false, Padding = new Padding(12, 3, 14, 3) };
            status.Spring = true;
            status.TextAlign = ContentAlignment.MiddleLeft;
            statusBar.Items.Add(status);
            statusBar.Items.Add(documentState);
            var outer = new SplitContainer { Dock = DockStyle.Fill, Size = ClientSize, FixedPanel = FixedPanel.Panel1, SplitterWidth = 4 };
            tree.AccessibleName = "PDF logical structure";
            tree.DrawNode += DrawTreeNode;
            tree.NodeMouseClick += delegate(object sender, TreeNodeMouseClickEventArgs e)
            {
                if (e.Button == MouseButtons.Right) tree.SelectedNode = e.Node;
            };
            tree.AfterSelect += async delegate
            {
                selected = tree.SelectedNode == null ? null : tree.SelectedNode.Tag as TagSnapshot;
                if (document != null && !busy) await UpdateSelection();
            };
            var structure = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 9, 0), Tag = "pane" };
            structure.Controls.Add(tree);
            structure.Controls.Add(SectionHeader("Structure", structureInfo));
            outer.Panel1.Controls.Add(structure);
            var right = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(1040, 670), FixedPanel = FixedPanel.Panel2, SplitterWidth = 4 };
            viewport.Controls.Add(pageView);
            viewport.Page = pageView;
            viewport.Resize += delegate { LayoutCanvas(); };
            CreateWelcome();
            viewport.Controls.Add(welcome);
            progress.Paint += PaintProgress;
            motion.Tick += delegate
            {
                if (!busy && pageView.Transition == 0) { motion.Stop(); return; }
                if (busy && elapsed.ElapsedMilliseconds > 180) progress.Invalidate();
                pageView.AdvanceTransition();
            };
            pageView.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (!busy && e.Button == MouseButtons.Left && (markupTool == "box" || markupTool == "region"))
                {
                    dragStart = e.Location;
                    pageView.Capture = true;
                }
            };
            pageView.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (editTextMode) pageView.Cursor = TextAt(e.Location) == null ? Cursors.Default : Cursors.IBeam;
                if (!dragStart.HasValue) return;
                pageView.DraftBounds = DragRectangle(dragStart.Value, e.Location);
                pageView.Invalidate();
            };
            pageView.MouseUp += async delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) await UsePageTool(e.Location);
            };
            right.Panel1.Controls.Add(viewport);
            right.Panel1.Controls.Add(progress);
            right.Panel1.Controls.Add(viewerTools);
            var inspector = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 12), Tag = "pane" };
            inspectorTools.Controls.Add(new Label { Text = "Object", AutoSize = true, Margin = new Padding(0, 9, 7, 0), Tag = "muted" });
            query.Margin = new Padding(0, 6, 5, 0);
            inspectorTools.Controls.Add(query);
            query.KeyDown += async delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await InspectObject(); }
            };
            var inspect = new Button { Text = "Inspect", Size = new Size(57, 27), Margin = new Padding(0, 4, 5, 0) };
            inspect.Click += async delegate { await InspectObject(); };
            inspectorTools.Controls.Add(inspect);
            var overview = new Button { Text = "Overview", Size = new Size(68, 27), Margin = new Padding(0, 4, 0, 0) };
            overview.Click += async delegate { await Perform("Reading document properties…", () => { ShowOverview(); return Task.FromResult(0); }); };
            inspectorTools.Controls.Add(overview);
            var detailPane = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 9, 0, 2), Tag = "inset" };
            detailPane.Controls.Add(details);
            inspector.Controls.Add(detailPane);
            inspector.Controls.Add(inspectorTools);
            inspector.Controls.Add(SectionHeader("Inspector", inspectorInfo));
            right.Panel2.Controls.Add(inspector);
            outer.Panel2.Controls.Add(right);
            Controls.Add(outer);
            Controls.Add(tabs);
            Controls.Add(statusBar);
            Controls.Add(tools);
            var header = new Panel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(9, 0, 7, 0) };
            var name = new Label { Text = "Pagivault", Dock = DockStyle.Left, Width = 84, TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font(Font.FontFamily, 12F, FontStyle.Bold) };
            menu.Dock = DockStyle.Fill;
            menu.Padding = new Padding(5, 7, 0, 5);
            header.Controls.Add(menu);
            header.Controls.Add(name);
            header.Controls.Add(brand);
            Controls.Add(header);
            MainMenuStrip = menu;
            Add(tools, "Open PDF", Pick, "Open PDF (Ctrl+O)", "primary");
            saveButton = Add(tools, "Save verified copy", SaveChanges, "Save verified copy (Ctrl+Shift+S)");
            tools.Items.Add(new ToolStripSeparator());
            undoButton = Add(tools, "Undo", () => ChangeHistory(false), "Undo (Ctrl+Z)");
            redoButton = Add(tools, "Redo", () => ChangeHistory(true), "Redo (Ctrl+Y)");
            tools.Items.Add(new ToolStripSeparator());
            validateButton = Add(tools, "Findings", ShowFindings, "Run accessibility checks");
            reportButton = Add(tools, "Export report", SaveReport, "Export accessibility findings");
            exportButton = Add(tools, "Export as…", ExportDocument, "Export a page image or editable text");
            editTextButton = Add(viewerTools, "Edit page text", TogglePageText, "Edit visible PDF text (Ctrl+E)");
            var commands = Add(tools, "Commands   Ctrl+K", ShowCommands, "Search commands (Ctrl+K)");
            commands.Alignment = ToolStripItemAlignment.Right;
            Add(viewerTools, "←", () => Navigate(page - 1, zoom), "Previous page");
            Add(viewerTools, "→", () => Navigate(page + 1, zoom), "Next page");
            position.Alignment = ToolStripItemAlignment.Left;
            viewerTools.Items.Add(position);
            viewerTools.Items.Add(new ToolStripSeparator());
            Add(viewerTools, "−", () => Navigate(page, Math.Max(Math.Min(0.01, zoom), zoom / 1.25)), "Zoom out");
            Add(viewerTools, "+", () => Navigate(page, Math.Min(5, zoom * 1.25)), "Zoom in");
            Add(viewerTools, "Fit page", () => FitPage(false));
            Add(viewerTools, "Fit width", () => FitPage(true));
            Add(viewerTools, "Rotate", () => Navigate(page, zoom, (rotation + 90) % 360));
            findButton = Add(viewerTools, "Find", Search, "Find in tagged text (Ctrl+F)");
            findButton.Alignment = ToolStripItemAlignment.Right;
            Add(viewerTools, "Pages", ShowThumbnails, "Page thumbnails").Alignment = ToolStripItemAlignment.Right;
            tools.Items.Add(cancel);
            cancel.Click += delegate { if (cancellation != null) cancellation.Cancel(); };
            var help = new ToolStripMenuItem("&Help");
            AddMenu(help, "Switch light or dark theme", () =>
            {
                dark = !dark;
                ApplyTheme();
                return Task.FromResult(0);
            });
            var license = new ToolStripMenuItem("Software license");
            license.Click += delegate
            {
                using (var stream = typeof(Workbench).Assembly.GetManifestResourceStream("Pagivault.License"))
                using (var reader = new StreamReader(stream))
                using (var dialog = new Form { Text = "Pagivault license", ClientSize = new Size(620, 400),
                    StartPosition = FormStartPosition.CenterParent })
                {
                    dialog.Controls.Add(new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                        ScrollBars = ScrollBars.Vertical, Text = reader.ReadToEnd().Replace("\r\n", "\n").Replace("\n", "\r\n") });
                    ColorControl(dialog);
                    StyleDialog(dialog);
                    dialog.ShowDialog(this);
                }
            };
            help.DropDownItems.Add(license);
            BuildMenu();
            menu.Items.Add(help);
            tabs.SelectedTabChanged += async delegate
            {
                if (!changingTab && !busy && tabs.SelectedTab != null && tabs.SelectedTab != activeTab)
                    await ActivateTab(tabs.SelectedTab);
            };
            Shown += delegate
            {
                outer.SplitterDistance = 228;
                outer.Panel1MinSize = 155;
                outer.Panel2MinSize = 475;
                right.SplitterDistance = right.Width - 310;
                right.Panel1MinSize = 240;
                right.Panel2MinSize = 225;
                LayoutCanvas();
            };
            ApplyTheme();
            ResetWorkspace();
            AllowDrop = true;
            DragEnter += delegate(object sender, DragEventArgs e)
            {
                if (!busy && DroppedPdf(e.Data) != null) e.Effect = DragDropEffects.Copy;
            };
            DragDrop += async delegate(object sender, DragEventArgs e)
            {
                var file = DroppedPdf(e.Data);
                if (!busy && file != null) await LoadDocument(file);
            };
            if (path != null) Shown += async delegate { await LoadDocument(path); };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (busy && cancellation != null) cancellation.Cancel();
                if (busy || (!automated && HasChangesInAnyTab() && !ConfirmDiscard())) e.Cancel = true;
            };
            FormClosed += delegate { motion.Dispose(); pageView.Replace(null); };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (palette != null) palette.ColorTitleBar(this, dark);
        }

        protected override void OnSystemColorsChanged(EventArgs e)
        {
            base.OnSystemColorsChanged(e);
            if (palette != null) ApplyTheme();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) windowIcon.Dispose();
        }

        private void BuildMenu()
        {
            var file = new ToolStripMenuItem("&File");
            AddMenu(file, "&Open PDF", Pick, Keys.Control | Keys.O);
            file.DropDownItems.Add(recentMenu);
            AddMenu(file, "&Save verified copy", SaveChanges, Keys.Control | Keys.Shift | Keys.S);
            AddMenu(file, "Export &report", SaveReport);
            AddMenu(file, "&Export as…", ExportDocument);
            AddMenu(file, "Make an &OCR editing copy…", MakeOcrCopy);
            AddMenu(file, "&Close document", CloseTab, Keys.Control | Keys.W);
            menu.Items.Add(file);
            var edits = editMenu = new ToolStripMenuItem("&Edit");
            AddMenu(edits, "Edit &page text", TogglePageText, Keys.Control | Keys.E);
            AddMenu(edits, "Show &OCR text only", RecognizePageText, Keys.Control | Keys.Shift | Keys.E);
            AddMenu(edits, "&Replace text in area…", () => ArmPageTool("region"), Keys.Control | Keys.Shift | Keys.R);
            edits.DropDownItems.Add(new ToolStripSeparator());
            AddMenu(edits, "Figure &description", EditFigure);
            AddMenu(edits, "Tag replacement text (&ActualText)", EditActualText);
            AddMenu(edits, "Document &language", EditLanguage);
            AddMenu(edits, "Move tag &earlier", () => MoveSelection(-1));
            AddMenu(edits, "Move tag &later", () => MoveSelection(1));
            edits.DropDownItems.Add(new ToolStripSeparator());
            AddMenu(edits, "Add visual &text note", () => ArmPageTool("note"));
            AddMenu(edits, "Draw a &box on page", () => ArmPageTool("box"));
            edits.DropDownItems.Add(new ToolStripSeparator());
            AddMenu(edits, "&Undo", () => ChangeHistory(false), Keys.Control | Keys.Z);
            AddMenu(edits, "&Redo", () => ChangeHistory(true), Keys.Control | Keys.Y);
            menu.Items.Add(edits);
            var view = new ToolStripMenuItem("&View");
            AddMenu(view, "&Go to page", GoToPage, Keys.Control | Keys.G);
            AddMenu(view, "Find in tagged &text", Search, Keys.Control | Keys.F);
            AddMenu(view, "Page thum&bnails", ShowThumbnails);
            AddMenu(view, "Fit &page", () => FitPage(false));
            AddMenu(view, "Fit &width", () => FitPage(true));
            AddMenu(view, "&Rotate page", () => Navigate(page, zoom, (rotation + 90) % 360));
            menu.Items.Add(view);
            var assist = new ToolStripMenuItem("&Tools");
            AddMenu(assist, "Privacy &inspection", ShowPrivacy);
            AddMenu(assist, "Local &suggestions", ShowSuggestions);
            AddMenu(assist, "Restore missing &EOF marker", RepairEof);
            menu.Items.Add(assist);
            var context = new ContextMenuStrip();
            AddMenu(context.Items, "Figure description", EditFigure);
            AddMenu(context.Items, "Tag replacement text (ActualText)", EditActualText);
            context.Items.Add(new ToolStripSeparator());
            AddMenu(context.Items, "Move tag earlier", () => MoveSelection(-1));
            AddMenu(context.Items, "Move tag later", () => MoveSelection(1));
            context.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                e.Cancel = selected == null || busy;
                context.Items[0].Enabled = selected != null && selected.Role == "Figure";
            };
            tree.ContextMenuStrip = context;
            UpdateRecent();
        }

        private static void AddMenu(ToolStripMenuItem parent, string text, Func<Task> action, Keys shortcut = Keys.None)
        {
            AddMenu(parent.DropDownItems, text, action, shortcut);
        }

        private static void AddMenu(ToolStripItemCollection items, string text, Func<Task> action, Keys shortcut = Keys.None)
        {
            var item = new ToolStripMenuItem(text) { ShortcutKeys = shortcut };
            item.Click += async delegate { await action(); };
            items.Add(item);
        }

        private void UpdateRecent()
        {
            recentMenu.DropDownItems.Clear();
            if (recent == null) { recentMenu.Enabled = false; return; }
            var remember = new ToolStripMenuItem("Remember recent paths") { Checked = recent.Enabled };
            remember.Click += async delegate
            {
                await Perform("Updating history preference…", () => { recent.SetEnabled(!recent.Enabled); UpdateRecent(); return Task.FromResult(0); });
            };
            recentMenu.DropDownItems.Add(remember);
            AddMenu(recentMenu, "Clear recent paths", () => Perform("Clearing recent paths…",
                () => { recent.Clear(); UpdateRecent(); return Task.FromResult(0); }));
            if (recent.Paths.Count == 0) return;
            recentMenu.DropDownItems.Add(new ToolStripSeparator());
            foreach (string file in recent.Paths)
            {
                var path = file;
                AddMenu(recentMenu, Path.GetFileName(path).Replace("&", "&&"), () => LoadDocument(path));
            }
            if (palette != null) ColorStrip(menu);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData == Keys.Escape && cancellation != null) { cancellation.Cancel(); return true; }
            if (keyData == Keys.Escape && inlineText != null) { CloseInlineText(); return true; }
            if (keyData == Keys.Escape && editTextMode)
            {
                SetPageTextMode(false);
                status.Text = "Page text editing closed.";
                return true;
            }
            if (keyData == Keys.Escape && markupTool != null) { ClearMarkup(); status.Text = "Markup cancelled."; return true; }
            if (keyData == (Keys.Control | Keys.K) && !busy) { OpenCommandPalette(); return true; }
            if (!busy && tabs.TabCount > 1 &&
                (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab)))
            {
                var ordered = tabs.TabPages.ToList();
                int step = (keyData & Keys.Shift) == Keys.Shift ? -1 : 1;
                tabs.SelectedTab = ordered[(ordered.IndexOf(activeTab) + ordered.Count + step) % ordered.Count];
                return true;
            }
            return base.ProcessCmdKey(ref message, keyData);
        }

        private static ToolStripButton Add(ToolStrip strip, string text, Func<Task> handler, string tip = null, string style = null)
        {
            var item = new ToolStripButton(text) { ToolTipText = tip ?? text, AccessibleName = tip ?? text,
                Padding = new Padding(8, 4, 8, 4), Margin = new Padding(1, 1, 1, 1), Tag = style };
            item.Click += async delegate { await handler(); };
            strip.Items.Add(item);
            return item;
        }

        private Panel SectionHeader(string title, Label subtitle)
        {
            var header = new Panel { Dock = DockStyle.Top, Height = 55, Tag = "pane" };
            var heading = new Label { Text = title, Location = new Point(0, 9), AutoSize = true,
                Font = new Font(Font.FontFamily, 11F, FontStyle.Bold) };
            subtitle.Tag = "muted";
            subtitle.AutoSize = true;
            subtitle.Location = new Point(0, 33);
            header.Controls.Add(heading);
            header.Controls.Add(subtitle);
            header.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var line = new Pen(palette.Line))
                    e.Graphics.DrawLine(line, 0, header.Height - 1, header.Width, header.Height - 1);
            };
            return header;
        }

        private void CreateWelcome()
        {
            welcome.Tag = "canvas";
            emptyMark.Location = new Point(145, 8);
            welcome.Controls.Add(emptyMark);
            welcome.Controls.Add(new Label { Text = "Open a PDF to begin", Location = new Point(0, 79),
                Size = new Size(350, 40), TextAlign = ContentAlignment.MiddleCenter,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = new Font(Font.FontFamily, 19F, FontStyle.Bold) });
            welcome.Controls.Add(new Label { Text = "Drop a file here or choose one from your computer.", Location = new Point(0, 115),
                Size = new Size(350, 37), TextAlign = ContentAlignment.MiddleCenter, Tag = "muted",
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right });
            welcomeOpen.Tag = "primary";
            welcomeOpen.Location = new Point(118, 158);
            welcomeOpen.Click += async delegate { await Pick(); };
            welcome.Controls.Add(welcomeOpen);
            welcome.Resize += delegate
            {
                emptyMark.Left = (welcome.ClientSize.Width - emptyMark.Width) / 2;
                welcomeOpen.Left = (welcome.ClientSize.Width - welcomeOpen.Width) / 2;
            };
        }

        private void PaintProgress(object sender, PaintEventArgs e)
        {
            e.Graphics.Clear(palette.Line);
            if (!busy || elapsed.ElapsedMilliseconds <= 180) return;
            int width = Math.Max(22, progress.Width / 5);
            int x = WorkspaceTheme.MotionAllowed
                ? (int)((progress.Width + width) * (elapsed.ElapsedMilliseconds % 1050 / 1050d)) - width : 0;
            using (var brush = new SolidBrush(palette.Accent))
                e.Graphics.FillRectangle(brush, x, 0, width, progress.Height);
        }

        private void ApplyTheme()
        {
            palette = new WorkspaceTheme(dark);
            ColorControl(this);
            tabs.ApplyTheme(palette);
            ColorStrip(tree.ContextMenuStrip);
            viewport.Theme = palette;
            viewport.BackColor = palette.Canvas;
            pageView.Tint = palette.Canvas;
            brand.Theme = emptyMark.Theme = palette;
            palette.ColorTitleBar(this, dark);
            Invalidate(true);
        }

        private void ColorControl(Control control)
        {
            var surface = Equals(control.Tag, "inset") || (control.Parent != null && Equals(control.Parent.Tag, "inset")) ? palette.Chrome :
                Equals(control.Tag, "canvas") || control.Parent == welcome ? palette.Canvas :
                Equals(control.Tag, "pane") || (control.Parent != null && Equals(control.Parent.Tag, "pane")) ||
                control is TreeView || control is TextBoxBase ? palette.Pane : palette.Chrome;
            control.BackColor = control is SplitContainer ? palette.Line : surface;
            control.ForeColor = Equals(control.Tag, "muted") ? palette.Muted : palette.Text;
            var button = control as Button;
            if (button != null && !palette.HighContrast)
            {
                bool primary = Equals(control.Tag, "primary");
                button.FlatStyle = FlatStyle.Flat;
                button.BackColor = primary ? palette.Accent : palette.Raised;
                button.ForeColor = primary ? palette.OnAccent : palette.Text;
                button.FlatAppearance.BorderColor = primary ? palette.Accent : palette.Line;
            }
            else if (button != null) button.FlatStyle = FlatStyle.System;
            if (control is ToolStrip) ColorStrip((ToolStrip)control);
            foreach (Control child in control.Controls) ColorControl(child);
        }

        private void ColorStrip(ToolStrip strip)
        {
            if (palette.HighContrast) strip.RenderMode = ToolStripRenderMode.System;
            else strip.Renderer = new WorkspaceStripRenderer(palette);
            foreach (ToolStripItem item in strip.Items)
            {
                item.ForeColor = item == documentState ? palette.Accent : palette.Text;
                var menuItem = item as ToolStripMenuItem;
                if (menuItem != null && menuItem.HasDropDownItems) ColorStrip(menuItem.DropDown);
            }
        }

        private void DrawTreeNode(object sender, DrawTreeNodeEventArgs e)
        {
            if (palette == null || palette.HighContrast) { e.DrawDefault = true; return; }
            bool active = e.Node == tree.SelectedNode;
            var bounds = new Rectangle(0, e.Bounds.Y, tree.ClientSize.Width, e.Bounds.Height);
            using (var brush = new SolidBrush(active ? palette.Selection : palette.Pane))
                e.Graphics.FillRectangle(brush, bounds);
            if (active)
            {
                using (var bar = new SolidBrush(palette.Accent)) e.Graphics.FillRectangle(bar, 0, bounds.Y + 3, 2, bounds.Height - 6);
                if (tree.Focused) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -3, -2), palette.Text, palette.Selection);
            }
            int left = e.Node.Bounds.Left;
            int center = bounds.Top + bounds.Height / 2;
            if (e.Node.Nodes.Count > 0)
                using (var ink = new Pen(palette.Muted, 1.4f))
                {
                    int x = left - tree.Indent / 2;
                    e.Graphics.DrawLines(ink, e.Node.IsExpanded
                        ? new[] { new Point(x - 4, center - 2), new Point(x, center + 2), new Point(x + 4, center - 2) }
                        : new[] { new Point(x - 2, center - 4), new Point(x + 2, center), new Point(x - 2, center + 4) });
                }
            var rect = new Rectangle(left + 3, bounds.Y, Math.Max(0, bounds.Right - left - 9), bounds.Height);
            var tag = (TagSnapshot)e.Node.Tag;
            string objectName = tag.Number + " " + tag.Generation + " R";
            int objectWidth = TextRenderer.MeasureText(objectName, tree.Font).Width;
            string role = "/" + tag.Type + (tag.Type == tag.Role ? "" : " → /" + tag.Role);
            TextRenderer.DrawText(e.Graphics, role, tree.Font,
                new Rectangle(rect.X, rect.Y, Math.Max(0, rect.Width - objectWidth - 8), rect.Height), active ? palette.SelectedText : palette.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (rect.Width > objectWidth + 20)
                TextRenderer.DrawText(e.Graphics, objectName, tree.Font, rect, palette.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.Right);
        }

        private void LayoutCanvas()
        {
            if (pageView.Width == 0)
            {
                int preferredWidth = (int)Math.Round(350 * AutoScaleDimensions.Width / 96);
                welcome.Width = Math.Max(1, Math.Min(preferredWidth, viewport.ClientSize.Width - 16));
                welcome.Location = new Point(Math.Max(0, (viewport.ClientSize.Width - welcome.Width) / 2),
                    Math.Max(0, (viewport.ClientSize.Height - welcome.Height) / 2));
            }
            else
            {
                var scroll = viewport.AutoScrollPosition;
                pageView.Location = new Point(Math.Max(16, (viewport.ClientSize.Width - pageView.Width) / 2) + scroll.X,
                    Math.Max(16, (viewport.ClientSize.Height - pageView.Height) / 2) + scroll.Y);
            }
            viewport.Invalidate();
        }

        private void ResetWorkspace()
        {
            tabs.Visible = false;
            ClearMarkup();
            SetPageTextMode(false);
            welcome.Visible = true;
            viewport.AutoScrollMinSize = Size.Empty;
            structureInfo.Text = "No document";
            SetDetails("No document", "");
            RefreshActions();
            LayoutCanvas();
        }

        private void RefreshActions()
        {
            bool available = document != null && !busy;
            cancel.Enabled = busy;
            cancel.Available = busy;
            viewerTools.Enabled = available;
            bool inspectable = available && CanInspect;
            inspectorTools.Enabled = inspectable;
            editMenu.Enabled = inspectable;
            findButton.Enabled = inspectable;
            welcomeOpen.Enabled = !busy;
            saveButton.Enabled = undoButton.Enabled = available && document.Count > 0;
            redoButton.Enabled = available && document.CanRedo;
            reportButton.Enabled = validateButton.Enabled = inspectable;
            exportButton.Enabled = available;
            editTextButton.Enabled = available;
            documentState.Text = document == null ? "" : !CanInspect ? "Viewing only" :
                document.Count == 0 ? "Original document" : document.Count + " draft edit(s)";
        }

        private void SetDetails(string heading, string body)
        {
            inspectorInfo.Text = heading;
            details.Text = body;
        }

        private Task ShowCommands()
        {
            OpenCommandPalette();
            return Task.FromResult(0);
        }

        private void OpenCommandPalette()
        {
            if (busy) return;
            var commands = menu.Items.OfType<ToolStripMenuItem>().SelectMany(group => group.DropDownItems
                .OfType<ToolStripMenuItem>().Where(item => !item.HasDropDownItems && item.Enabled))
                .OrderBy(item => item.Text.Replace("&", "")).ToArray();
            ToolStripMenuItem chosen = null;
            using (var dialog = new Form { Text = "Pagivault commands", Font = Font, ClientSize = new Size(434, 340),
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Padding = new Padding(12) })
            using (var filter = new TextBox { Dock = DockStyle.Top, AccessibleName = "Search commands" })
            using (var list = new ListBox { Dock = DockStyle.Fill, AccessibleName = "Matching commands", IntegralHeight = false })
            {
                dialog.Controls.Add(list);
                dialog.Controls.Add(filter);
                ColorControl(dialog);
                StyleDialog(dialog);
                Action update = () =>
                {
                    list.Items.Clear();
                    list.Items.AddRange(commands.Where(item => item.Text.Replace("&", "")
                        .IndexOf(filter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0).Cast<object>().ToArray());
                    if (list.Items.Count != 0) list.SelectedIndex = 0;
                };
                list.FormattingEnabled = true;
                list.Format += delegate(object sender, ListControlConvertEventArgs e) { e.Value = ((ToolStripMenuItem)e.ListItem).Text.Replace("&", ""); };
                Action accept = () =>
                {
                    chosen = list.SelectedItem as ToolStripMenuItem;
                    if (chosen != null) dialog.Close();
                };
                filter.TextChanged += delegate { update(); };
                list.DoubleClick += delegate { accept(); };
                dialog.KeyPreview = true;
                dialog.KeyDown += delegate(object sender, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Escape) dialog.Close();
                    else if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; accept(); }
                    else if (filter.Focused && (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) && list.Items.Count != 0)
                    {
                        e.SuppressKeyPress = true;
                        list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, list.SelectedIndex + (e.KeyCode == Keys.Down ? 1 : -1)));
                    }
                };
                update();
                dialog.ActiveControl = filter;
                dialog.ShowDialog(this);
            }
            if (chosen != null) chosen.PerformClick();
        }

        private async Task Pick()
        {
            using (var dialog = new OpenFileDialog { Filter = "PDF documents (*.pdf)|*.pdf", CheckFileExists = true })
                if (dialog.ShowDialog(this) == DialogResult.OK) await LoadDocument(dialog.FileName);
        }

        private static string DroppedPdf(IDataObject data)
        {
            var files = data == null ? null : data.GetData(DataFormats.FileDrop) as string[];
            return files != null && files.Length == 1 &&
                string.Equals(Path.GetExtension(files[0]), ".pdf", StringComparison.OrdinalIgnoreCase) ? files[0] : null;
        }

        private bool ConfirmDiscard()
        {
            return MessageBox.Show(this,
                "Close the current edit session? The original PDF and any exported copies are kept.",
                "Pagivault", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;
        }

        private bool HasChangesInAnyTab()
        {
            return tabs.TabPages.Any(tab => ((TabState)tab.Tag).Document.Count > 0);
        }

        private void RecordTab()
        {
            if (activeTab == null) return;
            var state = (TabState)activeTab.Tag;
            state.Page = page;
            state.Rotation = rotation;
            state.Zoom = zoom;
            state.Selection = selected;
            state.EditingPageText = editTextMode;
            state.EditingScan = scannedMode;
            state.OcrOnly = ocrOnly;
        }

        private async Task ActivateTab(DocumentTab tab)
        {
            if (busy || tab == activeTab) return;
            RecordTab();
            try
            {
                await Perform("Opening document tab…", async delegate
                {
                    var state = (TabState)tab.Tag;
                    var frame = await state.Document.Display(state.Page, state.Zoom, state.Rotation, Token);
                    activeTab = tab;
                    document = state.Document;
                    sourcePath = state.File;
                    page = state.Page;
                    rotation = state.Rotation;
                    zoom = state.Zoom;
                    selected = state.Selection;
                    scannedMode = state.EditingScan;
                    ocrOnly = state.OcrOnly;
                    ocrIssue = null;
                    ReplaceTree(selected);
                    Display(frame);
                    SetPageTextMode(CanInspect && state.EditingPageText);
                    if (selected != null) await UpdateSelection();
                    else ShowOverview();
                    Text = Path.GetFileName(sourcePath) + " — Pagivault";
                    status.Text = OpenStatus();
                });
            }
            finally
            {
                changingTab = true;
                try { tabs.SelectedTab = activeTab; }
                finally { changingTab = false; }
            }
        }

        private async Task CloseTab()
        {
            if (activeTab == null || (document.Count > 0 && !ConfirmDiscard())) return;
            var closed = activeTab;
            var next = tabs.TabPages.FirstOrDefault(tab => tab != closed);
            if (next != null)
            {
                await ActivateTab(next);
                if (closed == activeTab) return;
            }
            else
            {
                activeTab = null;
                document = null;
                selected = null;
                tree.Nodes.Clear();
                pageView.Replace(null);
                details.Clear();
                position.Text = "";
                status.Text = "Open a PDF document.";
                Text = "Pagivault";
                ResetWorkspace();
            }
            changingTab = true;
            try { tabs.Remove(closed); }
            finally { changingTab = false; }
        }

        private async Task LoadDocument(string path)
        {
            var existing = tabs.TabPages.FirstOrDefault(tab =>
                string.Equals(((TabState)tab.Tag).File, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
            if (existing != null) { await ActivateTab(existing); return; }
            await Perform("Opening PDF…", async delegate
            {
                if (tabs.TabCount >= 6) throw new InvalidDataException("Close a document before opening more than six tabs.");
                RecordTab();
                var bytes = await Task.Run(() => ClassicPdf.ReadFile(path), Token);
                var opened = await SandboxDocument.Open(bytes, Token);
                var frame = await opened.Display(0, 1, 0, Token, initial: true);
                document = opened;
                scannedMode = false;
                ocrOnly = false;
                ocrIssue = null;
                sourcePath = Path.GetFullPath(path);
                page = 0;
                zoom = 1;
                rotation = 0;
                selected = null;
                changingTab = true;
                try
                {
                    activeTab = new DocumentTab(Path.GetFileName(sourcePath))
                    {
                        Tag = new TabState { File = sourcePath, Document = opened, Zoom = 1 }
                    };
                    tabs.Add(activeTab, sourcePath);
                    tabs.SelectedTab = activeTab;
                    tabs.Visible = true;
                }
                finally { changingTab = false; }
                ReplaceTree(null);
                Text = Path.GetFileName(sourcePath) + " — Pagivault";
                Display(frame);
                SetPageTextMode(CanInspect && opened.Snapshot.Tags.Length == 0 && frame.TextAreas.Length > 0);
                if (editTextMode)
                {
                    scannedMode = true;
                    await RecognizeCombinedPage();
                }
                ShowOverview();
                status.Text = OpenStatus();
                if (recent != null)
                {
                    try { recent.Record(sourcePath); UpdateRecent(); }
                    catch (IOException) { status.Text += " · Could not save recent path."; }
                    catch (UnauthorizedAccessException) { status.Text += " · Could not save recent path."; }
                }
            });
        }

        private string OpenStatus()
        {
            if (!CanInspect) return "Opened in viewing mode. See Inspector for the compatibility details.";
            if (editTextMode) return PageTextStatus();
            return "Opened " + Path.GetFileName(sourcePath);
        }

        private static TreeNode Node(TagSnapshot tag)
        {
            var type = tag.Type;
            var node = new TreeNode("/" + type + (type == tag.Role ? "" : " → /" + tag.Role) +
                "   " + tag.Number + " " + tag.Generation + " R") { Tag = tag };
            node.Nodes.AddRange(tag.Children.Select(Node).ToArray());
            return node;
        }

        private void ReplaceTree(TagSnapshot selection)
        {
            tree.BeginUpdate();
            try
            {
                var nodes = document.Snapshot.Tags.Select(Node).ToArray();
                tree.Nodes.Clear();
                tree.Nodes.AddRange(nodes);
                int tagCount = Nodes(tree.Nodes).Count();
                structureInfo.Text = !CanInspect ? "Unavailable in viewing mode" :
                    tagCount == 0 ? "No accessibility tags" : tagCount == 1 ? "1 tag" : tagCount + " tags";
                if (nodes.Length == 1) nodes[0].Expand();
                if (selection != null)
                {
                    var found = Nodes(tree.Nodes).FirstOrDefault(node => Same((TagSnapshot)node.Tag, selection.Number, selection.Generation));
                    if (found != null)
                    {
                        tree.SelectedNode = found;
                        found.EnsureVisible();
                    }
                }
            }
            finally { tree.EndUpdate(); }
        }

        private static bool Same(TagSnapshot tag, int number, int generation)
        {
            return tag != null && tag.Number == number && tag.Generation == generation;
        }

        private static System.Collections.Generic.IEnumerable<TreeNode> Nodes(TreeNodeCollection items)
        {
            foreach (TreeNode node in items)
            {
                yield return node;
                foreach (var child in Nodes(node.Nodes)) yield return child;
            }
        }

        private async Task Perform(string message, Func<Task> action)
        {
            if (busy) return;
            busy = true;
            cancellation = new CancellationTokenSource();
            elapsed.Restart();
            motion.Start();
            foreach (ToolStripItem item in tools.Items) item.Enabled = item == cancel;
            tree.Enabled = menu.Enabled = tabs.Enabled = false;
            status.Text = message;
            RefreshActions();
            try { await action(); }
            catch (OperationCanceledException) { status.Text = "Cancelled."; }
            catch (Exception error)
            {
                if (automated) throw;
                status.Text = error.Message;
                MessageBox.Show(this, error.Message, "Pagivault", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                tree.Enabled = menu.Enabled = tabs.Enabled = true;
                foreach (ToolStripItem item in tools.Items) item.Enabled = item != cancel;
                cancellation.Dispose();
                cancellation = null;
                busy = false;
                elapsed.Stop();
                progress.Invalidate();
                RefreshActions();
            }
        }

        private async Task Navigate(int index, double scale, int requestedRotation = -1)
        {
            if (document == null || index < 0 || index >= document.Snapshot.PageCount) return;
            await Perform("Rendering page…", async delegate
            {
                int turn = requestedRotation < 0 ? rotation : requestedRotation;
                var frame = await document.Display(index, scale, turn, Token);
                page = index;
                zoom = scale;
                rotation = turn;
                Display(frame);
                if (scannedMode)
                {
                    status.Text = "Recognizing printed English on this page…";
                    await RecognizeCombinedPage();
                }
                status.Text = editTextMode ? PageTextStatus() : "Page " + (page + 1);
            });
        }

        private Task FitPage(bool widthOnly)
        {
            if (document == null || pageView.Width == 0 || pageView.Height == 0) return Task.FromResult(0);
            var scale = (double)Math.Max(1, viewport.Width - 32) / pageView.Width;
            if (!widthOnly) scale = Math.Min(scale, (double)Math.Max(1, viewport.Height - 32) / pageView.Height);
            return Navigate(page, Math.Max(Math.Min(0.1, zoom), Math.Min(5, zoom * scale)));
        }

        private void Display(DisplayPage rendered)
        {
            var frame = rendered.Image;
            zoom = rendered.Zoom;
            hitRegions = rendered.Regions;
            if (!CanInspect) SetPageTextMode(false);
            ClearMarkup();
            CloseInlineText();
            directTextAreas = rendered.TextAreas;
            welcome.Visible = false;
            pageView.Replace(frame, WorkspaceTheme.MotionAllowed);
            UpdateTextOutlines();
            if (pageView.Transition != 0) motion.Start();
            viewport.AutoScrollPosition = Point.Empty;
            viewport.AutoScrollMinSize = new Size(frame.Width + 32, frame.Height + 32);
            position.Text = string.Format("Page {0} of {1}   ·   {2:P0}", page + 1, document.Snapshot.PageCount, zoom);
            LayoutCanvas();
            RefreshHighlight();
        }

        private async Task TogglePageText()
        {
            if (document == null || busy) return;
            if (!CanInspect)
            {
                await MakeOcrCopy();
                return;
            }
            ClearMarkup();
            if (editTextMode)
            {
                SetPageTextMode(false);
                status.Text = "Page text editing closed.";
                return;
            }
            await Perform("Finding editable PDF text…", async delegate
            {
                scannedMode = true;
                ocrOnly = false;
                SetPageTextMode(true);
                await RecognizeCombinedPage();
                status.Text = PageTextStatus();
            });
        }

        private async Task RecognizeCombinedPage()
        {
            ocrIssue = null;
            try { await document.RecognizeText(page, Token); }
            catch (InvalidDataException error) { ocrIssue = error.Message; }
            UpdateTextOutlines();
            pageView.Invalidate();
        }

        private Task RecognizePageText()
        {
            if (!CanInspect || busy) return Task.FromResult(0);
            ClearMarkup();
            return Perform("Recognizing printed English on this page…", async delegate
            {
                await document.RecognizeText(page, Token);
                scannedMode = true;
                ocrOnly = true;
                ocrIssue = null;
                SetPageTextMode(true);
                status.Text = PageTextStatus();
            });
        }

        private void UpdateTextOutlines()
        {
            if (!scannedMode || document == null)
            {
                pageView.TextAreas = directTextAreas;
                return;
            }
            var recognized = document.RecognizedAreas(page).Select(area =>
            {
                var box = area.Bounds;
                switch (rotation)
                {
                    case 90: box = new RectangleF(1 - box.Bottom, box.Left, box.Height, box.Width); break;
                    case 180: box = new RectangleF(1 - box.Right, 1 - box.Bottom, box.Width, box.Height); break;
                    case 270: box = new RectangleF(box.Top, 1 - box.Right, box.Height, box.Width); break;
                }
                return new TextArea { Id = area.Id, Text = document.RecognizedText(page, area), FromOcr = true,
                    X = box.X * pageView.Width, Y = box.Y * pageView.Height,
                    Width = box.Width * pageView.Width, Height = box.Height * pageView.Height };
            });
            pageView.TextAreas = ocrOnly ? recognized.ToArray() : directTextAreas.Concat(recognized.Where(area =>
                !directTextAreas.Any(native => Covers(native.Bounds, area.Bounds)))).ToArray();
        }

        private static bool Covers(RectangleF native, RectangleF ocr)
        {
            var intersection = RectangleF.Intersect(native, ocr);
            return intersection.Width >= ocr.Width * .86f && intersection.Height >= ocr.Height * .60f;
        }

        private string PageTextStatus()
        {
            if (ocrIssue != null) return ocrIssue + " You can use Edit → Replace text in area.";
            if (pageView.TextAreas.Length == 0) return "Use Edit → Replace text in area to select a region manually.";
            if (ocrOnly) return "OCR text. Click a line to rebuild it, or select a region manually.";
            return "Click an outline to edit. Blue uses the PDF text. Amber uses OCR. Ctrl+Shift+R selects a region manually.";
        }

        private void SetPageTextMode(bool enabled)
        {
            CloseInlineText();
            if (!enabled) { scannedMode = false; ocrOnly = false; ocrIssue = null; }
            editTextMode = pageView.ShowTextAreas = enabled;
            UpdateTextOutlines();
            editTextButton.Checked = enabled;
            editTextButton.Text = enabled ? "Done editing" : document != null && !CanInspect ? "Make OCR copy…" : "Edit page text";
            pageView.Cursor = Cursors.Default;
            pageView.Invalidate();
        }

        private TextArea TextAt(Point point)
        {
            return pageView.TextAreas.Where(area => area.Bounds.Contains(point))
                .OrderBy(area => area.FromOcr)
                .ThenBy(area => Math.Abs(area.Y + area.Height / 2 - point.Y))
                .ThenBy(area => Math.Abs(area.X + area.Width / 2 - point.X)).FirstOrDefault();
        }

        private void CloseInlineText()
        {
            if (inlineText == null) return;
            var editor = inlineText;
            inlineText = null;
            pageView.Controls.Remove(editor);
            editor.Dispose();
        }

        private void EditInline(TextArea area)
        {
            if (area == null) { status.Text = PageTextStatus(); return; }
            CloseInlineText();
            var editBox = new TextBox { Text = area.Text, MaxLength = 200, AccessibleName = "Edit PDF page text",
                BorderStyle = BorderStyle.FixedSingle, BackColor = palette.Pane, ForeColor = palette.Text };
            inlineText = editBox;
            pageView.Controls.Add(editBox);
            editBox.Width = Math.Min(pageView.Width, Math.Max(140, (int)Math.Ceiling(area.Width) + 24));
            editBox.Location = new Point(Math.Max(0, Math.Min((int)area.X, pageView.Width - editBox.Width)),
                Math.Max(0, Math.Min((int)area.Y, pageView.Height - editBox.Height)));
            editBox.KeyDown += async delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                await CommitInlineText(area);
            };
            editBox.BringToFront();
            editBox.Focus();
            editBox.SelectAll();
        }

        private async Task CommitInlineText(TextArea area)
        {
            if (inlineText == null) return;
            var value = inlineText.Text;
            CloseInlineText();
            if (value != area.Text)
                await ApplyEdit(area.FromOcr ? document.ScanReplacement(page, area.Id, value) :
                    new WorkerEdit { Kind = "replace-text", Page = page, Number = area.Id, Value = value });
        }

        private Task PickMarkedContent(Point location)
        {
            if (!CanInspect || busy) return Task.FromResult(0);
            return Perform("Resolving marked page content…", async delegate
            {
                var matches = hitRegions.Where(item => new RectangleF(item.X, item.Y, item.Width, item.Height).Contains(location)).ToArray();
                if (matches.Length != 1)
                {
                    status.Text = matches.Length == 0 ? "No supported tag at this point." : "Multiple tags overlap at this point.";
                    return;
                }
                var hit = matches[0];
                var node = Nodes(tree.Nodes).Single(item => Same((TagSnapshot)item.Tag, hit.Number, hit.Generation));
                tree.SelectedNode = node;
                node.EnsureVisible();
                await UpdateSelection();
                status.Text = "Selected tagged page content.";
            });
        }

        private Task ArmPageTool(string tool)
        {
            if (!CanInspect || busy) return Task.FromResult(0);
            ClearMarkup();
            SetPageTextMode(false);
            markupTool = tool;
            pageView.Cursor = Cursors.Cross;
            status.Text = tool == "note" ? "Click the page to place a text note. Esc cancels." :
                tool == "region" ? "Draw a tight box around the text to replace. Esc cancels." :
                "Drag inside the page to draw a box. Esc cancels.";
            return Task.FromResult(0);
        }

        private void ClearMarkup()
        {
            markupTool = null;
            dragStart = null;
            pageView.Capture = false;
            pageView.DraftBounds = null;
            pageView.Cursor = Cursors.Default;
            pageView.Invalidate();
        }

        private Rectangle DragRectangle(Point first, Point last)
        {
            return Rectangle.Intersect(pageView.ClientRectangle, Rectangle.FromLTRB(Math.Min(first.X, last.X),
                Math.Min(first.Y, last.Y), Math.Max(first.X, last.X), Math.Max(first.Y, last.Y)));
        }

        private PointF PdfPoint(Point pixels)
        {
            float x = pixels.X / (float)pageView.Width, y = pixels.Y / (float)pageView.Height;
            switch (rotation)
            {
                case 90: return new PointF(y, 1 - x);
                case 180: return new PointF(1 - x, 1 - y);
                case 270: return new PointF(1 - y, x);
                default: return new PointF(x, y);
            }
        }

        private async Task UsePageTool(Point at)
        {
            if (document == null || busy) return;
            if (editTextMode) { EditInline(TextAt(at)); return; }
            string tool = markupTool;
            if (tool == null) { await PickMarkedContent(at); return; }
            if (tool == "box" || tool == "region")
            {
                if (!dragStart.HasValue) return;
                var rect = DragRectangle(dragStart.Value, at);
                ClearMarkup();
                if (rect.Width < 4 || rect.Height < 4) { status.Text = "Draw a larger box."; return; }
                var first = PdfPoint(rect.Location);
                var last = PdfPoint(new Point(rect.Right, rect.Bottom));
                var bounds = RectangleF.FromLTRB(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y),
                    Math.Max(first.X, last.X), Math.Max(first.Y, last.Y));
                if (tool == "region") await ReplaceTextRegion(rect, bounds);
                else await ApplyEdit(new WorkerEdit { Kind = "box", Page = page, X = bounds.X, Y = bounds.Y,
                    Width = bounds.Width, Height = bounds.Height });
            }
            else
            {
                ClearMarkup();
                if (!pageView.ClientRectangle.Contains(at)) return;
                var point = PdfPoint(at);
                string note = Prompt("Add visual text note (one ASCII line)", null, 120);
                if (!string.IsNullOrWhiteSpace(note))
                    await ApplyEdit(new WorkerEdit { Kind = "note", Page = page, X = point.X, Y = point.Y, Value = note });
            }
        }

        private async Task ReplaceTextRegion(Rectangle pixels, RectangleF bounds)
        {
            pageView.DraftBounds = pixels;
            pageView.Invalidate();
            string value = Prompt("Replace text inside the selected area", null, 4000, multiline: true);
            pageView.DraftBounds = null;
            pageView.Invalidate();
            if (string.IsNullOrWhiteSpace(value))
            {
                status.Text = "No replacement applied.";
                return;
            }
            await ApplyTextRegion(bounds, value);
        }

        private Task ApplyTextRegion(RectangleF bounds, string value)
        {
            return ChangeDraft(async () =>
            {
                var edit = await document.RegionReplacement(page, bounds, value, Token);
                return await document.Apply(edit, Token, page, zoom, rotation);
            });
        }

        private void RefreshHighlight()
        {
            var region = selected == null || selected.Page != page ? null :
                hitRegions.FirstOrDefault(item => Same(selected, item.Number, item.Generation));
            pageView.Highlight = region == null ? (RectangleF?)null : new RectangleF(region.X, region.Y, region.Width, region.Height);
            pageView.Invalidate();
        }

        private async Task UpdateSelection()
        {
            if (selected == null) return;
            if (selected.Page >= 0 && selected.Page != page) await Navigate(selected.Page, zoom);
            RefreshHighlight();
            SetDetails("/" + selected.Type + "  ·  " + selected.Number + " " + selected.Generation + " R",
                "Mapped role  /" + selected.Role + Environment.NewLine +
                "Page  " + (selected.Page >= 0 ? (selected.Page + 1).ToString() : "Unresolved") + Environment.NewLine +
                "MCID  " + (selected.Mcid >= 0 ? selected.Mcid.ToString() : "Unresolved") + Environment.NewLine +
                "Overlay  " + (pageView.Highlight.HasValue ? "Marked rectangle" : "Unsupported geometry") +
                (selected.Role == "Figure" ? Environment.NewLine + "Figure description  " + (selected.Alt ?? "Missing") : "") +
                (selected.ActualText == null ? "" : Environment.NewLine + "Replacement text  " + selected.ActualText) +
                Environment.NewLine + selected.TableDetails + Environment.NewLine + Environment.NewLine +
                "Object dictionary" + Environment.NewLine + selected.Dictionary);
        }

        private void ShowOverview()
        {
            if (document == null) return;
            selected = null;
            tree.SelectedNode = null;
            RefreshHighlight();
            var snapshot = document.Snapshot;
            if (!CanInspect)
            {
                SetDetails("Viewing only", "Windows can display this PDF. Use Make OCR copy to save an image-only PDF for editing recognized text." +
                    Environment.NewLine + Environment.NewLine + "Pages  " + snapshot.PageCount + Environment.NewLine + Environment.NewLine +
                    snapshot.InspectionError);
                return;
            }
            SetDetails("Document overview", "PDF version  " + snapshot.Version + Environment.NewLine +
                "Title  " + (snapshot.Title ?? "Unavailable") + Environment.NewLine +
                "Language  " + (snapshot.Language ?? "Unavailable") + Environment.NewLine +
                "Pages  " + snapshot.PageCount + Environment.NewLine +
                "Logical structure  " + (snapshot.Tags.Length > 0 ? "Present" : "No accessibility tags") + Environment.NewLine +
                "Editable page text areas  " + pageView.TextAreas.Length + Environment.NewLine +
                (snapshot.Tags.Length == 0 ? PageTextStatus() + Environment.NewLine : "") +
                Environment.NewLine + "Catalog" + Environment.NewLine + snapshot.Catalog);
        }

        private async Task InspectObject()
        {
            if (busy || document == null) return;
            var pieces = query.Text.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int identifier;
            int generation = 0;
            if (pieces.Length < 1 || pieces.Length > 2 || !int.TryParse(pieces[0], out identifier) ||
                (pieces.Length == 2 && !int.TryParse(pieces[1], out generation)))
            {
                status.Text = "Enter an object number with an optional generation.";
                return;
            }
            await Perform("Resolving PDF object…", async delegate
            {
                SetDetails("Object " + identifier + " " + generation + " R",
                    await document.Text("object", Token, number: identifier, generation: generation));
                status.Text = "Object " + identifier + " " + generation + " R";
            });
        }

        private Task ShowFindings()
        {
            if (!CanInspect) return Task.FromResult(0);
            return Perform("Checking basic accessibility properties…", async delegate
            {
                SetDetails("Accessibility findings", await document.Text("findings", Token));
                status.Text = "Local accessibility checks complete.";
            });
        }

        private async Task SaveReport()
        {
            if (!CanInspect) return;
            using (var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json|HTML (*.html)|*.html|Markdown (*.md)|*.md" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                await Perform("Writing validation report…", async delegate
                {
                    var report = await document.Report(Token);
                    Reports.Write(dialog.FileName, Reports.Build(report, Path.GetExtension(dialog.FileName)));
                    status.Text = "Saved validation report.";
                });
            }
        }

        private async Task ExportDocument()
        {
            if (document == null || busy) return;
            using (var dialog = new SaveFileDialog
            {
                Title = "Export current page image or document text",
                Filter = "Current page PNG (*.png)|*.png|Current page JPEG (*.jpg)|*.jpg" +
                    (CanInspect ? "|Document text in Word (*.docx)|*.docx|Document text in HTML (*.html)|*.html|Plain document text (*.txt)|*.txt" : ""),
                FileName = Path.GetFileNameWithoutExtension(sourcePath),
                OverwritePrompt = false
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string file = dialog.FileName;
                int index = DocumentExport.IsImage(Path.GetExtension(file).ToLowerInvariant()) ? page : -1;
                await Perform("Exporting document…", async delegate
                {
                    await DocumentExport.Save(document, file, index, Token);
                    status.Text = "Exported " + Path.GetFileName(file);
                });
            }
        }

        private Task ShowPrivacy()
        {
            if (!CanInspect) return Task.FromResult(0);
            return Perform("Inspecting metadata and active content…", async delegate
            {
                SetDetails("Privacy inspection", await document.Text("privacy-text", Token));
                status.Text = "Privacy inspection complete.";
            });
        }

        private async Task MakeOcrCopy()
        {
            if (document == null || busy) return;
            if (document.Count > 0)
            {
                status.Text = "Save and reopen your draft before creating an OCR editing copy.";
                return;
            }
            using (var dialog = new SaveFileDialog { Title = "Save a new image-only PDF for OCR editing",
                Filter = "PDF documents (*.pdf)|*.pdf", DefaultExt = "pdf", OverwritePrompt = false,
                FileName = Path.GetFileNameWithoutExtension(sourcePath) + "-ocr-copy.pdf" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (MessageBox.Show(this, "Create an image-only copy of every page? The copy keeps the rendered appearance and drops the original tags, links, form fields, and text layer.",
                    "Create OCR editing copy", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                bool saved = false;
                await Perform("Rebuilding PDF pages for OCR…", async delegate
                {
                    await document.SaveOcrCopy(dialog.FileName, Token);
                    saved = true;
                });
                if (saved)
                {
                    await LoadDocument(dialog.FileName);
                    if (CanInspect && string.Equals(sourcePath, Path.GetFullPath(dialog.FileName), StringComparison.OrdinalIgnoreCase))
                        await RecognizePageText();
                }
            }
        }

        private Task ShowSuggestions()
        {
            if (!CanInspect) return Task.FromResult(0);
            return Perform("Analyzing supported content locally…", async delegate
            {
                SetDetails("Local suggestions", await document.Text("suggestions-text", Token));
                status.Text = "Local suggestion analysis complete.";
            });
        }

        private async Task RepairEof()
        {
            using (var input = new OpenFileDialog { Filter = "PDF documents (*.pdf)|*.pdf" })
            using (var output = new SaveFileDialog { Filter = "PDF documents (*.pdf)|*.pdf", DefaultExt = "pdf" })
            {
                input.Title = "Open a PDF missing its final EOF marker";
                if (input.ShowDialog(this) != DialogResult.OK) return;
                output.FileName = Path.GetFileNameWithoutExtension(input.FileName) + "-repaired.pdf";
                if (output.ShowDialog(this) != DialogResult.OK) return;
                await Perform("Restoring and verifying a PDF copy…", async delegate
                {
                    await SandboxDocument.Repair(input.FileName, output.FileName, Token);
                    status.Text = "Repaired and verified " + Path.GetFileName(output.FileName);
                });
            }
        }

        private Task EditFigure()
        {
            if (document == null || selected == null || selected.Role != "Figure")
            {
                status.Text = "Select a figure tag first.";
                return Task.FromResult(0);
            }
            var tag = selected;
            return EnterEdit("Figure alternate description", tag.Alt,
                text => new WorkerEdit { Kind = "alt", Number = tag.Number, Generation = tag.Generation, Value = text });
        }

        private Task EditActualText()
        {
            if (selected == null)
            {
                if (!CanInspect) return Task.FromResult(0);
                if (document.Snapshot.Tags.Length == 0)
                {
                    if (directTextAreas.Length == 0) return RecognizePageText();
                    ClearMarkup();
                    SetPageTextMode(true);
                    status.Text = PageTextStatus();
                }
                else status.Text = "Select a text tag for ActualText, or press Ctrl+E to edit visible page text.";
                return Task.FromResult(0);
            }
            var tag = selected;
            return EnterEdit("Tag replacement text (ActualText)", tag.ActualText,
                text => new WorkerEdit { Kind = "actual", Number = tag.Number, Generation = tag.Generation, Value = text });
        }

        private Task EditLanguage()
        {
            return document == null ? Task.FromResult(0) :
                EnterEdit("Document language (for example en-US)", document.Snapshot.Language,
                    text => new WorkerEdit { Kind = "language", Value = text });
        }

        private async Task EnterEdit(string title, string current, Func<string, WorkerEdit> command)
        {
            var text = Prompt(title, current);
            if (text != null) await ApplyEdit(command(text));
        }

        private string Prompt(string title, string current, int limit = 4096, bool multiline = false)
        {
            int buttonTop = multiline ? 168 : 49;
            using (var dialog = new Form { Text = title, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(400, buttonTop + 46), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false })
            {
                var value = new TextBox { Width = 375, Location = new Point(12, 14), AccessibleName = title, Text = current ?? "", MaxLength = limit };
                if (multiline)
                {
                    value.Multiline = value.AcceptsReturn = true;
                    value.Height = 140;
                    value.ScrollBars = ScrollBars.Vertical;
                }
                var save = new Button { Text = "OK", AutoSize = true,
                    Location = new Point(12, buttonTop), DialogResult = DialogResult.OK };
                var close = new Button { Text = "Cancel", AutoSize = true, Location = new Point(103, buttonTop), DialogResult = DialogResult.Cancel };
                dialog.Controls.Add(value);
                dialog.Controls.Add(save);
                dialog.Controls.Add(close);
                dialog.AcceptButton = save;
                dialog.CancelButton = close;
                ColorControl(dialog);
                StyleDialog(dialog);
                return dialog.ShowDialog(this) == DialogResult.OK ? value.Text : null;
            }
        }

        private void StyleDialog(Form dialog)
        {
            dialog.ShowIcon = false;
            dialog.HandleCreated += delegate { palette.ColorTitleBar(dialog, dark); };
        }

        private async Task GoToPage()
        {
            if (document == null) return;
            string answer = Prompt("Go to page", (page + 1).ToString());
            int target;
            if (answer == null) return;
            if (!int.TryParse(answer, out target) || target < 1 || target > document.Snapshot.PageCount)
            {
                status.Text = "Enter a page number within the document.";
                return;
            }
            await Navigate(target - 1, zoom);
        }

        private async Task Search()
        {
            if (!CanInspect) return;
            var term = Prompt("Find in supported tagged text", null);
            if (string.IsNullOrWhiteSpace(term)) return;
            await Perform("Searching supported tagged text…", async delegate
            {
                SetDetails("Tagged text search", await document.Text("search-text", Token, term));
                status.Text = "Tagged text search complete.";
            });
        }

        private async Task ShowThumbnails()
        {
            if (document == null) return;
            int first = Math.Max(0, page - 5);
            int target = -1;
            await Perform("Loading nearby page thumbnails…", async delegate
            {
                var images = await document.Thumbnails(first, 12, Token);
                try
                {
                    using (var dialog = new Form { Text = "Page thumbnails", ClientSize = new Size(555, 330),
                        StartPosition = FormStartPosition.CenterParent })
                    {
                        var list = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, AccessibleName = "Page thumbnails" };
                        for (int offset = 0; offset < images.Length; offset++)
                        {
                            int index = first + offset;
                            var button = new Button { Width = 125, Height = 135, Image = images[offset],
                                Text = "Page " + (index + 1), TextImageRelation = TextImageRelation.ImageAboveText,
                                AccessibleName = "Go to page " + (index + 1) };
                            button.Click += delegate { target = index; dialog.Close(); };
                            list.Controls.Add(button);
                        }
                        dialog.Controls.Add(list);
                        ColorControl(dialog);
                        StyleDialog(dialog);
                        dialog.ShowDialog(this);
                    }
                }
                finally { foreach (var image in images) image.Dispose(); }
            });
            if (target >= 0) await Navigate(target, zoom);
        }

        private Task MoveSelection(int direction)
        {
            if (selected == null) { status.Text = "Select a structure element first."; return Task.FromResult(0); }
            return ApplyEdit(new WorkerEdit { Kind = "move", Number = selected.Number, Generation = selected.Generation, Step = direction });
        }

        private Task ApplyEdit(WorkerEdit edit)
        {
            return ChangeDraft(() => document.Apply(edit, Token, page, zoom, rotation));
        }

        private Task ChangeHistory(bool forward)
        {
            if (document == null) return Task.FromResult(0);
            return ChangeDraft(() => document.ChangeHistory(forward, Token, page, zoom, rotation));
        }

        private Task ChangeDraft(Func<Task<DisplayPage>> operation)
        {
            return Perform("Updating the edit session…", async delegate
            {
                var previous = selected;
                var frame = await operation();
                ReplaceTree(previous);
                if (frame != null) Display(frame);
                if (selected != null) await UpdateSelection();
                else ShowOverview();
                status.Text = string.Format("{0} pending edit(s){1}", document.Count, document.CanRedo ? " · Redo available" : "");
            });
        }

        private async Task SaveChanges()
        {
            if (document == null || document.Count == 0) { status.Text = "Apply an edit before saving."; return; }
            using (var destination = new SaveFileDialog { Filter = "PDF document (*.pdf)|*.pdf", DefaultExt = "pdf",
                FileName = Path.GetFileNameWithoutExtension(sourcePath) + "-edited.pdf" })
            {
                if (destination.ShowDialog(this) != DialogResult.OK) return;
                await Perform("Verifying the PDF and page appearance…", async delegate
                {
                    if (string.Equals(sourcePath, Path.GetFullPath(destination.FileName), StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Choose a destination separate from the source.");
                    await document.Save(destination.FileName, Token);
                    status.Text = "Saved and verified " + Path.GetFileName(destination.FileName);
                });
            }
        }

        internal async Task Smoke(string input, string screenshot)
        {
            automated = true;
            var folder = Path.GetDirectoryName(Path.GetFullPath(screenshot));
            if (!welcome.Visible || tabs.Visible || viewerTools.Enabled || saveButton.Enabled)
                throw new InvalidDataException("Empty workspace state is inconsistent.");
            CaptureWindow(Path.Combine(folder, "workbench-welcome.png"));
            await LoadDocument(input);
            if (tree.Nodes.Count != 1 || document.Snapshot.PageCount != 1 || !details.Text.Contains("Engineering fixture"))
                throw new InvalidDataException("Desktop did not load the expected fixture.");
            tree.SelectedNode = tree.Nodes[0].Nodes[0];
            await UpdateSelection();
            if (!pageView.Highlight.HasValue || !details.Text.Contains("Mapped role  /Figure"))
                throw new InvalidDataException("Desktop did not display the figure highlight.");
            await Navigate(0, 1.25);
            if (!pageView.Highlight.HasValue || pageView.Width != 500)
                throw new InvalidDataException("Desktop zoom did not preserve selection geometry.");
            ShowOverview();
            await PickMarkedContent(new Point(115, 175));
            if (selected == null || selected.Role != "Figure") throw new InvalidDataException("Click-to-tag selection failed.");
            query.Text = "8 0";
            await InspectObject();
            if (!details.Text.Contains("/Diagram")) throw new InvalidDataException("Desktop object inspector failed.");
            await ShowFindings();
            if (!details.Text.Contains("PV-FIGURE") || !details.Text.Contains("8 0 R") || viewport.Width < 480 || details.Width < 180)
                throw new InvalidDataException("Findings or desktop pane sizing failed.");
            await ApplyEdit(new WorkerEdit { Kind = "alt", Number = selected.Number, Generation = selected.Generation, Value = "Teal figure" });
            await MoveSelection(1);
            if (tree.Nodes[0].Nodes[1].Tag != selected || !details.Text.Contains("FEFF"))
                throw new InvalidDataException("Desktop editing preview failed.");
            await ChangeHistory(false);
            if (tree.Nodes[0].Nodes[0].Tag != selected || !document.CanRedo)
                throw new InvalidDataException("Desktop undo failed.");
            await ChangeHistory(true);
            if (tree.Nodes[0].Nodes[1].Tag != selected)
                throw new InvalidDataException("Desktop redo failed.");
            await ShowPrivacy();
            if (!details.Text.Contains("/Author")) throw new InvalidDataException("Desktop privacy evidence missing.");
            await ShowSuggestions();
            if (!details.Text.Contains("Pagivault fixture")) throw new InvalidDataException("Desktop suggestion evidence missing.");
            await Navigate(0, 1.25, 90);
            if (!pageView.Highlight.HasValue || pageView.Width != 600) throw new InvalidDataException("Rotated overlay did not map.");
            await ArmPageTool("box");
            dragStart = new Point(88, 100);
            await UsePageTool(new Point(148, 186));
            if (document.Count != 3 || markupTool != null || pageView.Width != 600)
                throw new InvalidDataException("Visible markup did not apply in the rotated view.");
            await ChangeHistory(false);
            if (document.Count != 2) throw new InvalidDataException("Desktop Undo did not remove the visible edit.");
            await Navigate(0, 1.25, 0);
            var thumbnails = await document.Thumbnails(0, 1, CancellationToken.None);
            using (var thumbnail = thumbnails.Single())
                if (thumbnail.Width != 80 || thumbnail.Height != 96)
                    throw new InvalidDataException("Thumbnail dimensions differ from the fixture.");
            var search = await document.Text("search-text", CancellationToken.None, "Pagivault fixture");
            if (!search.Contains("9 0 R")) throw new InvalidDataException("Tagged text search did not return the original paragraph.");
            var first = activeTab;
            var second = Path.Combine(folder, "workspace-second.pdf");
            File.Copy(input, second);
            await LoadDocument(second);
            if (tabs.TabCount != 2 || document.Count != 0) throw new InvalidDataException("Independent document tab failed.");
            await ActivateTab(first);
            if (document.Count != 2 || selected == null || selected.Number != 8)
                throw new InvalidDataException("Document tab did not preserve edit and selection state.");
            var destination = Path.Combine(folder, "workspace-edited.pdf");
            await document.Save(destination, CancellationToken.None);
            var reopened = await SandboxDocument.Open(ClassicPdf.ReadFile(destination), CancellationToken.None);
            if (reopened.Snapshot.Tags[0].Children[1].Alt != "Teal figure")
                throw new InvalidDataException("The desktop edit session did not survive isolated export.");
            await UpdateSelection();
            await Navigate(0, 1);
            await Task.Delay(180);
            if (pageView.Transition != 0 || !saveButton.Enabled || documentState.Text != "2 draft edit(s)")
                throw new InvalidDataException("Workspace transition or draft status did not settle.");
            CaptureWindow(screenshot);
            dark = false;
            ApplyTheme();
            if (tabs.SelectedTab.AccessibilityObject.Role != AccessibleRole.PageTab ||
                (tabs.SelectedTab.AccessibilityObject.State & AccessibleStates.Selected) == 0 ||
                details.ForeColor != palette.Text || !details.Text.Contains("Mapped role  /Figure"))
                throw new InvalidDataException("Light theme lost active tab or inspector state.");
            CaptureWindow(Path.Combine(folder, "workbench-light.png"));
            dark = !SystemInformation.HighContrast;
            ApplyTheme();
            await ApplyEdit(new WorkerEdit { Kind = "note", Page = 0, X = 0.16, Y = 0.20, Value = "Reviewed in Pagivault" });
            await ArmPageTool("box");
            dragStart = new Point(59, 81);
            await UsePageTool(new Point(283, 121));
            await Task.Delay(180);
            CaptureWindow(Path.Combine(folder, "workbench-page-markup.png"));
            await TogglePageText();
            var area = pageView.TextAreas.Single();
            await UsePageTool(Point.Round(new PointF(area.X + area.Width / 2, area.Y + area.Height / 2)));
            if (inlineText == null || inlineText.Text != "Pagivault fixture")
                throw new InvalidDataException("Clicking a detected text area did not start inline editing.");
            inlineText.Text = "Pagivault edit";
            await CommitInlineText(area);
            if (inlineText != null || pageView.TextAreas.Single().Text != "Pagivault edit")
                throw new InvalidDataException("Inline text commit did not update the displayed text area.");
            tree.Focus();
            var selectedRow = tree.SelectedNode.Bounds;
            using (var image = new Bitmap(tree.Width, tree.Height))
            {
                tree.DrawToBitmap(image, tree.ClientRectangle);
                if (!palette.HighContrast &&
                    image.GetPixel(tree.Width - 7, selectedRow.Y + 4).ToArgb() != palette.Selection.ToArgb())
                    throw new InvalidDataException("Focused tree selection did not paint the full row with the workspace palette.");
            }
            await Task.Delay(180);
            CaptureWindow(Path.Combine(folder, "workbench-direct-text.png"));
            var fallback = Path.Combine(folder, "viewing-only-417kb.pdf");
            if (File.Exists(fallback))
            {
                await LoadDocument(fallback);
                if (CanInspect || documentState.Text != "Viewing only" || !viewerTools.Enabled ||
                    !editTextButton.Enabled || editTextButton.Text != "Make OCR copy…" || !exportButton.Enabled || zoom >= 1 ||
                    !details.Text.Contains("Windows can display this PDF"))
                    throw new InvalidDataException("The viewing-only document did not expose its supported desktop workflow.");
            }
            var untagged = Path.Combine(folder, "untagged-text.pdf");
            if (File.Exists(untagged))
            {
                await LoadDocument(untagged);
                if (!CanInspect || tree.Nodes.Count != 0 || !editTextMode || !editTextButton.Enabled || pageView.TextAreas.Length != 3)
                    throw new InvalidDataException("The untagged document did not expose automatic page text editing.");
                var line = pageView.TextAreas[1];
                await UsePageTool(Point.Round(new PointF(line.X + line.Width / 2, line.Y + line.Height / 2)));
                if (inlineText == null || inlineText.Text != "Second line visible")
                    throw new InvalidDataException("Clicking untagged text did not open the inline editor.");
                inlineText.Text = "Edited line";
                await CommitInlineText(line);
                await Task.Delay(180);
                CaptureWindow(Path.Combine(folder, "workbench-untagged-text.png"));
            }
            var scanned = Path.Combine(folder, "scanned-edit-source.pdf");
            if (File.Exists(scanned))
            {
                await LoadDocument(scanned);
                if (directTextAreas.Length != 0 || editTextMode)
                    throw new InvalidDataException("Raster fixture unexpectedly entered direct page text mode.");
                await TogglePageText();
                var line = pageView.TextAreas.Single(item => item.Text.Equals("SCANNED ENGLISH TEXT", StringComparison.OrdinalIgnoreCase));
                if (!line.FromOcr || !editTextMode)
                    throw new InvalidDataException("Edit page text did not switch to OCR.");
                await UsePageTool(Point.Round(new PointF(line.X + line.Width / 2, line.Y + line.Height / 2)));
                if (inlineText == null || inlineText.Text != line.Text) throw new InvalidDataException("The OCR line did not open inline.");
                inlineText.Text = "Revised English line";
                await CommitInlineText(line);
                if (pageView.TextAreas.Single(item => item.Id == line.Id).Text != "Revised English line")
                    throw new InvalidDataException("The OCR line did not update after preview.");
                await Navigate(1, zoom);
                if (!pageView.TextAreas.Any(item => item.FromOcr &&
                    item.Text.Equals("SCANNED ENGLISH TEXT", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("OCR mode did not detect text on the next page.");
                await Navigate(0, zoom);
                if (pageView.TextAreas.Single(item => item.Id == line.Id).Text != "Revised English line")
                    throw new InvalidDataException("OCR edit did not survive navigating back to the edited page.");
                await Task.Delay(180);
                CaptureWindow(Path.Combine(folder, "workbench-ocr-edit.png"));
            }
            var mixed = Path.Combine(folder, "mixed-text-source.pdf");
            if (File.Exists(mixed))
            {
                await LoadDocument(mixed);
                var native = pageView.TextAreas.Single(item => !item.FromOcr && item.Text == "Direct PDF line");
                if (!editTextMode || !pageView.TextAreas.Any(item => item.FromOcr && item.Text == "SCANNED ENGLISH TEXT") ||
                    TextAt(Point.Round(new PointF(native.X + native.Width / 2, native.Y + native.Height / 2))).FromOcr)
                    throw new InvalidDataException("Mixed editing did not expose the native and scanned text together.");
                var ocr = pageView.TextAreas.Single(item => item.FromOcr && item.Text == "SCANNED ENGLISH TEXT");
                EditInline(ocr);
                inlineText.Text = "Edited scanned text";
                await CommitInlineText(ocr);
                EditInline(native);
                inlineText.Text = "Direct edit";
                await CommitInlineText(native);
                if (!pageView.TextAreas.Any(item => item.FromOcr && item.Text == "Edited scanned text") ||
                    !pageView.TextAreas.Any(item => !item.FromOcr && item.Text == "Direct edit"))
                    throw new InvalidDataException("Mixed edits did not remain visible together.");
                await Task.Delay(180);
                CaptureWindow(Path.Combine(folder, "workbench-mixed-text.png"));
            }
            Console.WriteLine("Desktop smoke passed: welcome, dark/light styling, document tabs, visible markup and undo, isolated rendering, overlays, zoom/rotation, thumbnails, search, validation and verified Save As.");
        }

        private void CaptureWindow(string screenshot)
        {
            const uint renderFullContent = 2;
            Refresh();
            using (var image = new Bitmap(Width, Height))
            {
                bool captured;
                using (var graphics = Graphics.FromImage(image))
                {
                    var dc = graphics.GetHdc();
                    try { captured = PrintWindow(Handle, dc, renderFullContent); }
                    finally { graphics.ReleaseHdc(dc); }
                }
                // Hidden test launches can report success with an empty compositor surface.
                if (!captured || ((image.GetPixel(image.Width / 2, image.Height / 10).ToArgb() |
                    image.GetPixel(image.Width / 2, image.Height / 2).ToArgb()) & 0x00ffffff) == 0)
                    DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                using (var target = new FileStream(screenshot, FileMode.CreateNew))
                    image.Save(target, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    }

    internal sealed class PageView : Control
    {
        private Bitmap pixels;
        private readonly System.Diagnostics.Stopwatch animation = new System.Diagnostics.Stopwatch();
        internal RectangleF? Highlight { get; set; }
        internal Rectangle? DraftBounds { get; set; }
        internal TextArea[] TextAreas = new TextArea[0];
        internal bool ShowTextAreas { get; set; }
        internal Color Tint { get; set; }
        internal int Transition { get; private set; }

        internal PageView()
        {
            DoubleBuffered = true;
            AccessibleName = "Rendered PDF page";
        }

        internal void Replace(Bitmap image, bool animate = false)
        {
            if (pixels != null) pixels.Dispose();
            pixels = image;
            Highlight = null;
            Size = image == null ? Size.Empty : image.Size;
            Transition = animate && image != null ? 40 : 0;
            if (Transition > 0) animation.Restart();
            Invalidate();
        }

        internal void AdvanceTransition()
        {
            if (Transition == 0) return;
            double fraction = Math.Min(1d, animation.Elapsed.TotalMilliseconds / 155d);
            Transition = (int)(40 * (1d - fraction) * (1d - fraction));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (pixels == null) return;
            e.Graphics.DrawImageUnscaled(pixels, Point.Empty);
            if (Transition > 0)
                using (var veil = new SolidBrush(Color.FromArgb(Transition, Tint)))
                    e.Graphics.FillRectangle(veil, e.ClipRectangle);
            if (Highlight.HasValue)
            {
                var box = Highlight.Value;
                using (var fill = new SolidBrush(Color.FromArgb(25, 3, 166, 145))) e.Graphics.FillRectangle(fill, box);
                using (var border = new Pen(Color.FromArgb(5, 136, 118), 2))
                    e.Graphics.DrawRectangle(border, box.X, box.Y, box.Width, box.Height);
            }
            if (DraftBounds.HasValue)
                using (var border = new Pen(Color.FromArgb(5, 136, 118), 2) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                    e.Graphics.DrawRectangle(border, DraftBounds.Value);
            if (ShowTextAreas)
                using (var direct = new Pen(SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(34, 95, 166))
                    { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                using (var ocr = new Pen(SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(150, 86, 16))
                    { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                    foreach (var area in TextAreas)
                        if (area.Bounds.IntersectsWith(e.ClipRectangle))
                            e.Graphics.DrawRectangle(area.FromOcr ? ocr : direct, area.X, area.Y, area.Width, area.Height);
        }
    }
}
