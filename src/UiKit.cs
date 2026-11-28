using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace Promus
{
    internal static class Ui
    {
        public static float Scale = 1f;
        public static int S(int v) { return (int)Math.Round(v * Scale); }

        public static void Init()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f;
            Theme.InitFonts();
            Theme.Apply(Config.Cur.Dark);
        }

        public static GraphicsPath Round(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(1, rad * 2);
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Label L(string text, Font f, Color fore, Color back)
        {
            Label l = new Label();
            l.Text = text; l.Font = f; l.ForeColor = fore; l.BackColor = back; l.AutoSize = true;
            return l;
        }

        public static InkButton Btn(string text, bool primary, int w, int h) { return new InkButton(text, primary, w, h); }
        public static InkCheck Chk(string text, Color back) { return new InkCheck(text); }

        public static NumericUpDown Num(int min, int max, int val, int w)
        {
            NumericUpDown n = new NumericUpDown();
            n.Minimum = min; n.Maximum = max; n.Value = Math.Max(min, Math.Min(max, val));
            n.Font = Theme.Base; n.BackColor = Theme.Track; n.ForeColor = Theme.Main; n.BorderStyle = BorderStyle.FixedSingle;
            n.Width = S(w); n.TextAlign = HorizontalAlignment.Right;
            return n;
        }

        public static DarkCombo Combo(string[] items, int w) { return new DarkCombo(items, S(w)); }

        public static TextBox Txt(int w)
        {
            TextBox t = new TextBox();
            t.Font = Theme.Base; t.BackColor = Theme.Track; t.ForeColor = Theme.Main; t.BorderStyle = BorderStyle.FixedSingle; t.Width = S(w);
            return t;
        }

        // 滚动条/下拉等系统部件跟着纸色/墨底换(浅色用 Explorer,深色用 DarkMode_Explorer)
        public static void ScrollTheme(Control c)
        {
            if (c.IsHandleCreated) ReapplyScrollTheme(c);
            else c.HandleCreated += delegate { ReapplyScrollTheme(c); };
        }

        public static void ReapplyScrollTheme(Control c)
        {
            if (c.IsHandleCreated) Native.SetWindowTheme(c.Handle, Theme.Dark ? "DarkMode_Explorer" : "Explorer", null);
        }

        public static void DarkTitle(Form f)
        {
            int dk = Theme.Dark ? 1 : 0; Native.DwmSetWindowAttribute(f.Handle, 20, ref dk, 4);
            int cap = Theme.Bg.R | (Theme.Bg.G << 8) | (Theme.Bg.B << 16);
            Native.DwmSetWindowAttribute(f.Handle, 35, ref cap, 4);
            int txt = Theme.Main.R | (Theme.Main.G << 8) | (Theme.Main.B << 16);
            Native.DwmSetWindowAttribute(f.Handle, 36, ref txt, 4);
        }

        public static void Quality(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        }

        public const ControlStyles Paint2 = ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw;
    }

    // 区块:只有 1px 细线框,没有填充。标题格式 "ENGLISH|中文说明":英文用 Segoe UI Black 斜体,说明用淡色小字
    internal class Section : Panel
    {
        string title = "", link = "";
        Rectangle rcLink; bool linkHover;
        public string Title { get { return title; } set { title = value ?? ""; Invalidate(); } }
        // 标题栏右边的文字按钮(例如「详情 ›」),点了触发 LinkClicked;空 = 不显示
        public string Link { get { return link; } set { link = value ?? ""; Invalidate(); } }
        public event Action LinkClicked;
        public Rectangle LinkRect { get { return rcLink; } }
        public Section() { SetStyle(Ui.Paint2, true); BackColor = Theme.Bg; }
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = link.Length > 0 && rcLink.Contains(e.Location);
            if (h != linkHover) { linkHover = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(rcLink); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { if (linkHover) { linkHover = false; Cursor = Cursors.Default; Invalidate(rcLink); } base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && link.Length > 0 && rcLink.Contains(e.Location) && LinkClicked != null) LinkClicked();
            base.OnMouseClick(e);
        }
        public void ClickLink() { if (LinkClicked != null) LinkClicked(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Theme.Bg);
            using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width - 1, Height - 1), Ui.S(4)))
            using (Pen pen = new Pen(Theme.Border)) g.DrawPath(pen, p);
            if (link.Length > 0)
            {
                Size ls = Ink.Measure(g, link, Theme.Small);
                rcLink = new Rectangle(Width - Ui.S(12) - ls.Width - Ui.S(12), Ui.S(5), ls.Width + Ui.S(12), Ui.S(22));
                if (linkHover) using (GraphicsPath lp = Ui.Round(rcLink, Ui.S(3))) using (SolidBrush lb = new SolidBrush(Theme.Track)) g.FillPath(lb, lp);
                Ink.Text(g, link, Theme.Small, linkHover ? Theme.Main : Theme.Dim, rcLink, StringAlignment.Center);
            }
            else rcLink = Rectangle.Empty;
            if (title.Length == 0) return;
            string en = title, cn = "";
            int bar = title.IndexOf('|');
            if (bar >= 0) { en = title.Substring(0, bar); cn = title.Substring(bar + 1); }
            Size es = Ink.Measure(g, en, Theme.DisplaySm);
            TextRenderer.DrawText(g, en, Theme.DisplaySm, new Point(Ui.S(14), Ui.S(9)), Theme.Main, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            if (cn.Length > 0)
                TextRenderer.DrawText(g, cn, Theme.Small, new Point(Ui.S(14) + es.Width + Ui.S(10), Ui.S(10)), Theme.Dim, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
    }

    // 顶栏(墨滴图标 + PROMUS + 底部细线)。Dot = 有新版本:名字右边画一个小红点,点它触发 DotClicked
    internal class TopBar : Panel
    {
        bool dot;
        Rectangle rcDot;
        public event Action DotClicked;
        public bool Dot { get { return dot; } set { if (dot == value) return; dot = value; Invalidate(); } }
        public TopBar() { SetStyle(Ui.Paint2, true); BackColor = Theme.Bg; }
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor c = dot && rcDot.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
            if (Cursor != c) Cursor = c;
            base.OnMouseMove(e);
        }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && dot && rcDot.Contains(e.Location) && DotClicked != null) DotClicked();
            base.OnMouseClick(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Theme.Bg);
            Ink.Logo(g, Ui.S(18), Ui.S(20), Ui.Scale, Theme.Main);
            Ink.Text(g, "PROMUS", Theme.Display, Theme.Main, new RectangleF(Ui.S(46), Ui.S(14), Ui.S(110), Ui.S(26)), StringAlignment.Near);
            if (dot)
            {
                Size ts = Ink.Measure(g, "PROMUS", Theme.Display);
                int d = Ui.S(8), x = Ui.S(46) + ts.Width + Ui.S(4), y = Ui.S(15);
                rcDot = new Rectangle(Ui.S(40), Ui.S(8), x + d + Ui.S(6) - Ui.S(40), Ui.S(40));      // 名字 + 红点一起都能点
                using (SolidBrush b = new SolidBrush(Theme.Bad)) g.FillEllipse(b, x, y, d, d);
            }
            else rcDot = Rectangle.Empty;
            using (Pen p = new Pen(Theme.Border)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
        }
    }

    internal class StatusBar : Panel
    {
        public StatusBar() { SetStyle(Ui.Paint2, true); BackColor = Theme.Bg; }
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Bg);
            using (Pen p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, 0, 0, Width, 0);
        }
    }

    // 按钮:线稿方框。主按钮 = 墨色实心 + 纸色字(和悬浮窗里选中的分段一样)
    internal class InkButton : Control
    {
        public bool Primary, Danger;
        bool hover, down;
        public InkButton(string text, bool primary, int w, int h)
        {
            SetStyle(Ui.Paint2 | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            Text = text; Primary = primary; Size = new Size(Ui.S(w), Ui.S(h)); Cursor = Cursors.Hand; TabStop = true;
            Font = primary ? Theme.Bold : Theme.Base;
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        public void PerformClickSafe() { if (Enabled && Visible) OnClick(EventArgs.Empty); }      // 自检里"点一下按钮"
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color fill, border, fore;
            if (Primary)
            {
                fill = !Enabled ? Theme.Track : (down ? Theme.Mix(Theme.Main, Theme.Bg, 0.30f) : (hover ? Theme.Mix(Theme.Main, Theme.Bg, 0.14f) : Theme.Main));
                border = fill; fore = Enabled ? Theme.Bg : Theme.Dim;
            }
            else
            {
                fill = !Enabled ? Theme.Bg : (down ? Theme.Hover : (hover ? Theme.Track : Theme.Bg));
                border = !Enabled ? Theme.Track : (Danger && hover ? Theme.Bad : (Focused || hover ? Theme.Main : Theme.Border));
                fore = !Enabled ? Theme.Dim : (Danger ? Theme.Bad : Theme.Main);
            }
            using (GraphicsPath p = Ui.Round(r, Ui.S(3)))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                using (Pen pen = new Pen(border)) g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }

    // 复选框:方框,选中 = 墨色实心 + 纸色对勾
    internal class InkCheck : Control
    {
        bool chk, hover;
        public event EventHandler CheckedChanged;
        public InkCheck(string text)
        {
            SetStyle(Ui.Paint2 | ControlStyles.Selectable, true);
            Font = Theme.Base; Cursor = Cursors.Hand; TabStop = true; Text = text; Fit();
        }
        public bool Checked
        {
            get { return chk; }
            set { if (chk == value) return; chk = value; Invalidate(); if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty); }
        }
        void Fit()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                Size t = Ink.Measure(g, Text, Font);
                Size = new Size(Ui.S(24) + t.Width + Ui.S(4), Math.Max(Ui.S(22), t.Height + Ui.S(6)));
            }
        }
        protected override void OnTextChanged(EventArgs e) { Fit(); Invalidate(); base.OnTextChanged(e); }
        protected override void OnFontChanged(EventArgs e) { Fit(); Invalidate(); base.OnFontChanged(e); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnClick(EventArgs e) { if (Enabled) Checked = !chk; base.OnClick(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) { Checked = !chk; e.Handled = true; }
            base.OnKeyDown(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            int bs = Ui.S(14), by = (Height - bs) / 2;
            Rectangle box = new Rectangle(0, by, bs, bs);
            Color edge = !Enabled ? Theme.Track : (chk || hover || Focused ? Theme.Main : Theme.Dim);
            using (GraphicsPath p = Ui.Round(box, Ui.S(2)))
            {
                using (SolidBrush b = new SolidBrush(chk ? (Enabled ? Theme.Main : Theme.Dim) : Theme.Bg)) g.FillPath(b, p);
                using (Pen pen = new Pen(edge)) g.DrawPath(pen, p);
            }
            if (chk)
                using (Pen tick = new Pen(Theme.Bg, Math.Max(1.6f, 1.8f * Ui.Scale)))
                    g.DrawLines(tick, new PointF[] { new PointF(box.X + bs * 0.24f, box.Y + bs * 0.52f), new PointF(box.X + bs * 0.43f, box.Y + bs * 0.72f), new PointF(box.X + bs * 0.78f, box.Y + bs * 0.28f) });
            Ink.Text(g, Text, Font, Enabled ? Theme.Main : Theme.Dim, new RectangleF(Ui.S(22), 0, Width - Ui.S(22), Height), StringAlignment.Near);
        }
    }

    // 药丸分段控件(悬浮窗里「会话 / 模型 / 对比」那种):轨道 + 选中段墨色实心
    internal class Segmented : Control
    {
        readonly string[] items;
        readonly int[] w;
        int sel, hov = -1;
        public event EventHandler SelectedChanged;
        public Segmented(string[] its, int padX)
        {
            SetStyle(Ui.Paint2, true);
            items = its; w = new int[its.Length]; Font = Theme.Base; Cursor = Cursors.Hand;
            int total = 0;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                for (int i = 0; i < its.Length; i++)
                {
                    w[i] = TextRenderer.MeasureText(g, its[i], Theme.Bold, new Size(1000, 100), TextFormatFlags.NoPadding).Width + Ui.S(padX) * 2;
                    total += w[i];
                }
            Size = new Size(total + Ui.S(4), Ui.S(30));
        }
        public int ItemCount { get { return items.Length; } }
        public string ItemText(int i) { return items[i]; }
        public int SelectedIndex
        {
            get { return sel; }
            set { if (value == sel) return; sel = value; Invalidate(); if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty); }
        }
        int At(int x)
        {
            int cx = Ui.S(2);
            for (int i = 0; i < w.Length; i++) { if (x >= cx && x < cx + w[i]) return i; cx += w[i]; }
            return -1;
        }
        protected override void OnMouseMove(MouseEventArgs e) { int h = At(e.X); if (h != hov) { hov = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { hov = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { int i = At(e.X); if (i >= 0) SelectedIndex = i; base.OnMouseDown(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            using (GraphicsPath tp = Ui.Round(new Rectangle(0, 0, Width - 1, Height - 1), Height / 2))
            using (SolidBrush tb = new SolidBrush(Theme.Track)) g.FillPath(tb, tp);
            int cx = Ui.S(2);
            for (int i = 0; i < w.Length; i++)
            {
                Rectangle r = new Rectangle(cx, Ui.S(2), w[i], Height - Ui.S(4) - 1);
                bool on = i == sel;
                if (on)
                    using (GraphicsPath p = Ui.Round(r, r.Height / 2))
                    using (SolidBrush b = new SolidBrush(Theme.Main)) g.FillPath(b, p);
                TextRenderer.DrawText(g, items[i], on ? Theme.Bold : Theme.Base, r, on ? Theme.Bg : (i == hov ? Theme.Main : Theme.Dim),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                cx += w[i];
            }
        }
    }

    // 顶栏右侧的图标按钮:切换纸色/墨底(半实心圆)、迷你悬浮窗(窗中窗)
    internal class GlyphButton : Control
    {
        public enum Kind { Theme, Mini }
        public Kind Glyph;
        public bool Active;
        bool hover;
        public GlyphButton(Kind k)
        {
            SetStyle(Ui.Paint2, true);
            Glyph = k; Size = new Size(Ui.S(32), Ui.S(32)); Cursor = Cursors.Hand;
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            if (hover)
                using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width - 1, Height - 1), Ui.S(5)))
                using (SolidBrush b = new SolidBrush(Theme.Track)) g.FillPath(b, p);
            float cx = Width / 2f, cy = Height / 2f;
            Color ink = hover || Active ? Theme.Main : Theme.Dim;
            if (Glyph == Kind.Theme)
            {
                float d = Ui.S(14);
                RectangleF c = new RectangleF(cx - d / 2f, cy - d / 2f, d, d);
                using (Pen pen = new Pen(ink, 1.5f)) g.DrawEllipse(pen, c);
                GraphicsState st = g.Save();
                using (GraphicsPath cp = new GraphicsPath())
                {
                    cp.AddEllipse(c);
                    g.SetClip(cp, CombineMode.Intersect);
                    using (SolidBrush b = new SolidBrush(ink)) g.FillRectangle(b, cx, c.Y - 1, d, d + 2);
                }
                g.Restore(st);
            }
            else
            {
                float w = Ui.S(17), h = Ui.S(12);
                RectangleF r = new RectangleF(cx - w / 2f, cy - h / 2f, w, h);
                using (Pen pen = new Pen(ink, 1.5f)) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                float iw = Ui.S(7), ih = Ui.S(5);
                using (SolidBrush b = new SolidBrush(ink)) g.FillRectangle(b, r.Right - iw - Ui.S(2), r.Bottom - ih - Ui.S(2), iw, ih);
                if (Active) using (SolidBrush b = new SolidBrush(Theme.Warn)) g.FillEllipse(b, r.Right - Ui.S(3), r.Y - Ui.S(3), Ui.S(6), Ui.S(6));
            }
        }
    }

    // 清理操作的风险标记:小液面杯(液面越高风险越高)+ 文字
    internal class RiskTag : Control
    {
        readonly string risk;
        public RiskTag(string r)
        {
            SetStyle(Ui.Paint2, true);
            risk = r; Size = new Size(Ui.S(78), Ui.S(20));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            double fill = risk == "低" ? 0.2 : (risk == "中低" ? 0.4 : (risk == "中" ? 0.6 : (risk == "中高" ? 0.8 : 1.0)));
            Color c = risk == "低" || risk == "中低" ? Theme.Main : (risk == "高" ? Theme.Bad : Theme.Warn);
            int d = Ui.S(12);
            Ink.Cup(g, new RectangleF(0.5f, (Height - d) / 2f, d, d), fill, false, Ui.Scale, Theme.Dim, Theme.Bg, c);
            Ink.Text(g, "风险", Theme.Small, Theme.Dim, new RectangleF(Ui.S(18), 0, Ui.S(30), Height), StringAlignment.Near);
            Ink.Text(g, risk, Theme.Bold, c, new RectangleF(Ui.S(18) + Ui.S(30), 0, Width - Ui.S(48), Height), StringAlignment.Near);
        }
    }

    internal sealed class CupItem
    {
        public string Name, Value, Pct; public double Fill; public Color Liquid;
        public CupItem(string n, string v, string p, double f, Color l) { Name = n; Value = v; Pct = p; Fill = f; Liquid = l; }
    }

    // 物理内存构成:一排液面杯(杯里墨的高度 = 占总量的比例),杯下面是名称、数值、百分比
    internal class CupRow : Control
    {
        CupItem[] items = new CupItem[0];
        string key = "";
        public CupRow() { SetStyle(Ui.Paint2, true); }
        public void SetItems(CupItem[] its)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (CupItem i in its) sb.Append(i.Value).Append('|').Append(i.Pct).Append('|').Append((int)(i.Fill * 200)).Append(i.Liquid.ToArgb()).Append(';');
            sb.Append(Theme.Dark);
            string k = sb.ToString();
            items = its;
            if (k != key) { key = k; Invalidate(); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Theme.Bg);
            int n = items.Length; if (n == 0) return;
            float cw = (float)Width / n;
            float d = Ui.S(36);
            for (int i = 0; i < n; i++)
            {
                CupItem it = items[i];
                float cx = cw * i + cw / 2f;
                Ink.Cup(g, new RectangleF(cx - d / 2f, Ui.S(6), d, d), it.Fill, false, Ui.Scale, Theme.Main, Theme.Bg, it.Liquid);
                float y = Ui.S(6) + d + Ui.S(8);
                Ink.Text(g, it.Name, Theme.Small, Theme.Dim, new RectangleF(cw * i, y, cw, Ui.S(16)), StringAlignment.Center);
                Ink.Text(g, it.Value, Theme.Bold, Theme.Main, new RectangleF(cw * i, y + Ui.S(16), cw, Ui.S(20)), StringAlignment.Center);
                Ink.Text(g, it.Pct, Theme.Small, Theme.Dim, new RectangleF(cw * i, y + Ui.S(36), cw, Ui.S(16)), StringAlignment.Center);
            }
        }
    }

    // 紧凑卡:墨滴(两种样式)+ 摘要行 + 页脚。主窗口左侧和迷你悬浮窗共用同一个控件。
    // 只有显示出来的内容(取整后的数字/文字)变化时才重绘 —— 和悬浮窗"文字没变就不重绘"一致。
    internal class CompactCard : Control
    {
        struct RowSpec
        {
            public string Tag, Label, Right; public Color C; public bool Sub, Spark;
            public RowSpec(string t, string l, string r, Color c) { Tag = t; Label = l; Right = r; C = c; Sub = false; Spark = false; }
            public RowSpec(string r, bool sub) { Tag = ""; Label = ""; Right = r; C = Theme.Dim; Sub = sub; Spark = false; }
        }

        MemSnap snap;
        string key = "";
        readonly InkCache cache = new InkCache();
        public bool PassThrough;     // 迷你悬浮窗里让鼠标事件穿透到窗体(整窗可拖动)
        public bool Small;           // 迷你窗用小一号的数字
        int style = 1;               // 0 墨滴双圆  1 刻度尺墨滴
        bool showVm = true, showPf = true, showGpu = true, showPower = true, showTemp = true;
        bool showCpu, showTop, showIo, showSys, showSpark;        // 更多信息(悬浮窗里默认开,主窗口的 NOW 卡不用:概览里有各自的板块)
        string tmMain = "", tmSub = ""; int tmLevel;       // 温度行:"CPU 74°C · GPU 47°C" 和 "风扇 4000 / 3800 rpm"
        string pwMain = "", pwSub = "";   // 功耗行:"CPU 37 W · GPU 24 W" 和 "整机 82 W · 其他 21 W" / 电池状态
        string gpuTop = "";          // "python 13.1 GB · chrome×28 0.9 GB":显存占用最大的应用,显示在显存行下面
        CardExtra extra = new CardExtra(); string exKey = "";
        public int RowsShown;        // 最近一次画出了几行(自检用:窗口越大显示越多)
        public int GroupsShown;
        // 行组的先后顺序(id 见 Config.MiniRowIds);窗口不够高时排在后面的先藏起来
        string[] order = Config.MiniRowIds;
        public List<string> Order { get { return new List<string>(order); } set { order = (value ?? new List<string>(Config.MiniRowIds)).ToArray(); key = ""; Invalidate(); } }
        // 最近一次画出来的每个行组(不含最上面的内存/提交)的位置:悬浮窗里长按拖动用来判断按到了哪一组
        public readonly List<KeyValuePair<string, RectangleF>> GroupRects = new List<KeyValuePair<string, RectangleF>>();
        string dragId;                // 正在被拖的行组:画成拎起来的样子
        public string DragId { get { return dragId; } set { if (dragId == value) return; dragId = value; key = ""; Invalidate(); } }
        public string GroupAt(Point p)
        {
            foreach (KeyValuePair<string, RectangleF> kv in GroupRects) if (kv.Value.Contains(p)) return kv.Key;
            return null;
        }
        public void SetGpuTop(string s) { s = s ?? ""; if (s == gpuTop) return; gpuTop = s; key = ""; Invalidate(); }
        public int Style { get { return style; } set { if (style == value) return; style = value; key = ""; Invalidate(); } }
        public bool ShowVm { get { return showVm; } set { if (showVm == value) return; showVm = value; key = ""; Invalidate(); } }
        public bool ShowPf { get { return showPf; } set { if (showPf == value) return; showPf = value; key = ""; Invalidate(); } }
        public bool ShowGpu { get { return showGpu; } set { if (showGpu == value) return; showGpu = value; key = ""; Invalidate(); } }
        public bool ShowPower { get { return showPower; } set { if (showPower == value) return; showPower = value; key = ""; Invalidate(); } }
        public bool ShowTemp { get { return showTemp; } set { if (showTemp == value) return; showTemp = value; key = ""; Invalidate(); } }
        public bool ShowCpu { get { return showCpu; } set { if (showCpu == value) return; showCpu = value; key = ""; Invalidate(); } }
        public bool ShowTop { get { return showTop; } set { if (showTop == value) return; showTop = value; key = ""; Invalidate(); } }
        public bool ShowIo { get { return showIo; } set { if (showIo == value) return; showIo = value; key = ""; Invalidate(); } }
        public bool ShowSys { get { return showSys; } set { if (showSys == value) return; showSys = value; key = ""; Invalidate(); } }
        public bool ShowSpark { get { return showSpark; } set { if (showSpark == value) return; showSpark = value; key = ""; Invalidate(); } }

        public CompactCard() { SetStyle(Ui.Paint2, true); style = Config.Cur.CardStyle; }

        public void SetExtra(CardExtra x)
        {
            extra = x ?? new CardExtra();
            string k = extra.Signature();
            if (k != exKey) { exKey = k; key = ""; Invalidate(); }
        }

        public void SetData(MemSnap m)
        {
            if (m == null) return;
            Power.RowText(m, out pwMain, out pwSub);
            Thermal.RowText(m, out tmMain, out tmSub, out tmLevel);
            string k = Math.Round(m.UsedPct) + "|" + m.Level + "|" + Math.Round(m.CommitPct) + "|" + m.CommitLevel + "|" + Fmt.Bytes(m.Avail) + "|"
                + Fmt.Bytes(m.CommitTotal) + "/" + Fmt.Bytes(m.CommitLimit) + "|" + (int)Math.Round(m.HardFaultAvg) + "|" + Fmt.Bytes(m.Compressed) + "|"
                + Theme.Dark + "|" + Width + "x" + Height + "|" + style + "|" + showVm + showPf + showGpu + showPower + showTemp + showCpu + showTop + showIo + showSys + showSpark + "|"
                + Fmt.Bytes(m.VramUsed) + "/" + Fmt.Bytes(m.VramTotal) + "|" + pwMain + "|" + pwSub + "|" + tmMain + "|" + tmSub + "|" + tmLevel + "|" + (int)Math.Round(m.CommitEtaMin) + "|" + exKey;
            snap = m;
            if (k != key) { key = k; Invalidate(); }
        }

        protected override void WndProc(ref Message m)
        {
            if (PassThrough && m.Msg == 0x84) { m.Result = (IntPtr)(-1); return; }   // WM_NCHITTEST → HTTRANSPARENT
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing) { if (disposing) cache.Dispose(); base.Dispose(disposing); }

        // 摘要行按"优先级"分成若干组:墨滴双圆样式的 RAM/VM 在最前面(一定显示),然后是 换页 → 显存 → 功耗 → 温度 → CPU → 进程 → I/O → 系统 → 趋势图。
        // 窗口越大,显示的组越多(放不下的从最低优先级开始藏起来);刻度尺样式里 RAM/VM 已经画成尺子。
        List<KeyValuePair<string, List<RowSpec>>> BuildGroups(MemSnap m, bool ring)
        {
            Dictionary<string, List<RowSpec>> by = new Dictionary<string, List<RowSpec>>();
            if (showPf)
            {
                List<RowSpec> g = new List<RowSpec>();
                g.Add(new RowSpec("PF", "换页", (int)Math.Round(m.HardFaultAvg) + " 页/秒" + (ring ? "" : " · 压缩存储 " + Fmt.Bytes(m.Compressed)), Theme.Level(Theme.HfLevel(m.HardFaultAvg))));
                by["pf"] = g;
            }
            if (showGpu && m.VramTotal > 0)
            {
                List<RowSpec> g = new List<RowSpec>();
                double f = (double)m.VramUsed / m.VramTotal;
                string r = (m.VramUsed / 1073741824.0).ToString("0.0") + "/" + (m.VramTotal / 1073741824.0).ToString("0") + " GB";
                if (!showTemp && m.GpuTempC > 0) r += " · " + m.GpuTempC + "°C";      // 温度行关着时,GPU 温度仍跟在显存行后面
                g.Add(new RowSpec("GPU", "显存", r, f >= 0.97 ? Theme.Bad : (f >= 0.9 ? Theme.Warn : Theme.Main)));
                if (gpuTop.Length > 0) g.Add(new RowSpec(gpuTop, true));
                by["gpu"] = g;
            }
            if (showPower && pwMain.Length > 0)
            {
                List<RowSpec> g = new List<RowSpec>();
                g.Add(new RowSpec("PWR", "功耗", pwMain, Theme.Main));
                if (pwSub.Length > 0) g.Add(new RowSpec(pwSub, true));
                by["pw"] = g;
            }
            if (showTemp && tmMain.Length > 0)
            {
                List<RowSpec> g = new List<RowSpec>();
                g.Add(new RowSpec("TMP", "温度", tmMain, Theme.Level(tmLevel)));
                if (tmSub.Length > 0) g.Add(new RowSpec(tmSub, true));
                by["tmp"] = g;
            }
            if (showCpu && extra.CpuMain.Length > 0) { List<RowSpec> g = new List<RowSpec>(); g.Add(new RowSpec("CPU", "处理器", extra.CpuMain, Theme.Main)); by["cpu"] = g; }
            if (showTop && extra.TopMain.Length > 0)
            {
                List<RowSpec> g = new List<RowSpec>(); g.Add(new RowSpec("TOP", "进程", extra.TopMain, Theme.Main));
                if (extra.TopSub.Length > 0) g.Add(new RowSpec(extra.TopSub, true));
                by["top"] = g;
            }
            if (showIo && extra.IoMain.Length > 0)
            {
                List<RowSpec> g = new List<RowSpec>(); g.Add(new RowSpec("I/O", "磁盘", extra.IoMain, Theme.Main));
                if (extra.IoSub.Length > 0) g.Add(new RowSpec(extra.IoSub, true));
                by["io"] = g;
            }
            if (showSys && extra.SysMain.Length > 0)
            {
                List<RowSpec> g = new List<RowSpec>(); g.Add(new RowSpec("SYS", "系统", extra.SysMain, Theme.Main));
                if (extra.SysSub.Length > 0) g.Add(new RowSpec(extra.SysSub, true));
                by["sys"] = g;
            }
            if (showSpark && extra.SparkA != null && extra.SparkA.Length >= 2)
            {
                List<RowSpec> g = new List<RowSpec>(); RowSpec sp = new RowSpec("", false); sp.Spark = true; g.Add(sp); by["spark"] = g;
            }
            // 按用户排好的顺序输出;墨滴双圆样式的 RAM/VM 固定在最前面
            List<KeyValuePair<string, List<RowSpec>>> gs = new List<KeyValuePair<string, List<RowSpec>>>();
            if (ring)
            {
                List<RowSpec> g0 = new List<RowSpec>();
                g0.Add(new RowSpec("RAM", "物理内存", "可用 " + Fmt.Bytes(m.Avail) + " · " + m.LevelText, Theme.Level(m.Level)));
                if (showVm) g0.Add(new RowSpec("VM", "已提交", Fmt.Bytes(m.CommitTotal) + " / " + Fmt.Bytes(m.CommitLimit), Theme.Level(m.CommitLevel)));
                gs.Add(new KeyValuePair<string, List<RowSpec>>("", g0));
            }
            foreach (string id in order) { List<RowSpec> g; if (by.TryGetValue(id, out g)) gs.Add(new KeyValuePair<string, List<RowSpec>>(id, g)); }
            return gs;
        }

        float RowHeight(RowSpec r) { return r.Spark ? Ui.S(50) : Ui.S(22); }

        static string Footer(MemSnap m, bool ring, out Color fc)
        {
            fc = Theme.Dim;
            if (m.Level >= 2) { fc = Theme.Level(m.Level); return m.Level == 3 ? "内存危急 · 建议立即智能清理" : "内存偏紧 · 建议智能清理"; }
            if (m.CommitLevel >= 2)
            {
                fc = Theme.Level(m.CommitLevel);
                string eta = m.CommitEtaMin >= 0 && m.CommitEtaMin < 180 ? " · 按增速约 " + Math.Max(1, (int)m.CommitEtaMin) + " 分钟到顶" : "";
                return "提交量偏高 · 清理缓存无法缓解" + eta;
            }
            if (m.CommitEtaMin >= 0 && m.CommitEtaMin < 90)
                return "提交按增速约 " + Math.Max(1, (int)m.CommitEtaMin) + " 分钟触顶" + (m.ExpandBytes >= 16UL * 1073741824UL ? "(系统会先自动扩容)" : "");
            string every = "实时 · 每 " + Math.Max(1, Config.Cur.SampleMs / 1000) + " 秒";
            return ring ? every + " · 压缩存储 " + Fmt.Bytes(m.Compressed) : every;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Theme.Bg);
            float s = Ui.Scale, pad = Ui.S(14);
            if (snap == null) { Ink.Text(g, "正在读取…", Theme.Base, Theme.Dim, new RectangleF(0, 0, Width, Height), StringAlignment.Center); return; }
            MemSnap m = snap;
            bool ring = style == 0;
            float footH = Ui.S(ring ? 40 : 36);
            float minBox = ring ? Ui.S(90) : (showVm ? Ui.S(130) : Ui.S(100));
            // 按窗口高度选出显示哪些组:剩给"摘要行"的高度 = 总高 - 顶边距 - 页脚 - 墨滴区最小高度
            List<KeyValuePair<string, List<RowSpec>>> groups = BuildGroups(m, ring);
            float cap = Height - Ui.S(6) - footH - minBox;
            List<RowSpec> rows = new List<RowSpec>(); float rowsH = 0; int gi = 0;
            List<string> rowGroup = new List<string>();               // 每一行属于哪个行组
            foreach (KeyValuePair<string, List<RowSpec>> grp in groups)
            {
                float gh = 0; foreach (RowSpec r in grp.Value) gh += RowHeight(r);
                bool first = ring && gi == 0;                         // 墨滴双圆样式的 RAM/VM 行一定显示
                if (!first && rowsH + gh > cap + 0.5f) break;          // 放不下:这一组和更低优先级的都先藏起来
                rows.AddRange(grp.Value); foreach (RowSpec r in grp.Value) rowGroup.Add(grp.Key);
                rowsH += gh; gi++;
            }
            RowsShown = rows.Count; GroupsShown = gi;
            RectangleF box = new RectangleF(pad, Ui.S(6), Width - 2 * pad, Math.Max(minBox, Height - Ui.S(6) - footH - rowsH));

            if (ring)
                Ink.Diagram(g, box, Math.Round(m.UsedPct), Math.Round(m.CommitPct), s, Theme.Main, Theme.Bg, Theme.Track,
                    Theme.Level(m.Level), Theme.Level(m.CommitLevel), Small ? Theme.Mid : Theme.Big, Theme.Small,
                    Math.Round(m.UsedPct).ToString("0"), Math.Round(m.CommitPct).ToString("0"), "物理内存", "已提交", cache);
            else
            {
                Ruler(g, box, showVm ? box.Height * 0.31f : box.Height * 0.55f, m.UsedPct, "物理内存", "可用 " + Fmt.Bytes(m.Avail) + " · " + m.LevelText, Theme.Level(m.Level), s);
                if (showVm)
                    Ruler(g, box, box.Height * 0.82f, m.CommitPct, "已提交", Fmt.Bytes(m.CommitTotal) + " / " + Fmt.Bytes(m.CommitLimit), Theme.Level(m.CommitLevel), s);
            }

            float inner = Width - 2 * pad, y = box.Bottom + Ui.S(ring ? 10 : 4);
            float yy = y;
            // 先记下每个行组的位置;被拖着的那组画一块底色 + 细框,像被拎起来
            GroupRects.Clear();
            {
                float gy = y, g0y = y; string gid = null;
                for (int i = 0; i <= rows.Count; i++)
                {
                    string id = i < rows.Count ? rowGroup[i] : null;
                    if (id != gid)
                    {
                        if (!string.IsNullOrEmpty(gid)) GroupRects.Add(new KeyValuePair<string, RectangleF>(gid, new RectangleF(pad - Ui.S(6), g0y - Ui.S(2), inner + Ui.S(12), gy - g0y + Ui.S(1))));
                        gid = id; g0y = gy;
                    }
                    if (i < rows.Count) gy += RowHeight(rows[i]);
                }
            }
            if (dragId != null)
                foreach (KeyValuePair<string, RectangleF> kv in GroupRects)
                    if (kv.Key == dragId)
                    {
                        Rectangle rr = Rectangle.Round(kv.Value);
                        using (GraphicsPath gp = Ui.Round(rr, Ui.S(4)))
                        {
                            using (SolidBrush b = new SolidBrush(Theme.Track)) g.FillPath(b, gp);
                            using (Pen p = new Pen(Theme.Main)) g.DrawPath(p, gp);
                        }
                    }
            for (int i = 0; i < rows.Count; i++)
            {
                RowSpec r = rows[i];
                if (r.Spark) DrawSpark(g, new RectangleF(pad, yy + Ui.S(2), inner, Ui.S(44)));
                else if (r.Sub) Ink.Text(g, r.Right, Theme.Small, Theme.Dim, new RectangleF(pad + Ui.S(46), yy - Ui.S(3), inner - Ui.S(46), Ui.S(20)), StringAlignment.Near);
                else Row(g, pad, inner, yy, r.Tag, r.Label, r.Right, r.C);
                yy += RowHeight(r);
            }
            Color fc; string foot = Footer(m, ring, out fc);
            Ink.Text(g, foot, Theme.Small, fc, new RectangleF(pad, yy + Ui.S(2), inner, Ui.S(18)), StringAlignment.Near);
        }

        // 趋势小图:内存占用(实线)和 CPU 占用(虚线),0~100%
        void DrawSpark(Graphics g, RectangleF r)
        {
            using (SolidBrush soft = new SolidBrush(Theme.A(60, Theme.Track))) g.FillRectangle(soft, r);
            Ink.Text(g, "趋势 · 内存 ── · CPU ┄┄", Theme.Small, Theme.Dim, new RectangleF(r.X + Ui.S(6), r.Y + Ui.S(1), r.Width * 0.7f, Ui.S(14)), StringAlignment.Near);
            DrawLine(g, r, extra.SparkA, false); DrawLine(g, r, extra.SparkB, true);
        }

        void DrawLine(Graphics g, RectangleF r, double[] v, bool dash)
        {
            if (v == null || v.Length < 2) return;
            List<PointF> pts = new List<PointF>();
            float top = r.Y + Ui.S(14), h = r.Height - Ui.S(16);
            for (int i = 0; i < v.Length; i++)
            {
                double x = Math.Max(0, Math.Min(100, v[i]));
                pts.Add(new PointF(r.X + 2 + (r.Width - 4) * i / (float)(v.Length - 1), top + h - (float)(h * x / 100.0)));
            }
            GraphicsState st = g.Save(); g.SetClip(r);
            using (Pen p = new Pen(dash ? Theme.Dim : Theme.Main, Math.Max(1f, 1.4f * Ui.Scale))) { p.LineJoin = LineJoin.Round; if (dash) p.DashStyle = DashStyle.Dash; g.DrawLines(p, pts.ToArray()); }
            g.Restore(st);
        }
        // 刻度尺墨滴:每项指标一把 0~100 的尺子,楔形墨滴从 0 涂到读数,末端圆里是数字(移植自悬浮窗的「混合4 刻度尺墨滴」)
        static void Ruler(Graphics g, RectangleF box, float yOff, double pct, string label, string meta, Color col, float s)
        {
            float y = box.Y + yOff;
            float x0 = box.X + 18f * s, len = box.Width - 36f * s;
            using (Pen line = new Pen(col, 1f))
            {
                g.DrawLine(line, x0, y, x0 + len, y);
                for (int k = 0; k <= 10; k++)
                {
                    float tx = x0 + len * k / 10f;
                    g.DrawLine(line, tx, y, tx, y + (k % 5 == 0 ? 8f : 4f) * s);
                    if (k % 5 == 0)
                        Ink.Text(g, (k * 10).ToString(), Theme.Small, Theme.Dim, new RectangleF(tx - 17f * s, y + 11f * s, 34f * s, 14f * s), StringAlignment.Center);
                }
            }
            double pc = Math.Max(0.0, Math.Min(100.0, Math.Round(pct)));
            float pos = x0 + len * (float)(pc / 100.0);
            float R = 11f * s;
            int n = 24;
            List<PointF> top = new List<PointF>(), bot = new List<PointF>();
            for (int j = 0; j <= n; j++)
            {
                float t = (float)j / n;
                float x = x0 + (pos - x0) * t;
                float wdt = (1.2f * s) + (R - 1.2f * s) * (float)Math.Pow(t, 1.8);
                top.Add(new PointF(x, y - wdt));
                bot.Insert(0, new PointF(x, y + wdt));
            }
            top.AddRange(bot);
            if (pc > 0)
            {
                using (SolidBrush ink = new SolidBrush(Theme.Main))
                {
                    g.FillPolygon(ink, top.ToArray());
                    g.FillEllipse(ink, pos - R, y - R, 2f * R, 2f * R);
                }
                Ink.Text(g, pc.ToString("0"), Theme.Small, Theme.Bg, new RectangleF(pos - 15f * s, y - 8f * s, 30f * s, 16f * s), StringAlignment.Center);
            }
            Ink.Tag(g, label, Theme.Small, Theme.Main, Theme.Bg, box.X + 8f * s, y - 44f * s, s);
            Ink.Text(g, meta, Theme.Small, Theme.Dim, new RectangleF(box.X + 8f * s, y - 26f * s, box.Width - 16f * s, 14f * s), StringAlignment.Far);
        }

        static void Row(Graphics g, float pad, float inner, float y, string tag, string label, string right, Color tagColor)
        {
            Ink.Text(g, tag, Theme.Display, tagColor, new RectangleF(pad, y - Ui.S(2), Ui.S(44), Ui.S(22)), StringAlignment.Near);
            Ink.Text(g, label, Theme.Base, Theme.Main, new RectangleF(pad + Ui.S(46), y, inner * 0.3f, Ui.S(20)), StringAlignment.Near);
            Ink.Text(g, right, Theme.Base, Theme.Dim, new RectangleF(pad + inner * 0.3f, y, inner * 0.7f, Ui.S(20)), StringAlignment.Far);
        }
    }
    // 显存占用排行:总用量条 + 前几名应用(按应用名合并),名字前的小杯 = 占"已用显存"的比例(占整块显存的话几乎都是空杯,看不出谁在霸占)
    internal class VramPanel : Control
    {
        ulong used, total; List<GpuUse> top = new List<GpuUse>(); bool enabled = true, rank = true; string key = "";
        public bool Rank { get { return rank; } set { if (rank == value) return; rank = value; key = ""; Invalidate(); } }
        public int RowCount { get { return top.Count; } }
        public VramPanel() { SetStyle(Ui.Paint2, true); }

        public void SetData(ulong u, ulong t, List<GpuUse> tp, bool on)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(on).Append(Fmt.Bytes(u)).Append("/").Append(Fmt.Bytes(t)).Append(Theme.Dark).Append(Width).Append("x").Append(Height);
            foreach (GpuUse g in tp) sb.Append(g.Name).Append(g.Count).Append(Fmt.Bytes(g.Bytes)).Append(";");
            used = u; total = t; top = tp; enabled = on;
            string k = sb.ToString();
            if (k != key) { key = k; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g); g.Clear(Theme.Bg);
            if (!enabled) { Ink.Text(g, "显存读取已在「设置」里关闭", Theme.Base, Theme.Dim, new RectangleF(0, 0, Width, Height), StringAlignment.Center); return; }
            if (total == 0) { Ink.Text(g, "没有读到显卡信息", Theme.Base, Theme.Dim, new RectangleF(0, 0, Width, Height), StringAlignment.Center); return; }
            double f = Math.Min(1.0, (double)used / total);
            Color lc = f >= 0.97 ? Theme.Bad : (f >= 0.9 ? Theme.Warn : Theme.Main);
            Ink.Text(g, "已用 " + Fmt.Bytes(used) + " / " + Fmt.Bytes(total), Theme.Bold, Theme.Main, new RectangleF(0, 0, Width * 0.5f, Ui.S(20)), StringAlignment.Near);
            // 对"给大模型留显存"来说,最要紧的是还剩多少
            Ink.Text(g, "空余 " + Fmt.Bytes(total > used ? total - used : 0), Theme.Bold, lc, new RectangleF(Width * 0.5f, 0, Width * 0.5f, Ui.S(20)), StringAlignment.Far);
            Rectangle bar = new Rectangle(0, Ui.S(24), Width - 1, Ui.S(5));
            using (GraphicsPath p = Ui.Round(bar, Ui.S(2))) using (SolidBrush b = new SolidBrush(Theme.Track)) g.FillPath(b, p);
            int fw = (int)(bar.Width * f);
            if (fw > Ui.S(3)) using (GraphicsPath p = Ui.Round(new Rectangle(0, bar.Y, fw, bar.Height), Ui.S(2))) using (SolidBrush b = new SolidBrush(lc)) g.FillPath(b, p);
            if (!rank) { Ink.Text(g, "占用排行已关闭(设置 → 监看与刷新)", Theme.Small, Theme.Dim, new RectangleF(0, Ui.S(40), Width, Ui.S(20)), StringAlignment.Near); return; }
            if (top.Count == 0) { Ink.Text(g, "读取中…或没有应用占用 ≥ 8 MB", Theme.Small, Theme.Dim, new RectangleF(0, Ui.S(40), Width, Ui.S(20)), StringAlignment.Near); return; }
            float y = Ui.S(38); float rh = Math.Min(Ui.S(22), (Height - y) / Math.Max(1, top.Count));
            int d = Ui.S(11);
            foreach (GpuUse u in top)
            {
                Ink.Cup(g, new RectangleF(1f, y + (rh - d) / 2f, d, d), Math.Min(1.0, (double)u.Bytes / Math.Max(used, u.Bytes)), false, Ui.Scale, Theme.Dim, Theme.Bg, Theme.Main);
                string nm = u.Name + (u.Count > 1 ? " ×" + u.Count : "");
                Ink.Text(g, nm, Theme.Base, Theme.Main, new RectangleF(Ui.S(20), y, Width * 0.62f, rh), StringAlignment.Near);
                Ink.Text(g, Fmt.Bytes(u.Bytes), Theme.Bold, Theme.Main, new RectangleF(Width * 0.62f, y, Width * 0.38f, rh), StringAlignment.Far);
                y += rh;
            }
        }
    }

    internal sealed class Series
    {
        public string Name; public Color Color; public double[] V; public string Unit; public bool Fill; public DashStyle Dash; public float Width;
        public Series(string n, Color c, double[] v, string unit, bool fill, DashStyle dash, float width)
        { Name = n; Color = c; V = v; Unit = unit; Fill = fill; Dash = dash; Width = width; }
    }

    // 线稿曲线图:淡底 + 细网格 + 刻度轴;实线/虚线/点线区分系列(不靠颜色),悬停出十字线和方框标注
    internal class LineChart : Control
    {
        public List<Series> Items = new List<Series>();
        public DateTime[] Times = new DateTime[0];
        public double FixedMax = 100;
        public double WindowSec = 900;
        public string AxisUnit = "%";
        int hoverX = -1;

        public LineChart() { SetStyle(Ui.Paint2, true); }
        protected override void OnMouseMove(MouseEventArgs e) { hoverX = e.X; Invalidate(); base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { hoverX = -1; Invalidate(); base.OnMouseLeave(e); }

        static double NiceMax(double m)
        {
            if (m <= 10) return 10;
            double p = Math.Pow(10, Math.Floor(Math.Log10(m)));
            double[] steps = { 1, 2, 2.5, 5, 10 };
            foreach (double s in steps) if (s * p >= m) return s * p;
            return 10 * p;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g); g.Clear(Theme.Bg);
            float s = Ui.Scale;
            Rectangle plot = new Rectangle(Ui.S(44), Ui.S(26), Math.Max(10, Width - Ui.S(44) - Ui.S(12)), Math.Max(10, Height - Ui.S(26) - Ui.S(22)));
            int n = Times.Length;
            double max = FixedMax;
            if (max <= 0)
            {
                double m = 0;
                foreach (Series sr in Items) foreach (double v in sr.V) if (!double.IsNaN(v) && v > m) m = v;
                max = NiceMax(m * 1.15);
            }
            using (SolidBrush soft = new SolidBrush(Theme.A(90, Theme.Track))) g.FillRectangle(soft, plot);
            using (Pen grid = new Pen(Theme.A(150, Theme.Track)))
                for (int i = 1; i <= 3; i++) { int y = plot.Bottom - (int)(plot.Height * i / 4.0); g.DrawLine(grid, plot.Left, y, plot.Right, y); }
            for (int i = 0; i <= 4; i++)
            {
                int y = plot.Bottom - (int)(plot.Height * i / 4.0);
                string t = (max * i / 4.0).ToString(max >= 100 ? "0" : "0.#") + AxisUnit;
                Ink.Text(g, t, Theme.Small, Theme.Dim, new RectangleF(0, y - Ui.S(8), plot.Left - Ui.S(6), Ui.S(16)), StringAlignment.Far);
            }
            // 底部刻度轴
            using (Pen axis = new Pen(Theme.A(130, Theme.Main)))
            {
                g.DrawLine(axis, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
                for (int k = 0; k <= 8; k++) { float x = plot.Left + plot.Width * k / 8f; g.DrawLine(axis, x, plot.Bottom, x, plot.Bottom - (k % 2 == 0 ? 4f : 2f) * s); }
            }
            for (int i = 0; i <= 3; i++)
            {
                double secAgo = WindowSec * (3 - i) / 3.0;
                string t = i == 3 ? "现在" : (secAgo < 120 ? "-" + secAgo.ToString("0") + "秒" : "-" + (secAgo / 60.0).ToString("0.#") + "分");
                int x = plot.Left + (int)(plot.Width * i / 3.0);
                Ink.Text(g, t, Theme.Small, Theme.Dim, new RectangleF(x - Ui.S(26), plot.Bottom + Ui.S(4), Ui.S(52), Ui.S(14)), StringAlignment.Center);
            }
            if (n < 2) { Ink.Text(g, "正在收集数据…", Theme.Base, Theme.Dim, plot, StringAlignment.Center); DrawLegend(g); return; }

            DateTime tLast = Times[n - 1];
            int[] xs = new int[n];
            for (int i = 0; i < n; i++) xs[i] = plot.Right - (int)((tLast - Times[i]).TotalSeconds / WindowSec * plot.Width);
            GraphicsState st = g.Save();
            g.SetClip(plot);
            foreach (Series sr in Items)
            {
                List<PointF> pts = new List<PointF>();
                for (int i = 0; i < n && i < sr.V.Length; i++)
                {
                    if (xs[i] < plot.Left - 40) continue;
                    if (double.IsNaN(sr.V[i])) { DrawSeg(g, sr, pts, plot, s); pts = new List<PointF>(); continue; }     // 这一刻没读到:断开
                    double v = Math.Max(0, Math.Min(max, sr.V[i]));
                    pts.Add(new PointF(xs[i], plot.Bottom - (float)(plot.Height * v / max)));
                }
                DrawSeg(g, sr, pts, plot, s);
            }
            g.Restore(st);

            int hi = -1;
            if (hoverX >= plot.Left && hoverX <= plot.Right)
            {
                int best = int.MaxValue;
                for (int i = 0; i < n; i++) { int d = Math.Abs(xs[i] - hoverX); if (d < best) { best = d; hi = i; } }
                if (best > Ui.S(40)) hi = -1;
            }
            if (hi >= 0)
            {
                using (Pen p = new Pen(Theme.A(150, Theme.Main))) g.DrawLine(p, xs[hi], plot.Top, xs[hi], plot.Bottom);
                foreach (Series sr in Items)
                {
                    if (hi >= sr.V.Length || double.IsNaN(sr.V[hi])) continue;
                    double v = Math.Max(0, Math.Min(max, sr.V[hi]));
                    float y = plot.Bottom - (float)(plot.Height * v / max);
                    using (SolidBrush b = new SolidBrush(Theme.Bg)) g.FillEllipse(b, xs[hi] - 3.5f, y - 3.5f, 7, 7);
                    using (Pen p = new Pen(sr.Color, 1.5f)) g.DrawEllipse(p, xs[hi] - 3.5f, y - 3.5f, 7, 7);
                }
            }
            DrawLegend(g);
            if (hi >= 0)
            {
                List<string> lines = new List<string>();
                lines.Add(Times[hi].ToString("HH:mm:ss"));
                foreach (Series sr in Items) if (hi < sr.V.Length) lines.Add(sr.Name + "  " + (double.IsNaN(sr.V[hi]) ? "—" : sr.V[hi].ToString(max >= 100 ? "0.0" : "0.#") + sr.Unit));
                int w = 0;
                foreach (string l in lines) w = Math.Max(w, Ink.Measure(g, l, Theme.Small).Width);
                int lh = Ui.S(16);
                Rectangle box = new Rectangle(xs[hi] + Ui.S(10), plot.Top + Ui.S(6), w + Ui.S(18), lines.Count * lh + Ui.S(10));
                if (box.Right > Width - 2) box.X = xs[hi] - Ui.S(10) - box.Width;
                using (SolidBrush b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, box);
                using (Pen p = new Pen(Theme.Main)) g.DrawRectangle(p, box);
                for (int i = 0; i < lines.Count; i++)
                    Ink.Text(g, lines[i], Theme.Small, i == 0 ? Theme.Dim : Theme.Main, new RectangleF(box.X + Ui.S(9), box.Y + Ui.S(5) + i * lh, box.Width - Ui.S(12), lh), StringAlignment.Near);
            }
        }

        void DrawSeg(Graphics g, Series sr, List<PointF> pts, Rectangle plot, float s)
        {
            if (pts.Count < 2) return;
            if (sr.Fill)
            {
                List<PointF> poly = new List<PointF>(pts);
                poly.Add(new PointF(pts[pts.Count - 1].X, plot.Bottom)); poly.Add(new PointF(pts[0].X, plot.Bottom));
                using (SolidBrush b = new SolidBrush(Theme.A(Theme.Dark ? 30 : 26, sr.Color))) g.FillPolygon(b, poly.ToArray());
            }
            using (Pen p = new Pen(sr.Color, sr.Width * s)) { p.LineJoin = LineJoin.Round; p.DashStyle = sr.Dash; g.DrawLines(p, pts.ToArray()); }
        }

        void DrawLegend(Graphics g)
        {
            int x = Ui.S(44);
            foreach (Series sr in Items)
            {
                using (Pen p = new Pen(sr.Color, Math.Max(1.5f, sr.Width * Ui.Scale))) { p.DashStyle = sr.Dash; g.DrawLine(p, x, Ui.S(12), x + Ui.S(18), Ui.S(12)); }
                string last = "";
                if (sr.V.Length > 0) last = "  " + (double.IsNaN(sr.V[sr.V.Length - 1]) ? "—" : sr.V[sr.V.Length - 1].ToString(FixedMax >= 100 ? "0.0" : "0") + sr.Unit);
                string t = sr.Name + last;
                Ink.Text(g, t, Theme.Small, Theme.Main, new RectangleF(x + Ui.S(24), Ui.S(3), Ui.S(260), Ui.S(18)), StringAlignment.Near);
                x += Ui.S(24) + Ink.Measure(g, t, Theme.Small).Width + Ui.S(20);
            }
        }
    }

    // 诊断建议:带小圆点的自动换行列表(提示=空心圆,注意=橙实心,严重=红实心);放不下时说明还有几条
    internal class AdviceBox : Control
    {
        public List<Advice> Items = new List<Advice>();
        string key = "";
        public AdviceBox() { SetStyle(Ui.Paint2, true); }
        public void SetItems(List<Advice> its)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (Advice a in its) sb.Append(a.Level).Append(a.Text).Append('\n');
            sb.Append(Theme.Dark).Append(Width).Append('x').Append(Height);
            Items = its;
            string k = sb.ToString();
            if (k != key) { key = k; Invalidate(); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g); g.Clear(Theme.Bg);
            int y = 0, w = Width - Ui.S(22), idx = 0;
            TextFormatFlags f = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            foreach (Advice a in Items)
            {
                Size sz = TextRenderer.MeasureText(g, a.Text, Theme.Base, new Size(w, 0), f);
                if (y + sz.Height > Height - Ui.S(18) && idx > 0)
                {
                    Ink.Text(g, "… 另有 " + (Items.Count - idx) + " 条(在「编辑布局」里拉高这一块可看全)", Theme.Small, Theme.Dim, new RectangleF(Ui.S(22), y, w, Ui.S(16)), StringAlignment.Near);
                    break;
                }
                float dy = y + Ui.S(5);
                if (a.Level == 0) using (Pen p = new Pen(Theme.Dim, 1.3f)) g.DrawEllipse(p, 1f, dy, Ui.S(8), Ui.S(8));
                else using (SolidBrush b = new SolidBrush(a.Level >= 2 ? Theme.Bad : Theme.Warn)) g.FillEllipse(b, 1f, dy, Ui.S(8), Ui.S(8));
                TextRenderer.DrawText(g, a.Text, Theme.Base, new Rectangle(Ui.S(22), y, w, sz.Height), a.Level >= 1 || idx == 0 ? Theme.Main : Theme.Dim, f);
                y += sz.Height + Ui.S(8);
                idx++;
            }
        }
    }

    // 列表:表头只有一条细线,选中行 = 淡底 + 左侧墨条,无斑马纹;可选地在第一列前画"液面小杯"表示占比
    internal class DarkList : ListView
    {
        public int SortCol = -1;
        public bool SortAsc;
        public Func<ListViewItem, double> ShareOf;     // 返回 0~1 的液面高度;为空则不画
        Label lblEmpty;
        // 液面小杯预渲染:每行现画一个带抗锯齿和裁剪的圆很贵(实测占进程页重绘的约 1/4),量化成 17 档、按配色和选中态缓存成小位图
        readonly Dictionary<int, Bitmap> cupCache = new Dictionary<int, Bitmap>();

        Bitmap CupBitmap(double share, bool sel)
        {
            int lvl = (int)Math.Round(Math.Max(0.0, Math.Min(1.0, share)) * 16);
            int key = lvl * 4 + (sel ? 2 : 0) + (Theme.Dark ? 1 : 0);
            Bitmap b;
            if (!cupCache.TryGetValue(key, out b))
            {
                int d = Ui.S(11);
                b = new Bitmap(d + 2, d + 2);
                using (Graphics g = Graphics.FromImage(b))
                {
                    Ui.Quality(g);
                    Color bg = sel ? Theme.Track : Theme.Bg;
                    g.Clear(bg);
                    Ink.Cup(g, new RectangleF(1f, 1f, d, d), lvl / 16.0, false, Ui.Scale, Theme.Dim, bg, Theme.Main);
                }
                cupCache[key] = b;
            }
            return b;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) foreach (Bitmap b in cupCache.Values) b.Dispose();
            base.Dispose(disposing);
        }

        public string EmptyText
        {
            get { return lblEmpty == null ? "" : lblEmpty.Text; }
            set
            {
                if (lblEmpty == null)
                {
                    lblEmpty = new Label();
                    lblEmpty.AutoSize = false; lblEmpty.TextAlign = ContentAlignment.MiddleCenter;
                    lblEmpty.BackColor = Theme.Bg; lblEmpty.ForeColor = Theme.Dim; lblEmpty.Font = Theme.Base;
                    Controls.Add(lblEmpty);
                }
                lblEmpty.Text = value;
                Sync();
            }
        }

        // 最后一列撑满剩余宽度(否则表头右侧会露出系统底色);空表时显示提示
        // 最后一列至少保留建表时给它的宽度(最多 120):前面的列已经放不下时宁可出横向滚动条,也不把它挤成 40 像素什么都看不清
        ColumnHeader lastCol; int lastMin;
        public void Sync()
        {
            if (!IsHandleCreated) return;
            if (Columns.Count >= 2)
            {
                ColumnHeader last = Columns[Columns.Count - 1];
                if (last != lastCol) { lastCol = last; lastMin = Math.Max(Ui.S(40), Math.Min(last.Width, Ui.S(120))); }
                int sum = 0;
                for (int i = 0; i < Columns.Count - 1; i++) sum += Columns[i].Width;
                int w = Math.Max(lastMin, ClientSize.Width - sum);
                if (last.Width != w) last.Width = w;
                if (!hsFixPending && sum + w <= ClientSize.Width && (Native.GetWindowLong(Handle, -16) & 0x00100000) != 0)
                {
                    hsFixPending = true;
                    BeginInvoke(new Action(FixStaleHScroll));
                }
            }
            if (lblEmpty != null)
            {
                lblEmpty.Visible = Items.Count == 0;
                lblEmpty.SetBounds(0, Ui.S(28), ClientSize.Width, Math.Max(Ui.S(30), ClientSize.Height - Ui.S(28)));
                if (lblEmpty.Visible) lblEmpty.BringToFront();
            }
        }

        // 窗口缩窄时,列表在处理自己的 WM_SIZE 时先按旧列宽显示了横向滚动条;Sync 把最后一列缩回来以后它不会自己收回
        // (日志表、快照对比表都出现过)。等这一轮消息处理完,把最后一列改窄 1 像素再改回来,让它按现在的列宽重算一次
        bool hsFixPending;
        void FixStaleHScroll()
        {
            hsFixPending = false;
            if (!IsHandleCreated || Columns.Count < 2 || (Native.GetWindowLong(Handle, -16) & 0x00100000) == 0) return;
            int sum = 0;
            foreach (ColumnHeader h in Columns) sum += h.Width;
            if (sum > ClientSize.Width) return;
            ColumnHeader last = Columns[Columns.Count - 1];
            int w = last.Width;
            last.Width = w - 1; last.Width = w;
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Sync(); }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Sync(); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x14)   // WM_ERASEBKGND:自己铺底色
            {
                using (Graphics g = Graphics.FromHdc(m.WParam)) g.Clear(Theme.Bg);
                m.Result = (IntPtr)1;
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == 0x0F && IsHandleCreated) CoverBlank();   // WM_PAINT 之后:系统会在最后一行下面的空白区画列分隔线,盖掉
        }

        void CoverBlank()
        {
            try
            {
                int top = Ui.S(27);
                if (Items.Count > 0)
                {
                    ListViewItem last = Items[Items.Count - 1];
                    top = Math.Max(top, last.GetBounds(ItemBoundsPortion.Entire).Bottom);
                }
                if (top >= ClientSize.Height) return;
                using (Graphics g = Graphics.FromHwnd(Handle))
                using (SolidBrush b = new SolidBrush(Theme.Bg))
                    g.FillRectangle(b, 0, top, ClientSize.Width, ClientSize.Height - top);
            }
            catch { }
        }

        public DarkList()
        {
            View = View.Details; FullRowSelect = true; HideSelection = false; MultiSelect = false; OwnerDraw = true;
            BorderStyle = BorderStyle.None; BackColor = Theme.Bg; ForeColor = Theme.Main; Font = Theme.Base;
            DoubleBuffered = true;
            SmallImageList = new ImageList { ImageSize = new Size(1, Ui.S(26)) };
            Ui.ScrollTheme(this);
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            Graphics g = e.Graphics;
            using (SolidBrush b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, e.Bounds);
            using (Pen p = new Pen(Theme.Border)) g.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            bool right = e.Header.TextAlign == HorizontalAlignment.Right;
            string t = e.Header.Text;
            if (e.ColumnIndex == SortCol) t += SortAsc ? " ▲" : " ▼";
            Rectangle tr = Rectangle.Inflate(e.Bounds, -Ui.S(6), 0);
            if (e.ColumnIndex == 0 && ShareOf != null) { tr.X += Ui.S(22); tr.Width -= Ui.S(22); }
            TextRenderer.DrawText(g, t, Theme.Small, tr, e.ColumnIndex == SortCol ? Theme.Main : Theme.Dim,
                (right ? TextFormatFlags.Right : TextFormatFlags.Left) | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e) { }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            Graphics g = e.Graphics;
            bool sel = e.Item.Selected;
            using (SolidBrush b = new SolidBrush(sel ? Theme.Track : Theme.Bg)) g.FillRectangle(b, e.Bounds);
            Rectangle tr = Rectangle.Inflate(e.Bounds, -Ui.S(6), 0);
            if (e.ColumnIndex == 0)
            {
                if (sel) using (SolidBrush b = new SolidBrush(Theme.Main)) g.FillRectangle(b, e.Bounds.X, e.Bounds.Y + 2, Ui.S(3), e.Bounds.Height - 4);
                if (ShareOf != null)
                {
                    Bitmap cb = CupBitmap(ShareOf(e.Item), sel);
                    g.DrawImageUnscaled(cb, e.Bounds.X + Ui.S(9) - 1, e.Bounds.Y + (e.Bounds.Height - cb.Height) / 2);
                    tr.X += Ui.S(22); tr.Width -= Ui.S(22);
                }
            }
            bool right = Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right;
            TextRenderer.DrawText(g, e.SubItem.Text, Theme.Base, tr, e.SubItem.ForeColor,
                (right ? TextFormatFlags.Right : TextFormatFlags.Left) | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        public static void SetCell(ListViewItem it, int col, string text, Color c)
        {
            while (it.SubItems.Count <= col) it.SubItems.Add(new ListViewItem.ListViewSubItem(it, "", Theme.Main, Color.Transparent, Theme.Base));
            ListViewItem.ListViewSubItem s = it.SubItems[col];
            if (s.Text != text) s.Text = text;
            if (s.ForeColor != c) s.ForeColor = c;
        }
    }
}
