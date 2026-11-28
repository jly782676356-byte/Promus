using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Promus
{
    internal sealed class BatInfo
    {
        public bool Present, Ac, Charging, Discharging;
        public double RateW;          // 电池功率:充电为正,放电为负;0 = 不充不放或读不到
        public int Pct = -1;          // 剩余电量百分比
        public uint MaxMWh, RemMWh;
    }

    // 功耗读数,全部只读、不装驱动:
    //   CPU  —— Windows 的"Energy Meter"性能计数器(系统自己读 CPU 的 RAPL 能耗寄存器,Intel/AMD 都有);
    //   电池 —— CallNtPowerInformation(SystemBatteryState),Rate 单位毫瓦,放电为负(和 WMI 的 BatteryStatus 同源);
    //   GPU  —— NVIDIA NVML(见 Nvml.Read)。
    // 整机功率只有在"用电池、没接电源"时才读得到(电池放电速率 = 整机耗电);接着电源时系统不提供这个数,不去猜。
    internal static class Power
    {
        // ---------------- CPU ----------------
        static bool cpuInit;
        static PerformanceCounterCategory cat;
        static Dictionary<string, CounterSample> prev = new Dictionary<string, CounterSample>();
        static DateTime prevAt = DateTime.MinValue;
        public static bool CpuOk;
        public static double StaleSec = 6;     // 两次读取隔得比这久,差值就是长时间平均,丢掉;读得慢(间隔大)时由采样器调大
        public static int CpuReads;            // 自检用:读取次数
        public static volatile double[] CoreW;  // 每个物理核心的功耗(W),按核心编号排;最近一次成功读取的结果
        static int cpuFails; static bool cpuDead;
        static int noPkg;                       // 连续几次读到的实例里没有"封装"功耗(虚拟机 / 不提供 RAPL 的 CPU)

        // 一次读出所有实例(约 1 毫秒);Power 是"平均值型"计数器,要用两次采样的差值算。
        // pkgW = 整个封装;coreW = 各核心之和(没有核心实例时 -1);差值 = 核显/内存控制器/互联等"非核心"部分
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
                bool stale = prevAt == DateTime.MinValue || (DateTime.UtcNow - prevAt).TotalSeconds > StaleSec;   // 隔太久的差值是长时间平均,丢掉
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
                    float v = CounterSample.Calculate(s0, s1);       // 毫瓦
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
                // 计数器在,但里面没有 CPU 封装这一项:读几次就不再读,界面改说"系统不提供",而不是一直"读取中"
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
            catch { if (++cpuFails >= 5) cpuDead = true; return false; }      // 这台机器没有这个计数器:连错 5 次就不再试
        }

        // ---------------- 电池 ----------------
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
                // 速率符号各家固件不一致,以"正在充/放电"标志为准;0x80000000 = 未知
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

        // 整机 = 电池放电速率(仅当没接电源);其他 = 整机 - CPU - GPU(屏幕、硬盘、内存、风扇、网卡、外接设备、供电损耗等)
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

        // 紧凑卡里的功耗行:main = "CPU 37 W · GPU 24 W";sub = 整机/其他 或 电池状态
        public static void RowText(MemSnap m, out string main, out string sub)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            if (m.CpuW >= 0) sb.Append("CPU ").Append(W(m.CpuW));
            if (m.GpuPowerW >= 0) { if (sb.Length > 0) sb.Append(" · "); sb.Append("GPU ").Append(W(m.GpuPowerW)); }
            main = sb.ToString();
            if (m.SysW >= 0)
                sub = "整机 " + W(m.SysW) + (m.OtherW >= 0 ? " · 其他 " + W(m.OtherW) : "");
            else
                sub = BatText(m);
        }

        public static string BatText(MemSnap m)
        {
            if (!m.BatKnown) return "";
            if (!m.BatPresent) return "没有电池 · 整机功率读不到";
            if (m.AcOnline && m.BatDischarging) return "接电源 · 电池补电 " + W(-m.BatRateW);
            if (m.AcOnline && m.BatCharging) return "接电源 · 电池充电 " + W(m.BatRateW);
            if (m.AcOnline) return "接电源 · 电池 " + (m.BatPct >= 0 ? m.BatPct + "% " : "") + "不充放";
            if (m.BatDischarging) return "电池放电 " + W(-m.BatRateW);
            return "电池 " + (m.BatPct >= 0 ? m.BatPct + "%" : "");
        }

        // 功耗曲线区块的标题尾巴
        public static string SectionNote(MemSnap m)
        {
            if (m == null) return "";
            if (m.SysW >= 0) return "整机 " + W(m.SysW) + (m.OtherW >= 0 ? " · 其他 " + W(m.OtherW) : "");
            // CPU、GPU 的功耗都读不到,而且 CPU 那边已经确认系统不提供:说清楚,别让标题一直停在"读取中"
            if (cpuDead && m.CpuW < 0 && m.GpuPowerW < 0) return "这台机器的系统不提供 CPU 功耗读数";
            if (m.AcOnline) return "接电源 · 整机功率系统读不到";
            return "";
        }
    }
}
