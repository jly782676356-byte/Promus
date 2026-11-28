using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Promus
{
    internal static class Fmt
    {
        public static string Bytes(ulong b)
        {
            double g = b / 1073741824.0;
            if (g >= 10) return g.ToString("0.0") + " GB";
            if (g >= 1) return g.ToString("0.00") + " GB";
            double m = b / 1048576.0;
            if (m >= 10) return m.ToString("0") + " MB";
            if (m >= 1) return m.ToString("0.0") + " MB";
            return (b / 1024.0).ToString("0") + " KB";
        }

        public static string Mb(ulong b) { return (b / 1048576UL).ToString("N0"); }

        public static string Signed(long b)
        {
            string s = Bytes((ulong)Math.Abs(b));
            return (b >= 0 ? "+" : "-") + s;
        }
    }

    internal sealed class LogEntry
    {
        public long Seq; public DateTime Time; public string Level; public string Text;
    }

    internal static class Log
    {
        static readonly object gate = new object();
        static readonly List<LogEntry> ring = new List<LogEntry>();
        static long seq;

        public static string Dir { get { return Path.Combine(Config.Dir, "logs"); } }
        public static string FilePath { get { return Path.Combine(Dir, Config.AppName + ".log"); } }
        public static bool Quiet;     // Self-test / screenshot / performance runs don't write the log file, so the user's own log stays clean

        public static void Info(string s) { Add("Info", s); }
        public static void Warn(string s) { Add("Warning", s); }
        public static void Err(string s) { Add("Error", s); }

        static void Add(string lvl, string s)
        {
            LogEntry e = new LogEntry();
            e.Time = DateTime.Now; e.Level = lvl; e.Text = s;
            lock (gate)
            {
                e.Seq = ++seq;
                ring.Add(e);
                if (ring.Count > 800) ring.RemoveRange(0, 200);
                if (!Quiet && (!Sys.IsAdmin || AppPaths.SafeToWrite(Dir))) try
                {
                    Directory.CreateDirectory(Dir);
                    FileInfo fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 2 * 1024 * 1024)
                    {
                        string old = FilePath + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath, e.Time.ToString("yyyy-MM-dd HH:mm:ss") + " [" + lvl + "] " + s + Environment.NewLine, Encoding.UTF8);
                }
                catch { }
            }
        }

        public static List<LogEntry> Since(long after)
        {
            lock (gate)
            {
                List<LogEntry> r = new List<LogEntry>();
                foreach (LogEntry e in ring) if (e.Seq > after) r.Add(e);
                return r;
            }
        }
    }

    // Process rule: resource settings that always apply to a given process name
    internal sealed class ProcRule
    {
        public string Name = "";
        public int MemPrio;     // 0 = no change, 1..5 = memory priority
        public int PriClass;    // 0 = no change, 1 = Idle 2 = Below normal 3 = Normal 4 = Above normal 5 = High
        public int WsMaxMB;     // 0 = no limit
        public bool WsHard;     // true = hard limit (dangerous)
        public int Eco;         // 0 = no change 1 = on 2 = off 3 = system default
        public int TrimOverMB;  // 0 = off; trim automatically when the working set exceeds this value and the process is idle in the background
        public int IoPrio;      // 0 = no change 1 = very low 2 = low 3 = normal
        public int Affinity;    // 0 = no change 1 = all cores 2 = first half 3 = second half 4 = one thread per core

        public string ToLine()
        {
            return Name + "|" + MemPrio + "|" + PriClass + "|" + WsMaxMB + "|" + (WsHard ? 1 : 0) + "|" + Eco + "|" + TrimOverMB + "|" + IoPrio + "|" + Affinity;
        }

        public static ProcRule FromLine(string line)
        {
            string[] p = line.Split('|');
            if (p.Length < 7 || p[0].Trim().Length == 0) return null;
            ProcRule r = new ProcRule();
            r.Name = Config.NormName(p[0]);
            r.MemPrio = Pick(Config.I(p[1], 0), 5); r.PriClass = Pick(Config.I(p[2], 0), 5); r.WsMaxMB = Math.Max(0, Math.Min(262144, Config.I(p[3], 0)));
            r.WsHard = Config.I(p[4], 0) != 0; r.Eco = Pick(Config.I(p[5], 0), 3); r.TrimOverMB = Math.Max(0, Math.Min(262144, Config.I(p[6], 0)));
            if (p.Length > 7) r.IoPrio = Pick(Config.I(p[7], 0), 3);       // Old configs have only 7 fields; the two new ones default to "no change"
            if (p.Length > 8) r.Affinity = Pick(Config.I(p[8], 0), 4);
            return r;
        }

        static int Pick(int v, int max) { return v < 0 || v > max ? 0 : v; }      // Out of range = no change (so a mistake in a hand-edited config can't stop the UI from opening)

        public ProcRule Clone() { return (ProcRule)MemberwiseClone(); }
    }

    internal sealed class Config
    {
        public static Config Cur = new Config();
        // Data folder (settings, logs, GPU-preference undo files): see AppPaths.Home. Self-tests temporarily switch it to another folder
        public static string Dir = AppPaths.Home;
        public const string AppName = AppInfo.Name;
        public static string FilePath { get { return Path.Combine(Dir, AppName + ".ini"); } }

        // General
        public bool CloseToTray = true;
        public bool AutoElevate = true;
        public int SampleMs = 1000;
        public bool NotifyAuto = true;
        public bool StartWithWindows = false;
        // Appearance and mini window
        public bool Dark = true;
        public int CardStyle = 1;      // Compact card style: 0 ink-drop double ring  1 ruler with ink drops (same as Stilla's skin=4)
        public bool MiniOn = false;
        public bool MiniTop = true;
        public int MiniOpacity = 100;
        public int MiniX = int.MinValue, MiniY = int.MinValue;
        public static bool NoSave;   // Screenshot / performance self-tests don't write to disk, so the user's settings stay unchanged
        // Newer feature switches
        public bool RunawayAlert = true;       // Alert when a background process keeps a core pegged (alert only, no action)
        public int RunawayMin = 20;
        public bool GlobalHotkeys = false;     // Ctrl+Alt+F/M/G mini window / D theme / S Smart clean. Off by default: Ctrl+Alt is AltGr on many European keyboard layouts, so while on it would swallow characters such as ś, ć, [ and ] (and AltGr+S would also trigger Smart clean)
        public bool ShowGpu = true;            // Read the system GPU counters to show VRAM
        public bool UseNvml = true;            // GPU power/temperature via NVIDIA's NVML (read-only; not read while no window is visible)
        public bool ShowPower = true;          // CPU power and battery (CPU from the system energy meter counters, battery from the system battery API)
        // What to monitor and how often (Settings → Monitoring): unchecked items are not read at all; all intervals are in milliseconds
        public bool ShowVramTop = true;        // VRAM ranking (per-process VRAM); when off, GPU Process Memory is not read
        public int VramMs = 3000;              // Refresh interval of per-process VRAM (doubled while the window is not the active window)
        public int PowerMs = 1000;             // CPU power and battery
        public int NvmlMs = 2000;              // GPU power and temperature (NVML)
        public int ProcMs = 5000;              // Process table (data source for leaks/handles/runaways/rules): refresh interval while not on the Processes page; speeds up to 2 seconds while the Processes page is open
        public int HiddenMs = 3000;            // Base sampling interval when neither the window nor the mini window is visible (tray)
        public bool ShowThermal = true;        // CPU temperature / usage / clock (including the per-core data on the "Performance" page), read from system counters
        public int ThermalMs = 1000;
        public bool ShowFans = true;           // Fan speed: read from the ASUS motherboard's ACPI interface (read-only, needs administrator rights)
        public int FanMs = 2000;
        public bool ShowIo = true;             // Disk and network throughput (system counters; only read when the Overview I/O block or the mini window shows it)
        public int IoMs = 2000;
        // Overview: ids of hidden blocks (comma-separated, empty = show all)
        public string OvHideText = "";
        public HashSet<string> OvHideSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Order of the Overview blocks (comma-separated ids; missing ones are appended in default order) and each block's size ("id:columns wide:height", height in pixels at 96 DPI, 0 = default)
        public string OvOrderText = "", OvSizeText = "";
        public Dictionary<string, int[]> OvSizeMap = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        // Order of the rows in the mini window's Panel (when the window is too short, the last ones are hidden first)
        public string MiniOrderText = "";
        public static readonly string[] MiniRowIds = { "pf", "gpu", "pw", "tmp", "cpu", "top", "io", "sys", "spark" };
        public bool MiniFade = true;           // In full-screen apps/games the mini window fades out and lets clicks through
        public bool MiniShowVm = true, MiniShowPf = true, MiniShowGpu = true, MiniShowPower = true, MiniShowTemp = true;
        public bool MiniShowCpu = true, MiniShowTop = true, MiniShowIo = true, MiniShowSys = true, MiniShowSpark = true;     // More info in the mini window's Panel: only appears when the window is big enough
        public int MiniTier = 0;               // Mini window form: 0 Panel 1 Mini panel 2 Island 3 Bubble
        public bool MiniTierDrag = true;       // Dragging the window edge morphs between the forms automatically
        public bool MiniTierHover = true;      // Hovering over a small form temporarily expands it into the Mini panel
        public int MiniW, MiniH;               // 0 = default size
        // Auto policy
        public bool AutoEnabled = false;
        public int AutoAvailPct = 10;
        public int AutoCommitPct = 85;
        public int AutoHoldSec = 15;
        public int AutoCooldownSec = 300;
        public int AutoProfile = 0;
        public bool GameGuard = true;
        public int TrimMinMB = 100;
        public int TrimBudgetMB = 2048;
        // Rules and detection
        public bool RulesEnabled = true;
        public int LeakMBPerMin = 3;
        public List<ProcRule> Rules = new List<ProcRule>();
        public string ProtectText = "";
        public string GamesText = "";
        // Programs skipped by "Set all to Power saving" on the GPU page: LLM / inference tools and the like that should stay on the dGPU
        public string KeepGpuText = "python.exe,pythonw.exe,ollama.exe,ollama app.exe,llama-server.exe,llama-cli.exe,LM Studio.exe,lms.exe,koboldcpp.exe";

        // ---- Monitoring presets: fill in the options above in one go; they can still be changed one by one afterwards, and when no preset matches any more it shows "Custom" ----
        public static readonly string[] PresetNames = { "Real-time", "Balanced", "Light" };
        public void ApplyPreset(int p)
        {
            switch (p)
            {
                case 0: SampleMs = 1000; ShowGpu = true; ShowVramTop = true; VramMs = 1000; ShowPower = true; PowerMs = 1000; UseNvml = true; NvmlMs = 1000; ProcMs = 2000; HiddenMs = 3000; ShowThermal = true; ThermalMs = 1000; ShowFans = true; FanMs = 1000; ShowIo = true; IoMs = 1000; break;
                case 2: SampleMs = 2000; ShowGpu = true; ShowVramTop = false; VramMs = 3000; ShowPower = true; PowerMs = 5000; UseNvml = false; NvmlMs = 2000; ProcMs = 10000; HiddenMs = 10000; ShowThermal = true; ThermalMs = 5000; ShowFans = false; FanMs = 2000; ShowIo = false; IoMs = 2000; break;
                default: SampleMs = 1000; ShowGpu = true; ShowVramTop = true; VramMs = 3000; ShowPower = true; PowerMs = 1000; UseNvml = true; NvmlMs = 2000; ProcMs = 5000; HiddenMs = 3000; ShowThermal = true; ThermalMs = 1000; ShowFans = true; FanMs = 2000; ShowIo = true; IoMs = 2000; break;
            }
        }
        // Which preset the current settings match (0 Real-time 1 Balanced 2 Light); -1 if none; intervals of items that are off are not compared
        public int MatchPreset()
        {
            for (int p = 0; p < PresetNames.Length; p++)
            {
                Config t = new Config(); t.ApplyPreset(p);
                if (SampleMs != t.SampleMs || ProcMs != t.ProcMs || HiddenMs != t.HiddenMs) continue;
                if (ShowGpu != t.ShowGpu || (ShowGpu && (ShowVramTop != t.ShowVramTop || (ShowVramTop && VramMs != t.VramMs)))) continue;
                if (ShowPower != t.ShowPower || (ShowPower && PowerMs != t.PowerMs)) continue;
                if (UseNvml != t.UseNvml || (UseNvml && NvmlMs != t.NvmlMs)) continue;
                if (ShowThermal != t.ShowThermal || (ShowThermal && ThermalMs != t.ThermalMs)) continue;
                if (ShowFans != t.ShowFans || (ShowFans && FanMs != t.FanMs)) continue;
                if (ShowIo != t.ShowIo || (ShowIo && IoMs != t.IoMs)) continue;
                return p;
            }
            return -1;
        }

        public HashSet<string> ProtectSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> GameSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly object Gate = new object();

        public static int I(string s, int def)
        {
            int v; return int.TryParse(s == null ? "" : s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def;
        }
        static bool B(string s, bool def) { return s == "1" ? true : (s == "0" ? false : def); }

        public static string NormName(string n)
        {
            n = (n ?? "").Trim();
            if (n.Length == 0) return n;
            if (n.IndexOf('.') < 0) n += ".exe";
            return n;
        }

        public static List<string> SplitNames(string text)
        {
            List<string> r = new List<string>();
            if (text == null) return r;
            foreach (string s in text.Split(new char[] { ',', ';', '\r', '\n', '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string n = NormName(s);
                if (n.Length > 0 && !r.Contains(n)) r.Add(n);
            }
            return r;
        }

        public void RebuildSets()
        {
            lock (Gate)
            {
                ProtectSet = new HashSet<string>(SplitNames(ProtectText), StringComparer.OrdinalIgnoreCase);
                GameSet = new HashSet<string>(SplitNames(GamesText), StringComparer.OrdinalIgnoreCase);
                OvHideSet = new HashSet<string>((OvHideText ?? "").Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
                OvSizeMap = ParseSizes(OvSizeText);
            }
        }

        // ---- Order / size (Overview blocks, mini window rows) ----
        // Sort by the saved order: unknown ids are dropped, missing ones are appended in the default order of all
        public static List<string> Ordered(string text, string[] all)
        {
            List<string> r = new List<string>();
            foreach (string raw in (text ?? "").Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string id = Canon(raw.Trim(), all);
                if (id != null && !r.Contains(id)) r.Add(id);
            }
            foreach (string id in all) if (!r.Contains(id)) r.Add(id);
            return r;
        }
        static string Canon(string id, string[] all) { foreach (string a in all) if (string.Equals(a, id, StringComparison.OrdinalIgnoreCase)) return a; return null; }

        public static Dictionary<string, int[]> ParseSizes(string text)
        {
            Dictionary<string, int[]> d = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in (text ?? "").Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] f = part.Split(':');
                if (f.Length < 3 || f[0].Trim().Length == 0) continue;
                int span = Math.Max(1, Math.Min(4, I(f[1], 1))), h = Math.Max(0, Math.Min(2000, I(f[2], 0)));
                d[f[0].Trim()] = new int[] { span, h };
            }
            return d;
        }

        public void SetOvOrder(List<string> ids) { lock (Gate) { OvOrderText = string.Join(",", ids.ToArray()); } }

        // Size of a block: span = columns wide (1~4), h = height (0 = default)
        public void OvSize(string id, out int span, out int h)
        {
            int[] v;
            lock (Gate) { if (OvSizeMap.TryGetValue(id, out v)) { span = v[0]; h = v[1]; return; } }
            span = 1; h = 0;
        }

        public void SetOvSize(string id, int span, int h)
        {
            lock (Gate)
            {
                Dictionary<string, int[]> d = new Dictionary<string, int[]>(OvSizeMap, StringComparer.OrdinalIgnoreCase);
                if (span <= 1 && h <= 0) d.Remove(id); else d[id] = new int[] { Math.Max(1, Math.Min(4, span)), Math.Max(0, h) };
                List<string> parts = new List<string>();
                foreach (KeyValuePair<string, int[]> kv in d) parts.Add(kv.Key + ":" + kv.Value[0] + ":" + kv.Value[1]);
                parts.Sort(StringComparer.OrdinalIgnoreCase);
                OvSizeText = string.Join(",", parts.ToArray());
                OvSizeMap = d;
            }
        }

        public List<string> MiniOrder() { return Ordered(MiniOrderText, MiniRowIds); }
        public void SetMiniOrder(List<string> ids) { lock (Gate) { MiniOrderText = string.Join(",", ids.ToArray()); } }

        // Show/hide switches of the Overview blocks (when the hidden set changes, update both the text and the set)
        public void SetOvHidden(string id, bool hide)
        {
            lock (Gate)
            {
                List<string> l = new List<string>(OvHideSet);
                l.RemoveAll(delegate(string x) { return string.Equals(x, id, StringComparison.OrdinalIgnoreCase); });
                if (hide) l.Add(id);
                OvHideText = string.Join(",", l.ToArray());
                OvHideSet = new HashSet<string>(l, StringComparer.OrdinalIgnoreCase);
            }
        }

        public ProcRule FindRule(string name)
        {
            lock (Gate)
            {
                foreach (ProcRule r in Rules) if (string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) return r;
            }
            return null;
        }

        public static bool ReadFailed;      // The config file exists but can't be read: don't save during this run (see Load)

        // Retry a few times when another program briefly holds the file
        static string[] ReadLinesRetry(string path)
        {
            for (int i = 0; ; i++)
            {
                try { return File.ReadAllLines(path, Encoding.UTF8); }
                catch (IOException) { if (i >= 4) throw; System.Threading.Thread.Sleep(200); }
            }
        }

        public static void Load()
        {
            Config c = new Config();
            try
            {
                string src = File.Exists(FilePath) ? FilePath : "";
                if (src.Length > 0)
                {
                    foreach (string raw in ReadLinesRetry(src))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line[0] == '#') continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                        string v = line.Substring(eq + 1).Trim();
                        switch (k)
                        {
                            case "closetotray": c.CloseToTray = B(v, c.CloseToTray); break;
                            case "autoelevate": c.AutoElevate = B(v, c.AutoElevate); break;
                            case "samplems": c.SampleMs = Math.Max(500, Math.Min(10000, I(v, 1000))); break;
                            case "notifyauto": c.NotifyAuto = B(v, c.NotifyAuto); break;
                            case "startwithwindows": c.StartWithWindows = B(v, false); break;
                            case "dark": c.Dark = B(v, true); break;
                            case "cardstyle": c.CardStyle = Math.Max(0, Math.Min(1, I(v, 1))); break;
                            case "runaway": c.RunawayAlert = B(v, true); break;
                            case "runawaymin": c.RunawayMin = Math.Max(2, Math.Min(600, I(v, 20))); break;
                            case "hotkeys": c.GlobalHotkeys = B(v, false); break;
                            case "showgpu": c.ShowGpu = B(v, true); break;
                            case "showvramtop": c.ShowVramTop = B(v, true); break;
                            case "vramms": c.VramMs = Math.Max(1000, Math.Min(60000, I(v, 3000))); break;
                            case "powerms": c.PowerMs = Math.Max(1000, Math.Min(60000, I(v, 1000))); break;
                            case "nvmlms": c.NvmlMs = Math.Max(1000, Math.Min(60000, I(v, 2000))); break;
                            case "procms": c.ProcMs = Math.Max(2000, Math.Min(120000, I(v, 5000))); break;
                            case "hiddenms": c.HiddenMs = Math.Max(3000, Math.Min(120000, I(v, 3000))); break;
                            case "showthermal": c.ShowThermal = B(v, true); break;
                            case "thermalms": c.ThermalMs = Math.Max(1000, Math.Min(60000, I(v, 1000))); break;
                            case "showfans": c.ShowFans = B(v, true); break;
                            case "fanms": c.FanMs = Math.Max(1000, Math.Min(60000, I(v, 2000))); break;
                            case "minishowtemp": c.MiniShowTemp = B(v, true); break;
                            case "showio": c.ShowIo = B(v, true); break;
                            case "ioms": c.IoMs = Math.Max(1000, Math.Min(60000, I(v, 2000))); break;
                            case "ovhide": c.OvHideText = v; break;
                            case "ovorder": c.OvOrderText = v; break;
                            case "ovsize": c.OvSizeText = v; break;
                            case "miniorder": c.MiniOrderText = v; break;
                            case "minishowcpu": c.MiniShowCpu = B(v, true); break;
                            case "minishowtop": c.MiniShowTop = B(v, true); break;
                            case "minishowio": c.MiniShowIo = B(v, true); break;
                            case "minishowsys": c.MiniShowSys = B(v, true); break;
                            case "minishowspark": c.MiniShowSpark = B(v, true); break;
                            case "minitier": c.MiniTier = Math.Max(0, Math.Min(3, I(v, 0))); break;
                            case "minitierdrag": c.MiniTierDrag = B(v, true); break;
                            case "minitierhover": c.MiniTierHover = B(v, true); break;
                            case "nvmlpower": c.UseNvml = B(v, true); break;      // The old usenvml (default off) is no longer read
                            case "showpower": c.ShowPower = B(v, true); break;
                            case "minishowpower": c.MiniShowPower = B(v, true); break;
                            case "minifade": c.MiniFade = B(v, true); break;
                            case "minishowvm": c.MiniShowVm = B(v, true); break;
                            case "minishowpf": c.MiniShowPf = B(v, true); break;
                            case "minishowgpu": c.MiniShowGpu = B(v, true); break;
                            case "miniw": c.MiniW = Math.Max(0, I(v, 0)); break;
                            case "minih": c.MiniH = Math.Max(0, I(v, 0)); break;
                            case "minion": c.MiniOn = B(v, false); break;
                            case "minitop": c.MiniTop = B(v, true); break;
                            case "miniopacity": c.MiniOpacity = Math.Max(30, Math.Min(100, I(v, 100))); break;
                            case "minix": c.MiniX = I(v, int.MinValue); break;
                            case "miniy": c.MiniY = I(v, int.MinValue); break;
                            case "autoenabled": c.AutoEnabled = B(v, false); break;
                            case "autoavailpct": c.AutoAvailPct = Math.Max(1, Math.Min(60, I(v, 10))); break;
                            case "autocommitpct": c.AutoCommitPct = Math.Max(50, Math.Min(99, I(v, 85))); break;
                            case "autoholdsec": c.AutoHoldSec = Math.Max(3, Math.Min(600, I(v, 15))); break;
                            case "autocooldownsec": c.AutoCooldownSec = Math.Max(30, Math.Min(7200, I(v, 300))); break;
                            case "autoprofile": c.AutoProfile = Math.Max(0, Math.Min(2, I(v, 0))); break;
                            case "gameguard": c.GameGuard = B(v, true); break;
                            case "trimminmb": c.TrimMinMB = Math.Max(10, Math.Min(8192, I(v, 100))); break;
                            case "trimbudgetmb": c.TrimBudgetMB = Math.Max(128, Math.Min(65536, I(v, 2048))); break;
                            case "rulesenabled": c.RulesEnabled = B(v, true); break;
                            case "leakmbpermin": c.LeakMBPerMin = Math.Max(1, Math.Min(500, I(v, 3))); break;
                            case "protect": c.ProtectText = v; break;
                            case "games": c.GamesText = v; break;
                            case "keepgpu": c.KeepGpuText = v; break;
                            case "rule": { ProcRule r = ProcRule.FromLine(v); if (r != null) c.Rules.Add(r); break; }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // The file exists but can't be read (held by antivirus / sync software): use defaults for this run but don't save, so the existing settings and rules aren't overwritten
                ReadFailed = File.Exists(FilePath);
                Log.Warn("Failed to read settings, using defaults" + (ReadFailed ? " (settings are not saved during this run)" : "") + ": " + ex.Message);
            }
            c.RebuildSets();
            Cur = c;
        }

        public void Save()
        {
            if (NoSave || ReadFailed || (Sys.IsAdmin && !AppPaths.SafeToWrite(Dir))) return;
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# Promus settings (maintained by the program; you can edit them by hand, changes apply after a restart)");
                sb.AppendLine("closetotray=" + (CloseToTray ? 1 : 0));
                sb.AppendLine("autoelevate=" + (AutoElevate ? 1 : 0));
                sb.AppendLine("samplems=" + SampleMs);
                sb.AppendLine("notifyauto=" + (NotifyAuto ? 1 : 0));
                sb.AppendLine("startwithwindows=" + (StartWithWindows ? 1 : 0));
                sb.AppendLine("dark=" + (Dark ? 1 : 0));
                sb.AppendLine("cardstyle=" + CardStyle);
                sb.AppendLine("runaway=" + (RunawayAlert ? 1 : 0));
                sb.AppendLine("runawaymin=" + RunawayMin);
                sb.AppendLine("hotkeys=" + (GlobalHotkeys ? 1 : 0));
                sb.AppendLine("showgpu=" + (ShowGpu ? 1 : 0));
                sb.AppendLine("showvramtop=" + (ShowVramTop ? 1 : 0));
                sb.AppendLine("vramms=" + VramMs);
                sb.AppendLine("powerms=" + PowerMs);
                sb.AppendLine("nvmlms=" + NvmlMs);
                sb.AppendLine("procms=" + ProcMs);
                sb.AppendLine("hiddenms=" + HiddenMs);
                sb.AppendLine("showthermal=" + (ShowThermal ? 1 : 0));
                sb.AppendLine("thermalms=" + ThermalMs);
                sb.AppendLine("showfans=" + (ShowFans ? 1 : 0));
                sb.AppendLine("fanms=" + FanMs);
                sb.AppendLine("nvmlpower=" + (UseNvml ? 1 : 0));
                sb.AppendLine("showpower=" + (ShowPower ? 1 : 0));
                sb.AppendLine("minishowpower=" + (MiniShowPower ? 1 : 0));
                sb.AppendLine("minishowtemp=" + (MiniShowTemp ? 1 : 0));
                sb.AppendLine("showio=" + (ShowIo ? 1 : 0));
                sb.AppendLine("ioms=" + IoMs);
                sb.AppendLine("ovhide=" + OvHideText);
                sb.AppendLine("ovorder=" + OvOrderText);
                sb.AppendLine("ovsize=" + OvSizeText);
                sb.AppendLine("miniorder=" + MiniOrderText);
                sb.AppendLine("minishowcpu=" + (MiniShowCpu ? 1 : 0));
                sb.AppendLine("minishowtop=" + (MiniShowTop ? 1 : 0));
                sb.AppendLine("minishowio=" + (MiniShowIo ? 1 : 0));
                sb.AppendLine("minishowsys=" + (MiniShowSys ? 1 : 0));
                sb.AppendLine("minishowspark=" + (MiniShowSpark ? 1 : 0));
                sb.AppendLine("minitier=" + MiniTier);
                sb.AppendLine("minitierdrag=" + (MiniTierDrag ? 1 : 0));
                sb.AppendLine("minitierhover=" + (MiniTierHover ? 1 : 0));
                sb.AppendLine("minifade=" + (MiniFade ? 1 : 0));
                sb.AppendLine("minishowvm=" + (MiniShowVm ? 1 : 0));
                sb.AppendLine("minishowpf=" + (MiniShowPf ? 1 : 0));
                sb.AppendLine("minishowgpu=" + (MiniShowGpu ? 1 : 0));
                sb.AppendLine("miniw=" + MiniW);
                sb.AppendLine("minih=" + MiniH);
                sb.AppendLine("minion=" + (MiniOn ? 1 : 0));
                sb.AppendLine("minitop=" + (MiniTop ? 1 : 0));
                sb.AppendLine("miniopacity=" + MiniOpacity);
                sb.AppendLine("minix=" + MiniX);
                sb.AppendLine("miniy=" + MiniY);
                sb.AppendLine("autoenabled=" + (AutoEnabled ? 1 : 0));
                sb.AppendLine("autoavailpct=" + AutoAvailPct);
                sb.AppendLine("autocommitpct=" + AutoCommitPct);
                sb.AppendLine("autoholdsec=" + AutoHoldSec);
                sb.AppendLine("autocooldownsec=" + AutoCooldownSec);
                sb.AppendLine("autoprofile=" + AutoProfile);
                sb.AppendLine("gameguard=" + (GameGuard ? 1 : 0));
                sb.AppendLine("trimminmb=" + TrimMinMB);
                sb.AppendLine("trimbudgetmb=" + TrimBudgetMB);
                sb.AppendLine("rulesenabled=" + (RulesEnabled ? 1 : 0));
                sb.AppendLine("leakmbpermin=" + LeakMBPerMin);
                sb.AppendLine("protect=" + ProtectText.Replace("\r", "").Replace("\n", ","));
                sb.AppendLine("games=" + GamesText.Replace("\r", "").Replace("\n", ","));
                sb.AppendLine("keepgpu=" + KeepGpuText.Replace("\r", "").Replace("\n", ","));
                lock (Gate) { foreach (ProcRule r in Rules) sb.AppendLine("rule=" + r.ToLine()); }
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(true));
            }
            catch (Exception ex) { Log.Warn("Failed to save settings: " + ex.Message); }
        }
    }

    // Tiered process protection
    internal static class Protect
    {
        // Kernel/security-critical: every change (including ending the process) is refused
        static readonly HashSet<string> critical = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "System", "System Idle Process", "Registry", "Memory Compression", "Secure System", "smss.exe", "csrss.exe",
            "wininit.exe", "services.exe", "lsass.exe", "lsaiso.exe", "winlogon.exe", "dwm.exe", "fontdrvhost.exe", "audiodg.exe"
        };

        // Sensitive to UI latency: auto trim and rules always skip them (manual single-process actions are still allowed)
        static readonly HashSet<string> uiSensitive = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "explorer.exe", "sihost.exe", "ctfmon.exe", "TextInputHost.exe", "ShellExperienceHost.exe",
            "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe", "ShellHost.exe", "LockApp.exe"
        };

        public static bool IsCritical(string name) { return critical.Contains(name); }
        public static bool IsUiSensitive(string name) { return uiSensitive.Contains(name); }
    }
}
