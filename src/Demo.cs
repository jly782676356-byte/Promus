using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace Promus
{
    // 演示模式(--demo)的假数据源。
    // 界面上看到的一切(内存、进程表、显存、功耗、温度、风扇、磁盘网络、显卡偏好)都从这里算出来,不读真实机器;
    // 所有"会动系统"的操作(清理、修剪 / 结束进程、改优先级、写显卡偏好)也只改这里的假模型,再报一个像样的结果。
    // 各个真实的读取 / 修改函数开头都有一句 if (Demo.On) return Demo.X(...);
    //
    // 数据 = 时间 t(秒)的确定函数:慢正弦 + 固定种子的平滑起伏,所以同一个 t 画出来的图永远一样。
    //   平时:t 跟着真实时间走,界面是活的;
    //   定格(--shots 截图时默认,或加 --demo-hold):t 固定在 0,每次截出来的数字都一样;要截"活的"加 --demo-live。
    // 硬件档位(--demo-hw=…):full 华硕笔记本 + NVIDIA 独显 + 核显 + 电池 / noasus 不是华硕(读不到风扇)/
    //   nonvidia 有独显但没有 NVML(没有 GPU 功耗和温度)/ nogpu 只有核显(读不到显存)/ desktop 台式机(没有电池,不是华硕)。
    //   "没有这种硬件"是照着真实读取函数在缺硬件时留下的样子给的(-1、空状态、Available=false),界面走的是同一条路。
    internal static class Demo
    {
        public static readonly bool On;
        public static readonly string Hw = "full";
        public static readonly bool Hold;
        public static readonly bool HasDgpu = true, HasNvml = true, HasAsus = true, HasBattery = true;
        public const int Threads = 32, CoreCount = 16;

        const uint Seed = 20260115;
        const double TotalMB = 32614;            // 物理内存 31.85 GB
        const double PagefileMB = 12288;
        const double VramTotalMB = 12282;
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static readonly object gate = new object();

        static Demo()
        {
            On = AppPaths.Demo;
            if (!On) return;
            string hw = AppPaths.DemoHw;
            if (hw == "noasus" || hw == "nonvidia" || hw == "nogpu" || hw == "desktop") Hw = hw;
            HasDgpu = Hw != "nogpu";
            HasNvml = Hw == "full" || Hw == "noasus" || Hw == "desktop";
            HasAsus = Hw == "full" || Hw == "nonvidia" || Hw == "nogpu";
            HasBattery = Hw != "desktop";
            bool hold = Environment.GetEnvironmentVariable("PROMUS_DEMO_HOLD") == "1", live = false, shots = false;
            try
            {
                foreach (string a in Environment.GetCommandLineArgs())
                {
                    if (a == "--demo-hold") hold = true;
                    else if (a == "--demo-live") live = true;
                    else if (a.StartsWith("--shots=", StringComparison.Ordinal)) shots = true;
                }
            }
            catch { }
            Hold = !live && (hold || shots);
            Build();
        }

        // ================= 时间与起伏 =================
        public static double T { get { return Hold ? 0.0 : clock.Elapsed.TotalSeconds; } }

        static double Hash(int ch, int i)
        {
            unchecked
            {
                uint h = (uint)ch * 374761393u + (uint)i * 668265263u + Seed;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / 16777216.0;
            }
        }

        // 平滑的随机起伏(-1..1):每 period 秒取一个随机点,中间平滑过渡
        static double Noise(int ch, double t, double period)
        {
            double x = t / period, fl = Math.Floor(x), f = x - fl;
            int i = (int)fl;
            f = f * f * (3 - 2 * f);
            return (Hash(ch, i) * (1 - f) + Hash(ch, i + 1) * f) * 2 - 1;
        }

        static double Wave(double t, double period, double phase) { return Math.Sin(2 * Math.PI * (t / period + phase)); }
        static double Clamp(double v, double lo, double hi) { return v < lo ? lo : (v > hi ? hi : v); }
        static ulong Bytes(double mb) { return mb <= 0 ? 0UL : (ulong)(mb * 1048576.0); }

        // 清理之后的效果:一个量被"拿掉"一块,之后按时间常数慢慢长回来(定格时 t 不动,就一直保持清理后的样子)
        sealed class Cut
        {
            public double Amount, At = -1e9, Tau;
            public Cut(double tau) { Tau = tau; }
            public double Get(double t) { return t < At ? 0 : Amount * Math.Exp(-(t - At) / Tau); }
            public void Add(double a, double t) { Amount = Get(t) + a; At = t; }
        }
        static readonly Cut cutSys = new Cut(240), cutLow = new Cut(420), cutNorm = new Cut(600), cutMod = new Cut(150), cutCache = new Cut(300);

        // ================= 进程表 =================
        sealed class Proc
        {
            public int Pid, Threads, Handles;
            public string Name = "", Path = "";
            public double Ws, Priv, Commit;                 // MB(t = 0 时)
            public double Cpu, Pf, Wob = 0.015, IdleMin, BusyMin, Trend, Leak, HandleSlope, DVram, IVram;
            public long Create;
            public bool Staged, Dead;
            // 演示里"改进程"只改下面这些
            public int MemPrio = 5, Pri = 2, Eco, Io = 2, Aff;
            public ulong WsMax = 1413120UL; public uint WsFlags = 0xA;
            public double TrimAt = -1e9, TrimFrac;
        }

        static readonly List<Proc> procs = new List<Proc>();
        static readonly Dictionary<int, Proc> byPid = new Dictionary<int, Proc>();
        static bool stageOn;
        static readonly long baseCreate = new DateTime(2026, 1, 12, 8, 30, 0, DateTimeKind.Utc).ToFileTimeUtc();
        public const int FgPid = 10212;                     // 假装前台是编辑器(不是全屏游戏)

        static Proc A(int pid, string name, string path, double ws, double priv, double commit, int threads, int handles, double cpu)
        {
            Proc p = new Proc();
            p.Pid = pid; p.Name = name; p.Path = path; p.Ws = ws; p.Priv = priv; p.Commit = commit; p.Threads = threads; p.Handles = handles; p.Cpu = cpu;
            p.Create = baseCreate + pid * 10000000L;
            p.Pf = cpu * 160 + ws * 0.02;
            p.IdleMin = cpu < 0.5 ? 2 + Math.Floor(Hash(pid, 3) * 170) : 0;
            procs.Add(p); byPid[pid] = p;
            return p;
        }

        static void Build()
        {
            const string S = @"C:\Windows\System32\";
            const string Chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
            const string Code = @"C:\Program Files\Microsoft VS Code\Code.exe";
            const string Discord = @"C:\Program Files\Discord\Discord.exe";
            const string Spotify = @"C:\Program Files\Spotify\Spotify.exe";
            Proc p;
            // ---- 系统 ----
            A(4, "System", "", 0.2, 0.1, 0.2, 286, 9840, 0.3);
            A(148, "Registry", "", 82, 13, 16, 4, 0, 0);
            A(628, "smss.exe", S + "smss.exe", 1.2, 0.4, 1.1, 2, 58, 0);
            A(852, "csrss.exe", S + "csrss.exe", 5.6, 1.9, 2.3, 13, 742, 0);
            A(948, "wininit.exe", S + "wininit.exe", 6.8, 1.4, 1.6, 2, 164, 0);
            A(960, "csrss.exe", S + "csrss.exe", 7.4, 2.6, 3.1, 15, 1128, 0.1);
            A(1028, "services.exe", S + "services.exe", 11.6, 5.2, 5.9, 8, 812, 0);
            A(1044, "winlogon.exe", S + "winlogon.exe", 11.2, 2.8, 3.2, 4, 286, 0);
            A(1068, "lsass.exe", S + "lsass.exe", 25.4, 8.6, 9.8, 10, 1620, 0);
            A(1188, "fontdrvhost.exe", S + "fontdrvhost.exe", 9.6, 3.1, 3.8, 5, 42, 0);
            int[] svcPid = { 1244, 1356, 1420, 1712, 2156, 2760, 3212, 4020 };
            double[] svcWs = { 38, 24, 68, 112, 15, 54, 86, 27 };
            for (int i = 0; i < svcPid.Length; i++)
                A(svcPid[i], "svchost.exe", S + "svchost.exe", svcWs[i], svcWs[i] * 0.42, svcWs[i] * 0.55, 6 + (int)(svcWs[i] / 5), 180 + (int)(svcWs[i] * 11), 0);
            p = A(1532, "dwm.exe", S + "dwm.exe", 226, 104, 312, 24, 2940, 0.7); p.DVram = 438; p.IVram = 92;
            A(3024, "Memory Compression", "", 648, 648, 4, 54, 0, 0.1).Wob = 0.004;
            A(3548, "spoolsv.exe", S + "spoolsv.exe", 14.8, 5.6, 6.9, 9, 468, 0);
            A(3996, "audiodg.exe", S + "audiodg.exe", 23.6, 11.2, 12.8, 7, 312, 0.1);
            A(4404, "MsMpEng.exe", @"C:\Program Files\Windows Defender\MsMpEng.exe", 292, 238, 418, 38, 1164, 0.3);
            A(6140, "sihost.exe", S + "sihost.exe", 32, 9, 11, 14, 624, 0);
            A(6276, "taskhostw.exe", S + "taskhostw.exe", 18.4, 6, 8, 9, 342, 0);
            p = A(6548, "explorer.exe", @"C:\Windows\explorer.exe", 252, 122, 204, 98, 4260, 0.2); p.DVram = 66; p.IVram = 14;
            p = A(6804, "SearchHost.exe", @"C:\Windows\SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\SearchHost.exe", 176, 92, 168, 62, 1480, 0); p.DVram = 26;
            A(6832, "StartMenuExperienceHost.exe", @"C:\Windows\SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost.exe", 88, 36, 60, 28, 820, 0);
            A(7036, "ShellExperienceHost.exe", @"C:\Windows\SystemApps\ShellExperienceHost_cw5n1h2txyewy\ShellExperienceHost.exe", 76, 31, 52, 24, 760, 0);
            A(7120, "RuntimeBroker.exe", S + "RuntimeBroker.exe", 29, 8, 10, 6, 412, 0);
            A(7368, "ctfmon.exe", S + "ctfmon.exe", 22.4, 5, 6.5, 11, 468, 0);
            p = A(7556, "TextInputHost.exe", @"C:\Windows\SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\TextInputHost.exe", 61, 22, 34, 18, 590, 0); p.DVram = 12;
            // ---- 浏览器(同名多个进程:界面里合并成 ×9)----
            A(9312, "chrome.exe", Chrome, 428, 236, 318, 38, 2140, 0.3);
            p = A(9488, "chrome.exe", Chrome, 326, 188, 412, 22, 980, 0.4); p.DVram = 372;
            p = A(9604, "chrome.exe", Chrome, 712, 618, 742, 26, 620, 0.9); p.Trend = 0.7; p.Wob = 0.03;
            A(9672, "chrome.exe", Chrome, 486, 402, 498, 21, 540, 0.2).Wob = 0.02;
            A(9740, "chrome.exe", Chrome, 392, 322, 408, 19, 512, 0);
            A(9816, "chrome.exe", Chrome, 344, 276, 352, 19, 488, 0);
            A(9884, "chrome.exe", Chrome, 268, 204, 270, 17, 452, 0);
            A(9952, "chrome.exe", Chrome, 214, 158, 212, 17, 436, 0);
            A(10024, "chrome.exe", Chrome, 96, 41, 58, 12, 318, 0);
            // ---- 编辑器 ----
            A(FgPid, "Code.exe", Code, 204, 96, 148, 34, 1420, 0.2).IdleMin = 0;
            p = A(10348, "Code.exe", Code, 148, 82, 236, 18, 640, 0.1); p.DVram = 148;
            A(10424, "Code.exe", Code, 648, 552, 688, 28, 860, 0.5).Wob = 0.02;
            p = A(10540, "Code.exe", Code, 566, 498, 612, 24, 720, 0.4); p.Trend = 0.3;
            A(10616, "Code.exe", Code, 218, 176, 232, 16, 410, 0);
            A(10708, "Code.exe", Code, 98, 52, 74, 12, 286, 0);
            // ---- 聊天 / 音乐 ----
            A(11020, "Discord.exe", Discord, 232, 118, 176, 42, 1280, 0.1);
            p = A(11104, "Discord.exe", Discord, 168, 92, 214, 16, 520, 0); p.DVram = 2; p.IVram = 118;
            A(11188, "Discord.exe", Discord, 402, 338, 436, 30, 760, 0.2);
            A(11432, "Spotify.exe", Spotify, 186, 104, 158, 36, 1040, 0.3);
            p = A(11520, "Spotify.exe", Spotify, 242, 186, 268, 20, 480, 0); p.DVram = 74;
            // ---- 游戏平台 + 一个挂在后台的游戏 ----
            A(11804, "steam.exe", @"C:\Program Files (x86)\Steam\steam.exe", 166, 88, 142, 48, 1360, 0.1);
            p = A(11896, "steamwebhelper.exe", @"C:\Program Files (x86)\Steam\bin\cef\cef.win7x64\steamwebhelper.exe", 224, 162, 238, 22, 610, 0); p.DVram = 3; p.IVram = 52;
            p = A(12240, "cs2.exe", @"D:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe", 4380, 4120, 5640, 92, 1960, 2.3); p.DVram = 2260; p.Wob = 0.006;
            // ---- 跑训练的 Python、本地大模型服务 ----
            p = A(12688, "python.exe", @"C:\Python312\python.exe", 3260, 3180, 4420, 46, 620, 4.4); p.DVram = 1180; p.BusyMin = 14; p.Trend = -0.4; p.Wob = 0.012; p.Pf = 380;
            A(13040, "ollama.exe", @"C:\Program Files\Ollama\ollama.exe", 52, 28, 46, 14, 296, 0);
            p = A(13128, "llama-server.exe", @"C:\Program Files\Ollama\llama-server.exe", 2140, 2060, 7280, 24, 348, 0.2); p.DVram = 5020; p.Wob = 0.003; p.IdleMin = 6;
            // ---- 一个慢慢泄漏内存的、一个泄漏句柄的 ----
            p = A(13396, "node.exe", @"C:\Program Files\nodejs\node.exe", 1210, 1140, 1420, 22, 410, 0.8); p.Leak = 6.4;
            p = A(13612, "sync-agent.exe", @"C:\Program Files\SyncAgent\sync-agent.exe", 104, 72, 148, 18, 38400, 0.2); p.HandleSlope = 46; p.IdleMin = 0;
            // ---- 其他 ----
            p = A(13820, "WindowsTerminal.exe", @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal_1.21.3231.0_x64__8wekyb3d8bbwe\WindowsTerminal.exe", 94, 48, 82, 20, 560, 0); p.DVram = 38;
            A(13904, "pwsh.exe", @"C:\Program Files\PowerShell\7\pwsh.exe", 88, 46, 72, 16, 520, 0);
            A(14136, "Promus.exe", @"C:\Tools\Promus\Promus.exe", 46, 28, 52, 12, 420, 0.1).IdleMin = 0;
            // ---- 只在"快照对比"截图的 A、B 之间出现的:新开了一个渲染程序、多开了三个浏览器标签 ----
            p = A(14820, "blender.exe", @"C:\Program Files\Blender Foundation\Blender 4.2\blender.exe", 2310, 2180, 2960, 38, 720, 1.8); p.DVram = 720; p.Staged = true;
            A(14904, "chrome.exe", Chrome, 182, 142, 190, 17, 430, 0.1).Staged = true;
            A(14972, "chrome.exe", Chrome, 151, 116, 158, 17, 422, 0).Staged = true;
            A(15040, "chrome.exe", Chrome, 124, 92, 128, 16, 408, 0).Staged = true;

            // ---- 显卡偏好:内存里的一张表,代替注册表 HKCU\Software\Microsoft\DirectX\UserGpuPreferences ----
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            d[GpuPref.GlobalName] = "VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;";
            d[Discord] = "GpuPreference=1;";
            d[Spotify] = "GpuPreference=1;";
            d[byPid[11896].Path] = "GpuPreference=1;";
            d[byPid[12240].Path] = "SwapEffectUpgradeEnable=1;GpuPreference=2;";
            d[@"C:\Program Files\Mozilla Firefox\firefox.exe"] = "GpuPreference=1;";
            d[@"C:\Program Files\obs-studio\bin\64bit\obs64.exe"] = "GpuPreference=2;";
            prefs[RealPrefKey] = d;
        }

        static bool Alive(Proc p) { return !p.Dead && (!p.Staged || stageOn); }

        static double TrimFactor(Proc p, double t)
        {
            if (p.TrimFrac <= 0 || t < p.TrimAt) return 1;
            return 1 - p.TrimFrac * Math.Exp(-(t - p.TrimAt) / 240.0);
        }

        static double WsMB(Proc p, double t, bool trimmed)
        {
            double w = p.Ws * (1 + p.Wob * Noise(p.Pid, t, 41)) + p.Leak * t / 60.0;
            if (trimmed)
            {
                w *= TrimFactor(p, t);
                if ((p.WsFlags & 0x4) != 0) w = Math.Min(w, p.WsMax / 1048576.0);     // 硬上限
            }
            return Math.Max(0.1, w);
        }

        static double CommitMB(Proc p, double t) { return Math.Max(0.1, p.Commit * (1 + p.Wob * 0.3 * Noise(p.Pid + 100, t, 67)) + p.Leak * t / 60.0); }
        static double HandlesAt(Proc p, double t) { return Math.Max(0, p.Handles + p.HandleSlope * t / 60.0); }
        static double CpuOf(Proc p, double t) { return p.Cpu < 0.05 ? 0 : Math.Max(0, p.Cpu * (1 + 0.3 * Noise(p.Pid + 500, t, 8))); }

        // 进程表(代替 NtQuerySystemInformation)。泄漏 / 句柄泄漏的判定口径和真实的一样,只是趋势直接由模型给出
        public static List<ProcRow> Rows(int leakMBPerMin, out ulong compressed)
        {
            double t = T;
            compressed = 0;
            List<ProcRow> rows = new List<ProcRow>(procs.Count);
            lock (gate)
            {
                foreach (Proc p in procs)
                {
                    if (!Alive(p)) continue;
                    ProcRow r = new ProcRow();
                    double ws = WsMB(p, t, true), ratio = p.Priv / p.Ws;
                    r.Pid = p.Pid; r.ParentPid = 0; r.Name = p.Name; r.CreateTime = p.Create; r.Threads = p.Threads; r.Session = p.Pid < 1100 ? 0 : 1;
                    r.Handles = (int)HandlesAt(p, t);
                    r.WS = Bytes(ws); r.PrivWS = Bytes(ws * ratio); r.Commit = Bytes(CommitMB(p, t));
                    r.PeakWS = Bytes(Math.Max(WsMB(p, t, false), p.Ws) * 1.12);
                    r.CpuPct = CpuOf(p, t);
                    r.PfPerSec = Math.Max(0, p.Pf * (1 + 0.5 * Noise(p.Pid + 600, t, 5)));
                    r.PageFaults = (ulong)(p.Pf * (UptimeBaseSec + t));
                    r.IdleSecs = p.Cpu < 0.5 && p.IdleMin > 0 ? p.IdleMin * 60 + t : 0;
                    r.BusySecs = p.BusyMin > 0 ? p.BusyMin * 60 + t : 0;
                    r.LeakSlope = p.Leak > 0 ? p.Leak + 0.15 * Noise(p.Pid + 700, t, 30) : p.Trend * (1 + 0.3 * Noise(p.Pid + 700, t, 30));
                    r.Leak = p.Leak > 0 && p.Leak >= leakMBPerMin;
                    r.HandleSlope = p.HandleSlope > 0 ? p.HandleSlope + 2 * Noise(p.Pid + 800, t, 30) : 0;
                    r.HandleLeak = p.HandleSlope >= ProcessTable.HandleSlopeMin;
                    r.HandleHog = r.Handles >= ProcessTable.HandleHogAt;
                    r.Delta60 = (long)((CommitMB(p, t) - CommitMB(p, t - 60)) * 1048576.0);
                    if (p.Name == "Memory Compression") compressed = r.WS;
                    rows.Add(r);
                }
            }
            return rows;
        }

        // ================= 内存快照 =================
        static double Hf(double t)
        {
            double burst = Math.Max(0, Noise(22, t, 31) - 0.5) / 0.5;
            return 3 + 4 * (1 + Noise(21, t, 7)) + 170 * burst * burst;
        }

        static double commitPeakMB = -1;

        public static MemSnap Mem() { return MemAt(T); }

        static MemSnap MemAt(double t)
        {
            MemSnap s = new MemSnap();
            s.Time = DateTime.Now; s.CountersOk = true;
            double privFull = 0, priv = 0, commit = 0, pf = 0, hd = 0, compressed = 0;
            int n = 0, th = 0;
            lock (gate)
            {
                foreach (Proc p in procs)
                {
                    if (!Alive(p)) continue;
                    double ratio = p.Priv / p.Ws, w = WsMB(p, t, true);
                    n++; th += p.Threads; hd += HandlesAt(p, t);
                    privFull += WsMB(p, t, false) * ratio; priv += w * ratio; commit += CommitMB(p, t); pf += p.Pf;
                    if (p.Name == "Memory Compression") compressed = w;
                }
                double trimmed = Math.Max(0, privFull - priv);          // 被修剪掉的页:大部分进了备用列表,小部分进了修改页列表
                double inUse = priv + 3620 + 40 * Noise(11, t, 53) - cutSys.Get(t);
                double modified = Math.Max(24, 318 + 96 * Wave(t, 97, 0.2) + 30 * Noise(12, t, 19) + 0.25 * trimmed - cutMod.Get(t));
                double reserve = Math.Max(0, 2250 + 60 * Noise(13, t, 71) - cutLow.Get(t));
                double core = 690 + 15 * Noise(14, t, 83);
                double normal = Math.Max(60, 4480 + 120 * Wave(t, 520, 0.6) + 0.75 * trimmed + 0.9 * cutMod.Get(t) + 0.8 * cutSys.Get(t) - cutNorm.Get(t));
                double standby = reserve + core + normal;
                double free = TotalMB - inUse - modified - standby;
                if (free < 200) { normal = Math.Max(60, normal - (200 - free)); standby = reserve + core + normal; free = TotalMB - inUse - modified - standby; }
                s.Total = Bytes(TotalMB); s.InUse = Bytes(inUse); s.Modified = Bytes(modified);
                s.StandbyReserve = Bytes(reserve); s.StandbyCore = Bytes(core); s.StandbyNormal = Bytes(normal);
                s.Standby = s.StandbyReserve + s.StandbyCore + s.StandbyNormal;
                ulong sum = s.InUse + s.Modified + s.Standby;
                s.Free = s.Total > sum ? s.Total - sum : 0;
                s.Avail = s.Standby + s.Free;
                s.CommitTotal = Bytes(commit + 3050 + 25 * Noise(15, t, 61));
                s.CommitLimit = Bytes(TotalMB + PagefileMB);
                if (commitPeakMB < 0) commitPeakMB = (commit + 3050) * 1.07;
                s.CommitPeak = Math.Max(s.CommitTotal, Bytes(commitPeakMB));
                s.SystemCache = Bytes(Math.Max(120, 1860 + 40 * Noise(16, t, 89) - cutCache.Get(t)));
                s.KernelPaged = Bytes(1148 + 12 * Noise(17, t, 97));
                s.KernelNonpaged = Bytes(486 + 4 * Noise(18, t, 101));
                s.Compressed = Bytes(compressed);
                s.Handles = (uint)hd; s.Processes = (uint)n; s.Threads = (uint)th;
            }
            s.PagesInput = Hf(t); s.PagesOutput = Math.Max(0, 6 + 5 * Noise(23, t, 13)); s.PageReads = s.PagesInput / 4.0;
            s.PageFaults = Math.Max(0, pf * (1 + 0.3 * Noise(24, t, 9)));
            s.HardFaultAvg = (Hf(t) + Hf(t - 1) + Hf(t - 2) + Hf(t - 3) + Hf(t - 4)) / 5.0;
            s.PagefileUsedPct = 21 + 1.5 * Noise(25, t, 140);
            return s;
        }

        public const ulong DiskFree = 212UL * 1073741824UL;         // 页面文件所在盘的剩余空间(提交量风险校准用)

        const double UptimeBaseSec = 3 * 86400 + 4 * 3600 + 12 * 60;
        public static ulong UptimeMs() { return (ulong)((UptimeBaseSec + T) * 1000.0); }

        // 启动时补满的历史:最近 n 秒每秒一个点,截图里的曲线一开始就是满的
        public static List<MemSnap> History(int n)
        {
            List<MemSnap> l = new List<MemSnap>(n);
            Config c = Config.Cur;
            double t0 = T; DateTime now = DateTime.Now;
            for (int k = n; k >= 1; k--)
            {
                double t = t0 - k;
                MemSnap s = MemAt(t);
                s.Time = now.AddSeconds(-k);
                if (c.ShowGpu) { ulong other; s.VramUsed = VramUsedAt(t, out other); s.VramTotal = VramTotal; s.VramOther = other; }
                if (c.ShowPower)
                {
                    double pk, cr; double[] per; CpuPowerAt(t, out pk, out cr, out per);
                    s.CpuW = pk; s.CpuCoreW = cr;
                    Power.ApplyBattery(s, BatteryAt(t));
                }
                if (c.UseNvml && HasNvml) NvmlAt(t, out s.GpuPowerW, out s.GpuClockMHz, out s.GpuTempC, out s.GpuUtil);
                Power.Compose(s);
                if (c.ShowThermal)
                {
                    double mx; double[] z; ZonesAt(t, out mx, out z); s.CpuTempC = mx;
                    CoreReading cr2 = CoresAt(t); s.CpuUtil = Math.Min(100.0, cr2.Util); s.CpuFreqMHz = cr2.FreqMHz;
                }
                if (c.ShowFans && HasAsus) { int[] rpm; uint[] raw; FansAt(t, out rpm, out raw); s.Fan1Rpm = rpm[0]; s.Fan2Rpm = rpm[1]; s.Fan3Rpm = rpm[2]; }
                if (c.ShowIo) { IoReading io = IoAt(t); s.DiskReadBps = io.DiskReadBps; s.DiskWriteBps = io.DiskWriteBps; s.NetRecvBps = io.NetRecvBps; s.NetSentBps = io.NetSentBps; }
                l.Add(s);
            }
            return l;
        }

        // ================= 显存 =================
        public static ulong VramTotal { get { return HasDgpu ? Bytes(VramTotalMB) : 0UL; } }
        public static bool VramCounters { get { return HasDgpu; } }

        static double DVramMB(Proc p, double t) { return p.DVram <= 0 ? 0 : p.DVram * (1 + 0.02 * Noise(p.Pid + 300, t, 23)); }

        static ulong VramUsedAt(double t, out ulong other)
        {
            other = 0;
            if (!HasDgpu) return 0;
            double d = 0, o = 0;
            lock (gate) foreach (Proc p in procs) { if (!Alive(p)) continue; d += DVramMB(p, t); o += p.IVram; }
            other = Bytes(o + 44);
            return Bytes(Math.Min(VramTotalMB, d * 1.035 + 64));         // 适配器已用 = 各进程之和 + 一点没法归到进程头上的
        }
        public static ulong VramUsed(out ulong other) { return VramUsedAt(T, out other); }

        // 每个进程在独显 / 其余适配器(核显)上的显存。只有核显的机器(nogpu)读不到每进程的专用显存
        public static void VramSplit(Dictionary<int, ulong> dgpu, Dictionary<int, ulong> other)
        {
            if (!HasDgpu) return;
            double t = T;
            lock (gate)
                foreach (Proc p in procs)
                {
                    if (!Alive(p)) continue;
                    if (p.DVram > 0 && dgpu != null) dgpu[p.Pid] = Bytes(DVramMB(p, t));
                    if (p.IVram > 0 && other != null) other[p.Pid] = Bytes(p.IVram);
                }
        }

        // ================= NVML(GPU 功耗 / 温度 / 频率 / 占用)=================
        public static string GpuName { get { return Hw == "desktop" ? "NVIDIA GeForce RTX 4070 SUPER" : "NVIDIA GeForce RTX 4080 Laptop GPU"; } }

        static void NvmlAt(double t, out int watts, out int clock, out int temp, out int util)
        {
            double u = Clamp(31 + 13 * Wave(t, 173, 0.3) + 9 * Noise(901, t, 11), 2, 99);
            double w = 34 + 0.92 * u + 2 * Noise(902, t, 7);
            util = (int)Math.Round(u); watts = (int)Math.Round(w);
            temp = (int)Math.Round(55.5 + 0.13 * w + 1.5 * Wave(t, 400, 0.1));
            clock = (int)Math.Round(1380 + 9.5 * u);
        }
        public static void Nvml(out int watts, out int clock, out int temp, out int util) { NvmlAt(T, out watts, out clock, out temp, out util); }

        public static void NvmlMore(NvmlExtra x)
        {
            x.Name = GpuName; x.MemClockMHz = 9001; x.SlowdownC = 96; x.ShutdownC = 101; x.PState = 0; x.Throttle = 0;
            x.PowerMaxW = Hw == "desktop" ? 220 : 150;
            x.FanPct = Hw == "desktop" ? (int)Math.Round(38 + 4 * Noise(903, T, 29)) : -1;       // 笔记本显卡的风扇归主板管,NVML 读不到
        }

        // ================= CPU:逐核心占用 / 频率、功耗、温度 =================
        static readonly double[] coreBase = { 24, 11, 86, 30, 18, 7, 9, 4, 63, 10, 36, 8, 14, 5, 12, 3, 9, 4, 21, 6, 7, 3, 11, 4, 5, 2, 8, 3, 6, 2, 16, 5 };

        static CoreReading CoresAt(double t)
        {
            CoreReading r = new CoreReading();
            r.LogUtil = new double[Threads]; r.LogFreq = new double[Threads];
            double slow = 1 + 0.22 * Wave(t, 210, 0.1), su = 0, sf = 0;
            for (int i = 0; i < Threads; i++)
            {
                double u = Clamp(coreBase[i] * slow * (1 + 0.4 * Noise(1000 + i, t, 6)) + 5 * Math.Max(0, Noise(1100 + i, t, 17)), 0.5, 100);
                double f = Clamp(2550 + 25.5 * u + 110 * Noise(1200 + i, t, 9), 1400, 5380);
                r.LogUtil[i] = u; r.LogFreq[i] = f; su += u; sf += f;
            }
            r.Util = su / Threads; r.FreqMHz = sf / Threads;
            return r;
        }
        public static CoreReading Cores() { return CoresAt(T); }

        public static int[][] Topo()
        {
            int[][] g = new int[CoreCount][];
            for (int i = 0; i < CoreCount; i++) g[i] = new int[] { i * 2, i * 2 + 1 };
            return g;
        }

        static void CpuPowerAt(double t, out double pkg, out double core, out double[] perCore)
        {
            CoreReading c = CoresAt(t);
            pkg = 23 + 1.5 * c.Util + 1.5 * Noise(1300, t, 5);
            core = pkg * 0.7;
            perCore = new double[CoreCount];
            double sum = 0;
            for (int i = 0; i < CoreCount; i++) { perCore[i] = 0.5 + (c.LogUtil[i * 2] + c.LogUtil[i * 2 + 1]) * 0.03; sum += perCore[i]; }
            for (int i = 0; i < CoreCount; i++) perCore[i] = perCore[i] / sum * core;
        }
        public static void CpuPower(out double pkg, out double core, out double[] perCore) { CpuPowerAt(T, out pkg, out core, out perCore); }

        static void ZonesAt(double t, out double maxC, out double[] zones)
        {
            double pk, cr; double[] per; CpuPowerAt(t, out pk, out cr, out per);
            double c = 55 + 0.46 * pk + 1.2 * Noise(1400, t, 45);
            maxC = Math.Round(c, 1);
            zones = new double[] { maxC, Math.Round(c - 11.4 + 0.6 * Noise(1401, t, 60), 1) };
        }
        public static void Zones(out double maxC, out double[] zones) { ZonesAt(T, out maxC, out zones); }

        public static void CpuIdentity(out string name, out string baseGHz)
        {
            name = Hw == "desktop" ? "AMD Ryzen 9 9950X 16-Core Processor" : "AMD Ryzen 9 9955HX 16-Core Processor";
            baseGHz = Hw == "desktop" ? "4.3 GHz" : "2.5 GHz";
        }

        // ================= 风扇(ASUS ACPI 接口的原始读数:低 16 位 = 转速 / 100,第 16 位 = 设备存在)=================
        static void FansAt(double t, out int[] rpm, out uint[] raw)
        {
            double mx; double[] z; ZonesAt(t, out mx, out z);
            int w, clk, tmp, u; NvmlAt(t, out w, out clk, out tmp, out u);
            double[] v = { 2200 + 40 * (mx - 50), 2000 + 14 * w, (2200 + 40 * (mx - 50)) * 0.85 };
            rpm = new int[3]; raw = new uint[3];
            for (int i = 0; i < 3; i++) { int h = (int)Math.Round(v[i] / 100.0); rpm[i] = h * 100; raw[i] = 0x10000u | (uint)h; }
        }

        // 不是华硕的机器:返回 false,原因由 AsusFans 按"真实机器上不是华硕"的同一句话给出
        public static bool Fans(out int[] rpm, out uint[] raw)
        {
            if (!HasAsus) { rpm = new int[] { -1, -1, -1 }; raw = new uint[] { 0xFFFFFFFE, 0xFFFFFFFE, 0xFFFFFFFE }; return false; }
            FansAt(T, out rpm, out raw);
            return true;
        }
        public static string BoardMaker { get { return Hw == "desktop" ? "Gigabyte Technology Co., Ltd." : (HasAsus ? "ASUSTeK COMPUTER INC." : "LENOVO"); } }

        // ================= 电池 =================
        static BatInfo BatteryAt(double t)
        {
            BatInfo b = new BatInfo();
            b.Ac = true;
            if (!HasBattery) return b;                    // 台式机:没有电池,接着电源
            b.Present = true; b.MaxMWh = 90000;
            double pct = Math.Min(100, 86 + Math.Max(0, t) / 240.0);
            b.Pct = (int)pct; b.RemMWh = (uint)(900 * pct);
            b.Charging = pct < 100;
            b.RateW = b.Charging ? 14.6 + 0.8 * Noise(1500, t, 20) : 0;
            return b;
        }
        public static BatInfo Battery() { return BatteryAt(T); }

        // ================= 磁盘与网络 =================
        static IoReading IoAt(double t)
        {
            IoReading r = new IoReading();
            double rb = Math.Max(0, Noise(1600, t, 23) - 0.35) / 0.65, wb = Math.Max(0, Noise(1601, t, 29) - 0.3) / 0.7, nb = Math.Max(0, Noise(1602, t, 37) - 0.2) / 0.8;
            double rd = 1.6 + 0.8 * Noise(1603, t, 5) + 46 * rb * rb, wr = 0.9 + 0.5 * Noise(1604, t, 6) + 28 * wb * wb;
            r.DiskReadBps = Math.Max(0.05, rd) * 1048576.0; r.DiskWriteBps = Math.Max(0.05, wr) * 1048576.0;
            r.DiskBusyPct = Clamp(2 + 1.1 * (rd + wr), 0, 100);
            r.NetRecvBps = (0.38 + 0.2 * Noise(1605, t, 4) + 5.2 * nb * nb) * 1048576.0;
            r.NetSentBps = (0.06 + 0.03 * Noise(1606, t, 4) + 0.3 * nb) * 1048576.0;
            r.NetName = "Intel[R] Wi-Fi 6 AX201";
            return r;
        }
        public static IoReading Io() { return IoAt(T); }

        // ================= 单进程操作(只改假进程表)=================
        static Proc Find(int pid) { Proc p; return byPid.TryGetValue(pid, out p) && Alive(p) ? p : null; }

        public static string PathOf(int pid) { lock (gate) { Proc p = Find(pid); return p == null ? "" : p.Path; } }

        // which:0 内存优先级 1 CPU 优先级序号 2 效率模式 3 I/O 优先级 4 核心范围预设;找不到进程返回 miss
        public static int GetProp(int pid, int which, int miss)
        {
            lock (gate)
            {
                Proc p = Find(pid);
                if (p == null) return miss;
                switch (which) { case 0: return p.MemPrio; case 1: return p.Pri; case 2: return p.Eco; case 3: return p.Io; default: return p.Aff; }
            }
        }

        // 改不了的情况照真实的来:进程不在了 = 参数错误,系统关键进程 = 拒绝访问
        static Proc Target(int pid, out string err)
        {
            err = "";
            Proc p = Find(pid);
            if (p == null) err = ProcCtl.Err(87);
            else if (Protect.IsCritical(p.Name)) { err = ProcCtl.Err(5); p = null; }
            return p;
        }

        public static bool SetProp(int pid, int which, int val, out string err)
        {
            lock (gate)
            {
                Proc p = Target(pid, out err);
                if (p == null) return false;
                switch (which) { case 0: p.MemPrio = val; break; case 1: p.Pri = val; break; case 2: p.Eco = val; break; case 3: p.Io = val; break; default: p.Aff = val; break; }
                return true;
            }
        }

        public static bool GetWs(int pid, out ulong min, out ulong max, out uint flags)
        {
            min = max = 0; flags = 0;
            lock (gate)
            {
                Proc p = Find(pid);
                if (p == null) return false;
                min = 204800; max = p.WsMax; flags = p.WsFlags;
                return true;
            }
        }

        public static bool SetWs(int pid, ulong max, uint flags, out string err)
        {
            lock (gate)
            {
                Proc p = Target(pid, out err);
                if (p == null) return false;
                p.WsMax = max; p.WsFlags = flags;
                return true;
            }
        }

        // 修剪:工作集掉一大半,之后几分钟里慢慢长回来。返回释放的字节数,失败 -1
        public static long Trim(int pid)
        {
            lock (gate)
            {
                string err;
                Proc p = Target(pid, out err);
                if (p == null) return -1;
                double t = T, before = WsMB(p, t, true);
                p.TrimFrac = 0.5 + 0.25 * Hash(pid, 7); p.TrimAt = t;
                double after = WsMB(p, t, true);
                return before > after ? (long)((before - after) * 1048576.0) : 0;
            }
        }

        public static bool Kill(int pid, out string err)
        {
            lock (gate)
            {
                Proc p = Target(pid, out err);
                if (p == null) return false;
                p.Dead = true;
                return true;
            }
        }

        // ================= 系统级清理(只改假模型)=================
        // cmd:5 清空低优先级备用列表 / 3 写回修改页 / 4 清空全部备用列表 / 2 清空所有进程工作集
        public static void CleanMemList(int cmd)
        {
            MemSnap s = Mem();
            double t = T;
            lock (gate)
            {
                if (cmd == 5) { cutLow.Add(s.StandbyReserve / 1048576.0 * 0.9, t); cutSys.Add(96, t); }
                else if (cmd == 3) cutMod.Add(Math.Max(0, s.Modified / 1048576.0 - 30), t);
                else if (cmd == 4) { cutLow.Add(s.StandbyReserve / 1048576.0 * 0.97, t); cutNorm.Add(s.StandbyNormal / 1048576.0 * 0.95, t); cutSys.Add(60, t); }
                else if (cmd == 2)
                    foreach (Proc p in procs)
                        if (Alive(p) && !Protect.IsCritical(p.Name)) { p.TrimFrac = 0.45 + 0.3 * Hash(p.Pid, 9); p.TrimAt = t; }
            }
        }

        public static void CleanFileCache()
        {
            double t = T;
            lock (gate) { cutCache.Add(1380, t); cutSys.Add(340, t); }
        }

        // ================= 显卡偏好(内存里的表)=================
        public const string RealPrefKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
        static readonly Dictionary<string, Dictionary<string, string>> prefs = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        // 每个"注册表键"一张表:真实路径那张带着演示数据;自检临时换的测试键从空表开始
        static Dictionary<string, string> PrefTable(string subKey)
        {
            Dictionary<string, string> d;
            if (!prefs.TryGetValue(subKey ?? "", out d)) { d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); prefs[subKey ?? ""] = d; }
            return d;
        }

        public static Dictionary<string, string> PrefRead(string subKey)
        {
            Dictionary<string, string> r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            lock (gate)
                foreach (KeyValuePair<string, string> kv in PrefTable(subKey))
                    if (!string.Equals(kv.Key, GpuPref.GlobalName, StringComparison.OrdinalIgnoreCase)) r[kv.Key] = kv.Value;
            return r;
        }

        // val = null 表示删掉这一条
        public static void PrefWrite(string subKey, string key, string val)
        {
            lock (gate)
            {
                Dictionary<string, string> d = PrefTable(subKey);
                if (val == null) d.Remove(key); else d[key] = val;
            }
        }

        // ================= 演示用的示例设置 =================
        // 规则、保护名单、游戏名单都空着时,放几条示例进去(只在内存里,不主动存盘),「规则与名单」页和进程页的"规则 / 游戏"标记才有东西可看
        public static void SeedConfig()
        {
            Config c = Config.Cur;
            lock (c.Gate)
            {
                if (c.Rules.Count > 0 || c.ProtectText.Trim().Length > 0 || c.GamesText.Trim().Length > 0) return;
                ProcRule r1 = new ProcRule(); r1.Name = "chrome.exe"; r1.MemPrio = 3; r1.TrimOverMB = 800;
                ProcRule r2 = new ProcRule(); r2.Name = "Spotify.exe"; r2.PriClass = 2; r2.Eco = 1;
                ProcRule r3 = new ProcRule(); r3.Name = "node.exe"; r3.WsMaxMB = 2048; r3.IoPrio = 2;
                c.Rules.Add(r1); c.Rules.Add(r2); c.Rules.Add(r3);
                c.ProtectText = "llama-server.exe,obs64.exe";
                c.GamesText = "cs2.exe";
            }
            c.RebuildSets();
        }

        // ================= 截图用:快照对比的 A、B 之间"发生点什么" =================
        public static void Stage(bool on)
        {
            lock (gate) { stageOn = on; }
            Sampler.I.RefreshProcsNow();
        }
    }

    // 演示模式下的自检(--demo --selftest):真实机器的那些检查(对照真实进程、真的清理、真的写测试注册表)全部跳过,
    // 改成检查假数据自己对不对得上,以及"改动"有没有只落在假模型里
    internal static partial class SelfTest
    {
        static void DemoBody()
        {
            P("[跳过] 演示模式:不运行针对真实机器的自检(进程表对照、单进程控制、清理、显卡偏好测试键);下面只检查演示数据");
            P("硬件档位: " + Demo.Hw + "  定格=" + Demo.Hold + "  逻辑核心=" + Sys.Cores);
            string regBefore = RealGpuPrefDump();
            // 演示模式的配置和日志绝不能落进真实的数据文件夹(不打印路径本身,里面有用户名)
            string realHome = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppInfo.Name);
            Check(!string.Equals(Config.Dir.TrimEnd('\\'), realHome, StringComparison.OrdinalIgnoreCase) && string.Equals(Config.Dir, AppPaths.Home, StringComparison.OrdinalIgnoreCase),
                "数据文件夹不是真实的 %APPDATA%\\" + AppInfo.Name + "(演示模式写到临时文件夹或 PROMUS_HOME)");

            P(""); P("== 内存快照 ==");
            MemSnap s = Sampler.I.Capture();
            P("总 " + Fmt.Bytes(s.Total) + "  可用 " + Fmt.Bytes(s.Avail) + " (" + s.AvailPct.ToString("0.0") + "%)  已用 " + s.UsedPct.ToString("0.0") + "%  压力 " + s.LevelText);
            P("进程使用 " + Fmt.Bytes(s.InUse) + "  修改页 " + Fmt.Bytes(s.Modified) + "  备用 " + Fmt.Bytes(s.Standby) + "  空闲 " + Fmt.Bytes(s.Free));
            P("提交 " + Fmt.Bytes(s.CommitTotal) + " / " + Fmt.Bytes(s.CommitLimit) + " (" + s.CommitPct.ToString("0.0") + "%)  句柄 " + s.Handles + "  进程 " + s.Processes + "  线程 " + s.Threads);
            Check(s.InUse + s.Modified + s.Standby + s.Free == s.Total, "构成之和 = 总量");
            Check(s.Standby + s.Free == s.Avail, "备用 + 空闲 = 可用");
            Check(s.CommitLimit >= s.Total && s.CommitTotal < s.CommitLimit, "提交量 < 提交上限,上限 ≥ 物理内存");
            MemSnap s2 = Sampler.I.Capture();
            Check(!Demo.Hold || (s2.Avail == s.Avail && s2.CommitTotal == s.CommitTotal), "定格时两次快照完全一样");

            P(""); P("== 进程表 ==");
            List<ProcRow> rows = Sampler.I.RefreshProcsNow();
            ulong ws = 0, priv = 0; long hd = 0; int leaks = 0, hleaks = 0; double cpu = 0;
            Dictionary<string, int> names = new Dictionary<string, int>();
            foreach (ProcRow r in rows)
            {
                ws += r.WS; priv += r.PrivWS; hd += r.Handles; cpu += r.CpuPct; if (r.Leak) leaks++; if (r.HandleLeak) hleaks++;
                int c; names.TryGetValue(r.Name, out c); names[r.Name] = c + 1;
            }
            int multi = 0; foreach (int c in names.Values) if (c > 1) multi++;
            P("进程 " + rows.Count + " 个  工作集合计 " + Fmt.Bytes(ws) + "  私有合计 " + Fmt.Bytes(priv) + "  CPU 合计 " + cpu.ToString("0.0") + "%  同名多进程 " + multi + " 组");
            Check(rows.Count >= 40 && rows.Count == (int)s.Processes, "进程数 " + rows.Count + " 和系统卡片里的进程数一致");
            Check(priv < s.InUse && priv > s.InUse / 2, "各进程私有工作集之和 < 进程使用,且占大头");
            Check(Math.Abs(hd - (long)s.Handles) < 200, "各进程句柄之和 = 系统句柄数");
            Check(leaks == 1 && hleaks == 1 && multi >= 3, "有 1 个疑似内存泄漏、1 个句柄泄漏、至少 3 组同名进程");

            P(""); P("== 显存 ==");
            Gpu.Init();
            ulong used = Gpu.ReadUsed(), psum = 0;
            foreach (KeyValuePair<int, ulong> kv in Gpu.ReadPerProcess()) psum += kv.Value;
            P("显存 " + Fmt.Bytes(used) + " / " + Fmt.Bytes(Gpu.Total) + "  各进程之和 " + Fmt.Bytes(psum) + "  核显另占 " + Fmt.Bytes(Gpu.Other));
            if (Demo.HasDgpu) Check(Gpu.Total > 0 && used <= Gpu.Total && psum <= used && psum > used * 9 / 10, "各进程显存之和贴近适配器已用(差 < 10%)");
            else Check(Gpu.Total == 0 && used == 0 && psum == 0, "只有核显:读不到专用显存(总量 0、每进程为空)");

            P(""); P("== 硬件读数 ==");
            Nvml.Init();
            int w, clk, tc, ut; Nvml.Read(out w, out clk, out tc, out ut);
            Check(Nvml.Available == Demo.HasNvml && (Demo.HasNvml ? w > 0 && tc > 0 : w < 0 && tc < 0), "NVML " + (Demo.HasNvml ? "可用:" + w + " W / " + tc + "°C / " + clk + " MHz / " + ut + "%" : "不可用:功耗和温度都是\"没读到\""));
            int[] rpm; bool fans = AsusFans.Read(out rpm);
            Check(fans == Demo.HasAsus && (Demo.HasAsus ? rpm[0] > 0 && AsusFans.Status.Length == 0 : rpm[0] < 0 && AsusFans.Status.Contains("ASUS")), "风扇 " + (fans ? rpm[0] + " / " + rpm[1] + " / " + rpm[2] + " rpm" : "读不到:" + AsusFans.Status));
            BatInfo b = Power.ReadBattery();
            Check(b.Present == Demo.HasBattery, "电池 " + (b.Present ? b.Pct + "%" + (b.Charging ? " 充电 " + b.RateW.ToString("0.0") + " W" : "") : "没有"));
            double pk, cr; bool cp = Power.ReadCpu(out pk, out cr);
            double sumCore = 0; if (Power.CoreW != null) foreach (double x in Power.CoreW) sumCore += x;
            Check(cp && pk > 15 && pk < 120 && cr < pk && Math.Abs(sumCore - cr) < 0.5, "CPU 功耗 " + pk.ToString("0.0") + " W(核心 " + cr.ToString("0.0") + " W = 各核心之和)");
            double mx; double[] zn; Check(Thermal.ReadZones(out mx, out zn) && mx > 40 && mx < 95, "CPU 温度 " + mx.ToString("0.0") + "°C");
            CoreReading core = Cores.Read();
            double avg = 0; foreach (double x in core.LogUtil) avg += x; avg /= core.LogUtil.Length;
            Check(core.LogUtil.Length == Sys.Cores && Math.Abs(avg - core.Util) < 0.01 && CpuTopo.Groups().Length * 2 == Sys.Cores, "逐核心 " + core.LogUtil.Length + " 个逻辑处理器,整机占用 " + core.Util.ToString("0.0") + "% = 各核心平均");
            IoReading io = IoStats.Read();
            Check(io != null && io.DiskReadBps >= 0 && io.NetRecvBps >= 0, "磁盘 " + IoStats.Rate(io.DiskReadBps) + " / " + IoStats.Rate(io.DiskWriteBps) + "  网络 " + IoStats.Rate(io.NetRecvBps) + " / " + IoStats.Rate(io.NetSentBps));

            P(""); P("== 改动只落在假模型里 ==");
            ProcRow big = null, crit = null;
            foreach (ProcRow r in rows) { if (r.Name == "chrome.exe" && (big == null || r.WS > big.WS)) big = r; if (r.Name == "csrss.exe") crit = r; }
            string e;
            long freed = ProcCtl.Trim(big.Pid);
            ProcRow after = Sampler.I.RefreshProcsNow().Find(delegate(ProcRow r) { return r.Pid == big.Pid; });
            Check(freed > 0 && after != null && after.WS < big.WS, "修剪 " + big.Name + " #" + big.Pid + ":工作集 " + Fmt.Bytes(big.WS) + " → " + Fmt.Bytes(after == null ? 0 : after.WS));
            Check(ProcCtl.SetMemPrio(big.Pid, 2, out e) && ProcCtl.GetMemPrio(big.Pid) == 2 && ProcCtl.SetPriIndex(big.Pid, 1, out e) && ProcCtl.GetPriIndex(big.Pid) == 1
                && ProcCtl.SetEco(big.Pid, 1, out e) && ProcCtl.GetEco(big.Pid) == 1 && ProcCtl.SetIoPrio(big.Pid, 1, out e) && ProcCtl.GetIoPrio(big.Pid) == 1
                && ProcCtl.SetAffinity(big.Pid, 2, out e) && ProcCtl.GetAffPreset(big.Pid) == 2, "内存 / CPU / I/O 优先级、效率模式、核心范围:设置并读回");
            ulong mn, mxb; uint fl;
            Check(ProcCtl.SetWsMax(big.Pid, 60UL << 20, true, out e) && ProcCtl.GetWsLimit(big.Pid, out mn, out mxb, out fl) && (fl & 0x4) != 0 && mxb == (60UL << 20), "工作集硬上限:设置并读回");
            P("恢复: " + ProcCtl.Restore(big.Pid));
            Check(ProcCtl.GetMemPrio(big.Pid) == 5 && ProcCtl.GetPriIndex(big.Pid) == 2 && ProcCtl.GetEco(big.Pid) == 0 && ProcCtl.GetWsLimit(big.Pid, out mn, out mxb, out fl) && (fl & 0x5) == 0, "恢复默认后各项回到默认");
            Check(!ProcCtl.Kill(crit.Pid, out e) && e.Length > 0, "结束系统关键进程被拒绝(" + e + ")");
            int n0 = Sampler.I.RefreshProcsNow().Count;
            Check(ProcCtl.Kill(big.Pid, out e) && Sampler.I.RefreshProcsNow().Count == n0 - 1 && ProcCtl.ImagePath(big.Pid).Length == 0, "结束 " + big.Name + " #" + big.Pid + ":从假进程表里消失");

            List<CleanOp> plan = new List<CleanOp> { CleanOp.TrimBackground, CleanOp.StandbyLow, CleanOp.FileCache, CleanOp.ModifiedList };
            CleanReport rep = Cleaner.Run(plan, "演示自检", false, false);
            Check(rep != null && rep.AvailDelta > 0 && rep.Ops.TrueForAll(delegate(OpResult o) { return o.Ok; }), "标准清理:" + (rep == null ? "没有执行" : "可用 " + Fmt.Bytes(rep.Before.Avail) + " → " + Fmt.Bytes(rep.After.Avail) + "(" + Fmt.Signed(rep.AvailDelta) + ")"));
            if (rep != null) foreach (OpResult r in rep.Ops) P("  " + Cleaner.OpName(r.Op) + ":" + r.Msg);

            P(""); P("== 显卡偏好(内存里的表)==");
            GpuSplit gs = GpuSplit.Read();
            List<GpuRow> grows = new GpuScanner().Scan(Sampler.I.RefreshProcsNow(), gs, GpuPref.ReadAll(), new HashSet<string>(Config.SplitNames(Config.Cur.KeepGpuText), StringComparer.OrdinalIgnoreCase), null);
            foreach (GpuRow g in grows) P("  " + (g.Name + (g.Count > 1 ? " ×" + g.Count : "")).PadRight(28) + GpuPref.PrefName(g.Pref).PadRight(10) + " 独显 " + Fmt.Bytes(g.DBytes).PadLeft(8) + "  核显 " + Fmt.Bytes(g.IBytes).PadLeft(8) + "  " + g.Status);
            GpuRow cand = grows.Find(delegate(GpuRow g) { return g.CanSet && g.Pref == GpuPref.Default; });
            if (cand == null) cand = grows.Find(delegate(GpuRow g) { return g.CanSet; });
            int target = cand.Pref == GpuPref.Saving ? GpuPref.High : GpuPref.Saving;
            List<PrefChange> done = GpuPref.Apply(new List<string> { cand.Key }, target, "演示自检", out e);
            Check(e.Length == 0 && done.Count == 1 && GpuPref.Parse(GpuPref.ReadAll()[cand.Key]) == target, "把 " + cand.Name + " 设为" + GpuPref.PrefName(target) + ":写进内存里的表");
            int un = GpuPref.Undo(done, out e);
            string back; bool has = GpuPref.ReadAll().TryGetValue(cand.Key, out back);
            Check(un == 1 && (cand.Raw == null ? !has : has && back == cand.Raw), "撤销:回到改动之前");
            Check(GpuPref.LastUndoFile.Length == 0, "演示模式不写撤销文件(.reg)");
            Check(RealGpuPrefDump() == regBefore, "真实的显卡偏好注册表(HKCU\\" + Demo.RealPrefKey + ")前后没有变化");
        }

        // 真实注册表里显卡偏好的样子(只读),用来证明演示模式没有碰它
        static string RealGpuPrefDump()
        {
            StringBuilder d = new StringBuilder();
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Demo.RealPrefKey))
                {
                    if (k == null) return "(没有这个键)";
                    string[] names = k.GetValueNames(); Array.Sort(names, StringComparer.OrdinalIgnoreCase);
                    foreach (string n in names) d.Append(n).Append('=').Append(k.GetValue(n)).Append('\n');
                }
            }
            catch (Exception ex) { return "读取失败: " + ex.Message; }
            return d.ToString();
        }
    }
}
