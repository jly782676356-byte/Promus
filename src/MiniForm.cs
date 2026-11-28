using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Promus
{
    // 迷你悬浮窗:无边框、置顶、整窗可拖动、点击不抢焦点(玩游戏时不会把焦点从游戏上夺走)。
    // 动态缩放(学自 Stilla的"小形态"):四档形态,拖窗口边缘时按大小自动变形,窗口越大显示的信息越多:
    //   0 大面板(卡片):主窗口里那张紧凑卡;窗口越高,显示的行越多(换页→显存→功耗→温度→CPU→进程→I/O→系统→趋势图)
    //   1 迷你面板:几条细进度条(内存/提交/CPU/显存…)+ 文字
    //   2 灵动岛:一条胶囊,几个最要紧的数字
    //   3 气泡:一个圆,圆环 = 内存占用
    // 往里拖依次变小,往外拖变回来(往大了拖要多拖过去一点才换档,免得在分界线上来回跳);鼠标移到小形态上停一会儿临时展开成迷你面板,
    // 移开后缩回去;小形态上双击回到大面板。窗口大小变的时候靠屏幕右边的右边不动、靠下的下边不动、在中间的中心不动。
    internal sealed class MiniForm : Form
    {
        const int WM_NCHITTEST = 0x84, WM_NCLBUTTONDBLCLK = 0xA3, WM_NCRBUTTONUP = 0xA5, WM_SIZING = 0x214, WM_EXITSIZEMOVE = 0x232;
        const int HTCLIENT = 1, HTCAPTION = 2, HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20;

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        public const int CardMinW = 236, CardMinH = 204;       // 基础单位(96 DPI):大面板能放下的最小窗口,再小就变成迷你面板
        public static readonly string[] TierNames = { "大面板", "迷你面板", "灵动岛", "气泡" };

        readonly CompactCard card;
        Rectangle rcMain, rcClose;
        bool posDirty, fading;
        int hdr;
        int tier;                                  // 0 大面板 1 迷你面板 2 灵动岛 3 气泡
        bool hoverExpanded; int hoverBaseTier; Point hoverBaseLoc;
        DateTime hoverIn = DateTime.MinValue, hoverOut = DateTime.MinValue;
        System.Windows.Forms.Timer timer;
        int anchorH, anchorV;                      // 窗口大小变的时候哪里不动:横向 0 左 1 中 2 右;纵向 0 上 2 下
        bool sizingActive, tierChangedByDrag, progBounds, menuOpen;
        Size dragBack;                             // 拖边缘开始时大面板的大小(拖成小形态后,"大面板"还记着它)
        Point lastLoc;
        MemSnap snap; CardExtra extra = new CardExtra();
        string gpuTopText = "", sig = "";
        int islandW = 190;

        public event Action OpenMain, SmartClean, ToggleTheme, CloseRequested, StateChanged;
        public event Action<int> StyleChosen;

        public int Tier { get { return tier; } }
        public bool HoverExpanded { get { return hoverExpanded; } }
        public int AnchorH { get { return anchorH; } }
        public bool Fading { get { return fading; } }
        public int RowsShown { get { return card.RowsShown; } }
        // 悬浮窗要不要这些"按需读取"的数据:磁盘/网络(大面板和迷你面板才用),大面板里的更多信息(进程/趋势…)
        public bool WantsIo { get { return Config.Cur.MiniShowIo && tier <= 1; } }
        public bool WantsExtra { get { return tier <= 1; } }

        public MiniForm()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            TopMost = Config.Cur.MiniTop; BackColor = Theme.Bg; Text = "Promus · 迷你";
            Opacity = Config.Cur.MiniOpacity / 100.0;
            hdr = Ui.S(32);
            tier = Config.Cur.MiniTier;
            MinimumSize = new Size(Ui.S(40), Ui.S(30));              // 最小尺寸由"变形"规则管:再小就换成更小的形态
            Size = tier == 0 ? BigSize() : NaturalSize(tier);
            card = new CompactCard(); card.Small = true; card.PassThrough = true; card.Style = Config.Cur.CardStyle;
            ApplyFlags();
            Controls.Add(card); card.Visible = tier == 0;
            LayoutParts();
            Location = StartPoint();
            lastLoc = Location;
            LocationChanged += delegate { posDirty = true; OnMoved(); };
            EnsureTimer();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x00000080;     // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW(不进 Alt+Tab)
                return cp;
            }
        }

        // ---------------------------------------------------------------- 配置 / 显示项
        void ApplyFlags()
        {
            Config c = Config.Cur;
            card.ShowVm = c.MiniShowVm; card.ShowPf = c.MiniShowPf; card.ShowGpu = c.MiniShowGpu; card.ShowPower = c.MiniShowPower; card.ShowTemp = c.MiniShowTemp;
            card.ShowCpu = c.MiniShowCpu; card.ShowTop = c.MiniShowTop; card.ShowIo = c.MiniShowIo; card.ShowSys = c.MiniShowSys; card.ShowSpark = c.MiniShowSpark;
            if (!rowDragging) card.Order = c.MiniOrder();
        }

        // ---------------------------------------------------------------- 长按一行拖动排顺序(大面板)
        // 大面板的行区域平时也是拖动窗口的地方,所以要区分:按下后先等一等 ——
        // 半秒内动了(超过 5 像素)= 拖窗口(交给系统的移动);按住不动满半秒 = 拎起这一行,上下拖换顺序,松手保存
        const int WM_NCLBUTTONDOWN = 0xA1;
        string rowPress; Point rowPressPt; bool rowDragging, passNcDown;
        System.Windows.Forms.Timer rowTimer;
        public bool RowDragging { get { return rowDragging; } }
        public bool RowPressPending { get { return rowPress != null; } }
        public CompactCard Card { get { return card; } }

        void BeginRowPress(string id, Point screen)
        {
            rowPress = id; rowPressPt = screen;
            Capture = true;
            if (rowTimer == null)
            {
                rowTimer = new System.Windows.Forms.Timer(); rowTimer.Interval = BlockHost.LongPressMs;
                rowTimer.Tick += delegate { rowTimer.Stop(); if (rowPress != null && MouseButtons == MouseButtons.Left) BeginRowDrag(rowPress); };
            }
            rowTimer.Stop(); rowTimer.Start();
        }

        // 按下后动了:不是长按,改成拖窗口(把这次按下交还给系统的"按住标题栏移动")
        void PressBecomesMove()
        {
            rowPress = null; if (rowTimer != null) rowTimer.Stop();
            Capture = false; Native.ReleaseCapture();
            Point p = Cursor.Position;
            passNcDown = true;
            try { Native.SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, (IntPtr)((p.Y << 16) | (p.X & 0xFFFF))); }
            finally { passNcDown = false; }
        }

        public void BeginRowDrag(string id)
        {
            rowPress = null; if (rowTimer != null) rowTimer.Stop();
            if (tier != 0 || id == null) return;
            rowDragging = true;
            card.DragId = id; card.Update();
            Cursor = Cursors.SizeNS;
        }

        // 拖到 y(悬浮窗客户区坐标):越过相邻一组的中线就和它换位置
        public void RowDragTo(int clientY)
        {
            if (!rowDragging) return;
            int y = clientY - card.Top;
            List<KeyValuePair<string, RectangleF>> gr = new List<KeyValuePair<string, RectangleF>>(card.GroupRects);
            int k = gr.FindIndex(delegate(KeyValuePair<string, RectangleF> kv) { return kv.Key == card.DragId; });
            if (k < 0) return;
            string other = null; bool down = false;
            if (k + 1 < gr.Count && y > gr[k + 1].Value.Top + gr[k + 1].Value.Height / 2f) { other = gr[k + 1].Key; down = true; }
            else if (k > 0 && y < gr[k - 1].Value.Top + gr[k - 1].Value.Height / 2f) other = gr[k - 1].Key;
            if (other == null) return;
            List<string> ord = card.Order;
            ord.Remove(card.DragId);
            int at = ord.IndexOf(other);
            ord.Insert(down ? at + 1 : at, card.DragId);
            card.Order = ord;
            card.Update();                       // 立刻重画,好让下一次移动用上新的位置
        }

        public void EndRowDrag()
        {
            if (!rowDragging) return;
            rowDragging = false;
            Capture = false;
            Cursor = Cursors.Default;
            card.DragId = null;
            Config.Cur.SetMiniOrder(card.Order); Config.Cur.Save();
            Notify();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture) return;
            if (rowDragging) EndRowDrag();
            rowPress = null; if (rowTimer != null) rowTimer.Stop();
        }

        // 设置页改了显示项 / 形态后调用:重新读配置并重画
        public void ApplyConfig()
        {
            ApplyFlags();
            if (Config.Cur.MiniTier != tier) SetTier(Config.Cur.MiniTier, false);
            sig = ""; Invalidate();
            if (snap != null) UpdateData(snap, gpuTopText, extra);
        }

        void Notify() { if (StateChanged != null) StateChanged(); }

        // ---------------------------------------------------------------- 尺寸
        Size BigSize()
        {
            Config c = Config.Cur;
            return new Size(c.MiniW > 0 ? Math.Max(c.MiniW, Ui.S(CardMinW)) : Ui.S(300), c.MiniH > 0 ? Math.Max(c.MiniH, Ui.S(CardMinH)) : hdr + Ui.S(400));
        }

        public Size NaturalSize(int t)
        {
            if (t == 0) return BigSize();
            if (t == 3) return new Size(Ui.S(64), Ui.S(64));
            if (t == 2) return new Size(Math.Max(Ui.S(140), Math.Min(Ui.S(520), islandW)), Ui.S(38));
            int n = Math.Max(2, PanelLines(snap).Count);
            return new Size(Ui.S(276), Ui.S(10) + n * Ui.S(21) + Ui.S(10));
        }

        // 把一个大小(基础单位)归到哪一档:0 大面板 1 迷你面板 2 灵动岛 3 气泡
        public static int DragTier(float dw, float dh)
        {
            if (dw < 100f && dh < 90f) return 3;
            if (dh < 58f) return 2;
            if (dh < CardMinH || dw < CardMinW) return 1;
            return 0;
        }

        // 带迟滞的换档:往大了拖要多拖过去 14 个单位才换,免得在分界线上来回跳
        public static int NextTier(float dw, float dh, int cur)
        {
            int target = DragTier(dw, dh);
            if (target < cur)
            {
                int t2 = DragTier(dw - 14f, dh - 14f);
                target = t2 < cur ? t2 : cur;
            }
            return target;
        }

        void LayoutParts()
        {
            card.SetBounds(0, hdr, Width, Math.Max(10, Height - hdr));
            rcClose = new Rectangle(Width - Ui.S(30), Ui.S(4), Ui.S(24), Ui.S(24));
            rcMain = new Rectangle(rcClose.X - Ui.S(52), Ui.S(4), Ui.S(50), Ui.S(24));
            using (GraphicsPath p = ShapePath(new Rectangle(0, 0, Width, Height)))
                Region = new Region(p);
            Invalidate();
        }

        GraphicsPath ShapePath(Rectangle r)
        {
            if (tier == 3) { GraphicsPath p = new GraphicsPath(); p.AddEllipse(r); return p; }
            return Ui.Round(r, tier == 2 ? Math.Max(2, r.Height / 2) : (tier == 1 ? Ui.S(14) : Ui.S(10)));
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (card != null) { LayoutParts(); posDirty = true; } }

        Point StartPoint()
        {
            Config c = Config.Cur;
            if (c.MiniX != int.MinValue && c.MiniY != int.MinValue)
            {
                Rectangle me = new Rectangle(c.MiniX, c.MiniY, Width, Height);
                foreach (Screen s in Screen.AllScreens)
                {
                    Rectangle vis = Rectangle.Intersect(s.WorkingArea, me);
                    if (vis.Width > Ui.S(30) && vis.Height > Ui.S(20)) return new Point(c.MiniX, c.MiniY);   // 保存的位置仍在某块屏幕上
                }
            }
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            return new Point(wa.Right - Width - Ui.S(24), wa.Top + Ui.S(24));
        }

        // ---------------------------------------------------------------- 换档
        // 窗口大小要变的时候,哪里不动:靠屏幕右边的右边不动、在中间三分之一的中心不动、靠左的左边不动;靠屏幕下半部的下边不动
        void UpdateAnchor()
        {
            try
            {
                Rectangle wa = Screen.FromRectangle(Bounds).WorkingArea;
                double cx = Left + Width / 2.0, cy = Top + Height / 2.0;
                double fx = (cx - wa.Left) / Math.Max(1, wa.Width);
                anchorH = fx < 0.36 ? 0 : (fx > 0.64 ? 2 : 1);
                anchorV = cy > wa.Top + wa.Height * 0.62 ? 2 : 0;
            }
            catch { anchorH = 0; anchorV = 0; }
        }

        // 只改状态,不动窗口
        void TierCore(int t)
        {
            tier = t; sig = "";
            card.Visible = t == 0;
            if (t == 2) UpdateIslandWidth();
            LayoutParts();
            EnsureTimer();
        }

        // 按现在这一档的大小摆窗口(位置按 anchor 不动的那一侧算)
        void ApplyTierBounds()
        {
            Size sz = NaturalSize(tier);
            if (sz != Size)
            {
                int x = anchorH == 2 ? Right - sz.Width : (anchorH == 1 ? Left + (Width - sz.Width) / 2 : Left);
                int y = anchorV == 2 ? Bottom - sz.Height : Top;
                progBounds = true;
                try { Bounds = new Rectangle(x, y, sz.Width, sz.Height); } finally { progBounds = false; }
            }
            lastLoc = Location;
            Invalidate();
        }

        void KeepOnScreen()
        {
            try
            {
                Rectangle wa = Screen.FromRectangle(Bounds).WorkingArea;
                int x = Math.Max(wa.Left, Math.Min(Left, wa.Right - Width)), y = Math.Max(wa.Top, Math.Min(Top, wa.Bottom - Height));
                if (x != Left || y != Top) { progBounds = true; try { Location = new Point(x, y); } finally { progBounds = false; } lastLoc = Location; }
            }
            catch { }
        }

        // 换档。user = 用户主动选的(菜单/双击/拖边缘):记进配置;自动的(悬停展开)不记
        public void SetTier(int t, bool user)
        {
            t = Math.Max(0, Math.Min(3, t));
            if (user) hoverExpanded = false;
            if (t == tier) { if (user) { Config.Cur.MiniTier = tier; Config.Cur.Save(); Notify(); } return; }
            if (!hoverExpanded) UpdateAnchor();
            if (tier == 0 && !hoverExpanded) { Config.Cur.MiniW = Width; Config.Cur.MiniH = Height; }      // 离开大面板前记下它的大小
            TierCore(t);
            ApplyTierBounds();
            KeepOnScreen();
            if (user) { Config.Cur.MiniTier = tier; Config.Cur.Save(); Notify(); }
        }

        // ---------------------------------------------------------------- 悬停展开 / 缩回 / 定时器
        void EnsureTimer()
        {
            bool need = tier != 0 || hoverExpanded;
            if (need && timer == null)
            {
                timer = new System.Windows.Forms.Timer(); timer.Interval = 120;
                timer.Tick += delegate { try { TimerTick(); } catch { } };
            }
            if (timer != null)
            {
                if (need && !timer.Enabled) timer.Start();
                else if (!need && timer.Enabled) timer.Stop();
            }
        }

        void TimerTick()
        {
            if (!Visible || !IsHandleCreated) return;
            if (sizingActive) { hoverIn = DateTime.MinValue; hoverOut = DateTime.MinValue; return; }
            DateTime now = DateTime.UtcNow;
            Point pt = Cursor.Position;
            if (!hoverExpanded)
            {
                bool can = Config.Cur.MiniTierHover && tier >= 2;
                if (!can || !Bounds.Contains(pt) || MouseButtons != MouseButtons.None || menuOpen || Sampler.I.Fg.Gaming) { hoverIn = DateTime.MinValue; return; }
                if (hoverIn == DateTime.MinValue) { hoverIn = now; return; }
                if ((now - hoverIn).TotalMilliseconds < 280) return;
                hoverIn = DateTime.MinValue;
                HoverExpand();
                return;
            }
            Rectangle b = Bounds; b.Inflate(8, 8);
            if (b.Contains(pt) || MouseButtons != MouseButtons.None || menuOpen) { hoverOut = DateTime.MinValue; return; }
            if (hoverOut == DateTime.MinValue) { hoverOut = now; return; }
            if ((now - hoverOut).TotalMilliseconds < 600) return;
            HoverCollapse();
        }

        public void HoverExpand()
        {
            if (hoverExpanded || tier < 2) return;
            UpdateAnchor();
            hoverBaseTier = tier; hoverBaseLoc = Location; hoverExpanded = true; hoverOut = DateTime.MinValue;
            TierCore(1);
            ApplyTierBounds();
            KeepOnScreen();
        }

        public void HoverCollapse()
        {
            if (!hoverExpanded) return;
            int back = hoverBaseTier;
            TierCore(back);
            hoverExpanded = false; hoverOut = DateTime.MinValue;
            progBounds = true;
            try { Bounds = new Rectangle(hoverBaseLoc, NaturalSize(back)); } finally { progBounds = false; }
            lastLoc = Location;
            EnsureTimer();
            Invalidate();
        }

        // 展开着的时候用户拖动了窗口:缩回去的位置跟着挪
        void OnMoved()
        {
            if (!progBounds && hoverExpanded) hoverBaseLoc = new Point(hoverBaseLoc.X + Left - lastLoc.X, hoverBaseLoc.Y + Top - lastLoc.Y);
            lastLoc = Location;
        }

        // ---------------------------------------------------------------- 拖边缘变形(WM_SIZING)
        // 系统给出"拖到这里"的矩形;这里先问它算哪一档,属于小形态就把矩形改成那一档自己的大小(按住的边的对面不动)
        void OnSizing(ref Message m)
        {
            RECT r = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
            Rectangle res = ComputeSizing(new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), (int)m.WParam);
            r.Left = res.Left; r.Top = res.Top; r.Right = res.Right; r.Bottom = res.Bottom;
            Marshal.StructureToPtr(r, m.LParam, false);
        }

        // 拖边缘的核心逻辑(和消息指针无关,自检直接调它):prop = 系统给出的"拖到这里"的矩形,edge = 按住的边(WMSZ_*),返回调整后的矩形
        internal Rectangle ComputeSizing(Rectangle prop, int edge)
        {
            bool left = edge == 1 || edge == 4 || edge == 7;
            bool topE = edge == 3 || edge == 4 || edge == 5;
            int L = prop.Left, T = prop.Top, R = prop.Right, B = prop.Bottom;
            if (!sizingActive) { sizingActive = true; dragBack = tier == 0 ? Size : BigSize(); tierChangedByDrag = false; hoverExpanded = false; }
            if (!Config.Cur.MiniTierDrag && tier != 0) return Bounds;                    // 关了自动变形:小形态不能拖大小
            float dw = (R - L) / Ui.Scale, dh = (B - T) / Ui.Scale;
            int target = Config.Cur.MiniTierDrag ? NextTier(dw, dh, tier) : 0;
            if (target != tier) { TierCore(target); tierChangedByDrag = true; }
            if (tier != 0)
            {
                Size nz = NaturalSize(tier);
                if (left) L = R - nz.Width; else R = L + nz.Width;
                if (topE) T = B - nz.Height; else B = T + nz.Height;
            }
            else
            {
                int minW = Ui.S(CardMinW), minH = Ui.S(CardMinH);                    // 大面板自己的最小尺寸(关了自动变形时靠它兜底)
                if (R - L < minW) { if (left) L = R - minW; else R = L + minW; }
                if (B - T < minH) { if (topE) T = B - minH; else B = T + minH; }
            }
            return Rectangle.FromLTRB(L, T, R, B);
        }

        internal void EndSizing() { OnExitSizeMove(); }

        void OnExitSizeMove()
        {
            if (!sizingActive) return;
            sizingActive = false;
            if (tier != 0) { Config.Cur.MiniW = dragBack.Width; Config.Cur.MiniH = dragBack.Height; }
            if (tierChangedByDrag) { Config.Cur.MiniTier = tier; Notify(); }
            tierChangedByDrag = false;
            UpdateAnchor();
            posDirty = true; FlushPosition();
            EnsureTimer();
        }

        // ---------------------------------------------------------------- 数据
        public void UpdateData(MemSnap m) { UpdateData(m, gpuTopText, extra); }
        public void UpdateData(MemSnap m, string gpuTop) { UpdateData(m, gpuTop, extra); }
        public void UpdateData(MemSnap m, string gpuTop, CardExtra x)
        {
            snap = m; gpuTopText = gpuTop ?? ""; if (x != null) extra = x;
            if (tier == 0) { card.SetGpuTop(gpuTopText); card.SetExtra(extra); card.SetData(m); return; }
            string s = SmallSig(m);
            if (s != sig)
            {
                sig = s;
                if (!sizingActive && !hoverExpanded)
                {
                    if (tier == 2) UpdateIslandWidth();
                    Size nz = NaturalSize(tier);
                    if (Math.Abs(nz.Width - Width) > 2 || Math.Abs(nz.Height - Height) > 2) ApplyTierBounds();      // 内容多了/少了,窗口跟着变
                }
                Invalidate();
            }
        }

        public void SetStyle(int s) { card.Style = s; }
        public void OnThemeChanged() { BackColor = Theme.Bg; sig = ""; Invalidate(true); }

        public void SetOpacityPercent(int p)
        {
            Config.Cur.MiniOpacity = p; Config.Cur.Save();
            Opacity = fading ? Math.Min(p, 35) / 100.0 : p / 100.0;
        }

        public void SetTop(bool top) { TopMost = top; Config.Cur.MiniTop = top; Config.Cur.Save(); }

        // 全屏/游戏时:降到 35% 透明度并让鼠标点击穿透到下面的游戏;退出游戏后恢复
        public void SetGaming(bool gaming)
        {
            bool want = gaming && Config.Cur.MiniFade;
            if (want == fading) return;
            fading = want;
            Opacity = want ? Math.Min(Config.Cur.MiniOpacity, 35) / 100.0 : Config.Cur.MiniOpacity / 100.0;
            if (IsHandleCreated)
            {
                int ex = Native.GetWindowLong(Handle, GWL_EXSTYLE);
                Native.SetWindowLong(Handle, GWL_EXSTYLE, want ? (ex | WS_EX_TRANSPARENT) : (ex & ~WS_EX_TRANSPARENT));
            }
        }

        public void FlushPosition()
        {
            if (!posDirty) return;
            posDirty = false;
            Config c = Config.Cur;
            c.MiniX = hoverExpanded ? hoverBaseLoc.X : Left; c.MiniY = hoverExpanded ? hoverBaseLoc.Y : Top;
            if (tier == 0 && !hoverExpanded && !sizingActive) { c.MiniW = Width; c.MiniH = Height; }      // 只有大面板的大小才记(小形态的大小是固定的)
            c.Save();
        }

        protected override void OnFormClosing(FormClosingEventArgs e) { posDirty = true; FlushPosition(); base.OnFormClosing(e); }

        // ---------------------------------------------------------------- 小形态的内容
        struct PanelLine { public string Tag, Text; public double Frac; public int Level; }
        struct Tok { public string Tag, Val; public int Level; }

        static List<PanelLine> PanelLines(MemSnap m)
        {
            List<PanelLine> l = new List<PanelLine>();
            Config c = Config.Cur;
            if (m == null) return l;
            PanelLine a = new PanelLine(); a.Tag = "RAM"; a.Frac = m.UsedPct / 100.0; a.Level = m.Level;
            a.Text = Math.Round(m.UsedPct).ToString("0") + "% · 可用 " + Fmt.Bytes(m.Avail); l.Add(a);
            if (c.MiniShowVm) { PanelLine v = new PanelLine(); v.Tag = "VM"; v.Frac = m.CommitPct / 100.0; v.Level = m.CommitLevel; v.Text = Math.Round(m.CommitPct).ToString("0") + "% · " + Fmt.Bytes(m.CommitTotal) + " / " + Fmt.Bytes(m.CommitLimit); l.Add(v); }
            if (c.MiniShowCpu && m.CpuUtil >= 0)
            {
                PanelLine p = new PanelLine(); p.Tag = "CPU"; p.Frac = m.CpuUtil / 100.0;
                p.Text = Math.Round(m.CpuUtil).ToString("0") + "%" + (m.CpuFreqMHz > 0 ? " · " + (m.CpuFreqMHz / 1000.0).ToString("0.0") + " GHz" : "") + (c.MiniShowTemp && m.CpuTempC >= 0 ? " · " + Math.Round(m.CpuTempC).ToString("0") + "°C" : "");
                p.Level = m.CpuTempC >= 0 ? Thermal.CpuLevel(m.CpuTempC) : 0; l.Add(p);
            }
            if (c.MiniShowGpu && m.VramTotal > 0)
            {
                PanelLine p = new PanelLine(); p.Tag = "GPU"; p.Frac = (double)m.VramUsed / m.VramTotal;
                p.Text = (m.VramUsed / 1073741824.0).ToString("0.0") + "/" + (m.VramTotal / 1073741824.0).ToString("0") + " GB" + (m.GpuUtil >= 0 ? " · " + m.GpuUtil + "%" : "") + (c.MiniShowTemp && m.GpuTempC > 0 ? " · " + m.GpuTempC + "°C" : "");
                p.Level = p.Frac >= 0.97 ? 3 : (p.Frac >= 0.9 ? 2 : (m.GpuTempC > 0 ? Thermal.GpuLevel(m.GpuTempC, m.GpuTempSlowC) : 0)); l.Add(p);
            }
            string pm, ps;
            if (c.MiniShowPower) { Power.RowText(m, out pm, out ps); if (pm.Length > 0) { PanelLine p = new PanelLine(); p.Tag = "PWR"; p.Frac = -1; p.Text = pm; l.Add(p); } }
            if (c.MiniShowPf) { PanelLine p = new PanelLine(); p.Tag = "PF"; p.Frac = -1; p.Level = Theme.HfLevel(m.HardFaultAvg); p.Text = (int)Math.Round(m.HardFaultAvg) + " 页/秒"; l.Add(p); }
            if (c.MiniShowIo && m.DiskReadBps >= 0)
            {
                PanelLine p = new PanelLine(); p.Tag = "I/O"; p.Frac = -1;
                p.Text = "盘 " + IoStats.Rate(m.DiskReadBps).Replace("/s", "") + "/" + IoStats.Rate(m.DiskWriteBps).Replace("/s", "") + (m.NetRecvBps >= 0 ? " · 网 ↓" + IoStats.Rate(m.NetRecvBps).Replace("/s", "") + " ↑" + IoStats.Rate(m.NetSentBps).Replace("/s", "") : "");
                l.Add(p);
            }
            return l;
        }

        static List<Tok> IslandToks(MemSnap m)
        {
            List<Tok> l = new List<Tok>();
            Config c = Config.Cur;
            if (m == null) return l;
            Tok t = new Tok(); t.Tag = "RAM"; t.Val = Math.Round(m.UsedPct).ToString("0") + "%"; t.Level = m.Level; l.Add(t);
            if (c.MiniShowVm) { t = new Tok(); t.Tag = "VM"; t.Val = Math.Round(m.CommitPct).ToString("0") + "%"; t.Level = m.CommitLevel; l.Add(t); }
            if (c.MiniShowTemp && m.CpuTempC >= 0) { t = new Tok(); t.Tag = "CPU"; t.Val = Math.Round(m.CpuTempC).ToString("0") + "°"; t.Level = Thermal.CpuLevel(m.CpuTempC); l.Add(t); }
            else if (c.MiniShowCpu && m.CpuUtil >= 0) { t = new Tok(); t.Tag = "CPU"; t.Val = Math.Round(m.CpuUtil).ToString("0") + "%"; t.Level = 0; l.Add(t); }
            if (c.MiniShowTemp && m.GpuTempC > 0) { t = new Tok(); t.Tag = "GPU"; t.Val = m.GpuTempC + "°"; t.Level = Thermal.GpuLevel(m.GpuTempC, m.GpuTempSlowC); l.Add(t); }
            else if (c.MiniShowGpu && m.VramTotal > 0) { t = new Tok(); t.Tag = "VRAM"; t.Val = Math.Round(100.0 * m.VramUsed / m.VramTotal).ToString("0") + "%"; t.Level = 0; l.Add(t); }
            if (c.MiniShowPower && m.CpuW >= 0) { t = new Tok(); t.Tag = "PWR"; t.Val = Math.Round(m.CpuW + Math.Max(0, m.GpuPowerW)).ToString("0") + "W"; t.Level = 0; l.Add(t); }
            return l;
        }

        public static int WorstLevel(MemSnap m)
        {
            int lv = Math.Max(m.Level, m.CommitLevel);
            if (m.CpuTempC >= 0) lv = Math.Max(lv, Thermal.CpuLevel(m.CpuTempC));
            if (m.GpuTempC > 0) lv = Math.Max(lv, Thermal.GpuLevel(m.GpuTempC, m.GpuTempSlowC));
            return lv;
        }

        string SmallSig(MemSnap m)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(tier).Append(Theme.Dark).Append(Width).Append('x').Append(Height).Append('|').Append(WorstLevel(m)).Append('|').Append(Math.Round(m.UsedPct)).Append('|');
            if (tier == 2) foreach (Tok t in IslandToks(m)) sb.Append(t.Tag).Append(t.Val).Append(t.Level).Append(';');
            else if (tier == 1) foreach (PanelLine p in PanelLines(m)) sb.Append(p.Tag).Append(p.Text).Append(p.Level).Append(Math.Round(p.Frac * 100)).Append(';');
            return sb.ToString();
        }

        void UpdateIslandWidth()
        {
            List<Tok> toks = IslandToks(snap);
            if (toks.Count == 0) { islandW = Ui.S(190); return; }
            using (Graphics g = CreateGraphics())
            {
                int w = Ui.S(30);
                foreach (Tok t in toks) w += Ink.Measure(g, t.Tag, Theme.Small).Width + Ink.Measure(g, t.Val, Theme.Bold).Width + Ui.S(22);
                islandW = w;
            }
        }

        // ---------------------------------------------------------------- 绘制
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Quality(g);
            g.Clear(Theme.Bg);
            if (tier == 0)
            {
                Ink.Logo(g, Ui.S(12), Ui.S(9), Ui.Scale, Theme.Main);
                Ink.Text(g, "PROMUS", Theme.DisplaySm, Theme.Main, new RectangleF(Ui.S(40), Ui.S(4), Ui.S(90), Ui.S(24)), StringAlignment.Near);
                Ink.Text(g, "主窗口", Theme.Small, Theme.Dim, rcMain, StringAlignment.Center);
                Ink.Text(g, "×", Theme.Base, Theme.Dim, rcClose, StringAlignment.Center);
                using (Pen p = new Pen(Theme.Border)) g.DrawLine(p, Ui.S(12), hdr - 1, Width - Ui.S(12), hdr - 1);
            }
            else if (snap == null) Ink.Text(g, "…", Theme.Base, Theme.Dim, new RectangleF(0, 0, Width, Height), StringAlignment.Center);
            else if (tier == 3) PaintBubble(g, snap);
            else if (tier == 2) PaintIsland(g, snap);
            else PaintPanel(g, snap);
            using (GraphicsPath path = ShapePath(new Rectangle(0, 0, Width - 1, Height - 1)))
            using (Pen pen = new Pen(Theme.Border)) g.DrawPath(pen, path);
        }

        // 气泡:圆环 = 内存占用;中间是百分比;右上角的小点 = 最要紧的状态(橙 / 红才出现)
        void PaintBubble(Graphics g, MemSnap m)
        {
            float s = Ui.Scale, th = 5f * s;
            RectangleF ring = new RectangleF(th * 0.5f + 3f * s, th * 0.5f + 3f * s, Width - th - 6f * s, Height - th - 6f * s);
            using (Pen tp = new Pen(Theme.Track, th)) g.DrawEllipse(tp, ring);
            double u = Math.Max(0, Math.Min(100, m.UsedPct));
            if (u > 0.5)
                using (Pen ap = new Pen(Theme.Level(m.Level), th)) { ap.StartCap = LineCap.Round; ap.EndCap = LineCap.Round; g.DrawArc(ap, ring, -90f, (float)(360.0 * u / 100.0)); }
            Ink.Text(g, Math.Round(u).ToString("0"), Theme.Mid, Theme.Main, new RectangleF(0, Height * 0.5f - 15f * s, Width, 22f * s), StringAlignment.Center);
            Ink.Text(g, "RAM", Theme.Small, Theme.Dim, new RectangleF(0, Height * 0.5f + 5f * s, Width, 14f * s), StringAlignment.Center);
            int worst = WorstLevel(m);
            if (worst >= 2)
                using (SolidBrush b = new SolidBrush(Theme.Level(worst))) g.FillEllipse(b, Width - 17f * s, 5f * s, 10f * s, 10f * s);
        }

        // 灵动岛:一条胶囊,几个最要紧的数字;底边一条细线 = 内存占用
        void PaintIsland(Graphics g, MemSnap m)
        {
            float s = Ui.Scale;
            List<Tok> toks = IslandToks(m);
            float x = 14f * s;
            for (int i = 0; i < toks.Count; i++)
            {
                Size ts = Ink.Measure(g, toks[i].Tag, Theme.Small), vs = Ink.Measure(g, toks[i].Val, Theme.Bold);
                Ink.Text(g, toks[i].Tag, Theme.Small, Theme.Dim, new RectangleF(x, 0, ts.Width + 2, Height - 3f * s), StringAlignment.Near);
                x += ts.Width + 4f * s;
                Ink.Text(g, toks[i].Val, Theme.Bold, Theme.Level(toks[i].Level), new RectangleF(x, 0, vs.Width + 2, Height - 3f * s), StringAlignment.Near);
                x += vs.Width + 14f * s;
                if (i < toks.Count - 1)
                    using (Pen p = new Pen(Theme.Border)) g.DrawLine(p, x - 7f * s, Height * 0.3f, x - 7f * s, Height * 0.7f - 3f * s);
            }
            float fw = (float)((Width - 2 * 10f * s) * Math.Max(0, Math.Min(100, m.UsedPct)) / 100.0);
            using (SolidBrush tb = new SolidBrush(Theme.Track)) g.FillRectangle(tb, 10f * s, Height - 5f * s, Width - 20f * s, 2f * s);
            if (fw > 1f) using (SolidBrush fb = new SolidBrush(Theme.Level(m.Level))) g.FillRectangle(fb, 10f * s, Height - 5f * s, fw, 2f * s);
        }

        // 迷你面板:每项一条细进度条 + 文字
        void PaintPanel(Graphics g, MemSnap m)
        {
            float s = Ui.Scale, lh = 21f * s, y = 10f * s;
            List<PanelLine> lines = PanelLines(m);
            foreach (PanelLine p in lines)
            {
                Ink.Text(g, p.Tag, Theme.DisplaySm, Theme.Main, new RectangleF(12f * s, y, 40f * s, lh), StringAlignment.Near);
                float tx = 54f * s;
                if (p.Frac >= 0)
                {
                    float bx = 54f * s, bw = 64f * s, by = y + lh / 2f - 2.5f * s;
                    using (SolidBrush tb = new SolidBrush(Theme.Track)) g.FillRectangle(tb, bx, by, bw, 5f * s);
                    float fw = (float)(bw * Math.Max(0, Math.Min(1, p.Frac)));
                    if (fw > 1f) using (SolidBrush fb = new SolidBrush(Theme.Level(p.Level))) g.FillRectangle(fb, bx, by, fw, 5f * s);
                    tx = bx + bw + 8f * s;
                }
                Ink.Text(g, p.Text, Theme.Small, p.Level >= 2 ? Theme.Level(p.Level) : Theme.Main, new RectangleF(tx, y, Width - tx - 8f * s, lh), StringAlignment.Near);
                y += lh;
            }
        }

        // ---------------------------------------------------------------- 鼠标
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (rowDragging) { RowDragTo(e.Y); base.OnMouseMove(e); return; }
            if (rowPress != null)
            {
                Point p = Cursor.Position;
                if (Math.Abs(p.X - rowPressPt.X) > Ui.S(5) || Math.Abs(p.Y - rowPressPt.Y) > Ui.S(5)) PressBecomesMove();
                base.OnMouseMove(e); return;
            }
            Cursor = tier == 0 && (rcMain.Contains(e.Location) || rcClose.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (rowDragging) { EndRowDrag(); base.OnMouseUp(e); return; }
            if (rowPress != null) { rowPress = null; if (rowTimer != null) rowTimer.Stop(); Capture = false; base.OnMouseUp(e); return; }
            if (e.Button == MouseButtons.Left && tier == 0)
            {
                if (rcClose.Contains(e.Location)) { if (CloseRequested != null) CloseRequested(); }
                else if (rcMain.Contains(e.Location)) { if (OpenMain != null) OpenMain(); }
            }
            base.OnMouseUp(e);
        }

        // 边缘可拖拽缩放(大面板 6px/角 12px;小形态 4px/角 8px,留出更多拖动区);大面板标题栏两个文字按钮是点击区;其余整窗都是拖动区
        int HitTest(Point p)
        {
            int b = tier == 0 ? Ui.S(6) : Ui.S(4), c = tier == 0 ? Ui.S(12) : Ui.S(8);
            bool l = p.X < b, r = p.X >= Width - b, t = p.Y < b, bt = p.Y >= Height - b;
            if (p.X < c && p.Y < c) return HTTOPLEFT;
            if (p.X >= Width - c && p.Y < c) return HTTOPRIGHT;
            if (p.X < c && p.Y >= Height - c) return HTBOTTOMLEFT;
            if (p.X >= Width - c && p.Y >= Height - c) return HTBOTTOMRIGHT;
            if (l) return HTLEFT; if (r) return HTRIGHT; if (t) return HTTOP; if (bt) return HTBOTTOM;
            if (tier == 0 && (rcMain.Contains(p) || rcClose.Contains(p))) return HTCLIENT;
            return HTCAPTION;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                base.WndProc(ref m);
                if ((int)m.Result == HTCLIENT)
                {
                    long lp = m.LParam.ToInt64();
                    Point p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                    m.Result = (IntPtr)HitTest(p);
                }
                return;
            }
            // 大面板的行区域:按下先不移动窗口,等着看是长按(拎起这一行)还是拖窗口
            if (m.Msg == WM_NCLBUTTONDOWN && (int)m.WParam == HTCAPTION && tier == 0 && !passNcDown && !fading && !rowDragging && card.Visible)
            {
                long lp = m.LParam.ToInt64();
                Point sp = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                Point cp = PointToClient(sp);
                string gid = card.GroupAt(new Point(cp.X - card.Left, cp.Y - card.Top));
                if (gid != null) { BeginRowPress(gid, sp); m.Result = IntPtr.Zero; return; }
            }
            if (m.Msg == WM_SIZING) { OnSizing(ref m); m.Result = (IntPtr)1; return; }
            if (m.Msg == WM_EXITSIZEMOVE) { base.WndProc(ref m); OnExitSizeMove(); return; }
            // 双击:大面板 = 打开主窗口;小形态 = 回到大面板
            if (m.Msg == WM_NCLBUTTONDBLCLK && (int)m.WParam == HTCAPTION) { if (tier == 0) { if (OpenMain != null) OpenMain(); } else SetTier(0, true); m.Result = IntPtr.Zero; return; }
            if (m.Msg == WM_NCRBUTTONUP) { ShowMenu(); m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }

        // ---------------------------------------------------------------- 右键菜单
        void ShowMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new DarkMenuRenderer();
            menu.BackColor = Theme.Track; menu.ForeColor = Theme.Main; menu.Font = Theme.Base;
            ToolStripMenuItem a = new ToolStripMenuItem("打开主窗口"); a.Click += delegate { if (OpenMain != null) OpenMain(); };
            ToolStripMenuItem b = new ToolStripMenuItem("智能清理"); b.Click += delegate { if (SmartClean != null) SmartClean(); };
            ToolStripMenuItem c = new ToolStripMenuItem(Theme.Dark ? "切换到纸色" : "切换到墨底"); c.Click += delegate { if (ToggleTheme != null) ToggleTheme(); };

            // 窗口形态:直接选档;还可以开关"拖边缘自动变形"和"鼠标移上去自动展开"
            ToolStripMenuItem fm = new ToolStripMenuItem("窗口形态");
            for (int i = 0; i < TierNames.Length; i++)
            {
                int v = i;
                ToolStripMenuItem it = new ToolStripMenuItem(TierNames[i]); it.Checked = tier == v && !hoverExpanded;
                it.Click += delegate { SetTier(v, true); };
                fm.DropDownItems.Add(it);
            }
            fm.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem fd = new ToolStripMenuItem("拖窗口边缘时自动变形"); fd.Checked = Config.Cur.MiniTierDrag;
            fd.Click += delegate { Config.Cur.MiniTierDrag = !Config.Cur.MiniTierDrag; Config.Cur.Save(); Notify(); };
            ToolStripMenuItem fh = new ToolStripMenuItem("鼠标移上去自动展开"); fh.Checked = Config.Cur.MiniTierHover;
            fh.Click += delegate { Config.Cur.MiniTierHover = !Config.Cur.MiniTierHover; Config.Cur.Save(); Notify(); };
            fm.DropDownItems.Add(fd); fm.DropDownItems.Add(fh);
            Dark(fm);

            ToolStripMenuItem st = new ToolStripMenuItem("紧凑卡样式");
            string[] sn = { "墨滴双圆", "刻度尺墨滴" };
            for (int i = 0; i < sn.Length; i++)
            {
                int v = i;
                ToolStripMenuItem it = new ToolStripMenuItem(sn[i]); it.Checked = Config.Cur.CardStyle == v;
                it.Click += delegate { if (StyleChosen != null) StyleChosen(v); };
                st.DropDownItems.Add(it);
            }
            Dark(st);

            // 显示项:大面板里窗口够大才会出现更多;迷你面板按同一组开关
            ToolStripMenuItem show = new ToolStripMenuItem("显示项(窗口越大显示越多)");
            AddFlag(show, "提交量", delegate { return Config.Cur.MiniShowVm; }, delegate(bool v) { Config.Cur.MiniShowVm = v; });
            AddFlag(show, "换页", delegate { return Config.Cur.MiniShowPf; }, delegate(bool v) { Config.Cur.MiniShowPf = v; });
            AddFlag(show, "显存", delegate { return Config.Cur.MiniShowGpu; }, delegate(bool v) { Config.Cur.MiniShowGpu = v; });
            AddFlag(show, "功耗", delegate { return Config.Cur.MiniShowPower; }, delegate(bool v) { Config.Cur.MiniShowPower = v; });
            AddFlag(show, "温度 / 风扇", delegate { return Config.Cur.MiniShowTemp; }, delegate(bool v) { Config.Cur.MiniShowTemp = v; });
            show.DropDownItems.Add(new ToolStripSeparator());
            AddFlag(show, "CPU 占用 / 频率", delegate { return Config.Cur.MiniShowCpu; }, delegate(bool v) { Config.Cur.MiniShowCpu = v; });
            AddFlag(show, "占用最大的进程", delegate { return Config.Cur.MiniShowTop; }, delegate(bool v) { Config.Cur.MiniShowTop = v; });
            AddFlag(show, "磁盘与网络", delegate { return Config.Cur.MiniShowIo; }, delegate(bool v) { Config.Cur.MiniShowIo = v; });
            AddFlag(show, "系统概况", delegate { return Config.Cur.MiniShowSys; }, delegate(bool v) { Config.Cur.MiniShowSys = v; });
            AddFlag(show, "趋势小图", delegate { return Config.Cur.MiniShowSpark; }, delegate(bool v) { Config.Cur.MiniShowSpark = v; });
            Dark(show);

            ToolStripMenuItem op = new ToolStripMenuItem("透明度");
            int[] levels = { 100, 90, 80, 70, 60, 50 };
            foreach (int lv in levels)
            {
                int v = lv;
                ToolStripMenuItem it = new ToolStripMenuItem(v + "%");
                it.Checked = Config.Cur.MiniOpacity == v;
                it.Click += delegate { SetOpacityPercent(v); };
                op.DropDownItems.Add(it);
            }
            Dark(op);
            ToolStripMenuItem top = new ToolStripMenuItem("始终置顶"); top.Checked = TopMost; top.Click += delegate { SetTop(!TopMost); };
            ToolStripMenuItem fade = new ToolStripMenuItem("全屏/游戏时淡出并穿透点击"); fade.Checked = Config.Cur.MiniFade;
            fade.Click += delegate { Config.Cur.MiniFade = !Config.Cur.MiniFade; Config.Cur.Save(); if (!Config.Cur.MiniFade) SetGaming(false); };
            ToolStripMenuItem close = new ToolStripMenuItem("关闭悬浮窗"); close.Click += delegate { if (CloseRequested != null) CloseRequested(); };
            menu.Items.Add(a); menu.Items.Add(b); menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(fm); menu.Items.Add(c); menu.Items.Add(st); menu.Items.Add(show); menu.Items.Add(op); menu.Items.Add(top); menu.Items.Add(fade);
            menu.Items.Add(new ToolStripSeparator()); menu.Items.Add(close);
            menuOpen = true;
            menu.Closed += delegate { menuOpen = false; BeginInvoke(new Action(menu.Dispose)); };
            menu.Show(Cursor.Position);
        }

        void AddFlag(ToolStripMenuItem parent, string text, Func<bool> get, Action<bool> set)
        {
            ToolStripMenuItem it = new ToolStripMenuItem(text); it.Checked = get();
            it.Click += delegate { set(!get()); Config.Cur.Save(); ApplyConfig(); Notify(); };
            parent.DropDownItems.Add(it);
        }

        static void Dark(ToolStripMenuItem it)
        {
            it.DropDown.BackColor = Theme.Track; it.DropDown.ForeColor = Theme.Main;
            ToolStripDropDownMenu dd = it.DropDown as ToolStripDropDownMenu;
            if (dd != null) dd.Renderer = new DarkMenuRenderer();
        }
    }
}
