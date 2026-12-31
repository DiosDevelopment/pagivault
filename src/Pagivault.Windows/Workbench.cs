using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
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
            ShowLines = false, FullRowSelect = true, AllowDrop = true, DrawMode = TreeViewDrawMode.OwnerDrawAll, ItemHeight = 27 };
        private readonly WorkspaceCanvas viewport = new WorkspaceCanvas { Dock = DockStyle.Fill, AutoScroll = true };
        private readonly PageView pageView = new PageView { Location = new Point(16, 16) };
        private readonly TextBox details = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical, WordWrap = true,
            AccessibleName = "PDF inspection details" };
        private readonly TextBox query = new TextBox { Width = 75, AccessibleName = "PDF object number" };
        private readonly Panel findingsPanel = new Panel { Dock = DockStyle.Top, Height = 155, Visible = false, Tag = "pane" };
        private readonly ListBox findingsList = new ListBox { Dock = DockStyle.Fill, FormattingEnabled = true,
            IntegralHeight = false, AccessibleName = "Accessibility findings" };
        private readonly Button findingTarget = new Button { Text = "Go to evidence", Dock = DockStyle.Bottom, Height = 28,
            Enabled = false, AccessibleName = "Go to selected finding evidence" };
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
        private bool choosingTag;
        private TreeNode draggedTag, dropTag;
        private bool dropAfter;
        private int lastDragScroll;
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
            tree.ItemDrag += BeginTagDrag;
            tree.DragEnter += UpdateTagDrag;
            tree.DragOver += UpdateTagDrag;
            tree.DragLeave += delegate { SetTagDrop(null, false); };
            tree.DragDrop += async delegate(object sender, DragEventArgs e)
            {
                await DropTagAt(tree.PointToClient(new Point(e.X, e.Y)));
            };
            tree.NodeMouseClick += delegate(object sender, TreeNodeMouseClickEventArgs e)
            {
                if (e.Button == MouseButtons.Right) tree.SelectedNode = e.Node;
            };
            tree.AfterSelect += async delegate
            {
                selected = tree.SelectedNode == null ? null : tree.SelectedNode.Tag as TagSnapshot;
                if (document != null && !busy && !choosingTag) await UpdateSelection();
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
                if (!busy && e.Button == MouseButtons.Left && UsesPageDrag(markupTool))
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
            findingsPanel.Controls.Add(findingsList);
            findingsPanel.Controls.Add(findingTarget);
            detailPane.Controls.Add(findingsPanel);
            findingsList.Format += delegate(object sender, ListControlConvertEventArgs e)
            {
                var finding = (Finding)e.ListItem;
                e.Value = finding.Level + " · " + finding.Rule +
                    (finding.Page.HasValue ? " · Page " + finding.Page.Value : "");
            };
            findingsList.SelectedIndexChanged += delegate
            {
                var finding = findingsList.SelectedItem as Finding;
                findingTarget.Enabled = finding != null && (finding.Object != null || finding.Page.HasValue);
                if (finding != null)
                    details.Text = DocumentAnalysis.RenderFinding(finding) + Environment.NewLine + Environment.NewLine + Reports.Scope;
            };
            findingTarget.Click += async delegate { await NavigateFinding(); };
            findingsList.DoubleClick += async delegate { await NavigateFinding(); };
            findingsList.KeyDown += async delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                await NavigateFinding();
            };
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
            findButton = Add(viewerTools, "Find", Search, "Find in PDF text (Ctrl+F)");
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
            AddMenu(file, "Export semantic &HTML…", ExportSemanticHtml);
            AddMenu(file, "&Export as…", ExportDocument);
            AddMenu(file, "Make an &OCR editing copy…", MakeOcrCopy);
            AddMenu(file, "Save searchable &scan…", () => SaveSearchableScan(false));
            AddMenu(file, "Save scan with searchable current &page…", () => SaveSearchableScan(true));
            AddMenu(file, "Save a searchable scan &region…", () => ArmPageTool("searchable-region"));
            AddMenu(file, "&Close document", CloseTab, Keys.Control | Keys.W);
            menu.Items.Add(file);
            var edits = editMenu = new ToolStripMenuItem("&Edit");
            AddMenu(edits, "Edit &page text", TogglePageText, Keys.Control | Keys.E);
            AddMenu(edits, "Show &OCR text only", RecognizePageText, Keys.Control | Keys.Shift | Keys.E);
            AddMenu(edits, "&Replace text in area…", () => ArmPageTool("region"), Keys.Control | Keys.Shift | Keys.R);
            AddMenu(edits, "Add chapter bookmark…", AddChapter);
            edits.DropDownItems.Add(new ToolStripSeparator());
            AddMenu(edits, "Figure &description", EditFigure);
            AddMenu(edits, "Change &heading level…", EditHeadingLevel);
            AddMenu(edits, "Change tag &role…", EditTagRole);
            AddMenu(edits, "Replace tag roles…", ReplaceTagRoles);
            AddMenu(edits, "Change multiple heading levels…", EditHeadingLevels);
            AddMenu(edits, "Change table header &scope…", EditHeaderScope);
            AddMenu(edits, "Change table cell &span…", EditCellSpan);
            AddMenu(edits, "Assign table &headers…", EditCellHeaders);
            AddMenu(edits, "Restore missing ParentTree &owner", RepairParentOwner);
            AddMenu(edits, "Restore missing Form owner…", RepairFormOwner);
            AddMenu(edits, "Restore missing annotation owner…", RepairAnnotationOwner);
            AddMenu(edits, "Repair form widget association…", RepairWidgetAssociation);
            AddMenu(edits, "Associate link annotation…", () => BindLinkAnnotation(false));
            AddMenu(edits, "Move link annotation to selected tag…", () => BindLinkAnnotation(true));
            AddMenu(edits, "Edit link alternate text…", EditLinkAlternateText);
            AddMenu(edits, "Edit link annotation description…", EditLinkAnnotationDescription);
            AddMenu(edits, "Change page tab order…", EditAnnotationTabOrder);
            AddMenu(edits, "Move annotation in tab order…", MoveAnnotationTabOrder);
            AddMenu(edits, "Move tag to a &container…", ReparentStructureTag);
            AddMenu(edits, "Wrap tag in a new container…", WrapStructureLeaf);
            AddMenu(edits, "Split section before selected tag", SplitSectionBeforeSelection);
            AddMenu(edits, "Merge section with next", MergeSectionWithNext);
            AddMenu(edits, "Unwrap single-child container", UnwrapStructureContainer);
            AddMenu(edits, "Remove empty section tag", RemoveEmptyStructureContainer);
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
            AddMenu(view, "Find in PDF &text", Search, Keys.Control | Keys.F);
            AddMenu(view, "Page thum&bnails", ShowThumbnails);
            AddMenu(view, "Expand or collapse &structure by category…", ChooseStructureCategory);
            AddMenu(view, "Find tag &type…", FindStructureTagType);
            var jump = new ToolStripMenuItem("Go to tagged &element");
            foreach (string category in new[] { "Headings", "Links", "Tables", "Form fields" })
            {
                string label = category;
                AddMenu(jump, label + "…", () => ChooseStructureTag(label));
            }
            view.DropDownItems.Add(jump);
            AddMenu(view, "Preview tagged &reading order", PreviewSemanticReadingOrder);
            AddMenu(view, "Preview semantic HTML…", PreviewSemanticHtml);
            AddMenu(view, "Review &page reading order\u2026", ReviewTaggedPages);
            AddMenu(view, "Compare page reading orders…", ComparePageReadingOrders);
            AddMenu(view, "Review document reading order…", ReviewDocumentReadingOrder);
            AddMenu(view, "Read tagged text &aloud…", () => ReadTaggedTextAloud());
            AddMenu(view, "PDF &chapters…", ShowChapters);
            AddMenu(view, "Fit &page", () => FitPage(false));
            AddMenu(view, "Fit &width", () => FitPage(true));
            AddMenu(view, "&Rotate page", () => Navigate(page, zoom, (rotation + 90) % 360));
            menu.Items.Add(view);
            var assist = new ToolStripMenuItem("&Tools");
            AddMenu(assist, "Inspect image &DPI…", InspectImageDpi);
            AddMenu(assist, "Inspect PDF page image DPI", InspectPageImageDpi);
            AddMenu(assist, "Inspect all PDF image DPI", InspectDocumentImageDpi);
            AddMenu(assist, "Recognize te&xt in an area…", () => ArmPageTool("recognize-region"));
            AddMenu(assist, "Browse PDF &objects…", BrowsePdfObjects);
            AddMenu(assist, "Inspect table &grid", InspectTableGrid);
            AddMenu(assist, "Export tagged table…", ExportTaggedTable);
            AddMenu(assist, "Inspect page &ParentTree", InspectPageParentTree);
            AddMenu(assist, "Inspect &Form ParentTree", InspectFormParents);
            AddMenu(assist, "Inspect &annotation ownership", InspectAnnotationParents);
            AddMenu(assist, "Inspect annotation tab order", InspectAnnotationTabOrder);
            AddMenu(assist, "Inspect form accessibility", InspectFormAccessibility);
            AddMenu(assist, "Review annotation keyboard sequence…", ReviewAnnotationKeyboardOrder);
            AddMenu(assist, "Inspect page &marked content", InspectMarkedContent);
            AddMenu(assist, "Find orphaned structure tags", InspectOrphanTags);
            AddMenu(assist, "Inspect tag associated files", InspectTagAssociatedFiles);
            AddMenu(assist, "Inspect tag attributes", InspectTagAttributes);
            AddMenu(assist, "Inspect tag role mapping", InspectTagRoleMap);
            AddMenu(assist, "&Compare accessibility findings…", PickFindingsBaseline);
            AddMenu(assist, "Run accessibility &review profile…", PickReviewProfile);
            AddMenu(assist, "Privacy &inspection", ShowPrivacy);
            AddMenu(assist, "Local &suggestions", ShowSuggestions);
            AddMenu(assist, "Preview &automatic tags\u2026", PreviewAutoTags);
            AddMenu(assist, "Restore missing &EOF marker", RepairEof);
            menu.Items.Add(assist);
            var context = new ContextMenuStrip();
            AddMenu(context.Items, "Figure description", EditFigure);
            AddMenu(context.Items, "Change heading level…", EditHeadingLevel);
            AddMenu(context.Items, "Change tag role…", EditTagRole);
            AddMenu(context.Items, "Change table header scope…", EditHeaderScope);
            AddMenu(context.Items, "Change table cell span…", EditCellSpan);
            AddMenu(context.Items, "Assign table headers…", EditCellHeaders);
            AddMenu(context.Items, "Restore missing ParentTree owner", RepairParentOwner);
            AddMenu(context.Items, "Restore missing Form owner…", RepairFormOwner);
            AddMenu(context.Items, "Restore missing annotation owner…", RepairAnnotationOwner);
            AddMenu(context.Items, "Associate link annotation…", () => BindLinkAnnotation(false));
            AddMenu(context.Items, "Move link annotation to selected tag…", () => BindLinkAnnotation(true));
            AddMenu(context.Items, "Edit link alternate text…", EditLinkAlternateText);
            AddMenu(context.Items, "Edit link annotation description…", EditLinkAnnotationDescription);
            AddMenu(context.Items, "Move tag to a container…", ReparentStructureTag);
            AddMenu(context.Items, "Split section before selected tag", SplitSectionBeforeSelection);
            AddMenu(context.Items, "Merge section with next", MergeSectionWithNext);
            AddMenu(context.Items, "Wrap tag in a new container…", WrapStructureLeaf);
            AddMenu(context.Items, "Unwrap single-child container", UnwrapStructureContainer);
            AddMenu(context.Items, "Remove empty section tag", RemoveEmptyStructureContainer);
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
            if (palette == null || (palette.HighContrast && e.Node != dropTag)) { e.DrawDefault = true; return; }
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
            if (e.Node == dropTag && left < bounds.Right - 3)
                using (var pen = new Pen(active && palette.HighContrast ? palette.OnAccent : palette.Accent, 2))
                {
                    int y = dropAfter ? bounds.Bottom - 2 : bounds.Top + 1;
                    e.Graphics.DrawLine(pen, left, y, bounds.Right - 3, y);
                }
        }

        private void BeginTagDrag(object sender, ItemDragEventArgs e)
        {
            var node = e.Item as TreeNode;
            var parent = node == null || node.Parent == null ? null : node.Parent.Tag as TagSnapshot;
            if (e.Button != MouseButtons.Left || !CanInspect || busy || parent == null ||
                !PdfEdits.CanReorderChildren(parent.Role) || node.Parent.Nodes.Count < 2) return;
            draggedTag = node;
            lastDragScroll = Environment.TickCount;
            try { tree.DoDragDrop("Pagivault logical structure", DragDropEffects.Move); }
            finally
            {
                draggedTag = null;
                SetTagDrop(null, false);
            }
        }

        private void UpdateTagDrag(object sender, DragEventArgs e)
        {
            var point = tree.PointToClient(new Point(e.X, e.Y));
            if (draggedTag != null && tree.ClientRectangle.Contains(point) &&
                unchecked((uint)(Environment.TickCount - lastDragScroll)) >= 140 && tree.TopNode != null)
            {
                var top = tree.TopNode;
                var next = point.Y < tree.ItemHeight ? top.PrevVisibleNode :
                    point.Y >= tree.ClientSize.Height - tree.ItemHeight ? top.NextVisibleNode : null;
                if (next != null) { tree.TopNode = next; lastDragScroll = Environment.TickCount; }
            }
            bool after;
            var target = TagDropTarget(point, out after);
            SetTagDrop(target, after);
            e.Effect = target == null ? DragDropEffects.None : DragDropEffects.Move;
        }

        private TreeNode TagDropTarget(Point point, out bool after)
        {
            after = false;
            if (draggedTag == null || draggedTag.TreeView != tree || busy || !tree.ClientRectangle.Contains(point)) return null;
            for (var node = tree.TopNode; node != null && node.Bounds.Top <= point.Y; node = node.NextVisibleNode)
            {
                var bounds = node.Bounds;
                if (bounds.Height <= 0) return null;
                if (point.Y >= bounds.Bottom) continue;
                if (node == draggedTag || node.Parent == null || node.Parent != draggedTag.Parent) return null;
                after = point.Y - bounds.Top >= bounds.Height / 2;
                if (after ? node.NextNode == draggedTag : node.PrevNode == draggedTag) return null;
                return node;
            }
            return null;
        }

        private void SetTagDrop(TreeNode node, bool after)
        {
            if (dropTag == node && dropAfter == after) return;
            dropTag = node;
            dropAfter = after;
            tree.Invalidate();
        }

        private Task DropTagAt(Point point)
        {
            bool after;
            var targetNode = TagDropTarget(point, out after);
            SetTagDrop(null, false);
            if (targetNode == null) return Task.FromResult(0);
            var source = (TagSnapshot)draggedTag.Tag;
            var target = (TagSnapshot)targetNode.Tag;
            choosingTag = true;
            try { tree.SelectedNode = draggedTag; }
            finally { choosingTag = false; }
            return ApplyEdit(new WorkerEdit { Kind = after ? "move-after" : "move-before", Number = source.Number,
                Generation = source.Generation, TargetNumber = target.Number, TargetGeneration = target.Generation });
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
            findingsPanel.Enabled = inspectable;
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
            findingsPanel.Visible = false;
            if (findingsList.Items.Count != 0) findingsList.Items.Clear();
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
                selected = null;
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

        private async Task ChooseStructureCategory()
        {
            if (busy || !CanInspect) return;
            if (tree.Nodes.Count == 0)
            {
                status.Text = "This PDF has no resolved structure tags.";
                return;
            }
            string[] categories = { "Headings", "Tables", "Lists", "Figures", "Links", "Form fields", "Sections", "All tags" };
            using (var dialog = new Form { Text = "Structure category", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(356, 95), FormBorderStyle = FormBorderStyle.FixedDialog, Font = Font,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false })
            {
                var category = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Structure category",
                    Width = 330, Location = new Point(12, 12) };
                category.Items.AddRange(categories);
                category.SelectedIndex = 0;
                var expand = new Button { Text = "&Expand matches", Size = new Size(113, 28),
                    Location = new Point(12, 51), DialogResult = DialogResult.Yes };
                var collapse = new Button { Text = "&Collapse matches", Size = new Size(117, 28),
                    Location = new Point(133, 51), DialogResult = DialogResult.No };
                var cancelChoice = new Button { Text = "Cancel", Size = new Size(81, 28),
                    Location = new Point(258, 51), DialogResult = DialogResult.Cancel };
                dialog.Controls.AddRange(new Control[] { category, expand, collapse, cancelChoice });
                dialog.AcceptButton = expand;
                dialog.CancelButton = cancelChoice;
                ColorControl(dialog);
                StyleDialog(dialog);
                var choice = dialog.ShowDialog(this);
                if (choice != DialogResult.Yes && choice != DialogResult.No) return;
                string label = (string)category.SelectedItem;
                await Perform("Updating the structure tree…", () =>
                {
                    ChangeStructureCategory(label, choice == DialogResult.Yes);
                    return Task.FromResult(0);
                });
            }
            if (selected != null) await UpdateSelection();
        }

        private void ChangeStructureCategory(string category, bool expand)
        {
            var matches = Nodes(tree.Nodes).Where(node => MatchesCategory(((TagSnapshot)node.Tag).Role, category)).ToArray();
            tree.BeginUpdate();
            try
            {
                foreach (var node in matches)
                {
                    if (!expand)
                    {
                        if (node.IsExpanded) node.Collapse();
                        continue;
                    }
                    for (var ancestor = node.Parent; ancestor != null; ancestor = ancestor.Parent) ancestor.Expand();
                    node.ExpandAll();
                }
            }
            finally { tree.EndUpdate(); }
            status.Text = matches.Length == 0 ? "No " + category.ToLowerInvariant() + " tags were resolved." :
                (expand ? "Expanded " : "Collapsed ") + matches.Length + " matching tag(s).";
        }

        private static bool MatchesCategory(string role, string category)
        {
            switch (category)
            {
                case "Headings": return role == "H" || PdfEdits.IsHeading(role);
                case "Tables": return role == "Table";
                case "Lists": return role == "L";
                case "Figures": return role == "Figure";
                case "Links": return role == "Link";
                case "Form fields": return role == "Form";
                case "Sections": return role == "Part" || role == "Sect" || role == "Div";
                default: return category == "All tags";
            }
        }

        private async Task FindStructureTagType()
        {
            if (busy || !CanInspect) return;
            string input = Prompt("Find tag type or mapped role", null, 1024);
            if (string.IsNullOrWhiteSpace(input) || input.Trim() == "/") return;
            string query = DocumentAnalysis.TagTypeQuery(input);
            var matches = Nodes(tree.Nodes).Where(node =>
            {
                var tag = (TagSnapshot)node.Tag;
                return DocumentAnalysis.MatchesTagType(tag.Type, tag.Role, query);
            }).ToArray();
            if (matches.Length == 0)
            {
                status.Text = "No structure tag matched /" + query + ".";
                return;
            }
            await PickStructureTag(matches, "Matching structure tags");
        }

        private Task AddChapter()
        {
            if (!CanInspect || busy) return Task.FromResult(0);
            string title = Prompt("Chapter title for page " + (page + 1), null, 200);
            return string.IsNullOrWhiteSpace(title) ? Task.FromResult(0) :
                ApplyEdit(new WorkerEdit { Kind = "add-chapter", Page = page, Value = title.Trim() });
        }

        private async Task ShowChapters()
        {
            if (!CanInspect || busy) return;
            PdfChapter[] chapters = null;
            await Perform("Reading PDF chapters…", async delegate
            {
                chapters = WorkerWire.Deserialize<PdfChapter[]>(await document.Text("chapters", Token));
            });
            if (chapters == null) return;
            if (chapters.Length == 0) { status.Text = "This PDF has no chapter bookmarks."; return; }
            int? destination = null;
            using (var dialog = new Form { Text = "PDF chapters", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(530, 340), MinimumSize = new Size(390, 220), Font = Font, ShowInTaskbar = false })
            {
                var choices = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true,
                    FormattingEnabled = true, AccessibleName = "Chapter bookmarks" };
                choices.Format += (sender, args) =>
                {
                    var chapter = (PdfChapter)args.ListItem;
                    args.Value = new string(' ', chapter.Depth * 3) + chapter.Title + "  ·  " +
                        (chapter.Page.HasValue ? "Page " + chapter.Page.Value : "No local destination");
                };
                choices.Items.AddRange(chapters);
                var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 45, Padding = new Padding(6) };
                var go = new Button { Text = "Go to page", AutoSize = true, DialogResult = DialogResult.OK };
                var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
                choices.SelectedIndexChanged += delegate
                {
                    var chapter = choices.SelectedItem as PdfChapter;
                    go.Enabled = chapter != null && chapter.Page.HasValue;
                };
                choices.DoubleClick += delegate { go.PerformClick(); };
                choices.SelectedIndex = 0;
                footer.Controls.AddRange(new Control[] { go, close });
                dialog.Controls.Add(choices);
                dialog.Controls.Add(footer);
                dialog.AcceptButton = go;
                dialog.CancelButton = close;
                ColorControl(dialog);
                StyleDialog(dialog);
                if (dialog.ShowDialog(this) == DialogResult.OK) destination = ((PdfChapter)choices.SelectedItem).Page;
            }
            if (destination.HasValue) await Navigate(destination.Value - 1, zoom);
        }

        private async Task InspectImageDpi()
        {
            if (busy) return;
            string file;
            using (var picker = new OpenFileDialog { Title = "Choose an image to inspect",
                Filter = "Supported images|*.tif;*.tiff;*.btf;*.jpg;*.jpeg;*.png;*.bmp;*.gif|All files|*.*" })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                file = picker.FileName;
            }
            ImageResolutionReport report = null;
            await Perform("Reading image resolution metadata…", async delegate
            {
                var bytes = await Task.Run(() => ClassicPdf.ReadFile(file), Token);
                report = await WorkerWire.Request<ImageResolutionReport>("image-info", null, bytes, null, Token);
            });
            if (report == null) return;
            var text = new StringBuilder(Path.GetFileName(file)).AppendLine().AppendLine(report.Format);
            foreach (var frame in report.Frames)
            {
                text.AppendLine().Append("Frame ").Append(frame.Frame).Append("  ·  ").Append(frame.Width).Append(" × ")
                    .Append(frame.Height).AppendLine(" pixels");
                if (frame.Source == null) text.AppendLine("Physical resolution unspecified");
                else text.Append(frame.Source).Append("  ·  ").AppendLine(FormatImageDpi(frame.DpiX, frame.DpiY));
                if (frame.ExifDpiX.HasValue || frame.ExifDpiY.HasValue)
                    text.Append("EXIF  ·  ").AppendLine(FormatImageDpi(frame.ExifDpiX, frame.ExifDpiY));
            }
            using (var dialog = new Form { Text = "Image resolution", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(490, 305), MinimumSize = new Size(350, 200), ShowInTaskbar = false, Font = Font })
            {
                var body = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical, AccessibleName = "Image resolution metadata", Text = text.ToString() };
                var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 45, Padding = new Padding(6) };
                var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
                footer.Controls.Add(close);
                dialog.Controls.Add(body);
                dialog.Controls.Add(footer);
                dialog.CancelButton = close;
                ColorControl(dialog);
                StyleDialog(dialog);
                dialog.ShowDialog(this);
            }
        }

        private static string FormatImageDpi(double? x, double? y)
        {
            return (x.HasValue ? x.Value.ToString("0.####") : "unspecified") + " × " +
                (y.HasValue ? y.Value.ToString("0.####") : "unspecified") + " DPI";
        }

        private Task InspectPageImageDpi()
        {
            if (!CanInspect || busy) return Task.FromResult(0);
            return Perform("Calculating image DPI from page placements…", async delegate
            {
                var report = WorkerWire.Deserialize<PdfImageDpiReport>(await document.Text("pdf-image-dpi", Token, page: page));
                var text = new StringBuilder();
                foreach (var image in report.Images)
                {
                    text.Append(image.Image).Append("  ·  ").Append(image.Width).Append(" × ").Append(image.Height).AppendLine(" pixels");
                    text.Append(image.WidthInches.ToString("0.######")).Append(" × ").Append(image.HeightInches.ToString("0.######"))
                        .Append(" in  ·  ").AppendLine(FormatImageDpi(image.DpiX, image.DpiY));
                    text.Append("Content ").Append(image.Scope).Append(" at byte ").AppendLine(image.Offset.ToString()).AppendLine();
                }
                if (report.Images.Count == 0 && report.Complete) text.AppendLine("No inspected image placements on this page.");
                if (!report.Complete) text.AppendLine(report.Notice);
                SetDetails("Effective image DPI  ·  Page " + report.Page, text.ToString());
                status.Text = report.Complete ? "Image placement inspection complete." : "Image placement inspection is incomplete.";
            });
        }

        private Task InspectDocumentImageDpi()
        {
            if (!CanInspect || busy) return Task.FromResult(0);
            return Perform("Calculating image DPI across the PDF…", async delegate
            {
                var report = WorkerWire.Deserialize<PdfDocumentImageDpiReport>(await document.Text("pdf-document-image-dpi", Token));
                var text = new StringBuilder();
                text.AppendLine(report.ImageCount + " image placement(s) across " + report.PagesInspected +
                    " of " + report.PageCount + " page(s).");
                if (!report.Complete)
                    text.AppendLine(report.Notice ?? "Some page placements could not be inspected. See the page notices below.");
                foreach (var entry in report.Pages.Where(item => item.Images.Count != 0 || !item.Complete))
                {
                    text.AppendLine().AppendLine("Page " + entry.Page);
                    foreach (var image in entry.Images)
                        text.Append(image.Image).Append("  ·  ").Append(image.Width).Append(" × ").Append(image.Height)
                            .Append(" pixels  ·  ").AppendLine(FormatImageDpi(image.DpiX, image.DpiY));
                    if (!entry.Complete) text.AppendLine(entry.Notice);
                }
                SetDetails("Effective image DPI  ·  Entire PDF", text.ToString());
                status.Text = report.Complete ? "Document image placement inspection complete." : "Document image placement inspection is incomplete.";
            });
        }

        private async Task ChooseStructureTag(string category)
        {
            if (busy || !CanInspect) return;
            var matches = Nodes(tree.Nodes).Where(node => MatchesCategory(((TagSnapshot)node.Tag).Role, category)).ToArray();
            if (matches.Length == 0)
            {
                status.Text = "No tagged " + category.ToLowerInvariant() + " were resolved.";
                return;
            }
            await PickStructureTag(matches, "Tagged " + category.ToLowerInvariant());
        }

        private async Task PickStructureTag(TreeNode[] matches, string title)
        {
            TreeNode found;
            using (var dialog = new Form { Text = title, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(470, 300), MinimumSize = new Size(390, 210), Font = Font, ShowInTaskbar = false })
            {
                var choices = new ListBox { Dock = DockStyle.Fill, AccessibleName = "Matching structure tags",
                    IntegralHeight = false, FormattingEnabled = true };
                choices.Format += (sender, args) =>
                {
                    var tag = (TagSnapshot)((TreeNode)args.ListItem).Tag;
                    args.Value = "/" + tag.Type + (tag.Type == tag.Role ? "" : " → /" + tag.Role) + "  ·  " +
                        tag.Number + " " + tag.Generation + " R" + (tag.Page < 0 ? "" : "  ·  Page " + (tag.Page + 1));
                };
                choices.Items.AddRange(matches);
                choices.SelectedIndex = 0;
                var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 45, Padding = new Padding(6) };
                var go = new Button { Text = "Go to tag", AutoSize = true, DialogResult = DialogResult.OK };
                var cancelChoice = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
                footer.Controls.AddRange(new Control[] { go, cancelChoice });
                dialog.Controls.Add(choices);
                dialog.Controls.Add(footer);
                dialog.AcceptButton = go;
                dialog.CancelButton = cancelChoice;
                choices.DoubleClick += delegate { go.PerformClick(); };
                ColorControl(dialog);
                StyleDialog(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                found = choices.SelectedItem as TreeNode;
            }
            if (found == null) return;
            choosingTag = true;
            try
            {
                tree.SelectedNode = found;
                found.EnsureVisible();
            }
            finally { choosingTag = false; }
            await UpdateSelection();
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
            if (document == null || busy || (!CanInspect && tool != "recognize-region")) return Task.FromResult(0);
            if ((tool == "recognize-region" || tool == "searchable-region") && document.Count > 0)
            {
                status.Text = "Save and reopen the draft before recognizing a region.";
                return Task.FromResult(0);
            }
            ClearMarkup();
            SetPageTextMode(false);
            markupTool = tool;
            pageView.Cursor = Cursors.Cross;
            status.Text = tool == "note" ? "Click the page to place a text note. Esc cancels." :
                tool == "region" ? "Draw a tight box around the text to replace. Esc cancels." :
                tool == "recognize-region" || tool == "searchable-region" ? "Draw a box around the text to recognize. Esc cancels." :
                "Drag inside the page to draw a box. Esc cancels.";
            return Task.FromResult(0);
        }

        private static bool UsesPageDrag(string tool)
        {
            return tool == "box" || tool == "region" || tool == "recognize-region" || tool == "searchable-region";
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
            if (UsesPageDrag(tool))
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
                else if (tool == "recognize-region" || tool == "searchable-region")
                {
                    var region = new TextArea { X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height };
                    if (tool == "searchable-region") await SaveSearchableScan(true, region);
                    else await RecognizeSelectedRegion(region);
                }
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

        private Task RecognizeSelectedRegion(TextArea region)
        {
            return Perform("Recognizing the selected area…", async delegate
            {
                var lines = await document.RecognizeText(page, Token, region);
                string text = string.Join(Environment.NewLine, lines.Select(line => line.Text));
                SetDetails("Recognized text in selected area", lines.Length == 0 ? "No English text found in the selected area." : text);
                status.Text = lines.Length == 0 ? "No text found in the selected area." : "OCR text is in the Inspector.";
            });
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
                (selected.FormStream == null ? "MCID  " + (selected.Mcid >= 0 ? selected.Mcid.ToString() : "Unresolved") :
                    "Form  " + selected.FormStream + "  ·  Claimed MCID " + selected.FormMcid) + Environment.NewLine +
                "Overlay  " + (pageView.Highlight.HasValue ? "Marked rectangle" : "Unsupported geometry") +
                (selected.Role == "Figure" ? Environment.NewLine + "Figure description  " + (selected.Alt ?? "Missing") : "") +
                (selected.Role == "Link" && selected.Alt != null ? Environment.NewLine + "Link alternate text  " + selected.Alt : "") +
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

        private async Task BrowsePdfObjects()
        {
            if (busy || document == null) return;
            if (!CanInspect)
            {
                status.Text = "Object browsing requires a PDF with inspectable structure.";
                return;
            }
            ObjectIndexPage index = null;
            await Perform("Reading the PDF object index…", async delegate { index = await document.BrowseObjects(0, Token); });
            if (index == null) return;

            ObjectIndexRow selected = null;
            using (var lifetime = new CancellationTokenSource())
            using (var dialog = new Form { Text = "PDF object browser", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(550, 360), MinimumSize = new Size(480, 265), Font = Font, ShowInTaskbar = false })
            {
                var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
                    MultiSelect = false, AccessibleName = "Active PDF indirect objects", Tag = "pane" };
                list.Columns.Add("Object", 95);
                list.Columns.Add("Generation", 105);
                list.Columns.Add("Cross-reference location", 280);
                var summary = new Label { Dock = DockStyle.Top, Height = 28, TextAlign = ContentAlignment.MiddleLeft,
                    AccessibleName = "Object page summary" };
                var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6) };
                var previous = new Button { Text = "&Previous", AutoSize = true };
                var next = new Button { Text = "&Next", AutoSize = true };
                var inspect = new Button { Text = "&Inspect", AutoSize = true };
                var close = new Button { Text = "&Close", AutoSize = true, DialogResult = DialogResult.Cancel };
                footer.Controls.AddRange(new Control[] { previous, next, inspect, close });
                dialog.Controls.Add(list);
                dialog.Controls.Add(summary);
                dialog.Controls.Add(footer);
                dialog.CancelButton = close;
                dialog.AcceptButton = inspect;
                ColorControl(dialog);
                StyleDialog(dialog);

                Action display = () =>
                {
                    list.BeginUpdate();
                    try
                    {
                        list.Items.Clear();
                        foreach (var row in index.Objects)
                        {
                            var item = new ListViewItem(row.Number.ToString()) { Tag = row };
                            item.SubItems.Add(row.Generation.ToString());
                            item.SubItems.Add(row.ByteOffset.HasValue ? "Byte " + row.ByteOffset :
                                "Object stream " + row.ObjectStream + ", index " + row.StreamIndex);
                            list.Items.Add(item);
                        }
                        if (list.Items.Count > 0) list.Items[0].Selected = true;
                    }
                    finally { list.EndUpdate(); }
                    summary.Text = "Index page " + index.Page + " of " +
                        ((index.Total + ObjectIndexPage.PageSize - 1) / ObjectIndexPage.PageSize) +
                        "   •   " + index.Total + " active objects";
                };
                Action refresh = () =>
                {
                    previous.Enabled = index.Page > 1;
                    next.Enabled = index.Page * ObjectIndexPage.PageSize < index.Total;
                    inspect.Enabled = list.Enabled && list.SelectedItems.Count == 1;
                };
                Func<int, Task> load = async page =>
                {
                    list.Enabled = previous.Enabled = next.Enabled = inspect.Enabled = false;
                    summary.Text = "Reading object index…";
                    try
                    {
                        var loaded = await document.BrowseObjects(page, lifetime.Token);
                        if (dialog.IsDisposed || lifetime.IsCancellationRequested) return;
                        index = loaded;
                        display();
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception error)
                    {
                        if (!dialog.IsDisposed && !lifetime.IsCancellationRequested) summary.Text = error.Message;
                    }
                    finally
                    {
                        if (!dialog.IsDisposed && !lifetime.IsCancellationRequested) { list.Enabled = true; refresh(); }
                    }
                };
                Action choose = () =>
                {
                    if (!inspect.Enabled || list.SelectedItems.Count != 1) return;
                    selected = (ObjectIndexRow)list.SelectedItems[0].Tag;
                    dialog.DialogResult = DialogResult.OK;
                };
                previous.Click += async delegate { await load(index.Page - 2); };
                next.Click += async delegate { await load(index.Page); };
                inspect.Click += delegate { choose(); };
                list.DoubleClick += delegate { choose(); };
                list.SelectedIndexChanged += delegate { inspect.Enabled = list.Enabled && list.SelectedItems.Count == 1; };
                dialog.FormClosed += delegate { lifetime.Cancel(); };
                display();
                refresh();
                dialog.Shown += delegate { list.Focus(); };
                dialog.ShowDialog(this);
                lifetime.Cancel();
            }
            if (selected == null) return;
            query.Text = selected.Number + " " + selected.Generation;
            await InspectObject();
        }

        private Task ShowFindings()
        {
            if (!CanInspect) return Task.FromResult(0);
            return Perform("Checking basic accessibility properties…", async delegate
            {
                var report = await document.Report(Token);
                SetDetails("Accessibility findings", report.Findings.Length == 0 ? "No findings in the current check scope." : Reports.Scope);
                findingsList.Items.AddRange(report.Findings);
                findingsPanel.Visible = true;
                if (report.Findings.Length > 0) findingsList.SelectedIndex = 0;
                status.Text = "Local accessibility checks complete.";
            });
        }

        private async Task NavigateFinding()
        {
            var finding = findingsList.SelectedItem as Finding;
            if (!CanInspect || busy || !findingsPanel.Visible || !findingTarget.Enabled || finding == null) return;
            var activeDocument = document;
            if (finding.Page.HasValue)
            {
                int target = finding.Page.Value - 1;
                if (target != page) await Navigate(target, zoom);
                if (document != activeDocument || page != target) return;
            }
            if (finding.Object == null) return;
            query.Text = finding.Object.Substring(0, finding.Object.Length - 2);
            await InspectObject();
        }

        private async Task PickFindingsBaseline()
        {
            if (!CanInspect || busy) return;
            using (var dialog = new OpenFileDialog { Title = "Choose a baseline PDF",
                Filter = "PDF documents (*.pdf)|*.pdf", CheckFileExists = true })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    await CompareFindings(dialog.FileName);
        }

        private Task CompareFindings(string baselinePath)
        {
            return Perform("Comparing accessibility findings…", async delegate
            {
                var baseline = await Task.Run(() => ClassicPdf.ReadFile(baselinePath), Token);
                var delta = await document.CompareFindings(baseline, Token);
                string summary = delta.Introduced.Length + " introduced · " + delta.Resolved.Length +
                    " resolved · " + delta.UnchangedCount + " unchanged";
                string introduced = delta.Introduced.Length == 0 ? "None" :
                    string.Join(Environment.NewLine + Environment.NewLine, delta.Introduced.Select(DocumentAnalysis.RenderFinding));
                string resolved = delta.Resolved.Length == 0 ? "None" :
                    string.Join(Environment.NewLine + Environment.NewLine, delta.Resolved.Select(DocumentAnalysis.RenderFinding));
                SetDetails("Accessibility findings comparison",
                    "Baseline: " + Path.GetFileName(baselinePath) + Environment.NewLine + summary + Environment.NewLine +
                    Environment.NewLine + "Introduced" + Environment.NewLine + introduced + Environment.NewLine +
                    Environment.NewLine + "Resolved" + Environment.NewLine + resolved + Environment.NewLine +
                    Environment.NewLine + delta.Scope);
                status.Text = summary;
            });
        }

        private async Task PickReviewProfile()
        {
            if (busy || !CanInspect) return;
            using (var dialog = new OpenFileDialog { Title = "Choose a local accessibility review profile",
                Filter = "Review profiles (*.json)|*.json", CheckFileExists = true })
                if (dialog.ShowDialog(this) == DialogResult.OK) await RunReviewProfile(dialog.FileName);
        }

        private Task RunReviewProfile(string path)
        {
            return Perform("Running local accessibility review profile…", async delegate
            {
                var profile = await Task.Run(() => ReviewProfile.ReadFile(path), Token);
                var report = await document.ValidateProfile(profile, Token);
                string summary = report.Errors + " error(s) · " + report.Findings.Length + " active · " + report.Excluded.Length + " excluded";
                string findings = string.Join(Environment.NewLine + Environment.NewLine, report.Findings.Select(item =>
                    item.Severity.ToUpperInvariant() + Environment.NewLine + DocumentAnalysis.RenderFinding(item.Finding)));
                string excluded = string.Join(Environment.NewLine + Environment.NewLine, report.Excluded.Select(item =>
                    item.ExclusionReason + Environment.NewLine + DocumentAnalysis.RenderFinding(item.Finding)));
                string profileName = report.ProfileName + (report.ProfileVersion == null ? "" : " · " + report.ProfileVersion);
                SetDetails("Accessibility review profile", profileName + Environment.NewLine + summary + Environment.NewLine +
                    "Rule set " + report.RuleSetVersion + " · Validator " + report.ValidatorVersion + Environment.NewLine +
                    "Profile SHA-256 " + report.ProfileSha256 + Environment.NewLine + Environment.NewLine +
                    findings + Environment.NewLine + Environment.NewLine + "Excluded findings" + Environment.NewLine +
                    excluded + Environment.NewLine + Environment.NewLine + report.Scope);
                status.Text = summary;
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

        private Task PreviewSemanticReadingOrder()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            return Perform("Reading the logical structure…", async delegate
            {
                var preview = await document.ReadSemantics(Token);
                SetDetails("Tagged reading order", SemanticPreview.Notice + Environment.NewLine +
                    string.Join(Environment.NewLine, preview.Notes) + Environment.NewLine + Environment.NewLine +
                    preview.ReadingOrder);
                details.Select(0, 0);
                details.Focus();
                status.Text = "Reading-order preview ready.";
            });
        }

        private async Task ReviewTaggedPages()
        {
            if (busy || !CanInspect) return;
            if (document.Snapshot.Tags.Length == 0)
            {
                status.Text = "Open a tagged PDF to review its page reading order.";
                return;
            }
            int initialCount = document.Count;
            using (var dialog = new TaggedOrderDialog(document, page))
            {
                ColorControl(dialog);
                StyleDialog(dialog);
                dialog.ShowDialog(this);
            }
            if (document.Count != initialCount) await ChangeDraft(() => Task.FromResult<DisplayPage>(null));
        }

        private async Task ReviewDocumentReadingOrder()
        {
            if (busy || !CanInspect) return;
            DocumentReadingOrder report = null;
            await Perform("Reading document order…", async delegate
            {
                report = WorkerWire.Deserialize<DocumentReadingOrder>(await document.Text("document-reading-order", Token));
            });
            if (report == null) return;
            if (report.Entries.Length == 0)
            {
                status.Text = "The document has no structure entries to review.";
                return;
            }

            DocumentOrderEntry selection = null;
            using (var dialog = new Form { Text = "Document reading order", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(820, 485), MinimumSize = new Size(600, 300), Font = Font, ShowInTaskbar = false })
            {
                var summary = new Label { Dock = DockStyle.Top, Height = 46, Padding = new Padding(8, 5, 8, 0),
                    Text = report.Entries.Length + " entries  ·  " + report.PageCount + " document pages  ·  " +
                        report.BackwardTransitions + " backward page changes" +
                        (report.Truncated ? Environment.NewLine + "Showing the first 2,400 entries." : "") };
                var list = new ListView { Dock = DockStyle.Fill, View = View.Details, MultiSelect = false, FullRowSelect = true,
                    HideSelection = false, AccessibleName = "Authored document reading order by content page", Tag = "pane" };
                list.Columns.Add("Order", 56);
                list.Columns.Add("Page", 84);
                list.Columns.Add("Tag", 80);
                list.Columns.Add("Role", 90);
                list.Columns.Add("Content", 300);
                list.Columns.Add("Page change", 127);
                foreach (var row in report.Entries)
                    list.Items.Add(new ListViewItem(new[] { row.Position.ToString(), row.Page.HasValue ? row.Page.ToString() : "Unresolved",
                        row.Number + " " + row.Generation + " R", "/" + row.Role,
                        row.Kind + (row.Mcid.HasValue ? " MCID " + row.Mcid.Value : "") + (row.Scope == null ? "" : " · " + row.Scope),
                        row.Backward ? "Backward" : row.PageChange ? "Forward" : "" }) { Tag = row });
                var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(8, 6, 8, 0) };
                var go = new Button { Text = "&Go to entry", AutoSize = true, Enabled = false };
                var close = new Button { Text = "&Close", AutoSize = true, DialogResult = DialogResult.Cancel };
                footer.Controls.AddRange(new Control[] { go, close });
                dialog.Controls.AddRange(new Control[] { list, summary, footer });
                dialog.AcceptButton = go;
                dialog.CancelButton = close;
                dialog.ActiveControl = list;
                list.SelectedIndexChanged += delegate { go.Enabled = list.SelectedItems.Count == 1; };
                go.Click += delegate
                {
                    if (list.SelectedItems.Count != 1) return;
                    selection = (DocumentOrderEntry)list.SelectedItems[0].Tag;
                    dialog.DialogResult = DialogResult.OK;
                };
                list.ItemActivate += delegate { go.PerformClick(); };
                dialog.Shown += delegate { list.Items[0].Selected = true; };
                ColorControl(dialog);
                StyleDialog(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK || selection == null) return;
            }
            var found = Nodes(tree.Nodes).FirstOrDefault(node => Same(node.Tag as TagSnapshot, selection.Number, selection.Generation));
            if (found == null) return;
            choosingTag = true;
            try
            {
                tree.SelectedNode = found;
                found.EnsureVisible();
            }
            finally { choosingTag = false; }
            await UpdateSelection();
            if (selection.Page.HasValue && page != selection.Page.Value - 1)
                await Navigate(selection.Page.Value - 1, zoom);
        }

        private async Task ComparePageReadingOrders()
        {
            if (busy || !CanInspect) return;
            ReadingOrderComparison report = null;
            await Perform("Comparing page reading orders…", async delegate
            {
                report = WorkerWire.Deserialize<ReadingOrderComparison>(
                    await document.Text("compare-reading-order", Token, page: page));
            });
            if (report == null) return;

            ReadingOrderRow selectedRow = null;
            using (var dialog = new Form { Text = "Compare reading orders · Page " + report.Page,
                StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(880, 473),
                MinimumSize = new Size(670, 310), Font = Font, ShowInTaskbar = false })
            {
                var summary = new Label { Dock = DockStyle.Top, Height = 56, Padding = new Padding(8, 5, 8, 0),
                    AccessibleName = "Reading order comparison coverage", Text = ReadingOrderSummary(report) };
                var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
                    HideSelection = false, AccessibleName = "Logical, content-stream and estimated visual ranks by structure tag", Tag = "pane" };
                list.Columns.Add("Logical", 61);
                list.Columns.Add("Content", 68);
                list.Columns.Add("Visual", 61);
                list.Columns.Add("Tag", 85);
                list.Columns.Add("Role", 78);
                list.Columns.Add("Inversions", 82);
                list.Columns.Add("Text", 416);
                var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(8, 6, 8, 0) };
                var order = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 195, AccessibleName = "Sort reading order ranks" };
                order.Items.AddRange(new[] { "Sort by logical order", "Sort by content order", "Sort by visual estimate" });
                var inspect = new Button { Text = "&Go to tag", AutoSize = true };
                var close = new Button { Text = "&Close", AutoSize = true, DialogResult = DialogResult.Cancel };
                footer.Controls.AddRange(new Control[] { order, inspect, close });
                dialog.Controls.Add(list);
                dialog.Controls.Add(summary);
                dialog.Controls.Add(footer);
                dialog.AcceptButton = inspect;
                dialog.CancelButton = close;
                dialog.ActiveControl = list;
                ColorControl(dialog);
                StyleDialog(dialog);

                order.SelectedIndexChanged += delegate
                {
                    var previous = list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as ReadingOrderRow : null;
                    var sorted = report.Rows.OrderBy(row => order.SelectedIndex == 1 ? row.Content ?? int.MaxValue :
                        order.SelectedIndex == 2 ? row.Visual ?? int.MaxValue : row.Logical);
                    list.BeginUpdate();
                    try
                    {
                        list.Items.Clear();
                        foreach (var row in sorted)
                        {
                            var item = new ListViewItem(new[] { row.Logical.ToString(),
                                row.Content.HasValue ? row.Content.Value.ToString() : "—", row.Visual.HasValue ? row.Visual.Value.ToString() : "—",
                                row.Tag.Number + " " + row.Tag.Generation + " R", "/" + row.Tag.Role,
                                row.VisualInversions == 0 ? "" : row.VisualInversions.ToString(), row.Tag.Text ?? "" }) { Tag = row };
                            list.Items.Add(item);
                            if (previous == row || previous == null && item.Index == 0) item.Selected = true;
                        }
                    }
                    finally { list.EndUpdate(); }
                    inspect.Enabled = list.SelectedItems.Count == 1;
                };
                list.SelectedIndexChanged += delegate { inspect.Enabled = list.SelectedItems.Count == 1; };
                dialog.Shown += delegate { inspect.Enabled = list.SelectedItems.Count == 1; };
                inspect.Click += delegate
                {
                    if (list.SelectedItems.Count != 1) return;
                    selectedRow = (ReadingOrderRow)list.SelectedItems[0].Tag;
                    dialog.DialogResult = DialogResult.OK;
                };
                list.ItemActivate += delegate { inspect.PerformClick(); };
                order.SelectedIndex = 0;
                if (dialog.ShowDialog(this) != DialogResult.OK || selectedRow == null) return;
            }

            var found = Nodes(tree.Nodes).FirstOrDefault(node => Same(node.Tag as TagSnapshot,
                selectedRow.Tag.Number, selectedRow.Tag.Generation));
            if (found == null) return;
            choosingTag = true;
            try
            {
                tree.SelectedNode = found;
                found.EnsureVisible();
            }
            finally { choosingTag = false; }
            await UpdateSelection();
        }

        private static string ReadingOrderSummary(ReadingOrderComparison report)
        {
            if (report.Rows.Length == 0) return "This page has no resolved structure tags to compare.";
            string coverage = report.Rows.Length + (report.Truncated ? "+ tags" : " tags") + " · " +
                report.Rows.Count(row => row.Content.HasValue) + " content ranks · " +
                report.Rows.Count(row => row.Visual.HasValue) + " visual ranks · " +
                report.Rows.Count(row => row.VisualInversions != 0) + " tags with visual inversions.";
            string layout = report.VisualLayout == "two-columns" ? "two columns" :
                report.VisualLayout == "aligned-rows" ? "aligned rows" : "rows";
            return coverage + Environment.NewLine + "Visual estimate: " + layout + ", " +
                (report.Direction == "R2L" ? "right to left" : "left to right") + ". " +
                (!report.ContentOrderAvailable ? "Content order could not be inspected. " :
                    report.ContentOrderDiffers ? "Content order differs from logical order. " : "") + "A dash means the rank is unavailable.";
        }

        private Task ReadTaggedTextAloud(Stream waveOutput = null)
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            if (document.Snapshot.Tags.Length == 0)
            {
                status.Text = "Open a tagged PDF to preview its logical text aloud.";
                return Task.FromResult(0);
            }
            using (var dialog = new ReadAloudDialog(document, page, waveOutput) { Font = Font })
            {
                ColorControl(dialog);
                StyleDialog(dialog);
                dialog.ShowDialog(this);
            }
            return Task.FromResult(0);
        }

        private async Task PreviewSemanticHtml()
        {
            if (busy || !CanInspect) return;
            SemanticPreviewData preview = null;
            await Perform("Preparing semantic HTML…", async delegate
            {
                preview = await document.ReadSemantics(Token);
            });
            if (preview == null) return;
            using (var dialog = new SemanticHtmlDialog(preview.Html, dark, () => ExportSemanticHtml(preview)) { Font = Font })
            {
                ColorControl(dialog);
                StyleDialog(dialog);
                dialog.ShowDialog(this);
            }
        }

        private Task ExportSemanticHtml() { return ExportSemanticHtml(null); }

        private async Task ExportSemanticHtml(SemanticPreviewData snapshot)
        {
            if (busy || !CanInspect) return;
            using (var destination = new SaveFileDialog { Filter = "HTML (*.html)|*.html", DefaultExt = "html",
                FileName = Path.GetFileNameWithoutExtension(sourcePath) + "-semantics.html" })
            {
                if (destination.ShowDialog(this) != DialogResult.OK) return;
                await Perform("Exporting tagged semantic HTML…", async delegate
                {
                    var preview = snapshot ?? await document.ReadSemantics(Token);
                    await SemanticPreview.Save(destination.FileName, preview, Token);
                    status.Text = "Semantic HTML exported.";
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

        private async Task SaveSearchableScan(bool currentPageOnly, TextArea region = null)
        {
            if (document == null || busy) return;
            if (!CanInspect || document.Count > 0)
            {
                status.Text = !CanInspect ? "Open a supported scan to add searchable text." :
                    "Save and reopen your draft before adding searchable OCR.";
                return;
            }
            int requested = currentPageOnly ? page : -1;
            string suffix = currentPageOnly ? "-searchable-page-" + (page + 1) : "-searchable";
            if (region != null) suffix += "-region";
            using (var destination = new SaveFileDialog
            {
                Title = "Save searchable scan as a new PDF",
                Filter = "PDF documents (*.pdf)|*.pdf", DefaultExt = "pdf", OverwritePrompt = false,
                FileName = Path.GetFileNameWithoutExtension(sourcePath) + suffix + ".pdf"
            })
            {
                if (destination.ShowDialog(this) != DialogResult.OK) return;
                await Perform("Recognizing and verifying scan text…", async delegate
                {
                    await document.SaveSearchableScan(destination.FileName, requested, Token, region);
                    status.Text = "Searchable PDF saved. Review recognized text after opening the copy.";
                });
            }
        }

        private async Task PreviewAutoTags()
        {
            if (!CanInspect || busy) return;
            var source = document;
            var filename = Path.GetFileNameWithoutExtension(sourcePath);
            AutoTagReport proposal = null;
            await Perform("Analyzing page layout for tags\u2026", async delegate
            {
                proposal = await source.PreviewAutoTags(Token);
            });
            if (proposal == null || document != source) return;

            AutoTagReviewPlan edits;
            using (var review = new AutoTagReviewDialog(proposal, source.RenderAutoTagPage))
            {
                ColorControl(review);
                StyleDialog(review);
                if (review.ShowDialog(this) != DialogResult.OK || !proposal.CanApply) return;
                edits = review.ChangedReview();
            }
            using (var destination = new SaveFileDialog { Title = "Save verified tagged copy", DefaultExt = "pdf",
                Filter = "PDF documents (*.pdf)|*.pdf", OverwritePrompt = false, FileName = filename + "-tagged.pdf" })
            {
                if (destination.ShowDialog(this) != DialogResult.OK) return;
                await Perform("Writing and verifying tags on every page\u2026", async delegate
                {
                    await source.SaveAutoTags(destination.FileName, edits == null ? proposal.Approval : edits.Approval(), Token, edits);
                    status.Text = "Tagged PDF saved. Open the copy to inspect the new structure.";
                });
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

        private async Task EditHeadingLevel()
        {
            if (busy || !CanInspect) return;
            var tag = selected;
            if (tag == null || !PdfEdits.IsHeading(tag.Type) || tag.Role != tag.Type)
            {
                status.Text = "Select an existing standard H1–H6 structure tag.";
                return;
            }
            string answer = Prompt("Heading level (1–6)", tag.Type.Substring(1), 1);
            if (answer == null || answer == tag.Type.Substring(1)) return;
            int level;
            if (!int.TryParse(answer, out level) || level < 1 || level > 6)
            {
                status.Text = "Choose a heading level from 1 to 6.";
                return;
            }
            await ApplyEdit(new WorkerEdit { Kind = "heading-level", Number = tag.Number, Generation = tag.Generation, Step = level });
        }

        private async Task ReplaceTagRoles()
        {
            if (busy || !CanInspect) return;
            var counts = Nodes(tree.Nodes).Select(node => ((TagSnapshot)node.Tag).Type)
                .Where(role => PdfEdits.CompatibleRoleChoices(role).Length != 0)
                .GroupBy(role => role, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count());
            if (counts.Count == 0)
            {
                status.Text = "No compatible authored roles were found.";
                return;
            }
            string from;
            string to;
            using (var dialog = new Form { Text = "Replace tag roles", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(416, 175), FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, Font = Font, ShowInTaskbar = false })
            {
                var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10),
                    FlowDirection = FlowDirection.TopDown, WrapContents = false };
                var sourceRole = new ComboBox { Width = 376, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Authored role" };
                var targetRole = new ComboBox { Width = 376, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Replacement role" };
                var matches = new Label { AutoSize = true };
                var buttons = new FlowLayoutPanel { AutoSize = true };
                var apply = new Button { Text = "Replace all", AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
                sourceRole.SelectedIndexChanged += delegate
                {
                    string role = (string)sourceRole.SelectedItem;
                    targetRole.Items.Clear();
                    targetRole.Items.AddRange(PdfEdits.CompatibleRoleChoices(role));
                    matches.Text = counts[role] + " matching tags" + (counts[role] > 100 ? " (100 per operation supported)" : "");
                    targetRole.SelectedIndex = 0;
                    apply.Enabled = counts[role] <= 100;
                };
                sourceRole.Items.AddRange(counts.Keys.OrderBy(role => role, StringComparer.Ordinal).ToArray());
                sourceRole.SelectedIndex = 0;
                buttons.Controls.AddRange(new Control[] { apply, cancel });
                controls.Controls.AddRange(new Control[] { new Label { Text = "Authored role", AutoSize = true }, sourceRole,
                    new Label { Text = "Replacement role", AutoSize = true }, targetRole, matches, buttons });
                dialog.Controls.Add(controls);
                dialog.ActiveControl = sourceRole;
                dialog.AcceptButton = apply;
                dialog.CancelButton = cancel;
                ColorControl(dialog);
                StyleDialog(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                from = (string)sourceRole.SelectedItem;
                to = (string)targetRole.SelectedItem;
            }
            await ApplyEdit(new WorkerEdit { Kind = "replace-tag-roles", FromRole = from, Value = to });
        }

        private async Task EditTagRole()
        {
            if (busy || !CanInspect) return;
            var tag = selected;
            var choices = tag == null || tag.Role != tag.Type ? new string[0] : PdfEdits.CompatibleRoleChoices(tag.Type);
            if (choices.Length == 0)
            {
                status.Text = "Select a standard paragraph, heading or section tag.";
                return;
            }
            string role;
            using (var dialog = new Form { Text = "Change tag role", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(395, 113), FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, Font = Font, ShowInTaskbar = false })
            {
                var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10),
                    FlowDirection = FlowDirection.TopDown, WrapContents = false };
                var rolePicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360,
                    AccessibleName = "New structure role" };
                rolePicker.Items.AddRange(choices);
                var buttons = new FlowLayoutPanel { AutoSize = true };
                var apply = new Button { Text = "Apply", AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
                rolePicker.SelectedIndexChanged += delegate { apply.Enabled = rolePicker.SelectedIndex >= 0; };
                buttons.Controls.AddRange(new Control[] { apply, cancel });
                controls.Controls.AddRange(new Control[] {
                    new Label { Text = "Current role /" + tag.Type + "    " + tag.Number + " " + tag.Generation + " R", AutoSize = true },
                    rolePicker, buttons
                });
                dialog.Controls.Add(controls);
                dialog.ActiveControl = rolePicker;
                dialog.AcceptButton = apply;
                dialog.CancelButton = cancel;
                ColorControl(dialog);
                StyleDialog(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                role = rolePicker.SelectedItem as string;
            }
            if (role != null)
                await ApplyEdit(new WorkerEdit { Kind = "set-tag-role", Number = tag.Number, Generation = tag.Generation, Value = role });
        }

        private async Task EditHeadingLevels()
        {
            if (busy || !CanInspect) return;
            var headings = Nodes(tree.Nodes).Select(node => (TagSnapshot)node.Tag)
                .Where(tag => PdfEdits.IsHeading(tag.Type) && tag.Type == tag.Role).ToArray();
            if (headings.Length == 0)
            {
                status.Text = "No standard numbered headings were resolved.";
                return;
            }
            using (var dialog = new Form { Text = "Change multiple heading levels", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(495, 350), MinimumSize = new Size(410, 250), Font = Font, ShowInTaskbar = false })
            {
                var list = new ListBox { Dock = DockStyle.Fill, SelectionMode = SelectionMode.MultiExtended,
                    IntegralHeight = false, FormattingEnabled = true, AccessibleName = "Select up to 100 headings" };
                list.Format += (sender, args) =>
                {
                    var tag = (TagSnapshot)args.ListItem;
                    args.Value = tag.Role + "  ·  " + tag.Number + " " + tag.Generation + " R" +
                        (tag.Page >= 0 ? "  ·  Page " + (tag.Page + 1) : "");
                };
                list.Items.AddRange(headings);
                var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(7) };
                var level = new NumericUpDown { Minimum = 1, Maximum = 6, Value = 1, Width = 57,
                    AccessibleName = "New heading level" };
                var apply = new Button { Text = "Apply to selected", AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
                var close = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
                footer.Controls.AddRange(new Control[] { new Label { Text = "Heading level", AutoSize = true, Margin = new Padding(3, 6, 3, 3) },
                    level, apply, close });
                list.SelectedIndexChanged += delegate
                {
                    int count = list.SelectedItems.Count;
                    apply.Enabled = count > 0 && count <= 100;
                    apply.Text = count > 100 ? "Select at most 100" : "Apply to selected";
                };
                if (selected != null)
                    list.SelectedItem = headings.FirstOrDefault(tag => Same(tag, selected.Number, selected.Generation));
                dialog.Controls.Add(list);
                dialog.Controls.Add(footer);
                dialog.AcceptButton = apply;
                dialog.CancelButton = close;
                ColorControl(dialog);
                StyleDialog(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var references = list.SelectedItems.Cast<TagSnapshot>().Select(tag => tag.Number + ":" + tag.Generation);
                await ApplyEdit(new WorkerEdit { Kind = "heading-batch", Step = (int)level.Value, Value = string.Join(",", references) });
            }
        }

        private Task EditHeaderScope()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null || tag.Type != "TH" || tag.Role != "TH")
            {
                status.Text = "Select a standard TH tag in a table row.";
                return Task.FromResult(0);
            }
            return EnterEdit("Header scope (Row, Column or Both)", tag.HeaderScope,
                value => new WorkerEdit { Kind = "header-scope", Number = tag.Number, Generation = tag.Generation, Value = value });
        }

        private async Task EditCellSpan()
        {
            if (busy || !CanInspect) return;
            var tag = selected;
            if (tag == null || (tag.Type != "TH" && tag.Type != "TD") || tag.Role != tag.Type)
            {
                status.Text = "Select a standard TH or TD structure tag.";
                return;
            }
            string input = Prompt("Cell span (rows, columns)", (tag.RowSpan ?? 1) + ", " + (tag.ColSpan ?? 1), 12);
            if (input == null) return;
            var pieces = input.Split(',');
            int rows, columns;
            if (pieces.Length != 2 || !int.TryParse(pieces[0], out rows) || !int.TryParse(pieces[1], out columns) ||
                rows < 1 || rows > TableGrid.Limit || columns < 1 || columns > TableGrid.Limit)
            {
                status.Text = "Enter two spans from 1 to 256, separated by a comma.";
                return;
            }
            await ApplyEdit(new WorkerEdit { Kind = "cell-span", Number = tag.Number, Generation = tag.Generation,
                RowSpan = rows, ColSpan = columns });
        }

        private Task EditCellHeaders()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null || (tag.Type != "TH" && tag.Type != "TD") || tag.Role != tag.Type)
            {
                status.Text = "Select a standard TH or TD structure tag.";
                return Task.FromResult(0);
            }
            return EnterEdit("Header objects (comma-separated numbers or number:generation)", null,
                value => new WorkerEdit { Kind = "cell-headers", Number = tag.Number, Generation = tag.Generation, Value = value });
        }

        private Task InspectTableGrid()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null || tag.Type != "Table")
            {
                status.Text = "Select a standard Table tag to inspect its grid.";
                return Task.FromResult(0);
            }
            return Perform("Reading the tagged table grid…", async delegate
            {
                var grid = await document.ReadTableGrid(tag.Number, tag.Generation, Token);
                string dimensions = grid.Rows + " rows × " + grid.Columns + " columns";
                string cells = string.Join(Environment.NewLine, grid.Cells.Select(cell =>
                    string.Format("R{0} C{1}  {2}  {3} {4} R  span {5} × {6}", cell.Row, cell.Column,
                        cell.Role, cell.Number, cell.Generation, cell.RowSpan, cell.ColSpan)));
                SetDetails("Tagged table grid", dimensions + Environment.NewLine + Environment.NewLine + cells);
                status.Text = dimensions;
            });
        }

        private async Task ExportTaggedTable()
        {
            if (busy || !CanInspect) return;
            var tag = selected;
            if (tag == null || tag.Role != "Table")
            {
                status.Text = "Select a tagged table before exporting.";
                return;
            }
            using (var destination = new SaveFileDialog { Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv",
                DefaultExt = "xlsx", FileName = Path.GetFileNameWithoutExtension(sourcePath) + "-table-" + tag.Number })
            {
                if (destination.ShowDialog(this) != DialogResult.OK) return;
                await Perform("Exporting tagged table cells…", async delegate
                {
                    var table = await document.ExportTable(tag.Number, tag.Generation, Token);
                    await TableExport.Save(destination.FileName, table, Token);
                    status.Text = table.Rows + " × " + table.Columns + " table exported." +
                        (table.NestedTablesOmitted ? " Export nested tables separately." : "");
                });
            }
        }

        private Task InspectPageParentTree()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            return Perform("Reading page ParentTree associations…", async delegate
            {
                var report = await document.ReadParentTree(page, Token);
                string key = report.ParentKey.HasValue ? report.ParentKey.Value.ToString() : "Unavailable";
                string associations = string.Join(Environment.NewLine, report.Associations.Select(item =>
                    string.Format("MCID {0}: {1}\r\n  Tag claims: {2}  ParentTree: {3}", item.Mcid,
                        item.Status.Replace('-', ' '), item.ClaimedOwners.Length == 0 ? "None" : string.Join(", ", item.ClaimedOwners),
                        item.MappedOwner ?? "None")));
                SetDetails("Page ParentTree", "Page " + report.Page + "  " + report.PageObject +
                    Environment.NewLine + "StructParents " + key + "  ·  " + report.KeyStatus.Replace('-', ' ') +
                    Environment.NewLine + Environment.NewLine + associations);
                status.Text = "Page ParentTree associations inspected.";
            });
        }

        private Task InspectFormParents()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            return Perform("Reading Form ParentTree associations…", async delegate
            {
                var report = await document.ReadFormOwners(page, Token);
                var forms = report.Forms.Select(form => "Form " + form.Object + " · " + form.InvocationSites + " invocation site(s)" +
                    Environment.NewLine + "ParentTree key " + (form.ParentKey.HasValue ? form.ParentKey.Value.ToString() : "Unavailable") +
                    " · " + form.KeyStatus.Replace('-', ' ') + Environment.NewLine + string.Join(Environment.NewLine, form.Associations.Select(item =>
                        (item.Mcid.HasValue ? "MCID " + item.Mcid.Value : "Whole Form") + " · " + item.ContentStatus.Replace('-', ' ') +
                        " · " + item.OwnerStatus.Replace('-', ' ') + Environment.NewLine + "  Claims: " +
                        (item.Claims.Length == 0 ? "None" : string.Join(", ", item.Claims.Select(claim => claim.Owner +
                            (claim.Page.HasValue ? " (page " + claim.Page.Value + ")" : " (page unresolved)")))) +
                        "  ParentTree: " + (item.MappedOwner ?? "None"))));
                string rows = report.Forms.Length == 0 ? "No Form ownership records found for this page." : string.Join(Environment.NewLine + Environment.NewLine, forms);
                SetDetails("Form ParentTree", "Page " + report.Page + (report.Complete ? "" : " · inspection incomplete") +
                    Environment.NewLine + Environment.NewLine + rows + (report.Notes.Length == 0 ? "" :
                        Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, report.Notes)));
                status.Text = report.Complete ? "Form ParentTree inspected." : "Form ParentTree inspection incomplete.";
            });
        }

        private Task InspectAnnotationParents()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            return Perform("Inspecting annotation ownership…", async delegate
            {
                var report = await document.ReadAnnotationOwners(page, Token);
                var rows = report.Annotations.Select(annotation =>
                    annotation.Object + "  /" + annotation.Subtype + " · " + annotation.Status.Replace('-', ' ') +
                    " · " + annotation.Membership.Replace('-', ' ') + Environment.NewLine +
                    "  ParentTree key " + (annotation.ParentKey.HasValue ? annotation.ParentKey.Value.ToString() : "Unavailable") +
                    " · " + annotation.KeyStatus.Replace('-', ' ') + FormatAnnotationClaim(annotation.ObjectOwner) +
                    (annotation.Description == null ? "" : Environment.NewLine + "  Link description  " + annotation.Description) +
                    string.Concat(annotation.Appearances.Select(appearance => Environment.NewLine + "  Appearance " + appearance.Object +
                        " · " + appearance.Attachment.Replace('-', ' ') + (appearance.States.Length == 0 ? "" : " · " + string.Join(", ", appearance.States)) +
                        (appearance.NormalSelection ? " (selected normal)" : "") + " · " + appearance.KeyStatus.Replace('-', ' ') +
                        string.Concat(appearance.Associations.Select(item => Environment.NewLine + "    MCID " + item.Mcid + " · " +
                            item.ContentStatus.Replace('-', ' ') + FormatAnnotationClaim(item))))));
                var text = report.Annotations.Length == 0 ? "No annotation records found." : string.Join(Environment.NewLine + Environment.NewLine, rows);
                SetDetails("Annotation ownership", "Page " + report.Page + (report.Complete ? "" : " · inspection incomplete") +
                    Environment.NewLine + Environment.NewLine + text + (report.Notes.Length == 0 ? "" :
                        Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, report.Notes)));
                status.Text = report.Review ? "Annotation ownership needs review." : "Annotation ownership inspected.";
            });
        }

        private static string FormatAnnotationClaim(FormOwnerAssociation item)
        {
            return " · " + item.OwnerStatus.Replace('-', ' ') + " · Claims " +
                (item.Claims.Length == 0 ? "none" : string.Join(", ", item.Claims.Select(claim => claim.Owner))) +
                " · ParentTree " + (item.MappedOwner ?? "none");
        }

        private async Task RepairWidgetAssociation()
        {
            if (busy || !CanInspect) return;
            var tag = selected;
            if (tag == null || tag.Role != "Form") { status.Text = "Select the Form structure tag for the widget."; return; }
            string answer = Prompt("Form widget object (number[:generation])", "", 30);
            if (answer == null) return;
            PdfValue widget;
            try { widget = ClassicPdf.ParseReferences(answer, 1).Single(); }
            catch (InvalidDataException error) { status.Text = error.Message; return; }
            await ApplyEdit(new WorkerEdit { Kind = "repair-widget-association", Number = tag.Number, Generation = tag.Generation,
                TargetNumber = widget.Number, TargetGeneration = widget.Generation });
        }

        private Task InspectFormAccessibility()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            return Perform("Inspecting form labels and widget ownership…", async delegate
            {
                var report = await document.ReadFormAccessibility(Token);
                var text = new System.Text.StringBuilder();
                if (report.HasXfa) text.AppendLine("This document has an XFA form. The inventory covers its AcroForm fields only.").AppendLine();
                if (report.Fields.Length == 0) text.AppendLine("No AcroForm fields were resolved.");
                foreach (var field in report.Fields)
                {
                    text.AppendLine(field.Object + " · " + (field.QualifiedName ?? "Unnamed field") + " · " + field.Role.Replace('-', ' '));
                    if (field.DuplicateName) text.AppendLine("  A different field has the same qualified name.");
                    text.AppendLine("  Tooltip  " + (field.Tooltip ?? "Missing"));
                    if (field.MappingName != null) text.AppendLine("  Export mapping name  " + field.MappingName);
                    if (field.TypeSource != null && field.TypeSource != field.Object) text.AppendLine("  Type declared by  " + field.TypeSource);
                    if (field.Widgets.Length == 0) text.AppendLine("  No widget was resolved.");
                    foreach (var widget in field.Widgets) AppendFormWidget(text, widget);
                    text.AppendLine();
                }
                if (report.UnassociatedWidgets.Length != 0)
                {
                    text.AppendLine("Page widgets without a verified field");
                    foreach (var widget in report.UnassociatedWidgets) AppendFormWidget(text, widget);
                    text.AppendLine();
                }
                foreach (var note in report.Notes) text.AppendLine(note);
                SetDetails("Form accessibility", text.ToString());
                status.Text = report.Review ? "Some form labels or associations need review." : "Form accessibility inspected.";
            });
        }

        private static void AppendFormWidget(System.Text.StringBuilder text, FormAccessibilityWidget widget)
        {
            text.AppendLine("  Widget " + widget.Object + (widget.Page.HasValue ? " · Page " + widget.Page.Value : "") + " · " + widget.Membership.Replace('-', ' '));
            text.AppendLine("    Authored name  " + (widget.Label == null ? "Missing" : widget.Label + "  (/" + widget.LabelSource + ")"));
            if (widget.Caption != null) text.AppendLine("    Appearance caption  " + widget.Caption);
            if (widget.Description != null) text.AppendLine("    Annotation description  " + widget.Description);
            text.AppendLine("    Structure  " + (widget.FormTag == null ? "" : widget.FormTag + " · ") + widget.StructureStatus.Replace('-', ' '));
            if (widget.StructureDescription != null) text.AppendLine("    Tag description  " + widget.StructureDescription);
        }

        private static string TabModeName(string mode)
        {
            switch (mode)
            {
                case "S": return "Structure order";
                case "R": return "Row order";
                case "C": return "Column order";
                case "A": return "Annotation array order";
                case "W": return "Widgets first";
                case null: return "Viewer default";
                default: return "Unsupported mode";
            }
        }

        private Task InspectAnnotationTabOrder()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            return Perform("Inspecting annotation tab order…", async delegate
            {
                var report = await document.ReadAnnotationTabOrder(page, null, Token);
                var indexed = report.AnnotationArray.ToDictionary(row => row.Object, StringComparer.Ordinal);
                var order = report.EffectiveOrder.Select((id, index) => (index + 1) + ". " + id + "  /" + indexed[id].Subtype);
                var annotations = report.AnnotationArray.Select(row => row.Object + "  /" + row.Subtype +
                    (row.Owner == null ? "" : " · Tag " + row.Owner) + (row.SupportingPopup ? " · Supporting popup" : ""));
                string sequence = report.OrderSource == "geometry-preview" ? "Geometry preview" :
                    report.OrderKnown ? "Declared sequence" : "Partial or undetermined sequence";
                string text = "Page " + report.Page + " · " + TabModeName(report.Mode) + Environment.NewLine + Environment.NewLine +
                    sequence + Environment.NewLine + string.Join(Environment.NewLine, order) + Environment.NewLine + Environment.NewLine +
                    "Annotation array" + Environment.NewLine + string.Join(Environment.NewLine, annotations);
                if (report.StructureOrder.Length != 0)
                    text += Environment.NewLine + Environment.NewLine + "Verified structure order" + Environment.NewLine + string.Join(Environment.NewLine, report.StructureOrder);
                if (report.Notes.Length != 0) text += Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, report.Notes);
                SetDetails("Annotation tab order", text);
                status.Text = report.OrderKnown ? "Annotation tab order inspected." : "Annotation tab order needs review.";
            });
        }

        private async Task EditAnnotationTabOrder()
        {
            if (busy || !CanInspect) return;
            int pageIndex = page;
            AnnotationTabOrderReport report = null;
            await Perform("Checking supported tab modes…", async delegate { report = await document.ReadAnnotationTabOrder(pageIndex, null, Token); });
            if (report == null) return;
            if (report.AllowedModes.Length == 0)
            {
                status.Text = "This PDF version cannot record an explicit tab order.";
                return;
            }
            string mode;
            using (var dialog = new Form { Text = "Page tab order", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(346, 92), FormBorderStyle = FormBorderStyle.FixedDialog, Font = Font,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false })
            {
                var choices = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Page tab order",
                    Width = 320, Location = new Point(12, 12) };
                choices.Items.AddRange(report.AllowedModes.Select(TabModeName).ToArray());
                choices.SelectedIndex = Math.Max(0, Array.IndexOf(report.AllowedModes, report.Mode));
                var accept = new Button { Text = "Apply", Location = new Point(12, 48), AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", Location = new Point(103, 48), AutoSize = true, DialogResult = DialogResult.Cancel };
                dialog.Controls.AddRange(new Control[] { choices, accept, cancel });
                dialog.AcceptButton = accept;
                dialog.CancelButton = cancel;
                ColorControl(dialog);
                StyleDialog(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                mode = report.AllowedModes[choices.SelectedIndex];
            }
            if (mode != report.Mode) await ApplyEdit(new WorkerEdit { Kind = "set-tab-order", Page = pageIndex, Value = mode });
        }

        private async Task MoveAnnotationTabOrder()
        {
            if (busy || !CanInspect) return;
            int pageIndex = page;
            AnnotationTabOrderReport report = null;
            await Perform("Finding annotations on this page…", async delegate { report = await document.ReadAnnotationTabOrder(pageIndex, null, Token); });
            if (report == null) return;
            if (!report.OrderKnown || (report.Mode != "A" && report.Mode != "W"))
            {
                status.Text = "Select a page using Annotation array order or Widgets first.";
                return;
            }
            var entries = report.AnnotationArray.Where(row => !row.SupportingPopup).ToArray();
            if (entries.Length < 2) { status.Text = "The page needs at least two independent annotations."; return; }

            using (var dialog = new Form { Text = "Move annotation in tab order", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(406, 162), FormBorderStyle = FormBorderStyle.FixedDialog, Font = Font,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false })
            {
                var moving = new ComboBox { AccessibleName = "Annotation to move", DropDownStyle = ComboBoxStyle.DropDownList,
                    Location = new Point(12, 27), Width = 376 };
                var placement = new ComboBox { AccessibleName = "Position relative to the other annotation", DropDownStyle = ComboBoxStyle.DropDownList,
                    Location = new Point(12, 82), Width = 90 };
                var anchor = new ComboBox { AccessibleName = "Anchor annotation", DropDownStyle = ComboBoxStyle.DropDownList,
                    Location = new Point(109, 82), Width = 279 };
                var accept = new Button { Text = "Move", Location = new Point(12, 120), AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", Location = new Point(103, 120), AutoSize = true, DialogResult = DialogResult.Cancel };
                moving.Items.AddRange(entries.Select(row => row.Object + "  /" + row.Subtype).ToArray());
                placement.Items.AddRange(new[] { "Before", "After" });
                placement.SelectedIndex = 0;
                AnnotationTabEntry[] siblings = new AnnotationTabEntry[0];
                moving.SelectedIndexChanged += delegate
                {
                    var selectedEntry = entries[moving.SelectedIndex];
                    siblings = entries.Where(row => row != selectedEntry && (report.Mode != "W" ||
                        (row.Subtype == "Widget") == (selectedEntry.Subtype == "Widget"))).ToArray();
                    anchor.Items.Clear();
                    anchor.Items.AddRange(siblings.Select(row => row.Object + "  /" + row.Subtype).ToArray());
                    accept.Enabled = siblings.Length > 0;
                    if (accept.Enabled) anchor.SelectedIndex = 0;
                };
                moving.SelectedIndex = 0;
                dialog.Controls.AddRange(new Control[] { new Label { Text = "Annotation to move", AutoSize = true, Location = new Point(12, 8) },
                    moving, new Label { Text = "Place relative to", AutoSize = true, Location = new Point(12, 61) }, placement, anchor, accept, cancel });
                dialog.AcceptButton = accept;
                dialog.CancelButton = cancel;
                ColorControl(dialog);
                StyleDialog(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var from = entries[moving.SelectedIndex];
                var to = siblings[anchor.SelectedIndex];
                await ApplyEdit(new WorkerEdit { Kind = "move-annotation-tab", Page = pageIndex,
                    Number = from.Number, Generation = from.Generation, TargetNumber = to.Number, TargetGeneration = to.Generation,
                    Value = placement.SelectedIndex == 0 ? "before" : "after" });
            }
        }

        private async Task ReviewAnnotationKeyboardOrder()
        {
            if (busy || !CanInspect) return;
            AnnotationTabOrderReport report = null;
            await Perform("Preparing keyboard sequence…", async delegate { report = await document.ReadAnnotationTabOrder(page, null, Token); });
            if (report == null) return;
            if (!report.OrderKnown || report.EffectiveOrder.Length == 0)
            {
                status.Text = "Inspect the annotation order for unresolved or missing entries.";
                return;
            }
            var annotations = report.AnnotationArray.ToDictionary(row => row.Object, StringComparer.Ordinal);
            AnnotationTabEntry chosen = null;
            using (var dialog = new Form { Text = "Annotation keyboard sequence", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(518, 376), FormBorderStyle = FormBorderStyle.FixedDialog, Font = Font,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false })
            {
                var description = new Label { Location = new Point(12, 11), Size = new Size(488, 44),
                    Text = "Page " + report.Page + " · " + TabModeName(report.Mode) + (report.OrderSource == "geometry-preview" ? " preview" : "") +
                        Environment.NewLine + "Use Tab or Shift+Tab to move. Press Enter to inspect the focused annotation." };
                var sequence = new FlowLayoutPanel { Location = new Point(12, 63), Size = new Size(488, 257), AutoScroll = true,
                    FlowDirection = FlowDirection.TopDown, WrapContents = false, TabIndex = 0, TabStop = false };
                foreach (var id in report.EffectiveOrder)
                {
                    var entry = annotations[id];
                    string label = (sequence.Controls.Count + 1) + ". " + entry.Object + "  /" + entry.Subtype +
                        (entry.Owner == null ? "" : " · Tag " + entry.Owner) +
                        (entry.Flags.HasValue && (entry.Flags.Value & 35) != 0 ? " · Viewer visibility may vary" : "");
                    var button = new Button { Text = label, AccessibleName = label, TextAlign = ContentAlignment.MiddleLeft,
                        Size = new Size(446, 33), TabIndex = sequence.Controls.Count };
                    button.Enter += delegate { sequence.ScrollControlIntoView(button); };
                    button.Click += delegate { chosen = entry; dialog.DialogResult = DialogResult.OK; };
                    sequence.Controls.Add(button);
                }
                var close = new Button { Text = "Close", Location = new Point(12, 332), AutoSize = true,
                    TabIndex = 1, DialogResult = DialogResult.Cancel };
                dialog.Controls.AddRange(new Control[] { description, sequence, close });
                dialog.CancelButton = close;
                dialog.Shown += delegate { sequence.Controls[0].Focus(); };
                ColorControl(dialog);
                StyleDialog(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK || chosen == null) return;
            }
            query.Text = chosen.Number + " " + chosen.Generation;
            await InspectObject();
        }

        private Task InspectMarkedContent()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            return Perform("Inspecting marked content…", async delegate
            {
                var report = await document.ReadMarkedContent(page, Token);
                string rows = string.Join(Environment.NewLine + Environment.NewLine, report.Findings.Select(item =>
                    string.Format("{0} · {1}{2}{3}\r\n{4}", item.Scope, item.Kind.Replace('-', ' '),
                        item.Mcid.HasValue ? " · MCID " + item.Mcid.Value : "",
                        item.Offset.HasValue ? " · decoded offset " + item.Offset.Value : "", item.Message)));
                if (report.Findings.Length == 0) rows = "No issues detected in the inspected content.";
                SetDetails("Page marked content", "Page " + report.Page + " · " + report.Scopes + " content scope(s)" +
                    (report.Complete ? "" : " · inspection incomplete") + Environment.NewLine + Environment.NewLine + rows);
                status.Text = report.Complete ? "Marked content inspected." : "Marked-content inspection incomplete.";
            });
        }

        private Task InspectTagRoleMap()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null)
            {
                status.Text = "Select a structure tag to inspect its role mapping.";
                return Task.FromResult(0);
            }
            return Perform("Following tag role mappings…", async delegate
            {
                var report = await document.ReadTagRoleMap(tag.Number, tag.Generation, Token);
                var lines = new List<string> { "Tag " + report.Tag };
                if (report.TerminalRole != null) lines.Add("Terminal role /" + report.TerminalRole);
                lines.Add("");
                lines.AddRange(report.Path.Select(step => "/" + step.Role +
                    (step.Namespace == null ? "" : "  ·  " + step.Namespace) +
                    (step.NamespaceObject == null ? "" : "  ·  Namespace object " + step.NamespaceObject) +
                    (step.MapObject == null ? "" : "  ·  Role map object " + step.MapObject)));
                if (report.Issue != null) lines.Add(report.Issue);
                SetDetails("Tag role mapping", string.Join(Environment.NewLine, lines));
                status.Text = report.Complete ? "Tag role mapping inspected." : "Tag role mapping inspection incomplete.";
            });
        }

        private Task InspectTagAttributes()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null)
            {
                status.Text = "Select a structure tag to inspect its attributes.";
                return Task.FromResult(0);
            }
            return Perform("Inspecting tag attributes…", async delegate
            {
                var report = await document.ReadTagAttributes(tag.Number, tag.Generation, Token);
                var lines = new List<string> { "Tag " + report.Tag + "  ·  " + report.Attributes.Length + " authored attributes" };
                if (report.TagRevision.HasValue) lines.Add("Tag revision " + report.TagRevision.Value);
                foreach (var row in report.Attributes)
                {
                    string label = "/" + row.Source + " entry " + row.Slot;
                    if (row.ClassName != null) label += "  ·  Class " + row.ClassName;
                    if (row.Owner != null) label += "  ·  Owner " + row.Owner;
                    if (row.Revision.HasValue) label += "  ·  Revision " + row.Revision.Value;
                    if (row.Object != null) label += "  ·  " + row.Object;
                    lines.Add("");
                    lines.Add(label);
                    lines.Add(row.Syntax);
                }
                if (report.Issues.Length != 0)
                {
                    lines.Add("");
                    lines.AddRange(report.Issues);
                }
                SetDetails("Tag attributes", string.Join(Environment.NewLine, lines));
                status.Text = report.Complete ? "Tag attributes inspected." : "Tag attribute inspection incomplete.";
            });
        }

        private Task InspectTagAssociatedFiles()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null)
            {
                status.Text = "Select a structure tag to inspect its associated files.";
                return Task.FromResult(0);
            }
            return Perform("Inspecting tag associated files…", async delegate
            {
                var report = await document.ReadTagAssociatedFiles(tag.Number, tag.Generation, Token);
                string summary = report.DeclaredCount.HasValue
                    ? report.DeclaredCount.Value + " associated file entries for " + report.Tag
                    : "Unreadable associated files for " + report.Tag;
                var rows = report.Files.Select(file =>
                {
                    var lines = new List<string> { file.Slot + ". " + (file.FileName ?? "(file name unavailable)"),
                        (file.Specification ?? "Direct entry") + "  ·  " + file.Storage.Replace('-', ' ') };
                    if (file.Relationship != null) lines.Add("Relationship /" + file.Relationship);
                    if (file.Description != null) lines.Add(file.Description);
                    lines.AddRange(file.Streams.Select(stream => "/" + stream.Key + "  " + stream.Object + "  " +
                        (stream.MediaType ?? "Media type unavailable") + "  " + stream.EncodedBytes + " encoded bytes"));
                    lines.AddRange(file.Issues);
                    return string.Join(Environment.NewLine, lines);
                });
                SetDetails("Tag associated files", summary + (report.Note == null ? "" : Environment.NewLine + report.Note) +
                    Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine + Environment.NewLine, rows));
                status.Text = report.Complete ? summary : "Associated file inspection incomplete.";
            });
        }

        private Task InspectOrphanTags()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            return Perform("Inspecting active objects for orphaned tags…", async delegate
            {
                var report = await document.ReadOrphanTags(Token);
                string summary = report.Tags.Length + " possible orphaned tags · " +
                    report.UnreadableObjects + " unreadable objects";
                var rows = report.Tags.Select(tag => tag.Object + "  " + (tag.Role == null ? "" : "/" + tag.Role + "  ") +
                    tag.Evidence + (tag.Parent == null ? "" : Environment.NewLine + "Parent " + tag.Parent));
                SetDetails("Orphaned structure tags", summary + Environment.NewLine + Environment.NewLine +
                    string.Join(Environment.NewLine + Environment.NewLine, rows));
                status.Text = summary;
            });
        }

        private Task RepairParentOwner()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null || tag.Page < 0 || tag.Mcid >= 0)
            {
                status.Text = "Select a page-associated tag with an unresolved MCID.";
                return Task.FromResult(0);
            }
            return ApplyEdit(new WorkerEdit { Kind = "repair-parent-owner", Number = tag.Number, Generation = tag.Generation });
        }

        private Task EditLinkAlternateText()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null || tag.Type != "Link" || tag.Role != "Link")
            {
                status.Text = "Select a Link structure tag.";
                return Task.FromResult(0);
            }
            return EnterEdit("Link alternate text", tag.Alt,
                text => new WorkerEdit { Kind = "set-link-alt", Number = tag.Number, Generation = tag.Generation, Value = text });
        }

        private async Task EditLinkAnnotationDescription()
        {
            if (busy || !CanInspect) return;
            var tag = selected;
            if (tag == null || tag.Type != "Link" || tag.Role != "Link")
            {
                status.Text = "Select the Link tag that owns the annotation.";
                return;
            }
            AnnotationOwnerReport report = null;
            await Perform("Finding link annotations on this page…", async delegate { report = await document.ReadAnnotationOwners(page, Token); });
            if (report == null) return;
            string owner = DocumentAnalysis.ObjectLabel(ClassicPdf.Reference(tag.Number, tag.Generation));
            var matches = report.Annotations.Where(row => row.Subtype == "Link" && row.Status == "tagged" &&
                row.ObjectOwner.MappedOwner == owner).ToArray();
            if (!report.Complete || matches.Length == 0)
            {
                status.Text = "Show a page with a verified link annotation owned by the selected tag.";
                return;
            }
            var annotation = matches[0];
            if (matches.Length > 1)
            {
                string input = Prompt("Choose a link annotation (object[:generation])", annotation.Number + ":" + annotation.Generation, 24);
                if (input == null) return;
                PdfValue target;
                try { target = ClassicPdf.ParseReferences(input, 1).Single(); }
                catch (InvalidDataException error) { status.Text = error.Message; return; }
                annotation = matches.SingleOrDefault(row => row.Object == DocumentAnalysis.ObjectLabel(target));
                if (annotation == null) { status.Text = "Choose an annotation owned by this tag on the current page."; return; }
            }
            string value = Prompt("Link annotation description", annotation.Description);
            if (value == null || value == annotation.Description) return;
            await ApplyEdit(new WorkerEdit { Kind = "set-link-description", Number = tag.Number, Generation = tag.Generation,
                TargetNumber = annotation.Number, TargetGeneration = annotation.Generation, Value = value });
        }

        private Task BindLinkAnnotation(bool move)
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null || tag.Type != "Link" || tag.Role != "Link")
            {
                status.Text = "Select the Link tag that should own the annotation.";
                return Task.FromResult(0);
            }
            string input = Prompt(move ? "Link annotation to move (object[:generation])" : "Link annotation to associate (object[:generation])", "", 24);
            if (input == null) return Task.FromResult(0);
            try
            {
                var target = ClassicPdf.ParseReferences(input, 1).Single();
                return ApplyEdit(new WorkerEdit { Kind = move ? "move-link-annotation" : "associate-link-annotation",
                    Number = tag.Number, Generation = tag.Generation, TargetNumber = target.Number, TargetGeneration = target.Generation });
            }
            catch (InvalidDataException error)
            {
                status.Text = error.Message;
                return Task.FromResult(0);
            }
        }

        private Task RepairAnnotationOwner()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null)
            {
                status.Text = "Select the structure tag that claims the annotation.";
                return Task.FromResult(0);
            }
            string input = Prompt("Annotation object[:generation] (blank for a single claim)", "", 24);
            if (input == null) return Task.FromResult(0);
            var edit = new WorkerEdit { Kind = "repair-annotation-owner", Number = tag.Number, Generation = tag.Generation };
            try
            {
                if (!string.IsNullOrWhiteSpace(input))
                {
                    var annotation = ClassicPdf.ParseReferences(input, 1).Single();
                    edit.TargetNumber = annotation.Number;
                    edit.TargetGeneration = annotation.Generation;
                }
            }
            catch (InvalidDataException error)
            {
                status.Text = error.Message;
                return Task.FromResult(0);
            }
            return ApplyEdit(edit);
        }

        private Task RepairFormOwner()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null)
            {
                status.Text = "Select the structure tag that claims the Form sequence.";
                return Task.FromResult(0);
            }
            string input = Prompt("Form object[:generation] and MCID (blank for a single claim)", "", 42);
            if (input == null) return Task.FromResult(0);
            var edit = new WorkerEdit { Kind = "repair-form-owner", Number = tag.Number, Generation = tag.Generation };
            var parts = input.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            try
            {
                if (parts.Length == 2) Cli.SetFormRepairTarget(edit, parts[0], parts[1]);
                else if (parts.Length != 0) throw new InvalidDataException("Enter a Form object and its MCID, such as 26 0.");
            }
            catch (InvalidDataException error)
            {
                status.Text = error.Message;
                return Task.FromResult(0);
            }
            return ApplyEdit(edit);
        }

        private async Task ReparentStructureTag()
        {
            if (busy || !CanInspect) return;
            var tag = selected;
            if (tag == null || (tag.Children.Length == 0
                ? tag.Page < 0 || tag.Mcid < 0
                : tag.Type != tag.Role || !new[] { "Part", "Art", "Sect", "Div" }.Contains(tag.Role)))
            {
                status.Text = "Select a page tag or a standard section branch.";
                return;
            }
            string input = Prompt("Destination section (object and optional generation)", null, 18);
            if (input == null) return;
            var pieces = input.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int number, generation = 0;
            if (pieces.Length < 1 || pieces.Length > 2 || !int.TryParse(pieces[0], out number) || number < 1 ||
                (pieces.Length == 2 && (!int.TryParse(pieces[1], out generation) || generation < 0 || generation > 65535)))
            {
                status.Text = "Enter an object number and an optional generation.";
                return;
            }
            await ApplyEdit(new WorkerEdit { Kind = "reparent-leaf", Number = tag.Number, Generation = tag.Generation,
                TargetNumber = number, TargetGeneration = generation });
        }

        private Task SplitSectionBeforeSelection()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var node = tree.SelectedNode;
            var child = node == null ? null : node.Tag as TagSnapshot;
            var parent = node == null || node.Parent == null ? null : node.Parent.Tag as TagSnapshot;
            if (child == null || parent == null || node.PrevNode == null || !IsSectionOperationRole(parent))
            {
                status.Text = "Select a child after the first tag in a standard section.";
                return Task.FromResult(0);
            }
            return ApplyEdit(new WorkerEdit { Kind = "split-section", Number = parent.Number, Generation = parent.Generation,
                TargetNumber = child.Number, TargetGeneration = child.Generation });
        }

        private Task MergeSectionWithNext()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var node = tree.SelectedNode;
            var first = node == null ? null : node.Tag as TagSnapshot;
            var second = node == null || node.NextNode == null ? null : node.NextNode.Tag as TagSnapshot;
            if (!IsSectionOperationRole(first) || !IsSectionOperationRole(second) || first.Role != second.Role)
            {
                status.Text = "Select a standard section followed by a section of the same type.";
                return Task.FromResult(0);
            }
            return ApplyEdit(new WorkerEdit { Kind = "merge-sections", Number = first.Number, Generation = first.Generation,
                TargetNumber = second.Number, TargetGeneration = second.Generation });
        }

        private static bool IsSectionOperationRole(TagSnapshot tag)
        {
            return tag != null && tag.Type == tag.Role && new[] { "Part", "Art", "Sect", "Div" }.Contains(tag.Role);
        }

        private Task WrapStructureLeaf()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null || tag.Page < 0 || tag.Mcid < 0 || tag.Children.Length != 0)
            {
                status.Text = "Select a leaf tag with a resolved page MCID.";
                return Task.FromResult(0);
            }
            return EnterEdit("New container role (Sect or Div)", "Sect",
                role => new WorkerEdit { Kind = "wrap-leaf", Number = tag.Number, Generation = tag.Generation, Value = role });
        }

        private Task RemoveEmptyStructureContainer()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null || tag.Children.Length != 0 || tag.Role != tag.Type ||
                !new[] { "Part", "Art", "Sect", "Div" }.Contains(tag.Type))
            {
                status.Text = "Select an empty standard section tag.";
                return Task.FromResult(0);
            }
            return ApplyEdit(new WorkerEdit { Kind = "remove-empty-container", Number = tag.Number, Generation = tag.Generation });
        }

        private Task UnwrapStructureContainer()
        {
            if (busy || !CanInspect) return Task.FromResult(0);
            var tag = selected;
            if (tag == null || (tag.Type != "Sect" && tag.Type != "Div") || tag.Role != tag.Type || tag.Children.Length != 1)
            {
                status.Text = "Select a standard Sect or Div containing one leaf.";
                return Task.FromResult(0);
            }
            return ApplyEdit(new WorkerEdit { Kind = "unwrap-container", Number = tag.Number, Generation = tag.Generation });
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
            var term = Prompt("Find in supported PDF text", null);
            if (string.IsNullOrWhiteSpace(term)) return;
            await Perform("Searching supported PDF text…", async delegate
            {
                SetDetails("PDF text search", await document.Text("search-text", Token, term, page: page));
                status.Text = "PDF text search complete.";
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

        private async Task SmokeTagDrop(string folder)
        {
            var root = tree.Nodes[0];
            root.Expand();
            var start = root.Nodes[0];
            var end = root.Nodes[3];
            draggedTag = start;
            try
            {
                await DropTagAt(new Point(10, root.Bounds.Top + root.Bounds.Height / 2));
                if (document.Count != 0) throw new InvalidDataException("A drop on the parent added a draft edit.");
                var point = new Point(10, end.Bounds.Bottom - 3);
                var screen = tree.PointToScreen(point);
                var drag = new DragEventArgs(null, 1, screen.X, screen.Y, DragDropEffects.Move, DragDropEffects.None);
                lastDragScroll = Environment.TickCount;
                UpdateTagDrag(tree, drag);
                if (drag.Effect != DragDropEffects.Move || dropTag != end || !dropAfter)
                    throw new InvalidDataException("The structure drag did not mark the intended insertion position.");
                await DropTagAt(point);
            }
            finally
            {
                draggedTag = null;
                SetTagDrop(null, false);
            }
            if (document.Count != 1 || selected == null || selected.Number != 8 || tree.Nodes[0].Nodes[3].Tag != selected)
                throw new InvalidDataException("The structure drop did not move and retain selection on the dragged tag.");
            await ChangeHistory(false);
            if (tree.Nodes[0].Nodes[0].Tag != selected) throw new InvalidDataException("Undo did not restore the dragged tag.");
            await ChangeHistory(true);
            if (tree.Nodes[0].Nodes[3].Tag != selected) throw new InvalidDataException("Redo did not restore the drag position.");
            var path = Path.Combine(folder, "workbench-tag-reordered.pdf");
            await document.Save(path, CancellationToken.None);
            var copy = await SandboxDocument.Open(ClassicPdf.ReadFile(path), CancellationToken.None);
            if (!copy.Snapshot.Tags[0].Children.Select(tag => tag.Number).SequenceEqual(new[] { 9, 12, 13, 8, 24 }))
                throw new InvalidDataException("Verified Save As did not preserve the drag order after reopening.");
            await ChangeHistory(false);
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
            var documentDpiFixture = Path.Combine(folder, "document-image-dpi.pdf");
            if (File.Exists(documentDpiFixture))
            {
                var originalTab = activeTab;
                await LoadDocument(documentDpiFixture);
                await InspectDocumentImageDpi();
                if (!details.Text.Contains("5 image placement(s) across 4 of 4 page(s)") ||
                    !details.Text.Contains("Page 4") || !details.Text.Contains("600 × 100 DPI") || page != 0)
                    throw new InvalidDataException("Desktop document DPI inventory omitted later placements or changed the current page.");
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
                Console.WriteLine("Desktop document DPI inventory passed with placements across four pages.");
            }
            var publication = Path.Combine(folder, "publication-tools-source.pdf");
            if (File.Exists(publication))
            {
                var originalTab = activeTab;
                await LoadDocument(publication);
                await InspectPageImageDpi();
                if (!details.Text.Contains("150 × 200 DPI") || !details.Text.Contains("Inline image"))
                    throw new InvalidDataException("The desktop did not show effective DPI for the existing image placements.");
                await AnswerSmokePrompt("Chapter title for page 1", "Desktop chapter", AddChapter);
                bool listed = false;
                await UseSmokeDialog("PDF chapters", dialog =>
                {
                    var chapters = dialog.Controls.OfType<ListBox>().Single();
                    chapters.SelectedIndex = chapters.Items.Count - 1;
                    listed = chapters.Items.Count == 4 && chapters.GetItemText(chapters.SelectedItem).Contains("Desktop chapter");
                    ((Button)dialog.AcceptButton).PerformClick();
                }, ShowChapters);
                if (!listed || document.Count != 1 || page != 0) throw new InvalidDataException("The desktop chapter draft was not navigable.");
                var target = Path.Combine(folder, "workbench-chapter.pdf");
                await document.Save(target, CancellationToken.None);
                if (new PdfChapters(new ClassicPdf(ClassicPdf.ReadFile(target))).Rows.Last().Title != "Desktop chapter")
                    throw new InvalidDataException("The desktop chapter did not survive verified Save As.");
                await ChangeHistory(false);
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
                Console.WriteLine("Desktop image DPI and chapter inspection, authoring and Save As passed.");
            }
            var contentFixture = Path.Combine(folder, "marked-content-scopes.pdf");
            if (File.Exists(contentFixture))
            {
                var originalTab = activeTab;
                await LoadDocument(contentFixture);
                await InspectMarkedContent();
                if (!details.Text.Contains("4 content scope(s)") || !details.Text.Contains("27 0 R · duplicate mcid · MCID 0"))
                    throw new InvalidDataException("The Inspector did not show the Form XObject marked-content evidence.");
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
            }
            var formOwnerFixture = Path.Combine(folder, "form-owners-clean.pdf");
            if (File.Exists(formOwnerFixture))
            {
                var originalTab = activeTab;
                await LoadDocument(formOwnerFixture);
                await InspectFormParents();
                if (!details.Text.Contains("Form 26 0 R") || !details.Text.Contains("MCID 0 · sequence present · matched") ||
                    !details.Text.Contains("Whole Form · form invoked · matched"))
                    throw new InvalidDataException("The Inspector did not show both kinds of Form ParentTree ownership.");
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
            }
            var formRepairFixture = Path.Combine(folder, "form-repair-direct.pdf");
            if (File.Exists(formRepairFixture))
            {
                var originalTab = activeTab;
                await LoadDocument(formRepairFixture);
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 30);
                await AnswerSmokePrompt("Form object[:generation] and MCID (blank for a single claim)", "", RepairFormOwner);
                await InspectFormParents();
                if (!details.Text.Contains("MCID 0 · sequence present · matched"))
                    throw new InvalidDataException("The desktop Form repair did not restore the owner.");
                await ChangeHistory(false);
                await InspectFormParents();
                if (!details.Text.Contains("MCID 0 · sequence present · missing owner"))
                    throw new InvalidDataException("Undo did not return the Form owner to its null slot.");
                await ChangeHistory(true);
                await document.Save(Path.Combine(folder, "workbench-form-owner-restored.pdf"), CancellationToken.None);
                await ChangeHistory(false);
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
            }
            var annotationFixture = Path.Combine(folder, "annotation-owners-clean.pdf");
            if (File.Exists(annotationFixture))
            {
                var originalTab = activeTab;
                await LoadDocument(annotationFixture);
                await InspectAnnotationParents();
                if (!details.Text.Contains("19 0 R  /Link · tagged") || !details.Text.Contains("N/On (selected normal)") ||
                    !details.Text.Contains("MCID 0 · sequence present · matched"))
                    throw new InvalidDataException("The annotation inspector did not show both ownership paths and the selected appearance.");
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
            }
            var annotationRepairFixture = Path.Combine(folder, "annotation-repair-two-claims.pdf");
            if (File.Exists(annotationRepairFixture))
            {
                var originalTab = activeTab;
                await LoadDocument(annotationRepairFixture);
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 30);
                const string repairPrompt = "Annotation object[:generation] (blank for a single claim)";
                await AnswerSmokePrompt(repairPrompt, "19", RepairAnnotationOwner);
                await AnswerSmokePrompt(repairPrompt, "38", RepairAnnotationOwner);
                var owners = await document.ReadAnnotationOwners(page, CancellationToken.None);
                if (!owners.Annotations.Where(row => row.Subtype == "Link").Select(row => row.ParentKey).SequenceEqual(new int?[] { 10, 11 }))
                    throw new InvalidDataException("The annotation repairs did not allocate distinct keys within the same draft.");
                await ChangeHistory(false);
                owners = await document.ReadAnnotationOwners(page, CancellationToken.None);
                if (owners.Annotations.Single(row => row.Object == "38 0 R").ParentKey.HasValue)
                    throw new InvalidDataException("Undo did not remove the most recent annotation association.");
                await ChangeHistory(true);
                await document.Save(Path.Combine(folder, "workbench-annotation-owners-restored.pdf"), CancellationToken.None);
                await ChangeHistory(false);
                await ChangeHistory(false);
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
            }
            var linkFixture = Path.Combine(folder, "link-binding.pdf");
            if (File.Exists(linkFixture))
            {
                var originalTab = activeTab;
                await LoadDocument(linkFixture);
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 30);
                await AnswerSmokePrompt("Link annotation to associate (object[:generation])", "19", () => BindLinkAnnotation(false));
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 31);
                await AnswerSmokePrompt("Link annotation to move (object[:generation])", "19:0", () => BindLinkAnnotation(true));
                var moved = await document.ReadAnnotationOwners(page, CancellationToken.None);
                if (moved.Annotations[0].ObjectOwner.MappedOwner != "31 0 R" || selected.Mcid != 1)
                    throw new InvalidDataException("The desktop link transfer lost the destination text MCID or annotation owner.");
                await ChangeHistory(false);
                var undone = await document.ReadAnnotationOwners(page, CancellationToken.None);
                if (undone.Annotations[0].ObjectOwner.MappedOwner != "30 0 R") throw new InvalidDataException("Undo did not return the link to the original tag.");
                await ChangeHistory(true);
                await document.Save(Path.Combine(folder, "workbench-link-moved.pdf"), CancellationToken.None);
                int pending = document.Count;
                await UseSmokeDialog("Link alternate text", dialog => ((Button)dialog.CancelButton).PerformClick(), EditLinkAlternateText);
                if (document.Count != pending) throw new InvalidDataException("Cancel staged a link description edit.");
                await AnswerSmokePrompt("Link alternate text", "Open the help center", EditLinkAlternateText);
                await AnswerSmokePrompt("Link annotation description", "Help center link", EditLinkAnnotationDescription);
                var described = await document.ReadAnnotationOwners(page, CancellationToken.None);
                if (selected.Alt != "Open the help center" || described.Annotations[0].Description != "Help center link")
                    throw new InvalidDataException("The desktop link editors did not update both descriptions in the draft.");
                await ChangeHistory(false);
                var originalDescription = await document.ReadAnnotationOwners(page, CancellationToken.None);
                if (originalDescription.Annotations[0].Description != "Fixture link" || selected.Alt != "Open the help center")
                    throw new InvalidDataException("Undo did not restore only the annotation description.");
                await ChangeHistory(true);
                await document.Save(Path.Combine(folder, "workbench-link-described.pdf"), CancellationToken.None);
                await ChangeHistory(false);
                await ChangeHistory(false);
                await ChangeHistory(false);
                await ChangeHistory(false);
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
            }
            var linkReviewFixture = Path.Combine(folder, "link-review.pdf");
            if (File.Exists(linkReviewFixture))
            {
                var originalTab = activeTab;
                await LoadDocument(linkReviewFixture);
                await Navigate(1, zoom);
                await ShowFindings();
                findingsList.SelectedItem = findingsList.Items.Cast<Finding>().Single(row => row.Rule == DocumentAnalysis.LinkTextRule && row.Object == "30 0 R");
                if (!details.Text.Contains("Click here")) throw new InvalidDataException("The desktop link label finding omitted recovered text.");
                await NavigateFinding();
                if (page != 0 || query.Text != "30 0" || !details.Text.Contains("/S /Link"))
                    throw new InvalidDataException("The ambiguous link finding did not open its page and structure tag.");
                await ShowFindings();
                findingsList.SelectedItem = findingsList.Items.Cast<Finding>().Single(row => row.Rule == DocumentAnalysis.LinkDestinationRule && row.Object == "70 0 R");
                await NavigateFinding();
                if (query.Text != "70 0" || !details.Text.Contains("/Dest [99 0 R /Fit]"))
                    throw new InvalidDataException("The invalid destination finding did not open the link annotation.");
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
            }
            var accessibleFormFixture = Path.Combine(folder, "accessible-form.pdf");
            if (File.Exists(accessibleFormFixture))
            {
                var originalTab = activeTab;
                await LoadDocument(accessibleFormFixture);
                await InspectFormAccessibility();
                if (!details.Text.Contains("Customer.Name") || !details.Text.Contains("Send request") ||
                    details.Text.Contains("PRIVATE ENTRY") || details.Text.Contains("PRIVATE ACTION"))
                    throw new InvalidDataException("The form inspector lost label evidence or displayed a private field value.");
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 31);
                await UseSmokeDialog("Form widget object (number[:generation])", dialog => ((Button)dialog.CancelButton).PerformClick(), RepairWidgetAssociation);
                if (document.Count != 0) throw new InvalidDataException("Cancelling changed the form association draft.");
                await AnswerSmokePrompt("Form widget object (number[:generation])", "61:0", RepairWidgetAssociation);
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 32);
                await AnswerSmokePrompt("Form widget object (number[:generation])", "62", RepairWidgetAssociation);
                var attached = await document.ReadFormAccessibility(CancellationToken.None);
                if (attached.Fields[0].Widgets[1].StructureStatus != "matched" || attached.Fields[2].Widgets[0].StructureStatus != "matched")
                    throw new InvalidDataException("The workbench did not verify both widget repairs in the same draft.");
                await ChangeHistory(false);
                var undone = await document.ReadFormAccessibility(CancellationToken.None);
                if (undone.Fields[0].Widgets[1].StructureStatus != "matched" || undone.Fields[2].Widgets[0].StructureStatus != "missing-owner")
                    throw new InvalidDataException("Undo did not restore the prior widget ownership state.");
                await ChangeHistory(true);
                await document.Save(Path.Combine(folder, "workbench-accessible-form.pdf"), CancellationToken.None);
                await ChangeHistory(false);
                await ChangeHistory(false);
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
            }
            var tabOrderFixture = Path.Combine(folder, "tab-order-pdf2.pdf");
            if (File.Exists(tabOrderFixture))
            {
                var originalTab = activeTab;
                await LoadDocument(tabOrderFixture);
                await InspectAnnotationTabOrder();
                if (!details.Text.Contains("Geometry preview") || !details.Text.Contains("Verified structure order"))
                    throw new InvalidDataException("The desktop tab-order inspection omitted the geometry or ownership evidence.");
                int pending = document.Count;
                await UseSmokeDialog("Page tab order", dialog => ((Button)dialog.CancelButton).PerformClick(), EditAnnotationTabOrder);
                if (document.Count != pending) throw new InvalidDataException("Cancelling changed annotation tab order.");
                await UseSmokeDialog("Page tab order", dialog =>
                {
                    dialog.Controls.OfType<ComboBox>().Single().SelectedItem = "Widgets first";
                    ((Button)dialog.AcceptButton).PerformClick();
                }, EditAnnotationTabOrder);
                await UseSmokeDialog("Move annotation in tab order", dialog =>
                {
                    var controls = dialog.Controls.OfType<ComboBox>().ToDictionary(control => control.AccessibleName);
                    controls["Annotation to move"].SelectedItem = "60 0 R  /Link";
                    controls["Anchor annotation"].SelectedItem = "61 0 R  /Link";
                    ((Button)dialog.AcceptButton).PerformClick();
                }, MoveAnnotationTabOrder);
                var moved = await document.ReadAnnotationTabOrder(page, null, CancellationToken.None);
                if (moved.Mode != "W" || !moved.EffectiveOrder.SequenceEqual(new[] { "62 0 R", "60 0 R", "61 0 R", "63 0 R" }))
                    throw new InvalidDataException("The desktop tab-order edits did not update the widget and link sequence.");
                bool focusVerified = false;
                await UseSmokeDialog("Annotation keyboard sequence", dialog =>
                {
                    var steps = dialog.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().ToArray();
                    bool startedOnWidget = steps[0].Focused && steps[0].Text.Contains("62 0 R");
                    dialog.SelectNextControl(steps[0], true, true, true, false);
                    bool advanced = steps[1].Focused && steps[1].Text.Contains("60 0 R");
                    dialog.SelectNextControl(steps[1], false, true, true, false);
                    focusVerified = startedOnWidget && advanced && steps[0].Focused;
                    steps[1].PerformClick();
                }, ReviewAnnotationKeyboardOrder);
                if (!focusVerified || query.Text != "60 0" || !details.Text.Contains("/Subtype /Link"))
                    throw new InvalidDataException("Keyboard sequence preview did not follow forward and reverse focus order and open the annotation.");
                await ChangeHistory(false);
                var prior = await document.ReadAnnotationTabOrder(page, null, CancellationToken.None);
                if (prior.Mode != "W" || prior.EffectiveOrder[1] != "61 0 R")
                    throw new InvalidDataException("Undo did not restore the earlier annotation sequence.");
                await ChangeHistory(true);
                await document.Save(Path.Combine(folder, "workbench-tab-order.pdf"), CancellationToken.None);
                await ChangeHistory(false);
                await ChangeHistory(false);
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
            }
            var mixedOwnerFixture = Path.Combine(folder, "mixed-owner-repair.pdf");
            if (File.Exists(mixedOwnerFixture))
            {
                var originalTab = activeTab;
                await LoadDocument(mixedOwnerFixture);
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 32);
                await AnswerSmokePrompt("Annotation object[:generation] (blank for a single claim)", "", RepairAnnotationOwner);
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 30);
                await AnswerSmokePrompt("Form object[:generation] and MCID (blank for a single claim)", "", RepairFormOwner);
                var annotation = await document.ReadAnnotationOwners(page, CancellationToken.None);
                var form = await document.ReadFormOwners(page, CancellationToken.None);
                if (annotation.Annotations[0].ObjectOwner.OwnerStatus != "matched" || form.Forms[0].Associations[0].OwnerStatus != "matched")
                    throw new InvalidDataException("An annotation insertion shifted the Form repair to the wrong ParentTree slot.");
                await document.Save(Path.Combine(folder, "workbench-mixed-owners-restored.pdf"), CancellationToken.None);
                await ChangeHistory(false);
                await ChangeHistory(false);
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
            }
            await PreviewSemanticReadingOrder();
            if (!details.Text.Contains("Tagged reading-order preview") || !details.Text.Contains("Pagivault fixture"))
                throw new InvalidDataException("The reading-order Inspector did not show supported tagged text.");
            var autoTagSource = Path.Combine(folder, "auto-tag-source.pdf");
            if (File.Exists(autoTagSource))
            {
                var originalTab = activeTab;
                int originalCount = tabs.TabCount;
                await LoadDocument(autoTagSource);
                bool reviewed = false, reordered = false, visualReviewed = false;
                Exception reviewError = null;
                await UseSmokeDialog("Review proposed PDF tags", async dialog =>
                {
                    try
                    {
                        var visual = (AutoTagReviewDialog)dialog;
                        await visual.PageReady;
                        var summary = dialog.Controls.OfType<TextBox>().Single();
                        reviewed = summary.Text.Contains("H1  Quarterly notes") && summary.Text.Contains("Figure") &&
                            summary.Text.Contains("Left column line 1") && dialog.AcceptButton == null;
                        var orderTree = dialog.Controls.OfType<TreeView>().Single();
                        var panels = dialog.Controls.OfType<FlowLayoutPanel>();
                        var buttons = panels.Single(panel => panel.Dock == DockStyle.Bottom).Controls.OfType<Button>();
                        var roleActions = panels.Single(panel => panel.Dock == DockStyle.Top);
                        var role = roleActions.Controls.OfType<ComboBox>().Single();
                        var apply = roleActions.Controls.OfType<Button>().Single();
                        var up = buttons.Single(control => control.Text == "Move &up");
                        var down = buttons.Single(control => control.Text == "Move &down");
                        var reset = buttons.Single(control => control.Text == "&Reset review");
                        bool pagesFixed = !up.Enabled && !down.Enabled && !role.Enabled;
                        var canvas = dialog.Controls.OfType<AutoTagPageCanvas>().Single();
                        var firstPage = orderTree.Nodes[0];
                        var titleNode = firstPage.Nodes[0];
                        bool firstRaster = canvas.HasImage && canvas.Page == 1 && !canvas.RegionBounds(0).IsEmpty;
                        if (firstRaster)
                        {
                            SendReviewPointer(canvas, 0x0201, canvas.RegionBounds(0), true);
                            SendReviewPointer(canvas, 0x0202, canvas.RegionBounds(0), false);
                        }
                        bool clicked = orderTree.SelectedNode == titleNode;
                        var lastBox = canvas.RegionBounds(firstPage.Nodes.Count - 1);
                        if (clicked && !lastBox.IsEmpty)
                        {
                            SendReviewPointer(canvas, 0x0201, canvas.RegionBounds(0), true);
                            SendReviewPointer(canvas, 0x0200, lastBox, true);
                            SendReviewPointer(canvas, 0x0202, lastBox, false);
                        }
                        bool dragged = firstPage.Nodes[firstPage.Nodes.Count - 1] == titleNode && visual.ChangedReview() != null;
                        orderTree.SelectedNode = orderTree.Nodes[1];
                        await visual.PageReady;
                        bool secondRaster = canvas.HasImage && canvas.Page == 2 && !canvas.RegionBounds(0).IsEmpty;
                        orderTree.SelectedNode = orderTree.Nodes[0];
                        var superseded = visual.PageReady;
                        orderTree.SelectedNode = orderTree.Nodes[1];
                        await Task.WhenAll(superseded, visual.PageReady);
                        visualReviewed = firstRaster && clicked && dragged && secondRaster && canvas.HasImage && canvas.Page == 2;
                        reset.PerformClick();
                        await visual.PageReady;
                        orderTree.SelectedNode = orderTree.Nodes[0].Nodes[1].Nodes[1];
                        up.PerformClick();
                        var edit = ((AutoTagReviewDialog)dialog).ChangedReview();
                        bool nestedMoved = edit != null && edit.Groups.Length == 1 &&
                            summary.Text.IndexOf("The second line follows.", StringComparison.Ordinal) <
                            summary.Text.IndexOf("Work continued in April.", StringComparison.Ordinal);
                        orderTree.SelectedNode = orderTree.Nodes[0].Nodes[0];
                        role.SelectedIndex = role.FindStringExact("H2");
                        apply.PerformClick();
                        orderTree.SelectedNode = orderTree.Nodes[0].Nodes[3].Nodes[0].Nodes[0];
                        role.SelectedIndex = role.FindStringExact("TH (Column header)");
                        apply.PerformClick();
                        edit = ((AutoTagReviewDialog)dialog).ChangedReview();
                        bool rolesChanged = edit != null && edit.Roles.Length == 2 &&
                            summary.Text.Contains("H2  Quarterly notes") && summary.Text.Contains("TH (Column header)  North");
                        reset.PerformClick();
                        bool restored = ((AutoTagReviewDialog)dialog).ChangedReview() == null && summary.Text.Contains("H1  Quarterly notes");
                        orderTree.SelectedNode = orderTree.Nodes[0].Nodes[0];
                        down.PerformClick();
                        reordered = pagesFixed && nestedMoved && rolesChanged && restored && ((AutoTagReviewDialog)dialog).ChangedReview() != null;
                    }
                    catch (Exception error) { reviewError = error; }
                    finally { ((Button)dialog.CancelButton).PerformClick(); }
                }, PreviewAutoTags);
                if (reviewError != null) throw new InvalidDataException("The rendered proposal review failed.", reviewError);
                if (!reviewed || !reordered || !visualReviewed || document.Count != 0 || tree.Nodes.Count != 0)
                    throw new InvalidDataException("Closing the proposed-tag review changed the source or omitted the layout.");
                await CloseTab();
                var reviewedCopy = Path.Combine(folder, "auto-tag-roles-verified.pdf");
                await LoadDocument(reviewedCopy);
                if (tree.Nodes.Count != 1 || document.Snapshot.Tags.Single().Role != "Document")
                    throw new InvalidDataException("The verified tagged copy did not expose its new structure in the desktop.");
                var tags = Nodes(tree.Nodes).Select(node => (TagSnapshot)node.Tag);
                if (!tags.Any(tag => tag.Role == "H2") || !tags.Any(tag => tag.Role == "TH" && tag.HeaderScope == "Column"))
                    throw new InvalidDataException("The reopened desktop structure omitted the revised heading or table header.");
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
                if (tabs.TabCount != originalCount || activeTab != originalTab)
                    throw new InvalidDataException("The desktop did not restore its tab state after the auto-tag smoke check.");
                Console.WriteLine("Desktop auto-tag role and sibling edits, reset and cancellation passed. Reviewed roles reopened in the structure pane.");
                Console.WriteLine("Desktop rendered proposal passed region selection, drag reorder, and rapid page navigation.");
            }
            var imageFormSource = Path.Combine(folder, "image-form-tags-source.pdf");
            if (File.Exists(Path.Combine(folder, "tagged-page-reordered.pdf")))
                await SmokeTaggedPageOrder(Path.Combine(folder, "auto-tag-verified.pdf"));
            if (File.Exists(imageFormSource))
            {
                var originalTab = activeTab;
                await LoadDocument(imageFormSource);
                bool reviewed = false;
                await UseSmokeDialog("Review proposed PDF tags", dialog =>
                {
                    string summary = dialog.Controls.OfType<TextBox>().Single().Text;
                    reviewed = summary.Contains("single figure at its page placement") && summary.Contains("Separate caption");
                    ((Button)dialog.CancelButton).PerformClick();
                }, PreviewAutoTags);
                if (!reviewed) throw new InvalidDataException("The auto-tag review omitted the Form placement or surrounding text.");
                if (document.Count != 0 || tree.Nodes.Count != 0)
                    throw new InvalidDataException("Closing the Form proposal changed the untagged document.");
                await CloseTab();
                await LoadDocument(Path.Combine(folder, "image-form-tags-verified.pdf"));
                if (document.Snapshot.Tags.Single().Children.SelectMany(section => section.Children)
                    .Count(tag => tag.Role == "Figure") != 3)
                    throw new InvalidDataException("The desktop did not reopen each independently tagged Form placement.");
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
                Console.WriteLine("Desktop image Form proposal and reopened Figure tags passed.");
            }
            var nativeFormSource = Path.Combine(folder, "native-form-tags-source.pdf");
            if (File.Exists(nativeFormSource))
            {
                var originalTab = activeTab;
                await LoadDocument(nativeFormSource);
                bool reviewed = false;
                await UseSmokeDialog("Review proposed PDF tags", dialog =>
                {
                    string summary = dialog.Controls.OfType<TextBox>().Single().Text;
                    reviewed = summary.Contains("text inside Form placements") && summary.Contains("First Form line");
                    ((Button)dialog.CancelButton).PerformClick();
                }, PreviewAutoTags);
                if (!reviewed || document.Count != 0 || tree.Nodes.Count != 0)
                    throw new InvalidDataException("The desktop Form text review omitted its content or modified the source.");
                await CloseTab();
                await LoadDocument(Path.Combine(folder, "native-form-tags-verified.pdf"));
                tree.SelectedNode = Nodes(tree.Nodes).First(node => ((TagSnapshot)node.Tag).FormStream != null);
                selected = (TagSnapshot)tree.SelectedNode.Tag;
                await UpdateSelection();
                if (!details.Text.Contains(selected.FormStream + "  ·  Claimed MCID ") || selected.Mcid != -1)
                    throw new InvalidDataException("The desktop Inspector did not distinguish the Form stream MCID from a page MCID.");
                await PreviewSemanticReadingOrder();
                if (!details.Text.Contains("First Form line")) throw new InvalidDataException("The desktop reading-order preview lost the Form text.");
                await SmokeFormReadingOrder();
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
                Console.WriteLine("Desktop native Form text proposal, scope and semantic reading-order preview passed.");
            }
            var semanticFixture = Path.Combine(folder, "semantic-preview.pdf");
            if (File.Exists(semanticFixture))
            {
                var originalTab = activeTab;
                await LoadDocument(semanticFixture);
                string[] categories = { "Headings", "Links", "Tables", "Form fields" };
                int[] referenceNumbers = { 12, 38, 13, 39 };
                for (int i = 0; i < categories.Length; i++)
                {
                    string category = categories[i];
                    await UseSmokeDialog("Tagged " + category.ToLowerInvariant(), dialog =>
                        ((Button)dialog.AcceptButton).PerformClick(), () => ChooseStructureTag(category));
                    if (selected == null || selected.Number != referenceNumbers[i] || page != 0)
                        throw new InvalidDataException("Tagged element navigation selected the wrong object or page.");
                }
                var taggedTable = await document.ExportTable(13, 0, CancellationToken.None);
                if (taggedTable.Rows != 2 || taggedTable.Columns != 2 || taggedTable.Cells[0].Text != "Group")
                    throw new InvalidDataException("The desktop table command did not recover the selected tag grid.");
                await PreviewSemanticReadingOrder();
                if (!details.ReadOnly || string.IsNullOrWhiteSpace(details.AccessibilityObject.Name) ||
                    !details.Text.Contains("Sample display label") || details.Text.Contains("PRIVATE FIELD VALUE"))
                    throw new InvalidDataException("The desktop reading-order preview did not expose only the form label.");
                await SmokeSemanticHtml();
                await CloseTab();
                if (activeTab != originalTab) await ActivateTab(originalTab);
            }
            var speechFixture = Path.Combine(folder, "long-speech-preview.pdf");
            if (File.Exists(speechFixture)) await SmokeReadAloud(speechFixture);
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
            SetDetails("Object browser test", "");
            using (var selectObject = new System.Windows.Forms.Timer { Interval = 50 })
            {
                selectObject.Tick += delegate
                {
                    var browser = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "PDF object browser");
                    if (browser == null) return;
                    selectObject.Stop();
                    var rows = browser.Controls.OfType<ListView>().Single();
                    var figure = rows.Items.Cast<ListViewItem>().SingleOrDefault(row => row.Text == "8");
                    if (figure == null) { browser.Close(); return; }
                    rows.SelectedItems.Clear();
                    figure.Selected = true;
                    var inspect = (Button)browser.AcceptButton;
                    if (inspect.Enabled) inspect.PerformClick();
                    if (browser.DialogResult != DialogResult.OK) browser.Close();
                };
                selectObject.Start();
                await BrowsePdfObjects();
            }
            if (!details.Text.Contains("/Diagram")) throw new InvalidDataException("Object browser did not open an object in the Inspector.");
            await UseSmokeDialog("Matching structure tags", dialog => ((Button)dialog.AcceptButton).PerformClick(),
                () => AnswerSmokePrompt("Find tag type or mapped role", "/P", FindStructureTagType));
            if (selected == null || selected.Number != 9 || !details.Text.Contains("Mapped role  /P"))
                throw new InvalidDataException("Tag type search did not navigate to the matching paragraph.");
            tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 8);
            await UpdateSelection();
            await ShowFindings();
            var reportBefore = await document.Report(CancellationToken.None);
            if (!ReferenceEquals(reportBefore, await document.Report(CancellationToken.None)))
                throw new InvalidDataException("The current revision did not reuse its validated report.");
            findingsList.SelectedItem = findingsList.Items.Cast<Finding>().Single(row => row.Rule == "PV-FIGURE");
            if (!details.Text.Contains("PV-FIGURE") || !details.Text.Contains("8 0 R") || viewport.Width < 480 || details.Width < 180)
                throw new InvalidDataException("Findings or desktop pane sizing failed.");
            await NavigateFinding();
            if (findingsPanel.Visible || query.Text != "8 0" || !details.Text.Contains("/Diagram"))
                throw new InvalidDataException("The finding did not open its evidence object.");
            var policy = Path.Combine(folder, "review-policy.json");
            string testedProfile = null;
            ProfileReview profileBefore = null;
            if (File.Exists(policy))
            {
                testedProfile = ReviewProfile.ReadFile(policy);
                await RunReviewProfile(policy);
                profileBefore = await document.ValidateProfile(testedProfile, CancellationToken.None);
                if (!ReferenceEquals(profileBefore, await document.ValidateProfile(testedProfile, CancellationToken.None)) ||
                    ReferenceEquals(profileBefore, await document.ValidateProfile(testedProfile + " ", CancellationToken.None)))
                    throw new InvalidDataException("The profile cache did not distinguish identical and changed profile bytes.");
                if (!details.Text.Contains("Local review") || !details.Text.Contains("Profile SHA-256") ||
                    !details.Text.Contains("Figures go through a separate visual review.") || !details.Text.Contains("PV-FIGURE"))
                    throw new InvalidDataException("The desktop review profile omitted its excluded evidence or provenance.");
            }
            await ApplyEdit(new WorkerEdit { Kind = "alt", Number = selected.Number, Generation = selected.Generation, Value = "Teal figure" });
            if (ReferenceEquals(reportBefore, await document.Report(CancellationToken.None)))
                throw new InvalidDataException("The draft reused a stale validation report.");
            if (profileBefore != null)
            {
                var updatedProfile = await document.ValidateProfile(testedProfile, CancellationToken.None);
                if (ReferenceEquals(profileBefore, updatedProfile) || !updatedProfile.Excluded.Any(item =>
                    item.Finding.Rule == "PV-FIGURE" && item.Finding.Level == "Manual"))
                    throw new InvalidDataException("The edited draft used stale profile evidence.");
            }
            await CompareFindings(input);
            if (!details.Text.Contains("1 introduced · 1 resolved") || !details.Text.Contains("8 0 R"))
                throw new InvalidDataException("The findings comparison did not compare the current draft to its baseline.");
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
            foreach (var inspection in new[] { "tag-attributes.pdf", "tag-role-map-namespaces.pdf" })
            {
                var path = Path.Combine(folder, inspection);
                if (!File.Exists(path)) continue;
                await LoadDocument(path);
                choosingTag = true;
                try { tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 7); }
                finally { choosingTag = false; }
                await UpdateSelection();
                if (inspection == "tag-attributes.pdf")
                {
                    await InspectTagAttributes();
                    if (!details.Text.Contains("Class /PrintClass") || !details.Text.Contains("Owner /Layout") ||
                        !details.Text.Contains("Revision 2") || !details.Text.Contains("/TextAlign /Center"))
                        throw new InvalidDataException("Desktop tag attribute evidence is incomplete.");
                }
                else
                {
                    await InspectTagRoleMap();
                    if (!details.Text.Contains("Terminal role /Document") || !details.Text.Contains("/Intermediate") ||
                        !details.Text.Contains("Namespace object 42 0 R") || !details.Text.Contains("urn:pagivault:target"))
                        throw new InvalidDataException("Desktop role mapping evidence is incomplete.");
                }
                if (document.Count != 0) throw new InvalidDataException("Tag inspection changed the draft.");
                await CloseTab();
                if (activeTab != first) await ActivateTab(first);
                Console.WriteLine("Desktop tag inspection passed " + inspection);
            }
            var bulkRoles = Path.Combine(folder, "replace-tag-roles-source.pdf");
            if (File.Exists(bulkRoles))
            {
                await LoadDocument(bulkRoles);
                var matching = Nodes(tree.Nodes).Count(node => ((TagSnapshot)node.Tag).Type == "P");
                await UseSmokeDialog("Replace tag roles", dialog =>
                {
                    var pickers = dialog.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<ComboBox>().ToArray();
                    pickers[0].SelectedItem = "P";
                    pickers[1].SelectedItem = "H2";
                    ((Button)dialog.AcceptButton).PerformClick();
                }, ReplaceTagRoles);
                if (document.Count != 1 || Nodes(tree.Nodes).Count(node => ((TagSnapshot)node.Tag).Type == "H2") != matching)
                    throw new InvalidDataException("Desktop replacement did not change every matching authored role.");
                await ChangeHistory(false);
                if (Nodes(tree.Nodes).Count(node => ((TagSnapshot)node.Tag).Type == "P") != matching)
                    throw new InvalidDataException("Desktop bulk role Undo did not restore every match.");
                await CloseTab();
                if (activeTab != first) await ActivateTab(first);
                Console.WriteLine("Desktop bulk tag role replacement passed selection and Undo.");
            }
            var associatedFiles = Path.Combine(folder, "tag-associated-files.pdf");
            if (File.Exists(associatedFiles))
            {
                await LoadDocument(associatedFiles);
                choosingTag = true;
                try { tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 7); }
                finally { choosingTag = false; }
                await UpdateSelection();
                await InspectTagAssociatedFiles();
                if (!details.Text.Contains("Totals Ω.csv") || !details.Text.Contains("Relationship /Data") ||
                    !details.Text.Contains("text/csv") || !details.Text.Contains("external reference") || document.Count != 0)
                    throw new InvalidDataException("Desktop associated-file inspection omitted read-only tag metadata.");
                await CloseTab();
                if (activeTab != first) await ActivateTab(first);
                Console.WriteLine("Desktop tag associated files passed read-only Unicode, relationship and media type inspection.");
            }
            var orderSource = Path.Combine(folder, "document-reading-order.pdf");
            if (File.Exists(orderSource))
            {
                await LoadDocument(orderSource);
                await UseSmokeDialog("Document reading order", dialog =>
                {
                    var list = dialog.Controls.OfType<ListView>().Single();
                    if (list.Items.Count != 5 || list.Items[0].SubItems[1].Text != "2" ||
                        list.Items[1].SubItems[5].Text != "Backward" || list.Items[2].SubItems[1].Text != "Unresolved")
                        throw new InvalidDataException("Document order omitted a known transition or an unlocated row.");
                    list.Items[0].Selected = true;
                    ((Button)dialog.AcceptButton).PerformClick();
                }, ReviewDocumentReadingOrder);
                if (selected == null || selected.Number != 11 || page != 1)
                    throw new InvalidDataException("Document order did not navigate to the selected content's declared page.");
                await CloseTab();
                if (activeTab != first) await ActivateTab(first);
                Console.WriteLine("Desktop document reading order passed logical sequence and cross-page evidence navigation.");
            }
            var branchMove = Path.Combine(folder, "tag-branch-source.pdf");
            if (File.Exists(branchMove))
            {
                await LoadDocument(branchMove);
                choosingTag = true;
                try { tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 11); }
                finally { choosingTag = false; }
                await UpdateSelection();
                await AnswerSmokePrompt("Destination section (object and optional generation)", "14", ReparentStructureTag);
                var moved = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 11);
                if (((TagSnapshot)moved.Parent.Tag).Number != 14 || ((TagSnapshot)moved.Tag).Page != 0 || document.Count != 1)
                    throw new InvalidDataException("Desktop branch reparenting changed the page or missed its destination.");
                await ChangeHistory(false);
                moved = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 11);
                if (((TagSnapshot)moved.Parent.Tag).Number != 10 || document.Count != 0)
                    throw new InvalidDataException("Desktop Undo did not restore the branch.");
                choosingTag = true;
                try { tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 13); }
                finally { choosingTag = false; }
                await UpdateSelection();
                await SplitSectionBeforeSelection();
                var retained = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 11);
                if (retained.Nodes.Count != 1 || retained.NextNode == null || document.Count != 1)
                    throw new InvalidDataException("Desktop split did not create a following section.");
                choosingTag = true;
                try { tree.SelectedNode = retained; }
                finally { choosingTag = false; }
                await UpdateSelection();
                await MergeSectionWithNext();
                retained = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 11);
                if (retained.Nodes.Count != 2 || retained.NextNode != null || document.Count != 2)
                    throw new InvalidDataException("Desktop merge did not restore the logical section order.");
                await ChangeHistory(false);
                await ChangeHistory(false);
                await CloseTab();
                if (activeTab != first) await ActivateTab(first);
                Console.WriteLine("Desktop section branch moves passed prompt, page preservation and Undo.");
                Console.WriteLine("Desktop section splitting and merging passed selection and Undo.");
            }
            var emptyContainer = Path.Combine(folder, "tag-reparent-source.pdf");
            if (File.Exists(emptyContainer))
            {
                await LoadDocument(emptyContainer);
                choosingTag = true;
                try { tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 24); }
                finally { choosingTag = false; }
                await UpdateSelection();
                await RemoveEmptyStructureContainer();
                if (Nodes(tree.Nodes).Any(node => ((TagSnapshot)node.Tag).Number == 24) || document.Count != 1)
                    throw new InvalidDataException("Desktop empty tag removal failed.");
                await ChangeHistory(false);
                if (!Nodes(tree.Nodes).Any(node => ((TagSnapshot)node.Tag).Number == 24))
                    throw new InvalidDataException("Undo did not restore the empty container.");
                await ChangeHistory(true);
                if (Nodes(tree.Nodes).Any(node => ((TagSnapshot)node.Tag).Number == 24))
                    throw new InvalidDataException("Redo did not remove the empty container.");
                await ChangeHistory(false);
                await CloseTab();
                if (activeTab != first) await ActivateTab(first);
                Console.WriteLine("Desktop empty section tag removal passed Undo and Redo.");
            }
            var wrapped = Path.Combine(folder, "tag-wrapped.pdf");
            if (File.Exists(wrapped))
            {
                await LoadDocument(wrapped);
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Role == "Div");
                await UpdateSelection();
                await UnwrapStructureContainer();
                if (Nodes(tree.Nodes).Any(node => ((TagSnapshot)node.Tag).Role == "Div"))
                    throw new InvalidDataException("Desktop unwrapping retained the removed container.");
                await InspectOrphanTags();
                if (!details.Text.Contains("1 possible orphaned tags") || !details.Text.Contains("StructElem dictionary outside"))
                    throw new InvalidDataException("The desktop orphan report missed the retained container object.");
                await ChangeHistory(false);
                if (!Nodes(tree.Nodes).Any(node => ((TagSnapshot)node.Tag).Role == "Div"))
                    throw new InvalidDataException("Undo did not restore the unwrapped container.");
                await CloseTab();
                if (activeTab != first) await ActivateTab(first);
            }
            var bulkHeadings = Path.Combine(folder, "headings-batch.pdf");
            if (File.Exists(bulkHeadings))
            {
                await LoadDocument(bulkHeadings);
                await UseSmokeDialog("Change multiple heading levels", dialog =>
                {
                    var choices = dialog.Controls.OfType<ListBox>().Single();
                    choices.SetSelected(0, true);
                    choices.SetSelected(1, true);
                    dialog.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<NumericUpDown>().Single().Value = 2;
                    ((Button)dialog.AcceptButton).PerformClick();
                }, EditHeadingLevels);
                var updatedHeadings = Nodes(tree.Nodes).Select(node => (TagSnapshot)node.Tag)
                    .Where(tag => tag.Number == 12 || tag.Number == 27).ToArray();
                if (document.Count != 1 || updatedHeadings.Length != 2 || updatedHeadings.Any(tag => tag.Role != "H2"))
                    throw new InvalidDataException("Bulk heading edits did not land as one reversible change.");
                await ChangeHistory(false);
                if (document.Count != 0 || !Nodes(tree.Nodes).Any(node => ((TagSnapshot)node.Tag).Role == "H4"))
                    throw new InvalidDataException("Undo did not restore the whole heading batch.");
                await ChangeHistory(true);
                if (document.Count != 1 || Nodes(tree.Nodes).Any(node => ((TagSnapshot)node.Tag).Role == "H4"))
                    throw new InvalidDataException("Redo did not restore the whole heading batch.");
                await ChangeHistory(false);
                await CloseTab();
                if (activeTab != first) await ActivateTab(first);
            }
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
                await Navigate(0, 1, 90);
                await ArmPageTool("recognize-region");
                // The title at x=6…75% and y=16…33% moves to x=67…84%, y=6…75% at 90 degrees.
                dragStart = Point.Round(new PointF(.67f * pageView.Width, .06f * pageView.Height));
                await UsePageTool(Point.Round(new PointF(.84f * pageView.Width, .75f * pageView.Height)));
                if (details.Text.Trim() != "SCANNED ENGLISH TEXT" || document.Count != 0 || markupTool != null)
                    throw new InvalidDataException("The rotated desktop region did not recognize just the selected text.");
                await Navigate(0, 1, 0);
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
            var tagged = Path.Combine(folder, "column-span-repair.pdf");
            if (File.Exists(tagged))
            {
                if (tabs.TabCount == 6)
                {
                    await ActivateTab(tabs.TabPages.Single(tab => ((TabState)tab.Tag).File == second));
                    await CloseTab();
                }
                await LoadDocument(tagged);
                await SmokeTagDrop(folder);
                var tableNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 13);
                await UseSmokeDialog("Structure category", dialog =>
                {
                    dialog.Controls.OfType<ComboBox>().Single().SelectedItem = "Tables";
                    ((Button)dialog.AcceptButton).PerformClick();
                }, ChooseStructureCategory);
                if (!tableNode.IsExpanded || !tableNode.Nodes[0].IsExpanded)
                    throw new InvalidDataException("Category expansion did not open the table and its row.");
                await UseSmokeDialog("Structure category", dialog =>
                {
                    dialog.Controls.OfType<ComboBox>().Single().SelectedItem = "Tables";
                    dialog.Controls.OfType<Button>().Single(button => button.DialogResult == DialogResult.No).PerformClick();
                }, ChooseStructureCategory);
                if (tableNode.IsExpanded || !tableNode.Parent.IsExpanded)
                    throw new InvalidDataException("Category collapse changed the unrelated parent branch.");
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 12);
                await UpdateSelection();
                await AnswerSmokePrompt("Heading level (1–6)", "1", EditHeadingLevel);
                if (selected == null || selected.Role != "H1") throw new InvalidDataException("Heading edit did not update the structure tree.");
                await ChangeHistory(false);
                if (selected == null || selected.Role != "H3") throw new InvalidDataException("Heading undo did not restore the original role.");
                await ChangeHistory(true);
                if (selected == null || selected.Role != "H1") throw new InvalidDataException("Heading redo did not restore the edited role.");
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 15);
                await UpdateSelection();
                await AnswerSmokePrompt("Header scope (Row, Column or Both)", "Both", EditHeaderScope);
                if (selected == null || selected.HeaderScope != "Both") throw new InvalidDataException("Header scope edit did not update the Inspector.");
                await ChangeHistory(false);
                if (selected == null || selected.HeaderScope != "Column") throw new InvalidDataException("Header undo did not restore Column scope.");
                await ChangeHistory(true);
                if (selected == null || selected.HeaderScope != "Both") throw new InvalidDataException("Header redo did not restore Both scope.");
                await AnswerSmokePrompt("Cell span (rows, columns)", "1, 2", EditCellSpan);
                if (selected == null || selected.ColSpan != 2 || selected.HeaderScope != "Both")
                    throw new InvalidDataException("Span editing did not preserve the pending header scope.");
                await ChangeHistory(false);
                if (selected == null || selected.ColSpan != 1 || selected.HeaderScope != "Both")
                    throw new InvalidDataException("Span undo did not preserve the preceding table edit.");
                await ChangeHistory(true);
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 22);
                await UpdateSelection();
                await AnswerSmokePrompt("Header objects (comma-separated numbers or number:generation)", "15", EditCellHeaders);
                if (!selected.TableDetails.Contains("Headers  [<506167697661756C742E31352E30>]"))
                    throw new InvalidDataException("The Inspector did not show the header identifier assigned to the data cell.");
                await ChangeHistory(false);
                if (!selected.TableDetails.Contains("Headers  Unspecified"))
                    throw new InvalidDataException("Undo did not remove the header association.");
                await ChangeHistory(true);
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 13);
                await InspectTableGrid();
                if (!details.Text.Contains("2 rows × 2 columns") || !details.Text.Contains("R2 C2"))
                    throw new InvalidDataException("The desktop table grid did not display the repaired layout.");
                await InspectPageParentTree();
                if (!details.Text.Contains("MCID 2: matched") || !details.Text.Contains("ParentTree: 12 0 R"))
                    throw new InvalidDataException("The desktop ParentTree inspection did not show the original heading association.");
                tree.SelectedNode = Nodes(tree.Nodes).Single(node => ((TagSnapshot)node.Tag).Number == 9);
                await UpdateSelection();
                if (selected.Mcid >= 0) throw new InvalidDataException("Expected an unresolved caption owner.");
                await RepairParentOwner();
                if (selected.Mcid != 1) throw new InvalidDataException("Desktop repair did not restore the caption owner.");
                await ChangeHistory(false);
                if (selected.Mcid >= 0) throw new InvalidDataException("Undo did not restore the missing ParentTree owner.");
                await ChangeHistory(true);
                if (selected.Mcid != 1) throw new InvalidDataException("Redo did not restore the caption owner.");
                await AnswerSmokePrompt("Destination section (object and optional generation)", "24", ReparentStructureTag);
                if (((TagSnapshot)tree.SelectedNode.Parent.Tag).Number != 24 || selected.Mcid != 1)
                    throw new InvalidDataException("Desktop reparenting did not preserve the caption association.");
                await ChangeHistory(false);
                if (((TagSnapshot)tree.SelectedNode.Parent.Tag).Number != 7)
                    throw new InvalidDataException("Undo did not restore the original parent.");
                await ChangeHistory(true);
                if (((TagSnapshot)tree.SelectedNode.Parent.Tag).Number != 24)
                    throw new InvalidDataException("Redo did not restore the destination parent.");
                await AnswerSmokePrompt("New container role (Sect or Div)", "Div", WrapStructureLeaf);
                if (((TagSnapshot)tree.SelectedNode.Parent.Tag).Role != "Div" || selected.Mcid != 1)
                    throw new InvalidDataException("The new Div did not contain the caption with its original MCID.");
                await ChangeHistory(false);
                if (((TagSnapshot)tree.SelectedNode.Parent.Tag).Number != 24)
                    throw new InvalidDataException("Undo did not remove the new Div while preserving the destination.");
                await ChangeHistory(true);
                await ApplyEdit(new WorkerEdit { Kind = "note", Page = 0, X = 0.10, Y = 0.80, Value = "Grouping test" });
                if (((TagSnapshot)tree.SelectedNode.Parent.Tag).Role != "Div")
                    throw new InvalidDataException("A visual draft edit did not preserve the newly allocated tag.");
                await document.Save(Path.Combine(folder, "workspace-table-edited.pdf"), CancellationToken.None);
            }
            Console.WriteLine("Desktop smoke passed: welcome, theming, tabs, markup, isolated rendering, overlays, zoom/rotation, thumbnails, search, findings navigation, comparison, heading and table edits, and verified Save As.");
        }

        private static Task AnswerSmokePrompt(string title, string value, Func<Task> action)
        {
            return UseSmokeDialog(title, dialog =>
            {
                dialog.Controls.OfType<TextBox>().Single().Text = value;
                ((Button)dialog.AcceptButton).PerformClick();
            }, action);
        }

        private static async Task UseSmokeDialog(string title, Action<Form> interact, Func<Task> action)
        {
            using (var answer = new System.Windows.Forms.Timer { Interval = 50 })
            {
                answer.Tick += delegate
                {
                    var editor = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == title);
                    if (editor == null) return;
                    answer.Stop();
                    interact(editor);
                };
                answer.Start();
                await action();
            }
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

        private async Task SmokeSemanticHtml()
        {
            var snapshot = await document.ReadSemantics(CancellationToken.None);
            Exception failure = null;
            await UseSmokeDialog("Semantic HTML preview", async window =>
            {
                try
                {
                    var dialog = (SemanticHtmlDialog)window;
                    if (await Task.WhenAny(dialog.RenderReady, Task.Delay(15000)) != dialog.RenderReady || !await dialog.RenderReady)
                        throw new InvalidDataException("Windows did not finish rendering semantic HTML.");
                    var tabs = dialog.Controls.OfType<TabControl>().Single();
                    var browser = tabs.TabPages[0].Controls.OfType<WebBrowser>().Single();
                    var definition = browser.Document;
                    if (definition.GetElementsByTagName("table").Count != 1 ||
                        definition.GetElementsByTagName("img").Count != 0 ||
                        !definition.Body.InnerText.Contains("Sample display label"))
                        throw new InvalidDataException("The rendered semantic preview lost the accessible table or decoded literal text as markup.");
                    tabs.SelectedIndex = 1;
                    var source = tabs.SelectedTab.Controls.OfType<TextBox>().Single();
                    if (!source.ReadOnly || source.Text != snapshot.Html)
                        throw new InvalidDataException("The preview source differs from the HTML export snapshot.");
                }
                catch (Exception error) { failure = error; }
                finally { ((Button)window.CancelButton).PerformClick(); }
            }, PreviewSemanticHtml);
            if (failure != null) throw new InvalidDataException("The semantic HTML dialog failed.", failure);
            Console.WriteLine("Desktop semantic HTML preview passed rendered table, passive text and exact source checks.");
        }

        private async Task SmokeReadAloud(string path)
        {
            var originalTab = activeTab;
            await LoadDocument(path);
            await Navigate(1, zoom);
            Exception failure = null;
            bool spoke = false;
            using (var output = new MemoryStream())
            {
                await UseSmokeDialog("Read tagged text aloud", async window =>
                {
                    try
                    {
                        var dialog = (ReadAloudDialog)window;
                        await dialog.PreviewReady;
                        var controls = window.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls.Cast<Control>()).ToArray();
                        var scope = controls.OfType<ComboBox>().Single(control => control.AccessibleName == "Reading scope");
                        var voices = controls.OfType<ComboBox>().Single(control => control.AccessibleName == "Windows speech voice");
                        var play = controls.OfType<Button>().Single(button => button.Text == "&Play");
                        var pause = controls.OfType<Button>().Single(button => button.Text == "Pa&use");
                        var stop = controls.OfType<Button>().Single(button => button.Text == "&Stop");
                        var preview = window.Controls.OfType<TextBox>().Single();
                        var state = window.Controls.OfType<Label>().Single();
                        if (!scope.Focused || !preview.ReadOnly || !preview.Text.StartsWith("Left column line 1") ||
                            preview.Text.Contains("publication proof"))
                            throw new InvalidDataException("Read aloud did not open a focused, read-only preview of the current page.");
                        if (voices.Items.Count == 0)
                        {
                            if (play.Enabled || !state.Text.Contains("Windows") || output.Length != 0)
                                throw new InvalidDataException("Read aloud did not explain its missing Windows voice.");
                            return;
                        }
                        if (output.Length > 44 || !play.Enabled)
                            throw new InvalidDataException("Read aloud started before Play or did not offer an installed voice.");
                        play.PerformClick();
                        await AwaitSpeechControl(() => play.Enabled);
                        if (state.Text != "Playback finished." || output.Length <= 1000)
                            throw new InvalidDataException("The Windows voice did not finish the spoken page.");
                        spoke = true;

                        scope.SelectedIndex = 1;
                        await dialog.PreviewReady;
                        if (!preview.Text.Contains("The publication proof") || !preview.Text.Contains("Left column line 1"))
                            throw new InvalidDataException("Whole-document speech did not rebuild the preview.");
                        long beforeStop = output.Length;
                        play.PerformClick();
                        pause.PerformClick();
                        if (pause.Text != "&Resume" || state.Text != "Paused.")
                            throw new InvalidDataException("Pause did not pause the Windows voice.");
                        pause.PerformClick();
                        await AwaitSpeechControl(() => output.Length > beforeStop + 4096);
                        stop.PerformClick();
                        await AwaitSpeechControl(() => play.Enabled);
                        if (state.Text != "Playback stopped." || output.Length - beforeStop > 2 * 1024 * 1024)
                            throw new InvalidDataException("Stop did not cancel the remaining spoken text.");

                        play.PerformClick();
                        pause.PerformClick();
                        if (pause.Text != "&Resume") throw new InvalidDataException("Could not exercise Close while paused.");
                    }
                    catch (Exception error) { failure = error; }
                    finally { ((Button)window.CancelButton).PerformClick(); }
                }, () => ReadTaggedTextAloud(output));
                if (failure != null) throw new InvalidDataException("The read aloud dialog failed.", failure);
                if (spoke)
                {
                    var wave = output.ToArray();
                    if (wave.Length <= 1000 || Encoding.ASCII.GetString(wave, 0, 4) != "RIFF" ||
                        Encoding.ASCII.GetString(wave, 8, 4) != "WAVE") throw new InvalidDataException("Speech produced no WAVE audio.");
                    await Task.Delay(120);
                    if (output.ToArray().Length != wave.Length || document.Count != 0)
                        throw new InvalidDataException("Closing read aloud left playback active or changed the document.");
                }
            }
            await CloseTab();
            if (activeTab != originalTab) await ActivateTab(originalTab);
            Console.WriteLine(spoke ? "Desktop read aloud passed local audio, focus, scope, Play, Pause, Resume, Stop and Close."
                : "Desktop read aloud passed scoped text and the unavailable Windows voice state.");
        }

        private static async Task AwaitSpeechControl(Func<bool> completed)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (!completed() && elapsed.Elapsed < TimeSpan.FromSeconds(20)) await Task.Delay(40);
            if (!completed()) throw new TimeoutException("Windows speech did not complete within the smoke-test deadline.");
        }

        private async Task SmokeTaggedPageOrder(string path)
        {
            var originalTab = activeTab;
            await LoadDocument(path);
            bool moved = false, navigated = false;
            Exception failure = null;
            await UseSmokeDialog("Review tagged reading order", async window =>
            {
                try
                {
                    var dialog = (TaggedOrderDialog)window;
                    await dialog.PageReady;
                    var canvas = dialog.Controls.OfType<AutoTagPageCanvas>().Single();
                    var list = dialog.Controls.OfType<ListBox>().Single();
                    var items = list.Items.Cast<string>().ToList();
                    int from = items.FindIndex(item => item.Contains("Quarterly notes"));
                    int to = items.FindIndex(item => item.Contains("/Figure"));
                    if (from < 0 || to < 0 || !canvas.HasImage ||
                        canvas.RegionBounds(from).IsEmpty || canvas.RegionBounds(to).IsEmpty)
                        throw new InvalidDataException("The authored desktop overlay did not locate the heading and figure.");
                    SendReviewPointer(canvas, 0x0201, canvas.RegionBounds(from), true);
                    SendReviewPointer(canvas, 0x0202, canvas.RegionBounds(from), false);
                    bool selectedRegion = list.SelectedIndex == from;
                    SendReviewPointer(canvas, 0x0201, canvas.RegionBounds(from), true);
                    SendReviewPointer(canvas, 0x0200, canvas.RegionBounds(to), true);
                    SendReviewPointer(canvas, 0x0202, canvas.RegionBounds(to), false);
                    await dialog.EditReady;
                    moved = selectedRegion && document.Count == 1 &&
                        list.Items[list.Items.Count - 1].ToString().Contains("Quarterly notes");
                    var pageNumber = dialog.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls.OfType<NumericUpDown>()).Single();
                    pageNumber.Value = 2;
                    await dialog.PageReady;
                    navigated = canvas.HasImage && canvas.Page == 2 && list.Items.Cast<string>().Any(item => item.Contains("Right column line 1"));
                }
                catch (Exception error) { failure = error; }
                finally { ((Button)window.CancelButton).PerformClick(); }
            }, ReviewTaggedPages);
            if (failure != null) throw new InvalidDataException("The authored reading-order dialog failed.", failure);
            if (!moved || !navigated || document.Snapshot.Tags.Single().Children[0].Children.Last().Role != "H1")
                throw new InvalidDataException("The authored desktop draft lost its page or reordered tag.");
            await ChangeHistory(false);
            if (document.Snapshot.Tags.Single().Children[0].Children[0].Role != "H1")
                throw new InvalidDataException("Workbench Undo did not restore the rendered drag edit.");
            await Navigate(1, zoom);
            bool compared = false;
            int target = -1;
            await UseSmokeDialog("Compare reading orders · Page 2", dialog =>
            {
                var list = dialog.Controls.OfType<ListView>().Single();
                var sort = dialog.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<ComboBox>().Single();
                sort.SelectedIndex = 1;
                if (list.Items.Count == 8)
                {
                    var row = list.Items[1];
                    compared = row.SubItems[0].Text == "5" && row.SubItems[1].Text == "2" && row.SubItems[2].Text == "5" &&
                        row.SubItems[6].Text == "Right column line 1";
                    target = ((ReadingOrderRow)row.Tag).Tag.Number;
                    row.Selected = true;
                    ((Button)dialog.AcceptButton).PerformClick();
                }
                if (dialog.DialogResult != DialogResult.OK) ((Button)dialog.CancelButton).PerformClick();
            }, ComparePageReadingOrders);
            if (!compared || selected == null || selected.Number != target || selected.Page != 1 || document.Count != 0)
                throw new InvalidDataException("Reading-order comparison did not expose the independent ranks or navigate to the selected tag.");
            choosingTag = true;
            try { tree.SelectedNode = Nodes(tree.Nodes).First(node => ((TagSnapshot)node.Tag).Role == "H1"); }
            finally { choosingTag = false; }
            await UpdateSelection();
            await UseSmokeDialog("Change tag role", dialog =>
            {
                var picker = dialog.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<ComboBox>().Single();
                picker.SelectedItem = "P";
                ((Button)dialog.AcceptButton).PerformClick();
            }, EditTagRole);
            if (document.Count != 1 || selected == null || selected.Role != "P")
                throw new InvalidDataException("The role editor did not update the selected structure tag.");
            await ChangeHistory(false);
            if (document.Count != 0 || selected == null || selected.Role != "H1")
                throw new InvalidDataException("Undo did not restore the original role.");
            Console.WriteLine("Desktop tag role editing passed role selection and Undo.");
            await CloseTab();
            if (activeTab != originalTab) await ActivateTab(originalTab);
            Console.WriteLine("Desktop authored reading order passed rendered drag, page navigation, draft synchronization and Undo.");
            Console.WriteLine("Desktop reading-order comparison passed rank sorting and evidence navigation.");
        }

        private async Task SmokeFormReadingOrder()
        {
            Exception failure = null;
            await UseSmokeDialog("Review tagged reading order", async window =>
            {
                try
                {
                    var dialog = (TaggedOrderDialog)window;
                    await dialog.PageReady;
                    var canvas = dialog.Controls.OfType<AutoTagPageCanvas>().Single();
                    var list = dialog.Controls.OfType<ListBox>().Single();
                    var items = list.Items.Cast<string>().ToList();
                    var heading = canvas.RegionBounds(items.FindIndex(item => item.Contains("Panel heading")));
                    var introduction = canvas.RegionBounds(items.FindIndex(item => item.Contains("Page introduction")));
                    if (heading.IsEmpty || introduction.IsEmpty)
                        throw new InvalidDataException("The reading-order canvas did not locate both scopes.");
                    SendReviewPointer(canvas, 0x0201, heading, true);
                    SendReviewPointer(canvas, 0x0200, introduction, true);
                    SendReviewPointer(canvas, 0x0202, introduction, false);
                    await dialog.EditReady;
                    if (document.Count != 1 || !list.Items[0].ToString().Contains("Panel heading"))
                        throw new InvalidDataException("Dragging the Form heading before the page paragraph did not change the logical order.");
                    var pageNumber = dialog.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls.OfType<NumericUpDown>()).Single();
                    pageNumber.Value = 2;
                    await dialog.PageReady;
                    if (canvas.Page != 2 || canvas.RegionBounds(0).IsEmpty || !list.Items[0].ToString().Contains("Panel heading"))
                        throw new InvalidDataException("Page navigation did not load the second page's Form geometry.");
                }
                catch (Exception error) { failure = error; }
                finally { ((Button)window.CancelButton).PerformClick(); }
            }, ReviewTaggedPages);
            if (failure != null) throw new InvalidDataException("The authored Form reading-order dialog failed.", failure);
            await ChangeHistory(false);
            if (document.Count != 0) throw new InvalidDataException("Undo did not restore the original Form reading order.");
            Console.WriteLine("Desktop authored Form overlay passed cross-scope drag, page navigation, and Undo.");
        }

        private static void SendReviewPointer(AutoTagPageCanvas page, uint message, RectangleF target, bool pressed)
        {
            int x = (int)(target.Left + target.Width / 2), y = (int)(target.Top + target.Height / 2);
            SendMessage(page.Handle, message, new IntPtr(pressed ? 1 : 0), new IntPtr((y << 16) | x));
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr flags, IntPtr point);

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
