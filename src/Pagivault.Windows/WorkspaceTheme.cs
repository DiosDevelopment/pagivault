using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Pagivault.Windows
{
    internal sealed class WorkspaceTheme
    {
        internal readonly bool HighContrast;
        internal readonly Color Chrome, Pane, Raised, Canvas, Line, Text, Muted, Accent, Selection, OnAccent;

        internal WorkspaceTheme(bool dark)
        {
            HighContrast = SystemInformation.HighContrast;
            Chrome = Pick(dark, 0x101620, 0xf8fafc, SystemColors.Control);
            Pane = Pick(dark, 0x161e2a, 0xffffff, SystemColors.Window);
            Raised = Pick(dark, 0x202c3c, 0xf0f4f8, SystemColors.Control);
            Canvas = Pick(dark, 0x101722, 0xe7edf4, SystemColors.AppWorkspace);
            Line = Pick(dark, 0x2b394b, 0xd6dfea, SystemColors.ControlDark);
            Text = Pick(dark, 0xe9eff8, 0x182436, SystemColors.WindowText);
            Muted = Pick(dark, 0xabb9cb, 0x4e6077, SystemColors.WindowText);
            Accent = Pick(dark, 0x72dbcc, 0x12635b, SystemColors.Highlight);
            Selection = Pick(dark, 0x203a42, 0xd9f0ea, SystemColors.Highlight);
            OnAccent = Pick(dark, 0x072923, 0xffffff, SystemColors.HighlightText);
        }

        private Color Pick(bool dark, int night, int day, Color system)
        {
            return HighContrast ? system : Color.FromArgb(unchecked((int)0xff000000) | (dark ? night : day));
        }

        internal Color SelectedText { get { return HighContrast ? SystemColors.HighlightText : Text; } }

        internal static bool MotionAllowed
        {
            get
            {
                bool enabled;
                return !SystemInformation.HighContrast && SystemParametersInfo(0x1042, 0, out enabled, 0) && enabled;
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfo(uint action, uint parameter,
            [MarshalAs(UnmanagedType.Bool)] out bool enabled, uint flags);

        internal void ColorTitleBar(Form window, bool dark)
        {
            if (!window.IsHandleCreated) return;
            SetFrameAttribute(window.Handle, FrameAttribute.ImmersiveDarkMode, dark && !HighContrast ? 1 : 0);
            SetFrameAttribute(window.Handle, FrameAttribute.CornerPreference, HighContrast ? 0 : 2);
            SetFrameAttribute(window.Handle, FrameAttribute.BorderColor, HighContrast ? -1 : ColorTranslator.ToWin32(Line));
            SetFrameAttribute(window.Handle, FrameAttribute.CaptionColor, HighContrast ? -1 : ColorTranslator.ToWin32(Chrome));
            SetFrameAttribute(window.Handle, FrameAttribute.TextColor, HighContrast ? -1 : ColorTranslator.ToWin32(Text));
        }

        private enum FrameAttribute : uint
        {
            ImmersiveDarkMode = 20,
            CornerPreference = 33,
            BorderColor = 34,
            CaptionColor = 35,
            TextColor = 36
        }

        private static void SetFrameAttribute(IntPtr handle, FrameAttribute attribute, int value)
        {
            DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, FrameAttribute attribute, ref int value, uint size);
    }

    internal sealed class WorkspaceStripRenderer : ToolStripSystemRenderer
    {
        private readonly WorkspaceTheme theme;

        internal WorkspaceStripRenderer(WorkspaceTheme theme) { this.theme = theme; }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (var brush = new SolidBrush(e.ToolStrip is ToolStripDropDown ? theme.Pane : theme.Chrome))
                e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            var bounds = e.ToolStrip.ClientRectangle;
            using (var pen = new Pen(theme.Line))
            {
                if (e.ToolStrip is ToolStripDropDown)
                    e.Graphics.DrawRectangle(pen, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
                else
                    e.Graphics.DrawLine(pen, bounds.Left, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);
            }
        }

        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
        {
            var item = e.Item;
            var bounds = Rectangle.Inflate(new Rectangle(Point.Empty, item.Size), -1, -1);
            bool primary = Equals(item.Tag, "primary") && item.Enabled;
            if (!primary && !item.Selected && !item.Pressed) return;
            using (var shape = Rounded(bounds, 5))
            using (var brush = new SolidBrush(primary ? theme.Accent : item.Pressed ? theme.Selection : theme.Raised))
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.FillPath(brush, shape);
                if (item.Selected && item.Enabled)
                    using (var focus = new Pen(primary ? theme.OnAccent : theme.Accent))
                        e.Graphics.DrawPath(focus, shape);
                e.Graphics.SmoothingMode = SmoothingMode.None;
            }
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected && !e.Item.Pressed) return;
            using (var brush = new SolidBrush(theme.Raised))
                e.Graphics.FillRectangle(brush, Rectangle.Inflate(new Rectangle(Point.Empty, e.Item.Size), -1, -1));
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            using (var brush = new SolidBrush(theme.Pane))
                e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = theme.Muted;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? theme.Muted : Equals(e.Item.Tag, "primary") ? theme.OnAccent : e.Item.ForeColor;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using (var pen = new Pen(theme.Line))
            {
                if (e.Vertical) e.Graphics.DrawLine(pen, e.Item.Width / 2, 6, e.Item.Width / 2, e.Item.Height - 6);
                else e.Graphics.DrawLine(pen, 8, e.Item.Height / 2, e.Item.Width - 8, e.Item.Height / 2);
            }
        }

        internal static GraphicsPath Rounded(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
            if (d < 2) { path.AddRectangle(rect); return path; }
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class WorkspaceCanvas : Panel
    {
        internal WorkspaceTheme Theme;
        internal Control Page;
        internal WorkspaceCanvas() { DoubleBuffered = true; }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            if (Theme == null || Theme.HighContrast) return;
            var clip = e.ClipRectangle;
            using (var dots = new SolidBrush(Theme.Line))
                for (int y = clip.Top / 20 * 20 + 10; y < clip.Bottom; y += 20)
                    for (int x = clip.Left / 20 * 20 + 10; x < clip.Right; x += 20)
                        e.Graphics.FillRectangle(dots, x, y, 1, 1);
            if (Page == null || Page.Width == 0) return;
            for (int gap = 8; gap > 0; gap -= 2)
                using (var shadow = new SolidBrush(Color.FromArgb(12, Color.Black)))
                    e.Graphics.FillRectangle(shadow, Rectangle.Inflate(Page.Bounds, gap, gap));
            using (var edge = new Pen(Theme.Line))
                e.Graphics.DrawRectangle(edge, Rectangle.Inflate(Page.Bounds, 1, 1));
        }

        protected override void OnScroll(ScrollEventArgs se)
        {
            base.OnScroll(se);
            Invalidate();
        }
    }

    internal sealed class DocumentMark : Control
    {
        internal WorkspaceTheme Theme;
        internal DocumentMark() { DoubleBuffered = true; TabStop = false; }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Theme == null) return;
            DrawMark(e.Graphics, ClientSize, Theme.Selection, Theme.HighContrast ? Theme.SelectedText : Theme.Accent);
        }

        internal static Icon CreateWindowIcon()
        {
            using (var image = new Bitmap(32, 32))
            {
                using (var graphics = Graphics.FromImage(image))
                    DrawMark(graphics, image.Size, Color.FromArgb(32, 58, 66), Color.FromArgb(114, 219, 204));
                var handle = image.GetHicon();
                try
                {
                    using (var icon = Icon.FromHandle(handle)) return (Icon)icon.Clone();
                }
                finally { DestroyIcon(handle); }
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr icon);

        private static void DrawMark(Graphics graphics, Size size, Color background, Color foreground)
        {
            float side = Math.Min(size.Width, size.Height);
            if (side == 0) return;
            var state = graphics.Save();
            graphics.TranslateTransform((size.Width - side) / 2, (size.Height - side) / 2);
            graphics.ScaleTransform(side / 32, side / 32);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = WorkspaceStripRenderer.Rounded(new Rectangle(1, 1, 30, 30), 7))
            using (var fill = new SolidBrush(background))
            using (var ink = new Pen(foreground, 1.7f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                graphics.FillPath(fill, path);
                graphics.DrawLines(ink, new[] { new Point(10, 9), new Point(18, 9), new Point(22, 13),
                    new Point(22, 23), new Point(10, 23), new Point(10, 9) });
                graphics.DrawLines(ink, new[] { new Point(18, 9), new Point(18, 13), new Point(22, 13) });
                graphics.DrawLine(ink, 13, 17, 19, 17);
                graphics.DrawLine(ink, 13, 20, 17, 20);
            }
            graphics.Restore(state);
        }
    }

    internal sealed class DocumentTabs : Panel
    {
        private readonly FlowLayoutPanel list = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        private readonly ToolTip tips = new ToolTip();
        private DocumentTab selected;
        private WorkspaceTheme theme;

        internal DocumentTabs()
        {
            AccessibleRole = AccessibleRole.PageTabList;
            Padding = new Padding(10, 3, 10, 2);
            Controls.Add(list);
            Resize += delegate { SizeTabs(); };
        }

        internal System.Collections.Generic.IEnumerable<DocumentTab> TabPages
        {
            get { return System.Linq.Enumerable.Cast<DocumentTab>(list.Controls); }
        }

        internal int TabCount { get { return list.Controls.Count; } }
        internal event EventHandler SelectedTabChanged;

        internal DocumentTab SelectedTab
        {
            get { return selected; }
            set
            {
                if (selected == value) return;
                if (selected != null) selected.Activate(false, theme);
                selected = value;
                if (selected != null) selected.Activate(true, theme);
                if (SelectedTabChanged != null) SelectedTabChanged(this, EventArgs.Empty);
            }
        }

        internal void Add(DocumentTab tab, string path)
        {
            tab.Height = Math.Max(23, ClientSize.Height - Padding.Vertical);
            tab.Click += delegate { SelectedTab = tab; };
            tips.SetToolTip(tab, path);
            tab.Activate(false, theme);
            list.Controls.Add(tab);
            SizeTabs();
        }

        internal void Remove(DocumentTab tab)
        {
            if (selected == tab) SelectedTab = null;
            list.Controls.Remove(tab);
            tab.Dispose();
            SizeTabs();
        }

        internal void ApplyTheme(WorkspaceTheme palette)
        {
            theme = palette;
            BackColor = list.BackColor = theme.Chrome;
            foreach (var tab in TabPages) tab.Activate(tab == selected, theme);
        }

        private void SizeTabs()
        {
            int width = Math.Max(50, Math.Min(174, (list.ClientSize.Width / Math.Max(1, TabCount)) - 4));
            list.SuspendLayout();
            foreach (var tab in TabPages)
                tab.Size = new Size(width, Math.Max(23, ClientSize.Height - Padding.Vertical));
            list.ResumeLayout();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class DocumentTab : Button
    {
        private WorkspaceTheme theme;
        private bool active;

        internal DocumentTab(string name)
        {
            Text = AccessibleName = name;
            AccessibleRole = AccessibleRole.PageTab;
            AutoEllipsis = true;
            TextAlign = ContentAlignment.MiddleLeft;
            Margin = new Padding(0, 0, 4, 0);
            Padding = new Padding(7, 0, 5, 0);
        }

        internal void Activate(bool chosen, WorkspaceTheme palette)
        {
            active = chosen;
            theme = palette;
            if (theme == null) return;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            FlatAppearance.MouseOverBackColor = active ? theme.Selection : theme.Raised;
            FlatAppearance.MouseDownBackColor = theme.Selection;
            BackColor = active ? theme.Selection : theme.Chrome;
            ForeColor = active ? theme.SelectedText : theme.Muted;
            AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!active || theme == null) return;
            using (var accent = new SolidBrush(theme.HighContrast ? theme.SelectedText : theme.Accent))
                e.Graphics.FillRectangle(accent, 0, Height - 2, Width, 2);
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new TabAccessibleObject(this); }

        private sealed class TabAccessibleObject : ControlAccessibleObject
        {
            private readonly DocumentTab tab;
            internal TabAccessibleObject(DocumentTab owner) : base(owner) { tab = owner; }
            public override AccessibleRole Role { get { return AccessibleRole.PageTab; } }
            public override string DefaultAction { get { return "Switch to document"; } }
            public override void DoDefaultAction() { tab.PerformClick(); }
            public override AccessibleStates State
            {
                get { return base.State | AccessibleStates.Selectable | (tab.active ? AccessibleStates.Selected : 0); }
            }
        }
    }
}
