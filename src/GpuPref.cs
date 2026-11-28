using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace Promus
{
    // 每进程显存按适配器拆开:独显 = 全部进程显存之和最大的那块适配器,其余(核显/虚拟)合并到 Other。
    // 口径同 Gpu.ReadPerProcess:读 "GPU Process Memory → Local Usage"(Dedicated Usage 会重复计入共享画面)。
    internal sealed class GpuSplit
    {
        public readonly Dictionary<int, ulong> Dgpu = new Dictionary<int, ulong>();
        public readonly Dictionary<int, ulong> Other = new Dictionary<int, ulong>();

        public static GpuSplit Read()
        {
            GpuSplit res = new GpuSplit();
            if (Demo.On) { Demo.VramSplit(res.Dgpu, res.Other); return res; }
            try
            {
                PerformanceCounterCategory cat = new PerformanceCounterCategory("GPU Process Memory");
                InstanceDataCollectionCollection all = cat.ReadCategory();
                string counter = all.Contains("Local Usage") ? "Local Usage" : (all.Contains("Dedicated Usage") ? "Dedicated Usage" : null);
                if (counter == null) return res;
                Dictionary<string, Dictionary<int, ulong>> byLuid = new Dictionary<string, Dictionary<int, ulong>>();
                Dictionary<string, ulong> total = new Dictionary<string, ulong>();
                foreach (InstanceData id in all[counter].Values)
                {
                    string n = id.InstanceName;
                    if (!n.StartsWith("pid_", StringComparison.Ordinal)) continue;
                    int e1 = n.IndexOf('_', 4), l1 = n.IndexOf("_luid_", StringComparison.Ordinal), p1 = n.IndexOf("_phys_", StringComparison.Ordinal);
                    int pid;
                    if (e1 < 0 || l1 < 0 || p1 < l1 || !int.TryParse(n.Substring(4, e1 - 4), out pid)) continue;
                    string luid = n.Substring(l1 + 6, p1 - l1 - 6);
                    ulong v = (ulong)Math.Max(0L, id.RawValue);
                    Dictionary<int, ulong> m;
                    if (!byLuid.TryGetValue(luid, out m)) { m = new Dictionary<int, ulong>(); byLuid[luid] = m; total[luid] = 0; }
                    ulong cur; m.TryGetValue(pid, out cur);
                    m[pid] = cur + v; total[luid] += v;
                }
                string top = null; ulong best = 0;
                foreach (KeyValuePair<string, ulong> kv in total) if (top == null || kv.Value >= best) { best = kv.Value; top = kv.Key; }
                foreach (KeyValuePair<string, Dictionary<int, ulong>> kv in byLuid)
                {
                    Dictionary<int, ulong> dst = kv.Key == top ? res.Dgpu : res.Other;
                    foreach (KeyValuePair<int, ulong> p in kv.Value)
                    {
                        ulong cur; dst.TryGetValue(p.Key, out cur);
                        dst[p.Key] = cur + p.Value;
                    }
                }
            }
            catch { }
            return res;
        }
    }

    // 一次注册表改动(用于撤销):Old / New 为 null 表示"当时没有这一条 / 改完后删掉了"
    internal sealed class PrefChange
    {
        public string Key = "", Old, New;
    }

    // Windows「设置 → 系统 → 显示 → 图形」里每个应用的 GPU 偏好,存在
    // HKCU\Software\Microsoft\DirectX\UserGpuPreferences:值名 = 程序完整路径(商店应用是 AUMID),
    // 值 = "GpuPreference=N;",N: 0 让 Windows 决定 / 1 节能(核显) / 2 高性能(独显)。
    // 程序只在启动时读它,所以改了之后要重启那个程序才生效。
    internal static class GpuPref
    {
        public const int Default = 0, Saving = 1, High = 2;
        public const string GlobalName = "DirectXUserGlobalSettings";   // 不是应用:Auto HDR 等全局开关,绝不碰
        public static string SubKey = @"Software\Microsoft\DirectX\UserGpuPreferences";   // 自检时改到测试键,不碰真实设置
        public static string BackupDirOverride;

        public static string BackupDir { get { return BackupDirOverride ?? Path.Combine(Config.Dir, "gpu-pref-backups"); } }

        public static string PrefName(int p)
        {
            return p == Saving ? "节能(核显)" : (p == High ? "高性能(独显)" : "系统默认");
        }

        // 原文 → 偏好。没有 GpuPreference 项或写得不对 = 默认
        public static int Parse(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return Default;
            foreach (string t in raw.Split(';'))
            {
                string s = t.Trim();
                if (s.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase))
                {
                    int v;
                    return int.TryParse(s.Substring(14).Trim(), out v) && v >= 0 && v <= 2 ? v : Default;
                }
            }
            return Default;
        }

        // 只改 GpuPreference 这一项,保留别的项(例如 SwapEffectUpgradeEnable=1);默认 = 去掉这一项。
        // 返回 null = 改完什么都不剩,应当删除这个值
        public static string Compose(string raw, int pref)
        {
            List<string> parts = new List<string>();
            if (!string.IsNullOrEmpty(raw))
                foreach (string t in raw.Split(';'))
                {
                    string s = t.Trim();
                    if (s.Length == 0 || s.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase)) continue;
                    parts.Add(s);
                }
            if (pref != Default) parts.Insert(0, "GpuPreference=" + pref);
            return parts.Count == 0 ? null : string.Join(";", parts.ToArray()) + ";";
        }

        public static Dictionary<string, string> ReadAll()
        {
            if (Demo.On) return Demo.PrefRead(SubKey);        // 演示模式:读内存里的表,不读注册表
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SubKey))
                {
                    if (k == null) return d;
                    foreach (string n in k.GetValueNames())
                    {
                        if (n.Length == 0 || string.Equals(n, GlobalName, StringComparison.OrdinalIgnoreCase)) continue;
                        object v = k.GetValue(n);
                        d[n] = v == null ? "" : v.ToString();
                    }
                }
            }
            catch (Exception ex) { Log.Warn("读取显卡偏好失败: " + ex.Message); }
            return d;
        }

        // 把一批应用设成同一个偏好。真正改动之前先写一份"撤销文件"(.reg,双击即还原),返回实际发生变化的条目。
        // 本来就是目标状态的不动、也不记录
        public static List<PrefChange> Apply(IList<string> keys, int pref, string label, out string err)
        {
            err = "";
            List<PrefChange> done = new List<PrefChange>();
            try
            {
                Dictionary<string, string> cur = ReadAll();
                HashSet<string> odd = NonStringValues();
                List<PrefChange> plan = new List<PrefChange>();
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string key in keys)
                {
                    if (string.IsNullOrEmpty(key) || string.Equals(key, GlobalName, StringComparison.OrdinalIgnoreCase) || !seen.Add(key)) continue;
                    string old;
                    bool has = cur.TryGetValue(key, out old);
                    // 名字或原值里有换行等控制字符、或者不是字符串类型的(Windows 自己写的偏好都是普通字符串):不动。
                    // 撤销文件(.reg)表示不了换行;非字符串的值改完会变成字符串,撤销也还原不了原来的类型
                    if (HasCtl(key) || (has && HasCtl(old)) || odd.Contains(key)) continue;
                    string nw = Compose(has ? old : "", pref);
                    if (!has && nw == null) continue;                                   // 本来就是默认
                    if (has && string.Equals(old, nw, StringComparison.Ordinal)) continue;   // 已经是目标值
                    PrefChange c = new PrefChange();
                    c.Key = key; c.Old = has ? old : null; c.New = nw;
                    plan.Add(c);
                }
                if (plan.Count == 0) return done;
                if (Demo.On)
                {
                    // 演示模式:只改内存里的表;不写注册表,也不写撤销文件(那是一份双击就会改真实注册表的 .reg)
                    foreach (PrefChange c in plan) { Demo.PrefWrite(SubKey, c.Key, c.New); done.Add(c); }
                    return done;
                }
                WriteUndoFile(plan, label);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SubKey))
                {
                    foreach (PrefChange c in plan)
                    {
                        if (c.New == null) k.DeleteValue(c.Key, false);
                        else k.SetValue(c.Key, c.New, RegistryValueKind.String);
                        done.Add(c);
                    }
                }
                Log.Info("显卡偏好:" + label + ",写入 " + done.Count + " 项");
            }
            catch (Exception ex) { err = ex.Message; Log.Warn("显卡偏好写入失败: " + ex.Message); }
            return done;
        }

        public static int Undo(List<PrefChange> ch, out string err)
        {
            err = "";
            int n = 0;
            if (Demo.On)
            {
                for (int i = ch.Count - 1; i >= 0; i--) { Demo.PrefWrite(SubKey, ch[i].Key, ch[i].Old); n++; }
                return n;
            }
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SubKey))
                {
                    for (int i = ch.Count - 1; i >= 0; i--)
                    {
                        PrefChange c = ch[i];
                        if (c.Old == null) k.DeleteValue(c.Key, false);
                        else k.SetValue(c.Key, c.Old, RegistryValueKind.String);
                        n++;
                    }
                }
                Log.Info("显卡偏好:撤销 " + n + " 项");
            }
            catch (Exception ex) { err = ex.Message; Log.Warn("显卡偏好撤销失败: " + ex.Message); }
            return n;
        }

        static string RegEsc(string s) { return s.Replace("\\", "\\\\").Replace("\"", "\\\""); }
        static bool HasCtl(string s) { foreach (char ch in s) if (ch < ' ' || ch == '\x7f') return true; return false; }

        static HashSet<string> NonStringValues()
        {
            HashSet<string> s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Demo.On) return s;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SubKey))
                    if (k != null) foreach (string n in k.GetValueNames()) if (k.GetValueKind(n) != RegistryValueKind.String) s.Add(n);
            }
            catch (Exception) { }
            return s;
        }

        // 撤销文件 = 这批改动"之前"的样子:原来有的写回原值,原来没有的写成删除(="-")。双击就还原
        static void WriteUndoFile(List<PrefChange> plan, string label)
        {
            try
            {
                string dir = BackupDir;
                if (Sys.IsAdmin && !AppPaths.SafeToWrite(dir)) { Log.Warn("撤销文件夹里有联接点,以管理员身份运行时不写撤销文件"); return; }
                Directory.CreateDirectory(dir);
                StringBuilder sb = new StringBuilder();
                sb.Append("Windows Registry Editor Version 5.00\r\n");
                sb.Append("; Promus · 显卡偏好撤销文件(").Append(label).Append("):双击 = 把下面这些应用还原成改动之前的偏好\r\n\r\n");
                sb.Append("[HKEY_CURRENT_USER\\").Append(SubKey).Append("]\r\n");
                foreach (PrefChange c in plan)
                {
                    sb.Append('"').Append(RegEsc(c.Key)).Append("\"=");
                    if (c.Old == null) sb.Append("-"); else sb.Append('"').Append(RegEsc(c.Old)).Append('"');
                    sb.Append("\r\n");
                }
                string safe = label;
                foreach (char ch in Path.GetInvalidFileNameChars()) safe = safe.Replace(ch, '_');
                string file = Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + safe + "-撤销.reg");
                for (int i = 2; File.Exists(file); i++) file = Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + safe + "-撤销(" + i + ").reg");
                File.WriteAllText(file, sb.ToString(), new UnicodeEncoding(false, true));
                LastUndoFile = file;
                // 只留最近 60 份
                FileInfo[] fs = new DirectoryInfo(dir).GetFiles("*-撤销*.reg");
                if (fs.Length > 60)
                {
                    Array.Sort(fs, delegate(FileInfo a, FileInfo b) { return a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc); });
                    for (int i = 0; i < fs.Length - 60; i++) try { fs[i].Delete(); } catch { }
                }
            }
            catch (Exception ex) { Log.Warn("写撤销文件失败: " + ex.Message); }
        }
        public static string LastUndoFile = "";
    }

    // 界面里的一行:同一个程序的所有进程合并;也包含注册表里有偏好但此刻没在跑的程序
    internal sealed class GpuRow
    {
        public string Key = "";          // 注册表里的值名(程序完整路径 / 商店应用 AUMID);空 = 没法设置
        public string Name = "", Path = "";
        public string Raw;               // 注册表原文,null = 没有这一条
        public int Pref;
        public int Count;
        public ulong DBytes, IBytes;     // 独显 / 其余适配器上的显存
        public bool Running, Store, Critical, Keep, NoPath;
        public string Status = "";
        public bool CanSet { get { return Key.Length > 0; } }
        public string Id { get { return Key.Length > 0 ? Key : "?" + Name; } }
    }

    internal sealed class GpuScanner
    {
        public const ulong ShowBytes = 4UL << 20;    // 运行中的程序在任一适配器上 ≥4MB 才列出
        public const ulong UseBytes = 8UL << 20;     // ≥8MB 才算"占用独显"(和显存排行同一阈值)

        readonly Dictionary<string, string> cache = new Dictionary<string, string>();
        Dictionary<string, string> next = new Dictionary<string, string>();
        public Func<ProcRow, string> PathOf;     // 自检里可以替换,免得依赖真实进程

        string Resolve(ProcRow p)
        {
            if (PathOf != null) return PathOf(p) ?? "";
            string ck = p.Pid + ":" + p.CreateTime, path;
            if (!cache.TryGetValue(ck, out path))
            {
                path = ProcCtl.ImagePath(p.Pid);
                // 没提权时读不到 dwm.exe / csrss.exe 这类系统进程的路径;它们只可能在 System32 里,直接用那个路径
                if (path.Length == 0 && Protect.IsCritical(p.Name))
                {
                    string sys = System.IO.Path.Combine(Environment.SystemDirectory, p.Name);
                    if (File.Exists(sys)) path = sys;
                }
            }
            next[ck] = path;
            return path;
        }

        static bool IsPathKey(string k) { return k.Length > 3 && k[1] == ':' && (k[2] == '\\' || k[2] == '/'); }

        public List<GpuRow> Scan(List<ProcRow> procs, GpuSplit gs, Dictionary<string, string> regs, HashSet<string> keep, HashSet<string> games)
        {
            Dictionary<string, GpuRow> map = new Dictionary<string, GpuRow>(StringComparer.OrdinalIgnoreCase);
            next = new Dictionary<string, string>();
            if (procs != null)
                foreach (ProcRow p in procs)
                {
                    if (p.Pid <= 4) continue;
                    string path = Resolve(p);
                    ulong d = 0, o = 0;
                    gs.Dgpu.TryGetValue(p.Pid, out d); gs.Other.TryGetValue(p.Pid, out o);
                    bool inReg = path.Length > 0 && regs.ContainsKey(path);
                    if (!inReg && d < ShowBytes && o < ShowBytes) continue;
                    string id = path.Length > 0 ? path : "?" + p.Name;
                    GpuRow r;
                    if (!map.TryGetValue(id, out r))
                    {
                        r = new GpuRow();
                        r.Name = p.Name; r.Path = path; r.Key = path; r.NoPath = path.Length == 0;
                        r.Store = path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (r.Store) r.Key = "";       // 商店应用的键是 AUMID,从路径推不出来 —— 不乱写
                        map[id] = r;
                    }
                    r.Count++; r.Running = true; r.DBytes += d; r.IBytes += o;
                }
            cache.Clear();
            foreach (KeyValuePair<string, string> kv in next) cache[kv.Key] = kv.Value;
            next = new Dictionary<string, string>();

            foreach (KeyValuePair<string, string> kv in regs)
            {
                GpuRow r;
                if (!map.TryGetValue(kv.Key, out r))
                {
                    r = new GpuRow();
                    r.Key = kv.Key; r.Path = IsPathKey(kv.Key) ? kv.Key : "";
                    r.Name = IsPathKey(kv.Key) ? System.IO.Path.GetFileName(kv.Key) : kv.Key;
                    r.Store = !IsPathKey(kv.Key);
                    map[kv.Key] = r;
                }
                else if (r.Key.Length == 0) r.Key = kv.Key;      // 商店应用的路径恰好就是注册表里的键:既然有这一条,就允许设置
                r.Raw = kv.Value; r.Pref = GpuPref.Parse(kv.Value);
            }

            List<GpuRow> list = new List<GpuRow>(map.Values);
            foreach (GpuRow r in list)
            {
                r.Critical = Protect.IsCritical(r.Name);
                r.Keep = keep != null && keep.Contains(r.Name) || games != null && games.Contains(r.Name);
                r.Status = StatusOf(r);
            }
            list.Sort(delegate(GpuRow a, GpuRow b)
            {
                int c = b.DBytes.CompareTo(a.DBytes);
                return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        public static string StatusOf(GpuRow r)
        {
            if (r.NoPath && r.Raw == null) return "读不到路径 · 需提权才能设置";
            if (r.Store && r.Key.Length == 0) return "商店应用 · 请在 Windows 图形设置里改";
            string sys = r.Critical ? " · 系统进程,偏好可能不被读取" : "";
            switch (r.Pref)
            {
                case GpuPref.Saving:
                    if (!r.Running) return "已设节能 · 程序没在运行";
                    if (r.DBytes >= UseBytes) return "已设节能 · 仍占独显,重启该程序后生效" + sys;
                    // 只有真的看到它在核显上,才说"已生效";独显占用本来就很小的,只能说"独显占用已很低"
                    return (r.IBytes >= ShowBytes ? "已生效 · 在核显上" : "独显占用已很低(<8MB)") + sys;
                case GpuPref.High:
                    return r.Running ? "指定独显" : "指定独显 · 程序没在运行";
                default:
                    if (r.DBytes >= UseBytes)
                        return "占独显 · 可切换" + (r.Keep ? " · 在保留名单里" : "") + (r.Critical ? " · 系统进程,一键全部不动" : "");
                    return r.Running ? "—" : "系统默认 · 程序没在运行";
            }
        }

        // "一键全部设为节能"会动的:正在占独显、还是默认、能设置、不在保留/游戏名单、不是系统关键进程
        public static bool IsBatchCandidate(GpuRow r)
        {
            return r.CanSet && r.Running && r.Pref == GpuPref.Default && r.DBytes >= UseBytes && !r.Keep && !r.Critical;
        }
    }
}
