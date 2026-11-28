using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Promus
{
    // Device card on the left of the "Performance" page (like the left column in Task Manager): title + current value + sub line + mini sparkline. Click to select.
    internal class PerfTile : Control
    {
        public string Title = "";
        string main = "", sub = "", key = "";
        int level;
        double[] spark = new double[0];
        double sparkMax = 100;
        bool selected, hover;
        public event EventHandler Picked;

        public PerfTile(string title)
        {
            SetStyle(Ui.Paint2, true);
            Title = title; Cursor = Cursors.Hand;
        }

        public bool Selected { get { return selected; } set { if (selected == value) return; selected = value; Invalidate(); } }

        // NaN in spark means "no reading at that moment" (a gap); sparkMax <= 0 means the upper bound is taken from the data
        public void SetData(string mainText, string subText, double[] sp, double max, int lvl)
        {
            double last = sp != null && sp.Length > 0 ? sp[sp.Length - 1] : -1;
            string k = mainText + "|" + subText + "|" + lvl + "|" + (sp == null ? 0 : sp.Length) + "|" + Math.Round(last, 1) + "|" + Theme.Dark + "|" + Width + "x" + Height + "|" + selected;
            main = mainText ?? ""; sub = subText ?? ""; level = lvl; spark = sp ?? new double[0]; sparkMax = max;
            if (k != key) { key = k; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { if (Picked != null) Picked(this, EventArgs.Empty); base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Theme.Bg);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = Ui.Round(r, Ui.S(4)))
            {
                if (selected || hover) using (SolidBrush b = new SolidBrush(selected ? Theme.Hover : Theme.Track)) g.FillPath(b, p);
                using (Pen pen = new Pen(selected ? Theme.Main : Theme.Border)) g.DrawPath(pen, p);
            }
            if (selected) using (SolidBrush b = new SolidBrush(Theme.Main)) g.FillRectangle(b, 1, Ui.S(8), Ui.S(3), Height - Ui.S(16));
            // Title format is the same as for sections: "EN|text" (English in the signature italic, the rest in the normal font, so Chinese text doesn't fall back to a thin italic)
            string en = Title, cn = "";
            int bar = Title.IndexOf('|');
            if (bar >= 0) { en = Title.Substring(0, bar); cn = Title.Substring(bar + 1); }
            Size es = Ink.Measure(g, en, Theme.DisplaySm);
            TextRenderer.DrawText(g, en, Theme.DisplaySm, new Point(Ui.S(14), Ui.S(8)), Theme.Main, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            if (cn.Length > 0) TextRenderer.DrawText(g, cn, Theme.Small, new Point(Ui.S(14) + es.Width + Ui.S(8), Ui.S(9)), Theme.Dim, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            Ink.Text(g, main, Theme.Mid, Theme.Level(level), new RectangleF(Ui.S(12), Ui.S(24), Width - Ui.S(24), Ui.S(28)), StringAlignment.Near);
            Ink.Text(g, sub, Theme.Small, Theme.Dim, new RectangleF(Ui.S(14), Ui.S(54), Width - Ui.S(28), Ui.S(16)), StringAlignment.Near);
            Rectangle plot = new Rectangle(Ui.S(14), Ui.S(74), Width - Ui.S(28), Math.Max(Ui.S(10), Height - Ui.S(74) - Ui.S(10)));
            DrawSpark(g, plot);
        }

        void DrawSpark(Graphics g, Rectangle plot)
        {
            using (SolidBrush soft = new SolidBrush(Theme.A(60, Theme.Track))) g.FillRectangle(soft, plot);
            int n = spark.Length;
            if (n < 2) return;
            double max = sparkMax;
            if (max <= 0) { foreach (double v in spark) if (!double.IsNaN(v) && v > max) max = v; max = Math.Max(1, max * 1.15); }
            int take = Math.Min(n, 90);                       // last 90 points
            List<PointF> seg = new List<PointF>();
            GraphicsState st = g.Save(); g.SetClip(plot);
            for (int i = 0; i < take; i++)
            {
                double v = spark[n - take + i];
                if (double.IsNaN(v)) { Flush(g, seg, plot); seg = new List<PointF>(); continue; }
                float x = plot.Left + plot.Width * (take == 1 ? 1f : (float)i / (take - 1));
                float y = plot.Bottom - (float)(plot.Height * Math.Max(0, Math.Min(1, v / max)));
                seg.Add(new PointF(x, y));
            }
            Flush(g, seg, plot);
            g.Restore(st);
        }

        void Flush(Graphics g, List<PointF> seg, Rectangle plot)
        {
            if (seg.Count < 2) return;
            List<PointF> poly = new List<PointF>(seg);
            poly.Add(new PointF(seg[seg.Count - 1].X, plot.Bottom)); poly.Add(new PointF(seg[0].X, plot.Bottom));
            using (SolidBrush b = new SolidBrush(Theme.A(Theme.Dark ? 34 : 28, Theme.Main))) g.FillPolygon(b, poly.ToArray());
            using (Pen p = new Pen(Theme.Main, Math.Max(1f, 1.4f * Ui.Scale))) { p.LineJoin = LineJoin.Round; g.DrawLines(p, seg.ToArray()); }
        }
    }

    internal sealed class StatItem
    {
        public string Label, Value; public int Level;
        public StatItem(string label, string value, int level) { Label = label; Value = value; Level = level; }
    }

    // A row of "label + value" pairs (the block under the chart in Task Manager): wraps automatically by column count
    internal class StatStrip : Control
    {
        List<StatItem> items = new List<StatItem>();
        int cols = 6;
        string key = "";
        public int RowH { get { return Ui.S(46); } }

        public StatStrip() { SetStyle(Ui.Paint2, true); }

        public void SetItems(List<StatItem> l, int columns)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(columns).Append(Theme.Dark).Append(Width);
            foreach (StatItem it in l) sb.Append(it.Label).Append('=').Append(it.Value).Append(it.Level).Append(';');
            items = l; cols = Math.Max(1, columns);
            string k = sb.ToString();
            if (k != key) { key = k; Invalidate(); }
        }

        public int Rows(int n, int columns) { return (n + Math.Max(1, columns) - 1) / Math.Max(1, columns); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Theme.Bg);
            float cw = (float)Width / cols;
            for (int i = 0; i < items.Count; i++)
            {
                int c = i % cols, row = i / cols;
                float x = cw * c, y = row * RowH;
                Ink.Text(g, items[i].Label, Theme.Small, Theme.Dim, new RectangleF(x, y, cw - Ui.S(6), Ui.S(16)), StringAlignment.Near);
                Ink.Text(g, items[i].Value, Theme.Bold, Theme.Level(items[i].Level), new RectangleF(x, y + Ui.S(17), cw - Ui.S(6), Ui.S(22)), StringAlignment.Near);
            }
        }
    }

    // Per-core grid: one cell per physical core; fill level = utilization, text = core number / utilization / clock / power.
    // There is no "temperature" item: Windows does not provide per-core temperature readings.
    internal class CoreGrid : Control
    {
        internal sealed class Cell
        {
            public string Title = "", Freq = "", Power = ""; public double Util;
        }
        List<Cell> cells = new List<Cell>();
        int cols = 4;
        string key = "";
        public int Count { get { return cells.Count; } }
        public double UtilOf(int i) { return i >= 0 && i < cells.Count ? cells[i].Util : -1; }
        public string FreqOf(int i) { return i >= 0 && i < cells.Count ? cells[i].Freq : ""; }
        public string PowerOf(int i) { return i >= 0 && i < cells.Count ? cells[i].Power : ""; }

        public CoreGrid() { SetStyle(Ui.Paint2, true); }

        public void SetCells(List<Cell> l, int columns)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(columns).Append(Theme.Dark).Append(Width).Append('x').Append(Height);
            foreach (Cell c in l) sb.Append(c.Title).Append(Math.Round(c.Util)).Append(c.Freq).Append(c.Power).Append(';');
            cells = l; cols = Math.Max(1, columns);
            string k = sb.ToString();
            if (k != key) { key = k; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Theme.Bg);
            int n = cells.Count;
            if (n == 0) { Ink.Text(g, "No per-core data yet (wait a second or two, or turn on 'CPU temperature · usage · clock' in Settings)", Theme.Small, Theme.Dim, new RectangleF(0, 0, Width, Height), StringAlignment.Center); return; }
            int rows = (n + cols - 1) / cols;
            int gap = Ui.S(6);
            float cw = (Width - gap * (cols - 1)) / (float)cols, ch = (Height - gap * (rows - 1)) / (float)rows;
            for (int i = 0; i < n; i++)
            {
                int c = i % cols, r = i / cols;
                RectangleF rc = new RectangleF(c * (cw + gap), r * (ch + gap), cw, ch);
                Rectangle ri = Rectangle.Round(rc);
                using (GraphicsPath p = Ui.Round(new Rectangle(ri.X, ri.Y, ri.Width - 1, ri.Height - 1), Ui.S(3)))
                {
                    double u = Math.Max(0, Math.Min(100, cells[i].Util));
                    GraphicsState st = g.Save(); g.SetClip(p, CombineMode.Intersect);
                    float fh = (float)(ri.Height * u / 100.0);
                    if (fh > 0.5f)
                        using (SolidBrush b = new SolidBrush(Theme.A(u >= 90 ? 95 : 38, u >= 90 ? Theme.Warn : Theme.Main)))
                            g.FillRectangle(b, ri.X, ri.Bottom - fh, ri.Width, fh);
                    g.Restore(st);
                    using (Pen pen = new Pen(Theme.Border)) g.DrawPath(pen, p);
                }
                float pad = Ui.S(7);
                Ink.Text(g, cells[i].Title, Theme.Small, Theme.Dim, new RectangleF(ri.X + pad, ri.Y + Ui.S(3), ri.Width * 0.5f, Ui.S(15)), StringAlignment.Near);
                Ink.Text(g, Math.Round(Math.Max(0, Math.Min(100, cells[i].Util))).ToString("0") + "%", Theme.Bold, Theme.Main, new RectangleF(ri.X + ri.Width * 0.45f, ri.Y + Ui.S(3), ri.Width * 0.55f - pad, Ui.S(15)), StringAlignment.Far);
                Ink.Text(g, cells[i].Freq, Theme.Small, Theme.Main, new RectangleF(ri.X + pad, ri.Bottom - Ui.S(19), ri.Width * 0.55f, Ui.S(16)), StringAlignment.Near);
                Ink.Text(g, cells[i].Power, Theme.Small, Theme.Main, new RectangleF(ri.X + ri.Width * 0.45f, ri.Bottom - Ui.S(19), ri.Width * 0.55f - pad, Ui.S(16)), StringAlignment.Far);
            }
        }
    }

    internal sealed class TopItem
    {
        public string Name = "", Value = ""; public int Count; public double Frac;
    }

    // Top processes: the left side by memory, the right side by CPU, the top few of each (same-name processes merged, "chrome ×28"); the small cup before a name = share
    internal class TopProcPanel : Control
    {
        List<TopItem> mem = new List<TopItem>(), cpu = new List<TopItem>();
        string key = "";
        public int MemRows { get { return mem.Count; } }
        public int CpuRows { get { return cpu.Count; } }
        public int Capacity { get { return Math.Max(1, (Height - Ui.S(24)) / Ui.S(22)); } }

        public TopProcPanel() { SetStyle(Ui.Paint2, true); }

        public void SetData(List<TopItem> m, List<TopItem> c)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(Theme.Dark).Append(Width).Append('x').Append(Height);
            foreach (TopItem t in m) sb.Append(t.Name).Append(t.Count).Append(t.Value).Append(';');
            sb.Append('|');
            foreach (TopItem t in c) sb.Append(t.Name).Append(t.Count).Append(t.Value).Append(';');
            mem = m; cpu = c;
            string k = sb.ToString();
            if (k != key) { key = k; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g); g.Clear(Theme.Bg);
            float half = Width / 2f;
            Draw(g, mem, 0, half - Ui.S(10), "Memory (working set)");
            Draw(g, cpu, half + Ui.S(4), half - Ui.S(4), "CPU (% of total)");
        }

        void Draw(Graphics g, List<TopItem> l, float x, float w, string head)
        {
            Ink.Text(g, head, Theme.Small, Theme.Dim, new RectangleF(x, 0, w, Ui.S(18)), StringAlignment.Near);
            float y = Ui.S(22); int rh = Ui.S(22), d = Ui.S(11);
            if (l.Count == 0) { Ink.Text(g, "—", Theme.Base, Theme.Dim, new RectangleF(x, y, w, rh), StringAlignment.Near); return; }
            foreach (TopItem it in l)
            {
                if (y + rh > Height + 1) break;
                Ink.Cup(g, new RectangleF(x + 1f, y + (rh - d) / 2f, d, d), it.Frac, false, Ui.Scale, Theme.Dim, Theme.Bg, Theme.Main);
                string nm = it.Name + (it.Count > 1 ? " ×" + it.Count : "");
                Ink.Text(g, nm, Theme.Base, Theme.Main, new RectangleF(x + Ui.S(20), y, w * 0.6f - Ui.S(20), rh), StringAlignment.Near);
                Ink.Text(g, it.Value, Theme.Bold, Theme.Main, new RectangleF(x + w * 0.55f, y, w * 0.45f, rh), StringAlignment.Far);
                y += rh;
            }
        }
    }

    // "More info" in the mini window's Panel (shown only when the window is big enough): assembled by the main window on every tick; the card only draws it
    internal sealed class CardExtra
    {
        public string CpuMain = "", TopMain = "", TopSub = "", IoMain = "", IoSub = "", SysMain = "", SysSub = "";
        public double[] SparkA, SparkB;                 // trend sparkline: memory usage % / CPU usage % (last ~60 points)
        public string Signature()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(CpuMain).Append('|').Append(TopMain).Append('|').Append(TopSub).Append('|').Append(IoMain).Append('|').Append(IoSub).Append('|').Append(SysMain).Append('|').Append(SysSub).Append('|');
            if (SparkA != null && SparkA.Length > 0) sb.Append(SparkA.Length).Append(':').Append(Math.Round(SparkA[SparkA.Length - 1]));
            if (SparkB != null && SparkB.Length > 0) sb.Append(':').Append(Math.Round(SparkB[SparkB.Length - 1]));
            return sb.ToString();
        }
    }}
