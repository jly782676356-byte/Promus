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
        public int Level;           // 0 Plenty 1 Normal 2 Tight 3 Critical
        public string Reason = "";

        // Commit charge risk calibration (filled in by CommitRisk): whether the page file is system-managed, how much more it can auto-grow, growth rate and time to exhaustion
        public int CommitLevelAdj = -1;
        public bool PagefileAuto;
        public double PagefileUsedPct;
        public ulong PagefileAlloc, DiskFree, ExpandBytes;
        public double CommitSlopeGBMin;
        public double CommitEtaMin = -1;       // Minutes until the "current" commit limit is reached at the current growth rate; -1 = no significant growth
        public double CommitEtaExpMin = -1;    // Including page file auto-growth
        // VRAM and (optional) NVIDIA readings
        public ulong VramUsed, VramTotal, VramOther;     // Other = usage on the iGPU / virtual adapters (to verify that "switch to iGPU preference" took effect)
        public int GpuPowerW = -1, GpuClockMHz = -1, GpuTempC = -1, GpuUtil = -1;
        // Power (watts; -1 = unavailable): CPU package and the total of its cores; whole-system power is only readable "on battery"; Other = system - CPU - GPU
        public double CpuW = -1, CpuCoreW = -1, SysW = -1, OtherW = -1, BatRateW;
        public bool BatPresent, AcOnline, BatCharging, BatDischarging, BatKnown;     // BatKnown = the battery was read this time (false when "CPU power & battery" is turned off)
        public int BatPct = -1;
        // Temperature / fans / per-core (-1 or null = unavailable). CPU temperature comes from the ACPI thermal zone (one reading for the whole chip, no per-core temperatures)
        public double CpuTempC = -1;
        public double[] ZoneTempC;                       // Temperature of each thermal zone
        public int Fan1Rpm = -1, Fan2Rpm = -1, Fan3Rpm = -1;   // CPU / GPU / middle fan; see FanStatus for why they cannot be read
        public string FanStatus = "";
        public double CpuUtil = -1, CpuFreqMHz = -1;     // Whole-CPU usage (capped at 100) and average actual frequency
        public double[] LogicalUtil, LogicalFreq;        // Per-logical-processor usage (%) and actual frequency (MHz)
        public double[] CorePowerW;                      // Per-physical-core power (W; -1 for cores that were not read)
        public int GpuMemClockMHz = -1, GpuTempSlowC = -1, GpuTempShutC = -1, GpuFanPct = -1, GpuPState = -1, GpuPowerMaxW = -1;
        public ulong GpuThrottle;                        // NVML throttle reason bits
        public string GpuName = "";
        // Disk and network throughput (bytes/s; -1 = not read), uptime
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
            switch (lv) { case 0: return "Plenty"; case 1: return "Normal"; case 2: return "Tight"; default: return "Critical"; }
        }
        public string LevelText { get { return LevelName(Level); } }

        // Commit pressure and physical pressure are different things: clearing caches only relieves the physical one and does nothing for commit charge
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
        public double CpuW, GpuW, SysW;      // Watts; -1 = not read at the time
        public double CpuTemp, GpuTemp, Fan1, Fan2, CpuUtil, CpuFreq, GpuUtil, GpuClk, GpuMemUsedGB, DiskMBs, NetMBs;     // -1 = not read at the time
        public int Level;
    }

    internal sealed class ProcRow
    {
        public int Pid, ParentPid, Threads, Handles, Session;
        public string Name = "";
        public long CreateTime;
        public ulong WS, PrivWS, Commit, PeakWS, PageFaults;
        public double PfPerSec, CpuPct, IdleSecs;
        public double LeakSlope;    // MB/min (linear trend of private commit over the recent period)
        public bool Leak;
        public bool Foreground, Protected, UiSensitive, IsGame, HasRule;
        public double HandleSlope;       // Linear trend of the handle count (per minute)
        public bool HandleLeak, HandleHog;
        public double BusySecs;          // Seconds spent continuously using about one full core
        public long Delta60;             // Change in private commit over the last ~60 s (bytes, may be negative)
        public ulong VramBytes;          // Dedicated VRAM usage (0 if unavailable)
    }

    // Parses NtQuerySystemInformation(SystemProcessInformation): one system call gets every process,
    // much cheaper than OpenProcess + GetProcessMemoryInfo one by one, and it never touches protected processes
    internal sealed class ProcessTable
    {
        IntPtr buf = IntPtr.Zero;
        int cap = 0;
        readonly Dictionary<int, Hist> hist = new Dictionary<int, Hist>();
        readonly Stopwatch sw = Stopwatch.StartNew();
        double lastAt = -1;
        public ulong CompressedBytes;

        // Leak detection parameters (default: one sample every 10 s, at least 18 samples = 3 min, total growth ≥ 25 MB); the self-test lowers them to verify quickly
        internal static double SampleEveryS = 10;
        internal static int MinSamples = 18;
        internal static double MinGrowthMB = 25;
        // Handle leak detection: growth ≥ 40/min, highly linear, total ≥ 400; an absolute count ≥ 100,000 counts as "too many handles" (normal processes are usually < 10,000)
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

        // Least squares: minutes as x, MB as y; returns the slope and also gives R²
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
            if (Demo.On) return Demo.Rows(leakMBPerMin, out CompressedBytes);     // Demo mode: fake process table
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
            if (!got) return null;      // Buffer too small all 8 times: don't parse memory that was never filled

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
                        if (r.CpuPct * Sys.Cores / 100.0 >= 0.9) h.BusySecs += dt; else h.BusySecs = 0;   // Pegged = at least about 0.9 of a core busy
                        h.LastCpu = cpu; h.LastPf = r.PageFaults;
                    }
                    r.IdleSecs = h.IdleSecs; r.BusySecs = h.BusySecs;

                    // Record a private commit sample every 10 s and keep the last 20 min; only judge the trend after at least 3 min of samples
                    if (now - h.LastSample >= SampleEveryS)
                    {
                        h.T.Add(now); h.V.Add(r.Commit / 1048576.0); h.H.Add(r.Handles); h.LastSample = now;
                        // Keep only the latest 64 samples (about 10 min): the trend uses only the latest 60, older ones are useless, and this saves memory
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
                    // Commit change over the last ~60 s: find the last sample "older than 60 s" (or the oldest one if there is none)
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
