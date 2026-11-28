using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Promus
{
    // 单进程的资源分配控制:内存优先级、CPU 优先级、效率模式(EcoQoS)、工作集上限、修剪、结束
    internal static class ProcCtl
    {
        const int ProcessMemoryPriority = 0;
        const int ProcessPowerThrottling = 4;

        public static readonly string[] MemPrioNames = {
            "5 - 正常(默认)", "4 - 稍低", "3 - 中", "2 - 低", "1 - 极低"
        };
        public static readonly string[] PriNames = { "空闲", "低于正常", "正常", "高于正常", "高" };
        public static readonly uint[] PriValues = { 0x40, 0x4000, 0x20, 0x8000, 0x80 };
        public static readonly string[] EcoNames = { "系统默认", "开启(省电/低调度)", "关闭(强制全速)" };

        public static string Err(int code) { return new Win32Exception(code).Message; }

        // ---- I/O 优先级:0 极低 1 低 2 正常(IO_PRIORITY_HINT),读取失败 -1 ----
        const int ProcessIoPriority = 33;
        public static readonly string[] IoNames = { "极低", "低", "正常" };

        // 演示模式:下面每个读 / 改进程的函数都先转给 Demo(只动假进程表),不会 OpenProcess 任何真实进程
        public static int GetIoPrio(int pid)
        {
            if (Demo.On) return Demo.GetProp(pid, 3, -1);
            IntPtr h = Open(pid, Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) h = Open(pid, Native.PROCESS_QUERY_INFORMATION);
            if (h == IntPtr.Zero) return -1;
            IntPtr b = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(b, -1);
                int ret;
                return Native.NtQueryInformationProcess(h, ProcessIoPriority, b, 4, out ret) == 0 ? Marshal.ReadInt32(b) : -1;
            }
            finally { Marshal.FreeHGlobal(b); Native.CloseHandle(h); }
        }

        public static bool SetIoPrio(int pid, int hint, out string err)
        {
            if (Demo.On) return Demo.SetProp(pid, 3, hint, out err);
            err = "";
            IntPtr h = Open(pid, Native.PROCESS_SET_INFORMATION);
            if (h == IntPtr.Zero) { err = Err(Marshal.GetLastWin32Error()); return false; }
            IntPtr b = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(b, hint);
                int st = Native.NtSetInformationProcess(h, ProcessIoPriority, b, 4);
                if (st == 0) return true;
                err = "NTSTATUS 0x" + st.ToString("X8"); return false;
            }
            finally { Marshal.FreeHGlobal(b); Native.CloseHandle(h); }
        }

        // ---- CPU 亲和性(核心范围)预设:0 全部 1 前半 2 后半 3 每核一线程(偶数号逻辑核心)----
        public static string[] AffLabels()
        {
            int n = Math.Min(64, Sys.Cores), half = Math.Max(1, n / 2);
            return new string[] { "全部核心(" + n + ")", "前半(0–" + (half - 1) + ")", "后半(" + half + "–" + (n - 1) + ")", "每核一线程(偶数)" };
        }

        public static ulong AffMask(int preset)
        {
            int n = Math.Min(64, Sys.Cores), half = Math.Max(1, n / 2);
            ulong all = n >= 64 ? ulong.MaxValue : ((1UL << n) - 1);
            ulong lo = (1UL << half) - 1;
            switch (preset)
            {
                case 1: return lo;
                case 2: return all & ~lo;
                case 3: { ulong m = 0; for (int i = 0; i < n; i += 2) m |= 1UL << i; return m; }
                default: return all;
            }
        }

        // 返回当前掩码对应的预设;不是预设值返回 -1;读取失败返回 -2
        public static int GetAffPreset(int pid)
        {
            if (Demo.On) return Demo.GetProp(pid, 4, -2);
            IntPtr h = Open(pid, Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) return -2;
            try
            {
                UIntPtr p, s;
                if (!Native.GetProcessAffinityMask(h, out p, out s)) return -2;
                ulong pm = p.ToUInt64(), sm = s.ToUInt64();
                if (pm == sm) return 0;
                for (int k = 1; k <= 3; k++) if (pm == (AffMask(k) & sm)) return k;
                return -1;
            }
            finally { Native.CloseHandle(h); }
        }

        public static bool SetAffinity(int pid, int preset, out string err)
        {
            if (Demo.On) return Demo.SetProp(pid, 4, preset, out err);
            err = "";
            IntPtr h = Open(pid, Native.PROCESS_SET_INFORMATION | Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) { err = Err(Marshal.GetLastWin32Error()); return false; }
            try
            {
                UIntPtr p, s;
                if (!Native.GetProcessAffinityMask(h, out p, out s)) { err = Err(Marshal.GetLastWin32Error()); return false; }
                ulong mask = preset == 0 ? s.ToUInt64() : (AffMask(preset) & s.ToUInt64());
                if (mask == 0) { err = "该范围与系统允许的核心不相交"; return false; }
                if (Native.SetProcessAffinityMask(h, new UIntPtr(mask))) return true;
                err = Err(Marshal.GetLastWin32Error()); return false;
            }
            finally { Native.CloseHandle(h); }
        }

        static IntPtr Open(int pid, uint access)
        {
            if (Demo.On) return IntPtr.Zero;        // 保险:演示模式下任何漏网的调用都打不开真实进程
            return Native.OpenProcess(access, false, pid);
        }

        public static string ImagePath(int pid)
        {
            if (Demo.On) return Demo.PathOf(pid);
            IntPtr h = Open(pid, Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) return "";
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int n = sb.Capacity;
                return Native.QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : "";
            }
            finally { Native.CloseHandle(h); }
        }

        // ---- 内存优先级 (1..5),读取失败返回 -1 ----
        public static int GetMemPrio(int pid)
        {
            if (Demo.On) return Demo.GetProp(pid, 0, -1);
            IntPtr h = Open(pid, Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) return -1;
            IntPtr b = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(b, 0);
                return Native.GetProcessInformation(h, ProcessMemoryPriority, b, 4) ? Marshal.ReadInt32(b) : -1;
            }
            finally { Marshal.FreeHGlobal(b); Native.CloseHandle(h); }
        }

        public static bool SetMemPrio(int pid, int prio, out string err)
        {
            if (Demo.On) return Demo.SetProp(pid, 0, prio, out err);
            err = "";
            IntPtr h = Open(pid, Native.PROCESS_SET_INFORMATION);
            if (h == IntPtr.Zero) { err = Err(Marshal.GetLastWin32Error()); return false; }
            IntPtr b = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(b, prio);
                if (Native.SetProcessInformation(h, ProcessMemoryPriority, b, 4)) return true;
                err = Err(Marshal.GetLastWin32Error()); return false;
            }
            finally { Marshal.FreeHGlobal(b); Native.CloseHandle(h); }
        }

        // ---- CPU 优先级类 ----
        public static int GetPriIndex(int pid)
        {
            if (Demo.On) return Demo.GetProp(pid, 1, -1);
            IntPtr h = Open(pid, Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) return -1;
            try
            {
                uint c = Native.GetPriorityClass(h);
                for (int i = 0; i < PriValues.Length; i++) if (PriValues[i] == c) return i;
                return -1;
            }
            finally { Native.CloseHandle(h); }
        }

        public static bool SetPriIndex(int pid, int idx, out string err)
        {
            if (Demo.On) return Demo.SetProp(pid, 1, idx, out err);
            err = "";
            IntPtr h = Open(pid, Native.PROCESS_SET_INFORMATION);
            if (h == IntPtr.Zero) { err = Err(Marshal.GetLastWin32Error()); return false; }
            try
            {
                if (Native.SetPriorityClass(h, PriValues[idx])) return true;
                err = Err(Marshal.GetLastWin32Error()); return false;
            }
            finally { Native.CloseHandle(h); }
        }

        // ---- 效率模式 (EcoQoS / 电源节流): 0 系统默认 1 开启 2 关闭, 失败 -1 ----
        public static int GetEco(int pid)
        {
            if (Demo.On) return Demo.GetProp(pid, 2, -1);
            IntPtr h = Open(pid, Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) return -1;
            IntPtr b = Marshal.AllocHGlobal(12);
            try
            {
                Marshal.WriteInt32(b, 0, 1); Marshal.WriteInt32(b, 4, 0); Marshal.WriteInt32(b, 8, 0);
                if (!Native.GetProcessInformation(h, ProcessPowerThrottling, b, 12)) return -1;
                int control = Marshal.ReadInt32(b, 4), state = Marshal.ReadInt32(b, 8);
                if ((control & 1) == 0) return 0;
                return (state & 1) != 0 ? 1 : 2;
            }
            finally { Marshal.FreeHGlobal(b); Native.CloseHandle(h); }
        }

        public static bool SetEco(int pid, int mode, out string err)
        {
            if (Demo.On) return Demo.SetProp(pid, 2, mode, out err);
            err = "";
            IntPtr h = Open(pid, Native.PROCESS_SET_INFORMATION);
            if (h == IntPtr.Zero) { err = Err(Marshal.GetLastWin32Error()); return false; }
            IntPtr b = Marshal.AllocHGlobal(12);
            try
            {
                Marshal.WriteInt32(b, 0, 1);                       // Version
                Marshal.WriteInt32(b, 4, mode == 0 ? 0 : 1);       // ControlMask: 0=交还系统
                Marshal.WriteInt32(b, 8, mode == 1 ? 1 : 0);       // StateMask: 1=开启节流
                if (Native.SetProcessInformation(h, ProcessPowerThrottling, b, 12)) return true;
                err = Err(Marshal.GetLastWin32Error()); return false;
            }
            finally { Marshal.FreeHGlobal(b); Native.CloseHandle(h); }
        }

        // ---- 工作集上限 ----
        public static bool GetWsLimit(int pid, out ulong min, out ulong max, out uint flags)
        {
            min = max = 0; flags = 0;
            if (Demo.On) return Demo.GetWs(pid, out min, out max, out flags);
            IntPtr h = Open(pid, Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) return false;
            try
            {
                UIntPtr a, b;
                if (!Native.GetProcessWorkingSetSizeEx(h, out a, out b, out flags)) return false;
                min = a.ToUInt64(); max = b.ToUInt64(); return true;
            }
            finally { Native.CloseHandle(h); }
        }

        // hard=true: 硬上限,进程工作集绝不会超过(超出部分被换出,可能引发该进程剧烈换页)
        // hard=false: 软上限,系统在内存紧张时按此修剪,宽松时允许超出
        public static bool SetWsMax(int pid, ulong maxBytes, bool hard, out string err)
        {
            if (Demo.On) return Demo.SetWs(pid, maxBytes, (hard ? 0x4u : 0x8u) | 0x2u, out err);
            err = "";
            IntPtr h = Open(pid, Native.PROCESS_SET_QUOTA | Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) { err = Err(Marshal.GetLastWin32Error()); return false; }
            try
            {
                UIntPtr cmin, cmax; uint cf;
                ulong minB = 204800;
                if (Native.GetProcessWorkingSetSizeEx(h, out cmin, out cmax, out cf) && cmin.ToUInt64() > 0) minB = Math.Min(cmin.ToUInt64(), maxBytes / 2);
                if (minB < 204800) minB = 204800;
                uint flags = hard ? 0x4u : 0x8u;   // MAX_ENABLE / MAX_DISABLE
                flags |= 0x2u;                      // MIN_DISABLE
                if (Native.SetProcessWorkingSetSizeEx(h, new UIntPtr(minB), new UIntPtr(maxBytes), flags)) return true;
                err = Err(Marshal.GetLastWin32Error()); return false;
            }
            finally { Native.CloseHandle(h); }
        }

        // 取消上限 = 恢复系统默认的软限制(会同时触发一次修剪,之后可自由增长)
        public static bool ClearWsLimit(int pid, out string err)
        {
            if (Demo.On) return Demo.SetWs(pid, 1413120UL, 0xAu, out err);
            err = "";
            IntPtr h = Open(pid, Native.PROCESS_SET_QUOTA);
            if (h == IntPtr.Zero) { err = Err(Marshal.GetLastWin32Error()); return false; }
            try
            {
                if (Native.SetProcessWorkingSetSizeEx(h, new UIntPtr(204800UL), new UIntPtr(1413120UL), 0xAu)) return true;
                err = Err(Marshal.GetLastWin32Error()); return false;
            }
            finally { Native.CloseHandle(h); }
        }

        // 修剪工作集:成功返回释放的字节数(估算),失败返回 -1
        public static long Trim(int pid)
        {
            if (Demo.On) return Demo.Trim(pid);
            IntPtr h = Open(pid, Native.PROCESS_SET_QUOTA | Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) return -1;
            try
            {
                Native.PROCESS_MEMORY_COUNTERS before, after;
                before = new Native.PROCESS_MEMORY_COUNTERS(); after = new Native.PROCESS_MEMORY_COUNTERS();
                int cb = Marshal.SizeOf(typeof(Native.PROCESS_MEMORY_COUNTERS));
                bool hasBefore = Native.GetProcessMemoryInfo(h, out before, cb);
                UIntPtr all = new UIntPtr(ulong.MaxValue);
                if (!Native.SetProcessWorkingSetSizeEx(h, all, all, 0)) return -1;
                if (hasBefore && Native.GetProcessMemoryInfo(h, out after, cb))
                {
                    long d = (long)before.WorkingSetSize.ToUInt64() - (long)after.WorkingSetSize.ToUInt64();
                    return d > 0 ? d : 0;
                }
                return 0;
            }
            finally { Native.CloseHandle(h); }
        }

        public static bool Kill(int pid, out string err) { return Kill(pid, 0, out err); }

        // createTime = 进程表里记下的创建时间(0 = 不核对)。拿到句柄以后再核对一次"还是不是那个进程":
        // 选中之后它可能已经退出、PID 被别的进程用上了。同时按真实的映像名再拦一次系统关键进程(界面上的拦截只是第一道)
        public static bool Kill(int pid, long createTime, out string err)
        {
            if (Demo.On) return Demo.Kill(pid, out err);
            err = "";
            IntPtr h = Open(pid, Native.PROCESS_TERMINATE | Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) { err = Err(Marshal.GetLastWin32Error()); return false; }
            try
            {
                long c, x, k, u;
                if (createTime != 0 && (!Native.GetProcessTimes(h, out c, out x, out k, out u) || c != createTime))
                { err = "这个进程已经退出,PID 现在属于别的进程,没有结束任何进程"; return false; }
                StringBuilder sb = new StringBuilder(1024);
                int n = sb.Capacity;
                if (Native.QueryFullProcessImageName(h, 0, sb, ref n) && Protect.IsCritical(System.IO.Path.GetFileName(sb.ToString())))
                { err = Err(5); return false; }
                if (Native.TerminateProcess(h, 1)) return true;
                err = Err(Marshal.GetLastWin32Error()); return false;
            }
            finally { Native.CloseHandle(h); }
        }

        // ---- 组合动作 ----
        // 降级为后台:低内存优先级 + 低于正常 CPU 优先级 + 效率模式,并修剪一次
        public static string Demote(int pid)
        {
            string e1, e2, e3, e4;
            bool a = SetMemPrio(pid, 2, out e1);
            bool b = SetPriIndex(pid, 1, out e2);
            bool c = SetEco(pid, 1, out e3);
            bool io = SetIoPrio(pid, 1, out e4);
            long freed = Trim(pid);
            StringBuilder sb = new StringBuilder();
            sb.Append("内存优先级 " + (a ? "→2" : "失败(" + e1 + ")"));
            sb.Append(";CPU优先级 " + (b ? "→低于正常" : "失败(" + e2 + ")"));
            sb.Append(";效率模式 " + (c ? "→开启" : "失败(" + e3 + ")"));
            sb.Append(";I/O优先级 " + (io ? "→低" : "失败(" + e4 + ")"));
            sb.Append(";修剪 " + (freed >= 0 ? "释放约 " + Fmt.Bytes((ulong)freed) : "失败"));
            return sb.ToString();
        }

        public static string Restore(int pid)
        {
            string e1, e2, e3, e4 = "", e5, e6;
            bool a = SetMemPrio(pid, 5, out e1);
            bool b = SetPriIndex(pid, 2, out e2);
            bool c = SetEco(pid, 0, out e3);
            bool io = SetIoPrio(pid, 2, out e5);
            bool af = GetAffPreset(pid) == 0 || SetAffinity(pid, 0, out e6);
            ulong mn, mx; uint fl;
            bool d = true;
            if (GetWsLimit(pid, out mn, out mx, out fl) && (fl & 0x5) != 0) d = ClearWsLimit(pid, out e4);
            StringBuilder sb = new StringBuilder();
            sb.Append("内存优先级 " + (a ? "→5" : "失败(" + e1 + ")"));
            sb.Append(";CPU优先级 " + (b ? "→正常" : "失败(" + e2 + ")"));
            sb.Append(";效率模式 " + (c ? "→系统默认" : "失败(" + e3 + ")"));
            if (!d) sb.Append(";取消硬上限失败(" + e4 + ")");
            if (!io) sb.Append(";I/O优先级恢复失败(" + e5 + ")");
            if (!af) sb.Append(";CPU范围恢复失败");
            return sb.ToString();
        }

        // 应用一条规则到一个进程,返回描述;全部"不改"时返回 null
        public static string ApplyRule(ProcRow r, ProcRule rule)
        {
            if (Protect.IsCritical(r.Name)) return null;
            StringBuilder sb = new StringBuilder();
            string e;
            if (rule.MemPrio >= 1 && rule.MemPrio <= 5)
                sb.Append(SetMemPrio(r.Pid, rule.MemPrio, out e) ? "内存优先级→" + rule.MemPrio + " " : "内存优先级失败(" + e + ") ");
            if (rule.PriClass >= 1 && rule.PriClass <= 5)
                sb.Append(SetPriIndex(r.Pid, rule.PriClass - 1, out e) ? "CPU优先级→" + PriNames[rule.PriClass - 1] + " " : "CPU优先级失败(" + e + ") ");
            if (rule.Eco >= 1 && rule.Eco <= 3)
                sb.Append(SetEco(r.Pid, rule.Eco == 1 ? 1 : (rule.Eco == 2 ? 2 : 0), out e) ? "效率模式→" + (rule.Eco == 1 ? "开" : (rule.Eco == 2 ? "关" : "默认")) + " " : "效率模式失败(" + e + ") ");
            if (rule.IoPrio >= 1 && rule.IoPrio <= 3)
                sb.Append(SetIoPrio(r.Pid, rule.IoPrio - 1, out e) ? "I/O优先级→" + IoNames[rule.IoPrio - 1] + " " : "I/O优先级失败(" + e + ") ");
            if (rule.Affinity >= 1 && rule.Affinity <= 4)
                sb.Append(SetAffinity(r.Pid, rule.Affinity - 1, out e) ? "CPU范围→" + AffLabels()[rule.Affinity - 1] + " " : "CPU范围失败(" + e + ") ");
            if (rule.WsMaxMB > 0)
                sb.Append(SetWsMax(r.Pid, (ulong)rule.WsMaxMB * 1048576UL, rule.WsHard, out e) ? "工作集" + (rule.WsHard ? "硬" : "软") + "上限→" + rule.WsMaxMB + "MB " : "工作集上限失败(" + e + ") ");
            return sb.Length == 0 ? null : sb.ToString().TrimEnd();
        }
    }
}
