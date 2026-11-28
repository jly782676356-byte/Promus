using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Promus
{
    // 后台采样线程:低优先级、固定节奏;窗口隐藏时自动降频。
    // 内存构成数据来自性能计数器(无需管理员),进程表来自一次 NtQuerySystemInformation。
    internal sealed class Sampler
    {
        public static readonly Sampler I = new Sampler();

        public volatile MemSnap Latest;
        public volatile List<ProcRow> Procs = new List<ProcRow>();
        public volatile FgInfo Fg = new FgInfo();
        public volatile bool UiVisible = true;
        public volatile bool ProcPageActive;
        public volatile bool PerfPageActive;
        public volatile bool IoWanted;             // 概览的 I/O 板块可见,或悬浮窗要显示磁盘/网络:才去读吞吐计数器       // 「性能」页可见:打开时慢项目(温度/风扇/NVML)马上各读一次
        public volatile bool GpuProcWanted;        // 概览/进程页可见,或悬浮窗开着显存行:才去读每进程显存
        public volatile bool UiActive = true;      // 本程序的窗口是否是当前活动窗口:不是的话(放在副屏上看着)降低刷新频率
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
        double cpuW = -1, coreW = -1;           // 上一次读到的 CPU 功耗(读取间隔比采样间隔长时,中间的采样点沿用它)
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

        // 演示模式:启动时先补满 15 分钟的历史,曲线一打开就是满的
        void DemoWarm()
        {
            foreach (MemSnap s in Demo.History(HistMax - 1)) { Evaluate(s); AddHist(s); }
        }

        public void Stop() { stop = true; wake.Set(); }
        public void Poke() { wake.Set(); }
        // 立即刷新(F5 / 改了监看设置):唤醒采样线程,并让进程表、显存排行、功耗这些"慢项目"马上各读一次
        public void RefreshAll() { kick = true; wake.Set(); }

        // 到点了吗:到点就把下次时间设成 间隔-0.25 秒 之后(留出线程唤醒的抖动,免得 1 秒的项目隔次才读)
        static bool Due(double now, ref double next, double sec)
        {
            if (now < next) return false;
            next = now + Math.Max(0.5, sec - 0.25);
            return true;
        }

        public HistPoint[] HistCopy() { lock (hist) { return hist.ToArray(); } }
        // 最近 n 个点(悬浮窗的趋势小图只要最近一分钟,没必要每秒拷贝整份历史)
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
                if (Demo.On) { CountersOk = true; return; }      // 演示模式不建真实的性能计数器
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
                if (!CountersOk) Log.Warn("性能计数器不可用(可能被禁用),备用/修改页数据将缺失。可在管理员命令行运行 lodctr /r 修复。");
            }
        }

        static double Rd(PerformanceCounter c)
        {
            if (c == null) return 0;
            try { return c.NextValue(); } catch { return 0; }
        }

        // 同步抓一份完整快照(清理前后对比也用它)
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

        // 物理内存压力分级:百分比和绝对量取更严的一个,再叠加"频繁换页"这个硬指标。提交量单独由 CommitLevel 表示
        static void Evaluate(MemSnap s)
        {
            double ap = s.AvailPct;
            double ag = s.Avail / 1073741824.0;
            int lv = ap >= 25 ? 0 : (ap >= 12 ? 1 : (ap >= 6 ? 2 : 3));
            int la = ag >= 4 ? 0 : (ag >= 2 ? 1 : (ag >= 1 ? 2 : 3));
            lv = Math.Max(lv, la);
            string reason = "可用 " + Fmt.Bytes(s.Avail) + "(" + ap.ToString("0") + "%)";
            if (s.HardFaultAvg >= 1000 && ap < 20 && lv < 2) { lv = 2; reason += ",硬错误 " + s.HardFaultAvg.ToString("0") + " 页/秒(频繁换页)"; }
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
                // 演示模式定格时(截图):时间不走,历史也不再变长,只把最后一个点换成当前的值(清理之后曲线末端跟着变)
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
                    // 刚变得可见 / 刚切到进程页 / 用户点了立即刷新:慢项目不用等下一个周期,马上读一次
                    bool vis = UiVisible, pp = ProcPageActive, pf = PerfPageActive;
                    if (kick || (vis && !wasVis) || (pp && !wasProcPage) || (pf && !wasPerf)) { kick = false; nextProc = 0; nextGpuProc = 0; nextNvml = 0; nextBat = 0; nextCpuPwr = 0; nextThermal = 0; nextFan = 0; nextIo = 0; }
                    wasVis = vis; wasProcPage = pp; wasPerf = pf;
                    List<ProcRow> rows = Procs;
                    bool refreshed = false;
                    // 每进程显存(显存占用排行):只在概览/进程页/悬浮窗显存行可见、且设置里开着时才读;放在进程表刷新之前,第一次刷新就能带上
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
                    // 用到才付费:窗口/悬浮窗都不可见(纯托盘)时不读 GPU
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
                catch (Exception ex) { Log.Warn("采样异常: " + ex.Message); }
                int ms = UiVisible ? Config.Cur.SampleMs : Math.Max(Config.Cur.HiddenMs, Config.Cur.SampleMs);
                wake.WaitOne(ms);
            }
        }

        // 显存(每秒读一次计数器,很轻);每进程显存只在进程页可见时每 3 秒读一次;NVML 默认关闭,开启后每 2 秒读一次
        void ReadGpu(MemSnap s, double now)
        {
            try
            {
                if (!gpuInit) { Gpu.Init(); gpuInit = true; }
                s.VramUsed = Gpu.ReadUsed(); s.VramTotal = Gpu.Total; s.VramOther = Gpu.Other;
            }
            catch { }
        }

        // 功耗:CPU 计数器约 2~3ms,电池和 NVML 不到 0.1ms;各自按设置里的间隔读,中间的采样点沿用上一次的值。
        // 窗口和悬浮窗都不可见时不读;"CPU 功耗与电池"和"GPU 功耗与温度"可以单独关。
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
                        else { cpuW = coreW = -1; nextCpuPwr = now + 0.75; }     // 第一次只是建立基准,马上补读一次
                        // 读一次能耗计数器要让系统去读每个核心的寄存器:空闲时 2~3 ms,整机忙时会到十几 ms。
                        // 读得慢就自动拉长下一次的间隔,把它占的 CPU 压在约 1% 单核以内(下次时间 ≥ 本次耗时 × 100)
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

        // 温度 / 占用 / 频率 / 逐核心 / 风扇:各自按设置里的间隔读,中间的采样点沿用上一次的值;窗口和悬浮窗都不可见时不读。
        // CPU 温度读的是 ACPI 热区(整颗芯片一个读数);风扇读 ASUS 的 ACPI WMI,只有管理员运行才读得到。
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
                        if (coreRd == null) nextThermal = now + 0.75;          // 第一次只是建立基准,马上补读一次
                    }
                    s.CpuTempC = cpuTemp; s.ZoneTempC = zoneTemps;
                    if (coreRd != null) { s.CpuUtil = Math.Min(100.0, coreRd.Util); s.CpuFreqMHz = coreRd.FreqMHz; s.LogicalUtil = coreRd.LogUtil; s.LogicalFreq = coreRd.LogFreq; }
                    s.CorePowerW = Power.CoreW;                                  // 来自"CPU 功耗与电池"那次读取;那项关掉时为 null
                }
                else { cpuTemp = -1; zoneTemps = null; coreRd = null; }
                if (cfg.ShowFans)
                {
                    if (Due(now, ref nextFan, cfg.FanMs / 1000.0)) { int[] r; AsusFans.Read(out r); fanRpm = r; fanStatus = AsusFans.Status; }
                    s.Fan1Rpm = fanRpm[0]; s.Fan2Rpm = fanRpm[1]; s.Fan3Rpm = fanRpm[2]; s.FanStatus = fanStatus;
                }
                else { fanRpm = new int[] { -1, -1, -1 }; fanStatus = "已在设置里关闭"; s.FanStatus = fanStatus; }
            }
            catch { }
        }

        // 磁盘/网络吞吐:每次约 1~2 ms;只在要显示时读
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

        // 最近 3 分钟提交量的线性增速(GB/分钟);数据不足或线性度太低返回 0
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

        // 供自检/清理使用的同步进程表刷新(不影响后台线程的节奏)
        public List<ProcRow> RefreshProcsNow()
        {
            List<ProcRow> nr; lock (tableLock) { nr = table.Refresh(Config.Cur.LeakMBPerMin); }
            if (nr != null) { Decorate(nr); Procs = nr; Interlocked.Increment(ref procStamp); }
            return Procs;
        }
    }
}
