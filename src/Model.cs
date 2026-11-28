using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Promus
{
    internal sealed class MemSnap
    {
        public DateTime Time;
        public ulong Total, Avail, InUse, Standby, StandbyCore, StandbyNormal, StandbyReserve, Modified, Free;
        public ulong CommitTotal, CommitLimit, CommitPeak, SystemCache, KernelPaged, KernelNonpaged, Compressed;
        public uint Handles, Processes, Threads;
        public double PagesInput, PagesOutput, PageReads, PageFaults, HardFaultAvg;
        public bool CountersOk;
        public int Level;           // 0 充裕 1 正常 2 紧张 3 危急
        public string Reason = "";

        // 提交量风险校准(CommitRisk 填写):页面文件是否系统管理、还能自动扩多少、增速与耗尽时间
        public int CommitLevelAdj = -1;
        public bool PagefileAuto;
        public double PagefileUsedPct;
        public ulong PagefileAlloc, DiskFree, ExpandBytes;
        public double CommitSlopeGBMin;
        public double CommitEtaMin = -1;       // 按当前增速触及"现有"提交上限还要几分钟;-1 = 没有明显增长
        public double CommitEtaExpMin = -1;    // 含页面文件自动扩容后
        // 显存与(可选)NVIDIA 读数
        public ulong VramUsed, VramTotal, VramOther;     // Other = 核显/虚拟适配器上的占用(验证"改成核显偏好"有没有生效)
        public int GpuPowerW = -1, GpuClockMHz = -1, GpuTempC = -1, GpuUtil = -1;
        // 功耗(瓦;-1 = 读不到):CPU 封装及其中核心合计;整机只有"用电池"时才读得到;其他 = 整机 - CPU - GPU
        public double CpuW = -1, CpuCoreW = -1, SysW = -1, OtherW = -1, BatRateW;
        public bool BatPresent, AcOnline, BatCharging, BatDischarging, BatKnown;     // BatKnown = 这一刻读过电池(关掉"CPU 功耗与电池"时为 false)
        public int BatPct = -1;
        // 温度 / 风扇 / 逐核心(-1 或 null = 读不到)。CPU 温度来自 ACPI 热区(整颗芯片一个读数,没有逐核心温度)
        public double CpuTempC = -1;
        public double[] ZoneTempC;                       // 每个热区的温度
        public int Fan1Rpm = -1, Fan2Rpm = -1, Fan3Rpm = -1;   // CPU / GPU / 中置风扇;读不到的原因见 FanStatus
        public string FanStatus = "";
        public double CpuUtil = -1, CpuFreqMHz = -1;     // 整颗 CPU 占用(封顶 100)与平均实际频率
        public double[] LogicalUtil, LogicalFreq;        // 每个逻辑处理器的占用(%)与实际频率(MHz)
        public double[] CorePowerW;                      // 每个物理核心的功耗(W;没读到的核心为 -1)
        public int GpuMemClockMHz = -1, GpuTempSlowC = -1, GpuTempShutC = -1, GpuFanPct = -1, GpuPState = -1, GpuPowerMaxW = -1;
        public ulong GpuThrottle;                        // NVML 降速原因位
        public string GpuName = "";
        // 磁盘与网络吞吐(字节/秒;-1 = 没读到)、开机时长
        public double DiskReadBps = -1, DiskWriteBps = -1, DiskBusyPct = -1, NetRecvBps = -1, NetSentBps = -1;
        public string NetName = "";
        public ulong UptimeMs;

        public double AvailPct { get { return Total == 0 ? 0 : 100.0 * Avail / Total; } }
        public double UsedPct { get { return Total == 0 ? 0 : 100.0 * (Total - Avail) / Total; } }
        public double CommitPct { get { return CommitLimit == 0 ? 0 : 100.0 * CommitTotal / CommitLimit; } }
        public double StandbyPct { get { return Total == 0 ? 0 : 100.0 * Standby / Total; } }
        public double ModifiedPct { get { return Total == 0 ? 0 : 100.0 * Modified / Total; } }

        public static string LevelName(int lv)
        {
            switch (lv) { case 0: return "充裕"; case 1: return "正常"; case 2: return "紧张"; default: return "危急"; }
        }
        public string LevelText { get { return LevelName(Level); } }

        // 提交压力与物理压力是两回事:清理缓存只能缓解前者(物理),对提交量无效
        public int CommitLevel
        {
            get
            {
                if (CommitLevelAdj >= 0) return CommitLevelAdj;
                double c = CommitPct; return c >= 90 ? 3 : (c >= 80 ? 2 : (c >= 70 ? 1 : 0));
            }
        }
    }

    internal struct HistPoint
    {
        public DateTime Time;
        public double Used, Commit, Standby, Modified, Hf, CommitGB, LimitGB;
        public double CpuW, GpuW, SysW;      // 瓦;-1 = 当时没读
        public double CpuTemp, GpuTemp, Fan1, Fan2, CpuUtil, CpuFreq, GpuUtil, GpuClk, GpuMemUsedGB, DiskMBs, NetMBs;     // -1 = 当时没读
        public int Level;
    }

    internal sealed class ProcRow
    {
        public int Pid, ParentPid, Threads, Handles, Session;
        public string Name = "";
        public long CreateTime;
        public ulong WS, PrivWS, Commit, PeakWS, PageFaults;
        public double PfPerSec, CpuPct, IdleSecs;
        public double LeakSlope;    // MB/分钟(最近一段时间私有提交的线性趋势)
        public bool Leak;
        public bool Foreground, Protected, UiSensitive, IsGame, HasRule;
        public double HandleSlope;       // 句柄数线性趋势(个/分钟)
        public bool HandleLeak, HandleHog;
        public double BusySecs;          // 连续占满约一个核心的秒数
        public long Delta60;             // 最近约 60 秒私有提交的变化(字节,可为负)
        public ulong VramBytes;          // 专用显存占用(读不到为 0)
    }

    // 解析 NtQuerySystemInformation(SystemProcessInformation):一次系统调用拿到全部进程,
    // 比逐个 OpenProcess + GetProcessMemoryInfo 便宜得多,也不会触碰受保护进程
    internal sealed class ProcessTable
    {
        IntPtr buf = IntPtr.Zero;
        int cap = 0;
        readonly Dictionary<int, Hist> hist = new Dictionary<int, Hist>();
        readonly Stopwatch sw = Stopwatch.StartNew();
        double lastAt = -1;
        public ulong CompressedBytes;

        // 泄漏判定参数(默认:每 10 秒一个样本、至少 18 个样本=3 分钟、累计增长≥25MB);自检里会调小以便快速验证
        internal static double SampleEveryS = 10;
        internal static int MinSamples = 18;
        internal static double MinGrowthMB = 25;
        // 句柄泄漏判定:增长 ≥ 40 个/分钟、线性度高、累计 ≥ 400 个;绝对量 ≥ 10 万算"句柄过多"(正常进程通常 < 1 万)
        internal static double HandleSlopeMin = 40;
        internal static double HandleGrowthMin = 400;
        internal static int HandleHogAt = 100000;

        sealed class Hist
        {
            public long Create;
            public ulong LastCpu, LastPf;
            public double IdleSecs, LastSample, Slope;
            public bool Suspect, HSuspect;
            public double HSlope, BusySecs;
            public readonly List<double> T = new List<double>();
            public readonly List<double> V = new List<double>();
            public readonly List<double> H = new List<double>();
        }

        void Alloc(int size)
        {
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            buf = Marshal.AllocHGlobal(size);
            cap = size;
        }

        // 最小二乘:以分钟为 x、MB 为 y,返回斜率,并给出 R²
        internal static double Slope(List<double> t, List<double> v, int from, out double r2)
        {
            r2 = 0;
            int n = t.Count - from;
            if (n < 3) return 0;
            double sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0;
            for (int i = from; i < t.Count; i++)
            {
                double x = t[i] / 60.0, y = v[i];
                sx += x; sy += y; sxx += x * x; sxy += x * y; syy += y * y;
            }
            double den = n * sxx - sx * sx;
            if (Math.Abs(den) < 1e-9) return 0;
            double slope = (n * sxy - sx * sy) / den;
            double denY = n * syy - sy * sy;
            if (denY > 1e-9)
            {
                double cov = n * sxy - sx * sy;
                r2 = (cov * cov) / (den * denY);
            }
            return slope;
        }

        public List<ProcRow> Refresh(int leakMBPerMin)
        {
            if (Demo.On) return Demo.Rows(leakMBPerMin, out CompressedBytes);     // 演示模式:假进程表
            int ret = 0;
            bool got = false;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                if (cap == 0) Alloc(1 << 20);
                int st = Native.NtQuerySystemInformation(5, buf, cap, out ret);
                if (st == unchecked((int)0xC0000004)) { Alloc(Math.Max(ret + (1 << 16), cap * 2)); continue; }
                if (st < 0) return null;
                got = true;
                break;
            }
            if (!got) return null;      // 8 次都说缓冲区不够:不要去解析一块没填过的内存

            double now = sw.Elapsed.TotalSeconds;
            double dt = lastAt < 0 ? 0 : now - lastAt;
            lastAt = now;
            List<ProcRow> rows = new List<ProcRow>(400);
            HashSet<int> seen = new HashSet<int>();
            int off = 0;
            ulong compressed = 0;

            for (; ; )
            {
                IntPtr p = IntPtr.Add(buf, off);
                int next = Marshal.ReadInt32(p, 0);
                int pid = (int)Marshal.ReadIntPtr(p, 0x50).ToInt64();
                if (pid != 0)
                {
                    ProcRow r = new ProcRow();
                    r.Pid = pid;
                    r.ParentPid = (int)Marshal.ReadIntPtr(p, 0x58).ToInt64();
                    r.Threads = Marshal.ReadInt32(p, 4);
                    r.PrivWS = (ulong)Marshal.ReadInt64(p, 0x08);
                    r.CreateTime = Marshal.ReadInt64(p, 0x20);
                    ulong cpu = (ulong)Marshal.ReadInt64(p, 0x28) + (ulong)Marshal.ReadInt64(p, 0x30);
                    int nameLen = (ushort)Marshal.ReadInt16(p, 0x38);
                    IntPtr nameBuf = Marshal.ReadIntPtr(p, 0x40);
                    r.Name = (nameBuf == IntPtr.Zero || nameLen == 0) ? (pid == 4 ? "System" : "?") : Marshal.PtrToStringUni(nameBuf, nameLen / 2);
                    r.Handles = Marshal.ReadInt32(p, 0x60);
                    r.Session = Marshal.ReadInt32(p, 0x64);
                    r.PageFaults = (uint)Marshal.ReadInt32(p, 0x80);
                    r.PeakWS = (ulong)Marshal.ReadInt64(p, 0x88);
                    r.WS = (ulong)Marshal.ReadInt64(p, 0x90);
                    r.Commit = (ulong)Marshal.ReadInt64(p, 0xC8);

                    Hist h;
                    if (!hist.TryGetValue(pid, out h) || h.Create != r.CreateTime)
                    {
                        h = new Hist(); h.Create = r.CreateTime; h.LastCpu = cpu; h.LastPf = r.PageFaults; h.LastSample = -100;
                        hist[pid] = h;
                    }
                    else if (dt > 0.2)
                    {
                        double cpuSec = (cpu >= h.LastCpu ? (cpu - h.LastCpu) : 0) * 1e-7;
                        r.CpuPct = Math.Min(100.0 * Sys.Cores, 100.0 * cpuSec / dt / Sys.Cores);
                        r.PfPerSec = (r.PageFaults >= h.LastPf ? (r.PageFaults - h.LastPf) : 0) / dt;
                        if (r.CpuPct < 0.5) h.IdleSecs += dt; else h.IdleSecs = 0;
                        if (r.CpuPct * Sys.Cores / 100.0 >= 0.9) h.BusySecs += dt; else h.BusySecs = 0;   // 满核 = 至少约 0.9 个核心在忙
                        h.LastCpu = cpu; h.LastPf = r.PageFaults;
                    }
                    r.IdleSecs = h.IdleSecs; r.BusySecs = h.BusySecs;

                    // 每 10 秒记一个私有提交样本,保留最近 20 分钟;至少 3 分钟的样本后才做趋势判断
                    if (now - h.LastSample >= SampleEveryS)
                    {
                        h.T.Add(now); h.V.Add(r.Commit / 1048576.0); h.H.Add(r.Handles); h.LastSample = now;
                        // 只保留最近 64 个样本(约 10 分钟):趋势判断只用最近 60 个,更早的没有用,还能省内存
                        if (h.T.Count > 64) { h.T.RemoveAt(0); h.V.RemoveAt(0); h.H.RemoveAt(0); }
                        if (h.T.Count >= MinSamples)
                        {
                            int from = Math.Max(0, h.T.Count - 60);
                            double r2; double sl = Slope(h.T, h.V, from, out r2);
                            double growth = h.V[h.V.Count - 1] - h.V[from];
                            h.Slope = sl;
                            h.Suspect = sl >= leakMBPerMin && r2 >= 0.8 && growth >= MinGrowthMB;
                            double hr2; double hs = Slope(h.T, h.H, from, out hr2);
                            double hg = h.H[h.H.Count - 1] - h.H[from];
                            h.HSlope = hs;
                            h.HSuspect = hs >= HandleSlopeMin && hr2 >= 0.8 && hg >= HandleGrowthMin;
                        }
                    }
                    r.LeakSlope = h.Slope; r.Leak = h.Suspect;
                    r.HandleSlope = h.HSlope; r.HandleLeak = h.HSuspect; r.HandleHog = r.Handles >= HandleHogAt;
                    // 最近约 60 秒的提交变化:找最后一个"早于 60 秒前"的样本(没有就用最早的一个)
                    if (h.T.Count > 0)
                    {
                        int bi = 0;
                        for (int k = h.T.Count - 1; k >= 0; k--) if (h.T[k] <= now - 60) { bi = k; break; }
                        r.Delta60 = (long)((r.Commit / 1048576.0 - h.V[bi]) * 1048576.0);
                    }

                    if (r.Name == "Memory Compression") compressed = r.WS;
                    seen.Add(pid);
                    rows.Add(r);
                }
                if (next == 0) break;
                off += next;
            }
            CompressedBytes = compressed;

            List<int> dead = null;
            foreach (int k in hist.Keys) if (!seen.Contains(k)) { if (dead == null) dead = new List<int>(); dead.Add(k); }
            if (dead != null) foreach (int k in dead) hist.Remove(k);
            return rows;
        }
    }
}
