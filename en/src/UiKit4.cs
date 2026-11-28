using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Promus
{
    // Checklist that can be reordered by dragging: each row = drag handle ≡ + checkbox + name. Hold a row and drag it up or down to reorder (another row moves aside once you pass its midline),
    // a click without dragging toggles the check. Used on the Settings page for "what the mini window's Panel shows, and in which order".
    internal sealed class ReorderList : Control
    {
        public sealed class Item
        {
            public string Id, Text; public bool Checked;
            public Item(string id, string text, bool chk) { Id = id; Text = text; Checked = chk; }
        }

        readonly List<Item> items = new List<Item>();
        int hov = -1, press = -1, dragIdx = -1;
        Point pressPt; int dragY, grabDy;
        public event Action OrderChanged;
        public event Action<string, bool> CheckChanged;

        public ReorderList() { SetStyle(Ui.Paint2, true); BackColor = Theme.Bg; }

        public int RowH { get { return Ui.S(24); } }
        public int FullHeight { get { return items.Count * RowH + Ui.S(2); } }
        public int Count { get { return items.Count; } }
        public bool Dragging { get { return dragIdx >= 0; } }

        public void SetItems(List<Item> l)
        {
            if (dragIdx >= 0) return;                // while dragging, don't let refreshes from outside interrupt
            items.Clear(); items.AddRange(l); Invalidate();
        }

        public List<string> Order() { List<string> r = new List<string>(); foreach (Item it in items) r.Add(it.Id); return r; }
        public bool IsChecked(string id) { foreach (Item it in items) if (it.Id == id) return it.Checked; return false; }

        // move / check from code (for the self-test; goes through the same events as the mouse)
        public void MoveItem(string id, int to)
        {
            int from = items.FindIndex(delegate(Item x) { return x.Id == id; });
            if (from < 0) return;
            to = Math.Max(0, Math.Min(items.Count - 1, to));
            if (from == to) return;
            Item it = items[from]; items.RemoveAt(from); items.Insert(to, it);
            Invalidate();
            if (OrderChanged != null) OrderChanged();
        }

        public void Toggle(string id)
        {
            foreach (Item it in items) if (it.Id == id) { it.Checked = !it.Checked; Invalidate(); if (CheckChanged != null) CheckChanged(it.Id, it.Checked); return; }
        }

        int RowAt(int y) { int i = y / RowH; return i >= 0 && i < items.Count ? i : -1; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            press = RowAt(e.Y); pressPt = e.Location;
            if (press >= 0) { grabDy = e.Y - press * RowH; Capture = true; }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (press >= 0 && dragIdx < 0 && Math.Abs(e.Y - pressPt.Y) > Ui.S(4)) { dragIdx = press; Cursor = Cursors.SizeNS; }
            if (dragIdx >= 0)
            {
                dragY = Math.Max(-RowH / 2, Math.Min(Height - RowH / 2, e.Y - grabDy));
                int target = Math.Max(0, Math.Min(items.Count - 1, (dragY + RowH / 2) / RowH));
                if (target != dragIdx) { Item it = items[dragIdx]; items.RemoveAt(dragIdx); items.Insert(target, it); dragIdx = target; }
                Invalidate();
                return;
            }
            int h = RowAt(e.Y);
            if (h != hov) { hov = h; Invalidate(); }
            Cursor = h >= 0 && e.X < Ui.S(26) ? Cursors.SizeNS : (h >= 0 ? Cursors.Hand : Cursors.Default);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragIdx >= 0)
            {
                dragIdx = -1; press = -1; Capture = false; Cursor = Cursors.Default; Invalidate();
                if (OrderChanged != null) OrderChanged();
                return;
            }
            if (press >= 0 && press == RowAt(e.Y)) { Item it = items[press]; it.Checked = !it.Checked; Invalidate(); if (CheckChanged != null) CheckChanged(it.Id, it.Checked); }
            press = -1; Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && dragIdx >= 0) { dragIdx = -1; press = -1; Invalidate(); if (OrderChanged != null) OrderChanged(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hov >= 0) { hov = -1; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            for (int i = 0; i < items.Count; i++)
            {
                if (i == dragIdx) continue;
                DrawRow(g, items[i], new Rectangle(0, i * RowH, Width, RowH), i == hov && dragIdx < 0, false);
            }
            if (dragIdx >= 0)
            {
                Rectangle slot = new Rectangle(0, dragIdx * RowH, Width - 1, RowH - 1);
                using (Pen p = new Pen(Theme.Dim)) { p.DashStyle = DashStyle.Dash; g.DrawRectangle(p, slot); }
                Rectangle r = new Rectangle(0, dragY, Width, RowH);
                using (SolidBrush sh = new SolidBrush(Color.FromArgb(Theme.Dark ? 60 : 30, 0, 0, 0))) g.FillRectangle(sh, r.X + Ui.S(3), r.Y + Ui.S(3), r.Width - Ui.S(3), r.Height);
                DrawRow(g, items[dragIdx], r, true, true);
            }
        }

        void DrawRow(Graphics g, Item it, Rectangle r, bool hover, bool lifted)
        {
            if (hover || lifted)
                using (GraphicsPath p = Ui.Round(new Rectangle(r.X, r.Y + 1, r.Width - 1, r.Height - 2), Ui.S(3)))
                using (SolidBrush b = new SolidBrush(lifted ? Theme.Track : Theme.A(120, Theme.Track))) g.FillPath(b, p);
            if (lifted) using (GraphicsPath p = Ui.Round(new Rectangle(r.X, r.Y + 1, r.Width - 1, r.Height - 2), Ui.S(3))) using (Pen pen = new Pen(Theme.Main)) g.DrawPath(pen, p);
            // ≡ handle
            using (Pen p = new Pen(hover || lifted ? Theme.Main : Theme.Dim, Math.Max(1f, 1.2f * Ui.Scale)))
                for (int k = -1; k <= 1; k++) { float y = r.Y + r.Height / 2f + k * Ui.S(4); g.DrawLine(p, r.X + Ui.S(7), y, r.X + Ui.S(19), y); }
            // checkbox
            int bs = Ui.S(14); Rectangle box = new Rectangle(r.X + Ui.S(28), r.Y + (r.Height - bs) / 2, bs, bs);
            using (GraphicsPath p = Ui.Round(box, Ui.S(2)))
            {
                using (SolidBrush b = new SolidBrush(it.Checked ? Theme.Main : Theme.Bg)) g.FillPath(b, p);
                using (Pen pen = new Pen(it.Checked || hover ? Theme.Main : Theme.Dim)) g.DrawPath(pen, p);
            }
            if (it.Checked)
                using (Pen tick = new Pen(Theme.Bg, Math.Max(1.6f, 1.8f * Ui.Scale)))
                    g.DrawLines(tick, new PointF[] { new PointF(box.X + bs * 0.24f, box.Y + bs * 0.52f), new PointF(box.X + bs * 0.43f, box.Y + bs * 0.72f), new PointF(box.X + bs * 0.78f, box.Y + bs * 0.28f) });
            Ink.Text(g, it.Text, Theme.Base, it.Checked ? Theme.Main : Theme.Dim, new RectangleF(box.Right + Ui.S(8), r.Y, r.Width - box.Right - Ui.S(10), r.Height), StringAlignment.Near);
        }
    }
}
