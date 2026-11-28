using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace Promus
{
    // CPU temperature: the Windows ACPI thermal zone counter ("Thermal Zone Information"), in units of 0.1 kelvin; no administrator rights needed.
    // On the author's ASUS laptop this reading matches the CPU temperature shown by the vendor's tool; on other machines the firmware decides what a thermal zone measures, and that has not been verified.
    // Windows gives only one temperature for the whole chip (many AMD Ryzen laptop CPUs have only this one too) and no per-core temperature readings, so per-core temperatures are not shown, nor estimated from other numbers.
    internal static class Thermal
    {
        static PerformanceCounterCategory zoneCat;
        static int zoneFails; static bool zoneDead;
        public static int ZoneReads;          // For the self-test: number of reads

        // maxC = the highest of all thermal zones (°C); zones = the temperature of each zone
        public static bool ReadZones(out double maxC, out double[] zones)
        {
            maxC = -1; zones = null;
            if (Demo.On) { ZoneReads++; Demo.Zones(out maxC, out zones); return true; }
            if (zoneDead) return false;
            try
            {
                ZoneReads++;
                if (zoneCat == null) zoneCat = new PerformanceCounterCategory("Thermal Zone Information");
                InstanceDataCollectionCollection all = zoneCat.ReadCategory();
                if (!all.Contains("High Precision Temperature")) return false;
                List<double> l = new List<double>(); double mx = -1;
                foreach (InstanceData id in all["High Precision Temperature"].Values)
                {
                    double c = id.RawValue / 10.0 - 273.15;
                    if (c < -50 || c > 200) continue;                 // invalid reading
                    l.Add(Math.Round(c, 1)); if (c > mx) mx = c;
                }
                if (l.Count == 0) return false;
                zoneFails = 0; maxC = Math.Round(mx, 1); zones = l.ToArray();
                return true;
            }
            catch { if (++zoneFails >= 5) zoneDead = true; return false; }
        }

        // Temperature color level: 0/1 normal, 2 high (orange), 3 close to the throttling point (red). Some laptop CPUs sit at 95~100°C under full load all the time (the vendor's temperature limit), so the red line is at 98
        public static int CpuLevel(double c) { return c >= 98 ? 3 : (c >= 90 ? 2 : 0); }
        public static int GpuLevel(double c, int slowdownC)
        {
            int slow = slowdownC > 0 ? slowdownC : 90;
            return c >= slow - 3 ? 3 : (c >= slow - 12 ? 2 : 0);
        }

        // Temperature line in the compact card: main = "CPU 74°C · GPU 47°C"; sub = "Fans 3200 / 3100 rpm" (empty when the fans can't be read)
        public static void RowText(MemSnap m, out string main, out string sub, out int level)
        {
            StringBuilder sb = new StringBuilder();
            level = 0;
            if (m.CpuTempC >= 0) { sb.Append("CPU ").Append(Math.Round(m.CpuTempC).ToString("0")).Append("°C"); level = Math.Max(level, CpuLevel(m.CpuTempC)); }
            if (m.GpuTempC > 0)
            {
                if (sb.Length > 0) sb.Append(" · ");
                sb.Append("GPU ").Append(m.GpuTempC).Append("°C"); level = Math.Max(level, GpuLevel(m.GpuTempC, m.GpuTempSlowC));
            }
            main = sb.ToString();
            StringBuilder fs = new StringBuilder();
            int[] f = { m.Fan1Rpm, m.Fan2Rpm, m.Fan3Rpm };
            foreach (int r in f) if (r >= 0) { if (fs.Length > 0) fs.Append(" / "); fs.Append(r); }
            sub = fs.Length > 0 ? "Fans " + fs + " rpm" : "";
        }
    }

    internal sealed class CoreReading
    {
        public double Util = -1, FreqMHz = -1;          // Whole CPU: utilization (Utility, can be >100) and average actual frequency
        public double[] LogUtil, LogFreq;                // each logical processor
    }

    // Per core: the Processor Information counters (utilization and actual frequency of each logical processor). Both are "averaging" counters: two samples are needed to compute the difference.
    internal static class Cores
    {
        static PerformanceCounterCategory cat;
        static bool dead; static int fails;
        static Dictionary<string, CounterSample[]> prev = new Dictionary<string, CounterSample[]>();
        static DateTime prevAt = DateTime.MinValue;
        public static double StaleSec = 6;
        public static int Reads;                         // For the self-test: number of reads

        public static CoreReading Read()
        {
            if (Demo.On) { Reads++; return Demo.Cores(); }
            if (dead) return null;
            try
            {
                Reads++;
                if (cat == null) cat = new PerformanceCounterCategory("Processor Information");
                InstanceDataCollectionCollection all = cat.ReadCategory();
                // This system lacks these two counters (very old Windows): give up after a few tries, so we don't read the whole category for nothing every 0.75 s
                if (!all.Contains("% Processor Utility") || !all.Contains("Actual Frequency")) { if (++fails >= 5) dead = true; return null; }
                InstanceDataCollection cu = all["% Processor Utility"], cf = all["Actual Frequency"];
                bool stale = prevAt == DateTime.MinValue || (DateTime.UtcNow - prevAt).TotalSeconds > StaleSec;
                Dictionary<string, CounterSample[]> cur = new Dictionary<string, CounterSample[]>();
                SortedDictionary<int, double[]> logical = new SortedDictionary<int, double[]>();
                double tu = -1, tf = -1;
                foreach (InstanceData id in cu.Values)
                {
                    string n = id.InstanceName;
                    if (!cf.Contains(n)) continue;
                    CounterSample su = id.Sample, sf = cf[n].Sample;
                    cur[n] = new CounterSample[] { su, sf };
                    CounterSample[] p;
                    if (stale || !prev.TryGetValue(n, out p)) continue;
                    double u = CounterSample.Calculate(p[0], su), f = CounterSample.Calculate(p[1], sf);
                    if (double.IsNaN(u) || double.IsNaN(f)) continue;
                    if (n == "_Total") { tu = u; tf = f; continue; }
                    int comma = n.IndexOf(',');
                    int idx;
                    if (comma < 0 || !int.TryParse(n.Substring(comma + 1), out idx)) continue;      // skip "0,_Total" (the whole processor group)
                    logical[idx] = new double[] { Math.Max(0, u), Math.Max(0, f) };
                }
                prev = cur; prevAt = DateTime.UtcNow;
                if (tu < 0 || logical.Count == 0) return null;
                CoreReading r = new CoreReading();
                r.Util = tu; r.FreqMHz = tf;
                r.LogUtil = new double[logical.Count]; r.LogFreq = new double[logical.Count];
                int k = 0;
                foreach (KeyValuePair<int, double[]> kv in logical) { r.LogUtil[k] = kv.Value[0]; r.LogFreq[k] = kv.Value[1]; k++; }
                fails = 0;
                return r;
            }
            catch { if (++fails >= 5) dead = true; return null; }
        }

        // Merge the per-logical-processor utilization/frequency into "per physical core" (average over its threads). groups = the logical processor numbers of each physical core (CpuTopo.Groups);
        // without topology info (null), or when the numbers don't match, use "one cell per logical processor".
        public static void Merge(double[] logUtil, double[] logFreq, int[][] groups, out double[] util, out double[] freq)
        {
            if (groups == null || groups.Length == 0)
            {
                groups = new int[logUtil.Length][];
                for (int i = 0; i < groups.Length; i++) groups[i] = new int[] { i };
            }
            int n = groups.Length;
            util = new double[n]; freq = new double[n];
            for (int c = 0; c < n; c++)
            {
                double su = 0, sf = 0; int cnt = 0;
                foreach (int i in groups[c])
                {
                    if (i < 0 || i >= logUtil.Length) continue;
                    su += Math.Min(100, logUtil[i]); sf += logFreq[i]; cnt++;
                }
                util[c] = cnt > 0 ? su / cnt : 0; freq[c] = cnt > 0 ? sf / cnt : 0;
            }
        }
    }

    // CPU topology: which logical processors belong to the same physical core (hyper-threading). Read exactly with GetLogicalProcessorInformation; we don't assume "two neighbors form a pair".
    internal static class CpuTopo
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformation(IntPtr buffer, ref uint returnLength);

        static int[][] cache;

        // each physical core → the logical processor numbers it contains (processor group 0). Returns null if unavailable
        public static int[][] Groups()
        {
            if (cache != null) return cache;
            if (Demo.On) { cache = Demo.Topo(); return cache; }
            try
            {
                uint len = 0;
                GetLogicalProcessorInformation(IntPtr.Zero, ref len);
                if (len == 0 || len > (1 << 20)) return null;
                IntPtr buf = System.Runtime.InteropServices.Marshal.AllocHGlobal((int)len);
                try
                {
                    if (!GetLogicalProcessorInformation(buf, ref len)) return null;
                    int entry = IntPtr.Size == 8 ? 32 : 24;           // SYSTEM_LOGICAL_PROCESSOR_INFORMATION: mask + relationship + 16-byte union
                    int relOff = IntPtr.Size == 8 ? 8 : 4;
                    List<int[]> l = new List<int[]>();
                    for (int off = 0; off + entry <= (int)len; off += entry)
                    {
                        long mask = IntPtr.Size == 8 ? System.Runtime.InteropServices.Marshal.ReadInt64(buf, off) : System.Runtime.InteropServices.Marshal.ReadInt32(buf, off);
                        int rel = System.Runtime.InteropServices.Marshal.ReadInt32(buf, off + relOff);
                        if (rel != 0) continue;                       // 0 = RelationProcessorCore
                        List<int> idx = new List<int>();
                        for (int b = 0; b < 64; b++) if ((mask & (1L << b)) != 0) idx.Add(b);
                        if (idx.Count > 0) l.Add(idx.ToArray());
                    }
                    l.Sort(delegate(int[] a, int[] b) { return a[0].CompareTo(b[0]); });     // sort by the lowest logical processor number in each core
                    cache = l.Count > 0 ? l.ToArray() : null;
                    return cache;
                }
                finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
            }
            catch { return null; }
        }
    }
    // Fan speed: on ASUS laptops the fans are run by the motherboard EC, and Windows has no standard interface for them. We read the ASUS ACPI WMI (AsusAtkWmi_WMNB.DSTS, device status query),
    // the same interface Armoury Crate and the Linux asus-wmi driver use to read the fans; only read-only queries (DSTS) are made, and no "set" method (DEVS) is ever called.
    // This WMI class needs administrator rights, so the fans can only be read when running as administrator.
    internal static class AsusFans
    {
        public static readonly uint[] Ids = { 0x00110013, 0x00110014, 0x00110031 };        // CPU / GPU / middle fan
        public static readonly string[] Names = { "CPU fan", "GPU fan", "Middle fan" };
        public static string Status = "";                 // why the fans can't be read (shown in the UI)
        public static uint[] Raw = new uint[] { 0xFFFFFFFE, 0xFFFFFFFE, 0xFFFFFFFE };
        public static int Reads;                          // For the self-test: number of reads
        static bool dead; static int fails;
        static int asus = -1; static string maker = "";

        // Is this an ASUS machine: look at the system / motherboard maker recorded by the firmware (read from the registry, no WMI). If neither maker name can be read, don't block; try the interface anyway
        public static bool IsAsusBoard()
        {
            if (asus >= 0) return asus == 1;
            string a = "", b = "";
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                {
                    if (k != null)
                    {
                        a = ((k.GetValue("SystemManufacturer") as string) ?? "").Trim();
                        b = ((k.GetValue("BaseBoardManufacturer") as string) ?? "").Trim();
                    }
                }
            }
            catch { }
            maker = b.Length > 0 ? b : a;
            bool yes = (a.Length == 0 && b.Length == 0) || (a + " " + b).IndexOf("ASUS", StringComparison.OrdinalIgnoreCase) >= 0;
            asus = yes ? 1 : 0;
            return yes;
        }

        // reason shown in the UI on non-ASUS machines
        public static string NotAsusText(string boardMaker)
        {
            return "ASUS boards only: this machine's board maker is '" + boardMaker + "', which has no ASUS fan interface, so fan speeds can't be read";
        }

        // DSTS return value: 0xFFFFFFFE = device not supported; low 16 bits = speed / 100 (RPM); bit 16 = device present
        public static int Decode(uint st)
        {
            if (st == 0xFFFFFFFE || st == 0xFFFFFFFF) return -1;
            uint v = st & 0xFFFF;
            if ((st & 0x10000) == 0 && v == 0) return -1;
            long rpm = v * 100L;
            return rpm > 20000 ? -1 : (int)rpm;
        }

        public static bool Read(out int[] rpm)
        {
            rpm = new int[] { -1, -1, -1 };
            if (Demo.On)
            {
                // Demo mode: the ASUS profiles get fake fan speeds; the non-ASUS profiles keep the same "can't read" state as a real machine
                Reads++;
                uint[] dr; bool got = Demo.Fans(out rpm, out dr);
                Raw = dr; Status = got ? "" : NotAsusText(Demo.BoardMaker);
                return got;
            }
            if (dead) return false;
            // Non-ASUS machines don't have this interface at all: don't touch WMI (so System.Management is never loaded), just state the reason
            if (!IsAsusBoard()) { Status = NotAsusText(maker); return false; }
            if (!Sys.IsAdmin) { Status = "Reading the fans needs administrator rights (click 'Restricted mode · click to elevate' at the top right)"; return false; }
            try
            {
                Reads++;
                uint[] raw = AsusWmi.Query(Ids);
                bool any = false;
                for (int i = 0; i < raw.Length && i < rpm.Length; i++) { Raw[i] = raw[i]; rpm[i] = Decode(raw[i]); if (rpm[i] >= 0) any = true; }
                Status = any ? "" : "The firmware answered the fan query with \"not supported\"; fan speeds can't be read on this machine";
                fails = 0;
                return any;
            }
            catch (Exception ex)
            {
                string msg = ex.Message; if (msg.Length > 60) msg = msg.Substring(0, 60);
                Status = "Read failed: " + msg;
                if (++fails >= 5) { dead = true; Status += " (stopped retrying)"; }
                return false;
            }
        }
    }

    // System.Management is used only in this class: if fan reading is off or we are not administrator, this assembly is never loaded and takes no memory
    internal static class AsusWmi
    {
        static System.Management.ManagementObject inst;

        public static uint[] Query(uint[] ids)
        {
            if (inst == null)
            {
                using (System.Management.ManagementObjectSearcher s = new System.Management.ManagementObjectSearcher(@"root\wmi", "SELECT * FROM AsusAtkWmi_WMNB"))
                    foreach (System.Management.ManagementObject o in s.Get()) { inst = o; break; }
            }
            if (inst == null) throw new InvalidOperationException("ASUS ACPI interface not found (AsusAtkWmi_WMNB)");
            uint[] r = new uint[ids.Length];
            for (int i = 0; i < ids.Length; i++)
            {
                System.Management.ManagementBaseObject ip = inst.GetMethodParameters("DSTS");
                ip["Device_ID"] = ids[i];
                System.Management.ManagementBaseObject op = inst.InvokeMethod("DSTS", ip, null);
                r[i] = Convert.ToUInt32(op["device_status"]);
            }
            return r;
        }
    }
}
