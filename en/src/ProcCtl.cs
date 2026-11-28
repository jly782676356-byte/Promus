using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Promus
{
    // Per-process resource controls: memory priority, CPU priority, Efficiency mode (EcoQoS), working set limit, trim, end
    internal static class ProcCtl
    {
        const int ProcessMemoryPriority = 0;
        const int ProcessPowerThrottling = 4;

        public static readonly string[] MemPrioNames = {
            "5 - Normal (default)", "4 - Below normal", "3 - Medium", "2 - Low", "1 - Very low"
        };
        public static readonly string[] PriNames = { "Idle", "Below normal", "Normal", "Above normal", "High" };
        public static readonly uint[] PriValues = { 0x40, 0x4000, 0x20, 0x8000, 0x80 };
        public static readonly string[] EcoNames = { "System default", "On (throttled, saves power)", "Off (force full speed)" };

        public static string Err(int code) { return new Win32Exception(code).Message; }

        // ---- I/O priority: 0 very low 1 low 2 normal (IO_PRIORITY_HINT), -1 if the read fails ----
        const int ProcessIoPriority = 33;
        public static readonly string[] IoNames = { "Very low", "Low", "Normal" };

        // Demo mode: every function below that reads / changes a process first hands off to Demo (which only touches the fake process table) and never calls OpenProcess on a real process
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

        // ---- CPU affinity (core range) presets: 0 all 1 first half 2 second half 3 one thread per core (even-numbered logical cores) ----
        public static string[] AffLabels()
        {
            int n = Math.Min(64, Sys.Cores), half = Math.Max(1, n / 2);
            return new string[] { "All cores (" + n + ")", "First half (0–" + (half - 1) + ")", "Second half (" + half + "–" + (n - 1) + ")", "One thread per core (even)" };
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

        // Returns the preset matching the current mask; -1 if it is not a preset; -2 if the read fails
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
                if (mask == 0) { err = "The range does not overlap the cores the system allows"; return false; }
                if (Native.SetProcessAffinityMask(h, new UIntPtr(mask))) return true;
                err = Err(Marshal.GetLastWin32Error()); return false;
            }
            finally { Native.CloseHandle(h); }
        }

        static IntPtr Open(int pid, uint access)
        {
            if (Demo.On) return IntPtr.Zero;        // Safety net: in demo mode any call that slips through still cannot open a real process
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

        // ---- Memory priority (1..5), -1 if the read fails ----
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

        // ---- CPU priority class ----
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

        // ---- Efficiency mode (EcoQoS / power throttling): 0 system default 1 on 2 off, -1 on failure ----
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
                Marshal.WriteInt32(b, 4, mode == 0 ? 0 : 1);       // ControlMask: 0 = hand back to the system
                Marshal.WriteInt32(b, 8, mode == 1 ? 1 : 0);       // StateMask: 1 = throttling on
                if (Native.SetProcessInformation(h, ProcessPowerThrottling, b, 12)) return true;
                err = Err(Marshal.GetLastWin32Error()); return false;
            }
            finally { Marshal.FreeHGlobal(b); Native.CloseHandle(h); }
        }

        // ---- Working set limit ----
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

        // hard=true: hard limit, the process's working set never exceeds it (the excess is paged out, which may cause heavy paging for that process)
        // hard=false: soft limit, the system trims to it when memory is tight and allows exceeding it when memory is plentiful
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

        // Removing the limit = restore the system's default soft limit (this also triggers one trim; afterwards it can grow freely)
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

        // Trim the working set: returns the bytes freed (estimate) on success, -1 on failure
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

        // createTime = creation time recorded in the process table (0 = don't verify). After getting the handle, verify once more that it is "still the same process":
        // it may have exited after being selected and its PID been reused by another process. Also block system-critical processes again by their real image name (the block in the UI is only the first line of defense)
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
                { err = "the process has already exited and its PID now belongs to another process; nothing was ended"; return false; }
                StringBuilder sb = new StringBuilder(1024);
                int n = sb.Capacity;
                if (Native.QueryFullProcessImageName(h, 0, sb, ref n) && Protect.IsCritical(System.IO.Path.GetFileName(sb.ToString())))
                { err = Err(5); return false; }
                if (Native.TerminateProcess(h, 1)) return true;
                err = Err(Marshal.GetLastWin32Error()); return false;
            }
            finally { Native.CloseHandle(h); }
        }

        // ---- Combined actions ----
        // Demote to background: low memory priority + below-normal CPU priority + Efficiency mode, plus one trim
        public static string Demote(int pid)
        {
            string e1, e2, e3, e4;
            bool a = SetMemPrio(pid, 2, out e1);
            bool b = SetPriIndex(pid, 1, out e2);
            bool c = SetEco(pid, 1, out e3);
            bool io = SetIoPrio(pid, 1, out e4);
            long freed = Trim(pid);
            StringBuilder sb = new StringBuilder();
            sb.Append("Memory priority " + (a ? "→2" : "failed (" + e1 + ")"));
            sb.Append("; CPU priority " + (b ? "→Below normal" : "failed (" + e2 + ")"));
            sb.Append("; Efficiency mode " + (c ? "→On" : "failed (" + e3 + ")"));
            sb.Append("; I/O priority " + (io ? "→Low" : "failed (" + e4 + ")"));
            sb.Append("; Trim " + (freed >= 0 ? "freed about " + Fmt.Bytes((ulong)freed) : "failed"));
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
            sb.Append("Memory priority " + (a ? "→5" : "failed (" + e1 + ")"));
            sb.Append("; CPU priority " + (b ? "→Normal" : "failed (" + e2 + ")"));
            sb.Append("; Efficiency mode " + (c ? "→System default" : "failed (" + e3 + ")"));
            if (!d) sb.Append("; removing the hard limit failed (" + e4 + ")");
            if (!io) sb.Append("; restoring I/O priority failed (" + e5 + ")");
            if (!af) sb.Append("; restoring the CPU range failed");
            return sb.ToString();
        }

        // Apply one rule to one process and return a description; returns null when everything is "unchanged"
        public static string ApplyRule(ProcRow r, ProcRule rule)
        {
            if (Protect.IsCritical(r.Name)) return null;
            StringBuilder sb = new StringBuilder();
            string e;
            if (rule.MemPrio >= 1 && rule.MemPrio <= 5)
                sb.Append(SetMemPrio(r.Pid, rule.MemPrio, out e) ? "Memory priority → " + rule.MemPrio + " " : "Memory priority failed (" + e + ") ");
            if (rule.PriClass >= 1 && rule.PriClass <= 5)
                sb.Append(SetPriIndex(r.Pid, rule.PriClass - 1, out e) ? "CPU priority → " + PriNames[rule.PriClass - 1] + " " : "CPU priority failed (" + e + ") ");
            if (rule.Eco >= 1 && rule.Eco <= 3)
                sb.Append(SetEco(r.Pid, rule.Eco == 1 ? 1 : (rule.Eco == 2 ? 2 : 0), out e) ? "Efficiency mode → " + (rule.Eco == 1 ? "On" : (rule.Eco == 2 ? "Off" : "Default")) + " " : "Efficiency mode failed (" + e + ") ");
            if (rule.IoPrio >= 1 && rule.IoPrio <= 3)
                sb.Append(SetIoPrio(r.Pid, rule.IoPrio - 1, out e) ? "I/O priority → " + IoNames[rule.IoPrio - 1] + " " : "I/O priority failed (" + e + ") ");
            if (rule.Affinity >= 1 && rule.Affinity <= 4)
                sb.Append(SetAffinity(r.Pid, rule.Affinity - 1, out e) ? "CPU affinity → " + AffLabels()[rule.Affinity - 1] + " " : "CPU affinity failed (" + e + ") ");
            if (rule.WsMaxMB > 0)
                sb.Append(SetWsMax(r.Pid, (ulong)rule.WsMaxMB * 1048576UL, rule.WsHard, out e) ? "Working set" + (rule.WsHard ? " hard" : " soft") + " limit → " + rule.WsMaxMB + "MB " : "Working set limit failed (" + e + ") ");
            return sb.Length == 0 ? null : sb.ToString().TrimEnd();
        }
    }
}
