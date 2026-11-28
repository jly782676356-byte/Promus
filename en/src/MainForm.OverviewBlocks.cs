using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;

namespace Promus
{
    // Overview page: made of several "blocks", each a separate card that can be shown or hidden from the "Blocks" menu at the top right / in Settings;
    // laid out automatically in 1~4 columns depending on the window width, with a scroll bar when they don't fit (layout in OverviewBlocks.cs). Hidden blocks are not updated, so they cost no CPU.
    internal sealed partial class MainForm
    {
        BlockHost ovHost;
        HeadBar headBar;
        Panel ovPage, ovHolder;
        Section sHw, sTop, sIo, sSys, sNowSec, sAdvSec, sMapSec, sTrendSec, sPfSec;
        StatStrip stHw, stIo, stSys;
        LineChart chHw, chIo;
        TopProcPanel topPanel;
        // Detail pages (the former "Cleanup" and "Performance" pages): no tab of their own at the top; opened from "Details ›" at the top right of an Overview card or from the top button.
        // The "GPU" page is used a lot, so it is still a tab at the top (added back at the user's request on 2026-11-26)
        static readonly int[] DetailPages = { 2, 5 };
        static bool IsDetail(int i) { return i == 2 || i == 5; }
        static string DetailTitle(int i) { return i == 2 ? "Cleanup & auto policy" : "Performance"; }
        static string DetailSub(int i)
        {
            return i == 2 ? "Pick cleanup items · last cleanup result · auto policy · Esc back to Overview"
                : "CPU · GPU · fans · usage and clock of every core · Esc back to Overview";
        }

        // Ids of all blocks (order = default order) and the names shown in the menu
        // Default order follows the user's own arrangement (2026-11-26): with two columns, left POWER / HARDWARE / VRAM, right NOW / MEMORY MAP / SYSTEM
        public static readonly string[] OvIds = { "pw", "now", "hw", "map", "vram", "sys", "trend", "diag", "pf", "top", "io" };
        public static readonly string[] OvNames = {
            "POWER  Power chart", "NOW  Current status", "HARDWARE  Temperature · power · fans", "MEMORY MAP  Memory breakdown", "VRAM  VRAM ranking",
            "SYSTEM  System overview", "TREND  Usage · commit · standby chart", "DIAGNOSIS  Diagnosis & advice", "PAGING  Paging chart", "TOP  Biggest processes", "I/O  Disk & network" };

        static bool Sh(string id) { return BlockHost.IsShown(id); }

        // ================= Overview page =================
        Panel BuildOverview()
        {
            Panel page = new Panel(); page.BackColor = Theme.Bg; ovPage = page;
            ovHolder = new Panel(); ovHolder.Dock = DockStyle.Fill; ovHolder.BackColor = Theme.Bg; ovHolder.Padding = new Padding(S(16), S(10), S(16), S(12));
            ovHost = new BlockHost(); ovHost.Dock = DockStyle.Fill;
            ovHolder.Controls.Add(ovHost);
            page.Controls.Add(ovHolder);

            // Top: one-line verdict + action button + "Edit layout" (while editing: "Add block" "Done"; while viewing details: "← Overview")
            headBar = new HeadBar(); headBar.Dock = DockStyle.Top;
            page.Controls.Add(headBar);
            headBar.BtnEdit.Click += delegate { ovHost.BeginEdit(); };
            headBar.BtnDone.Click += delegate { ovHost.EndEdit(); };
            headBar.BtnAdd.Click += delegate { ovHost.ShowAddMenu(headBar.BtnAdd); };
            headBar.BtnBack.Click += delegate { SelectPage(0); };
            headBar.ActionClicked += OnHeadAction;
            ovHost.EditChanged += delegate { SyncHeadMode(); };
            tips.SetToolTip(headBar.BtnEdit, "Drag cards to move them, drag the bottom-right corner to resize, click × to hide (you can also long-press any card for about half a second to drag it)");

            // —— The original seven blocks ——
            sNowSec = new Section(); sNowSec.Title = "NOW|Current status";
            card = new CompactCard(); card.Order = Config.Cur.MiniOrder(); sNowSec.Controls.Add(card);
            sNowSec.Resize += delegate { card.SetBounds(S(2), S(30), sNowSec.Width - S(4), sNowSec.Height - S(33)); };

            sAdvSec = new Section(); sAdvSec.Title = "DIAGNOSIS|Diagnosis & advice";
            advice = new AdviceBox();
            lblLast = Ui.L("No cleanup run yet", Theme.Small, Theme.Dim, Theme.Bg); lblLast.AutoSize = false; lblLast.AutoEllipsis = true;
            sAdvSec.Controls.Add(advice); sAdvSec.Controls.Add(lblLast);
            sAdvSec.Resize += delegate
            {
                lblLast.SetBounds(S(14), sAdvSec.Height - S(26), sAdvSec.Width - S(28), S(18));
                advice.SetBounds(S(14), S(34), sAdvSec.Width - S(28), sAdvSec.Height - S(34) - S(30));
            };

            sMapSec = new Section(); sMapSec.Title = "MEMORY MAP|Fill level = share of physical memory";
            cups = new CupRow(); sMapSec.Controls.Add(cups);
            sMapSec.Resize += delegate { cups.SetBounds(S(6), S(30), sMapSec.Width - S(12), sMapSec.Height - S(34)); };

            Section sVram = new Section(); sVram.Title = "VRAM|VRAM ranking · same-name apps merged"; sVramSec = sVram;
            vram = new VramPanel(); sVram.Controls.Add(vram);
            sVram.Resize += delegate { vram.SetBounds(S(14), S(34), sVram.Width - S(28), sVram.Height - S(40)); };

            sTrendSec = new Section(); sTrendSec.Title = "TREND|Usage · commit · standby (hover for values)";
            chartA = new LineChart(); sTrendSec.Controls.Add(chartA);
            sTrendSec.Resize += delegate { chartA.SetBounds(S(8), S(30), sTrendSec.Width - S(16), sTrendSec.Height - S(36)); };

            sPfSec = new Section(); sPfSec.Title = "PAGING|Hard faults (pages/s)";
            chartB = new LineChart(); chartB.FixedMax = 0; chartB.AxisUnit = ""; sPfSec.Controls.Add(chartB);
            sPfSec.Resize += delegate { chartB.SetBounds(S(8), S(30), sPfSec.Width - S(16), sPfSec.Height - S(36)); };

            Section sPw = new Section(); sPw.Title = "POWER|Power (W)"; sPowerSec = sPw;
            chartC = new LineChart(); chartC.FixedMax = 0; chartC.AxisUnit = ""; sPw.Controls.Add(chartC);
            sPw.Resize += delegate { chartC.SetBounds(S(8), S(30), sPw.Width - S(16), sPw.Height - S(36)); };

            // —— The four new blocks ——
            BuildOvHw(); BuildOvTop(); BuildOvIo(); BuildOvSys();

            // "Details ›" at the top right of a card: opens the matching detail page; "GPU page ›" / "All processes ›" switch to the matching tab
            sHw.Link = "Details ›"; sHw.LinkClicked += delegate { SelectPage(5); };
            sPw.Link = "Details ›"; sPw.LinkClicked += delegate { SelectPage(5); };
            sVram.Link = "GPU page ›"; sVram.LinkClicked += delegate { SelectPage(4); };
            sTop.Link = "All processes ›"; sTop.LinkClicked += delegate { SelectPage(1); };
            sAdvSec.Link = "Cleanup options ›"; sAdvSec.LinkClicked += delegate { SelectPage(2); };

            //                          id       name            min  default h  stretch at column bottom
            ovHost.Add(new BlockSpec("pw", OvNames[0], sPw, 110, 170, true, 1));
            ovHost.Add(new BlockSpec("now", OvNames[1], sNowSec, 300, 380, true, 1));
            ovHost.Add(new BlockSpec("hw", OvNames[2], sHw, 220, 290, true, 1.2));
            ovHost.Add(new BlockSpec("map", OvNames[3], sMapSec, 140, 160, false, 0));
            ovHost.Add(new BlockSpec("vram", OvNames[4], sVram, 120, 170, false, 0));
            ovHost.Add(new BlockSpec("sys", OvNames[5], sSys, 150, 190, false, 0));
            ovHost.Add(new BlockSpec("trend", OvNames[6], sTrendSec, 130, 210, true, 2));
            ovHost.Add(new BlockSpec("diag", OvNames[7], sAdvSec, 120, 220, true, 2));
            ovHost.Add(new BlockSpec("pf", OvNames[8], sPfSec, 110, 160, true, 1));
            ovHost.Add(new BlockSpec("top", OvNames[9], sTop, 150, 210, true, 0.5));
            ovHost.Add(new BlockSpec("io", OvNames[10], sIo, 200, 260, true, 1));
            ovHost.Changed += delegate { SyncLayoutControls(); SyncWanted(); perfSnap = null; if (cur == 0 && Sampler.I.Latest != null) UpdateOverview(Sampler.I.Latest); };
            return page;
        }

        // Put the detail pages (Cleanup / Performance) into the Overview page, and "Rules" into the Settings page (called after all pages are built in the constructor)
        void AttachDetails()
        {
            foreach (int i in DetailPages) { pages[i].Dock = DockStyle.Fill; pages[i].Visible = false; ovPage.Controls.Add(pages[i]); }
            headBar.SendToBack();                    // Docking order: the bar on the top edge must come last so it claims the top first
            pages[3].Dock = DockStyle.Fill; pages[3].Visible = false; setPage.Controls.Add(pages[3]);
            setTabBar.SendToBack();
        }

        void SyncHeadMode()
        {
            if (headBar == null) return;
            if (IsDetail(cur)) { headBar.SetDetail(DetailTitle(cur), DetailSub(cur)); headBar.SetMode(HeadBar.Mode.Detail); }
            else headBar.SetMode(ovHost.EditMode ? HeadBar.Mode.Edit : HeadBar.Mode.Normal);
        }

        // Buttons on the verdict bar
        void OnHeadAction(string kind)
        {
            switch (kind)
            {
                case "clean": DoSmartClean(); break;
                case "proc-commit": SortProcBy(4); SelectPage(1); break;      // Sort by "Commit"
                case "proc-leak": SortProcBy(5); SelectPage(1); break;        // Sort by "leak slope"
                case "proc": SelectPage(1); break;
                case "gpu": SelectPage(4); break;
                case "perf": SelectPage(5); break;
            }
        }

        void SortProcBy(int col)
        {
            lvProc.SortCol = col; lvProc.SortAsc = false; procSorter.Col = col; procSorter.Asc = false;
            procStampSeen = -1; lvProc.Sort(); lvProc.Invalidate();
        }

        void UpdateHeadline(MemSnap m)
        {
            if (headBar == null || headBar.CurMode != HeadBar.Mode.Normal) return;
            HeadInfo h = Headline.Build(m, Sampler.I.Procs, Config.Cur.ShowGpu && Config.Cur.ShowVramTop ? Sampler.I.GpuTop(2) : null, Cleaner.Last, DateTime.Now);
            // The verdict is "All good" but the diagnosis still has long-standing attention items (e.g. kernel memory used by drivers on the high side): mention it on the second line so it agrees with the diagnosis card
            if (h.Level == 0 && Sh("diag") && advice != null && advice.Items != null)
            {
                int n = 0; foreach (Advice a in advice.Items) if (a.Level >= 1) n++;
                if (n > 0) h.Sub += "  ·  diagnosis has " + n + " notes";
            }
            headBar.SetInfo(h);
        }

        // ---- HARDWARE ----
        void BuildOvHw()
        {
            Section s = new Section(); s.Title = "HARDWARE|Temperature · power · clock · fans"; sHw = s;
            stHw = new StatStrip(); s.Controls.Add(stHw);
            chHw = new LineChart(); s.Controls.Add(chHw);
            s.Resize += delegate
            {
                int kv = stHw.RowH * 2;
                stHw.SetBounds(S(14), S(36), s.Width - S(28), kv);
                chHw.SetBounds(S(8), S(36) + kv + S(6), s.Width - S(16), Math.Max(S(60), s.Height - S(36) - kv - S(12)));
            };
        }

        void UpdateOvHw(MemSnap m, HistPoint[] h)
        {
            List<StatItem> l = new List<StatItem>();
            l.Add(new StatItem("CPU temp", m.CpuTempC >= 0 ? Deg(m.CpuTempC) : "—", m.CpuTempC >= 0 ? Thermal.CpuLevel(m.CpuTempC) : 0));
            l.Add(new StatItem("GPU temp", m.GpuTempC > 0 ? m.GpuTempC + "°C" : "—", m.GpuTempC > 0 ? Thermal.GpuLevel(m.GpuTempC, m.GpuTempSlowC) : 0));
            l.Add(new StatItem("CPU power", m.CpuW >= 0 ? Math.Round(m.CpuW).ToString("0") + " W" : "—", 0));
            l.Add(new StatItem("GPU power", m.GpuPowerW >= 0 ? m.GpuPowerW + " W" : "—", 0));
            l.Add(new StatItem("CPU clock", m.CpuFreqMHz > 0 ? GHz(m.CpuFreqMHz) : "—", 0));
            l.Add(new StatItem("GPU clock", m.GpuClockMHz > 0 ? m.GpuClockMHz + " MHz" : "—", 0));
            string need = m.FanStatus.Contains("administrator") ? "Needs admin" : "—";
            l.Add(new StatItem("CPU fan", m.Fan1Rpm >= 0 ? m.Fan1Rpm + " rpm" : need, 0));
            l.Add(new StatItem("GPU fan", m.Fan2Rpm >= 0 ? m.Fan2Rpm + " rpm" : need, 0));
            stHw.SetItems(l, 4);
            List<Series> it = new List<Series>();
            it.Add(new Series("CPU temp", Theme.Main, Col(h, delegate(HistPoint p) { return p.CpuTemp; }), "°C", true, DashStyle.Solid, 1.8f));
            it.Add(new Series("GPU temp", Theme.Main, Col(h, delegate(HistPoint p) { return p.GpuTemp; }), "°C", false, DashStyle.Dash, 1.6f));
            SetChart(chHw, h, it, 110, "°");
            string t = "HARDWARE|Temperature · power · clock · fans" + (!Config.Cur.ShowThermal && !Config.Cur.UseNvml ? " · temperature reading is off in Settings" : "");
            if (sHw.Title != t) sHw.Title = t;
        }

        // ---- TOP ----
        void BuildOvTop()
        {
            Section s = new Section(); s.Title = "TOP|Biggest processes · same names merged"; sTop = s;
            topPanel = new TopProcPanel(); s.Controls.Add(topPanel);
            s.Resize += delegate { topPanel.SetBounds(S(14), S(34), s.Width - S(28), s.Height - S(40)); };
        }

        // Merge processes by name and take the top n: memory by working set, CPU by percentage of the whole CPU
        public static void TopLists(List<ProcRow> rows, ulong totalMem, int n, out List<TopItem> mem, out List<TopItem> cpu)
        {
            Dictionary<string, double[]> g = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
            foreach (ProcRow r in rows)
            {
                double[] a;
                if (!g.TryGetValue(r.Name, out a)) { a = new double[3]; g[r.Name] = a; }
                a[0] += r.WS; a[1] += r.CpuPct; a[2] += 1;
            }
            List<KeyValuePair<string, double[]>> byMem = new List<KeyValuePair<string, double[]>>(g), byCpu = new List<KeyValuePair<string, double[]>>(g);
            byMem.Sort(delegate(KeyValuePair<string, double[]> x, KeyValuePair<string, double[]> y) { return y.Value[0].CompareTo(x.Value[0]); });
            byCpu.Sort(delegate(KeyValuePair<string, double[]> x, KeyValuePair<string, double[]> y) { return y.Value[1].CompareTo(x.Value[1]); });
            mem = new List<TopItem>(); cpu = new List<TopItem>();
            for (int i = 0; i < byMem.Count && mem.Count < n; i++)
            {
                TopItem t = new TopItem(); t.Name = byMem[i].Key; t.Count = (int)byMem[i].Value[2]; t.Value = Fmt.Bytes((ulong)byMem[i].Value[0]);
                t.Frac = totalMem > 0 ? byMem[i].Value[0] / totalMem : 0; mem.Add(t);
            }
            for (int i = 0; i < byCpu.Count && cpu.Count < n; i++)
            {
                if (byCpu[i].Value[1] < 0.3) break;                 // Entries under 0.3% of the whole CPU are not listed
                TopItem t = new TopItem(); t.Name = byCpu[i].Key; t.Count = (int)byCpu[i].Value[2]; t.Value = byCpu[i].Value[1].ToString("0.0") + "%";
                t.Frac = Math.Min(1.0, byCpu[i].Value[1] * Sys.Cores / 100.0);        // Small cup = how many fully busy cores it equals (capped at 1)
                cpu.Add(t);
            }
        }

        void UpdateOvTop(MemSnap m)
        {
            List<TopItem> a, b;
            TopLists(Sampler.I.Procs, m.Total, topPanel.Capacity, out a, out b);
            topPanel.SetData(a, b);
        }

        // ---- I/O ----
        void BuildOvIo()
        {
            Section s = new Section(); s.Title = "I/O|Disk & network"; sIo = s;
            stIo = new StatStrip(); s.Controls.Add(stIo);
            chIo = new LineChart(); s.Controls.Add(chIo);
            s.Resize += delegate
            {
                int kv = stIo.RowH * 2;
                stIo.SetBounds(S(14), S(36), s.Width - S(28), kv);
                chIo.SetBounds(S(8), S(36) + kv + S(6), s.Width - S(16), Math.Max(S(60), s.Height - S(36) - kv - S(12)));
            };
        }

        void UpdateOvIo(MemSnap m, HistPoint[] h)
        {
            bool on = Config.Cur.ShowIo;
            List<StatItem> l = new List<StatItem>();
            l.Add(new StatItem("Disk read", IoStats.Rate(m.DiskReadBps), 0));
            l.Add(new StatItem("Disk write", IoStats.Rate(m.DiskWriteBps), 0));
            l.Add(new StatItem("Disk busy", m.DiskBusyPct >= 0 ? Math.Round(m.DiskBusyPct).ToString("0") + "%" : "—", m.DiskBusyPct >= 95 ? 2 : 0));
            l.Add(new StatItem("Download", IoStats.Rate(m.NetRecvBps), 0));
            l.Add(new StatItem("Upload", IoStats.Rate(m.NetSentBps), 0));
            string nn = m.NetName ?? ""; if (nn.Length > 22) nn = nn.Substring(0, 22) + "…";
            l.Add(new StatItem("Busiest adapter", nn.Length > 0 ? nn : "—", 0));
            stIo.SetItems(l, 3);
            List<Series> it = new List<Series>();
            it.Add(new Series("Disk (read+write)", Theme.Main, Col(h, delegate(HistPoint p) { return p.DiskMBs; }), " MB/s", true, DashStyle.Solid, 1.8f));
            it.Add(new Series("Network (recv+send)", Theme.Main, Col(h, delegate(HistPoint p) { return p.NetMBs; }), " MB/s", false, DashStyle.Dash, 1.6f));
            SetChart(chIo, h, it, 0, "");
            string t = "I/O|Disk & network" + (!on ? " · off in Settings" : "");
            if (sIo.Title != t) sIo.Title = t;
        }

        // ---- SYSTEM ----
        void BuildOvSys()
        {
            Section s = new Section(); s.Title = "SYSTEM|System overview"; sSys = s;
            stSys = new StatStrip(); s.Controls.Add(stSys);
            s.Resize += delegate { stSys.SetBounds(S(14), S(36), s.Width - S(28), Math.Max(S(40), s.Height - S(42))); };
        }

        void UpdateOvSys(MemSnap m)
        {
            List<StatItem> l = new List<StatItem>();
            l.Add(new StatItem("Uptime", Uptime.Text(m.UptimeMs), 0));
            l.Add(new StatItem("Processes", m.Processes.ToString("N0"), 0));
            l.Add(new StatItem("Threads", m.Threads.ToString("N0"), 0));
            l.Add(new StatItem("Handles", m.Handles.ToString("N0"), m.Handles >= 2000000 ? 2 : 0));
            l.Add(new StatItem("Committed / limit", Fmt.Bytes(m.CommitTotal) + " / " + Fmt.Bytes(m.CommitLimit), m.CommitLevel >= 2 ? m.CommitLevel : 0));
            l.Add(new StatItem("Compressed memory", Fmt.Bytes(m.Compressed), 0));
            l.Add(new StatItem("System cache", Fmt.Bytes(m.SystemCache), 0));
            l.Add(new StatItem("Page file usage", m.PagefileUsedPct >= 0 ? m.PagefileUsedPct.ToString("0") + "%" : "—", 0));
            l.Add(new StatItem("Kernel paged pool", Fmt.Bytes(m.KernelPaged), m.KernelPaged >= 4UL * 1073741824UL ? 2 : 0));
            l.Add(new StatItem("Kernel nonpaged pool", Fmt.Bytes(m.KernelNonpaged), m.KernelNonpaged >= 2UL * 1073741824UL ? 2 : 0));
            string pw = !m.BatKnown ? "—" : (!m.BatPresent ? "No battery" : (m.AcOnline ? "Plugged in" : "On battery"));
            l.Add(new StatItem("Power source", pw, !m.AcOnline && m.BatKnown && m.BatPresent && m.BatPct >= 0 && m.BatPct < 20 ? 2 : 0));
            l.Add(new StatItem("Battery", m.BatKnown && m.BatPresent && m.BatPct >= 0 ? m.BatPct + "%" + (m.BatCharging ? " · charging" : (m.BatDischarging ? " · discharging" : "")) : "—", 0));
            stSys.SetItems(l, 4);
        }

        static string PctOf(ulong v, ulong total) { return total == 0 ? "" : (100.0 * v / total).ToString("0.0") + "%"; }
        static double FillOf(ulong v, ulong total) { return total == 0 ? 0 : (double)v / total; }

        // Which "read on demand" data someone currently wants to see (the I/O block on Overview / the mini window showing disk and network)
        void SyncWanted()
        {
            bool mainOv = Visible && WindowState != FormWindowState.Minimized && cur == 0;
            bool miniIo = mini != null && mini.Visible && mini.WantsIo;
            Sampler.I.IoWanted = (mainOv && Sh("io")) || miniIo;
        }

        void UpdateOverview(MemSnap m)
        {
            UpdateHeadline(m);
            if (Sh("now")) card.SetData(m);

            if (Sh("map"))
            {
                ulong t = m.Total;
                cups.SetItems(new CupItem[] {
                    new CupItem("In use", Fmt.Bytes(m.InUse), PctOf(m.InUse, t), FillOf(m.InUse, t), Theme.Main),
                    new CupItem("Modified", Fmt.Bytes(m.Modified), PctOf(m.Modified, t), FillOf(m.Modified, t), m.Modified > 2UL * 1073741824UL ? Theme.Warn : Theme.Main),
                    new CupItem("Standby (cache)", Fmt.Bytes(m.Standby), PctOf(m.Standby, t), FillOf(m.Standby, t), Theme.Main),
                    new CupItem("Free", Fmt.Bytes(m.Free), PctOf(m.Free, t), FillOf(m.Free, t), Theme.Main)
                });
            }
            if (Sh("vram"))
            {
                vram.Rank = Config.Cur.ShowVramTop;
                vram.SetData(m.VramUsed, m.VramTotal, Sampler.I.GpuTop(5), Config.Cur.ShowGpu);
                string vt = "VRAM|VRAM ranking · " + (m.VramOther >= 8UL << 20 ? "iGPU also uses " + Fmt.Bytes(m.VramOther) : "same-name apps merged");
                if (sVramSec.Title != vt) sVramSec.Title = vt;
            }

            HistPoint[] h = null;
            if (Sh("trend") || Sh("pf") || Sh("pw") || Sh("hw") || Sh("io")) h = Sampler.I.HistCopy();
            if (h != null)
            {
                int n = h.Length;
                DateTime[] tm = new DateTime[n];
                for (int i = 0; i < n; i++) tm[i] = h[i].Time;
                double span = n > 1 ? (tm[n - 1] - tm[0]).TotalSeconds : 0;
                chartA.WindowSec = chartB.WindowSec = chartC.WindowSec = Math.Max(60, Math.Min(900, span * 1.04));
                chartA.Times = tm; chartB.Times = tm; chartC.Times = tm;
                if (Sh("trend"))
                {
                    chartA.Items = new List<Series> {
                        new Series("Physical memory used", Theme.Main, Col2(h, delegate(HistPoint p) { return p.Used; }), "%", true, DashStyle.Solid, 2f),
                        new Series("Committed", Theme.Level(m.CommitLevel), Col2(h, delegate(HistPoint p) { return p.Commit; }), "%", false, DashStyle.Dash, 1.6f),
                        new Series("Standby (cache)", Theme.Dim, Col2(h, delegate(HistPoint p) { return p.Standby; }), "%", false, DashStyle.Dot, 1.6f)
                    };
                    chartA.Invalidate();
                }
                if (Sh("pf"))
                {
                    chartB.Items = new List<Series> { new Series("Hard faults", Theme.Main, Col2(h, delegate(HistPoint p) { return p.Hf; }), " pages/s", true, DashStyle.Solid, 1.6f) };
                    chartB.Invalidate();
                }
                if (Sh("pw"))
                {
                    // Power chart: moments with no reading are NaN (a gap, not drawn as 0); the whole-system line only has data while "on battery"
                    double[] pc = Col(h, delegate(HistPoint p) { return p.CpuW; }), pg = Col(h, delegate(HistPoint p) { return p.GpuW; }), ps = Col(h, delegate(HistPoint p) { return p.SysW; });
                    bool anySys = false; foreach (double v in ps) if (!double.IsNaN(v)) anySys = true;
                    List<Series> pw = new List<Series> {
                        new Series("CPU", Theme.Main, pc, " W", true, DashStyle.Solid, 1.8f),
                        new Series("GPU", Theme.Main, pg, " W", false, DashStyle.Dash, 1.6f)
                    };
                    if (anySys) pw.Add(new Series("System", Theme.Dim, ps, " W", false, DashStyle.Dot, 1.6f));
                    chartC.Items = pw;
                    string pt = "POWER|Power (W)" + (!(Config.Cur.ShowPower || Config.Cur.UseNvml) ? " · off in Settings" : (Power.SectionNote(m).Length > 0 ? " · " + Power.SectionNote(m) : (Power.Any(m) ? "" : " · reading…")));
                    if (sPowerSec.Title != pt) sPowerSec.Title = pt;
                    chartC.Invalidate();
                }
            }

            if (Sh("diag"))
            {
                if (tickN % 2 == 0) advice.SetItems(Advisor.Build(m, Sampler.I.Procs));
                CleanReport lr = Cleaner.Last;
                if (lr != null)
                    lblLast.Text = "Last cleanup " + lr.Time.ToString("HH:mm:ss") + " [" + lr.Source + "]  available " + Fmt.Bytes(lr.Before.Avail) + " → " + Fmt.Bytes(lr.After.Avail)
                        + " (" + Fmt.Signed(lr.AvailDelta) + "), took " + lr.TotalMs + "ms";
            }
            if (Sh("hw")) UpdateOvHw(m, h);
            if (Sh("top") && tickN % 2 == 0) UpdateOvTop(m);
            if (Sh("io")) UpdateOvIo(m, h);
            if (Sh("sys")) UpdateOvSys(m);
        }

        // ---- "More info" in the mini window's Panel (CPU / processes / I/O / system / trend sparkline) ----
        static string ShortName(string n) { return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n; }

        CardExtra BuildCardExtra(MemSnap m)
        {
            Config c = Config.Cur;
            CardExtra x = new CardExtra();
            if (c.MiniShowCpu && m.CpuUtil >= 0)
                x.CpuMain = "Usage " + Math.Round(m.CpuUtil).ToString("0") + "%" + (m.CpuFreqMHz > 0 ? " · " + GHz(m.CpuFreqMHz) : "");
            if (c.MiniShowTop)
            {
                List<TopItem> a, b;
                TopLists(Sampler.I.Procs, m.Total, 2, out a, out b);
                StringBuilder sa = new StringBuilder();
                foreach (TopItem t in a) { if (sa.Length > 0) sa.Append(" · "); sa.Append(ShortName(t.Name)).Append(t.Count > 1 ? "×" + t.Count : "").Append(' ').Append(t.Value); }
                x.TopMain = sa.ToString();
                StringBuilder sb = new StringBuilder();
                foreach (TopItem t in b) { if (sb.Length > 0) sb.Append(" · "); sb.Append(ShortName(t.Name)).Append(' ').Append(t.Value); }
                x.TopSub = sb.Length > 0 ? "CPU: " + sb : "";
            }
            if (c.MiniShowIo && m.DiskReadBps >= 0)
            {
                x.IoMain = "Disk read " + IoStats.Rate(m.DiskReadBps) + " · write " + IoStats.Rate(m.DiskWriteBps);
                x.IoSub = m.NetRecvBps >= 0 ? "Net ↓" + IoStats.Rate(m.NetRecvBps) + "  ↑" + IoStats.Rate(m.NetSentBps) : "";
            }
            if (c.MiniShowSys)
            {
                x.SysMain = "Processes " + m.Processes.ToString("N0") + " · Threads " + m.Threads.ToString("N0") + " · Handles " + m.Handles.ToString("N0");
                x.SysSub = "Uptime " + Uptime.Text(m.UptimeMs) + " · compressed " + Fmt.Bytes(m.Compressed);
            }
            if (c.MiniShowSpark)
            {
                HistPoint[] h = Sampler.I.HistTail(60);
                if (h.Length >= 2)
                {
                    x.SparkA = new double[h.Length]; x.SparkB = new double[h.Length]; bool anyCpu = false;
                    for (int i = 0; i < h.Length; i++) { x.SparkA[i] = h[i].Used; x.SparkB[i] = h[i].CpuUtil >= 0 ? h[i].CpuUtil : 0; if (h[i].CpuUtil >= 0) anyCpu = true; }
                    if (!anyCpu) x.SparkB = null;
                }
            }
            return x;
        }
        // Values from the history (no notion of "not read") → arrays for the charts
        static double[] Col2(HistPoint[] h, Func<HistPoint, double> f)
        {
            double[] r = new double[h.Length];
            for (int i = 0; i < h.Length; i++) r[i] = f(h[i]);
            return r;
        }
    }
}
