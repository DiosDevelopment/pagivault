using System;
using System.Drawing;
using System.Windows.Forms;

namespace Pagivault.Windows
{
    internal sealed class AutoTagPageCanvas : Control
    {
        private Bitmap image;
        private AutoTagBounds[] regions = new AutoTagBounds[0];
        private int selected = -1, origin = -1, target = -1;
        private Point start;
        private bool canMove, dragged;

        internal event Action<int> RegionSelected;
        internal event Action<int, int> RegionMoved;
        internal int Page { get; private set; }
        internal bool HasImage { get { return image != null; } }
        internal string Status { get; private set; }

        internal AutoTagPageCanvas()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            AccessibleName = "Rendered page and proposed reading order";
            TabStop = false;
        }

        internal void SetPage(int page, Bitmap bitmap, string status)
        {
            if (image != null) image.Dispose();
            image = bitmap;
            Page = page;
            Status = status;
            AccessibleDescription = status ?? "Numbered regions on page " + page;
            CancelPointer();
            Invalidate();
        }

        internal void SetRegions(AutoTagBounds[] bounds, int selection, bool allowMoves)
        {
            regions = bounds;
            selected = selection;
            canMove = allowMoves;
            CancelPointer();
            Invalidate();
        }

        private RectangleF ImageBounds()
        {
            if (image == null || Width < 20 || Height < 20) return RectangleF.Empty;
            float scale = Math.Min((Width - 16f) / image.Width, (Height - 16f) / image.Height);
            float w = image.Width * scale, h = image.Height * scale;
            return new RectangleF((Width - w) / 2, (Height - h) / 2, w, h);
        }

        internal RectangleF RegionBounds(int index)
        {
            if (index < 0 || index >= regions.Length || regions[index] == null) return RectangleF.Empty;
            var frame = ImageBounds();
            var item = regions[index];
            if (frame.IsEmpty || !(item.X >= 0 && item.Y >= 0 && item.Width > 0 && item.Height > 0 &&
                item.X + item.Width <= 1.001f && item.Y + item.Height <= 1.001f)) return RectangleF.Empty;
            return new RectangleF(frame.Left + item.X * frame.Width, frame.Top + item.Y * frame.Height,
                item.Width * frame.Width, item.Height * frame.Height);
        }

        private int Hit(Point point)
        {
            float bestArea = float.MaxValue;
            int best = -1;
            for (int i = 0; i < regions.Length; i++)
            {
                var box = RegionBounds(i);
                var area = box.Width * box.Height;
                if (!box.Contains(point) || area >= bestArea) continue;
                bestArea = area;
                best = i;
            }
            if (best >= 0) return best;
            var frame = ImageBounds();
            for (int i = 0; i < regions.Length; i++)
            {
                var box = RegionBounds(i);
                if (!box.IsEmpty && BadgeBounds(frame, box, (i + 1).ToString()).Contains(point)) return i;
            }
            return best;
        }

        private Rectangle BadgeBounds(RectangleF frame, RectangleF box, string number)
        {
            int width = 7 + number.Length * Math.Max(6, (int)(Font.Height * .6));
            int height = Font.Height + 3;
            int x = (int)(box.Left - width - 2), y = (int)box.Top;
            if (x < frame.Left)
            {
                x = (int)box.Left;
                y = Math.Max((int)frame.Top, (int)box.Top - height);
            }
            return new Rectangle(x, y, width, height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var frame = ImageBounds();
            if (frame.IsEmpty)
            {
                if (!string.IsNullOrEmpty(Status))
                    TextRenderer.DrawText(e.Graphics, Status, Font, ClientRectangle, ForeColor,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            e.Graphics.DrawImage(image, frame);
            bool highContrast = SystemInformation.HighContrast;
            using (var outline = new Pen(highContrast ? SystemColors.WindowText : Color.FromArgb(18, 83, 160)))
            using (var emphasis = new Pen(highContrast ? SystemColors.Highlight : Color.FromArgb(0, 112, 83), 2))
            using (var badge = new SolidBrush(highContrast ? SystemColors.WindowText : Color.FromArgb(18, 83, 160)))
            using (var activeBadge = new SolidBrush(highContrast ? SystemColors.Highlight : Color.FromArgb(0, 112, 83)))
            {
                var state = e.Graphics.Save();
                e.Graphics.SetClip(frame, System.Drawing.Drawing2D.CombineMode.Intersect);
                for (int i = 0; i < regions.Length; i++)
                {
                    var box = RegionBounds(i);
                    if (box.IsEmpty) continue;
                    bool active = i == selected || (dragged && i == target);
                    e.Graphics.DrawRectangle(active ? emphasis : outline, box.Left, box.Top, box.Width, box.Height);
                    string number = (i + 1).ToString();
                    var label = BadgeBounds(frame, box, number);
                    e.Graphics.FillRectangle(active ? activeBadge : badge, label);
                    TextRenderer.DrawText(e.Graphics, number, Font, label,
                        highContrast ? (active ? SystemColors.HighlightText : SystemColors.Window) : Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                e.Graphics.Restore(state);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            origin = Hit(e.Location);
            if (origin < 0) return;
            start = e.Location;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hit = Hit(e.Location);
            Cursor = hit < 0 ? Cursors.Default : Cursors.Hand;
            if (origin < 0 || !Capture || !canMove) return;
            var drag = SystemInformation.DragSize;
            dragged |= Math.Abs(e.X - start.X) >= drag.Width / 2 || Math.Abs(e.Y - start.Y) >= drag.Height / 2;
            if (!dragged) return;
            target = hit;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || origin < 0) return;
            int from = origin, to = Hit(e.Location);
            bool move = dragged && canMove && to >= 0 && from != to;
            bool click = !dragged && from == to;
            CancelPointer();
            if (move && RegionMoved != null) RegionMoved(from, to);
            if (click && RegionSelected != null) RegionSelected(from);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) CancelPointer();
        }

        private void CancelPointer()
        {
            origin = target = -1;
            dragged = false;
            if (Capture) Capture = false;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && image != null) image.Dispose();
            base.Dispose(disposing);
        }
    }
}
