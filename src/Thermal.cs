using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace Promus
{
    // CPU 温度:Windows 的 ACPI 热区计数器("Thermal Zone Information"),单位 0.1 开尔文,不需要管理员权限。
    // 在作者的 ASUS 笔记本上,这个读数和厂商工具读到的 CPU 温度一致;别的机器上热区代表哪里由固件决定,没有核对过。
    // Windows 只给整颗芯片一个温度(很多 AMD 锐龙笔记本 CPU 也只有这一个),没有逐核心的温度读数,所以不显示每核温度,也不拿别的数去估。
    internal static class Thermal
    {
        static PerformanceCounterCategory zoneCat;
        static int zoneFails; static bool zoneDead;
        public static int ZoneReads;          // 自检用:读取次数

        // maxC = 各热区里最高的一个(°C);zones = 每个热区的温度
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
                    if (c < -50 || c > 200) continue;                 // 无效读数
                    l.Add(Math.Round(c, 1)); if (c > mx) mx = c;
                }
                if (l.Count == 0) return false;
                zoneFails = 0; maxC = Math.Round(mx, 1); zones = l.ToArray();
                return true;
            }
            catch { if (++zoneFails >= 5) zoneDead = true; return false; }
        }

        // 温度的颜色等级:0/1 正常,2 偏高(橙),3 贴近降频线(红)。有的笔记本 CPU 满载时常年 95~100°C(厂商设的温度墙),所以红线定在 98
        public static int CpuLevel(double c) { return c >= 98 ? 3 : (c >= 90 ? 2 : 0); }
        public static int GpuLevel(double c, int slowdownC)
        {
            int slow = slowdownC > 0 ? slowdownC : 90;
            return c >= slow - 3 ? 3 : (c >= slow - 12 ? 2 : 0);
        }

        // 紧凑卡里的温度行:main = "CPU 74°C · GPU 47°C";sub = "风扇 3200 / 3100 rpm"(读不到风扇时为空)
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
            sub = fs.Length > 0 ? "风扇 " + fs + " rpm" : "";
        }
    }

    internal sealed class CoreReading
    {
        public double Util = -1, FreqMHz = -1;          // 整颗 CPU:占用(Utility,可能 >100)与平均实际频率
        public double[] LogUtil, LogFreq;                // 每个逻辑处理器
    }

    // 逐核心:Processor Information 计数器(每个逻辑处理器的占用和实际频率)。两个计数器都是"平均值型",要用两次采样求差。
    internal static class Cores
    {
        static PerformanceCounterCategory cat;
        static bool dead; static int fails;
        static Dictionary<string, CounterSample[]> prev = new Dictionary<string, CounterSample[]>();
        static DateTime prevAt = DateTime.MinValue;
        public static double StaleSec = 6;
        public static int Reads;                         // 自检用:读取次数

        public static CoreReading Read()
        {
            if (Demo.On) { Reads++; return Demo.Cores(); }
            if (dead) return null;
            try
            {
                Reads++;
                if (cat == null) cat = new PerformanceCounterCategory("Processor Information");
                InstanceDataCollectionCollection all = cat.ReadCategory();
                // 这台系统没有这两个计数器(很老的 Windows):试几次就不再读,免得每 0.75 秒白读一遍整个类别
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
                    if (comma < 0 || !int.TryParse(n.Substring(comma + 1), out idx)) continue;      // 跳过 "0,_Total"(整个处理器组)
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

        // 把每个逻辑处理器的占用/频率合并成"每个物理核心"(各线程取平均)。groups = 每个物理核心包含的逻辑处理器编号(CpuTopo.Groups);
        // 没有拓扑信息(null)或编号对不上时,按"每个逻辑处理器一格"处理。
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

    // CPU 拓扑:哪些逻辑处理器属于同一个物理核心(超线程)。用 GetLogicalProcessorInformation 精确取,不假设"相邻两个一组"。
    internal static class CpuTopo
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformation(IntPtr buffer, ref uint returnLength);

        static int[][] cache;

        // 每个物理核心 → 它包含的逻辑处理器编号(处理器组 0)。取不到返回 null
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
                    int entry = IntPtr.Size == 8 ? 32 : 24;           // SYSTEM_LOGICAL_PROCESSOR_INFORMATION:掩码 + 关系 + 16 字节联合体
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
                    l.Sort(delegate(int[] a, int[] b) { return a[0].CompareTo(b[0]); });     // 按核心里最小的逻辑处理器编号排序
                    cache = l.Count > 0 ? l.ToArray() : null;
                    return cache;
                }
                finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
            }
            catch { return null; }
        }
    }
    // 风扇转速:ASUS 笔记本的风扇由主板 EC 管,系统没有标准接口。读 ASUS 的 ACPI WMI(AsusAtkWmi_WMNB.DSTS,设备状态查询),
    // 和 Armoury Crate、Linux 的 asus-wmi 驱动读风扇是同一个接口;只做只读查询(DSTS),从不调用任何"设置"方法(DEVS)。
    // 这个 WMI 类需要管理员权限才能访问,所以只有管理员运行时才读得到。
    internal static class AsusFans
    {
        public static readonly uint[] Ids = { 0x00110013, 0x00110014, 0x00110031 };        // CPU / GPU / 中置风扇
        public static readonly string[] Names = { "CPU 风扇", "GPU 风扇", "中置风扇" };
        public static string Status = "";                 // 读不到时的原因(给界面显示)
        public static uint[] Raw = new uint[] { 0xFFFFFFFE, 0xFFFFFFFE, 0xFFFFFFFE };
        public static int Reads;                          // 自检用:读取次数
        static bool dead; static int fails;
        static int asus = -1; static string maker = "";

        // 是不是 ASUS 的机器:看固件登记的整机 / 主板厂商(读注册表,不用 WMI)。两个厂商名都读不到时不拦,照旧去试接口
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

        // 不是 ASUS 的机器上给界面看的原因
        public static string NotAsusText(string boardMaker)
        {
            return "仅支持 ASUS 主板:这台机器的主板厂商是「" + boardMaker + "」,没有 ASUS 的风扇接口,读不到风扇转速";
        }

        // DSTS 返回值:0xFFFFFFFE = 不支持这个设备;低 16 位 = 转速 / 100(RPM);第 16 位 = 设备存在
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
                // 演示模式:华硕档位给假转速;不是华硕的档位留下和真实机器一样的"读不到"状态
                Reads++;
                uint[] dr; bool got = Demo.Fans(out rpm, out dr);
                Raw = dr; Status = got ? "" : NotAsusText(Demo.BoardMaker);
                return got;
            }
            if (dead) return false;
            // 不是 ASUS 的机器根本没有这个接口:不去碰 WMI(也就不会加载 System.Management),直接说明原因
            if (!IsAsusBoard()) { Status = NotAsusText(maker); return false; }
            if (!Sys.IsAdmin) { Status = "需要管理员权限才能读风扇(点右上角「受限模式 · 点击提权」)"; return false; }
            try
            {
                Reads++;
                uint[] raw = AsusWmi.Query(Ids);
                bool any = false;
                for (int i = 0; i < raw.Length && i < rpm.Length; i++) { Raw[i] = raw[i]; rpm[i] = Decode(raw[i]); if (rpm[i] >= 0) any = true; }
                Status = any ? "" : "固件对风扇查询返回了\"不支持\",这台机器读不到风扇转速";
                fails = 0;
                return any;
            }
            catch (Exception ex)
            {
                string msg = ex.Message; if (msg.Length > 60) msg = msg.Substring(0, 60);
                Status = "读取失败:" + msg;
                if (++fails >= 5) { dead = true; Status += "(已停止重试)"; }
                return false;
            }
        }
    }

    // System.Management 只在这个类里用到:没有开风扇读取、或不是管理员时,这个程序集不会被加载,不占内存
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
            if (inst == null) throw new InvalidOperationException("没有找到 ASUS ACPI 接口(AsusAtkWmi_WMNB)");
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
