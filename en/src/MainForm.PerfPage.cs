using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Promus
{
    // "Performance" page, modeled on the Task Manager "Performance" tab: device cards on the left (CPU / GPU / fans); on the right, a big chart + values + (for the CPU) per-core tiles of the selected device.
    internal sealed partial class MainForm
    {
        PerfTile tileCpu, tileGpu, tileFan;
        int perfSel;                                   // 0 CPU  1 GPU  2 fans
        Section secCpu, secGpu, secFan;
        Segmented segCpuMet, segGpuMet;
        LineChart chCpu, chGpu, chFan;
        StatStrip stCpu, stGpu, stFan;
        CoreGrid cgrid;
        Label lblCoreHead, lblCoreNote, lblGpuNote, lblFanNote;
        MemSnap perfSnap;
        string cpuName = "", cpuBaseGHz = "";
        int[][] coreGroups;

        const string CoreNote = "Temperature: Windows only gives one temperature for the whole chip (ACPI thermal zone) and no per-core readings, so per-core temperatures are not shown here, nor estimated from usage or power. "
            + "Each tile = one physical core (with its hyper-threads): fill level = usage, bottom left = actual clock, bottom right = that core's power (RAPL).";
        static readonly string[] CpuMetrics = { "Usage", "Temp", "Power", "Clock" };
        static readonly string[] GpuMetrics = { "Usage", "Temp", "Power", "Clock", "VRAM" };

        static void ReadCpuIdentity(out string name, out string baseGHz)
        {
            name = "CPU"; baseGHz = "";
            if (Demo.On) { Demo.CpuIdentity(out name, out baseGHz); return; }     // Demo mode: do not show this machine's real CPU model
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

            // Left: device cards
            Panel rail = new Panel(); rail.Dock = DockStyle.Fill; rail.BackColor = Theme.Bg; rail.Margin = new Padding(0, 0, S(12), 0);
            tileCpu = new PerfTile("CPU"); tileGpu = new PerfTile("GPU"); tileFan = new PerfTile("FAN|Fans");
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

            // Right: three detail panels, only one shown at a time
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
            Section s = new Section(); s.Dock = DockStyle.Fill; s.Title = "CPU|" + cpuName + (cpuBaseGHz.Length > 0 ? " · base " + cpuBaseGHz : "");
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
            // Short window (minimum 1040×760): first squeeze the core tiles from 50 down to at least 40 so the chart keeps 110; the chart used to have a fixed minimum of 110 and pushed the note below it out of the card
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
            Section s = new Section(); s.Dock = DockStyle.Fill; s.Title = "GPU|Graphics card";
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

        // ---- Fans ----
        Section BuildPerfFan()
        {
            Section s = new Section(); s.Dock = DockStyle.Fill; s.Title = "FAN|Fan speed";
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

        // ---- Data ----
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
            string fsub = fs.Length > 0 ? "CPU / GPU fans" : (m.FanStatus.Length > 0 ? (m.FanStatus.Contains("administrator") ? "Needs administrator rights" : (m.FanStatus.Contains("Off") ? "Off in Settings" : (m.FanStatus.StartsWith("ASUS boards only") ? "ASUS boards only" : "unavailable"))) : "Reading…");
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
            // Chart
            List<Series> it = new List<Series>();
            double fixedMax = 0; string axis = "";
            switch (segCpuMet.SelectedIndex)
            {
                case 0: it.Add(new Series("CPU usage", Theme.Main, Col(h, delegate(HistPoint p) { return p.CpuUtil; }), "%", true, DashStyle.Solid, 1.8f)); fixedMax = 100; axis = "%"; break;
                case 1: it.Add(new Series("CPU temp", Theme.Main, Col(h, delegate(HistPoint p) { return p.CpuTemp; }), "°C", true, DashStyle.Solid, 1.8f)); fixedMax = 110; axis = "°"; break;
                case 2: it.Add(new Series("Package power", Theme.Main, Col(h, delegate(HistPoint p) { return p.CpuW; }), " W", true, DashStyle.Solid, 1.8f)); break;
                default: it.Add(new Series("Average clock", Theme.Main, Col(h, delegate(HistPoint p) { return p.CpuFreq; }), " MHz", true, DashStyle.Solid, 1.8f)); break;
            }
            SetChart(chCpu, h, it, fixedMax, axis);

            // Per core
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
                    c.Title = (coreGroups != null ? "Core " : "Thread ") + i; c.Util = cu[i]; c.Freq = GHz(cf[i]);
                    c.Power = cw != null && i < cw.Length && cw[i] >= 0 ? cw[i].ToString("0.0") + " W" : "";
                    cells.Add(c);
                    if (cu[i] > busyU) { busyU = cu[i]; busy = i; }
                }
            }
            int oldCount = cgrid.Count;
            cgrid.SetCells(cells, cells.Count > 16 ? 8 : 4);
            if (cgrid.Count != oldCount) LayoutPerfCpu();
            int threads = m.LogicalUtil != null ? m.LogicalUtil.Length : Environment.ProcessorCount;
            lblCoreHead.Text = "Per core · " + (coreGroups != null ? "physical cores " + coreGroups.Length + ", logical processors " + threads + "" : "logical processors " + threads + "");
            lblCoreNote.ForeColor = Theme.Dim;
            lblCoreNote.Text = cfg.ShowThermal ? CoreNote : "'CPU temperature · usage · clock' is turned off in Settings → Monitoring, so there is no data here.";

            // Values
            List<StatItem> l = new List<StatItem>();
            l.Add(new StatItem("Usage", m.CpuUtil >= 0 ? Math.Round(m.CpuUtil).ToString("0") + "%" : "—", 0));
            l.Add(new StatItem("Average clock", m.CpuFreqMHz > 0 ? GHz(m.CpuFreqMHz) : "—", 0));
            l.Add(new StatItem("Temp (hottest zone)", m.CpuTempC >= 0 ? Deg(m.CpuTempC) : "—", m.CpuTempC >= 0 ? Thermal.CpuLevel(m.CpuTempC) : 0));
            l.Add(new StatItem("Package power", m.CpuW >= 0 ? Math.Round(m.CpuW).ToString("0") + " W" : "—", 0));
            l.Add(new StatItem("Core / uncore power", m.CpuW >= 0 && m.CpuCoreW >= 0 ? Math.Round(m.CpuCoreW).ToString("0") + " / " + Math.Round(m.CpuW - m.CpuCoreW).ToString("0") + " W" : "—", 0));
            l.Add(new StatItem("Busiest core", busy >= 0 ? (coreGroups != null ? "Core " : "Thread ") + busy + " · " + Math.Round(busyU).ToString("0") + "%" : "—", 0));
            l.Add(new StatItem("Processes", m.Processes.ToString("N0"), 0));
            l.Add(new StatItem("Threads", m.Threads.ToString("N0"), 0));
            l.Add(new StatItem("Handles", m.Handles.ToString("N0"), 0));
            l.Add(new StatItem("Base clock", cpuBaseGHz.Length > 0 ? cpuBaseGHz : "—", 0));
            l.Add(new StatItem("Cores / threads", coreGroups != null ? coreGroups.Length + " / " + threads : "— / " + threads, 0));
            string zones = "—";
            if (m.ZoneTempC != null && m.ZoneTempC.Length > 0)
            {
                StringBuilder zs = new StringBuilder();
                foreach (double z in m.ZoneTempC) { if (zs.Length > 0) zs.Append(" / "); zs.Append(Math.Round(z).ToString("0")); }
                zones = zs + "°C";
            }
            l.Add(new StatItem("Thermal zones (" + (m.ZoneTempC == null ? 0 : m.ZoneTempC.Length) + ")", zones, 0));
            stCpu.SetItems(l, 6);
        }

        void UpdatePerfGpu(MemSnap m, HistPoint[] h)
        {
            Config cfg = Config.Cur;
            secGpu.Title = "GPU|" + (m.GpuName.Length > 0 ? m.GpuName : "Graphics card");
            List<Series> it = new List<Series>();
            double fixedMax = 0; string axis = "";
            switch (segGpuMet.SelectedIndex)
            {
                case 0: it.Add(new Series("GPU usage", Theme.Main, Col(h, delegate(HistPoint p) { return p.GpuUtil; }), "%", true, DashStyle.Solid, 1.8f)); fixedMax = 100; axis = "%"; break;
                case 1: it.Add(new Series("GPU temp", Theme.Main, Col(h, delegate(HistPoint p) { return p.GpuTemp; }), "°C", true, DashStyle.Solid, 1.8f)); fixedMax = 110; axis = "°"; break;
                case 2: it.Add(new Series("GPU power", Theme.Main, Col(h, delegate(HistPoint p) { return p.GpuW; }), " W", true, DashStyle.Solid, 1.8f)); break;
                case 3: it.Add(new Series("Core clock", Theme.Main, Col(h, delegate(HistPoint p) { return p.GpuClk; }), " MHz", true, DashStyle.Solid, 1.8f)); break;
                default:
                    it.Add(new Series("VRAM used", Theme.Main, Col(h, delegate(HistPoint p) { return p.GpuMemUsedGB; }), " GB", true, DashStyle.Solid, 1.8f));
                    fixedMax = m.VramTotal > 0 ? Math.Ceiling(m.VramTotal / 1073741824.0) : 0; axis = " GB"; break;
            }
            SetChart(chGpu, h, it, fixedMax, axis);

            List<StatItem> l = new List<StatItem>();
            l.Add(new StatItem("Usage", m.GpuUtil >= 0 ? m.GpuUtil + "%" : "—", 0));
            string tv = m.GpuTempC > 0 ? m.GpuTempC + "°C" + (m.GpuTempSlowC > 0 ? " (slows at " + m.GpuTempSlowC + "°C)" : "") : "—";
            l.Add(new StatItem("Temp", tv, m.GpuTempC > 0 ? Thermal.GpuLevel(m.GpuTempC, m.GpuTempSlowC) : 0));
            l.Add(new StatItem("Power", m.GpuPowerW >= 0 ? m.GpuPowerW + " W" + (m.GpuPowerMaxW > 0 ? " / limit " + m.GpuPowerMaxW + " W" : "") : "—", 0));
            l.Add(new StatItem("Core clock", m.GpuClockMHz > 0 ? m.GpuClockMHz + " MHz" : "—", 0));
            l.Add(new StatItem("Memory clock", m.GpuMemClockMHz > 0 ? m.GpuMemClockMHz + " MHz" : "—", 0));
            l.Add(new StatItem("VRAM", m.VramTotal > 0 ? (m.VramUsed / 1073741824.0).ToString("0.0") + " / " + (m.VramTotal / 1073741824.0).ToString("0") + " GB" : "—", 0));
            l.Add(new StatItem("P-state", m.GpuPState >= 0 ? "P" + m.GpuPState : "—", 0));
            bool thr = Nvml.ThrottleActive(m.GpuThrottle);
            l.Add(new StatItem("Throttle reason", m.GpuPowerW >= 0 || m.GpuTempC > 0 ? Nvml.ThrottleText(m.GpuThrottle) : "—", thr ? 2 : 0));
            l.Add(new StatItem("Fan", m.GpuFanPct >= 0 ? m.GpuFanPct + "%" : "n/a (see Fans page)", 0));
            l.Add(new StatItem("VRAM temp", "Not reported", 0));
            stGpu.SetItems(l, 5);

            if (!cfg.UseNvml) lblGpuNote.Text = "'GPU power and temperature (NVML)' is turned off in Settings → Monitoring, so there is no GPU power, temperature or clock here (VRAM readings are not affected).";
            else if (!Nvml.Available) lblGpuNote.Text = "NVML not found (no NVIDIA driver installed, or nvml.dll unusable), so there is no GPU power, temperature or clock.";
            else lblGpuNote.Text = "Throttle reasons are decoded from NVML's flags: 'SW power cap / HW slowdown / thermal slowdown / HW power brake' means the GPU is being clocked down (orange); 'Idle' just means no load. "
                + "Laptop GPU fans are controlled by the mainboard EC, so NVML usually cannot read them; see the 'Fans' page for speeds. GeForce cards also do not report VRAM temperature.";
        }

        void UpdatePerfFan(MemSnap m, HistPoint[] h)
        {
            List<Series> it = new List<Series>();
            it.Add(new Series("CPU fan", Theme.Main, Col(h, delegate(HistPoint p) { return p.Fan1; }), " rpm", true, DashStyle.Solid, 1.8f));
            it.Add(new Series("GPU fan", Theme.Main, Col(h, delegate(HistPoint p) { return p.Fan2; }), " rpm", false, DashStyle.Dash, 1.6f));
            SetChart(chFan, h, it, 0, "");

            List<StatItem> l = new List<StatItem>();
            l.Add(new StatItem("CPU fan", m.Fan1Rpm >= 0 ? m.Fan1Rpm + " rpm" : "—", 0));
            l.Add(new StatItem("GPU fan", m.Fan2Rpm >= 0 ? m.Fan2Rpm + " rpm" : "—", 0));
            l.Add(new StatItem("Middle fan", m.Fan3Rpm >= 0 ? m.Fan3Rpm + " rpm" : "—", 0));
            l.Add(new StatItem("Status", m.FanStatus.Length > 0 ? "unavailable" : (m.Fan1Rpm >= 0 || m.Fan2Rpm >= 0 || m.Fan3Rpm >= 0 ? "Normal" : "Reading…"), m.FanStatus.Length > 0 ? 2 : 0));
            bool asusBoard = AsusFans.IsAsusBoard();      // Not an ASUS board: don't touch that interface at all; raw readings would be meaningless
            l.Add(new StatItem("Raw reading (CPU)", asusBoard ? "0x" + AsusFans.Raw[0].ToString("X8") : "—", 0));
            l.Add(new StatItem("Raw reading (GPU)", asusBoard ? "0x" + AsusFans.Raw[1].ToString("X8") : "—", 0));
            l.Add(new StatItem("Raw reading (middle)", asusBoard ? "0x" + AsusFans.Raw[2].ToString("X8") : "—", 0));
            l.Add(new StatItem("Read via", asusBoard ? "ASUS ACPI WMI" : "—", 0));
            stFan.SetItems(l, 4);

            StringBuilder sb = new StringBuilder();
            if (m.FanStatus.Length > 0) sb.Append(m.FanStatus).Append(". \n");
            if (!asusBoard)
                sb.Append("Windows itself has no standard interface for reading fan speeds, and Promus only reads the ACPI interface of ASUS boards; this PC doesn't have an ASUS board, so fans are not read.");
            else
            {
                sb.Append("Source: the ASUS board's ACPI interface (DSTS status query of AsusAtkWmi_WMNB, read-only, the same interface Armoury Crate uses to read the fans); Windows itself has no standard fan reading. Needs administrator rights.\n");
                sb.Append("Speed = low 16 bits of the raw value × 100 (the convention of the Linux asus-wmi driver, not verified bit by bit). If a number looks clearly wrong, check the raw readings above.");
            }
            lblFanNote.Text = sb.ToString();
            lblFanNote.ForeColor = m.FanStatus.Length > 0 ? Theme.Warn : Theme.Dim;
        }
    }
}
