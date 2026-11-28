using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Promus
{
    // One Overview block: a standalone card (Section) with a name and a min/default height; it can be shown or hidden, dragged to a new position, and resized from the bottom-right corner
    internal sealed class BlockSpec
    {
        public string Id, Name;
        public Control Ctl;
        public int Min, Pref;           // Min / default height in base units (96 DPI)
        public bool Flex;               // When it is last in a column, whether it stretches down to line up with the other columns
        public double Weight = 1;
        public BlockSpec(string id, string name, Control ctl, int min, int pref, bool flex, double weight)
        { Id = id; Name = name; Ctl = ctl; Min = min; Pref = pref; Flex = flex; Weight = weight; }
    }

    // Layout result (pixels, content coordinates: without the scroll offset)
    internal struct BlockPlan
    {
        public int Col, Span, X, Y, W, H;
    }

    // Host for the Overview blocks.
    // Layout: in the user's order, each block goes into the columns "where it sits highest" (spanning 1–4 columns); the stretchable block at the bottom of each column stretches down to line up with the longest column.
    // Changing the layout: click "Edit layout" or long-press any card for about half a second — this lays a "drag layer" over the cards (it paints snapshots of the cards),
    // and dragging / resizing / hiding all happen on that layer; the real cards are laid out in the new arrangement only on release (not re-laying out the real cards during the drag keeps it smooth and saves CPU).
    internal class BlockHost : Panel
    {
        public readonly List<BlockSpec> Specs = new List<BlockSpec>();
        public event Action Changed;                // Which blocks are shown / their order / sizes changed
        public event Action EditChanged;            // Entered or left layout editing
        bool inLayout;
        string lastSig = "";
        int lastContentH;
        BlockOverlay overlay;
        string[] allIds = new string[0];

        public int ContentHeight { get { return lastContentH; } }
        public int ColumnCount;                     // How many columns the latest layout used
        public int Gap { get { return Ui.S(12); } }
        public bool EditMode { get { return overlay != null && !overlay.Quick; } }
        public bool Arranging { get { return overlay != null; } }      // Editing the layout, or in a long-press drag
        public BlockOverlay Overlay { get { return overlay; } }
        public const int LongPressMs = 480;

        public BlockHost()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Theme.Bg;
            // Vertical scrolling only: turn off the horizontal scroll bar first, then enable auto-scroll (the old WinForms trick)
            AutoScroll = false; HorizontalScroll.Enabled = false; HorizontalScroll.Visible = false; HorizontalScroll.Maximum = 0;
            AutoScroll = true;
            Ui.ScrollTheme(this);
            MouseUp += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Right) ShowMenu(PointToScreen(e.Location)); };
            Scroll += delegate { if (overlay != null) overlay.Invalidate(); };
        }

        public void Add(BlockSpec s)
        {
            Specs.Add(s); Controls.Add(s.Ctl);
            List<string> ids = new List<string>(allIds); ids.Add(s.Id); allIds = ids.ToArray();
            s.Ctl.MouseUp += delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Right && overlay == null) ShowMenu(((Control)o).PointToScreen(e.Location)); };
            WireWheel(s.Ctl);
            WirePress(s.Ctl, s);
        }

        public BlockSpec Find(string id)
        {
            foreach (BlockSpec s in Specs) if (string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }

        public static bool IsShown(string id) { return !Config.Cur.OvHideSet.Contains(id); }

        // All blocks in the user's order (including hidden ones)
        public List<string> Order() { return Config.Ordered(Config.Cur.OvOrderText, allIds); }

        void WireWheel(Control c)
        {
            c.MouseWheel += delegate(object s, MouseEventArgs e) { ScrollBy(e.Delta); };
            foreach (Control ch in c.Controls) WireWheel(ch);
        }

        protected override void OnMouseWheel(MouseEventArgs e) { ScrollBy(e.Delta); }

        public int ScrollY { get { return -AutoScrollPosition.Y; } }
        public void ScrollTo(int y)
        {
            int max = Math.Max(0, lastContentH - ClientSize.Height);
            AutoScrollPosition = new Point(0, Math.Max(0, Math.Min(max, y)));
            if (overlay != null) overlay.Invalidate();
        }
        public void ScrollBy(int delta)
        {
            if (!VerticalScroll.Visible) return;
            ScrollTo(ScrollY - delta / 120 * Ui.S(70));
        }

        // ---------------------------------------------------------------- Layout (pure function; the self-test tests it directly)
        // Width (pixels at scale 100%) → column count
        public static int ColumnsFor(double widthAt100)
        {
            return widthAt100 >= 1900 ? 4 : (widthAt100 >= 1420 ? 3 : (widthAt100 >= 860 ? 2 : 1));
        }

        // spans = how many columns each block spans; heights = each block's height (pixels); grow = whether it may stretch down when it is last in a column. Returns each block's position and size (content coordinates)
        public static BlockPlan[] Plan(int[] spans, int[] heights, bool[] grow, int width, int viewH, int gap, int cols, out int contentH)
        {
            int n = heights.Length;
            BlockPlan[] res = new BlockPlan[n];
            contentH = Math.Max(0, viewH);
            if (n == 0) return res;
            cols = Math.Max(1, Math.Min(cols, n));
            int colW = Math.Max(10, (width - gap * (cols - 1)) / cols);
            int[] colH = new int[cols];              // The y where the next block can go in each column
            int[] last = new int[cols];              // Which block is at the bottom of each column
            for (int c = 0; c < cols; c++) last[c] = -1;
            for (int i = 0; i < n; i++)
            {
                int s = Math.Max(1, Math.Min(cols, spans[i]));
                int best = 0, bestTop = int.MaxValue;
                for (int c0 = 0; c0 + s <= cols; c0++)
                {
                    int top = 0; for (int c = c0; c < c0 + s; c++) top = Math.Max(top, colH[c]);
                    if (top < bestTop) { bestTop = top; best = c0; }
                }
                res[i].Col = best; res[i].Span = s;
                res[i].X = best * (colW + gap); res[i].W = s * colW + (s - 1) * gap;
                res[i].Y = bestTop; res[i].H = Math.Max(1, heights[i]);
                for (int c = best; c < best + s; c++) { colH[c] = bestTop + res[i].H + gap; last[c] = i; }
            }
            int bottom = 0; for (int c = 0; c < cols; c++) bottom = Math.Max(bottom, colH[c] - gap);
            contentH = Math.Max(viewH, bottom);
            // Stretch the stretchable blocks down to fill the gap below them: if there is another block below (e.g. a card spanning several columns that sits lower), stretch down to just above it;
            // if there is nothing below, stretch to the longest column / the window bottom
            for (int i = 0; i < n; i++)
            {
                if (!grow[i]) continue;
                int floor = contentH + gap, myBottom = res[i].Y + res[i].H;
                for (int j = 0; j < n; j++)
                {
                    if (j == i || res[j].Y < myBottom) continue;
                    bool overlapCols = res[j].Col < res[i].Col + res[i].Span && res[i].Col < res[j].Col + res[j].Span;
                    if (overlapCols && res[j].Y < floor) floor = res[j].Y;
                }
                res[i].H = Math.Max(res[i].H, floor - gap - res[i].Y);
            }
            return res;
        }

        // Lay out once in the given order (shown blocks only); when ovId is not null, replace its size with ovSpan/ovH (pixels) (the preview while resizing)
        public BlockPlan[] PlanFor(List<string> shown, string ovId, int ovSpan, int ovH, bool ovFixed, int width, int viewH, out int contentH, out int cols, out int colW)
        {
            int n = shown.Count;
            int[] spans = new int[n], hs = new int[n]; bool[] grow = new bool[n];
            for (int i = 0; i < n; i++)
            {
                BlockSpec sp = Find(shown[i]);
                int span, h; Config.Cur.OvSize(sp.Id, out span, out h);
                bool fixedH = h > 0;
                int px = fixedH ? Ui.S(Math.Max(h, sp.Min)) : Ui.S(sp.Pref);
                if (ovId != null && string.Equals(ovId, sp.Id, StringComparison.OrdinalIgnoreCase)) { span = ovSpan; px = ovH; fixedH = fixedH || ovFixed; }
                spans[i] = span; hs[i] = px; grow[i] = sp.Flex && !fixedH;
            }
            cols = ColumnsFor(width / Ui.Scale);
            int effCols = Math.Max(1, Math.Min(cols, n));
            colW = Math.Max(10, (width - Gap * (effCols - 1)) / effCols);
            cols = effCols;
            return Plan(spans, hs, grow, width, viewH, Gap, effCols, out contentH);
        }

        public List<string> ShownOrder()
        {
            List<string> r = new List<string>();
            foreach (string id in Order()) if (IsShown(id)) r.Add(id);
            return r;
        }

        public void Relayout()
        {
            if (inLayout) return;
            int W = ClientSize.Width, H = ClientSize.Height;
            if (W < 50 || H < 50) return;
            List<string> shown = ShownOrder();
            foreach (BlockSpec s in Specs)
            {
                bool on = IsShown(s.Id);
                if (s.Ctl.Visible != on) s.Ctl.Visible = on;
            }
            string sg = W + "x" + H + ":" + AutoScrollPosition.Y + ":" + string.Join(",", shown.ToArray()) + ":" + Config.Cur.OvSizeText;
            if (sg == lastSig) return;
            inLayout = true;
            try
            {
                int contentH, cols, colW;
                BlockPlan[] plan = PlanFor(shown, null, 0, 0, false, W, H, out contentH, out cols, out colW);
                // A vertical scroll bar is needed but not shown yet: first lay out at the width "minus the scroll bar", so cards aren't wider than the visible area and no horizontal scroll bar appears
                if (contentH > H && !VerticalScroll.Visible)
                {
                    W -= SystemInformation.VerticalScrollBarWidth;
                    plan = PlanFor(shown, null, 0, 0, false, W, H, out contentH, out cols, out colW);
                }
                ColumnCount = shown.Count == 0 ? 0 : cols;
                SuspendLayout();
                int oy = AutoScrollPosition.Y;
                for (int i = 0; i < shown.Count; i++) Find(shown[i]).Ctl.SetBounds(plan[i].X, plan[i].Y + oy, plan[i].W, plan[i].H);
                AutoScrollMinSize = new Size(1, contentH > H ? contentH : 0);
                lastContentH = contentH;
                ResumeLayout(false);
                lastSig = sg;
            }
            finally { inLayout = false; }
            if (overlay != null) overlay.SyncBounds();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e); lastSig = ""; Relayout();
            if (overlay != null) { overlay.SyncBounds(); overlay.Retarget(true); }
        }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) { lastSig = ""; Relayout(); } else EndArrange(); }

        // Called after which blocks are shown / their order / sizes were changed from outside
        public void Refresh2() { lastSig = ""; Relayout(); if (Changed != null) Changed(); }

        // ---------------------------------------------------------------- Edit layout / long-press drag
        public void BeginEdit()
        {
            if (overlay != null && overlay.Quick) overlay.Finish();
            if (overlay != null) return;
            OpenOverlay(false);
            if (EditChanged != null) EditChanged();
        }

        public void EndEdit() { EndArrange(); }

        void EndArrange()
        {
            if (overlay == null) return;
            BlockOverlay o = overlay; overlay = null;
            o.Finish();                              // Drop a card that is still being dragged / resized at its current position
            if (EditChanged != null) EditChanged();
        }

        // Called back when the drag layer closes (it closes automatically on release after a long-press drag)
        internal void OverlayClosed(BlockOverlay o) { if (overlay == o) { overlay = null; if (EditChanged != null) EditChanged(); } }

        void OpenOverlay(bool quick)
        {
            if (Parent == null) return;
            Relayout();
            overlay = new BlockOverlay(this, quick);
            Parent.Controls.Add(overlay);
            overlay.SyncBounds();
            overlay.BringToFront();
            overlay.Open();
        }

        // Committed by the drag layer: a new order / a block's new size
        internal void ApplyArrange(List<string> order, string sizeId, int span, int hBase)
        {
            Config.Cur.SetOvOrder(order);
            if (sizeId != null) Config.Cur.SetOvSize(sizeId, span, hBase);
            Config.Cur.Save();
            Refresh2();
        }

        internal void ApplyHidden(string id, bool hide)
        {
            Config.Cur.SetOvHidden(id, hide); Config.Cur.Save();
            Refresh2();
        }

        // ---- Long press: hold still on any card (including its charts and lists) for about half a second to pick the card up and drag it ----
        BlockSpec pressSpec; Point pressPt; System.Windows.Forms.Timer pressTimer;

        void WirePress(Control c, BlockSpec s)
        {
            c.MouseDown += delegate(object o, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || overlay != null) return;
                pressSpec = s; pressPt = Cursor.Position;
                if (pressTimer == null)
                {
                    pressTimer = new System.Windows.Forms.Timer(); pressTimer.Interval = LongPressMs;
                    pressTimer.Tick += delegate { pressTimer.Stop(); LongPressFired(); };
                }
                pressTimer.Stop(); pressTimer.Start();
            };
            c.MouseMove += delegate
            {
                if (pressSpec == null) return;
                Point p = Cursor.Position;
                if (Math.Abs(p.X - pressPt.X) > Ui.S(6) || Math.Abs(p.Y - pressPt.Y) > Ui.S(6)) CancelPress();
            };
            c.MouseUp += delegate { CancelPress(); };
            c.MouseCaptureChanged += delegate { if (pressSpec != null && Control.MouseButtons != MouseButtons.Left) CancelPress(); };
            foreach (Control ch in c.Controls) WirePress(ch, s);
        }

        void CancelPress() { pressSpec = null; if (pressTimer != null) pressTimer.Stop(); }

        void LongPressFired()
        {
            BlockSpec s = pressSpec; pressSpec = null;
            if (s == null || overlay != null || Control.MouseButtons != MouseButtons.Left) return;
            BeginQuickDrag(s.Id, Cursor.Position);
        }

        // Long press fired (the self-test also calls it directly): lay the drag layer over the cards and pick up this card; the drag layer closes automatically on release
        public bool BeginQuickDrag(string id, Point screenPt)
        {
            if (overlay != null || !IsShown(id) || Find(id) == null) return false;
            OpenOverlay(true);
            if (overlay == null) return false;
            overlay.StartDrag(id, overlay.PointToClient(screenPt));
            overlay.Capture = true;              // Mouse still down: move the capture from the control inside the card to the drag layer, which handles the following moves and the release
            return true;
        }

        // ---------------------------------------------------------------- Context menu
        public void ShowMenu(Point screenPt)
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new DarkMenuRenderer();
            menu.BackColor = Theme.Track; menu.ForeColor = Theme.Main; menu.Font = Theme.Base;
            ToolStripMenuItem ed = new ToolStripMenuItem("Edit layout (drag to move · drag bottom-right corner to resize)");
            ed.Click += delegate { BeginEdit(); };
            menu.Items.Add(ed);
            menu.Items.Add(new ToolStripSeparator());
            ToolStripLabel hd = new ToolStripLabel("Blocks to show"); hd.ForeColor = Theme.Dim; hd.Font = Theme.Small;
            menu.Items.Add(hd);
            foreach (string id in Order())
            {
                BlockSpec sp = Find(id);
                ToolStripMenuItem it = new ToolStripMenuItem(sp.Name.Replace("&", "&&")); it.Checked = IsShown(sp.Id);
                it.Click += delegate { ApplyHidden(sp.Id, IsShown(sp.Id)); };
                menu.Items.Add(it);
            }
            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem all = new ToolStripMenuItem("Show all"); all.Click += delegate { Config.Cur.OvHideText = ""; Config.Cur.RebuildSets(); Config.Cur.Save(); Refresh2(); };
            menu.Items.Add(all);
            menu.Closed += delegate { BeginInvoke(new Action(menu.Dispose)); };
            menu.Show(screenPt);
        }

        // "Add block" while editing the layout: lists the hidden blocks; clicking one puts it back in its original position
        public void ShowAddMenu(Control anchor)
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new DarkMenuRenderer();
            menu.BackColor = Theme.Track; menu.ForeColor = Theme.Main; menu.Font = Theme.Base;
            int n = 0;
            foreach (string id in Order())
            {
                if (IsShown(id)) continue;
                BlockSpec sp = Find(id);
                ToolStripMenuItem it = new ToolStripMenuItem(sp.Name.Replace("&", "&&"));
                it.Click += delegate { AddBack(sp.Id); };
                menu.Items.Add(it); n++;
            }
            if (n == 0) { ToolStripLabel none = new ToolStripLabel("All blocks are shown"); none.ForeColor = Theme.Dim; menu.Items.Add(none); }
            menu.Closed += delegate { BeginInvoke(new Action(menu.Dispose)); };
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        public void AddBack(string id)
        {
            ApplyHidden(id, false);
            if (overlay != null) overlay.Reload();
        }
    }

    // Drag layer: lies over the block host and paints snapshots of the cards; while editing the layout each card has an × and a resize handle at the bottom right
    internal sealed class BlockOverlay : Control
    {
        readonly BlockHost host;
        public readonly bool Quick;                 // Long-press drag (closes on release) / layout editing (closes only on "Done")
        readonly Dictionary<string, Bitmap> snaps = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, RectangleF> cur = new Dictionary<string, RectangleF>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, Rectangle> tgt = new Dictionary<string, Rectangle>(StringComparer.OrdinalIgnoreCase);
        List<string> order;                          // The working full order (including hidden ones)
        int cols = 1, colW = 100, contentH;
        // Dragging
        string dragId; Point grab; Point ghost;      // ghost = top-left corner of the picked-up card (content coordinates)
        // Resizing
        string rsId; Rectangle rsStart; Point rsMouse; int rsSpan, rsH; bool rsHChanged;
        // Hover
        string hovId; int hovPart;                   // 1 the card itself 2 × 3 resize handle
        System.Windows.Forms.Timer anim, autoScroll, refresh;
        int scrollDir;
        bool closed;

        public string DragId { get { return dragId; } }
        public string ResizeId { get { return rsId; } }
        public List<string> WorkingOrder { get { return new List<string>(order); } }
        public int Columns { get { return cols; } }

        public BlockOverlay(BlockHost h, bool quick)
        {
            host = h; Quick = quick;
            SetStyle(Ui.Paint2 | ControlStyles.Selectable, true);
            BackColor = Theme.Bg; TabStop = true;
            order = host.Order();
            anim = new System.Windows.Forms.Timer(); anim.Interval = 15; anim.Tick += delegate { StepAnim(); };
            autoScroll = new System.Windows.Forms.Timer(); autoScroll.Interval = 30; autoScroll.Tick += delegate { AutoScrollTick(); };
            if (!quick)
            {
                refresh = new System.Windows.Forms.Timer(); refresh.Interval = 2000;
                refresh.Tick += delegate { if (dragId == null && rsId == null) { TakeSnaps(); Invalidate(); } };
            }
        }

        public void SyncBounds()
        {
            if (closed || Parent == null) return;
            Rectangle hb = host.Bounds;
            SetBounds(hb.X, hb.Y, host.ClientSize.Width, host.ClientSize.Height);
        }

        public void Open()
        {
            TakeSnaps();
            cur.Clear();
            foreach (BlockSpec s in host.Specs)
                if (s.Ctl.Visible) cur[s.Id] = new RectangleF(s.Ctl.Left, s.Ctl.Top + host.ScrollY, s.Ctl.Width, s.Ctl.Height);
            Retarget(false);
            foreach (KeyValuePair<string, Rectangle> kv in tgt) if (!cur.ContainsKey(kv.Key)) cur[kv.Key] = kv.Value;
            if (refresh != null) refresh.Start();
            Focus();
            Invalidate();
        }

        // The shown blocks changed (added back / hidden): re-snapshot and re-lay out
        public void Reload()
        {
            order = host.Order();
            TakeSnaps();
            Retarget(true);
            foreach (KeyValuePair<string, Rectangle> kv in tgt) if (!cur.ContainsKey(kv.Key)) cur[kv.Key] = kv.Value;
            Invalidate();
        }

        void TakeSnaps()
        {
            foreach (BlockSpec s in host.Specs)
            {
                if (!s.Ctl.Visible || s.Ctl.Width < 4 || s.Ctl.Height < 4) continue;
                Bitmap old;
                if (snaps.TryGetValue(s.Id, out old) && old.Width == s.Ctl.Width && old.Height == s.Ctl.Height && (dragId == s.Id || rsId == s.Id)) continue;
                try
                {
                    Bitmap b = new Bitmap(s.Ctl.Width, s.Ctl.Height, PixelFormat.Format32bppPArgb);
                    s.Ctl.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                    if (old != null) old.Dispose();
                    snaps[s.Id] = b;
                }
                catch { }
            }
        }

        List<string> ShownOf(List<string> ord)
        {
            List<string> r = new List<string>();
            foreach (string id in ord) if (BlockHost.IsShown(id)) r.Add(id);
            return r;
        }

        // Recompute where each card goes from the working order (and the resize preview)
        public void Retarget(bool animate)
        {
            List<string> shown = ShownOf(order);
            int ch, cc, cw;
            BlockPlan[] plan = host.PlanFor(shown, rsId, rsSpan, rsH, rsHChanged, Math.Max(50, Width), Math.Max(50, Height), out ch, out cc, out cw);
            Dictionary<string, Rectangle> t = new Dictionary<string, Rectangle>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < shown.Count; i++) t[shown[i]] = new Rectangle(plan[i].X, plan[i].Y, plan[i].W, plan[i].H);
            tgt = t; cols = cc; colW = cw; contentH = ch;
            if (!animate) { cur.Clear(); foreach (KeyValuePair<string, Rectangle> kv in tgt) cur[kv.Key] = kv.Value; }
            else if (!anim.Enabled) anim.Start();
            Invalidate();
        }

        void StepAnim()
        {
            bool moving = false;
            List<string> keys = new List<string>(tgt.Keys);
            foreach (string id in keys)
            {
                Rectangle t = tgt[id];
                RectangleF c;
                if (!cur.TryGetValue(id, out c)) { cur[id] = t; continue; }
                float k = 0.35f;
                RectangleF n = new RectangleF(c.X + (t.X - c.X) * k, c.Y + (t.Y - c.Y) * k, c.Width + (t.Width - c.Width) * k, c.Height + (t.Height - c.Height) * k);
                if (Math.Abs(n.X - t.X) < 0.6f && Math.Abs(n.Y - t.Y) < 0.6f && Math.Abs(n.Width - t.Width) < 0.6f && Math.Abs(n.Height - t.Height) < 0.6f) n = t;
                else moving = true;
                cur[id] = n;
            }
            if (!moving) anim.Stop();
            Invalidate();
        }

        // ---------------------------------------------------------------- Coordinates
        int Sy { get { return host.ScrollY; } }
        Point ToContent(Point client) { return new Point(client.X, client.Y + Sy); }

        RectangleF DrawRect(string id)
        {
            RectangleF r;
            if (!cur.TryGetValue(id, out r)) { Rectangle t; if (tgt.TryGetValue(id, out t)) r = t; }
            return new RectangleF(r.X, r.Y - Sy, r.Width, r.Height);
        }

        Rectangle CloseRect(RectangleF r) { int d = Ui.S(22); return new Rectangle((int)r.Right - d - Ui.S(6), (int)r.Top + Ui.S(6), d, d); }
        Rectangle GripRect(RectangleF r) { int d = Ui.S(22); return new Rectangle((int)r.Right - d, (int)r.Bottom - d, d, d); }

        // Which part of which card is under the mouse
        string HitCard(Point client, out int part)
        {
            part = 0;
            List<string> shown = ShownOf(order);
            for (int i = shown.Count - 1; i >= 0; i--)
            {
                string id = shown[i];
                RectangleF r = DrawRect(id);
                if (!r.Contains(client)) continue;
                if (!Quick && CloseRect(r).Contains(client)) part = 2;
                else if (!Quick && GripRect(r).Contains(client)) part = 3;
                else part = 1;
                return id;
            }
            return null;
        }

        // ---------------------------------------------------------------- Dragging
        public void StartDrag(string id, Point client)
        {
            if (!tgt.ContainsKey(id)) return;
            dragId = id;
            RectangleF r = DrawRect(id);
            grab = new Point(client.X - (int)r.X, client.Y - (int)r.Y);
            ghost = new Point((int)r.X, (int)r.Y + Sy);
            Cursor = Cursors.SizeAll;
            Invalidate();
        }

        // Where the picked-up card lands if put at position i (counted among the "shown blocks"): the position closest to where it is held is the drop point
        public int BestIndex(string id, Point ghostContent)
        {
            List<string> shown = ShownOf(order);
            shown.Remove(id);
            int best = -1; double bestD = double.MaxValue, curD = double.MaxValue;
            List<string> now = ShownOf(order);
            int curIdx = now.IndexOf(id);
            for (int i = 0; i <= shown.Count; i++)
            {
                List<string> trial = new List<string>(shown); trial.Insert(i, id);
                int ch, cc, cw;
                BlockPlan[] p = host.PlanFor(trial, null, 0, 0, false, Math.Max(50, Width), Math.Max(50, Height), out ch, out cc, out cw);
                BlockPlan me = p[i];
                double dx = me.X - ghostContent.X, dy = me.Y - ghostContent.Y;
                double d = dx * dx + dy * dy;
                if (d < bestD) { bestD = d; best = i; }
                if (i == curIdx) curD = d;
            }
            // Hysteresis: switch only if the new position is clearly closer than the current one, so it doesn't flip between two positions
            if (best != curIdx && curIdx >= 0 && Math.Sqrt(curD) - Math.Sqrt(bestD) < Ui.S(10)) return curIdx;
            return best;
        }

        // Move id to position idx among the "shown blocks" (hidden blocks keep their places in the full order)
        void MoveTo(string id, int idx)
        {
            List<string> shown = ShownOf(order);
            shown.Remove(id);
            order.Remove(id);
            if (idx >= shown.Count)
            {
                int at = shown.Count == 0 ? order.Count : order.IndexOf(shown[shown.Count - 1]) + 1;
                order.Insert(at, id);
            }
            else order.Insert(order.IndexOf(shown[idx]), id);
        }

        public void DragTo(Point client)
        {
            if (dragId == null) return;
            ghost = new Point(client.X - grab.X, client.Y - grab.Y + Sy);
            int idx = BestIndex(dragId, ghost);
            List<string> now = ShownOf(order);
            if (idx >= 0 && idx != now.IndexOf(dragId)) { MoveTo(dragId, idx); Retarget(true); }
            scrollDir = client.Y < Ui.S(36) ? -1 : (client.Y > Height - Ui.S(36) ? 1 : 0);
            if (scrollDir != 0 && !autoScroll.Enabled) autoScroll.Start();
            Invalidate();
        }

        void AutoScrollTick()
        {
            if (dragId == null || scrollDir == 0) { autoScroll.Stop(); return; }
            int before = Sy;
            host.ScrollTo(Sy + scrollDir * Ui.S(14));
            if (Sy != before) DragTo(PointToClient(Cursor.Position));
            else autoScroll.Stop();
        }

        public void Drop()
        {
            if (dragId == null) return;
            dragId = null; autoScroll.Stop();
            Cursor = Cursors.Default;
            host.ApplyArrange(order, null, 0, 0);
            if (Quick) { Finish(); return; }
            TakeSnaps(); Retarget(true);
        }

        // ---------------------------------------------------------------- Resizing
        public void StartResize(string id, Point client)
        {
            Rectangle t;
            if (!tgt.TryGetValue(id, out t)) return;
            rsId = id; rsStart = t; rsMouse = ToContent(client);
            int sp, h; Config.Cur.OvSize(id, out sp, out h);
            rsSpan = Math.Max(1, Math.Min(cols, (int)Math.Round((t.Width + host.Gap) / (double)(colW + host.Gap))));
            rsH = t.Height; rsHChanged = h > 0;
            Cursor = Cursors.SizeNWSE;
        }

        public void ResizeTo(Point client)
        {
            if (rsId == null) return;
            Point p = ToContent(client);
            int dx = p.X - rsMouse.X, dy = p.Y - rsMouse.Y;
            BlockSpec sp = host.Find(rsId);
            int newW = rsStart.Width + dx;
            int span = Math.Max(1, Math.Min(cols, (int)Math.Round((newW + host.Gap) / (double)(colW + host.Gap))));
            int step = Ui.S(10);
            int newH = Math.Max(Ui.S(sp.Min), Math.Min(Ui.S(1600), rsStart.Height + dy));
            newH = (int)Math.Round(newH / (double)step) * step;
            if (Math.Abs(dy) > Ui.S(4)) rsHChanged = true;
            if (span != rsSpan || newH != rsH) { rsSpan = span; rsH = newH; Retarget(true); }
        }

        public void EndResize()
        {
            if (rsId == null) return;
            string id = rsId; rsId = null;
            Cursor = Cursors.Default;
            int sp0, h0; Config.Cur.OvSize(id, out sp0, out h0);
            int hBase = rsHChanged ? (int)Math.Round(rsH / Ui.Scale) : h0;
            host.ApplyArrange(order, id, rsSpan, hBase);
            TakeSnaps(); Retarget(true);
        }

        public void HideCard(string id)
        {
            host.ApplyHidden(id, true);
            Bitmap b; if (snaps.TryGetValue(id, out b)) { b.Dispose(); snaps.Remove(id); }
            cur.Remove(id);
            Retarget(true);
        }

        // ---------------------------------------------------------------- Mouse / keyboard
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left || dragId != null || rsId != null) return;
            int part; string id = HitCard(e.Location, out part);
            if (id == null) return;
            if (part == 2) { HideCard(id); return; }
            Capture = true;
            if (part == 3) StartResize(id, e.Location); else StartDrag(id, e.Location);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragId != null) { DragTo(e.Location); return; }
            if (rsId != null) { ResizeTo(e.Location); return; }
            int part; string id = HitCard(e.Location, out part);
            if (id != hovId || part != hovPart) { hovId = id; hovPart = part; Invalidate(); }
            Cursor = id == null ? Cursors.Default : (part == 2 ? Cursors.Hand : (part == 3 ? Cursors.SizeNWSE : Cursors.SizeAll));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragId != null) { DragTo(e.Location); Drop(); }
            else if (rsId != null) EndResize();
            if (!closed) Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture || closed) return;
            if (dragId != null) Drop();            // The capture was taken away (popup, Alt+Tab): drop at the current position
            else if (rsId != null) EndResize();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hovId != null) { hovId = null; hovPart = 0; Invalidate(); } }
        protected override void OnMouseWheel(MouseEventArgs e) { host.ScrollBy(e.Delta); if (dragId != null) DragTo(PointToClient(Cursor.Position)); }

        protected override bool IsInputKey(Keys keyData) { return keyData == Keys.Escape || base.IsInputKey(keyData); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                if (dragId != null) Drop(); else if (rsId != null) EndResize();
                if (!closed) host.EndEdit();
                e.Handled = true; return;
            }
            base.OnKeyDown(e);
        }

        // Close the drag layer (Done / release after a long-press drag)
        public void Finish()
        {
            if (dragId != null) Drop();
            if (rsId != null) EndResize();
            if (!closed) { host.OverlayClosed(this); CloseLayer(); }
        }

        internal void CloseLayer()
        {
            if (closed) return;
            closed = true;
            anim.Stop(); autoScroll.Stop(); if (refresh != null) refresh.Stop();
            if (Capture) Capture = false;
            if (Parent != null) Parent.Controls.Remove(this);
            Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closed = true;
                foreach (Bitmap b in snaps.Values) b.Dispose();
                snaps.Clear();
                anim.Dispose(); autoScroll.Dispose(); if (refresh != null) refresh.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---------------------------------------------------------------- Painting
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Theme.Bg);
            List<string> shown = ShownOf(order);
            foreach (string id in shown)
            {
                if (id == dragId) continue;
                RectangleF r = DrawRect(id);
                if (r.Bottom < 0 || r.Top > Height) continue;
                DrawCard(g, id, r, false);
                if (!Quick) DrawChrome(g, id, r);
                else using (Pen p = new Pen(Theme.Dim)) { p.DashStyle = DashStyle.Dash; g.DrawRectangle(p, r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1); }
            }
            if (dragId != null)
            {
                // Drop point: dashed frame; the held card: with a shadow, following the mouse
                Rectangle t; if (tgt.TryGetValue(dragId, out t))
                {
                    Rectangle slot = new Rectangle(t.X, t.Y - Sy, t.Width, t.Height);
                    using (SolidBrush b = new SolidBrush(Theme.A(90, Theme.Track))) g.FillRectangle(b, slot);
                    using (Pen p = new Pen(Theme.Main, Math.Max(1f, 1.4f * Ui.Scale))) { p.DashStyle = DashStyle.Dash; g.DrawRectangle(p, slot.X + 1, slot.Y + 1, slot.Width - 3, slot.Height - 3); }
                }
                Bitmap bm; snaps.TryGetValue(dragId, out bm);
                float w = bm != null ? bm.Width : (t.Width > 0 ? t.Width : Ui.S(300)), h = bm != null ? bm.Height : (t.Height > 0 ? t.Height : Ui.S(200));
                RectangleF gr = new RectangleF(ghost.X, ghost.Y - Sy, w, h);
                for (int i = 4; i >= 1; i--)
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(Theme.Dark ? 34 : 18, 0, 0, 0))) g.FillRectangle(sb, gr.X + i * Ui.S(2), gr.Y + i * Ui.S(2), gr.Width, gr.Height);
                DrawCard(g, dragId, gr, true);
                using (Pen p = new Pen(Theme.Main, Math.Max(1.5f, 1.6f * Ui.Scale))) g.DrawRectangle(p, gr.X + 0.5f, gr.Y + 0.5f, gr.Width - 1, gr.Height - 1);
            }
            // Thin bar showing the vertical scroll position (the drag layer covers the real scroll bar)
            if (contentH > Height + 2)
            {
                float th = Math.Max(Ui.S(30), Height * (float)Height / contentH);
                float ty = (Height - th) * Sy / Math.Max(1f, contentH - Height);
                using (SolidBrush b = new SolidBrush(Theme.A(160, Theme.Dim))) g.FillRectangle(b, Width - Ui.S(5), ty, Ui.S(3), th);
            }
        }

        void DrawCard(Graphics g, string id, RectangleF r, bool lifted)
        {
            Bitmap bm;
            GraphicsState st = g.Save();
            g.SetClip(r);
            if (snaps.TryGetValue(id, out bm)) g.DrawImage(bm, (int)r.X, (int)r.Y, bm.Width, bm.Height);
            g.Restore(st);
            // When resizing makes the card bigger than its snapshot: draw an outline for the extra part
            if (bm == null || r.Width > bm.Width + 1 || r.Height > bm.Height + 1)
                using (Pen p = new Pen(Theme.Border)) g.DrawRectangle(p, r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            if (id == rsId)
            {
                string tx = rsSpan + " col × " + (int)Math.Round(rsH / Ui.Scale);
                Size ts = Ink.Measure(g, tx, Theme.Bold);
                Rectangle tag = new Rectangle((int)(r.Right - ts.Width - Ui.S(40)), (int)(r.Bottom - ts.Height - Ui.S(16)), ts.Width + Ui.S(16), ts.Height + Ui.S(8));
                using (GraphicsPath p = Ui.Round(tag, Ui.S(4))) using (SolidBrush b = new SolidBrush(Theme.Main)) g.FillPath(b, p);
                Ink.Text(g, tx, Theme.Bold, Theme.Bg, tag, StringAlignment.Center);
            }
        }

        void DrawChrome(Graphics g, string id, RectangleF r)
        {
            bool hov = id == hovId || id == rsId;
            using (Pen p = new Pen(hov ? Theme.Main : Theme.Dim, hov ? Math.Max(1.2f, 1.4f * Ui.Scale) : 1f))
            { p.DashStyle = DashStyle.Dash; g.DrawRectangle(p, r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1); }
            // ×: hide this block
            Rectangle cr = CloseRect(r);
            bool hc = hov && hovPart == 2;
            using (SolidBrush b = new SolidBrush(hc ? Theme.Main : Theme.Track)) g.FillEllipse(b, cr);
            using (Pen p = new Pen(hc ? Theme.Bg : Theme.Main, Math.Max(1.4f, 1.5f * Ui.Scale)))
            {
                float k = cr.Width * 0.30f;
                g.DrawLine(p, cr.X + k, cr.Y + k, cr.Right - k, cr.Bottom - k);
                g.DrawLine(p, cr.Right - k, cr.Y + k, cr.X + k, cr.Bottom - k);
            }
            // Bottom-right resize handle: three diagonal lines
            Rectangle gr = GripRect(r);
            bool hg = (hov && hovPart == 3) || id == rsId;
            using (SolidBrush b = new SolidBrush(hg ? Theme.Track : Theme.A(150, Theme.Track))) g.FillRectangle(b, gr.X + 1, gr.Y + 1, gr.Width - 2, gr.Height - 2);
            using (Pen p = new Pen(hg ? Theme.Main : Theme.Dim, Math.Max(1.2f, 1.3f * Ui.Scale)))
                for (int i = 1; i <= 3; i++)
                {
                    float o = gr.Width * 0.22f * i;
                    g.DrawLine(p, gr.Right - 3 - o, gr.Bottom - 3, gr.Right - 3, gr.Bottom - 3 - o);
                }
        }
    }
}
