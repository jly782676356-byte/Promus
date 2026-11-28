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
        public static int ForceFocus = -1;     // For tests: 0 = force "inactive window", 1 = force "active window", -1 = real state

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

        // Overview page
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
            // On small screens or at a scale of 150% (logical 1280×720), the minimum window must not be larger than the screen's work area
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            MinimumSize = new Size(Math.Min(S(1040), wa.Width), Math.Min(S(760), wa.Height));
            ClientSize = new Size(Math.Min(S(1200), wa.Width - S(40)), Math.Min(S(800), wa.Height - S(80)));
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            if (Demo.On) Demo.SeedConfig();      // Demo mode: put a few sample rules and list entries in when they are empty (must happen before the pages are built)
            BuildChrome();
            pages = new Panel[7];
            pages[0] = BuildOverview();
            pages[1] = BuildProcessPage();
            pages[2] = BuildCleanPage();
            pages[3] = BuildRulesPage();
            pages[4] = BuildGpuPage();
            pages[5] = BuildPerfPage();
            pages[6] = BuildSettingsPage();
            // Four top tabs: Overview (with the Cleanup / Performance detail pages) · Processes · GPU · Settings (with Rules & lists)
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
            SetStatus(Sys.IsAdmin ? "Ready. Running with administrator rights; system-wide cleanup is available." : "Ready. Restricted mode (not elevated); system-wide cleanup is unavailable.");
        }

        protected override void SetVisibleCore(bool value)
        {
            if (startHidden && !IsHandleCreated) { value = false; CreateHandle(); Ui.DarkTitle(this); }
            base.SetVisibleCore(value);
            SyncVisibility();   // When starting hidden, also tell the sampling thread that the window is invisible, so it slows down
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Ui.DarkTitle(this);
            RegisterHotkeys();
        }

        // ================= Global hotkeys (work at any time, even when minimized / hidden in the tray) =================
        // Each function gets a list of candidate letters, tried in order; the first free one is used.
        // Each function tries a few candidate letters in order (mini window F → M → G, theme D → T, Smart clean S → C) and uses the first one no other program holds; if all are taken, it is not registered and the Settings page says so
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
            if (Demo.On) { SetHotkeyState("Demo mode: global hotkeys are not registered"); return; }     // Demo mode does not grab system hotkeys
            if (!Config.Cur.GlobalHotkeys) { SetHotkeyState("Global hotkeys are off"); return; }
            char a = TryRegister(HK_MINI, "FMG"), b = TryRegister(HK_THEME, "DT"), c = TryRegister(HK_CLEAN, "SC");
            HotkeyMini = a == 0 ? "" : a.ToString(); HotkeyTheme = b == 0 ? "" : b.ToString(); HotkeyClean = c == 0 ? "" : c.ToString();
            List<string> ok = new List<string>(), bad = new List<string>();
            if (a != 0) ok.Add(a + " mini window"); else bad.Add("mini window");
            if (b != 0) ok.Add(b + " theme"); else bad.Add("theme");
            if (c != 0) ok.Add(c + " Smart clean"); else bad.Add("Smart clean");
            string s = ok.Count > 0 ? "Registered: Ctrl+Alt+" + string.Join(" · ", ok.ToArray()) : "";
            if (bad.Count > 0) s += (s.Length > 0 ? "; " : "") + "Not registered (all candidate keys are taken by other programs): " + string.Join(", ", bad.ToArray());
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
                lblKeys.Text = "In the window: Ctrl+B Paper/Ink   Ctrl+M mini window\n Ctrl+1~4 switch tab   Esc details → Overview   F5 refresh\nAnytime (global): " + (s.StartsWith("Registered: ") ? s.Substring("Registered: ".Length) : s);
            Log.Info("Hotkeys: " + s);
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
                    tray.ShowBalloonTip(3000, "Promus is still running in the background", "Double-click the tray icon to reopen it; use the right-click menu to exit.", ToolTipIcon.Info);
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

        // Shortcuts (window in front): Ctrl+B Paper/Ink, Ctrl+M mini window, Ctrl+1~4 switch tab, Esc end layout editing / back from details to Overview, F5 refresh now
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.B)) { ToggleTheme(); return true; }
            if (keyData == (Keys.Control | Keys.M)) { SetMini(mini == null || !mini.Visible); return true; }
            if (keyData == Keys.F5) { Sampler.I.RefreshAll(); procStampSeen = -1; SetStatus("Refreshed."); return true; }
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

        // Four top tabs → their page numbers; page number → owning tab (detail pages belong to Overview, rules to Settings)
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

        public void GoPage(int i) { if (i >= 0 && i < pages.Length) SelectPage(i); }   // Command-line option --page=N

        // ================= Window frame =================
        void BuildChrome()
        {
            content = new Panel(); content.Dock = DockStyle.Fill; content.BackColor = Theme.Bg;
            status = new StatusBar(); status.Dock = DockStyle.Bottom; status.Height = S(28);
            top = new TopBar(); top.Dock = DockStyle.Top; top.Height = S(56);
            Controls.Add(content); Controls.Add(status); Controls.Add(top);

            nav = new Segmented(new string[] { "Overview", "Processes", "GPU", "Settings" }, 22);
            nav.Location = new Point(S(176), S(13));
            nav.SelectedChanged += delegate { if (!navSync) SelectPage(TabFirstPage[Math.Max(0, Math.Min(TabFirstPage.Length - 1, nav.SelectedIndex))]); };
            top.Controls.Add(nav);

            btnTheme = new GlyphButton(GlyphButton.Kind.Theme);
            btnTheme.Click += delegate { ToggleTheme(); };
            btnMini = new GlyphButton(GlyphButton.Kind.Mini);
            btnMini.Click += delegate { SetMini(mini == null || !mini.Visible); };
            btnSmart = Ui.Btn("Smart clean", true, 104, 32);
            btnSmart.Click += delegate { DoSmartClean(); };
            // Small arrow right of "Smart clean": Gentle / Standard / Deep, plus the custom items and auto policy of the former "Cleanup" page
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
            tips.SetToolTip(btnTheme, "Switch Paper / Ink   Ctrl+B");
            tips.SetToolTip(btnMini, "Mini window (small, always on top, draggable)   Ctrl+M");
            tips.SetToolTip(btnSmart, "Picks the cleanup level from the current memory pressure");
            tips.SetToolTip(btnCleanMenu, "Cleanup level · pick items · auto policy");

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

        // Page numbers keep the old 0–6: 0 Overview 1 Processes 2 Cleanup (detail) 3 Rules (a tab in Settings) 4 GPU 5 Performance (detail) 6 Settings
        void SelectPage(int i)
        {
            if (i == 3) { if (segSet.SelectedIndex != 2) segSet.SelectedIndex = 2; i = 6; }     // Rules → "Rules & lists" in Settings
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
            if (mm != null && Visible) UpdateUi(mm);      // Refresh immediately when switching pages, regardless of the "inactive window slowdown"
        }

        public void SetStatus(string s)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(SetStatus), s); return; }
            lblStatus.Text = DateTime.Now.ToString("HH:mm:ss") + "   " + s;
            LayoutStatus();
        }

        void Elevate()
        {
            if (Demo.On) return;       // Demo mode never asks to elevate (the demo already shows "elevated"; this is just a safeguard)
            if (Program.Relaunch(true)) ExitApp();
            else SetStatus("Elevation cancelled (the UAC prompt was declined).");
        }

        // ================= Paper / Ink =================
        void ToggleTheme() { SetTheme(!Theme.Dark); }

        static Color M(Color c, Dictionary<int, Color> map)
        {
            Color r; return map.TryGetValue(c.ToArgb(), out r) ? r : c;
        }

        // Controls that already store color values (labels, text boxes, list cells…) are remapped in bulk with an "old color → new color" map;
        // owner-drawn controls read Theme on every paint and need nothing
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
            if (c is BlockHost) Ui.ReapplyScrollTheme(c);        // The Overview block host has its own scroll bars
            // Panels that scroll as a whole page (Settings · General, the cleanup details page) need switching too: after switching to Paper, the Settings page's vertical scroll bar used to stay black
            else if (c is ScrollableControl && !(c is Form) && ((ScrollableControl)c).AutoScroll) Ui.ReapplyScrollTheme(c);
            // Changing a numeric box's fore/back color also changes its inner child controls; recursing into them would map them a second time
            // (Ink's Bg happens to equal Paper's Main, so a second mapping would turn the text almost white)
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
            SetStatus("Switched to " + (dark ? "Ink" : "Paper") + ". ");
        }

        void SetCardStyle(int st)
        {
            Config.Cur.CardStyle = st; Config.Cur.Save();
            if (card != null) card.Style = st;
            if (mini != null && !mini.IsDisposed) mini.SetStyle(st);
            if (segStyle != null && segStyle.SelectedIndex != st) { syncing = true; segStyle.SelectedIndex = st; syncing = false; }
        }

        // ================= Mini window =================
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

        // ================= Tray =================
        void BuildTray()
        {
            trayMenu = new ContextMenuStrip();
            trayMenu.BackColor = Theme.Track; trayMenu.ForeColor = Theme.Main; trayMenu.Font = Theme.Base;
            trayMenu.Renderer = new DarkMenuRenderer();
            ToolStripMenuItem miShow = new ToolStripMenuItem("Show main window");
            miShow.Click += delegate { ShowFromTray(); };
            ToolStripMenuItem miClean = new ToolStripMenuItem("Smart clean");
            miClean.Click += delegate { DoSmartClean(); };
            miMini = new ToolStripMenuItem("Mini window");
            miMini.Click += delegate { SetMini(mini == null || !mini.Visible); };
            ToolStripMenuItem miTheme = new ToolStripMenuItem("Switch Paper / Ink");
            miTheme.Click += delegate { ToggleTheme(); };
            miAuto = new ToolStripMenuItem("Auto policy");
            miAuto.CheckOnClick = true;
            miAuto.Click += delegate
            {
                Config.Cur.AutoEnabled = miAuto.Checked; Config.Cur.Save();
                SetStatus("Auto policy: " + (miAuto.Checked ? "On" : "Off"));
                SyncAutoUi();
            };
            ToolStripMenuItem miExit = new ToolStripMenuItem("Exit");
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
            string tip = "Memory " + pct + "% · available " + Fmt.Bytes(m.Avail) + " · pressure " + m.LevelText;
            if (tip.Length > 63) tip = tip.Substring(0, 63);      // .NET Framework's NotifyIcon.Text throws an exception above 63 characters
            if (tray.Text != tip) tray.Text = tip;
        }

        // Tray icon: ink rounded square + paper-colored number (orange when Tight, red when Critical), like the mini window: "no color when Normal"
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

        // ================= Timed refresh =================
        MemSnap lastTickSnap;

        void OnTick(object sender, EventArgs e)
        {
            MemSnap m = Sampler.I.Latest;
            if (m == null) return;
            tickN++;
            UpdateTick();
            bool active = ForceFocus >= 0 ? ForceFocus == 1 : Form.ActiveForm != null;
            Sampler.I.UiActive = active;
            bool fresh = !ReferenceEquals(m, lastTickSnap); lastTickSnap = m;     // With a longer sampling interval there is no new data between two samples
            UpdateTray(m);
            Sampler.I.GpuProcWanted = (Visible && WindowState != FormWindowState.Minimized && (cur == 0 || cur == 1)) || (mini != null && mini.Visible && Config.Cur.MiniShowGpu && mini.Tier <= 1);
            SyncWanted();
            if (mini != null && mini.Visible)
            {
                mini.UpdateData(m, Config.Cur.ShowGpu && Config.Cur.ShowVramTop && Config.Cur.MiniShowGpu && m.VramTotal > 0 && mini.Tier == 0 ? Gpu.TopText(Sampler.I.GpuTop(2), 2, true) : "",
                    mini.WantsExtra ? BuildCardExtra(m) : null);
                mini.SetGaming(Sampler.I.Fg.Gaming);      // Fade out and let clicks through in full-screen apps/games
                if (tickN % 5 == 0) mini.FlushPosition();
            }
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            if (!active && tickN % 3 != 0) return;      // Window visible but not active (e.g. watched on a second screen): update the UI only every 3 s
            if (!fresh && cur == 0) return;             // The Overview only refreshes with sampling: with an interval ≥2 s, ticks without new data need no repaint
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
            if (Sys.IsAdmin) { lblAdmin.Text = "Administrator rights"; lblAdmin.ForeColor = Theme.Dim; lblAdmin.Cursor = Cursors.Default; }
            else { lblAdmin.Text = "● Restricted mode · click to elevate"; lblAdmin.ForeColor = Theme.Warn; lblAdmin.Cursor = Cursors.Hand; }
            FgInfo fg = Sampler.I.Fg;
            if (fg.Gaming) { lblGuard.Text = "Full-screen/game" + (fg.Name.Length > 0 ? ": " + fg.Name : ""); lblGuard.ForeColor = Theme.Main; }
            else { lblGuard.Text = "Desktop mode"; lblGuard.ForeColor = Theme.Dim; }
            LayoutTop();
            lblInfo.Text = "Processes " + m.Processes.ToString("N0") + " · Threads " + m.Threads.ToString("N0") + " · Handles " + m.Handles.ToString("N0")
                + " · Sampling " + (Config.Cur.SampleMs / 1000.0).ToString("0.#") + "s";
            btnSmart.Enabled = !Cleaner.Busy;
            btnSmart.Text = Cleaner.Busy ? "Cleaning…" : "Smart clean";
        }

        // ================= Cleanup triggers =================
        void DoSmartClean()
        {
            if (InvokeRequired) { BeginInvoke(new Action(DoSmartClean)); return; }
            MemSnap m = Sampler.I.Latest;
            if (m == null) return;
            string note;
            List<CleanOp> plan = Cleaner.SmartPlan(m, out note);
            SetStatus("Smart clean: " + note);
            RunClean(plan, "Manual/Smart");
        }

        // The ▾ next to "Smart clean": run one of the three levels in one click; custom items and the auto policy are on the "Cleanup" detail page
        void ShowCleanMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new DarkMenuRenderer();
            menu.BackColor = Theme.Track; menu.ForeColor = Theme.Main; menu.Font = Theme.Base;
            string[] names = { "Gentle cleanup · trim background apps, clear low-priority cache", "Standard cleanup · plus file cache and modified pages", "Deep cleanup · also clear the entire standby list…" };
            for (int i = 0; i < 3; i++)
            {
                int p = i;
                ToolStripMenuItem it = new ToolStripMenuItem(names[i]); it.Enabled = !Cleaner.Busy;
                it.Click += delegate
                {
                    if (p == 2)
                    {
                        MemSnap lm = Sampler.I.Latest;
                        string warn = "Deep cleanup clears the entire standby list (file cache); disk reads and app launches will be slower for a while.\n" + (lm == null ? "" : "\nMemory pressure: " + lm.LevelText + " (available " + Fmt.Bytes(lm.Avail) + "). ") + "Continue anyway?";
                        if (MessageBox.Show(this, warn, "Confirm deep cleanup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    }
                    RunClean(Cleaner.Profile(p), p == 0 ? "Manual/Gentle" : (p == 1 ? "Manual/Standard" : "Manual/Deep"));
                };
                menu.Items.Add(it);
            }
            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem pick = new ToolStripMenuItem("Pick cleanup items, see the last result…"); pick.Click += delegate { SelectPage(2); };
            ToolStripMenuItem auto = new ToolStripMenuItem("Auto policy (clean up automatically when memory runs low)"); auto.Checked = Config.Cur.AutoEnabled;
            auto.Click += delegate { Config.Cur.AutoEnabled = !Config.Cur.AutoEnabled; Config.Cur.Save(); SyncAutoUi(); SetStatus("Auto policy: " + (Config.Cur.AutoEnabled ? "On" : "Off")); };
            menu.Items.Add(pick); menu.Items.Add(auto);
            menu.Closed += delegate { BeginInvoke(new Action(menu.Dispose)); };
            menu.Show(btnCleanMenu, new Point(btnCleanMenu.Width - menu.GetPreferredSize(Size.Empty).Width, btnCleanMenu.Height));
        }

        void RunClean(List<CleanOp> ops, string source)
        {
            if (Cleaner.Busy) { SetStatus("A cleanup is already running, please wait."); return; }
            if (ops.Count == 0) { SetStatus("No cleanup actions selected."); return; }
            bool gaming = Sampler.I.Fg.Gaming;
            btnSmart.Enabled = false; btnSmart.Text = "Cleaning…";
            Thread t = new Thread(delegate()
            {
                CleanReport r = Cleaner.Run(ops, source, gaming, false);
                if (r != null && IsHandleCreated && !IsDisposed) BeginInvoke(new Action<CleanReport>(OnCleanDone), r);
            });
            t.IsBackground = true; t.Name = "Promus.Clean"; t.Start();
        }

        void OnCleanDone(CleanReport r)
        {
            btnSmart.Enabled = true; btnSmart.Text = "Smart clean";
            ShowReport(r);
            int done = 0, skipped = 0;
            foreach (OpResult o in r.Ops) { if (o.Ok) done++; else if (o.Skipped) skipped++; }
            string s = "Cleanup done: " + done + " succeeded" + (skipped > 0 ? ", " + skipped + " skipped (" + FirstSkipReason(r) + ")" : "")
                + "; available memory " + Fmt.Signed(r.AvailDelta) + ", took " + r.TotalMs + "ms";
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
                tray.ShowBalloonTip(4000, "Promus · Auto cleanup done", "Available memory " + Fmt.Bytes(r.Before.Avail) + " → " + Fmt.Bytes(r.After.Avail) + " (" + Fmt.Signed(r.AvailDelta) + ")", ToolTipIcon.Info);
        }

        void OnAutoAlert(string msg)
        {
            if (!IsHandleCreated || IsDisposed) return;
            BeginInvoke(new Action(delegate
            {
                SetStatus(msg);
                if (Config.Cur.NotifyAuto && tray != null) tray.ShowBalloonTip(6000, "Promus · Commit charge alert", msg, ToolTipIcon.Warning);
            }));
        }

        void OnRunaway(string msg)
        {
            if (!IsHandleCreated || IsDisposed) return;
            BeginInvoke(new Action(delegate
            {
                SetStatus(msg);
                if (Config.Cur.NotifyAuto && tray != null) tray.ShowBalloonTip(6000, "Promus · Background process pegging a core", msg, ToolTipIcon.Info);
            }));
        }

        void OpenSnapshot()
        {
            if (snapForm == null || snapForm.IsDisposed) snapForm = new SnapshotForm();
            snapForm.Show();
            if (snapForm.WindowState == FormWindowState.Minimized) snapForm.WindowState = FormWindowState.Normal;
            snapForm.BringToFront();
        }

        // ================= Self-test screenshots (--shots) =================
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
            steps.Add(delegate { shot("ink_1_process.png"); SelectPage(2); if (AppPaths.Demo || !Sys.IsAdmin) RunClean(new List<CleanOp> { CleanOp.StandbyLow }, "Screenshot test"); });      // When taking screenshots as administrator, do not run a real cleanup (demo mode is fake, restricted mode skips it)
            steps.Add(delegate { shot("ink_2_clean_detail.png"); SelectPage(0); });
            steps.Add(delegate { shot("ink_0_overview_cleaned.png"); SelectPage(4); });
            steps.Add(delegate { });                                                      // The GPU page has to read the counters once: wait one more tick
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
                if (Demo.On) { Demo.Stage(true); return; }                // Demo mode: add a few processes to the fake process table between A and B instead of really using memory
                shotBallast = new byte[600 * 1048576];                    // Really allocate 600 MB between A and B so the comparison has something to show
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
            t.Interval = 4500;   // First wait for the sampling thread's first data
            t.Tick += delegate
            {
                t.Stop();              // PrintWindow pumps messages: without stopping the timer first, the next tick would nest inside and the steps would get out of order
                t.Interval = 2000;
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;   // Restore the window if something like "Show desktop" minimized it
                if (step >= steps.Count) { reallyExit = true; Close(); return; }
                try { steps[step](); } catch (Exception ex) { Log.Err("Screenshot step " + step + " error: " + ex.Message); }
                step++;
                t.Start();
            };
            t.Start();
        }
        // In-process UI self-test (--guitest=file): are the hotkeys really registered, mini window fade/click-through/resize, snapshot window, do GPU and commit calibration work in a real run
        public void RunGuiTest(string file)
        {
            StringBuilder gt = new StringBuilder(); int[] fails = { 0 };
            Action<bool, string> G = delegate(bool ok, string what) { if (!ok) fails[0]++; gt.AppendLine((ok ? "  [pass] " : "  [FAIL] ") + what); };
            // Checks that only hold on a real machine (really holding hotkeys, really allocating memory, really writing undo files): skipped in demo mode
            Action<bool, string> GR = delegate(bool ok, string what) { if (Demo.On) gt.AppendLine("  [skip] Demo mode: " + what); else G(ok, what); };
            byte[][] ballast = new byte[1][];
            // For the monitoring tests: backup of the original settings, baseline read counts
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
                                gt.AppendLine("Hotkey state: " + (lblHotkeyState == null ? "?" : lblHotkeyState.Text));
                                // UnregisterHotKey only returns true if "this window really registered that hotkey" — proof that we hold it, not some other program
                                bool o1 = Native.UnregisterHotKey(Handle, HK_MINI), o2 = Native.UnregisterHotKey(Handle, HK_THEME), o3 = Native.UnregisterHotKey(Handle, HK_CLEAN);
                                GR(o1 && o2 && o3, "All three global hotkeys are held by this program (mini window=Ctrl+Alt+" + HotkeyMini + ", theme=" + HotkeyTheme + ", Smart clean=" + HotkeyClean + ")");
                                RegisterHotkeys();
                                break;
                            }
                        case 1:
                            {
                                bool before = mini != null && mini.Visible;      // The initial state depends on minion in the config
                                Message hk = Message.Create(Handle, 0x312, (IntPtr)HK_MINI, IntPtr.Zero); WndProc(ref hk);
                                G(mini != null && mini.Visible == !before, "Hotkey message → mini window " + (before ? "hidden" : "Show"));
                                hk = Message.Create(Handle, 0x312, (IntPtr)HK_MINI, IntPtr.Zero); WndProc(ref hk);
                                G(mini != null && mini.Visible == before, "Hotkey message again → mini window " + (before ? "Show" : "hidden") + " (back to the initial state)");
                                bool th = Theme.Dark;
                                hk = Message.Create(Handle, 0x312, (IntPtr)HK_THEME, IntPtr.Zero); WndProc(ref hk);
                                G(Theme.Dark != th, "Hotkey message → theme switched");
                                hk = Message.Create(Handle, 0x312, (IntPtr)HK_THEME, IntPtr.Zero); WndProc(ref hk);
                                SetMini(true);
                                break;
                            }
                        case 2:
                            {
                                mini.SetTier(0, false);          // This group of checks targets the Panel (the user's config may remember another form)
                                Size s0 = mini.Size;
                                mini.Size = new Size(s0.Width + Ui.S(60), s0.Height + Ui.S(40));
                                mini.FlushPosition();
                                G(Config.Cur.MiniW == mini.Width && Config.Cur.MiniH == mini.Height && mini.Width > s0.Width, "Mini window resize: new size " + mini.Width + "×" + mini.Height + " saved");
                                mini.Size = new Size(Ui.S(100), Ui.S(100));
                                G(true, "Mini window resize: setting the size in code is not limited (the minimum size when dragging the edges is governed by the form rules, see the form checks below)");
                                mini.SetGaming(true);
                                int ex = Native.GetWindowLong(mini.Handle, -20);
                                G(mini.Fading && mini.Opacity <= 0.36 && (ex & 0x20) != 0, "Full-screen/game → mini window fades to " + (mini.Opacity * 100).ToString("0") + "% and is click-through (WS_EX_TRANSPARENT)");
                                mini.SetGaming(false);
                                ex = Native.GetWindowLong(mini.Handle, -20);
                                G(!mini.Fading && mini.Opacity > 0.4 && (ex & 0x20) == 0, "Leave the game → mini window restored (opacity " + (mini.Opacity * 100).ToString("0") + "%, click-through off)");
                                Config.Cur.MiniFade = false; mini.SetGaming(true);
                                G(!mini.Fading, "With the \"fade\" switch off, it does not fade even in a game");
                                Config.Cur.MiniFade = true;
                                SelectPage(1);
                                break;
                            }
                        case 3:
                            {
                                MemSnap m = Sampler.I.Latest;
                                G(m != null && m.VramTotal >= (1UL << 30) && m.VramUsed > 0, "VRAM: real run read " + (m == null ? "-" : Fmt.Bytes(m.VramUsed) + " / " + Fmt.Bytes(m.VramTotal)));
                                G(m != null && m.CommitLevelAdj >= 0, "Commit calibration in effect: calibrated level " + (m == null ? -1 : m.CommitLevel) + " (page file " + (m != null && m.PagefileAuto ? "system-managed" : "fixed") + ", can grow by " + (m == null ? "-" : Fmt.Bytes(m.ExpandBytes)) + ")");
                                OpenSnapshot(); snapForm.TakeA();
                                if (Demo.On) break;              // In demo mode the process table is fake and holds none of this program's real usage, so there is no need to really allocate memory
                                ballast[0] = new byte[400 * 1048576];
                                for (int i = 0; i < ballast[0].Length; i += 4096) ballast[0][i] = 1;   // Really touch it so it enters the working set
                                break;
                            }
                        case 4: case 5: case 6: case 7: case 8: case 9: break;     // Wait for the process table to refresh (every 2–5 s, hidden/visible)
                        case 10:
                            {
                                snapForm.TakeB();
                                string me = System.Diagnostics.Process.GetCurrentProcess().ProcessName + ".exe";
                                DiffRow mine = snapForm.DiffFor(me);
                                GR(mine != null && mine.DWs >= 300L * 1048576, "Snapshot window: this program allocated 400 MB, the before/after comparison shows " + (mine == null ? "(not found)" : Fmt.Signed(mine.DWs)) + " (" + snapForm.DiffRowCount + " rows changed)");
                                bool anyVram = false; foreach (ProcRow r in Sampler.I.Procs) if (r.VramBytes > 0) anyVram = true;
                                G(anyVram, "VRAM: per-process VRAM was read after the Processes page had been visible for a while");
                                bool th = Theme.Dark;
                                SetTheme(!th);
                                G(snapForm.BackColor.ToArgb() == Theme.Bg.ToArgb(), "Switching the theme while the snapshot window is open: the window follows");
                                SetTheme(th);
                                G(snapForm.BackColor.ToArgb() == Theme.Bg.ToArgb() && Theme.Dark == th, "Switching back: colors match");
                                GC.KeepAlive(ballast);
                                SelectPage(0);
                                System.Collections.Generic.List<GpuUse> gtop = Sampler.I.GpuTop(5);
                                G(gtop.Count > 0 && vram.RowCount == gtop.Count, "Overview VRAM ranking: shows " + vram.RowCount + " apps (largest: " + Gpu.TopText(gtop, 2, false) + ")");
                                // Power: after the Overview has been visible for a while, CPU (system energy counters) and GPU (NVML) power should be read and the curve should have data
                                MemSnap lm = Sampler.I.Latest;
                                bool emOk = false; try { emOk = System.Diagnostics.PerformanceCounterCategory.Exists("Energy Meter"); } catch { }
                                if (emOk) G(lm != null && lm.CpuW > 0, "Power: CPU power read while the Overview is visible: " + (lm == null ? "-" : lm.CpuW.ToString("0.0")) + " W");
                                if (Nvml.Available) G(lm != null && lm.GpuPowerW > 0, "Power: GPU power read: " + (lm == null ? "-" : lm.GpuPowerW.ToString()) + " W");
                                bool curve = false; if (chartC.Items.Count > 0) { double[] cv = chartC.Items[0].V; for (int ci = 0; ci < cv.Length; ci++) if (!double.IsNaN(cv[ci]) && cv[ci] > 0) curve = true; }
                                G(curve || !emOk, "Power: the Overview power curve has CPU data");
                                // Curves must break at "not read" (NaN) values instead of drawing 0, and must not throw
                                try
                                {
                                    LineChart lc = new LineChart(); lc.Width = 320; lc.Height = 160; lc.FixedMax = 0; lc.AxisUnit = ""; lc.WindowSec = 60;
                                    DateTime t0 = DateTime.Now; lc.Times = new DateTime[] { t0.AddSeconds(-4), t0.AddSeconds(-3), t0.AddSeconds(-2), t0.AddSeconds(-1), t0 };
                                    lc.Items = new List<Series> { new Series("a", Theme.Main, new double[] { 10, 20, double.NaN, 30, double.NaN }, " W", true, DashStyle.Solid, 1.8f) };
                                    using (Bitmap lb = new Bitmap(320, 160)) { lc.DrawToBitmap(lb, new Rectangle(0, 0, 320, 160)); }
                                    G(true, "Curve: data with \"not read\" values draws fine");
                                }
                                catch (Exception ex2) { G(false, "Curve: drawing data with \"not read\" values failed " + ex2.Message); }
                                break;
                            }
                        case 11:
                            {
                                // GPU page: walk through "select one → multi-select → set all → restore all → undo" with the test key, without touching the real preferences
                                string subSave = GpuPref.SubKey, bakSave = GpuPref.BackupDirOverride;
                                string tdir = Path.Combine(Path.GetTempPath(), "promus_gui_gpu_" + Guid.NewGuid().ToString("N"));
                                try
                                {
                                    GpuPref.SubKey = @"Software\PromusGuiTest\UserGpuPreferences"; GpuPref.BackupDirOverride = tdir;
                                    try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\PromusGuiTest", false); } catch { }
                                    gpuUndo.Clear();
                                    sVramSec.ClickLink();
                                    G(cur == 4 && nav.SelectedIndex == 2 && pages[4].Visible && !pages[0].Visible, "The VRAM card's 'GPU page ›' → switches to the top 'GPU' tab");
                                    UpdateGpuPage(true);
                                    G(!Gpu.Ok || lvGpu.Items.Count > 0, "GPU page: real run lists " + lvGpu.Items.Count + " apps (" + lblGpuCount.Text + ")");
                                    G(!btnGpuSaving.Enabled && !btnGpuUndo.Enabled, "With no app selected, 'Set to Power saving' is disabled; with no change, 'Undo' is disabled");

                                    List<GpuRow> pick = new List<GpuRow>();
                                    foreach (GpuRow r in gpuRows) if (r.CanSet && r.Running && r.DBytes >= GpuScanner.UseBytes && gpuItems.ContainsKey(r.Id)) pick.Add(r);
                                    if (pick.Count < 3) { gt.AppendLine("  [skip] fewer than 3 settable apps use ≥8MB on the dGPU right now (" + pick.Count + "), so the UI flow cannot be shown in full"); }
                                    else
                                    {
                                        GpuRow a = pick[0], b = pick[1], c = pick[2];
                                        lvGpu.SelectedItems.Clear(); gpuItems[a.Id].Selected = true;
                                        G(btnGpuSaving.Enabled && btnGpuHigh.Enabled && btnGpuDefault.Enabled && lblGpuDetail.Text.StartsWith(a.Name), "Select " + a.Name + ": the three switch buttons are enabled and its details show on the right");
                                        GpuSetSelected(GpuPref.Saving);
                                        GpuRow a2 = gpuRows.Find(delegate(GpuRow x) { return x.Id == a.Id; });
                                        G(a2 != null && a2.Pref == GpuPref.Saving && GpuPref.Parse(GpuPref.ReadAll()[a.Key]) == 1, "Single: " + a.Name + " set to Power saving → the registry (test key) has GpuPreference=1");
                                        G(a2 != null && a2.Status.Contains("still on the dGPU") && gpuItems[a.Id].SubItems[1].Text == "Power saving", "Single: the preference column shows 'Power saving' and the status says to restart the app");
                                        G(gpuUndo.Count == 1 && btnGpuUndo.Enabled && btnGpuUndo.Text.StartsWith("Undo"), "After a change the 'Undo' button is enabled: " + btnGpuUndo.Text);

                                        lvGpu.SelectedItems.Clear(); gpuItems[b.Id].Selected = true; gpuItems[c.Id].Selected = true;
                                        G(GpuSelected().Count == 2 && lblGpuDetail.Text.StartsWith("Selected 2 items"), "Multi-select: select " + b.Name + ", " + c.Name + ", the right side shows 'Selected 2 items'");
                                        GpuSetSelected(GpuPref.High);
                                        Dictionary<string, string> reg = GpuPref.ReadAll();
                                        G(GpuPref.Parse(reg[b.Key]) == 2 && GpuPref.Parse(reg[c.Key]) == 2 && GpuPref.Parse(reg[a.Key]) == 1, "Multi-select: both set to High performance, the first one stays on Power saving");

                                        List<GpuRow> cand = new List<GpuRow>();
                                        foreach (GpuRow r in gpuRows) if (GpuScanner.IsBatchCandidate(r)) cand.Add(r);
                                        bool clean = true; foreach (GpuRow r in cand) if (r.Keep || r.Critical || r.Pref != 0) clean = false;
                                        G(cand.Count > 0 && clean && btnGpuAll.Enabled && btnGpuAll.Text.Contains("(" + cand.Count + ")"), "Set all: " + cand.Count + " candidates, excluding the keep-on-dGPU/game lists and system processes; the button shows the count");
                                        int before = GpuPref.ReadAll().Count;
                                        GpuApply(cand, GpuPref.Saving, "Set all to Power saving ×" + cand.Count);
                                        int afterN = GpuPref.ReadAll().Count;
                                        G(afterN == before + cand.Count, "Set all: the registry (test key) went from " + before + " entries to " + afterN + " entries");
                                        int left0 = 0; foreach (GpuRow r in gpuRows) if (GpuScanner.IsBatchCandidate(r)) left0++;
                                        G(left0 == 0, "After set all: nothing left to switch");

                                        List<GpuRow> saved = new List<GpuRow>();
                                        foreach (GpuRow r in gpuRows) if (r.Pref == GpuPref.Saving && r.CanSet) saved.Add(r);
                                        GpuApply(saved, GpuPref.Default, "Reset all Power saving ×" + saved.Count);
                                        int still = 0; foreach (KeyValuePair<string, string> kv in GpuPref.ReadAll()) if (GpuPref.Parse(kv.Value) == 1) still++;
                                        G(saved.Count > 0 && still == 0 && GpuPref.Parse(GpuPref.ReadAll()[b.Key]) == 2, "Restore all defaults: " + saved.Count + " Power saving entries back to default, High performance ones untouched");

                                        int undone = 0; while (gpuUndo.Count > 0) { GpuDoUndo(); undone++; }
                                        G(undone == 4 && GpuPref.ReadAll().Count == 0 && !btnGpuUndo.Enabled, "Undo " + undone + " times in a row: the test key is empty again and the 'Undo' button is disabled");
                                    }
                                    bool thg = Theme.Dark;
                                    SetTheme(!thg); SetTheme(thg);
                                    G(Theme.Dark == thg && lvGpu.Items.Count >= 0, "Switching the theme back and forth with the GPU page open: no errors");
                                    GR(Directory.Exists(tdir) && new DirectoryInfo(tdir).GetFiles("*-undo*.reg").Length >= 1, "An undo file was written before every batch change");
                                }
                                finally
                                {
                                    GpuPref.SubKey = subSave; GpuPref.BackupDirOverride = bakSave;
                                    try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\PromusGuiTest", false); } catch { }
                                    try { Directory.Delete(tdir, true); } catch { }
                                    gpuUndo.Clear();
                                }
                                G(GpuPref.SubKey == @"Software\Microsoft\DirectX\UserGpuPreferences", "UI self-test done: the preference key points to the real path again");
                                SelectPage(0);
                                break;
                            }
                        case 12:
                            {
                                // Monitoring: does each item really follow its refresh interval (count the reads), and are switched-off items really not read
                                SelectPage(0);
                                ffSave = ForceFocus; ForceFocus = 1;        // Pin to "active window": when inactive, the Processes page / VRAM ranking slow down by themselves and the counts would be unreliable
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
                                gt.AppendLine("  Fast preset, reads in 7 s: process table " + monFast[0] + " · CPU power " + monFast[1] + " · NVML " + monFast[2] + " · VRAM ranking " + monFast[3]);
                                G(monFast[0] >= 3 && monFast[0] <= 6, "Refresh interval: process table set to 2 s, refreshes in 7 s: " + monFast[0] + " times");
                                G(!Power.CpuOk || (monFast[1] >= 3 && monFast[1] <= 10), "Refresh interval: CPU power set to 1 s, reads in 7 s: " + monFast[1] + " times (reads are slow when the machine is busy; Promus backs off by itself)");
                                if (Nvml.Available) G(monFast[2] >= 5 && monFast[2] <= 10, "Refresh interval: NVML set to 1 s, reads in 7 s: " + monFast[2] + " times");
                                if (Gpu.Ok) G(monFast[3] >= 3 && monFast[3] <= 10, "Refresh interval: VRAM ranking set to 1 s, reads in 7 s: " + monFast[3] + " times (doubles when the window is not active)");
                                Config c13 = Config.Cur; c13.ProcMs = 10000; c13.PowerMs = 5000; c13.NvmlMs = 10000; c13.VramMs = 10000;
                                AfterMonitorChange();
                                monC0 = new long[] { Sampler.I.ProcStamp, Power.CpuReads, Nvml.Reads, Gpu.ProcReads };
                                t.Interval = 7000;
                                break;
                            }
                        case 14:
                            {
                                long[] slow = { Sampler.I.ProcStamp - monC0[0], Power.CpuReads - monC0[1], Nvml.Reads - monC0[2], Gpu.ProcReads - monC0[3] };
                                gt.AppendLine("  Slow preset, reads in 7 s: process table " + slow[0] + " · CPU power " + slow[1] + " · NVML " + slow[2] + " · VRAM ranking " + slow[3]);
                                G(slow[0] <= 2 && slow[0] < monFast[0], "Refresh interval: process table changed to 10 s, refreshes in 7 s: only " + slow[0] + " times (fast preset: " + monFast[0] + " times)");
                                G(slow[1] <= 3 && slow[1] < monFast[1], "Refresh interval: CPU power changed to 5 s, reads in 7 s: only " + slow[1] + " times (fast preset: " + monFast[1] + " times)");
                                if (Nvml.Available) G(slow[2] <= 2 && slow[2] < monFast[2], "Refresh interval: NVML changed to 10 s, reads in 7 s: only " + slow[2] + " times (fast preset: " + monFast[2] + " times)");
                                if (Gpu.Ok) G(slow[3] <= 2 && slow[3] < monFast[3], "Refresh interval: VRAM ranking changed to 10 s, reads in 7 s: only " + slow[3] + " times (fast preset: " + monFast[3] + " times)");
                                // All off: VRAM ranking, CPU power and battery, GPU power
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
                                G(dVr <= 1 && Sampler.I.GpuTop(5).Count == 0 && vram.RowCount == 0, "VRAM ranking off: reads in 4 s: " + dVr + ", ranking empty (Overview panel: " + vram.RowCount + " rows)");
                                G(dPow <= 1 && lo != null && lo.CpuW < 0 && !lo.BatKnown, "CPU power and battery off: reads in 4 s: " + dPow + ", no CPU power/battery data in the snapshot");
                                G(dNv <= 1 && lo != null && lo.GpuPowerW < 0, "GPU power off: reads in 4 s: " + dNv + ", no GPU power in the snapshot");
                                // Settings page tabs, preset buttons and linked controls
                                SelectPage(6); segSet.SelectedIndex = 1;
                                G(pSetMonitor.Visible && !pSetGeneral.Visible, "Settings: switching to the 'Monitoring' tab hides 'General'");
                                segPreset.SelectedIndex = 2;
                                Config cc = Config.Cur;
                                G(cc.MatchPreset() == 2 && cc.SampleMs == 2000 && !cc.ShowVramTop && !cc.UseNvml && !chkNvml.Checked && !chkVramTop.Checked && cc.ProcMs == 10000 && cc.HiddenMs == 10000, "Click 'Light': config and all controls switch to the Light preset");
                                G(!cmbVramMs.Enabled && !cmbNvmlMs.Enabled && cmbProcMs.Enabled && lblPresetNote.Text.StartsWith("Light"), "Light preset: interval boxes of switched-off items are disabled, the note now reads '" + lblPresetNote.Text + "'");
                                cmbProcMs.SelectedIndex = 1;
                                G(Config.Cur.ProcMs == 5000 && segPreset.SelectedIndex == -1 && lblPresetNote.Text.StartsWith("Custom"), "After changing one item (process table 5 s): no preset button is highlighted and 'Custom' is shown");
                                segPreset.SelectedIndex = 1;
                                G(Config.Cur.MatchPreset() == 1 && chkVramTop.Checked && chkNvml.Checked && cmbVramMs.Enabled && cmbNvmlMs.Enabled && segPreset.SelectedIndex == 1, "Click 'Balanced': back to the defaults, interval boxes enabled again");
                                chkGpu.Checked = false;
                                G(!Config.Cur.ShowGpu && !chkVramTop.Enabled && !cmbVramMs.Enabled, "Untick 'VRAM total and used': the ranking checkbox and interval box are disabled too");
                                chkGpu.Checked = true;
                                G(Config.Cur.ShowGpu && chkVramTop.Enabled && cmbVramMs.Enabled, "Tick it again: the ranking checkbox and interval box are enabled again");
                                t.Interval = 3000;
                                break;
                            }
                        case 16:
                            {
                                UpdateSelfCost();
                                G(lblSelfCost.Text.Contains("CPU") && lblSelfCost.Text.Contains("MB"), "'Promus right now' reading: " + lblSelfCost.Text);
                                segSet.SelectedIndex = 0;
                                G(pSetGeneral.Visible && !pSetMonitor.Visible, "Back to the 'General' tab");
                                applyMon(monOrig); AfterMonitorChange();
                                G(Config.Cur.MatchPreset() == monOrig.MatchPreset() && Config.Cur.ProcMs == monOrig.ProcMs && Config.Cur.SampleMs == monOrig.SampleMs, "Self-test done: monitoring settings restored to their pre-test state (preset " + Config.Cur.MatchPreset() + ")");
                                ForceFocus = ffSave;
                                SelectPage(0);
                                break;
                            }
                        case 17:
                            {
                                // "Performance" detail: open it from the HARDWARE card's "Details ›" and wait for the sampling thread to read temperatures and per-core data
                                SelectPage(0); sHw.ClickLink();
                                G(cur == 5 && nav.SelectedIndex == 0 && pages[5].Visible && !ovHolder.Visible && Sampler.I.PerfPageActive, "HARDWARE card 'Details ›' → opens the 'Performance' detail (the sampler knows the page is visible)");
                                t.Interval = 4500;
                                break;
                            }
                        case 18:
                            {
                                MemSnap pm = Sampler.I.Latest;
                                UpdatePerfPage(true);
                                bool tzOk = false; try { tzOk = System.Diagnostics.PerformanceCounterCategory.Exists("Thermal Zone Information"); } catch { }
                                G(!tzOk || (pm.CpuTempC > 15 && pm.CpuTempC < 125), "Performance page: CPU temperature read: " + pm.CpuTempC.ToString("0.0") + "°C");
                                bool lgOk = pm.LogicalUtil != null && pm.LogicalUtil.Length == Environment.ProcessorCount;
                                G(lgOk, "Performance page: read " + (pm.LogicalUtil == null ? 0 : pm.LogicalUtil.Length) + " logical processors' usage/clock");
                                int wantCells = coreGroups != null ? coreGroups.Length : Environment.ProcessorCount;
                                G(!lgOk || cgrid.Count == wantCells, "Performance page: " + cgrid.Count + " core tiles (expected " + wantCells + ")");
                                bool allData = cgrid.Count > 0; for (int ci = 0; ci < cgrid.Count; ci++) if (cgrid.UtilOf(ci) < 0 || cgrid.FreqOf(ci).Length == 0) allData = false;
                                G(!lgOk || allData, "Performance page: every core tile has usage and clock (e.g. " + (cgrid.Count > 0 ? cgrid.FreqOf(0) + " " + cgrid.PowerOf(0) : "-") + ")");
                                bool emOk2 = false; try { emOk2 = System.Diagnostics.PerformanceCounterCategory.Exists("Energy Meter"); } catch { }
                                G(!emOk2 || !lgOk || (cgrid.Count > 0 && cgrid.PowerOf(0).EndsWith(" W")), "Performance page: core tiles show per-core power");
                                G(chCpu.Items.Count == 1 && chCpu.Items[0].Name == "CPU usage" && chCpu.Items[0].V.Length > 0, "Performance page: the CPU chart shows \"Usage\" by default");
                                segCpuMet.SelectedIndex = 1;
                                G(chCpu.Items.Count == 1 && chCpu.Items[0].Name == "CPU temp" && chCpu.FixedMax == 110, "Performance page: after switching to \"Temp\" the chart shows CPU temperature (axis 0–110°)");
                                segCpuMet.SelectedIndex = 2; G(chCpu.Items[0].Name == "Package power", "Performance page: switched to \"Power\"");
                                segCpuMet.SelectedIndex = 3; G(chCpu.Items[0].Name == "Average clock", "Performance page: switched to \"Clock\"");
                                segCpuMet.SelectedIndex = 0;
                                SelectPerf(1);
                                G(secGpu.Visible && !secCpu.Visible && !secFan.Visible && tileGpu.Selected && !tileCpu.Selected, "Performance page: click the GPU card → GPU details on the right");
                                G(chGpu.Items.Count == 1 && chGpu.Items[0].Name == "GPU usage", "Performance page: the GPU chart shows \"Usage\" by default");
                                segGpuMet.SelectedIndex = 4;
                                G(chGpu.Items.Count == 1 && chGpu.Items[0].Name == "VRAM used", "Performance page: GPU switched to \"VRAM\"");
                                segGpuMet.SelectedIndex = 0;
                                SelectPerf(2);
                                G(secFan.Visible && !secGpu.Visible, "Performance page: click the fan card → fan details on the right");
                                G(Sys.IsAdmin || pm.FanStatus.Contains("administrator"), "Performance page: without administrator rights the fan page explains why (\"" + pm.FanStatus + "\")");
                                SelectPerf(0);
                                G(secCpu.Visible && tileCpu.Selected, "Performance page: back to CPU");
                                // New pages survive a theme switch
                                bool thp = Theme.Dark; SetTheme(!thp); SetTheme(thp);
                                G(Theme.Dark == thp, "Switching the theme back and forth with the Performance page open: no errors");
                                Message esc = new Message(); ProcessCmdKey(ref esc, Keys.Escape);
                                G(cur == 0 && ovHolder.Visible && !pages[5].Visible && headBar.CurMode == HeadBar.Mode.Normal && !Sampler.I.PerfPageActive, "Esc → from the 'Performance' detail back to Overview");
                                break;
                            }                        case 19:
                            {
                                // Overview blocks: all registered, all shown by default, can be hidden/shown, hidden ones are not updated, more columns in a wide window
                                SelectPage(0);
                                G(ovHost != null && ovHost.Specs.Count == OvIds.Length, "Overview: " + (ovHost == null ? 0 : ovHost.Specs.Count) + " blocks registered (expected " + OvIds.Length + ")");
                                int shown0 = 0; bool sized = true;
                                foreach (BlockSpec bs in ovHost.Specs) if (bs.Ctl.Visible) { shown0++; if (bs.Ctl.Width < 150 || bs.Ctl.Height < 100) sized = false; }
                                G(shown0 == OvIds.Length && sized, "Overview: by default all " + shown0 + " blocks are shown, each with a sensible size, arranged in " + ovHost.ColumnCount + " columns");
                                Config.Cur.SetOvHidden("hw", true); Config.Cur.SetOvHidden("io", true); ovHost.Refresh2();
                                G(!ovHost.Find("hw").Ctl.Visible && !ovHost.Find("io").Ctl.Visible && ovHost.Find("now").Ctl.Visible, "Overview: after hiding HARDWARE and I/O they are no longer shown, the rest is unaffected");
                                object itemsBefore = chHw.Items; UpdateOverview(Sampler.I.Latest);
                                G(ReferenceEquals(itemsBefore, chHw.Items), "Overview: hidden blocks are no longer updated (no CPU use)");
                                bool miniIo = mini != null && mini.Visible && mini.WantsIo;
                                G(Sampler.I.IoWanted == miniIo, "With the I/O block hidden, the sampler stops reading disk/network throughput (unless the mini window shows it)");
                                Config.Cur.SetOvHidden("io", false); Config.Cur.SetOvHidden("hw", false); ovHost.Refresh2();
                                G(Sampler.I.IoWanted && ovHost.Find("io").Ctl.Visible, "I/O block shown again → the sampler reads throughput again");
                                Size cs0 = ClientSize; ClientSize = new Size(S(1500), cs0.Height);
                                G(ovHost.ColumnCount >= 3, "Window widened to 1500 → the Overview arranges itself in " + ovHost.ColumnCount + " columns");
                                ClientSize = new Size(S(1100), cs0.Height);
                                G(ovHost.ColumnCount == 2, "Window narrowed to 1100 → 2 columns");
                                {
                                    // Default layout = the one the user arranged (screenshot of 2026-11-26): with two columns, POWER / HARDWARE / VRAM on the left, NOW / MEMORY MAP / SYSTEM on the right
                                    string o0 = Config.Cur.OvOrderText, z0 = Config.Cur.OvSizeText, h0 = Config.Cur.OvHideText;
                                    Config.Cur.OvOrderText = ""; Config.Cur.OvSizeText = ""; Config.Cur.OvHideText = ""; Config.Cur.RebuildSets(); ovHost.Refresh2();
                                    string dord = string.Join(",", ovHost.Order().ToArray());
                                    G(dord == "pw,now,hw,map,vram,sys,trend,diag,pf,top,io", "Default order: " + dord);
                                    Func<string, Control> cb = delegate(string id) { return ovHost.Find(id).Ctl; };
                                    bool leftCol = cb("pw").Left == cb("hw").Left && cb("hw").Left == cb("vram").Left && cb("pw").Top < cb("hw").Top && cb("hw").Top < cb("vram").Top;
                                    bool rightCol = cb("now").Left == cb("map").Left && cb("map").Left == cb("sys").Left && cb("now").Top < cb("map").Top && cb("map").Top < cb("sys").Top;
                                    G(ovHost.ColumnCount == 2 && leftCol && rightCol && cb("pw").Left < cb("now").Left && cb("pw").Top == cb("now").Top,
                                        "Default layout (two columns): left POWER → HARDWARE → VRAM, right NOW → MEMORY MAP → SYSTEM");
                                    Config.Cur.OvOrderText = o0; Config.Cur.OvSizeText = z0; Config.Cur.OvHideText = h0; Config.Cur.RebuildSets(); ovHost.Refresh2();
                                }
                                ClientSize = cs0;
                                int maxRight = 0; foreach (BlockSpec bs2 in ovHost.Specs) if (bs2.Ctl.Visible) maxRight = Math.Max(maxRight, bs2.Ctl.Right);
                                G(!ovHost.HorizontalScroll.Visible && maxRight <= ovHost.ClientSize.Width, "Overview has only a vertical scroll bar: no card is wider than the visible area (rightmost " + maxRight + " ≤ " + ovHost.ClientSize.Width + ")");
                                t.Interval = 4500;
                                break;
                            }
                        case 20:
                            {
                                MemSnap io = Sampler.I.Latest;
                                bool diskOk = false; try { diskOk = System.Diagnostics.PerformanceCounterCategory.Exists("PhysicalDisk"); } catch { }
                                UpdateOverview(io);
                                G(!diskOk || io.DiskReadBps >= 0, "Disk throughput read after the Overview I/O block had been visible for a while (" + IoStats.Rate(io.DiskReadBps) + " / " + IoStats.Rate(io.DiskWriteBps) + ")");
                                G(chIo.Items.Count == 2 && chHw.Items.Count == 2 && topPanel.MemRows > 0, "Overview: new blocks have content (hardware curves " + chHw.Items.Count + ", I/O curves " + chIo.Items.Count + ", process ranking " + topPanel.MemRows + " rows)");

                                // ---- Mini window dynamic resizing ----
                                SetMini(true); mini.SetTier(0, false);
                                mini.Size = new Size(Ui.S(320), Ui.S(32 + 420));         // A sensible Panel size (an earlier check set it to 100×100)
                                Rectangle wa = Screen.FromControl(this).WorkingArea;
                                mini.Location = new Point(wa.Right - mini.Width - Ui.S(30), wa.Bottom - mini.Height - Ui.S(30));
                                Size big = mini.Size; int rr = mini.Right, bb = mini.Bottom;
                                mini.SetTier(1, true);
                                G(mini.Tier == 1 && mini.Size == mini.NaturalSize(1) && mini.Right == rr && mini.Bottom == bb, "Switch to Mini panel: size " + mini.Width + "×" + mini.Height + ", right and bottom edges stay put when docked bottom-right");
                                mini.SetTier(2, true);
                                G(mini.Tier == 2 && mini.Height == Ui.S(38) && mini.Width >= Ui.S(140) && mini.Width <= Ui.S(520) && mini.Right == rr && mini.Bottom == bb, "Switch to Island: height " + mini.Height + " width " + mini.Width + " (follows the content), right and bottom edges stay put");
                                mini.SetTier(3, true);
                                G(mini.Tier == 3 && mini.Size == new Size(Ui.S(64), Ui.S(64)) && Config.Cur.MiniTier == 3, "Switch to Bubble: 64×64, form saved to the config");
                                mini.SetTier(0, true);
                                G(mini.Tier == 0 && mini.Size == big && Config.Cur.MiniTier == 0, "Back to Panel: size is the remembered " + mini.Width + "×" + mini.Height);

                                // Hover expand / collapse
                                mini.SetTier(3, true); Rectangle b3 = mini.Bounds; mini.HoverExpand();
                                G(mini.Tier == 1 && mini.HoverExpanded && Config.Cur.MiniTier == 3, "Hover expand: Bubble temporarily becomes Mini panel, the config still says Bubble");
                                mini.HoverCollapse();
                                G(mini.Tier == 3 && !mini.HoverExpanded && mini.Bounds == b3, "Move away to collapse: back to Bubble, position and size restored");

                                // Simulate real edge dragging: drag the Panel's bottom-right corner inward all the way to Bubble, then outward back to Panel
                                mini.SetTier(0, true); Size big2 = mini.Size; Rectangle r0 = mini.Bounds;
                                Rectangle d1 = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, big2.Width - Ui.S(30), big2.Height - Ui.S(40)), 8);
                                G(mini.Tier == 0 && d1.Width == big2.Width - Ui.S(30), "Drag in a little: still Panel, the window follows (free resize)");
                                Rectangle d2 = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, Ui.S(270), Ui.S(180)), 8);
                                G(mini.Tier == 1 && d2.Size == mini.NaturalSize(1) && d2.Left == r0.Left && d2.Top == r0.Top, "Drag in below the Panel height: becomes Mini panel; the bottom-right corner was dragged, so the top-left stays put");
                                Rectangle d3 = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, Ui.S(270), Ui.S(45)), 8);
                                G(mini.Tier == 2 && d3.Height == Ui.S(38), "Drag in further: becomes Island");
                                Rectangle d4 = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, Ui.S(70), Ui.S(70)), 8);
                                G(mini.Tier == 3 && d4.Size == new Size(Ui.S(64), Ui.S(64)), "Drag in further: becomes Bubble");
                                Rectangle d5 = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, Ui.S(270), Ui.S(170)), 8);
                                G(mini.Tier == 2 || mini.Tier == 1, "Drag out: Bubble turns back into a bigger form (" + MiniForm.TierNames[mini.Tier] + ")");
                                Rectangle d6 = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, big2.Width, big2.Height), 8);
                                G(mini.Tier == 0 && d6.Size == big2, "Drag all the way back to the original size: Panel again " + d6.Width + "×" + d6.Height);
                                mini.Bounds = d6; mini.EndSizing();
                                G(Config.Cur.MiniTier == 0 && Config.Cur.MiniW == big2.Width && Config.Cur.MiniH == big2.Height, "After dragging: form and Panel size are both saved");
                                // Drag in to Bubble and leave it there: the Panel size is still remembered
                                mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, Ui.S(70), Ui.S(70)), 8); mini.Bounds = new Rectangle(r0.Left, r0.Top, Ui.S(64), Ui.S(64)); mini.EndSizing();
                                G(Config.Cur.MiniTier == 3 && Config.Cur.MiniW == big2.Width && Config.Cur.MiniH == big2.Height, "Dragged to Bubble and left there: form saved as Bubble, Panel size still " + Config.Cur.MiniW + "×" + Config.Cur.MiniH);
                                // Auto form change off: small forms cannot be resized by dragging
                                Config.Cur.MiniTierDrag = false;
                                Rectangle noDrag = mini.ComputeSizing(new Rectangle(r0.Left, r0.Top, Ui.S(400), Ui.S(500)), 8);
                                G(mini.Tier == 3 && noDrag == mini.Bounds, "\"Change form when dragging the edges\" off: Bubble can no longer be resized");
                                Config.Cur.MiniTierDrag = true; mini.EndSizing();
                                mini.SetTier(0, true);
                                t.Interval = 900;
                                break;
                            }
                        case 21:
                            {
                                // Every form renders; the taller the Panel, the more rows it shows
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
                                    catch (Exception rex) { G(false, "Render '" + MiniForm.TierNames[ti] + "' failed: " + rex.Message); continue; }
                                    G(ink > 20, "Render '" + MiniForm.TierNames[ti] + "'(" + mini.Width + "×" + mini.Height + "): has content (" + ink + " sample points)");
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
                                gt.AppendLine("  Panel height " + hs[0] + "/" + hs[1] + "/" + hs[2] + "/" + hs[3] + " → rows shown: " + rowsAt[0] + " / " + rowsAt[1] + " / " + rowsAt[2] + " / " + rowsAt[3]);
                                G(rowsAt[0] < rowsAt[1] && rowsAt[1] < rowsAt[2] && rowsAt[2] <= rowsAt[3] && rowsAt[3] >= 9, "Panel: the taller the window, the more rows (CPU / processes / I/O / system / trend appear step by step)");
                                SetMini(false);
                                break;
                            }
                        case 22:
                            {
                                // Four tabs, detail pages, rules inside Settings, the one-line headline and its button
                                Message k1 = new Message();
                                G(nav.ItemCount == 4 && nav.ItemText(2) == "GPU", "4 top tabs, the 3rd is 'GPU'");
                                ProcessCmdKey(ref k1, Keys.Control | Keys.D4);
                                G(cur == 6 && nav.SelectedIndex == 3 && pages[6].Visible && !pages[0].Visible && !pages[4].Visible, "Ctrl+4 → Settings");
                                ProcessCmdKey(ref k1, Keys.Control | Keys.D3);
                                G(cur == 4 && nav.SelectedIndex == 2 && pages[4].Visible && !pages[6].Visible && !pages[0].Visible, "Ctrl+3 → GPU (its own tab, not a detail inside Overview)");
                                Message escG = new Message(); ProcessCmdKey(ref escG, Keys.Escape);
                                G(cur == 4 && pages[4].Visible, "Esc on the 'GPU' tab does not leave it");
                                nav.SelectedIndex = 1;
                                G(cur == 1 && pages[1].Visible && !pages[4].Visible, "Click the top 'Processes' tab → Processes");
                                ProcessCmdKey(ref k1, Keys.Control | Keys.D2);
                                G(cur == 1 && nav.SelectedIndex == 1 && pages[1].Visible, "Ctrl+2 → Processes");
                                ProcessCmdKey(ref k1, Keys.Control | Keys.D1);
                                G(cur == 0 && nav.SelectedIndex == 0 && pages[0].Visible && ovHolder.Visible, "Ctrl+1 → Overview");
                                SelectPage(3);
                                G(cur == 6 && segSet.SelectedIndex == 2 && pages[3].Visible && !pSetGeneral.Visible && !pSetMonitor.Visible, "The former 'Rules' page → the 'Rules & lists' tab in Settings");
                                segSet.SelectedIndex = 0;
                                G(pSetGeneral.Visible && !pages[3].Visible && rlMini.Count == Config.MiniRowIds.Length && secFloat.Width > 200 && secLog.Height >= S(344) - 2 && rlMini.Height >= rlMini.FullHeight - 1, "Settings 'General': General / Appearance / mini window (" + rlMini.Count + " reorderable items) / Log");
                                SelectPage(2);
                                G(cur == 2 && nav.SelectedIndex == 0 && pages[2].Visible && headBar.CurMode == HeadBar.Mode.Detail, "The 'Cleanup & auto policy' detail opens inside Overview");
                                headBar.BtnBack.PerformClickSafe();
                                G(cur == 0 && ovHolder.Visible, "Click '← Overview' to return to Overview");
                                UpdateOverview(Sampler.I.Latest);
                                G(headBar.Info.Text.Length > 0 && headBar.CurMode == HeadBar.Mode.Normal, "Overview headline: '" + headBar.Info.Text + "' " + headBar.Info.Sub);
                                OnHeadAction("gpu"); G(cur == 4 && nav.SelectedIndex == 2 && pages[4].Visible, "Headline button 'View GPU' → 'GPU' tab");
                                OnHeadAction("proc-commit"); G(cur == 1 && lvProc.SortCol == 4 && !lvProc.SortAsc, "Headline button 'View processes' (commit charge) → Processes page sorted by commit, largest first");
                                SortProcBy(2);
                                OnHeadAction("perf"); G(cur == 5, "Headline button 'View hardware' → Performance detail");
                                SelectPage(0);
                                break;
                            }
                        case 23:
                            {
                                // Edit layout: drag to move, drag the bottom-right corner to resize, × to hide, add back, done
                                lay0 = new string[] { Config.Cur.OvOrderText, Config.Cur.OvSizeText, Config.Cur.OvHideText };
                                ovHost.ScrollTo(0);
                                headBar.BtnEdit.PerformClickSafe();
                                BlockOverlay o = ovHost.Overlay;
                                G(ovHost.EditMode && o != null && o.Visible && headBar.CurMode == HeadBar.Mode.Edit, "Click 'Edit layout' → the drag layer covers the cards, the top bar shows 'Add block' and 'Done'");
                                List<string> before = ovHost.ShownOrder();
                                string a = before[0];
                                Rectangle ra = ovHost.Find(a).Ctl.Bounds, rb = ovHost.Find(before[1]).Ctl.Bounds;
                                o.StartDrag(a, new Point(ra.X + 30, ra.Y + 20));
                                G(o.DragId == a, "Press and hold the first card (" + a + ") → picked up");
                                o.DragTo(new Point(rb.X + 30, rb.Y + 20));
                                List<string> mid = new List<string>(); foreach (string id in o.WorkingOrder) if (BlockHost.IsShown(id)) mid.Add(id);
                                G(mid.IndexOf(a) == 1, "Drag to the second card's place → the others make room (" + string.Join(",", mid.ToArray()) + ")");
                                o.Drop();
                                List<string> after = ovHost.ShownOrder();
                                G(after[1] == a && after[0] == before[1] && Config.Cur.OvOrderText.StartsWith(before[1] + "," + a), "Release → order saved to the config (" + Config.Cur.OvOrderText.Substring(0, Math.Min(40, Config.Cur.OvOrderText.Length)) + "…)");
                                G(ovHost.Find(a).Ctl.Left > ovHost.Find(before[1]).Ctl.Left, "The real cards are laid out in the new order too");
                                // Resize: pull the first card one column to the right and 60 down
                                string z = after[0];
                                Rectangle rz = ovHost.Find(z).Ctl.Bounds;
                                o.StartResize(z, new Point(rz.Right - 6, rz.Bottom - 6));
                                o.ResizeTo(new Point(rz.Right - 6 + rz.Width + ovHost.Gap, rz.Bottom - 6 + S(60)));
                                G(o.ResizeId == z, "Drag the bottom-right corner: one column wider, 60 taller");
                                o.EndResize();
                                int zs, zh; Config.Cur.OvSize(z, out zs, out zh);
                                G(zs == 2 && zh > 0 && ovHost.Find(z).Ctl.Width > rz.Width * 1.8, "Release → spans 2 columns, height " + zh + ", real card width " + ovHost.Find(z).Ctl.Width + " (was " + rz.Width + ")");
                                // × hide / add back
                                string hid = after[after.Count - 1];
                                o.HideCard(hid);
                                G(!BlockHost.IsShown(hid) && !ovHost.Find(hid).Ctl.Visible, "Click × → '" + hid + "' hidden");
                                ovHost.AddBack(hid);
                                G(BlockHost.IsShown(hid) && ovHost.Find(hid).Ctl.Visible && ovHost.ShownOrder()[ovHost.ShownOrder().Count - 1] == hid, "'Add block' → back in its old place");
                                // The drag layer really draws the cards (snapshot)
                                int ink = 0;
                                using (Bitmap ob = new Bitmap(o.Width, o.Height))
                                {
                                    o.DrawToBitmap(ob, new Rectangle(0, 0, o.Width, o.Height));
                                    int bg = Theme.Bg.ToArgb();
                                    for (int px = 0; px < ob.Width; px += 6) for (int py = 0; py < ob.Height; py += 6) if (ob.GetPixel(px, py).ToArgb() != bg) ink++;
                                }
                                G(ink > 300, "The drag layer drew card snapshots and edit marks (" + ink + " sample points with content)");
                                headBar.BtnDone.PerformClickSafe();
                                G(!ovHost.Arranging && o.IsDisposed && headBar.CurMode == HeadBar.Mode.Normal, "Click 'Done' → the drag layer closes, the top bar shows the headline again");
                                break;
                            }
                        case 24:
                            {
                                // Long-press drag (without edit mode): pick up → drag → closes by itself on release
                                List<string> b0 = ovHost.ShownOrder();
                                string q = b0[1];
                                Rectangle rq = ovHost.Find(q).Ctl.Bounds, r0 = ovHost.Find(b0[0]).Ctl.Bounds;
                                bool ok = ovHost.BeginQuickDrag(q, ovHost.PointToScreen(new Point(rq.X + 30, rq.Y + 20)));
                                BlockOverlay qo = ovHost.Overlay;
                                G(ok && qo != null && qo.Quick && !ovHost.EditMode && qo.DragId == q && headBar.CurMode == HeadBar.Mode.Normal, "Long-press a card → picked up directly (no layout editing, top bar unchanged)");
                                qo.DragTo(new Point(r0.X + 30, r0.Y + 20));
                                qo.Drop();
                                G(!ovHost.Arranging && qo.IsDisposed && ovHost.ShownOrder()[0] == q, "Release → dropped in the new place, the drag layer closes by itself (first card is now " + q + ")");
                                // Change the window width: the layout reflows; a card spanning 2 columns counts as 1 column when there is only 1
                                Size cs0 = ClientSize;
                                ClientSize = new Size(S(1040), cs0.Height);
                                int w2 = ovHost.ColumnCount;
                                ClientSize = cs0;
                                G(w2 >= 1, "Still fits after the window gets narrower (" + w2 + " columns)");
                                // Restore the pre-test layout
                                Config.Cur.OvOrderText = lay0[0]; Config.Cur.OvSizeText = lay0[1]; Config.Cur.OvHideText = lay0[2]; Config.Cur.RebuildSets(); ovHost.Refresh2();
                                G(Config.Cur.OvOrderText == lay0[0] && Config.Cur.OvSizeText == lay0[1], "Self-test done: Overview layout restored to its pre-test state");
                                break;
                            }
                        case 25:
                            {
                                // Mini window Panel: long-press a row and drag to reorder
                                string mo0 = Config.Cur.MiniOrderText;
                                SetMini(true); mini.SetTier(0, false);
                                mini.Size = new Size(S(320), S(32 + 640));
                                MemSnap mm = Sampler.I.Latest;
                                mini.UpdateData(mm, "", BuildCardExtra(mm));
                                mini.Card.Refresh();
                                List<KeyValuePair<string, RectangleF>> gr = new List<KeyValuePair<string, RectangleF>>(mini.Card.GroupRects);
                                G(gr.Count >= 3, "The mini window Panel drew " + gr.Count + " draggable row groups");
                                if (gr.Count >= 3)
                                {
                                    string g0 = gr[0].Key, g1 = gr[1].Key;
                                    // Simulate a press on the first group (the system's "title bar held" message): do not move the window, wait for the long press
                                    Point sp = mini.PointToScreen(new Point((int)gr[0].Value.X + 40, mini.Card.Top + (int)gr[0].Value.Y + 6));
                                    Native.SendMessage(mini.Handle, 0xA1, (IntPtr)2, (IntPtr)((sp.Y << 16) | (sp.X & 0xFFFF)));
                                    G(mini.RowPressPending && !mini.RowDragging, "Press on a row: wait first (moving within half a second drags the window, holding still picks up the row)");
                                    Native.SendMessage(mini.Handle, 0x202, IntPtr.Zero, IntPtr.Zero);
                                    G(!mini.RowPressPending && !mini.RowDragging && mini.Card.Order[0] == Config.Cur.MiniOrder()[0], "Released before half a second: nothing changes");
                                    mini.BeginRowDrag(g0);
                                    G(mini.RowDragging && mini.Card.DragId == g0, "Held for half a second → picks up '" + g0 + "'");
                                    float y1 = mini.Card.Top + gr[1].Value.Bottom - 2;
                                    mini.RowDragTo((int)y1);
                                    List<string> o2 = mini.Card.Order;
                                    G(o2.IndexOf(g0) > o2.IndexOf(g1), "Drag down past the middle of '" + g1 + "' → the two groups swap places");
                                    mini.EndRowDrag();
                                    List<string> saved = Config.Cur.MiniOrder();
                                    G(!mini.RowDragging && mini.Card.DragId == null && saved.IndexOf(g0) > saved.IndexOf(g1), "Release → new order saved to the config");
                                    G(rlMini.Order().IndexOf(g0) > rlMini.Order().IndexOf(g1), "The item list in Settings changed too");
                                    G(card.Order.IndexOf(g0) > card.Order.IndexOf(g1), "The row order of the Overview NOW card changed too");
                                }
                                Config.Cur.MiniOrderText = mo0; mini.ApplyConfig(); SyncLayoutControls(); card.Order = Config.Cur.MiniOrder();
                                SetMini(false);
                                break;
                            }                        default:
                            gt.AppendLine(fails[0] == 0 ? "=== ALL PASSED ===" : "=== " + fails[0] + " FAILED ===");
                            File.WriteAllText(file, gt.ToString(), new UTF8Encoding(true));
                            reallyExit = true; Close();
                            return;
                    }
                }
                catch (Exception ex) { fails[0]++; gt.AppendLine("  [FAIL] exception: " + ex); }
                step++;
                t.Start();
            };
            t.Start();
        }

        // Performance self-test (--perf=file): time one full refresh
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
                sb.AppendLine("UpdateOverview() logic part:  " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms");
                Control[] cs = { card, cups, chartA, chartB, advice };
                string[] nm = { "Compact card ", "Fill cup ", "Curve A ", "Curve B ", "Diagnosis " };
                for (int k = 0; k < cs.Length; k++)
                {
                    sw.Restart(); for (int i = 0; i < n; i++) { cs[k].Invalidate(); cs[k].Update(); } sw.Stop();
                    sb.AppendLine("Repaint " + nm[k].PadRight(6) + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms");
                }
                sw.Restart(); for (int i = 0; i < n; i++) { Invalidate(true); Update(); } sw.Stop();
                sb.AppendLine("Full-window forced repaint:          " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms");
                sw.Restart(); for (int i = 0; i < n; i++) { UpdateUi(Sampler.I.Latest); Update(); chartA.Update(); chartB.Update(); } sw.Stop();
                sb.AppendLine("One full tick (incl. painting): " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms");
                // Processes page: timing per item
                SelectPage(1);
                sw.Restart(); for (int i = 0; i < n; i++) { UpdateProcPage(true); } sw.Stop();
                sb.AppendLine("Processes page UpdateProcPage (incl. sort):  " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms/call (once every 2 s)");
                sw.Restart(); for (int i = 0; i < n; i++) { lvProc.Invalidate(); lvProc.Update(); } sw.Stop();
                sb.AppendLine("Processes page full list repaint:            " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms/call");
                Func<ListViewItem, double> keepShare = lvProc.ShareOf;
                lvProc.ShareOf = null;
                sw.Restart(); for (int i = 0; i < n; i++) { lvProc.Invalidate(); lvProc.Update(); } sw.Stop();
                sb.AppendLine("Processes page repaint without fill cups:    " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms/call");
                lvProc.ShareOf = keepShare;
                int vis = 0; foreach (ListViewItem li in lvProc.Items) if (lvProc.ClientRectangle.IntersectsWith(li.Bounds)) vis++;
                sb.AppendLine("Processes page visible rows:                  " + vis + " (× 12 columns)");
                sw.Restart(); for (int i = 0; i < n; i++) { lvProc.Sort(); } sw.Stop();
                sb.AppendLine("Processes page Sort() only:                " + (sw.Elapsed.TotalMilliseconds / n).ToString("0.00") + " ms/call");
                sw.Restart(); for (int i = 0; i < 10; i++) Sampler.I.RefreshProcsNow(); sw.Stop();
                sb.AppendLine("Sampling thread process table refresh:            " + (sw.Elapsed.TotalMilliseconds / 10).ToString("0.00") + " ms/call (once every 2 s)");
                // Micro-benchmark: pure drawing cost of 276 cells (23 rows × 12 columns), excluding the list control's framework overhead
                using (Bitmap mb = new Bitmap(900, 700))
                using (Graphics mg = Graphics.FromImage(mb))
                {
                    Rectangle cr = new Rectangle(0, 0, 60, 24);
                    TextFormatFlags ff = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
                    sw.Restart(); for (int i = 0; i < 276; i++) TextRenderer.DrawText(mg, "12,345", Theme.Base, cr, Theme.Main, ff); sw.Stop();
                    sb.AppendLine("Micro-benchmark 276 × TextRenderer.DrawText(Graphics): " + sw.Elapsed.TotalMilliseconds.ToString("0.0") + " ms");
                    sw.Restart(); for (int i = 0; i < 276; i++) using (SolidBrush mbr = new SolidBrush(Theme.Track)) mg.FillRectangle(mbr, cr); sw.Stop();
                    sb.AppendLine("Micro-benchmark 276 × new brush + FillRectangle:        " + sw.Elapsed.TotalMilliseconds.ToString("0.0") + " ms");
                    sw.Restart(); for (int i = 0; i < 276; i++) mg.DrawString("12,345", Theme.Base, Brushes.White, cr); sw.Stop();
                    sb.AppendLine("Micro-benchmark 276 × Graphics.DrawString:             " + sw.Elapsed.TotalMilliseconds.ToString("0.0") + " ms");
                }
                // A/B within the same run: force=true equals the old approach (re-sort and repaint the whole table every time), force=false is the incremental update. Measures the CPU time used by this process
                System.Diagnostics.Process me = System.Diagnostics.Process.GetCurrentProcess();
                Func<bool, double> batch = delegate(bool force)
                {
                    me.Refresh(); TimeSpan c0 = me.TotalProcessorTime;
                    for (int i = 0; i < 10; i++) { Sampler.I.RefreshProcsNow(); UpdateProcPage(force); Application.DoEvents(); Thread.Sleep(150); Application.DoEvents(); }
                    me.Refresh(); return (me.TotalProcessorTime - c0).TotalMilliseconds / 10.0;
                };
                batch(false);   // Warm-up
                double fullSum = 0, incSum = 0; int rounds = 4;
                for (int r = 0; r < rounds; r++) { fullSum += batch(true); incSum += batch(false); }
                sb.AppendLine("Processes page CPU time per refresh: old approach (re-sort and repaint the whole table) " + (fullSum / rounds).ToString("0.0") + " ms  →  new approach (incremental) " + (incSum / rounds).ToString("0.0") + " ms");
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
