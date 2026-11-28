using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Promus
{
    // Background sampling thread: low priority, fixed rhythm; slows down automatically when the window is hidden.
    // Memory composition data comes from performance counters (no admin needed); the process table comes from one NtQuerySystemInformation call.
    internal sealed class Sampler
    {
        public static readonly Sampler I = new Sampler();

        public volatile MemSnap Latest;
        public volatile List<ProcRow> Procs = new List<ProcRow>();
        public volatile FgInfo Fg = new FgInfo();
        public volatile bool UiVisible = true;
        public volatile bool ProcPageActive;
        public volatile bool PerfPageActive;
        public volatile bool IoWanted;             // Read the throughput counters only when the Overview I/O block is visible or the mini window shows disk/network       // "Performance" page visible: read the slow items (temperature/fans/NVML) once right away when it opens
        public volatile bool GpuProcWanted;        // Read per-process VRAM only when the Overview/Processes page is visible or the mini window shows the VRAM row
        public volatile bool UiActive = true;      // Whether our window is the active window: if not (e.g. watched on a second screen), lower the refresh rate
        public bool CountersOk;
        long procStamp;
        public long ProcStamp { get { return Interlocked.Read(ref procStamp); } }

        readonly object pcLock = new object();
        PerformanceCounter cFree, cMod, cSbCore, cSbNorm, cSbRes, cPagesIn, cPagesOut, cPageReads, cPageFaults, cPfUsage;
        bool gpuInit;
        volatile Dictionary<int, ulong> gpuProc;
        double nextGpuProc, nextNvml, nextBat, nextCpuPwr, nextThermal, nextFan;
        double cpuTemp = -1; double[] zoneTemps; CoreReading coreRd;
        int[] fanRpm = new int[] { -1, -1, -1 }; string fanStatus = "";
        readonly NvmlExtra nvx = new NvmlExtra();
        bool wasPerf;
        double nextIo; IoReading ioRd;
        BatInfo bat;
        double cpuW = -1, coreW = -1;           // Last CPU power reading (when the read interval is longer than the sample interval, the samples in between reuse it)
        bool wasVis, wasProcPage;
        volatile bool kick;
        int nvW = -1, nvClk = -1, nvTemp = -1, nvUtil = -1;
        readonly ProcessTable table = new ProcessTable();
        readonly object tableLock = new object();
        readonly List<HistPoint> hist = new List<HistPoint>();
        const int HistMax = 900;
        double hfAvg;
        Thread th;
        volatile bool stop;
        readonly AutoResetEvent wake = new AutoResetEvent(false);

        public void Start()
        {
            if (Demo.On) DemoWarm();
            th = new Thread(Loop);
            th.IsBackground = true;
            th.Priority = ThreadPriority.BelowNormal;
            th.Name = "Promus.Sampler";
            th.Start();
        }

        // Demo mode: pre-fill 15 minutes of history at startup so the charts are full as soon as they open
        void DemoWarm()
        {
            foreach (MemSnap s in Demo.History(HistMax - 1)) { Evaluate(s); AddHist(s); }
        }

        public void Stop() { stop = true; wake.Set(); }
        public void Poke() { wake.Set(); }
        // Refresh now (F5 / monitoring settings changed): wake the sampling thread and have the "slow items" (process table, VRAM ranking, power) each read once right away
        public void RefreshAll() { kick = true; wake.Set(); }

        // Is it due? If so, set the next time to interval - 0.25 s from now (allowing for thread wake-up jitter, so 1-second items aren't read only every other time)
        static bool Due(double now, ref double next, double sec)
        {
            if (now < next) return false;
            next = now + Math.Max(0.5, sec - 0.25);
            return true;
        }

        public HistPoint[] HistCopy() { lock (hist) { return hist.ToArray(); } }
        // The latest n points (the mini window's trend sparkline only needs the last minute; no need to copy the whole history every second)
        public HistPoint[] HistTail(int n)
        {
            lock (hist)
            {
                int c = Math.Min(Math.Max(0, n), hist.Count);
                HistPoint[] r = new HistPoint[c];
                if (c > 0) hist.CopyTo(hist.Count - c, r, 0, c);
                return r;
            }
        }

        static PerformanceCounter Mk(string name)
        {
            try { PerformanceCounter c = new PerformanceCounter("Memory", name, true); c.NextValue(); return c; }
            catch { return null; }
        }

        public void InitCounters()
        {
            lock (pcLock)
            {
                if (Demo.On) { CountersOk = true; return; }      // Demo mode doesn't create real performance counters
                if (cFree != null || CountersOk) return;
                cFree = Mk("Free & Zero Page List Bytes");
                cMod = Mk("Modified Page List Bytes");
                cSbCore = Mk("Standby Cache Core Bytes");
                cSbNorm = Mk("Standby Cache Normal Priority Bytes");
                cSbRes = Mk("Standby Cache Reserve Bytes");
                cPagesIn = Mk("Pages Input/sec");
                cPagesOut = Mk("Pages Output/sec");
                cPageReads = Mk("Page Reads/sec");
                cPageFaults = Mk("Page Faults/sec");
                try { cPfUsage = new PerformanceCounter("Paging File", "% Usage", "_Total", true); cPfUsage.NextValue(); } catch { cPfUsage = null; }
                CountersOk = cFree != null && cMod != null && cSbNorm != null;
                if (!CountersOk) Log.Warn("Performance counters unavailable (possibly disabled); standby/modified page data will be missing. Run lodctr /r from an administrator command prompt to fix this.");
            }
        }

        static double Rd(PerformanceCounter c)
        {
            if (c == null) return 0;
            try { return c.NextValue(); } catch { return 0; }
        }

        // Take a full snapshot synchronously (also used for before/after cleaning comparisons)
        public MemSnap Capture()
        {
            lock (pcLock)
            {
                if (Demo.On)
                {
                    MemSnap d = Demo.Mem();
                    hfAvg = d.HardFaultAvg;
                    Evaluate(d);
                    return d;
                }
                MemSnap s = new MemSnap();
                s.Time = DateTime.Now;
                Native.MEMORYSTATUSEX ms = new Native.MEMORYSTATUSEX();
                ms.dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
                Native.GlobalMemoryStatusEx(ref ms);
                s.Total = ms.ullTotalPhys; s.Avail = ms.ullAvailPhys;

                Native.PERFORMANCE_INFORMATION pi = new Native.PERFORMANCE_INFORMATION();
                pi.cb = (uint)Marshal.SizeOf(typeof(Native.PERFORMANCE_INFORMATION));
                if (Native.GetPerformanceInfo(out pi, (int)pi.cb))
                {
                    ulong ps = pi.PageSize.ToUInt64();
                    s.CommitTotal = pi.CommitTotal.ToUInt64() * ps;
                    s.CommitLimit = pi.CommitLimit.ToUInt64() * ps;
                    s.CommitPeak = pi.CommitPeak.ToUInt64() * ps;
                    s.SystemCache = pi.SystemCache.ToUInt64() * ps;
                    s.KernelPaged = pi.KernelPaged.ToUInt64() * ps;
                    s.KernelNonpaged = pi.KernelNonpaged.ToUInt64() * ps;
                    s.Handles = pi.HandleCount; s.Processes = pi.ProcessCount; s.Threads = pi.ThreadCount;
                }

                s.PagefileUsedPct = Rd(cPfUsage);
                s.CountersOk = CountersOk;
                if (CountersOk)
                {
                    s.Free = (ulong)Math.Max(0, Rd(cFree));
                    s.Modified = (ulong)Math.Max(0, Rd(cMod));
                    s.StandbyCore = (ulong)Math.Max(0, Rd(cSbCore));
                    s.StandbyNormal = (ulong)Math.Max(0, Rd(cSbNorm));
                    s.StandbyReserve = (ulong)Math.Max(0, Rd(cSbRes));
                    s.Standby = s.StandbyCore + s.StandbyNormal + s.StandbyReserve;
                    s.PagesInput = Rd(cPagesIn); s.PagesOutput = Rd(cPagesOut);
                    s.PageReads = Rd(cPageReads); s.PageFaults = Rd(cPageFaults);
                    ulong sum = s.Standby + s.Modified + s.Free;
                    s.InUse = s.Total > sum ? s.Total - sum : 0;
                }
                else
                {
                    s.Free = s.Avail;
                    s.InUse = s.Total > s.Avail ? s.Total - s.Avail : 0;
                }
                s.Compressed = table.CompressedBytes;
                hfAvg = hfAvg * 0.8 + s.PagesInput * 0.2;
                s.HardFaultAvg = hfAvg;
                Evaluate(s);
                return s;
            }
        }

        // Physical memory pressure level: the stricter of percentage and absolute amount, plus the hard indicator "heavy paging". Commit charge is expressed separately by CommitLevel
        static void Evaluate(MemSnap s)
        {
            double ap = s.AvailPct;
            double ag = s.Avail / 1073741824.0;
            int lv = ap >= 25 ? 0 : (ap >= 12 ? 1 : (ap >= 6 ? 2 : 3));
            int la = ag >= 4 ? 0 : (ag >= 2 ? 1 : (ag >= 1 ? 2 : 3));
            lv = Math.Max(lv, la);
            string reason = "Available " + Fmt.Bytes(s.Avail) + " (" + ap.ToString("0") + "%)";
            if (s.HardFaultAvg >= 1000 && ap < 20 && lv < 2) { lv = 2; reason += ", hard faults " + s.HardFaultAvg.ToString("0") + " pages/s (heavy paging)"; }
            s.Level = lv; s.Reason = reason;
        }

        void AddHist(MemSnap s)
        {
            HistPoint h = new HistPoint();
            h.Time = s.Time; h.Used = s.UsedPct; h.Commit = s.CommitPct; h.Standby = s.StandbyPct;
            h.Modified = s.ModifiedPct; h.Hf = s.PagesInput; h.Level = s.Level;
            h.CommitGB = s.CommitTotal / 1073741824.0; h.LimitGB = s.CommitLimit / 1073741824.0;
            h.CpuW = s.CpuW; h.GpuW = s.GpuPowerW; h.SysW = s.SysW;
            h.CpuTemp = s.CpuTempC; h.GpuTemp = s.GpuTempC > 0 ? s.GpuTempC : -1; h.Fan1 = s.Fan1Rpm; h.Fan2 = s.Fan2Rpm;
            h.CpuUtil = s.CpuUtil; h.CpuFreq = s.CpuFreqMHz; h.GpuUtil = s.GpuUtil; h.GpuClk = s.GpuClockMHz;
            h.GpuMemUsedGB = s.VramTotal > 0 ? s.VramUsed / 1073741824.0 : -1;
            h.DiskMBs = s.DiskReadBps >= 0 ? (s.DiskReadBps + s.DiskWriteBps) / 1048576.0 : -1;
            h.NetMBs = s.NetRecvBps >= 0 ? (s.NetRecvBps + s.NetSentBps) / 1048576.0 : -1;
            lock (hist)
            {
                // When demo mode is frozen (screenshots): time stands still and the history stops growing; only the last point is replaced with the current value (so the chart's end follows a cleaning)
                if (Demo.On && Demo.Hold && hist.Count > 1 && th != null) { h.Time = hist[hist.Count - 1].Time; hist[hist.Count - 1] = h; return; }
                hist.Add(h);
                if (hist.Count > HistMax) hist.RemoveRange(0, hist.Count - HistMax);
            }
        }

        void Decorate(List<ProcRow> rows)
        {
            Config c = Config.Cur;
            HashSet<string> prot, games;
            lock (c.Gate) { prot = c.ProtectSet; games = c.GameSet; }
            Dictionary<int, ulong> gp = gpuProc;
            foreach (ProcRow r in rows)
            {
                ulong vb;
                r.VramBytes = gp != null && gp.TryGetValue(r.Pid, out vb) ? vb : 0;
                r.Protected = Protect.IsCritical(r.Name) || prot.Contains(r.Name);
                r.UiSensitive = Protect.IsUiSensitive(r.Name);
                r.IsGame = games.Contains(r.Name);
                r.HasRule = c.FindRule(r.Name) != null;
            }
        }

        void UpdateFg(List<ProcRow> rows)
        {
            int pid; bool full;
            FgProbe.Query(out pid, out full);
            FgInfo f = new FgInfo();
            f.Pid = pid; f.Fullscreen = full;
            foreach (ProcRow r in rows) if (r.Pid == pid) { f.Name = r.Name; f.IsGameListed = r.IsGame; break; }
            Fg = f;
        }

        void Loop()
        {
            InitCounters();
            Stopwatch sw = Stopwatch.StartNew();
            double nextProc = 0;
            while (!stop)
            {
                try
                {
                    MemSnap s = Capture();
                    double now = sw.Elapsed.TotalSeconds;
                    Config cfg = Config.Cur;
                    // Just became visible / just switched to the Processes page / the user clicked refresh now: read the slow items once right away instead of waiting for the next cycle
                    bool vis = UiVisible, pp = ProcPageActive, pf = PerfPageActive;
                    if (kick || (vis && !wasVis) || (pp && !wasProcPage) || (pf && !wasPerf)) { kick = false; nextProc = 0; nextGpuProc = 0; nextNvml = 0; nextBat = 0; nextCpuPwr = 0; nextThermal = 0; nextFan = 0; nextIo = 0; }
                    wasVis = vis; wasProcPage = pp; wasPerf = pf;
                    List<ProcRow> rows = Procs;
                    bool refreshed = false;
                    // Per-process VRAM (VRAM usage ranking): only read when the Overview / Processes page / mini window VRAM row is visible and it is enabled in the settings; done before the process table refresh so the first refresh already includes it
                    if (!cfg.ShowGpu || !cfg.ShowVramTop) gpuProc = null;
                    else if (UiVisible && (ProcPageActive || GpuProcWanted) && Due(now, ref nextGpuProc, (UiActive ? 1 : 2) * cfg.VramMs / 1000.0))
                    {
                        try { if (!gpuInit) { Gpu.Init(); gpuInit = true; } gpuProc = Gpu.ReadPerProcess(); } catch { }
                    }
                    if (now >= nextProc)
                    {
                        List<ProcRow> nr; lock (tableLock) { nr = table.Refresh(Config.Cur.LeakMBPerMin); }
                        if (nr != null)
                        {
                            Decorate(nr);
                            Procs = nr; rows = nr; refreshed = true;
                            Interlocked.Increment(ref procStamp);
                        }
                        nextProc = now + ((UiVisible && ProcPageActive) ? (UiActive ? 2.0 : 6.0) : cfg.ProcMs / 1000.0);
                    }
                    s.Compressed = table.CompressedBytes;
                    UpdateFg(rows);
                    // Pay only when used: don't read the GPU when neither the window nor the mini window is visible (tray only)
                    if (UiVisible && cfg.ShowGpu) ReadGpu(s, now);
                    if (UiVisible && (cfg.ShowPower || cfg.UseNvml)) ReadPower(s, now);
                    if (UiVisible && (cfg.ShowThermal || cfg.ShowFans)) ReadThermal(s, now);
                    if (UiVisible && cfg.ShowIo && IoWanted) ReadIo(s, now); else ioRd = null;
                    if (UiVisible) s.UptimeMs = Uptime.Ms();
                    AddHist(s);
                    CommitRisk.Evaluate(s, CommitSlope());
                    Latest = s;
                    Auto.Tick(s, Fg, rows, now);
                    if (refreshed) { Rules.Apply(rows, now); Watch.Tick(rows, Fg, now); }
                }
                catch (Exception ex) { Log.Warn("Sampling error: " + ex.Message); }
                int ms = UiVisible ? Config.Cur.SampleMs : Math.Max(Config.Cur.HiddenMs, Config.Cur.SampleMs);
                wake.WaitOne(ms);
            }
        }

        // VRAM (counter read once per second, very light); per-process VRAM only every 3 s while the Processes page is visible; NVML is off by default and read every 2 s when on
        void ReadGpu(MemSnap s, double now)
        {
            try
            {
                if (!gpuInit) { Gpu.Init(); gpuInit = true; }
                s.VramUsed = Gpu.ReadUsed(); s.VramTotal = Gpu.Total; s.VramOther = Gpu.Other;
            }
            catch { }
        }

        // Power: the CPU counter takes about 2–3 ms, battery and NVML under 0.1 ms; each is read at its interval from the settings, and the samples in between reuse the last value.
        // Not read when neither the window nor the mini window is visible; "CPU power & battery" and "GPU power & temperature" can be turned off separately.
        void ReadPower(MemSnap s, double now)
        {
            try
            {
                Config cfg = Config.Cur;
                if (cfg.ShowPower)
                {
                    double pwrSec = Math.Max(cfg.PowerMs, cfg.SampleMs) / 1000.0;
                    Power.StaleSec = Math.Max(6.0, 2.5 * pwrSec);
                    if (Due(now, ref nextCpuPwr, cfg.PowerMs / 1000.0))
                    {
                        double pk, cr;
                        Stopwatch rw = Stopwatch.StartNew();
                        bool okr = Power.ReadCpu(out pk, out cr);
                        rw.Stop();
                        if (okr) { cpuW = pk; coreW = cr; }
                        else { cpuW = coreW = -1; nextCpuPwr = now + 0.75; }     // The first read only sets a baseline; read again right away
                        // Reading the energy counter makes the system read every core's registers: 2–3 ms when idle, up to 10–20 ms when the machine is busy.
                        // If reads are slow, automatically lengthen the next interval to keep its CPU cost under about 1% of one core (next time ≥ this read's duration × 100)
                        double minGap = rw.Elapsed.TotalSeconds * 100.0;
                        if (minGap > 0.5) nextCpuPwr = Math.Max(nextCpuPwr, now + Math.Min(minGap, 10.0));
                    }
                    s.CpuW = cpuW; s.CpuCoreW = coreW;
                    if (bat == null || Due(now, ref nextBat, Math.Max(3.0, cfg.PowerMs / 1000.0))) bat = Power.ReadBattery();
                    Power.ApplyBattery(s, bat);
                }
                else { cpuW = coreW = -1; bat = null; Power.CoreW = null; }
                if (cfg.UseNvml)
                {
                    Nvml.Init();
                    if (Nvml.Available)
                    {
                        if (Due(now, ref nextNvml, cfg.NvmlMs / 1000.0)) { Nvml.Read(out nvW, out nvClk, out nvTemp, out nvUtil); Nvml.ReadMore(nvx); }
                        s.GpuPowerW = nvW; s.GpuClockMHz = nvClk; s.GpuTempC = nvTemp; s.GpuUtil = nvUtil;
                        s.GpuMemClockMHz = nvx.MemClockMHz; s.GpuTempSlowC = nvx.SlowdownC; s.GpuTempShutC = nvx.ShutdownC; s.GpuFanPct = nvx.FanPct;
                        s.GpuPState = nvx.PState; s.GpuPowerMaxW = nvx.PowerMaxW; s.GpuThrottle = nvx.Throttle; s.GpuName = nvx.Name;
                    }
                }
                else { nvW = nvClk = nvTemp = nvUtil = -1; }
                Power.Compose(s);
            }
            catch { }
        }

        // Temperature / usage / frequency / per-core / fans: each read at its interval from the settings, the samples in between reuse the last value; not read when neither the window nor the mini window is visible.
        // CPU temperature reads the ACPI thermal zone (one reading for the whole chip); fans read ASUS's ACPI WMI, only available when running as administrator.
        void ReadThermal(MemSnap s, double now)
        {
            try
            {
                Config cfg = Config.Cur;
                if (cfg.ShowThermal)
                {
                    Cores.StaleSec = Math.Max(6.0, 2.5 * Math.Max(cfg.ThermalMs, cfg.SampleMs) / 1000.0);
                    if (Due(now, ref nextThermal, cfg.ThermalMs / 1000.0))
                    {
                        double mx; double[] z;
                        if (Thermal.ReadZones(out mx, out z)) { cpuTemp = mx; zoneTemps = z; } else { cpuTemp = -1; zoneTemps = null; }
                        coreRd = Cores.Read();
                        if (coreRd == null) nextThermal = now + 0.75;          // The first read only sets a baseline; read again right away
                    }
                    s.CpuTempC = cpuTemp; s.ZoneTempC = zoneTemps;
                    if (coreRd != null) { s.CpuUtil = Math.Min(100.0, coreRd.Util); s.CpuFreqMHz = coreRd.FreqMHz; s.LogicalUtil = coreRd.LogUtil; s.LogicalFreq = coreRd.LogFreq; }
                    s.CorePowerW = Power.CoreW;                                  // From the "CPU power & battery" read; null when that item is turned off
                }
                else { cpuTemp = -1; zoneTemps = null; coreRd = null; }
                if (cfg.ShowFans)
                {
                    if (Due(now, ref nextFan, cfg.FanMs / 1000.0)) { int[] r; AsusFans.Read(out r); fanRpm = r; fanStatus = AsusFans.Status; }
                    s.Fan1Rpm = fanRpm[0]; s.Fan2Rpm = fanRpm[1]; s.Fan3Rpm = fanRpm[2]; s.FanStatus = fanStatus;
                }
                else { fanRpm = new int[] { -1, -1, -1 }; fanStatus = "Off in Settings"; s.FanStatus = fanStatus; }
            }
            catch { }
        }

        // Disk/network throughput: about 1–2 ms each time; only read when it is displayed
        void ReadIo(MemSnap s, double now)
        {
            try
            {
                Config cfg = Config.Cur;
                IoStats.StaleSec = Math.Max(6.0, 2.5 * Math.Max(cfg.IoMs, cfg.SampleMs) / 1000.0);
                if (Due(now, ref nextIo, cfg.IoMs / 1000.0)) { ioRd = IoStats.Read(); if (ioRd == null) nextIo = now + 0.75; }
                if (ioRd != null)
                {
                    s.DiskReadBps = ioRd.DiskReadBps; s.DiskWriteBps = ioRd.DiskWriteBps; s.DiskBusyPct = ioRd.DiskBusyPct;
                    s.NetRecvBps = ioRd.NetRecvBps; s.NetSentBps = ioRd.NetSentBps; s.NetName = ioRd.NetName;
                }
            }
            catch { }
        }

        public List<GpuUse> GpuTop(int n) { return Gpu.TopFrom(gpuProc, Procs, n, 8UL << 20); }

        // Linear growth rate of commit charge over the last 3 min (GB/min); returns 0 with too little data or too low linearity
        double CommitSlope()
        {
            List<double> t = new List<double>(), v = new List<double>();
            lock (hist)
            {
                int n = hist.Count;
                if (n < 8) return 0;
                DateTime last = hist[n - 1].Time;
                for (int i = n - 1; i >= 0; i--)
                {
                    double age = (last - hist[i].Time).TotalSeconds;
                    if (age > 180) break;
                    t.Add(-age); v.Add(hist[i].CommitGB);
                }
            }
            if (t.Count < 8) return 0;
            t.Reverse(); v.Reverse();
            if (t[t.Count - 1] - t[0] < 60) return 0;
            double r2; double sl = ProcessTable.Slope(t, v, 0, out r2);
            return r2 >= 0.5 ? sl : 0;
        }

        // Synchronous process table refresh for the self-test / cleaning (doesn't disturb the background thread's rhythm)
        public List<ProcRow> RefreshProcsNow()
        {
            List<ProcRow> nr; lock (tableLock) { nr = table.Refresh(Config.Cur.LeakMBPerMin); }
            if (nr != null) { Decorate(nr); Procs = nr; Interlocked.Increment(ref procStamp); }
            return Procs;
        }
    }
}
