using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;

namespace Promus
{
    // 概览页:由若干"板块"组成,每个板块是一张独立卡片,可在右上角「板块」菜单 / 设置里显示或隐藏;
    // 按窗口宽度自动排成 1~4 列,放不下时出滚动条(排版见 OverviewBlocks.cs)。隐藏的板块不更新,也就不占 CPU。
    internal sealed partial class MainForm
    {
        BlockHost ovHost;
        HeadBar headBar;
        Panel ovPage, ovHolder;
        Section sHw, sTop, sIo, sSys, sNowSec, sAdvSec, sMapSec, sTrendSec, sPfSec;
        StatStrip stHw, stIo, stSys;
        LineChart chHw, chIo;
        TopProcPanel topPanel;
        // 详情页(原来的「清理」「性能」页):不单独占顶部的页签,从总览卡片右上角的「详情 ›」或顶部按钮进入。
        // 「显卡」页用得多,仍是顶部的页签(2026-11-26 用户要求加回来)
        static readonly int[] DetailPages = { 2, 5 };
        static bool IsDetail(int i) { return i == 2 || i == 5; }
        static string DetailTitle(int i) { return i == 2 ? "清理与自动策略" : "性能"; }
        static string DetailSub(int i)
        {
            return i == 2 ? "自选清理项目 · 上次清理的结果 · 自动策略 · Esc 返回总览"
                : "CPU · GPU · 风扇 · 每个核心的占用和频率 · Esc 返回总览";
        }

        // 所有板块的 id(顺序 = 默认排列顺序)与菜单里显示的名字
        // 默认顺序照用户自己排好的那一版(2026-11-26):两列时左列 POWER / HARDWARE / VRAM,右列 NOW / MEMORY MAP / SYSTEM
        public static readonly string[] OvIds = { "pw", "now", "hw", "map", "vram", "sys", "trend", "diag", "pf", "top", "io" };
        public static readonly string[] OvNames = {
            "POWER  功耗曲线", "NOW  当前状态", "HARDWARE  温度 · 功耗 · 风扇", "MEMORY MAP  内存构成", "VRAM  显存占用排行",
            "SYSTEM  系统概况", "TREND  占用 · 提交 · 备用曲线", "DIAGNOSIS  诊断与建议", "PAGING  换页曲线", "TOP  占用最大的进程", "I/O  磁盘与网络" };

        static bool Sh(string id) { return BlockHost.IsShown(id); }

        // ================= 概览页 =================
        Panel BuildOverview()
        {
            Panel page = new Panel(); page.BackColor = Theme.Bg; ovPage = page;
            ovHolder = new Panel(); ovHolder.Dock = DockStyle.Fill; ovHolder.BackColor = Theme.Bg; ovHolder.Padding = new Padding(S(16), S(10), S(16), S(12));
            ovHost = new BlockHost(); ovHost.Dock = DockStyle.Fill;
            ovHolder.Controls.Add(ovHost);
            page.Controls.Add(ovHolder);

            // 顶部:一句话结论 + 处理按钮 + 「编辑布局」(编辑时换成「添加板块」「完成」;看详情时换成「← 总览」)
            headBar = new HeadBar(); headBar.Dock = DockStyle.Top;
            page.Controls.Add(headBar);
            headBar.BtnEdit.Click += delegate { ovHost.BeginEdit(); };
            headBar.BtnDone.Click += delegate { ovHost.EndEdit(); };
            headBar.BtnAdd.Click += delegate { ovHost.ShowAddMenu(headBar.BtnAdd); };
            headBar.BtnBack.Click += delegate { SelectPage(0); };
            headBar.ActionClicked += OnHeadAction;
            ovHost.EditChanged += delegate { SyncHeadMode(); };
            tips.SetToolTip(headBar.BtnEdit, "拖动卡片换位置、拖右下角改大小、点 × 隐藏(平时长按任意卡片约半秒也能直接拖)");

            // —— 原有的七个板块 ——
            sNowSec = new Section(); sNowSec.Title = "NOW|当前状态";
            card = new CompactCard(); card.Order = Config.Cur.MiniOrder(); sNowSec.Controls.Add(card);
            sNowSec.Resize += delegate { card.SetBounds(S(2), S(30), sNowSec.Width - S(4), sNowSec.Height - S(33)); };

            sAdvSec = new Section(); sAdvSec.Title = "DIAGNOSIS|诊断与建议";
            advice = new AdviceBox();
            lblLast = Ui.L("尚未执行过清理", Theme.Small, Theme.Dim, Theme.Bg); lblLast.AutoSize = false; lblLast.AutoEllipsis = true;
            sAdvSec.Controls.Add(advice); sAdvSec.Controls.Add(lblLast);
            sAdvSec.Resize += delegate
            {
                lblLast.SetBounds(S(14), sAdvSec.Height - S(26), sAdvSec.Width - S(28), S(18));
                advice.SetBounds(S(14), S(34), sAdvSec.Width - S(28), sAdvSec.Height - S(34) - S(30));
            };

            sMapSec = new Section(); sMapSec.Title = "MEMORY MAP|液面 = 占物理内存比例";
            cups = new CupRow(); sMapSec.Controls.Add(cups);
            sMapSec.Resize += delegate { cups.SetBounds(S(6), S(30), sMapSec.Width - S(12), sMapSec.Height - S(34)); };

            Section sVram = new Section(); sVram.Title = "VRAM|显存占用排行 · 同名应用合并"; sVramSec = sVram;
            vram = new VramPanel(); sVram.Controls.Add(vram);
            sVram.Resize += delegate { vram.SetBounds(S(14), S(34), sVram.Width - S(28), sVram.Height - S(40)); };

            sTrendSec = new Section(); sTrendSec.Title = "TREND|占用 · 提交 · 备用(悬停查看数值)";
            chartA = new LineChart(); sTrendSec.Controls.Add(chartA);
            sTrendSec.Resize += delegate { chartA.SetBounds(S(8), S(30), sTrendSec.Width - S(16), sTrendSec.Height - S(36)); };

            sPfSec = new Section(); sPfSec.Title = "PAGING|硬错误(页/秒)";
            chartB = new LineChart(); chartB.FixedMax = 0; chartB.AxisUnit = ""; sPfSec.Controls.Add(chartB);
            sPfSec.Resize += delegate { chartB.SetBounds(S(8), S(30), sPfSec.Width - S(16), sPfSec.Height - S(36)); };

            Section sPw = new Section(); sPw.Title = "POWER|功耗(瓦)"; sPowerSec = sPw;
            chartC = new LineChart(); chartC.FixedMax = 0; chartC.AxisUnit = ""; sPw.Controls.Add(chartC);
            sPw.Resize += delegate { chartC.SetBounds(S(8), S(30), sPw.Width - S(16), sPw.Height - S(36)); };

            // —— 新增的四个板块 ——
            BuildOvHw(); BuildOvTop(); BuildOvIo(); BuildOvSys();

            // 卡片右上角的「详情 ›」:进入对应的详情页;「显卡页 ›」「全部进程 ›」切到对应的页签
            sHw.Link = "详情 ›"; sHw.LinkClicked += delegate { SelectPage(5); };
            sPw.Link = "详情 ›"; sPw.LinkClicked += delegate { SelectPage(5); };
            sVram.Link = "显卡页 ›"; sVram.LinkClicked += delegate { SelectPage(4); };
            sTop.Link = "全部进程 ›"; sTop.LinkClicked += delegate { SelectPage(1); };
            sAdvSec.Link = "清理选项 ›"; sAdvSec.LinkClicked += delegate { SelectPage(2); };

            //                          id       名字            最小 默认高 列底可拉长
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

        // 把详情页(清理 / 性能)放进总览这一页里,把「规则」放进设置页(构造函数里所有页建好之后调用)
        void AttachDetails()
        {
            foreach (int i in DetailPages) { pages[i].Dock = DockStyle.Fill; pages[i].Visible = false; ovPage.Controls.Add(pages[i]); }
            headBar.SendToBack();                    // 停靠顺序:顶边的条要排在最后,才会先占住顶部
            pages[3].Dock = DockStyle.Fill; pages[3].Visible = false; setPage.Controls.Add(pages[3]);
            setTabBar.SendToBack();
        }

        void SyncHeadMode()
        {
            if (headBar == null) return;
            if (IsDetail(cur)) { headBar.SetDetail(DetailTitle(cur), DetailSub(cur)); headBar.SetMode(HeadBar.Mode.Detail); }
            else headBar.SetMode(ovHost.EditMode ? HeadBar.Mode.Edit : HeadBar.Mode.Normal);
        }

        // 结论条上的按钮
        void OnHeadAction(string kind)
        {
            switch (kind)
            {
                case "clean": DoSmartClean(); break;
                case "proc-commit": SortProcBy(4); SelectPage(1); break;      // 按"提交"排
                case "proc-leak": SortProcBy(5); SelectPage(1); break;        // 按"泄漏斜率"排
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
            // 结论是"一切正常",但诊断里还有长期存在的注意项(比如驱动占的内核内存偏高):在第二行提一句,免得和诊断卡片对不上
            if (h.Level == 0 && Sh("diag") && advice != null && advice.Items != null)
            {
                int n = 0; foreach (Advice a in advice.Items) if (a.Level >= 1) n++;
                if (n > 0) h.Sub += "  ·  诊断里有 " + n + " 条要注意";
            }
            headBar.SetInfo(h);
        }

        // ---- HARDWARE ----
        void BuildOvHw()
        {
            Section s = new Section(); s.Title = "HARDWARE|温度 · 功耗 · 频率 · 风扇"; sHw = s;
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
            l.Add(new StatItem("CPU 温度", m.CpuTempC >= 0 ? Deg(m.CpuTempC) : "—", m.CpuTempC >= 0 ? Thermal.CpuLevel(m.CpuTempC) : 0));
            l.Add(new StatItem("GPU 温度", m.GpuTempC > 0 ? m.GpuTempC + "°C" : "—", m.GpuTempC > 0 ? Thermal.GpuLevel(m.GpuTempC, m.GpuTempSlowC) : 0));
            l.Add(new StatItem("CPU 功耗", m.CpuW >= 0 ? Math.Round(m.CpuW).ToString("0") + " W" : "—", 0));
            l.Add(new StatItem("GPU 功耗", m.GpuPowerW >= 0 ? m.GpuPowerW + " W" : "—", 0));
            l.Add(new StatItem("CPU 频率", m.CpuFreqMHz > 0 ? GHz(m.CpuFreqMHz) : "—", 0));
            l.Add(new StatItem("GPU 频率", m.GpuClockMHz > 0 ? m.GpuClockMHz + " MHz" : "—", 0));
            string need = m.FanStatus.Contains("管理员") ? "需管理员" : "—";
            l.Add(new StatItem("CPU 风扇", m.Fan1Rpm >= 0 ? m.Fan1Rpm + " rpm" : need, 0));
            l.Add(new StatItem("GPU 风扇", m.Fan2Rpm >= 0 ? m.Fan2Rpm + " rpm" : need, 0));
            stHw.SetItems(l, 4);
            List<Series> it = new List<Series>();
            it.Add(new Series("CPU 温度", Theme.Main, Col(h, delegate(HistPoint p) { return p.CpuTemp; }), "°C", true, DashStyle.Solid, 1.8f));
            it.Add(new Series("GPU 温度", Theme.Main, Col(h, delegate(HistPoint p) { return p.GpuTemp; }), "°C", false, DashStyle.Dash, 1.6f));
            SetChart(chHw, h, it, 110, "°");
            string t = "HARDWARE|温度 · 功耗 · 频率 · 风扇" + (!Config.Cur.ShowThermal && !Config.Cur.UseNvml ? " · 温度读取已在设置里关闭" : "");
            if (sHw.Title != t) sHw.Title = t;
        }

        // ---- TOP ----
        void BuildOvTop()
        {
            Section s = new Section(); s.Title = "TOP|占用最大的进程 · 同名合并"; sTop = s;
            topPanel = new TopProcPanel(); s.Controls.Add(topPanel);
            s.Resize += delegate { topPanel.SetBounds(S(14), S(34), s.Width - S(28), s.Height - S(40)); };
        }

        // 把进程按名字合并后取前 n 名:内存按工作集、CPU 按占整颗 CPU 的百分比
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
                if (byCpu[i].Value[1] < 0.3) break;                 // 占整颗 CPU 不到 0.3% 的不列
                TopItem t = new TopItem(); t.Name = byCpu[i].Key; t.Count = (int)byCpu[i].Value[2]; t.Value = byCpu[i].Value[1].ToString("0.0") + "%";
                t.Frac = Math.Min(1.0, byCpu[i].Value[1] * Sys.Cores / 100.0);        // 小杯 = 相当于几个满核(封顶 1)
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
            Section s = new Section(); s.Title = "I/O|磁盘与网络"; sIo = s;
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
            l.Add(new StatItem("磁盘读取", IoStats.Rate(m.DiskReadBps), 0));
            l.Add(new StatItem("磁盘写入", IoStats.Rate(m.DiskWriteBps), 0));
            l.Add(new StatItem("磁盘繁忙", m.DiskBusyPct >= 0 ? Math.Round(m.DiskBusyPct).ToString("0") + "%" : "—", m.DiskBusyPct >= 95 ? 2 : 0));
            l.Add(new StatItem("网络下载", IoStats.Rate(m.NetRecvBps), 0));
            l.Add(new StatItem("网络上传", IoStats.Rate(m.NetSentBps), 0));
            string nn = m.NetName ?? ""; if (nn.Length > 22) nn = nn.Substring(0, 22) + "…";
            l.Add(new StatItem("最忙的网卡", nn.Length > 0 ? nn : "—", 0));
            stIo.SetItems(l, 3);
            List<Series> it = new List<Series>();
            it.Add(new Series("磁盘(读+写)", Theme.Main, Col(h, delegate(HistPoint p) { return p.DiskMBs; }), " MB/s", true, DashStyle.Solid, 1.8f));
            it.Add(new Series("网络(收+发)", Theme.Main, Col(h, delegate(HistPoint p) { return p.NetMBs; }), " MB/s", false, DashStyle.Dash, 1.6f));
            SetChart(chIo, h, it, 0, "");
            string t = "I/O|磁盘与网络" + (!on ? " · 已在设置里关闭" : "");
            if (sIo.Title != t) sIo.Title = t;
        }

        // ---- SYSTEM ----
        void BuildOvSys()
        {
            Section s = new Section(); s.Title = "SYSTEM|系统概况"; sSys = s;
            stSys = new StatStrip(); s.Controls.Add(stSys);
            s.Resize += delegate { stSys.SetBounds(S(14), S(36), s.Width - S(28), Math.Max(S(40), s.Height - S(42))); };
        }

        void UpdateOvSys(MemSnap m)
        {
            List<StatItem> l = new List<StatItem>();
            l.Add(new StatItem("开机时长", Uptime.Text(m.UptimeMs), 0));
            l.Add(new StatItem("进程", m.Processes.ToString("N0"), 0));
            l.Add(new StatItem("线程", m.Threads.ToString("N0"), 0));
            l.Add(new StatItem("句柄", m.Handles.ToString("N0"), m.Handles >= 2000000 ? 2 : 0));
            l.Add(new StatItem("已提交 / 上限", Fmt.Bytes(m.CommitTotal) + " / " + Fmt.Bytes(m.CommitLimit), m.CommitLevel >= 2 ? m.CommitLevel : 0));
            l.Add(new StatItem("压缩存储", Fmt.Bytes(m.Compressed), 0));
            l.Add(new StatItem("系统缓存", Fmt.Bytes(m.SystemCache), 0));
            l.Add(new StatItem("页面文件使用", m.PagefileUsedPct >= 0 ? m.PagefileUsedPct.ToString("0") + "%" : "—", 0));
            l.Add(new StatItem("内核分页池", Fmt.Bytes(m.KernelPaged), m.KernelPaged >= 4UL * 1073741824UL ? 2 : 0));
            l.Add(new StatItem("内核非分页池", Fmt.Bytes(m.KernelNonpaged), m.KernelNonpaged >= 2UL * 1073741824UL ? 2 : 0));
            string pw = !m.BatKnown ? "—" : (!m.BatPresent ? "没有电池" : (m.AcOnline ? "接电源" : "用电池"));
            l.Add(new StatItem("电源", pw, !m.AcOnline && m.BatKnown && m.BatPresent && m.BatPct >= 0 && m.BatPct < 20 ? 2 : 0));
            l.Add(new StatItem("电池", m.BatKnown && m.BatPresent && m.BatPct >= 0 ? m.BatPct + "%" + (m.BatCharging ? " · 充电" : (m.BatDischarging ? " · 放电" : "")) : "—", 0));
            stSys.SetItems(l, 4);
        }

        static string PctOf(ulong v, ulong total) { return total == 0 ? "" : (100.0 * v / total).ToString("0.0") + "%"; }
        static double FillOf(ulong v, ulong total) { return total == 0 ? 0 : (double)v / total; }

        // 哪些"按需读取"的数据现在有人要看(概览里的 I/O 板块 / 悬浮窗要显示磁盘网络)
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
                    new CupItem("进程使用", Fmt.Bytes(m.InUse), PctOf(m.InUse, t), FillOf(m.InUse, t), Theme.Main),
                    new CupItem("修改页", Fmt.Bytes(m.Modified), PctOf(m.Modified, t), FillOf(m.Modified, t), m.Modified > 2UL * 1073741824UL ? Theme.Warn : Theme.Main),
                    new CupItem("备用(缓存)", Fmt.Bytes(m.Standby), PctOf(m.Standby, t), FillOf(m.Standby, t), Theme.Main),
                    new CupItem("空闲", Fmt.Bytes(m.Free), PctOf(m.Free, t), FillOf(m.Free, t), Theme.Main)
                });
            }
            if (Sh("vram"))
            {
                vram.Rank = Config.Cur.ShowVramTop;
                vram.SetData(m.VramUsed, m.VramTotal, Sampler.I.GpuTop(5), Config.Cur.ShowGpu);
                string vt = "VRAM|显存占用排行 · " + (m.VramOther >= 8UL << 20 ? "核显另占 " + Fmt.Bytes(m.VramOther) : "同名应用合并");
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
                        new Series("物理内存占用", Theme.Main, Col2(h, delegate(HistPoint p) { return p.Used; }), "%", true, DashStyle.Solid, 2f),
                        new Series("已提交", Theme.Level(m.CommitLevel), Col2(h, delegate(HistPoint p) { return p.Commit; }), "%", false, DashStyle.Dash, 1.6f),
                        new Series("备用(缓存)", Theme.Dim, Col2(h, delegate(HistPoint p) { return p.Standby; }), "%", false, DashStyle.Dot, 1.6f)
                    };
                    chartA.Invalidate();
                }
                if (Sh("pf"))
                {
                    chartB.Items = new List<Series> { new Series("硬错误", Theme.Main, Col2(h, delegate(HistPoint p) { return p.Hf; }), " 页/秒", true, DashStyle.Solid, 1.6f) };
                    chartB.Invalidate();
                }
                if (Sh("pw"))
                {
                    // 功耗曲线:没读到的时刻是 NaN(断开,不画成 0);整机一条只有"用电池"时才有数据
                    double[] pc = Col(h, delegate(HistPoint p) { return p.CpuW; }), pg = Col(h, delegate(HistPoint p) { return p.GpuW; }), ps = Col(h, delegate(HistPoint p) { return p.SysW; });
                    bool anySys = false; foreach (double v in ps) if (!double.IsNaN(v)) anySys = true;
                    List<Series> pw = new List<Series> {
                        new Series("CPU", Theme.Main, pc, " W", true, DashStyle.Solid, 1.8f),
                        new Series("GPU", Theme.Main, pg, " W", false, DashStyle.Dash, 1.6f)
                    };
                    if (anySys) pw.Add(new Series("整机", Theme.Dim, ps, " W", false, DashStyle.Dot, 1.6f));
                    chartC.Items = pw;
                    string pt = "POWER|功耗(瓦)" + (!(Config.Cur.ShowPower || Config.Cur.UseNvml) ? " · 已在设置里关闭" : (Power.SectionNote(m).Length > 0 ? " · " + Power.SectionNote(m) : (Power.Any(m) ? "" : " · 读取中…")));
                    if (sPowerSec.Title != pt) sPowerSec.Title = pt;
                    chartC.Invalidate();
                }
            }

            if (Sh("diag"))
            {
                if (tickN % 2 == 0) advice.SetItems(Advisor.Build(m, Sampler.I.Procs));
                CleanReport lr = Cleaner.Last;
                if (lr != null)
                    lblLast.Text = "上次清理 " + lr.Time.ToString("HH:mm:ss") + " [" + lr.Source + "]  可用 " + Fmt.Bytes(lr.Before.Avail) + " → " + Fmt.Bytes(lr.After.Avail)
                        + "(" + Fmt.Signed(lr.AvailDelta) + "),耗时 " + lr.TotalMs + "ms";
            }
            if (Sh("hw")) UpdateOvHw(m, h);
            if (Sh("top") && tickN % 2 == 0) UpdateOvTop(m);
            if (Sh("io")) UpdateOvIo(m, h);
            if (Sh("sys")) UpdateOvSys(m);
        }

        // ---- 悬浮窗大面板里的"更多信息"(CPU / 进程 / I/O / 系统 / 趋势小图)----
        static string ShortName(string n) { return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n; }

        CardExtra BuildCardExtra(MemSnap m)
        {
            Config c = Config.Cur;
            CardExtra x = new CardExtra();
            if (c.MiniShowCpu && m.CpuUtil >= 0)
                x.CpuMain = "占用 " + Math.Round(m.CpuUtil).ToString("0") + "%" + (m.CpuFreqMHz > 0 ? " · " + GHz(m.CpuFreqMHz) : "");
            if (c.MiniShowTop)
            {
                List<TopItem> a, b;
                TopLists(Sampler.I.Procs, m.Total, 2, out a, out b);
                StringBuilder sa = new StringBuilder();
                foreach (TopItem t in a) { if (sa.Length > 0) sa.Append(" · "); sa.Append(ShortName(t.Name)).Append(t.Count > 1 ? "×" + t.Count : "").Append(' ').Append(t.Value); }
                x.TopMain = sa.ToString();
                StringBuilder sb = new StringBuilder();
                foreach (TopItem t in b) { if (sb.Length > 0) sb.Append(" · "); sb.Append(ShortName(t.Name)).Append(' ').Append(t.Value); }
                x.TopSub = sb.Length > 0 ? "CPU:" + sb : "";
            }
            if (c.MiniShowIo && m.DiskReadBps >= 0)
            {
                x.IoMain = "磁盘 读 " + IoStats.Rate(m.DiskReadBps) + " · 写 " + IoStats.Rate(m.DiskWriteBps);
                x.IoSub = m.NetRecvBps >= 0 ? "网络 ↓" + IoStats.Rate(m.NetRecvBps) + "  ↑" + IoStats.Rate(m.NetSentBps) : "";
            }
            if (c.MiniShowSys)
            {
                x.SysMain = "进程 " + m.Processes.ToString("N0") + " · 线程 " + m.Threads.ToString("N0") + " · 句柄 " + m.Handles.ToString("N0");
                x.SysSub = "开机 " + Uptime.Text(m.UptimeMs) + " · 压缩 " + Fmt.Bytes(m.Compressed);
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
        // 历史里的值(没有"没读到"的概念)→ 曲线用的数组
        static double[] Col2(HistPoint[] h, Func<HistPoint, double> f)
        {
            double[] r = new double[h.Length];
            for (int i = 0; i < h.Length; i++) r[i] = f(h[i]);
            return r;
        }
    }
}
