using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Promus
{
    internal sealed class BatInfo
    {
        public bool Present, Ac, Charging, Discharging;
        public double RateW;          // Battery power: positive when charging, negative when discharging; 0 = neither, or unavailable
        public int Pct = -1;          // Remaining charge percentage
        public uint MaxMWh, RemMWh;
    }

    // Power readings, all read-only, no driver installed:
    //   CPU — Windows' "Energy Meter" performance counter (Windows itself reads the CPU's RAPL energy registers; both Intel and AMD have them);
    //   Battery — CallNtPowerInformation(SystemBatteryState), Rate in milliwatts, negative when discharging (same source as WMI's BatteryStatus);
    //   GPU — NVIDIA NVML (see Nvml.Read).
    // Whole-system power is only available "on battery, unplugged" (battery discharge rate = system draw); when plugged in Windows doesn't provide this number, and we don't guess.
    internal static class Power
    {
        // ---------------- CPU ----------------
        static bool cpuInit;
        static PerformanceCounterCategory cat;
        static Dictionary<string, CounterSample> prev = new Dictionary<string, CounterSample>();
        static DateTime prevAt = DateTime.MinValue;
        public static bool CpuOk;
        public static double StaleSec = 6;     // If two reads are further apart than this, the difference is a long-term average and is discarded; the sampler raises it when reads are slow (long intervals)
        public static int CpuReads;            // For the self-test: number of reads
        public static volatile double[] CoreW;  // Per-physical-core power (W), ordered by core number; result of the latest successful read
        static int cpuFails; static bool cpuDead;
        static int noPkg;                       // Several reads in a row found no "package" power instance (virtual machine / CPU without RAPL)

        // Read all instances at once (about 1 ms); Power is an "average"-type counter, computed from the difference between two samples.
        // pkgW = whole package; coreW = sum of the cores (-1 when there are no core instances); the difference = the "uncore" part (iGPU / memory controller / interconnect, etc.)
        public static bool ReadCpu(out double pkgW, out double coreW)
        {
            pkgW = coreW = -1;
            if (Demo.On)
            {
                CpuReads++;
                double[] per; Demo.CpuPower(out pkgW, out coreW, out per);
                CoreW = per; CpuOk = true;
                return true;
            }
            if (cpuDead) return false;
            try
            {
                CpuReads++;
                if (!cpuInit) { cpuInit = true; cat = new PerformanceCounterCategory("Energy Meter"); }
                InstanceDataCollectionCollection all = cat.ReadCategory();
                if (!all.Contains("Power")) return false;
                Dictionary<string, CounterSample> cur = new Dictionary<string, CounterSample>();
                bool stale = prevAt == DateTime.MinValue || (DateTime.UtcNow - prevAt).TotalSeconds > StaleSec;   // A difference over too long an interval is a long-term average; discard it
                double pkg = -1, core = 0; bool anyCore = false, anyPkgInst = false;
                SortedDictionary<int, double> perCore = new SortedDictionary<int, double>();
                foreach (InstanceData id in all["Power"].Values)
                {
                    string n = id.InstanceName;
                    if (n.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)) anyPkgInst = true;
                    CounterSample s1 = id.Sample;
                    cur[n] = s1;
                    CounterSample s0;
                    if (stale || !prev.TryGetValue(n, out s0)) continue;
                    float v = CounterSample.Calculate(s0, s1);       // milliwatts
                    if (float.IsNaN(v) || v < 0) continue;
                    if (n.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)) pkg = (pkg < 0 ? 0 : pkg) + v;
                    else if (n.EndsWith("_CORE", StringComparison.OrdinalIgnoreCase))
                    {
                        core += v; anyCore = true;
                        int ci = n.IndexOf("_Core", StringComparison.OrdinalIgnoreCase), cn;       // "RAPL_Package0_Core5_CORE" → 5
                        if (ci >= 0)
                        {
                            int e2 = n.IndexOf('_', ci + 5);
                            if (e2 > ci + 5 && int.TryParse(n.Substring(ci + 5, e2 - ci - 5), out cn)) perCore[cn] = v / 1000.0;
                        }
                    }
                }
                prev = cur; prevAt = DateTime.UtcNow;
                // The counter exists but has no CPU package instance: stop after a few reads and have the UI say "not provided by the system" instead of "reading" forever
                if (!anyPkgInst) { if (++noPkg >= 3) cpuDead = true; return false; }
                noPkg = 0;
                if (pkg < 0) return false;
                pkgW = pkg / 1000.0;
                if (anyCore) coreW = Math.Min(pkgW, core / 1000.0);
                if (perCore.Count > 0)
                {
                    int maxIdx = 0; foreach (int ck in perCore.Keys) if (ck > maxIdx) maxIdx = ck;
                    double[] arr = new double[maxIdx + 1];
                    for (int i = 0; i < arr.Length; i++) { double w; arr[i] = perCore.TryGetValue(i, out w) ? w : -1; }
                    CoreW = arr;
                }
                CpuOk = true; cpuFails = 0;
                return true;
            }
            catch { if (++cpuFails >= 5) cpuDead = true; return false; }      // This machine doesn't have the counter: stop trying after 5 failures in a row
        }

        // ---------------- Battery ----------------
        [StructLayout(LayoutKind.Sequential)]
        struct SystemBatteryState
        {
            public byte AcOnLine, BatteryPresent, Charging, Discharging, S1, S2, S3, Tag;
            public uint MaxCapacity, RemainingCapacity;
            public int Rate;
            public uint EstimatedTime, DefaultAlert1, DefaultAlert2;
        }
        [DllImport("powrprof.dll")]
        static extern uint CallNtPowerInformation(int level, IntPtr inBuf, uint inLen, out SystemBatteryState outBuf, uint outLen);

        public static BatInfo ReadBattery()
        {
            if (Demo.On) return Demo.Battery();
            BatInfo b = new BatInfo();
            try
            {
                SystemBatteryState s;
                if (CallNtPowerInformation(5, IntPtr.Zero, 0, out s, (uint)Marshal.SizeOf(typeof(SystemBatteryState))) != 0) return b;
                b.Present = s.BatteryPresent != 0; b.Ac = s.AcOnLine != 0; b.Charging = s.Charging != 0; b.Discharging = s.Discharging != 0;
                b.MaxMWh = s.MaxCapacity; b.RemMWh = s.RemainingCapacity;
                if (s.MaxCapacity > 0) b.Pct = (int)Math.Min(100, Math.Round(100.0 * s.RemainingCapacity / s.MaxCapacity));
                // The rate's sign differs between firmware vendors; trust the "charging / discharging" flags; 0x80000000 = unknown
                if (b.Present && s.Rate != int.MinValue)
                {
                    double w = Math.Abs(s.Rate) / 1000.0;
                    b.RateW = b.Discharging ? -w : (b.Charging ? w : 0);
                }
            }
            catch { }
            return b;
        }

        public static void ApplyBattery(MemSnap s, BatInfo b)
        {
            if (b == null) return;
            s.BatKnown = true;
            s.BatPresent = b.Present; s.AcOnline = b.Ac; s.BatCharging = b.Charging; s.BatDischarging = b.Discharging;
            s.BatPct = b.Pct; s.BatRateW = b.RateW;
        }

        // System = battery discharge rate (only when unplugged); Other = system - CPU - GPU (screen, disks, memory, fans, network adapter, peripherals, power conversion losses, etc.)
        public static void Compose(MemSnap s)
        {
            s.SysW = -1; s.OtherW = -1;
            if (s.BatPresent && s.BatDischarging && !s.AcOnline && s.BatRateW < 0)
            {
                s.SysW = -s.BatRateW;
                if (s.CpuW >= 0 && s.GpuPowerW >= 0) s.OtherW = Math.Max(0, s.SysW - s.CpuW - s.GpuPowerW);
            }
        }

        public static bool Any(MemSnap m) { return m != null && (m.CpuW >= 0 || m.GpuPowerW >= 0); }

        static string W(double w) { return Math.Round(w).ToString("0") + " W"; }

        // Power row in the compact card: main = "CPU 37 W · GPU 24 W"; sub = system/other or battery state
        public static void RowText(MemSnap m, out string main, out string sub)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            if (m.CpuW >= 0) sb.Append("CPU ").Append(W(m.CpuW));
            if (m.GpuPowerW >= 0) { if (sb.Length > 0) sb.Append(" · "); sb.Append("GPU ").Append(W(m.GpuPowerW)); }
            main = sb.ToString();
            if (m.SysW >= 0)
                sub = "System " + W(m.SysW) + (m.OtherW >= 0 ? " · Other " + W(m.OtherW) : "");
            else
                sub = BatText(m);
        }

        public static string BatText(MemSnap m)
        {
            if (!m.BatKnown) return "";
            if (!m.BatPresent) return "No battery · system power unavailable";
            if (m.AcOnline && m.BatDischarging) return "Plugged in · battery assist " + W(-m.BatRateW);
            if (m.AcOnline && m.BatCharging) return "Plugged in · charging " + W(m.BatRateW);
            if (m.AcOnline) return "Plugged in · battery " + (m.BatPct >= 0 ? m.BatPct + "% " : "") + "not charging";
            if (m.BatDischarging) return "Discharging " + W(-m.BatRateW);
            return "Battery " + (m.BatPct >= 0 ? m.BatPct + "%" : "");
        }

        // Trailing note for the power chart block title
        public static string SectionNote(MemSnap m)
        {
            if (m == null) return "";
            if (m.SysW >= 0) return "System " + W(m.SysW) + (m.OtherW >= 0 ? " · Other " + W(m.OtherW) : "");
            // Neither CPU nor GPU power can be read, and the CPU side is confirmed as not provided by the system: say so clearly instead of leaving the title at "reading" forever
            if (cpuDead && m.CpuW < 0 && m.GpuPowerW < 0) return "This system does not provide CPU power readings";
            if (m.AcOnline) return "Plugged in · system power unavailable";
            return "";
        }
    }
}
