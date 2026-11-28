using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Promus
{
    // Dark menu renderer: shared by the drop-down popup menu and the tray menu
    internal sealed class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Panel2; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Panel2; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Panel2; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Panel2; } }
        public override Color MenuBorder { get { return Theme.Line; } }
        public override Color MenuItemBorder { get { return Theme.AccentDim; } }
        public override Color MenuItemSelected { get { return Theme.AccentDim; } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.AccentDim; } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.AccentDim; } }
        public override Color SeparatorDark { get { return Theme.Line; } }
        public override Color SeparatorLight { get { return Theme.Line; } }
        public override Color CheckBackground { get { return Theme.AccentDim; } }
        public override Color CheckSelectedBackground { get { return Theme.AccentDim; } }
    }

    internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            Rectangle r = new Rectangle(Point.Empty, e.Item.Size);
            using (SolidBrush b = new SolidBrush(e.Item.Selected && e.Item.Enabled ? Theme.AccentDim : Theme.Panel2)) e.Graphics.FillRectangle(b, r);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (Pen p = new Pen(Theme.Line)) e.Graphics.DrawRectangle(p, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = e.ImageRectangle;
            using (Pen p = new Pen(Theme.Accent, 2f))
                g.DrawLines(p, new Point[] { new Point(r.Left + 3, r.Top + r.Height / 2), new Point(r.Left + r.Width / 2 - 1, r.Bottom - 4), new Point(r.Right - 3, r.Top + 4) });
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (Pen p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, Ui.S(8), y, e.Item.Width - Ui.S(8), y);
        }
    }

    // Owner-drawn drop-down: a click pops up a dark menu. Its interface matches the commonly used part of ComboBox (SelectedIndex / SelectedIndexChanged)
    internal class DarkCombo : Control
    {
        readonly string[] items;
        int sel = -1;
        bool hover, open;
        public event EventHandler SelectedIndexChanged;

        public DarkCombo(string[] its, int width)
        {
            items = its;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            TabStop = true; Cursor = Cursors.Hand; Font = Theme.Base;
            BackColor = Theme.Panel2; ForeColor = Theme.Text;
            Size = new Size(width, Ui.S(26));
            if (items.Length > 0) sel = 0;
        }

        public int SelectedIndex
        {
            get { return sel; }
            set
            {
                int v = Math.Max(-1, Math.Min(items.Length - 1, value));
                if (v == sel) return;
                sel = v; Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) ShowMenu(); base.OnMouseDown(e); }

        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Down) SelectedIndex = sel + 1;
            else if (e.KeyCode == Keys.Up) SelectedIndex = sel - 1;
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) ShowMenu();
            base.OnKeyDown(e);
        }

        void ShowMenu()
        {
            if (!Enabled || items.Length == 0) return;
            ContextMenuStrip m = new ContextMenuStrip();
            m.Renderer = new DarkMenuRenderer();
            m.BackColor = Theme.Panel2; m.ForeColor = Theme.Text; m.Font = Font; m.ShowImageMargin = false;
            m.MinimumSize = new Size(Width, 0);
            for (int i = 0; i < items.Length; i++)
            {
                int idx = i;
                ToolStripMenuItem it = new ToolStripMenuItem(items[i]);
                it.Padding = new Padding(Ui.S(4), Ui.S(3), Ui.S(4), Ui.S(3));
                it.Checked = i == sel; it.CheckOnClick = false;
                it.Click += delegate { SelectedIndex = idx; };
                m.Items.Add(it);
            }
            m.Closed += delegate { open = false; Invalidate(); BeginInvoke(new Action(m.Dispose)); };   // release it after the click event has been handled
            open = true; Invalidate();
            m.Show(this, new Point(0, Height));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color fill = Enabled ? (hover || open ? Theme.Hover : Theme.Bg) : Theme.Bg;
            Color border = !Enabled ? Theme.Track : (Focused || hover || open ? Theme.Main : Theme.Border);
            using (GraphicsPath p = Ui.Round(r, Ui.S(4)))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                using (Pen pen = new Pen(border)) g.DrawPath(pen, p);
            }
            string t = sel >= 0 ? items[sel] : "";
            TextRenderer.DrawText(g, t, Font, new Rectangle(Ui.S(9), 0, Width - Ui.S(28), Height), Enabled ? Theme.Text : Theme.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            int cx = Width - Ui.S(13), cy = Height / 2;
            using (SolidBrush b = new SolidBrush(Enabled ? Theme.Dim : Theme.Border))
                g.FillPolygon(b, new Point[] { new Point(cx - Ui.S(4), cy - Ui.S(2)), new Point(cx + Ui.S(4), cy - Ui.S(2)), new Point(cx, cy + Ui.S(3)) });
        }
    }
}
