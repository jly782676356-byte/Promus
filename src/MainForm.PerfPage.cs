using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Promus
{
    // 「性能」页:仿任务管理器的"性能"标签 —— 左边设备卡片(CPU / GPU / 风扇),右边是所选设备的大图 + 数值 + (CPU)逐核心方格。
    internal sealed partial class MainForm
    {
        PerfTile tileCpu, tileGpu, tileFan;
        int perfSel;                                   // 0 CPU  1 GPU  2 风扇
        Section secCpu, secGpu, secFan;
        Segmented segCpuMet, segGpuMet;
        LineChart chCpu, chGpu, chFan;
        StatStrip stCpu, stGpu, stFan;
        CoreGrid cgrid;
        Label lblCoreHead, lblCoreNote, lblGpuNote, lblFanNote;
        MemSnap perfSnap;
        string cpuName = "", cpuBaseGHz = "";
        int[][] coreGroups;

        const string CoreNote = "温度:Windows 只给整颗芯片一个温度(ACPI 热区),没有逐核心的温度读数,所以这里不显示每个核心的温度,也不拿占用或功耗去估一个。"
            + "每格 = 一个物理核心(含其超线程):液面高度 = 占用,左下 = 实际频率,右下 = 该核心的功耗(RAPL)。";
        static readonly string[] CpuMetrics = { "占用", "温度", "功耗", "频率" };
        static readonly string[] GpuMetrics = { "占用", "温度", "功耗", "频率", "显存" };

        static void ReadCpuIdentity(out string name, out string baseGHz)
        {
            name = "CPU"; baseGHz = "";
            if (Demo.On) { Demo.CpuIdentity(out name, out baseGHz); return; }     // 演示模式:不显示这台机器真实的 CPU 型号
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    if (k == null) return;
                    string n = k.GetValue("ProcessorNameString") as string;
                    if (!string.IsNullOrEmpty(n)) name = n.Trim();
                    object mhz = k.GetValue("~MHz");
                    if (mhz is int) baseGHz = ((int)mhz / 1000.0).ToString("0.0") + " GHz";
                }
            }
            catch { }
        }

        Panel BuildPerfPage()
        {
            ReadCpuIdentity(out cpuName, out cpuBaseGHz);
            coreGroups = CpuTopo.Groups();

            Panel page = new Panel(); page.BackColor = Theme.Bg;
            TableLayoutPanel tl = new TableLayoutPanel();
            tl.Dock = DockStyle.Fill; tl.ColumnCount = 2; tl.RowCount = 1; tl.BackColor = Theme.Bg;
            tl.Padding = new Padding(S(16), S(10), S(16), S(12));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(262)));
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            page.Controls.Add(tl);

            // 左:设备卡片
            Panel rail = new Panel(); rail.Dock = DockStyle.Fill; rail.BackColor = Theme.Bg; rail.Margin = new Padding(0, 0, S(12), 0);
            tileCpu = new PerfTile("CPU"); tileGpu = new PerfTile("GPU"); tileFan = new PerfTile("FAN|风扇");
            PerfTile[] tiles = { tileCpu, tileGpu, tileFan };
            for (int i = 0; i < tiles.Length; i++)
            {
                int idx = i;
                rail.Controls.Add(tiles[i]);
                tiles[i].Picked += delegate { SelectPerf(idx); };
            }
            rail.Resize += delegate
            {
                int h = S(112), gap = S(10);
                for (int i = 0; i < tiles.Length; i++) tiles[i].SetBounds(0, i * (h + gap), rail.Width, h);
            };
            tl.Controls.Add(rail, 0, 0);

            // 右:三个详情面板,同一时间只显示一个
            Panel host = new Panel(); host.Dock = DockStyle.Fill; host.BackColor = Theme.Bg; host.Margin = new Padding(0);
            tl.Controls.Add(host, 1, 0);
            secCpu = BuildPerfCpu(); secGpu = BuildPerfGpu(); secFan = BuildPerfFan();
            host.Controls.Add(secCpu); host.Controls.Add(secGpu); host.Controls.Add(secFan);
            SelectPerf(0);
            return page;
        }

        static Label PerfLabel(Control parent, Font f, Color c)
        {
            Label l = Ui.L("", f, c, parent.BackColor);
            l.AutoSize = false; parent.Controls.Add(l);
            return l;
        }

        // ---- CPU ----
        Section BuildPerfCpu()
        {
            Section s = new Section(); s.Dock = DockStyle.Fill; s.Title = "CPU|" + cpuName + (cpuBaseGHz.Length > 0 ? " · 基础 " + cpuBaseGHz : "");
            segCpuMet = new Segmented(CpuMetrics, 16); s.Controls.Add(segCpuMet);
            segCpuMet.SelectedChanged += delegate { perfSnap = null; UpdatePerfPage(true); };
            chCpu = new LineChart(); s.Controls.Add(chCpu);
            stCpu = new StatStrip(); s.Controls.Add(stCpu);
            lblCoreHead = PerfLabel(s, Theme.Bold, Theme.Main);
            cgrid = new CoreGrid(); s.Controls.Add(cgrid);
            lblCoreNote = PerfLabel(s, Theme.Small, Theme.Dim);
            lblCoreNote.Text = CoreNote;
            s.Resize += delegate { LayoutPerfCpu(); };
            return s;
        }

        void LayoutPerfCpu()
        {
            if (secCpu == null) return;
            int W = secCpu.Width, H = secCpu.Height;
            segCpuMet.Location = new Point(S(14), S(36));
            int y = S(76);
            int kvH = stCpu.RowH * 2;
            int n = Math.Max(cgrid.Count, 16);
            int gridRows = n > 16 ? 8 : 4;
            int noteH = Math.Max(S(36), lblCoreNote.GetPreferredSize(new Size(Math.Max(1, W - S(28)), 0)).Height + S(2));
            // 矮窗口(最小 1040×760):先把核心方格从 50 压到最少 40,图保住 110;原来图固定最少 110,底下的说明被挤出卡片
            int fixedH = y + S(8) + kvH + S(8) + S(22) + S(8) + noteH + S(10), gapsH = (gridRows - 1) * S(6), cell = S(50);
            if (H - fixedH - gapsH - gridRows * cell < S(110)) cell = Math.Max(S(40), (H - fixedH - gapsH - S(110)) / gridRows);
            int gridH = gridRows * cell + gapsH;
            int chartH = Math.Max(S(80), H - fixedH - gridH);
            chCpu.SetBounds(S(8), y, W - S(16), chartH); y += chartH + S(8);
            stCpu.SetBounds(S(14), y, W - S(28), kvH); y += kvH + S(8);
            lblCoreHead.SetBounds(S(14), y, W - S(28), S(20)); y += S(22);
            cgrid.SetBounds(S(14), y, W - S(28), gridH); y += gridH + S(8);
            lblCoreNote.SetBounds(S(14), y, W - S(28), noteH);
        }

        // ---- GPU ----
        Section BuildPerfGpu()
        {
            Section s = new Section(); s.Dock = DockStyle.Fill; s.Title = "GPU|显卡";
            segGpuMet = new Segmented(GpuMetrics, 16); s.Controls.Add(segGpuMet);
            segGpuMet.SelectedChanged += delegate { perfSnap = null; UpdatePerfPage(true); };
            chGpu = new LineChart(); s.Controls.Add(chGpu);
            stGpu = new StatStrip(); s.Controls.Add(stGpu);
            lblGpuNote = PerfLabel(s, Theme.Small, Theme.Dim);
            s.Resize += delegate
            {
                int W = s.Width, H = s.Height;
                segGpuMet.Location = new Point(S(14), S(36));
                int y = S(76), kvH = stGpu.RowH * 2, noteH = S(52);
                int chartH = Math.Max(S(120), H - y - S(8) - kvH - S(8) - noteH - S(10));
                chGpu.SetBounds(S(8), y, W - S(16), chartH); y += chartH + S(8);
                stGpu.SetBounds(S(14), y, W - S(28), kvH); y += kvH + S(8);
                lblGpuNote.SetBounds(S(14), y, W - S(28), noteH);
            };
            return s;
        }

        // ---- 风扇 ----
        Section BuildPerfFan()
        {
            Section s = new Section(); s.Dock = DockStyle.Fill; s.Title = "FAN|风扇转速";
            chFan = new LineChart(); s.Controls.Add(chFan);
            stFan = new StatStrip(); s.Controls.Add(stFan);
            lblFanNote = PerfLabel(s, Theme.Small, Theme.Dim);
            s.Resize += delegate
            {
                int W = s.Width, H = s.Height;
                int y = S(40), kvH = stFan.RowH * 2, noteH = S(86);
                int chartH = Math.Max(S(120), H - y - S(8) - kvH - S(8) - noteH - S(10));
                chFan.SetBounds(S(8), y, W - S(16), chartH); y += chartH + S(8);
                stFan.SetBounds(S(14), y, W - S(28), kvH); y += kvH + S(8);
                lblFanNote.SetBounds(S(14), y, W - S(28), noteH);
            };
            return s;
        }

        void SelectPerf(int i)
        {
            perfSel = i;
            tileCpu.Selected = i == 0; tileGpu.Selected = i == 1; tileFan.Selected = i == 2;
            secCpu.Visible = i == 0; secGpu.Visible = i == 1; secFan.Visible = i == 2;
            perfSnap = null;
            UpdatePerfPage(true);
        }

        // ---- 数据 ----
        static double[] Col(HistPoint[] h, Func<HistPoint, double> f)
        {
            double[] r = new double[h.Length];
            for (int i = 0; i < h.Length; i++) { double v = f(h[i]); r[i] = v < 0 ? double.NaN : v; }
            return r;
        }

        static string Deg(double c) { return Math.Round(c).ToString("0") + "°C"; }
        static string GHz(double mhz) { return mhz >= 1000 ? (mhz / 1000.0).ToString("0.0") + " GHz" : Math.Round(mhz).ToString("0") + " MHz"; }

        void UpdatePerfPage(bool force)
        {
            if (tileCpu == null) return;
            MemSnap m = Sampler.I.Latest;
            if (m == null) return;
            if (!force && ReferenceEquals(m, perfSnap)) return;
            perfSnap = m;
            HistPoint[] h = Sampler.I.HistCopy();
            UpdatePerfTiles(m, h);
            switch (perfSel)
            {
                case 0: UpdatePerfCpu(m, h); break;
                case 1: UpdatePerfGpu(m, h); break;
                default: UpdatePerfFan(m, h); break;
            }
        }

        void UpdatePerfTiles(MemSnap m, HistPoint[] h)
        {
            string c1 = m.CpuUtil >= 0 ? Math.Round(m.CpuUtil).ToString("0") + "%" : "—";
            if (m.CpuTempC >= 0) c1 += " · " + Deg(m.CpuTempC);
            string c2 = (m.CpuFreqMHz > 0 ? GHz(m.CpuFreqMHz) : "") + (m.CpuW >= 0 ? (m.CpuFreqMHz > 0 ? " · " : "") + Math.Round(m.CpuW).ToString("0") + " W" : "");
            tileCpu.SetData(c1, c2, Col(h, delegate(HistPoint p) { return p.CpuUtil; }), 100, m.CpuTempC >= 0 ? Thermal.CpuLevel(m.CpuTempC) : 0);

            string g1 = m.GpuUtil >= 0 ? m.GpuUtil + "%" : "—";
            if (m.GpuTempC > 0) g1 += " · " + m.GpuTempC + "°C";
            string g2 = (m.GpuPowerW >= 0 ? m.GpuPowerW + " W" : "") + (m.GpuClockMHz > 0 ? (m.GpuPowerW >= 0 ? " · " : "") + m.GpuClockMHz + " MHz" : "");
            tileGpu.SetData(g1, g2, Col(h, delegate(HistPoint p) { return p.GpuUtil; }), 100, m.GpuTempC > 0 ? Thermal.GpuLevel(m.GpuTempC, m.GpuTempSlowC) : 0);

            string t1, t2;
            int lv; Thermal.RowText(m, out t1, out t2, out lv);
            StringBuilder fs = new StringBuilder();
            int[] f = { m.Fan1Rpm, m.Fan2Rpm, m.Fan3Rpm };
            foreach (int r in f) if (r >= 0) { if (fs.Length > 0) fs.Append(" / "); fs.Append(r); }
            string fm = fs.Length > 0 ? fs + " rpm" : "—";
            string fsub = fs.Length > 0 ? "CPU / GPU 风扇" : (m.FanStatus.Length > 0 ? (m.FanStatus.Contains("管理员") ? "需要管理员权限" : (m.FanStatus.Contains("关闭") ? "已在设置里关闭" : (m.FanStatus.StartsWith("仅支持 ASUS") ? "仅支持 ASUS 主板" : "读不到"))) : "读取中…");
            tileFan.SetData(fm, fsub, Col(h, delegate(HistPoint p) { return p.Fan1; }), 0, 0);
        }

        void SetChart(LineChart c, HistPoint[] h, List<Series> items, double fixedMax, string axis)
        {
            int n = h.Length;
            DateTime[] tm = new DateTime[n];
            for (int i = 0; i < n; i++) tm[i] = h[i].Time;
            double span = n > 1 ? (tm[n - 1] - tm[0]).TotalSeconds : 0;
            c.Times = tm; c.WindowSec = Math.Max(60, Math.Min(900, span * 1.04));
            c.FixedMax = fixedMax; c.AxisUnit = axis; c.Items = items;
            c.Invalidate();
        }

        void UpdatePerfCpu(MemSnap m, HistPoint[] h)
        {
            Config cfg = Config.Cur;
            // 图
            List<Series> it = new List<Series>();
            double fixedMax = 0; string axis = "";
            switch (segCpuMet.SelectedIndex)
            {
                case 0: it.Add(new Series("CPU 占用", Theme.Main, Col(h, delegate(HistPoint p) { return p.CpuUtil; }), "%", true, DashStyle.Solid, 1.8f)); fixedMax = 100; axis = "%"; break;
                case 1: it.Add(new Series("CPU 温度", Theme.Main, Col(h, delegate(HistPoint p) { return p.CpuTemp; }), "°C", true, DashStyle.Solid, 1.8f)); fixedMax = 110; axis = "°"; break;
                case 2: it.Add(new Series("封装功耗", Theme.Main, Col(h, delegate(HistPoint p) { return p.CpuW; }), " W", true, DashStyle.Solid, 1.8f)); break;
                default: it.Add(new Series("平均频率", Theme.Main, Col(h, delegate(HistPoint p) { return p.CpuFreq; }), " MHz", true, DashStyle.Solid, 1.8f)); break;
            }
            SetChart(chCpu, h, it, fixedMax, axis);

            // 逐核心
            List<CoreGrid.Cell> cells = new List<CoreGrid.Cell>();
            int busy = -1; double busyU = -1;
            if (m.LogicalUtil != null && m.LogicalFreq != null)
            {
                double[] cu, cf;
                Cores.Merge(m.LogicalUtil, m.LogicalFreq, coreGroups, out cu, out cf);
                double[] cw = m.CorePowerW;
                for (int i = 0; i < cu.Length; i++)
                {
                    CoreGrid.Cell c = new CoreGrid.Cell();
                    c.Title = (coreGroups != null ? "核心 " : "线程 ") + i; c.Util = cu[i]; c.Freq = GHz(cf[i]);
                    c.Power = cw != null && i < cw.Length && cw[i] >= 0 ? cw[i].ToString("0.0") + " W" : "";
                    cells.Add(c);
                    if (cu[i] > busyU) { busyU = cu[i]; busy = i; }
                }
            }
            int oldCount = cgrid.Count;
            cgrid.SetCells(cells, cells.Count > 16 ? 8 : 4);
            if (cgrid.Count != oldCount) LayoutPerfCpu();
            int threads = m.LogicalUtil != null ? m.LogicalUtil.Length : Environment.ProcessorCount;
            lblCoreHead.Text = "逐核心 · " + (coreGroups != null ? "物理核心 " + coreGroups.Length + " 个,逻辑处理器 " + threads + " 个" : "逻辑处理器 " + threads + " 个");
            lblCoreNote.ForeColor = Theme.Dim;
            lblCoreNote.Text = cfg.ShowThermal ? CoreNote : "「CPU 温度 · 占用 · 频率」已在设置 → 监看与刷新里关闭,所以这里没有数据。";

            // 数值
            List<StatItem> l = new List<StatItem>();
            l.Add(new StatItem("占用", m.CpuUtil >= 0 ? Math.Round(m.CpuUtil).ToString("0") + "%" : "—", 0));
            l.Add(new StatItem("平均频率", m.CpuFreqMHz > 0 ? GHz(m.CpuFreqMHz) : "—", 0));
            l.Add(new StatItem("温度(热区最高)", m.CpuTempC >= 0 ? Deg(m.CpuTempC) : "—", m.CpuTempC >= 0 ? Thermal.CpuLevel(m.CpuTempC) : 0));
            l.Add(new StatItem("封装功耗", m.CpuW >= 0 ? Math.Round(m.CpuW).ToString("0") + " W" : "—", 0));
            l.Add(new StatItem("核心 / 非核心功耗", m.CpuW >= 0 && m.CpuCoreW >= 0 ? Math.Round(m.CpuCoreW).ToString("0") + " / " + Math.Round(m.CpuW - m.CpuCoreW).ToString("0") + " W" : "—", 0));
            l.Add(new StatItem("最忙的核心", busy >= 0 ? (coreGroups != null ? "核心 " : "线程 ") + busy + " · " + Math.Round(busyU).ToString("0") + "%" : "—", 0));
            l.Add(new StatItem("进程", m.Processes.ToString("N0"), 0));
            l.Add(new StatItem("线程", m.Threads.ToString("N0"), 0));
            l.Add(new StatItem("句柄", m.Handles.ToString("N0"), 0));
            l.Add(new StatItem("基础频率", cpuBaseGHz.Length > 0 ? cpuBaseGHz : "—", 0));
            l.Add(new StatItem("核心 / 线程", coreGroups != null ? coreGroups.Length + " / " + threads : "— / " + threads, 0));
            string zones = "—";
            if (m.ZoneTempC != null && m.ZoneTempC.Length > 0)
            {
                StringBuilder zs = new StringBuilder();
                foreach (double z in m.ZoneTempC) { if (zs.Length > 0) zs.Append(" / "); zs.Append(Math.Round(z).ToString("0")); }
                zones = zs + "°C";
            }
            l.Add(new StatItem("热区(" + (m.ZoneTempC == null ? 0 : m.ZoneTempC.Length) + " 个)", zones, 0));
            stCpu.SetItems(l, 6);
        }

        void UpdatePerfGpu(MemSnap m, HistPoint[] h)
        {
            Config cfg = Config.Cur;
            secGpu.Title = "GPU|" + (m.GpuName.Length > 0 ? m.GpuName : "显卡");
            List<Series> it = new List<Series>();
            double fixedMax = 0; string axis = "";
            switch (segGpuMet.SelectedIndex)
            {
                case 0: it.Add(new Series("GPU 占用", Theme.Main, Col(h, delegate(HistPoint p) { return p.GpuUtil; }), "%", true, DashStyle.Solid, 1.8f)); fixedMax = 100; axis = "%"; break;
                case 1: it.Add(new Series("GPU 温度", Theme.Main, Col(h, delegate(HistPoint p) { return p.GpuTemp; }), "°C", true, DashStyle.Solid, 1.8f)); fixedMax = 110; axis = "°"; break;
                case 2: it.Add(new Series("GPU 功耗", Theme.Main, Col(h, delegate(HistPoint p) { return p.GpuW; }), " W", true, DashStyle.Solid, 1.8f)); break;
                case 3: it.Add(new Series("核心频率", Theme.Main, Col(h, delegate(HistPoint p) { return p.GpuClk; }), " MHz", true, DashStyle.Solid, 1.8f)); break;
                default:
                    it.Add(new Series("已用显存", Theme.Main, Col(h, delegate(HistPoint p) { return p.GpuMemUsedGB; }), " GB", true, DashStyle.Solid, 1.8f));
                    fixedMax = m.VramTotal > 0 ? Math.Ceiling(m.VramTotal / 1073741824.0) : 0; axis = " GB"; break;
            }
            SetChart(chGpu, h, it, fixedMax, axis);

            List<StatItem> l = new List<StatItem>();
            l.Add(new StatItem("占用", m.GpuUtil >= 0 ? m.GpuUtil + "%" : "—", 0));
            string tv = m.GpuTempC > 0 ? m.GpuTempC + "°C" + (m.GpuTempSlowC > 0 ? "(降速线 " + m.GpuTempSlowC + "°C)" : "") : "—";
            l.Add(new StatItem("温度", tv, m.GpuTempC > 0 ? Thermal.GpuLevel(m.GpuTempC, m.GpuTempSlowC) : 0));
            l.Add(new StatItem("功耗", m.GpuPowerW >= 0 ? m.GpuPowerW + " W" + (m.GpuPowerMaxW > 0 ? " / 上限 " + m.GpuPowerMaxW + " W" : "") : "—", 0));
            l.Add(new StatItem("核心频率", m.GpuClockMHz > 0 ? m.GpuClockMHz + " MHz" : "—", 0));
            l.Add(new StatItem("显存频率", m.GpuMemClockMHz > 0 ? m.GpuMemClockMHz + " MHz" : "—", 0));
            l.Add(new StatItem("显存", m.VramTotal > 0 ? (m.VramUsed / 1073741824.0).ToString("0.0") + " / " + (m.VramTotal / 1073741824.0).ToString("0") + " GB" : "—", 0));
            l.Add(new StatItem("性能状态", m.GpuPState >= 0 ? "P" + m.GpuPState : "—", 0));
            bool thr = Nvml.ThrottleActive(m.GpuThrottle);
            l.Add(new StatItem("降速原因", m.GpuPowerW >= 0 || m.GpuTempC > 0 ? Nvml.ThrottleText(m.GpuThrottle) : "—", thr ? 2 : 0));
            l.Add(new StatItem("风扇", m.GpuFanPct >= 0 ? m.GpuFanPct + "%" : "读不到(见风扇页)", 0));
            l.Add(new StatItem("显存温度", "NVML 不提供", 0));
            stGpu.SetItems(l, 5);

            if (!cfg.UseNvml) lblGpuNote.Text = "「GPU 功耗与温度(NVML)」已在设置 → 监看与刷新里关闭,所以这里没有 GPU 的功耗、温度和频率(显存读数不受影响)。";
            else if (!Nvml.Available) lblGpuNote.Text = "没有读到 NVML(没装 NVIDIA 驱动,或 nvml.dll 不可用),所以没有 GPU 的功耗、温度和频率。";
            else lblGpuNote.Text = "降速原因按 NVML 的标志位解码:出现「软件功耗墙 / 硬件降速 / 过热降速 / 硬件功耗刹车」时,显卡正被降频(橙色);「空闲」只是没负载。"
                + "笔记本显卡的风扇由主板 EC 控制,NVML 通常读不到风扇,转速见「风扇」页;GeForce 也不提供显存温度。";
        }

        void UpdatePerfFan(MemSnap m, HistPoint[] h)
        {
            List<Series> it = new List<Series>();
            it.Add(new Series("CPU 风扇", Theme.Main, Col(h, delegate(HistPoint p) { return p.Fan1; }), " rpm", true, DashStyle.Solid, 1.8f));
            it.Add(new Series("GPU 风扇", Theme.Main, Col(h, delegate(HistPoint p) { return p.Fan2; }), " rpm", false, DashStyle.Dash, 1.6f));
            SetChart(chFan, h, it, 0, "");

            List<StatItem> l = new List<StatItem>();
            l.Add(new StatItem("CPU 风扇", m.Fan1Rpm >= 0 ? m.Fan1Rpm + " rpm" : "—", 0));
            l.Add(new StatItem("GPU 风扇", m.Fan2Rpm >= 0 ? m.Fan2Rpm + " rpm" : "—", 0));
            l.Add(new StatItem("中置风扇", m.Fan3Rpm >= 0 ? m.Fan3Rpm + " rpm" : "—", 0));
            l.Add(new StatItem("状态", m.FanStatus.Length > 0 ? "读不到" : (m.Fan1Rpm >= 0 || m.Fan2Rpm >= 0 || m.Fan3Rpm >= 0 ? "正常" : "读取中…"), m.FanStatus.Length > 0 ? 2 : 0));
            bool asusBoard = AsusFans.IsAsusBoard();      // 不是 ASUS 主板:根本不去碰那个接口,原始读数没有意义
            l.Add(new StatItem("原始读数(CPU)", asusBoard ? "0x" + AsusFans.Raw[0].ToString("X8") : "—", 0));
            l.Add(new StatItem("原始读数(GPU)", asusBoard ? "0x" + AsusFans.Raw[1].ToString("X8") : "—", 0));
            l.Add(new StatItem("原始读数(中置)", asusBoard ? "0x" + AsusFans.Raw[2].ToString("X8") : "—", 0));
            l.Add(new StatItem("读取方式", asusBoard ? "ASUS ACPI WMI" : "—", 0));
            stFan.SetItems(l, 4);

            StringBuilder sb = new StringBuilder();
            if (m.FanStatus.Length > 0) sb.Append(m.FanStatus).Append("。\n");
            if (!asusBoard)
                sb.Append("Windows 本身没有风扇转速的标准读数接口,Promus 只会读 ASUS 主板的 ACPI 接口;这台电脑不是 ASUS 主板,所以不读风扇。");
            else
            {
                sb.Append("来源:ASUS 主板的 ACPI 接口(AsusAtkWmi_WMNB 的 DSTS 状态查询,只读,和 Armoury Crate 读风扇用的是同一个接口),Windows 本身没有风扇的标准读数。需要管理员权限。\n");
                sb.Append("转速 = 原始值的低 16 位 × 100(沿用 Linux asus-wmi 驱动的约定,没有逐位核对过)。如果显示的数字明显不对,看上面的原始读数。");
            }
            lblFanNote.Text = sb.ToString();
            lblFanNote.ForeColor = m.FanStatus.Length > 0 ? Theme.Warn : Theme.Dim;
        }
    }
}
