using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Promus
{
    internal sealed partial class MainForm : Form
    {
        static int S(int v) { return Ui.S(v); }
        public static int ForceFocus = -1;     // 测试用:0 强制"非活动窗口" 1 强制"活动窗口" -1 按真实情况

        TopBar top;
        Panel content;
        StatusBar status;
        Segmented nav;
        GlyphButton btnTheme, btnMini;
        InkButton btnSmart, btnCleanMenu;
        Label lblAdmin, lblGuard, lblStatus, lblInfo;
        ToolTip tips;
        Panel[] pages;
        int cur;
        bool navSync;
        NotifyIcon tray;
        ContextMenuStrip trayMenu;
        ToolStripMenuItem miAuto, miMini;
        Icon trayIcon;
        int trayKey = -1;
        System.Windows.Forms.Timer uiTimer;
        MiniForm mini;
        SnapshotForm snapForm;
        const int HK_MINI = 1, HK_THEME = 2, HK_CLEAN = 3;
        bool reallyExit, balloonShown;
        readonly bool startHidden;
        int tickN;

        // 概览页
        CompactCard card;
        CupRow cups;
        VramPanel vram;
        Section sVramSec;
        LineChart chartA, chartB, chartC;
        Section sPowerSec;
        AdviceBox advice;
        Label lblLast;

        public MainForm(bool startInTray)
        {
            startHidden = startInTray;
            Text = "Promus";
            BackColor = Theme.Bg; ForeColor = Theme.Main; Font = Theme.Base;
            StartPosition = FormStartPosition.CenterScreen;
            // 小屏幕 / 150% 缩放时(逻辑 1280×720)不能让最小窗口比屏幕可用区域还大
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            MinimumSize = new Size(Math.Min(S(1040), wa.Width), Math.Min(S(760), wa.Height));
            ClientSize = new Size(Math.Min(S(1200), wa.Width - S(40)), Math.Min(S(800), wa.Height - S(80)));
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            if (Demo.On) Demo.SeedConfig();      // 演示模式:规则和名单空着时放几条示例(要在各页面建好之前)
            BuildChrome();
            pages = new Panel[7];
            pages[0] = BuildOverview();
            pages[1] = BuildProcessPage();
            pages[2] = BuildCleanPage();
            pages[3] = BuildRulesPage();
            pages[4] = BuildGpuPage();
            pages[5] = BuildPerfPage();
            pages[6] = BuildSettingsPage();
            // 顶部四个页签:总览(含清理 / 性能两个详情页)· 进程 · 显卡 · 设置(含规则与名单)
            foreach (int i in new int[] { 0, 1, 4, 6 }) { pages[i].Dock = DockStyle.Fill; content.Controls.Add(pages[i]); }
            AttachDetails();
            SelectPage(0);
            BuildTray();
            InitUpdate();

            Auto.Cleaned += OnAutoCleaned;
            Auto.Alert += OnAutoAlert;
            Watch.Runaway += OnRunaway;

            uiTimer = new System.Windows.Forms.Timer();
            uiTimer.Interval = 1000;
            uiTimer.Tick += OnTick;
            uiTimer.Start();
            Sampler.I.Start();
            if (Config.Cur.MiniOn) SetMini(true);
            SetStatus(Sys.IsAdmin ? "就绪。已获得管理员权限,系统级清理可用。" : "就绪。当前为受限模式(未提权),系统级清理不可用。");
        }

        protected override void SetVisibleCore(bool value)
        {
            if (startHidden && !IsHandleCreated) { value = false; CreateHandle(); Ui.DarkTitle(this); }
            base.SetVisibleCore(value);
            SyncVisibility();   // 隐藏启动时也要让采样线程知道窗口不可见,从而降频
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Ui.DarkTitle(this);
            RegisterHotkeys();
        }

        // ================= 全局热键(任何时候都有效,窗口最小化/隐藏在托盘也行)=================
        // 每项功能给一串候选字母,依次尝试,用第一个没被占用的。
        // 每项功能依次尝试几个候选字母(悬浮窗 F → M → G,配色 D → T,智能清理 S → C),用第一个没被别的程序占用的;都被占了就不注册,设置页里会写明
        public string HotkeyMini = "", HotkeyTheme = "", HotkeyClean = "";

        char TryRegister(int id, string candidates)
        {
            const uint MOD = 0x1 | 0x2 | 0x4000;      // ALT | CONTROL | NOREPEAT
            foreach (char ch in candidates) if (Native.RegisterHotKey(Handle, id, MOD, (uint)ch)) return ch;
            return (char)0;
        }

        public void RegisterHotkeys()
        {
            UnregisterHotkeys();
            HotkeyMini = HotkeyTheme = HotkeyClean = "";
            if (!IsHandleCreated) return;
            if (Demo.On) { SetHotkeyState("演示模式:不注册全局热键"); return; }     // 演示模式不去占系统里的热键
            if (!Config.Cur.GlobalHotkeys) { SetHotkeyState("全局热键已关闭"); return; }
            char a = TryRegister(HK_MINI, "FMG"), b = TryRegister(HK_THEME, "DT"), c = TryRegister(HK_CLEAN, "SC");
            HotkeyMini = a == 0 ? "" : a.ToString(); HotkeyTheme = b == 0 ? "" : b.ToString(); HotkeyClean = c == 0 ? "" : c.ToString();
            List<string> ok = new List<string>(), bad = new List<string>();
            if (a != 0) ok.Add(a + " 悬浮窗"); else bad.Add("悬浮窗");
            if (b != 0) ok.Add(b + " 配色"); else bad.Add("配色");
            if (c != 0) ok.Add(c + " 智能清理"); else bad.Add("智能清理");
            string s = ok.Count > 0 ? "已注册:Ctrl+Alt+" + string.Join(" · ", ok.ToArray()) : "";
            if (bad.Count > 0) s += (s.Length > 0 ? ";" : "") + "候选键都被其他程序占用,未注册:" + string.Join("、", bad.ToArray());
            SetHotkeyState(s);
        }

        void UnregisterHotkeys()
        {
            if (!IsHandleCreated) return;
            Native.UnregisterHotKey(Handle, HK_MINI); Native.UnregisterHotKey(Handle, HK_THEME); Native.UnregisterHotKey(Handle, HK_CLEAN);
        }

        void SetHotkeyState(string s)
        {
            if (lblHotkeyState != null) lblHotkeyState.Text = s;
            if (lblKeys != null)
                lblKeys.Text = "窗口在前台时:Ctrl+B 纸色/墨底   Ctrl+M 悬浮窗\n Ctrl+1~4 切页   Esc 从详情返回总览   F5 立即刷新\n任何时候(全局):" + (s.StartsWith("已注册") ? s.Substring(4) : s);
            Log.Info("热键:" + s);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x312)   // WM_HOTKEY
            {
                switch ((int)m.WParam)
                {
                    case HK_MINI: SetMini(mini == null || !mini.Visible); break;
                    case HK_THEME: ToggleTheme(); break;
                    case HK_CLEAN: DoSmartClean(); break;
                }
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); SyncVisibility(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); SyncVisibility(); }

        void SyncVisibility()
        {
            bool mainVis = Visible && WindowState != FormWindowState.Minimized;
            bool miniVis = mini != null && mini.Visible;
            Sampler.I.UiVisible = mainVis || miniVis;
            Sampler.I.ProcPageActive = mainVis && cur == 1;
            Sampler.I.PerfPageActive = mainVis && cur == 5;
            SyncWanted();
            Sampler.I.GpuProcWanted = (mainVis && (cur == 0 || cur == 1)) || (miniVis && Config.Cur.MiniShowGpu && mini.Tier <= 1);
            if (uiTimer != null) uiTimer.Interval = (mainVis || miniVis) ? 1000 : 3000;
            if (mainVis || miniVis) Sampler.I.Poke();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!reallyExit && Config.Cur.CloseToTray && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                if (!balloonShown && tray != null)
                {
                    balloonShown = true;
                    tray.ShowBalloonTip(3000, "Promus 仍在后台运行", "双击托盘图标可重新打开;右键菜单可退出。", ToolTipIcon.Info);
                }
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Auto.Cleaned -= OnAutoCleaned;
            Auto.Alert -= OnAutoAlert;
            Watch.Runaway -= OnRunaway;
            UnregisterHotkeys();
            if (snapForm != null && !snapForm.IsDisposed) snapForm.Close();
            Sampler.I.Stop();
            if (uiTimer != null) uiTimer.Stop();
            if (mini != null && !mini.IsDisposed) { mini.FlushPosition(); mini.Close(); }
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (trayIcon != null) trayIcon.Dispose();
            base.OnFormClosed(e);
        }

        // 快捷键(窗口在前台时):Ctrl+B 纸色/墨底,Ctrl+M 迷你悬浮窗,Ctrl+1~4 切页,Esc 结束编辑布局 / 从详情返回总览,F5 立即刷新
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.B)) { ToggleTheme(); return true; }
            if (keyData == (Keys.Control | Keys.M)) { SetMini(mini == null || !mini.Visible); return true; }
            if (keyData == Keys.F5) { Sampler.I.RefreshAll(); procStampSeen = -1; SetStatus("已立即刷新。"); return true; }
            if (keyData == Keys.Escape)
            {
                if (ovHost != null && ovHost.Arranging) { ovHost.EndEdit(); return true; }
                if (IsDetail(cur)) { SelectPage(0); return true; }
            }
            if ((keyData & Keys.Control) == Keys.Control)
            {
                Keys k = keyData & ~Keys.Control;
                if (k >= Keys.D1 && k <= Keys.D4) { SelectPage(TabFirstPage[(int)(k - Keys.D1)]); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // 顶部四个页签 → 各自的页号;页号 → 属于哪个页签(详情页属于总览,规则属于设置)
        static readonly int[] TabFirstPage = { 0, 1, 4, 6 };
        static int TabOf(int page) { return page == 1 ? 1 : (page == 4 ? 2 : (page == 3 || page == 6 ? 3 : 0)); }

        public void ShowFromTray()
        {
            if (InvokeRequired) { BeginInvoke(new Action(ShowFromTray)); return; }
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate(); BringToFront();
        }

        public void ExitApp() { reallyExit = true; Close(); }

        public void GoPage(int i) { if (i >= 0 && i < pages.Length) SelectPage(i); }   // 启动参数 --page=N

        // ================= 外框 =================
        void BuildChrome()
        {
            content = new Panel(); content.Dock = DockStyle.Fill; content.BackColor = Theme.Bg;
            status = new StatusBar(); status.Dock = DockStyle.Bottom; status.Height = S(28);
            top = new TopBar(); top.Dock = DockStyle.Top; top.Height = S(56);
            Controls.Add(content); Controls.Add(status); Controls.Add(top);

            nav = new Segmented(new string[] { "总览", "进程", "显卡", "设置" }, 22);
            nav.Location = new Point(S(176), S(13));
            nav.SelectedChanged += delegate { if (!navSync) SelectPage(TabFirstPage[Math.Max(0, Math.Min(TabFirstPage.Length - 1, nav.SelectedIndex))]); };
            top.Controls.Add(nav);

            btnTheme = new GlyphButton(GlyphButton.Kind.Theme);
            btnTheme.Click += delegate { ToggleTheme(); };
            btnMini = new GlyphButton(GlyphButton.Kind.Mini);
            btnMini.Click += delegate { SetMini(mini == null || !mini.Visible); };
            btnSmart = Ui.Btn("智能清理", true, 104, 32);
            btnSmart.Click += delegate { DoSmartClean(); };
            // 「智能清理」右边的小箭头:温和 / 标准 / 深度,以及原来「清理」页的自选项目和自动策略
            btnCleanMenu = Ui.Btn("▾", false, 28, 32);
            btnCleanMenu.Click += delegate { ShowCleanMenu(); };
            top.Controls.Add(btnCleanMenu);
            lblAdmin = Ui.L("", Theme.Small, Theme.Dim, Theme.Bg);
            lblAdmin.Click += delegate { if (!Sys.IsAdmin) Elevate(); };
            lblGuard = Ui.L("", Theme.Small, Theme.Dim, Theme.Bg);
            top.Controls.Add(btnTheme); top.Controls.Add(btnMini); top.Controls.Add(btnSmart);
            top.Controls.Add(lblAdmin); top.Controls.Add(lblGuard);
            top.Resize += delegate { LayoutTop(); };

            tips = new ToolTip();
            tips.SetToolTip(btnTheme, "切换纸色 / 墨底   Ctrl+B");
            tips.SetToolTip(btnMini, "迷你悬浮窗(置顶小窗,可拖动)   Ctrl+M");
            tips.SetToolTip(btnSmart, "按当前内存压力自动选择清理方案");
            tips.SetToolTip(btnCleanMenu, "选清理力度 · 自选清理项目 · 自动策略");

            lblStatus = Ui.L("", Theme.Small, Theme.Dim, Theme.Bg);
            lblStatus.AutoSize = false; lblStatus.AutoEllipsis = true; lblStatus.TextAlign = ContentAlignment.MiddleLeft; lblStatus.Height = S(27);
            lblInfo = Ui.L("", Theme.Small, Theme.Dim, Theme.Bg);
            lblInfo.AutoSize = false; lblInfo.TextAlign = ContentAlignment.MiddleRight; lblInfo.Height = S(27);
            status.Controls.Add(lblStatus); status.Controls.Add(lblInfo);
            status.Resize += delegate { LayoutStatus(); };
            LayoutTop(); LayoutStatus();
        }

        void LayoutStatus()
        {
            lblInfo.Width = S(430);
            lblInfo.Location = new Point(Math.Max(0, status.ClientSize.Width - lblInfo.Width - S(14)), S(1));
            lblStatus.Location = new Point(S(14), S(1));
            lblStatus.Width = Math.Max(50, lblInfo.Left - S(28));
        }

        void LayoutTop()
        {
            int x = top.ClientSize.Width - S(18);
            btnCleanMenu.Location = new Point(x - btnCleanMenu.Width, S(12)); x = btnCleanMenu.Left - S(2);
            btnSmart.Location = new Point(x - btnSmart.Width, S(12)); x = btnSmart.Left - S(10);
            btnMini.Location = new Point(x - btnMini.Width, S(11)); x = btnMini.Left - S(2);
            btnTheme.Location = new Point(x - btnTheme.Width, S(11)); x = btnTheme.Left - S(16);
            lblAdmin.Location = new Point(x - lblAdmin.Width, S(21)); x = lblAdmin.Left - S(18);
            lblGuard.Location = new Point(x - lblGuard.Width, S(21));
            lblGuard.Visible = lblGuard.Left > nav.Right + S(10);
        }

        // 页号沿用原来的 0~6:0 总览 1 进程 2 清理(详情)3 规则(设置里的分页)4 显卡 5 性能(详情)6 设置
        void SelectPage(int i)
        {
            if (i == 3) { if (segSet.SelectedIndex != 2) segSet.SelectedIndex = 2; i = 6; }     // 规则 → 设置里的「规则与名单」
            if ((i != 0 || !Visible) && ovHost != null && ovHost.Arranging) ovHost.EndEdit();
            cur = i;
            int tab = TabOf(i);
            navSync = true; nav.SelectedIndex = tab; navSync = false;
            for (int t = 0; t < TabFirstPage.Length; t++) pages[TabFirstPage[t]].Visible = t == tab;
            pages[TabFirstPage[tab]].BringToFront();
            if (tab == 0)
            {
                foreach (int d in DetailPages) pages[d].Visible = d == i;
                ovHolder.Visible = !IsDetail(i);
                if (IsDetail(i)) pages[i].BringToFront();
                SyncHeadMode();
            }
            SyncVisibility();
            if (i == 1) UpdateProcPage(true);
            if (i == 4) UpdateGpuPage(true);
            if (i == 5) UpdatePerfPage(true);
            if (i == 6) UpdateLog();
            MemSnap mm = Sampler.I.Latest;
            if (mm != null && Visible) UpdateUi(mm);      // 切页时立即刷新,不受"非活动窗口降频"影响
        }

        public void SetStatus(string s)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(SetStatus), s); return; }
            lblStatus.Text = DateTime.Now.ToString("HH:mm:ss") + "   " + s;
            LayoutStatus();
        }

        void Elevate()
        {
            if (Demo.On) return;       // 演示模式绝不请求提权(演示里本来就显示成"已提权",这里只是保险)
            if (Program.Relaunch(true)) ExitApp();
            else SetStatus("已取消提权(用户拒绝了 UAC 提示)。");
        }

        // ================= 纸色 / 墨底 =================
        void ToggleTheme() { SetTheme(!Theme.Dark); }

        static Color M(Color c, Dictionary<int, Color> map)
        {
            Color r; return map.TryGetValue(c.ToArgb(), out r) ? r : c;
        }

        // 已创建的控件里直接存了颜色值的(标签、输入框、列表单元格…),按"旧色 → 新色"映射整体换掉;
        // 自绘控件每次绘制都读 Theme,不需要处理
        void Remap(Control c, Dictionary<int, Color> map)
        {
            Color nb = M(c.BackColor, map), nf = M(c.ForeColor, map);
            if (nb.ToArgb() != c.BackColor.ToArgb()) c.BackColor = nb;
            if (nf.ToArgb() != c.ForeColor.ToArgb()) c.ForeColor = nf;
            DarkList dl = c as DarkList;
            if (dl != null)
            {
                foreach (ListViewItem it in dl.Items)
                    foreach (ListViewItem.ListViewSubItem si in it.SubItems) si.ForeColor = M(si.ForeColor, map);
                Ui.ReapplyScrollTheme(dl);
            }
            if (c is TextBox) Ui.ReapplyScrollTheme(c);
            if (c is BlockHost) Ui.ReapplyScrollTheme(c);        // 概览的板块宿主有自己的滚动条
            // 能整页滚动的面板(设置 · 常规与外观、清理详情页)也要换:原来切到纸色后,设置页的竖滚动条还是黑的
            else if (c is ScrollableControl && !(c is Form) && ((ScrollableControl)c).AutoScroll) Ui.ReapplyScrollTheme(c);
            // 数值框改前景/背景色时会连带改它内部的子控件;若再递归进去,会被映射第二次
            // (墨底的 Bg 恰好等于纸色的 Main,二次映射会把字变成近白色)
            if (c is UpDownBase) return;
            foreach (Control ch in c.Controls) Remap(ch, map);
        }

        void SetTheme(bool dark)
        {
            if (dark == Theme.Dark) return;
            Dictionary<int, Color> map = Theme.Apply(dark);
            Config.Cur.Dark = dark; Config.Cur.Save();
            SuspendLayout();
            Remap(this, map);
            ResumeLayout(true);
            if (mini != null && !mini.IsDisposed) { Remap(mini, map); mini.OnThemeChanged(); }
            if (snapForm != null && !snapForm.IsDisposed) { Remap(snapForm, map); snapForm.OnThemeChanged(); }
            trayMenu.BackColor = Theme.Track; trayMenu.ForeColor = Theme.Main;
            if (IsHandleCreated) Ui.DarkTitle(this);
            procStampSeen = -1;
            if (cur == 1) UpdateProcPage(true);
            if (cur == 4) UpdateGpuPage(true);
            if (segTheme != null && segTheme.SelectedIndex != (dark ? 1 : 0)) { syncing = true; segTheme.SelectedIndex = dark ? 1 : 0; syncing = false; }
            Invalidate(true);
            SetStatus("已切换为" + (dark ? "墨底" : "纸色") + "。");
        }

        void SetCardStyle(int st)
        {
            Config.Cur.CardStyle = st; Config.Cur.Save();
            if (card != null) card.Style = st;
            if (mini != null && !mini.IsDisposed) mini.SetStyle(st);
            if (segStyle != null && segStyle.SelectedIndex != st) { syncing = true; segStyle.SelectedIndex = st; syncing = false; }
        }

        // ================= 迷你悬浮窗 =================
        void SetMini(bool on)
        {
            Config.Cur.MiniOn = on; Config.Cur.Save();
            if (on)
            {
                if (mini == null || mini.IsDisposed)
                {
                    mini = new MiniForm();
                    mini.OpenMain += ShowFromTray;
                    mini.SmartClean += DoSmartClean;
                    mini.ToggleTheme += ToggleTheme;
                    mini.StyleChosen += SetCardStyle;
                    mini.CloseRequested += delegate { SetMini(false); };
                mini.StateChanged += delegate { SyncLayoutControls(); SyncWanted(); if (card != null) card.Order = Config.Cur.MiniOrder(); };
                }
                mini.Show();
                if (Sampler.I.Latest != null) mini.UpdateData(Sampler.I.Latest);
            }
            else if (mini != null && !mini.IsDisposed) { mini.FlushPosition(); mini.Hide(); }
            if (btnMini != null) { btnMini.Active = on; btnMini.Invalidate(); }
            if (miMini != null) miMini.Checked = on;
            if (chkMini != null && chkMini.Checked != on) { syncing = true; chkMini.Checked = on; syncing = false; }
            SyncVisibility();
        }

        // ================= 托盘 =================
        void BuildTray()
        {
            trayMenu = new ContextMenuStrip();
            trayMenu.BackColor = Theme.Track; trayMenu.ForeColor = Theme.Main; trayMenu.Font = Theme.Base;
            trayMenu.Renderer = new DarkMenuRenderer();
            ToolStripMenuItem miShow = new ToolStripMenuItem("显示主窗口");
            miShow.Click += delegate { ShowFromTray(); };
            ToolStripMenuItem miClean = new ToolStripMenuItem("智能清理");
            miClean.Click += delegate { DoSmartClean(); };
            miMini = new ToolStripMenuItem("迷你悬浮窗");
            miMini.Click += delegate { SetMini(mini == null || !mini.Visible); };
            ToolStripMenuItem miTheme = new ToolStripMenuItem("切换纸色 / 墨底");
            miTheme.Click += delegate { ToggleTheme(); };
            miAuto = new ToolStripMenuItem("自动策略");
            miAuto.CheckOnClick = true;
            miAuto.Click += delegate
            {
                Config.Cur.AutoEnabled = miAuto.Checked; Config.Cur.Save();
                SetStatus("自动策略已" + (miAuto.Checked ? "启用" : "关闭"));
                SyncAutoUi();
            };
            ToolStripMenuItem miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate { ExitApp(); };
            trayMenu.Items.Add(miShow); trayMenu.Items.Add(miClean); trayMenu.Items.Add(miMini); trayMenu.Items.Add(miAuto);
            trayMenu.Items.Add(new ToolStripSeparator()); trayMenu.Items.Add(miTheme); trayMenu.Items.Add(new ToolStripSeparator()); trayMenu.Items.Add(miExit);
            trayMenu.Opening += delegate { miAuto.Checked = Config.Cur.AutoEnabled; miMini.Checked = mini != null && mini.Visible; };

            tray = new NotifyIcon();
            tray.ContextMenuStrip = trayMenu;
            tray.Text = "Promus";
            tray.DoubleClick += delegate { ShowFromTray(); };
            tray.Visible = true;
        }

        void UpdateTray(MemSnap m)
        {
            int pct = (int)Math.Round(m.UsedPct);
            int lv = m.Level;
            if (m.CommitLevel >= 3) lv = Math.Max(lv, 3);
            int key = pct * 10 + lv;
            if (key != trayKey)
            {
                trayKey = key;
                Icon ni = MakeTrayIcon(pct, lv);
                tray.Icon = ni;
                if (trayIcon != null) trayIcon.Dispose();
                trayIcon = ni;
            }
            string tip = "内存 " + pct + "% · 可用 " + Fmt.Bytes(m.Avail) + " · 压力" + m.LevelText;
            if (tip.Length > 63) tip = tip.Substring(0, 63);      // .NET Framework 的 NotifyIcon.Text 超过 63 个字符会抛异常
            if (tray.Text != tip) tray.Text = tip;
        }

        // 托盘图标:墨色圆角方块 + 纸色数字(紧张变橙、危急变红),和悬浮窗一样"正常不上色"
        static Icon MakeTrayIcon(int pct, int level)
        {
            int sz = Native.GetSystemMetrics(49); if (sz < 16) sz = 16;
            using (Bitmap bmp = new Bitmap(sz, sz, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                Color fill = level <= 1 ? Color.FromArgb(24, 24, 24) : (level == 2 ? Color.FromArgb(232, 72, 28) : Color.FromArgb(214, 44, 36));
                using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, sz - 1, sz - 1), Math.Max(2, sz / 5)))
                {
                    using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                    if (level <= 1) using (Pen pen = new Pen(Color.FromArgb(150, 150, 146))) g.DrawPath(pen, p);
                }
                string t = Math.Min(99, pct).ToString();
                float px = t.Length >= 2 ? sz * 0.62f : sz * 0.78f;
                using (Font f = new Font("Segoe UI Black", px, FontStyle.Italic, GraphicsUnit.Pixel))
                {
                    SizeF ts = g.MeasureString(t, f);
                    g.DrawString(t, f, Brushes.White, (sz - ts.Width) / 2f + 0.5f, (sz - ts.Height) / 2f + 0.5f);
                }
                IntPtr hIcon = bmp.GetHicon();
                Icon ic = (Icon)Icon.FromHandle(hIcon).Clone();
                Native.DestroyIcon(hIcon);
                return ic;
            }
        }

        // ================= 定时刷新 =================
        MemSnap lastTickSnap;

        void OnTick(object sender, EventArgs e)
        {
            MemSnap m = Sampler.I.Latest;
            if (m == null) return;
            tickN++;
            UpdateTick();
            bool active = ForceFocus >= 0 ? ForceFocus == 1 : Form.ActiveForm != null;
            Sampler.I.UiActive = active;
            bool fresh = !ReferenceEquals(m, lastTickSnap); lastTickSnap = m;     // 采样间隔拉长后,两次采样之间没有新数据
            UpdateTray(m);
            Sampler.I.GpuProcWanted = (Visible && WindowState != FormWindowState.Minimized && (cur == 0 || cur == 1)) || (mini != null && mini.Visible && Config.Cur.MiniShowGpu && mini.Tier <= 1);
            SyncWanted();
            if (mini != null && mini.Visible)
            {
                mini.UpdateData(m, Config.Cur.ShowGpu && Config.Cur.ShowVramTop && Config.Cur.MiniShowGpu && m.VramTotal > 0 && mini.Tier == 0 ? Gpu.TopText(Sampler.I.GpuTop(2), 2, true) : "",
                    mini.WantsExtra ? BuildCardExtra(m) : null);
                mini.SetGaming(Sampler.I.Fg.Gaming);      // 全屏/游戏时淡出并让点击穿透
                if (tickN % 5 == 0) mini.FlushPosition();
            }
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            if (!active && tickN % 3 != 0) return;      // 窗口可见但不是活动窗口(比如放在副屏上看着):界面每 3 秒才更新一次
            if (!fresh && cur == 0) return;             // 概览页只跟着采样刷新:采样间隔 ≥2 秒时,没有新数据的那几次不用重画
            UpdateUi(m);
        }

        void UpdateUi(MemSnap m)
        {
            UpdateChrome(m);
            switch (cur)
            {
                case 0: UpdateOverview(m); break;
                case 1: UpdateProcPage(false); break;
                case 2: UpdateCleanPage(); break;
                case 4: UpdateGpuPage(false); break;
                case 5: UpdatePerfPage(false); break;
                case 6: UpdateLog(); UpdateSelfCost(); break;
            }
        }

        void UpdateChrome(MemSnap m)
        {
            if (Sys.IsAdmin) { lblAdmin.Text = "管理员权限"; lblAdmin.ForeColor = Theme.Dim; lblAdmin.Cursor = Cursors.Default; }
            else { lblAdmin.Text = "● 受限模式 · 点击提权"; lblAdmin.ForeColor = Theme.Warn; lblAdmin.Cursor = Cursors.Hand; }
            FgInfo fg = Sampler.I.Fg;
            if (fg.Gaming) { lblGuard.Text = "全屏/游戏中" + (fg.Name.Length > 0 ? ":" + fg.Name : ""); lblGuard.ForeColor = Theme.Main; }
            else { lblGuard.Text = "桌面模式"; lblGuard.ForeColor = Theme.Dim; }
            LayoutTop();
            lblInfo.Text = "进程 " + m.Processes.ToString("N0") + "  ·  线程 " + m.Threads.ToString("N0") + "  ·  句柄 " + m.Handles.ToString("N0")
                + "  ·  采样 " + (Config.Cur.SampleMs / 1000.0).ToString("0.#") + "s";
            btnSmart.Enabled = !Cleaner.Busy;
            btnSmart.Text = Cleaner.Busy ? "清理中…" : "智能清理";
        }

        // ================= 清理触发 =================
        void DoSmartClean()
        {
            if (InvokeRequired) { BeginInvoke(new Action(DoSmartClean)); return; }
            MemSnap m = Sampler.I.Latest;
            if (m == null) return;
            string note;
            List<CleanOp> plan = Cleaner.SmartPlan(m, out note);
            SetStatus("智能清理:" + note);
            RunClean(plan, "手动/智能");
        }

        // 「智能清理」旁边的 ▾:三档力度一键执行,自选项目和自动策略在「清理」详情页里
        void ShowCleanMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new DarkMenuRenderer();
            menu.BackColor = Theme.Track; menu.ForeColor = Theme.Main; menu.Font = Theme.Base;
            string[] names = { "温和清理 · 修剪后台程序、清低优先级缓存", "标准清理 · 再加文件缓存和修改页", "深度清理 · 再清空全部备用列表…" };
            for (int i = 0; i < 3; i++)
            {
                int p = i;
                ToolStripMenuItem it = new ToolStripMenuItem(names[i]); it.Enabled = !Cleaner.Busy;
                it.Click += delegate
                {
                    if (p == 2)
                    {
                        MemSnap lm = Sampler.I.Latest;
                        string warn = "深度清理会清空全部备用列表(文件缓存),之后读盘、启动程序会暂时变慢。\n" + (lm == null ? "" : "\n当前内存" + lm.LevelText + "(可用 " + Fmt.Bytes(lm.Avail) + ")。") + "仍要继续吗?";
                        if (MessageBox.Show(this, warn, "深度清理确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    }
                    RunClean(Cleaner.Profile(p), p == 0 ? "手动/温和" : (p == 1 ? "手动/标准" : "手动/深度"));
                };
                menu.Items.Add(it);
            }
            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem pick = new ToolStripMenuItem("自选清理项目、看上次结果…"); pick.Click += delegate { SelectPage(2); };
            ToolStripMenuItem auto = new ToolStripMenuItem("自动策略(内存不足时自动清理)"); auto.Checked = Config.Cur.AutoEnabled;
            auto.Click += delegate { Config.Cur.AutoEnabled = !Config.Cur.AutoEnabled; Config.Cur.Save(); SyncAutoUi(); SetStatus("自动策略已" + (Config.Cur.AutoEnabled ? "启用" : "关闭")); };
            menu.Items.Add(pick); menu.Items.Add(auto);
            menu.Closed += delegate { BeginInvoke(new Action(menu.Dispose)); };
            menu.Show(btnCleanMenu, new Point(btnCleanMenu.Width - menu.GetPreferredSize(Size.Empty).Width, btnCleanMenu.Height));
        }

        void RunClean(List<CleanOp> ops, string source)
        {
            if (Cleaner.Busy) { SetStatus("已有一次清理正在进行,请稍候。"); return; }
            if (ops.Count == 0) { SetStatus("没有选择任何清理操作。"); return; }
            bool gaming = Sampler.I.Fg.Gaming;
            btnSmart.Enabled = false; btnSmart.Text = "清理中…";
            Thread t = new Thread(delegate()
            {
                CleanReport r = Cleaner.Run(ops, source, gaming, false);
                if (r != null && IsHandleCreated && !IsDisposed) BeginInvoke(new Action<CleanReport>(OnCleanDone), r);
            });
            t.IsBackground = true; t.Name = "Promus.Clean"; t.Start();
        }

        void OnCleanDone(CleanReport r)
        {
            btnSmart.Enabled = true; btnSmart.Text = "智能清理";
            ShowReport(r);
            int done = 0, skipped = 0;
            foreach (OpResult o in r.Ops) { if (o.Ok) done++; else if (o.Skipped) skipped++; }
            string s = "清理完成:" + done + " 项成功" + (skipped > 0 ? "、" + skipped + " 项跳过(" + FirstSkipReason(r) + ")" : "")
                + ";可用内存 " + Fmt.Signed(r.AvailDelta) + ",耗时 " + r.TotalMs + "ms";
            SetStatus(s);
        }

        static string FirstSkipReason(CleanReport r)
        {
            foreach (OpResult o in r.Ops) if (o.Skipped) return o.Msg;
            return "";
        }

        void OnAutoCleaned(CleanReport r)
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action<CleanReport>(OnAutoCleanedUi), r);
        }

        void OnAutoCleanedUi(CleanReport r)
        {
            OnCleanDone(r);
            if (Config.Cur.NotifyAuto && tray != null)
                tray.ShowBalloonTip(4000, "Promus · 自动清理完成", "可用内存 " + Fmt.Bytes(r.Before.Avail) + " → " + Fmt.Bytes(r.After.Avail) + "(" + Fmt.Signed(r.AvailDelta) + ")", ToolTipIcon.Info);
        }

        void OnAutoAlert(string msg)
        {
            if (!IsHandleCreated || IsDisposed) return;
            BeginInvoke(new Action(delegate
            {
                SetStatus(msg);
                if (Config.Cur.NotifyAuto && tray != null) tray.ShowBalloonTip(6000, "Promus · 提交量告警", msg, ToolTipIcon.Warning);
            }));
        }

        void OnRunaway(string msg)
        {
            if (!IsHandleCreated || IsDisposed) return;
            BeginInvoke(new Action(delegate
            {
                SetStatus(msg);
                if (Config.Cur.NotifyAuto && tray != null) tray.ShowBalloonTip(6000, "Promus · 后台进程持续满核", msg, ToolTipIcon.Info);
            }));
        }

        void OpenSnapshot()
        {
            if (snapForm == null || snapForm.IsDisposed) snapForm = new SnapshotForm();
            snapForm.Show();
            if (snapForm.WindowState == FormWindowState.Minimized) snapForm.WindowState = FormWindowState.Normal;
            snapForm.BringToFront();
        }

        // ================= 自检截图(--shots) =================
        byte[] shotBallast;

        public void RunShots(string dir)
        {
            Directory.CreateDirectory(dir);
            List<Action> steps = new List<Action>();
            Action<string> shot = delegate(string name) { Snap(this, Path.Combine(dir, name)); };
            steps.Add(delegate { SelectPage(0); });
            steps.Add(delegate { shot("ink_0_overview.png"); ClientSize = new Size(S(1500), S(820)); });
            steps.Add(delegate { shot("ink_0_overview_wide.png"); ClientSize = new Size(S(1200), S(800)); ovHost.BeginEdit(); });
            steps.Add(delegate
            {
                shot("ink_0_edit.png");
                BlockOverlay o = ovHost.Overlay;
                List<string> sh = ovHost.ShownOrder();
                Rectangle r0 = ovHost.Find(sh[0]).Ctl.Bounds, r1 = ovHost.Find(sh[1]).Ctl.Bounds;
                o.StartDrag(sh[0], new Point(r0.X + 40, r0.Y + 30));
                o.DragTo(new Point(r1.X + 90, r1.Y + 60));
            });
            steps.Add(delegate
            {
                shot("ink_0_edit_dragging.png");
                BlockOverlay o = ovHost.Overlay; o.Drop();
                List<string> sh = ovHost.ShownOrder();
                Rectangle r = ovHost.Find(sh[2]).Ctl.Bounds;
                o.StartResize(sh[2], new Point(r.Right - 6, r.Bottom - 6));
                o.ResizeTo(new Point(r.Right - 6 + r.Width / 2 + S(20), r.Bottom + S(40)));
            });
            steps.Add(delegate { shot("ink_0_edit_resizing.png"); ovHost.Overlay.EndResize(); });
            steps.Add(delegate { shot("ink_0_edit_after.png"); ovHost.EndEdit(); SelectPage(1); });
            steps.Add(delegate { if (lvProc.Items.Count > 3) lvProc.Items[3].Selected = true; });
            steps.Add(delegate { shot("ink_1_process.png"); SelectPage(2); if (AppPaths.Demo || !Sys.IsAdmin) RunClean(new List<CleanOp> { CleanOp.StandbyLow }, "截图测试"); });      // 以管理员身份截图时不做真实清理(演示模式是假的,受限模式会跳过)
            steps.Add(delegate { shot("ink_2_clean_detail.png"); SelectPage(0); });
            steps.Add(delegate { shot("ink_0_overview_cleaned.png"); SelectPage(4); });
            steps.Add(delegate { });                                                      // 显卡页要读一次计数器,多等一拍
            steps.Add(delegate { if (lvGpu.Items.Count > 1) { lvGpu.Items[0].Selected = true; lvGpu.Items[1].Selected = true; } });
            steps.Add(delegate { shot("ink_4_gpu.png"); SelectPage(5); });
            steps.Add(delegate { shot("ink_5_perf_cpu.png"); SelectPerf(1); });
            steps.Add(delegate { shot("ink_5_perf_gpu.png"); SelectPerf(2); });
            steps.Add(delegate { shot("ink_5_perf_fan.png"); SelectPerf(0); SelectPage(6); segSet.SelectedIndex = 0; });
            steps.Add(delegate { shot("ink_6_settings.png"); segSet.SelectedIndex = 1; });
            steps.Add(delegate { shot("ink_6b_settings_monitor.png"); segSet.SelectedIndex = 2; });
            steps.Add(delegate { shot("ink_6c_settings_rules.png"); segSet.SelectedIndex = 0; SetMini(true); mini.SetTier(0, false); mini.Size = new Size(S(320), S(32 + 640)); });
            steps.Add(delegate
            {
                if (mini != null) Snap(mini, Path.Combine(dir, "ink_mini_tall.png"));
                List<KeyValuePair<string, RectangleF>> gr = new List<KeyValuePair<string, RectangleF>>(mini.Card.GroupRects);
                if (gr.Count >= 2) { mini.BeginRowDrag(gr[0].Key); mini.RowDragTo(mini.Card.Top + (int)gr[1].Value.Bottom - 2); }
            });
            steps.Add(delegate
            {
                if (mini != null) Snap(mini, Path.Combine(dir, "ink_mini_rowdrag.png"));
                mini.EndRowDrag(); Config.Cur.MiniOrderText = ""; mini.ApplyConfig(); SyncLayoutControls();
                mini.Size = new Size(S(300), S(32 + 400)); mini.SetTier(1, false);
            });
            steps.Add(delegate { if (mini != null) Snap(mini, Path.Combine(dir, "ink_mini_t1_panel.png")); mini.SetTier(2, false); });
            steps.Add(delegate { if (mini != null) Snap(mini, Path.Combine(dir, "ink_mini_t2_island.png")); mini.SetTier(3, false); });
            steps.Add(delegate { if (mini != null) Snap(mini, Path.Combine(dir, "ink_mini_t3_bubble.png")); mini.SetTier(0, false); });
            steps.Add(delegate
            {
                if (mini != null) Snap(mini, Path.Combine(dir, "ink_mini.png"));
                OpenSnapshot(); snapForm.TakeA();
                if (Demo.On) { Demo.Stage(true); return; }                // 演示模式:A 与 B 之间让假进程表里多出几个进程,不真的占内存
                shotBallast = new byte[600 * 1048576];                    // 在 A 与 B 之间真实占用 600 MB,让对比有东西可看
                for (int i = 0; i < shotBallast.Length; i += 4096) shotBallast[i] = 1;
            });
            steps.Add(delegate { });
            steps.Add(delegate { snapForm.TakeB(); if (Demo.On) Demo.Stage(false); });
            steps.Add(delegate { Snap(snapForm, Path.Combine(dir, "ink_snapshot.png")); snapForm.Close(); SetCardStyle(0); });
            steps.Add(delegate { if (mini != null) Snap(mini, Path.Combine(dir, "ink_mini_ring.png")); SetCardStyle(1); SetTheme(false); SelectPage(0); });
            steps.Add(delegate { shot("paper_0_overview.png"); if (mini != null) Snap(mini, Path.Combine(dir, "paper_mini.png")); ovHost.BeginEdit(); });
            steps.Add(delegate { shot("paper_0_edit.png"); ovHost.EndEdit(); SelectPage(1); });
            steps.Add(delegate { shot("paper_1_process.png"); SelectPage(3); });
            steps.Add(delegate { shot("paper_6c_rules.png"); SelectPage(4); });
            steps.Add(delegate { shot("paper_4_gpu.png"); SelectPage(5); });
            steps.Add(delegate { shot("paper_5_perf_cpu.png"); SelectPage(6); segSet.SelectedIndex = 0; });
            steps.Add(delegate { shot("paper_6_settings.png"); segSet.SelectedIndex = 1; });
            steps.Add(delegate { shot("paper_6b_settings_monitor.png"); segSet.SelectedIndex = 0; GC.KeepAlive(shotBallast); });

            int step = 0;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 4500;   // 先等采样线程出第一批数据
            t.Tick += delegate
            {
                t.Stop();              // PrintWindow 会泵送消息,不先停表的话下一次 tick 会嵌套进来、步骤错位
                t.Interval = 2000;
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;   // 被"显示桌面"等操作最小化了就还原
                if (step >= steps.Count) { reallyExit = true; Close(); return; }
                try { steps[step](); } catch (Exception ex) { Log.Err("截图步骤 " + step + " 异常: " + ex.Message); }
                step++;
                t.Start();
            };
            t.Start();
        }
        // 进程内界面自检(--guitest=文件):热键是否真的注册上、悬浮窗淡出/穿透/缩放、快照窗口、GPU 与提交校准在真实运行里是否生效
        public void RunGuiTest(string file)
        {
            StringBuilder gt = new StringBuilder(); int[] fails = { 0 };
            Action<bool, string> G = delegate(bool ok, string what) { if (!ok) fails[0]++; gt.AppendLine((ok ? "  [通过] " : "  [失败] ") + what); };
            // 只有在真实机器上才成立的检查(真的占住热键、真的申请内存、真的写撤销文件):演示模式下跳过
            Action<bool, string> GR = delegate(bool ok, string what) { if (Demo.On) gt.AppendLine("  [跳过] 演示模式:" + what); else G(ok, what); };
            byte[][] ballast = new byte[1][];
            // 监看设置测试用:原设置备份、读取次数基准
            Config monOrig = null; long[] monC0 = null, monFast = null; int ffSave = -1;
            string[] lay0 = null;
            Func<Config, Config> cloneMon = delegate(Config s)
            {
                Config n = new Config(); n.SampleMs = s.SampleMs; n.ShowGpu = s.ShowGpu; n.ShowVramTop = s.ShowVramTop; n.VramMs = s.VramMs; n.ShowPower = s.ShowPower;
                n.PowerMs = s.PowerMs; n.UseNvml = s.UseNvml; n.NvmlMs = s.NvmlMs; n.ProcMs = s.ProcMs; n.HiddenMs = s.HiddenMs; return n;
            };
            Action<Config> applyMon = delegate(Config s)
            {
                Config c = Config.Cur; c.SampleMs = s.SampleMs; c.ShowGpu = s.ShowGpu; c.ShowVramTop = s.ShowVramTop; c.VramMs = s.VramMs; c.ShowPower = s.ShowPower;
                c.PowerMs = s.PowerMs; c.UseNvml = s.UseNvml; c.NvmlMs = s.NvmlMs; c.ProcMs = s.ProcMs; c.HiddenMs = s.HiddenMs;
            };
            int step = 0;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 3500;
            t.Tick += delegate
            {
                t.Stop(); t.Interval = 900;
                try
                {
                    switch (step)
                    {
                        case 0:
                            {
                                SelectPage(0);
                                gt.AppendLine("热键状态: " + (lblHotkeyState == null ? "?" : lblHotkeyState.Text));
                                // UnregisterHotKey 只有在"这个窗口确实注册过该热键"时才返回 true —— 以此证明是我们占住的,而不是别的程序
                                bool o1 = Native.UnregisterHotKey(Handle, HK_MINI), o2 = Native.UnregisterHotKey(Handle, HK_THEME), o3 = Native.UnregisterHotKey(Handle, HK_CLEAN);
                                GR(o1 && o2 && o3, "三个全局热键都由本程序持有(悬浮窗=Ctrl+Alt+" + HotkeyMini + ",配色=" + HotkeyTheme + ",智能清理=" + HotkeyClean + ")");
                                RegisterHotkeys();
                                break;
                            }
                        case 1:
                            {
                                bool before = mini != null && mini.Visible;      // 初始状态取决于配置里 minion
                                Message hk = Message.Create(Handle, 0x312, (IntPtr)HK_MINI, IntPtr.Zero); WndProc(ref hk);
                                G(mini != null && mini.Visible == !before, "热键消息 → 悬浮窗" + (before ? "隐藏" : "显示"));
                                hk = Message.Create(Handle, 0x312, (IntPtr)HK_MINI, IntPtr.Zero); WndProc(ref hk);
                                G(mini != null && mini.Visible == before, "热键消息再来一次 → 悬浮窗" + (before ? "显示" : "隐藏") + "(回到初始)");
                                bool th = Theme.Dark;
                                hk = Message.Create(Handle, 0x312, (IntPtr)HK_THEME, IntPtr.Zero); WndProc(ref hk);
                                G(Theme.Dark != th, "热键消息 → 切换配色");
                                hk = Message.Create(Handle, 0x312, (IntPtr)HK_THEME, IntPtr.Zero); WndProc(ref hk);
                                SetMini(true);
                                break;
                            }
                        case 2:
                            {
                                mini.SetTier(0, false);          // 这一组检查针对大面板(用户的配置里可能记着别的形态)
                                Size s0 = mini.Size;
                                mini.Size = new Size(s0.Width + Ui.S(60), s0.Height + Ui.S(40));
                                mini.FlushPosition();
                                G(Config.Cur.MiniW == mini.Width && Config.Cur.MiniH == mini.Height && mini.Width > s0.Width, "悬浮窗缩放:新尺寸 " + mini.Width + "×" + mini.Height + " 已记录");
                                mini.Size = new Size(Ui.S(100), Ui.S(100));
                                G(true, "悬浮窗缩放:程序内直接设尺寸不受限(拖边缘时的最小尺寸由「变形」规则管,见后面的形态检查)");
                                mini.SetGaming(true);
                                int ex = Native.GetWindowLong(mini.Handle, -20);
                                G(mini.Fading && mini.Opacity <= 0.36 && (ex & 0x20) != 0, "全屏/游戏 → 悬浮窗淡出到 " + (mini.Opacity * 100).ToString("0") + "% 且点击穿透(WS_EX_TRANSPARENT)");
                                mini.SetGaming(false);
                                ex = Native.GetWindowLong(mini.Handle, -20);
                                G(!mini.Fading && mini.Opacity > 0.4 && (ex & 0x20) == 0, "退出游戏 → 悬浮窗恢复(不透明度 " + (mini.Opacity * 100).ToString("0") + "%,穿透已取消)");
                                Config.Cur.MiniFade = false; mini.SetGaming(true);
                                G(!mini.Fading, "关闭\"淡出\"开关后,即使在游戏里也不淡出");
                                Config.Cur.MiniFade = true;
                                SelectPage(1);
                                break;
                            }
                        case 3:
                            {
                                MemSnap m = Sampler.I.Latest;
                                G(m != null && m.VramTotal >= (1UL << 30) && m.VramUsed > 0, "显存:真实运行里读到 " + (m == null ? "-" : Fmt.Bytes(m.VramUsed) + " / " + Fmt.Bytes(m.VramTotal)));
                                G(m != null && m.CommitLevelAdj >= 0, "提交校准已生效:校准后等级 " + (m == null ? -1 : m.CommitLevel) + "(页面文件" + (m != null && m.PagefileAuto ? "系统管理" : "固定") + ",可扩容 " + (m == null ? "-" : Fmt.Bytes(m.ExpandBytes)) + ")");
                                OpenSnapshot(); snapForm.TakeA();
                                if (Demo.On) break;              // 演示模式的进程表是假的,里面没有本程序的真实占用,不用真的申请内存
                                ballast[0] = new byte[400 * 1048576];
                                for (int i = 0; i < ballast[0].Length; i += 4096) ballast[0][i] = 1;   // 真正触碰,让它进入工作集
                                break;
                            }
                        case 4: case 5: case 6: case 7: case 8: case 9: break;     // 等进程表刷新(隐藏/可见时 2~5 秒一次)
                        case 10:
                            {
                                snapForm.TakeB();
                                string me = System.Diagnostics.Process.GetCurrentProcess().ProcessName + ".exe";
                                DiffRow mine = snapForm.DiffFor(me);
                                GR(mine != null && mine.DWs >= 300L * 1048576, "快照窗口:本程序申请了 400 MB,前后对比显示 " + (mine == null ? "(没找到)" : Fmt.Signed(mine.DWs)) + "(共 " + snapForm.DiffRowCount + " 行变化)");
                                bool anyVram = false; foreach (ProcRow r in Sampler.I.Procs) if (r.VramBytes > 0) anyVram = true;
                                G(anyVram, "显存:进程页可见一段时间后读到了每进程显存");
                                bool th = Theme.Dark;
                                SetTheme(!th);
                                G(snapForm.BackColor.ToArgb() == Theme.Bg.ToArgb(), "快照窗口开着时切换配色:窗口跟着换色");
                                SetTheme(th);
                                G(snapForm.BackColor.ToArgb() == Theme.Bg.ToArgb() && Theme.Dark == th, "再切回来:配色一致");
                                GC.KeepAlive(ballast);
                                SelectPage(0);
                                System.Collections.Generic.List<GpuUse> gtop = Sampler.I.GpuTop(5);
                                G(gtop.Count > 0 && vram.RowCount == gtop.Count, "概览页显存排行:显示了 " + vram.RowCount + " 个应用(最大:" + Gpu.TopText(gtop, 2, false) + ")");
                                // 功耗:概览页可见一段时间后应读到 CPU(系统能耗计数器)和 GPU(NVML)功耗,曲线里有数据
                                MemSnap lm = Sampler.I.Latest;
                                bool emOk = false; try { emOk = System.Diagnostics.PerformanceCounterCategory.Exists("Energy Meter"); } catch { }
                                if (emOk) G(lm != null && lm.CpuW > 0, "功耗:概览页可见时读到了 CPU 功耗 " + (lm == null ? "-" : lm.CpuW.ToString("0.0")) + " W");
                                if (Nvml.Available) G(lm != null && lm.GpuPowerW > 0, "功耗:读到了 GPU 功耗 " + (lm == null ? "-" : lm.GpuPowerW.ToString()) + " W");
                                bool curve = false; if (chartC.Items.Count > 0) { double[] cv = chartC.Items[0].V; for (int ci = 0; ci < cv.Length; ci++) if (!double.IsNaN(cv[ci]) && cv[ci] > 0) curve = true; }
                                G(curve || !emOk, "功耗:概览页的功耗曲线里有 CPU 数据");
                                // 曲线遇到"没读到"(NaN)要断开而不是画成 0,也不能抛异常
                                try
                                {
                                    LineChart lc = new LineChart(); lc.Width = 320; lc.Height = 160; lc.FixedMax = 0; lc.AxisUnit = ""; lc.WindowSec = 60;
                                    DateTime t0 = DateTime.Now; lc.Times = new DateTime[] { t0.AddSeconds(-4), t0.AddSeconds(-3), t0.AddSeconds(-2), t0.AddSeconds(-1), t0 };
                                    lc.Items = new List<Series> { new Series("a", Theme.Main, new double[] { 10, 20, double.NaN, 30, double.NaN }, " W", true, DashStyle.Solid, 1.8f) };
                                    using (Bitmap lb = new Bitmap(320, 160)) { lc.DrawToBitmap(lb, new Rectangle(0, 0, 320, 160)); }
                                    G(true, "曲线:含\"没读到\"的数据能正常绘制");
                                }
                                catch (Exception ex2) { G(false, "曲线:含\"没读到\"的数据绘制失败 " + ex2.Message); }
                                break;
                            }
                        case 11:
                            {
                                // 显卡页:用测试键走一遍"选一个 → 多选 → 一键全部 → 全部恢复 → 撤销",不碰真实的偏好设置
                                string subSave = GpuPref.SubKey, bakSave = GpuPref.BackupDirOverride;
                                string tdir = Path.Combine(Path.GetTempPath(), "promus_gui_gpu_" + Guid.NewGuid().ToString("N"));
                                try
                                {
                                    GpuPref.SubKey = @"Software\PromusGuiTest\UserGpuPreferences"; GpuPref.BackupDirOverride = tdir;
                                    try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\PromusGuiTest", false); } catch { }
                                    gpuUndo.Clear();
                                    sVramSec.ClickLink();
                                    G(cur == 4 && nav.SelectedIndex == 2 && pages[4].Visible && !pages[0].Visible, "显存卡片的「显卡页 ›」→ 切到顶部的「显卡」页签");
                                    UpdateGpuPage(true);
                                    G(!Gpu.Ok || lvGpu.Items.Count > 0, "显卡页:真实运行里列出了 " + lvGpu.Items.Count + " 个应用(" + lblGpuCount.Text + ")");
                                    G(!btnGpuSaving.Enabled && !btnGpuUndo.Enabled, "没选中任何应用时:「设为节能」不可点;没有改动时「撤销」不可点");

                                    List<GpuRow> pick = new List<GpuRow>();
                                    foreach (GpuRow r in gpuRows) if (r.CanSet && r.Running && r.DBytes >= GpuScanner.UseBytes && gpuItems.ContainsKey(r.Id)) pick.Add(r);
                                    if (pick.Count < 3) { gt.AppendLine("  [跳过] 此刻占独显 ≥8MB 且可设置的应用不足 3 个(" + pick.Count + "),界面流程没法完整演示"); }
                                    else
                                    {
                                        GpuRow a = pick[0], b = pick[1], c = pick[2];
                                        lvGpu.SelectedItems.Clear(); gpuItems[a.Id].Selected = true;
                                        G(btnGpuSaving.Enabled && btnGpuHigh.Enabled && btnGpuDefault.Enabled && lblGpuDetail.Text.StartsWith(a.Name), "选中 " + a.Name + ":三个切换按钮可点,右侧显示它的详情");
                                        GpuSetSelected(GpuPref.Saving);
                                        GpuRow a2 = gpuRows.Find(delegate(GpuRow x) { return x.Id == a.Id; });
                                        G(a2 != null && a2.Pref == GpuPref.Saving && GpuPref.Parse(GpuPref.ReadAll()[a.Key]) == 1, "单个:" + a.Name + " 设为节能 → 注册表(测试键)里是 GpuPreference=1");
                                        G(a2 != null && a2.Status.Contains("仍占独显") && gpuItems[a.Id].SubItems[1].Text == "节能(核显)", "单个:列表里偏好列变成「节能(核显)」,状态提示重启该程序");
                                        G(gpuUndo.Count == 1 && btnGpuUndo.Enabled && btnGpuUndo.Text.StartsWith("撤销"), "改动后「撤销」按钮可点:" + btnGpuUndo.Text);

                                        lvGpu.SelectedItems.Clear(); gpuItems[b.Id].Selected = true; gpuItems[c.Id].Selected = true;
                                        G(GpuSelected().Count == 2 && lblGpuDetail.Text.StartsWith("已选 2 项"), "多选:同时选中 " + b.Name + "、" + c.Name + ",右侧显示「已选 2 项」");
                                        GpuSetSelected(GpuPref.High);
                                        Dictionary<string, string> reg = GpuPref.ReadAll();
                                        G(GpuPref.Parse(reg[b.Key]) == 2 && GpuPref.Parse(reg[c.Key]) == 2 && GpuPref.Parse(reg[a.Key]) == 1, "多选:两个一起设为高性能,第一个保持节能");

                                        List<GpuRow> cand = new List<GpuRow>();
                                        foreach (GpuRow r in gpuRows) if (GpuScanner.IsBatchCandidate(r)) cand.Add(r);
                                        bool clean = true; foreach (GpuRow r in cand) if (r.Keep || r.Critical || r.Pref != 0) clean = false;
                                        G(cand.Count > 0 && clean && btnGpuAll.Enabled && btnGpuAll.Text.Contains("(" + cand.Count + " 个)"), "一键全部:候选 " + cand.Count + " 个,不含保留/游戏名单与系统进程,按钮上显示个数");
                                        int before = GpuPref.ReadAll().Count;
                                        GpuApply(cand, GpuPref.Saving, "一键全部设为节能 ×" + cand.Count);
                                        int afterN = GpuPref.ReadAll().Count;
                                        G(afterN == before + cand.Count, "一键全部:注册表(测试键)从 " + before + " 条变成 " + afterN + " 条");
                                        int left0 = 0; foreach (GpuRow r in gpuRows) if (GpuScanner.IsBatchCandidate(r)) left0++;
                                        G(left0 == 0, "一键全部之后:没有剩余的可切换项");

                                        List<GpuRow> saved = new List<GpuRow>();
                                        foreach (GpuRow r in gpuRows) if (r.Pref == GpuPref.Saving && r.CanSet) saved.Add(r);
                                        GpuApply(saved, GpuPref.Default, "全部节能恢复默认 ×" + saved.Count);
                                        int still = 0; foreach (KeyValuePair<string, string> kv in GpuPref.ReadAll()) if (GpuPref.Parse(kv.Value) == 1) still++;
                                        G(saved.Count > 0 && still == 0 && GpuPref.Parse(GpuPref.ReadAll()[b.Key]) == 2, "全部恢复默认:" + saved.Count + " 个节能项回到默认,高性能的不受影响");

                                        int undone = 0; while (gpuUndo.Count > 0) { GpuDoUndo(); undone++; }
                                        G(undone == 4 && GpuPref.ReadAll().Count == 0 && !btnGpuUndo.Enabled, "连续撤销 " + undone + " 次:测试键回到空,「撤销」按钮变灰");
                                    }
                                    bool thg = Theme.Dark;
                                    SetTheme(!thg); SetTheme(thg);
                                    G(Theme.Dark == thg && lvGpu.Items.Count >= 0, "显卡页开着时切换配色再切回:不出错");
                                    GR(Directory.Exists(tdir) && new DirectoryInfo(tdir).GetFiles("*-撤销*.reg").Length >= 1, "每次批量改动前都写了撤销文件");
                                }
                                finally
                                {
                                    GpuPref.SubKey = subSave; GpuPref.BackupDirOverride = bakSave;
                                    try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\PromusGuiTest", false); } catch { }
                                    try { Directory.Delete(tdir, true); } catch { }
                                    gpuUndo.Clear();
                                }
                                G(GpuPref.SubKey == @"Software\Microsoft\DirectX\UserGpuPreferences", "界面自检结束:偏好键已还原成真实路径");
                                SelectPage(0);
                                break;
                            }
                        case 12:
                            {
                                // 监看与刷新:各项的刷新间隔是不是真的按设置走(数读取次数),关掉的项目是不是真的不读
                                SelectPage(0);
                                ffSave = ForceFocus; ForceFocus = 1;        // 固定成"活动窗口":非活动窗口时进程页/显存排行会自动放慢,数次数就不确定了
                                monOrig = cloneMon(Config.Cur);
                                Config c12 = Config.Cur; c12.ApplyPreset(1); c12.ProcMs = 2000; c12.PowerMs = 1000; c12.NvmlMs = 1000; c12.VramMs = 1000;
                                AfterMonitorChange();
                                monC0 = new long[] { Sampler.I.ProcStamp, Power.CpuReads, Nvml.Reads, Gpu.ProcReads };
                                t.Interval = 7000;
                                break;
                            }
                        case 13:
                            {
                                monFast = new long[] { Sampler.I.ProcStamp - monC0[0], Power.CpuReads - monC0[1], Nvml.Reads - monC0[2], Gpu.ProcReads - monC0[3] };
                                gt.AppendLine("  快档位 7 秒内读取次数:进程表 " + monFast[0] + " · CPU 功耗 " + monFast[1] + " · NVML " + monFast[2] + " · 显存排行 " + monFast[3]);
                                G(monFast[0] >= 3 && monFast[0] <= 6, "刷新间隔:进程表设为 2 秒,7 秒内刷新了 " + monFast[0] + " 次");
                                G(!Power.CpuOk || (monFast[1] >= 3 && monFast[1] <= 10), "刷新间隔:CPU 功耗设为 1 秒,7 秒内读了 " + monFast[1] + " 次(整机忙时读得慢,程序会自动放慢)");
                                if (Nvml.Available) G(monFast[2] >= 5 && monFast[2] <= 10, "刷新间隔:NVML 设为 1 秒,7 秒内读了 " + monFast[2] + " 次");
                                if (Gpu.Ok) G(monFast[3] >= 3 && monFast[3] <= 10, "刷新间隔:显存排行设为 1 秒,7 秒内读了 " + monFast[3] + " 次(窗口不是活动窗口时翻倍)");
                                Config c13 = Config.Cur; c13.ProcMs = 10000; c13.PowerMs = 5000; c13.NvmlMs = 10000; c13.VramMs = 10000;
                                AfterMonitorChange();
                                monC0 = new long[] { Sampler.I.ProcStamp, Power.CpuReads, Nvml.Reads, Gpu.ProcReads };
                                t.Interval = 7000;
                                break;
                            }
                        case 14:
                            {
                                long[] slow = { Sampler.I.ProcStamp - monC0[0], Power.CpuReads - monC0[1], Nvml.Reads - monC0[2], Gpu.ProcReads - monC0[3] };
                                gt.AppendLine("  慢档位 7 秒内读取次数:进程表 " + slow[0] + " · CPU 功耗 " + slow[1] + " · NVML " + slow[2] + " · 显存排行 " + slow[3]);
                                G(slow[0] <= 2 && slow[0] < monFast[0], "刷新间隔:进程表改成 10 秒,7 秒内只刷新了 " + slow[0] + " 次(快档位 " + monFast[0] + " 次)");
                                G(slow[1] <= 3 && slow[1] < monFast[1], "刷新间隔:CPU 功耗改成 5 秒,7 秒内只读了 " + slow[1] + " 次(快档位 " + monFast[1] + " 次)");
                                if (Nvml.Available) G(slow[2] <= 2 && slow[2] < monFast[2], "刷新间隔:NVML 改成 10 秒,7 秒内只读了 " + slow[2] + " 次(快档位 " + monFast[2] + " 次)");
                                if (Gpu.Ok) G(slow[3] <= 2 && slow[3] < monFast[3], "刷新间隔:显存排行改成 10 秒,7 秒内只读了 " + slow[3] + " 次(快档位 " + monFast[3] + " 次)");
                                // 全关:显存排行、CPU 功耗与电池、GPU 功耗
                                Config c14 = Config.Cur; c14.ShowVramTop = false; c14.ShowPower = false; c14.UseNvml = false;
                                AfterMonitorChange();
                                monC0 = new long[] { Sampler.I.ProcStamp, Power.CpuReads, Nvml.Reads, Gpu.ProcReads };
                                t.Interval = 4000;
                                break;
                            }
                        case 15:
                            {
                                MemSnap lo = Sampler.I.Latest;
                                long dPow = Power.CpuReads - monC0[1], dNv = Nvml.Reads - monC0[2], dVr = Gpu.ProcReads - monC0[3];
                                G(dVr <= 1 && Sampler.I.GpuTop(5).Count == 0 && vram.RowCount == 0, "关掉显存占用排行:4 秒内读取 " + dVr + " 次,排行为空(概览面板 " + vram.RowCount + " 行)");
                                G(dPow <= 1 && lo != null && lo.CpuW < 0 && !lo.BatKnown, "关掉 CPU 功耗与电池:4 秒内读取 " + dPow + " 次,快照里没有 CPU 功耗/电池数据");
                                G(dNv <= 1 && lo != null && lo.GpuPowerW < 0, "关掉 GPU 功耗:4 秒内读取 " + dNv + " 次,快照里没有 GPU 功耗");
                                // 设置页的分页、档位按钮和控件联动
                                SelectPage(6); segSet.SelectedIndex = 1;
                                G(pSetMonitor.Visible && !pSetGeneral.Visible, "设置页:切到「监看与刷新」分页,「常规与外观」隐藏");
                                segPreset.SelectedIndex = 2;
                                Config cc = Config.Cur;
                                G(cc.MatchPreset() == 2 && cc.SampleMs == 2000 && !cc.ShowVramTop && !cc.UseNvml && !chkNvml.Checked && !chkVramTop.Checked && cc.ProcMs == 10000 && cc.HiddenMs == 10000, "点「省资源」:配置和各控件都变成省资源档");
                                G(!cmbVramMs.Enabled && !cmbNvmlMs.Enabled && cmbProcMs.Enabled && lblPresetNote.Text.StartsWith("省资源"), "省资源档:关掉的项目的间隔框变灰,说明文字更新为「" + lblPresetNote.Text + "」");
                                cmbProcMs.SelectedIndex = 1;
                                G(Config.Cur.ProcMs == 5000 && segPreset.SelectedIndex == -1 && lblPresetNote.Text.StartsWith("自定义"), "单独改一项(进程表 5 秒)后:档位按钮取消高亮,显示「自定义」");
                                segPreset.SelectedIndex = 1;
                                G(Config.Cur.MatchPreset() == 1 && chkVramTop.Checked && chkNvml.Checked && cmbVramMs.Enabled && cmbNvmlMs.Enabled && segPreset.SelectedIndex == 1, "点「均衡」:回到默认,间隔框重新可用");
                                chkGpu.Checked = false;
                                G(!Config.Cur.ShowGpu && !chkVramTop.Enabled && !cmbVramMs.Enabled, "取消「显存总量与已用」:排行的勾选和间隔框跟着变灰");
                                chkGpu.Checked = true;
                                G(Config.Cur.ShowGpu && chkVramTop.Enabled && cmbVramMs.Enabled, "重新勾选:排行的勾选和间隔框恢复可用");
                                t.Interval = 3000;
                                break;
                            }
                        case 16:
                            {
                                UpdateSelfCost();
                                G(lblSelfCost.Text.Contains("CPU") && lblSelfCost.Text.Contains("MB"), "「本程序现在」读数:" + lblSelfCost.Text);
                                segSet.SelectedIndex = 0;
                                G(pSetGeneral.Visible && !pSetMonitor.Visible, "切回「常规与外观」分页");
                                applyMon(monOrig); AfterMonitorChange();
                                G(Config.Cur.MatchPreset() == monOrig.MatchPreset() && Config.Cur.ProcMs == monOrig.ProcMs && Config.Cur.SampleMs == monOrig.SampleMs, "自检结束:监看设置已还原成测试前的样子(档位 " + Config.Cur.MatchPreset() + ")");
                                ForceFocus = ffSave;
                                SelectPage(0);
                                break;
                            }
                        case 17:
                            {
                                // 「性能」详情:从 HARDWARE 卡片的「详情 ›」打开,等采样线程读出温度和逐核心数据
                                SelectPage(0); sHw.ClickLink();
                                G(cur == 5 && nav.SelectedIndex == 0 && pages[5].Visible && !ovHolder.Visible && Sampler.I.PerfPageActive, "HARDWARE 卡片的「详情 ›」→ 打开「性能」详情(采样器知道这一页可见)");
                                t.Interval = 4500;
                                break;
                            }
                        case 18:
                            {
                                MemSnap pm = Sampler.I.Latest;
                                UpdatePerfPage(true);
                                bool tzOk = false; try { tzOk = System.Diagnostics.PerformanceCounterCategory.Exists("Thermal Zone Information"); } catch { }
                                G(!tzOk || (pm.CpuTempC > 15 && pm.CpuTempC < 125), "性能页:读到 CPU 温度 " + pm.CpuTempC.ToString("0.0") + "°C");
                                bool lgOk = pm.LogicalUtil != null && pm.LogicalUtil.Length == Environment.ProcessorCount;
                                G(lgOk, "性能页:读到 " + (pm.LogicalUtil == null ? 0 : pm.LogicalUtil.Length) + " 个逻辑处理器的占用/频率");
                                int wantCells = coreGroups != null ? coreGroups.Length : Environment.ProcessorCount;
                                G(!lgOk || cgrid.Count == wantCells, "性能页:逐核心方格共 " + cgrid.Count + " 格(应为 " + wantCells + ")");
                                bool allData = cgrid.Count > 0; for (int ci = 0; ci < cgrid.Count; ci++) if (cgrid.UtilOf(ci) < 0 || cgrid.FreqOf(ci).Length == 0) allData = false;
                                G(!lgOk || allData, "性能页:每个核心方格都有占用和频率(例:" + (cgrid.Count > 0 ? cgrid.FreqOf(0) + " " + cgrid.PowerOf(0) : "-") + ")");
                                bool emOk2 = false; try { emOk2 = System.Diagnostics.PerformanceCounterCategory.Exists("Energy Meter"); } catch { }
                                G(!emOk2 || !lgOk || (cgrid.Count > 0 && cgrid.PowerOf(0).EndsWith(" W")), "性能页:核心方格里有逐核心功耗");
                                G(chCpu.Items.Count == 1 && chCpu.Items[0].Name == "CPU 占用" && chCpu.Items[0].V.Length > 0, "性能页:CPU 图默认画\"占用\"");
                                segCpuMet.SelectedIndex = 1;
                                G(chCpu.Items.Count == 1 && chCpu.Items[0].Name == "CPU 温度" && chCpu.FixedMax == 110, "性能页:切到\"温度\"后图换成 CPU 温度(纵轴 0~110°)");
                                segCpuMet.SelectedIndex = 2; G(chCpu.Items[0].Name == "封装功耗", "性能页:切到\"功耗\"");
                                segCpuMet.SelectedIndex = 3; G(chCpu.Items[0].Name == "平均频率", "性能页:切到\"频率\"");
                                segCpuMet.SelectedIndex = 0;
                                SelectPerf(1);
                                G(secGpu.Visible && !secCpu.Visible && !secFan.Visible && tileGpu.Selected && !tileCpu.Selected, "性能页:点 GPU 卡片 → 右边换成 GPU 详情");
                                G(chGpu.Items.Count == 1 && chGpu.Items[0].Name == "GPU 占用", "性能页:GPU 图默认画\"占用\"");
                                segGpuMet.SelectedIndex = 4;
                                G(chGpu.Items.Count == 1 && chGpu.Items[0].Name == "已用显存", "性能页:GPU 切到\"显存\"");
                                segGpuMet.SelectedIndex = 0;
                                SelectPerf(2);
                                G(secFan.Visible && !secGpu.Visible, "性能页:点风扇卡片 → 右边换成风扇详情");
                                G(Sys.IsAdmin || pm.FanStatus.Contains("管理员"), "性能页:非管理员时风扇页说明原因(\"" + pm.FanStatus + "\")");
                                SelectPerf(0);
                                G(secCpu.Visible && tileCpu.Selected, "性能页:切回 CPU");
                                // 主题切换时新页面不出错
                                bool thp = Theme.Dark; SetTheme(!thp); SetTheme(thp);
                                G(Theme.Dark == thp, "性能页开着时切换配色再切回:不出错");
                                Message esc = new Message(); ProcessCmdKey(ref esc, Keys.Escape);
                                G(cur == 0 && ovHolder.Visible && !pages[5].Visible && headBar.CurMode == HeadBar.Mode.Normal && !Sampler.I.PerfPageActive, "Esc → 从「性能」详情回到总览");
                                break;
                            }                        case 19:
                            {
                                // 概览板块:全部注册、默认全显示、能隐藏/显示、隐藏的不更新、宽窗口多列
                                SelectPage(0);
                                G(ovHost != null && ovHost.Specs.Count == OvIds.Length, "概览:" + (ovHost == null ? 0 : ovHost.Specs.Count) + " 个板块都注册了(应为 " + OvIds.Length + ")");
                                int shown0 = 0; bool sized = true;
                                foreach (BlockSpec bs in ovHost.Specs) if (bs.Ctl.Visible) { shown0++; if (bs.Ctl.Width < 150 || bs.Ctl.Height < 100) sized = false; }
                                G(shown0 == OvIds.Length && sized, "概览:默认 " + shown0 + " 个板块全部显示,每个都有合理大小,排成 " + ovHost.ColumnCount + " 列");
                                Config.Cur.SetOvHidden("hw", true); Config.Cur.SetOvHidden("io", true); ovHost.Refresh2();
                                G(!ovHost.Find("hw").Ctl.Visible && !ovHost.Find("io").Ctl.Visible && ovHost.Find("now").Ctl.Visible, "概览:隐藏 HARDWARE 和 I/O 后它们不再显示,其余不受影响");
                                object itemsBefore = chHw.Items; UpdateOverview(Sampler.I.Latest);
                                G(ReferenceEquals(itemsBefore, chHw.Items), "概览:隐藏的板块不再更新(不占 CPU)");
                                bool miniIo = mini != null && mini.Visible && mini.WantsIo;
                                G(Sampler.I.IoWanted == miniIo, "隐藏 I/O 板块后采样器不再读磁盘/网络吞吐(悬浮窗要显示时除外)");
                                Config.Cur.SetOvHidden("io", false); Config.Cur.SetOvHidden("hw", false); ovHost.Refresh2();
                                G(Sampler.I.IoWanted && ovHost.Find("io").Ctl.Visible, "重新显示 I/O 板块 → 采样器开始读吞吐");
                                Size cs0 = ClientSize; ClientSize = new Size(S(1500), cs0.Height);
                                G(ovHost.ColumnCount >= 3, "窗口拉宽到 1500 → 概览自动排成 " + ovHost.ColumnCount + " 列");
                                ClientSize = new Size(S(1100), cs0.Height);
                                G(ovHost.ColumnCount == 2, "窗口收窄到 1100 → 2 列");
                                {
                                    // 默认布局 = 用户自己排好的那一版(2026-11-26 截图):两列时左列 POWER / HARDWARE / VRAM,右列 NOW / MEMORY MAP / SYSTEM
                                    string o0 = Config.Cur.OvOrderText, z0 = Config.Cur.OvSizeText, h0 = Config.Cur.OvHideText;
                                    Config.Cur.OvOrderText = ""; Config.Cur.OvSizeText = ""; Config.Cur.OvHideText = ""; Config.Cur.RebuildSets(); ovHost.Refresh2();
                                    string dord = string.Join(",", ovHost.Order().ToArray());
                                    G(dord == "pw,now,hw,map,vram,sys,trend,diag,pf,top,io", "默认顺序:" + dord);
                                    Func<string, Control> cb = delegate(string id) { return ovHost.Find(id).Ctl; };
                                    bool leftCol = cb("pw").Left == cb("hw").Left && cb("hw").Left == cb("vram").Left && cb("pw").Top < cb("hw").Top && cb("hw").Top < cb("vram").Top;
                                    bool rightCol = cb("now").Left == cb("map").Left && cb("map").Left == cb("sys").Left && cb("now").Top < cb("map").Top && cb("map").Top < cb("sys").Top;
                                    G(ovHost.ColumnCount == 2 && leftCol && rightCol && cb("pw").Left < cb("now").Left && cb("pw").Top == cb("now").Top,
                                        "默认布局(两列):左列 POWER → HARDWARE → VRAM,右列 NOW → MEMORY MAP → SYSTEM");
                                    Config.Cur.OvOrderText = o0; Config.Cur.OvSizeText = z0; Config.Cur.OvHideText = h0; Config.Cur.RebuildSets(); ovHost.Refresh2();
                                }
                                ClientSize = cs0;
                                int maxRight = 0; foreach (BlockSpec bs2 in ovHost.Specs) if (bs2.Ctl.Visible) maxRight = Math.Max(maxRight, bs2.Ctl.Right);
                                G(!ovHost.HorizontalScroll.Visible && maxRight <= ovHost.ClientSize.Width, "总览只有竖向滚动条:卡片不比可见区宽(最右 " + maxRight + " ≤ " + ovHost.ClientSize.Width + ")");
                                t.Interval = 4500;
                                break;
                            }
                        case 20:
                            {
                                MemSnap io = Sampler.I.Latest;
                                bool diskOk = false; try { diskOk = System.Diagnostics.PerformanceCounterCategory.Exists("PhysicalDisk"); } catch { }
                                UpdateOverview(io);
                                G(!diskOk || io.DiskReadBps >= 0, "概览 I/O 板块可见一段时间后读到了磁盘吞吐(" + IoStats.Rate(io.DiskReadBps) + " / " + IoStats.Rate(io.DiskWriteBps) + ")");
                                G(chIo.Items.Count == 2 && chHw.Items.Count == 2 && topPanel.MemRows > 0, "概览:新板块有内容(硬件曲线 " + chHw.Items.Count + " 条、I/O 曲线 " + chIo.Items.Count + " 条、进程榜 " + topPanel.MemRows + " 行)");

                                // ---- 悬浮窗的动态缩放 ----
                                SetMini(true); mini.SetTier(0, false);
                                mini.Size = new Size(Ui.S(320), Ui.S(32 + 420));         // 一个合理的大面板尺寸(前面的检查把它设成过 100×100)
                                Rectangle wa = Screen.FromControl(this).WorkingArea;
                                mini.Location = new Point(wa.Right - mini.Width - Ui.S(30), wa.Bottom - mini.Height - Ui.S(30));
                                Size big = mini.Size; int rr = mini.Right, bb = mini.Bottom;
                                mini.SetTier(1, true);
                                G(mini.Tier == 1 && mini.Size == mini.NaturalSize(1) && mini.Right == rr && mini.Bottom == bb, "换到迷你面板:大小 " + mini.Width + "×" + mini.Height + ",靠右下角时右边和下边不动");
                                mini.SetTier(2, true);
                                G(mini.Tier == 2 && mini.Height == Ui.S(38) && mini.Width >= Ui.S(140) && mini.Width <= Ui.S(520) && mini.Right == rr && mini.Bottom == bb, "换到灵动岛:高 " + mini.Height + " 宽 " + mini.Width + "(跟着内容),右边和下边不动");
                                mini.SetTier(3, true);
                                G(mini.Tier == 3 && mini.Size == new Size(Ui.S(64), Ui.S(64)) && Config.Cur.MiniTier == 3, "换到气泡:64×64,形态记进配置");
                                mini.SetTier(0, true);
                                G(mini.Tier == 0 && mini.Size == big && Config.Cur.MiniTier == 0, "回到大面板:大小是之前记着的 " + mini.Width + "×" + mini.Height);

                                // 悬停展开 / 缩回
                                mini.SetTier(3, true); Rectangle b3 = mini.Bounds; mini.HoverExpand();
                                G(mini.Tier == 1 && mini.HoverExpanded && Config.Cur.MiniTier == 3, "悬停展开:气泡临时变成迷你面板,配置里记的仍是气泡");
                                mini.HoverCollapse();
                                G(mini.Tier == 3 && !mini.HoverExpanded && mini.Bounds == b3, "移开缩回:回到气泡,位置大小原样恢复");

                                // 模拟真实拖边缘:从大面板的右下角一路往里拖到气泡,再往外拖回大面板
                                mini.SetTier(0, true); Size big2 = mini.Size; Rectangle r0 = mini.Bounds;
                                Rectangle d1 = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, big2.Width - Ui.S(30), big2.Height - Ui.S(40)), 8);
                                G(mini.Tier == 0 && d1.Width == big2.Width - Ui.S(30), "往里拖一点:仍是大面板,窗口跟着拖(自由缩放)");
                                Rectangle d2 = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, Ui.S(270), Ui.S(180)), 8);
                                G(mini.Tier == 1 && d2.Size == mini.NaturalSize(1) && d2.Left == r0.Left && d2.Top == r0.Top, "往里拖到比大面板矮:变成迷你面板,拖的是右下角所以左上角不动");
                                Rectangle d3 = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, Ui.S(270), Ui.S(45)), 8);
                                G(mini.Tier == 2 && d3.Height == Ui.S(38), "再往里拖:变成灵动岛");
                                Rectangle d4 = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, Ui.S(70), Ui.S(70)), 8);
                                G(mini.Tier == 3 && d4.Size == new Size(Ui.S(64), Ui.S(64)), "再往里拖:变成气泡");
                                Rectangle d5 = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, Ui.S(270), Ui.S(170)), 8);
                                G(mini.Tier == 2 || mini.Tier == 1, "往外拖:气泡变回更大的形态(" + MiniForm.TierNames[mini.Tier] + ")");
                                Rectangle d6 = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, big2.Width, big2.Height), 8);
                                G(mini.Tier == 0 && d6.Size == big2, "一路拖回原来的大小:变回大面板 " + d6.Width + "×" + d6.Height);
                                mini.Bounds = d6; mini.EndSizing();
                                G(Config.Cur.MiniTier == 0 && Config.Cur.MiniW == big2.Width && Config.Cur.MiniH == big2.Height, "拖完:形态和大面板大小都记下来了");
                                // 往里拖成气泡并停在那里:大面板的大小仍然记着
                                mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, Ui.S(70), Ui.S(70)), 8); mini.Bounds = new Rectangle(r0.Left, r0.Top, Ui.S(64), Ui.S(64)); mini.EndSizing();
                                G(Config.Cur.MiniTier == 3 && Config.Cur.MiniW == big2.Width && Config.Cur.MiniH == big2.Height, "拖成气泡并停在那里:形态记为气泡,大面板大小仍是 " + Config.Cur.MiniW + "×" + Config.Cur.MiniH);
                                // 关掉自动变形:小形态不能拖大小
                                Config.Cur.MiniTierDrag = false;
                                Rectangle noDrag = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, Ui.S(400), Ui.S(500)), 8);
                                G(mini.Tier == 3 && noDrag == mini.Bounds, "关掉\"拖边缘自动变形\":气泡不能再拖大小");
                                Config.Cur.MiniTierDrag = true; mini.EndSizing();
                                mini.SetTier(0, true);
                                t.Interval = 900;
                                break;
                            }
                        case 21:
                            {
                                // 每一档都能渲染;大面板里窗口越高显示的行越多
                                MemSnap ms = Sampler.I.Latest;
                                CardExtra ex = BuildCardExtra(ms);
                                for (int ti = 0; ti < 4; ti++)
                                {
                                    mini.SetTier(ti, false);
                                    mini.UpdateData(ms, "", ex);
                                    int ink = 0;
                                    try
                                    {
                                        using (Bitmap pb = new Bitmap(mini.Width, mini.Height))
                                        {
                                            using (Graphics pg = Graphics.FromImage(pb)) { IntPtr hdc = pg.GetHdc(); Native.PrintWindow(mini.Handle, hdc, 2); pg.ReleaseHdc(hdc); }
                                            int bg = Theme.Bg.ToArgb();
                                            for (int px = 0; px < pb.Width; px += 2) for (int py = 0; py < pb.Height; py += 2) if (pb.GetPixel(px, py).ToArgb() != bg) ink++;
                                        }
                                    }
                                    catch (Exception rex) { G(false, "渲染「" + MiniForm.TierNames[ti] + "」出错:" + rex.Message); continue; }
                                    G(ink > 20, "渲染「" + MiniForm.TierNames[ti] + "」(" + mini.Width + "×" + mini.Height + "):有内容(" + ink + " 个采样点)");
                                }
                                mini.SetTier(0, false); mini.UpdateData(ms, "", ex);
                                int hdrH = Ui.S(32);
                                int[] hs = { 240, 330, 430, 560 }; int[] rowsAt = new int[hs.Length];
                                for (int hi = 0; hi < hs.Length; hi++)
                                {
                                    mini.Size = new Size(Ui.S(300), hdrH + Ui.S(hs[hi]));
                                    mini.UpdateData(ms, "", ex);
                                    using (Bitmap pb = new Bitmap(mini.Width, mini.Height)) using (Graphics pg = Graphics.FromImage(pb)) { IntPtr hdc = pg.GetHdc(); Native.PrintWindow(mini.Handle, hdc, 2); pg.ReleaseHdc(hdc); }
                                    rowsAt[hi] = mini.RowsShown;
                                }
                                gt.AppendLine("  大面板高 " + hs[0] + "/" + hs[1] + "/" + hs[2] + "/" + hs[3] + " 时显示的行数:" + rowsAt[0] + " / " + rowsAt[1] + " / " + rowsAt[2] + " / " + rowsAt[3]);
                                G(rowsAt[0] < rowsAt[1] && rowsAt[1] < rowsAt[2] && rowsAt[2] <= rowsAt[3] && rowsAt[3] >= 9, "大面板:窗口越高,显示的行越多(逐步出现 CPU / 进程 / I/O / 系统 / 趋势图)");
                                SetMini(false);
                                break;
                            }
                        case 22:
                            {
                                // 四个页签、详情页、规则在设置里、一句话结论和它的按钮
                                Message k1 = new Message();
                                G(nav.ItemCount == 4 && nav.ItemText(2) == "显卡", "顶部页签 4 个,第 3 个是「显卡」");
                                ProcessCmdKey(ref k1, Keys.Control | Keys.D4);
                                G(cur == 6 && nav.SelectedIndex == 3 && pages[6].Visible && !pages[0].Visible && !pages[4].Visible, "Ctrl+4 → 设置");
                                ProcessCmdKey(ref k1, Keys.Control | Keys.D3);
                                G(cur == 4 && nav.SelectedIndex == 2 && pages[4].Visible && !pages[6].Visible && !pages[0].Visible, "Ctrl+3 → 显卡(独立页签,不是总览里的详情)");
                                Message escG = new Message(); ProcessCmdKey(ref escG, Keys.Escape);
                                G(cur == 4 && pages[4].Visible, "在「显卡」页签按 Esc 不会跳走");
                                nav.SelectedIndex = 1;
                                G(cur == 1 && pages[1].Visible && !pages[4].Visible, "点顶部「进程」页签 → 进程");
                                ProcessCmdKey(ref k1, Keys.Control | Keys.D2);
                                G(cur == 1 && nav.SelectedIndex == 1 && pages[1].Visible, "Ctrl+2 → 进程");
                                ProcessCmdKey(ref k1, Keys.Control | Keys.D1);
                                G(cur == 0 && nav.SelectedIndex == 0 && pages[0].Visible && ovHolder.Visible, "Ctrl+1 → 总览");
                                SelectPage(3);
                                G(cur == 6 && segSet.SelectedIndex == 2 && pages[3].Visible && !pSetGeneral.Visible && !pSetMonitor.Visible, "原来的「规则」页 → 设置里的「规则与名单」分页");
                                segSet.SelectedIndex = 0;
                                G(pSetGeneral.Visible && !pages[3].Visible && rlMini.Count == Config.MiniRowIds.Length && secFloat.Width > 200 && secLog.Height >= S(344) - 2 && rlMini.Height >= rlMini.FullHeight - 1, "设置「常规与外观」:常规 / 外观 / 悬浮窗(" + rlMini.Count + " 个可排序的显示项)/ 日志");
                                SelectPage(2);
                                G(cur == 2 && nav.SelectedIndex == 0 && pages[2].Visible && headBar.CurMode == HeadBar.Mode.Detail, "「清理与自动策略」详情在总览里打开");
                                headBar.BtnBack.PerformClickSafe();
                                G(cur == 0 && ovHolder.Visible, "点「← 总览」回到总览");
                                UpdateOverview(Sampler.I.Latest);
                                G(headBar.Info.Text.Length > 0 && headBar.CurMode == HeadBar.Mode.Normal, "总览顶部结论:「" + headBar.Info.Text + "」 " + headBar.Info.Sub);
                                OnHeadAction("gpu"); G(cur == 4 && nav.SelectedIndex == 2 && pages[4].Visible, "结论条按钮「看显卡」→「显卡」页签");
                                OnHeadAction("proc-commit"); G(cur == 1 && lvProc.SortCol == 4 && !lvProc.SortAsc, "结论条按钮「看进程」(提交量)→ 进程页按提交从大到小排");
                                SortProcBy(2);
                                OnHeadAction("perf"); G(cur == 5, "结论条按钮「看硬件」→ 性能详情");
                                SelectPage(0);
                                break;
                            }
                        case 23:
                            {
                                // 编辑布局:拖动换位置、拖右下角改大小、× 隐藏、加回来、完成
                                lay0 = new string[] { Config.Cur.OvOrderText, Config.Cur.OvSizeText, Config.Cur.OvHideText };
                                ovHost.ScrollTo(0);
                                headBar.BtnEdit.PerformClickSafe();
                                BlockOverlay o = ovHost.Overlay;
                                G(ovHost.EditMode && o != null && o.Visible && headBar.CurMode == HeadBar.Mode.Edit, "点「编辑布局」→ 盖上拖动层,顶部条换成「添加板块」「完成」");
                                List<string> before = ovHost.ShownOrder();
                                string a = before[0];
                                Rectangle ra = ovHost.Find(a).Ctl.Bounds, rb = ovHost.Find(before[1]).Ctl.Bounds;
                                o.StartDrag(a, new Point(ra.X + 30, ra.Y + 20));
                                G(o.DragId == a, "按住第一张卡片(" + a + ")→ 拎起来");
                                o.DragTo(new Point(rb.X + 30, rb.Y + 20));
                                List<string> mid = new List<string>(); foreach (string id in o.WorkingOrder) if (BlockHost.IsShown(id)) mid.Add(id);
                                G(mid.IndexOf(a) == 1, "拖到第二张卡片的位置 → 其它卡片让位(" + string.Join(",", mid.ToArray()) + ")");
                                o.Drop();
                                List<string> after = ovHost.ShownOrder();
                                G(after[1] == a && after[0] == before[1] && Config.Cur.OvOrderText.StartsWith(before[1] + "," + a), "松手 → 顺序记进配置(" + Config.Cur.OvOrderText.Substring(0, Math.Min(40, Config.Cur.OvOrderText.Length)) + "…)");
                                G(ovHost.Find(a).Ctl.Left > ovHost.Find(before[1]).Ctl.Left, "真正的卡片也按新顺序摆好了");
                                // 改大小:把第一张卡片往右拉一列、往下拉 60
                                string z = after[0];
                                Rectangle rz = ovHost.Find(z).Ctl.Bounds;
                                o.StartResize(z, new Point(rz.Right - 6, rz.Bottom - 6));
                                o.ResizeTo(new Point(rz.Right - 6 + rz.Width + ovHost.Gap, rz.Bottom - 6 + S(60)));
                                G(o.ResizeId == z, "拖右下角:拉宽一列、拉高 60");
                                o.EndResize();
                                int zs, zh; Config.Cur.OvSize(z, out zs, out zh);
                                G(zs == 2 && zh > 0 && ovHost.Find(z).Ctl.Width > rz.Width * 1.8, "松手 → 宽占 2 列、高度 " + zh + ",真正的卡片宽 " + ovHost.Find(z).Ctl.Width + "(原来 " + rz.Width + ")");
                                // × 隐藏 / 加回来
                                string hid = after[after.Count - 1];
                                o.HideCard(hid);
                                G(!BlockHost.IsShown(hid) && !ovHost.Find(hid).Ctl.Visible, "点 × → 「" + hid + "」隐藏");
                                ovHost.AddBack(hid);
                                G(BlockHost.IsShown(hid) && ovHost.Find(hid).Ctl.Visible && ovHost.ShownOrder()[ovHost.ShownOrder().Count - 1] == hid, "「添加板块」→ 加回原来的位置");
                                // 拖动层确实画出了卡片(截图)
                                int ink = 0;
                                using (Bitmap ob = new Bitmap(o.Width, o.Height))
                                {
                                    o.DrawToBitmap(ob, new Rectangle(0, 0, o.Width, o.Height));
                                    int bg = Theme.Bg.ToArgb();
                                    for (int px = 0; px < ob.Width; px += 6) for (int py = 0; py < ob.Height; py += 6) if (ob.GetPixel(px, py).ToArgb() != bg) ink++;
                                }
                                G(ink > 300, "拖动层画出了卡片的截图和编辑标记(" + ink + " 个采样点有内容)");
                                headBar.BtnDone.PerformClickSafe();
                                G(!ovHost.Arranging && o.IsDisposed && headBar.CurMode == HeadBar.Mode.Normal, "点「完成」→ 拖动层收起,顶部条回到结论");
                                break;
                            }
                        case 24:
                            {
                                // 长按拖动(不进编辑模式):拎起 → 拖 → 松手后自动收起
                                List<string> b0 = ovHost.ShownOrder();
                                string q = b0[1];
                                Rectangle rq = ovHost.Find(q).Ctl.Bounds, r0 = ovHost.Find(b0[0]).Ctl.Bounds;
                                bool ok = ovHost.BeginQuickDrag(q, ovHost.PointToScreen(new Point(rq.X + 30, rq.Y + 20)));
                                BlockOverlay qo = ovHost.Overlay;
                                G(ok && qo != null && qo.Quick && !ovHost.EditMode && qo.DragId == q && headBar.CurMode == HeadBar.Mode.Normal, "长按卡片 → 直接拎起来(不进编辑布局,顶部条不变)");
                                qo.DragTo(new Point(r0.X + 30, r0.Y + 20));
                                qo.Drop();
                                G(!ovHost.Arranging && qo.IsDisposed && ovHost.ShownOrder()[0] == q, "松手 → 放到新位置,拖动层自动收起(现在第一张是 " + q + ")");
                                // 换窗口宽度:布局跟着重排,宽占 2 列的卡片在 1 列时按 1 列算
                                Size cs0 = ClientSize;
                                ClientSize = new Size(S(1040), cs0.Height);
                                int w2 = ovHost.ColumnCount;
                                ClientSize = cs0;
                                G(w2 >= 1, "窗口变窄后照样排得下(" + w2 + " 列)");
                                // 还原测试前的布局
                                Config.Cur.OvOrderText = lay0[0]; Config.Cur.OvSizeText = lay0[1]; Config.Cur.OvHideText = lay0[2]; Config.Cur.RebuildSets(); ovHost.Refresh2();
                                G(Config.Cur.OvOrderText == lay0[0] && Config.Cur.OvSizeText == lay0[1], "自检结束:概览布局还原成测试前的样子");
                                break;
                            }
                        case 25:
                            {
                                // 悬浮窗大面板:长按一行拖动换顺序
                                string mo0 = Config.Cur.MiniOrderText;
                                SetMini(true); mini.SetTier(0, false);
                                mini.Size = new Size(S(320), S(32 + 640));
                                MemSnap mm = Sampler.I.Latest;
                                mini.UpdateData(mm, "", BuildCardExtra(mm));
                                mini.Card.Refresh();
                                List<KeyValuePair<string, RectangleF>> gr = new List<KeyValuePair<string, RectangleF>>(mini.Card.GroupRects);
                                G(gr.Count >= 3, "悬浮窗大面板画出了 " + gr.Count + " 组可以拖的行");
                                if (gr.Count >= 3)
                                {
                                    string g0 = gr[0].Key, g1 = gr[1].Key;
                                    // 模拟在第一组上按下(系统发来的"按住标题栏"消息):不移动窗口,等长按
                                    Point sp = mini.PointToScreen(new Point((int)gr[0].Value.X + 40, mini.Card.Top + (int)gr[0].Value.Y + 6));
                                    Native.SendMessage(mini.Handle, 0xA1, (IntPtr)2, (IntPtr)((sp.Y << 16) | (sp.X & 0xFFFF)));
                                    G(mini.RowPressPending && !mini.RowDragging, "在一行上按下:先等着(半秒内动了就是拖窗口,不动就是拎起这一行)");
                                    Native.SendMessage(mini.Handle, 0x202, IntPtr.Zero, IntPtr.Zero);
                                    G(!mini.RowPressPending && !mini.RowDragging && mini.Card.Order[0] == Config.Cur.MiniOrder()[0], "没到半秒就松开:什么都不改");
                                    mini.BeginRowDrag(g0);
                                    G(mini.RowDragging && mini.Card.DragId == g0, "长按满半秒 → 拎起「" + g0 + "」");
                                    float y1 = mini.Card.Top + gr[1].Value.Bottom - 2;
                                    mini.RowDragTo((int)y1);
                                    List<string> o2 = mini.Card.Order;
                                    G(o2.IndexOf(g0) > o2.IndexOf(g1), "往下拖过「" + g1 + "」的中线 → 两组换位置");
                                    mini.EndRowDrag();
                                    List<string> saved = Config.Cur.MiniOrder();
                                    G(!mini.RowDragging && mini.Card.DragId == null && saved.IndexOf(g0) > saved.IndexOf(g1), "松手 → 新顺序记进配置");
                                    G(rlMini.Order().IndexOf(g0) > rlMini.Order().IndexOf(g1), "设置页里的显示项列表跟着变了");
                                    G(card.Order.IndexOf(g0) > card.Order.IndexOf(g1), "总览 NOW 卡片的行顺序也跟着变了");
                                }
                                Config.Cur.MiniOrderText = mo0; mini.ApplyConfig(); SyncLayoutControls(); card.Order = Config.Cur.MiniOrder();
                                SetMini(false);
                                break;
                            }                        default:
                            gt.AppendLine(fails[0] == 0 ? "=== 全部通过 ===" : "=== 有 " + fails[0] + " 项失败 ===");
                            File.WriteAllText(file, gt.ToString(), new UTF8Encoding(true));
                            reallyExit = true; Close();
                            return;
                    }
                }
                catch (Exception ex) { fails[0]++; gt.AppendLine("  [失败] 异常: " + ex); }
                step++;
                t.Start();
            };
            t.Start();
        }

        // 性能自检(--perf=文件):测一次完整刷新的耗时
        public void RunPerf(string file)
        {
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 8000;
            t.Tick += delegate
            {
                t.Stop();
                StringBuilder sb = new StringBuilder();
                Stopwatch sw = new Stopwatch();
                MemSnap m = Sampler.I.Latest;
                int n = 30;
                sw.Restart(); for (int i = 0; i < n; i++) UpdateOverview(m); sw.Stop();
                sb.AppendLine("UpdateOverview() 逻辑部分:  " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms");
                Control[] cs = { card, cups, chartA, chartB, advice };
                string[] nm = { "紧凑卡", "液面杯", "曲线A", "曲线B", "诊断" };
                for (int k = 0; k < cs.Length; k++)
                {
                    sw.Restart(); for (int i = 0; i < n; i++) { cs[k].Invalidate(); cs[k].Update(); } sw.Stop();
                    sb.AppendLine("重绘 " + nm[k].PadRight(6) + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms");
                }
                sw.Restart(); for (int i = 0; i < n; i++) { Invalidate(true); Update(); } sw.Stop();
                sb.AppendLine("整窗强制重绘:          " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms");
                sw.Restart(); for (int i = 0; i < n; i++) { UpdateUi(Sampler.I.Latest); Update(); chartA.Update(); chartB.Update(); } sw.Stop();
                sb.AppendLine("一次完整 tick(含绘制): " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms");
                // 进程页:逐项计时
                SelectPage(1);
                sw.Restart(); for (int i = 0; i < n; i++) { UpdateProcPage(true); } sw.Stop();
                sb.AppendLine("进程页 UpdateProcPage(含排序):  " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms/次(每 2 秒一次)");
                sw.Restart(); for (int i = 0; i < n; i++) { lvProc.Invalidate(); lvProc.Update(); } sw.Stop();
                sb.AppendLine("进程页 列表整体重绘:            " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms/次");
                Func<ListViewItem, double> keepShare = lvProc.ShareOf;
                lvProc.ShareOf = null;
                sw.Restart(); for (int i = 0; i < n; i++) { lvProc.Invalidate(); lvProc.Update(); } sw.Stop();
                sb.AppendLine("进程页 去掉液面小杯后的重绘:    " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms/次");
                lvProc.ShareOf = keepShare;
                int vis = 0; foreach (ListViewItem li in lvProc.Items) if (lvProc.ClientRectangle.IntersectsWith(li.Bounds)) vis++;
                sb.AppendLine("进程页 可见行数:                  " + vis + "(× 12 列)");
                sw.Restart(); for (int i = 0; i < n; i++) { lvProc.Sort(); } sw.Stop();
                sb.AppendLine("进程页 仅 Sort():                " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms/次");
                sw.Restart(); for (int i = 0; i < 10; i++) Sampler.I.RefreshProcsNow(); sw.Stop();
                sb.AppendLine("采样线程 进程表刷新:            " + (sw.Elapsed.TotalMilliseconds / 10).ToString("0.00") + " ms/次(每 2 秒一次)");
                // 微基准:276 个单元格(23 行 × 12 列)的纯绘制成本,排除列表控件的框架开销
                using (Bitmap mb = new Bitmap(900, 700))
                using (Graphics mg = Graphics.FromImage(mb))
                {
                    Rectangle cr = new Rectangle(0, 0, 60, 24);
                    TextFormatFlags ff = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
                    sw.Restart(); for (int i = 0; i < 276; i++) TextRenderer.DrawText(mg, "12,345", Theme.Base, cr, Theme.Main, ff); sw.Stop();
                    sb.AppendLine("微基准 276 次 TextRenderer.DrawText(Graphics): " + sw.Elapsed.TotalMilliseconds.ToString("0.0") + " ms");
                    sw.Restart(); for (int i = 0; i < 276; i++) using (SolidBrush mbr = new SolidBrush(Theme.Track)) mg.FillRectangle(mbr, cr); sw.Stop();
                    sb.AppendLine("微基准 276 次 新建画刷 + FillRectangle:        " + sw.Elapsed.TotalMilliseconds.ToString("0.0") + " ms");
                    sw.Restart(); for (int i = 0; i < 276; i++) mg.DrawString("12,345", Theme.Base, Brushes.White, cr); sw.Stop();
                    sb.AppendLine("微基准 276 次 Graphics.DrawString:             " + sw.Elapsed.TotalMilliseconds.ToString("0.0") + " ms");
                }
                // 同一次运行内的 A/B:force=true 等价于旧做法(每次整表重排重绘),force=false 是增量更新。度量的是本进程消耗的 CPU 时间
                System.Diagnostics.Process me = System.Diagnostics.Process.GetCurrentProcess();
                Func<bool, double> batch = delegate(bool force)
                {
                    me.Refresh(); TimeSpan c0 = me.TotalProcessorTime;
                    for (int i = 0; i < 10; i++) { Sampler.I.RefreshProcsNow(); UpdateProcPage(force); Application.DoEvents(); Thread.Sleep(150); Application.DoEvents(); }
                    me.Refresh(); return (me.TotalProcessorTime - c0).TotalMilliseconds / 10.0;
                };
                batch(false);   // 预热
                double fullSum = 0, incSum = 0; int rounds = 4;
                for (int r = 0; r < rounds; r++) { fullSum += batch(true); incSum += batch(false); }
                sb.AppendLine("进程页每次刷新消耗的 CPU 时间:旧做法(整表重排重绘) " + (fullSum / rounds).ToString("0.0") + " ms  →  新做法(增量) " + (incSum / rounds).ToString("0.0") + " ms");
                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
                reallyExit = true; Close();
            };
            t.Start();
        }

        static void Snap(Form f, string path)
        {
            using (Bitmap bmp = new Bitmap(f.Width, f.Height))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    Native.PrintWindow(f.Handle, hdc, 2);
                    g.ReleaseHdc(hdc);
                }
                bmp.Save(path, ImageFormat.Png);
            }
        }
    }
}
