using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Promus
{
    internal sealed class IoReading
    {
        public double DiskReadBps = -1, DiskWriteBps = -1, DiskBusyPct = -1;      // All physical disks combined
        public double NetRecvBps = -1, NetSentBps = -1;                           // The busiest network adapter
        public string NetName = "";
    }

    // Disk and network throughput: performance counters (PhysicalDisk / Network Interface), no administrator rights needed.
    // Throughput counters are "cumulative bytes", so take the difference of two samples; for the network take the busiest adapter (VPN/virtual adapters count the same traffic again, so a total would be too high).
    internal static class IoStats
    {
        static PerformanceCounterCategory diskCat, netCat;
        static Dictionary<string, CounterSample[]> prevDisk = new Dictionary<string, CounterSample[]>();
        static Dictionary<string, CounterSample[]> prevNet = new Dictionary<string, CounterSample[]>();
        static DateTime prevAt = DateTime.MinValue;
        static bool dead; static int fails;
        public static double StaleSec = 6;
        public static int Reads;                 // For the self-test: number of reads

        public static IoReading Read()
        {
            if (Demo.On) { Reads++; return Demo.Io(); }
            if (dead) return null;
            try
            {
                Reads++;
                if (diskCat == null) diskCat = new PerformanceCounterCategory("PhysicalDisk");
                if (netCat == null) netCat = new PerformanceCounterCategory("Network Interface");
                bool stale = prevAt == DateTime.MinValue || (DateTime.UtcNow - prevAt).TotalSeconds > StaleSec;
                IoReading r = new IoReading();

                // Disk: the _Total instance
                InstanceDataCollectionCollection dc = diskCat.ReadCategory();
                Dictionary<string, CounterSample[]> curDisk = new Dictionary<string, CounterSample[]>();
                if (dc.Contains("Disk Read Bytes/sec") && dc.Contains("Disk Write Bytes/sec") && dc.Contains("% Disk Time"))
                {
                    InstanceDataCollection rd = dc["Disk Read Bytes/sec"], wr = dc["Disk Write Bytes/sec"], bz = dc["% Disk Time"];
                    if (rd.Contains("_Total") && wr.Contains("_Total") && bz.Contains("_Total"))
                    {
                        CounterSample[] cs = { rd["_Total"].Sample, wr["_Total"].Sample, bz["_Total"].Sample };
                        curDisk["_Total"] = cs;
                        CounterSample[] p;
                        if (!stale && prevDisk.TryGetValue("_Total", out p))
                        {
                            r.DiskReadBps = Math.Max(0, CounterSample.Calculate(p[0], cs[0]));
                            r.DiskWriteBps = Math.Max(0, CounterSample.Calculate(p[1], cs[1]));
                            r.DiskBusyPct = Math.Max(0, Math.Min(100, CounterSample.Calculate(p[2], cs[2])));
                        }
                    }
                }

                // Network: compute the rate of every adapter, take the one with the most receive+send
                InstanceDataCollectionCollection nc = netCat.ReadCategory();
                Dictionary<string, CounterSample[]> curNet = new Dictionary<string, CounterSample[]>();
                if (nc.Contains("Bytes Received/sec") && nc.Contains("Bytes Sent/sec"))
                {
                    InstanceDataCollection rv = nc["Bytes Received/sec"], sn = nc["Bytes Sent/sec"];
                    double best = -1;
                    foreach (InstanceData id in rv.Values)
                    {
                        string n = id.InstanceName;
                        if (!sn.Contains(n)) continue;
                        CounterSample[] cs = { id.Sample, sn[n].Sample };
                        curNet[n] = cs;
                        CounterSample[] p;
                        if (stale || !prevNet.TryGetValue(n, out p)) continue;
                        double a = Math.Max(0, CounterSample.Calculate(p[0], cs[0])), b = Math.Max(0, CounterSample.Calculate(p[1], cs[1]));
                        if (a + b > best) { best = a + b; r.NetRecvBps = a; r.NetSentBps = b; r.NetName = n; }
                    }
                }
                prevDisk = curDisk; prevNet = curNet; prevAt = DateTime.UtcNow;
                fails = 0;
                if (r.DiskReadBps < 0 && r.NetRecvBps < 0) return null;       // The first read only sets the baseline
                return r;
            }
            catch { if (++fails >= 5) dead = true; return null; }
        }

        public static string Rate(double bps)
        {
            if (bps < 0) return "—";
            if (bps >= 1073741824.0) return (bps / 1073741824.0).ToString("0.0") + " GB/s";
            if (bps >= 1048576.0) return (bps / 1048576.0).ToString(bps >= 10485760.0 ? "0" : "0.0") + " MB/s";
            if (bps >= 1024.0) return Math.Round(bps / 1024.0).ToString("0") + " KB/s";
            return Math.Round(bps).ToString("0") + " B/s";
        }
    }

    internal static class Uptime
    {
        [DllImport("kernel32.dll")]
        static extern ulong GetTickCount64();
        public static ulong Ms() { if (Demo.On) return Demo.UptimeMs(); try { return GetTickCount64(); } catch { return 0; } }

        // "3 d 4 h" / "5 h 12 min" / "12 min"
        public static string Text(ulong ms)
        {
            if (ms == 0) return "—";
            ulong min = ms / 60000UL, h = min / 60, d = h / 24;
            if (d > 0) return d + " d " + (h % 24) + " h";
            if (h > 0) return h + " h " + (min % 60) + " min";
            return min + " min";
        }
    }
}
