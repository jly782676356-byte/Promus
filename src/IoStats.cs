using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Promus
{
    internal sealed class IoReading
    {
        public double DiskReadBps = -1, DiskWriteBps = -1, DiskBusyPct = -1;      // 所有物理磁盘合计
        public double NetRecvBps = -1, NetSentBps = -1;                           // 最忙的那块网卡
        public string NetName = "";
    }

    // 磁盘与网络吞吐:性能计数器(PhysicalDisk / Network Interface),不需要管理员。
    // 吞吐类计数器都是"累计字节数",要用两次采样求差;网络取最忙的一块网卡(VPN/虚拟网卡会把同一份流量重复计一遍,合计会虚高)。
    internal static class IoStats
    {
        static PerformanceCounterCategory diskCat, netCat;
        static Dictionary<string, CounterSample[]> prevDisk = new Dictionary<string, CounterSample[]>();
        static Dictionary<string, CounterSample[]> prevNet = new Dictionary<string, CounterSample[]>();
        static DateTime prevAt = DateTime.MinValue;
        static bool dead; static int fails;
        public static double StaleSec = 6;
        public static int Reads;                 // 自检用:读取次数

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

                // 磁盘:_Total 实例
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

                // 网络:每块网卡各算一遍速率,取收+发最大的那块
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
                if (r.DiskReadBps < 0 && r.NetRecvBps < 0) return null;       // 第一次只是建立基准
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

        // "3 天 4 时" / "5 时 12 分" / "12 分"
        public static string Text(ulong ms)
        {
            if (ms == 0) return "—";
            ulong min = ms / 60000UL, h = min / 60, d = h / 24;
            if (d > 0) return d + " 天 " + (h % 24) + " 时";
            if (h > 0) return h + " 时 " + (min % 60) + " 分";
            return min + " 分";
        }
    }
}
