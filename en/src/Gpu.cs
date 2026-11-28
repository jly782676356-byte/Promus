using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Promus
{
    // VRAM: the total is read from the value the graphics driver writes to the registry, usage from the system "GPU Adapter Memory" counter (same source as Task Manager);
    // per-process VRAM comes from the "GPU Process Memory" counter (only read while the Processes page is visible). Everything is read-only; the driver is never touched.
    internal static class Gpu
    {
        static PerformanceCounter[] adapters = new PerformanceCounter[0];
        static bool inited;
        public static ulong Total;
        public static bool Ok;

        public static void Init()
        {
            if (inited) return;
            inited = true;
            if (Demo.On) { Total = Demo.VramTotal; Ok = Demo.VramCounters; return; }
            try { Total = ReadTotal(); } catch { }
            try
            {
                PerformanceCounterCategory cat = new PerformanceCounterCategory("GPU Adapter Memory");
                List<PerformanceCounter> l = new List<PerformanceCounter>();
                foreach (string inst in cat.GetInstanceNames())
                {
                    try { PerformanceCounter c = new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", inst, true); c.NextValue(); l.Add(c); }
                    catch { }
                }
                adapters = l.ToArray();
                Ok = adapters.Length > 0;
            }
            catch { }
            // If "used" can't be read (the system lacks the counter, or it is broken), treat it as no VRAM info: the UI shows "no graphics card info" instead of "used 0"
            if (!Ok) Total = 0;
        }

        // Take the largest dedicated VRAM usage among the GPUs (the dGPU is far above the iGPU); usage on the other adapters (iGPU/virtual) is summed into Other
        public static ulong Other;
        public static ulong ReadUsed()
        {
            if (Demo.On) return Demo.VramUsed(out Other);
            double best = 0, sum = 0;
            foreach (PerformanceCounter c in adapters)
            {
                try { double v = c.NextValue(); sum += v; if (v > best) best = v; } catch { }
            }
            Other = (ulong)Math.Max(0, sum - best);
            return (ulong)best;
        }

        static ulong ReadTotal()
        {
            ulong best = 0;
            using (RegistryKey cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
            {
                if (cls == null) return 0;
                foreach (string name in cls.GetSubKeyNames())
                {
                    if (name.Length != 4) continue;
                    using (RegistryKey k = cls.OpenSubKey(name))
                    {
                        if (k == null) continue;
                        object v = k.GetValue("HardwareInformation.qwMemorySize");
                        ulong x = 0;
                        if (v is long) x = (ulong)(long)v;
                        else if (v is int) x = (ulong)(uint)(int)v;
                        else if (v is byte[] && ((byte[])v).Length >= 8) x = BitConverter.ToUInt64((byte[])v, 0);
                        if (x > best) best = x;
                    }
                }
            }
            return best;
        }

        // VRAM used by each process (bytes); instance names look like "pid_1234_luid_0x00000000_0x00014F9F_phys_0".
        // Measured as Local Usage (the part resident in VRAM): in tests the sum of per-process Local is close to what the card itself reports as used,
        // while the sum of Dedicated Usage is about 1.7× that (shared surfaces are counted again for every process that opens them; dwm once even reported 34GB).
        // Use only the adapter with the largest total (the dGPU); don't mix in the iGPU or virtual display adapters.
        public static int ProcReads;           // For the self-test: number of reads
        public static Dictionary<int, ulong> ReadPerProcess()
        {
            ProcReads++;
            Dictionary<int, ulong> best = new Dictionary<int, ulong>();
            if (Demo.On) { Demo.VramSplit(best, null); return best; }
            try
            {
                PerformanceCounterCategory cat = new PerformanceCounterCategory("GPU Process Memory");
                InstanceDataCollectionCollection all = cat.ReadCategory();
                string counter = all.Contains("Local Usage") ? "Local Usage" : (all.Contains("Dedicated Usage") ? "Dedicated Usage" : null);
                if (counter == null) return best;
                Dictionary<string, Dictionary<int, ulong>> byLuid = new Dictionary<string, Dictionary<int, ulong>>();
                Dictionary<string, ulong> total = new Dictionary<string, ulong>();
                foreach (InstanceData id in all[counter].Values)
                {
                    string n = id.InstanceName;
                    if (!n.StartsWith("pid_")) continue;
                    int e1 = n.IndexOf('_', 4), l1 = n.IndexOf("_luid_", StringComparison.Ordinal), p1 = n.IndexOf("_phys_", StringComparison.Ordinal);
                    int pid;
                    if (e1 < 0 || l1 < 0 || p1 < l1 || !int.TryParse(n.Substring(4, e1 - 4), out pid)) continue;
                    string luid = n.Substring(l1 + 6, p1 - l1 - 6);
                    ulong v = (ulong)Math.Max(0L, id.RawValue);
                    Dictionary<int, ulong> m;
                    if (!byLuid.TryGetValue(luid, out m)) { m = new Dictionary<int, ulong>(); byLuid[luid] = m; total[luid] = 0; }
                    ulong cur; m.TryGetValue(pid, out cur);
                    m[pid] = cur + v; total[luid] += v;
                }
                ulong top = 0;
                foreach (KeyValuePair<string, ulong> kv in total) if (kv.Value >= top) { top = kv.Value; best = byLuid[kv.Key]; }
            }
            catch { }
            return best;
        }

        // Ranking merged by app name (chrome ×28 becomes one row); entries under minBytes are not listed
        public static List<GpuUse> TopFrom(Dictionary<int, ulong> gp, List<ProcRow> rows, int n, ulong minBytes)
        {
            List<GpuUse> res = new List<GpuUse>();
            if (gp == null || gp.Count == 0) return res;
            Dictionary<int, string> names = new Dictionary<int, string>();
            if (rows != null) foreach (ProcRow r in rows) names[r.Pid] = r.Name;
            Dictionary<string, GpuUse> g = new Dictionary<string, GpuUse>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<int, ulong> kv in gp)
            {
                if (kv.Value < minBytes) continue;
                string nm;
                if (!names.TryGetValue(kv.Key, out nm)) nm = "PID " + kv.Key;
                GpuUse u;
                if (!g.TryGetValue(nm, out u)) { u = new GpuUse(); u.Name = nm; g[nm] = u; }
                u.Bytes += kv.Value; u.Count++;
            }
            res.AddRange(g.Values);
            res.Sort(delegate(GpuUse x, GpuUse y) { return y.Bytes.CompareTo(x.Bytes); });
            if (res.Count > n) res.RemoveRange(n, res.Count - n);
            return res;
        }

        // "python 13.1 GB · chrome×28 0.9 GB"
        public static string TopText(List<GpuUse> l, int n, bool stripExe)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < Math.Min(n, l.Count); i++)
            {
                string nm = l[i].Name;
                if (stripExe && nm.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) nm = nm.Substring(0, nm.Length - 4);
                if (i > 0) sb.Append(" · ");
                sb.Append(nm); if (l[i].Count > 1) sb.Append("×").Append(l[i].Count);
                sb.Append(" ").Append(Fmt.Bytes(l[i].Bytes));
            }
            return sb.ToString();
        }
    }

    internal sealed class GpuUse
    {
        public string Name = ""; public int Count; public ulong Bytes;
    }
    // Extra NVML readings for the Performance page: memory clock, slowdown temperature, fan, P-state, throttle reasons, power limit, GPU name
    internal sealed class NvmlExtra
    {
        public string Name = "";
        public int MemClockMHz = -1, SlowdownC = -1, ShutdownC = -1, FanPct = -1, PState = -1, PowerMaxW = -1;
        public ulong Throttle;
    }

    // NVIDIA power/clock/temperature/utilization (NVML, same source as nvidia-smi, read-only). Can be turned off in Settings ("GPU power and temperature").
    internal static class Nvml
    {
        delegate int FInit();
        delegate int FHandle(uint idx, out IntPtr dev);
        delegate int FU32(IntPtr dev, out uint val);
        delegate int FClock(IntPtr dev, int type, out uint mhz);
        delegate int FTemp(IntPtr dev, int sensor, out uint c);
        delegate int FUtil(IntPtr dev, out NvUtil u);
        delegate int FU64(IntPtr dev, out ulong val);
        delegate int FName(IntPtr dev, System.Text.StringBuilder name, uint len);
        delegate int FRange(IntPtr dev, out uint min, out uint max);

        [StructLayout(LayoutKind.Sequential)]
        struct NvUtil { public uint Gpu, Memory; }

        static bool tried, ok;
        static IntPtr dev;
        static FU32 fPower;
        static FClock fClock;
        static FTemp fTemp;
        static FUtil fUtil;
        static FU64 fThrottle; static FU32 fFan, fPState; static FTemp fThresh; static FName fName; static FRange fRange;
        static bool staticRead; static string cacheName = ""; static int cacheSlow = -1, cacheShut = -1, cachePowerMax = -1;

        public static bool Available { get { return ok; } }

        static T Fn<T>(IntPtr lib, string name) where T : class
        {
            IntPtr p = Native.GetProcAddress(lib, name);
            return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        public static void Init()
        {
            if (tried) return;
            tried = true;
            if (Demo.On) { ok = Demo.HasNvml; return; }       // Demo mode: don't load nvml.dll; profiles without an NVIDIA GPU = the same as nvml.dll not being found on a real machine
            try
            {
                string path = Path.Combine(Environment.SystemDirectory, "nvml.dll");
                if (!File.Exists(path)) path = @"C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll";
                if (!File.Exists(path)) return;
                IntPtr lib = Native.LoadLibrary(path);
                if (lib == IntPtr.Zero) return;
                FInit init = Fn<FInit>(lib, "nvmlInit_v2");
                FHandle h = Fn<FHandle>(lib, "nvmlDeviceGetHandleByIndex_v2");
                fPower = Fn<FU32>(lib, "nvmlDeviceGetPowerUsage");
                fClock = Fn<FClock>(lib, "nvmlDeviceGetClockInfo");
                fTemp = Fn<FTemp>(lib, "nvmlDeviceGetTemperature");
                fUtil = Fn<FUtil>(lib, "nvmlDeviceGetUtilizationRates");
                fThrottle = Fn<FU64>(lib, "nvmlDeviceGetCurrentClocksThrottleReasons") ?? Fn<FU64>(lib, "nvmlDeviceGetCurrentClocksEventReasons");
                fFan = Fn<FU32>(lib, "nvmlDeviceGetFanSpeed");
                fPState = Fn<FU32>(lib, "nvmlDeviceGetPerformanceState");
                fThresh = Fn<FTemp>(lib, "nvmlDeviceGetTemperatureThreshold");
                fName = Fn<FName>(lib, "nvmlDeviceGetName");
                fRange = Fn<FRange>(lib, "nvmlDeviceGetPowerManagementLimitConstraints");
                if (init == null || h == null) return;
                if (init() != 0) return;
                if (h(0, out dev) != 0) return;
                ok = true;
            }
            catch { ok = false; }
        }

        // Extra readings (read-only). Name / slowdown temperature / power limit are read once; on laptops NVML usually can't read the fan (returns not supported), so FanPct stays -1
        public static bool ReadMore(NvmlExtra x)
        {
            if (!ok) return false;
            if (Demo.On) { Demo.NvmlMore(x); return true; }
            try
            {
                if (!staticRead)
                {
                    staticRead = true;
                    if (fName != null) { System.Text.StringBuilder sb = new System.Text.StringBuilder(96); if (fName(dev, sb, 96) == 0) cacheName = sb.ToString(); }
                    uint t;
                    if (fThresh != null) { if (fThresh(dev, 1, out t) == 0) cacheSlow = (int)t; if (fThresh(dev, 0, out t) == 0) cacheShut = (int)t; }
                    uint lo, hi;
                    if (fRange != null && fRange(dev, out lo, out hi) == 0) cachePowerMax = (int)Math.Round(hi / 1000.0);
                }
                x.Name = cacheName; x.SlowdownC = cacheSlow; x.ShutdownC = cacheShut; x.PowerMaxW = cachePowerMax;
                uint v;
                if (fClock != null && fClock(dev, 2, out v) == 0) x.MemClockMHz = (int)v;
                if (fFan != null && fFan(dev, out v) == 0) x.FanPct = (int)v;
                if (fPState != null && fPState(dev, out v) == 0) x.PState = (int)v;
                ulong r;
                if (fThrottle != null && fThrottle(dev, out r) == 0) x.Throttle = r;
                return true;
            }
            catch { return false; }
        }

        // Throttle reasons (NVML bits): see nvmlClocksThrottleReason* in nvml.h
        public static bool ThrottleActive(ulong r) { return (r & (0x4UL | 0x8UL | 0x20UL | 0x40UL | 0x80UL)) != 0; }
        public static string ThrottleText(ulong r)
        {
            if (r == 0) return "None (full speed)";
            string[] names = { "Idle (no load)", "App-set clocks", "SW power cap", "HW slowdown", "Sync boost", "SW thermal slowdown", "HW thermal slowdown", "HW power brake", "Display clock setting" };
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < names.Length; i++)
                if ((r & (1UL << i)) != 0) { if (sb.Length > 0) sb.Append(" + "); sb.Append(names[i]); }
            return sb.Length > 0 ? sb.ToString() : "0x" + r.ToString("X");
        }

        public static int Reads;               // For the self-test: number of reads
        public static bool Read(out int watts, out int clockMHz, out int tempC, out int util)
        {
            Reads++;
            watts = clockMHz = tempC = util = -1;
            if (!ok) return false;
            if (Demo.On) { Demo.Nvml(out watts, out clockMHz, out tempC, out util); return true; }
            try
            {
                uint v;
                if (fPower != null && fPower(dev, out v) == 0) watts = (int)Math.Round(v / 1000.0);
                if (fClock != null && fClock(dev, 0, out v) == 0) clockMHz = (int)v;
                if (fTemp != null && fTemp(dev, 0, out v) == 0) tempC = (int)v;
                NvUtil u;
                if (fUtil != null && fUtil(dev, out u) == 0) util = (int)u.Gpu;
                return true;
            }
            catch { return false; }
        }
    }
}
