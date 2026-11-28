using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Promus
{
    // 所有 Win32 / NT 原生调用集中在这里
    internal static class Native
    {
        public const uint PROCESS_TERMINATE = 0x0001;
        public const uint PROCESS_SET_QUOTA = 0x0100;
        public const uint PROCESS_SET_INFORMATION = 0x0200;
        public const uint PROCESS_QUERY_INFORMATION = 0x0400;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength; public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PERFORMANCE_INFORMATION
        {
            public uint cb;
            public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
            public uint HandleCount, ProcessCount, ThreadCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_MEMORY_COUNTERS
        {
            public uint cb, PageFaultCount;
            public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
                QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct TOKEN_PRIVILEGES { public int Count; public long Luid; public int Attr; }

        // ---- 进程 ----
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetThreadPriority(IntPtr h, int p);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool TerminateProcess(IntPtr h, uint code);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetProcessWorkingSetSizeEx(IntPtr h, UIntPtr min, UIntPtr max, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetProcessWorkingSetSizeEx(IntPtr h, out UIntPtr min, out UIntPtr max, out uint flags);
        [DllImport("kernel32.dll")] public static extern uint GetPriorityClass(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetPriorityClass(IntPtr h, uint cls);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetProcessInformation(IntPtr h, int cls, IntPtr buf, int size);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetProcessInformation(IntPtr h, int cls, IntPtr buf, int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder sb, ref int size);
        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo", SetLastError = true)]
        public static extern bool GetProcessMemoryInfo(IntPtr h, out PROCESS_MEMORY_COUNTERS c, int cb);

        // ---- 系统内存 ----
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX s);
        [DllImport("psapi.dll", SetLastError = true)] public static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION p, int cb);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetSystemFileCacheSize(IntPtr min, IntPtr max, uint flags);
        [DllImport("ntdll.dll")] public static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int retLen);
        [DllImport("ntdll.dll")] public static extern int NtSetSystemInformation(int cls, IntPtr buf, int len);

        // ---- I/O 优先级 / 亲和性 / 热键 / 动态加载 ----
        [DllImport("ntdll.dll")] public static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int ret);
        [DllImport("ntdll.dll")] public static extern int NtSetInformationProcess(IntPtr h, int cls, IntPtr buf, int len);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetProcessAffinityMask(IntPtr h, out UIntPtr proc, out UIntPtr sys);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetProcessAffinityMask(IntPtr h, UIntPtr mask);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int idx, int val);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr LoadLibrary(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] public static extern IntPtr GetProcAddress(IntPtr h, string name);

        // ---- 令牌/权限 ----
        [DllImport("advapi32.dll", SetLastError = true)] public static extern bool OpenProcessToken(IntPtr p, uint access, out IntPtr tok);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool LookupPrivilegeValue(string sys, string name, out long luid);
        [DllImport("advapi32.dll", SetLastError = true)] public static extern bool AdjustTokenPrivileges(IntPtr tok, bool disableAll, ref TOKEN_PRIVILEGES ns, int len, IntPtr prev, IntPtr retLen);

        // ---- 窗口 / 外观 ----
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr hMon, ref MONITORINFO mi);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int idx);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] public static extern int SetWindowTheme(IntPtr h, string app, string idlist);
    }

    // 运行环境:权限、核心数等
    internal static class Sys
    {
        public static bool IsAdmin;
        public static bool PrivProfile, PrivQuota, PrivDebug;
        public static int SelfPid, SessionId;
        public static int Cores = 1;

        public static void Init()
        {
            System.Diagnostics.Process me = System.Diagnostics.Process.GetCurrentProcess();
            SelfPid = me.Id; SessionId = me.SessionId;
            Cores = Math.Max(1, Environment.ProcessorCount);
            if (Demo.On)
            {
                // 演示模式:假装是 32 线程的机器、已经提权(界面显示完整功能,也就没有「点击提权」这条会真的弹 UAC 的路);
                // 不去开启任何真实的特权 —— 所有系统级操作在演示模式下都只改假数据
                Cores = Demo.Threads; SessionId = 1;          // 演示进程表里,用户程序都在会话 1
                IsAdmin = PrivProfile = PrivQuota = PrivDebug = true;
                return;
            }
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                IsAdmin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { IsAdmin = false; }
            if (IsAdmin)
            {
                PrivProfile = EnablePrivilege("SeProfileSingleProcessPrivilege");
                PrivQuota = EnablePrivilege("SeIncreaseQuotaPrivilege");
                PrivDebug = EnablePrivilege("SeDebugPrivilege");
            }
        }

        public static bool EnablePrivilege(string name)
        {
            IntPtr tok;
            if (!Native.OpenProcessToken(Native.GetCurrentProcess(), 0x28, out tok)) return false; // ADJUST|QUERY
            try
            {
                Native.TOKEN_PRIVILEGES tp = new Native.TOKEN_PRIVILEGES();
                tp.Count = 1; tp.Attr = 2; // SE_PRIVILEGE_ENABLED
                if (!Native.LookupPrivilegeValue(null, name, out tp.Luid)) return false;
                Native.AdjustTokenPrivileges(tok, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
                return Marshal.GetLastWin32Error() == 0; // 1300 = 未持有该权限
            }
            finally { Native.CloseHandle(tok); }
        }
    }

    internal sealed class FgInfo
    {
        public int Pid;
        public string Name = "";
        public bool Fullscreen;   // 前台窗口铺满整个显示器(独占全屏 / 无边框全屏)
        public bool IsGameListed; // 前台进程在用户的游戏名单里
        public bool Gaming { get { return Fullscreen || IsGameListed; } }
    }

    internal static class FgProbe
    {
        const int GWL_STYLE = -16;
        const int WS_CAPTION = 0x00C00000;

        // 只用几个廉价的 user32 调用,不碰 shell,避免任何跨进程 RPC
        public static void Query(out int pid, out bool fullscreen)
        {
            pid = 0; fullscreen = false;
            if (Demo.On) { pid = Demo.FgPid; return; }      // 演示模式:不看真实的前台窗口;假装前台是编辑器,没有全屏游戏
            IntPtr h = Native.GetForegroundWindow();
            if (h == IntPtr.Zero) return;
            uint p; Native.GetWindowThreadProcessId(h, out p); pid = (int)p;
            StringBuilder sb = new StringBuilder(64);
            Native.GetClassName(h, sb, 64);
            string cls = sb.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return;
            Native.RECT r;
            if (!Native.GetWindowRect(h, out r)) return;
            IntPtr mon = Native.MonitorFromWindow(h, 2);
            Native.MONITORINFO mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (!Native.GetMonitorInfo(mon, ref mi)) return;
            bool covers = r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top
                       && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
            if (!covers) return;
            // 带标题栏的"最大化"窗口(任务栏自动隐藏时也会铺满)不算全屏
            int style = Native.GetWindowLong(h, GWL_STYLE);
            if ((style & WS_CAPTION) == WS_CAPTION) return;
            fullscreen = true;
        }
    }
}
