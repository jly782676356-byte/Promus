using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace Promus
{
    // Per-process VRAM split by adapter: dGPU = the adapter with the largest sum over all processes; the rest (iGPU/virtual) merged into Other.
    // Same measure as Gpu.ReadPerProcess: reads "GPU Process Memory → Local Usage" (Dedicated Usage counts shared surfaces more than once).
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

    // One registry change (for undo): Old / New null means "no such entry at the time / deleted after the change"
    internal sealed class PrefChange
    {
        public string Key = "", Old, New;
    }

    // Per-app GPU preference in Windows "Settings → System → Display → Graphics", stored in
    // HKCU\Software\Microsoft\DirectX\UserGpuPreferences: value name = full program path (AUMID for Store apps),
    // value = "GpuPreference=N;", N: 0 Let Windows decide / 1 Power saving (iGPU) / 2 High performance (dGPU).
    // Programs read it only at startup, so after a change the program must be restarted for it to take effect.
    internal static class GpuPref
    {
        public const int Default = 0, Saving = 1, High = 2;
        public const string GlobalName = "DirectXUserGlobalSettings";   // Not an app: global switches such as Auto HDR; never touch them
        public static string SubKey = @"Software\Microsoft\DirectX\UserGpuPreferences";   // During the self-test switch to a test key; never touch the real settings
        public static string BackupDirOverride;

        public static string BackupDir { get { return BackupDirOverride ?? Path.Combine(Config.Dir, "gpu-pref-backups"); } }

        public static string PrefName(int p)
        {
            return p == Saving ? "Power saving (iGPU)" : (p == High ? "High performance (dGPU)" : "System default");
        }

        // Raw text → preference. No GpuPreference entry, or a malformed one = default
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

        // Change only the GpuPreference entry and keep the others (e.g. SwapEffectUpgradeEnable=1); default = remove this entry.
        // Returns null = nothing left after the change; the value should be deleted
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
            if (Demo.On) return Demo.PrefRead(SubKey);        // Demo mode: read the in-memory table, not the registry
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
            catch (Exception ex) { Log.Warn("Failed to read GPU preferences: " + ex.Message); }
            return d;
        }

        // Set a batch of apps to the same preference. Before actually changing anything, first write an "undo file" (.reg, double-click to restore); returns the entries that really changed.
        // Entries already in the target state are left alone and not recorded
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
                    // Names or old values containing control characters such as line breaks, or values that are not strings (preferences written by Windows itself are always plain strings): leave them alone.
                    // An undo file (.reg) can't represent line breaks; a non-string value would become a string after the change, and undo couldn't restore its original type either
                    if (HasCtl(key) || (has && HasCtl(old)) || odd.Contains(key)) continue;
                    string nw = Compose(has ? old : "", pref);
                    if (!has && nw == null) continue;                                   // Already default
                    if (has && string.Equals(old, nw, StringComparison.Ordinal)) continue;   // Already the target value
                    PrefChange c = new PrefChange();
                    c.Key = key; c.Old = has ? old : null; c.New = nw;
                    plan.Add(c);
                }
                if (plan.Count == 0) return done;
                if (Demo.On)
                {
                    // Demo mode: only change the in-memory table; no registry writes and no undo file (that would be a .reg that changes the real registry when double-clicked)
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
                Log.Info("GPU preference: " + label + ", wrote " + done.Count + " items");
            }
            catch (Exception ex) { err = ex.Message; Log.Warn("Failed to write GPU preferences: " + ex.Message); }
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
                Log.Info("GPU preference: undid " + n + " items");
            }
            catch (Exception ex) { err = ex.Message; Log.Warn("Failed to undo GPU preferences: " + ex.Message); }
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

        // Undo file = what this batch looked like "before": entries that existed are written back with their old value, missing ones are written as deletions (="-"). Double-click to restore
        static void WriteUndoFile(List<PrefChange> plan, string label)
        {
            try
            {
                string dir = BackupDir;
                if (Sys.IsAdmin && !AppPaths.SafeToWrite(dir)) { Log.Warn("The undo folder path contains a junction; no undo file is written while running as administrator"); return; }
                Directory.CreateDirectory(dir);
                StringBuilder sb = new StringBuilder();
                sb.Append("Windows Registry Editor Version 5.00\r\n");
                sb.Append("; Promus · GPU preference undo file (").Append(label).Append("): double-click = restore the apps below to their preferences before the change\r\n\r\n");
                sb.Append("[HKEY_CURRENT_USER\\").Append(SubKey).Append("]\r\n");
                foreach (PrefChange c in plan)
                {
                    sb.Append('"').Append(RegEsc(c.Key)).Append("\"=");
                    if (c.Old == null) sb.Append("-"); else sb.Append('"').Append(RegEsc(c.Old)).Append('"');
                    sb.Append("\r\n");
                }
                string safe = label;
                foreach (char ch in Path.GetInvalidFileNameChars()) safe = safe.Replace(ch, '_');
                string file = Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + safe + "-undo.reg");
                for (int i = 2; File.Exists(file); i++) file = Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + safe + "-undo(" + i + ").reg");
                File.WriteAllText(file, sb.ToString(), new UnicodeEncoding(false, true));
                LastUndoFile = file;
                // Keep only the latest 60
                FileInfo[] fs = new DirectoryInfo(dir).GetFiles("*-undo*.reg");
                if (fs.Length > 60)
                {
                    Array.Sort(fs, delegate(FileInfo a, FileInfo b) { return a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc); });
                    for (int i = 0; i < fs.Length - 60; i++) try { fs[i].Delete(); } catch { }
                }
            }
            catch (Exception ex) { Log.Warn("Failed to write undo file: " + ex.Message); }
        }
        public static string LastUndoFile = "";
    }

    // One row in the UI: all processes of the same program merged; also includes programs that have a preference in the registry but aren't running right now
    internal sealed class GpuRow
    {
        public string Key = "";          // Value name in the registry (full program path / Store app AUMID); empty = can't be set
        public string Name = "", Path = "";
        public string Raw;               // Raw registry text, null = no entry
        public int Pref;
        public int Count;
        public ulong DBytes, IBytes;     // VRAM on the dGPU / the other adapters
        public bool Running, Store, Critical, Keep, NoPath;
        public string Status = "";
        public bool CanSet { get { return Key.Length > 0; } }
        public string Id { get { return Key.Length > 0 ? Key : "?" + Name; } }
    }

    internal sealed class GpuScanner
    {
        public const ulong ShowBytes = 4UL << 20;    // Running programs are listed only with ≥4MB on some adapter
        public const ulong UseBytes = 8UL << 20;     // ≥8MB counts as "using the dGPU" (same threshold as the VRAM ranking)

        readonly Dictionary<string, string> cache = new Dictionary<string, string>();
        Dictionary<string, string> next = new Dictionary<string, string>();
        public Func<ProcRow, string> PathOf;     // Replaceable in the self-test, so it doesn't depend on real processes

        string Resolve(ProcRow p)
        {
            if (PathOf != null) return PathOf(p) ?? "";
            string ck = p.Pid + ":" + p.CreateTime, path;
            if (!cache.TryGetValue(ck, out path))
            {
                path = ProcCtl.ImagePath(p.Pid);
                // Without elevation the paths of system processes like dwm.exe / csrss.exe can't be read; they can only live in System32, so use that path directly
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
                        if (r.Store) r.Key = "";       // Store apps are keyed by AUMID, which can't be derived from the path — don't guess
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
                else if (r.Key.Length == 0) r.Key = kv.Key;      // A Store app's path happens to be the registry key: since the entry exists, allow setting it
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
            if (r.NoPath && r.Raw == null) return "Path unreadable · elevate to set it";
            if (r.Store && r.Key.Length == 0) return "Store app · change it in Windows Graphics settings";
            string sys = r.Critical ? " · system process, may ignore the preference" : "";
            switch (r.Pref)
            {
                case GpuPref.Saving:
                    if (!r.Running) return "Set to Power saving · not running";
                    if (r.DBytes >= UseBytes) return "Set to Power saving · still on the dGPU, takes effect after restarting it" + sys;
                    // Say "in effect" only when it is really seen on the iGPU; if its dGPU usage was tiny to begin with, only say "dGPU usage already low"
                    return (r.IBytes >= ShowBytes ? "In effect · on the iGPU" : "dGPU usage already low (<8MB)") + sys;
                case GpuPref.High:
                    return r.Running ? "Assigned to dGPU" : "Assigned to dGPU · not running";
                default:
                    if (r.DBytes >= UseBytes)
                        return "On dGPU · can switch" + (r.Keep ? " · on the keep-on-dGPU list" : "") + (r.Critical ? " · system process, skipped by 'Set all'" : "");
                    return r.Running ? "—" : "System default · not running";
            }
        }

        // What "Set all to Power saving" changes: using the dGPU, still default, settable, not on the keep/game lists, not a system-critical process
        public static bool IsBatchCandidate(GpuRow r)
        {
            return r.CanSet && r.Running && r.Pref == GpuPref.Default && r.DBytes >= UseBytes && !r.Keep && !r.Critical;
        }
    }
}
