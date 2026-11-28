using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Promus
{
    // GPU page logic self-tests: preference parse/compose, registry write and undo (test key only, never the real UserGpuPreferences),
    // undo files importable by Windows, per-app summary and status (with synthetic process and VRAM data)
    internal static partial class SelfTest
    {
        static ProcRow PR(int pid, string name) { ProcRow r = new ProcRow(); r.Pid = pid; r.Name = name; r.CreateTime = 1000 + pid; return r; }
        const ulong MB1 = 1048576UL;

        static void GpuPrefTests()
        {
            P(""); P("== GPU preferences (GPU page) ==");
            Check(GpuPref.Parse("GpuPreference=1;") == 1 && GpuPref.Parse("GpuPreference=2;") == 2 && GpuPref.Parse("GpuPreference=0;") == 0, "Parse: 0 / 1 / 2");
            Check(GpuPref.Parse(null) == 0 && GpuPref.Parse("") == 0 && GpuPref.Parse("SwapEffectUpgradeEnable=1;") == 0 && GpuPref.Parse("GpuPreference=9;") == 0 && GpuPref.Parse("gpupreference=1") == 1
                && GpuPref.Parse("SwapEffectUpgradeEnable=1;GpuPreference=2;") == 2, "Parse: empty / missing / invalid value = default; case-insensitive; found even after other entries");
            Check(GpuPref.Compose("", 1) == "GpuPreference=1;" && GpuPref.Compose("GpuPreference=2;", 1) == "GpuPreference=1;" && GpuPref.Compose("", 2) == "GpuPreference=2;", "Compose: add / overwrite, same format as Windows writes");
            Check(GpuPref.Compose("SwapEffectUpgradeEnable=1;GpuPreference=2;", 1) == "GpuPreference=1;SwapEffectUpgradeEnable=1;", "Compose: other entries kept");
            Check(GpuPref.Compose("GpuPreference=1;", 0) == null && GpuPref.Compose("", 0) == null, "Compose: back to default with no other entries → value deleted");
            Check(GpuPref.Compose("GpuPreference=1;SwapEffectUpgradeEnable=1;", 0) == "SwapEffectUpgradeEnable=1;", "Compose: back to default with other entries → only GpuPreference removed");

            // ---- Registry write (test key) ----
            string realSub = GpuPref.SubKey, realBak = GpuPref.BackupDirOverride;
            string root = @"Software\PromusSelfTest";
            string bak = Path.Combine(Path.GetTempPath(), "promus_gpupref_" + Guid.NewGuid().ToString("N"));
            const string A = @"C:\Test\a.exe", B = @"C:\Test\b.exe", Q = "He said \"hi\"\\x.exe";
            try
            {
                GpuPref.SubKey = root + @"\UserGpuPreferences"; GpuPref.BackupDirOverride = bak;
                try { Registry.CurrentUser.DeleteSubKeyTree(root, false); } catch { }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(GpuPref.SubKey))
                {
                    k.SetValue(A, "GpuPreference=2;SwapEffectUpgradeEnable=1;", RegistryValueKind.String);
                    k.SetValue(GpuPref.GlobalName, "AutoHDREnable=1;", RegistryValueKind.String);
                }
                string err;
                List<PrefChange> c1 = GpuPref.Apply(new string[] { A, B, B, GpuPref.GlobalName, "" }, GpuPref.Saving, "Test: set Power saving", out err);
                string undo1 = GpuPref.LastUndoFile;
                Dictionary<string, string> now = GpuPref.ReadAll();
                Check(err == "" && c1.Count == 2, "Write: two entries (duplicates, the global settings name and empty names don't count)");
                Check(now[A] == "GpuPreference=1;SwapEffectUpgradeEnable=1;" && now[B] == "GpuPreference=1;", "Write: GpuPreference changed, other entries kept, new entry correctly formatted");
                Check(!now.ContainsKey(GpuPref.GlobalName), "Read: global settings (Auto HDR etc.) are not treated as an app");
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(GpuPref.SubKey))
                    Check(k != null && (string)k.GetValue(GpuPref.GlobalName) == "AutoHDREnable=1;", "Global settings (Auto HDR) left untouched");
                Check(GpuPref.Apply(new string[] { A }, GpuPref.Saving, "Test: repeat", out err).Count == 0 && err == "", "Setting the same preference again: nothing recorded, nothing written");

                string txt = File.Exists(undo1) ? File.ReadAllText(undo1) : "";
                Check(txt.StartsWith("Windows Registry Editor Version 5.00") && txt.Contains(@"[HKEY_CURRENT_USER\" + GpuPref.SubKey + "]")
                    && txt.Contains("\"C:\\\\Test\\\\a.exe\"=\"GpuPreference=2;SwapEffectUpgradeEnable=1;\"") && txt.Contains("\"C:\\\\Test\\\\b.exe\"=-"),
                    "Undo file: UTF-16, paths escaped correctly, existing values written back, missing ones written as deletions (=-)");

                List<PrefChange> c3 = GpuPref.Apply(new string[] { A, B }, GpuPref.Default, "Test: restore default", out err);
                now = GpuPref.ReadAll();
                Check(c3.Count == 2 && now[A] == "SwapEffectUpgradeEnable=1;" && !now.ContainsKey(B), "Restore default: GpuPreference removed, other entries kept; an entry with nothing else is deleted");
                Check(GpuPref.Apply(new string[] { @"C:\Test\nope.exe" }, GpuPref.Default, "Test: not present", out err).Count == 0, "'Restore default' on an app with no preference: does nothing");

                int n = GpuPref.Undo(c3, out err); now = GpuPref.ReadAll();
                Check(n == 2 && now[A] == "GpuPreference=1;SwapEffectUpgradeEnable=1;" && now[B] == "GpuPreference=1;", "Undo: back to before 'Restore default'");
                n = GpuPref.Undo(c1, out err); now = GpuPref.ReadAll();
                Check(now[A] == "GpuPreference=2;SwapEffectUpgradeEnable=1;" && !now.ContainsKey(B), "Undo once more: back to the start (entries that didn't exist are deleted)");

                // Import the undo file with the built-in reg import: proves the file format is right and a double-click really restores
                GpuPref.Apply(new string[] { A, B }, GpuPref.Saving, "Test: change to Power saving", out err);
                now = GpuPref.ReadAll();
                Check(now[A] == "GpuPreference=1;SwapEffectUpgradeEnable=1;" && now[B] == "GpuPreference=1;", "(setup: state changed; restored with the undo file next)");
                string undo2 = GpuPref.LastUndoFile;
                ProcessStartInfo psi = new ProcessStartInfo("reg.exe", "import \"" + undo2 + "\"");
                psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                int code;
                using (Process p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(20000); code = p.ExitCode; }
                now = GpuPref.ReadAll();
                Check(code == 0 && now[A] == "GpuPreference=2;SwapEffectUpgradeEnable=1;" && !now.ContainsKey(B), "Undo file: after reg import the state is back to before the change (exit " + code + ")");

                // Names with quotes and backslashes: write, undo-file escaping and import all work
                List<PrefChange> cq = GpuPref.Apply(new string[] { Q }, GpuPref.Saving, "Test: special characters", out err);
                string undoQ = GpuPref.LastUndoFile;
                bool hadQ = GpuPref.ReadAll().ContainsKey(Q);
                psi = new ProcessStartInfo("reg.exe", "import \"" + undoQ + "\"");
                psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(20000); code = p.ExitCode; }
                Check(cq.Count == 1 && hadQ && code == 0 && !GpuPref.ReadAll().ContainsKey(Q), "Names with special characters (quotes/backslashes): write, undo-file escaping and import all correct");

                // Keep only the latest 60 backup files
                for (int i = 0; i < 65; i++) GpuPref.Apply(new string[] { @"C:\Test\loop" + i + ".exe" }, GpuPref.Saving, "Test: loop " + i, out err);
                Check(new DirectoryInfo(bak).GetFiles("*-undo*.reg").Length <= 60, "Undo files: beyond 60, old ones are cleaned up automatically (now " + new DirectoryInfo(bak).GetFiles("*-undo*.reg").Length + ")");
            }
            finally
            {
                GpuPref.SubKey = realSub; GpuPref.BackupDirOverride = realBak;
                try { Registry.CurrentUser.DeleteSubKeyTree(root, false); } catch { }
                try { Directory.Delete(bak, true); } catch { }
            }
            Check(GpuPref.SubKey == @"Software\Microsoft\DirectX\UserGpuPreferences", "After the self-test the preference key points to the real path again (no test changes left)");

            // ---- Per-app summary and status (synthetic data) ----
            Dictionary<int, string> paths = new Dictionary<int, string>();
            List<ProcRow> procs = new List<ProcRow>();
            GpuSplit gs = new GpuSplit();
            Action<int, string, string, ulong, ulong> add = delegate(int pid, string name, string path, ulong d, ulong o)
            {
                procs.Add(PR(pid, name)); paths[pid] = path;
                if (d > 0) gs.Dgpu[pid] = d;
                if (o > 0) gs.Other[pid] = o;
            };
            add(101, "Code.exe", @"C:\Apps\Code.exe", 120 * MB1, 0);
            add(102, "Code.exe", @"C:\Apps\Code.exe", 30 * MB1, 10 * MB1);
            add(103, "ollama.exe", @"C:\Apps\ollama.exe", 500 * MB1, 0);
            add(104, "dwm.exe", @"C:\Windows\System32\dwm.exe", 400 * MB1, 0);
            add(105, "app.exe", @"C:\Program Files\WindowsApps\X_1.0_x64__abc\app.exe", 50 * MB1, 0);
            add(106, "x.exe", "", 100 * MB1, 0);
            add(107, "tiny.exe", @"C:\Apps\tiny.exe", 1 * MB1, 0);
            add(108, "saved.exe", @"C:\Apps\saved.exe", 60 * MB1, 0);
            add(109, "fine.exe", @"C:\Apps\fine.exe", 1 * MB1, 40 * MB1);
            add(110, "hp.exe", @"C:\Apps\hp.exe", 200 * MB1, 0);
            add(111, "chrome.exe", @"C:\Apps\chrome.exe", 300 * MB1, 0);
            add(112, "game.exe", @"C:\Apps\game.exe", 250 * MB1, 0);
            add(113, "low.exe", @"C:\Apps\low.exe", 2 * MB1, 0);
            Dictionary<string, string> regs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            regs[@"C:\APPS\saved.exe"] = "GpuPreference=1;";      // Must match even with different case
            regs[@"C:\Apps\fine.exe"] = "GpuPreference=1;";
            regs[@"C:\Apps\hp.exe"] = "GpuPreference=2;";
            regs[@"C:\Apps\idle.exe"] = "GpuPreference=1;";
            regs[@"C:\Apps\low.exe"] = "GpuPreference=1;";
            regs["Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"] = "GpuPreference=1;";
            regs[@"C:\Apps\zero.exe"] = "GpuPreference=0;";
            GpuScanner sc = new GpuScanner();
            sc.PathOf = delegate(ProcRow p) { string s; return paths.TryGetValue(p.Pid, out s) ? s : ""; };
            HashSet<string> keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ollama.exe" };
            HashSet<string> games = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "game.exe" };
            List<GpuRow> rows = sc.Scan(procs, gs, regs, keep, games);
            Func<string, GpuRow> by = delegate(string nm) { foreach (GpuRow r in rows) if (r.Name == nm) return r; return null; };

            GpuRow vsc = by("Code.exe");
            Check(vsc != null && vsc.Count == 2 && vsc.DBytes == 150 * MB1 && vsc.IBytes == 10 * MB1 && vsc.Pref == 0 && vsc.Status.StartsWith("On dGPU · can switch"), "Summary: several processes of one program merged (Code.exe ×2: dGPU 150 MB, iGPU 10 MB)");
            Check(by("tiny.exe") == null, "Summary: running but using only 1 MB is not listed");
            GpuRow ol = by("ollama.exe");
            Check(ol != null && ol.Keep && ol.Status.Contains("keep-on-dGPU list") && !GpuScanner.IsBatchCandidate(ol), "Keep-on-dGPU list: ollama.exe marked 'on the keep-on-dGPU list', skipped by 'Set all'");
            GpuRow gm = by("game.exe");
            Check(gm != null && gm.Keep && !GpuScanner.IsBatchCandidate(gm), "Game list: game.exe skipped by 'Set all'");
            GpuRow dw = by("dwm.exe");
            Check(dw != null && dw.Critical && dw.Status.Contains("system process") && !GpuScanner.IsBatchCandidate(dw) && dw.CanSet, "System process: dwm.exe skipped by 'Set all', but can still be set when selected by hand");
            GpuRow st = by("app.exe");
            Check(st != null && st.Store && !st.CanSet && st.Status.Contains("Store app"), "Store app (WindowsApps path): registry not touched, points to Windows settings instead");
            GpuRow np = by("x.exe");
            Check(np != null && np.NoPath && !np.CanSet && np.Status.Contains("Path unreadable"), "Process with an unreadable path: cannot be set, reason given");
            GpuRow sv = by("saved.exe");
            Check(sv != null && sv.Pref == 1 && sv.Running && sv.Status.Contains("still on the dGPU") && sv.Status.Contains("restart"), "Set to Power saving but still on the dGPU (registry path matched despite different case): says to restart the app");
            GpuRow fn = by("fine.exe");
            Check(fn != null && fn.Pref == 1 && fn.Status.StartsWith("In effect") && fn.Status.Contains("iGPU"), "Set to Power saving and already on the iGPU: shows 'In effect · on the iGPU'");
            GpuRow lw = by("low.exe");
            Check(lw != null && lw.Pref == 1 && lw.Running && !lw.Status.StartsWith("In effect") && lw.Status.Contains("already low"), "Set to Power saving, dGPU usage tiny anyway (2 MB), not seen on the iGPU: must not say 'In effect', only 'dGPU usage already low'");
            GpuRow hp = by("hp.exe");
            Check(hp != null && hp.Pref == 2 && hp.Status == "Assigned to dGPU" && !GpuScanner.IsBatchCandidate(hp), "Set to High performance: shows 'Assigned to dGPU', skipped by 'Set all'");
            GpuRow idle = by("idle.exe");
            Check(idle != null && !idle.Running && idle.Pref == 1 && idle.Status.Contains("not running"), "Programs that are in the registry but not running are listed too");
            GpuRow au = by("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App");
            Check(au != null && au.CanSet && au.Pref == 1 && au.Path == "", "Store app AUMID key: can be set");
            GpuRow zero = by("zero.exe");
            Check(zero != null && zero.Pref == 0 && zero.Raw == "GpuPreference=0;", "Registry entry with GpuPreference=0: counts as system default");
            List<string> cand = new List<string>();
            foreach (GpuRow r in rows) if (GpuScanner.IsBatchCandidate(r)) cand.Add(r.Name);
            cand.Sort(StringComparer.Ordinal);
            Check(string.Join(",", cand.ToArray()) == "Code.exe,chrome.exe", "'Set all' candidates are exactly Code.exe, chrome.exe (actual: " + string.Join(",", cand.ToArray()) + ")");
            Check(rows.Count > 0 && rows[0].Name == "ollama.exe", "Sorted by dGPU VRAM, largest first, by default");

            // One more round: the path cache should be reused per PID + creation time, and refetched when the creation time changes
            GpuScanner sc2 = new GpuScanner();
            List<ProcRow> one = new List<ProcRow>(); one.Add(PR(900, "p.exe"));
            GpuSplit g2 = new GpuSplit(); g2.Dgpu[900] = 50 * MB1;
            // No PathOf injected: uses the real ImagePath; a PID that doesn't exist returns an empty string → "Path unreadable", no exception
            List<GpuRow> r2 = sc2.Scan(one, g2, new Dictionary<string, string>(), keep, games);
            Check(r2.Count == 1 && r2[0].NoPath && r2[0].Status.Contains("Path unreadable"), "No path injected, process doesn't exist: counted as 'Path unreadable', no exception");
            // dwm.exe / csrss.exe: when the path can't be read (PID gone), fall back to System32 and merge with the same registry entry into one row
            List<ProcRow> sysp = new List<ProcRow>(); sysp.Add(PR(901, "dwm.exe"));
            GpuSplit g3 = new GpuSplit(); g3.Dgpu[901] = 300 * MB1;
            Dictionary<string, string> sysRegs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string dwmPath = Path.Combine(Environment.SystemDirectory, "dwm.exe");
            sysRegs[dwmPath] = "GpuPreference=1;";
            List<GpuRow> r3 = new GpuScanner().Scan(sysp, g3, sysRegs, keep, games);
            Check(r3.Count == 1 && r3[0].Key.Equals(dwmPath, StringComparison.OrdinalIgnoreCase) && r3[0].CanSet && r3[0].Running && r3[0].Pref == 1,
                "Without elevation the dwm.exe path falls back to System32: settable, and merged with its registry entry into one row (" + r3.Count + " rows)");

            // Settings round trip: keep-on-dGPU list
            string savedDir = Config.Dir; Config savedCfg = Config.Cur;
            string tmpDir = Path.Combine(Path.GetTempPath(), "promus_selftest_gpu_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir); Config.Dir = tmpDir;
            try
            {
                Config c = new Config();
                Check(c.KeepGpuText.Contains("python.exe") && c.KeepGpuText.Contains("ollama.exe") && c.KeepGpuText.Contains("llama-server.exe"), "Keep-on-dGPU list includes python / ollama / llama-server by default");
                c.KeepGpuText = "a.exe,b c.exe"; Config.Cur = c; c.Save(); Config.Load();
                Check(Config.Cur.KeepGpuText == "a.exe,b c.exe", "Settings round trip: keep-on-dGPU list");
                c.KeepGpuText = ""; c.Save(); Config.Load();
                Check(Config.Cur.KeepGpuText == "", "Settings round trip: an emptied list stays empty (not overwritten by the defaults)");
                File.WriteAllText(Config.FilePath, "closetotray=1\r\n", System.Text.Encoding.UTF8);      // The settings file name follows the exe name
                Config.Load();
                Check(Config.Cur.KeepGpuText.Contains("python.exe"), "Settings compatibility: an old ini without keepgpu uses the default list");
            }
            finally { Config.Dir = savedDir; Config.Cur = savedCfg; try { Directory.Delete(tmpDir, true); } catch { } }

            // One real read (read-only): per-process VRAM split by adapter
            GpuSplit real = GpuSplit.Read();
            P("  Real read: dGPU side " + real.Dgpu.Count + " processes, other adapters " + real.Other.Count + " processes");
            if (Gpu.Ok) Check(real.Dgpu.Count > 0, "Real read: after the per-process VRAM split the dGPU side has data");
            Dictionary<string, string> realRegs = GpuPref.ReadAll();
            P("  Real preferences: " + realRegs.Count + " entries (read-only)");
        }
    }
}
